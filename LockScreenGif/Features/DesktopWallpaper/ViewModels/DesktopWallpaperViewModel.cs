using System;
using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LockscreenGif.Contracts.Services;
using LockscreenGif.Features.DesktopWallpaper.Models;
using LockscreenGif.Features.DesktopWallpaper.Services;
using LockscreenGif.Features.DesktopWallpaper.Services.Library;
using LockscreenGif.Features.DesktopWallpaper.Services.Media;
using LockscreenGif.Features.DesktopWallpaper.Services.Performance;
using LockscreenGif.Features.DesktopWallpaper.Services.Renderers;
using LockscreenGif.Features.DesktopWallpaper.Services.System;
using Microsoft.UI.Dispatching;

namespace LockscreenGif.Features.DesktopWallpaper.ViewModels;

/// <summary>
/// ViewModel for the Desktop Wallpaper page supporting library management, video/web/image/exe types,
/// playlists, custom properties, and smart performance rules.
/// </summary>
public sealed class DesktopWallpaperViewModel : ObservableObject, IDisposable
{
    private readonly IWallpaperEngineService _engineService;
    private readonly IWallpaperLibraryService _libraryService;
    private readonly ILockscreenService _lockscreenService;
    private readonly DispatcherQueue _dispatcherQueue;
    private readonly SemaphoreSlim _applyGate = new(1, 1);
    private CancellationTokenSource? _renderCts;
    private readonly WallpaperSubscriptionBinder _subscriptionBinder;

    private string _statusText = "Stopped";
    public string StatusText
    {
        get => _statusText;
        set => SetProperty(ref _statusText, value);
    }

    private bool _isRunning;
    public bool IsRunning
    {
        get => _isRunning;
        set
        {
            if (SetProperty(ref _isRunning, value))
            {
                OnPropertyChanged(nameof(CanStart));
                OnPropertyChanged(nameof(CanStop));
                OnPropertyChanged(nameof(CanPauseResume));
                OnPropertyChanged(nameof(StartButtonVisibility));
                OnPropertyChanged(nameof(StopButtonVisibility));
                OnPropertyChanged(nameof(BusyVisibility));
            }
        }
    }

    private bool _isPaused;
    public bool IsPaused
    {
        get => _isPaused;
        set
        {
            if (SetProperty(ref _isPaused, value))
            {
                OnPropertyChanged(nameof(PauseResumeButtonText));
                OnPropertyChanged(nameof(PauseResumeGlyph));
            }
        }
    }

    private bool _isBusy;
    public bool IsBusy
    {
        get => _isBusy;
        set
        {
            if (SetProperty(ref _isBusy, value))
            {
                OnPropertyChanged(nameof(CanStart));
                OnPropertyChanged(nameof(CanStop));
                OnPropertyChanged(nameof(CanPauseResume));
                OnPropertyChanged(nameof(CanApply));
                OnPropertyChanged(nameof(CanApplyBoth));
                OnPropertyChanged(nameof(ApplyButtonTooltip));
                OnPropertyChanged(nameof(ApplyBothTooltip));
                OnPropertyChanged(nameof(StartButtonVisibility));
                OnPropertyChanged(nameof(StopButtonVisibility));
                OnPropertyChanged(nameof(BusyVisibility));
                StartCommand?.NotifyCanExecuteChanged();
                StopCommand?.NotifyCanExecuteChanged();
                TogglePauseCommand?.NotifyCanExecuteChanged();
                ApplyWallpaperCommand?.NotifyCanExecuteChanged();
                ApplyBothDesktopAndLockscreenCommand?.NotifyCanExecuteChanged();
            }
        }
    }

    private string? _errorMessage;
    public string? ErrorMessage
    {
        get => _errorMessage;
        set => SetProperty(ref _errorMessage, value);
    }

    private bool _hasError;
    public bool HasError
    {
        get => _hasError;
        set => SetProperty(ref _hasError, value);
    }

    private string? _syncNotice;
    public string? SyncNotice
    {
        get => _syncNotice;
        set => SetProperty(ref _syncNotice, value);
    }

    private bool _hasSyncNotice;
    public bool HasSyncNotice
    {
        get => _hasSyncNotice;
        set => SetProperty(ref _hasSyncNotice, value);
    }

    private bool _isMpvDownloading;
    public bool IsMpvDownloading
    {
        get => _isMpvDownloading;
        set => SetProperty(ref _isMpvDownloading, value);
    }

    private double _mpvDownloadProgress;
    public double MpvDownloadProgress
    {
        get => _mpvDownloadProgress;
        set => SetProperty(ref _mpvDownloadProgress, value);
    }

    public System.Windows.Input.ICommand RetryMpvDownloadCommand => new RelayCommand(() => _ = EnsureMpvRuntimeInBackgroundAsync());

    public bool IsRunAtStartup
    {
        get => WallpaperStartupService.IsStartupEnabled();
        set
        {
            WallpaperStartupService.SetStartupEnabled(value, WallpaperStartupService.GetStartupDelaySeconds());
            OnPropertyChanged();
        }
    }

    public bool IsAudioReactiveEnabled
    {
        get => _engineService.IsAudioReactiveEnabled;
        set
        {
            _engineService.IsAudioReactiveEnabled = value;
            OnPropertyChanged();
        }
    }

    private string? _originalWallpaperPath;
    public string? OriginalWallpaperPath
    {
        get => _originalWallpaperPath;
        set => SetProperty(ref _originalWallpaperPath, value);
    }

    private string? _activeTargetDescription;
    public string? ActiveTargetDescription
    {
        get => _activeTargetDescription;
        set => SetProperty(ref _activeTargetDescription, value);
    }

    private DisplayMonitor? _selectedMonitor;
    public DisplayMonitor? SelectedMonitor
    {
        get => _selectedMonitor;
        set
        {
            if (SetProperty(ref _selectedMonitor, value))
            {
                _engineService.SelectedMonitor = value;
            }
        }
    }

    private int _layoutModeIndex;
    public int LayoutModeIndex
    {
        get => _layoutModeIndex;
        set
        {
            if (SetProperty(ref _layoutModeIndex, value))
            {
                UpdateEngineLayoutMode();
            }
        }
    }

    private string _sourceInput = string.Empty;
    public string SourceInput
    {
        get => _sourceInput;
        set
        {
            if (SetProperty(ref _sourceInput, value))
            {
                OnPropertyChanged(nameof(CanApplyBoth));
                ApplyBothDesktopAndLockscreenCommand?.NotifyCanExecuteChanged();
            }
        }
    }

    private string _webUrlInput = string.Empty;
    public string WebUrlInput
    {
        get => _webUrlInput;
        set => SetProperty(ref _webUrlInput, value);
    }

    private string _wallpaperTitle = "No wallpaper selected";
    public string WallpaperTitle
    {
        get => _wallpaperTitle;
        set => SetProperty(ref _wallpaperTitle, value);
    }

    private string _wallpaperTypeDescription = "None";
    public string WallpaperTypeDescription
    {
        get => _wallpaperTypeDescription;
        set => SetProperty(ref _wallpaperTypeDescription, value);
    }

    private Microsoft.UI.Xaml.Media.ImageSource? _mediaPreviewThumbnail;
    public Microsoft.UI.Xaml.Media.ImageSource? MediaPreviewThumbnail
    {
        get => _mediaPreviewThumbnail;
        set => SetProperty(ref _mediaPreviewThumbnail, value);
    }

    private string _mediaMetadataSummary = string.Empty;
    public string MediaMetadataSummary
    {
        get => _mediaMetadataSummary;
        set => SetProperty(ref _mediaMetadataSummary, value);
    }

    private string? _urlValidationMessage;
    public string? UrlValidationMessage
    {
        get => _urlValidationMessage;
        set
        {
            if (SetProperty(ref _urlValidationMessage, value))
            {
                OnPropertyChanged(nameof(UrlValidationVisibility));
            }
        }
    }

    public Microsoft.UI.Xaml.Visibility UrlValidationVisibility =>
        string.IsNullOrWhiteSpace(UrlValidationMessage) ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;

    private CancellationTokenSource? _previewThumbCts;

