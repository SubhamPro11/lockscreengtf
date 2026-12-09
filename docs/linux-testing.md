# Linux Platform Manual Testing Guide (VMs & Probe CLI)

This guide covers verifying `LockscreenGif.Platform.Linux` and `LockscreenGif.Platform.Linux.Probe` across **Ubuntu GNOME-on-Xorg**, **Sway / Hyprland**, and **KDE Plasma 6** VMs.

---

## 1. Process Lifetime & Orphan Cleanup Design

Child processes (`mpvpaper`, `xwinwrap`, `mpv`) are protected by three layers:
1. **Normal stop / graceful exit**: `MpvPaperBackend.StopAsync` and `XwinwrapBackend.StopAsync` send `{"command":["quit"]}` over the mpv Unix socket, then `Kill(entireProcessTree: true)` and `WaitForExit(1500)`.
2. **Crash or `SIGKILL` (`kill -9`)**: Per `man prctl(2)`, `PR_SET_PDEATHSIG` is cleared on `fork(2)` (and `setsid --wait` forks per `man setsid(1)`). Therefore `LinuxProcessRunner` launches children from one long-lived dedicated thread using `setpriv --pdeathsig TERM setsid --wait setpriv --pdeathsig TERM <exe> ...` (and for `xwinwrap`, wraps the inner `mpv` with `setpriv --pdeathsig TERM mpv ...`), so both the `setsid` wrapper and the real child processes receive `SIGTERM` when their parent dies.
3. **Fallback stale-process cleanup**: On startup (and `probe stop`), `LinuxProcessLifetime.CleanupStaleProcesses` checks `<XDG_STATE_HOME>/lockscreengif/pids/*.pid` (verifying `/proc/<pid>/comm`) AND scans `/proc` for `mpv`, `mpvpaper`, or `xwinwrap` whose `/proc/<pid>/cmdline` contains `--input-ipc-server=<runtime-dir>/lockscreengif-` (never killing by name alone), sending `SIGTERM` followed by `SIGKILL` after 2s.

---

## 2. Exact `mpv` Argument Lists (Verify Against `mpv --list-options`)

Run `mpv --list-options` in your VM and compare against the exact flags emitted by `MpvArgumentBuilder`:

### `mpvpaper` (wlroots Wayland)
```text
mpvpaper -o "--no-config --input-ipc-server=/run/user/1000/lockscreengif-<pid>-<output>.sock --loop-file=inf --keep-open=yes --hwdec=auto-safe --profile=fast --load-scripts=no --ytdl=no --sid=no --demuxer-max-bytes=64MiB --demuxer-max-back-bytes=16MiB --no-terminal --really-quiet --no-osc --no-osd-bar --osd-level=0 --no-input-default-bindings --input-vo-keyboard=no --input-cursor=no --cursor-autohide=no --panscan=1.0 --aid=no" ALL /path/to/video.mp4
```

### `xwinwrap` + `mpv` (X11)
```text
xwinwrap -ov -ni -nf -un -b -s -st -sp -fdt -- mpv --no-config --wid=%WID --input-ipc-server=/run/user/1000/lockscreengif-<pid>-x11.sock --loop-file=inf --keep-open=yes --hwdec=auto-safe --profile=fast --load-scripts=no --ytdl=no --sid=no --demuxer-max-bytes=64MiB --demuxer-max-back-bytes=16MiB --no-terminal --really-quiet --no-osc --no-osd-bar --osd-level=0 --no-input-default-bindings --input-vo-keyboard=no --input-cursor=no --cursor-autohide=no --panscan=1.0 --aid=no -- /path/to/video.mp4
```

Note: Windows-only options (`--media-controls=no`, `--gpu-api=d3d11`, `--hwdec=d3d11va`, `--no-audio`) are explicitly excluded and guarded by tests.

---

## 3. Build / Publish the Probe Tool

From Windows (or inside the Linux VM), publish as a **self-contained single file** so the VM needs no .NET runtime:
```bash
dotnet publish LockscreenGif.Platform.Linux.Probe/LockscreenGif.Platform.Linux.Probe.csproj -r linux-x64 --self-contained true -p:PublishSingleFile=true -o ./probe-linux-x64
```
Copy `./probe-linux-x64` to the VM and make the binary executable:
```bash
chmod +x ./LockscreenGif.Platform.Linux.Probe
```

---

## 4. VM 1: Ubuntu GNOME on Xorg

