# Manual Test Checklist (Installed MSI)

Run this checklist against an installed `LockscreenGif` MSI build on Windows 11 24H2+ (build 26100+).

## 1. Installer (Install, Upgrade, Repair, Uninstall)
- [ ] **Fresh install**: Run MSI, confirm app launches cleanly with no white flash on startup.
- [ ] **Upgrade**: Install a higher version over an existing install; confirm `WallpaperSettings.json` and lockscreen settings are preserved.
- [ ] **Repair**: Run MSI Repair; confirm `%LocalAppData%\LockscreenGif\wallpaper-cache` and autostart `Run` entry are untouched.
- [ ] **Uninstall**: Uninstall the app; confirm `%LocalAppData%\LockscreenGif\wallpaper-cache` and `HKCU\Software\Microsoft\Windows\CurrentVersion\Run\LockscreenGif` are removed, while `WallpaperSettings.json` and `SystemData` / lockscreen cache are untouched.

## 2. Startup, Single Instance & Themes
- [ ] **Cold start**: Launch normally, with `--autostart`, and start-minimized; confirm theme applies before window activation with a smooth 150 ms fade (no white flash).
- [ ] **Offline start**: Disconnect internet and launch; confirm clean startup with no unhandled error or crash.
- [ ] **Single instance**: Launch a second `LockscreenGif.exe` while the first is (a) open, (b) minimized, and (c) hidden in the tray (or moved onto a disconnected monitor); confirm the second exits immediately and the first restores, clamps to a valid monitor, and focuses.
- [ ] **Themes & High Contrast**: Switch Light ↔ Dark ↔ System and Windows High Contrast; confirm zero flicker and readable contrast everywhere.

## 3. Navigation, Transitions & Accessibility
- [ ] **Tab transitions**: Switch Lockscreen / Desktop wallpaper / Diagnostics / Settings; confirm 200 ms directional cross-fade + slide, active pill slide, and no flicker on rapid clicks.
- [ ] **Reduce motion**: Enable Settings → **Reduce motion** (and also test Windows *Animation effects = Off* and *Battery Saver = On*); confirm animations snap cleanly.
- [ ] **Keyboard-only pass**: Navigate all tabs, buttons, sliders, toggles, and Expanders (`Performance & power rules`) with `Tab` / `Shift+Tab` / `Space` / `Enter` and confirm visible focus and bring-into-view scrolling.
- [ ] **Narrator pass**: Turn on Windows Narrator; confirm status chips announce playback state changes politely and icon-only buttons have clear labels.
- [ ] **DPI & Scaling**: Test at 100%, 150%, and 200% display scaling and 200% text scaling at minimum window size (`680x520`); confirm no clipped content on any tab (`Load URL` and `Performance & power rules` remain reachable).

## 4. Desktop Wallpaper & Error Handling
- [ ] **Apply / Pause / Resume / Stop**: Test with MP4, MKV/WebM, GIF, and Web URL; confirm smooth status chip swaps and zero leftover `mpv.exe` / `ffmpeg.exe` / `--wallpaper-player` after Stop or Exit.
- [ ] **Parallel Lockscreen + Wallpaper**: Apply an animated lockscreen GIF while a desktop wallpaper is playing; confirm both work independently without interference.
- [ ] **System events**: Test Sleep/Resume, Lock (`Win+L`)/Unlock, Display change (plug/unplug monitor), Battery ↔ AC.
- [ ] **Corrupt settings recovery**: Replace `%LocalAppData%\LockscreenGif\WallpaperSettings.json` with `{bad` and launch; confirm `.bak` restores (or defaults load + `.corrupt-<timestamp>` is preserved) with a friendly notice.
- [ ] **File deleted / locked / wrong drag-drop**: Delete or lock an applied media file and click Apply/Retry (confirm friendly message + Retry); drag a folder onto the drop zone (confirm rejected cursor / friendly error).

## 5. Idle Resource Check (30-Minute Session)
- [ ] Leave the app idle on each tab and switch tabs repeatedly for 30 minutes; confirm Task Manager shows ~0% idle CPU/GPU (no continuous background animation) and stable RAM.
