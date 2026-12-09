use std::cell::RefCell;
use std::collections::HashMap;
use std::rc::Rc;
use std::sync::atomic::{AtomicBool, Ordering};
use windows_sys::Win32::Foundation::{HWND, LPARAM, LRESULT, WPARAM};
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::UI::Shell::{
    Shell_NotifyIconW, NIF_ICON, NIF_MESSAGE, NIF_TIP, NIM_ADD, NIM_DELETE, NIM_MODIFY,
    NOTIFYICONDATAW,
};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    CopyIcon, CreateIconFromResourceEx, CreateWindowExW, DefWindowProcW, DestroyIcon,
    DestroyWindow, GetSystemMetrics, LoadIconW, RegisterClassExW, RegisterWindowMessageW,
    IDI_APPLICATION, LR_DEFAULTCOLOR, SM_CXSMICON, SM_CYSMICON, WM_APP, WM_LBUTTONUP, WM_RBUTTONUP,
    WNDCLASSEXW,
};

use crate::ipc::{
    ConnectionState, ExternalProviderSnapshot, ExternalProviderStatus, OverlaySnapshot,
};
use crate::reset_time::{format_compact, now_utc_ms, parse_reset_time};
use crate::updater::{UpdateSnapshot, UpdateStatus};

const CLASS_NAME: &str = "CockpitOverlayTrayHost";
const WM_TRAYICON: u32 = WM_APP + 1;
const TRAY_ICON_ID: u32 = 1;

static APP_ICO_BYTES: &[u8] = include_bytes!("../../Assets/app.ico");
static CLASS_REGISTERED: AtomicBool = AtomicBool::new(false);

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum TrayEvent {
    TogglePopup,
    MenuOpened,
}

thread_local! {
    static TRAY_INSTANCES: RefCell<HashMap<isize, Rc<RefCell<TrayInner>>>> = RefCell::new(HashMap::new());
    static PENDING_TRAY_EVENTS: RefCell<Vec<TrayEvent>> = const { RefCell::new(Vec::new()) };
}

pub fn drain_tray_events() -> Vec<TrayEvent> {
    PENDING_TRAY_EVENTS.with(|q| std::mem::take(&mut *q.borrow_mut()))
}

struct TrayInner {
    hwnd: isize,
    hicon: isize,
    taskbar_created_msg: u32,
    app_version: String,
    tooltip_text: String,
    update_tooltip_badge: Option<String>,
}

pub struct TrayIcon {
    inner: Rc<RefCell<TrayInner>>,
}

impl TrayIcon {
    pub fn new(app_version: &str) -> Self {
        ensure_class_registered();

        let taskbar_msg_name = to_wide("TaskbarCreated");
        let taskbar_created_msg = unsafe { RegisterWindowMessageW(taskbar_msg_name.as_ptr()) };

        let cls = to_wide(CLASS_NAME);
        let empty = to_wide("");
        let hinst = unsafe { GetModuleHandleW(std::ptr::null()) };
        let hwnd = unsafe {
            CreateWindowExW(
                0,
                cls.as_ptr(),
                empty.as_ptr(),
                0,
                0,
                0,
                0,
                0,
                std::ptr::null_mut(),
                std::ptr::null_mut(),
                hinst,
                std::ptr::null(),
            )
        } as isize;

        let hicon = load_app_icon_handle();
        let initial_tip = truncate_tooltip(&format!("CockpitOverlay v{app_version}"));

        let inner = Rc::new(RefCell::new(TrayInner {
            hwnd,
            hicon,
            taskbar_created_msg,
            app_version: app_version.to_string(),
            tooltip_text: initial_tip,
            update_tooltip_badge: None,
        }));

        if hwnd != 0 {
            TRAY_INSTANCES.with(|m| m.borrow_mut().insert(hwnd, Rc::clone(&inner)));
            inner.borrow().add_or_update_tray_icon(true);
        }

        Self { inner }
    }

    pub fn set_update_snapshot(&self, snap: &UpdateSnapshot) {
        self.inner.borrow_mut().update_tooltip_badge = update_tooltip_badge(snap);
    }

