using System;
using LockscreenGif.Services.Analytics;
using LockscreenGif.ViewModels;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace LockscreenGif.Views;

public sealed partial class SettingsPage : Page
{
    public SettingsViewModel ViewModel { get; } = App.GetService<SettingsViewModel>();
    public string AppVersion
    {
        get
        {
            var raw = LockscreenGif.Helpers.BuildInfo.ShortVersion;
            var dashIdx = raw.IndexOf('-');
            if (dashIdx > 0)
            {
                raw = raw[..dashIdx];
            }
            return $"Version {raw}";
        }
    }
    private AnalyticsService? _analytics;
    private bool _updatingToggle;

    public SettingsPage()
    {
        InitializeComponent();
        _analytics = App.GetService<AnalyticsService>();
        RefreshPreference();
        InitializeWindowsImageFeatureSettings();
        UpdateThemeButtons(ViewModel.ElementTheme);
    }

    private async void ThemeOption_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button button && button.Tag is string tag && Enum.TryParse<ElementTheme>(tag, out var theme))
        {
            await ViewModel.SetThemeAsync(theme);
            UpdateThemeButtons(theme);
        }
    }

    private void UpdateThemeButtons(ElementTheme currentTheme)
    {
        ApplyThemeButtonState(ThemeLightButton, currentTheme == ElementTheme.Light);
        ApplyThemeButtonState(ThemeDarkButton, currentTheme == ElementTheme.Dark);
        ApplyThemeButtonState(ThemeDefaultButton, currentTheme == ElementTheme.Default);
    }

    private static void ApplyThemeButtonState(Button? button, bool isSelected)
    {
        if (button == null)
        {
            return;
        }

        button.Style = (Style)Application.Current.Resources[isSelected ? "MaterialFilledButtonStyle" : "MaterialTextButtonStyle"];
    }

    private void RefreshPreference()
    {
        _updatingToggle = true;
        AnalyticsToggle.IsOn = _analytics?.IsEnabled == true;
        AnalyticsToggle.IsEnabled = _analytics?.IsConfigured == true;
        _updatingToggle = false;
        if (_analytics?.IsConfigured != true)
        {
            AnalyticsStatus.Title = "Analytics is not configured in this build";
            AnalyticsStatus.IsOpen = true;
        }
    }

    private void AnalyticsToggle_Toggled(object sender, RoutedEventArgs args)
    {
        if (_updatingToggle || _analytics is null)
        {
            return;
        }

        AnalyticsSettingsError.IsOpen = !_analytics.SetEnabled(AnalyticsToggle.IsOn);
        RefreshPreference();
    }

    private async void ViewLicenses_Click(object sender, RoutedEventArgs args)
    {
        if (XamlRoot is not null)
        {
            await Dialogs.LicensesDialog.ShowAsync(XamlRoot);
        }
    }

    private static readonly System.Net.Http.HttpClient UpdateHttpClient = CreateUpdateHttpClient();

    private static System.Net.Http.HttpClient CreateUpdateHttpClient()
    {
        var client = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LockscreenGif");
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        return client;
    }

    private string? _latestReleaseUrl;
    private string? _latestDownloadUrl;
    private string? _latestAssetName;

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        UpdateStatusInfoBar.IsOpen = false;
        UpdateActionsPanel.Visibility = Visibility.Collapsed;
        DownloadUpdateButton.Visibility = Visibility.Collapsed;
        _latestReleaseUrl = null;
        _latestDownloadUrl = null;
        _latestAssetName = null;
        try
        {
            var isBeta = ReleaseChannelComboBox.SelectedIndex == 1;
            var channel = isBeta ? "Beta" : "Stable";
            var endpoint = isBeta
                ? "https://api.github.com/repos/SubhamPro11/lockscreengtf/releases?per_page=1"
                : "https://api.github.com/repos/SubhamPro11/lockscreengtf/releases/latest";

            var json = await UpdateHttpClient.GetStringAsync(endpoint);
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            var release = doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array ? doc.RootElement[0] : doc.RootElement;

            var tagName = release.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() : null;
            _latestReleaseUrl = release.TryGetProperty("html_url", out var htmlProp) ? htmlProp.GetString() : null;
            (_latestDownloadUrl, _latestAssetName) = ExtractPreferredDownloadAsset(release);
            var releaseVersion = ExtractReleaseVersion(release, tagName);
            var currentRaw = LockscreenGif.Helpers.BuildInfo.ShortVersion.Split('-')[0];

            var hasUpdate =
                Version.TryParse(releaseVersion, out var latestVer)
                && Version.TryParse(currentRaw, out var currentVer)
                && latestVer > currentVer;

            if (hasUpdate)
            {
                UpdateStatusInfoBar.Title = $"Update available: v{releaseVersion}";
                UpdateStatusInfoBar.Message =
                    $"A newer {channel} release ({tagName ?? $"v{releaseVersion}"}) is available. Current: v{currentRaw}.";
                UpdateStatusInfoBar.Severity = InfoBarSeverity.Informational;
                if (!string.IsNullOrWhiteSpace(_latestDownloadUrl))
                {
                    DownloadUpdateButton.Visibility = Visibility.Visible;
                }
            }
            else
            {
                UpdateStatusInfoBar.Title = "You are on the latest version";
                UpdateStatusInfoBar.Message = $"LockscreenGif v{currentRaw} is currently up to date on the {channel} channel.";
                UpdateStatusInfoBar.Severity = InfoBarSeverity.Success;
            }
            UpdateActionsPanel.Visibility = Visibility.Visible;
            UpdateStatusInfoBar.IsOpen = true;
        }
        catch (Exception ex)
        {
            Logger.Error("Update check failed", ex);
            UpdateStatusInfoBar.Title = "Update check failed";
            UpdateStatusInfoBar.Message = ex.Message;
            UpdateStatusInfoBar.Severity = InfoBarSeverity.Error;
            UpdateStatusInfoBar.IsOpen = true;
        }
        finally
        {
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private async void DownloadUpdate_Click(object sender, RoutedEventArgs e)
    {
        if (string.IsNullOrWhiteSpace(_latestDownloadUrl))
        {
            return;
        }

        DownloadUpdateButton.IsEnabled = false;
        try
        {
            var downloadsDir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Downloads");
            Directory.CreateDirectory(downloadsDir);
            var fileName = string.IsNullOrWhiteSpace(_latestAssetName) ? "LockscreenGif-update.msi" : _latestAssetName;
            var destPath = Path.Combine(downloadsDir, fileName);

            UpdateStatusInfoBar.Title = "Downloading update…";
            UpdateStatusInfoBar.Message = $"Downloading {fileName} to Downloads…";
            UpdateStatusInfoBar.Severity = InfoBarSeverity.Informational;
            UpdateStatusInfoBar.IsOpen = true;

            using var downloadClient = new System.Net.Http.HttpClient { Timeout = TimeSpan.FromMinutes(5) };
            downloadClient.DefaultRequestHeaders.UserAgent.ParseAdd("LockscreenGif");
            await using (var remote = await downloadClient.GetStreamAsync(_latestDownloadUrl))
            await using (var local = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                await remote.CopyToAsync(local);
            }

            UpdateStatusInfoBar.Title = "Update downloaded";
            UpdateStatusInfoBar.Message = $"Saved to {destPath}. Launching installer…";
            UpdateStatusInfoBar.Severity = InfoBarSeverity.Success;
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(destPath) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.Error("Update download failed", ex);
            UpdateStatusInfoBar.Title = "Download failed";
            UpdateStatusInfoBar.Message = ex.Message;
            UpdateStatusInfoBar.Severity = InfoBarSeverity.Error;
        }
        finally
        {
            DownloadUpdateButton.IsEnabled = true;
        }
    }

    private void WhatsNew_Click(object sender, RoutedEventArgs e)
    {
        var url = string.IsNullOrWhiteSpace(_latestReleaseUrl)
            ? "https://github.com/SubhamPro11/lockscreengtf/releases"
            : _latestReleaseUrl;
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception ex)
        {
            Logger.Error("Failed to open release notes URL", ex);
        }
    }

    private static (string? Url, string? Name) ExtractPreferredDownloadAsset(System.Text.Json.JsonElement release)
    {
        string? zipUrl = null;
        string? zipName = null;
        if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
                {
                    continue;
                }
                if (name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
                {
                    return (url, name);
                }
                if (zipUrl == null && name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    zipUrl = url;
                    zipName = name;
                }
            }
        }
        return (zipUrl, zipName);
    }

    private static string? ExtractReleaseVersion(System.Text.Json.JsonElement release, string? tagName)
    {
        if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (!string.IsNullOrWhiteSpace(name))
                {
                    var match = System.Text.RegularExpressions.Regex.Match(name, @"LockscreenGif-(\d+\.\d+\.\d+)");
                    if (match.Success)
                    {
                        return match.Groups[1].Value;
                    }
                }
            }
        }

        if (!string.IsNullOrWhiteSpace(tagName))
        {
            var match = System.Text.RegularExpressions.Regex.Match(tagName, @"(\d+\.\d+\.\d+)");
            if (match.Success)
            {
                return match.Groups[1].Value;
            }
        }

        return null;
    }
}
