# Linux Platform Manual Testing Guide (Ubuntu VM)

This checklist verifies `LockscreenGif.Platform.Linux` in a Linux VM (Ubuntu 24.04 / 24.10+ on X11, Sway/Hyprland, or GNOME Wayland).

## 1. Prerequisites

Install .NET 10 SDK and runtime tools:

```bash
# Common tools
sudo apt update
sudo apt install -y mpv ffmpeg socat

# For wlroots Wayland (Hyprland / Sway / niri)
# Build or install mpvpaper from your distro / source:
which mpvpaper

# For X11 (GNOME X11 / XFCE / KDE X11)
which xwinwrap
```

## 2. Verify Automated Tests on Linux

```bash
cd LockscreenGif-master
dotnet run --project Tests/DesktopWallpaper.Tests/DesktopWallpaper.Tests.csproj
dotnet run --project Tests/LinuxPlatform.Tests/LinuxPlatform.Tests.csproj
```

Both suites should pass all tests with exit code `0`.

## 3. Check Desktop Environment Detector

Inspect the environment variables that `LinuxDesktopEnvironmentDetector` reads:

```bash
printf "XDG_SESSION_TYPE=%s\nXDG_CURRENT_DESKTOP=%s\nWAYLAND_DISPLAY=%s\nDISPLAY=%s\nHYPRLAND_INSTANCE_SIGNATURE=%s\nSWAYSOCK=%s\n" \
  "$XDG_SESSION_TYPE" "$XDG_CURRENT_DESKTOP" "$WAYLAND_DISPLAY" "$DISPLAY" "$HYPRLAND_INSTANCE_SIGNATURE" "$SWAYSOCK"
command -v mpv mpvpaper xwinwrap ffmpeg
```

Expected classification:
- **GNOME Wayland (`XDG_SESSION_TYPE=wayland`, `XDG_CURRENT_DESKTOP=*GNOME*`)**: `Unsupported` with guidance to use Hidamari/Hanabi or switch to X11/wlroots.
- **Hyprland / Sway / niri**: `Supported` when `mpv` and `mpvpaper` are on `PATH`.
- **KDE Plasma Wayland**: `Experimental` when `mpv` and `mpvpaper` are on `PATH`.
- **GNOME X11 / KDE X11 / XFCE X11**: `Supported` when `mpv` and `xwinwrap` are on `PATH`.

## 4. Verify mpv Unix Socket IPC (`MpvIpcClient`)

Start `mpv` in the background with the same flags `MpvArgumentBuilder` emits:

```bash
SOCK="${XDG_RUNTIME_DIR:-/tmp}/lockscreengif-manual.sock"
rm -f "$SOCK"
mpv --no-config --input-ipc-server="$SOCK" --loop-file=inf --keep-open=yes \
  --hwdec=auto-safe --profile=fast --media-controls=no --load-scripts=no \
  --ytdl=no --sid=no --demuxer-max-bytes=64MiB --demuxer-max-back-bytes=16MiB \
  --no-terminal --really-quiet --no-osc --no-osd-bar --osd-level=0 \
  --no-input-default-bindings --input-vo-keyboard=no --input-cursor=no \
  --cursor-autohide=no --panscan=1.0 --no-audio --aid=no -- /path/to/test.mp4 &
MPV_PID=$!
```

Send IPC commands via `socat` (mirroring `MpvIpcClient`):

```bash
# Query hwdec-current
echo '{"command":["get_property","hwdec-current"],"request_id":1}' | socat - "$SOCK"

# Pause
echo '{"command":["set_property","pause",true],"request_id":2}' | socat - "$SOCK"

# Resume
echo '{"command":["set_property","pause",false],"request_id":3}' | socat - "$SOCK"

# Quit cleanly
echo '{"command":["quit"],"request_id":4}' | socat - "$SOCK"
wait "$MPV_PID" 2>/dev/null || true
rm -f "$SOCK"
```

## 5. Verify `MpvPaperBackend` (wlroots Wayland)

Run in a Sway, Hyprland, or niri session:

```bash
SOCK="${XDG_RUNTIME_DIR:-/tmp}/lockscreengif-mpvpaper.sock"
rm -f "$SOCK"
setsid --wait mpvpaper -o "--no-config --input-ipc-server=$SOCK --loop-file=inf --keep-open=yes --hwdec=auto-safe --profile=fast --media-controls=no --load-scripts=no --ytdl=no --sid=no --demuxer-max-bytes=64MiB --demuxer-max-back-bytes=16MiB --no-terminal --really-quiet --no-osc --no-osd-bar --osd-level=0 --no-input-default-bindings --input-vo-keyboard=no --input-cursor=no --cursor-autohide=no --panscan=1.0 --no-audio --aid=no" ALL /path/to/test.mp4 &
BACK_PID=$!

# Verify /proc stats tree
ps -o pid,ppid,rss,comm --forest -g "$BACK_PID"

# Stop cleanly and verify no orphan mpv/mpvpaper remains
echo '{"command":["quit"],"request_id":1}' | socat - "$SOCK" || true
kill -TERM -"$BACK_PID" 2>/dev/null || true
pgrep -af "mpvpaper|lockscreengif-mpvpaper" || echo "No orphans"
```

## 6. Verify `XwinwrapBackend` (X11)

Run in an X11 session (`echo "$XDG_SESSION_TYPE"` prints `x11`):

```bash
SOCK="${XDG_RUNTIME_DIR:-/tmp}/lockscreengif-x11.sock"
rm -f "$SOCK"
setsid --wait xwinwrap -ov -ni -nf -un -b -s -st -sp -fdt -- mpv --no-config --wid=%WID \
  --input-ipc-server="$SOCK" --loop-file=inf --keep-open=yes --hwdec=auto-safe \
  --profile=fast --media-controls=no --load-scripts=no --ytdl=no --sid=no \
  --demuxer-max-bytes=64MiB --demuxer-max-back-bytes=16MiB --no-terminal --really-quiet \
  --no-osc --no-osd-bar --osd-level=0 --no-input-default-bindings --input-vo-keyboard=no \
  --input-cursor=no --cursor-autohide=no --panscan=1.0 --no-audio --aid=no \
  -- /path/to/test.mp4 &
X11_PID=$!

# Verify wallpaper sits behind desktop windows and icons, then stop cleanly
echo '{"command":["quit"],"request_id":1}' | socat - "$SOCK" || true
kill -TERM -"$X11_PID" 2>/dev/null || true
pgrep -af "xwinwrap|lockscreengif-x11" || echo "No orphans"
```