    pub fn update_state(
        &self,
        antigravity_enabled: bool,
        snapshot: &OverlaySnapshot,
        external_providers: &[ExternalProviderSnapshot],
        is_refreshing: bool,
    ) {
        let mut inner = self.inner.borrow_mut();
        let summary = build_tray_summary(
            &inner.app_version,
            antigravity_enabled,
            snapshot,
            external_providers,
            is_refreshing,
            inner.update_tooltip_badge.as_deref(),
        );

        if inner.tooltip_text != summary.tooltip_text {
            inner.tooltip_text = summary.tooltip_text;
            if inner.hwnd != 0 {
                inner.update_tooltip();
            }
        }
    }
}

impl Drop for TrayIcon {
    fn drop(&mut self) {
        let hwnd = {
            let mut inner = self.inner.borrow_mut();
            let h = inner.hwnd;
            if h != 0 {
                let nid = inner.create_nid(0, 0, "");
                unsafe {
                    Shell_NotifyIconW(NIM_DELETE, &nid);
                }
                inner.hwnd = 0;
            }
            let ico = inner.hicon;
            inner.hicon = 0;
            if ico != 0 {
                unsafe {
                    DestroyIcon(ico as _);
                }
            }
            h
        };
        if hwnd != 0 {
            TRAY_INSTANCES.with(|m| m.borrow_mut().remove(&hwnd));
            unsafe {
                DestroyWindow(hwnd as _);
            }
        }
    }
}

