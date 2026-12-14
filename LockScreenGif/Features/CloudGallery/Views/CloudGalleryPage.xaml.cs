using System;
using System.Threading;
using LockscreenGif.Core.Features.CloudGallery;
using LockscreenGif.Features.CloudGallery.ViewModels;
using LockscreenGif.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Data;
using Windows.System;

namespace LockscreenGif.Features.CloudGallery.Views;

public sealed partial class CloudGalleryPage : Page
{
    public CloudGalleryViewModel ViewModel { get; } = App.GetService<CloudGalleryViewModel>();
    private CancellationTokenSource? _pageCts;

    public CloudGalleryPage()
    {
        InitializeComponent();
        Loaded += CloudGalleryPage_Loaded;
        Unloaded += CloudGalleryPage_Unloaded;
    }

    private async void CloudGalleryPage_Loaded(object sender, RoutedEventArgs e)
    {
        _pageCts?.Cancel();
        _pageCts?.Dispose();
        _pageCts = new CancellationTokenSource();

        if (MotionHelper.ShouldRunFirstVisitEntrance(typeof(CloudGalleryPage)))
        {
            MotionHelper.AnimateEntrance(this, slideX: 0f, slideY: 12f, durationMs: 180);
        }

        await ViewModel.EnsureLoadedAsync();
    }

    private void CloudGalleryPage_Unloaded(object sender, RoutedEventArgs e)
    {
        _pageCts?.Cancel();
        _pageCts?.Dispose();
        _pageCts = null;
        ViewModel.CancelPendingWork();
    }

    private async void RefreshButton_Click(object sender, RoutedEventArgs e)
    {
        await ViewModel.EnsureLoadedAsync(forceRefresh: true);
    }

