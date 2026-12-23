using System.Text.Json;

namespace LockscreenGif.Core.Features.Lockscreen;

public sealed record PendingLockscreenDecision(int Version, DateTimeOffset AppliedAtUtc, string AppVersion);

public sealed record RestoreSequenceResult(
    bool WallpaperAttempted,
    bool WallpaperSucceeded,
    string? WallpaperError,
    bool LockscreenAttempted,
    bool LockscreenSucceeded,
    string? LockscreenError
)
{
    public bool AllRequestedSucceeded => (!WallpaperAttempted || WallpaperSucceeded) && (!LockscreenAttempted || LockscreenSucceeded);
}

public static class PendingLockscreenDecisionStore
{
    public const int CurrentVersion = 1;
    public static readonly TimeSpan DecisionTtl = TimeSpan.FromHours(24);

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    public static string GetDefaultPath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LockscreenGif",
            "pending-lockscreen-decision.json"
        );

    public static void Save(string appVersion, DateTimeOffset? nowUtc = null, string? filePath = null)
    {
        var path = filePath ?? GetDefaultPath();
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var record = new PendingLockscreenDecision(CurrentVersion, nowUtc ?? DateTimeOffset.UtcNow, appVersion);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(record, JsonOptions));
        File.Move(tmp, path, overwrite: true);
    }

    public static PendingLockscreenDecision? TryLoadActive(DateTimeOffset? nowUtc = null, string? filePath = null)
    {
        var path = filePath ?? GetDefaultPath();
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(path);
            var doc = JsonSerializer.Deserialize<PendingLockscreenDecision>(json, JsonOptions);
            if (doc is null || doc.Version != CurrentVersion || doc.AppliedAtUtc == default)
            {
                Clear(path);
                return null;
            }

            var now = nowUtc ?? DateTimeOffset.UtcNow;
            var age = now - doc.AppliedAtUtc;
            if (age < TimeSpan.Zero || age >= DecisionTtl)
            {
                Clear(path);
                return null;
            }

            return doc;
        }
        catch
        {
            Clear(path);
            return null;
        }
    }

    public static void Clear(string? filePath = null)
    {
        var path = filePath ?? GetDefaultPath();
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch { }
    }
}

public sealed class RestoreSequenceCoordinator
{
    private int _running;

    public bool IsRunning => Volatile.Read(ref _running) == 1;

    public async Task<RestoreSequenceResult?> RunAsync(
        bool stopWallpaper,
        bool restoreLockscreen,
        Func<CancellationToken, Task<(bool Ok, string? Error)>> stopWallpaperAsync,
        Func<CancellationToken, Task<(bool Ok, string? Error)>> restoreLockscreenAsync,
        CancellationToken ct = default
    )
    {
        if (Interlocked.CompareExchange(ref _running, 1, 0) != 0)
        {
            return null;
        }

        try
        {
            bool wpOk = false;
            string? wpErr = null;
            if (stopWallpaper)
            {
                try
                {
                    (wpOk, wpErr) = await stopWallpaperAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    wpOk = false;
                    wpErr = "Cancelled.";
                }
                catch (Exception ex)
                {
                    wpOk = false;
                    wpErr = string.IsNullOrWhiteSpace(ex.Message) ? "Could not stop the live wallpaper." : ex.Message;
                }
            }

            bool lsOk = false;
            string? lsErr = null;
            if (restoreLockscreen)
            {
                try
                {
                    (lsOk, lsErr) = await restoreLockscreenAsync(ct);
                }
                catch (OperationCanceledException)
                {
                    lsOk = false;
                    lsErr = "Cancelled.";
                }
                catch (Exception ex)
                {
                    lsOk = false;
                    lsErr = string.IsNullOrWhiteSpace(ex.Message) ? "Could not restore the Windows lock screen." : ex.Message;
                }
            }

            return new RestoreSequenceResult(stopWallpaper, wpOk, wpErr, restoreLockscreen, lsOk, lsErr);
        }
        finally
        {
            Volatile.Write(ref _running, 0);
        }
    }
}
