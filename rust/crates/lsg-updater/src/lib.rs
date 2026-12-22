pub mod win32;

use std::fs::{self, File};
use std::io::Read;
use std::path::{Path, PathBuf};
use std::process::Command;
use std::time::{SystemTime, UNIX_EPOCH};

use lsg_core::sha256::Sha256;

const OLE2_MAGIC: [u8; 8] = [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1];

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct UpdaterArgs {
    pub msi_path: PathBuf,
    pub sha256_hex: String,
    pub pid: u32,
    pub relaunch_exe: PathBuf,
    pub passive: bool,
    pub silent: bool,
    pub msiexec_override: Option<PathBuf>,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct UpdateResult {
    pub status: &'static str,
    pub code: i32,
    pub message: String,
    pub log_path: String,
}

pub fn parse_args<I, S>(args: I) -> Result<UpdaterArgs, String>
where
    I: IntoIterator<Item = S>,
    S: AsRef<str>,
{
    let mut msi_path: Option<PathBuf> = None;
    let mut sha256_hex: Option<String> = None;
    let mut pid: Option<u32> = None;
    let mut relaunch_exe: Option<PathBuf> = None;
    let mut passive = false;
    let mut silent = false;
    let mut msiexec_override: Option<PathBuf> = None;

    let mut iter = args.into_iter().skip(1);
    while let Some(arg) = iter.next() {
        match arg.as_ref() {
            "--msi" => {
                let val = iter.next().ok_or("Missing value for --msi")?;
                msi_path = Some(PathBuf::from(val.as_ref()));
            }
            "--sha256" => {
                let val = iter.next().ok_or("Missing value for --sha256")?;
                sha256_hex = Some(val.as_ref().trim().to_ascii_lowercase());
            }
            "--pid" => {
                let val = iter.next().ok_or("Missing value for --pid")?;
                pid = Some(
                    val.as_ref()
                        .parse::<u32>()
                        .map_err(|_| format!("Invalid --pid value: {}", val.as_ref()))?,
                );
            }
            "--relaunch" => {
                let val = iter.next().ok_or("Missing value for --relaunch")?;
                relaunch_exe = Some(PathBuf::from(val.as_ref()));
            }
            "--passive" => passive = true,
            "--silent" => silent = true,
            "--msiexec" => {
                let val = iter.next().ok_or("Missing value for --msiexec")?;
                msiexec_override = Some(PathBuf::from(val.as_ref()));
            }
            other => return Err(format!("Unknown argument: {other}")),
        }
    }

    let msi_path = msi_path.ok_or("Missing required --msi")?;
    let sha256_hex = sha256_hex.ok_or("Missing required --sha256")?;
    if sha256_hex.len() != 64 || !sha256_hex.chars().all(|c| c.is_ascii_hexdigit()) {
        return Err("Invalid --sha256: expected 64 hex characters".to_string());
    }
    let pid = pid.ok_or("Missing required --pid")?;
    let relaunch_exe = relaunch_exe.ok_or("Missing required --relaunch")?;

    Ok(UpdaterArgs {
        msi_path,
        sha256_hex,
        pid,
        relaunch_exe,
        passive: passive || !silent,
        silent,
        msiexec_override,
    })
}

pub fn default_updates_dir() -> Result<PathBuf, String> {
    let local_app_data = std::env::var_os("LOCALAPPDATA")
        .ok_or_else(|| "LOCALAPPDATA environment variable is not set.".to_string())?;
    Ok(PathBuf::from(local_app_data)
        .join("LockscreenGif")
        .join("updates"))
}

pub fn is_path_inside_updates_dir(candidate: &Path, updates_dir: &Path) -> Result<PathBuf, String> {
    if !candidate.exists() {
        return Err("Installer file does not exist.".to_string());
    }
    let canon_dir = fs::canonicalize(updates_dir)
        .map_err(|e| format!("Cannot resolve updates directory: {e}"))?;
    let canon_file =
        fs::canonicalize(candidate).map_err(|e| format!("Cannot resolve installer path: {e}"))?;

    if !canon_file.starts_with(&canon_dir) {
        return Err("Refusing installer outside the LockscreenGif updates folder.".to_string());
    }

    let is_msi = canon_file
        .extension()
        .and_then(|e| e.to_str())
        .is_some_and(|e| e.eq_ignore_ascii_case("msi"));
    if !is_msi {
        return Err("Refusing non-MSI installer file.".to_string());
    }

    Ok(canon_file)
}

pub fn verify_msi_header(path: &Path) -> Result<(), String> {
    let mut f = File::open(path).map_err(|e| format!("Cannot open MSI: {e}"))?;
    let mut header = [0u8; 8];
    f.read_exact(&mut header)
        .map_err(|_| "File is too small to be a valid MSI package.".to_string())?;
    if header != OLE2_MAGIC {
        return Err("File does not have a valid MSI (OLE2) header.".to_string());
    }
    Ok(())
}

fn file_sha256_hex(path: &Path) -> std::io::Result<String> {
    let mut file = File::open(path)?;
    let mut hasher = Sha256::new();
    let mut buf = [0u8; 65536];
    loop {
        let n = file.read(&mut buf)?;
        if n == 0 {
            break;
        }
        hasher.update(&buf[..n]);
    }
    let digest = hasher.finalize();
    let mut hex = String::with_capacity(64);
    for byte in digest {
        hex.push_str(&format!("{byte:02x}"));
    }
    Ok(hex)
}

pub fn verify_sha256(path: &Path, expected_hex: &str) -> Result<(), String> {
    let actual = file_sha256_hex(path).map_err(|e| format!("Failed to compute SHA-256: {e}"))?;
    if !actual.eq_ignore_ascii_case(expected_hex) {
        return Err("Installer SHA-256 checksum mismatch.".to_string());
    }
    Ok(())
}

pub fn map_msiexec_exit_code(code: i32) -> (&'static str, String) {
    match code {
        0 => ("success", "Update installed successfully.".to_string()),
        3010 => (
            "restart_required",
            "Update installed. Please restart Windows to finish.".to_string(),
        ),
        1602 => ("cancelled", "Update was cancelled.".to_string()),
        1603 => (
            "failed",
            "The installer encountered an error (1603). Check the install log for details."
                .to_string(),
        ),
        1618 => (
            "busy",
            "Another installation is already in progress (1618). Try again shortly.".to_string(),
        ),
        1641 => (
            "restart_required",
            "Update installed and Windows is restarting.".to_string(),
        ),
        other => ("failed", format!("Installer exited with code {other}.")),
    }
}

fn json_escape(input: &str) -> String {
    let mut out = String::with_capacity(input.len() + 8);
    for ch in input.chars() {
        match ch {
            '"' => out.push_str("\\\""),
            '\\' => out.push_str("\\\\"),
            '\n' => out.push_str("\\n"),
            '\r' => out.push_str("\\r"),
            '\t' => out.push_str("\\t"),
            c if (c as u32) < 0x20 => out.push_str(&format!("\\u{:04x}", c as u32)),
            c => out.push(c),
        }
    }
    out
}

pub fn write_result_json(updates_dir: &Path, result: &UpdateResult) -> Result<PathBuf, String> {
    fs::create_dir_all(updates_dir).map_err(|e| format!("Failed to create updates dir: {e}"))?;
    let target = updates_dir.join("update-result.json");
    let tmp = updates_dir.join("update-result.json.tmp");
    let epoch_secs = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_secs())
        .unwrap_or(0);

    let json = format!(
        "{{\n  \"status\": \"{}\",\n  \"code\": {},\n  \"message\": \"{}\",\n  \"logPath\": \"{}\",\n  \"timestampEpoch\": {}\n}}\n",
        json_escape(result.status),
        result.code,
        json_escape(&result.message),
        json_escape(&result.log_path),
        epoch_secs
    );

    fs::write(&tmp, json.as_bytes()).map_err(|e| format!("Failed to write temp result: {e}"))?;
    fs::rename(&tmp, &target).map_err(|e| format!("Failed to finalize result file: {e}"))?;
    Ok(target)
}

