using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using LockscreenGif.Core.Abstractions;
using LockscreenGif.Features.DesktopWallpaper.Models;
using LockscreenGif.Platform.Linux.Abstractions;

namespace LockscreenGif.Platform.Linux.Services;

public sealed class LinuxAppPathsStore : IAppPathsAndSettingsStore
{
    private readonly IEnvironment _env;

    public LinuxAppPathsStore(IEnvironment env)
    {
        _env = env;
    }

    private string ConfigRoot => ResolveXdgDir("XDG_CONFIG_HOME", Path.Combine(_env.HomeDirectory, ".config"));
    private string CacheRoot => ResolveXdgDir("XDG_CACHE_HOME", Path.Combine(_env.HomeDirectory, ".cache"));
    private string StateRoot => ResolveXdgDir("XDG_STATE_HOME", Path.Combine(_env.HomeDirectory, ".local", "state"));

    public string LogDirectory => Path.Combine(StateRoot, "lockscreengif", "logs");

    public string StatePidsDirectory => Path.Combine(StateRoot, "lockscreengif", "pids");

    public string WallpaperCacheDirectory => Path.Combine(CacheRoot, "lockscreengif", "wallpaper-cache");

    public string SettingsFilePath => Path.Combine(ConfigRoot, "lockscreengif", "wallpaper-settings.json");

    private string ResolveXdgDir(string envVar, string fallback)
    {
        var value = _env.GetEnvironmentVariable(envVar);
        return !string.IsNullOrWhiteSpace(value) ? value.Trim() : fallback;
    }

    public async Task<WallpaperPersistentSettings> LoadSettingsAsync()
    {
        if (!File.Exists(SettingsFilePath))
        {
            return new WallpaperPersistentSettings();
        }

        try
        {
            var json = await File.ReadAllTextAsync(SettingsFilePath).ConfigureAwait(false);
            return JsonSerializer.Deserialize<WallpaperPersistentSettings>(json) ?? new WallpaperPersistentSettings();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.TraceWarning($"Failed to load settings from {SettingsFilePath}; returning defaults. {ex.Message}");
            return new WallpaperPersistentSettings();
        }
    }

    public async Task SaveSettingsAsync(WallpaperPersistentSettings settings)
    {
        var dir = Path.GetDirectoryName(SettingsFilePath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(settings);
        var tmpPath = SettingsFilePath + ".tmp";
        try
        {
            await File.WriteAllTextAsync(tmpPath, json).ConfigureAwait(false);
            File.Move(tmpPath, SettingsFilePath, overwrite: true);
        }
        catch
        {
            try
            {
                if (File.Exists(tmpPath))
                {
                    File.Delete(tmpPath);
                }
            }
            catch
            {
                // Ignore cleanup failure.
            }
            throw;
        }
    }

    public void CleanupStaleCache(TimeSpan maxAge, long maxTotalBytes = 256L * 1024 * 1024)
    {
        if (!Directory.Exists(WallpaperCacheDirectory))
        {
            return;
        }

        var cutoffUtc = DateTime.UtcNow - maxAge;

        foreach (var dir in Directory.EnumerateDirectories(WallpaperCacheDirectory, "job-*"))
        {
            try
            {
                if (Directory.GetLastWriteTimeUtc(dir) < cutoffUtc)
                {
                    Directory.Delete(dir, recursive: true);
                }
            }
            catch { }
        }

        var files = new DirectoryInfo(WallpaperCacheDirectory)
            .EnumerateFiles("*", SearchOption.TopDirectoryOnly)
            .OrderByDescending(f => f.LastWriteTimeUtc)
            .ToList();

        long runningBytes = 0;
        foreach (var file in files)
        {
            if (file.LastWriteTimeUtc < cutoffUtc || runningBytes + file.Length > maxTotalBytes)
            {
                try
                {
                    file.Delete();
                }
                catch { }
            }
            else
            {
                runningBytes += file.Length;
            }
        }
    }
}
