use anyhow::{anyhow, Result};
use chrono::{DateTime, Local, Utc};
use log::{debug, error, info, warn};
use rusqlite::{params, Connection, OptionalExtension};
use rusqlite_migration::{Migrations, M};
use serde::{Deserialize, Serialize};
use specta::Type;
use std::collections::HashSet;
use std::fs;
use std::path::{Component, Path, PathBuf};
use std::time::{Duration, UNIX_EPOCH};
use tauri::AppHandle;
use tauri_specta::Event;

pub(crate) fn recording_discard_marker_path(path: &Path) -> PathBuf {
    let mut marker_name = path.file_name().unwrap_or_default().to_os_string();
    marker_name.push(".discard");
    path.with_file_name(marker_name)
}

/// Database migrations for transcription history.
/// Each migration is applied in order. The library tracks which migrations
/// have been applied using SQLite's user_version pragma.
///
/// Note: For users upgrading from tauri-plugin-sql, migrate_from_tauri_plugin_sql()
/// converts the old _sqlx_migrations table tracking to the user_version pragma,
/// ensuring migrations don't re-run on existing databases.
static MIGRATIONS: &[M] = &[
    M::up(
        "CREATE TABLE IF NOT EXISTS transcription_history (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            file_name TEXT NOT NULL,
            timestamp INTEGER NOT NULL,
            saved BOOLEAN NOT NULL DEFAULT 0,
            title TEXT NOT NULL,
            transcription_text TEXT NOT NULL
        );",
    ),
    M::up("ALTER TABLE transcription_history ADD COLUMN post_processed_text TEXT;"),
    M::up("ALTER TABLE transcription_history ADD COLUMN post_process_prompt TEXT;"),
    M::up("ALTER TABLE transcription_history ADD COLUMN post_process_requested BOOLEAN NOT NULL DEFAULT 0;"),
    M::up(
        "CREATE TABLE productivity_events (
            id INTEGER PRIMARY KEY AUTOINCREMENT,
            recording_started_at_us INTEGER NOT NULL CHECK (recording_started_at_us >= 0),
            recording_process_id INTEGER NOT NULL
                CHECK (recording_process_id BETWEEN 0 AND 4294967295),
            recording_sequence INTEGER NOT NULL CHECK (recording_sequence >= 0),
            pasted_at_ms INTEGER NOT NULL CHECK (pasted_at_ms >= 0),
            utc_offset_minutes INTEGER NOT NULL
                CHECK (utc_offset_minutes BETWEEN -1440 AND 1440),
            word_count INTEGER NOT NULL CHECK (word_count > 0),
            character_count INTEGER NOT NULL CHECK (character_count > 0),
            recording_ms INTEGER NOT NULL CHECK (recording_ms >= 0),
            processing_ms INTEGER NOT NULL CHECK (processing_ms >= 0),
            estimated_time_saved_ms INTEGER NOT NULL
                CHECK (estimated_time_saved_ms >= 0),
            post_processing_applied INTEGER NOT NULL
                CHECK (post_processing_applied IN (0, 1)),
            UNIQUE (
                recording_started_at_us,
                recording_process_id,
                recording_sequence
            )
        );
        CREATE INDEX productivity_events_by_pasted_at
            ON productivity_events (pasted_at_ms);",
    ),
];

const BASELINE_MS_PER_WORD: u128 = 600;

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub(crate) struct RecordingAttemptId {
    started_at_us: i64,
    process_id: u32,
    sequence: u64,
}

impl RecordingAttemptId {
    pub(crate) fn new(started_at_us: i64, process_id: u32, sequence: u64) -> Self {
        Self {
            started_at_us,
            process_id,
            sequence,
        }
    }

    pub(crate) fn wav_file_name(self) -> String {
        format!(
            "voice-{}-{}-{}.wav",
            self.started_at_us, self.process_id, self.sequence
        )
    }
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
pub(crate) struct ProductivityMeasurement {
    word_count: usize,
    character_count: usize,
    recording_ms: u128,
    post_processing_applied: bool,
}

impl ProductivityMeasurement {
    pub(crate) fn from_output(final_text: &str, recording_elapsed: Duration) -> Option<Self> {
        let word_count = final_text.split_whitespace().count();
        if word_count == 0 {
            return None;
        }

        Some(Self {
            word_count,
            character_count: final_text.chars().count(),
            recording_ms: recording_elapsed.as_millis(),
            post_processing_applied: false,
        })
    }
}

pub(crate) struct SuccessfulPaste {
    attempt: RecordingAttemptId,
    measurement: ProductivityMeasurement,
    processing_elapsed: Duration,
    pasted_at_ms: i64,
    utc_offset_minutes: i32,
}

impl SuccessfulPaste {
    pub(crate) fn at_current_time(
        attempt: RecordingAttemptId,
        measurement: ProductivityMeasurement,
        processing_elapsed: Duration,
    ) -> Self {
        let pasted_at = Local::now();
        Self {
            attempt,
            measurement,
            processing_elapsed,
            pasted_at_ms: pasted_at.timestamp_millis(),
            utc_offset_minutes: pasted_at.offset().local_minus_utc() / 60,
        }
    }
}

#[derive(
    Clone, Debug, Default, Deserialize, Eq, PartialEq, Serialize, Type, tauri_specta::Event,
)]
pub struct ProductivitySummary {
    pub words_typed: i64,
    pub estimated_time_saved_ms: i64,
    pub successful_dictations: i64,
}

#[derive(Clone, Copy, Debug, Eq, PartialEq)]
struct ProductivityEvent {
    recording_started_at_us: i64,
    recording_process_id: i64,
    recording_sequence: i64,
    pasted_at_ms: i64,
    utc_offset_minutes: i32,
    word_count: i64,
    character_count: i64,
    recording_ms: i64,
    processing_ms: i64,
    estimated_time_saved_ms: i64,
    post_processing_applied: bool,
}

impl ProductivityEvent {
    fn from_success(input: SuccessfulPaste) -> Result<Self> {
        let recording_sequence = i64::try_from(input.attempt.sequence)
            .map_err(|_| anyhow!("recording sequence is too large to persist"))?;
        let word_count = i64::try_from(input.measurement.word_count)
            .map_err(|_| anyhow!("word count is too large to persist"))?;
        let character_count = i64::try_from(input.measurement.character_count)
            .map_err(|_| anyhow!("character count is too large to persist"))?;
        let recording_ms = i64::try_from(input.measurement.recording_ms)
            .map_err(|_| anyhow!("recording duration is too large to persist"))?;
        let processing_ms = i64::try_from(input.processing_elapsed.as_millis())
            .map_err(|_| anyhow!("processing duration is too large to persist"))?;
        let baseline_ms = u128::try_from(input.measurement.word_count)
            .map_err(|_| anyhow!("word count is too large to calculate"))?
            .checked_mul(BASELINE_MS_PER_WORD)
            .ok_or_else(|| anyhow!("typing baseline is too large to calculate"))?;
        let elapsed_ms = input
            .measurement
            .recording_ms
            .checked_add(input.processing_elapsed.as_millis())
            .ok_or_else(|| anyhow!("elapsed duration is too large to calculate"))?;
        let estimated_time_saved_ms = i64::try_from(baseline_ms.saturating_sub(elapsed_ms))
            .map_err(|_| anyhow!("estimated time saved is too large to persist"))?;

        if input.attempt.started_at_us < 0 || input.pasted_at_ms < 0 {
            return Err(anyhow!("productivity timestamps must be non-negative"));
        }
        if !(-1440..=1440).contains(&input.utc_offset_minutes) {
            return Err(anyhow!("productivity UTC offset is out of range"));
        }

        Ok(Self {
            recording_started_at_us: input.attempt.started_at_us,
            recording_process_id: i64::from(input.attempt.process_id),
            recording_sequence,
            pasted_at_ms: input.pasted_at_ms,
            utc_offset_minutes: input.utc_offset_minutes,
            word_count,
            character_count,
            recording_ms,
            processing_ms,
            estimated_time_saved_ms,
            post_processing_applied: input.measurement.post_processing_applied,
        })
    }
}

