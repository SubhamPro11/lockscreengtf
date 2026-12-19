using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace LockscreenGif.Features.DesktopWallpaper.Services.Performance;

public enum RecoveryStep
{
    RePlaceAndFixZOrder,
    ReAttachToDesktop,
    ReloadContent,
    RestartPlayerProcess,
    RecreateEngine,
}

public interface IWallpaperRecoveryTarget
{
    Task<bool> TryRePlaceAndFixZOrderAsync(CancellationToken ct);
    Task<bool> TryReAttachToDesktopAsync(CancellationToken ct);
    Task<bool> TryReloadContentAsync(CancellationToken ct);
    Task<bool> TryRestartPlayerProcessAsync(CancellationToken ct);
    Task<bool> TryRecreateEngineAsync(CancellationToken ct);
    Task<bool> IsHealthyAsync(CancellationToken ct);
}

public sealed record RecoveryAttemptResult(bool Recovered, RecoveryStep? SucceededAtStep, bool GaveUp, int BackoffAppliedMs);

/// <summary>
/// Pure, fake-clock-testable recovery ladder with 1s/3s/8s backoff and a 3-in-5-minute circuit breaker.
/// </summary>
public sealed class WallpaperRecoveryLadder
{
    public static readonly int[] BackoffScheduleMs = [1000, 3000, 8000];
    public const int MaxFullRecoveriesInWindow = 3;
    public static readonly TimeSpan WindowDuration = TimeSpan.FromMinutes(5);

    private readonly Func<DateTimeOffset> _utcNow;
    private readonly Func<int, CancellationToken, Task> _delayAsync;
    private readonly Queue<DateTimeOffset> _fullRecoveryTimestamps = new();

    public WallpaperRecoveryLadder(Func<DateTimeOffset>? utcNow = null, Func<int, CancellationToken, Task>? delayAsync = null)
    {
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _delayAsync = delayAsync ?? ((ms, ct) => Task.Delay(ms, ct));
    }

    public bool IsExhausted
    {
        get
        {
            PruneOldEntries();
            return _fullRecoveryTimestamps.Count >= MaxFullRecoveriesInWindow;
        }
    }

    public void Reset() => _fullRecoveryTimestamps.Clear();

    public async Task<RecoveryAttemptResult> ExecuteAsync(IWallpaperRecoveryTarget target, CancellationToken ct = default)
    {
        PruneOldEntries();
        if (_fullRecoveryTimestamps.Count >= MaxFullRecoveriesInWindow)
        {
            return new RecoveryAttemptResult(false, null, GaveUp: true, 0);
        }

        var attemptIndex = _fullRecoveryTimestamps.Count;
        var backoffMs = BackoffScheduleMs[Math.Clamp(attemptIndex, 0, BackoffScheduleMs.Length - 1)];
        _fullRecoveryTimestamps.Enqueue(_utcNow());

        if (backoffMs > 0)
        {
            await _delayAsync(backoffMs, ct);
        }

        var steps = new (RecoveryStep Step, Func<CancellationToken, Task<bool>> Action)[]
        {
            (RecoveryStep.RePlaceAndFixZOrder, target.TryRePlaceAndFixZOrderAsync),
            (RecoveryStep.ReAttachToDesktop, target.TryReAttachToDesktopAsync),
            (RecoveryStep.ReloadContent, target.TryReloadContentAsync),
            (RecoveryStep.RestartPlayerProcess, target.TryRestartPlayerProcessAsync),
            (RecoveryStep.RecreateEngine, target.TryRecreateEngineAsync),
        };

        foreach (var (step, action) in steps)
        {
            ct.ThrowIfCancellationRequested();
            if (await action(ct) && await target.IsHealthyAsync(ct))
            {
                return new RecoveryAttemptResult(true, step, GaveUp: false, backoffMs);
            }
        }

        var gaveUp = _fullRecoveryTimestamps.Count >= MaxFullRecoveriesInWindow;
        return new RecoveryAttemptResult(false, null, GaveUp: gaveUp, backoffMs);
    }

    private void PruneOldEntries()
    {
        var cutoff = _utcNow() - WindowDuration;
        while (_fullRecoveryTimestamps.Count > 0 && _fullRecoveryTimestamps.Peek() < cutoff)
        {
            _fullRecoveryTimestamps.Dequeue();
        }
    }
}
