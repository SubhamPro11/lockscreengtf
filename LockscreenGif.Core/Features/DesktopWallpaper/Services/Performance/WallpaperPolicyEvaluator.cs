using LockscreenGif.Core.Abstractions;
using LockscreenGif.Features.DesktopWallpaper.Models;

namespace LockscreenGif.Features.DesktopWallpaper.Services.Performance;

public readonly record struct WallpaperPolicyDecision(
    WallpaperPowerMode EffectivePowerMode,
    string? PauseReason,
    int EffectiveTargetFps = 60
);

public static class WallpaperPolicyEvaluator
{
    public static WallpaperPolicyDecision Evaluate(
        WallpaperPerformanceRules rules,
        PowerAndSessionSnapshot power,
        CoverageSnapshot coverage,
        uint idleTimeMs,
        string? foregroundProcessName
    ) => Evaluate(rules, power, coverage, idleTimeMs, foregroundProcessName, awayThreshold: null);

    public static WallpaperPolicyDecision Evaluate(
        WallpaperPerformanceRules rules,
        PowerAndSessionSnapshot power,
        CoverageSnapshot coverage,
        uint idleTimeMs,
        string? foregroundProcessName,
        TimeSpan? awayThreshold,
        string? coveragePauseReason = null
    )
    {
        string? triggerReason = null;

        if (power.IsRemoteSession)
        {
            triggerReason = "Remote desktop session active";
        }

        if (triggerReason == null && awayThreshold.HasValue && idleTimeMs >= awayThreshold.Value.TotalMilliseconds)
        {
            triggerReason = "Paused: you're away";
        }

        if (triggerReason == null && rules.PauseWhenIdle && rules.IdleMinutes > 0)
        {
            if (idleTimeMs >= (uint)(rules.IdleMinutes * 60 * 1000))
            {
                triggerReason = $"System idle for over {rules.IdleMinutes} min";
            }
        }

        if (triggerReason == null && foregroundProcessName != null && rules.PauseProcessNames.Contains(foregroundProcessName))
        {
            triggerReason = $"Target app '{foregroundProcessName}' is active";
        }

        var isExcludedFromOcclusion = foregroundProcessName != null && rules.NeverPauseProcessNames.Contains(foregroundProcessName);

        if (triggerReason == null && rules.PauseWhenLockedOrDisplayOff && power.IsWorkstationLocked)
        {
            triggerReason = "Paused: screen locked";
        }

        var effectivePowerMode = (power.IsOnBattery || power.IsBatterySaverOn) ? WallpaperPowerMode.BatterySaver : rules.PowerMode;
        if (triggerReason == null && (rules.PauseOnBattery || rules.PauseInBatterySaver))
        {
            if (rules.PauseInBatterySaver && power.IsBatterySaverOn)
            {
                triggerReason = "Paused: on battery";
            }
            else if (rules.PauseOnBattery && power.IsOnBattery)
            {
                triggerReason = "Paused: on battery";
            }
        }

        if (triggerReason == null && rules.PauseWhenFullscreenAppActive && !isExcludedFromOcclusion && coverage.IsFullscreenActive)
        {
            triggerReason = "Paused: game is fullscreen";
        }

        if (triggerReason == null && rules.PauseWhenDesktopCovered && !isExcludedFromOcclusion && coverage.IsDesktopCovered)
        {
            triggerReason = string.IsNullOrWhiteSpace(coveragePauseReason) ? "Paused: covered by a window" : coveragePauseReason;
        }

        var effectiveTargetFps = rules.GetEffectiveTargetFps(power.IsOnBattery, power.IsBatterySaverOn);
        return new WallpaperPolicyDecision(effectivePowerMode, triggerReason, effectiveTargetFps);
    }
}
