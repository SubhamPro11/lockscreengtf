using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LockscreenGif.Contracts.Services;
using LockscreenGif.Core.Features.CloudGallery;
using LockscreenGif.Features.CloudGallery.ViewModels;
using LockscreenGif.Features.DesktopWallpaper.Models;
using LockscreenGif.Features.DesktopWallpaper.Services;
using LockscreenGif.Features.DesktopWallpaper.ViewModels;
using LockscreenGif.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace LockscreenGif.ViewModels;

public sealed partial class HomeViewModel : ObservableObject
{
    private readonly ILockscreenService _lockscreenService;
    private readonly IWallpaperEngineService _wallpaperEngine;
    private readonly RecentFilesService _recentFilesService;
    private readonly INavigationService _navigationService;
    private readonly IPageService _pageService;
    private readonly CloudSettingsStore _cloudSettingsStore;
    private DispatcherQueue? _dispatcherQueue;
    private bool _subscribed;

    [ObservableProperty]
    private bool _isLoading = true;

    [ObservableProperty]
    private string _lockscreenName = "Not set";

    [ObservableProperty]
    private string _lockscreenSubtitle = "Choose a GIF or video to apply as your lockscreen.";

    [ObservableProperty]
    private ImageSource? _lockscreenThumbnail;

    [ObservableProperty]
    private string _wallpaperName = "Not set";

    [ObservableProperty]
    private string _wallpaperStateLabel = "Not set";

    [ObservableProperty]
    private string _wallpaperStateGlyph = "\uE7F8";

    [ObservableProperty]
    private bool _isWallpaperRunning;

    [ObservableProperty]
    private bool _isWallpaperPaused;

    [ObservableProperty]
    private bool _isCloudAvailable;

    [ObservableProperty]
    private string _whatsNewText = string.Empty;

    [ObservableProperty]
    private bool _showWhatsNew;

    public ObservableCollection<RecentFileEntry> RecentFiles { get; } = [];

    public Visibility LoadingVisibility => IsLoading ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ContentVisibility => IsLoading ? Visibility.Collapsed : Visibility.Visible;
    public Visibility LockscreenThumbnailVisibility => LockscreenThumbnail is not null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility LockscreenPlaceholderVisibility => LockscreenThumbnail is null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility WallpaperPauseVisibility => IsWallpaperRunning ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CloudActionVisibility => IsCloudAvailable ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RecentVisibility => RecentFiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility WhatsNewVisibility => ShowWhatsNew ? Visibility.Visible : Visibility.Collapsed;
    public string PauseResumeLabel => IsWallpaperPaused ? "Resume wallpaper" : "Pause wallpaper";
    public string PauseResumeGlyph => IsWallpaperPaused ? "\uE768" : "\uE769";

    public HomeViewModel(
        ILockscreenService lockscreenService,
        IWallpaperEngineService wallpaperEngine,
        RecentFilesService recentFilesService,
        INavigationService navigationService,
        IPageService pageService,
        CloudSettingsStore cloudSettingsStore
    )
    {
        _lockscreenService = lockscreenService;
        _wallpaperEngine = wallpaperEngine;
        _recentFilesService = recentFilesService;
        _navigationService = navigationService;
        _pageService = pageService;
        _cloudSettingsStore = cloudSettingsStore;
    }

    public async Task OnLoadedAsync(DispatcherQueue dispatcherQueue)
    {
        _dispatcherQueue = dispatcherQueue;
        if (!_subscribed)
        {
            _wallpaperEngine.StatusChanged += WallpaperEngine_StatusChanged;
            _subscribed = true;
        }

        IsLoading = true;
        NotifyDerivedVisibility();

        IReadOnlyList<RecentFileEntry> recent = [];
        var cloudAvailable = false;
        await Task.Run(() =>
        {
            recent = _recentFilesService.GetRecentFiles().Take(6).ToList();
            cloudAvailable =
                _pageService.ContainsKey(typeof(CloudGalleryViewModel).FullName!) && _cloudSettingsStore.Load().ShowCloudSection;
        });

        RecentFiles.Clear();
        foreach (var item in recent)
        {
            RecentFiles.Add(item);
        }

        IsCloudAvailable = cloudAvailable;
        LoadWhatsNewIfUpdated();
        RefreshNowActive();

        IsLoading = false;
        NotifyDerivedVisibility();
    }

    public void OnUnloaded()
    {
        if (_subscribed)
        {
            _wallpaperEngine.StatusChanged -= WallpaperEngine_StatusChanged;
            _subscribed = false;
        }
    }

    private void WallpaperEngine_StatusChanged(object? sender, WallpaperEngineStatus status)
    {
        _dispatcherQueue?.TryEnqueue(() =>
        {
            RefreshNowActive();
            NotifyDerivedVisibility();
        });
    }

