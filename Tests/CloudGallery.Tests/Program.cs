using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using LockscreenGif.Core.Features.CloudGallery;

var testsRun = 0;

void Assert(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException($"FAIL: {message}");
    }
}

async Task RunTestAsync(string name, Func<Task> body)
{
    await body();
    testsRun++;
    Console.WriteLine($"PASS {name}");
}

static string Sha256Hex(byte[] data) => Convert.ToHexString(SHA256.HashData(data)).ToLowerInvariant();

static byte[] MakeValidGif(int totalBytes = 64)
{
    var bytes = new byte[totalBytes];
    Encoding.ASCII.GetBytes("GIF89a").CopyTo(bytes, 0);
    return bytes;
}

static string BuildManifestJson(
    int schemaVersion = 1,
    bool featureEnabled = true,
    string id = "aurora-loop",
    string format = "gif",
    long sizeBytes = 64,
    string? sha256 = null,
    string url = "https://cdn.example.test/files/aurora.gif"
)
{
    sha256 ??= new string('a', 64);
    return $$"""
        {
          "schemaVersion": {{schemaVersion}},
          "generatedAt": "2026-12-13T00:00:00Z",
          "featureEnabled": {{(featureEnabled ? "true" : "false")}},
          "unknownTopField": "ignored",
          "items": [
            {
              "id": "{{id}}",
              "title": "Aurora Loop",
              "author": "Tester",
              "license": "CC0-1.0",
              "category": "Nature",
              "tags": ["aurora"],
              "durationSeconds": 6.0,
              "fps": 30,
              "aspect": "9:16",
              "added": "2026-12-13T00:00:00Z",
              "unknownItemField": 42,
              "variants": [
                {
                  "label": "1080p",
                  "width": 1080,
                  "height": 1920,
                  "format": "{{format}}",
                  "sizeBytes": {{sizeBytes}},
                  "sha256": "{{sha256}}",
                  "url": "{{url}}"
                }
              ]
            }
          ]
        }
        """;
}

// 1. Valid manifest, unknown fields ignored, User-Agent check, ETag 304, and offline fallback
await RunTestAsync(
    "Manifest valid, unknown fields ignored, User-Agent sent, ETag 304 and offline fallback work",
    async () =>
    {
        var cacheDir = Path.Combine(Path.GetTempPath(), $"lg-cloud-1-{Guid.NewGuid():N}");
        try
        {
            var gif = MakeValidGif(64);
            var json = BuildManifestJson(sizeBytes: gif.Length, sha256: Sha256Hex(gif));
            var callCount = 0;

            var handler = new FakeHttpHandler(req =>
            {
                Assert(req.Headers.UserAgent.ToString() == "LockscreenGif/4.27.1", $"Unexpected User-Agent: {req.Headers.UserAgent}");
                callCount++;
                if (callCount == 1)
                {
                    var resp = new HttpResponseMessage(HttpStatusCode.OK)
                    {
                        Content = new StringContent(json, Encoding.UTF8, "application/json"),
                    };
                    resp.Headers.ETag = new EntityTagHeaderValue("\"v1\"");
                    return resp;
                }
                if (callCount == 2)
                {
                    Assert(req.Headers.IfNoneMatch.ToString().Contains("\"v1\""), "Expected If-None-Match ETag header");
                    return new HttpResponseMessage(HttpStatusCode.NotModified);
                }
                throw new HttpRequestException("Offline");
            });

            using var src = new HttpCloudCatalogSource(
                "4.27.1",
                "https://cdn.example.test",
                cacheDir,
                handler: handler,
                retryBaseDelay: TimeSpan.Zero
            );
            var r1 = await src.GetCatalogAsync();
            Assert(r1.Status == CloudCatalogLoadStatus.Success && r1.Manifest!.Items.Count == 1, "Initial fetch failed");

            var r2 = await src.GetCatalogAsync();
            Assert(r2.Status == CloudCatalogLoadStatus.Success && r2.Manifest!.Items.Count == 1, "ETag 304 failed");

            var r3 = await src.GetCatalogAsync();
            Assert(r3.Status == CloudCatalogLoadStatus.OfflineCached && r3.LastUpdatedUtc.HasValue, "Offline fallback failed");
        }
        finally
        {
            if (Directory.Exists(cacheDir))
            {
                Directory.Delete(cacheDir, recursive: true);
            }
        }
    }
);

