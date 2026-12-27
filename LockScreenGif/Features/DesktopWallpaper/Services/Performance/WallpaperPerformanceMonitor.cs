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
    private readonly Timer _awayTimer;
    private readonly object _stateLock = new();
    private readonly ProcessTreeMonitor _processTreeMonitor = new();

    private bool _isMonitoring;
    private bool _isPageVisible;
    private bool _isWindowMinimized;
    private bool _isAutoPaused;
    private string? _currentAutoPauseReason;
    private string? _cachedHwdec;
    private DateTime _lastHwdecQueryUtc = DateTime.MinValue;
    private bool _audioPolicyEnabled;
    private bool _isAutoMuted;
    private string? _currentAutoMuteReason;

    public Func<global::System.Threading.Tasks.Task<string?>>? HwdecQueryCallback { get; set; }
    public Func<int, global::System.Threading.Tasks.Task>? EffectiveFpsChangedCallback { get; set; }
    public Func<
        global::System.Collections.Generic.IReadOnlyList<int>,
        global::System.Threading.Tasks.Task
    >? MonitorCoverageChangedCallback { get; set; }
    public WallpaperPowerMode EffectivePowerMode { get; private set; } = WallpaperPowerMode.Balanced;
    public int EffectiveTargetFps { get; private set; } = 60;
    public string CoverageDetailsText { get; private set; } = "Not currently paused by window coverage.";
    private int _lastAppliedTargetFps = -1;
    private string _lastMonitorMask = string.Empty;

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
    private readonly CoverageHysteresis _coverageHysteresis = new();
    private DateTimeOffset _lastCoalesceEvalUtc = DateTimeOffset.MinValue;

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
        _awayTimer = new Timer(_ => EvaluateRules(), null, Timeout.Infinite, Timeout.Infinite);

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
            _cachedHwdec = null;
            _lastHwdecQueryUtc = DateTime.MinValue;
            PrimeProcessTreeSampler();
            UpdateMetricsTimerState();
        }

        SyncCoverageMonitoringState();
        UpdateAwayTimerState();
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
            _awayTimer.Change(Timeout.Infinite, Timeout.Infinite);
            WallpaperKeepAwakeHelper.Release();
            _audioPolicyEnabled = false;
            _isAutoMuted = false;
            _currentAutoMuteReason = null;
            _coverageCertificateExpiresUtc = DateTime.MinValue;
            _coverageHysteresis.Reset();

            if (_isAutoPaused)
            {
                _isAutoPaused = false;
                _currentAutoPauseReason = null;
                AutoPauseStateChanged?.Invoke(this, (false, null));
            }
        }
    }

    public void SetSamplingContext(bool isPageVisible, bool isWindowMinimized)
    {
        lock (_stateLock)
        {
            _isPageVisible = isPageVisible;
            _isWindowMinimized = isWindowMinimized;
            UpdateMetricsTimerState();
        }
    }

    private void UpdateMetricsTimerState()
    {
        // Sample every 2 seconds ONLY while the Desktop wallpaper page is visible and the window is not minimized.
        var shouldSample = _isMonitoring && _isPageVisible && !_isWindowMinimized && _resourceUsageUpdated != null && !_disposed;
        _timer.Change(shouldSample ? 2000 : Timeout.Infinite, shouldSample ? 2000 : Timeout.Infinite);
    }

    private int ReadPlayerRootPid()
    {
        try
        {
            var pidPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LockscreenGif",
                "wallpaper_player.pid"
            );
            if (File.Exists(pidPath) && int.TryParse(File.ReadAllText(pidPath).Trim(), out var pid) && pid > 0)
            {
                return pid;
            }
        }
        catch { }
        return 0;
    }

    private void PrimeProcessTreeSampler()
    {
        var pid = ReadPlayerRootPid();
        if (pid > 0)
        {
            _processTreeMonitor.SetRootPid(pid);
            _ = _processTreeMonitor.Sample();
        }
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
                shouldMute ? $"Audio gate: AUTO-MUTE ({muteReason})" : "Audio gate: AUTO-UNMUTE (no fullscreen/other-app audio)"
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
            var rootPid = ReadPlayerRootPid();
            if (rootPid > 0)
            {
                _processTreeMonitor.SetRootPid(rootPid);
            }

            var snap = _processTreeMonitor.Sample();

            var hwdecIntervalSec = string.IsNullOrWhiteSpace(_cachedHwdec) || _cachedHwdec == "unknown" ? 4 : 30;
            if (!_isAutoPaused && HwdecQueryCallback != null && (DateTime.UtcNow - _lastHwdecQueryUtc).TotalSeconds >= hwdecIntervalSec)
            {
                _lastHwdecQueryUtc = DateTime.UtcNow;
                _ = global::System.Threading.Tasks.Task.Run(async () =>
                {
                    try
                    {
                        var resp = await HwdecQueryCallback();
                        if (!string.IsNullOrWhiteSpace(resp))
                        {
                            _cachedHwdec = resp.StartsWith("OK ", StringComparison.OrdinalIgnoreCase) ? resp[3..].Trim() : resp.Trim();
                        }
                    }
                    catch { }
                });
            }

            var decoderDesc = Rules.LowerDecodeQuality ? "D3D11VA / Quality Reduced" : "Direct3D 11 / D3D11VA (Hardware Decoded)";

            LastResourceUsage = new WallpaperResourceUsage(
                snap.CpuPercent,
                snap.MemoryMegabytes,
                decoderDesc,
                snap.GpuPercent,
                _cachedHwdec
            );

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

    public void SyncCoverageMonitoringState()
    {
        var shouldRunCoverage = _isMonitoring && !_disposed && Rules.UseEventDrivenCoverage && Rules.PauseWhenDesktopCovered;
        if (shouldRunCoverage)
        {
            StartWinEventHookThread();
            _fallbackTimer.Change(5000, 5000);
        }
        else
        {
            StopWinEventHookThread();
            _fallbackTimer.Change(Timeout.Infinite, Timeout.Infinite);
            _coverageHysteresis.Reset();
        }
    }

    public void EvaluateNow()
    {
        SyncCoverageMonitoringState();
        EvaluateRules();
    }

    private void EvaluateRules()
    {
        if (!_isMonitoring || !_engineService.IsRunning)
        {
            return;
        }

        var isRemoteSession = DesktopNativeMethods.GetSystemMetrics(DesktopNativeMethods.SM_REMOTESESSION) != 0;
        var fgProc = GetForegroundProcessName();
        var isLocked = Rules.PauseWhenLockedOrDisplayOff && IsWorkstationLocked();

        // Rule 2 & 3: Power and Energy Saver (auto-switch to BatterySaver on battery, back on AC)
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

        var (displayTimeoutSec, sleepTimeoutSec) =
            Rules.AwayMode == AwayPauseMode.FollowWindowsPowerSettings ? WindowsPowerPlanReader.ReadActiveTimeouts(onBattery) : (0u, 0u);
        var awayThreshold = AwayIdleThresholdCalculator.ComputeThreshold(
            Rules.AwayMode,
            Rules.AwayMinutes,
            displayTimeoutSec,
            sleepTimeoutSec
        );
        var needIdleMs = awayThreshold.HasValue || (Rules.PauseWhenIdle && Rules.IdleMinutes > 0);
        var idleMs = needIdleMs ? GetIdleTimeMs() : 0u;

        var isExcludedFromOcclusion = fgProc != null && Rules.NeverPauseProcessNames.Contains(fgProc);
        var isFullscreen = Rules.PauseWhenFullscreenAppActive && !isExcludedFromOcclusion && IsForegroundAppFullscreen();
        var isCovered = false;
        string? coveragePauseReason = null;
        if (Rules.PauseWhenDesktopCovered && !isExcludedFromOcclusion && !isFullscreen)
        {
            var covSettings = new CoverageSettings(Rules.CoverageSensitivity, Rules.IgnoreCoverageProcessNames, SpanAllMonitors: true);
            var playerPid = ReadPlayerRootPid();
            var eval = DesktopCoverageEvaluator.Evaluate(Environment.ProcessId, IsShellOrDesktopWindow, covSettings, playerPid);
            if (_lastLoggedCoverageState != eval.OverallState)
            {
                _lastLoggedCoverageState = eval.OverallState;
                DesktopAttachHelper.LogAttach(
                    $"Coverage state: {eval.OverallState} (monitors={eval.MonitorCount}, opaqueRects={eval.OpaqueWindowCount}, lastHook=0x{_lastHookEventType:X4})"
                );
            }

            if (eval.PureEvaluation != null)
            {
                CoverageDetailsText = PureDesktopCoverageEvaluator.FormatCoverageDetails(eval.PureEvaluation);
                if (eval.AllMonitorsCovered)
                {
                    coveragePauseReason = PureDesktopCoverageEvaluator.FormatCoveragePauseReason(eval.PureEvaluation);
                }
            }

            var nowUtc = DateTimeOffset.UtcNow;
            isCovered = _coverageHysteresis.Update(eval.AllMonitorsCovered, Rules.PauseWhenDesktopCovered, nowUtc);
            var pendingDelay = _coverageHysteresis.GetRemainingDelayMs(nowUtc);
            if (pendingDelay.HasValue)
            {
                try
                {
                    _coalesceTimer.Change(pendingDelay.Value, Timeout.Infinite);
                }
                catch { }
            }

            if (!isCovered && eval.PureEvaluation != null && eval.PureEvaluation.Monitors.Count > 1)
            {
                var coveredIndices = new List<int>();
                for (int i = 0; i < eval.PureEvaluation.Monitors.Count; i++)
                {
                    if (eval.PureEvaluation.Monitors[i].Covered)
                    {
                        coveredIndices.Add(i);
                    }
                }
                var mask = string.Join(",", coveredIndices);
                if (mask != _lastMonitorMask)
                {
                    _lastMonitorMask = mask;
                    if (MonitorCoverageChangedCallback != null)
                    {
                        _ = MonitorCoverageChangedCallback(coveredIndices);
                    }
                }
            }
            else if (_lastMonitorMask.Length > 0)
            {
                _lastMonitorMask = string.Empty;
                if (MonitorCoverageChangedCallback != null)
                {
                    _ = MonitorCoverageChangedCallback([]);
                }
            }

            WallpaperCoverageTimelineLog.Write(
                $"trigger=0x{_lastHookEventType:X4} rawCovered={eval.AllMonitorsCovered} debouncedCovered={isCovered} pendingMs={pendingDelay?.ToString() ?? "none"} overall={eval.OverallState} {eval.DiagnosticSummary}"
            );
        }
        else
        {
            _coverageHysteresis.Update(false, Rules.PauseWhenDesktopCovered, DateTimeOffset.UtcNow);
            CoverageDetailsText = "Not currently paused by window coverage.";
            if (_lastMonitorMask.Length > 0)
            {
                _lastMonitorMask = string.Empty;
                if (MonitorCoverageChangedCallback != null)
                {
                    _ = MonitorCoverageChangedCallback([]);
                }
            }
        }

        var decision = WallpaperPolicyEvaluator.Evaluate(
            Rules,
            new LockscreenGif.Core.Abstractions.PowerAndSessionSnapshot(onBattery, saverOn, isLocked, isRemoteSession),
            new LockscreenGif.Core.Abstractions.CoverageSnapshot(isFullscreen, isCovered),
            idleMs,
            fgProc,
            awayThreshold,
            coveragePauseReason
        );
        EffectivePowerMode = decision.EffectivePowerMode;
        EffectiveTargetFps = decision.EffectiveTargetFps;
        if (_lastAppliedTargetFps != decision.EffectiveTargetFps)
        {
            _lastAppliedTargetFps = decision.EffectiveTargetFps;
            if (EffectiveFpsChangedCallback != null)
            {
                _ = EffectiveFpsChangedCallback(decision.EffectiveTargetFps);
            }
        }
        var triggerReason = decision.PauseReason;
        WallpaperKeepAwakeHelper.SetKeepAwake(Rules.KeepPcAwakeWhilePlaying && triggerReason == null);
        UpdateAwayTimerState(isAwayPaused: string.Equals(triggerReason, "Paused: you're away", StringComparison.Ordinal));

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
                    WallpaperPowerTimelineLog.Write("POLICY", $"pause reason={triggerReason}");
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
                    WallpaperPowerTimelineLog.Write("POLICY", "resume all_rules_cleared");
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
            var hInputDesktop = DesktopNativeMethods.OpenInputDesktop(
                0,
                false,
                0x0100 /* DESKTOP_SWITCHDESKTOP */
            );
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

    private static bool IsForegroundCoveringWorkArea95()
    {
        var fgWnd = DesktopNativeMethods.GetForegroundWindow();
        if (fgWnd == 0 || !DesktopNativeMethods.IsWindowVisible(fgWnd) || DesktopNativeMethods.IsIconic(fgWnd))
        {
            return false;
        }

        DesktopNativeMethods.GetWindowThreadProcessId(fgWnd, out var pid);
        if (pid == Environment.ProcessId || IsShellOrDesktopWindow(fgWnd))
        {
            return false;
        }

        if (
            DesktopNativeMethods.DwmGetWindowAttribute(fgWnd, DesktopNativeMethods.DWMWA_CLOAKED, out uint cloaked, sizeof(uint)) == 0
            && cloaked != 0
        )
        {
            return false;
        }

        if (DesktopNativeMethods.IsZoomed(fgWnd))
        {
            return true;
        }

        if (!DesktopNativeMethods.GetWindowRect(fgWnd, out var fgRect))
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
        if (!DesktopNativeMethods.GetMonitorInfo(hMon, ref mi))
        {
            return false;
        }

        var work = mi.rcWork;
        var workW = Math.Max(0, work.Right - work.Left);
        var workH = Math.Max(0, work.Bottom - work.Top);
        long workArea = (long)workW * workH;
        if (workArea <= 0)
        {
            return false;
        }

        var interW = Math.Max(0, Math.Min(fgRect.Right, work.Right) - Math.Max(fgRect.Left, work.Left));
        var interH = Math.Max(0, Math.Min(fgRect.Bottom, work.Bottom) - Math.Max(fgRect.Top, work.Top));
        long interArea = (long)interW * interH;
        return interArea * 100 >= workArea * 95;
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
        _awayTimer.Dispose();
        _processTreeMonitor.Dispose();
        WallpaperKeepAwakeHelper.Release();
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

            _hookThread = new Thread(WinEventHookThreadProc) { IsBackground = true, Name = "WallpaperWinEventHookThread" };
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
            AddHook(DesktopNativeMethods.EVENT_SYSTEM_MOVESIZEEND, DesktopNativeMethods.EVENT_SYSTEM_MOVESIZEEND);
            AddHook(DesktopNativeMethods.EVENT_SYSTEM_MINIMIZESTART, DesktopNativeMethods.EVENT_SYSTEM_MINIMIZEEND);
            AddHook(DesktopNativeMethods.EVENT_OBJECT_DESTROY, DesktopNativeMethods.EVENT_OBJECT_HIDE);
            AddHook(DesktopNativeMethods.EVENT_OBJECT_LOCATIONCHANGE, DesktopNativeMethods.EVENT_OBJECT_LOCATIONCHANGE);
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
        // Minimal callback work: top-level window events only (OBJID_WINDOW == 0, CHILDID_SELF == 0).
        if (idObject != 0 || idChild != 0 || hwnd == 0 || !_isMonitoring || !Rules.PauseWhenDesktopCovered || _disposed)
        {
            return;
        }

        _lastHookEventType = eventType;
        var now = DateTimeOffset.UtcNow;
        var elapsedMs = (now - _lastCoalesceEvalUtc).TotalMilliseconds;
        var delayMs = elapsedMs >= 100 ? 0 : Math.Max(10, (int)Math.Ceiling(100 - elapsedMs));
        if (delayMs == 0)
        {
            _lastCoalesceEvalUtc = now;
        }

        try
        {
            _coalesceTimer.Change(delayMs, Timeout.Infinite);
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

    private void UpdateAwayTimerState(bool isAwayPaused = false)
    {
        if (!_isMonitoring || _disposed || Rules.AwayMode == AwayPauseMode.Never)
        {
            _awayTimer.Change(Timeout.Infinite, Timeout.Infinite);
            return;
        }

        // 15 s while playing; 1 s while away-paused so input resumes within ~1 s.
        var intervalMs = isAwayPaused ? 1000 : 15000;
        _awayTimer.Change(intervalMs, intervalMs);
    }
}
