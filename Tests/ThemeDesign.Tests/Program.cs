using LockscreenGif.Core.Features.Theme;

var passed = 0;

void AssertTrue(bool condition, string message)
{
    if (!condition)
    {
        throw new Exception($"ASSERTION FAILED: {message}");
    }
}

void RunTest(string name, Action test)
{
    test();
    passed++;
    Console.WriteLine($"PASS {name}");
}

RunTest(
    "WCAG contrast passes for Ember, Paper, Midnight, Forest, and Mono across all 8 accent swatches",
    () =>
    {
        var themes = new[] { AppThemeId.Ember, AppThemeId.Paper, AppThemeId.Midnight, AppThemeId.Forest, AppThemeId.Mono };
        foreach (var theme in themes)
        {
            foreach (var swatch in ThemePaletteCatalog.AccentSwatches)
            {
                var tokens = ThemePaletteCatalog.Resolve(theme, systemIsLight: false, swatch.Id);
                var surfaces = new[] { ("Surface0", tokens.Surface0), ("Surface1", tokens.Surface1), ("Surface2", tokens.Surface2) };

                foreach (var (surfaceName, surfaceHex) in surfaces)
                {
                    var pRatio = WcagContrast.ContrastRatio(tokens.TextPrimary, surfaceHex);
                    AssertTrue(
                        pRatio >= 4.5,
                        $"{theme}/{swatch.Id}: TextPrimary ({tokens.TextPrimary}) on {surfaceName} ({surfaceHex}) = {pRatio:F2} < 4.5"
                    );

                    var sRatio = WcagContrast.ContrastRatio(tokens.TextSecondary, surfaceHex);
                    AssertTrue(
                        sRatio >= 4.5,
                        $"{theme}/{swatch.Id}: TextSecondary ({tokens.TextSecondary}) on {surfaceName} ({surfaceHex}) = {sRatio:F2} < 4.5"
                    );
                }

                var onAccentRatio = WcagContrast.ContrastRatio(tokens.OnAccent, tokens.Accent);
                AssertTrue(
                    onAccentRatio >= 4.5,
                    $"{theme}/{swatch.Id}: OnAccent ({tokens.OnAccent}) on Accent ({tokens.Accent}) = {onAccentRatio:F2} < 4.5"
                );

                var accentOnS0 = WcagContrast.ContrastRatio(tokens.Accent, tokens.Surface0);
                AssertTrue(
                    accentOnS0 >= 3.0,
                    $"{theme}/{swatch.Id}: Accent ({tokens.Accent}) on Surface0 ({tokens.Surface0}) = {accentOnS0:F2} < 3.0"
                );

                var accentOnS1 = WcagContrast.ContrastRatio(tokens.Accent, tokens.Surface1);
                AssertTrue(
                    accentOnS1 >= 3.0,
                    $"{theme}/{swatch.Id}: Accent ({tokens.Accent}) on Surface1 ({tokens.Surface1}) = {accentOnS1:F2} < 3.0"
                );
            }
        }
    }
);

RunTest(
    "Legacy theme.txt migrates Light->Paper, Dark->Ember, Default/corrupt->System",
    () =>
    {
        AssertTrue(ThemeSettingsStore.MapLegacyThemeString("Light") == AppThemeId.Paper, "Light -> Paper");
        AssertTrue(ThemeSettingsStore.MapLegacyThemeString("Dark") == AppThemeId.Ember, "Dark -> Ember");
        AssertTrue(ThemeSettingsStore.MapLegacyThemeString("Default") == AppThemeId.System, "Default -> System");
        AssertTrue(ThemeSettingsStore.MapLegacyThemeString("garbage-value") == AppThemeId.System, "Unknown -> System");
        AssertTrue(ThemeSettingsStore.MapLegacyThemeString(null) == AppThemeId.System, "Null -> System");
    }
);

RunTest(
    "ThemeSettingsStore migrates legacy files and saves atomically",
    () =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "LockscreenGifThemeTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "theme.txt"), "Light");
            File.WriteAllText(Path.Combine(dir, "reduce-motion.flag"), "1");

            var store = new ThemeSettingsStore(dir);
            var migrated = store.Load();
            AssertTrue(migrated.Theme == AppThemeId.Paper, "Migrated theme should be Paper");
            AssertTrue(migrated.ReduceMotion == AppOverrideMode.Enabled, "Migrated reduce-motion should be Enabled");

            var updated = migrated with
            {
                Theme = AppThemeId.Ember,
                AccentId = "sky",
                Density = AppDensity.Compact,
                ReduceTransparency = AppOverrideMode.Enabled,
            };
            store.Save(updated);

            var reloaded = store.Load();
            AssertTrue(reloaded.Theme == AppThemeId.Ember, "Reloaded theme should be Ember");
            AssertTrue(reloaded.AccentId == "sky", "Reloaded accent should be sky");
            AssertTrue(reloaded.Density == AppDensity.Compact, "Reloaded density should be Compact");
            AssertTrue(reloaded.ReduceTransparency == AppOverrideMode.Enabled, "Reloaded ReduceTransparency");

            // Corrupt appearance.json falls back cleanly without throwing
            File.WriteAllText(Path.Combine(dir, "appearance.json"), "{ invalid json");
            var fallback = store.Load();
            AssertTrue(fallback.Theme == AppThemeId.Paper, "Corrupt appearance.json falls back to legacy theme.txt if present");
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
);

