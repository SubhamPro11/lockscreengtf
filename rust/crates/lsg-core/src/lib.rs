pub mod json;
pub mod sha256;

pub mod signatures {
    pub fn has_valid_media_signature(header: &[u8], expected_format: &str) -> bool {
        if header.len() < 4 {
            return false;
        }
        let fmt = expected_format
            .trim()
            .trim_start_matches('.')
            .to_ascii_lowercase();
        match fmt.as_str() {
            "gif" => header.len() >= 6 && (&header[..6] == b"GIF87a" || &header[..6] == b"GIF89a"),
            "mp4" => header.len() >= 8 && &header[4..8] == b"ftyp",
            "webm" | "mkv" => header[..4] == [0x1A, 0x45, 0xDF, 0xA3],
            _ => false,
        }
    }

    pub fn has_valid_thumbnail_signature(header: &[u8]) -> bool {
        if header.len() < 4 {
            return false;
        }
        if header[0] == 0xFF && header[1] == 0xD8 && header[2] == 0xFF {
            return true;
        }
        if header[..4] == [0x89, 0x50, 0x4E, 0x47] {
            return true;
        }
        if header.len() >= 12 && &header[..4] == b"RIFF" && &header[8..12] == b"WEBP" {
            return true;
        }
        header.len() >= 6 && (&header[..6] == b"GIF87a" || &header[..6] == b"GIF89a")
    }
}

pub mod catalog {
    #[derive(Debug, Clone, Copy, PartialEq, Eq)]
    pub enum ItemState {
        Available,
        ComingSoon,
        Hidden,
    }

    #[derive(Debug, Clone, Copy, PartialEq, Eq)]
    pub enum ComingSoonReason {
        None,
        Flagged,
        DateNotReached,
        NoFiles,
        NotFoundOnServer,
    }

    pub fn is_valid_item_id(id: &str) -> bool {
        !id.is_empty()
            && id.len() <= 64
            && id
                .bytes()
                .all(|b| b.is_ascii_lowercase() || b.is_ascii_digit() || b == b'-')
    }

    pub fn is_valid_sha256(sha256: &str) -> bool {
        sha256.len() == 64 && sha256.bytes().all(|b| b.is_ascii_hexdigit())
    }

    pub fn is_allowed_media_format(format: &str) -> (bool, String) {
        let norm = format.trim().trim_start_matches('.').to_ascii_lowercase();
        let ok = matches!(norm.as_str(), "gif" | "mp4" | "webm" | "mkv");
        (ok, norm)
    }

    pub fn is_valid_https_url(raw_url: &str, allowed_host: &str) -> bool {
        let trimmed = raw_url.trim();
        let Some(rest) = trimmed
            .strip_prefix("https://")
            .or_else(|| trimmed.strip_prefix("HTTPS://"))
        else {
            return false;
        };
        let host_port = rest.split(['/', '?', '#']).next().unwrap_or("");
        let host = host_port.split(':').next().unwrap_or("");
        !host.is_empty() && host.eq_ignore_ascii_case(allowed_host)
    }

    pub fn build_sanitized_file_name(
        item_id: &str,
        sha256: &str,
        extension: &str,
    ) -> Result<String, String> {
        if !is_valid_item_id(item_id) {
            return Err(format!("Invalid cloud item id: '{item_id}'."));
        }
        if !is_valid_sha256(sha256) {
            return Err("Invalid SHA-256 hex digest.".to_string());
        }
        let clean_ext = extension
            .trim()
            .trim_start_matches('.')
            .to_ascii_lowercase();
        if !matches!(
            clean_ext.as_str(),
            "gif" | "mp4" | "webm" | "mkv" | "webp" | "jpg" | "jpeg" | "png"
        ) {
            return Err(format!("Unsupported file extension: '{extension}'."));
        }
        let prefix = sha256[..8].to_ascii_lowercase();
        Ok(format!("{item_id}-{prefix}.{clean_ext}"))
    }

