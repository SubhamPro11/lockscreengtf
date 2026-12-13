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
            catch (InvalidDataException)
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
            var item = new CloudCatalogItem { Id = "test-item" };

            // Hash mismatch
            var badHashVariant = new CloudVariant
            {
                Format = "gif",
                SizeBytes = 100,
                Sha256 = new string('b', 64),
                Url = "https://cdn.example.test/a.gif",
            };
            var threw = false;
            try
            {
                await src.DownloadVariantAsync(item, badHashVariant);
            }
            catch (InvalidDataException)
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
            try
            {
                await src.DownloadVariantAsync(item, badSigVariant);
            }
            catch (InvalidDataException)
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
            try
            {
                await src.DownloadVariantAsync(item, hugeVariant);
            }
            catch (InvalidDataException)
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

Console.WriteLine($"All {testsRun} cloud gallery tests passed.");

file sealed class FakeHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(responder(request));
    }
}
