use std::collections::{HashMap, HashSet};
use std::fs;
use std::path::{Path, PathBuf};
use serde::{Deserialize, Serialize};
use windows_sys::Win32::Foundation::ERROR_SUCCESS;
use windows_sys::Win32::System::Registry::{
    RegCloseKey, RegCreateKeyW, RegDeleteValueW, RegOpenKeyExW, RegQueryValueExW, RegSetValueExW,
    HKEY, HKEY_CURRENT_USER, KEY_READ, REG_EXPAND_SZ, REG_SZ,
};

use crate::ipc::ProviderKind;
use crate::protocol::ANTIGRAVITY_IDE_PLATFORM;

pub const MIN_POLL_INTERVAL_SECONDS: i32 = 5;
pub const MAX_POLL_INTERVAL_SECONDS: i32 = 600;
pub const DEFAULT_POLL_INTERVAL_SECONDS: i32 = 30;
pub const MIN_CODEX_POLL_INTERVAL_SECONDS: i32 = 30;
pub const MAX_CODEX_POLL_INTERVAL_SECONDS: i32 = 1800;
pub const DEFAULT_CODEX_POLL_INTERVAL_SECONDS: i32 = 120;
pub const MIN_CLAUDE_POLL_INTERVAL_SECONDS: i32 = 60;
pub const MAX_CLAUDE_POLL_INTERVAL_SECONDS: i32 = 3600;
pub const DEFAULT_CLAUDE_POLL_INTERVAL_SECONDS: i32 = 600;
pub const MIN_DASHBOARD_ZOOM: f64 = 0.75;
pub const MAX_DASHBOARD_ZOOM: f64 = 1.60;
pub const MIN_WIDGET_FONT_SCALE: f64 = 0.80;
pub const MAX_WIDGET_FONT_SCALE: f64 = 1.30;
pub const DEFAULT_WIDGET_FONT_SCALE: f64 = 1.0;
pub const MIN_WIDGET_PADDING_X: i32 = 4;
pub const MAX_WIDGET_PADDING_X: i32 = 24;
pub const DEFAULT_WIDGET_PADDING_X: i32 = 10;
pub const MIN_WIDGET_GAP: i32 = 4;
pub const MAX_WIDGET_GAP: i32 = 24;
pub const DEFAULT_WIDGET_GAP: i32 = 10;
pub const MIN_WIDGET_BAR_WIDTH: i32 = 28;
pub const MAX_WIDGET_BAR_WIDTH: i32 = 96;
pub const DEFAULT_WIDGET_BAR_WIDTH: i32 = 46;
pub const MIN_WIDGET_BAR_HEIGHT: f64 = 3.0;
pub const MAX_WIDGET_BAR_HEIGHT: f64 = 9.0;
pub const DEFAULT_WIDGET_BAR_HEIGHT: f64 = 4.5;
pub const MIN_WIDGET_ICON_SIZE: i32 = 12;
pub const MAX_WIDGET_ICON_SIZE: i32 = 24;
pub const DEFAULT_WIDGET_ICON_SIZE: i32 = 17;

pub const WIDGET_STYLE_CLASSIC: &str = "classic";
pub const WIDGET_STYLE_BARS: &str = "bars";
pub const BAR_TIME_ALIGN_LEFT: &str = "left";
pub const BAR_TIME_ALIGN_CENTER: &str = "center";
pub const BAR_TIME_ALIGN_RIGHT: &str = "right";
pub const POPUP_BLUR_ACRYLIC: &str = "acrylic";
pub const POPUP_BLUR_SIMPLE: &str = "blur";
pub const POPUP_BLUR_OFF: &str = "off";
pub const DASHBOARD_PROVIDER_ALL: &str = "all";
pub const DASHBOARD_PROVIDER_ANTIGRAVITY: &str = "antigravity";
pub const DASHBOARD_PROVIDER_CODEX: &str = "codex";
pub const DASHBOARD_PROVIDER_CLAUDE: &str = "claude";
pub const DASHBOARD_PROVIDER_PI: &str = "pi";
pub const MIN_DASHBOARD_WINDOW_WIDTH: i32 = 960;
pub const MAX_DASHBOARD_WINDOW_WIDTH: i32 = 3840;
pub const MIN_DASHBOARD_WINDOW_HEIGHT: i32 = 620;
pub const MAX_DASHBOARD_WINDOW_HEIGHT: i32 = 2160;
pub const MIN_POPUP_OPACITY: i32 = 20;
pub const MAX_POPUP_OPACITY: i32 = 100;
pub const DEFAULT_POPUP_OPACITY: i32 = 55;
pub const UPDATE_MODE_AUTO: &str = "auto";
pub const UPDATE_MODE_NOTIFY: &str = "notify";
pub const UPDATE_MODE_OFF: &str = "off";
pub const MIN_UPDATE_CHECK_INTERVAL_MINUTES: i32 = 15;
pub const MAX_UPDATE_CHECK_INTERVAL_MINUTES: i32 = 1440;
pub const DEFAULT_UPDATE_CHECK_INTERVAL_MINUTES: i32 = 120;

const STARTUP_REGISTRY_PATH: &str = r"Software\Microsoft\Windows\CurrentVersion\Run";
const STARTUP_VALUE_NAME: &str = "CockpitOverlay";

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct DashboardPreferences {
    pub period: String,
    pub granularity: String,
    pub chart_mode_all: String,
    pub chart_mode_single: String,
    pub chart_metric: String,
    pub mix_show_providers: bool,
    pub heatmap_span: String,
    pub right_breakdown: String,
    pub detail_tab: String,
    pub hide_empty_sessions: bool,
    pub group_subagents: bool,
    pub sessions_sort_col: String,
    pub sessions_sort_desc: bool,
    pub models_sort_col: String,
    pub models_sort_desc: bool,
    pub workspaces_sort_col: String,
    pub workspaces_sort_desc: bool,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub window_width: Option<i32>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub window_height: Option<i32>,
    pub window_maximized: bool,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub quota_calibration_since_ms: Option<i64>,
}

impl Default for DashboardPreferences {
    fn default() -> Self {
        Self {
            period: "30".to_string(),
            granularity: "day".to_string(),
            chart_mode_all: "providerStack".to_string(),
            chart_mode_single: "line".to_string(),
            chart_metric: "totalTokens".to_string(),
            mix_show_providers: true,
            heatmap_span: "6m".to_string(),
            right_breakdown: "providers".to_string(),
            detail_tab: "sessions".to_string(),
            hide_empty_sessions: true,
            group_subagents: true,
            sessions_sort_col: "Updated".to_string(),
            sessions_sort_desc: true,
            models_sort_col: "Total".to_string(),
            models_sort_desc: true,
            workspaces_sort_col: "Total".to_string(),
            workspaces_sort_desc: true,
            window_width: None,
            window_height: None,
            window_maximized: false,
            quota_calibration_since_ms: None,
        }
    }
}

