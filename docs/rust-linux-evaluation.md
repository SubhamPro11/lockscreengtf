# Rust Evaluation for the Linux Wallpaper Side

## Context
The Linux alpha currently consists of:
- `LockscreenGif.App.Linux` (Avalonia UI, published as self-contained single-file `linux-x64`)
- `LockscreenGif.Platform.Linux` (process/session/power/wallpaper host integration, launching `mpv`)
- `LockscreenGif.Platform.Linux.Probe` (environment probe)
- `LockscreenGif.Core` (shared pure logic: `WallpaperRuntimePolicy`, `AwayIdleThresholdCalculator`, `VideoOptimizerCalculator`, etc.)

## Comparison: Current C# (.NET 10 + Avalonia) vs. Rust Backend/Daemon

| Dimension | Current C# (`LockscreenGif.App.Linux` + `Platform.Linux`) | Rust Wallpaper Daemon (`mpv` + `lsg-core` + `zbus`/Wayland) |
|---|---|---|
| **Cold start** | ~800–1,200 ms (self-contained .NET runtime + Avalonia init; compare Windows `.NET` `--wallpaper-player` measured at `863 ms` to `READY`) | ~20–80 ms (native binary; `mpv` startup dominates total time to first frame) |
| **Idle host RAM (excluding `mpv`)** | ~50–65 MB (compare Windows `.NET` `--wallpaper-player` measured at `53.5 MB`) | ~3–8 MB (native process) |
| **Playback RAM (with `mpv`)** | ~170–200 MB (`mpv` ~117 MB + .NET host) | ~120–130 MB (`mpv` ~117 MB + Rust host) |
| **Self-contained artifact size** | ~70–95 MB (`--self-contained true` .NET + Avalonia) | ~2–5 MB for daemon (`mpv` still external/system package) |
| **Maintenance & code sharing** | Shares `LockscreenGif.Core` directly with Windows C# (`WallpaperRuntimePolicy`, `CloudGallery`, `Theme`) | Duplicates policy/IPC models or requires maintaining `lsg-core` parity + Linux Wayland/X11/D-Bus crates (`zbus`, `smithay-client-toolkit`, `x11rb`) |

## Recommendation
- **Do NOT rewrite `LockscreenGif.App.Linux` in Rust now.**
- **Why**: `mpv` dominates actual playback RAM (~117 MB) and decode GPU/CPU. Replacing the `.NET` host saves ~45 MB of host RAM and ~750 ms of startup, at the cost of splitting Linux platform code away from `LockscreenGif.Core` and `DesktopWallpaper.Tests` / `LinuxPlatform.Tests` while Linux is still in alpha.
- **When to revisit**: Once Linux wallpaper features stabilize, a small Rust background daemon (`lsg-wallpaperd`) sharing `lsg-core` can replace only the headless playback/watchdog process while keeping Avalonia (or system tray) for settings.
