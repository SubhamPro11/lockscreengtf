using System;
using System.IO;
using System.Text;

namespace LockscreenGif.Features.DesktopWallpaper.Services.Performance;

/// <summary>
/// Rotating 1 MB timeline log for Desktop Wallpaper power, session, display,
/// player lifecycle, attach, and recovery events. Never logs personal data or file paths.
/// </summary>
public static class WallpaperPowerTimelineLog
{
    private const long MaxFileBytes = 1024 * 1024;
    private static readonly object _gate = new();

    public static string LogDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LockscreenGif", "wallpaper-logs");

    public static string LogFilePath { get; } = Path.Combine(LogDirectory, "power-timeline.log");
    public static string BackupFilePath { get; } = Path.Combine(LogDirectory, "power-timeline.log.1");

    public static void Write(string category, string message)
    {
        try
        {
            var line =
                $"{DateTimeOffset.Now:yyyy-MM-dd HH:mm:ss.fff zzz} [{Environment.ProcessId}] [{category}] {message}{Environment.NewLine}";
            lock (_gate)
            {
                Directory.CreateDirectory(LogDirectory);
                RotateIfNeeded();
                File.AppendAllText(LogFilePath, line, Encoding.UTF8);
            }
        }
        catch
        {
            // Never let logging break wallpaper playback.
        }
    }

    private static void RotateIfNeeded()
    {
        if (!File.Exists(LogFilePath))
        {
            return;
        }

        var info = new FileInfo(LogFilePath);
        if (info.Length < MaxFileBytes)
        {
            return;
        }

        if (File.Exists(BackupFilePath))
        {
            File.Delete(BackupFilePath);
        }

        File.Move(LogFilePath, BackupFilePath);
    }
}
