using System;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using LockscreenGif.Features.DesktopWallpaper.Models;
using LockscreenGif.Features.DesktopWallpaper.Services.Native;

namespace LockscreenGif.Features.DesktopWallpaper.Services.Media;

/// <summary>
/// Helper for media format validation, caching, remuxing unsupported containers (MKV/AVI/MOV) via FFmpeg,
/// and thumbnail generation for the wallpaper library.
/// </summary>
public static class WallpaperMediaHelper
{
    public static string WallpaperCacheDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LockscreenGif", "wallpaper-cache");

    public const long LargeMediaStreamThresholdBytes = 64 * 1024 * 1024;
    public const long DefaultMaxCacheBytes = 256L * 1024 * 1024;
    private static readonly TimeSpan DefaultMaxCacheAge = TimeSpan.FromDays(14);

    private static string CacheDirectory => WallpaperCacheDirectory;

    /// <summary>
    /// Creates an isolated per-job GUID working directory inside wallpaper-cache.
    /// </summary>
    public static string CreateJobDirectory()
    {
        var jobDir = Path.Combine(CacheDirectory, $"job-{Guid.NewGuid():N}");
        Directory.CreateDirectory(jobDir);
        return jobDir;
    }

    /// <summary>
    /// Best-effort cleanup of a per-job working directory.
    /// </summary>
    public static void CleanupJobDirectory(string? jobDir)
    {
        if (string.IsNullOrWhiteSpace(jobDir))
        {
            return;
        }

        try
        {
            if (Directory.Exists(jobDir))
            {
                Directory.Delete(jobDir, recursive: true);
            }
        }
        catch { }
    }

    /// <summary>
    /// Removes orphaned per-job working directories left behind by a prior crash or forced close.
    /// </summary>
    public static void CleanupStaleJobDirectories()
    {
        try
        {
            if (!Directory.Exists(CacheDirectory))
            {
                return;
            }

            foreach (var dir in Directory.EnumerateDirectories(CacheDirectory, "job-*"))
            {
                CleanupJobDirectory(dir);
            }
        }
        catch { }
    }

    internal static Func<string>? FfmpegPathResolver { get; set; }

    private static string? FindFfmpegPath()
    {
        if (FfmpegPathResolver != null)
        {
            var resolved = FfmpegPathResolver();
            if (File.Exists(resolved))
            {
                return resolved;
            }
        }

        var candidates = new[]
        {
            Path.Combine(AppContext.BaseDirectory, "Vendor", "FFMPEG", "ffmpeg.exe"),
            Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Vendor", "FFMPEG", "ffmpeg.exe"),
            Path.Combine(Path.GetDirectoryName(typeof(WallpaperMediaHelper).Assembly.Location) ?? "", "Vendor", "FFMPEG", "ffmpeg.exe"),
            Path.Combine(AppContext.BaseDirectory, "..", "Vendor", "FFMPEG", "ffmpeg.exe"),
        };

        foreach (var candidate in candidates)
        {
            if (!string.IsNullOrEmpty(candidate) && File.Exists(candidate))
            {
                return Path.GetFullPath(candidate);
            }
        }

        return null;
    }

    /// <summary>
    /// Checks if a file needs remuxing or conversion before playback in the Chromium/WebView2 engine.
    /// </summary>
    public static bool NeedsRemuxOrConversion(string filePath)
    {
        if (string.IsNullOrWhiteSpace(filePath) || !File.Exists(filePath))
        {
            return false;
        }

        var ext = Path.GetExtension(filePath).ToLowerInvariant();
        return ext is ".mkv" or ".avi" or ".mov" or ".wmv" or ".flv" or ".gif";
    }

    /// <summary>
    /// If the source video is 4K (&gt;1080p), above 30 fps, or HEVC/AV1, creates a cached H.264 1080p 30 fps
    /// copy in the wallpaper cache folder using the bundled FFmpeg. Never touches the original or lockscreen cache.
    /// </summary>
    // Ported from Lite Wallpaper (github.com/HM-dev3/lite-wallpaper) by Hasib (@HM-dev3)
    // Source: crates/litewall-core/src/optimizer.rs
    internal readonly record struct OptimizerTarget(uint Width, uint Height, uint FpsNumerator, uint FpsDenominator, uint BitrateBps);

