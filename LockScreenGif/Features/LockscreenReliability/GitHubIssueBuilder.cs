using System;
using System.Text;
using LockscreenGif.Features.Reporting;

namespace LockscreenGif.Features.LockscreenReliability;

public static class GitHubIssueBuilder
{
    public const string NewIssueBaseUrl = "https://github.com/SubhamPro11/lockscreengtf/issues/new";
    public const int MaxUrlLength = 5900;

    public static string BuildDiagnosticSummary(
        string appVersion,
        string osBuild,
        string? friendlyError,
        string? errorKind,
        string? setupSummary
    )
    {
        var redactor = new ReportRedactor();
        var sb = new StringBuilder();
        sb.AppendLine($"App version: {redactor.Redact(appVersion)}");
        sb.AppendLine($"Windows build: {redactor.Redact(osBuild)}");
        if (!string.IsNullOrWhiteSpace(errorKind))
        {
            sb.AppendLine($"Error kind: {redactor.Redact(errorKind)}");
        }
        if (!string.IsNullOrWhiteSpace(friendlyError))
        {
            sb.AppendLine($"Summary: {redactor.Redact(friendlyError)}");
        }
        if (!string.IsNullOrWhiteSpace(setupSummary))
        {
            sb.AppendLine();
            sb.AppendLine("Setup check:");
            sb.AppendLine(redactor.Redact(setupSummary));
        }

        sb.AppendLine();
        sb.AppendLine("Note: Please attach your sanitized Diagnostics ZIP from Settings -> Report a problem.");
        return redactor.Redact(sb.ToString()).TrimEnd();
    }

    public static string BuildIssueUrl(string appVersion, string osBuild, string? friendlyError, string? errorKind, string? setupSummary)
    {
        var titleText = string.IsNullOrWhiteSpace(errorKind) ? "Lockscreen issue report" : $"Lockscreen issue: {errorKind}";
        var redactedTitle = new ReportRedactor().Redact(titleText);
        var bodyText = BuildDiagnosticSummary(appVersion, osBuild, friendlyError, errorKind, setupSummary);

        var encodedTitle = Uri.EscapeDataString(redactedTitle);
        var prefix = $"{NewIssueBaseUrl}?title={encodedTitle}&body=";
        var remainingBudget = Math.Max(0, MaxUrlLength - prefix.Length);

        var encodedBody = Uri.EscapeDataString(bodyText);
        if (encodedBody.Length > remainingBudget)
        {
            // Trim raw body iteratively so encoded URL stays strictly < 6000 chars without splitting %XX escapes.
            var trimmedLen = Math.Min(bodyText.Length, remainingBudget);
            while (trimmedLen > 0)
            {
                var candidate = bodyText[..trimmedLen] + "\n...";
                encodedBody = Uri.EscapeDataString(candidate);
                if (encodedBody.Length <= remainingBudget)
                {
                    break;
                }
                trimmedLen = Math.Max(0, trimmedLen - Math.Max(32, (encodedBody.Length - remainingBudget) / 2));
            }
            if (trimmedLen == 0)
            {
                encodedBody = string.Empty;
            }
        }

        return prefix + encodedBody;
    }
}
