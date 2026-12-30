<p align="center">
  <img src="LockScreenGif/Assets/WindowIcon.png" width="96" height="96" alt="LockscreenGif Logo" />
</p>

<h1 align="center">LockscreenGif</h1>

<p align="center">
  <strong>Next-Generation Windows 11 Animated Lock Screen & Live Desktop Wallpaper Suite</strong><br>
  <em>Breathe life into your lock screen and desktop with silky-smooth video loops, animated GIFs, and interactive web wallpapers.</em>
</p>

<p align="center">
  <a href="https://github.com/SubhamPro11/lockscreengtf/actions/workflows/dotnet-desktop.yml"><img src="https://github.com/SubhamPro11/lockscreengtf/actions/workflows/dotnet-desktop.yml/badge.svg" alt="Build & Release" /></a>
  <a href="https://github.com/SubhamPro11/lockscreengtf/actions/workflows/format.yml"><img src="https://github.com/SubhamPro11/lockscreengtf/actions/workflows/format.yml/badge.svg" alt="Code Formatting" /></a>
  <a href="https://github.com/SubhamPro11/lockscreengtf"><img src="https://img.shields.io/badge/Platform-Windows%2011%2024H2%2B%20(x64)-0078D4.svg?logo=windows&logoColor=white" alt="Platform" /></a>
  <a href="https://dotnet.microsoft.com/download/dotnet/10.0"><img src="https://img.shields.io/badge/.NET-10%20Desktop-512BD4.svg?logo=dotnet&logoColor=white" alt=".NET 10" /></a>
  <a href="https://github.com/SubhamPro11/lockscreengtf/releases"><img src="https://img.shields.io/badge/Version-v4.27-brightgreen.svg" alt="Version v4.27" /></a>
  <a href="https://github.com/SubhamPro11/lockscreengtf/releases"><img src="https://img.shields.io/github/v/release/SubhamPro11/lockscreengtf?label=Release&color=success" alt="Latest Release" /></a>
  <a href="LICENSE.txt"><img src="https://img.shields.io/badge/License-MIT-blue.svg" alt="License: MIT" /></a>
</p>

<p align="center">
  <a href="https://github.com/SubhamPro11/lockscreengtf/releases/latest"><b>🚀 Download Installer</b></a> •
  <a href="https://github.com/SubhamPro11/lockscreengtf/releases/latest"><b>📦 Portable ZIP</b></a> •
  <a href="https://lockscreen-gtf-web.morbius.workers.dev"><b>🌐 Official Website</b></a> •
  <a href="#-screenshots"><b>🖼️ Screenshots</b></a> •
  <a href="#-quick-start"><b>⚡ Quick Start</b></a> •
  <a href="docs/DESKTOP_WALLPAPER.md"><b>📖 Developer Guide</b></a>
</p>

---

## 🖼️ Screenshots

<p align="center">
  <img src="docs/preview.png" alt="LockscreenGif Home Interface" width="820" />
  <br>
  <sub><b>Home Dashboard</b> — Left navigation rail, Now active cards, Quick actions, Recent files with thumbnails, and Command Palette (<code>Ctrl+K</code>).</sub>
</p>

<table>
  <tr>
    <td align="center" width="50%">
      <img src="docs/lockscreen-preview.png" alt="Lockscreen Studio" width="100%" />
      <br>
      <sub><b>Lockscreen Studio</b><br>Drag-and-drop video/GIF trimmer, recent media thumbnails, and expandable Windows readiness check.</sub>
    </td>
    <td align="center" width="50%">
      <img src="docs/wallpaper-preview.png" alt="Live Desktop Wallpaper Engine" width="100%" />
      <br>
      <sub><b>Live Desktop Wallpaper <i>(In Development)</i></b><br>Media thumbnail preview, URL validation, multi-monitor layouts, and per-monitor coverage &amp; power rules.</sub>
    </td>
  </tr>
  <tr>
    <td align="center" colspan="2">
      <img src="docs/settings-preview.png" alt="Themes and Appearance Settings" width="820" />
      <br>
      <sub><b>Fluent Settings &amp; About</b><br>Organized Appearance, Application behaviour, System integration, Diagnostics, Advanced overrides, and Fluent About cards.</sub>
    </td>
  </tr>
</table>

---

## ✨ Features at a Glance

