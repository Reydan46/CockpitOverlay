use std::collections::HashMap;
use std::ffi::c_void;
use windows::core::{w, HSTRING};
use windows::Foundation::Numerics::Matrix3x2;
use windows::Win32::Foundation::RECT;
use crate::ipc::ProviderKind;
use windows::Win32::Graphics::Direct2D::Common::{
    D2D1_ALPHA_MODE_PREMULTIPLIED, D2D1_BEZIER_SEGMENT, D2D1_COLOR_F, D2D1_FIGURE_BEGIN_FILLED,
    D2D1_FIGURE_BEGIN_HOLLOW, D2D1_FIGURE_END_CLOSED, D2D1_FIGURE_END_OPEN, D2D1_PIXEL_FORMAT,
    D2D_POINT_2F, D2D_RECT_F,
};
use windows::Win32::Graphics::Direct2D::{
    D2D1CreateFactory, ID2D1DCRenderTarget, ID2D1Factory, ID2D1PathGeometry, ID2D1StrokeStyle,
    D2D1_ANTIALIAS_MODE_PER_PRIMITIVE, D2D1_CAP_STYLE_FLAT, D2D1_CAP_STYLE_ROUND,
    D2D1_DASH_STYLE_SOLID, D2D1_ELLIPSE, D2D1_FACTORY_TYPE_SINGLE_THREADED,
    D2D1_FEATURE_LEVEL_DEFAULT, D2D1_LINE_JOIN_ROUND, D2D1_RENDER_TARGET_PROPERTIES,
    D2D1_RENDER_TARGET_TYPE_SOFTWARE, D2D1_RENDER_TARGET_USAGE_NONE, D2D1_ROUNDED_RECT,
    D2D1_STROKE_STYLE_PROPERTIES, D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE,
};
use windows::Win32::Graphics::DirectWrite::{
    DWriteCreateFactory, IDWriteFactory, IDWriteFontCollection, IDWriteTextFormat,
    IDWriteTextLayout, DWRITE_FACTORY_TYPE_SHARED, DWRITE_FONT_STRETCH_NORMAL,
    DWRITE_FONT_STYLE_NORMAL, DWRITE_FONT_WEIGHT_NORMAL, DWRITE_FONT_WEIGHT_SEMI_BOLD,
    DWRITE_TEXT_METRICS, DWRITE_TRIMMING, DWRITE_TRIMMING_GRANULARITY_CHARACTER,
    DWRITE_WORD_WRAPPING_NO_WRAP, DWRITE_WORD_WRAPPING_WRAP,
};
use windows::Win32::Graphics::Dxgi::Common::DXGI_FORMAT_B8G8R8A8_UNORM;
use windows::Win32::Graphics::Gdi::HDC;
use windows::Win32::System::Com::{CoInitializeEx, COINIT_APARTMENTTHREADED};
use windows_sys::Win32::Foundation::{POINT, SIZE};
use windows_sys::Win32::Graphics::Gdi::{
    BitBlt, CreateCompatibleDC, CreateDIBSection, DeleteDC, DeleteObject, GdiFlush, GetDC,
    ReleaseDC, SelectObject, ValidateRect, BITMAPINFO, BITMAPINFOHEADER, BI_RGB, DIB_RGB_COLORS,
    HDC as GDI_HDC, SRCCOPY,
};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    SetWindowPos, UpdateLayeredWindow, HWND_TOPMOST, SWP_NOACTIVATE, ULW_ALPHA,
};

pub const DEFAULT_FONT_FAMILY: &str = "Segoe UI Variable Text";
pub const FALLBACK_FONT_FAMILY: &str = "Segoe UI";

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
pub struct Rgba {
    pub r: u8,
    pub g: u8,
    pub b: u8,
    pub a: u8,
}

impl Rgba {
    pub const fn rgb(r: u8, g: u8, b: u8) -> Self {
        Self { r, g, b, a: 255 }
    }

    pub const fn rgba(a: u8, r: u8, g: u8, b: u8) -> Self {
        Self { r, g, b, a }
    }

    pub fn to_d2d(self) -> D2D1_COLOR_F {
        D2D1_COLOR_F {
            r: self.r as f32 / 255.0,
            g: self.g as f32 / 255.0,
            b: self.b as f32 / 255.0,
            a: self.a as f32 / 255.0,
        }
    }
}

pub struct D2dRenderer {
    _d2d_factory: ID2D1Factory,
    dwrite_factory: IDWriteFactory,
    dc_target: ID2D1DCRenderTarget,
    icon_geometry: ID2D1PathGeometry,
    codex_icon_geometry: ID2D1PathGeometry,
    claude_icon_geometry: ID2D1PathGeometry,
    icon_stroke_style: ID2D1StrokeStyle,
    font_cache: HashMap<(String, bool, i32), IDWriteTextFormat>,
    resolved_default_font: String,
}

