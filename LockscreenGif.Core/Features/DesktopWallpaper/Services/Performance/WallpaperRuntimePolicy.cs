using System;
using LockscreenGif.Features.DesktopWallpaper.Models;

namespace LockscreenGif.Features.DesktopWallpaper.Services.Performance;

public enum DisplayPowerState
{
    Unknown,
    On,
    Dimmed,
    Off,
}

public enum WallpaperRuntimeState
{
    Playing,
    Paused,
    Parked,
    StoppedError,
}

public readonly record struct WallpaperRuntimeSnapshot(
    bool UserPaused,
    bool SessionLocked,
    DisplayPowerState DisplayState,
    bool Suspended,
    bool RemoteDisconnected,
    bool OnBattery,
    bool BatterySaver,
    double UserIdleSeconds,
    double? AwayThresholdSeconds,
    bool PauseOnBattery,
    bool PauseInBatterySaver,
    bool PauseWhenLockedOrDisplayOff,
    bool PauseWhenDesktopCovered,
    bool PauseWhenFullscreenAppActive,
    bool DesktopCovered,
    bool FullscreenApp,
    bool EngineHealthy,
    bool FreeResourcesWhenScreenOffOrLocked,
    double ScreenOffOrLockedDurationSeconds
);

public readonly record struct WallpaperRuntimeDecision(
    WallpaperRuntimeState State,
    string? PauseReason,
    bool ShouldPauseRenderer,
    bool ShouldParkEngine,
    bool ShouldRecoverEngine
);

/// <summary>
/// Pure, level-triggered wallpaper runtime reconciler. Every system event refreshes
/// the live snapshot and runs Reconcile(), eliminating stuck edge-triggered booleans.
/// </summary>
public static class WallpaperRuntimePolicy
{
    public const double ParkDelaySeconds = 120.0;
    public const double DisplayOnFallbackSeconds = 3.0;

