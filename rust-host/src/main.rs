#![cfg_attr(not(debug_assertions), windows_subsystem = "windows")]
#![allow(dead_code)]

mod cli_providers;
mod config;
mod context_monitor;
mod d2d_renderer;
mod discovery;
mod ipc;
mod ipc_server;
mod protobuf;
mod protocol;
mod quick_menu;
mod quota_extractor;
mod quota_popup;
mod reset_time;
mod sqlite;
mod taskbar_discovery;
mod taskbar_widget;
mod tray_icon;
mod updater;
mod ws_monitor;

use std::cell::RefCell;
use std::collections::{HashMap, HashSet};
use std::path::{Path, PathBuf};
use std::rc::Rc;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{mpsc, Arc, Condvar, Mutex};
use std::thread;
use std::time::Duration;
use windows_sys::Win32::Foundation::{
    CloseHandle, GetLastError, ERROR_ALREADY_EXISTS, HANDLE, HWND, LPARAM, LRESULT, POINT, WPARAM,
};
use windows_sys::Win32::Graphics::Gdi::{MonitorFromPoint, MONITOR_DEFAULTTONEAREST, GetMonitorInfoW, MONITORINFOEXW};
use windows_sys::Win32::System::LibraryLoader::GetModuleHandleW;
use windows_sys::Win32::System::Threading::{
    CreateEventW, CreateMutexW, OpenEventW, SetEvent, WaitForSingleObject, INFINITE,
};
use windows_sys::Win32::UI::HiDpi::{
    GetDpiForMonitor, SetProcessDpiAwarenessContext, DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2,
    MDT_EFFECTIVE_DPI,
};
use windows_sys::Win32::UI::WindowsAndMessaging::{
    CreateWindowExW, DefWindowProcW, DestroyWindow, DispatchMessageW, GetCursorPos, GetMessageW,
    KillTimer, PostMessageW, PostQuitMessage, RegisterClassExW, SetTimer, TranslateMessage, MSG,
    WM_APP, WM_DISPLAYCHANGE, WM_SETTINGCHANGE, WM_TIMER, WNDCLASSEXW,
};

use crate::cli_providers::{ExternalProvidersConfig, ExternalProvidersHandle};
use crate::config::{OverlayConfig, UPDATE_MODE_AUTO};
use crate::d2d_renderer::D2dRenderer;
use crate::ipc::{
    AccountQuotaState, ActiveSessionContext, AnchorRect, ConnectionState,
    ExternalProviderSnapshot, ExternalProviderStatus, HostToUiMessage, OverlaySnapshot,
    ProviderKind, UiToHostMessage,
};
use crate::ipc_server::{UiHostBridge, UiMode};
use crate::quick_menu::{
    QuickMenu, QuickMenuDisplayItem, QuickMenuEvent, QuickMenuProviderRow, QuickMenuState,
    QuickMenuUpdateInfo,
};
use crate::quota_popup::{PopupEvent, QuotaPopup};
use crate::taskbar_widget::{TaskbarWidget, WidgetAppearance, WidgetEvent, WidgetProviderSection};
use crate::tray_icon::{TrayEvent, TrayIcon};
use crate::updater::{AutoUpdaterHandle, UpdateSnapshot, UpdateStatus, UpdaterConfig};
use crate::ws_monitor::{MonitorCommand, MonitorUpdate, QuotaMonitorHandle};

const APP_VERSION: &str = env!("COCKPIT_APP_VERSION");
const INSTANCE_MUTEX_NAME: &str = "CockpitOverlay.SingleInstance";
const INSTANCE_WAKE_NAME: &str = "CockpitOverlay.SingleInstance.Wake";
const HOST_CLASS_NAME: &str = "CockpitOverlayRustMessageHost";
const EVENT_MODIFY_STATE_FLAG: u32 = 0x0002;

const WM_APP_EVENT: u32 = WM_APP + 10;
const TIMER_OPEN_HOVER: usize = 1;
const TIMER_CLOSE_HOVER: usize = 2;
const TIMER_UI_TICK: usize = 3;
const TIMER_DISPLAY_SYNC: usize = 4;

enum AppEvent {
    MonitorUpdated(MonitorUpdate),
    ExternalProviderUpdated(ExternalProviderSnapshot),
    ContextUpdated(Option<ActiveSessionContext>),
    UpdateStatusChanged(UpdateSnapshot),
    UiMessage(UiToHostMessage),
    Wake,
    ThemeChanged,
    DisplayChanged,
}

thread_local! {
    static HOST_HWND_CELL: RefCell<isize> = const { RefCell::new(0) };
    static HOST_EVENT_TX: RefCell<Option<mpsc::Sender<AppEvent>>> = const { RefCell::new(None) };
}

struct CliArgs {
    config_path: Option<PathBuf>,
    ui_exe: Option<PathBuf>,
    pipe_name: String,
    explicit_pipe: bool,
    show_version: bool,
    run_check: bool,
    probe_providers: bool,
    check_update: bool,
    wait_pid: Option<u32>,
    allow_multiple: bool,
}

fn parse_args() -> CliArgs {
    let mut out = CliArgs {
        config_path: None,
        ui_exe: None,
        pipe_name: "CockpitOverlay.Ipc".to_string(),
        explicit_pipe: false,
        show_version: false,
        run_check: false,
        probe_providers: false,
        check_update: false,
        wait_pid: None,
        allow_multiple: false,
    };
    let args: Vec<String> = std::env::args().skip(1).collect();
    let mut i = 0;
    while i < args.len() {
        match args[i].as_str() {
            "--version" => out.show_version = true,
            "--check" => out.run_check = true,
            "--probe-providers" => out.probe_providers = true,
            "--check-update" => out.check_update = true,
            "--allow-multiple" => out.allow_multiple = true,
            "--wait-pid" if i + 1 < args.len() => {
                i += 1;
                out.wait_pid = args[i].trim().parse::<u32>().ok();
            }
            "--config" if i + 1 < args.len() => {
                i += 1;
                out.config_path = Some(PathBuf::from(&args[i]));
            }
            "--ui-exe" if i + 1 < args.len() => {
                i += 1;
                out.ui_exe = Some(PathBuf::from(&args[i]));
            }
            "--pipe" if i + 1 < args.len() => {
                i += 1;
                if !args[i].trim().is_empty() {
                    out.pipe_name = args[i].trim().to_string();
                    out.explicit_pipe = true;
                }
            }
            _ => {}
        }
        i += 1;
    }
    out
}

fn resolve_config_path(explicit: Option<&Path>) -> PathBuf {
    explicit.map(Path::to_path_buf).unwrap_or_else(|| {
        std::env::current_exe()
            .ok()
            .and_then(|p| p.parent().map(|d| d.join("cockpit-overlay.json")))
            .unwrap_or_else(|| PathBuf::from("cockpit-overlay.json"))
    })
}

fn build_relaunch_args(cli: &CliArgs) -> Vec<String> {
    let mut args = Vec::new();
    if let Some(ref cfg) = cli.config_path {
        args.push("--config".to_string());
        args.push(cfg.to_string_lossy().into_owned());
    }
    if let Some(ref ui) = cli.ui_exe {
        args.push("--ui-exe".to_string());
        args.push(ui.to_string_lossy().into_owned());
    }
    if cli.explicit_pipe {
        args.push("--pipe".to_string());
        args.push(cli.pipe_name.clone());
    }
    if cli.allow_multiple {
        args.push("--allow-multiple".to_string());
    }
    args
}

