using System;
using System.Globalization;

namespace LockscreenGif.Core.Features.CloudGallery;

public enum CloudItemState
{
    Available,
    ComingSoon,
    Hidden,
}

public enum CloudComingSoonReason
{
    None,
    Flagged,
    DateNotReached,
    NoFiles,
    NotFoundOnServer,
}

public readonly record struct CloudItemAvailability(
    CloudItemState State,
    CloudComingSoonReason Reason = CloudComingSoonReason.None,
    DateTimeOffset? AvailableFromUtc = null
)
{
    public bool IsAvailable => State == CloudItemState.Available;
    public bool IsComingSoon => State == CloudItemState.ComingSoon;
    public bool IsHidden => State == CloudItemState.Hidden;
}

public sealed record CloudProbeResult(bool IsAvailable, bool IsNotFoundOnServer, CloudGalleryErrorKind? ErrorKind = null);

public static class CloudCatalogAvailability
{
    public const int MaxComingSoonNoteLength = 80;

    public static string NormalizeStatus(string? rawStatus)
    {
        if (string.IsNullOrWhiteSpace(rawStatus))
        {
            return "available";
        }

        var normalized = rawStatus.Trim().ToLowerInvariant();
        return normalized is "coming_soon" or "hidden" or "available" ? normalized : "available";
    }

    public static DateTimeOffset? TryParseAvailableFrom(string? rawDate)
    {
        if (string.IsNullOrWhiteSpace(rawDate))
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            rawDate.Trim(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed
        )
            ? parsed
            : null;
    }

    public static string? SanitizeComingSoonNote(string? note)
    {
        if (string.IsNullOrWhiteSpace(note))
        {
            return null;
        }

        var trimmed = note.Trim();
        return trimmed.Length <= MaxComingSoonNoteLength ? trimmed : trimmed[..MaxComingSoonNoteLength];
    }

    /// <summary>
    /// Pure availability evaluator for a catalog item.
    /// </summary>
    public static CloudItemAvailability Evaluate(CloudCatalogItem item, DateTimeOffset nowUtc, bool isNotFoundOnServer = false)
    {
        var status = NormalizeStatus(item.Status);
        if (status == "hidden")
        {
            return new CloudItemAvailability(CloudItemState.Hidden);
        }

        var availableFrom = TryParseAvailableFrom(item.AvailableFrom);

        if (status == "coming_soon")
        {
            return new CloudItemAvailability(CloudItemState.ComingSoon, CloudComingSoonReason.Flagged, availableFrom);
        }

        if (availableFrom.HasValue && availableFrom.Value > nowUtc)
        {
            return new CloudItemAvailability(CloudItemState.ComingSoon, CloudComingSoonReason.DateNotReached, availableFrom);
        }

        if (item.Variants == null || item.Variants.Count == 0)
        {
            return new CloudItemAvailability(CloudItemState.ComingSoon, CloudComingSoonReason.NoFiles, availableFrom);
        }

        if (isNotFoundOnServer)
        {
            return new CloudItemAvailability(CloudItemState.ComingSoon, CloudComingSoonReason.NotFoundOnServer, availableFrom);
        }

        return new CloudItemAvailability(CloudItemState.Available, CloudComingSoonReason.None, availableFrom);
    }
}
