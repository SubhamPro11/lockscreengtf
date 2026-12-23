using System.Diagnostics;
using LockscreenGif.Core.Features.Lockscreen;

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

    Console.WriteLine("PASS: UxTrustAppearance.Tests (5 checks passed)");
}
finally
{
    try
    {
        Directory.Delete(tempRoot, recursive: true);
    }
    catch { }
}
