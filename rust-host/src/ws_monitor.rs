use std::collections::{HashMap, HashSet};
use std::io::ErrorKind;
use std::net::{SocketAddr, TcpStream};
use std::os::windows::process::CommandExt;
use std::process::Command;
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::mpsc::{self, Receiver, Sender, TryRecvError};
use std::thread::{self, JoinHandle};
use std::time::{Duration, Instant};
use serde_json::Value;
use tungstenite::{client, Message, WebSocket};

use crate::cli_providers;
use crate::config::{MAX_POLL_INTERVAL_SECONDS, MIN_POLL_INTERVAL_SECONDS};
use crate::discovery::{self, ServerStatus};
use crate::ipc::{AccountQuotaState, ConnectionState, OverlaySnapshot, QuotaWindow};
use crate::protocol::{
    self, AccountDescriptor, AutomationError, QuotaSnapshotPayload, WsEventKind,
    ANTIGRAVITY_IDE_PLATFORM, ANTIGRAVITY_PLATFORM, AUTOMATION_VERSION,
};
use crate::quota_extractor;
use crate::reset_time::{format_rfc3339_utc, now_utc_ms};

const CONNECT_TIMEOUT: Duration = Duration::from_secs(5);
const READ_SLICE_TIMEOUT: Duration = Duration::from_millis(180);
const PING_INTERVAL: Duration = Duration::from_secs(30);
const DATA_CHANGED_DEBOUNCE: Duration = Duration::from_millis(500);
const RECONNECT_DELAYS_SECS: [u64; 5] = [3, 5, 10, 15, 30];
const APP_PATH_NOT_FOUND_CODE: &str = "APP_PATH_NOT_FOUND";
const CREATE_NO_WINDOW: u32 = 0x0800_0000;

#[derive(Debug, Clone)]
pub enum MonitorCommand {
    Refresh {
        force: bool,
    },
    SwitchAccount {
        account_id: String,
    },
    UpdateConfig {
        enabled: bool,
        override_dir: Option<String>,
        poll_interval_secs: u64,
        switch_platform: String,
    },
    Shutdown,
}

#[derive(Debug, Clone)]
pub struct MonitorUpdate {
    pub snapshot: OverlaySnapshot,
    pub is_refreshing: bool,
    pub switching_account_id: Option<String>,
    pub last_error_message: Option<String>,
}

pub struct QuotaMonitorHandle {
    cmd_tx: Sender<MonitorCommand>,
    join: Option<JoinHandle<()>>,
}

impl QuotaMonitorHandle {
    pub fn start(
        enabled: bool,
        override_dir: Option<String>,
        poll_interval_secs: u64,
        switch_platform: String,
        on_update: Box<dyn FnMut(MonitorUpdate) + Send>,
    ) -> Self {
        let (cmd_tx, cmd_rx) = mpsc::channel();
        let join = thread::Builder::new()
            .name("cockpit-ws-monitor".into())
            .spawn(move || {
                let mut runner = MonitorRunner::new(
                    enabled,
                    override_dir,
                    poll_interval_secs,
                    switch_platform,
                    cmd_rx,
                    on_update,
                );
                runner.run();
            })
            .expect("spawn ws monitor thread");

        Self {
            cmd_tx,
            join: Some(join),
        }
    }

    pub fn send(&self, cmd: MonitorCommand) {
        let _ = self.cmd_tx.send(cmd);
    }

    pub fn shutdown(&mut self) {
        let _ = self.cmd_tx.send(MonitorCommand::Shutdown);
        if let Some(handle) = self.join.take() {
            let _ = handle.join();
        }
    }
}

impl Drop for QuotaMonitorHandle {
    fn drop(&mut self) {
        self.shutdown();
    }
}

enum SessionOpError {
    Timeout(String),
    Disconnected(String),
    Cancelled,
    Protocol(String),
}

struct MonitorRunner {
    enabled: bool,
    override_dir: Option<String>,
    poll_interval_secs: u64,
    switch_platform: String,
    prefer_credentials_switch_fallback: bool,
    cmd_rx: Receiver<MonitorCommand>,
    on_update: Box<dyn FnMut(MonitorUpdate) + Send>,

    next_req_seq: AtomicU64,
    cache: HashMap<String, AccountQuotaState>,
    current: OverlaySnapshot,
    is_refreshing: bool,
    switching_account_id: Option<String>,
    last_error_message: Option<String>,
    current_server: Option<ServerStatus>,
    debounce_deadline: Option<Instant>,
    shutdown_requested: bool,
}

impl MonitorRunner {
    fn new(
        enabled: bool,
        override_dir: Option<String>,
        poll_interval_secs: u64,
        switch_platform: String,
        cmd_rx: Receiver<MonitorCommand>,
        on_update: Box<dyn FnMut(MonitorUpdate) + Send>,
    ) -> Self {
        let clamped_poll = poll_interval_secs.clamp(
            MIN_POLL_INTERVAL_SECONDS as u64,
            MAX_POLL_INTERVAL_SECONDS as u64,
        );
        let platform = if switch_platform.trim().is_empty() {
            ANTIGRAVITY_IDE_PLATFORM.to_string()
        } else {
            switch_platform.trim().to_string()
        };
        let (init_state, init_status) = if enabled {
            (
                ConnectionState::Connecting,
                Some("Connecting to Cockpit Tools…".to_string()),
            )
        } else {
            (
                ConnectionState::Disconnected,
                Some("Antigravity disabled".to_string()),
            )
        };

        Self {
            enabled,
            override_dir,
            poll_interval_secs: clamped_poll,
            switch_platform: platform,
            prefer_credentials_switch_fallback: false,
            cmd_rx,
            on_update,
            next_req_seq: AtomicU64::new(1),
            cache: HashMap::new(),
            current: OverlaySnapshot {
                state: init_state,
                server_version: None,
                status_message: init_status,
                last_synced_at: None,
                active_account: None,
                other_accounts: Vec::new(),
            },
            is_refreshing: false,
            switching_account_id: None,
            last_error_message: None,
            current_server: None,
            debounce_deadline: None,
            shutdown_requested: false,
        }
    }

    fn next_request_id(&self) -> String {
        let n = self.next_req_seq.fetch_add(1, Ordering::Relaxed);
        format!("rust-{}-{n}", now_utc_ms())
    }

    fn emit(&mut self) {
        (self.on_update)(MonitorUpdate {
            snapshot: self.current.clone(),
            is_refreshing: self.is_refreshing,
            switching_account_id: self.switching_account_id.clone(),
            last_error_message: self.last_error_message.clone(),
        });
    }

    fn publish_state(&mut self, state: ConnectionState, status_message: Option<String>) {
        self.current.state = state;
        self.current.status_message = status_message;
        self.emit();
    }

