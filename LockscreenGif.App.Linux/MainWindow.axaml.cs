using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using LockscreenGif.Core.Abstractions;
using LockscreenGif.Features.DesktopWallpaper.Models;
using LockscreenGif.Features.DesktopWallpaper.Services.Performance;
using LockscreenGif.Platform.Linux.Abstractions;
using LockscreenGif.Platform.Linux.Services;

namespace LockscreenGif.App.Linux;

public partial class MainWindow : Window
{
    private const string AppVersion = "3.0.58";

    private readonly IEnvironment _env = new SystemEnvironment();
    private readonly LinuxAppPathsStore _paths;
    private readonly LinuxDesktopEnvironmentDetector _detector;
    private readonly IProcFs _procFs = new ProcFsReader();
    private readonly LinuxProcessRunner _processRunner;
    private readonly LinuxPowerAndSessionMonitor _powerMonitor = new();
    private readonly LinuxCoverageDetector _coverageDetector;
    private readonly LinuxMediaOptimizerService _optimizer;
    private readonly LinuxProcessStatsProvider _statsProvider;
    private readonly GitHubUpdateCheckerService _updateChecker = new();

    private readonly WallpaperPersistentSettings _settings;
    private IWallpaperBackend? _activeBackend;
    private WallpaperItem? _currentItem;
    private CancellationTokenSource? _optimizeCts;
    private DispatcherTimer? _statsTimer;
    private string? _pendingUpdateUrl;
    private bool _manualPause;
    private bool _policyPause;

    public MainWindow()
    {
        InitializeComponent();

        _paths = new LinuxAppPathsStore(_env);
        _detector = new LinuxDesktopEnvironmentDetector(_env);
        _processRunner = new LinuxProcessRunner(_env);
        _coverageDetector = new LinuxCoverageDetector(_env, _detector);
        _optimizer = new LinuxMediaOptimizerService(_env, _paths);
        _statsProvider = new LinuxProcessStatsProvider(_procFs);
        _settings = _paths.LoadSettingsAsync().GetAwaiter().GetResult();

        CleanupOnStartup();
        LoadInitialState();

        Opened += OnWindowOpenedAsync;
        Closing += OnWindowClosingAsync;
        AppDomain.CurrentDomain.UnhandledException += (_, _) => CleanupAllSync();
    }

    private void CleanupOnStartup()
    {
        var marker = MpvArgumentBuilder.BuildIpcMarker(_env.GetEnvironmentVariable("XDG_RUNTIME_DIR"), _env.UserId);
        _ = LinuxProcessLifetime.CleanupStaleProcesses(_paths.StatePidsDirectory, _procFs, marker);
        _paths.CleanupStaleCache(TimeSpan.FromDays(14));
    }

    private void LoadInitialState()
    {
        var detail = _detector.DetectDetailed();
        BackendSupportChip.Text = detail.Info.SupportLevel.ToString();
        BackendReasonText.Text = detail.Info.Reason ?? "Ready.";

        var canPlay = detail.Info.SupportLevel != DesktopSupportLevel.Unsupported;
        ApplyButton.IsEnabled = canPlay;
        CoverageStatusText.Text = $"Window coverage detection: {_coverageDetector.StatusDescription}";

        // Populate Diagnostics tab
        var sb = new StringBuilder();
        sb.AppendLine($"XDG_SESSION_TYPE:    {detail.Info.SessionType}");
        sb.AppendLine($"XDG_CURRENT_DESKTOP: {detail.Info.DesktopName}");
        sb.AppendLine($"Protection:          {LinuxProcessLifetime.DescribeProtection(_env)}");
        sb.AppendLine(
            $"Tools:               mpv={detail.Tools.HasMpv}, mpvpaper={detail.Tools.HasMpvpaper}, xwinwrap={detail.Tools.HasXwinwrap}, ffmpeg={detail.Tools.HasFfmpeg}"
        );
        sb.AppendLine($"Coverage detection:  {_coverageDetector.StatusDescription}");
        sb.AppendLine($"Config:              {_paths.SettingsFilePath}");
        sb.AppendLine($"Cache:               {_paths.WallpaperCacheDirectory}");
        sb.AppendLine($"Logs:                {_paths.LogDirectory}");
        sb.AppendLine();
        sb.AppendLine("Backends:");
        foreach (var b in _detector.DetectAllBackends())
        {
            sb.AppendLine($"  - {b.BackendName}: {b.SupportLevel} ({b.Reason})");
        }
        DiagText.Text = sb.ToString();

        // Restore persisted performance rules
        var rules = _settings.PerformanceRules;
        PowerModeCombo.SelectedIndex = (int)rules.PowerMode;
        PauseBatteryCheck.IsChecked = rules.PauseOnBattery;
        PauseSaverCheck.IsChecked = rules.PauseInBatterySaver;
        PauseLockedCheck.IsChecked = rules.PauseWhenLockedOrDisplayOff;
        PauseCoveredCheck.IsChecked = rules.PauseWhenDesktopCovered;

        _statsTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _statsTimer.Tick += async (_, _) => await RefreshStatsAndPolicyAsync();
    }

