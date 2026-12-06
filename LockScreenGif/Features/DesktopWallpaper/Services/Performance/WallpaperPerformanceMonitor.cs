using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using LockscreenGif.Features.DesktopWallpaper.Models;
using LockscreenGif.Features.DesktopWallpaper.Services.Audio;
using LockscreenGif.Features.DesktopWallpaper.Services.Native;

namespace LockscreenGif.Features.DesktopWallpaper.Services.Performance;

/// <summary>
/// Monitors system state, fullscreen games, desktop occlusion, battery/power conditions,
/// and measures real-time CPU and memory usage of the wallpaper engine.
/// </summary>
public sealed class WallpaperPerformanceMonitor : IDisposable
{
    private readonly IWallpaperEngineService _engineService;
    private readonly Timer _timer;
    private readonly Timer _audioTimer;
    private readonly Timer _coalesceTimer;
    private readonly Timer _fallbackTimer;
    private readonly object _stateLock = new();

    private bool _isMonitoring;
    private bool _isAutoPaused;
    private string? _currentAutoPauseReason;
    private bool _audioPolicyEnabled;
    private bool _isAutoMuted;
    private string? _currentAutoMuteReason;

    private Thread? _hookThread;
    private uint _hookThreadId;
    private uint _lastHookEventType;
    private CoverageState? _lastLoggedCoverageState;
    private DateTime _coverageCertificateExpiresUtc = DateTime.MinValue;

    private TimeSpan _lastCpuTime;
    private DateTime _lastCpuSampleTime;
    private bool _disposed;
    private bool? _lastLoggedLockState;
    private readonly ThreadQosController _monitorQos = new("PerformanceMonitor");

    public WallpaperPerformanceRules Rules { get; } = new();
    public WallpaperResourceUsage LastResourceUsage { get; private set; }
    public bool IsAutoPaused => _isAutoPaused;
    public string? CurrentAutoPauseReason => _currentAutoPauseReason;

    private EventHandler<WallpaperResourceUsage>? _resourceUsageUpdated;
    public event EventHandler<WallpaperResourceUsage>? ResourceUsageUpdated
    {
        add
        {
            _resourceUsageUpdated += value;
            UpdateMetricsTimerState();
        }
        remove
        {
            _resourceUsageUpdated -= value;
            UpdateMetricsTimerState();
        }
    }
    public event EventHandler<(bool IsPaused, string? Reason)>? AutoPauseStateChanged;
    public event EventHandler<(bool ShouldMute, string? Reason)>? AutoMuteStateChanged;

    public WallpaperPerformanceMonitor(IWallpaperEngineService engineService)
    {
        _engineService = engineService;
        _lastCpuTime = Process.GetCurrentProcess().TotalProcessorTime;
        _lastCpuSampleTime = DateTime.UtcNow;

        _timer = new Timer(OnTimerTick, null, Timeout.Infinite, Timeout.Infinite);
        _audioTimer = new Timer(OnAudioTimerTick, null, Timeout.Infinite, Timeout.Infinite);
        _coalesceTimer = new Timer(OnCoalesceTimerTick, null, Timeout.Infinite, Timeout.Infinite);
        _fallbackTimer = new Timer(OnFallbackTimerTick, null, Timeout.Infinite, Timeout.Infinite);

        try
        {
            Windows.System.Power.PowerManager.EnergySaverStatusChanged += OnPowerStateChanged;
            Windows.System.Power.PowerManager.PowerSupplyStatusChanged += OnPowerStateChanged;
        }
        catch { }
    }

    public void Start()
    {
        lock (_stateLock)
        {
            if (_isMonitoring)
            {
                return;
            }

            _isMonitoring = true;
            _lastCpuTime = Process.GetCurrentProcess().TotalProcessorTime;
            _lastCpuSampleTime = DateTime.UtcNow;
            UpdateMetricsTimerState();
        }

        if (Rules.UseEventDrivenCoverage)
        {
            StartWinEventHookThread();
            _fallbackTimer.Change(5000, 5000);
        }

        EvaluateRules();
    }

