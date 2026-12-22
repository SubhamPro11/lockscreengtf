using System.Diagnostics;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using LockscreenGif.Core.Features.CloudGallery;
using LockscreenGif.Core.Features.Theme;
using LockscreenGif.Features.DesktopWallpaper.Models;
using LockscreenGif.Features.DesktopWallpaper.Services.Media;
using LockscreenGif.Features.DesktopWallpaper.Services.Performance;

static void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException($"Vector assertion failed: {message}");
    }
}

static string FindRepoRoot()
{
    var dir = new DirectoryInfo(AppContext.BaseDirectory);
    while (dir is not null)
    {
        if (Directory.Exists(Path.Combine(dir.FullName, "testvectors")))
        {
            return dir.FullName;
        }
        dir = dir.Parent;
    }
    throw new DirectoryNotFoundException("Could not locate testvectors directory.");
}

static JsonDocument LoadVector(string repoRoot, string fileName) =>
    JsonDocument.Parse(File.ReadAllText(Path.Combine(repoRoot, "testvectors", fileName)));

var repoRoot = FindRepoRoot();
var tempDir = Path.Combine(Path.GetTempPath(), $"lsg-vectors-{Process.GetCurrentProcess().Id}");
Directory.CreateDirectory(tempDir);

try
{
    // 1. SHA-256 and signatures
    using (var doc = LoadVector(repoRoot, "sha256-and-signature.json"))
    {
        foreach (var c in doc.RootElement.GetProperty("sha256").EnumerateArray())
        {
            var bytes = Convert.FromHexString(c.GetProperty("dataHex").GetString()!);
            var actual = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            Assert(actual == c.GetProperty("expectedSha256").GetString(), $"sha256 {c.GetProperty("name")}");
        }

        foreach (var c in doc.RootElement.GetProperty("mediaSignatures").EnumerateArray())
        {
            var file = Path.Combine(tempDir, "media.bin");
            File.WriteAllBytes(file, Convert.FromHexString(c.GetProperty("headerHex").GetString()!));
            var actual = CloudCatalogValidator.HasValidMediaSignature(file, c.GetProperty("format").GetString()!);
            Assert(actual == c.GetProperty("expected").GetBoolean(), $"media sig {c.GetProperty("format")}");
        }

        foreach (var c in doc.RootElement.GetProperty("thumbnailSignatures").EnumerateArray())
        {
            var file = Path.Combine(tempDir, "thumb.bin");
            File.WriteAllBytes(file, Convert.FromHexString(c.GetProperty("headerHex").GetString()!));
            var actual = CloudCatalogValidator.HasValidThumbnailSignature(file);
            Assert(actual == c.GetProperty("expected").GetBoolean(), $"thumb sig {c.GetProperty("name")}");
        }
    }

    // 2. Catalog validation
    using (var doc = LoadVector(repoRoot, "catalog-validation.json"))
    {
        foreach (var c in doc.RootElement.GetProperty("itemIds").EnumerateArray())
        {
            Assert(
                CloudCatalogValidator.IsValidItemId(c.GetProperty("id").GetString()) == c.GetProperty("expected").GetBoolean(),
                $"itemId {c.GetProperty("id")}"
            );
        }

        foreach (var c in doc.RootElement.GetProperty("sha256").EnumerateArray())
        {
            Assert(
                CloudCatalogValidator.IsValidSha256(c.GetProperty("value").GetString()) == c.GetProperty("expected").GetBoolean(),
                "sha256 format"
            );
        }

        foreach (var c in doc.RootElement.GetProperty("formats").EnumerateArray())
        {
            var ok = CloudCatalogValidator.IsAllowedMediaFormat(c.GetProperty("format").GetString(), out var norm);
            Assert(ok == c.GetProperty("expectedAllowed").GetBoolean(), $"format allowed {c.GetProperty("format")}");
            Assert(norm == c.GetProperty("expectedNormalized").GetString(), $"format norm {c.GetProperty("format")}");
        }

        foreach (var c in doc.RootElement.GetProperty("urls").EnumerateArray())
        {
            var ok = CloudCatalogValidator.TryValidateUrl(
                c.GetProperty("url").GetString(),
                c.GetProperty("allowedHost").GetString()!,
                out _
            );
            Assert(ok == c.GetProperty("expected").GetBoolean(), $"url {c.GetProperty("url")}");
        }

        foreach (var c in doc.RootElement.GetProperty("sanitizedFileNames").EnumerateArray())
        {
            var actual = CloudCatalogValidator.BuildSanitizedFileName(
                c.GetProperty("itemId").GetString()!,
                c.GetProperty("sha256").GetString()!,
                c.GetProperty("extension").GetString()!
            );
            Assert(actual == c.GetProperty("expected").GetString(), "sanitizedFileName");
        }
    }

    // 3. Availability policy
    using (var doc = LoadVector(repoRoot, "availability-policy.json"))
    {
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            var hasVariants = c.GetProperty("hasVariants").GetBoolean();
            var item = new CloudCatalogItem
            {
                Id = "test-item",
                Title = "Test",
                Category = "nature",
                Status = c.GetProperty("status").GetString(),
                AvailableFrom =
                    c.GetProperty("availableFrom").ValueKind == JsonValueKind.Null ? null : c.GetProperty("availableFrom").GetString(),
                Variants = hasVariants
                    ?
                    [
                        new CloudVariant
                        {
                            Label = "1080p",
                            Format = "mp4",
                            Url = "https://cdn.example.com/a.mp4",
                            Sha256 = new string('a', 64),
                            SizeBytes = 1024,
                        },
                    ]
                    : [],
            };
            var nowUtc = DateTimeOffset.Parse(c.GetProperty("nowUtc").GetString()!, CultureInfo.InvariantCulture);
            var actual = CloudCatalogAvailability.Evaluate(item, nowUtc, c.GetProperty("isNotFoundOnServer").GetBoolean());
            Assert(actual.State.ToString() == c.GetProperty("expectedState").GetString(), $"state {c.GetProperty("name")}");
            Assert(actual.Reason.ToString() == c.GetProperty("expectedReason").GetString(), $"reason {c.GetProperty("name")}");
        }
    }

    // 4. Display name formatter
    using (var doc = LoadVector(repoRoot, "display-name.json"))
    {
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            var actual = DisplayNameFormatter.FormatTitle(c.GetProperty("input").GetString());
            Assert(actual == c.GetProperty("expected").GetString(), $"displayName {c.GetProperty("input")}");
        }
    }

    // 5. Optimizer target math
    using (var doc = LoadVector(repoRoot, "optimizer-target.json"))
    {
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            var fit = Enum.Parse<WallpaperFitMode>(c.GetProperty("fitMode").GetString()!);
            var target = VideoOptimizerCalculator.ComputeTarget(
                c.GetProperty("sourceWidth").GetUInt32(),
                c.GetProperty("sourceHeight").GetUInt32(),
                c.GetProperty("fpsNumerator").GetUInt32(),
                c.GetProperty("fpsDenominator").GetUInt32(),
                c.GetProperty("sourceBitrateBps").GetUInt32(),
                c.GetProperty("monitorWidth").GetUInt32(),
                c.GetProperty("monitorHeight").GetUInt32(),
                c.GetProperty("monitorRefreshHz").GetDouble(),
                c.GetProperty("preset").GetString()!,
                fit
            );
            Assert(target.Width == c.GetProperty("expectedWidth").GetUInt32(), $"opt width {c.GetProperty("name")}");
            Assert(target.Height == c.GetProperty("expectedHeight").GetUInt32(), $"opt height {c.GetProperty("name")}");
            Assert(target.FpsNumerator == c.GetProperty("expectedFpsNum").GetUInt32(), $"opt fpsNum {c.GetProperty("name")}");
            Assert(target.FpsDenominator == c.GetProperty("expectedFpsDen").GetUInt32(), $"opt fpsDen {c.GetProperty("name")}");
            Assert(target.BitrateBps == c.GetProperty("expectedBitrateBps").GetUInt32(), $"opt bitrate {c.GetProperty("name")}");
        }
    }

    // 6. Idle threshold math
    using (var doc = LoadVector(repoRoot, "idle-threshold.json"))
    {
        foreach (var c in doc.RootElement.GetProperty("cases").EnumerateArray())
        {
            var mode = Enum.Parse<AwayPauseMode>(c.GetProperty("mode").GetString()!);
            var actual = AwayIdleThresholdCalculator.ComputeThreshold(
                mode,
                c.GetProperty("customMinutes").GetInt32(),
                c.GetProperty("displayTimeoutSeconds").GetUInt32(),
                c.GetProperty("sleepTimeoutSeconds").GetUInt32()
            );
            var expectedProp = c.GetProperty("expectedSeconds");
            long? expectedSecs = expectedProp.ValueKind == JsonValueKind.Null ? null : expectedProp.GetInt64();
            Assert((actual.HasValue ? (long?)actual.Value.TotalSeconds : null) == expectedSecs, $"idle {mode}");
        }
    }

    Console.WriteLine("PASS: TestVectors.Tests (all 6 shared vector suites matched C#)");
}
finally
{
    try
    {
        Directory.Delete(tempDir, recursive: true);
    }
    catch { }
}
