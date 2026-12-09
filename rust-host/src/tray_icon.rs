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

use crate::cli_providers::DetectedCliProvider;
use crate::config::{UPDATE_MODE_AUTO, UPDATE_MODE_NOTIFY, UPDATE_MODE_OFF};
use crate::ipc::{
    ConnectionState, ExternalProviderSnapshot, ExternalProviderStatus, OverlaySnapshot,
    ProviderKind,
};
use crate::reset_time::{format_compact, now_utc_ms, parse_reset_time};
use crate::taskbar_discovery::TaskbarTarget;
use crate::updater::{UpdateSnapshot, UpdateStatus};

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
const CMD_UPDATE_CHECK: u32 = 1010;
const CMD_UPDATE_INSTALL: u32 = 1011;
const CMD_UPDATE_OPEN_PAGE: u32 = 1012;
const CMD_UPDATE_MODE_AUTO: u32 = 1013;
const CMD_UPDATE_MODE_NOTIFY: u32 = 1014;
const CMD_UPDATE_MODE_OFF: u32 = 1015;
const CMD_DISPLAY_BASE: u32 = 2000;
const CMD_PROVIDER_BASE: u32 = 3000;
const CMD_WIDGET_PROVIDER_BASE: u32 = 4000;

static APP_ICO_BYTES: &[u8] = include_bytes!("../../Assets/app.ico");
static CLASS_REGISTERED: AtomicBool = AtomicBool::new(false);

#[derive(Debug, Clone, PartialEq, Eq)]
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
    ProviderToggled { provider: ProviderKind, enabled: bool },
    WidgetProviderToggled { provider: ProviderKind, enabled: bool },
    ToggleAutostart,
    CheckForUpdates,
    InstallUpdate,
    OpenUpdateReleasePage,
    SetUpdateMode(String),
    MenuOpened,
    Exit,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct TrayUpdateState {
    pub mode: String,
    pub status_label: String,
    pub action_install_label: Option<String>,
    pub top_action_label: Option<String>,
    pub top_action_is_install: bool,
    pub release_url: Option<String>,
    pub can_check: bool,
    pub tooltip_badge: Option<String>,
}

impl TrayUpdateState {
    pub fn idle(mode: &str) -> Self {
        Self {
            mode: mode.to_string(),
            status_label: "Status: idle".to_string(),
            action_install_label: None,
            top_action_label: None,
            top_action_is_install: false,
            release_url: None,
            can_check: true,
            tooltip_badge: None,
        }
    }

