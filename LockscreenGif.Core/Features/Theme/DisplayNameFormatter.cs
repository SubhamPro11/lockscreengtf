using System.Globalization;
using System.Text;

namespace LockscreenGif.Core.Features.Theme;

public static class DisplayNameFormatter
{
    private static readonly HashSet<string> SiteSuffixTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "moewalls",
        "com",
        "net",
        "org",
        "io",
    };

    public static string FormatTitle(string? fileNameOrPath)
    {
        if (string.IsNullOrWhiteSpace(fileNameOrPath))
        {
            return string.Empty;
        }

        var name = Path.GetFileName(fileNameOrPath.Trim());
        var stem = Path.GetFileNameWithoutExtension(name);
        if (string.IsNullOrWhiteSpace(stem))
        {
            stem = name;
        }

        // Preserve names that already have spaces or mixed case (e.g. "Video Project 7.mp4")
        var hasSpaces = stem.Contains(' ');
        var hasUpper = stem.Any(char.IsUpper);
        var hasLower = stem.Any(char.IsLower);
        if (hasSpaces || (hasUpper && hasLower))
        {
            return CollapseSpaces(stem);
        }

        var separatorCount = stem.Count(c => c == '-' || c == '_');
        if (separatorCount < 2)
        {
            return stem;
        }

        var normalized = stem.Replace('-', ' ').Replace('_', ' ');
        var tokens = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries).ToList();

        // Strip trailing site tokens like "... moewalls com"
        while (tokens.Count > 1 && SiteSuffixTokens.Contains(tokens[^1]))
        {
            tokens.RemoveAt(tokens.Count - 1);
        }

        for (var i = 0; i < tokens.Count; i++)
        {
            tokens[i] = CapitalizeFirstLetter(tokens[i]);
        }

        return string.Join(' ', tokens);
    }

    private static string CapitalizeFirstLetter(string word)
    {
        if (string.IsNullOrEmpty(word))
        {
            return word;
        }

        var enumerator = StringInfo.GetTextElementEnumerator(word);
        if (!enumerator.MoveNext())
        {
            return word;
        }

        var first = enumerator.GetTextElement();
        var rest = word[first.Length..];
        return first.ToUpperInvariant() + rest;
    }

    private static string CollapseSpaces(string input)
    {
        var sb = new StringBuilder(input.Length);
        var prevSpace = false;
        foreach (var ch in input.Trim())
        {
            if (char.IsWhiteSpace(ch))
            {
                if (!prevSpace)
                {
                    sb.Append(' ');
                    prevSpace = true;
                }
            }
            else
            {
                sb.Append(ch);
                prevSpace = false;
            }
        }
        return sb.ToString();
    }
}
