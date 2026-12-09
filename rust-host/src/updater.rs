use std::cmp::Ordering as CmpOrdering;
use std::fs;
use std::io::{Read, Write};
use std::os::windows::process::CommandExt;
use std::path::{Path, PathBuf};
use std::process::{Command, Stdio};
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{mpsc, Arc, Condvar, Mutex};
use std::thread::{self, JoinHandle};
use std::time::{Duration, Instant};

use serde::Deserialize;
use windows_sys::Win32::Foundation::{CloseHandle, WAIT_OBJECT_0};
use windows_sys::Win32::Networking::WinHttp::{
    WinHttpAddRequestHeaders, WinHttpCloseHandle, WinHttpConnect, WinHttpOpen,
    WinHttpOpenRequest, WinHttpQueryHeaders, WinHttpReadData, WinHttpReceiveResponse,
    WinHttpSendRequest, WinHttpSetOption, WinHttpSetTimeouts, WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY,
    WINHTTP_ACCESS_TYPE_DEFAULT_PROXY, WINHTTP_ADDREQ_FLAG_ADD, WINHTTP_ADDREQ_FLAG_REPLACE,
    WINHTTP_FLAG_SECURE, WINHTTP_OPTION_REDIRECT_POLICY,
    WINHTTP_OPTION_REDIRECT_POLICY_DISALLOW_HTTPS_TO_HTTP, WINHTTP_QUERY_CONTENT_LENGTH,
    WINHTTP_QUERY_ETAG, WINHTTP_QUERY_FLAG_NUMBER, WINHTTP_QUERY_FLAG_NUMBER64,
    WINHTTP_QUERY_STATUS_CODE,
};
use windows_sys::Win32::Security::Cryptography::{
    BCryptCloseAlgorithmProvider, BCryptCreateHash, BCryptDestroyHash, BCryptFinishHash,
    BCryptGetProperty, BCryptHashData, BCryptOpenAlgorithmProvider, BCRYPT_ALG_HANDLE,
    BCRYPT_HASH_HANDLE, BCRYPT_HASH_LENGTH, BCRYPT_OBJECT_LENGTH, BCRYPT_SHA256_ALGORITHM,
};
use windows_sys::Win32::Storage::FileSystem::{
    MoveFileExW, MOVEFILE_REPLACE_EXISTING, MOVEFILE_WRITE_THROUGH,
};
use windows_sys::Win32::System::Threading::{
    OpenProcess, WaitForSingleObject, CREATE_NEW_PROCESS_GROUP, CREATE_NO_WINDOW,
    PROCESS_SYNCHRONIZE,
};
use windows_sys::Win32::UI::Shell::ShellExecuteW;
use windows_sys::Win32::UI::WindowsAndMessaging::SW_SHOWNORMAL;

use crate::config::{
    OverlayConfig, DEFAULT_UPDATE_CHECK_INTERVAL_MINUTES, MAX_UPDATE_CHECK_INTERVAL_MINUTES,
    MIN_UPDATE_CHECK_INTERVAL_MINUTES, UPDATE_MODE_AUTO, UPDATE_MODE_OFF,
};

pub const COMPILED_DEFAULT_UPDATE_REPO: &str = env!("COCKPIT_UPDATE_REPO");

const MIN_VALID_EXE_BYTES: u64 = 64 * 1024;
const MAX_VALID_EXE_BYTES: u64 = 100 * 1024 * 1024;
const MAX_METADATA_RESPONSE_BYTES: usize = 2 * 1024 * 1024;
const INITIAL_CHECK_DELAY: Duration = Duration::from_secs(25);
const SMOKE_CHECK_TIMEOUT: Duration = Duration::from_secs(5);

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct UpdaterConfig {
    pub mode: String,
    pub interval_minutes: u64,
    pub repo_override: Option<String>,
}

impl From<&OverlayConfig> for UpdaterConfig {
    fn from(cfg: &OverlayConfig) -> Self {
        Self {
            mode: OverlayConfig::normalize_update_mode(Some(&cfg.update_mode)),
            interval_minutes: cfg.update_check_interval_minutes.clamp(
                MIN_UPDATE_CHECK_INTERVAL_MINUTES,
                MAX_UPDATE_CHECK_INTERVAL_MINUTES,
            ) as u64,
            repo_override: cfg.update_repo.clone(),
        }
    }
}

