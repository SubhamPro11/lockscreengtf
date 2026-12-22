# All-Rust UI Spike Evaluation (Home Page Comparison)

## Scope
Time-boxed architectural evaluation comparing the existing **WinUI 3** Home page against hypothetical **Tauri 2** (Rust + WebView2) and **Slint** (Rust native GPU/software renderer) implementations. No product code was rewritten.

## Baseline (Measured on `master` / `artifacts\app`)
- **WinUI 3 Cold Start (to `MainWindowHandle`)**: `4577 ms`
- **WinUI 3 Idle RAM**: `197.3 MB`
- **WinUI 3 Publish Footprint**: `254.08 MB` (includes `ffmpeg.exe` `85.4 MB` + `WebView2Loader.dll` + WinAppSDK)

## Comparison Matrix (Home Page)

| Metric | WinUI 3 (Current, Measured) | Tauri 2 (WebView2, Projected) | Slint (Rust Native, Projected) |
|---|---|---|---|
| **Cold start** | `4,577 ms` | ~500–900 ms (WebView2 cold init) | ~80–200 ms |
| **Idle RAM** | `197.3 MB` | ~90–140 MB (Rust + Edge WebView2) | ~20–45 MB |
| **Idle GPU** | ~0% (Mica + static composition) | ~0% (static DOM, no CSS animations) | ~0% (damage-tracked redraws) |
| **Install size delta (UI framework)** | Baseline (`254 MB` total publish) | -80 to -110 MB (uses OS WebView2; `ffmpeg.exe` still `85 MB`) | -100 to -130 MB (static Rust binary; `ffmpeg.exe` still `85 MB`) |
| **Narrator & Keyboard A11y** | Native Windows UIA (`AutomationProperties`, `NavigationView`) | Good via Chromium/WebView2 ARIA, requires manual focus/roving tabindex | Basic (`AccessKit` support maturing; custom controls need explicit wiring) |
| **Text sharpness (100/150/200% DPI)** | Crisp (`UseLayoutRounding`, DirectWrite) | Crisp (Chromium DirectWrite) | Good with `femtovg`/`skia`, occasional fractional-DPI tuning needed |
| **Theming effort** | Already built (`DesignTokens.xaml`, 5 themes, live Mica, high contrast) | Medium (re-use `tokens/generated/tokens.css`, rebuild Windows Mica/titlebar) | High (rewrite all 5 themes, high contrast, custom controls in `.slint`) |
| **Effort to full feature parity** | **0 weeks** (production) | **8–12 weeks** (IPC bridge for every Core service, dialogs, file pickers, drag-drop) | **14–20 weeks** (custom Win32 titlebar, Mica, dialogs, thumbnail grid, a11y) |

## Recommendation: **NO (Do not rewrite the UI in Rust)**
- **Numbers**: A rewrite costs **8–20 engineering weeks** and regresses Windows-native UIA/Narrator parity, Mica/High-Contrast integration, and existing `ThemeDesign.Tests` / `WindowLifecycle.Tests` coverage. Meanwhile, keeping WinUI 3 for UI and moving CLI/updater tasks to Rust (`lsg`, `lsg-updater`) captures the reliability and footprint wins with **zero UI rewrite risk**.
