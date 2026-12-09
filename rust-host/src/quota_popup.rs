use std::cell::RefCell;
use std::collections::HashMap;
use std::ffi::c_void;
use std::rc::Rc;
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::{Duration, Instant};
use time::format_description::well_known::Rfc3339;
use time::OffsetDateTime;
use windows_sys::Win32::Foundation::{HWND, LPARAM, LRESULT, POINT, RECT, SYSTEMTIME, WPARAM};
use windows_sys::Win32::Graphics::Gdi::{
    BeginPaint, EndPaint, GetMonitorInfoW, MonitorFromPoint, MONITORINFO, MONITOR_DEFAULTTONEAREST,
    PAINTSTRUCT,
};
use windows_sys::Win32::System::LibraryLoader::{GetModuleHandleW, GetProcAddress};
use windows_sys::Win32::System::Time::SystemTimeToTzSpecificLocalTime;
use windows_sys::Win32::UI::Controls::WM_MOUSELEAVE;
use windows_sys::Win32::UI::HiDpi::GetDpiForWindow;
use windows_sys::Win32::UI::Input::KeyboardAndMouse::{
    TrackMouseEvent, TME_LEAVE, TRACKMOUSEEVENT,
};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    CreateWindowExW, DefWindowProcW, DestroyWindow, GetCursorPos, GetWindowRect, IsWindowVisible,
    KillTimer, LoadCursorW, RegisterClassExW, SetCursor, SetTimer, SetWindowPos, ShowWindow,
    HWND_TOPMOST, IDC_ARROW, IDC_HAND, MA_NOACTIVATE, SWP_NOACTIVATE, SWP_NOCOPYBITS, SW_HIDE,
    SW_SHOWNA, WM_ERASEBKGND, WM_LBUTTONUP, WM_MOUSEACTIVATE, WM_MOUSEMOVE, WM_MOUSEWHEEL,
    WM_PAINT, WM_TIMER, WNDCLASSEXW, WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW, WS_EX_TOPMOST, WS_POPUP,
};

use crate::config::{DEFAULT_POPUP_OPACITY, POPUP_BLUR_ACRYLIC, POPUP_BLUR_OFF, POPUP_BLUR_SIMPLE};
use crate::d2d_renderer::{D2dRenderer, DrawCtx, Rgba};
use crate::ipc::{
    AccountQuotaState, ActiveSessionContext, AnchorRect, ConnectionState, ExternalProviderSnapshot,
    ExternalProviderStatus, OverlaySnapshot, ProviderKind, QuotaWindow, SessionSurfaceKind,
};
use crate::reset_time::{format_compact, now_utc_ms, parse_reset_time};

const CLASS_NAME: &str = "CockpitOverlayQuotaPopup";
static CLASS_REGISTERED: AtomicBool = AtomicBool::new(false);

const CARD_WIDTH_DIP: f32 = 316.0;
const OTHER_LIST_MAX_H_DIP: f32 = 240.0;
const PROVIDER_ICON_SIZE_DIP: f32 = 15.0;
const PROVIDER_ICON_GAP_DIP: f32 = 7.0;
const PROVIDER_TITLE_FONT_DIP: f32 = 13.0;
const PROVIDER_HEADER_HEIGHT_DIP: f32 = 20.0;

const ACRYLIC_TINT_COLOR: Rgba = Rgba::rgba(0x01, 0x14, 0x17, 0x1E);
const FALLBACK_BG_COLOR: Rgba = Rgba::rgb(0x14, 0x17, 0x1E);
const ACRYLIC_BORDER_COLOR: Rgba = Rgba::rgba(0x22, 0xFF, 0xFF, 0xFF);
const FALLBACK_BORDER_COLOR: Rgba = Rgba::rgb(0x2B, 0x30, 0x3C);

const DIVIDER_COLOR: Rgba = Rgba::rgba(0x14, 0xFF, 0xFF, 0xFF);
const ROW_HOVER_COLOR: Rgba = Rgba::rgba(0x10, 0xFF, 0xFF, 0xFF);
const BTN_HOVER_COLOR: Rgba = Rgba::rgba(0x1A, 0xFF, 0xFF, 0xFF);
const EMPTY_CARD_BG: Rgba = Rgba::rgba(0x0D, 0xFF, 0xFF, 0xFF);
const BADGE_BG_COLOR: Rgba = Rgba::rgba(0x10, 0xFF, 0xFF, 0xFF);
const BADGE_BORDER_COLOR: Rgba = Rgba::rgba(0x14, 0xFF, 0xFF, 0xFF);
const BADGE_TEXT_COLOR: Rgba = Rgba::rgba(0xE0, 0xE7, 0xE9, 0xEE);

const TEXT_COLOR: Rgba = Rgba::rgb(0xE7, 0xE9, 0xEE);
const EMAIL_SUB_COLOR: Rgba = Rgba::rgba(0x66, 0xFF, 0xFF, 0xFF);
const MUTED_COLOR: Rgba = Rgba::rgba(0x8C, 0xFF, 0xFF, 0xFF);
const SUBTLE_COLOR: Rgba = Rgba::rgba(0x73, 0xFF, 0xFF, 0xFF);
const HEADER_LABEL_COLOR: Rgba = Rgba::rgba(0xBF, 0xFF, 0xFF, 0xFF);
const ACCENT_COLOR: Rgba = Rgba::rgb(0x6E, 0x8B, 0xFF);
const ACCENT_SOFT_COLOR: Rgba = Rgba::rgba(0x33, 0x6E, 0x8B, 0xFF);

const GOOD_COLOR: Rgba = Rgba::rgb(0x4A, 0xDE, 0x80);
const SKY_COLOR: Rgba = Rgba::rgb(0x38, 0xBD, 0xF8);
const WARN_COLOR: Rgba = Rgba::rgb(0xFB, 0xBF, 0x24);
const BAD_COLOR: Rgba = Rgba::rgb(0xF8, 0x71, 0x71);
const PRO_DOT_COLOR: Rgba = Rgba::rgb(0x60, 0xA5, 0xFA);
const PLUS_DOT_COLOR: Rgba = Rgba::rgb(0x34, 0xD3, 0x99);
const MAX_DOT_COLOR: Rgba = Rgba::rgb(0xC0, 0x84, 0xFC);
const FREE_DOT_COLOR: Rgba = Rgba::rgb(0x94, 0xA3, 0xB8);

const TRACK_COLOR: Rgba = Rgba::rgba(0x1A, 0xFF, 0xFF, 0xFF);
const SCROLL_THUMB_COLOR: Rgba = Rgba::rgba(0x33, 0xFF, 0xFF, 0xFF);

const TIMER_EXPAND_GRACE: usize = 101;
const TIMER_CONFIRM_EXPIRE: usize = 102;
const EXPAND_GRACE_MS: u64 = 250;
const CONFIRM_TIMEOUT_MS: u64 = 3500;

const SWITCH_BTN_FG: Rgba = Rgba::rgb(0xC2, 0xD0, 0xFF);
const SWITCH_BTN_BG_IDLE: Rgba = Rgba::rgba(0x29, 0x6E, 0x8B, 0xFF);
const SWITCH_BTN_BG_HOVER: Rgba = Rgba::rgba(0x57, 0x6E, 0x8B, 0xFF);
const SWITCH_BTN_BORDER_IDLE: Rgba = Rgba::rgba(0x57, 0x6E, 0x8B, 0xFF);
const SWITCH_BTN_BORDER_HOVER: Rgba = Rgba::rgb(0x6E, 0x8B, 0xFF);
const SWITCH_GRACE_BG: Rgba = Rgba::rgba(0x14, 0x6E, 0x8B, 0xFF);
const SWITCH_GRACE_BORDER: Rgba = Rgba::rgba(0x73, 0xFB, 0xBF, 0x24);
const SWITCH_GRACE_FG: Rgba = Rgba::rgba(0x73, 0xC2, 0xD0, 0xFF);

const CONFIRM_ROW_BG: Rgba = Rgba::rgba(0x1A, 0x6E, 0x8B, 0xFF);
const CONFIRM_ROW_BORDER: Rgba = Rgba::rgba(0x59, 0x6E, 0x8B, 0xFF);
const CONFIRM_YES_BG_IDLE: Rgba = Rgba::rgba(0x38, 0x4A, 0xDE, 0x80);
const CONFIRM_YES_BG_HOVER: Rgba = Rgba::rgba(0x61, 0x4A, 0xDE, 0x80);
const CONFIRM_YES_BORDER: Rgba = Rgba::rgba(0x8C, 0x4A, 0xDE, 0x80);
const CONFIRM_YES_FG: Rgba = Rgba::rgb(0xBB, 0xF7, 0xD0);

const CONFIRM_NO_BG_IDLE: Rgba = Rgba::rgba(0x14, 0xFF, 0xFF, 0xFF);
const CONFIRM_NO_BG_HOVER: Rgba = Rgba::rgba(0x47, 0xF8, 0x71, 0x71);
const CONFIRM_NO_BORDER_IDLE: Rgba = Rgba::rgba(0x2E, 0xFF, 0xFF, 0xFF);
const CONFIRM_NO_BORDER_HOVER: Rgba = Rgba::rgba(0x80, 0xF8, 0x71, 0x71);

#[repr(C)]
struct Margins {
    cx_left_width: i32,
    cx_right_width: i32,
    cy_top_height: i32,
    cy_bottom_height: i32,
}

#[repr(C)]
struct AccentPolicy {
    accent_state: i32,
    accent_flags: i32,
    gradient_color: u32,
    animation_id: i32,
}

#[repr(C)]
struct WindowCompositionAttribData {
    attrib: i32,
    pv_data: *const c_void,
    cb_data: usize,
}

#[link(name = "dwmapi")]
extern "system" {
    fn DwmSetWindowAttribute(
        hwnd: HWND,
        dw_attribute: u32,
        pv_attribute: *const c_void,
        cb_attribute: u32,
    ) -> i32;
    fn DwmExtendFrameIntoClientArea(hwnd: HWND, p_mar_inset: *const Margins) -> i32;
    fn DwmFlush() -> i32;
}

type SetWindowCompositionAttributeFn =
    unsafe extern "system" fn(hwnd: HWND, data: *const WindowCompositionAttribData) -> i32;

fn resolve_set_window_composition_attribute() -> Option<SetWindowCompositionAttributeFn> {
    let user32_name = to_wide("user32.dll");
    let hmod = unsafe { GetModuleHandleW(user32_name.as_ptr()) };
    if hmod.is_null() {
        return None;
    }
    let proc = unsafe { GetProcAddress(hmod, b"SetWindowCompositionAttribute\0".as_ptr()) };
    proc.map(|f| unsafe { std::mem::transmute::<_, SetWindowCompositionAttributeFn>(f) })
}

pub(crate) fn flush_dwm() {
    unsafe {
        DwmFlush();
    }
}

