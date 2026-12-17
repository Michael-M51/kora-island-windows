//! Where Kora Voice keeps its settings, history, recordings and logs:
//! `%LOCALAPPDATA%\Kora\Voice`, beside Kora Island's own `Kora\Island`.
//! Downloaded models stay in the shared Hugging Face cache (see `ModelManager`).

use std::path::{Path, PathBuf};
use std::sync::OnceLock;
use tauri::AppHandle;

static DATA_DIR: OnceLock<PathBuf> = OnceLock::new();

/// Creates the data folder and brings over older data. Call once, first thing.
/// `import_from` is the older install Kora used, when Kora knows it.
pub fn init(import_from: Option<&Path>) {
    let dir = data_dir();
    if let Err(error) = std::fs::create_dir_all(dir) {
        eprintln!("Kora Voice could not create {}: {error}", dir.display());
    }
    crate::migrate::run(dir, import_from);
}

pub fn data_dir() -> &'static PathBuf {
    DATA_DIR.get_or_init(resolve)
}

fn resolve() -> PathBuf {
    match std::env::var_os("LOCALAPPDATA") {
        Some(base) if !base.is_empty() => PathBuf::from(base).join("Kora").join("Voice"),
        // Not Windows, or a stripped-down environment: keep the data beside the program.
        _ => std::env::current_exe()
            .ok()
            .and_then(|exe| exe.parent().map(|dir| dir.join("Data")))
            .unwrap_or_else(|| PathBuf::from("Data")),
    }
}

pub fn app_data_dir(_app: &AppHandle) -> Result<PathBuf, tauri::Error> {
    Ok(data_dir().clone())
}

pub fn app_log_dir(_app: &AppHandle) -> Result<PathBuf, tauri::Error> {
    Ok(data_dir().join("logs"))
}

/// A path inside the data folder.
pub fn resolve_app_data(_app: &AppHandle, relative: &str) -> Result<PathBuf, tauri::Error> {
    Ok(data_dir().join(relative))
}

/// Absolute path for `tauri-plugin-store`, so the store lives in the data folder
/// rather than the identifier-named folder the plugin would pick.
pub fn store_path(relative: &str) -> PathBuf {
    data_dir().join(relative)
}