impl DashboardPreferences {
    pub fn normalize(&mut self) {
        self.period = match self.period.trim().to_ascii_lowercase().as_str() {
            "7" => "7",
            "14" => "14",
            "90" => "90",
            "all" => "all",
            _ => "30",
        }
        .to_string();

        self.granularity = if self.granularity.trim().eq_ignore_ascii_case("hour") {
            "hour"
        } else {
            "day"
        }
        .to_string();

        self.chart_mode_all = Self::normalize_chart_mode(&self.chart_mode_all, true);
        self.chart_mode_single = Self::normalize_chart_mode(&self.chart_mode_single, false);

        self.chart_metric = match self.chart_metric.trim().to_ascii_lowercase().as_str() {
            "cachetokens" => "cacheTokens",
            "inputtokens" => "inputTokens",
            "outputtokens" => "outputTokens",
            "thinkingtokens" => "thinkingTokens",
            "costusd" => "costUsd",
            "turncount" => "turnCount",
            "tokenspersecond" => "tokensPerSecond",
            "avgttftseconds" => "avgTtftSeconds",
            _ => "totalTokens",
        }
        .to_string();

        self.heatmap_span = if self.heatmap_span.trim().eq_ignore_ascii_case("1y") {
            "1y"
        } else {
            "6m"
        }
        .to_string();

        self.right_breakdown = if self.right_breakdown.trim().eq_ignore_ascii_case("surfaces") {
            "surfaces"
        } else {
            "providers"
        }
        .to_string();

        self.detail_tab = match self.detail_tab.trim().to_ascii_lowercase().as_str() {
            "models" => "models",
            "workspaces" => "workspaces",
            _ => "sessions",
        }
        .to_string();

        self.sessions_sort_col = Self::normalize_col(
            &self.sessions_sort_col,
            &["Title", "Surface", "Model", "Turns", "Total", "CacheHit", "Speed", "Cost", "Updated"],
            "Updated",
        );
        self.models_sort_col = Self::normalize_col(
            &self.models_sort_col,
            &["Name", "Turns", "Input", "GenOut", "CacheHit", "Speed", "Ttft", "Total", "Cost", "Share"],
            "Total",
        );
        self.workspaces_sort_col = Self::normalize_col(
            &self.workspaces_sort_col,
            &["Name", "Sessions", "Turns", "Total", "CacheHit", "Cost", "Share"],
            "Total",
        );

        self.window_width = self
            .window_width
            .filter(|w| *w > 0)
            .map(|w| w.clamp(MIN_DASHBOARD_WINDOW_WIDTH, MAX_DASHBOARD_WINDOW_WIDTH));
        self.window_height = self
            .window_height
            .filter(|h| *h > 0)
            .map(|h| h.clamp(MIN_DASHBOARD_WINDOW_HEIGHT, MAX_DASHBOARD_WINDOW_HEIGHT));
        self.quota_calibration_since_ms = self.quota_calibration_since_ms.filter(|ms| *ms > 0);
    }

    fn normalize_chart_mode(value: &str, allow_provider_stack: bool) -> String {
        let trimmed = value.trim();
        if trimmed.eq_ignore_ascii_case("tokenStack") {
            "tokenStack".to_string()
        } else if allow_provider_stack && trimmed.eq_ignore_ascii_case("providerStack") {
            "providerStack".to_string()
        } else if trimmed.eq_ignore_ascii_case("line") {
            "line".to_string()
        } else if allow_provider_stack {
            "providerStack".to_string()
        } else {
            "line".to_string()
        }
    }

    fn normalize_col(value: &str, allowed: &[&str], fallback: &str) -> String {
        let trimmed = value.trim();
        for &col in allowed {
            if trimmed.eq_ignore_ascii_case(col) {
                return col.to_string();
            }
        }
        fallback.to_string()
    }
}

#[derive(Debug, Clone, PartialEq, Serialize, Deserialize)]
#[serde(default, rename_all = "camelCase")]
pub struct OverlayConfig {
    pub widget_enabled: bool,
    pub widget_offset: i32,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub widget_displays: Option<Vec<String>>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub widget_display_offsets: Option<HashMap<String, i32>>,
    pub widget_pinned: bool,
    pub widget_fixed_position: bool,
    pub widget_style: String,
    pub widget_show_icon: bool,
    pub widget_show_bar_labels: bool,
    pub widget_show_bar_percent: bool,
    pub widget_bar_time_align: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub widget_font: Option<String>,
    pub widget_font_scale: f64,
    pub widget_padding_x: i32,
    pub widget_gap: i32,
    pub widget_bar_width: i32,
    pub widget_bar_height: f64,
    pub widget_icon_size: i32,
    pub color_levels: bool,
    pub context_bar: bool,
    pub poll_interval_seconds: i32,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub cockpit_data_dir: Option<String>,
    pub switch_platform: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub antigravity_data_dir: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub antigravity_cli_data_dir: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub codex_data_dir: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub claude_data_dir: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub pi_data_dir: Option<String>,
    pub dashboard_provider: String,
    pub dashboard_zoom: f64,
    pub dashboard: DashboardPreferences,
    pub popup_blur_mode: String,
    pub popup_opacity: i32,
    pub popup_others_expanded: bool,
    pub antigravity_enabled: bool,
    pub codex_enabled: bool,
    pub claude_enabled: bool,
    pub widget_antigravity_enabled: bool,
    pub widget_codex_enabled: bool,
    pub widget_claude_enabled: bool,
    pub codex_poll_interval_seconds: i32,
    pub claude_poll_interval_seconds: i32,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub codex_cli_path: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub claude_cli_path: Option<String>,
    pub update_mode: String,
    pub update_check_interval_minutes: i32,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub update_repo: Option<String>,
}

