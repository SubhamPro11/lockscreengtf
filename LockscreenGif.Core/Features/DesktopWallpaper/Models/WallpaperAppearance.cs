using System.Globalization;

namespace LockscreenGif.Features.DesktopWallpaper.Models;

/// <summary>
/// Per-wallpaper live visual appearance settings.
/// </summary>
public sealed record WallpaperAppearance(
    double DimPercent = 0.0,
    double SaturationPercent = 100.0,
    double Speed = 1.0,
    double FocusX = 0.5,
    double FocusY = 0.5
)
{
    public const double MinDimPercent = 0.0;
    public const double MaxDimPercent = 70.0;
    public const double MinSaturationPercent = 0.0;
    public const double MaxSaturationPercent = 200.0;
    public const double MinSpeed = 0.25;
    public const double MaxSpeed = 2.0;

    public static WallpaperAppearance Default { get; } = new();

    public WallpaperAppearance Clamped() =>
        new(
            DimPercent: Math.Clamp(double.IsFinite(DimPercent) ? DimPercent : 0.0, MinDimPercent, MaxDimPercent),
            SaturationPercent: Math.Clamp(
                double.IsFinite(SaturationPercent) ? SaturationPercent : 100.0,
                MinSaturationPercent,
                MaxSaturationPercent
            ),
            Speed: Math.Clamp(double.IsFinite(Speed) ? Speed : 1.0, MinSpeed, MaxSpeed),
            FocusX: Math.Clamp(double.IsFinite(FocusX) ? FocusX : 0.5, 0.0, 1.0),
            FocusY: Math.Clamp(double.IsFinite(FocusY) ? FocusY : 0.5, 0.0, 1.0)
        );

    public bool IsNeutral =>
        Math.Abs(DimPercent) < 0.01
        && Math.Abs(SaturationPercent - 100.0) < 0.5
        && Math.Abs(Speed - 1.0) < 0.01
        && Math.Abs(FocusX - 0.5) < 0.005
        && Math.Abs(FocusY - 0.5) < 0.005;

    public bool UsesColorFilter => DimPercent > 0.5 || Math.Abs(SaturationPercent - 100.0) > 1.0;

    public double ToMpvBrightness() => Math.Clamp(-DimPercent, -MaxDimPercent, 0.0);

    public double ToMpvSaturation() => Math.Clamp(SaturationPercent - 100.0, -100.0, 100.0);

    public double ToMpvPanX() => Math.Clamp(0.5 - FocusX, -0.5, 0.5);

    public double ToMpvPanY() => Math.Clamp(0.5 - FocusY, -0.5, 0.5);

    public string ToWebViewFilterCss()
    {
        if (!UsesColorFilter)
        {
            return "none";
        }

        var brightness = Math.Clamp(1.0 - (DimPercent / 100.0), 0.30, 1.0);
        var saturate = Math.Clamp(SaturationPercent / 100.0, 0.0, 2.0);
        return string.Format(CultureInfo.InvariantCulture, "brightness({0:F2}) saturate({1:F2})", brightness, saturate);
    }

    public string ToWebViewObjectPositionCss()
    {
        var x = Math.Clamp(FocusX * 100.0, 0.0, 100.0);
        var y = Math.Clamp(FocusY * 100.0, 0.0, 100.0);
        return string.Format(CultureInfo.InvariantCulture, "{0:F1}% {1:F1}%", x, y);
    }
}
