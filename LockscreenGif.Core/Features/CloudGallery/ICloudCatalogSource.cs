using System;
using System.Threading;
using System.Threading.Tasks;

namespace LockscreenGif.Core.Features.CloudGallery;

public interface ICloudCatalogSource
{
    string BaseUrl { get; }
    Task<CloudCatalogLoadResult> GetCatalogAsync(bool forceRefresh = false, CancellationToken cancellationToken = default);
    Task<string?> GetThumbnailPathAsync(CloudCatalogItem item, CancellationToken cancellationToken = default);
    Task<string> DownloadVariantAsync(
        CloudCatalogItem item,
        CloudVariant variant,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default
    );
    string? GetCachedDownloadPath(CloudCatalogItem item, CloudVariant variant);
    Task DeleteDownloadAsync(CloudCatalogItem item, CloudVariant variant);
    Task ClearCacheAsync();
    long GetCacheSizeBytes();
}