pub fn run_updater(args: &UpdaterArgs, updates_dir: &Path, wait_timeout_ms: u32) -> UpdateResult {
    let log_path = updates_dir.join("msi-install.log");
    let log_path_str = log_path.to_string_lossy().into_owned();

    let validated_msi = match is_path_inside_updates_dir(&args.msi_path, updates_dir) {
        Ok(p) => p,
        Err(msg) => {
            let res = UpdateResult {
                status: "failed",
                code: -1,
                message: msg,
                log_path: log_path_str,
            };
            let _ = write_result_json(updates_dir, &res);
            return res;
        }
    };

    if let Err(msg) = verify_msi_header(&validated_msi)
        .and_then(|_| verify_sha256(&validated_msi, &args.sha256_hex))
        .and_then(|_| {
            if args.msiexec_override.is_some() {
                Ok(())
            } else {
                win32::verify_authenticode_if_signed(&validated_msi)
            }
        })
    {
        let res = UpdateResult {
            status: "failed",
            code: -2,
            message: msg,
            log_path: log_path_str,
        };
        let _ = write_result_json(updates_dir, &res);
        return res;
    }

    if !win32::wait_for_process_exit(args.pid, wait_timeout_ms) {
        let res = UpdateResult {
            status: "failed",
            code: -3,
            message:
                "LockscreenGif did not close within 30 seconds. Please close it and try again."
                    .to_string(),
            log_path: log_path_str,
        };
        let _ = write_result_json(updates_dir, &res);
        return res;
    }

    let msiexec = args
        .msiexec_override
        .as_deref()
        .unwrap_or_else(|| Path::new("msiexec.exe"));
    let ui_flag = if args.silent { "/qn" } else { "/passive" };

    let status = Command::new(msiexec)
        .arg("/i")
        .arg(&validated_msi)
        .arg(ui_flag)
        .arg("/norestart")
        .arg("/l*v")
        .arg(&log_path)
        .status();

    let res = match status {
        Ok(exit) => {
            let code = exit.code().unwrap_or(-4);
            let (kind, message) = map_msiexec_exit_code(code);
            UpdateResult {
                status: kind,
                code,
                message,
                log_path: log_path_str,
            }
        }
        Err(e) => UpdateResult {
            status: "failed",
            code: -4,
            message: format!("Could not start Windows Installer: {e}"),
            log_path: log_path_str,
        },
    };

    let _ = write_result_json(updates_dir, &res);
    let _ = fs::remove_file(&validated_msi);

    if matches!(res.status, "success" | "restart_required") && args.relaunch_exe.exists() {
        let _ = Command::new(&args.relaunch_exe).spawn();
    }

    res
}