impl Default for OverlayConfig {
    fn default() -> Self {
        Self {
            widget_enabled: true,
            widget_offset: 0,
            widget_displays: None,
            widget_display_offsets: None,
            widget_pinned: false,
            widget_fixed_position: false,
            widget_style: WIDGET_STYLE_CLASSIC.to_string(),
            widget_show_icon: false,
            widget_show_bar_labels: true,
            widget_show_bar_percent: false,
            widget_bar_time_align: BAR_TIME_ALIGN_LEFT.to_string(),
            widget_font: None,
            widget_font_scale: DEFAULT_WIDGET_FONT_SCALE,
            widget_padding_x: DEFAULT_WIDGET_PADDING_X,
            widget_gap: DEFAULT_WIDGET_GAP,
            widget_bar_width: DEFAULT_WIDGET_BAR_WIDTH,
            widget_bar_height: DEFAULT_WIDGET_BAR_HEIGHT,
            widget_icon_size: DEFAULT_WIDGET_ICON_SIZE,
            color_levels: true,
            context_bar: true,
            poll_interval_seconds: DEFAULT_POLL_INTERVAL_SECONDS,
            cockpit_data_dir: None,
            switch_platform: ANTIGRAVITY_IDE_PLATFORM.to_string(),
            antigravity_data_dir: None,
            antigravity_cli_data_dir: None,
            codex_data_dir: None,
            claude_data_dir: None,
            pi_data_dir: None,
            dashboard_provider: DASHBOARD_PROVIDER_ALL.to_string(),
            dashboard_zoom: 1.0,
            dashboard: DashboardPreferences::default(),
            popup_blur_mode: POPUP_BLUR_ACRYLIC.to_string(),
            popup_opacity: DEFAULT_POPUP_OPACITY,
            popup_others_expanded: false,
            antigravity_enabled: true,
            codex_enabled: true,
            claude_enabled: true,
            widget_antigravity_enabled: true,
            widget_codex_enabled: true,
            widget_claude_enabled: true,
            codex_poll_interval_seconds: DEFAULT_CODEX_POLL_INTERVAL_SECONDS,
            claude_poll_interval_seconds: DEFAULT_CLAUDE_POLL_INTERVAL_SECONDS,
            codex_cli_path: None,
            claude_cli_path: None,
            update_mode: UPDATE_MODE_AUTO.to_string(),
            update_check_interval_minutes: DEFAULT_UPDATE_CHECK_INTERVAL_MINUTES,
            update_repo: None,
        }
    }
}

impl OverlayConfig {
    pub fn load(path: &Path) -> Self {
        if !path.exists() {
            let created = Self::default();
            let _ = created.save(path);
            return created;
        }

        let Ok(raw) = fs::read_to_string(path) else {
            return Self::default();
        };
        let cleaned = strip_jsonc(&raw);
        let mut cfg: Self = serde_json::from_str(&cleaned).unwrap_or_default();
        cfg.normalize();
        cfg
    }

    pub fn save(&self, path: &Path) -> std::io::Result<()> {
        let mut copy = self.clone();
        copy.normalize();
        if let Some(dir) = path.parent() {
            if !dir.as_os_str().is_empty() {
                fs::create_dir_all(dir)?;
            }
        }
        let json = serde_json::to_string_pretty(&copy)
            .map_err(|e| std::io::Error::new(std::io::ErrorKind::InvalidData, e))?;
        fs::write(path, json)
    }

    pub fn normalize_widget_style(value: Option<&str>) -> String {
        if value
            .map(|s| s.trim().eq_ignore_ascii_case(WIDGET_STYLE_BARS))
            .unwrap_or(false)
        {
            WIDGET_STYLE_BARS.to_string()
        } else {
            WIDGET_STYLE_CLASSIC.to_string()
        }
    }

    pub fn normalize_bar_time_align(value: Option<&str>) -> String {
        let trimmed = value.map(str::trim).unwrap_or("");
        if trimmed.eq_ignore_ascii_case(BAR_TIME_ALIGN_CENTER) {
            BAR_TIME_ALIGN_CENTER.to_string()
        } else if trimmed.eq_ignore_ascii_case(BAR_TIME_ALIGN_RIGHT) {
            BAR_TIME_ALIGN_RIGHT.to_string()
        } else {
            BAR_TIME_ALIGN_LEFT.to_string()
        }
    }

    pub fn normalize_popup_blur_mode(value: Option<&str>) -> String {
        let trimmed = value.map(str::trim).unwrap_or("");
        if trimmed.eq_ignore_ascii_case(POPUP_BLUR_SIMPLE) {
            POPUP_BLUR_SIMPLE.to_string()
        } else if trimmed.eq_ignore_ascii_case(POPUP_BLUR_OFF) {
            POPUP_BLUR_OFF.to_string()
        } else {
            POPUP_BLUR_ACRYLIC.to_string()
        }
    }

    pub fn normalize_dashboard_provider(value: Option<&str>) -> String {
        let trimmed = value.map(str::trim).unwrap_or("");
        if trimmed.eq_ignore_ascii_case(DASHBOARD_PROVIDER_ANTIGRAVITY) {
            DASHBOARD_PROVIDER_ANTIGRAVITY.to_string()
        } else if trimmed.eq_ignore_ascii_case(DASHBOARD_PROVIDER_CODEX) {
            DASHBOARD_PROVIDER_CODEX.to_string()
        } else if trimmed.eq_ignore_ascii_case(DASHBOARD_PROVIDER_CLAUDE) {
            DASHBOARD_PROVIDER_CLAUDE.to_string()
        } else if trimmed.eq_ignore_ascii_case(DASHBOARD_PROVIDER_PI) {
            DASHBOARD_PROVIDER_PI.to_string()
        } else {
            DASHBOARD_PROVIDER_ALL.to_string()
        }
    }

    pub fn normalize_update_mode(value: Option<&str>) -> String {
        let trimmed = value.map(str::trim).unwrap_or("");
        if trimmed.eq_ignore_ascii_case(UPDATE_MODE_NOTIFY) {
            UPDATE_MODE_NOTIFY.to_string()
        } else if trimmed.eq_ignore_ascii_case(UPDATE_MODE_OFF) {
            UPDATE_MODE_OFF.to_string()
        } else {
            UPDATE_MODE_AUTO.to_string()
        }
    }

