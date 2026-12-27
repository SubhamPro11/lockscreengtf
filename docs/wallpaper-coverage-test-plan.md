# Desktop Wallpaper Coverage Test Plan

This document covers verification for **"Pause when desktop is covered"** (`PureDesktopCoverageEvaluator`, `CoverageHysteresis`, `DesktopCoverageEvaluator`, `WallpaperPerformanceMonitor`, and `DesktopWallpaperPage`).

---

## 1. Scenario Matrix (a–q)

Run the Release build of `LockscreenGif.exe` with an active desktop wallpaper and `"Pause when desktop is covered"` enabled (`Balanced` 95%):

| # | Scenario | Expected Result |
|---|----------|-----------------|
| a | Maximize Notepad | Pauses within ~250 ms; status chip shows `Paused: covered by Notepad`. |
| b | Maximize LockscreenGif main window | Pauses within ~250 ms; status chip shows `Paused: covered by LockscreenGif` (`isOurMainWindow` counted). |
| c | Two windows snapped left/right | Pauses within ~250 ms (`>99%` union work-area coverage); status chip shows `Paused: covered by windows` (or dominant app). |
| d | Three or four tiled windows | Pauses within ~250 ms (`>99%` union work-area coverage). |
| e | Single window covering ~90% of work area | Stays **Playing** at `Balanced (95%)`; pauses if Sensitivity is switched to `Early (90%)`. |
| f | Maximized window on 2nd monitor only | In `DuplicatePerMonitor` mode, only monitor 2 pauses; monitor 1 stays playing. In `SpanAllMonitors`, stays playing until all monitors are covered. |
| g | Minimize then restore covering window | Resumes ~400 ms after minimize; pauses ~250 ms after restore. |
| h | `Win+D` and restore | Resumes ~400 ms after `Win+D`; pauses ~250 ms after restore. |
| i | Close the covering window | Resumes ~400 ms after close. |
| j | Switch virtual desktop and back | Uncovered desktop resumes ~400 ms after switch; switching back pauses within ~250 ms. |
| k | `Alt+Tab` and Task View | Brief `<400 ms` uncover does not flicker playback. |
| l | Drag a window quickly across screen | 100 ms leading-edge WinEvent coalescing caps evaluations (~10/sec max); 400 ms uncover hysteresis prevents flicker. |
| m | UWP/WinUI app (Settings, Calculator) | Maximized Settings pauses; small Calculator does not. |
| n | Browser in `F11` fullscreen | Pauses immediately (`PauseWhenFullscreenAppActive` / coverage). |
| o | Third-party top toolbar/shell reserving space | Monitor `rcWork` excludes the toolbar, so maximized windows still reach 100% of `rcWork`. |
| p | Display or DPI change while covered | Re-evaluates in physical pixels (`PerMonitorV2`); covered state updates accurately. |
| q | Toggle OFF while paused-by-cover, then ON | Toggle OFF resumes immediately and unhooks WinEvent/5s timer; toggle ON re-hooks and pauses if covered. |

---

## 2. Reading `coverage-timeline.log`

Location: `%LocalAppData%\LockscreenGif\wallpaper-logs\coverage-timeline.log` (rotates at 1 MB to `coverage-timeline.log.1`).

Example entry fields:
```text
2026-12-27 08:15:02.123 +05:30 [1234] trigger=0x0003 rawCovered=True debouncedCovered=False pendingMs=250 overall=Covered monitors=[mon0:covered=True,frac=100.0%] windows=[LockscreenGif/WinUIDesktopWin32WindowClass[0,0,1920,1032 ex=0x100 main=True]:counted; explorer/Shell_TrayWnd:ignored(shell-or-desktop)]
```
- `trigger=0xXXXX`: WinEvent ID that triggered evaluation (`0x0003` foreground, `0x800B` location change, `0x0000` timer/manual).
- `rawCovered` / `debouncedCovered` / `pendingMs`: raw pure evaluation vs `CoverageHysteresis` (250 ms cover, 400 ms uncover).
- `monitors=[...]`: per-monitor `covered` bool and exact work-area union fraction.
- `windows=[...]`: process name, window class, physical bounds `[L,T,R,B]`, `exStyle`, and `:counted` or `:ignored(<reason>)`. **Window titles are never logged.**

---

## 3. Adding a Pure Test Fixture

Add table-driven cases in `Tests/DesktopWallpaper.Tests/Program.cs` using `PureDesktopCoverageEvaluator.Evaluate(windows, monitors, settings)` and `CoverageHysteresis`:
- Construct synthetic `CoverageMonitorInfo(id, bounds, workArea)` and `CoverageWindowInfo(...)` records in physical pixels.
- Assert `AllMonitorsCovered`, `AnyMonitorCovered`, `Monitors[i].CoveredFraction`, and `FormatCoveragePauseReason(result)` without any Win32 calls.
- Run with:
  ```powershell
  dotnet run --project Tests/DesktopWallpaper.Tests/DesktopWallpaper.Tests.csproj -c Release
  ```