| Feature | Description |
|---|---|
| 🔒 **Native Animated Lock Screen** | Converts high-FPS videos and GIFs into Windows lock-screen cache animations via **FFmpeg + Gifski**. Rendered natively by `dwm.exe` — the app closes with **0% ongoing CPU and 0 MB RAM usage**. |
| 🖥️ **Live Desktop Wallpaper** *(In Dev)* | Isolated out-of-process player rendering behind Windows desktop icons (supports Windows 10/11 classic `WorkerW` and Windows 11 24H2+/26H2 raised-desktop `Progman`), with self-healing Z-order & crash recovery. |
| 🎞️ **Dual Playback Engines & Slim Installer** | On-demand SHA-256 verified **mpv** (`--vo=gpu`, `--gpu-api=d3d11`, `--hwdec=d3d11va`, `--media-controls=no`, keeping the MSI **~94 MB**) as the default video renderer, with **WebView2** fallback and optional **1080p 30fps H.264** cache optimization (`wallpaper-cache` capped at 256 MB). |
| ⚡ **Event-Driven Power, Coverage & Audio Guard** | Exact work-area rectangle-union coverage (per-monitor pause, 250 ms/400 ms hysteresis, `Early`/`Balanced`/`Strict` sensitivity, ignore list, and *"Why is it paused?"* flyout), battery/Energy Saver FPS pacing, **EcoQoS**, **Auto-mute**, and real `WTS` + `OpenInputDesktop` lock detection. |
| 🔁 **Playlist Rotation & Async Persistence** | Built-in automatic wallpaper rotation (`5m`–`24h` or next-on-demand) with atomic async settings persistence. |
| 📊 **Live Process-Tree & GPU Telemetry** | Real-time CPU, RAM, Windows **GPU Engine** utilization, and active hardware decoder readout (`d3d11va`) across the player and child processes, active only while the Desktop Wallpaper page is visible. |
| 🎵 **Audio-Reactive Visuals** | Real-time WASAPI audio loopback streaming with spectrum analysis for interactive web wallpapers. |
| 📥 **Close-to-Tray & Single Instance** | Minimizes cleanly to the system tray by default (configurable in **Settings**), restores on double-click or relaunch, and respects Windows shutdown/sign-out. |
| 🛡️ **Fail-Safe Restoration** | Backs up your static desktop wallpaper and restores cleanly on stop, exit, parent crash, or `explorer.exe` restart. |
| ☁️ **Cloud Gallery** | Browse curated animated lockscreens with search, category filters, resolution variants, *Coming soon* previews, LRU-capped local `cloud-cache`, and one-click lockscreen apply. |
| ⌨️ **Command Palette & Left Rail** | Collapsible left navigation rail (`Home`, `Lockscreen`, `Desktop wallpaper`, `Cloud`, `Diagnostics`, `Settings`) and `Ctrl+K` Command Palette for keyboard-first navigation. |
| 🎨 **Token-Based Theme Engine** | Live-switching **Ember**, **Paper**, **Midnight**, **Forest**, **Mono**, **System**, and **High Contrast** themes, 8 accessible accent swatches, Comfortable/Compact density, Mica backdrop (with solid fallback), and reduced-motion/transparency support. |

---

## 🎯 Dual Experience: Lock Screen vs. Desktop Wallpaper

| Capability | 🔒 Animated Lock Screen | 🖥️ Live Desktop Wallpaper *(In Dev)* |
|---|---|---|
| **Rendering Host** | Windows System Compositor (`dwm.exe`) | Isolated player (`mpv` default for videos / `WebView2` for HTML & web) behind `SHELLDLL_DefView` |
| **Ongoing Resource Usage** | **0% CPU / 0 MB RAM** (App exits cleanly) | GPU hardware decoded (`d3d11va`); event-driven auto-pause & EcoQoS |
| **Supported Formats** | Videos (`.mp4`, `.webm`, `.mkv`), GIFs | Videos, GIFs, HTML5, WebGL, Web URLs, Static Graphics |
| **Multi-Monitor Modes** | Primary Lock Display | Span all displays, Duplicate, or Single display |
| **Audio Playback** | Silent (Windows Lock Screen standard) | Volume control, Mute toggle, WASAPI Audio Reactivity |
| **Process Isolation** | Dedicated elevated helper (`SystemData` only) | Separate `wallpaper-cache` and isolated player process |

---

## 🚀 Quick Start

### 1. Animated Lock Screen in 3 Steps
1. **Choose Animation**: Drag and drop any video (`.mp4`, `.webm`, `.mov`, `.mkv`) or animated `.gif` into the **Lockscreen** tab (or browse curated clips in **Cloud**).
2. **Trim & Customize**: Scrub through the timeline, set Start/End points, adjust playback speed, and pick your target resolution and frame rate.
3. **Apply**: Click **Set Animated Lockscreen**. LockscreenGif uses FFmpeg and Gifski to generate crisp cache frames, then lets you verify immediately with the in-app **Live Smoke Test**.

### 2. Live Desktop Wallpaper *(In Development)*
1. Switch to the **Desktop wallpaper** tab.
2. Select a video/GIF or enter a web URL/HTML file.
3. Pick your display layout (**Span**, **Duplicate**, or **Single**), **Video renderer** (`mpv (recommended)` / `WebView2`), **Performance & power rules** (coverage sensitivity, battery FPS pacing, playlist rotation), **Appearance** sliders, and optional **1080p 30fps** cache optimization.
4. Click **Apply to desktop** — your wallpaper runs behind desktop icons and keeps playing when you close the window to the system tray (configurable under **Settings > Application behaviour > When I close the window**).

