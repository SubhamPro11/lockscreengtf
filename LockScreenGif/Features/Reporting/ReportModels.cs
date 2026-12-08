using System;
using System.Collections.Generic;

namespace LockscreenGif.Features.Reporting;

public enum ProblemArea
{
    LockScreen,
    DesktopWallpaper,
    Update,
    Install,
    Crash,
    Other,
}

public sealed class ReportOptions
{
    public string UserDescription { get; set; } = string.Empty;
    public ProblemArea Area { get; set; } = ProblemArea.Other;
    public bool IncludeSystemInfo { get; set; } = true;
    public bool IncludeAppState { get; set; } = true;
    public bool IncludeWallpaperInfo { get; set; } = true;
    public bool IncludeLockscreenStatus { get; set; } = true;
    public bool IncludeLogs { get; set; } = true;
    public bool IncludeErrorsAndEvents { get; set; } = true;
    public bool IncludeCrashDump { get; set; } = false; // Default OFF with privacy warning
}

public sealed class ReportGenerationResult
{
    public string ReportId { get; init; } = string.Empty;
    public string ZipPath { get; init; } = string.Empty;
    public string SummaryText { get; init; } = string.Empty;
    public string SummaryPreviewPath { get; init; } = string.Empty;
    public long ZipSizeBytes { get; init; }
    public bool UserTextContainedUsername { get; init; }
    public bool CrashDumpSkippedDueToSize { get; init; }
    public string GitHubIssueUrl { get; init; } = string.Empty;
    public string MailtoUrl { get; init; } = string.Empty;
    public string ClipboardSummaryText { get; init; } = string.Empty;
    public List<string> FailedSections { get; } = [];
    public List<string> RedactionFailedSections { get; } = [];
}
