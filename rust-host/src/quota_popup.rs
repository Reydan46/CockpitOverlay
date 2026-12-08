use std::cell::RefCell;
use std::collections::HashMap;
use std::rc::Rc;
use std::sync::atomic::{AtomicBool, Ordering};
use time::format_description::well_known::Rfc3339;
use time::OffsetDateTime;
use windows_sys::Win32::Foundation::{HWND, LPARAM, LRESULT, POINT, RECT, SYSTEMTIME, WPARAM};
use windows_sys::Win32::Graphics::Gdi::{
    GetMonitorInfoW, MonitorFromPoint, MONITORINFO, MONITOR_DEFAULTTONEAREST,
};
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::System::Time::SystemTimeToTzSpecificLocalTime;
use windows_sys::Win32::UI::Controls::WM_MOUSELEAVE;
use windows_sys::Win32::UI::HiDpi::GetDpiForWindow;
use windows_sys::Win32::UI::Input::KeyboardAndMouse::{
    TrackMouseEvent, TME_LEAVE, TRACKMOUSEEVENT,
};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    CreateWindowExW, DefWindowProcW, DestroyWindow, GetCursorPos, GetWindowRect, IsWindowVisible,
    LoadCursorW, RegisterClassExW, SetCursor, ShowWindow, IDC_ARROW, IDC_HAND, MA_NOACTIVATE,
    SW_HIDE, SW_SHOWNA, WM_LBUTTONUP, WM_MOUSEACTIVATE, WM_MOUSEMOVE, WM_MOUSEWHEEL, WNDCLASSEXW,
    WS_EX_LAYERED, WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW, WS_EX_TOPMOST, WS_POPUP,
};

use crate::d2d_renderer::{D2dRenderer, DrawCtx, Rgba};
use crate::ipc::{
    AccountQuotaState, ActiveSessionContext, AnchorRect, ConnectionState, OverlaySnapshot,
    QuotaWindow, SessionSurfaceKind,
};
use crate::reset_time::{format_compact, now_utc_ms, parse_reset_time};

const CLASS_NAME: &str = "CockpitOverlayQuotaPopup";
static CLASS_REGISTERED: AtomicBool = AtomicBool::new(false);

const CARD_WIDTH_DIP: f32 = 356.0;
const SHADOW_PAD_DIP: f32 = 6.0;
const OTHER_LIST_MAX_H_DIP: f32 = 310.0;

const BG_COLOR: Rgba = Rgba::rgb(0x14, 0x17, 0x1E);
const CARD_COLOR: Rgba = Rgba::rgb(0x1D, 0x21, 0x2B);
const ACTIVE_CARD_COLOR: Rgba = Rgba::rgb(0x20, 0x26, 0x34);
const HOVER_COLOR: Rgba = Rgba::rgb(0x28, 0x2E, 0x3B);
const BORDER_COLOR: Rgba = Rgba::rgb(0x2B, 0x30, 0x3C);
const ACTIVE_BORDER_COLOR: Rgba = Rgba::rgb(0x3A, 0x4B, 0x76);
const TEXT_COLOR: Rgba = Rgba::rgb(0xE7, 0xE9, 0xEE);
const MUTED_COLOR: Rgba = Rgba::rgb(0x9A, 0xA3, 0xB8);
const ACCENT_COLOR: Rgba = Rgba::rgb(0x6E, 0x8B, 0xFF);
const ACCENT_SOFT_COLOR: Rgba = Rgba::rgba(0x33, 0x6E, 0x8B, 0xFF);
const SWITCH_BG_COLOR: Rgba = Rgba::rgba(0x22, 0x6E, 0x8B, 0xFF);
const SWITCH_BG_HOVER: Rgba = Rgba::rgba(0x3D, 0x6E, 0x8B, 0xFF);
const SWITCH_BORDER_COLOR: Rgba = Rgba::rgba(0x44, 0x6E, 0x8B, 0xFF);
const GOOD_COLOR: Rgba = Rgba::rgb(0x4A, 0xDE, 0x80);
const GOOD_SOFT_COLOR: Rgba = Rgba::rgba(0x26, 0x4A, 0xDE, 0x80);
const SKY_COLOR: Rgba = Rgba::rgb(0x38, 0xBD, 0xF8);
const WARN_COLOR: Rgba = Rgba::rgb(0xFB, 0xBF, 0x24);
const WARN_SOFT_COLOR: Rgba = Rgba::rgba(0x33, 0xFB, 0xBF, 0x24);
const BAD_COLOR: Rgba = Rgba::rgb(0xF8, 0x71, 0x71);
const BAD_SOFT_COLOR: Rgba = Rgba::rgba(0x33, 0xF8, 0x71, 0x71);
const TRACK_COLOR: Rgba = Rgba::rgb(0x2B, 0x31, 0x40);
const SCROLL_THUMB_COLOR: Rgba = Rgba::rgb(0x3A, 0x41, 0x52);

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum PopupEvent {
    Refresh,
    OpenTokens,
    SwitchAccount(String),
    HoverChanged(bool),
}

