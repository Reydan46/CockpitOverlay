use std::collections::HashMap;
use std::ffi::c_void;
use windows::core::{w, HSTRING};
use windows::Foundation::Numerics::Matrix3x2;
use windows::Win32::Foundation::RECT;
use windows::Win32::Graphics::Direct2D::Common::{
    D2D1_ALPHA_MODE_PREMULTIPLIED, D2D1_BEZIER_SEGMENT, D2D1_COLOR_F, D2D1_FIGURE_BEGIN_FILLED,
    D2D1_FIGURE_END_CLOSED, D2D1_PIXEL_FORMAT, D2D_POINT_2F, D2D_RECT_F,
};
use windows::Win32::Graphics::Direct2D::{
    D2D1CreateFactory, ID2D1DCRenderTarget, ID2D1Factory, ID2D1PathGeometry,
    D2D1_ANTIALIAS_MODE_PER_PRIMITIVE, D2D1_ELLIPSE, D2D1_FACTORY_TYPE_SINGLE_THREADED,
    D2D1_FEATURE_LEVEL_DEFAULT, D2D1_RENDER_TARGET_PROPERTIES, D2D1_RENDER_TARGET_TYPE_SOFTWARE,
    D2D1_RENDER_TARGET_USAGE_NONE, D2D1_ROUNDED_RECT, D2D1_TEXT_ANTIALIAS_MODE_GRAYSCALE,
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
    BitBlt, CreateCompatibleDC, CreateDIBSection, DeleteDC, DeleteObject, GetDC, ReleaseDC,
    SelectObject, BITMAPINFO, BITMAPINFOHEADER, BI_RGB, DIB_RGB_COLORS, HDC as GDI_HDC, SRCCOPY,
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
        let resolved_default_font = resolve_default_font(&dwrite_factory);

        Ok(Self {
            _d2d_factory: d2d_factory,
            dwrite_factory,
            dc_target,
            icon_geometry,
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

    fn render_to_dib<F, A>(
        &mut self,
        w: i32,
        h: i32,
        draw_fn: F,
        after_draw: A,
    ) -> Result<(), String>
    where
        F: FnOnce(&mut DrawCtx<'_>) -> Result<(), String>,
        A: FnOnce(GDI_HDC, GDI_HDC),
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
            after_draw(screen, mem);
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
        self.render_to_dib(w, h, draw_fn, |screen, mem| {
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
        self.render_to_dib(w, h, draw_fn, |_screen, mem| unsafe {
            BitBlt(target_hdc, 0, 0, w, h, mem, 0, 0, SRCCOPY);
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
        let Ok(brush) = (unsafe { self.renderer.dc_target.CreateSolidColorBrush(&color.to_d2d(), None) }) else {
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
            self.renderer
                .dc_target
                .FillGeometry(&self.renderer.icon_geometry, &brush, None);
            self.renderer.dc_target.SetTransform(&identity);
        }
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
}
