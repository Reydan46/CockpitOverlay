use std::cell::RefCell;
use std::collections::HashMap;
use std::rc::Rc;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::Mutex;
use windows_sys::Win32::Foundation::{HWND, LPARAM, LRESULT, POINT, RECT, WPARAM};
use windows_sys::Win32::Graphics::Gdi::ScreenToClient;
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::System::Registry::{
    RegCloseKey, RegOpenKeyExW, RegQueryValueExW, HKEY, HKEY_CURRENT_USER, KEY_READ, REG_DWORD,
};
use windows_sys::Win32::UI::Controls::WM_MOUSELEAVE;
use windows_sys::Win32::UI::HiDpi::GetDpiForWindow;
use windows_sys::Win32::UI::Input::KeyboardAndMouse::{
    GetCapture, ReleaseCapture, SetCapture, TrackMouseEvent, TME_LEAVE, TRACKMOUSEEVENT,
};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    CreateWindowExW, DefWindowProcW, DestroyWindow, FindWindowExW, FindWindowW, GetCursorPos,
    GetSystemMetrics, GetWindowLongPtrW, GetWindowRect, IsWindow, LoadCursorW, RegisterClassExW,
    SetCursor, SetParent, SetWindowLongPtrW, SetWindowPos, ShowWindow, GWL_EXSTYLE, GWL_STYLE,
    HTCLIENT, HWND_TOPMOST, IDC_HAND, IDC_SIZEWE, MA_NOACTIVATE, SM_CXDRAG, SWP_NOACTIVATE,
    SWP_NOSIZE, SW_SHOWNA, WM_CAPTURECHANGED, WM_LBUTTONDOWN, WM_LBUTTONUP, WM_MOUSEACTIVATE,
    WM_MOUSEMOVE, WM_RBUTTONDOWN, WM_RBUTTONUP, WM_SETCURSOR, WNDCLASSEXW, WS_CHILD,
    WS_CLIPSIBLINGS, WS_EX_LAYERED, WS_EX_NOACTIVATE, WS_EX_TOOLWINDOW, WS_EX_TOPMOST, WS_POPUP,
};

use crate::config::{
    self, OverlayConfig, BAR_TIME_ALIGN_CENTER, BAR_TIME_ALIGN_RIGHT,
    DEFAULT_WIDGET_BAR_HEIGHT, DEFAULT_WIDGET_FONT_SCALE, MAX_WIDGET_BAR_HEIGHT,
    MAX_WIDGET_BAR_WIDTH, MAX_WIDGET_FONT_SCALE, MAX_WIDGET_GAP, MAX_WIDGET_ICON_SIZE,
    MAX_WIDGET_PADDING_X, MIN_WIDGET_BAR_HEIGHT, MIN_WIDGET_BAR_WIDTH, MIN_WIDGET_FONT_SCALE,
    MIN_WIDGET_GAP, MIN_WIDGET_ICON_SIZE, MIN_WIDGET_PADDING_X, WIDGET_STYLE_BARS,
};
use crate::d2d_renderer::{D2dRenderer, DrawCtx, Rgba};
use crate::ipc::{ActiveSessionContext, ConnectionState, OverlaySnapshot, ProviderKind};
use crate::reset_time::{format_compact, now_utc_ms, parse_reset_time};
use crate::taskbar_discovery::{TaskbarTarget, WinRect};

const CLASS_NAME: &str = "CockpitOverlayTaskbarWidget";
const PERSONALIZE_REG_PATH: &str = r"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize";

static CLASS_REGISTERED: AtomicBool = AtomicBool::new(false);
static THEME_CACHE: Mutex<Option<bool>> = Mutex::new(None);

#[derive(Debug, Clone)]
pub enum WidgetEvent {
    Clicked,
    RightMouseDown,
    RightClicked { device_name: String },
    HoverEntered { device_name: String },
    HoverLeft { device_name: String },
    Moved {
        device_name: String,
        is_primary: bool,
        offset: i32,
    },
}

thread_local! {
    static WIDGET_INSTANCES: RefCell<HashMap<isize, Rc<RefCell<WidgetInner>>>> = RefCell::new(HashMap::new());
    static PENDING_EVENTS: RefCell<Vec<WidgetEvent>> = const { RefCell::new(Vec::new()) };
}

pub fn drain_widget_events() -> Vec<WidgetEvent> {
    PENDING_EVENTS.with(|q| std::mem::take(&mut *q.borrow_mut()))
}

pub fn invalidate_theme_cache() {
    if let Ok(mut guard) = THEME_CACHE.lock() {
        *guard = None;
    }
}

fn light_taskbar() -> bool {
    if let Ok(guard) = THEME_CACHE.lock() {
        if let Some(val) = *guard {
            return val;
        }
    }

    let mut is_light = false;
    let subkey = to_wide(PERSONALIZE_REG_PATH);
    let val_name = to_wide("SystemUsesLightTheme");
    let mut hkey: HKEY = std::ptr::null_mut();
    unsafe {
        if RegOpenKeyExW(HKEY_CURRENT_USER, subkey.as_ptr(), 0, KEY_READ, &mut hkey) == 0
            && !hkey.is_null()
        {
            let mut reg_type = 0u32;
            let mut data = 0u32;
            let mut size = std::mem::size_of::<u32>() as u32;
            if RegQueryValueExW(
                hkey,
                val_name.as_ptr(),
                std::ptr::null_mut(),
                &mut reg_type,
                &mut data as *mut u32 as *mut u8,
                &mut size,
            ) == 0
                && reg_type == REG_DWORD
            {
                is_light = data == 1;
            }
            RegCloseKey(hkey);
        }
    }

    if let Ok(mut guard) = THEME_CACHE.lock() {
        *guard = Some(is_light);
    }
    is_light
}

#[derive(Debug, Clone)]
pub struct WidgetProviderSection {
    pub provider: ProviderKind,
    pub title: String,
    pub snapshot: OverlaySnapshot,
    pub session_context: Option<ActiveSessionContext>,
    pub is_placeholder: bool,
}

