# Desktop Wallpaper Power, Sleep & Resume Test Plan

This document specifies manual verification steps and expected results for branch `wallpaper-power-resume` across both **mpv** and **WebView2** engines.

Timeline log location (no personal data):
`%LocalAppData%\LockscreenGif\wallpaper-logs\power-timeline.log`

---

## 1. Power Requests (`powercfg /requests`)
1. Start a video wallpaper with **mpv** (`Keep the PC awake while the wallpaper plays` = **OFF**, default).
2. Open an elevated Command Prompt and run:
   ```cmd
   powercfg /requests
   ```
   **Expected**: Under `DISPLAY:` and `SYSTEM:`, `mpv.exe` and `LockscreenGif.exe` list **None**.
3. Switch **Video renderer** to **WebView2** and repeat `powercfg /requests`.
   **Expected**: When playing, confirm whether `msedgewebview2.exe` holds any `DISPLAY`/`SYSTEM` request; when paused, covered, away, or parked (`TrySuspendAsync`), `powercfg /requests` shows **None**.

---

## 2. Display Timeout & System Sleep (Stopwatch)
1. In Windows Settings → System → Power & battery → Screen and sleep, set **Turn off my screen after** to `1 minute` and **Put my device to sleep after** to `2 minutes` (on AC or battery).
2. Start a video wallpaper and leave the mouse/keyboard untouched.
   - **Expected (~40 s)**: Wallpaper pauses (`Paused: you're away`), GPU/CPU drop to ~0.
   - **Expected (~1 min)**: Monitor turns off normally; `power-timeline.log` logs `GUID_CONSOLE_DISPLAY_STATE state=Off`.
   - **Expected (~2 min)**: PC enters sleep normally.
3. Wake once by **keyboard** and once by **mouse**:
   - **Expected**: Wallpaper resumes within ~1 s of input and passes `+1s`, `+4s`, `+10s` health checks.

---

## 3. Sleep, Hibernate & Lid Cycles (20 Cycles)
1. Record baseline process & handle counts:
   ```powershell
   Get-Process LockscreenGif, mpv, msedgewebview2 -ErrorAction SilentlyContinue | Select-Object Name, Id, Handles, @{N='RAM_MB';E={[math]::Round($_.WorkingSet64/1MB,1)}}
   ```
2. Run 20 Sleep/Wake cycles (and/or Hibernate cycles via `shutdown /h`, plus laptop lid close/open).
3. **Expected**:
   - Every wake restores playback without manual intervention.
   - `power-timeline.log` shows `PBT_APMSUSPEND` → `park` → `PBT_APMRESUMEAUTOMATIC` / `PBT_APMRESUMESUSPEND` → `unpark_restore` → `HEALTH check tag=... healthy=True`.
   - Process & handle counts return to baseline with no leaked `mpv.exe` or `LockscreenGif.exe --wallpaper-player` instances.

---

## 4. Modern Standby Drain (`powercfg /sleepstudy`)
1. Before testing, run in an elevated prompt:
   ```cmd
   powercfg /sleepstudy /output "%USERPROFILE%\Desktop\sleepstudy-before.html"
   ```
2. Leave PC in Modern Standby for 30+ minutes with a wallpaper active (and `Free resources when the screen is off or locked` = **ON**).
3. Wake and run:
   ```cmd
   powercfg /sleepstudy /output "%USERPROFILE%\Desktop\sleepstudy-after.html"
   ```
   **Expected**: Player is parked on suspend (`0%` GPU/CPU); LockscreenGif does not appear as a top active offender in SleepStudy.

---

## 5. Fast Startup & Autostart
1. Enable **Start with Windows** in Settings and apply a video wallpaper.
2. Perform a Windows **Shut down** (with Fast Startup enabled) and power back on.
   **Expected**: App launches silently to tray, waits up to `30 s` for `Progman`/desktop layer (`startup_shell_ready=True` in `power-timeline.log`), and restores the wallpaper cleanly.

---

## 6. Session Lock, Remote Desktop, Explorer Restart & Display Topology
- **Win+L Lock & Unlock**:
  - Lock (`Win+L`): immediately shows `Paused: locked`. Wait >120 s → `power-timeline.log` records `park reason=Paused: locked` and GPU/RAM drop to ~0. Unlock → wallpaper restores cleanly.
- **Monitor unplug / replug & Dock**:
  - Unplug/replug secondary monitor or dock/undock → `WM_DISPLAYCHANGE` triggers `+1s/+4s/+10s` health checks and re-places/recreates monitor hosts cleanly.
- **Explorer restart**:
  - Restart `explorer.exe` in Task Manager → `WM_TASKBARCREATED` re-attaches behind `SHELLDLL_DefView`.
- **Remote Desktop**:
  - Connect over RDP (`WTS_REMOTE_CONNECT`) and disconnect (`WTS_REMOTE_DISCONNECT`) → wallpaper pauses during remote/disconnected state and resumes when back on local console (`WTS_CONSOLE_CONNECT`).
- **GPU driver reset (`Win+Ctrl+Shift+B`)**:
  - Press `Win+Ctrl+Shift+B` while playing → `+1s/+4s/+10s` health checks or `WebView2 ProcessFailed` / `mpv` recovery ladder restores playback automatically.
- **Battery vs AC**:
  - Unplug AC → status chip switches to `Paused: battery`; plug AC back in → resumes `Playing`.
- **Overnight sleep**:
  - Leave wallpaper active overnight → PC sleeps cleanly, wakes to playing wallpaper next morning.

---

## 7. Measurements Log Template
Record observed values on your target hardware for both `mpv` and `WebView2`:

| State | Engine | GPU % (Video Decode / 3D) | CPU % | RAM (MB) | Wake-to-First-Frame (ms) |
|---|---|---|---|---|---|
| Playing (baseline) | mpv / WebView2 | | | | — |
| Display Off (`<120 s`, paused) | mpv / WebView2 | ~0% | ~0% | | — |
| Parked (`>=120 s` or suspend) | mpv / WebView2 | 0% | 0% | ~0 MB (child exited) | |
| After 20 Sleep/Wake cycles | mpv / WebView2 | — | — | — | Leaked PIDs: 0 |