#[derive(Clone, Debug, Eq, PartialEq)]
enum ProductivityInsertResult {
    Recorded(ProductivitySummary),
    AlreadyRecorded,
}

#[derive(Clone, Debug, Serialize, Deserialize, Type)]
pub struct PaginatedHistory {
    pub entries: Vec<HistoryEntry>,
    pub has_more: bool,
}

#[derive(Clone, Debug, Serialize, Deserialize, Type, tauri_specta::Event)]
#[serde(tag = "action")]
pub enum HistoryUpdatePayload {
    #[serde(rename = "added")]
    Added { entry: HistoryEntry },
    #[serde(rename = "updated")]
    Updated { entry: HistoryEntry },
    #[serde(rename = "deleted")]
    Deleted { id: i64 },
    #[serde(rename = "toggled")]
    Toggled { id: i64, saved: bool },
}

#[derive(Clone, Debug, Serialize, Deserialize, Type)]
pub struct HistoryEntry {
    pub id: i64,
    pub file_name: String,
    pub timestamp: i64,
    pub saved: bool,
    pub title: String,
    pub transcription_text: String,
    pub post_processed_text: Option<String>,
    pub post_process_prompt: Option<String>,
    pub post_process_requested: bool,
}

pub struct HistoryManager {
    app_handle: AppHandle,
    recordings_dir: PathBuf,
    db_path: PathBuf,
}

impl HistoryManager {
    pub fn new(app_handle: &AppHandle) -> Result<Self> {
        // Create recordings directory in app data dir
        let app_data_dir = crate::paths::app_data_dir(app_handle)?;
        let recordings_dir = app_data_dir.join("recordings");
        let db_path = app_data_dir.join("history.db");

        // Ensure recordings directory exists
        if !recordings_dir.exists() {
            fs::create_dir_all(&recordings_dir)?;
            debug!("Created recordings directory: {:?}", recordings_dir);
        }

        let manager = Self {
            app_handle: app_handle.clone(),
            recordings_dir,
            db_path,
        };

        // Initialize database and run migrations synchronously
        manager.init_database()?;

        // Recover recording files that survived a prior crash or database
        // inconsistency. Recovered rows are saved so retention cleanup cannot
        // silently remove audio the user has not reviewed yet.
        match manager.reconcile_orphaned_recordings() {
            Ok(0) => {}
            Ok(count) => info!("Recovered {} orphaned recording(s) into history", count),
            Err(error) => error!(
                "Failed to reconcile orphaned recordings; no files were changed: {}",
                error
            ),
        }

        // Retention preferences are deliberately non-destructive at the moment
        // a dropdown changes. Enforce them at this predictable lifecycle point
        // (and after each successful save) so an idle user is not retained
        // forever while still avoiding surprise deletion during settings edits.
        if let Err(error) = manager.cleanup_old_entries() {
            error!("Failed to apply recording retention at startup: {error}");
        }

        Ok(manager)
    }

    fn init_database(&self) -> Result<()> {
        info!("Initializing database at {:?}", self.db_path);

        let mut conn = Connection::open(&self.db_path)?;

        // Handle migration from tauri-plugin-sql to rusqlite_migration
        // tauri-plugin-sql used _sqlx_migrations table, rusqlite_migration uses user_version pragma
        self.migrate_from_tauri_plugin_sql(&conn)?;

        // Create migrations object and run to latest version
        let migrations = Migrations::new(MIGRATIONS.to_vec());

        // Validate migrations in debug builds
        #[cfg(debug_assertions)]
        migrations.validate().expect("Invalid migrations");

        // Get current version before migration
        let version_before: i32 =
            conn.pragma_query_value(None, "user_version", |row| row.get(0))?;
        debug!("Database version before migration: {}", version_before);

        // Apply any pending migrations
        migrations.to_latest(&mut conn)?;

        // Get version after migration
        let version_after: i32 = conn.pragma_query_value(None, "user_version", |row| row.get(0))?;

        if version_after > version_before {
            info!(
                "Database migrated from version {} to {}",
                version_before, version_after
            );
        } else {
            debug!("Database already at latest version {}", version_after);
        }

        Ok(())
    }

    /// Migrate from tauri-plugin-sql's migration tracking to rusqlite_migration's.
    /// tauri-plugin-sql used a _sqlx_migrations table, while rusqlite_migration uses
    /// SQLite's user_version pragma. This function checks if the old system was in use
    /// and sets the user_version accordingly so migrations don't re-run.
    fn migrate_from_tauri_plugin_sql(&self, conn: &Connection) -> Result<()> {
        // Check if the old _sqlx_migrations table exists
        let has_sqlx_migrations: bool = conn
            .query_row(
                "SELECT COUNT(*) > 0 FROM sqlite_master WHERE type='table' AND name='_sqlx_migrations'",
                [],
                |row| row.get(0),
            )
            .unwrap_or(false);

        if !has_sqlx_migrations {
            return Ok(());
        }

        // Check current user_version
        let current_version: i32 =
            conn.pragma_query_value(None, "user_version", |row| row.get(0))?;

        if current_version > 0 {
            // Already migrated to rusqlite_migration system
            return Ok(());
        }

        // Get the highest version from the old migrations table
        let old_version: i32 = conn
            .query_row(
                "SELECT COALESCE(MAX(version), 0) FROM _sqlx_migrations WHERE success = 1",
                [],
                |row| row.get(0),
            )
            .unwrap_or(0);

        if old_version > 0 {
            info!(
                "Migrating from tauri-plugin-sql (version {}) to rusqlite_migration",
                old_version
            );

            // Set user_version to match the old migration state
            conn.pragma_update(None, "user_version", old_version)?;

            // Optionally drop the old migrations table (keeping it doesn't hurt)
            // conn.execute("DROP TABLE IF EXISTS _sqlx_migrations", [])?;

            info!(
                "Migration tracking converted: user_version set to {}",
                old_version
            );
        }

        Ok(())
    }

    fn get_connection(&self) -> Result<Connection> {
        Ok(Connection::open(&self.db_path)?)
    }

    pub(crate) fn record_successful_paste(&self, input: SuccessfulPaste) -> Result<()> {
        let event = ProductivityEvent::from_success(input)?;
        let mut conn = self.get_connection()?;

        match Self::insert_productivity_event_with_conn(&mut conn, event)? {
            ProductivityInsertResult::Recorded(summary) => {
                if let Err(error) = summary.emit(&self.app_handle) {
                    error!("Failed to emit productivity summary: {error}");
                }
                crate::kora_bridge::publish_stats(self);
            }
            ProductivityInsertResult::AlreadyRecorded => {}
        }

        Ok(())
    }

    pub fn get_productivity_summary(&self) -> Result<ProductivitySummary> {
        let conn = self.get_connection()?;
        Self::productivity_summary_with_conn(&conn)
    }

