using System;
using System.Linq;
using LockscreenGif.Contracts.Services;
using LockscreenGif.Helpers;
using LockscreenGif.Services.Analytics;
using LockscreenGif.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;
using Windows.UI;

namespace LockscreenGif.Views;

public sealed partial class ShellPage : Page
{
    private readonly INavigationService _navigationService;
    private string _activeTabTag = "Lockscreen";
    private int _activeTabIndex;
    private bool _analyticsReady;
    private bool _isAmbientLoaded;

    public Frame NavigationFrame => ContentFrame;

    public ShellPage()
    {
        InitializeComponent();
        _analytics = App.GetService<AnalyticsService>();
        _navigationService = App.GetService<INavigationService>();
        _navigationService.Frame = ContentFrame;

        Loaded += ShellPage_Loaded;
        Unloaded += ShellPage_Unloaded;
        SizeChanged += (_, _) => UpdateCaptionButtonSpacer();
        ActualThemeChanged += ShellPage_ActualThemeChanged;
    }

    private void NavTab_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is string tag)
        {
            NavigateToTab(tag);
        }
    }

    private void NavigateToTab(string tag)
    {
        if (_navigationService is null)
        {
            return;
        }

        var viewModel = tag switch
        {
            "Settings" => typeof(SettingsViewModel),
            "Diagnostics" => typeof(DiagnosticsViewModel),
            "Cloud" => typeof(LockscreenGif.Features.CloudGallery.ViewModels.CloudGalleryViewModel),
            "Wallpaper" => typeof(LockscreenGif.Features.DesktopWallpaper.ViewModels.DesktopWallpaperViewModel),
            _ => typeof(MainViewModel),
        };
        _navigationService.NavigateTo(viewModel.FullName!, clearNavigation: true);
    }

    private void ContentFrame_Navigated(object sender, NavigationEventArgs args)
    {
        if (args.SourcePageType == typeof(SettingsPage))
        {
            AnalyticsNotice.IsOpen = false;
        }

        var nextTag =
            args.SourcePageType == typeof(SettingsPage) ? "Settings"
            : args.SourcePageType == typeof(DiagnosticsPage) ? "Diagnostics"
            : args.SourcePageType == typeof(LockscreenGif.Features.CloudGallery.Views.CloudGalleryPage) ? "Cloud"
            : args.SourcePageType == typeof(LockscreenGif.Features.DesktopWallpaper.Views.DesktopWallpaperPage) ? "Wallpaper"
            : "Lockscreen";

        var nextIndex = nextTag switch
        {
            "Wallpaper" => 1,
            "Cloud" => 2,
            "Diagnostics" => 3,
            "Settings" => 4,
            _ => 0,
        };
        var direction = nextIndex - _activeTabIndex;
        _activeTabTag = nextTag;
        _activeTabIndex = nextIndex;

        UpdateNavCapsuleVisuals();
        if (direction != 0)
        {
            MotionHelper.AnimateEntrance(ContentFrame, slideX: direction > 0 ? 14f : -14f, slideY: 0f, durationMs: 200);
            var activeBtn = nextIndex switch
            {
                1 => WallpaperNavButton,
                2 => CloudNavButton,
                3 => DiagnosticsNavButton,
                4 => SettingsNavButton,
                _ => LockscreenNavButton,
            };
            if (activeBtn != null)
            {
                MotionHelper.AnimateEntrance(activeBtn, slideX: direction > 0 ? -12f : 12f, slideY: 0f, durationMs: 180);
            }
        }

        if (_analyticsReady)
        {
            TrackCurrentPage();
        }
    }

    private Microsoft.UI.Xaml.Media.Brush? ResolveThemeBrush(string key)
    {
        var themeKey = GlassFallbackManager.IsHighContrastActive ? "HighContrast" : (ActualTheme == ElementTheme.Light ? "Light" : "Dark");

        static Microsoft.UI.Xaml.Media.Brush? FindInDictionary(ResourceDictionary dict, string targetThemeKey, string resourceKey)
        {
            if (
                dict.ThemeDictionaries != null
                && dict.ThemeDictionaries.TryGetValue(targetThemeKey, out var tdObj)
                && tdObj is ResourceDictionary td
                && td.TryGetValue(resourceKey, out var val)
                && val is Microsoft.UI.Xaml.Media.Brush brush
            )
            {
                return brush;
            }

            if (
                targetThemeKey == "Dark"
                && dict.ThemeDictionaries != null
                && dict.ThemeDictionaries.TryGetValue("Default", out var defObj)
                && defObj is ResourceDictionary defTd
                && defTd.TryGetValue(resourceKey, out var defVal)
                && defVal is Microsoft.UI.Xaml.Media.Brush defBrush
            )
            {
                return defBrush;
            }

            foreach (var merged in dict.MergedDictionaries)
            {
                var found = FindInDictionary(merged, targetThemeKey, resourceKey);
                if (found != null)
                {
                    return found;
                }
            }
            return null;
        }

        return FindInDictionary(Application.Current.Resources, themeKey, key)
            ?? Application.Current.Resources[key] as Microsoft.UI.Xaml.Media.Brush;
    }

    private void UpdateNavCapsuleVisuals()
    {
        var activeBg = ResolveThemeBrush("NavSelectedBackground");
        var activeFg = ResolveThemeBrush("NavSelectedForeground");
        var inactiveFg = ResolveThemeBrush("NavInactiveForeground");
        var transparent = new Microsoft.UI.Xaml.Media.SolidColorBrush(Microsoft.UI.Colors.Transparent);

        var tabs = new (Button Btn, FontIcon Icon, TextBlock Text, string Tag)[]
        {
            (LockscreenNavButton, LockscreenNavIcon, LockscreenNavText, "Lockscreen"),
            (WallpaperNavButton, WallpaperNavIcon, WallpaperNavText, "Wallpaper"),
            (CloudNavButton, CloudNavIcon, CloudNavText, "Cloud"),
            (DiagnosticsNavButton, DiagnosticsNavIcon, DiagnosticsNavText, "Diagnostics"),
            (SettingsNavButton, SettingsNavIcon, SettingsNavText, "Settings"),
        };

        foreach (var (btn, icon, text, tag) in tabs)
        {
            if (btn == null)
            {
                continue;
            }
            var isActive = string.Equals(_activeTabTag, tag, StringComparison.Ordinal);
            btn.Background = isActive ? activeBg : transparent;
            var fg = isActive ? activeFg : inactiveFg;
            if (fg != null)
            {
                btn.Foreground = fg;
                icon.Foreground = fg;
                text.Foreground = fg;
            }
        }
    }

    public void StartPageAnalytics()
    {
        _analyticsReady = true;
        TrackCurrentPage();
    }

    public void RefreshCloudTabVisibility()
    {
        if (CloudNavButton == null)
        {
            return;
        }

        var show = App.GetService<LockscreenGif.Core.Features.CloudGallery.CloudSettingsStore>().Load().ShowCloudSection;
        CloudNavButton.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
    }

    private void TrackCurrentPage() =>
        _analytics?.Track(
            AnalyticsEvent.PageViewed,
            new()
            {
                Page =
                    ContentFrame.Content is SettingsPage ? AnalyticsPage.Settings
                    : ContentFrame.Content is DiagnosticsPage ? AnalyticsPage.Diagnostics
                    : AnalyticsPage.Lockscreen,
            }
        );

    private void ShellPage_Loaded(object sender, RoutedEventArgs e)
    {
        UpdateAmbientColors();
        App.AppTitlebar = AppTitleBar;
        App.MainWindow.SetTitleBar(AppTitleBar);
        UpdateCaptionButtonSpacer();
        if (App.MainWindow.AppWindow is { } appWindow)
        {
            appWindow.Changed += (_, args) =>
            {
                if (args.DidSizeChange)
                {
                    DispatcherQueue.TryEnqueue(UpdateCaptionButtonSpacer);
                }
            };
        }
        TitleBarHelper.ApplySystemThemeToCaptionButtons();
        RefreshCloudTabVisibility();
        UpdateNavCapsuleVisuals();
        FadeInOnStartup();

        if (!_isAmbientLoaded)
        {
            _isAmbientLoaded = true;
            ApplyFallbackState(GlassFallbackManager.IsFallbackActive);
            UpdateAmbientColors(AmbientColorExtractor.CurrentPrimary, AmbientColorExtractor.CurrentSecondary);

            GlassFallbackManager.FallbackStateChanged += GlassFallbackManager_FallbackStateChanged;
            AmbientColorExtractor.ColorsChanged += AmbientColorExtractor_ColorsChanged;
        }
    }

    private void FadeInOnStartup()
    {
        if (Opacity >= 1.0)
        {
            return;
        }

        try
        {
            if (!MotionHelper.ShouldAnimate())
            {
                Opacity = 1.0;
                return;
            }

            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(this);
            var compositor = visual.Compositor;
            visual.Opacity = 0f;
            Opacity = 1.0;

            var fade = compositor.CreateScalarKeyFrameAnimation();
            fade.Duration = TimeSpan.FromMilliseconds(150);
            fade.InsertKeyFrame(0f, 0f);
            fade.InsertKeyFrame(
                1f,
                1f,
                compositor.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(0.1f, 0.9f), new System.Numerics.Vector2(0.2f, 1f))
            );
            visual.StartAnimation("Opacity", fade);
        }
        catch
        {
            Opacity = 1.0;
        }
    }

    private void ShellPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _isAmbientLoaded = false;
        GlassFallbackManager.FallbackStateChanged -= GlassFallbackManager_FallbackStateChanged;
        AmbientColorExtractor.ColorsChanged -= AmbientColorExtractor_ColorsChanged;
    }

    private void GlassFallbackManager_FallbackStateChanged(object? sender, bool isFallback)
    {
        DispatcherQueue.TryEnqueue(() =>
        {
            ApplyFallbackState(isFallback);
            UpdateNavCapsuleVisuals();
        });
    }

    private void ApplyFallbackState(bool isFallback)
    {
        if (AmbientCanvas == null)
        {
            return;
        }

        AmbientCanvas.Visibility = isFallback ? Visibility.Collapsed : Visibility.Visible;
    }

    private void AmbientColorExtractor_ColorsChanged(object? sender, (Color Primary, Color Secondary) colors)
    {
        DispatcherQueue.TryEnqueue(() => UpdateAmbientColors(colors.Primary, colors.Secondary));
    }

    private void UpdateAmbientColors(Color primary, Color secondary)
    {
        if (Blob1Stop0 == null || Blob2Stop0 == null)
        {
            return;
        }

        Blob1Stop0.Color = Color.FromArgb(0x18, primary.R, primary.G, primary.B);
        Blob1Stop1.Color = Color.FromArgb(0x0C, primary.R, primary.G, primary.B);

        Blob2Stop0.Color = Color.FromArgb(0x12, secondary.R, secondary.G, secondary.B);
        Blob2Stop1.Color = Color.FromArgb(0x06, secondary.R, secondary.G, secondary.B);
    }

    private void UpdateCaptionButtonSpacer()
    {
        if (App.MainWindow?.AppWindow?.TitleBar is { } titleBar && CaptionButtonSpacer != null)
        {
            var scale = XamlRoot?.RasterizationScale ?? 1.0;
            var inset = titleBar.RightInset > 0 ? titleBar.RightInset / scale : 140;
            CaptionButtonSpacer.Width = Math.Max(48, inset);
        }
    }

    private void ShellPage_KeyDown(object sender, Microsoft.UI.Xaml.Input.KeyRoutedEventArgs e)
    {
        var ctrl = Microsoft
            .UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);
        if (!ctrl)
        {
            return;
        }

        var shift = Microsoft
            .UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift)
            .HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down);

        switch (e.Key)
        {
            case Windows.System.VirtualKey.Number1:
                NavigateToTab("Lockscreen");
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Number2:
                NavigateToTab("Wallpaper");
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Number3:
                NavigateToTab("Diagnostics");
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Number4:
                NavigateToTab("Settings");
                e.Handled = true;
                break;
            case Windows.System.VirtualKey.Tab:
                var tabs = new[] { "Lockscreen", "Wallpaper", "Diagnostics", "Settings" };
                var index = Array.IndexOf(tabs, _activeTabTag);
                if (index >= 0)
                {
                    var nextIndex = shift ? (index - 1 + tabs.Length) % tabs.Length : (index + 1) % tabs.Length;
                    NavigateToTab(tabs[nextIndex]);
                    e.Handled = true;
                }
                break;
        }
    }

    private void ShellPage_ActualThemeChanged(FrameworkElement sender, object args)
    {
        TitleBarHelper.ApplySystemThemeToCaptionButtons();
        RefreshCloudTabVisibility();
        UpdateNavCapsuleVisuals();
        FadeInOnStartup();
        UpdateAmbientColors();
        UpdateNavCapsuleVisuals();
    }

    private void UpdateAmbientColors()
    {
        var isLight = ActualTheme == ElementTheme.Light;
        if (Blob1Stop0 != null && Blob1Stop1 != null && Blob2Stop0 != null && Blob2Stop1 != null)
        {
            if (isLight)
            {
                Blob1Stop0.Color = Color.FromArgb(0x18, 0x90, 0x4A, 0x42);
                Blob1Stop1.Color = Color.FromArgb(0x0A, 0x90, 0x4A, 0x42);
                Blob2Stop0.Color = Color.FromArgb(0x14, 0xFF, 0xDA, 0xD5);
                Blob2Stop1.Color = Color.FromArgb(0x06, 0xFF, 0xDA, 0xD5);
            }
            else
            {
                Blob1Stop0.Color = Color.FromArgb(0x12, 0xFF, 0xA7, 0x9B);
                Blob1Stop1.Color = Color.FromArgb(0x08, 0xFF, 0xA7, 0x9B);
                Blob2Stop0.Color = Color.FromArgb(0x18, 0x5D, 0x3F, 0x3B);
                Blob2Stop1.Color = Color.FromArgb(0x08, 0x5D, 0x3F, 0x3B);
            }
        }
    }
}