RunTest(
    "System mode resolves Paper on light OS and Ember on dark OS",
    () =>
    {
        var light = ThemePaletteCatalog.Resolve(AppThemeId.System, systemIsLight: true, "coral");
        var dark = ThemePaletteCatalog.Resolve(AppThemeId.System, systemIsLight: false, "coral");
        AssertTrue(light.Surface0 == ThemePaletteCatalog.PaperBase.Surface0, "System light -> Paper");
        AssertTrue(dark.Surface0 == ThemePaletteCatalog.EmberBase.Surface0, "System dark -> Ember");
    }
);

RunTest(
    "WindowStateStore saves and restores last visited page key",
    () =>
    {
        var dir = Path.Combine(Path.GetTempPath(), "LockscreenGifWinStateTest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var store = new WindowStateStore(dir);
            AssertTrue(store.Load().LastPageKey is null, "Initial LastPageKey is null");
            store.SaveLastPageKey("LockscreenGif.ViewModels.SettingsViewModel");
            AssertTrue(store.Load().LastPageKey == "LockscreenGif.ViewModels.SettingsViewModel", "LastPageKey restored");
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
);

RunTest(
    "tokens/tokens.json and generated CSS/XAML match ThemePaletteCatalog",
    () =>
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var tokensPath = Path.Combine(repoRoot, "tokens", "tokens.json");
        var cssPath = Path.Combine(repoRoot, "tokens", "generated", "tokens.css");
        var xamlPath = Path.Combine(repoRoot, "tokens", "generated", "Tokens.xaml");
        AssertTrue(File.Exists(tokensPath), "tokens/tokens.json exists");
        AssertTrue(File.Exists(cssPath), "tokens/generated/tokens.css exists");
        AssertTrue(File.Exists(xamlPath), "tokens/generated/Tokens.xaml exists");

        using var doc = System.Text.Json.JsonDocument.Parse(File.ReadAllText(tokensPath));
        var themes = doc.RootElement.GetProperty("themes");
        var css = File.ReadAllText(cssPath);
        var xaml = File.ReadAllText(xamlPath);

        var pairs = new (string JsonName, ThemeTokens Tokens)[]
        {
            ("ember", ThemePaletteCatalog.EmberBase),
            ("paper", ThemePaletteCatalog.PaperBase),
            ("midnight", ThemePaletteCatalog.MidnightBase),
            ("forest", ThemePaletteCatalog.ForestBase),
            ("mono", ThemePaletteCatalog.MonoBase),
        };

        foreach (var (name, tokens) in pairs)
        {
            var obj = themes.GetProperty(name);
            AssertTrue(obj.GetProperty("Surface0").GetString() == tokens.Surface0, $"{name}.Surface0 matches");
            AssertTrue(obj.GetProperty("Surface1").GetString() == tokens.Surface1, $"{name}.Surface1 matches");
            AssertTrue(obj.GetProperty("Accent").GetString() == tokens.Accent, $"{name}.Accent matches");
            AssertTrue(css.Contains($"[data-theme=\"{name}\"]", StringComparison.Ordinal), $"tokens.css contains {name}");
            AssertTrue(css.Contains(tokens.Accent, StringComparison.OrdinalIgnoreCase), $"tokens.css contains {name} Accent");
        }

        AssertTrue(
            xaml.Contains(ThemePaletteCatalog.EmberBase.Surface0, StringComparison.OrdinalIgnoreCase),
            "Tokens.xaml contains Ember Surface0"
        );
    }
);

RunTest(
    "DisplayNameFormatter cleans hyphenated slugs and preserves mixed/spaced names and Unicode",
    () =>
    {
        AssertTrue(
            DisplayNameFormatter.FormatTitle("geralt-night-rest-the-witcher-3-wild-hunt-moewalls-com.mp4")
                == "Geralt Night Rest The Witcher 3 Wild Hunt",
            "Slug with moewalls-com suffix"
        );
        AssertTrue(
            DisplayNameFormatter.FormatTitle("hunt-showdown-death-...x2160.mp4") == "Hunt Showdown Death ...x2160",
            "Slug with resolution suffix"
        );
        AssertTrue(DisplayNameFormatter.FormatTitle("Video Project 7.mp4") == "Video Project 7", "Spaced mixed-case name left unchanged");
        AssertTrue(DisplayNameFormatter.FormatTitle("🔥 Neon City.mp4") == "🔥 Neon City", "Emoji + spaced name preserved");
        AssertTrue(
            DisplayNameFormatter.FormatTitle("दीवाली-nights-festival-moewalls-com.mp4") == "दीवाली Nights Festival",
            "Unicode Devanagari slug formatted cleanly"
        );
    }
);

RunTest(
    "WhatsNewCatalog parses structured release notes with zero raw Markdown markup",
    () =>
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var jsonPath = Path.Combine(repoRoot, "LockScreenGif", "Resources", "whatsnew.json");
        AssertTrue(File.Exists(jsonPath), "Assets/whatsnew.json exists");

        var release = WhatsNewCatalog.Parse(File.ReadAllText(jsonPath));
        AssertTrue(release is not null && release.Items.Count > 0, "Parsed items");
        AssertTrue(!WhatsNewCatalog.ContainsRawMarkup(release!.Version), "Version clean");
        foreach (var item in release.Items)
        {
            AssertTrue(!WhatsNewCatalog.ContainsRawMarkup(item.Title), $"Title clean: {item.Title}");
            AssertTrue(!WhatsNewCatalog.ContainsRawMarkup(item.Text), $"Text clean: {item.Text}");
        }
    }
);

Console.WriteLine($"All {passed} theme design tests passed.");
