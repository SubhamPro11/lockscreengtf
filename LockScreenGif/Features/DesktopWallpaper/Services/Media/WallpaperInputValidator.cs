using System;
using System.IO;
using LockscreenGif.Features.DesktopWallpaper.Models;

namespace LockscreenGif.Features.DesktopWallpaper.Services.Media;

/// <summary>
/// Validates local media inputs before playback (existence, non-zero size, readability)
/// and maps runtime I/O/playback exceptions to friendly user messages.
/// </summary>
internal static class WallpaperInputValidator
{
    public static bool ValidateMediaSource(string sourcePathOrUrl, WallpaperType type, out string? friendlyError)
    {
        friendlyError = null;
        if (string.IsNullOrWhiteSpace(sourcePathOrUrl))
        {
            friendlyError = "Choose or drag a video, GIF, or web wallpaper first.";
            return false;
        }

        if (type == WallpaperType.Web || sourcePathOrUrl.StartsWith("http", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        try
        {
            if (!File.Exists(sourcePathOrUrl))
            {
                friendlyError =
                    "The selected wallpaper file could not be found. It may have been moved, deleted, or on a disconnected drive. Click Choose another file or Retry.";
                return false;
            }

            var info = new FileInfo(sourcePathOrUrl);
            if (info.Length == 0)
            {
                friendlyError = "The selected wallpaper file is empty (0 bytes). Choose another file.";
                return false;
            }

            using var stream = new FileStream(sourcePathOrUrl, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            friendlyError = "Permission was denied when reading the wallpaper file. Choose another file or check permissions.";
            return false;
        }
        catch (IOException)
        {
            friendlyError = "The wallpaper file is currently in use or unreadable. Close the program using it and click Retry.";
            return false;
        }
        catch (Exception)
        {
            friendlyError = "Could not open the selected wallpaper file. Choose another file.";
            return false;
        }
    }

    public static string MapRuntimeExceptionToFriendlyMessage(Exception ex)
    {
        return ex switch
        {
            FileNotFoundException or DirectoryNotFoundException =>
                "The wallpaper file could not be found. It may have been moved, deleted, or disconnected.",
            UnauthorizedAccessException => "Access to the wallpaper file was denied. Check file permissions or choose another file.",
            IOException => "The wallpaper file could not be read because it is in use or the drive is unavailable.",
            _ => "Could not start or stop the wallpaper playback engine. Please try again.",
        };
    }
}