    public void Stop()
    {
        StopWinEventHookThread();

        lock (_stateLock)
        {
            _isMonitoring = false;
            _timer.Change(Timeout.Infinite, Timeout.Infinite);
            _audioTimer.Change(Timeout.Infinite, Timeout.Infinite);
            _coalesceTimer.Change(Timeout.Infinite, Timeout.Infinite);
            _fallbackTimer.Change(Timeout.Infinite, Timeout.Infinite);
            _audioPolicyEnabled = false;
            _isAutoMuted = false;
            _currentAutoMuteReason = null;
            _coverageCertificateExpiresUtc = DateTime.MinValue;

            if (_isAutoPaused)
            {
                _isAutoPaused = false;
                _currentAutoPauseReason = null;
                AutoPauseStateChanged?.Invoke(this, (false, null));
            }
        }
    }

    private void UpdateMetricsTimerState()
    {
        // Zero background polling while idle: only sample live CPU/RAM when a UI subscriber is listening.
        var shouldSample = _isMonitoring && _resourceUsageUpdated != null && !_disposed;
        _timer.Change(shouldSample ? 1000 : Timeout.Infinite, shouldSample ? 1000 : Timeout.Infinite);
    }

    /// <summary>
    /// Enables or disables WASAPI/fullscreen auto-mute checks.
    /// Completely inert (0 timers, 0 COM calls) when muted, paused, covered, or media has no audio.
    /// </summary>
    public void SetAudioPolicyActive(bool active)
    {
        lock (_stateLock)
        {
            if (_audioPolicyEnabled == active)
            {
                return;
            }
            _audioPolicyEnabled = active;
            if (!active)
            {
                _audioTimer.Change(Timeout.Infinite, Timeout.Infinite);
                if (_isAutoMuted)
                {
                    _isAutoMuted = false;
                    _currentAutoMuteReason = null;
                    DesktopAttachHelper.LogAttach("Audio gate: auto-mute cleared (audio policy inert)");
                }
                return;
            }
        }

        EvaluateAudioPolicy();
        _audioTimer.Change(1500, 1500);
    }

    private void OnAudioTimerTick(object? state)
    {
        EvaluateAudioPolicy();
    }

    private void EvaluateAudioPolicy()
    {
        if (!_isMonitoring || !_audioPolicyEnabled || _isAutoPaused || _disposed)
        {
            return;
        }

        string? muteReason = null;
        if (Rules.AutoMuteOnFullscreen && IsForegroundAppFullscreen())
        {
            muteReason = "Fullscreen app active";
        }
        else if (Rules.AutoMuteWhenOtherAppPlaysAudio && WallpaperAudioSessionMonitor.IsOtherAppAudioActive())
        {
            muteReason = "Another app playing audio";
        }

        var shouldMute = muteReason != null;
        bool changed;
        lock (_stateLock)
        {
            changed = shouldMute != _isAutoMuted || !string.Equals(muteReason, _currentAutoMuteReason, StringComparison.Ordinal);
            _isAutoMuted = shouldMute;
            _currentAutoMuteReason = muteReason;
        }

        if (changed)
        {
            DesktopAttachHelper.LogAttach(
                shouldMute
                    ? $"Audio gate: AUTO-MUTE ({muteReason})"
                    : "Audio gate: AUTO-UNMUTE (no fullscreen/other-app audio)"
            );
            AutoMuteStateChanged?.Invoke(this, (shouldMute, muteReason));
        }
    }

    private void OnPowerStateChanged(object? sender, object e) => EvaluateRules();

    private void OnTimerTick(object? state)
    {
        try
        {
            UpdateResourceUsage();
        }
        catch (Exception ex)
        {
            Logger.Warn($"Performance monitor evaluation warning: {ex.Message}");
        }
    }

