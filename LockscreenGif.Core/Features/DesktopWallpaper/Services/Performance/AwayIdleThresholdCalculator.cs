using System;
using LockscreenGif.Features.DesktopWallpaper.Models;

namespace LockscreenGif.Features.DesktopWallpaper.Services.Performance;

/// <summary>
/// Pure, Win32-free idle threshold calculator for the "When I'm away" pause rule.
/// </summary>
public static class AwayIdleThresholdCalculator
{
    public const int MinFollowSeconds = 30;
    public const int MaxFollowSeconds = 600;
    public const int LeadMarginSeconds = 20;

    public static TimeSpan? ComputeThreshold(AwayPauseMode mode, int customMinutes, uint displayTimeoutSeconds, uint sleepTimeoutSeconds)
    {
        switch (mode)
        {
            case AwayPauseMode.Never:
                return null;

            case AwayPauseMode.AfterMinutes:
                return TimeSpan.FromMinutes(Math.Clamp(customMinutes, 1, 15));

            case AwayPauseMode.FollowWindowsPowerSettings:
            default:
                uint? smallest = null;
                if (displayTimeoutSeconds > 0)
                {
                    smallest = displayTimeoutSeconds;
                }
                if (sleepTimeoutSeconds > 0 && (smallest is null || sleepTimeoutSeconds < smallest.Value))
                {
                    smallest = sleepTimeoutSeconds;
                }

                if (smallest is null)
                {
                    return TimeSpan.FromSeconds(MaxFollowSeconds);
                }

                var targetSeconds = Math.Clamp((long)smallest.Value - LeadMarginSeconds, MinFollowSeconds, MaxFollowSeconds);
                return TimeSpan.FromSeconds(targetSeconds);
        }
    }
}
