using System.Collections.ObjectModel;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LockscreenGif.Contracts.Services;
using LockscreenGif.Core.Features.CloudGallery;
using LockscreenGif.Core.Features.Theme;
using LockscreenGif.Features.CloudGallery.ViewModels;
using LockscreenGif.Features.DesktopWallpaper.Models;
using LockscreenGif.Features.DesktopWallpaper.Services;
using LockscreenGif.Features.DesktopWallpaper.ViewModels;
using LockscreenGif.Helpers;
using LockscreenGif.Services;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;

namespace LockscreenGif.ViewModels;

public sealed partial class RecentHomeItem : ObservableObject
{
    public RecentHomeItem(RecentFileEntry entry)
    {
        Entry = entry;
        DisplayTitle = DisplayNameFormatter.FormatTitle(entry.FileName);
        if (string.IsNullOrWhiteSpace(DisplayTitle))
        {
            DisplayTitle = entry.FileName;
        }

        OriginalFileName = entry.FileName;
        MediaTypeLabel = entry.IsVideo ? "Video" : "GIF";
        RelativeDate = FormatRelativeDate(entry.LastUsed);
        Subtitle = $"{MediaTypeLabel} · {RelativeDate}";
    }

    public RecentFileEntry Entry { get; }
    public string DisplayTitle { get; }
    public string OriginalFileName { get; }
    public string MediaTypeLabel { get; }
    public string RelativeDate { get; }
    public string Subtitle { get; }

    [ObservableProperty]
    private ImageSource? _thumbnail;

    public Visibility ThumbnailVisibility => Thumbnail is not null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PlaceholderVisibility => Thumbnail is null ? Visibility.Visible : Visibility.Collapsed;

    partial void OnThumbnailChanged(ImageSource? value)
    {
        OnPropertyChanged(nameof(ThumbnailVisibility));
        OnPropertyChanged(nameof(PlaceholderVisibility));
    }

    private static string FormatRelativeDate(DateTimeOffset lastUsed)
    {
        var elapsed = DateTimeOffset.UtcNow - lastUsed;
        if (elapsed.TotalHours < 24 && lastUsed.LocalDateTime.Date == DateTime.Now.Date)
        {
            return "Today";
        }
        if (elapsed.TotalHours < 48 && lastUsed.LocalDateTime.Date == DateTime.Now.Date.AddDays(-1))
        {
            return "Yesterday";
        }
        var days = Math.Max(1, (int)Math.Floor(elapsed.TotalDays));
        return days < 30 ? $"{days}d ago" : lastUsed.LocalDateTime.ToString("MMM d");
    }
}

public sealed partial class HomeViewModel : ObservableObject
{
    private readonly ILockscreenService _lockscreenService;
    private readonly IWallpaperEngineService _wallpaperEngine;
    private readonly RecentFilesService _recentFilesService;
    private readonly INavigationService _navigationService;
    private readonly IPageService _pageService;
    private readonly CloudSettingsStore _cloudSettingsStore;
    private DispatcherQueue? _dispatcherQueue;
    private CancellationTokenSource? _loadCts;
    private bool _subscribed;

    [ObservableProperty]
    private bool _isLoading = true;

    [ObservableProperty]
    private string _lockscreenName = "Not set";

    [ObservableProperty]
    private string _lockscreenOriginalName = string.Empty;

    [ObservableProperty]
    private string _lockscreenSubtitle = "Choose a GIF or video to apply as your lock screen.";

    [ObservableProperty]
    private bool _isLockscreenSet;

    [ObservableProperty]
    private ImageSource? _lockscreenThumbnail;

    [ObservableProperty]
    private string _wallpaperName = "Not set";

    [ObservableProperty]
    private string _wallpaperOriginalName = string.Empty;

    [ObservableProperty]
    private string _wallpaperStateLabel = "Not set";

    [ObservableProperty]
    private string _wallpaperStateGlyph = "\uE7F8";

    [ObservableProperty]
    private ImageSource? _wallpaperThumbnail;

    [ObservableProperty]
    private bool _isWallpaperRunning;

    [ObservableProperty]
    private bool _isWallpaperPaused;

