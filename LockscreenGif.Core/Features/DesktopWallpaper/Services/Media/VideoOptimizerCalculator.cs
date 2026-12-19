using System;
using LockscreenGif.Features.DesktopWallpaper.Models;

namespace LockscreenGif.Features.DesktopWallpaper.Services.Media;

// Ported from Lite Wallpaper (github.com/HM-dev3/lite-wallpaper) by Hasib (@HM-dev3)
// Source: crates/litewall-core/src/optimizer.rs
public readonly record struct OptimizerTarget(uint Width, uint Height, uint FpsNumerator, uint FpsDenominator, uint BitrateBps);

public static class VideoOptimizerCalculator
{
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
    public static OptimizerTarget ComputeTarget(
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

    public static string BuildFfmpegOptimizeArguments(
        string sourcePath,
        string outputPath,
        string vfArgs,
        string rateArgs,
        bool keepAudio
    ) => BuildFfmpegOptimizeArguments(sourcePath, outputPath, vfArgs, rateArgs, keepAudio, "libx264");

    public static string BuildFfmpegOptimizeArguments(
        string sourcePath,
        string outputPath,
        string vfArgs,
        string rateArgs,
        bool keepAudio,
        string videoEncoder
    )
    {
        var audioArgs = keepAudio ? "-c:a aac -b:a 128k" : "-an";
        var encoder = string.IsNullOrWhiteSpace(videoEncoder) ? "libx264" : videoEncoder;
        var presetArgs = string.Equals(encoder, "libx264", StringComparison.OrdinalIgnoreCase) ? " -preset veryfast" : string.Empty;
        return $"-y -i \"{sourcePath}\" -c:v {encoder}{presetArgs} {rateArgs} -pix_fmt yuv420p {vfArgs} {audioArgs} -movflags +faststart \"{outputPath}\"";
    }
}
