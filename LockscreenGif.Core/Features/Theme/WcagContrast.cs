using System.Globalization;

namespace LockscreenGif.Core.Features.Theme;

public static class WcagContrast
{
    public static (byte R, byte G, byte B) ParseHex(string hex)
    {
        if (string.IsNullOrWhiteSpace(hex))
        {
            throw new ArgumentException("Hex color cannot be empty.", nameof(hex));
        }

        var span = hex.AsSpan().Trim();
        if (span[0] == '#')
        {
            span = span[1..];
        }

        if (span.Length == 8)
        {
            span = span[2..];
        }

        if (span.Length != 6)
        {
            throw new FormatException($"Expected 6 or 8 hex digits, got '{hex}'.");
        }

        return (
            byte.Parse(span[..2], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(span[2..4], NumberStyles.HexNumber, CultureInfo.InvariantCulture),
            byte.Parse(span[4..6], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
        );
    }

    public static double RelativeLuminance(string hex)
    {
        var (r8, g8, b8) = ParseHex(hex);
        static double Linearize(byte c)
        {
            var s = c / 255.0;
            return s <= 0.03928 ? s / 12.92 : Math.Pow((s + 0.055) / 1.055, 2.4);
        }

        return 0.2126 * Linearize(r8) + 0.7152 * Linearize(g8) + 0.0722 * Linearize(b8);
    }

    public static double ContrastRatio(string foregroundHex, string backgroundHex)
    {
        var l1 = RelativeLuminance(foregroundHex);
        var l2 = RelativeLuminance(backgroundHex);
        var lighter = Math.Max(l1, l2);
        var darker = Math.Min(l1, l2);
        return (lighter + 0.05) / (darker + 0.05);
    }

    public static string ChooseOnAccent(string accentHex, string darkCandidate = "#12110F", string lightCandidate = "#FFFFFF")
    {
        var darkRatio = ContrastRatio(darkCandidate, accentHex);
        var lightRatio = ContrastRatio(lightCandidate, accentHex);
        return darkRatio >= lightRatio ? darkCandidate : lightCandidate;
    }

    public static string ShiftLightness(string hex, double delta)
    {
        var (r, g, b) = ParseHex(hex);
        static byte Adjust(byte channel, double d)
        {
            if (d >= 0)
            {
                return (byte)Math.Clamp(Math.Round(channel + (255 - channel) * d), 0, 255);
            }

            return (byte)Math.Clamp(Math.Round(channel * (1.0 + d)), 0, 255);
        }

        return $"#{Adjust(r, delta):X2}{Adjust(g, delta):X2}{Adjust(b, delta):X2}";
    }

    public static string BlendHex(string foregroundHex, string backgroundHex, double alpha)
    {
        var (fr, fg, fb) = ParseHex(foregroundHex);
        var (br, bg, bb) = ParseHex(backgroundHex);
        byte Mix(byte f, byte b) => (byte)Math.Clamp(Math.Round(f * alpha + b * (1.0 - alpha)), 0, 255);
        return $"#{Mix(fr, br):X2}{Mix(fg, bg):X2}{Mix(fb, bb):X2}";
    }
}