// 2. Newer schemaVersion, kill switch, corrupt JSON, oversize manifest
await RunTestAsync(
    "Handles newer schemaVersion, kill switch, corrupt JSON, and >2MB manifest",
    async () =>
    {
        var cacheDir = Path.Combine(Path.GetTempPath(), $"lg-cloud-2-{Guid.NewGuid():N}");
        try
        {
            string body = BuildManifestJson(schemaVersion: 2);
            var handler = new FakeHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(body) });
            using var src = new HttpCloudCatalogSource(
                "4.27.1",
                "https://cdn.example.test",
                cacheDir,
                handler: handler,
                retryBaseDelay: TimeSpan.Zero
            );

            var rNewer = await src.GetCatalogAsync(forceRefresh: true);
            Assert(rNewer.Status == CloudCatalogLoadStatus.UpdateRequired && rNewer.Message!.Contains("Update"), "Expected UpdateRequired");

            body = BuildManifestJson(featureEnabled: false);
            var rKill = await src.GetCatalogAsync(forceRefresh: true);
            Assert(rKill.Status == CloudCatalogLoadStatus.DisabledByKillSwitch, "Expected DisabledByKillSwitch");

            body = "{ corrupt json !!!";
            var rCorrupt = await src.GetCatalogAsync(forceRefresh: true);
            Assert(rCorrupt.Status == CloudCatalogLoadStatus.Error, "Expected Error on corrupt JSON");

            body = new string(' ', (int)CloudCatalogValidator.MaxManifestBytes + 1024);
            var rBig = await src.GetCatalogAsync(forceRefresh: true);
            Assert(rBig.Status == CloudCatalogLoadStatus.Error, "Expected Error on >2MB manifest");
        }
        finally
        {
            if (Directory.Exists(cacheDir))
            {
                Directory.Delete(cacheDir, recursive: true);
            }
        }
    }
);

// 3. ID/URL validation and host-allowlist redirect handling
await RunTestAsync(
    "Filters bad IDs/URLs and enforces host allowlist on redirects",
    async () =>
    {
        var cacheDir = Path.Combine(Path.GetTempPath(), $"lg-cloud-3-{Guid.NewGuid():N}");
        try
        {
            Assert(!CloudCatalogValidator.IsValidItemId("../evil"), "Path traversal id must fail");
            Assert(CloudCatalogValidator.IsValidItemId("neon-rain-01"), "Valid id should pass");
            Assert(
                !CloudCatalogValidator.TryValidateUrl("http://cdn.example.test/a.gif", "cdn.example.test", out _),
                "HTTP must be rejected"
            );
            Assert(
                !CloudCatalogValidator.TryValidateUrl("https://evil.test/a.gif", "cdn.example.test", out _),
                "Foreign host must be rejected"
            );

            var gif = MakeValidGif(64);
            var hash = Sha256Hex(gif);
            var json = BuildManifestJson(sizeBytes: gif.Length, sha256: hash, url: "https://cdn.example.test/redirect-same");

            var handler = new FakeHttpHandler(req =>
            {
                if (req.RequestUri!.AbsolutePath == "/catalog.json")
                {
                    return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
                }
                if (req.RequestUri.AbsolutePath == "/redirect-same")
                {
                    var redir = new HttpResponseMessage(HttpStatusCode.Found);
                    redir.Headers.Location = new Uri("https://cdn.example.test/files/aurora.gif");
                    return redir;
                }
                if (req.RequestUri.AbsolutePath == "/redirect-evil")
                {
                    var redir = new HttpResponseMessage(HttpStatusCode.Found);
                    redir.Headers.Location = new Uri("https://evil.test/aurora.gif");
                    return redir;
                }
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(gif) };
            });

            using var src = new HttpCloudCatalogSource(
                "4.27.1",
                "https://cdn.example.test",
                cacheDir,
                handler: handler,
                retryBaseDelay: TimeSpan.Zero
            );
            var cat = await src.GetCatalogAsync();
            var item = cat.Manifest!.Items[0];
            var path = await src.DownloadVariantAsync(item, item.Variants[0]);
            Assert(File.Exists(path) && Path.GetFileName(path) == $"aurora-loop-{hash[..8]}.gif", "Same-host redirect download failed");

            item.Variants[0].Url = "https://cdn.example.test/redirect-evil";
            await src.DeleteDownloadAsync(item, item.Variants[0]);
            var blocked = false;
            try
            {
                await src.DownloadVariantAsync(item, item.Variants[0]);
            }
            catch (Exception ex) when (ex is CloudGalleryException or InvalidDataException)
            {
                blocked = true;
            }
            Assert(blocked, "Foreign-host redirect must be blocked");
        }
        finally
        {
            if (Directory.Exists(cacheDir))
            {
                Directory.Delete(cacheDir, recursive: true);
            }
        }
    }
);

