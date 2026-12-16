using LockscreenGif.Core.Features.Theme;
using Microsoft.UI.Xaml;

namespace LockscreenGif.Contracts.Services;

public interface IThemeSelectorService
{
    ElementTheme Theme { get; }

    ThemeSettings Settings { get; }

    ThemeTokens CurrentTokens { get; }

    event EventHandler? AppearanceChanged;

    Task InitializeAsync();

    Task SetThemeAsync(ElementTheme theme);

    Task SetRequestedThemeAsync();

    Task ApplyAppearanceAsync(ThemeSettings settings);

    Task RefreshSystemThemeAsync();
}
