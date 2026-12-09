use std::fs;
use std::io;
use std::path::{Path, PathBuf};
use std::process::Command;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::mpsc::{self, Receiver, Sender, TryRecvError};
use std::sync::{Arc, Mutex};
use std::thread::{self, JoinHandle};
use std::time::Duration;
use windows_sys::Win32::Foundation::{
    CloseHandle, GetLastError, ERROR_PIPE_CONNECTED, GENERIC_READ, GENERIC_WRITE, HANDLE,
    INVALID_HANDLE_VALUE,
};
use windows_sys::Win32::Storage::FileSystem::{
    CreateFileW, ReadFile, WriteFile, FILE_ATTRIBUTE_NORMAL, OPEN_EXISTING, PIPE_ACCESS_DUPLEX,
};
use windows_sys::Win32::System::Pipes::{
    ConnectNamedPipe, CreateNamedPipeW, DisconnectNamedPipe, PeekNamedPipe, PIPE_READMODE_BYTE,
    PIPE_TYPE_BYTE, PIPE_WAIT,
};

use crate::ipc::{AnchorRect, HostToUiMessage, UiToHostMessage};

static EMBEDDED_UI_BYTES: &[u8] = include_bytes!(concat!(env!("OUT_DIR"), "/embedded_ui.bin"));
const EMBEDDED_UI_HASH: &str = env!("COCKPIT_EMBED_UI_HASH");
const HOST_APP_VERSION: &str = env!("COCKPIT_APP_VERSION");

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum UiMode {
    Popup,
    Dashboard,
    Appearance,
}

impl UiMode {
    pub fn as_arg(self) -> &'static str {
        match self {
            UiMode::Popup => "popup",
            UiMode::Dashboard => "dashboard",
            UiMode::Appearance => "appearance",
        }
    }
}

pub struct UiHostBridge {
    pipe_name: String,
    config_path: PathBuf,
    explicit_ui_exe: Option<PathBuf>,
    stop_flag: Arc<AtomicBool>,
    listener_done: Arc<AtomicBool>,
    connected: Arc<AtomicBool>,
    out_tx: Sender<HostToUiMessage>,
    latest_state: Arc<Mutex<Option<HostToUiMessage>>>,
    pending_show: Arc<Mutex<Option<HostToUiMessage>>>,
    listener_join: Option<JoinHandle<()>>,
}

impl UiHostBridge {
    pub fn start(
        pipe_name: String,
        config_path: PathBuf,
        explicit_ui_exe: Option<PathBuf>,
        on_ui_message: Box<dyn Fn(UiToHostMessage) + Send + Sync>,
    ) -> Self {
        let stop_flag = Arc::new(AtomicBool::new(false));
        let listener_done = Arc::new(AtomicBool::new(false));
        let connected = Arc::new(AtomicBool::new(false));
        let (out_tx, out_rx) = mpsc::channel::<HostToUiMessage>();
        let latest_state = Arc::new(Mutex::new(None));
        let pending_show = Arc::new(Mutex::new(None));

        let pipe_name_bg = pipe_name.clone();
        let stop_bg = Arc::clone(&stop_flag);
        let done_bg = Arc::clone(&listener_done);
        let conn_bg = Arc::clone(&connected);
        let state_bg = Arc::clone(&latest_state);
        let pending_bg = Arc::clone(&pending_show);
        let cb = Arc::new(on_ui_message);

        let listener_join = thread::Builder::new()
            .name("cockpit-ipc-pipe".into())
            .spawn(move || {
                pipe_server_loop(
                    &pipe_name_bg,
                    stop_bg,
                    conn_bg,
                    out_rx,
                    state_bg,
                    pending_bg,
                    cb,
                );
                done_bg.store(true, Ordering::Release);
            })
            .expect("spawn ipc pipe listener");

        Self {
            pipe_name,
            config_path,
            explicit_ui_exe,
            stop_flag,
            listener_done,
            connected,
            out_tx,
            latest_state,
            pending_show,
            listener_join: Some(listener_join),
        }
    }

    pub fn is_connected(&self) -> bool {
        self.connected.load(Ordering::Acquire)
    }