// 4. Hash mismatch, wrong signature, oversize download, cancel cleanup, Range resume, and LRU eviction
await RunTestAsync(
    "Rejects bad hash/signature/oversize, cleans up on cancel, supports Range resume and LRU cleanup",
    async () =>
    {
        var cacheDir = Path.Combine(Path.GetTempPath(), $"lg-cloud-4-{Guid.NewGuid():N}");
        try
        {
            var gif = MakeValidGif(100);
            var goodHash = Sha256Hex(gif);
            var exeBytes = new byte[100];
            Encoding.ASCII.GetBytes("MZ\x90\x00").CopyTo(exeBytes, 0);
            var exeHash = Sha256Hex(exeBytes);

            byte[] currentPayload = gif;
            var handler = new FakeHttpHandler(req =>
            {
                if (req.Headers.Range?.Ranges.FirstOrDefault()?.From is long start && start > 0 && start < currentPayload.Length)
                {
                    var slice = currentPayload[(int)start..];
                    var resp = new HttpResponseMessage(HttpStatusCode.PartialContent) { Content = new ByteArrayContent(slice) };
                    resp.Content.Headers.ContentLength = slice.Length;
                    return resp;
                }
                var full = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(currentPayload) };
                full.Content.Headers.ContentLength = currentPayload.Length;
                return full;
            });

            // Max cache 150 bytes so 2nd 100-byte download evicts the 1st!
            using var src = new HttpCloudCatalogSource(
                "4.27.1",
                "https://cdn.example.test",
                cacheDir,
                maxCacheBytes: 150,
                handler: handler,
                retryBaseDelay: TimeSpan.Zero
            );
            var item = new CloudCatalogItem
            {
                Id = "test-item",
                Title = "Test Item",
                Author = "Test",
                License = "CC0-1.0",
            };

            // Hash mismatch
            var badHashVariant = new CloudVariant
            {
                Format = "gif",
                SizeBytes = 100,
                Sha256 = new string('b', 64),
                Url = "https://cdn.example.test/a.gif",
            };
            var threw = false;
            item.Variants = [badHashVariant];
            try
            {
                await src.DownloadVariantAsync(item, badHashVariant);
            }
            catch (CloudGalleryException ex) when (ex.ErrorKind == CloudGalleryErrorKind.Damaged)
            {
                threw = true;
            }
            Assert(threw && Directory.GetFiles(Path.Combine(cacheDir, "downloads")).Length == 0, "Hash mismatch must delete .part");

            // Wrong signature (MZ masquerading as .gif)
            currentPayload = exeBytes;
            var badSigVariant = new CloudVariant
            {
                Format = "gif",
                SizeBytes = 100,
                Sha256 = exeHash,
                Url = "https://cdn.example.test/fake.gif",
            };
            threw = false;
            item.Variants = [badSigVariant];
            try
            {
                await src.DownloadVariantAsync(item, badSigVariant);
            }
            catch (CloudGalleryException ex) when (ex.ErrorKind == CloudGalleryErrorKind.Damaged)
            {
                threw = true;
            }
            Assert(threw && Directory.GetFiles(Path.Combine(cacheDir, "downloads")).Length == 0, "Wrong signature must delete .part");

            // Oversize (> 150 MB)
            var hugeVariant = new CloudVariant
            {
                Format = "mp4",
                SizeBytes = CloudCatalogValidator.MaxDownloadBytes + 1,
                Sha256 = goodHash,
                Url = "https://cdn.example.test/huge.mp4",
            };
            threw = false;
            item.Variants = [hugeVariant];
            try
            {
                await src.DownloadVariantAsync(item, hugeVariant);
            }
            catch (CloudGalleryException ex) when (ex.ErrorKind == CloudGalleryErrorKind.Damaged)
            {
                threw = true;
            }
            Assert(threw, "Oversize download must fail");

            // Cancel cleanup
            currentPayload = gif;
            using var cts = new CancellationTokenSource();
            cts.Cancel();
            var goodVariant = new CloudVariant
            {
                Format = "gif",
                SizeBytes = 100,
                Sha256 = goodHash,
                Url = "https://cdn.example.test/good.gif",
            };
            item.Variants = [goodVariant];
            var cancelled = false;
            try
            {
                await src.DownloadVariantAsync(item, goodVariant, cancellationToken: cts.Token);
            }
            catch (OperationCanceledException)
            {
                cancelled = true;
            }
            Assert(cancelled && Directory.GetFiles(Path.Combine(cacheDir, "downloads")).Length == 0, "Cancel must delete .part");

            // Range resume: pre-seed 40 bytes of .part
            var downloadsDir = Path.Combine(cacheDir, "downloads");
            Directory.CreateDirectory(downloadsDir);
            var partFile = Path.Combine(downloadsDir, $"test-item-{goodHash[..8]}.gif.part");
            File.WriteAllBytes(partFile, gif[..40]);
            var p1 = await src.DownloadVariantAsync(item, goodVariant);
            Assert(File.Exists(p1) && new FileInfo(p1).Length == 100, "Range resume failed");
            File.SetLastAccessTimeUtc(p1, DateTime.UtcNow.AddMinutes(-10));

            // LRU eviction: download a second 100-byte item; total 200 > 150 so p1 should be evicted
            var gif2 = MakeValidGif(100);
            gif2[10] = 99;
            currentPayload = gif2;
            var item2 = new CloudCatalogItem { Id = "test-item-2" };
            var v2 = new CloudVariant
            {
                Format = "gif",
                SizeBytes = 100,
                Sha256 = Sha256Hex(gif2),
                Url = "https://cdn.example.test/good2.gif",
            };
            item2.Variants = [v2];
            var p2 = await src.DownloadVariantAsync(item2, v2);
            Assert(File.Exists(p2) && !File.Exists(p1), "LRU should have evicted older cached download");
        }
        finally
        {
            if (Directory.Exists(cacheDir))
            {
                Directory.Delete(cacheDir, recursive: true);
            }
        }
    }
);

