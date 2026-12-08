use serde_json::{json, Value};

use crate::reset_time::{format_rfc3339_utc, parse_reset_time};

pub const AUTOMATION_VERSION: i32 = 1;
pub const ANTIGRAVITY_PLATFORM: &str = "antigravity";
pub const ANTIGRAVITY_IDE_PLATFORM: &str = "antigravity_ide";

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum WsEventKind {
    Unknown,
    Ready,
    DataChanged,
    AccountSwitched,
    Pong,
    AccountsResponse,
    AutomationResponse,
    ErrorResponse,
}

#[derive(Debug, Clone)]
pub struct ParsedWsEnvelope {
    pub kind: WsEventKind,
    pub request_id: Option<String>,
    pub version: Option<String>,
    pub source: Option<String>,
    pub account_id: Option<String>,
    pub email: Option<String>,
    pub error: Option<String>,
    pub payload: Value,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct AccountDescriptor {
    pub id: String,
    pub email: String,
    pub name: Option<String>,
    pub is_current: bool,
    pub disabled: bool,
    pub last_used: i64,
    pub subscription_tier: Option<String>,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct AccountsResponseData {
    pub accounts: Vec<AccountDescriptor>,
    pub current_account_id: Option<String>,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct RawModelQuota {
    pub name: String,
    pub display_name: Option<String>,
    pub percentage: i32,
    pub reset_time: Option<String>,
    pub summary_exhausted: Option<bool>,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct QuotaSnapshotPayload {
    pub account_id: String,
    pub status: String,
    pub updated_at: Option<String>,
    pub is_stale: bool,
    pub is_forbidden: bool,
    pub models: Vec<RawModelQuota>,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct AutomationError {
    pub code: String,
    pub message: String,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct AutomationQuotaResult {
    pub is_ok: bool,
    pub quota: Option<QuotaSnapshotPayload>,
    pub error: Option<AutomationError>,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct AutomationSwitchResult {
    pub is_ok: bool,
    pub effect: Option<String>,
    pub warnings: Vec<String>,
    pub error: Option<AutomationError>,
}

pub fn build_ping() -> &'static str {
    r#"{"type":"ping"}"#
}

pub fn build_get_accounts_request(request_id: &str) -> String {
    json!({
        "type": "request.get_accounts",
        "payload": {
            "request_id": request_id,
        }
    })
    .to_string()
}

pub fn build_automation_quota_request(
    request_id: &str,
    auth_token: &str,
    account_id: &str,
    refresh: bool,
    platform: &str,
) -> String {
    json!({
        "type": "request.automation",
        "payload": {
            "version": AUTOMATION_VERSION,
            "requestId": request_id,
            "authToken": auth_token,
            "command": {
                "operation": "quota",
                "platform": platform,
                "accountId": account_id,
                "refresh": refresh,
            }
        }
    })
    .to_string()
}

pub fn build_automation_switch_request(
    request_id: &str,
    auth_token: &str,
    account_id: &str,
    platform: &str,
) -> String {
    json!({
        "type": "request.automation",
        "payload": {
            "version": AUTOMATION_VERSION,
            "requestId": request_id,
            "authToken": auth_token,
            "command": {
                "operation": "switch",
                "platform": platform,
                "accountId": account_id,
            }
        }
    })
    .to_string()
}

pub fn parse_envelope(raw_json: &str) -> Result<ParsedWsEnvelope, serde_json::Error> {
    let root: Value = serde_json::from_str(raw_json)?;
    let kind_str = get_str(&root, "type").unwrap_or("");
    let payload = root.get("payload").cloned().unwrap_or(Value::Null);

    let env = match kind_str {
        "pong" => ParsedWsEnvelope {
            kind: WsEventKind::Pong,
            request_id: None,
            version: None,
            source: None,
            account_id: None,
            email: None,
            error: None,
            payload,
        },
        "event.ready" => ParsedWsEnvelope {
            kind: WsEventKind::Ready,
            request_id: None,
            version: get_str(&payload, "version").map(str::to_string),
            source: None,
            account_id: None,
            email: None,
            error: None,
            payload,
        },
        "event.data_changed" => ParsedWsEnvelope {
            kind: WsEventKind::DataChanged,
            request_id: None,
            version: None,
            source: get_str(&payload, "source").map(str::to_string),
            account_id: None,
            email: None,
            error: None,
            payload,
        },
        "event.account_switched" => ParsedWsEnvelope {
            kind: WsEventKind::AccountSwitched,
            request_id: None,
            version: None,
            source: None,
            account_id: get_str(&payload, "account_id").map(str::to_string),
            email: get_str(&payload, "email").map(str::to_string),
            error: None,
            payload,
        },
        "response.accounts" => ParsedWsEnvelope {
            kind: WsEventKind::AccountsResponse,
            request_id: get_str(&payload, "request_id").map(str::to_string),
            version: None,
            source: None,
            account_id: None,
            email: None,
            error: None,
            payload,
        },
        "response.automation" => ParsedWsEnvelope {
            kind: WsEventKind::AutomationResponse,
            request_id: get_str(&payload, "requestId").map(str::to_string),
            version: None,
            source: None,
            account_id: None,
            email: None,
            error: None,
            payload,
        },
        "response.error" => ParsedWsEnvelope {
            kind: WsEventKind::ErrorResponse,
            request_id: get_str(&payload, "request_id").map(str::to_string),
            version: None,
            source: None,
            account_id: None,
            email: None,
            error: get_str(&payload, "error").map(str::to_string),
            payload,
        },
        _ => ParsedWsEnvelope {
            kind: WsEventKind::Unknown,
            request_id: None,
            version: None,
            source: None,
            account_id: None,
            email: None,
            error: None,
            payload,
        },
    };

    Ok(env)
}

pub fn parse_accounts_response(payload: &Value) -> AccountsResponseData {
    let current_account_id = get_str(payload, "current_account_id").map(str::to_string);
    let mut accounts = Vec::new();

    if let Some(arr) = payload.get("accounts").and_then(Value::as_array) {
        for item in arr {
            let Some(id) = get_str(item, "id").filter(|s| !s.trim().is_empty()) else {
                continue;
            };
            let email = get_str(item, "email").unwrap_or(id).to_string();
            let is_current = get_bool(item, "is_current")
                .unwrap_or_else(|| current_account_id.as_deref() == Some(id));
            accounts.push(AccountDescriptor {
                id: id.to_string(),
                email,
                name: get_str(item, "name").map(str::to_string),
                is_current,
                disabled: get_bool(item, "disabled").unwrap_or(false),
                last_used: get_i64(item, "last_used").unwrap_or(0),
                subscription_tier: get_str(item, "subscription_tier").map(str::to_string),
            });
        }
    }

    AccountsResponseData {
        accounts,
        current_account_id,
    }
}

pub fn parse_automation_quota_response(payload: &Value) -> AutomationQuotaResult {
    if let Err(err) = validate_automation_reply(payload) {
        return AutomationQuotaResult {
            is_ok: false,
            quota: None,
            error: Some(err),
        };
    }

    let Some(outer_data) = payload.get("data").filter(|v| v.is_object()) else {
        return AutomationQuotaResult {
            is_ok: false,
            quota: None,
            error: Some(AutomationError {
                code: "invalid_response".into(),
                message: "Missing data field".into(),
            }),
        };
    };

    let account_id = get_str(outer_data, "accountId")
        .unwrap_or("")
        .to_string();
    let Some(quota_el) = outer_data.get("quota").filter(|v| v.is_object()) else {
        return AutomationQuotaResult {
            is_ok: true,
            quota: Some(QuotaSnapshotPayload {
                account_id,
                status: "unavailable".into(),
                updated_at: None,
                is_stale: false,
                is_forbidden: false,
                models: Vec::new(),
            }),
            error: None,
        };
    };

    let quota_status = get_str(quota_el, "status")
        .unwrap_or("unavailable")
        .to_string();
    let updated_at = get_i64(quota_el, "updatedAt")
        .filter(|&v| v > 0)
        .map(|sec| format_rfc3339_utc(sec.saturating_mul(1000)));

    let mut is_stale = quota_status.eq_ignore_ascii_case("stale");
    let mut is_forbidden = false;
    let mut models = Vec::new();

    if let Some(inner_data) = quota_el.get("data").filter(|v| v.is_object()) {
        if get_bool(inner_data, "summaryStale") == Some(true) {
            is_stale = true;
        }
        if get_bool(inner_data, "forbidden") == Some(true) {
            is_forbidden = true;
        }

        if let Some(arr) = inner_data.get("models").and_then(Value::as_array) {
            for m in arr {
                let Some(name) = get_str(m, "name").filter(|s| !s.trim().is_empty()) else {
                    continue;
                };
                let reset_raw = get_str(m, "reset_time").map(|s| {
                    parse_reset_time(Some(s))
                        .map(format_rfc3339_utc)
                        .unwrap_or_else(|| s.to_string())
                });
                models.push(RawModelQuota {
                    name: name.to_string(),
                    display_name: get_str(m, "display_name").map(str::to_string),
                    percentage: get_i64(m, "percentage").unwrap_or(0) as i32,
                    reset_time: reset_raw,
                    summary_exhausted: get_bool(m, "summary_exhausted"),
                });
            }
        }
    }

    AutomationQuotaResult {
        is_ok: true,
        quota: Some(QuotaSnapshotPayload {
            account_id,
            status: quota_status,
            updated_at,
            is_stale,
            is_forbidden,
            models,
        }),
        error: None,
    }
}

pub fn parse_automation_switch_response(payload: &Value) -> AutomationSwitchResult {
    if let Err(err) = validate_automation_reply(payload) {
        return AutomationSwitchResult {
            is_ok: false,
            effect: None,
            warnings: Vec::new(),
            error: Some(err),
        };
    }

    let mut effect = None;
    let mut warnings = Vec::new();
    if let Some(data) = payload.get("data").filter(|v| v.is_object()) {
        effect = get_str(data, "effect").map(str::to_string);
        if let Some(arr) = data.get("warnings").and_then(Value::as_array) {
            for w in arr {
                if let Some(s) = w.as_str().filter(|s| !s.is_empty()) {
                    warnings.push(s.to_string());
                }
            }
        }
    }

    AutomationSwitchResult {
        is_ok: true,
        effect,
        warnings,
        error: None,
    }
}

fn validate_automation_reply(payload: &Value) -> Result<(), AutomationError> {
    if let Some(version) = get_i64(payload, "version") {
        if version as i32 != AUTOMATION_VERSION {
            return Err(AutomationError {
                code: "version_mismatch".into(),
                message: format!("Incompatible protocol version: {version}"),
            });
        }
    }

    let status = get_str(payload, "status").unwrap_or("");
    if status.eq_ignore_ascii_case("error") {
        let code = get_str(payload, "code")
            .unwrap_or("operation_failed")
            .to_string();
        let message = get_str(payload, "message")
            .unwrap_or(&code)
            .to_string();
        return Err(AutomationError { code, message });
    }

    if !status.eq_ignore_ascii_case("ok") {
        return Err(AutomationError {
            code: "invalid_response".into(),
            message: "Invalid automation response".into(),
        });
    }

    Ok(())
}

fn get_str<'a>(obj: &'a Value, key: &str) -> Option<&'a str> {
    obj.as_object()?.get(key)?.as_str()
}

fn get_bool(obj: &Value, key: &str) -> Option<bool> {
    obj.as_object()?.get(key)?.as_bool()
}

fn get_i64(obj: &Value, key: &str) -> Option<i64> {
    obj.as_object()?.get(key)?.as_i64()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn builds_and_parses_protocol_messages() {
        let get_acc = build_get_accounts_request("r1");
        assert!(get_acc.contains(r#""type":"request.get_accounts""#));
        assert!(get_acc.contains(r#""request_id":"r1""#));

        let quota_req =
            build_automation_quota_request("r2", "tok", "acc-1", true, ANTIGRAVITY_PLATFORM);
        assert!(quota_req.contains(r#""operation":"quota""#));
        assert!(quota_req.contains(r#""requestId":"r2""#));

        let switch_req =
            build_automation_switch_request("r3", "tok", "acc-2", ANTIGRAVITY_IDE_PLATFORM);
        assert!(switch_req.contains(r#""operation":"switch""#));
        assert!(switch_req.contains(r#""platform":"antigravity_ide""#));

        let ready = parse_envelope(r#"{"type":"event.ready","payload":{"version":"1.2.3"}}"#).unwrap();
        assert_eq!(ready.kind, WsEventKind::Ready);
        assert_eq!(ready.version.as_deref(), Some("1.2.3"));

        let acc_env = parse_envelope(
            r#"{"type":"response.accounts","payload":{"request_id":"r1","current_account_id":"a1","accounts":[{"id":"a1","email":"a@b.c","is_current":true}]}}"#,
        )
        .unwrap();
        assert_eq!(acc_env.kind, WsEventKind::AccountsResponse);
        let parsed_acc = parse_accounts_response(&acc_env.payload);
        assert_eq!(parsed_acc.accounts.len(), 1);
        assert_eq!(parsed_acc.current_account_id.as_deref(), Some("a1"));

        let quota_env = parse_envelope(
            r#"{"type":"response.automation","payload":{"version":1,"requestId":"r2","status":"ok","data":{"accountId":"a1","quota":{"status":"ok","updatedAt":1700000000,"data":{"models":[{"name":"gemini-5h","percentage":90,"reset_time":"2026-12-08T15:00:00Z"}]}}}}}"#,
        )
        .unwrap();
        let qr = parse_automation_quota_response(&quota_env.payload);
        assert!(qr.is_ok);
        let q = qr.quota.unwrap();
        assert_eq!(q.models.len(), 1);
        assert_eq!(q.models[0].percentage, 90);

        let switch_err = parse_envelope(
            r#"{"type":"response.automation","payload":{"version":1,"requestId":"r3","status":"error","code":"unauthorized","message":"bad token"}}"#,
        )
        .unwrap();
        let sr = parse_automation_switch_response(&switch_err.payload);
        assert!(!sr.is_ok);
        assert_eq!(sr.error.unwrap().code, "unauthorized");

        let ver_err = parse_envelope(
            r#"{"type":"response.automation","payload":{"version":99,"requestId":"r4","status":"ok"}}"#,
        )
        .unwrap();
        assert_eq!(
            parse_automation_switch_response(&ver_err.payload)
                .error
                .unwrap()
                .code,
            "version_mismatch"
        );
    }
}