    fn try_agy_cli_fallback(&mut self) -> bool {
        let Some(account) = try_poll_antigravity_via_agy_cli() else {
            return false;
        };
        let now = format_rfc3339_utc(now_utc_ms());
        self.current.state = ConnectionState::Connected;
        self.current.server_version = Some("agy-cli".to_string());
        self.current.status_message = None;
        self.current.last_synced_at = Some(now);
        self.current.active_account = Some(account);
        self.current.other_accounts.clear();
        self.last_error_message = None;
        self.emit();
        true
    }

    fn run(&mut self) {
        let mut fail_count = 0usize;

        while !self.shutdown_requested {
            self.drain_idle_commands();
            if self.shutdown_requested {
                break;
            }
            if !self.enabled {
                self.reset_to_disabled();
                self.wait_while_disabled();
                fail_count = 0;
                continue;
            }

            let Some(discovered) = discovery::discover_default(self.override_dir.as_deref()) else {
                if self.try_agy_cli_fallback() {
                    fail_count = 0;
                    self.sleep_with_commands(Duration::from_secs(self.poll_interval_secs));
                    continue;
                }
                self.publish_state(
                    ConnectionState::Disconnected,
                    Some("Cockpit Tools is not running".to_string()),
                );
                self.sleep_with_commands(backoff_delay(fail_count));
                fail_count += 1;
                continue;
            };

            let server = discovered.status;
            if server.automation_version != 0 && server.automation_version != AUTOMATION_VERSION {
                self.publish_state(
                    ConnectionState::IncompatibleVersion,
                    Some(format!(
                        "Incompatible Automation API version ({})",
                        server.automation_version
                    )),
                );
                self.sleep_with_commands(backoff_delay(fail_count));
                fail_count += 1;
                continue;
            }

            let has_token = server
                .auth_token
                .as_deref()
                .map(|t| !t.trim().is_empty())
                .unwrap_or(false);
            if !has_token {
                self.publish_state(
                    ConnectionState::Unauthorized,
                    Some("Missing auth_token in server.json".to_string()),
                );
                self.sleep_with_commands(backoff_delay(fail_count));
                fail_count += 1;
                continue;
            }

            let port = server.effective_port();
            let addr: SocketAddr = ([127, 0, 0, 1], port).into();
            let stream = match TcpStream::connect_timeout(&addr, CONNECT_TIMEOUT) {
                Ok(s) => s,
                Err(e) => {
                    if self.try_agy_cli_fallback() {
                        fail_count = 0;
                        self.sleep_with_commands(Duration::from_secs(self.poll_interval_secs));
                        continue;
                    }
                    self.publish_state(
                        ConnectionState::Disconnected,
                        Some(format!("Connection lost: {e}")),
                    );
                    self.sleep_with_commands(backoff_delay(fail_count));
                    fail_count += 1;
                    continue;
                }
            };

            let _ = stream.set_read_timeout(Some(READ_SLICE_TIMEOUT));
            let _ = stream.set_write_timeout(Some(CONNECT_TIMEOUT));
            let url = format!("ws://127.0.0.1:{port}");
            let (mut ws, _) = match client(&url, stream) {
                Ok(pair) => pair,
                Err(e) => {
                    self.publish_state(
                        ConnectionState::Disconnected,
                        Some(format!("Connection lost: {e}")),
                    );
                    self.sleep_with_commands(backoff_delay(fail_count));
                    fail_count += 1;
                    continue;
                }
            };

            fail_count = 0;
            self.current_server = Some(server.clone());
            self.last_error_message = None;
            self.prefer_credentials_switch_fallback = false;
            self.current.state = ConnectionState::Connected;
            self.current.server_version = server.version.clone();
            self.current.status_message = None;
            self.emit();

            let reconnect_reason = self.run_connected_session(&mut ws);
            let _ = ws.close(None);
            self.current_server = None;
            self.debounce_deadline = None;
            self.is_refreshing = false;
            self.switching_account_id = None;

            if self.shutdown_requested {
                break;
            }
            if !self.enabled {
                continue;
            }

            if let Some(msg) = reconnect_reason {
                self.publish_state(ConnectionState::Disconnected, Some(msg));
            } else {
                self.publish_state(
                    ConnectionState::Disconnected,
                    Some("Reconnecting to Cockpit Tools…".to_string()),
                );
            }
            self.sleep_with_commands(backoff_delay(fail_count));
            fail_count += 1;
        }
    }

    fn run_connected_session(&mut self, ws: &mut WebSocket<TcpStream>) -> Option<String> {
        if let Err(reason) = self.refresh_quotas(ws, false) {
            return Some(reason);
        }

        let mut last_ping = Instant::now();
        let mut next_poll = Instant::now() + Duration::from_secs(self.poll_interval_secs);

        while !self.shutdown_requested {
            // 1. Drain pending commands
            loop {
                match self.cmd_rx.try_recv() {
                    Ok(MonitorCommand::Shutdown) => {
                        self.shutdown_requested = true;
                        return None;
                    }
                    Ok(MonitorCommand::UpdateConfig {
                        enabled,
                        override_dir,
                        poll_interval_secs,
                        switch_platform,
                    }) => {
                        let (_, dir_changed) = self.apply_config_update(
                            enabled,
                            override_dir,
                            poll_interval_secs,
                            &switch_platform,
                        );
                        if !self.enabled {
                            return None;
                        }
                        next_poll = Instant::now() + Duration::from_secs(self.poll_interval_secs);
                        if dir_changed {
                            return Some("Reconnecting to Cockpit Tools…".to_string());
                        }
                    }
                    Ok(MonitorCommand::Refresh { force }) => {
                        if let Err(reason) = self.refresh_quotas(ws, force) {
                            return Some(reason);
                        }
                        next_poll = Instant::now() + Duration::from_secs(self.poll_interval_secs);
                    }
                    Ok(MonitorCommand::SwitchAccount { account_id }) => {
                        if let Err(reason) = self.switch_account(ws, &account_id) {
                            return Some(reason);
                        }
                        next_poll = Instant::now() + Duration::from_secs(self.poll_interval_secs);
                    }
                    Err(TryRecvError::Empty) => break,
                    Err(TryRecvError::Disconnected) => {
                        self.shutdown_requested = true;
                        return None;
                    }
                }
            }

            if let Some(deadline) = self.debounce_deadline {
                if Instant::now() >= deadline {
                    self.debounce_deadline = None;
                    if let Err(reason) = self.refresh_quotas(ws, false) {
                        return Some(reason);
                    }
                    next_poll = Instant::now() + Duration::from_secs(self.poll_interval_secs);
                }
            }

            if Instant::now() >= next_poll {
                if let Err(reason) = self.refresh_quotas(ws, false) {
                    return Some(reason);
                }
                next_poll = Instant::now() + Duration::from_secs(self.poll_interval_secs);
            }

            if last_ping.elapsed() >= PING_INTERVAL {
                if let Err(e) = ws.send(Message::Text(protocol::build_ping().into())) {
                    return Some(format!("Connection lost: {e}"));
                }
                last_ping = Instant::now();
            }

            // 2. Non-blocking / short-timeout read for unsolicited events
            match ws.read() {
                Ok(Message::Text(text)) => {
                    let trigger_immediate = self.handle_unsolicited_frame(&text);
                    if trigger_immediate {
                        if let Err(reason) = self.refresh_quotas(ws, false) {
                            return Some(reason);
                        }
                        next_poll = Instant::now() + Duration::from_secs(self.poll_interval_secs);
                    }
                }
                Ok(Message::Close(_)) => {
                    return Some("Cockpit Tools connection closed".to_string());
                }
                Ok(_) => {}
                Err(tungstenite::Error::Io(ref io_err))
                    if io_err.kind() == ErrorKind::WouldBlock
                        || io_err.kind() == ErrorKind::TimedOut => {}
                Err(tungstenite::Error::ConnectionClosed | tungstenite::Error::AlreadyClosed) => {
                    return Some("Cockpit Tools connection closed".to_string());
                }
                Err(e) => {
                    return Some(format!("Connection lost: {e}"));
                }
            }
        }

        None
    }

