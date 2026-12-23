using System.Diagnostics;
using System.Text.Json;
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

    Console.WriteLine("PASS: UxTrustAppearance.Tests (6 checks passed)");
}
finally
{
    try
    {
        Directory.Delete(tempRoot, recursive: true);
    }
    catch { }
}
