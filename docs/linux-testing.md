# Linux Platform Manual Testing Guide (VMs & Probe CLI)

This guide covers verifying `LockscreenGif.Platform.Linux` and `LockscreenGif.Platform.Linux.Probe` across **Ubuntu GNOME-on-Xorg**, **Sway / Hyprland**, and **KDE Plasma 6** VMs.

---

## 1. Process Lifetime & Orphan Cleanup Design

Child processes (`mpvpaper`, `xwinwrap`, `mpv`) are protected by three layers:
1. **Normal stop / graceful exit**: `MpvPaperBackend.StopAsync` and `XwinwrapBackend.StopAsync` send `{"command":["quit"]}` over the mpv Unix socket, then `Kill(entireProcessTree: true)` and `WaitForExit(1500)`.
2. **Crash or `SIGKILL` (`kill -9`)**: `LinuxProcessRunner` launches every child from **one long-lived dedicated background thread** (`LockscreenGif.LinuxProcessLauncher`) using `setpriv --pdeathsig TERM setsid --wait <exe> ...`. Because `PR_SET_PDEATHSIG` is bound to the creating kernel thread, when the app crashes or is killed with `SIGKILL`, the Linux kernel immediately delivers `SIGTERM` to the child process.
3. **Fallback stale-process pidfile cleanup**: Every launched child records `<XDG_STATE_HOME>/lockscreengif/pids/<pid>.pid` with its expected `/proc/<pid>/comm` name (`mpvpaper` or `xwinwrap`). On next startup, `LinuxProcessLifetime.CleanupStaleProcesses` verifies `/proc/<pid>/comm` matches before killing, preventing PID-reuse mistakes.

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

From Windows (or inside the Linux VM):
```bash
dotnet publish LockscreenGif.Platform.Linux.Probe/LockscreenGif.Platform.Linux.Probe.csproj -r linux-x64 --self-contained -o ./probe-linux-x64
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
6. Test `kill -9` cleanup:
   Start `play` again in Terminal 1, note the probe PID (`pgrep -f LockscreenGif.Platform.Linux.Probe`), then in Terminal 2 run:
   ```bash
   kill -9 $(pgrep -f LockscreenGif.Platform.Linux.Probe)
   sleep 1
   pgrep -af "xwinwrap|mpv" || echo "Clean: no orphans left"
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
