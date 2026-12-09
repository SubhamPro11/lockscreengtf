# Linux Animated Lockscreen Options (Design Document Only)

> **Status:** Design exploration only. **Not implemented** in `LockscreenGif.App.Linux` or `LockscreenGif.Platform.Linux`. The Windows animated lockscreen pipeline remains Windows-only and untouched.

Unlike Windows (which renders lock-screen media via a privileged system cache / `Windows.System.UserProfile.LockScreen`), Linux display managers and screen lockers are separate per-desktop components with strict Wayland/X11 security boundaries.

---

## 1. GNOME (Wayland & X11) — "Live Lock Screen" Extension (`mpv`)

- **Mechanism**: GNOME Shell's lock screen (`ScreenShield`) runs inside the privileged `gnome-shell` compositor process and rejects external layer-shell surfaces. Animated lock-screen backgrounds require a GNOME Shell extension (such as *Live Lock Screen*) that spawns `mpv` or embeds a GStreamer/Clutter texture inside `Main.layoutManager._screenShieldGroup`.
- **Pros**:
  - Integrates directly with `Super+L` / GNOME idle lock.
  - Supports GNOME Wayland where `wlr-layer-shell` is unavailable.
- **Cons**:
  - Coupled to GNOME Shell's internal JS APIs, which break frequently across GNOME 45/46/47/48 releases.
  - Requires installing and enabling a third-party GNOME Shell extension (`gnome-extensions enable ...`) outside the app.
- **Security Considerations**:
  - Extensions run in-process inside `gnome-shell` with full access to compositor state and user session; spawning `mpv` from the lock screen must disable OSD/input (`--no-osc`, `--no-input-default-bindings`, `--aid=no`) so password entry cannot be occluded or intercepted.
- **Estimated Effort**: Medium–High (extension maintenance per GNOME release + IPC bridge).

---

## 2. Hyprland (`hyprlock` + Overlay Layer Player)

- **Mechanism**: `hyprlock` uses `ext-session-lock-v1` (Wayland session-lock protocol). Under `ext-session-lock-v1`, regular `wlr-layer-shell` overlay surfaces (including `mpvpaper` on `overlay`) are **hidden** while the lock surface is active, unless `hyprlock` itself renders a shader/background or an integrated lock-surface client renders frames directly onto the `ext_session_lock_surface_v1`.
- **Pros**:
  - Clean `ext-session-lock-v1` protocol isolation; password prompt always remains authoritative.
  - `mpv` / `libmpv` could render into a dedicated `ext_session_lock_surface_v1` if combined with PAM authentication, or `hyprlock` can be configured with a pre-rendered frame/shader.
- **Cons**:
  - Running a second `mpvpaper` process on the `overlay` layer does **not** appear above `ext-session-lock-v1` in compliant compositors (it is intentionally suppressed for security).
  - Implementing a custom `ext-session-lock-v1` locker requires PAM integration (`pam_authenticate`), which is security-critical.
- **Security Considerations**:
  - Screen lockers are a security boundary: a crash in the video decoder inside a lock-screen client can leave the session locked or expose the desktop if not backed by `ext-session-lock-v1`'s fail-closed black screen.
- **Estimated Effort**: High if writing a custom `ext-session-lock-v1` + PAM client; Low if limited to static/shader config generation for `hyprlock`.

---

## 3. KDE Plasma 6 (`kscreenlocker` / `QML` Wallpaper Plugin)

- **Mechanism**: KDE Plasma's `kscreenlocker_greet` loads Plasma Wallpaper QML plugins (`org.kde.plasma.wallpaper`) for the lock screen, using Qt Multimedia / `mpv` QML wrappers.
- **Known Issue (Maximized Windows / Occlusion)**:
  - Many animated Plasma wallpaper plugins pause playback when a window is maximized or fullscreen on the desktop, or share configuration state with the desktop wallpaper plugin. If lock-screen mode reuses the desktop occlusion/pause state without resetting it on `Lock`, the lock screen can appear frozen on the last frame when a maximized window was open before locking.
- **Pros**:
  - Native Plasma QML plugin architecture supports hardware-accelerated video cleanly on both Wayland and X11.
  - `kscreenlocker` isolates the greeter from the compositor.
- **Cons**:
  - Requires packaging a QML plugin (`metadata.json` + `main.qml`) into `~/.local/share/plasma/wallpapers/` and writing `~/.config/kscreenlockerrc`.
  - Qt Multimedia codec availability varies by distro (`gstreamer1.0-libav` / `qt6-multimedia`).
- **Security Considerations**:
  - `kscreenlocker_greet` runs sandboxed/isolated; external processes should not be spawned with interactive input. Disabling audio and keyboard bindings on lock-screen playback is mandatory.
- **Estimated Effort**: Medium (QML plugin + `kwriteconfig6` integration + explicit lock-state unpause).

---

## 4. SDDM Login Themes (Display Manager / Greeter)

- **Mechanism**: SDDM runs as a system service (`sddm` user) before user login and renders QML themes from `/usr/share/sddm/themes/<theme>/` using Qt5/Qt6 `MediaPlayer` + `VideoOutput`.
- **Pros**:
  - Works independently of the user's desktop environment (GNOME, KDE, Hyprland, Sway).
  - True "pre-login" animated background on boot and logout.
- **Cons**:
  - Requires **root privileges** (`pkexec` / `sudo`) to write into `/usr/share/sddm/themes/` and `/etc/sddm.conf.d/`.
  - User home directories (and encrypted `/home`) are unreadable by the `sddm` system user, so media must be copied into `/usr/share/sddm/themes/...`.
- **Security Considerations**:
  - Writing to `/usr/share/sddm/themes/` requires privilege escalation and strict path/size validation to avoid filling `/`.
  - Media files played by `sddm` run as the unprivileged `sddm` user, but decoder bugs (GStreamer/FFmpeg) on untrusted media at the login screen expand attack surface.
- **Estimated Effort**: Medium (privileged helper via `pkexec` + SDDM QML theme template).

---

## Summary Comparison

| Target | Mechanism | Security Risk | Effort | Recommended First Target? |
|---|---|---|---|---|
| **GNOME** | Shell extension (`mpv`) | Medium (in-process Shell JS) | Medium–High | No (fragile across GNOME versions) |
| **Hyprland** | `ext-session-lock-v1` / `hyprlock` | High (PAM / lock boundary) | High | No |
| **KDE Plasma 6** | Plasma Wallpaper QML plugin | Low–Medium (`kscreenlocker` isolated) | Medium | **Yes** (cleanest user-space boundary) |
| **SDDM** | System QML theme (`pkexec`) | Medium (root install + greeter codecs) | Medium | Optional (login screen, not session lock) |