    private void CategoryChip_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string category })
        {
            ViewModel.SelectedCategory = category;
        }
    }

    private void ClearFiltersButton_Click(object sender, RoutedEventArgs e)
    {
        ViewModel.SearchQuery = string.Empty;
        ViewModel.SelectedCategory = "All";
    }

    private async void CatalogGridView_ContainerContentChanging(ListViewBase sender, ContainerContentChangingEventArgs args)
    {
        if (args.InRecycleQueue || args.Item is not CloudGalleryCardViewModel card)
        {
            return;
        }

        var ct = _pageCts?.Token ?? CancellationToken.None;
        await ViewModel.LoadThumbnailAsync(card, ct);
    }

    private async void CatalogGridView_ItemClick(object sender, ItemClickEventArgs e)
    {
        if (e.ClickedItem is not CloudGalleryCardViewModel card || XamlRoot == null)
        {
            return;
        }

        await ShowDetailsDialogAsync(card);
    }

    private async System.Threading.Tasks.Task ShowDetailsDialogAsync(CloudGalleryCardViewModel card)
    {
        var dialog = new ContentDialog
        {
            Title = card.Title,
            CloseButtonText = "Close",
            XamlRoot = XamlRoot,
        };
        if (Application.Current.Resources.TryGetValue("GlassDialogStyle", out var dialogStyle) && dialogStyle is Style s)
        {
            dialog.Style = s;
        }

        var panel = new StackPanel { Spacing = 12, MinWidth = 380 };

        var metaText = new TextBlock
        {
            Text =
                $"By {card.Author} · {card.DurationText} · {card.Category}"
                + (string.IsNullOrEmpty(card.FpsText) ? "" : $" · {card.FpsText}"),
            TextWrapping = TextWrapping.Wrap,
        };
        panel.Children.Add(metaText);

        var comingSoonNoteText = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
        var availableFromText = new TextBlock { FontSize = 12, Visibility = Visibility.Collapsed };
        panel.Children.Add(comingSoonNoteText);
        panel.Children.Add(availableFromText);

        // License row (linked if LicenseUrl is valid HTTPS)
        if (
            !string.IsNullOrWhiteSpace(card.LicenseUrl)
            && Uri.TryCreate(card.LicenseUrl, UriKind.Absolute, out var licUri)
            && licUri.Scheme == Uri.UriSchemeHttps
        )
        {
            panel.Children.Add(
                new HyperlinkButton
                {
                    Content = $"License: {card.License}",
                    NavigateUri = licUri,
                    Padding = new Thickness(0),
                }
            );
        }
        else
        {
            panel.Children.Add(new TextBlock { Text = $"License: {card.License}" });
        }

        // Variant picker
        var variantPicker = new ComboBox
        {
            Header = "Resolution & format",
            HorizontalAlignment = HorizontalAlignment.Stretch,
            ItemsSource = card.Variants,
            SelectedItem = card.SelectedVariant,
            DisplayMemberPath = nameof(CloudVariant.Label),
        };
        var variantSummaryText = new TextBlock { Text = card.SelectedVariantSummary, FontSize = 12 };
        variantPicker.SelectionChanged += (_, _) =>
        {
            if (variantPicker.SelectedItem is CloudVariant selected)
            {
                card.SelectedVariant = selected;
                card.RefreshState(App.GetService<ICloudCatalogSource>());
                variantSummaryText.Text = card.SelectedVariantSummary;
            }
        };
        panel.Children.Add(variantPicker);
        panel.Children.Add(variantSummaryText);

        // Progress bar & status bars
        var progressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = 1,
            IsIndeterminate = false,
            Visibility = Visibility.Collapsed,
        };
        progressBar.SetBinding(
            ProgressBar.ValueProperty,
            new Binding { Source = card, Path = new PropertyPath(nameof(CloudGalleryCardViewModel.DownloadProgress)) }
        );

        var progressLabel = new TextBlock { FontSize = 12, Visibility = Visibility.Collapsed };
        progressLabel.SetBinding(
            TextBlock.TextProperty,
            new Binding { Source = card, Path = new PropertyPath(nameof(CloudGalleryCardViewModel.DownloadProgressText)) }
        );

        var infoBar = new InfoBar
        {
            Severity = InfoBarSeverity.Informational,
            IsClosable = false,
            IsOpen = false,
        };

        var retryBtn = new Button { Content = "Retry" };
        retryBtn.Click += async (_, _) => await ViewModel.DownloadVariantAsync(card);
        var errorBar = new InfoBar
        {
            Severity = InfoBarSeverity.Error,
            IsClosable = false,
            IsOpen = false,
            ActionButton = retryBtn,
        };

        panel.Children.Add(progressBar);
        panel.Children.Add(progressLabel);
        panel.Children.Add(infoBar);
        panel.Children.Add(errorBar);

        // Action buttons
        var actionsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        var downloadBtn = new Button { Content = "Download" };
        var cancelBtn = new Button { Content = "Cancel", Visibility = Visibility.Collapsed };
        var useBtn = new Button { Content = "Use as lockscreen" };
        var deleteBtn = new Button { Content = "Delete download" };

        void SyncButtons()
        {
            var hasVariants = card.Variants.Count > 0;
            variantPicker.Visibility = hasVariants ? Visibility.Visible : Visibility.Collapsed;
            variantSummaryText.Visibility = hasVariants ? Visibility.Visible : Visibility.Collapsed;

            comingSoonNoteText.Text = card.ComingSoonNote ?? string.Empty;
            comingSoonNoteText.Visibility = card.IsComingSoon && card.HasComingSoonNote ? Visibility.Visible : Visibility.Collapsed;

            availableFromText.Text = card.AvailableFromText;
            availableFromText.Visibility = card.IsComingSoon && card.HasAvailableFromText ? Visibility.Visible : Visibility.Collapsed;

            if (card.IsComingSoon)
            {
                downloadBtn.Content = "Coming soon";
                downloadBtn.IsEnabled = false;
                downloadBtn.Visibility = Visibility.Visible;
                AutomationProperties.SetHelpText(downloadBtn, "This lockscreen isn't available yet.");
                ToolTipService.SetToolTip(downloadBtn, "This lockscreen isn't available yet.");
            }
            else
            {
                downloadBtn.Content = "Download";
                downloadBtn.IsEnabled = ViewModel.CanDownload(card);
                downloadBtn.Visibility = (!card.IsDownloaded && !card.IsDownloading) ? Visibility.Visible : Visibility.Collapsed;
                AutomationProperties.SetHelpText(downloadBtn, string.Empty);
                ToolTipService.SetToolTip(downloadBtn, null);
            }

            cancelBtn.Visibility = card.IsDownloading ? Visibility.Visible : Visibility.Collapsed;
            progressBar.Visibility = card.IsDownloading ? Visibility.Visible : Visibility.Collapsed;
            progressLabel.Visibility = card.IsDownloading ? Visibility.Visible : Visibility.Collapsed;
            useBtn.Visibility = (!card.IsComingSoon && card.IsDownloaded) ? Visibility.Visible : Visibility.Collapsed;
            deleteBtn.Visibility = (card.IsDownloaded && !card.IsDownloading) ? Visibility.Visible : Visibility.Collapsed;
            variantPicker.IsEnabled = !card.IsDownloading && !card.IsComingSoon;

            infoBar.IsOpen = !string.IsNullOrWhiteSpace(card.InfoMessage);
            infoBar.Message = card.InfoMessage ?? string.Empty;

            errorBar.IsOpen = !string.IsNullOrWhiteSpace(card.ErrorMessage);
            errorBar.Message = card.ErrorMessage ?? string.Empty;
            retryBtn.Visibility = card.CanRetry ? Visibility.Visible : Visibility.Collapsed;
        }

        void OnCardChanged(object? s2, System.ComponentModel.PropertyChangedEventArgs e2) => DispatcherQueue.TryEnqueue(SyncButtons);
        card.PropertyChanged += OnCardChanged;
        SyncButtons();

        downloadBtn.Click += async (_, _) => await ViewModel.DownloadVariantAsync(card);
        cancelBtn.Click += (_, _) => ViewModel.CancelDownload(card);
        deleteBtn.Click += async (_, _) => await ViewModel.DeleteDownloadAsync(card);
        useBtn.Click += (_, _) =>
        {
            dialog.Hide();
            ViewModel.UseAsLockscreen(card);
        };

        actionsRow.Children.Add(downloadBtn);
        actionsRow.Children.Add(cancelBtn);
        actionsRow.Children.Add(useBtn);
        actionsRow.Children.Add(deleteBtn);
        panel.Children.Add(actionsRow);

        // Report link
        if (!string.IsNullOrWhiteSpace(card.ReportUrl) && Uri.TryCreate(card.ReportUrl, UriKind.Absolute, out var reportUri))
        {
            var reportBtn = new HyperlinkButton { Content = "Report content", Padding = new Thickness(0) };
            reportBtn.Click += async (_, _) => await Launcher.LaunchUriAsync(reportUri);
            panel.Children.Add(reportBtn);
        }

        dialog.Content = panel;
        dialog.Opened += async (_, _) => await ViewModel.ProbeCardAvailabilityAsync(card);
        try
        {
            await dialog.ShowAsync();
        }
        finally
        {
            card.PropertyChanged -= OnCardChanged;
        }
    }
}
