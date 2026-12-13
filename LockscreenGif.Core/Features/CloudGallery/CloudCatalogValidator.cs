using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace LockscreenGif.Core.Features.CloudGallery;

public static partial class CloudCatalogValidator
{
    public const int SupportedSchemaVersion = 1;
    public const long MaxManifestBytes = 2L * 1024 * 1024;
    public const long MaxDownloadBytes = 150L * 1024 * 1024;

    [GeneratedRegex("^[a-z0-9-]{1,64}$", RegexOptions.CultureInvariant)]
    private static partial Regex ItemIdRegex();

    [GeneratedRegex("^[a-fA-F0-9]{64}$", RegexOptions.CultureInvariant)]
    private static partial Regex Sha256Regex();

    public static bool IsValidItemId(string? id) => !string.IsNullOrEmpty(id) && ItemIdRegex().IsMatch(id);

    public static bool IsValidSha256(string? sha256) => !string.IsNullOrEmpty(sha256) && Sha256Regex().IsMatch(sha256);

    public static bool IsAllowedMediaFormat(string? format, out string normalizedExtension)
    {
        normalizedExtension = (format ?? string.Empty).Trim().TrimStart('.').ToLowerInvariant();
        return normalizedExtension is "gif" or "mp4" or "webm" or "mkv";
    }

    public static bool TryValidateUrl(string? rawUrl, string allowedHost, out Uri? validatedUri)
    {
        validatedUri = null;
        if (string.IsNullOrWhiteSpace(rawUrl) || !Uri.TryCreate(rawUrl.Trim(), UriKind.Absolute, out var uri))
        {
            return false;
        }

        if (!string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!string.Equals(uri.Host, allowedHost, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        validatedUri = uri;
        return true;
    }

    public static string BuildSanitizedFileName(string itemId, string sha256, string extension)
    {
        if (!IsValidItemId(itemId))
        {
            throw new ArgumentException($"Invalid cloud item id: '{itemId}'.", nameof(itemId));
        }

        if (!IsValidSha256(sha256))
        {
            throw new ArgumentException("Invalid SHA-256 hex digest.", nameof(sha256));
        }

        var cleanExt = extension.Trim().TrimStart('.').ToLowerInvariant();
        if (cleanExt is not ("gif" or "mp4" or "webm" or "mkv" or "webp" or "jpg" or "jpeg" or "png"))
        {
            throw new ArgumentException($"Unsupported file extension: '{extension}'.", nameof(extension));
        }

        return $"{itemId}-{sha256[..8].ToLowerInvariant()}.{cleanExt}";
    }

    public static string ComputeSha256Hex(string filePath)
    {
        using var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read);
        var hash = SHA256.HashData(stream);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }

    public static bool HasValidMediaSignature(string filePath, string expectedFormat)
    {
        if (!File.Exists(filePath))
        {
            return false;
        }

        Span<byte> header = stackalloc byte[12];
        int read;
        using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            read = fs.Read(header);
        }

        if (read < 4)
        {
            return false;
        }

        var fmt = expectedFormat.Trim().TrimStart('.').ToLowerInvariant();
        return fmt switch
        {
            "gif" => read >= 6 && (Encoding.ASCII.GetString(header[..6]) is "GIF87a" or "GIF89a"),
            "mp4" => read >= 8 && Encoding.ASCII.GetString(header.Slice(4, 4)) == "ftyp",
            "webm" or "mkv" => header[0] == 0x1A && header[1] == 0x45 && header[2] == 0xDF && header[3] == 0xA3,
            _ => false,
        };
    }

    public static bool HasValidThumbnailSignature(string filePath)
    {
        if (!File.Exists(filePath))
        {
            return false;
        }

        Span<byte> header = stackalloc byte[12];
        int read;
        using (var fs = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
        {
            read = fs.Read(header);
        }

        if (read < 4)
        {
            return false;
        }

        // JPEG: FF D8 FF
        if (header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF)
        {
            return true;
        }
        // PNG: 89 50 4E 47
        if (header[0] == 0x89 && header[1] == 0x50 && header[2] == 0x4E && header[3] == 0x47)
        {
            return true;
        }
        // WEBP: RIFF....WEBP
        if (read >= 12 && Encoding.ASCII.GetString(header[..4]) == "RIFF" && Encoding.ASCII.GetString(header.Slice(8, 4)) == "WEBP")
        {
            return true;
        }
        // GIF: GIF87a / GIF89a
        return read >= 6 && Encoding.ASCII.GetString(header[..6]) is "GIF87a" or "GIF89a";
    }
}
