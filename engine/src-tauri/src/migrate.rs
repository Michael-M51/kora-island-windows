//! One-time copy of voice data from the folder earlier builds of this engine
//! used, before it was part of Kora Island, into Kora Voice's own data folder.
//!
//! The source is the older install Kora itself used: a portable install's data
//! folder when Kora names one (`--import-from`), otherwise the identifier-named
//! folder under `%APPDATA%`. It is only read, never changed, so going back to an
//! older build still works. Recordings get Kora Voice's `voice-` file names, and
//! the copied history database is updated to match. Models are hard-linked where
//! possible, so a large model costs no extra space: a portable install's private
//! Hugging Face cache goes into the shared cache this engine now uses.

use rusqlite::Connection;
use std::path::{Path, PathBuf};
use std::sync::OnceLock;

/// The identifier-named folder under `%APPDATA%` that older builds used.
const LEGACY_FOLDER: &str = "com.pais.handy";
/// The recording file prefix older builds used.
const LEGACY_RECORDING_PREFIX: &str = "handy-";
const RECORDING_PREFIX: &str = "voice-";
const SETTINGS: &str = "settings_store.json";
/// The stored name older builds used for the default shortcut engine.
const LEGACY_KEYBOARD: &str = "handy_keys";
const KEYBOARD: &str = "kora_keys";
const HISTORY: &str = "history.db";

static FAILURE: OnceLock<String> = OnceLock::new();

/// Why the last migration failed, for Kora to show. None when it succeeded or wasn't needed.
pub fn failure() -> Option<&'static str> {
    FAILURE.get().map(String::as_str)
}

/// Runs before logging starts, so it reports on stderr and through [`failure`].
pub fn run(dest: &Path, import_from: Option<&Path>) {
    // Kora names the install it used; only an absolute folder with a settings store counts.
    let named = import_from.filter(|dir| dir.is_absolute() && dir.join(SETTINGS).is_file());
    let Some(legacy) = named.map(Path::to_path_buf).or_else(legacy_dir) else {
        return;
    };
    let shared_hub = hf_hub::Cache::from_env().path().clone();
    match migrate(&legacy, dest, &shared_hub) {
        Ok(true) => eprintln!(
            "Kora Voice: brought over settings and history from {}",
            legacy.display()
        ),
        Ok(false) => {}
        Err(error) => {
            eprintln!("Kora Voice: could not bring over older data: {error}");
            let _ = FAILURE.set(error);
        }
    }
}

fn legacy_dir() -> Option<PathBuf> {
    std::env::var_os("APPDATA").map(|base| PathBuf::from(base).join(LEGACY_FOLDER))
}

/// Copies everything, the settings store last: a migration that stops part way
/// has no settings store yet and is simply tried again next time.
/// Returns whether anything was brought over.
pub(crate) fn migrate(legacy: &Path, dest: &Path, shared_hub: &Path) -> Result<bool, String> {
    if dest.join(SETTINGS).exists() || !legacy.join(SETTINGS).is_file() {
        return Ok(false);
    }
    std::fs::create_dir_all(dest).map_err(|e| format!("create {}: {e}", dest.display()))?;

    copy_recordings(&legacy.join("recordings"), &dest.join("recordings"))?;
    if legacy.join(HISTORY).is_file() {
        copy_history(&legacy.join(HISTORY), &dest.join(HISTORY))?;
    }
    link_tree(&legacy.join("models"), &dest.join("models"))?;
    // A portable install kept its Hugging Face downloads to itself.
    link_tree(&legacy.join("huggingface").join("hub"), shared_hub)?;
    // Custom feedback sounds sit at the top of the folder.
    for name in ["custom_start.wav", "custom_stop.wav"] {
        if legacy.join(name).is_file() {
            copy(&legacy.join(name), &dest.join(name))?;
        }
    }
    copy_settings(&legacy.join(SETTINGS), &dest.join(SETTINGS))?;
    Ok(true)
}