    pub fn normalize(&mut self) {
        if self.widget_offset < 0 {
            self.widget_offset = 0;
        }
        self.widget_style = Self::normalize_widget_style(Some(&self.widget_style));
        self.widget_bar_time_align =
            Self::normalize_bar_time_align(Some(&self.widget_bar_time_align));
        self.widget_font = normalize_opt_string(self.widget_font.take());

        if !self.widget_font_scale.is_finite() || self.widget_font_scale <= 0.0 {
            self.widget_font_scale = DEFAULT_WIDGET_FONT_SCALE;
        }
        self.widget_font_scale = round_decimals(
            self.widget_font_scale
                .clamp(MIN_WIDGET_FONT_SCALE, MAX_WIDGET_FONT_SCALE),
            2,
        );
        self.widget_padding_x = self
            .widget_padding_x
            .clamp(MIN_WIDGET_PADDING_X, MAX_WIDGET_PADDING_X);
        self.widget_gap = self.widget_gap.clamp(MIN_WIDGET_GAP, MAX_WIDGET_GAP);
        self.widget_bar_width = self
            .widget_bar_width
            .clamp(MIN_WIDGET_BAR_WIDTH, MAX_WIDGET_BAR_WIDTH);
        if !self.widget_bar_height.is_finite() || self.widget_bar_height <= 0.0 {
            self.widget_bar_height = DEFAULT_WIDGET_BAR_HEIGHT;
        }
        self.widget_bar_height = round_decimals(
            self.widget_bar_height
                .clamp(MIN_WIDGET_BAR_HEIGHT, MAX_WIDGET_BAR_HEIGHT),
            1,
        );
        self.widget_icon_size = self
            .widget_icon_size
            .clamp(MIN_WIDGET_ICON_SIZE, MAX_WIDGET_ICON_SIZE);
        self.popup_blur_mode = Self::normalize_popup_blur_mode(Some(&self.popup_blur_mode));
        self.popup_opacity = self
            .popup_opacity
            .clamp(MIN_POPUP_OPACITY, MAX_POPUP_OPACITY);

        if let Some(displays) = self.widget_displays.take() {
            let mut seen = HashSet::new();
            let mut cleaned = Vec::with_capacity(displays.len());
            for raw in displays {
                let trimmed = raw.trim();
                if trimmed.is_empty() {
                    continue;
                }
                if seen.insert(trimmed.to_ascii_lowercase()) {
                    cleaned.push(trimmed.to_string());
                }
            }
            self.widget_displays = Some(cleaned);
        }

        if let Some(offsets) = self.widget_display_offsets.take() {
            let mut cleaned = HashMap::new();
            let mut seen_lower: HashMap<String, String> = HashMap::new();
            for (key, value) in offsets {
                let trimmed = key.trim();
                if trimmed.is_empty() {
                    continue;
                }
                let lower = trimmed.to_ascii_lowercase();
                let canonical = seen_lower
                    .entry(lower)
                    .or_insert_with(|| trimmed.to_string())
                    .clone();
                cleaned.insert(canonical, value.max(0));
            }
            self.widget_display_offsets = if cleaned.is_empty() {
                None
            } else {
                Some(cleaned)
            };
        }

        self.poll_interval_seconds = self
            .poll_interval_seconds
            .clamp(MIN_POLL_INTERVAL_SECONDS, MAX_POLL_INTERVAL_SECONDS);

        if !self.dashboard_zoom.is_finite() || self.dashboard_zoom <= 0.0 {
            self.dashboard_zoom = 1.0;
        }
        self.dashboard_zoom = round_decimals(
            self.dashboard_zoom
                .clamp(MIN_DASHBOARD_ZOOM, MAX_DASHBOARD_ZOOM),
            2,
        );

        self.cockpit_data_dir = normalize_opt_string(self.cockpit_data_dir.take());
        self.antigravity_data_dir = normalize_opt_string(self.antigravity_data_dir.take());
        self.antigravity_cli_data_dir = normalize_opt_string(self.antigravity_cli_data_dir.take());
        self.codex_data_dir = normalize_opt_string(self.codex_data_dir.take());
        self.claude_data_dir = normalize_opt_string(self.claude_data_dir.take());
        self.pi_data_dir = normalize_opt_string(self.pi_data_dir.take());
        self.dashboard_provider =
            Self::normalize_dashboard_provider(Some(&self.dashboard_provider));
        self.dashboard.normalize();
        self.codex_poll_interval_seconds = self.codex_poll_interval_seconds.clamp(
            MIN_CODEX_POLL_INTERVAL_SECONDS,
            MAX_CODEX_POLL_INTERVAL_SECONDS,
        );
        self.claude_poll_interval_seconds = self.claude_poll_interval_seconds.clamp(
            MIN_CLAUDE_POLL_INTERVAL_SECONDS,
            MAX_CLAUDE_POLL_INTERVAL_SECONDS,
        );
        self.codex_cli_path = normalize_opt_string(self.codex_cli_path.take());
        self.claude_cli_path = normalize_opt_string(self.claude_cli_path.take());
        self.update_mode = Self::normalize_update_mode(Some(&self.update_mode));
        self.update_check_interval_minutes = self.update_check_interval_minutes.clamp(
            MIN_UPDATE_CHECK_INTERVAL_MINUTES,
            MAX_UPDATE_CHECK_INTERVAL_MINUTES,
        );
        self.update_repo = normalize_opt_string(self.update_repo.take());
        let platform = self.switch_platform.trim();
        self.switch_platform = if platform.is_empty() {
            ANTIGRAVITY_IDE_PLATFORM.to_string()
        } else {
            platform.to_string()
        };
    }

    pub fn is_display_enabled(&self, device_name: &str, is_primary: bool) -> bool {
        let Some(displays) = &self.widget_displays else {
            return is_primary;
        };

        let trimmed = device_name.trim();
        if trimmed.is_empty() {
            return false;
        }

        displays
            .iter()
            .any(|item| item.eq_ignore_ascii_case(trimmed))
    }

