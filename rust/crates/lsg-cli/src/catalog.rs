use std::fs;
use std::path::{Path, PathBuf};
use std::process::Command;
use std::thread;
use std::time::Duration;

use lsg_core::catalog::{is_allowed_media_format, is_valid_item_id, is_valid_sha256};
use lsg_core::json::JsonValue;
use lsg_core::sha256::sha256_bytes_hex;

const MAX_DOWNLOAD_BYTES: u64 = 150 * 1024 * 1024;

pub struct BuildOptions {
    pub source_dir: PathBuf,
    pub base_url: String,
    pub output_path: PathBuf,
    pub min_app_version: String,
    pub feature_enabled: bool,
    pub report_url: String,
    pub generated_at_override: Option<String>,
    pub verify: bool,
}

fn json_escape(s: &str) -> String {
    let mut out = String::with_capacity(s.len() + 4);
    for ch in s.chars() {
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

fn json_str(s: &str) -> String {
    format!("\"{}\"", json_escape(s))
}

fn json_opt_str(opt: Option<&str>) -> String {
    match opt {
        Some(s) => json_str(s),
        None => "null".to_string(),
    }
}

fn json_num(n: f64) -> String {
    if n.fract() == 0.0 && n.abs() < 1e15 {
        format!("{}", n as i64)
    } else {
        format!("{n}")
    }
}

fn current_iso_utc() -> String {
    let secs = std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|d| d.as_secs() as i64)
        .unwrap_or(0);
    let days = secs.div_euclid(86400);
    let rem = secs.rem_euclid(86400);
    let hour = rem / 3600;
    let min = (rem % 3600) / 60;
    let sec = rem % 60;

    // Civil from days (Howard Hinnant)
    let z = days + 719468;
    let era = if z >= 0 { z } else { z - 146096 } / 146097;
    let doe = z - era * 146097;
    let yoe = (doe - doe / 1460 + doe / 36524 - doe / 146096) / 365;
    let y = yoe + era * 400;
    let doy = doe - (365 * yoe + yoe / 4 - yoe / 100);
    let mp = (5 * doy + 2) / 153;
    let d = doy - (153 * mp + 2) / 5 + 1;
    let m = mp + if mp < 10 { 3 } else { -9 };
    let year = y + if m <= 2 { 1 } else { 0 };
    format!("{year:04}-{m:02}-{d:02}T{hour:02}:{min:02}:{sec:02}.0000000Z")
}

struct VariantOut {
    label: String,
    width: u64,
    height: u64,
    format: String,
    size_bytes: u64,
    sha256: String,
    url: String,
}

struct ThumbOut {
    url: String,
    sha256: String,
}

struct ItemOut {
    id: String,
    title: String,
    author: String,
    license: String,
    license_url: Option<String>,
    source_url: Option<String>,
    report_url: String,
    category: String,
    tags: Vec<String>,
    duration_seconds: f64,
    fps: f64,
    aspect: String,
    added: String,
    status: String,
    available_from: Option<String>,
    coming_soon_note: Option<String>,
    starter: bool,
    thumbnail: Option<ThumbOut>,
    variants: Vec<VariantOut>,
}

pub fn build_catalog(opts: &BuildOptions) -> Result<(), String> {
    let clean_base = opts.base_url.trim().trim_end_matches('/');
    if !clean_base.to_ascii_lowercase().starts_with("https://") {
        return Err(format!(
            "BaseUrl must start with https:// (got '{}').",
            opts.base_url
        ));
    }

    let mut dirs: Vec<PathBuf> = fs::read_dir(&opts.source_dir)
        .map_err(|e| format!("Cannot read source dir {}: {e}", opts.source_dir.display()))?
        .filter_map(Result::ok)
        .map(|e| e.path())
        .filter(|p| p.is_dir())
        .collect();
    dirs.sort_by(|a, b| a.file_name().cmp(&b.file_name()));

    let mut items = Vec::new();
    let mut available_count = 0usize;
    let mut coming_soon_count = 0usize;
    let generated_at = opts
        .generated_at_override
        .clone()
        .unwrap_or_else(current_iso_utc);

    for dir in dirs {
        let meta_path = dir.join("item.json");
        if !meta_path.is_file() {
            eprintln!("WARNING: Skipping '{}': missing item.json.", dir.display());
            continue;
        }
        let raw = fs::read_to_string(&meta_path)
            .map_err(|e| format!("Failed to read {}: {e}", meta_path.display()))?;
        let meta = JsonValue::parse(&raw)
            .map_err(|e| format!("Invalid JSON in {}: {e}", meta_path.display()))?;

        let dir_name = dir.file_name().and_then(|n| n.to_str()).unwrap_or_default();
        let id = meta
            .get("id")
            .and_then(JsonValue::as_str)
            .filter(|s| !s.is_empty())
            .unwrap_or(dir_name)
            .to_string();

        if !is_valid_item_id(&id) {
            return Err(format!(
                "Invalid item id '{id}' in '{}'.",
                meta_path.display()
            ));
        }

        let title = meta
            .get("title")
            .and_then(JsonValue::as_str)
            .map(str::trim)
            .filter(|s| !s.is_empty())
            .ok_or_else(|| format!("Item '{id}' is missing required 'title'."))?
            .to_string();

        let category = meta
            .get("category")
            .and_then(JsonValue::as_str)
            .map(str::trim)
            .filter(|s| !s.is_empty())
            .ok_or_else(|| format!("Item '{id}' is missing required 'category'."))?
            .to_string();

        let declared_variants = meta.get("variants").and_then(JsonValue::as_array);
        let has_declared = declared_variants.is_some_and(|v| !v.is_empty());

        let explicit_status = meta
            .get("status")
            .and_then(JsonValue::as_str)
            .map(|s| s.trim().to_ascii_lowercase())
            .filter(|s| !s.is_empty());

        if explicit_status.as_deref() == Some("available") && !has_declared {
            return Err(format!(
                "Item '{id}' has status 'available' but declares no variants."
            ));
        }

        let status = match explicit_status {
            Some(s) => s,
            None if !has_declared => "coming_soon".to_string(),
            None => "available".to_string(),
        };

        if !matches!(status.as_str(), "available" | "coming_soon" | "hidden") {
            return Err(format!("Item '{id}' has invalid status '{status}'."));
        }

        let author = meta
            .get("author")
            .and_then(JsonValue::as_str)
            .unwrap_or("")
            .to_string();
        let license = meta
            .get("license")
            .and_then(JsonValue::as_str)
            .unwrap_or("")
            .to_string();

        if status == "available" {
            if author.trim().is_empty() {
                return Err(format!(
                    "Available item '{id}' is missing required 'author'."
                ));
            }
            if license.trim().is_empty() {
                return Err(format!(
                    "Available item '{id}' is missing required 'license'."
                ));
            }
        }

        let thumbnail = if let Some(thumb_rel_in) = meta
            .get("thumbnail")
            .and_then(JsonValue::as_str)
            .filter(|s| !s.is_empty())
        {
            let thumb_file = dir.join(thumb_rel_in);
            if !thumb_file.is_file() {
                return Err(format!(
                    "Thumbnail file '{}' not found for item '{id}'.",
                    thumb_file.display()
                ));
            }
            let bytes = fs::read(&thumb_file)
                .map_err(|e| format!("Failed reading {}: {e}", thumb_file.display()))?;
            let hash = sha256_bytes_hex(&bytes);
            let leaf = thumb_file
                .file_name()
                .and_then(|n| n.to_str())
                .unwrap_or("thumb");
            Some(ThumbOut {
                url: format!("{clean_base}/items/{id}/{leaf}"),
                sha256: hash,
            })
        } else {
            None
        };

        let mut variants = Vec::new();
        if let Some(var_list) = declared_variants {
            for v in var_list {
                let file_rel = v
                    .get("file")
                    .and_then(JsonValue::as_str)
                    .ok_or_else(|| format!("Variant missing 'file' for item '{id}'."))?;
                let file_path = dir.join(file_rel);
                if !file_path.is_file() {
                    return Err(format!(
                        "Variant file '{}' not found for item '{id}'.",
                        file_path.display()
                    ));
                }
                let ext = file_path.extension().and_then(|e| e.to_str()).unwrap_or("");
                let (allowed, norm_ext) = is_allowed_media_format(ext);
                if !allowed {
                    return Err(format!(
                        "Unsupported media format '{ext}' in '{}'.",
                        file_path.display()
                    ));
                }
                let bytes = fs::read(&file_path)
                    .map_err(|e| format!("Failed reading {}: {e}", file_path.display()))?;
                let size_bytes = bytes.len() as u64;
                if size_bytes == 0 || size_bytes > MAX_DOWNLOAD_BYTES {
                    return Err(format!(
                        "File '{}' size ({size_bytes} bytes) exceeds 1 B - 150 MB limit.",
                        file_path.display()
                    ));
                }
                let sha256 = sha256_bytes_hex(&bytes);
                let leaf = file_path
                    .file_name()
                    .and_then(|n| n.to_str())
                    .unwrap_or("media");
                variants.push(VariantOut {
                    label: v
                        .get("label")
                        .and_then(JsonValue::as_str)
                        .unwrap_or("")
                        .to_string(),
                    width: v.get("width").and_then(JsonValue::as_u64).unwrap_or(0),
                    height: v.get("height").and_then(JsonValue::as_u64).unwrap_or(0),
                    format: norm_ext,
                    size_bytes,
                    sha256,
                    url: format!("{clean_base}/items/{id}/{leaf}"),
                });
            }
        }

        if status == "available" && variants.is_empty() {
            return Err(format!(
                "Available item '{id}' produced zero valid variants."
            ));
        }

        let coming_soon_note = meta
            .get("comingSoonNote")
            .and_then(JsonValue::as_str)
            .map(str::trim)
            .filter(|s| !s.is_empty())
            .map(|s| s.chars().take(80).collect::<String>());

        let added = meta
            .get("added")
            .and_then(JsonValue::as_str)
            .filter(|s| !s.is_empty())
            .map(ToString::to_string)
            .unwrap_or_else(|| generated_at.clone());

        let tags = meta
            .get("tags")
            .and_then(JsonValue::as_array)
            .map(|arr| {
                arr.iter()
                    .filter_map(JsonValue::as_str)
                    .map(ToString::to_string)
                    .collect()
            })
            .unwrap_or_default();

        let starter = meta
            .get("starter")
            .and_then(JsonValue::as_bool)
            .unwrap_or(false);
        if starter {
            if status != "available" {
                return Err(format!("Starter item '{id}' must have status 'available'."));
            }
            if !variants.iter().any(|v| v.size_bytes <= 5 * 1024 * 1024) {
                return Err(format!(
                    "Starter item '{id}' must have at least one variant <= 5 MB."
                ));
            }
        }

        if status == "coming_soon" {
            coming_soon_count += 1;
        } else if status == "available" {
            available_count += 1;
        }

        items.push(ItemOut {
            id,
            title,
            author,
            license,
            license_url: meta
                .get("licenseUrl")
                .and_then(JsonValue::as_str)
                .map(ToString::to_string),
            source_url: meta
                .get("sourceUrl")
                .and_then(JsonValue::as_str)
                .map(ToString::to_string),
            report_url: meta
                .get("reportUrl")
                .and_then(JsonValue::as_str)
                .filter(|s| !s.is_empty())
                .unwrap_or(&opts.report_url)
                .to_string(),
            category,
            tags,
            duration_seconds: meta
                .get("durationSeconds")
                .and_then(JsonValue::as_f64)
                .unwrap_or(0.0),
            fps: meta.get("fps").and_then(JsonValue::as_f64).unwrap_or(0.0),
            aspect: meta
                .get("aspect")
                .and_then(JsonValue::as_str)
                .unwrap_or("")
                .to_string(),
            added,
            status,
            available_from: meta
                .get("availableFrom")
                .and_then(JsonValue::as_str)
                .filter(|s| !s.is_empty())
                .map(ToString::to_string),
            coming_soon_note,
            starter,
            thumbnail,
            variants,
        });
    }

    let json = render_manifest_json(opts, &generated_at, &items);
    if let Some(parent) = opts.output_path.parent()
        && !parent.as_os_str().is_empty()
    {
        fs::create_dir_all(parent).map_err(|e| format!("Failed creating output dir: {e}"))?;
    }
    let tmp = opts.output_path.with_extension("json.tmp");
    fs::write(&tmp, json.as_bytes()).map_err(|e| format!("Failed writing temp catalog: {e}"))?;
    fs::rename(&tmp, &opts.output_path).map_err(|e| format!("Failed finalizing catalog: {e}"))?;

    println!(
        "Catalog summary: {available_count} available, {coming_soon_count} coming soon ({} total) -> {}",
        items.len(),
        opts.output_path.display()
    );

    if opts.verify {
        verify_catalog_file(&opts.output_path, 150)?;
    }

    Ok(())
}

fn render_manifest_json(opts: &BuildOptions, generated_at: &str, items: &[ItemOut]) -> String {
    let mut out = String::new();
    out.push_str("{\n");
    out.push_str("  \"schemaVersion\": 1,\n");
    out.push_str(&format!("  \"generatedAt\": {},\n", json_str(generated_at)));
    out.push_str(&format!(
        "  \"minAppVersion\": {},\n",
        json_str(&opts.min_app_version)
    ));
    out.push_str(&format!(
        "  \"featureEnabled\": {},\n",
        opts.feature_enabled
    ));
    out.push_str(&format!(
        "  \"reportUrl\": {},\n",
        json_str(&opts.report_url)
    ));
    if items.is_empty() {
        out.push_str("  \"items\": []\n");
    } else {
        out.push_str("  \"items\": [\n");
        for (idx, it) in items.iter().enumerate() {
            out.push_str("    {\n");
            out.push_str(&format!("      \"id\": {},\n", json_str(&it.id)));
            out.push_str(&format!("      \"title\": {},\n", json_str(&it.title)));
            out.push_str(&format!("      \"author\": {},\n", json_str(&it.author)));
            out.push_str(&format!("      \"license\": {},\n", json_str(&it.license)));
            out.push_str(&format!(
                "      \"licenseUrl\": {},\n",
                json_opt_str(it.license_url.as_deref())
            ));
            out.push_str(&format!(
                "      \"sourceUrl\": {},\n",
                json_opt_str(it.source_url.as_deref())
            ));
            out.push_str(&format!(
                "      \"reportUrl\": {},\n",
                json_str(&it.report_url)
            ));
            out.push_str(&format!(
                "      \"category\": {},\n",
                json_str(&it.category)
            ));
            if it.tags.is_empty() {
                out.push_str("      \"tags\": [],\n");
            } else {
                out.push_str("      \"tags\": [\n");
                for (ti, tag) in it.tags.iter().enumerate() {
                    let comma = if ti + 1 < it.tags.len() { "," } else { "" };
                    out.push_str(&format!("        {}{comma}\n", json_str(tag)));
                }
                out.push_str("      ],\n");
            }
            out.push_str(&format!(
                "      \"durationSeconds\": {},\n",
                json_num(it.duration_seconds)
            ));
            out.push_str(&format!("      \"fps\": {},\n", json_num(it.fps)));
            out.push_str(&format!("      \"aspect\": {},\n", json_str(&it.aspect)));
            out.push_str(&format!("      \"added\": {},\n", json_str(&it.added)));
            out.push_str(&format!("      \"status\": {},\n", json_str(&it.status)));
            out.push_str(&format!(
                "      \"availableFrom\": {},\n",
                json_opt_str(it.available_from.as_deref())
            ));
            out.push_str(&format!(
                "      \"comingSoonNote\": {},\n",
                json_opt_str(it.coming_soon_note.as_deref())
            ));
            out.push_str(&format!("      \"starter\": {},\n", it.starter));
            if let Some(th) = &it.thumbnail {
                out.push_str("      \"thumbnail\": {\n");
                out.push_str(&format!("        \"url\": {},\n", json_str(&th.url)));
                out.push_str(&format!("        \"sha256\": {}\n", json_str(&th.sha256)));
                out.push_str("      },\n");
            } else {
                out.push_str("      \"thumbnail\": null,\n");
            }
            if it.variants.is_empty() {
                out.push_str("      \"variants\": []\n");
            } else {
                out.push_str("      \"variants\": [\n");
                for (vi, v) in it.variants.iter().enumerate() {
                    out.push_str("        {\n");
                    out.push_str(&format!("          \"label\": {},\n", json_str(&v.label)));
                    out.push_str(&format!("          \"width\": {},\n", v.width));
                    out.push_str(&format!("          \"height\": {},\n", v.height));
                    out.push_str(&format!("          \"format\": {},\n", json_str(&v.format)));
                    out.push_str(&format!("          \"sizeBytes\": {},\n", v.size_bytes));
                    out.push_str(&format!("          \"sha256\": {},\n", json_str(&v.sha256)));
                    out.push_str(&format!("          \"url\": {}\n", json_str(&v.url)));
                    let vcomma = if vi + 1 < it.variants.len() { "," } else { "" };
                    out.push_str(&format!("        }}{vcomma}\n"));
                }
                out.push_str("      ]\n");
            }
            let icomma = if idx + 1 < items.len() { "," } else { "" };
            out.push_str(&format!("    }}{icomma}\n"));
        }
        out.push_str("  ]\n");
    }
    out.push('}');
    out
}

pub fn validate_catalog_file(path: &Path) -> Result<usize, String> {
    let raw =
        fs::read_to_string(path).map_err(|e| format!("Cannot read {}: {e}", path.display()))?;
    let doc = JsonValue::parse(&raw).map_err(|e| format!("Invalid JSON: {e}"))?;
    let schema = doc
        .get("schemaVersion")
        .and_then(JsonValue::as_u64)
        .ok_or("Missing schemaVersion")?;
    if schema != 1 {
        return Err(format!("Unsupported schemaVersion: {schema}"));
    }
    let items = doc
        .get("items")
        .and_then(JsonValue::as_array)
        .ok_or("Missing items array")?;

    for item in items {
        let id = item
            .get("id")
            .and_then(JsonValue::as_str)
            .ok_or("Item missing id")?;
        if !is_valid_item_id(id) {
            return Err(format!("Invalid item id '{id}'."));
        }
        let status = item
            .get("status")
            .and_then(JsonValue::as_str)
            .unwrap_or("available");
        if status == "available" {
            let variants = item
                .get("variants")
                .and_then(JsonValue::as_array)
                .ok_or_else(|| format!("Available item '{id}' missing variants"))?;
            if variants.is_empty() {
                return Err(format!("Available item '{id}' has 0 variants."));
            }
            for v in variants {
                let sha = v
                    .get("sha256")
                    .and_then(JsonValue::as_str)
                    .ok_or_else(|| format!("Variant in '{id}' missing sha256"))?;
                if !is_valid_sha256(sha) {
                    return Err(format!("Variant in '{id}' has invalid sha256 '{sha}'."));
                }
                let fmt = v
                    .get("format")
                    .and_then(JsonValue::as_str)
                    .ok_or_else(|| format!("Variant in '{id}' missing format"))?;
                if !is_allowed_media_format(fmt).0 {
                    return Err(format!("Variant in '{id}' has disallowed format '{fmt}'."));
                }
            }
        }
    }
    Ok(items.len())
}

pub fn verify_catalog_file(path: &Path, delay_ms: u64) -> Result<(), String> {
    let raw =
        fs::read_to_string(path).map_err(|e| format!("Cannot read {}: {e}", path.display()))?;
    let doc = JsonValue::parse(&raw).map_err(|e| format!("Invalid JSON: {e}"))?;
    let items = doc
        .get("items")
        .and_then(JsonValue::as_array)
        .ok_or("Missing items array")?;

    let mut errors = Vec::new();
    for item in items {
        let status = item
            .get("status")
            .and_then(JsonValue::as_str)
            .unwrap_or("available");
        if status != "available" {
            continue;
        }
        let id = item
            .get("id")
            .and_then(JsonValue::as_str)
            .unwrap_or("unknown");
        let Some(variants) = item.get("variants").and_then(JsonValue::as_array) else {
            continue;
        };
        for v in variants {
            let Some(url) = v.get("url").and_then(JsonValue::as_str) else {
                continue;
            };
            let output = Command::new("curl")
                .args([
                    "-sS",
                    "-o",
                    "/dev/null",
                    "-w",
                    "%{http_code}",
                    "-r",
                    "0-0",
                    "--max-time",
                    "15",
                    "-L",
                    url,
                ])
                .output();
            let code = match output {
                Ok(o) if o.status.success() => String::from_utf8_lossy(&o.stdout)
                    .trim()
                    .parse::<u16>()
                    .unwrap_or(0),
                _ => 0,
            };
            if code == 429 {
                return Err(format!(
                    "Verification stopped on HTTP 429 (Too Many Requests) for '{id}' ({url})."
                ));
            }
            if code != 200 && code != 206 {
                errors.push(format!(
                    "Publishing error: '{id}' is marked available but {url} returned HTTP {code}."
                ));
            }
            if delay_ms > 0 {
                thread::sleep(Duration::from_millis(delay_ms));
            }
        }
    }

    if !errors.is_empty() {
        for err in &errors {
            eprintln!("{err}");
        }
        return Err(format!(
            "Catalog verification failed with {} error(s).",
            errors.len()
        ));
    }
    println!("Verify passed: all available variant URLs responded with 200/206.");
    Ok(())
}