pub fn update_tooltip_badge(snap: &UpdateSnapshot) -> Option<String> {
    match &snap.status {
        UpdateStatus::Available { version, .. } => Some(format!("Update v{version} available")),
        UpdateStatus::Downloading { version, .. } => Some(format!("Downloading v{version}…")),
        UpdateStatus::ReadyToInstall { version, .. } => Some(format!("Update v{version} ready")),
        _ => None,
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
struct TraySummary {
    refresh_enabled: bool,
    tooltip_text: String,
}

fn build_tray_summary(
    app_version: &str,
    antigravity_enabled: bool,
    snapshot: &OverlaySnapshot,
    external_providers: &[ExternalProviderSnapshot],
    is_refreshing: bool,
    update_badge: Option<&str>,
) -> TraySummary {
    let mut summary = build_tray_summary_inner(
        app_version,
        antigravity_enabled,
        snapshot,
        external_providers,
        is_refreshing,
    );
    if let Some(badge) = update_badge.map(str::trim).filter(|s| !s.is_empty()) {
        summary.tooltip_text = truncate_tooltip(&format!("{}\n{badge}", summary.tooltip_text));
    }
    summary
}

fn build_tray_summary_inner(
    app_version: &str,
    antigravity_enabled: bool,
    snapshot: &OverlaySnapshot,
    external_providers: &[ExternalProviderSnapshot],
    is_refreshing: bool,
) -> TraySummary {
    let any_ext_visible = external_providers.iter().any(|p| p.is_visible());
    let any_ext_refreshing = external_providers.iter().any(|p| p.is_refreshing);
    let refresh_enabled = ((antigravity_enabled && snapshot.state == ConnectionState::Connected)
        || any_ext_visible)
        && !(antigravity_enabled && is_refreshing)
        && !any_ext_refreshing;

    let mut tip_extra_parts = Vec::new();
    for ext in external_providers {
        if !ext.is_visible() || !ext.has_quotas() {
            continue;
        }
        let mut tip_parts = Vec::new();
        if let Some(ref w) = ext.five_hour {
            tip_parts.push(format!("5h {}%", w.percentage));
        }
        if let Some(ref w) = ext.weekly {
            tip_parts.push(format!("W {}%", w.percentage));
        }
        if tip_parts.is_empty() {
            if let Some(ex) = ext.extra_windows.first() {
                tip_parts.push(format!("{} {}%", ex.label, ex.percentage));
            }
        }
        if !tip_parts.is_empty() {
            tip_extra_parts.push(format!("{}: {}", ext.display_name, tip_parts.join(" ")));
        }
    }

    if !antigravity_enabled {
        if !tip_extra_parts.is_empty() {
            let tooltip_text = truncate_tooltip(&format!(
                "CockpitOverlay v{app_version}\n{}",
                tip_extra_parts.join(" | ")
            ));
            return TraySummary {
                refresh_enabled,
                tooltip_text,
            };
        }

        if let Some(first_vis) = external_providers.iter().find(|p| p.is_visible()) {
            let status = match first_vis.status {
                ExternalProviderStatus::Loading => "loading…",
                ExternalProviderStatus::SignedOut => "signed out",
                ExternalProviderStatus::Error => "error",
                ExternalProviderStatus::Unsupported => "no limits",
                ExternalProviderStatus::Ready => "ready",
                _ => "unavailable",
            };
            return TraySummary {
                refresh_enabled,
                tooltip_text: truncate_tooltip(&format!(
                    "CockpitOverlay v{app_version} — {}: {status}",
                    first_vis.display_name
                )),
            };
        }

        return TraySummary {
            refresh_enabled,
            tooltip_text: truncate_tooltip(&format!(
                "CockpitOverlay v{app_version} — no providers enabled"
            )),
        };
    }

    let base_tip = if snapshot.state != ConnectionState::Connected {
        format!(
            "CockpitOverlay v{app_version} — {}",
            snapshot.status_message.as_deref().unwrap_or("offline")
        )
    } else if let Some(ref active) = snapshot.active_account {
        let now = now_utc_ms();
        let s5 = active
            .five_hour
            .as_ref()
            .map(|w| {
                let cd = format_compact(parse_reset_time(w.reset_at.as_deref()), now);
                format!("5h: {}% ({cd})", w.percentage)
            })
            .unwrap_or_else(|| "5h: —".to_string());
        let sw = active
            .weekly
            .as_ref()
            .map(|w| {
                let cd = format_compact(parse_reset_time(w.reset_at.as_deref()), now);
                format!("Week: {}% ({cd})", w.percentage)
            })
            .unwrap_or_else(|| "Week: —".to_string());
        format!("{}\n{s5} | {sw}", active.email)
    } else {
        "CockpitOverlay — no accounts".to_string()
    };

    let tooltip_text = if tip_extra_parts.is_empty() {
        truncate_tooltip(&base_tip)
    } else {
        truncate_tooltip(&format!("{base_tip}\n{}", tip_extra_parts.join(" | ")))
    };

    TraySummary {
        refresh_enabled,
        tooltip_text,
    }
}

impl TrayInner {
    fn add_or_update_tray_icon(&self, add: bool) {
        if self.hwnd == 0 {
            return;
        }
        let nid = self.create_nid(
            NIF_MESSAGE | NIF_ICON | NIF_TIP,
            self.hicon,
            &self.tooltip_text,
        );
        unsafe {
            let ok = Shell_NotifyIconW(if add { NIM_ADD } else { NIM_MODIFY }, &nid);
            if ok == 0 && add {
                Shell_NotifyIconW(NIM_MODIFY, &nid);
            }
        }
    }

    fn update_tooltip(&self) {
        let nid = self.create_nid(NIF_TIP, 0, &self.tooltip_text);
        unsafe {
            Shell_NotifyIconW(NIM_MODIFY, &nid);
        }
    }

    fn create_nid(&self, flags: u32, hicon: isize, tip: &str) -> NOTIFYICONDATAW {
        let mut nid: NOTIFYICONDATAW = unsafe { std::mem::zeroed() };
        nid.cbSize = std::mem::size_of::<NOTIFYICONDATAW>() as u32;
        nid.hWnd = self.hwnd as _;
        nid.uID = TRAY_ICON_ID;
        nid.uFlags = flags;
        nid.uCallbackMessage = WM_TRAYICON;
        nid.hIcon = hicon as _;
        let tip_w: Vec<u16> = tip.encode_utf16().collect();
        let copy_len = tip_w.len().min(nid.szTip.len().saturating_sub(1));
        nid.szTip[..copy_len].copy_from_slice(&tip_w[..copy_len]);
        nid
    }
}

fn load_app_icon_handle() -> isize {
    let cx = unsafe { GetSystemMetrics(SM_CXSMICON) }.max(16);
    let cy = unsafe { GetSystemMetrics(SM_CYSMICON) }.max(16);
    let h = create_icon_from_ico_bytes(APP_ICO_BYTES, cx, cy);
    if h != 0 {
        return h;
    }
    unsafe {
        let def = LoadIconW(std::ptr::null_mut(), IDI_APPLICATION);
        if !def.is_null() {
            CopyIcon(def) as isize
        } else {
            0
        }
    }
}

fn create_icon_from_ico_bytes(bytes: &[u8], desired_w: i32, desired_h: i32) -> isize {
    if bytes.len() < 6 {
        return 0;
    }
    let reserved = u16::from_le_bytes([bytes[0], bytes[1]]);
    let ico_type = u16::from_le_bytes([bytes[2], bytes[3]]);
    let count = u16::from_le_bytes([bytes[4], bytes[5]]) as usize;
    if reserved != 0 || ico_type != 1 || count == 0 {
        return 0;
    }
    let dir_end = 6 + count * 16;
    if bytes.len() < dir_end {
        return 0;
    }

    let mut best_exact: Option<(usize, u16)> = None;
    let mut best_larger: Option<(usize, i32, u16)> = None;
    let mut best_fallback: Option<(usize, i32, u16)> = None;

    for i in 0..count {
        let e = &bytes[6 + i * 16..6 + (i + 1) * 16];
        let w = if e[0] == 0 { 256 } else { e[0] as i32 };
        let h = if e[1] == 0 { 256 } else { e[1] as i32 };
        let bpp = u16::from_le_bytes([e[6], e[7]]);
        let res_size = u32::from_le_bytes([e[8], e[9], e[10], e[11]]) as usize;
        let offset = u32::from_le_bytes([e[12], e[13], e[14], e[15]]) as usize;
        if res_size == 0 || offset.saturating_add(res_size) > bytes.len() {
            continue;
        }

        if w == desired_w && h == desired_h {
            if best_exact.map(|(_, bb)| bpp > bb).unwrap_or(true) {
                best_exact = Some((i, bpp));
            }
            continue;
        }

        let sz = w.max(h);
        if w >= desired_w && h >= desired_h {
            let better = best_larger
                .map(|(_, bs, bb)| sz < bs || (sz == bs && bpp > bb))
                .unwrap_or(true);
            if better {
                best_larger = Some((i, sz, bpp));
            }
        } else {
            let better = best_fallback
                .map(|(_, bs, bb)| sz > bs || (sz == bs && bpp > bb))
                .unwrap_or(true);
            if better {
                best_fallback = Some((i, sz, bpp));
            }
        }
    }

    let chosen = best_exact
        .map(|(i, _)| i)
        .or_else(|| best_larger.map(|(i, _, _)| i))
        .or_else(|| best_fallback.map(|(i, _, _)| i));
    let Some(idx) = chosen else {
        return 0;
    };

    let e = &bytes[6 + idx * 16..6 + (idx + 1) * 16];
    let res_size = u32::from_le_bytes([e[8], e[9], e[10], e[11]]);
    let offset = u32::from_le_bytes([e[12], e[13], e[14], e[15]]) as usize;
    let slice = &bytes[offset..offset + res_size as usize];

    unsafe {
        CreateIconFromResourceEx(
            slice.as_ptr(),
            res_size,
            1,
            0x0003_0000,
            desired_w,
            desired_h,
            LR_DEFAULTCOLOR,
        ) as isize
    }
}

fn truncate_tooltip(text: &str) -> String {
    text.chars().take(127).collect()
}

fn ensure_class_registered() {
    if CLASS_REGISTERED.swap(true, Ordering::AcqRel) {
        return;
    }
    let cls = to_wide(CLASS_NAME);
    let wc = WNDCLASSEXW {
        cbSize: std::mem::size_of::<WNDCLASSEXW>() as u32,
        style: 0,
        lpfnWndProc: Some(wnd_proc),
        cbClsExtra: 0,
        cbWndExtra: 0,
        hInstance: unsafe { GetModuleHandleW(std::ptr::null()) },
        hIcon: std::ptr::null_mut(),
        hCursor: std::ptr::null_mut(),
        hbrBackground: std::ptr::null_mut(),
        lpszMenuName: std::ptr::null(),
        lpszClassName: cls.as_ptr(),
        hIconSm: std::ptr::null_mut(),
    };
    unsafe {
        RegisterClassExW(&wc);
    }
}

unsafe extern "system" fn wnd_proc(h: HWND, msg: u32, w: WPARAM, l: LPARAM) -> LRESULT {
    let hwnd_val = h as isize;
    let instance = TRAY_INSTANCES.with(|m| m.borrow().get(&hwnd_val).cloned());
    if let Some(rc) = instance {
        if msg == WM_TRAYICON {
            let mouse_msg = (l as usize & 0xFFFF) as u32;
            if mouse_msg == WM_LBUTTONUP {
                PENDING_TRAY_EVENTS.with(|q| q.borrow_mut().push(TrayEvent::TogglePopup));
            } else if mouse_msg == WM_RBUTTONUP {
                PENDING_TRAY_EVENTS.with(|q| q.borrow_mut().push(TrayEvent::MenuOpened));
            }
            return 0;
        }
        let taskbar_msg = rc.borrow().taskbar_created_msg;
        if taskbar_msg != 0 && msg == taskbar_msg {
            rc.borrow().add_or_update_tray_icon(true);
            return 0;
        }
    }
    DefWindowProcW(h, msg, w, l)
}

fn to_wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(std::iter::once(0)).collect()
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::ipc::{ProviderKind, QuotaWindow};

    #[test]
    fn build_tray_summary_omits_antigravity_offline_when_disabled() {
        let offline_snap = OverlaySnapshot {
            state: ConnectionState::Disconnected,
            server_version: None,
            status_message: Some("Antigravity disabled".into()),
            last_synced_at: None,
            active_account: None,
            other_accounts: vec![],
        };

        let mut codex = ExternalProviderSnapshot::empty(
            ProviderKind::Codex,
            ExternalProviderStatus::Ready,
            None,
        );
        codex.subscription_tier = Some("plus".into());
        codex.five_hour = Some(QuotaWindow {
            id: "codex-5h".into(),
            label: "5h".into(),
            percentage: 91,
            reset_at: None,
            is_exhausted: false,
        });
        codex.weekly = Some(QuotaWindow {
            id: "codex-week".into(),
            label: "Week".into(),
            percentage: 71,
            reset_at: None,
            is_exhausted: false,
        });

        let summary_with_codex =
            build_tray_summary("0.22.0", false, &offline_snap, &[codex], false, None);
        assert!(summary_with_codex.refresh_enabled);
        assert!(!summary_with_codex.tooltip_text.contains("Antigravity"));
        assert!(summary_with_codex.tooltip_text.contains("Codex: 5h 91% W 71%"));

        let loading_claude = ExternalProviderSnapshot::empty(
            ProviderKind::Claude,
            ExternalProviderStatus::Loading,
            None,
        );
        let summary_loading = build_tray_summary(
            "0.22.0",
            false,
            &offline_snap,
            &[loading_claude],
            false,
            None,
        );
        assert!(summary_loading.refresh_enabled);
        assert!(summary_loading.tooltip_text.contains("Claude: loading…"));

        let summary_none = build_tray_summary(
            "0.22.0",
            false,
            &offline_snap,
            &[],
            false,
            Some("Update v0.22.0 ready"),
        );
        assert!(!summary_none.refresh_enabled);
        assert!(summary_none.tooltip_text.contains("no providers enabled"));
        assert!(summary_none.tooltip_text.contains("Update v0.22.0 ready"));
    }
}