impl D2dRenderer {
    pub fn new() -> Result<Self, String> {
        unsafe {
            let _ = CoInitializeEx(None, COINIT_APARTMENTTHREADED);
        }

        let d2d_factory: ID2D1Factory = unsafe {
            D2D1CreateFactory(D2D1_FACTORY_TYPE_SINGLE_THREADED, None)
                .map_err(|e| format!("D2D1CreateFactory failed: {e}"))?
        };

        let dwrite_factory: IDWriteFactory = unsafe {
            DWriteCreateFactory(DWRITE_FACTORY_TYPE_SHARED)
                .map_err(|e| format!("DWriteCreateFactory failed: {e}"))?
        };

        let props = D2D1_RENDER_TARGET_PROPERTIES {
            r#type: D2D1_RENDER_TARGET_TYPE_SOFTWARE,
            pixelFormat: D2D1_PIXEL_FORMAT {
                format: DXGI_FORMAT_B8G8R8A8_UNORM,
                alphaMode: D2D1_ALPHA_MODE_PREMULTIPLIED,
            },
            dpiX: 96.0,
            dpiY: 96.0,
            usage: D2D1_RENDER_TARGET_USAGE_NONE,
            minLevel: D2D1_FEATURE_LEVEL_DEFAULT,
        };

        let dc_target = unsafe {
            d2d_factory
                .CreateDCRenderTarget(&props)
                .map_err(|e| format!("CreateDCRenderTarget failed: {e}"))?
        };
        unsafe {
            dc_target.SetTextAntialiasMode(D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE);
        }

        let icon_geometry = build_antigravity_icon(&d2d_factory)?;
        let codex_icon_geometry = build_codex_icon(&d2d_factory)?;
        let claude_icon_geometry = build_claude_icon(&d2d_factory)?;
        let stroke_props = D2D1_STROKE_STYLE_PROPERTIES {
            startCap: D2D1_CAP_STYLE_ROUND,
            endCap: D2D1_CAP_STYLE_ROUND,
            dashCap: D2D1_CAP_STYLE_FLAT,
            lineJoin: D2D1_LINE_JOIN_ROUND,
            miterLimit: 10.0,
            dashStyle: D2D1_DASH_STYLE_SOLID,
            dashOffset: 0.0,
        };
        let icon_stroke_style = unsafe {
            d2d_factory
                .CreateStrokeStyle(&stroke_props, None)
                .map_err(|e| format!("CreateStrokeStyle failed: {e}"))?
        };
        let resolved_default_font = resolve_default_font(&dwrite_factory);

        Ok(Self {
            _d2d_factory: d2d_factory,
            dwrite_factory,
            dc_target,
            icon_geometry,
            codex_icon_geometry,
            claude_icon_geometry,
            icon_stroke_style,
            font_cache: HashMap::new(),
            resolved_default_font,
        })
    }

    pub fn resolve_font_name<'a>(&'a self, configured: Option<&'a str>) -> &'a str {
        match configured.map(str::trim).filter(|s| !s.is_empty()) {
            Some(name) => name,
            None => &self.resolved_default_font,
        }
    }

    fn get_text_format(
        &mut self,
        font_family: &str,
        semi_bold: bool,
        size_px: f32,
    ) -> Result<IDWriteTextFormat, String> {
        let size_key = (size_px * 100.0).round() as i32;
        let key = (font_family.to_ascii_lowercase(), semi_bold, size_key);
        if let Some(existing) = self.font_cache.get(&key) {
            return Ok(existing.clone());
        }

        let weight = if semi_bold {
            DWRITE_FONT_WEIGHT_SEMI_BOLD
        } else {
            DWRITE_FONT_WEIGHT_NORMAL
        };
        let family_h = HSTRING::from(font_family);
        let fmt = unsafe {
            self.dwrite_factory
                .CreateTextFormat(
                    &family_h,
                    None,
                    weight,
                    DWRITE_FONT_STYLE_NORMAL,
                    DWRITE_FONT_STRETCH_NORMAL,
                    size_px.max(1.0),
                    w!("en-US"),
                )
                .map_err(|e| format!("CreateTextFormat failed: {e}"))?
        };
        self.font_cache.insert(key, fmt.clone());
        Ok(fmt)
    }