    private void RefreshNowActive()
    {
        var lockName =
            _lockscreenService.CurrentImage?.Name
            ?? (
                !string.IsNullOrWhiteSpace(_lockscreenService.CurrentSource?.Path)
                    ? Path.GetFileName(_lockscreenService.CurrentSource.Path)
                    : null
            );
        if (!string.IsNullOrWhiteSpace(lockName))
        {
            LockscreenName = lockName;
            LockscreenSubtitle = _lockscreenService.IsApplying ? "Applying to lock screen…" : "Ready in Lockscreen editor";
        }
        else
        {
            LockscreenName = "Not set";
            LockscreenSubtitle = "Choose a GIF or video to apply as your lockscreen.";
        }
        LockscreenThumbnail = _lockscreenService.CurrentImageBitmap;

        var wpName =
            _wallpaperEngine.CurrentWallpaper?.Title
            ?? (
                !string.IsNullOrWhiteSpace(_wallpaperEngine.OriginalWallpaperPath)
                    ? Path.GetFileName(_wallpaperEngine.OriginalWallpaperPath)
                    : null
            );

        var status = _wallpaperEngine.Status;
        IsWallpaperRunning = _wallpaperEngine.IsRunning || status is WallpaperEngineStatus.Running or WallpaperEngineStatus.Paused;
        IsWallpaperPaused = status == WallpaperEngineStatus.Paused;
        WallpaperName = !string.IsNullOrWhiteSpace(wpName) ? wpName : "Not set";

        WallpaperStateLabel = status switch
        {
            WallpaperEngineStatus.Running => "Playing",
            WallpaperEngineStatus.Paused => string.IsNullOrWhiteSpace(_wallpaperEngine.PerformanceMonitor?.CurrentAutoPauseReason)
                ? "Paused"
                : $"Paused: {_wallpaperEngine.PerformanceMonitor.CurrentAutoPauseReason}",
            WallpaperEngineStatus.Starting => "Starting",
            WallpaperEngineStatus.Error => "Error",
            _ => "Not set",
        };

        WallpaperStateGlyph = status switch
        {
            WallpaperEngineStatus.Running => "\uE768",
            WallpaperEngineStatus.Paused => "\uE769",
            WallpaperEngineStatus.Error => "\uE7BA",
            _ => "\uE7F8",
        };
    }

    private void NotifyDerivedVisibility()
    {
        OnPropertyChanged(nameof(LoadingVisibility));
        OnPropertyChanged(nameof(ContentVisibility));
        OnPropertyChanged(nameof(LockscreenThumbnailVisibility));
        OnPropertyChanged(nameof(LockscreenPlaceholderVisibility));
        OnPropertyChanged(nameof(WallpaperPauseVisibility));
        OnPropertyChanged(nameof(CloudActionVisibility));
        OnPropertyChanged(nameof(RecentVisibility));
        OnPropertyChanged(nameof(WhatsNewVisibility));
        OnPropertyChanged(nameof(PauseResumeLabel));
        OnPropertyChanged(nameof(PauseResumeGlyph));
    }

    [RelayCommand]
    private void ChooseFile()
    {
        _navigationService.NavigateTo(typeof(MainViewModel).FullName!, "Choose");
    }

    [RelayCommand]
    private void OpenLockscreen()
    {
        _navigationService.NavigateTo(typeof(MainViewModel).FullName!);
    }

    [RelayCommand]
    private void OpenWallpaper()
    {
        if (_pageService.ContainsKey(typeof(DesktopWallpaperViewModel).FullName!))
        {
            _navigationService.NavigateTo(typeof(DesktopWallpaperViewModel).FullName!);
        }
    }

    [RelayCommand]
    private void BrowseCloud()
    {
        if (_pageService.ContainsKey(typeof(CloudGalleryViewModel).FullName!))
        {
            _navigationService.NavigateTo(typeof(CloudGalleryViewModel).FullName!);
        }
    }

    [RelayCommand]
    private async Task ToggleWallpaperPauseAsync()
    {
        if (!IsWallpaperRunning)
        {
            return;
        }

        if (IsWallpaperPaused)
        {
            await _wallpaperEngine.ResumeAsync();
        }
        else
        {
            await _wallpaperEngine.PauseAsync();
        }
    }

    [RelayCommand]
    private void DismissWhatsNew()
    {
        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LockscreenGif");
        new Core.Features.Theme.WindowStateStore(appData).MarkVersionSeen(Helpers.BuildInfo.ShortVersion);
        ShowWhatsNew = false;
        OnPropertyChanged(nameof(WhatsNewVisibility));
    }

    private void LoadWhatsNewIfUpdated()
    {
        try
        {
            var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LockscreenGif");
            var store = new Core.Features.Theme.WindowStateStore(appData);
            var snap = store.Load();
            if (string.Equals(snap.LastSeenVersion, Helpers.BuildInfo.ShortVersion, StringComparison.Ordinal))
            {
                ShowWhatsNew = false;
                return;
            }

            using var stream = typeof(HomeViewModel).Assembly.GetManifestResourceStream("LockscreenGif.whatsnew.md");
            if (stream is null)
            {
                ShowWhatsNew = false;
                return;
            }

            using var reader = new StreamReader(stream);
            WhatsNewText = reader.ReadToEnd().Trim();
            ShowWhatsNew = !string.IsNullOrWhiteSpace(WhatsNewText);
        }
        catch
        {
            ShowWhatsNew = false;
        }
    }

    public void OpenRecentFile(RecentFileEntry entry)
    {
        if (!string.IsNullOrWhiteSpace(entry.Path))
        {
            _navigationService.NavigateTo(typeof(MainViewModel).FullName!, entry.Path);
        }
    }
}
