use std::fs;
use std::io::Read;
use std::path::{Path, PathBuf};

fn fnv1a_64_hex(path: &Path) -> String {
    let mut hash: u64 = 0xcbf2_9ce4_8422_2325;
    if let Ok(mut f) = fs::File::open(path) {
        let mut buf = [0u8; 65536];
        while let Ok(n) = f.read(&mut buf) {
            if n == 0 {
                break;
            }
            for &b in &buf[..n] {
                hash ^= b as u64;
                hash = hash.wrapping_mul(0x0100_0000_01b3);
            }
        }
    }
    format!("{hash:016x}")
}

fn main() {
    let props = Path::new("../Directory.Build.props");
    println!("cargo:rerun-if-changed=../Directory.Build.props");
    let mut version = "0.8.0".to_string();
    if let Ok(content) = fs::read_to_string(props) {
        if let Some(start) = content.find("<VersionPrefix>") {
            let rest = &content[start + "<VersionPrefix>".len()..];
            if let Some(end) = rest.find("</VersionPrefix>") {
                let v = rest[..end].trim();
                if !v.is_empty() {
                    version = v.split('+').next().unwrap_or(v).trim().to_string();
                }
            }
        }
    }
    println!("cargo:rustc-env=COCKPIT_APP_VERSION={version}");

    println!("cargo:rerun-if-env-changed=COCKPIT_UPDATE_REPO");
    let update_repo = std::env::var("COCKPIT_UPDATE_REPO")
        .ok()
        .map(|s| s.trim().to_string())
        .filter(|s| !s.is_empty())
        .unwrap_or_else(|| "ZarenOFF/CockpitOverlay".to_string());
    println!("cargo:rustc-env=COCKPIT_UPDATE_REPO={update_repo}");

    println!("cargo:rerun-if-changed=../Assets/app.ico");
    if std::env::var("CARGO_CFG_TARGET_OS").as_deref() == Ok("windows") {
        let mut res = winresource::WindowsResource::new();
        res.set_icon("../Assets/app.ico");
        res.set("ProductName", "CockpitOverlay");
        res.set("FileDescription", "CockpitOverlay");
        res.set("FileVersion", &version);
        res.set("ProductVersion", &version);
        res.compile().expect("failed to compile Windows resources");
    }

    println!("cargo:rerun-if-env-changed=COCKPIT_EMBED_UI_EXE");
    let out_dir = PathBuf::from(std::env::var_os("OUT_DIR").expect("OUT_DIR missing"));
    let embedded_dst = out_dir.join("embedded_ui.bin");

    let mut ui_hash = "none".to_string();
    let mut embedded = false;
    if let Ok(raw_path) = std::env::var("COCKPIT_EMBED_UI_EXE") {
        let trimmed = raw_path.trim();
        if !trimmed.is_empty() {
            let src = Path::new(trimmed);
            if src.is_file() {
                println!("cargo:rerun-if-changed={trimmed}");
                fs::copy(src, &embedded_dst).expect("failed to copy COCKPIT_EMBED_UI_EXE");
                ui_hash = fnv1a_64_hex(src);
                embedded = true;
            }
        }
    }

    if !embedded {
        fs::write(&embedded_dst, b"").expect("failed to write empty embedded_ui.bin");
    }
    println!("cargo:rustc-env=COCKPIT_EMBED_UI_HASH={ui_hash}");
}
