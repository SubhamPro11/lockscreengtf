use std::path::PathBuf;

use lsg_core::catalog::{
    ComingSoonReason, ItemState, build_sanitized_file_name, evaluate_availability,
    is_allowed_media_format, is_valid_https_url, is_valid_item_id, is_valid_sha256,
};
use lsg_core::display_name::format_title;
use lsg_core::idle::{AwayPauseMode, compute_threshold_seconds};
use lsg_core::json::JsonValue;
use lsg_core::optimizer::{FitMode, compute_target};
use lsg_core::sha256::sha256_bytes_hex;
use lsg_core::signatures::{has_valid_media_signature, has_valid_thumbnail_signature};

fn load_vector(name: &str) -> JsonValue {
    let manifest_dir = PathBuf::from(env!("CARGO_MANIFEST_DIR"));
    let path = manifest_dir
        .join("..")
        .join("..")
        .join("..")
        .join("testvectors")
        .join(name);
    let raw = std::fs::read_to_string(&path)
        .unwrap_or_else(|e| panic!("Failed to read {}: {e}", path.display()));
    JsonValue::parse(&raw).unwrap_or_else(|e| panic!("Failed to parse {}: {e}", path.display()))
}

fn decode_hex(hex: &str) -> Vec<u8> {
    assert!(hex.len().is_multiple_of(2));
    (0..hex.len())
        .step_by(2)
        .map(|i| u8::from_str_radix(&hex[i..i + 2], 16).unwrap())
        .collect()
}

#[test]
fn sha256_and_signature_vectors() {
    let doc = load_vector("sha256-and-signature.json");

    for case in doc.get("sha256").unwrap().as_array().unwrap() {
        let bytes = decode_hex(case.get("dataHex").unwrap().as_str().unwrap());
        let expected = case.get("expectedSha256").unwrap().as_str().unwrap();
        assert_eq!(sha256_bytes_hex(&bytes), expected);
    }

    for case in doc.get("mediaSignatures").unwrap().as_array().unwrap() {
        let fmt = case.get("format").unwrap().as_str().unwrap();
        let header = decode_hex(case.get("headerHex").unwrap().as_str().unwrap());
        let expected = case.get("expected").unwrap().as_bool().unwrap();
        assert_eq!(has_valid_media_signature(&header, fmt), expected);
    }

    for case in doc.get("thumbnailSignatures").unwrap().as_array().unwrap() {
        let header = decode_hex(case.get("headerHex").unwrap().as_str().unwrap());
        let expected = case.get("expected").unwrap().as_bool().unwrap();
        assert_eq!(has_valid_thumbnail_signature(&header), expected);
    }
}

#[test]
fn catalog_validation_vectors() {
    let doc = load_vector("catalog-validation.json");

    for case in doc.get("itemIds").unwrap().as_array().unwrap() {
        let id = case.get("id").unwrap().as_str().unwrap();
        let expected = case.get("expected").unwrap().as_bool().unwrap();
        assert_eq!(is_valid_item_id(id), expected, "id={id}");
    }

    for case in doc.get("sha256").unwrap().as_array().unwrap() {
        let value = case.get("value").unwrap().as_str().unwrap();
        let expected = case.get("expected").unwrap().as_bool().unwrap();
        assert_eq!(is_valid_sha256(value), expected);
    }

    for case in doc.get("formats").unwrap().as_array().unwrap() {
        let fmt = case.get("format").unwrap().as_str().unwrap();
        let expected_ok = case.get("expectedAllowed").unwrap().as_bool().unwrap();
        let expected_norm = case.get("expectedNormalized").unwrap().as_str().unwrap();
        let (ok, norm) = is_allowed_media_format(fmt);
        assert_eq!(ok, expected_ok);
        assert_eq!(norm, expected_norm);
    }

    for case in doc.get("urls").unwrap().as_array().unwrap() {
        let url = case.get("url").unwrap().as_str().unwrap();
        let host = case.get("allowedHost").unwrap().as_str().unwrap();
        let expected = case.get("expected").unwrap().as_bool().unwrap();
        assert_eq!(is_valid_https_url(url, host), expected, "url={url}");
    }

    for case in doc.get("sanitizedFileNames").unwrap().as_array().unwrap() {
        let item_id = case.get("itemId").unwrap().as_str().unwrap();
        let sha = case.get("sha256").unwrap().as_str().unwrap();
        let ext = case.get("extension").unwrap().as_str().unwrap();
        let expected = case.get("expected").unwrap().as_str().unwrap();
        assert_eq!(
            build_sanitized_file_name(item_id, sha, ext).unwrap(),
            expected
        );
    }
}

