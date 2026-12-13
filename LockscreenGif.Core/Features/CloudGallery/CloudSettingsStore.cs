using System;
using System.IO;
using System.Text.Json;

namespace LockscreenGif.Core.Features.CloudGallery;

public sealed class CloudSettingsStore
{
    private static readonly JsonSerializerOptions WriteOptions = new() { WriteIndented = true };
    private readonly string _settingsPath;

    public CloudSettingsStore(string? settingsPath = null)
    {
        _settingsPath =
            settingsPath
            ?? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "LockscreenGif",
                "cloud-settings.json"
            );
    }

    public CloudGallerySettings Load()
    {
        try
        {
            if (!File.Exists(_settingsPath))
            {
                return new CloudGallerySettings();
            }

            var json = File.ReadAllText(_settingsPath);
            return JsonSerializer.Deserialize<CloudGallerySettings>(json) ?? new CloudGallerySettings();
        }
        catch
        {
            return new CloudGallerySettings();
        }
    }

    public void Save(CloudGallerySettings settings)
    {
        var dir = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmp = _settingsPath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, WriteOptions));
        if (File.Exists(_settingsPath))
        {
            File.Replace(tmp, _settingsPath, _settingsPath + ".bak", ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(tmp, _settingsPath, overwrite: true);
        }
    }
}
