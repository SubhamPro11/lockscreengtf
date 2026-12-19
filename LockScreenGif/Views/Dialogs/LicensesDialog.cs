using System.Diagnostics;
using System.IO;
using System.Text.Json;
using Microsoft.UI.Text;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace LockscreenGif.Views.Dialogs;

/// <summary>
/// Dialog displaying bundled third-party components, versions, licenses, GPL/AGPL flags,
/// source URLs, and bundled license / written source offer files loaded from THIRD_PARTY.json.
/// </summary>
internal static class LicensesDialog
{
    private sealed record ThirdPartyManifest(List<ThirdPartyComponent>? Components);

    private sealed record ThirdPartyComponent(
        string Name,
        string BinaryPath,
        string Version,
        string License,
        string? LicenseFile,
        string? SourceOfferFile,
        string? SourceUrl,
        string? GplOrAgplBuildOptions,
        string? VerificationStatus
    );

    public static async Task ShowAsync(XamlRoot root)
    {
        var scrollViewer = new ScrollViewer
        {
            MaxHeight = 460,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Margin = new Thickness(0, 8, 0, 8),
        };

        var container = new StackPanel { Spacing = 14, MaxWidth = 540 };
        var components = LoadComponents();

        if (components.Count == 0)
        {
            container.Children.Add(
                new TextBlock { Text = "Could not load THIRD_PARTY.json from the application folder.", TextWrapping = TextWrapping.Wrap }
            );
        }
        else
        {
            foreach (var c in components)
            {
                container.Children.Add(BuildComponentCard(c));
            }
        }

        scrollViewer.Content = container;

        var dialog = new ContentDialog
        {
            XamlRoot = root,
            Title = "Licenses and components",
            Content = scrollViewer,
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Close,
        };

        await dialog.ShowAsync();
    }

    private static List<ThirdPartyComponent> LoadComponents()
    {
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "THIRD_PARTY.json");
            if (!File.Exists(path))
            {
                return [];
            }

            var json = File.ReadAllText(path);
            var manifest = JsonSerializer.Deserialize<ThirdPartyManifest>(
                json,
                new JsonSerializerOptions { PropertyNameCaseInsensitive = true }
            );
            return manifest?.Components ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static Border BuildComponentCard(ThirdPartyComponent c)
    {
        var card = new Border
        {
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(14, 12, 14, 12),
        };

        if (Application.Current.Resources.TryGetValue("GlassSurfaceSubtleBrush", out var bg) && bg is Brush bgb)
        {
            card.Background = bgb;
        }
        if (Application.Current.Resources.TryGetValue("GlassBorderRimBrush", out var border) && border is Brush bb)
        {
            card.BorderBrush = bb;
        }

        var primaryFg = Application.Current.Resources.TryGetValue("GlassTextPrimaryBrush", out var pfg) ? pfg as Brush : null;
        var secondaryFg = Application.Current.Resources.TryGetValue("GlassTextSecondaryBrush", out var sfg) ? sfg as Brush : null;
        var monoFg = Application.Current.Resources.TryGetValue("GlassTextMonospaceBrush", out var mfg) ? mfg as Brush : null;
        var accentFg =
            (
                Application.Current.Resources.TryGetValue("GlassEmberBrush", out var ember)
                || Application.Current.Resources.TryGetValue("GlassAccentBrassBrush", out ember)
            )
                ? ember as Brush
                : null;

        var cardStack = new StackPanel { Spacing = 6 };

        var headerGrid = new Grid { ColumnSpacing = 8 };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleText = new TextBlock
        {
            Text = $"{c.Name} ({c.Version})",
            FontWeight = FontWeights.SemiBold,
            FontSize = 14,
            TextWrapping = TextWrapping.Wrap,
        };
        if (primaryFg is not null)
        {
            titleText.Foreground = primaryFg;
        }
        Grid.SetColumn(titleText, 0);
        headerGrid.Children.Add(titleText);

        var badge = new Border
        {
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(8, 2, 8, 2),
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Top,
        };
        if (Application.Current.Resources.TryGetValue("GlassSurfaceElevatedBrush", out var bbg) && bbg is Brush bbgBrush)
        {
            badge.Background = bbgBrush;
        }
        if (Application.Current.Resources.TryGetValue("GlassBorderRimBrush", out var bbr) && bbr is Brush bbrBrush)
        {
            badge.BorderBrush = bbrBrush;
        }
        var badgeText = new TextBlock
        {
            Text = c.License,
            FontSize = 11,
            FontWeight = FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        };
        if (accentFg is not null)
        {
            badgeText.Foreground = accentFg;
        }
        badge.Child = badgeText;
        Grid.SetColumn(badge, 1);
        headerGrid.Children.Add(badge);
        cardStack.Children.Add(headerGrid);

        void AddDetail(string label, string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return;
            }
            var tb = new TextBlock
            {
                Text = $"{label}: {value}",
                FontSize = 12,
                TextWrapping = TextWrapping.Wrap,
            };
            if (secondaryFg is not null)
            {
                tb.Foreground = secondaryFg;
            }
            cardStack.Children.Add(tb);
        }

        AddDetail("Path", c.BinaryPath);
        AddDetail("GPL / AGPL build options", c.GplOrAgplBuildOptions);
        AddDetail("Status", c.VerificationStatus);

        var linksRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 14,
            Margin = new Thickness(0, 2, 0, 0),
        };

        if (!string.IsNullOrWhiteSpace(c.SourceUrl) && Uri.TryCreate(c.SourceUrl, UriKind.Absolute, out var sourceUri))
        {
            var srcLink = new HyperlinkButton
            {
                Content = "Source",
                NavigateUri = sourceUri,
                Padding = new Thickness(0),
                FontSize = 11,
            };
            if (monoFg is not null)
            {
                srcLink.Foreground = monoFg;
            }
            linksRow.Children.Add(srcLink);
        }

        void AddBundledFileLink(string label, string? relativePath)
        {
            if (string.IsNullOrWhiteSpace(relativePath))
            {
                return;
            }
            var fullPath = Path.Combine(AppContext.BaseDirectory, relativePath.Replace('/', Path.DirectorySeparatorChar));
            var btn = new HyperlinkButton
            {
                Content = label,
                Padding = new Thickness(0),
                FontSize = 11,
            };
            if (monoFg is not null)
            {
                btn.Foreground = monoFg;
            }
            btn.Click += (_, _) =>
            {
                try
                {
                    if (File.Exists(fullPath))
                    {
                        Process.Start(new ProcessStartInfo { FileName = fullPath, UseShellExecute = true });
                    }
                }
                catch { }
            };
            linksRow.Children.Add(btn);
        }

        AddBundledFileLink("License file", c.LicenseFile);
        AddBundledFileLink("Written source offer", c.SourceOfferFile);

        if (linksRow.Children.Count > 0)
        {
            cardStack.Children.Add(linksRow);
        }

        card.Child = cardStack;
        return card;
    }
}
