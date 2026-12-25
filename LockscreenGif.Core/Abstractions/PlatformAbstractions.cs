using System;
using System.Threading;
using System.Threading.Tasks;
using LockscreenGif.Features.DesktopWallpaper.Models;

namespace LockscreenGif.Core.Abstractions;

public interface IWallpaperBackend
{
    WallpaperEngineStatus Status { get; }
    event EventHandler<WallpaperEngineStatus>? StatusChanged;
    Task StartAsync(WallpaperItem item, CancellationToken cancellationToken = default);
    Task PauseAsync();
    Task ResumeAsync();
    Task StopAsync();
}

public enum DesktopSupportLevel
{
    Supported,
    Experimental,
    Unsupported,
}

public sealed record DesktopEnvironmentInfo(
    string Platform,
    string SessionType,
    string DesktopName,
    DesktopSupportLevel SupportLevel,
    string? Reason = null
);

public interface IDesktopEnvironmentDetector
{
    DesktopEnvironmentInfo Detect();
}

public readonly record struct PowerAndSessionSnapshot(
    bool IsOnBattery,
    bool IsBatterySaverOn,
    bool IsWorkstationLocked,
    bool IsRemoteSession
);

public interface IPowerAndSessionProvider
{
    PowerAndSessionSnapshot GetSnapshot();
    event EventHandler<bool>? SessionLockStateChanged
    {
        add { }
        remove { }
    }
}

public readonly record struct CoverageSnapshot(bool IsFullscreenActive, bool IsDesktopCovered);

public interface ICoverageDetector
{
    CoverageSnapshot EvaluateCoverage();
}

public interface IProcessStatsProvider
{
    WallpaperResourceUsage Sample(int rootPid);
}

public interface IAppPathsAndSettingsStore
{
    string LogDirectory { get; }
    string WallpaperCacheDirectory { get; }
    string SettingsFilePath { get; }
    Task<WallpaperPersistentSettings> LoadSettingsAsync();
    Task SaveSettingsAsync(WallpaperPersistentSettings settings);
}

public sealed record UpdateReleaseInfo(string TagName, string ReleaseUrl, string? Notes, string? AssetDownloadUrl);

public interface IUpdateCheckerService
{
    Task<UpdateReleaseInfo?> CheckLatestAsync(string currentVersion, CancellationToken cancellationToken = default);
}

public interface IMediaOptimizerService
{
    Task<string> OptimizeAsync(
        string sourcePath,
        bool keepAudio,
        WallpaperFitMode fitMode,
        bool useMonitorAwareMath,
        CancellationToken cancellationToken = default
    );
}
