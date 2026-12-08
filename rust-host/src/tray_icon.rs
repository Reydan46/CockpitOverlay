use std::cell::RefCell;
use std::collections::HashMap;
use std::rc::Rc;
use std::sync::atomic::{AtomicBool, Ordering};
use windows_sys::Win32::Foundation::{HWND, LPARAM, LRESULT, POINT, WPARAM};
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::UI::Shell::{
    Shell_NotifyIconW, NIF_ICON, NIF_MESSAGE, NIF_TIP, NIM_ADD, NIM_DELETE, NIM_MODIFY,
    NOTIFYICONDATAW,
};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    AppendMenuW, CopyIcon, CreateIconFromResourceEx, CreatePopupMenu, CreateWindowExW,
    DefWindowProcW, DestroyIcon, DestroyMenu, DestroyWindow, GetCursorPos, GetSystemMetrics,
    LoadIconW, PostMessageW, RegisterClassExW, RegisterWindowMessageW, SetForegroundWindow,
    TrackPopupMenuEx, IDI_APPLICATION, LR_DEFAULTCOLOR, MF_CHECKED, MF_GRAYED, MF_POPUP,
    MF_SEPARATOR, MF_STRING, SM_CXSMICON, SM_CYSMICON, TPM_NONOTIFY, TPM_RETURNCMD,
    TPM_RIGHTBUTTON, WM_APP, WM_LBUTTONUP, WM_NULL, WM_RBUTTONUP, WNDCLASSEXW,
};

use crate::ipc::{ConnectionState, ExternalProviderSnapshot, OverlaySnapshot};
use crate::reset_time::{format_compact, now_utc_ms, parse_reset_time};
use crate::taskbar_discovery::TaskbarTarget;

const CLASS_NAME: &str = "CockpitOverlayTrayHost";
const WM_TRAYICON: u32 = WM_APP + 1;
const TRAY_ICON_ID: u32 = 1;

const CMD_TOKEN_USAGE: u32 = 1001;
const CMD_REFRESH: u32 = 1002;
const CMD_WIDGET: u32 = 1003;
const CMD_WIDGET_APPEARANCE: u32 = 1004;
const CMD_AUTOSTART: u32 = 1005;
const CMD_EXIT: u32 = 1006;
const CMD_PIN: u32 = 1007;
const CMD_FIXED_POSITION: u32 = 1008;
const CMD_CENTER_WIDGET: u32 = 1009;
const CMD_DISPLAY_BASE: u32 = 2000;

static APP_ICO_BYTES: &[u8] = include_bytes!("../../Assets/app.ico");
static CLASS_REGISTERED: AtomicBool = AtomicBool::new(false);

