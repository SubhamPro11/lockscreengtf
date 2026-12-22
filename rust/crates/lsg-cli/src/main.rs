mod catalog;
mod release_check;

use std::path::PathBuf;
use std::process::ExitCode;

use catalog::{BuildOptions, build_catalog, validate_catalog_file, verify_catalog_file};
use release_check::run_release_check;

fn main() -> ExitCode {
    let args: Vec<String> = std::env::args().skip(1).collect();
    match run(&args) {
        Ok(()) => ExitCode::SUCCESS,
        Err((code, msg)) => {
            if !msg.is_empty() {
                eprintln!("{msg}");
            }
            ExitCode::from(code)
        }
    }
}

fn run(args: &[String]) -> Result<(), (u8, String)> {
    match args.first().map(String::as_str) {
        None | Some("-h" | "--help" | "help") => {
            println!("lsg {} - LockscreenGif CLI", env!("CARGO_PKG_VERSION"));
            println!("Usage: lsg <subcommand> [options]");
            println!("Subcommands:");
            println!(
                "  catalog build --source <dir> --base-url <url> [--output <file>] [--verify]"
            );
            println!("  catalog validate <catalog.json>");
            println!("  catalog verify <catalog.json> [--delay-ms <ms>]");
            println!("  hash <file>");
            println!("  release-check [--repo <dir>]");
            Ok(())
        }
        Some("-V" | "--version") => {
            println!("lsg {}", env!("CARGO_PKG_VERSION"));
            Ok(())
        }
        Some("hash") => {
            let Some(path) = args.get(1) else {
                return Err((2, "Usage: lsg hash <file>".to_string()));
            };
            let bytes = std::fs::read(path).map_err(|e| (1, format!("lsg hash: {e}")))?;
            println!("{}", lsg_core::sha256::sha256_bytes_hex(&bytes));
            Ok(())
        }
        Some("release-check") => {
            let mut repo = PathBuf::from(".");
            let mut i = 1;
            while i < args.len() {
                if args[i] == "--repo" {
                    i += 1;
                    repo = PathBuf::from(
                        args.get(i)
                            .ok_or_else(|| (2, "Missing value for --repo".to_string()))?,
                    );
                } else {
                    return Err((2, format!("Unknown option: {}", args[i])));
                }
                i += 1;
            }
            run_release_check(&repo).map_err(|e| (1, e))
        }
        Some("catalog") => run_catalog(&args[1..]),
        Some(other) => Err((2, format!("Unknown subcommand: {other}"))),
    }
}