// 5. CloudSettingsStore round-trip
await RunTestAsync(
    "CloudSettingsStore saves and reloads settings atomically",
    () =>
    {
        var tempDir = Path.Combine(Path.GetTempPath(), $"lg-cloud-cfg-{Guid.NewGuid():N}");
        try
        {
            var store = new CloudSettingsStore(Path.Combine(tempDir, "cloud-settings.json"));
            store.Save(new CloudGallerySettings { ShowCloudSection = false, CatalogBaseUrlOverride = "https://custom.example.test" });
            var loaded = store.Load();
            Assert(
                !loaded.ShowCloudSection && loaded.CatalogBaseUrlOverride == "https://custom.example.test",
                "CloudSettingsStore round-trip failed"
            );
            return Task.CompletedTask;
        }
        finally
        {
            if (Directory.Exists(tempDir))
            {
                Directory.Delete(tempDir, recursive: true);
            }
        }
    }
);

// 6. Availability evaluator rules
await RunTestAsync(
    "Availability evaluator handles status, dates, variants, hidden, and NotFoundOnServer",
    () =>
    {
        var now = new DateTimeOffset(2026, 12, 14, 12, 0, 0, TimeSpan.Zero);
        var variant = new CloudVariant
        {
            Format = "gif",
            SizeBytes = 64,
            Sha256 = new string('a', 64),
            Url = "https://cdn.example.test/a.gif",
        };

        var avail = CloudCatalogAvailability.Evaluate(
            new CloudCatalogItem
            {
                Id = "a",
                Title = "A",
                Variants = [variant],
            },
            now
        );
        Assert(avail.IsAvailable && avail.Reason == CloudComingSoonReason.None, "Default item with variant should be Available");

        var flagged = CloudCatalogAvailability.Evaluate(
            new CloudCatalogItem
            {
                Id = "b",
                Title = "B",
                Status = "coming_soon",
            },
            now
        );
        Assert(flagged.IsComingSoon && flagged.Reason == CloudComingSoonReason.Flagged, "coming_soon status must map to Flagged");

        var future = CloudCatalogAvailability.Evaluate(
            new CloudCatalogItem
            {
                Id = "c",
                Title = "C",
                AvailableFrom = "2027-01-01T00:00:00Z",
                Variants = [variant],
            },
            now
        );
        Assert(
            future.IsComingSoon && future.Reason == CloudComingSoonReason.DateNotReached,
            "Future availableFrom must map to DateNotReached"
        );

        var past = CloudCatalogAvailability.Evaluate(
            new CloudCatalogItem
            {
                Id = "d",
                Title = "D",
                AvailableFrom = "2026-01-01T00:00:00Z",
                Variants = [variant],
            },
            now
        );
        Assert(past.IsAvailable, "Past availableFrom with variant must be Available");

        var invalidDate = CloudCatalogAvailability.Evaluate(
            new CloudCatalogItem
            {
                Id = "e",
                Title = "E",
                AvailableFrom = "not-a-date",
                Variants = [variant],
            },
            now
        );
        Assert(invalidDate.IsAvailable, "Invalid availableFrom must fall back to status");

        var noFiles = CloudCatalogAvailability.Evaluate(
            new CloudCatalogItem
            {
                Id = "f",
                Title = "F",
                Status = "available",
            },
            now
        );
        Assert(noFiles.IsComingSoon && noFiles.Reason == CloudComingSoonReason.NoFiles, "Available with 0 variants must map to NoFiles");

        var notFound = CloudCatalogAvailability.Evaluate(
            new CloudCatalogItem
            {
                Id = "g",
                Title = "G",
                Variants = [variant],
            },
            now,
            isNotFoundOnServer: true
        );
        Assert(
            notFound.IsComingSoon && notFound.Reason == CloudComingSoonReason.NotFoundOnServer,
            "NotFoundOnServer flag must map to NotFoundOnServer"
        );

        var hidden = CloudCatalogAvailability.Evaluate(
            new CloudCatalogItem
            {
                Id = "h",
                Title = "H",
                Status = "hidden",
                Variants = [variant],
            },
            now
        );
        Assert(hidden.IsHidden, "Hidden status must map to Hidden");

        var longNote = new string('x', 120);
        Assert(CloudCatalogAvailability.SanitizeComingSoonNote(longNote)!.Length == 80, "comingSoonNote must clamp to 80 chars");
        return Task.CompletedTask;
    }
);