fn main() {
    let cli = parse_args();
    if cli.show_version {
        println!("cockpit-overlay-host {APP_VERSION}");
        return;
    }
    if cli.run_check {
        let probe = HostToUiMessage::Shutdown;
        if let Ok(json) = serde_json::to_string(&probe) {
            println!("ok: {json}");
        }
        return;
    }
    if cli.probe_providers {
        let config_path = resolve_config_path(cli.config_path.as_deref());
        let cfg = OverlayConfig::load(&config_path);
        let ext_cfg = ExternalProvidersConfig::from(&cfg);
        let snapshots = cli_providers::probe_all_once(&ext_cfg, APP_VERSION);
        match serde_json::to_string_pretty(&snapshots) {
            Ok(json) => println!("{json}"),
            Err(e) => eprintln!("Failed to serialize snapshots: {e}"),
        }
        return;
    }
    if cli.check_update {
        let config_path = resolve_config_path(cli.config_path.as_deref());
        let cfg = OverlayConfig::load(&config_path);
        let snap = updater::check_once_cli(&cfg, APP_VERSION);
        match &snap.status {
            UpdateStatus::UpToDate => println!("up to date: v{APP_VERSION}"),
            UpdateStatus::Available {
                version,
                release_url,
                ..
            } => {
                println!("update available: v{version} ({release_url})");
            }
            UpdateStatus::Error { message, .. } => {
                eprintln!("update check failed: {message}");
                std::process::exit(1);
            }
            other => println!("{other:?}"),
        }
        return;
    }

    if let Some(pid) = cli.wait_pid {
        updater::wait_for_process_exit(pid, Duration::from_secs(12));
    }

    unsafe {
        SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2);
    }

    let mutex_handle = if cli.allow_multiple {
        std::ptr::null_mut()
    } else {
        let mutex_name = to_wide(INSTANCE_MUTEX_NAME);
        let h = unsafe { CreateMutexW(std::ptr::null(), 1, mutex_name.as_ptr()) };
        if !h.is_null() && unsafe { GetLastError() } == ERROR_ALREADY_EXISTS {
            let wake_name = to_wide(INSTANCE_WAKE_NAME);
            unsafe {
                let ev = OpenEventW(EVENT_MODIFY_STATE_FLAG, 0, wake_name.as_ptr());
                if !ev.is_null() {
                    SetEvent(ev);
                    CloseHandle(ev);
                }
                CloseHandle(h);
            }
            return;
        }
        h
    };

    let relaunch_args = build_relaunch_args(&cli);
    let config_path = resolve_config_path(cli.config_path.as_deref());

    run_host(config_path, cli.ui_exe, cli.pipe_name, relaunch_args);

    if !mutex_handle.is_null() {
        unsafe {
            CloseHandle(mutex_handle);
        }
    }
}

fn run_host(
    config_path: PathBuf,
    ui_exe: Option<PathBuf>,
    pipe_name: String,
    relaunch_args: Vec<String>,
) {
    let cleanup_thread = thread::Builder::new()
        .name("cockpit-update-cleanup".into())
        .spawn(|| {
            if let Ok(exe) = std::env::current_exe() {
                updater::cleanup_stale_update_files(&exe);
            }
        })
        .ok();

    let renderer = Rc::new(RefCell::new(
        D2dRenderer::new().expect("failed to initialize Direct2D software renderer"),
    ));

    let (ev_tx, ev_rx) = mpsc::channel::<AppEvent>();
    HOST_EVENT_TX.with(|c| *c.borrow_mut() = Some(ev_tx.clone()));

    let host_hwnd = create_host_window();
    HOST_HWND_CELL.with(|c| *c.borrow_mut() = host_hwnd);

    let post_event = |tx: &mpsc::Sender<AppEvent>, ev: AppEvent| {
        if tx.send(ev).is_ok() && host_hwnd != 0 {
            unsafe {
                PostMessageW(host_hwnd as _, WM_APP_EVENT, 0, 0);
            }
        }
    };

    // Single-instance wake listener
    let wake_stop = Arc::new(AtomicBool::new(false));
    let wake_name = to_wide(INSTANCE_WAKE_NAME);
    let wake_event = unsafe { CreateEventW(std::ptr::null(), 0, 0, wake_name.as_ptr()) };
    let wake_thread = if !wake_event.is_null() {
        let stop_flag = Arc::clone(&wake_stop);
        let tx = ev_tx.clone();
        let ev_raw = wake_event as isize;
        Some(thread::spawn(move || {
            while !stop_flag.load(Ordering::Acquire) {
                let wait = unsafe { WaitForSingleObject(ev_raw as HANDLE, INFINITE) };
                if stop_flag.load(Ordering::Acquire) || wait != 0 {
                    break;
                }
                if tx.send(AppEvent::Wake).is_ok() && host_hwnd != 0 {
                    unsafe {
                        PostMessageW(host_hwnd as _, WM_APP_EVENT, 0, 0);
                    }
                }
            }
        }))
    } else {
        None
    };

    let mut cfg = OverlayConfig::load(&config_path);
    let mut autostart_enabled = config::is_autostart_enabled(None);

    let tray = TrayIcon::new(APP_VERSION);
    let popup = QuotaPopup::new(Rc::clone(&renderer));
    popup.set_backdrop(&cfg.popup_blur_mode, cfg.popup_opacity);
    popup.set_others_expanded(cfg.popup_others_expanded);
    let quick_menu = QuickMenu::new(Rc::clone(&renderer));
    quick_menu.set_backdrop(&cfg.popup_blur_mode, cfg.popup_opacity);

    let ctx_dirs = Arc::new(Mutex::new((
        cfg.antigravity_data_dir.clone(),
        cfg.antigravity_cli_data_dir.clone(),
    )));
    let ctx_wake = Arc::new((Mutex::new(false), Condvar::new()));
    let ctx_stop = Arc::new(AtomicBool::new(false));
    let ctx_thread = {
        let dirs = Arc::clone(&ctx_dirs);
        let wake = Arc::clone(&ctx_wake);
        let stop = Arc::clone(&ctx_stop);
        let tx = ev_tx.clone();
        thread::Builder::new()
            .name("cockpit-ctx-monitor".into())
            .spawn(move || {
                let mut last: Option<ActiveSessionContext> = None;
                let mut first = true;
                while !stop.load(Ordering::Acquire) {
                    let (ide, cli) = dirs
                        .lock()
                        .map(|g| g.clone())
                        .unwrap_or((None, None));
                    let next = context_monitor::scan_latest_active_session(
                        ide.as_deref(),
                        cli.as_deref(),
                    );
                    if first || next != last {
                        first = false;
                        last = next.clone();
                        if tx.send(AppEvent::ContextUpdated(next)).is_ok() && host_hwnd != 0 {
                            unsafe {
                                PostMessageW(host_hwnd as _, WM_APP_EVENT, 0, 0);
                            }
                        }
                    }

                    let (lock, cvar) = &*wake;
                    let guard = lock.lock().unwrap();
                    let (mut g, _) = cvar
                        .wait_timeout_while(guard, Duration::from_secs(5), |flag| {
                            !*flag && !stop.load(Ordering::Acquire)
                        })
                        .unwrap();
                    *g = false;
                }
            })
            .expect("spawn context monitor thread")
    };

    let mut bridge = {
        let tx = ev_tx.clone();
        UiHostBridge::start(
            pipe_name,
            config_path.clone(),
            ui_exe,
            Box::new(move |msg| {
                if tx.send(AppEvent::UiMessage(msg)).is_ok() && host_hwnd != 0 {
                    unsafe {
                        PostMessageW(host_hwnd as _, WM_APP_EVENT, 0, 0);
                    }
                }
            }),
        )
    };

    let mut monitor = {
        let tx = ev_tx.clone();
        QuotaMonitorHandle::start(
            cfg.antigravity_enabled,
            cfg.cockpit_data_dir.clone(),
            cfg.poll_interval_seconds as u64,
            cfg.switch_platform.clone(),
            Box::new(move |upd| {
                if tx.send(AppEvent::MonitorUpdated(upd)).is_ok() && host_hwnd != 0 {
                    unsafe {
                        PostMessageW(host_hwnd as _, WM_APP_EVENT, 0, 0);
                    }
                }
            }),
        )
    };

    let mut external_monitor = {
        let tx = ev_tx.clone();
        ExternalProvidersHandle::start(
            ExternalProvidersConfig::from(&cfg),
            APP_VERSION.to_string(),
            Box::new(move |snap| {
                if tx.send(AppEvent::ExternalProviderUpdated(snap)).is_ok() && host_hwnd != 0 {
                    unsafe {
                        PostMessageW(host_hwnd as _, WM_APP_EVENT, 0, 0);
                    }
                }
            }),
        )
    };

    let mut updater = {
        let tx = ev_tx.clone();
        AutoUpdaterHandle::start(
            UpdaterConfig::from(&cfg),
            APP_VERSION.to_string(),
            Box::new(move |snap| {
                if tx.send(AppEvent::UpdateStatusChanged(snap)).is_ok() && host_hwnd != 0 {
                    unsafe {
                        PostMessageW(host_hwnd as _, WM_APP_EVENT, 0, 0);
                    }
                }
            }),
        )
    };

    let initial_codex = initial_external_provider_snapshot(&cfg, ProviderKind::Codex);
    let initial_claude = initial_external_provider_snapshot(&cfg, ProviderKind::Claude);
    let initial_monitor = initial_antigravity_monitor_update(cfg.antigravity_enabled);
    let initial_update = UpdateSnapshot::initial(&cfg.update_mode, false);

    tray.set_update_snapshot(&initial_update);

    let mut state = HostState {
        config_path: &config_path,
        cfg: &mut cfg,
        autostart_enabled: &mut autostart_enabled,
        renderer,
        widgets: HashMap::new(),
        popup: &popup,
        quick_menu: &quick_menu,
        tray: &tray,
        bridge: &mut bridge,
        monitor: &mut monitor,
        external_monitor: &mut external_monitor,
        updater: &mut updater,
        relaunch_args,
        ctx_dirs: &ctx_dirs,
        ctx_wake: &ctx_wake,
        host_hwnd,
        hover_device: None,
        menu_target_device: None,
        appearance_target_device: None,
        popup_visible: false,
        popup_hover: false,
        last_monitor: initial_monitor,
        external_providers: [initial_codex, initial_claude],
        last_context: None,
        last_update: initial_update,
        manual_install_requested: false,
    };

    state.sync_widgets();
    state.refresh_views();

    if host_hwnd != 0 {
        unsafe {
            SetTimer(host_hwnd as _, TIMER_UI_TICK, 30_000, None);
            SetTimer(host_hwnd as _, TIMER_DISPLAY_SYNC, 4_000, None);
        }
    }

    let _ = post_event;

    let mut msg: MSG = unsafe { std::mem::zeroed() };
    loop {
        let ret = unsafe { GetMessageW(&mut msg, std::ptr::null_mut(), 0, 0) };
        if ret <= 0 {
            break;
        }
        unsafe {
            TranslateMessage(&msg);
            DispatchMessageW(&msg);
        }

        if state.process_pending(&ev_rx) {
            break;
        }
    }

    if host_hwnd != 0 {
        unsafe {
            KillTimer(host_hwnd as _, TIMER_OPEN_HOVER);
            KillTimer(host_hwnd as _, TIMER_CLOSE_HOVER);
            KillTimer(host_hwnd as _, TIMER_UI_TICK);
            KillTimer(host_hwnd as _, TIMER_DISPLAY_SYNC);
        }
    }

    state.widgets.clear();
    bridge.shutdown();
    monitor.shutdown();
    external_monitor.shutdown();
    updater.shutdown();
    if let Some(ct) = cleanup_thread {
        let _ = ct.join();
    }

    ctx_stop.store(true, Ordering::Release);
    {
        let (lock, cvar) = &*ctx_wake;
        if let Ok(mut g) = lock.lock() {
            *g = true;
            cvar.notify_all();
        }
    }
    let _ = ctx_thread.join();

    wake_stop.store(true, Ordering::Release);
    if !wake_event.is_null() {
        unsafe {
            SetEvent(wake_event);
        }
    }
    if let Some(wt) = wake_thread {
        let _ = wt.join();
    }
    if !wake_event.is_null() {
        unsafe {
            CloseHandle(wake_event);
        }
    }

    if host_hwnd != 0 {
        HOST_HWND_CELL.with(|c| *c.borrow_mut() = 0);
        unsafe {
            DestroyWindow(host_hwnd as _);
        }
    }
    HOST_EVENT_TX.with(|c| *c.borrow_mut() = None);
}