    pub fn set_latest_state(&self, state_msg: HostToUiMessage) {
        if let Ok(mut guard) = self.latest_state.lock() {
            *guard = Some(state_msg.clone());
        }
        let _ = self.send_message(&state_msg);
    }

    pub fn send_message(&self, msg: &HostToUiMessage) -> bool {
        if !self.is_connected() {
            return false;
        }
        self.out_tx.send(msg.clone()).is_ok()
    }

    pub fn show_ui(&self, mode: UiMode, anchor: Option<AnchorRect>) -> bool {
        let show_msg = match mode {
            UiMode::Popup => {
                let state_opt = self.latest_state.lock().ok().and_then(|g| g.clone());
                match state_opt {
                    Some(HostToUiMessage::State {
                        snapshot,
                        is_refreshing,
                        switching_account_id,
                        last_error_message,
                        color_levels,
                        show_context_bar,
                        session_context,
                        ..
                    }) => HostToUiMessage::ShowPopup {
                        anchor: anchor.clone(),
                        snapshot: Some(snapshot),
                        is_refreshing,
                        switching_account_id,
                        last_error_message,
                        color_levels,
                        show_context_bar,
                        session_context,
                    },
                    _ => HostToUiMessage::ShowPopup {
                        anchor: anchor.clone(),
                        snapshot: None,
                        is_refreshing: None,
                        switching_account_id: None,
                        last_error_message: None,
                        color_levels: None,
                        show_context_bar: None,
                        session_context: None,
                    },
                }
            }
            UiMode::Dashboard => HostToUiMessage::ShowDashboard,
            UiMode::Appearance => {
                let autostart_enabled = self
                    .latest_state
                    .lock()
                    .ok()
                    .and_then(|g| g.clone())
                    .and_then(|msg| match msg {
                        HostToUiMessage::State {
                            autostart_enabled, ..
                        } => autostart_enabled,
                        _ => None,
                    });
                HostToUiMessage::ShowAppearance {
                    anchor: anchor.clone(),
                    autostart_enabled,
                }
            }
        };

        if self.is_connected() && self.send_message(&show_msg) {
            return true;
        }

        if let Ok(mut p) = self.pending_show.lock() {
            *p = pending_show_for_cold_spawn(mode, show_msg);
        }
        self.spawn_ui_helper(mode, anchor)
    }

    pub fn hide_popup(&self) {
        if self.is_connected() {
            let _ = self.send_message(&HostToUiMessage::HidePopup);
        }
    }

    fn spawn_ui_helper(&self, mode: UiMode, anchor: Option<AnchorRect>) -> bool {
        let Some(exe) = resolve_ui_exe(self.explicit_ui_exe.as_deref()) else {
            return false;
        };
        let mut cmd = Command::new(&exe);
        cmd.arg("--ui-host")
            .arg("--mode")
            .arg(mode.as_arg())
            .arg("--pipe")
            .arg(&self.pipe_name)
            .arg("--config")
            .arg(&self.config_path)
            .arg("--idle-exit-seconds")
            .arg("25");
        if let Some(a) = anchor {
            cmd.arg("--anchor").arg(format!(
                "{},{},{},{},{:.3}",
                a.left, a.top, a.right, a.bottom, a.scale
            ));
        }
        cmd.spawn().is_ok()
    }

    pub fn shutdown(&mut self) {
        self.stop_flag.store(true, Ordering::Release);
        let _ = self.out_tx.send(HostToUiMessage::Shutdown);
        if let Some(handle) = self.listener_join.take() {
            for _ in 0..80 {
                if self.listener_done.load(Ordering::Acquire) {
                    break;
                }
                wake_named_pipe(&self.pipe_name);
                thread::sleep(Duration::from_millis(15));
            }
            let _ = handle.join();
        }
    }
}

impl Drop for UiHostBridge {
    fn drop(&mut self) {
        self.shutdown();
    }
}

pub fn resolve_ui_exe(explicit_override: Option<&Path>) -> Option<PathBuf> {
    if let Some(p) = explicit_override {
        if p.is_file() {
            return Some(p.to_path_buf());
        }
    }

    if let Ok(current_exe) = std::env::current_exe() {
        if let Some(exe_dir) = current_exe.parent() {
            for candidate in ["CockpitOverlay.UI.exe", "CockpitOverlay.exe"] {
                let p = exe_dir.join(candidate);
                if p.is_file() && p != current_exe {
                    return Some(p);
                }
            }
        }
    }

    extract_embedded_ui_exe()
}