    private readonly record struct MediaProbeInfo(bool NeedsOptimize, uint Width, uint Height, double Fps, uint BitrateBps);

    private readonly record struct Ratio(ulong Numerator, ulong Denominator)
    {
        public static bool operator <(Ratio a, Ratio b) => a.Numerator * b.Denominator < b.Numerator * a.Denominator;

        public static bool operator >(Ratio a, Ratio b) => b < a;

        public static Ratio Min(Ratio a, Ratio b) => a < b ? a : b;

        public static Ratio Max(Ratio a, Ratio b) => a < b ? b : a;
    }

    private static uint Gcd(uint a, uint b)
    {
        while (b != 0)
        {
            var next = a % b;
            a = b;
            b = next;
        }
        return a == 0 ? 1 : a;
    }

    private static Ratio DisplayRatio(uint source, uint target)
    {
        if (source == 0)
        {
            return new Ratio(1, 1);
        }
        var fitted = Math.Max(2u, Math.Min(target, source));
        return new Ratio(fitted, source);
    }

    /// <summary>
    /// Computes target size, fps, and bitrate for the monitor and fit mode without upscaling.
    /// </summary>
    internal static OptimizerTarget ComputeOptimizerTarget(
        uint sourceWidth,
        uint sourceHeight,
        uint fpsNumerator,
        uint fpsDenominator,
        uint sourceBitrateBps,
        uint monitorWidth,
        uint monitorHeight,
        double monitorRefreshHz,
        string preset,
        WallpaperFitMode fitMode
    )
    {
        if (fpsNumerator == 0)
        {
            fpsNumerator = 30;
        }
        if (fpsDenominator == 0)
        {
            fpsDenominator = 1;
        }
        var divisor = Gcd(fpsNumerator, fpsDenominator);
        fpsNumerator /= divisor;
        fpsDenominator /= divisor;

        var fit = fitMode switch
        {
            WallpaperFitMode.Fit => "fit",
            WallpaperFitMode.Stretch => "stretch",
            WallpaperFitMode.Center => "center",
            _ => "fill",
        };

        var quality = string.Equals(preset, "quality", StringComparison.OrdinalIgnoreCase);
        var efficient = string.Equals(preset, "efficient", StringComparison.OrdinalIgnoreCase);
        var known = monitorWidth > 0 && monitorHeight > 0;

        var horizontal = new Ratio(1, 1);
        var vertical = horizontal;
        if (!quality)
        {
            if (known && fit == "stretch")
            {
                horizontal = DisplayRatio(sourceWidth, monitorWidth);
                vertical = DisplayRatio(sourceHeight, monitorHeight);
            }
            else if (known)
            {
                var across = DisplayRatio(sourceWidth, monitorWidth);
                var down = DisplayRatio(sourceHeight, monitorHeight);
                var uniform = (fit == "fit" || fit == "center") ? Ratio.Min(across, down) : Ratio.Max(across, down);
                horizontal = uniform;
                vertical = uniform;
            }
            if (efficient)
            {
                var sourceCap = Ratio.Min(DisplayRatio(sourceWidth, 1920), DisplayRatio(sourceHeight, 1080));
                horizontal = Ratio.Min(horizontal, sourceCap);
                vertical = Ratio.Min(vertical, sourceCap);
            }
        }

        var covering = fit == "fill" && !quality;
        static uint ScaleEvenAxis(uint value, Ratio ratio, bool coverRoundUp)
        {
            var scaled = value * ratio.Numerator / ratio.Denominator;
            var even = scaled & ~1UL;
            if (coverRoundUp && scaled < value)
            {
                even = (scaled + 1UL) & ~1UL;
            }
            return (uint)Math.Max(2UL, even);
        }

        var tw = ScaleEvenAxis(sourceWidth, horizontal, covering);
        var th = ScaleEvenAxis(sourceHeight, vertical, covering);

        var ceiling = Math.Min(60.0, monitorRefreshHz > 0.0 ? monitorRefreshHz : 60.0);
        var limit = efficient ? Math.Min(30.0, ceiling) : ceiling;
        if ((double)fpsNumerator / fpsDenominator > limit * 1.002)
        {
            var drop = (uint)Math.Ceiling((double)fpsNumerator / fpsDenominator / (limit * 1.002));
            var nearBudget = ((double)fpsNumerator / fpsDenominator) / drop >= limit * 0.8;
            if (nearBudget && (ulong)fpsDenominator * drop <= uint.MaxValue)
            {
                fpsDenominator *= drop;
            }
            else
            {
                fpsNumerator = (uint)Math.Round(limit * 1000.0);
                fpsDenominator = 1000;
            }
        }

        var rate = (double)fpsNumerator / fpsDenominator;
        var factor = efficient ? 0.07 : (quality ? 0.16 : 0.10);
        var bitrate = (uint)Math.Clamp(tw * (double)th * rate * factor, 1_000_000.0, 50_000_000.0);
        if (sourceBitrateBps >= 1_000_000)
        {
            bitrate = Math.Min(bitrate, sourceBitrateBps);
        }

        return new OptimizerTarget(tw, th, fpsNumerator, fpsDenominator, bitrate);
    }

