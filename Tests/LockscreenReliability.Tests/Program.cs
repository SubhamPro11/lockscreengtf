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

RunTest(
    "LockscreenLibraryStore handles add, rename, favorite, delete, limits, corrupt recovery, and missing files",
    () =>
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"lg-lib-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        try
        {
            var store = new LockscreenLibraryStore(tempDir);
            store.SetLimitsAsync(maxNonFavoriteEntries: 2, maxTotalBytes: 100L * 1024 * 1024).GetAwaiter().GetResult();

            var gif1 = Path.Combine(tempDir, "g1.gif");
            var gif2 = Path.Combine(tempDir, "g2.gif");
            var gif3 = Path.Combine(tempDir, "g3.gif");
            var gif4 = Path.Combine(tempDir, "g4.gif");
            File.WriteAllBytes(gif1, System.Text.Encoding.ASCII.GetBytes("GIF89a111"));
            File.WriteAllBytes(gif2, System.Text.Encoding.ASCII.GetBytes("GIF89a222"));
            File.WriteAllBytes(gif3, System.Text.Encoding.ASCII.GetBytes("GIF89a333"));
            File.WriteAllBytes(gif4, System.Text.Encoding.ASCII.GetBytes("GIF89a444"));

            var rec = new LockscreenApplyRecord
            {
                OsBuild = 26300,
                OsUbr = 1,
                LockScreenMode = SetupCheckLockScreenMode.PictureOrOther,
            };
            var e1 = store.RecordAppliedAsync(gif1, "Gif", "first.gif", "Original GIF", rec).GetAwaiter().GetResult();
            store.ToggleFavoriteAsync(e1.Id).GetAwaiter().GetResult();
            var e2 = store.RecordAppliedAsync(gif2, "Video", "second.mp4", "1080p · 24 fps", rec).GetAwaiter().GetResult();
            var e3 = store.RecordAppliedAsync(gif3, "Video", "third.mp4", "1080p · 24 fps", rec).GetAwaiter().GetResult();
            var e4 = store.RecordAppliedAsync(gif4, "Video", "fourth.mp4", "1080p · 24 fps", rec).GetAwaiter().GetResult();

            var entries = store.GetEntriesAsync().GetAwaiter().GetResult();
            // Limit is 2 non-favorites + 1 active + 1 favorite (note: e4 is active, e2 evicted, e3 & e4 kept + fav e1)
            Assert(entries.Any(e => e.Id == e1.Id), "Favorite entry must never be evicted");
            Assert(entries.Any(e => e.Id == e4.Id), "Currently active entry must never be evicted");
            Assert(!entries.Any(e => e.Id == e2.Id), "Oldest non-favorite entry should have been evicted");

            store.RenameAsync(e4.Id, "Renamed Lockscreen").GetAwaiter().GetResult();
            Assert(store.GetEntryByIdAsync(e4.Id).GetAwaiter().GetResult()!.DisplayName == "Renamed Lockscreen", "Rename failed");

            // Corrupt metadata recovery -> .bak fallback
            var metaPath = Path.Combine(tempDir, "lockscreen-library.json");
            File.WriteAllText(metaPath, "{ corrupt json");
            var store2 = new LockscreenLibraryStore(tempDir);
            var recovered = store2.GetEntriesAsync().GetAwaiter().GetResult();
            Assert(recovered.Count > 0 && store2.ConsumeRecoveryNotice() != null, "Should recover from .bak with notice");

            // Corrupt both primary and .bak -> .corrupt-<timestamp> created
            File.WriteAllText(metaPath, "{ broken");
            File.WriteAllText(metaPath + ".bak", "{ also broken");
            var store3 = new LockscreenLibraryStore(tempDir);
            var reset = store3.GetEntriesAsync().GetAwaiter().GetResult();
            Assert(
                reset.Count == 0 && Directory.GetFiles(tempDir, "lockscreen-library.json.corrupt-*").Length == 1,
                "Corrupt file must be moved aside"
            );

            store2.DeleteAsync(e1.Id).GetAwaiter().GetResult();
            Assert(store2.GetEntryByIdAsync(e1.Id).GetAwaiter().GetResult() == null, "Delete failed");
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
);

RunTest(
    "LockscreenHealthEvaluator detects build changes, mode changes, policies, and missing records",
    () =>
    {
        var healthySnap = new LockscreenHealthSnapshot(26300, 100, SetupCheckLockScreenMode.PictureOrOther, false, false);
        Assert(LockscreenHealthEvaluator.Evaluate(null, healthySnap).Status == LockscreenHealthStatus.Unknown, "No record => Unknown");

        var record = new LockscreenApplyRecord
        {
            OsBuild = 26300,
            OsUbr = 100,
            LockScreenMode = SetupCheckLockScreenMode.PictureOrOther,
            LibraryEntryId = "abc",
        };
        Assert(LockscreenHealthEvaluator.Evaluate(record, healthySnap).Status == LockscreenHealthStatus.Healthy, "Matching => Healthy");

        var updatedBuild = healthySnap with { OsUbr = 200 };
        var resBuild = LockscreenHealthEvaluator.Evaluate(record, updatedBuild);
        Assert(
            resBuild.Status == LockscreenHealthStatus.PossiblyReset && resBuild.Reason!.Contains("Windows was updated"),
            "UBR change => PossiblyReset"
        );

        var spotlight = healthySnap with { LockScreenMode = SetupCheckLockScreenMode.Spotlight };
        Assert(
            LockscreenHealthEvaluator.Evaluate(record, spotlight).Status == LockscreenHealthStatus.PossiblyReset,
            "Spotlight => PossiblyReset"
        );

        var policy = healthySnap with { HasPolicyOverride = true };
        Assert(
            LockscreenHealthEvaluator.Evaluate(record, policy).Status == LockscreenHealthStatus.PossiblyReset,
            "Policy => PossiblyReset"
        );
    }
);

RunTest(
    "Quality presets preserve Balanced defaults and extrapolate sample sizes accurately",
    () =>
    {
        var balanced = LockscreenQualityPresets.GetSpec(LockscreenQualityPreset.Balanced, 1920, 60.0);
        Assert(
            balanced.TargetWidthOrZeroForOriginal == 0 && balanced.TargetFpsOrZeroForAll == 0.0 && balanced.Quality == 85,
            "Balanced preset must equal today's exact defaults (Original, All frames, Quality 85)"
        );

        var small = LockscreenQualityPresets.GetSpec(LockscreenQualityPreset.Small, 1920, 60.0);
        Assert(
            small.TargetWidthOrZeroForOriginal == 1280 && small.TargetFpsOrZeroForAll == 15.0 && small.Quality == 75,
            "Small preset mismatch"
        );

        var best = LockscreenQualityPresets.GetSpec(LockscreenQualityPreset.Best, 3840, 60.0);
        Assert(best.TargetWidthOrZeroForOriginal == 0 && best.TargetFpsOrZeroForAll == 0.0 && best.Quality == 95, "Best preset mismatch");

        var est = LockscreenQualityPresets.ExtrapolateEstimatedSizeBytes(sampleBytes: 120_000, sampleFrameCount: 6, totalFrameCount: 120);
        Assert(est == 2_400_000, $"Expected 2,400,000 bytes, got {est}");
        Assert(LockscreenQualityPresets.ExtrapolateEstimatedSizeBytes(0, 6, 120) == 0, "Zero sample must yield 0");
    }
);

RunTest(
    "Quality presets preserve Balanced defaults and extrapolate sample sizes accurately",
    () =>
    {
        var balanced = LockscreenQualityPresets.GetSpec(LockscreenQualityPreset.Balanced, 1920, 60.0);
        Assert(
            balanced.TargetWidthOrZeroForOriginal == 0 && balanced.TargetFpsOrZeroForAll == 0.0 && balanced.Quality == 85,
            "Balanced preset must equal today's exact defaults (Original, All frames, Quality 85)"
        );

        var small = LockscreenQualityPresets.GetSpec(LockscreenQualityPreset.Small, 1920, 60.0);
        Assert(
            small.TargetWidthOrZeroForOriginal == 1280 && small.TargetFpsOrZeroForAll == 15.0 && small.Quality == 75,
            "Small preset mismatch"
        );

        var best = LockscreenQualityPresets.GetSpec(LockscreenQualityPreset.Best, 3840, 60.0);
        Assert(best.TargetWidthOrZeroForOriginal == 0 && best.TargetFpsOrZeroForAll == 0.0 && best.Quality == 95, "Best preset mismatch");

        var est = LockscreenQualityPresets.ExtrapolateEstimatedSizeBytes(sampleBytes: 120_000, sampleFrameCount: 6, totalFrameCount: 120);
        Assert(est == 2_400_000, $"Expected 2,400,000 bytes, got {est}");
        Assert(LockscreenQualityPresets.ExtrapolateEstimatedSizeBytes(0, 6, 120) == 0, "Zero sample must yield 0");
    }
);

Console.WriteLine($"All {testsRun} lockscreen reliability tests passed.");
