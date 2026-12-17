using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Markup;

namespace LockscreenGif.CustomControls;

[ContentProperty(Name = nameof(BodyContent))]
public sealed partial class PageContainer : UserControl
{
    public static readonly DependencyProperty TitleProperty = DependencyProperty.Register(
        nameof(Title),
        typeof(string),
        typeof(PageContainer),
        new PropertyMetadata(string.Empty)
    );

    public static readonly DependencyProperty SubtitleProperty = DependencyProperty.Register(
        nameof(Subtitle),
        typeof(string),
        typeof(PageContainer),
        new PropertyMetadata(string.Empty)
    );

    public static readonly DependencyProperty RightContentProperty = DependencyProperty.Register(
        nameof(RightContent),
        typeof(object),
        typeof(PageContainer),
        new PropertyMetadata(null)
    );

    public static readonly DependencyProperty BodyContentProperty = DependencyProperty.Register(
        nameof(BodyContent),
        typeof(object),
        typeof(PageContainer),
        new PropertyMetadata(null)
    );

    public static readonly DependencyProperty IsScrollableProperty = DependencyProperty.Register(
        nameof(IsScrollable),
        typeof(bool),
        typeof(PageContainer),
        new PropertyMetadata(true, OnIsScrollableChanged)
    );

    public string Title
    {
        get => (string)GetValue(TitleProperty);
        set => SetValue(TitleProperty, value);
    }

    public string Subtitle
    {
        get => (string)GetValue(SubtitleProperty);
        set => SetValue(SubtitleProperty, value);
    }

    public object? RightContent
    {
        get => GetValue(RightContentProperty);
        set => SetValue(RightContentProperty, value);
    }

    public object? BodyContent
    {
        get => GetValue(BodyContentProperty);
        set => SetValue(BodyContentProperty, value);
    }

    public bool IsScrollable
    {
        get => (bool)GetValue(IsScrollableProperty);
        set => SetValue(IsScrollableProperty, value);
    }

    public ScrollViewer ScrollViewer => RootScrollViewer;

    public PageContainer()
    {
        InitializeComponent();
        UpdateScrollHostVisibility();
    }

    private void RootScrollViewer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateColumnWidth(ScrollColumnGrid, e.NewSize.Width);
    }

    private void NonScrollingHost_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        UpdateColumnWidth(NonScrollColumnGrid, e.NewSize.Width);
    }

    private static void UpdateColumnWidth(Grid? target, double availableWidth)
    {
        if (target is null || availableWidth <= 0)
        {
            return;
        }

        var maxWidth = 1040.0;
        if (Application.Current?.Resources.TryGetValue("PageColumnMaxWidth", out var val) == true && val is double d)
        {
            maxWidth = d;
        }

        target.Width = Math.Min(availableWidth, maxWidth);
    }

    private static void OnIsScrollableChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is PageContainer container)
        {
            container.UpdateScrollHostVisibility();
        }
    }

    private void UpdateScrollHostVisibility()
    {
        if (RootScrollViewer is null || NonScrollingHost is null)
        {
            return;
        }

        if (IsScrollable)
        {
            RootScrollViewer.Visibility = Visibility.Visible;
            NonScrollingHost.Visibility = Visibility.Collapsed;
        }
        else
        {
            RootScrollViewer.Visibility = Visibility.Collapsed;
            NonScrollingHost.Visibility = Visibility.Visible;
        }
    }
}