    fn create_layout(
        &mut self,
        font_family: &str,
        semi_bold: bool,
        size_px: f32,
        text: &str,
        max_width: Option<f32>,
    ) -> Result<(IDWriteTextLayout, f32, f32), String> {
        let fmt = self.get_text_format(font_family, semi_bold, size_px)?;
        let utf16: Vec<u16> = text.encode_utf16().collect();
        let max_w = max_width.unwrap_or(10_000.0).max(1.0);
        let layout = unsafe {
            self.dwrite_factory
                .CreateTextLayout(&utf16, &fmt, max_w, 10_000.0)
                .map_err(|e| format!("CreateTextLayout failed: {e}"))?
        };
        unsafe {
            let _ = layout.SetWordWrapping(if max_width.is_some() {
                DWRITE_WORD_WRAPPING_WRAP
            } else {
                DWRITE_WORD_WRAPPING_NO_WRAP
            });
        }
        let mut metrics: DWRITE_TEXT_METRICS = unsafe { std::mem::zeroed() };
        unsafe {
            layout
                .GetMetrics(&mut metrics)
                .map_err(|e| format!("GetMetrics failed: {e}"))?;
        }
        Ok((layout, metrics.width, metrics.height))
    }

    pub fn measure_text(
        &mut self,
        font_family: Option<&str>,
        semi_bold: bool,
        size_px: f32,
        text: &str,
        max_width: Option<f32>,
    ) -> (f32, f32) {
        let family = self.resolve_font_name(font_family).to_string();
        match self.create_layout(&family, semi_bold, size_px, text, max_width) {
            Ok((_, w, h)) => (w, h),
            Err(_) => (0.0, 0.0),
        }
    }

