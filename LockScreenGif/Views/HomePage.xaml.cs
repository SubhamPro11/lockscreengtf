using LockscreenGif.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LockscreenGif.Views;

public sealed partial class HomePage : Page
{
    public HomeViewModel ViewModel { get; }

    public HomePage()
    {
        ViewModel = App.GetService<HomeViewModel>();
        InitializeComponent();
        Loaded += HomePage_Loaded;
        Unloaded += HomePage_Unloaded;
    }

    private async void HomePage_Loaded(object sender, RoutedEventArgs e)
    {
        try
        {
            await ViewModel.OnLoadedAsync(DispatcherQueue);
        }
        catch { }
    }

    private void HomePage_Unloaded(object sender, RoutedEventArgs e)
    {
        ViewModel.OnUnloaded();
    }

    private void RecentFile_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button btn && btn.Tag is RecentHomeItem item)
        {
            ViewModel.OpenRecentFile(item);
        }
    }

    private async void SeeAllChanges_Click(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is null || ViewModel.AllWhatsNewItems.Count == 0)
        {
            return;
        }

        var panel = new StackPanel { Spacing = 12, Width = 440 };
        foreach (var item in ViewModel.AllWhatsNewItems)
        {
            var row = new StackPanel { Spacing = 2 };
            row.Children.Add(
                new TextBlock
                {
                    Text = item.Title,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    TextWrapping = TextWrapping.Wrap,
                }
            );
            row.Children.Add(
                new TextBlock
                {
                    Text = item.Text,
                    TextWrapping = TextWrapping.Wrap,
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextSecondaryBrush"],
                }
            );
            panel.Children.Add(row);
        }

        var dialog = new ContentDialog
        {
            Title = ViewModel.WhatsNewTitle,
            Content = panel,
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
            XamlRoot = XamlRoot,
        };
        await dialog.ShowAsync();
    }
}
