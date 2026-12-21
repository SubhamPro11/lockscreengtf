# Seamless Updates & Rust Helper Contract

## `lsg-updater.exe` Contract
- **Location**: `%AppDir%\lsg-updater.exe` (installed alongside `LockScreenGif.exe`), behind the `UseRustUpdater` flag in `%LocalAppData%\LockscreenGif\update-settings.json` (default `false`; falls back to the PowerShell `msiexec` launcher).
- **CLI**:
  ```text
  lsg-updater.exe --msi <path> --sha256 <hex> --pid <app pid> --relaunch <exe path> [--passive | --silent]
  ```
- **Security & Validation**:
  1. Refuses any MSI path outside `%LocalAppData%\LockscreenGif\updates\`.
  2. Verifies `.msi` extension, OLE2 Compound File header (`D0 CF 11 E0 A1 B1 1A E1`), and exact SHA-256 match.
  3. Verifies Authenticode signature via `WinVerifyTrust` when the file is signed (unsigned dev builds return `TRUST_E_NOSIGNATURE` and are allowed; tampered signatures are rejected).
  4. Waits up to 30 seconds for `--pid` to exit (never kills the app).
  5. Runs `msiexec.exe /i "<msi>" /passive /norestart /l*v <updates>\msi-install.log` (or `/qn` with `--silent`) as the current user; MSI requests elevation itself if needed.
  6. Writes `%LocalAppData%\LockscreenGif\updates\update-result.json` (`status`, `code`, `message`, `logPath`, `timestampEpoch`), removes the downloaded `.msi`, and relaunches `--relaunch` unelevated on `0` / `3010`.

## Bumping the Installer License Version
- The installer stores the accepted license version (e.g., `2026-12`) in `HKLM\Software\[Manufacturer]\[ProductName]\AcceptedLicenseVersion`.
- `LicenseAgreementDlg` is skipped on interactive installs/upgrades when `ACCEPTED_LICENSE_VERSION = "2026-12"`.
- To require users to re-accept an updated license, update both `ACCEPTED_LICENSE_VERSION` in the registry locator/row and the dialog condition in `Installer\LockscreenGif.aip` to the new version string.

## User Data Safety
- User settings, lockscreen library, wallpaper cache, and cloud cache live under `%LocalAppData%\LockscreenGif\` outside `Program Files`.
- Major upgrades do not run `CleanupWallpaperCacheAndAutostart` (`Condition='(REMOVE="ALL") AND (NOT UPGRADINGPRODUCTCODE)'`), preserving all user data across upgrades.
