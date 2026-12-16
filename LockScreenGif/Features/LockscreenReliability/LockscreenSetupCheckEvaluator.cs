using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using LockscreenGif.Features.Reporting;

namespace LockscreenGif.Features.LockscreenReliability;

public enum SetupCheckStatus
{
    Pass,
    NeedsAttention,
    CannotContinue,
    Unknown,
}

public enum SetupCheckLockScreenMode
{
    PictureOrOther,
    Spotlight,
    Slideshow,
    Unknown,
}

public sealed record SetupCheckItem(
    string Id,
    string Title,
    SetupCheckStatus Status,
    string Explanation,
    string? FixActionLabel = null,
    string? FixActionTarget = null
)
{
    public string StatusLabel =>
        Status switch
        {
            SetupCheckStatus.Pass => "Pass",
            SetupCheckStatus.NeedsAttention => "Needs attention",
            SetupCheckStatus.CannotContinue => "Cannot continue",
            _ => "Unknown",
        };
}

public sealed record SetupCheckSummary(
    IReadOnlyList<SetupCheckItem> Items,
    string SummaryText,
    int PassedCount,
    int AttentionCount,
    int CannotContinueCount,
    int UnknownCount
);

public sealed record SetupCheckInputs(
    Version OsVersion,
    int? OsUbr,
    Architecture ProcessArch,
    SetupCheckLockScreenMode LockScreenMode,
    bool? PolicyNoChangingLockScreen,
    string? PolicyLockScreenImage,
    int? CacheFolderCount,
    bool FeatureRequiredOnBuild,
    bool FeatureSatisfied,
    bool FeatureCanAct,
    string? FeatureDetail,
    bool FeatureNotFound,
    bool FeatureReadError,
    uint FeatureId,
    bool HelperExists,
    string? HelperVersion,
    string AppVersion,
    bool FfmpegRunnable,
    bool FfmpegTimedOut,
    bool GifskiPresent,
    long? WorkDriveFreeBytes,
    long? CacheDriveFreeBytes,
    bool? IsAdministrator
);

public static class LockscreenSetupCheckEvaluator
{
    private const long MinRecommendedFreeBytes = 100L * 1024 * 1024;
    private static readonly Version MinSupportedOs = new(10, 0, 26100);

    public static SetupCheckSummary Evaluate(SetupCheckInputs inputs)
    {
        var items = new List<SetupCheckItem>(9)
        {
            EvaluateOs(inputs),
            EvaluateLockScreenMode(inputs),
            EvaluatePolicy(inputs),
            EvaluateCacheFolders(inputs),
            EvaluateImageFeature(inputs),
            EvaluateHelper(inputs),
            EvaluateMediaBinaries(inputs),
            EvaluateDiskSpace(inputs),
            EvaluateAccountType(inputs),
        };

        var passed = items.Count(i => i.Status == SetupCheckStatus.Pass);
        var attention = items.Count(i => i.Status == SetupCheckStatus.NeedsAttention);
        var blocked = items.Count(i => i.Status == SetupCheckStatus.CannotContinue);
        var unknown = items.Count(i => i.Status == SetupCheckStatus.Unknown);

        var totalIssues = attention + blocked;
        var summaryText =
            blocked > 0 ? $"{totalIssues} {(totalIssues == 1 ? "issue blocks" : "issues block or need")} attention before applying."
            : attention > 0 ? $"{attention} {(attention == 1 ? "thing needs" : "things need")} attention."
            : unknown > 0 ? $"Ready with {unknown} unconfirmed check(s)."
            : "Everything looks ready.";

        return new SetupCheckSummary(items, summaryText, passed, attention, blocked, unknown);
    }