/// The settings store, with the shortcut engine under its Kora Voice name.
fn copy_settings(from: &Path, to: &Path) -> Result<(), String> {
    let text = std::fs::read_to_string(from).map_err(|e| format!("read settings: {e}"))?;
    let Ok(mut store) = serde_json::from_str::<serde_json::Value>(&text) else {
        // Unreadable here means unreadable for the store too; copy it as is and let it recover.
        return copy(from, to);
    };
    if let Some(keyboard) = store.pointer_mut("/settings/keyboard_implementation") {
        if keyboard == LEGACY_KEYBOARD {
            *keyboard = serde_json::Value::String(KEYBOARD.to_string());
        }
    }
    let text = serde_json::to_string_pretty(&store).map_err(|e| format!("write settings: {e}"))?;
    std::fs::write(to, text).map_err(|e| format!("write settings: {e}"))
}

fn renamed(file_name: &str) -> String {
    match file_name.strip_prefix(LEGACY_RECORDING_PREFIX) {
        Some(rest) => format!("{RECORDING_PREFIX}{rest}"),
        None => file_name.to_string(),
    }
}

fn copy_recordings(from: &Path, to: &Path) -> Result<(), String> {
    let Ok(entries) = std::fs::read_dir(from) else {
        return Ok(());
    };
    std::fs::create_dir_all(to).map_err(|e| format!("create {}: {e}", to.display()))?;
    for entry in entries.flatten() {
        let path = entry.path();
        if !path.is_file() {
            continue;
        }
        let name = entry.file_name().to_string_lossy().into_owned();
        copy(&path, &to.join(renamed(&name)))?;
    }
    Ok(())
}

/// `VACUUM INTO` writes a consistent copy even while the source has an
/// unmerged write-ahead log, then the copy's file names follow the recordings.
fn copy_history(from: &Path, to: &Path) -> Result<(), String> {
    let source = Connection::open_with_flags(from, rusqlite::OpenFlags::SQLITE_OPEN_READ_ONLY)
        .map_err(|e| format!("open history: {e}"))?;
    let _ = std::fs::remove_file(to);
    source
        .execute("VACUUM INTO ?1", [to.to_string_lossy().as_ref()])
        .map_err(|e| format!("copy history: {e}"))?;
    drop(source);
    let copy = Connection::open(to).map_err(|e| format!("open copied history: {e}"))?;
    copy.execute(
        "UPDATE transcription_history
         SET file_name = ?1 || substr(file_name, ?2)
         WHERE substr(file_name, 1, ?3) = ?4",
        rusqlite::params![
            RECORDING_PREFIX,
            LEGACY_RECORDING_PREFIX.len() as i64 + 1,
            LEGACY_RECORDING_PREFIX.len() as i64,
            LEGACY_RECORDING_PREFIX
        ],
    )
    .map_err(|e| format!("rename recordings in history: {e}"))?;
    Ok(())
}

/// Hard links when both folders are on one drive; a copy otherwise.
fn link_tree(from: &Path, to: &Path) -> Result<(), String> {
    let Ok(entries) = std::fs::read_dir(from) else {
        return Ok(());
    };
    std::fs::create_dir_all(to).map_err(|e| format!("create {}: {e}", to.display()))?;
    for entry in entries.flatten() {
        let (source, target) = (entry.path(), to.join(entry.file_name()));
        if source.is_dir() {
            link_tree(&source, &target)?;
        } else if !target.exists() && std::fs::hard_link(&source, &target).is_err() {
            copy(&source, &target)?;
        }
    }
    Ok(())
}

fn copy(from: &Path, to: &Path) -> Result<(), String> {
    std::fs::copy(from, to)
        .map(|_| ())
        .map_err(|e| format!("copy {}: {e}", from.display()))
}

#[cfg(test)]
mod tests {
    use super::*;
    use tempfile::TempDir;

