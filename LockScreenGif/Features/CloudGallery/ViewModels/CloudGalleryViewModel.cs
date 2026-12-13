using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using CommunityToolkit.Mvvm.ComponentModel;
using LockscreenGif.Contracts.Services;
using LockscreenGif.Core.Features.CloudGallery;
using LockscreenGif.Helpers;
using LockscreenGif.ViewModels;
using Microsoft.UI.Xaml.Media.Imaging;

namespace LockscreenGif.Features.CloudGallery.ViewModels;

public sealed partial class CloudGalleryCardViewModel : ObservableObject
{
    public CloudCatalogItem Item { get; }

    public string Id => Item.Id;
    public string Title => string.IsNullOrWhiteSpace(Item.Title) ? Item.Id : Item.Title;
    public string Author => string.IsNullOrWhiteSpace(Item.Author) ? "Unknown author" : Item.Author;
    public string License => string.IsNullOrWhiteSpace(Item.License) ? "Unspecified" : Item.License;
    public string? LicenseUrl => Item.LicenseUrl;
    public string? SourceUrl => Item.SourceUrl;
    public string? ReportUrl { get; }
    public string Category => string.IsNullOrWhiteSpace(Item.Category) ? "General" : Item.Category;
    public string DurationText => Item.DurationSeconds > 0 ? $"{Item.DurationSeconds:0.#}s" : "Loop";
    public string FpsText => Item.Fps > 0 ? $"{Item.Fps:0.#} fps" : string.Empty;
    public string Aspect => Item.Aspect;
    public DateTimeOffset Added => Item.Added;
    public string AddedText => Item.Added == default ? string.Empty : Item.Added.ToLocalTime().ToString("yyyy-MM-dd");
    public IReadOnlyList<CloudVariant> Variants => Item.Variants;

    private CloudVariant _selectedVariant;
    public CloudVariant SelectedVariant
    {
        get => _selectedVariant;
        set
        {
            if (SetProperty(ref _selectedVariant, value))
            {
                OnPropertyChanged(nameof(SelectedVariantSummary));
            }
        }
    }

    private BitmapImage? _thumbnailImage;
    public BitmapImage? ThumbnailImage
    {
        get => _thumbnailImage;
        set => SetProperty(ref _thumbnailImage, value);
    }

    private bool _isThumbnailLoaded;
    public bool IsThumbnailLoaded
    {
        get => _isThumbnailLoaded;
        set => SetProperty(ref _isThumbnailLoaded, value);
    }

    private bool _isDownloaded;
    public bool IsDownloaded
    {
        get => _isDownloaded;
        set
        {
            if (SetProperty(ref _isDownloaded, value))
            {
                OnPropertyChanged(nameof(IsNotDownloaded));
            }
        }
    }

    public bool IsNotDownloaded => !IsDownloaded;

    private string? _downloadedPath;
    public string? DownloadedPath
    {
        get => _downloadedPath;
        set => SetProperty(ref _downloadedPath, value);
    }

    private bool _isDownloading;
    public bool IsDownloading
    {
        get => _isDownloading;
        set => SetProperty(ref _isDownloading, value);
    }

    private double _downloadProgress;
    public double DownloadProgress
    {
        get => _downloadProgress;
        set
        {
            if (SetProperty(ref _downloadProgress, value))
            {
                OnPropertyChanged(nameof(DownloadProgressText));
            }
        }
    }

    private string? _errorMessage;
    public string? ErrorMessage
    {
        get => _errorMessage;
        set => SetProperty(ref _errorMessage, value);
    }

    public string SelectedVariantSummary =>
        SelectedVariant == null
            ? string.Empty
            : $"{SelectedVariant.Label} · {SelectedVariant.Format.ToUpperInvariant()} · {FormatBytes(SelectedVariant.SizeBytes)}";

    public string DownloadProgressText => $"Downloading… {(int)Math.Clamp(DownloadProgress * 100, 0, 100)}%";

    public CloudGalleryCardViewModel(CloudCatalogItem item, string? manifestReportUrl, ICloudCatalogSource catalogSource)
    {
        Item = item;
        _selectedVariant = item.Variants.FirstOrDefault() ?? new CloudVariant();
        ReportUrl = !string.IsNullOrWhiteSpace(item.ReportUrl)
            ? item.ReportUrl
            : (!string.IsNullOrWhiteSpace(manifestReportUrl) ? manifestReportUrl : BuildDefaultReportMailto(item));
        RefreshDownloadState(catalogSource);
    }

