use std::cell::RefCell;
use std::collections::HashMap;
use std::rc::Rc;
use std::sync::atomic::{AtomicBool, Ordering};
use windows_sys::Win32::Foundation::{HWND, LPARAM, LRESULT, POINT, RECT, WPARAM};
use windows_sys::Win32::Graphics::Gdi::{BeginPaint, EndPaint, PAINTSTRUCT};
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::UI::Controls::WM_MOUSELEAVE;
use windows_sys::Win32::UI::HiDpi::GetDpiForWindow;
use windows_sys::Win32::UI::Input::KeyboardAndMouse::{
    SetFocus, TrackMouseEvent, TME_LEAVE, TRACKMOUSEEVENT, VK_ESCAPE,
};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    CreateWindowExW, DefWindowProcW, DestroyWindow, GetCursorPos, IsWindowVisible, LoadCursorW,
    RegisterClassExW, SetCursor, SetForegroundWindow, SetWindowPos, ShowWindow, HTCLIENT,
    HWND_TOPMOST, IDC_ARROW, IDC_HAND, SWP_NOACTIVATE, SWP_NOCOPYBITS, SW_HIDE, SW_SHOW,
    WA_INACTIVE, WM_ACTIVATE, WM_ERASEBKGND, WM_KEYDOWN, WM_LBUTTONDOWN, WM_LBUTTONUP,
    WM_MOUSEMOVE, WM_PAINT, WM_RBUTTONUP, WM_SETCURSOR, WNDCLASSEXW, WS_EX_TOOLWINDOW,
    WS_EX_TOPMOST, WS_POPUP,
};

use crate::config::{DEFAULT_POPUP_OPACITY, POPUP_BLUR_ACRYLIC};
use crate::d2d_renderer::{D2dRenderer, DrawCtx, Rgba};
use crate::ipc::{AnchorRect, ProviderKind};
use crate::quota_popup::{apply_popup_backdrop, flush_dwm, monitor_work_area, set_window_cloaked};
use crate::updater::{UpdateSnapshot, UpdateStatus};

const CLASS_NAME: &str = "CockpitOverlayQuickMenu";
static CLASS_REGISTERED: AtomicBool = AtomicBool::new(false);

const MENU_WIDTH_DIP: f32 = 224.0;
const INNER_PAD_X_DIP: f32 = 10.0;
const INNER_PAD_Y_DIP: f32 = 8.0;

const HEADER_H_DIP: f32 = 17.0;
const QUICK_ACTIONS_H_DIP: f32 = 24.0;
const PROVIDERS_HDR_H_DIP: f32 = 14.0;
const PROVIDER_ROW_H_DIP: f32 = 22.0;
const PROVIDER_ROW_GAP_DIP: f32 = 1.0;
const TASKBAR_ROW_H_DIP: f32 = 22.0;
const POSITION_TOP_GAP_DIP: f32 = 3.0;
const POSITION_ROW_H_DIP: f32 = 20.0;
const DISPLAY_TOP_GAP_DIP: f32 = 3.0;
const DISPLAY_ROW_H_DIP: f32 = 20.0;
const DISPLAY_ROW_GAP_DIP: f32 = 3.0;
const UPDATES_ROW_H_DIP: f32 = 22.0;
const UPDATES_PROGRESS_EXTRA_H_DIP: f32 = 7.0;
const FOOTER_ROW_H_DIP: f32 = 24.0;

const ACRYLIC_TINT_COLOR: Rgba = Rgba::rgba(0x01, 0x14, 0x17, 0x1E);
const FALLBACK_BG_COLOR: Rgba = Rgba::rgb(0x14, 0x17, 0x1E);
const ACRYLIC_BORDER_COLOR: Rgba = Rgba::rgba(0x22, 0xFF, 0xFF, 0xFF);
const FALLBACK_BORDER_COLOR: Rgba = Rgba::rgb(0x2B, 0x30, 0x3C);
const DIVIDER_COLOR: Rgba = Rgba::rgba(0x14, 0xFF, 0xFF, 0xFF);

const TEXT_COLOR: Rgba = Rgba::rgb(0xE7, 0xE9, 0xEE);
const MUTED_COLOR: Rgba = Rgba::rgba(0x8C, 0xFF, 0xFF, 0xFF);
const SUBTLE_COLOR: Rgba = Rgba::rgba(0x66, 0xFF, 0xFF, 0xFF);
const DIM_TEXT_COLOR: Rgba = Rgba::rgba(0x47, 0xFF, 0xFF, 0xFF);
const ACCENT_COLOR: Rgba = Rgba::rgb(0x6E, 0x8B, 0xFF);
const GOOD_COLOR: Rgba = Rgba::rgb(0x4A, 0xDE, 0x80);
const WARN_COLOR: Rgba = Rgba::rgb(0xFB, 0xBF, 0x24);
const BAD_COLOR: Rgba = Rgba::rgb(0xF8, 0x71, 0x71);

const PILL_BG_IDLE: Rgba = Rgba::rgba(0x0D, 0xFF, 0xFF, 0xFF);
const PILL_BORDER_IDLE: Rgba = Rgba::rgba(0x17, 0xFF, 0xFF, 0xFF);
const PILL_BG_HOVER: Rgba = Rgba::rgba(0x1A, 0xFF, 0xFF, 0xFF);
const PILL_BORDER_HOVER: Rgba = Rgba::rgba(0x33, 0xFF, 0xFF, 0xFF);
const PILL_BG_PRESSED: Rgba = Rgba::rgba(0x26, 0xFF, 0xFF, 0xFF);
const PILL_FG_IDLE: Rgba = Rgba::rgba(0xBA, 0xFF, 0xFF, 0xFF);

const PILL_ACTIVE_BG: Rgba = Rgba::rgba(0x38, 0x6E, 0x8B, 0xFF);
const PILL_ACTIVE_BG_HOVER: Rgba = Rgba::rgba(0x4D, 0x6E, 0x8B, 0xFF);
const PILL_ACTIVE_BORDER: Rgba = Rgba::rgba(0x73, 0x6E, 0x8B, 0xFF);
const PILL_ACTIVE_FG: Rgba = Rgba::rgb(0xDC, 0xE4, 0xFF);

const PRIMARY_BTN_BG: Rgba = Rgba::rgb(0x4F, 0x6D, 0xF5);
const PRIMARY_BTN_BG_HOVER: Rgba = Rgba::rgb(0x63, 0x7E, 0xFA);
const PRIMARY_BTN_BORDER: Rgba = Rgba::rgb(0x6E, 0x8B, 0xFF);

const SWITCH_OFF_TRACK: Rgba = Rgba::rgba(0x1F, 0xFF, 0xFF, 0xFF);
const SWITCH_OFF_BORDER: Rgba = Rgba::rgba(0x24, 0xFF, 0xFF, 0xFF);
const SWITCH_ON_TRACK: Rgba = Rgba::rgb(0x4F, 0x6D, 0xF5);
const SWITCH_ON_BORDER: Rgba = Rgba::rgb(0x6E, 0x8B, 0xFF);
const SWITCH_KNOB_OFF: Rgba = Rgba::rgb(0xCB, 0xD5, 0xE1);
const SWITCH_KNOB_ON: Rgba = Rgba::rgb(0xFF, 0xFF, 0xFF);

const ROW_HOVER_BG: Rgba = Rgba::rgba(0x0D, 0xFF, 0xFF, 0xFF);
const TRACK_COLOR: Rgba = Rgba::rgba(0x1A, 0xFF, 0xFF, 0xFF);

