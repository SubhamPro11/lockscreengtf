using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace LockscreenGif.Core.Services.Encoding;

/// <summary>
/// LRU-evicting result cache keyed by SHA-256(input file) + serialized settings + FFmpeg version.
/// </summary>
public sealed class VideoResultCache
{
    public const long DefaultMaxBytes = 2L * 1024L * 1024L * 1024L; // 2 GB

    private readonly object _gate = new();
    private readonly Func<DateTime> _utcNow;

    public string CacheDirectory { get; }
    public long MaxBytes { get; }

    public VideoResultCache(string? cacheDirectory = null, long maxBytes = DefaultMaxBytes, Func<DateTime>? utcNow = null)
    {
        CacheDirectory =
            cacheDirectory
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LockscreenGif",
                "video-result-cache"
            );
        MaxBytes = Math.Max(0, maxBytes);
        _utcNow = utcNow ?? (() => DateTime.UtcNow);
    }

    public static async Task<string> ComputeCacheKeyAsync(
        string inputFilePath,
        string serializedSettings,
        string ffmpegVersion,
        CancellationToken ct = default
    )
    {
        string inputHash;
        await using (var fs = new FileStream(inputFilePath, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, useAsync: true))
        {
            var hashBytes = await SHA256.HashDataAsync(fs, ct).ConfigureAwait(false);
            inputHash = Convert.ToHexString(hashBytes).ToLowerInvariant();
        }

        var combined = $"{inputHash}|{serializedSettings}|{ffmpegVersion}";
        var keyBytes = SHA256.HashData(global::System.Text.Encoding.UTF8.GetBytes(combined));
        return Convert.ToHexString(keyBytes).ToLowerInvariant();
    }

    public bool TryGet(string cacheKey, out string cachedFilePath, string extension = ".mp4")
    {
        cachedFilePath = GetFilePath(cacheKey, extension);
        lock (_gate)
        {
            if (!File.Exists(cachedFilePath))
            {
                return false;
            }

            var info = new FileInfo(cachedFilePath);
            if (info.Length <= 0)
            {
                TryDelete(cachedFilePath);
                return false;
            }

            try
            {
                File.SetLastAccessTimeUtc(cachedFilePath, _utcNow());
            }
            catch { }

            return true;
        }
    }

    public string Put(string cacheKey, string tempOutputPath, string extension = ".mp4")
    {
        var dest = GetFilePath(cacheKey, extension);
        lock (_gate)
        {
            Directory.CreateDirectory(CacheDirectory);
            File.Move(tempOutputPath, dest, overwrite: true);
            try
            {
                File.SetLastAccessTimeUtc(dest, _utcNow());
            }
            catch { }

            EnforceLimitLocked(protectedPath: dest);
            return dest;
        }
    }

    public long GetTotalSizeBytes()
    {
        lock (_gate)
        {
            if (!Directory.Exists(CacheDirectory))
            {
                return 0;
            }

            long total = 0;
            foreach (var file in Directory.EnumerateFiles(CacheDirectory))
            {
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch { }
            }
            return total;
        }
    }

    public void Clear()
    {
        lock (_gate)
        {
            if (!Directory.Exists(CacheDirectory))
            {
                return;
            }

            foreach (var file in Directory.EnumerateFiles(CacheDirectory))
            {
                TryDelete(file);
            }
        }
    }

    private string GetFilePath(string cacheKey, string extension)
    {
        var ext = extension.StartsWith('.') ? extension : "." + extension;
        return Path.Combine(CacheDirectory, cacheKey + ext);
    }

    private void EnforceLimitLocked(string? protectedPath)
    {
        if (MaxBytes <= 0 || !Directory.Exists(CacheDirectory))
        {
            return;
        }

        var files = Directory
            .EnumerateFiles(CacheDirectory)
            .Select(p =>
            {
                try
                {
                    return new FileInfo(p);
                }
                catch
                {
                    return null;
                }
            })
            .Where(fi => fi is not null)
            .Cast<FileInfo>()
            .ToList();

        long total = files.Sum(f => f.Length);
        if (total <= MaxBytes)
        {
            return;
        }

        foreach (var fi in files.OrderBy(f => f.LastAccessTimeUtc).ThenBy(f => f.LastWriteTimeUtc))
        {
            if (total <= MaxBytes)
            {
                break;
            }

            if (protectedPath is not null && string.Equals(fi.FullName, protectedPath, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var len = fi.Length;
            if (TryDelete(fi.FullName))
            {
                total -= len;
            }
        }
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
}
