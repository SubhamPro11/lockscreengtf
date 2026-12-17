# UI Spacing & Shell Alignment Checklist

Use this checklist to verify the shell spacing, title bar, rail, and shared `PageContainer` alignment on branch `ui-spacing-fix`.

## 1. Title Bar
- [ ] **40 px band**: Title bar height is compact and consistent (`TitleBarHeight = 40`).
- [ ] **Vertical alignment**: `LockscreenGif` brand icon/text and Windows Minimize / Maximize / Close caption buttons share the same vertical center line.
- [ ] **Drag region**: Clicking and dragging anywhere in the free space between the brand and caption buttons moves the window; double-clicking maximizes/restores.
- [ ] **High contrast & DPI**: Check at 100%, 125%, 150%, and 200% Windows scale and in High Contrast mode — brand and caption buttons stay aligned and legible.

## 2. Left Navigation Rail & Content Panel
- [ ] **Top alignment**: The top edge of the first rail item (`Home`) aligns with the top edge of the rounded content panel (`ShellOuterGap = 8` below the title bar).
- [ ] **Rail item sizing**: Each rail item is `44` DIP high (`36` DIP in Compact density), with uniform spacing and `Settings` pinned at the bottom.
- [ ] **4-sided panel inset**: The content panel (`Surface1Brush`, `16` px `RadiusCard` on all 4 corners) has an `8` DIP inset from the window's right and bottom edges as well as from the rail.
- [ ] **Keyboard focus**: Tabbing through rail items shows unclipped `FocusRingBrush` outlines on every item including `Settings`.

## 3. Page Header & Horizontal Consistency
- [ ] **Identical left edge**: Switch across `Home` → `Lockscreen` → `Desktop wallpaper` → `Cloud` → `Diagnostics` → `Settings` at `1920`, `1366`, and `1000` px window widths — the page title's left edge and top position never jump sideways or vertically.
- [ ] **Header rhythm**: `24` DIP top padding above the title, `8` DIP between title and subtitle, `24` DIP between header and body content.
- [ ] **Bottom padding**: Scrolling to the bottom of `Lockscreen`, `Desktop wallpaper`, `Diagnostics`, and `Settings` leaves `32` DIP breathing room below the last card/link.

## 4. Window States, Monitors & Themes
- [ ] **Maximized & Restored**: Layout remains aligned in both states.
- [ ] **Top-docked taskbar / toolbar**: Move the Windows taskbar (or a top-docked bar) to the top of the screen; launch/restore the app and confirm the title bar is not hidden or offset.
- [ ] **Multi-monitor different DPI**: Drag the window between monitors with different scaling factors and confirm caption spacer and title bar re-align.
- [ ] **Themes**: Switch between `Ember`, `Paper`, `Midnight`, `Forest`, `Mono`, and `High Contrast`.
- [ ] **Idle resources**: Leave the window open and idle for 30 seconds in Task Manager — CPU stays near `0%` and GPU `3D` stays idle.