impl Default for UpdaterConfig {
    fn default() -> Self {
        Self {
            mode: UPDATE_MODE_AUTO.to_string(),
            interval_minutes: DEFAULT_UPDATE_CHECK_INTERVAL_MINUTES as u64,
            repo_override: None,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum UpdateStatus {
    Idle,
    Checking,
    UpToDate,
    Available {
        version: String,
        release_url: String,
        exe_url: String,
        checksum_url: String,
        exe_size: u64,
        can_self_update: bool,
    },
    Downloading {
        version: String,
        downloaded_bytes: u64,
        total_bytes: Option<u64>,
    },
    Verifying {
        version: String,
    },
    ReadyToInstall {
        version: String,
        staged_path: PathBuf,
        release_url: String,
        auto_install_requested: bool,
    },
    Error {
        message: String,
        release_url: Option<String>,
    },
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct UpdateSnapshot {
    pub status: UpdateStatus,
    pub mode: String,
    pub can_self_update: bool,
}

impl UpdateSnapshot {
    pub fn initial(mode: &str, can_self_update: bool) -> Self {
        Self {
            status: UpdateStatus::Idle,
            mode: OverlayConfig::normalize_update_mode(Some(mode)),
            can_self_update,
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct SemVer {
    pub major: u64,
    pub minor: u64,
    pub patch: u64,
    pub prerelease: Option<String>,
}

impl SemVer {
    pub fn parse(raw: &str) -> Option<Self> {
        let mut s = raw.trim();
        if let Some(rest) = s.strip_prefix('v').or_else(|| s.strip_prefix('V')) {
            s = rest;
        }
        let no_build = s.split('+').next()?.trim();
        if no_build.is_empty() {
            return None;
        }
        let (core, prerelease) = match no_build.split_once('-') {
            Some((c, pre)) => {
                let pre = pre.trim();
                if pre.is_empty() {
                    return None;
                }
                (c, Some(pre.to_string()))
            }
            None => (no_build, None),
        };
        let mut parts = core.split('.');
        let major = parts.next()?.parse::<u64>().ok()?;
        let minor = parts.next()?.parse::<u64>().ok()?;
        let patch = parts.next()?.parse::<u64>().ok()?;
        if parts.next().is_some() {
            return None;
        }
        Some(Self {
            major,
            minor,
            patch,
            prerelease,
        })
    }

    pub fn is_prerelease(&self) -> bool {
        self.prerelease.is_some()
    }

    pub fn canonical_string(&self) -> String {
        match &self.prerelease {
            Some(pre) => format!("{}.{}.{}-{pre}", self.major, self.minor, self.patch),
            None => format!("{}.{}.{}", self.major, self.minor, self.patch),
        }
    }
}

impl Ord for SemVer {
    fn cmp(&self, other: &Self) -> CmpOrdering {
        (self.major, self.minor, self.patch)
            .cmp(&(other.major, other.minor, other.patch))
            .then_with(|| match (&self.prerelease, &other.prerelease) {
                (None, None) => CmpOrdering::Equal,
                (None, Some(_)) => CmpOrdering::Greater,
                (Some(_), None) => CmpOrdering::Less,
                (Some(a), Some(b)) => compare_prerelease(a, b),
            })
    }
}

impl PartialOrd for SemVer {
    fn partial_cmp(&self, other: &Self) -> Option<CmpOrdering> {
        Some(self.cmp(other))
    }
}

fn compare_prerelease(a: &str, b: &str) -> CmpOrdering {
    let mut ai = a.split('.');
    let mut bi = b.split('.');
    loop {
        match (ai.next(), bi.next()) {
            (None, None) => return CmpOrdering::Equal,
            (None, Some(_)) => return CmpOrdering::Less,
            (Some(_), None) => return CmpOrdering::Greater,
            (Some(x), Some(y)) => {
                let ord = match (x.parse::<u64>(), y.parse::<u64>()) {
                    (Ok(xn), Ok(yn)) => xn.cmp(&yn),
                    (Ok(_), Err(_)) => CmpOrdering::Less,
                    (Err(_), Ok(_)) => CmpOrdering::Greater,
                    (Err(_), Err(_)) => x.cmp(y),
                };
                if ord != CmpOrdering::Equal {
                    return ord;
                }
            }
        }
    }
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ParsedHttpsUrl {
    pub host: String,
    pub port: u16,
    pub path_and_query: String,
}

pub fn parse_https_url(url: &str) -> Result<ParsedHttpsUrl, String> {
    let trimmed = url.trim();
    if trimmed.is_empty() || trimmed.chars().any(char::is_whitespace) {
        return Err("Update URL cannot be empty or contain whitespace".to_string());
    }
    if trimmed.len() < 8 || !trimmed[..8].eq_ignore_ascii_case("https://") {
        return Err("Only HTTPS URLs are permitted for updates".to_string());
    }
    let after_scheme = &trimmed[8..];
    let no_frag = after_scheme.split('#').next().unwrap_or(after_scheme);
    let (authority, path_and_query) = match no_frag.find(['/', '?']) {
        Some(idx) => {
            let auth = &no_frag[..idx];
            let tail = &no_frag[idx..];
            let pq = if tail.starts_with('?') {
                format!("/{tail}")
            } else {
                tail.to_string()
            };
            (auth, pq)
        }
        None => (no_frag, "/".to_string()),
    };

    if authority.is_empty() || authority.contains('@') {
        return Err("Invalid HTTPS URL authority".to_string());
    }

    let (host, port) = if authority.starts_with('[') {
        let end = authority
            .find(']')
            .ok_or_else(|| "Invalid IPv6 host in URL".to_string())?;
        let host_part = &authority[..=end];
        let rest = &authority[end + 1..];
        let port = if rest.is_empty() {
            443
        } else if let Some(p_str) = rest.strip_prefix(':') {
            parse_valid_port(p_str)?
        } else {
            return Err("Invalid port syntax in URL".to_string());
        };
        (host_part.to_string(), port)
    } else if let Some((h, p_str)) = authority.rsplit_once(':') {
        if h.is_empty() {
            return Err("Missing host in URL".to_string());
        }
        (h.to_string(), parse_valid_port(p_str)?)
    } else {
        (authority.to_string(), 443)
    };

    if host.is_empty() {
        return Err("Missing host in URL".to_string());
    }

    Ok(ParsedHttpsUrl {
        host,
        port,
        path_and_query,
    })
}

fn parse_valid_port(raw: &str) -> Result<u16, String> {
    let port = raw
        .parse::<u16>()
        .map_err(|_| format!("Invalid port '{raw}'"))?;
    if port == 0 {
        return Err("Port 0 is not valid".to_string());
    }
    Ok(port)
}

pub fn resolve_release_api_url(
    repo_override: Option<&str>,
    default_repo: &str,
) -> Result<String, String> {
    let raw = repo_override
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .unwrap_or_else(|| default_repo.trim());
    if raw.is_empty() {
        return Err("Update repository is not configured".to_string());
    }

    if raw.contains("://") {
        let parsed = parse_https_url(raw)?;
        let path_trimmed = parsed.path_and_query.trim_matches('/');
        if parsed.path_and_query.contains("/api/") {
            let base = format_authority(&parsed.host, parsed.port);
            return Ok(format!("https://{base}{}", parsed.path_and_query));
        }

        let clean_path = path_trimmed.strip_suffix(".git").unwrap_or(path_trimmed);
        let parts: Vec<&str> = clean_path.split('/').filter(|s| !s.is_empty()).collect();
        if parts.len() < 2 {
            return Err(format!("Expected owner/repo in URL '{raw}'"));
        }
        let owner = parts[0];
        let repo = parts[1];
        if parsed.host.eq_ignore_ascii_case("github.com") {
            return Ok(format!(
                "https://api.github.com/repos/{owner}/{repo}/releases/latest"
            ));
        }
        let base = format_authority(&parsed.host, parsed.port);
        return Ok(format!(
            "https://{base}/api/v1/repos/{owner}/{repo}/releases/latest"
        ));
    }

    let clean = raw
        .trim_matches('/')
        .strip_suffix(".git")
        .unwrap_or(raw.trim_matches('/'));
    let parts: Vec<&str> = clean.split('/').filter(|s| !s.is_empty()).collect();
    if parts.len() != 2 {
        return Err(format!(
            "Update repo '{raw}' must be 'owner/repo' or an https:// URL"
        ));
    }
    Ok(format!(
        "https://api.github.com/repos/{}/{}/releases/latest",
        parts[0], parts[1]
    ))
}

fn format_authority(host: &str, port: u16) -> String {
    if port == 443 {
        host.to_string()
    } else {
        format!("{host}:{port}")
    }
}

#[derive(Debug, Deserialize)]
struct ReleasePayload {
    tag_name: Option<String>,
    html_url: Option<String>,
    #[serde(default)]
    draft: bool,
    #[serde(default)]
    prerelease: bool,
    #[serde(default)]
    assets: Vec<ReleaseAssetPayload>,
}

#[derive(Debug, Deserialize)]
struct ReleaseAssetPayload {
    name: String,
    browser_download_url: String,
    #[serde(default)]
    size: u64,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub struct ReleaseCandidate {
    pub version: String,
    pub release_url: String,
    pub exe_name: String,
    pub exe_url: String,
    pub exe_size: u64,
    pub checksum_url: String,
}

#[derive(Debug, Clone, PartialEq, Eq)]
pub enum ReleaseCheckOutcome {
    UpToDate,
    IgnoredPrerelease,
    UpdateAvailable(ReleaseCandidate),
}

pub fn parse_release_json(
    bytes: &[u8],
    current_version: &str,
) -> Result<ReleaseCheckOutcome, String> {
    let payload: ReleasePayload =
        serde_json::from_slice(bytes).map_err(|e| format!("Invalid release JSON: {e}"))?;

    if payload.draft || payload.prerelease {
        return Ok(ReleaseCheckOutcome::IgnoredPrerelease);
    }

    let tag_raw = payload
        .tag_name
        .as_deref()
        .map(str::trim)
        .filter(|s| !s.is_empty())
        .ok_or_else(|| "Release JSON is missing tag_name".to_string())?;

    let remote_ver = SemVer::parse(tag_raw)
        .ok_or_else(|| format!("Release tag '{tag_raw}' is not valid SemVer"))?;
    if remote_ver.is_prerelease() {
        return Ok(ReleaseCheckOutcome::IgnoredPrerelease);
    }

    let current_ver = SemVer::parse(current_version)
        .ok_or_else(|| format!("Current version '{current_version}' is not valid SemVer"))?;

    if remote_ver <= current_ver {
        return Ok(ReleaseCheckOutcome::UpToDate);
    }

    let exe_asset = select_exe_asset(&payload.assets)
        .ok_or_else(|| "Release does not contain CockpitOverlay.exe asset".to_string())?;

    let _ = parse_https_url(&exe_asset.browser_download_url)?;
    if exe_asset.size > 0
        && (exe_asset.size < MIN_VALID_EXE_BYTES || exe_asset.size > MAX_VALID_EXE_BYTES)
    {
        return Err(format!(
            "Release executable size ({} bytes) is out of allowed bounds",
            exe_asset.size
        ));
    }

    let checksum_asset = select_checksum_asset(&payload.assets, &exe_asset.name)
        .ok_or_else(|| "Release is missing SHA256SUMS.txt or .sha256 checksum asset".to_string())?;
    let _ = parse_https_url(&checksum_asset.browser_download_url)?;

    let release_url = payload
        .html_url
        .as_deref()
        .map(str::trim)
        .filter(|s| parse_https_url(s).is_ok())
        .unwrap_or(&exe_asset.browser_download_url)
        .to_string();

    Ok(ReleaseCheckOutcome::UpdateAvailable(ReleaseCandidate {
        version: remote_ver.canonical_string(),
        release_url,
        exe_name: exe_asset.name.clone(),
        exe_url: exe_asset.browser_download_url.clone(),
        exe_size: exe_asset.size,
        checksum_url: checksum_asset.browser_download_url.clone(),
    }))
}

fn select_exe_asset(assets: &[ReleaseAssetPayload]) -> Option<&ReleaseAssetPayload> {
    if let Some(exact) = assets
        .iter()
        .find(|a| a.name.trim().eq_ignore_ascii_case("CockpitOverlay.exe"))
    {
        return Some(exact);
    }
    assets.iter().find(|a| {
        let lower = a.name.trim().to_ascii_lowercase();
        lower.starts_with("cockpitoverlay")
            && lower.ends_with(".exe")
            && !lower.contains(".ui.")
    })
}

fn select_checksum_asset<'a>(
    assets: &'a [ReleaseAssetPayload],
    exe_name: &str,
) -> Option<&'a ReleaseAssetPayload> {
    if let Some(sums) = assets
        .iter()
        .find(|a| a.name.trim().eq_ignore_ascii_case("SHA256SUMS.txt"))
    {
        return Some(sums);
    }
    let expected_sha = format!("{}.sha256", exe_name.trim());
    if let Some(exact_sha) = assets
        .iter()
        .find(|a| a.name.trim().eq_ignore_ascii_case(&expected_sha))
    {
        return Some(exact_sha);
    }
    assets
        .iter()
        .find(|a| a.name.trim().eq_ignore_ascii_case("SHA256SUMS"))
}

pub fn parse_sha256_for_asset(content: &str, asset_name: &str) -> Option<String> {
    let target_name = Path::new(asset_name.trim())
        .file_name()
        .and_then(|n| n.to_str())
        .unwrap_or(asset_name.trim());

    let mut valid_lines = Vec::new();
    for raw_line in content.lines() {
        let line = raw_line.trim().trim_start_matches('\u{feff}');
        if line.is_empty() || line.starts_with('#') {
            continue;
        }
        let mut parts = line.splitn(2, char::is_whitespace);
        let hash_raw = parts.next()?.trim();
        if !is_sha256_hex(hash_raw) {
            continue;
        }
        let hash_lower = hash_raw.to_ascii_lowercase();
        let file_part = parts.next().map(str::trim).unwrap_or("");
        if file_part.is_empty() {
            valid_lines.push((hash_lower, None));
            continue;
        }
        let cleaned_file = file_part.trim_start_matches('*').trim();
        let base_name = Path::new(cleaned_file)
            .file_name()
            .and_then(|n| n.to_str())
            .unwrap_or(cleaned_file);
        if base_name.eq_ignore_ascii_case(target_name) {
            return Some(hash_lower);
        }
        valid_lines.push((hash_lower, Some(base_name.to_string())));
    }

    if valid_lines.len() == 1 && valid_lines[0].1.is_none() {
        return Some(valid_lines[0].0.clone());
    }
    None
}

fn is_sha256_hex(s: &str) -> bool {
    s.len() == 64 && s.bytes().all(|b| b.is_ascii_hexdigit())
}

pub fn is_dev_build_dir(dir: &Path) -> bool {
    let comps: Vec<String> = dir
        .components()
        .filter_map(|c| c.as_os_str().to_str())
        .map(|s| s.to_ascii_lowercase())
        .collect();
    comps.windows(2).any(|w| {
        matches!(
            (w[0].as_str(), w[1].as_str()),
            ("target" | "bin", "debug" | "release")
        )
    }) || comps.windows(3).any(|w| {
        w[0] == "target" && matches!(w[2].as_str(), "debug" | "release")
    })
}

pub fn can_self_update_at(exe_path: &Path) -> bool {
    let Some(dir) = exe_path.parent() else {
        return false;
    };
    if is_dev_build_dir(dir) {
        return false;
    }
    let probe = dir.join(format!(".cockpit-update-probe.{}", std::process::id()));
    let writable = fs::OpenOptions::new()
        .write(true)
        .create_new(true)
        .open(&probe)
        .and_then(|mut f| f.write_all(b"ok"))
        .is_ok();
    let _ = fs::remove_file(&probe);
    writable
}

fn append_filename_suffix(path: &Path, suffix: &str) -> PathBuf {
    let name = path
        .file_name()
        .and_then(|n| n.to_str())
        .unwrap_or("CockpitOverlay.exe");
    let new_name = format!("{name}{suffix}");
    match path.parent() {
        Some(parent) => parent.join(new_name),
        None => PathBuf::from(new_name),
    }
}

pub fn staged_path_for(exe_path: &Path) -> PathBuf {
    append_filename_suffix(exe_path, ".new")
}

pub fn backup_path_for(exe_path: &Path) -> PathBuf {
    append_filename_suffix(exe_path, ".old")
}

pub fn cleanup_stale_update_files(current_exe: &Path) {
    let targets = [backup_path_for(current_exe), staged_path_for(current_exe)];
    for target in targets {
        if !target.exists() {
            continue;
        }
        for attempt in 0..8 {
            if fs::remove_file(&target).is_ok() || !target.exists() {
                break;
            }
            if attempt < 7 {
                thread::sleep(Duration::from_millis(250));
            }
        }
    }

    if let Some(dir) = current_exe.parent() {
        if let Ok(entries) = fs::read_dir(dir) {
            for entry in entries.flatten() {
                if let Some(name) = entry.file_name().to_str() {
                    if name.starts_with(".cockpit-update-probe.") {
                        let _ = fs::remove_file(entry.path());
                    }
                }
            }
        }
    }
}

pub fn wait_for_process_exit(pid: u32, timeout: Duration) {
    if pid == 0 || pid == std::process::id() {
        return;
    }
    let handle = unsafe { OpenProcess(PROCESS_SYNCHRONIZE, 0, pid) };
    if handle.is_null() {
        return;
    }
    let wait_ms = timeout.as_millis().min(u32::MAX as u128) as u32;
    let res = unsafe { WaitForSingleObject(handle, wait_ms) };
    unsafe {
        CloseHandle(handle);
    }
    if res == WAIT_OBJECT_0 {
        thread::sleep(Duration::from_millis(80));
    }
}

fn move_file_replace_retry(src: &Path, dst: &Path) -> Result<(), String> {
    let src_w = to_wide(&src.to_string_lossy());
    let dst_w = to_wide(&dst.to_string_lossy());
    let mut last_err = 0i32;
    for attempt in 0..4 {
        let ok = unsafe {
            MoveFileExW(
                src_w.as_ptr(),
                dst_w.as_ptr(),
                MOVEFILE_REPLACE_EXISTING | MOVEFILE_WRITE_THROUGH,
            )
        };
        if ok != 0 {
            return Ok(());
        }
        last_err = std::io::Error::last_os_error()
            .raw_os_error()
            .unwrap_or_default();
        if attempt < 3 {
            thread::sleep(Duration::from_millis(120));
        }
    }
    Err(format!(
        "Failed to move '{}' to '{}' (Win32 error {last_err})",
        src.display(),
        dst.display()
    ))
}

pub fn verify_staged_binary(staged_path: &Path, expected_version: &str) -> Result<(), String> {
    if !staged_path.is_file() {
        return Err("Staged update file does not exist".to_string());
    }
    let expected = SemVer::parse(expected_version)
        .ok_or_else(|| format!("Invalid expected version '{expected_version}'"))?;

    let mut cmd = Command::new(staged_path);
    cmd.arg("--version")
        .stdin(Stdio::null())
        .stdout(Stdio::piped())
        .stderr(Stdio::piped())
        .creation_flags(CREATE_NO_WINDOW);

    let mut child = cmd
        .spawn()
        .map_err(|e| format!("Failed to run staged binary check: {e}"))?;

    let deadline = Instant::now() + SMOKE_CHECK_TIMEOUT;
    loop {
        match child.try_wait() {
            Ok(Some(_)) => break,
            Ok(None) => {
                if Instant::now() >= deadline {
                    let _ = child.kill();
                    let _ = child.wait();
                    return Err("Staged binary --version check timed out".to_string());
                }
                thread::sleep(Duration::from_millis(40));
            }
            Err(e) => {
                let _ = child.kill();
                return Err(format!("Failed while waiting for staged binary: {e}"));
            }
        }
    }

    let output = child
        .wait_with_output()
        .map_err(|e| format!("Failed to read staged binary output: {e}"))?;
    if !output.status.success() {
        return Err(format!(
            "Staged binary --version exited with status {}",
            output.status
        ));
    }

    let stdout = String::from_utf8_lossy(&output.stdout);
    let found = stdout
        .split_whitespace()
        .filter_map(SemVer::parse)
        .any(|v| v == expected);
    if !found {
        return Err(format!(
            "Staged binary reported unexpected version output '{}'",
            stdout.trim()
        ));
    }
    Ok(())
}

pub fn apply_staged_update_and_relaunch(
    current_exe: &Path,
    staged_exe: &Path,
    passthrough_args: &[String],
) -> Result<(), String> {
    if !staged_exe.is_file() {
        return Err("Staged update binary is missing".to_string());
    }
    if !current_exe.is_file() {
        return Err("Current executable path is invalid".to_string());
    }

    let old_exe = backup_path_for(current_exe);
    if old_exe.exists() {
        let _ = fs::remove_file(&old_exe);
    }

    move_file_replace_retry(current_exe, &old_exe)?;

    if let Err(err) = move_file_replace_retry(staged_exe, current_exe) {
        let _ = move_file_replace_retry(&old_exe, current_exe);
        return Err(err);
    }

    let mut cmd = Command::new(current_exe);
    cmd.arg("--wait-pid").arg(std::process::id().to_string());
    for arg in passthrough_args {
        cmd.arg(arg);
    }
    if let Some(parent) = current_exe.parent() {
        cmd.current_dir(parent);
    }
    cmd.creation_flags(CREATE_NEW_PROCESS_GROUP);

    if let Err(err) = cmd.spawn() {
        let _ = move_file_replace_retry(current_exe, staged_exe);
        let _ = move_file_replace_retry(&old_exe, current_exe);
        return Err(format!("Failed to launch updated CockpitOverlay: {err}"));
    }

    Ok(())
}

pub fn open_url_in_browser(url: &str) -> bool {
    if parse_https_url(url).is_err() {
        return false;
    }
    let op = to_wide("open");
    let target = to_wide(url.trim());
    let res = unsafe {
        ShellExecuteW(
            std::ptr::null_mut(),
            op.as_ptr(),
            target.as_ptr(),
            std::ptr::null(),
            std::ptr::null(),
            SW_SHOWNORMAL,
        )
    };
    (res as isize) > 32
}

struct BCryptAlgGuard(BCRYPT_ALG_HANDLE);
impl Drop for BCryptAlgGuard {
    fn drop(&mut self) {
        if !self.0.is_null() {
            unsafe {
                BCryptCloseAlgorithmProvider(self.0, 0);
            }
        }
    }
}

struct BCryptHashGuard {
    handle: BCRYPT_HASH_HANDLE,
    _obj: Vec<u8>,
}

impl Drop for BCryptHashGuard {
    fn drop(&mut self) {
        if !self.handle.is_null() {
            unsafe {
                BCryptDestroyHash(self.handle);
            }
        }
    }
}

struct Sha256Hasher {
    _alg: BCryptAlgGuard,
    hash: BCryptHashGuard,
}

impl Sha256Hasher {
    fn new() -> Result<Self, String> {
        let mut alg_handle: BCRYPT_ALG_HANDLE = std::ptr::null_mut();
        let st = unsafe {
            BCryptOpenAlgorithmProvider(&mut alg_handle, BCRYPT_SHA256_ALGORITHM, std::ptr::null(), 0)
        };
        if st < 0 || alg_handle.is_null() {
            return Err(format!("BCryptOpenAlgorithmProvider failed (0x{st:08x})"));
        }
        let alg = BCryptAlgGuard(alg_handle);

        let mut obj_len: u32 = 0;
        let mut res_len: u32 = 0;
        let st = unsafe {
            BCryptGetProperty(
                alg.0,
                BCRYPT_OBJECT_LENGTH,
                (&mut obj_len as *mut u32).cast(),
                std::mem::size_of::<u32>() as u32,
                &mut res_len,
                0,
            )
        };
        if st < 0 || obj_len == 0 {
            return Err(format!("BCryptGetProperty(ObjectLength) failed (0x{st:08x})"));
        }

        let mut hash_len: u32 = 0;
        let st = unsafe {
            BCryptGetProperty(
                alg.0,
                BCRYPT_HASH_LENGTH,
                (&mut hash_len as *mut u32).cast(),
                std::mem::size_of::<u32>() as u32,
                &mut res_len,
                0,
            )
        };
        if st < 0 || hash_len != 32 {
            return Err(format!("Unexpected SHA256 digest length {hash_len}"));
        }

        let mut obj = vec![0u8; obj_len as usize];
        let mut hash_handle: BCRYPT_HASH_HANDLE = std::ptr::null_mut();
        let st = unsafe {
            BCryptCreateHash(
                alg.0,
                &mut hash_handle,
                obj.as_mut_ptr(),
                obj_len,
                std::ptr::null(),
                0,
                0,
            )
        };
        if st < 0 || hash_handle.is_null() {
            return Err(format!("BCryptCreateHash failed (0x{st:08x})"));
        }

        Ok(Self {
            _alg: alg,
            hash: BCryptHashGuard {
                handle: hash_handle,
                _obj: obj,
            },
        })
    }

    fn update(&mut self, data: &[u8]) -> Result<(), String> {
        if data.is_empty() {
            return Ok(());
        }
        let mut offset = 0usize;
        while offset < data.len() {
            let chunk_len = (data.len() - offset).min(u32::MAX as usize);
            let st = unsafe {
                BCryptHashData(
                    self.hash.handle,
                    data[offset..offset + chunk_len].as_ptr(),
                    chunk_len as u32,
                    0,
                )
            };
            if st < 0 {
                return Err(format!("BCryptHashData failed (0x{st:08x})"));
            }
            offset += chunk_len;
        }
        Ok(())
    }

    fn finalize_hex(self) -> Result<String, String> {
        let mut digest = [0u8; 32];
        let st = unsafe {
            BCryptFinishHash(
                self.hash.handle,
                digest.as_mut_ptr(),
                digest.len() as u32,
                0,
            )
        };
        if st < 0 {
            return Err(format!("BCryptFinishHash failed (0x{st:08x})"));
        }
        Ok(bytes_to_hex_lower(&digest))
    }
}

fn bytes_to_hex_lower(bytes: &[u8]) -> String {
    const HEX: &[u8; 16] = b"0123456789abcdef";
    let mut out = String::with_capacity(bytes.len() * 2);
    for &b in bytes {
        out.push(HEX[(b >> 4) as usize] as char);
        out.push(HEX[(b & 0x0f) as usize] as char);
    }
    out
}

pub fn sha256_bytes(data: &[u8]) -> Result<String, String> {
    let mut hasher = Sha256Hasher::new()?;
    hasher.update(data)?;
    hasher.finalize_hex()
}

pub fn sha256_file(path: &Path) -> Result<String, String> {
    let mut file =
        fs::File::open(path).map_err(|e| format!("Failed to open '{}' for hashing: {e}", path.display()))?;
    let mut hasher = Sha256Hasher::new()?;
    let mut buf = [0u8; 65536];
    loop {
        let n = file
            .read(&mut buf)
            .map_err(|e| format!("Failed to read '{}': {e}", path.display()))?;
        if n == 0 {
            break;
        }
        hasher.update(&buf[..n])?;
    }
    hasher.finalize_hex()
}

struct WinHttpHandle(*mut core::ffi::c_void);
impl Drop for WinHttpHandle {
    fn drop(&mut self) {
        if !self.0.is_null() {
            unsafe {
                WinHttpCloseHandle(self.0);
            }
        }
    }
}

enum HttpMemoryResponse {
    NotModified,
    Ok {
        body: Vec<u8>,
        etag: Option<String>,
    },
}

fn open_winhttp_session(app_version: &str) -> Result<WinHttpHandle, String> {
    let ua = to_wide(&format!("CockpitOverlay/{app_version}"));
    let mut h = unsafe {
        WinHttpOpen(
            ua.as_ptr(),
            WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY,
            std::ptr::null(),
            std::ptr::null(),
            0,
        )
    };
    if h.is_null() {
        h = unsafe {
            WinHttpOpen(
                ua.as_ptr(),
                WINHTTP_ACCESS_TYPE_DEFAULT_PROXY,
                std::ptr::null(),
                std::ptr::null(),
                0,
            )
        };
    }
    if h.is_null() {
        let err = std::io::Error::last_os_error();
        return Err(format!("WinHttpOpen failed: {err}"));
    }
    unsafe {
        WinHttpSetTimeouts(h, 10_000, 10_000, 15_000, 60_000);
    }
    Ok(WinHttpHandle(h))
}

fn send_https_get(
    session: &WinHttpHandle,
    url: &str,
    accept: &str,
    etag: Option<&str>,
) -> Result<(WinHttpHandle, WinHttpHandle, u32, Option<String>, Option<u64>), String> {
    let parsed = parse_https_url(url)?;
    let host_w = to_wide(&parsed.host);
    let hconn = unsafe { WinHttpConnect(session.0, host_w.as_ptr(), parsed.port, 0) };
    if hconn.is_null() {
        return Err(format!(
            "Failed to connect to '{}': {}",
            parsed.host,
            std::io::Error::last_os_error()
        ));
    }
    let conn = WinHttpHandle(hconn);

    let verb_w = to_wide("GET");
    let path_w = to_wide(&parsed.path_and_query);
    let hreq = unsafe {
        WinHttpOpenRequest(
            conn.0,
            verb_w.as_ptr(),
            path_w.as_ptr(),
            std::ptr::null(),
            std::ptr::null(),
            std::ptr::null(),
            WINHTTP_FLAG_SECURE,
        )
    };
    if hreq.is_null() {
        return Err(format!(
            "WinHttpOpenRequest failed: {}",
            std::io::Error::last_os_error()
        ));
    }
    let req = WinHttpHandle(hreq);

    let redirect_policy: u32 = WINHTTP_OPTION_REDIRECT_POLICY_DISALLOW_HTTPS_TO_HTTP;
    unsafe {
        WinHttpSetOption(
            req.0,
            WINHTTP_OPTION_REDIRECT_POLICY,
            (&redirect_policy as *const u32).cast(),
            std::mem::size_of::<u32>() as u32,
        );
    }

    let mut headers = format!("Accept: {accept}\r\n");
    if let Some(tag) = etag.map(str::trim).filter(|s| !s.is_empty()) {
        headers.push_str(&format!("If-None-Match: {tag}\r\n"));
    }
    let headers_w = to_wide(&headers);
    let add_ok = unsafe {
        WinHttpAddRequestHeaders(
            req.0,
            headers_w.as_ptr(),
            u32::MAX,
            WINHTTP_ADDREQ_FLAG_ADD | WINHTTP_ADDREQ_FLAG_REPLACE,
        )
    };
    if add_ok == 0 {
        return Err(format!(
            "WinHttpAddRequestHeaders failed: {}",
            std::io::Error::last_os_error()
        ));
    }

    let send_ok = unsafe {
        WinHttpSendRequest(
            req.0,
            std::ptr::null(),
            0,
            std::ptr::null(),
            0,
            0,
            0,
        )
    };
    if send_ok == 0 {
        return Err(format!(
            "HTTPS request failed: {}",
            std::io::Error::last_os_error()
        ));
    }

    let recv_ok = unsafe { WinHttpReceiveResponse(req.0, std::ptr::null_mut()) };
    if recv_ok == 0 {
        return Err(format!(
            "HTTPS response failed: {}",
            std::io::Error::last_os_error()
        ));
    }

    let mut status_code: u32 = 0;
    let mut status_len: u32 = std::mem::size_of::<u32>() as u32;
    let status_ok = unsafe {
        WinHttpQueryHeaders(
            req.0,
            WINHTTP_QUERY_STATUS_CODE | WINHTTP_QUERY_FLAG_NUMBER,
            std::ptr::null(),
            (&mut status_code as *mut u32).cast(),
            &mut status_len,
            std::ptr::null_mut(),
        )
    };
    if status_ok == 0 {
        return Err("Failed to query HTTP status code".to_string());
    }

    let mut etag_buf = [0u16; 256];
    let mut etag_bytes = (etag_buf.len() * std::mem::size_of::<u16>()) as u32;
    let resp_etag = if unsafe {
        WinHttpQueryHeaders(
            req.0,
            WINHTTP_QUERY_ETAG,
            std::ptr::null(),
            etag_buf.as_mut_ptr().cast(),
            &mut etag_bytes,
            std::ptr::null_mut(),
        )
    } != 0
    {
        let chars = (etag_bytes as usize / 2).min(etag_buf.len());
        let s = String::from_utf16_lossy(&etag_buf[..chars]);
        let trimmed = s.trim_end_matches('\0').trim();
        if trimmed.is_empty() {
            None
        } else {
            Some(trimmed.to_string())
        }
    } else {
        None
    };

    let mut content_len: u64 = 0;
    let mut content_len_size: u32 = std::mem::size_of::<u64>() as u32;
    let resp_content_len = if unsafe {
        WinHttpQueryHeaders(
            req.0,
            WINHTTP_QUERY_CONTENT_LENGTH | WINHTTP_QUERY_FLAG_NUMBER64,
            std::ptr::null(),
            (&mut content_len as *mut u64).cast(),
            &mut content_len_size,
            std::ptr::null_mut(),
        )
    } != 0
    {
        Some(content_len)
    } else {
        None
    };

    Ok((conn, req, status_code, resp_etag, resp_content_len))
}

fn http_status_error(status: u32) -> String {
    match status {
        404 => "No releases published yet (404)".to_string(),
        403 | 429 => format!("API rate limit or access denied (HTTP {status})"),
        _ => format!("HTTP error {status}"),
    }
}

fn http_get_bytes(
    session: &WinHttpHandle,
    url: &str,
    accept: &str,
    etag: Option<&str>,
    max_bytes: usize,
) -> Result<HttpMemoryResponse, String> {
    let (_conn, req, status, resp_etag, content_len) = send_https_get(session, url, accept, etag)?;
    if status == 304 {
        return Ok(HttpMemoryResponse::NotModified);
    }
    if !(200..300).contains(&status) {
        return Err(http_status_error(status));
    }
    if let Some(len) = content_len {
        if len > max_bytes as u64 {
            return Err(format!("Response size ({len} bytes) exceeds limit"));
        }
    }

    let mut out = Vec::with_capacity(content_len.unwrap_or(4096).min(max_bytes as u64) as usize);
    let mut chunk = [0u8; 16384];
    loop {
        let mut read: u32 = 0;
        let ok = unsafe {
            WinHttpReadData(
                req.0,
                chunk.as_mut_ptr().cast(),
                chunk.len() as u32,
                &mut read,
            )
        };
        if ok == 0 {
            return Err(format!(
                "Failed reading HTTPS response: {}",
                std::io::Error::last_os_error()
            ));
        }
        if read == 0 {
            break;
        }
        let new_len = out.len().saturating_add(read as usize);
        if new_len > max_bytes {
            return Err("HTTPS response exceeded maximum allowed size".to_string());
        }
        out.extend_from_slice(&chunk[..read as usize]);
    }

    Ok(HttpMemoryResponse::Ok {
        body: out,
        etag: resp_etag,
    })
}

fn http_download_file_verified<F>(
    session: &WinHttpHandle,
    url: &str,
    dst_path: &Path,
    expected_sha256: &str,
    stop_flag: &AtomicBool,
    mut on_progress: F,
) -> Result<(), String>
where
    F: FnMut(u64, Option<u64>),
{
    let (_conn, req, status, _, content_len) =
        send_https_get(session, url, "application/octet-stream, */*", None)?;
    if !(200..300).contains(&status) {
        return Err(http_status_error(status));
    }
    if let Some(len) = content_len {
        if len < MIN_VALID_EXE_BYTES || len > MAX_VALID_EXE_BYTES {
            return Err(format!("Download size ({len} bytes) is out of allowed bounds"));
        }
    }

    let temp_part = append_filename_suffix(dst_path, ".part");
    let _ = fs::remove_file(&temp_part);

    let mut file = fs::File::create(&temp_part)
        .map_err(|e| format!("Failed to create '{}': {e}", temp_part.display()))?;
    let mut hasher = Sha256Hasher::new()?;

    let mut downloaded: u64 = 0;
    let mut last_reported_pct: i32 = -1;
    let mut last_reported_bytes: u64 = 0;
    let mut buf = [0u8; 65536];

    let dl_result: Result<(), String> = (|| {
        loop {
            if stop_flag.load(Ordering::Acquire) {
                return Err("Update download cancelled".to_string());
            }
            let mut read: u32 = 0;
            let ok = unsafe {
                WinHttpReadData(
                    req.0,
                    buf.as_mut_ptr().cast(),
                    buf.len() as u32,
                    &mut read,
                )
            };
            if ok == 0 {
                return Err(format!(
                    "Download interrupted: {}",
                    std::io::Error::last_os_error()
                ));
            }
            if read == 0 {
                break;
            }
            let slice = &buf[..read as usize];
            downloaded = downloaded.saturating_add(read as u64);
            if downloaded > MAX_VALID_EXE_BYTES {
                return Err("Downloaded binary exceeds maximum allowed size".to_string());
            }
            file.write_all(slice)
                .map_err(|e| format!("Failed writing update file: {e}"))?;
            hasher.update(slice)?;

            if let Some(total) = content_len.filter(|&t| t > 0) {
                let pct = ((downloaded.saturating_mul(100)) / total).min(100) as i32;
                if pct - last_reported_pct >= 5 || pct == 100 {
                    last_reported_pct = pct;
                    on_progress(downloaded, Some(total));
                }
            } else if downloaded.saturating_sub(last_reported_bytes) >= 256 * 1024 {
                last_reported_bytes = downloaded;
                on_progress(downloaded, None);
            }
        }

        if downloaded < MIN_VALID_EXE_BYTES {
            return Err("Downloaded binary is unexpectedly small".to_string());
        }
        if let Some(expected_len) = content_len {
            if downloaded != expected_len {
                return Err(format!(
                    "Incomplete download ({downloaded} of {expected_len} bytes)"
                ));
            }
        }
        file.flush()
            .map_err(|e| format!("Failed flushing update file: {e}"))?;
        Ok(())
    })();

    drop(file);
    if let Err(err) = dl_result {
        let _ = fs::remove_file(&temp_part);
        return Err(err);
    }

    let actual_sha = match hasher.finalize_hex() {
        Ok(h) => h,
        Err(err) => {
            let _ = fs::remove_file(&temp_part);
            return Err(err);
        }
    };
    if !actual_sha.eq_ignore_ascii_case(expected_sha256) {
        let _ = fs::remove_file(&temp_part);
        return Err("SHA-256 verification failed for downloaded binary".to_string());
    }

    if let Err(err) = move_file_replace_retry(&temp_part, dst_path) {
        let _ = fs::remove_file(&temp_part);
        return Err(err);
    }

    Ok(())
}

#[derive(Debug, Clone)]
enum UpdaterCommand {
    CheckNow,
    InstallNow,
    UpdateConfig(UpdaterConfig),
}

pub struct AutoUpdaterHandle {
    cmd_tx: mpsc::Sender<UpdaterCommand>,
    wake: Arc<(Mutex<bool>, Condvar)>,
    stop_flag: Arc<AtomicBool>,
    join: Option<JoinHandle<()>>,
}

impl AutoUpdaterHandle {
    pub fn start(
        initial_cfg: UpdaterConfig,
        app_version: String,
        on_status: Box<dyn Fn(UpdateSnapshot) + Send + Sync>,
    ) -> Self {
        let (cmd_tx, cmd_rx) = mpsc::channel::<UpdaterCommand>();
        let wake = Arc::new((Mutex::new(false), Condvar::new()));
        let stop_flag = Arc::new(AtomicBool::new(false));

        let can_self_update = !cfg!(debug_assertions)
            && std::env::current_exe()
                .map(|p| can_self_update_at(&p))
                .unwrap_or(false);

        let wake_bg = Arc::clone(&wake);
        let stop_bg = Arc::clone(&stop_flag);
        let cb = Arc::new(on_status);

        let join = thread::Builder::new()
            .name("cockpit-updater".into())
            .spawn(move || {
                updater_loop(
                    initial_cfg,
                    app_version,
                    can_self_update,
                    cmd_rx,
                    wake_bg,
                    stop_bg,
                    cb,
                );
            })
            .expect("spawn updater thread");

        Self {
            cmd_tx,
            wake,
            stop_flag,
            join: Some(join),
        }
    }

    pub fn check_now(&self) {
        let _ = self.cmd_tx.send(UpdaterCommand::CheckNow);
        self.signal_wake();
    }

    pub fn install_now(&self) {
        let _ = self.cmd_tx.send(UpdaterCommand::InstallNow);
        self.signal_wake();
    }

    pub fn update_config(&self, cfg: UpdaterConfig) {
        let _ = self.cmd_tx.send(UpdaterCommand::UpdateConfig(cfg));
        self.signal_wake();
    }

    pub fn shutdown(&mut self) {
        self.stop_flag.store(true, Ordering::Release);
        self.signal_wake();
        if let Some(handle) = self.join.take() {
            let _ = handle.join();
        }
    }

    fn signal_wake(&self) {
        let (lock, cvar) = &*self.wake;
        if let Ok(mut guard) = lock.lock() {
            *guard = true;
            cvar.notify_all();
        }
    }
}

impl Drop for AutoUpdaterHandle {
    fn drop(&mut self) {
        self.shutdown();
    }
}

struct WorkerState {
    cfg: UpdaterConfig,
    app_version: String,
    can_self_update: bool,
    status: UpdateStatus,
    last_etag: Option<String>,
    last_candidate: Option<ReleaseCandidate>,
    next_check_at: Option<Instant>,
}

impl WorkerState {
    fn snapshot(&self) -> UpdateSnapshot {
        UpdateSnapshot {
            status: self.status.clone(),
            mode: self.cfg.mode.clone(),
            can_self_update: self.can_self_update,
        }
    }

    fn emit(&self, cb: &Arc<Box<dyn Fn(UpdateSnapshot) + Send + Sync>>) {
        cb(self.snapshot());
    }
}

fn updater_loop(
    initial_cfg: UpdaterConfig,
    app_version: String,
    can_self_update: bool,
    cmd_rx: mpsc::Receiver<UpdaterCommand>,
    wake: Arc<(Mutex<bool>, Condvar)>,
    stop_flag: Arc<AtomicBool>,
    cb: Arc<Box<dyn Fn(UpdateSnapshot) + Send + Sync>>,
) {
    let initial_next = if initial_cfg.mode == UPDATE_MODE_OFF {
        None
    } else {
        Some(Instant::now() + INITIAL_CHECK_DELAY)
    };

    let mut state = WorkerState {
        cfg: initial_cfg,
        app_version,
        can_self_update,
        status: UpdateStatus::Idle,
        last_etag: None,
        last_candidate: None,
        next_check_at: initial_next,
    };
    state.emit(&cb);

    while !stop_flag.load(Ordering::Acquire) {
        let mut check_requested = false;
        let mut install_requested = false;

        while let Ok(cmd) = cmd_rx.try_recv() {
            match cmd {
                UpdaterCommand::CheckNow => {
                    check_requested = true;
                }
                UpdaterCommand::InstallNow => {
                    install_requested = true;
                }
                UpdaterCommand::UpdateConfig(next_cfg) => {
                    let repo_changed = next_cfg.repo_override != state.cfg.repo_override;
                    let interval_changed =
                        next_cfg.interval_minutes != state.cfg.interval_minutes;
                    let prev_mode = state.cfg.mode.clone();
                    state.cfg = next_cfg;

                    if repo_changed {
                        state.last_etag = None;
                        state.last_candidate = None;
                        if state.cfg.mode != UPDATE_MODE_OFF {
                            check_requested = true;
                        }
                    }

                    if state.cfg.mode == UPDATE_MODE_OFF {
                        state.next_check_at = None;
                    } else if prev_mode == UPDATE_MODE_OFF {
                        state.next_check_at = Some(Instant::now() + Duration::from_secs(3));
                    } else if interval_changed {
                        state.next_check_at =
                            Some(Instant::now() + Duration::from_secs(state.cfg.interval_minutes * 60));
                    }

                    if state.cfg.mode == UPDATE_MODE_AUTO && prev_mode != UPDATE_MODE_AUTO {
                        if let UpdateStatus::Available { .. } = state.status {
                            install_requested = true;
                        } else if let UpdateStatus::ReadyToInstall {
                            ref version,
                            ref staged_path,
                            ref release_url,
                            auto_install_requested: false,
                        } = state.status
                        {
                            state.status = UpdateStatus::ReadyToInstall {
                                version: version.clone(),
                                staged_path: staged_path.clone(),
                                release_url: release_url.clone(),
                                auto_install_requested: true,
                            };
                        }
                    }

                    state.emit(&cb);
                }
            }
        }

        if stop_flag.load(Ordering::Acquire) {
            break;
        }

        if install_requested {
            if let UpdateStatus::ReadyToInstall {
                ref version,
                ref staged_path,
                ref release_url,
                ..
            } = state.status
            {
                if staged_path.is_file() {
                    state.status = UpdateStatus::ReadyToInstall {
                        version: version.clone(),
                        staged_path: staged_path.clone(),
                        release_url: release_url.clone(),
                        auto_install_requested: true,
                    };
                    state.emit(&cb);
                    continue;
                }
            }

            if state.last_candidate.is_none() {
                perform_check(&mut state, true, &cb);
            }
            if let Some(candidate) = state.last_candidate.clone() {
                if state.can_self_update {
                    perform_stage(&mut state, &candidate, true, &stop_flag, &cb);
                }
            }
            continue;
        }

        let due_check = state
            .next_check_at
            .map(|t| Instant::now() >= t)
            .unwrap_or(false)
            && state.cfg.mode != UPDATE_MODE_OFF;

        if check_requested || due_check {
            let prev_staged = match &state.status {
                UpdateStatus::ReadyToInstall {
                    version,
                    staged_path,
                    release_url,
                    auto_install_requested,
                } if staged_path.is_file() => Some((
                    version.clone(),
                    staged_path.clone(),
                    release_url.clone(),
                    *auto_install_requested,
                )),
                _ => None,
            };

            perform_check(&mut state, check_requested, &cb);
            if restore_ready_if_same_version(
                &mut state.status,
                prev_staged,
                state.cfg.mode == UPDATE_MODE_AUTO,
            ) {
                state.emit(&cb);
            }

            state.next_check_at = if state.cfg.mode == UPDATE_MODE_OFF {
                None
            } else {
                Some(Instant::now() + Duration::from_secs(state.cfg.interval_minutes * 60))
            };

            if should_auto_stage_after_check(&state.cfg.mode, state.can_self_update, &state.status)
            {
                if let Some(candidate) = state.last_candidate.clone() {
                    perform_stage(&mut state, &candidate, true, &stop_flag, &cb);
                }
            }
            continue;
        }

        let wait_dur = match state.next_check_at {
            Some(t) => t.saturating_duration_since(Instant::now()).max(Duration::from_millis(200)),
            None => Duration::from_secs(3600),
        };
        let (lock, cvar) = &*wake;
        let guard = lock.lock().unwrap();
        let (mut g, _) = cvar
            .wait_timeout_while(guard, wait_dur, |flag| {
                !*flag && !stop_flag.load(Ordering::Acquire)
            })
            .unwrap();
        *g = false;
    }
}

fn restore_ready_if_same_version(
    status: &mut UpdateStatus,
    prev_staged: Option<(String, PathBuf, String, bool)>,
    force_auto: bool,
) -> bool {
    let Some((prev_ver, staged_path, release_url, auto_req)) = prev_staged else {
        return false;
    };
    if !staged_path.is_file() {
        return false;
    }
    let same_version = matches!(
        status,
        UpdateStatus::Available { version, .. } if version == &prev_ver
    );
    if !same_version {
        return false;
    }
    *status = UpdateStatus::ReadyToInstall {
        version: prev_ver,
        staged_path,
        release_url,
        auto_install_requested: auto_req || force_auto,
    };
    true
}

fn should_auto_stage_after_check(mode: &str, can_self_update: bool, status: &UpdateStatus) -> bool {
    mode == UPDATE_MODE_AUTO && can_self_update && matches!(status, UpdateStatus::Available { .. })
}

fn perform_check(
    state: &mut WorkerState,
    force_ignore_etag: bool,
    cb: &Arc<Box<dyn Fn(UpdateSnapshot) + Send + Sync>>,
) {
    state.status = UpdateStatus::Checking;
    state.emit(cb);

    let api_url = match resolve_release_api_url(
        state.cfg.repo_override.as_deref(),
        COMPILED_DEFAULT_UPDATE_REPO,
    ) {
        Ok(u) => u,
        Err(err) => {
            state.status = UpdateStatus::Error {
                message: err,
                release_url: None,
            };
            state.emit(cb);
            return;
        }
    };

    let session = match open_winhttp_session(&state.app_version) {
        Ok(s) => s,
        Err(err) => {
            state.status = UpdateStatus::Error {
                message: err,
                release_url: None,
            };
            state.emit(cb);
            return;
        }
    };

    let etag_to_send = if force_ignore_etag {
        None
    } else {
        state.last_etag.as_deref()
    };

    match http_get_bytes(
        &session,
        &api_url,
        "application/vnd.github+json, application/json",
        etag_to_send,
        MAX_METADATA_RESPONSE_BYTES,
    ) {
        Ok(HttpMemoryResponse::NotModified) => {
            if let Some(candidate) = state.last_candidate.clone() {
                state.status = UpdateStatus::Available {
                    version: candidate.version,
                    release_url: candidate.release_url,
                    exe_url: candidate.exe_url,
                    checksum_url: candidate.checksum_url,
                    exe_size: candidate.exe_size,
                    can_self_update: state.can_self_update,
                };
            } else {
                state.status = UpdateStatus::UpToDate;
            }
            state.emit(cb);
        }
        Ok(HttpMemoryResponse::Ok { body, etag }) => {
            state.last_etag = etag;
            match parse_release_json(&body, &state.app_version) {
                Ok(ReleaseCheckOutcome::UpToDate | ReleaseCheckOutcome::IgnoredPrerelease) => {
                    state.last_candidate = None;
                    state.status = UpdateStatus::UpToDate;
                    state.emit(cb);
                }
                Ok(ReleaseCheckOutcome::UpdateAvailable(candidate)) => {
                    state.last_candidate = Some(candidate.clone());
                    state.status = UpdateStatus::Available {
                        version: candidate.version,
                        release_url: candidate.release_url,
                        exe_url: candidate.exe_url,
                        checksum_url: candidate.checksum_url,
                        exe_size: candidate.exe_size,
                        can_self_update: state.can_self_update,
                    };
                    state.emit(cb);
                }
                Err(err) => {
                    state.status = UpdateStatus::Error {
                        message: err,
                        release_url: None,
                    };
                    state.emit(cb);
                }
            }
        }
        Err(err) => {
            state.status = UpdateStatus::Error {
                message: err,
                release_url: state.last_candidate.as_ref().map(|c| c.release_url.clone()),
            };
            state.emit(cb);
        }
    }
}

fn perform_stage(
    state: &mut WorkerState,
    candidate: &ReleaseCandidate,
    auto_install_requested: bool,
    stop_flag: &AtomicBool,
    cb: &Arc<Box<dyn Fn(UpdateSnapshot) + Send + Sync>>,
) {
    let Ok(current_exe) = std::env::current_exe() else {
        state.status = UpdateStatus::Error {
            message: "Unable to locate current executable path".to_string(),
            release_url: Some(candidate.release_url.clone()),
        };
        state.emit(cb);
        return;
    };

    let staged_path = staged_path_for(&current_exe);

    let session = match open_winhttp_session(&state.app_version) {
        Ok(s) => s,
        Err(err) => {
            state.status = UpdateStatus::Error {
                message: err,
                release_url: Some(candidate.release_url.clone()),
            };
            state.emit(cb);
            return;
        }
    };

    state.status = UpdateStatus::Downloading {
        version: candidate.version.clone(),
        downloaded_bytes: 0,
        total_bytes: (candidate.exe_size > 0).then_some(candidate.exe_size),
    };
    state.emit(cb);

    let checksum_bytes = match http_get_bytes(
        &session,
        &candidate.checksum_url,
        "text/plain, application/octet-stream",
        None,
        256 * 1024,
    ) {
        Ok(HttpMemoryResponse::Ok { body, .. }) => body,
        Ok(HttpMemoryResponse::NotModified) => {
            state.status = UpdateStatus::Error {
                message: "Unexpected 304 for checksum file".to_string(),
                release_url: Some(candidate.release_url.clone()),
            };
            state.emit(cb);
            return;
        }
        Err(err) => {
            state.status = UpdateStatus::Error {
                message: format!("Failed to fetch SHA-256 checksums: {err}"),
                release_url: Some(candidate.release_url.clone()),
            };
            state.emit(cb);
            return;
        }
    };

    let checksum_text = String::from_utf8_lossy(&checksum_bytes);
    let Some(expected_sha256) = parse_sha256_for_asset(&checksum_text, &candidate.exe_name) else {
        state.status = UpdateStatus::Error {
            message: format!("Checksum for '{}' not found in release", candidate.exe_name),
            release_url: Some(candidate.release_url.clone()),
        };
        state.emit(cb);
        return;
    };

    let version_for_progress = candidate.version.clone();
    let mode_for_progress = state.cfg.mode.clone();
    let can_self_for_progress = state.can_self_update;
    let cb_progress = Arc::clone(cb);

    if let Err(err) = http_download_file_verified(
        &session,
        &candidate.exe_url,
        &staged_path,
        &expected_sha256,
        stop_flag,
        |downloaded, total| {
            cb_progress(UpdateSnapshot {
                status: UpdateStatus::Downloading {
                    version: version_for_progress.clone(),
                    downloaded_bytes: downloaded,
                    total_bytes: total,
                },
                mode: mode_for_progress.clone(),
                can_self_update: can_self_for_progress,
            });
        },
    ) {
        let _ = fs::remove_file(&staged_path);
        state.status = UpdateStatus::Error {
            message: err,
            release_url: Some(candidate.release_url.clone()),
        };
        state.emit(cb);
        return;
    }

    state.status = UpdateStatus::Verifying {
        version: candidate.version.clone(),
    };
    state.emit(cb);

    if let Err(err) = verify_staged_binary(&staged_path, &candidate.version) {
        let _ = fs::remove_file(&staged_path);
        state.status = UpdateStatus::Error {
            message: err,
            release_url: Some(candidate.release_url.clone()),
        };
        state.emit(cb);
        return;
    }

    state.status = UpdateStatus::ReadyToInstall {
        version: candidate.version.clone(),
        staged_path,
        release_url: candidate.release_url.clone(),
        auto_install_requested,
    };
    state.emit(cb);
}

pub fn check_once_cli(cfg: &OverlayConfig, current_version: &str) -> UpdateSnapshot {
    let updater_cfg = UpdaterConfig::from(cfg);
    let can_self_update = !cfg!(debug_assertions)
        && std::env::current_exe()
            .map(|p| can_self_update_at(&p))
            .unwrap_or(false);

    let mut state = WorkerState {
        cfg: updater_cfg,
        app_version: current_version.to_string(),
        can_self_update,
        status: UpdateStatus::Idle,
        last_etag: None,
        last_candidate: None,
        next_check_at: None,
    };
    let noop: Arc<Box<dyn Fn(UpdateSnapshot) + Send + Sync>> = Arc::new(Box::new(|_| {}));
    perform_check(&mut state, true, &noop);
    state.snapshot()
}

fn to_wide(s: &str) -> Vec<u16> {
    s.encode_utf16().chain(std::iter::once(0)).collect()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn semver_parsing_and_ordering() {
        let v1 = SemVer::parse("0.19.0").unwrap();
        let v2 = SemVer::parse("v0.20.0+abc123").unwrap();
        let v_pre = SemVer::parse("v0.20.0-rc.1").unwrap();
        let v_pre2 = SemVer::parse("0.20.0-rc.2").unwrap();

        assert!(!v1.is_prerelease());
        assert!(!v2.is_prerelease());
        assert!(v_pre.is_prerelease());
        assert!(v2 > v1);
        assert!(v2 > v_pre);
        assert!(v_pre2 > v_pre);
        assert_eq!(v2.canonical_string(), "0.20.0");
        assert!(SemVer::parse("not-a-version").is_none());
        assert!(SemVer::parse("1.2").is_none());
    }

    #[test]
    fn resolve_release_api_url_handles_github_forgejo_and_rejects_http() {
        assert_eq!(
            resolve_release_api_url(None, "ZarenOFF/CockpitOverlay").unwrap(),
            "https://api.github.com/repos/ZarenOFF/CockpitOverlay/releases/latest"
        );
        assert_eq!(
            resolve_release_api_url(Some("https://github.com/Acme/Tool.git"), "x/y").unwrap(),
            "https://api.github.com/repos/Acme/Tool/releases/latest"
        );
        assert_eq!(
            resolve_release_api_url(Some("https://git.example.com/team/app"), "x/y").unwrap(),
            "https://git.example.com/api/v1/repos/team/app/releases/latest"
        );
        assert_eq!(
            resolve_release_api_url(
                Some("https://git.example.com:8443/api/v1/repos/team/app/releases/latest"),
                "x/y"
            )
            .unwrap(),
            "https://git.example.com:8443/api/v1/repos/team/app/releases/latest"
        );
        assert!(resolve_release_api_url(Some("http://git.example.com/team/app"), "x/y").is_err());
        assert!(resolve_release_api_url(Some("invalid-slug"), "x/y").is_err());
    }

    #[test]
    fn parse_https_url_splits_host_port_and_query() {
        let p = parse_https_url("https://api.github.com/repos/a/b/releases/latest?per_page=1")
            .unwrap();
        assert_eq!(p.host, "api.github.com");
        assert_eq!(p.port, 443);
        assert_eq!(p.path_and_query, "/repos/a/b/releases/latest?per_page=1");

        let p2 = parse_https_url("https://git.local:8443").unwrap();
        assert_eq!(p2.host, "git.local");
        assert_eq!(p2.port, 8443);
        assert_eq!(p2.path_and_query, "/");

        assert!(parse_https_url("http://example.com").is_err());
        assert!(parse_https_url("https://user:pass@example.com").is_err());
    }

    #[test]
    fn parse_release_json_handles_updates_drafts_prereleases_and_missing_checksums() {
        let newer = br#"{
            "tag_name": "v0.21.0",
            "html_url": "https://github.com/ZarenOFF/CockpitOverlay/releases/tag/v0.21.0",
            "draft": false,
            "prerelease": false,
            "assets": [
                {
                    "name": "CockpitOverlay-v0.21.0-win-x64.zip",
                    "browser_download_url": "https://github.com/ZarenOFF/CockpitOverlay/releases/download/v0.21.0/CockpitOverlay-v0.21.0-win-x64.zip",
                    "size": 1200000
                },
                {
                    "name": "CockpitOverlay.exe",
                    "browser_download_url": "https://github.com/ZarenOFF/CockpitOverlay/releases/download/v0.21.0/CockpitOverlay.exe",
                    "size": 2400000
                },
                {
                    "name": "SHA256SUMS.txt",
                    "browser_download_url": "https://github.com/ZarenOFF/CockpitOverlay/releases/download/v0.21.0/SHA256SUMS.txt",
                    "size": 210
                }
            ]
        }"#;

        match parse_release_json(newer, "0.20.0").unwrap() {
            ReleaseCheckOutcome::UpdateAvailable(c) => {
                assert_eq!(c.version, "0.21.0");
                assert_eq!(c.exe_name, "CockpitOverlay.exe");
                assert_eq!(c.exe_size, 2400000);
                assert!(c.checksum_url.ends_with("SHA256SUMS.txt"));
            }
            other => panic!("unexpected outcome: {other:?}"),
        }

        assert_eq!(
            parse_release_json(newer, "0.21.0").unwrap(),
            ReleaseCheckOutcome::UpToDate
        );
        assert_eq!(
            parse_release_json(newer, "0.22.0").unwrap(),
            ReleaseCheckOutcome::UpToDate
        );

        let prerelease = br#"{
            "tag_name": "v0.21.0-rc.1",
            "draft": false,
            "prerelease": true,
            "assets": []
        }"#;
        assert_eq!(
            parse_release_json(prerelease, "0.20.0").unwrap(),
            ReleaseCheckOutcome::IgnoredPrerelease
        );

        let missing_sum = br#"{
            "tag_name": "v0.21.0",
            "assets": [
                {
                    "name": "CockpitOverlay.exe",
                    "browser_download_url": "https://github.com/ZarenOFF/CockpitOverlay/releases/download/v0.21.0/CockpitOverlay.exe",
                    "size": 2400000
                }
            ]
        }"#;
        assert!(parse_release_json(missing_sum, "0.20.0").is_err());
    }

    #[test]
    fn parse_sha256_for_asset_supports_gnu_bsd_and_single_hash_formats() {
        let exe_hash = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";
        let zip_hash = "fedcba9876543210fedcba9876543210fedcba9876543210fedcba9876543210";

        let sums = format!(
            "\u{feff}# release hashes\n{zip_hash} *CockpitOverlay-v0.21.0-win-x64.zip\n{}  ./cockpitoverlay.exe\n",
            exe_hash.to_ascii_uppercase()
        );
        assert_eq!(
            parse_sha256_for_asset(&sums, "CockpitOverlay.exe").as_deref(),
            Some(exe_hash)
        );
        assert_eq!(
            parse_sha256_for_asset(&sums, "CockpitOverlay-v0.21.0-win-x64.zip").as_deref(),
            Some(zip_hash)
        );
        assert_eq!(parse_sha256_for_asset(&sums, "Missing.exe"), None);

        assert_eq!(
            parse_sha256_for_asset(&format!("{exe_hash}\n"), "CockpitOverlay.exe").as_deref(),
            Some(exe_hash)
        );
    }

    #[test]
    fn bcrypt_sha256_matches_nist_vectors_and_multi_chunk_files() {
        assert_eq!(
            sha256_bytes(b"").unwrap(),
            "e3b0c44298fc1c149afbf4c8996fb92427ae41e4649b934ca495991b7852b855"
        );
        assert_eq!(
            sha256_bytes(b"abc").unwrap(),
            "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad"
        );

        let dir = std::env::temp_dir().join(format!("cockpit_sha_test_{}", std::process::id()));
        let _ = fs::remove_dir_all(&dir);
        fs::create_dir_all(&dir).unwrap();
        let file_path = dir.join("big.bin");
        let payload = vec![b'A'; 150_000];
        fs::write(&file_path, &payload).unwrap();

        assert_eq!(sha256_file(&file_path).unwrap(), sha256_bytes(&payload).unwrap());
        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn dev_build_dir_detection_blocks_target_and_bin_folders() {
        assert!(is_dev_build_dir(Path::new(r"D:\repo\rust-host\target\debug")));
        assert!(is_dev_build_dir(Path::new(r"D:\repo\rust-host\target\release")));
        assert!(is_dev_build_dir(Path::new(r"D:\repo\bin\Debug\net9.0-windows\win-x64")));
        assert!(!is_dev_build_dir(Path::new(r"C:\Tools\CockpitOverlay")));
    }

    #[test]
    fn apply_update_rolls_back_when_launch_fails_and_cleanup_removes_temp_files() {
        let dir = std::env::temp_dir().join(format!("cockpit_swap_test_{}", std::process::id()));
        let _ = fs::remove_dir_all(&dir);
        fs::create_dir_all(&dir).unwrap();

        let cur = dir.join("CockpitOverlay.exe");
        let staged = staged_path_for(&cur);
        let old = backup_path_for(&cur);
        let probe = dir.join(".cockpit-update-probe.999");

        fs::write(&cur, b"original-exe-bytes").unwrap();
        fs::write(&staged, b"invalid-pe-payload").unwrap();

        // Invalid PE causes Command::spawn to fail and triggers atomic rollback.
        let res = apply_staged_update_and_relaunch(&cur, &staged, &[]);
        assert!(res.is_err());
        assert_eq!(fs::read(&cur).unwrap(), b"original-exe-bytes");
        assert_eq!(fs::read(&staged).unwrap(), b"invalid-pe-payload");
        assert!(!old.exists());

        fs::write(&old, b"old-bytes").unwrap();
        fs::write(&probe, b"ok").unwrap();
        cleanup_stale_update_files(&cur);
        assert!(!old.exists());
        assert!(!staged.exists());
        assert!(!probe.exists());

        let _ = fs::remove_dir_all(&dir);
    }

    #[test]
    fn preserves_staged_update_and_skips_auto_stage_on_error() {
        let dir = std::env::temp_dir().join(format!("cockpit_stage_keep_{}", std::process::id()));
        let _ = fs::remove_dir_all(&dir);
        fs::create_dir_all(&dir).unwrap();
        let staged = dir.join("CockpitOverlay.exe.new");
        fs::write(&staged, b"staged-binary").unwrap();

        let mut status = UpdateStatus::Available {
            version: "0.21.0".to_string(),
            release_url: "https://github.com/ZarenOFF/CockpitOverlay/releases/tag/v0.21.0"
                .to_string(),
            exe_url: "https://example.com/CockpitOverlay.exe".to_string(),
            checksum_url: "https://example.com/SHA256SUMS.txt".to_string(),
            exe_size: 100_000,
            can_self_update: true,
        };
        assert!(should_auto_stage_after_check(
            UPDATE_MODE_AUTO,
            true,
            &status
        ));

        let restored = restore_ready_if_same_version(
            &mut status,
            Some((
                "0.21.0".to_string(),
                staged.clone(),
                "https://github.com/ZarenOFF/CockpitOverlay/releases/tag/v0.21.0".to_string(),
                false,
            )),
            true,
        );
        assert!(restored);
        assert!(matches!(
            status,
            UpdateStatus::ReadyToInstall {
                auto_install_requested: true,
                ..
            }
        ));
        assert!(!should_auto_stage_after_check(
            UPDATE_MODE_AUTO,
            true,
            &status
        ));

        let err_status = UpdateStatus::Error {
            message: "network error".to_string(),
            release_url: None,
        };
        assert!(!should_auto_stage_after_check(
            UPDATE_MODE_AUTO,
            true,
            &err_status
        ));

        let _ = fs::remove_dir_all(&dir);
    }
}
