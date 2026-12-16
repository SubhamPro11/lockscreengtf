using LockscreenGif.Contracts.Services;
using LockscreenGif.Core.Features.CloudGallery;
using LockscreenGif.Core.Features.Theme;
using LockscreenGif.Features.CloudGallery.ViewModels;
using LockscreenGif.Features.DesktopWallpaper.Models;
using LockscreenGif.Features.DesktopWallpaper.Services;
using LockscreenGif.Features.DesktopWallpaper.ViewModels;
using LockscreenGif.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;

namespace LockscreenGif.Views.Dialogs;

internal static class CommandPaletteDialog
{
    private sealed record PaletteAction(string Title, string Category, Func<Task> Execute);

    public static async Task ShowAsync(XamlRoot xamlRoot)
    {
        var actions = BuildAvailableActions();
        var filtered = new List<PaletteAction>(actions);

        var searchBox = new TextBox { PlaceholderText = "Type a command or page name…", Margin = new Thickness(0, 0, 0, 8) };
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(searchBox, "Search commands");

        var listView = new ListView
        {
            Height = 280,
            SelectionMode = ListViewSelectionMode.Single,
            ItemsSource = filtered.Select(a => $"{a.Category}: {a.Title}").ToList(),
        };
        if (filtered.Count > 0)
        {
            listView.SelectedIndex = 0;
        }
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(listView, "Available commands");

        var panel = new StackPanel { Spacing = 8, Width = 440 };
        panel.Children.Add(searchBox);
        panel.Children.Add(listView);

        var dialog = new ContentDialog
        {
            Title = "Command Palette",
            Content = panel,
            PrimaryButtonText = "Run",
            CloseButtonText = "Close",
            DefaultButton = ContentDialogButton.Primary,
            XamlRoot = xamlRoot,
        };

        void RefreshFilter()
        {
            var q = searchBox.Text.Trim();
            filtered = string.IsNullOrEmpty(q)
                ? [.. actions]
                : actions
                    .Where(a =>
                        a.Title.Contains(q, StringComparison.OrdinalIgnoreCase)
                        || a.Category.Contains(q, StringComparison.OrdinalIgnoreCase)
                    )
                    .ToList();
            listView.ItemsSource = filtered.Select(a => $"{a.Category}: {a.Title}").ToList();
            if (filtered.Count > 0)
            {
                listView.SelectedIndex = 0;
            }
        }

        searchBox.TextChanged += (_, _) => RefreshFilter();
        searchBox.KeyDown += (_, args) =>
        {
            if (args.Key == Windows.System.VirtualKey.Down && filtered.Count > 0)
            {
                listView.Focus(FocusState.Keyboard);
                args.Handled = true;
            }
        };

        PaletteAction? chosen = null;
        listView.DoubleTapped += (_, _) =>
        {
            if (listView.SelectedIndex >= 0 && listView.SelectedIndex < filtered.Count)
            {
                chosen = filtered[listView.SelectedIndex];
                dialog.Hide();
            }
        };

        var result = await dialog.ShowAsync();
        if (result == ContentDialogResult.Primary && listView.SelectedIndex >= 0 && listView.SelectedIndex < filtered.Count)
        {
            chosen = filtered[listView.SelectedIndex];
        }

        if (chosen is not null)
        {
            await chosen.Execute();
        }
    }

    private static List<PaletteAction> BuildAvailableActions()
    {
        var nav = App.GetService<INavigationService>();
        var pageService = App.GetService<IPageService>();
        var themeService = App.GetService<IThemeSelectorService>();
        var wallpaperEngine = App.GetService<IWallpaperEngineService>();
        var cloudSettings = App.GetService<CloudSettingsStore>().Load();

        var list = new List<PaletteAction>();

        void AddPage(string title, Type vmType)
        {
            if (pageService.ContainsKey(vmType.FullName!))
            {
                list.Add(
                    new PaletteAction(
                        title,
                        "Navigate",
                        () =>
                        {
                            nav.NavigateTo(vmType.FullName!, clearNavigation: true);
                            return Task.CompletedTask;
                        }
                    )
                );
            }
        }

        AddPage("Home", typeof(HomeViewModel));
        AddPage("Lockscreen", typeof(MainViewModel));
        AddPage("Desktop wallpaper", typeof(DesktopWallpaperViewModel));
        if (cloudSettings.ShowCloudSection)
        {
            AddPage("Cloud gallery", typeof(CloudGalleryViewModel));
        }
        AddPage("Diagnostics", typeof(DiagnosticsViewModel));
        AddPage("Settings", typeof(SettingsViewModel));

        if (pageService.ContainsKey(typeof(MainViewModel).FullName!))
        {
            list.Add(
                new PaletteAction(
                    "Choose a file for lockscreen",
                    "Action",
                    () =>
                    {
                        nav.NavigateTo(typeof(MainViewModel).FullName!, "Choose");
                        return Task.CompletedTask;
                    }
                )
            );
        }

        if (wallpaperEngine.IsRunning || wallpaperEngine.Status is WallpaperEngineStatus.Running or WallpaperEngineStatus.Paused)
        {
            var isPaused = wallpaperEngine.Status == WallpaperEngineStatus.Paused;
            list.Add(
                new PaletteAction(
                    isPaused ? "Resume desktop wallpaper" : "Pause desktop wallpaper",
                    "Wallpaper",
                    () => isPaused ? wallpaperEngine.ResumeAsync() : wallpaperEngine.PauseAsync()
                )
            );
        }

        foreach (
            var themeId in new[]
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
            list.Add(
                new PaletteAction(
                    $"Switch theme to {themeId}",
                    "Appearance",
                    () => themeService.ApplyAppearanceAsync(themeService.Settings with { Theme = themeId })
                )
            );
        }

        return list;
    }
}
