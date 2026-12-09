use std::fs;
use std::io::{BufRead, BufReader, Write};
use std::os::windows::process::CommandExt;
use std::path::{Path, PathBuf};
use std::process::{Child, ChildStdin, Command, Stdio};
use std::sync::mpsc::{self, Receiver, RecvTimeoutError};
use std::sync::{Arc, Condvar, Mutex};
use std::thread::{self, JoinHandle};
use std::time::{Duration, Instant};

use serde_json::{json, Value};

use crate::config::OverlayConfig;
use crate::discovery;
use crate::ipc::{ExternalProviderSnapshot, ExternalProviderStatus, ProviderKind, QuotaWindow};
use crate::reset_time::{format_rfc3339_utc, now_utc_ms, parse_reset_time};

const CREATE_NO_WINDOW: u32 = 0x0800_0000;
const CODEX_PROBE_TIMEOUT: Duration = Duration::from_secs(15);
const CLAUDE_AUTH_TIMEOUT: Duration = Duration::from_secs(10);
const CLAUDE_USAGE_TIMEOUT: Duration = Duration::from_secs(20);
const MISSING_BINARY_RETRY_SECS: u64 = 600;
const CLAUDE_USAGE_SETTINGS_JSON: &str =
    r#"{"env":{"CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC":""}}"#;
const CLAUDE_PROBE_SETTINGS_FILENAME: &str = "cockpit-overlay-claude-probe-settings.json";

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ExternalProvidersConfig {
    pub codex_enabled: bool,
    pub claude_enabled: bool,
    pub codex_poll_interval_secs: u64,
    pub claude_poll_interval_secs: u64,
    pub codex_cli_path: Option<String>,
    pub claude_cli_path: Option<String>,
}

