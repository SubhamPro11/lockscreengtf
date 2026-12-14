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
    private CloudCatalogItem _item;
    private string? _manifestReportUrl;

    public CloudCatalogItem Item => _item;

    public string Id => _item.Id;
    public string Title => string.IsNullOrWhiteSpace(_item.Title) ? _item.Id : _item.Title;
    public string Author => string.IsNullOrWhiteSpace(_item.Author) ? "Unknown author" : _item.Author;
    public string License => string.IsNullOrWhiteSpace(_item.License) ? "Unspecified" : _item.License;
    public string? LicenseUrl => _item.LicenseUrl;
    public string? SourceUrl => _item.SourceUrl;
    public string? ReportUrl { get; private set; }
    public string Category => string.IsNullOrWhiteSpace(_item.Category) ? "General" : _item.Category;
    public string DurationText => _item.DurationSeconds > 0 ? $"{_item.DurationSeconds:0.#}s" : "Loop";
    public string FpsText => _item.Fps > 0 ? $"{_item.Fps:0.#} fps" : string.Empty;
    public string Aspect => _item.Aspect;
    public DateTimeOffset Added => _item.Added;
    public string AddedText => _item.Added == default ? string.Empty : _item.Added.ToLocalTime().ToString("yyyy-MM-dd");
    public IReadOnlyList<CloudVariant> Variants => _item.Variants;

    private CloudItemAvailability _availability;
    public CloudItemAvailability Availability
    {
        get => _availability;
        private set
        {
            if (SetProperty(ref _availability, value))
            {
                OnPropertyChanged(nameof(IsComingSoon));
                OnPropertyChanged(nameof(IsAvailable));
                OnPropertyChanged(nameof(ThumbnailOpacity));
                OnPropertyChanged(nameof(AvailableFromText));
                OnPropertyChanged(nameof(HasAvailableFromText));
                OnPropertyChanged(nameof(ComingSoonNote));
                OnPropertyChanged(nameof(HasComingSoonNote));
                OnPropertyChanged(nameof(CardAccessibleName));
                OnPropertyChanged(nameof(ShowTapHint));
                OnPropertyChanged(nameof(DownloadButtonText));
            }
        }
    }

    public bool IsComingSoon => Availability.IsComingSoon;
    public bool IsAvailable => Availability.IsAvailable;
    public double ThumbnailOpacity => IsComingSoon ? 0.45 : 1.0;
    public string? ComingSoonNote => _item.ComingSoonNote;
    public bool HasComingSoonNote => !string.IsNullOrWhiteSpace(_item.ComingSoonNote);
    public string AvailableFromText =>
        Availability.AvailableFromUtc.HasValue ? $"Available from {Availability.AvailableFromUtc.Value.ToLocalTime():d}" : string.Empty;
    public bool HasAvailableFromText => !string.IsNullOrEmpty(AvailableFromText);
    public string DownloadButtonText => IsComingSoon ? "Coming soon" : "Download";

    public string CardAccessibleName =>
        IsComingSoon ? $"{Title}, coming soon"
        : IsDownloaded ? $"{Title}, downloaded"
        : $"{Title}, available";

    public bool ShowTapHint => !IsDownloaded && !IsComingSoon;

    private CloudVariant? _selectedVariant;
    public CloudVariant? SelectedVariant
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
                OnPropertyChanged(nameof(ShowTapHint));
                OnPropertyChanged(nameof(CardAccessibleName));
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

    private bool _canRetry;
    public bool CanRetry
    {
        get => _canRetry;
        set => SetProperty(ref _canRetry, value);
    }

    private string? _infoMessage;
    public string? InfoMessage
    {
        get => _infoMessage;
        set => SetProperty(ref _infoMessage, value);
    }

    public string SelectedVariantSummary =>
        SelectedVariant == null
            ? string.Empty
            : $"{SelectedVariant.Label} · {SelectedVariant.Format.ToUpperInvariant()} · {FormatBytes(SelectedVariant.SizeBytes)}";

    public string DownloadProgressText => $"Downloading… {(int)Math.Clamp(DownloadProgress * 100, 0, 100)}%";

    public CloudGalleryCardViewModel(CloudCatalogItem item, string? manifestReportUrl, ICloudCatalogSource catalogSource)
    {
        _item = item;
        _manifestReportUrl = manifestReportUrl;
        _selectedVariant = item.Variants.FirstOrDefault();
        ReportUrl = ResolveReportUrl(item, manifestReportUrl);
        RefreshState(catalogSource);
    }

    public void UpdateFromManifest(CloudCatalogItem updatedItem, string? manifestReportUrl, ICloudCatalogSource catalogSource)
    {
        var previousThumbUrl = _item.Thumbnail?.Url;
        var previousSelectedUrl = _selectedVariant?.Url;

        _item = updatedItem;
        _manifestReportUrl = manifestReportUrl;
        ReportUrl = ResolveReportUrl(updatedItem, manifestReportUrl);

        _selectedVariant =
            updatedItem.Variants.FirstOrDefault(v => string.Equals(v.Url, previousSelectedUrl, StringComparison.Ordinal))
            ?? updatedItem.Variants.FirstOrDefault();

        if (!string.Equals(previousThumbUrl, updatedItem.Thumbnail?.Url, StringComparison.Ordinal))
        {
            ThumbnailImage = null;
            IsThumbnailLoaded = false;
        }

        OnPropertyChanged(nameof(Title));
        OnPropertyChanged(nameof(Author));
        OnPropertyChanged(nameof(License));
        OnPropertyChanged(nameof(LicenseUrl));
        OnPropertyChanged(nameof(Category));
        OnPropertyChanged(nameof(DurationText));
        OnPropertyChanged(nameof(FpsText));
        OnPropertyChanged(nameof(Variants));
        OnPropertyChanged(nameof(SelectedVariant));
        OnPropertyChanged(nameof(SelectedVariantSummary));
        OnPropertyChanged(nameof(ComingSoonNote));
        OnPropertyChanged(nameof(HasComingSoonNote));
        RefreshState(catalogSource);
    }

    public void RefreshState(ICloudCatalogSource catalogSource)
    {
        var notFound = _selectedVariant != null && catalogSource.IsMarkedNotFoundOnServer(_item.Id, _selectedVariant);
        Availability = CloudCatalogAvailability.Evaluate(_item, DateTimeOffset.UtcNow, notFound);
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

    private static string ResolveReportUrl(CloudCatalogItem item, string? manifestReportUrl) =>
        !string.IsNullOrWhiteSpace(item.ReportUrl)
            ? item.ReportUrl
            : (!string.IsNullOrWhiteSpace(manifestReportUrl) ? manifestReportUrl : BuildDefaultReportMailto(item));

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
    private readonly CloudSettingsStore _settingsStore;
    private readonly List<CloudGalleryCardViewModel> _allCards = [];
    private readonly Dictionary<string, CancellationTokenSource> _activeDownloads = new(StringComparer.Ordinal);
    private readonly Dictionary<string, CancellationTokenSource> _activeProbes = new(StringComparer.Ordinal);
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

    private bool _showComingSoon;
    public bool ShowComingSoon
    {
        get => _showComingSoon;
        set
        {
            if (SetProperty(ref _showComingSoon, value))
            {
                var settings = _settingsStore.Load();
                if (settings.ShowComingSoon != value)
                {
                    settings.ShowComingSoon = value;
                    _settingsStore.Save(settings);
                }
                ApplyFilters();
            }
        }
    }

    private string _summaryText = string.Empty;
    public string SummaryText
    {
        get => _summaryText;
        set => SetProperty(ref _summaryText, value);
    }

    private string _emptyStateMessage = "No animated lockscreens match your filter.";
    public string EmptyStateMessage
    {
        get => _emptyStateMessage;
        set => SetProperty(ref _emptyStateMessage, value);
    }

    public bool HasBanner => IsOffline || IsError || IsUpdateRequired || IsKillSwitchActive;
    public bool ShowEmptyState => !IsLoading && !IsError && !IsUpdateRequired && !IsKillSwitchActive && FilteredItems.Count == 0;
    public bool ShowGrid => !IsLoading && !IsUpdateRequired && !IsKillSwitchActive && FilteredItems.Count > 0;

    public CloudGalleryViewModel(ICloudCatalogSource catalogSource, INavigationService navigationService, CloudSettingsStore settingsStore)
    {
        _catalogSource = catalogSource;
        _navigationService = navigationService;
        _settingsStore = settingsStore;
        _showComingSoon = settingsStore.Load().ShowComingSoon;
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
                card.RefreshState(_catalogSource);
            }
            ApplyFilters();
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
                    StatusMessage = result.Message ?? CloudErrorMessages.GetFriendlyMessage(CloudGalleryErrorKind.Offline);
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

                    UpdateCardsInPlace(result.Manifest);
                    break;
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            Logger.Warn($"Cloud catalog load error: {ex.Message}");
            IsError = true;
            StatusTitle = "Could not load catalog";
            StatusMessage = CloudErrorMessages.GetFriendlyMessage(CloudErrorMessages.ClassifyException(ex));
        }
        finally
        {
            IsLoading = false;
        }
    }

    private void UpdateCardsInPlace(CloudCatalogManifest? manifest)
    {
        if (manifest == null)
        {
            _allCards.Clear();
            Categories.Clear();
            Categories.Add("All");
            ApplyFilters();
            return;
        }

        var existingById = _allCards.ToDictionary(c => c.Id, StringComparer.Ordinal);
        var nextCards = new List<CloudGalleryCardViewModel>(manifest.Items.Count);
        var distinctCategories = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var item in manifest.Items)
        {
            if (existingById.TryGetValue(item.Id, out var existing))
            {
                existing.UpdateFromManifest(item, manifest.ReportUrl, _catalogSource);
                nextCards.Add(existing);
            }
            else
            {
                nextCards.Add(new CloudGalleryCardViewModel(item, manifest.ReportUrl, _catalogSource));
            }

            if (!string.IsNullOrWhiteSpace(item.Category))
            {
                distinctCategories.Add(item.Category);
            }
        }

        _allCards.Clear();
        _allCards.AddRange(nextCards);

        Categories.Clear();
        Categories.Add("All");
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
        var availableCount = _allCards.Count(c => !c.IsComingSoon);
        var comingSoonCount = _allCards.Count(c => c.IsComingSoon);
        SummaryText = _allCards.Count == 0 ? string.Empty : $"{availableCount} available · {comingSoonCount} coming soon";

        IEnumerable<CloudGalleryCardViewModel> query = _allCards;

        if (!ShowComingSoon)
        {
            query = query.Where(c => !c.IsComingSoon);
        }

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

        // Available items first, then Coming soon items; within each group sort by Newest or Title.
        query =
            SortIndex == 1
                ? query.OrderBy(c => c.IsComingSoon ? 1 : 0).ThenBy(c => c.Title, StringComparer.OrdinalIgnoreCase)
                : query.OrderBy(c => c.IsComingSoon ? 1 : 0).ThenByDescending(c => c.Added);

        var nextList = query.ToList();
        FilteredItems.Clear();
        foreach (var item in nextList)
        {
            FilteredItems.Add(item);
        }

        EmptyStateMessage =
            (_allCards.Count > 0 && availableCount == 0) ? "New lockscreens are on the way." : "No animated lockscreens match your filter.";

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

    public async Task ProbeCardAvailabilityAsync(CloudGalleryCardViewModel card)
    {
        if (card.IsComingSoon || card.IsDownloaded || card.SelectedVariant == null)
        {
            return;
        }

        if (_activeProbes.TryGetValue(card.Id, out var existingCts))
        {
            existingCts.Cancel();
            existingCts.Dispose();
        }

        var cts = new CancellationTokenSource();
        _activeProbes[card.Id] = cts;

        try
        {
            var probe = await _catalogSource.ProbeVariantAsync(card.Item, card.SelectedVariant, cts.Token);
            if (cts.Token.IsCancellationRequested)
            {
                return;
            }

            if (probe.IsNotFoundOnServer)
            {
                card.ErrorMessage = null;
                card.CanRetry = false;
                card.InfoMessage = CloudErrorMessages.GetFriendlyMessage(CloudGalleryErrorKind.NotFound);
                card.RefreshState(_catalogSource);
                ApplyFilters();
            }
            else if (probe.ErrorKind is CloudGalleryErrorKind kind && kind != CloudGalleryErrorKind.Cancelled)
            {
                card.InfoMessage = null;
                card.ErrorMessage = CloudErrorMessages.GetFriendlyMessage(kind);
                card.CanRetry = true;
            }
            else
            {
                card.ErrorMessage = null;
                card.InfoMessage = null;
                card.CanRetry = false;
            }
        }
        finally
        {
            if (_activeProbes.Remove(card.Id, out var removed))
            {
                removed.Dispose();
            }
        }
    }

    public bool CanDownload(CloudGalleryCardViewModel card) =>
        !card.IsComingSoon && !card.IsDownloading && !card.IsDownloaded && card.SelectedVariant != null;

    public async Task DownloadVariantAsync(CloudGalleryCardViewModel card)
    {
        if (!CanDownload(card) || card.SelectedVariant == null)
        {
            return;
        }

        var key = $"{card.Id}:{card.SelectedVariant.Sha256}";
        var cts = new CancellationTokenSource();
        _activeDownloads[key] = cts;

        card.ErrorMessage = null;
        card.InfoMessage = null;
        card.CanRetry = false;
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
            card.InfoMessage = CloudErrorMessages.GetFriendlyMessage(CloudGalleryErrorKind.Cancelled);
        }
        catch (CloudGalleryException ex) when (ex.ErrorKind == CloudGalleryErrorKind.NotFound)
        {
            card.ErrorMessage = null;
            card.CanRetry = false;
            card.InfoMessage = CloudErrorMessages.GetFriendlyMessage(CloudGalleryErrorKind.NotFound);
            card.RefreshState(_catalogSource);
            ApplyFilters();
        }
        catch (Exception ex)
        {
            var kind = CloudErrorMessages.ClassifyException(ex);
            Logger.Warn($"Cloud download failed for {card.Id} ({kind}): {ex.Message}");
            card.ErrorMessage = CloudErrorMessages.GetFriendlyMessage(kind);
            card.CanRetry = true;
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
        card.RefreshState(_catalogSource);
        ApplyFilters();
    }

    public bool CanUseAsLockscreen(CloudGalleryCardViewModel card) =>
        !card.IsComingSoon && card.IsDownloaded && !string.IsNullOrEmpty(card.DownloadedPath) && File.Exists(card.DownloadedPath);

    public void UseAsLockscreen(CloudGalleryCardViewModel card)
    {
        if (!CanUseAsLockscreen(card))
        {
            return;
        }

        _navigationService.NavigateTo(typeof(MainViewModel).FullName!, card.DownloadedPath, clearNavigation: true);
    }

    public void CancelPendingWork()
    {
        _loadCts?.Cancel();
        foreach (var cts in _activeProbes.Values)
        {
            cts.Cancel();
        }
        foreach (var cts in _activeDownloads.Values)
        {
            cts.Cancel();
        }
    }
}
