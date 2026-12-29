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
        InitializeAppearanceSettings();
        Loaded += SettingsPage_Loaded;
        InitializeCloudSettings();
    }

    private void SettingsPage_Loaded(object sender, RoutedEventArgs e)
    {
        if (
            Helpers.MotionHelper.ShouldRunFirstVisitEntrance(typeof(SettingsPage))
            && Content is ScrollViewer sv
            && sv.Content is Panel root
        )
        {
            Helpers.MotionHelper.AnimateStaggerGroup(root.Children.Cast<UIElement>().ToArray());
        }
    }

    private void InitializeAppearanceSettings()
    {
        var themeService = App.GetService<Contracts.Services.IThemeSelectorService>();
        var settings = themeService.Settings;

        _updatingToggle = true;
        try
        {
            BuildThemeCards(settings.Theme);
            BuildAccentSwatches(settings.AccentId);

            SelectComboByTag(DensityCombo, settings.Density.ToString());
            SelectComboByTag(ReduceTransparencyCombo, settings.ReduceTransparency.ToString());
            SelectComboByTag(ReduceMotionCombo, settings.ReduceMotion.ToString());
            AccentFromMediaToggle.IsOn = settings.AccentFromMedia;
            var appData = System.IO.Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LockscreenGif"
            );
            NotifyUnfocusedToggle.IsOn = new Core.Features.Theme.WindowStateStore(appData).Load().NotifyWhenUnfocused;
        }
        finally
        {
            _updatingToggle = false;
        }
    }

    private void BuildThemeCards(Core.Features.Theme.AppThemeId activeTheme)
    {
        ThemeCardsPanel.Children.Clear();
        var items = new (Core.Features.Theme.AppThemeId Id, string Label, Core.Features.Theme.ThemeTokens Preview)[]
        {
            (Core.Features.Theme.AppThemeId.System, "System", Core.Features.Theme.ThemePaletteCatalog.EmberBase),
            (Core.Features.Theme.AppThemeId.Ember, "Ember", Core.Features.Theme.ThemePaletteCatalog.EmberBase),
            (Core.Features.Theme.AppThemeId.Paper, "Paper", Core.Features.Theme.ThemePaletteCatalog.PaperBase),
            (Core.Features.Theme.AppThemeId.Midnight, "Midnight", Core.Features.Theme.ThemePaletteCatalog.MidnightBase),
            (Core.Features.Theme.AppThemeId.Forest, "Forest", Core.Features.Theme.ThemePaletteCatalog.ForestBase),
            (Core.Features.Theme.AppThemeId.Mono, "Mono", Core.Features.Theme.ThemePaletteCatalog.MonoBase),
        };

        foreach (var (id, label, preview) in items)
        {
            var isSelected = id == activeTheme;
            var swatchRow = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                HorizontalAlignment = HorizontalAlignment.Center,
            };
            swatchRow.Children.Add(MakePreviewDot(preview.Surface0));
            swatchRow.Children.Add(MakePreviewDot(preview.Surface1));
            swatchRow.Children.Add(MakePreviewDot(preview.Accent));

            var stack = new StackPanel { Spacing = 6, HorizontalAlignment = HorizontalAlignment.Center };
            stack.Children.Add(swatchRow);
            stack.Children.Add(
                new TextBlock
                {
                    Text = label,
                    FontSize = 12,
                    FontWeight = isSelected ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                    HorizontalAlignment = HorizontalAlignment.Center,
                }
            );

            var btn = new Button
            {
                Tag = id,
                Content = stack,
                Padding = new Thickness(12, 8, 12, 8),
                MinWidth = 88,
                Style = (Style)Application.Current.Resources[isSelected ? "MaterialFilledButtonStyle" : "MaterialOutlinedButtonStyle"],
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, $"{label} theme");
            btn.Click += ThemeCard_Click;
            ThemeCardsPanel.Children.Add(btn);
        }
    }

    private void BuildAccentSwatches(string activeAccentId)
    {
        AccentSwatchesPanel.Children.Clear();
        foreach (var swatch in Core.Features.Theme.ThemePaletteCatalog.AccentSwatches)
        {
            var isSelected = string.Equals(swatch.Id, activeAccentId, StringComparison.OrdinalIgnoreCase);
            var dot = new Border
            {
                Width = 24,
                Height = 24,
                CornerRadius = new CornerRadius(12),
                Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Services.ThemeSelectorService.ParseColor(swatch.DarkAccent)),
                BorderThickness = new Thickness(isSelected ? 2 : 1),
                BorderBrush = (Microsoft.UI.Xaml.Media.Brush)
                    Application.Current.Resources[isSelected ? "TextPrimaryBrush" : "BorderBrushToken"],
            };

            var btn = new Button
            {
                Tag = swatch.Id,
                Content = dot,
                Padding = new Thickness(6),
                MinWidth = 44,
                MinHeight = 44,
                Style = (Style)Application.Current.Resources["MaterialTextButtonStyle"],
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, $"{swatch.DisplayName} accent");
            ToolTipService.SetToolTip(btn, swatch.DisplayName);
            btn.Click += AccentSwatch_Click;
            AccentSwatchesPanel.Children.Add(btn);
        }
    }

    private static Border MakePreviewDot(string hex) =>
        new()
        {
            Width = 12,
            Height = 12,
            CornerRadius = new CornerRadius(6),
            Background = new Microsoft.UI.Xaml.Media.SolidColorBrush(Services.ThemeSelectorService.ParseColor(hex)),
        };

    private static void SelectComboByTag(ComboBox combo, string tag)
    {
        foreach (var item in combo.Items.OfType<ComboBoxItem>())
        {
            if (string.Equals(item.Tag as string, tag, StringComparison.Ordinal))
            {
                combo.SelectedItem = item;
                return;
            }
        }
        if (combo.Items.Count > 0)
        {
            combo.SelectedIndex = 0;
        }
    }

    private async void ThemeCard_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button btn && btn.Tag is Core.Features.Theme.AppThemeId themeId)
            {
                var themeService = App.GetService<Contracts.Services.IThemeSelectorService>();
                await themeService.ApplyAppearanceAsync(themeService.Settings with { Theme = themeId });
                InitializeAppearanceSettings();
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Failed to switch theme: {ex.Message}");
        }
    }

    private async void AccentSwatch_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (sender is Button btn && btn.Tag is string accentId)
            {
                var themeService = App.GetService<Contracts.Services.IThemeSelectorService>();
                await themeService.ApplyAppearanceAsync(
                    themeService.Settings with
                    {
                        AccentId = accentId,
                        AccentFromMedia = false,
                        CustomAccentHex = null,
                    }
                );
                InitializeAppearanceSettings();
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Failed to switch accent: {ex.Message}");
        }
    }

    private async void AppearanceCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_updatingToggle)
        {
            return;
        }

        try
        {
            var themeService = App.GetService<Contracts.Services.IThemeSelectorService>();
            var density = Enum.TryParse<Core.Features.Theme.AppDensity>(
                (DensityCombo.SelectedItem as ComboBoxItem)?.Tag as string,
                out var d
            )
                ? d
                : themeService.Settings.Density;
            var rt = Enum.TryParse<Core.Features.Theme.AppOverrideMode>(
                (ReduceTransparencyCombo.SelectedItem as ComboBoxItem)?.Tag as string,
                out var rtv
            )
                ? rtv
                : themeService.Settings.ReduceTransparency;
            var rm = Enum.TryParse<Core.Features.Theme.AppOverrideMode>(
                (ReduceMotionCombo.SelectedItem as ComboBoxItem)?.Tag as string,
                out var rmv
            )
                ? rmv
                : themeService.Settings.ReduceMotion;

            await themeService.ApplyAppearanceAsync(
                themeService.Settings with
                {
                    Density = density,
                    ReduceTransparency = rt,
                    ReduceMotion = rm,
                }
            );
        }
        catch (Exception ex)
        {
            Logger.Warn($"Failed to update appearance options: {ex.Message}");
        }
    }

    private async void AccentFromMediaToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_updatingToggle)
        {
            return;
        }

        try
        {
            var themeService = App.GetService<Contracts.Services.IThemeSelectorService>();
            string? extractedHex = null;
            if (AccentFromMediaToggle.IsOn)
            {
                var lockService = App.GetService<Contracts.Services.ILockscreenService>();
                var wpService = App.GetService<Features.DesktopWallpaper.Services.IWallpaperEngineService>();
                var candidatePath =
                    lockService.CurrentSource?.Path ?? wpService.CurrentWallpaper?.ThumbnailPath ?? wpService.OriginalWallpaperPath;
                extractedHex = await Helpers.MediaAccentExtractor.TryExtractDominantHexAsync(candidatePath);
            }

            await themeService.ApplyAppearanceAsync(
                themeService.Settings with
                {
                    AccentFromMedia = AccentFromMediaToggle.IsOn,
                    CustomAccentHex = extractedHex,
                }
            );
        }
        catch (Exception ex)
        {
            Logger.Warn($"Failed to toggle media accent: {ex.Message}");
        }
    }

    private void NotifyUnfocusedToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_updatingToggle)
        {
            return;
        }

        var appData = System.IO.Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LockscreenGif");
        new Core.Features.Theme.WindowStateStore(appData).SetNotifyWhenUnfocused(NotifyUnfocusedToggle.IsOn);
    }

    private async void ShowWelcome_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (XamlRoot is not null)
            {
                await Dialogs.WelcomeDialog.ShowAsync(XamlRoot);
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Failed to open welcome dialog: {ex.Message}");
        }
    }

    private async void ResetAppearance_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            var themeService = App.GetService<Contracts.Services.IThemeSelectorService>();
            await themeService.ApplyAppearanceAsync(new Core.Features.Theme.ThemeSettings());
            InitializeAppearanceSettings();
        }
        catch (Exception ex)
        {
            Logger.Warn($"Failed to reset appearance: {ex.Message}");
        }
    }

    private void InitializeCloudSettings()
    {
        var store = App.GetService<LockscreenGif.Core.Features.CloudGallery.CloudSettingsStore>();
        var settings = store.Load();
        _updatingToggle = true;
        ShowCloudSectionToggle.IsOn = settings.ShowCloudSection;
        _updatingToggle = false;
        UpdateCloudCacheSummary();
        UpdateVideoCacheSummary();
    }

    private void UpdateCloudCacheSummary()
    {
        var bytes = App.GetService<LockscreenGif.Core.Features.CloudGallery.ICloudCatalogSource>().GetCacheSizeBytes();
        var mb = bytes / (1024.0 * 1024.0);
        CloudCacheSummaryText.Text = $"Browse and download curated animated lockscreens. Cached downloads: {mb:0.#} MB.";
    }

    private void UpdateVideoCacheSummary()
    {
        var bytes = new LockscreenGif.Core.Services.Encoding.VideoResultCache().GetTotalSizeBytes();
        var mb = bytes / (1024.0 * 1024.0);
        VideoCacheSummaryText.Text = $"Reuses preprocessed video results (up to 2 GB). Currently cached: {mb:0.#} MB.";
    }

    private void ClearVideoCache_Click(object sender, RoutedEventArgs e)
    {
        ClearVideoCacheButton.IsEnabled = false;
        try
        {
            new LockscreenGif.Core.Services.Encoding.VideoResultCache().Clear();
            UpdateVideoCacheSummary();
        }
        catch (Exception ex)
        {
            Logger.Warn($"Failed to clear video processing cache: {ex.Message}");
        }
        finally
        {
            ClearVideoCacheButton.IsEnabled = true;
        }
    }

    private void ShowCloudSectionToggle_Toggled(object sender, RoutedEventArgs e)
    {
        if (_updatingToggle)
        {
            return;
        }

        var store = App.GetService<LockscreenGif.Core.Features.CloudGallery.CloudSettingsStore>();
        var settings = store.Load();
        settings.ShowCloudSection = ShowCloudSectionToggle.IsOn;
        store.Save(settings);

        if (App.MainWindow.Content is ShellPage shell)
        {
            shell.RefreshCloudTabVisibility();
        }
    }

    private async void ClearCloudCache_Click(object sender, RoutedEventArgs e)
    {
        ClearCloudCacheButton.IsEnabled = false;
        try
        {
            await App.GetService<LockscreenGif.Core.Features.CloudGallery.ICloudCatalogSource>().ClearCacheAsync();
            UpdateCloudCacheSummary();
        }
        catch (Exception ex)
        {
            Logger.Warn($"Failed to clear cloud cache: {ex.Message}");
        }
        finally
        {
            ClearCloudCacheButton.IsEnabled = true;
        }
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
        try
        {
            if (XamlRoot is not null)
            {
                await Dialogs.LicensesDialog.ShowAsync(XamlRoot);
            }
        }
        catch (Exception ex)
        {
            Logger.Warn($"Failed to open licenses dialog: {ex.Message}");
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
    private string? _latestAssetDigest;
    private string? _latestSha256SumsUrl;
    private CancellationTokenSource? _downloadCts;

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        CheckUpdatesButton.IsEnabled = false;
        UpdateStatusInfoBar.IsOpen = false;
        UpdateStatusInfoBar.ActionButton = null;
        UpdateActionsPanel.Visibility = Visibility.Collapsed;
        DownloadUpdateButton.Visibility = Visibility.Collapsed;
        _latestReleaseUrl = null;
        _latestDownloadUrl = null;
        _latestAssetName = null;
        _latestAssetDigest = null;
        _latestSha256SumsUrl = null;
        try
        {
            var isBeta = ReleaseChannelComboBox.SelectedIndex == 1;
            var channel = isBeta ? "Beta" : "Stable";
            Logger.Info($"Update check started on {channel} channel.");
            var endpoint = isBeta
                ? "https://api.github.com/repos/SubhamPro11/lockscreengtf/releases?per_page=1"
                : "https://api.github.com/repos/SubhamPro11/lockscreengtf/releases/latest";

            using var response = await UpdateHttpClient.GetAsync(endpoint);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                Logger.Info($"Update check ({channel}): endpoint returned 404 (no published release).");
                UpdateStatusInfoBar.Title = "No releases found";
                UpdateStatusInfoBar.Message = isBeta
                    ? "No Beta releases are currently published."
                    : "No Stable releases are currently published. Try switching to Beta.";
                UpdateStatusInfoBar.Severity = InfoBarSeverity.Informational;
                UpdateStatusInfoBar.IsOpen = true;
                return;
            }
            response.EnsureSuccessStatusCode();
            var json = await response.Content.ReadAsStringAsync();
            using var doc = System.Text.Json.JsonDocument.Parse(json);
            System.Text.Json.JsonElement release;
            if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Array)
            {
                if (doc.RootElement.GetArrayLength() == 0)
                {
                    Logger.Info($"Update check ({channel}): releases list is empty.");
                    UpdateStatusInfoBar.Title = "No releases found";
                    UpdateStatusInfoBar.Message = $"No {channel} releases are currently published.";
                    UpdateStatusInfoBar.Severity = InfoBarSeverity.Informational;
                    UpdateStatusInfoBar.IsOpen = true;
                    return;
                }
                release = doc.RootElement[0];
            }
            else if (doc.RootElement.ValueKind == System.Text.Json.JsonValueKind.Object)
            {
                release = doc.RootElement;
            }
            else
            {
                throw new InvalidDataException("Unexpected response from GitHub releases API.");
            }

            var tagName = release.TryGetProperty("tag_name", out var tagProp) ? tagProp.GetString() : null;
            _latestReleaseUrl = release.TryGetProperty("html_url", out var htmlProp) ? htmlProp.GetString() : null;
            (_latestDownloadUrl, _latestAssetName, _latestAssetDigest, _latestSha256SumsUrl, var hasZipOnly) =
                ExtractPreferredDownloadAsset(release);
            var releaseVersion = ExtractReleaseVersion(release, tagName);
            var currentRaw = LockscreenGif.Helpers.BuildInfo.ShortVersion.Split('-')[0];

            var hasUpdate =
                Version.TryParse(releaseVersion, out var latestVer)
                && Version.TryParse(currentRaw, out var currentVer)
                && latestVer > currentVer;

            Logger.Info(
                $"Update check completed ({channel}): current={currentRaw}, latest={releaseVersion ?? "unknown"}, hasUpdate={hasUpdate}, hasMsi={!string.IsNullOrWhiteSpace(_latestDownloadUrl)}, zipOnly={hasZipOnly}"
            );

            if (hasUpdate)
            {
                UpdateStatusInfoBar.Title = $"Update available: v{releaseVersion}";
                if (!string.IsNullOrWhiteSpace(_latestDownloadUrl))
                {
                    UpdateStatusInfoBar.Message =
                        $"A newer {channel} release ({tagName ?? $"v{releaseVersion}"}) is available. Current: v{currentRaw}.";
                    UpdateStatusInfoBar.Severity = InfoBarSeverity.Informational;
                    DownloadUpdateButton.Visibility = Visibility.Visible;
                }
                else if (hasZipOnly)
                {
                    UpdateStatusInfoBar.Message =
                        $"A newer {channel} release ({tagName ?? $"v{releaseVersion}"}) only has a portable .zip archive (no .msi installer). Click 'What's new' to download it manually.";
                    UpdateStatusInfoBar.Severity = InfoBarSeverity.Warning;
                }
                else
                {
                    UpdateStatusInfoBar.Message =
                        $"A newer {channel} release ({tagName ?? $"v{releaseVersion}"}) is available, but no installer asset was found. Click 'What's new' to view the release.";
                    UpdateStatusInfoBar.Severity = InfoBarSeverity.Warning;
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
        catch (System.Net.Http.HttpRequestException ex)
        {
            Logger.Error("Update check network error", ex);
            UpdateStatusInfoBar.Title = "Update check failed (network error)";
            UpdateStatusInfoBar.Message = "Could not reach GitHub. Please check your internet connection and try again.";
            UpdateStatusInfoBar.Severity = InfoBarSeverity.Error;
            UpdateStatusInfoBar.IsOpen = true;
        }
        catch (TaskCanceledException ex)
        {
            Logger.Error("Update check timed out", ex);
            UpdateStatusInfoBar.Title = "Update check timed out";
            UpdateStatusInfoBar.Message = "The connection to GitHub timed out. Please try again.";
            UpdateStatusInfoBar.Severity = InfoBarSeverity.Error;
            UpdateStatusInfoBar.IsOpen = true;
        }
        catch (Exception ex)
        {
            Logger.Error("Update check failed", ex);
            UpdateStatusInfoBar.Title = "Update check failed";
            UpdateStatusInfoBar.Message = "Could not check for updates right now. Please try again later.";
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
        CheckUpdatesButton.IsEnabled = false;
        _downloadCts?.Cancel();
        _downloadCts?.Dispose();
        var userCts = new CancellationTokenSource();
        _downloadCts = userCts;

        var cancelBtn = new Button { Content = "Cancel", Style = (Style)Application.Current.Resources["MaterialTextButtonStyle"] };
        cancelBtn.Click += (_, _) =>
        {
            cancelBtn.IsEnabled = false;
            userCts.Cancel();
        };
        UpdateStatusInfoBar.ActionButton = cancelBtn;

        string? partPath = null;
        try
        {
            var updatesDir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LockscreenGif",
                "updates"
            );
            Directory.CreateDirectory(updatesDir);

            var baseName = string.IsNullOrWhiteSpace(_latestAssetName) ? "LockscreenGif-update.msi" : _latestAssetName;
            var stem = Path.GetFileNameWithoutExtension(baseName);
            var uniqueName = $"{stem}-{DateTime.UtcNow:yyyyMMddHHmmss}.msi";
            var finalPath = Path.Combine(updatesDir, uniqueName);
            partPath = finalPath + ".part";

            Logger.Info($"Update download started: url={_latestDownloadUrl}, dest={finalPath}");
            UpdateStatusInfoBar.Title = "Downloading update…";
            UpdateStatusInfoBar.Message = $"Connecting to download {baseName}…";
            UpdateStatusInfoBar.Severity = InfoBarSeverity.Informational;
            UpdateStatusInfoBar.IsOpen = true;

            using var downloadClient = new System.Net.Http.HttpClient { Timeout = Timeout.InfiniteTimeSpan };
            downloadClient.DefaultRequestHeaders.UserAgent.ParseAdd("LockscreenGif");

            using var response = await downloadClient.GetAsync(
                _latestDownloadUrl,
                System.Net.Http.HttpCompletionOption.ResponseHeadersRead,
                userCts.Token
            );
            response.EnsureSuccessStatusCode();

            var totalBytes = response.Content.Headers.ContentLength;
            long downloadedBytes = 0;
            var lastUiUpdate = DateTime.MinValue;
            var nextLogPercent = 25;

            await using (var remote = await response.Content.ReadAsStreamAsync(userCts.Token))
            await using (var local = new FileStream(partPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                while (true)
                {
                    using var readTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(userCts.Token);
                    readTimeoutCts.CancelAfter(TimeSpan.FromSeconds(30));

                    int read;
                    try
                    {
                        read = await remote.ReadAsync(buffer.AsMemory(0, buffer.Length), readTimeoutCts.Token);
                    }
                    catch (OperationCanceledException) when (!userCts.IsCancellationRequested)
                    {
                        throw new TimeoutException("Download stalled: no data received for 30 seconds.");
                    }

                    if (read <= 0)
                    {
                        break;
                    }

                    await local.WriteAsync(buffer.AsMemory(0, read), userCts.Token);
                    downloadedBytes += read;

                    var now = DateTime.UtcNow;
                    if ((now - lastUiUpdate).TotalMilliseconds >= 250)
                    {
                        lastUiUpdate = now;
                        var dlMb = downloadedBytes / (1024.0 * 1024.0);
                        if (totalBytes is > 0)
                        {
                            var pct = (int)Math.Clamp(downloadedBytes * 100L / totalBytes.Value, 0, 100);
                            var totalMb = totalBytes.Value / (1024.0 * 1024.0);
                            UpdateStatusInfoBar.Message = $"Downloading {baseName}: {pct}% ({dlMb:F1} / {totalMb:F1} MB)";
                            if (pct >= nextLogPercent)
                            {
                                Logger.Info($"Update download progress: {pct}% ({dlMb:F1}/{totalMb:F1} MB)");
                                nextLogPercent += 25;
                            }
                        }
                        else
                        {
                            UpdateStatusInfoBar.Message = $"Downloading {baseName}: {dlMb:F1} MB";
                        }
                    }
                }
            }

            // Verify size
            var actualSize = new FileInfo(partPath).Length;
            if (actualSize <= 0 || (totalBytes is > 0 && actualSize != totalBytes.Value))
            {
                throw new InvalidDataException(
                    $"Downloaded file size mismatch (expected {totalBytes?.ToString() ?? ">0"} bytes, got {actualSize} bytes)."
                );
            }

            // Verify SHA-256 digest (prefer GitHub asset digest, fall back to SHA256SUMS asset)
            string? expectedHex = null;
            if (
                !string.IsNullOrWhiteSpace(_latestAssetDigest)
                && _latestAssetDigest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)
            )
            {
                expectedHex = _latestAssetDigest["sha256:".Length..].Trim();
            }
            else if (!string.IsNullOrWhiteSpace(_latestSha256SumsUrl))
            {
                var sumsText = await UpdateHttpClient.GetStringAsync(_latestSha256SumsUrl, userCts.Token);
                expectedHex = LockscreenGif.Core.Features.Updates.UpdateHandoffService.ParseSha256Sums(sumsText, baseName);
            }

            string actualHex;
            await using (var verifyStream = new FileStream(partPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true))
            {
                var hashBytes = await System.Security.Cryptography.SHA256.HashDataAsync(verifyStream, userCts.Token);
                actualHex = Convert.ToHexString(hashBytes).ToLowerInvariant();
            }

            if (!string.IsNullOrWhiteSpace(expectedHex) && !string.Equals(actualHex, expectedHex, StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException("Downloaded installer failed SHA-256 verification.");
            }

            File.Move(partPath, finalPath, overwrite: true);
            partPath = null;
            Logger.Info($"Update download verified and saved: {finalPath} ({actualSize} bytes)");

            UpdateStatusInfoBar.ActionButton = null;
            UpdateStatusInfoBar.Title = "Update verified — closing to install";
            UpdateStatusInfoBar.Message = "Stopping LockscreenGif and launching the installer…";
            UpdateStatusInfoBar.Severity = InfoBarSeverity.Success;

            LaunchInstallerAfterExit(finalPath, actualHex);
            Logger.Info("Update handoff scheduled; requesting full app shutdown.");
            if (Application.Current is App app)
            {
                app.RequestFullExit();
            }
        }
        catch (OperationCanceledException)
        {
            Logger.Info("Update download cancelled by user.");
            CleanupPartialFile(partPath);
            UpdateStatusInfoBar.Title = "Download cancelled";
            UpdateStatusInfoBar.Message = "The update download was cancelled.";
            UpdateStatusInfoBar.Severity = InfoBarSeverity.Informational;
        }
        catch (TimeoutException ex)
        {
            Logger.Error("Update download stalled", ex);
            CleanupPartialFile(partPath);
            UpdateStatusInfoBar.Title = "Download timed out";
            UpdateStatusInfoBar.Message = "The update download stalled or timed out. Please try again.";
            UpdateStatusInfoBar.Severity = InfoBarSeverity.Error;
            UpdateStatusInfoBar.ActionButton = CreateUpdateReportButton("Update download timed out");
        }
        catch (System.Net.Http.HttpRequestException ex)
        {
            Logger.Error("Update download network error", ex);
            CleanupPartialFile(partPath);
            UpdateStatusInfoBar.Title = "Download failed (network error)";
            UpdateStatusInfoBar.Message = "A network error interrupted the update download. Please check your connection and try again.";
            UpdateStatusInfoBar.Severity = InfoBarSeverity.Error;
            UpdateStatusInfoBar.ActionButton = CreateUpdateReportButton("Update download network error");
        }
        catch (IOException ex)
        {
            Logger.Error("Update download file/disk error", ex);
            CleanupPartialFile(partPath);
            UpdateStatusInfoBar.Title = "Download failed (file/disk error)";
            UpdateStatusInfoBar.Message = "Could not write the update installer to disk. Check free disk space and folder permissions.";
            UpdateStatusInfoBar.Severity = InfoBarSeverity.Error;
            UpdateStatusInfoBar.ActionButton = CreateUpdateReportButton("Update download disk error");
        }
        catch (UnauthorizedAccessException ex)
        {
            Logger.Error("Update download permission error", ex);
            CleanupPartialFile(partPath);
            UpdateStatusInfoBar.Title = "Download failed (access denied)";
            UpdateStatusInfoBar.Message =
                "Permission was denied while saving the update installer. Check folder permissions and try again.";
            UpdateStatusInfoBar.Severity = InfoBarSeverity.Error;
            UpdateStatusInfoBar.ActionButton = CreateUpdateReportButton("Update download access denied");
        }
        catch (Exception ex)
        {
            Logger.Error("Update download failed", ex);
            CleanupPartialFile(partPath);
            UpdateStatusInfoBar.Title = "Download failed";
            UpdateStatusInfoBar.Message = "The update download could not be completed. Please try again.";
            UpdateStatusInfoBar.Severity = InfoBarSeverity.Error;
            UpdateStatusInfoBar.ActionButton = CreateUpdateReportButton(ex.Message);
        }
        finally
        {
            if (UpdateStatusInfoBar.Severity != InfoBarSeverity.Error)
            {
                UpdateStatusInfoBar.ActionButton = null;
            }
            DownloadUpdateButton.IsEnabled = true;
            CheckUpdatesButton.IsEnabled = true;
        }
    }

    private Button CreateUpdateReportButton(string errorDetail)
    {
        var btn = new Button { Content = "Report a problem" };
        btn.Click += async (_, _) =>
        {
            if (XamlRoot == null)
            {
                return;
            }
            var dialog = new LockscreenGif.Features.Reporting.ReportProblemDialog(
                App.GetService<LockscreenGif.Features.Reporting.ProblemReportService>(),
                LockscreenGif.Features.Reporting.ProblemArea.Update,
                $"Update failed: {errorDetail}"
            )
            {
                XamlRoot = XamlRoot,
            };
            await dialog.ShowAsync();
        };
        return btn;
    }

    private static void CleanupPartialFile(string? partPath)
    {
        if (string.IsNullOrWhiteSpace(partPath))
        {
            return;
        }
        try
        {
            if (File.Exists(partPath))
            {
                File.Delete(partPath);
            }
        }
        catch { }
    }

    private static void LaunchInstallerAfterExit(string msiPath, string sha256Hex)
    {
        var pid = Environment.ProcessId;
        var currentExe = Environment.ProcessPath ?? string.Empty;

        var updateSettings = LockscreenGif.Core.Features.Updates.UpdateHandoffService.LoadSettings();
        var rustUpdaterPath = updateSettings.UseRustUpdater
            ? LockscreenGif.Core.Features.Updates.UpdateHandoffService.ResolveRustUpdaterPath(AppContext.BaseDirectory)
            : null;
        if (!string.IsNullOrWhiteSpace(rustUpdaterPath))
        {
            var args = LockscreenGif.Core.Features.Updates.UpdateHandoffService.BuildRustUpdaterArguments(
                msiPath,
                sha256Hex,
                pid,
                currentExe
            );
            System.Diagnostics.Process.Start(
                new System.Diagnostics.ProcessStartInfo
                {
                    FileName = rustUpdaterPath,
                    Arguments = args,
                    UseShellExecute = false,
                    CreateNoWindow = true,
                }
            );
            Logger.Info($"Rust updater helper launched: {rustUpdaterPath}");
            return;
        }

        var escapedMsi = msiPath.Replace("'", "''");
        var escapedExe = currentExe.Replace("'", "''");

        // Wait for LockscreenGif.exe to finish shutting down, then run msiexec.
        // If UAC/setup is cancelled (exit codes 1223 or 1602), relaunch LockscreenGif.exe.
        var script =
            $"Wait-Process -Id {pid} -Timeout 60 -ErrorAction SilentlyContinue; "
            + $"Start-Sleep -Milliseconds 300; "
            + $"$p = Start-Process -FilePath 'msiexec.exe' -ArgumentList '/i', '{escapedMsi}' -Wait -PassThru; "
            + $"if ($p -and ($p.ExitCode -eq 1223 -or $p.ExitCode -eq 1602) -and '{escapedExe}' -ne '') {{ Start-Process -FilePath '{escapedExe}' }}";

        var encoded = Convert.ToBase64String(System.Text.Encoding.Unicode.GetBytes(script));
        System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo
            {
                FileName = "powershell.exe",
                Arguments = $"-NoProfile -WindowStyle Hidden -EncodedCommand {encoded}",
                UseShellExecute = false,
                CreateNoWindow = true,
            }
        );
        Logger.Info($"Detached installer launcher started for {msiPath}");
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

    private static (string? Url, string? Name, string? Digest, string? Sha256SumsUrl, bool HasZipOnly) ExtractPreferredDownloadAsset(
        System.Text.Json.JsonElement release
    )
    {
        bool hasZip = false;
        string? msiUrl = null;
        string? msiName = null;
        string? msiDigest = null;
        string? sha256SumsUrl = null;

        if (release.TryGetProperty("assets", out var assets) && assets.ValueKind == System.Text.Json.JsonValueKind.Array)
        {
            foreach (var asset in assets.EnumerateArray())
            {
                var name = asset.TryGetProperty("name", out var n) ? n.GetString() : null;
                var url = asset.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                var digest = asset.TryGetProperty("digest", out var d) ? d.GetString() : null;
                if (string.IsNullOrWhiteSpace(name) || string.IsNullOrWhiteSpace(url))
                {
                    continue;
                }
                if (msiUrl is null && name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
                {
                    msiUrl = url;
                    msiName = name;
                    msiDigest = digest;
                }
                else if (
                    sha256SumsUrl is null
                    && (
                        string.Equals(name, "SHA256SUMS", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(name, "SHA256SUMS.txt", StringComparison.OrdinalIgnoreCase)
                    )
                )
                {
                    sha256SumsUrl = url;
                }
                else if (name.EndsWith(".zip", StringComparison.OrdinalIgnoreCase))
                {
                    hasZip = true;
                }
            }
        }
        return (msiUrl, msiName, msiDigest, sha256SumsUrl, hasZip);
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