    public static Task<string> OptimizeHighSpecVideoForWallpaperAsync(string sourcePath, CancellationToken cancellationToken = default) =>
        OptimizeHighSpecVideoForWallpaperAsync(
            sourcePath,
            WallpaperFitMode.Fill,
            useMonitorAwareMath: true,
            keepAudio: false,
            cancellationToken
        );

    public static async Task<(bool Suggested, bool Over64Mb, string Reason)> CheckOptimizationSuggestionAsync(
        string sourcePath,
        CancellationToken cancellationToken = default
    )
    {
        if (string.IsNullOrWhiteSpace(sourcePath) || !File.Exists(sourcePath))
        {
            return (false, false, string.Empty);
        }

        var ffmpegPath = FindFfmpegPath();
        if (string.IsNullOrWhiteSpace(ffmpegPath))
        {
            return (false, false, string.Empty);
        }

        var over64 = new FileInfo(sourcePath).Length > LargeMediaStreamThresholdBytes;
        var probe = await ProbeHighSpecOptimizationAsync(ffmpegPath, sourcePath, cancellationToken);
        if (!probe.NeedsOptimize)
        {
            return (false, over64, string.Empty);
        }

        return (
            true,
            over64,
            $"{probe.Width}x{probe.Height} @ {probe.Fps:0.#} fps — Optimize to 1080p 30 fps H.264 for lower GPU/battery use."
        );
    }

    public static string ComputeMetadataKey(string sourcePath)
    {
        try
        {
            var fi = new FileInfo(sourcePath);
            var raw = $"{Path.GetFullPath(sourcePath).ToLowerInvariant()}|{fi.Length}|{fi.LastWriteTimeUtc.Ticks}";
            var hash = SHA256.HashData(Encoding.UTF8.GetBytes(raw));
            return Convert.ToHexString(hash)[..16];
        }
        catch
        {
            return ComputeFileHash(sourcePath);
        }
    }

