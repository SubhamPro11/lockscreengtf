using LockscreenGif.Core.Features.CloudGallery;
using LockscreenGif.Services;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Imaging;

namespace LockscreenGif.Views.Dialogs;

public static class StarterSampleDialog
{
    public static async Task<string?> PickAndDownloadAsync(XamlRoot xamlRoot)
    {
        var catalogSource = App.GetService<ICloudCatalogSource>();
        var cached = catalogSource.TryLoadCachedManifest();
        var candidates = CloudStarterSelector.SelectStarterItems(cached, DateTimeOffset.UtcNow);
        if (candidates.Count == 0)
        {
            return null;
        }

        string? downloadedPath = null;
        using var cts = new CancellationTokenSource();

        var listPanel = new StackPanel { Spacing = 10, MinWidth = 400 };
        var statusBar = new InfoBar { IsOpen = false, IsClosable = false };
        var progressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 100,
            Visibility = Visibility.Collapsed,
        };

        var dialog = new ContentDialog
        {
            XamlRoot = xamlRoot,
            RequestedTheme = (xamlRoot.Content as FrameworkElement)?.RequestedTheme ?? ElementTheme.Default,
            Title = "Try a sample lock screen",
            CloseButtonText = "Cancel",
            DefaultButton = ContentDialogButton.Close,
        };

        var rootPanel = new StackPanel { Spacing = 12 };
        rootPanel.Children.Add(
            new TextBlock
            {
                Text = "Choose a small starter loop (under 5 MB) to download and preview.",
                TextWrapping = TextWrapping.Wrap,
                Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextSecondaryBrush"],
            }
        );
        rootPanel.Children.Add(listPanel);
        rootPanel.Children.Add(progressBar);
        rootPanel.Children.Add(statusBar);
        dialog.Content = rootPanel;

        var buttons = new List<Button>();
        foreach (var c in candidates)
        {
            var thumbImage = new Image
            {
                Width = 96,
                Height = 54,
                Stretch = Microsoft.UI.Xaml.Media.Stretch.UniformToFill,
            };
            _ = LoadThumbnailAsync(catalogSource, c.Item, thumbImage);

            var thumbBorder = new Border
            {
                Width = 96,
                Height = 54,
                CornerRadius = new CornerRadius(6),
                Background = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["Surface2Brush"],
                Child = thumbImage,
            };

            var info = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            info.Children.Add(
                new TextBlock
                {
                    Text = c.Item.Title,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                }
            );
            var mb = c.Variant.SizeBytes / (1024.0 * 1024.0);
            info.Children.Add(
                new TextBlock
                {
                    Text = $"{c.Item.Author} · {c.Item.License} · {mb:F1} MB",
                    FontSize = 12,
                    Foreground = (Microsoft.UI.Xaml.Media.Brush)Application.Current.Resources["TextSecondaryBrush"],
                    TextTrimming = TextTrimming.CharacterEllipsis,
                }
            );

            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Grid.SetColumn(thumbBorder, 0);
            Grid.SetColumn(info, 1);
            row.Children.Add(thumbBorder);
            row.Children.Add(info);

            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Padding = new Thickness(10, 8, 10, 8),
                Style = (Style)Application.Current.Resources["MaterialTonalButtonStyle"],
                Content = row,
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, $"Download sample {c.Item.Title}");

            btn.Click += async (_, _) =>
            {
                foreach (var b in buttons)
                {
                    b.IsEnabled = false;
                }
                progressBar.Visibility = Visibility.Visible;
                progressBar.IsIndeterminate = false;
                progressBar.Value = 0;
                statusBar.IsOpen = false;

                try
                {
                    var progress = new Progress<double>(p => progressBar.Value = Math.Clamp(p * 100.0, 0, 100));
                    downloadedPath = await catalogSource.DownloadVariantAsync(c.Item, c.Variant, progress, cts.Token);
                    dialog.Hide();
                }
                catch (OperationCanceledException) { }
                catch (Exception ex)
                {
                    Logger.Warn($"Starter sample download failed: {ex.Message}");
                    statusBar.Title = "Download failed";
                    statusBar.Message = HumanErrorTranslator.Translate(ex);
                    statusBar.Severity = InfoBarSeverity.Error;
                    statusBar.IsOpen = true;
                    progressBar.Visibility = Visibility.Collapsed;
                    foreach (var b in buttons)
                    {
                        b.IsEnabled = true;
                    }
                }
            };

            buttons.Add(btn);
            listPanel.Children.Add(btn);
        }

        dialog.Closing += (_, _) => cts.Cancel();
        await dialog.ShowAsync();
        return downloadedPath;
    }

    private static async Task LoadThumbnailAsync(ICloudCatalogSource source, CloudCatalogItem item, Image target)
    {
        try
        {
            var path = await source.GetThumbnailPathAsync(item);
            if (!string.IsNullOrEmpty(path) && File.Exists(path))
            {
                target.Source = new BitmapImage
                {
                    DecodePixelWidth = 192,
                    CreateOptions = BitmapCreateOptions.IgnoreImageCache,
                    UriSource = new Uri(path),
                };
            }
        }
        catch { }
    }
}