impl From<&OverlayConfig> for ExternalProvidersConfig {
    fn from(cfg: &OverlayConfig) -> Self {
        Self {
            codex_enabled: cfg.codex_enabled,
            claude_enabled: cfg.claude_enabled,
            codex_poll_interval_secs: cfg.codex_poll_interval_seconds.max(30) as u64,
            claude_poll_interval_secs: cfg.claude_poll_interval_seconds.max(60) as u64,
            codex_cli_path: cfg.codex_cli_path.clone(),
            claude_cli_path: cfg.claude_cli_path.clone(),
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct DetectedCliProvider {
    pub provider: ProviderKind,
    pub display_name: String,
    pub binary_path: PathBuf,
    pub enabled: bool,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ClaudeIdentity {
    pub email: Option<String>,
    pub subscription_tier: Option<String>,
    pub auth_method: Option<String>,
    pub logged_in: bool,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum ProbeOutcome {
    Ready(ExternalProviderSnapshot),
    SignedOut(ExternalProviderSnapshot),
    Unsupported(ExternalProviderSnapshot),
    Error {
        provider: ProviderKind,
        message: String,
        is_rate_limited: bool,
    },
}

enum LineRead {
    Line(String),
    Eof,
    Timeout,
}

struct ChildLineReader {
    rx: Receiver<Option<String>>,
    join: Option<JoinHandle<()>>,
}

impl ChildLineReader {
    fn spawn(stdout: std::process::ChildStdout) -> Self {
        let (tx, rx) = mpsc::channel();
        let join = thread::spawn(move || {
            let mut reader = BufReader::new(stdout);
            let mut line = String::new();
            loop {
                line.clear();
                match reader.read_line(&mut line) {
                    Ok(0) | Err(_) => {
                        let _ = tx.send(None);
                        break;
                    }
                    Ok(_) => {
                        let trimmed = line.trim_end_matches(&['\r', '\n'][..]).to_string();
                        if tx.send(Some(trimmed)).is_err() {
                            break;
                        }
                    }
                }
            }
        });
        Self {
            rx,
            join: Some(join),
        }
    }

    fn read_line_before(&self, deadline: Instant) -> LineRead {
        let now = Instant::now();
        if now >= deadline {
            return LineRead::Timeout;
        }
        let remaining = deadline.saturating_duration_since(now);
        match self.rx.recv_timeout(remaining) {
            Ok(Some(line)) => LineRead::Line(line),
            Ok(None) | Err(RecvTimeoutError::Disconnected) => LineRead::Eof,
            Err(RecvTimeoutError::Timeout) => LineRead::Timeout,
        }
    }
}

fn cleanup_child(child: &mut Child, stdin: Option<ChildStdin>, mut reader: ChildLineReader) {
    drop(stdin);
    let _ = child.kill();
    let _ = child.wait();
    if let Some(join) = reader.join.take() {
        let _ = join.join();
    }
}

fn is_batch_script(exe_path: &Path) -> bool {
    exe_path
        .extension()
        .and_then(|e| e.to_str())
        .map(|ext| ext.eq_ignore_ascii_case("cmd") || ext.eq_ignore_ascii_case("bat"))
        .unwrap_or(false)
}

fn build_cli_command(exe_path: &Path, args: &[&str]) -> Command {
    let mut cmd = if is_batch_script(exe_path) {
        let mut c = Command::new("cmd.exe");
        c.arg("/C").arg(exe_path);
        for a in args {
            c.arg(a);
        }
        c
    } else {
        let mut c = Command::new(exe_path);
        c.args(args);
        c
    };

    cmd.creation_flags(CREATE_NO_WINDOW);
    cmd
}

fn claude_usage_args(is_batch: bool, settings_file: Option<&Path>) -> Vec<String> {
    let mut args = vec![
        "-p".to_string(),
        "--input-format".to_string(),
        "stream-json".to_string(),
        "--output-format".to_string(),
        "stream-json".to_string(),
        "--verbose".to_string(),
        "--no-session-persistence".to_string(),
        "--disable-slash-commands".to_string(),
        "--strict-mcp-config".to_string(),
        "--tools".to_string(),
        String::new(),
    ];
    if !is_batch {
        args.push("--settings".to_string());
        args.push(CLAUDE_USAGE_SETTINGS_JSON.to_string());
    } else if let Some(path) = settings_file {
        args.push("--settings".to_string());
        args.push(path.to_string_lossy().into_owned());
    } else {
        args.push("--setting-sources".to_string());
        args.push(String::new());
    }
    args
}

fn ensure_claude_probe_settings_file() -> Option<PathBuf> {
    let path = std::env::temp_dir().join(CLAUDE_PROBE_SETTINGS_FILENAME);
    if fs::read_to_string(&path).ok().as_deref() == Some(CLAUDE_USAGE_SETTINGS_JSON) {
        return Some(path);
    }
    fs::write(&path, CLAUDE_USAGE_SETTINGS_JSON).ok()?;
    Some(path)
}

fn build_claude_usage_command(exe_path: &Path) -> Command {
    let is_batch = is_batch_script(exe_path);
    let settings_file = if is_batch {
        ensure_claude_probe_settings_file()
    } else {
        None
    };
    let args = claude_usage_args(is_batch, settings_file.as_deref());
    let arg_refs: Vec<&str> = args.iter().map(String::as_str).collect();
    let mut cmd = build_cli_command(exe_path, &arg_refs);

    // Always clear any inherited env block; `--settings` overrides user settings.json.
    cmd.env_remove("CLAUDE_CODE_DISABLE_NONESSENTIAL_TRAFFIC");
    if is_batch && settings_file.is_none() {
        cmd.env("DISABLE_TELEMETRY", "1")
            .env("DISABLE_ERROR_REPORTING", "1")
            .env("DISABLE_AUTOUPDATER", "1")
            .env("CLAUDE_CODE_ENABLE_TELEMETRY", "0")
            .env("DO_NOT_TRACK", "1");
    }
    cmd
}

pub fn build_detected_cli_providers(
    antigravity_source: Option<PathBuf>,
    codex_bin: Option<PathBuf>,
    claude_bin: Option<PathBuf>,
    antigravity_enabled: bool,
    codex_enabled: bool,
    claude_enabled: bool,
) -> Vec<DetectedCliProvider> {
    let mut out = Vec::new();
    if let Some(binary_path) = antigravity_source {
        out.push(DetectedCliProvider {
            provider: ProviderKind::Antigravity,
            display_name: ProviderKind::Antigravity.display_name().to_string(),
            binary_path,
            enabled: antigravity_enabled,
        });
    }
    if let Some(binary_path) = codex_bin {
        out.push(DetectedCliProvider {
            provider: ProviderKind::Codex,
            display_name: ProviderKind::Codex.display_name().to_string(),
            binary_path,
            enabled: codex_enabled,
        });
    }
    if let Some(binary_path) = claude_bin {
        out.push(DetectedCliProvider {
            provider: ProviderKind::Claude,
            display_name: ProviderKind::Claude.display_name().to_string(),
            binary_path,
            enabled: claude_enabled,
        });
    }
    out
}

pub fn detect_installed_cli_providers(cfg: &OverlayConfig) -> Vec<DetectedCliProvider> {
    let antigravity_source = detect_antigravity_presence(cfg);
    let codex_bin = resolve_codex_binary(cfg.codex_cli_path.as_deref()).filter(|p| p.is_file());
    let claude_bin = resolve_claude_binary(cfg.claude_cli_path.as_deref()).filter(|p| p.is_file());
    build_detected_cli_providers(
        antigravity_source,
        codex_bin,
        claude_bin,
        cfg.antigravity_enabled,
        cfg.codex_enabled,
        cfg.claude_enabled,
    )
}

pub fn resolve_antigravity_binary() -> Option<PathBuf> {
    let mut fallbacks = Vec::new();
    if let Ok(local_app) = std::env::var("LOCALAPPDATA") {
        fallbacks.push(
            PathBuf::from(local_app)
                .join("agy")
                .join("bin")
                .join("agy.exe"),
        );
    }
    if let Ok(profile) = std::env::var("USERPROFILE") {
        fallbacks.push(
            PathBuf::from(profile)
                .join(".local")
                .join("bin")
                .join("agy.exe"),
        );
    }
    if let Ok(app_data) = std::env::var("APPDATA") {
        fallbacks.push(PathBuf::from(app_data).join("npm").join("agy.cmd"));
    }

    resolve_binary_in_path_or_fallbacks(&["agy.exe", "agy.cmd"], &fallbacks)
}

pub fn detect_antigravity_presence(cfg: &OverlayConfig) -> Option<PathBuf> {
    let home = discovery::user_profile_dir();
    let env_dir = std::env::var(discovery::DATA_DIR_ENV_VAR).ok();
    detect_antigravity_presence_with(
        cfg,
        home.as_deref(),
        env_dir.as_deref(),
        resolve_antigravity_binary(),
    )
}

fn detect_antigravity_presence_with(
    cfg: &OverlayConfig,
    home: Option<&Path>,
    env_dir: Option<&str>,
    agy_bin: Option<PathBuf>,
) -> Option<PathBuf> {
    if let Some(d) = discovery::discover(home, env_dir, cfg.cockpit_data_dir.as_deref()) {
        return Some(d.server_json_path);
    }
    if let Some(bin) = agy_bin.filter(|p| p.is_file()) {
        return Some(bin);
    }
    for dir_opt in [
        &cfg.cockpit_data_dir,
        &cfg.antigravity_data_dir,
        &cfg.antigravity_cli_data_dir,
    ] {
        if let Some(raw) = dir_opt.as_deref().map(str::trim).filter(|s| !s.is_empty()) {
            let p = PathBuf::from(raw);
            if p.is_dir() {
                return Some(p);
            }
        }
    }
    if let Some(h) = home {
        let candidates = [
            h.join(".cockpit_tools"),
            h.join(".antigravity_cockpit"),
            h.join(".gemini").join("antigravity"),
            h.join(".gemini").join("antigravity-cli"),
        ];
        for p in candidates {
            if p.is_dir() {
                return Some(p);
            }
        }
    }
    None
}

pub fn resolve_codex_binary(override_path: Option<&str>) -> Option<PathBuf> {
    if let Some(custom) = override_path.map(str::trim).filter(|s| !s.is_empty()) {
        return Some(PathBuf::from(custom));
    }

    let mut fallbacks = Vec::new();
    if let Ok(local_app) = std::env::var("LOCALAPPDATA") {
        fallbacks.push(
            PathBuf::from(local_app)
                .join("Programs")
                .join("OpenAI")
                .join("Codex")
                .join("bin")
                .join("codex.exe"),
        );
    }
    if let Ok(app_data) = std::env::var("APPDATA") {
        fallbacks.push(PathBuf::from(app_data).join("npm").join("codex.cmd"));
    }
    if let Ok(profile) = std::env::var("USERPROFILE") {
        fallbacks.push(
            PathBuf::from(profile)
                .join(".local")
                .join("bin")
                .join("codex.exe"),
        );
    }

    resolve_binary_in_path_or_fallbacks(&["codex.exe", "codex.cmd"], &fallbacks)
}

pub fn resolve_claude_binary(override_path: Option<&str>) -> Option<PathBuf> {
    if let Some(custom) = override_path.map(str::trim).filter(|s| !s.is_empty()) {
        return Some(PathBuf::from(custom));
    }

    let mut fallbacks = Vec::new();
    if let Ok(profile) = std::env::var("USERPROFILE") {
        fallbacks.push(
            PathBuf::from(profile)
                .join(".local")
                .join("bin")
                .join("claude.exe"),
        );
    }
    if let Ok(local_app) = std::env::var("LOCALAPPDATA") {
        fallbacks.push(
            PathBuf::from(local_app)
                .join("Programs")
                .join("claude")
                .join("claude.exe"),
        );
    }
    if let Ok(app_data) = std::env::var("APPDATA") {
        fallbacks.push(PathBuf::from(app_data).join("npm").join("claude.cmd"));
    }

    resolve_binary_in_path_or_fallbacks(&["claude.exe", "claude.cmd"], &fallbacks)
}

fn resolve_binary_in_path_or_fallbacks(
    candidates: &[&str],
    fallbacks: &[PathBuf],
) -> Option<PathBuf> {
    if let Some(path_var) = std::env::var_os("PATH") {
        for dir in std::env::split_paths(&path_var) {
            if dir.as_os_str().is_empty() {
                continue;
            }
            for name in candidates {
                let candidate = dir.join(name);
                if candidate.is_file() {
                    return Some(candidate);
                }
            }
        }
    }

    for fb in fallbacks {
        if fb.is_file() {
            return Some(fb.clone());
        }
    }

    None
}

fn write_json_line(stdin: &mut ChildStdin, payload: &Value) -> std::io::Result<()> {
    let line = payload.to_string();
    stdin.write_all(line.as_bytes())?;
    stdin.write_all(b"\n")?;
    stdin.flush()
}

pub fn probe_codex(exe_path: &Path, app_version: &str) -> ProbeOutcome {
    let mut cmd = build_cli_command(exe_path, &["app-server"]);
    cmd.stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::null());

    let mut child = match cmd.spawn() {
        Ok(c) => c,
        Err(e) => {
            return ProbeOutcome::Error {
                provider: ProviderKind::Codex,
                message: format!("Failed to start codex: {e}"),
                is_rate_limited: false,
            };
        }
    };

    let Some(mut stdin) = child.stdin.take() else {
        let _ = child.kill();
        let _ = child.wait();
        return ProbeOutcome::Error {
            provider: ProviderKind::Codex,
            message: "Codex stdin pipe unavailable".to_string(),
            is_rate_limited: false,
        };
    };
    let Some(stdout) = child.stdout.take() else {
        drop(stdin);
        let _ = child.kill();
        let _ = child.wait();
        return ProbeOutcome::Error {
            provider: ProviderKind::Codex,
            message: "Codex stdout pipe unavailable".to_string(),
            is_rate_limited: false,
        };
    };

    let reader = ChildLineReader::spawn(stdout);
    let deadline = Instant::now() + CODEX_PROBE_TIMEOUT;

    let init_req = json!({
        "id": 1,
        "method": "initialize",
        "params": {
            "clientInfo": {
                "name": "cockpit-overlay",
                "title": "CockpitOverlay",
                "version": app_version,
            }
        }
    });
    if let Err(e) = write_json_line(&mut stdin, &init_req) {
        cleanup_child(&mut child, Some(stdin), reader);
        return ProbeOutcome::Error {
            provider: ProviderKind::Codex,
            message: format!("Codex handshake write failed: {e}"),
            is_rate_limited: false,
        };
    }

    let mut init_ok = false;
    loop {
        match reader.read_line_before(deadline) {
            LineRead::Line(line) => {
                let Ok(val) = serde_json::from_str::<Value>(&line) else {
                    continue;
                };
                if val.get("id").and_then(Value::as_i64) == Some(1) {
                    if let Some(err) = val.get("error") {
                        let msg = extract_jsonrpc_error(err, "Codex initialize failed");
                        cleanup_child(&mut child, Some(stdin), reader);
                        return ProbeOutcome::Error {
                            provider: ProviderKind::Codex,
                            message: msg,
                            is_rate_limited: false,
                        };
                    }
                    init_ok = true;
                    break;
                }
            }
            LineRead::Eof => break,
            LineRead::Timeout => {
                cleanup_child(&mut child, Some(stdin), reader);
                return ProbeOutcome::Error {
                    provider: ProviderKind::Codex,
                    message: "Timed out waiting for codex app-server".to_string(),
                    is_rate_limited: false,
                };
            }
        }
    }

    if !init_ok {
        cleanup_child(&mut child, Some(stdin), reader);
        return ProbeOutcome::Error {
            provider: ProviderKind::Codex,
            message: "Codex app-server closed before initialize".to_string(),
            is_rate_limited: false,
        };
    }

    let initialized_notif = json!({ "method": "initialized" });
    let acc_req = json!({ "id": 2, "method": "account/read", "params": {} });
    let limits_req = json!({ "id": 3, "method": "account/rateLimits/read", "params": {} });

    if let Err(e) = write_json_line(&mut stdin, &initialized_notif)
        .and_then(|_| write_json_line(&mut stdin, &acc_req))
        .and_then(|_| write_json_line(&mut stdin, &limits_req))
    {
        cleanup_child(&mut child, Some(stdin), reader);
        return ProbeOutcome::Error {
            provider: ProviderKind::Codex,
            message: format!("Codex request write failed: {e}"),
            is_rate_limited: false,
        };
    }

    let mut account_resp: Option<Value> = None;
    let mut limits_resp: Option<Value> = None;

    while account_resp.is_none() || limits_resp.is_none() {
        match reader.read_line_before(deadline) {
            LineRead::Line(line) => {
                let Ok(val) = serde_json::from_str::<Value>(&line) else {
                    continue;
                };
                match val.get("id").and_then(Value::as_i64) {
                    Some(2) => account_resp = Some(val),
                    Some(3) => limits_resp = Some(val),
                    _ => {}
                }
            }
            LineRead::Eof | LineRead::Timeout => break,
        }
    }

    cleanup_child(&mut child, Some(stdin), reader);
    let synced_at = format_rfc3339_utc(now_utc_ms());
    parse_codex_responses(account_resp.as_ref(), limits_resp.as_ref(), &synced_at)
}

pub fn parse_codex_responses(
    account_resp: Option<&Value>,
    limits_resp: Option<&Value>,
    synced_at: &str,
) -> ProbeOutcome {
    let mut email: Option<String> = None;
    let mut plan_type: Option<String> = None;
    let mut is_api_key = false;

    if let Some(acc_val) = account_resp {
        if let Some(err) = acc_val.get("error") {
            let msg = extract_jsonrpc_error(err, "Codex account read failed");
            if is_auth_error(&msg) {
                return ProbeOutcome::SignedOut(ExternalProviderSnapshot::empty(
                    ProviderKind::Codex,
                    ExternalProviderStatus::SignedOut,
                    Some("Sign in with codex login".to_string()),
                ));
            }
        } else if let Some(res) = acc_val.get("result") {
            match res.get("account") {
                Some(Value::Null) | None => {
                    if res.get("requiresOpenaiAuth").and_then(Value::as_bool) == Some(true) {
                        return ProbeOutcome::SignedOut(ExternalProviderSnapshot::empty(
                            ProviderKind::Codex,
                            ExternalProviderStatus::SignedOut,
                            Some("Sign in with codex login".to_string()),
                        ));
                    }
                }
                Some(acc_obj) if acc_obj.is_object() => {
                    let acc_type = acc_obj.get("type").and_then(Value::as_str);
                    if acc_type == Some("chatgpt") {
                        email = non_empty_str(acc_obj.get("email"));
                        plan_type = non_empty_str(acc_obj.get("planType"));
                    } else if matches!(acc_type, Some("apiKey" | "amazonBedrock" | "gcp")) {
                        is_api_key = true;
                    }
                }
                _ => {}
            }
        }
    }

    let Some(lim_val) = limits_resp else {
        if is_api_key {
            return ProbeOutcome::Unsupported(ExternalProviderSnapshot::empty(
                ProviderKind::Codex,
                ExternalProviderStatus::Unsupported,
                Some("API key billing (no plan limits)".to_string()),
            ));
        }
        return ProbeOutcome::Error {
            provider: ProviderKind::Codex,
            message: "Timed out reading Codex rate limits".to_string(),
            is_rate_limited: false,
        };
    };

    if let Some(err) = lim_val.get("error") {
        let msg = extract_jsonrpc_error(err, "Codex rate limits request failed");
        if is_auth_error(&msg) {
            return ProbeOutcome::SignedOut(ExternalProviderSnapshot::empty(
                ProviderKind::Codex,
                ExternalProviderStatus::SignedOut,
                Some("Sign in with codex login".to_string()),
            ));
        }
        if is_api_key {
            return ProbeOutcome::Unsupported(ExternalProviderSnapshot::empty(
                ProviderKind::Codex,
                ExternalProviderStatus::Unsupported,
                Some("API key billing (no plan limits)".to_string()),
            ));
        }
        let rate_limited = is_rate_limit_message(&msg);
        return ProbeOutcome::Error {
            provider: ProviderKind::Codex,
            message: msg,
            is_rate_limited: rate_limited,
        };
    }

    let Some(res) = lim_val.get("result").filter(|v| v.is_object()) else {
        if is_api_key {
            return ProbeOutcome::Unsupported(ExternalProviderSnapshot::empty(
                ProviderKind::Codex,
                ExternalProviderStatus::Unsupported,
                Some("API key billing (no plan limits)".to_string()),
            ));
        }
        return ProbeOutcome::Error {
            provider: ProviderKind::Codex,
            message: "Codex rate limits unavailable".to_string(),
            is_rate_limited: false,
        };
    };

    let ordinary_allowed = res.get("ordinaryUsageAllowed").and_then(Value::as_bool);
    let reset_credits_available = res
        .get("rateLimitResetCredits")
        .and_then(|c| c.get("availableCount"))
        .and_then(Value::as_i64)
        .filter(|&n| n > 0);

    let primary_snap = res.get("rateLimits").filter(|v| v.is_object());
    if plan_type.is_none() {
        plan_type = primary_snap.and_then(|s| non_empty_str(s.get("planType")));
    }

    let mut five_hour: Option<QuotaWindow> = None;
    let mut weekly: Option<QuotaWindow> = None;
    let mut extra_windows: Vec<QuotaWindow> = Vec::new();

    if let Some(snap) = primary_snap {
        assign_codex_snapshot_windows(
            snap,
            "codex",
            ordinary_allowed,
            &mut five_hour,
            &mut weekly,
            &mut extra_windows,
        );
    }

    if let Some(by_id) = res.get("rateLimitsByLimitId").and_then(Value::as_object) {
        let primary_limit_id = primary_snap
            .and_then(|s| non_empty_str(s.get("limitId")))
            .unwrap_or_else(|| "codex".to_string());

        let mut extra_keys: Vec<&String> = by_id
            .keys()
            .filter(|k| {
                !k.eq_ignore_ascii_case("codex") && !k.eq_ignore_ascii_case(&primary_limit_id)
            })
            .collect();
        extra_keys.sort();

        for key in extra_keys {
            if extra_windows.len() >= 2 {
                break;
            }
            let Some(bucket) = by_id.get(key).filter(|v| v.is_object()) else {
                continue;
            };
            let bucket_label = non_empty_str(bucket.get("limitName"))
                .map(|s| shorten_limit_label(&s))
                .unwrap_or_else(|| shorten_limit_label(key));

            for slot in ["primary", "secondary"] {
                if extra_windows.len() >= 2 {
                    break;
                }
                if let Some(win_obj) = bucket.get(slot).filter(|v| v.is_object()) {
                    if let Some((mut qw, mins)) =
                        parse_codex_window(win_obj, key, slot, ordinary_allowed)
                    {
                        let dur_tag = mins
                            .map(format_codex_duration_label)
                            .unwrap_or_else(|| {
                                if slot == "secondary" {
                                    "W".to_string()
                                } else {
                                    "5h".to_string()
                                }
                            });
                        qw.label = if bucket_label.is_empty() {
                            dur_tag
                        } else {
                            format!("{bucket_label} {dur_tag}")
                        };
                        extra_windows.push(qw);
                    }
                }
            }
        }
    }

    if five_hour.is_none() && weekly.is_none() && extra_windows.is_empty() {
        if is_api_key {
            return ProbeOutcome::Unsupported(ExternalProviderSnapshot::empty(
                ProviderKind::Codex,
                ExternalProviderStatus::Unsupported,
                Some("API key billing (no plan limits)".to_string()),
            ));
        }
        return ProbeOutcome::Error {
            provider: ProviderKind::Codex,
            message: "Codex rate limits unavailable".to_string(),
            is_rate_limited: false,
        };
    }

    let mut snap = ExternalProviderSnapshot::empty(
        ProviderKind::Codex,
        ExternalProviderStatus::Ready,
        None,
    );
    snap.email = email;
    snap.subscription_tier = plan_type;
    snap.five_hour = five_hour;
    snap.weekly = weekly;
    snap.extra_windows = extra_windows;
    snap.reset_credits_available = reset_credits_available;
    snap.last_synced_at = Some(synced_at.to_string());
    ProbeOutcome::Ready(snap)
}

fn assign_codex_snapshot_windows(
    snap: &Value,
    id_prefix: &str,
    ordinary_allowed: Option<bool>,
    five_hour: &mut Option<QuotaWindow>,
    weekly: &mut Option<QuotaWindow>,
    extra_windows: &mut Vec<QuotaWindow>,
) {
    for (slot_key, fallback_lbl) in [("primary", "5h"), ("secondary", "Week")] {
        let Some(win_obj) = snap.get(slot_key).filter(|v| v.is_object()) else {
            continue;
        };
        let Some((qw, mins)) =
            parse_codex_window(win_obj, id_prefix, fallback_lbl, ordinary_allowed)
        else {
            continue;
        };
        let is_weekly = mins
            .map(|m| m >= 1440)
            .unwrap_or(slot_key == "secondary");

        if is_weekly {
            if weekly.is_none() {
                *weekly = Some(qw);
            } else if five_hour.is_none() {
                *five_hour = Some(qw);
            } else {
                extra_windows.push(qw);
            }
        } else if five_hour.is_none() {
            *five_hour = Some(qw);
        } else if weekly.is_none() {
            *weekly = Some(qw);
        } else {
            extra_windows.push(qw);
        }
    }
}

fn parse_codex_window(
    win: &Value,
    id_prefix: &str,
    default_label: &str,
    ordinary_allowed: Option<bool>,
) -> Option<(QuotaWindow, Option<i64>)> {
    let used = win.get("usedPercent").and_then(Value::as_f64)?;
    let remaining = (100 - used.round() as i32).clamp(0, 100);
    let mins = win
        .get("windowDurationMins")
        .and_then(Value::as_i64)
        .filter(|&m| m > 0);
    let label = mins
        .map(format_codex_duration_label)
        .unwrap_or_else(|| default_label.to_string());
    let reset_at = win
        .get("resetsAt")
        .and_then(Value::as_i64)
        .filter(|&s| s > 0)
        .map(|secs| format_rfc3339_utc(secs.saturating_mul(1000)));
    let is_exhausted = remaining == 0 || ordinary_allowed == Some(false);
    let id = format!("{id_prefix}-{}", label.to_ascii_lowercase());

    Some((
        QuotaWindow {
            id,
            label,
            percentage: remaining,
            reset_at,
            is_exhausted,
        },
        mins,
    ))
}

fn format_codex_duration_label(mins: i64) -> String {
    if mins == 300 {
        "5h".to_string()
    } else if mins == 10080 {
        "Week".to_string()
    } else if mins % 1440 == 0 {
        format!("{}d", mins / 1440)
    } else if mins % 60 == 0 {
        format!("{}h", mins / 60)
    } else {
        format!("{mins}m")
    }
}

fn shorten_limit_label(raw: &str) -> String {
    let trimmed = raw.trim();
    if trimmed.is_empty() {
        return String::new();
    }
    if let Some(last) = trimmed.rsplit('-').next().filter(|s| !s.is_empty()) {
        if last.chars().count() <= 8 {
            return last.to_string();
        }
    }
    trimmed.chars().take(8).collect()
}

pub fn probe_claude_auth_status(exe_path: &Path) -> Result<Option<ClaudeIdentity>, String> {
    let mut cmd = build_cli_command(exe_path, &["auth", "status"]);
    cmd.stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::null());

    let mut child = cmd
        .spawn()
        .map_err(|e| format!("Failed to start claude auth status: {e}"))?;

    let Some(stdout) = child.stdout.take() else {
        let _ = child.kill();
        let _ = child.wait();
        return Err("Claude auth status stdout pipe unavailable".to_string());
    };

    let reader = ChildLineReader::spawn(stdout);
    let deadline = Instant::now() + CLAUDE_AUTH_TIMEOUT;
    let mut output = String::new();

    loop {
        match reader.read_line_before(deadline) {
            LineRead::Line(line) => {
                if !output.is_empty() {
                    output.push('\n');
                }
                output.push_str(&line);
            }
            LineRead::Eof => break,
            LineRead::Timeout => {
                cleanup_child(&mut child, None, reader);
                return Err("Timed out checking claude auth status".to_string());
            }
        }
    }

    cleanup_child(&mut child, None, reader);
    Ok(parse_claude_auth_status(&output))
}

pub fn parse_claude_auth_status(raw: &str) -> Option<ClaudeIdentity> {
    let trimmed = raw.trim();
    if trimmed.is_empty() {
        return None;
    }
    let v: Value = serde_json::from_str(trimmed).ok()?;
    let logged_in = v.get("loggedIn").and_then(Value::as_bool).unwrap_or(false);
    let email = non_empty_str(v.get("email"));
    let subscription_tier =
        non_empty_str(v.get("subscriptionType")).or_else(|| non_empty_str(v.get("planTier")));
    let auth_method = non_empty_str(v.get("authMethod"));

    Some(ClaudeIdentity {
        email,
        subscription_tier,
        auth_method,
        logged_in,
    })
}

pub fn probe_claude(exe_path: &Path, cached_identity: &mut Option<ClaudeIdentity>) -> ProbeOutcome {
    if cached_identity.is_none() {
        match probe_claude_auth_status(exe_path) {
            Ok(Some(id)) => *cached_identity = Some(id),
            Ok(None) => {}
            Err(err) => {
                return ProbeOutcome::Error {
                    provider: ProviderKind::Claude,
                    message: err,
                    is_rate_limited: false,
                };
            }
        }
    }

    if let Some(ref id) = cached_identity {
        if !id.logged_in {
            return ProbeOutcome::SignedOut(ExternalProviderSnapshot::empty(
                ProviderKind::Claude,
                ExternalProviderStatus::SignedOut,
                Some("Sign in with claude auth login".to_string()),
            ));
        }
        if matches!(
            id.auth_method.as_deref(),
            Some("api_key" | "api_key_helper")
        ) {
            return ProbeOutcome::Unsupported(ExternalProviderSnapshot::empty(
                ProviderKind::Claude,
                ExternalProviderStatus::Unsupported,
                Some("API key billing (no plan limits)".to_string()),
            ));
        }
    }

    let mut cmd = build_claude_usage_command(exe_path);
    cmd.stdin(Stdio::piped())
        .stdout(Stdio::piped())
        .stderr(Stdio::null());

    let mut child = match cmd.spawn() {
        Ok(c) => c,
        Err(e) => {
            return ProbeOutcome::Error {
                provider: ProviderKind::Claude,
                message: format!("Failed to start claude: {e}"),
                is_rate_limited: false,
            };
        }
    };

    let Some(mut stdin) = child.stdin.take() else {
        let _ = child.kill();
        let _ = child.wait();
        return ProbeOutcome::Error {
            provider: ProviderKind::Claude,
            message: "Claude stdin pipe unavailable".to_string(),
            is_rate_limited: false,
        };
    };
    let Some(stdout) = child.stdout.take() else {
        drop(stdin);
        let _ = child.kill();
        let _ = child.wait();
        return ProbeOutcome::Error {
            provider: ProviderKind::Claude,
            message: "Claude stdout pipe unavailable".to_string(),
            is_rate_limited: false,
        };
    };

    let reader = ChildLineReader::spawn(stdout);
    let deadline = Instant::now() + CLAUDE_USAGE_TIMEOUT;

    let init_req = json!({
        "type": "control_request",
        "request_id": "req-init",
        "request": { "subtype": "initialize" }
    });
    if let Err(e) = write_json_line(&mut stdin, &init_req) {
        cleanup_child(&mut child, Some(stdin), reader);
        return ProbeOutcome::Error {
            provider: ProviderKind::Claude,
            message: format!("Claude initialize write failed: {e}"),
            is_rate_limited: false,
        };
    }

    let mut usage_sent = false;
    let mut usage_msg: Option<Value> = None;

    loop {
        match reader.read_line_before(deadline) {
            LineRead::Line(line) => {
                let Ok(val) = serde_json::from_str::<Value>(&line) else {
                    continue;
                };
                if val.get("type").and_then(Value::as_str) != Some("control_response") {
                    continue;
                }
                let Some(resp) = val.get("response").filter(|v| v.is_object()) else {
                    continue;
                };
                let req_id = resp.get("request_id").and_then(Value::as_str);

                if !usage_sent && req_id == Some("req-init") {
                    if resp.get("subtype").and_then(Value::as_str) != Some("success") {
                        let msg = extract_claude_control_error(resp, "Claude initialize failed");
                        cleanup_child(&mut child, Some(stdin), reader);
                        return ProbeOutcome::Error {
                            provider: ProviderKind::Claude,
                            message: msg,
                            is_rate_limited: false,
                        };
                    }
                    let usage_req = json!({
                        "type": "control_request",
                        "request_id": "req-usage",
                        "request": {
                            "subtype": "get_usage",
                            "skip_behaviors": true
                        }
                    });
                    if let Err(e) = write_json_line(&mut stdin, &usage_req) {
                        cleanup_child(&mut child, Some(stdin), reader);
                        return ProbeOutcome::Error {
                            provider: ProviderKind::Claude,
                            message: format!("Claude get_usage write failed: {e}"),
                            is_rate_limited: false,
                        };
                    }
                    usage_sent = true;
                } else if req_id == Some("req-usage") {
                    usage_msg = Some(val);
                    break;
                }
            }
            LineRead::Eof => break,
            LineRead::Timeout => {
                cleanup_child(&mut child, Some(stdin), reader);
                return ProbeOutcome::Error {
                    provider: ProviderKind::Claude,
                    message: "Timed out reading Claude rate limits".to_string(),
                    is_rate_limited: false,
                };
            }
        }
    }

    cleanup_child(&mut child, Some(stdin), reader);

    let Some(msg) = usage_msg else {
        return ProbeOutcome::Error {
            provider: ProviderKind::Claude,
            message: "Claude CLI closed without returning usage".to_string(),
            is_rate_limited: false,
        };
    };

    let synced_at = format_rfc3339_utc(now_utc_ms());
    parse_claude_usage_response(&msg, cached_identity.as_ref(), &synced_at)
}

pub fn parse_claude_usage_response(
    msg: &Value,
    identity: Option<&ClaudeIdentity>,
    synced_at: &str,
) -> ProbeOutcome {
    let Some(resp) = msg.get("response").filter(|v| v.is_object()) else {
        return ProbeOutcome::Error {
            provider: ProviderKind::Claude,
            message: "Invalid Claude control_response payload".to_string(),
            is_rate_limited: false,
        };
    };

    if resp.get("subtype").and_then(Value::as_str) != Some("success") {
        let err_msg = extract_claude_control_error(resp, "Claude usage request failed");
        if is_auth_error(&err_msg) {
            return ProbeOutcome::SignedOut(ExternalProviderSnapshot::empty(
                ProviderKind::Claude,
                ExternalProviderStatus::SignedOut,
                Some("Sign in with claude auth login".to_string()),
            ));
        }
        let rate_limited = is_rate_limit_message(&err_msg);
        return ProbeOutcome::Error {
            provider: ProviderKind::Claude,
            message: err_msg,
            is_rate_limited: rate_limited,
        };
    }

    let Some(body) = resp.get("response").filter(|v| v.is_object()) else {
        return ProbeOutcome::Error {
            provider: ProviderKind::Claude,
            message: "Claude rate limits unavailable".to_string(),
            is_rate_limited: false,
        };
    };

    let subscription_tier = non_empty_str(body.get("subscription_type"))
        .or_else(|| identity.and_then(|i| i.subscription_tier.clone()));
    let email = identity.and_then(|i| i.email.clone());

    if body.get("rate_limits_available").and_then(Value::as_bool) == Some(false) {
        let mut snap = ExternalProviderSnapshot::empty(
            ProviderKind::Claude,
            ExternalProviderStatus::Unsupported,
            Some("No subscription limits available".to_string()),
        );
        snap.email = email;
        snap.subscription_tier = subscription_tier;
        return ProbeOutcome::Unsupported(snap);
    }

    let Some(rl) = body.get("rate_limits").filter(|v| v.is_object()) else {
        return ProbeOutcome::Error {
            provider: ProviderKind::Claude,
            message: "Claude rate limits unavailable".to_string(),
            is_rate_limited: false,
        };
    };

    let mut five_hour = rl
        .get("five_hour")
        .and_then(|v| parse_claude_window(v, "claude-5h", "5h"));
    let mut weekly = rl
        .get("seven_day")
        .and_then(|v| parse_claude_window(v, "claude-weekly", "Week"));

    if let Some(limits_arr) = rl.get("limits").and_then(Value::as_array) {
        if five_hour.is_none() {
            five_hour = limits_arr
                .iter()
                .find(|item| {
                    matches!(item.get("kind").and_then(Value::as_str), Some("session"))
                        || matches!(item.get("group").and_then(Value::as_str), Some("session"))
                })
                .and_then(|v| parse_claude_window(v, "claude-5h", "5h"));
        }
        if weekly.is_none() {
            weekly = limits_arr
                .iter()
                .find(|item| {
                    matches!(item.get("kind").and_then(Value::as_str), Some("weekly_all"))
                        || matches!(item.get("group").and_then(Value::as_str), Some("weekly"))
                })
                .and_then(|v| parse_claude_window(v, "claude-weekly", "Week"));
        }
    }

    let mut extra_windows = Vec::new();
    if let Some(sonnet) = rl
        .get("seven_day_sonnet")
        .and_then(|v| parse_claude_window(v, "claude-sonnet", "Sonnet"))
    {
        extra_windows.push(sonnet);
    }
    if let Some(opus) = rl
        .get("seven_day_opus")
        .and_then(|v| parse_claude_window(v, "claude-opus", "Opus"))
    {
        extra_windows.push(opus);
    }

    if five_hour.is_none() && weekly.is_none() && extra_windows.is_empty() {
        return ProbeOutcome::Error {
            provider: ProviderKind::Claude,
            message: "Claude rate limits unavailable".to_string(),
            is_rate_limited: false,
        };
    }

    let mut snap = ExternalProviderSnapshot::empty(
        ProviderKind::Claude,
        ExternalProviderStatus::Ready,
        None,
    );
    snap.email = email;
    snap.subscription_tier = subscription_tier;
    snap.five_hour = five_hour;
    snap.weekly = weekly;
    snap.extra_windows = extra_windows;
    snap.last_synced_at = Some(synced_at.to_string());
    ProbeOutcome::Ready(snap)
}

fn parse_claude_window(obj: &Value, id: &str, label: &str) -> Option<QuotaWindow> {
    if !obj.is_object() {
        return None;
    }

    let used = obj
        .get("utilization_precise")
        .and_then(Value::as_f64)
        .or_else(|| obj.get("utilization").and_then(Value::as_f64))
        .or_else(|| obj.get("percent_precise").and_then(Value::as_f64))
        .or_else(|| obj.get("percent").and_then(Value::as_f64))?;

    let remaining = (100 - used.round() as i32).clamp(0, 100);
    let reset_at = obj
        .get("resets_at")
        .and_then(Value::as_str)
        .and_then(|s| parse_reset_time(Some(s)))
        .map(format_rfc3339_utc);
    let locked = obj
        .get("locked_reason")
        .and_then(Value::as_str)
        .map(|s| !s.trim().is_empty())
        .unwrap_or(false);
    let is_exhausted = remaining == 0 || locked;

    Some(QuotaWindow {
        id: id.to_string(),
        label: label.to_string(),
        percentage: remaining,
        reset_at,
        is_exhausted,
    })
}

pub fn apply_probe_outcome(
    prev_good: &mut Option<ExternalProviderSnapshot>,
    outcome: ProbeOutcome,
    base_interval_secs: u64,
    consecutive_errors: &mut u32,
) -> (ExternalProviderSnapshot, Duration) {
    match outcome {
        ProbeOutcome::Ready(mut snap) => {
            *consecutive_errors = 0;
            snap.is_stale = false;
            snap.is_refreshing = false;
            *prev_good = Some(snap.clone());
            (snap, Duration::from_secs(base_interval_secs))
        }
        ProbeOutcome::SignedOut(mut snap) | ProbeOutcome::Unsupported(mut snap) => {
            *prev_good = None;
            *consecutive_errors = 0;
            snap.is_stale = false;
            snap.is_refreshing = false;
            (snap, Duration::from_secs(base_interval_secs))
        }
        ProbeOutcome::Error {
            provider,
            message,
            is_rate_limited,
        } => {
            *consecutive_errors = consecutive_errors.saturating_add(1);
            let emitted = if let Some(mut cached) = prev_good.clone() {
                cached.is_stale = true;
                cached.is_refreshing = false;
                cached.status_message = Some(message);
                cached
            } else {
                ExternalProviderSnapshot::empty(
                    provider,
                    ExternalProviderStatus::Error,
                    Some(message),
                )
            };

            let delay_secs = if is_rate_limited {
                let mult = 1u64 << (*consecutive_errors).min(2);
                base_interval_secs.saturating_mul(mult).min(1800)
            } else {
                base_interval_secs.saturating_mul(2).min(900)
            };
            (emitted, Duration::from_secs(delay_secs.max(30)))
        }
    }
}

pub fn probe_all_once(
    cfg: &ExternalProvidersConfig,
    app_version: &str,
) -> Vec<ExternalProviderSnapshot> {
    thread::scope(|scope| {
        let codex_handle = scope.spawn(|| probe_codex_once(cfg, app_version));
        let claude_handle = scope.spawn(|| probe_claude_once(cfg));
        vec![
            codex_handle.join().unwrap_or_else(|_| {
                ExternalProviderSnapshot::empty(
                    ProviderKind::Codex,
                    ExternalProviderStatus::Error,
                    Some("Codex probe panicked".to_string()),
                )
            }),
            claude_handle.join().unwrap_or_else(|_| {
                ExternalProviderSnapshot::empty(
                    ProviderKind::Claude,
                    ExternalProviderStatus::Error,
                    Some("Claude probe panicked".to_string()),
                )
            }),
        ]
    })
}

fn probe_codex_once(cfg: &ExternalProvidersConfig, app_version: &str) -> ExternalProviderSnapshot {
    if !cfg.codex_enabled {
        return ExternalProviderSnapshot::empty(
            ProviderKind::Codex,
            ExternalProviderStatus::Disabled,
            None,
        );
    }
    let Some(bin) = resolve_codex_binary(cfg.codex_cli_path.as_deref()) else {
        return ExternalProviderSnapshot::empty(
            ProviderKind::Codex,
            ExternalProviderStatus::NotInstalled,
            Some("Codex CLI not found".to_string()),
        );
    };
    let mut prev = None;
    let mut errs = 0;
    let outcome = probe_codex(&bin, app_version);
    apply_probe_outcome(&mut prev, outcome, cfg.codex_poll_interval_secs, &mut errs).0
}

fn probe_claude_once(cfg: &ExternalProvidersConfig) -> ExternalProviderSnapshot {
    if !cfg.claude_enabled {
        return ExternalProviderSnapshot::empty(
            ProviderKind::Claude,
            ExternalProviderStatus::Disabled,
            None,
        );
    }
    let Some(bin) = resolve_claude_binary(cfg.claude_cli_path.as_deref()) else {
        return ExternalProviderSnapshot::empty(
            ProviderKind::Claude,
            ExternalProviderStatus::NotInstalled,
            Some("Claude CLI not found".to_string()),
        );
    };
    let mut id_cache = None;
    let mut prev = None;
    let mut errs = 0;
    let outcome = probe_claude(&bin, &mut id_cache);
    apply_probe_outcome(&mut prev, outcome, cfg.claude_poll_interval_secs, &mut errs).0
}

struct WorkerControl {
    enabled: bool,
    interval_secs: u64,
    cli_path: Option<String>,
    refresh_requested: bool,
    config_changed: bool,
    shutdown: bool,
}

pub struct ExternalProvidersHandle {
    codex_ctrl: Arc<(Mutex<WorkerControl>, Condvar)>,
    claude_ctrl: Arc<(Mutex<WorkerControl>, Condvar)>,
    codex_join: Option<JoinHandle<()>>,
    claude_join: Option<JoinHandle<()>>,
}

impl ExternalProvidersHandle {
    pub fn start(
        cfg: ExternalProvidersConfig,
        app_version: String,
        on_update: Box<dyn FnMut(ExternalProviderSnapshot) + Send>,
    ) -> Self {
        let emitter = Arc::new(Mutex::new(on_update));

        let codex_ctrl = Arc::new((
            Mutex::new(WorkerControl {
                enabled: cfg.codex_enabled,
                interval_secs: cfg.codex_poll_interval_secs,
                cli_path: cfg.codex_cli_path,
                refresh_requested: false,
                config_changed: false,
                shutdown: false,
            }),
            Condvar::new(),
        ));
        let claude_ctrl = Arc::new((
            Mutex::new(WorkerControl {
                enabled: cfg.claude_enabled,
                interval_secs: cfg.claude_poll_interval_secs,
                cli_path: cfg.claude_cli_path,
                refresh_requested: false,
                config_changed: false,
                shutdown: false,
            }),
            Condvar::new(),
        ));

        let codex_join = {
            let ctrl = Arc::clone(&codex_ctrl);
            let em = Arc::clone(&emitter);
            thread::Builder::new()
                .name("codex-quota-monitor".into())
                .spawn(move || run_worker(ProviderKind::Codex, ctrl, app_version, em))
                .expect("spawn codex monitor thread")
        };

        let claude_join = {
            let ctrl = Arc::clone(&claude_ctrl);
            let em = Arc::clone(&emitter);
            thread::Builder::new()
                .name("claude-quota-monitor".into())
                .spawn(move || run_worker(ProviderKind::Claude, ctrl, String::new(), em))
                .expect("spawn claude monitor thread")
        };

        Self {
            codex_ctrl,
            claude_ctrl,
            codex_join: Some(codex_join),
            claude_join: Some(claude_join),
        }
    }

    pub fn refresh_all(&self) {
        wake_worker(&self.codex_ctrl, |s| s.refresh_requested = true);
        wake_worker(&self.claude_ctrl, |s| s.refresh_requested = true);
    }

    pub fn update_config(&self, cfg: ExternalProvidersConfig) {
        wake_worker_if_config_changed(
            &self.codex_ctrl,
            cfg.codex_enabled,
            cfg.codex_poll_interval_secs,
            cfg.codex_cli_path,
        );
        wake_worker_if_config_changed(
            &self.claude_ctrl,
            cfg.claude_enabled,
            cfg.claude_poll_interval_secs,
            cfg.claude_cli_path,
        );
    }

    pub fn shutdown(&mut self) {
        wake_worker(&self.codex_ctrl, |s| s.shutdown = true);
        wake_worker(&self.claude_ctrl, |s| s.shutdown = true);
        if let Some(j) = self.codex_join.take() {
            let _ = j.join();
        }
        if let Some(j) = self.claude_join.take() {
            let _ = j.join();
        }
    }
}

impl Drop for ExternalProvidersHandle {
    fn drop(&mut self) {
        self.shutdown();
    }
}

fn wake_worker<F>(pair: &Arc<(Mutex<WorkerControl>, Condvar)>, update: F)
where
    F: FnOnce(&mut WorkerControl),
{
    let (lock, cvar) = &**pair;
    if let Ok(mut guard) = lock.lock() {
        update(&mut guard);
        cvar.notify_all();
    }
}

fn wake_worker_if_config_changed(
    pair: &Arc<(Mutex<WorkerControl>, Condvar)>,
    enabled: bool,
    interval_secs: u64,
    cli_path: Option<String>,
) -> bool {
    let (lock, cvar) = &**pair;
    let Ok(mut guard) = lock.lock() else {
        return false;
    };
    let changed =
        guard.enabled != enabled || guard.interval_secs != interval_secs || guard.cli_path != cli_path;
    if !changed {
        return false;
    }
    guard.enabled = enabled;
    guard.interval_secs = interval_secs;
    guard.cli_path = cli_path;
    guard.config_changed = true;
    cvar.notify_all();
    true
}

fn emit_snapshot(
    emitter: &Arc<Mutex<Box<dyn FnMut(ExternalProviderSnapshot) + Send>>>,
    snap: ExternalProviderSnapshot,
) {
    if let Ok(mut cb) = emitter.lock() {
        (*cb)(snap);
    }
}

fn emit_if_changed(
    last_emitted: &mut Option<ExternalProviderSnapshot>,
    emitter: &Arc<Mutex<Box<dyn FnMut(ExternalProviderSnapshot) + Send>>>,
    snap: ExternalProviderSnapshot,
) {
    if last_emitted.as_ref() != Some(&snap) {
        *last_emitted = Some(snap.clone());
        emit_snapshot(emitter, snap);
    }
}

fn run_worker(
    provider: ProviderKind,
    ctrl: Arc<(Mutex<WorkerControl>, Condvar)>,
    app_version: String,
    emitter: Arc<Mutex<Box<dyn FnMut(ExternalProviderSnapshot) + Send>>>,
) {
    let mut prev_good: Option<ExternalProviderSnapshot> = None;
    let mut claude_identity: Option<ClaudeIdentity> = None;
    let mut consecutive_errors = 0u32;
    let mut last_emitted: Option<ExternalProviderSnapshot> = None;

    loop {
        let (enabled, interval_secs, cli_path, manual_refresh, shutdown) = {
            let (lock, _) = &*ctrl;
            let mut guard = lock.lock().unwrap();
            let manual = guard.refresh_requested;
            guard.refresh_requested = false;
            guard.config_changed = false;
            (
                guard.enabled,
                guard.interval_secs,
                guard.cli_path.clone(),
                manual,
                guard.shutdown,
            )
        };

        if shutdown {
            break;
        }

        if !enabled {
            prev_good = None;
            claude_identity = None;
            consecutive_errors = 0;
            emit_if_changed(
                &mut last_emitted,
                &emitter,
                ExternalProviderSnapshot::empty(provider, ExternalProviderStatus::Disabled, None),
            );

            let (lock, cvar) = &*ctrl;
            let guard = lock.lock().unwrap();
            let _guard = cvar
                .wait_while(guard, |s| !s.shutdown && !s.config_changed && !s.enabled)
                .unwrap();
            continue;
        }

        let explicit_override = cli_path.as_deref().map(str::trim).is_some_and(|s| !s.is_empty());
        let resolved_bin = match provider {
            ProviderKind::Codex => resolve_codex_binary(cli_path.as_deref()),
            ProviderKind::Claude => resolve_claude_binary(cli_path.as_deref()),
            ProviderKind::Antigravity => None,
        };

        let Some(bin_path) = resolved_bin else {
            prev_good = None;
            claude_identity = None;
            consecutive_errors = 0;
            if !explicit_override {
                emit_if_changed(
                    &mut last_emitted,
                    &emitter,
                    ExternalProviderSnapshot::empty(
                        provider,
                        ExternalProviderStatus::NotInstalled,
                        None,
                    ),
                );
            }
            if wait_interruptible(&ctrl, Duration::from_secs(MISSING_BINARY_RETRY_SECS)) {
                break;
            }
            continue;
        };

        if let Some(mut cached) = prev_good.clone() {
            if manual_refresh {
                cached.is_refreshing = true;
                emit_if_changed(&mut last_emitted, &emitter, cached);
            }
        } else if last_emitted
            .as_ref()
            .map(|s| !s.is_visible())
            .unwrap_or(true)
        {
            emit_if_changed(
                &mut last_emitted,
                &emitter,
                ExternalProviderSnapshot::empty(
                    provider,
                    ExternalProviderStatus::Loading,
                    Some(format!("Checking {} quotas…", provider.display_name())),
                ),
            );
        }

        let outcome = match provider {
            ProviderKind::Codex => probe_codex(&bin_path, &app_version),
            ProviderKind::Claude => {
                if manual_refresh || prev_good.is_none() {
                    claude_identity = None;
                }
                let out = probe_claude(&bin_path, &mut claude_identity);
                if !matches!(out, ProbeOutcome::Ready(_)) {
                    claude_identity = None;
                }
                out
            }
            ProviderKind::Antigravity => ProbeOutcome::Unsupported(ExternalProviderSnapshot::empty(
                ProviderKind::Antigravity,
                ExternalProviderStatus::Unsupported,
                None,
            )),
        };

        {
            let (lock, _) = &*ctrl;
            let guard = lock.lock().unwrap();
            if guard.shutdown {
                break;
            }
            if !guard.enabled {
                continue;
            }
        }

        let (next_snap, wait_dur) = apply_probe_outcome(
            &mut prev_good,
            outcome,
            interval_secs,
            &mut consecutive_errors,
        );
        emit_if_changed(&mut last_emitted, &emitter, next_snap);

        if wait_interruptible(&ctrl, wait_dur) {
            break;
        }
    }
}

fn wait_interruptible(ctrl: &Arc<(Mutex<WorkerControl>, Condvar)>, dur: Duration) -> bool {
    let (lock, cvar) = &**ctrl;
    let guard = lock.lock().unwrap();
    let (guard, _) = cvar
        .wait_timeout_while(guard, dur, |s| {
            !s.shutdown && !s.refresh_requested && !s.config_changed
        })
        .unwrap();
    guard.shutdown
}

fn non_empty_str(val: Option<&Value>) -> Option<String> {
    val.and_then(Value::as_str)
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .map(str::to_string)
}

fn extract_jsonrpc_error(err: &Value, fallback: &str) -> String {
    err.get("message")
        .and_then(Value::as_str)
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .unwrap_or(fallback)
        .to_string()
}

fn extract_claude_control_error(resp: &Value, fallback: &str) -> String {
    if let Some(s) = non_empty_str(resp.get("error")) {
        return s;
    }
    if let Some(obj) = resp.get("error").filter(|v| v.is_object()) {
        if let Some(s) = non_empty_str(obj.get("message")) {
            return s;
        }
    }
    fallback.to_string()
}

fn is_auth_error(msg: &str) -> bool {
    let lower = msg.to_ascii_lowercase();
    lower.contains("not logged in")
        || lower.contains("unauthorized")
        || lower.contains("sign in")
        || lower.contains("authentication")
        || lower.contains("auth required")
        || lower.contains("login required")
}

fn is_rate_limit_message(msg: &str) -> bool {
    let lower = msg.to_ascii_lowercase();
    lower.contains("429") || lower.contains("rate_limit") || lower.contains("rate limit")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn resolves_explicit_cli_binary_overrides() {
        assert_eq!(
            resolve_codex_binary(Some(r"  C:\Custom\codex.exe  ")),
            Some(PathBuf::from(r"C:\Custom\codex.exe"))
        );
        assert_eq!(
            resolve_claude_binary(Some(r"  C:\Custom\claude.cmd  ")),
            Some(PathBuf::from(r"C:\Custom\claude.cmd"))
        );
    }

    #[test]
    fn parses_live_codex_responses_and_remaining_percentages() {
        let acc: Value = serde_json::from_str(
            r#"{"id":2,"result":{"account":{"type":"chatgpt","email":"fobik95@gmail.com","planType":"plus","workspaceName":null},"requiresOpenaiAuth":true}}"#,
        )
        .unwrap();
        let lim: Value = serde_json::from_str(
            r#"{"id":3,"result":{"ordinaryUsageAllowed":true,"rateLimits":{"limitId":"codex","limitName":null,"primary":{"usedPercent":0,"windowDurationMins":300,"resetsAt":1796778318},"secondary":{"usedPercent":26,"windowDurationMins":10080,"resetsAt":1796889027},"planType":"plus"},"rateLimitsByLimitId":{"codex":{"limitId":"codex","limitName":null,"primary":{"usedPercent":0,"windowDurationMins":300,"resetsAt":1796778318},"secondary":{"usedPercent":26,"windowDurationMins":10080,"resetsAt":1796889027}}},"rateLimitResetCredits":{"availableCount":2}}}"#,
        )
        .unwrap();

        let ProbeOutcome::Ready(snap) =
            parse_codex_responses(Some(&acc), Some(&lim), "2026-12-08T21:40:00Z")
        else {
            panic!("expected Ready");
        };

        assert_eq!(snap.provider, ProviderKind::Codex);
        assert_eq!(snap.email.as_deref(), Some("fobik95@gmail.com"));
        assert_eq!(snap.subscription_tier.as_deref(), Some("plus"));
        assert_eq!(snap.reset_credits_available, Some(2));

        let fh = snap.five_hour.unwrap();
        assert_eq!(fh.label, "5h");
        assert_eq!(fh.percentage, 100);
        assert!(!fh.is_exhausted);
        assert!(fh.reset_at.is_some());

        let wk = snap.weekly.unwrap();
        assert_eq!(wk.label, "Week");
        assert_eq!(wk.percentage, 74);
        assert!(!wk.is_exhausted);
        assert!(wk.reset_at.is_some());
        assert!(snap.extra_windows.is_empty());
    }

    #[test]
    fn parses_codex_extra_buckets_exhaustion_apikey_and_signed_out() {
        let lim_exhausted: Value = serde_json::from_str(
            r#"{"id":3,"result":{"ordinaryUsageAllowed":false,"rateLimits":{"limitId":"codex","primary":{"usedPercent":40,"windowDurationMins":300,"resetsAt":1796778318},"secondary":{"usedPercent":100,"windowDurationMins":10080,"resetsAt":1796889027},"planType":"pro"},"rateLimitsByLimitId":{"codex":{"limitId":"codex"},"codex_spark":{"limitId":"codex_spark","limitName":"Spark","primary":{"usedPercent":25,"windowDurationMins":300,"resetsAt":1796778318}}}}}"#,
        )
        .unwrap();
        let ProbeOutcome::Ready(snap) =
            parse_codex_responses(None, Some(&lim_exhausted), "2026-12-08T21:40:00Z")
        else {
            panic!("expected Ready");
        };
        assert!(snap.five_hour.as_ref().unwrap().is_exhausted);
        assert!(snap.weekly.as_ref().unwrap().is_exhausted);
        assert_eq!(snap.extra_windows.len(), 1);
        assert_eq!(snap.extra_windows[0].label, "Spark 5h");
        assert_eq!(snap.extra_windows[0].percentage, 75);

        let acc_apikey: Value =
            serde_json::from_str(r#"{"id":2,"result":{"account":{"type":"apiKey"}}}"#).unwrap();
        let lim_empty: Value =
            serde_json::from_str(r#"{"id":3,"result":{"rateLimits":{}}}"#).unwrap();
        assert!(matches!(
            parse_codex_responses(Some(&acc_apikey), Some(&lim_empty), "2026-12-08T21:40:00Z"),
            ProbeOutcome::Unsupported(_)
        ));

        let acc_signed_out: Value = serde_json::from_str(
            r#"{"id":2,"result":{"account":null,"requiresOpenaiAuth":true}}"#,
        )
        .unwrap();
        assert!(matches!(
            parse_codex_responses(Some(&acc_signed_out), None, "2026-12-08T21:40:00Z"),
            ProbeOutcome::SignedOut(_)
        ));
    }

    #[test]
    fn parses_live_claude_auth_and_usage_responses() {
        let auth_raw = r#"{"loggedIn":true,"authMethod":"claude.ai","email":"KapaunMaxene223@outlook.com","subscriptionType":"pro","planTier":"pro"}"#;
        let id = parse_claude_auth_status(auth_raw).unwrap();
        assert!(id.logged_in);
        assert_eq!(id.email.as_deref(), Some("KapaunMaxene223@outlook.com"));
        assert_eq!(id.subscription_tier.as_deref(), Some("pro"));

        let usage_json: Value = serde_json::from_str(
            r#"{"type":"control_response","response":{"subtype":"success","request_id":"req-usage","response":{"subscription_type":"pro","rate_limits_available":true,"rate_limits":{"five_hour":{"utilization":0,"utilization_precise":0,"resets_at":null,"locked_reason":null},"seven_day":{"utilization":22,"utilization_precise":22,"resets_at":"2026-12-12T06:00:00.299715+00:00","locked_reason":null},"seven_day_sonnet":{"utilization":15.4,"resets_at":"2026-12-12T06:00:00Z"},"seven_day_opus":null}}}}"#,
        )
        .unwrap();

        let ProbeOutcome::Ready(snap) =
            parse_claude_usage_response(&usage_json, Some(&id), "2026-12-08T21:40:00Z")
        else {
            panic!("expected Ready");
        };
        assert_eq!(snap.email.as_deref(), Some("KapaunMaxene223@outlook.com"));
        assert_eq!(snap.subscription_tier.as_deref(), Some("pro"));

        let fh = snap.five_hour.unwrap();
        assert_eq!(fh.percentage, 100);
        assert_eq!(fh.reset_at, None);

        let wk = snap.weekly.unwrap();
        assert_eq!(wk.percentage, 78);
        assert!(wk.reset_at.is_some());

        assert_eq!(snap.extra_windows.len(), 1);
        assert_eq!(snap.extra_windows[0].label, "Sonnet");
        assert_eq!(snap.extra_windows[0].percentage, 85);
    }

    #[test]
    fn parses_claude_limits_fallback_and_errors() {
        let fallback_json: Value = serde_json::from_str(
            r#"{"type":"control_response","response":{"subtype":"success","request_id":"req-usage","response":{"rate_limits_available":true,"rate_limits":{"limits":[{"kind":"session","group":"session","percent_precise":10.2,"resets_at":"2026-12-09T02:00:00Z"},{"kind":"weekly_all","group":"weekly","percent":35,"resets_at":"2026-12-12T06:00:00Z"}]}}}}"#,
        )
        .unwrap();
        let ProbeOutcome::Ready(snap) =
            parse_claude_usage_response(&fallback_json, None, "2026-12-08T21:40:00Z")
        else {
            panic!("expected Ready");
        };
        assert_eq!(snap.five_hour.unwrap().percentage, 90);
        assert_eq!(snap.weekly.unwrap().percentage, 65);

        let err_429: Value = serde_json::from_str(
            r#"{"type":"control_response","response":{"subtype":"error","request_id":"req-usage","error":"HTTP 429 rate_limit_error"}}"#,
        )
        .unwrap();
        assert!(matches!(
            parse_claude_usage_response(&err_429, None, "2026-12-08T21:40:00Z"),
            ProbeOutcome::Error {
                is_rate_limited: true,
                ..
            }
        ));

        let unavail: Value = serde_json::from_str(
            r#"{"type":"control_response","response":{"subtype":"success","request_id":"req-usage","response":{"rate_limits_available":false}}}"#,
        )
        .unwrap();
        assert!(matches!(
            parse_claude_usage_response(&unavail, None, "2026-12-08T21:40:00Z"),
            ProbeOutcome::Unsupported(_)
        ));
    }

    #[test]
    fn stale_cache_and_backoff_preserve_last_good_quotas() {
        let mut prev_good = None;
        let mut errs = 0u32;

        let mut good = ExternalProviderSnapshot::empty(
            ProviderKind::Claude,
            ExternalProviderStatus::Ready,
            None,
        );
        good.weekly = Some(QuotaWindow {
            id: "claude-weekly".into(),
            label: "Week".into(),
            percentage: 78,
            reset_at: None,
            is_exhausted: false,
        });

        let (snap1, d1) = apply_probe_outcome(&mut prev_good, ProbeOutcome::Ready(good), 300, &mut errs);
        assert!(!snap1.is_stale);
        assert_eq!(d1, Duration::from_secs(300));
        assert_eq!(errs, 0);

        let (snap2, d2) = apply_probe_outcome(
            &mut prev_good,
            ProbeOutcome::Error {
                provider: ProviderKind::Claude,
                message: "429 rate_limit".into(),
                is_rate_limited: true,
            },
            300,
            &mut errs,
        );
        assert!(snap2.is_stale);
        assert_eq!(snap2.weekly.unwrap().percentage, 78);
        assert_eq!(snap2.status_message.as_deref(), Some("429 rate_limit"));
        assert_eq!(d2, Duration::from_secs(600));
        assert_eq!(errs, 1);

        let (_, d3) = apply_probe_outcome(
            &mut prev_good,
            ProbeOutcome::Error {
                provider: ProviderKind::Claude,
                message: "429 rate_limit".into(),
                is_rate_limited: true,
            },
            300,
            &mut errs,
        );
        assert_eq!(d3, Duration::from_secs(1200));
    }

    #[test]
    fn claude_usage_args_include_settings_override_without_breaking_cmd_wrappers() {
        let exe_args = claude_usage_args(false, None);
        let idx = exe_args.iter().position(|a| a == "--settings").unwrap();
        assert_eq!(exe_args[idx + 1], CLAUDE_USAGE_SETTINGS_JSON);
        assert!(!exe_args.iter().any(|a| a == "--setting-sources"));

        let settings_path = Path::new(r"C:\Temp\claude-probe.json");
        let cmd_args = claude_usage_args(true, Some(settings_path));
        let cmd_idx = cmd_args.iter().position(|a| a == "--settings").unwrap();
        assert_eq!(cmd_args[cmd_idx + 1], r"C:\Temp\claude-probe.json");

        let fallback_args = claude_usage_args(true, None);
        let src_idx = fallback_args
            .iter()
            .position(|a| a == "--setting-sources")
            .unwrap();
        assert_eq!(fallback_args[src_idx + 1], "");
        assert!(!fallback_args.iter().any(|a| a == "--settings"));
    }

    #[test]
    fn builds_detected_cli_providers_with_enabled_flags() {
        let all_three = build_detected_cli_providers(
            Some(PathBuf::from(r"C:\Users\me\.cockpit_tools\server.json")),
            Some(PathBuf::from(r"C:\bin\codex.exe")),
            Some(PathBuf::from(r"C:\bin\claude.exe")),
            false,
            true,
            false,
        );
        assert_eq!(all_three.len(), 3);
        assert_eq!(all_three[0].provider, ProviderKind::Antigravity);
        assert_eq!(all_three[0].display_name, "Antigravity");
        assert!(!all_three[0].enabled);
        assert_eq!(all_three[1].provider, ProviderKind::Codex);
        assert_eq!(all_three[1].display_name, "Codex");
        assert!(all_three[1].enabled);
        assert_eq!(all_three[2].provider, ProviderKind::Claude);
        assert_eq!(all_three[2].display_name, "Claude");
        assert!(!all_three[2].enabled);

        let only_codex = build_detected_cli_providers(
            None,
            Some(PathBuf::from(r"C:\bin\codex.exe")),
            None,
            true,
            false,
            true,
        );
        assert_eq!(only_codex.len(), 1);
        assert_eq!(only_codex[0].provider, ProviderKind::Codex);
        assert!(!only_codex[0].enabled);

        let only_claude = build_detected_cli_providers(
            None,
            None,
            Some(PathBuf::from(r"C:\bin\claude.exe")),
            true,
            true,
            true,
        );
        assert_eq!(only_claude.len(), 1);
        assert_eq!(only_claude[0].provider, ProviderKind::Claude);

        let only_antigravity = build_detected_cli_providers(
            Some(PathBuf::from(r"C:\bin\agy.exe")),
            None,
            None,
            true,
            true,
            true,
        );
        assert_eq!(only_antigravity.len(), 1);
        assert_eq!(only_antigravity[0].provider, ProviderKind::Antigravity);
        assert!(only_antigravity[0].enabled);

        let none = build_detected_cli_providers(None, None, None, true, true, true);
        assert!(none.is_empty());
    }

    #[test]
    fn detect_installed_cli_providers_and_antigravity_presence() {
        let dir = std::env::temp_dir().join(format!(
            "cockpit_cli_detect_{}",
            crate::reset_time::now_utc_ms()
        ));
        let empty_home = dir.join("empty_home");
        let cockpit_dir = dir.join("cockpit");
        fs::create_dir_all(&empty_home).unwrap();
        fs::create_dir_all(&cockpit_dir).unwrap();

        let server_json = cockpit_dir.join("server.json");
        fs::write(
            &server_json,
            r#"{"ws_port":19528,"started_at":100,"auth_token":"tok","automation_version":1}"#,
        )
        .unwrap();

        let fake_codex = dir.join("codex.exe");
        fs::write(&fake_codex, b"").unwrap();
        let fake_agy = dir.join("agy.exe");
        fs::write(&fake_agy, b"").unwrap();
        let missing_claude = dir.join("missing_claude.exe");

        let mut cfg = OverlayConfig::default();
        cfg.cockpit_data_dir = Some(cockpit_dir.to_string_lossy().into_owned());
        cfg.codex_cli_path = Some(fake_codex.to_string_lossy().into_owned());
        cfg.claude_cli_path = Some(missing_claude.to_string_lossy().into_owned());
        cfg.antigravity_enabled = false;
        cfg.codex_enabled = false;
        cfg.claude_enabled = true;

        let detected = detect_installed_cli_providers(&cfg);
        assert_eq!(detected.len(), 2);
        assert_eq!(detected[0].provider, ProviderKind::Antigravity);
        assert_eq!(detected[0].binary_path, server_json);
        assert!(!detected[0].enabled);
        assert_eq!(detected[1].provider, ProviderKind::Codex);
        assert_eq!(detected[1].binary_path, fake_codex);
        assert!(!detected[1].enabled);

        // Verify isolated presence detection across server.json, agy binary, data dirs, and none
        let mut isolated_cfg = OverlayConfig::default();
        assert_eq!(
            detect_antigravity_presence_with(&isolated_cfg, Some(&empty_home), None, None),
            None
        );
        assert_eq!(
            detect_antigravity_presence_with(
                &isolated_cfg,
                Some(&empty_home),
                None,
                Some(fake_agy.clone())
            ),
            Some(fake_agy)
        );
        let gemini_dir = empty_home.join(".gemini").join("antigravity");
        fs::create_dir_all(&gemini_dir).unwrap();
        assert_eq!(
            detect_antigravity_presence_with(&isolated_cfg, Some(&empty_home), None, None),
            Some(gemini_dir)
        );
        isolated_cfg.cockpit_data_dir = Some(cockpit_dir.to_string_lossy().into_owned());
        assert_eq!(
            detect_antigravity_presence_with(&isolated_cfg, Some(&empty_home), None, None),
            Some(server_json)
        );

        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn wake_worker_if_config_changed_only_wakes_on_real_diff() {
        let ctrl = Arc::new((
            Mutex::new(WorkerControl {
                enabled: true,
                interval_secs: 120,
                cli_path: None,
                refresh_requested: false,
                config_changed: false,
                shutdown: false,
            }),
            Condvar::new(),
        ));

        assert!(!wake_worker_if_config_changed(&ctrl, true, 120, None));
        assert!(!ctrl.0.lock().unwrap().config_changed);

        assert!(wake_worker_if_config_changed(&ctrl, false, 120, None));
        let guard = ctrl.0.lock().unwrap();
        assert!(guard.config_changed);
        assert!(!guard.enabled);
    }
}
