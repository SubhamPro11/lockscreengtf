using LockscreenGif.Features.DesktopWallpaper.Models;
using LockscreenGif.Features.DesktopWallpaper.Services.Library;
using LockscreenGif.Features.DesktopWallpaper.Services.Media;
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
