using System.Text.Json;

namespace LockscreenGif.Core.Features.Theme;

public sealed record WindowStateSnapshot(string? LastPageKey = null);

public sealed class WindowStateStore
{
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private readonly string _path;

    public WindowStateStore(string appDataDirectory)
    {
        _path = Path.Combine(appDataDirectory, "window-state.json");
    }

    public WindowStateSnapshot Load()
    {
        try
        {
            if (File.Exists(_path))
            {
                var json = File.ReadAllText(_path);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    return JsonSerializer.Deserialize<WindowStateSnapshot>(json, JsonOptions) ?? new();
                }
            }
        }
        catch { }

        return new();
    }

    public void SaveLastPageKey(string pageKey)
    {
        try
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var tmp = _path + ".tmp";
            var json = JsonSerializer.Serialize(new WindowStateSnapshot(pageKey), JsonOptions);
            File.WriteAllText(tmp, json);
            File.Move(tmp, _path, overwrite: true);
        }
        catch { }
    }
}
