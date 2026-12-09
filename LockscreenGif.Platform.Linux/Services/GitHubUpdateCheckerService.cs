using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using LockscreenGif.Core.Abstractions;
using LockscreenGif.Core.Features.Updates;

namespace LockscreenGif.Platform.Linux.Services;

public sealed class GitHubUpdateCheckerService : IUpdateCheckerService
{
    private const string LatestReleaseUrl = "https://api.github.com/repos/SubhamPro11/lockscreengtf/releases/latest";
    private readonly HttpClient _http;

    public GitHubUpdateCheckerService(HttpClient? httpClient = null)
    {
        _http = httpClient ?? CreateDefaultHttpClient();
    }

    private static HttpClient CreateDefaultHttpClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LockscreenGif-Linux/1.0");
        return client;
    }

    public async Task<UpdateReleaseInfo?> CheckLatestAsync(string currentVersion, CancellationToken cancellationToken = default)
    {
        try
        {
            using var response = await _http.GetAsync(LatestReleaseUrl, cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                return null;
            }

            var json = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;

            var tag = root.TryGetProperty("tag_name", out var tagEl) ? tagEl.GetString() : null;
            var htmlUrl = root.TryGetProperty("html_url", out var urlEl) ? urlEl.GetString() : null;
            var body = root.TryGetProperty("body", out var bodyEl) ? bodyEl.GetString() : null;

            if (string.IsNullOrWhiteSpace(tag) || string.IsNullOrWhiteSpace(htmlUrl))
            {
                return null;
            }

            if (!IsNewerVersion(currentVersion, tag))
            {
                return null;
            }

            var assets = new List<ReleaseAsset>();
            if (root.TryGetProperty("assets", out var assetsEl) && assetsEl.ValueKind == JsonValueKind.Array)
            {
                foreach (var a in assetsEl.EnumerateArray())
                {
                    var name = a.TryGetProperty("name", out var n) ? n.GetString() : null;
                    var dl = a.TryGetProperty("browser_download_url", out var u) ? u.GetString() : null;
                    if (!string.IsNullOrEmpty(name) && !string.IsNullOrEmpty(dl))
                    {
                        assets.Add(new ReleaseAsset(name, dl));
                    }
                }
            }

            var assetUrl = UpdateAssetPicker.PickAssetUrl(assets, OSPlatform.Linux);
            return new UpdateReleaseInfo(tag, htmlUrl, body, assetUrl);
        }
        catch
        {
            return null;
        }
    }

    public static bool IsNewerVersion(string currentVersion, string latestTag)
    {
        var curNorm = currentVersion.TrimStart('v', 'V').Split('-')[0];
        var tagNorm = latestTag.TrimStart('v', 'V').Split('-')[0];

        return Version.TryParse(curNorm, out var curVer) && Version.TryParse(tagNorm, out var tagVer) && tagVer > curVer;
    }
}