    private bool _isMediaLoaded;
    public bool IsMediaLoaded
    {
        get => _isMediaLoaded;
        set
        {
            if (SetProperty(ref _isMediaLoaded, value))
            {
                OnPropertyChanged(nameof(CanApply));
                OnPropertyChanged(nameof(CanApplyBoth));
                OnPropertyChanged(nameof(ApplyButtonTooltip));
                OnPropertyChanged(nameof(ApplyBothTooltip));
                ApplyWallpaperCommand?.NotifyCanExecuteChanged();
                ApplyBothDesktopAndLockscreenCommand?.NotifyCanExecuteChanged();
            }
        }
    }

    private bool _isVideo;
    public bool IsVideo
    {
        get => _isVideo;
        set => SetProperty(ref _isVideo, value);
    }

    private bool _isWeb;
    public bool IsWeb
    {
        get => _isWeb;
        set => SetProperty(ref _isWeb, value);
    }

    private bool _isApplication;
    public bool IsApplication
    {
        get => _isApplication;
        set => SetProperty(ref _isApplication, value);
    }

    private int _fitModeIndex;
    public int FitModeIndex
    {
        get => _fitModeIndex;
        set
        {
            if (SetProperty(ref _fitModeIndex, value))
            {
                var mode = value switch
                {
                    1 => WallpaperFitMode.Fit,
                    2 => WallpaperFitMode.Stretch,
                    3 => WallpaperFitMode.Center,
                    _ => WallpaperFitMode.Fill,
                };
                _libraryService.Settings.SavedFitMode = mode;
                _ = _libraryService.SaveSettingsAsync();
                RunBackgroundTask(() => _engineService.SetFitModeAsync(mode), "Update wallpaper fit mode");
            }
        }
    }

    private double _volume = 50.0;
    public double Volume
    {
        get => _volume;
        set
        {
            if (SetProperty(ref _volume, value))
            {
                OnPropertyChanged(nameof(VolumeText));
                _libraryService.Settings.SavedVolume = Math.Clamp(value / 100.0, 0.0, 1.0);
                _ = _libraryService.SaveSettingsAsync();
                RunBackgroundTask(() => _engineService.SetVolumeAsync(value / 100.0), "Update wallpaper volume");
            }
        }
    }

    public string VolumeText => $"{(int)Math.Round(Volume)}%";

    private bool _isMuted = true;
    public bool IsMuted
    {
        get => _isMuted;
        set
        {
            if (SetProperty(ref _isMuted, value))
            {
                OnPropertyChanged(nameof(IsVolumeSliderEnabled));
                _libraryService.Settings.SavedIsMuted = value;
                _ = _libraryService.SaveSettingsAsync();
                RunBackgroundTask(() => _engineService.SetMutedAsync(value), "Update wallpaper mute");
            }
        }
    }

    public static readonly string[] SpeedOptions = ["0.25×", "0.5×", "0.75×", "1.0× (Normal)", "1.25×", "1.5×", "1.75×", "2.0×"];
    private static readonly double[] SpeedValues = [0.25, 0.5, 0.75, 1.0, 1.25, 1.5, 1.75, 2.0];

    public string[] AvailableSpeeds => SpeedOptions;

    private int _speedIndex = 3; // Default: 1.0× (Normal)
    public int SpeedIndex
    {
        get => _speedIndex;
        set
        {
            if (SetProperty(ref _speedIndex, value))
            {
                var speed = (value >= 0 && value < SpeedValues.Length) ? SpeedValues[value] : 1.0;
                _libraryService.Settings.SavedPlaybackSpeed = speed;
                _ = _libraryService.SaveSettingsAsync();
                RunBackgroundTask(() => _engineService.SetPlaybackRateAsync(speed), "Update wallpaper speed");
            }
        }
    }

    public string ApplyButtonTooltip =>
        CanApply ? "Apply selected wallpaper to desktop" : "Choose or drag a video, image, or web wallpaper file first to apply";

    public string ApplyBothTooltip =>
        CanApplyBoth
            ? "Apply this animation as both your desktop wallpaper and Windows lock screen"
            : "Choose or load a media file first to apply to both desktop and lock screen";

    private bool _loop = true;
    public bool Loop
    {
        get => _loop;
        set => SetProperty(ref _loop, value);
    }

    private CancellationTokenSource? _appearanceDebounceCts;
    private double _appearanceDimPercent;
    public double AppearanceDimPercent
    {
        get => _appearanceDimPercent;
        set
        {
            var clamped = Math.Clamp(value, WallpaperAppearance.MinDimPercent, WallpaperAppearance.MaxDimPercent);
            if (SetProperty(ref _appearanceDimPercent, clamped))
            {
                OnPropertyChanged(nameof(AppearanceDimText));
                OnPropertyChanged(nameof(AppearanceBatteryHintVisibility));
                ScheduleAppearanceApply();
            }
        }
    }

    private double _appearanceSaturationPercent = 100.0;
    public double AppearanceSaturationPercent
    {
        get => _appearanceSaturationPercent;
        set
        {
            var clamped = Math.Clamp(value, WallpaperAppearance.MinSaturationPercent, WallpaperAppearance.MaxSaturationPercent);
            if (SetProperty(ref _appearanceSaturationPercent, clamped))
            {
                OnPropertyChanged(nameof(AppearanceSaturationText));
                OnPropertyChanged(nameof(AppearanceBatteryHintVisibility));
                ScheduleAppearanceApply();
            }
        }
    }

    private double _appearanceSpeed = 1.0;
    public double AppearanceSpeed
    {
        get => _appearanceSpeed;
        set
        {
            var clamped = Math.Clamp(value, WallpaperAppearance.MinSpeed, WallpaperAppearance.MaxSpeed);
            if (SetProperty(ref _appearanceSpeed, clamped))
            {
                OnPropertyChanged(nameof(AppearanceSpeedText));
                ScheduleAppearanceApply();
            }
        }
    }

    private double _appearanceFocusX = 0.5;
    public double AppearanceFocusX
    {
        get => _appearanceFocusX;
        set
        {
            var clamped = Math.Clamp(value, 0.0, 1.0);
            if (SetProperty(ref _appearanceFocusX, clamped))
            {
                OnPropertyChanged(nameof(AppearanceFocusText));
                ScheduleAppearanceApply();
            }
        }
    }

    private double _appearanceFocusY = 0.5;
    public double AppearanceFocusY
    {
        get => _appearanceFocusY;
        set
        {
            var clamped = Math.Clamp(value, 0.0, 1.0);
            if (SetProperty(ref _appearanceFocusY, clamped))
            {
                OnPropertyChanged(nameof(AppearanceFocusText));
                ScheduleAppearanceApply();
            }
        }
    }

    public WallpaperAppearance CurrentAppearance =>
        new WallpaperAppearance(
            AppearanceDimPercent,
            AppearanceSaturationPercent,
            AppearanceSpeed,
            AppearanceFocusX,
            AppearanceFocusY
        ).Clamped();

    public string AppearanceDimText => $"{Math.Round(AppearanceDimPercent):0}%";
    public string AppearanceSaturationText => $"{Math.Round(AppearanceSaturationPercent):0}%";
    public string AppearanceSpeedText => $"{AppearanceSpeed:0.00}×";
    public string AppearanceFocusText =>
        Math.Abs(AppearanceFocusX - 0.5) < 0.02 && Math.Abs(AppearanceFocusY - 0.5) < 0.02
            ? "Center"
            : $"{Math.Round(AppearanceFocusX * 100):0}%, {Math.Round(AppearanceFocusY * 100):0}%";

