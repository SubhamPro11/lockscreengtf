using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace LockscreenGif.Core.Features.CloudGallery;

public sealed class HttpCloudCatalogSource : ICloudCatalogSource, IDisposable
{
    public const string DefaultBaseUrl = "https://lockscreen-gtf-web.morbius.workers.dev";
    private const int MaxRetries = 3;
    private const int MaxRedirects = 3;

    private readonly HttpClient _http;
    private readonly string _cacheRoot;
    private readonly string _downloadsDir;
    private readonly string _thumbsDir;
    private readonly string _manifestCachePath;
    private readonly string _etagPath;
    private readonly string _allowedHost;
    private readonly long _maxCacheBytes;
    private readonly SemaphoreSlim _cacheLock = new(1, 1);
    private readonly TimeSpan _retryBaseDelay;

    public string BaseUrl { get; }

    public HttpCloudCatalogSource(
        string appVersion = "1.0.0",
        string? baseUrlOverride = null,
        string? cacheDirectory = null,
        long maxCacheBytes = 500L * 1024 * 1024,
        HttpMessageHandler? handler = null,
        TimeSpan? retryBaseDelay = null
    )
    {
        var candidateBase = string.IsNullOrWhiteSpace(baseUrlOverride) ? DefaultBaseUrl : baseUrlOverride.Trim().TrimEnd('/');
        if (
            !Uri.TryCreate(candidateBase, UriKind.Absolute, out var baseUri)
            || !string.Equals(baseUri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase)
        )
        {
            throw new ArgumentException("Cloud catalog base URL must be a valid HTTPS URL.", nameof(baseUrlOverride));
        }

        BaseUrl = baseUri.GetLeftPart(UriPartial.Authority);
        _allowedHost = baseUri.Host;
        _maxCacheBytes = maxCacheBytes > 0 ? maxCacheBytes : 500L * 1024 * 1024;
        _retryBaseDelay = retryBaseDelay ?? TimeSpan.FromMilliseconds(300);

        _cacheRoot =
            cacheDirectory
            ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LockscreenGif", "cloud-cache");
        _downloadsDir = Path.Combine(_cacheRoot, "downloads");
        _thumbsDir = Path.Combine(_cacheRoot, "thumbs");
        _manifestCachePath = Path.Combine(_cacheRoot, "catalog.json");
        _etagPath = Path.Combine(_cacheRoot, "etag.txt");

        var effectiveHandler = handler ?? new HttpClientHandler { AllowAutoRedirect = false };
        _http = new HttpClient(effectiveHandler, disposeHandler: handler == null) { Timeout = TimeSpan.FromSeconds(30) };
        _http.DefaultRequestHeaders.UserAgent.Clear();
        _http.DefaultRequestHeaders.UserAgent.ParseAdd($"LockscreenGif/{SanitizeVersion(appVersion)}");
    }

    private static string SanitizeVersion(string version)
    {
        var clean = new string(version.Where(c => char.IsLetterOrDigit(c) || c is '.' or '-').ToArray());
        return string.IsNullOrEmpty(clean) ? "1.0" : clean;
    }