    public static string FormatRedactedReport(SetupCheckSummary summary)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"LockscreenGif Setup Check ({summary.SummaryText})");
        foreach (var item in summary.Items)
        {
            sb.AppendLine($"- [{item.StatusLabel}] {item.Title}: {item.Explanation}");
        }

        return new ReportRedactor().Redact(sb.ToString()).TrimEnd();
    }

    private static SetupCheckItem EvaluateOs(SetupCheckInputs inputs)
    {
        var buildText = inputs.OsUbr.HasValue ? $"{inputs.OsVersion.Build}.{inputs.OsUbr.Value}" : inputs.OsVersion.Build.ToString();
        if (inputs.ProcessArch != Architecture.X64)
        {
            return new SetupCheckItem(
                "os",
                "Windows version & architecture",
                SetupCheckStatus.CannotContinue,
                $"x64 is required (detected {inputs.ProcessArch}, build {buildText})."
            );
        }

        if (inputs.OsVersion < MinSupportedOs)
        {
            return new SetupCheckItem(
                "os",
                "Windows version & build",
                SetupCheckStatus.CannotContinue,
                $"Windows 11 24H2 (build 26100) or later is required (current build {buildText})."
            );
        }

        return new SetupCheckItem(
            "os",
            "Windows version & build",
            SetupCheckStatus.Pass,
            $"Windows 11 x64 build {buildText} is supported."
        );
    }

    private static SetupCheckItem EvaluateLockScreenMode(SetupCheckInputs inputs) =>
        inputs.LockScreenMode switch
        {
            SetupCheckLockScreenMode.PictureOrOther => new SetupCheckItem(
                "mode",
                "Windows lock screen mode",
                SetupCheckStatus.Pass,
                "Picture mode is active."
            ),
            SetupCheckLockScreenMode.Spotlight => new SetupCheckItem(
                "mode",
                "Windows lock screen mode",
                SetupCheckStatus.NeedsAttention,
                "Windows Spotlight is selected; switch to Picture in Windows Settings.",
                "Open Windows Settings",
                "ms-settings:lockscreen"
            ),
            SetupCheckLockScreenMode.Slideshow => new SetupCheckItem(
                "mode",
                "Windows lock screen mode",
                SetupCheckStatus.NeedsAttention,
                "Slideshow is selected; switch to Picture in Windows Settings.",
                "Open Windows Settings",
                "ms-settings:lockscreen"
            ),
            _ => new SetupCheckItem(
                "mode",
                "Windows lock screen mode",
                SetupCheckStatus.Unknown,
                "Could not confirm Picture mode. Verify Picture is selected in Windows Settings.",
                "Open Windows Settings",
                "ms-settings:lockscreen"
            ),
        };

    private static SetupCheckItem EvaluatePolicy(SetupCheckInputs inputs)
    {
        if (inputs.PolicyNoChangingLockScreen == true || !string.IsNullOrWhiteSpace(inputs.PolicyLockScreenImage))
        {
            return new SetupCheckItem(
                "policy",
                "Personalization policy",
                SetupCheckStatus.CannotContinue,
                "An administrator policy controls the lock screen and overrides user changes."
            );
        }

        if (inputs.PolicyNoChangingLockScreen == null)
        {
            return new SetupCheckItem(
                "policy",
                "Personalization policy",
                SetupCheckStatus.Unknown,
                "Could not read Personalization policy keys."
            );
        }

        return new SetupCheckItem(
            "policy",
            "Personalization policy",
            SetupCheckStatus.Pass,
            "No administrator lock-screen policy override is active."
        );
    }

    private static SetupCheckItem EvaluateCacheFolders(SetupCheckInputs inputs) =>
        inputs.CacheFolderCount switch
        {
            > 0 => new SetupCheckItem(
                "cache",
                "Lock screen cache folders",
                SetupCheckStatus.Pass,
                $"Found {inputs.CacheFolderCount} lock-screen cache folder(s)."
            ),
            0 => new SetupCheckItem(
                "cache",
                "Lock screen cache folders",
                SetupCheckStatus.NeedsAttention,
                "No lock-screen cache folder exists yet. Choose a Picture in Windows Settings, lock and unlock once, then re-check.",
                "Open Windows Settings",
                "ms-settings:lockscreen"
            ),
            _ => new SetupCheckItem(
                "cache",
                "Lock screen cache folders",
                SetupCheckStatus.Unknown,
                "The lock-screen cache folder could not be read without elevation."
            ),
        };

    private static SetupCheckItem EvaluateImageFeature(SetupCheckInputs inputs)
    {
        if (!inputs.FeatureRequiredOnBuild)
        {
            return new SetupCheckItem(
                "feature",
                "Windows image feature",
                SetupCheckStatus.Pass,
                "Not required on this Windows build (applies to 25H2 / build 26200+)."
            );
        }

        if (inputs.FeatureReadError)
        {
            return new SetupCheckItem(
                "feature",
                "Windows image feature",
                SetupCheckStatus.Unknown,
                "Feature status is unknown because the system query could not complete."
            );
        }

        if (inputs.FeatureNotFound)
        {
            return new SetupCheckItem(
                "feature",
                "Windows image feature",
                SetupCheckStatus.Pass,
                $"Feature {inputs.FeatureId} was not found on this build."
            );
        }

        if (inputs.FeatureSatisfied)
        {
            return new SetupCheckItem(
                "feature",
                "Windows image feature",
                SetupCheckStatus.Pass,
                inputs.FeatureDetail ?? $"Feature {inputs.FeatureId} is disabled."
            );
        }

        return new SetupCheckItem(
            "feature",
            "Windows image feature",
            inputs.FeatureCanAct ? SetupCheckStatus.NeedsAttention : SetupCheckStatus.Unknown,
            inputs.FeatureDetail ?? $"Feature {inputs.FeatureId} status could not be confirmed."
        );
    }

    private static SetupCheckItem EvaluateHelper(SetupCheckInputs inputs)
    {
        if (!inputs.HelperExists)
        {
            return new SetupCheckItem(
                "helper",
                "Elevated helper binary",
                SetupCheckStatus.CannotContinue,
                "Privileged helper file is missing. Reinstall LockscreenGif."
            );
        }

        if (string.IsNullOrWhiteSpace(inputs.HelperVersion))
        {
            return new SetupCheckItem(
                "helper",
                "Elevated helper binary",
                SetupCheckStatus.Unknown,
                "Privileged helper exists, but its file version could not be read."
            );
        }

        var appPrefix = ExtractMajorMinorBuild(inputs.AppVersion);
        var helperPrefix = ExtractMajorMinorBuild(inputs.HelperVersion);
        if (appPrefix != null && helperPrefix != null && !string.Equals(appPrefix, helperPrefix, StringComparison.Ordinal))
        {
            return new SetupCheckItem(
                "helper",
                "Elevated helper binary",
                SetupCheckStatus.NeedsAttention,
                $"Helper version ({helperPrefix}) does not match app ({appPrefix}). Reinstall recommended."
            );
        }

        return new SetupCheckItem(
            "helper",
            "Elevated helper binary",
            SetupCheckStatus.Pass,
            $"Helper file is present (version {helperPrefix ?? inputs.HelperVersion})."
        );
    }

    private static SetupCheckItem EvaluateMediaBinaries(SetupCheckInputs inputs)
    {
        if (inputs.FfmpegTimedOut)
        {
            return new SetupCheckItem(
                "media",
                "FFmpeg & Gifski encoders",
                SetupCheckStatus.NeedsAttention,
                "FFmpeg version check timed out. Check antivirus or reinstall."
            );
        }

        if (!inputs.FfmpegRunnable || !inputs.GifskiPresent)
        {
            var missing = new List<string>();
            if (!inputs.FfmpegRunnable)
            {
                missing.Add("FFmpeg");
            }
            if (!inputs.GifskiPresent)
            {
                missing.Add("Gifski");
            }

            return new SetupCheckItem(
                "media",
                "FFmpeg & Gifski encoders",
                SetupCheckStatus.CannotContinue,
                $"{string.Join(" and ", missing)} could not be verified. Reinstall or check antivirus quarantine."
            );
        }

        return new SetupCheckItem("media", "FFmpeg & Gifski encoders", SetupCheckStatus.Pass, "FFmpeg and Gifski are present and ready.");
    }

    private static SetupCheckItem EvaluateDiskSpace(SetupCheckInputs inputs)
    {
        if (!inputs.WorkDriveFreeBytes.HasValue && !inputs.CacheDriveFreeBytes.HasValue)
        {
            return new SetupCheckItem("disk", "Free disk space", SetupCheckStatus.Unknown, "Available disk space could not be determined.");
        }

        var minFree = Math.Min(inputs.WorkDriveFreeBytes ?? long.MaxValue, inputs.CacheDriveFreeBytes ?? long.MaxValue);
        var freeMb = minFree / (1024.0 * 1024.0);
        if (minFree < MinRecommendedFreeBytes)
        {
            return new SetupCheckItem(
                "disk",
                "Free disk space",
                SetupCheckStatus.NeedsAttention,
                $"Low free disk space ({freeMb:0.#} MB). Free at least 100 MB for conversion and cache."
            );
        }

        return new SetupCheckItem(
            "disk",
            "Free disk space",
            SetupCheckStatus.Pass,
            $"Sufficient free space available ({freeMb / 1024.0:0.1} GB)."
        );
    }

    private static SetupCheckItem EvaluateAccountType(SetupCheckInputs inputs) =>
        inputs.IsAdministrator switch
        {
            true => new SetupCheckItem(
                "account",
                "Account privileges",
                SetupCheckStatus.Pass,
                "Administrator: Yes (UAC prompt will still appear when applying)."
            ),
            false => new SetupCheckItem(
                "account",
                "Account privileges",
                SetupCheckStatus.Pass,
                "Administrator: No (standard user; UAC will prompt for admin credentials when applying)."
            ),
            null => new SetupCheckItem("account", "Account privileges", SetupCheckStatus.Unknown, "Account type could not be determined."),
        };

    private static string? ExtractMajorMinorBuild(string? version)
    {
        if (string.IsNullOrWhiteSpace(version))
        {
            return null;
        }

        var clean = version.Split('-', '+')[0].Trim();
        var parts = clean.Split('.');
        return parts.Length >= 3 ? $"{parts[0]}.{parts[1]}.{parts[2]}" : clean;
    }
}
