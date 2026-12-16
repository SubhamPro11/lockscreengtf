using System.IO;
using System.Security.Cryptography;
using System.Text;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Storage;
using Windows.Storage.FileProperties;

namespace LockscreenGif.Helpers;

internal static class UiThumbnailCache
{
    private const long MaxCacheBytes = 50L * 1024L * 1024L;
    private static readonly string CacheDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LockscreenGif",
        "ui-thumbnails"
    );

    public static async Task<ImageSource?> LoadThumbnailAsync(
        string? mediaPath,
        int decodeWidth = 320,
        CancellationToken cancellationToken = default
    )
    {
        if (string.IsNullOrWhiteSpace(mediaPath) || !File.Exists(mediaPath))
        {
            return null;
        }

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cachedFile = await Task.Run(
                () => EnsureCachedThumbnailAsync(mediaPath, (uint)decodeWidth, cancellationToken),
                cancellationToken
            );
            cancellationToken.ThrowIfCancellationRequested();

            if (string.IsNullOrEmpty(cachedFile) || !File.Exists(cachedFile))
            {
                return null;
            }

            var bitmap = new BitmapImage
            {
                DecodePixelWidth = decodeWidth,
                DecodePixelType = DecodePixelType.Logical,
                CreateOptions = BitmapCreateOptions.IgnoreImageCache,
            };
            bitmap.UriSource = new Uri(cachedFile);
            return bitmap;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static async Task<string?> EnsureCachedThumbnailAsync(string mediaPath, uint requestedSize, CancellationToken cancellationToken)
    {
        try
        {
            Directory.CreateDirectory(CacheDir);
            var info = new FileInfo(mediaPath);
            var keySource = $"{mediaPath.ToLowerInvariant()}|{info.Length}|{info.LastWriteTimeUtc.Ticks}|{requestedSize}";
            var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(keySource)))[..16];
            var targetPath = Path.Combine(CacheDir, $"{hash}.png");

            if (File.Exists(targetPath) && new FileInfo(targetPath).Length > 0)
            {
                try
                {
                    File.SetLastWriteTimeUtc(targetPath, DateTime.UtcNow);
                }
                catch { }
                return targetPath;
            }

            cancellationToken.ThrowIfCancellationRequested();
            var file = await StorageFile.GetFileFromPathAsync(mediaPath).AsTask(cancellationToken);
            using var thumb = await file.GetThumbnailAsync(ThumbnailMode.SingleItem, requestedSize, ThumbnailOptions.ResizeThumbnail)
                .AsTask(cancellationToken);

            if (thumb is null || thumb.Size == 0)
            {
                return null;
            }

            var tmpPath = targetPath + ".tmp";
            using (var input = thumb.AsStreamForRead())
            using (var output = File.Create(tmpPath))
            {
                await input.CopyToAsync(output, cancellationToken);
            }

            File.Move(tmpPath, targetPath, overwrite: true);
            EnforceCacheCap();
            return targetPath;
        }
        catch (OperationCanceledException)
        {
            return null;
        }
        catch
        {
            return null;
        }
    }

    private static void EnforceCacheCap()
    {
        try
        {
            if (!Directory.Exists(CacheDir))
            {
                return;
            }

            var files = new DirectoryInfo(CacheDir).GetFiles("*.png").OrderByDescending(f => f.LastWriteTimeUtc).ToList();

            long total = 0;
            foreach (var f in files)
            {
                total += f.Length;
                if (total > MaxCacheBytes)
                {
                    try
                    {
                        f.Delete();
                    }
                    catch { }
                }
            }
        }
        catch { }
    }
}