// 7. Fixture catalog-coming-soon.json, invalid variants hidden + logged, hidden local download still usable
await RunTestAsync(
    "Fixture catalog enforces coming_soon, hides invalid-variant items with warnings, and keeps hidden local copy usable",
    async () =>
    {
        var cacheDir = Path.Combine(Path.GetTempPath(), $"lg-cloud-7-{Guid.NewGuid():N}");
        try
        {
            var fixturePath = Path.Combine(AppContext.BaseDirectory, "Fixtures", "catalog-coming-soon.json");
            var fixtureJson = await File.ReadAllTextAsync(fixturePath);
            var warnings = new List<string>();
            var handler = new FakeHttpHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(fixtureJson) });
            var now = new DateTimeOffset(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);

            using var src = new HttpCloudCatalogSource(
                "4.27.1",
                "https://cdn.example.test",
                cacheDir,
                handler: handler,
                retryBaseDelay: TimeSpan.Zero,
                utcNow: () => now,
                warningLogger: warnings.Add
            );

            var res = await src.GetCatalogAsync();
            Assert(res.Status == CloudCatalogLoadStatus.Success && res.Manifest != null, "Fixture load should succeed");
            var ids = res.Manifest!.Items.Select(i => i.Id).ToHashSet();

            Assert(ids.Contains("ocean-waves"), "Available item must be present");
            Assert(ids.Contains("neon-city-soon"), "coming_soon item must be present");
            Assert(ids.Contains("winter-snow-future"), "Future availableFrom item must be present");
            Assert(ids.Contains("no-variants-item"), "Available item with no variants must be kept as ComingSoon");
            Assert(!ids.Contains("invalid-variants-item"), "Declared-but-invalid-variants item must be hidden");
            Assert(!ids.Contains("secret-hidden"), "Hidden item must not be listed");
            Assert(
                warnings.Any(w => w.Contains("invalid-variants-item") && w.Contains("unsupported format")),
                "Invalid variant warning must be logged"
            );

            // Hidden item with a previously downloaded copy stays usable via GetCachedDownloadPath
            var hiddenItem = new CloudCatalogItem { Id = "secret-hidden", Status = "hidden" };
            var hiddenVariant = new CloudVariant { Format = "gif", Sha256 = new string('c', 64) };
            var downloadsDir = Path.Combine(cacheDir, "downloads");
            Directory.CreateDirectory(downloadsDir);
            var localCopy = Path.Combine(
                downloadsDir,
                CloudCatalogValidator.BuildSanitizedFileName(hiddenItem.Id, hiddenVariant.Sha256, "gif")
            );
            await File.WriteAllBytesAsync(localCopy, MakeValidGif(32));
            Assert(src.GetCachedDownloadPath(hiddenItem, hiddenVariant) == localCopy, "Hidden item's local download must remain usable");
        }
        finally
        {
            if (Directory.Exists(cacheDir))
            {
                Directory.Delete(cacheDir, recursive: true);
            }
        }
    }
);