    pub fn normalize_status(raw_status: Option<&str>) -> &'static str {
        match raw_status.map(|s| s.trim().to_ascii_lowercase()).as_deref() {
            Some("coming_soon") => "coming_soon",
            Some("hidden") => "hidden",
            _ => "available",
        }
    }

    pub fn parse_iso_utc_epoch_seconds(raw: &str) -> Option<i64> {
        let s = raw.trim();
        // Supports YYYY-MM-DD or YYYY-MM-DDTHH:MM:SSZ
        let (date_part, time_part) = if let Some((d, t)) = s.split_once('T') {
            (d, Some(t.trim_end_matches('Z')))
        } else {
            (s, None)
        };
        let mut dp = date_part.split('-');
        let year: i64 = dp.next()?.parse().ok()?;
        let month: i64 = dp.next()?.parse().ok()?;
        let day: i64 = dp.next()?.parse().ok()?;
        if dp.next().is_some() || !(1..=12).contains(&month) || !(1..=31).contains(&day) {
            return None;
        }
        let (hour, min, sec) = if let Some(tp) = time_part {
            let mut t = tp.split(':');
            let h: i64 = t.next()?.parse().ok()?;
            let m: i64 = t.next()?.parse().ok()?;
            let sec_str = t.next().unwrap_or("0");
            let sec_int: i64 = sec_str.split('.').next()?.parse().ok()?;
            if !(0..24).contains(&h) || !(0..60).contains(&m) || !(0..60).contains(&sec_int) {
                return None;
            }
            (h, m, sec_int)
        } else {
            (0, 0, 0)
        };
        // Howard Hinnant's civil-from-days inverse (UTC)
        let y = if month <= 2 { year - 1 } else { year };
        let era = if y >= 0 { y } else { y - 399 } / 400;
        let yoe = y - era * 400;
        let doy = (153 * (if month > 2 { month - 3 } else { month + 9 }) + 2) / 5 + day - 1;
        let doe = yoe * 365 + yoe / 4 - yoe / 100 + doy;
        let days = era * 146097 + doe - 719468;
        Some(days * 86400 + hour * 3600 + min * 60 + sec)
    }

    pub fn evaluate_availability(
        status: Option<&str>,
        available_from: Option<&str>,
        has_variants: bool,
        is_not_found_on_server: bool,
        now_utc_iso: &str,
    ) -> (ItemState, ComingSoonReason) {
        let norm = normalize_status(status);
        if norm == "hidden" {
            return (ItemState::Hidden, ComingSoonReason::None);
        }
        if norm == "coming_soon" {
            return (ItemState::ComingSoon, ComingSoonReason::Flagged);
        }
        if let (Some(avail), Some(now)) = (
            available_from.and_then(parse_iso_utc_epoch_seconds),
            parse_iso_utc_epoch_seconds(now_utc_iso),
        ) && avail > now
        {
            return (ItemState::ComingSoon, ComingSoonReason::DateNotReached);
        }
        if !has_variants {
            return (ItemState::ComingSoon, ComingSoonReason::NoFiles);
        }
        if is_not_found_on_server {
            return (ItemState::ComingSoon, ComingSoonReason::NotFoundOnServer);
        }
        (ItemState::Available, ComingSoonReason::None)
    }
}

pub mod display_name {
    const SITE_SUFFIXES: &[&str] = &["moewalls", "com", "net", "org", "io"];

    pub fn format_title(file_name_or_path: &str) -> String {
        let trimmed = file_name_or_path.trim();
        if trimmed.is_empty() {
            return String::new();
        }
        let name = trimmed.rsplit(['/', '\\']).next().unwrap_or(trimmed);
        let stem = match name.rfind('.') {
            Some(idx) if idx > 0 => &name[..idx],
            _ => name,
        };

        let has_spaces = stem.contains(' ');
        let has_upper = stem.chars().any(char::is_uppercase);
        let has_lower = stem.chars().any(char::is_lowercase);
        if has_spaces || (has_upper && has_lower) {
            return stem.split_whitespace().collect::<Vec<_>>().join(" ");
        }

        let sep_count = stem.chars().filter(|&c| c == '-' || c == '_').count();
        if sep_count < 2 {
            return stem.to_string();
        }

        let normalized = stem.replace(['-', '_'], " ");
        let mut tokens: Vec<String> = normalized
            .split_whitespace()
            .map(ToString::to_string)
            .collect();

        while tokens.len() > 1 {
            let last = tokens.last().unwrap().to_ascii_lowercase();
            if SITE_SUFFIXES.contains(&last.as_str()) {
                tokens.pop();
            } else {
                break;
            }
        }

        for token in &mut tokens {
            let mut chars = token.chars();
            if let Some(first) = chars.next() {
                let upper: String = first.to_uppercase().collect();
                *token = format!("{upper}{}", chars.as_str());
            }
        }
        tokens.join(" ")
    }
}

pub mod optimizer {
    #[derive(Debug, Clone, Copy, PartialEq, Eq)]
    pub enum FitMode {
        Fill,
        Fit,
        Stretch,
        Center,
    }

    #[derive(Debug, Clone, Copy, PartialEq, Eq)]
    pub struct OptimizerTarget {
        pub width: u32,
        pub height: u32,
        pub fps_numerator: u32,
        pub fps_denominator: u32,
        pub bitrate_bps: u32,
    }

    #[derive(Clone, Copy)]
    struct Ratio {
        num: u64,
        den: u64,
    }

    impl Ratio {
        fn lt(self, other: Self) -> bool {
            self.num * other.den < other.num * self.den
        }
        fn min(self, other: Self) -> Self {
            if self.lt(other) { self } else { other }
        }
        fn max(self, other: Self) -> Self {
            if self.lt(other) { other } else { self }
        }
    }

    fn gcd(mut a: u32, mut b: u32) -> u32 {
        while b != 0 {
            let next = a % b;
            a = b;
            b = next;
        }
        if a == 0 { 1 } else { a }
    }

