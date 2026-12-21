using System.IO;
using LockscreenGif.Contracts.Services;
using LockscreenGif.Core.Features.Theme;
using LockscreenGif.Helpers;
using LockscreenGif.Services.Analytics;
using LockscreenGif.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Navigation;

namespace LockscreenGif.Views;

public sealed partial class ShellPage : Page
{
    private sealed record NavRailDefinition(
        string Tag,
        string Label,
        string Glyph,
        Type ViewModelType,
        Type PageType,
        bool IsFooter = false,
        string? BadgeText = null,
        string? Tooltip = null
    );

    private static readonly NavRailDefinition[] PlannedRailItems =
    [
        new("Home", "Home", "\uE80F", typeof(HomeViewModel), typeof(HomePage)),
        new("Lockscreen", "Lockscreen", "\uE72E", typeof(MainViewModel), typeof(MainPage)),
        new(
            "Wallpaper",
            "Desktop wallpaper",
            "\uE7F8",
            typeof(LockscreenGif.Features.DesktopWallpaper.ViewModels.DesktopWallpaperViewModel),
            typeof(LockscreenGif.Features.DesktopWallpaper.Views.DesktopWallpaperPage),
            BadgeText: "In dev",
            Tooltip: "Desktop wallpaper is in development and may contain issues."
        ),
        new(
            "Cloud",
            "Cloud",
            "\uE753",
            typeof(LockscreenGif.Features.CloudGallery.ViewModels.CloudGalleryViewModel),
            typeof(LockscreenGif.Features.CloudGallery.Views.CloudGalleryPage)
        ),
        new("Diagnostics", "Diagnostics", "\uE9D9", typeof(DiagnosticsViewModel), typeof(DiagnosticsPage)),
        new("Settings", "Settings", "\uE713", typeof(SettingsViewModel), typeof(SettingsPage), IsFooter: true),
    ];

    private readonly INavigationService _navigationService;
    private readonly IPageService _pageService;
    private readonly WindowStateStore _windowStateStore;
    private readonly Dictionary<string, NavigationViewItem> _railItemsByTag = new(StringComparer.Ordinal);
    private readonly List<NavRailDefinition> _activeDefinitions = [];

    private string _activeTabTag = "Lockscreen";
    private int _activeTabIndex;
    private bool _analyticsReady;
    private bool _syncingSelection;

    public Frame NavigationFrame => ContentFrame;

    public ShellPage()
    {
        InitializeComponent();
        _analytics = App.GetService<AnalyticsService>();
        _navigationService = App.GetService<INavigationService>();
        _pageService = App.GetService<IPageService>();
        _navigationService.Frame = ContentFrame;

        var appData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LockscreenGif");
        _windowStateStore = new WindowStateStore(appData);

        BuildNavRailItems();

        Loaded += ShellPage_Loaded;
        Unloaded += ShellPage_Unloaded;
        SizeChanged += (_, _) => UpdateCaptionButtonSpacer();
        ActualThemeChanged += ShellPage_ActualThemeChanged;
    }

    private void BuildNavRailItems()
    {
        NavRail.MenuItems.Clear();
        NavRail.FooterMenuItems.Clear();
        _railItemsByTag.Clear();
        _activeDefinitions.Clear();

        foreach (var def in PlannedRailItems)
        {
            if (!_pageService.ContainsKey(def.ViewModelType.FullName!))
            {
                continue;
            }

            _activeDefinitions.Add(def);

            var item = new NavigationViewItem
            {
                Tag = def.Tag,
                Icon = new FontIcon { Glyph = def.Glyph },
            };

            if (!string.IsNullOrEmpty(def.BadgeText))
            {
                var row = new Grid { ColumnSpacing = 8 };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

                var label = new TextBlock
                {
                    Text = def.Label,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                Grid.SetColumn(label, 0);
                row.Children.Add(label);

                var badge = new Border
                {
                    Background = ResolveBrush("SecondaryContainerBrush"),
                    BorderBrush = ResolveBrush("BorderBrushToken"),
                    BorderThickness = new Thickness(1),
                    CornerRadius = new CornerRadius(10),
                    Padding = new Thickness(8, 2, 8, 2),
                    Margin = new Thickness(8, 0, 0, 0),
                    VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock
                    {
                        Text = def.BadgeText,
                        FontSize = 11,
                        FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Foreground = ResolveBrush("AccentBrush"),
                    },
                };
                Helpers.PillCornerRadiusHelper.SetIsEnabled(badge, true);
                Grid.SetColumn(badge, 1);
                row.Children.Add(badge);

                item.Content = row;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, $"{def.Label} ({def.BadgeText})");
            }
            else
            {
                var label = new TextBlock
                {
                    Text = def.Label,
                    VerticalAlignment = VerticalAlignment.Center,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                item.Content = label;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, def.Label);
            }

            if (!string.IsNullOrEmpty(def.Tooltip))
            {
                ToolTipService.SetToolTip(item, def.Tooltip);
            }

            _railItemsByTag[def.Tag] = item;
            if (def.IsFooter)
            {
                NavRail.FooterMenuItems.Add(item);
            }
            else
            {
                NavRail.MenuItems.Add(item);
            }
        }
    }

