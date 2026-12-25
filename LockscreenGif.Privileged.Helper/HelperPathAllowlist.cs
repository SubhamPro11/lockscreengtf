namespace LockscreenGif.Privileged.Helper;

internal static class HelperPathAllowlist
{
    public static string ValidateGrantPath(string? path, IReadOnlyList<string> allowedRoots)
    {
        if (string.IsNullOrWhiteSpace(path) || path.Length > 4096 || !Path.IsPathFullyQualified(path))
        {
            throw new InvalidDataException("Invalid path.");
        }

        var full = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        foreach (var root in allowedRoots)
        {
            if (string.IsNullOrWhiteSpace(root))
            {
                continue;
            }

            var normalizedRoot = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (
                full.Equals(normalizedRoot, StringComparison.OrdinalIgnoreCase)
                || full.StartsWith(normalizedRoot + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
            )
            {
                return full;
            }
        }

        throw new UnauthorizedAccessException("Path is outside the helper allowlist.");
    }
}
