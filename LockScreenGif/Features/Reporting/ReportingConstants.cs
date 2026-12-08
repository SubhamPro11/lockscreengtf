namespace LockscreenGif.Features.Reporting;

internal static class ReportingConstants
{
    public const string SupportEmail = "crygenesis11@gmail.com";
    public const string GitHubNewIssueBaseUrl = "https://github.com/SubhamPro11/lockscreengtf/issues/new";
    public const string ReportsFolderName = "LockscreenGif Reports";
    public const long TotalZipCapBytes = 20L * 1024 * 1024;
    public const long MaxLogFileBytes = 2L * 1024 * 1024;
    public const long MaxEventLogBytes = 512L * 1024;
    public const int SummaryLogTailLines = 500;
    public const int LogDaysToInclude = 3;
    public const int EventLogDaysToInclude = 7;
    public const int MaxGitHubUrlLength = 1800;
}