    public void RefreshDownloadState(ICloudCatalogSource catalogSource)
    {
        if (SelectedVariant == null || string.IsNullOrWhiteSpace(SelectedVariant.Sha256))
        {
            DownloadedPath = null;
            IsDownloaded = false;
            return;
        }

        var path = catalogSource.GetCachedDownloadPath(Item, SelectedVariant);
        DownloadedPath = path;
        IsDownloaded = !string.IsNullOrEmpty(path) && File.Exists(path);
    }

    private static string BuildDefaultReportMailto(CloudCatalogItem item)
    {
        var subject = Uri.EscapeDataString($"Cloud Gallery Report: {item.Id}");
        var body = Uri.EscapeDataString($"Item ID: {item.Id}\nTitle: {item.Title}\nReason: ");
        return $"mailto:crygenesis11@gmail.com?subject={subject}&body={body}";
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes < 1024)
        {
            return $"{bytes} B";
        }
        if (bytes < 1024 * 1024)
        {
            return $"{bytes / 1024.0:0.#} KB";
        }
        return $"{bytes / (1024.0 * 1024.0):0.#} MB";
    }
}

public sealed partial class CloudGalleryViewModel : ObservableObject
{
    private readonly ICloudCatalogSource _catalogSource;
    private readonly INavigationService _navigationService;
    private readonly List<CloudGalleryCardViewModel> _allCards = [];
    private readonly Dictionary<string, CancellationTokenSource> _activeDownloads = new(StringComparer.Ordinal);
    private CancellationTokenSource? _loadCts;
    private bool _hasLoadedOnce;

    public ObservableCollection<CloudGalleryCardViewModel> FilteredItems { get; } = [];
    public ObservableCollection<string> Categories { get; } = ["All"];

    private bool _isLoading;
    public bool IsLoading
    {
        get => _isLoading;
        set
        {
            if (SetProperty(ref _isLoading, value))
            {
                RaiseLayoutStates();
            }
        }
    }

    private bool _isOffline;
    public bool IsOffline
    {
        get => _isOffline;
        set
        {
            if (SetProperty(ref _isOffline, value))
            {
                RaiseLayoutStates();
            }
        }
    }

    private bool _isError;
    public bool IsError
    {
        get => _isError;
        set
        {
            if (SetProperty(ref _isError, value))
            {
                RaiseLayoutStates();
            }
        }
    }

    private bool _isUpdateRequired;
    public bool IsUpdateRequired
    {
        get => _isUpdateRequired;
        set
        {
            if (SetProperty(ref _isUpdateRequired, value))
            {
                RaiseLayoutStates();
            }
        }
    }

    private bool _isKillSwitchActive;
    public bool IsKillSwitchActive
    {
        get => _isKillSwitchActive;
        set
        {
            if (SetProperty(ref _isKillSwitchActive, value))
            {
                RaiseLayoutStates();
            }
        }
    }

    private string _statusTitle = string.Empty;
    public string StatusTitle
    {
        get => _statusTitle;
        set => SetProperty(ref _statusTitle, value);
    }

    private string _statusMessage = string.Empty;
    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    private string _lastUpdatedText = string.Empty;
    public string LastUpdatedText
    {
        get => _lastUpdatedText;
        set => SetProperty(ref _lastUpdatedText, value);
    }

