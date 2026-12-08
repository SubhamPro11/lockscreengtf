using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LockscreenGif.Contracts.Services;
using LockscreenGif.Features.DesktopWallpaper.Services;
using LockscreenGif.Features.DesktopWallpaper.Services.Renderers;
using LockscreenGif.Features.DesktopWallpaper.Services.System;
using LockscreenGif.Helpers;
using LockscreenGif.Services;
using Microsoft.Win32;

namespace LockscreenGif.Features.Reporting;

public sealed class ProblemReportService
{
    private const string IdAlphabet = "23456789ABCDEFGHJKLMNPQRSTUVWXYZ";
    private readonly IWallpaperEngineService _wallpaperEngine;
    private readonly IThemeSelectorService _themeSelector;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    public ProblemReportService(IWallpaperEngineService wallpaperEngine, IThemeSelectorService themeSelector)
    {
        _wallpaperEngine = wallpaperEngine;
        _themeSelector = themeSelector;
    }

    public static string GenerateReportId()
    {
        Span<char> chars = stackalloc char[4];
        for (int i = 0; i < chars.Length; i++)
        {
            chars[i] = IdAlphabet[RandomNumberGenerator.GetInt32(IdAlphabet.Length)];
        }
        return $"LG-{new string(chars)}";
    }