fn run_catalog(args: &[String]) -> Result<(), (u8, String)> {
    match args.first().map(String::as_str) {
        Some("build") => {
            let mut source_dir: Option<PathBuf> = None;
            let mut base_url: Option<String> = None;
            let mut output_path: Option<PathBuf> = None;
            let mut min_app_version = "4.27.0".to_string();
            let mut feature_enabled = true;
            let mut report_url = "mailto:crygenesis11@gmail.com".to_string();
            let mut generated_at_override: Option<String> = None;
            let mut verify = false;

            let mut i = 1;
            while i < args.len() {
                match args[i].as_str() {
                    "--source" => {
                        i += 1;
                        source_dir = Some(PathBuf::from(
                            args.get(i).ok_or((2, "Missing --source".to_string()))?,
                        ));
                    }
                    "--base-url" => {
                        i += 1;
                        base_url = Some(
                            args.get(i)
                                .ok_or((2, "Missing --base-url".to_string()))?
                                .clone(),
                        );
                    }
                    "--output" => {
                        i += 1;
                        output_path = Some(PathBuf::from(
                            args.get(i).ok_or((2, "Missing --output".to_string()))?,
                        ));
                    }
                    "--min-app-version" => {
                        i += 1;
                        min_app_version = args
                            .get(i)
                            .ok_or((2, "Missing --min-app-version".to_string()))?
                            .clone();
                    }
                    "--feature-enabled" => {
                        i += 1;
                        let v = args
                            .get(i)
                            .ok_or((2, "Missing --feature-enabled".to_string()))?;
                        feature_enabled = v.eq_ignore_ascii_case("true") || v == "1";
                    }
                    "--report-url" => {
                        i += 1;
                        report_url = args
                            .get(i)
                            .ok_or((2, "Missing --report-url".to_string()))?
                            .clone();
                    }
                    "--generated-at" => {
                        i += 1;
                        generated_at_override = Some(
                            args.get(i)
                                .ok_or((2, "Missing --generated-at".to_string()))?
                                .clone(),
                        );
                    }
                    "--verify" => verify = true,
                    other => return Err((2, format!("Unknown option: {other}"))),
                }
                i += 1;
            }

            let source_dir = source_dir.ok_or((2, "Missing --source".to_string()))?;
            let base_url = base_url.ok_or((2, "Missing --base-url".to_string()))?;
            let output_path = output_path.unwrap_or_else(|| source_dir.join("catalog.json"));

            let opts = BuildOptions {
                source_dir,
                base_url,
                output_path,
                min_app_version,
                feature_enabled,
                report_url,
                generated_at_override,
                verify,
            };
            build_catalog(&opts).map_err(|e| (1, e))
        }
        Some("validate") => {
            let Some(path) = args.get(1) else {
                return Err((2, "Usage: lsg catalog validate <catalog.json>".to_string()));
            };
            let count = validate_catalog_file(std::path::Path::new(path)).map_err(|e| (1, e))?;
            println!("Catalog valid: {count} items.");
            Ok(())
        }
        Some("verify") => {
            let Some(path) = args.get(1) else {
                return Err((
                    2,
                    "Usage: lsg catalog verify <catalog.json> [--delay-ms <ms>]".to_string(),
                ));
            };
            let mut delay_ms = 150u64;
            let mut i = 2;
            while i < args.len() {
                if args[i] == "--delay-ms" {
                    i += 1;
                    delay_ms = args
                        .get(i)
                        .ok_or((2, "Missing --delay-ms".to_string()))?
                        .parse::<u64>()
                        .map_err(|_| (2, "Invalid --delay-ms".to_string()))?;
                } else {
                    return Err((2, format!("Unknown option: {}", args[i])));
                }
                i += 1;
            }
            verify_catalog_file(std::path::Path::new(path), delay_ms).map_err(|e| (1, e))
        }
        _ => Err((
            2,
            "Usage: lsg catalog <build|validate|verify> ...".to_string(),
        )),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::fs;

    #[test]
    fn catalog_build_and_validate_golden_format() {
        let root = std::env::temp_dir().join(format!("lsg_cli_cat_{}", std::process::id()));
        let _ = fs::remove_dir_all(&root);
        let src = root.join("src");
        let item1 = src.join("01-waves");
        let item2 = src.join("02-upcoming");
        fs::create_dir_all(&item1).unwrap();
        fs::create_dir_all(&item2).unwrap();

        fs::write(item1.join("clip.mp4"), b"0000ftypmp42").unwrap();
        fs::write(item1.join("thumb.png"), b"\x89PNG\r\n\x1a\n").unwrap();
        fs::write(
            item1.join("item.json"),
            r#"{
  "id": "ocean-waves",
  "title": "Ocean Waves",
  "author": "Artist",
  "license": "CC0",
  "category": "Nature",
  "tags": ["ocean", "calm"],
  "durationSeconds": 10,
  "fps": 30,
  "aspect": "16:9",
  "added": "2026-12-01T00:00:00Z",
  "thumbnail": "thumb.png",
  "variants": [
    { "label": "1080p", "width": 1920, "height": 1080, "file": "clip.mp4" }
  ]
}"#,
        )
        .unwrap();

        fs::write(
            item2.join("item.json"),
            r#"{
  "id": "aurora-next",
  "title": "Aurora Next",
  "category": "Space",
  "added": "2026-12-02T00:00:00Z",
  "availableFrom": "2027-01-01",
  "comingSoonNote": "Arriving soon"
}"#,
        )
        .unwrap();

        let out = root.join("catalog.json");
        let opts = BuildOptions {
            source_dir: src,
            base_url: "https://cdn.example.com/".to_string(),
            output_path: out.clone(),
            min_app_version: "4.27.0".to_string(),
            feature_enabled: true,
            report_url: "mailto:crygenesis11@gmail.com".to_string(),
            generated_at_override: Some("2026-12-22T00:00:00.0000000Z".to_string()),
            verify: false,
        };
        build_catalog(&opts).unwrap();

        let raw = fs::read(&out).unwrap();
        assert!(
            !raw.starts_with(&[0xEF, 0xBB, 0xBF]),
            "Must not have UTF-8 BOM"
        );
        let text = String::from_utf8(raw).unwrap();
        assert!(!text.contains('\r'), "Must use LF newlines");
        assert!(text.contains("\"schemaVersion\": 1"));
        assert!(text.contains("\"status\": \"coming_soon\""));
        assert_eq!(validate_catalog_file(&out).unwrap(), 2);

        let _ = fs::remove_dir_all(&root);
    }
}
