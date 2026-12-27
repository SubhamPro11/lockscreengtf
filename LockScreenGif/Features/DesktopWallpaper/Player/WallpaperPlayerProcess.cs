using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LockscreenGif.Features.DesktopWallpaper.Models;
using LockscreenGif.Features.DesktopWallpaper.Services.Media;
using LockscreenGif.Features.DesktopWallpaper.Services.Native;
using LockscreenGif.Features.DesktopWallpaper.Services.Performance;
using LockscreenGif.Features.DesktopWallpaper.Services.Renderers;

namespace LockscreenGif.Features.DesktopWallpaper.Player;

/// <summary>
/// Standalone, isolated wallpaper player process.
/// Owns the video window, hardware-accelerated decoding/rendering, desktop WorkerW attachment,
/// and responds to IPC commands over redirected stdin/stdout or named pipes.
/// Runs on a dedicated Single-Threaded Apartment (STA) thread with a native Win32 message loop
/// to ensure WebView2 (Chromium) COM compatibility.
/// </summary>
public static class WallpaperPlayerProcess
{
    private static readonly object _stateLock = new();
    private static readonly List<WallpaperHostWindow> _hostWindows = [];
    private static readonly List<IWallpaperRenderer> _renderers = [];

    private static string? _mediaPath;
    private static WallpaperType _wallpaperType = WallpaperType.Video;
    private static WallpaperLayoutMode _layoutMode = WallpaperLayoutMode.SpanAllMonitors;
    private static WallpaperFitMode _fitMode = WallpaperFitMode.Fill;
    private static double _volume = 0.5;
    private static bool _isMuted = true;
    private static bool _loop = true;
    private static double _playbackSpeed = 1.0;
    private static WallpaperAppearance _appearance = WallpaperAppearance.Default;

    private static bool _isPlaying;
    private static bool _isPaused;
    private static bool _isAutoPaused;
    private static bool _preferMpv = true;
    private static readonly Queue<DateTime> _mpvRestartTimestamps = new();
    private static int _webViewCrashCount;
    private static DateTime _lastWebViewCrashUtc = DateTime.MinValue;
    private static DesktopAttachTarget? _lastAttachTarget;
    private static System.Threading.Timer? _heartbeatTimer;
    private static double _lastHeartbeatVideoTime = -1;
    private static string _exitReason = "normal_shutdown";
    private static bool _keepRunningOnClose;
    private static bool _isSessionLocked;
    private static bool _isDisplayOff;
    private static DisplayPowerState _displayState = DisplayPowerState.On;
    private static bool _isSuspended;
    private static bool _isRemoteSession;
    private static bool _isParked;
    private static bool _isExiting;
    private static DateTimeOffset? _lastWakeOrUnlockUtc;
    private static DateTimeOffset? _screenOffOrLockedSinceUtc;
    private static readonly SemaphoreSlim _reconcileGate = new(1, 1);
    private static readonly WallpaperRecoveryLadder _recoveryLadder = new();
    private static System.Threading.Timer? _reconcileDebounceTimer;
    private static System.Threading.Timer? _displayOnFallbackTimer;
    private static System.Threading.Timer? _parkDelayTimer;
    private static System.Threading.Timer? _healthCheck1Timer;
    private static System.Threading.Timer? _healthCheck4Timer;
    private static System.Threading.Timer? _healthCheck10Timer;
    private static string? _originalWallpaperPath;
    private static uint _staThreadId;
    private static readonly ThreadQosController _playerQos = new("WallpaperPlayerSTA");
    private static uint _msgThreadId;
    private static nint _msgHwnd;
    private static nint _powerNotifyHandle;
    private static nint _sessionDisplayNotifyHandle;
    private static nint _winEventHook;
    private static nint _workerWDestroyHook;
    private static nint _watchedWorkerWHwnd;
    private static int _parentPid;
    private static bool _wtsRegistered;
    private static StaSynchronizationContext? _syncContext;

    // Retain static delegate references to prevent garbage collection crash in Win32 callbacks
    private static readonly DesktopNativeMethods.WndProc _wndProcDelegate = MessageWindowProc;
    private static readonly DesktopNativeMethods.WinEventDelegate _winEventDelegate = OnForegroundWindowChanged;
    private static readonly DesktopNativeMethods.WinEventDelegate _workerWDestroyDelegate = OnWorkerWDestroyed;

    public const string NamedPipeName = "LockscreenGif_WallpaperPlayer_Pipe";
    private static string _pipeName = NamedPipeName;
    private static readonly string PidFilePath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LockscreenGif",
        "wallpaper_player.pid"
    );

    /// <summary>
    /// Custom SynchronizationContext that marshals all async continuations back onto the STA message loop thread.
    /// This is strictly required by Microsoft Edge WebView2 COM interfaces.
    /// </summary>
    internal sealed class StaSynchronizationContext : SynchronizationContext
    {
        public const uint WM_DISPATCH = 0x8000 + 42; // WM_APP + 42
        private readonly nint _hwnd;
        private readonly int _staThreadId;
        private readonly ConcurrentQueue<(SendOrPostCallback Callback, object? State)> _queue = new();

        public StaSynchronizationContext(nint hwnd)
        {
            _hwnd = hwnd;
            _staThreadId = Environment.CurrentManagedThreadId;
        }

        public override void Post(SendOrPostCallback d, object? state)
        {
            _queue.Enqueue((d, state));
            if (_hwnd != 0)
            {
                DesktopNativeMethods.PostMessage(_hwnd, WM_DISPATCH, 0, 0);
            }
        }

        public override void Send(SendOrPostCallback d, object? state)
        {
            if (Environment.CurrentManagedThreadId == _staThreadId)
            {
                d(state);
                return;
            }

            using var mres = new ManualResetEventSlim(false);
            Exception? caught = null;

            Post(
                _ =>
                {
                    try
                    {
                        d(state);
                    }
                    catch (Exception ex)
                    {
                        caught = ex;
                    }
                    finally
                    {
                        mres.Set();
                    }
                },
                null
            );

            if (!mres.Wait(5000))
            {
                return;
            }

            if (caught != null)
            {
                throw new TargetInvocationException(caught);
            }
        }

        public Task InvokeAsync(Func<Task> asyncFunc)
        {
            var tcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            Post(
                async _ =>
                {
                    try
                    {
                        await asyncFunc();
                        tcs.SetResult(true);
                    }
                    catch (Exception ex)
                    {
                        tcs.SetException(ex);
                    }
                },
                null
            );
            return tcs.Task;
        }

        public void Drain()
        {
            while (_queue.TryDequeue(out var item))
            {
                try
                {
                    item.Callback(item.State);
                }
                catch (Exception ex)
                {
                    Console.WriteLine($"ERROR in STA dispatch: {ex.Message}");
                    Console.Out.Flush();
                }
            }
        }
    }

    /// <summary>
    /// Ensures the calling thread is attached to the interactive WinSta0\Default desktop.
    /// </summary>
    private static void EnsureDefaultDesktop()
    {
        try
        {
            var hDesk = DesktopNativeMethods.OpenDesktop("Default", 0, false, 0x01FF);
            if (hDesk != 0)
            {
                DesktopNativeMethods.SetThreadDesktop(hDesk);
            }
        }
        catch { }
    }

    /// <summary>
    /// Entry point for the isolated player process (--wallpaper-player).
    /// </summary>
    public static void Run(string[] args)
    {
        try
        {
            EnsureDefaultDesktop();

            // Configure EcoQoS / Efficiency Mode and BelowNormal priority for background wallpaper rendering
            try
            {
                using var currentProc = Process.GetCurrentProcess();
                currentProc.PriorityClass = ProcessPriorityClass.BelowNormal;

                var throttling = new DesktopNativeMethods.PROCESS_POWER_THROTTLING_STATE
                {
                    Version = DesktopNativeMethods.PROCESS_POWER_THROTTLING_CURRENT_VERSION,
                    ControlMask =
                        DesktopNativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED
                        | DesktopNativeMethods.PROCESS_POWER_THROTTLING_IGNORE_TIMER_RESOLUTION,
                    StateMask = DesktopNativeMethods.PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
                };
                DesktopNativeMethods.SetProcessInformation(
                    currentProc.Handle,
                    DesktopNativeMethods.ProcessPowerThrottling,
                    ref throttling,
                    (uint)Marshal.SizeOf<DesktopNativeMethods.PROCESS_POWER_THROTTLING_STATE>()
                );
            }
            catch { }

            _msgThreadId = DesktopNativeMethods.GetCurrentThreadId();
            _originalWallpaperPath = DesktopAttachHelper.GetCurrentWallpaperPath();
            WritePidFile();

            ParseArguments(args);

            // Register message window for Explorer and Display topology events
            CreateMessageWindow();

            // Install STA synchronization context so all async continuations remain on the STA thread
            _syncContext = new StaSynchronizationContext(_msgHwnd);
            SynchronizationContext.SetSynchronizationContext(_syncContext);

            // Setup input listener on stdin
            _ = Task.Run(ListenStdinAsync);

            // Setup named pipe server listener
            _ = Task.Run(ListenNamedPipeAsync);

            // Event-driven system/power/session/foreground monitors (zero idle polling timer)
            RegisterEventDrivenMonitors();

            // Parent-process watchdog: auto-restore and exit if main app dies unexpectedly
            if (_parentPid > 0)
            {
                _ = MonitorParentProcessAsync(_parentPid);
            }

            // 60-second heartbeat for Z-order, visibility, and playback liveness
            _heartbeatTimer = new System.Threading.Timer(
                _ => _syncContext?.Post(async _ => await LogHeartbeatAsync(), null),
                null,
                TimeSpan.FromSeconds(60),
                TimeSpan.FromSeconds(60)
            );

            // If an initial media path was supplied in args, post load immediately to the STA thread
            if (!string.IsNullOrWhiteSpace(_mediaPath))
            {
                _syncContext.Post(
                    async _ =>
                    {
                        await LoadMediaAsync(_mediaPath);
                    },
                    null
                );
            }

            // Enter Win32 message pump
            RunMessageLoop();
        }
        catch (Exception ex)
        {
            _exitReason = $"unhandled_exception:{ex.GetType().Name}";
            DesktopAttachHelper.LogAttach($"Player unhandled exception: {ex}");
            Console.WriteLine($"ERROR FATAL: {ex.Message}");
            Console.Out.Flush();
        }
        finally
        {
            _heartbeatTimer?.Dispose();
            _heartbeatTimer = null;
            DesktopAttachHelper.LogAttach($"Player exiting: reason={_exitReason}");
            Cleanup();
        }
    }

    private static void ParseArguments(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            var arg = args[i];
            if (i + 1 < args.Length)
            {
                if (string.Equals(arg, "--path", StringComparison.OrdinalIgnoreCase))
                {
                    _mediaPath = args[++i];
                }
                else if (string.Equals(arg, "--pipe", StringComparison.OrdinalIgnoreCase))
                {
                    _pipeName = args[++i];
                }
                else if (string.Equals(arg, "--layout", StringComparison.OrdinalIgnoreCase))
                {
                    if (Enum.TryParse<WallpaperLayoutMode>(args[++i], true, out var layout))
                    {
                        _layoutMode = layout;
                    }
                }
                else if (string.Equals(arg, "--volume", StringComparison.OrdinalIgnoreCase))
                {
                    if (double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out var vol))
                    {
                        _volume = Math.Clamp(vol, 0.0, 1.0);
                    }
                }
                else if (string.Equals(arg, "--muted", StringComparison.OrdinalIgnoreCase))
                {
                    if (bool.TryParse(args[++i], out var muted))
                    {
                        _isMuted = muted;
                    }
                }
                else if (string.Equals(arg, "--loop", StringComparison.OrdinalIgnoreCase))
                {
                    if (bool.TryParse(args[++i], out var loop))
                    {
                        _loop = loop;
                    }
                }
                else if (string.Equals(arg, "--fit", StringComparison.OrdinalIgnoreCase))
                {
                    if (Enum.TryParse<WallpaperFitMode>(args[++i], true, out var fit))
                    {
                        _fitMode = fit;
                    }
                }
                else if (string.Equals(arg, "--parent-pid", StringComparison.OrdinalIgnoreCase))
                {
                    if (int.TryParse(args[++i], out var parentPid) && parentPid > 0)
                    {
                        _parentPid = parentPid;
                    }
                }
                else if (string.Equals(arg, "--prefer-mpv", StringComparison.OrdinalIgnoreCase))
                {
                    if (bool.TryParse(args[++i], out var preferMpv))
                    {
                        _preferMpv = preferMpv;
                    }
                }
                else if (string.Equals(arg, "--keep-running-on-close", StringComparison.OrdinalIgnoreCase))
                {
                    if (bool.TryParse(args[++i], out var keepRunning))
                    {
                        _keepRunningOnClose = keepRunning;
                    }
                }
                else if (string.Equals(arg, "--speed", StringComparison.OrdinalIgnoreCase))
                {
                    if (double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out var speed))
                    {
                        _playbackSpeed = Math.Clamp(speed, 0.25, 4.0);
                    }
                }
            }