    fn display_ratio(source: u32, target: u32) -> Ratio {
        if source == 0 {
            return Ratio { num: 1, den: 1 };
        }
        let fitted = target.min(source).max(2);
        Ratio {
            num: fitted as u64,
            den: source as u64,
        }
    }

    fn scale_even_axis(value: u32, ratio: Ratio, cover_round_up: bool) -> u32 {
        let scaled = (value as u64) * ratio.num / ratio.den;
        let mut even = scaled & !1u64;
        if cover_round_up && scaled < value as u64 {
            even = (scaled + 1) & !1u64;
        }
        even.max(2) as u32
    }

    #[allow(clippy::too_many_arguments)]
    pub fn compute_target(
        source_width: u32,
        source_height: u32,
        mut fps_numerator: u32,
        mut fps_denominator: u32,
        source_bitrate_bps: u32,
        monitor_width: u32,
        monitor_height: u32,
        monitor_refresh_hz: f64,
        preset: &str,
        fit_mode: FitMode,
    ) -> OptimizerTarget {
        if fps_numerator == 0 {
            fps_numerator = 30;
        }
        if fps_denominator == 0 {
            fps_denominator = 1;
        }
        let div = gcd(fps_numerator, fps_denominator);
        fps_numerator /= div;
        fps_denominator /= div;

        let quality = preset.eq_ignore_ascii_case("quality");
        let efficient = preset.eq_ignore_ascii_case("efficient");
        let known = monitor_width > 0 && monitor_height > 0;

        let mut horizontal = Ratio { num: 1, den: 1 };
        let mut vertical = horizontal;
        if !quality {
            if known && fit_mode == FitMode::Stretch {
                horizontal = display_ratio(source_width, monitor_width);
                vertical = display_ratio(source_height, monitor_height);
            } else if known {
                let across = display_ratio(source_width, monitor_width);
                let down = display_ratio(source_height, monitor_height);
                let uniform = match fit_mode {
                    FitMode::Fit | FitMode::Center => across.min(down),
                    _ => across.max(down),
                };
                horizontal = uniform;
                vertical = uniform;
            }
            if efficient {
                let cap = display_ratio(source_width, 1920).min(display_ratio(source_height, 1080));
                horizontal = horizontal.min(cap);
                vertical = vertical.min(cap);
            }
        }

        let covering = fit_mode == FitMode::Fill && !quality;
        let tw = scale_even_axis(source_width, horizontal, covering);
        let th = scale_even_axis(source_height, vertical, covering);

        let ceiling = if monitor_refresh_hz > 0.0 {
            monitor_refresh_hz.min(60.0)
        } else {
            60.0
        };
        let limit = if efficient {
            ceiling.min(30.0)
        } else {
            ceiling
        };
        if (fps_numerator as f64) / (fps_denominator as f64) > limit * 1.002 {
            let drop =
                ((fps_numerator as f64) / (fps_denominator as f64) / (limit * 1.002)).ceil() as u32;
            let near_budget =
                ((fps_numerator as f64) / (fps_denominator as f64)) / (drop as f64) >= limit * 0.8;
            if near_budget && (fps_denominator as u64) * (drop as u64) <= u32::MAX as u64 {
                fps_denominator *= drop;
            } else {
                fps_numerator = (limit * 1000.0).round() as u32;
                fps_denominator = 1000;
            }
        }

        let rate = (fps_numerator as f64) / (fps_denominator as f64);
        let factor = if efficient {
            0.07
        } else if quality {
            0.16
        } else {
            0.10
        };
        let mut bitrate =
            ((tw as f64) * (th as f64) * rate * factor).clamp(1_000_000.0, 50_000_000.0) as u32;
        if source_bitrate_bps >= 1_000_000 {
            bitrate = bitrate.min(source_bitrate_bps);
        }

        OptimizerTarget {
            width: tw,
            height: th,
            fps_numerator,
            fps_denominator,
            bitrate_bps: bitrate,
        }
    }
}

pub mod idle {
    #[derive(Debug, Clone, Copy, PartialEq, Eq)]
    pub enum AwayPauseMode {
        FollowWindowsPowerSettings,
        AfterMinutes,
        Never,
    }

    pub fn compute_threshold_seconds(
        mode: AwayPauseMode,
        custom_minutes: i32,
        display_timeout_seconds: u32,
        sleep_timeout_seconds: u32,
    ) -> Option<u64> {
        match mode {
            AwayPauseMode::Never => None,
            AwayPauseMode::AfterMinutes => Some((custom_minutes.clamp(1, 15) as u64) * 60),
            AwayPauseMode::FollowWindowsPowerSettings => {
                let mut smallest: Option<u32> = None;
                if display_timeout_seconds > 0 {
                    smallest = Some(display_timeout_seconds);
                }
                if sleep_timeout_seconds > 0 && smallest.is_none_or(|s| sleep_timeout_seconds < s) {
                    smallest = Some(sleep_timeout_seconds);
                }
                let Some(s) = smallest else {
                    return Some(600);
                };
                let target = (s as i64 - 20).clamp(30, 600) as u64;
                Some(target)
            }
        }
    }
}
