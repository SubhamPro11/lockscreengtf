using System;

namespace LockscreenGif.Features.LockscreenReliability;

public enum LockscreenHealthStatus
{
    Healthy,
    PossiblyReset,
    Unknown,
}

public sealed record LockscreenHealthSnapshot(
    int OsBuild,
    int? OsUbr,
    SetupCheckLockScreenMode LockScreenMode,
    bool HasPolicyOverride,
    bool HasSetupFailure
)
{
    public string BuildKey => OsUbr.HasValue ? $"{OsBuild}.{OsUbr.Value}" : OsBuild.ToString();
}

public sealed record LockscreenHealthResult(LockscreenHealthStatus Status, string? Reason, string BuildKey, string? LibraryEntryId);

public static class LockscreenHealthEvaluator
{
    public static LockscreenHealthResult Evaluate(LockscreenApplyRecord? record, LockscreenHealthSnapshot current)
    {
        if (record == null)
        {
            return new LockscreenHealthResult(LockscreenHealthStatus.Unknown, null, current.BuildKey, null);
        }

        if (record.OsBuild != current.OsBuild || (record.OsUbr.HasValue && current.OsUbr.HasValue && record.OsUbr != current.OsUbr))
        {
            return new LockscreenHealthResult(
                LockscreenHealthStatus.PossiblyReset,
                "We can't confirm it, but Windows was updated since you applied this.",
                current.BuildKey,
                record.LibraryEntryId
            );
        }

        if (current.LockScreenMode is SetupCheckLockScreenMode.Spotlight or SetupCheckLockScreenMode.Slideshow)
        {
            return new LockscreenHealthResult(
                LockscreenHealthStatus.PossiblyReset,
                "Windows lock screen mode changed from Picture since your last apply.",
                current.BuildKey,
                record.LibraryEntryId
            );
        }

        if (current.HasPolicyOverride)
        {
            return new LockscreenHealthResult(
                LockscreenHealthStatus.PossiblyReset,
                "An administrator personalization policy is overriding the lock screen.",
                current.BuildKey,
                record.LibraryEntryId
            );
        }

        if (current.HasSetupFailure)
        {
            return new LockscreenHealthResult(
                LockscreenHealthStatus.PossiblyReset,
                "A setup check requirement changed since your last apply.",
                current.BuildKey,
                record.LibraryEntryId
            );
        }

        return new LockscreenHealthResult(LockscreenHealthStatus.Healthy, null, current.BuildKey, record.LibraryEntryId);
    }
}