    /// All-time totals and the same totals since `since_ms` (Unix ms), for Kora Island's Voice tab.
    pub fn get_productivity_since(
        &self,
        since_ms: i64,
    ) -> Result<(ProductivitySummary, ProductivitySummary)> {
        let conn = self.get_connection()?;
        let all = Self::productivity_summary_with_conn(&conn)?;
        let since = conn.query_row(
            "SELECT
                COALESCE(SUM(word_count), 0),
                COALESCE(SUM(estimated_time_saved_ms), 0),
                COUNT(*)
             FROM productivity_events
             WHERE pasted_at_ms >= ?1",
            params![since_ms],
            |row| {
                Ok(ProductivitySummary {
                    words_typed: row.get(0)?,
                    estimated_time_saved_ms: row.get(1)?,
                    successful_dictations: row.get(2)?,
                })
            },
        )?;
        Ok((all, since))
    }

    fn insert_productivity_event_with_conn(
        conn: &mut Connection,
        event: ProductivityEvent,
    ) -> Result<ProductivityInsertResult> {
        let transaction = conn.transaction()?;
        let inserted = transaction.execute(
            "INSERT INTO productivity_events (
                recording_started_at_us,
                recording_process_id,
                recording_sequence,
                pasted_at_ms,
                utc_offset_minutes,
                word_count,
                character_count,
                recording_ms,
                processing_ms,
                estimated_time_saved_ms,
                post_processing_applied
            ) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8, ?9, ?10, ?11)
            ON CONFLICT (
                recording_started_at_us,
                recording_process_id,
                recording_sequence
            ) DO NOTHING",
            params![
                event.recording_started_at_us,
                event.recording_process_id,
                event.recording_sequence,
                event.pasted_at_ms,
                event.utc_offset_minutes,
                event.word_count,
                event.character_count,
                event.recording_ms,
                event.processing_ms,
                event.estimated_time_saved_ms,
                event.post_processing_applied,
            ],
        )?;

        let result = if inserted == 1 {
            ProductivityInsertResult::Recorded(Self::productivity_summary_with_conn(&transaction)?)
        } else {
            ProductivityInsertResult::AlreadyRecorded
        };
        transaction.commit()?;

        Ok(result)
    }

    fn productivity_summary_with_conn(conn: &Connection) -> Result<ProductivitySummary> {
        conn.query_row(
            "SELECT
                COALESCE(SUM(word_count), 0),
                COALESCE(SUM(estimated_time_saved_ms), 0),
                COUNT(*)
             FROM productivity_events",
            [],
            |row| {
                Ok(ProductivitySummary {
                    words_typed: row.get(0)?,
                    estimated_time_saved_ms: row.get(1)?,
                    successful_dictations: row.get(2)?,
                })
            },
        )
        .map_err(Into::into)
    }

    fn reconcile_orphaned_recordings(&self) -> Result<usize> {
        let mut conn = self.get_connection()?;
        Self::reconcile_orphaned_recordings_with_conn(&self.recordings_dir, &mut conn)
    }

    fn reconcile_orphaned_recordings_with_conn(
        recordings_dir: &Path,
        conn: &mut Connection,
    ) -> Result<usize> {
        let existing_names = {
            let mut stmt = conn.prepare("SELECT file_name FROM transcription_history")?;
            let rows = stmt.query_map([], |row| row.get::<_, String>(0))?;
            rows.collect::<std::result::Result<HashSet<_>, _>>()?
        };

        let mut orphaned_recordings = Vec::new();
        for entry_result in fs::read_dir(recordings_dir)? {
            let entry = match entry_result {
                Ok(entry) => entry,
                Err(error) => {
                    warn!("Skipping unreadable recordings directory entry: {}", error);
                    continue;
                }
            };

            let file_type = match entry.file_type() {
                Ok(file_type) => file_type,
                Err(error) => {
                    warn!("Skipping recording with unreadable file type: {}", error);
                    continue;
                }
            };
            if !file_type.is_file() {
                continue;
            }

            let Some(file_name) = entry.file_name().to_str().map(str::to_owned) else {
                warn!("Skipping recording with a non-UTF-8 file name");
                continue;
            };
            if !Path::new(&file_name)
                .extension()
                .and_then(|extension| extension.to_str())
                .is_some_and(|extension| extension.eq_ignore_ascii_case("wav"))
            {
                continue;
            }

            let validated_path = match resolve_recording_file_path(recordings_dir, &file_name) {
                Ok(path) => path,
                Err(error) => {
                    warn!("Skipping recording with an invalid file name: {}", error);
                    continue;
                }
            };

            // Cancellation/failure writes this marker before attempting to
            // remove the WAV. A locked file can survive that attempt on
            // Windows, but it must never be resurrected as saved history.
            let discard_marker = recording_discard_marker_path(&validated_path);
            if discard_marker.exists() {
                let audio_removed = match fs::remove_file(&validated_path) {
                    Ok(()) => true,
                    Err(error) if error.kind() == std::io::ErrorKind::NotFound => true,
                    Err(error) => {
                        warn!(
                            "Deferred removal of a discarded recording is still blocked: {}",
                            error
                        );
                        false
                    }
                };
                let row_removed = match conn.execute(
                    "DELETE FROM transcription_history WHERE file_name = ?1",
                    params![file_name],
                ) {
                    Ok(_) => true,
                    Err(error) => {
                        warn!("Deferred removal of discarded history metadata failed: {error}");
                        false
                    }
                };
                if audio_removed && row_removed {
                    let _ = fs::remove_file(&discard_marker);
                }
                continue;
            }

            if existing_names.contains(&file_name) {
                continue;
            }

            if let Err(error) = hound::WavReader::open(&validated_path) {
                warn!("Skipping an orphan recording with an invalid WAV header: {error}");
                continue;
            }
            let timestamp = fs::metadata(validated_path)
                .and_then(|metadata| metadata.modified())
                .ok()
                .and_then(|modified| modified.duration_since(UNIX_EPOCH).ok())
                .and_then(|duration| i64::try_from(duration.as_secs()).ok())
                .unwrap_or_else(|| Utc::now().timestamp());

            orphaned_recordings.push((file_name, timestamp));
        }

        orphaned_recordings.sort_by(|left, right| left.0.cmp(&right.0));
        let transaction = conn.transaction()?;
        let mut recovered_count = 0;
        for (file_name, timestamp) in orphaned_recordings {
            let title = format!(
                "Recovered recording - {}",
                Self::format_timestamp_title(timestamp)
            );
            recovered_count += transaction.execute(
                "INSERT INTO transcription_history (
                    file_name,
                    timestamp,
                    saved,
                    title,
                    transcription_text,
                    post_processed_text,
                    post_process_prompt,
                    post_process_requested
                )
                SELECT ?1, ?2, 1, ?3, '', NULL, NULL, 0
                WHERE NOT EXISTS (
                    SELECT 1 FROM transcription_history WHERE file_name = ?1
                )",
                params![file_name, timestamp, title],
            )?;
        }
        transaction.commit()?;

        Ok(recovered_count)
    }

    fn map_history_entry(row: &rusqlite::Row<'_>) -> rusqlite::Result<HistoryEntry> {
        Ok(HistoryEntry {
            id: row.get("id")?,
            file_name: row.get("file_name")?,
            timestamp: row.get("timestamp")?,
            saved: row.get("saved")?,
            title: row.get("title")?,
            transcription_text: row.get("transcription_text")?,
            post_processed_text: row.get("post_processed_text")?,
            post_process_prompt: row.get("post_process_prompt")?,
            post_process_requested: row.get("post_process_requested")?,
        })
    }

    pub fn recordings_dir(&self) -> &std::path::Path {
        &self.recordings_dir
    }

    /// Save a new history entry to the database.
    /// The WAV file should already have been written to the recordings directory.
    /// Add a history entry.
    ///
    /// `saved` marks the entry as kept, exempting it from count- and time-based
    /// cleanup. Dictations pass `false` and are pruned normally; a meeting
    /// recording passes `true`, because losing an hour of audio to the next
    /// handful of dictations is not a tradeoff anyone would choose. Set at
    /// insert rather than by a follow-up update, so a failure cannot leave the
    /// recording prunable.
    fn save_entry_with_conn(
        conn: &Connection,
        file_name: String,
        transcription_text: String,
        post_processed_text: Option<String>,
        saved: bool,
    ) -> Result<HistoryEntry> {
        let timestamp = Utc::now().timestamp();
        let title = Self::format_timestamp_title(timestamp);

        conn.execute(
            "INSERT INTO transcription_history (
                file_name,
                timestamp,
                saved,
                title,
                transcription_text,
                post_processed_text
            ) VALUES (?1, ?2, ?3, ?4, ?5, ?6)",
            params![
                &file_name,
                timestamp,
                saved,
                &title,
                &transcription_text,
                &post_processed_text,
            ],
        )?;

        Ok(HistoryEntry {
            id: conn.last_insert_rowid(),
            file_name,
            timestamp,
            saved,
            title,
            transcription_text,
            post_processed_text,
            post_process_prompt: None,
            post_process_requested: false,
        })
    }

    pub fn save_entry(
        &self,
        file_name: String,
        transcription_text: String,
        post_processed_text: Option<String>,
        saved: bool,
    ) -> Result<HistoryEntry> {
        let conn = self.get_connection()?;
        let entry = Self::save_entry_with_conn(
            &conn,
            file_name,
            transcription_text,
            post_processed_text,
            saved,
        )?;

        debug!("Saved history entry with id {}", entry.id);

        self.cleanup_old_entries()?;

        // Emit typed event for real-time frontend updates
        if let Err(e) = (HistoryUpdatePayload::Added {
            entry: entry.clone(),
        })
        .emit(&self.app_handle)
        {
            error!("Failed to emit history-updated event: {}", e);
        }

        Ok(entry)
    }

    /// Update an existing history entry with new transcription results (used by retry).
    fn update_transcription_with_conn(
        conn: &Connection,
        id: i64,
        transcription_text: String,
        post_processed_text: Option<String>,
    ) -> Result<HistoryEntry> {
        let updated = conn.execute(
            "UPDATE transcription_history
             SET transcription_text = ?1,
                 post_processed_text = ?2,
                 post_process_prompt = NULL
             WHERE id = ?3",
            params![transcription_text, post_processed_text, id],
        )?;

        if updated == 0 {
            return Err(anyhow!("History entry {} not found", id));
        }

        conn
            .query_row(
                "SELECT id, file_name, timestamp, saved, title, transcription_text, post_processed_text, post_process_prompt, post_process_requested
                 FROM transcription_history WHERE id = ?1",
                params![id],
                Self::map_history_entry,
            ).map_err(Into::into)
    }

    pub fn update_transcription(
        &self,
        id: i64,
        transcription_text: String,
        post_processed_text: Option<String>,
    ) -> Result<HistoryEntry> {
        let conn = self.get_connection()?;
        let entry = Self::update_transcription_with_conn(
            &conn,
            id,
            transcription_text,
            post_processed_text,
        )?;

        debug!("Updated transcription for history entry {}", id);

        if let Err(e) = (HistoryUpdatePayload::Updated {
            entry: entry.clone(),
        })
        .emit(&self.app_handle)
        {
            error!("Failed to emit history-updated event: {}", e);
        }

        Ok(entry)
    }

    pub fn cleanup_old_entries(&self) -> Result<()> {
        let retention_period = crate::settings::get_recording_retention_period(&self.app_handle);

        match retention_period {
            crate::settings::RecordingRetentionPeriod::Never => {
                // Don't delete anything
                Ok(())
            }
            crate::settings::RecordingRetentionPeriod::PreserveLimit => {
                // Use the old count-based logic with history_limit
                let limit = crate::settings::get_history_limit(&self.app_handle);
                self.cleanup_by_count(limit)
            }
            _ => {
                // Use time-based logic
                self.cleanup_by_time(retention_period)
            }
        }
    }

    fn delete_entries_and_files(&self, entries: &[(i64, String)]) -> Result<Vec<i64>> {
        if entries.is_empty() {
            return Ok(Vec::new());
        }

        let conn = self.get_connection()?;
        Self::delete_entries_and_files_with_conn(&self.recordings_dir, &conn, entries)
    }

    fn delete_entries_and_files_with_conn(
        recordings_dir: &Path,
        conn: &Connection,
        entries: &[(i64, String)],
    ) -> Result<Vec<i64>> {
        let mut deleted_ids = Vec::new();

        for (id, file_name) in entries {
            // Remove the file first. If that fails, retaining the row is a
            // retry/tombstone: startup orphan reconciliation must never revive
            // an explicitly deleted or expired recording as a saved entry.
            match remove_recording_file_if_present(recordings_dir, file_name) {
                Ok(()) => {}
                Err(error) => {
                    error!(
                        "Could not delete audio for history entry {}; retaining its row for retry: {}",
                        id, error
                    );
                    continue;
                }
            }

            let deleted = conn.execute(
                "DELETE FROM transcription_history WHERE id = ?1",
                params![id],
            )?;
            if deleted > 0 {
                deleted_ids.push(*id);
            }
        }

        Ok(deleted_ids)
    }

    fn emit_deleted_entries(&self, deleted_ids: &[i64]) {
        for id in deleted_ids {
            if let Err(error) = (HistoryUpdatePayload::Deleted { id: *id }).emit(&self.app_handle) {
                error!("Failed to emit history-updated event: {error}");
            }
        }
    }

    fn cleanup_by_count(&self, limit: usize) -> Result<()> {
        let conn = self.get_connection()?;

        // Get all entries that are not saved, ordered by timestamp desc
        let mut stmt = conn.prepare(
            "SELECT id, file_name FROM transcription_history WHERE saved = 0 ORDER BY timestamp DESC"
        )?;

        let rows = stmt.query_map([], |row| {
            Ok((row.get::<_, i64>("id")?, row.get::<_, String>("file_name")?))
        })?;

        let mut entries: Vec<(i64, String)> = Vec::new();
        for row in rows {
            entries.push(row?);
        }

        if entries.len() > limit {
            let entries_to_delete = &entries[limit..];
            let deleted_ids = self.delete_entries_and_files(entries_to_delete)?;

            if !deleted_ids.is_empty() {
                debug!(
                    "Cleaned up {} old history entries by count",
                    deleted_ids.len()
                );
                self.emit_deleted_entries(&deleted_ids);
            }
        }

        Ok(())
    }

    fn cleanup_by_time(
        &self,
        retention_period: crate::settings::RecordingRetentionPeriod,
    ) -> Result<()> {
        let conn = self.get_connection()?;

        // Calculate cutoff timestamp (current time minus retention period)
        let now = Utc::now().timestamp();
        let cutoff_timestamp = match retention_period {
            crate::settings::RecordingRetentionPeriod::Days3 => now - (3 * 24 * 60 * 60), // 3 days in seconds
            crate::settings::RecordingRetentionPeriod::Weeks2 => now - (2 * 7 * 24 * 60 * 60), // 2 weeks in seconds
            crate::settings::RecordingRetentionPeriod::Months3 => now - (3 * 30 * 24 * 60 * 60), // 3 months in seconds (approximate)
            _ => unreachable!("Should not reach here"),
        };

        // Get all unsaved entries older than the cutoff timestamp
        let mut stmt = conn.prepare(
            "SELECT id, file_name FROM transcription_history WHERE saved = 0 AND timestamp < ?1",
        )?;

        let rows = stmt.query_map(params![cutoff_timestamp], |row| {
            Ok((row.get::<_, i64>("id")?, row.get::<_, String>("file_name")?))
        })?;

        let mut entries_to_delete: Vec<(i64, String)> = Vec::new();
        for row in rows {
            entries_to_delete.push(row?);
        }

        let deleted_ids = self.delete_entries_and_files(&entries_to_delete)?;

        if !deleted_ids.is_empty() {
            debug!(
                "Cleaned up {} old history entries based on retention period",
                deleted_ids.len()
            );
            self.emit_deleted_entries(&deleted_ids);
        }

        Ok(())
    }

    pub async fn get_history_entries(
        &self,
        cursor: Option<i64>,
        limit: Option<usize>,
    ) -> Result<PaginatedHistory> {
        let conn = self.get_connection()?;
        let limit = limit.map(|l| l.min(100));

        let mut entries: Vec<HistoryEntry> = match (cursor, limit) {
            (Some(cursor_id), Some(lim)) => {
                let fetch_count = (lim + 1) as i64;
                let mut stmt = conn.prepare(
                    "SELECT id, file_name, timestamp, saved, title, transcription_text, post_processed_text, post_process_prompt, post_process_requested
                     FROM transcription_history
                     WHERE id < ?1
                     ORDER BY id DESC
                     LIMIT ?2",
                )?;
                let result = stmt
                    .query_map(params![cursor_id, fetch_count], Self::map_history_entry)?
                    .collect::<std::result::Result<Vec<_>, _>>()?;
                result
            }
            (None, Some(lim)) => {
                let fetch_count = (lim + 1) as i64;
                let mut stmt = conn.prepare(
                    "SELECT id, file_name, timestamp, saved, title, transcription_text, post_processed_text, post_process_prompt, post_process_requested
                     FROM transcription_history
                     ORDER BY id DESC
                     LIMIT ?1",
                )?;
                let result = stmt
                    .query_map(params![fetch_count], Self::map_history_entry)?
                    .collect::<std::result::Result<Vec<_>, _>>()?;
                result
            }
            (_, None) => {
                let mut stmt = conn.prepare(
                    "SELECT id, file_name, timestamp, saved, title, transcription_text, post_processed_text, post_process_prompt, post_process_requested
                     FROM transcription_history
                     ORDER BY id DESC",
                )?;
                let result = stmt
                    .query_map([], Self::map_history_entry)?
                    .collect::<std::result::Result<Vec<_>, _>>()?;
                result
            }
        };

        let has_more = limit.is_some_and(|lim| entries.len() > lim);
        if has_more {
            entries.pop();
        }

        Ok(PaginatedHistory { entries, has_more })
    }

    #[cfg(test)]
    fn get_latest_entry_with_conn(conn: &Connection) -> Result<Option<HistoryEntry>> {
        let mut stmt = conn.prepare(
            "SELECT
                id,
                file_name,
                timestamp,
                saved,
                title,
                transcription_text,
                post_processed_text,
                post_process_prompt,
                post_process_requested
             FROM transcription_history
             ORDER BY timestamp DESC
             LIMIT 1",
        )?;

        let entry = stmt.query_row([], Self::map_history_entry).optional()?;
        Ok(entry)
    }

    /// Get the latest entry with non-empty transcription text.
    pub async fn toggle_saved_status(&self, id: i64) -> Result<()> {
        let conn = self.get_connection()?;

        // Get current saved status
        let current_saved: bool = conn.query_row(
            "SELECT saved FROM transcription_history WHERE id = ?1",
            params![id],
            |row| row.get("saved"),
        )?;

        let new_saved = !current_saved;

        conn.execute(
            "UPDATE transcription_history SET saved = ?1 WHERE id = ?2",
            params![new_saved, id],
        )?;

        debug!("Toggled saved status for entry {}: {}", id, new_saved);

        // Emit history updated event
        if let Err(e) = (HistoryUpdatePayload::Toggled {
            id,
            saved: new_saved,
        })
        .emit(&self.app_handle)
        {
            error!("Failed to emit history-updated event: {}", e);
        }

        Ok(())
    }

    pub fn get_audio_file_path(&self, file_name: &str) -> Result<PathBuf> {
        Ok(resolve_recording_file_path(
            &self.recordings_dir,
            file_name,
        )?)
    }

    pub async fn get_entry_by_id(&self, id: i64) -> Result<Option<HistoryEntry>> {
        let conn = self.get_connection()?;
        let mut stmt = conn.prepare(
            "SELECT
                id,
                file_name,
                timestamp,
                saved,
                title,
                transcription_text,
                post_processed_text,
                post_process_prompt,
                post_process_requested
             FROM transcription_history
             WHERE id = ?1",
        )?;

        let entry = stmt.query_row([id], Self::map_history_entry).optional()?;

        Ok(entry)
    }

    pub async fn delete_entry(&self, id: i64) -> Result<()> {
        let conn = self.get_connection()?;

        // Get the entry to find the file name
        if let Some(entry) = self.get_entry_by_id(id).await? {
            remove_recording_file_if_present(&self.recordings_dir, &entry.file_name).map_err(
                |error| {
                    anyhow!(
                        "Could not delete recording audio; the history entry was kept: {}",
                        error
                    )
                },
            )?;
        }

        // Delete from database
        conn.execute(
            "DELETE FROM transcription_history WHERE id = ?1",
            params![id],
        )?;

        debug!("Deleted history entry with id: {}", id);

        // Emit history updated event
        if let Err(e) = (HistoryUpdatePayload::Deleted { id }).emit(&self.app_handle) {
            error!("Failed to emit history-updated event: {}", e);
        }

        Ok(())
    }

    /// Privacy-first deletion for a recording that the user cancelled after
    /// it was committed to history. A durable sidecar excludes the audio from
    /// orphan recovery before either filesystem or database deletion begins.
    /// Startup reconciliation retries both halves if a transient file lock or
    /// database error interrupts this operation.
    pub async fn discard_entry(&self, id: i64) -> Result<()> {
        let Some(entry) = self.get_entry_by_id(id).await? else {
            return Ok(());
        };
        let path = resolve_recording_file_path(&self.recordings_dir, &entry.file_name)?;
        let marker_path = recording_discard_marker_path(&path);
        fs::write(&marker_path, b"discarded")?;

        // Delete metadata first. If this fails, the still-present WAV plus its
        // marker gives startup reconciliation everything needed to retry.
        let conn = self.get_connection()?;
        conn.execute(
            "DELETE FROM transcription_history WHERE id = ?1",
            params![id],
        )?;

        let audio_removed = match fs::remove_file(&path) {
            Ok(()) => true,
            Err(error) if error.kind() == std::io::ErrorKind::NotFound => true,
            Err(error) => {
                warn!("Cancelled recording audio is locked; deletion was deferred: {error}");
                false
            }
        };

        if audio_removed {
            let _ = fs::remove_file(marker_path);
        }

        if let Err(error) = (HistoryUpdatePayload::Deleted { id }).emit(&self.app_handle) {
            error!("Failed to emit history-updated event: {error}");
        }
        Ok(())
    }

    fn format_timestamp_title(timestamp: i64) -> String {
        if let Some(utc_datetime) = DateTime::from_timestamp(timestamp, 0) {
            // Convert UTC to local timezone
            let local_datetime = utc_datetime.with_timezone(&Local);
            local_datetime.format("%B %e, %Y - %l:%M%p").to_string()
        } else {
            format!("Recording {}", timestamp)
        }
    }
}

