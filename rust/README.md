# LockscreenGif Rust Workspace

## Crates
- `crates/lsg-core`: Pure-logic library (no OS/Win32 calls; builds on Windows and Linux).
- `crates/lsg-cli` (`lsg`): Cross-platform CLI for catalog, hashing, and release-check workflows.
- `crates/lsg-updater` (`lsg-updater`): Unelevated Windows MSI update handoff helper.

## Build & Verify
```powershell
cd rust
cargo fmt --check
cargo clippy --workspace --all-targets -- -D warnings
cargo test --workspace
cargo build --workspace --release
```

## License & Security
```powershell
cargo deny check
cargo audit
```
