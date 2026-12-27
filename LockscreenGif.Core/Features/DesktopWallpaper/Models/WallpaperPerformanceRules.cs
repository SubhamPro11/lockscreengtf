namespace LockscreenGif.Features.DesktopWallpaper.Models;

public enum WallpaperPowerMode
{
    Quality,
    Balanced,
    BatterySaver,
}

public enum AwayPauseMode
{
    FollowWindowsPowerSettings,
    AfterMinutes,
    Never,
}

/// <summary>
/// User-configurable rules for auto-pausing wallpaper and optimizing system resource usage.
/// </summary>
public sealed class WallpaperPerformanceRules
{
    public WallpaperPowerMode PowerMode { get; set; } = WallpaperPowerMode.Balanced;
    public bool ResumeWallpaperOnStartup { get; set; } = false;
    public bool PauseWhenFullscreenAppActive { get; set; } = true;
    public bool PauseWhenDesktopCovered { get; set; } = true;
    public Services.Performance.CoverageSensitivity CoverageSensitivity { get; set; } = Services.Performance.CoverageSensitivity.Balanced;
    public System.Collections.Generic.List<string> IgnoreCoverageProcessNames { get; } = [];
    public bool PauseOnBattery { get; set; } = true;
    public bool PauseInBatterySaver { get; set; } = true;
    public bool AllowHighFrameRateOnBattery { get; set; } = false;
    public bool PauseWhenLockedOrDisplayOff { get; set; } = true;
    public int TargetFps { get; set; } = 60;
    public bool IsAdaptiveFps => TargetFps == -1;
    public int EffectiveFps =>
        TargetFps switch
        {
            -1 => (PauseOnBattery || PauseInBatterySaver) ? 24 : 60,
            <= 0 => 60,
            _ => TargetFps,
        };

    public int GetEffectiveTargetFps(bool isOnBattery, bool isBatterySaverOn)
    {
        var baseFps = EffectiveFps;
        if ((isOnBattery || isBatterySaverOn) && !AllowHighFrameRateOnBattery)
        {
            return Math.Min(baseFps, 30);
        }

        return baseFps;
    }

    public bool LowerDecodeQuality { get; set; }
    public bool PreferMpvForVideos { get; set; } = true;
    public bool OptimizeHighSpecVideosOnImport { get; set; }
    public bool KeepRunningOnAppClose { get; set; }

    // Safe feature toggles for ported Lite Wallpaper enhancements (fallback to legacy behavior when false)
    public bool UseEnhancedLockDetection { get; set; } = true;
    public bool UseEcoQos { get; set; } = true;
    public bool UseMonitorAwareOptimizerMath { get; set; } = true;
    public bool AutoMuteOnFullscreen { get; set; } = true;
    public bool AutoMuteWhenOtherAppPlaysAudio { get; set; } = true;
    public bool UseEventDrivenCoverage { get; set; } = true;

    // Extended rules for smart power & process management
    public bool PauseWhenIdle { get; set; }
    public int IdleMinutes { get; set; } = 5;
    public AwayPauseMode AwayMode { get; set; } = AwayPauseMode.FollowWindowsPowerSettings;
    public int AwayMinutes { get; set; } = 5;
    public bool FreeResourcesWhenScreenOffOrLocked { get; set; } = true;
    public bool KeepPcAwakeWhilePlaying { get; set; } = false;
    public System.Collections.Generic.List<string> PauseProcessNames { get; } =
    ["obs64", "obs32", "premiere", "photoshop", "afterfx", "blender"];
    public System.Collections.Generic.List<string> NeverPauseProcessNames { get; } = [];
}