/// Resolve a persisted recording file name without allowing it to escape the
/// recordings directory.
///
/// The application only creates flat recording names, so rejecting all path
/// separators is both backwards-compatible with valid history rows and avoids
/// platform-specific parsing differences (`/` on Unix, `/` and `\\` on
/// Windows). Existing symlinks are rejected as well: a lexically safe name can
/// otherwise redirect playback or cleanup code outside this folder.
#[derive(Debug)]
enum RecordingPathError {
    Unsafe(&'static str),
    Io {
        context: &'static str,
        source: std::io::Error,
    },
}

impl std::fmt::Display for RecordingPathError {
    fn fmt(&self, formatter: &mut std::fmt::Formatter<'_>) -> std::fmt::Result {
        match self {
            Self::Unsafe(message) => formatter.write_str(message),
            Self::Io { context, source } => write!(formatter, "{context}: {source}"),
        }
    }
}

impl std::error::Error for RecordingPathError {
    fn source(&self) -> Option<&(dyn std::error::Error + 'static)> {
        match self {
            Self::Unsafe(_) => None,
            Self::Io { source, .. } => Some(source),
        }
    }
}

fn resolve_recording_file_path(
    recordings_dir: &Path,
    file_name: &str,
) -> std::result::Result<PathBuf, RecordingPathError> {
    if file_name.is_empty()
        || file_name.contains('/')
        || file_name.contains('\\')
        || file_name.contains('\0')
    {
        return Err(RecordingPathError::Unsafe(
            "recording file name must be one non-empty path component",
        ));
    }

    let relative_path = Path::new(file_name);
    let mut components = relative_path.components();
    if !matches!(components.next(), Some(Component::Normal(_))) || components.next().is_some() {
        return Err(RecordingPathError::Unsafe(
            "recording file name must be one normal path component",
        ));
    }

    let candidate = recordings_dir.join(relative_path);
    let metadata = match fs::symlink_metadata(&candidate) {
        Ok(metadata) => metadata,
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => return Ok(candidate),
        Err(source) => {
            return Err(RecordingPathError::Io {
                context: "failed to inspect recording file path",
                source,
            })
        }
    };

    if metadata.file_type().is_symlink() {
        return Err(RecordingPathError::Unsafe(
            "recording file path must not be a symbolic link",
        ));
    }

    let canonical_recordings_dir =
        fs::canonicalize(recordings_dir).map_err(|source| RecordingPathError::Io {
            context: "failed to resolve recordings directory",
            source,
        })?;
    let canonical_candidate =
        fs::canonicalize(&candidate).map_err(|source| RecordingPathError::Io {
            context: "failed to resolve recording file path",
            source,
        })?;

    if !canonical_candidate.starts_with(&canonical_recordings_dir) {
        return Err(RecordingPathError::Unsafe(
            "recording file path resolves outside the recordings directory",
        ));
    }

    Ok(canonical_candidate)
}

/// Remove a recording without ever following a persisted path outside the
/// recordings folder. Invalid legacy rows have no safe file target, so their
/// database rows may still be removed; real I/O failures are returned so the
/// row remains as a retry marker and orphan recovery cannot resurrect it.
fn remove_recording_file_if_present(recordings_dir: &Path, file_name: &str) -> Result<()> {
    let path = match resolve_recording_file_path(recordings_dir, file_name) {
        Ok(path) => path,
        Err(RecordingPathError::Unsafe(error)) => {
            warn!("History row has no safe recording path; removing only the row: {error}");
            return Ok(());
        }
        Err(error @ RecordingPathError::Io { .. }) => return Err(error.into()),
    };

    match fs::remove_file(path) {
        Ok(()) => Ok(()),
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => Ok(()),
        Err(error) => Err(anyhow!("failed to remove recording file: {error}")),
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use rusqlite::{params, Connection};
    use rusqlite_migration::Migrations;

    #[test]
    fn new_entries_are_never_cloud_requested() {
        let conn = setup_conn();
        let entry = HistoryManager::save_entry_with_conn(
            &conn,
            "voice-test.wav".into(),
            "raw".into(),
            Some("converted".into()),
            false,
        )
        .unwrap();
        let stored = conn
            .query_row(
                "SELECT * FROM transcription_history WHERE id = ?1",
                params![entry.id],
                HistoryManager::map_history_entry,
            )
            .unwrap();
        assert!(!entry.post_process_requested);
        assert!(entry.post_process_prompt.is_none());
        assert!(!stored.post_process_requested);
        assert!(stored.post_process_prompt.is_none());
        assert!(stored.post_processed_text.as_deref() == Some("converted"));
    }

    #[test]
    fn retry_update_clears_prompt() {
        let conn = setup_conn();
        insert_entry(&conn, 100, "legacy", None);
        let id = conn.last_insert_rowid();
        conn.execute(
            "UPDATE transcription_history SET post_process_prompt = 'old', post_process_requested = 1 WHERE id = ?1",
            params![id],
        ).unwrap();
        let entry =
            HistoryManager::update_transcription_with_conn(&conn, id, "retried".into(), None)
                .unwrap();
        assert!(entry.post_process_prompt.is_none());
        assert!(entry.post_process_requested);
        assert!(entry.transcription_text == "retried");
    }

    fn setup_conn() -> Connection {
        let conn = Connection::open_in_memory().expect("open in-memory db");
        conn.execute_batch(
            "CREATE TABLE transcription_history (
                id INTEGER PRIMARY KEY AUTOINCREMENT,
                file_name TEXT NOT NULL,
                timestamp INTEGER NOT NULL,
                saved BOOLEAN NOT NULL DEFAULT 0,
                title TEXT NOT NULL,
                transcription_text TEXT NOT NULL,
                post_processed_text TEXT,
                post_process_prompt TEXT,
                post_process_requested BOOLEAN NOT NULL DEFAULT 0
            );",
        )
        .expect("create transcription_history table");
        conn
    }

    fn setup_migrated_conn() -> Connection {
        let mut conn = Connection::open_in_memory().expect("open in-memory db");
        Migrations::new(MIGRATIONS.to_vec())
            .to_latest(&mut conn)
            .expect("apply history migrations");
        conn
    }

    fn productivity_event(
        sequence: u64,
        text: &str,
        recording_ms: u64,
        processing_ms: u64,
    ) -> ProductivityEvent {
        let measurement =
            ProductivityMeasurement::from_output(text, Duration::from_millis(recording_ms))
                .expect("valid productivity measurement");
        ProductivityEvent::from_success(SuccessfulPaste {
            attempt: RecordingAttemptId::new(1_700_000_000_000_000, 42, sequence),
            measurement,
            processing_elapsed: Duration::from_millis(processing_ms),
            pasted_at_ms: 1_700_000_000_000,
            utc_offset_minutes: 0,
        })
        .expect("valid productivity event")
    }

    fn insert_entry(conn: &Connection, timestamp: i64, text: &str, post_processed: Option<&str>) {
        conn.execute(
            "INSERT INTO transcription_history (
                file_name,
                timestamp,
                saved,
                title,
                transcription_text,
                post_processed_text,
                post_process_prompt,
                post_process_requested
            ) VALUES (?1, ?2, ?3, ?4, ?5, ?6, ?7, ?8)",
            params![
                format!("voice-{}.wav", timestamp),
                timestamp,
                false,
                format!("Recording {}", timestamp),
                text,
                post_processed,
                Option::<String>::None,
                false,
            ],
        )
        .expect("insert history entry");
    }

