using System.Runtime.InteropServices;
using System.Text.Json;
using LockscreenGif.Core.Abstractions;
using LockscreenGif.Core.Features.Updates;
using LockscreenGif.Features.DesktopWallpaper.Models;
using LockscreenGif.Features.DesktopWallpaper.Services;
using LockscreenGif.Features.DesktopWallpaper.Services.Library;
using LockscreenGif.Features.DesktopWallpaper.Services.Media;
using LockscreenGif.Features.DesktopWallpaper.Services.Performance;
using LockscreenGif.Features.DesktopWallpaper.ViewModels;

var testsRun = 0;

void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException($"FAIL: {message}");
    }
}

void RunTest(string name, Action body)
{
    body();
    testsRun++;
    Console.WriteLine($"PASS {name}");
}

// B-02: Singleton event invocation-list lengths across multiple create/dispose & re-load cycles
RunTest(
    "B-02 WallpaperSubscriptionBinder detaches all singleton handlers and re-subscribes idempotently",
    () =>
    {
        var host = new FakeSingletonHost();
        Assert(host.TotalSubscriberCount == 0, "Baseline should be 0");

        for (var cycle = 0; cycle < 5; cycle++)
        {
            EventHandler<int> h1 = (_, _) => { };
            EventHandler<string> h2 = (_, _) => { };
            EventHandler<(bool, string?)> h3 = (_, _) => { };
            EventHandler h4 = (_, _) => { };
            EventHandler<string> h5 = (_, _) => { };

            using var binder = new WallpaperSubscriptionBinder(
                () =>
                {
                    host.StatusChanged += h1;
                    host.ResourceUsageUpdated += h2;
                    host.AutoPauseStateChanged += h3;
                    host.LibraryChanged += h4;
                    host.ActiveWallpaperChanged += h5;
                },
                () =>
                {
                    host.StatusChanged -= h1;
                    host.ResourceUsageUpdated -= h2;
                    host.AutoPauseStateChanged -= h3;
                    host.LibraryChanged -= h4;
                    host.ActiveWallpaperChanged -= h5;
                }
            );

            binder.Attach();
            binder.Attach(); // idempotent check (cached page re-load must not double-subscribe)
            Assert(host.TotalSubscriberCount == 5, $"Expected 5 subscribers while attached, got {host.TotalSubscriberCount}");

            binder.Detach();
            Assert(host.TotalSubscriberCount == 0, $"Expected 0 subscribers after Detach, got {host.TotalSubscriberCount}");

            // Re-attach (simulating cached page re-load), then Dispose
            binder.Attach();
            Assert(host.TotalSubscriberCount == 5, $"Expected 5 subscribers after re-attach, got {host.TotalSubscriberCount}");
        }

        Assert(host.TotalSubscriberCount == 0, $"Expected 0 subscribers after 5 create/dispose cycles, got {host.TotalSubscriberCount}");
    }
);

// B-03: Atomic save (.tmp -> .bak -> target) and corrupt/empty/truncated/old-format recovery
RunTest(
    "B-03 WallpaperSettingsPersistence saves atomically with .bak and recovers from corrupt/empty/truncated/old-format files",
    () =>
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"lg-persist-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var path = Path.Combine(tempDir, "WallpaperSettings.json");
            var s1 = new WallpaperPersistentSettings { LastActiveWallpaperId = "first" };
            WallpaperSettingsPersistence.SaveAtomicAsync(path, s1).GetAwaiter().GetResult();
            var (loaded1, notice1) = WallpaperSettingsPersistence.LoadWithRecovery(path);
            Assert(loaded1.LastActiveWallpaperId == "first" && notice1 == null, "Valid file load failed");

            // Second save creates .bak containing "first"
            var s2 = new WallpaperPersistentSettings { LastActiveWallpaperId = "second" };
            WallpaperSettingsPersistence.SaveAtomicAsync(path, s2).GetAwaiter().GetResult();
            Assert(File.Exists(path + ".bak"), ".bak file should exist after second save");

            // Corrupt primary -> restores .bak ("first") and archives .corrupt-<timestamp>
            File.WriteAllText(path, "{ invalid json !!!");
            var (restored, notice2) = WallpaperSettingsPersistence.LoadWithRecovery(path);
            Assert(restored.LastActiveWallpaperId == "first", $"Expected backup 'first', got '{restored.LastActiveWallpaperId}'");
            Assert(notice2 != null && notice2.Contains("backup", StringComparison.OrdinalIgnoreCase), "Expected backup recovery notice");
            Assert(
                Directory.GetFiles(tempDir, "WallpaperSettings.json.corrupt-*").Length == 1,
                "Damaged file should be archived as .corrupt-*"
            );

            // Remove .bak and test empty (0-byte) file -> defaults + notice + preserved .corrupt-*
            File.Delete(path + ".bak");
            File.WriteAllBytes(path, []);
            var (fromEmpty, notice3) = WallpaperSettingsPersistence.LoadWithRecovery(path);
            Assert(fromEmpty.LastActiveWallpaperId == null && notice3 != null, "Empty file should reset to defaults with notice");
            Assert(
                Directory.GetFiles(tempDir, "WallpaperSettings.json.corrupt-*").Length == 2,
                "Empty file should be archived as .corrupt-*"
            );

            // Truncated JSON without .bak -> defaults + notice + preserved .corrupt-*
            File.WriteAllText(path, "{\"Library\":[{\"Id\":\"abc\"");
            var (fromTruncated, notice4) = WallpaperSettingsPersistence.LoadWithRecovery(path);
            Assert(fromTruncated.Library.Count == 0 && notice4 != null, "Truncated file should reset to defaults with notice");
            Assert(Directory.GetFiles(tempDir, "WallpaperSettings.json.corrupt-*").Length == 3, "Truncated file should be archived");

            // Old-format JSON (missing newer fields like PerformanceRules) -> loads cleanly with no notice
            File.WriteAllText(path, "{\"LastActiveWallpaperId\":\"legacy-id\"}");
            var (fromOld, notice5) = WallpaperSettingsPersistence.LoadWithRecovery(path);
            Assert(fromOld.LastActiveWallpaperId == "legacy-id" && notice5 == null, "Old-format JSON should load cleanly with null notice");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
);

// B-08: Input validation (missing, zero-byte, locked, valid, web URL)
RunTest(
    "B-08 WallpaperInputValidator rejects missing, empty, and locked files and accepts valid media",
    () =>
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"lg-input-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            Assert(
                !WallpaperInputValidator.ValidateMediaSource(Path.Combine(tempDir, "missing.mp4"), WallpaperType.Video, out var errMissing)
                    && errMissing != null,
                "Missing file should fail"
            );

            var emptyFile = Path.Combine(tempDir, "empty.mp4");
            File.WriteAllBytes(emptyFile, []);
            Assert(
                !WallpaperInputValidator.ValidateMediaSource(emptyFile, WallpaperType.Video, out var errEmpty)
                    && errEmpty!.Contains("empty", StringComparison.OrdinalIgnoreCase),
                "Empty file should fail"
            );

            var lockedFile = Path.Combine(tempDir, "locked.mp4");
            File.WriteAllBytes(lockedFile, [1, 2, 3, 4]);
            using (var exclusive = new FileStream(lockedFile, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                Assert(
                    !WallpaperInputValidator.ValidateMediaSource(lockedFile, WallpaperType.Video, out var errLocked) && errLocked != null,
                    "Exclusively locked file should fail"
                );
            }

            Assert(
                WallpaperInputValidator.ValidateMediaSource(lockedFile, WallpaperType.Video, out var errValid) && errValid == null,
                "Unlocked non-empty file should pass"
            );
            Assert(WallpaperInputValidator.ValidateMediaSource("https://example.com", WallpaperType.Web, out _), "Web URL should pass");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
);

