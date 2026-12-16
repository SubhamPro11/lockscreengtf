using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace LockscreenGif.Features.LockscreenReliability;

public sealed class LockscreenHealthService
{
    private readonly LockscreenLibraryStore _libraryStore;
    private readonly LockscreenSetupCheckService _setupService;

    public LockscreenHealthService(LockscreenLibraryStore libraryStore, LockscreenSetupCheckService setupService)
    {
        _libraryStore = libraryStore;
        _setupService = setupService;
    }

    public async Task<LockscreenHealthResult> CheckHealthAsync(CancellationToken ct = default)
    {
        var record = await _libraryStore.LoadApplyRecordAsync(ct).ConfigureAwait(false);
        if (record == null)
        {
            return new LockscreenHealthResult(LockscreenHealthStatus.Unknown, null, Environment.OSVersion.Version.Build.ToString(), null);
        }

        var setup = await _setupService.RunAllChecksAsync(ct).ConfigureAwait(false);
        var modeItem = setup.Items.FirstOrDefault(i => i.Id == "mode");
        var mode =
            modeItem?.Explanation.Contains("Spotlight", StringComparison.OrdinalIgnoreCase) == true ? SetupCheckLockScreenMode.Spotlight
            : modeItem?.Explanation.Contains("Slideshow", StringComparison.OrdinalIgnoreCase) == true ? SetupCheckLockScreenMode.Slideshow
            : modeItem?.Status == SetupCheckStatus.Pass ? SetupCheckLockScreenMode.PictureOrOther
            : SetupCheckLockScreenMode.Unknown;

        var policyBlocked = setup.Items.FirstOrDefault(i => i.Id == "policy")?.Status == SetupCheckStatus.CannotContinue;
        var hasSetupFailure = setup.Items.Any(i => i.Id != "account" && i.Status == SetupCheckStatus.CannotContinue);

        var osItem = setup.Items.FirstOrDefault(i => i.Id == "os")?.Explanation ?? string.Empty;
        int osBuild = Environment.OSVersion.Version.Build;
        int? osUbr = null;
        var buildToken = osItem.Split(' ').FirstOrDefault(t => t.Contains('.'));
        if (buildToken != null)
        {
            var parts = buildToken.Split('.');
            if (parts.Length == 2 && int.TryParse(parts[1], out var parsedUbr))
            {
                osUbr = parsedUbr;
            }
        }

        var snapshot = new LockscreenHealthSnapshot(osBuild, osUbr, mode, policyBlocked, hasSetupFailure);
        if (string.Equals(record.DismissedForBuildKey, snapshot.BuildKey, StringComparison.Ordinal))
        {
            return new LockscreenHealthResult(LockscreenHealthStatus.Healthy, null, snapshot.BuildKey, record.LibraryEntryId);
        }

        return LockscreenHealthEvaluator.Evaluate(record, snapshot);
    }
}