    fn handle_unsolicited_frame(&mut self, json: &str) -> bool {
        let Ok(env) = protocol::parse_envelope(json) else {
            return false;
        };
        match env.kind {
            WsEventKind::DataChanged => {
                self.debounce_deadline = Some(Instant::now() + DATA_CHANGED_DEBOUNCE);
                false
            }
            WsEventKind::AccountSwitched => true,
            WsEventKind::Ready => {
                if let Some(ver) = env.version.filter(|s| !s.trim().is_empty()) {
                    if let Some(ref mut srv) = self.current_server {
                        srv.version = Some(ver.clone());
                    }
                    self.current.server_version = Some(ver);
                    self.emit();
                }
                false
            }
            _ => false,
        }
    }

    fn send_request(
        &mut self,
        ws: &mut WebSocket<TcpStream>,
        req_id: &str,
        payload_json: String,
        timeout: Duration,
    ) -> Result<Value, SessionOpError> {
        if let Err(e) = ws.send(Message::Text(payload_json.into())) {
            return Err(SessionOpError::Disconnected(format!(
                "Connection lost: {e}"
            )));
        }

        let deadline = Instant::now() + timeout;
        while Instant::now() < deadline {
            loop {
                match self.cmd_rx.try_recv() {
                    Ok(MonitorCommand::Shutdown) | Err(TryRecvError::Disconnected) => {
                        self.shutdown_requested = true;
                        return Err(SessionOpError::Cancelled);
                    }
                    Ok(MonitorCommand::UpdateConfig {
                        enabled,
                        override_dir,
                        poll_interval_secs,
                        switch_platform,
                    }) => {
                        self.apply_config_update(
                            enabled,
                            override_dir,
                            poll_interval_secs,
                            &switch_platform,
                        );
                        if !self.enabled {
                            return Err(SessionOpError::Cancelled);
                        }
                    }
                    Ok(MonitorCommand::Refresh { .. } | MonitorCommand::SwitchAccount { .. }) => {}
                    Err(TryRecvError::Empty) => break,
                }
            }

            match ws.read() {
                Ok(Message::Text(text)) => {
                    let Ok(env) = protocol::parse_envelope(&text) else {
                        continue;
                    };
                    match env.kind {
                        WsEventKind::AccountsResponse | WsEventKind::AutomationResponse => {
                            if env.request_id.as_deref() == Some(req_id) {
                                return Ok(env.payload);
                            }
                        }
                        WsEventKind::ErrorResponse => {
                            if env.request_id.as_deref() == Some(req_id) {
                                return Err(SessionOpError::Protocol(
                                    env.error.unwrap_or_else(|| "WebSocket error".to_string()),
                                ));
                            }
                        }
                        _ => {
                            let _ = self.handle_unsolicited_frame(&text);
                        }
                    }
                }
                Ok(Message::Close(_)) => {
                    return Err(SessionOpError::Disconnected(
                        "Cockpit Tools connection closed".to_string(),
                    ));
                }
                Ok(_) => {}
                Err(tungstenite::Error::Io(ref io_err))
                    if io_err.kind() == ErrorKind::WouldBlock
                        || io_err.kind() == ErrorKind::TimedOut => {}
                Err(e) => {
                    return Err(SessionOpError::Disconnected(format!(
                        "Connection lost: {e}"
                    )));
                }
            }
        }

        Err(SessionOpError::Timeout("Request timed out".to_string()))
    }

    fn refresh_quotas(
        &mut self,
        ws: &mut WebSocket<TcpStream>,
        force_refresh: bool,
    ) -> Result<(), String> {
        if self.is_refreshing {
            return Ok(());
        }
        self.is_refreshing = true;
        self.emit();

        let res = self.refresh_quotas_inner(ws, force_refresh);

        self.is_refreshing = false;
        self.emit();
        res
    }

    fn refresh_quotas_inner(
        &mut self,
        ws: &mut WebSocket<TcpStream>,
        force_refresh: bool,
    ) -> Result<(), String> {
        let req_id = self.next_request_id();
        let req_json = protocol::build_get_accounts_request(&req_id);
        let accounts_payload = match self.send_request(ws, &req_id, req_json, Duration::from_secs(10))
        {
            Ok(v) => v,
            Err(SessionOpError::Disconnected(msg)) => return Err(msg),
            Err(SessionOpError::Cancelled) => return Ok(()),
            Err(SessionOpError::Timeout(msg) | SessionOpError::Protocol(msg)) => {
                self.publish_state(ConnectionState::Error, Some(format!("Poll error: {msg}")));
                return Ok(());
            }
        };

        let accounts_resp = protocol::parse_accounts_response(&accounts_payload);
        let accounts = accounts_resp.accounts;

        if accounts.is_empty() {
            self.cache.clear();
            self.current = OverlaySnapshot {
                state: ConnectionState::Connected,
                server_version: self.current_server.as_ref().and_then(|s| s.version.clone()),
                status_message: Some("No Antigravity accounts in Cockpit Tools".to_string()),
                last_synced_at: Some(format_rfc3339_utc(now_utc_ms())),
                active_account: None,
                other_accounts: Vec::new(),
            };
            self.emit();
            return Ok(());
        }

        let active_ids: HashSet<&str> = accounts.iter().map(|a| a.id.as_str()).collect();
        self.cache.retain(|k, _| active_ids.contains(k.as_str()));

        let current_acc = accounts
            .iter()
            .find(|a| a.is_current)
            .or_else(|| {
                accounts_resp
                    .current_account_id
                    .as_deref()
                    .and_then(|cid| accounts.iter().find(|a| a.id == cid))
            })
            .cloned();

        if let Some(ref cur) = current_acc {
            if let Some(updated) = self.fetch_account_quota(ws, cur, force_refresh)? {
                self.cache.insert(cur.id.clone(), updated);
                self.publish_from_cache(&accounts, Some(&cur.id));
            }
        }

        for acc in &accounts {
            if current_acc.as_ref().map(|c| c.id.as_str()) == Some(acc.id.as_str()) {
                continue;
            }
            if let Some(state) = self.fetch_account_quota(ws, acc, force_refresh)? {
                self.cache.insert(acc.id.clone(), state);
            }
        }

        self.last_error_message = None;
        self.publish_from_cache(&accounts, current_acc.as_ref().map(|c| c.id.as_str()));
        Ok(())
    }

