using System;

namespace LockscreenGif.Features.DesktopWallpaper.Services.Performance;

/// <summary>
/// Pure hysteresis state machine for desktop coverage:
/// - 250 ms continuous covered required before pausing
/// - 400 ms continuous uncovered required before resuming
/// - Immediate uncovered reset when the feature is disabled
/// </summary>
public sealed class CoverageHysteresis
{
    public const int CoverDelayMs = 250;
    public const int UncoverDelayMs = 400;

    private bool? _pendingTarget;
    private DateTimeOffset? _pendingSinceUtc;

    public bool IsCovered { get; private set; }

    public bool Update(bool rawCovered, bool featureEnabled, DateTimeOffset nowUtc)
    {
        if (!featureEnabled)
        {
            _pendingTarget = null;
            _pendingSinceUtc = null;
            IsCovered = false;
            return false;
        }

        if (rawCovered == IsCovered)
        {
            _pendingTarget = null;
            _pendingSinceUtc = null;
            return IsCovered;
        }

        if (_pendingTarget != rawCovered || !_pendingSinceUtc.HasValue)
        {
            _pendingTarget = rawCovered;
            _pendingSinceUtc = nowUtc;
            return IsCovered;
        }

        var requiredMs = rawCovered ? CoverDelayMs : UncoverDelayMs;
        if ((nowUtc - _pendingSinceUtc.Value).TotalMilliseconds >= requiredMs)
        {
            IsCovered = rawCovered;
            _pendingTarget = null;
            _pendingSinceUtc = null;
        }

        return IsCovered;
    }

    public int? GetRemainingDelayMs(DateTimeOffset nowUtc)
    {
        if (!_pendingTarget.HasValue || !_pendingSinceUtc.HasValue)
        {
            return null;
        }

        var requiredMs = _pendingTarget.Value ? CoverDelayMs : UncoverDelayMs;
        var remaining = (int)Math.Ceiling(requiredMs - (nowUtc - _pendingSinceUtc.Value).TotalMilliseconds);
        return Math.Max(10, remaining);
    }

    public void Reset()
    {
        _pendingTarget = null;
        _pendingSinceUtc = null;
        IsCovered = false;
    }
}