fn extract_embedded_ui_exe() -> Option<PathBuf> {
    if EMBEDDED_UI_BYTES.is_empty() {
        return None;
    }

    let base_root = std::env::var_os("LOCALAPPDATA")
        .map(PathBuf::from)
        .unwrap_or_else(std::env::temp_dir)
        .join("CockpitOverlay");
    let dir_name = format!("ui-{HOST_APP_VERSION}-{EMBEDDED_UI_HASH}");
    let cache_dir = base_root.join(&dir_name);
    let target = cache_dir.join("CockpitOverlay.UI.exe");

    if let Ok(meta) = fs::metadata(&target) {
        if meta.is_file() && meta.len() == EMBEDDED_UI_BYTES.len() as u64 {
            return Some(target);
        }
    }

    if fs::create_dir_all(&cache_dir).is_err() {
        return None;
    }
    let tmp = cache_dir.join("CockpitOverlay.UI.exe.tmp");
    if fs::write(&tmp, EMBEDDED_UI_BYTES).is_err() {
        let _ = fs::remove_file(&tmp);
        return None;
    }
    if fs::rename(&tmp, &target).is_err() {
        let _ = fs::remove_file(&tmp);
        if target.is_file() {
            return Some(target);
        }
        return None;
    }

    // Best-effort cleanup of stale ui-* cache directories from previous versions
    if let Ok(entries) = fs::read_dir(&base_root) {
        for entry in entries.flatten() {
            let p = entry.path();
            if !p.is_dir() {
                continue;
            }
            if let Some(name) = p.file_name().and_then(|n| n.to_str()) {
                if name.starts_with("ui-") && name != dir_name {
                    let _ = fs::remove_dir_all(&p);
                }
            }
        }
    }

    Some(target)
}

fn pending_show_for_cold_spawn(mode: UiMode, show_msg: HostToUiMessage) -> Option<HostToUiMessage> {
    match mode {
        UiMode::Popup => Some(show_msg),
        UiMode::Dashboard | UiMode::Appearance => None,
    }
}

