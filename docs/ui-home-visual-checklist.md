# Home & Cross-Page UI Visual Verification Checklist

## 1. Responsive Widths (Home & All Pages)
- [ ] **1920 px**: `1040 px` centered content column, `280 px` open left rail, title and first card share the exact left edge, `<= 16 px` gap below title bar.
- [ ] **1280 px**: `1040 px` centered column, `Now active` 2-column cards aligned at top (`160×90` thumbnails, bottom-right actions).
- [ ] **900 px**: Left rail transitions to compact icon-only mode (`LeftCompact`), `"In dev"` chip remains visible in Desktop Wallpaper header.
- [ ] **700 px**: Content shrinks smoothly with `24–28 px` side padding, vertical scrolling active with `>= 32 px` bottom padding, zero clipping.

## 2. Scale, Text Size & Typography
- [ ] Test at **100%**, **125%**, **150%**, and **200%** Windows display scaling.
- [ ] Test with Windows **Text size slider at maximum (200%)**: capsule buttons (`PillCornerRadiusHelper`), `"Recent files"` (`96×54` thumbnail + 1-line title + type/date), and `"What's new"` structured items do not clip.
- [ ] Verify Devanagari / Hindi file names (e.g. `दीवाली-nights-festival.mp4`), emoji names (`🔥 Neon City.mp4`), and long hyphenated slugs render cleanly with end ellipsis and full-name tooltips.

## 3. Themes, States & Interactions
- [ ] Verify **Ember**, **Paper**, and **High Contrast** themes: `FocusRing` (`2 px`), `3×18 px` selected rail indicator, hover surface + `2 px` lift, and pressed states.
- [ ] Verify **Empty states**: Lockscreen `"Not set"` (`"Set lockscreen"` button) and Recent files empty card (`"Choose a file"`).
- [ ] Verify **Wallpaper states**: Playing (`"Manage"` + `"Pause"`), Paused (`"Manage"` + `"Resume"` + reason chip), and Not running (`"Set wallpaper"`).
- [ ] Verify **Recent files** context menu (`Apply as lockscreen`, `Set as wallpaper`, `Show in folder`, `Remove from list`), `Delete` key removal, and drag-and-drop `"Lockscreen or Wallpaper?"` prompt.

## 4. Accessibility
- [ ] **Keyboard-only pass**: `Tab` / `Shift+Tab`, arrow keys on rail and recent cards, `Enter` to open, `Delete` to remove, `Ctrl+K` Command Palette.
- [ ] **Narrator pass**: announces selected rail items, contextual card buttons (`"Change lockscreen"`, `"Pause desktop wallpaper"`), `"Dismiss"` icon button, and status chips.
