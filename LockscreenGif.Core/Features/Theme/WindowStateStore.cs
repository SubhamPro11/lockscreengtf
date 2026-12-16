using System.Text.Json;

namespace LockscreenGif.Core.Features.Theme;

public sealed record WindowStateSnapshot(
    string? LastPageKey = null,
    bool HasSeenWelcome = false,
    string? LastSeenVersion = null,
    bool NotifyWhenUnfocused = true
);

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

    public void Save(WindowStateSnapshot snapshot)
    {
        try
        {
            var dir = Path.GetDirectoryName(_path);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var tmp = _path + ".tmp";
            var json = JsonSerializer.Serialize(snapshot, JsonOptions);
            File.WriteAllText(tmp, json);
            File.Move(tmp, _path, overwrite: true);
        }
        catch { }
    }

    public void SaveLastPageKey(string pageKey) => Save(Load() with { LastPageKey = pageKey });

    public void MarkWelcomeSeen() => Save(Load() with { HasSeenWelcome = true });

    public void MarkVersionSeen(string version) => Save(Load() with { LastSeenVersion = version });

    public void SetNotifyWhenUnfocused(bool enabled) => Save(Load() with { NotifyWhenUnfocused = enabled });
}