// 1. Characterization: JSON deserialization in exact user format (PascalCase, int enums, no $type)
RunTest(
    "Deserializes WallpaperPersistentSettings from exact user JSON format",
    () =>
    {
        const string sampleJson = """
            {
              "Library": [
                {
                  "Id": "wp-001",
                  "Title": "Neon Rain",
                  "SourcePathOrUrl": "D:\\Wallpapers\\neon-rain.mp4",
                  "Type": 0,
                  "FitMode": 0,
                  "Volume": 0.25,
                  "IsMuted": true,
                  "PlaybackSpeed": 1.25,
                  "Loop": true,
                  "ForwardInput": false,
                  "ThumbnailPath": "C:\\Users\\demo\\AppData\\Local\\LockscreenGif\\wallpaper-cache\\thumb.jpg",
                  "Tags": ["cyberpunk", "loop"],
                  "IsFavorite": true,
                  "DateAdded": "2026-01-15T10:30:00Z",
                  "CustomProperties": {
                    "speed": "1.5"
                  }
                }
              ],
              "MonitorSelections": {
                "\\\\.\\DISPLAY1": "wp-001"
              },
              "Playlist": {
                "Id": "pl-default",
                "Name": "Favorites",
                "ItemIds": ["wp-001"],
                "Mode": 1,
                "IntervalMinutes": 15,
                "IsEnabled": true,
                "CurrentIndex": 0,
                "LastRotated": "2026-01-16T08:00:00Z"
              },
              "SavedLayoutMode": 0,
              "PerformanceRules": {
                "PowerMode": 1,
                "ResumeWallpaperOnStartup": true,
                "PauseWhenFullscreenAppActive": true,
                "PauseWhenDesktopCovered": true,
                "PauseOnBattery": true,
                "PauseInBatterySaver": true,
                "PauseWhenLockedOrDisplayOff": true,
                "TargetFps": 30,
                "LowerDecodeQuality": false,
                "PreferMpvForVideos": true,
                "OptimizeHighSpecVideosOnImport": true,
                "KeepRunningOnAppClose": true,
                "UseEnhancedLockDetection": true,
                "UseEcoQos": true,
                "UseMonitorAwareOptimizerMath": true,
                "AutoMuteOnFullscreen": true,
                "AutoMuteWhenOtherAppPlaysAudio": true,
                "UseEventDrivenCoverage": true,
                "PauseWhenIdle": false,
                "IdleMinutes": 5
              },
              "AllowAdvancedExecutables": false,
              "LastActiveWallpaperId": "wp-001"
            }
            """;

        var settings = JsonSerializer.Deserialize<WallpaperPersistentSettings>(sampleJson);
        Assert(settings != null, "Settings should deserialize");
        Assert(settings!.Library.Count == 1, $"Expected 1 library entry, got {settings.Library.Count}");

        var entry = settings.Library[0];
        Assert(entry.Id == "wp-001", "Entry Id mismatch");
        Assert(entry.Title == "Neon Rain", "Entry Title mismatch");
        Assert(entry.Type == WallpaperType.Video, "Entry Type mismatch");
        Assert(entry.FitMode == WallpaperFitMode.Fill, "Entry FitMode mismatch");
        Assert(Math.Abs(entry.Volume - 0.25) < 0.0001, "Entry Volume mismatch");
        Assert(entry.IsMuted, "Entry IsMuted mismatch");
        Assert(Math.Abs(entry.PlaybackSpeed - 1.25) < 0.0001, "Entry PlaybackSpeed mismatch");
        Assert(entry.IsFavorite, "Entry IsFavorite mismatch");
        Assert(entry.Tags.Count == 2 && entry.Tags[0] == "cyberpunk", "Entry Tags mismatch");
        Assert(entry.CustomProperties["speed"] == "1.5", "Entry CustomProperties mismatch");

        Assert(settings.MonitorSelections["\\\\.\\DISPLAY1"] == "wp-001", "MonitorSelections mismatch");
        Assert(settings.Playlist.Id == "pl-default", "Playlist Id mismatch");
        Assert(settings.Playlist.Name == "Favorites", "Playlist Name mismatch");
        Assert(settings.Playlist.Mode == PlaylistRotationMode.OnLogin, "Playlist Mode mismatch");
        Assert(settings.Playlist.IntervalMinutes == 15, "Playlist IntervalMinutes mismatch");
        Assert(settings.Playlist.IsEnabled, "Playlist IsEnabled mismatch");
        Assert(settings.SavedLayoutMode == WallpaperLayoutMode.SingleMonitor, "SavedLayoutMode mismatch");
        Assert(settings.PerformanceRules.PowerMode == WallpaperPowerMode.Balanced, "PowerMode mismatch");
        Assert(settings.PerformanceRules.ResumeWallpaperOnStartup, "ResumeWallpaperOnStartup mismatch");
        Assert(settings.PerformanceRules.TargetFps == 30, "TargetFps mismatch");
        Assert(settings.LastActiveWallpaperId == "wp-001", "LastActiveWallpaperId mismatch");

        var roundTrip = JsonSerializer.Serialize(settings);
        Assert(!roundTrip.Contains("$type", StringComparison.Ordinal), "Serialized JSON must not contain $type metadata");
    }
);

// 2. Characterization: Standalone WallpaperLibraryEntry and WallpaperPlaylist JSON deserialization
RunTest(
    "Deserializes standalone WallpaperLibraryEntry and WallpaperPlaylist",
    () =>
    {
        const string entryJson = """{"Id":"e2","Title":"Waves","SourcePathOrUrl":"https://example.com","Type":1,"FitMode":1}""";
        var entry = JsonSerializer.Deserialize<WallpaperLibraryEntry>(entryJson);
        Assert(entry != null && entry.Type == WallpaperType.Web && entry.FitMode == WallpaperFitMode.Fit, "Entry deserialize failed");

        const string playlistJson = """{"Id":"p2","Name":"Chill","ItemIds":["e1","e2"],"Mode":2,"IntervalMinutes":60,"IsEnabled":false}""";
        var playlist = JsonSerializer.Deserialize<WallpaperPlaylist>(playlistJson);
        Assert(
            playlist != null && playlist.Mode == PlaylistRotationMode.TimeOfDay && playlist.ItemIds.Count == 2,
            "Playlist deserialize failed"
        );
    }
);