    public static string GetDefaultReportsDirectory() =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), ReportingConstants.ReportsFolderName);

    public Task<ReportGenerationResult> GenerateReportAsync(
        ReportOptions options,
        string? destinationZipPath = null,
        IProgress<(double Percent, string Status)>? progress = null,
        CancellationToken ct = default
    ) => Task.Run(() => GenerateReportCoreAsync(options, destinationZipPath, progress, ct), ct);

    private async Task<ReportGenerationResult> GenerateReportCoreAsync(
        ReportOptions options,
        string? destinationZipPath,
        IProgress<(double Percent, string Status)>? progress,
        CancellationToken ct
    )
    {
        var reportId = GenerateReportId();
        var nowUtc = DateTimeOffset.UtcNow;
        var nowLocal = DateTimeOffset.Now;
        var version = BuildInfo.ShortVersion;
        var safeVersion = string.Concat(version.Select(c => char.IsLetterOrDigit(c) || c == '.' || c == '-' ? c : '_'));

        var outDir = string.IsNullOrWhiteSpace(destinationZipPath)
            ? GetDefaultReportsDirectory()
            : (Path.GetDirectoryName(destinationZipPath) ?? GetDefaultReportsDirectory());
        Directory.CreateDirectory(outDir);

        var zipPath = string.IsNullOrWhiteSpace(destinationZipPath)
            ? Path.Combine(outDir, $"LockscreenGif-report-{safeVersion}-{nowLocal:yyyyMMdd-HHmm}-{reportId}.zip")
            : destinationZipPath;

        var tempZipPath = zipPath + ".tmp";
        var redactor = new ReportRedactor();
        var failedSections = new List<string>();
        var redactionFailedSections = new List<string>();
        var stagedEntries = new List<(string EntryName, string Content)>();

        progress?.Report((5.0, "Redacting user notes..."));
        var redactedUserText = redactor.RedactUserFreeText(options.UserDescription ?? string.Empty, out var userTextContainedUsername);

        var logDir = Logger.GetLogPath();
        var recentLogFiles = Directory.Exists(logDir)
            ? new DirectoryInfo(logDir)
                .GetFiles("app_*.log", SearchOption.TopDirectoryOnly)
                .Where(f => f.LastWriteTimeUtc >= DateTime.UtcNow.AddDays(-ReportingConstants.LogDaysToInclude))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ToList()
            : [];

        var logTailLines = new List<string>();
        var topErrors = new List<string>();
        var lockscreenLogErrors = new List<string>();

        if (options.IncludeLogs || options.IncludeLockscreenStatus || options.IncludeErrorsAndEvents)
        {
            progress?.Report((15.0, "Reading recent application logs..."));
            ct.ThrowIfCancellationRequested();
            try
            {
                foreach (var file in recentLogFiles)
                {
                    ct.ThrowIfCancellationRequested();
                    var raw = ReadTailTextSafe(file.FullName, ReportingConstants.MaxLogFileBytes);
                    var redacted = redactor.Redact(raw);
                    if (!redactor.PassesFinalScan(redacted, out var reason))
                    {
                        redactionFailedSections.Add($"logs/{file.Name} ({reason})");
                        continue;
                    }

                    if (options.IncludeLogs)
                    {
                        stagedEntries.Add(($"logs/{file.Name}", redacted));
                    }

                    var lines = redacted.Split('\n', StringSplitOptions.RemoveEmptyEntries);
                    foreach (var line in lines)
                    {
                        var trimmed = line.TrimEnd('\r');
                        if (
                            trimmed.Contains("[ERROR]", StringComparison.OrdinalIgnoreCase)
                            || trimmed.Contains("[FATAL]", StringComparison.OrdinalIgnoreCase)
                            || trimmed.Contains("[WARN]", StringComparison.OrdinalIgnoreCase)
                        )
                        {
                            if (topErrors.Count < 40)
                            {
                                topErrors.Add(trimmed);
                            }
                            if (
                                trimmed.Contains("lockscreen", StringComparison.OrdinalIgnoreCase)
                                || trimmed.Contains("helper", StringComparison.OrdinalIgnoreCase)
                                || trimmed.Contains("gifski", StringComparison.OrdinalIgnoreCase)
                                || trimmed.Contains("ffmpeg", StringComparison.OrdinalIgnoreCase)
                            )
                            {
                                lockscreenLogErrors.Add(trimmed);
                            }
                        }
                    }

                    if (logTailLines.Count < ReportingConstants.SummaryLogTailLines)
                    {
                        var take = Math.Min(ReportingConstants.SummaryLogTailLines - logTailLines.Count, lines.Length);
                        logTailLines.AddRange(lines.Skip(lines.Length - take).Select(l => l.TrimEnd('\r')));
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failedSections.Add($"logs: {ex.GetType().Name}");
            }
        }

        string windowsBuildSummary = Environment.OSVersion.Version.ToString();

        if (options.IncludeSystemInfo)
        {
            progress?.Report((30.0, "Collecting system and display info..."));
            ct.ThrowIfCancellationRequested();
            try
            {
                var (sysJson, osBuildText) = CollectSystemInfoJson(redactor);
                windowsBuildSummary = osBuildText;
                AddRedactedEntry("system.json", sysJson, redactor, stagedEntries, redactionFailedSections);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failedSections.Add($"system.json: {ex.GetType().Name}");
            }
        }

        if (options.IncludeAppState)
        {
            progress?.Report((45.0, "Collecting app settings snapshot..."));
            ct.ThrowIfCancellationRequested();
            try
            {
                var appStateJson = await CollectAppStateJsonAsync(redactor);
                AddRedactedEntry("app-state.json", appStateJson, redactor, stagedEntries, redactionFailedSections);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failedSections.Add($"app-state.json: {ex.GetType().Name}");
            }
        }

        if (options.IncludeWallpaperInfo)
        {
            progress?.Report((60.0, "Collecting wallpaper diagnostics..."));
            ct.ThrowIfCancellationRequested();
            try
            {
                var wallpaperJson = CollectWallpaperJson(redactor);
                AddRedactedEntry("wallpaper.json", wallpaperJson, redactor, stagedEntries, redactionFailedSections);

                var attachLogPath = Path.Combine(logDir, "wallpaper-attach.log");
                if (File.Exists(attachLogPath))
                {
                    var rawAttach = ReadTailTextSafe(attachLogPath, ReportingConstants.MaxLogFileBytes);
                    AddRedactedEntry("logs/wallpaper-attach.log", rawAttach, redactor, stagedEntries, redactionFailedSections);
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failedSections.Add($"wallpaper: {ex.GetType().Name}");
            }
        }

        if (options.IncludeLockscreenStatus)
        {
            progress?.Report((72.0, "Reading lockscreen status (read-only)..."));
            ct.ThrowIfCancellationRequested();
            try
            {
                var lockJson = await CollectLockscreenReadOnlyJsonAsync(lockscreenLogErrors, ct);
                AddRedactedEntry("lockscreen-status.json", lockJson, redactor, stagedEntries, redactionFailedSections);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failedSections.Add($"lockscreen-status.json: {ex.GetType().Name}");
            }
        }

        if (options.IncludeErrorsAndEvents)
        {
            progress?.Report((82.0, "Collecting crash and Event Log entries..."));
            ct.ThrowIfCancellationRequested();
            try
            {
                var eventsText = CollectEventLogAndCrashes(topErrors, redactor);
                AddRedactedEntry("errors/crash-and-eventlog.txt", eventsText, redactor, stagedEntries, redactionFailedSections);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                failedSections.Add($"errors: {ex.GetType().Name}");
            }
        }

        progress?.Report((90.0, "Building report summary..."));
        var likelyAreas = DetectLikelyAreas(topErrors, redactedUserText);
        var summaryBuilder = new StringBuilder();
        summaryBuilder.AppendLine("=== LockscreenGif Problem Report ===");
        summaryBuilder.AppendLine($"Report ID: {reportId}");
        summaryBuilder.AppendLine($"App Version: {version} (Full: {BuildInfo.Version})");
        summaryBuilder.AppendLine($"Install Type: {(IsPackagedApp() ? "MSIX/Store" : "MSI / Unpackaged")}");
        summaryBuilder.AppendLine($"Time (UTC): {nowUtc:O}");
        summaryBuilder.AppendLine($"Time (Local): {nowLocal:O}");
        summaryBuilder.AppendLine($"OS: {windowsBuildSummary}");
        summaryBuilder.AppendLine($"Language/Region: {CultureInfo.CurrentUICulture.Name} / {RegionInfo.CurrentRegion.Name}");
        summaryBuilder.AppendLine($"Selected Area: {FormatArea(options.Area)}");
        summaryBuilder.AppendLine();
        summaryBuilder.AppendLine("--- User Description ---");
        summaryBuilder.AppendLine(string.IsNullOrWhiteSpace(redactedUserText) ? "(none provided)" : redactedUserText);
        summaryBuilder.AppendLine();
        summaryBuilder.AppendLine("--- Likely Areas (hint only, not a diagnosis) ---");
        foreach (var hint in likelyAreas)
        {
            summaryBuilder.AppendLine($"- {hint}");
        }
        summaryBuilder.AppendLine();

        if (failedSections.Count > 0)
        {
            summaryBuilder.AppendLine("--- Sections That Failed to Collect ---");
            foreach (var f in failedSections)
            {
                summaryBuilder.AppendLine($"- {f}");
            }
            summaryBuilder.AppendLine();
        }

        if (redactionFailedSections.Count > 0)
        {
            summaryBuilder.AppendLine("--- Sections Removed (Redaction Check Failed) ---");
            foreach (var r in redactionFailedSections)
            {
                summaryBuilder.AppendLine($"- section removed: redaction check failed ({r})");
            }
            summaryBuilder.AppendLine();
        }

        summaryBuilder.AppendLine("--- Top Errors / Warnings ---");
        if (topErrors.Count == 0)
        {
            summaryBuilder.AppendLine("(no recent errors/warnings found in logs)");
        }
        else
        {
            foreach (var err in topErrors.Take(25))
            {
                summaryBuilder.AppendLine(err);
            }
        }
        summaryBuilder.AppendLine();
        summaryBuilder.AppendLine($"--- App Log Tail (last {logTailLines.Count} lines) ---");
        foreach (var l in logTailLines)
        {
            summaryBuilder.AppendLine(l);
        }

        var summaryText = redactor.Redact(summaryBuilder.ToString());
        if (!redactor.PassesFinalScan(summaryText, out var summaryLeak))
        {
            redactionFailedSections.Add($"SUMMARY.txt ({summaryLeak})");
            summaryText = $"Report ID: {reportId}\nsection removed: redaction check failed ({summaryLeak})";
        }

        var previewPath = Path.Combine(Path.GetTempPath(), $"LockscreenGif-summary-{reportId}.txt");
        await File.WriteAllTextAsync(previewPath, summaryText, Encoding.UTF8, ct);

        progress?.Report((95.0, "Writing compressed ZIP archive..."));
        var crashDumpSkippedDueToSize = false;
        long totalWrittenEstimate = 0;

        if (File.Exists(tempZipPath))
        {
            File.Delete(tempZipPath);
        }

        using (var fs = new FileStream(tempZipPath, FileMode.Create, FileAccess.Write, FileShare.None))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
        {
            await WriteZipTextEntryAsync(zip, "SUMMARY.txt", summaryText, ct);
            totalWrittenEstimate += Encoding.UTF8.GetByteCount(summaryText);

            foreach (var (entryName, content) in stagedEntries)
            {
                ct.ThrowIfCancellationRequested();
                var bytesCount = Encoding.UTF8.GetByteCount(content);
                if (totalWrittenEstimate + bytesCount > ReportingConstants.TotalZipCapBytes)
                {
                    continue;
                }
                await WriteZipTextEntryAsync(zip, entryName, content, ct);
                totalWrittenEstimate += bytesCount;
            }

            if (options.IncludeCrashDump)
            {
                var dmpPath = Path.Combine(logDir, "CrashDump.dmp");
                if (File.Exists(dmpPath))
                {
                    var dmpLen = new FileInfo(dmpPath).Length;
                    // Check compressed/raw headroom conservatively against 20 MB cap
                    if (fs.Length + dmpLen <= ReportingConstants.TotalZipCapBytes)
                    {
                        var entry = zip.CreateEntry("CrashDump.dmp", CompressionLevel.Optimal);
                        await using var entryStream = entry.Open();
                        await using var dmpStream = File.OpenRead(dmpPath);
                        await dmpStream.CopyToAsync(entryStream, ct);
                    }
                    else
                    {
                        crashDumpSkippedDueToSize = true;
                    }
                }
            }
        }

        File.Move(tempZipPath, zipPath, overwrite: true);
        var zipSize = new FileInfo(zipPath).Length;

        var gitHubUrl = BuildGitHubIssueUrl(reportId, version, windowsBuildSummary, options.Area);
        var mailtoUrl = BuildMailtoUrl(reportId, version, windowsBuildSummary, options.Area, zipPath);
        var clipboardSummary =
            $"LockscreenGif Report {reportId}\nApp: {version}\nOS: {windowsBuildSummary}\nArea: {FormatArea(options.Area)}\nTop hint: {likelyAreas.FirstOrDefault() ?? "None"}";

        progress?.Report((100.0, "Report ready."));

        var result = new ReportGenerationResult
        {
            ReportId = reportId,
            ZipPath = zipPath,
            SummaryText = summaryText,
            SummaryPreviewPath = previewPath,
            ZipSizeBytes = zipSize,
            UserTextContainedUsername = userTextContainedUsername,
            CrashDumpSkippedDueToSize = crashDumpSkippedDueToSize,
            GitHubIssueUrl = gitHubUrl,
            MailtoUrl = mailtoUrl,
            ClipboardSummaryText = clipboardSummary,
        };
        result.FailedSections.AddRange(failedSections);
        result.RedactionFailedSections.AddRange(redactionFailedSections);
        return result;
    }

    private static void AddRedactedEntry(
        string entryName,
        string rawContent,
        ReportRedactor redactor,
        List<(string EntryName, string Content)> stagedEntries,
        List<string> redactionFailedSections
    )
    {
        var redacted = redactor.Redact(rawContent);
        if (!redactor.PassesFinalScan(redacted, out var reason))
        {
            redactionFailedSections.Add($"{entryName} ({reason})");
            return;
        }
        stagedEntries.Add((entryName, redacted));
    }

    private static async Task WriteZipTextEntryAsync(ZipArchive zip, string entryName, string content, CancellationToken ct)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        await using var stream = entry.Open();
        var bytes = Encoding.UTF8.GetBytes(content);
        await stream.WriteAsync(bytes, ct);
    }

    private static string ReadTailTextSafe(string path, long maxBytes)
    {
        using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var toRead = (int)Math.Min(fs.Length, maxBytes);
        fs.Position = fs.Length - toRead;
        var buf = new byte[toRead];
        int offset = 0;
        while (offset < toRead)
        {
            int n = fs.Read(buf, offset, toRead - offset);
            if (n <= 0)
            {
                break;
            }
            offset += n;
        }
        return Encoding.UTF8.GetString(buf, 0, offset).TrimStart('\uFEFF');
    }

    private static (string Json, string OsSummary) CollectSystemInfoJson(ReportRedactor redactor)
    {
        string productName = "Windows";
        string displayVersion = "";
        string build = Environment.OSVersion.Version.Build.ToString(CultureInfo.InvariantCulture);
        int ubr = 0;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
            if (key != null)
            {
                productName = key.GetValue("ProductName")?.ToString() ?? productName;
                displayVersion = key.GetValue("DisplayVersion")?.ToString() ?? "";
                build = key.GetValue("CurrentBuildNumber")?.ToString() ?? build;
                if (key.GetValue("UBR") is int ubrVal)
                {
                    ubr = ubrVal;
                }
            }
        }
        catch { }

        var osSummary = $"{productName} {displayVersion} (Build {build}.{ubr})".Trim();

        string webView2Version = "unknown";
        try
        {
            using var wvKey =
                Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"
                ) ?? Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}");
            webView2Version = wvKey?.GetValue("pv")?.ToString() ?? webView2Version;
        }
        catch { }

        var gpus = new List<object>();
        try
        {
            using var videoClass = Registry.LocalMachine.OpenSubKey(
                @"SYSTEM\CurrentControlSet\Control\Class\{4d36e968-e325-11ce-bfc1-08002be10318}"
            );
            if (videoClass != null)
            {
                foreach (var sub in videoClass.GetSubKeyNames().Where(n => n.Length == 4 && n.All(char.IsDigit)))
                {
                    using var subKey = videoClass.OpenSubKey(sub);
                    var desc = subKey?.GetValue("DriverDesc")?.ToString();
                    var drv = subKey?.GetValue("DriverVersion")?.ToString();
                    if (!string.IsNullOrWhiteSpace(desc))
                    {
                        gpus.Add(new { Name = desc, DriverVersion = drv ?? "unknown" });
                    }
                }
            }
        }
        catch { }

        ulong totalRamMb = 0;
        ulong availRamMb = 0;
        try
        {
            var mem = new MEMORYSTATUSEX { dwLength = (uint)Marshal.SizeOf<MEMORYSTATUSEX>() };
            if (GlobalMemoryStatusEx(ref mem))
            {
                totalRamMb = mem.ullTotalPhys / (1024 * 1024);
                availRamMb = mem.ullAvailPhys / (1024 * 1024);
            }
        }
        catch { }

        long freeDiskMb = 0;
        try
        {
            var root = Path.GetPathRoot(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)) ?? "C:\\";
            freeDiskMb = new DriveInfo(root).AvailableFreeSpace / (1024 * 1024);
        }
        catch { }

        var monitors = CollectMonitorSummaries();
        var payload = new
        {
            OS = osSummary,
            Architecture = RuntimeInformation.OSArchitecture.ToString(),
            DotNetRuntime = RuntimeInformation.FrameworkDescription,
            WebView2Runtime = webView2Version,
            TotalRamMB = totalRamMb,
            AvailableRamMB = availRamMb,
            FreeLocalAppDataDiskMB = freeDiskMb,
            PowerLineOnline = GetPowerOnlineString(),
            Monitors = monitors,
            Gpus = gpus,
        };

        return (redactor.Redact(JsonSerializer.Serialize(payload, JsonOptions)), osSummary);
    }

    private async Task<string> CollectAppStateJsonAsync(ReportRedactor redactor)
    {
        var rules = _wallpaperEngine.PerformanceMonitor.Rules;
        var theme = _themeSelector.Theme.ToString();
        var updateChannel = "Stable";
        try
        {
            var settingsPath = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LockscreenGif",
                "LocalSettings.json"
            );
            if (File.Exists(settingsPath))
            {
                var raw = await File.ReadAllTextAsync(settingsPath);
                if (raw.Contains("Beta", StringComparison.OrdinalIgnoreCase))
                {
                    updateChannel = "Beta";
                }
            }
        }
        catch { }

        var payload = new
        {
            Theme = theme,
            CloseToTray = WallpaperTrayService.GetCloseToTray(),
            KeepRunningOnAppClose = rules.KeepRunningOnAppClose,
            PreferMpvForVideos = rules.PreferMpvForVideos,
            PauseWhenFullscreenAppActive = rules.PauseWhenFullscreenAppActive,
            PauseWhenDesktopCovered = rules.PauseWhenDesktopCovered,
            PauseOnBattery = rules.PauseOnBattery,
            PauseInBatterySaver = rules.PauseInBatterySaver,
            TargetFps = rules.TargetFps,
            OptimizeHighSpecVideosOnImport = rules.OptimizeHighSpecVideosOnImport,
            UpdateChannel = updateChannel,
            RunAtStartup = WallpaperStartupService.IsStartupEnabled(),
        };

        return redactor.Redact(JsonSerializer.Serialize(payload, JsonOptions));
    }

    private string CollectWallpaperJson(ReportRedactor redactor)
    {
        var current = _wallpaperEngine.CurrentWallpaper;
        var monitor = _wallpaperEngine.PerformanceMonitor;
        var payload = new
        {
            Status = _wallpaperEngine.Status.ToString(),
            IsRunning = _wallpaperEngine.IsRunning,
            CurrentType = current?.Type.ToString() ?? "None",
            FitMode = current?.FitMode.ToString() ?? "None",
            Loop = current?.Loop ?? false,
            IsMuted = current?.IsMuted ?? true,
            IsAutoPaused = monitor.IsAutoPaused,
            AutoPauseReason = monitor.CurrentAutoPauseReason ?? "None",
            MpvAvailable = MpvWallpaperPlayer.IsAvailable(),
            MpvPath = redactor.Redact(MpvWallpaperPlayer.DefaultPath),
        };
        return redactor.Redact(JsonSerializer.Serialize(payload, JsonOptions));
    }

    private static async Task<string> CollectLockscreenReadOnlyJsonAsync(List<string> lockscreenLogErrors, CancellationToken ct)
    {
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeoutCts.CancelAfter(1500);

        return await Task.Run(
            () =>
            {
                string featureState = "unavailable";
                try
                {
                    using var key = Registry.LocalMachine.OpenSubKey(
                        @"SYSTEM\CurrentControlSet\Policies\Microsoft\FeatureManagement\Overrides"
                    );
                    featureState = key != null ? "readable" : "not_present";
                }
                catch
                {
                    featureState = "unavailable";
                }

                string lockscreenMode = "unknown";
                try
                {
                    using var cdm = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager");
                    var spotlight = cdm?.GetValue("RotatingLockScreenEnabled");
                    lockscreenMode = spotlight is int v && v == 1 ? "Spotlight" : "Picture/Slideshow";
                }
                catch
                {
                    lockscreenMode = "unavailable";
                }

                var payload = new
                {
                    ReadOnlyMode = true,
                    LockscreenMode = lockscreenMode,
                    FeatureRegistryAccess = featureState,
                    RecentLockscreenLogErrors = lockscreenLogErrors.TakeLast(15).ToArray(),
                };
                return JsonSerializer.Serialize(payload, JsonOptions);
            },
            timeoutCts.Token
        );
    }

    private static string CollectEventLogAndCrashes(List<string> topErrors, ReportRedactor redactor)
    {
        var sb = new StringBuilder();
        sb.AppendLine("=== Unhandled / Error Lines from App Logs ===");
        foreach (var line in topErrors.Take(30))
        {
            sb.AppendLine(line);
        }
        sb.AppendLine();
        sb.AppendLine("=== Windows Application Event Log Faults (last 7 days) ===");

        try
        {
            var msAgo = (long)TimeSpan.FromDays(ReportingConstants.EventLogDaysToInclude).TotalMilliseconds;
            var query = new EventLogQuery(
                "Application",
                PathType.LogName,
                $"*[System[(Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= {msAgo}]]]"
            );
            using var reader = new EventLogReader(query);
            int count = 0;
            for (
                var ev = reader.ReadEvent();
                ev != null && count < 40 && sb.Length < ReportingConstants.MaxEventLogBytes;
                ev = reader.ReadEvent()
            )
            {
                using (ev)
                {
                    var desc = ev.FormatDescription() ?? string.Empty;
                    if (
                        !desc.Contains("LockscreenGif", StringComparison.OrdinalIgnoreCase)
                        && !desc.Contains("mpv.exe", StringComparison.OrdinalIgnoreCase)
                    )
                    {
                        continue;
                    }
                    count++;
                    sb.AppendLine($"[{ev.TimeCreated?.ToUniversalTime():O}] Provider={ev.ProviderName} Id={ev.Id}");
                    sb.AppendLine(redactor.Redact(desc));
                    sb.AppendLine("---");
                }
            }
            if (count == 0)
            {
                sb.AppendLine("(no LockscreenGif.exe or mpv.exe fault events found)");
            }
        }
        catch (Exception ex)
        {
            sb.AppendLine($"(Event log query unavailable: {ex.GetType().Name})");
        }

        return redactor.Redact(sb.ToString());
    }

    private static List<string> DetectLikelyAreas(List<string> errors, string userText)
    {
        var combined = string.Join('\n', errors) + "\n" + userText;
        var hints = new List<string>();
        if (
            combined.Contains("mpv", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("WallpaperAttach", StringComparison.OrdinalIgnoreCase)
        )
        {
            hints.Add("Desktop Wallpaper / mpv attachment");
        }
        if (
            combined.Contains("Update", StringComparison.OrdinalIgnoreCase) || combined.Contains(".msi", StringComparison.OrdinalIgnoreCase)
        )
        {
            hints.Add("In-app Updater / Installer");
        }
        if (
            combined.Contains("Lockscreen", StringComparison.OrdinalIgnoreCase)
            || combined.Contains("Helper", StringComparison.OrdinalIgnoreCase)
        )
        {
            hints.Add("Lockscreen / Privileged Helper");
        }
        if (combined.Contains("WebView2", StringComparison.OrdinalIgnoreCase))
        {
            hints.Add("WebView2 Runtime");
        }
        if (hints.Count == 0)
        {
            hints.Add("General / No specific error pattern matched");
        }
        return hints;
    }

    private static string BuildGitHubIssueUrl(string reportId, string version, string windowsBuild, ProblemArea area)
    {
        var title = Uri.EscapeDataString($"[{FormatArea(area)}] Issue report {reportId} (v{version})");
        var body = Uri.EscapeDataString(
            $"**Report ID:** {reportId}\n**App Version:** {version}\n**Windows:** {windowsBuild}\n**Area:** {FormatArea(area)}\n\n*Do not attach the report ZIP here (public). Send the ZIP to {ReportingConstants.SupportEmail} with Report ID {reportId}.*"
        );
        var url = $"{ReportingConstants.GitHubNewIssueBaseUrl}?title={title}&body={body}";
        return url.Length <= ReportingConstants.MaxGitHubUrlLength ? url : ReportingConstants.GitHubNewIssueBaseUrl;
    }

    private static string BuildMailtoUrl(string reportId, string version, string windowsBuild, ProblemArea area, string zipPath)
    {
        var subject = Uri.EscapeDataString($"LockscreenGif Bug Report {reportId} (v{version})");
        var body = Uri.EscapeDataString(
            $"Report ID: {reportId}\nApp Version: {version}\nWindows: {windowsBuild}\nArea: {FormatArea(area)}\n\nPlease attach the saved report ZIP from:\n{Path.GetFileName(zipPath)}\n\nDescribe what happened:\n"
        );
        return $"mailto:{ReportingConstants.SupportEmail}?subject={subject}&body={body}";
    }

    private static string FormatArea(ProblemArea area) =>
        area switch
        {
            ProblemArea.LockScreen => "Lock screen",
            ProblemArea.DesktopWallpaper => "Desktop wallpaper",
            ProblemArea.Update => "Update",
            ProblemArea.Install => "Install",
            ProblemArea.Crash => "Crash",
            _ => "Other",
        };

    private static bool IsPackagedApp()
    {
        try
        {
            int len = 0;
            return GetCurrentPackageFullName(ref len, IntPtr.Zero) != 15700; // APPMODEL_ERROR_NO_PACKAGE
        }
        catch
        {
            return false;
        }
    }

    private static List<object> CollectMonitorSummaries()
    {
        var list = new List<object>();
        EnumDisplayMonitors(
            IntPtr.Zero,
            IntPtr.Zero,
            (IntPtr hMon, IntPtr _, ref RECT _, IntPtr _) =>
            {
                var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                if (GetMonitorInfo(hMon, ref mi))
                {
                    uint dpiX = 96;
                    try
                    {
                        _ = GetDpiForMonitor(hMon, 0, out dpiX, out _);
                    }
                    catch { }

                    int refreshHz = 0;
                    var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
                    if (
                        EnumDisplaySettings(
                            mi.szDevice,
                            -1 /* ENUM_CURRENT_SETTINGS */
                            ,
                            ref dm
                        )
                    )
                    {
                        refreshHz = dm.dmDisplayFrequency;
                    }

                    list.Add(
                        new
                        {
                            Width = mi.rcMonitor.Right - mi.rcMonitor.Left,
                            Height = mi.rcMonitor.Bottom - mi.rcMonitor.Top,
                            Dpi = dpiX,
                            ScalePercent = Math.Round(dpiX / 96.0 * 100.0),
                            RefreshHz = refreshHz,
                        }
                    );
                }
                return true;
            },
            IntPtr.Zero
        );
        return list;
    }

    private static string GetPowerOnlineString()
    {
        try
        {
            if (GetSystemPowerStatus(out var sps))
            {
                return sps.ACLineStatus switch
                {
                    1 => "AC",
                    0 => "Battery",
                    _ => "Unknown",
                };
            }
        }
        catch { }
        return "Unknown";
    }

    #region Native Read-Only Queries

    private delegate bool MonitorEnumProc(IntPtr hMonitor, IntPtr hdcMonitor, ref RECT lprcMonitor, IntPtr dwData);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFullName(ref int packageFullNameLength, IntPtr packageFullName);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MEMORYSTATUSEX lpBuffer);

    [DllImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

    [DllImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr lprcClip, MonitorEnumProc lpfnEnum, IntPtr dwData);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumDisplaySettings(string lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

    [DllImport("shcore.dll")]
    private static extern int GetDpiForMonitor(IntPtr hmonitor, int dpiType, out uint dpiX, out uint dpiY);

    [StructLayout(LayoutKind.Sequential)]
    private struct MEMORYSTATUSEX
    {
        public uint dwLength;
        public uint dwMemoryLoad;
        public ulong ullTotalPhys;
        public ulong ullAvailPhys;
        public ulong ullTotalPageFile;
        public ulong ullAvailPageFile;
        public ulong ullTotalVirtual;
        public ulong ullAvailVirtual;
        public ulong ullAvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left,
            Top,
            Right,
            Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public short dmSpecVersion,
            dmDriverVersion,
            dmSize,
            dmDriverExtra;
        public int dmFields,
            dmPositionX,
            dmPositionY,
            dmDisplayOrientation,
            dmDisplayFixedOutput;
        public short dmColor,
            dmDuplex,
            dmYResolution,
            dmTTOption,
            dmCollate;

        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel,
            dmPelsWidth,
            dmPelsHeight,
            dmDisplayFlags,
            dmDisplayFrequency;
    }

    #endregion
}
