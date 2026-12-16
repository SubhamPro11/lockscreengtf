using System.Text.Json;
using System.Text.Json.Serialization;

namespace LockscreenGif.Core.Features.Theme;

public sealed class ThemeSettingsStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly string _settingsPath;
    private readonly string _legacyThemeTxtPath;
    private readonly string _legacyReduceMotionFlagPath;

    public ThemeSettingsStore(string appDataDirectory)
    {
        _settingsPath = Path.Combine(appDataDirectory, "appearance.json");
        _legacyThemeTxtPath = Path.Combine(appDataDirectory, "theme.txt");
        _legacyReduceMotionFlagPath = Path.Combine(appDataDirectory, "reduce-motion.flag");
    }

    public ThemeSettings Load()
    {
        try
        {
            if (File.Exists(_settingsPath))
            {
                var json = File.ReadAllText(_settingsPath);
                if (!string.IsNullOrWhiteSpace(json))
                {
                    var loaded = JsonSerializer.Deserialize<ThemeSettings>(json, JsonOptions);
                    if (loaded is not null)
                    {
                        return Normalize(loaded);
                    }
                }
            }
        }
        catch
        {
            // Corrupted JSON falls back cleanly to legacy migration / System default.
        }

        return MigrateFromLegacy();
    }

    public void Save(ThemeSettings settings)
    {
        var normalized = Normalize(settings);
        var dir = Path.GetDirectoryName(_settingsPath);
        if (!string.IsNullOrEmpty(dir))
        {
            Directory.CreateDirectory(dir);
        }

        var tmpPath = _settingsPath + ".tmp";
        var bakPath = _settingsPath + ".bak";
        var json = JsonSerializer.Serialize(normalized, JsonOptions);
        File.WriteAllText(tmpPath, json);

        if (File.Exists(_settingsPath))
        {
            File.Replace(tmpPath, _settingsPath, bakPath, ignoreMetadataErrors: true);
        }
        else
        {
            File.Move(tmpPath, _settingsPath, overwrite: true);
        }
    }

    public static AppThemeId MapLegacyThemeString(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return AppThemeId.System;
        }

        return raw.Trim().ToLowerInvariant() switch
        {
            "light" or "paper" => AppThemeId.Paper,
            "dark" or "ember" => AppThemeId.Ember,
            "default" or "system" => AppThemeId.System,
            "highcontrast" or "high_contrast" => AppThemeId.HighContrast,
            _ => AppThemeId.System,
        };
    }

    private ThemeSettings MigrateFromLegacy()
    {
        var theme = AppThemeId.System;
        try
        {
            if (File.Exists(_legacyThemeTxtPath))
            {
                theme = MapLegacyThemeString(File.ReadAllText(_legacyThemeTxtPath));
            }
        }
        catch { }

        var reduceMotion = AppOverrideMode.System;
        try
        {
            if (File.Exists(_legacyReduceMotionFlagPath))
            {
                var flag = File.ReadAllText(_legacyReduceMotionFlagPath).Trim();
                reduceMotion = flag switch
                {
                    "1" => AppOverrideMode.Enabled,
                    "0" => AppOverrideMode.Disabled,
                    _ => AppOverrideMode.System,
                };
            }
        }
        catch { }

        return new ThemeSettings { Theme = theme, ReduceMotion = reduceMotion };
    }

    private static ThemeSettings Normalize(ThemeSettings settings)
    {
        var theme = Enum.IsDefined(settings.Theme) ? settings.Theme : AppThemeId.System;
        var density = Enum.IsDefined(settings.Density) ? settings.Density : AppDensity.Comfortable;
        var reduceTransparency = Enum.IsDefined(settings.ReduceTransparency) ? settings.ReduceTransparency : AppOverrideMode.System;
        var reduceMotion = Enum.IsDefined(settings.ReduceMotion) ? settings.ReduceMotion : AppOverrideMode.System;
        var accentId = ThemePaletteCatalog.AccentSwatches.Any(s =>
            string.Equals(s.Id, settings.AccentId, StringComparison.OrdinalIgnoreCase)
        )
            ? settings.AccentId.ToLowerInvariant()
            : "coral";

        return settings with
        {
            Theme = theme,
            AccentId = accentId,
            Density = density,
            ReduceTransparency = reduceTransparency,
            ReduceMotion = reduceMotion,
        };
    }
}