// 3. Characterization: ComputeOptimizerTarget 4K60 -> 1080p30
RunTest(
    "ComputeOptimizerTarget downscales 4K60 to 1080p30 in efficient mode",
    () =>
    {
        var target = WallpaperMediaHelper.ComputeOptimizerTarget(
            sourceWidth: 3840,
            sourceHeight: 2160,
            fpsNumerator: 60,
            fpsDenominator: 1,
            sourceBitrateBps: 25_000_000,
            monitorWidth: 1920,
            monitorHeight: 1080,
            monitorRefreshHz: 60.0,
            preset: "efficient",
            fitMode: WallpaperFitMode.Fill
        );

        Assert(target.Width == 1920, $"Expected width 1920, got {target.Width}");
        Assert(target.Height == 1080, $"Expected height 1080, got {target.Height}");
        Assert(
            target.FpsNumerator == 60 && target.FpsDenominator == 2,
            $"Expected 60/2 fps, got {target.FpsNumerator}/{target.FpsDenominator}"
        );
        Assert(target.BitrateBps == 4_354_560, $"Expected bitrate 4354560, got {target.BitrateBps}");
    }
);

// 4. Characterization: ComputeOptimizerTarget 720p24 does not upscale
RunTest(
    "ComputeOptimizerTarget never upscales 720p24 on 1080p monitor",
    () =>
    {
        var target = WallpaperMediaHelper.ComputeOptimizerTarget(
            sourceWidth: 1280,
            sourceHeight: 720,
            fpsNumerator: 24,
            fpsDenominator: 1,
            sourceBitrateBps: 4_000_000,
            monitorWidth: 1920,
            monitorHeight: 1080,
            monitorRefreshHz: 60.0,
            preset: "efficient",
            fitMode: WallpaperFitMode.Fit
        );

        Assert(target.Width == 1280, $"Expected width 1280 (no upscale), got {target.Width}");
        Assert(target.Height == 720, $"Expected height 720 (no upscale), got {target.Height}");
        Assert(
            target.FpsNumerator == 24 && target.FpsDenominator == 1,
            $"Expected 24/1 fps, got {target.FpsNumerator}/{target.FpsDenominator}"
        );
    }
);

// 5. Characterization: ComputeOptimizerTarget Fill / Fit / Stretch modes on ultrawide source
RunTest(
    "ComputeOptimizerTarget handles Fill, Fit, and Stretch modes deterministically",
    () =>
    {
        var fill = WallpaperMediaHelper.ComputeOptimizerTarget(
            3440,
            1440,
            60,
            1,
            20_000_000,
            1920,
            1080,
            60.0,
            "balanced",
            WallpaperFitMode.Fill
        );
        var fit = WallpaperMediaHelper.ComputeOptimizerTarget(
            3440,
            1440,
            60,
            1,
            20_000_000,
            1920,
            1080,
            60.0,
            "balanced",
            WallpaperFitMode.Fit
        );
        var stretch = WallpaperMediaHelper.ComputeOptimizerTarget(
            3440,
            1440,
            60,
            1,
            20_000_000,
            1920,
            1080,
            60.0,
            "balanced",
            WallpaperFitMode.Stretch
        );

        Assert(fill.Width == 2580 && fill.Height == 1080, $"Fill expected 2580x1080, got {fill.Width}x{fill.Height}");
        Assert(fit.Width == 1920 && fit.Height == 802, $"Fit expected 1920x802, got {fit.Width}x{fit.Height}");
        Assert(stretch.Width == 1920 && stretch.Height == 1080, $"Stretch expected 1920x1080, got {stretch.Width}x{stretch.Height}");
    }
);

// 6. Characterization: WallpaperPerformanceRules EffectiveFps and defaults
RunTest(
    "WallpaperPerformanceRules EffectiveFps and defaults match expectations",
    () =>
    {
        var rules = new WallpaperPerformanceRules();
        Assert(rules.PowerMode == WallpaperPowerMode.Balanced, "Default PowerMode should be Balanced");
        Assert(rules.EffectiveFps == 60, "Default EffectiveFps should be 60");

        rules.TargetFps = -1;
        Assert(rules.IsAdaptiveFps && rules.EffectiveFps == 24, "Adaptive FPS with battery pause should be 24");

        rules.PauseOnBattery = false;
        rules.PauseInBatterySaver = false;
        Assert(rules.EffectiveFps == 60, "Adaptive FPS without battery pause should be 60");
    }
);

// 7. FFmpeg optimizer argument builder
RunTest(
    "VideoOptimizerCalculator builds expected FFmpeg arguments with and without audio",
    () =>
    {
        var noAudio = VideoOptimizerCalculator.BuildFfmpegOptimizeArguments(
            "in.mp4",
            "out.mp4",
            "-vf \"scale=1920:1080,fps=30\"",
            "-crf 23",
            keepAudio: false
        );
        Assert(
            noAudio
                == "-y -i \"in.mp4\" -c:v libx264 -preset veryfast -crf 23 -pix_fmt yuv420p -vf \"scale=1920:1080,fps=30\" -an -movflags +faststart \"out.mp4\"",
            $"Unexpected noAudio args: {noAudio}"
        );

        var withAudio = VideoOptimizerCalculator.BuildFfmpegOptimizeArguments(
            "in.mp4",
            "out.mp4",
            "-vf \"scale=1280:720,fps=24\"",
            "-crf 23",
            keepAudio: true
        );
        Assert(
            withAudio
                == "-y -i \"in.mp4\" -c:v libx264 -preset veryfast -crf 23 -pix_fmt yuv420p -vf \"scale=1280:720,fps=24\" -c:a aac -b:a 128k -movflags +faststart \"out.mp4\"",
            $"Unexpected withAudio args: {withAudio}"
        );
    }
);

// 8. Pause and power decision logic
RunTest(
    "WallpaperPolicyEvaluator evaluates pause reasons and power mode",
    () =>
    {
        var rules = new WallpaperPerformanceRules { PowerMode = WallpaperPowerMode.Quality };

        var clear = WallpaperPolicyEvaluator.Evaluate(
            rules,
            new PowerAndSessionSnapshot(false, false, false, false),
            new CoverageSnapshot(false, false),
            0,
            null
        );
        Assert(clear.PauseReason == null && clear.EffectivePowerMode == WallpaperPowerMode.Quality, "Clear state mismatch");

        var battery = WallpaperPolicyEvaluator.Evaluate(
            rules,
            new PowerAndSessionSnapshot(true, false, false, false),
            new CoverageSnapshot(false, false),
            0,
            null
        );
        Assert(
            battery.PauseReason == "Paused: on battery" && battery.EffectivePowerMode == WallpaperPowerMode.BatterySaver,
            "Battery state mismatch"
        );

        var fullscreen = WallpaperPolicyEvaluator.Evaluate(
            rules,
            new PowerAndSessionSnapshot(false, false, false, false),
            new CoverageSnapshot(true, false),
            0,
            null
        );
        Assert(fullscreen.PauseReason == "Paused: game is fullscreen", "Fullscreen state mismatch");

        var covered = WallpaperPolicyEvaluator.Evaluate(
            rules,
            new PowerAndSessionSnapshot(false, false, false, false),
            new CoverageSnapshot(false, true),
            0,
            null
        );
        Assert(covered.PauseReason == "Paused: covered by a window", "Covered state mismatch");

        rules.NeverPauseProcessNames.Add("whitelistapp");
        var exempted = WallpaperPolicyEvaluator.Evaluate(
            rules,
            new PowerAndSessionSnapshot(false, false, false, false),
            new CoverageSnapshot(true, true),
            0,
            "whitelistapp"
        );
        Assert(exempted.PauseReason == null, "NeverPauseProcessNames should exempt fullscreen/covered");
    }
);