    private async void OnWindowOpenedAsync(object? sender, EventArgs e)
    {
        _powerMonitor.SnapshotChanged += async (_, _) => await Dispatcher.UIThread.InvokeAsync(EvaluatePolicyAsync);
        await _powerMonitor.StartAsync();
        UpdateStatsTimerState();

        // Background update check (never blocks startup)
        var release = await _updateChecker.CheckLatestAsync(AppVersion);
        if (release != null)
        {
            _pendingUpdateUrl = release.AssetDownloadUrl ?? release.ReleaseUrl;
            UpdateTitleText.Text = $"Update available: {release.TagName}";
            UpdateDetailText.Text =
                release.AssetDownloadUrl != null
                    ? "A Linux package (.AppImage / .deb) is ready to download."
                    : "Open the GitHub release page to download.";
            UpdateBanner.IsVisible = true;
        }
    }

    private async void OnWindowClosingAsync(object? sender, WindowClosingEventArgs e)
    {
        _statsTimer?.Stop();
        _optimizeCts?.Cancel();
        if (_activeBackend != null)
        {
            await _activeBackend.StopAsync();
        }
        await _powerMonitor.DisposeAsync();
        _processRunner.Dispose();
    }

    private void CleanupAllSync()
    {
        try
        {
            _activeBackend?.StopAsync().GetAwaiter().GetResult();
            var marker = MpvArgumentBuilder.BuildIpcMarker(_env.GetEnvironmentVariable("XDG_RUNTIME_DIR"), _env.UserId);
            LinuxProcessLifetime.CleanupStaleProcesses(_paths.StatePidsDirectory, _procFs, marker);
        }
        catch { }
    }

    private async void BrowseMedia_Click(object? sender, RoutedEventArgs e)
    {
        var files = await StorageProvider.OpenFilePickerAsync(
            new FilePickerOpenOptions
            {
                Title = "Select wallpaper video or GIF",
                AllowMultiple = false,
                FileTypeFilter =
                [
                    new FilePickerFileType("Video / GIF") { Patterns = ["*.mp4", "*.mkv", "*.webm", "*.mov", "*.avi", "*.gif"] },
                ],
            }
        );

        var picked = files.FirstOrDefault()?.TryGetLocalPath();
        if (!string.IsNullOrEmpty(picked))
        {
            MediaPathBox.Text = picked;
        }
    }

    private async void OptimizeVideo_Click(object? sender, RoutedEventArgs e)
    {
        if (_optimizeCts != null)
        {
            _optimizeCts.Cancel();
            return;
        }

        var source = MediaPathBox.Text;
        if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
        {
            OptimizeStatusText.Text = "Select an existing media file first.";
            OptimizeStatusText.IsVisible = true;
            return;
        }

        _optimizeCts = new CancellationTokenSource();
        OptimizeButton.Content = "Cancel optimize";
        OptimizeStatusText.Text = "Optimizing with ffmpeg (nice -n 10)...";
        OptimizeStatusText.IsVisible = true;

        try
        {
            var fit = (WallpaperFitMode)Math.Clamp(FitModeCombo.SelectedIndex, 0, 3);
            var keepAudio = MuteCheck.IsChecked != true;
            var optimized = await _optimizer.OptimizeAsync(source, keepAudio, fit, useMonitorAwareMath: true, _optimizeCts.Token);
            MediaPathBox.Text = optimized;
            OptimizeStatusText.Text = $"Optimized copy ready: {Path.GetFileName(optimized)}";
        }
        catch (OperationCanceledException)
        {
            OptimizeStatusText.Text = "Optimization cancelled.";
        }
        catch (Exception ex)
        {
            OptimizeStatusText.Text = $"Optimization failed: {ex.Message}";
        }
        finally
        {
            _optimizeCts.Dispose();
            _optimizeCts = null;
            OptimizeButton.Content = "Optimize video";
        }
    }

