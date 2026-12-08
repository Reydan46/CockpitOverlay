use std::cmp::Ordering;
use std::collections::HashSet;

use crate::ipc::{AccountQuotaState, QuotaWindow};
use crate::protocol::RawModelQuota;
use crate::reset_time::{format_rfc3339_utc, parse_reset_time};

pub fn extract(
    raw_models: &[RawModelQuota],
) -> (Option<QuotaWindow>, Option<QuotaWindow>, Vec<QuotaWindow>) {
    if raw_models.is_empty() {
        return (None, None, Vec::new());
    }

    let valid: Vec<&RawModelQuota> = raw_models
        .iter()
        .filter(|m| !m.name.trim().is_empty() && !is_excluded(&m.name))
        .collect();

    if valid.is_empty() {
        return (None, None, Vec::new());
    }

    let summary_buckets: Vec<&RawModelQuota> = valid
        .iter()
        .copied()
        .filter(|m| is_summary_bucket(&m.name))
        .collect();

    if !summary_buckets.is_empty() {
        return extract_from_summary_buckets(&summary_buckets);
    }

    extract_legacy_fallback(&valid)
}

fn extract_from_summary_buckets(
    buckets: &[&RawModelQuota],
) -> (Option<QuotaWindow>, Option<QuotaWindow>, Vec<QuotaWindow>) {
    let five_hour_raw = find_preferred(buckets, &["gemini-5h", "gemini:5h"])
        .or_else(|| buckets.iter().copied().find(|m| ends_with_period(&m.name, "5h")));

    let weekly_raw = find_preferred(buckets, &["gemini-weekly", "gemini:weekly"]).or_else(|| {
        buckets
            .iter()
            .copied()
            .find(|m| ends_with_period(&m.name, "weekly") && !is_carbon(&m.name))
    });

    let five_hour = five_hour_raw.map(|r| to_window(r, "5h"));
    let weekly = weekly_raw.map(|r| to_window(r, "Week"));

    let mut extras = Vec::new();
    let mut seen_ids = HashSet::new();
    if let Some(ref w) = five_hour {
        seen_ids.insert(w.id.to_ascii_lowercase());
    }
    if let Some(ref w) = weekly {
        seen_ids.insert(w.id.to_ascii_lowercase());
    }

    for bucket in buckets {
        if !seen_ids.insert(bucket.name.to_ascii_lowercase()) {
            continue;
        }
        extras.push(to_window(bucket, &format_extra_label(bucket)));
    }

    (five_hour, weekly, extras)
}

fn extract_legacy_fallback(
    models: &[&RawModelQuota],
) -> (Option<QuotaWindow>, Option<QuotaWindow>, Vec<QuotaWindow>) {
    let gemini_models: Vec<&RawModelQuota> = models
        .iter()
        .copied()
        .filter(|m| m.name.to_ascii_lowercase().contains("gemini") && !is_carbon(&m.name))
        .collect();

    if gemini_models.is_empty() {
        return (None, None, Vec::new());
    }

    let min_pct = gemini_models
        .iter()
        .map(|m| m.percentage.clamp(0, 100))
        .min()
        .unwrap_or(0);

    let earliest_reset_ms = gemini_models
        .iter()
        .filter_map(|m| parse_reset_time(m.reset_time.as_deref()))
        .min();

    let five_hour = QuotaWindow {
        id: "gemini:legacy".to_string(),
        label: "5h".to_string(),
        percentage: min_pct,
        reset_at: earliest_reset_ms.map(format_rfc3339_utc),
        is_exhausted: min_pct <= 0,
    };

    (Some(five_hour), None, Vec::new())
}

