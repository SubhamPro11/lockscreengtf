using System;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using LockscreenGif.Features.DesktopWallpaper.Models;

namespace LockscreenGif.Features.DesktopWallpaper.Services.Library;

/// <summary>
/// Provides atomic write-with-backup (.tmp -> .bak -> target) and non-destructive
/// corrupt-file recovery for WallpaperPersistentSettings.
/// </summary>
internal static class WallpaperSettingsPersistence
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };

    public static async Task SaveAtomicAsync(string settingsPath, WallpaperPersistentSettings settings)
    {
        var dir = Path.GetDirectoryName(settingsPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var json = JsonSerializer.Serialize(settings, WriteOptions);
        try
        {
            if (File.Exists(settingsPath) && string.Equals(await File.ReadAllTextAsync(settingsPath), json, StringComparison.Ordinal))
            {
                return;
            }
        }
        catch { }

        var tempFile = settingsPath + ".tmp";
        var backupFile = settingsPath + ".bak";

        await using (var fs = new FileStream(tempFile, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true))
        await using (var writer = new StreamWriter(fs, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)))
        {
            await writer.WriteAsync(json);
            await writer.FlushAsync();
            fs.Flush(flushToDisk: true);
        }

        if (File.Exists(settingsPath))
        {
            File.Replace(tempFile, settingsPath, backupFile, ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(tempFile, settingsPath, overwrite: true);
        }
    }

    public static (WallpaperPersistentSettings Settings, string? RecoveryNotice) LoadWithRecovery(
        string settingsPath,
        Action<string>? warn = null
    )
    {
        var backupFile = settingsPath + ".bak";

        if (File.Exists(settingsPath))
        {
            if (TryLoad(settingsPath, out var loaded, out var error))
            {
                return (loaded!, null);
            }

            warn?.Invoke($"Wallpaper settings file is unreadable or corrupt ({error}).");
            PreserveCorruptFile(settingsPath, warn);

            if (TryLoad(backupFile, out var backup, out _))
            {
                try
                {
                    File.Copy(backupFile, settingsPath, overwrite: true);
                }
                catch { }
                return (backup!, "Your wallpaper settings file was damaged and has been restored from backup.");
            }

            return (
                new WallpaperPersistentSettings(),
                "Your wallpaper settings file could not be read and was reset to defaults. The damaged file was saved as a .corrupt backup."
            );
        }

        if (TryLoad(backupFile, out var restoredFromBackup, out _))
        {
            try
            {
                File.Copy(backupFile, settingsPath, overwrite: true);
            }
            catch { }
            return (restoredFromBackup!, "Your wallpaper settings were restored from backup.");
        }

        return (new WallpaperPersistentSettings(), null);
    }

    private static bool TryLoad(string path, out WallpaperPersistentSettings? settings, out string? error)
    {
        settings = null;
        error = null;

        if (!File.Exists(path))
        {
            error = "file not found";
            return false;
        }

        try
        {
            var info = new FileInfo(path);
            if (info.Length == 0)
            {
                error = "empty file";
                return false;
            }

            var json = File.ReadAllText(path);
            if (string.IsNullOrWhiteSpace(json))
            {
                error = "whitespace-only file";
                return false;
            }

            settings = JsonSerializer.Deserialize<WallpaperPersistentSettings>(json);
            if (settings == null)
            {
                error = "null JSON root";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.GetType().Name;
            return false;
        }
    }

    private static void PreserveCorruptFile(string settingsPath, Action<string>? warn)
    {
        try
        {
            var timestamp = DateTime.UtcNow.ToString("yyyyMMdd-HHmmssfff");
            var corruptPath = $"{settingsPath}.corrupt-{timestamp}";
            if (File.Exists(corruptPath))
            {
                corruptPath = $"{settingsPath}.corrupt-{timestamp}-{Guid.NewGuid():N}";
            }
            File.Move(settingsPath, corruptPath, overwrite: false);
        }
        catch (Exception ex)
        {
            warn?.Invoke($"Could not archive corrupt wallpaper settings file: {ex.Message}");
        }
    }
}