    private async void Apply_Click(object? sender, RoutedEventArgs e)
    {
        var source = MediaPathBox.Text;
        if (string.IsNullOrWhiteSpace(source) || !File.Exists(source))
        {
            StatusChipText.Text = "Select a valid file first";
            return;
        }

        var detail = _detector.DetectDetailed();
        if (detail.Info.SupportLevel == DesktopSupportLevel.Unsupported)
        {
            StatusChipText.Text = "Unsupported desktop";
            return;
        }

        if (_activeBackend != null)
        {
            await _activeBackend.StopAsync();
        }

        _activeBackend = detail.Backend switch
        {
            LinuxBackendKind.WlrootsMpvpaper => new MpvPaperBackend(_processRunner, _env, _detector, _paths.StatePidsDirectory),
            LinuxBackendKind.X11Xwinwrap => new XwinwrapBackend(_processRunner, _env, _detector, _paths.StatePidsDirectory),
            _ => null,
        };

        if (_activeBackend == null)
        {
            StatusChipText.Text = "No supported backend";
            return;
        }

        _manualPause = false;
        _policyPause = false;
        _currentItem = new WallpaperItem
        {
            Title = Path.GetFileName(source),
            SourcePathOrUrl = source,
            Type = WallpaperType.Video,
            FitMode = (WallpaperFitMode)Math.Clamp(FitModeCombo.SelectedIndex, 0, 3),
            IsMuted = MuteCheck.IsChecked == true,
            Volume = VolumeSlider.Value / 100.0,
            Loop = LoopCheck.IsChecked == true,
        };

        try
        {
            await _activeBackend.StartAsync(_currentItem);
            StatusChipText.Text = "Playing";
            PauseResumeButton.IsEnabled = true;
            PauseResumeButton.Content = "Pause";
            StopButton.IsEnabled = true;
            await RefreshHwdecChipAsync();
            await EvaluatePolicyAsync();
        }
        catch (Exception ex)
        {
            StatusChipText.Text = $"Error: {ex.Message}";
        }
    }

    private async void PauseResume_Click(object? sender, RoutedEventArgs e)
    {
        if (_activeBackend == null)
        {
            return;
        }

        if (_manualPause)
        {
            _manualPause = false;
            await _activeBackend.ResumeAsync();
            PauseResumeButton.Content = "Pause";
            StatusChipText.Text = "Playing";
        }
        else
        {
            _manualPause = true;
            await _activeBackend.PauseAsync();
            PauseResumeButton.Content = "Resume";
            StatusChipText.Text = "Paused";
        }
    }

    private async void Stop_Click(object? sender, RoutedEventArgs e)
    {
        if (_activeBackend != null)
        {
            await _activeBackend.StopAsync();
        }
        _manualPause = false;
        _policyPause = false;
        PauseResumeButton.IsEnabled = false;
        PauseResumeButton.Content = "Pause";
        StopButton.IsEnabled = false;
        StatusChipText.Text = "Stopped";
        DecoderChipBorder.IsVisible = false;
        StatsReadoutText.Text = "CPU: 0.0% · RAM: 0 MB";
    }

    private void MuteCheck_Changed(object? sender, RoutedEventArgs e)
    {
        if (VolumeSlider != null)
        {
            VolumeSlider.IsEnabled = MuteCheck.IsChecked != true;
        }
    }

    private async void RuleSelection_Changed(object? sender, SelectionChangedEventArgs e) => await SaveAndEvaluateRulesAsync();

    private async void RuleCheck_Changed(object? sender, RoutedEventArgs e) => await SaveAndEvaluateRulesAsync();

