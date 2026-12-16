namespace LockscreenGif.Core.Features.Theme;

public static class ThemePaletteCatalog
{
    public static readonly ThemeTokens EmberBase = new(
        Surface0: "#12110F",
        Surface1: "#1C1A16",
        Surface2: "#26231E",
        Border: "#2D2B26",
        TextPrimary: "#EFEAE0",
        TextSecondary: "#A8A49C",
        TextDisabled: "#757169",
        Accent: "#FFA79B",
        AccentHover: "#FFB8AE",
        AccentPressed: "#FF8C7C",
        OnAccent: "#561E18",
        Success: "#7FD99F",
        Warning: "#FFB951",
        Danger: "#FF897D",
        FocusRing: "#FFA79B",
        SecondaryContainer: "#442C28",
        OnSecondaryContainer: "#FFE4DF"
    );

    public static readonly ThemeTokens PaperBase = new(
        Surface0: "#EFEAE0",
        Surface1: "#E6E0D2",
        Surface2: "#DDD6C7",
        Border: "#CFC8B8",
        TextPrimary: "#1B1A17",
        TextSecondary: "#5A5750",
        TextDisabled: "#7A766E",
        Accent: "#C93D1A",
        AccentHover: "#B23516",
        AccentPressed: "#992D12",
        OnAccent: "#FFFFFF",
        Success: "#1B7A43",
        Warning: "#9C5B00",
        Danger: "#B3261E",
        FocusRing: "#C93D1A",
        SecondaryContainer: "#E4CBC3",
        OnSecondaryContainer: "#3D1810"
    );

    public static readonly IReadOnlyList<AccentSwatch> AccentSwatches =
    [
        new("coral", "Coral", "#FFA79B", "#C93D1A"),
        new("amber", "Amber", "#F4B860", "#9E5B00"),
        new("sage", "Sage", "#9BD6A8", "#1F6F3D"),
        new("teal", "Teal", "#7ED4C8", "#0E6B63"),
        new("sky", "Sky", "#8AB4FF", "#1E5BB8"),
        new("indigo", "Indigo", "#AEB8FF", "#3B47B8"),
        new("plum", "Plum", "#DDA7F2", "#7C2D96"),
        new("stone", "Stone", "#D6D1C7", "#4D4A43"),
    ];

    public static ThemeTokens Resolve(AppThemeId themeId, bool systemIsLight, string? accentId)
    {
        var effective = themeId switch
        {
            AppThemeId.Paper => AppThemeId.Paper,
            AppThemeId.Ember => AppThemeId.Ember,
            AppThemeId.HighContrast => AppThemeId.Ember,
            _ => systemIsLight ? AppThemeId.Paper : AppThemeId.Ember,
        };

        var isLight = effective == AppThemeId.Paper;
        var baseTokens = isLight ? PaperBase : EmberBase;

        var swatch = AccentSwatches.FirstOrDefault(s => string.Equals(s.Id, accentId, StringComparison.OrdinalIgnoreCase));
        if (swatch is null || string.Equals(swatch.Id, "coral", StringComparison.OrdinalIgnoreCase))
        {
            return baseTokens;
        }

        var accent = isLight ? swatch.LightAccent : swatch.DarkAccent;
        var hover = isLight ? WcagContrast.ShiftLightness(accent, -0.10) : WcagContrast.ShiftLightness(accent, 0.14);
        var pressed = isLight ? WcagContrast.ShiftLightness(accent, -0.20) : WcagContrast.ShiftLightness(accent, -0.12);
        var onAccent = WcagContrast.ChooseOnAccent(accent);
        var secondaryContainer = WcagContrast.BlendHex(accent, baseTokens.Surface1, isLight ? 0.18 : 0.22);
        var onSecondaryContainer = isLight ? baseTokens.TextPrimary : baseTokens.TextPrimary;

        return baseTokens with
        {
            Accent = accent,
            AccentHover = hover,
            AccentPressed = pressed,
            OnAccent = onAccent,
            FocusRing = accent,
            SecondaryContainer = secondaryContainer,
            OnSecondaryContainer = onSecondaryContainer,
        };
    }
}