pub(crate) fn apply_popup_backdrop(hwnd: HWND, blur_mode: &str, opacity_pct: i32) -> bool {
    if hwnd.is_null() {
        return false;
    }
    let use_dark: i32 = 1;
    unsafe {
        if DwmSetWindowAttribute(
            hwnd,
            20, // DWMWA_USE_IMMERSIVE_DARK_MODE
            (&use_dark as *const i32).cast(),
            std::mem::size_of::<i32>() as u32,
        ) != 0
        {
            DwmSetWindowAttribute(
                hwnd,
                19,
                (&use_dark as *const i32).cast(),
                std::mem::size_of::<i32>() as u32,
            );
        }

        let margins = Margins {
            cx_left_width: -1,
            cx_right_width: -1,
            cy_top_height: -1,
            cy_bottom_height: -1,
        };
        DwmExtendFrameIntoClientArea(hwnd, &margins);

        let corner: i32 = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(
            hwnd,
            33, // DWMWA_WINDOW_CORNER_PREFERENCE
            (&corner as *const i32).cast(),
            std::mem::size_of::<i32>() as u32,
        );

        let disable_transitions: i32 = 1;
        DwmSetWindowAttribute(
            hwnd,
            3, // DWMWA_TRANSITIONS_FORCEDISABLED
            (&disable_transitions as *const i32).cast(),
            std::mem::size_of::<i32>() as u32,
        );

        let Some(set_wca) = resolve_set_window_composition_attribute() else {
            return false;
        };

        let alpha = ((opacity_pct.clamp(20, 100) as f32 / 100.0) * 255.0).round() as u32;
        let (accent_state, accent_flags, gradient_color) = if blur_mode == POPUP_BLUR_OFF {
            (0, 0, 0)
        } else if blur_mode == POPUP_BLUR_SIMPLE {
            (3, 0, 0)
        } else {
            // ABGR tint #14171E with user opacity
            (4, 2, (alpha << 24) | 0x001E_1714)
        };

        let accent = AccentPolicy {
            accent_state,
            accent_flags,
            gradient_color,
            animation_id: 0,
        };
        let data = WindowCompositionAttribData {
            attrib: 19, // WCA_ACCENT_POLICY
            pv_data: (&accent as *const AccentPolicy).cast(),
            cb_data: std::mem::size_of::<AccentPolicy>(),
        };
        set_wca(hwnd, &data) != 0
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum PopupEvent {
    Refresh,
    SwitchAccount(String),
    OthersExpandedChanged(bool),
    HoverChanged(bool),
}

#[derive(Debug, Clone, PartialEq, Eq)]
enum HitAction {
    Refresh,
    ToggleOthers,
    ArmSwitch(String),
    ConfirmSwitch(String),
    CancelSwitch,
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
    static POPUP_INSTANCES: RefCell<HashMap<isize, Rc<RefCell<PopupInner>>>> = RefCell::new(HashMap::new());
    static PENDING_POPUP_EVENTS: RefCell<Vec<PopupEvent>> = const { RefCell::new(Vec::new()) };
}

pub fn drain_popup_events() -> Vec<PopupEvent> {
    PENDING_POPUP_EVENTS.with(|q| std::mem::take(&mut *q.borrow_mut()))
}

#[derive(Debug, Clone, PartialEq)]
struct QuotaRowData {
    label: String,
    percentage: Option<i32>,
    bar_color: Rgba,
    percent_text: String,
    text_color: Rgba,
    countdown: String,
}

#[derive(Debug, Clone, PartialEq)]
struct OtherAccountRowData {
    id: String,
    email_short: String,
    badge: Option<(String, Rgba)>,
    show_switch: bool,
    is_switching_this: bool,
    can_switch: bool,
    five_hour: QuotaRowData,
    weekly: QuotaRowData,
    health_dot: Rgba,
}

struct PopupInner {
    renderer: Rc<RefCell<D2dRenderer>>,
    hwnd: isize,
    standby_hwnd: isize,
    acrylic_enabled: bool,
    blur_mode: String,
    opacity_pct: i32,
    visible: bool,
    hovering_window: bool,
    hovered_action: Option<HitAction>,
    hitboxes: Vec<Hitbox>,
    scroll_offset: f32,
    max_scroll: f32,
    last_x: i32,
    last_y: i32,
    last_w: i32,
    last_h: i32,
    others_expanded: bool,
    expand_grace_until: Option<Instant>,
    confirm_switch_account_id: Option<String>,
    confirm_deadline: Option<Instant>,
    last_anchor: Option<AnchorRect>,
    antigravity_enabled: bool,
    snapshot: OverlaySnapshot,
    external_providers: Vec<ExternalProviderSnapshot>,
    is_refreshing: bool,
    switching_account_id: Option<String>,
    last_error: Option<String>,
    color_levels: bool,
    session_context: Option<ActiveSessionContext>,
    show_context_bar: bool,
}

pub struct QuotaPopup {
    inner: Rc<RefCell<PopupInner>>,
}

impl QuotaPopup {
    pub fn new(renderer: Rc<RefCell<D2dRenderer>>) -> Self {
        ensure_class_registered();
        let inner = Rc::new(RefCell::new(PopupInner {
            renderer,
            hwnd: 0,
            standby_hwnd: 0,
            acrylic_enabled: false,
            blur_mode: POPUP_BLUR_ACRYLIC.to_string(),
            opacity_pct: DEFAULT_POPUP_OPACITY,
            visible: false,
            hovering_window: false,
            hovered_action: None,
            hitboxes: Vec::new(),
            scroll_offset: 0.0,
            max_scroll: 0.0,
            last_x: i32::MIN,
            last_y: i32::MIN,
            last_w: 0,
            last_h: 0,
            others_expanded: false,
            expand_grace_until: None,
            confirm_switch_account_id: None,
            confirm_deadline: None,
            last_anchor: None,
            antigravity_enabled: true,
            snapshot: OverlaySnapshot {
                state: ConnectionState::Disconnected,
                server_version: None,
                status_message: None,
                last_synced_at: None,
                active_account: None,
                other_accounts: Vec::new(),
            },
            external_providers: Vec::new(),
            is_refreshing: false,
            switching_account_id: None,
            last_error: None,
            color_levels: true,
            session_context: None,
            show_context_bar: true,
        }));
        Self { inner }
    }

    pub fn set_backdrop(&self, blur_mode: &str, opacity_pct: i32) {
        let norm_mode = crate::config::OverlayConfig::normalize_popup_blur_mode(Some(blur_mode));
        let norm_opacity = opacity_pct.clamp(
            crate::config::MIN_POPUP_OPACITY,
            crate::config::MAX_POPUP_OPACITY,
        );
        let (hwnd, standby_hwnd, changed, is_vis) = {
            let mut inner = self.inner.borrow_mut();
            let diff = inner.blur_mode != norm_mode || inner.opacity_pct != norm_opacity;
            inner.blur_mode = norm_mode;
            inner.opacity_pct = norm_opacity;
            (inner.hwnd, inner.standby_hwnd, diff, inner.visible)
        };
        if changed && (hwnd != 0 || standby_hwnd != 0) {
            let (mode, opacity) = {
                let inner = self.inner.borrow();
                (inner.blur_mode.clone(), inner.opacity_pct)
            };
            let mut ok = false;
            if hwnd != 0 {
                ok = apply_popup_backdrop(hwnd as _, &mode, opacity);
            }
            if standby_hwnd != 0 {
                let standby_ok = apply_popup_backdrop(standby_hwnd as _, &mode, opacity);
                if hwnd == 0 {
                    ok = standby_ok;
                }
            }
            self.inner.borrow_mut().acrylic_enabled = ok;
            if is_vis {
                self.inner.borrow_mut().render();
            }
        }
    }

    pub fn is_visible(&self) -> bool {
        let inner = self.inner.borrow();
        inner.visible && inner.hwnd != 0 && unsafe { IsWindowVisible(inner.hwnd as _) } != 0
    }

    pub fn is_screen_point_inside(&self, x: i32, y: i32) -> bool {
        if !self.is_visible() {
            return false;
        }
        let hwnd = self.inner.borrow().hwnd;
        if hwnd == 0 {
            return false;
        }
        let mut rect: RECT = unsafe { std::mem::zeroed() };
        if unsafe { GetWindowRect(hwnd as _, &mut rect) } == 0 {
            return false;
        }
        x >= rect.left && x < rect.right && y >= rect.top && y < rect.bottom
    }

    pub fn set_others_expanded(&self, expanded: bool) {
        let should_render = {
            let mut inner = self.inner.borrow_mut();
            if inner.others_expanded == expanded {
                return;
            }
            inner.others_expanded = expanded;
            inner.scroll_offset = 0.0;
            inner.expand_grace_until = None;
            inner.confirm_switch_account_id = None;
            inner.confirm_deadline = None;
            inner.hovered_action = None;
            inner.visible && inner.hwnd != 0
        };
        if should_render {
            let mut inner = self.inner.borrow_mut();
            inner.render();
            inner.sync_timers();
        }
    }

    #[allow(clippy::too_many_arguments)]
    pub fn show(
        &self,
        anchor: AnchorRect,
        antigravity_enabled: bool,
        snapshot: OverlaySnapshot,
        external_providers: Vec<ExternalProviderSnapshot>,
        is_refreshing: bool,
        switching_account_id: Option<String>,
        last_error: Option<String>,
        color_levels: bool,
        session_context: Option<ActiveSessionContext>,
        show_context_bar: bool,
    ) {
        ensure_window_created(&self.inner);
        let mut inner = self.inner.borrow_mut();
        let was_visible =
            inner.visible && inner.hwnd != 0 && unsafe { IsWindowVisible(inner.hwnd as _) } != 0;
        inner.last_anchor = Some(anchor);
        inner.antigravity_enabled = antigravity_enabled;
        inner.snapshot = snapshot;
        inner.external_providers = external_providers;
        inner.is_refreshing = is_refreshing;
        inner.switching_account_id = switching_account_id;
        inner.last_error = last_error;
        inner.color_levels = color_levels;
        inner.session_context = session_context;
        inner.show_context_bar = show_context_bar;
        inner.visible = true;
        inner.reconcile_confirm_state();
        inner.render_with_visibility(was_visible);
        inner.sync_timers();
    }

    #[allow(clippy::too_many_arguments)]
    pub fn update_if_visible(
        &self,
        antigravity_enabled: bool,
        snapshot: OverlaySnapshot,
        external_providers: Vec<ExternalProviderSnapshot>,
        is_refreshing: bool,
        switching_account_id: Option<String>,
        last_error: Option<String>,
        color_levels: bool,
        session_context: Option<ActiveSessionContext>,
        show_context_bar: bool,
    ) {
        if !self.is_visible() {
            return;
        }
        let mut inner = self.inner.borrow_mut();
        inner.antigravity_enabled = antigravity_enabled;
        inner.snapshot = snapshot;
        inner.external_providers = external_providers;
        inner.is_refreshing = is_refreshing;
        inner.switching_account_id = switching_account_id;
        inner.last_error = last_error;
        inner.color_levels = color_levels;
        inner.session_context = session_context;
        inner.show_context_bar = show_context_bar;
        if !antigravity_enabled || inner.snapshot.other_accounts.is_empty() {
            inner.scroll_offset = 0.0;
        }
        inner.reconcile_confirm_state();
        inner.render();
        inner.sync_timers();
    }

    pub fn hide(&self) {
        let (hwnd, standby_hwnd) = {
            let mut inner = self.inner.borrow_mut();
            inner.kill_all_timers();
            inner.visible = false;
            inner.hovering_window = false;
            inner.hovered_action = None;
            inner.expand_grace_until = None;
            inner.confirm_switch_account_id = None;
            inner.confirm_deadline = None;
            inner.scroll_offset = 0.0;
            inner.last_x = i32::MIN;
            inner.last_y = i32::MIN;
            inner.last_w = 0;
            inner.last_h = 0;
            (inner.hwnd, inner.standby_hwnd)
        };
        for h in [hwnd, standby_hwnd] {
            if h != 0 {
                set_window_cloaked(h, false);
                unsafe {
                    ShowWindow(h as _, SW_HIDE);
                }
            }
        }
    }
}

impl Drop for QuotaPopup {
    fn drop(&mut self) {
        let (hwnd, standby_hwnd) = {
            let mut inner = self.inner.borrow_mut();
            inner.kill_all_timers();
            let h1 = inner.hwnd;
            let h2 = inner.standby_hwnd;
            inner.hwnd = 0;
            inner.standby_hwnd = 0;
            (h1, h2)
        };
        for h in [hwnd, standby_hwnd] {
            if h != 0 {
                POPUP_INSTANCES.with(|m| m.borrow_mut().remove(&h));
                unsafe {
                    DestroyWindow(h as _);
                }
            }
        }
    }
}

fn create_popup_hwnd(mode: &str, opacity: i32) -> (isize, bool) {
    let cls = to_wide(CLASS_NAME);
    let title = to_wide("CockpitOverlayPopup");
    let hinst = unsafe { GetModuleHandleW(std::ptr::null()) };
    let hwnd = unsafe {
        CreateWindowExW(
            WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST,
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

pub(crate) fn set_window_cloaked(hwnd: isize, cloaked: bool) -> bool {
    if hwnd == 0 {
        return false;
    }
    let val: i32 = if cloaked { 1 } else { 0 };
    unsafe {
        DwmSetWindowAttribute(
            hwnd as _,
            13, // DWMWA_CLOAK
            (&val as *const i32).cast(),
            std::mem::size_of::<i32>() as u32,
        ) == 0
    }
}

fn ensure_window_created(inner_rc: &Rc<RefCell<PopupInner>>) {
    let (need_primary, need_standby, mode, opacity) = {
        let inner = inner_rc.borrow();
        (
            inner.hwnd == 0,
            inner.standby_hwnd == 0,
            inner.blur_mode.clone(),
            inner.opacity_pct,
        )
    };
    if !need_primary && !need_standby {
        return;
    }

    let primary = if need_primary {
        Some(create_popup_hwnd(&mode, opacity))
    } else {
        None
    };
    let standby = if need_standby {
        Some(create_popup_hwnd(&mode, opacity))
    } else {
        None
    };

    let mut newly_created = Vec::with_capacity(2);
    {
        let mut inner = inner_rc.borrow_mut();
        if let Some((h, acrylic)) = primary {
            if h != 0 {
                inner.hwnd = h;
                inner.acrylic_enabled = acrylic;
                newly_created.push(h);
            }
        }
        if let Some((h, _)) = standby {
            if h != 0 {
                inner.standby_hwnd = h;
                newly_created.push(h);
            }
        }
    }

    if !newly_created.is_empty() {
        POPUP_INSTANCES.with(|m| {
            let mut map = m.borrow_mut();
            for h in newly_created {
                map.insert(h, Rc::clone(inner_rc));
            }
        });
    }
}

impl PopupInner {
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

    fn kill_all_timers(&self) {
        for h in [self.hwnd, self.standby_hwnd] {
            if h != 0 {
                unsafe {
                    KillTimer(h as _, TIMER_EXPAND_GRACE);
                    KillTimer(h as _, TIMER_CONFIRM_EXPIRE);
                }
            }
        }
    }

    fn sync_timers(&self) {
        if self.standby_hwnd != 0 {
            unsafe {
                KillTimer(self.standby_hwnd as _, TIMER_EXPAND_GRACE);
                KillTimer(self.standby_hwnd as _, TIMER_CONFIRM_EXPIRE);
            }
        }
        if self.hwnd == 0 {
            return;
        }
        let now = Instant::now();
        unsafe {
            if let Some(until) = self.expand_grace_until {
                let ms = until
                    .saturating_duration_since(now)
                    .as_millis()
                    .clamp(16, EXPAND_GRACE_MS as u128) as u32;
                SetTimer(self.hwnd as _, TIMER_EXPAND_GRACE, ms, None);
            } else {
                KillTimer(self.hwnd as _, TIMER_EXPAND_GRACE);
            }
            if let Some(deadline) = self.confirm_deadline {
                let ms = deadline
                    .saturating_duration_since(now)
                    .as_millis()
                    .clamp(50, CONFIRM_TIMEOUT_MS as u128) as u32;
                SetTimer(self.hwnd as _, TIMER_CONFIRM_EXPIRE, ms, None);
            } else {
                KillTimer(self.hwnd as _, TIMER_CONFIRM_EXPIRE);
            }
        }
    }

    fn reconcile_confirm_state(&mut self) {
        let Some(ref target_id) = self.confirm_switch_account_id else {
            return;
        };
        let still_valid = self.antigravity_enabled
            && self.others_expanded
            && self.switching_account_id.is_none()
            && self.snapshot.state == ConnectionState::Connected
            && self.snapshot.active_account.is_some()
            && self
                .snapshot
                .other_accounts
                .iter()
                .any(|a| a.id == *target_id && !a.disabled);
        if !still_valid {
            self.confirm_switch_account_id = None;
            self.confirm_deadline = None;
        }
    }

    fn toggle_others_at(&mut self, now: Instant) -> bool {
        self.others_expanded = !self.others_expanded;
        self.hovered_action = None;
        self.confirm_switch_account_id = None;
        self.confirm_deadline = None;
        if self.others_expanded {
            self.expand_grace_until = Some(now + Duration::from_millis(EXPAND_GRACE_MS));
        } else {
            self.expand_grace_until = None;
            self.scroll_offset = 0.0;
        }
        self.others_expanded
    }

    fn is_in_expand_grace(&self, now: Instant) -> bool {
        self.expand_grace_until.map(|u| now < u).unwrap_or(false)
    }

    fn arm_switch_at(&mut self, account_id: &str, now: Instant) -> bool {
        if self.is_in_expand_grace(now) || self.switching_account_id.is_some() {
            return false;
        }
        let can_switch = self
            .snapshot
            .other_accounts
            .iter()
            .any(|a| a.id == account_id && !a.disabled);
        if !can_switch {
            return false;
        }
        self.confirm_switch_account_id = Some(account_id.to_string());
        self.confirm_deadline = Some(now + Duration::from_millis(CONFIRM_TIMEOUT_MS));
        self.hovered_action = None;
        true
    }

    fn confirm_switch(&mut self, account_id: &str) -> Option<String> {
        if self.switching_account_id.is_some() {
            return None;
        }
        if self.confirm_switch_account_id.as_deref() != Some(account_id) {
            return None;
        }
        self.confirm_switch_account_id = None;
        self.confirm_deadline = None;
        self.hovered_action = None;
        Some(account_id.to_string())
    }

    fn cancel_confirm(&mut self) -> bool {
        if self.confirm_switch_account_id.is_none() && self.confirm_deadline.is_none() {
            return false;
        }
        self.confirm_switch_account_id = None;
        self.confirm_deadline = None;
        if matches!(
            self.hovered_action,
            Some(HitAction::ConfirmSwitch(_)) | Some(HitAction::CancelSwitch)
        ) {
            self.hovered_action = None;
        }
        true
    }

    fn expire_timers_at(&mut self, now: Instant) -> bool {
        let mut changed = false;
        if let Some(until) = self.expand_grace_until {
            if now >= until {
                self.expand_grace_until = None;
                changed = true;
            }
        }
        if let Some(deadline) = self.confirm_deadline {
            if now >= deadline {
                self.confirm_deadline = None;
                self.confirm_switch_account_id = None;
                if matches!(
                    self.hovered_action,
                    Some(HitAction::ConfirmSwitch(_)) | Some(HitAction::CancelSwitch)
                ) {
                    self.hovered_action = None;
                }
                changed = true;
            }
        }
        changed
    }

    fn render(&mut self) {
        self.render_with_visibility(true);
    }

    fn render_with_visibility(&mut self, was_visible: bool) {
        if self.hwnd == 0 {
            return;
        }

        let s = self.scale() as f32;
        let card_w = (CARD_WIDTH_DIP * s).round();
        let inner_pad_x = 12.0 * s;
        let inner_pad_y = 10.0 * s;
        let content_w = card_w - inner_pad_x * 2.0;

        // Measure layout height first
        let empty_box_h =
            if let Some((title, body)) = compute_empty_notice(self.antigravity_enabled, &self.external_providers)
            {
                let text_w = (content_w - 20.0 * s).max(40.0);
                let mut r = self.renderer.borrow_mut();
                let (_, th) = r.measure_text(None, true, 12.0 * s, &title, Some(text_w));
                let (_, bh) = r.measure_text(None, false, 11.0 * s, &body, Some(text_w));
                (16.0 * s + th + 3.0 * s + bh).ceil()
            } else {
                0.0
            };

        let show_antigravity_active = self.antigravity_enabled
            && self.snapshot.state == ConnectionState::Connected
            && self.snapshot.active_account.is_some();

        let ag_section_h =
            measure_antigravity_section_height(self.antigravity_enabled, &self.snapshot, s);

        let show_ctx = self.antigravity_enabled
            && self.show_context_bar
            && self
                .session_context
                .as_ref()
                .map(|c| c.context_tokens > 0)
                .unwrap_or(false);
        let ctx_section_h = if show_ctx { (44.0 * s).ceil() } else { 0.0 };

        let other_rows_count = if show_antigravity_active {
            self.snapshot.other_accounts.len()
        } else {
            0
        };
        let (total_others_h, viewport_h, others_section_h) =
            compute_others_viewport_and_section_height(other_rows_count, self.others_expanded, s);
        self.max_scroll = if self.others_expanded {
            (total_others_h - viewport_h).max(0.0)
        } else {
            0.0
        };
        self.scroll_offset = self.scroll_offset.clamp(0.0, self.max_scroll);

        let status_banner = compute_status_banner(
            self.last_error.as_deref(),
            self.antigravity_enabled,
            self.switching_account_id.as_deref(),
        );
        let status_h = if let Some((ref banner_str, _)) = status_banner {
            let banner_w = (content_w - 4.0 * s).max(40.0);
            let mut r = self.renderer.borrow_mut();
            let (_, bh) = r.measure_text(None, false, 11.0 * s, banner_str, Some(banner_w));
            compute_status_banner_height(bh, s)
        } else {
            0.0
        };

        let header_h = 26.0 * s;
        let mut total_content_h = header_h;
        if empty_box_h > 0.0 {
            total_content_h += 8.0 * s + empty_box_h;
        }
        if ag_section_h > 0.0 {
            total_content_h += 9.0 * s + ag_section_h;
        }
        if ctx_section_h > 0.0 {
            total_content_h += 8.0 * s + ctx_section_h;
        }
        if others_section_h > 0.0 {
            total_content_h += 6.0 * s + others_section_h;
        }
        let has_preceding_body =
            empty_box_h > 0.0 || ag_section_h > 0.0 || ctx_section_h > 0.0 || others_section_h > 0.0;
        let ext_sections_h: f32 = self
            .external_providers
            .iter()
            .filter(|ext| ext.is_visible())
            .enumerate()
            .map(|(vis_idx, ext)| {
                let div_h = if vis_idx == 0 && !has_preceding_body {
                    9.0 * s
                } else {
                    9.0 * s + 8.0 * s
                };
                div_h + measure_external_section_height(ext, s)
            })
            .sum();
        total_content_h += ext_sections_h;
        if status_h > 0.0 {
            total_content_h += 6.0 * s + status_h;
        }

        let card_h = (inner_pad_y * 2.0 + total_content_h).ceil();
        let win_w = card_w as i32;
        let win_h = card_h as i32;

        let (win_x, win_y) =
            compute_window_position(self.last_anchor.as_ref(), s as f64, win_w, win_h);
        let geometry_changed =
            win_x != self.last_x || win_y != self.last_y || win_w != self.last_w || win_h != self.last_h;
        self.last_x = win_x;
        self.last_y = win_y;
        self.last_w = win_w;
        self.last_h = win_h;

        let strategy = choose_present_strategy(was_visible, geometry_changed, self.standby_hwnd != 0);
        self.paint_internal(None, strategy, geometry_changed, (win_x, win_y, win_w, win_h));
    }

    fn paint_to_hdc(&mut self, target_hdc: windows_sys::Win32::Graphics::Gdi::HDC) {
        self.paint_internal(
            Some(target_hdc),
            PresentStrategy::InPlace,
            false,
            (self.last_x, self.last_y, self.last_w, self.last_h),
        );
    }

    fn paint_internal(
        &mut self,
        target_hdc: Option<windows_sys::Win32::Graphics::Gdi::HDC>,
        strategy: PresentStrategy,
        geometry_changed: bool,
        target_rect: (i32, i32, i32, i32),
    ) {
        if self.hwnd == 0 || self.last_w <= 0 || self.last_h <= 0 {
            return;
        }
        if let Some(hdc) = target_hdc {
            if hdc.is_null() {
                return;
            }
        }

        let s = self.scale() as f32;
        let card_w = self.last_w as f32;
        let card_h = self.last_h as f32;
        let inner_pad_x = 12.0 * s;
        let inner_pad_y = 10.0 * s;
        let content_w = card_w - inner_pad_x * 2.0;
        let now_ms = now_utc_ms();

        let (empty_title, empty_body, empty_box_h) =
            if let Some((title, body)) = compute_empty_notice(self.antigravity_enabled, &self.external_providers)
            {
                let text_w = (content_w - 20.0 * s).max(40.0);
                let mut r = self.renderer.borrow_mut();
                let (_, th) = r.measure_text(None, true, 12.0 * s, &title, Some(text_w));
                let (_, bh) = r.measure_text(None, false, 11.0 * s, &body, Some(text_w));
                (Some(title), Some(body), (16.0 * s + th + 3.0 * s + bh).ceil())
            } else {
                (None, None, 0.0)
            };

        let ag_section_h =
            measure_antigravity_section_height(self.antigravity_enabled, &self.snapshot, s);

        let show_antigravity_active = self.antigravity_enabled
            && self.snapshot.state == ConnectionState::Connected
            && self.snapshot.active_account.is_some();

        let active_rows = if show_antigravity_active {
            self.snapshot
                .active_account
                .as_ref()
                .map(|a| build_rows(a, now_ms, self.color_levels))
                .unwrap_or_default()
        } else {
            Vec::new()
        };
        let active_note = if show_antigravity_active {
            self.snapshot
                .active_account
                .as_ref()
                .and_then(format_account_note)
        } else {
            None
        };

        let show_ctx = self.antigravity_enabled
            && self.show_context_bar
            && self
                .session_context
                .as_ref()
                .map(|c| c.context_tokens > 0)
                .unwrap_or(false);

        let other_rows: Vec<OtherAccountRowData> = if show_antigravity_active {
            self.snapshot
                .other_accounts
                .iter()
                .map(|acc| {
                    build_other_row(
                        acc,
                        now_ms,
                        self.switching_account_id.as_deref(),
                        self.color_levels,
                    )
                })
                .collect()
        } else {
            Vec::new()
        };

        let row_h = 42.0 * s;
        let row_gap = 2.0 * s;
        let (total_others_h, viewport_h, others_section_h) =
            compute_others_viewport_and_section_height(other_rows.len(), self.others_expanded, s);
        let has_scroll = total_others_h > viewport_h + 0.5;

        let status_banner = compute_status_banner(
            self.last_error.as_deref(),
            self.antigravity_enabled,
            self.switching_account_id.as_deref(),
        );

        let mut new_hitboxes: Vec<Hitbox> = Vec::new();
        let antigravity_enabled = self.antigravity_enabled;
        let snapshot = self.snapshot.clone();
        let external_providers = self.external_providers.clone();
        let is_refreshing = self.is_refreshing;
        let switching_account_id = self.switching_account_id.clone();
        let color_levels = self.color_levels;
        let session_ctx = self.session_context.clone();
        let hovered_action = self.hovered_action.clone();
        let scroll_offset = self.scroll_offset;
        let acrylic_enabled = self.acrylic_enabled;
        let blur_mode = self.blur_mode.clone();
        let opacity_pct = self.opacity_pct;
        let others_expanded = self.others_expanded;
        let in_expand_grace = self.is_in_expand_grace(Instant::now());
        let confirm_account_id = self.confirm_switch_account_id.clone();

        let draw_frame = |ctx: &mut DrawCtx<'_>| -> Result<(), String> {
                // Background tint (DWM clips to rounded corners on Win11)
                let alpha = ((opacity_pct.clamp(20, 100) as f32 / 100.0) * 255.0).round() as u8;
                let bg = if acrylic_enabled && blur_mode == POPUP_BLUR_ACRYLIC {
                    ACRYLIC_TINT_COLOR
                } else if acrylic_enabled {
                    Rgba::rgba(alpha, 0x14, 0x17, 0x1E)
                } else {
                    FALLBACK_BG_COLOR
                };
                let border = if acrylic_enabled {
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
                    if acrylic_enabled { 8.0 * s } else { 2.0 },
                    1.0 * s,
                    border,
                );

                let x0 = inner_pad_x;
                let mut y = inner_pad_y;

                // --- Slim Header (Quotas + Refresh button) ---
                let header_h = 22.0 * s;
                let (_, title_h) = ctx.measure(None, true, 12.0 * s, "Quotas", None);
                ctx.draw_text(
                    None,
                    true,
                    12.0 * s,
                    "Quotas",
                    x0,
                    y + (header_h - title_h) / 2.0,
                    HEADER_LABEL_COLOR,
                    None,
                );

                let refresh_btn_sz = 22.0 * s;
                let refresh_btn_x = x0 + content_w - refresh_btn_sz;
                let has_visible_ext = external_providers.iter().any(|p| p.is_visible());
                let any_ext_refreshing = external_providers.iter().any(|p| p.is_refreshing);
                let refresh_enabled = ((antigravity_enabled && snapshot.state == ConnectionState::Connected)
                    || has_visible_ext)
                    && !(antigravity_enabled && (is_refreshing || switching_account_id.is_some()))
                    && !any_ext_refreshing;
                let refresh_hovered =
                    refresh_enabled && hovered_action == Some(HitAction::Refresh);

                if refresh_hovered {
                    ctx.fill_rounded_rect(
                        refresh_btn_x,
                        y,
                        refresh_btn_sz,
                        refresh_btn_sz,
                        6.0 * s,
                        BTN_HOVER_COLOR,
                    );
                }
                let refresh_fg = if refresh_enabled {
                    if refresh_hovered {
                        TEXT_COLOR
                    } else {
                        Rgba::rgba(0x99, 0xFF, 0xFF, 0xFF)
                    }
                } else {
                    Rgba::rgba(0x55, 0xFF, 0xFF, 0xFF)
                };
                let (rw, rh) = ctx.measure(None, false, 13.5 * s, "↻", None);
                ctx.draw_text(
                    None,
                    false,
                    13.5 * s,
                    "↻",
                    refresh_btn_x + (refresh_btn_sz - rw) / 2.0,
                    y + (refresh_btn_sz - rh) / 2.0 - 0.5 * s,
                    refresh_fg,
                    None,
                );
                new_hitboxes.push(Hitbox {
                    x: refresh_btn_x,
                    y,
                    w: refresh_btn_sz,
                    h: refresh_btn_sz,
                    action: HitAction::Refresh,
                    enabled: refresh_enabled,
                });

                y += header_h + 4.0 * s;
                ctx.fill_rect(x0, y, content_w, (1.0 * s).max(1.0), DIVIDER_COLOR);

                // --- Offline / Empty Notice ---
                let has_empty_notice = empty_title.is_some() && empty_body.is_some();
                if let (Some(et), Some(eb)) = (empty_title, empty_body) {
                    y += 8.0 * s;
                    ctx.fill_rounded_rect(x0, y, content_w, empty_box_h, 7.0 * s, EMPTY_CARD_BG);
                    ctx.stroke_rounded_rect(
                        x0,
                        y,
                        content_w,
                        empty_box_h,
                        7.0 * s,
                        1.0 * s,
                        DIVIDER_COLOR,
                    );
                    let tx = x0 + 10.0 * s;
                    let tw = content_w - 20.0 * s;
                    let (_, th1) = ctx.measure(None, true, 12.0 * s, &et, Some(tw));
                    ctx.draw_text(None, true, 12.0 * s, &et, tx, y + 8.0 * s, TEXT_COLOR, Some(tw));
                    ctx.draw_text(
                        None,
                        false,
                        11.0 * s,
                        &eb,
                        tx,
                        y + 8.0 * s + th1 + 3.0 * s,
                        MUTED_COLOR,
                        Some(tw),
                    );
                    y += empty_box_h;
                }

                // --- Antigravity Provider Section (unified layout) ---
                if antigravity_enabled {
                    y += 9.0 * s;
                    let sec_start_y = y;

                    if show_antigravity_active {
                        if let Some(ref active) = snapshot.active_account {
                            let ag_icon_col = if active.disabled || active.is_forbidden {
                                BAD_COLOR
                            } else if active.is_stale {
                                WARN_COLOR
                            } else {
                                provider_icon_color_for_connection(snapshot.state)
                            };
                            let ag_badge = if active.disabled {
                                Some(("OFF".to_string(), BAD_COLOR))
                            } else if active.is_forbidden {
                                Some(("403".to_string(), BAD_COLOR))
                            } else if active.is_stale {
                                Some(("STALE".to_string(), WARN_COLOR))
                            } else {
                                active.subscription_tier.as_deref().and_then(format_tier_badge)
                            };
                            draw_provider_section_header(
                                ctx,
                                x0,
                                y,
                                content_w,
                                ProviderKind::Antigravity,
                                ag_icon_col,
                                "Antigravity",
                                Some(&active.email),
                                ag_badge.as_ref(),
                                s,
                            );
                            y += PROVIDER_HEADER_HEIGHT_DIP * s;

                            if let Some(ref note) = active_note {
                                y += 2.0 * s;
                                ctx.draw_text_ellipsis(
                                    None,
                                    false,
                                    11.0 * s,
                                    note,
                                    x0,
                                    y,
                                    content_w,
                                    WARN_COLOR,
                                );
                                y += 14.0 * s;
                            }

                            y += 4.0 * s;
                            for r in &active_rows {
                                draw_quota_row(ctx, x0, y + 2.0 * s, content_w, r, s);
                                y += 20.0 * s;
                            }
                        }
                    } else {
                        draw_provider_section_header(
                            ctx,
                            x0,
                            y,
                            content_w,
                            ProviderKind::Antigravity,
                            provider_icon_color_for_connection(snapshot.state),
                            "Antigravity",
                            None,
                            None,
                            s,
                        );
                        y += PROVIDER_HEADER_HEIGHT_DIP * s;

                        let (note_text, note_col) = antigravity_offline_note_and_color(&snapshot);
                        y += 2.0 * s;
                        ctx.draw_text_ellipsis(
                            None,
                            false,
                            11.0 * s,
                            &note_text,
                            x0,
                            y,
                            content_w,
                            note_col,
                        );
                    }

                    y = sec_start_y + ag_section_h;
                }

                // --- Active Session Context (inside Antigravity section) ---
                if show_ctx {
                    if let Some(ref sc) = session_ctx {
                        y += 8.0 * s;
                        let ctx_start_y = y;

                        let surf = match sc.surface {
                            SessionSurfaceKind::Cli => "CLI",
                            SessionSurfaceKind::T3 => "T3",
                            _ => "IDE",
                        };
                        let (stw, _) = ctx.measure(None, true, 9.5 * s, surf, None);
                        let bw = (stw + 10.0 * s).ceil();
                        let bh = 16.0 * s;
                        let bx = x0 + content_w - bw;
                        ctx.fill_rounded_rect(bx, y, bw, bh, 4.0 * s, ACCENT_SOFT_COLOR);
                        ctx.draw_text(
                            None,
                            true,
                            9.5 * s,
                            surf,
                            bx + (bw - stw) / 2.0,
                            y + 2.0 * s,
                            ACCENT_COLOR,
                            None,
                        );
                        ctx.draw_text_ellipsis(
                            None,
                            true,
                            11.5 * s,
                            &sc.title,
                            x0,
                            y,
                            (bx - 6.0 * s - x0).max(40.0),
                            TEXT_COLOR,
                        );

                        let pct = sc.fill_percent.clamp(0.0, 100.0);
                        let val_text = format!(
                            "{} / {} ({}%)",
                            format_compact_tokens(sc.context_tokens),
                            format_compact_tokens(sc.max_context_tokens),
                            pct.round() as i32
                        );
                        let bar_row_y = y + 21.0 * s;
                        let (vw, vh) = ctx.measure(None, true, 11.0 * s, &val_text, None);
                        let val_color = if color_levels && pct >= 80.0 {
                            BAD_COLOR
                        } else {
                            TEXT_COLOR
                        };
                        ctx.draw_text(
                            None,
                            true,
                            11.0 * s,
                            &val_text,
                            x0 + content_w - vw,
                            bar_row_y,
                            val_color,
                            None,
                        );
                        ctx.draw_text(None, false, 11.0 * s, "Ctx", x0, bar_row_y, MUTED_COLOR, None);

                        let bar_x = x0 + 32.0 * s;
                        let bar_right = x0 + content_w - vw - 8.0 * s;
                        let bar_w = (bar_right - bar_x).max(20.0);
                        let bar_h = 5.0 * s;
                        let bar_y = bar_row_y + (vh - bar_h) / 2.0;
                        ctx.fill_rounded_rect(bar_x, bar_y, bar_w, bar_h, 2.5 * s, TRACK_COLOR);
                        if pct > 0.0 {
                            let fill_w = (bar_w * (pct as f32 / 100.0)).clamp(bar_h, bar_w);
                            let fill_col = if !color_levels {
                                ACCENT_COLOR
                            } else if pct >= 80.0 {
                                BAD_COLOR
                            } else if pct >= 50.0 {
                                WARN_COLOR
                            } else {
                                SKY_COLOR
                            };
                            ctx.fill_rounded_rect(bar_x, bar_y, fill_w, bar_h, 2.5 * s, fill_col);
                        }
                        y = ctx_start_y + (44.0 * s).ceil();
                    }
                }

                // --- Other Accounts (Read-only Accordion inside Antigravity section) ---
                if !other_rows.is_empty() {
                    y += 6.0 * s;
                    let others_start_y = y;

                    let toggle_h = 24.0 * s;
                    let toggle_hovered = hovered_action == Some(HitAction::ToggleOthers);
                    if toggle_hovered {
                        ctx.fill_rounded_rect(x0, y, content_w, toggle_h, 7.0 * s, ROW_HOVER_COLOR);
                    }

                    let chev = if others_expanded { "▾" } else { "▸" };
                    let (cw, ch) = ctx.measure(None, false, 11.0 * s, chev, None);
                    ctx.draw_text(
                        None,
                        false,
                        11.0 * s,
                        chev,
                        x0 + 6.0 * s,
                        y + (toggle_h - ch) / 2.0,
                        MUTED_COLOR,
                        None,
                    );

                    let hdr = format!("Other accounts ({})", other_rows.len());
                    let (_, hh) = ctx.measure(None, true, 11.5 * s, &hdr, None);
                    ctx.draw_text(
                        None,
                        true,
                        11.5 * s,
                        &hdr,
                        x0 + 6.0 * s + cw + 6.0 * s,
                        y + (toggle_h - hh) / 2.0,
                        HEADER_LABEL_COLOR,
                        None,
                    );

                    // Health dots visible when collapsed
                    if !others_expanded {
                        let mut dot_x = x0 + content_w - 8.0 * s;
                        for row in other_rows.iter().rev() {
                            ctx.fill_ellipse(
                                dot_x,
                                y + toggle_h / 2.0,
                                2.75 * s,
                                2.75 * s,
                                row.health_dot,
                            );
                            dot_x -= 9.5 * s;
                        }
                    }

                    new_hitboxes.push(Hitbox {
                        x: x0,
                        y,
                        w: content_w,
                        h: toggle_h,
                        action: HitAction::ToggleOthers,
                        enabled: true,
                    });
                    y += toggle_h;

                    if others_expanded && viewport_h > 0.5 {
                        y += 4.0 * s;
                        let list_x = x0;
                        let list_y = y;
                        let rows_w = if has_scroll {
                            content_w - 7.0 * s
                        } else {
                            content_w
                        };

                        ctx.push_clip(list_x, list_y, rows_w, viewport_h);
                        let mut cur_y = list_y - scroll_offset;

                        for row in &other_rows {
                            if cur_y + row_h >= list_y && cur_y <= list_y + viewport_h {
                                let ix = list_x + 7.0 * s;
                                let iw = rows_w - 14.0 * s;
                                let ry = cur_y + 5.0 * s;
                                let top_h = 17.0 * s;
                                let is_confirming =
                                    confirm_account_id.as_deref() == Some(row.id.as_str());

                                if is_confirming {
                                    ctx.fill_rounded_rect(
                                        list_x,
                                        cur_y,
                                        rows_w,
                                        row_h,
                                        7.0 * s,
                                        CONFIRM_ROW_BG,
                                    );
                                    ctx.stroke_rounded_rect(
                                        list_x + 0.5,
                                        cur_y + 0.5,
                                        rows_w - 1.0,
                                        row_h - 1.0,
                                        7.0 * s,
                                        (1.0 * s).max(1.0),
                                        CONFIRM_ROW_BORDER,
                                    );
                                }

                                let mut right_edge = ix + iw;
                                let vis_top = ry.max(list_y);
                                let vis_bot = (ry + top_h).min(list_y + viewport_h);

                                if is_confirming {
                                    let no_w = 20.0 * s;
                                    let no_x = right_edge - no_w;
                                    let no_hovered = hovered_action == Some(HitAction::CancelSwitch);
                                    let no_bg = if no_hovered {
                                        CONFIRM_NO_BG_HOVER
                                    } else {
                                        CONFIRM_NO_BG_IDLE
                                    };
                                    let no_border = if no_hovered {
                                        CONFIRM_NO_BORDER_HOVER
                                    } else {
                                        CONFIRM_NO_BORDER_IDLE
                                    };
                                    let no_fg = if no_hovered {
                                        Rgba::rgb(0xFF, 0xFF, 0xFF)
                                    } else {
                                        Rgba::rgb(0xCB, 0xD5, 0xE1)
                                    };
                                    draw_action_pill(
                                        ctx,
                                        no_x,
                                        ry,
                                        no_w,
                                        top_h,
                                        5.0 * s,
                                        no_bg,
                                        no_border,
                                        s,
                                    );
                                    let x_sz = 9.0 * s;
                                    ctx.draw_close_icon(
                                        no_x + (no_w - x_sz) / 2.0,
                                        ry + (top_h - x_sz) / 2.0,
                                        x_sz,
                                        (1.3 * s).max(1.0),
                                        no_fg,
                                    );

                                    let yes_w = 24.0 * s;
                                    let yes_x = no_x - 4.0 * s - yes_w;
                                    let yes_hovered = row.can_switch
                                        && hovered_action
                                            == Some(HitAction::ConfirmSwitch(row.id.clone()));
                                    let yes_bg = if yes_hovered {
                                        CONFIRM_YES_BG_HOVER
                                    } else {
                                        CONFIRM_YES_BG_IDLE
                                    };
                                    let yes_fg = if yes_hovered {
                                        Rgba::rgb(0xFF, 0xFF, 0xFF)
                                    } else {
                                        CONFIRM_YES_FG
                                    };
                                    draw_action_pill(
                                        ctx,
                                        yes_x,
                                        ry,
                                        yes_w,
                                        top_h,
                                        5.0 * s,
                                        yes_bg,
                                        CONFIRM_YES_BORDER,
                                        s,
                                    );
                                    let chk_sz = 10.0 * s;
                                    ctx.draw_check_icon(
                                        yes_x + (yes_w - chk_sz) / 2.0,
                                        ry + (top_h - chk_sz) / 2.0,
                                        chk_sz,
                                        (1.45 * s).max(1.1),
                                        yes_fg,
                                    );

                                    if vis_bot > vis_top {
                                        new_hitboxes.push(Hitbox {
                                            x: yes_x,
                                            y: vis_top,
                                            w: yes_w,
                                            h: vis_bot - vis_top,
                                            action: HitAction::ConfirmSwitch(row.id.clone()),
                                            enabled: row.can_switch,
                                        });
                                        new_hitboxes.push(Hitbox {
                                            x: no_x,
                                            y: vis_top,
                                            w: no_w,
                                            h: vis_bot - vis_top,
                                            action: HitAction::CancelSwitch,
                                            enabled: true,
                                        });
                                    }

                                    right_edge = yes_x - 6.0 * s;
                                } else {
                                    if row.show_switch {
                                        let sw_w = 22.0 * s;
                                        let sw_x = right_edge - sw_w;
                                        if row.is_switching_this {
                                            draw_action_pill(
                                                ctx,
                                                sw_x,
                                                ry,
                                                sw_w,
                                                top_h,
                                                5.0 * s,
                                                SWITCH_GRACE_BG,
                                                SWITCH_BTN_BORDER_IDLE,
                                                s,
                                            );
                                            let (dw, dh) =
                                                ctx.measure(None, true, 10.0 * s, "…", None);
                                            ctx.draw_text(
                                                None,
                                                true,
                                                10.0 * s,
                                                "…",
                                                sw_x + (sw_w - dw) / 2.0,
                                                ry + (top_h - dh) / 2.0,
                                                SWITCH_GRACE_FG,
                                                None,
                                            );
                                        } else {
                                            let sw_enabled = row.can_switch && !in_expand_grace;
                                            let sw_hovered = sw_enabled
                                                && hovered_action
                                                    == Some(HitAction::ArmSwitch(row.id.clone()));
                                            let (sw_bg, sw_border, sw_fg) = if in_expand_grace {
                                                (
                                                    SWITCH_GRACE_BG,
                                                    SWITCH_GRACE_BORDER,
                                                    SWITCH_GRACE_FG,
                                                )
                                            } else if sw_hovered {
                                                (
                                                    SWITCH_BTN_BG_HOVER,
                                                    SWITCH_BTN_BORDER_HOVER,
                                                    Rgba::rgb(0xFF, 0xFF, 0xFF),
                                                )
                                            } else if row.can_switch {
                                                (
                                                    SWITCH_BTN_BG_IDLE,
                                                    SWITCH_BTN_BORDER_IDLE,
                                                    SWITCH_BTN_FG,
                                                )
                                            } else {
                                                (
                                                    SWITCH_GRACE_BG,
                                                    SWITCH_BTN_BORDER_IDLE,
                                                    SWITCH_GRACE_FG,
                                                )
                                            };
                                            draw_action_pill(
                                                ctx,
                                                sw_x,
                                                ry,
                                                sw_w,
                                                top_h,
                                                5.0 * s,
                                                sw_bg,
                                                sw_border,
                                                s,
                                            );
                                            let ico_sz = 10.5 * s;
                                            ctx.draw_switch_icon(
                                                sw_x + (sw_w - ico_sz) / 2.0,
                                                ry + (top_h - ico_sz) / 2.0,
                                                ico_sz,
                                                (1.25 * s).max(1.0),
                                                sw_fg,
                                            );
                                            if sw_enabled && vis_bot > vis_top {
                                                new_hitboxes.push(Hitbox {
                                                    x: sw_x,
                                                    y: vis_top,
                                                    w: sw_w,
                                                    h: vis_bot - vis_top,
                                                    action: HitAction::ArmSwitch(row.id.clone()),
                                                    enabled: true,
                                                });
                                            }
                                        }
                                        right_edge = sw_x - 5.0 * s;
                                    }

                                    if let Some((ref label, dot_col)) = row.badge {
                                        let bw = 54.0 * s;
                                        let bh = 17.0 * s;
                                        let bx = right_edge - bw;
                                        draw_style2_badge(ctx, bx, ry, bw, bh, label, dot_col, s);
                                        right_edge = bx - 6.0 * s;
                                    }
                                }

                                ctx.draw_text_ellipsis(
                                    None,
                                    true,
                                    12.0 * s,
                                    &row.email_short,
                                    ix,
                                    ry,
                                    (right_edge - ix).max(30.0),
                                    Rgba::rgba(0xE6, 0xFF, 0xFF, 0xFF),
                                );

                                // Mini 2-column quota bars (5h | W)
                                let mini_y = ry + 20.0 * s;
                                let col_gap = 10.0 * s;
                                let col_w = ((iw - col_gap) / 2.0).max(40.0);
                                draw_mini_quota_col(ctx, ix, mini_y, col_w, "5h", &row.five_hour, s);
                                draw_mini_quota_col(
                                    ctx,
                                    ix + col_w + col_gap,
                                    mini_y,
                                    col_w,
                                    "W",
                                    &row.weekly,
                                    s,
                                );
                            }
                            cur_y += row_h + row_gap;
                        }
                        ctx.pop_clip();

                        if has_scroll && total_others_h > 0.0 {
                            let track_x = list_x + rows_w + 2.0 * s;
                            let thumb_h = ((viewport_h / total_others_h) * viewport_h).max(18.0 * s);
                            let max_off = (total_others_h - viewport_h).max(1.0);
                            let thumb_y =
                                list_y + (scroll_offset / max_off) * (viewport_h - thumb_h);
                            ctx.fill_rounded_rect(
                                track_x,
                                thumb_y,
                                3.5 * s,
                                thumb_h,
                                1.75 * s,
                                SCROLL_THUMB_COLOR,
                            );
                        }
                    }
                    y = others_start_y + others_section_h;
                }

                // --- External Providers (Codex / Claude) ---
                let has_preceding_body =
                    has_empty_notice || ag_section_h > 0.0 || show_ctx || !other_rows.is_empty();
                let mut visible_ext_idx = 0usize;
                for ext in &external_providers {
                    if !ext.is_visible() {
                        continue;
                    }
                    if visible_ext_idx == 0 && !has_preceding_body {
                        y += 9.0 * s;
                    } else {
                        y += 9.0 * s;
                        ctx.fill_rect(x0, y, content_w, (1.0 * s).max(1.0), DIVIDER_COLOR);
                        y += 8.0 * s;
                    }
                    visible_ext_idx += 1;

                    let sec_start_y = y;
                    let badge = if ext.is_stale {
                        Some(("STALE".to_string(), WARN_COLOR))
                    } else {
                        ext.subscription_tier.as_deref().and_then(format_tier_badge)
                    };
                    draw_provider_section_header(
                        ctx,
                        x0,
                        y,
                        content_w,
                        ext.provider,
                        provider_icon_color_for_external(ext),
                        &ext.display_name,
                        ext.email.as_deref(),
                        badge.as_ref(),
                        s,
                    );
                    y += PROVIDER_HEADER_HEIGHT_DIP * s;

                    if let Some((ref note_text, note_col)) = external_note_text_and_color(ext) {
                        y += 2.0 * s;
                        ctx.draw_text_ellipsis(
                            None,
                            false,
                            11.0 * s,
                            note_text,
                            x0,
                            y,
                            content_w,
                            note_col,
                        );
                        y += 14.0 * s;
                    }

                    if ext.has_quotas() {
                        let rows = build_external_rows(ext, now_ms, color_levels);
                        y += 4.0 * s;
                        for r in &rows {
                            draw_quota_row(ctx, x0, y + 2.0 * s, content_w, r, s);
                            y += 20.0 * s;
                        }
                    }

                    y = sec_start_y + measure_external_section_height(ext, s);
                }

                // --- Transient Status / Error Banner (no Updated: footer) ---
                if let Some((ref banner_str, banner_col)) = status_banner {
                    y += 6.0 * s;
                    let banner_w = (content_w - 4.0 * s).max(40.0);
                    let (_, bh) = ctx.measure(None, false, 11.0 * s, banner_str, Some(banner_w));
                    let banner_h = compute_status_banner_height(bh, s);
                    ctx.push_clip(x0, y, content_w, banner_h);
                    ctx.draw_text(
                        None,
                        false,
                        11.0 * s,
                        banner_str,
                        x0 + 2.0 * s,
                        y,
                        banner_col,
                        Some(banner_w),
                    );
                    ctx.pop_clip();
                }

                Ok(())
        };

        let old_hwnd = self.hwnd;
        let standby_hwnd = self.standby_hwnd;
        let (win_x, win_y, win_w, win_h) = target_rect;

        let res = if let Some(hdc) = target_hdc {
            let mut renderer = self.renderer.borrow_mut();
            renderer.render_into_hdc(hdc, win_w, win_h, draw_frame)
        } else {
            match strategy {
                PresentStrategy::FirstShowCloaked => {
                    let cloaked = set_window_cloaked(old_hwnd, true);
                    unsafe {
                        SetWindowPos(
                            old_hwnd as _,
                            HWND_TOPMOST,
                            win_x,
                            win_y,
                            win_w,
                            win_h,
                            SWP_NOACTIVATE | SWP_NOCOPYBITS,
                        );
                        ShowWindow(old_hwnd as _, SW_SHOWNA);
                    }
                    let present_res = {
                        let mut renderer = self.renderer.borrow_mut();
                        renderer.render_and_present_popup(old_hwnd, win_w, win_h, draw_frame, || {})
                    };
                    if cloaked {
                        unsafe {
                            DwmFlush();
                        }
                        set_window_cloaked(old_hwnd, false);
                    }
                    present_res
                }
                PresentStrategy::DoubleBufferSwap => {
                    if set_window_cloaked(standby_hwnd, true) {
                        unsafe {
                            SetWindowPos(
                                standby_hwnd as _,
                                HWND_TOPMOST,
                                win_x,
                                win_y,
                                win_w,
                                win_h,
                                SWP_NOACTIVATE | SWP_NOCOPYBITS,
                            );
                            ShowWindow(standby_hwnd as _, SW_SHOWNA);
                        }
                        let present_res = {
                            let mut renderer = self.renderer.borrow_mut();
                            renderer.render_and_present_popup(
                                standby_hwnd,
                                win_w,
                                win_h,
                                draw_frame,
                                || {},
                            )
                        };
                        unsafe {
                            DwmFlush();
                        }
                        set_window_cloaked(standby_hwnd, false);
                        set_window_cloaked(old_hwnd, true);
                        unsafe {
                            DwmFlush();
                            ShowWindow(old_hwnd as _, SW_HIDE);
                        }
                        set_window_cloaked(old_hwnd, false);

                        self.hwnd = standby_hwnd;
                        self.standby_hwnd = old_hwnd;

                        let mut pt = POINT { x: 0, y: 0 };
                        let inside = unsafe { GetCursorPos(&mut pt) } != 0
                            && pt.x >= win_x
                            && pt.x < win_x + win_w
                            && pt.y >= win_y
                            && pt.y < win_y + win_h;
                        if inside {
                            self.hovering_window = true;
                            let mut tme = TRACKMOUSEEVENT {
                                cbSize: std::mem::size_of::<TRACKMOUSEEVENT>() as u32,
                                dwFlags: TME_LEAVE,
                                hwndTrack: standby_hwnd as _,
                                dwHoverTime: 0,
                            };
                            unsafe {
                                TrackMouseEvent(&mut tme);
                            }
                        } else if self.hovering_window {
                            self.hovering_window = false;
                            self.hovered_action = None;
                            PENDING_POPUP_EVENTS
                                .with(|q| q.borrow_mut().push(PopupEvent::HoverChanged(false)));
                        }
                        present_res
                    } else {
                        let mut renderer = self.renderer.borrow_mut();
                        renderer.render_and_present_popup(old_hwnd, win_w, win_h, draw_frame, || {
                            if geometry_changed {
                                unsafe {
                                    DwmFlush();
                                    SetWindowPos(
                                        old_hwnd as _,
                                        HWND_TOPMOST,
                                        win_x,
                                        win_y,
                                        win_w,
                                        win_h,
                                        SWP_NOACTIVATE | SWP_NOCOPYBITS,
                                    );
                                }
                            }
                        })
                    }
                }
                PresentStrategy::InPlace => {
                    let mut renderer = self.renderer.borrow_mut();
                    renderer.render_and_present_popup(old_hwnd, win_w, win_h, draw_frame, || {
                        if geometry_changed {
                            unsafe {
                                DwmFlush();
                                SetWindowPos(
                                    old_hwnd as _,
                                    HWND_TOPMOST,
                                    win_x,
                                    win_y,
                                    win_w,
                                    win_h,
                                    SWP_NOACTIVATE | SWP_NOCOPYBITS,
                                );
                            }
                        }
                    })
                }
            }
        };

        if res.is_ok() {
            self.hitboxes = new_hitboxes;
        }
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum PresentStrategy {
    InPlace,
    FirstShowCloaked,
    DoubleBufferSwap,
}

fn choose_present_strategy(
    was_visible: bool,
    geometry_changed: bool,
    has_standby: bool,
) -> PresentStrategy {
    if !was_visible {
        PresentStrategy::FirstShowCloaked
    } else if geometry_changed && has_standby {
        PresentStrategy::DoubleBufferSwap
    } else {
        PresentStrategy::InPlace
    }
}

#[allow(clippy::too_many_arguments)]
fn draw_provider_section_header(
    ctx: &mut DrawCtx<'_>,
    x0: f32,
    y: f32,
    content_w: f32,
    provider: ProviderKind,
    icon_color: Rgba,
    display_name: &str,
    email: Option<&str>,
    badge: Option<&(String, Rgba)>,
    s: f32,
) {
    let header_h = PROVIDER_HEADER_HEIGHT_DIP * s;
    let title_right_x = draw_provider_title_with_icon(
        ctx,
        x0,
        y,
        header_h,
        Some((provider, icon_color)),
        display_name,
        s,
    );

    let mut right_edge = x0 + content_w;
    if let Some((label, badge_dot)) = badge {
        let bw = 54.0 * s;
        let bh = 17.0 * s;
        let bx = right_edge - bw;
        let by = y + (header_h - bh) / 2.0;
        draw_style2_badge(ctx, bx, by, bw, bh, label, *badge_dot, s);
        right_edge = bx - 6.0 * s;
    }

    if let Some(raw_email) = email {
        let (local, _) = split_email_for_display(raw_email);
        let short_email = if local.is_empty() {
            raw_email.trim()
        } else {
            local.as_str()
        };
        if !short_email.is_empty() {
            let email_x = title_right_x + 6.0 * s;
            let email_max_w = right_edge - email_x;
            if email_max_w > 18.0 * s {
                let (_, eh) = ctx.measure(None, false, 11.0 * s, short_email, None);
                ctx.draw_text_ellipsis(
                    None,
                    false,
                    11.0 * s,
                    short_email,
                    email_x,
                    y + (header_h - eh) / 2.0 + 0.5 * s,
                    email_max_w,
                    EMAIL_SUB_COLOR,
                );
            }
        }
    }
}

#[allow(clippy::too_many_arguments)]
fn draw_action_pill(
    ctx: &mut DrawCtx<'_>,
    x: f32,
    y: f32,
    w: f32,
    h: f32,
    radius: f32,
    bg: Rgba,
    border: Rgba,
    s: f32,
) {
    ctx.fill_rounded_rect(x, y, w, h, radius, bg);
    ctx.stroke_rounded_rect(x, y, w, h, radius, (1.0 * s).max(1.0), border);
}

fn compute_status_banner(
    last_error: Option<&str>,
    antigravity_enabled: bool,
    switching_account_id: Option<&str>,
) -> Option<(String, Rgba)> {
    if let Some(err) = last_error {
        return Some((err.to_string(), BAD_COLOR));
    }
    if antigravity_enabled && switching_account_id.is_some() {
        return Some(("Switching account…".to_string(), MUTED_COLOR));
    }
    None
}

fn compute_status_banner_height(measured_text_h: f32, scale: f32) -> f32 {
    (measured_text_h + 2.0 * scale)
        .clamp(16.0 * scale, 54.0 * scale)
        .ceil()
}

fn draw_provider_title_with_icon(
    ctx: &mut DrawCtx<'_>,
    x: f32,
    row_y: f32,
    row_h: f32,
    icon: Option<(ProviderKind, Rgba)>,
    title: &str,
    s: f32,
) -> f32 {
    let title_sz = PROVIDER_TITLE_FONT_DIP * s;
    let title_x = if let Some((provider, icon_col)) = icon {
        let icon_sz = PROVIDER_ICON_SIZE_DIP * s;
        let icon_y = (row_y + (row_h - icon_sz) / 2.0).round();
        ctx.draw_provider_icon(provider, x.round(), icon_y, icon_sz, icon_col);
        x + (PROVIDER_ICON_SIZE_DIP + PROVIDER_ICON_GAP_DIP) * s
    } else {
        x
    };
    let (title_w, title_h) = ctx.measure(None, true, title_sz, title, None);
    ctx.draw_text(
        None,
        true,
        title_sz,
        title,
        title_x,
        row_y + (row_h - title_h) / 2.0,
        TEXT_COLOR,
        None,
    );
    title_x + title_w
}

#[allow(clippy::too_many_arguments)]
fn draw_style2_badge(
    ctx: &mut DrawCtx<'_>,
    x: f32,
    y: f32,
    w: f32,
    h: f32,
    label: &str,
    dot_color: Rgba,
    s: f32,
) {
    ctx.fill_rounded_rect(x, y, w, h, 5.0 * s, BADGE_BG_COLOR);
    ctx.stroke_rounded_rect(x, y, w, h, 5.0 * s, (1.0 * s).max(1.0), BADGE_BORDER_COLOR);

    let dot_r = 2.5 * s;
    let gap = 4.0 * s;
    let (tw, th) = ctx.measure(None, true, 9.0 * s, label, None);
    let total_w = dot_r * 2.0 + gap + tw;
    let start_x = x + (w - total_w) / 2.0;

    ctx.fill_ellipse(
        start_x + dot_r,
        y + h / 2.0,
        dot_r,
        dot_r,
        dot_color,
    );
    ctx.draw_text(
        None,
        true,
        9.0 * s,
        label,
        start_x + dot_r * 2.0 + gap,
        y + (h - th) / 2.0,
        BADGE_TEXT_COLOR,
        None,
    );
}

fn draw_quota_row(ctx: &mut DrawCtx<'_>, x: f32, y: f32, w: f32, row: &QuotaRowData, s: f32) {
    let col_label_w = 36.0 * s;
    let col_pct_w = 34.0 * s;
    let col_cd_w = 42.0 * s;
    let bar_area_x = x + col_label_w + 4.0 * s;
    let bar_area_w = (w - col_label_w - col_pct_w - col_cd_w - 10.0 * s).max(20.0);
    let row_h = 16.0 * s;

    ctx.draw_text_ellipsis(None, false, 11.5 * s, &row.label, x, y, col_label_w, MUTED_COLOR);

    let bar_h = 5.0 * s;
    let bar_y = y + (row_h - bar_h) / 2.0;
    ctx.fill_rounded_rect(bar_area_x, bar_y, bar_area_w, bar_h, 2.5 * s, TRACK_COLOR);
    if let Some(p) = row.percentage {
        if p > 0 {
            let fill_w = (bar_area_w * (p as f32 / 100.0)).clamp(bar_h, bar_area_w);
            ctx.fill_rounded_rect(bar_area_x, bar_y, fill_w, bar_h, 2.5 * s, row.bar_color);
        }
    }

    let pct_x = x + col_label_w + 4.0 * s + bar_area_w + 6.0 * s;
    let (pw, _) = ctx.measure(None, true, 12.0 * s, &row.percent_text, None);
    ctx.draw_text(
        None,
        true,
        12.0 * s,
        &row.percent_text,
        pct_x + col_pct_w - pw,
        y,
        row.text_color,
        None,
    );

    let cd_x = pct_x + col_pct_w;
    let (cw, _) = ctx.measure(None, false, 11.0 * s, &row.countdown, None);
    ctx.draw_text(
        None,
        false,
        11.0 * s,
        &row.countdown,
        cd_x + col_cd_w - cw,
        y + 0.5 * s,
        SUBTLE_COLOR,
        None,
    );
}

fn draw_mini_quota_col(
    ctx: &mut DrawCtx<'_>,
    x: f32,
    y: f32,
    w: f32,
    label: &str,
    row: &QuotaRowData,
    s: f32,
) {
    let (lw, lh) = ctx.measure(None, false, 10.5 * s, label, None);
    let (pw, _) = ctx.measure(None, true, 11.0 * s, &row.percent_text, None);

    ctx.draw_text(None, false, 10.5 * s, label, x, y, SUBTLE_COLOR, None);

    let bar_x = x + lw + 5.0 * s;
    let bar_w = (w - lw - pw - 10.0 * s).max(16.0);
    let bar_h = 3.5 * s;
    let bar_y = y + (lh - bar_h) / 2.0;

    ctx.fill_rounded_rect(bar_x, bar_y, bar_w, bar_h, 1.75 * s, TRACK_COLOR);
    if let Some(p) = row.percentage {
        if p > 0 {
            let fill_w = (bar_w * (p as f32 / 100.0)).clamp(bar_h, bar_w);
            ctx.fill_rounded_rect(bar_x, bar_y, fill_w, bar_h, 1.75 * s, row.bar_color);
        }
    }

    ctx.draw_text(
        None,
        true,
        11.0 * s,
        &row.percent_text,
        x + w - pw,
        y - 0.5 * s,
        row.text_color,
        None,
    );
}

pub fn format_tier_badge(raw: &str) -> Option<(String, Rgba)> {
    let trimmed = raw.trim();
    if trimmed.is_empty() {
        return None;
    }
    let lower = trimmed.to_ascii_lowercase();
    if lower.contains("ultra") {
        return Some(("ULTRA".to_string(), WARN_COLOR));
    }
    if lower.contains("promax") || lower.contains("max") {
        return Some(("MAX".to_string(), MAX_DOT_COLOR));
    }
    if lower.contains("plus") {
        return Some(("PLUS".to_string(), PLUS_DOT_COLOR));
    }
    if lower.contains("team") {
        return Some(("TEAM".to_string(), SKY_COLOR));
    }
    if lower.contains("pro") {
        return Some(("PRO".to_string(), PRO_DOT_COLOR));
    }
    if lower.contains("free") {
        return Some(("FREE".to_string(), FREE_DOT_COLOR));
    }

    let mut clean = trimmed;
    if clean.len() >= 3 && clean[..3].eq_ignore_ascii_case("g1-") {
        clean = &clean[3..];
    }
    if clean.len() >= 5 && clean[clean.len() - 5..].eq_ignore_ascii_case("-tier") {
        clean = &clean[..clean.len() - 5];
    }
    let mut upper = clean.trim_matches(|c| c == '-' || c == '_' || c == ' ').to_ascii_uppercase();
    if upper.is_empty() {
        upper = trimmed.to_ascii_uppercase();
    }
    if upper.chars().count() > 6 {
        upper = upper.chars().take(6).collect();
    }
    Some((upper, ACCENT_COLOR))
}

pub fn split_email_for_display(email: &str) -> (String, String) {
    let trimmed = email.trim();
    let Some(at) = trimmed.find('@') else {
        return (trimmed.to_string(), String::new());
    };
    if at == 0 || at + 1 >= trimmed.len() {
        return (trimmed.to_string(), String::new());
    }
    let local = &trimmed[..at];
    let host = &trimmed[at + 1..];
    let short_domain = match host.find('.') {
        Some(dot) if dot > 0 => format!("@{}", &host[..dot]),
        _ => format!("@{host}"),
    };
    (local.to_string(), short_domain)
}

fn build_rows(acc: &AccountQuotaState, now_ms: i64, color_levels: bool) -> Vec<QuotaRowData> {
    let mut rows = Vec::with_capacity(2 + acc.extra_windows.len());
    rows.push(to_row("5h", acc.five_hour.as_ref(), now_ms, color_levels));
    rows.push(to_row("Week", acc.weekly.as_ref(), now_ms, color_levels));
    for ex in &acc.extra_windows {
        rows.push(to_row(&ex.label, Some(ex), now_ms, color_levels));
    }
    rows
}

fn external_note_text_and_color(ext: &ExternalProviderSnapshot) -> Option<(String, Rgba)> {
    if ext.is_stale {
        let text = ext
            .status_message
            .clone()
            .unwrap_or_else(|| "Showing cached data (refresh failed)".to_string());
        Some((text, WARN_COLOR))
    } else if !ext.has_quotas() {
        let text = ext.status_message.clone().unwrap_or_else(|| {
            if ext.status == ExternalProviderStatus::Loading {
                "Loading quotas…".to_string()
            } else {
                "Unavailable".to_string()
            }
        });
        let col = if ext.status == ExternalProviderStatus::Error {
            BAD_COLOR
        } else {
            MUTED_COLOR
        };
        Some((text, col))
    } else {
        None
    }
}

pub(crate) fn measure_external_section_height(ext: &ExternalProviderSnapshot, s: f32) -> f32 {
    if !ext.is_visible() {
        return 0.0;
    }
    let has_note = ext.is_stale || !ext.has_quotas();
    let note_h = if has_note { 16.0 * s } else { 0.0 };
    let row_count = if ext.has_quotas() {
        (ext.five_hour.is_some() as usize)
            + (ext.weekly.is_some() as usize)
            + ext.extra_windows.len()
    } else {
        0
    };
    let rows_h = if row_count > 0 {
        4.0 * s + row_count as f32 * (20.0 * s)
    } else {
        0.0
    };
    (PROVIDER_HEADER_HEIGHT_DIP * s + note_h + rows_h).ceil()
}

fn build_external_rows(
    ext: &ExternalProviderSnapshot,
    now_ms: i64,
    color_levels: bool,
) -> Vec<QuotaRowData> {
    let mut rows = Vec::with_capacity(2 + ext.extra_windows.len());
    if let Some(ref w) = ext.five_hour {
        rows.push(to_row("5h", Some(w), now_ms, color_levels));
    }
    if let Some(ref w) = ext.weekly {
        rows.push(to_row("Week", Some(w), now_ms, color_levels));
    }
    for ex in &ext.extra_windows {
        rows.push(to_row(&ex.label, Some(ex), now_ms, color_levels));
    }
    rows
}

fn to_row(
    fallback_label: &str,
    window: Option<&QuotaWindow>,
    now_ms: i64,
    color_levels: bool,
) -> QuotaRowData {
    let Some(w) = window else {
        return QuotaRowData {
            label: fallback_label.to_string(),
            percentage: None,
            bar_color: MUTED_COLOR,
            percent_text: "—".to_string(),
            text_color: MUTED_COLOR,
            countdown: "—".to_string(),
        };
    };

    let pct = w.percentage.clamp(0, 100);
    let bar_color = if !color_levels {
        ACCENT_COLOR
    } else if pct >= 50 {
        GOOD_COLOR
    } else if pct >= 20 {
        WARN_COLOR
    } else {
        BAD_COLOR
    };
    let text_color = if color_levels && pct < 20 {
        BAD_COLOR
    } else {
        TEXT_COLOR
    };

    QuotaRowData {
        label: w.label.clone(),
        percentage: Some(pct),
        bar_color,
        percent_text: format!("{pct}%"),
        text_color,
        countdown: format_compact(parse_reset_time(w.reset_at.as_deref()), now_ms),
    }
}

pub(crate) fn compute_others_viewport_and_section_height(
    row_count: usize,
    expanded: bool,
    s: f32,
) -> (f32, f32, f32) {
    if row_count == 0 {
        return (0.0, 0.0, 0.0);
    }
    let total_others_h = row_count as f32 * (42.0 * s + 2.0 * s);
    let full_viewport_h = total_others_h.min(OTHER_LIST_MAX_H_DIP * s);
    if !expanded {
        (total_others_h, 0.0, (24.0 * s).ceil())
    } else {
        (
            total_others_h,
            full_viewport_h,
            (24.0 * s + 4.0 * s + full_viewport_h).ceil(),
        )
    }
}

fn build_other_row(
    acc: &AccountQuotaState,
    now_ms: i64,
    switching_account_id: Option<&str>,
    color_levels: bool,
) -> OtherAccountRowData {
    let badge = if acc.disabled {
        Some(("OFF".to_string(), BAD_COLOR))
    } else if acc.is_forbidden {
        Some(("403".to_string(), BAD_COLOR))
    } else if acc.is_stale {
        Some(("STALE".to_string(), WARN_COLOR))
    } else {
        acc.subscription_tier.as_deref().and_then(format_tier_badge)
    };

    let health_dot = if acc.disabled || acc.is_forbidden {
        BAD_COLOR
    } else if !color_levels {
        ACCENT_COLOR
    } else {
        let p5 = acc.five_hour.as_ref().map(|w| w.percentage).unwrap_or(100);
        let pw = acc.weekly.as_ref().map(|w| w.percentage).unwrap_or(100);
        let min_p = p5.min(pw);
        if min_p >= 50 {
            GOOD_COLOR
        } else if min_p >= 20 {
            WARN_COLOR
        } else {
            BAD_COLOR
        }
    };

    let is_switching_this = switching_account_id == Some(acc.id.as_str());
    let show_switch = !acc.disabled;
    let can_switch = show_switch && switching_account_id.is_none();
    let (local, _) = split_email_for_display(&acc.email);

    OtherAccountRowData {
        id: acc.id.clone(),
        email_short: if local.is_empty() {
            acc.email.clone()
        } else {
            local
        },
        badge,
        show_switch,
        is_switching_this,
        can_switch,
        five_hour: to_row("5h", acc.five_hour.as_ref(), now_ms, color_levels),
        weekly: to_row("Week", acc.weekly.as_ref(), now_ms, color_levels),
        health_dot,
    }
}

fn provider_icon_color_for_connection(state: ConnectionState) -> Rgba {
    match state {
        ConnectionState::Connected => TEXT_COLOR,
        ConnectionState::Connecting => WARN_COLOR,
        ConnectionState::Disconnected => MUTED_COLOR,
        _ => BAD_COLOR,
    }
}

fn provider_icon_color_for_external(ext: &ExternalProviderSnapshot) -> Rgba {
    match ext.status {
        ExternalProviderStatus::Ready if ext.is_stale => WARN_COLOR,
        ExternalProviderStatus::Ready => TEXT_COLOR,
        ExternalProviderStatus::Loading => WARN_COLOR,
        ExternalProviderStatus::SignedOut
        | ExternalProviderStatus::Unsupported
        | ExternalProviderStatus::Disabled
        | ExternalProviderStatus::NotInstalled => MUTED_COLOR,
        _ => BAD_COLOR,
    }
}

fn antigravity_offline_note_and_color(snapshot: &OverlaySnapshot) -> (String, Rgba) {
    if snapshot.state == ConnectionState::Connected {
        return ("No Antigravity accounts".to_string(), MUTED_COLOR);
    }
    let text = snapshot
        .status_message
        .as_deref()
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .map(str::to_string)
        .unwrap_or_else(|| match snapshot.state {
            ConnectionState::Connecting => "Connecting to Cockpit Tools…".to_string(),
            ConnectionState::Disconnected => "Cockpit Tools is not running".to_string(),
            _ => "Antigravity error".to_string(),
        });
    let col = match snapshot.state {
        ConnectionState::Connecting => WARN_COLOR,
        ConnectionState::Disconnected => MUTED_COLOR,
        _ => BAD_COLOR,
    };
    (text, col)
}

pub(crate) fn measure_antigravity_section_height(
    antigravity_enabled: bool,
    snapshot: &OverlaySnapshot,
    s: f32,
) -> f32 {
    if !antigravity_enabled {
        return 0.0;
    }
    if snapshot.state == ConnectionState::Connected {
        if let Some(ref active) = snapshot.active_account {
            let note_h = if format_account_note(active).is_some() {
                16.0 * s
            } else {
                0.0
            };
            let row_count = 2 + active.extra_windows.len();
            let rows_h = 4.0 * s + row_count as f32 * (20.0 * s);
            return (PROVIDER_HEADER_HEIGHT_DIP * s + note_h + rows_h).ceil();
        }
    }
    (PROVIDER_HEADER_HEIGHT_DIP * s + 16.0 * s).ceil()
}

fn compute_empty_notice(
    antigravity_enabled: bool,
    external_providers: &[ExternalProviderSnapshot],
) -> Option<(String, String)> {
    if antigravity_enabled || external_providers.iter().any(|p| p.is_visible()) {
        None
    } else {
        Some((
            "No quota providers enabled".to_string(),
            "Enable at least one provider in the right-click menu.".to_string(),
        ))
    }
}

fn format_account_note(acc: &AccountQuotaState) -> Option<String> {
    if acc.disabled {
        Some("Account disabled in Cockpit Tools".to_string())
    } else if acc.is_forbidden {
        Some("Quota access restricted (403)".to_string())
    } else if acc.is_stale {
        Some("Showing cached data (refresh failed)".to_string())
    } else {
        None
    }
}

pub fn format_compact_tokens(value: i64) -> String {
    if value <= 0 {
        return "0".to_string();
    }
    if value < 1_000 {
        return value.to_string();
    }
    if value < 1_000_000 {
        return format!("{:.1}K", value as f64 / 1_000.0);
    }
    if value < 1_000_000_000 {
        return format!("{:.2}M", value as f64 / 1_000_000.0);
    }
    format!("{:.2}B", value as f64 / 1_000_000_000.0)
}

pub fn format_local_hms(rfc3339: &str) -> Option<String> {
    let dt = OffsetDateTime::parse(rfc3339.trim(), &Rfc3339).ok()?;
    let utc = dt.to_offset(time::UtcOffset::UTC);
    let utc_st = SYSTEMTIME {
        wYear: utc.year() as u16,
        wMonth: utc.month() as u16,
        wDayOfWeek: 0,
        wDay: utc.day() as u16,
        wHour: utc.hour() as u16,
        wMinute: utc.minute() as u16,
        wSecond: utc.second() as u16,
        wMilliseconds: 0,
    };
    let mut local_st: SYSTEMTIME = unsafe { std::mem::zeroed() };
    let ok = unsafe { SystemTimeToTzSpecificLocalTime(std::ptr::null(), &utc_st, &mut local_st) };
    if ok != 0 {
        Some(format!(
            "{:02}:{:02}:{:02}",
            local_st.wHour, local_st.wMinute, local_st.wSecond
        ))
    } else {
        Some(format!("{:02}:{:02}:{:02}", utc.hour(), utc.minute(), utc.second()))
    }
}

fn compute_window_position(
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
    let card_x = (((a.left + a.right) / 2) - win_w / 2).clamp(min_x, max_x);

    let min_y = wa.top + margin;
    let max_y = (wa.bottom - win_h - margin).max(min_y);
    let mut card_y = a.top - win_h - margin;
    if card_y < min_y {
        card_y = a.bottom + margin;
    }
    card_y = card_y.clamp(min_y, max_y);

    (card_x, card_y)
}

pub(crate) fn monitor_work_area(pt: POINT) -> Option<RECT> {
    let hmon = unsafe { MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST) };
    if hmon.is_null() {
        return None;
    }
    let mut mi: MONITORINFO = unsafe { std::mem::zeroed() };
    mi.cbSize = std::mem::size_of::<MONITORINFO>() as u32;
    if unsafe { GetMonitorInfoW(hmon, &mut mi) } == 0 {
        return None;
    }
    Some(mi.rcWork)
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
    let instance = POPUP_INSTANCES.with(|m| m.borrow().get(&hwnd_val).cloned());

    if let Some(rc) = instance {
        match msg {
            WM_MOUSEACTIVATE => return MA_NOACTIVATE as LRESULT,
            WM_ERASEBKGND => return 1,
            WM_PAINT => {
                let mut ps: PAINTSTRUCT = std::mem::zeroed();
                let hdc = BeginPaint(h, &mut ps);
                if let Ok(mut inner) = rc.try_borrow_mut() {
                    if hwnd_val == inner.hwnd {
                        inner.paint_to_hdc(hdc);
                    }
                }
                EndPaint(h, &ps);
                return 0;
            }
            WM_MOUSEMOVE => {
                let px = (l as usize & 0xFFFF) as i16 as f32;
                let py = ((l as usize >> 16) & 0xFFFF) as i16 as f32;
                if let Ok(mut inner) = rc.try_borrow_mut() {
                    if hwnd_val != inner.hwnd {
                        return 0;
                    }

                    if !inner.hovering_window {
                        inner.hovering_window = true;
                        let mut tme = TRACKMOUSEEVENT {
                            cbSize: std::mem::size_of::<TRACKMOUSEEVENT>() as u32,
                            dwFlags: TME_LEAVE,
                            hwndTrack: h,
                            dwHoverTime: 0,
                        };
                        TrackMouseEvent(&mut tme);
                        PENDING_POPUP_EVENTS.with(|q| q.borrow_mut().push(PopupEvent::HoverChanged(true)));
                    }

                    let hit = inner
                        .hitboxes
                        .iter()
                        .find(|hb| hb.contains(px, py))
                        .cloned();
                    let next_hover = hit.as_ref().filter(|hb| hb.enabled).map(|hb| hb.action.clone());
                    let cursor_id = if next_hover.is_some() {
                        IDC_HAND
                    } else {
                        IDC_ARROW
                    };
                    SetCursor(LoadCursorW(std::ptr::null_mut(), cursor_id));

                    if inner.hovered_action != next_hover {
                        inner.hovered_action = next_hover;
                        inner.render();
                    }
                }
            }
            WM_MOUSELEAVE => {
                if let Ok(mut inner) = rc.try_borrow_mut() {
                    if hwnd_val != inner.hwnd {
                        return 0;
                    }
                    inner.hovering_window = false;
                    if inner.hovered_action.is_some() {
                        inner.hovered_action = None;
                        inner.render();
                    }
                    PENDING_POPUP_EVENTS.with(|q| q.borrow_mut().push(PopupEvent::HoverChanged(false)));
                }
            }
            WM_TIMER => {
                if w == TIMER_EXPAND_GRACE || w == TIMER_CONFIRM_EXPIRE {
                    KillTimer(h, w);
                    if let Ok(mut inner) = rc.try_borrow_mut() {
                        if (hwnd_val == inner.hwnd || hwnd_val == inner.standby_hwnd)
                            && inner.expire_timers_at(Instant::now())
                            && inner.visible
                        {
                            inner.render();
                            inner.sync_timers();
                        }
                    }
                    return 0;
                }
            }
            WM_LBUTTONUP => {
                let px = (l as usize & 0xFFFF) as i16 as f32;
                let py = ((l as usize >> 16) & 0xFFFF) as i16 as f32;
                let action = rc.try_borrow().ok().and_then(|inner| {
                    if hwnd_val != inner.hwnd {
                        return None;
                    }
                    inner
                        .hitboxes
                        .iter()
                        .find(|hb| hb.enabled && hb.contains(px, py))
                        .map(|hb| hb.action.clone())
                });
                match action {
                    Some(HitAction::ToggleOthers) => {
                        let expanded_opt = if let Ok(mut inner) = rc.try_borrow_mut() {
                            let expanded = inner.toggle_others_at(Instant::now());
                            inner.render();
                            inner.sync_timers();
                            Some(expanded)
                        } else {
                            None
                        };
                        if let Some(expanded) = expanded_opt {
                            PENDING_POPUP_EVENTS.with(|q| {
                                q.borrow_mut().push(PopupEvent::OthersExpandedChanged(expanded))
                            });
                        }
                    }
                    Some(HitAction::Refresh) => {
                        if let Ok(mut inner) = rc.try_borrow_mut() {
                            if inner.cancel_confirm() {
                                inner.render();
                                inner.sync_timers();
                            }
                        }
                        PENDING_POPUP_EVENTS.with(|q| q.borrow_mut().push(PopupEvent::Refresh));
                    }
                    Some(HitAction::ArmSwitch(id)) => {
                        if let Ok(mut inner) = rc.try_borrow_mut() {
                            if inner.arm_switch_at(&id, Instant::now()) {
                                inner.render();
                                inner.sync_timers();
                            }
                        }
                    }
                    Some(HitAction::ConfirmSwitch(id)) => {
                        let confirmed = if let Ok(mut inner) = rc.try_borrow_mut() {
                            let res = inner.confirm_switch(&id);
                            if res.is_some() {
                                inner.render();
                                inner.sync_timers();
                            }
                            res
                        } else {
                            None
                        };
                        if let Some(acc_id) = confirmed {
                            PENDING_POPUP_EVENTS
                                .with(|q| q.borrow_mut().push(PopupEvent::SwitchAccount(acc_id)));
                        }
                    }
                    Some(HitAction::CancelSwitch) | None => {
                        if let Ok(mut inner) = rc.try_borrow_mut() {
                            if inner.cancel_confirm() {
                                inner.render();
                                inner.sync_timers();
                            }
                        }
                    }
                }
                return 0;
            }
            WM_MOUSEWHEEL => {
                let delta = ((w >> 16) as i16) as f32 / 120.0;
                if let Ok(mut inner) = rc.try_borrow_mut() {
                    if hwnd_val != inner.hwnd {
                        return 0;
                    }
                    if inner.others_expanded && inner.max_scroll > 0.0 {
                        let s = inner.scale() as f32;
                        let next = (inner.scroll_offset - delta * 36.0 * s).clamp(0.0, inner.max_scroll);
                        if (next - inner.scroll_offset).abs() > 0.5 {
                            inner.scroll_offset = next;
                            inner.hovered_action = None;
                            inner.render();
                        }
                    }
                }
                return 0;
            }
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

    #[test]
    fn formats_compact_tokens_and_local_hms() {
        assert_eq!(format_compact_tokens(0), "0");
        assert_eq!(format_compact_tokens(850), "850");
        assert_eq!(format_compact_tokens(12_500), "12.5K");
        assert_eq!(format_compact_tokens(1_250_000), "1.25M");
        assert_eq!(format_compact_tokens(2_500_000_000), "2.50B");

        let hms = format_local_hms("2026-12-08T12:34:56Z").unwrap();
        assert_eq!(hms.len(), 8);
        assert_eq!(&hms[2..3], ":");
        assert_eq!(&hms[5..6], ":");
    }

    #[test]
    fn formats_tier_badges_and_splits_emails() {
        let (lbl, col) = format_tier_badge("g1-ultra-tier").unwrap();
        assert_eq!(lbl, "ULTRA");
        assert_eq!(col, WARN_COLOR);

        let (lbl, col) = format_tier_badge("g1-pro-tier").unwrap();
        assert_eq!(lbl, "PRO");
        assert_eq!(col, PRO_DOT_COLOR);

        let (lbl, col) = format_tier_badge("free").unwrap();
        assert_eq!(lbl, "FREE");
        assert_eq!(col, FREE_DOT_COLOR);

        let (lbl, col) = format_tier_badge("plus").unwrap();
        assert_eq!(lbl, "PLUS");
        assert_eq!(col, PLUS_DOT_COLOR);

        let (lbl, col) = format_tier_badge("max").unwrap();
        assert_eq!(lbl, "MAX");
        assert_eq!(col, MAX_DOT_COLOR);

        let (lbl, col) = format_tier_badge("promax").unwrap();
        assert_eq!(lbl, "MAX");
        assert_eq!(col, MAX_DOT_COLOR);

        let (lbl, col) = format_tier_badge("team").unwrap();
        assert_eq!(lbl, "TEAM");
        assert_eq!(col, SKY_COLOR);

        let (lbl, _) = format_tier_badge("g1-enterprise-tier").unwrap();
        assert_eq!(lbl, "ENTERP");
        assert!(format_tier_badge("   ").is_none());

        assert_eq!(
            split_email_for_display("bellarichards625183@gmail.com"),
            ("bellarichards625183".to_string(), "@gmail".to_string())
        );
        assert_eq!(
            split_email_for_display("user@corp.io"),
            ("user".to_string(), "@corp".to_string())
        );
        assert_eq!(
            split_email_for_display("plain"),
            ("plain".to_string(), String::new())
        );
    }

    #[test]
    fn positions_popup_above_or_below_within_bounds() {
        let anchor = AnchorRect {
            left: 1400,
            top: 1030,
            right: 1580,
            bottom: 1078,
            scale: 1.0,
        };
        let (x, y) = compute_window_position(Some(&anchor), 1.0, 296, 170);
        assert!(x >= 0);
        assert!(y < 1030);
    }

    #[test]
    fn measures_external_provider_section_heights() {
        let hidden = ExternalProviderSnapshot::empty(
            ProviderKind::Codex,
            ExternalProviderStatus::NotInstalled,
            None,
        );
        assert_eq!(measure_external_section_height(&hidden, 1.0), 0.0);

        let loading = ExternalProviderSnapshot::empty(
            ProviderKind::Claude,
            ExternalProviderStatus::Loading,
            Some("Checking Claude quotas…".into()),
        );
        assert_eq!(measure_external_section_height(&loading, 1.0), 36.0);

        let mut ready = ExternalProviderSnapshot::empty(
            ProviderKind::Codex,
            ExternalProviderStatus::Ready,
            None,
        );
        ready.five_hour = Some(QuotaWindow {
            id: "codex-5h".into(),
            label: "5h".into(),
            percentage: 100,
            reset_at: None,
            is_exhausted: false,
        });
        ready.weekly = Some(QuotaWindow {
            id: "codex-weekly".into(),
            label: "Week".into(),
            percentage: 74,
            reset_at: None,
            is_exhausted: false,
        });
        assert_eq!(measure_external_section_height(&ready, 1.0), 64.0);

        ready.is_stale = true;
        ready.status_message = Some("Timeout".into());
        assert_eq!(measure_external_section_height(&ready, 1.0), 80.0);
    }

    #[test]
    fn measures_antigravity_section_and_unified_status_helpers() {
        let mut snap = OverlaySnapshot {
            state: ConnectionState::Disconnected,
            server_version: None,
            status_message: None,
            last_synced_at: None,
            active_account: None,
            other_accounts: Vec::new(),
        };

        assert_eq!(measure_antigravity_section_height(false, &snap, 1.0), 0.0);
        assert_eq!(measure_antigravity_section_height(true, &snap, 1.0), 36.0);
        assert_eq!(
            antigravity_offline_note_and_color(&snap),
            ("Cockpit Tools is not running".to_string(), MUTED_COLOR)
        );
        assert_eq!(
            provider_icon_color_for_connection(ConnectionState::Disconnected),
            MUTED_COLOR
        );

        snap.state = ConnectionState::Connecting;
        assert_eq!(
            antigravity_offline_note_and_color(&snap),
            ("Connecting to Cockpit Tools…".to_string(), WARN_COLOR)
        );
        assert_eq!(
            provider_icon_color_for_connection(ConnectionState::Connecting),
            WARN_COLOR
        );

        snap.state = ConnectionState::Error;
        snap.status_message = Some("WS failed".into());
        assert_eq!(
            antigravity_offline_note_and_color(&snap),
            ("WS failed".to_string(), BAD_COLOR)
        );
        assert_eq!(
            provider_icon_color_for_connection(ConnectionState::Error),
            BAD_COLOR
        );

        snap.state = ConnectionState::Connected;
        snap.status_message = None;
        assert_eq!(measure_antigravity_section_height(true, &snap, 1.0), 36.0);
        assert_eq!(
            antigravity_offline_note_and_color(&snap),
            ("No Antigravity accounts".to_string(), MUTED_COLOR)
        );
        assert_eq!(
            provider_icon_color_for_connection(ConnectionState::Connected),
            TEXT_COLOR
        );

        snap.active_account = Some(AccountQuotaState {
            id: "a1".into(),
            email: "user@gmail.com".into(),
            name: None,
            is_current: true,
            disabled: false,
            subscription_tier: Some("ULTRA".into()),
            quota_status: "ok".into(),
            updated_at: None,
            is_stale: false,
            is_forbidden: false,
            five_hour: None,
            weekly: None,
            extra_windows: Vec::new(),
        });
        assert_eq!(measure_antigravity_section_height(true, &snap, 1.0), 64.0);

        snap.active_account.as_mut().unwrap().is_stale = true;
        assert_eq!(measure_antigravity_section_height(true, &snap, 1.0), 80.0);

        // Empty notice appears only when both Antigravity and all external providers are off/hidden.
        let hidden_codex = ExternalProviderSnapshot::empty(
            ProviderKind::Codex,
            ExternalProviderStatus::Disabled,
            None,
        );
        let ready_codex = ExternalProviderSnapshot::empty(
            ProviderKind::Codex,
            ExternalProviderStatus::Ready,
            None,
        );
        let mut stale_codex = ready_codex.clone();
        stale_codex.is_stale = true;
        let loading_claude = ExternalProviderSnapshot::empty(
            ProviderKind::Claude,
            ExternalProviderStatus::Loading,
            None,
        );
        let signed_out_codex = ExternalProviderSnapshot::empty(
            ProviderKind::Codex,
            ExternalProviderStatus::SignedOut,
            None,
        );
        let err_claude = ExternalProviderSnapshot::empty(
            ProviderKind::Claude,
            ExternalProviderStatus::Error,
            Some("err".into()),
        );

        assert!(compute_empty_notice(true, &[hidden_codex.clone()]).is_none());
        assert!(compute_empty_notice(false, &[ready_codex.clone()]).is_none());
        let notice = compute_empty_notice(false, &[hidden_codex]).unwrap();
        assert_eq!(notice.0, "No quota providers enabled");

        assert_eq!(provider_icon_color_for_external(&ready_codex), TEXT_COLOR);
        assert_eq!(provider_icon_color_for_external(&stale_codex), WARN_COLOR);
        assert_eq!(provider_icon_color_for_external(&loading_claude), WARN_COLOR);
        assert_eq!(provider_icon_color_for_external(&signed_out_codex), MUTED_COLOR);
        assert_eq!(provider_icon_color_for_external(&err_claude), BAD_COLOR);
    }

    #[test]
    fn builds_read_only_other_account_rows_and_computes_others_section_height() {
        assert_eq!(compute_others_viewport_and_section_height(0, false, 1.0), (0.0, 0.0, 0.0));
        assert_eq!(compute_others_viewport_and_section_height(0, true, 1.0), (0.0, 0.0, 0.0));
        assert_eq!(compute_others_viewport_and_section_height(2, false, 1.0), (88.0, 0.0, 24.0));
        assert_eq!(compute_others_viewport_and_section_height(2, true, 1.0), (88.0, 88.0, 116.0));
        // 8 rows * 44 DIP = 352 DIP, clamped to OTHER_LIST_MAX_H_DIP (240 DIP)
        assert_eq!(
            compute_others_viewport_and_section_height(8, true, 1.0),
            (352.0, OTHER_LIST_MAX_H_DIP, 24.0 + 4.0 + OTHER_LIST_MAX_H_DIP)
        );

        let acc = AccountQuotaState {
            id: "acc-2".into(),
            email: "second.user@example.com".into(),
            name: None,
            is_current: false,
            disabled: false,
            subscription_tier: Some("g1-pro-tier".into()),
            quota_status: "ok".into(),
            updated_at: None,
            is_stale: false,
            is_forbidden: false,
            five_hour: Some(QuotaWindow {
                id: "5h".into(),
                label: "5h".into(),
                percentage: 82,
                reset_at: None,
                is_exhausted: false,
            }),
            weekly: Some(QuotaWindow {
                id: "week".into(),
                label: "Week".into(),
                percentage: 40,
                reset_at: None,
                is_exhausted: false,
            }),
            extra_windows: Vec::new(),
        };
        let row = build_other_row(&acc, 0, None, true);
        assert_eq!(row.id, "acc-2");
        assert_eq!(row.email_short, "second.user");
        assert_eq!(row.badge, Some(("PRO".to_string(), PRO_DOT_COLOR)));
        assert!(row.show_switch);
        assert!(row.can_switch);
        assert!(!row.is_switching_this);
        assert_eq!(row.five_hour.percent_text, "82%");
        assert_eq!(row.weekly.percent_text, "40%");
        assert_eq!(row.health_dot, WARN_COLOR);

        let switching_row = build_other_row(&acc, 0, Some("acc-2"), true);
        assert!(switching_row.show_switch);
        assert!(!switching_row.can_switch);
        assert!(switching_row.is_switching_this);

        let mut disabled_acc = acc.clone();
        disabled_acc.disabled = true;
        let disabled_row = build_other_row(&disabled_acc, 0, None, true);
        assert!(!disabled_row.show_switch);
        assert!(!disabled_row.can_switch);
        assert!(!disabled_row.is_switching_this);
    }

    #[test]
    fn two_step_switch_enforces_expand_grace_confirm_and_timeout() {
        let renderer = Rc::new(RefCell::new(D2dRenderer::new().expect("D2dRenderer::new")));
        let popup = QuotaPopup::new(renderer);
        let mut inner = popup.inner.borrow_mut();
        inner.snapshot = OverlaySnapshot {
            state: ConnectionState::Connected,
            server_version: Some("1.0.0".into()),
            status_message: None,
            last_synced_at: None,
            active_account: Some(AccountQuotaState {
                id: "acc-1".into(),
                email: "active@example.com".into(),
                name: None,
                is_current: true,
                disabled: false,
                subscription_tier: None,
                quota_status: "ok".into(),
                updated_at: None,
                is_stale: false,
                is_forbidden: false,
                five_hour: None,
                weekly: None,
                extra_windows: Vec::new(),
            }),
            other_accounts: vec![
                AccountQuotaState {
                    id: "acc-2".into(),
                    email: "two@example.com".into(),
                    name: None,
                    is_current: false,
                    disabled: false,
                    subscription_tier: None,
                    quota_status: "ok".into(),
                    updated_at: None,
                    is_stale: false,
                    is_forbidden: false,
                    five_hour: None,
                    weekly: None,
                    extra_windows: Vec::new(),
                },
                AccountQuotaState {
                    id: "acc-off".into(),
                    email: "off@example.com".into(),
                    name: None,
                    is_current: false,
                    disabled: true,
                    subscription_tier: None,
                    quota_status: "ok".into(),
                    updated_at: None,
                    is_stale: false,
                    is_forbidden: false,
                    five_hour: None,
                    weekly: None,
                    extra_windows: Vec::new(),
                },
            ],
        };

        let t0 = Instant::now();
        assert!(inner.toggle_others_at(t0));
        assert!(inner.is_in_expand_grace(t0 + Duration::from_millis(100)));
        assert!(!inner.arm_switch_at("acc-2", t0 + Duration::from_millis(100)));
        assert_eq!(inner.confirm_switch_account_id, None);

        let t_after_grace = t0 + Duration::from_millis(EXPAND_GRACE_MS + 10);
        assert!(inner.expire_timers_at(t_after_grace));
        assert!(!inner.is_in_expand_grace(t_after_grace));
        assert!(!inner.arm_switch_at("acc-off", t_after_grace));

        // First step arms confirmation; wrong id cannot confirm; matching id confirms.
        assert!(inner.arm_switch_at("acc-2", t_after_grace));
        assert_eq!(inner.confirm_switch_account_id.as_deref(), Some("acc-2"));
        assert_eq!(inner.confirm_switch("acc-other"), None);
        assert_eq!(inner.confirm_switch("acc-2").as_deref(), Some("acc-2"));
        assert_eq!(inner.confirm_switch_account_id, None);

        // Confirmation auto-expires after CONFIRM_TIMEOUT_MS.
        assert!(inner.arm_switch_at("acc-2", t_after_grace));
        let t_expired = t_after_grace + Duration::from_millis(CONFIRM_TIMEOUT_MS + 10);
        assert!(inner.expire_timers_at(t_expired));
        assert_eq!(inner.confirm_switch_account_id, None);

        // Collapsing resets confirmation and grace state.
        assert!(inner.arm_switch_at("acc-2", t_expired));
        assert!(!inner.toggle_others_at(t_expired));
        assert_eq!(inner.confirm_switch_account_id, None);
        assert_eq!(inner.expand_grace_until, None);
    }

    #[test]
    fn hide_preserves_others_expanded_and_clears_transient_switch_state() {
        let renderer = Rc::new(RefCell::new(D2dRenderer::new().expect("D2dRenderer::new")));
        let popup = QuotaPopup::new(renderer);
        popup.set_others_expanded(true);
        {
            let mut inner = popup.inner.borrow_mut();
            inner.confirm_switch_account_id = Some("acc-2".into());
            inner.confirm_deadline = Some(Instant::now() + Duration::from_secs(3));
            inner.expand_grace_until = Some(Instant::now() + Duration::from_millis(200));
            inner.scroll_offset = 42.0;
        }

        popup.hide();
        let inner = popup.inner.borrow();
        assert!(inner.others_expanded);
        assert_eq!(inner.confirm_switch_account_id, None);
        assert_eq!(inner.confirm_deadline, None);
        assert_eq!(inner.expand_grace_until, None);
        assert_eq!(inner.scroll_offset, 0.0);
    }

    #[test]
    fn chooses_popup_present_strategy_for_first_show_resize_and_in_place() {
        assert_eq!(
            choose_present_strategy(false, true, true),
            PresentStrategy::FirstShowCloaked
        );
        assert_eq!(
            choose_present_strategy(false, false, false),
            PresentStrategy::FirstShowCloaked
        );
        assert_eq!(
            choose_present_strategy(true, true, true),
            PresentStrategy::DoubleBufferSwap
        );
        assert_eq!(
            choose_present_strategy(true, true, false),
            PresentStrategy::InPlace
        );
        assert_eq!(
            choose_present_strategy(true, false, true),
            PresentStrategy::InPlace
        );
    }

    #[test]
    fn status_banner_wraps_long_error_text_and_caps_height() {
        let mut renderer = D2dRenderer::new().expect("D2dRenderer::new");
        let banner_w = CARD_WIDTH_DIP - 28.0;

        let (_, short_h) = renderer.measure_text(None, false, 11.0, "Switching account…", Some(banner_w));
        let short_banner_h = compute_status_banner_height(short_h, 1.0);
        assert!(short_banner_h >= 16.0);

        let long_err = "Укажите путь к клиенту в Cockpit Tools и повторите переключение";
        let (_, long_h) = renderer.measure_text(None, false, 11.0, long_err, Some(banner_w));
        let long_banner_h = compute_status_banner_height(long_h, 1.0);
        assert!(
            long_banner_h > short_banner_h,
            "Expected wrapped multi-line height ({long_banner_h}) > single-line ({short_banner_h})"
        );

        let huge_text = "Укажите путь к клиенту в Cockpit Tools и повторите переключение. ".repeat(10);
        let (_, huge_h) = renderer.measure_text(None, false, 11.0, &huge_text, Some(banner_w));
        assert_eq!(compute_status_banner_height(huge_h, 1.0), 54.0);
    }
}
