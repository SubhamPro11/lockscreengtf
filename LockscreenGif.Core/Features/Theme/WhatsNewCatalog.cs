using System.Text.Json;

namespace LockscreenGif.Core.Features.Theme;

public sealed record WhatsNewItem(string Title, string Text);

public sealed record WhatsNewRelease(string Version, string Date, IReadOnlyList<WhatsNewItem> Items);

public static class WhatsNewCatalog
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNameCaseInsensitive = true };

    public static WhatsNewRelease? Parse(string json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        return JsonSerializer.Deserialize<WhatsNewRelease>(json, JsonOptions);
    }

    public static bool ContainsRawMarkup(string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        if (text.Contains("**", StringComparison.Ordinal) || text.Contains('`'))
        {
            return true;
        }

        foreach (var line in text.Split('\n'))
        {
            if (line.TrimStart().StartsWith('#'))
            {
                return true;
            }
        }

        return false;
    }
}