    fn write_test_wav(path: &Path) {
        let spec = hound::WavSpec {
            channels: 1,
            sample_rate: 16_000,
            bits_per_sample: 16,
            sample_format: hound::SampleFormat::Int,
        };
        let mut writer = hound::WavWriter::create(path, spec).expect("create test WAV");
        writer.write_sample(0_i16).expect("write test sample");
        writer.finalize().expect("finalize test WAV");
    }

    #[test]
    fn productivity_migration_preserves_existing_history() {
        let mut conn = setup_conn();
        insert_entry(&conn, 100, "existing transcript", None);
        conn.pragma_update(None, "user_version", 4)
            .expect("mark pre-telemetry schema version");

        Migrations::new(MIGRATIONS.to_vec())
            .to_latest(&mut conn)
            .expect("apply productivity migration");

        let existing_text: String = conn
            .query_row(
                "SELECT transcription_text FROM transcription_history WHERE id = 1",
                [],
                |row| row.get(0),
            )
            .expect("read existing history row");
        let productivity_table_exists: bool = conn
            .query_row(
                "SELECT COUNT(*) = 1 FROM sqlite_master WHERE type = 'table' AND name = 'productivity_events'",
                [],
                |row| row.get(0),
            )
            .expect("find productivity table");

        assert_eq!(existing_text, "existing transcript");
        assert!(productivity_table_exists);
    }

