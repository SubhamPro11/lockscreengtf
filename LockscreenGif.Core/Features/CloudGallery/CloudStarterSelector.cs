namespace LockscreenGif.Core.Features.CloudGallery;

public sealed record StarterSampleCandidate(CloudCatalogItem Item, CloudVariant Variant);

public static class CloudStarterSelector
{
    public const long MaxStarterBytes = 5L * 1024 * 1024;
    public const int DefaultMaxItems = 4;

    public static IReadOnlyList<StarterSampleCandidate> SelectStarterItems(
        CloudCatalogManifest? manifest,
        DateTimeOffset nowUtc,
        int maxItems = DefaultMaxItems
    )
    {
        if (manifest is null || !manifest.FeatureEnabled || manifest.Items.Count == 0 || maxItems <= 0)
        {
            return [];
        }

        var results = new List<StarterSampleCandidate>();
        foreach (var item in manifest.Items)
        {
            if (!item.Starter)
            {
                continue;
            }
            if (string.IsNullOrWhiteSpace(item.Author) || string.IsNullOrWhiteSpace(item.License))
            {
                continue;
            }
            if (!CloudCatalogAvailability.Evaluate(item, nowUtc).IsAvailable)
            {
                continue;
            }

            var variant = item
                .Variants.Where(v =>
                    v.SizeBytes > 0 && v.SizeBytes <= MaxStarterBytes && CloudCatalogValidator.IsAllowedMediaFormat(v.Format, out _)
                )
                .OrderBy(v => v.SizeBytes)
                .FirstOrDefault();

            if (variant is null)
            {
                continue;
            }

            results.Add(new StarterSampleCandidate(item, variant));
            if (results.Count >= maxItems)
            {
                break;
            }
        }

        return results;
    }

    public static bool ShouldShowStarterButton(CloudCatalogManifest? cachedManifest, DateTimeOffset nowUtc, bool isOnline) =>
        isOnline && SelectStarterItems(cachedManifest, nowUtc).Count > 0;
}
