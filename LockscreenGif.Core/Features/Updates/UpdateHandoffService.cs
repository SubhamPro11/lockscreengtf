using System.Text.Json;

namespace LockscreenGif.Core.Features.Updates;

public sealed record UpdateSettings(bool UseRustUpdater = false);

public sealed record UpdateResultRecord(
    string Status,
    int Code,
    string Message,
    string? LogPath,
    long TimestampEpoch
);

public static class UpdateHandoffService
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    public static string GetDefaultUpdatesDirectory() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LockscreenGif",
            "updates"
        );

    public static string GetDefaultSettingsPath() =>
        Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "LockscreenGif",
            "update-settings.json"
        );

    public static UpdateSettings LoadSettings(string? path = null)
    {
        var target = path ?? GetDefaultSettingsPath();
        try
        {
            if (!File.Exists(target))
            {
                return new UpdateSettings();
            }

            var json = File.ReadAllText(target);
            return JsonSerializer.Deserialize<UpdateSettings>(json, JsonOptions) ?? new UpdateSettings();
        }
        catch
        {
            return new UpdateSettings();
        }
    }

    public static void SaveSettings(UpdateSettings settings, string? path = null)
    {
        var target = path ?? GetDefaultSettingsPath();
        var dir = Path.GetDirectoryName(target);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmp = target + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(settings, JsonOptions));
        File.Move(tmp, target, overwrite: true);
    }

    public static string? ParseSha256Sums(string content, string assetFileName)
    {
        if (string.IsNullOrWhiteSpace(content) || string.IsNullOrWhiteSpace(assetFileName))
        {
            return null;
        }

        foreach (var rawLine in content.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var parts = rawLine.Split((char[]?)null, 2, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length != 2)
            {
                continue;
            }

            var hex = parts[0].Trim();
            var name = parts[1].Trim().TrimStart('*');
            if (
                hex.Length == 64
                && hex.All(Uri.IsHexDigit)
                && string.Equals(Path.GetFileName(name), Path.GetFileName(assetFileName), StringComparison.OrdinalIgnoreCase)
            )
            {
                return hex.ToLowerInvariant();
            }
        }

        return null;
    }

    public static string? ResolveRustUpdaterPath(string appBaseDirectory, string? devFallbackPath = null)
    {
        if (!string.IsNullOrWhiteSpace(appBaseDirectory))
        {
            var packaged = Path.Combine(appBaseDirectory, "lsg-updater.exe");
            if (File.Exists(packaged))
            {
                return packaged;
            }
        }

        if (!string.IsNullOrWhiteSpace(devFallbackPath) && File.Exists(devFallbackPath))
        {
            return devFallbackPath;
        }

        return null;
    }

    public static string BuildRustUpdaterArguments(
        string msiPath,
        string sha256Hex,
        int pid,
        string relaunchExePath,
        bool silent = false
    )
    {
        var modeFlag = silent ? "--silent" : "--passive";
        return $"--msi \"{msiPath}\" --sha256 {sha256Hex} --pid {pid} --relaunch \"{relaunchExePath}\" {modeFlag}";
    }

    public static UpdateResultRecord? TryReadAndConsumeResult(string? updatesDirectory = null)
    {
        var dir = updatesDirectory ?? GetDefaultUpdatesDirectory();
        var resultPath = Path.Combine(dir, "update-result.json");
        if (!File.Exists(resultPath))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(resultPath);
            return JsonSerializer.Deserialize<UpdateResultRecord>(json, JsonOptions);
        }
        catch
        {
            return null;
        }
        finally
        {
            try
            {
                File.Delete(resultPath);
            }
            catch { }
        }
    }
}