    public async Task<CloudCatalogLoadResult> GetCatalogAsync(bool forceRefresh = false, CancellationToken cancellationToken = default)
    {
        var catalogUri = new Uri($"{BaseUrl}/catalog.json", UriKind.Absolute);
        string? etag =
            (!forceRefresh && File.Exists(_etagPath))
                ? (await File.ReadAllTextAsync(_etagPath, cancellationToken).ConfigureAwait(false)).Trim()
                : null;

        try
        {
            using var response = await SendWithRetryAndHostGuardAsync(catalogUri, etag, rangeStart: null, cancellationToken)
                .ConfigureAwait(false);

            if (response.StatusCode == HttpStatusCode.NotModified && File.Exists(_manifestCachePath))
            {
                var cachedJson = await File.ReadAllTextAsync(_manifestCachePath, cancellationToken).ConfigureAwait(false);
                var cachedTime = File.GetLastWriteTimeUtc(_manifestCachePath);
                return ParseManifestResult(cachedJson, CloudCatalogLoadStatus.Success, cachedTime);
            }

            response.EnsureSuccessStatusCode();

            if (response.Content.Headers.ContentLength > CloudCatalogValidator.MaxManifestBytes)
            {
                throw new InvalidDataException("Catalog manifest exceeds the 2 MB maximum size limit.");
            }

            var jsonBytes = await ReadBoundedBytesAsync(response.Content, CloudCatalogValidator.MaxManifestBytes, cancellationToken)
                .ConfigureAwait(false);
            var json = System.Text.Encoding.UTF8.GetString(jsonBytes);
            var parsed = ParseManifestResult(json, CloudCatalogLoadStatus.Success, DateTimeOffset.UtcNow);

            if (parsed.Status == CloudCatalogLoadStatus.Success || parsed.Status == CloudCatalogLoadStatus.DisabledByKillSwitch)
            {
                await _cacheLock.WaitAsync(cancellationToken).ConfigureAwait(false);
                try
                {
                    Directory.CreateDirectory(_cacheRoot);
                    var tmp = _manifestCachePath + ".tmp";
                    await File.WriteAllBytesAsync(tmp, jsonBytes, cancellationToken).ConfigureAwait(false);
                    File.Move(tmp, _manifestCachePath, overwrite: true);

                    if (response.Headers.ETag != null)
                    {
                        await File.WriteAllTextAsync(_etagPath, response.Headers.ETag.ToString(), cancellationToken).ConfigureAwait(false);
                    }
                }
                finally
                {
                    _cacheLock.Release();
                }
            }

            return parsed;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (File.Exists(_manifestCachePath))
            {
                try
                {
                    var cachedJson = await File.ReadAllTextAsync(_manifestCachePath, cancellationToken).ConfigureAwait(false);
                    var cachedTime = File.GetLastWriteTimeUtc(_manifestCachePath);
                    var offline = ParseManifestResult(cachedJson, CloudCatalogLoadStatus.OfflineCached, cachedTime);
                    if (offline.Status == CloudCatalogLoadStatus.OfflineCached)
                    {
                        return offline with { Message = "Showing cached catalog (offline)." };
                    }
                }
                catch { }
            }

            return new CloudCatalogLoadResult(
                CloudCatalogLoadStatus.Error,
                null,
                null,
                ex is InvalidDataException or JsonException
                    ? "The cloud catalog data was invalid or exceeded size limits."
                    : "Could not reach the cloud catalog. Check your internet connection and try again."
            );
        }
    }

    private CloudCatalogLoadResult ParseManifestResult(string json, CloudCatalogLoadStatus successStatus, DateTimeOffset lastUpdatedUtc)
    {
        var manifest = JsonSerializer.Deserialize<CloudCatalogManifest>(json);
        if (manifest == null)
        {
            return new CloudCatalogLoadResult(CloudCatalogLoadStatus.Error, null, null, "Catalog manifest is empty.");
        }

        if (manifest.SchemaVersion > CloudCatalogValidator.SupportedSchemaVersion)
        {
            return new CloudCatalogLoadResult(
                CloudCatalogLoadStatus.UpdateRequired,
                null,
                lastUpdatedUtc,
                "Update the app to see new content."
            );
        }

        if (!manifest.FeatureEnabled)
        {
            return new CloudCatalogLoadResult(
                CloudCatalogLoadStatus.DisabledByKillSwitch,
                null,
                lastUpdatedUtc,
                "Cloud gallery is temporarily unavailable."
            );
        }

        // Sanitize / filter items so invalid IDs, non-HTTPS URLs, or foreign hosts never enter the UI
        var validItems = new List<CloudCatalogItem>(manifest.Items.Count);
        foreach (var item in manifest.Items)
        {
            if (!CloudCatalogValidator.IsValidItemId(item.Id))
            {
                continue;
            }

            if (
                item.Thumbnail != null
                && (
                    !CloudCatalogValidator.TryValidateUrl(item.Thumbnail.Url, _allowedHost, out _)
                    || !CloudCatalogValidator.IsValidSha256(item.Thumbnail.Sha256)
                )
            )
            {
                item.Thumbnail = null;
            }

            item.Variants = item
                .Variants.Where(v =>
                    CloudCatalogValidator.IsAllowedMediaFormat(v.Format, out _)
                    && CloudCatalogValidator.TryValidateUrl(v.Url, _allowedHost, out _)
                    && CloudCatalogValidator.IsValidSha256(v.Sha256)
                    && v.SizeBytes > 0
                    && v.SizeBytes <= CloudCatalogValidator.MaxDownloadBytes
                )
                .ToList();

            if (item.Variants.Count > 0)
            {
                validItems.Add(item);
            }
        }

        manifest.Items = validItems;
        return new CloudCatalogLoadResult(successStatus, manifest, lastUpdatedUtc);
    }