struct HostState<'a> {
    config_path: &'a Path,
    cfg: &'a mut OverlayConfig,
    autostart_enabled: &'a mut bool,
    renderer: Rc<RefCell<D2dRenderer>>,
    widgets: HashMap<String, TaskbarWidget>,
    popup: &'a QuotaPopup,
    quick_menu: &'a QuickMenu,
    tray: &'a TrayIcon,
    bridge: &'a mut UiHostBridge,
    monitor: &'a mut QuotaMonitorHandle,
    external_monitor: &'a mut ExternalProvidersHandle,
    updater: &'a mut AutoUpdaterHandle,
    relaunch_args: Vec<String>,
    ctx_dirs: &'a Arc<Mutex<(Option<String>, Option<String>)>>,
    ctx_wake: &'a Arc<(Mutex<bool>, Condvar)>,
    host_hwnd: isize,
    hover_device: Option<String>,
    menu_target_device: Option<String>,
    appearance_target_device: Option<String>,
    popup_visible: bool,
    popup_hover: bool,
    last_monitor: MonitorUpdate,
    external_providers: [ExternalProviderSnapshot; 2],
    last_context: Option<ActiveSessionContext>,
    last_update: UpdateSnapshot,
    manual_install_requested: bool,
}

impl HostState<'_> {
    fn process_pending(&mut self, ev_rx: &mpsc::Receiver<AppEvent>) -> bool {
        let mut quit = false;

        for wev in taskbar_widget::drain_widget_events() {
            self.handle_widget_event(wev);
        }
        for pev in quota_popup::drain_popup_events() {
            self.handle_popup_event(pev);
        }
        let timers = TIMER_CALLBACK_QUEUE.with(|q| std::mem::take(&mut *q.borrow_mut()));
        for tid in timers {
            if self.on_timer(tid) {
                quit = true;
            }
        }
        for tev in tray_icon::drain_tray_events() {
            if self.handle_tray_event(tev) {
                quit = true;
            }
        }
        for qev in quick_menu::drain_quick_menu_events() {
            if self.handle_quick_menu_event(qev) {
                quit = true;
            }
        }
        while let Ok(aev) = ev_rx.try_recv() {
            if self.handle_app_event(aev) {
                quit = true;
            }
        }

        if quit {
            unsafe {
                PostQuitMessage(0);
            }
        }
        quit
    }

    fn handle_app_event(&mut self, ev: AppEvent) -> bool {
        match ev {
            AppEvent::MonitorUpdated(upd) => {
                self.last_monitor = upd;
                self.refresh_views();
                false
            }
            AppEvent::ExternalProviderUpdated(snap) => {
                match snap.provider {
                    ProviderKind::Codex => self.external_providers[0] = snap,
                    ProviderKind::Claude => self.external_providers[1] = snap,
                    ProviderKind::Antigravity => {}
                }
                self.refresh_views();
                false
            }
            AppEvent::ContextUpdated(ctx) => {
                self.last_context = ctx;
                self.refresh_views();
                false
            }
            AppEvent::UpdateStatusChanged(snap) => {
                self.last_update = snap;
                if matches!(
                    self.last_update.status,
                    UpdateStatus::Error { .. } | UpdateStatus::UpToDate
                ) {
                    self.manual_install_requested = false;
                }
                self.sync_tray_update_state();
                if matches!(
                    self.last_update.status,
                    UpdateStatus::ReadyToInstall {
                        auto_install_requested: true,
                        ..
                    }
                ) {
                    let require_idle = !self.manual_install_requested
                        && self.cfg.update_mode == UPDATE_MODE_AUTO;
                    return self.try_apply_pending_update(require_idle);
                }
                false
            }
            AppEvent::Wake => {
                self.hide_quick_menu();
                self.toggle_popup(None);
                false
            }
            AppEvent::ThemeChanged => {
                self.refresh_views();
                false
            }
            AppEvent::DisplayChanged => {
                self.sync_widgets();
                self.refresh_views();
                false
            }
            AppEvent::UiMessage(msg) => {
                match msg {
                    UiToHostMessage::Hello { .. } => {
                        self.push_state_to_bridge();
                    }
                    UiToHostMessage::Refresh => {
                        if self.cfg.antigravity_enabled {
                            self.monitor.send(MonitorCommand::Refresh { force: true });
                        }
                        self.external_monitor.refresh_all();
                    }
                    UiToHostMessage::SwitchAccount { account_id } => {
                        self.monitor.send(MonitorCommand::SwitchAccount { account_id });
                    }
                    UiToHostMessage::OpenDashboard => {
                        self.popup_visible = false;
                        self.popup_hover = false;
                    }
                    UiToHostMessage::PopupHover { inside } => {
                        self.popup_hover = inside;
                        if inside {
                            self.kill_timer(TIMER_CLOSE_HOVER);
                        } else {
                            self.schedule_close_popup();
                        }
                    }
                    UiToHostMessage::PopupVisibility { visible } => {
                        self.popup_visible = visible;
                        if !visible {
                            self.popup_hover = false;
                        }
                    }
                    UiToHostMessage::ConfigChanged => {
                        self.reload_config_and_apply();
                    }
                    UiToHostMessage::CenterWidget => {
                        let target = self.appearance_target_device.clone();
                        self.center_widget(target.as_deref());
                    }
                    UiToHostMessage::SetAutostart { enabled } => {
                        if config::set_autostart(enabled, None) {
                            *self.autostart_enabled = config::is_autostart_enabled(None);
                        }
                        self.refresh_views();
                    }
                }
                false
            }
        }
    }

    fn handle_widget_event(&mut self, ev: WidgetEvent) {
        match ev {
            WidgetEvent::Clicked => {
                self.kill_timer(TIMER_OPEN_HOVER);
                self.hide_quick_menu();
                self.hide_popup();
                self.bridge.show_ui(UiMode::Dashboard, None);
            }
            WidgetEvent::RightMouseDown => {
                self.kill_timer(TIMER_OPEN_HOVER);
                self.hide_quick_menu();
                self.hide_popup();
            }
            WidgetEvent::RightClicked { device_name } => {
                self.open_context_menu(Some(device_name));
            }
            WidgetEvent::HoverEntered { device_name } => {
                if self.quick_menu.is_visible() {
                    return;
                }
                self.hover_device = Some(device_name.clone());
                self.kill_timer(TIMER_CLOSE_HOVER);
                if self.popup_visible {
                    self.show_popup(Some(&device_name));
                } else {
                    self.set_timer(TIMER_OPEN_HOVER, 180);
                }
            }
            WidgetEvent::HoverLeft { device_name } => {
                if self.hover_device.as_deref() == Some(device_name.as_str()) {
                    self.hover_device = None;
                }
                self.kill_timer(TIMER_OPEN_HOVER);
                self.schedule_close_popup();
            }
            WidgetEvent::Moved {
                device_name,
                is_primary,
                offset,
            } => {
                self.cfg.set_display_offset(&device_name, is_primary, offset);
                let _ = self.cfg.save(self.config_path);
            }
        }
    }

    fn handle_popup_event(&mut self, ev: PopupEvent) {
        match ev {
            PopupEvent::Refresh => {
                if self.cfg.antigravity_enabled {
                    self.monitor.send(MonitorCommand::Refresh { force: true });
                }
                self.external_monitor.refresh_all();
            }
            PopupEvent::SwitchAccount(account_id) => {
                self.monitor.send(MonitorCommand::SwitchAccount { account_id });
            }
            PopupEvent::OthersExpandedChanged(expanded) => {
                if self.cfg.popup_others_expanded != expanded {
                    self.cfg.popup_others_expanded = expanded;
                    let _ = self.cfg.save(self.config_path);
                }
            }
            PopupEvent::HoverChanged(inside) => {
                self.popup_hover = inside;
                if inside {
                    self.kill_timer(TIMER_CLOSE_HOVER);
                } else {
                    self.schedule_close_popup();
                }
            }
        }
    }

    fn handle_tray_event(&mut self, ev: TrayEvent) -> bool {
        match ev {
            TrayEvent::TogglePopup => {
                self.hide_quick_menu();
                self.toggle_popup(None);
                false
            }
            TrayEvent::MenuOpened => {
                self.open_context_menu(None);
                false
            }
        }
    }

    fn handle_quick_menu_event(&mut self, ev: QuickMenuEvent) -> bool {
        match ev {
            QuickMenuEvent::OpenTokenUsage => {
                self.kill_timer(TIMER_OPEN_HOVER);
                self.hide_popup();
                self.bridge.show_ui(UiMode::Dashboard, None);
                false
            }
            QuickMenuEvent::ForceRefresh => {
                if self.cfg.antigravity_enabled {
                    self.monitor.send(MonitorCommand::Refresh { force: true });
                }
                self.external_monitor.refresh_all();
                false
            }
            QuickMenuEvent::ToggleWidget => {
                let currently_on = self.cfg.widget_enabled && !self.widgets.is_empty();
                self.cfg.widget_enabled = !currently_on;
                if self.cfg.widget_enabled
                    && self
                        .cfg
                        .widget_displays
                        .as_ref()
                        .map(|d| d.is_empty())
                        .unwrap_or(false)
                {
                    self.cfg.widget_displays = None;
                }
                let _ = self.cfg.save(self.config_path);
                self.sync_widgets();
                self.refresh_views();
                false
            }
            QuickMenuEvent::TogglePin => {
                self.cfg.widget_pinned = !self.cfg.widget_pinned;
                let _ = self.cfg.save(self.config_path);
                let app = WidgetAppearance::from(&*self.cfg);
                for w in self.widgets.values() {
                    w.set_appearance(app.clone());
                }
                self.refresh_views();
                false
            }
            QuickMenuEvent::ToggleFixedPosition => {
                let next = !self.cfg.widget_fixed_position;
                self.convert_widget_offsets_for_mode(next);
                self.cfg.widget_fixed_position = next;
                let _ = self.cfg.save(self.config_path);
                let app = WidgetAppearance::from(&*self.cfg);
                for w in self.widgets.values() {
                    w.set_appearance(app.clone());
                }
                self.refresh_views();
                false
            }
            QuickMenuEvent::CenterWidget => {
                let target = self.menu_target_device.clone();
                self.center_widget(target.as_deref());
                false
            }
            QuickMenuEvent::OpenSettings => {
                self.kill_timer(TIMER_OPEN_HOVER);
                self.hide_popup();
                let target = self
                    .menu_target_device
                    .take()
                    .or_else(|| self.hover_device.clone());
                self.appearance_target_device = target.clone();
                let anchor = self.resolve_anchor(target.as_deref());
                self.bridge.show_ui(UiMode::Appearance, Some(anchor));
                false
            }
            QuickMenuEvent::DisplayToggled {
                device_name,
                enabled,
            } => {
                let taskbars = taskbar_discovery::get_taskbars();
                self.cfg.set_display_enabled(
                    &device_name,
                    enabled,
                    taskbars
                        .iter()
                        .map(|t| (t.device_name.as_str(), t.is_primary)),
                );
                if enabled && !self.cfg.widget_enabled {
                    self.cfg.widget_enabled = true;
                }
                let _ = self.cfg.save(self.config_path);
                self.sync_widgets();
                self.refresh_views();
                false
            }
            QuickMenuEvent::ProviderToggled { provider, enabled } => {
                self.cfg.set_provider_enabled(provider, enabled);
                let _ = self.cfg.save(self.config_path);
                if provider == ProviderKind::Antigravity {
                    self.last_monitor = initial_antigravity_monitor_update(enabled);
                    self.monitor.send(MonitorCommand::UpdateConfig {
                        enabled,
                        override_dir: self.cfg.cockpit_data_dir.clone(),
                        poll_interval_secs: self.cfg.poll_interval_seconds as u64,
                        switch_platform: self.cfg.switch_platform.clone(),
                    });
                } else {
                    let next_snap = if enabled {
                        ExternalProviderSnapshot::empty(
                            provider,
                            ExternalProviderStatus::Loading,
                            Some(format!("Checking {} quotas…", provider.display_name())),
                        )
                    } else {
                        ExternalProviderSnapshot::empty(
                            provider,
                            ExternalProviderStatus::Disabled,
                            None,
                        )
                    };
                    match provider {
                        ProviderKind::Codex => self.external_providers[0] = next_snap,
                        ProviderKind::Claude => self.external_providers[1] = next_snap,
                        ProviderKind::Antigravity => {}
                    }
                    self.external_monitor
                        .update_config(ExternalProvidersConfig::from(&*self.cfg));
                }
                self.refresh_views();
                false
            }
            QuickMenuEvent::WidgetProviderToggled { provider, enabled } => {
                self.cfg.set_widget_provider_enabled(provider, enabled);
                if enabled && !self.cfg.widget_enabled {
                    self.cfg.widget_enabled = true;
                }
                let _ = self.cfg.save(self.config_path);
                self.sync_widgets();
                self.refresh_views();
                false
            }
            QuickMenuEvent::CheckForUpdates => {
                self.manual_install_requested = false;
                self.updater.check_now();
                false
            }
            QuickMenuEvent::InstallUpdate => {
                self.manual_install_requested = true;
                if matches!(self.last_update.status, UpdateStatus::ReadyToInstall { .. }) {
                    return self.try_apply_pending_update(false);
                }
                self.updater.install_now();
                false
            }
            QuickMenuEvent::OpenUpdateReleasePage => {
                let url = match &self.last_update.status {
                    UpdateStatus::Available { release_url, .. }
                    | UpdateStatus::ReadyToInstall { release_url, .. } => {
                        Some(release_url.as_str())
                    }
                    UpdateStatus::Error { release_url, .. } => release_url.as_deref(),
                    _ => None,
                };
                if let Some(u) = url {
                    let _ = updater::open_url_in_browser(u);
                }
                false
            }
            QuickMenuEvent::Exit => true,
        }
    }

    fn build_quick_menu_state(&self) -> QuickMenuState {
        let any_ext_visible = self.external_providers.iter().any(|p| p.is_visible());
        let any_ext_refreshing = self.external_providers.iter().any(|p| p.is_refreshing);
        let ag_refreshing = self.cfg.antigravity_enabled && self.last_monitor.is_refreshing;
        let is_refreshing = ag_refreshing || any_ext_refreshing;
        let refresh_enabled = ((self.cfg.antigravity_enabled
            && self.last_monitor.snapshot.state == ConnectionState::Connected)
            || any_ext_visible)
            && !is_refreshing;

        let providers = cli_providers::detect_installed_cli_providers(self.cfg)
            .into_iter()
            .map(|p| QuickMenuProviderRow {
                provider: p.provider,
                display_name: p.display_name,
                tracked: p.enabled,
                widget_shown: p.enabled && self.cfg.is_widget_provider_enabled(p.provider),
            })
            .collect();

        let displays = taskbar_discovery::get_taskbars()
            .into_iter()
            .map(|t| {
                let resolution_label =
                    if t.monitor_rect.width() > 0 && t.monitor_rect.height() > 0 {
                        format!("{}×{}", t.monitor_rect.width(), t.monitor_rect.height())
                    } else {
                        String::new()
                    };
                let enabled = self.cfg.is_display_enabled(&t.device_name, t.is_primary);
                QuickMenuDisplayItem {
                    device_name: t.device_name,
                    display_index: t.display_index,
                    is_primary: t.is_primary,
                    resolution_label,
                    enabled,
                }
            })
            .collect();

        QuickMenuState {
            app_version: APP_VERSION.to_string(),
            refresh_enabled,
            is_refreshing,
            widget_on: self.cfg.widget_enabled && !self.widgets.is_empty(),
            widget_pinned: self.cfg.widget_pinned,
            widget_fixed_position: self.cfg.widget_fixed_position,
            providers,
            displays,
            update: QuickMenuUpdateInfo::from_snapshot(&self.last_update, APP_VERSION),
        }
    }

    fn resolve_menu_anchor(&self, preferred_device: Option<&str>) -> AnchorRect {
        if let Some(dev) = preferred_device {
            if let Some(w) = self.widgets.get(&dev.to_ascii_lowercase()) {
                let r = w.screen_rect();
                if r.width() > 0 && r.height() > 0 {
                    return AnchorRect {
                        left: r.left,
                        top: r.top,
                        right: r.right,
                        bottom: r.bottom,
                        scale: w.current_scale(),
                    };
                }
            }
        }

        let mut pt = POINT { x: 0, y: 0 };
        unsafe {
            GetCursorPos(&mut pt);
        }
        let scale = monitor_scale_at_point(pt)
            .or_else(|| {
                monitor_device_at_cursor(pt)
                    .and_then(|dev| self.widgets.get(&dev.to_ascii_lowercase()))
                    .map(|w| w.current_scale())
            })
            .unwrap_or(1.0);

        AnchorRect {
            left: pt.x - 10,
            top: pt.y - 10,
            right: pt.x + 10,
            bottom: pt.y + 10,
            scale,
        }
    }

    fn update_quick_menu_if_visible(&self) {
        if self.quick_menu.is_visible() {
            self.quick_menu.update_if_visible(self.build_quick_menu_state());
        }
    }

    fn hide_quick_menu(&self) {
        if self.quick_menu.is_visible() {
            self.quick_menu.hide();
        }
    }

    fn open_context_menu(&mut self, device_name: Option<String>) {
        self.kill_timer(TIMER_OPEN_HOVER);
        self.hide_popup();
        self.menu_target_device = device_name.clone();
        let anchor = self.resolve_menu_anchor(device_name.as_deref());
        let state = self.build_quick_menu_state();
        self.quick_menu.show(anchor, state);
    }

    fn center_widget(&mut self, preferred_device: Option<&str>) {
        if !self.cfg.widget_enabled || self.widgets.is_empty() {
            return;
        }
        let target_key = preferred_device
            .map(|d| d.to_ascii_lowercase())
            .filter(|k| self.widgets.contains_key(k))
            .or_else(|| {
                let mut pt = POINT { x: 0, y: 0 };
                if unsafe { GetCursorPos(&mut pt) } != 0 {
                    if let Some(dev) = monitor_device_at_cursor(pt) {
                        let k = dev.to_ascii_lowercase();
                        if self.widgets.contains_key(&k) {
                            return Some(k);
                        }
                    }
                }
                None
            })
            .or_else(|| {
                self.widgets
                    .iter()
                    .find(|(_, w)| w.is_primary())
                    .map(|(k, _)| k.clone())
            })
            .or_else(|| self.widgets.keys().next().cloned());

        let Some(key) = target_key else {
            return;
        };
        let Some(w) = self.widgets.get(&key) else {
            return;
        };

        let new_offset = w.centered_offset();
        w.set_offset(new_offset);
        self.cfg
            .set_display_offset(&w.device_name(), w.is_primary(), new_offset);
        let _ = self.cfg.save(self.config_path);
        w.render();
    }

    fn convert_widget_offsets_for_mode(&mut self, to_fixed: bool) {
        for w in self.widgets.values() {
            let new_offset = w.convert_offset_for_mode(to_fixed);
            w.set_offset(new_offset);
            self.cfg
                .set_display_offset(&w.device_name(), w.is_primary(), new_offset);
        }
    }

    fn reload_config_and_apply(&mut self) {
        let prev_fixed = self.cfg.widget_fixed_position;
        let prev_others = self.cfg.popup_others_expanded;
        let next_cfg = OverlayConfig::load(self.config_path);
        let ws_changed = next_cfg.antigravity_enabled != self.cfg.antigravity_enabled
            || next_cfg.cockpit_data_dir != self.cfg.cockpit_data_dir
            || next_cfg.poll_interval_seconds != self.cfg.poll_interval_seconds
            || next_cfg.switch_platform != self.cfg.switch_platform;
        let ctx_changed = next_cfg.antigravity_data_dir != self.cfg.antigravity_data_dir
            || next_cfg.antigravity_cli_data_dir != self.cfg.antigravity_cli_data_dir;
        let ext_changed = next_cfg.codex_enabled != self.cfg.codex_enabled
            || next_cfg.claude_enabled != self.cfg.claude_enabled
            || next_cfg.codex_poll_interval_seconds != self.cfg.codex_poll_interval_seconds
            || next_cfg.claude_poll_interval_seconds != self.cfg.claude_poll_interval_seconds
            || next_cfg.codex_cli_path != self.cfg.codex_cli_path
            || next_cfg.claude_cli_path != self.cfg.claude_cli_path;
        let update_changed = next_cfg.update_mode != self.cfg.update_mode
            || next_cfg.update_check_interval_minutes != self.cfg.update_check_interval_minutes
            || next_cfg.update_repo != self.cfg.update_repo;

        *self.cfg = next_cfg;
        if self.cfg.widget_fixed_position != prev_fixed && !self.widgets.is_empty() {
            self.convert_widget_offsets_for_mode(self.cfg.widget_fixed_position);
            let _ = self.cfg.save(self.config_path);
        }
        if ws_changed {
            if !self.cfg.antigravity_enabled {
                self.last_monitor = initial_antigravity_monitor_update(false);
            }
            self.monitor.send(MonitorCommand::UpdateConfig {
                enabled: self.cfg.antigravity_enabled,
                override_dir: self.cfg.cockpit_data_dir.clone(),
                poll_interval_secs: self.cfg.poll_interval_seconds as u64,
                switch_platform: self.cfg.switch_platform.clone(),
            });
        }
        if ext_changed {
            if !self.cfg.codex_enabled {
                self.external_providers[0] = ExternalProviderSnapshot::empty(
                    ProviderKind::Codex,
                    ExternalProviderStatus::Disabled,
                    None,
                );
            }
            if !self.cfg.claude_enabled {
                self.external_providers[1] = ExternalProviderSnapshot::empty(
                    ProviderKind::Claude,
                    ExternalProviderStatus::Disabled,
                    None,
                );
            }
            self.external_monitor
                .update_config(ExternalProvidersConfig::from(&*self.cfg));
        }
        if ctx_changed {
            if let Ok(mut g) = self.ctx_dirs.lock() {
                *g = (
                    self.cfg.antigravity_data_dir.clone(),
                    self.cfg.antigravity_cli_data_dir.clone(),
                );
            }
            let (lock, cvar) = &**self.ctx_wake;
            if let Ok(mut g) = lock.lock() {
                *g = true;
                cvar.notify_all();
            }
        }

        let app = WidgetAppearance::from(&*self.cfg);
        for w in self.widgets.values() {
            w.set_appearance(app.clone());
        }
        self.popup
            .set_backdrop(&self.cfg.popup_blur_mode, self.cfg.popup_opacity);
        self.quick_menu
            .set_backdrop(&self.cfg.popup_blur_mode, self.cfg.popup_opacity);
        if self.cfg.popup_others_expanded != prev_others {
            self.popup
                .set_others_expanded(self.cfg.popup_others_expanded);
        }
        if update_changed {
            self.updater.update_config(UpdaterConfig::from(&*self.cfg));
            self.last_update.mode = self.cfg.update_mode.clone();
            self.sync_tray_update_state();
        }
        self.sync_widgets();
        self.refresh_views();
    }

    fn sync_tray_update_state(&mut self) {
        self.tray.set_update_snapshot(&self.last_update);
        self.tray.update_state(
            self.cfg.antigravity_enabled,
            &self.last_monitor.snapshot,
            &self.external_providers,
            self.last_monitor.is_refreshing,
        );
        self.update_quick_menu_if_visible();
    }

    fn try_apply_pending_update(&mut self, require_idle: bool) -> bool {
        let UpdateStatus::ReadyToInstall {
            ref staged_path,
            ref release_url,
            auto_install_requested,
            ..
        } = self.last_update.status
        else {
            return false;
        };

        if !auto_install_requested && !self.manual_install_requested {
            return false;
        }

        if require_idle
            && (self.bridge.is_connected() || self.popup_visible || self.quick_menu.is_visible())
        {
            return false;
        }

        let Ok(current_exe) = std::env::current_exe() else {
            self.manual_install_requested = false;
            self.last_update.status = UpdateStatus::Error {
                message: "Unable to locate current executable".to_string(),
                release_url: Some(release_url.clone()),
            };
            self.sync_tray_update_state();
            return false;
        };

        let staged_path = staged_path.clone();
        let release_url = release_url.clone();
        match updater::apply_staged_update_and_relaunch(
            &current_exe,
            &staged_path,
            &self.relaunch_args,
        ) {
            Ok(()) => true,
            Err(err) => {
                self.manual_install_requested = false;
                self.last_update.status = UpdateStatus::Error {
                    message: err,
                    release_url: Some(release_url),
                };
                self.sync_tray_update_state();
                false
            }
        }
    }

    fn sync_widgets(&mut self) {
        if !self.cfg.widget_enabled {
            if !self.widgets.is_empty() {
                self.kill_timer(TIMER_OPEN_HOVER);
                self.hide_popup();
                self.widgets.clear();
                self.hover_device = None;
            }
            return;
        }

        let taskbars = taskbar_discovery::get_taskbars();
        let mut active_devices: HashSet<String> = HashSet::new();
        let appearance = WidgetAppearance::from(&*self.cfg);

        for target in &taskbars {
            if !self
                .cfg
                .is_display_enabled(&target.device_name, target.is_primary)
            {
                continue;
            }

            let key = target.device_name.to_ascii_lowercase();
            active_devices.insert(key.clone());

            if let Some(existing) = self.widgets.get(&key) {
                existing.update_target(target);
                existing.ensure_attached();
            } else {
                let offset = self
                    .cfg
                    .get_display_offset(&target.device_name, target.is_primary);
                let w = TaskbarWidget::new(
                    Rc::clone(&self.renderer),
                    target,
                    offset,
                    appearance.clone(),
                );
                let sections = build_widget_sections(
                    self.cfg.antigravity_enabled,
                    &self.last_monitor.snapshot,
                    self.last_context.as_ref(),
                    &self.external_providers,
                    WidgetProviderVisibility::from_config(&*self.cfg),
                );
                w.update(sections);
                self.widgets.insert(key, w);
            }
        }

        let hover_lower = self.hover_device.as_ref().map(|s| s.to_ascii_lowercase());
        self.widgets.retain(|k, _| {
            let keep = active_devices.contains(k);
            if !keep && hover_lower.as_deref() == Some(k.as_str()) {
                self.hover_device = None;
            }
            keep
        });
    }

    fn refresh_views(&mut self) {
        let snap = self.last_monitor.snapshot.clone();
        let ctx = self.last_context.clone();
        let sections = build_widget_sections(
            self.cfg.antigravity_enabled,
            &snap,
            ctx.as_ref(),
            &self.external_providers,
            WidgetProviderVisibility::from_config(&*self.cfg),
        );

        for w in self.widgets.values() {
            w.update(sections.clone());
        }

        self.popup.update_if_visible(
            self.cfg.antigravity_enabled,
            snap.clone(),
            self.external_providers.to_vec(),
            self.last_monitor.is_refreshing,
            self.last_monitor.switching_account_id.clone(),
            self.last_monitor.last_error_message.clone(),
            self.cfg.color_levels,
            ctx,
            self.cfg.context_bar,
        );

        self.tray.update_state(
            self.cfg.antigravity_enabled,
            &snap,
            &self.external_providers,
            self.last_monitor.is_refreshing,
        );

        self.update_quick_menu_if_visible();
        self.push_state_to_bridge();
    }

    fn push_state_to_bridge(&self) {
        self.bridge.set_latest_state(HostToUiMessage::State {
            snapshot: self.last_monitor.snapshot.clone(),
            is_refreshing: Some(self.last_monitor.is_refreshing),
            switching_account_id: self.last_monitor.switching_account_id.clone(),
            last_error_message: self.last_monitor.last_error_message.clone(),
            color_levels: Some(self.cfg.color_levels),
            show_context_bar: Some(self.cfg.context_bar),
            session_context: self.last_context.clone(),
            autostart_enabled: Some(*self.autostart_enabled),
        });
    }

    fn toggle_popup(&mut self, device: Option<&str>) {
        if self.popup_visible {
            self.hide_popup();
        } else {
            self.show_popup(device);
        }
    }

    fn show_popup(&mut self, device: Option<&str>) {
        if self.quick_menu.is_visible() {
            return;
        }
        self.popup
            .set_backdrop(&self.cfg.popup_blur_mode, self.cfg.popup_opacity);
        self.quick_menu
            .set_backdrop(&self.cfg.popup_blur_mode, self.cfg.popup_opacity);
        let anchor = self.resolve_anchor(device.or(self.hover_device.as_deref()));
        self.popup.show(
            anchor,
            self.cfg.antigravity_enabled,
            self.last_monitor.snapshot.clone(),
            self.external_providers.to_vec(),
            self.last_monitor.is_refreshing,
            self.last_monitor.switching_account_id.clone(),
            self.last_monitor.last_error_message.clone(),
            self.cfg.color_levels,
            self.last_context.clone(),
            self.cfg.context_bar,
        );
        self.popup_visible = true;
    }

    fn hide_popup(&mut self) {
        self.kill_timer(TIMER_CLOSE_HOVER);
        if self.popup_visible || self.popup.is_visible() {
            self.popup_visible = false;
            self.popup_hover = false;
            self.popup.hide();
        }
    }

    fn schedule_close_popup(&self) {
        if self.popup_visible || self.popup.is_visible() {
            self.set_timer(TIMER_CLOSE_HOVER, 260);
        }
    }

    fn resolve_anchor(&self, preferred_device: Option<&str>) -> AnchorRect {
        if let Some(dev) = preferred_device {
            if let Some(w) = self.widgets.get(&dev.to_ascii_lowercase()) {
                let r = w.screen_rect();
                if r.width() > 0 && r.height() > 0 {
                    return AnchorRect {
                        left: r.left,
                        top: r.top,
                        right: r.right,
                        bottom: r.bottom,
                        scale: w.current_scale(),
                    };
                }
            }
        }

        let mut pt = POINT { x: 0, y: 0 };
        if unsafe { GetCursorPos(&mut pt) } != 0 {
            if let Some(w) = self
                .widgets
                .values()
                .find(|w| w.screen_rect().contains(pt.x, pt.y))
            {
                let r = w.screen_rect();
                return AnchorRect {
                    left: r.left,
                    top: r.top,
                    right: r.right,
                    bottom: r.bottom,
                    scale: w.current_scale(),
                };
            }

            if let Some(dev) = monitor_device_at_cursor(pt) {
                if let Some(w) = self.widgets.get(&dev.to_ascii_lowercase()) {
                    let r = w.screen_rect();
                    if r.width() > 0 && r.height() > 0 {
                        return AnchorRect {
                            left: r.left,
                            top: r.top,
                            right: r.right,
                            bottom: r.bottom,
                            scale: w.current_scale(),
                        };
                    }
                }
            }
        }

        if let Some(w) = self
            .widgets
            .values()
            .find(|w| w.is_primary() && w.screen_rect().width() > 0)
            .or_else(|| self.widgets.values().find(|w| w.screen_rect().width() > 0))
        {
            let r = w.screen_rect();
            return AnchorRect {
                left: r.left,
                top: r.top,
                right: r.right,
                bottom: r.bottom,
                scale: w.current_scale(),
            };
        }

        AnchorRect {
            left: pt.x - 10,
            top: pt.y - 10,
            right: pt.x + 10,
            bottom: pt.y + 10,
            scale: 1.0,
        }
    }

    fn is_cursor_over_widget_or_popup(&self) -> bool {
        let mut pt = POINT { x: 0, y: 0 };
        if unsafe { GetCursorPos(&mut pt) } == 0 {
            return false;
        }
        if self
            .widgets
            .values()
            .any(|w| w.screen_rect().contains(pt.x, pt.y))
        {
            return true;
        }
        self.popup.is_screen_point_inside(pt.x, pt.y)
    }

    fn set_timer(&self, id: usize, ms: u32) {
        if self.host_hwnd != 0 {
            unsafe {
                SetTimer(self.host_hwnd as _, id, ms, None);
            }
        }
    }

    fn kill_timer(&self, id: usize) {
        if self.host_hwnd != 0 {
            unsafe {
                KillTimer(self.host_hwnd as _, id);
            }
        }
    }

    fn on_timer(&mut self, id: usize) -> bool {
        match id {
            TIMER_OPEN_HOVER => {
                self.kill_timer(TIMER_OPEN_HOVER);
                if self.quick_menu.is_visible() {
                    return false;
                }
                if self.hover_device.is_some() {
                    self.show_popup(None);
                }
            }
            TIMER_CLOSE_HOVER => {
                self.kill_timer(TIMER_CLOSE_HOVER);
                if !self.popup_hover && !self.is_cursor_over_widget_or_popup() {
                    self.hide_popup();
                }
            }
            TIMER_UI_TICK => {
                self.refresh_views();
                return self.try_apply_pending_update(true);
            }
            TIMER_DISPLAY_SYNC => {
                self.sync_widgets();
            }
            _ => {}
        }
        false
    }
}

