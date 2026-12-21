using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
using System.Threading.Tasks;
using LockscreenGif.Contracts.Services;
using LockscreenGif.Helpers;
using LockscreenGif.Privileged;
using LockscreenGif.Services;
using LockscreenGif.Services.Lockscreen;
using Microsoft.Win32;

namespace LockscreenGif.Features.LockscreenReliability;

public sealed class LockscreenSetupCheckService
{
    private readonly ILockscreenService _lockscreenService;

    public LockscreenSetupCheckService(ILockscreenService lockscreenService)
    {
        _lockscreenService = lockscreenService;
    }

    public async Task<SetupCheckSummary> RunAllChecksAsync(CancellationToken cancellationToken = default)
    {
        var osTask = Task.Run(() => (Environment.OSVersion.Version, ReadOsUbr()), cancellationToken);
        var modeTask = Task.Run(LockscreenSettings.InferMode, cancellationToken);
        var policyTask = Task.Run(ReadPersonalizationPolicy, cancellationToken);
        var cacheTask = Task.Run(() => TryCountCacheFolders(_lockscreenService.CacheDirectory), cancellationToken);
        var featureTask = Task.Run(TryReadImageFeature, cancellationToken);
        var helperTask = Task.Run(CheckHelperBinary, cancellationToken);
        var mediaTask = CheckMediaBinariesAsync(cancellationToken);
        var diskTask = Task.Run(() => ReadFreeDiskSpace(_lockscreenService.CacheDirectory), cancellationToken);
        var accountTask = Task.Run(CheckIsAdministrator, cancellationToken);

        await Task.WhenAll(osTask, modeTask, policyTask, cacheTask, featureTask, helperTask, mediaTask, diskTask, accountTask)
            .ConfigureAwait(false);

        var (osVer, ubr) = await osTask.ConfigureAwait(false);
        var rawMode = await modeTask.ConfigureAwait(false);
        var mode = rawMode switch
        {
            LockscreenService.LockScreenMode.PictureOrOther => SetupCheckLockScreenMode.PictureOrOther,
            LockscreenService.LockScreenMode.Spotlight => SetupCheckLockScreenMode.Spotlight,
            LockscreenService.LockScreenMode.Slideshow => SetupCheckLockScreenMode.Slideshow,
            _ => SetupCheckLockScreenMode.Unknown,
        };
        var (noChangePolicy, lockImagePolicy) = await policyTask.ConfigureAwait(false);
        var (featureState, featureErr) = await featureTask.ConfigureAwait(false);
        var (helperExists, helperVersion) = await helperTask.ConfigureAwait(false);
        var (ffmpegOk, ffmpegTimeout, gifskiOk) = await mediaTask.ConfigureAwait(false);
        var (workFree, cacheFree) = await diskTask.ConfigureAwait(false);

        var featureRequired = LockscreenPrerequisites.Is25H2OrLater(osVer);
        var featurePrereq =
            featureState != null && string.IsNullOrWhiteSpace(featureState.QueryError)
                ? LockscreenPrerequisites.ImageFeature(osVer, featureState)
                : null;

        var inputs = new SetupCheckInputs(
            OsVersion: osVer,
            OsUbr: ubr,
            ProcessArch: RuntimeInformation.ProcessArchitecture,
            LockScreenMode: mode,
            PolicyNoChangingLockScreen: noChangePolicy,
            PolicyLockScreenImage: lockImagePolicy,
            CacheFolderCount: await cacheTask.ConfigureAwait(false),
            FeatureRequiredOnBuild: featureRequired,
            FeatureSatisfied: featurePrereq?.Satisfied ?? false,
            FeatureCanAct: featurePrereq?.CanAct ?? false,
            FeatureDetail: featurePrereq?.Detail,
            FeatureNotFound: featureState != null && !string.IsNullOrWhiteSpace(featureState.QueryError),
            FeatureReadError: featureErr || featureState == null,
            FeatureId: featureState?.FeatureId ?? WindowsImageFeature.DefaultFeatureId,
            HelperExists: helperExists,
            HelperVersion: helperVersion,
            AppVersion: BuildInfo.ShortVersion,
            FfmpegRunnable: ffmpegOk,
            FfmpegTimedOut: ffmpegTimeout,
            GifskiPresent: gifskiOk,
            WorkDriveFreeBytes: workFree,
            CacheDriveFreeBytes: cacheFree,
            IsAdministrator: await accountTask.ConfigureAwait(false)
        );

        return LockscreenSetupCheckEvaluator.Evaluate(inputs);
    }