    pub fn set_display_enabled<'a, I>(&mut self, device_name: &str, enabled: bool, available: I)
    where
        I: IntoIterator<Item = (&'a str, bool)>,
    {
        let trimmed = device_name.trim();
        if trimmed.is_empty() {
            return;
        }

        if self.widget_displays.is_none() {
            let mut seeded = Vec::new();
            for (dev, is_primary) in available {
                if is_primary && !dev.trim().is_empty() {
                    seeded.push(dev.trim().to_string());
                }
            }
            self.widget_displays = Some(seeded);
        }

        if let Some(list) = &mut self.widget_displays {
            list.retain(|d| !d.eq_ignore_ascii_case(trimmed));
            if enabled {
                list.push(trimmed.to_string());
            }
        }
    }

    pub fn get_display_offset(&self, device_name: &str, is_primary: bool) -> i32 {
        let trimmed = device_name.trim();
        if !trimmed.is_empty() {
            if let Some(offsets) = &self.widget_display_offsets {
                for (key, value) in offsets {
                    if key.eq_ignore_ascii_case(trimmed) {
                        return (*value).max(0);
                    }
                }
            }
        }

        if is_primary {
            self.widget_offset.max(0)
        } else {
            0
        }
    }

    pub fn set_display_offset(&mut self, device_name: &str, is_primary: bool, offset: i32) {
        let clamped = offset.max(0);
        if is_primary {
            self.widget_offset = clamped;
        }

        let trimmed = device_name.trim();
        if trimmed.is_empty() {
            return;
        }

        let offsets = self.widget_display_offsets.get_or_insert_with(HashMap::new);
        let existing_key = offsets
            .keys()
            .find(|k| k.eq_ignore_ascii_case(trimmed))
            .cloned();
        offsets.insert(existing_key.unwrap_or_else(|| trimmed.to_string()), clamped);
    }

    pub fn is_provider_enabled(&self, provider: ProviderKind) -> bool {
        match provider {
            ProviderKind::Codex => self.codex_enabled,
            ProviderKind::Claude => self.claude_enabled,
            ProviderKind::Antigravity => self.antigravity_enabled,
        }
    }

    pub fn set_provider_enabled(&mut self, provider: ProviderKind, enabled: bool) {
        match provider {
            ProviderKind::Codex => self.codex_enabled = enabled,
            ProviderKind::Claude => self.claude_enabled = enabled,
            ProviderKind::Antigravity => self.antigravity_enabled = enabled,
        }
    }

    pub fn is_widget_provider_enabled(&self, provider: ProviderKind) -> bool {
        match provider {
            ProviderKind::Codex => self.widget_codex_enabled,
            ProviderKind::Claude => self.widget_claude_enabled,
            ProviderKind::Antigravity => self.widget_antigravity_enabled,
        }
    }

    pub fn set_widget_provider_enabled(&mut self, provider: ProviderKind, enabled: bool) {
        match provider {
            ProviderKind::Codex => self.widget_codex_enabled = enabled,
            ProviderKind::Claude => self.widget_claude_enabled = enabled,
            ProviderKind::Antigravity => self.widget_antigravity_enabled = enabled,
        }
    }

    pub fn reset_widget_appearance(&mut self) {
        self.widget_style = WIDGET_STYLE_CLASSIC.to_string();
        self.widget_show_icon = false;
        self.widget_show_bar_labels = true;
        self.widget_show_bar_percent = false;
        self.widget_bar_time_align = BAR_TIME_ALIGN_LEFT.to_string();
        self.widget_font = None;
        self.color_levels = true;
        self.context_bar = true;
        self.widget_font_scale = DEFAULT_WIDGET_FONT_SCALE;
        self.widget_padding_x = DEFAULT_WIDGET_PADDING_X;
        self.widget_gap = DEFAULT_WIDGET_GAP;
        self.widget_bar_width = DEFAULT_WIDGET_BAR_WIDTH;
        self.widget_bar_height = DEFAULT_WIDGET_BAR_HEIGHT;
        self.widget_icon_size = DEFAULT_WIDGET_ICON_SIZE;
        self.popup_blur_mode = POPUP_BLUR_ACRYLIC.to_string();
        self.popup_opacity = DEFAULT_POPUP_OPACITY;
    }
}

fn normalize_opt_string(v: Option<String>) -> Option<String> {
    v.and_then(|s| {
        let trimmed = s.trim();
        if trimmed.is_empty() {
            None
        } else {
            Some(trimmed.to_string())
        }
    })
}

fn round_decimals(value: f64, decimals: i32) -> f64 {
    let factor = 10f64.powi(decimals);
    (value * factor).round() / factor
}

/// Strips `//` line comments, `/* ... */` block comments, and trailing commas
/// outside JSON string literals so C#-style JSONC config files parse cleanly.
pub fn strip_jsonc(raw: &str) -> String {
    let raw = raw.trim_start_matches('\u{feff}');
    let bytes = raw.as_bytes();
    let len = bytes.len();
    let mut no_comments = String::with_capacity(len);
    let mut i = 0;
    let mut in_string = false;

    while i < len {
        let b = bytes[i];
        if in_string {
            if b == b'\\' && i + 1 < len {
                no_comments.push('\\');
                no_comments.push(bytes[i + 1] as char);
                i += 2;
                continue;
            }
            if b == b'"' {
                in_string = false;
            }
            // Copy UTF-8 char safely
            let ch = raw[i..].chars().next().unwrap();
            no_comments.push(ch);
            i += ch.len_utf8();
            continue;
        }

        if b == b'"' {
            in_string = true;
            no_comments.push('"');
            i += 1;
            continue;
        }

        if b == b'/' && i + 1 < len && bytes[i + 1] == b'/' {
            i += 2;
            while i < len && bytes[i] != b'\n' && bytes[i] != b'\r' {
                i += 1;
            }
            continue;
        }

        if b == b'/' && i + 1 < len && bytes[i + 1] == b'*' {
            i += 2;
            while i + 1 < len && !(bytes[i] == b'*' && bytes[i + 1] == b'/') {
                i += 1;
            }
            i = (i + 2).min(len);
            continue;
        }

        let ch = raw[i..].chars().next().unwrap();
        no_comments.push(ch);
        i += ch.len_utf8();
    }

    // Second pass: remove trailing commas before '}' or ']' outside string literals.
    let mut out = String::with_capacity(no_comments.len());
    let nc_bytes = no_comments.as_bytes();
    let nc_len = nc_bytes.len();
    let mut j = 0;
    in_string = false;

    while j < nc_len {
        let b = nc_bytes[j];
        if in_string {
            if b == b'\\' && j + 1 < nc_len {
                out.push('\\');
                out.push(nc_bytes[j + 1] as char);
                j += 2;
                continue;
            }
            if b == b'"' {
                in_string = false;
            }
            let ch = no_comments[j..].chars().next().unwrap();
            out.push(ch);
            j += ch.len_utf8();
            continue;
        }

        if b == b'"' {
            in_string = true;
            out.push('"');
            j += 1;
            continue;
        }

        if b == b',' {
            let mut k = j + 1;
            while k < nc_len && nc_bytes[k].is_ascii_whitespace() {
                k += 1;
            }
            if k < nc_len && (nc_bytes[k] == b'}' || nc_bytes[k] == b']') {
                j += 1;
                continue;
            }
        }

        let ch = no_comments[j..].chars().next().unwrap();
        out.push(ch);
        j += ch.len_utf8();
    }

    out
}

pub fn matches_autostart_value(registry_value: Option<&str>, executable_path: Option<&str>) -> bool {
    let (Some(reg), Some(exe)) = (registry_value, executable_path) else {
        return false;
    };
    let trimmed_reg = reg.trim();
    let trimmed_exe = exe.trim();
    if trimmed_reg.is_empty() || trimmed_exe.is_empty() {
        return false;
    }

    let registered_exe = if let Some(rest) = trimmed_reg.strip_prefix('"') {
        let Some(end_quote) = rest.find('"') else {
            return false;
        };
        if end_quote == 0 {
            return false;
        }
        &rest[..end_quote]
    } else {
        trimmed_reg
    };

    let left = normalize_win_path(Path::new(registered_exe));
    let right = normalize_win_path(Path::new(trimmed_exe));
    left.eq_ignore_ascii_case(&right)
}

fn normalize_win_path(path: &Path) -> String {
    let abs = if path.is_absolute() {
        path.to_path_buf()
    } else {
        std::env::current_dir()
            .map(|cwd| cwd.join(path))
            .unwrap_or_else(|_| path.to_path_buf())
    };
    let mut stack: Vec<String> = Vec::new();
    for comp in abs.components() {
        use std::path::Component;
        match comp {
            Component::Prefix(p) => stack.push(p.as_os_str().to_string_lossy().into_owned()),
            Component::RootDir => {}
            Component::CurDir => {}
            Component::ParentDir => {
                if stack.len() > 1 {
                    stack.pop();
                }
            }
            Component::Normal(n) => stack.push(n.to_string_lossy().into_owned()),
        }
    }
    let mut out = PathBuf::new();
    for (idx, part) in stack.iter().enumerate() {
        if idx == 0 {
            out.push(format!("{part}\\"));
        } else {
            out.push(part);
        }
    }
    out.to_string_lossy().into_owned()
}

fn to_wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(std::iter::once(0)).collect()
}