    fn fetch_account_quota(
        &mut self,
        ws: &mut WebSocket<TcpStream>,
        acc: &AccountDescriptor,
        force_refresh: bool,
    ) -> Result<Option<AccountQuotaState>, String> {
        let Some(token) = self
            .current_server
            .as_ref()
            .and_then(|s| s.auth_token.clone())
            .filter(|t| !t.trim().is_empty())
        else {
            return Err("Missing auth_token in server.json".to_string());
        };

        let timeout = if force_refresh {
            Duration::from_secs(45)
        } else {
            Duration::from_secs(10)
        };
        let req_id = self.next_request_id();
        let json = protocol::build_automation_quota_request(
            &req_id,
            &token,
            &acc.id,
            force_refresh,
            ANTIGRAVITY_PLATFORM,
        );

        let payload = match self.send_request(ws, &req_id, json, timeout) {
            Ok(v) => v,
            Err(SessionOpError::Disconnected(msg)) => return Err(msg),
            Err(SessionOpError::Cancelled) => return Ok(None),
            Err(SessionOpError::Timeout(_) | SessionOpError::Protocol(_)) => {
                return Ok(Some(self.stale_or_failed(acc)));
            }
        };

        let res = protocol::parse_automation_quota_response(&payload);
        if !res.is_ok {
            if let Some(AutomationError { ref code, ref message }) = res.error {
                if code == "unauthorized" {
                    self.publish_state(
                        ConnectionState::Unauthorized,
                        Some("Session expired — reconnecting…".to_string()),
                    );
                    return Err("Session expired — reconnecting…".to_string());
                }
                if code == "version_mismatch" {
                    self.publish_state(
                        ConnectionState::IncompatibleVersion,
                        Some(message.clone()),
                    );
                    return Ok(None);
                }
            }

            if force_refresh {
                let cached_id = self.next_request_id();
                let cached_json = protocol::build_automation_quota_request(
                    &cached_id,
                    &token,
                    &acc.id,
                    false,
                    ANTIGRAVITY_PLATFORM,
                );
                if let Ok(cached_payload) =
                    self.send_request(ws, &cached_id, cached_json, Duration::from_secs(10))
                {
                    let cached_res = protocol::parse_automation_quota_response(&cached_payload);
                    if cached_res.is_ok {
                        if let Some(q) = cached_res.quota {
                            return Ok(Some(build_account_state(acc, &q, true)));
                        }
                    }
                }
            }

            return Ok(Some(self.stale_or_failed(acc)));
        }

        let Some(quota) = res.quota else {
            return Ok(Some(empty_account_state(acc, "unavailable", false)));
        };

        Ok(Some(build_account_state(acc, &quota, false)))
    }

    fn send_switch_request(
        &mut self,
        ws: &mut WebSocket<TcpStream>,
        token: &str,
        account_id: &str,
        platform: &str,
    ) -> Result<protocol::AutomationSwitchResult, SessionOpError> {
        let req_id = self.next_request_id();
        let req_json =
            protocol::build_automation_switch_request(&req_id, token, account_id, platform);
        let payload = self.send_request(ws, &req_id, req_json, Duration::from_secs(30))?;
        Ok(protocol::parse_automation_switch_response(&payload))
    }

    fn switch_account(
        &mut self,
        ws: &mut WebSocket<TcpStream>,
        account_id: &str,
    ) -> Result<(), String> {
        let trimmed_id = account_id.trim();
        if trimmed_id.is_empty() {
            return Ok(());
        }

        let Some(token) = self
            .current_server
            .as_ref()
            .and_then(|s| s.auth_token.clone())
            .filter(|t| !t.trim().is_empty())
        else {
            return Err("Missing auth_token in server.json".to_string());
        };

        let initial_platform = if self.prefer_credentials_switch_fallback
            && self
                .switch_platform
                .eq_ignore_ascii_case(ANTIGRAVITY_IDE_PLATFORM)
        {
            ANTIGRAVITY_PLATFORM.to_string()
        } else {
            self.switch_platform.clone()
        };

        self.switching_account_id = Some(trimmed_id.to_string());
        self.last_error_message = None;
        self.emit();

        let mut result = self.send_switch_request(ws, &token, trimmed_id, &initial_platform);
        if let Ok(ref parsed) = result {
            if !parsed.is_ok
                && parsed
                    .error
                    .as_ref()
                    .is_some_and(|e| should_fallback_to_credentials_switch(&initial_platform, &e.code))
            {
                result = self.send_switch_request(ws, &token, trimmed_id, ANTIGRAVITY_PLATFORM);
                if matches!(result, Ok(ref fb) if fb.is_ok) {
                    self.prefer_credentials_switch_fallback = true;
                }
            }
        }
        self.switching_account_id = None;

        match result {
            Ok(parsed) => {
                if !parsed.is_ok {
                    let is_unauth = parsed
                        .error
                        .as_ref()
                        .map(|e| e.code == "unauthorized")
                        .unwrap_or(false);
                    self.last_error_message = Some(
                        parsed
                            .error
                            .map(|e| e.message)
                            .unwrap_or_else(|| "Account switch failed".to_string()),
                    );
                    self.emit();
                    if is_unauth {
                        return Err("Session expired — reconnecting…".to_string());
                    }
                    return Ok(());
                }
                self.last_error_message = None;
                self.emit();
                self.refresh_quotas(ws, false)
            }
            Err(SessionOpError::Disconnected(msg)) => {
                self.emit();
                Err(msg)
            }
            Err(SessionOpError::Cancelled) => {
                self.emit();
                Ok(())
            }
            Err(SessionOpError::Timeout(msg) | SessionOpError::Protocol(msg)) => {
                self.last_error_message = Some(msg);
                self.emit();
                Ok(())
            }
        }
    }