    private Microsoft.UI.Xaml.Media.Brush? ResolveBrush(string key) =>
        Application.Current?.Resources.TryGetValue(key, out var val) == true ? val as Microsoft.UI.Xaml.Media.Brush : null;

    private void NavRail_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (_syncingSelection)
        {
            return;
        }

        if (args.SelectedItem is NavigationViewItem item && item.Tag is string tag)
        {
            NavigateToTab(tag);
        }
    }

    private void NavigateToTab(string tag)
    {
        var def = _activeDefinitions.FirstOrDefault(d => string.Equals(d.Tag, tag, StringComparison.Ordinal));
        if (def is null)
        {
            return;
        }

        _navigationService.NavigateTo(def.ViewModelType.FullName!, clearNavigation: true);
    }

    private void ContentFrame_Navigated(object sender, NavigationEventArgs args)
    {
        if (args.SourcePageType == typeof(SettingsPage))
        {
            AnalyticsNotice.IsOpen = false;
        }

        var defIndex = _activeDefinitions.FindIndex(d => d.PageType == args.SourcePageType);
        if (defIndex < 0)
        {
            defIndex = 0;
        }

        var nextDef = _activeDefinitions[defIndex];
        var direction = defIndex - _activeTabIndex;
        _activeTabTag = nextDef.Tag;
        _activeTabIndex = defIndex;

        _windowStateStore.SaveLastPageKey(nextDef.ViewModelType.FullName!);

        if (_railItemsByTag.TryGetValue(nextDef.Tag, out var railItem))
        {
            _syncingSelection = true;
            try
            {
                NavRail.SelectedItem = railItem;
            }
            finally
            {
                _syncingSelection = false;
            }
        }

        if (direction != 0)
        {
            MotionHelper.AnimateEntrance(ContentFrame, slideX: 0f, slideY: direction > 0 ? 14f : -14f, durationMs: 200);
        }

        if (_analyticsReady)
        {
            TrackCurrentPage();
        }
#if DEBUG
        DispatcherQueue.TryEnqueue(VerifyShellLayoutDebug);
#endif
    }

#if DEBUG
    private double? _expectedTitleLeft;

    private void VerifyShellLayoutDebug()
    {
        try
        {
            if (TitleBarGrid is not null && TitleBarGrid.ActualHeight > 0)
            {
                System.Diagnostics.Debug.Assert(
                    Math.Abs(TitleBarGrid.ActualHeight - 40.0) < 0.5,
                    $"TitleBarGrid.ActualHeight expected 40, got {TitleBarGrid.ActualHeight}"
                );
            }

            if (ContentPanelBorder is not null && NavRail?.MenuItems.FirstOrDefault() is NavigationViewItem firstItem)
            {
                var panelTop = ContentPanelBorder.TransformToVisual(this).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
                var railTop = firstItem.TransformToVisual(this).TransformPoint(new Windows.Foundation.Point(0, 0)).Y;
                System.Diagnostics.Debug.Assert(
                    Math.Abs(panelTop - railTop) <= 2.5,
                    $"Panel top ({panelTop:F1}) vs first rail item top ({railTop:F1}) mismatch"
                );
            }

            if (ContentFrame?.Content is Microsoft.UI.Xaml.DependencyObject root && ContentPanelBorder is not null)
            {
                var header = FindDescendant<CustomControls.PageHeader>(root);
                if (header?.FindName("TitleTextBlock") is TextBlock titleTb)
                {
                    var titleLeft = titleTb.TransformToVisual(ContentPanelBorder).TransformPoint(new Windows.Foundation.Point(0, 0)).X;
                    if (_expectedTitleLeft is null)
                    {
                        _expectedTitleLeft = titleLeft;
                    }
                    else
                    {
                        System.Diagnostics.Debug.Assert(
                            Math.Abs(titleLeft - _expectedTitleLeft.Value) < 1.0,
                            $"Page title left edge shifted: expected {_expectedTitleLeft:F1}, got {titleLeft:F1}"
                        );
                    }
                }
            }
        }
        catch { }
    }

    private static T? FindDescendant<T>(Microsoft.UI.Xaml.DependencyObject parent)
        where T : class
    {
        var count = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = Microsoft.UI.Xaml.Media.VisualTreeHelper.GetChild(parent, i);
            if (child is T match)
            {
                return match;
            }
            var nested = FindDescendant<T>(child);
            if (nested is not null)
            {
                return nested;
            }
        }
        return null;
    }
