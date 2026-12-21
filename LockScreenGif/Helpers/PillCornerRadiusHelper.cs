using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LockscreenGif.Helpers;

public static class PillCornerRadiusHelper
{
    public static readonly DependencyProperty IsEnabledProperty = DependencyProperty.RegisterAttached(
        "IsEnabled",
        typeof(bool),
        typeof(PillCornerRadiusHelper),
        new PropertyMetadata(false, OnIsEnabledChanged)
    );

    public static bool GetIsEnabled(DependencyObject obj) => (bool)obj.GetValue(IsEnabledProperty);

    public static void SetIsEnabled(DependencyObject obj, bool value) => obj.SetValue(IsEnabledProperty, value);

    private static void OnIsEnabledChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not FrameworkElement fe)
        {
            return;
        }

        fe.Loaded -= Element_LoadedOrSizeChanged;
        fe.SizeChanged -= Element_LoadedOrSizeChanged;

        if (e.NewValue is true)
        {
            fe.Loaded += Element_LoadedOrSizeChanged;
            fe.SizeChanged += Element_LoadedOrSizeChanged;
            ApplyRadius(fe);
        }
    }

    private static void Element_LoadedOrSizeChanged(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement fe)
        {
            ApplyRadius(fe);
        }
    }

    private static void ApplyRadius(FrameworkElement fe)
    {
        if (fe.ActualHeight <= 0)
        {
            return;
        }

        var radius = new CornerRadius(Math.Floor(fe.ActualHeight / 2.0));
        switch (fe)
        {
            case Control control:
                control.CornerRadius = radius;
                break;
            case Border border:
                border.CornerRadius = radius;
                break;
        }
    }
}
