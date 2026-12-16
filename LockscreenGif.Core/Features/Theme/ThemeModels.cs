namespace LockscreenGif.Core.Features.Theme;

public enum AppThemeId
{
    System = 0,
    Ember = 1,
    Paper = 2,
    Midnight = 3,
    Forest = 4,
    Mono = 5,
    HighContrast = 6,
}

public enum AppDensity
{
    Comfortable = 0,
    Compact = 1,
}

public enum AppOverrideMode
{
    System = 0,
    Enabled = 1,
    Disabled = 2,
}

public sealed record ThemeTokens(
    string Surface0,
    string Surface1,
    string Surface2,
    string Border,
    string TextPrimary,
    string TextSecondary,
    string TextDisabled,
    string Accent,
    string AccentHover,
    string AccentPressed,
    string OnAccent,
    string Success,
    string Warning,
    string Danger,
    string FocusRing,
    string SecondaryContainer,
    string OnSecondaryContainer
);

public sealed record AccentSwatch(string Id, string DisplayName, string DarkAccent, string LightAccent);

public sealed record ThemeSettings
{
    public int SchemaVersion { get; init; } = 1;
    public AppThemeId Theme { get; init; } = AppThemeId.System;
    public string AccentId { get; init; } = "coral";
    public AppDensity Density { get; init; } = AppDensity.Comfortable;
    public AppOverrideMode ReduceTransparency { get; init; } = AppOverrideMode.System;
    public AppOverrideMode ReduceMotion { get; init; } = AppOverrideMode.System;
    public bool AccentFromMedia { get; init; }
    public string? CustomAccentHex { get; init; }
}