fn pipe_server_loop(
    pipe_name: &str,
    stop_flag: Arc<AtomicBool>,
    connected: Arc<AtomicBool>,
    out_rx: Receiver<HostToUiMessage>,
    latest_state: Arc<Mutex<Option<HostToUiMessage>>>,
    pending_show: Arc<Mutex<Option<HostToUiMessage>>>,
    on_ui_message: Arc<Box<dyn Fn(UiToHostMessage) + Send + Sync>>,
) {
    let full_pipe = to_wide(&format!(r"\\.\pipe\{pipe_name}"));

    while !stop_flag.load(Ordering::Acquire) {
        let pipe = unsafe {
            CreateNamedPipeW(
                full_pipe.as_ptr(),
                PIPE_ACCESS_DUPLEX,
                PIPE_TYPE_BYTE | PIPE_READMODE_BYTE | PIPE_WAIT,
                1,
                65536,
                65536,
                0,
                std::ptr::null(),
            )
        };
        if pipe == INVALID_HANDLE_VALUE || pipe.is_null() {
            thread::sleep(Duration::from_millis(100));
            continue;
        }

        let client_ok = unsafe {
            ConnectNamedPipe(pipe, std::ptr::null_mut()) != 0
                || GetLastError() == ERROR_PIPE_CONNECTED
        };
        if !client_ok || stop_flag.load(Ordering::Acquire) {
            unsafe {
                DisconnectNamedPipe(pipe);
                CloseHandle(pipe);
            }
            continue;
        }

        // Discard stale queued messages from before this connection
        while out_rx.try_recv().is_ok() {}
        connected.store(true, Ordering::Release);

        if let Ok(guard) = latest_state.lock() {
            if let Some(ref st) = *guard {
                let _ = write_ndjson_line(pipe, st);
            }
        }
        if let Ok(mut pending) = pending_show.lock() {
            if let Some(msg) = pending.take() {
                let _ = write_ndjson_line(pipe, &msg);
            }
        }

        let mut buf = [0u8; 4096];
        let mut line_acc = Vec::<u8>::with_capacity(1024);

        'session: while !stop_flag.load(Ordering::Acquire) {
            // 1. Drain outbound messages first
            loop {
                match out_rx.try_recv() {
                    Ok(msg) => {
                        let is_shutdown = matches!(msg, HostToUiMessage::Shutdown);
                        if write_ndjson_line(pipe, &msg).is_err() || is_shutdown {
                            break 'session;
                        }
                    }
                    Err(TryRecvError::Empty) => break,
                    Err(TryRecvError::Disconnected) => break 'session,
                }
            }

            // 2. Non-blocking peek before ReadFile so we never block on synchronous pipe handle
            let mut avail = 0u32;
            let peek_ok = unsafe {
                PeekNamedPipe(
                    pipe,
                    std::ptr::null_mut(),
                    0,
                    std::ptr::null_mut(),
                    &mut avail,
                    std::ptr::null_mut(),
                )
            };
            if peek_ok == 0 {
                break 'session;
            }

            if avail > 0 {
                let to_read = (avail as usize).min(buf.len()) as u32;
                let mut bytes_read = 0u32;
                let rok = unsafe {
                    ReadFile(
                        pipe,
                        buf.as_mut_ptr(),
                        to_read,
                        &mut bytes_read,
                        std::ptr::null_mut(),
                    )
                };
                if rok == 0 || bytes_read == 0 {
                    break 'session;
                }

                for &b in &buf[..bytes_read as usize] {
                    if b == b'\n' {
                        if let Ok(line) = std::str::from_utf8(&line_acc) {
                            let trimmed = line.trim();
                            if !trimmed.is_empty() {
                                if let Ok(msg) = serde_json::from_str::<UiToHostMessage>(trimmed) {
                                    if matches!(msg, UiToHostMessage::Hello { .. }) {
                                        if let Ok(guard) = latest_state.lock() {
                                            if let Some(ref st) = *guard {
                                                let _ = write_ndjson_line(pipe, st);
                                            }
                                        }
                                    }
                                    on_ui_message(msg);
                                }
                            }
                        }
                        line_acc.clear();
                    } else if b != b'\r' {
                        line_acc.push(b);
                    }
                }
            } else {
                match out_rx.recv_timeout(Duration::from_millis(15)) {
                    Ok(msg) => {
                        let is_shutdown = matches!(msg, HostToUiMessage::Shutdown);
                        if write_ndjson_line(pipe, &msg).is_err() || is_shutdown {
                            break 'session;
                        }
                    }
                    Err(mpsc::RecvTimeoutError::Timeout) => {}
                    Err(mpsc::RecvTimeoutError::Disconnected) => break 'session,
                }
            }
        }

        connected.store(false, Ordering::Release);
        unsafe {
            DisconnectNamedPipe(pipe);
            CloseHandle(pipe);
        }
    }
}

fn write_ndjson_line(pipe: HANDLE, msg: &HostToUiMessage) -> io::Result<()> {
    let mut json = serde_json::to_string(msg)
        .map_err(|e| io::Error::new(io::ErrorKind::InvalidData, e))?;
    json.push('\n');
    let bytes = json.as_bytes();
    let mut offset = 0usize;
    while offset < bytes.len() {
        let mut written = 0u32;
        let ok = unsafe {
            WriteFile(
                pipe,
                bytes[offset..].as_ptr(),
                (bytes.len() - offset) as u32,
                &mut written,
                std::ptr::null_mut(),
            )
        };
        if ok == 0 {
            return Err(io::Error::last_os_error());
        }
        if written == 0 {
            return Err(io::Error::new(io::ErrorKind::WriteZero, "pipe write zero"));
        }
        offset += written as usize;
    }
    Ok(())
}

fn wake_named_pipe(pipe_name: &str) {
    let full = to_wide(&format!(r"\\.\pipe\{pipe_name}"));
    unsafe {
        let h = CreateFileW(
            full.as_ptr(),
            GENERIC_READ | GENERIC_WRITE,
            0,
            std::ptr::null(),
            OPEN_EXISTING,
            FILE_ATTRIBUTE_NORMAL,
            std::ptr::null_mut(),
        );
        if h != INVALID_HANDLE_VALUE && !h.is_null() {
            CloseHandle(h);
        }
    }
}