    [ObservableProperty]
    private bool _isCloudAvailable;

    [ObservableProperty]
    private string _whatsNewTitle = "What's new";

    [ObservableProperty]
    private bool _showWhatsNew;

    public ObservableCollection<RecentHomeItem> RecentFiles { get; } = [];
    public ObservableCollection<WhatsNewItem> WhatsNewPreviewItems { get; } = [];
    public IReadOnlyList<WhatsNewItem> AllWhatsNewItems { get; private set; } = [];

    public Visibility LoadingVisibility => IsLoading ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ContentVisibility => IsLoading ? Visibility.Collapsed : Visibility.Visible;
    public Visibility LockscreenThumbnailVisibility => LockscreenThumbnail is not null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility LockscreenPlaceholderVisibility => LockscreenThumbnail is null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility WallpaperThumbnailVisibility => WallpaperThumbnail is not null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility WallpaperPlaceholderVisibility => WallpaperThumbnail is null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility WallpaperPauseVisibility => IsWallpaperRunning ? Visibility.Visible : Visibility.Collapsed;
    public Visibility CloudActionVisibility => IsCloudAvailable ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RecentVisibility => RecentFiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility RecentEmptyVisibility => RecentFiles.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility WhatsNewVisibility => ShowWhatsNew ? Visibility.Visible : Visibility.Collapsed;

    public string LockscreenActionLabel => IsLockscreenSet ? "Change" : "Set lockscreen";
    public string LockscreenActionAutomationName => IsLockscreenSet ? "Change lockscreen" : "Set lockscreen";
    public string WallpaperActionLabel => IsWallpaperRunning ? "Manage" : "Set wallpaper";
    public string WallpaperActionAutomationName => IsWallpaperRunning ? "Manage desktop wallpaper" : "Set desktop wallpaper";
    public string PauseResumeLabel => IsWallpaperPaused ? "Resume" : "Pause";
    public string PauseResumeAutomationName => IsWallpaperPaused ? "Resume desktop wallpaper" : "Pause desktop wallpaper";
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
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        if (!_subscribed)
        {
            _wallpaperEngine.StatusChanged += WallpaperEngine_StatusChanged;
            _subscribed = true;
        }

        IsLoading = true;
        NotifyDerivedVisibility();

        IReadOnlyList<RecentFileEntry> recent = [];
        var cloudAvailable = false;
        await Task.Run(
            () =>
            {
                recent = _recentFilesService.GetRecentFiles().Take(6).ToList();
                cloudAvailable =
                    _pageService.ContainsKey(typeof(CloudGalleryViewModel).FullName!) && _cloudSettingsStore.Load().ShowCloudSection;
            },
            ct
        );

        if (ct.IsCancellationRequested)
        {
            return;
        }

        RecentFiles.Clear();
        foreach (var item in recent)
        {
            RecentFiles.Add(new RecentHomeItem(item));
        }

        IsCloudAvailable = cloudAvailable;
        LoadWhatsNewIfUpdated();
        var (lockPath, wpPath) = RefreshNowActive();

        IsLoading = false;
        NotifyDerivedVisibility();

