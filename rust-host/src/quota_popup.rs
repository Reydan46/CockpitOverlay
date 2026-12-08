use std::cell::RefCell;
use std::collections::HashMap;
use std::ffi::c_void;
use std::rc::Rc;
use std::sync::atomic::{AtomicBool, Ordering};
use std::time::Instant;
use time::format_description::well_known::Rfc3339;
use time::OffsetDateTime;
use windows_sys::Win32::Foundation::{HWND, LPARAM, LRESULT, POINT, RECT, SYSTEMTIME, WPARAM};
use windows_sys::Win32::Graphics::Gdi::{
    BeginPaint, EndPaint, GetDC, GetMonitorInfoW, MonitorFromPoint, ReleaseDC, ValidateRect,
    MONITORINFO, MONITOR_DEFAULTTONEAREST, PAINTSTRUCT,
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
    HWND_TOPMOST, IDC_ARROW, IDC_HAND, MA_NOACTIVATE, SWP_NOACTIVATE, SW_HIDE, SW_SHOWNA,
    WM_ERASEBKGND, WM_LBUTTONUP, WM_MOUSEACTIVATE, WM_MOUSEMOVE, WM_MOUSEWHEEL, WM_PAINT,
    WM_TIMER, WNDCLASSEXW, WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW, WS_EX_TOPMOST, WS_POPUP,
};

use crate::config::{DEFAULT_POPUP_OPACITY, POPUP_BLUR_ACRYLIC, POPUP_BLUR_OFF, POPUP_BLUR_SIMPLE};
use crate::d2d_renderer::{D2dRenderer, DrawCtx, Rgba};
use crate::ipc::{
    AccountQuotaState, ActiveSessionContext, AnchorRect, ConnectionState, ExternalProviderSnapshot,
    ExternalProviderStatus, OverlaySnapshot, QuotaWindow, SessionSurfaceKind,
};
use crate::reset_time::{format_compact, now_utc_ms, parse_reset_time};

const CLASS_NAME: &str = "CockpitOverlayQuotaPopup";
static CLASS_REGISTERED: AtomicBool = AtomicBool::new(false);

const ANIM_TIMER_ID: usize = 1;
const ANIM_DURATION_SECS: f32 = 0.22;

const CARD_WIDTH_DIP: f32 = 296.0;
const OTHER_LIST_MAX_H_DIP: f32 = 240.0;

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
const SWITCH_TEXT_COLOR: Rgba = Rgba::rgb(0xC2, 0xD0, 0xFF);
const SWITCH_BG_IDLE: Rgba = Rgba::rgba(0x26, 0x6E, 0x8B, 0xFF);
const SWITCH_BG_HOVER: Rgba = Rgba::rgba(0x55, 0x6E, 0x8B, 0xFF);
const SWITCH_BORDER_IDLE: Rgba = Rgba::rgba(0x22, 0x6E, 0x8B, 0xFF);
const SWITCH_BORDER_HOVER: Rgba = Rgba::rgba(0x90, 0x6E, 0x8B, 0xFF);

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

fn apply_popup_backdrop(hwnd: HWND, blur_mode: &str, opacity_pct: i32) -> bool {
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
    HoverChanged(bool),
}