    public static async Task<string> OptimizeHighSpecVideoForWallpaperAsync(
        string sourcePath,
        WallpaperFitMode fitMode,
        bool useMonitorAwareMath,
        bool keepAudio = false,
        CancellationToken cancellationToken = default
    )
    {
        if (
            string.IsNullOrWhiteSpace(sourcePath)
            || sourcePath.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || sourcePath.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || !File.Exists(sourcePath)
        )
        {
            return sourcePath;
        }

        var ffmpegPath = FindFfmpegPath();
        if (string.IsNullOrWhiteSpace(ffmpegPath))
        {
            return sourcePath;
        }

        var fileHash = ComputeMetadataKey(sourcePath);
        Directory.CreateDirectory(CacheDirectory);

        var probe = await ProbeHighSpecOptimizationAsync(ffmpegPath, sourcePath, cancellationToken);
        if (!probe.NeedsOptimize)
        {
            return sourcePath;
        }

        string cacheTag;
        string vfArgs;
        string rateArgs;
        if (useMonitorAwareMath && probe.Width > 0 && probe.Height > 0)
        {
            var mw = Math.Min(1920u, (uint)Math.Max(0, DesktopNativeMethods.GetSystemMetrics(DesktopNativeMethods.SM_CXSCREEN)));
            var mh = Math.Min(1080u, (uint)Math.Max(0, DesktopNativeMethods.GetSystemMetrics(DesktopNativeMethods.SM_CYSCREEN)));
            var fpsNum = (uint)Math.Max(1, Math.Round((probe.Fps > 0 ? probe.Fps : 30.0) * 1000.0));
            var target = ComputeOptimizerTarget(
                probe.Width,
                probe.Height,
                fpsNum,
                1000,
                probe.BitrateBps,
                mw,
                mh,
                30.0,
                "efficient",
                fitMode
            );
            var targetFps = Math.Round((double)target.FpsNumerator / target.FpsDenominator, 2);
            cacheTag = $"opt_{target.Width}x{target.Height}_{Math.Round(targetFps)}fps_{(keepAudio ? "av" : "na")}_{fileHash}";
            vfArgs =
                $"-vf \"scale={target.Width}:{target.Height},fps={targetFps.ToString(global::System.Globalization.CultureInfo.InvariantCulture)}\"";
            rateArgs = "-crf 23";
            DesktopAttachHelper.LogAttach(
                $"Optimizer target: {target.Width}x{target.Height} @ {targetFps:0.##}fps (source={probe.Width}x{probe.Height}, monitor={mw}x{mh}, fit={fitMode}, keepAudio={keepAudio})"
            );
        }
        else
        {
            cacheTag = $"opt1080p30_{(keepAudio ? "av" : "na")}_{fileHash}";
            vfArgs = "-vf \"scale='min(1920,iw)':-2,fps=30\"";
            rateArgs = "-crf 23";
        }

        var cachedOptPath = Path.Combine(CacheDirectory, $"{cacheTag}.mp4");
        if (File.Exists(cachedOptPath) && new FileInfo(cachedOptPath).Length > 0)
        {
            return cachedOptPath;
        }

        var jobDir = CreateJobDirectory();
        var tempOut = Path.Combine(jobDir, $"{cacheTag}.mp4");
        try
        {
            var audioArgs = keepAudio ? "-c:a aac -b:a 128k" : "-an";
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments =
                    $"-y -i \"{sourcePath}\" -c:v libx264 -preset veryfast {rateArgs} -pix_fmt yuv420p "
                    + $"{vfArgs} {audioArgs} -movflags +faststart "
                    + $"\"{tempOut}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
            };

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                return sourcePath;
            }
            try
            {
                proc.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            catch { }

            using var reg = cancellationToken.Register(() =>
            {
                try
                {
                    if (!proc.HasExited)
                    {
                        proc.Kill(true);
                    }
                }
                catch { }
            });

            _ = proc.StandardError.ReadToEndAsync(cancellationToken);
            await proc.WaitForExitAsync(cancellationToken);

            if (proc.ExitCode == 0 && File.Exists(tempOut) && new FileInfo(tempOut).Length > 0)
            {
                File.Move(tempOut, cachedOptPath, overwrite: true);
                Logger.Info($"Created optimized H.264 wallpaper cache copy: {cachedOptPath}");
                EnforceWallpaperCacheQuota(cachedOptPath);
                return cachedOptPath;
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.Warn($"Optional wallpaper optimization failed; using original: {ex.Message}");
        }
        finally
        {
            CleanupJobDirectory(jobDir);
        }

        return sourcePath;
    }

