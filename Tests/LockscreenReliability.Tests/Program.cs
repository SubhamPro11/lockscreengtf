using System;
using System.Linq;
using System.Runtime.InteropServices;
using LockscreenGif.Features.LockscreenReliability;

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
    testsRun++;
    body();
    Console.WriteLine($"PASS {name}");
}

SetupCheckInputs MakeHealthyInputs() =>
    new(
        OsVersion: new Version(10, 0, 26300, 0),
        OsUbr: 1234,
        ProcessArch: Architecture.X64,
        LockScreenMode: SetupCheckLockScreenMode.PictureOrOther,
        PolicyNoChangingLockScreen: false,
        PolicyLockScreenImage: null,
        CacheFolderCount: 2,
        FeatureRequiredOnBuild: true,
        FeatureSatisfied: true,
        FeatureCanAct: false,
        FeatureDetail: "Feature 38943831 disabled.",
        FeatureNotFound: false,
        FeatureReadError: false,
        FeatureId: 38943831,
        HelperExists: true,
        HelperVersion: "4.27.132.0",
        AppVersion: "4.27.132",
        FfmpegRunnable: true,
        FfmpegTimedOut: false,
        GifskiPresent: true,
        WorkDriveFreeBytes: 20L * 1024 * 1024 * 1024,
        CacheDriveFreeBytes: 20L * 1024 * 1024 * 1024,
        IsAdministrator: false
    );

RunTest(
    "All 9 setup checks pass on healthy inputs",
    () =>
    {
        var summary = LockscreenSetupCheckEvaluator.Evaluate(MakeHealthyInputs());
        Assert(summary.Items.Count == 9, "Expected 9 checks");
        Assert(summary.PassedCount == 9 && summary.AttentionCount == 0 && summary.CannotContinueCount == 0, "Expected all 9 to pass");
        Assert(summary.SummaryText == "Everything looks ready.", $"Unexpected summary: {summary.SummaryText}");
    }
);

RunTest(
    "Setup checks classify NeedsAttention, CannotContinue, Unknown, and Timeout accurately",
    () =>
    {
        var spotlight = LockscreenSetupCheckEvaluator.Evaluate(
            MakeHealthyInputs() with
            {
                LockScreenMode = SetupCheckLockScreenMode.Spotlight,
            }
        );
        var modeItem = spotlight.Items.First(i => i.Id == "mode");
        Assert(
            modeItem.Status == SetupCheckStatus.NeedsAttention && modeItem.FixActionTarget == "ms-settings:lockscreen",
            "Spotlight must suggest settings fix"
        );

        var policyBlocked = LockscreenSetupCheckEvaluator.Evaluate(
            MakeHealthyInputs() with
            {
                PolicyNoChangingLockScreen = true,
                PolicyLockScreenImage = @"C:\Corp\lock.jpg",
            }
        );
        Assert(policyBlocked.Items.First(i => i.Id == "policy").Status == SetupCheckStatus.CannotContinue, "Policy must block");

        var featureNotFound = LockscreenSetupCheckEvaluator.Evaluate(
            MakeHealthyInputs() with
            {
                FeatureNotFound = true,
                FeatureSatisfied = false,
            }
        );
        var featNotFoundItem = featureNotFound.Items.First(i => i.Id == "feature");
        Assert(
            featNotFoundItem.Status == SetupCheckStatus.Pass
                && featNotFoundItem.Explanation.Contains("not found", StringComparison.OrdinalIgnoreCase),
            "Not found must be distinct from unknown"
        );

        var featureErr = LockscreenSetupCheckEvaluator.Evaluate(
            MakeHealthyInputs() with
            {
                FeatureReadError = true,
                FeatureSatisfied = false,
            }
        );
        Assert(featureErr.Items.First(i => i.Id == "feature").Status == SetupCheckStatus.Unknown, "Query error must be Unknown");

        var ffmpegTimeout = LockscreenSetupCheckEvaluator.Evaluate(
            MakeHealthyInputs() with
            {
                FfmpegRunnable = false,
                FfmpegTimedOut = true,
            }
        );
        Assert(
            ffmpegTimeout.Items.First(i => i.Id == "media").Status == SetupCheckStatus.NeedsAttention,
            "FFmpeg timeout must be NeedsAttention"
        );

        var helperMismatch = LockscreenSetupCheckEvaluator.Evaluate(MakeHealthyInputs() with { HelperVersion = "3.0.0.0" });
        Assert(
            helperMismatch.Items.First(i => i.Id == "helper").Status == SetupCheckStatus.NeedsAttention,
            "Helper version mismatch must be NeedsAttention"
        );

        var lowDisk = LockscreenSetupCheckEvaluator.Evaluate(MakeHealthyInputs() with { WorkDriveFreeBytes = 10L * 1024 * 1024 });
        Assert(lowDisk.Items.First(i => i.Id == "disk").Status == SetupCheckStatus.NeedsAttention, "Low disk space must be NeedsAttention");
    }
);

RunTest(
    "GitHubIssueBuilder redacts personal data and enforces URL length under 6000 characters",
    () =>
    {
        var user = Environment.UserName;
        var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var dirtyError = $@"Failed reading {profile}\Videos\secret-clip.mp4 for {user} (SID S-1-5-21-123456789-987654321-1111111-1001)";
        var hugeSetup = string.Join("\n", Enumerable.Repeat("- [Pass] Check line with " + profile + @"\test.gif", 200));

        var summary = GitHubIssueBuilder.BuildDiagnosticSummary("4.27.132", "10.0.26300.0", dirtyError, "Failed", hugeSetup);
        Assert(!summary.Contains(user, StringComparison.OrdinalIgnoreCase), "Summary must not contain username");
        Assert(!summary.Contains("S-1-5-21-", StringComparison.OrdinalIgnoreCase), "Summary must not contain SID");
        Assert(!summary.Contains("secret-clip.mp4", StringComparison.OrdinalIgnoreCase), "Summary must not contain user file name");

        var url = GitHubIssueBuilder.BuildIssueUrl("4.27.132", "10.0.26300.0", dirtyError, "Failed", hugeSetup);
        Assert(url.StartsWith(GitHubIssueBuilder.NewIssueBaseUrl, StringComparison.Ordinal), "URL must target GitHub issues/new");
        Assert(url.Length < 6000, $"URL length {url.Length} must stay under 6000");
        Assert(!url.Contains(Uri.EscapeDataString(user), StringComparison.OrdinalIgnoreCase), "URL must not contain username");
        Assert(!url.Contains("S-1-5-21-", StringComparison.OrdinalIgnoreCase), "URL must not contain SID");
    }
);

Console.WriteLine($"All {testsRun} lockscreen reliability tests passed.");