    public Microsoft.UI.Xaml.Visibility AppearanceBatteryHintVisibility =>
        CurrentAppearance.UsesColorFilter ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    private void ScheduleAppearanceApply()
    {
        _appearanceDebounceCts?.Cancel();
        _appearanceDebounceCts?.Dispose();
        var cts = new CancellationTokenSource();
        _appearanceDebounceCts = cts;
        var target = CurrentAppearance;
        _ = Task.Run(
            async () =>
            {
                try
                {
                    await Task.Delay(150, cts.Token);
                    if (!cts.IsCancellationRequested)
                    {
                        await _engineService.SetAppearanceAsync(target);
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Logger.Warn($"Live appearance update failed: {ex.Message}");
                }
            },
            cts.Token
        );
    }

    public async Task PersistAppearanceAsync()
    {
        _libraryService.Settings.SavedAppearance = CurrentAppearance;
        _libraryService.Settings.SavedPlaybackSpeed = AppearanceSpeed;
        await _libraryService.SaveSettingsAsync();
    }

    public void ResetDim()
    {
        AppearanceDimPercent = 0.0;
        _ = PersistAppearanceAsync();
    }

    public void ResetSaturation()
    {
        AppearanceSaturationPercent = 100.0;
        _ = PersistAppearanceAsync();
    }

    public void ResetSpeed()
    {
        AppearanceSpeed = 1.0;
        _ = PersistAppearanceAsync();
    }

    public void ResetFocus()
    {
        AppearanceFocusX = 0.5;
        AppearanceFocusY = 0.5;
        _ = PersistAppearanceAsync();
    }

    public void ResetAllAppearance()
    {
        AppearanceDimPercent = 0.0;
        AppearanceSaturationPercent = 100.0;
        AppearanceSpeed = 1.0;
        AppearanceFocusX = 0.5;
        AppearanceFocusY = 0.5;
        _ = PersistAppearanceAsync();
    }

    private bool _forwardInput;
    public bool ForwardInput
    {
        get => _forwardInput;
        set
        {
            if (SetProperty(ref _forwardInput, value))
            {
                RunBackgroundTask(() => _engineService.SetForwardInputAsync(value), "Update mouse forwarding");
            }
        }
    }

    private bool _allowAdvancedExecutables;
    public bool AllowAdvancedExecutables
    {
        get => _allowAdvancedExecutables;
        set
        {
            if (SetProperty(ref _allowAdvancedExecutables, value))
            {
                _engineService.AllowAdvancedExecutables = value;
            }
        }
    }

    public bool PauseWhenFullscreenAppActive
    {
        get => _engineService.PerformanceMonitor.Rules.PauseWhenFullscreenAppActive;
        set
        {
            _engineService.PerformanceMonitor.Rules.PauseWhenFullscreenAppActive = value;
            OnPropertyChanged();
        }
    }

    public int CoverageSensitivityIndex
    {
        get => (int)_engineService.PerformanceMonitor.Rules.CoverageSensitivity;
        set
        {
            var next = (Services.Performance.CoverageSensitivity)Math.Clamp(value, 0, 2);
            if (_engineService.PerformanceMonitor.Rules.CoverageSensitivity != next)
            {
                _engineService.PerformanceMonitor.Rules.CoverageSensitivity = next;
                OnPropertyChanged();
                _engineService.PerformanceMonitor.EvaluateNow();
                _ = _libraryService.SaveSettingsAsync();
            }
        }
    }

    public string IgnoreCoverageAppsText
    {
        get => string.Join(", ", _engineService.PerformanceMonitor.Rules.IgnoreCoverageProcessNames);
        set
        {
            var list = value
                .Split([',', ';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => !string.IsNullOrEmpty(s))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
            _engineService.PerformanceMonitor.Rules.IgnoreCoverageProcessNames.Clear();
            _engineService.PerformanceMonitor.Rules.IgnoreCoverageProcessNames.AddRange(list);
            OnPropertyChanged();
            _engineService.PerformanceMonitor.EvaluateNow();
            _ = _libraryService.SaveSettingsAsync();
        }
    }

    public string CoverageDetailsText => _engineService.PerformanceMonitor.CoverageDetailsText;

    public bool PauseWhenDesktopCovered
    {
        get => _engineService.PerformanceMonitor.Rules.PauseWhenDesktopCovered;
        set
        {
            if (_engineService.PerformanceMonitor.Rules.PauseWhenDesktopCovered != value)
            {
                _engineService.PerformanceMonitor.Rules.PauseWhenDesktopCovered = value;
                OnPropertyChanged();
                _engineService.PerformanceMonitor.EvaluateNow();
                _ = _libraryService.SaveSettingsAsync();
            }
        }
    }

    public int PowerModeIndex
    {
        get => (int)_engineService.PerformanceMonitor.Rules.PowerMode;
        set
        {
            var mode = value switch
            {
                0 => WallpaperPowerMode.Quality,
                2 => WallpaperPowerMode.BatterySaver,
                _ => WallpaperPowerMode.Balanced,
            };
            if (_engineService.PerformanceMonitor.Rules.PowerMode != mode)
            {
                _engineService.PerformanceMonitor.Rules.PowerMode = mode;
                OnPropertyChanged();
            }
        }
    }

    public int OnBatteryActionIndex
    {
        get => PauseOnBattery ? 0 : 1;
        set
        {
            var pause = value == 0;
            if (PauseOnBattery != pause)
            {
                PauseOnBattery = pause;
                OnPropertyChanged();
            }
        }
    }

    public bool ResumeWallpaperOnStartup
    {
        get => _engineService.PerformanceMonitor.Rules.ResumeWallpaperOnStartup;
        set
        {
            if (_engineService.PerformanceMonitor.Rules.ResumeWallpaperOnStartup != value)
            {
                _engineService.PerformanceMonitor.Rules.ResumeWallpaperOnStartup = value;
                OnPropertyChanged();
            }
        }
    }

    public bool PauseOnBattery
    {
        get => _engineService.PerformanceMonitor.Rules.PauseOnBattery;
        set
        {
            _engineService.PerformanceMonitor.Rules.PauseOnBattery = value;
            OnPropertyChanged();
        }
    }

    public bool PauseInBatterySaver
    {
        get => _engineService.PerformanceMonitor.Rules.PauseInBatterySaver;
        set
        {
            _engineService.PerformanceMonitor.Rules.PauseInBatterySaver = value;
            OnPropertyChanged();
        }
    }

    public bool AllowHighFrameRateOnBattery
    {
        get => _engineService.PerformanceMonitor.Rules.AllowHighFrameRateOnBattery;
        set
        {
            if (_engineService.PerformanceMonitor.Rules.AllowHighFrameRateOnBattery != value)
            {
                _engineService.PerformanceMonitor.Rules.AllowHighFrameRateOnBattery = value;
                OnPropertyChanged();
                _ = _libraryService.SaveSettingsAsync();
            }
        }
    }

    public bool PauseWhenLockedOrDisplayOff
    {
        get => _engineService.PerformanceMonitor.Rules.PauseWhenLockedOrDisplayOff;
        set
        {
            _engineService.PerformanceMonitor.Rules.PauseWhenLockedOrDisplayOff = value;
            OnPropertyChanged();
        }
    }

    public int AwayModeIndex
    {
        get
        {
            var rules = _engineService.PerformanceMonitor.Rules;
            return rules.AwayMode switch
            {
                AwayPauseMode.FollowWindowsPowerSettings => 0,
                AwayPauseMode.Never => 6,
                AwayPauseMode.AfterMinutes => rules.AwayMinutes switch
                {
                    1 => 1,
                    2 => 2,
                    5 => 3,
                    10 => 4,
                    _ => 5,
                },
                _ => 0,
            };
        }
        set
        {
            var rules = _engineService.PerformanceMonitor.Rules;
            switch (value)
            {
                case 0:
                    rules.AwayMode = AwayPauseMode.FollowWindowsPowerSettings;
                    break;
                case 1:
                    rules.AwayMode = AwayPauseMode.AfterMinutes;
                    rules.AwayMinutes = 1;
                    break;
                case 2:
                    rules.AwayMode = AwayPauseMode.AfterMinutes;
                    rules.AwayMinutes = 2;
                    break;
                case 3:
                    rules.AwayMode = AwayPauseMode.AfterMinutes;
                    rules.AwayMinutes = 5;
                    break;
                case 4:
                    rules.AwayMode = AwayPauseMode.AfterMinutes;
                    rules.AwayMinutes = 10;
                    break;
                case 5:
                    rules.AwayMode = AwayPauseMode.AfterMinutes;
                    rules.AwayMinutes = 15;
                    break;
                default:
                    rules.AwayMode = AwayPauseMode.Never;
                    break;
            }
            OnPropertyChanged();
            _ = _libraryService.SaveSettingsAsync();
        }
    }

    public bool FreeResourcesWhenScreenOffOrLocked
    {
        get => _engineService.PerformanceMonitor.Rules.FreeResourcesWhenScreenOffOrLocked;
        set
        {
            _engineService.PerformanceMonitor.Rules.FreeResourcesWhenScreenOffOrLocked = value;
            OnPropertyChanged();
            _ = _libraryService.SaveSettingsAsync();
        }
    }

    public bool KeepPcAwakeWhilePlaying
    {
        get => _engineService.PerformanceMonitor.Rules.KeepPcAwakeWhilePlaying;
        set
        {
            _engineService.PerformanceMonitor.Rules.KeepPcAwakeWhilePlaying = value;
            OnPropertyChanged();
            _ = _libraryService.SaveSettingsAsync();
        }
    }

    private int _fpsLimitIndex = 3; // 0: 15 FPS, 1: 24 FPS, 2: 30 FPS, 3: 60 FPS, 4: Match monitor (144 Hz), 5: Adaptive
    public int FpsLimitIndex
    {
        get => _fpsLimitIndex;
        set
        {
            if (SetProperty(ref _fpsLimitIndex, value))
            {
                _engineService.PerformanceMonitor.Rules.TargetFps = value switch
                {
                    0 => 15,
                    1 => 24,
                    2 => 30,
                    3 => 60,
                    4 => 144, // Match native 144Hz monitor
                    5 => -1, // Adaptive
                    _ => 60,
                };
            }
        }
    }

    public bool LowerDecodeQuality
    {
        get => _engineService.PerformanceMonitor.Rules.LowerDecodeQuality;
        set
        {
            _engineService.PerformanceMonitor.Rules.LowerDecodeQuality = value;
            OnPropertyChanged();
        }
    }

    public bool PreferMpvForVideos
    {
        get => _engineService.PerformanceMonitor.Rules.PreferMpvForVideos;
        set
        {
            if (_engineService.PerformanceMonitor.Rules.PreferMpvForVideos != value)
            {
                _engineService.PerformanceMonitor.Rules.PreferMpvForVideos = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(VideoRendererIndex));
            }
        }
    }

    public int VideoRendererIndex
    {
        get => PreferMpvForVideos ? 0 : 1;
        set => PreferMpvForVideos = value == 0;
    }

    public bool OptimizeHighSpecVideosOnImport
    {
        get => _engineService.PerformanceMonitor.Rules.OptimizeHighSpecVideosOnImport;
        set
        {
            if (_engineService.PerformanceMonitor.Rules.OptimizeHighSpecVideosOnImport != value)
            {
                _engineService.PerformanceMonitor.Rules.OptimizeHighSpecVideosOnImport = value;
                OnPropertyChanged();
            }
        }
    }

    public bool KeepRunningOnAppClose
    {
        get => _engineService.PerformanceMonitor.Rules.KeepRunningOnAppClose;
        set
        {
            if (_engineService.PerformanceMonitor.Rules.KeepRunningOnAppClose != value)
            {
                _engineService.PerformanceMonitor.Rules.KeepRunningOnAppClose = value;
                OnPropertyChanged();
                if (_engineService.IsRunning && _engineService is Services.WallpaperEngineService engineSvc)
                {
                    RunBackgroundTask(() => engineSvc.SetKeepRunningOnAppCloseAsync(value), "KeepRunningOnAppClose");
                }
            }
        }
    }

    public static readonly string[] PerformancePresets = ["Max Quality", "Balanced", "Energy Saver", "Ultra Light"];
    public string[] AvailablePresets => PerformancePresets;

    private int _selectedPresetIndex = 1; // Default: Balanced
    public int SelectedPresetIndex
    {
        get => _selectedPresetIndex;
        set
        {
            if (SetProperty(ref _selectedPresetIndex, value))
            {
                ApplyPerformancePreset(value);
            }
        }
    }

    public void ApplyPerformancePreset(int presetIndex)
    {
        switch (presetIndex)
        {
            case 0: // Max Quality: 144 Hz Match monitor, high quality, pause fullscreen only
                FpsLimitIndex = 4;
                LowerDecodeQuality = false;
                PauseWhenFullscreenAppActive = true;
                PauseWhenDesktopCovered = false;
                PauseOnBattery = false;
                PauseInBatterySaver = true;
                break;
            case 1: // Balanced: 60 FPS, smart scaling, standard auto-pause
                FpsLimitIndex = 3;
                LowerDecodeQuality = false;
                PauseWhenFullscreenAppActive = true;
                PauseWhenDesktopCovered = true;
                PauseOnBattery = false;
                PauseInBatterySaver = true;
                break;
            case 2: // Energy Saver: 24 FPS, auto pause on battery
                FpsLimitIndex = 1;
                LowerDecodeQuality = true;
                PauseWhenFullscreenAppActive = true;
                PauseWhenDesktopCovered = true;
                PauseOnBattery = true;
                PauseInBatterySaver = true;
                break;
            case 3: // Ultra Light: 15 FPS, low decode quality, aggressive pause
                FpsLimitIndex = 0;
                LowerDecodeQuality = true;
                PauseWhenFullscreenAppActive = true;
                PauseWhenDesktopCovered = true;
                PauseOnBattery = true;
                PauseInBatterySaver = true;
                break;
        }
        OnPropertyChanged(nameof(FpsLimitIndex));
        OnPropertyChanged(nameof(LowerDecodeQuality));
        OnPropertyChanged(nameof(PauseWhenFullscreenAppActive));
        OnPropertyChanged(nameof(PauseWhenDesktopCovered));
        OnPropertyChanged(nameof(PauseOnBattery));
        OnPropertyChanged(nameof(PauseInBatterySaver));
    }

    public string BatteryImpactEstimate
    {
        get
        {
            if (!IsRunning || IsPaused)
            {
                return "Negligible (< 0.2%/hr)";
            }
            if (double.TryParse(_cpuUsageText.TrimEnd('%'), NumberStyles.Float, CultureInfo.InvariantCulture, out var cpu))
            {
                if (cpu < 1.0)
                {
                    return "About 0.5% drain/hr";
                }
                if (cpu < 4.0)
                {
                    return "About 1.5% drain/hr";
                }
                return "About 3-4% drain/hr";
            }
            return "About 1% drain/hr";
        }
    }

    private string _cpuUsageText = "0.0%";
    public string CpuUsageText
    {
        get => _cpuUsageText;
        set => SetProperty(ref _cpuUsageText, value);
    }

    private string _memoryUsageText = "0 MB";
    public string MemoryUsageText
    {
        get => _memoryUsageText;
        set => SetProperty(ref _memoryUsageText, value);
    }

    private string _gpuDescriptionText = "Hardware Accelerated";
    public string GpuDescriptionText
    {
        get => _gpuDescriptionText;
        set => SetProperty(ref _gpuDescriptionText, value);
    }

    private bool _isAutoPaused;
    public bool IsAutoPaused
    {
        get => _isAutoPaused;
        set => SetProperty(ref _isAutoPaused, value);
    }

    private string? _autoPausedReasonText;
    public string? AutoPausedReasonText
    {
        get => _autoPausedReasonText;
        set => SetProperty(ref _autoPausedReasonText, value);
    }

    // Library and Playlist properties
    public ObservableCollection<WallpaperLibraryEntry> LibraryItems { get; } = [];
    public ObservableCollection<WallpaperCustomProperty> CustomProperties { get; } = [];

    public bool IsLibraryEmpty => LibraryItems.Count == 0;
    public string LibraryCountText => $"{LibraryItems.Count} item{(LibraryItems.Count == 1 ? "" : "s")}";

    private string _searchQuery = string.Empty;
    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value))
            {
                RefreshLibraryView();
            }
        }
    }

    private bool _filterFavoritesOnly;
    public bool FilterFavoritesOnly
    {
        get => _filterFavoritesOnly;
        set
        {
            if (SetProperty(ref _filterFavoritesOnly, value))
            {
                RefreshLibraryView();
            }
        }
    }

    private WallpaperLibraryEntry? _selectedLibraryEntry;
    public WallpaperLibraryEntry? SelectedLibraryEntry
    {
        get => _selectedLibraryEntry;
        set
        {
            if (SetProperty(ref _selectedLibraryEntry, value))
            {
                if (value != null)
                {
                    LoadSource(value.SourcePathOrUrl);
                    _ = LoadCustomPropertiesForEntryAsync(value);
                }
            }
        }
    }

    public bool IsPlaylistEnabled
    {
        get => _libraryService.Playlist.IsEnabled;
        set
        {
            _libraryService.Playlist.IsEnabled = value;
            _ = _libraryService.SaveSettingsAsync();
            OnPropertyChanged();
        }
    }

    private int _playlistIntervalIndex = 2; // 30 min
    public int PlaylistIntervalIndex
    {
        get => _playlistIntervalIndex;
        set
        {
            if (SetProperty(ref _playlistIntervalIndex, value))
            {
                _libraryService.Playlist.IntervalMinutes = value switch
                {
                    0 => 5,
                    1 => 15,
                    2 => 30,
                    3 => 60,
                    4 => 1440,
                    _ => 30,
                };
                _ = _libraryService.SaveSettingsAsync();
            }
        }
    }

    private bool _hasCustomProperties;
    public bool HasCustomProperties
    {
        get => _hasCustomProperties;
        set => SetProperty(ref _hasCustomProperties, value);
    }

    public ObservableCollection<DisplayMonitor> Monitors { get; } = [];

    public bool CanStart => !IsRunning && !IsBusy && IsMediaLoaded;
    public bool CanStop => IsRunning && !IsBusy;
    public bool CanPauseResume => IsRunning && !IsBusy;
    public bool CanApply => IsMediaLoaded && !IsBusy;
    public bool CanApplyBoth => CanApply && !string.IsNullOrWhiteSpace(SourceInput) && File.Exists(SourceInput) && !IsBusy;

    public string PauseResumeButtonText => IsPaused ? "Resume" : "Pause";
    public string PauseResumeGlyph => IsPaused ? "\uE768" : "\uE769";

    public string NowPlayingTitle =>
        IsRunning
            ? (
                string.IsNullOrWhiteSpace(WallpaperTitle) || WallpaperTitle == "No wallpaper selected"
                    ? "Desktop Wallpaper"
                    : WallpaperTitle
            )
            : (IsMediaLoaded ? $"{WallpaperTitle} (Ready)" : "Nothing playing");

    public string StateBadgeText => WallpaperRuntimePolicy.FormatStatusLabel(_engineService.Status, IsAutoPaused, AutoPausedReasonText);

    public string CpuTextWithLabel => $"CPU: {CpuUsageText}";
    public string MemoryTextWithLabel => $"RAM: {MemoryUsageText}";

    private string? _gpuUsageText;
    public string? GpuUsageText
    {
        get => _gpuUsageText;
        set
        {
            if (SetProperty(ref _gpuUsageText, value))
            {
                OnPropertyChanged(nameof(GpuTextWithLabel));
                OnPropertyChanged(nameof(GpuUsageVisibility));
            }
        }
    }

    public string GpuTextWithLabel => string.IsNullOrWhiteSpace(GpuUsageText) ? string.Empty : $"GPU: {GpuUsageText}";

    public Microsoft.UI.Xaml.Visibility GpuUsageVisibility =>
        IsRunning && !string.IsNullOrWhiteSpace(GpuUsageText)
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    private string? _decoderChipText;
    public string? DecoderChipText
    {
        get => _decoderChipText;
        set
        {
            if (SetProperty(ref _decoderChipText, value))
            {
                OnPropertyChanged(nameof(DecoderChipVisibility));
            }
        }
    }

    public Microsoft.UI.Xaml.Visibility DecoderChipVisibility =>
        IsRunning && !string.IsNullOrWhiteSpace(DecoderChipText)
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    public bool IsVolumeSliderEnabled => HasActiveWallpaper && !IsMuted;

    public Microsoft.UI.Xaml.Visibility ResourceUsageVisibility =>
        IsRunning ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility AutoPausedVisibility =>
        IsAutoPaused && !string.IsNullOrWhiteSpace(AutoPausedReasonText)
            ? Microsoft.UI.Xaml.Visibility.Visible
            : Microsoft.UI.Xaml.Visibility.Collapsed;

    public bool HasActiveWallpaper => IsRunning || IsMediaLoaded;

    public bool HasMultipleMonitors => Monitors.Count > 1;

    public bool IsMonitorPickerEnabled => LayoutModeIndex != 0 && Monitors.Count > 1;

    public Microsoft.UI.Xaml.Visibility SingleDisplayNoticeVisibility =>
        Monitors.Count <= 1 ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility MultiDisplayControlsVisibility =>
        Monitors.Count > 1 ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility MediaSelectedVisibility =>
        IsMediaLoaded ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility MediaPlaceholderVisibility =>
        IsMediaLoaded ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;

    public Microsoft.UI.Xaml.Visibility StartButtonVisibility =>
        IsRunning ? Microsoft.UI.Xaml.Visibility.Collapsed : Microsoft.UI.Xaml.Visibility.Visible;

    public Microsoft.UI.Xaml.Visibility StopButtonVisibility =>
        IsRunning ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility EmptyLibraryVisibility =>
        LibraryItems.Count == 0 ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility LibraryListVisibility =>
        LibraryItems.Count > 0 ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public Microsoft.UI.Xaml.Visibility BusyVisibility =>
        IsBusy ? Microsoft.UI.Xaml.Visibility.Visible : Microsoft.UI.Xaml.Visibility.Collapsed;

    public IAsyncRelayCommand StartCommand { get; }
    public IAsyncRelayCommand StopCommand { get; }
    public IAsyncRelayCommand TogglePauseCommand { get; }
    public IAsyncRelayCommand ApplyWallpaperCommand { get; }
    public IAsyncRelayCommand ApplyBothDesktopAndLockscreenCommand { get; }
    public IRelayCommand RefreshMonitorsCommand { get; }

    public IAsyncRelayCommand<WallpaperLibraryEntry> ApplyLibraryEntryCommand { get; }
    public IAsyncRelayCommand<WallpaperLibraryEntry> DeleteLibraryEntryCommand { get; }
    public IAsyncRelayCommand<WallpaperLibraryEntry> ToggleFavoriteCommand { get; }
    public IAsyncRelayCommand RotateNextCommand { get; }
    public IAsyncRelayCommand ClearSelectionCommand { get; }

    public DesktopWallpaperViewModel(
        IWallpaperEngineService engineService,
        IWallpaperLibraryService libraryService,
        ILockscreenService lockscreenService
    )
    {
        _engineService = engineService;
        _libraryService = libraryService;
        _lockscreenService = lockscreenService;
        _dispatcherQueue = DispatcherQueue.GetForCurrentThread();

        StartCommand = new AsyncRelayCommand(StartAsync, () => CanStart);
        StopCommand = new AsyncRelayCommand(StopAsync, () => CanStop);
        TogglePauseCommand = new AsyncRelayCommand(TogglePauseAsync, () => CanPauseResume);
        ApplyWallpaperCommand = new AsyncRelayCommand(ApplyWallpaperAsync, () => CanApply);
        ApplyBothDesktopAndLockscreenCommand = new AsyncRelayCommand(ApplyBothDesktopAndLockscreenAsync, () => CanApplyBoth);
        RefreshMonitorsCommand = new RelayCommand(RefreshMonitors);

        ApplyLibraryEntryCommand = new AsyncRelayCommand<WallpaperLibraryEntry>(ApplyLibraryEntryAsync);
        DeleteLibraryEntryCommand = new AsyncRelayCommand<WallpaperLibraryEntry>(DeleteLibraryEntryAsync);
        ToggleFavoriteCommand = new AsyncRelayCommand<WallpaperLibraryEntry>(ToggleFavoriteAsync);
        RotateNextCommand = new AsyncRelayCommand(RotateNextAsync);
        ClearSelectionCommand = new AsyncRelayCommand(ClearSelectionAsync);

        _subscriptionBinder = new WallpaperSubscriptionBinder(
            () =>
            {
                _engineService.StatusChanged += EngineService_StatusChanged;
                _engineService.PerformanceMonitor.ResourceUsageUpdated += PerformanceMonitor_ResourceUsageUpdated;
                _engineService.PerformanceMonitor.AutoPauseStateChanged += PerformanceMonitor_AutoPauseStateChanged;
                _libraryService.LibraryChanged += LibraryService_LibraryChanged;
                _libraryService.ActiveWallpaperChanged += LibraryService_ActiveWallpaperChanged;
            },
            () =>
            {
                _engineService.StatusChanged -= EngineService_StatusChanged;
                _engineService.PerformanceMonitor.ResourceUsageUpdated -= PerformanceMonitor_ResourceUsageUpdated;
                _engineService.PerformanceMonitor.AutoPauseStateChanged -= PerformanceMonitor_AutoPauseStateChanged;
                _libraryService.LibraryChanged -= LibraryService_LibraryChanged;
                _libraryService.ActiveWallpaperChanged -= LibraryService_ActiveWallpaperChanged;
            }
        );
        AttachSubscriptions();

        _ = InitializeLibraryAsync();
        RefreshFromEngine();
    }

    public void AttachSubscriptions() => _subscriptionBinder.Attach();

    public void DetachSubscriptions() => _subscriptionBinder.Detach();

    public void Dispose() => _subscriptionBinder.Dispose();

    private void PerformanceMonitor_ResourceUsageUpdated(object? sender, WallpaperResourceUsage usage)
    {
        _dispatcherQueue.TryEnqueue(() =>
        {
            CpuUsageText = $"{usage.CpuPercent:F1}%";
            MemoryUsageText = $"{usage.MemoryMegabytes} MB";
            GpuDescriptionText = usage.GpuDescription;
            GpuUsageText = usage.GpuPercent.HasValue ? $"{usage.GpuPercent.Value:F1}%" : null;
            DecoderChipText =
                string.IsNullOrWhiteSpace(usage.HwdecBackend) || usage.HwdecBackend == "none"
                    ? null
                    : (
                        string.Equals(usage.HwdecBackend, "no", StringComparison.OrdinalIgnoreCase)
                            ? "Software decoding: high CPU. Try Optimize video."
                            : $"GPU decode ({usage.HwdecBackend})"
                    );
        });
    }

    private void PerformanceMonitor_AutoPauseStateChanged(object? sender, (bool IsPaused, string? Reason) e)
    {
        _dispatcherQueue.TryEnqueue(() =>
        {
            IsAutoPaused = e.IsPaused;
            AutoPausedReasonText = e.Reason;
            OnPropertyChanged(nameof(StateBadgeText));
            OnPropertyChanged(nameof(CoverageDetailsText));
        });
    }

    private void LibraryService_LibraryChanged(object? sender, EventArgs e)
    {
        var recoveryNotice = _libraryService.ConsumeRecoveryNotice();
        _dispatcherQueue.TryEnqueue(() =>
        {
            RefreshLibraryView();
            if (!string.IsNullOrWhiteSpace(recoveryNotice))
            {
                SyncNotice = recoveryNotice;
                HasSyncNotice = true;
            }
        });
    }

    private void LibraryService_ActiveWallpaperChanged(object? sender, WallpaperLibraryEntry entry)
    {
        _dispatcherQueue.TryEnqueue(async () =>
        {
            try
            {
                LoadSource(entry.SourcePathOrUrl);
                await ApplyWallpaperAsync();
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Logger.Warn($"Failed to switch active wallpaper: {ex.Message}");
                ErrorMessage = "Could not switch to the selected wallpaper.";
                HasError = true;
            }
        });
    }

    private async Task InitializeLibraryAsync()
    {
        await _libraryService.InitializeAsync();
        var settings = _libraryService.Settings;
        var missingSavedFile = false;
        if (
            !string.IsNullOrWhiteSpace(settings.LastActiveWallpaperPath)
            && !settings.LastActiveWallpaperPath.StartsWith("http", StringComparison.OrdinalIgnoreCase)
            && !File.Exists(settings.LastActiveWallpaperPath)
        )
        {
            missingSavedFile = true;
            await _libraryService.ClearActiveWallpaperAsync();
        }

        var recoveryNotice = _libraryService.ConsumeRecoveryNotice();
        _dispatcherQueue.TryEnqueue(() =>
        {
            _fitModeIndex = settings.SavedFitMode switch
            {
                WallpaperFitMode.Fit => 1,
                WallpaperFitMode.Stretch => 2,
                WallpaperFitMode.Center => 3,
                _ => 0,
            };
            _volume = Math.Clamp(settings.SavedVolume * 100.0, 0.0, 100.0);
            _isMuted = settings.SavedIsMuted;
            _loop = settings.SavedLoop;
            var savedApp = (settings.SavedAppearance ?? WallpaperAppearance.Default).Clamped();
            _appearanceDimPercent = savedApp.DimPercent;
            _appearanceSaturationPercent = savedApp.SaturationPercent;
            _appearanceSpeed = savedApp.Speed;
            _appearanceFocusX = savedApp.FocusX;
            _appearanceFocusY = savedApp.FocusY;
            OnPropertyChanged(nameof(FitModeIndex));
            OnPropertyChanged(nameof(Volume));
            OnPropertyChanged(nameof(VolumeText));
            OnPropertyChanged(nameof(IsMuted));
            OnPropertyChanged(nameof(IsVolumeSliderEnabled));
            OnPropertyChanged(nameof(Loop));
            OnPropertyChanged(nameof(AppearanceDimPercent));
            OnPropertyChanged(nameof(AppearanceSaturationPercent));
            OnPropertyChanged(nameof(AppearanceSpeed));
            OnPropertyChanged(nameof(AppearanceFocusX));
            OnPropertyChanged(nameof(AppearanceFocusY));
            OnPropertyChanged(nameof(AppearanceDimText));
            OnPropertyChanged(nameof(AppearanceSaturationText));
            OnPropertyChanged(nameof(AppearanceSpeedText));
            OnPropertyChanged(nameof(AppearanceFocusText));
            OnPropertyChanged(nameof(AppearanceBatteryHintVisibility));

            RefreshLibraryView();
            if (missingSavedFile)
            {
                SyncNotice = "Previously applied wallpaper file was moved or deleted. Please select another video.";
                HasSyncNotice = true;
            }
            else if (!string.IsNullOrWhiteSpace(recoveryNotice))
            {
                SyncNotice = recoveryNotice;
                HasSyncNotice = true;
            }
        });
    }

    private void RefreshLibraryView()
    {
        var items = _libraryService.Items.AsEnumerable();

        if (FilterFavoritesOnly)
        {
            items = items.Where(x => x.IsFavorite);
        }

        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            var q = SearchQuery.Trim().ToLowerInvariant();
            items = items.Where(x => x.Title.ToLowerInvariant().Contains(q) || x.Tags.Any(t => t.ToLowerInvariant().Contains(q)));
        }

        LibraryItems.Clear();
        foreach (var item in items)
        {
            LibraryItems.Add(item);
        }

        OnPropertyChanged(nameof(IsLibraryEmpty));
        OnPropertyChanged(nameof(LibraryCountText));
        OnPropertyChanged(nameof(EmptyLibraryVisibility));
        OnPropertyChanged(nameof(LibraryListVisibility));
    }

    private async Task ApplyLibraryEntryAsync(WallpaperLibraryEntry? entry)
    {
        if (entry == null)
        {
            return;
        }

        SelectedLibraryEntry = entry;
        LoadSource(entry.SourcePathOrUrl);
        await ApplyWallpaperAsync();

        if (SelectedMonitor != null)
        {
            await _libraryService.SetMonitorSelectionAsync(SelectedMonitor.DeviceName, entry.Id);
        }
    }

    private async Task DeleteLibraryEntryAsync(WallpaperLibraryEntry? entry)
    {
        if (entry == null)
        {
            return;
        }

        await _libraryService.RemoveAsync(entry.Id);
    }

    private async Task ToggleFavoriteAsync(WallpaperLibraryEntry? entry)
    {
        if (entry == null)
        {
            return;
        }

        await _libraryService.ToggleFavoriteAsync(entry.Id);
    }

    private async Task RotateNextAsync()
    {
        await _libraryService.RotatePlaylistNextAsync();
    }

    private async Task LoadCustomPropertiesForEntryAsync(WallpaperLibraryEntry entry)
    {
        CustomProperties.Clear();
        var descriptor = await _libraryService.ReadDescriptorAsync(entry.SourcePathOrUrl);
        if (descriptor != null && descriptor.Properties.Count > 0)
        {
            HasCustomProperties = true;
            foreach (var prop in descriptor.Properties)
            {
                if (entry.CustomProperties.TryGetValue(prop.Id, out var savedVal))
                {
                    prop.Value = savedVal;
                }
                CustomProperties.Add(prop);
            }
        }
        else
        {
            HasCustomProperties = false;
        }
    }

    private void EngineService_StatusChanged(object? sender, WallpaperEngineStatus status)
    {
        _dispatcherQueue.TryEnqueue(RefreshFromEngine);
    }

    public void RefreshFromEngine()
    {
        IsRunning = _engineService.IsRunning;
        IsPaused = _engineService.Status == WallpaperEngineStatus.Paused;

        StatusText = _engineService.Status switch
        {
            WallpaperEngineStatus.Running => "Running",
            WallpaperEngineStatus.Starting => "Starting…",
            WallpaperEngineStatus.Paused => "Paused",
            WallpaperEngineStatus.Error => "Attachment error",
            _ => "Stopped",
        };

        ErrorMessage = _engineService.CurrentErrorMessage;
        HasError = !string.IsNullOrWhiteSpace(ErrorMessage);
        OriginalWallpaperPath = _engineService.OriginalWallpaperPath;
        ActiveTargetDescription = _engineService.ActiveTargetDescription;

        Monitors.Clear();
        foreach (var monitor in _engineService.Monitors)
        {
            Monitors.Add(monitor);
        }

        SelectedMonitor = _engineService.SelectedMonitor;
        LayoutModeIndex = _engineService.LayoutMode switch
        {
            WallpaperLayoutMode.SingleMonitor => 1,
            WallpaperLayoutMode.Duplicate => 2,
            _ => 0,
        };

        StartCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        TogglePauseCommand.NotifyCanExecuteChanged();
        ApplyWallpaperCommand.NotifyCanExecuteChanged();
        ApplyBothDesktopAndLockscreenCommand?.NotifyCanExecuteChanged();

        OnPropertyChanged(nameof(CanStart));
        OnPropertyChanged(nameof(CanStop));
        OnPropertyChanged(nameof(CanPauseResume));
        OnPropertyChanged(nameof(CanApplyBoth));
        OnPropertyChanged(nameof(StartButtonVisibility));
        OnPropertyChanged(nameof(StopButtonVisibility));
        OnPropertyChanged(nameof(NowPlayingTitle));
        OnPropertyChanged(nameof(StateBadgeText));
        OnPropertyChanged(nameof(IsVolumeSliderEnabled));
        OnPropertyChanged(nameof(GpuUsageVisibility));
        OnPropertyChanged(nameof(DecoderChipVisibility));
        OnPropertyChanged(nameof(ResourceUsageVisibility));
        OnPropertyChanged(nameof(AutoPausedVisibility));
        OnPropertyChanged(nameof(HasActiveWallpaper));
        OnPropertyChanged(nameof(IsMonitorPickerEnabled));
        OnPropertyChanged(nameof(HasMultipleMonitors));
        OnPropertyChanged(nameof(SingleDisplayNoticeVisibility));
        OnPropertyChanged(nameof(MultiDisplayControlsVisibility));
        OnPropertyChanged(nameof(MediaSelectedVisibility));
        OnPropertyChanged(nameof(MediaPlaceholderVisibility));
    }

    public void CancelPendingRender()
    {
        var cts = _renderCts;
        _renderCts = null;
        if (cts != null)
        {
            try
            {
                cts.Cancel();
            }
            catch { }
            finally
            {
                cts.Dispose();
            }
        }
    }

    public async Task LoadSourceAsync(string pathOrUrl)
    {
        if (string.IsNullOrWhiteSpace(pathOrUrl))
        {
            return;
        }

        CancelPendingRender();

        pathOrUrl = WallpaperItem.NormalizePathOrUrl(pathOrUrl);

        if (!WallpaperItem.IsSupportedFormat(pathOrUrl))
        {
            ErrorMessage =
                "The selected file format is not supported. Please select an animated GIF, video (.mp4, .webm, .mkv, .avi, .mov), animated image (.webp), or web page (.html).";
            HasError = true;
            IsMediaLoaded = false;
            return;
        }

        var type = WallpaperItem.DetectType(pathOrUrl);
        if (type == WallpaperType.Application && !AllowAdvancedExecutables)
        {
            ErrorMessage =
                "Executable (.exe) wallpapers are disabled by default for system security. You can enable them under 'Advanced Options & Safeguards'.";
            HasError = true;
            IsMediaLoaded = false;
            return;
        }

        ErrorMessage = null;
        HasError = false;
        SourceInput = pathOrUrl;

        IsVideo = type == WallpaperType.Video;
        IsWeb = type == WallpaperType.Web;
        IsApplication = type == WallpaperType.Application;

        WallpaperTypeDescription = type switch
        {
            WallpaperType.Video => "Video / Animated Loop",
            WallpaperType.Web => "Web Page / WebGL / Interactive",
            WallpaperType.Image => "Static Image",
            WallpaperType.Application => "Executable Application (.exe)",
            _ => "Media",
        };

        WallpaperTitle = pathOrUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase) ? pathOrUrl : Path.GetFileName(pathOrUrl);
        MediaMetadataSummary = BuildMetadataSummary(pathOrUrl, type);
        UrlValidationMessage = null;

        IsMediaLoaded = true;
        ApplyWallpaperCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanApplyBoth));
        ApplyBothDesktopAndLockscreenCommand?.NotifyCanExecuteChanged();

        _ = RefreshPreviewThumbnailAsync(pathOrUrl);

        if (IsRunning)
        {
            await ApplyWallpaperAsync();
        }
    }

    private static string BuildMetadataSummary(string pathOrUrl, WallpaperType type)
    {
        if (
            pathOrUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || pathOrUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        )
        {
            return "Web URL";
        }

        try
        {
            var ext = Path.GetExtension(pathOrUrl).TrimStart('.').ToUpperInvariant();
            if (File.Exists(pathOrUrl))
            {
                var bytes = new FileInfo(pathOrUrl).Length;
                var size = bytes switch
                {
                    >= 1024 * 1024 => $"{bytes / (1024.0 * 1024.0):0.0} MB",
                    >= 1024 => $"{bytes / 1024.0:0} KB",
                    _ => $"{bytes} B",
                };
                return string.IsNullOrEmpty(ext) ? size : $"{ext} · {size}";
            }
            return ext;
        }
        catch
        {
            return type.ToString();
        }
    }

    private async Task RefreshPreviewThumbnailAsync(string pathOrUrl)
    {
        _previewThumbCts?.Cancel();
        _previewThumbCts?.Dispose();
        _previewThumbCts = new CancellationTokenSource();
        var ct = _previewThumbCts.Token;

        MediaPreviewThumbnail = null;
        if (
            pathOrUrl.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || pathOrUrl.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
        )
        {
            return;
        }

        var thumb = await Helpers.UiThumbnailCache.LoadThumbnailAsync(pathOrUrl, 640, ct);
        if (!ct.IsCancellationRequested && thumb != null)
        {
            _dispatcherQueue.TryEnqueue(() => MediaPreviewThumbnail = thumb);
        }
    }

    private async Task ClearSelectionAsync()
    {
        if (IsRunning)
        {
            await StopAsync();
        }

        _previewThumbCts?.Cancel();
        SourceInput = string.Empty;
        WallpaperTitle = "No wallpaper selected";
        WallpaperTypeDescription = "None";
        MediaMetadataSummary = string.Empty;
        MediaPreviewThumbnail = null;
        IsMediaLoaded = false;
        ErrorMessage = null;
        HasError = false;
        ApplyWallpaperCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(CanApplyBoth));
        ApplyBothDesktopAndLockscreenCommand?.NotifyCanExecuteChanged();
    }

    public void LoadSource(string pathOrUrl)
    {
        _ = LoadSourceAsync(pathOrUrl);
    }

    public async Task ApplyWallpaperAsync()
    {
        if (string.IsNullOrWhiteSpace(SourceInput))
        {
            return;
        }

        CancelPendingRender();
        var cts = new CancellationTokenSource();
        _renderCts = cts;
        var token = cts.Token;

        try
        {
            await _applyGate.WaitAsync(token);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        IsBusy = true;
        ErrorMessage = null;
        HasError = false;

        try
        {
            token.ThrowIfCancellationRequested();

            UpdateEngineLayoutMode();
            _engineService.SelectedMonitor = SelectedMonitor;

            var type = WallpaperItem.DetectType(SourceInput);
            if (!Services.Media.WallpaperInputValidator.ValidateMediaSource(SourceInput, type, out var validationError))
            {
                ErrorMessage = validationError;
                HasError = true;
                return;
            }
            var fitMode = FitModeIndex switch
            {
                1 => WallpaperFitMode.Fit,
                2 => WallpaperFitMode.Stretch,
                3 => WallpaperFitMode.Center,
                _ => WallpaperFitMode.Fill,
            };

            var speed = SpeedIndex switch
            {
                0 => 0.5,
                2 => 1.5,
                3 => 2.0,
                _ => 1.0,
            };

            var item = new WallpaperItem
            {
                SourcePathOrUrl = SourceInput,
                Title = WallpaperTitle,
                Type = type,
                FitMode = fitMode,
                Volume = Volume / 100.0,
                IsMuted = IsMuted,
                PlaybackSpeed = CurrentAppearance.Speed,
                Loop = Loop,
                ForwardInput = ForwardInput,
                IsAdvancedExecutable = type == WallpaperType.Application,
                Appearance = CurrentAppearance,
            };

            var success = await _engineService.ApplyWallpaperAsync(item, token);
            if (!success)
            {
                ErrorMessage = _engineService.CurrentErrorMessage ?? "Failed to apply wallpaper. Please try again.";
                HasError = true;
            }
            else
            {
                await _libraryService.SaveActiveWallpaperAsync(item, _engineService.LayoutMode);

                if (SelectedMonitor != null)
                {
                    var entry = _libraryService.Items.FirstOrDefault(x => x.SourcePathOrUrl == SourceInput);
                    if (entry != null)
                    {
                        await _libraryService.SetMonitorSelectionAsync(SelectedMonitor.DeviceName, entry.Id);
                    }
                }

                if (type == WallpaperType.Video && PreferMpvForVideos && !MpvWallpaperPlayer.IsAvailable())
                {
                    _ = EnsureMpvRuntimeInBackgroundAsync();
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by a newer file selection or cancellation
        }
        catch (IOException ex)
        {
            Logger.Error("Wallpaper file access error", ex);
            ErrorMessage =
                "Could not read or access the wallpaper file because it is in use by another program. Close any program using the file and click Retry.";
            HasError = true;
        }
        catch (Exception ex)
        {
            if (ex.Message.Contains("WebView2", StringComparison.OrdinalIgnoreCase))
            {
                ErrorMessage =
                    "Microsoft Edge WebView2 runtime is required to display this wallpaper. It is installed by default on Windows 11; if missing, please install the WebView2 Evergreen Runtime from Microsoft.";
            }
            else if (ex.Message.Contains("ffmpeg", StringComparison.OrdinalIgnoreCase))
            {
                ErrorMessage =
                    "FFmpeg is required to remux this media format. Please ensure FFmpeg is available or choose an MP4, WebM, or GIF file.";
            }
            else
            {
                ErrorMessage = "Could not apply wallpaper. Please check the file and click Retry.";
                Logger.Error("Unexpected error applying wallpaper", ex);
            }
            HasError = true;
        }
        finally
        {
            if (ReferenceEquals(_renderCts, cts))
            {
                _renderCts = null;
            }
            cts.Dispose();
            _applyGate.Release();
            IsBusy = false;
            RefreshFromEngine();
        }
    }

    public async Task ApplyBothDesktopAndLockscreenAsync()
    {
        if (string.IsNullOrWhiteSpace(SourceInput) || !File.Exists(SourceInput))
        {
            SyncNotice = "Setting lock screen requires a local video or GIF file.";
            HasSyncNotice = true;
            return;
        }

        try
        {
            IsBusy = true;
            SyncNotice = "Applying to Desktop Wallpaper...";
            HasSyncNotice = true;

            await ApplyWallpaperAsync();

            SyncNotice = "Desktop wallpaper active! Now setting lock screen...";
            var lockResult = await _lockscreenService.ApplyAsync(SourceInput, false);

            if (lockResult.Success)
            {
                SyncNotice = "Success: applied as both Desktop Wallpaper and Lock Screen!";
                HasSyncNotice = true;
            }
            else
            {
                SyncNotice = $"Desktop wallpaper active. Lock screen apply returned: {lockResult.Error ?? "Failed to set lock screen."}";
                HasSyncNotice = true;
            }
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to apply as both desktop and lock screen", ex);
            SyncNotice = $"Desktop wallpaper applied, but lock screen failed: {ex.Message}";
            HasSyncNotice = true;
        }
        finally
        {
            IsBusy = false;
        }
    }

    private async Task EnsureMpvRuntimeInBackgroundAsync()
    {
        if (IsMpvDownloading || MpvWallpaperPlayer.IsAvailable())
        {
            return;
        }

        IsMpvDownloading = true;
        MpvDownloadProgress = 0;
        var progress = new Progress<(double Percent, string Status)>(update =>
        {
            _dispatcherQueue.TryEnqueue(() =>
            {
                MpvDownloadProgress = update.Percent;
                SyncNotice = update.Status;
                HasSyncNotice = !string.IsNullOrWhiteSpace(update.Status);
            });
        });

        try
        {
            var ok = await MpvRuntimeDownloader.EnsureInstalledAsync(progress);
            _dispatcherQueue.TryEnqueue(() =>
            {
                if (ok)
                {
                    SyncNotice = "mpv runtime downloaded. It will be used on your next video wallpaper apply.";
                    HasSyncNotice = true;
                }
                else if (!string.IsNullOrWhiteSpace(MpvRuntimeDownloader.LastError))
                {
                    SyncNotice = MpvRuntimeDownloader.LastError;
                    HasSyncNotice = true;
                }
            });
        }
        finally
        {
            _dispatcherQueue.TryEnqueue(() => IsMpvDownloading = false);
        }
    }

    private async Task StartAsync()
    {
        if (IsBusy)
        {
            return;
        }

        if (IsMediaLoaded)
        {
            await ApplyWallpaperAsync();
            return;
        }

        if (_engineService.CurrentWallpaper != null)
        {
            if (
                !Services.Media.WallpaperInputValidator.ValidateMediaSource(
                    _engineService.CurrentWallpaper.SourcePathOrUrl,
                    _engineService.CurrentWallpaper.Type,
                    out var validationError
                )
            )
            {
                ErrorMessage = validationError;
                HasError = true;
                return;
            }

            IsBusy = true;
            try
            {
                UpdateEngineLayoutMode();
                _engineService.SelectedMonitor = SelectedMonitor;
                await _engineService.StartAsync();
            }
            catch (Exception ex)
            {
                Logger.Warn($"Wallpaper StartAsync failed: {ex.Message}");
                ErrorMessage = Services.Media.WallpaperInputValidator.MapRuntimeExceptionToFriendlyMessage(ex);
                HasError = true;
            }
            finally
            {
                IsBusy = false;
                RefreshFromEngine();
            }
            return;
        }

        var last = _libraryService.Items.LastOrDefault();
        if (last != null)
        {
            LoadSource(last.SourcePathOrUrl);
            await ApplyWallpaperAsync();
            return;
        }

        ErrorMessage = "Choose or drag a video, GIF, or web wallpaper first.";
        HasError = true;
    }

    private async Task StopAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            await _engineService.StopAsync();
        }
        catch (Exception ex)
        {
            Logger.Warn($"Wallpaper StopAsync failed: {ex.Message}");
            ErrorMessage = Services.Media.WallpaperInputValidator.MapRuntimeExceptionToFriendlyMessage(ex);
            HasError = true;
        }
        finally
        {
            IsBusy = false;
            RefreshFromEngine();
        }
    }

    private async Task TogglePauseAsync()
    {
        if (IsBusy)
        {
            return;
        }

        IsBusy = true;
        try
        {
            if (IsPaused)
            {
                await _engineService.ResumeAsync();
            }
            else
            {
                await _engineService.PauseAsync();
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Failed to toggle wallpaper pause state: {ex.Message}");
            ErrorMessage = "Could not pause or resume wallpaper playback.";
            HasError = true;
        }
        finally
        {
            IsBusy = false;
            RefreshFromEngine();
        }
    }

    private void RefreshMonitors()
    {
        _engineService.RefreshMonitors();
        RefreshFromEngine();
    }

    private void RunBackgroundTask(Func<Task> work, string context)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                await work().ConfigureAwait(false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                Logger.Warn($"{context} failed: {ex.Message}");
            }
        });
    }

    private void UpdateEngineLayoutMode()
    {
        _engineService.LayoutMode = LayoutModeIndex switch
        {
            1 => WallpaperLayoutMode.SingleMonitor,
            2 => WallpaperLayoutMode.Duplicate,
            _ => WallpaperLayoutMode.SpanAllMonitors,
        };
    }
}
