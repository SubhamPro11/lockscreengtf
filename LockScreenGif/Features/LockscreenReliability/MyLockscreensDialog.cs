using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace LockscreenGif.Features.LockscreenReliability;

public sealed class MyLockscreensDialog : ContentDialog
{
    private readonly LockscreenLibraryStore _store;
    private readonly Func<string, Task> _onApplyFileAsync;
    private readonly TextBlock _statsText;
    private readonly InfoBar _noticeBar;
    private readonly StackPanel _listPanel;
    private readonly Button _clearHistoryBtn;

    public MyLockscreensDialog(LockscreenLibraryStore store, Func<string, Task> onApplyFileAsync)
    {
        _store = store;
        _onApplyFileAsync = onApplyFileAsync;
        Title = "My Lockscreens";
        CloseButtonText = "Close";

        if (Application.Current.Resources.TryGetValue("GlassDialogStyle", out var dialogStyle) && dialogStyle is Style s)
        {
            Style = s;
        }

        _noticeBar = new InfoBar
        {
            Severity = InfoBarSeverity.Informational,
            IsClosable = true,
            IsOpen = false,
        };
        _statsText = new TextBlock { FontSize = 12 };
        _clearHistoryBtn = new Button { Content = "Clear history" };
        _clearHistoryBtn.Click += async (_, _) =>
        {
            await _store.ClearHistoryAsync(includeFavorites: false);
            await RefreshAsync();
        };

        var topRow = new Grid { ColumnSpacing = 12 };
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(_statsText, 0);
        Grid.SetColumn(_clearHistoryBtn, 1);
        topRow.Children.Add(_statsText);
        topRow.Children.Add(_clearHistoryBtn);

        _listPanel = new StackPanel { Spacing = 8 };
        var scroller = new ScrollViewer
        {
            MaxHeight = 380,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _listPanel,
        };

        var root = new StackPanel { Spacing = 12, MinWidth = 480 };
        root.Children.Add(_noticeBar);
        root.Children.Add(topRow);
        root.Children.Add(scroller);
        Content = root;

        Opened += async (_, _) => await RefreshAsync();
    }

    private async Task RefreshAsync()
    {
        var entries = await _store.GetEntriesAsync();
        var (totalBytes, maxNonFav, maxBytes, activeId) = await _store.GetStatsAsync();
        var notice = _store.ConsumeRecoveryNotice();
        if (!string.IsNullOrWhiteSpace(notice))
        {
            _noticeBar.Message = notice;
            _noticeBar.IsOpen = true;
        }

        var mb = totalBytes / (1024.0 * 1024.0);
        var capMb = maxBytes / (1024.0 * 1024.0);
        _statsText.Text = $"{entries.Count} saved · {mb:0.#} MB / {capMb:0} MB (keeps up to {maxNonFav} non-favorites)";
        _clearHistoryBtn.IsEnabled = entries.Count > 0;

        _listPanel.Children.Clear();
        if (entries.Count == 0)
        {
            _listPanel.Children.Add(
                new TextBlock
                {
                    Text = "No saved lockscreens yet. Apply a GIF or video lockscreen and it will appear here for one-click re-apply.",
                    TextWrapping = TextWrapping.Wrap,
                }
            );
            return;
        }

        foreach (var entry in entries)
        {
            _listPanel.Children.Add(BuildEntryCard(entry, entry.Id == activeId));
        }
    }

    private Border BuildEntryCard(LockscreenLibraryEntry entry, bool isActive)
    {
        var fileExists = !string.IsNullOrWhiteSpace(entry.FilePath) && File.Exists(entry.FilePath);

        var thumbBorder = new Border
        {
            Width = 72,
            Height = 72,
            CornerRadius = new CornerRadius(8),
        };
        if (Application.Current.Resources.TryGetValue("GlassSubtleBrush", out var sub) && sub is Brush subBrush)
        {
            thumbBorder.Background = subBrush;
        }

        if (fileExists && !string.IsNullOrWhiteSpace(entry.ThumbnailPath) && File.Exists(entry.ThumbnailPath))
        {
            thumbBorder.Child = new Image
            {
                Source = new BitmapImage { DecodePixelWidth = 144, UriSource = new Uri(entry.ThumbnailPath) },
                Stretch = Stretch.UniformToFill,
            };
        }
        else
        {
            thumbBorder.Child = new FontIcon
            {
                Glyph = fileExists ? "\uE714" : "\uE7BA",
                FontSize = 20,
                HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center,
            };
        }

        var nameText = new TextBlock
        {
            Text = entry.DisplayName + (isActive ? " (Active)" : string.Empty),
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        };

        var metaLine = fileExists
            ? $"{entry.SourceType} · {entry.SizeBytes / (1024.0 * 1024.0):0.#} MB · {entry.SettingsSummary}"
            : "File missing — remove this entry from history.";

        var renameBox = new TextBox { Text = entry.DisplayName, Visibility = Visibility.Collapsed };
        var saveRenameBtn = new Button { Content = "Save", Visibility = Visibility.Collapsed };

        var applyBtn = new Button { Content = "Apply again", IsEnabled = fileExists };
        applyBtn.Click += async (_, _) =>
        {
            Hide();
            await _onApplyFileAsync(entry.FilePath);
        };

        var favBtn = new Button { Content = entry.IsFavorite ? "Unfavorite" : "Favorite" };
        favBtn.Click += async (_, _) =>
        {
            await _store.ToggleFavoriteAsync(entry.Id);
            await RefreshAsync();
        };

        var renameBtn = new Button { Content = "Rename" };
        renameBtn.Click += (_, _) =>
        {
            renameBox.Visibility = Visibility.Visible;
            saveRenameBtn.Visibility = Visibility.Visible;
            renameBtn.Visibility = Visibility.Collapsed;
        };
        saveRenameBtn.Click += async (_, _) =>
        {
            await _store.RenameAsync(entry.Id, renameBox.Text);
            await RefreshAsync();
        };

        var deleteBtn = new Button { Content = fileExists ? "Delete" : "Remove" };
        deleteBtn.Click += async (_, _) =>
        {
            await _store.DeleteAsync(entry.Id);
            await RefreshAsync();
        };

        var btnRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6 };
        btnRow.Children.Add(applyBtn);
        btnRow.Children.Add(favBtn);
        btnRow.Children.Add(renameBtn);
        btnRow.Children.Add(saveRenameBtn);
        btnRow.Children.Add(deleteBtn);

        var infoCol = new StackPanel { Spacing = 4 };
        infoCol.Children.Add(nameText);
        infoCol.Children.Add(
            new TextBlock
            {
                Text = metaLine,
                FontSize = 11,
                TextWrapping = TextWrapping.Wrap,
            }
        );
        infoCol.Children.Add(renameBox);
        infoCol.Children.Add(btnRow);

        var grid = new Grid { ColumnSpacing = 12 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(thumbBorder, 0);
        Grid.SetColumn(infoCol, 1);
        grid.Children.Add(thumbBorder);
        grid.Children.Add(infoCol);

        var card = new Border
        {
            CornerRadius = new CornerRadius(12),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10),
            Child = grid,
        };
        if (Application.Current.Resources.TryGetValue("GlassRaisedBrush", out var bg) && bg is Brush bgBrush)
        {
            card.Background = bgBrush;
        }
        if (Application.Current.Resources.TryGetValue("GlassHairlineBrush", out var brd) && brd is Brush brdBrush)
        {
            card.BorderBrush = brdBrush;
        }

        AutomationProperties.SetName(card, $"{entry.DisplayName}. {metaLine}");
        return card;
    }
}
