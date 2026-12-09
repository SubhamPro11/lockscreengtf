# Linux Packaging & Flatpak Evaluation

## Artifacts Produced by `.github/workflows/linux-build.yml`

1. **Self-contained `linux-x64` tarball (`lockscreengif-linux-x64.tar.gz`)** — runs on any modern x86_64 Linux distro without installing .NET 10.
2. **Debian package (`lockscreengif_amd64.deb`)** — installs `/opt/lockscreengif/LockscreenGif.App.Linux`, `/usr/bin/lockscreengif`, and a `.desktop` entry.
3. **AppImage (`LockscreenGif-x86_64.AppImage`)** — portable single-file executable packaged via `appimagetool`.

## Flatpak Evaluation (Not Added)

Flatpak is **intentionally omitted** because its default sandbox (`bubblewrap`) blocks the core mechanisms `LockscreenGif.Platform.Linux` relies on:
- **Host wallpaper tools (`mpvpaper`, `xwinwrap`, `setpriv`)**: These compositor/X11 tools are not present inside the Freedesktop runtime and cannot be invoked directly without `flatpak-spawn --host` (`org.freedesktop.Flatpak` D-Bus talk permission), which effectively breaks the sandbox.
- **Process tree stats & stale cleanup (`/proc/<pid>/stat`, `/proc/<pid>/cmdline`)**: Flatpak mounts a private `/proc` namespace where host-spawned `mpvpaper`/`xwinwrap` PIDs are invisible.
- **Compositor IPC sockets (`$XDG_RUNTIME_DIR/wayland-*`, `HYPRLAND_INSTANCE_SIGNATURE`, `SWAYSOCK`)**: Compositor control sockets require broad host filesystem/socket exemptions.

Until a compositor-native portal for animated wallpapers exists, `.AppImage`, `.deb`, and self-contained tarballs provide clean execution without Flatpak sandbox hacks.