    public static WallpaperRuntimeDecision Reconcile(in WallpaperRuntimeSnapshot s, bool recoveryExhausted = false)
    {
        if (recoveryExhausted)
        {
            return new WallpaperRuntimeDecision(
                WallpaperRuntimeState.StoppedError,
                "Wallpaper stopped. Restart",
                ShouldPauseRenderer: true,
                ShouldParkEngine: false,
                ShouldRecoverEngine: false
            );
        }

        var isScreenOffOrDimmed = s.DisplayState is DisplayPowerState.Off or DisplayPowerState.Dimmed;

        // Park mode: stop player processes on suspend or after 120s of screen-off/lock.
        if (
            s.Suspended
            || (
                s.FreeResourcesWhenScreenOffOrLocked
                && (isScreenOffOrDimmed || s.SessionLocked)
                && s.ScreenOffOrLockedDurationSeconds >= ParkDelaySeconds
            )
        )
        {
            var parkReason =
                s.Suspended ? "Paused: suspended"
                : isScreenOffOrDimmed ? "Paused: screen off"
                : "Paused: locked";
            return new WallpaperRuntimeDecision(
                WallpaperRuntimeState.Parked,
                parkReason,
                ShouldPauseRenderer: true,
                ShouldParkEngine: true,
                ShouldRecoverEngine: false
            );
        }

        if (!s.EngineHealthy)
        {
            return new WallpaperRuntimeDecision(
                WallpaperRuntimeState.Paused,
                "Recovering...",
                ShouldPauseRenderer: false,
                ShouldParkEngine: false,
                ShouldRecoverEngine: true
            );
        }

        if (s.UserPaused)
        {
            return new WallpaperRuntimeDecision(
                WallpaperRuntimeState.Paused,
                "Paused",
                ShouldPauseRenderer: true,
                ShouldParkEngine: false,
                ShouldRecoverEngine: false
            );
        }

        if (s.RemoteDisconnected)
        {
            return new WallpaperRuntimeDecision(
                WallpaperRuntimeState.Paused,
                "Paused: remote session",
                ShouldPauseRenderer: true,
                ShouldParkEngine: false,
                ShouldRecoverEngine: false
            );
        }

        if (s.PauseWhenLockedOrDisplayOff && isScreenOffOrDimmed)
        {
            return new WallpaperRuntimeDecision(
                WallpaperRuntimeState.Paused,
                "Paused: screen off",
                ShouldPauseRenderer: true,
                ShouldParkEngine: false,
                ShouldRecoverEngine: false
            );
        }

        if (s.PauseWhenLockedOrDisplayOff && s.SessionLocked)
        {
            return new WallpaperRuntimeDecision(
                WallpaperRuntimeState.Paused,
                "Paused: locked",
                ShouldPauseRenderer: true,
                ShouldParkEngine: false,
                ShouldRecoverEngine: false
            );
        }

        if (s.AwayThresholdSeconds.HasValue && s.UserIdleSeconds >= s.AwayThresholdSeconds.Value)
        {
            return new WallpaperRuntimeDecision(
                WallpaperRuntimeState.Paused,
                "Paused: you're away",
                ShouldPauseRenderer: true,
                ShouldParkEngine: false,
                ShouldRecoverEngine: false
            );
        }

        if ((s.PauseInBatterySaver && s.BatterySaver) || (s.PauseOnBattery && s.OnBattery))
        {
            return new WallpaperRuntimeDecision(
                WallpaperRuntimeState.Paused,
                "Paused: battery",
                ShouldPauseRenderer: true,
                ShouldParkEngine: false,
                ShouldRecoverEngine: false
            );
        }

        if (s.PauseWhenFullscreenAppActive && s.FullscreenApp)
        {
            return new WallpaperRuntimeDecision(
                WallpaperRuntimeState.Paused,
                "Paused: game is fullscreen",
                ShouldPauseRenderer: true,
                ShouldParkEngine: false,
                ShouldRecoverEngine: false
            );
        }

        if (s.PauseWhenDesktopCovered && s.DesktopCovered)
        {
            return new WallpaperRuntimeDecision(
                WallpaperRuntimeState.Paused,
                "Paused: covered by a window",
                ShouldPauseRenderer: true,
                ShouldParkEngine: false,
                ShouldRecoverEngine: false
            );
        }

        return new WallpaperRuntimeDecision(
            WallpaperRuntimeState.Playing,
            PauseReason: null,
            ShouldPauseRenderer: false,
            ShouldParkEngine: false,
            ShouldRecoverEngine: false
        );
    }

    /// <summary>
    /// If no display-state notification arrives within 3s after resume/unlock, treat display as On.
    /// </summary>
    public static DisplayPowerState ResolveDisplayStateAfterWake(
        DisplayPowerState current,
        DateTimeOffset? lastWakeOrUnlockUtc,
        DateTimeOffset nowUtc
    )
    {
        if (current != DisplayPowerState.On && lastWakeOrUnlockUtc.HasValue)
        {
            if ((nowUtc - lastWakeOrUnlockUtc.Value).TotalSeconds >= DisplayOnFallbackSeconds)
            {
                return DisplayPowerState.On;
            }
        }
        return current;
    }

    public static string FormatStatusLabel(WallpaperEngineStatus status, bool isAutoPaused, string? reason)
    {
        if (status == WallpaperEngineStatus.Error)
        {
            return "Wallpaper stopped. Restart";
        }

        if (status == WallpaperEngineStatus.Starting)
        {
            return "Starting";
        }

        if (status is WallpaperEngineStatus.Running or WallpaperEngineStatus.Paused)
        {
            if (isAutoPaused && !string.IsNullOrWhiteSpace(reason))
            {
                return
                    reason.StartsWith("Paused:", StringComparison.OrdinalIgnoreCase)
                    || reason.Equals("Recovering...", StringComparison.OrdinalIgnoreCase)
                    || reason.Equals("Wallpaper stopped. Restart", StringComparison.OrdinalIgnoreCase)
                    ? reason
                    : $"Paused: {reason}";
            }

            return status == WallpaperEngineStatus.Paused ? "Paused" : "Playing";
        }

        return "Stopped";
    }
}
