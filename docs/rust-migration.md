# Rust Migration, Contributor Guide & Release Plan

## 1. Repository Layout
```text
rust/
  rust-toolchain.toml          # Pinned toolchain (1.100.0)
  Cargo.toml                   # Workspace + [workspace.lints] + release profile
  deny.toml                    # MIT-compatible license & advisory policy
  crates/
    lsg-core/                  # Pure logic (no OS calls; Windows & Linux)
    lsg-cli/                   # Binary: `lsg` (catalog, hash, release-check)
    lsg-updater/               # Binary: `lsg-updater` (unelevated MSI handoff)
testvectors/                   # Shared JSON test vectors (C# + Rust parity)
scripts/check-vector-parity.ps1
Tests/TestVectors.Tests/       # C# vector loader
Tests/CatalogParity.Tests.ps1  # Golden parity test (PS 5.1/7 vs `lsg`)
```

## 2. How to Build & Test (Mixed C# / Rust Repo)
- **Rust** (requires MSVC Build Tools on Windows or `gcc` on Linux):
  ```powershell
  cd rust
  cargo fmt --check
  cargo clippy --workspace --all-targets -- -D warnings
  cargo test --workspace
  cargo build --workspace --release
  ```
- **C# & Parity**:
  ```powershell
  dotnet tool restore
  dotnet csharpier check .
  pwsh -File ./scripts/check-vector-parity.ps1
  dotnet run --project Tests/TestVectors.Tests/TestVectors.Tests.csproj -c Release
  pwsh -File ./Tests/CatalogParity.Tests.ps1
  ```

## 3. How to Add a Shared Test Vector
1. Add a `<name>.json` file under `testvectors/`.
2. Load and assert it in `Tests/TestVectors.Tests/Program.cs` (C#).
3. Load and assert it in `rust/crates/lsg-core/tests/vectors.rs` (Rust).
4. Run `pwsh -File ./scripts/check-vector-parity.ps1` — CI fails if only one side loads the vector.

## 4. How to Add a Subcommand to `lsg`
1. Put pure logic (parsing/validation/calculations) in `rust/crates/lsg-core/src/`.
2. Add the subcommand handler in `rust/crates/lsg-cli/src/` and wire it in `main.rs`.
3. Add a unit test in `lsg-cli` and a parity script if it replaces a `.ps1` tool.
4. Keep the old `.ps1` script as a thin wrapper printing a deprecation notice until one full release after `lsg` ships.

## 5. Decommission Schedule & Rollback Steps

| Old Script | Replacement | Earliest Decommission | Rollback Steps |
|---|---|---|---|
| `tools/build-catalog.ps1` | `lsg catalog build` / `validate` / `verify` | 1 full release after `lsg` ships | Remove `lsg` delegation block at top of `tools/build-catalog.ps1`; PowerShell fallback logic remains intact inside the script |
| `Tests/ReleasePackaging.Tests.ps1` | `lsg release-check` | 1 full release after `lsg` ships | Remove the `lsg release-check` invocation; PowerShell XML/file checks still run |
| PowerShell `LaunchInstallerAfterExit` in `SettingsPage.xaml.cs` | `lsg-updater.exe` | 1 full release after `UseRustUpdater` defaults to `true` | Set `UseRustUpdater` to `false` in `%LocalAppData%\LockscreenGif\update-settings.json` (already defaults to `false`) |

## 6. Versioning, Signing & Defender Plan for Rust Executables
- **Versioning**: Rust workspace crates track `Cargo.toml` versions; release CI stamps/packages `lsg-updater.exe` alongside `LockscreenGif.exe`.
- **Signing**: `.github/workflows/dotnet-desktop.yml` signs `artifacts/app/lsg-updater.exe` with `signtool.exe` (`/td sha256 /fd sha256`) whenever `SIGNING_CERTIFICATE` is configured, and `lsg-updater` verifies `WinVerifyTrust` on signed MSIs.
- **Microsoft Defender**: Scan newly built `target/release/*.exe` binaries with Windows Defender (`MpCmdRun.exe -Scan -ScanType 3 -File <exe>`) before release tagging; submit any false positives to Microsoft Security Intelligence with the signed binary.