fn to_wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(std::iter::once(0)).collect()
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::ipc::{ConnectionState, OverlaySnapshot};

    #[test]
    fn named_pipe_bridge_exchanges_hello_and_state() {
        let pipe_name = format!(
            "CockpitOverlay.RustIpcTest.{}",
            crate::reset_time::now_utc_ms()
        );
        let (tx, rx) = mpsc::channel();
        let mut bridge = UiHostBridge::start(
            pipe_name.clone(),
            PathBuf::from("cockpit-overlay.json"),
            None,
            Box::new(move |msg| {
                let _ = tx.send(msg);
            }),
        );

        bridge.set_latest_state(HostToUiMessage::State {
            snapshot: OverlaySnapshot {
                state: ConnectionState::Connected,
                server_version: Some("0.5.3".into()),
                status_message: None,
                last_synced_at: None,
                active_account: None,
                other_accounts: vec![],
            },
            is_refreshing: Some(false),
            switching_account_id: None,
            last_error_message: None,
            color_levels: Some(true),
            show_context_bar: Some(true),
            session_context: None,
            autostart_enabled: Some(false),
        });

        let full = to_wide(&format!(r"\\.\pipe\{pipe_name}"));
        let mut client_handle: HANDLE = INVALID_HANDLE_VALUE;
        for _ in 0..40 {
            let h = unsafe {
                CreateFileW(
                    full.as_ptr(),
                    GENERIC_READ | GENERIC_WRITE,
                    0,
                    std::ptr::null(),
                    OPEN_EXISTING,
                    FILE_ATTRIBUTE_NORMAL,
                    std::ptr::null_mut(),
                )
            };
            if h != INVALID_HANDLE_VALUE && !h.is_null() {
                client_handle = h;
                break;
            }
            thread::sleep(Duration::from_millis(25));
        }
        assert!(
            client_handle != INVALID_HANDLE_VALUE && !client_handle.is_null(),
            "failed to connect test client to named pipe"
        );

        let hello = format!(
            "{}\n",
            serde_json::to_string(&UiToHostMessage::Hello {
                mode: Some("popup".into())
            })
            .unwrap()
        );
        let mut written = 0u32;
        let ok = unsafe {
            WriteFile(
                client_handle,
                hello.as_ptr(),
                hello.len() as u32,
                &mut written,
                std::ptr::null_mut(),
            )
        };
        assert!(ok != 0);

        let got = rx
            .recv_timeout(Duration::from_secs(2))
            .expect("bridge should receive hello");
        assert_eq!(
            got,
            UiToHostMessage::Hello {
                mode: Some("popup".into())
            }
        );

        let mut buf = [0u8; 4096];
        let mut read = 0u32;
        let rok = unsafe {
            ReadFile(
                client_handle,
                buf.as_mut_ptr(),
                buf.len() as u32,
                &mut read,
                std::ptr::null_mut(),
            )
        };
        assert!(rok != 0 && read > 0);
        let line = std::str::from_utf8(&buf[..read as usize])
            .unwrap()
            .lines()
            .next()
            .unwrap();
        let parsed: HostToUiMessage = serde_json::from_str(line).unwrap();
        assert!(matches!(parsed, HostToUiMessage::State { .. }));

        unsafe {
            CloseHandle(client_handle);
        }
        bridge.shutdown();
    }

    #[test]
    fn cold_spawn_skips_redundant_pending_show_for_dashboard_and_appearance() {
        assert!(pending_show_for_cold_spawn(
            UiMode::Popup,
            HostToUiMessage::ShowPopup {
                anchor: None,
                snapshot: None,
                is_refreshing: None,
                switching_account_id: None,
                last_error_message: None,
                color_levels: None,
                show_context_bar: None,
                session_context: None,
            }
        )
        .is_some());

        assert!(pending_show_for_cold_spawn(UiMode::Dashboard, HostToUiMessage::ShowDashboard).is_none());
        assert!(pending_show_for_cold_spawn(
            UiMode::Appearance,
            HostToUiMessage::ShowAppearance {
                anchor: None,
                autostart_enabled: Some(true),
            }
        )
        .is_none());
    }
}