    pub(crate) fn render_to_dib<F, A>(
        &mut self,
        w: i32,
        h: i32,
        draw_fn: F,
        after_draw: A,
    ) -> Result<(), String>
    where
        F: FnOnce(&mut DrawCtx<'_>) -> Result<(), String>,
        A: FnOnce(GDI_HDC, GDI_HDC, &[u8]),
    {
        if w <= 0 || h <= 0 {
            return Ok(());
        }

        let screen = unsafe { GetDC(std::ptr::null_mut()) };
        if screen.is_null() {
            return Err("GetDC failed".into());
        }
        let mem = unsafe { CreateCompatibleDC(screen) };
        if mem.is_null() {
            unsafe { ReleaseDC(std::ptr::null_mut(), screen) };
            return Err("CreateCompatibleDC failed".into());
        }

        let bmi = BITMAPINFO {
            bmiHeader: BITMAPINFOHEADER {
                biSize: std::mem::size_of::<BITMAPINFOHEADER>() as u32,
                biWidth: w,
                biHeight: -h, // top-down DIB
                biPlanes: 1,
                biBitCount: 32,
                biCompression: BI_RGB,
                biSizeImage: 0,
                biXPelsPerMeter: 0,
                biYPelsPerMeter: 0,
                biClrUsed: 0,
                biClrImportant: 0,
            },
            bmiColors: [unsafe { std::mem::zeroed() }],
        };

        let mut bits: *mut c_void = std::ptr::null_mut();
        let hbmp = unsafe {
            CreateDIBSection(mem, &bmi, DIB_RGB_COLORS, &mut bits, std::ptr::null_mut(), 0)
        };
        if hbmp.is_null() {
            unsafe {
                DeleteDC(mem);
                ReleaseDC(std::ptr::null_mut(), screen);
            }
            return Err("CreateDIBSection failed".into());
        }

        let old = unsafe { SelectObject(mem, hbmp) };
        let rc = RECT {
            left: 0,
            top: 0,
            right: w,
            bottom: h,
        };

        let bind_res = unsafe { self.dc_target.BindDC(HDC(mem), &rc) };
        let draw_res = if let Err(e) = bind_res {
            Err(format!("BindDC failed: {e}"))
        } else {
            unsafe {
                self.dc_target.BeginDraw();
                self.dc_target.Clear(Some(&D2D1_COLOR_F {
                    r: 0.0,
                    g: 0.0,
                    b: 0.0,
                    a: 0.0,
                }));
            }
            let inner_res = {
                let mut ctx = DrawCtx { renderer: self };
                draw_fn(&mut ctx)
            };
            let end_res = unsafe { self.dc_target.EndDraw(None, None) };
            inner_res.and_then(|()| end_res.map_err(|e| format!("EndDraw failed: {e}")))
        };

        if draw_res.is_ok() {
            let pixels = if bits.is_null() {
                &[]
            } else {
                unsafe { std::slice::from_raw_parts(bits as *const u8, (w * h * 4) as usize) }
            };
            after_draw(screen, mem, pixels);
        }

        unsafe {
            SelectObject(mem, old);
            DeleteObject(hbmp);
            DeleteDC(mem);
            ReleaseDC(std::ptr::null_mut(), screen);
        }

        draw_res
    }

    #[allow(clippy::too_many_arguments)]
    pub fn render_and_commit<F>(
        &mut self,
        hwnd: isize,
        taskbar: isize,
        child: bool,
        x: i32,
        y: i32,
        w: i32,
        h: i32,
        draw_fn: F,
    ) -> Result<(), String>
    where
        F: FnOnce(&mut DrawCtx<'_>) -> Result<(), String>,
    {
        if hwnd == 0 {
            return Ok(());
        }
        self.render_to_dib(w, h, draw_fn, |screen, mem, _| {
            let mut pos = POINT { x, y };
            if child && taskbar != 0 {
                unsafe {
                    windows_sys::Win32::Graphics::Gdi::ScreenToClient(taskbar as _, &mut pos);
                }
            }
            let size = SIZE { cx: w, cy: h };
            let src = POINT { x: 0, y: 0 };
            let blend = windows_sys::Win32::Graphics::Gdi::BLENDFUNCTION {
                BlendOp: 0, // AC_SRC_OVER
                BlendFlags: 0,
                SourceConstantAlpha: 255,
                AlphaFormat: 1, // AC_SRC_ALPHA
            };
            unsafe {
                SetWindowPos(
                    hwnd as _,
                    if child {
                        std::ptr::null_mut()
                    } else {
                        HWND_TOPMOST
                    },
                    pos.x,
                    pos.y,
                    w,
                    h,
                    SWP_NOACTIVATE,
                );
                UpdateLayeredWindow(
                    hwnd as _,
                    screen,
                    &pos,
                    &size,
                    mem,
                    &src,
                    0,
                    &blend,
                    ULW_ALPHA,
                );
            }
        })
    }

    pub fn render_into_hdc<F>(
        &mut self,
        target_hdc: GDI_HDC,
        w: i32,
        h: i32,
        draw_fn: F,
    ) -> Result<(), String>
    where
        F: FnOnce(&mut DrawCtx<'_>) -> Result<(), String>,
    {
        if target_hdc.is_null() {
            return Ok(());
        }
        self.render_to_dib(w, h, draw_fn, |_screen, mem, _| unsafe {
            BitBlt(target_hdc, 0, 0, w, h, mem, 0, 0, SRCCOPY);
        })
    }

    pub fn render_and_present_popup<F, B>(
        &mut self,
        hwnd: isize,
        w: i32,
        h: i32,
        draw_fn: F,
        before_blit: B,
    ) -> Result<(), String>
    where
        F: FnOnce(&mut DrawCtx<'_>) -> Result<(), String>,
        B: FnOnce(),
    {
        if w <= 0 || h <= 0 {
            return Ok(());
        }
        self.render_to_dib(w, h, draw_fn, |_screen, mem, _| {
            before_blit();
            if hwnd == 0 {
                return;
            }
            let target_hdc = unsafe { GetDC(hwnd as _) };
            if target_hdc.is_null() {
                return;
            }
            unsafe {
                BitBlt(target_hdc, 0, 0, w, h, mem, 0, 0, SRCCOPY);
                GdiFlush();
                ReleaseDC(hwnd as _, target_hdc);
                ValidateRect(hwnd as _, std::ptr::null());
            }
        })
    }
}

pub struct DrawCtx<'a> {
    renderer: &'a mut D2dRenderer,
}

impl<'a> DrawCtx<'a> {
    pub fn measure(
        &mut self,
        font_family: Option<&str>,
        semi_bold: bool,
        size_px: f32,
        text: &str,
        max_width: Option<f32>,
    ) -> (f32, f32) {
        self.renderer
            .measure_text(font_family, semi_bold, size_px, text, max_width)
    }

    pub fn fill_rect(&self, x: f32, y: f32, w: f32, h: f32, color: Rgba) {
        let Ok(brush) = (unsafe { self.renderer.dc_target.CreateSolidColorBrush(&color.to_d2d(), None) }) else {
            return;
        };
        let rect = D2D_RECT_F {
            left: x,
            top: y,
            right: x + w,
            bottom: y + h,
        };
        unsafe {
            self.renderer.dc_target.FillRectangle(&rect, &brush);
        }
    }

    pub fn fill_rounded_rect(&self, x: f32, y: f32, w: f32, h: f32, radius: f32, color: Rgba) {
        let Ok(brush) = (unsafe { self.renderer.dc_target.CreateSolidColorBrush(&color.to_d2d(), None) }) else {
            return;
        };
        let rr = D2D1_ROUNDED_RECT {
            rect: D2D_RECT_F {
                left: x,
                top: y,
                right: x + w,
                bottom: y + h,
            },
            radiusX: radius,
            radiusY: radius,
        };
        unsafe {
            self.renderer.dc_target.FillRoundedRectangle(&rr, &brush);
        }
    }

    pub fn stroke_rounded_rect(
        &self,
        x: f32,
        y: f32,
        w: f32,
        h: f32,
        radius: f32,
        stroke_width: f32,
        color: Rgba,
    ) {
        let Ok(brush) = (unsafe { self.renderer.dc_target.CreateSolidColorBrush(&color.to_d2d(), None) }) else {
            return;
        };
        let rr = D2D1_ROUNDED_RECT {
            rect: D2D_RECT_F {
                left: x,
                top: y,
                right: x + w,
                bottom: y + h,
            },
            radiusX: radius,
            radiusY: radius,
        };
        unsafe {
            self.renderer
                .dc_target
                .DrawRoundedRectangle(&rr, &brush, stroke_width, None);
        }
    }

    pub fn fill_ellipse(&self, cx: f32, cy: f32, rx: f32, ry: f32, color: Rgba) {
        let Ok(brush) = (unsafe { self.renderer.dc_target.CreateSolidColorBrush(&color.to_d2d(), None) }) else {
            return;
        };
        let ellipse = D2D1_ELLIPSE {
            point: D2D_POINT_2F { x: cx, y: cy },
            radiusX: rx,
            radiusY: ry,
        };
        unsafe {
            self.renderer.dc_target.FillEllipse(&ellipse, &brush);
        }
    }

    pub fn push_clip(&self, x: f32, y: f32, w: f32, h: f32) {
        let rect = D2D_RECT_F {
            left: x,
            top: y,
            right: x + w,
            bottom: y + h,
        };
        unsafe {
            self.renderer
                .dc_target
                .PushAxisAlignedClip(&rect, D2D1_ANTIALIAS_MODE_PER_PRIMITIVE);
        }
    }

    pub fn pop_clip(&self) {
        unsafe {
            self.renderer.dc_target.PopAxisAlignedClip();
        }
    }

    pub fn draw_text_ellipsis(
        &mut self,
        font_family: Option<&str>,
        semi_bold: bool,
        size_px: f32,
        text: &str,
        x: f32,
        y: f32,
        max_w: f32,
        color: Rgba,
    ) {
        let family = self.renderer.resolve_font_name(font_family).to_string();
        let Ok(fmt) = self.renderer.get_text_format(&family, semi_bold, size_px) else {
            return;
        };
        let utf16: Vec<u16> = text.encode_utf16().collect();
        let Ok(layout) = (unsafe {
            self.renderer
                .dwrite_factory
                .CreateTextLayout(&utf16, &fmt, max_w.max(1.0), 10_000.0)
        }) else {
            return;
        };
        unsafe {
            let _ = layout.SetWordWrapping(DWRITE_WORD_WRAPPING_NO_WRAP);
            if let Ok(sign) = self.renderer.dwrite_factory.CreateEllipsisTrimmingSign(&fmt) {
                let trim = DWRITE_TRIMMING {
                    granularity: DWRITE_TRIMMING_GRANULARITY_CHARACTER,
                    delimiter: 0,
                    delimiterCount: 0,
                };
                let _ = layout.SetTrimming(&trim, &sign);
            }
        }
        let Ok(brush) = (unsafe { self.renderer.dc_target.CreateSolidColorBrush(&color.to_d2d(), None) }) else {
            return;
        };
        unsafe {
            self.renderer.dc_target.DrawTextLayout(
                D2D_POINT_2F { x, y },
                &layout,
                &brush,
                windows::Win32::Graphics::Direct2D::D2D1_DRAW_TEXT_OPTIONS_NONE,
            );
        }
    }

    pub fn draw_antigravity_icon(&self, x: f32, y: f32, size: f32, color: Rgba) {
        self.draw_provider_icon(ProviderKind::Antigravity, x, y, size, color);
    }

    pub fn draw_provider_icon(
        &self,
        provider: ProviderKind,
        x: f32,
        y: f32,
        size: f32,
        color: Rgba,
    ) {
        let Ok(brush) =
            (unsafe { self.renderer.dc_target.CreateSolidColorBrush(&color.to_d2d(), None) })
        else {
            return;
        };
        let s = size / 24.0;
        let xform = Matrix3x2 {
            M11: s,
            M12: 0.0,
            M21: 0.0,
            M22: s,
            M31: x,
            M32: y,
        };
        let identity = Matrix3x2 {
            M11: 1.0,
            M12: 0.0,
            M21: 0.0,
            M22: 1.0,
            M31: 0.0,
            M32: 0.0,
        };
        unsafe {
            self.renderer.dc_target.SetTransform(&xform);
            match provider {
                ProviderKind::Antigravity => {
                    self.renderer
                        .dc_target
                        .FillGeometry(&self.renderer.icon_geometry, &brush, None);
                }
                ProviderKind::Codex => {
                    self.renderer.dc_target.DrawGeometry(
                        &self.renderer.codex_icon_geometry,
                        &brush,
                        1.9,
                        &self.renderer.icon_stroke_style,
                    );
                }
                ProviderKind::Claude => {
                    self.renderer.dc_target.FillGeometry(
                        &self.renderer.claude_icon_geometry,
                        &brush,
                        None,
                    );
                }
            }
            self.renderer.dc_target.SetTransform(&identity);
        }
    }

    fn draw_icon_segments(
        &self,
        x: f32,
        y: f32,
        size: f32,
        stroke_w: f32,
        color: Rgba,
        segments: &[((f32, f32), (f32, f32))],
    ) {
        let Ok(brush) =
            (unsafe { self.renderer.dc_target.CreateSolidColorBrush(&color.to_d2d(), None) })
        else {
            return;
        };
        let scale = size / 10.0;
        let pt = |px: f32, py: f32| D2D_POINT_2F {
            x: x + px * scale,
            y: y + py * scale,
        };
        unsafe {
            for &((x0, y0), (x1, y1)) in segments {
                self.renderer.dc_target.DrawLine(
                    pt(x0, y0),
                    pt(x1, y1),
                    &brush,
                    stroke_w,
                    &self.renderer.icon_stroke_style,
                );
            }
        }
    }

    pub fn draw_switch_icon(&self, x: f32, y: f32, size: f32, stroke_w: f32, color: Rgba) {
        self.draw_icon_segments(
            x,
            y,
            size,
            stroke_w,
            color,
            &[
                ((1.5, 3.2), (8.5, 3.2)),
                ((6.5, 1.5), (8.5, 3.2)),
                ((6.5, 4.9), (8.5, 3.2)),
                ((8.5, 6.8), (1.5, 6.8)),
                ((3.5, 5.1), (1.5, 6.8)),
                ((3.5, 8.5), (1.5, 6.8)),
            ],
        );
    }

    pub fn draw_check_icon(&self, x: f32, y: f32, size: f32, stroke_w: f32, color: Rgba) {
        self.draw_icon_segments(
            x,
            y,
            size,
            stroke_w,
            color,
            &[((1.8, 5.2), (4.2, 7.7)), ((4.2, 7.7), (8.4, 2.4))],
        );
    }

    pub fn draw_close_icon(&self, x: f32, y: f32, size: f32, stroke_w: f32, color: Rgba) {
        self.draw_icon_segments(
            x,
            y,
            size,
            stroke_w,
            color,
            &[((2.2, 2.2), (7.8, 7.8)), ((7.8, 2.2), (2.2, 7.8))],
        );
    }

    pub fn draw_bars_chart_icon(&self, x: f32, y: f32, size: f32, stroke_w: f32, color: Rgba) {
        self.draw_icon_segments(
            x,
            y,
            size,
            stroke_w,
            color,
            &[
                ((2.0, 8.2), (2.0, 5.4)),
                ((5.0, 8.2), (5.0, 2.0)),
                ((8.0, 8.2), (8.0, 3.8)),
            ],
        );
    }

    pub fn draw_sliders_icon(&self, x: f32, y: f32, size: f32, stroke_w: f32, color: Rgba) {
        self.draw_icon_segments(
            x,
            y,
            size,
            stroke_w,
            color,
            &[((1.4, 3.2), (8.6, 3.2)), ((1.4, 6.8), (8.6, 6.8))],
        );
        let scale = size / 10.0;
        let r = (1.15 * scale).max(1.0);
        self.fill_ellipse(x + 3.6 * scale, y + 3.2 * scale, r, r, color);
        self.fill_ellipse(x + 6.4 * scale, y + 6.8 * scale, r, r, color);
    }

    pub fn draw_external_link_icon(&self, x: f32, y: f32, size: f32, stroke_w: f32, color: Rgba) {
        self.draw_icon_segments(
            x,
            y,
            size,
            stroke_w,
            color,
            &[
                ((5.2, 2.0), (2.2, 2.0)),
                ((2.2, 2.0), (2.2, 7.8)),
                ((2.2, 7.8), (8.0, 7.8)),
                ((8.0, 7.8), (8.0, 4.8)),
                ((5.0, 5.0), (8.2, 1.8)),
                ((6.2, 1.8), (8.2, 1.8)),
                ((8.2, 1.8), (8.2, 3.8)),
            ],
        );
    }

    pub fn draw_text(
        &mut self,
        font_family: Option<&str>,
        semi_bold: bool,
        size_px: f32,
        text: &str,
        x: f32,
        y: f32,
        color: Rgba,
        max_width: Option<f32>,
    ) {
        let family = self.renderer.resolve_font_name(font_family).to_string();
        let Ok((layout, _, _)) = self
            .renderer
            .create_layout(&family, semi_bold, size_px, text, max_width)
        else {
            return;
        };
        let Ok(brush) = (unsafe { self.renderer.dc_target.CreateSolidColorBrush(&color.to_d2d(), None) }) else {
            return;
        };
        unsafe {
            self.renderer.dc_target.DrawTextLayout(
                D2D_POINT_2F { x, y },
                &layout,
                &brush,
                windows::Win32::Graphics::Direct2D::D2D1_DRAW_TEXT_OPTIONS_NONE,
            );
        }
    }
}

fn resolve_default_font(dwrite: &IDWriteFactory) -> String {
    let mut collection: Option<IDWriteFontCollection> = None;
    if unsafe { dwrite.GetSystemFontCollection(&mut collection, false) }.is_ok() {
        if let Some(col) = collection {
            let mut idx = 0u32;
            let mut exists = windows::Win32::Foundation::BOOL(0);
            let name = HSTRING::from(DEFAULT_FONT_FAMILY);
            if unsafe { col.FindFamilyName(&name, &mut idx, &mut exists) }.is_ok()
                && exists.as_bool()
            {
                return DEFAULT_FONT_FAMILY.to_string();
            }
        }
    }
    FALLBACK_FONT_FAMILY.to_string()
}

fn build_antigravity_icon(factory: &ID2D1Factory) -> Result<ID2D1PathGeometry, String> {
    let path = unsafe {
        factory
            .CreatePathGeometry()
            .map_err(|e| format!("CreatePathGeometry failed: {e}"))?
    };
    let sink = unsafe {
        path.Open()
            .map_err(|e| format!("GeometrySink Open failed: {e}"))?
    };

    let pt = |x: f32, y: f32| D2D_POINT_2F { x, y };
    let bez = |x1, y1, x2, y2, x3, y3| D2D1_BEZIER_SEGMENT {
        point1: pt(x1, y1),
        point2: pt(x2, y2),
        point3: pt(x3, y3),
    };

    unsafe {
        sink.BeginFigure(pt(12.0, 2.0), D2D1_FIGURE_BEGIN_FILLED);
        sink.AddBezier(&bez(9.2, 2.0, 6.8, 7.5, 3.4, 19.8));
        sink.AddBezier(&bez(3.0, 21.2, 4.1, 22.2, 5.4, 21.5));
        sink.AddBezier(&bez(7.5, 20.3, 9.4, 16.5, 12.0, 16.5));
        sink.AddBezier(&bez(14.6, 16.5, 16.5, 20.3, 18.6, 21.5));
        sink.AddBezier(&bez(19.9, 22.2, 21.0, 21.2, 20.6, 19.8));
        sink.AddBezier(&bez(17.2, 7.5, 14.8, 2.0, 12.0, 2.0));
        sink.EndFigure(D2D1_FIGURE_END_CLOSED);
        sink.Close()
            .map_err(|e| format!("GeometrySink Close failed: {e}"))?;
    }

    Ok(path)
}

fn build_codex_icon(factory: &ID2D1Factory) -> Result<ID2D1PathGeometry, String> {
    let geo = unsafe {
        factory
            .CreatePathGeometry()
            .map_err(|e| format!("CreatePathGeometry failed: {e}"))?
    };
    let sink = unsafe {
        geo.Open()
            .map_err(|e| format!("GeometrySink Open failed: {e}"))?
    };

    let arc_cx = -1.6_f32;
    let arc_cy = 5.0_f32;
    let arc_r = 4.2_f32;
    let rot60_cos = 0.5_f32;
    let rot60_sin = 3.0_f32.sqrt() * 0.5;
    let c2x = arc_cx * rot60_cos - arc_cy * rot60_sin;
    let c2y = arc_cx * rot60_sin + arc_cy * rot60_cos;
    let dx = c2x - arc_cx;
    let dy = c2y - arc_cy;
    let dist = dx.hypot(dy);
    let mut base_angle = dy.atan2(dx);
    if base_angle < 0.0 {
        base_angle += std::f32::consts::TAU;
    }
    let end_angle = base_angle - (dist / (2.0 * arc_r)).clamp(-1.0, 1.0).acos();
    let segments = 16usize;

    unsafe {
        for k in 0..6 {
            let rot = (k as f32) * (std::f32::consts::TAU / 6.0);
            let (sin_r, cos_r) = rot.sin_cos();
            let to_screen = |mx: f32, my: f32| D2D_POINT_2F {
                x: 12.0 + (mx * cos_r - my * sin_r),
                y: 12.0 - (mx * sin_r + my * cos_r),
            };

            sink.BeginFigure(to_screen(2.6, -1.501), D2D1_FIGURE_BEGIN_HOLLOW);
            sink.AddLine(to_screen(2.6, 5.0));
            for step in 1..=segments {
                let theta = end_angle * (step as f32) / (segments as f32);
                let (sin_t, cos_t) = theta.sin_cos();
                sink.AddLine(to_screen(arc_cx + arc_r * cos_t, arc_cy + arc_r * sin_t));
            }
            sink.EndFigure(D2D1_FIGURE_END_OPEN);
        }
        sink.Close()
            .map_err(|e| format!("GeometrySink Close failed: {e}"))?;
    }

    Ok(geo)
}

fn build_claude_icon(factory: &ID2D1Factory) -> Result<ID2D1PathGeometry, String> {
    let geo = unsafe {
        factory
            .CreatePathGeometry()
            .map_err(|e| format!("CreatePathGeometry failed: {e}"))?
    };
    let sink = unsafe {
        geo.Open()
            .map_err(|e| format!("GeometrySink Open failed: {e}"))?
    };

    let rays = 10usize;
    let step = std::f32::consts::TAU / (rays as f32);
    let half_step = step * 0.5;
    let r_in = 3.0_f32;
    let shoulder = 0.085_f32;
    let to_screen = |angle: f32, radius: f32| {
        let (sin_a, cos_a) = angle.sin_cos();
        D2D_POINT_2F {
            x: 12.0 + radius * cos_a,
            y: 12.0 - radius * sin_a,
        }
    };

    unsafe {
        sink.BeginFigure(to_screen(0.2 - half_step, r_in), D2D1_FIGURE_BEGIN_FILLED);
        for k in 0..rays {
            let angle = 0.2 + (k as f32) * step;
            let r_out = if k % 2 == 0 { 10.0 } else { 8.4 };
            sink.AddLine(to_screen(angle - shoulder, r_out));
            sink.AddLine(to_screen(angle, r_out + 0.5));
            sink.AddLine(to_screen(angle + shoulder, r_out));
            if k + 1 < rays {
                sink.AddLine(to_screen(angle + half_step, r_in));
            }
        }
        sink.EndFigure(D2D1_FIGURE_END_CLOSED);
        sink.Close()
            .map_err(|e| format!("GeometrySink Close failed: {e}"))?;
    }

    Ok(geo)
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn initializes_software_d2d_and_measures_text() {
        let mut r = D2dRenderer::new().expect("D2dRenderer::new");
        let (w, h) = r.measure_text(None, true, 15.0, "100%", None);
        assert!(w > 10.0, "expected width > 10, got {w}");
        assert!(h > 10.0, "expected height > 10, got {h}");
    }

    #[test]
    fn draws_all_provider_icons_with_visible_pixels() {
        let mut r = D2dRenderer::new().expect("D2dRenderer::new");
        let color = Rgba::rgb(255, 255, 255);
        for provider in [
            ProviderKind::Antigravity,
            ProviderKind::Codex,
            ProviderKind::Claude,
        ] {
            let mut non_zero_alpha = 0usize;
            r.render_to_dib(
                24,
                24,
                |ctx| {
                    ctx.draw_provider_icon(provider, 2.0, 2.0, 20.0, color);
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
            assert!(
                non_zero_alpha > 20,
                "expected visible icon pixels for {provider:?}, got {non_zero_alpha}"
            );
        }
    }

    #[test]
    fn present_popup_completes_draw_before_before_blit_hook() {
        let mut r = D2dRenderer::new().expect("D2dRenderer::new");
        let events = std::cell::RefCell::new(Vec::<&'static str>::new());
        r.render_and_present_popup(
            0,
            32,
            32,
            |ctx| {
                events.borrow_mut().push("draw");
                ctx.draw_provider_icon(
                    ProviderKind::Codex,
                    4.0,
                    4.0,
                    20.0,
                    Rgba::rgb(255, 255, 255),
                );
                Ok(())
            },
            || {
                events.borrow_mut().push("before_blit");
            },
        )
        .expect("render_and_present_popup");
        assert_eq!(&*events.borrow(), &["draw", "before_blit"]);
    }

    #[test]
    fn draws_popup_action_icons_with_visible_pixels() {
        let mut r = D2dRenderer::new().expect("D2dRenderer::new");
        let color = Rgba::rgb(255, 255, 255);
        for name in [
            "switch",
            "check",
            "close",
            "bars_chart",
            "sliders",
            "external_link",
        ] {
            let mut non_zero_alpha = 0usize;
            r.render_to_dib(
                20,
                20,
                |ctx| {
                    match name {
                        "switch" => ctx.draw_switch_icon(4.0, 4.0, 12.0, 1.4, color),
                        "check" => ctx.draw_check_icon(4.0, 4.0, 12.0, 1.5, color),
                        "close" => ctx.draw_close_icon(4.0, 4.0, 12.0, 1.4, color),
                        "bars_chart" => ctx.draw_bars_chart_icon(4.0, 4.0, 12.0, 1.6, color),
                        "sliders" => ctx.draw_sliders_icon(4.0, 4.0, 12.0, 1.3, color),
                        _ => ctx.draw_external_link_icon(4.0, 4.0, 12.0, 1.3, color),
                    }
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
            assert!(
                non_zero_alpha > 10,
                "expected visible icon pixels for {name}, got {non_zero_alpha}"
            );
        }
    }
}