    fn stale_or_failed(&self, acc: &AccountDescriptor) -> AccountQuotaState {
        if let Some(prev) = self.cache.get(&acc.id) {
            let mut next = prev.clone();
            next.is_stale = true;
            next.quota_status = "failed".to_string();
            next
        } else {
            empty_account_state(acc, "failed", true)
        }
    }

    fn publish_from_cache(
        &mut self,
        accounts: &[AccountDescriptor],
        current_account_id: Option<&str>,
    ) {
        let mut active: Option<AccountQuotaState> = None;
        let mut others: Vec<AccountQuotaState> = Vec::new();

        for acc in accounts {
            let state = if let Some(cached) = self.cache.get(&acc.id) {
                let mut s = cached.clone();
                s.email = acc.email.clone();
                s.name = acc.name.clone();
                s.is_current = current_account_id == Some(acc.id.as_str()) || acc.is_current;
                s.disabled = acc.disabled;
                s.subscription_tier = acc.subscription_tier.clone();
                s
            } else {
                empty_account_state(acc, "unavailable", false)
            };

            if state.is_current && active.is_none() {
                active = Some(state);
            } else {
                others.push(state);
            }
        }

        quota_extractor::sort_other_accounts(&mut others);
        self.current = OverlaySnapshot {
            state: ConnectionState::Connected,
            server_version: self.current_server.as_ref().and_then(|s| s.version.clone()),
            status_message: None,
            last_synced_at: Some(format_rfc3339_utc(now_utc_ms())),
            active_account: active,
            other_accounts: others,
        };
        self.emit();
    }

    fn apply_config_update(
        &mut self,
        enabled: bool,
        override_dir: Option<String>,
        poll_interval_secs: u64,
        switch_platform: &str,
    ) -> (bool, bool) {
        let enabled_changed = self.enabled != enabled;
        let dir_changed = self.override_dir != override_dir;
        self.enabled = enabled;
        self.override_dir = override_dir;
        self.poll_interval_secs = poll_interval_secs.clamp(
            MIN_POLL_INTERVAL_SECONDS as u64,
            MAX_POLL_INTERVAL_SECONDS as u64,
        );
        let next_platform = switch_platform.trim();
        if !next_platform.is_empty() && next_platform != self.switch_platform {
            self.switch_platform = next_platform.to_string();
            self.prefer_credentials_switch_fallback = false;
        }
        (enabled_changed, dir_changed)
    }

    fn reset_to_disabled(&mut self) {
        self.cache.clear();
        self.current_server = None;
        self.debounce_deadline = None;
        self.is_refreshing = false;
        self.switching_account_id = None;
        self.last_error_message = None;
        self.prefer_credentials_switch_fallback = false;
        self.current = OverlaySnapshot {
            state: ConnectionState::Disconnected,
            server_version: None,
            status_message: Some("Antigravity disabled".to_string()),
            last_synced_at: None,
            active_account: None,
            other_accounts: Vec::new(),
        };
        self.emit();
    }

    fn wait_while_disabled(&mut self) {
        while !self.enabled && !self.shutdown_requested {
            match self.cmd_rx.recv() {
                Ok(MonitorCommand::Shutdown) | Err(_) => {
                    self.shutdown_requested = true;
                    break;
                }
                Ok(MonitorCommand::UpdateConfig {
                    enabled,
                    override_dir,
                    poll_interval_secs,
                    switch_platform,
                }) => {
                    self.apply_config_update(
                        enabled,
                        override_dir,
                        poll_interval_secs,
                        &switch_platform,
                    );
                }
                Ok(MonitorCommand::Refresh { .. } | MonitorCommand::SwitchAccount { .. }) => {}
            }
        }
    }

    fn drain_idle_commands(&mut self) {
        while let Ok(cmd) = self.cmd_rx.try_recv() {
            match cmd {
                MonitorCommand::Shutdown => {
                    self.shutdown_requested = true;
                    break;
                }
                MonitorCommand::UpdateConfig {
                    enabled,
                    override_dir,
                    poll_interval_secs,
                    switch_platform,
                } => {
                    self.apply_config_update(
                        enabled,
                        override_dir,
                        poll_interval_secs,
                        &switch_platform,
                    );
                }
                MonitorCommand::Refresh { .. } | MonitorCommand::SwitchAccount { .. } => {}
            }
        }
    }

    fn sleep_with_commands(&mut self, duration: Duration) {
        let deadline = Instant::now() + duration;
        while Instant::now() < deadline && !self.shutdown_requested {
            let remaining = deadline.saturating_duration_since(Instant::now());
            let step = remaining.min(Duration::from_millis(150));
            match self.cmd_rx.recv_timeout(step) {
                Ok(MonitorCommand::Shutdown) => {
                    self.shutdown_requested = true;
                    break;
                }
                Ok(MonitorCommand::UpdateConfig {
                    enabled,
                    override_dir,
                    poll_interval_secs,
                    switch_platform,
                }) => {
                    let (enabled_changed, dir_changed) = self.apply_config_update(
                        enabled,
                        override_dir,
                        poll_interval_secs,
                        &switch_platform,
                    );
                    if enabled_changed || dir_changed {
                        break;
                    }
                }
                Ok(MonitorCommand::Refresh { .. }) => break,
                Ok(MonitorCommand::SwitchAccount { .. }) => {}
                Err(mpsc::RecvTimeoutError::Timeout) => {}
                Err(mpsc::RecvTimeoutError::Disconnected) => {
                    self.shutdown_requested = true;
                    break;
                }
            }
        }
    }
}

fn should_fallback_to_credentials_switch(attempted_platform: &str, error_code: &str) -> bool {
    attempted_platform.eq_ignore_ascii_case(ANTIGRAVITY_IDE_PLATFORM)
        && error_code.eq_ignore_ascii_case(APP_PATH_NOT_FOUND_CODE)
}

fn backoff_delay(fail_count: usize) -> Duration {
    let idx = fail_count.min(RECONNECT_DELAYS_SECS.len() - 1);
    Duration::from_secs(RECONNECT_DELAYS_SECS[idx])
}

fn build_account_state(
    acc: &AccountDescriptor,
    quota: &QuotaSnapshotPayload,
    force_stale: bool,
) -> AccountQuotaState {
    let (five_hour, weekly, extras) = quota_extractor::extract(&quota.models);
    AccountQuotaState {
        id: acc.id.clone(),
        email: acc.email.clone(),
        name: acc.name.clone(),
        is_current: acc.is_current,
        disabled: acc.disabled,
        subscription_tier: acc.subscription_tier.clone(),
        quota_status: quota.status.clone(),
        updated_at: quota.updated_at.clone(),
        is_stale: quota.is_stale || force_stale,
        is_forbidden: quota.is_forbidden,
        five_hour,
        weekly,
        extra_windows: extras,
    }
}

