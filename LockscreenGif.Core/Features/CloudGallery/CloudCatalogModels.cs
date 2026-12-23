using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace LockscreenGif.Core.Features.CloudGallery;

public sealed class CloudCatalogManifest
{
    [JsonPropertyName("schemaVersion")]
    public int SchemaVersion { get; set; } = 1;

    [JsonPropertyName("generatedAt")]
    public DateTimeOffset GeneratedAt { get; set; }

    [JsonPropertyName("minAppVersion")]
    public string? MinAppVersion { get; set; }

    [JsonPropertyName("featureEnabled")]
    public bool FeatureEnabled { get; set; } = true;

    [JsonPropertyName("reportUrl")]
    public string? ReportUrl { get; set; }

    [JsonPropertyName("items")]
    public List<CloudCatalogItem> Items { get; set; } = [];
}

public sealed class CloudCatalogItem
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("title")]
    public string Title { get; set; } = string.Empty;

    [JsonPropertyName("author")]
    public string Author { get; set; } = string.Empty;

    [JsonPropertyName("license")]
    public string License { get; set; } = string.Empty;

    [JsonPropertyName("licenseUrl")]
    public string? LicenseUrl { get; set; }

    [JsonPropertyName("sourceUrl")]
    public string? SourceUrl { get; set; }

    [JsonPropertyName("reportUrl")]
    public string? ReportUrl { get; set; }

    [JsonPropertyName("category")]
    public string Category { get; set; } = "General";

    [JsonPropertyName("tags")]
    public List<string> Tags { get; set; } = [];

    [JsonPropertyName("durationSeconds")]
    public double DurationSeconds { get; set; }

    [JsonPropertyName("fps")]
    public double Fps { get; set; }

    [JsonPropertyName("aspect")]
    public string Aspect { get; set; } = string.Empty;

    [JsonPropertyName("added")]
    public DateTimeOffset Added { get; set; }

    [JsonPropertyName("thumbnail")]
    public CloudThumbnail? Thumbnail { get; set; }

    [JsonPropertyName("status")]
    public string? Status { get; set; }

    [JsonPropertyName("availableFrom")]
    public string? AvailableFrom { get; set; }

    [JsonPropertyName("comingSoonNote")]
    public string? ComingSoonNote { get; set; }

    [JsonPropertyName("starter")]
    public bool Starter { get; set; }

    [JsonPropertyName("variants")]
    public List<CloudVariant> Variants { get; set; } = [];
}

public sealed class CloudThumbnail
{
    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;
}

public sealed class CloudVariant
{
    [JsonPropertyName("label")]
    public string Label { get; set; } = string.Empty;

    [JsonPropertyName("width")]
    public int Width { get; set; }

    [JsonPropertyName("height")]
    public int Height { get; set; }

    [JsonPropertyName("format")]
    public string Format { get; set; } = string.Empty;

    [JsonPropertyName("sizeBytes")]
    public long SizeBytes { get; set; }

    [JsonPropertyName("sha256")]
    public string Sha256 { get; set; } = string.Empty;

    [JsonPropertyName("url")]
    public string Url { get; set; } = string.Empty;
}

public sealed class CloudGallerySettings
{
    public bool ShowCloudSection { get; set; } = true;
    public bool ShowComingSoon { get; set; } = true;
    public string? CatalogBaseUrlOverride { get; set; }
    public long MaxCacheBytes { get; set; } = 500L * 1024 * 1024;
}

public enum CloudCatalogLoadStatus
{
    Success,
    OfflineCached,
    UpdateRequired,
    DisabledByKillSwitch,
    Error,
}

public sealed record CloudCatalogLoadResult(
    CloudCatalogLoadStatus Status,
    CloudCatalogManifest? Manifest,
    DateTimeOffset? LastUpdatedUtc,
    string? Message = null
);
