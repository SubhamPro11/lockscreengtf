# UI & Theme Redesign Manual Test Checklist

## 1. Upgrade & Settings Migration
- [ ] Install over an existing version with `%LocalAppData%\LockscreenGif\theme.txt` (`Light` / `Dark` / `Default`) and verify it migrates to `Paper` / `Ember` / `System` in `appearance.json` without losing settings.

## 2. Themes, Accent & Density (Live Switch)
- [ ] Open `Settings > Appearance` and switch across `System`, `Ember`, `Paper`, `Midnight`, `Forest`, and `Mono` — verify zero flicker, zero restart, and zero page reload.
- [ ] Switch through all 8 accent swatches, toggle `Comfortable` vs `Compact` density, and toggle `Reduce transparency` / `Reduce motion`.
- [ ] Toggle Windows system Light/Dark mode while `System` theme is active and verify the app follows live.
- [ ] Toggle `"Accent from active wallpaper or lockscreen"` with an active media file and verify only the accent recolors while surfaces stay intact.
- [ ] Switch themes while a desktop wallpaper is playing and while a lockscreen apply is running.

## 3. Navigation, Layout, DPI & Accessibility
- [ ] Resize window below `900 px` width: verify the left rail collapses to icons only (`LeftCompact`) and every page scrolls without clipping.
- [ ] Move the window across monitors and disconnect/reconnect a monitor: verify `ClampWindowToWorkArea()` keeps it visible.
- [ ] Test at `100%`, `150%`, `200%` DPI and `200%` Windows text scaling across every page (`Home`, `Lockscreen`, `Desktop wallpaper`, `Cloud`, `Diagnostics`, `Settings`), including preparing/edit-range headers.
- [ ] Enable Windows High Contrast mode and verify `FocusRing` (`2 px`), buttons, cards, and text remain legible.
- [ ] Keyboard-only pass (`Tab`, `Shift+Tab`, arrow keys on rail, `Ctrl+K` Command Palette, `Ctrl+Tab`, `Escape` on dialogs) and Narrator pass (rail selected states, chips, buttons).

## 4. Extras & Tray
- [ ] On first run, verify the 3-step Welcome guide appears once and is skippable; verify `"Show welcome again"` in Settings re-opens it.
- [ ] Verify the `"What's new"` card appears on `Home` after a version bump and stays dismissed after clicking `Dismiss`.
- [ ] Verify the system tray menu (`Open LockscreenGif`, `Pause/Resume Wallpaper`, `Exit`).
