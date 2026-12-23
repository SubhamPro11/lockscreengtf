using System.Diagnostics;
using System.Text.Json;
using LockscreenGif.Core.Features.CloudGallery;
using LockscreenGif.Core.Features.Lockscreen;
using LockscreenGif.Features.DesktopWallpaper.Models;

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException($"Assertion failed: {message}");
    }
}

var tempRoot = Path.Combine(Path.GetTempPath(), $"lsg-ux-tests-{Process.GetCurrentProcess().Id}");
Directory.CreateDirectory(tempRoot);

try
{
    var pendingPath = Path.Combine(tempRoot, "pending.json");
    var t0 = new DateTimeOffset(2026, 12, 23, 8, 0, 0, TimeSpan.Zero);

    // 1. Pending decision write, read, expiry, corruption
    Assert(PendingLockscreenDecisionStore.TryLoadActive(t0, pendingPath) is null, "Missing file should return null.");
    PendingLockscreenDecisionStore.Save("4.27.1", t0, pendingPath);
    var active = PendingLockscreenDecisionStore.TryLoadActive(t0.AddHours(2), pendingPath);
    Assert(active is not null && active.AppVersion == "4.27.1", "Fresh decision should load.");

    var expired = PendingLockscreenDecisionStore.TryLoadActive(t0.AddHours(24).AddSeconds(1), pendingPath);
    Assert(expired is null && !File.Exists(pendingPath), "Expired decision should return null and clear file.");

    File.WriteAllText(pendingPath, "{corrupt json");
    Assert(PendingLockscreenDecisionStore.TryLoadActive(t0, pendingPath) is null, "Corrupt file should be ignored.");

    // 2. Restore sequence: both succeed
    var coord = new RestoreSequenceCoordinator();
    var r1 = await coord.RunAsync(
        stopWallpaper: true,
        restoreLockscreen: true,
        _ => Task.FromResult((true, (string?)null)),
        _ => Task.FromResult((true, (string?)null))
    );
    Assert(r1 is not null && r1.AllRequestedSucceeded, "Both steps should succeed.");

    // 3. One failure / UAC declined does not block the other step
    var r2 = await coord.RunAsync(
        stopWallpaper: true,
        restoreLockscreen: true,
        _ => Task.FromResult((true, (string?)null)),
        _ => Task.FromResult((false, (string?)"Administrator approval was declined."))
    );
    Assert(
        r2 is not null && r2.WallpaperSucceeded && !r2.LockscreenSucceeded,
        "Wallpaper should succeed even if lockscreen UAC is declined."
    );

    // 4. Nothing running (only lockscreen requested)
    var r3 = await coord.RunAsync(
        stopWallpaper: false,
        restoreLockscreen: true,
        _ => throw new InvalidOperationException("Should not be called"),
        _ => Task.FromResult((true, (string?)null))
    );
    Assert(r3 is not null && !r3.WallpaperAttempted && r3.LockscreenSucceeded, "Skipped wallpaper should not be attempted.");

    // 5. Double-click / overlapping guard
    var gate = new TaskCompletionSource();
    var firstTask = coord.RunAsync(
        true,
        false,
        async _ =>
        {
            await gate.Task;
            return (true, null);
        },
        _ => Task.FromResult((true, (string?)null))
    );
    var second = await coord.RunAsync(
        true,
        false,
        _ => Task.FromResult((true, (string?)null)),
        _ => Task.FromResult((true, (string?)null))
    );
    Assert(second is null, "Overlapping restore call must be ignored.");
    gate.SetResult();
    await firstTask;

    // 6. WallpaperAppearance clamping, mapping, and old JSON backward compatibility
    var clamped = new WallpaperAppearance(DimPercent: 95, SaturationPercent: 250, Speed: 0.1, FocusX: -1, FocusY: 2).Clamped();
    Assert(clamped.DimPercent == 70 && clamped.SaturationPercent == 200 && clamped.Speed == 0.25, "Appearance should clamp.");
    Assert(clamped.FocusX == 0 && clamped.FocusY == 1, "Focus should clamp to 0..1.");
    Assert(clamped.ToMpvBrightness() == -70 && clamped.ToMpvSaturation() == 100, "mpv property mapping.");
    Assert(WallpaperAppearance.Default.IsNeutral && WallpaperAppearance.Default.ToWebViewFilterCss() == "none", "Neutral defaults.");
    Assert(clamped.ToWebViewFilterCss() == "brightness(0.30) saturate(2.00)", "WebView2 CSS filter mapping.");
    Assert(clamped.ToWebViewObjectPositionCss() == "0.0% 100.0%", "WebView2 object-position mapping.");

    var oldJson = """{"library":[{"id":"1","title":"Old","sourcePathOrUrl":"C:\\v.mp4"}],"savedPlaybackSpeed":1.0}""";
    var loadedOld = JsonSerializer.Deserialize<WallpaperPersistentSettings>(
        oldJson,
        new JsonSerializerOptions { PropertyNameCaseInsensitive = true }
    );
    Assert(
        loadedOld is not null && loadedOld.SavedAppearance.IsNeutral && loadedOld.Library[0].Appearance.IsNeutral,
        "Old JSON should default Appearance to neutral."
    );

    // 7. Starter sample filtering, 5 MB cap, author/license, offline hiding, max 4
    var now = new DateTimeOffset(2026, 12, 23, 0, 0, 0, TimeSpan.Zero);
    CloudCatalogItem MakeItem(string id, bool starter, long sizeBytes, string author = "A", string license = "CC0") =>
        new()
        {
            Id = id,
            Title = id,
            Author = author,
            License = license,
            Category = "Nature",
            Starter = starter,
            Variants =
            [
                new CloudVariant
                {
                    Label = "720p",
                    Format = "mp4",
                    SizeBytes = sizeBytes,
                    Sha256 = new string('a', 64),
                    Url = $"https://cdn.example.com/{id}.mp4",
                },
            ],
        };

    var manifest = new CloudCatalogManifest
    {
        Items =
        [
            MakeItem("ok-1", true, 2_000_000),
            MakeItem("too-big", true, CloudStarterSelector.MaxStarterBytes + 1),
            MakeItem("no-author", true, 1_000_000, author: ""),
            MakeItem("no-license", true, 1_000_000, license: ""),
            MakeItem("not-starter", false, 1_000_000),
            MakeItem("ok-2", true, 3_000_000),
            MakeItem("ok-3", true, 4_000_000),
            MakeItem("ok-4", true, 4_500_000),
            MakeItem("ok-5", true, 4_900_000),
        ],
    };
    var starters = CloudStarterSelector.SelectStarterItems(manifest, now);
    Assert(
        starters.Count == 4 && starters.All(s => s.Variant.SizeBytes <= CloudStarterSelector.MaxStarterBytes),
        "Should cap at 4 valid <=5MB starter items."
    );
    Assert(!CloudStarterSelector.ShouldShowStarterButton(manifest, now, isOnline: false), "Hidden when offline.");
    Assert(!CloudStarterSelector.ShouldShowStarterButton(new CloudCatalogManifest(), now, isOnline: true), "Hidden when empty.");
    Assert(CloudStarterSelector.ShouldShowStarterButton(manifest, now, isOnline: true), "Visible when online with valid starters.");

    Console.WriteLine("PASS: UxTrustAppearance.Tests (7 checks passed)");
}
finally
{
    try
    {
        Directory.Delete(tempRoot, recursive: true);
    }
    catch { }
}