    private void UpdateResourceUsage()
    {
        try
        {
            var proc = Process.GetCurrentProcess();
            var now = DateTime.UtcNow;
            var elapsedWallTime = (now - _lastCpuSampleTime).TotalMilliseconds;
            var currentCpuTime = proc.TotalProcessorTime;
            long totalWorkingSet = proc.WorkingSet64;

            // Aggregate player process if running out-of-process
            try
            {
                var pidPath = Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "LockscreenGif",
                    "wallpaper_player.pid"
                );
                if (File.Exists(pidPath) && int.TryParse(File.ReadAllText(pidPath).Trim(), out var playerPid))
                {
                    if (playerPid != Environment.ProcessId)
                    {
                        using var playerProc = Process.GetProcessById(playerPid);
                        currentCpuTime += playerProc.TotalProcessorTime;
                        totalWorkingSet += playerProc.WorkingSet64;
                    }
                }
            }
            catch { }

            var cpuUsedMs = (currentCpuTime - _lastCpuTime).TotalMilliseconds;

            _lastCpuTime = currentCpuTime;
            _lastCpuSampleTime = now;

            var cpuPercent = 0.0;
            if (elapsedWallTime > 0)
            {
                var cores = Environment.ProcessorCount;
                cpuPercent = Math.Clamp((cpuUsedMs / (elapsedWallTime * cores)) * 100.0, 0.0, 100.0);
            }

            var memoryMb = totalWorkingSet / (1024 * 1024);
            var decoderDesc = Rules.LowerDecodeQuality ? "D3D11VA / Quality Reduced" : "Direct3D 11 / D3D11VA (Hardware Decoded)";

            LastResourceUsage = new WallpaperResourceUsage(Math.Round(cpuPercent, 1), memoryMb, decoderDesc);

            _resourceUsageUpdated?.Invoke(this, LastResourceUsage);
        }
        catch
        {
            // Ignore transient measurement errors
        }
    }

    private static uint GetIdleTimeMs()
    {
        var lii = new DesktopNativeMethods.LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<DesktopNativeMethods.LASTINPUTINFO>() };
        if (DesktopNativeMethods.GetLastInputInfo(ref lii))
        {
            var tick = (uint)Environment.TickCount;
            return tick >= lii.dwTime ? tick - lii.dwTime : 0;
        }
        return 0;
    }

    private static string? GetForegroundProcessName()
    {
        var fgWnd = DesktopNativeMethods.GetForegroundWindow();
        if (fgWnd == 0)
        {
            return null;
        }
        DesktopNativeMethods.GetWindowThreadProcessId(fgWnd, out var pid);
        if (pid == Environment.ProcessId)
        {
            return null;
        }
        try
        {
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName.ToLowerInvariant();
        }
        catch
        {
            return null;
        }
    }

    private void EvaluateRules()
    {
        if (!_isMonitoring || !_engineService.IsRunning)
        {
            return;
        }

        string? triggerReason = null;

        // Rule 0: Remote Desktop (RDP) session
        if (DesktopNativeMethods.GetSystemMetrics(DesktopNativeMethods.SM_REMOTESESSION) != 0)
        {
            triggerReason = "Remote desktop session active";
        }

        // Rule 0b: Idle timeout
        if (triggerReason == null && Rules.PauseWhenIdle && Rules.IdleMinutes > 0)
        {
            var idleMs = GetIdleTimeMs();
            if (idleMs >= (uint)(Rules.IdleMinutes * 60 * 1000))
            {
                triggerReason = $"System idle for over {Rules.IdleMinutes} min";
            }
        }

        // Rule 0c: Per-app pause/never-pause list check
        var fgProc = GetForegroundProcessName();
        if (triggerReason == null && fgProc != null && Rules.PauseProcessNames.Contains(fgProc))
        {
            triggerReason = $"Target app '{fgProc}' is active";
        }

        var isExcludedFromOcclusion = fgProc != null && Rules.NeverPauseProcessNames.Contains(fgProc);

        // Rule 1: PC Locked or Display Off
        if (triggerReason == null && Rules.PauseWhenLockedOrDisplayOff && IsWorkstationLocked())
        {
            triggerReason = "Screen is locked";
        }

        // Rule 2 & 3: Power and Energy Saver
        if (triggerReason == null && (Rules.PauseOnBattery || Rules.PauseInBatterySaver))
        {
            try
            {
                if (
                    Rules.PauseInBatterySaver
                    && Windows.System.Power.PowerManager.EnergySaverStatus == Windows.System.Power.EnergySaverStatus.On
                )
                {
                    triggerReason = "Windows Energy Saver is active";
                }
                else if (
                    Rules.PauseOnBattery
                    && Windows.System.Power.PowerManager.PowerSupplyStatus != Windows.System.Power.PowerSupplyStatus.Adequate
                )
                {
                    triggerReason = "Running on battery power";
                }
            }
            catch
            {
                if (DesktopNativeMethods.GetSystemPowerStatus(out var powerStatus))
                {
                    if (Rules.PauseOnBattery && powerStatus.ACLineStatus == 0)
                    {
                        triggerReason = "Running on battery power";
                    }
                    else if (Rules.PauseInBatterySaver && powerStatus.SystemStatusFlag == 1)
                    {
                        triggerReason = "Windows Energy Saver is active";
                    }
                }
            }
        }

        // Rule 4: Fullscreen App or Game
        if (triggerReason == null && Rules.PauseWhenFullscreenAppActive && !isExcludedFromOcclusion)
        {
            if (IsForegroundAppFullscreen())
            {
                triggerReason = "Fullscreen app or game is active";
            }
        }

        // Rule 5: Desktop Covered (event-driven sweep-line coverage with 2s certificate, or legacy maximized check)
        if (triggerReason == null && Rules.PauseWhenDesktopCovered && !isExcludedFromOcclusion)
        {
            if (Rules.UseEventDrivenCoverage)
            {
                var eval = DesktopCoverageEvaluator.Evaluate(Environment.ProcessId, IsShellOrDesktopWindow);
                if (_lastLoggedCoverageState != eval.OverallState)
                {
                    _lastLoggedCoverageState = eval.OverallState;
                    DesktopAttachHelper.LogAttach(
                        $"Coverage state: {eval.OverallState} (monitors={eval.MonitorCount}, opaqueRects={eval.OpaqueWindowCount}, lastHook=0x{_lastHookEventType:X4})"
                    );
                }

                if (eval.AllMonitorsCovered)
                {
                    _coverageCertificateExpiresUtc = DateTime.UtcNow.AddMilliseconds(DesktopCoverageEvaluator.CertificateAgeMs);
                    triggerReason = "Desktop is covered by windows";
                }
                else
                {
                    _coverageCertificateExpiresUtc = DateTime.MinValue;
                }
            }
            else if (IsForegroundAppMaximized())
            {
                triggerReason = "Desktop is covered by active window";
            }
        }

        // Apply state transition
        lock (_stateLock)
        {
            if (triggerReason != null)
            {
                if (!_isAutoPaused)
                {
                    _isAutoPaused = true;
                    _currentAutoPauseReason = triggerReason;
                    Logger.Info($"Performance rule triggered pause: {triggerReason}");
                    DesktopAttachHelper.LogAttach($"Gate decision: PAUSE ({triggerReason})");
                    if (Rules.UseEcoQos)
                    {
                        _monitorQos.SetCurrentThread(ThreadQosMode.Eco);
                    }
                    _ = _engineService.PauseAsync();
                    AutoPauseStateChanged?.Invoke(this, (true, triggerReason));
                }
            }
            else
            {
                if (_isAutoPaused)
                {
                    _isAutoPaused = false;
                    _currentAutoPauseReason = null;
                    Logger.Info("Performance rule cleared; resuming wallpaper playback.");
                    DesktopAttachHelper.LogAttach("Gate decision: RESUME (all rules cleared)");
                    if (Rules.UseEcoQos)
                    {
                        _monitorQos.SetCurrentThread(ThreadQosMode.Managed);
                    }
                    _ = _engineService.ResumeAsync();
                    AutoPauseStateChanged?.Invoke(this, (false, null));
                }
            }
        }
    }

    private bool IsWorkstationLocked()
    {
        if (!Rules.UseEnhancedLockDetection)
        {
            return IsWorkstationLockedLegacy();
        }

        // Ported from Lite Wallpaper (github.com/HM-dev3/lite-wallpaper) by Hasib (@HM-dev3)
        // crates/litewall-win/src/session.rs + crates/litewall-core/src/session_gate.rs
        bool infoValid = false;
        bool active = false;
        bool flagsUnlock = false;

        if (
            DesktopNativeMethods.WTSQuerySessionInformation(
                0,
                DesktopNativeMethods.WTS_CURRENT_SESSION,
                DesktopNativeMethods.WTSSessionInfoEx,
                out var buffer,
                out var bytesReturned
            )
        )
        {
            try
            {
                if (buffer != 0 && bytesReturned >= 16)
                {
                    var level = Marshal.ReadInt32(buffer, 0);
                    if (level == 1)
                    {
                        infoValid = true;
                        active = Marshal.ReadInt32(buffer, 8) == DesktopNativeMethods.WTSActive;
                        flagsUnlock = Marshal.ReadInt32(buffer, 12) == DesktopNativeMethods.WTS_SESSIONSTATE_UNLOCK;
                    }
                }
            }
            finally
            {
                if (buffer != 0)
                {
                    DesktopNativeMethods.WTSFreeMemory(buffer);
                }
            }
        }

        bool desktopAccessible = false;
        try
        {
            var hInputDesktop = DesktopNativeMethods.OpenInputDesktop(0, false, 0x0100 /* DESKTOP_SWITCHDESKTOP */);
            if (hInputDesktop != 0)
            {
                desktopAccessible = true;
                DesktopNativeMethods.CloseDesktop(hInputDesktop);
            }
        }
        catch { }

        bool lockAppForeground = string.Equals(GetForegroundProcessName(), "lockapp", StringComparison.OrdinalIgnoreCase);

        bool locked;
        if (!infoValid)
        {
            locked = !desktopAccessible || lockAppForeground;
        }
        else if (!active)
        {
            locked = true;
        }
        else if (flagsUnlock)
        {
            locked = false;
        }
        else
        {
            locked = !desktopAccessible || lockAppForeground;
        }

        if (_lastLoggedLockState != locked)
        {
            _lastLoggedLockState = locked;
            DesktopAttachHelper.LogAttach(
                $"Session lock state: locked={locked} (wtsValid={infoValid}, active={active}, flagsUnlock={flagsUnlock}, inputDesktop={desktopAccessible}, lockApp={lockAppForeground})"
            );
        }

        return locked;
    }

    private static bool IsWorkstationLockedLegacy()
    {
        try
        {
            var hDesktop = DesktopNativeMethods.OpenDesktop(
                "Default",
                0,
                false,
                0x0100 /* DESKTOP_SWITCHDESKTOP */
            );
            if (hDesktop == 0)
            {
                return true;
            }
            DesktopNativeMethods.CloseDesktop(hDesktop);
            return false;
        }
        catch
        {
            return false;
        }
    }

    private static bool IsForegroundAppFullscreen()
    {
        var fgWnd = DesktopNativeMethods.GetForegroundWindow();
        if (fgWnd == 0)
        {
            return false;
        }

        // Never pause for the LockscreenGif application itself
        DesktopNativeMethods.GetWindowThreadProcessId(fgWnd, out var pid);
        if (pid == Environment.ProcessId)
        {
            return false;
        }

        if (IsShellOrDesktopWindow(fgWnd))
        {
            return false;
        }

        if (!DesktopNativeMethods.GetWindowRect(fgWnd, out var windowRect))
        {
            return false;
        }

        var hMonitor = DesktopNativeMethods.MonitorFromWindow(
            fgWnd,
            2 /* MONITOR_DEFAULTTONEAREST */
        );
        if (hMonitor == 0)
        {
            return false;
        }

        var mi = new DesktopNativeMethods.MONITORINFOEX { cbSize = Marshal.SizeOf<DesktopNativeMethods.MONITORINFOEX>() };
        if (DesktopNativeMethods.GetMonitorInfo(hMonitor, ref mi))
        {
            var monRect = mi.rcMonitor;
            // Fullscreen check: window covers monitor bounds completely and lacks standard window caption
            var isCovering =
                windowRect.Left <= monRect.Left
                && windowRect.Top <= monRect.Top
                && windowRect.Right >= monRect.Right
                && windowRect.Bottom >= monRect.Bottom;

            if (!isCovering)
            {
                return false;
            }

            // Normal maximized windows have WS_CAPTION and are governed by PauseWhenDesktopCovered, not FullscreenGame
            var style = (long)DesktopNativeMethods.GetWindowLongPtr(fgWnd, DesktopNativeMethods.GWL_STYLE);
            var isBorderlessFullscreen =
                (
                    style & 0x00C00000 /* WS_CAPTION */
                ) != 0x00C00000;
            return isBorderlessFullscreen;
        }

        return false;
    }

    private static bool IsForegroundAppMaximized()
    {
        var fgWnd = DesktopNativeMethods.GetForegroundWindow();
        if (fgWnd == 0)
        {
            return false;
        }

        // Never pause for the LockscreenGif application itself
        DesktopNativeMethods.GetWindowThreadProcessId(fgWnd, out var pid);
        if (pid == Environment.ProcessId)
        {
            return false;
        }

        if (IsShellOrDesktopWindow(fgWnd))
        {
            return false;
        }

        return DesktopNativeMethods.IsZoomed(fgWnd);
    }

    private static bool IsShellOrDesktopWindow(nint hwnd)
    {
        if (hwnd == 0)
        {
            return true;
        }

        var sb = new StringBuilder(64);
        DesktopNativeMethods.GetClassName(hwnd, sb, sb.Capacity);
        var className = sb.ToString();

        return className is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd" or "ImmersiveLauncher";
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }
        _disposed = true;

        Stop();
        try
        {
            Windows.System.Power.PowerManager.EnergySaverStatusChanged -= OnPowerStateChanged;
            Windows.System.Power.PowerManager.PowerSupplyStatusChanged -= OnPowerStateChanged;
        }
        catch { }
        _timer.Dispose();
        _audioTimer.Dispose();
        _coalesceTimer.Dispose();
        _fallbackTimer.Dispose();
    }

    // Ported from Lite Wallpaper (github.com/HM-dev3/lite-wallpaper) by Hasib (@HM-dev3)
    // Source: crates/litewall-win/src/event_hooks.rs
    private void StartWinEventHookThread()
    {
        lock (_stateLock)
        {
            if (_hookThread != null)
            {
                return;
            }

            _hookThread = new Thread(WinEventHookThreadProc)
            {
                IsBackground = true,
                Name = "WallpaperWinEventHookThread",
            };
            _hookThread.Start();
        }
    }

    private void StopWinEventHookThread()
    {
        Thread? threadToJoin;
        uint threadId;
        lock (_stateLock)
        {
            threadToJoin = _hookThread;
            threadId = _hookThreadId;
            _hookThread = null;
            _hookThreadId = 0;
        }

        if (threadToJoin != null)
        {
            if (threadId != 0)
            {
                DesktopNativeMethods.PostThreadMessage(threadId, DesktopNativeMethods.WM_QUIT, 0, 0);
            }
            threadToJoin.Join(1000);
        }
    }

    private void WinEventHookThreadProc()
    {
        _hookThreadId = DesktopNativeMethods.GetCurrentThreadId();
        var hooks = new List<nint>();

        // Keep delegate alive on stack for the lifetime of the message loop
        DesktopNativeMethods.WinEventDelegate callback = OnWinEventReceived;
        var gcHandle = GCHandle.Alloc(callback);

        try
        {
            void AddHook(uint minEvent, uint maxEvent)
            {
                var h = DesktopNativeMethods.SetWinEventHook(
                    minEvent,
                    maxEvent,
                    0,
                    callback,
                    0,
                    0,
                    DesktopNativeMethods.WINEVENT_OUTOFCONTEXT
                );
                if (h != 0)
                {
                    hooks.Add(h);
                }
            }

            AddHook(DesktopNativeMethods.EVENT_SYSTEM_FOREGROUND, DesktopNativeMethods.EVENT_SYSTEM_FOREGROUND);
            AddHook(DesktopNativeMethods.EVENT_SYSTEM_MOVESIZESTART, DesktopNativeMethods.EVENT_SYSTEM_MOVESIZEEND);
            AddHook(DesktopNativeMethods.EVENT_SYSTEM_MINIMIZESTART, DesktopNativeMethods.EVENT_SYSTEM_MINIMIZEEND);
            AddHook(DesktopNativeMethods.EVENT_OBJECT_CREATE, DesktopNativeMethods.EVENT_OBJECT_REORDER);
            AddHook(DesktopNativeMethods.EVENT_OBJECT_STATECHANGE, DesktopNativeMethods.EVENT_OBJECT_LOCATIONCHANGE);
            AddHook(DesktopNativeMethods.EVENT_OBJECT_CLOAKED, DesktopNativeMethods.EVENT_OBJECT_UNCLOAKED);

            DesktopAttachHelper.LogAttach($"WinEvent hooks installed on dedicated thread (tid={_hookThreadId}, count={hooks.Count})");

            while (DesktopNativeMethods.GetMessage(out var msg, 0, 0, 0) > 0)
            {
                DesktopNativeMethods.TranslateMessage(ref msg);
                DesktopNativeMethods.DispatchMessage(ref msg);
            }
        }
        catch (Exception ex)
        {
            DesktopAttachHelper.LogAttach($"WinEvent hook thread error: {ex.Message}");
        }
        finally
        {
            foreach (var h in hooks)
            {
                DesktopNativeMethods.UnhookWinEvent(h);
            }
            if (gcHandle.IsAllocated)
            {
                gcHandle.Free();
            }
            DesktopAttachHelper.LogAttach($"WinEvent hooks removed (unhooked={hooks.Count})");
        }
    }

    private void OnWinEventReceived(
        nint hWinEventHook,
        uint eventType,
        nint hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime
    )
    {
        // Minimal callback work: ignore child-object noise and coalesce onto background timer.
        if (idObject != 0 || !_isMonitoring || _disposed)
        {
            return;
        }

        _lastHookEventType = eventType;
        try
        {
            _coalesceTimer.Change(60, Timeout.Infinite);
        }
        catch { }
    }

    private void OnCoalesceTimerTick(object? state)
    {
        EvaluateRules();
    }

    private void OnFallbackTimerTick(object? state)
    {
        // Safety-net slow poll + bounded 2s certificate expiry re-check
        if (!_isMonitoring || _disposed)
        {
            return;
        }

        if (_coverageCertificateExpiresUtc != DateTime.MinValue && DateTime.UtcNow >= _coverageCertificateExpiresUtc)
        {
            _coverageCertificateExpiresUtc = DateTime.MinValue;
        }

        EvaluateRules();
    }
}