pub fn is_autostart_enabled(executable_path: Option<&Path>) -> bool {
    let target = executable_path
        .map(PathBuf::from)
        .or_else(|| std::env::current_exe().ok());
    let Some(target_path) = target else {
        return false;
    };

    let reg_value = read_autostart_registry_value();
    matches_autostart_value(reg_value.as_deref(), target_path.to_str())
}

pub fn set_autostart(enabled: bool, executable_path: Option<&Path>) -> bool {
    let subkey = to_wide(STARTUP_REGISTRY_PATH);
    let value_name = to_wide(STARTUP_VALUE_NAME);
    let mut hkey: HKEY = std::ptr::null_mut();

    unsafe {
        let rc = RegCreateKeyW(HKEY_CURRENT_USER, subkey.as_ptr(), &mut hkey);
        if rc != ERROR_SUCCESS || hkey.is_null() {
            return false;
        }

        let ok = if !enabled {
            let del = RegDeleteValueW(hkey, value_name.as_ptr());
            del == ERROR_SUCCESS || del == windows_sys::Win32::Foundation::ERROR_FILE_NOT_FOUND
        } else {
            let exe = executable_path
                .map(PathBuf::from)
                .or_else(|| std::env::current_exe().ok());
            if let Some(exe_str) = exe.and_then(|p| p.to_str().map(str::to_string)) {
                let quoted = format!("\"{exe_str}\"");
                let wide = to_wide(&quoted);
                let bytes_len = (wide.len() * 2) as u32;
                RegSetValueExW(
                    hkey,
                    value_name.as_ptr(),
                    0,
                    REG_SZ,
                    wide.as_ptr() as *const u8,
                    bytes_len,
                ) == ERROR_SUCCESS
            } else {
                false
            }
        };

        RegCloseKey(hkey);
        ok
    }
}