    public async Task<string?> GetThumbnailPathAsync(CloudCatalogItem item, CancellationToken cancellationToken = default)
    {
        if (
            item.Thumbnail == null
            || !CloudCatalogValidator.IsValidItemId(item.Id)
            || !CloudCatalogValidator.IsValidSha256(item.Thumbnail.Sha256)
        )
        {
            return null;
        }

        if (!CloudCatalogValidator.TryValidateUrl(item.Thumbnail.Url, _allowedHost, out var uri) || uri == null)
        {
            return null;
        }

        var ext = Path.GetExtension(uri.AbsolutePath).TrimStart('.').ToLowerInvariant();
        if (ext is not ("webp" or "jpg" or "jpeg" or "png" or "gif"))
        {
            ext = "jpg";
        }

        var fileName = CloudCatalogValidator.BuildSanitizedFileName(item.Id, item.Thumbnail.Sha256, ext);
        var finalPath = Path.Combine(_thumbsDir, fileName);

        if (File.Exists(finalPath) && CloudCatalogValidator.HasValidThumbnailSignature(finalPath))
        {
            TouchFile(finalPath);
            return finalPath;
        }

        Directory.CreateDirectory(_thumbsDir);
        var partPath = $"{finalPath}.{Guid.NewGuid():N}.part";

        try
        {
            using var response = await SendWithRetryAndHostGuardAsync(uri, etag: null, rangeStart: null, cancellationToken)
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var bytes = await ReadBoundedBytesAsync(response.Content, 5L * 1024 * 1024, cancellationToken).ConfigureAwait(false);
            await File.WriteAllBytesAsync(partPath, bytes, cancellationToken).ConfigureAwait(false);

            var actualHash = CloudCatalogValidator.ComputeSha256Hex(partPath);
            if (
                !string.Equals(actualHash, item.Thumbnail.Sha256, StringComparison.OrdinalIgnoreCase)
                || !CloudCatalogValidator.HasValidThumbnailSignature(partPath)
            )
            {
                TryDelete(partPath);
                return null;
            }

            await _cacheLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                File.Move(partPath, finalPath, overwrite: true);
                EnforceLruCacheLimitUnlocked();
            }
            finally
            {
                _cacheLock.Release();
            }

            return finalPath;
        }
        catch
        {
            TryDelete(partPath);
            return null;
        }
    }

    public string? GetCachedDownloadPath(CloudCatalogItem item, CloudVariant variant)
    {
        if (
            !CloudCatalogValidator.IsValidItemId(item.Id)
            || !CloudCatalogValidator.IsValidSha256(variant.Sha256)
            || !CloudCatalogValidator.IsAllowedMediaFormat(variant.Format, out var ext)
        )
        {
            return null;
        }

        var path = Path.Combine(_downloadsDir, CloudCatalogValidator.BuildSanitizedFileName(item.Id, variant.Sha256, ext));
        return File.Exists(path) ? path : null;
    }

    public async Task<string> DownloadVariantAsync(
        CloudCatalogItem item,
        CloudVariant variant,
        IProgress<double>? progress = null,
        CancellationToken cancellationToken = default
    )
    {
        if (!CloudCatalogValidator.IsValidItemId(item.Id))
        {
            throw new InvalidDataException("Invalid catalog item identifier.");
        }
        if (!CloudCatalogValidator.IsAllowedMediaFormat(variant.Format, out var ext))
        {
            throw new InvalidDataException("Unsupported media format.");
        }
        if (!CloudCatalogValidator.IsValidSha256(variant.Sha256))
        {
            throw new InvalidDataException("Invalid SHA-256 digest in catalog.");
        }
        if (variant.SizeBytes <= 0 || variant.SizeBytes > CloudCatalogValidator.MaxDownloadBytes)
        {
            throw new InvalidDataException("Declared file size is outside allowed bounds (1 B – 150 MB).");
        }
        if (!CloudCatalogValidator.TryValidateUrl(variant.Url, _allowedHost, out var uri) || uri == null)
        {
            throw new InvalidDataException("Download URL must use HTTPS on the configured host.");
        }

        var sanitizedName = CloudCatalogValidator.BuildSanitizedFileName(item.Id, variant.Sha256, ext);
        var finalPath = Path.Combine(_downloadsDir, sanitizedName);
        if (File.Exists(finalPath))
        {
            if (
                new FileInfo(finalPath).Length == variant.SizeBytes
                && string.Equals(CloudCatalogValidator.ComputeSha256Hex(finalPath), variant.Sha256, StringComparison.OrdinalIgnoreCase)
                && CloudCatalogValidator.HasValidMediaSignature(finalPath, ext)
            )
            {
                TouchFile(finalPath);
                progress?.Report(1.0);
                return finalPath;
            }

            TryDelete(finalPath);
        }

        Directory.CreateDirectory(_downloadsDir);
        var partPath = Path.Combine(_downloadsDir, $"{sanitizedName}.part");

        var success = false;
        try
        {
            long existingBytes = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
            if (existingBytes > variant.SizeBytes)
            {
                TryDelete(partPath);
                existingBytes = 0;
            }

            using var response = await SendWithRetryAndHostGuardAsync(
                    uri,
                    etag: null,
                    rangeStart: existingBytes > 0 ? existingBytes : null,
                    cancellationToken
                )
                .ConfigureAwait(false);
            response.EnsureSuccessStatusCode();

            var isResume = existingBytes > 0 && response.StatusCode == HttpStatusCode.PartialContent;
            if (!isResume)
            {
                existingBytes = 0;
            }

            if (
                response.Content.Headers.ContentLength is long contentLen
                && existingBytes + contentLen > CloudCatalogValidator.MaxDownloadBytes
            )
            {
                throw new InvalidDataException("Download exceeds the 150 MB maximum size limit.");
            }

            await using (
                var fileStream = new FileStream(
                    partPath,
                    isResume ? FileMode.Append : FileMode.Create,
                    FileAccess.Write,
                    FileShare.None,
                    64 * 1024,
                    useAsync: true
                )
            )
            await using (var httpStream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false))
            {
                var buffer = new byte[64 * 1024];
                long totalWritten = existingBytes;
                int read;
                while ((read = await httpStream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
                {
                    totalWritten += read;
                    if (totalWritten > CloudCatalogValidator.MaxDownloadBytes)
                    {
                        throw new InvalidDataException("Download exceeded the 150 MB maximum size limit.");
                    }

                    await fileStream.WriteAsync(buffer.AsMemory(0, read), cancellationToken).ConfigureAwait(false);
                    progress?.Report(Math.Clamp((double)totalWritten / variant.SizeBytes, 0.0, 1.0));
                }

                await fileStream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            var actualLength = new FileInfo(partPath).Length;
            if (actualLength != variant.SizeBytes)
            {
                throw new InvalidDataException($"Downloaded file size mismatch (expected {variant.SizeBytes} bytes, got {actualLength}).");
            }

            var actualSha256 = CloudCatalogValidator.ComputeSha256Hex(partPath);
            if (!string.Equals(actualSha256, variant.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Downloaded file checksum verification failed.");
            }

            if (!CloudCatalogValidator.HasValidMediaSignature(partPath, ext))
            {
                throw new InvalidDataException("Downloaded file header does not match the declared media format.");
            }

            await _cacheLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                File.Move(partPath, finalPath, overwrite: true);
                TouchFile(finalPath);
                EnforceLruCacheLimitUnlocked();
            }
            finally
            {
                _cacheLock.Release();
            }

            success = true;
            progress?.Report(1.0);
            return finalPath;
        }
        finally
        {
            if (!success)
            {
                TryDelete(partPath);
            }
        }
    }

    public async Task DeleteDownloadAsync(CloudCatalogItem item, CloudVariant variant)
    {
        var path = GetCachedDownloadPath(item, variant);
        if (path == null)
        {
            return;
        }

        await _cacheLock.WaitAsync().ConfigureAwait(false);
        try
        {
            TryDelete(path);
        }
        finally
        {
            _cacheLock.Release();
        }
    }

    public async Task ClearCacheAsync()
    {
        await _cacheLock.WaitAsync().ConfigureAwait(false);
        try
        {
            if (Directory.Exists(_cacheRoot))
            {
                Directory.Delete(_cacheRoot, recursive: true);
            }
        }
        finally
        {
            _cacheLock.Release();
        }
    }

    public long GetCacheSizeBytes()
    {
        if (!Directory.Exists(_cacheRoot))
        {
            return 0;
        }

        return new DirectoryInfo(_cacheRoot).EnumerateFiles("*", SearchOption.AllDirectories).Sum(f => f.Length);
    }

    private void EnforceLruCacheLimitUnlocked()
    {
        if (!Directory.Exists(_cacheRoot))
        {
            return;
        }

        var files = new List<FileInfo>();
        if (Directory.Exists(_downloadsDir))
        {
            files.AddRange(
                new DirectoryInfo(_downloadsDir)
                    .EnumerateFiles("*", SearchOption.TopDirectoryOnly)
                    .Where(f => !f.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
            );
        }
        if (Directory.Exists(_thumbsDir))
        {
            files.AddRange(
                new DirectoryInfo(_thumbsDir)
                    .EnumerateFiles("*", SearchOption.TopDirectoryOnly)
                    .Where(f => !f.Name.EndsWith(".part", StringComparison.OrdinalIgnoreCase))
            );
        }

        long total = files.Sum(f => f.Length);
        if (total <= _maxCacheBytes)
        {
            return;
        }

        foreach (var oldest in files.OrderBy(f => f.LastAccessTimeUtc))
        {
            if (total <= _maxCacheBytes)
            {
                break;
            }

            var len = oldest.Length;
            if (TryDelete(oldest.FullName))
            {
                total -= len;
            }
        }
    }

    private async Task<HttpResponseMessage> SendWithRetryAndHostGuardAsync(
        Uri uri,
        string? etag,
        long? rangeStart,
        CancellationToken cancellationToken
    )
    {
        Exception? lastException = null;
        for (var attempt = 0; attempt < MaxRetries; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (attempt > 0 && _retryBaseDelay > TimeSpan.Zero)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(_retryBaseDelay.TotalMilliseconds * Math.Pow(2, attempt - 1)), cancellationToken)
                    .ConfigureAwait(false);
            }

            try
            {
                var response = await SendWithManualRedirectsAsync(uri, etag, rangeStart, cancellationToken).ConfigureAwait(false);
                if ((int)response.StatusCode >= 500 && attempt + 1 < MaxRetries)
                {
                    response.Dispose();
                    continue;
                }

                return response;
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch (Exception ex)
            {
                lastException = ex;
                if (attempt + 1 >= MaxRetries)
                {
                    throw;
                }
            }
        }

        throw lastException ?? new HttpRequestException("Request failed after retries.");
    }

    private async Task<HttpResponseMessage> SendWithManualRedirectsAsync(
        Uri currentUri,
        string? etag,
        long? rangeStart,
        CancellationToken cancellationToken
    )
    {
        for (var hops = 0; hops <= MaxRedirects; hops++)
        {
            if (!CloudCatalogValidator.TryValidateUrl(currentUri.ToString(), _allowedHost, out _))
            {
                throw new InvalidDataException($"Blocked request to disallowed host or scheme: '{currentUri.Host}'.");
            }

            using var request = new HttpRequestMessage(HttpMethod.Get, currentUri);
            if (!string.IsNullOrEmpty(etag))
            {
                request.Headers.TryAddWithoutValidation("If-None-Match", etag);
            }
            if (rangeStart is > 0)
            {
                request.Headers.Range = new RangeHeaderValue(rangeStart, null);
            }

            var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            if ((int)response.StatusCode is >= 300 and < 400 && response.Headers.Location != null)
            {
                var nextUri = response.Headers.Location.IsAbsoluteUri
                    ? response.Headers.Location
                    : new Uri(currentUri, response.Headers.Location);
                response.Dispose();

                if (!CloudCatalogValidator.TryValidateUrl(nextUri.ToString(), _allowedHost, out _))
                {
                    throw new InvalidDataException($"Blocked redirect to disallowed host or scheme: '{nextUri}'.");
                }

                currentUri = nextUri;
                continue;
            }

            return response;
        }

        throw new InvalidDataException("Too many HTTP redirects.");
    }

    private static async Task<byte[]> ReadBoundedBytesAsync(HttpContent content, long maxBytes, CancellationToken cancellationToken)
    {
        await using var stream = await content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        long total = 0;
        int read;
        while ((read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > maxBytes)
            {
                throw new InvalidDataException($"Response exceeded the maximum allowed size ({maxBytes} bytes).");
            }
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }

    private static void TouchFile(string path)
    {
        try
        {
            File.SetLastAccessTimeUtc(path, DateTime.UtcNow);
        }
        catch { }
    }

    private static bool TryDelete(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
            return true;
        }
        catch
        {
            return false;
        }
    }

    public void Dispose()
    {
        _http.Dispose();
        _cacheLock.Dispose();
    }
}