fn initial_antigravity_monitor_update(enabled: bool) -> MonitorUpdate {
    let (state, status_message) = if enabled {
        (
            ConnectionState::Connecting,
            Some("Connecting to Cockpit Tools…".to_string()),
        )
    } else {
        (
            ConnectionState::Disconnected,
            Some("Antigravity disabled".to_string()),
        )
    };
    MonitorUpdate {
        snapshot: OverlaySnapshot {
            state,
            server_version: None,
            status_message,
            last_synced_at: None,
            active_account: None,
            other_accounts: Vec::new(),
        },
        is_refreshing: false,
        switching_account_id: None,
        last_error_message: None,
    }
}

fn external_provider_to_overlay_snapshot(ext: &ExternalProviderSnapshot) -> OverlaySnapshot {
    if ext.has_quotas() {
        let account = AccountQuotaState {
            id: ext.display_name.clone(),
            email: ext
                .email
                .clone()
                .unwrap_or_else(|| ext.display_name.clone()),
            name: Some(ext.display_name.clone()),
            is_current: true,
            disabled: false,
            subscription_tier: ext.subscription_tier.clone(),
            quota_status: "ok".to_string(),
            updated_at: ext.last_synced_at.clone(),
            is_stale: ext.is_stale,
            is_forbidden: false,
            five_hour: ext.five_hour.clone(),
            weekly: ext.weekly.clone(),
            extra_windows: ext.extra_windows.clone(),
        };
        return OverlaySnapshot {
            state: ConnectionState::Connected,
            server_version: None,
            status_message: None,
            last_synced_at: ext.last_synced_at.clone(),
            active_account: Some(account),
            other_accounts: Vec::new(),
        };
    }

    let (state, status_message) = match ext.status {
        ExternalProviderStatus::Loading => (ConnectionState::Connecting, None),
        ExternalProviderStatus::SignedOut => (ConnectionState::Unauthorized, None),
        ExternalProviderStatus::Error => (ConnectionState::Error, None),
        ExternalProviderStatus::Unsupported => {
            (ConnectionState::Disconnected, Some("no limits".to_string()))
        }
        _ => (ConnectionState::Disconnected, None),
    };

    OverlaySnapshot {
        state,
        server_version: None,
        status_message,
        last_synced_at: None,
        active_account: None,
        other_accounts: Vec::new(),
    }
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
struct WidgetProviderVisibility {
    antigravity: bool,
    codex: bool,
    claude: bool,
}

impl WidgetProviderVisibility {
    const fn all() -> Self {
        Self {
            antigravity: true,
            codex: true,
            claude: true,
        }
    }

    fn from_config(cfg: &OverlayConfig) -> Self {
        Self {
            antigravity: cfg.widget_antigravity_enabled,
            codex: cfg.widget_codex_enabled,
            claude: cfg.widget_claude_enabled,
        }
    }

    const fn is_enabled(self, provider: ProviderKind) -> bool {
        match provider {
            ProviderKind::Antigravity => self.antigravity,
            ProviderKind::Codex => self.codex,
            ProviderKind::Claude => self.claude,
        }
    }
}

fn build_widget_sections(
    antigravity_enabled: bool,
    monitor_snapshot: &OverlaySnapshot,
    last_context: Option<&ActiveSessionContext>,
    external_providers: &[ExternalProviderSnapshot],
    widget_visibility: WidgetProviderVisibility,
) -> Vec<WidgetProviderSection> {
    let any_tracked = antigravity_enabled || external_providers.iter().any(|p| p.is_visible());

    let mut sections = Vec::new();
    if antigravity_enabled && widget_visibility.antigravity {
        sections.push(WidgetProviderSection {
            provider: ProviderKind::Antigravity,
            title: ProviderKind::Antigravity.display_name().to_string(),
            snapshot: monitor_snapshot.clone(),
            session_context: last_context.cloned(),
            is_placeholder: false,
        });
    }

    for kind in [ProviderKind::Codex, ProviderKind::Claude] {
        if !widget_visibility.is_enabled(kind) {
            continue;
        }
        if let Some(ext) = external_providers
            .iter()
            .find(|p| p.provider == kind && p.is_visible())
        {
            sections.push(WidgetProviderSection {
                provider: kind,
                title: ext.display_name.clone(),
                snapshot: external_provider_to_overlay_snapshot(ext),
                session_context: None,
                is_placeholder: false,
            });
        }
    }

    if sections.is_empty() {
        let placeholder_status = if any_tracked { "popup only" } else { "disabled" };
        sections.push(WidgetProviderSection {
            provider: ProviderKind::Antigravity,
            title: "Quotas".to_string(),
            snapshot: OverlaySnapshot {
                state: ConnectionState::Disconnected,
                server_version: None,
                status_message: Some(placeholder_status.to_string()),
                last_synced_at: None,
                active_account: None,
                other_accounts: Vec::new(),
            },
            session_context: None,
            is_placeholder: true,
        });
    }

    sections
}

fn initial_external_provider_snapshot(
    cfg: &OverlayConfig,
    kind: ProviderKind,
) -> ExternalProviderSnapshot {
    let status = if !cfg.is_provider_enabled(kind) {
        ExternalProviderStatus::Disabled
    } else {
        let installed = match kind {
            ProviderKind::Codex => {
                cli_providers::resolve_codex_binary(cfg.codex_cli_path.as_deref())
                    .filter(|p| p.is_file())
                    .is_some()
            }
            ProviderKind::Claude => {
                cli_providers::resolve_claude_binary(cfg.claude_cli_path.as_deref())
                    .filter(|p| p.is_file())
                    .is_some()
            }
            ProviderKind::Antigravity => false,
        };
        if installed {
            ExternalProviderStatus::Loading
        } else {
            ExternalProviderStatus::NotInstalled
        }
    };
    ExternalProviderSnapshot::empty(kind, status, None)
}

fn monitor_scale_at_point(pt: POINT) -> Option<f64> {
    let hmon = unsafe { MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST) };
    if hmon.is_null() {
        return None;
    }
    let mut dpi_x = 0u32;
    let mut dpi_y = 0u32;
    let hr = unsafe { GetDpiForMonitor(hmon, MDT_EFFECTIVE_DPI, &mut dpi_x, &mut dpi_y) };
    if hr == 0 && dpi_x > 0 {
        Some(dpi_x as f64 / 96.0)
    } else {
        None
    }
}