// 8. Probe (Range 0-0), 404/410 1h cache + invalidation, non-404 error kinds, download block, friendly messages
await RunTestAsync(
    "Probe detects 404/410 with 1h cache, preserves non-404 error kinds, and blocks ComingSoon downloads",
    async () =>
    {
        var cacheDir = Path.Combine(Path.GetTempPath(), $"lg-cloud-8-{Guid.NewGuid():N}");
        try
        {
            foreach (CloudGalleryErrorKind kind in Enum.GetValues<CloudGalleryErrorKind>())
            {
                Assert(!string.IsNullOrWhiteSpace(CloudErrorMessages.GetFriendlyMessage(kind)), $"Missing friendly message for {kind}");
            }

            var probeStatus = HttpStatusCode.NotFound;
            Exception? probeException = null;
            var etag = "\"v1\"";
            var probeCalls = 0;
            var gif = MakeValidGif(64);
            var json = BuildManifestJson(sizeBytes: gif.Length, sha256: Sha256Hex(gif), url: "https://cdn.example.test/files/aurora.gif");

            var handler = new FakeHttpHandler(req =>
            {
                if (req.RequestUri!.AbsolutePath == "/catalog.json")
                {
                    var resp = new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) };
                    resp.Headers.ETag = new EntityTagHeaderValue(etag);
                    return resp;
                }

                probeCalls++;
                Assert(
                    req.Headers.Range?.Ranges.FirstOrDefault()?.From == 0 && req.Headers.Range?.Ranges.FirstOrDefault()?.To == 0,
                    "Probe must send Range: bytes=0-0"
                );
                if (probeException != null)
                {
                    throw probeException;
                }
                return new HttpResponseMessage(probeStatus);
            });

            var now = new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);
            using var src = new HttpCloudCatalogSource(
                "4.27.1",
                "https://cdn.example.test",
                cacheDir,
                handler: handler,
                retryBaseDelay: TimeSpan.Zero,
                utcNow: () => now
            );

            var cat = await src.GetCatalogAsync();
            var item = cat.Manifest!.Items[0];
            var variant = item.Variants[0];

            // 404 => NotFoundOnServer & cached for 1h
            var r404 = await src.ProbeVariantAsync(item, variant);
            Assert(r404.IsNotFoundOnServer && !r404.IsAvailable, "404 must mark NotFoundOnServer");
            var callsAfterFirst = probeCalls;
            var rCached = await src.ProbeVariantAsync(item, variant);
            Assert(rCached.IsNotFoundOnServer && probeCalls == callsAfterFirst, "404 must be cached without re-probing");

            // DownloadVariantAsync must block ComingSoon(NotFoundOnServer)
            var blocked = false;
            try
            {
                await src.DownloadVariantAsync(item, variant);
            }
            catch (CloudGalleryException ex) when (ex.ErrorKind == CloudGalleryErrorKind.NotFound)
            {
                blocked = true;
            }
            Assert(blocked, "DownloadVariantAsync must block NotFoundOnServer items");

            // Catalog ETag change invalidates probe cache
            etag = "\"v2\"";
            await src.GetCatalogAsync();
            Assert(!src.IsMarkedNotFoundOnServer(item.Id, variant), "Catalog ETag change must invalidate probe cache");

            // Non-404/410 statuses must NOT become NotFoundOnServer
            probeStatus = HttpStatusCode.TooManyRequests;
            var r429 = await src.ProbeVariantAsync(item, variant);
            Assert(!r429.IsNotFoundOnServer && r429.ErrorKind == CloudGalleryErrorKind.RateLimited, "429 must map to RateLimited");

            probeStatus = HttpStatusCode.Forbidden;
            var r403 = await src.ProbeVariantAsync(item, variant);
            Assert(!r403.IsNotFoundOnServer && r403.ErrorKind == CloudGalleryErrorKind.Forbidden, "403 must map to Forbidden");

            probeStatus = HttpStatusCode.InternalServerError;
            var r500 = await src.ProbeVariantAsync(item, variant);
            Assert(!r500.IsNotFoundOnServer && r500.ErrorKind == CloudGalleryErrorKind.ServerError, "500 must map to ServerError");

            probeException = new System.Security.Authentication.AuthenticationException("bad cert");
            var rTls = await src.ProbeVariantAsync(item, variant);
            Assert(!rTls.IsNotFoundOnServer && rTls.ErrorKind == CloudGalleryErrorKind.Tls, "TLS error must map to Tls");

            probeException = new HttpRequestException("dns fail");
            var rOffline = await src.ProbeVariantAsync(item, variant);
            Assert(
                !rOffline.IsNotFoundOnServer && rOffline.ErrorKind == CloudGalleryErrorKind.Offline,
                "Network error must map to Offline"
            );

            probeException = new TimeoutException();
            var rTimeout = await src.ProbeVariantAsync(item, variant);
            Assert(!rTimeout.IsNotFoundOnServer && rTimeout.ErrorKind == CloudGalleryErrorKind.Timeout, "Timeout must map to Timeout");

            // 200 OK (host ignoring Range) => available
            probeException = null;
            probeStatus = HttpStatusCode.OK;
            var r200 = await src.ProbeVariantAsync(item, variant);
            Assert(r200.IsAvailable && !r200.IsNotFoundOnServer, "200 OK on Range probe must be treated as available");
        }
        finally
        {
            if (Directory.Exists(cacheDir))
            {
                Directory.Delete(cacheDir, recursive: true);
            }
        }
    }
);

