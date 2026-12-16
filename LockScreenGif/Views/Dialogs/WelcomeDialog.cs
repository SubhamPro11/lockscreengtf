using LockscreenGif.Contracts.Services;
using LockscreenGif.Core.Features.Theme;
using LockscreenGif.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LockscreenGif.Views.Dialogs;

internal static class WelcomeDialog
{
    public static async Task ShowAsync(XamlRoot xamlRoot)
    {
        var step = 0;
        var themeService = App.GetService<IThemeSelectorService>();
        var nav = App.GetService<INavigationService>();

        var titleText = new TextBlock
        {
            FontSize = 20,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextWrapping = TextWrapping.Wrap,
        };
        var bodyText = new TextBlock { FontSize = 14, TextWrapping = TextWrapping.Wrap };
        var stepContent = new StackPanel { Spacing = 12, Width = 420 };
        var themeSelector = new ComboBox { HorizontalAlignment = HorizontalAlignment.Stretch };
        foreach (
            var id in new[]
            {
                AppThemeId.System,
                AppThemeId.Ember,
                AppThemeId.Paper,
                AppThemeId.Midnight,
                AppThemeId.Forest,
                AppThemeId.Mono,
            }
        )
        {
            themeSelector.Items.Add(new ComboBoxItem { Content = id.ToString(), Tag = id });
        }
        themeSelector.SelectedIndex = 0;
        themeSelector.SelectionChanged += async (_, _) =>
        {
            if (themeSelector.SelectedItem is ComboBoxItem item && item.Tag is AppThemeId id)
            {
                await themeService.ApplyAppearanceAsync(themeService.Settings with { Theme = id });
            }
        };

        var dialog = new ContentDialog
        {
            Title = "Welcome to LockscreenGif",
            Content = stepContent,
            PrimaryButtonText = "Next",
            CloseButtonText = "Skip",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = xamlRoot,
        };

        void RenderStep()
        {
            stepContent.Children.Clear();
            stepContent.Children.Add(titleText);
            stepContent.Children.Add(bodyText);

            if (step == 0)
            {
                titleText.Text = "1 of 3 · Animated lockscreens & wallpapers";
                bodyText.Text =
                    "Trim GIFs or videos into smooth Windows lockscreen animations, or run live desktop wallpapers behind your icons.";
                dialog.PrimaryButtonText = "Next";
            }
            else if (step == 1)
            {
                titleText.Text = "2 of 3 · Pick a theme";
                bodyText.Text = "Choose a warm, calm palette that switches live without restarting.";
                stepContent.Children.Add(themeSelector);
                dialog.PrimaryButtonText = "Next";
            }
            else
            {
                titleText.Text = "3 of 3 · Ready to start";
                bodyText.Text = "Pick your first GIF or video file, or press Ctrl+K anytime to open the Command Palette.";
                dialog.PrimaryButtonText = "Choose a file";
            }
        }

        dialog.PrimaryButtonClick += (_, args) =>
        {
            if (step < 2)
            {
                args.Cancel = true;
                step++;
                RenderStep();
            }
            else
            {
                nav.NavigateTo(typeof(MainViewModel).FullName!, "Choose");
            }
        };

        RenderStep();
        await dialog.ShowAsync();
    }
}