pub fn sort_other_accounts(accounts: &mut [AccountQuotaState]) {
    accounts.sort_by(|a, b| {
        let a_disabled = i32::from(a.disabled || a.is_forbidden);
        let b_disabled = i32::from(b.disabled || b.is_forbidden);
        a_disabled
            .cmp(&b_disabled)
            .then_with(|| {
                let a_w = a
                    .weekly
                    .as_ref()
                    .and_then(|w| parse_reset_time(w.reset_at.as_deref()));
                let b_w = b
                    .weekly
                    .as_ref()
                    .and_then(|w| parse_reset_time(w.reset_at.as_deref()));
                let a_has = i32::from(a_w.is_none());
                let b_has = i32::from(b_w.is_none());
                a_has.cmp(&b_has).then_with(|| match (a_w, b_w) {
                    (Some(x), Some(y)) => x.cmp(&y),
                    (None, None) => Ordering::Equal,
                    (Some(_), None) => Ordering::Less,
                    (None, Some(_)) => Ordering::Greater,
                })
            })
            .then_with(|| {
                let a_5 = a
                    .five_hour
                    .as_ref()
                    .and_then(|w| parse_reset_time(w.reset_at.as_deref()))
                    .unwrap_or(i64::MAX);
                let b_5 = b
                    .five_hour
                    .as_ref()
                    .and_then(|w| parse_reset_time(w.reset_at.as_deref()))
                    .unwrap_or(i64::MAX);
                a_5.cmp(&b_5)
            })
            .then_with(|| {
                let a_pct = a.weekly.as_ref().map(|w| w.percentage).unwrap_or(-1);
                let b_pct = b.weekly.as_ref().map(|w| w.percentage).unwrap_or(-1);
                b_pct.cmp(&a_pct)
            })
            .then_with(|| a.email.to_ascii_lowercase().cmp(&b.email.to_ascii_lowercase()))
    });
}

pub fn is_excluded(name: &str) -> bool {
    let lower = name.trim().to_ascii_lowercase();
    if lower.is_empty() {
        return true;
    }

    if lower.starts_with("3p-")
        || lower.starts_with("3p:")
        || lower.starts_with("claude")
        || lower.starts_with("gpt-")
        || lower.contains("claude")
        || lower.contains("gpt")
    {
        return true;
    }

    if lower == "argon:5h"
        || lower == "argon:weekly"
        || (lower.starts_with("gemini-argon-")
            && (lower.ends_with("-5h") || lower.ends_with("-weekly")))
    {
        return true;
    }

    false
}

fn is_summary_bucket(name: &str) -> bool {
    ends_with_period(name, "5h") || ends_with_period(name, "weekly")
}

fn ends_with_period(name: &str, period: &str) -> bool {
    let lower = name.to_ascii_lowercase();
    lower.ends_with(&format!("-{period}")) || lower.ends_with(&format!(":{period}"))
}

fn is_carbon(name: &str) -> bool {
    name.to_ascii_lowercase().contains("carbon")
}

fn find_preferred<'a>(buckets: &[&'a RawModelQuota], names: &[&str]) -> Option<&'a RawModelQuota> {
    for target in names {
        if let Some(hit) = buckets
            .iter()
            .copied()
            .find(|m| m.name.eq_ignore_ascii_case(target))
        {
            return Some(hit);
        }
    }
    None
}

fn to_window(raw: &RawModelQuota, label: &str) -> QuotaWindow {
    let mut pct = raw.percentage.clamp(0, 100);
    let exhausted = raw.summary_exhausted.unwrap_or(pct <= 0);
    if exhausted && pct > 0 {
        pct = 0;
    }
    let reset_at = parse_reset_time(raw.reset_time.as_deref()).map(format_rfc3339_utc);

    QuotaWindow {
        id: raw.name.clone(),
        label: label.to_string(),
        percentage: pct,
        reset_at,
        is_exhausted: exhausted,
    }
}