fn monitor_device_at_cursor(pt: POINT) -> Option<String> {
    let hmon = unsafe { MonitorFromPoint(pt, MONITOR_DEFAULTTONEAREST) };
    if hmon.is_null() {
        return None;
    }
    let mut mi: MONITORINFOEXW = unsafe { std::mem::zeroed() };
    mi.monitorInfo.cbSize = std::mem::size_of::<MONITORINFOEXW>() as u32;
    if unsafe { GetMonitorInfoW(hmon, &mut mi.monitorInfo) } == 0 {
        return None;
    }
    let len = mi
        .szDevice
        .iter()
        .position(|&c| c == 0)
        .unwrap_or(mi.szDevice.len());
    let dev = String::from_utf16_lossy(&mi.szDevice[..len]);
    let trimmed = dev.trim();
    if trimmed.is_empty() {
        None
    } else {
        Some(trimmed.to_string())
    }
}

thread_local! {
    static TIMER_CALLBACK_QUEUE: RefCell<Vec<usize>> = const { RefCell::new(Vec::new()) };
}

fn create_host_window() -> isize {
    let cls = to_wide(HOST_CLASS_NAME);
    let hinst = unsafe { GetModuleHandleW(std::ptr::null()) };
    let wc = WNDCLASSEXW {
        cbSize: std::mem::size_of::<WNDCLASSEXW>() as u32,
        style: 0,
        lpfnWndProc: Some(host_wnd_proc),
        cbClsExtra: 0,
        cbWndExtra: 0,
        hInstance: hinst,
        hIcon: std::ptr::null_mut(),
        hCursor: std::ptr::null_mut(),
        hbrBackground: std::ptr::null_mut(),
        lpszMenuName: std::ptr::null(),
        lpszClassName: cls.as_ptr(),
        hIconSm: std::ptr::null_mut(),
    };
    unsafe {
        RegisterClassExW(&wc);
        let empty = to_wide("");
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
        ) as isize
    }
}

