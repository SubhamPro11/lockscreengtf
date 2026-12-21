using System.Runtime.InteropServices;
using LockscreenGif.Core.Features.Theme;
using LockscreenGif.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
using Windows.UI.ViewManagement;

namespace LockscreenGif.Helpers;

internal class TitleBarHelper
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 = 19;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;

    public static void ApplyImmersiveDarkMode(IntPtr hwnd, bool isDark)
    {
        if (hwnd == IntPtr.Zero)
        {
            return;
        }

        try
        {
            int darkMode = isDark ? 1 : 0;
            int hr = DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, ref darkMode, sizeof(int));
            if (hr != 0)
            {
                DwmSetWindowAttribute(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1, ref darkMode, sizeof(int));
            }
        }
        catch { }
    }

    public static void UpdateTitleBar(ElementTheme theme, ThemeTokens? tokens = null)
    {
        if (App.MainWindow is null || !App.MainWindow.ExtendsContentIntoTitleBar)
        {
            return;
        }

        var effectiveTheme = theme;
        if (effectiveTheme == ElementTheme.Default)
        {
            try
            {
                var bg = new UISettings().GetColorValue(UIColorType.Background);
                effectiveTheme = bg.R > 128 && bg.G > 128 && bg.B > 128 ? ElementTheme.Light : ElementTheme.Dark;
            }
            catch
            {
                effectiveTheme = Application.Current.RequestedTheme == ApplicationTheme.Light ? ElementTheme.Light : ElementTheme.Dark;
            }
        }

        var hwnd = WinRT.Interop.WindowNative.GetWindowHandle(App.MainWindow);
        ApplyImmersiveDarkMode(hwnd, effectiveTheme == ElementTheme.Dark);

        var resolved = tokens ?? (effectiveTheme == ElementTheme.Light ? ThemePaletteCatalog.PaperBase : ThemePaletteCatalog.EmberBase);
        var fg = ThemeSelectorService.ParseColor(resolved.TextPrimary);
        var fgDisabled = ThemeSelectorService.ParseColor(resolved.TextDisabled);
        var hoverBg = ThemeSelectorService.ParseColor(resolved.Surface2);
        var pressedBg = ThemeSelectorService.ParseColor(resolved.Border);
        var transparent = Color.FromArgb(0, 0, 0, 0);

        if (Application.Current?.Resources is { } res)
        {
            res["WindowCaptionForeground"] = new SolidColorBrush(fg);
            res["WindowCaptionForegroundDisabled"] = new SolidColorBrush(fgDisabled);
            res["WindowCaptionButtonBackgroundPointerOver"] = new SolidColorBrush(hoverBg);
            res["WindowCaptionButtonBackgroundPressed"] = new SolidColorBrush(pressedBg);
            res["WindowCaptionButtonStrokePointerOver"] = new SolidColorBrush(fg);
            res["WindowCaptionButtonStrokePressed"] = new SolidColorBrush(fg);
        }

        try
        {
            var titleBar = App.MainWindow.AppWindow?.TitleBar;
            if (titleBar is not null)
            {
                titleBar.ButtonBackgroundColor = transparent;
                titleBar.ButtonInactiveBackgroundColor = transparent;
                titleBar.ButtonForegroundColor = fg;
                titleBar.ButtonInactiveForegroundColor = fgDisabled;
                titleBar.ButtonHoverBackgroundColor = hoverBg;
                titleBar.ButtonHoverForegroundColor = fg;
                titleBar.ButtonPressedBackgroundColor = pressedBg;
                titleBar.ButtonPressedForegroundColor = fg;
            }
        }
        catch { }
    }

    public static void ApplySystemThemeToCaptionButtons()
    {
        if (App.MainWindow?.Content is FrameworkElement rootElement)
        {
            UpdateTitleBar(rootElement.RequestedTheme);
        }
    }
}
