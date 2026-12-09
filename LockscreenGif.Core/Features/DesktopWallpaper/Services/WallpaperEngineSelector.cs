using LockscreenGif.Features.DesktopWallpaper.Models;

namespace LockscreenGif.Features.DesktopWallpaper.Services;

public enum WallpaperEngineKind
{
    Mpv,
    WebView,
    Image,
    Application,
}

public static class WallpaperEngineSelector
{
    public static WallpaperEngineKind SelectEngine(WallpaperType type, bool preferMpvForVideos, bool isMpvAvailable)
    {
        return type switch
        {
            WallpaperType.Video => preferMpvForVideos && isMpvAvailable ? WallpaperEngineKind.Mpv : WallpaperEngineKind.WebView,
            WallpaperType.Web => WallpaperEngineKind.WebView,
            WallpaperType.Image => WallpaperEngineKind.Image,
            WallpaperType.Application => WallpaperEngineKind.Application,
            _ => WallpaperEngineKind.WebView,
        };
    }
}
