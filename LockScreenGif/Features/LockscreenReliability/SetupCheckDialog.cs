using System;
using System.Threading;
using System.Threading.Tasks;
using LockscreenGif.Helpers;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Windows.ApplicationModel.DataTransfer;
using Windows.System;

namespace LockscreenGif.Features.LockscreenReliability;

public sealed class SetupCheckDialog : ContentDialog
{
    private readonly LockscreenSetupCheckService _service;
    private readonly TextBlock _summaryText;
    private readonly ProgressRing _spinner;
    private readonly StackPanel _rowsPanel;
    private readonly Button _recheckButton;
    private readonly Button _copyButton;
    private CancellationTokenSource? _cts;
    private SetupCheckSummary? _latestSummary;

    public SetupCheckDialog(LockscreenSetupCheckService service)
    {
        _service = service;
        Title = "Setup & Compatibility Check";
        CloseButtonText = "Close";

        if (Application.Current.Resources.TryGetValue("GlassDialogStyle", out var dialogStyle) && dialogStyle is Style s)
        {
            Style = s;
        }

        _summaryText = new TextBlock
        {
            Text = "Running read-only setup checks…",
            FontSize = 14,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        };

        _spinner = new ProgressRing
        {
            Width = 18,
            Height = 18,
            IsActive = true,
        };

        var summaryRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        summaryRow.Children.Add(_spinner);
        summaryRow.Children.Add(_summaryText);

        _rowsPanel = new StackPanel { Spacing = 8 };
        var scroller = new ScrollViewer
        {
            MaxHeight = 360,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = _rowsPanel,
        };

        _recheckButton = new Button { Content = "Re-check" };
        _recheckButton.Click += async (_, _) => await RunChecksAsync();

        _copyButton = new Button { Content = "Copy results", IsEnabled = false };
        _copyButton.Click += (_, _) =>
        {
            if (_latestSummary == null)
            {
                return;
            }

            var pkg = new DataPackage();
            pkg.SetText(LockscreenSetupCheckService.FormatRedactedReport(_latestSummary));
            Clipboard.SetContent(pkg);
            _copyButton.Content = "Copied";
        };

        var actionsRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        actionsRow.Children.Add(_recheckButton);
        actionsRow.Children.Add(_copyButton);

        var root = new StackPanel { Spacing = 12, MinWidth = 460 };
        root.Children.Add(summaryRow);
        root.Children.Add(scroller);
        root.Children.Add(actionsRow);

        Content = root;
        Opened += async (_, _) => await RunChecksAsync();
        Closed += (_, _) =>
        {
            _cts?.Cancel();
            _cts?.Dispose();
            _cts = null;
        };
    }

    private async Task RunChecksAsync()
    {
        _cts?.Cancel();
        _cts?.Dispose();
        _cts = new CancellationTokenSource();
        var ct = _cts.Token;

        _spinner.IsActive = true;
        _spinner.Visibility = Visibility.Visible;
        _recheckButton.IsEnabled = false;
        _copyButton.IsEnabled = false;
        _copyButton.Content = "Copy results";
        _summaryText.Text = "Running read-only setup checks…";
        _rowsPanel.Children.Clear();

        try
        {
            var summary = await _service.RunAllChecksAsync(ct);
            if (ct.IsCancellationRequested)
            {
                return;
            }

            _latestSummary = summary;
            _summaryText.Text = summary.SummaryText;
            _copyButton.IsEnabled = true;

            foreach (var item in summary.Items)
            {
                _rowsPanel.Children.Add(BuildRow(item));
            }
        }
        catch (OperationCanceledException) { }
        catch
        {
            _summaryText.Text = "Setup check could not complete. Try Re-check.";
        }
        finally
        {
            _spinner.IsActive = false;
            _spinner.Visibility = Visibility.Collapsed;
            _recheckButton.IsEnabled = true;
        }
    }

    private static Border BuildRow(SetupCheckItem item)
    {
        var glyph = item.Status switch
        {
            SetupCheckStatus.Pass => "\uE73E",
            SetupCheckStatus.NeedsAttention => "\uE7BA",
            SetupCheckStatus.CannotContinue => "\uEA39",
            _ => "\uE9CE",
        };

        var iconBrushKey = item.Status switch
        {
            SetupCheckStatus.Pass => "StatusSuccessIconBrush",
            SetupCheckStatus.NeedsAttention => "GlassPrimaryBrush",
            SetupCheckStatus.CannotContinue => "GlassEmberBrush",
            _ => "GlassTextSecondaryBrush",
        };

        var icon = new FontIcon
        {
            Glyph = glyph,
            FontSize = 15,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, 2, 0, 0),
        };
        if (Application.Current.Resources.TryGetValue(iconBrushKey, out var b) && b is Brush brush)
        {
            icon.Foreground = brush;
        }

        var titleRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
        titleRow.Children.Add(
            new TextBlock
            {
                Text = item.Title,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                TextWrapping = TextWrapping.Wrap,
            }
        );
        titleRow.Children.Add(
            new TextBlock
            {
                Text = $"[{item.StatusLabel}]",
                FontSize = 11,
                VerticalAlignment = VerticalAlignment.Center,
            }
        );

        var textCol = new StackPanel { Spacing = 2 };
        textCol.Children.Add(titleRow);
        textCol.Children.Add(
            new TextBlock
            {
                Text = item.Explanation,
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            }
        );

        if (!string.IsNullOrWhiteSpace(item.FixActionLabel) && !string.IsNullOrWhiteSpace(item.FixActionTarget))
        {
            var fixBtn = new HyperlinkButton { Content = item.FixActionLabel, Padding = new Thickness(0) };
            var target = item.FixActionTarget;
            fixBtn.Click += async (_, _) =>
            {
                if (Uri.TryCreate(target, UriKind.Absolute, out var uri))
                {
                    await Launcher.LaunchUriAsync(uri);
                }
            };
            textCol.Children.Add(fixBtn);
        }

        var grid = new Grid { ColumnSpacing = 10 };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(textCol, 1);
        grid.Children.Add(icon);
        grid.Children.Add(textCol);

        var border = new Border
        {
            CornerRadius = new CornerRadius(10),
            BorderThickness = new Thickness(1),
            Padding = new Thickness(10, 8, 10, 8),
            Child = grid,
        };
        if (Application.Current.Resources.TryGetValue("GlassSubtleBrush", out var bg) && bg is Brush bgBrush)
        {
            border.Background = bgBrush;
        }
        if (Application.Current.Resources.TryGetValue("GlassHairlineBrush", out var brd) && brd is Brush brdBrush)
        {
            border.BorderBrush = brdBrush;
        }

        AutomationProperties.SetName(border, $"{item.Title}, {item.StatusLabel}. {item.Explanation}");
        return border;
    }
}