unsafe extern "system" fn host_wnd_proc(
    h: HWND,
    msg: u32,
    w: WPARAM,
    l: LPARAM,
) -> LRESULT {
    match msg {
        WM_TIMER => {
            TIMER_CALLBACK_QUEUE.with(|q| q.borrow_mut().push(w));
            return 0;
        }
        WM_SETTINGCHANGE => {
            taskbar_widget::invalidate_theme_cache();
            HOST_EVENT_TX.with(|tx| {
                if let Some(ref sender) = *tx.borrow() {
                    let _ = sender.send(AppEvent::ThemeChanged);
                }
            });
        }
        WM_DISPLAYCHANGE => {
            HOST_EVENT_TX.with(|tx| {
                if let Some(ref sender) = *tx.borrow() {
                    let _ = sender.send(AppEvent::DisplayChanged);
                }
            });
        }
        _ => {}
    }
    DefWindowProcW(h, msg, w, l)
}

fn to_wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(std::iter::once(0)).collect()
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::ipc::{QuotaWindow, SessionSurfaceKind};

    #[test]
    fn widget_sections_render_all_enabled_providers_or_placeholder() {
        let ag_snap = OverlaySnapshot {
            state: ConnectionState::Connected,
            server_version: Some("1.0.0".into()),
            status_message: None,
            last_synced_at: None,
            active_account: Some(AccountQuotaState {
                id: "ag-1".into(),
                email: "ag@example.com".into(),
                name: None,
                is_current: true,
                disabled: false,
                subscription_tier: Some("ULTRA".into()),
                quota_status: "ok".into(),
                updated_at: None,
                is_stale: false,
                is_forbidden: false,
                five_hour: Some(QuotaWindow {
                    id: "gemini-5h".into(),
                    label: "5h".into(),
                    percentage: 95,
                    reset_at: None,
                    is_exhausted: false,
                }),
                weekly: None,
                extra_windows: vec![],
            }),
            other_accounts: vec![],
        };
        let ctx = ActiveSessionContext {
            conversation_id: "c1".into(),
            title: "Task".into(),
            model_display_name: "Gemini".into(),
            provider_name: "Google".into(),
            surface: SessionSurfaceKind::VsCode,
            context_tokens: 1000,
            max_context_tokens: 100000,
            fill_percent: 1.0,
            updated_at: "2026-12-09T10:00:00Z".into(),
        };

        let loading_codex = ExternalProviderSnapshot::empty(
            ProviderKind::Codex,
            ExternalProviderStatus::Loading,
            None,
        );
        let mut ready_claude = ExternalProviderSnapshot::empty(
            ProviderKind::Claude,
            ExternalProviderStatus::Ready,
            None,
        );
        ready_claude.five_hour = Some(QuotaWindow {
            id: "claude-5h".into(),
            label: "5h".into(),
            percentage: 88,
            reset_at: None,
            is_exhausted: false,
        });

        // 1. All 3 active providers -> 3 sections in order Antigravity, Codex, Claude; context only on Antigravity.
        let three = build_widget_sections(
            true,
            &ag_snap,
            Some(&ctx),
            &[ready_claude.clone(), loading_codex.clone()],
            WidgetProviderVisibility::all(),
        );
        assert_eq!(three.len(), 3);
        assert_eq!(three[0].provider, ProviderKind::Antigravity);
        assert_eq!(three[0].session_context, Some(ctx.clone()));
        assert!(!three[0].is_placeholder);
        assert_eq!(three[1].provider, ProviderKind::Codex);
        assert_eq!(three[1].snapshot.state, ConnectionState::Connecting);
        assert_eq!(three[1].session_context, None);
        assert_eq!(three[2].provider, ProviderKind::Claude);
        assert_eq!(three[2].snapshot.state, ConnectionState::Connected);
        assert_eq!(
            three[2]
                .snapshot
                .active_account
                .as_ref()
                .unwrap()
                .five_hour
                .as_ref()
                .unwrap()
                .percentage,
            88
        );
        assert_eq!(three[2].session_context, None);

        // 2. Codex tracked for popup, hidden from taskbar widget -> 2 sections (Antigravity, Claude).
        let hide_codex_in_widget = WidgetProviderVisibility {
            antigravity: true,
            codex: false,
            claude: true,
        };
        let two_filtered = build_widget_sections(
            true,
            &ag_snap,
            Some(&ctx),
            &[loading_codex.clone(), ready_claude.clone()],
            hide_codex_in_widget,
        );
        assert_eq!(two_filtered.len(), 2);
        assert_eq!(two_filtered[0].provider, ProviderKind::Antigravity);
        assert_eq!(two_filtered[1].provider, ProviderKind::Claude);

        // 3. Antigravity disabled -> 2 sections (Codex, Claude).
        let two = build_widget_sections(
            false,
            &ag_snap,
            Some(&ctx),
            &[loading_codex.clone(), ready_claude.clone()],
            WidgetProviderVisibility::all(),
        );
        assert_eq!(two.len(), 2);
        assert_eq!(two[0].provider, ProviderKind::Codex);
        assert_eq!(two[1].provider, ProviderKind::Claude);

        // 4. Single external provider (Codex disabled, Claude Unsupported) -> 1 section with "no limits".
        let disabled_codex = ExternalProviderSnapshot::empty(
            ProviderKind::Codex,
            ExternalProviderStatus::Disabled,
            None,
        );
        let unsupported_claude = ExternalProviderSnapshot::empty(
            ProviderKind::Claude,
            ExternalProviderStatus::Unsupported,
            None,
        );
        let one = build_widget_sections(
            false,
            &ag_snap,
            Some(&ctx),
            &[disabled_codex.clone(), unsupported_claude],
            WidgetProviderVisibility::all(),
        );
        assert_eq!(one.len(), 1);
        assert_eq!(one[0].provider, ProviderKind::Claude);
        assert_eq!(one[0].title, "Claude");
        assert_eq!(one[0].snapshot.status_message.as_deref(), Some("no limits"));
        assert!(!one[0].is_placeholder);

        // 5. Providers tracked (e.g. Antigravity + Codex), all hidden from widget -> 1 placeholder "Quotas / popup only".
        let hide_all_in_widget = WidgetProviderVisibility {
            antigravity: false,
            codex: false,
            claude: false,
        };
        let popup_only = build_widget_sections(
            true,
            &ag_snap,
            Some(&ctx),
            &[loading_codex, ready_claude],
            hide_all_in_widget,
        );
        assert_eq!(popup_only.len(), 1);
        assert!(popup_only[0].is_placeholder);
        assert_eq!(popup_only[0].title, "Quotas");
        assert_eq!(
            popup_only[0].snapshot.status_message.as_deref(),
            Some("popup only")
        );

        // 6. All providers disabled in Providers -> 1 placeholder section Quotas / disabled.
        let placeholder = build_widget_sections(
            false,
            &ag_snap,
            Some(&ctx),
            &[disabled_codex],
            WidgetProviderVisibility::all(),
        );
        assert_eq!(placeholder.len(), 1);
        assert!(placeholder[0].is_placeholder);
        assert_eq!(placeholder[0].title, "Quotas");
        assert_eq!(
            placeholder[0].snapshot.status_message.as_deref(),
            Some("disabled")
        );
    }
}
