# Cloud Gallery Manual Test Checklist

Run this checklist on a Release build before shipping a Cloud Gallery update.

## 1. Cold Start & Startup Isolation
- [ ] Launch LockscreenGif with a network proxy/monitor (e.g. Fiddler/Wireshark) open.
- [ ] Confirm **zero** HTTP requests are made to the Cloud Gallery host on startup or while sitting on the Lockscreen, Desktop Wallpaper, Diagnostics, or Settings tabs.
- [ ] Confirm startup time is unchanged.

## 2. Catalog Loading & States
- [ ] Click the **Cloud** tab: catalog loads lazily and shows cards with thumbnails.
- [ ] Click **Refresh**: `If-None-Match` (`304`) or updated manifest refreshes cleanly.
- [ ] Disconnect internet and click **Refresh**: offline banner appears (`Showing cached catalog (Last updated ...)`), and previously cached cards/thumbnails remain usable.
- [ ] Set `"featureEnabled": false` in a test manifest: kill-switch banner appears cleanly.
- [ ] Set `"schemaVersion": 99` in a test manifest: `"Update the app to see new content."` banner appears.

## 3. Search, Filter, Sort & Details
- [ ] Filter by category chip and search box (title, author, tag); verify empty state and **Clear filters** button.
- [ ] Toggle sort between **Newest first** and **Title (A-Z)**.
- [ ] Open an item's details dialog: verify author, clickable license link, resolution variant picker, and **Report content** link.

## 4. Download Integrity & Lockscreen Handoff
- [ ] Start a download: verify progress bar and percentage update; click **Cancel** and verify `.part` file is removed.
- [ ] Complete a download: verify `"Use as lockscreen"` and `"Delete download"` appear.
- [ ] Click `"Use as lockscreen"`: verify the app navigates to the **Lockscreen** tab and loads the downloaded file through the normal `ProcessFileAsync` pipeline, and applying it works identically to a user-picked file.
- [ ] Verify downloaded files live only under `%LocalAppData%\LockscreenGif\cloud-cache\downloads\` as `<id>-<hash8>.<ext>` and never touch `%LocalAppData%\LockscreenGif\cache\` or `wallpaper-cache`.

## 5. Settings & Accessibility
- [ ] In **Settings**, toggle **Show Cloud gallery section** off/on and verify the **Cloud** tab hides/shows immediately.
- [ ] Click **Clear cloud cache** and verify cached download size resets to `0 MB`.
- [ ] Verify keyboard navigation (Tab/Enter/Esc), Narrator announcement (card state `"<Title>, coming soon"` and disabled button `HelpText`), 200% text scaling (no clipped chips), Light/Dark/High Contrast themes, and Reduce Motion mode (no idle animations).

## 6. Coming Soon & Probe Edge Cases
- [ ] **Coming soon via `status`**: verify dimmed thumbnail (`Opacity`), `"Coming soon"` chip, summary count (`X available · Y coming soon`), `"Show coming soon"` toggle, and disabled `"Coming soon"` Download button in details.
- [ ] **Coming soon via future `availableFrom`**: verify localized `"Available from <date>"` in details and Download disabled.
- [ ] **Coming soon via missing file (`404`)**: open an `available` item whose URL returns `404` and verify it flips in place to `"Coming soon"` with `"This lockscreen isn't available yet. Check back soon."` (no error dialog, no Retry).
- [ ] **Offline cached catalog with coming-soon items**: disconnect internet, open Cloud tab, and verify cached coming-soon items remain visible and disabled.
- [ ] **Rate-limit simulation (`429`)**: verify friendly rate-limit message + Retry button (must NOT turn into Coming soon).
- [ ] **Flip to available on Refresh**: update `catalog.json` on the server so a coming-soon item becomes available, click **Refresh**, and verify the card updates in place and enables Download.