fn empty_account_state(
    acc: &AccountDescriptor,
    status: &str,
    is_stale: bool,
) -> AccountQuotaState {
    AccountQuotaState {
        id: acc.id.clone(),
        email: acc.email.clone(),
        name: acc.name.clone(),
        is_current: acc.is_current,
        disabled: acc.disabled,
        subscription_tier: acc.subscription_tier.clone(),
        quota_status: status.to_string(),
        updated_at: None,
        is_stale,
        is_forbidden: false,
        five_hour: None,
        weekly: None,
        extra_windows: Vec::new(),
    }
}

fn try_poll_antigravity_via_agy_cli() -> Option<AccountQuotaState> {
    let exe = cli_providers::resolve_antigravity_binary()?;
    let output = Command::new(&exe)
        .args(["usage", "--json"])
        .creation_flags(CREATE_NO_WINDOW)
        .output()
        .ok()?;
    if !output.status.success() {
        return None;
    }
    let stdout = String::from_utf8_lossy(&output.stdout);
    parse_agy_usage_json(&stdout, &format_rfc3339_utc(now_utc_ms()))
}

fn parse_agy_usage_json(raw: &str, updated_at: &str) -> Option<AccountQuotaState> {
    let value: Value = serde_json::from_str(raw.trim()).ok()?;
    if value.get("status").and_then(Value::as_str) != Some("SUCCESS") {
        return None;
    }
    let groups = value
        .get("command")
        .and_then(|c| c.get("data"))
        .and_then(|d| d.get("groups"))
        .and_then(Value::as_array)?;

    let mut five_hour: Option<QuotaWindow> = None;
    let mut weekly: Option<QuotaWindow> = None;
    let mut extra_windows: Vec<QuotaWindow> = Vec::new();

    for group in groups {
        let Some(buckets) = group.get("buckets").and_then(Value::as_array) else {
            continue;
        };
        for bucket in buckets {
            let id = bucket
                .get("id")
                .and_then(Value::as_str)
                .unwrap_or_default()
                .to_string();
            let window_kind = bucket
                .get("window")
                .and_then(Value::as_str)
                .unwrap_or_default()
                .to_ascii_lowercase();
            let fraction = bucket
                .get("remaining_fraction")
                .and_then(Value::as_f64)?;
            let percentage = (fraction * 100.0).round().clamp(0.0, 100.0) as i32;
            let reset_at = bucket
                .get("reset_time")
                .and_then(Value::as_str)
                .map(|s| s.to_string());
            let label = bucket
                .get("name")
                .and_then(Value::as_str)
                .unwrap_or(&id)
                .to_string();
            let qw = QuotaWindow {
                id: id.clone(),
                label,
                percentage,
                reset_at,
                is_exhausted: percentage <= 0,
            };

            let id_lower = id.to_ascii_lowercase();
            if window_kind == "five_hour"
                || window_kind == "5h"
                || id_lower.ends_with("-5h")
                || id_lower.ends_with(":5h")
            {
                if five_hour.is_none() {
                    five_hour = Some(qw);
                } else {
                    extra_windows.push(qw);
                }
            } else if window_kind == "weekly"
                || id_lower.ends_with("-weekly")
                || id_lower.ends_with(":weekly")
            {
                if weekly.is_none() {
                    weekly = Some(qw);
                } else {
                    extra_windows.push(qw);
                }
            } else {
                extra_windows.push(qw);
            }
        }
    }

    if five_hour.is_none() && weekly.is_none() && extra_windows.is_empty() {
        return None;
    }

    Some(AccountQuotaState {
        id: "agy-cli".to_string(),
        email: "Antigravity (CLI)".to_string(),
        name: Some("agy usage".to_string()),
        is_current: true,
        disabled: false,
        subscription_tier: None,
        quota_status: "ready".to_string(),
        updated_at: Some(updated_at.to_string()),
        is_stale: false,
        is_forbidden: false,
        five_hour,
        weekly,
        extra_windows,
    })
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::net::TcpListener;
    use std::sync::{Arc, Mutex};
    use tungstenite::accept;

    #[test]
    fn connects_to_mock_ws_server_loads_quotas_and_switches_account() {
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let port = listener.local_addr().unwrap().port();

        let dir = std::env::temp_dir().join(format!(
            "cockpit_ws_test_{}",
            crate::reset_time::now_utc_ms()
        ));
        std::fs::create_dir_all(&dir).unwrap();
        std::fs::write(
            dir.join("server.json"),
            format!(
                r#"{{"ws_port":{port},"version":"0.9.9","pid":123,"started_at":100,"auth_token":"secret","automation_version":1}}"#
            ),
        )
        .unwrap();

        let switched_flag = Arc::new(Mutex::new(false));
        let switched_srv = Arc::clone(&switched_flag);

        let srv_thread = thread::spawn(move || {
            for _conn in 0..2 {
                let (tcp, _) = listener.accept().unwrap();
                let mut ws = accept(tcp).unwrap();
                loop {
                    let msg = match ws.read() {
                        Ok(Message::Text(t)) => t,
                        Ok(Message::Close(_)) | Err(_) => break,
                        _ => continue,
                    };
                    let val: Value = serde_json::from_str(&msg).unwrap();
                    let kind = val.get("type").and_then(Value::as_str).unwrap_or("");
                    if kind == "request.get_accounts" {
                        let req_id = val["payload"]["request_id"].as_str().unwrap();
                        let is_switched = *switched_srv.lock().unwrap();
                        let resp = serde_json::json!({
                            "type": "response.accounts",
                            "payload": {
                                "request_id": req_id,
                                "current_account_id": if is_switched { "acc-2" } else { "acc-1" },
                                "accounts": [
                                    { "id": "acc-1", "email": "one@test.dev", "is_current": !is_switched },
                                    { "id": "acc-2", "email": "two@test.dev", "is_current": is_switched }
                                ]
                            }
                        });
                        ws.send(Message::Text(resp.to_string().into())).unwrap();
                    } else if kind == "request.automation" {
                        let req_id = val["payload"]["requestId"].as_str().unwrap();
                        let op = val["payload"]["command"]["operation"].as_str().unwrap();
                        if op == "quota" {
                            let acc_id = val["payload"]["command"]["accountId"].as_str().unwrap();
                            let pct = if acc_id == "acc-1" { 82 } else { 95 };
                            let resp = serde_json::json!({
                                "type": "response.automation",
                                "payload": {
                                    "version": 1,
                                    "requestId": req_id,
                                    "status": "ok",
                                    "data": {
                                        "accountId": acc_id,
                                        "quota": {
                                            "status": "ok",
                                            "updatedAt": 1700000000,
                                            "data": {
                                                "models": [
                                                    { "name": "gemini-5h", "percentage": pct, "reset_time": "2099-01-01T05:00:00Z" },
                                                    { "name": "gemini-weekly", "percentage": 70, "reset_time": "2099-01-07T00:00:00Z" }
                                                ]
                                            }
                                        }
                                    }
                                }
                            });
                            ws.send(Message::Text(resp.to_string().into())).unwrap();
                        } else if op == "switch" {
                            *switched_srv.lock().unwrap() = true;
                            let resp = serde_json::json!({
                                "type": "response.automation",
                                "payload": {
                                    "version": 1,
                                    "requestId": req_id,
                                    "status": "ok",
                                    "data": { "effect": "switched", "warnings": [] }
                                }
                            });
                            ws.send(Message::Text(resp.to_string().into())).unwrap();
                        }
                    }
                }
            }
        });

        let updates = Arc::new(Mutex::new(Vec::<MonitorUpdate>::new()));
        let updates_cb = Arc::clone(&updates);

        let mut handle = QuotaMonitorHandle::start(
            true,
            Some(dir.to_string_lossy().into_owned()),
            30,
            ANTIGRAVITY_IDE_PLATFORM.to_string(),
            Box::new(move |upd| {
                updates_cb.lock().unwrap().push(upd);
            }),
        );

        // Wait for initial Connected snapshot with both accounts
        let mut ready = false;
        for _ in 0..50 {
            thread::sleep(Duration::from_millis(50));
            let guard = updates.lock().unwrap();
            if let Some(last) = guard.last() {
                if last.snapshot.state == ConnectionState::Connected
                    && last.snapshot.active_account.as_ref().map(|a| a.id.as_str()) == Some("acc-1")
                    && last.snapshot.other_accounts.len() == 1
                {
                    assert_eq!(
                        last.snapshot
                            .active_account
                            .as_ref()
                            .unwrap()
                            .five_hour
                            .as_ref()
                            .unwrap()
                            .percentage,
                        82
                    );
                    ready = true;
                    break;
                }
            }
        }
        assert!(ready, "Monitor did not reach initial Connected state in time");

        handle.send(MonitorCommand::SwitchAccount {
            account_id: "acc-2".to_string(),
        });

        let mut switched_ok = false;
        for _ in 0..50 {
            thread::sleep(Duration::from_millis(50));
            let guard = updates.lock().unwrap();
            if let Some(last) = guard.last() {
                if last.snapshot.active_account.as_ref().map(|a| a.id.as_str()) == Some("acc-2") {
                    assert_eq!(
                        last.snapshot
                            .active_account
                            .as_ref()
                            .unwrap()
                            .five_hour
                            .as_ref()
                            .unwrap()
                            .percentage,
                        95
                    );
                    switched_ok = true;
                    break;
                }
            }
        }
        assert!(switched_ok, "SwitchAccount did not update active account to acc-2");

        handle.send(MonitorCommand::UpdateConfig {
            enabled: false,
            override_dir: Some(dir.to_string_lossy().into_owned()),
            poll_interval_secs: 30,
            switch_platform: ANTIGRAVITY_IDE_PLATFORM.to_string(),
        });

        let mut disabled_ok = false;
        for _ in 0..50 {
            thread::sleep(Duration::from_millis(50));
            let guard = updates.lock().unwrap();
            if let Some(last) = guard.last() {
                if last.snapshot.state == ConnectionState::Disconnected
                    && last.snapshot.status_message.as_deref() == Some("Antigravity disabled")
                    && last.snapshot.active_account.is_none()
                    && last.snapshot.other_accounts.is_empty()
                {
                    disabled_ok = true;
                    break;
                }
            }
        }
        assert!(disabled_ok, "UpdateConfig(enabled=false) did not pause monitor cleanly");

        handle.send(MonitorCommand::UpdateConfig {
            enabled: true,
            override_dir: Some(dir.to_string_lossy().into_owned()),
            poll_interval_secs: 30,
            switch_platform: ANTIGRAVITY_IDE_PLATFORM.to_string(),
        });

        let mut reenabled_ok = false;
        for _ in 0..50 {
            thread::sleep(Duration::from_millis(50));
            let guard = updates.lock().unwrap();
            if let Some(last) = guard.last() {
                if last.snapshot.state == ConnectionState::Connected
                    && last.snapshot.active_account.as_ref().map(|a| a.id.as_str()) == Some("acc-2")
                {
                    reenabled_ok = true;
                    break;
                }
            }
        }
        assert!(reenabled_ok, "UpdateConfig(enabled=true) did not reconnect monitor");

        handle.shutdown();
        let _ = srv_thread.join();
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn should_fallback_to_credentials_switch_matches_only_ide_app_path_not_found() {
        assert!(should_fallback_to_credentials_switch(
            "antigravity_ide",
            "APP_PATH_NOT_FOUND"
        ));
        assert!(should_fallback_to_credentials_switch(
            "ANTIGRAVITY_IDE",
            "app_path_not_found"
        ));
        assert!(!should_fallback_to_credentials_switch(
            "antigravity",
            "APP_PATH_NOT_FOUND"
        ));
        assert!(!should_fallback_to_credentials_switch(
            "antigravity_ide",
            "unauthorized"
        ));
        assert!(!should_fallback_to_credentials_switch(
            "antigravity_ide",
            "switch_busy"
        ));
        assert!(!should_fallback_to_credentials_switch(
            "antigravity_ide",
            "APP_PATH_MISSING_AFTER_SWITCH"
        ));
    }

    #[test]
    fn monitor_falls_back_to_antigravity_on_app_path_not_found_and_caches_in_session() {
        let listener = TcpListener::bind("127.0.0.1:0").unwrap();
        let port = listener.local_addr().unwrap().port();

        let dir = std::env::temp_dir().join(format!(
            "cockpit_ws_fallback_test_{}",
            crate::reset_time::now_utc_ms()
        ));
        std::fs::create_dir_all(&dir).unwrap();
        std::fs::write(
            dir.join("server.json"),
            format!(
                r#"{{"ws_port":{port},"version":"0.9.9","pid":123,"started_at":100,"auth_token":"secret","automation_version":1}}"#
            ),
        )
        .unwrap();

        let current_acc = Arc::new(Mutex::new("acc-1".to_string()));
        let current_srv = Arc::clone(&current_acc);
        let switch_platforms = Arc::new(Mutex::new(Vec::<String>::new()));
        let switch_platforms_srv = Arc::clone(&switch_platforms);

        let srv_thread = thread::spawn(move || {
            let (tcp, _) = listener.accept().unwrap();
            let mut ws = accept(tcp).unwrap();
            loop {
                let msg = match ws.read() {
                    Ok(Message::Text(t)) => t,
                    Ok(Message::Close(_)) | Err(_) => break,
                    _ => continue,
                };
                let val: Value = serde_json::from_str(&msg).unwrap();
                let kind = val.get("type").and_then(Value::as_str).unwrap_or("");
                if kind == "request.get_accounts" {
                    let req_id = val["payload"]["request_id"].as_str().unwrap();
                    let active = current_srv.lock().unwrap().clone();
                    let resp = serde_json::json!({
                        "type": "response.accounts",
                        "payload": {
                            "request_id": req_id,
                            "current_account_id": active,
                            "accounts": [
                                { "id": "acc-1", "email": "one@test.dev", "is_current": active == "acc-1" },
                                { "id": "acc-2", "email": "two@test.dev", "is_current": active == "acc-2" }
                            ]
                        }
                    });
                    ws.send(Message::Text(resp.to_string().into())).unwrap();
                } else if kind == "request.automation" {
                    let req_id = val["payload"]["requestId"].as_str().unwrap();
                    let op = val["payload"]["command"]["operation"].as_str().unwrap();
                    if op == "quota" {
                        let acc_id = val["payload"]["command"]["accountId"].as_str().unwrap();
                        let pct = if acc_id == "acc-1" { 80 } else { 90 };
                        let resp = serde_json::json!({
                            "type": "response.automation",
                            "payload": {
                                "version": 1,
                                "requestId": req_id,
                                "status": "ok",
                                "data": {
                                    "accountId": acc_id,
                                    "quota": {
                                        "status": "ok",
                                        "updatedAt": 1700000000,
                                        "data": {
                                            "models": [
                                                { "name": "gemini-5h", "percentage": pct, "reset_time": "2099-01-01T05:00:00Z" },
                                                { "name": "gemini-weekly", "percentage": 75, "reset_time": "2099-01-07T00:00:00Z" }
                                            ]
                                        }
                                    }
                                }
                            }
                        });
                        ws.send(Message::Text(resp.to_string().into())).unwrap();
                    } else if op == "switch" {
                        let platform = val["payload"]["command"]["platform"]
                            .as_str()
                            .unwrap()
                            .to_string();
                        let target_id = val["payload"]["command"]["accountId"]
                            .as_str()
                            .unwrap()
                            .to_string();
                        switch_platforms_srv.lock().unwrap().push(platform.clone());
                        let resp = if platform == "antigravity_ide" {
                            serde_json::json!({
                                "type": "response.automation",
                                "payload": {
                                    "version": 1,
                                    "requestId": req_id,
                                    "status": "error",
                                    "code": "APP_PATH_NOT_FOUND",
                                    "message": "Укажите путь к клиенту в Cockpit Tools и повторите переключение"
                                }
                            })
                        } else {
                            *current_srv.lock().unwrap() = target_id;
                            serde_json::json!({
                                "type": "response.automation",
                                "payload": {
                                    "version": 1,
                                    "requestId": req_id,
                                    "status": "ok",
                                    "data": { "effect": "client_credentials_applied", "warnings": [] }
                                }
                            })
                        };
                        ws.send(Message::Text(resp.to_string().into())).unwrap();
                    }
                }
            }
        });

        let updates = Arc::new(Mutex::new(Vec::<MonitorUpdate>::new()));
        let updates_cb = Arc::clone(&updates);

        let mut handle = QuotaMonitorHandle::start(
            true,
            Some(dir.to_string_lossy().into_owned()),
            30,
            ANTIGRAVITY_IDE_PLATFORM.to_string(),
            Box::new(move |upd| {
                updates_cb.lock().unwrap().push(upd);
            }),
        );

        let mut ready = false;
        for _ in 0..50 {
            thread::sleep(Duration::from_millis(50));
            let guard = updates.lock().unwrap();
            if let Some(last) = guard.last() {
                if last.snapshot.state == ConnectionState::Connected
                    && last.snapshot.active_account.as_ref().map(|a| a.id.as_str()) == Some("acc-1")
                    && last.snapshot.other_accounts.len() == 1
                {
                    ready = true;
                    break;
                }
            }
        }
        assert!(ready, "Monitor did not reach initial Connected state in time");

        handle.send(MonitorCommand::SwitchAccount {
            account_id: "acc-2".to_string(),
        });

        let mut switched_to_2 = false;
        for _ in 0..60 {
            thread::sleep(Duration::from_millis(50));
            let guard = updates.lock().unwrap();
            if let Some(last) = guard.last() {
                if last.snapshot.active_account.as_ref().map(|a| a.id.as_str()) == Some("acc-2")
                    && last.switching_account_id.is_none()
                    && last.last_error_message.is_none()
                {
                    switched_to_2 = true;
                    break;
                }
            }
        }
        assert!(
            switched_to_2,
            "Fallback switch to acc-2 did not succeed without error"
        );

        handle.send(MonitorCommand::SwitchAccount {
            account_id: "acc-1".to_string(),
        });

        let mut switched_back_to_1 = false;
        for _ in 0..60 {
            thread::sleep(Duration::from_millis(50));
            let guard = updates.lock().unwrap();
            if let Some(last) = guard.last() {
                if last.snapshot.active_account.as_ref().map(|a| a.id.as_str()) == Some("acc-1")
                    && last.switching_account_id.is_none()
                    && last.last_error_message.is_none()
                {
                    switched_back_to_1 = true;
                    break;
                }
            }
        }
        assert!(switched_back_to_1, "Second switch back to acc-1 failed");

        assert_eq!(
            *switch_platforms.lock().unwrap(),
            vec![
                "antigravity_ide".to_string(),
                "antigravity".to_string(),
                "antigravity".to_string()
            ]
        );

        handle.shutdown();
        let _ = srv_thread.join();
        let _ = std::fs::remove_dir_all(&dir);
    }

    #[test]
    fn parses_agy_usage_json_into_quota_windows() {
        let raw = r#"{"status":"SUCCESS","command":{"data":{"groups":[
            {"name":"Gemini","buckets":[
                {"id":"gemini-weekly","name":"Weekly","window":"weekly","remaining_fraction":0.5,"reset_time":"2026-12-22T13:04:50Z"},
                {"id":"gemini-5h","name":"5h","window":"5h","remaining_fraction":1,"reset_time":"2026-12-21T22:54:28Z"}]},
            {"name":"3p","buckets":[
                {"id":"3p-5h","name":"5h","window":"5h","remaining_fraction":0.0}]}]}}}"#;
        let account = parse_agy_usage_json(raw, "2026-12-21T00:00:00Z").expect("parsed");
        assert_eq!(account.weekly.as_ref().unwrap().percentage, 50);
        assert_eq!(account.five_hour.as_ref().unwrap().percentage, 100);
        assert_eq!(account.extra_windows.len(), 1);
        assert!(account.extra_windows[0].is_exhausted);
        assert!(parse_agy_usage_json(r#"{"status":"ERROR"}"#, "x").is_none());
    }
}
