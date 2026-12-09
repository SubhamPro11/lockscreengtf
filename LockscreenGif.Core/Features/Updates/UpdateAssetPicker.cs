using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace LockscreenGif.Core.Features.Updates;

public sealed record ReleaseAsset(string Name, string DownloadUrl);

public static class UpdateAssetPicker
{
    public static string? PickAssetUrl(IEnumerable<ReleaseAsset> assets, OSPlatform platform)
    {
        if (platform == OSPlatform.Windows)
        {
            foreach (var asset in assets)
            {
                if (asset.Name.EndsWith(".msi", StringComparison.OrdinalIgnoreCase))
                {
                    return asset.DownloadUrl;
                }
            }
            return null;
        }

        if (platform == OSPlatform.Linux)
        {
            string? debFallback = null;
            foreach (var asset in assets)
            {
                if (asset.Name.EndsWith(".AppImage", StringComparison.OrdinalIgnoreCase))
                {
                    return asset.DownloadUrl;
                }
                if (debFallback == null && asset.Name.EndsWith(".deb", StringComparison.OrdinalIgnoreCase))
                {
                    debFallback = asset.DownloadUrl;
                }
            }
            return debFallback;
        }

        return null;
    }
}