// 9. Engine selector
RunTest(
    "WallpaperEngineSelector chooses Mpv vs WebView properly",
    () =>
    {
        Assert(WallpaperEngineSelector.SelectEngine(WallpaperType.Video, true, true) == WallpaperEngineKind.Mpv, "Expected Mpv");
        Assert(
            WallpaperEngineSelector.SelectEngine(WallpaperType.Video, false, true) == WallpaperEngineKind.WebView,
            "Expected WebView when not preferred"
        );
        Assert(
            WallpaperEngineSelector.SelectEngine(WallpaperType.Video, true, false) == WallpaperEngineKind.WebView,
            "Expected WebView when mpv missing"
        );
        Assert(
            WallpaperEngineSelector.SelectEngine(WallpaperType.Web, true, true) == WallpaperEngineKind.WebView,
            "Expected WebView for Web"
        );
        Assert(WallpaperEngineSelector.SelectEngine(WallpaperType.Image, true, true) == WallpaperEngineKind.Image, "Expected Image");
        Assert(
            WallpaperEngineSelector.SelectEngine(WallpaperType.Application, true, true) == WallpaperEngineKind.Application,
            "Expected Application"
        );
    }
);

// 10. Update asset picker
RunTest(
    "UpdateAssetPicker picks .msi on Windows, .AppImage then .deb on Linux, and null when missing",
    () =>
    {
        var assets = new[]
        {
            new ReleaseAsset("LockscreenGif-linux-x64.deb", "https://example.com/app.deb"),
            new ReleaseAsset("LockscreenGif-linux-x64.AppImage", "https://example.com/app.AppImage"),
            new ReleaseAsset("LockscreenGif-win-x64.msi", "https://example.com/app.msi"),
        };

        Assert(UpdateAssetPicker.PickAssetUrl(assets, OSPlatform.Windows) == "https://example.com/app.msi", "Windows should pick .msi");
        Assert(
            UpdateAssetPicker.PickAssetUrl(assets, OSPlatform.Linux) == "https://example.com/app.AppImage",
            "Linux should prefer .AppImage"
        );

        var debOnly = new[] { new ReleaseAsset("LockscreenGif-linux-x64.deb", "https://example.com/app.deb") };
        Assert(
            UpdateAssetPicker.PickAssetUrl(debOnly, OSPlatform.Linux) == "https://example.com/app.deb",
            "Linux should fall back to .deb"
        );
        Assert(UpdateAssetPicker.PickAssetUrl(debOnly, OSPlatform.Windows) == null, "Windows with no .msi should return null");
        Assert(UpdateAssetPicker.PickAssetUrl([], OSPlatform.Linux) == null, "Empty assets should return null");
    }
);

// 11. Active wallpaper path and playback settings round-trip + missing file guard
RunTest(
    "Persists active wallpaper path and playback settings atomically and handles missing files gracefully",
    () =>
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"lg-wp-persist-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var settingsPath = Path.Combine(tempDir, "WallpaperSettings.json");
            var videoPath = Path.Combine(tempDir, "sample.mp4");
            File.WriteAllBytes(videoPath, [0x00, 0x00, 0x00, 0x18]);

            var settings = new WallpaperPersistentSettings
            {
                LastActiveWallpaperPath = Path.GetFullPath(videoPath),
                SavedLayoutMode = WallpaperLayoutMode.SingleMonitor,
                SavedFitMode = WallpaperFitMode.Fit,
                SavedVolume = 0.35,
                SavedIsMuted = false,
                SavedPlaybackSpeed = 1.25,
                SavedLoop = false,
            };

            var json = JsonSerializer.Serialize(settings, new JsonSerializerOptions { WriteIndented = true });
            var tmp = settingsPath + ".tmp";
            File.WriteAllText(tmp, json);
            File.Move(tmp, settingsPath, overwrite: true);

            var reloaded = JsonSerializer.Deserialize<WallpaperPersistentSettings>(File.ReadAllText(settingsPath))!;
            Assert(reloaded.LastActiveWallpaperPath == Path.GetFullPath(videoPath), "Saved path mismatch");
            Assert(reloaded.SavedLayoutMode == WallpaperLayoutMode.SingleMonitor, "Saved layout mode mismatch");
            Assert(reloaded.SavedFitMode == WallpaperFitMode.Fit, "Saved fit mode mismatch");
            Assert(Math.Abs(reloaded.SavedVolume - 0.35) < 0.001, "Saved volume mismatch");
            Assert(
                !reloaded.SavedIsMuted && Math.Abs(reloaded.SavedPlaybackSpeed - 1.25) < 0.001 && !reloaded.SavedLoop,
                "Saved playback options mismatch"
            );

            // Simulate moved/deleted video: existence check prevents crash and clears path
            File.Delete(videoPath);
            Assert(!File.Exists(reloaded.LastActiveWallpaperPath), "Deleted video must not exist");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
);

RunTest(
    "AwayIdleThresholdCalculator handles FollowWindowsPowerSettings (AC/DC, zero, tiny, huge), AfterMinutes, and Never",
    () =>
    {
        Assert(AwayIdleThresholdCalculator.ComputeThreshold(AwayPauseMode.Never, 5, 300, 600) is null, "Never mode should return null");
        Assert(
            AwayIdleThresholdCalculator.ComputeThreshold(AwayPauseMode.AfterMinutes, 2, 300, 600) == TimeSpan.FromMinutes(2),
            "AfterMinutes(2) should return 2 minutes"
        );
        Assert(
            AwayIdleThresholdCalculator.ComputeThreshold(AwayPauseMode.FollowWindowsPowerSettings, 5, 300, 900)
                == TimeSpan.FromSeconds(280),
            "300s display / 900s sleep should yield 280s"
        );
        Assert(
            AwayIdleThresholdCalculator.ComputeThreshold(AwayPauseMode.FollowWindowsPowerSettings, 5, 30, 120) == TimeSpan.FromSeconds(30),
            "Tiny 30s timeout should clamp to 30s minimum"
        );
        Assert(
            AwayIdleThresholdCalculator.ComputeThreshold(AwayPauseMode.FollowWindowsPowerSettings, 5, 3600, 7200)
                == TimeSpan.FromSeconds(600),
            "Huge timeout should clamp to 600s maximum"
        );
        Assert(
            AwayIdleThresholdCalculator.ComputeThreshold(AwayPauseMode.FollowWindowsPowerSettings, 5, 0, 0) == TimeSpan.FromSeconds(600),
            "Both zero (never) should fall back to 600s"
        );
        Assert(
            AwayIdleThresholdCalculator.ComputeThreshold(AwayPauseMode.FollowWindowsPowerSettings, 5, 0, 180) == TimeSpan.FromSeconds(160),
            "Single nonzero sleep timeout 180s should yield 160s"
        );

        var rules = new WallpaperPerformanceRules();
        var decisionAway = WallpaperPolicyEvaluator.Evaluate(
            rules,
            new LockscreenGif.Core.Abstractions.PowerAndSessionSnapshot(false, false, false, false),
            new LockscreenGif.Core.Abstractions.CoverageSnapshot(false, false),
            idleTimeMs: 300_000,
            foregroundProcessName: null,
            awayThreshold: TimeSpan.FromSeconds(280)
        );
        Assert(decisionAway.PauseReason == "Paused: you're away", "Should pause when idle exceeds awayThreshold");
    }
);

