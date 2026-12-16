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

    public static readonly ThemeTokens MidnightBase = new(
        Surface0: "#0F1218",
        Surface1: "#171B24",
        Surface2: "#212734",
        Border: "#2A3140",
        TextPrimary: "#E6EAF2",
        TextSecondary: "#9BA4B5",
        TextDisabled: "#707888",
        Accent: "#8AB4FF",
        AccentHover: "#A3C4FF",
        AccentPressed: "#6E9DF5",
        OnAccent: "#0B1B36",
        Success: "#7FD99F",
        Warning: "#FFB951",
        Danger: "#FF897D",
        FocusRing: "#8AB4FF",
        SecondaryContainer: "#25344E",
        OnSecondaryContainer: "#DCE8FF"
    );

    public static readonly ThemeTokens ForestBase = new(
        Surface0: "#0F1411",
        Surface1: "#171E19",
        Surface2: "#212B24",
        Border: "#2A372E",
        TextPrimary: "#E5EBE6",
        TextSecondary: "#9AA89D",
        TextDisabled: "#6F7C72",
        Accent: "#9BD6A8",
        AccentHover: "#B0E0BA",
        AccentPressed: "#7EC48E",
        OnAccent: "#0E2B17",
        Success: "#9BD6A8",
        Warning: "#F4C26B",
        Danger: "#FF897D",
        FocusRing: "#9BD6A8",
        SecondaryContainer: "#253A2B",
        OnSecondaryContainer: "#DCF2E1"
    );

    public static readonly ThemeTokens MonoBase = new(
        Surface0: "#0E0E0E",
        Surface1: "#181818",
        Surface2: "#232323",
        Border: "#303030",
        TextPrimary: "#EDEDED",
        TextSecondary: "#A3A3A3",
        TextDisabled: "#737373",
        Accent: "#FFFFFF",
        AccentHover: "#E2E2E2",
        AccentPressed: "#C8C8C8",
        OnAccent: "#0E0E0E",
        Success: "#8EDB9E",
        Warning: "#F5C065",
        Danger: "#F28B82",
        FocusRing: "#FFFFFF",
        SecondaryContainer: "#2E2E2E",
        OnSecondaryContainer: "#F5F5F5"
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

    public static ThemeTokens Resolve(AppThemeId themeId, bool systemIsLight, string? accentId, string? customAccentHex = null)
    {
        var effective = themeId switch
        {
            AppThemeId.Paper => AppThemeId.Paper,
            AppThemeId.Ember => AppThemeId.Ember,
            AppThemeId.Midnight => AppThemeId.Midnight,
            AppThemeId.Forest => AppThemeId.Forest,
            AppThemeId.Mono => AppThemeId.Mono,
            AppThemeId.HighContrast => AppThemeId.Ember,
            _ => systemIsLight ? AppThemeId.Paper : AppThemeId.Ember,
        };

        var isLight = effective == AppThemeId.Paper;
        var baseTokens = effective switch
        {
            AppThemeId.Paper => PaperBase,
            AppThemeId.Midnight => MidnightBase,
            AppThemeId.Forest => ForestBase,
            AppThemeId.Mono => MonoBase,
            _ => EmberBase,
        };

        if (!string.IsNullOrWhiteSpace(customAccentHex))
        {
            var adjusted = EnsureAccessibleAccent(customAccentHex, baseTokens, isLight);
            return ApplyAccentHex(baseTokens, adjusted, isLight);
        }

        var swatch = AccentSwatches.FirstOrDefault(s => string.Equals(s.Id, accentId, StringComparison.OrdinalIgnoreCase));
        if (swatch is null || string.Equals(swatch.Id, "coral", StringComparison.OrdinalIgnoreCase))
        {
            return baseTokens;
        }

        var accent = isLight ? swatch.LightAccent : swatch.DarkAccent;
        return ApplyAccentHex(baseTokens, accent, isLight);
    }

    public static string EnsureAccessibleAccent(string candidateHex, ThemeTokens baseTokens, bool isLight)
    {
        var current = candidateHex;
        for (var i = 0; i < 16; i++)
        {
            var onAccent = WcagContrast.ChooseOnAccent(current);
            var onAccentOk = WcagContrast.ContrastRatio(onAccent, current) >= 4.5;
            var s0Ok = WcagContrast.ContrastRatio(current, baseTokens.Surface0) >= 3.0;
            var s1Ok = WcagContrast.ContrastRatio(current, baseTokens.Surface1) >= 3.0;
            if (onAccentOk && s0Ok && s1Ok)
            {
                return current;
            }

            current = WcagContrast.ShiftLightness(current, isLight ? -0.12 : 0.12);
        }

        return baseTokens.Accent;
    }

    private static ThemeTokens ApplyAccentHex(ThemeTokens baseTokens, string accent, bool isLight)
    {
        var hover = isLight ? WcagContrast.ShiftLightness(accent, -0.10) : WcagContrast.ShiftLightness(accent, 0.14);
        var pressed = isLight ? WcagContrast.ShiftLightness(accent, -0.20) : WcagContrast.ShiftLightness(accent, -0.12);
        var onAccent = WcagContrast.ChooseOnAccent(accent);
        var secondaryContainer = WcagContrast.BlendHex(accent, baseTokens.Surface1, isLight ? 0.18 : 0.22);

        return baseTokens with
        {
            Accent = accent,
            AccentHover = hover,
            AccentPressed = pressed,
            OnAccent = onAccent,
            FocusRing = accent,
            SecondaryContainer = secondaryContainer,
            OnSecondaryContainer = baseTokens.TextPrimary,
        };
    }
}