// 9. Thumbnail failure tried once per session and old settings JSON loads cleanly
await RunTestAsync(
    "Thumbnail failure is suppressed after first attempt and legacy CloudGallerySettings defaults ShowComingSoon=true",
    async () =>
    {
        var cacheDir = Path.Combine(Path.GetTempPath(), $"lg-cloud-9-{Guid.NewGuid():N}");
        var cfgDir = Path.Combine(Path.GetTempPath(), $"lg-cloud-cfg9-{Guid.NewGuid():N}");
        try
        {
            var thumbCalls = 0;
            var handler = new FakeHttpHandler(_ =>
            {
                thumbCalls++;
                return new HttpResponseMessage(HttpStatusCode.NotFound);
            });

            using var src = new HttpCloudCatalogSource(
                "4.27.1",
                "https://cdn.example.test",
                cacheDir,
                handler: handler,
                retryBaseDelay: TimeSpan.Zero
            );
            var item = new CloudCatalogItem
            {
                Id = "thumb-test",
                Title = "Thumb Test",
                Thumbnail = new CloudThumbnail { Url = "https://cdn.example.test/t.png", Sha256 = new string('d', 64) },
            };

            Assert(await src.GetThumbnailPathAsync(item) == null, "404 thumbnail must return null");
            Assert(
                await src.GetThumbnailPathAsync(item) == null && thumbCalls == 1,
                "Failed thumbnail must only be attempted once per session"
            );

            Directory.CreateDirectory(cfgDir);
            var cfgPath = Path.Combine(cfgDir, "cloud-settings.json");
            await File.WriteAllTextAsync(cfgPath, """{"ShowCloudSection":true}""");
            var loaded = new CloudSettingsStore(cfgPath).Load();
            Assert(loaded.ShowCloudSection && loaded.ShowComingSoon, "Old settings JSON must default ShowComingSoon=true");
        }
        finally
        {
            if (Directory.Exists(cacheDir))
            {
                Directory.Delete(cacheDir, recursive: true);
            }
            if (Directory.Exists(cfgDir))
            {
                Directory.Delete(cfgDir, recursive: true);
            }
        }
    }
);

Console.WriteLine($"All {testsRun} cloud gallery tests passed.");

file sealed class FakeHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(responder(request));
    }
}