    fn legacy_with_history(root: &Path) -> PathBuf {
        let legacy = root.join("legacy");
        std::fs::create_dir_all(legacy.join("recordings")).unwrap();
        std::fs::create_dir_all(legacy.join("models").join("nested")).unwrap();
        std::fs::write(
            legacy.join(SETTINGS),
            r#"{"settings":{"push_to_talk":true}}"#,
        )
        .unwrap();
        std::fs::write(legacy.join("recordings").join("handy-100.wav"), b"RIFF-a").unwrap();
        std::fs::write(legacy.join("recordings").join("other.wav"), b"RIFF-b").unwrap();
        std::fs::write(legacy.join("models").join("nested").join("m.bin"), b"model").unwrap();
        std::fs::write(legacy.join("custom_start.wav"), b"start").unwrap();
        let db = Connection::open(legacy.join(HISTORY)).unwrap();
        db.execute_batch(
            "CREATE TABLE transcription_history (id INTEGER PRIMARY KEY, file_name TEXT NOT NULL);
             INSERT INTO transcription_history (file_name) VALUES ('handy-100.wav'), ('other.wav');",
        )
        .unwrap();
        legacy
    }

    fn hub(root: &Path) -> PathBuf {
        root.join("shared").join("hub")
    }

    fn history_names(db: &Path) -> Vec<String> {
        let conn = Connection::open(db).unwrap();
        let mut statement = conn
            .prepare("SELECT file_name FROM transcription_history ORDER BY id")
            .unwrap();
        let names = statement
            .query_map([], |row| row.get(0))
            .unwrap()
            .map(Result::unwrap)
            .collect();
        names
    }

    #[test]
    fn copies_settings_history_recordings_models_and_sounds() {
        let root = TempDir::new().unwrap();
        let legacy = legacy_with_history(root.path());
        let dest = root.path().join("Kora").join("Voice");

        assert_eq!(migrate(&legacy, &dest, &hub(root.path())), Ok(true));

        assert!(std::fs::read_to_string(dest.join(SETTINGS))
            .unwrap()
            .contains("push_to_talk"));
        assert_eq!(
            std::fs::read(dest.join("recordings").join("voice-100.wav")).unwrap(),
            b"RIFF-a"
        );
        assert!(dest.join("recordings").join("other.wav").exists());
        assert!(!dest.join("recordings").join("handy-100.wav").exists());
        assert_eq!(
            history_names(&dest.join(HISTORY)),
            ["voice-100.wav", "other.wav"]
        );
        assert_eq!(
            std::fs::read(dest.join("models").join("nested").join("m.bin")).unwrap(),
            b"model"
        );
        assert!(dest.join("custom_start.wav").exists());
    }

    #[test]
    fn leaves_the_old_folder_untouched() {
        let root = TempDir::new().unwrap();
        let legacy = legacy_with_history(root.path());
        migrate(&legacy, &root.path().join("dest"), &hub(root.path())).unwrap();

        assert!(legacy.join("recordings").join("handy-100.wav").exists());
        assert_eq!(
            history_names(&legacy.join(HISTORY)),
            ["handy-100.wav", "other.wav"]
        );
    }

    #[test]
    fn runs_only_once() {
        let root = TempDir::new().unwrap();
        let legacy = legacy_with_history(root.path());
        let dest = root.path().join("dest");
        assert_eq!(migrate(&legacy, &dest, &hub(root.path())), Ok(true));
        std::fs::write(dest.join(SETTINGS), "{}").unwrap();

        assert_eq!(migrate(&legacy, &dest, &hub(root.path())), Ok(false));
        assert_eq!(std::fs::read_to_string(dest.join(SETTINGS)).unwrap(), "{}");
    }

    #[test]
    fn does_nothing_without_older_data() {
        let root = TempDir::new().unwrap();
        let dest = root.path().join("dest");
        assert_eq!(
            migrate(&root.path().join("missing"), &dest, &hub(root.path())),
            Ok(false)
        );
        assert!(!dest.exists());
    }

