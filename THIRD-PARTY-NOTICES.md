# Third-Party Notices and Open-Source Software Licenses

This project incorporates and redistributes third-party open-source software under their respective licenses.

---

## 1. FFmpeg

- **Project**: [https://ffmpeg.org](https://ffmpeg.org)
- **Binary Distribution**: Built by [gyan.dev](https://www.gyan.dev/ffmpeg/builds/) (Version 7.1.1 essentials build)
- **License**: GNU General Public License v3.0 (GPLv3) / GNU Lesser General Public License (LGPL)
- **Copyright**: `Copyright (c) 2000-2025 the FFmpeg developers`

FFmpeg is a leading multimedia framework to decode, encode, transcode, mux, demux, stream, filter and play pretty much anything that humans and machines have created.

LockscreenGif executes the standalone `ffmpeg.exe` binary via external command-line process invocation (`System.Diagnostics.Process`) to analyze video files and generate high-fidelity image sequences.

The source code for FFmpeg can be obtained from [https://ffmpeg.org](https://ffmpeg.org) or [https://www.gyan.dev/ffmpeg/builds/](https://www.gyan.dev/ffmpeg/builds/).

---

## 2. Gifski

- **Project**: [https://github.com/ImageOptim/gifski](https://github.com/ImageOptim/gifski)
- **Author**: Kornel Lesiński / ImageOptim
- **License**: GNU Affero General Public License v3.0 (AGPLv3)
- **Copyright**: `Copyright (c) Kornel Lesiński`

Gifski is a high-quality GIF encoder based on pngquant, producing animations with optimal color palettes and smooth gradients.

The source code for Gifski is available at [https://github.com/ImageOptim/gifski](https://github.com/ImageOptim/gifski).

---

## 3. Microsoft Windows App SDK & WinUI 3

- **Project**: [https://github.com/microsoft/WindowsAppSDK](https://github.com/microsoft/WindowsAppSDK)
- **License**: MIT License
- **Copyright**: `Copyright (c) Microsoft Corporation`

The Windows App SDK empowers desktop Windows applications with modern Windows UI 3, platform APIs, and unified lifecycle management.

---

## 4. CommunityToolkit.Mvvm

- **Project**: [https://github.com/CommunityToolkit/dotnet](https://github.com/CommunityToolkit/dotnet)
- **License**: MIT License
- **Copyright**: `Copyright (c) .NET Foundation and Contributors`

The MVVM Toolkit is a modern, fast, and modular MVVM library for .NET applications.

---

## 5. WinUIEx

- **Project**: [https://github.com/dotMorten/WinUIEx](https://github.com/dotMorten/WinUIEx)
- **Author**: Morten Nielsen
- **License**: Apache License 2.0
- **Copyright**: `Copyright (c) Morten Nielsen`

A collection of window manager helpers and system backdrop extensions for WinUI 3 applications.

---

## 6. Additional Bundled Packages

- **FFMpegCore**: MIT License — [https://github.com/rosenbjerg/FFMpegCore](https://github.com/rosenbjerg/FFMpegCore)
- **Gifski.Net**: MIT License — [https://github.com/tdmr9/Gifski.Net](https://github.com/tdmr9/Gifski.Net)
- **Microsoft.Diagnostics.Tracing.TraceEvent**: MIT License — [https://github.com/microsoft/perfview](https://github.com/microsoft/perfview)
- **WindowsDisplayAPI**: MIT License — [https://github.com/fdiskyou/WindowsDisplayAPI](https://github.com/fdiskyou/WindowsDisplayAPI)

---

## 7. mpv (Optional Video Wallpaper Engine)

- **Project**: [https://mpv.io](https://mpv.io)
- **Source Code**: [https://github.com/mpv-player/mpv](https://github.com/mpv-player/mpv)
- **License**: GNU General Public License v2.0 or later (GPLv2+) / GNU Lesser General Public License v2.1 or later (LGPLv2.1+)

When `Wallpaper\mpv\mpv.exe` is present, LockscreenGif can optionally invoke the standalone, unmodified `mpv.exe` binary as an out-of-process Desktop Wallpaper renderer (`--wid` + JSON IPC) for video formats that WebView2 cannot decode natively.

---

## 8. Bricolage Grotesque

- **Project**: [https://github.com/ateliertriay/bricolage](https://github.com/ateliertriay/bricolage)
- **License**: SIL Open Font License 1.1 (OFL-1.1)

Bundled as `Assets\Fonts\BricolageGrotesque.ttf` for application UI typography.

---

## 9. Linux Platform External Tools & Libraries

LockscreenGif for Linux (`LockscreenGif.App.Linux`, `LockscreenGif.Platform.Linux`) invokes external user-installed tools as separate OS processes (`System.Diagnostics.Process`) and does not bundle GPL source code:

- **mpvpaper**: [https://github.com/GhostNaN/mpvpaper](https://github.com/GhostNaN/mpvpaper) — GNU General Public License v3.0 (GPLv3), invoked out-of-process on wlroots Wayland compositors.
- **xwinwrap**: [https://github.com/ujjwal96/xwinwrap](https://github.com/ujjwal96/xwinwrap) — MIT / GPLv2, invoked out-of-process on X11 sessions.
- **Avalonia UI** (`Avalonia`, `Avalonia.Desktop`, `Avalonia.Themes.Fluent`): [https://avaloniaui.net](https://avaloniaui.net) — MIT License.
- **Tmds.DBus.Protocol**: [https://github.com/tmds/Tmds.DBus](https://github.com/tmds/Tmds.DBus) — MIT License.