#[derive(Debug, Clone)]
pub enum TrayEvent {
    TogglePopup,
    OpenTokenUsage,
    ForceRefresh,
    ToggleWidget,
    TogglePin,
    ToggleFixedPosition,
    CenterWidget,
    OpenWidgetAppearance,
    DisplayToggled { device_name: String, enabled: bool },
    ToggleAutostart,
    MenuOpened,
    Exit,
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
    account_text: String,
    quota_text: String,
    extra_menu_lines: Vec<String>,
    tooltip_text: String,
    refresh_enabled: bool,
    widget_on: bool,
    widget_pinned: bool,
    widget_fixed_position: bool,
    autostart: bool,
    is_menu_open: bool,
    displays: Vec<(String, String, bool)>,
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
            account_text: "Antigravity: —".to_string(),
            quota_text: "Quotas: —".to_string(),
            extra_menu_lines: Vec::new(),
            tooltip_text: initial_tip,
            refresh_enabled: false,
            widget_on: true,
            widget_pinned: false,
            widget_fixed_position: false,
            autostart: false,
            is_menu_open: false,
            displays: Vec::new(),
        }));

        if hwnd != 0 {
            TRAY_INSTANCES.with(|m| m.borrow_mut().insert(hwnd, Rc::clone(&inner)));
            inner.borrow().add_or_update_tray_icon(true);
        }

        Self { inner }
    }

    pub fn is_menu_open(&self) -> bool {
        self.inner.borrow().is_menu_open
    }

    pub fn update_displays<F>(&self, taskbars: &[TaskbarTarget], is_enabled: F)
    where
        F: Fn(&TaskbarTarget) -> bool,
    {
        let updated: Vec<(String, String, bool)> = taskbars
            .iter()
            .map(|tb| {
                (
                    tb.device_name.clone(),
                    escape_menu_text(&tb.display_label()),
                    is_enabled(tb),
                )
            })
            .collect();
        self.inner.borrow_mut().displays = updated;
    }

    pub fn update_state(
        &self,
        snapshot: &OverlaySnapshot,
        external_providers: &[ExternalProviderSnapshot],
        is_refreshing: bool,
        widget_on: bool,
        widget_pinned: bool,
        widget_fixed_position: bool,
        autostart: bool,
    ) {
        let mut inner = self.inner.borrow_mut();
        inner.widget_on = widget_on;
        inner.widget_pinned = widget_pinned;
        inner.widget_fixed_position = widget_fixed_position;
        inner.autostart = autostart;

        let any_ext_visible = external_providers.iter().any(|p| p.is_visible());
        let any_ext_refreshing = external_providers.iter().any(|p| p.is_refreshing);
        inner.refresh_enabled =
            (snapshot.state == ConnectionState::Connected || any_ext_visible)
                && !is_refreshing
                && !any_ext_refreshing;

        let mut extra_menu_lines = Vec::new();
        let mut tip_extra_parts = Vec::new();
        for ext in external_providers {
            if !ext.is_visible() || !ext.has_quotas() {
                continue;
            }
            let tier = ext
                .subscription_tier
                .as_deref()
                .map(str::trim)
                .filter(|s| !s.is_empty())
                .map(|t| format!(" [{}]", t.to_ascii_uppercase()))
                .unwrap_or_default();

            let mut menu_parts = Vec::new();
            let mut tip_parts = Vec::new();
            if let Some(ref w) = ext.five_hour {
                menu_parts.push(format!("5h {}%", w.percentage));
                tip_parts.push(format!("5h {}%", w.percentage));
            }
            if let Some(ref w) = ext.weekly {
                menu_parts.push(format!("Week {}%", w.percentage));
                tip_parts.push(format!("W {}%", w.percentage));
            }
            if menu_parts.is_empty() {
                if let Some(ex) = ext.extra_windows.first() {
                    menu_parts.push(format!("{} {}%", ex.label, ex.percentage));
                    tip_parts.push(format!("{} {}%", ex.label, ex.percentage));
                }
            }
            if !menu_parts.is_empty() {
                extra_menu_lines.push(escape_menu_text(&format!(
                    "{}{}: {}",
                    ext.display_name,
                    tier,
                    menu_parts.join("  •  ")
                )));
                tip_extra_parts.push(format!("{}: {}", ext.display_name, tip_parts.join(" ")));
            }
        }
        inner.extra_menu_lines = extra_menu_lines;

        let base_tip = if snapshot.state != ConnectionState::Connected {
            let status = snapshot
                .status_message
                .as_deref()
                .unwrap_or("Waiting for Cockpit Tools");
            inner.account_text = "Antigravity: offline".to_string();
            inner.quota_text = escape_menu_text(status);
            format!(
                "CockpitOverlay v{} — {}",
                inner.app_version,
                snapshot.status_message.as_deref().unwrap_or("offline")
            )
        } else if let Some(ref active) = snapshot.active_account {
            let tier = active
                .subscription_tier
                .as_deref()
                .map(str::trim)
                .filter(|s| !s.is_empty())
                .map(|t| format!(" [{t}]"))
                .unwrap_or_default();
            inner.account_text = escape_menu_text(&format!("{}{tier}", active.email));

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

            inner.quota_text = escape_menu_text(&format!("{s5}  •  {sw}"));
            format!("{}\n{s5} | {sw}", active.email)
        } else {
            inner.account_text = "Antigravity: no accounts".to_string();
            inner.quota_text = "Quotas: —".to_string();
            "CockpitOverlay — no accounts".to_string()
        };

        let next_tip = if tip_extra_parts.is_empty() {
            truncate_tooltip(&base_tip)
        } else {
            truncate_tooltip(&format!("{base_tip}\n{}", tip_extra_parts.join(" | ")))
        };

        if inner.tooltip_text != next_tip {
            inner.tooltip_text = next_tip;
            if inner.hwnd != 0 {
                inner.update_tooltip();
            }
        }
    }

    pub fn show_menu<F>(&self, on_menu_opening: F)
    where
        F: FnOnce(),
    {
        show_menu_internal(&self.inner, Some(on_menu_opening));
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

fn show_menu_internal<F>(inner_rc: &Rc<RefCell<TrayInner>>, on_menu_opening: Option<F>)
where
    F: FnOnce(),
{
    let (hwnd, app_ver, acc_text, q_text, extra_lines, refresh_on, widget_on, widget_pinned, widget_fixed_position, autostart) = {
        let mut inner = inner_rc.borrow_mut();
        if inner.is_menu_open || inner.hwnd == 0 {
            return;
        }
        inner.is_menu_open = true;
        (
            inner.hwnd,
            inner.app_version.clone(),
            inner.account_text.clone(),
            inner.quota_text.clone(),
            inner.extra_menu_lines.clone(),
            inner.refresh_enabled,
            inner.widget_on,
            inner.widget_pinned,
            inner.widget_fixed_position,
            inner.autostart,
        )
    };

    if let Some(cb) = on_menu_opening {
        cb();
    } else {
        PENDING_TRAY_EVENTS.with(|q| q.borrow_mut().push(TrayEvent::MenuOpened));
    }

    let display_snapshot = inner_rc.borrow().displays.clone();

    let hmenu = unsafe { CreatePopupMenu() };
    let hdisplays = unsafe { CreatePopupMenu() };
    if hmenu.is_null() || hdisplays.is_null() {
        if !hdisplays.is_null() {
            unsafe {
                DestroyMenu(hdisplays);
            }
        }
        if !hmenu.is_null() {
            unsafe {
                DestroyMenu(hmenu);
            }
        }
        inner_rc.borrow_mut().is_menu_open = false;
        return;
    }

    let append_str = |menu, flags, id: usize, text: &str| {
        let w = to_wide(text);
        unsafe {
            AppendMenuW(menu, flags, id, w.as_ptr());
        }
    };

    append_str(
        hmenu,
        MF_STRING | MF_GRAYED,
        0,
        &format!("CockpitOverlay v{app_ver}"),
    );
    append_str(hmenu, MF_STRING | MF_GRAYED, 0, &acc_text);
    append_str(hmenu, MF_STRING | MF_GRAYED, 0, &q_text);
    for line in &extra_lines {
        append_str(hmenu, MF_STRING | MF_GRAYED, 0, line);
    }
    unsafe {
        AppendMenuW(hmenu, MF_SEPARATOR, 0, std::ptr::null());
    }

    append_str(hmenu, MF_STRING, CMD_TOKEN_USAGE as usize, "Token usage…");
    append_str(
        hmenu,
        MF_STRING | if refresh_on { 0 } else { MF_GRAYED },
        CMD_REFRESH as usize,
        "Refresh quotas",
    );
    append_str(
        hmenu,
        MF_STRING | if widget_on { MF_CHECKED } else { 0 },
        CMD_WIDGET as usize,
        "Taskbar widget",
    );

    if display_snapshot.is_empty() {
        append_str(hdisplays, MF_STRING | MF_GRAYED, 0, "No taskbars found");
    } else {
        for (idx, (_, label, enabled)) in display_snapshot.iter().enumerate() {
            let flags = MF_STRING | if *enabled { MF_CHECKED } else { 0 };
            append_str(hdisplays, flags, (CMD_DISPLAY_BASE as usize) + idx, label);
        }
    }

    let displays_title = to_wide("Displays");
    let attached = unsafe {
        AppendMenuW(
            hmenu,
            MF_POPUP,
            hdisplays as usize,
            displays_title.as_ptr(),
        ) != 0
    };

    append_str(
        hmenu,
        MF_STRING | if widget_pinned { MF_CHECKED } else { 0 },
        CMD_PIN as usize,
        "Pin position",
    );
    append_str(
        hmenu,
        MF_STRING | if widget_fixed_position { MF_CHECKED } else { 0 },
        CMD_FIXED_POSITION as usize,
        "Fixed taskbar position",
    );
    append_str(
        hmenu,
        MF_STRING | if widget_on { 0 } else { MF_GRAYED },
        CMD_CENTER_WIDGET as usize,
        "Center on screen",
    );
    append_str(
        hmenu,
        MF_STRING,
        CMD_WIDGET_APPEARANCE as usize,
        "Customize widget…",
    );
    append_str(
        hmenu,
        MF_STRING | if autostart { MF_CHECKED } else { 0 },
        CMD_AUTOSTART as usize,
        "Start with Windows",
    );
    unsafe {
        AppendMenuW(hmenu, MF_SEPARATOR, 0, std::ptr::null());
    }
    append_str(hmenu, MF_STRING, CMD_EXIT as usize, "Exit");

    let mut pt = POINT { x: 0, y: 0 };
    unsafe {
        SetForegroundWindow(hwnd as _);
        GetCursorPos(&mut pt);
    }
    let cmd = unsafe {
        TrackPopupMenuEx(
            hmenu,
            TPM_RETURNCMD | TPM_RIGHTBUTTON | TPM_NONOTIFY,
            pt.x,
            pt.y,
            hwnd as _,
            std::ptr::null(),
        )
    } as u32;
    unsafe {
        PostMessageW(hwnd as _, WM_NULL, 0, 0);
        if !attached {
            DestroyMenu(hdisplays);
        }
        DestroyMenu(hmenu);
    }

    inner_rc.borrow_mut().is_menu_open = false;

    if cmd == 0 {
        return;
    }

    let ev = match cmd {
        CMD_TOKEN_USAGE => Some(TrayEvent::OpenTokenUsage),
        CMD_REFRESH => Some(TrayEvent::ForceRefresh),
        CMD_WIDGET => Some(TrayEvent::ToggleWidget),
        CMD_PIN => Some(TrayEvent::TogglePin),
        CMD_FIXED_POSITION => Some(TrayEvent::ToggleFixedPosition),
        CMD_CENTER_WIDGET => Some(TrayEvent::CenterWidget),
        CMD_WIDGET_APPEARANCE => Some(TrayEvent::OpenWidgetAppearance),
        CMD_AUTOSTART => Some(TrayEvent::ToggleAutostart),
        CMD_EXIT => Some(TrayEvent::Exit),
        c if c >= CMD_DISPLAY_BASE => {
            let idx = (c - CMD_DISPLAY_BASE) as usize;
            display_snapshot
                .get(idx)
                .map(|(dev, _, enabled)| TrayEvent::DisplayToggled {
                    device_name: dev.clone(),
                    enabled: !*enabled,
                })
        }
        _ => None,
    };

    if let Some(e) = ev {
        PENDING_TRAY_EVENTS.with(|q| q.borrow_mut().push(e));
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

fn escape_menu_text(text: &str) -> String {
    text.replace('&', "&&")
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
                show_menu_internal(&rc, None::<fn()>);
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
