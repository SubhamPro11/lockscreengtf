# Adding a Theme to LockscreenGif

1. Add the new theme key and its 17 semantic color tokens to `tokens/tokens.json` (`Surface0`, `Surface1`, `Surface2`, `Border`, `TextPrimary`, `TextSecondary`, `TextDisabled`, `Accent`, `AccentHover`, `AccentPressed`, `OnAccent`, `Success`, `Warning`, `Danger`, `FocusRing`, `SecondaryContainer`, `OnSecondaryContainer`).
2. Add the enum value to `AppThemeId` in `LockscreenGif.Core/Features/Theme/ThemeModels.cs`.
3. Add the matching `ThemeTokens` entry and case in `ThemePaletteCatalog.cs`.
4. Add the theme card entry in `SettingsPage.xaml.cs` (`BuildThemeCards`) and `CommandPaletteDialog.cs`.
5. Run `pwsh -NoProfile -File tools/generate-tokens.ps1` to regenerate `tokens/generated/tokens.css` and `tokens/generated/Tokens.xaml`.
6. Run `dotnet run --project Tests/ThemeDesign.Tests/ThemeDesign.Tests.csproj` to verify WCAG 2.1 contrast (`>= 4.5:1` body text & `OnAccent`, `>= 3.0:1` accent UI contrast) and token synchronization.
