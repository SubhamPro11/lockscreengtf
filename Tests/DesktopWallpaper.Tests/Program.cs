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