    #[test]
    fn productivity_measurement_counts_whitespace_words_and_unicode_characters() {
        let measurement =
            ProductivityMeasurement::from_output("naïve  café\n東京", Duration::from_secs(1))
                .expect("non-empty output should be measured");

        assert_eq!(measurement.word_count, 3);
        assert_eq!(measurement.character_count, 14);
        assert!(!measurement.post_processing_applied);
    }

    #[test]
    fn productivity_measurement_uses_wall_clock_recording_duration() {
        let measurement =
            ProductivityMeasurement::from_output("hello", Duration::from_millis(1_234))
                .expect("non-empty output should be measured");

        assert_eq!(measurement.recording_ms, 1_234);
    }

    #[test]
    fn productivity_estimate_uses_100_wpm_and_has_a_zero_floor() {
        let ten_words = productivity_event(
            1,
            "one two three four five six seven eight nine ten",
            1_000,
            2_000,
        );
        let slower_than_typing = productivity_event(2, "one", 1_000, 5_000);

        assert_eq!(ten_words.estimated_time_saved_ms, 3_000);
        assert_eq!(slower_than_typing.estimated_time_saved_ms, 0);
    }

    #[test]
    fn productivity_measurement_rejects_empty_or_invalid_input() {
        assert!(ProductivityMeasurement::from_output("", Duration::from_secs(1)).is_none());
        assert!(ProductivityMeasurement::from_output(" \n\t ", Duration::from_secs(1)).is_none());

        let measurement = ProductivityMeasurement::from_output("hello", Duration::from_secs(1))
            .expect("valid measurement");
        let invalid_timestamp = ProductivityEvent::from_success(SuccessfulPaste {
            attempt: RecordingAttemptId::new(-1, 42, 1),
            measurement,
            processing_elapsed: Duration::ZERO,
            pasted_at_ms: 1,
            utc_offset_minutes: 0,
        });
        let invalid_sequence = ProductivityEvent::from_success(SuccessfulPaste {
            attempt: RecordingAttemptId::new(1, 42, u64::MAX),
            measurement,
            processing_elapsed: Duration::ZERO,
            pasted_at_ms: 1,
            utc_offset_minutes: 0,
        });

        assert!(invalid_timestamp.is_err());
        assert!(invalid_sequence.is_err());
    }

