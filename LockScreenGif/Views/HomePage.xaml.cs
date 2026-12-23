using LockscreenGif.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;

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

    private void RecentCard_KeyDown(object sender, KeyRoutedEventArgs e)
    {
        if (e.Key == Windows.System.VirtualKey.Delete && sender is Button btn && btn.Tag is RecentHomeItem item)
        {
            ViewModel.RemoveRecentItem(item);
            e.Handled = true;
        }
    }

    private void RecentMenu_ApplyLockscreen_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem item && item.Tag is RecentHomeItem recent)
        {
            ViewModel.OpenRecentFile(recent);
        }
    }

    private async void RecentMenu_SetWallpaper_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem item && item.Tag is RecentHomeItem recent)
        {
            try
            {
                await ViewModel.SetAsWallpaperAsync(recent.Entry.Path);
            }
            catch { }
        }
    }

    private void RecentMenu_ShowInFolder_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem item && item.Tag is RecentHomeItem recent)
        {
            ViewModel.ShowInFolder(recent.Entry.Path);
        }
    }

    private void RecentMenu_Remove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is MenuFlyoutItem item && item.Tag is RecentHomeItem recent)
        {
            ViewModel.RemoveRecentItem(recent);
        }
    }

    private void HomePage_DragOver(object sender, DragEventArgs e)
    {
        if (e.DataView.Contains(StandardDataFormats.StorageItems))
        {
            e.AcceptedOperation = DataPackageOperation.Copy;
        }
    }

    private async void HomePage_Drop(object sender, DragEventArgs e)
    {
        if (!e.DataView.Contains(StandardDataFormats.StorageItems) || XamlRoot is null)
        {
            return;
        }

        try
        {
            var items = await e.DataView.GetStorageItemsAsync();
            var file = items.OfType<StorageFile>().FirstOrDefault();
            if (file is null || string.IsNullOrWhiteSpace(file.Path))
            {
                return;
            }

            var dialog = new ContentDialog
            {
                Title = "Lockscreen or Wallpaper?",
                Content = $"Choose where to use \"{file.Name}\".",
                PrimaryButtonText = "Lockscreen",
                SecondaryButtonText = "Wallpaper",
                CloseButtonText = "Cancel",
                DefaultButton = ContentDialogButton.Primary,
                XamlRoot = XamlRoot,
            };

            var result = await dialog.ShowAsync();
            if (result == ContentDialogResult.Primary)
            {
                ViewModel.OpenFileInLockscreen(file.Path);
            }
            else if (result == ContentDialogResult.Secondary)
            {
                await ViewModel.SetAsWallpaperAsync(file.Path);
            }
        }
        catch { }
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

    private async void RestoreSafetyButton_Click(object sender, RoutedEventArgs e)
    {
        if (XamlRoot is not null)
        {
            await Dialogs.RestoreLockscreenDialog.ShowAsync(XamlRoot);
            await ViewModel.OnLoadedAsync(DispatcherQueue);
        }
    }
}