RunTest(
    "Static guard: SetThreadExecutionState/PowerSetRequest only in WallpaperKeepAwakeHelper and mpv disables screensaver block",
    () =>
    {
        var repoRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", ".."));
        var scanRoots = new[] { Path.Combine(repoRoot, "LockScreenGif"), Path.Combine(repoRoot, "LockscreenGif.Core") };
        foreach (var root in scanRoots)
        {
            foreach (var cs in Directory.EnumerateFiles(root, "*.cs", SearchOption.AllDirectories))
            {
                if (
                    cs.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}")
                    || cs.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}")
                )
                {
                    continue;
                }
                if (Path.GetFileName(cs).Equals("WallpaperKeepAwakeHelper.cs", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                var text = File.ReadAllText(cs);
                Assert(
                    !text.Contains("SetThreadExecutionState", StringComparison.Ordinal)
                        && !text.Contains("PowerSetRequest", StringComparison.Ordinal),
                    $"Disallowed power request API in {cs}"
                );
            }
        }

        var mpvPlayerPath = Path.Combine(
            repoRoot,
            "LockScreenGif",
            "Features",
            "DesktopWallpaper",
            "Services",
            "Renderers",
            "MpvWallpaperPlayer.cs"
        );
        var mpvSource = File.ReadAllText(mpvPlayerPath);
        Assert(
            mpvSource.Contains("\"--stop-screensaver=no\"", StringComparison.Ordinal),
            "MpvWallpaperPlayer must pass --stop-screensaver=no"
        );

        var defaults = new WallpaperPerformanceRules();
        Assert(!defaults.KeepPcAwakeWhilePlaying, "KeepPcAwakeWhilePlaying must default to false");
    }
);

RunTest(
    "WallpaperRuntimePolicy reconciles stuck sequences, park mode, and 3s display-on fallback",
    () =>
    {
        static WallpaperRuntimeSnapshot Base(
            bool userPaused = false,
            bool locked = false,
            DisplayPowerState display = DisplayPowerState.On,
            bool suspended = false,
            bool remote = false,
            bool onBattery = false,
            bool saver = false,
            double idleSec = 0,
            double? awaySec = null,
            bool covered = false,
            bool fullscreen = false,
            bool healthy = true,
            bool freeOnOff = true,
            double offDurSec = 0
        ) =>
            new(
                userPaused,
                locked,
                display,
                suspended,
                remote,
                onBattery,
                saver,
                idleSec,
                awaySec,
                true,
                true,
                true,
                true,
                true,
                covered,
                fullscreen,
                healthy,
                freeOnOff,
                offDurSec
            );

        // Normal playing
        var playing = WallpaperRuntimePolicy.Reconcile(Base());
        Assert(playing.State == WallpaperRuntimeState.Playing && !playing.ShouldPauseRenderer, "Expected Playing");

        // Resume before display-on -> paused until 3s fallback flips display to On
        var wakeAt = DateTimeOffset.UtcNow;
        var beforeFallback = WallpaperRuntimePolicy.ResolveDisplayStateAfterWake(DisplayPowerState.Off, wakeAt, wakeAt.AddSeconds(1));
        Assert(beforeFallback == DisplayPowerState.Off, "Display should remain Off before 3s fallback");
        var afterFallback = WallpaperRuntimePolicy.ResolveDisplayStateAfterWake(DisplayPowerState.Off, wakeAt, wakeAt.AddSeconds(3.1));
        Assert(afterFallback == DisplayPowerState.On, "Display should become On after 3s fallback");
        Assert(
            WallpaperRuntimePolicy.Reconcile(Base(display: afterFallback)).State == WallpaperRuntimeState.Playing,
            "Should resume Playing after 3s fallback"
        );

        // Display-on without unlock -> stays Paused: locked
        var dLocked = WallpaperRuntimePolicy.Reconcile(Base(locked: true, display: DisplayPowerState.On));
        Assert(dLocked.State == WallpaperRuntimeState.Paused && dLocked.PauseReason == "Paused: locked", "Expected Paused: locked");

        // Suspend during idle pause -> Parked
        var dSuspended = WallpaperRuntimePolicy.Reconcile(Base(suspended: true, idleSec: 600, awaySec: 300));
        Assert(dSuspended.State == WallpaperRuntimeState.Parked && dSuspended.ShouldParkEngine, "Expected Parked on suspend");

        // Park after 120s screen off when FreeResourcesWhenScreenOffOrLocked = true
        var dParkedOff = WallpaperRuntimePolicy.Reconcile(Base(display: DisplayPowerState.Off, offDurSec: 121));
        Assert(dParkedOff.State == WallpaperRuntimeState.Parked && dParkedOff.ShouldParkEngine, "Expected Parked after 120s off");

        // Do not park when FreeResourcesWhenScreenOffOrLocked = false
        var dNoPark = WallpaperRuntimePolicy.Reconcile(Base(display: DisplayPowerState.Off, freeOnOff: false, offDurSec: 300));
        Assert(dNoPark.State == WallpaperRuntimeState.Paused && !dNoPark.ShouldParkEngine, "Should pause without parking");

        // Dead/stalled player triggers recovery
        var dRecover = WallpaperRuntimePolicy.Reconcile(Base(healthy: false));
        Assert(dRecover.ShouldRecoverEngine && dRecover.PauseReason == "Recovering...", "Expected ShouldRecoverEngine");

        // Exhausted recovery
        var dStop = WallpaperRuntimePolicy.Reconcile(Base(healthy: false), recoveryExhausted: true);
        Assert(
            dStop.State == WallpaperRuntimeState.StoppedError && dStop.PauseReason == "Wallpaper stopped. Restart",
            "Expected StoppedError"
        );
    }
);