1. Log in selecting **Ubuntu on Xorg** on the login screen (`echo "$XDG_SESSION_TYPE"` must output `x11`).
2. Install dependencies: `sudo apt update && sudo apt install -y mpv xwinwrap ffmpeg`
3. Run detector and dry-run args:
   ```bash
   ./LockscreenGif.Platform.Linux.Probe detect
   ./LockscreenGif.Platform.Linux.Probe args ~/wallpaper.mp4 --muted --fill
   ```
   Confirm `xwinwrap (X11): Supported` and `GNOME Wayland: Unsupported`.
4. Start playback in Terminal 1:
   ```bash
   ./LockscreenGif.Platform.Linux.Probe play ~/wallpaper.mp4 --muted --fill
   ```
5. In Terminal 2, verify IPC, decoder, stats, and **no media-controls regression**:
   ```bash
   ./LockscreenGif.Platform.Linux.Probe hwdec
   ./LockscreenGif.Platform.Linux.Probe stats
   ./LockscreenGif.Platform.Linux.Probe pause
   ./LockscreenGif.Platform.Linux.Probe resume
   # Verify mpv does NOT hijack media keys or fail to launch due to --media-controls=no
   ./LockscreenGif.Platform.Linux.Probe stop
   ```
6. Test `kill -9` cleanup automatically with `lifetime-test` (starts `play` in a child probe, sends `SIGKILL`, waits 3s, verifies no marked process remains, and runs next-startup cleanup):
   ```bash
   ./LockscreenGif.Platform.Linux.Probe lifetime-test ~/wallpaper.mp4 --muted --fill
   ```

---

## 5. VM 2: Sway or Hyprland (wlroots Wayland)

1. Log into Sway or Hyprland (`echo "$XDG_SESSION_TYPE"` outputs `wayland`).
2. Ensure `mpv` and `mpvpaper` are installed (`command -v mpv mpvpaper`).
3. Run detector (also verify XWayland `DISPLAY=:0` does not misclassify as X11):
   ```bash
   ./LockscreenGif.Platform.Linux.Probe detect
   ./LockscreenGif.Platform.Linux.Probe args ~/wallpaper.mp4 --output DP-1 --muted --fill
   ```
4. Play on a specific output (or `ALL`):
   ```bash
   ./LockscreenGif.Platform.Linux.Probe play ~/wallpaper.mp4 --output DP-1 --muted --fill
   ```
5. In another terminal, test `hwdec`, `stats`, `pause`, `resume`, `stop`, and `kill -9` cleanup just as in Section 4.

---

## 6. VM 3: KDE Plasma 6 (Wayland & X11)

1. **Plasma Wayland**:
   ```bash
   ./LockscreenGif.Platform.Linux.Probe detect
   ```
   Confirm `mpvpaper (wlroots Wayland): Experimental` (even when XWayland `DISPLAY` is set) and `xwinwrap (X11): Unsupported`.
   Test `play`, `hwdec`, `stats`, `pause`, `resume`, `stop`, and `kill -9`.
2. **Plasma X11**:
   Confirm `xwinwrap (X11): Supported` and run the same `play` / IPC / `kill -9` checks.

---

## 7. Avalonia Desktop App (`LockscreenGif.App.Linux`) Manual Checklist

Publish from Windows (or Linux):
```bash
dotnet publish LockscreenGif.App.Linux/LockscreenGif.App.Linux.csproj -r linux-x64 --self-contained true -p:PublishSingleFile=true -o ./app-linux-x64
```

Run `./LockscreenGif.App.Linux` in your VM and verify:
1. **Desktop wallpaper tab**:
   - Backend banner shows `Supported` (Sway/Hyprland/X11), `Experimental` (KDE Wayland), or `Unsupported` with guidance (GNOME Wayland).
   - Pick a video via **Browse...**, click **Apply wallpaper**, confirm playback behind windows and icons.
   - Verify **Decoder chip** (`GPU decode (vaapi)` or software warning) and **CPU/RAM readout** updating every 2s while on the Desktop wallpaper tab (and stopping when switching to **Diagnostics**).
   - Test **Pause / Resume / Stop**, scaling mode (`Fill`/`Fit`/`Stretch`/`Center`), Mute (`--aid=no`) + Volume slider.
   - Click **Optimize video** on a >1080p clip and verify cached output in `~/.cache/lockscreengif/wallpaper-cache` (original file untouched).
2. **Power & Lock rules (D-Bus)**:
   - Unplug AC / enable Power Saver -> wallpaper pauses (`Paused: on battery`) and resumes on AC.
   - Lock screen -> wallpaper pauses (`Paused: screen locked`) and resumes on unlock.
3. **Diagnostics tab & Cleanup**:
   - Confirm session type, desktop, tools, protection level, and XDG paths are accurate.
   - Close window or `kill -9` the app -> verify `pgrep -af "mpv|mpvpaper|xwinwrap|ffmpeg"` shows no orphans.