    pub fn from_snapshot(snap: &UpdateSnapshot, app_version: &str) -> Self {
        let mode = snap.mode.clone();
        match &snap.status {
            UpdateStatus::Idle => Self::idle(&mode),
            UpdateStatus::Checking => Self {
                mode,
                status_label: "Status: checking…".to_string(),
                action_install_label: None,
                top_action_label: None,
                top_action_is_install: false,
                release_url: None,
                can_check: false,
                tooltip_badge: None,
            },
            UpdateStatus::UpToDate => Self {
                mode,
                status_label: format!("Up to date (v{app_version})"),
                action_install_label: None,
                top_action_label: None,
                top_action_is_install: false,
                release_url: None,
                can_check: true,
                tooltip_badge: None,
            },
            UpdateStatus::Available {
                version,
                release_url,
                can_self_update,
                ..
            } => Self {
                mode,
                status_label: if *can_self_update {
                    format!("Available: v{version}")
                } else {
                    format!("Available: v{version} (read-only dir)")
                },
                action_install_label: Some(if *can_self_update {
                    format!("Install v{version} & restart")
                } else {
                    format!("Download v{version}…")
                }),
                top_action_label: Some(if *can_self_update {
                    format!("Update to v{version} & restart")
                } else {
                    format!("Download update v{version}…")
                }),
                top_action_is_install: *can_self_update,
                release_url: Some(release_url.clone()),
                can_check: true,
                tooltip_badge: Some(format!("Update v{version} available")),
            },
            UpdateStatus::Downloading {
                version,
                downloaded_bytes,
                total_bytes,
            } => {
                let progress = match total_bytes {
                    Some(total) if *total > 0 => {
                        let pct = ((*downloaded_bytes).saturating_mul(100) / *total).min(100);
                        format!("{pct}%")
                    }
                    _ => format!("{:.1} MB", *downloaded_bytes as f64 / 1_048_576.0),
                };
                Self {
                    mode,
                    status_label: format!("Downloading v{version} ({progress})"),
                    action_install_label: None,
                    top_action_label: None,
                    top_action_is_install: false,
                    release_url: None,
                    can_check: false,
                    tooltip_badge: Some(format!("Downloading v{version}…")),
                }
            }
            UpdateStatus::Verifying { version } => Self {
                mode,
                status_label: format!("Verifying v{version}…"),
                action_install_label: None,
                top_action_label: None,
                top_action_is_install: false,
                release_url: None,
                can_check: false,
                tooltip_badge: None,
            },
            UpdateStatus::ReadyToInstall {
                version,
                release_url,
                ..
            } => Self {
                mode,
                status_label: format!("Ready to install: v{version}"),
                action_install_label: Some(format!("Install v{version} & restart")),
                top_action_label: Some(format!("Install update v{version} & restart")),
                top_action_is_install: true,
                release_url: Some(release_url.clone()),
                can_check: true,
                tooltip_badge: Some(format!("Update v{version} ready")),
            },
            UpdateStatus::Error {
                message,
                release_url,
            } => {
                let short: String = message.trim().chars().take(48).collect();
                let suffix = if message.trim().chars().count() > 48 {
                    "…"
                } else {
                    ""
                };
                Self {
                    mode,
                    status_label: format!("Error: {short}{suffix}"),
                    action_install_label: None,
                    top_action_label: None,
                    top_action_is_install: false,
                    release_url: release_url.clone(),
                    can_check: true,
                    tooltip_badge: None,
                }
            }
        }
    }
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
    account_text: Option<String>,
    quota_text: Option<String>,
    extra_menu_lines: Vec<String>,
    tooltip_text: String,
    refresh_enabled: bool,
    widget_on: bool,
    widget_pinned: bool,
    widget_fixed_position: bool,
    autostart: bool,
    is_menu_open: bool,
    displays: Vec<(String, String, bool)>,
    providers: Vec<(ProviderKind, String, bool)>,
    widget_providers: Vec<(ProviderKind, String, bool, bool)>,
    update_state: TrayUpdateState,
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
            account_text: Some("Antigravity: —".to_string()),
            quota_text: Some("Quotas: —".to_string()),
            extra_menu_lines: Vec::new(),
            tooltip_text: initial_tip,
            refresh_enabled: false,
            widget_on: true,
            widget_pinned: false,
            widget_fixed_position: false,
            autostart: false,
            is_menu_open: false,
            displays: Vec::new(),
            providers: Vec::new(),
            widget_providers: Vec::new(),
            update_state: TrayUpdateState::idle(UPDATE_MODE_AUTO),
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

    pub fn update_providers(&self, providers: &[DetectedCliProvider]) {
        let updated: Vec<(ProviderKind, String, bool)> = providers
            .iter()
            .map(|p| (p.provider, escape_menu_text(&p.display_name), p.enabled))
            .collect();
        self.inner.borrow_mut().providers = updated;
    }

    pub fn update_widget_providers<F>(&self, providers: &[DetectedCliProvider], is_widget_enabled: F)
    where
        F: Fn(ProviderKind) -> bool,
    {
        let updated: Vec<(ProviderKind, String, bool, bool)> = providers
            .iter()
            .map(|p| {
                let available = p.enabled;
                let checked = available && is_widget_enabled(p.provider);
                let label = if available {
                    escape_menu_text(&p.display_name)
                } else {
                    escape_menu_text(&format!("{} (disabled)", p.display_name))
                };
                (p.provider, label, checked, available)
            })
            .collect();
        self.inner.borrow_mut().widget_providers = updated;
    }

    pub fn set_update_state(&self, update_state: TrayUpdateState) {
        self.inner.borrow_mut().update_state = update_state;
    }

