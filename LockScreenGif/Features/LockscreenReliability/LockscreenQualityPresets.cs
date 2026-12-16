using System;

namespace LockscreenGif.Features.LockscreenReliability;

public enum LockscreenQualityPreset
{
    Small,
    Balanced,
    Best,
}

public sealed record QualityPresetSpec(
    LockscreenQualityPreset Preset,
    int TargetWidthOrZeroForOriginal,
    double TargetFpsOrZeroForAll,
    uint Quality
);

public static class LockscreenQualityPresets
{
    public static QualityPresetSpec GetSpec(LockscreenQualityPreset preset, int sourceWidth, double sourceFps) =>
        preset switch
        {
            LockscreenQualityPreset.Small => new QualityPresetSpec(
                LockscreenQualityPreset.Small,
                sourceWidth > 1280 ? 1280 : 0,
                sourceFps > 15.0 ? 15.0 : 0.0,
                75
            ),
            // Balanced equals today's exact defaults (Original resolution, All source frames, Quality 85).
            LockscreenQualityPreset.Balanced => new QualityPresetSpec(LockscreenQualityPreset.Balanced, 0, 0.0, 85),
            LockscreenQualityPreset.Best => new QualityPresetSpec(LockscreenQualityPreset.Best, 0, 0.0, 95),
            _ => new QualityPresetSpec(LockscreenQualityPreset.Balanced, 0, 0.0, 85),
        };

    public static long ExtrapolateEstimatedSizeBytes(long sampleBytes, int sampleFrameCount, int totalFrameCount)
    {
        if (sampleBytes <= 0 || sampleFrameCount <= 0 || totalFrameCount <= 0)
        {
            return 0;
        }

        var bytesPerFrame = (double)sampleBytes / sampleFrameCount;
        return Math.Max(1L, (long)Math.Round(bytesPerFrame * totalFrameCount));
    }
}
