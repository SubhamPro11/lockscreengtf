# Lockscreen Reliability Manual Test Checklist

Run this checklist on a Release build before shipping `lockscreen-reliability`.

## 1. Setup & Compatibility Check
- [ ] **Clean VM / Picture mode**: Open **Lockscreen → System Prerequisites → Check setup** (or **Settings → Check setup**). Confirm all 9 checks pass with `"Everything looks ready."`
- [ ] **Spotlight mode**: Switch Windows Lock Screen to **Windows spotlight**, click **Re-check**, and verify **Needs attention** with the **Open Windows Settings** (`ms-settings:lockscreen`) link.
- [ ] **Slideshow mode**: Switch Windows Lock Screen to **Slideshow**, click **Re-check**, and verify **Needs attention**.
- [ ] **Policy set**: Set `HKLM\SOFTWARE\Policies\Microsoft\Windows\Personalization\NoChangingLockScreen = 1` in a test VM, click **Re-check**, and verify **Cannot continue** without modifying policy keys.
- [ ] **No cache folders**: On a fresh profile with 0 `LockScreen*` cache folders, verify **Needs attention** with instructions to select a Picture, lock/unlock once, and re-check.
- [ ] **Standard user**: Run as a non-admin user and confirm **Account privileges** reports `Administrator: No` (with no username or SID shown), and **Copy results** produces redacted text.

## 2. Health Check & Update Simulation
- [ ] Apply a GIF or video lockscreen successfully.
- [ ] Edit `%LocalAppData%\LockscreenGif\library\apply-record.json` and change `OsUbr` (or `OsBuild`) to an older number.
- [ ] Reopen LockscreenGif on the Lockscreen tab: confirm the non-blocking **Lockscreen may need re-apply** `InfoBar` appears (`"We can't confirm it, but Windows was updated since you applied this."`) with **Re-apply** and **Dismiss for this version**.
- [ ] Click **Dismiss for this version**, restart, and confirm the banner stays dismissed for that build.

## 3. My Lockscreens Library
- [ ] Apply 2–3 GIFs/videos and open **My Lockscreens**.
- [ ] Test **Favorite**, **Rename**, **Delete**, and **Apply again** (verify **Apply again** flows through the normal `PreElevationDialog` and apply progress).
- [ ] Verify used space readout and **Clear history** (favorites and the currently active item are preserved).
- [ ] Delete a stored `.gif` from `%LocalAppData%\LockscreenGif\library\media\`, reopen **My Lockscreens**, and confirm `"File missing"` with **Remove**.
- [ ] Corrupt `%LocalAppData%\LockscreenGif\library\lockscreen-library.json`: confirm `.bak` recovery or `.corrupt-<timestamp>` move-aside with a friendly notice.

## 4. Report a Problem
- [ ] Trigger a failed apply (e.g., simulate failure) and click **Report a problem** on the error `InfoBar` (or test via **Settings → Report a problem**).
- [ ] Verify **Open GitHub Issue** opens `https://github.com/SubhamPro11/lockscreengtf/issues/new` (`< 6000` chars) with no usernames, SIDs, or file paths/names, and **Copy diagnostic summary** + **Export Diagnostics ZIP** work cleanly.

## 5. Preview Overlay, Safe Area & Quality Presets
- [ ] Load a video and toggle **Show lock screen overlay** and **Safe area guide** on/off; verify at **100%**, **150%**, and **200%** Windows display scaling and text scaling.
- [ ] Switch between **Small**, **Balanced** (default), and **Best** presets; confirm **Balanced** uses `Original` resolution, `All source frames`, and quality `85` (identical to baseline).
- [ ] Adjust trim/FPS/quality and confirm `EST. GIF SIZE` updates to `"about X.X MB"` after the 450ms debounce without stalling the UI.

## 6. Startup, Idle & Accessibility
- [ ] Confirm zero network requests on cold start and normal startup time.
- [ ] Leave the Lockscreen page open and idle: confirm 0% GPU/CPU idle animation overhead.
- [ ] Complete a full **Keyboard-only** pass (Tab/Shift+Tab/Enter/Space/Esc), **Narrator** pass, and **Windows High Contrast** theme pass.