#[derive(Debug, Clone, PartialEq, Eq)]
enum HitAction {
    Refresh,
    ToggleOthers,
    SwitchAccount(String),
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

struct QuotaRowData {
    label: String,
    percentage: Option<i32>,
    bar_color: Rgba,
    percent_text: String,
    text_color: Rgba,
    countdown: String,
}

struct OtherAccountRowData {
    id: String,
    email_short: String,
    badge: Option<(String, Rgba)>,
    show_switch: bool,
    can_switch: bool,
    switch_text: String,
    five_hour: QuotaRowData,
    weekly: QuotaRowData,
    health_dot: Rgba,
}

struct PopupInner {
    renderer: Rc<RefCell<D2dRenderer>>,
    hwnd: isize,
    acrylic_enabled: bool,
    blur_mode: String,
    opacity_pct: i32,
    visible: bool,
    hovering_window: bool,
    hovered_action: Option<HitAction>,
    hitboxes: Vec<Hitbox>,
    scroll_offset: f32,
    max_scroll: f32,
    last_w: i32,
    last_h: i32,
    others_expanded: bool,
    others_anim_progress: f32,
    others_anim_start: Option<Instant>,
    others_anim_from: f32,
    others_anim_to: f32,
    last_anchor: Option<AnchorRect>,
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
            acrylic_enabled: false,
            blur_mode: POPUP_BLUR_ACRYLIC.to_string(),
            opacity_pct: DEFAULT_POPUP_OPACITY,
            visible: false,
            hovering_window: false,
            hovered_action: None,
            hitboxes: Vec::new(),
            scroll_offset: 0.0,
            max_scroll: 0.0,
            last_w: 0,
            last_h: 0,
            others_expanded: false,
            others_anim_progress: 0.0,
            others_anim_start: None,
            others_anim_from: 0.0,
            others_anim_to: 0.0,
            last_anchor: None,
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
        let (hwnd, changed, is_vis) = {
            let mut inner = self.inner.borrow_mut();
            let diff = inner.blur_mode != norm_mode || inner.opacity_pct != norm_opacity;
            inner.blur_mode = norm_mode;
            inner.opacity_pct = norm_opacity;
            (inner.hwnd, diff, inner.visible)
        };
        if changed && hwnd != 0 {
            let ok = apply_popup_backdrop(
                hwnd as _,
                &self.inner.borrow().blur_mode,
                self.inner.borrow().opacity_pct,
            );
            self.inner.borrow_mut().acrylic_enabled = ok;
            if is_vis {
                self.inner.borrow_mut().render(true);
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

    #[allow(clippy::too_many_arguments)]
    pub fn show(
        &self,
        anchor: AnchorRect,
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
        let hwnd = {
            let mut inner = self.inner.borrow_mut();
            inner.last_anchor = Some(anchor);
            inner.snapshot = snapshot;
            inner.external_providers = external_providers;
            inner.is_refreshing = is_refreshing;
            inner.switching_account_id = switching_account_id;
            inner.last_error = last_error;
            inner.color_levels = color_levels;
            inner.session_context = session_context;
            inner.show_context_bar = show_context_bar;
            inner.visible = true;
            inner.render(false);
            inner.hwnd
        };
        if hwnd != 0 {
            unsafe {
                ShowWindow(hwnd as _, SW_SHOWNA);
            }
            self.inner.borrow_mut().render(true);
        }
    }

    #[allow(clippy::too_many_arguments)]
    pub fn update_if_visible(
        &self,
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
        inner.snapshot = snapshot;
        inner.external_providers = external_providers;
        inner.is_refreshing = is_refreshing;
        inner.switching_account_id = switching_account_id;
        inner.last_error = last_error;
        inner.color_levels = color_levels;
        inner.session_context = session_context;
        inner.show_context_bar = show_context_bar;
        if inner.snapshot.other_accounts.is_empty() && inner.others_expanded {
            inner.others_expanded = false;
            inner.others_anim_progress = 0.0;
            inner.others_anim_start = None;
        }
        inner.render(true);
    }

    pub fn hide(&self) {
        let hwnd = {
            let mut inner = self.inner.borrow_mut();
            inner.visible = false;
            inner.hovering_window = false;
            inner.hovered_action = None;
            inner.others_expanded = false;
            inner.others_anim_progress = 0.0;
            inner.others_anim_start = None;
            inner.scroll_offset = 0.0;
            inner.hwnd
        };
        if hwnd != 0 {
            unsafe {
                KillTimer(hwnd as _, ANIM_TIMER_ID);
                ShowWindow(hwnd as _, SW_HIDE);
            }
        }
    }
}

impl Drop for QuotaPopup {
    fn drop(&mut self) {
        let hwnd = {
            let mut inner = self.inner.borrow_mut();
            let h = inner.hwnd;
            inner.hwnd = 0;
            h
        };
        if hwnd != 0 {
            POPUP_INSTANCES.with(|m| m.borrow_mut().remove(&hwnd));
            unsafe {
                KillTimer(hwnd as _, ANIM_TIMER_ID);
                DestroyWindow(hwnd as _);
            }
        }
    }
}

fn ensure_window_created(inner_rc: &Rc<RefCell<PopupInner>>) {
    if inner_rc.borrow().hwnd != 0 {
        return;
    }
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
        let (mode, opacity) = {
            let inner = inner_rc.borrow();
            (inner.blur_mode.clone(), inner.opacity_pct)
        };
        let acrylic = apply_popup_backdrop(hwnd as _, &mode, opacity);
        {
            let mut inner = inner_rc.borrow_mut();
            inner.hwnd = hwnd;
            inner.acrylic_enabled = acrylic;
        }
        POPUP_INSTANCES.with(|m| m.borrow_mut().insert(hwnd, Rc::clone(inner_rc)));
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

    fn toggle_others(&mut self) {
        if self.hwnd == 0 {
            return;
        }
        self.others_expanded = !self.others_expanded;
        self.others_anim_from = self.others_anim_progress;
        self.others_anim_to = if self.others_expanded { 1.0 } else { 0.0 };
        self.others_anim_start = Some(Instant::now());
        unsafe {
            SetTimer(self.hwnd as _, ANIM_TIMER_ID, 16, None);
        }
    }

    fn render(&mut self, paint_now: bool) {
        if self.hwnd == 0 {
            return;
        }

        let s = self.scale() as f32;
        let card_w = (CARD_WIDTH_DIP * s).round();
        let inner_pad_x = 12.0 * s;
        let inner_pad_y = 10.0 * s;
        let content_w = card_w - inner_pad_x * 2.0;
        let now_ms = now_utc_ms();

        // Measure layout height first
        let empty_box_h = if self.snapshot.state != ConnectionState::Connected
            || self.snapshot.active_account.is_none()
        {
            let (title, body) = if self.snapshot.state == ConnectionState::Connected {
                (
                    "No Antigravity accounts".to_string(),
                    "Add an account in Cockpit Tools to see quotas here.".to_string(),
                )
            } else {
                (
                    self.snapshot
                        .status_message
                        .clone()
                        .unwrap_or_else(|| "Cockpit Tools is not running".to_string()),
                    "Start Cockpit Tools and ensure its local WebSocket server is enabled."
                        .to_string(),
                )
            };
            let text_w = (content_w - 20.0 * s).max(40.0);
            let mut r = self.renderer.borrow_mut();
            let (_, th) = r.measure_text(None, true, 12.0 * s, &title, Some(text_w));
            let (_, bh) = r.measure_text(None, false, 11.0 * s, &body, Some(text_w));
            (16.0 * s + th + 3.0 * s + bh).ceil()
        } else {
            0.0
        };

        let active_rows = self
            .snapshot
            .active_account
            .as_ref()
            .map(|a| build_rows(a, now_ms, self.color_levels))
            .unwrap_or_default();
        let active_note = self
            .snapshot
            .active_account
            .as_ref()
            .and_then(format_account_note);

        let active_section_h = if self.snapshot.state == ConnectionState::Connected
            && self.snapshot.active_account.is_some()
        {
            let note_h = if active_note.is_some() { 16.0 * s } else { 0.0 };
            let rows_h = active_rows.len() as f32 * (20.0 * s);
            (18.0 * s + note_h + 4.0 * s + rows_h).ceil()
        } else {
            0.0
        };

        let show_ctx = self.show_context_bar
            && self
                .session_context
                .as_ref()
                .map(|c| c.context_tokens > 0)
                .unwrap_or(false);
        let ctx_section_h = if show_ctx { (44.0 * s).ceil() } else { 0.0 };

        let other_rows: Vec<OtherAccountRowData> = if self.snapshot.state
            == ConnectionState::Connected
            && self.snapshot.active_account.is_some()
        {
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
        let total_others_h: f32 = if other_rows.is_empty() {
            0.0
        } else {
            other_rows.len() as f32 * (row_h + row_gap)
        };
        let max_list_h = OTHER_LIST_MAX_H_DIP * s;
        let full_viewport_h = total_others_h.min(max_list_h);
        self.max_scroll = (total_others_h - full_viewport_h).max(0.0);
        self.scroll_offset = self.scroll_offset.clamp(0.0, self.max_scroll);

        let anim_t = self.others_anim_progress.clamp(0.0, 1.0);
        let animated_list_h = (full_viewport_h * anim_t).round();

        let others_section_h = if other_rows.is_empty() {
            0.0
        } else {
            let list_pad = if animated_list_h > 0.5 { 4.0 * s } else { 0.0 };
            (24.0 * s + list_pad + animated_list_h).ceil()
        };

        let status_banner = if let Some(ref err) = self.last_error {
            Some((err.clone(), BAD_COLOR))
        } else if self.switching_account_id.is_some() {
            Some(("Switching account…".to_string(), MUTED_COLOR))
        } else {
            None
        };
        let status_h = if status_banner.is_some() { 18.0 * s } else { 0.0 };

        let header_h = 28.0 * s;
        let mut total_content_h = header_h;
        if empty_box_h > 0.0 {
            total_content_h += 8.0 * s + empty_box_h;
        }
        if active_section_h > 0.0 {
            total_content_h += 9.0 * s + active_section_h;
        }
        if ctx_section_h > 0.0 {
            total_content_h += 9.0 * s + 8.0 * s + ctx_section_h;
        }
        if others_section_h > 0.0 {
            total_content_h += 9.0 * s + 7.0 * s + others_section_h;
        }
        let ext_sections_h: f32 = self
            .external_providers
            .iter()
            .filter(|ext| ext.is_visible())
            .map(|ext| 9.0 * s + 8.0 * s + measure_external_section_height(ext, s))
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
        self.last_w = win_w;
        self.last_h = win_h;

        unsafe {
            SetWindowPos(
                self.hwnd as _,
                HWND_TOPMOST,
                win_x,
                win_y,
                win_w,
                win_h,
                SWP_NOACTIVATE,
            );
        }

        if paint_now {
            let hdc = unsafe { GetDC(self.hwnd as _) };
            if !hdc.is_null() {
                self.paint_to_hdc(hdc);
                unsafe {
                    ReleaseDC(self.hwnd as _, hdc);
                    ValidateRect(self.hwnd as _, std::ptr::null());
                }
            }
        }
    }

    fn paint_to_hdc(&mut self, target_hdc: windows_sys::Win32::Graphics::Gdi::HDC) {
        if self.hwnd == 0 || self.last_w <= 0 || self.last_h <= 0 || target_hdc.is_null() {
            return;
        }

        let s = self.scale() as f32;
        let card_w = self.last_w as f32;
        let card_h = self.last_h as f32;
        let inner_pad_x = 12.0 * s;
        let inner_pad_y = 10.0 * s;
        let content_w = card_w - inner_pad_x * 2.0;
        let now_ms = now_utc_ms();

        let (empty_title, empty_body, empty_box_h) = if self.snapshot.state
            != ConnectionState::Connected
            || self.snapshot.active_account.is_none()
        {
            let (title, body) = if self.snapshot.state == ConnectionState::Connected {
                (
                    "No Antigravity accounts".to_string(),
                    "Add an account in Cockpit Tools to see quotas here.".to_string(),
                )
            } else {
                (
                    self.snapshot
                        .status_message
                        .clone()
                        .unwrap_or_else(|| "Cockpit Tools is not running".to_string()),
                    "Start Cockpit Tools and ensure its local WebSocket server is enabled."
                        .to_string(),
                )
            };
            let text_w = (content_w - 20.0 * s).max(40.0);
            let mut r = self.renderer.borrow_mut();
            let (_, th) = r.measure_text(None, true, 12.0 * s, &title, Some(text_w));
            let (_, bh) = r.measure_text(None, false, 11.0 * s, &body, Some(text_w));
            (Some(title), Some(body), (16.0 * s + th + 3.0 * s + bh).ceil())
        } else {
            (None, None, 0.0)
        };

        let active_rows = self
            .snapshot
            .active_account
            .as_ref()
            .map(|a| build_rows(a, now_ms, self.color_levels))
            .unwrap_or_default();
        let active_note = self
            .snapshot
            .active_account
            .as_ref()
            .and_then(format_account_note);

        let show_ctx = self.show_context_bar
            && self
                .session_context
                .as_ref()
                .map(|c| c.context_tokens > 0)
                .unwrap_or(false);

        let other_rows: Vec<OtherAccountRowData> = if self.snapshot.state
            == ConnectionState::Connected
            && self.snapshot.active_account.is_some()
        {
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
        let total_others_h: f32 = if other_rows.is_empty() {
            0.0
        } else {
            other_rows.len() as f32 * (row_h + row_gap)
        };
        let max_list_h = OTHER_LIST_MAX_H_DIP * s;
        let full_viewport_h = total_others_h.min(max_list_h);
        let has_scroll = total_others_h > max_list_h;
        let anim_t = self.others_anim_progress.clamp(0.0, 1.0);
        let animated_list_h = (full_viewport_h * anim_t).round();

        let status_banner = if let Some(ref err) = self.last_error {
            Some((err.clone(), BAD_COLOR))
        } else if self.switching_account_id.is_some() {
            Some(("Switching account…".to_string(), MUTED_COLOR))
        } else {
            None
        };

        let mut new_hitboxes: Vec<Hitbox> = Vec::new();
        let snapshot = self.snapshot.clone();
        let external_providers = self.external_providers.clone();
        let is_refreshing = self.is_refreshing;
        let switching_id = self.switching_account_id.clone();
        let color_levels = self.color_levels;
        let session_ctx = self.session_context.clone();
        let hovered_action = self.hovered_action.clone();
        let scroll_offset = self.scroll_offset;
        let acrylic_enabled = self.acrylic_enabled;
        let blur_mode = self.blur_mode.clone();
        let opacity_pct = self.opacity_pct;
        let others_expanded = self.others_expanded;

        let res = self.renderer.borrow_mut().render_into_hdc(
            target_hdc,
            self.last_w,
            self.last_h,
            |ctx| {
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

                // --- Slim Header (Status Dot + Antigravity + Refresh button only) ---
                let header_h = 24.0 * s;
                let dot_color = match snapshot.state {
                    ConnectionState::Connected => GOOD_COLOR,
                    ConnectionState::Connecting => WARN_COLOR,
                    ConnectionState::Disconnected => MUTED_COLOR,
                    _ => BAD_COLOR,
                };
                // Subtle dot glow + solid core
                ctx.fill_ellipse(
                    x0 + 4.0 * s,
                    y + header_h / 2.0,
                    6.0 * s,
                    6.0 * s,
                    Rgba::rgba(0x45, dot_color.r, dot_color.g, dot_color.b),
                );
                ctx.fill_ellipse(x0 + 4.0 * s, y + header_h / 2.0, 3.8 * s, 3.8 * s, dot_color);

                let (_, title_h) = ctx.measure(None, true, 13.0 * s, "Antigravity", None);
                ctx.draw_text(
                    None,
                    true,
                    13.0 * s,
                    "Antigravity",
                    x0 + 15.0 * s,
                    y + (header_h - title_h) / 2.0,
                    TEXT_COLOR,
                    None,
                );

                let refresh_btn_sz = 24.0 * s;
                let refresh_btn_x = x0 + content_w - refresh_btn_sz;
                let has_visible_ext = external_providers.iter().any(|p| p.is_visible());
                let any_ext_refreshing = external_providers.iter().any(|p| p.is_refreshing);
                let refresh_enabled = (snapshot.state == ConnectionState::Connected || has_visible_ext)
                    && !is_refreshing
                    && !any_ext_refreshing
                    && switching_id.is_none();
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

                // --- Active Account (Flat layout, no nested box) ---
                if snapshot.state == ConnectionState::Connected {
                    if let Some(ref active) = snapshot.active_account {
                        y += 9.0 * s;

                        let badge = active
                            .subscription_tier
                            .as_deref()
                            .and_then(format_tier_badge);
                        let badge_w = 54.0 * s;
                        let badge_h = 17.0 * s;
                        let mut email_max_w = content_w;
                        if let Some((ref label, dot_col)) = badge {
                            let bx = x0 + content_w - badge_w;
                            draw_style2_badge(ctx, bx, y + 0.5 * s, badge_w, badge_h, label, dot_col, s);
                            email_max_w = (bx - 8.0 * s - x0).max(40.0);
                        }

                        let (local, domain) = split_email_for_display(&active.email);
                        let (dom_w, _) = if domain.is_empty() {
                            (0.0, 0.0)
                        } else {
                            ctx.measure(None, false, 11.0 * s, &domain, None)
                        };
                        let local_max_w = if domain.is_empty() {
                            email_max_w
                        } else {
                            (email_max_w - dom_w - 1.0 * s).max(30.0)
                        };
                        ctx.draw_text_ellipsis(
                            None,
                            true,
                            12.5 * s,
                            &local,
                            x0,
                            y,
                            local_max_w,
                            TEXT_COLOR,
                        );
                        if !domain.is_empty() {
                            let (loc_w, _) = ctx.measure(None, true, 12.5 * s, &local, None);
                            let dom_x = x0 + loc_w.min(local_max_w) + 1.0 * s;
                            ctx.draw_text(
                                None,
                                false,
                                11.0 * s,
                                &domain,
                                dom_x,
                                y + 1.5 * s,
                                EMAIL_SUB_COLOR,
                                None,
                            );
                        }
                        y += 18.0 * s;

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
                }

                // --- Active Session Context ---
                if show_ctx {
                    if let Some(ref sc) = session_ctx {
                        y += 9.0 * s;
                        ctx.fill_rect(x0, y, content_w, (1.0 * s).max(1.0), DIVIDER_COLOR);
                        y += 8.0 * s;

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
                        y += 44.0 * s;
                    }
                }

                // --- Other Accounts (Animated Accordion) ---
                if !other_rows.is_empty() {
                    y += 9.0 * s;
                    ctx.fill_rect(x0, y, content_w, (1.0 * s).max(1.0), DIVIDER_COLOR);
                    y += 7.0 * s;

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

                    // Health dots visible when collapsed (fade out as accordion opens)
                    let dots_alpha = (1.0 - anim_t * 1.4).clamp(0.0, 1.0);
                    if dots_alpha > 0.02 {
                        let mut dot_x = x0 + content_w - 8.0 * s;
                        for row in other_rows.iter().rev() {
                            let c = Rgba::rgba(
                                (row.health_dot.a as f32 * dots_alpha).round() as u8,
                                row.health_dot.r,
                                row.health_dot.g,
                                row.health_dot.b,
                            );
                            ctx.fill_ellipse(dot_x, y + toggle_h / 2.0, 2.75 * s, 2.75 * s, c);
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

                    if animated_list_h > 0.5 {
                        y += 4.0 * s;
                        let list_x = x0;
                        let list_y = y;
                        let rows_w = if has_scroll {
                            content_w - 7.0 * s
                        } else {
                            content_w
                        };

                        ctx.push_clip(list_x, list_y, rows_w, animated_list_h);
                        let mut cur_y = list_y - scroll_offset;

                        for row in &other_rows {
                            if cur_y + row_h >= list_y && cur_y <= list_y + animated_list_h {
                                let action = HitAction::SwitchAccount(row.id.clone());
                                let is_hov =
                                    row.can_switch && hovered_action.as_ref() == Some(&action);

                                if is_hov {
                                    ctx.fill_rounded_rect(
                                        list_x,
                                        cur_y,
                                        rows_w,
                                        row_h,
                                        7.0 * s,
                                        ROW_HOVER_COLOR,
                                    );
                                }

                                let ix = list_x + 7.0 * s;
                                let iw = rows_w - 14.0 * s;
                                let ry = cur_y + 5.0 * s;

                                let mut right_edge = ix + iw;
                                if row.show_switch {
                                    let (sw_tw, sw_th) =
                                        ctx.measure(None, true, 10.0 * s, &row.switch_text, None);
                                    let sw_w = (sw_tw + 12.0 * s).ceil();
                                    let sw_h = 17.0 * s;
                                    let sw_x = right_edge - sw_w;
                                    let sw_bg = if is_hov {
                                        SWITCH_BG_HOVER
                                    } else {
                                        SWITCH_BG_IDLE
                                    };
                                    let sw_border = if is_hov {
                                        SWITCH_BORDER_HOVER
                                    } else {
                                        SWITCH_BORDER_IDLE
                                    };
                                    let sw_fg = if row.can_switch {
                                        if is_hov {
                                            Rgba::rgb(0xFF, 0xFF, 0xFF)
                                        } else {
                                            Rgba::rgba(
                                                0x8C,
                                                SWITCH_TEXT_COLOR.r,
                                                SWITCH_TEXT_COLOR.g,
                                                SWITCH_TEXT_COLOR.b,
                                            )
                                        }
                                    } else {
                                        Rgba::rgba(0x55, 0xFF, 0xFF, 0xFF)
                                    };
                                    ctx.fill_rounded_rect(sw_x, ry, sw_w, sw_h, 5.0 * s, sw_bg);
                                    ctx.stroke_rounded_rect(
                                        sw_x,
                                        ry,
                                        sw_w,
                                        sw_h,
                                        5.0 * s,
                                        1.0 * s,
                                        sw_border,
                                    );
                                    ctx.draw_text(
                                        None,
                                        true,
                                        10.0 * s,
                                        &row.switch_text,
                                        sw_x + (sw_w - sw_tw) / 2.0,
                                        ry + (sw_h - sw_th) / 2.0,
                                        sw_fg,
                                        None,
                                    );
                                    right_edge = sw_x - 5.0 * s;
                                }

                                if let Some((ref label, dot_col)) = row.badge {
                                    let bw = 54.0 * s;
                                    let bh = 17.0 * s;
                                    let bx = right_edge - bw;
                                    draw_style2_badge(ctx, bx, ry, bw, bh, label, dot_col, s);
                                    right_edge = bx - 6.0 * s;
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

                                // Entire row is clickable to switch (only once fully visible/open)
                                if anim_t > 0.7 {
                                    let vis_top = cur_y.max(list_y);
                                    let vis_bot = (cur_y + row_h).min(list_y + animated_list_h);
                                    if vis_bot > vis_top {
                                        new_hitboxes.push(Hitbox {
                                            x: list_x,
                                            y: vis_top,
                                            w: rows_w,
                                            h: vis_bot - vis_top,
                                            action,
                                            enabled: row.can_switch,
                                        });
                                    }
                                }
                            }
                            cur_y += row_h + row_gap;
                        }
                        ctx.pop_clip();

                        if has_scroll && total_others_h > 0.0 && anim_t > 0.9 {
                            let track_x = list_x + rows_w + 2.0 * s;
                            let thumb_h =
                                ((animated_list_h / total_others_h) * animated_list_h).max(18.0 * s);
                            let max_off = (total_others_h - full_viewport_h).max(1.0);
                            let thumb_y =
                                list_y + (scroll_offset / max_off) * (animated_list_h - thumb_h);
                            ctx.fill_rounded_rect(
                                track_x,
                                thumb_y,
                                3.5 * s,
                                thumb_h,
                                1.75 * s,
                                SCROLL_THUMB_COLOR,
                            );
                        }

                        y += animated_list_h;
                    }
                }

                // --- External Providers (Codex / Claude) ---
                for ext in &external_providers {
                    if !ext.is_visible() {
                        continue;
                    }
                    y += 9.0 * s;
                    ctx.fill_rect(x0, y, content_w, (1.0 * s).max(1.0), DIVIDER_COLOR);
                    y += 8.0 * s;

                    let sec_start_y = y;
                    let dot_col = match ext.status {
                        ExternalProviderStatus::Ready if ext.is_stale => WARN_COLOR,
                        ExternalProviderStatus::Ready => GOOD_COLOR,
                        ExternalProviderStatus::Loading => WARN_COLOR,
                        ExternalProviderStatus::SignedOut
                        | ExternalProviderStatus::Unsupported => MUTED_COLOR,
                        _ => BAD_COLOR,
                    };
                    ctx.fill_ellipse(x0 + 4.0 * s, y + 9.0 * s, 3.0 * s, 3.0 * s, dot_col);

                    let (name_w, name_h) =
                        ctx.measure(None, true, 12.0 * s, &ext.display_name, None);
                    ctx.draw_text(
                        None,
                        true,
                        12.0 * s,
                        &ext.display_name,
                        x0 + 13.0 * s,
                        y + (18.0 * s - name_h) / 2.0,
                        TEXT_COLOR,
                        None,
                    );

                    let badge = if ext.is_stale {
                        Some(("STALE".to_string(), WARN_COLOR))
                    } else {
                        ext.subscription_tier.as_deref().and_then(format_tier_badge)
                    };

                    let mut right_edge = x0 + content_w;
                    if let Some((ref label, badge_dot)) = badge {
                        let bw = 54.0 * s;
                        let bh = 17.0 * s;
                        let bx = right_edge - bw;
                        draw_style2_badge(ctx, bx, y + 0.5 * s, bw, bh, label, badge_dot, s);
                        right_edge = bx - 6.0 * s;
                    }

                    if let Some(ref raw_email) = ext.email {
                        let (local, _) = split_email_for_display(raw_email);
                        let short_email = if local.is_empty() {
                            raw_email.as_str()
                        } else {
                            local.as_str()
                        };
                        let email_x = x0 + 13.0 * s + name_w + 6.0 * s;
                        let email_max_w = right_edge - email_x;
                        if email_max_w > 18.0 * s {
                            let (_, eh) = ctx.measure(None, false, 10.5 * s, short_email, None);
                            ctx.draw_text_ellipsis(
                                None,
                                false,
                                10.5 * s,
                                short_email,
                                email_x,
                                y + (18.0 * s - eh) / 2.0,
                                email_max_w,
                                EMAIL_SUB_COLOR,
                            );
                        }
                    }
                    y += 18.0 * s;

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
                    ctx.draw_text_ellipsis(
                        None,
                        false,
                        11.0 * s,
                        banner_str,
                        x0 + 2.0 * s,
                        y,
                        content_w - 4.0 * s,
                        banner_col,
                    );
                }

                Ok(())
            },
        );

        if res.is_ok() {
            self.hitboxes = new_hitboxes;
        }
    }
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
    (18.0 * s + note_h + rows_h).ceil()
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
    let can_switch = !acc.disabled && switching_account_id.is_none();
    let (local, _) = split_email_for_display(&acc.email);

    OtherAccountRowData {
        id: acc.id.clone(),
        email_short: if local.is_empty() {
            acc.email.clone()
        } else {
            local
        },
        badge,
        show_switch: !acc.disabled,
        can_switch,
        switch_text: if is_switching_this {
            "…".to_string()
        } else {
            "Switch".to_string()
        },
        five_hour: to_row("5h", acc.five_hour.as_ref(), now_ms, color_levels),
        weekly: to_row("Week", acc.weekly.as_ref(), now_ms, color_levels),
        health_dot,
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

fn monitor_work_area(pt: POINT) -> Option<RECT> {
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
                rc.borrow_mut().paint_to_hdc(hdc);
                EndPaint(h, &ps);
                return 0;
            }
            WM_TIMER => {
                if w == ANIM_TIMER_ID {
                    let mut inner = rc.borrow_mut();
                    let done = if let Some(start) = inner.others_anim_start {
                        let raw_t = (start.elapsed().as_secs_f32() / ANIM_DURATION_SECS).clamp(0.0, 1.0);
                        let eased = 1.0 - (1.0 - raw_t).powi(3);
                        inner.others_anim_progress =
                            inner.others_anim_from + (inner.others_anim_to - inner.others_anim_from) * eased;
                        raw_t >= 1.0
                    } else {
                        true
                    };
                    if done {
                        inner.others_anim_progress = inner.others_anim_to;
                        inner.others_anim_start = None;
                        KillTimer(h, ANIM_TIMER_ID);
                    }
                    inner.render(true);
                    return 0;
                }
            }
            WM_MOUSEMOVE => {
                let px = (l as usize & 0xFFFF) as i16 as f32;
                let py = ((l as usize >> 16) & 0xFFFF) as i16 as f32;
                let mut inner = rc.borrow_mut();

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
                    inner.render(true);
                }
            }
            WM_MOUSELEAVE => {
                let mut inner = rc.borrow_mut();
                inner.hovering_window = false;
                if inner.hovered_action.is_some() {
                    inner.hovered_action = None;
                    inner.render(true);
                }
                PENDING_POPUP_EVENTS.with(|q| q.borrow_mut().push(PopupEvent::HoverChanged(false)));
            }
            WM_LBUTTONUP => {
                let px = (l as usize & 0xFFFF) as i16 as f32;
                let py = ((l as usize >> 16) & 0xFFFF) as i16 as f32;
                let action = {
                    let inner = rc.borrow();
                    inner
                        .hitboxes
                        .iter()
                        .find(|hb| hb.enabled && hb.contains(px, py))
                        .map(|hb| hb.action.clone())
                };
                if let Some(act) = action {
                    match act {
                        HitAction::ToggleOthers => {
                            let mut inner = rc.borrow_mut();
                            inner.toggle_others();
                            inner.render(true);
                        }
                        HitAction::Refresh => {
                            PENDING_POPUP_EVENTS.with(|q| q.borrow_mut().push(PopupEvent::Refresh));
                        }
                        HitAction::SwitchAccount(id) => {
                            PENDING_POPUP_EVENTS
                                .with(|q| q.borrow_mut().push(PopupEvent::SwitchAccount(id)));
                        }
                    }
                }
                return 0;
            }
            WM_MOUSEWHEEL => {
                let delta = ((w >> 16) as i16) as f32 / 120.0;
                let mut inner = rc.borrow_mut();
                if inner.others_expanded && inner.max_scroll > 0.0 {
                    let s = inner.scale() as f32;
                    let next = (inner.scroll_offset - delta * 36.0 * s).clamp(0.0, inner.max_scroll);
                    if (next - inner.scroll_offset).abs() > 0.5 {
                        inner.scroll_offset = next;
                        inner.render(true);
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
    use crate::ipc::ProviderKind;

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
        assert_eq!(measure_external_section_height(&loading, 1.0), 34.0);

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
        assert_eq!(measure_external_section_height(&ready, 1.0), 62.0);

        ready.is_stale = true;
        ready.status_message = Some("Timeout".into());
        assert_eq!(measure_external_section_height(&ready, 1.0), 78.0);
    }
}