    #[test]
    fn does_not_overwrite_an_existing_setup() {
        let root = TempDir::new().unwrap();
        let legacy = legacy_with_history(root.path());
        let dest = root.path().join("dest");
        std::fs::create_dir_all(&dest).unwrap();
        std::fs::write(dest.join(SETTINGS), "mine").unwrap();

        assert_eq!(migrate(&legacy, &dest, &hub(root.path())), Ok(false));
        assert_eq!(
            std::fs::read_to_string(dest.join(SETTINGS)).unwrap(),
            "mine"
        );
        assert!(!dest.join(HISTORY).exists());
    }

    #[test]
    fn the_shortcut_engine_gets_its_new_name() {
        let root = TempDir::new().unwrap();
        let legacy = legacy_with_history(root.path());
        std::fs::write(
            legacy.join(SETTINGS),
            r#"{"settings":{"keyboard_implementation":"handy_keys","push_to_talk":true}}"#,
        )
        .unwrap();
        let dest = root.path().join("dest");
        migrate(&legacy, &dest, &hub(root.path())).unwrap();

        let store: serde_json::Value =
            serde_json::from_str(&std::fs::read_to_string(dest.join(SETTINGS)).unwrap()).unwrap();
        assert_eq!(store["settings"]["keyboard_implementation"], "kora_keys");
        assert_eq!(store["settings"]["push_to_talk"], true);
    }

    #[test]
    fn unreadable_settings_are_copied_as_they_are() {
        let root = TempDir::new().unwrap();
        let legacy = legacy_with_history(root.path());
        std::fs::write(legacy.join(SETTINGS), "{broken").unwrap();
        let dest = root.path().join("dest");
        migrate(&legacy, &dest, &hub(root.path())).unwrap();
        assert_eq!(
            std::fs::read_to_string(dest.join(SETTINGS)).unwrap(),
            "{broken"
        );
    }

    #[test]
    fn a_portable_model_cache_joins_the_shared_one() {
        let root = TempDir::new().unwrap();
        let legacy = legacy_with_history(root.path());
        let repo = legacy
            .join("huggingface")
            .join("hub")
            .join("models--org--model");
        std::fs::create_dir_all(repo.join("blobs")).unwrap();
        std::fs::write(repo.join("blobs").join("abc"), b"weights").unwrap();
        // Something the shared cache already has is kept as it is.
        let shared = hub(root.path());
        std::fs::create_dir_all(shared.join("models--org--model").join("blobs")).unwrap();
        std::fs::write(
            shared.join("models--org--model").join("blobs").join("keep"),
            b"theirs",
        )
        .unwrap();

        migrate(&legacy, &root.path().join("dest"), &shared).unwrap();

        assert_eq!(
            std::fs::read(shared.join("models--org--model").join("blobs").join("abc")).unwrap(),
            b"weights"
        );
        assert_eq!(
            std::fs::read(shared.join("models--org--model").join("blobs").join("keep")).unwrap(),
            b"theirs"
        );
        assert!(repo.join("blobs").join("abc").exists());
    }

    #[test]
    fn a_named_install_wins_over_the_default_folder() {
        let root = TempDir::new().unwrap();
        let named = legacy_with_history(root.path());
        std::fs::write(
            named.join(SETTINGS),
            r#"{"settings":{"push_to_talk":false}}"#,
        )
        .unwrap();
        let dest = root.path().join("dest");
        run(&dest, Some(&named));
        assert!(std::fs::read_to_string(dest.join(SETTINGS))
            .unwrap()
            .contains("false"));
    }

    #[test]
    fn recording_names_keep_everything_after_the_prefix() {
        assert_eq!(
            renamed("handy-1790000000-42-7.wav"),
            "voice-1790000000-42-7.wav"
        );
        assert_eq!(renamed("meeting.wav"), "meeting.wav");
    }
}