    private string _searchQuery = string.Empty;
    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value))
            {
                ApplyFilters();
            }
        }
    }

    private string _selectedCategory = "All";
    public string SelectedCategory
    {
        get => _selectedCategory;
        set
        {
            if (SetProperty(ref _selectedCategory, value))
            {
                ApplyFilters();
            }
        }
    }

    private int _sortIndex;
    public int SortIndex
    {
        get => _sortIndex;
        set
        {
            if (SetProperty(ref _sortIndex, value))
            {
                ApplyFilters();
            }
        }
    }

    public bool HasBanner => IsOffline || IsError || IsUpdateRequired || IsKillSwitchActive;
    public bool ShowEmptyState => !IsLoading && !IsError && !IsUpdateRequired && !IsKillSwitchActive && FilteredItems.Count == 0;
    public bool ShowGrid => !IsLoading && !IsUpdateRequired && !IsKillSwitchActive && FilteredItems.Count > 0;

    public CloudGalleryViewModel(ICloudCatalogSource catalogSource, INavigationService navigationService)
    {
        _catalogSource = catalogSource;
        _navigationService = navigationService;
    }

    private void RaiseLayoutStates()
    {
        OnPropertyChanged(nameof(HasBanner));
        OnPropertyChanged(nameof(ShowEmptyState));
        OnPropertyChanged(nameof(ShowGrid));
    }

    public async Task EnsureLoadedAsync(bool forceRefresh = false)
    {
        if (_hasLoadedOnce && !forceRefresh && _allCards.Count > 0)
        {
            foreach (var card in _allCards)
            {
                card.RefreshDownloadState(_catalogSource);
            }
            return;
        }

        _loadCts?.Cancel();
        _loadCts?.Dispose();
        _loadCts = new CancellationTokenSource();
        var ct = _loadCts.Token;

        IsLoading = true;
        IsError = false;
        IsOffline = false;
        IsUpdateRequired = false;
        IsKillSwitchActive = false;
        StatusTitle = string.Empty;
        StatusMessage = string.Empty;

        try
        {
            var result = await _catalogSource.GetCatalogAsync(forceRefresh, ct);
            if (ct.IsCancellationRequested)
            {
                return;
            }

            _hasLoadedOnce = true;
            LastUpdatedText = result.LastUpdatedUtc.HasValue ? $"Last updated {result.LastUpdatedUtc.Value.ToLocalTime():g}" : string.Empty;

            switch (result.Status)
            {
                case CloudCatalogLoadStatus.UpdateRequired:
                    _allCards.Clear();
                    IsUpdateRequired = true;
                    StatusTitle = "App update required";
                    StatusMessage = result.Message ?? "Update the app to see new content.";
                    ApplyFilters();
                    break;

                case CloudCatalogLoadStatus.DisabledByKillSwitch:
                    _allCards.Clear();
                    IsKillSwitchActive = true;
                    StatusTitle = "Cloud gallery unavailable";
                    StatusMessage = result.Message ?? "Cloud gallery is temporarily unavailable.";
                    ApplyFilters();
                    break;

                case CloudCatalogLoadStatus.Error:
                    _allCards.Clear();
                    IsError = true;
                    StatusTitle = "Could not load catalog";
                    StatusMessage = result.Message ?? "Check your internet connection and try again.";
                    ApplyFilters();
                    break;

                case CloudCatalogLoadStatus.OfflineCached:
                case CloudCatalogLoadStatus.Success:
                    if (result.Status == CloudCatalogLoadStatus.OfflineCached)
                    {
                        IsOffline = true;
                        StatusTitle = "Offline mode";
                        StatusMessage = string.IsNullOrEmpty(LastUpdatedText)
                            ? "Showing cached catalog."
                            : $"Showing cached catalog ({LastUpdatedText}).";
                    }

                    RebuildCards(result.Manifest);
                    break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Warn($"Cloud catalog load error: {ex.Message}");
            IsError = true;
            StatusTitle = "Could not load catalog";
            StatusMessage = "An unexpected error occurred while loading the cloud gallery.";
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void RebuildCards(CloudCatalogManifest? manifest)
    {
        _allCards.Clear();
        Categories.Clear();
        Categories.Add("All");

        if (manifest == null)
        {
            ApplyFilters();
            return;
        }

        var distinctCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in manifest.Items)
        {
            var card = new CloudGalleryCardViewModel(item, manifest.ReportUrl, _catalogSource);
            _allCards.Add(card);
            if (!string.IsNullOrWhiteSpace(card.Category))
            {
                distinctCategories.Add(card.Category);
            }
        }

        foreach (var category in distinctCategories.OrderBy(c => c, StringComparer.OrdinalIgnoreCase))
        {
            Categories.Add(category);
        }

        if (!Categories.Contains(SelectedCategory))
        {
            SelectedCategory = "All";
        }

        ApplyFilters();
    }

    public void ApplyFilters()
    {
        IEnumerable<CloudGalleryCardViewModel> query = _allCards;

        if (!string.IsNullOrWhiteSpace(SelectedCategory) && !string.Equals(SelectedCategory, "All", StringComparison.OrdinalIgnoreCase))
        {
            query = query.Where(c => string.Equals(c.Category, SelectedCategory, StringComparison.OrdinalIgnoreCase));
        }

        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            var term = SearchQuery.Trim();
            query = query.Where(c =>
                c.Title.Contains(term, StringComparison.OrdinalIgnoreCase)
                || c.Author.Contains(term, StringComparison.OrdinalIgnoreCase)
                || c.Category.Contains(term, StringComparison.OrdinalIgnoreCase)
                || c.Item.Tags.Any(t => t.Contains(term, StringComparison.OrdinalIgnoreCase))
            );
        }

        query = SortIndex == 1 ? query.OrderBy(c => c.Title, StringComparer.OrdinalIgnoreCase) : query.OrderByDescending(c => c.Added);

        FilteredItems.Clear();
        foreach (var item in query)
        {
            FilteredItems.Add(item);
        }

        RaiseLayoutStates();
    }

    public async Task LoadThumbnailAsync(CloudGalleryCardViewModel card, CancellationToken cancellationToken)
    {
        if (card.IsThumbnailLoaded || card.Item.Thumbnail == null)
        {
            return;
        }

        try
        {
            var thumbPath = await _catalogSource.GetThumbnailPathAsync(card.Item, cancellationToken);
            if (cancellationToken.IsCancellationRequested || string.IsNullOrEmpty(thumbPath) || !File.Exists(thumbPath))
            {
                return;
            }

            var bitmap = new BitmapImage
            {
                DecodePixelWidth = 360,
                CreateOptions = BitmapCreateOptions.IgnoreImageCache,
                UriSource = new Uri(thumbPath),
            };
            card.ThumbnailImage = bitmap;
            card.IsThumbnailLoaded = true;
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Warn($"Cloud thumbnail load failed for {card.Id}: {ex.Message}");
        }
    }

    public async Task DownloadVariantAsync(CloudGalleryCardViewModel card)
    {
        if (card.IsDownloading || card.SelectedVariant == null)
        {
            return;
        }

        var key = $"{card.Id}:{card.SelectedVariant.Sha256}";
        var cts = new CancellationTokenSource();
        _activeDownloads[key] = cts;

        card.ErrorMessage = null;
        card.IsDownloading = true;
        card.DownloadProgress = 0;

        try
        {
            var progress = new Progress<double>(p => card.DownloadProgress = p);
            var path = await _catalogSource.DownloadVariantAsync(card.Item, card.SelectedVariant, progress, cts.Token);
            card.DownloadedPath = path;
            card.IsDownloaded = File.Exists(path);
        }
        catch (OperationCanceledException)
        {
            card.ErrorMessage = "Download cancelled.";
        }
        catch (Exception ex)
        {
            Logger.Warn($"Cloud download failed for {card.Id}: {ex.Message}");
            card.ErrorMessage = ex.Message;
        }
        finally
        {
            card.IsDownloading = false;
            if (_activeDownloads.Remove(key, out var activeCts))
            {
                activeCts.Dispose();
            }
        }
    }

    public void CancelDownload(CloudGalleryCardViewModel card)
    {
        if (card.SelectedVariant == null)
        {
            return;
        }

        var key = $"{card.Id}:{card.SelectedVariant.Sha256}";
        if (_activeDownloads.TryGetValue(key, out var cts))
        {
            cts.Cancel();
        }
    }

    public async Task DeleteDownloadAsync(CloudGalleryCardViewModel card)
    {
        if (card.SelectedVariant == null)
        {
            return;
        }

        await _catalogSource.DeleteDownloadAsync(card.Item, card.SelectedVariant);
        card.RefreshDownloadState(_catalogSource);
    }

    public void UseAsLockscreen(CloudGalleryCardViewModel card)
    {
        if (!card.IsDownloaded || string.IsNullOrEmpty(card.DownloadedPath) || !File.Exists(card.DownloadedPath))
        {
            return;
        }

        _navigationService.NavigateTo(typeof(MainViewModel).FullName!, card.DownloadedPath, clearNavigation: true);
    }

    public void CancelPendingWork()
    {
        _loadCts?.Cancel();
        foreach (var cts in _activeDownloads.Values)
        {
            cts.Cancel();
        }
    }
}