#endif

    public void StartPageAnalytics()
    {
        _analyticsReady = true;
        TrackCurrentPage();
    }

    public void RefreshCloudTabVisibility()
    {
        if (!_railItemsByTag.TryGetValue("Cloud", out var cloudItem))
        {
            return;
        }

        var show = App.GetService<LockscreenGif.Core.Features.CloudGallery.CloudSettingsStore>().Load().ShowCloudSection;
        cloudItem.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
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
        ShowPendingUpdateResult();
        FadeInOnStartup();
        _ = TryShowWelcomeOnceAsync();
    }

    private void ShowPendingUpdateResult()
    {
        try
        {
            var result = LockscreenGif.Core.Features.Updates.UpdateHandoffService.TryReadAndConsumeResult();
            if (result is null)
            {
                return;
            }

            if (result.Status is "success" or "restart_required")
            {
                UpdateResultInfoBar.Severity = InfoBarSeverity.Success;
                UpdateResultInfoBar.Title = $"Updated to v{BuildInfo.ShortVersion}";
                UpdateResultInfoBar.Message = result.Message;
                UpdateResultInfoBar.ActionButton = null;
            }
            else
            {
                UpdateResultInfoBar.Severity = result.Status == "cancelled" ? InfoBarSeverity.Informational : InfoBarSeverity.Warning;
                UpdateResultInfoBar.Title = "Update did not complete";
                UpdateResultInfoBar.Message = result.Message;

                var retryBtn = new Button { Content = "Retry" };
                retryBtn.Click += (_, _) =>
                {
                    UpdateResultInfoBar.IsOpen = false;
                    NavigateToTab("Settings");
                };
                UpdateResultInfoBar.ActionButton = retryBtn;
                UpdateResultInfoBar.Content = new HyperlinkButton
                {
                    Content = "Open release page",
                    NavigateUri = new Uri("https://github.com/SubhamPro11/lockscreengtf/releases"),
                    Padding = new Thickness(0, 0, 0, 8),
                };
            }

            UpdateResultInfoBar.IsOpen = true;
        }
        catch { }
    }

    private async Task TryShowWelcomeOnceAsync()
    {
        try
        {
            var snap = _windowStateStore.Load();
            if (!snap.HasSeenWelcome && XamlRoot is not null)
            {
                _windowStateStore.MarkWelcomeSeen();
                await Dialogs.WelcomeDialog.ShowAsync(XamlRoot);
            }
        }
        catch { }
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

    private void ShellPage_Unloaded(object sender, RoutedEventArgs e) { }

    private void UpdateCaptionButtonSpacer()
    {
        if (App.MainWindow?.AppWindow?.TitleBar is { } titleBar && CaptionButtonSpacer != null)
        {
            var scale = XamlRoot?.RasterizationScale ?? 1.0;
            var inset = titleBar.RightInset > 0 ? titleBar.RightInset / scale : 140;
            CaptionButtonSpacer.Width = Math.Max(48, inset);
            if (BrandPanel is not null && titleBar.Height > 0)
            {
                BrandPanel.Height = titleBar.Height / scale;
            }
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
            case Windows.System.VirtualKey.K:
                if (XamlRoot is not null)
                {
                    _ = Dialogs.CommandPaletteDialog.ShowAsync(XamlRoot);
                    e.Handled = true;
                }
                break;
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
                var visibleTags = _activeDefinitions
                    .Where(d => _railItemsByTag.TryGetValue(d.Tag, out var item) && item.Visibility == Visibility.Visible)
                    .Select(d => d.Tag)
                    .ToList();
                var index = visibleTags.IndexOf(_activeTabTag);
                if (index >= 0 && visibleTags.Count > 0)
                {
                    var nextIndex = shift ? (index - 1 + visibleTags.Count) % visibleTags.Count : (index + 1) % visibleTags.Count;
                    NavigateToTab(visibleTags[nextIndex]);
                    e.Handled = true;
                }
                break;
        }
    }

    private void ShellPage_ActualThemeChanged(FrameworkElement sender, object args)
    {
        TitleBarHelper.ApplySystemThemeToCaptionButtons();
        RefreshCloudTabVisibility();
    }
}
