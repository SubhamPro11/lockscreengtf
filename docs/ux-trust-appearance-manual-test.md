# Manual Test Checklist — Restore, Keep-or-Undo, Wallpaper Appearance & Try a Sample

## 1. Restore Windows Lock Screen
- [ ] **Wallpaper only**: Start a live wallpaper. Open **Home -> Safety -> Restore Windows lock screen**, check only *Stop the live wallpaper*, click **Restore**. Confirm the wallpaper stops, original desktop wallpaper returns, and your library files remain intact.
- [ ] **Lockscreen only**: With an animated lock screen applied and no wallpaper running, open **Settings -> Restore Windows lock screen**. Confirm *Stop the live wallpaper* is unchecked by default and *Restore the Windows lock screen* is checked. Click **Restore** and confirm UAC restores the standard Windows lock screen.
- [ ] **Both active**: Run both an animated lock screen and a live wallpaper; check both boxes and click **Restore**. Confirm both revert cleanly.
- [ ] **UAC declined**: Check both boxes, click **Restore**, and click **No** on the UAC prompt. Confirm the live wallpaper still stops, the dialog reports *"Live wallpaper: stopped"* and *"Windows lock screen: Administrator approval was declined"*, and offers **Retry**.
- [ ] **Nothing active**: With neither active, open Restore and verify the dialog still opens without assuming prior state.

## 2. See It Now & Keep-or-Undo
- [ ] **See it now**: Apply a lock screen animation. On the success InfoBar, click **See it now** and confirm the 5-second countdown dialog opens and locks the workstation.
- [ ] **Keep**: Unlock and confirm `"Did your new lock screen look right?"` appears on **Home** and **Lockscreen**. Click **Keep** and confirm the banner clears and does not return on relaunch.
- [ ] **Undo**: Apply again, click **Undo** on the InfoBar, confirm the standard confirmation dialog appears, and verify the lock screen reverts.
- [ ] **Survives restart & 24h expiry**: Apply, close LockscreenGif before clicking Keep/Undo, relaunch, and confirm the InfoBar reappears. Advance system clock (or edit `appliedAtUtc` in `%LocalAppData%\LockscreenGif\pending-lockscreen-decision.json` to > 24 h ago), relaunch, and confirm the InfoBar is expired and cleared.

## 3. Wallpaper Appearance (mpv & WebView2)
- [ ] **mpv live sliders**: Switch renderer to `mpv`, play a video, open **Appearance** (`Expander`), adjust **Dim** (0–70%), **Saturation** (0–200%), and **Speed** (0.25–2.0×). Confirm smooth ~150 ms debounced live updates, per-control **Reset**, and **Reset all**.
- [ ] **WebView2 live sliders**: Switch renderer to `WebView2`, repeat Dim, Saturation, Speed, and **Reset all**.
- [ ] **Focus point**: Drag the dot on the 16:9 Focus point pad and test arrow keys on both wide (16:9) and tall (9:16) monitors.
- [ ] **Persistence & recovery**: Set non-default Appearance, release the slider, close and reopen the app, put PC to sleep and resume, and change monitor layout — confirm Appearance persists and re-applies automatically.
- [ ] **Old settings file**: Load an older `WallpaperSettings.json` without `savedAppearance` and confirm neutral defaults (`0%`, `100%`, `1.00×`, `Center`) load without error.

## 4. Try a Sample
- [ ] **Online with cached catalog**: When no lock screen is set (Home) and in the empty Lockscreen drop zone, confirm **"No video? Try a sample"** appears, lists up to 4 starter items (`<= 5 MB`), downloads with progress, and opens directly in the Lockscreen apply flow.
- [ ] **Offline / empty**: Disconnect network (or remove starter items from `catalog.json`) and confirm the button is hidden without making startup network calls.

## 5. Accessibility, Scaling & Themes
- [ ] **Keyboard-only & Narrator**: Tab through Restore dialog checkboxes/buttons, Keep/Undo InfoBar, Appearance sliders, Focus point pad (arrow keys), and Try a sample dialog; confirm clear `AutomationProperties.Name` announcements.
- [ ] **200% text scale & High Contrast**: Verify no clipped labels or chips on Home, Lockscreen, Wallpaper Appearance, and Settings.
- [ ] **Themes**: Check all new dialogs, InfoBars, and Focus point pad in **Ember** (dark) and **Paper** (light).