impl WidgetProviderSection {
    fn starting_antigravity() -> Self {
        Self {
            provider: ProviderKind::Antigravity,
            title: "Antigravity".to_string(),
            snapshot: OverlaySnapshot {
                state: ConnectionState::Connecting,
                server_version: None,
                status_message: None,
                last_synced_at: None,
                active_account: None,
                other_accounts: Vec::new(),
            },
            session_context: None,
            is_placeholder: false,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
struct SectionRenderKey {
    provider: ProviderKind,
    is_placeholder: bool,
    show_icon: bool,
    show_quota: bool,
    five_hour_pct: Option<i32>,
    five_hour_text: String,
    weekly_pct: Option<i32>,
    weekly_text: String,
    is_stale: bool,
    show_context_bar: bool,
    context_fill_permille: i32,
    offline_title: String,
    offline_subtitle: String,
    offline_sub_argb: u32,
}

#[derive(Debug, Clone, PartialEq, Eq)]
struct RenderStateKey {
    scale_milli: i32,
    light: bool,
    hover: bool,
    color_levels: bool,
    widget_style: String,
    show_icon: bool,
    show_bar_labels: bool,
    show_bar_percent: bool,
    bar_time_align: String,
    widget_font: String,
    font_scale_centi: i32,
    padding_x: i32,
    element_gap: i32,
    bar_width: i32,
    bar_height_deci: i32,
    icon_size: i32,
    sections: Vec<SectionRenderKey>,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum RenderAction {
    Skip,
    MoveOnly,
    FullRender,
}

#[derive(Debug, Clone)]
pub struct WidgetAppearance {
    pub pinned: bool,
    pub fixed_position: bool,
    pub color_levels: bool,
    pub show_context_bar: bool,
    pub widget_style: String,
    pub show_icon: bool,
    pub show_bar_labels: bool,
    pub show_bar_percent: bool,
    pub bar_time_align: String,
    pub widget_font: Option<String>,
    pub font_scale: f64,
    pub padding_x: i32,
    pub element_gap: i32,
    pub bar_width: i32,
    pub bar_height: f64,
    pub icon_size: i32,
}

impl From<&OverlayConfig> for WidgetAppearance {
    fn from(c: &OverlayConfig) -> Self {
        Self {
            pinned: c.widget_pinned,
            fixed_position: c.widget_fixed_position,
            color_levels: c.color_levels,
            show_context_bar: c.context_bar,
            widget_style: c.widget_style.clone(),
            show_icon: c.widget_show_icon,
            show_bar_labels: c.widget_show_bar_labels,
            show_bar_percent: c.widget_show_bar_percent,
            bar_time_align: c.widget_bar_time_align.clone(),
            widget_font: c.widget_font.clone(),
            font_scale: c.widget_font_scale,
            padding_x: c.widget_padding_x,
            element_gap: c.widget_gap,
            bar_width: c.widget_bar_width,
            bar_height: c.widget_bar_height,
            icon_size: c.widget_icon_size,
        }
    }
}

struct WidgetInner {
    renderer: Rc<RefCell<D2dRenderer>>,
    device_name: String,
    is_primary: bool,
    taskbar: isize,
    hwnd: isize,
    child: bool,
    offset: i32,
    appearance: WidgetAppearance,
    sections: Vec<WidgetProviderSection>,
    hover: bool,
    pressed: bool,
    dragging: bool,
    press_x: i32,
    press_offset: i32,
    last_w: i32,
    tray_left: i32,
    bar_left: i32,
    bar_right: i32,
    screen_rect: WinRect,
    last_render_state: Option<RenderStateKey>,
    last_content_w: i32,
    last_rendered_x: i32,
    last_rendered_y: i32,
    last_rendered_w: i32,
    last_rendered_h: i32,
}

pub struct TaskbarWidget {
    inner: Rc<RefCell<WidgetInner>>,
}

impl TaskbarWidget {
    pub fn new(
        renderer: Rc<RefCell<D2dRenderer>>,
        target: &TaskbarTarget,
        offset: i32,
        appearance: WidgetAppearance,
    ) -> Self {
        ensure_class_registered();

        let inner = Rc::new(RefCell::new(WidgetInner {
            renderer,
            device_name: target.device_name.clone(),
            is_primary: target.is_primary,
            taskbar: target.taskbar_hwnd,
            hwnd: 0,
            child: false,
            offset: offset.max(0),
            appearance,
            sections: Vec::new(),
            hover: false,
            pressed: false,
            dragging: false,
            press_x: 0,
            press_offset: 0,
            last_w: 0,
            tray_left: 0,
            bar_left: 0,
            bar_right: 0,
            screen_rect: WinRect::default(),
            last_render_state: None,
            last_content_w: 0,
            last_rendered_x: i32::MIN,
            last_rendered_y: i32::MIN,
            last_rendered_w: 0,
            last_rendered_h: 0,
        }));

        attach_widget(&inner);
        Self { inner }
    }

    pub fn device_name(&self) -> String {
        self.inner.borrow().device_name.clone()
    }

    pub fn is_primary(&self) -> bool {
        self.inner.borrow().is_primary
    }

    pub fn screen_rect(&self) -> WinRect {
        self.inner.borrow().screen_rect
    }

    pub fn current_scale(&self) -> f64 {
        self.inner.borrow().scale()
    }

    pub fn set_offset(&self, offset: i32) {
        self.inner.borrow_mut().offset = offset.max(0);
    }

    pub fn set_appearance(&self, appearance: WidgetAppearance) {
        self.inner.borrow_mut().appearance = appearance;
    }

    pub fn convert_offset_for_mode(&self, to_fixed: bool) -> i32 {
        let mut inner = self.inner.borrow_mut();
        if inner.bar_right == 0 && inner.tray_left == 0 && inner.last_content_w > 0 {
            let w = inner.last_content_w;
            let _ = inner.bounds(w);
        }
        let s = inner.scale();
        convert_offset_for_anchor_mode(
            inner.offset,
            inner.bar_right,
            inner.tray_left,
            s,
            to_fixed,
        )
    }

    pub fn centered_offset(&self) -> i32 {
        let mut inner = self.inner.borrow_mut();
        let w = inner.last_w.max(inner.last_content_w);
        if inner.bar_right == 0 && inner.bar_left == 0 && w > 0 {
            let _ = inner.bounds(w);
        }
        let s = inner.scale();
        compute_centered_offset(
            inner.bar_left,
            inner.bar_right,
            inner.tray_left,
            w,
            s,
            inner.appearance.fixed_position,
        )
    }

    pub fn update_target(&self, target: &TaskbarTarget) {
        let mut need_attach = false;
        {
            let mut inner = self.inner.borrow_mut();
            inner.is_primary = target.is_primary;
            if inner.taskbar != target.taskbar_hwnd {
                inner.taskbar = target.taskbar_hwnd;
                need_attach = true;
            }
        }
        if need_attach {
            attach_widget(&self.inner);
        }
    }

    pub fn ensure_attached(&self) {
        let mut need_attach = false;
        {
            let inner = self.inner.borrow();
            if inner.hwnd == 0
                || unsafe { IsWindow(inner.hwnd as _) } == 0
                || inner.taskbar == 0
                || unsafe { IsWindow(inner.taskbar as _) } == 0
            {
                need_attach = true;
            }
        }
        if need_attach {
            attach_widget(&self.inner);
        }
    }

    pub fn update(&self, sections: Vec<WidgetProviderSection>) {
        {
            let mut inner = self.inner.borrow_mut();
            inner.sections = sections;
            if inner.dragging {
                return;
            }
        }
        self.render();
    }

    pub fn render(&self) {
        self.inner.borrow_mut().render();
    }
}

impl Drop for TaskbarWidget {
    fn drop(&mut self) {
        let hwnd = {
            let mut inner = self.inner.borrow_mut();
            let h = inner.hwnd;
            inner.hwnd = 0;
            h
        };
        if hwnd != 0 {
            WIDGET_INSTANCES.with(|map| {
                map.borrow_mut().remove(&hwnd);
            });
            unsafe {
                DestroyWindow(hwnd as _);
            }
        }
    }
}

fn attach_widget(inner_rc: &Rc<RefCell<WidgetInner>>) {
    let old_hwnd = {
        let mut inner = inner_rc.borrow_mut();
        let old = inner.hwnd;
        inner.hwnd = 0;
        if inner.taskbar == 0 || unsafe { IsWindow(inner.taskbar as _) } == 0 {
            if inner.is_primary {
                let cls = to_wide("Shell_TrayWnd");
                inner.taskbar = unsafe { FindWindowW(cls.as_ptr(), std::ptr::null()) } as isize;
            } else {
                return;
            }
        }
        old
    };

    if old_hwnd != 0 {
        WIDGET_INSTANCES.with(|map| {
            map.borrow_mut().remove(&old_hwnd);
        });
        unsafe {
            DestroyWindow(old_hwnd as _);
        }
    }

    let cls = to_wide(CLASS_NAME);
    let title = to_wide("CockpitOverlay");
    let hinst = unsafe { GetModuleHandleW(std::ptr::null()) };
    let hwnd = unsafe {
        CreateWindowExW(
            WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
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
    };
    if hwnd.is_null() {
        return;
    }

    let hwnd_val = hwnd as isize;
    let tb = inner_rc.borrow().taskbar;
    let mut is_child = false;
    if tb != 0 {
        let style = unsafe { GetWindowLongPtrW(hwnd, GWL_STYLE) };
        let child_style =
            (style & !(WS_POPUP as isize)) | (WS_CHILD as isize) | (WS_CLIPSIBLINGS as isize);
        unsafe {
            SetWindowLongPtrW(hwnd, GWL_STYLE, child_style);
        }
        let parented = unsafe { SetParent(hwnd, tb as _) };
        is_child = !parented.is_null();
        if !is_child {
            unsafe {
                SetWindowLongPtrW(hwnd, GWL_STYLE, style);
                let ex = GetWindowLongPtrW(hwnd, GWL_EXSTYLE);
                SetWindowLongPtrW(hwnd, GWL_EXSTYLE, ex | (WS_EX_TOPMOST as isize));
            }
        }
    }

    WIDGET_INSTANCES.with(|map| {
        map.borrow_mut().insert(hwnd_val, Rc::clone(inner_rc));
    });

    {
        let mut inner = inner_rc.borrow_mut();
        inner.hwnd = hwnd_val;
        inner.child = is_child;
        inner.last_render_state = None;
        inner.last_content_w = 0;
        inner.last_rendered_x = i32::MIN;
        inner.last_rendered_y = i32::MIN;
        inner.last_rendered_w = 0;
        inner.last_rendered_h = 0;
        inner.render();
    }

    unsafe {
        ShowWindow(hwnd, SW_SHOWNA);
    }
}

impl WidgetInner {
    fn scale(&self) -> f64 {
        if self.hwnd != 0 {
            let dpi = unsafe { GetDpiForWindow(self.hwnd as _) };
            if dpi > 0 {
                return dpi as f64 / 96.0;
            }
        }
        1.0
    }

    fn bounds(&mut self, content_w: i32) -> (i32, i32, i32, i32) {
        let s = self.scale();
        if self.taskbar == 0 {
            return (0, 0, content_w, (40.0 * s) as i32);
        }
        let mut tb: RECT = unsafe { std::mem::zeroed() };
        if unsafe { GetWindowRect(self.taskbar as _, &mut tb) } == 0 {
            return (0, 0, content_w, (40.0 * s) as i32);
        }

        let tb_h = (tb.bottom - tb.top).max(0);
        let h = tb_h.min((48.0 * s) as i32);

        let right = if self.is_primary {
            let tray_cls = to_wide("TrayNotifyWnd");
            let tray = unsafe {
                FindWindowExW(
                    self.taskbar as _,
                    std::ptr::null_mut(),
                    tray_cls.as_ptr(),
                    std::ptr::null(),
                )
            };
            let mut tr: RECT = unsafe { std::mem::zeroed() };
            if !tray.is_null() && unsafe { GetWindowRect(tray, &mut tr) } != 0 {
                tr.left
            } else {
                tb.right - (300.0 * s) as i32
            }
        } else {
            let clk_cls = to_wide("ClockButton");
            let clock = unsafe {
                FindWindowExW(
                    self.taskbar as _,
                    std::ptr::null_mut(),
                    clk_cls.as_ptr(),
                    std::ptr::null(),
                )
            };
            let mut cr: RECT = unsafe { std::mem::zeroed() };
            if !clock.is_null()
                && unsafe { GetWindowRect(clock, &mut cr) } != 0
                && cr.left > tb.left
                && cr.left < tb.right
            {
                cr.left
            } else {
                tb.right - (84.0 * s) as i32
            }
        };

        self.tray_left = right;
        self.bar_left = tb.left;
        self.bar_right = tb.right;

        let x = compute_widget_x(
            tb.left,
            tb.right,
            right,
            content_w,
            self.offset,
            s,
            self.appearance.fixed_position,
        );
        let y = tb.top + (tb_h - h) / 2;
        (x, y, content_w, h)
    }

    fn render(&mut self) {
        if self.hwnd == 0 {
            return;
        }

        let s = self.scale();
        let light = light_taskbar();
        let fg = if light {
            Rgba::rgb(0x11, 0x18, 0x27)
        } else {
            Rgba::rgb(0xF8, 0xFA, 0xFC)
        };
        let secondary = if light {
            Rgba::rgb(0x4B, 0x55, 0x63)
        } else {
            Rgba::rgb(0xD6, 0xDC, 0xE8)
        };
        let muted = if light {
            Rgba::rgb(0x6B, 0x72, 0x80)
        } else {
            Rgba::rgb(0x94, 0xA3, 0xB8)
        };

        let fs = if !self.appearance.font_scale.is_finite() || self.appearance.font_scale <= 0.0 {
            DEFAULT_WIDGET_FONT_SCALE
        } else {
            ((self
                .appearance
                .font_scale
                .clamp(MIN_WIDGET_FONT_SCALE, MAX_WIDGET_FONT_SCALE)
                * 100.0)
                .round())
                / 100.0
        };
        let pad_x = self
            .appearance
            .padding_x
            .clamp(MIN_WIDGET_PADDING_X, MAX_WIDGET_PADDING_X);
        let gap = self
            .appearance
            .element_gap
            .clamp(MIN_WIDGET_GAP, MAX_WIDGET_GAP);
        let bar_w_cfg = self
            .appearance
            .bar_width
            .clamp(MIN_WIDGET_BAR_WIDTH, MAX_WIDGET_BAR_WIDTH);
        let bar_h_cfg =
            if !self.appearance.bar_height.is_finite() || self.appearance.bar_height <= 0.0 {
                DEFAULT_WIDGET_BAR_HEIGHT
            } else {
                ((self
                    .appearance
                    .bar_height
                    .clamp(MIN_WIDGET_BAR_HEIGHT, MAX_WIDGET_BAR_HEIGHT)
                    * 10.0)
                    .round())
                    / 10.0
            };
        let icon_sz_cfg = self
            .appearance
            .icon_size
            .clamp(MIN_WIDGET_ICON_SIZE, MAX_WIDGET_ICON_SIZE);
        let style_norm = OverlayConfig::normalize_widget_style(Some(&self.appearance.widget_style));
        let align_norm =
            OverlayConfig::normalize_bar_time_align(Some(&self.appearance.bar_time_align));
        let font_norm = self
            .appearance
            .widget_font
            .as_deref()
            .map(str::trim)
            .filter(|v| !v.is_empty())
            .map(|v| v.to_string());

        let is_starting = self.sections.is_empty();
        let raw_sections: Vec<WidgetProviderSection> = if is_starting {
            vec![WidgetProviderSection::starting_antigravity()]
        } else {
            self.sections.clone()
        };
        let section_count = raw_sections.len();

        let now_ms = now_utc_ms();
        let mut section_keys = Vec::with_capacity(section_count);
        for sec in &raw_sections {
            let sec_show_icon =
                effective_show_icon(self.appearance.show_icon, section_count, sec.is_placeholder);
            let show_quota = !is_starting
                && !sec.is_placeholder
                && sec.snapshot.state == ConnectionState::Connected
                && sec.snapshot.active_account.is_some();

            if show_quota {
                let active = sec.snapshot.active_account.as_ref().unwrap();
                let t5 = active
                    .five_hour
                    .as_ref()
                    .map(|w| format_compact(parse_reset_time(w.reset_at.as_deref()), now_ms))
                    .unwrap_or_else(|| "—".to_string());
                let tw = active
                    .weekly
                    .as_ref()
                    .map(|w| format_compact(parse_reset_time(w.reset_at.as_deref()), now_ms))
                    .unwrap_or_else(|| "—".to_string());

                let draw_ctx = sec.provider == ProviderKind::Antigravity
                    && self.appearance.show_context_bar
                    && sec
                        .session_context
                        .as_ref()
                        .map(|c| c.context_tokens > 0)
                        .unwrap_or(false);
                let ctx_permille = if draw_ctx {
                    (sec.session_context
                        .as_ref()
                        .unwrap()
                        .fill_percent
                        .clamp(0.0, 100.0)
                        * 10.0)
                        .round() as i32
                } else {
                    0
                };

                section_keys.push(SectionRenderKey {
                    provider: sec.provider,
                    is_placeholder: false,
                    show_icon: sec_show_icon,
                    show_quota: true,
                    five_hour_pct: active.five_hour.as_ref().map(|w| w.percentage),
                    five_hour_text: t5,
                    weekly_pct: active.weekly.as_ref().map(|w| w.percentage),
                    weekly_text: tw,
                    is_stale: active.is_stale,
                    show_context_bar: draw_ctx,
                    context_fill_permille: ctx_permille,
                    offline_title: String::new(),
                    offline_subtitle: String::new(),
                    offline_sub_argb: 0,
                });
            } else {
                let (ot, os, oc) = offline_lines_for_section(
                    if is_starting {
                        None
                    } else {
                        Some(&sec.snapshot)
                    },
                    Some(&sec.title),
                    light,
                    secondary,
                    muted,
                );
                let argb = ((oc.a as u32) << 24)
                    | ((oc.r as u32) << 16)
                    | ((oc.g as u32) << 8)
                    | (oc.b as u32);
                section_keys.push(SectionRenderKey {
                    provider: sec.provider,
                    is_placeholder: sec.is_placeholder,
                    show_icon: sec_show_icon,
                    show_quota: false,
                    five_hour_pct: None,
                    five_hour_text: String::new(),
                    weekly_pct: None,
                    weekly_text: String::new(),
                    is_stale: false,
                    show_context_bar: false,
                    context_fill_permille: 0,
                    offline_title: ot,
                    offline_subtitle: os,
                    offline_sub_argb: argb,
                });
            }
        }

        let state_key = RenderStateKey {
            scale_milli: (s * 1000.0).round() as i32,
            light,
            hover: self.hover,
            color_levels: self.appearance.color_levels,
            widget_style: style_norm.clone(),
            show_icon: self.appearance.show_icon,
            show_bar_labels: self.appearance.show_bar_labels,
            show_bar_percent: self.appearance.show_bar_percent,
            bar_time_align: align_norm.clone(),
            widget_font: font_norm.clone().unwrap_or_default().to_ascii_lowercase(),
            font_scale_centi: (fs * 100.0).round() as i32,
            padding_x: pad_x,
            element_gap: gap,
            bar_width: bar_w_cfg,
            bar_height_deci: (bar_h_cfg * 10.0).round() as i32,
            icon_size: icon_sz_cfg,
            sections: section_keys.clone(),
        };

        if self.last_render_state.as_ref() == Some(&state_key) && self.last_content_w > 0 {
            let (x, y, w, h) = self.bounds(self.last_content_w);
            if w <= 0 || h <= 0 {
                return;
            }
            let action = if self.last_rendered_w != w || self.last_rendered_h != h {
                RenderAction::FullRender
            } else if self.last_rendered_x != x || self.last_rendered_y != y {
                RenderAction::MoveOnly
            } else {
                RenderAction::Skip
            };

            match action {
                RenderAction::Skip => return,
                RenderAction::MoveOnly => {
                    self.last_w = w;
                    self.screen_rect = WinRect {
                        left: x,
                        top: y,
                        right: x + w,
                        bottom: y + h,
                    };
                    self.last_rendered_x = x;
                    self.last_rendered_y = y;

                    let mut pos = POINT { x, y };
                    if self.child && self.taskbar != 0 {
                        unsafe {
                            ScreenToClient(self.taskbar as _, &mut pos);
                        }
                    }
                    unsafe {
                        SetWindowPos(
                            self.hwnd as _,
                            if self.child {
                                std::ptr::null_mut()
                            } else {
                                HWND_TOPMOST
                            },
                            pos.x,
                            pos.y,
                            w,
                            h,
                            SWP_NOSIZE | SWP_NOACTIVATE,
                        );
                    }
                    return;
                }
                RenderAction::FullRender => {}
            }
        }

        let font_opt = font_norm.as_deref();
        let pad_x_px = (pad_x as f64 * s) as f32;
        let icon_size = (icon_sz_cfg as f64 * s).round() as f32;
        let icon_gap = (gap as f64 * 0.7 * s) as f32;
        let show_labels = self.appearance.show_bar_labels;
        let show_pct = self.appearance.show_bar_percent;
        let label_sz = (11.0 * s * fs) as f32;
        let bar_pct_sz = (11.5 * s * fs) as f32;
        let bar_time_sz = (11.5 * s * fs) as f32;
        let classic_pct_sz = (15.0 * s * fs) as f32;
        let classic_time_sz = (12.0 * s * fs) as f32;
        let offline_title_sz = (13.0 * s * fs) as f32;
        let offline_sub_sz = (11.5 * s * fs) as f32;

        let prepared: Vec<PreparedSection> = {
            let mut r = self.renderer.borrow_mut();
            let mut out = Vec::with_capacity(section_count);

            for (sec, sk) in raw_sections.iter().zip(section_keys.iter()) {
                let icon_block_w = if sk.show_icon {
                    icon_size + icon_gap
                } else {
                    0.0
                };

                if sk.show_quota {
                    let ctx_fill = sec
                        .session_context
                        .as_ref()
                        .map(|c| c.fill_percent)
                        .unwrap_or(0.0);
                    if style_norm == WIDGET_STYLE_BARS {
                        let label_w = if show_labels {
                            r.measure_text(font_opt, false, label_sz, "5h", None)
                                .0
                                .max(r.measure_text(font_opt, false, label_sz, "7d", None).0)
                        } else {
                            0.0
                        };
                        let label_to_bar_gap = if show_labels {
                            (gap as f64 * 0.6 * s) as f32
                        } else {
                            0.0
                        };
                        let bar_w = (bar_w_cfg as f64 * s).round() as f32;
                        let bar_h = (bar_h_cfg * s).round().max(3.0) as f32;
                        let bar_to_time_gap = (gap as f64 * 0.7 * s) as f32;
                        let pct_w = if show_pct {
                            r.measure_text(font_opt, true, bar_pct_sz, "100%", None).0
                        } else {
                            0.0
                        };
                        let pct_to_time_gap = if show_pct {
                            (gap as f64 * 0.6 * s) as f32
                        } else {
                            0.0
                        };
                        let time_w = r
                            .measure_text(font_opt, false, bar_time_sz, "6d23h", None)
                            .0
                            .max(
                                r.measure_text(font_opt, false, bar_time_sz, &sk.five_hour_text, None)
                                    .0,
                            )
                            .max(
                                r.measure_text(font_opt, false, bar_time_sz, &sk.weekly_text, None)
                                    .0,
                            );

                        let width = icon_block_w
                            + label_w
                            + label_to_bar_gap
                            + bar_w
                            + bar_to_time_gap
                            + pct_w
                            + pct_to_time_gap
                            + time_w;

                        out.push(PreparedSection {
                            provider: sec.provider,
                            show_icon: sk.show_icon,
                            width,
                            kind: PreparedKind::Bars {
                                fh_pct: sk.five_hour_pct,
                                t5: sk.five_hour_text.clone(),
                                wk_pct: sk.weekly_pct,
                                tw: sk.weekly_text.clone(),
                                is_stale: sk.is_stale,
                                draw_ctx_bar: sk.show_context_bar,
                                ctx_fill,
                                metric: PreparedBarMetric {
                                    label_w,
                                    label_to_bar_gap,
                                    bar_w,
                                    bar_h,
                                    bar_to_time_gap,
                                    pct_w,
                                    pct_to_time_gap,
                                    time_w,
                                },
                            },
                        });
                    } else {
                        let col_gap = (gap as f64 * s) as f32;
                        let inner_sep_w = (s.round()).max(1.0) as f32;
                        let pct_res = r.measure_text(font_opt, true, classic_pct_sz, "100%", None).0;
                        let col1_w = pct_res
                            .max(
                                r.measure_text(font_opt, false, classic_time_sz, "23h59m", None)
                                    .0,
                            )
                            .max(
                                r.measure_text(
                                    font_opt,
                                    false,
                                    classic_time_sz,
                                    &sk.five_hour_text,
                                    None,
                                )
                                .0,
                            );
                        let col2_w = pct_res
                            .max(
                                r.measure_text(font_opt, false, classic_time_sz, "6d23h", None)
                                    .0,
                            )
                            .max(
                                r.measure_text(
                                    font_opt,
                                    false,
                                    classic_time_sz,
                                    &sk.weekly_text,
                                    None,
                                )
                                .0,
                            );

                        let width =
                            icon_block_w + col1_w + col_gap + inner_sep_w + col_gap + col2_w;

                        out.push(PreparedSection {
                            provider: sec.provider,
                            show_icon: sk.show_icon,
                            width,
                            kind: PreparedKind::Classic {
                                fh_pct: sk.five_hour_pct,
                                t5: sk.five_hour_text.clone(),
                                wk_pct: sk.weekly_pct,
                                tw: sk.weekly_text.clone(),
                                is_stale: sk.is_stale,
                                draw_ctx_bar: sk.show_context_bar,
                                ctx_fill,
                                metric: PreparedClassicMetric {
                                    col1_w,
                                    col2_w,
                                    col_gap,
                                    sep_w: inner_sep_w,
                                },
                            },
                        });
                    }
                } else {
                    let w1 = r
                        .measure_text(font_opt, true, offline_title_sz, &sk.offline_title, None)
                        .0;
                    let w2 = r
                        .measure_text(font_opt, false, offline_sub_sz, &sk.offline_subtitle, None)
                        .0;
                    let min_text_w = if section_count > 1 {
                        64.0 * s as f32
                    } else {
                        (92.0 * s as f32 - pad_x_px * 2.0).max(64.0 * s as f32)
                    };
                    let width = icon_block_w + w1.max(w2).max(min_text_w);
                    let a = ((sk.offline_sub_argb >> 24) & 0xFF) as u8;
                    let cr = ((sk.offline_sub_argb >> 16) & 0xFF) as u8;
                    let cg = ((sk.offline_sub_argb >> 8) & 0xFF) as u8;
                    let cb = (sk.offline_sub_argb & 0xFF) as u8;
                    out.push(PreparedSection {
                        provider: sec.provider,
                        show_icon: sk.show_icon,
                        width,
                        kind: PreparedKind::Offline {
                            title: sk.offline_title.clone(),
                            subtitle: sk.offline_subtitle.clone(),
                            sub_color: Rgba::rgba(a, cr, cg, cb),
                        },
                    });
                }
            }
            out
        };

        let section_widths: Vec<f32> = prepared.iter().map(|sec| sec.width).collect();
        let section_gap = (gap as f64 * 1.15 * s).round() as f32;
        let strip_sep_w = (s.round()).max(1.0) as f32;
        let strip = compute_strip_layout(&section_widths, pad_x_px, section_gap, strip_sep_w);
        let content_w = strip.total_w;
        let (x, y, w, h) = self.bounds(content_w);
        if w <= 0 || h <= 0 {
            return;
        }
        self.last_w = w;
        self.screen_rect = WinRect {
            left: x,
            top: y,
            right: x + w,
            bottom: y + h,
        };

        let hover = self.hover;
        let color_levels = self.appearance.color_levels;
        let res = self.renderer.borrow_mut().render_and_commit(
            self.hwnd,
            self.taskbar,
            self.child,
            x,
            y,
            w,
            h,
            |ctx| {
                draw_frame_background(ctx, s as f32, light, hover, w as f32, h as f32);

                for (sec, &sec_x) in prepared.iter().zip(strip.section_xs.iter()) {
                    let icon_block_w = if sec.show_icon {
                        icon_size + icon_gap
                    } else {
                        0.0
                    };
                    match &sec.kind {
                        PreparedKind::Bars {
                            fh_pct,
                            t5,
                            wk_pct,
                            tw,
                            is_stale,
                            draw_ctx_bar,
                            ctx_fill,
                            metric,
                        } => {
                            if sec.show_icon {
                                let ctx_reserve = if *draw_ctx_bar {
                                    (5.0 * s).max(4.5) as f32
                                } else {
                                    0.0
                                };
                                let icon_y = (((h as f32 - ctx_reserve) - icon_size) / 2.0).round();
                                ctx.draw_provider_icon(
                                    sec.provider,
                                    sec_x.round(),
                                    icon_y,
                                    icon_size,
                                    fg,
                                );
                            }

                            let mid1 = h as f32 * if *draw_ctx_bar { 0.27 } else { 0.30 };
                            let mid2 = h as f32 * if *draw_ctx_bar { 0.65 } else { 0.72 };
                            let label_x = (sec_x + icon_block_w).round();
                            let bar_x = (label_x + metric.label_w + metric.label_to_bar_gap).round();
                            let pct_x = (bar_x + metric.bar_w + metric.bar_to_time_gap).round();
                            let time_x = (pct_x + metric.pct_w + metric.pct_to_time_gap).round();

                            draw_quota_bar_row(
                                ctx,
                                font_opt,
                                label_x,
                                bar_x,
                                metric.bar_w,
                                metric.bar_h,
                                pct_x,
                                metric.pct_w,
                                time_x,
                                metric.time_w,
                                mid1,
                                label_sz,
                                bar_pct_sz,
                                bar_time_sz,
                                light,
                                color_levels,
                                show_labels,
                                show_pct,
                                &align_norm,
                                fg,
                                secondary,
                                muted,
                                "5h",
                                *fh_pct,
                                t5,
                                *is_stale,
                            );
                            draw_quota_bar_row(
                                ctx,
                                font_opt,
                                label_x,
                                bar_x,
                                metric.bar_w,
                                metric.bar_h,
                                pct_x,
                                metric.pct_w,
                                time_x,
                                metric.time_w,
                                mid2,
                                label_sz,
                                bar_pct_sz,
                                bar_time_sz,
                                light,
                                color_levels,
                                show_labels,
                                show_pct,
                                &align_norm,
                                fg,
                                secondary,
                                muted,
                                "7d",
                                *wk_pct,
                                tw,
                                *is_stale,
                            );

                            if *draw_ctx_bar {
                                draw_context_progress_bar(
                                    ctx,
                                    s as f32,
                                    light,
                                    color_levels,
                                    h as f32,
                                    sec_x,
                                    sec.width,
                                    *ctx_fill,
                                );
                            }
                        }
                        PreparedKind::Classic {
                            fh_pct,
                            t5,
                            wk_pct,
                            tw,
                            is_stale,
                            draw_ctx_bar,
                            ctx_fill,
                            metric,
                        } => {
                            if sec.show_icon {
                                let ctx_reserve = if *draw_ctx_bar {
                                    (5.0 * s).max(4.5) as f32
                                } else {
                                    0.0
                                };
                                let icon_y = (((h as f32 - ctx_reserve) - icon_size) / 2.0).round();
                                ctx.draw_provider_icon(
                                    sec.provider,
                                    sec_x.round(),
                                    icon_y,
                                    icon_size,
                                    fg,
                                );
                            }

                            let mid1 = h as f32 * if *draw_ctx_bar { 0.27 } else { 0.30 };
                            let mid2 = h as f32 * if *draw_ctx_bar { 0.67 } else { 0.74 };
                            let col1_x = sec_x + icon_block_w;
                            draw_column_block(
                                ctx,
                                font_opt,
                                col1_x,
                                metric.col1_w,
                                mid1,
                                mid2,
                                classic_pct_sz,
                                classic_time_sz,
                                color_levels,
                                light,
                                fg,
                                secondary,
                                muted,
                                *fh_pct,
                                t5,
                                *is_stale,
                            );

                            let sep_x = (col1_x + metric.col1_w + metric.col_gap).round();
                            let sep_color = Rgba::rgba(
                                if light { 45 } else { 55 },
                                secondary.r,
                                secondary.g,
                                secondary.b,
                            );
                            let sep_top =
                                (h as f32 * if *draw_ctx_bar { 0.19 } else { 0.23 }).round();
                            let sep_h =
                                (h as f32 * if *draw_ctx_bar { 0.50 } else { 0.54 }).round();
                            ctx.fill_rect(sep_x, sep_top, metric.sep_w, sep_h, sep_color);

                            let col2_x = sep_x + metric.sep_w + metric.col_gap;
                            draw_column_block(
                                ctx,
                                font_opt,
                                col2_x,
                                metric.col2_w,
                                mid1,
                                mid2,
                                classic_pct_sz,
                                classic_time_sz,
                                color_levels,
                                light,
                                fg,
                                secondary,
                                muted,
                                *wk_pct,
                                tw,
                                *is_stale,
                            );

                            if *draw_ctx_bar {
                                draw_context_progress_bar(
                                    ctx,
                                    s as f32,
                                    light,
                                    color_levels,
                                    h as f32,
                                    sec_x,
                                    sec.width,
                                    *ctx_fill,
                                );
                            }
                        }
                        PreparedKind::Offline {
                            title,
                            subtitle,
                            sub_color,
                        } => {
                            if sec.show_icon {
                                let icon_y = ((h as f32 - icon_size) / 2.0).round();
                                ctx.draw_provider_icon(
                                    sec.provider,
                                    sec_x.round(),
                                    icon_y,
                                    icon_size,
                                    fg,
                                );
                            }
                            let mid1 = h as f32 * 0.30;
                            let mid2 = h as f32 * 0.72;
                            let area_left = sec_x + icon_block_w;
                            let area_w = (sec.width - icon_block_w).max(1.0);
                            let (t1_w, t1_h) = ctx.measure(
                                font_opt,
                                true,
                                offline_title_sz,
                                title,
                                Some(area_w),
                            );
                            let (t2_w, t2_h) = ctx.measure(
                                font_opt,
                                false,
                                offline_sub_sz,
                                subtitle,
                                Some(area_w),
                            );
                            ctx.draw_text(
                                font_opt,
                                true,
                                offline_title_sz,
                                title,
                                (area_left + (area_w - t1_w) / 2.0).round(),
                                (mid1 - t1_h / 2.0).round(),
                                fg,
                                Some(area_w),
                            );
                            ctx.draw_text(
                                font_opt,
                                false,
                                offline_sub_sz,
                                subtitle,
                                (area_left + (area_w - t2_w) / 2.0).round(),
                                (mid2 - t2_h / 2.0).round(),
                                *sub_color,
                                Some(area_w),
                            );
                        }
                    }
                }

                if !strip.separator_xs.is_empty() {
                    let divider_color = Rgba::rgba(
                        if light { 72 } else { 88 },
                        secondary.r,
                        secondary.g,
                        secondary.b,
                    );
                    let div_top = (h as f32 * 0.19).round();
                    let div_h = (h as f32 * 0.62).round().max(1.0);
                    for &div_x in &strip.separator_xs {
                        ctx.fill_rect(div_x, div_top, strip_sep_w, div_h, divider_color);
                    }
                }

                Ok(())
            },
        );
        if res.is_ok() {
            self.record_rendered(state_key, content_w, x, y, w, h);
        }
    }

    fn record_rendered(
        &mut self,
        state_key: RenderStateKey,
        content_w: i32,
        x: i32,
        y: i32,
        w: i32,
        h: i32,
    ) {
        self.last_render_state = Some(state_key);
        self.last_content_w = content_w;
        self.last_rendered_x = x;
        self.last_rendered_y = y;
        self.last_rendered_w = w;
        self.last_rendered_h = h;
    }

    fn press_at(&mut self, cursor_x: i32) {
        self.press_x = cursor_x;
        self.press_offset = self.offset;
        self.pressed = true;
    }
}

fn drag_widget(rc: &Rc<RefCell<WidgetInner>>) {
    let mut pt = POINT { x: 0, y: 0 };
    unsafe {
        GetCursorPos(&mut pt);
    }
    let threshold = unsafe { GetSystemMetrics(SM_CXDRAG) };

    let mut started_hwnd = 0isize;
    let mut hover_left_dev: Option<String> = None;
    let should_continue = {
        let Ok(mut inner) = rc.try_borrow_mut() else {
            return;
        };
        if !inner.pressed {
            return;
        }
        let dx = pt.x - inner.press_x;
        if !inner.dragging {
            if inner.appearance.pinned || dx.abs() < threshold {
                return;
            }
            inner.dragging = true;
            started_hwnd = inner.hwnd;
            if inner.hover {
                inner.hover = false;
                hover_left_dev = Some(inner.device_name.clone());
            }
        }

        let s = inner.scale();
        let safe_scale = if s > 0.0 && s.is_finite() { s } else { 1.0 };
        let (min_off, max_off) = drag_offset_bounds(
            inner.bar_left,
            inner.bar_right,
            inner.tray_left,
            inner.last_w,
            safe_scale,
            inner.appearance.fixed_position,
        );
        inner.offset = ((inner.press_offset as f64 - dx as f64 / safe_scale).round() as i32)
            .clamp(min_off, max_off);
        true
    };
    if !should_continue {
        return;
    }

    if started_hwnd != 0 {
        unsafe {
            SetCapture(started_hwnd as _);
        }
    }
    if let Some(dev) = hover_left_dev {
        PENDING_EVENTS.with(|q| {
            q.borrow_mut()
                .push(WidgetEvent::HoverLeft { device_name: dev })
        });
    }
    unsafe {
        SetCursor(LoadCursorW(std::ptr::null_mut(), IDC_SIZEWE));
    }
    if let Ok(mut inner) = rc.try_borrow_mut() {
        inner.render();
    }
}

fn release_widget(rc: &Rc<RefCell<WidgetInner>>, click: bool) {
    // Release the RefCell borrow before calling ReleaseCapture(), which synchronously
    // dispatches WM_CAPTURECHANGED to wnd_proc on the same call stack.
    let Some((hwnd, moved, dev, is_primary, offset)) = (|| {
        let Ok(mut inner) = rc.try_borrow_mut() else {
            return None;
        };
        if click {
            if !inner.pressed {
                return None;
            }
        } else if !inner.dragging {
            return None;
        }
        let moved = inner.dragging;
        inner.pressed = false;
        inner.dragging = false;
        Some((
            inner.hwnd,
            moved,
            inner.device_name.clone(),
            inner.is_primary,
            inner.offset,
        ))
    })() else {
        return;
    };

    if hwnd != 0 && unsafe { GetCapture() } == hwnd as _ {
        unsafe {
            ReleaseCapture();
        }
    }

    let mut pt = POINT { x: 0, y: 0 };
    let has_cursor = unsafe { GetCursorPos(&mut pt) } != 0;

    let track_hwnd = {
        let Ok(mut inner) = rc.try_borrow_mut() else {
            return;
        };
        let still_inside = has_cursor && inner.screen_rect.contains(pt.x, pt.y);
        inner.hover = still_inside;
        inner.render();
        if still_inside {
            inner.hwnd
        } else {
            0
        }
    };

    if track_hwnd != 0 {
        let mut tme = TRACKMOUSEEVENT {
            cbSize: std::mem::size_of::<TRACKMOUSEEVENT>() as u32,
            dwFlags: TME_LEAVE,
            hwndTrack: track_hwnd as _,
            dwHoverTime: 0,
        };
        unsafe {
            TrackMouseEvent(&mut tme);
        }
    }

    if moved {
        let ev = WidgetEvent::Moved {
            device_name: dev,
            is_primary,
            offset,
        };
        PENDING_EVENTS.with(|q| q.borrow_mut().push(ev));
    } else if click {
        PENDING_EVENTS.with(|q| q.borrow_mut().push(WidgetEvent::Clicked));
    }
}

fn handle_mouse_move(rc: &Rc<RefCell<WidgetInner>>, h: HWND) -> bool {
    let is_pressed = match rc.try_borrow() {
        Ok(inner) => inner.pressed,
        Err(_) => return false,
    };
    if is_pressed {
        drag_widget(rc);
        return true;
    }

    let entered_dev = {
        let Ok(mut inner) = rc.try_borrow_mut() else {
            return false;
        };
        if inner.hover {
            None
        } else {
            inner.hover = true;
            inner.render();
            Some(inner.device_name.clone())
        }
    };

    if let Some(dev) = entered_dev {
        let mut tme = TRACKMOUSEEVENT {
            cbSize: std::mem::size_of::<TRACKMOUSEEVENT>() as u32,
            dwFlags: TME_LEAVE,
            hwndTrack: h,
            dwHoverTime: 0,
        };
        unsafe {
            TrackMouseEvent(&mut tme);
        }
        PENDING_EVENTS.with(|q| {
            q.borrow_mut()
                .push(WidgetEvent::HoverEntered { device_name: dev })
        });
    }
    false
}

fn draw_frame_background(ctx: &DrawCtx<'_>, s: f32, light: bool, hover: bool, w: f32, h: f32) {
    ctx.fill_rect(0.0, 0.0, w, h, Rgba::rgba(1, 0, 0, 0));
    if hover {
        let bg = if light {
            Rgba::rgba(28, 0, 0, 0)
        } else {
            Rgba::rgba(30, 255, 255, 255)
        };
        ctx.fill_rounded_rect(1.0, 3.0 * s, w - 2.0, h - 6.0 * s, 5.0 * s, bg);
    }
}

#[allow(clippy::too_many_arguments)]
fn draw_column_block(
    ctx: &mut DrawCtx<'_>,
    font_opt: Option<&str>,
    col_x: f32,
    col_w: f32,
    mid1: f32,
    mid2: f32,
    pct_size: f32,
    time_size: f32,
    color_levels: bool,
    light: bool,
    fg: Rgba,
    secondary: Rgba,
    muted: Rgba,
    percentage: Option<i32>,
    reset_text: &str,
    is_stale: bool,
) {
    let mut pct_color = percent_color(percentage, color_levels, light, fg, muted);
    let mut time_color = secondary;
    if is_stale {
        pct_color.a = 190;
        time_color.a = 190;
    }

    let pct_str = percentage
        .map(|p| format!("{p}%"))
        .unwrap_or_else(|| "—".to_string());
    let (pw, ph) = ctx.measure(font_opt, true, pct_size, &pct_str, None);
    let top_x = (col_x + (col_w - pw) / 2.0).round();
    ctx.draw_text(
        font_opt,
        true,
        pct_size,
        &pct_str,
        top_x,
        (mid1 - ph / 2.0).round(),
        pct_color,
        None,
    );

    let (tw, th) = ctx.measure(font_opt, false, time_size, reset_text, None);
    let bot_x = (col_x + (col_w - tw) / 2.0).round();
    ctx.draw_text(
        font_opt,
        false,
        time_size,
        reset_text,
        bot_x,
        (mid2 - th / 2.0).round(),
        time_color,
        None,
    );
}

#[allow(clippy::too_many_arguments)]
fn draw_quota_bar_row(
    ctx: &mut DrawCtx<'_>,
    font_opt: Option<&str>,
    label_x: f32,
    bar_x: f32,
    bar_w: f32,
    bar_h: f32,
    pct_x: f32,
    pct_w: f32,
    time_x: f32,
    time_w: f32,
    mid_y: f32,
    label_size: f32,
    pct_size: f32,
    time_size: f32,
    light: bool,
    color_levels: bool,
    show_labels: bool,
    show_percent: bool,
    time_align: &str,
    fg: Rgba,
    secondary: Rgba,
    muted: Rgba,
    label: &str,
    percentage: Option<i32>,
    reset_text: &str,
    is_stale: bool,
) {
    let mut label_color = muted;
    let mut time_color = secondary;
    if is_stale {
        label_color.a = 190;
        time_color.a = 190;
    }

    if show_labels {
        let (_, lh) = ctx.measure(font_opt, false, label_size, label, None);
        ctx.draw_text(
            font_opt,
            false,
            label_size,
            label,
            label_x,
            (mid_y - lh / 2.0).round(),
            label_color,
            None,
        );
    }

    let bar_y = (mid_y - bar_h / 2.0).round();
    let radius = bar_h / 2.0;
    let track = if light {
        Rgba::rgba(46, 0, 0, 0)
    } else {
        Rgba::rgba(55, 255, 255, 255)
    };
    ctx.fill_rounded_rect(bar_x, bar_y, bar_w, bar_h, radius, track);

    if let Some(p) = percentage {
        if p > 0 {
            let fill_w = (bar_w * (p as f32 / 100.0)).clamp(bar_h, bar_w);
            let mut fill_color = quota_bar_color(percentage, color_levels, light);
            if is_stale {
                fill_color.a = 190;
            }
            ctx.fill_rounded_rect(bar_x, bar_y, fill_w, bar_h, radius, fill_color);
        }
    }

    if show_percent {
        let mut pct_color = percent_color(percentage, color_levels, light, fg, muted);
        if is_stale {
            pct_color.a = 190;
        }
        let pct_str = percentage
            .map(|p| format!("{p}%"))
            .unwrap_or_else(|| "—".to_string());
        let (pw, ph) = ctx.measure(font_opt, true, pct_size, &pct_str, None);
        let draw_x = (pct_x + pct_w - pw).round();
        ctx.draw_text(
            font_opt,
            true,
            pct_size,
            &pct_str,
            draw_x,
            (mid_y - ph / 2.0).round(),
            pct_color,
            None,
        );
    }

    let (tw, th) = ctx.measure(font_opt, false, time_size, reset_text, None);
    let time_draw_x = match time_align {
        BAR_TIME_ALIGN_CENTER => (time_x + (time_w - tw) / 2.0).round(),
        BAR_TIME_ALIGN_RIGHT => (time_x + time_w - tw).round(),
        _ => time_x,
    };
    ctx.draw_text(
        font_opt,
        false,
        time_size,
        reset_text,
        time_draw_x,
        (mid_y - th / 2.0).round(),
        time_color,
        None,
    );
}

struct PreparedBarMetric {
    label_w: f32,
    label_to_bar_gap: f32,
    bar_w: f32,
    bar_h: f32,
    bar_to_time_gap: f32,
    pct_w: f32,
    pct_to_time_gap: f32,
    time_w: f32,
}

struct PreparedClassicMetric {
    col1_w: f32,
    col2_w: f32,
    col_gap: f32,
    sep_w: f32,
}

enum PreparedKind {
    Bars {
        fh_pct: Option<i32>,
        t5: String,
        wk_pct: Option<i32>,
        tw: String,
        is_stale: bool,
        draw_ctx_bar: bool,
        ctx_fill: f64,
        metric: PreparedBarMetric,
    },
    Classic {
        fh_pct: Option<i32>,
        t5: String,
        wk_pct: Option<i32>,
        tw: String,
        is_stale: bool,
        draw_ctx_bar: bool,
        ctx_fill: f64,
        metric: PreparedClassicMetric,
    },
    Offline {
        title: String,
        subtitle: String,
        sub_color: Rgba,
    },
}

struct PreparedSection {
    provider: ProviderKind,
    show_icon: bool,
    width: f32,
    kind: PreparedKind,
}

pub(crate) fn effective_show_icon(
    show_icon_setting: bool,
    section_count: usize,
    is_placeholder: bool,
) -> bool {
    if is_placeholder {
        false
    } else if section_count > 1 {
        true
    } else {
        show_icon_setting
    }
}

#[derive(Debug, Clone, PartialEq)]
pub(crate) struct StripLayout {
    pub total_w: i32,
    pub section_xs: Vec<f32>,
    pub separator_xs: Vec<f32>,
}

pub(crate) fn compute_strip_layout(
    section_widths: &[f32],
    pad_x: f32,
    section_gap: f32,
    sep_w: f32,
) -> StripLayout {
    if section_widths.is_empty() {
        return StripLayout {
            total_w: 0,
            section_xs: Vec::new(),
            separator_xs: Vec::new(),
        };
    }

    let mut section_xs = Vec::with_capacity(section_widths.len());
    let mut separator_xs = Vec::with_capacity(section_widths.len().saturating_sub(1));
    let mut cur_x = pad_x;
    for (idx, &sec_w) in section_widths.iter().enumerate() {
        if idx > 0 {
            cur_x += section_gap;
            separator_xs.push(cur_x.round());
            cur_x += sep_w + section_gap;
        }
        section_xs.push(cur_x);
        cur_x += sec_w;
    }

    StripLayout {
        total_w: (cur_x + pad_x).ceil() as i32,
        section_xs,
        separator_xs,
    }
}

#[allow(clippy::too_many_arguments)]
fn draw_context_progress_bar(
    ctx: &DrawCtx<'_>,
    s: f32,
    light: bool,
    color_levels: bool,
    h: f32,
    sec_x: f32,
    sec_w: f32,
    fill_percent: f64,
) {
    let bar_h = (2.5 * s).round().max(2.5);
    let bar_x = sec_x.round();
    let bar_w = sec_w.max(12.0);
    let bar_y = (h - bar_h - (2.5 * s).max(2.0)).round();
    let radius = bar_h / 2.0;

    let track = if light {
        Rgba::rgba(42, 0, 0, 0)
    } else {
        Rgba::rgba(46, 255, 255, 255)
    };
    ctx.fill_rounded_rect(bar_x, bar_y, bar_w, bar_h, radius, track);

    let pct = fill_percent.clamp(0.0, 100.0) as f32;
    let fill_w = (bar_w * (pct / 100.0)).clamp(bar_h, bar_w);
    let fill_color = context_bar_color(pct as f64, color_levels, light);
    ctx.fill_rounded_rect(bar_x, bar_y, fill_w, bar_h, radius, fill_color);
}

fn percent_color(
    percentage: Option<i32>,
    color_levels: bool,
    light: bool,
    fg: Rgba,
    muted: Rgba,
) -> Rgba {
    let Some(p) = percentage else {
        return muted;
    };
    if !color_levels {
        return fg;
    }
    if p >= 50 {
        fg
    } else if p >= 20 {
        if light {
            Rgba::rgb(0xB4, 0x53, 0x09)
        } else {
            Rgba::rgb(0xFD, 0xE0, 0x47)
        }
    } else if light {
        Rgba::rgb(0xDC, 0x26, 0x26)
    } else {
        Rgba::rgb(0xFB, 0x71, 0x85)
    }
}

fn quota_bar_color(percentage: Option<i32>, color_levels: bool, light: bool) -> Rgba {
    if !color_levels {
        return if light {
            Rgba::rgb(0x3B, 0x82, 0xF6)
        } else {
            Rgba::rgb(0x6E, 0x8B, 0xFF)
        };
    }
    match percentage {
        None => {
            if light {
                Rgba::rgb(0xDC, 0x26, 0x26)
            } else {
                Rgba::rgb(0xF8, 0x51, 0x49)
            }
        }
        Some(p) if p < 20 => {
            if light {
                Rgba::rgb(0xDC, 0x26, 0x26)
            } else {
                Rgba::rgb(0xF8, 0x51, 0x49)
            }
        }
        Some(p) if p >= 50 => {
            if light {
                Rgba::rgb(0x16, 0xA3, 0x4A)
            } else {
                Rgba::rgb(0x22, 0xC5, 0x5E)
            }
        }
        _ => {
            if light {
                Rgba::rgb(0xD9, 0x77, 0x06)
            } else {
                Rgba::rgb(0xFA, 0xCC, 0x15)
            }
        }
    }
}

fn context_bar_color(fill_percent: f64, color_levels: bool, light: bool) -> Rgba {
    if !color_levels {
        return if light {
            Rgba::rgb(0x3B, 0x82, 0xF6)
        } else {
            Rgba::rgb(0x6E, 0x8B, 0xFF)
        };
    }
    if fill_percent >= 80.0 {
        if light {
            Rgba::rgb(0xDC, 0x26, 0x26)
        } else {
            Rgba::rgb(0xFB, 0x71, 0x85)
        }
    } else if fill_percent >= 50.0 {
        if light {
            Rgba::rgb(0xB4, 0x53, 0x09)
        } else {
            Rgba::rgb(0xFD, 0xE0, 0x47)
        }
    } else if light {
        Rgba::rgb(0x02, 0x84, 0xC7)
    } else {
        Rgba::rgb(0x38, 0xBD, 0xF8)
    }
}

fn offline_lines_for_section(
    snap: Option<&OverlaySnapshot>,
    title_override: Option<&str>,
    light: bool,
    secondary: Rgba,
    muted: Rgba,
) -> (String, String, Rgba) {
    let title = title_override
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .unwrap_or("Antigravity")
        .to_string();
    let warn = if light {
        Rgba::rgb(0xB4, 0x53, 0x09)
    } else {
        Rgba::rgb(0xFD, 0xE0, 0x47)
    };
    let err = if light {
        Rgba::rgb(0xDC, 0x26, 0x26)
    } else {
        Rgba::rgb(0xFB, 0x71, 0x85)
    };

    let Some(snap) = snap else {
        return (title, "starting…".into(), warn);
    };

    match snap.state {
        ConnectionState::Connecting => (title, "connecting…".into(), warn),
        ConnectionState::IncompatibleVersion => (title, "update req.".into(), err),
        ConnectionState::Unauthorized => (title, "auth error".into(), err),
        ConnectionState::Error => (title, "API error".into(), err),
        ConnectionState::Connected if snap.active_account.is_none() => {
            (title, "no accounts".into(), secondary)
        }
        _ => match snap.status_message.as_deref() {
            Some("disabled") => (title, "disabled".into(), muted),
            Some("popup only") => (title, "popup only".into(), secondary),
            Some("no limits") => (title, "no limits".into(), muted),
            _ => (title, "offline".into(), muted),
        },
    }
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
        hCursor: unsafe { LoadCursorW(std::ptr::null_mut(), IDC_HAND) },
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
    let instance = WIDGET_INSTANCES.with(|map| map.borrow().get(&hwnd_val).cloned());

    if let Some(rc) = instance {
        match msg {
            WM_MOUSEACTIVATE => return MA_NOACTIVATE as LRESULT,
            WM_SETCURSOR => {
                if (l & 0xFFFF) as u32 == HTCLIENT {
                    let dragging = rc.try_borrow().map(|i| i.dragging).unwrap_or(false);
                    let cursor_id = if dragging {
                        IDC_SIZEWE
                    } else {
                        IDC_HAND
                    };
                    SetCursor(LoadCursorW(std::ptr::null_mut(), cursor_id));
                    return 1;
                }
            }
            WM_LBUTTONDOWN => {
                let mut pt = POINT { x: 0, y: 0 };
                GetCursorPos(&mut pt);
                if let Ok(mut inner) = rc.try_borrow_mut() {
                    inner.press_at(pt.x);
                }
                return 0;
            }
            WM_MOUSEMOVE => {
                if handle_mouse_move(&rc, h) {
                    return 0;
                }
            }
            WM_LBUTTONUP => {
                release_widget(&rc, true);
                return 0;
            }
            WM_CAPTURECHANGED => {
                let should_release = rc
                    .try_borrow()
                    .map(|i| i.dragging && l != hwnd_val)
                    .unwrap_or(false);
                if should_release {
                    release_widget(&rc, false);
                }
            }
            WM_MOUSELEAVE => {
                let left_dev = if let Ok(mut inner) = rc.try_borrow_mut() {
                    if !inner.pressed {
                        inner.hover = false;
                        inner.render();
                        Some(inner.device_name.clone())
                    } else {
                        None
                    }
                } else {
                    None
                };
                if let Some(dev) = left_dev {
                    PENDING_EVENTS.with(|q| {
                        q.borrow_mut()
                            .push(WidgetEvent::HoverLeft { device_name: dev })
                    });
                }
            }
            WM_RBUTTONDOWN => {
                if let Ok(mut inner) = rc.try_borrow_mut() {
                    if inner.hover {
                        inner.hover = false;
                        inner.render();
                    }
                }
                PENDING_EVENTS.with(|q| q.borrow_mut().push(WidgetEvent::RightMouseDown));
                return 0;
            }
            WM_RBUTTONUP => {
                if let Ok(inner) = rc.try_borrow() {
                    let dev = inner.device_name.clone();
                    drop(inner);
                    PENDING_EVENTS.with(|q| {
                        q.borrow_mut()
                            .push(WidgetEvent::RightClicked { device_name: dev })
                    });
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

const _: fn(&OverlayConfig) = |c| {
    let _ = config::OverlayConfig::normalize_widget_style(Some(&c.widget_style));
};

pub(crate) fn compute_widget_x(
    bar_left: i32,
    bar_right: i32,
    tray_left: i32,
    content_w: i32,
    offset_dip: i32,
    scale: f64,
    fixed_position: bool,
) -> i32 {
    let safe_scale = if scale > 0.0 && scale.is_finite() {
        scale
    } else {
        1.0
    };
    let offset_px = (offset_dip.max(0) as f64 * safe_scale).round() as i32;
    let max_x = (tray_left - content_w).max(bar_left);
    let anchor_right = if fixed_position { bar_right } else { tray_left };
    let desired_x = anchor_right - content_w - offset_px;
    desired_x.clamp(bar_left, max_x)
}

pub(crate) fn convert_offset_for_anchor_mode(
    offset_dip: i32,
    bar_right: i32,
    tray_left: i32,
    scale: f64,
    to_fixed: bool,
) -> i32 {
    let safe_scale = if scale > 0.0 && scale.is_finite() {
        scale
    } else {
        1.0
    };
    let tray_w_dip = (((bar_right - tray_left).max(0) as f64) / safe_scale).round() as i32;
    if to_fixed {
        offset_dip.max(0).saturating_add(tray_w_dip)
    } else {
        (offset_dip.max(0) - tray_w_dip).max(0)
    }
}

pub(crate) fn drag_offset_bounds(
    bar_left: i32,
    bar_right: i32,
    tray_left: i32,
    widget_w: i32,
    scale: f64,
    fixed_position: bool,
) -> (i32, i32) {
    let safe_scale = if scale > 0.0 && scale.is_finite() {
        scale
    } else {
        1.0
    };
    if fixed_position {
        let min_off = (((bar_right - tray_left).max(0) as f64) / safe_scale).round() as i32;
        let max_off = (((bar_right - widget_w - bar_left).max(0) as f64) / safe_scale)
            .round()
            .max(min_off as f64) as i32;
        (min_off, max_off)
    } else {
        let max_off = (((tray_left - widget_w - bar_left).max(0) as f64) / safe_scale)
            .round()
            .max(0.0) as i32;
        (0, max_off)
    }
}

pub(crate) fn compute_centered_offset(
    bar_left: i32,
    bar_right: i32,
    tray_left: i32,
    content_w: i32,
    scale: f64,
    fixed_position: bool,
) -> i32 {
    let safe_scale = if scale > 0.0 && scale.is_finite() {
        scale
    } else {
        1.0
    };
    let center_x = ((bar_left as f64 + bar_right as f64 - content_w as f64) / 2.0).round() as i32;
    let anchor_right = if fixed_position { bar_right } else { tray_left };
    let raw_offset = (((anchor_right - content_w - center_x) as f64) / safe_scale).round() as i32;
    let (min_off, max_off) = drag_offset_bounds(
        bar_left,
        bar_right,
        tray_left,
        content_w,
        safe_scale,
        fixed_position,
    );
    raw_offset.clamp(min_off, max_off)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn fixed_position_keeps_widget_still_when_tray_shrinks() {
        // Screen 1920px wide, taskbar 0..1920, initial tray starts at 1620 (300px wide),
        // widget width 120, relative offset = 40 -> x = 1620 - 120 - 40 = 1460.
        let x_rel = compute_widget_x(0, 1920, 1620, 120, 40, 1.0, false);
        assert_eq!(x_rel, 1460);

        // Convert to fixed mode: tray_w = 300 -> fixed_offset = 340.
        let fixed_off = convert_offset_for_anchor_mode(40, 1920, 1620, 1.0, true);
        assert_eq!(fixed_off, 340);
        assert_eq!(
            compute_widget_x(0, 1920, 1620, 120, fixed_off, 1.0, true),
            1460
        );

        // Tray shrinks so tray_left moves right to 1720 (200px wide).
        // Fixed mode stays at 1460; relative mode would shift right to 1560.
        assert_eq!(
            compute_widget_x(0, 1920, 1720, 120, fixed_off, 1.0, true),
            1460
        );
        assert_eq!(compute_widget_x(0, 1920, 1720, 120, 40, 1.0, false), 1560);

        // Tray expands far left to 1500: clamped to avoid overlap (1500 - 120 = 1380).
        assert_eq!(
            compute_widget_x(0, 1920, 1500, 120, fixed_off, 1.0, true),
            1380
        );

        // Convert back to relative mode at tray_left = 1720 -> relative offset = 340 - 200 = 140 -> x = 1460.
        let rel_back = convert_offset_for_anchor_mode(fixed_off, 1920, 1720, 1.0, false);
        assert_eq!(rel_back, 140);
        assert_eq!(
            compute_widget_x(0, 1920, 1720, 120, rel_back, 1.0, false),
            1460
        );
    }

    #[test]
    fn drag_bounds_respect_anchor_mode_and_scale() {
        let (min_rel, max_rel) = drag_offset_bounds(0, 2560, 2200, 160, 1.25, false);
        assert_eq!(min_rel, 0);
        assert_eq!(max_rel, ((2200 - 160) as f64 / 1.25).round() as i32);

        let (min_fix, max_fix) = drag_offset_bounds(0, 2560, 2200, 160, 1.25, true);
        assert_eq!(min_fix, ((2560 - 2200) as f64 / 1.25).round() as i32);
        assert_eq!(max_fix, ((2560 - 160) as f64 / 1.25).round() as i32);
    }

    #[test]
    fn centers_widget_horizontally_on_screen() {
        // Primary monitor 0..1920, tray starts at 1620, widget width 120 -> center_x = (1920 - 120)/2 = 900.
        let off_rel = compute_centered_offset(0, 1920, 1620, 120, 1.0, false);
        assert_eq!(off_rel, 600);
        assert_eq!(compute_widget_x(0, 1920, 1620, 120, off_rel, 1.0, false), 900);

        let off_fix = compute_centered_offset(0, 1920, 1620, 120, 1.0, true);
        assert_eq!(off_fix, 900);
        assert_eq!(compute_widget_x(0, 1920, 1620, 120, off_fix, 1.0, true), 900);

        // Secondary monitor to the left (-2560..0) at 1.25 DPI, clock starts at -100, widget width 160 -> center_x = -1360.
        let sec_off = compute_centered_offset(-2560, 0, -100, 160, 1.25, true);
        assert_eq!(
            compute_widget_x(-2560, 0, -100, 160, sec_off, 1.25, true),
            -1360
        );
    }

    #[test]
    fn effective_show_icon_respects_count_and_placeholder() {
        assert!(!effective_show_icon(true, 1, true));
        assert!(!effective_show_icon(true, 2, true));
        assert!(!effective_show_icon(false, 1, false));
        assert!(effective_show_icon(true, 1, false));
        assert!(effective_show_icon(false, 2, false));
        assert!(effective_show_icon(false, 3, false));
    }

    #[test]
    fn compute_strip_layout_positions_sections_and_dividers() {
        let single = compute_strip_layout(&[100.0], 10.0, 12.0, 1.0);
        assert_eq!(single.total_w, 120);
        assert_eq!(single.section_xs, vec![10.0]);
        assert!(single.separator_xs.is_empty());

        let three = compute_strip_layout(&[100.0, 90.0, 80.0], 10.0, 12.0, 1.0);
        // x0 = 10; sep0 = 10 + 100 + 12 = 122; x1 = 122 + 1 + 12 = 135;
        // sep1 = 135 + 90 + 12 = 237; x2 = 237 + 1 + 12 = 250; end = 250 + 80 + 10 = 340
        assert_eq!(three.section_xs, vec![10.0, 135.0, 250.0]);
        assert_eq!(three.separator_xs, vec![122.0, 237.0]);
        assert_eq!(three.total_w, 340);
    }

    #[test]
    fn offline_lines_for_section_respect_custom_title_and_disabled_or_no_limits() {
        let sec = Rgba::rgb(1, 2, 3);
        let mut_col = Rgba::rgb(4, 5, 6);

        let disabled_snap = OverlaySnapshot {
            state: ConnectionState::Disconnected,
            server_version: None,
            status_message: Some("disabled".into()),
            last_synced_at: None,
            active_account: None,
            other_accounts: vec![],
        };
        assert_eq!(
            offline_lines_for_section(Some(&disabled_snap), Some("Quotas"), false, sec, mut_col),
            ("Quotas".into(), "disabled".into(), mut_col)
        );

        let popup_only_snap = OverlaySnapshot {
            state: ConnectionState::Disconnected,
            server_version: None,
            status_message: Some("popup only".into()),
            last_synced_at: None,
            active_account: None,
            other_accounts: vec![],
        };
        assert_eq!(
            offline_lines_for_section(Some(&popup_only_snap), Some("Quotas"), false, sec, mut_col),
            ("Quotas".into(), "popup only".into(), sec)
        );

        let no_limits_snap = OverlaySnapshot {
            state: ConnectionState::Disconnected,
            server_version: None,
            status_message: Some("no limits".into()),
            last_synced_at: None,
            active_account: None,
            other_accounts: vec![],
        };
        assert_eq!(
            offline_lines_for_section(Some(&no_limits_snap), Some("Claude"), false, sec, mut_col),
            ("Claude".into(), "no limits".into(), mut_col)
        );

        let default_snap = OverlaySnapshot {
            state: ConnectionState::Disconnected,
            server_version: None,
            status_message: None,
            last_synced_at: None,
            active_account: None,
            other_accounts: vec![],
        };
        assert_eq!(
            offline_lines_for_section(Some(&default_snap), None, false, sec, mut_col),
            ("Antigravity".into(), "offline".into(), mut_col)
        );
    }

    struct TestWidgetWindow {
        hwnd: HWND,
        inner: Rc<RefCell<WidgetInner>>,
    }

    impl TestWidgetWindow {
        fn new(pressed: bool, dragging: bool, offset: i32) -> Self {
            ensure_class_registered();
            let renderer = Rc::new(RefCell::new(
                D2dRenderer::new().expect("init software D2D renderer"),
            ));
            let cls = to_wide(CLASS_NAME);
            let title = to_wide("CockpitOverlayTestWidget");
            let hinst = unsafe { GetModuleHandleW(std::ptr::null()) };
            let hwnd = unsafe {
                CreateWindowExW(
                    WS_EX_LAYERED | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE,
                    cls.as_ptr(),
                    title.as_ptr(),
                    WS_POPUP,
                    0,
                    0,
                    100,
                    40,
                    std::ptr::null_mut(),
                    std::ptr::null_mut(),
                    hinst,
                    std::ptr::null(),
                )
            };
            assert!(!hwnd.is_null(), "CreateWindowExW failed in test");
            let hwnd_val = hwnd as isize;
            let inner = Rc::new(RefCell::new(WidgetInner {
                renderer,
                device_name: r"\\.\DISPLAY1".to_string(),
                is_primary: true,
                taskbar: 0,
                hwnd: hwnd_val,
                child: false,
                offset,
                appearance: WidgetAppearance::from(&OverlayConfig::default()),
                sections: Vec::new(),
                hover: false,
                pressed,
                dragging,
                press_x: 0,
                press_offset: offset,
                last_w: 100,
                tray_left: 0,
                bar_left: 0,
                bar_right: 0,
                screen_rect: WinRect {
                    left: 0,
                    top: 0,
                    right: 100,
                    bottom: 40,
                },
                last_render_state: None,
                last_content_w: 0,
                last_rendered_x: i32::MIN,
                last_rendered_y: i32::MIN,
                last_rendered_w: 0,
                last_rendered_h: 0,
            }));
            WIDGET_INSTANCES.with(|map| {
                map.borrow_mut().insert(hwnd_val, Rc::clone(&inner));
            });
            Self { hwnd, inner }
        }
    }

    impl Drop for TestWidgetWindow {
        fn drop(&mut self) {
            if !self.hwnd.is_null() {
                unsafe {
                    if GetCapture() == self.hwnd {
                        ReleaseCapture();
                    }
                }
                let hwnd_val = self.hwnd as isize;
                WIDGET_INSTANCES.with(|map| {
                    map.borrow_mut().remove(&hwnd_val);
                });
                unsafe {
                    DestroyWindow(self.hwnd);
                }
            }
        }
    }

    #[test]
    fn release_after_drag_does_not_reentrantly_panic_on_capture_changed() {
        use windows_sys::Win32::UI::WindowsAndMessaging::SendMessageW;

        let _ = drain_widget_events();
        let w = TestWidgetWindow::new(true, true, 120);
        unsafe {
            SetCapture(w.hwnd);
            assert_eq!(GetCapture(), w.hwnd);
            SendMessageW(w.hwnd, WM_LBUTTONUP, 0, 0);
        }

        assert_ne!(unsafe { GetCapture() }, w.hwnd);
        {
            let inner = w.inner.borrow();
            assert!(!inner.pressed);
            assert!(!inner.dragging);
        }
        let events = drain_widget_events();
        assert_eq!(events.len(), 1);
        match &events[0] {
            WidgetEvent::Moved {
                device_name,
                is_primary,
                offset,
            } => {
                assert_eq!(device_name, r"\\.\DISPLAY1");
                assert!(*is_primary);
                assert_eq!(*offset, 120);
            }
            other => panic!("expected Moved event, got {other:?}"),
        }
    }

    #[test]
    fn capture_changed_while_dragging_finishes_drag_without_click() {
        use windows_sys::Win32::UI::WindowsAndMessaging::SendMessageW;

        let _ = drain_widget_events();
        let w = TestWidgetWindow::new(true, true, 88);
        unsafe {
            SendMessageW(w.hwnd, WM_CAPTURECHANGED, 0, 0);
        }

        {
            let inner = w.inner.borrow();
            assert!(!inner.pressed);
            assert!(!inner.dragging);
        }
        let events = drain_widget_events();
        assert_eq!(events.len(), 1);
        match &events[0] {
            WidgetEvent::Moved { offset, .. } => assert_eq!(*offset, 88),
            other => panic!("expected Moved event, got {other:?}"),
        }

        // Subsequent LBUTTONUP after capture loss must not emit Clicked or duplicate Moved.
        unsafe {
            SendMessageW(w.hwnd, WM_LBUTTONUP, 0, 0);
        }
        assert!(drain_widget_events().is_empty());
    }

    #[test]
    fn simple_click_without_drag_emits_clicked_not_moved() {
        use windows_sys::Win32::UI::WindowsAndMessaging::SendMessageW;

        let _ = drain_widget_events();
        let w = TestWidgetWindow::new(false, false, 40);
        unsafe {
            SendMessageW(w.hwnd, WM_LBUTTONDOWN, 0, 0);
            SendMessageW(w.hwnd, WM_LBUTTONUP, 0, 0);
        }

        let events = drain_widget_events();
        assert_eq!(events.len(), 1);
        assert!(matches!(events[0], WidgetEvent::Clicked));
    }

    #[test]
    fn reentrant_wnd_proc_messages_while_inner_borrowed_do_not_panic() {
        use windows_sys::Win32::UI::WindowsAndMessaging::SendMessageW;

        let _ = drain_widget_events();
        let w = TestWidgetWindow::new(true, true, 50);
        let _guard = w.inner.borrow_mut();

        unsafe {
            SendMessageW(w.hwnd, WM_SETCURSOR, w.hwnd as WPARAM, HTCLIENT as LPARAM);
            SendMessageW(w.hwnd, WM_CAPTURECHANGED, 0, 0);
            SendMessageW(w.hwnd, WM_MOUSEMOVE, 0, 0);
            SendMessageW(w.hwnd, WM_MOUSELEAVE, 0, 0);
            SendMessageW(w.hwnd, WM_LBUTTONUP, 0, 0);
            SendMessageW(w.hwnd, WM_RBUTTONDOWN, 0, 0);
            SendMessageW(w.hwnd, WM_RBUTTONUP, 0, 0);
        }
    }
}