#if DEBUG
            if (string.Equals(arg, "--simulate-resume", StringComparison.OrdinalIgnoreCase))
            {
                _isSuspended = false;
                MarkWakeOrUnlockAndScheduleChecks("debug_simulate_resume");
            }
            else if (string.Equals(arg, "--simulate-display-off", StringComparison.OrdinalIgnoreCase))
            {
                _displayState = DisplayPowerState.Off;
                _isDisplayOff = true;
                ScheduleReconcile(0);
            }
#endif
        }
    }

    private static void WritePidFile()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PidFilePath)!);
            File.WriteAllText(PidFilePath, Process.GetCurrentProcess().Id.ToString(CultureInfo.InvariantCulture));
        }
        catch
        {
            // Ignore failure writing PID file
        }
    }

    private static void DeletePidFile()
    {
        try
        {
            if (File.Exists(PidFilePath))
            {
                File.Delete(PidFilePath);
            }
        }
        catch
        {
            // Ignore
        }
    }

    private static async Task LoadMediaAsync(string path)
    {
        lock (_stateLock)
        {
            if (_isExiting)
            {
                return;
            }
        }

        try
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                Console.WriteLine("ERROR Missing media path.");
                Console.Out.Flush();
                return;
            }

            var isWeb =
                path.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
                || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".html", StringComparison.OrdinalIgnoreCase);

            var isImage =
                path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase)
                || path.EndsWith(".bmp", StringComparison.OrdinalIgnoreCase);

            _wallpaperType = isWeb ? WallpaperType.Web : (isImage ? WallpaperType.Image : WallpaperType.Video);
            _mediaPath = path;

            // Ensure desktop host is located and initialized
            var hostTarget = DesktopAttachHelper.FindDesktopHost();
            if (hostTarget == null || hostTarget.ParentHwnd == 0)
            {
                Console.WriteLine("ERROR Unable to find or spawn WorkerW desktop host layer.");
                Console.Out.Flush();
                return;
            }
            _lastAttachTarget = hostTarget;

            // Tear down existing renderers
            await CleanRenderersAsync();
            CleanHostWindows();

            // Re-enumerate monitors
            var monitors = DesktopAttachHelper.GetMonitors();

            var useMpv = WallpaperEngineSelector.ShouldUseMpv(path, _preferMpv, webViewFailed: false);
            if (useMpv)
            {
                var verCheck = await MpvWallpaperPlayer.CheckMpvVersionAsync();
                if (!verCheck.Supported)
                {
                    DesktopAttachHelper.LogAttach(verCheck.Message ?? "mpv version unsupported; falling back to WebView2");
                    useMpv = false;
                }
            }

            if (_layoutMode == WallpaperLayoutMode.SpanAllMonitors || monitors.Count == 0)
            {
                var (left, top, width, height) = DesktopAttachHelper.GetVirtualScreenBounds();
                var hostWin = new WallpaperHostWindow();
                var ok = useMpv
                    ? hostWin.CreateAsChildAndAttach(hostTarget, left, top, width, height)
                    : hostWin.Create(left, top, width, height);
                if (!ok)
                {
                    Console.WriteLine("ERROR Failed to create host window.");
                    Console.Out.Flush();
                    return;
                }
                _hostWindows.Add(hostWin);
            }
            else // Duplicate or Single
            {
                foreach (var monitor in monitors)
                {
                    var hostWin = new WallpaperHostWindow();
                    var ok = useMpv
                        ? hostWin.CreateAsChildAndAttach(hostTarget, monitor.Left, monitor.Top, monitor.Width, monitor.Height)
                        : hostWin.Create(monitor.Left, monitor.Top, monitor.Width, monitor.Height);
                    if (ok)
                    {
                        _hostWindows.Add(hostWin);
                    }
                    if (_layoutMode == WallpaperLayoutMode.SingleMonitor)
                    {
                        break;
                    }
                }
            }

            var item = new WallpaperItem
            {
                SourcePathOrUrl = path,
                Title = Path.GetFileNameWithoutExtension(path),
                Type = _wallpaperType,
                FitMode = _fitMode,
                Volume = _volume,
                IsMuted = _isMuted,
                Loop = _loop,
                PlaybackSpeed = _playbackSpeed,
                Appearance = _appearance,
            };

            for (var i = 0; i < _hostWindows.Count; i++)
            {
                var hostWin = _hostWindows[i];
                DesktopNativeMethods.GetClientRect(hostWin.Hwnd, out var rc);
                var width = rc.Right - rc.Left;
                var height = rc.Bottom - rc.Top;

                bool AttachHostWindow()
                {
                    if (_layoutMode == WallpaperLayoutMode.SpanAllMonitors || monitors.Count == 0)
                    {
                        var (left, top, spanW, spanH) = DesktopAttachHelper.GetVirtualScreenBounds();
                        return hostWin.AttachToDesktop(hostTarget, left, top, spanW, spanH);
                    }
                    var monitor = monitors[Math.Min(i, monitors.Count - 1)];
                    return hostWin.AttachToDesktop(hostTarget, monitor.Left, monitor.Top, monitor.Width, monitor.Height);
                }

                async Task<bool> AttachHostWindowWithRetryAsync()
                {
                    int[] delaysMs = [0, 800, 1600];
                    for (var attempt = 0; attempt < delaysMs.Length; attempt++)
                    {
                        if (delaysMs[attempt] > 0)
                        {
                            await Task.Delay(delaysMs[attempt]);
                            var refreshed = DesktopAttachHelper.FindDesktopHost();
                            if (refreshed != null && refreshed.ParentHwnd != 0)
                            {
                                hostTarget = refreshed;
                                _lastAttachTarget = refreshed;
                            }
                        }

                        if (AttachHostWindow())
                        {
                            if (attempt > 0)
                            {
                                DesktopAttachHelper.LogAttach($"AttachHostWindow succeeded on retry attempt {attempt + 1}");
                            }
                            return true;
                        }

                        DesktopAttachHelper.LogAttach($"AttachHostWindow failed (attempt {attempt + 1}/{delaysMs.Length})");
                    }
                    return false;
                }

                IWallpaperRenderer renderer;
                if (useMpv)
                {
                    if (!hostWin.IsAttached)
                    {
                        await CleanRenderersAsync();
                        CleanHostWindows();
                        DesktopAttachHelper.RestoreWallpaper(_originalWallpaperPath);
                        Console.WriteLine("ERROR Failed to attach wallpaper host window to the desktop layer.");
                        Console.Out.Flush();
                        return;
                    }
                    try
                    {
                        var mpvRenderer = await CreateAndStartMpvRendererAsync(hostWin.Hwnd, item);
                        DesktopAttachHelper.LogAttach("Renderer selected: mpv");
                        var mpvDiag = await mpvRenderer.GetDiagnosticsSummaryAsync();
                        DesktopAttachHelper.LogAttach($"mpv startup diagnostics: {mpvDiag}");
                        DesktopAttachHelper.LogWindowHierarchyDump(hostWin.Hwnd, mpvRenderer.ProcessId, "after_attach");
                        renderer = mpvRenderer;
                    }
                    catch (Exception mpvEx)
                    {
                        DesktopAttachHelper.LogAttach($"mpv failed to start ({mpvEx.Message}); falling back to WebView2.");
                        var webRenderer = new WebView2WallpaperRenderer();
                        webRenderer.ProcessFailed += OnWebView2ProcessFailed;
                        await webRenderer.InitializeAsync(hostWin.Hwnd, 0, 0, width, height);
                        await webRenderer.LoadAsync(item);
                        await webRenderer.SetFitModeAsync(_fitMode);
                        await webRenderer.SetVolumeAsync(_volume);
                        await webRenderer.SetMutedAsync(_isMuted);
                        await webRenderer.SetPlaybackRateAsync(_playbackSpeed);
                        if (!_appearance.IsNeutral)
                        {
                            await webRenderer.SetAppearanceAsync(_appearance);
                        }
                        DesktopNativeMethods.GetClientRect(hostWin.Hwnd, out var fallbackRc);
                        await webRenderer.SetBoundsAsync(0, 0, fallbackRc.Right - fallbackRc.Left, fallbackRc.Bottom - fallbackRc.Top);
                        DesktopAttachHelper.LogAttach("Renderer selected: WebView2 (fallback from mpv)");
                        renderer = webRenderer;
                    }
                }
                else
                {
                    try
                    {
                        // Initialize and load WebView2 on the top-level HWND BEFORE cross-process SetParent(Progman).
                        var webRenderer = new WebView2WallpaperRenderer();
                        webRenderer.ProcessFailed += OnWebView2ProcessFailed;
                        await webRenderer.InitializeAsync(hostWin.Hwnd, 0, 0, width, height);
                        await webRenderer.LoadAsync(item);
                        await webRenderer.SetFitModeAsync(_fitMode);
                        await webRenderer.SetVolumeAsync(_volume);
                        await webRenderer.SetMutedAsync(_isMuted);
                        await webRenderer.SetPlaybackRateAsync(_playbackSpeed);
                        if (!_appearance.IsNeutral)
                        {
                            await webRenderer.SetAppearanceAsync(_appearance);
                        }
                        DesktopAttachHelper.LogAttach("WebView2 init completed before attach");

                        if (!await AttachHostWindowWithRetryAsync())
                        {
                            await webRenderer.DisposeAsync();
                            await CleanRenderersAsync();
                            CleanHostWindows();
                            DesktopAttachHelper.RestoreWallpaper(_originalWallpaperPath);
                            Console.WriteLine("ERROR Failed to attach wallpaper host window to the desktop layer.");
                            Console.Out.Flush();
                            return;
                        }

                        DesktopNativeMethods.GetClientRect(hostWin.Hwnd, out var postAttachRc);
                        await webRenderer.SetBoundsAsync(
                            0,
                            0,
                            postAttachRc.Right - postAttachRc.Left,
                            postAttachRc.Bottom - postAttachRc.Top
                        );
                        DesktopAttachHelper.LogAttach("Renderer selected: WebView2");
                        renderer = webRenderer;
                    }
                    catch (Exception webEx) when (WallpaperEngineSelector.ShouldUseMpv(path, _preferMpv, webViewFailed: true))
                    {
                        DesktopAttachHelper.LogAttach($"WebView2 playback failed ({webEx.Message}); falling back to mpv.");
                        Console.WriteLine("NOTICE WebView2 could not play this file; switched to mpv.");
                        Console.Out.Flush();
                        if (!hostWin.IsAttached && !AttachHostWindow())
                        {
                            await CleanRenderersAsync();
                            CleanHostWindows();
                            DesktopAttachHelper.RestoreWallpaper(_originalWallpaperPath);
                            Console.WriteLine("ERROR Failed to attach wallpaper host window to the desktop layer.");
                            Console.Out.Flush();
                            return;
                        }
                        renderer = await CreateAndStartMpvRendererAsync(hostWin.Hwnd, item);
                    }
                }

                hostWin.SizeChanged += (newW, newH) =>
                {
                    _syncContext?.Post(async _ => await renderer.SetBoundsAsync(0, 0, newW, newH), null);
                };
                _renderers.Add(renderer);
            }

            _isPlaying = true;
            _isPaused = false;
            _isAutoPaused = false;

            HookWorkerWDestroy(hostTarget);

            Console.WriteLine("READY");
            Console.Out.Flush();

            // Allow initial frame paint before evaluating auto-pause rules.
            await Task.Delay(350);
            EvaluatePerformanceRules();
        }
        catch (Exception ex)
        {
            Console.WriteLine($"ERROR Failed to load media: {ex}");
            Console.Out.Flush();
        }
    }

    private static async Task ProcessCommandAsync(string commandLine, TextWriter responseWriter)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
        {
            return;
        }

        var parts = commandLine.Trim().Split(' ', 2, StringSplitOptions.RemoveEmptyEntries);
        var verb = parts[0].ToUpperInvariant();
        var arg = parts.Length > 1 ? parts[1].Trim() : string.Empty;

        switch (verb)
        {
            case "LOAD":
                _mpvRestartTimestamps.Clear();
                _webViewCrashCount = 0;
                await LoadMediaAsync(arg);
                await responseWriter.WriteLineAsync("OK LOAD");
                break;

            case "PREFER_MPV":
                if (bool.TryParse(arg, out var preferMpv))
                {
                    _preferMpv = preferMpv;
                }
                await responseWriter.WriteLineAsync("OK PREFER_MPV");
                break;

            case "KEEP_RUNNING":
                if (bool.TryParse(arg, out var keepRunning))
                {
                    _keepRunningOnClose = keepRunning;
                }
                await responseWriter.WriteLineAsync("OK KEEP_RUNNING");
                break;

            case "PAUSE":
                await PauseAsync();
                await responseWriter.WriteLineAsync("OK PAUSE");
                break;

            case "RESUME":
                await ResumeAsync();
                await responseWriter.WriteLineAsync("OK RESUME");
                break;

            case "PAUSE_MONITORS":
                if (!_isPaused && !_isAutoPaused && _renderers.Count > 1)
                {
                    var covered = new HashSet<int>();
                    if (!string.Equals(arg, "none", StringComparison.OrdinalIgnoreCase))
                    {
                        foreach (var part in arg.Split(',', StringSplitOptions.RemoveEmptyEntries))
                        {
                            if (int.TryParse(part, NumberStyles.Integer, CultureInfo.InvariantCulture, out var idx))
                            {
                                covered.Add(idx);
                            }
                        }
                    }

                    for (int i = 0; i < _renderers.Count; i++)
                    {
                        if (covered.Contains(i))
                        {
                            await _renderers[i].PauseAsync();
                        }
                        else if (!_renderers[i].IsPlaying)
                        {
                            await _renderers[i].ResumeAsync();
                        }
                    }
                }
                await responseWriter.WriteLineAsync("OK PAUSE_MONITORS");
                break;

            case "VOLUME":
                if (double.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out var vol))
                {
                    _volume = Math.Clamp(vol > 1.0 ? vol / 100.0 : vol, 0.0, 1.0);
                    foreach (var r in _renderers)
                    {
                        await r.SetVolumeAsync(_volume);
                    }
                    await responseWriter.WriteLineAsync("OK VOLUME");
                }
                else
                {
                    await responseWriter.WriteLineAsync("ERROR Invalid volume parameter");
                }
                break;

            case "MUTE":
                if (bool.TryParse(arg, out var muted))
                {
                    _isMuted = muted;
                    foreach (var r in _renderers)
                    {
                        await r.SetMutedAsync(_isMuted);
                    }
                    await responseWriter.WriteLineAsync("OK MUTE");
                }
                else
                {
                    await responseWriter.WriteLineAsync("ERROR Invalid mute parameter");
                }
                break;

            case "GET_HWDEC":
                var mpv = _renderers.OfType<MpvWallpaperPlayer>().FirstOrDefault();
                if (mpv != null)
                {
                    var hwdec = await mpv.GetHwdecAsync() ?? "unknown";
                    await responseWriter.WriteLineAsync($"OK {hwdec}");
                }
                else
                {
                    await responseWriter.WriteLineAsync("OK none");
                }
                break;

            case "LOOP":
                if (bool.TryParse(arg, out var loop))
                {
                    _loop = loop;
                    await responseWriter.WriteLineAsync("OK LOOP");
                }
                break;

            case "FIT":
                if (Enum.TryParse<WallpaperFitMode>(arg, true, out var fit))
                {
                    _fitMode = fit;
                    foreach (var r in _renderers)
                    {
                        await r.SetFitModeAsync(_fitMode);
                    }
                    await responseWriter.WriteLineAsync("OK FIT");
                }
                break;

            case "SPEED":
                if (double.TryParse(arg, NumberStyles.Float, CultureInfo.InvariantCulture, out var speed))
                {
                    _playbackSpeed = Math.Clamp(speed, 0.25, 4.0);
                    foreach (var r in _renderers)
                    {
                        await r.SetPlaybackRateAsync(_playbackSpeed);
                    }
                    await responseWriter.WriteLineAsync("OK SPEED");
                }
                break;

            case "FPS":
                if (int.TryParse(arg, NumberStyles.Integer, CultureInfo.InvariantCulture, out var maxFps))
                {
                    var clampedFps = Math.Clamp(maxFps, 15, 144);
                    foreach (var r in _renderers)
                    {
                        await r.SetMaxFpsAsync(clampedFps);
                    }
                    await responseWriter.WriteLineAsync("OK FPS");
                }
                break;

            case "APPEARANCE":
                {
                    var appearanceArgs = arg.Split(' ', StringSplitOptions.RemoveEmptyEntries);
                    if (
                        appearanceArgs.Length == 5
                        && double.TryParse(appearanceArgs[0], NumberStyles.Float, CultureInfo.InvariantCulture, out var dim)
                        && double.TryParse(appearanceArgs[1], NumberStyles.Float, CultureInfo.InvariantCulture, out var sat)
                        && double.TryParse(appearanceArgs[2], NumberStyles.Float, CultureInfo.InvariantCulture, out var spd)
                        && double.TryParse(appearanceArgs[3], NumberStyles.Float, CultureInfo.InvariantCulture, out var fx)
                        && double.TryParse(appearanceArgs[4], NumberStyles.Float, CultureInfo.InvariantCulture, out var fy)
                    )
                    {
                        _appearance = new WallpaperAppearance(dim, sat, spd, fx, fy).Clamped();
                        _playbackSpeed = _appearance.Speed;
                        foreach (var r in _renderers)
                        {
                            await r.SetAppearanceAsync(_appearance);
                        }
                        await responseWriter.WriteLineAsync("OK APPEARANCE");
                    }
                    else
                    {
                        await responseWriter.WriteLineAsync("ERROR Invalid APPEARANCE args");
                    }
                }
                break;

            case "WEB_MSG":
                foreach (var r in _renderers)
                {
                    if (r is WebView2WallpaperRenderer webRenderer)
                    {
                        await webRenderer.PostWebMessageAsJsonAsync(arg);
                    }
                }
                await responseWriter.WriteLineAsync("OK WEB_MSG");
                break;

            case "STATUS":
                var status = _isPlaying ? (_isPaused || _isAutoPaused ? "PAUSED" : "PLAYING") : "STOPPED";
                await responseWriter.WriteLineAsync($"STATUS {status} {_mediaPath ?? ""}");
                break;

            case "PING":
                await responseWriter.WriteLineAsync("PONG");
                break;

            case "CLOSE":
                await responseWriter.WriteLineAsync("OK CLOSE");
                await responseWriter.FlushAsync();
                RequestExit("pipe_close");
                break;

            default:
                await responseWriter.WriteLineAsync($"ERROR Unknown command: {verb}");
                break;
        }

        await responseWriter.FlushAsync();
    }

    private static async Task PauseAsync()
    {
        _isPaused = true;
        _playerQos.SetThreadById(_staThreadId, ThreadQosMode.Eco);
        foreach (var r in _renderers)
        {
            await r.PauseAsync();
        }
    }

    private static async Task ResumeAsync()
    {
        _isPaused = false;
        _playerQos.SetThreadById(_staThreadId, ThreadQosMode.Managed);
        foreach (var r in _renderers)
        {
            await r.ResumeAsync();
        }
    }

    private static async Task ListenStdinAsync()
    {
        try
        {
            using var reader = Console.In;
            while (!_isExiting)
            {
                var line = await reader.ReadLineAsync();
                if (line == null)
                {
                    // Stdin closed. Wallpaper keeps playing.
                    break;
                }
                if (_syncContext != null)
                {
                    await _syncContext.InvokeAsync(async () =>
                    {
                        await ProcessCommandAsync(line, Console.Out);
                    });
                }
            }
        }
        catch
        {
            // Ignore stdin read errors
        }
    }

    private static async Task ListenNamedPipeAsync()
    {
        while (!_isExiting)
        {
            try
            {
                using var pipe = new NamedPipeServerStream(
                    _pipeName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous
                );

                await pipe.WaitForConnectionAsync();

                using var reader = new StreamReader(pipe, Encoding.UTF8, false, 1024, leaveOpen: true);
                using var writer = new StreamWriter(pipe, Encoding.UTF8, 1024, leaveOpen: true) { AutoFlush = true };

                while (pipe.IsConnected && !_isExiting)
                {
                    var line = await reader.ReadLineAsync();
                    if (line == null)
                    {
                        break;
                    }
                    if (_syncContext != null)
                    {
                        var invokeTask = _syncContext.InvokeAsync(async () =>
                        {
                            await ProcessCommandAsync(line, writer);
                        });
                        await Task.WhenAny(invokeTask, Task.Delay(4000));
                    }
                }
            }
            catch (IOException)
            {
                // Client disconnected or timed out; immediately accept next connection.
            }
            catch
            {
                await Task.Delay(100);
            }
        }
    }

    private static async Task MonitorParentProcessAsync(int parentPid)
    {
        try
        {
            using var parentProc = Process.GetProcessById(parentPid);
            await parentProc.WaitForExitAsync();
        }
        catch { }

        if (!_isExiting && !_keepRunningOnClose)
        {
            DesktopAttachHelper.LogAttach($"Parent process {parentPid} exited unexpectedly; restoring desktop and exiting player.");
            RequestExit("parent_exit");
        }
    }

    private static void HookWorkerWDestroy(DesktopAttachTarget target)
    {
        if (_workerWDestroyHook != 0)
        {
            DesktopNativeMethods.UnhookWinEvent(_workerWDestroyHook);
            _workerWDestroyHook = 0;
        }

        _watchedWorkerWHwnd = target.IsRaisedDesktop ? target.WorkerWHwnd : 0;
        if (_watchedWorkerWHwnd == 0)
        {
            return;
        }

        var tid = DesktopNativeMethods.GetWindowThreadProcessId(_watchedWorkerWHwnd, out _);
        if (tid != 0)
        {
            _workerWDestroyHook = DesktopNativeMethods.SetWinEventHook(
                DesktopNativeMethods.EVENT_OBJECT_DESTROY,
                DesktopNativeMethods.EVENT_OBJECT_DESTROY,
                0,
                _workerWDestroyDelegate,
                0,
                tid,
                DesktopNativeMethods.WINEVENT_OUTOFCONTEXT
            );
        }
    }

    private static void OnWorkerWDestroyed(
        nint hWinEventHook,
        uint eventType,
        nint hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime
    )
    {
        if (!_isExiting && _watchedWorkerWHwnd != 0 && hwnd == _watchedWorkerWHwnd)
        {
            DesktopAttachHelper.LogAttach($"Watched WorkerW=0x{hwnd:X} destroyed; re-attaching wallpaper.");
            EnsureCurrentHostZOrder("workerw_destroyed");
            ReattachOrReloadOnDesktop(150, "workerw_destroyed");
        }
    }

    private static void RegisterEventDrivenMonitors()
    {
        if (_msgHwnd != 0)
        {
            _wtsRegistered = DesktopNativeMethods.WTSRegisterSessionNotification(_msgHwnd, DesktopNativeMethods.NOTIFY_FOR_THIS_SESSION);
            var displayGuid = DesktopNativeMethods.GUID_CONSOLE_DISPLAY_STATE;
            _powerNotifyHandle = DesktopNativeMethods.RegisterPowerSettingNotification(_msgHwnd, ref displayGuid, 0);
            var sessionDisplayGuid = DesktopNativeMethods.GUID_SESSION_DISPLAY_STATUS;
            _sessionDisplayNotifyHandle = DesktopNativeMethods.RegisterPowerSettingNotification(_msgHwnd, ref sessionDisplayGuid, 0);
        }

        _winEventHook = DesktopNativeMethods.SetWinEventHook(
            DesktopNativeMethods.EVENT_SYSTEM_FOREGROUND,
            DesktopNativeMethods.EVENT_SYSTEM_FOREGROUND,
            0,
            _winEventDelegate,
            0,
            0,
            DesktopNativeMethods.WINEVENT_OUTOFCONTEXT
        );

        try
        {
            Windows.System.Power.PowerManager.EnergySaverStatusChanged += OnPowerManagerChanged;
            Windows.System.Power.PowerManager.PowerSupplyStatusChanged += OnPowerManagerChanged;
        }
        catch { }
    }

    private static void OnPowerManagerChanged(object? sender, object e) => EvaluatePerformanceRules();

    private static void OnForegroundWindowChanged(
        nint hWinEventHook,
        uint eventType,
        nint hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime
    ) => EvaluatePerformanceRules();

    private static void ScheduleReconcile(int debounceMs = 500)
    {
        if (_isExiting)
        {
            return;
        }

        _reconcileDebounceTimer ??= new System.Threading.Timer(
            _ => _syncContext?.Post(async _ => await ReconcileRuntimeStateAsync(), null),
            null,
            Timeout.Infinite,
            Timeout.Infinite
        );
        _reconcileDebounceTimer.Change(Math.Max(0, debounceMs), Timeout.Infinite);
    }

    private static void MarkWakeOrUnlockAndScheduleChecks(string reason)
    {
        _lastWakeOrUnlockUtc = DateTimeOffset.UtcNow;
        _displayOnFallbackTimer ??= new System.Threading.Timer(
            _ =>
            {
                _displayState = WallpaperRuntimePolicy.ResolveDisplayStateAfterWake(
                    _displayState,
                    _lastWakeOrUnlockUtc,
                    DateTimeOffset.UtcNow
                );
                _isDisplayOff = _displayState is DisplayPowerState.Off or DisplayPowerState.Dimmed;
                WallpaperPowerTimelineLog.Write("POWER", $"display_on_fallback state={_displayState}");
                ScheduleReconcile(0);
            },
            null,
            Timeout.Infinite,
            Timeout.Infinite
        );
        _displayOnFallbackTimer.Change(3000, Timeout.Infinite);

        SchedulePostWakeHealthChecks(reason);
        ScheduleReconcile(500);
    }

    private static void SchedulePostWakeHealthChecks(string reason)
    {
        _healthCheck1Timer ??= new System.Threading.Timer(
            _ => _syncContext?.Post(async _ => await RunHealthCheckAsync($"{reason}+1s"), null),
            null,
            Timeout.Infinite,
            Timeout.Infinite
        );
        _healthCheck4Timer ??= new System.Threading.Timer(
            _ => _syncContext?.Post(async _ => await RunHealthCheckAsync($"{reason}+4s"), null),
            null,
            Timeout.Infinite,
            Timeout.Infinite
        );
        _healthCheck10Timer ??= new System.Threading.Timer(
            _ => _syncContext?.Post(async _ => await RunHealthCheckAsync($"{reason}+10s"), null),
            null,
            Timeout.Infinite,
            Timeout.Infinite
        );

        _healthCheck1Timer.Change(1000, Timeout.Infinite);
        _healthCheck4Timer.Change(4000, Timeout.Infinite);
        _healthCheck10Timer.Change(10000, Timeout.Infinite);
    }

    private static async Task RunHealthCheckAsync(string tag)
    {
        if (_isExiting || _isParked || string.IsNullOrWhiteSpace(_mediaPath))
        {
            return;
        }

        var healthy = await IsEngineHealthyAsync();
        WallpaperPowerTimelineLog.Write("HEALTH", $"check tag={tag} healthy={healthy}");
        if (!healthy && !_recoveryLadder.IsExhausted)
        {
            var result = await _recoveryLadder.ExecuteAsync(new PlayerRecoveryTarget());
            WallpaperPowerTimelineLog.Write(
                "RECOVERY",
                $"ladder_result recovered={result.Recovered} step={result.SucceededAtStep} gaveUp={result.GaveUp} backoffMs={result.BackoffAppliedMs}"
            );
            if (result.GaveUp)
            {
                Console.WriteLine("ERROR Wallpaper stopped. Restart");
                Console.Out.Flush();
            }
        }
    }

    private static async Task<bool> IsEngineHealthyAsync()
    {
        if (_hostWindows.Count == 0 || _renderers.Count == 0)
        {
            return false;
        }

        foreach (var host in _hostWindows)
        {
            if (host.Hwnd == 0 || !DesktopNativeMethods.IsWindowVisible(host.Hwnd))
            {
                return false;
            }
        }

        foreach (var r in _renderers)
        {
            if (r is MpvWallpaperPlayer mpv && mpv.HasExited)
            {
                return false;
            }
        }

        return await Task.FromResult(true);
    }

    private sealed class PlayerRecoveryTarget : IWallpaperRecoveryTarget
    {
        public Task<bool> TryRePlaceAndFixZOrderAsync(CancellationToken ct)
        {
            EnsureCurrentHostZOrder("recovery_zorder");
            return Task.FromResult(_hostWindows.Count > 0);
        }

        public Task<bool> TryReAttachToDesktopAsync(CancellationToken ct)
        {
            var target = DesktopAttachHelper.FindDesktopHost();
            if (target is null || _hostWindows.Count == 0)
            {
                return Task.FromResult(false);
            }

            _lastAttachTarget = target;
            var monitors = DesktopAttachHelper.GetMonitors();
            var allOk = true;
            for (var i = 0; i < _hostWindows.Count; i++)
            {
                var hostWin = _hostWindows[i];
                bool ok;
                if (_layoutMode == WallpaperLayoutMode.SpanAllMonitors || monitors.Count == 0)
                {
                    var (left, top, spanW, spanH) = DesktopAttachHelper.GetVirtualScreenBounds();
                    ok = hostWin.AttachToDesktop(target, left, top, spanW, spanH);
                }
                else
                {
                    var monitor = monitors[Math.Min(i, monitors.Count - 1)];
                    ok = hostWin.AttachToDesktop(target, monitor.Left, monitor.Top, monitor.Width, monitor.Height);
                }
                allOk &= ok;
            }
            return Task.FromResult(allOk);
        }

        public async Task<bool> TryReloadContentAsync(CancellationToken ct)
        {
            if (string.IsNullOrWhiteSpace(_mediaPath))
            {
                return false;
            }

            await LoadMediaAsync(_mediaPath);
            return _renderers.Count > 0;
        }

        public async Task<bool> TryRestartPlayerProcessAsync(CancellationToken ct) => await TryReloadContentAsync(ct);

        public async Task<bool> TryRecreateEngineAsync(CancellationToken ct)
        {
            await CleanRenderersAsync();
            CleanHostWindows();
            return await TryReloadContentAsync(ct);
        }

        public Task<bool> IsHealthyAsync(CancellationToken ct) => IsEngineHealthyAsync();
    }

    private static void EvaluatePerformanceRules() => ScheduleReconcile(500);

    private static async Task ReconcileRuntimeStateAsync()
    {
        if (_isExiting || (!_isPlaying && !_isParked))
        {
            return;
        }

        await _reconcileGate.WaitAsync();
        try
        {
            if (_isExiting || (!_isPlaying && !_isParked))
            {
                return;
            }

            _displayState = WallpaperRuntimePolicy.ResolveDisplayStateAfterWake(_displayState, _lastWakeOrUnlockUtc, DateTimeOffset.UtcNow);
            _isDisplayOff = _displayState is DisplayPowerState.Off or DisplayPowerState.Dimmed;

            var isScreenOffOrLocked = _isSessionLocked || _isDisplayOff;
            if (isScreenOffOrLocked)
            {
                _screenOffOrLockedSinceUtc ??= DateTimeOffset.UtcNow;
                _parkDelayTimer ??= new System.Threading.Timer(_ => ScheduleReconcile(0), null, Timeout.Infinite, Timeout.Infinite);
                _parkDelayTimer.Change(121_000, Timeout.Infinite);
            }
            else
            {
                _screenOffOrLockedSinceUtc = null;
                _parkDelayTimer?.Change(Timeout.Infinite, Timeout.Infinite);
            }

            var offDurationSec = _screenOffOrLockedSinceUtc.HasValue
                ? (DateTimeOffset.UtcNow - _screenOffOrLockedSinceUtc.Value).TotalSeconds
                : 0.0;

            var onBattery = false;
            var saverOn = false;
            try
            {
                saverOn = Windows.System.Power.PowerManager.EnergySaverStatus == Windows.System.Power.EnergySaverStatus.On;
                onBattery = Windows.System.Power.PowerManager.PowerSupplyStatus != Windows.System.Power.PowerSupplyStatus.Adequate;
            }
            catch
            {
                if (DesktopNativeMethods.GetSystemPowerStatus(out var powerStatus))
                {
                    onBattery = powerStatus.ACLineStatus == 0;
                    saverOn = powerStatus.SystemStatusFlag == 1;
                }
            }

            var snapshot = new WallpaperRuntimeSnapshot(
                UserPaused: _isPaused,
                SessionLocked: _isSessionLocked,
                DisplayState: _displayState,
                Suspended: _isSuspended,
                RemoteDisconnected: _isRemoteSession || DesktopNativeMethods.GetSystemMetrics(DesktopNativeMethods.SM_REMOTESESSION) != 0,
                OnBattery: onBattery,
                BatterySaver: saverOn,
                UserIdleSeconds: 0,
                AwayThresholdSeconds: null,
                PauseOnBattery: true,
                PauseInBatterySaver: true,
                PauseWhenLockedOrDisplayOff: true,
                PauseWhenDesktopCovered: false,
                PauseWhenFullscreenAppActive: true,
                DesktopCovered: false,
                FullscreenApp: IsForegroundAppFullscreen(),
                EngineHealthy: _isParked || await IsEngineHealthyAsync(),
                FreeResourcesWhenScreenOffOrLocked: true,
                ScreenOffOrLockedDurationSeconds: offDurationSec
            );

            var decision = WallpaperRuntimePolicy.Reconcile(snapshot, _recoveryLadder.IsExhausted);

            if (decision.ShouldParkEngine && !_isParked)
            {
                _isParked = true;
                _isAutoPaused = true;
                WallpaperPowerTimelineLog.Write("STATE", $"park reason={decision.PauseReason}");
                _playerQos.SetThreadById(_staThreadId, ThreadQosMode.Eco);
                await CleanRenderersAsync();
                CleanHostWindows();
                return;
            }

            if (!decision.ShouldParkEngine && _isParked && !string.IsNullOrWhiteSpace(_mediaPath))
            {
                _isParked = false;
                WallpaperPowerTimelineLog.Write("STATE", "unpark_restore");
                await LoadMediaAsync(_mediaPath);
            }

            if (decision.ShouldPauseRenderer && !_isAutoPaused)
            {
                _isAutoPaused = true;
                WallpaperPowerTimelineLog.Write("STATE", $"auto_pause reason={decision.PauseReason}");
                _playerQos.SetThreadById(_staThreadId, ThreadQosMode.Eco);
                foreach (var r in _renderers)
                {
                    await r.PauseAsync();
                }
            }
            else if (!decision.ShouldPauseRenderer && _isAutoPaused && !_isPaused)
            {
                _isAutoPaused = false;
                WallpaperPowerTimelineLog.Write("STATE", "auto_resume all_blockers_cleared");
                _playerQos.SetThreadById(_staThreadId, ThreadQosMode.Managed);
                foreach (var r in _renderers)
                {
                    await r.ResumeAsync();
                }
            }
        }
        finally
        {
            _reconcileGate.Release();
        }
    }

    private static bool IsForegroundAppFullscreen()
    {
        var fgWnd = DesktopNativeMethods.GetForegroundWindow();
        if (fgWnd == 0)
        {
            return false;
        }

        DesktopNativeMethods.GetWindowThreadProcessId(fgWnd, out var pid);
        if (pid == (uint)Environment.ProcessId)
        {
            return false;
        }

        var sb = new StringBuilder(256);
        DesktopNativeMethods.GetClassName(fgWnd, sb, sb.Capacity);
        var cls = sb.ToString();
        if (cls is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd")
        {
            return false;
        }

        if (!DesktopNativeMethods.GetWindowRect(fgWnd, out var rcWin))
        {
            return false;
        }

        var hMon = DesktopNativeMethods.MonitorFromWindow(
            fgWnd,
            2 /* MONITOR_DEFAULTTONEAREST */
        );
        if (hMon == 0)
        {
            return false;
        }

        var mi = new DesktopNativeMethods.MONITORINFOEX { cbSize = Marshal.SizeOf<DesktopNativeMethods.MONITORINFOEX>() };
        if (DesktopNativeMethods.GetMonitorInfo(hMon, ref mi))
        {
            var isCovering =
                rcWin.Left <= mi.rcMonitor.Left
                && rcWin.Top <= mi.rcMonitor.Top
                && rcWin.Right >= mi.rcMonitor.Right
                && rcWin.Bottom >= mi.rcMonitor.Bottom;

            if (isCovering)
            {
                var style = (long)DesktopNativeMethods.GetWindowLongPtr(fgWnd, DesktopNativeMethods.GWL_STYLE);
                var isBorderless =
                    (
                        style & 0x00C00000 /* WS_CAPTION */
                    ) != 0x00C00000;
                return isBorderless;
            }
        }

        return false;
    }

    private static void CreateMessageWindow()
    {
        var className = "LockscreenGif_PlayerMsgWnd_" + Guid.NewGuid().ToString("N")[..8];
        var hInstance = DesktopNativeMethods.GetModuleHandle(null);

        var wndClass = new DesktopNativeMethods.WNDCLASSEX
        {
            cbSize = (uint)Marshal.SizeOf(typeof(DesktopNativeMethods.WNDCLASSEX)),
            lpfnWndProc = Marshal.GetFunctionPointerForDelegate(_wndProcDelegate),
            hInstance = hInstance,
            lpszClassName = className,
        };

        DesktopNativeMethods.RegisterClassEx(ref wndClass);

        _msgHwnd = DesktopNativeMethods.CreateWindowEx(
            0,
            className,
            "LockscreenGif Player Message Receiver",
            0,
            0,
            0,
            0,
            0,
            0,
            0,
            hInstance,
            0
        );
    }

    private static readonly uint _wmTaskbarCreated = DesktopNativeMethods.RegisterWindowMessage("TaskbarCreated");
    private static uint _prevExplorerPid = GetTaskbarExplorerPid();
    private static DateTime _lastExplorerRestartUtc = DateTime.MinValue;

    private static uint GetTaskbarExplorerPid()
    {
        var taskbar = DesktopNativeMethods.FindWindow("Shell_TrayWnd", null);
        if (taskbar == 0)
        {
            return 0;
        }
        DesktopNativeMethods.GetWindowThreadProcessId(taskbar, out var pid);
        return pid;
    }

    private static void EnsureCurrentHostZOrder(string reason)
    {
        if (_isExiting)
        {
            return;
        }

        var target = _lastAttachTarget ?? DesktopAttachHelper.FindDesktopHost();
        if (target != null)
        {
            _lastAttachTarget = target;
            var primaryHost = _hostWindows.Count > 0 ? _hostWindows[0].Hwnd : 0;
            DesktopAttachHelper.EnsureWorkerWZOrder(target, primaryHost);
            DesktopAttachHelper.LogAttach($"Z-order refreshed: reason={reason}, host=0x{primaryHost:X}, workerW=0x{target.WorkerWHwnd:X}");
        }
    }

    private static async Task LogHeartbeatAsync()
    {
        if (_isExiting || !_isPlaying || _hostWindows.Count == 0)
        {
            return;
        }

        var hostWin = _hostWindows[0];
        var visible = hostWin.Hwnd != 0 && DesktopNativeMethods.IsWindowVisible(hostWin.Hwnd);
        var zOrder = DesktopAttachHelper.GetHostZOrderSummary(hostWin.Hwnd, out var workerWAboveHost);

        string playbackSummary = "renderer=non-web";
        var mpvRenderer = _renderers.OfType<MpvWallpaperPlayer>().FirstOrDefault();
        var webRenderer = _renderers.OfType<WebView2WallpaperRenderer>().FirstOrDefault();
        if (mpvRenderer != null)
        {
            var mpvDiag = await mpvRenderer.GetDiagnosticsSummaryAsync();
            playbackSummary = $"renderer=mpv, playing={mpvRenderer.IsPlaying}, {mpvDiag}";
        }
        else if (webRenderer != null)
        {
            var state = await webRenderer.GetVideoHeartbeatStateAsync();
            if (state.HasValue)
            {
                var advancing = !_lastHeartbeatVideoTime.Equals(-1) && state.Value.CurrentTime > _lastHeartbeatVideoTime;
                _lastHeartbeatVideoTime = state.Value.CurrentTime;
                playbackSummary = $"videoPlaying={!state.Value.Paused} (t={state.Value.CurrentTime:F2}s, advancing={advancing})";
            }
            else
            {
                playbackSummary = "videoState=unavailable";
            }
        }

        DesktopAttachHelper.LogAttach($"Heartbeat: visible={visible}, {playbackSummary}, {zOrder}");
        WallpaperPowerTimelineLog.Write("HEALTH", $"heartbeat visible={visible} {playbackSummary} workerWAboveHost={workerWAboveHost}");
        DesktopAttachHelper.LogWindowHierarchyDump(hostWin.Hwnd, mpvRenderer?.ProcessId, "heartbeat_60s");
        if (workerWAboveHost)
        {
            EnsureCurrentHostZOrder("heartbeat_zorder_drift");
        }
    }

    private static void OnWebView2ProcessFailed(Microsoft.Web.WebView2.Core.CoreWebView2ProcessFailedEventArgs args)
    {
        if (_isExiting || string.IsNullOrWhiteSpace(_mediaPath))
        {
            return;
        }

        var now = DateTime.UtcNow;
        if ((now - _lastWebViewCrashUtc).TotalMinutes > 10)
        {
            _webViewCrashCount = 0;
        }
        _lastWebViewCrashUtc = now;
        _webViewCrashCount++;

        if (_webViewCrashCount > 3)
        {
            DesktopAttachHelper.LogAttach("WebView2 ProcessFailed exceeded max 3 retries in 10 minutes; giving up.");
            return;
        }

        var delayMs = _webViewCrashCount switch
        {
            1 => 1000,
            2 => 2000,
            _ => 4000,
        };
        var attempt = _webViewCrashCount;
        DesktopAttachHelper.LogAttach($"WebView2 crash recovery scheduled: attempt={attempt}/3, delayMs={delayMs}");
        WallpaperPowerTimelineLog.Write(
            "RECOVERY",
            $"webview2_process_failed kind={args.ProcessFailedKind} attempt={attempt}/3 delayMs={delayMs}"
        );

        _syncContext?.Post(
            async _ =>
            {
                await Task.Delay(delayMs);
                if (!_isExiting && !string.IsNullOrWhiteSpace(_mediaPath))
                {
                    DesktopAttachHelper.LogAttach($"WebView2 crash recovery reloading media (attempt={attempt}/3)");
                    await LoadMediaAsync(_mediaPath);
                }
            },
            null
        );
    }

    private static void ReattachOrReloadOnDesktop(int delayMs, string reason = "unspecified")
    {
        DesktopAttachHelper.LogAttach($"ReattachOrReloadOnDesktop queued: reason={reason}, delayMs={delayMs}");
        WallpaperPowerTimelineLog.Write("ATTACH", $"reattach_queued reason={reason} delayMs={delayMs}");
        _syncContext?.Post(
            async _ =>
            {
                if (delayMs > 0)
                {
                    await Task.Delay(delayMs);
                }
                if (!_isExiting && !string.IsNullOrWhiteSpace(_mediaPath))
                {
                    await LoadMediaAsync(_mediaPath);
                    DesktopAttachHelper.LogAttach(
                        $"ReattachOrReloadOnDesktop completed: reason={reason}, isPlaying={_isPlaying}, hostCount={_hostWindows.Count}"
                    );
                }
            },
            null
        );
    }

    private static nint MessageWindowProc(nint hWnd, uint msg, nint wParam, nint lParam)
    {
        if (msg == StaSynchronizationContext.WM_DISPATCH)
        {
            _syncContext?.Drain();
            return 0;
        }

        if (msg == _wmTaskbarCreated && _wmTaskbarCreated != 0)
        {
            var newExplorerPid = GetTaskbarExplorerPid();
            if (newExplorerPid != 0 && newExplorerPid != _prevExplorerPid)
            {
                var now = DateTime.UtcNow;
                var inCrashLoop = _lastExplorerRestartUtc != DateTime.MinValue && (now - _lastExplorerRestartUtc).TotalSeconds < 30;
                DesktopAttachHelper.LogAttach(
                    $"WM_TASKBARCREATED: Explorer PID changed {_prevExplorerPid} -> {newExplorerPid} (crashLoop={inCrashLoop})"
                );
                WallpaperPowerTimelineLog.Write(
                    "SHELL",
                    $"taskbar_created explorerPid={_prevExplorerPid}->{newExplorerPid} crashLoop={inCrashLoop}"
                );
                _prevExplorerPid = newExplorerPid;
                _lastExplorerRestartUtc = now;

                if (inCrashLoop)
                {
                    _syncContext?.Post(
                        async _ =>
                        {
                            await CleanRenderersAsync();
                            CleanHostWindows();
                        },
                        null
                    );
                }
                else
                {
                    EnsureCurrentHostZOrder("taskbar_created");
                    ReattachOrReloadOnDesktop(1000, "taskbar_created");
                }
            }
            return 0;
        }

        if (msg == DesktopNativeMethods.WM_WTSSESSION_CHANGE)
        {
            var reason = wParam.ToInt32();
            switch (reason)
            {
                case DesktopNativeMethods.WTS_SESSION_LOCK:
                    _isSessionLocked = true;
                    DesktopAttachHelper.LogAttach("Session event: WTS_SESSION_LOCK");
                    WallpaperPowerTimelineLog.Write("SESSION", "WTS_SESSION_LOCK");
                    break;
                case DesktopNativeMethods.WTS_SESSION_UNLOCK:
                    _isSessionLocked = false;
                    DesktopAttachHelper.LogAttach("Session event: WTS_SESSION_UNLOCK");
                    WallpaperPowerTimelineLog.Write("SESSION", "WTS_SESSION_UNLOCK");
                    EnsureCurrentHostZOrder("session_unlock");
                    MarkWakeOrUnlockAndScheduleChecks("session_unlock");
                    break;
                case DesktopNativeMethods.WTS_REMOTE_CONNECT:
                    _isRemoteSession = true;
                    DesktopAttachHelper.LogAttach("Session event: WTS_REMOTE_CONNECT");
                    WallpaperPowerTimelineLog.Write("SESSION", "WTS_REMOTE_CONNECT");
                    break;
                case DesktopNativeMethods.WTS_REMOTE_DISCONNECT:
                    _isRemoteSession = true;
                    DesktopAttachHelper.LogAttach("Session event: WTS_REMOTE_DISCONNECT");
                    WallpaperPowerTimelineLog.Write("SESSION", "WTS_REMOTE_DISCONNECT");
                    break;
                case DesktopNativeMethods.WTS_CONSOLE_CONNECT:
                    _isRemoteSession = false;
                    DesktopAttachHelper.LogAttach("Session event: WTS_CONSOLE_CONNECT");
                    WallpaperPowerTimelineLog.Write("SESSION", "WTS_CONSOLE_CONNECT");
                    break;
            }
            EvaluatePerformanceRules();
            return 0;
        }

        if (msg == DesktopNativeMethods.WM_POWERBROADCAST)
        {
            var pbt = wParam.ToInt32();
            switch (pbt)
            {
                case DesktopNativeMethods.PBT_APMSUSPEND:
                    _isSuspended = true;
                    DesktopAttachHelper.LogAttach("Power event: PBT_APMSUSPEND");
                    WallpaperPowerTimelineLog.Write("POWER", "PBT_APMSUSPEND");
                    ScheduleReconcile(0);
                    break;
                case DesktopNativeMethods.PBT_APMRESUMEAUTOMATIC:
                    _isSuspended = false;
                    DesktopAttachHelper.LogAttach("Power event: PBT_APMRESUMEAUTOMATIC");
                    WallpaperPowerTimelineLog.Write("POWER", "PBT_APMRESUMEAUTOMATIC");
                    MarkWakeOrUnlockAndScheduleChecks("resume_automatic");
                    break;
                case DesktopNativeMethods.PBT_APMRESUMESUSPEND:
                    _isSuspended = false;
                    DesktopAttachHelper.LogAttach("Power event: PBT_APMRESUMESUSPEND");
                    WallpaperPowerTimelineLog.Write("POWER", "PBT_APMRESUMESUSPEND");
                    MarkWakeOrUnlockAndScheduleChecks("resume_suspend");
                    break;
                case DesktopNativeMethods.PBT_POWERSETTINGCHANGE when lParam != 0:
                    var setting = Marshal.PtrToStructure<DesktopNativeMethods.POWERBROADCAST_SETTING>(lParam);
                    if (
                        setting.PowerSetting == DesktopNativeMethods.GUID_CONSOLE_DISPLAY_STATE
                        || setting.PowerSetting == DesktopNativeMethods.GUID_SESSION_DISPLAY_STATUS
                    )
                    {
                        _displayState = setting.Data switch
                        {
                            0 => DisplayPowerState.Off,
                            2 => DisplayPowerState.Dimmed,
                            _ => DisplayPowerState.On,
                        };
                        _isDisplayOff = _displayState is DisplayPowerState.Off or DisplayPowerState.Dimmed;
                        var guidName =
                            setting.PowerSetting == DesktopNativeMethods.GUID_CONSOLE_DISPLAY_STATE
                                ? "GUID_CONSOLE_DISPLAY_STATE"
                                : "GUID_SESSION_DISPLAY_STATUS";
                        DesktopAttachHelper.LogAttach($"Power event: {guidName} state={_displayState}");
                        WallpaperPowerTimelineLog.Write("POWER", $"{guidName} data={setting.Data} state={_displayState}");
                        if (_displayState == DisplayPowerState.On)
                        {
                            SchedulePostWakeHealthChecks("display_on");
                        }
                    }
                    break;
            }
            EvaluatePerformanceRules();
            return 0;
        }

        if (
            msg == 0x007E /* WM_DISPLAYCHANGE */
            || msg == 0x02E0 /* WM_DPICHANGED */
        )
        {
            var evtName = msg == 0x007E ? "WM_DISPLAYCHANGE" : "WM_DPICHANGED";
            DesktopAttachHelper.LogAttach($"Display/DPI event: {evtName}");
            WallpaperPowerTimelineLog.Write("DISPLAY", evtName);
            EnsureCurrentHostZOrder(evtName);
            ReattachOrReloadOnDesktop(500, evtName);
            return 0;
        }

        return DesktopNativeMethods.DefWindowProc(hWnd, msg, wParam, lParam);
    }

    private static void RunMessageLoop()
    {
        _staThreadId = DesktopNativeMethods.GetCurrentThreadId();
        while (!_isExiting && DesktopNativeMethods.GetMessage(out var msg, 0, 0, 0) > 0)
        {
            DesktopNativeMethods.TranslateMessage(ref msg);
            DesktopNativeMethods.DispatchMessage(ref msg);
        }
    }

    private static void RequestExit(string reason = "unknown")
    {
        lock (_stateLock)
        {
            _isExiting = true;
            _exitReason = reason;
        }

        if (_msgThreadId != 0)
        {
            DesktopNativeMethods.PostThreadMessage(
                _msgThreadId,
                0x0012 /* WM_QUIT */
                ,
                0,
                0
            );
        }
    }

    private static readonly Dictionary<MpvWallpaperPlayer, Action> _mpvExitHandlers = [];

    private static async Task<MpvWallpaperPlayer> CreateAndStartMpvRendererAsync(nint hostHwnd, WallpaperItem item)
    {
        var mpv = new MpvWallpaperPlayer();
        Action handler = () => OnMpvUnexpectedExit(mpv);
        _mpvExitHandlers[mpv] = handler;
        mpv.Exited += handler;
        await mpv.InitializeAsync(hostHwnd, 0, 0, 0, 0);
        await mpv.LoadAsync(item);
        return mpv;
    }

    private static void OnMpvUnexpectedExit(MpvWallpaperPlayer sender)
    {
        if (_isExiting)
        {
            return;
        }

        _syncContext?.Post(
            async _ =>
            {
                if (_isExiting || !_renderers.Contains(sender))
                {
                    return;
                }

                var now = DateTime.UtcNow;
                while (_mpvRestartTimestamps.Count > 0 && (now - _mpvRestartTimestamps.Peek()).TotalMinutes > 10)
                {
                    _mpvRestartTimestamps.Dequeue();
                }

                if (_mpvRestartTimestamps.Count < 3 && !string.IsNullOrWhiteSpace(_mediaPath))
                {
                    _mpvRestartTimestamps.Enqueue(now);
                    var attempt = _mpvRestartTimestamps.Count;
                    var delayMs = attempt switch
                    {
                        1 => 1000,
                        2 => 2000,
                        _ => 4000,
                    };
                    DesktopAttachHelper.LogAttach($"mpv exited unexpectedly; restarting (attempt={attempt}/3, delayMs={delayMs}).");
                    WallpaperPowerTimelineLog.Write("RECOVERY", $"mpv_unexpected_exit attempt={attempt}/3 delayMs={delayMs}");
                    await Task.Delay(delayMs);
                    if (!_isExiting && _renderers.Contains(sender) && !string.IsNullOrWhiteSpace(_mediaPath))
                    {
                        await LoadMediaAsync(_mediaPath);
                    }
                    return;
                }

                DesktopAttachHelper.LogAttach("mpv crashed 3 times in 10 minutes; restoring desktop wallpaper.");
                await CleanRenderersAsync();
                CleanHostWindows();
                DesktopAttachHelper.RestoreWallpaper(_originalWallpaperPath);
                Console.WriteLine("ERROR mpv wallpaper player exited unexpectedly. Check that the video file is valid.");
                Console.Out.Flush();
            },
            null
        );
    }

    private static async Task CleanRenderersAsync()
    {
        foreach (var r in _renderers)
        {
            try
            {
                if (r is MpvWallpaperPlayer mpv && _mpvExitHandlers.Remove(mpv, out var handler))
                {
                    mpv.Exited -= handler;
                }
                await r.CloseAsync();
                await r.DisposeAsync();
            }
            catch
            {
                // Ignore
            }
        }
        _mpvExitHandlers.Clear();
        _renderers.Clear();
    }

    private static void CleanHostWindows()
    {
        foreach (var w in _hostWindows)
        {
            w.Dispose();
        }
        _hostWindows.Clear();
    }

    private static void Cleanup()
    {
        DesktopAttachHelper.LogAttach($"Player cleanup started: reason={_exitReason}");
        try
        {
            Windows.System.Power.PowerManager.EnergySaverStatusChanged -= OnPowerManagerChanged;
            Windows.System.Power.PowerManager.PowerSupplyStatusChanged -= OnPowerManagerChanged;
        }
        catch { }

        if (_winEventHook != 0)
        {
            DesktopNativeMethods.UnhookWinEvent(_winEventHook);
            _winEventHook = 0;
        }

        if (_workerWDestroyHook != 0)
        {
            DesktopNativeMethods.UnhookWinEvent(_workerWDestroyHook);
            _workerWDestroyHook = 0;
        }

        if (_powerNotifyHandle != 0)
        {
            DesktopNativeMethods.UnregisterPowerSettingNotification(_powerNotifyHandle);
            _powerNotifyHandle = 0;
        }

        if (_sessionDisplayNotifyHandle != 0)
        {
            DesktopNativeMethods.UnregisterPowerSettingNotification(_sessionDisplayNotifyHandle);
            _sessionDisplayNotifyHandle = 0;
        }

        _reconcileDebounceTimer?.Dispose();
        _displayOnFallbackTimer?.Dispose();
        _parkDelayTimer?.Dispose();
        _healthCheck1Timer?.Dispose();
        _healthCheck4Timer?.Dispose();
        _healthCheck10Timer?.Dispose();

        if (_wtsRegistered && _msgHwnd != 0)
        {
            DesktopNativeMethods.WTSUnRegisterSessionNotification(_msgHwnd);
            _wtsRegistered = false;
        }

        CleanRenderersAsync().GetAwaiter().GetResult();
        CleanHostWindows();

        if (_originalWallpaperPath != null)
        {
            DesktopAttachHelper.RestoreWallpaper(_originalWallpaperPath);
        }

        DeletePidFile();

        if (_msgHwnd != 0)
        {
            DesktopNativeMethods.DestroyWindow(_msgHwnd);
            _msgHwnd = 0;
        }
    }
}