fn format_extra_label(bucket: &RawModelQuota) -> String {
    if is_carbon(&bucket.name) {
        return if ends_with_period(&bucket.name, "5h") {
            "Carbon (5h)".to_string()
        } else {
            "Carbon (Week)".to_string()
        };
    }

    if let Some(ref disp) = bucket.display_name {
        let trimmed = disp.trim();
        if !trimmed.is_empty() {
            return trimmed.to_string();
        }
    }

    bucket.name.clone()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn raw(name: &str, pct: i32, reset: Option<&str>) -> RawModelQuota {
        RawModelQuota {
            name: name.into(),
            display_name: None,
            percentage: pct,
            reset_time: reset.map(str::to_string),
            summary_exhausted: None,
        }
    }

    #[test]
    fn extracts_summary_and_excludes_claude_gpt_argon() {
        let models = vec![
            raw("3p-5h", 10, Some("2099-01-01T01:00:00Z")),
            raw("3p-weekly", 20, Some("2099-01-05T00:00:00Z")),
            raw("claude-sonnet-4-5", 15, None),
            raw("gpt-oss-120b", 30, None),
            raw("argon:5h", 40, None),
            raw("gemini-argon-wtu-weekly", 50, None),
            raw("gemini-5h", 85, Some("2099-01-01T05:00:00Z")),
            raw("gemini-weekly", 62, Some("2099-01-07T00:00:00Z")),
            raw("gemini-carbon-wtu-weekly", 91, Some("2099-01-08T00:00:00Z")),
        ];

        let (fh, wk, extras) = extract(&models);
        assert_eq!(fh.as_ref().unwrap().percentage, 85);
        assert_eq!(fh.as_ref().unwrap().label, "5h");
        assert_eq!(wk.as_ref().unwrap().percentage, 62);
        assert_eq!(wk.as_ref().unwrap().label, "Week");
        assert_eq!(extras.len(), 1);
        assert_eq!(extras[0].label, "Carbon (Week)");
    }

    #[test]
    fn supports_colon_format_and_legacy_fallback() {
        let colon = vec![
            raw("gemini:5h", 77, Some("2099-01-01T05:00:00Z")),
            raw("carbon:weekly", 44, None),
        ];
        let (fh, wk, extras) = extract(&colon);
        assert_eq!(fh.unwrap().id, "gemini:5h");
        assert!(wk.is_none());
        assert_eq!(extras[0].label, "Carbon (Week)");

        let legacy = vec![
            raw("gemini-3-pro", 80, Some("2099-01-01T09:00:00Z")),
            raw("gemini-3-flash", 35, Some("2099-01-01T04:00:00Z")),
        ];
        let (lfh, lwk, lextras) = extract(&legacy);
        let w = lfh.unwrap();
        assert_eq!(w.id, "gemini:legacy");
        assert_eq!(w.percentage, 35);
        assert_eq!(w.reset_at.as_deref(), Some("2099-01-01T04:00:00Z"));
        assert!(lwk.is_none());
        assert!(lextras.is_empty());
    }

    #[test]
    fn sorts_other_accounts_consistently() {
        let mut accounts = vec![
            AccountQuotaState {
                id: "3".into(),
                email: "disabled@x.com".into(),
                name: None,
                is_current: false,
                disabled: true,
                subscription_tier: None,
                quota_status: "ok".into(),
                updated_at: None,
                is_stale: false,
                is_forbidden: false,
                five_hour: None,
                weekly: Some(QuotaWindow {
                    id: "w".into(),
                    label: "Week".into(),
                    percentage: 100,
                    reset_at: Some("2026-12-08T10:00:00Z".into()),
                    is_exhausted: false,
                }),
                extra_windows: vec![],
            },
            AccountQuotaState {
                id: "2".into(),
                email: "later@x.com".into(),
                name: None,
                is_current: false,
                disabled: false,
                subscription_tier: None,
                quota_status: "ok".into(),
                updated_at: None,
                is_stale: false,
                is_forbidden: false,
                five_hour: None,
                weekly: Some(QuotaWindow {
                    id: "w".into(),
                    label: "Week".into(),
                    percentage: 80,
                    reset_at: Some("2026-12-09T10:00:00Z".into()),
                    is_exhausted: false,
                }),
                extra_windows: vec![],
            },
            AccountQuotaState {
                id: "1".into(),
                email: "sooner@x.com".into(),
                name: None,
                is_current: false,
                disabled: false,
                subscription_tier: None,
                quota_status: "ok".into(),
                updated_at: None,
                is_stale: false,
                is_forbidden: false,
                five_hour: None,
                weekly: Some(QuotaWindow {
                    id: "w".into(),
                    label: "Week".into(),
                    percentage: 50,
                    reset_at: Some("2026-12-08T12:00:00Z".into()),
                    is_exhausted: false,
                }),
                extra_windows: vec![],
            },
        ];

        sort_other_accounts(&mut accounts);
        assert_eq!(accounts[0].id, "1");
        assert_eq!(accounts[1].id, "2");
        assert_eq!(accounts[2].id, "3");
    }
}