#[derive(Debug, Clone, PartialEq, Eq)]
enum HitAction {
    OpenTokens,
    Refresh,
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

struct OtherAccountCardData {
    id: String,
    email: String,
    badge: Option<(String, Rgba, Rgba)>,
    show_switch: bool,
    can_switch: bool,
    switch_text: String,
    rows: Vec<QuotaRowData>,
    height: f32,
}

struct PopupInner {
    renderer: Rc<RefCell<D2dRenderer>>,
    hwnd: isize,
    visible: bool,
    hovering_window: bool,
    hovered_action: Option<HitAction>,
    hitboxes: Vec<Hitbox>,
    scroll_offset: f32,
    max_scroll: f32,
    last_anchor: Option<AnchorRect>,
    snapshot: OverlaySnapshot,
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
            visible: false,
            hovering_window: false,
            hovered_action: None,
            hitboxes: Vec::new(),
            scroll_offset: 0.0,
            max_scroll: 0.0,
            last_anchor: None,
            snapshot: OverlaySnapshot {
                state: ConnectionState::Disconnected,
                server_version: None,
                status_message: None,
                last_synced_at: None,
                active_account: None,
                other_accounts: Vec::new(),
            },
            is_refreshing: false,
            switching_account_id: None,
            last_error: None,
            color_levels: true,
            session_context: None,
            show_context_bar: true,
        }));
        Self { inner }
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
        is_refreshing: bool,
        switching_account_id: Option<String>,
        last_error: Option<String>,
        color_levels: bool,
        session_context: Option<ActiveSessionContext>,
        show_context_bar: bool,
    ) {
        ensure_window_created(&self.inner);
        {
            let mut inner = self.inner.borrow_mut();
            inner.last_anchor = Some(anchor);
            inner.snapshot = snapshot;
            inner.is_refreshing = is_refreshing;
            inner.switching_account_id = switching_account_id;
            inner.last_error = last_error;
            inner.color_levels = color_levels;
            inner.session_context = session_context;
            inner.show_context_bar = show_context_bar;
            inner.visible = true;
            inner.render();
        }
        let hwnd = self.inner.borrow().hwnd;
        if hwnd != 0 {
            unsafe {
                ShowWindow(hwnd as _, SW_SHOWNA);
            }
        }
    }

    #[allow(clippy::too_many_arguments)]
    pub fn update_if_visible(
        &self,
        snapshot: OverlaySnapshot,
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
        inner.is_refreshing = is_refreshing;
        inner.switching_account_id = switching_account_id;
        inner.last_error = last_error;
        inner.color_levels = color_levels;
        inner.session_context = session_context;
        inner.show_context_bar = show_context_bar;
        inner.render();
    }

    pub fn hide(&self) {
        let hwnd = {
            let mut inner = self.inner.borrow_mut();
            inner.visible = false;
            inner.hovering_window = false;
            inner.hovered_action = None;
            inner.hwnd
        };
        if hwnd != 0 {
            unsafe {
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
            WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE | WS_EX_TOPMOST,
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
        inner_rc.borrow_mut().hwnd = hwnd;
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

    fn render(&mut self) {
        if self.hwnd == 0 {
            return;
        }

        let s = self.scale() as f32;
        let pad_shadow = (SHADOW_PAD_DIP * s).round();
        let card_w = (CARD_WIDTH_DIP * s).round();
        let inner_pad_x = 14.0 * s;
        let inner_pad_y = 12.0 * s;
        let content_w = card_w - inner_pad_x * 2.0;

        let now_ms = now_utc_ms();

        // 1. Measure dynamic text sections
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
            let text_w = (content_w - 24.0 * s).max(40.0);
            let mut r = self.renderer.borrow_mut();
            let (_, th) = r.measure_text(None, true, 12.5 * s, &title, Some(text_w));
            let (_, bh) = r.measure_text(None, false, 11.5 * s, &body, Some(text_w));
            (Some(title), Some(body), (20.0 * s + th + 4.0 * s + bh).ceil())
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

        let active_card_h = if self.snapshot.state == ConnectionState::Connected
            && self.snapshot.active_account.is_some()
        {
            let note_h = if active_note.is_some() { 18.0 * s } else { 0.0 };
            let rows_h = active_rows.len() as f32 * (20.0 * s);
            (18.0 * s + 18.0 * s + note_h + 4.0 * s + rows_h).ceil()
        } else {
            0.0
        };

        let show_ctx = self.show_context_bar
            && self
                .session_context
                .as_ref()
                .map(|c| c.context_tokens > 0)
                .unwrap_or(false);
        let ctx_card_h = if show_ctx { (54.0 * s).ceil() } else { 0.0 };

        let other_cards: Vec<OtherAccountCardData> = if self.snapshot.state
            == ConnectionState::Connected
            && self.snapshot.active_account.is_some()
        {
            self.snapshot
                .other_accounts
                .iter()
                .map(|acc| build_other_card(acc, now_ms, self.switching_account_id.as_deref(), self.color_levels, s))
                .collect()
        } else {
            Vec::new()
        };

        let total_others_h: f32 = other_cards.iter().map(|c| c.height + 6.0 * s).sum();
        let max_list_h = OTHER_LIST_MAX_H_DIP * s;
        let has_scroll = total_others_h > max_list_h;
        let viewport_h = total_others_h.min(max_list_h);
        self.max_scroll = (total_others_h - viewport_h).max(0.0);
        self.scroll_offset = self.scroll_offset.clamp(0.0, self.max_scroll);

        let others_section_h = if other_cards.is_empty() {
            0.0
        } else {
            (22.0 * s + viewport_h).ceil()
        };

        let header_h = 26.0 * s;
        let footer_h = 16.0 * s;

        let mut total_content_h = header_h + 10.0 * s;
        if empty_box_h > 0.0 {
            total_content_h += empty_box_h + 6.0 * s;
        }
        if active_card_h > 0.0 {
            total_content_h += active_card_h + 8.0 * s;
        }
        if ctx_card_h > 0.0 {
            total_content_h += ctx_card_h + 8.0 * s;
        }
        if others_section_h > 0.0 {
            total_content_h += others_section_h;
        }
        total_content_h += 6.0 * s + footer_h;

        let card_h = (inner_pad_y * 2.0 + total_content_h).ceil();
        let win_w = (card_w + pad_shadow * 2.0) as i32;
        let win_h = (card_h + pad_shadow * 2.0) as i32;

        let (win_x, win_y) = compute_window_position(
            self.last_anchor.as_ref(),
            s as f64,
            win_w,
            win_h,
            pad_shadow as i32,
        );

        let mut new_hitboxes: Vec<Hitbox> = Vec::new();
        let snapshot = self.snapshot.clone();
        let is_refreshing = self.is_refreshing;
        let switching_id = self.switching_account_id.clone();
        let last_error = self.last_error.clone();
        let color_levels = self.color_levels;
        let session_ctx = self.session_context.clone();
        let hovered_action = self.hovered_action.clone();
        let scroll_offset = self.scroll_offset;

        let res = self.renderer.borrow_mut().render_and_commit(
            self.hwnd,
            0,
            false,
            win_x,
            win_y,
            win_w,
            win_h,
            |ctx| {
                let cx = pad_shadow;
                let cy = pad_shadow;

                // Soft outer drop-shadow halo
                ctx.fill_rounded_rect(
                    cx - 2.0 * s,
                    cy,
                    card_w + 4.0 * s,
                    card_h + 5.0 * s,
                    14.0 * s,
                    Rgba::rgba(22, 0, 0, 0),
                );
                ctx.fill_rounded_rect(
                    cx - 1.0 * s,
                    cy + 1.0 * s,
                    card_w + 2.0 * s,
                    card_h + 3.0 * s,
                    13.0 * s,
                    Rgba::rgba(42, 0, 0, 0),
                );

                // Main container
                ctx.fill_rounded_rect(cx, cy, card_w, card_h, 12.0 * s, BG_COLOR);
                ctx.stroke_rounded_rect(cx, cy, card_w, card_h, 12.0 * s, 1.0 * s, BORDER_COLOR);

                let x0 = cx + inner_pad_x;
                let mut y = cy + inner_pad_y;

                // --- Header ---
                let dot_color = match snapshot.state {
                    ConnectionState::Connected => GOOD_COLOR,
                    ConnectionState::Connecting => WARN_COLOR,
                    ConnectionState::Disconnected => MUTED_COLOR,
                    _ => BAD_COLOR,
                };
                ctx.fill_ellipse(x0 + 4.0 * s, y + header_h / 2.0, 4.0 * s, 4.0 * s, dot_color);

                let (_, title_h) = ctx.measure(None, true, 14.0 * s, "Antigravity", None);
                ctx.draw_text(
                    None,
                    true,
                    14.0 * s,
                    "Antigravity",
                    x0 + 16.0 * s,
                    y + (header_h - title_h) / 2.0,
                    TEXT_COLOR,
                    None,
                );

                let refresh_btn_w = 26.0 * s;
                let refresh_btn_x = x0 + content_w - refresh_btn_w;
                let refresh_enabled = snapshot.state == ConnectionState::Connected
                    && !is_refreshing
                    && switching_id.is_none();
                let refresh_hovered =
                    refresh_enabled && hovered_action == Some(HitAction::Refresh);

                draw_button(
                    ctx,
                    refresh_btn_x,
                    y,
                    refresh_btn_w,
                    header_h,
                    6.0 * s,
                    if refresh_hovered { HOVER_COLOR } else { CARD_COLOR },
                    BORDER_COLOR,
                    if refresh_enabled {
                        if refresh_hovered { TEXT_COLOR } else { MUTED_COLOR }
                    } else {
                        Rgba::rgba(102, MUTED_COLOR.r, MUTED_COLOR.g, MUTED_COLOR.b)
                    },
                    "↻",
                    14.0 * s,
                    false,
                    s,
                );
                new_hitboxes.push(Hitbox {
                    x: refresh_btn_x,
                    y,
                    w: refresh_btn_w,
                    h: header_h,
                    action: HitAction::Refresh,
                    enabled: refresh_enabled,
                });

                let tokens_label = "⚡ Tokens";
                let (tok_tw, _) = ctx.measure(None, true, 11.0 * s, tokens_label, None);
                let tokens_btn_w = (tok_tw + 18.0 * s).ceil();
                let tokens_btn_x = refresh_btn_x - 6.0 * s - tokens_btn_w;
                let tokens_hovered = hovered_action == Some(HitAction::OpenTokens);

                draw_button(
                    ctx,
                    tokens_btn_x,
                    y,
                    tokens_btn_w,
                    header_h,
                    5.0 * s,
                    if tokens_hovered { SWITCH_BG_HOVER } else { SWITCH_BG_COLOR },
                    if tokens_hovered { ACCENT_COLOR } else { SWITCH_BORDER_COLOR },
                    if tokens_hovered { TEXT_COLOR } else { ACCENT_COLOR },
                    tokens_label,
                    11.0 * s,
                    true,
                    s,
                );
                new_hitboxes.push(Hitbox {
                    x: tokens_btn_x,
                    y,
                    w: tokens_btn_w,
                    h: header_h,
                    action: HitAction::OpenTokens,
                    enabled: true,
                });

                let server_info = match snapshot.state {
                    ConnectionState::Connected => snapshot
                        .server_version
                        .as_deref()
                        .map(str::trim)
                        .filter(|v| !v.is_empty())
                        .map(|v| format!("v{v}"))
                        .unwrap_or_else(|| "Cockpit Tools".to_string()),
                    ConnectionState::Connecting => "connecting…".to_string(),
                    ConnectionState::IncompatibleVersion => "incompatible".to_string(),
                    ConnectionState::Unauthorized => "auth error".to_string(),
                    ConnectionState::Error => "error".to_string(),
                    ConnectionState::Disconnected => "offline".to_string(),
                };
                let srv_left = x0 + 96.0 * s;
                let srv_max_w = (tokens_btn_x - 8.0 * s - srv_left).max(20.0);
                let (srv_w, srv_h) = ctx.measure(None, false, 11.5 * s, &server_info, None);
                let srv_draw_x = (tokens_btn_x - 8.0 * s - srv_w.min(srv_max_w)).max(srv_left);
                ctx.draw_text_ellipsis(
                    None,
                    false,
                    11.5 * s,
                    &server_info,
                    srv_draw_x,
                    y + (header_h - srv_h) / 2.0,
                    srv_max_w,
                    MUTED_COLOR,
                );

                y += header_h + 10.0 * s;

                // --- Empty / Offline Notice ---
                if let (Some(et), Some(eb)) = (empty_title, empty_body) {
                    ctx.fill_rounded_rect(x0, y, content_w, empty_box_h, 8.0 * s, CARD_COLOR);
                    ctx.stroke_rounded_rect(x0, y, content_w, empty_box_h, 8.0 * s, 1.0 * s, BORDER_COLOR);
                    let tx = x0 + 12.0 * s;
                    let tw = content_w - 24.0 * s;
                    let (_, th1) = ctx.measure(None, true, 12.5 * s, &et, Some(tw));
                    ctx.draw_text(None, true, 12.5 * s, &et, tx, y + 10.0 * s, TEXT_COLOR, Some(tw));
                    ctx.draw_text(
                        None,
                        false,
                        11.5 * s,
                        &eb,
                        tx,
                        y + 10.0 * s + th1 + 4.0 * s,
                        MUTED_COLOR,
                        Some(tw),
                    );
                    y += empty_box_h + 6.0 * s;
                }

                // --- Active Account Card ---
                if active_card_h > 0.0 {
                    if let Some(ref active) = snapshot.active_account {
                        ctx.fill_rounded_rect(x0, y, content_w, active_card_h, 9.0 * s, ACTIVE_CARD_COLOR);
                        ctx.stroke_rounded_rect(
                            x0,
                            y,
                            content_w,
                            active_card_h,
                            9.0 * s,
                            1.0 * s,
                            ACTIVE_BORDER_COLOR,
                        );

                        let pad_card_x = 11.0 * s;
                        let mut row_y = y + 9.0 * s;
                        let inner_x = x0 + pad_card_x;
                        let inner_w = content_w - pad_card_x * 2.0;

                        let (act_badge_w, act_badge_h) = measure_badge(ctx, "Active", s);
                        let act_badge_x = inner_x + inner_w - act_badge_w;
                        draw_badge(
                            ctx,
                            act_badge_x,
                            row_y,
                            act_badge_w,
                            act_badge_h,
                            "Active",
                            GOOD_SOFT_COLOR,
                            GOOD_COLOR,
                            s,
                        );

                        let mut email_right = act_badge_x - 6.0 * s;
                        if let Some(ref tier) = active
                            .subscription_tier
                            .as_deref()
                            .map(str::trim)
                            .filter(|v| !v.is_empty())
                        {
                            let (tw, th) = measure_badge(ctx, tier, s);
                            let tx = act_badge_x - 6.0 * s - tw;
                            draw_badge(
                                ctx,
                                tx,
                                row_y,
                                tw,
                                th,
                                tier,
                                ACCENT_SOFT_COLOR,
                                ACCENT_COLOR,
                                s,
                            );
                            email_right = tx - 6.0 * s;
                        }

                        ctx.draw_text_ellipsis(
                            None,
                            true,
                            13.0 * s,
                            &active.email,
                            inner_x,
                            row_y,
                            (email_right - inner_x).max(40.0),
                            TEXT_COLOR,
                        );
                        row_y += 18.0 * s;

                        if let Some(ref note) = active_note {
                            row_y += 3.0 * s;
                            ctx.draw_text_ellipsis(
                                None,
                                false,
                                11.0 * s,
                                note,
                                inner_x,
                                row_y,
                                inner_w,
                                WARN_COLOR,
                            );
                            row_y += 15.0 * s;
                        }

                        row_y += 4.0 * s;
                        for r in &active_rows {
                            draw_quota_row(ctx, inner_x, row_y + 4.0 * s, inner_w, r, s);
                            row_y += 20.0 * s;
                        }

                        y += active_card_h + 8.0 * s;
                    }
                }

                // --- Active Session Context ---
                if ctx_card_h > 0.0 {
                    if let Some(ref sc) = session_ctx {
                        ctx.fill_rounded_rect(x0, y, content_w, ctx_card_h, 8.0 * s, CARD_COLOR);
                        ctx.stroke_rounded_rect(x0, y, content_w, ctx_card_h, 8.0 * s, 1.0 * s, BORDER_COLOR);

                        let ix = x0 + 10.0 * s;
                        let iw = content_w - 20.0 * s;
                        let iy = y + 8.0 * s;

                        let surf = match sc.surface {
                            SessionSurfaceKind::Cli => "CLI",
                            SessionSurfaceKind::T3 => "T3",
                            _ => "IDE",
                        };
                        let (bw, bh) = measure_badge(ctx, surf, s);
                        let bx = ix + iw - bw;
                        draw_badge(ctx, bx, iy, bw, bh, surf, ACCENT_SOFT_COLOR, ACCENT_COLOR, s);
                        ctx.draw_text_ellipsis(
                            None,
                            true,
                            12.0 * s,
                            &sc.title,
                            ix,
                            iy,
                            (bx - 6.0 * s - ix).max(40.0),
                            TEXT_COLOR,
                        );

                        let pct = sc.fill_percent.clamp(0.0, 100.0);
                        let val_text = format!(
                            "{} / {} ({}%)",
                            format_compact_tokens(sc.context_tokens),
                            format_compact_tokens(sc.max_context_tokens),
                            pct.round() as i32
                        );
                        let bar_row_y = iy + 22.0 * s;
                        let (vw, vh) = ctx.measure(None, true, 11.5 * s, &val_text, None);
                        let val_color = if color_levels && pct >= 80.0 {
                            BAD_COLOR
                        } else {
                            TEXT_COLOR
                        };
                        ctx.draw_text(
                            None,
                            true,
                            11.5 * s,
                            &val_text,
                            ix + iw - vw,
                            bar_row_y,
                            val_color,
                            None,
                        );
                        ctx.draw_text(None, false, 11.5 * s, "Ctx", ix, bar_row_y, MUTED_COLOR, None);

                        let bar_x = ix + 34.0 * s + 2.0 * s;
                        let bar_right = ix + iw - vw - 8.0 * s;
                        let bar_w = (bar_right - bar_x).max(20.0);
                        let bar_h = 6.0 * s;
                        let bar_y = bar_row_y + (vh - bar_h) / 2.0;
                        ctx.fill_rounded_rect(bar_x, bar_y, bar_w, bar_h, 3.0 * s, TRACK_COLOR);
                        if pct > 0.0 {
                            let fill_w = ((bar_w * (pct as f32 / 100.0))).clamp(bar_h, bar_w);
                            let fill_col = if !color_levels {
                                ACCENT_COLOR
                            } else if pct >= 80.0 {
                                BAD_COLOR
                            } else if pct >= 50.0 {
                                WARN_COLOR
                            } else {
                                SKY_COLOR
                            };
                            ctx.fill_rounded_rect(bar_x, bar_y, fill_w, bar_h, 3.0 * s, fill_col);
                        }

                        y += ctx_card_h + 8.0 * s;
                    }
                }

                // --- Other Accounts ---
                if !other_cards.is_empty() {
                    let hdr = format!("Other accounts ({})", other_cards.len());
                    ctx.draw_text(None, true, 11.0 * s, &hdr, x0 + 2.0 * s, y + 2.0 * s, MUTED_COLOR, None);
                    y += 22.0 * s;

                    let list_x = x0;
                    let list_y = y;
                    let cards_w = if has_scroll {
                        content_w - 8.0 * s
                    } else {
                        content_w
                    };

                    ctx.push_clip(list_x, list_y, cards_w, viewport_h);
                    let mut cur_y = list_y - scroll_offset;

                    for card in &other_cards {
                        let ch = card.height;
                        if cur_y + ch >= list_y && cur_y <= list_y + viewport_h {
                            ctx.fill_rounded_rect(list_x, cur_y, cards_w, ch, 8.0 * s, CARD_COLOR);
                            ctx.stroke_rounded_rect(list_x, cur_y, cards_w, ch, 8.0 * s, 1.0 * s, BORDER_COLOR);

                            let ix = list_x + 10.0 * s;
                            let iw = cards_w - 20.0 * s;
                            let mut ry = cur_y + 8.0 * s;

                            let mut right_edge = ix + iw;
                            if card.show_switch {
                                let (sw_tw, _) = ctx.measure(None, true, 10.5 * s, &card.switch_text, None);
                                let sw_w = (sw_tw + 14.0 * s).ceil();
                                let sw_h = 20.0 * s;
                                let sw_x = right_edge - sw_w;
                                let action = HitAction::SwitchAccount(card.id.clone());
                                let is_hov = card.can_switch
                                    && hovered_action.as_ref() == Some(&action);
                                draw_button(
                                    ctx,
                                    sw_x,
                                    ry - 1.0 * s,
                                    sw_w,
                                    sw_h,
                                    5.0 * s,
                                    if is_hov { SWITCH_BG_HOVER } else { SWITCH_BG_COLOR },
                                    if is_hov { ACCENT_COLOR } else { SWITCH_BORDER_COLOR },
                                    if card.can_switch {
                                        if is_hov { TEXT_COLOR } else { ACCENT_COLOR }
                                    } else {
                                        Rgba::rgba(115, ACCENT_COLOR.r, ACCENT_COLOR.g, ACCENT_COLOR.b)
                                    },
                                    &card.switch_text,
                                    10.5 * s,
                                    true,
                                    s,
                                );

                                // Clamp hitbox to visible scroll viewport
                                let vis_top = (ry - 1.0 * s).max(list_y);
                                let vis_bot = (ry - 1.0 * s + sw_h).min(list_y + viewport_h);
                                if vis_bot > vis_top {
                                    new_hitboxes.push(Hitbox {
                                        x: sw_x,
                                        y: vis_top,
                                        w: sw_w,
                                        h: vis_bot - vis_top,
                                        action,
                                        enabled: card.can_switch,
                                    });
                                }
                                right_edge = sw_x - 6.0 * s;
                            }

                            if let Some((ref bt, bbg, bfg)) = card.badge {
                                let (bw, bh) = measure_badge(ctx, bt, s);
                                let bx = right_edge - bw;
                                draw_badge(ctx, bx, ry + 1.0 * s, bw, bh, bt, bbg, bfg, s);
                                right_edge = bx - 6.0 * s;
                            }

                            ctx.draw_text_ellipsis(
                                None,
                                true,
                                12.5 * s,
                                &card.email,
                                ix,
                                ry,
                                (right_edge - ix).max(30.0),
                                TEXT_COLOR,
                            );
                            ry += 20.0 * s;

                            for r in &card.rows {
                                draw_quota_row(ctx, ix, ry + 4.0 * s, iw, r, s);
                                ry += 20.0 * s;
                            }
                        }
                        cur_y += ch + 6.0 * s;
                    }
                    ctx.pop_clip();

                    if has_scroll && total_others_h > 0.0 {
                        let track_x = list_x + cards_w + 2.0 * s;
                        let thumb_h = ((viewport_h / total_others_h) * viewport_h).max(20.0 * s);
                        let max_off = (total_others_h - viewport_h).max(1.0);
                        let thumb_y = list_y + (scroll_offset / max_off) * (viewport_h - thumb_h);
                        ctx.fill_rounded_rect(
                            track_x,
                            thumb_y,
                            4.0 * s,
                            thumb_h,
                            2.0 * s,
                            SCROLL_THUMB_COLOR,
                        );
                    }

                    y += viewport_h;
                }

                // --- Footer ---
                y += 6.0 * s;
                let (footer_str, footer_col) = if let Some(ref err) = last_error {
                    (err.clone(), BAD_COLOR)
                } else if switching_id.is_some() {
                    ("Switching account…".to_string(), MUTED_COLOR)
                } else if is_refreshing {
                    ("Refreshing quotas…".to_string(), MUTED_COLOR)
                } else if let Some(ref synced) = snapshot.last_synced_at {
                    let hms = format_local_hms(synced).unwrap_or_else(|| "—".to_string());
                    (format!("Updated: {hms}"), MUTED_COLOR)
                } else {
                    ("Waiting for data…".to_string(), MUTED_COLOR)
                };

                ctx.draw_text_ellipsis(
                    None,
                    false,
                    11.0 * s,
                    &footer_str,
                    x0 + 2.0 * s,
                    y,
                    content_w - 4.0 * s,
                    footer_col,
                );

                Ok(())
            },
        );

        if res.is_ok() {
            self.hitboxes = new_hitboxes;
        }
    }
}

#[allow(clippy::too_many_arguments)]
fn draw_button(
    ctx: &mut DrawCtx<'_>,
    x: f32,
    y: f32,
    w: f32,
    h: f32,
    radius: f32,
    bg: Rgba,
    border: Rgba,
    fg: Rgba,
    text: &str,
    font_sz: f32,
    semi_bold: bool,
    s: f32,
) {
    ctx.fill_rounded_rect(x, y, w, h, radius, bg);
    ctx.stroke_rounded_rect(x, y, w, h, radius, 1.0 * s, border);
    let (tw, th) = ctx.measure(None, semi_bold, font_sz, text, None);
    ctx.draw_text(
        None,
        semi_bold,
        font_sz,
        text,
        x + (w - tw) / 2.0,
        y + (h - th) / 2.0,
        fg,
        None,
    );
}

fn measure_badge(ctx: &mut DrawCtx<'_>, text: &str, s: f32) -> (f32, f32) {
    let (tw, th) = ctx.measure(None, true, 10.5 * s, text, None);
    ((tw + 12.0 * s).ceil(), (th + 2.0 * s).ceil())
}

#[allow(clippy::too_many_arguments)]
fn draw_badge(
    ctx: &mut DrawCtx<'_>,
    x: f32,
    y: f32,
    w: f32,
    h: f32,
    text: &str,
    bg: Rgba,
    fg: Rgba,
    s: f32,
) {
    ctx.fill_rounded_rect(x, y, w, h, 4.0 * s, bg);
    let (tw, th) = ctx.measure(None, true, 10.5 * s, text, None);
    ctx.draw_text(
        None,
        true,
        10.5 * s,
        text,
        x + (w - tw) / 2.0,
        y + (h - th) / 2.0,
        fg,
        None,
    );
}

fn draw_quota_row(ctx: &mut DrawCtx<'_>, x: f32, y: f32, w: f32, row: &QuotaRowData, s: f32) {
    let col_label_w = 46.0 * s;
    let col_pct_w = 38.0 * s;
    let col_cd_w = 54.0 * s;
    let bar_area_x = x + col_label_w + 4.0 * s;
    let bar_area_w = (w - col_label_w - col_pct_w - col_cd_w - 12.0 * s).max(20.0);
    let row_h = 16.0 * s;

    ctx.draw_text_ellipsis(None, false, 12.0 * s, &row.label, x, y, col_label_w, MUTED_COLOR);

    let bar_h = 6.0 * s;
    let bar_y = y + (row_h - bar_h) / 2.0;
    ctx.fill_rounded_rect(bar_area_x, bar_y, bar_area_w, bar_h, 3.0 * s, TRACK_COLOR);
    if let Some(p) = row.percentage {
        if p > 0 {
            let fill_w = (bar_area_w * (p as f32 / 100.0)).clamp(bar_h, bar_area_w);
            ctx.fill_rounded_rect(bar_area_x, bar_y, fill_w, bar_h, 3.0 * s, row.bar_color);
        }
    }

    let pct_x = x + col_label_w + 4.0 * s + bar_area_w + 8.0 * s;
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
    let (cw, _) = ctx.measure(None, false, 11.5 * s, &row.countdown, None);
    ctx.draw_text(
        None,
        false,
        11.5 * s,
        &row.countdown,
        cd_x + col_cd_w - cw,
        y,
        MUTED_COLOR,
        None,
    );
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

fn build_other_card(
    acc: &AccountQuotaState,
    now_ms: i64,
    switching_account_id: Option<&str>,
    color_levels: bool,
    s: f32,
) -> OtherAccountCardData {
    let badge = if acc.disabled {
        Some(("Disabled".to_string(), BAD_SOFT_COLOR, BAD_COLOR))
    } else if acc.is_forbidden {
        Some(("Restricted".to_string(), BAD_SOFT_COLOR, BAD_COLOR))
    } else if acc.is_stale {
        Some(("Stale".to_string(), WARN_SOFT_COLOR, WARN_COLOR))
    } else {
        acc.subscription_tier
            .as_deref()
            .map(str::trim)
            .filter(|v| !v.is_empty())
            .map(|t| (t.to_string(), ACCENT_SOFT_COLOR, ACCENT_COLOR))
    };

    let is_switching_this = switching_account_id == Some(acc.id.as_str());
    let can_switch = !acc.disabled && switching_account_id.is_none();
    let rows = build_rows(acc, now_ms, color_levels);
    let height = (16.0 * s + 20.0 * s + rows.len() as f32 * 20.0 * s).ceil();

    OtherAccountCardData {
        id: acc.id.clone(),
        email: acc.email.clone(),
        badge,
        show_switch: !acc.disabled,
        can_switch,
        switch_text: if is_switching_this {
            "Switching…".to_string()
        } else {
            "Switch".to_string()
        },
        rows,
        height,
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
    shadow_pad: i32,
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
    let card_w = win_w - shadow_pad * 2;
    let card_h = win_h - shadow_pad * 2;

    let min_x = wa.left + margin;
    let max_x = (wa.right - card_w - margin).max(min_x);
    let card_x = (((a.left + a.right) / 2) - card_w / 2).clamp(min_x, max_x);

    let min_y = wa.top + margin;
    let max_y = (wa.bottom - card_h - margin).max(min_y);
    let mut card_y = a.top - card_h - margin;
    if card_y < min_y {
        card_y = a.bottom + margin;
    }
    card_y = card_y.clamp(min_y, max_y);

    (card_x - shadow_pad, card_y - shadow_pad)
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
                    inner.render();
                }
            }
            WM_MOUSELEAVE => {
                let mut inner = rc.borrow_mut();
                inner.hovering_window = false;
                if inner.hovered_action.is_some() {
                    inner.hovered_action = None;
                    inner.render();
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
                    let ev = match act {
                        HitAction::OpenTokens => PopupEvent::OpenTokens,
                        HitAction::Refresh => PopupEvent::Refresh,
                        HitAction::SwitchAccount(id) => PopupEvent::SwitchAccount(id),
                    };
                    PENDING_POPUP_EVENTS.with(|q| q.borrow_mut().push(ev));
                }
                return 0;
            }
            WM_MOUSEWHEEL => {
                let delta = ((w >> 16) as i16) as f32 / 120.0;
                let mut inner = rc.borrow_mut();
                if inner.max_scroll > 0.0 {
                    let s = inner.scale() as f32;
                    let next = (inner.scroll_offset - delta * 36.0 * s).clamp(0.0, inner.max_scroll);
                    if (next - inner.scroll_offset).abs() > 0.5 {
                        inner.scroll_offset = next;
                        inner.render();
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
    fn positions_popup_above_or_below_within_bounds() {
        let anchor = AnchorRect {
            left: 1400,
            top: 1030,
            right: 1580,
            bottom: 1078,
            scale: 1.0,
        };
        let (x, y) = compute_window_position(Some(&anchor), 1.0, 368, 260, 6);
        assert!(x >= 0);
        assert!(y < 1030);
    }
}