    public static SetupCheckSummary Evaluate(SetupCheckInputs inputs) => LockscreenSetupCheckEvaluator.Evaluate(inputs);

    public static string FormatRedactedReport(SetupCheckSummary summary) => LockscreenSetupCheckEvaluator.FormatRedactedReport(summary);

    private static int? ReadOsUbr()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            return key?.GetValue("UBR") is int ubr ? ubr : null;
        }
        catch
        {
            return null;
        }
    }

    private static (bool? NoChanging, string? LockImage) ReadPersonalizationPolicy()
    {
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Policies\Microsoft\Windows\Personalization");
            if (key == null)
            {
                return (false, null);
            }

            var noChange = key.GetValue("NoChangingLockScreen") is int n && n == 1;
            var image = key.GetValue("LockScreenImage") as string;
            return (noChange, image);
        }
        catch
        {
            return (null, null);
        }
    }

    private static int? TryCountCacheFolders(string cacheDirectory)
    {
        try
        {
            return LockscreenPrerequisites.CountCacheFolders(cacheDirectory);
        }
        catch
        {
            return null;
        }
    }

    private static (WindowsImageFeatureState? State, bool Error) TryReadImageFeature()
    {
        try
        {
            return (WindowsImageFeatureSettings.Current.Read(), false);
        }
        catch
        {
            return (null, true);
        }
    }

    private static (bool Exists, string? Version) CheckHelperBinary()
    {
        try
        {
            var helperPath = Path.Combine(AppContext.BaseDirectory, "Helpers", "Privileged", "LockscreenGif.Privileged.Helper.exe");
            if (!File.Exists(helperPath))
            {
                return (false, null);
            }

            var info = FileVersionInfo.GetVersionInfo(helperPath);
            return (true, info.FileVersion ?? info.ProductVersion);
        }
        catch
        {
            return (false, null);
        }
    }

    private static async Task<(bool FfmpegOk, bool TimedOut, bool GifskiOk)> CheckMediaBinariesAsync(CancellationToken ct)
    {
        var gifskiPath = Path.Combine(AppContext.BaseDirectory, "Vendor", "gifski", "gifski.dll");
        var gifskiOk = File.Exists(gifskiPath) && new FileInfo(gifskiPath).Length > 0;

        var ffmpegPath = Path.Combine(AppContext.BaseDirectory, "Vendor", "FFMPEG", "ffmpeg.exe");
        if (!File.Exists(ffmpegPath))
        {
            return (false, false, gifskiOk);
        }

        try
        {
            using var process = new Process
            {
                StartInfo = new ProcessStartInfo
                {
                    FileName = ffmpegPath,
                    Arguments = "-version",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                },
            };
            process.Start();
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeoutCts.CancelAfter(TimeSpan.FromSeconds(3));
            await process.WaitForExitAsync(timeoutCts.Token).ConfigureAwait(false);
            return (process.ExitCode == 0, false, gifskiOk);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return (false, true, gifskiOk);
        }
        catch
        {
            return (false, false, gifskiOk);
        }
    }

    private static (long? WorkFree, long? CacheFree) ReadFreeDiskSpace(string cacheDirectory)
    {
        static long? GetFreeForPath(string path)
        {
            try
            {
                var root = Path.GetPathRoot(Path.GetFullPath(path));
                return string.IsNullOrEmpty(root) ? null : new DriveInfo(root).AvailableFreeSpace;
            }
            catch
            {
                return null;
            }
        }

        var localData = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LockscreenGif");
        return (GetFreeForPath(localData), GetFreeForPath(cacheDirectory));
    }

    private static bool? CheckIsAdministrator()
    {
        try
        {
            using var identity = WindowsIdentity.GetCurrent();
            var principal = new WindowsPrincipal(identity);
            return principal.IsInRole(WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return null;
        }
    }
}