    private static async Task<MediaProbeInfo> ProbeHighSpecOptimizationAsync(
        string ffmpegPath,
        string sourcePath,
        CancellationToken cancellationToken
    )
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegPath,
                Arguments = $"-hide_banner -i \"{sourcePath}\"",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
            };

            using var proc = Process.Start(psi);
            if (proc == null)
            {
                return default;
            }

            var stderr = await proc.StandardError.ReadToEndAsync(cancellationToken);
            await proc.WaitForExitAsync(cancellationToken);

            var streamLine = stderr
                .Split('\n', StringSplitOptions.RemoveEmptyEntries)
                .FirstOrDefault(l => l.Contains("Video:", StringComparison.OrdinalIgnoreCase));
            if (string.IsNullOrWhiteSpace(streamLine))
            {
                return default;
            }

            uint width = 0;
            uint height = 0;
            double fps = 30.0;
            uint bitrateBps = 0;

            var resMatch = global::System.Text.RegularExpressions.Regex.Match(streamLine, @"(\d{3,5})x(\d{3,5})");
            if (
                resMatch.Success
                && uint.TryParse(resMatch.Groups[1].Value, out var w)
                && uint.TryParse(resMatch.Groups[2].Value, out var h)
            )
            {
                width = w;
                height = h;
            }

            var fpsMatch = global::System.Text.RegularExpressions.Regex.Match(streamLine, @"(\d+(?:\.\d+)?)\s+fps");
            if (
                fpsMatch.Success
                && double.TryParse(
                    fpsMatch.Groups[1].Value,
                    global::System.Globalization.NumberStyles.Float,
                    global::System.Globalization.CultureInfo.InvariantCulture,
                    out var parsedFps
                )
            )
            {
                fps = parsedFps;
            }

            var bitrateMatch = global::System.Text.RegularExpressions.Regex.Match(streamLine, @"(\d+)\s+kb/s");
            if (bitrateMatch.Success && uint.TryParse(bitrateMatch.Groups[1].Value, out var kbps))
            {
                bitrateBps = kbps * 1000;
            }

            var heavyCodec =
                streamLine.Contains("hevc", StringComparison.OrdinalIgnoreCase)
                || streamLine.Contains("h265", StringComparison.OrdinalIgnoreCase)
                || streamLine.Contains("av1", StringComparison.OrdinalIgnoreCase);

            var needsOptimize = heavyCodec || width > 1920 || height > 1080 || fps > 30.5;
            return new MediaProbeInfo(needsOptimize, width, height, fps, bitrateBps);
        }
        catch { }

        return default;
    }

    /// <summary>
    /// Enforces a size cap and max age on %LocalAppData%\LockscreenGif\wallpaper-cache ONLY
    /// (never touches the lockscreen cache), preserving the active wallpaper file.
    /// </summary>
    public static void EnforceWallpaperCacheQuota(string? activeFilePath = null, long maxBytes = DefaultMaxCacheBytes)
    {
        try
        {
            if (!Directory.Exists(CacheDirectory))
            {
                return;
            }

            var activeFull = string.IsNullOrWhiteSpace(activeFilePath) ? null : Path.GetFullPath(activeFilePath);
            var cutoffUtc = DateTime.UtcNow - DefaultMaxCacheAge;
            var entries = new DirectoryInfo(CacheDirectory)
                .GetFiles("*", SearchOption.TopDirectoryOnly)
                .Where(f => !string.Equals(f.FullName, activeFull, StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f.LastWriteTimeUtc)
                .ToList();

            long totalBytes = entries.Sum(f => f.Length);
            if (!string.IsNullOrWhiteSpace(activeFull) && File.Exists(activeFull))
            {
                totalBytes += new FileInfo(activeFull).Length;
            }

            foreach (var file in entries)
            {
                if (file.LastWriteTimeUtc >= cutoffUtc && totalBytes <= maxBytes)
                {
                    continue;
                }

                var size = file.Length;
                try
                {
                    file.Delete();
                    totalBytes = Math.Max(0, totalBytes - size);
                }
                catch { }
            }
        }
        catch { }
    }

    /// <summary>
    /// Copies a local source file into %LocalAppData%\LockscreenGif\wallpaper-cache using read-only
    /// shared access so the user's original file is never locked during rendering or FFmpeg processing.
    /// </summary>
    public static async Task<string> CopySourceToWallpaperCacheAsync(string sourcePath, CancellationToken cancellationToken = default)
    {
        if (
            string.IsNullOrWhiteSpace(sourcePath)
            || sourcePath.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || sourcePath.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            || !File.Exists(sourcePath)
        )
        {
            return sourcePath;
        }

        var fullSource = Path.GetFullPath(sourcePath);
        var fullCacheDir = Path.GetFullPath(CacheDirectory);
        if (fullSource.StartsWith(fullCacheDir, StringComparison.OrdinalIgnoreCase))
        {
            return sourcePath;
        }

        Directory.CreateDirectory(CacheDirectory);

        // Zero-copy streaming for large videos (> 64 MB): stream directly from disk instead of duplicating multi-GB files.
        try
        {
            if (new FileInfo(sourcePath).Length > LargeMediaStreamThresholdBytes)
            {
                return sourcePath;
            }
        }
        catch { }

        var fileHash = ComputeFileHash(sourcePath);
        var ext = Path.GetExtension(sourcePath);
        var cachedPath = Path.Combine(CacheDirectory, $"src_{fileHash}{ext}");

        if (File.Exists(cachedPath) && new FileInfo(cachedPath).Length > 0)
        {
            return cachedPath;
        }

        var jobDir = CreateJobDirectory();
        var tempPath = Path.Combine(jobDir, $"src_{fileHash}{ext}.tmp");
        try
        {
            await using (
                var src = new FileStream(
                    sourcePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete,
                    bufferSize: 81920,
                    useAsync: true
                )
            )
            await using (
                var dst = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None, bufferSize: 81920, useAsync: true)
            )
            {
                await src.CopyToAsync(dst, cancellationToken);
            }

            MoveIntoCacheSafe(tempPath, cachedPath);
            EnforceWallpaperCacheQuota(cachedPath);
            return cachedPath;
        }
        finally
        {
            CleanupJobDirectory(jobDir);
        }
    }

    /// <summary>
    /// Remuxes or converts an unsupported container (e.g. MKV/AVI/MOV) into an MP4 loop file
    /// in the local wallpaper cache directory.
    /// </summary>
    public static async Task<string> PrepareMediaForPlaybackAsync(string inputFilePath, CancellationToken cancellationToken = default)
    {
        if (!NeedsRemuxOrConversion(inputFilePath))
        {
            return inputFilePath;
        }

        var ffmpeg = FindFfmpegPath();
        if (ffmpeg == null)
        {
            Logger.Warn("FFmpeg executable not found; attempting direct playback of unsupported container.");
            return inputFilePath;
        }

        Directory.CreateDirectory(CacheDirectory);

        var fileHash = ComputeFileHash(inputFilePath);
        var cachedMp4 = Path.Combine(CacheDirectory, $"remux_{fileHash}.mp4");

        if (File.Exists(cachedMp4) && new FileInfo(cachedMp4).Length > 0)
        {
            return cachedMp4;
        }

        Logger.Info($"Remuxing/transcoding {inputFilePath} to {cachedMp4} using FFmpeg...");

        var jobDir = CreateJobDirectory();
        var tempOutputFile = Path.Combine(jobDir, $"remux_{fileHash}.tmp.mp4");
        try
        {
            // Try fast remux first (-c copy)
            var fastRemuxSuccess = await RunFfmpegAsync(
                ffmpeg,
                (string[])["-y", "-i", inputFilePath, "-c", "copy", "-movflags", "+faststart", tempOutputFile],
                cancellationToken
            );

            if (fastRemuxSuccess && File.Exists(tempOutputFile) && new FileInfo(tempOutputFile).Length > 1024)
            {
                MoveIntoCacheSafe(tempOutputFile, cachedMp4);
                Logger.Info($"Fast remux succeeded: {cachedMp4}");
                return cachedMp4;
            }

            // Skip multi-minute CPU libx264 transcoding for large videos (> 64 MB); stream directly with hardware decode.
            try
            {
                if (new FileInfo(inputFilePath).Length > LargeMediaStreamThresholdBytes)
                {
                    Logger.Info("Skipping CPU transcode for large video (>64 MB); using direct hardware-accelerated streaming.");
                    return inputFilePath;
                }
            }
            catch { }

            // Fallback: Transcode video to H.264 (downscaling to display native resolution if higher) and audio to AAC
            Logger.Info("Fast remux failed or codec incompatible; transcoding to H.264/AAC with smart display scaling...");

            var screenW = DesktopNativeMethods.GetSystemMetrics(DesktopNativeMethods.SM_CXSCREEN);
            var screenH = DesktopNativeMethods.GetSystemMetrics(DesktopNativeMethods.SM_CYSCREEN);
            if (screenW <= 0)
            {
                screenW = 1920;
            }
            if (screenH <= 0)
            {
                screenH = 1080;
            }

            var scaleFilter =
                $"scale='min({screenW},iw)':'min({screenH},ih)':force_original_aspect_ratio=decrease,scale=trunc(iw/2)*2:trunc(ih/2)*2";

            var transcodeSuccess = await RunFfmpegAsync(
                ffmpeg,
                (string[])
                    [
                        "-y",
                        "-i",
                        inputFilePath,
                        "-c:v",
                        "libx264",
                        "-preset",
                        "ultrafast",
                        "-crf",
                        "22",
                        "-vf",
                        scaleFilter,
                        "-pix_fmt",
                        "yuv420p",
                        "-c:a",
                        "aac",
                        "-b:a",
                        "192k",
                        "-movflags",
                        "+faststart",
                        tempOutputFile,
                    ],
                cancellationToken
            );

            if (transcodeSuccess && File.Exists(tempOutputFile))
            {
                MoveIntoCacheSafe(tempOutputFile, cachedMp4);
                Logger.Info($"Transcode succeeded: {cachedMp4}");
                return cachedMp4;
            }

            Logger.Warn("Transcode failed; falling back to original file.");
            return inputFilePath;
        }
        finally
        {
            CleanupJobDirectory(jobDir);
        }
    }

    /// <summary>
    /// Generates a thumbnail image from a video or image wallpaper.
    /// </summary>
    public static async Task<string?> GenerateThumbnailAsync(string inputFilePath)
    {
        if (string.IsNullOrWhiteSpace(inputFilePath) || !File.Exists(inputFilePath))
        {
            return null;
        }

        var ext = Path.GetExtension(inputFilePath).ToLowerInvariant();
        if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp")
        {
            return inputFilePath;
        }

        var ffmpeg = FindFfmpegPath();
        if (ffmpeg == null)
        {
            return null;
        }

        Directory.CreateDirectory(CacheDirectory);
        var fileHash = ComputeFileHash(inputFilePath);
        var thumbPath = Path.Combine(CacheDirectory, $"thumb_{fileHash}.jpg");

        if (File.Exists(thumbPath))
        {
            return thumbPath;
        }

        var jobDir = CreateJobDirectory();
        var tempThumbPath = Path.Combine(jobDir, $"thumb_{fileHash}.tmp.jpg");
        try
        {
            var success = await RunFfmpegAsync(
                ffmpeg,
                (string[])["-y", "-ss", "00:00:01", "-i", inputFilePath, "-vframes", "1", "-q:v", "2", "-vf", "scale=480:-1", tempThumbPath]
            );

            if (success && File.Exists(tempThumbPath) && new FileInfo(tempThumbPath).Length > 0)
            {
                MoveIntoCacheSafe(tempThumbPath, thumbPath);
                return thumbPath;
            }

            return File.Exists(thumbPath) ? thumbPath : null;
        }
        finally
        {
            CleanupJobDirectory(jobDir);
        }
    }

    private static async Task<bool> RunFfmpegAsync(string ffmpegExe, string[] arguments, CancellationToken cancellationToken = default)
    {
        try
        {
            var psi = new ProcessStartInfo
            {
                FileName = ffmpegExe,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardError = true,
            };

            // Cap threads so wallpaper FFmpeg never starves a concurrent lockscreen render
            var threadCap = Math.Max(1, Math.Min(4, Environment.ProcessorCount / 2));
            psi.ArgumentList.Add("-threads");
            psi.ArgumentList.Add(threadCap.ToString(global::System.Globalization.CultureInfo.InvariantCulture));

            foreach (var arg in arguments)
            {
                psi.ArgumentList.Add(arg);
            }

            using var process = Process.Start(psi);
            if (process == null)
            {
                return false;
            }

            try
            {
                process.PriorityClass = ProcessPriorityClass.BelowNormal;
            }
            catch { }

            using var reg = cancellationToken.Register(() =>
            {
                try
                {
                    if (!process.HasExited)
                    {
                        process.Kill(true);
                    }
                }
                catch { }
            });

            await process.WaitForExitAsync(cancellationToken);
            return process.ExitCode == 0;
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            Logger.Error($"FFmpeg invocation error: {ex.Message}");
            return false;
        }
    }

    private static void MoveIntoCacheSafe(string tempFilePath, string destinationPath)
    {
        if (File.Exists(destinationPath) && new FileInfo(destinationPath).Length > 0)
        {
            return;
        }

        try
        {
            File.Move(tempFilePath, destinationPath, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Another concurrent job already populated the same content-addressed cache file.
            if (File.Exists(destinationPath) && new FileInfo(destinationPath).Length > 0)
            {
                return;
            }

            throw;
        }
    }

    private static string ComputeFileHash(string filePath)
    {
        try
        {
            var fileInfo = new FileInfo(filePath);
            var seed = $"{fileInfo.FullName}_{fileInfo.Length}_{fileInfo.LastWriteTimeUtc.Ticks}";
            using var md5 = MD5.Create();
            var hash = md5.ComputeHash(Encoding.UTF8.GetBytes(seed));
            return Convert.ToHexString(hash)[..16];
        }
        catch
        {
            return Guid.NewGuid().ToString("N")[..16];
        }
    }
}
