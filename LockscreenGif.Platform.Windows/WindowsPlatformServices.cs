using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text.Json;
using LockscreenGif.Core.Abstractions;
using LockscreenGif.Features.DesktopWallpaper.Models;
using Windows.System.Power;

namespace LockscreenGif.Platform.Windows;

public sealed class WindowsAppPathsAndSettingsStore : IAppPathsAndSettingsStore
{
    public string LogDirectory { get; } =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "LockscreenGif");

    public string WallpaperCacheDirectory => Path.Combine(LogDirectory, "wallpaper-cache");

    public string SettingsFilePath => Path.Combine(LogDirectory, "wallpaper-settings.json");

    public WallpaperPersistentSettings LoadSettings()
    {
        if (!File.Exists(SettingsFilePath))
        {
            return new WallpaperPersistentSettings();
        }

        var json = File.ReadAllText(SettingsFilePath);
        return JsonSerializer.Deserialize<WallpaperPersistentSettings>(json) ?? new WallpaperPersistentSettings();
    }

    public void SaveSettings(WallpaperPersistentSettings settings)
    {
        Directory.CreateDirectory(LogDirectory);
        var json = JsonSerializer.Serialize(settings);
        File.WriteAllText(SettingsFilePath, json);
    }
}

public sealed class WindowsDesktopEnvironmentDetector : IDesktopEnvironmentDetector
{
    public DesktopEnvironmentInfo Detect() => new("Windows", "Win32", "Explorer", DesktopSupportLevel.Supported);
}

public sealed class WindowsPowerAndSessionProvider : IPowerAndSessionProvider
{
    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int nIndex);

    [DllImport("kernel32.dll")]
    private static extern bool GetSystemPowerStatus(out SYSTEM_POWER_STATUS lpSystemPowerStatus);

    [StructLayout(LayoutKind.Sequential)]
    private struct SYSTEM_POWER_STATUS
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    public PowerAndSessionSnapshot GetSnapshot()
    {
        var onBattery = false;
        var saverOn = false;
        try
        {
            saverOn = PowerManager.EnergySaverStatus == EnergySaverStatus.On;
            onBattery = PowerManager.PowerSupplyStatus != PowerSupplyStatus.Adequate;
        }
        catch
        {
            if (GetSystemPowerStatus(out var status))
            {
                onBattery = status.ACLineStatus == 0;
                saverOn = status.SystemStatusFlag == 1;
            }
        }

        var isRemote = GetSystemMetrics(0x1000) != 0;
        return new PowerAndSessionSnapshot(onBattery, saverOn, IsWorkstationLocked: false, isRemote);
    }
}