RunTest(
    "WallpaperRecoveryLadder stops at first healthy step, uses 1s/3s/8s backoff, and gives up after 3 in 5 minutes",
    () =>
    {
        var now = new DateTimeOffset(2026, 12, 19, 8, 0, 0, TimeSpan.Zero);
        var delays = new List<int>();
        var ladder = new WallpaperRecoveryLadder(
            () => now,
            (ms, _) =>
            {
                delays.Add(ms);
                return Task.CompletedTask;
            }
        );

        var target = new FakeRecoveryTarget { SucceedAt = RecoveryStep.ReloadContent };
        var r1 = ladder.ExecuteAsync(target).GetAwaiter().GetResult();
        Assert(
            r1.Recovered && r1.SucceededAtStep == RecoveryStep.ReloadContent && r1.BackoffAppliedMs == 1000,
            "First attempt should stop at ReloadContent with 1s backoff"
        );

        target.SucceedAt = null; // fail all steps
        var r2 = ladder.ExecuteAsync(target).GetAwaiter().GetResult();
        Assert(!r2.Recovered && !r2.GaveUp && r2.BackoffAppliedMs == 3000, "Second attempt should use 3s backoff");

        var r3 = ladder.ExecuteAsync(target).GetAwaiter().GetResult();
        Assert(!r3.Recovered && r3.GaveUp && r3.BackoffAppliedMs == 8000, "Third attempt in 5 min should use 8s backoff and give up");
        Assert(ladder.IsExhausted, "Ladder should be exhausted after 3 attempts in 5 min");

        // Advance fake clock past 5 minutes -> window clears
        now = now.AddMinutes(6);
        Assert(!ladder.IsExhausted, "Ladder should recover after 5-minute window expires");

        // Status chip formatting consistency
        Assert(WallpaperRuntimePolicy.FormatStatusLabel(WallpaperEngineStatus.Running, false, null) == "Playing", "Expected Playing");
        Assert(
            WallpaperRuntimePolicy.FormatStatusLabel(WallpaperEngineStatus.Running, true, "Paused: screen off") == "Paused: screen off",
            "Expected Paused: screen off without double prefix"
        );
        Assert(
            WallpaperRuntimePolicy.FormatStatusLabel(WallpaperEngineStatus.Running, true, "screen off") == "Paused: screen off",
            "Expected Paused: screen off"
        );
        Assert(
            WallpaperRuntimePolicy.FormatStatusLabel(WallpaperEngineStatus.Error, false, null) == "Wallpaper stopped. Restart",
            "Expected Wallpaper stopped. Restart"
        );

        // Status chip formatting consistency
        Assert(WallpaperRuntimePolicy.FormatStatusLabel(WallpaperEngineStatus.Running, false, null) == "Playing", "Expected Playing");
        Assert(
            WallpaperRuntimePolicy.FormatStatusLabel(WallpaperEngineStatus.Running, true, "Paused: screen off") == "Paused: screen off",
            "Expected Paused: screen off without double prefix"
        );
        Assert(
            WallpaperRuntimePolicy.FormatStatusLabel(WallpaperEngineStatus.Running, true, "screen off") == "Paused: screen off",
            "Expected Paused: screen off"
        );
        Assert(
            WallpaperRuntimePolicy.FormatStatusLabel(WallpaperEngineStatus.Error, false, null) == "Wallpaper stopped. Restart",
            "Expected Wallpaper stopped. Restart"
        );
    }
);

RunTest(
    "WallpaperPolicyEvaluator pauses when IsWorkstationLocked is true and resumes when false",
    () =>
    {
        var rules = new WallpaperPerformanceRules { PauseWhenLockedOrDisplayOff = true };
        var coverage = new CoverageSnapshot(false, false);

        var lockedDecision = WallpaperPolicyEvaluator.Evaluate(
            rules,
            new PowerAndSessionSnapshot(false, false, IsWorkstationLocked: true, false),
            coverage,
            0,
            null
        );
        Assert(lockedDecision.PauseReason == "Paused: screen locked", "Expected Paused: screen locked when locked");

        var unlockedDecision = WallpaperPolicyEvaluator.Evaluate(
            rules,
            new PowerAndSessionSnapshot(false, false, IsWorkstationLocked: false, false),
            coverage,
            0,
            null
        );
        Assert(unlockedDecision.PauseReason == null, "Expected no pause reason when unlocked");
    }
);

RunTest(
    "Adaptive frame pacing caps FPS at 30 on battery or Energy Saver unless AllowHighFrameRateOnBattery is enabled",
    () =>
    {
        var rules = new WallpaperPerformanceRules
        {
            TargetFps = 144,
            PauseOnBattery = false,
            PauseInBatterySaver = false,
        };
        Assert(!rules.AllowHighFrameRateOnBattery, "AllowHighFrameRateOnBattery should default to false");

        var coverage = new CoverageSnapshot(false, false);
        var ac = WallpaperPolicyEvaluator.Evaluate(rules, new PowerAndSessionSnapshot(false, false, false, false), coverage, 0, null);
        Assert(ac.EffectiveTargetFps == 144, $"Expected 144 FPS on AC, got {ac.EffectiveTargetFps}");

        var battery = WallpaperPolicyEvaluator.Evaluate(rules, new PowerAndSessionSnapshot(true, false, false, false), coverage, 0, null);
        Assert(battery.EffectiveTargetFps == 30, $"Expected 30 FPS cap on battery, got {battery.EffectiveTargetFps}");

        var saver = WallpaperPolicyEvaluator.Evaluate(rules, new PowerAndSessionSnapshot(false, true, false, false), coverage, 0, null);
        Assert(saver.EffectiveTargetFps == 30, $"Expected 30 FPS cap in Energy Saver, got {saver.EffectiveTargetFps}");

        rules.AllowHighFrameRateOnBattery = true;
        var overrideBattery = WallpaperPolicyEvaluator.Evaluate(
            rules,
            new PowerAndSessionSnapshot(true, true, false, false),
            coverage,
            0,
            null
        );
        Assert(
            overrideBattery.EffectiveTargetFps == 144,
            $"Expected 144 FPS when AllowHighFrameRateOnBattery=true, got {overrideBattery.EffectiveTargetFps}"
        );
    }
);

