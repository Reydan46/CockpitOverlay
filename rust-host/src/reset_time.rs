use std::sync::OnceLock;
use std::time::{SystemTime, UNIX_EPOCH};
use time::format_description::well_known::Rfc3339;
use time::{format_description, OffsetDateTime, PrimitiveDateTime};

fn naive_utc_format() -> &'static [format_description::FormatItem<'static>] {
    static FMT: OnceLock<Vec<format_description::FormatItem<'static>>> = OnceLock::new();
    FMT.get_or_init(|| {
        format_description::parse_borrowed::<2>("[year]-[month]-[day] [hour]:[minute]:[second]")
            .expect("valid naive datetime format")
    })
}

pub fn now_utc_ms() -> i64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_millis() as i64)
        .unwrap_or(0)
}

pub fn format_rfc3339_utc(epoch_ms: i64) -> String {
    let nanos = (epoch_ms as i128) * 1_000_000;
    OffsetDateTime::from_unix_timestamp_nanos(nanos)
        .ok()
        .and_then(|dt| dt.format(&Rfc3339).ok())
        .unwrap_or_else(|| "1970-01-01T00:00:00Z".to_string())
}

pub fn parse_reset_time(raw: Option<&str>) -> Option<i64> {
    let raw = raw?;
    let trimmed = raw.trim();
    if trimmed.is_empty() || trimmed == "-" {
        return None;
    }

    if let Ok(dt) = OffsetDateTime::parse(trimmed, &Rfc3339) {
        return Some((dt.unix_timestamp_nanos() / 1_000_000) as i64);
    }

    // Handle ISO timestamps without timezone suffix (e.g. "2026-12-08T15:00:00") as UTC,
    // matching C# DateTimeStyles.AssumeUniversal.
    if trimmed.contains('T') && !trimmed.ends_with('Z') {
        let with_z = format!("{trimmed}Z");
        if let Ok(dt) = OffsetDateTime::parse(&with_z, &Rfc3339) {
            return Some((dt.unix_timestamp_nanos() / 1_000_000) as i64);
        }
    }

    if let Ok(naive) = PrimitiveDateTime::parse(trimmed, naive_utc_format()) {
        let dt = naive.assume_utc();
        return Some((dt.unix_timestamp_nanos() / 1_000_000) as i64);
    }

    if let Ok(epoch) = trimmed.parse::<i64>() {
        if epoch > 0 {
            return Some(if epoch > 10_000_000_000 {
                epoch
            } else {
                epoch.saturating_mul(1000)
            });
        }
    }

    None
}

pub fn format_compact(reset_at_ms: Option<i64>, now_ms: i64) -> String {
    let Some(reset_ms) = reset_at_ms else {
        return "—".to_string();
    };

    let delta_ms = reset_ms - now_ms;
    if delta_ms <= 0 {
        return "reset".to_string();
    }

    if delta_ms < 60_000 {
        return "<1m".to_string();
    }

    let total_minutes = ((delta_ms as f64) / 60_000.0).ceil() as i64;
    let days = total_minutes / (24 * 60);
    let hours = (total_minutes % (24 * 60)) / 60;
    let minutes = total_minutes % 60;

    if days > 0 {
        return if hours > 0 {
            format!("{days}d{hours}h")
        } else {
            format!("{days}d")
        };
    }

    if hours > 0 {
        return if minutes > 0 {
            format!("{hours}h{minutes}m")
        } else {
            format!("{hours}h")
        };
    }

    format!("{}m", minutes.max(1))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn parses_rfc3339_naive_utc_and_epoch() {
        assert_eq!(parse_reset_time(None), None);
        assert_eq!(parse_reset_time(Some("  ")), None);
        assert_eq!(parse_reset_time(Some("-")), None);

        let rfc = parse_reset_time(Some("2026-12-08T15:30:00Z")).unwrap();
        assert_eq!(format_rfc3339_utc(rfc), "2026-12-08T15:30:00Z");

        let offset = parse_reset_time(Some("2026-12-08T18:30:00+03:00")).unwrap();
        assert_eq!(offset, rfc);

        let frac_offset = parse_reset_time(Some("2026-12-12T06:00:00.299715+00:00")).unwrap();
        assert_eq!(format_rfc3339_utc(frac_offset), "2026-12-12T06:00:00.299Z");

        let naive = parse_reset_time(Some("2026-12-08 15:30:00")).unwrap();
        assert_eq!(naive, rfc);

        let sec = parse_reset_time(Some("1796743800")).unwrap();
        assert_eq!(sec, 1_796_743_800_000);

        let ms = parse_reset_time(Some("1796743800123")).unwrap();
        assert_eq!(ms, 1_796_743_800_123);
    }

    #[test]
    fn formats_compact_countdown() {
        let now = 1_700_000_000_000i64;
        assert_eq!(format_compact(None, now), "—");
        assert_eq!(format_compact(Some(now), now), "reset");
        assert_eq!(format_compact(Some(now - 5_000), now), "reset");
        assert_eq!(format_compact(Some(now + 45_000), now), "<1m");
        assert_eq!(format_compact(Some(now + 60_000), now), "1m");
        assert_eq!(format_compact(Some(now + 125_000), now), "3m");
        assert_eq!(format_compact(Some(now + 2 * 3_600_000), now), "2h");
        assert_eq!(
            format_compact(Some(now + 2 * 3_600_000 + 15 * 60_000), now),
            "2h15m"
        );
        assert_eq!(format_compact(Some(now + 48 * 3_600_000), now), "2d");
        assert_eq!(format_compact(Some(now + 51 * 3_600_000), now), "2d3h");
    }
}