#[cfg(test)]
mod tests {
    use super::*;

    fn temp_dir(name: &str) -> PathBuf {
        let p =
            std::env::temp_dir().join(format!("lsg_updater_test_{name}_{}", std::process::id()));
        let _ = fs::remove_dir_all(&p);
        fs::create_dir_all(&p).unwrap();
        p
    }

    #[test]
    fn parse_args_accepts_contract() {
        let sha = "a".repeat(64);
        let parsed = parse_args([
            "lsg-updater.exe",
            "--msi",
            "C:\\updates\\app.msi",
            "--sha256",
            &sha,
            "--pid",
            "1234",
            "--relaunch",
            "C:\\app\\LockScreenGif.exe",
            "--passive",
        ])
        .unwrap();
        assert_eq!(parsed.pid, 1234);
        assert!(parsed.passive);
        assert!(!parsed.silent);
    }

    #[test]
    fn rejects_msi_outside_updates_dir() {
        let root = temp_dir("outside");
        let updates = root.join("updates");
        let other = root.join("other");
        fs::create_dir_all(&updates).unwrap();
        fs::create_dir_all(&other).unwrap();
        let bad_msi = other.join("evil.msi");
        fs::write(&bad_msi, OLE2_MAGIC).unwrap();

        let err = is_path_inside_updates_dir(&bad_msi, &updates).unwrap_err();
        assert!(err.contains("outside"));
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn verifies_sha256_and_ole2_header() {
        let root = temp_dir("hash");
        let msi = root.join("valid.msi");
        let mut content = OLE2_MAGIC.to_vec();
        content.extend_from_slice(b"test-payload");
        fs::write(&msi, &content).unwrap();

        verify_msi_header(&msi).unwrap();
        let hex = file_sha256_hex(&msi).unwrap();
        verify_sha256(&msi, &hex).unwrap();
        assert!(verify_sha256(&msi, &"0".repeat(64)).is_err());
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn maps_msiexec_exit_codes() {
        assert_eq!(map_msiexec_exit_code(0).0, "success");
        assert_eq!(map_msiexec_exit_code(3010).0, "restart_required");
        assert_eq!(map_msiexec_exit_code(1602).0, "cancelled");
        assert_eq!(map_msiexec_exit_code(1603).0, "failed");
        assert_eq!(map_msiexec_exit_code(1618).0, "busy");
        assert_eq!(map_msiexec_exit_code(1641).0, "restart_required");
    }

    #[test]
    fn runs_with_fake_msiexec_writes_result_and_cleans_msi() {
        let root = temp_dir("e2e");
        let updates = root.join("updates");
        fs::create_dir_all(&updates).unwrap();

        let msi = updates.join("LockscreenGif-1.0.0-x64.msi");
        fs::write(&msi, OLE2_MAGIC).unwrap();
        let hex = file_sha256_hex(&msi).unwrap();

        #[cfg(windows)]
        let fake_msiexec = {
            let p = root.join("fake-msiexec.cmd");
            fs::write(&p, "@echo off\r\nexit /b 0\r\n").unwrap();
            p
        };
        #[cfg(not(windows))]
        let fake_msiexec = {
            use std::os::unix::fs::PermissionsExt;
            let p = root.join("fake-msiexec.sh");
            fs::write(&p, "#!/bin/sh\nexit 0\n").unwrap();
            fs::set_permissions(&p, fs::Permissions::from_mode(0o755)).unwrap();
            p
        };

        let args = UpdaterArgs {
            msi_path: msi.clone(),
            sha256_hex: hex,
            pid: 0,
            relaunch_exe: root.join("nonexistent.exe"),
            passive: true,
            silent: false,
            msiexec_override: Some(fake_msiexec),
        };

        let result = run_updater(&args, &updates, 1000);
        assert_eq!(result.status, "success");
        assert_eq!(result.code, 0);
        assert!(!msi.exists(), "MSI should be cleaned up after run");

        let json_text = fs::read_to_string(updates.join("update-result.json")).unwrap();
        assert!(json_text.contains("\"status\": \"success\""));
        assert!(json_text.contains("\"code\": 0"));

        let _ = fs::remove_dir_all(&root);
    }
}