---

## 📂 Supported Formats

- 🎬 **Video**: `.mp4`, `.webm`, `.mkv`, `.mov`, `.avi`, `.wmv`, `.flv` *(Hardware-accelerated `mpv` with D3D11VA by default; automatic WebView2 fallback)*
- 🎞️ **Animation**: Animated `.gif`, animated `.webp`
- 🌐 **Interactive Web**: Local `.html` files, WebGL shaders, Canvas animations, HTTP/HTTPS URLs *(Microsoft Edge WebView2)*
- 🖼️ **Static Graphics**: `.png`, `.jpg`, `.jpeg`, `.bmp`

---

## 💻 System Requirements

| Specification | Minimum | Recommended |
|---|---|---|
| **OS** | Windows 11 24H2 (Build 26100+) 64-bit | Windows 11 24H2 / 25H2 / 26H2 (x64) |
| **Architecture** | x64 (AMD64 / Intel 64) | Multi-core x64 processor |
| **Runtime** | [.NET 10 Desktop Runtime (x64)](https://dotnet.microsoft.com/download/dotnet/10.0) | Bundled / Automated |
| **UI Framework** | Windows App SDK 1.8+ | Bundled with installer |
| **Web Runtime** | Microsoft Edge WebView2 Evergreen | Pre-installed on Windows 11 |

---

## 📦 Installation

Choose your preferred installation method from [GitHub Releases](https://github.com/SubhamPro11/lockscreengtf/releases):

### Option A: MSI Installer (Recommended)
Download `LockscreenGif-*-x64.msi` and run it for Start menu integration, desktop shortcuts, and clean upgrades.

### Option B: Portable Package
Download `LockscreenGif-*-win-x64.zip`, extract anywhere, and run `LockscreenGif.exe` with no installation required.

> [!NOTE]
> **Windows SmartScreen / Smart App Control Notice:**  
> Because LockscreenGif is an independent open-source project without an enterprise EV certificate, Windows SmartScreen may show *"Windows protected your PC — Unknown publisher"*. Click **More info** → **Run anyway**. All source code is public, builds are automated via GitHub Actions, and releases are scanned for malware.

---

## 🛠️ Building from Source

### Prerequisites
- [Windows 11 SDK (10.0.26100.0)](https://developer.microsoft.com/en-us/windows/downloads/windows-sdk/)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0)
- PowerShell 7+ (`pwsh`)

### Build & Test Steps

```powershell
# 1. Clone repository
git clone https://github.com/SubhamPro11/lockscreengtf.git
cd lockscreengtf

# 2. Restore tools and dependencies
dotnet tool restore
dotnet restore

# 3. Build in Release mode for x64
dotnet build LockScreenGif/LockScreenGif.csproj -c Release -p:Platform=x64

# 4. Run all regression test suites
pwsh -NoProfile -ExecutionPolicy Bypass -File scripts/run-all-tests.ps1

# 5. Publish distribution folder
dotnet publish LockScreenGif/LockscreenGif.csproj -c Release -p:PublishProfile=FolderProfile.pubxml
```

---

## 🔒 Security, Diagnostics & Privacy

- **Safe Privilege Boundary**: Writing to the protected Windows lock-screen cache (`SystemData`) is isolated to `LockscreenGif.Privileged.Helper.exe` (with strict normalized path-allowlist validation), invoked only when setting or removing the lock screen.
- **Privacy First**: Anonymous telemetry records only basic operational counts via PostHog (EU cluster). **No file paths, media names, or personal identifiers are ever collected.** Toggle off anytime under **Settings > Diagnostics & privacy**. See [docs/analytics.md](docs/analytics.md).
- **Report a Problem (Privacy-Safe Bundles)**: Under **Settings > Diagnostics & privacy > Application logs > Report a problem**, generate a local diagnostic `.zip` (`LockscreenGif-report-*.zip`) with fail-closed redaction of usernames, profile/OneDrive/media paths, machine names, SIDs, emails, IPs, and MACs.
- **Diagnostics, Heartbeat & In-App Updates**: Extended OS/UBR, feature flag, lockscreen policy, and `GIF89a` cache checks in Diagnostics; `wallpaper-attach.log` 60-second heartbeat diagnostics; and verified in-app `.msi` updates with progress, cancel, and clean shutdown handoff in **Settings**.

---

## 👨‍💻 Author & Maintainer

Created and maintained by **Subham Kumar ([SubhamPro11](https://github.com/SubhamPro11))**.

Third-party notices and license disclosures (FFmpeg, Gifski, Bricolage Grotesque, optional mpv, Windows App SDK, etc.) are listed in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md) and inside the app under **Settings > About > Resources and community > Licenses and Components**.

---

## 📄 License

Released under the [MIT License](LICENSE.txt).

```text
Copyright (c) 2026 Subham Kumar (SubhamPro11)
```