    pub fn update_state(
        &self,
        antigravity_enabled: bool,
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

        let summary = build_tray_summary(
            &inner.app_version,
            antigravity_enabled,
            snapshot,
            external_providers,
            is_refreshing,
            inner.update_state.tooltip_badge.as_deref(),
        );
        inner.refresh_enabled = summary.refresh_enabled;
        inner.account_text = summary.account_text;
        inner.quota_text = summary.quota_text;
        inner.extra_menu_lines = summary.extra_menu_lines;

        if inner.tooltip_text != summary.tooltip_text {
            inner.tooltip_text = summary.tooltip_text;
            if inner.hwnd != 0 {
                inner.update_tooltip();
            }
        }
    }

    pub fn show_menu<F>(&self, on_menu_opening: F)
    where
        F: FnOnce(),
    {
        show_menu_internal(&self.inner, on_menu_opening);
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

fn show_menu_internal<F>(inner_rc: &Rc<RefCell<TrayInner>>, on_menu_opening: F)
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

    on_menu_opening();

    let (display_snapshot, provider_snapshot, widget_provider_snapshot, update_snapshot) = {
        let inner = inner_rc.borrow();
        (
            inner.displays.clone(),
            inner.providers.clone(),
            inner.widget_providers.clone(),
            inner.update_state.clone(),
        )
    };

    let hmenu = unsafe { CreatePopupMenu() };
    let hdisplays = unsafe { CreatePopupMenu() };
    let hproviders = unsafe { CreatePopupMenu() };
    let hwidget_providers = unsafe { CreatePopupMenu() };
    let hupdates = unsafe { CreatePopupMenu() };
    if hmenu.is_null()
        || hdisplays.is_null()
        || hproviders.is_null()
        || hwidget_providers.is_null()
        || hupdates.is_null()
    {
        if !hupdates.is_null() {
            unsafe {
                DestroyMenu(hupdates);
            }
        }
        if !hwidget_providers.is_null() {
            unsafe {
                DestroyMenu(hwidget_providers);
            }
        }
        if !hproviders.is_null() {
            unsafe {
                DestroyMenu(hproviders);
            }
        }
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
    if let Some(ref line) = acc_text {
        if !line.is_empty() {
            append_str(hmenu, MF_STRING | MF_GRAYED, 0, line);
        }
    }
    if let Some(ref line) = q_text {
        if !line.is_empty() {
            append_str(hmenu, MF_STRING | MF_GRAYED, 0, line);
        }
    }
    for line in &extra_lines {
        append_str(hmenu, MF_STRING | MF_GRAYED, 0, line);
    }
    unsafe {
        AppendMenuW(hmenu, MF_SEPARATOR, 0, std::ptr::null());
    }

    if let Some(ref label) = update_snapshot.top_action_label {
        let cmd_id = if update_snapshot.top_action_is_install {
            CMD_UPDATE_INSTALL
        } else {
            CMD_UPDATE_OPEN_PAGE
        };
        append_str(hmenu, MF_STRING, cmd_id as usize, &escape_menu_text(label));
        unsafe {
            AppendMenuW(hmenu, MF_SEPARATOR, 0, std::ptr::null());
        }
    }

    append_str(hmenu, MF_STRING, CMD_TOKEN_USAGE as usize, "Token usage…");
    append_str(
        hmenu,
        MF_STRING | if refresh_on { 0 } else { MF_GRAYED },
        CMD_REFRESH as usize,
        "Refresh quotas",
    );

    if provider_snapshot.is_empty() {
        append_str(hproviders, MF_STRING | MF_GRAYED, 0, "No providers found");
    } else {
        for (idx, (_, label, enabled)) in provider_snapshot.iter().enumerate() {
            let flags = MF_STRING | if *enabled { MF_CHECKED } else { 0 };
            append_str(hproviders, flags, (CMD_PROVIDER_BASE as usize) + idx, label);
        }
    }

    let providers_title = to_wide("Providers");
    let providers_attached = unsafe {
        AppendMenuW(
            hmenu,
            MF_POPUP,
            hproviders as usize,
            providers_title.as_ptr(),
        ) != 0
    };

    append_str(
        hmenu,
        MF_STRING | if widget_on { MF_CHECKED } else { 0 },
        CMD_WIDGET as usize,
        "Taskbar widget",
    );

    if widget_provider_snapshot.is_empty() {
        append_str(
            hwidget_providers,
            MF_STRING | MF_GRAYED,
            0,
            "No providers found",
        );
    } else {
        for (idx, (_, label, checked, available)) in widget_provider_snapshot.iter().enumerate() {
            if *available {
                let flags = MF_STRING | if *checked { MF_CHECKED } else { 0 };
                append_str(
                    hwidget_providers,
                    flags,
                    (CMD_WIDGET_PROVIDER_BASE as usize) + idx,
                    label,
                );
            } else {
                append_str(hwidget_providers, MF_STRING | MF_GRAYED, 0, label);
            }
        }
    }

    let widget_providers_title = to_wide("Widget providers");
    let widget_providers_attached = unsafe {
        AppendMenuW(
            hmenu,
            MF_POPUP,
            hwidget_providers as usize,
            widget_providers_title.as_ptr(),
        ) != 0
    };

    if display_snapshot.is_empty() {
        append_str(hdisplays, MF_STRING | MF_GRAYED, 0, "No taskbars found");
    } else {
        for (idx, (_, label, enabled)) in display_snapshot.iter().enumerate() {
            let flags = MF_STRING | if *enabled { MF_CHECKED } else { 0 };
            append_str(hdisplays, flags, (CMD_DISPLAY_BASE as usize) + idx, label);
        }
    }

    let displays_title = to_wide("Displays");
    let displays_attached = unsafe {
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
        hupdates,
        MF_STRING | MF_GRAYED,
        0,
        &escape_menu_text(&update_snapshot.status_label),
    );
    if let Some(ref install_label) = update_snapshot.action_install_label {
        let cmd_id = if update_snapshot.top_action_is_install {
            CMD_UPDATE_INSTALL
        } else {
            CMD_UPDATE_OPEN_PAGE
        };
        append_str(
            hupdates,
            MF_STRING,
            cmd_id as usize,
            &escape_menu_text(install_label),
        );
    }
    if update_snapshot.release_url.is_some() {
        append_str(
            hupdates,
            MF_STRING,
            CMD_UPDATE_OPEN_PAGE as usize,
            "Open release page…",
        );
    }
    append_str(
        hupdates,
        MF_STRING | if update_snapshot.can_check { 0 } else { MF_GRAYED },
        CMD_UPDATE_CHECK as usize,
        "Check for updates now",
    );
    unsafe {
        AppendMenuW(hupdates, MF_SEPARATOR, 0, std::ptr::null());
    }
    append_str(
        hupdates,
        MF_STRING | if update_snapshot.mode == UPDATE_MODE_AUTO { MF_CHECKED } else { 0 },
        CMD_UPDATE_MODE_AUTO as usize,
        "Auto-install updates",
    );
    append_str(
        hupdates,
        MF_STRING | if update_snapshot.mode == UPDATE_MODE_NOTIFY { MF_CHECKED } else { 0 },
        CMD_UPDATE_MODE_NOTIFY as usize,
        "Notify only",
    );
    append_str(
        hupdates,
        MF_STRING | if update_snapshot.mode == UPDATE_MODE_OFF { MF_CHECKED } else { 0 },
        CMD_UPDATE_MODE_OFF as usize,
        "Manual only",
    );

    let updates_title = to_wide("Updates");
    let updates_attached = unsafe {
        AppendMenuW(
            hmenu,
            MF_POPUP,
            hupdates as usize,
            updates_title.as_ptr(),
        ) != 0
    };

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
        if !updates_attached {
            DestroyMenu(hupdates);
        }
        if !widget_providers_attached {
            DestroyMenu(hwidget_providers);
        }
        if !providers_attached {
            DestroyMenu(hproviders);
        }
        if !displays_attached {
            DestroyMenu(hdisplays);
        }
        DestroyMenu(hmenu);
    }

    inner_rc.borrow_mut().is_menu_open = false;

    if cmd == 0 {
        return;
    }

    if let Some(e) = resolve_menu_command(
        cmd,
        &display_snapshot,
        &provider_snapshot,
        &widget_provider_snapshot,
    ) {
        PENDING_TRAY_EVENTS.with(|q| q.borrow_mut().push(e));
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
struct TraySummary {
    refresh_enabled: bool,
    account_text: Option<String>,
    quota_text: Option<String>,
    extra_menu_lines: Vec<String>,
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

    if !antigravity_enabled {
        if !extra_menu_lines.is_empty() {
            let tooltip_text = truncate_tooltip(&format!(
                "CockpitOverlay v{app_version}\n{}",
                tip_extra_parts.join(" | ")
            ));
            return TraySummary {
                refresh_enabled,
                account_text: None,
                quota_text: None,
                extra_menu_lines,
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
                account_text: Some(escape_menu_text(&format!(
                    "{}: {status}",
                    first_vis.display_name
                ))),
                quota_text: None,
                extra_menu_lines,
                tooltip_text: truncate_tooltip(&format!(
                    "CockpitOverlay v{app_version} — {}: {status}",
                    first_vis.display_name
                )),
            };
        }

        return TraySummary {
            refresh_enabled,
            account_text: Some("No quota providers enabled".to_string()),
            quota_text: None,
            extra_menu_lines,
            tooltip_text: truncate_tooltip(&format!(
                "CockpitOverlay v{app_version} — no providers enabled"
            )),
        };
    }

    let (account_text, quota_text, base_tip) = if snapshot.state != ConnectionState::Connected {
        let status = snapshot
            .status_message
            .as_deref()
            .unwrap_or("Waiting for Cockpit Tools");
        (
            Some("Antigravity: offline".to_string()),
            Some(escape_menu_text(status)),
            format!(
                "CockpitOverlay v{app_version} — {}",
                snapshot.status_message.as_deref().unwrap_or("offline")
            ),
        )
    } else if let Some(ref active) = snapshot.active_account {
        let tier = active
            .subscription_tier
            .as_deref()
            .map(str::trim)
            .filter(|s| !s.is_empty())
            .map(|t| format!(" [{t}]"))
            .unwrap_or_default();
        let acc_line = escape_menu_text(&format!("{}{tier}", active.email));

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

        (
            Some(acc_line),
            Some(escape_menu_text(&format!("{s5}  •  {sw}"))),
            format!("{}\n{s5} | {sw}", active.email),
        )
    } else {
        (
            Some("Antigravity: no accounts".to_string()),
            Some("Quotas: —".to_string()),
            "CockpitOverlay — no accounts".to_string(),
        )
    };

    let tooltip_text = if tip_extra_parts.is_empty() {
        truncate_tooltip(&base_tip)
    } else {
        truncate_tooltip(&format!("{base_tip}\n{}", tip_extra_parts.join(" | ")))
    };

    TraySummary {
        refresh_enabled,
        account_text,
        quota_text,
        extra_menu_lines,
        tooltip_text,
    }
}

fn resolve_menu_command(
    cmd: u32,
    displays: &[(String, String, bool)],
    providers: &[(ProviderKind, String, bool)],
    widget_providers: &[(ProviderKind, String, bool, bool)],
) -> Option<TrayEvent> {
    match cmd {
        CMD_TOKEN_USAGE => Some(TrayEvent::OpenTokenUsage),
        CMD_REFRESH => Some(TrayEvent::ForceRefresh),
        CMD_WIDGET => Some(TrayEvent::ToggleWidget),
        CMD_PIN => Some(TrayEvent::TogglePin),
        CMD_FIXED_POSITION => Some(TrayEvent::ToggleFixedPosition),
        CMD_CENTER_WIDGET => Some(TrayEvent::CenterWidget),
        CMD_WIDGET_APPEARANCE => Some(TrayEvent::OpenWidgetAppearance),
        CMD_AUTOSTART => Some(TrayEvent::ToggleAutostart),
        CMD_UPDATE_CHECK => Some(TrayEvent::CheckForUpdates),
        CMD_UPDATE_INSTALL => Some(TrayEvent::InstallUpdate),
        CMD_UPDATE_OPEN_PAGE => Some(TrayEvent::OpenUpdateReleasePage),
        CMD_UPDATE_MODE_AUTO => Some(TrayEvent::SetUpdateMode(UPDATE_MODE_AUTO.to_string())),
        CMD_UPDATE_MODE_NOTIFY => Some(TrayEvent::SetUpdateMode(UPDATE_MODE_NOTIFY.to_string())),
        CMD_UPDATE_MODE_OFF => Some(TrayEvent::SetUpdateMode(UPDATE_MODE_OFF.to_string())),
        CMD_EXIT => Some(TrayEvent::Exit),
        c if (CMD_DISPLAY_BASE..CMD_PROVIDER_BASE).contains(&c) => {
            let idx = (c - CMD_DISPLAY_BASE) as usize;
            displays
                .get(idx)
                .map(|(dev, _, enabled)| TrayEvent::DisplayToggled {
                    device_name: dev.clone(),
                    enabled: !*enabled,
                })
        }
        c if (CMD_PROVIDER_BASE..CMD_WIDGET_PROVIDER_BASE).contains(&c) => {
            let idx = (c - CMD_PROVIDER_BASE) as usize;
            providers
                .get(idx)
                .map(|(provider, _, enabled)| TrayEvent::ProviderToggled {
                    provider: *provider,
                    enabled: !*enabled,
                })
        }
        c if c >= CMD_WIDGET_PROVIDER_BASE => {
            let idx = (c - CMD_WIDGET_PROVIDER_BASE) as usize;
            widget_providers
                .get(idx)
                .and_then(|(provider, _, checked, available)| {
                    if *available {
                        Some(TrayEvent::WidgetProviderToggled {
                            provider: *provider,
                            enabled: !*checked,
                        })
                    } else {
                        None
                    }
                })
        }
        _ => None,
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

    #[test]
    fn resolves_standard_display_and_provider_menu_commands() {
        let displays = vec![
            (r"\\.\DISPLAY1".to_string(), "Display 1".to_string(), true),
            (r"\\.\DISPLAY2".to_string(), "Display 2".to_string(), false),
        ];
        let providers = vec![
            (ProviderKind::Antigravity, "Antigravity".to_string(), true),
            (ProviderKind::Codex, "Codex".to_string(), true),
            (ProviderKind::Claude, "Claude".to_string(), false),
        ];
        let widget_providers = vec![
            (
                ProviderKind::Antigravity,
                "Antigravity".to_string(),
                true,
                true,
            ),
            (ProviderKind::Codex, "Codex".to_string(), false, true),
            (
                ProviderKind::Claude,
                "Claude (disabled)".to_string(),
                false,
                false,
            ),
        ];

        assert_eq!(
            resolve_menu_command(CMD_REFRESH, &displays, &providers, &widget_providers),
            Some(TrayEvent::ForceRefresh)
        );
        assert_eq!(
            resolve_menu_command(CMD_EXIT, &displays, &providers, &widget_providers),
            Some(TrayEvent::Exit)
        );
        assert_eq!(
            resolve_menu_command(CMD_UPDATE_CHECK, &displays, &providers, &widget_providers),
            Some(TrayEvent::CheckForUpdates)
        );
        assert_eq!(
            resolve_menu_command(CMD_UPDATE_INSTALL, &displays, &providers, &widget_providers),
            Some(TrayEvent::InstallUpdate)
        );
        assert_eq!(
            resolve_menu_command(CMD_UPDATE_OPEN_PAGE, &displays, &providers, &widget_providers),
            Some(TrayEvent::OpenUpdateReleasePage)
        );
        assert_eq!(
            resolve_menu_command(CMD_UPDATE_MODE_NOTIFY, &displays, &providers, &widget_providers),
            Some(TrayEvent::SetUpdateMode(UPDATE_MODE_NOTIFY.to_string()))
        );

        assert_eq!(
            resolve_menu_command(CMD_DISPLAY_BASE, &displays, &providers, &widget_providers),
            Some(TrayEvent::DisplayToggled {
                device_name: r"\\.\DISPLAY1".to_string(),
                enabled: false,
            })
        );
        assert_eq!(
            resolve_menu_command(CMD_DISPLAY_BASE + 1, &displays, &providers, &widget_providers),
            Some(TrayEvent::DisplayToggled {
                device_name: r"\\.\DISPLAY2".to_string(),
                enabled: true,
            })
        );
        assert_eq!(
            resolve_menu_command(CMD_DISPLAY_BASE + 2, &displays, &providers, &widget_providers),
            None
        );

        assert_eq!(
            resolve_menu_command(CMD_PROVIDER_BASE, &displays, &providers, &widget_providers),
            Some(TrayEvent::ProviderToggled {
                provider: ProviderKind::Antigravity,
                enabled: false,
            })
        );
        assert_eq!(
            resolve_menu_command(CMD_PROVIDER_BASE + 1, &displays, &providers, &widget_providers),
            Some(TrayEvent::ProviderToggled {
                provider: ProviderKind::Codex,
                enabled: false,
            })
        );
        assert_eq!(
            resolve_menu_command(CMD_PROVIDER_BASE + 2, &displays, &providers, &widget_providers),
            Some(TrayEvent::ProviderToggled {
                provider: ProviderKind::Claude,
                enabled: true,
            })
        );
        assert_eq!(
            resolve_menu_command(CMD_PROVIDER_BASE + 3, &displays, &providers, &widget_providers),
            None
        );

        assert_eq!(
            resolve_menu_command(
                CMD_WIDGET_PROVIDER_BASE,
                &displays,
                &providers,
                &widget_providers
            ),
            Some(TrayEvent::WidgetProviderToggled {
                provider: ProviderKind::Antigravity,
                enabled: false,
            })
        );
        assert_eq!(
            resolve_menu_command(
                CMD_WIDGET_PROVIDER_BASE + 1,
                &displays,
                &providers,
                &widget_providers
            ),
            Some(TrayEvent::WidgetProviderToggled {
                provider: ProviderKind::Codex,
                enabled: true,
            })
        );
        assert_eq!(
            resolve_menu_command(
                CMD_WIDGET_PROVIDER_BASE + 2,
                &displays,
                &providers,
                &widget_providers
            ),
            None
        );
        assert_eq!(
            resolve_menu_command(
                CMD_WIDGET_PROVIDER_BASE + 3,
                &displays,
                &providers,
                &widget_providers
            ),
            None
        );
    }

    #[test]
    fn build_tray_summary_omits_antigravity_offline_when_disabled() {
        use crate::ipc::QuotaWindow;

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
            build_tray_summary("0.14.0", false, &offline_snap, &[codex], false, None);
        assert!(summary_with_codex.refresh_enabled);
        assert_eq!(summary_with_codex.account_text, None);
        assert_eq!(summary_with_codex.quota_text, None);
        assert_eq!(summary_with_codex.extra_menu_lines.len(), 1);
        assert!(summary_with_codex.extra_menu_lines[0].contains("Codex [PLUS]"));
        assert!(!summary_with_codex.tooltip_text.contains("Antigravity"));
        assert!(summary_with_codex.tooltip_text.contains("Codex: 5h 91% W 71%"));

        let loading_claude = ExternalProviderSnapshot::empty(
            ProviderKind::Claude,
            ExternalProviderStatus::Loading,
            None,
        );
        let summary_loading = build_tray_summary(
            "0.14.0",
            false,
            &offline_snap,
            &[loading_claude],
            false,
            None,
        );
        assert!(summary_loading.refresh_enabled);
        assert_eq!(
            summary_loading.account_text.as_deref(),
            Some("Claude: loading…")
        );
        assert_eq!(summary_loading.quota_text, None);

        let summary_none = build_tray_summary(
            "0.14.0",
            false,
            &offline_snap,
            &[],
            false,
            Some("Update v0.21.0 ready"),
        );
        assert!(!summary_none.refresh_enabled);
        assert_eq!(
            summary_none.account_text.as_deref(),
            Some("No quota providers enabled")
        );
        assert_eq!(summary_none.quota_text, None);
        assert!(summary_none.tooltip_text.contains("no providers enabled"));
        assert!(summary_none.tooltip_text.contains("Update v0.21.0 ready"));
    }
}
