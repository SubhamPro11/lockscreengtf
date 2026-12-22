use std::collections::HashSet;
use std::fs;
use std::path::{Path, PathBuf};

use lsg_core::json::JsonValue;

fn extract_attr<'a>(line: &'a str, attr: &str) -> Option<&'a str> {
    let needle = format!("{attr}=\"");
    let start = line.find(&needle)? + needle.len();
    let rest = &line[start..];
    let end = rest.find('"')?;
    Some(&rest[..end])
}

fn collect_files(dir: &Path, out: &mut Vec<PathBuf>) -> Result<(), String> {
    for entry in fs::read_dir(dir).map_err(|e| format!("Cannot read {}: {e}", dir.display()))? {
        let entry = entry.map_err(|e| e.to_string())?;
        let path = entry.path();
        if path.is_dir() {
            collect_files(&path, out)?;
        } else if path.is_file() {
            out.push(path);
        }
    }
    Ok(())
}

pub fn run_release_check(repo_root: &Path) -> Result<(), String> {
    let app_root = repo_root.join("artifacts").join("app");
    let aip_path = repo_root.join("Installer").join("LockscreenGif.aip");
    let aip_raw = fs::read_to_string(&aip_path)
        .map_err(|e| format!("Failed to read {}: {e}", aip_path.display()))?;

    let mut payload_rel = HashSet::new();
    let mut row_count = 0usize;
    let mut in_files_comp = false;
    let mut has_win_build_cond = false;
    let mut has_win_build_reg = false;

    for line in aip_raw.lines() {
        let trimmed = line.trim();
        if trimmed.contains("caphyon.advinst.msicomp.MsiFilesComponent") {
            in_files_comp = true;
            continue;
        }
        if in_files_comp && trimmed.starts_with("</COMPONENT>") {
            in_files_comp = false;
            continue;
        }
        if in_files_comp && trimmed.starts_with("<ROW ") {
            row_count += 1;
            let file_id = extract_attr(trimmed, "File").unwrap_or("unknown");
            let source_path = extract_attr(trimmed, "SourcePath")
                .ok_or_else(|| format!("Missing SourcePath on {file_id}"))?;
            let normalized_src = source_path.replace('\\', "/");
            let Some(rel) = normalized_src.strip_prefix("../artifacts/app/") else {
                return Err(format!(
                    "Installer input is outside the publish directory: {file_id}"
                ));
            };
            let full = app_root.join(rel);
            if !full.is_file() {
                return Err(format!("Missing installer payload: {file_id}"));
            }
            payload_rel.insert(rel.to_ascii_lowercase());
        }

        if trimmed.contains("LOCKSCREENGIF_WINDOWS_BUILD")
            && trimmed.contains("Installed OR")
            && trimmed.contains("26100")
        {
            has_win_build_cond = true;
        }
        if trimmed.contains("Signature_=\"LockscreenGifWindowsBuild\"")
            && trimmed.contains("Name=\"CurrentBuildNumber\"")
            && trimmed.contains("Type=\"18\"")
        {
            has_win_build_reg = true;
        }
    }

    if !has_win_build_cond {
        return Err(
            "MSI must enforce Windows build 26100 without blocking maintenance/uninstall."
                .to_string(),
        );
    }
    if !has_win_build_reg {
        return Err("Missing native 64-bit OS build registry lookup.".to_string());
    }

    let mut published = Vec::new();
    collect_files(&app_root, &mut published)?;
    for file in published {
        if file
            .extension()
            .and_then(|e| e.to_str())
            .is_some_and(|e| e.eq_ignore_ascii_case("pdb"))
        {
            continue;
        }
        let rel = file
            .strip_prefix(&app_root)
            .map_err(|e| e.to_string())?
            .to_string_lossy()
            .replace('\\', "/")
            .to_ascii_lowercase();
        if !payload_rel.contains(&rel) {
            return Err(format!(
                "Published file is missing from the MSI: {}",
                file.display()
            ));
        }
    }

    for rel in [
        "LockscreenGif.runtimeconfig.json",
        "Helpers/Privileged/LockscreenGif.Privileged.Helper.runtimeconfig.json",
    ] {
        let rc_path = app_root.join(rel);
        let raw = fs::read_to_string(&rc_path)
            .map_err(|e| format!("Failed reading {}: {e}", rc_path.display()))?;
        let json = JsonValue::parse(&raw)
            .map_err(|e| format!("Invalid JSON in {}: {e}", rc_path.display()))?;
        let opts = json
            .get("runtimeOptions")
            .ok_or_else(|| format!("Missing runtimeOptions in {rel}"))?;
        let tfm = opts.get("tfm").and_then(JsonValue::as_str).unwrap_or("");
        if tfm != "net10.0" {
            return Err(format!("Wrong runtime target in {rel}: {tfm}"));
        }
    }

    println!(
        "PASS: {row_count} MSI inputs exist in the publish directory, app/helper use .NET 10, and Windows minimum matches the installer."
    );
    Ok(())
}