    #[test]
    fn duplicate_productivity_key_is_an_explicit_no_op() {
        let mut conn = setup_migrated_conn();
        let event = productivity_event(1, "one two", 1_000, 100);

        let first = HistoryManager::insert_productivity_event_with_conn(&mut conn, event)
            .expect("insert first event");
        let duplicate = HistoryManager::insert_productivity_event_with_conn(&mut conn, event)
            .expect("ignore duplicate event");

        assert_eq!(
            first,
            ProductivityInsertResult::Recorded(ProductivitySummary {
                words_typed: 2,
                estimated_time_saved_ms: 100,
                successful_dictations: 1,
            })
        );
        assert_eq!(duplicate, ProductivityInsertResult::AlreadyRecorded);
        assert_eq!(
            HistoryManager::productivity_summary_with_conn(&conn).expect("read summary"),
            ProductivitySummary {
                words_typed: 2,
                estimated_time_saved_ms: 100,
                successful_dictations: 1,
            }
        );
    }

    #[test]
    fn productivity_summary_aggregates_all_committed_events() {
        let mut conn = setup_migrated_conn();
        HistoryManager::insert_productivity_event_with_conn(
            &mut conn,
            productivity_event(1, "one two", 1_000, 100),
        )
        .expect("insert first event");
        HistoryManager::insert_productivity_event_with_conn(
            &mut conn,
            productivity_event(2, "one two three four", 500, 400),
        )
        .expect("insert second event");

        assert_eq!(
            HistoryManager::productivity_summary_with_conn(&conn).expect("read summary"),
            ProductivitySummary {
                words_typed: 6,
                estimated_time_saved_ms: 1_600,
                successful_dictations: 2,
            }
        );
    }

    #[test]
    fn productivity_summary_persists_when_database_is_reopened() {
        let temp_dir = tempfile::tempdir().expect("create database directory");
        let db_path = temp_dir.path().join("history.db");
        {
            let mut conn = Connection::open(&db_path).expect("create database");
            Migrations::new(MIGRATIONS.to_vec())
                .to_latest(&mut conn)
                .expect("apply history migrations");
            HistoryManager::insert_productivity_event_with_conn(
                &mut conn,
                productivity_event(1, "one two", 1_000, 100),
            )
            .expect("insert event");
        }

        let conn = Connection::open(&db_path).expect("reopen database");
        assert_eq!(
            HistoryManager::productivity_summary_with_conn(&conn).expect("read persisted summary"),
            ProductivitySummary {
                words_typed: 2,
                estimated_time_saved_ms: 100,
                successful_dictations: 1,
            }
        );
    }

    #[test]
    fn transcript_deletion_does_not_change_productivity_totals() {
        let recordings_dir = tempfile::tempdir().expect("create recordings directory");
        let recording_name = "voice-100.wav";
        std::fs::write(recordings_dir.path().join(recording_name), b"audio")
            .expect("write recording file");
        let mut conn = setup_migrated_conn();
        insert_entry(&conn, 100, "one two", None);
        HistoryManager::insert_productivity_event_with_conn(
            &mut conn,
            productivity_event(1, "one two", 1_000, 100),
        )
        .expect("insert productivity event");

        let deleted = HistoryManager::delete_entries_and_files_with_conn(
            recordings_dir.path(),
            &conn,
            &[(1, recording_name.to_string())],
        )
        .expect("delete transcript history");

        assert_eq!(deleted, vec![1]);
        assert_eq!(
            HistoryManager::productivity_summary_with_conn(&conn).expect("read summary"),
            ProductivitySummary {
                words_typed: 2,
                estimated_time_saved_ms: 100,
                successful_dictations: 1,
            }
        );
    }

    #[test]
    fn get_latest_entry_returns_none_when_empty() {
        let conn = setup_conn();
        let entry = HistoryManager::get_latest_entry_with_conn(&conn).expect("fetch latest entry");
        assert!(entry.is_none());
    }

    #[test]
    fn get_latest_entry_returns_newest_entry() {
        let conn = setup_conn();
        insert_entry(&conn, 100, "first", None);
        insert_entry(&conn, 200, "second", Some("processed"));

        let entry = HistoryManager::get_latest_entry_with_conn(&conn)
            .expect("fetch latest entry")
            .expect("entry exists");

        assert_eq!(entry.timestamp, 200);
        assert_eq!(entry.transcription_text, "second");
        assert_eq!(entry.post_processed_text.as_deref(), Some("processed"));
    }

