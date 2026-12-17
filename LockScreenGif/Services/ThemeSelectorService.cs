using System.IO;
using LockscreenGif.Contracts.Services;
using LockscreenGif.Core.Features.Theme;
using LockscreenGif.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace LockscreenGif.Services;

public class ThemeSelectorService : IThemeSelectorService
{
    private static readonly string AppDataDir = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        "LockscreenGif"
    );

    private readonly ThemeSettingsStore _store = new(AppDataDir);
    private readonly UISettings _uiSettings = new();

    public ElementTheme Theme { get; private set; } = ElementTheme.Default;

    public ThemeSettings Settings { get; private set; } = new();

    public ThemeTokens CurrentTokens { get; private set; } = ThemePaletteCatalog.EmberBase;

    public event EventHandler? AppearanceChanged;

    public Task InitializeAsync()
    {
        Settings = _store.Load();
        SyncEffectiveElementTheme();
        return Task.CompletedTask;
    }

    public async Task SetThemeAsync(ElementTheme theme)
    {
        var mapped = theme switch
        {
            ElementTheme.Light => AppThemeId.Paper,
            ElementTheme.Dark => AppThemeId.Ember,
            _ => AppThemeId.System,
        };

        await ApplyAppearanceAsync(Settings with { Theme = mapped });
    }

    public Task ApplyAppearanceAsync(ThemeSettings settings)
    {
        Settings = settings;
        SyncEffectiveElementTheme();
        _store.Save(Settings);
        return SetRequestedThemeAsync();
    }

    public Task RefreshSystemThemeAsync()
    {
        SyncEffectiveElementTheme();
        return SetRequestedThemeAsync();
    }

    public Task SetRequestedThemeAsync()
    {
        var isSystemLight = IsSystemLight();
        CurrentTokens = ThemePaletteCatalog.Resolve(
            Settings.Theme,
            isSystemLight,
            Settings.AccentId,
            Settings.AccentFromMedia ? Settings.CustomAccentHex : null
        );

        GlassFallbackManager.SetReduceTransparencyOverride(Settings.ReduceTransparency);
        MotionHelper.SetReduceMotionOverride(Settings.ReduceMotion);

        if (Application.Current?.Resources is { } resources)
        {
            ApplyTokenResources(resources, CurrentTokens, Settings.Density);
        }

        if (App.MainWindow?.Content is FrameworkElement rootElement)
        {
            rootElement.RequestedTheme = Theme;
            TitleBarHelper.UpdateTitleBar(Theme, CurrentTokens);
        }

        if (App.MainWindow is MainWindow mainWin)
        {
            mainWin.RefreshBackdrop();
        }
        AppearanceChanged?.Invoke(this, EventArgs.Empty);
        return Task.CompletedTask;
    }

    private void SyncEffectiveElementTheme()
    {
        Theme = Settings.Theme switch
        {
            AppThemeId.Paper => ElementTheme.Light,
            AppThemeId.Ember => ElementTheme.Dark,
            AppThemeId.HighContrast => ElementTheme.Default,
            _ => ElementTheme.Default,
        };
    }

    private bool IsSystemLight()
    {
        try
        {
            var bg = _uiSettings.GetColorValue(UIColorType.Background);
            return bg.R > 128 && bg.G > 128 && bg.B > 128;
        }
        catch
        {
            return Application.Current?.RequestedTheme == ApplicationTheme.Light;
        }
    }

    private static void ApplyTokenResources(ResourceDictionary resources, ThemeTokens tokens, AppDensity density)
    {
        var surface0 = ParseColor(tokens.Surface0);
        var surface1 = ParseColor(tokens.Surface1);
        var surface2 = ParseColor(tokens.Surface2);
        var border = ParseColor(tokens.Border);
        var textPrimary = ParseColor(tokens.TextPrimary);
        var textSecondary = ParseColor(tokens.TextSecondary);
        var textDisabled = ParseColor(tokens.TextDisabled);
        var accent = ParseColor(tokens.Accent);
        var accentHover = ParseColor(tokens.AccentHover);
        var accentPressed = ParseColor(tokens.AccentPressed);
        var onAccent = ParseColor(tokens.OnAccent);
        var success = ParseColor(tokens.Success);
        var warning = ParseColor(tokens.Warning);
        var danger = ParseColor(tokens.Danger);
        var focusRing = ParseColor(tokens.FocusRing);
        var secondaryContainer = ParseColor(tokens.SecondaryContainer);
        var onSecondaryContainer = ParseColor(tokens.OnSecondaryContainer);

        SetBrush(resources, "Surface0Brush", surface0);
        SetBrush(resources, "Surface1Brush", surface1);
        SetBrush(resources, "Surface2Brush", surface2);
        SetBrush(resources, "BorderBrushToken", border);
        SetBrush(resources, "TextPrimaryBrush", textPrimary);
        SetBrush(resources, "TextSecondaryBrush", textSecondary);
        SetBrush(resources, "TextDisabledBrush", textDisabled);
        SetBrush(resources, "AccentBrush", accent);
        SetBrush(resources, "AccentHoverBrush", accentHover);
        SetBrush(resources, "AccentPressedBrush", accentPressed);
        SetBrush(resources, "OnAccentBrush", onAccent);
        SetBrush(resources, "SuccessBrush", success);
        SetBrush(resources, "WarningBrush", warning);
        SetBrush(resources, "DangerBrush", danger);
        SetBrush(resources, "FocusRingBrush", focusRing);
        SetBrush(resources, "SecondaryContainerBrush", secondaryContainer);
        SetBrush(resources, "OnSecondaryContainerBrush", onSecondaryContainer);

        SetBrush(resources, "GlassBtnPrimaryBgBrush", accent);
        SetBrush(resources, "GlassBtnPrimaryHoverBgBrush", accentHover);
        SetBrush(resources, "GlassBtnPrimaryPressedBgBrush", accentPressed);
        SetBrush(resources, "GlassBtnPrimaryFgBrush", onAccent);
        SetBrush(resources, "GlassBtnSecondaryBgBrush", secondaryContainer);
        SetBrush(resources, "GlassBtnSecondaryHoverBgBrush", surface2);
        SetBrush(resources, "GlassBtnSecondaryPressedBgBrush", border);
        SetBrush(resources, "GlassBtnSecondaryFgBrush", onSecondaryContainer);
        SetBrush(resources, "GlassBtnSecondaryBorderBrush", Color.FromArgb(0x38, accent.R, accent.G, accent.B));
        SetBrush(resources, "GlassBtnSecondaryHoverBorderBrush", Color.FromArgb(0x70, accent.R, accent.G, accent.B));

        SetBrush(resources, "NavigationViewSelectionIndicatorForeground", accent);
        SetBrush(resources, "GlassBaseBrush", surface0);
        SetBrush(resources, "GlassRaisedBrush", surface1);
        SetBrush(resources, "GlassSubtleBrush", surface2);
        SetBrush(resources, "GlassHairlineBrush", border);
        SetBrush(resources, "GlassStageSurfaceBrush", surface0);
        SetBrush(resources, "GlassTrayFillBrush", surface1);
        SetBrush(resources, "GlassTrayBorderBrush", border);
        SetBrush(resources, "GlassPrimaryBrush", accent);
        SetBrush(resources, "GlassOnPrimaryBrush", onAccent);
        SetBrush(resources, "GlassSecondaryContainerBrush", secondaryContainer);
        SetBrush(resources, "GlassOnSecondaryContainerBrush", onSecondaryContainer);
        SetBrush(resources, "GlassOutlineVariantBrush", border);
        SetBrush(resources, "GlassSurfaceBaseBrush", surface0);
        SetBrush(resources, "GlassSurfaceElevatedBrush", surface1);
        SetBrush(resources, "GlassSurfaceSubtleBrush", surface2);
        SetBrush(resources, "GlassSurfaceSolidFallbackBrush", surface1);
        SetBrush(resources, "GlassBorderRimBrush", border);
        SetBrush(resources, "GlassBorderSolidFallbackBrush", border);
        SetBrush(resources, "GlassBorderAccentBrush", accent);
        SetBrush(resources, "GlassBorderSubtleBrush", border);
        SetBrush(resources, "GlassTextPrimaryBrush", textPrimary);
        SetBrush(resources, "GlassTextSecondaryBrush", textSecondary);
        SetBrush(resources, "GlassTextTertiaryBrush", textDisabled);
        SetBrush(resources, "GlassTextMonospaceBrush", textSecondary);
        SetBrush(resources, "GlassEmberBrush", accent);
        SetBrush(resources, "GlassEmberHoverBrush", accentHover);
        SetBrush(resources, "GlassEmberPressedBrush", accentPressed);
        SetBrush(resources, "GlassStatusSuccessBrush", success);
        SetBrush(resources, "StatusSuccessIconBrush", success);
        SetBrush(resources, "GlassStatusWarningBrush", warning);
        SetBrush(resources, "GlassStatusAlertBrush", danger);
        SetBrush(resources, "GlassDestructiveButtonBrush", danger);
        SetBrush(resources, "ControlBorderBrush", border);
        SetBrush(resources, "NavSelectedBackground", secondaryContainer);
        SetBrush(resources, "NavSelectedForeground", onSecondaryContainer);
        SetBrush(resources, "NavInactiveForeground", textSecondary);
        SetBrush(resources, "StepUpcomingForeground", textDisabled);
        SetBrush(resources, "GlassAccentBrassBrush", accent);
        SetBrush(resources, "GlassAccentBrassHoverBrush", accentHover);
        SetBrush(resources, "GlassAccentBrassPressedBrush", accentPressed);
        SetBrush(resources, "InstrumentBackgroundBrush", surface0);
        SetBrush(resources, "InstrumentSurfaceBrush", surface1);
        SetBrush(resources, "InstrumentBorderBrush", border);
        SetBrush(resources, "InstrumentTextPrimaryBrush", textPrimary);
        SetBrush(resources, "InstrumentTextMutedBrush", textSecondary);
        SetBrush(resources, "InstrumentAccentBrassBrush", accent);
        SetBrush(resources, "InstrumentGaugeGreenBrush", success);
        SetBrush(resources, "InstrumentAlertRedBrush", danger);
        SetBrush(resources, "ToggleSwitchFillOn", accent);
        SetBrush(resources, "ToggleSwitchFillOnPointerOver", accentHover);
        SetBrush(resources, "ToggleSwitchFillOnPressed", accentPressed);
        SetBrush(resources, "SliderTrackValueFill", accent);
        SetBrush(resources, "SliderTrackValueFillPointerOver", accentHover);
        SetBrush(resources, "ProgressBarForeground", accent);
        SetBrush(resources, "FocusVisualPrimaryBrush", focusRing);
        SetBrush(resources, "FocusVisualSecondaryBrush", surface0);
        SetBrush(resources, "GlassSolidSurfaceBrush", surface1);
        SetBrush(resources, "GlassSolidBorderBrush", border);
        SetBrush(resources, "GlassBackdropBrush", surface1);
        SetBrush(resources, "ContentDialogBackground", surface1);
        SetBrush(resources, "ContentDialogBorderBrush", border);
        SetBrush(resources, "FlyoutPresenterBackground", surface1);
        SetBrush(resources, "FlyoutPresenterBorderBrush", border);
        SetBrush(resources, "MenuFlyoutPresenterBackground", surface1);
        SetBrush(resources, "MenuFlyoutPresenterBorderBrush", border);
        SetBrush(resources, "ToolTipBackground", surface2);
        SetBrush(resources, "ToolTipBorderBrush", border);
        SetBrush(resources, "ToolTipForeground", textPrimary);
        SetBrush(resources, "ComboBoxDropDownBackground", surface1);
        SetBrush(resources, "ComboBoxItemBackgroundSelected", secondaryContainer);
        SetBrush(resources, "ComboBoxItemForeground", textPrimary);
        SetBrush(resources, "ComboBoxItemForegroundPointerOver", textPrimary);
        SetBrush(resources, "ComboBoxItemForegroundSelected", onSecondaryContainer);

        // Density tokens
        if (density == AppDensity.Compact)
        {
            resources["DensityCardPadding"] = new Thickness(12);
            resources["DensityRowMinHeight"] = 40.0;
            resources["DensitySectionSpacing"] = 12.0;
            resources["RailItemHeight"] = 36.0;
            resources["RailItemGap"] = 2.0;
            resources["RailItemMargin"] = new Thickness(8, 1, 8, 1);
            resources["NavigationViewItemOnLeftMinHeight"] = 36.0;
        }
        else
        {
            resources["DensityCardPadding"] = new Thickness(16);
            resources["DensityRowMinHeight"] = 48.0;
            resources["DensitySectionSpacing"] = 16.0;
            resources["RailItemHeight"] = 44.0;
            resources["RailItemGap"] = 4.0;
            resources["RailItemMargin"] = new Thickness(8, 2, 8, 2);
            resources["NavigationViewItemOnLeftMinHeight"] = 44.0;
        }
    }

    private static void SetBrush(ResourceDictionary resources, string key, Color color)
    {
        if (resources.TryGetValue(key, out var existing) && existing is SolidColorBrush brush)
        {
            brush.Color = color;
        }
        else
        {
            resources[key] = new SolidColorBrush(color);
        }
    }

    internal static Color ParseColor(string hex)
    {
        var (r, g, b) = WcagContrast.ParseHex(hex);
        return Color.FromArgb(255, r, g, b);
    }
}