fn read_autostart_registry_value() -> Option<String> {
    let subkey = to_wide(STARTUP_REGISTRY_PATH);
    let value_name = to_wide(STARTUP_VALUE_NAME);
    let mut hkey: HKEY = std::ptr::null_mut();

    unsafe {
        if RegOpenKeyExW(HKEY_CURRENT_USER, subkey.as_ptr(), 0, KEY_READ, &mut hkey) != ERROR_SUCCESS
            || hkey.is_null()
        {
            return None;
        }

        let mut reg_type = 0u32;
        let mut size_bytes = 0u32;
        let rc = RegQueryValueExW(
            hkey,
            value_name.as_ptr(),
            std::ptr::null_mut(),
            &mut reg_type,
            std::ptr::null_mut(),
            &mut size_bytes,
        );
        if rc != ERROR_SUCCESS
            || size_bytes == 0
            || (reg_type != REG_SZ && reg_type != REG_EXPAND_SZ)
        {
            RegCloseKey(hkey);
            return None;
        }

        let word_count = (size_bytes as usize).div_ceil(2);
        let mut buf = vec![0u16; word_count];
        let mut actual_bytes = size_bytes;
        let rc2 = RegQueryValueExW(
            hkey,
            value_name.as_ptr(),
            std::ptr::null_mut(),
            &mut reg_type,
            buf.as_mut_ptr() as *mut u8,
            &mut actual_bytes,
        );
        RegCloseKey(hkey);
        if rc2 != ERROR_SUCCESS {
            return None;
        }

        let len = buf.iter().position(|&c| c == 0).unwrap_or(buf.len());
        Some(String::from_utf16_lossy(&buf[..len]))
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn loads_jsonc_and_normalizes_bounds() {
        let dir = std::env::temp_dir().join(format!(
            "cockpit_cfg_test_{}",
            crate::reset_time::now_utc_ms()
        ));
        fs::create_dir_all(&dir).unwrap();
        let path = dir.join("cockpit-overlay.json");

        let jsonc = r#"{
            // comment
            "widgetOffset": -12,
            "widgetPinned": true,
            "widgetFixedPosition": true,
            "widgetStyle": "BARS",
            "widgetBarTimeAlign": "Center",
            "widgetFontScale": 9.9,
            "widgetPaddingX": 1,
            "widgetGap": 99,
            "widgetBarWidth": 5,
            "widgetBarHeight": 20.0,
            "widgetIconSize": 50,
            "pollIntervalSeconds": 2,
            "dashboardZoom": 0.1,
            "switchPlatform": "  ",
            "colorLevels": false,
            "popupBlurMode": "BLUR",
            "popupOpacity": 5,
            "popupOthersExpanded": true,
            "antigravityEnabled": false,
            "codexEnabled": false,
            "claudeEnabled": true,
            "widgetCodexEnabled": false,
            "codexPollIntervalSeconds": 5,
            "claudePollIntervalSeconds": 99999,
            "codexCliPath": "  C:\\bin\\codex.exe  ",
            "claudeCliPath": "   ",
            "codexDataDir": "  D:\\data\\codex  ",
            "claudeDataDir": "   ",
            "piDataDir": "  D:\\data\\pi  ",
            "dashboardProvider": "  CODEX  ",
        }"#;
        fs::write(&path, jsonc).unwrap();

        let mut cfg = OverlayConfig::load(&path);
        assert_eq!(cfg.widget_offset, 0);
        assert!(cfg.widget_pinned);
        assert!(cfg.widget_fixed_position);
        assert_eq!(cfg.widget_style, WIDGET_STYLE_BARS);
        assert_eq!(cfg.widget_bar_time_align, BAR_TIME_ALIGN_CENTER);
        assert_eq!(cfg.widget_font_scale, MAX_WIDGET_FONT_SCALE);
        assert_eq!(cfg.widget_padding_x, MIN_WIDGET_PADDING_X);
        assert_eq!(cfg.widget_gap, MAX_WIDGET_GAP);
        assert_eq!(cfg.widget_bar_width, MIN_WIDGET_BAR_WIDTH);
        assert_eq!(cfg.widget_bar_height, MAX_WIDGET_BAR_HEIGHT);
        assert_eq!(cfg.widget_icon_size, MAX_WIDGET_ICON_SIZE);
        assert_eq!(cfg.poll_interval_seconds, MIN_POLL_INTERVAL_SECONDS);
        assert_eq!(cfg.dashboard_zoom, MIN_DASHBOARD_ZOOM);
        assert_eq!(cfg.switch_platform, ANTIGRAVITY_IDE_PLATFORM);
        assert!(!cfg.color_levels);
        assert_eq!(cfg.popup_blur_mode, POPUP_BLUR_SIMPLE);
        assert_eq!(cfg.popup_opacity, MIN_POPUP_OPACITY);
        assert!(cfg.popup_others_expanded);
        assert!(!cfg.antigravity_enabled);
        assert!(!cfg.codex_enabled);
        assert!(cfg.claude_enabled);
        assert!(cfg.widget_antigravity_enabled);
        assert!(!cfg.widget_codex_enabled);
        assert!(cfg.widget_claude_enabled);
        assert_eq!(cfg.codex_poll_interval_seconds, MIN_CODEX_POLL_INTERVAL_SECONDS);
        assert_eq!(cfg.claude_poll_interval_seconds, MAX_CLAUDE_POLL_INTERVAL_SECONDS);
        assert_eq!(cfg.codex_cli_path.as_deref(), Some(r"C:\bin\codex.exe"));
        assert_eq!(cfg.claude_cli_path, None);
        assert_eq!(cfg.codex_data_dir.as_deref(), Some(r"D:\data\codex"));
        assert_eq!(cfg.claude_data_dir, None);
        assert_eq!(cfg.pi_data_dir.as_deref(), Some(r"D:\data\pi"));
        assert_eq!(cfg.dashboard_provider, DASHBOARD_PROVIDER_CODEX);

        assert_eq!(
            OverlayConfig::normalize_dashboard_provider(Some("  PI  ")),
            DASHBOARD_PROVIDER_PI
        );
        assert_eq!(
            OverlayConfig::normalize_dashboard_provider(Some("invalid")),
            DASHBOARD_PROVIDER_ALL
        );

        cfg.reset_widget_appearance();
        assert!(cfg.widget_pinned);
        assert!(cfg.widget_fixed_position);
        assert_eq!(cfg.popup_blur_mode, POPUP_BLUR_ACRYLIC);
        assert_eq!(cfg.popup_opacity, DEFAULT_POPUP_OPACITY);
        assert!(cfg.popup_others_expanded);
        assert!(!cfg.antigravity_enabled);
        assert!(!cfg.codex_enabled);
        assert!(!cfg.widget_codex_enabled);
        assert_eq!(cfg.codex_poll_interval_seconds, MIN_CODEX_POLL_INTERVAL_SECONDS);
        assert_eq!(cfg.codex_cli_path.as_deref(), Some(r"C:\bin\codex.exe"));

        let def_cfg = OverlayConfig::default();
        assert!(!def_cfg.popup_others_expanded);
        assert_eq!(def_cfg.dashboard_provider, DASHBOARD_PROVIDER_ALL);
        assert!(def_cfg.antigravity_enabled);
        assert!(def_cfg.codex_enabled);
        assert!(def_cfg.claude_enabled);
        assert!(def_cfg.widget_antigravity_enabled);
        assert!(def_cfg.widget_codex_enabled);
        assert!(def_cfg.widget_claude_enabled);
        assert_eq!(def_cfg.codex_poll_interval_seconds, DEFAULT_CODEX_POLL_INTERVAL_SECONDS);
        assert_eq!(def_cfg.claude_poll_interval_seconds, DEFAULT_CLAUDE_POLL_INTERVAL_SECONDS);

        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn multi_display_selection_and_offsets() {
        let mut cfg = OverlayConfig {
            widget_offset: 24,
            ..Default::default()
        };

        assert!(cfg.is_display_enabled(r"\\.\DISPLAY1", true));
        assert!(!cfg.is_display_enabled(r"\\.\DISPLAY2", false));
        assert_eq!(cfg.get_display_offset(r"\\.\DISPLAY1", true), 24);
        assert_eq!(cfg.get_display_offset(r"\\.\DISPLAY2", false), 0);

        cfg.set_display_enabled(
            r"\\.\DISPLAY2",
            true,
            [(r"\\.\DISPLAY1", true), (r"\\.\DISPLAY2", false)],
        );
        assert!(cfg.is_display_enabled(r"\\.\DISPLAY1", true));
        assert!(cfg.is_display_enabled(r"\\.\DISPLAY2", false));

        cfg.set_display_offset(r"\\.\DISPLAY2", false, 80);
        assert_eq!(cfg.get_display_offset(r"\\.\DISPLAY2", false), 80);
        assert_eq!(cfg.widget_offset, 24);

        cfg.set_display_offset(r"\\.\DISPLAY1", true, 42);
        assert_eq!(cfg.widget_offset, 42);
    }

    #[test]
    fn autostart_value_matching() {
        assert!(matches_autostart_value(
            Some(r#""C:\Tools\CockpitOverlay\CockpitOverlay.exe""#),
            Some(r"c:\tools\cockpitoverlay\cockpitoverlay.exe"),
        ));
        assert!(matches_autostart_value(
            Some(r"C:\Tools\CockpitOverlay.exe"),
            Some(r"C:\Tools\CockpitOverlay.exe"),
        ));
        assert!(!matches_autostart_value(
            Some(r#""C:\Other\CockpitOverlay.exe""#),
            Some(r"C:\Tools\CockpitOverlay.exe"),
        ));
        assert!(!matches_autostart_value(None, Some(r"C:\Tools\a.exe")));
    }

    #[test]
    fn provider_enabled_toggle_helpers() {
        let mut cfg = OverlayConfig::default();
        assert!(cfg.is_provider_enabled(ProviderKind::Codex));
        assert!(cfg.is_provider_enabled(ProviderKind::Claude));
        assert!(cfg.is_provider_enabled(ProviderKind::Antigravity));

        cfg.set_provider_enabled(ProviderKind::Claude, false);
        assert!(!cfg.is_provider_enabled(ProviderKind::Claude));
        assert!(!cfg.claude_enabled);
        assert!(cfg.is_provider_enabled(ProviderKind::Codex));

        cfg.set_provider_enabled(ProviderKind::Codex, false);
        assert!(!cfg.is_provider_enabled(ProviderKind::Codex));
        assert!(!cfg.codex_enabled);

        cfg.set_provider_enabled(ProviderKind::Antigravity, false);
        assert!(!cfg.is_provider_enabled(ProviderKind::Antigravity));
        assert!(!cfg.antigravity_enabled);

        cfg.set_provider_enabled(ProviderKind::Antigravity, true);
        assert!(cfg.is_provider_enabled(ProviderKind::Antigravity));
        assert!(cfg.antigravity_enabled);

        cfg.set_provider_enabled(ProviderKind::Claude, true);
        assert!(cfg.is_provider_enabled(ProviderKind::Claude));

        // Widget visibility toggles stay independent of tracking toggles.
        assert!(cfg.is_widget_provider_enabled(ProviderKind::Antigravity));
        assert!(cfg.is_widget_provider_enabled(ProviderKind::Codex));
        assert!(cfg.is_widget_provider_enabled(ProviderKind::Claude));

        cfg.set_widget_provider_enabled(ProviderKind::Codex, false);
        assert!(!cfg.is_widget_provider_enabled(ProviderKind::Codex));
        assert!(!cfg.widget_codex_enabled);
        assert!(!cfg.is_provider_enabled(ProviderKind::Codex));

        cfg.set_provider_enabled(ProviderKind::Codex, true);
        assert!(cfg.is_provider_enabled(ProviderKind::Codex));
        assert!(!cfg.is_widget_provider_enabled(ProviderKind::Codex));

        cfg.set_widget_provider_enabled(ProviderKind::Antigravity, false);
        assert!(!cfg.is_widget_provider_enabled(ProviderKind::Antigravity));
        assert!(cfg.is_provider_enabled(ProviderKind::Antigravity));

        cfg.set_widget_provider_enabled(ProviderKind::Claude, false);
        assert!(!cfg.is_widget_provider_enabled(ProviderKind::Claude));
        assert!(cfg.is_provider_enabled(ProviderKind::Claude));

        cfg.set_widget_provider_enabled(ProviderKind::Codex, true);
        assert!(cfg.is_widget_provider_enabled(ProviderKind::Codex));
    }

    #[test]
    fn dashboard_preferences_roundtrip_and_normalization() {
        let dir = std::env::temp_dir().join(format!("cockpit_rust_dash_{}", std::process::id()));
        let _ = fs::remove_dir_all(&dir);
        fs::create_dir_all(&dir).unwrap();
        let path = dir.join("cfg.json");

        let jsonc = r#"{
            "dashboard": {
                "period": "90",
                "granularity": "HOUR",
                "chartModeAll": "LINE",
                "chartModeSingle": "providerStack",
                "chartMetric": "COSTUSD",
                "mixShowProviders": false,
                "heatmapSpan": "1Y",
                "rightBreakdown": "SURFACES",
                "detailTab": "WORKSPACES",
                "hideEmptySessions": false,
                "groupSubagents": false,
                "sessionsSortCol": "turns",
                "sessionsSortDesc": false,
                "modelsSortCol": "invalid_col",
                "modelsSortDesc": true,
                "workspacesSortCol": "cacheHit",
                "workspacesSortDesc": false,
                "windowWidth": 1500,
                "windowHeight": 400,
                "windowMaximized": true,
                "quotaCalibrationSinceMs": 1765000000123
            }
        }"#;
        fs::write(&path, jsonc).unwrap();

        let cfg = OverlayConfig::load(&path);
        assert_eq!(cfg.dashboard.period, "90");
        assert_eq!(cfg.dashboard.granularity, "hour");
        assert_eq!(cfg.dashboard.chart_mode_all, "line");
        assert_eq!(cfg.dashboard.chart_mode_single, "line");
        assert_eq!(cfg.dashboard.chart_metric, "costUsd");
        assert!(!cfg.dashboard.mix_show_providers);
        assert_eq!(cfg.dashboard.heatmap_span, "1y");
        assert_eq!(cfg.dashboard.right_breakdown, "surfaces");
        assert_eq!(cfg.dashboard.detail_tab, "workspaces");
        assert!(!cfg.dashboard.hide_empty_sessions);
        assert!(!cfg.dashboard.group_subagents);
        assert_eq!(cfg.dashboard.sessions_sort_col, "Turns");
        assert!(!cfg.dashboard.sessions_sort_desc);
        assert_eq!(cfg.dashboard.models_sort_col, "Total");
        assert_eq!(cfg.dashboard.workspaces_sort_col, "CacheHit");
        assert!(!cfg.dashboard.workspaces_sort_desc);
        assert_eq!(cfg.dashboard.window_width, Some(1500));
        assert_eq!(cfg.dashboard.window_height, Some(MIN_DASHBOARD_WINDOW_HEIGHT));
        assert!(cfg.dashboard.window_maximized);
        assert_eq!(cfg.dashboard.quota_calibration_since_ms, Some(1765000000123));

        // Save from Rust preserves dashboard fields and re-reads identically
        cfg.save(&path).unwrap();
        let reloaded = OverlayConfig::load(&path);
        assert_eq!(reloaded.dashboard, cfg.dashboard);

        let mut normalized = cfg.clone();
        normalized.dashboard.quota_calibration_since_ms = Some(-5);
        normalized.normalize();
        assert_eq!(normalized.dashboard.quota_calibration_since_ms, None);

        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn update_settings_roundtrip_and_normalization() {
        let dir = std::env::temp_dir().join(format!("cockpit_rust_upd_{}", std::process::id()));
        let _ = fs::remove_dir_all(&dir);
        fs::create_dir_all(&dir).unwrap();
        let path = dir.join("cfg.json");

        let jsonc = "\u{feff}{\n\
            \"updateMode\": \"NOTIFY\",\n\
            \"updateCheckIntervalMinutes\": 5,\n\
            \"updateRepo\": \"  https://github.com/ZarenOFF/CockpitOverlay  \"\n\
        }";
        fs::write(&path, jsonc).unwrap();

        let mut cfg = OverlayConfig::load(&path);
        assert_eq!(cfg.update_mode, UPDATE_MODE_NOTIFY);
        assert_eq!(cfg.update_check_interval_minutes, MIN_UPDATE_CHECK_INTERVAL_MINUTES);
        assert_eq!(
            cfg.update_repo.as_deref(),
            Some("https://github.com/ZarenOFF/CockpitOverlay")
        );

        cfg.update_mode = "unknown".to_string();
        cfg.update_check_interval_minutes = 99999;
        cfg.update_repo = Some("   ".to_string());
        cfg.save(&path).unwrap();

        let reloaded = OverlayConfig::load(&path);
        assert_eq!(reloaded.update_mode, UPDATE_MODE_AUTO);
        assert_eq!(
            reloaded.update_check_interval_minutes,
            MAX_UPDATE_CHECK_INTERVAL_MINUTES
        );
        assert_eq!(reloaded.update_repo, None);

        let _ = fs::remove_dir_all(&dir);
    }
}
