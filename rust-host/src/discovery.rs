use std::fs;
use std::path::{Path, PathBuf};
use std::time::UNIX_EPOCH;
use serde::Deserialize;

use crate::config::strip_jsonc;

pub const DATA_DIR_ENV_VAR: &str = "COCKPIT_TOOLS_DATA_DIR";
const DATA_ROOT_PREF_FILE: &str = ".cockpit_tools-data-root.json";
const PRIMARY_DATA_DIR: &str = ".cockpit_tools";
const LEGACY_DATA_DIR: &str = ".antigravity_cockpit";
const SERVER_JSON_FILE: &str = "server.json";
pub const DEFAULT_WS_PORT: u16 = 19528;

#[derive(Debug, Clone, PartialEq, Eq, Deserialize)]
#[serde(default)]
pub struct ServerStatus {
    pub ws_port: i32,
    pub version: Option<String>,
    pub pid: i32,
    pub started_at: i64,
    pub auth_token: Option<String>,
    pub automation_version: i32,
}

impl Default for ServerStatus {
    fn default() -> Self {
        Self {
            ws_port: 0,
            version: None,
            pid: 0,
            started_at: 0,
            auth_token: None,
            automation_version: 0,
        }
    }
}

impl ServerStatus {
    pub fn effective_port(&self) -> u16 {
        if self.ws_port > 0 && self.ws_port <= u16::MAX as i32 {
            self.ws_port as u16
        } else {
            DEFAULT_WS_PORT
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct DiscoveredServer {
    pub server_json_path: PathBuf,
    pub status: ServerStatus,
}

pub fn user_profile_dir() -> Option<PathBuf> {
    std::env::var_os("USERPROFILE")
        .or_else(|| std::env::var_os("HOME"))
        .map(PathBuf::from)
}

pub fn discover_default(override_data_dir: Option<&str>) -> Option<DiscoveredServer> {
    let home = user_profile_dir();
    let env_dir = std::env::var(DATA_DIR_ENV_VAR).ok();
    discover(home.as_deref(), env_dir.as_deref(), override_data_dir)
}

pub fn discover(
    home_dir: Option<&Path>,
    env_data_dir: Option<&str>,
    override_data_dir: Option<&str>,
) -> Option<DiscoveredServer> {
    if let Some(dir) = override_data_dir.map(str::trim).filter(|s| !s.is_empty()) {
        let path = Path::new(dir).join(SERVER_JSON_FILE);
        return try_read_server_status(&path).map(|status| DiscoveredServer {
            server_json_path: path,
            status,
        });
    }

    if let Some(dir) = env_data_dir.map(str::trim).filter(|s| !s.is_empty()) {
        let path = Path::new(dir).join(SERVER_JSON_FILE);
        return try_read_server_status(&path).map(|status| DiscoveredServer {
            server_json_path: path,
            status,
        });
    }

    if let Some(home) = home_dir {
        let pref_path = home.join(DATA_ROOT_PREF_FILE);
        if let Some(custom_root) = try_read_preference_path(&pref_path) {
            let path = custom_root.join(SERVER_JSON_FILE);
            if let Some(status) = try_read_server_status(&path) {
                return Some(DiscoveredServer {
                    server_json_path: path,
                    status,
                });
            }
        }

        let candidates = [
            home.join(PRIMARY_DATA_DIR).join(SERVER_JSON_FILE),
            home.join(LEGACY_DATA_DIR).join(SERVER_JSON_FILE),
        ];

        let mut found: Vec<(DiscoveredServer, u128)> = Vec::new();
        for path in candidates {
            let Some(status) = try_read_server_status(&path) else {
                continue;
            };
            let mtime_nanos = fs::metadata(&path)
                .and_then(|m| m.modified())
                .ok()
                .and_then(|t| t.duration_since(UNIX_EPOCH).ok())
                .map(|d| d.as_nanos())
                .unwrap_or(0);
            found.push((
                DiscoveredServer {
                    server_json_path: path,
                    status,
                },
                mtime_nanos,
            ));
        }

        if !found.is_empty() {
            found.sort_by(|a, b| {
                b.0.status
                    .started_at
                    .cmp(&a.0.status.started_at)
                    .then_with(|| b.1.cmp(&a.1))
            });
            return Some(found.into_iter().next().unwrap().0);
        }
    }

    None
}

fn try_read_preference_path(pref_path: &Path) -> Option<PathBuf> {
    let content = fs::read_to_string(pref_path).ok()?;
    let cleaned = strip_jsonc(&content);
    let parsed: Option<String> = serde_json::from_str(&cleaned).ok()?;
    let trimmed = parsed?.trim().to_string();
    if trimmed.is_empty() {
        return None;
    }
    let pb = PathBuf::from(trimmed);
    if pb.is_absolute() {
        Some(pb)
    } else {
        None
    }
}

pub fn try_read_server_status(path: &Path) -> Option<ServerStatus> {
    let raw = fs::read_to_string(path).ok()?;
    let cleaned = strip_jsonc(&raw);
    serde_json::from_str::<ServerStatus>(&cleaned).ok()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn discovers_override_pref_and_freshest_default() {
        let root = std::env::temp_dir().join(format!(
            "cockpit_disc_test_{}",
            crate::reset_time::now_utc_ms()
        ));
        let home = root.join("home");
        let primary = home.join(PRIMARY_DATA_DIR);
        let legacy = home.join(LEGACY_DATA_DIR);
        let custom = root.join("custom");
        let override_dir = root.join("override");
        fs::create_dir_all(&primary).unwrap();
        fs::create_dir_all(&legacy).unwrap();
        fs::create_dir_all(&custom).unwrap();
        fs::create_dir_all(&override_dir).unwrap();

        fs::write(
            primary.join("server.json"),
            r#"{"ws_port":19528,"started_at":100,"auth_token":"p","automation_version":1}"#,
        )
        .unwrap();
        fs::write(
            legacy.join("server.json"),
            r#"{"ws_port":19529,"started_at":200,"auth_token":"l","automation_version":1}"#,
        )
        .unwrap();

        let pick_freshest = discover(Some(&home), None, None).unwrap();
        assert_eq!(pick_freshest.status.effective_port(), 19529);
        assert_eq!(pick_freshest.status.auth_token.as_deref(), Some("l"));

        fs::write(
            custom.join("server.json"),
            r#"{"ws_port":19530,"started_at":50,"auth_token":"c","automation_version":1}"#,
        )
        .unwrap();
        fs::write(
            home.join(DATA_ROOT_PREF_FILE),
            serde_json::to_string(&custom.to_string_lossy().as_ref()).unwrap(),
        )
        .unwrap();
        let pick_pref = discover(Some(&home), None, None).unwrap();
        assert_eq!(pick_pref.status.effective_port(), 19530);

        fs::write(
            override_dir.join("server.json"),
            r#"{"ws_port":0,"started_at":10,"auth_token":"o","automation_version":1}"#,
        )
        .unwrap();
        let pick_override =
            discover(Some(&home), None, override_dir.to_str()).unwrap();
        assert_eq!(pick_override.status.effective_port(), DEFAULT_WS_PORT);
        assert_eq!(pick_override.status.auth_token.as_deref(), Some("o"));

        let _ = fs::remove_dir_all(&root);
    }
}
