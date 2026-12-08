using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace LockscreenGif.Features.Reporting;

internal sealed class ReportRedactor
{
    private readonly string _userName;
    private readonly string _profileFolderName;
    private readonly string _userProfilePath;
    private readonly string _machineName;
    private readonly string _appInstallDir;
    private readonly string _windowsDir;
    private readonly string _programFilesDir;
    private readonly string _programFilesX86Dir;

    private static readonly Regex SidRegex = new(@"\bS-1-\d+(?:-\d+){1,14}\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex EmailRegex = new(@"\b[A-Za-z0-9._%+\-]+@[A-Za-z0-9.\-]+\.[A-Za-z]{2,}\b", RegexOptions.CultureInvariant);
    private static readonly Regex Ipv4Regex = new(
        @"\b(?:(?:25[0-5]|2[0-4]\d|1?\d?\d)\.){3}(?:25[0-5]|2[0-4]\d|1?\d?\d)\b",
        RegexOptions.CultureInvariant
    );
    private static readonly Regex MacRegex = new(@"\b(?:[0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b", RegexOptions.CultureInvariant);
    private static readonly Regex TokenRegex = new(
        @"(?i)\b(bearer\s+[A-Za-z0-9\-._~+/]+=*|token=[A-Za-z0-9\-._~+/]+|apikey=[A-Za-z0-9\-._~+/]+)",
        RegexOptions.CultureInvariant
    );
    private static readonly Regex OneDriveRegex = new(
        @"OneDrive\s*-\s*[^\\/\r\n""'<>|]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );
    private static readonly Regex QuotedMediaRegex = new(
        @"(Wallpaper\s+')(?:[^'\r\n]+)(\.[A-Za-z0-9]{2,5}')",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

    // Matches file:/// URIs, UNC paths, and drive paths (including JSON-escaped \\ or forward slashes /)
    private static readonly Regex FileUriRegex = new(@"file:///[^\s""'<>|\r\n]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex UncPathRegex = new(
        @"(?:\\\\|//)[A-Za-z0-9._\-]+(?:\\\\|\\|/)[A-Za-z0-9._\-$]+(?:(?:\\\\|\\|/)[^\s""'<>|\r\n,;]+)*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );
    private static readonly Regex DrivePathRegex = new(
        @"[A-Za-z]:(?:\\\\|\\|/)[^\r\n""'<>|;,\]]*",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
    );

    public ReportRedactor(string? userName = null, string? userProfilePath = null, string? machineName = null, string? appInstallDir = null)
    {
        _userName = (userName ?? Environment.UserName ?? string.Empty).Trim();
        _userProfilePath = (userProfilePath ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile) ?? string.Empty).TrimEnd(
            '\\',
            '/'
        );
        _profileFolderName = string.IsNullOrWhiteSpace(_userProfilePath) ? string.Empty : Path.GetFileName(_userProfilePath);
        _machineName = (machineName ?? Environment.MachineName ?? string.Empty).Trim();
        _appInstallDir = NormalizeDir(appInstallDir ?? AppContext.BaseDirectory);
        _windowsDir = NormalizeDir(Environment.GetFolderPath(Environment.SpecialFolder.Windows));
        _programFilesDir = NormalizeDir(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
        _programFilesX86Dir = NormalizeDir(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
    }

    private static string NormalizeDir(string? path) =>
        string.IsNullOrWhiteSpace(path) ? string.Empty : path.Trim().Replace('/', '\\').TrimEnd('\\');

    public string RedactUserFreeText(string input, out bool containedUsername)
    {
        containedUsername = ContainsPersonalIdentifier(input);
        return Redact(input);
    }

    public string Redact(string? input)
    {
        if (string.IsNullOrEmpty(input))
        {
            return string.Empty;
        }

        var text = input;

        // 1. Decode URL-encoded path separators/spaces only inside matched file:/// URIs or URL-encoded path segments
        text = FileUriRegex.Replace(text, m => RedactSinglePath(Uri.UnescapeDataString(m.Value["file:///".Length..])));

        // 2. Redact OneDrive org/account folder names
        text = OneDriveRegex.Replace(text, "OneDrive - <redacted>");

        // 3. Redact UNC paths (\\server\share\...)
        text = UncPathRegex.Replace(
            text,
            m =>
            {
                var raw = m.Value.Replace("\\\\", "\\").Replace('/', '\\');
                var ext = Path.GetExtension(raw);
                return string.IsNullOrEmpty(ext)
                    ? @"\\<redacted-server>\<redacted-share>\<redacted-path>"
                    : $@"\\<redacted-server>\<redacted-share>\<redacted-path>\<redacted-file>{ext}";
            }
        );

        // 4. Redact drive paths outside allowlisted system/app install folders
        text = DrivePathRegex.Replace(text, m => RedactSinglePath(m.Value));

        // 5. Redact quoted media names (e.g. Wallpaper 'my-secret-video.mp4')
        text = QuotedMediaRegex.Replace(text, "$1<redacted-file>$2");

        // 6. Redact explicit user profile path & URL-encoded variants
        if (!string.IsNullOrWhiteSpace(_userProfilePath))
        {
            text = ReplaceCaseInsensitive(text, _userProfilePath, "%USERPROFILE%");
            text = ReplaceCaseInsensitive(text, _userProfilePath.Replace('\\', '/'), "%USERPROFILE%");
            text = ReplaceCaseInsensitive(text, _userProfilePath.Replace("\\", "\\\\"), "%USERPROFILE%");
            text = ReplaceCaseInsensitive(text, Uri.EscapeDataString(_userProfilePath), "%USERPROFILE%");
        }

        // 7. Redact SIDs, tokens, emails, IPs, MACs
        text = SidRegex.Replace(text, "<sid>");
        text = TokenRegex.Replace(text, "<redacted-token>");
        text = EmailRegex.Replace(text, "<email>");
        text = Ipv4Regex.Replace(text, "<ip>");
        text = MacRegex.Replace(text, "<mac>");

        // 8. Redact standalone username, profile folder name, and machine name
        text = RedactIdentifier(text, _userName, "<user>");
        if (!string.Equals(_profileFolderName, _userName, StringComparison.OrdinalIgnoreCase))
        {
            text = RedactIdentifier(text, _profileFolderName, "<user>");
        }
        text = RedactIdentifier(text, _machineName, "<machine>");

        return text;
    }

    private string RedactSinglePath(string rawPath)
    {
        var unescaped = rawPath.Contains('%') ? SafeUnescape(rawPath) : rawPath;
        var normalized = unescaped.Replace("\\\\", "\\").Replace('/', '\\').TrimEnd('\\');

        if (IsAllowlistedPath(normalized))
        {
            // Still ensure no username/profile segment sneaks inside an allowlisted path
            var safe = normalized;
            if (!string.IsNullOrWhiteSpace(_userProfilePath))
            {
                safe = ReplaceCaseInsensitive(safe, _userProfilePath, "%USERPROFILE%");
            }
            safe = RedactIdentifier(safe, _userName, "<user>");
            safe = RedactIdentifier(safe, _profileFolderName, "<user>");
            return safe;
        }

        if (normalized.Length >= 2 && normalized[1] == ':')
        {
            var drive = normalized[0];
            var ext = Path.GetExtension(normalized);
            if (!string.IsNullOrWhiteSpace(ext) && ext.Length <= 6 && !ext.Contains(' '))
            {
                return $@"{drive}:\<redacted-path>\<redacted-file>{ext}";
            }
            return $@"{drive}:\<redacted-path>";
        }

        return "<redacted-path>";
    }

    private bool IsAllowlistedPath(string normalizedPath)
    {
        static bool StartsWithDir(string path, string dir) =>
            !string.IsNullOrEmpty(dir)
            && (
                string.Equals(path, dir, StringComparison.OrdinalIgnoreCase)
                || path.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase)
            );

        if (StartsWithDir(normalizedPath, _appInstallDir))
        {
            return true;
        }
        if (StartsWithDir(normalizedPath, _windowsDir))
        {
            return true;
        }
        if (StartsWithDir(normalizedPath, _programFilesDir) || StartsWithDir(normalizedPath, _programFilesX86Dir))
        {
            return true;
        }
        return false;
    }

    private static string SafeUnescape(string value)
    {
        try
        {
            return Uri.UnescapeDataString(value);
        }
        catch
        {
            return value;
        }
    }

    private static string RedactIdentifier(string text, string identifier, string replacement)
    {
        if (string.IsNullOrWhiteSpace(identifier) || identifier.Length < 2)
        {
            return text;
        }

        var pattern = $@"(?<![A-Za-z0-9]){Regex.Escape(identifier)}(?![A-Za-z0-9])";
        return Regex.Replace(text, pattern, replacement, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    private static string ReplaceCaseInsensitive(string text, string target, string replacement)
    {
        if (string.IsNullOrEmpty(target))
        {
            return text;
        }
        return text.Replace(target, replacement, StringComparison.OrdinalIgnoreCase);
    }

    private bool ContainsPersonalIdentifier(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
        {
            return false;
        }

        return (
                !string.IsNullOrWhiteSpace(_userName)
                && _userName.Length >= 3
                && text.Contains(_userName, StringComparison.OrdinalIgnoreCase)
            )
            || (
                !string.IsNullOrWhiteSpace(_profileFolderName)
                && _profileFolderName.Length >= 3
                && text.Contains(_profileFolderName, StringComparison.OrdinalIgnoreCase)
            );
    }

    /// <summary>
    /// Fail-closed final scan before writing any text entry into the report ZIP.
    /// Returns false if any username, profile folder name, machine name, or SID remains.
    /// </summary>
    public bool PassesFinalScan(string text, out string failureReason)
    {
        if (string.IsNullOrEmpty(text))
        {
            failureReason = string.Empty;
            return true;
        }

        if (!string.IsNullOrWhiteSpace(_userName) && _userName.Length >= 3 && ContainsWholeToken(text, _userName))
        {
            failureReason = "username detected after redaction";
            return false;
        }

        if (
            !string.IsNullOrWhiteSpace(_profileFolderName)
            && _profileFolderName.Length >= 3
            && ContainsWholeToken(text, _profileFolderName)
        )
        {
            failureReason = "profile folder name detected after redaction";
            return false;
        }

        if (!string.IsNullOrWhiteSpace(_machineName) && _machineName.Length >= 3 && ContainsWholeToken(text, _machineName))
        {
            failureReason = "machine name detected after redaction";
            return false;
        }

        if (SidRegex.IsMatch(text))
        {
            failureReason = "SID detected after redaction";
            return false;
        }

        failureReason = string.Empty;
        return true;
    }

    private static bool ContainsWholeToken(string text, string identifier)
    {
        var pattern = $@"(?<![A-Za-z0-9]){Regex.Escape(identifier)}(?![A-Za-z0-9])";
        return Regex.IsMatch(text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }
}
