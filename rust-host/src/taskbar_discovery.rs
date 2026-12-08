use std::cmp::Ordering;
use std::collections::HashSet;
use windows_sys::Win32::Foundation::{HWND, RECT};
use windows_sys::Win32::Graphics::Gdi::{
    GetMonitorInfoW, MonitorFromWindow, MONITORINFOEXW, MONITOR_DEFAULTTONEAREST,
};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    FindWindowExW, FindWindowW, GetWindowRect, IsWindow,
};

const MONITORINFOF_PRIMARY: u32 = 1;

#[derive(Debug, Clone, Copy, PartialEq, Eq, Default)]
pub struct WinRect {
    pub left: i32,
    pub top: i32,
    pub right: i32,
    pub bottom: i32,
}

impl WinRect {
    pub fn width(self) -> i32 {
        (self.right - self.left).max(0)
    }

    pub fn height(self) -> i32 {
        (self.bottom - self.top).max(0)
    }

    pub fn contains(self, x: i32, y: i32) -> bool {
        x >= self.left && x < self.right && y >= self.top && y < self.bottom
    }
}

impl From<RECT> for WinRect {
    fn from(r: RECT) -> Self {
        Self {
            left: r.left,
            top: r.top,
            right: r.right,
            bottom: r.bottom,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct TaskbarTarget {
    pub device_name: String,
    pub taskbar_hwnd: isize,
    pub is_primary: bool,
    pub monitor_rect: WinRect,
    pub display_index: usize,
}

impl TaskbarTarget {
    pub fn display_label(&self) -> String {
        let res = if self.monitor_rect.width() > 0 && self.monitor_rect.height() > 0 {
            format!(
                " — {}×{}",
                self.monitor_rect.width(),
                self.monitor_rect.height()
            )
        } else {
            String::new()
        };
        let tag = if self.is_primary { " (Primary)" } else { "" };
        format!("Display {}{tag}{res}", self.display_index)
    }
}

fn to_wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(std::iter::once(0)).collect()
}

pub fn get_taskbars() -> Vec<TaskbarTarget> {
    let mut raw: Vec<(String, isize, bool, WinRect)> = Vec::new();
    let mut seen_devices: HashSet<String> = HashSet::new();

    let primary_cls = to_wide("Shell_TrayWnd");
    let primary_hwnd = unsafe { FindWindowW(primary_cls.as_ptr(), std::ptr::null()) };
    if !primary_hwnd.is_null() && unsafe { IsWindow(primary_hwnd) } != 0 {
        let info = describe_taskbar(primary_hwnd, true);
        if seen_devices.insert(info.0.to_ascii_lowercase()) {
            raw.push(info);
        }
    }

    let sec_cls = to_wide("Shell_SecondaryTrayWnd");
    let mut sec_hwnd: HWND = std::ptr::null_mut();
    loop {
        sec_hwnd = unsafe {
            FindWindowExW(
                std::ptr::null_mut(),
                sec_hwnd,
                sec_cls.as_ptr(),
                std::ptr::null(),
            )
        };
        if sec_hwnd.is_null() {
            break;
        }
        if unsafe { IsWindow(sec_hwnd) } == 0 {
            continue;
        }
        let info = describe_taskbar(sec_hwnd, false);
        if seen_devices.insert(info.0.to_ascii_lowercase()) {
            raw.push(info);
        }
    }

    raw.sort_by(|a, b| {
        b.2.cmp(&a.2)
            .then_with(|| a.3.left.cmp(&b.3.left))
            .then_with(|| a.3.top.cmp(&b.3.top))
            .then_with(|| a.0.to_ascii_lowercase().cmp(&b.0.to_ascii_lowercase()))
    });

    raw.into_iter()
        .enumerate()
        .map(
            |(idx, (device_name, taskbar_hwnd, is_primary, monitor_rect))| TaskbarTarget {
                device_name,
                taskbar_hwnd,
                is_primary,
                monitor_rect,
                display_index: idx + 1,
            },
        )
        .collect()
}

fn describe_taskbar(taskbar_hwnd: HWND, is_primary_fallback: bool) -> (String, isize, bool, WinRect) {
    let hmon = unsafe { MonitorFromWindow(taskbar_hwnd, MONITOR_DEFAULTTONEAREST) };
    if !hmon.is_null() {
        let mut mi: MONITORINFOEXW = unsafe { std::mem::zeroed() };
        mi.monitorInfo.cbSize = std::mem::size_of::<MONITORINFOEXW>() as u32;
        if unsafe { GetMonitorInfoW(hmon, &mut mi.monitorInfo) } != 0 {
            let len = mi
                .szDevice
                .iter()
                .position(|&c| c == 0)
                .unwrap_or(mi.szDevice.len());
            let raw_dev = String::from_utf16_lossy(&mi.szDevice[..len]);
            let trimmed = raw_dev.trim().to_string();
            let device = if trimmed.is_empty() {
                fallback_device_name(taskbar_hwnd, is_primary_fallback)
            } else {
                trimmed
            };
            let is_primary =
                is_primary_fallback || (mi.monitorInfo.dwFlags & MONITORINFOF_PRIMARY) != 0;
            return (
                device,
                taskbar_hwnd as isize,
                is_primary,
                WinRect::from(mi.monitorInfo.rcMonitor),
            );
        }
    }

    let mut tb_rect: RECT = unsafe { std::mem::zeroed() };
    unsafe {
        GetWindowRect(taskbar_hwnd, &mut tb_rect);
    }
    (
        fallback_device_name(taskbar_hwnd, is_primary_fallback),
        taskbar_hwnd as isize,
        is_primary_fallback,
        WinRect::from(tb_rect),
    )
}

fn fallback_device_name(hwnd: HWND, is_primary: bool) -> String {
    if is_primary {
        "PRIMARY".to_string()
    } else {
        format!("TASKBAR_{:X}", hwnd as usize)
    }
}

pub fn cmp_order_display(a: &TaskbarTarget, b: &TaskbarTarget) -> Ordering {
    a.display_index.cmp(&b.display_index)
}
