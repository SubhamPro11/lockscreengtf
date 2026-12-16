# UI Fix Pass — Visual & Accessibility Checklist

1. **Capsule Buttons (100%, 150%, 200% text scale)**
   - Inspect `"Browse videos…"` and `"Browse GIFs…"` on Lockscreen, plus action buttons on Home, Cloud, Diagnostics, and Settings.
   - Verify circular capsule ends (no elliptical distortion) at 100%, 150%, and 200% Windows text scaling.
2. **Left Navigation Rail Selection**
   - Click and arrow-key through every item (`Home`, `Lockscreen`, `Desktop wallpaper`, `Cloud`, `Diagnostics`, `Settings` at bottom).
   - Verify `44 px` item height, `4 px` gap between items, `8 px` side inset, `12 px` rounded highlight, vertically centered icon/text, and zero clipping on hover, pressed, or selected states.
3. **`"In dev"` Badge & Rail Width**
   - Verify `"In dev"` beside `"Desktop wallpaper"` is never truncated at `280 px` open rail width.
   - Narrow window below `900 px` (`Compact` mode) and verify `"In dev"` still appears in the Desktop Wallpaper page header.
4. **Content Column & Alignment**
   - Resize window across `1920`, `1280`, `900`, and `700 px` widths on every page (`Home`, `Lockscreen`, `Desktop wallpaper`, `Cloud`, `Diagnostics`, `Settings`).
   - Verify `1040 px` centered max width, matching left edges for titles, subtitles, and first cards, smooth shrinking below `1040 px` with `24–28 px` padding, and vertical scrolling with no clipping.
5. **Top of Window & Drop Zone**
   - Verify brand mark + `"LockscreenGif"` at top left is unclipped inside the `48 px` title bar and has an `8 px` gap above the first rail item.
   - Verify the Lockscreen drop zone has symmetrical dashed corners, wrapped supported-formats text (`MP4 · WebM · MOV · MKV · AVI · GIF — up to 4K`), and centered buttons.
6. **Themes, High Contrast, Keyboard & Narrator**
   - Test in `Ember` and `Paper` (plus `High Contrast`), `100% / 125% / 150% / 200%` Windows display scale, and Windows text size slider at maximum (`200%`).
   - Verify `2 px` `FocusRing` on rail items and buttons via `Tab` / arrow keys, and verify Narrator announces each rail item's label and selected state.