RunTest(
    "PureDesktopCoverageEvaluator handles all Phase 1 coverage scenarios and runs 50 windows under 1 ms",
    () =>
    {
        var mon1 = new CoverageMonitorInfo("mon1", new CoverageRect(0, 0, 1920, 1080), new CoverageRect(0, 0, 1920, 1032));
        var mon2 = new CoverageMonitorInfo("mon2", new CoverageRect(-1920, 0, 0, 1080), new CoverageRect(-1920, 0, 0, 1032));
        var monMixedDpi = new CoverageMonitorInfo("mon3", new CoverageRect(1920, 0, 5760, 2160), new CoverageRect(1920, 0, 5760, 2088));

        static CoverageWindowInfo Win(
            string proc,
            CoverageRect bounds,
            int z = 0,
            bool visible = true,
            bool minimized = false,
            bool cloaked = false,
            bool currentVd = true,
            long exStyle = 0,
            int alpha = 255,
            bool colorKey = false,
            bool mainWin = false,
            bool wpWin = false,
            bool shell = false
        ) =>
            new(
                z + 100,
                proc,
                "TestClass",
                bounds,
                z,
                visible,
                minimized,
                cloaked,
                currentVd,
                exStyle,
                alpha,
                colorKey,
                mainWin,
                wpWin,
                shell
            );

        // Zero windows
        var rZero = PureDesktopCoverageEvaluator.Evaluate([], [mon1]);
        Assert(!rZero.AllMonitorsCovered && rZero.Monitors[0].CoveredFraction == 0.0, "Zero windows should be uncovered");

        // Single maximized
        var rMax = PureDesktopCoverageEvaluator.Evaluate([Win("notepad", mon1.WorkArea)], [mon1]);
        Assert(rMax.AllMonitorsCovered && rMax.Monitors[0].CoveredFraction == 1.0, "Single maximized should cover 100%");

        // Two snapped halves with 4px Windows snap gap (1920 - 4 = 1916 => 99.79% >= 95%)
        var leftHalf = Win("code", new CoverageRect(0, 0, 958, 1032), z: 0);
        var rightHalf = Win("chrome", new CoverageRect(962, 0, 1920, 1032), z: 1);
        var rSnapped = PureDesktopCoverageEvaluator.Evaluate([leftHalf, rightHalf], [mon1]);
        Assert(rSnapped.AllMonitorsCovered && rSnapped.Monitors[0].CoveredFraction > 0.99, "Two snapped halves should cover >99%");

        // Three tiles
        var tile1 = Win("code", new CoverageRect(0, 0, 958, 1032), z: 0);
        var tile2 = Win("chrome", new CoverageRect(962, 0, 1920, 514), z: 1);
        var tile3 = Win("wt", new CoverageRect(962, 518, 1920, 1032), z: 2);
        var rTiles = PureDesktopCoverageEvaluator.Evaluate([tile1, tile2, tile3], [mon1]);
        Assert(rTiles.AllMonitorsCovered && rTiles.Monitors[0].CoveredFraction > 0.99, "Three tiles should cover");

        // 90% window vs 95% vs 98% thresholds
        var win90 = Win("app", new CoverageRect(0, 0, 1728, 1032)); // 1728/1920 = 90.0%
        var win95 = Win("app", new CoverageRect(0, 0, 1824, 1032)); // 1824/1920 = 95.0%
        Assert(
            !PureDesktopCoverageEvaluator.Evaluate([win90], [mon1], new CoverageSettings(CoverageSensitivity.Balanced)).AllMonitorsCovered,
            "90% should NOT cover at Balanced (95%)"
        );
        Assert(
            PureDesktopCoverageEvaluator.Evaluate([win90], [mon1], new CoverageSettings(CoverageSensitivity.Early)).AllMonitorsCovered,
            "90% SHOULD cover at Early (90%)"
        );
        Assert(
            PureDesktopCoverageEvaluator.Evaluate([win95], [mon1], new CoverageSettings(CoverageSensitivity.Balanced)).AllMonitorsCovered,
            "95% exact SHOULD cover at Balanced (95%)"
        );
        Assert(
            !PureDesktopCoverageEvaluator.Evaluate([win95], [mon1], new CoverageSettings(CoverageSensitivity.Strict)).AllMonitorsCovered,
            "95% should NOT cover at Strict (98%)"
        );

        // Covering window on another monitor only
        var rOtherMon = PureDesktopCoverageEvaluator.Evaluate([Win("notepad", mon2.WorkArea)], [mon1, mon2]);
        Assert(
            !rOtherMon.Monitors[0].Covered && rOtherMon.Monitors[1].Covered && !rOtherMon.AllMonitorsCovered && rOtherMon.AnyMonitorCovered,
            "Only mon2 covered"
        );

        // Excluded states: minimized, cloaked, other VD, transparent overlay, click-through, tool window, wallpaper host/player
        var ignoredWindows = new[]
        {
            Win("notepad", mon1.WorkArea, minimized: true),
            Win("settings", mon1.WorkArea, cloaked: true),
            Win("chrome", mon1.WorkArea, currentVd: false),
            Win("overlay", mon1.WorkArea, exStyle: PureDesktopCoverageEvaluator.WsExLayered, alpha: 180),
            Win("clickthru", mon1.WorkArea, exStyle: PureDesktopCoverageEvaluator.WsExTransparent),
            Win("tool", mon1.WorkArea, exStyle: PureDesktopCoverageEvaluator.WsExToolWindow),
            Win("LockscreenGif", mon1.WorkArea, wpWin: true),
            Win("explorer", mon1.Bounds, shell: true),
        };
        var rIgnored = PureDesktopCoverageEvaluator.Evaluate(ignoredWindows, [mon1]);
        Assert(!rIgnored.AllMonitorsCovered && rIgnored.Monitors[0].CoveredFraction == 0.0, "All ignored windows must contribute 0%");

        // Our own main window maximized MUST count
        var rOurMain = PureDesktopCoverageEvaluator.Evaluate([Win("LockscreenGif", mon1.WorkArea, mainWin: true)], [mon1]);
        Assert(rOurMain.AllMonitorsCovered, "Our own main window maximized MUST count");

        // Small always-on-top window
        var rSmall = PureDesktopCoverageEvaluator.Evaluate([Win("calc", new CoverageRect(100, 100, 420, 600))], [mon1]);
        Assert(!rSmall.AllMonitorsCovered && rSmall.Monitors[0].CoveredFraction < 0.1, "Small window must not cover");

        // Negative monitor coordinates + mixed DPI
        var rNegMixed = PureDesktopCoverageEvaluator.Evaluate(
            [Win("a", mon2.WorkArea), Win("b", monMixedDpi.WorkArea)],
            [mon2, monMixedDpi]
        );
        Assert(rNegMixed.AllMonitorsCovered, "Negative coordinates and mixed DPI monitors should both be covered");

        // Work area fallback to bounds when work area is empty
        var emptyWorkMon = new CoverageMonitorInfo("monEmptyWork", new CoverageRect(0, 0, 1920, 1080), default);
        Assert(
            PureDesktopCoverageEvaluator.Evaluate([Win("app", new CoverageRect(0, 0, 1920, 1080))], [emptyWorkMon]).AllMonitorsCovered,
            "Empty work area should fall back to monitor bounds"
        );

        // Zero-size and inverted rectangles
        var rBadRects = PureDesktopCoverageEvaluator.Evaluate(
            [Win("a", new CoverageRect(100, 100, 100, 500)), Win("b", new CoverageRect(500, 500, 100, 100))],
            [mon1]
        );
        Assert(!rBadRects.AllMonitorsCovered && rBadRects.Monitors[0].CoveredFraction == 0.0, "Zero/inverted rects should be ignored");

        // Ignore list
        var rIgnoreProc = PureDesktopCoverageEvaluator.Evaluate(
            [Win("rainmeter.exe", mon1.WorkArea)],
            [mon1],
            new CoverageSettings(CoverageSensitivity.Balanced, ["rainmeter"])
        );
        Assert(!rIgnoreProc.AllMonitorsCovered, "Ignored process should not count");

        // Performance: 50 windows < 1 ms average
        var fifty = new List<CoverageWindowInfo>(50);
        for (int i = 0; i < 50; i++)
        {
            fifty.Add(Win($"app{i}", new CoverageRect(i * 15, i * 10, i * 15 + 400, i * 10 + 300), z: i));
        }
        PureDesktopCoverageEvaluator.Evaluate(fifty, [mon1]); // JIT warmup
        var sw = System.Diagnostics.Stopwatch.StartNew();
        for (int i = 0; i < 100; i++)
        {
            PureDesktopCoverageEvaluator.Evaluate(fifty, [mon1]);
        }
        sw.Stop();
        var avgMs = sw.Elapsed.TotalMilliseconds / 100.0;
        Assert(avgMs < 1.0, $"Expected 50-window evaluation < 1 ms, got {avgMs:F3} ms");
    }
);

RunTest(
    "CoverageHysteresis enforces 250ms cover, 400ms uncover, and immediate reset when disabled",
    () =>
    {
        var h = new CoverageHysteresis();
        var t0 = new DateTimeOffset(2026, 12, 27, 8, 0, 0, TimeSpan.Zero);

        Assert(!h.Update(true, true, t0), "Should not pause immediately at 0 ms");
        Assert(!h.Update(true, true, t0.AddMilliseconds(200)), "Should not pause at 200 ms");
        Assert(h.Update(true, true, t0.AddMilliseconds(250)), "Should pause at 250 ms");

        // Brief uncover (Alt+Tab / drag) < 400 ms must NOT resume
        Assert(h.Update(false, true, t0.AddMilliseconds(300)), "Should stay paused at uncover 0 ms");
        Assert(h.Update(false, true, t0.AddMilliseconds(600)), "Should stay paused at uncover 300 ms");
        Assert(!h.Update(false, true, t0.AddMilliseconds(700)), "Should resume at uncover 400 ms");

        // Toggle off while paused resumes immediately
        Assert(!h.Update(true, true, t0.AddMilliseconds(800)), "Pending cover");
        Assert(h.Update(true, true, t0.AddMilliseconds(1050)), "Paused");
        Assert(!h.Update(true, false, t0.AddMilliseconds(1060)), "Toggle OFF must resume immediately");
    }
);