#[test]
fn availability_policy_vectors() {
    let doc = load_vector("availability-policy.json");

    for case in doc.get("cases").unwrap().as_array().unwrap() {
        let status = case.get("status").and_then(JsonValue::as_str);
        let available_from = case.get("availableFrom").and_then(JsonValue::as_str);
        let has_variants = case.get("hasVariants").unwrap().as_bool().unwrap();
        let not_found = case.get("isNotFoundOnServer").unwrap().as_bool().unwrap();
        let now_utc = case.get("nowUtc").unwrap().as_str().unwrap();

        let (state, reason) =
            evaluate_availability(status, available_from, has_variants, not_found, now_utc);

        let expected_state = match case.get("expectedState").unwrap().as_str().unwrap() {
            "Available" => ItemState::Available,
            "ComingSoon" => ItemState::ComingSoon,
            "Hidden" => ItemState::Hidden,
            other => panic!("Unknown state {other}"),
        };
        let expected_reason = match case.get("expectedReason").unwrap().as_str().unwrap() {
            "None" => ComingSoonReason::None,
            "Flagged" => ComingSoonReason::Flagged,
            "DateNotReached" => ComingSoonReason::DateNotReached,
            "NoFiles" => ComingSoonReason::NoFiles,
            "NotFoundOnServer" => ComingSoonReason::NotFoundOnServer,
            other => panic!("Unknown reason {other}"),
        };

        assert_eq!(state, expected_state);
        assert_eq!(reason, expected_reason);
    }
}

#[test]
fn display_name_vectors() {
    let doc = load_vector("display-name.json");
    for case in doc.get("cases").unwrap().as_array().unwrap() {
        let input = case.get("input").unwrap().as_str().unwrap();
        let expected = case.get("expected").unwrap().as_str().unwrap();
        assert_eq!(format_title(input), expected, "input={input}");
    }
}

#[test]
fn optimizer_target_vectors() {
    let doc = load_vector("optimizer-target.json");
    for case in doc.get("cases").unwrap().as_array().unwrap() {
        let fit = match case.get("fitMode").unwrap().as_str().unwrap() {
            "Fit" => FitMode::Fit,
            "Stretch" => FitMode::Stretch,
            "Center" => FitMode::Center,
            _ => FitMode::Fill,
        };
        let target = compute_target(
            case.get("sourceWidth").unwrap().as_u64().unwrap() as u32,
            case.get("sourceHeight").unwrap().as_u64().unwrap() as u32,
            case.get("fpsNumerator").unwrap().as_u64().unwrap() as u32,
            case.get("fpsDenominator").unwrap().as_u64().unwrap() as u32,
            case.get("sourceBitrateBps").unwrap().as_u64().unwrap() as u32,
            case.get("monitorWidth").unwrap().as_u64().unwrap() as u32,
            case.get("monitorHeight").unwrap().as_u64().unwrap() as u32,
            case.get("monitorRefreshHz").unwrap().as_f64().unwrap(),
            case.get("preset").unwrap().as_str().unwrap(),
            fit,
        );
        assert_eq!(
            target.width,
            case.get("expectedWidth").unwrap().as_u64().unwrap() as u32
        );
        assert_eq!(
            target.height,
            case.get("expectedHeight").unwrap().as_u64().unwrap() as u32
        );
        assert_eq!(
            target.fps_numerator,
            case.get("expectedFpsNum").unwrap().as_u64().unwrap() as u32
        );
        assert_eq!(
            target.fps_denominator,
            case.get("expectedFpsDen").unwrap().as_u64().unwrap() as u32
        );
        assert_eq!(
            target.bitrate_bps,
            case.get("expectedBitrateBps").unwrap().as_u64().unwrap() as u32
        );
    }
}

#[test]
fn idle_threshold_vectors() {
    let doc = load_vector("idle-threshold.json");
    for case in doc.get("cases").unwrap().as_array().unwrap() {
        let mode = match case.get("mode").unwrap().as_str().unwrap() {
            "Never" => AwayPauseMode::Never,
            "AfterMinutes" => AwayPauseMode::AfterMinutes,
            _ => AwayPauseMode::FollowWindowsPowerSettings,
        };
        let actual = compute_threshold_seconds(
            mode,
            case.get("customMinutes").unwrap().as_f64().unwrap() as i32,
            case.get("displayTimeoutSeconds").unwrap().as_u64().unwrap() as u32,
            case.get("sleepTimeoutSeconds").unwrap().as_u64().unwrap() as u32,
        );
        let expected = case.get("expectedSeconds").and_then(JsonValue::as_u64);
        assert_eq!(actual, expected);
    }
}