const EXIT_BG_HOVER: Rgba = Rgba::rgba(0x2E, 0xF8, 0x71, 0x71);
const EXIT_BORDER_HOVER: Rgba = Rgba::rgba(0x66, 0xF8, 0x71, 0x71);
const EXIT_FG_IDLE: Rgba = Rgba::rgb(0xFC, 0xA5, 0xA5);
const EXIT_FG_HOVER: Rgba = Rgba::rgb(0xFE, 0xCA, 0xCA);

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum QuickMenuEvent {
    OpenTokenUsage,
    ForceRefresh,
    ProviderToggled { provider: ProviderKind, enabled: bool },
    WidgetProviderToggled { provider: ProviderKind, enabled: bool },
    ToggleWidget,
    TogglePin,
    ToggleFixedPosition,
    CenterWidget,
    DisplayToggled { device_name: String, enabled: bool },
    CheckForUpdates,
    InstallUpdate,
    OpenUpdateReleasePage,
    OpenSettings,
    Exit,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct QuickMenuProviderRow {
    pub provider: ProviderKind,
    pub display_name: String,
    pub tracked: bool,
    pub widget_shown: bool,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct QuickMenuDisplayItem {
    pub device_name: String,
    pub display_index: usize,
    pub is_primary: bool,
    pub resolution_label: String,
    pub enabled: bool,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub enum UpdateTone {
    Muted,
    Accent,
    Good,
    Warn,
    Bad,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum UpdatePrimaryAction {
    Install(String),
    Download(String),
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct QuickMenuUpdateInfo {
    pub status_text: String,
    pub status_tone: UpdateTone,
    pub progress_fraction: Option<u8>,
    pub can_check: bool,
    pub is_busy: bool,
    pub primary_action: Option<UpdatePrimaryAction>,
    pub release_url_available: bool,
}

impl QuickMenuUpdateInfo {
    pub fn idle() -> Self {
        Self {
            status_text: "Updates".to_string(),
            status_tone: UpdateTone::Muted,
            progress_fraction: None,
            can_check: true,
            is_busy: false,
            primary_action: None,
            release_url_available: false,
        }
    }

    pub fn from_snapshot(snap: &UpdateSnapshot, app_version: &str) -> Self {
        let _ = app_version;
        match &snap.status {
            UpdateStatus::Idle => Self::idle(),
            UpdateStatus::Checking => Self {
                status_text: "Checking updates…".to_string(),
                status_tone: UpdateTone::Accent,
                progress_fraction: None,
                can_check: false,
                is_busy: true,
                primary_action: None,
                release_url_available: false,
            },
            UpdateStatus::UpToDate => Self {
                status_text: "Up to date".to_string(),
                status_tone: UpdateTone::Good,
                progress_fraction: None,
                can_check: true,
                is_busy: false,
                primary_action: None,
                release_url_available: false,
            },
            UpdateStatus::Available {
                version,
                release_url,
                can_self_update,
                ..
            } => {
                let release_url_available = !release_url.trim().is_empty();
                if *can_self_update {
                    Self {
                        status_text: format!("v{version} available"),
                        status_tone: UpdateTone::Good,
                        progress_fraction: None,
                        can_check: true,
                        is_busy: false,
                        primary_action: Some(UpdatePrimaryAction::Install(version.clone())),
                        release_url_available,
                    }
                } else {
                    Self {
                        status_text: format!("v{version} (read-only)"),
                        status_tone: UpdateTone::Warn,
                        progress_fraction: None,
                        can_check: true,
                        is_busy: false,
                        primary_action: Some(UpdatePrimaryAction::Download(version.clone())),
                        release_url_available,
                    }
                }
            }
            UpdateStatus::Downloading {
                version,
                downloaded_bytes,
                total_bytes,
            } => {
                let progress_fraction = match total_bytes {
                    Some(total) if *total > 0 => {
                        Some(((*downloaded_bytes).saturating_mul(100) / *total).min(100) as u8)
                    }
                    _ => None,
                };
                let status_text = if let Some(pct) = progress_fraction {
                    format!("Downloading v{version} · {pct}%")
                } else {
                    format!(
                        "Downloading v{version} · {:.1} MB",
                        *downloaded_bytes as f64 / 1_048_576.0
                    )
                };
                Self {
                    status_text,
                    status_tone: UpdateTone::Accent,
                    progress_fraction,
                    can_check: false,
                    is_busy: true,
                    primary_action: None,
                    release_url_available: false,
                }
            }
            UpdateStatus::Verifying { version } => Self {
                status_text: format!("Verifying v{version}…"),
                status_tone: UpdateTone::Accent,
                progress_fraction: None,
                can_check: false,
                is_busy: true,
                primary_action: None,
                release_url_available: false,
            },
            UpdateStatus::ReadyToInstall {
                version,
                release_url,
                ..
            } => Self {
                status_text: format!("v{version} ready"),
                status_tone: UpdateTone::Good,
                progress_fraction: None,
                can_check: true,
                is_busy: false,
                primary_action: Some(UpdatePrimaryAction::Install(version.clone())),
                release_url_available: !release_url.trim().is_empty(),
            },
            UpdateStatus::Error {
                message,
                release_url,
            } => {
                let clean: String = message
                    .chars()
                    .map(|c| if c == '\r' || c == '\n' { ' ' } else { c })
                    .collect();
                let trimmed = clean.trim();
                let status_text = if trimmed.is_empty() {
                    "Update error".to_string()
                } else {
                    let short: String = trimmed.chars().take(36).collect();
                    let suffix = if trimmed.chars().count() > 36 { "…" } else { "" };
                    format!("{short}{suffix}")
                };
                Self {
                    status_text,
                    status_tone: UpdateTone::Bad,
                    progress_fraction: None,
                    can_check: true,
                    is_busy: false,
                    primary_action: None,
                    release_url_available: release_url
                        .as_deref()
                        .map(str::trim)
                        .filter(|s| !s.is_empty())
                        .is_some(),
                }
            }
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct QuickMenuState {
    pub app_version: String,
    pub refresh_enabled: bool,
    pub is_refreshing: bool,
    pub widget_on: bool,
    pub widget_pinned: bool,
    pub widget_fixed_position: bool,
    pub providers: Vec<QuickMenuProviderRow>,
    pub displays: Vec<QuickMenuDisplayItem>,
    pub update: QuickMenuUpdateInfo,
}

impl QuickMenuState {
    fn empty() -> Self {
        Self {
            app_version: String::new(),
            refresh_enabled: false,
            is_refreshing: false,
            widget_on: true,
            widget_pinned: false,
            widget_fixed_position: false,
            providers: Vec::new(),
            displays: Vec::new(),
            update: QuickMenuUpdateInfo::idle(),
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
enum HitAction {
    OpenTokenUsage,
    Refresh,
    ToggleProvider(ProviderKind),
    ToggleWidgetProvider(ProviderKind),
    ToggleWidget,
    TogglePin,
    ToggleFixedPosition,
    CenterWidget,
    ToggleDisplay(String),
    CheckForUpdates,
    InstallUpdate,
    OpenUpdateReleasePage,
    OpenSettings,
    Exit,
}

#[derive(Debug, Clone)]
struct Hitbox {
    x: f32,
    y: f32,
    w: f32,
    h: f32,
    action: HitAction,
    enabled: bool,
}

impl Hitbox {
    fn contains(&self, px: f32, py: f32) -> bool {
        px >= self.x && px < self.x + self.w && py >= self.y && py < self.y + self.h
    }
}

thread_local! {
    static MENU_INSTANCES: RefCell<HashMap<isize, Rc<RefCell<MenuInner>>>> = RefCell::new(HashMap::new());
    static PENDING_QUICK_MENU_EVENTS: RefCell<Vec<QuickMenuEvent>> = const { RefCell::new(Vec::new()) };
}

pub fn drain_quick_menu_events() -> Vec<QuickMenuEvent> {
    PENDING_QUICK_MENU_EVENTS.with(|q| std::mem::take(&mut *q.borrow_mut()))
}

struct MenuInner {
    renderer: Rc<RefCell<D2dRenderer>>,
    hwnd: isize,
    acrylic_enabled: bool,
    blur_mode: String,
    opacity_pct: i32,
    visible: bool,
    suppress_deactivate: bool,
    hovering_window: bool,
    hovered_action: Option<HitAction>,
    pressed_action: Option<HitAction>,
    hitboxes: Vec<Hitbox>,
    last_x: i32,
    last_y: i32,
    last_w: i32,
    last_h: i32,
    last_anchor: Option<AnchorRect>,
    state: QuickMenuState,
}

pub struct QuickMenu {
    inner: Rc<RefCell<MenuInner>>,
}

impl QuickMenu {
    pub fn new(renderer: Rc<RefCell<D2dRenderer>>) -> Self {
        ensure_class_registered();
        let inner = Rc::new(RefCell::new(MenuInner {
            renderer,
            hwnd: 0,
            acrylic_enabled: false,
            blur_mode: POPUP_BLUR_ACRYLIC.to_string(),
            opacity_pct: DEFAULT_POPUP_OPACITY,
            visible: false,
            suppress_deactivate: false,
            hovering_window: false,
            hovered_action: None,
            pressed_action: None,
            hitboxes: Vec::new(),
            last_x: i32::MIN,
            last_y: i32::MIN,
            last_w: 0,
            last_h: 0,
            last_anchor: None,
            state: QuickMenuState::empty(),
        }));
        Self { inner }
    }

    pub fn set_backdrop(&self, blur_mode: &str, opacity_pct: i32) {
        let norm_mode = crate::config::OverlayConfig::normalize_popup_blur_mode(Some(blur_mode));
        let norm_opacity = opacity_pct.clamp(
            crate::config::MIN_POPUP_OPACITY,
            crate::config::MAX_POPUP_OPACITY,
        );
        let (hwnd, changed, is_vis) = {
            let mut inner = self.inner.borrow_mut();
            let diff = inner.blur_mode != norm_mode || inner.opacity_pct != norm_opacity;
            inner.blur_mode = norm_mode.clone();
            inner.opacity_pct = norm_opacity;
            (inner.hwnd, diff, inner.visible)
        };
        if changed && hwnd != 0 {
            let ok = apply_popup_backdrop(hwnd as _, &norm_mode, norm_opacity);
            self.inner.borrow_mut().acrylic_enabled = ok;
            if is_vis {
                self.paint_detached(false);
            }
        }
    }

    pub fn is_visible(&self) -> bool {
        let inner = self.inner.borrow();
        inner.visible && inner.hwnd != 0 && unsafe { IsWindowVisible(inner.hwnd as _) } != 0
    }

    pub fn show(&self, anchor: AnchorRect, state: QuickMenuState) {
        ensure_window_created(&self.inner);
        let (hwnd, was_visible, win_x, win_y, win_w, win_h) = {
            let mut inner = self.inner.borrow_mut();
            if inner.hwnd == 0 {
                return;
            }
            let was_vis = inner.visible && unsafe { IsWindowVisible(inner.hwnd as _) } != 0;
            inner.last_anchor = Some(anchor.clone());
            inner.state = state;
            inner.visible = true;
            inner.suppress_deactivate = true;
            inner.hovered_action = None;
            inner.pressed_action = None;

            let s = inner.scale();
            let (w, h) = measure_menu_window_size(&inner.state, s as f32);
            let (x, y) = compute_menu_position(Some(&anchor), s, w, h);
            inner.last_x = x;
            inner.last_y = y;
            inner.last_w = w;
            inner.last_h = h;
            (inner.hwnd, was_vis, x, y, w, h)
        };

        if !was_visible {
            let cloaked = set_window_cloaked(hwnd, true);
            unsafe {
                SetWindowPos(
                    hwnd as _,
                    HWND_TOPMOST,
                    win_x,
                    win_y,
                    win_w,
                    win_h,
                    SWP_NOACTIVATE | SWP_NOCOPYBITS,
                );
                ShowWindow(hwnd as _, SW_SHOW);
            }
            self.paint_detached(false);
            if cloaked {
                flush_dwm();
                set_window_cloaked(hwnd, false);
            }
        } else {
            unsafe {
                SetWindowPos(
                    hwnd as _,
                    HWND_TOPMOST,
                    win_x,
                    win_y,
                    win_w,
                    win_h,
                    SWP_NOACTIVATE | SWP_NOCOPYBITS,
                );
            }
            self.paint_detached(false);
        }

        unsafe {
            SetForegroundWindow(hwnd as _);
            SetFocus(hwnd as _);
        }
        if let Ok(mut inner) = self.inner.try_borrow_mut() {
            inner.suppress_deactivate = false;
        }
    }

    pub fn update_if_visible(&self, state: QuickMenuState) {
        if !self.is_visible() {
            return;
        }
        let (hwnd, geometry_changed, win_x, win_y, win_w, win_h) = {
            let mut inner = self.inner.borrow_mut();
            if !inner.visible || inner.hwnd == 0 {
                return;
            }
            inner.state = state;
            inner.suppress_deactivate = true;
            let s = inner.scale();
            let (w, h) = measure_menu_window_size(&inner.state, s as f32);
            let anchor = inner.last_anchor.clone();
            let (x, y) = compute_menu_position(anchor.as_ref(), s, w, h);
            let geom = x != inner.last_x || y != inner.last_y || w != inner.last_w || h != inner.last_h;
            inner.last_x = x;
            inner.last_y = y;
            inner.last_w = w;
            inner.last_h = h;
            (inner.hwnd, geom, x, y, w, h)
        };

        if geometry_changed {
            unsafe {
                flush_dwm();
                SetWindowPos(
                    hwnd as _,
                    HWND_TOPMOST,
                    win_x,
                    win_y,
                    win_w,
                    win_h,
                    SWP_NOACTIVATE | SWP_NOCOPYBITS,
                );
            }
        }
        self.paint_detached(false);

        if let Ok(mut inner) = self.inner.try_borrow_mut() {
            inner.suppress_deactivate = false;
        }
    }

    pub fn hide(&self) {
        let hwnd = {
            let mut inner = self.inner.borrow_mut();
            inner.mark_hidden();
            inner.hwnd
        };
        if hwnd != 0 {
            set_window_cloaked(hwnd, false);
            unsafe {
                ShowWindow(hwnd as _, SW_HIDE);
            }
        }
    }

    fn paint_detached(&self, force_in_place_only: bool) {
        let _ = force_in_place_only;
        paint_menu_detached(&self.inner, None);
    }
}

impl Drop for QuickMenu {
    fn drop(&mut self) {
        let hwnd = {
            let mut inner = self.inner.borrow_mut();
            inner.mark_hidden();
            let h = inner.hwnd;
            inner.hwnd = 0;
            h
        };
        if hwnd != 0 {
            MENU_INSTANCES.with(|m| m.borrow_mut().remove(&hwnd));
            unsafe {
                DestroyWindow(hwnd as _);
            }
        }
    }
}

fn create_menu_hwnd(mode: &str, opacity: i32) -> (isize, bool) {
    let cls = to_wide(CLASS_NAME);
    let title = to_wide("CockpitOverlayQuickMenu");
    let hinst = unsafe { GetModuleHandleW(std::ptr::null()) };
    let hwnd = unsafe {
        CreateWindowExW(
            WS_EX_TOOLWINDOW | WS_EX_TOPMOST,
            cls.as_ptr(),
            title.as_ptr(),
            WS_POPUP,
            0,
            0,
            10,
            10,
            std::ptr::null_mut(),
            std::ptr::null_mut(),
            hinst,
            std::ptr::null(),
        )
    } as isize;
    if hwnd != 0 {
        let acrylic = apply_popup_backdrop(hwnd as _, mode, opacity);
        (hwnd, acrylic)
    } else {
        (0, false)
    }
}

fn ensure_window_created(inner_rc: &Rc<RefCell<MenuInner>>) {
    let (need_create, mode, opacity) = {
        let inner = inner_rc.borrow();
        (inner.hwnd == 0, inner.blur_mode.clone(), inner.opacity_pct)
    };
    if !need_create {
        return;
    }
    let (hwnd, acrylic) = create_menu_hwnd(&mode, opacity);
    if hwnd == 0 {
        return;
    }
    {
        let mut inner = inner_rc.borrow_mut();
        inner.hwnd = hwnd;
        inner.acrylic_enabled = acrylic;
    }
    MENU_INSTANCES.with(|m| m.borrow_mut().insert(hwnd, Rc::clone(inner_rc)));
}

impl MenuInner {
    fn mark_hidden(&mut self) {
        self.visible = false;
        self.suppress_deactivate = false;
        self.hovering_window = false;
        self.hovered_action = None;
        self.pressed_action = None;
        self.last_x = i32::MIN;
        self.last_y = i32::MIN;
        self.last_w = 0;
        self.last_h = 0;
    }

    fn scale(&self) -> f64 {
        if let Some(ref a) = self.last_anchor {
            if a.scale > 0.0 && a.scale.is_finite() {
                return a.scale;
            }
        }
        if self.hwnd != 0 {
            let dpi = unsafe { GetDpiForWindow(self.hwnd as _) };
            if dpi > 0 {
                return dpi as f64 / 96.0;
            }
        }
        1.0
    }
}

#[derive(Clone)]
struct RenderSnapshot {
    renderer: Rc<RefCell<D2dRenderer>>,
    hwnd: isize,
    w: i32,
    h: i32,
    scale: f32,
    acrylic_enabled: bool,
    blur_mode: String,
    opacity_pct: i32,
    state: QuickMenuState,
    hovered_action: Option<HitAction>,
    pressed_action: Option<HitAction>,
}

fn paint_menu_detached(
    inner_rc: &Rc<RefCell<MenuInner>>,
    target_hdc: Option<windows_sys::Win32::Graphics::Gdi::HDC>,
) {
    let snap_opt = inner_rc.try_borrow().ok().and_then(|inner| {
        if inner.hwnd == 0 || inner.last_w <= 0 || inner.last_h <= 0 {
            return None;
        }
        Some(RenderSnapshot {
            renderer: Rc::clone(&inner.renderer),
            hwnd: inner.hwnd,
            w: inner.last_w,
            h: inner.last_h,
            scale: inner.scale() as f32,
            acrylic_enabled: inner.acrylic_enabled,
            blur_mode: inner.blur_mode.clone(),
            opacity_pct: inner.opacity_pct,
            state: inner.state.clone(),
            hovered_action: inner.hovered_action.clone(),
            pressed_action: inner.pressed_action.clone(),
        })
    });

    let Some(snap) = snap_opt else {
        return;
    };

    let mut new_hitboxes: Vec<Hitbox> = Vec::new();
    let draw_res = {
        let mut renderer = snap.renderer.borrow_mut();
        let draw_fn = |ctx: &mut DrawCtx<'_>| -> Result<(), String> {
            draw_quick_menu(ctx, &snap, &mut new_hitboxes);
            Ok(())
        };
        if let Some(hdc) = target_hdc {
            renderer.render_into_hdc(hdc, snap.w, snap.h, draw_fn)
        } else {
            renderer.render_and_present_popup(snap.hwnd, snap.w, snap.h, draw_fn, || {})
        }
    };

    if draw_res.is_ok() {
        if let Ok(mut inner) = inner_rc.try_borrow_mut() {
            inner.hitboxes = new_hitboxes;
        }
    }
}

fn divider_thickness(s: f32) -> f32 {
    (1.0 * s).max(1.0)
}

pub(crate) fn measure_menu_window_size(state: &QuickMenuState, s: f32) -> (i32, i32) {
    let w = (MENU_WIDTH_DIP * s).round() as i32;
    let h = measure_menu_height(state, s).ceil() as i32;
    (w, h)
}

pub(crate) fn measure_menu_height(state: &QuickMenuState, s: f32) -> f32 {
    let div_h = divider_thickness(s);
    let mut h = INNER_PAD_Y_DIP * s;

    // Header
    h += HEADER_H_DIP * s + 4.0 * s + div_h + 5.0 * s;

    // Quick actions
    h += QUICK_ACTIONS_H_DIP * s + 5.0 * s + div_h + 5.0 * s;

    // Providers matrix
    h += PROVIDERS_HDR_H_DIP * s;
    if state.providers.is_empty() {
        h += PROVIDER_ROW_H_DIP * s;
    } else {
        let count = state.providers.len();
        h += count as f32 * (PROVIDER_ROW_H_DIP * s)
            + (count.saturating_sub(1) as f32) * (PROVIDER_ROW_GAP_DIP * s);
    }
    h += 5.0 * s + div_h + 5.0 * s;

    // Taskbar widget + position controls + multi-display chips
    h += TASKBAR_ROW_H_DIP * s + POSITION_TOP_GAP_DIP * s + POSITION_ROW_H_DIP * s;
    if state.displays.len() > 1 {
        let display_rows = (state.displays.len() + 3) / 4;
        h += DISPLAY_TOP_GAP_DIP * s
            + (display_rows as f32) * (DISPLAY_ROW_H_DIP * s)
            + (display_rows.saturating_sub(1) as f32) * (DISPLAY_ROW_GAP_DIP * s);
    }
    h += 5.0 * s + div_h + 5.0 * s;

    // Updates row
    h += UPDATES_ROW_H_DIP * s;
    if state.update.progress_fraction.is_some() {
        h += UPDATES_PROGRESS_EXTRA_H_DIP * s;
    }
    h += 5.0 * s + div_h + 5.0 * s;

    // Footer
    h += FOOTER_ROW_H_DIP * s;
    h += INNER_PAD_Y_DIP * s;
    h
}

fn draw_quick_menu(ctx: &mut DrawCtx<'_>, snap: &RenderSnapshot, hitboxes: &mut Vec<Hitbox>) {
    let s = snap.scale;
    let card_w = snap.w as f32;
    let card_h = snap.h as f32;
    let x0 = INNER_PAD_X_DIP * s;
    let content_w = card_w - x0 * 2.0;
    let div_h = divider_thickness(s);

    // Background + subtle border
    let alpha = ((snap.opacity_pct.clamp(20, 100) as f32 / 100.0) * 255.0).round() as u8;
    let bg = if snap.acrylic_enabled && snap.blur_mode == POPUP_BLUR_ACRYLIC {
        ACRYLIC_TINT_COLOR
    } else if snap.acrylic_enabled {
        Rgba::rgba(alpha, 0x14, 0x17, 0x1E)
    } else {
        FALLBACK_BG_COLOR
    };
    let border = if snap.acrylic_enabled {
        ACRYLIC_BORDER_COLOR
    } else {
        FALLBACK_BORDER_COLOR
    };
    ctx.fill_rect(0.0, 0.0, card_w, card_h, bg);
    ctx.stroke_rounded_rect(
        0.5,
        0.5,
        card_w - 1.0,
        card_h - 1.0,
        if snap.acrylic_enabled { 8.0 * s } else { 2.0 },
        (1.0 * s).max(1.0),
        border,
    );

    let is_hovered = |a: &HitAction| snap.hovered_action.as_ref() == Some(a);
    let is_pressed = |a: &HitAction| snap.pressed_action.as_ref() == Some(a);

    let mut y = INNER_PAD_Y_DIP * s;

    // --- Header ---
    let header_h = HEADER_H_DIP * s;
    let dot_r = 2.75 * s;
    ctx.fill_ellipse(x0 + dot_r, y + header_h / 2.0, dot_r, dot_r, ACCENT_COLOR);
    let (_, title_h) = ctx.measure(None, true, 11.5 * s, "CockpitOverlay", None);
    ctx.draw_text(
        None,
        true,
        11.5 * s,
        "CockpitOverlay",
        x0 + dot_r * 2.0 + 6.0 * s,
        y + (header_h - title_h) / 2.0,
        TEXT_COLOR,
        None,
    );
    let ver_label = format!("v{}", snap.state.app_version);
    let (vw, vh) = ctx.measure(None, false, 10.0 * s, &ver_label, None);
    ctx.draw_text(
        None,
        false,
        10.0 * s,
        &ver_label,
        x0 + content_w - vw,
        y + (header_h - vh) / 2.0,
        SUBTLE_COLOR,
        None,
    );
    y += header_h + 4.0 * s;
    ctx.fill_rect(x0, y, content_w, div_h, DIVIDER_COLOR);
    y += div_h + 5.0 * s;

    // --- Quick Actions Row ---
    let qa_h = QUICK_ACTIONS_H_DIP * s;
    let qa_gap = 5.0 * s;
    let token_w = ((content_w - qa_gap) * 0.56).round();
    let refresh_x = x0 + token_w + qa_gap;
    let refresh_w = content_w - token_w - qa_gap;

    let token_act = HitAction::OpenTokenUsage;
    draw_pill_surface(
        ctx,
        x0,
        y,
        token_w,
        qa_h,
        5.5 * s,
        is_hovered(&token_act),
        is_pressed(&token_act),
        true,
        false,
        s,
    );
    let token_fg = if is_hovered(&token_act) {
        TEXT_COLOR
    } else {
        PILL_FG_IDLE
    };
    let icon_sz = 10.5 * s;
    let (tlw, tlh) = ctx.measure(None, true, 10.5 * s, "Token usage", None);
    let token_group_w = icon_sz + 5.0 * s + tlw;
    let token_gx = x0 + (token_w - token_group_w) / 2.0;
    ctx.draw_bars_chart_icon(
        token_gx,
        y + (qa_h - icon_sz) / 2.0,
        icon_sz,
        (1.4 * s).max(1.0),
        ACCENT_COLOR,
    );
    ctx.draw_text(
        None,
        true,
        10.5 * s,
        "Token usage",
        token_gx + icon_sz + 5.0 * s,
        y + (qa_h - tlh) / 2.0,
        token_fg,
        None,
    );
    hitboxes.push(Hitbox {
        x: x0,
        y,
        w: token_w,
        h: qa_h,
        action: token_act,
        enabled: true,
    });

    let refresh_act = HitAction::Refresh;
    let refresh_en = snap.state.refresh_enabled;
    draw_pill_surface(
        ctx,
        refresh_x,
        y,
        refresh_w,
        qa_h,
        5.5 * s,
        refresh_en && is_hovered(&refresh_act),
        refresh_en && is_pressed(&refresh_act),
        refresh_en,
        false,
        s,
    );
    let refresh_label = if snap.state.is_refreshing {
        "Refreshing…"
    } else {
        "↻ Refresh"
    };
    let refresh_fg = if !refresh_en {
        DIM_TEXT_COLOR
    } else if is_hovered(&refresh_act) {
        TEXT_COLOR
    } else {
        PILL_FG_IDLE
    };
    let (rlw, rlh) = ctx.measure(None, true, 10.5 * s, refresh_label, None);
    ctx.draw_text(
        None,
        true,
        10.5 * s,
        refresh_label,
        refresh_x + (refresh_w - rlw) / 2.0,
        y + (qa_h - rlh) / 2.0,
        refresh_fg,
        None,
    );
    hitboxes.push(Hitbox {
        x: refresh_x,
        y,
        w: refresh_w,
        h: qa_h,
        action: refresh_act,
        enabled: refresh_en,
    });

    y += qa_h + 5.0 * s;
    ctx.fill_rect(x0, y, content_w, div_h, DIVIDER_COLOR);
    y += div_h + 5.0 * s;

    // --- Providers Matrix ---
    let hdr_h = PROVIDERS_HDR_H_DIP * s;
    let track_col_w = 34.0 * s;
    let bar_col_w = 28.0 * s;
    let col_gap = 5.0 * s;
    let bar_col_x = x0 + content_w - bar_col_w;
    let track_col_x = bar_col_x - col_gap - track_col_w;

    let (_, ph_h) = ctx.measure(None, true, 9.0 * s, "PROVIDERS", None);
    ctx.draw_text(
        None,
        true,
        9.0 * s,
        "PROVIDERS",
        x0,
        y + (hdr_h - ph_h) / 2.0,
        SUBTLE_COLOR,
        None,
    );
    let (tw, th) = ctx.measure(None, true, 9.0 * s, "Track", None);
    ctx.draw_text(
        None,
        true,
        9.0 * s,
        "Track",
        track_col_x + (track_col_w - tw) / 2.0,
        y + (hdr_h - th) / 2.0,
        SUBTLE_COLOR,
        None,
    );
    let (bw, bh) = ctx.measure(None, true, 9.0 * s, "Bar", None);
    ctx.draw_text(
        None,
        true,
        9.0 * s,
        "Bar",
        bar_col_x + (bar_col_w - bw) / 2.0,
        y + (hdr_h - bh) / 2.0,
        SUBTLE_COLOR,
        None,
    );
    y += hdr_h;

    let row_h = PROVIDER_ROW_H_DIP * s;
    if snap.state.providers.is_empty() {
        let (_, eh) = ctx.measure(None, false, 10.5 * s, "No providers found", None);
        ctx.draw_text(
            None,
            false,
            10.5 * s,
            "No providers found",
            x0,
            y + (row_h - eh) / 2.0,
            MUTED_COLOR,
            None,
        );
        y += row_h;
    } else {
        for (idx, row) in snap.state.providers.iter().enumerate() {
            if idx > 0 {
                y += PROVIDER_ROW_GAP_DIP * s;
            }
            let track_act = HitAction::ToggleProvider(row.provider);
            let bar_act = HitAction::ToggleWidgetProvider(row.provider);
            let row_hovered = is_hovered(&track_act) || is_hovered(&bar_act);
            if row_hovered {
                ctx.fill_rounded_rect(x0 - 3.0 * s, y, content_w + 6.0 * s, row_h, 5.5 * s, ROW_HOVER_BG);
            }

            let p_icon_sz = 12.0 * s;
            let icon_col = if row.tracked {
                TEXT_COLOR
            } else {
                SUBTLE_COLOR
            };
            let name_col = if row.tracked {
                TEXT_COLOR
            } else {
                MUTED_COLOR
            };
            ctx.draw_provider_icon(
                row.provider,
                x0.round(),
                (y + (row_h - p_icon_sz) / 2.0).round(),
                p_icon_sz,
                icon_col,
            );
            let name_x = x0 + p_icon_sz + 6.0 * s;
            let name_max_w = (track_col_x - 5.0 * s - name_x).max(24.0);
            let (_, nh) = ctx.measure(None, false, 11.0 * s, &row.display_name, None);
            ctx.draw_text_ellipsis(
                None,
                false,
                11.0 * s,
                &row.display_name,
                name_x,
                y + (row_h - nh) / 2.0,
                name_max_w,
                name_col,
            );

            // Track toggle switch
            let sw_w = 26.0 * s;
            let sw_h = 14.0 * s;
            let sw_x = track_col_x + (track_col_w - sw_w) / 2.0;
            let sw_y = y + (row_h - sw_h) / 2.0;
            draw_toggle_switch(
                ctx,
                sw_x,
                sw_y,
                sw_w,
                sw_h,
                row.tracked,
                is_hovered(&track_act),
                s,
            );
            hitboxes.push(Hitbox {
                x: track_col_x,
                y,
                w: track_col_w,
                h: row_h,
                action: track_act,
                enabled: true,
            });

            // Bar visibility check-pill
            let chk_w = 22.0 * s;
            let chk_h = 16.0 * s;
            let chk_x = bar_col_x + (bar_col_w - chk_w) / 2.0;
            let chk_y = y + (row_h - chk_h) / 2.0;
            let bar_active = row.tracked && row.widget_shown;
            draw_pill_surface(
                ctx,
                chk_x,
                chk_y,
                chk_w,
                chk_h,
                4.5 * s,
                row.tracked && is_hovered(&bar_act),
                row.tracked && is_pressed(&bar_act),
                row.tracked,
                bar_active,
                s,
            );
            if bar_active {
                let ic_sz = 9.0 * s;
                ctx.draw_check_icon(
                    chk_x + (chk_w - ic_sz) / 2.0,
                    chk_y + (chk_h - ic_sz) / 2.0,
                    ic_sz,
                    (1.4 * s).max(1.0),
                    PILL_ACTIVE_FG,
                );
            }
            hitboxes.push(Hitbox {
                x: bar_col_x,
                y,
                w: bar_col_w,
                h: row_h,
                action: bar_act,
                enabled: row.tracked,
            });

            y += row_h;
        }
    }

    y += 5.0 * s;
    ctx.fill_rect(x0, y, content_w, div_h, DIVIDER_COLOR);
    y += div_h + 5.0 * s;

    // --- Taskbar Widget & Multi-Display Chips ---
    let tb_h = TASKBAR_ROW_H_DIP * s;
    let tb_act = HitAction::ToggleWidget;
    if is_hovered(&tb_act) {
        ctx.fill_rounded_rect(x0 - 3.0 * s, y, content_w + 6.0 * s, tb_h, 5.5 * s, ROW_HOVER_BG);
    }
    let (_, tbh) = ctx.measure(None, false, 11.0 * s, "Taskbar widget", None);
    ctx.draw_text(
        None,
        false,
        11.0 * s,
        "Taskbar widget",
        x0,
        y + (tb_h - tbh) / 2.0,
        if snap.state.widget_on {
            TEXT_COLOR
        } else {
            MUTED_COLOR
        },
        None,
    );
    let sw_w = 26.0 * s;
    let sw_h = 14.0 * s;
    draw_toggle_switch(
        ctx,
        x0 + content_w - sw_w,
        y + (tb_h - sw_h) / 2.0,
        sw_w,
        sw_h,
        snap.state.widget_on,
        is_hovered(&tb_act),
        s,
    );
    hitboxes.push(Hitbox {
        x: x0 - 3.0 * s,
        y,
        w: content_w + 6.0 * s,
        h: tb_h,
        action: tb_act,
        enabled: true,
    });
    y += tb_h;

    // Position pills: [ Pin ] [ Fixed ] [ Center ]
    y += POSITION_TOP_GAP_DIP * s;
    let pos_h = POSITION_ROW_H_DIP * s;
    let pos_gap = 4.0 * s;
    let base_pill_w = ((content_w - pos_gap * 2.0) / 3.0).round();
    let pos_buttons = [
        (
            "Pin",
            snap.state.widget_pinned,
            true,
            HitAction::TogglePin,
            base_pill_w,
        ),
        (
            "Fixed",
            snap.state.widget_fixed_position,
            true,
            HitAction::ToggleFixedPosition,
            base_pill_w,
        ),
        (
            "Center",
            false,
            snap.state.widget_on,
            HitAction::CenterWidget,
            content_w - pos_gap * 2.0 - base_pill_w * 2.0,
        ),
    ];
    let mut px_cur = x0;
    for (label, active, enabled, act, pw) in pos_buttons {
        let hovered = enabled && is_hovered(&act);
        let pressed = enabled && is_pressed(&act);
        draw_pill_surface(
            ctx,
            px_cur,
            y,
            pw,
            pos_h,
            4.5 * s,
            hovered,
            pressed,
            enabled,
            active,
            s,
        );
        let fg = if !enabled {
            DIM_TEXT_COLOR
        } else if active {
            PILL_ACTIVE_FG
        } else if hovered {
            TEXT_COLOR
        } else {
            PILL_FG_IDLE
        };
        let (lw, lh) = ctx.measure(None, true, 10.0 * s, label, None);
        ctx.draw_text(
            None,
            true,
            10.0 * s,
            label,
            px_cur + (pw - lw) / 2.0,
            y + (pos_h - lh) / 2.0,
            fg,
            None,
        );
        hitboxes.push(Hitbox {
            x: px_cur,
            y,
            w: pw,
            h: pos_h,
            action: act,
            enabled,
        });
        px_cur += pw + pos_gap;
    }
    y += pos_h;

    if snap.state.displays.len() > 1 {
        y += DISPLAY_TOP_GAP_DIP * s;
        let disp_row_h = DISPLAY_ROW_H_DIP * s;

        let hovered_resolution = match snap.hovered_action {
            Some(HitAction::ToggleDisplay(ref dev)) => snap
                .state
                .displays
                .iter()
                .find(|d| d.device_name == *dev)
                .map(|d| d.resolution_label.as_str())
                .filter(|lbl| !lbl.is_empty()),
            _ => None,
        };
        let disp_label = hovered_resolution.unwrap_or("Displays");
        let disp_label_col = if hovered_resolution.is_some() {
            MUTED_COLOR
        } else {
            SUBTLE_COLOR
        };
        let (_, dlh) = ctx.measure(None, false, 10.0 * s, disp_label, None);
        ctx.draw_text_ellipsis(
            None,
            false,
            10.0 * s,
            disp_label,
            x0,
            y + (disp_row_h - dlh) / 2.0,
            66.0 * s,
            disp_label_col,
        );

        let chip_w = 29.0 * s;
        let chip_gap = 3.5 * s;
        let total_chunks = (snap.state.displays.len() + 3) / 4;
        for (chunk_idx, chunk) in snap.state.displays.chunks(4).enumerate() {
            let row_y = y + (chunk_idx as f32) * (disp_row_h + DISPLAY_ROW_GAP_DIP * s);
            let total_w = chunk.len() as f32 * chip_w + (chunk.len().saturating_sub(1) as f32) * chip_gap;
            let mut cx = x0 + content_w - total_w;
            for d in chunk {
                let chip_act = HitAction::ToggleDisplay(d.device_name.clone());
                let active = snap.state.widget_on && d.enabled;
                draw_pill_surface(
                    ctx,
                    cx,
                    row_y,
                    chip_w,
                    disp_row_h,
                    4.5 * s,
                    is_hovered(&chip_act),
                    is_pressed(&chip_act),
                    true,
                    active,
                    s,
                );
                let label = if d.is_primary {
                    format!("{}★", d.display_index)
                } else {
                    format!("{}", d.display_index)
                };
                let fg = if active {
                    PILL_ACTIVE_FG
                } else if is_hovered(&chip_act) {
                    TEXT_COLOR
                } else {
                    MUTED_COLOR
                };
                let (lw, lh) = ctx.measure(None, true, 10.0 * s, &label, None);
                ctx.draw_text(
                    None,
                    true,
                    10.0 * s,
                    &label,
                    cx + (chip_w - lw) / 2.0,
                    row_y + (disp_row_h - lh) / 2.0,
                    fg,
                    None,
                );
                hitboxes.push(Hitbox {
                    x: cx,
                    y: row_y,
                    w: chip_w,
                    h: disp_row_h,
                    action: chip_act,
                    enabled: true,
                });
                cx += chip_w + chip_gap;
            }
        }
        y += (total_chunks as f32) * disp_row_h
            + (total_chunks.saturating_sub(1) as f32) * (DISPLAY_ROW_GAP_DIP * s);
    }

    y += 5.0 * s;
    ctx.fill_rect(x0, y, content_w, div_h, DIVIDER_COLOR);
    y += div_h + 5.0 * s;

    // --- Live Updates Row ---
    let upd_row_h = UPDATES_ROW_H_DIP * s;
    let btn_h = 20.0 * s;
    let btn_y = y + (upd_row_h - btn_h) / 2.0;
    let mut right_edge = x0 + content_w;

    if snap.state.update.release_url_available {
        let link_sz = btn_h;
        let link_x = right_edge - link_sz;
        let link_act = HitAction::OpenUpdateReleasePage;
        draw_pill_surface(
            ctx,
            link_x,
            btn_y,
            link_sz,
            btn_h,
            4.5 * s,
            is_hovered(&link_act),
            is_pressed(&link_act),
            true,
            false,
            s,
        );
        let ic_sz = 9.5 * s;
        ctx.draw_external_link_icon(
            link_x + (link_sz - ic_sz) / 2.0,
            btn_y + (btn_h - ic_sz) / 2.0,
            ic_sz,
            (1.25 * s).max(1.0),
            if is_hovered(&link_act) {
                TEXT_COLOR
            } else {
                PILL_FG_IDLE
            },
        );
        hitboxes.push(Hitbox {
            x: link_x,
            y: btn_y,
            w: link_sz,
            h: btn_h,
            action: link_act,
            enabled: true,
        });
        right_edge = link_x - 3.5 * s;
    }

    let (btn_label, btn_act, btn_enabled, btn_vibrant) = match &snap.state.update.primary_action {
        Some(UpdatePrimaryAction::Install(_)) => ("Install", HitAction::InstallUpdate, true, true),
        Some(UpdatePrimaryAction::Download(_)) => {
            ("Download", HitAction::OpenUpdateReleasePage, true, true)
        }
        None => {
            let lbl = if snap.state.update.is_busy {
                "…"
            } else if snap.state.update.status_tone == UpdateTone::Bad {
                "Retry"
            } else {
                "Check"
            };
            (
                lbl,
                HitAction::CheckForUpdates,
                snap.state.update.can_check,
                false,
            )
        }
    };
    let (blw, blh) = ctx.measure(None, true, 10.0 * s, btn_label, None);
    let btn_w = (blw + 14.0 * s).max(42.0 * s);
    let btn_x = right_edge - btn_w;
    if btn_vibrant {
        let bg_col = if is_hovered(&btn_act) {
            PRIMARY_BTN_BG_HOVER
        } else {
            PRIMARY_BTN_BG
        };
        ctx.fill_rounded_rect(btn_x, btn_y, btn_w, btn_h, 4.5 * s, bg_col);
        ctx.stroke_rounded_rect(
            btn_x,
            btn_y,
            btn_w,
            btn_h,
            4.5 * s,
            (1.0 * s).max(1.0),
            PRIMARY_BTN_BORDER,
        );
    } else {
        draw_pill_surface(
            ctx,
            btn_x,
            btn_y,
            btn_w,
            btn_h,
            4.5 * s,
            btn_enabled && is_hovered(&btn_act),
            btn_enabled && is_pressed(&btn_act),
            btn_enabled,
            false,
            s,
        );
    }
    let btn_fg = if !btn_enabled {
        DIM_TEXT_COLOR
    } else if btn_vibrant || is_hovered(&btn_act) {
        Rgba::rgb(0xFF, 0xFF, 0xFF)
    } else {
        PILL_FG_IDLE
    };
    ctx.draw_text(
        None,
        true,
        10.0 * s,
        btn_label,
        btn_x + (btn_w - blw) / 2.0,
        btn_y + (btn_h - blh) / 2.0,
        btn_fg,
        None,
    );
    hitboxes.push(Hitbox {
        x: btn_x,
        y: btn_y,
        w: btn_w,
        h: btn_h,
        action: btn_act,
        enabled: btn_enabled,
    });
    right_edge = btn_x - 6.0 * s;

    let status_dot_col = match snap.state.update.status_tone {
        UpdateTone::Muted => SUBTLE_COLOR,
        UpdateTone::Accent => ACCENT_COLOR,
        UpdateTone::Good => GOOD_COLOR,
        UpdateTone::Warn => WARN_COLOR,
        UpdateTone::Bad => BAD_COLOR,
    };
    let s_dot_r = 2.5 * s;
    ctx.fill_ellipse(
        x0 + s_dot_r,
        y + upd_row_h / 2.0,
        s_dot_r,
        s_dot_r,
        status_dot_col,
    );
    let status_x = x0 + s_dot_r * 2.0 + 6.0 * s;
    let status_max_w = (right_edge - status_x).max(24.0);
    let status_col = match snap.state.update.status_tone {
        UpdateTone::Muted => MUTED_COLOR,
        UpdateTone::Accent => TEXT_COLOR,
        UpdateTone::Good => GOOD_COLOR,
        UpdateTone::Warn => WARN_COLOR,
        UpdateTone::Bad => BAD_COLOR,
    };
    let (_, slh) = ctx.measure(None, false, 10.5 * s, &snap.state.update.status_text, None);
    ctx.draw_text_ellipsis(
        None,
        false,
        10.5 * s,
        &snap.state.update.status_text,
        status_x,
        y + (upd_row_h - slh) / 2.0,
        status_max_w,
        status_col,
    );
    y += upd_row_h;

    if let Some(pct) = snap.state.update.progress_fraction {
        let bar_y = y + 2.0 * s;
        let bar_h = 3.0 * s;
        ctx.fill_rounded_rect(x0, bar_y, content_w, bar_h, 1.5 * s, TRACK_COLOR);
        if pct > 0 {
            let fill_w = (content_w * (pct as f32 / 100.0)).clamp(bar_h, content_w);
            ctx.fill_rounded_rect(x0, bar_y, fill_w, bar_h, 1.5 * s, ACCENT_COLOR);
        }
        y += UPDATES_PROGRESS_EXTRA_H_DIP * s;
    }

    y += 5.0 * s;
    ctx.fill_rect(x0, y, content_w, div_h, DIVIDER_COLOR);
    y += div_h + 5.0 * s;

    // --- Footer Row ---
    let foot_h = FOOTER_ROW_H_DIP * s;
    let foot_gap = 5.0 * s;
    let settings_w = ((content_w - foot_gap) * 0.67).round();
    let exit_x = x0 + settings_w + foot_gap;
    let exit_w = content_w - settings_w - foot_gap;

    let settings_act = HitAction::OpenSettings;
    draw_pill_surface(
        ctx,
        x0,
        y,
        settings_w,
        foot_h,
        5.5 * s,
        is_hovered(&settings_act),
        is_pressed(&settings_act),
        true,
        false,
        s,
    );
    let set_ic_sz = 10.5 * s;
    let (slw, slh2) = ctx.measure(None, true, 10.5 * s, "Settings…", None);
    let set_group_w = set_ic_sz + 5.0 * s + slw;
    let set_gx = x0 + (settings_w - set_group_w) / 2.0;
    let set_fg = if is_hovered(&settings_act) {
        TEXT_COLOR
    } else {
        PILL_FG_IDLE
    };
    ctx.draw_sliders_icon(
        set_gx,
        y + (foot_h - set_ic_sz) / 2.0,
        set_ic_sz,
        (1.3 * s).max(1.0),
        set_fg,
    );
    ctx.draw_text(
        None,
        true,
        10.5 * s,
        "Settings…",
        set_gx + set_ic_sz + 5.0 * s,
        y + (foot_h - slh2) / 2.0,
        set_fg,
        None,
    );
    hitboxes.push(Hitbox {
        x: x0,
        y,
        w: settings_w,
        h: foot_h,
        action: settings_act,
        enabled: true,
    });

    let exit_act = HitAction::Exit;
    let exit_hov = is_hovered(&exit_act);
    let exit_bg = if is_pressed(&exit_act) || exit_hov {
        EXIT_BG_HOVER
    } else {
        PILL_BG_IDLE
    };
    let exit_border = if exit_hov {
        EXIT_BORDER_HOVER
    } else {
        PILL_BORDER_IDLE
    };
    ctx.fill_rounded_rect(exit_x, y, exit_w, foot_h, 5.5 * s, exit_bg);
    ctx.stroke_rounded_rect(
        exit_x,
        y,
        exit_w,
        foot_h,
        5.5 * s,
        (1.0 * s).max(1.0),
        exit_border,
    );
    let (elw, elh) = ctx.measure(None, true, 10.5 * s, "Exit", None);
    ctx.draw_text(
        None,
        true,
        10.5 * s,
        "Exit",
        exit_x + (exit_w - elw) / 2.0,
        y + (foot_h - elh) / 2.0,
        if exit_hov { EXIT_FG_HOVER } else { EXIT_FG_IDLE },
        None,
    );
    hitboxes.push(Hitbox {
        x: exit_x,
        y,
        w: exit_w,
        h: foot_h,
        action: exit_act,
        enabled: true,
    });
}

#[allow(clippy::too_many_arguments)]
fn draw_pill_surface(
    ctx: &mut DrawCtx<'_>,
    x: f32,
    y: f32,
    w: f32,
    h: f32,
    radius: f32,
    hovered: bool,
    pressed: bool,
    enabled: bool,
    active: bool,
    s: f32,
) {
    let (bg, border) = if !enabled {
        (Rgba::rgba(0x08, 0xFF, 0xFF, 0xFF), Rgba::rgba(0x10, 0xFF, 0xFF, 0xFF))
    } else if active {
        (
            if hovered {
                PILL_ACTIVE_BG_HOVER
            } else {
                PILL_ACTIVE_BG
            },
            PILL_ACTIVE_BORDER,
        )
    } else if pressed {
        (PILL_BG_PRESSED, PILL_BORDER_HOVER)
    } else if hovered {
        (PILL_BG_HOVER, PILL_BORDER_HOVER)
    } else {
        (PILL_BG_IDLE, PILL_BORDER_IDLE)
    };
    ctx.fill_rounded_rect(x, y, w, h, radius, bg);
    ctx.stroke_rounded_rect(x, y, w, h, radius, (1.0 * s).max(1.0), border);
}

#[allow(clippy::too_many_arguments)]
fn draw_toggle_switch(
    ctx: &mut DrawCtx<'_>,
    x: f32,
    y: f32,
    w: f32,
    h: f32,
    on: bool,
    hovered: bool,
    s: f32,
) {
    let track_bg = if on { SWITCH_ON_TRACK } else { SWITCH_OFF_TRACK };
    let border = if on || hovered {
        SWITCH_ON_BORDER
    } else {
        SWITCH_OFF_BORDER
    };
    let r = h / 2.0;
    ctx.fill_rounded_rect(x, y, w, h, r, track_bg);
    ctx.stroke_rounded_rect(x, y, w, h, r, (1.0 * s).max(1.0), border);

    let knob_r = (h - 4.0 * s).max(5.0 * s) / 2.0;
    let margin = 2.0 * s + knob_r;
    let kx = if on { x + w - margin } else { x + margin };
    let ky = y + h / 2.0;
    let knob_col = if on { SWITCH_KNOB_ON } else { SWITCH_KNOB_OFF };
    ctx.fill_ellipse(kx, ky, knob_r, knob_r, knob_col);
}

fn should_close_on_action(action: &HitAction) -> bool {
    matches!(
        action,
        HitAction::OpenTokenUsage
            | HitAction::OpenSettings
            | HitAction::OpenUpdateReleasePage
            | HitAction::Exit
    )
}

fn action_to_event(action: &HitAction, state: &QuickMenuState) -> Option<QuickMenuEvent> {
    match action {
        HitAction::OpenTokenUsage => Some(QuickMenuEvent::OpenTokenUsage),
        HitAction::Refresh => Some(QuickMenuEvent::ForceRefresh),
        HitAction::ToggleProvider(provider) => state
            .providers
            .iter()
            .find(|p| p.provider == *provider)
            .map(|p| QuickMenuEvent::ProviderToggled {
                provider: *provider,
                enabled: !p.tracked,
            }),
        HitAction::ToggleWidgetProvider(provider) => state
            .providers
            .iter()
            .find(|p| p.provider == *provider && p.tracked)
            .map(|p| QuickMenuEvent::WidgetProviderToggled {
                provider: *provider,
                enabled: !p.widget_shown,
            }),
        HitAction::ToggleWidget => Some(QuickMenuEvent::ToggleWidget),
        HitAction::TogglePin => Some(QuickMenuEvent::TogglePin),
        HitAction::ToggleFixedPosition => Some(QuickMenuEvent::ToggleFixedPosition),
        HitAction::CenterWidget => Some(QuickMenuEvent::CenterWidget),
        HitAction::ToggleDisplay(device_name) => state
            .displays
            .iter()
            .find(|d| d.device_name == *device_name)
            .map(|d| QuickMenuEvent::DisplayToggled {
                device_name: d.device_name.clone(),
                enabled: !(state.widget_on && d.enabled),
            }),
        HitAction::CheckForUpdates => Some(QuickMenuEvent::CheckForUpdates),
        HitAction::InstallUpdate => Some(QuickMenuEvent::InstallUpdate),
        HitAction::OpenUpdateReleasePage => Some(QuickMenuEvent::OpenUpdateReleasePage),
        HitAction::OpenSettings => Some(QuickMenuEvent::OpenSettings),
        HitAction::Exit => Some(QuickMenuEvent::Exit),
    }
}

pub(crate) fn compute_menu_position(
    anchor: Option<&AnchorRect>,
    scale: f64,
    win_w: i32,
    win_h: i32,
) -> (i32, i32) {
    let a = match anchor {
        Some(v) => v.clone(),
        None => {
            let mut pt = POINT { x: 0, y: 0 };
            unsafe {
                GetCursorPos(&mut pt);
            }
            AnchorRect {
                left: pt.x - 10,
                top: pt.y - 10,
                right: pt.x + 10,
                bottom: pt.y + 10,
                scale,
            }
        }
    };

    let center = POINT {
        x: (a.left + a.right) / 2,
        y: (a.top + a.bottom) / 2,
    };
    let wa = monitor_work_area(center).unwrap_or(RECT {
        left: 0,
        top: 0,
        right: 1920,
        bottom: 1080,
    });

    let margin = (8.0 * scale).round() as i32;
    let min_x = wa.left + margin;
    let max_x = (wa.right - win_w - margin).max(min_x);
    let menu_x = (((a.left + a.right) / 2) - win_w / 2).clamp(min_x, max_x);

    let min_y = wa.top + margin;
    let max_y = (wa.bottom - win_h - margin).max(min_y);
    let mut menu_y = a.top - win_h - margin;
    if menu_y < min_y {
        menu_y = a.bottom + margin;
    }
    menu_y = menu_y.clamp(min_y, max_y);

    (menu_x, menu_y)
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

unsafe extern "system" fn wnd_proc(
    h: HWND,
    msg: u32,
    w: WPARAM,
    l: LPARAM,
) -> LRESULT {
    let hwnd_val = h as isize;
    let instance = MENU_INSTANCES.with(|m| m.borrow().get(&hwnd_val).cloned());

    if let Some(rc) = instance {
        match msg {
            WM_ACTIVATE => {
                if (w & 0xFFFF) as u32 == WA_INACTIVE {
                    let should_hide = if let Ok(mut inner) = rc.try_borrow_mut() {
                        if inner.visible && !inner.suppress_deactivate {
                            inner.mark_hidden();
                            true
                        } else {
                            false
                        }
                    } else {
                        false
                    };
                    if should_hide {
                        set_window_cloaked(hwnd_val, false);
                        ShowWindow(h, SW_HIDE);
                    }
                }
                return 0;
            }
            WM_KEYDOWN => {
                if w as u32 == VK_ESCAPE as u32 {
                    let should_hide = if let Ok(mut inner) = rc.try_borrow_mut() {
                        if inner.visible {
                            inner.mark_hidden();
                            true
                        } else {
                            false
                        }
                    } else {
                        false
                    };
                    if should_hide {
                        set_window_cloaked(hwnd_val, false);
                        ShowWindow(h, SW_HIDE);
                    }
                    return 0;
                }
            }
            WM_ERASEBKGND => return 1,
            WM_PAINT => {
                let mut ps: PAINTSTRUCT = std::mem::zeroed();
                let hdc = BeginPaint(h, &mut ps);
                paint_menu_detached(&rc, Some(hdc));
                EndPaint(h, &ps);
                return 0;
            }
            WM_SETCURSOR => {
                if (l as usize & 0xFFFF) as u32 == HTCLIENT {
                    let has_hover = rc
                        .try_borrow()
                        .ok()
                        .map(|inner| inner.hovered_action.is_some())
                        .unwrap_or(false);
                    let cursor_id = if has_hover { IDC_HAND } else { IDC_ARROW };
                    SetCursor(LoadCursorW(std::ptr::null_mut(), cursor_id));
                    return 1;
                }
            }
            WM_MOUSEMOVE => {
                let px = (l as usize & 0xFFFF) as i16 as f32;
                let py = ((l as usize >> 16) & 0xFFFF) as i16 as f32;
                let mut need_repaint = false;
                let mut has_hover = false;
                if let Ok(mut inner) = rc.try_borrow_mut() {
                    if !inner.hovering_window {
                        inner.hovering_window = true;
                        let mut tme = TRACKMOUSEEVENT {
                            cbSize: std::mem::size_of::<TRACKMOUSEEVENT>() as u32,
                            dwFlags: TME_LEAVE,
                            hwndTrack: h,
                            dwHoverTime: 0,
                        };
                        TrackMouseEvent(&mut tme);
                    }
                    let next_hover = inner
                        .hitboxes
                        .iter()
                        .find(|hb| hb.enabled && hb.contains(px, py))
                        .map(|hb| hb.action.clone());
                    has_hover = next_hover.is_some();
                    if inner.hovered_action != next_hover {
                        inner.hovered_action = next_hover;
                        need_repaint = true;
                    }
                }
                SetCursor(LoadCursorW(
                    std::ptr::null_mut(),
                    if has_hover { IDC_HAND } else { IDC_ARROW },
                ));
                if need_repaint {
                    paint_menu_detached(&rc, None);
                }
                return 0;
            }
            WM_MOUSELEAVE => {
                let mut need_repaint = false;
                if let Ok(mut inner) = rc.try_borrow_mut() {
                    inner.hovering_window = false;
                    if inner.hovered_action.is_some() || inner.pressed_action.is_some() {
                        inner.hovered_action = None;
                        inner.pressed_action = None;
                        need_repaint = true;
                    }
                }
                if need_repaint {
                    paint_menu_detached(&rc, None);
                }
                return 0;
            }
            WM_LBUTTONDOWN => {
                let px = (l as usize & 0xFFFF) as i16 as f32;
                let py = ((l as usize >> 16) & 0xFFFF) as i16 as f32;
                let mut need_repaint = false;
                if let Ok(mut inner) = rc.try_borrow_mut() {
                    let hit = inner
                        .hitboxes
                        .iter()
                        .find(|hb| hb.enabled && hb.contains(px, py))
                        .map(|hb| hb.action.clone());
                    if inner.pressed_action != hit {
                        inner.pressed_action = hit;
                        need_repaint = true;
                    }
                }
                if need_repaint {
                    paint_menu_detached(&rc, None);
                }
                return 0;
            }
            WM_LBUTTONUP => {
                let px = (l as usize & 0xFFFF) as i16 as f32;
                let py = ((l as usize >> 16) & 0xFFFF) as i16 as f32;
                let outcome = if let Ok(mut inner) = rc.try_borrow_mut() {
                    let pressed = inner.pressed_action.take();
                    let released = inner
                        .hitboxes
                        .iter()
                        .find(|hb| hb.enabled && hb.contains(px, py))
                        .map(|hb| hb.action.clone());
                    let matched = match (pressed, released) {
                        (Some(p), Some(r)) if p == r => Some(r),
                        (None, Some(r)) => Some(r),
                        _ => None,
                    };
                    if let Some(ref act) = matched {
                        let event = action_to_event(act, &inner.state);
                        let close = should_close_on_action(act);
                        if close {
                            inner.mark_hidden();
                        }
                        Some((event, close, true))
                    } else {
                        Some((None, false, true))
                    }
                } else {
                    None
                };

                if let Some((event_opt, close, repaint)) = outcome {
                    if close {
                        set_window_cloaked(hwnd_val, false);
                        ShowWindow(h, SW_HIDE);
                    } else if repaint {
                        paint_menu_detached(&rc, None);
                    }
                    if let Some(ev) = event_opt {
                        PENDING_QUICK_MENU_EVENTS.with(|q| q.borrow_mut().push(ev));
                    }
                }
                return 0;
            }
            WM_RBUTTONUP => return 0,
            _ => {}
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
    use std::path::PathBuf;

    fn sample_state() -> QuickMenuState {
        QuickMenuState {
            app_version: "0.22.0".to_string(),
            refresh_enabled: true,
            is_refreshing: false,
            widget_on: true,
            widget_pinned: false,
            widget_fixed_position: false,
            providers: vec![
                QuickMenuProviderRow {
                    provider: ProviderKind::Antigravity,
                    display_name: "Antigravity".to_string(),
                    tracked: true,
                    widget_shown: true,
                },
                QuickMenuProviderRow {
                    provider: ProviderKind::Codex,
                    display_name: "Codex".to_string(),
                    tracked: true,
                    widget_shown: false,
                },
                QuickMenuProviderRow {
                    provider: ProviderKind::Claude,
                    display_name: "Claude".to_string(),
                    tracked: false,
                    widget_shown: false,
                },
            ],
            displays: vec![QuickMenuDisplayItem {
                device_name: r"\\.\DISPLAY1".to_string(),
                display_index: 1,
                is_primary: true,
                resolution_label: "2560×1440".to_string(),
                enabled: true,
            }],
            update: QuickMenuUpdateInfo::idle(),
        }
    }

    #[test]
    fn stay_open_policy_keeps_toggles_refresh_and_updates_open() {
        assert!(!should_close_on_action(&HitAction::Refresh));
        assert!(!should_close_on_action(&HitAction::ToggleProvider(
            ProviderKind::Codex
        )));
        assert!(!should_close_on_action(&HitAction::ToggleWidgetProvider(
            ProviderKind::Claude
        )));
        assert!(!should_close_on_action(&HitAction::ToggleWidget));
        assert!(!should_close_on_action(&HitAction::TogglePin));
        assert!(!should_close_on_action(&HitAction::ToggleFixedPosition));
        assert!(!should_close_on_action(&HitAction::CenterWidget));
        assert!(!should_close_on_action(&HitAction::ToggleDisplay(
            r"\\.\DISPLAY2".to_string()
        )));
        assert!(!should_close_on_action(&HitAction::CheckForUpdates));
        assert!(!should_close_on_action(&HitAction::InstallUpdate));

        assert!(should_close_on_action(&HitAction::OpenTokenUsage));
        assert!(should_close_on_action(&HitAction::OpenSettings));
        assert!(should_close_on_action(&HitAction::OpenUpdateReleasePage));
        assert!(should_close_on_action(&HitAction::Exit));
    }

    #[test]
    fn update_info_maps_all_update_statuses_and_progress() {
        let mut snap = UpdateSnapshot::initial("auto", false);
        let idle = QuickMenuUpdateInfo::from_snapshot(&snap, "0.22.0");
        assert_eq!(idle.status_text, "Updates");
        assert_eq!(idle.status_tone, UpdateTone::Muted);
        assert!(idle.can_check);
        assert!(!idle.is_busy);
        assert_eq!(idle.progress_fraction, None);
        assert_eq!(idle.primary_action, None);

        snap.status = UpdateStatus::Checking;
        let checking = QuickMenuUpdateInfo::from_snapshot(&snap, "0.22.0");
        assert_eq!(checking.status_text, "Checking updates…");
        assert_eq!(checking.status_tone, UpdateTone::Accent);
        assert!(!checking.can_check);
        assert!(checking.is_busy);

        snap.status = UpdateStatus::UpToDate;
        let uptodate = QuickMenuUpdateInfo::from_snapshot(&snap, "0.22.0");
        assert_eq!(uptodate.status_text, "Up to date");
        assert_eq!(uptodate.status_tone, UpdateTone::Good);
        assert!(uptodate.can_check);

        snap.status = UpdateStatus::Available {
            version: "0.23.0".into(),
            release_url: "https://example.com/r".into(),
            exe_url: "https://example.com/e".into(),
            checksum_url: "https://example.com/c".into(),
            exe_size: 1024,
            can_self_update: true,
        };
        let avail = QuickMenuUpdateInfo::from_snapshot(&snap, "0.22.0");
        assert_eq!(avail.status_text, "v0.23.0 available");
        assert_eq!(avail.status_tone, UpdateTone::Good);
        assert_eq!(
            avail.primary_action,
            Some(UpdatePrimaryAction::Install("0.23.0".into()))
        );
        assert!(avail.release_url_available);

        snap.status = UpdateStatus::Available {
            version: "0.23.0".into(),
            release_url: "https://example.com/r".into(),
            exe_url: "https://example.com/e".into(),
            checksum_url: "https://example.com/c".into(),
            exe_size: 1024,
            can_self_update: false,
        };
        let ro = QuickMenuUpdateInfo::from_snapshot(&snap, "0.22.0");
        assert_eq!(ro.status_text, "v0.23.0 (read-only)");
        assert_eq!(ro.status_tone, UpdateTone::Warn);
        assert_eq!(
            ro.primary_action,
            Some(UpdatePrimaryAction::Download("0.23.0".into()))
        );

        snap.status = UpdateStatus::Downloading {
            version: "0.23.0".into(),
            downloaded_bytes: 512,
            total_bytes: Some(1024),
        };
        let dl = QuickMenuUpdateInfo::from_snapshot(&snap, "0.22.0");
        assert_eq!(dl.status_text, "Downloading v0.23.0 · 50%");
        assert_eq!(dl.progress_fraction, Some(50));
        assert!(dl.is_busy);
        assert!(!dl.can_check);

        snap.status = UpdateStatus::Verifying {
            version: "0.23.0".into(),
        };
        let ver = QuickMenuUpdateInfo::from_snapshot(&snap, "0.22.0");
        assert_eq!(ver.status_text, "Verifying v0.23.0…");
        assert!(ver.is_busy);

        snap.status = UpdateStatus::ReadyToInstall {
            version: "0.23.0".into(),
            release_url: "https://example.com/r".into(),
            staged_path: PathBuf::from("staged.exe"),
            auto_install_requested: false,
        };
        let ready = QuickMenuUpdateInfo::from_snapshot(&snap, "0.22.0");
        assert_eq!(ready.status_text, "v0.23.0 ready");
        assert_eq!(
            ready.primary_action,
            Some(UpdatePrimaryAction::Install("0.23.0".into()))
        );

        snap.status = UpdateStatus::Error {
            message: "Network timeout\nwhile connecting to server with long error details".into(),
            release_url: None,
        };
        let err = QuickMenuUpdateInfo::from_snapshot(&snap, "0.22.0");
        assert_eq!(err.status_tone, UpdateTone::Bad);
        assert!(err.can_check);
        assert!(!err.status_text.contains('\n'));
        assert!(err.status_text.ends_with('…'));
        assert!(!err.release_url_available);
    }

    #[test]
    fn measure_height_adapts_to_providers_multi_display_and_download_bar() {
        let base = sample_state();
        let h_single_display = measure_menu_height(&base, 1.0);

        let mut two_displays = base.clone();
        two_displays.displays.push(QuickMenuDisplayItem {
            device_name: r"\\.\DISPLAY2".to_string(),
            display_index: 2,
            is_primary: false,
            resolution_label: "1920×1080".to_string(),
            enabled: false,
        });
        let h_two_displays = measure_menu_height(&two_displays, 1.0);
        assert!(h_two_displays > h_single_display);

        let mut five_displays = two_displays.clone();
        for idx in 3..=5 {
            five_displays.displays.push(QuickMenuDisplayItem {
                device_name: format!(r"\\.\DISPLAY{idx}"),
                display_index: idx,
                is_primary: false,
                resolution_label: "1920×1080".to_string(),
                enabled: false,
            });
        }
        let h_five_displays = measure_menu_height(&five_displays, 1.0);
        assert!(h_five_displays > h_two_displays);

        let mut downloading = base.clone();
        downloading.update.progress_fraction = Some(42);
        let h_downloading = measure_menu_height(&downloading, 1.0);
        assert_eq!(h_downloading - h_single_display, UPDATES_PROGRESS_EXTRA_H_DIP);
    }

    #[test]
    fn positions_menu_within_work_area_bounds() {
        let anchor = AnchorRect {
            left: 1400,
            top: 1030,
            right: 1580,
            bottom: 1078,
            scale: 1.0,
        };
        let (x, y) = compute_menu_position(Some(&anchor), 1.0, 224, 265);
        assert!(x >= 0);
        assert!(y < 1030);
    }

    #[test]
    fn renders_full_quick_menu_to_dib_with_visible_pixels() {
        let renderer = Rc::new(RefCell::new(D2dRenderer::new().expect("D2dRenderer::new")));
        let mut state = sample_state();
        state.displays.push(QuickMenuDisplayItem {
            device_name: r"\\.\DISPLAY2".to_string(),
            display_index: 2,
            is_primary: false,
            resolution_label: "1920×1080".to_string(),
            enabled: false,
        });
        state.update = QuickMenuUpdateInfo {
            status_text: "Downloading v0.23.0 · 65%".to_string(),
            status_tone: UpdateTone::Accent,
            progress_fraction: Some(65),
            can_check: false,
            is_busy: true,
            primary_action: None,
            release_url_available: true,
        };

        let (w, h) = measure_menu_window_size(&state, 1.0);
        assert_eq!(w, 224);
        assert!(h < 330, "expected compact height < 330, got {h}");

        let snap = RenderSnapshot {
            renderer: Rc::clone(&renderer),
            hwnd: 0,
            w,
            h,
            scale: 1.0,
            acrylic_enabled: false,
            blur_mode: POPUP_BLUR_ACRYLIC.to_string(),
            opacity_pct: DEFAULT_POPUP_OPACITY,
            state,
            hovered_action: Some(HitAction::ToggleDisplay(r"\\.\DISPLAY2".to_string())),
            pressed_action: None,
        };

        let mut hitboxes = Vec::new();
        let mut non_zero_alpha = 0usize;
        renderer
            .borrow_mut()
            .render_to_dib(
                w,
                h,
                |ctx| {
                    draw_quick_menu(ctx, &snap, &mut hitboxes);
                    Ok(())
                },
                |_screen, _mem, pixels| {
                    for px in pixels.chunks_exact(4) {
                        if px[3] > 0 {
                            non_zero_alpha += 1;
                        }
                    }
                },
            )
            .expect("render_to_dib");

        assert!(non_zero_alpha > 1000);
        // 2 quick actions + 3*2 provider toggles + 1 widget toggle + 3 position pills + 2 display chips + 2 update buttons + 2 footer buttons = 18
        assert_eq!(hitboxes.len(), 18);
        for (i, hb) in hitboxes.iter().enumerate() {
            assert!(hb.w > 0.0 && hb.h > 0.0);
            assert!(
                hb.x >= 0.0 && hb.y >= 0.0 && hb.x + hb.w <= w as f32 && hb.y + hb.h <= h as f32,
                "hitbox {i} ({:?}) out of bounds: {:?}",
                hb.action,
                (hb.x, hb.y, hb.w, hb.h)
            );
            for (j, other) in hitboxes.iter().enumerate().skip(i + 1) {
                let overlap_x = hb.x < other.x + other.w && hb.x + hb.w > other.x;
                let overlap_y = hb.y < other.y + other.h && hb.y + hb.h > other.y;
                assert!(
                    !(overlap_x && overlap_y),
                    "hitboxes {i} ({:?}) and {j} ({:?}) overlap",
                    hb.action,
                    other.action
                );
            }
        }
    }
}