        // Lazy off-UI-thread thumbnail loading (never blocks navigation)
        _ = LoadThumbnailsAsync(lockPath, wpPath, ct);
    }

    public void OnUnloaded()
    {
        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = null;

        if (_subscribed)
        {
            _wallpaperEngine.StatusChanged -= WallpaperEngine_StatusChanged;
            _subscribed = false;
        }

        LockscreenThumbnail = null;
        WallpaperThumbnail = null;
        foreach (var item in RecentFiles)
        {
            item.Thumbnail = null;
        }
    }

    private async Task LoadThumbnailsAsync(string? lockPath, string? wpPath, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(lockPath) && LockscreenThumbnail is null)
        {
            var thumb = await UiThumbnailCache.LoadThumbnailAsync(lockPath, 320, ct);
            if (!ct.IsCancellationRequested && thumb is not null)
            {
                LockscreenThumbnail = thumb;
                OnPropertyChanged(nameof(LockscreenThumbnailVisibility));
                OnPropertyChanged(nameof(LockscreenPlaceholderVisibility));
            }
        }

        if (!string.IsNullOrWhiteSpace(wpPath))
        {
            var thumb = await UiThumbnailCache.LoadThumbnailAsync(wpPath, 320, ct);
            if (!ct.IsCancellationRequested && thumb is not null)
            {
                WallpaperThumbnail = thumb;
                OnPropertyChanged(nameof(WallpaperThumbnailVisibility));
                OnPropertyChanged(nameof(WallpaperPlaceholderVisibility));
            }
        }

        foreach (var item in RecentFiles.ToList())
        {
            if (ct.IsCancellationRequested)
            {
                break;
            }

            item.Thumbnail = await UiThumbnailCache.LoadThumbnailAsync(item.Entry.Path, 192, ct);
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

    private (string? LockscreenPath, string? WallpaperPath) RefreshNowActive()
    {
        var lockPath = _lockscreenService.CurrentImage?.Path ?? _lockscreenService.CurrentSource?.Path;
        var rawLockName =
            _lockscreenService.CurrentImage?.Name ?? (!string.IsNullOrWhiteSpace(lockPath) ? Path.GetFileName(lockPath) : null);

        IsLockscreenSet = !string.IsNullOrWhiteSpace(rawLockName);
        if (IsLockscreenSet)
        {
            LockscreenOriginalName = rawLockName!;
            var formatted = DisplayNameFormatter.FormatTitle(rawLockName);
            LockscreenName = string.IsNullOrWhiteSpace(formatted) ? rawLockName! : formatted;
            LockscreenSubtitle = _lockscreenService.IsApplying ? "Applying to lock screen…" : "Ready in Lockscreen editor";
        }
        else
        {
            LockscreenOriginalName = "No lockscreen file selected";
            LockscreenName = "Not set";
            LockscreenSubtitle = "Choose a GIF or video to apply as your lock screen.";
        }
        LockscreenThumbnail = _lockscreenService.CurrentImageBitmap;

        var wpThumbOrSource = _wallpaperEngine.CurrentWallpaper?.ThumbnailPath ?? _wallpaperEngine.OriginalWallpaperPath;
        var rawWpName =
            _wallpaperEngine.CurrentWallpaper?.Title
            ?? (
                !string.IsNullOrWhiteSpace(_wallpaperEngine.OriginalWallpaperPath)
                    ? Path.GetFileName(_wallpaperEngine.OriginalWallpaperPath)
                    : null
            );

        var status = _wallpaperEngine.Status;
        IsWallpaperRunning = _wallpaperEngine.IsRunning || status is WallpaperEngineStatus.Running or WallpaperEngineStatus.Paused;
        IsWallpaperPaused = status == WallpaperEngineStatus.Paused;

        if (!string.IsNullOrWhiteSpace(rawWpName))
        {
            WallpaperOriginalName = rawWpName;
            var formattedWp = DisplayNameFormatter.FormatTitle(rawWpName);
            WallpaperName = string.IsNullOrWhiteSpace(formattedWp) ? rawWpName : formattedWp;
        }
        else
        {
            WallpaperOriginalName = "No desktop wallpaper running";
            WallpaperName = "Not set";
        }

        WallpaperStateLabel =
            status == WallpaperEngineStatus.Stopped
                ? "Not set"
                : LockscreenGif.Features.DesktopWallpaper.Services.Performance.WallpaperRuntimePolicy.FormatStatusLabel(
                    status,
                    _wallpaperEngine.PerformanceMonitor?.IsAutoPaused ?? false,
                    _wallpaperEngine.PerformanceMonitor?.CurrentAutoPauseReason
                );

        WallpaperStateGlyph = status switch
        {
            WallpaperEngineStatus.Running => "\uE768",
            WallpaperEngineStatus.Paused => "\uE769",
            WallpaperEngineStatus.Error => "\uE7BA",
            _ => "\uE7F8",
        };

        return (lockPath, wpThumbOrSource);
    }

    private void NotifyDerivedVisibility()
    {
        OnPropertyChanged(nameof(LoadingVisibility));
        OnPropertyChanged(nameof(ContentVisibility));
        OnPropertyChanged(nameof(LockscreenThumbnailVisibility));
        OnPropertyChanged(nameof(LockscreenPlaceholderVisibility));
        OnPropertyChanged(nameof(WallpaperThumbnailVisibility));
        OnPropertyChanged(nameof(WallpaperPlaceholderVisibility));
        OnPropertyChanged(nameof(WallpaperPauseVisibility));
        OnPropertyChanged(nameof(CloudActionVisibility));
        OnPropertyChanged(nameof(RecentVisibility));
        OnPropertyChanged(nameof(RecentEmptyVisibility));
        OnPropertyChanged(nameof(WhatsNewVisibility));
        OnPropertyChanged(nameof(LockscreenActionLabel));
        OnPropertyChanged(nameof(LockscreenActionAutomationName));
        OnPropertyChanged(nameof(WallpaperActionLabel));
        OnPropertyChanged(nameof(WallpaperActionAutomationName));
        OnPropertyChanged(nameof(PauseResumeLabel));
        OnPropertyChanged(nameof(PauseResumeAutomationName));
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
        new WindowStateStore(appData).MarkVersionSeen(BuildInfo.ShortVersion);
        ShowWhatsNew = false;
        OnPropertyChanged(nameof(WhatsNewVisibility));
    }

    private void LoadWhatsNewIfUpdated()
    {
        try
        {
            var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LockscreenGif");
            var snap = new WindowStateStore(appData).Load();
            if (string.Equals(snap.LastSeenVersion, BuildInfo.ShortVersion, StringComparison.Ordinal))
            {
                ShowWhatsNew = false;
                return;
            }

            using var stream = typeof(HomeViewModel).Assembly.GetManifestResourceStream("LockscreenGif.whatsnew.json");
            if (stream is null)
            {
                ShowWhatsNew = false;
                return;
            }

            using var reader = new StreamReader(stream);
            var release = WhatsNewCatalog.Parse(reader.ReadToEnd());
            if (release is null || release.Items.Count == 0)
            {
                ShowWhatsNew = false;
                return;
            }

            WhatsNewTitle = $"What's new in {release.Version}";
            AllWhatsNewItems = release.Items;
            WhatsNewPreviewItems.Clear();
            foreach (var item in release.Items.Take(3))
            {
                WhatsNewPreviewItems.Add(item);
            }
            ShowWhatsNew = WhatsNewPreviewItems.Count > 0;
        }
        catch
        {
            ShowWhatsNew = false;
        }
    }

    public void OpenRecentFile(RecentHomeItem item)
    {
        if (!string.IsNullOrWhiteSpace(item.Entry.Path))
        {
            _navigationService.NavigateTo(typeof(MainViewModel).FullName!, item.Entry.Path);
        }
    }

    public void OpenFileInLockscreen(string filePath)
    {
        if (!string.IsNullOrWhiteSpace(filePath))
        {
            _navigationService.NavigateTo(typeof(MainViewModel).FullName!, filePath);
        }
    }

    public async Task SetAsWallpaperAsync(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return;
        }

        var title = DisplayNameFormatter.FormatTitle(filePath);
        if (string.IsNullOrWhiteSpace(title))
        {
            title = Path.GetFileNameWithoutExtension(filePath);
        }

        var item = new WallpaperItem
        {
            Title = title,
            SourcePathOrUrl = WallpaperItem.NormalizePathOrUrl(filePath),
            Type = WallpaperType.Video,
        };
        await _wallpaperEngine.ApplyWallpaperAsync(item);
    }

    public void ShowInFolder(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return;
        }

        try
        {
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo
                {
                    FileName = "explorer.exe",
                    Arguments = $"/select,\"{filePath}\"",
                    UseShellExecute = true,
                }
            );
        }
        catch { }
    }

    public void RemoveRecentItem(RecentHomeItem item)
    {
        if (RecentFiles.Remove(item))
        {
            OnPropertyChanged(nameof(RecentVisibility));
            OnPropertyChanged(nameof(RecentEmptyVisibility));
        }
    }
}