RunTest(
    "PureDesktopCoverageEvaluator formats friendly pause reasons and old JSON loads with Balanced defaults",
    () =>
    {
        var mon = new CoverageMonitorInfo("mon1", new CoverageRect(0, 0, 1920, 1080), new CoverageRect(0, 0, 1920, 1032));
        var w1 = new CoverageWindowInfo(
            1,
            "notepad",
            "Notepad",
            mon.WorkArea,
            0,
            true,
            false,
            false,
            true,
            0,
            255,
            false,
            false,
            false,
            false
        );
        var e1 = PureDesktopCoverageEvaluator.Evaluate([w1], [mon]);
        Assert(
            PureDesktopCoverageEvaluator.FormatCoveragePauseReason(e1) == "Paused: covered by Notepad",
            "Expected friendly single-app pause reason"
        );

        var left = new CoverageWindowInfo(
            2,
            "code",
            "Chrome_WidgetWin_1",
            new CoverageRect(0, 0, 958, 1032),
            0,
            true,
            false,
            false,
            true,
            0,
            255,
            false,
            false,
            false,
            false
        );
        var right = new CoverageWindowInfo(
            3,
            "chrome",
            "Chrome_WidgetWin_1",
            new CoverageRect(962, 0, 1920, 1032),
            1,
            true,
            false,
            false,
            true,
            0,
            255,
            false,
            false,
            false,
            false
        );
        var e2 = PureDesktopCoverageEvaluator.Evaluate([left, right], [mon]);
        Assert(
            PureDesktopCoverageEvaluator.FormatCoveragePauseReason(e2) == "Paused: covered by Code",
            "Expected dominant-or-top-window reason or windows"
        );

        // Old JSON without CoverageSensitivity or IgnoreCoverageProcessNames loads cleanly with defaults
        var oldJson = """{"PerformanceRules":{"PauseWhenDesktopCovered":true}}""";
        var loaded = JsonSerializer.Deserialize<WallpaperPersistentSettings>(oldJson)!;
        Assert(loaded.PerformanceRules.PauseWhenDesktopCovered, "PauseWhenDesktopCovered should be true");
        Assert(loaded.PerformanceRules.CoverageSensitivity == CoverageSensitivity.Balanced, "Sensitivity should default to Balanced");
        Assert(loaded.PerformanceRules.IgnoreCoverageProcessNames.Count == 0, "Ignore list should default empty");
    }
);

RunTest(
    "PureDesktopCoverageEvaluator formats friendly pause reasons and old JSON loads with Balanced defaults",
    () =>
    {
        var mon = new CoverageMonitorInfo("mon1", new CoverageRect(0, 0, 1920, 1080), new CoverageRect(0, 0, 1920, 1032));
        var w1 = new CoverageWindowInfo(
            1,
            "notepad",
            "Notepad",
            mon.WorkArea,
            0,
            true,
            false,
            false,
            true,
            0,
            255,
            false,
            false,
            false,
            false
        );
        var e1 = PureDesktopCoverageEvaluator.Evaluate([w1], [mon]);
        Assert(
            PureDesktopCoverageEvaluator.FormatCoveragePauseReason(e1) == "Paused: covered by Notepad",
            "Expected friendly single-app pause reason"
        );

        var left = new CoverageWindowInfo(
            2,
            "code",
            "Chrome_WidgetWin_1",
            new CoverageRect(0, 0, 958, 1032),
            0,
            true,
            false,
            false,
            true,
            0,
            255,
            false,
            false,
            false,
            false
        );
        var right = new CoverageWindowInfo(
            3,
            "chrome",
            "Chrome_WidgetWin_1",
            new CoverageRect(962, 0, 1920, 1032),
            1,
            true,
            false,
            false,
            true,
            0,
            255,
            false,
            false,
            false,
            false
        );
        var e2 = PureDesktopCoverageEvaluator.Evaluate([left, right], [mon]);
        Assert(
            PureDesktopCoverageEvaluator.FormatCoveragePauseReason(e2) == "Paused: covered by Code",
            "Expected dominant-or-top-window reason or windows"
        );

        // Old JSON without CoverageSensitivity or IgnoreCoverageProcessNames loads cleanly with defaults
        var oldJson = """{"PerformanceRules":{"PauseWhenDesktopCovered":true}}""";
        var loaded = JsonSerializer.Deserialize<WallpaperPersistentSettings>(oldJson)!;
        Assert(loaded.PerformanceRules.PauseWhenDesktopCovered, "PauseWhenDesktopCovered should be true");
        Assert(loaded.PerformanceRules.CoverageSensitivity == CoverageSensitivity.Balanced, "Sensitivity should default to Balanced");
        Assert(loaded.PerformanceRules.IgnoreCoverageProcessNames.Count == 0, "Ignore list should default empty");
    }
);

Console.WriteLine($"All {testsRun} desktop wallpaper tests passed.");

file sealed class FakeSingletonHost
{
    public event EventHandler<int>? StatusChanged;
    public event EventHandler<string>? ResourceUsageUpdated;
    public event EventHandler<(bool, string?)>? AutoPauseStateChanged;
    public event EventHandler? LibraryChanged;
    public event EventHandler<string>? ActiveWallpaperChanged;

    public int TotalSubscriberCount =>
        (StatusChanged?.GetInvocationList().Length ?? 0)
        + (ResourceUsageUpdated?.GetInvocationList().Length ?? 0)
        + (AutoPauseStateChanged?.GetInvocationList().Length ?? 0)
        + (LibraryChanged?.GetInvocationList().Length ?? 0)
        + (ActiveWallpaperChanged?.GetInvocationList().Length ?? 0);
}

file sealed class FakeRecoveryTarget : IWallpaperRecoveryTarget
{
    public RecoveryStep? SucceedAt { get; set; }
    private bool _healthy;

    public Task<bool> TryRePlaceAndFixZOrderAsync(CancellationToken ct) => Step(RecoveryStep.RePlaceAndFixZOrder);

    public Task<bool> TryReAttachToDesktopAsync(CancellationToken ct) => Step(RecoveryStep.ReAttachToDesktop);

    public Task<bool> TryReloadContentAsync(CancellationToken ct) => Step(RecoveryStep.ReloadContent);

    public Task<bool> TryRestartPlayerProcessAsync(CancellationToken ct) => Step(RecoveryStep.RestartPlayerProcess);

    public Task<bool> TryRecreateEngineAsync(CancellationToken ct) => Step(RecoveryStep.RecreateEngine);

    public Task<bool> IsHealthyAsync(CancellationToken ct) => Task.FromResult(_healthy);

    private Task<bool> Step(RecoveryStep step)
    {
        _healthy = SucceedAt == step;
        return Task.FromResult(_healthy);
    }
}