    #[test]
    fn orphaned_wav_reconciliation_is_non_destructive_and_idempotent() {
        let recordings_dir = tempfile::tempdir().expect("create recordings directory");
        let referenced_path = recordings_dir.path().join("voice-100.wav");
        let orphaned_path = recordings_dir.path().join("voice-orphan.wav");
        let corrupt_path = recordings_dir.path().join("voice-corrupt.wav");
        let discarded_path = recordings_dir.path().join("voice-discarded.wav");
        let tracked_discarded_path = recordings_dir.path().join("voice-200.wav");
        std::fs::write(&referenced_path, b"referenced").expect("write referenced WAV");
        write_test_wav(&orphaned_path);
        let orphaned_bytes = std::fs::read(&orphaned_path).expect("read orphaned WAV");
        std::fs::write(&corrupt_path, b"not a wave file").expect("write corrupt WAV");
        write_test_wav(&discarded_path);
        let discard_marker = recording_discard_marker_path(&discarded_path);
        std::fs::write(&discard_marker, b"discarded").expect("write discard marker");
        write_test_wav(&tracked_discarded_path);
        let tracked_discard_marker = recording_discard_marker_path(&tracked_discarded_path);
        std::fs::write(&tracked_discard_marker, b"discarded")
            .expect("write tracked discard marker");
        std::fs::write(recordings_dir.path().join("notes.txt"), b"not audio")
            .expect("write non-WAV file");
        std::fs::create_dir(recordings_dir.path().join("nested.wav"))
            .expect("create WAV-named directory");

        let mut conn = setup_conn();
        insert_entry(&conn, 100, "already tracked", None);
        insert_entry(&conn, 200, "cancelled", None);

        let recovered = HistoryManager::reconcile_orphaned_recordings_with_conn(
            recordings_dir.path(),
            &mut conn,
        )
        .expect("reconcile orphaned recordings");
        assert_eq!(recovered, 1);

        let recovered_entry = conn
            .query_row(
                "SELECT id, file_name, timestamp, saved, title, transcription_text,
                        post_processed_text, post_process_prompt, post_process_requested
                 FROM transcription_history WHERE file_name = 'voice-orphan.wav'",
                [],
                HistoryManager::map_history_entry,
            )
            .expect("query recovered entry");
        assert!(recovered_entry.saved);
        assert!(recovered_entry.timestamp > 0);
        assert!(recovered_entry.title.starts_with("Recovered recording - "));
        assert!(recovered_entry.transcription_text.is_empty());
        assert_eq!(recovered_entry.post_processed_text, None);
        assert_eq!(recovered_entry.post_process_prompt, None);
        assert!(!recovered_entry.post_process_requested);
        assert_eq!(std::fs::read(&orphaned_path).unwrap(), orphaned_bytes);
        assert!(
            corrupt_path.exists(),
            "invalid WAVs are left for manual review"
        );
        assert!(!discarded_path.exists(), "discarded WAV should be retried");
        assert!(!discard_marker.exists(), "completed discard removes marker");
        assert!(!tracked_discarded_path.exists());
        assert!(!tracked_discard_marker.exists());
        let cancelled_rows: i64 = conn
            .query_row(
                "SELECT COUNT(*) FROM transcription_history WHERE file_name = 'voice-200.wav'",
                [],
                |row| row.get(0),
            )
            .unwrap();
        assert_eq!(cancelled_rows, 0, "discard markers remove stale DB rows");

        let recovered_again = HistoryManager::reconcile_orphaned_recordings_with_conn(
            recordings_dir.path(),
            &mut conn,
        )
        .expect("repeat reconciliation");
        assert_eq!(recovered_again, 0);

        let row_count: i64 = conn
            .query_row("SELECT COUNT(*) FROM transcription_history", [], |row| {
                row.get(0)
            })
            .expect("count history rows");
        assert_eq!(row_count, 2);
        assert_eq!(std::fs::read(&referenced_path).unwrap(), b"referenced");
        assert_eq!(std::fs::read(&orphaned_path).unwrap(), orphaned_bytes);
    }

    #[test]
    fn cleanup_keeps_a_retry_row_when_file_deletion_fails() {
        let recordings_dir = tempfile::tempdir().expect("create recordings directory");
        let blocked_path = recordings_dir.path().join("voice-100.wav");
        std::fs::create_dir(&blocked_path).expect("create undeletable-as-file path");
        let conn = setup_conn();
        insert_entry(&conn, 100, "delete me", None);

        let entries = vec![(1, "voice-100.wav".to_string())];
        let deleted = HistoryManager::delete_entries_and_files_with_conn(
            recordings_dir.path(),
            &conn,
            &entries,
        )
        .expect("cleanup should continue safely");
        assert!(deleted.is_empty());
        let rows: i64 = conn
            .query_row("SELECT COUNT(*) FROM transcription_history", [], |row| {
                row.get(0)
            })
            .unwrap();
        assert_eq!(rows, 1, "failed file deletion must retain a retry row");

        std::fs::remove_dir(&blocked_path).expect("remove blocking directory");
        std::fs::write(&blocked_path, b"audio").expect("create normal recording file");
        let deleted = HistoryManager::delete_entries_and_files_with_conn(
            recordings_dir.path(),
            &conn,
            &entries,
        )
        .expect("retry cleanup");
        assert_eq!(deleted, vec![1]);
        assert!(!blocked_path.exists());
    }

    #[test]
    fn recording_path_accepts_a_flat_file_name() {
        let temp_dir = tempfile::tempdir().expect("create recordings directory");
        let path = resolve_recording_file_path(temp_dir.path(), "voice-123.wav")
            .expect("valid recording path");

        assert_eq!(path, temp_dir.path().join("voice-123.wav"));
    }

    #[test]
    fn recording_path_rejects_parent_traversal() {
        let temp_dir = tempfile::tempdir().expect("create recordings directory");

        assert!(resolve_recording_file_path(temp_dir.path(), "../outside.wav").is_err());
        assert!(resolve_recording_file_path(temp_dir.path(), "..\\outside.wav").is_err());
    }

    #[test]
    fn recording_path_rejects_absolute_paths() {
        let temp_dir = tempfile::tempdir().expect("create recordings directory");
        let absolute_path = temp_dir.path().join("outside.wav");

        assert!(
            resolve_recording_file_path(temp_dir.path(), &absolute_path.to_string_lossy()).is_err()
        );
    }

    #[test]
    fn recording_path_rejects_both_directory_separators() {
        let temp_dir = tempfile::tempdir().expect("create recordings directory");

        assert!(resolve_recording_file_path(temp_dir.path(), "nested/recording.wav").is_err());
        assert!(resolve_recording_file_path(temp_dir.path(), "nested\\recording.wav").is_err());
    }

    #[cfg(unix)]
    #[test]
    fn recording_path_rejects_symlinks_that_escape_the_directory() {
        use std::os::unix::fs::symlink;

        let recordings_dir = tempfile::tempdir().expect("create recordings directory");
        let outside_dir = tempfile::tempdir().expect("create outside directory");
        let outside_file = outside_dir.path().join("outside.wav");
        std::fs::write(&outside_file, b"outside").expect("create outside file");
        symlink(&outside_file, recordings_dir.path().join("voice-link.wav"))
            .expect("create recording symlink");

        assert!(resolve_recording_file_path(recordings_dir.path(), "voice-link.wav").is_err());
    }
}