    private async Task SaveAndEvaluateRulesAsync()
    {
        if (_settings == null)
        {
            return;
        }

        var rules = _settings.PerformanceRules;
        rules.PowerMode = (WallpaperPowerMode)Math.Clamp(PowerModeCombo.SelectedIndex, 0, 2);
        rules.PauseOnBattery = PauseBatteryCheck.IsChecked == true;
        rules.PauseInBatterySaver = PauseSaverCheck.IsChecked == true;
        rules.PauseWhenLockedOrDisplayOff = PauseLockedCheck.IsChecked == true;
        rules.PauseWhenDesktopCovered = PauseCoveredCheck.IsChecked == true;
        await _paths.SaveSettingsAsync(_settings);

        await EvaluatePolicyAsync();
    }

    private void MainTabs_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        UpdateStatsTimerState();
    }

    private void UpdateStatsTimerState()
    {
        if (_statsTimer == null)
        {
            return;
        }

        var isWallpaperTabVisible = MainTabs?.SelectedIndex == 0 && WindowState != WindowState.Minimized;
        if (isWallpaperTabVisible && !_statsTimer.IsEnabled)
        {
            _statsTimer.Start();
        }
        else if (!isWallpaperTabVisible && _statsTimer.IsEnabled)
        {
            _statsTimer.Stop();
        }
    }

    private async Task RefreshStatsAndPolicyAsync()
    {
        if (_activeBackend == null || _activeBackend.Status == WallpaperEngineStatus.Stopped)
        {
            return;
        }

        int rootPid = _activeBackend switch
        {
            MpvPaperBackend mp when mp.ActivePids.Count > 0 => mp.ActivePids[0],
            XwinwrapBackend xw when xw.ActivePid is int p => p,
            _ => 0,
        };

        if (rootPid > 0)
        {
            var usage = _statsProvider.Sample(rootPid);
            StatsReadoutText.Text = $"CPU: {usage.CpuPercent:0.0}% · RAM: {usage.MemoryMegabytes} MB";
        }

        await EvaluatePolicyAsync();
    }

    private async Task RefreshHwdecChipAsync()
    {
        var sock = _activeBackend switch
        {
            MpvPaperBackend mp => mp.ActiveSocketPaths.FirstOrDefault(),
            XwinwrapBackend xw => xw.ActiveSocketPath,
            _ => null,
        };

        if (string.IsNullOrEmpty(sock))
        {
            DecoderChipBorder.IsVisible = false;
            return;
        }

        try
        {
            await Task.Delay(300);
            var hwdec = await new MpvIpcClient(sock).GetHwdecCurrentAsync();
            if (!string.IsNullOrEmpty(hwdec))
            {
                DecoderChipText.Text = hwdec == "no" ? "Software decoding: high CPU. Try Optimize video." : $"GPU decode ({hwdec})";
                DecoderChipBorder.IsVisible = true;
            }
        }
        catch
        {
            DecoderChipBorder.IsVisible = false;
        }
    }

    private async Task EvaluatePolicyAsync()
    {
        if (_activeBackend == null || _activeBackend.Status == WallpaperEngineStatus.Stopped || _manualPause)
        {
            return;
        }

        var powerSnapshot = _powerMonitor.GetSnapshot();
        var coverageSnapshot = _coverageDetector.IsSupported ? _coverageDetector.EvaluateCoverage() : new CoverageSnapshot(false, false);
        var decision = WallpaperPolicyEvaluator.Evaluate(_settings.PerformanceRules, powerSnapshot, coverageSnapshot, 0, null);

        if (decision.PauseReason != null)
        {
            if (!_policyPause)
            {
                _policyPause = true;
                await _activeBackend.PauseAsync();
            }
            StatusChipText.Text = decision.PauseReason;
        }
        else if (_policyPause)
        {
            _policyPause = false;
            await _activeBackend.ResumeAsync();
            StatusChipText.Text = "Playing";
        }
    }

    private void DownloadUpdate_Click(object? sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrEmpty(_pendingUpdateUrl))
        {
            try
            {
                Process.Start(
                    new ProcessStartInfo
                    {
                        FileName = "xdg-open",
                        Arguments = _pendingUpdateUrl,
                        UseShellExecute = false,
                    }
                );
            }
            catch { }
        }
        UpdateBanner.IsVisible = false;
    }

    private void DismissUpdate_Click(object? sender, RoutedEventArgs e)
    {
        UpdateBanner.IsVisible = false;
    }
}
