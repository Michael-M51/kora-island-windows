use crate::audio_feedback::{play_feedback_sound, play_feedback_sound_blocking, SoundType};
use crate::audio_toolkit::audio::has_emphatic_ending;
use crate::audio_toolkit::{is_microphone_access_denied, is_no_input_device_error, VadPolicy};
use crate::managers::audio::AudioRecordingManager;
use crate::managers::history::{
    recording_discard_marker_path, HistoryManager, ProductivityMeasurement, RecordingAttemptId,
    SuccessfulPaste,
};
use crate::managers::model::ModelManager;
use crate::managers::transcription::StreamWorkKind;
use crate::managers::transcription::TranscriptionManager;
use crate::settings::{get_settings, AppSettings, DictationProfile};
use crate::shortcut;
use crate::utils::{self, show_recording, show_transcribing};
use crate::TranscriptionCoordinator;
use ferrous_opencc::{config::BuiltinConfig, OpenCC};
use log::{debug, error, warn};
use once_cell::sync::Lazy;
use std::collections::HashMap;
use std::future::Future;
use std::path::Path;
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::Arc;
use std::time::{Duration, Instant};
use tauri::Manager;
use tauri::{AppHandle, Emitter};

const CANCELLATION_POLL_INTERVAL: Duration = Duration::from_millis(25);
static RECORDING_FILE_SEQUENCE: AtomicU64 = AtomicU64::new(0);

fn new_recording_attempt() -> RecordingAttemptId {
    let sequence = RECORDING_FILE_SEQUENCE.fetch_add(1, Ordering::Relaxed);
    RecordingAttemptId::new(
        chrono::Utc::now().timestamp_micros(),
        std::process::id(),
        sequence,
    )
}

fn remove_uncommitted_recording(path: &Path) {
    let marker_path = recording_discard_marker_path(path);
    let marker_created = match std::fs::write(&marker_path, b"discarded") {
        Ok(()) => true,
        Err(error) => {
            warn!("Could not mark uncommitted recording for exclusion: {error}");
            false
        }
    };

    match std::fs::remove_file(path) {
        Ok(()) => {
            debug!("Removed uncommitted recording audio");
            if marker_created {
                let _ = std::fs::remove_file(marker_path);
            }
        }
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => {
            if marker_created {
                let _ = std::fs::remove_file(marker_path);
            }
        }
        Err(error) => warn!(
            "Could not remove uncommitted recording audio; it remains excluded from recovery: {error}"
        ),
    }
}

#[derive(Clone, serde::Serialize)]
struct RecordingErrorEvent {
    error_type: String,
    detail: Option<String>,
}

/// Drop guard that notifies the [`TranscriptionCoordinator`] when the
/// transcription pipeline finishes — whether it completes normally or panics.
struct FinishGuard(AppHandle);
impl Drop for FinishGuard {
    fn drop(&mut self) {
        if let Some(c) = self.0.try_state::<TranscriptionCoordinator>() {
            c.notify_processing_finished();
        }
        // The pipeline just freed its large transient buffers (captured PCM,
        // WAV copy, engine scratch); hand the cached pages back to the OS so
        // they don't sit in malloc arenas until they get swapped out (#1792).
        crate::memory::trim_freed_memory();
    }
}

// Shortcut Action Trait
pub trait ShortcutAction: Send + Sync {
    fn start(&self, app: &AppHandle, binding_id: &str, shortcut_str: &str);
    fn stop(&self, app: &AppHandle, binding_id: &str, shortcut_str: &str);
}

// Transcribe Action
struct TranscribeAction;

/// Returns true for empty or whitespace-only recognition output.
fn is_blank_transcription(transcription: &str) -> bool {
    transcription.trim().is_empty()
}

async fn complete_unless_cancelled<F, C>(operation: F, is_cancelled: C) -> Option<F::Output>
where
    F: Future,
    C: Fn() -> bool,
{
    tokio::pin!(operation);

    loop {
        if is_cancelled() {
            return None;
        }

        if let Ok(result) =
            tokio::time::timeout(CANCELLATION_POLL_INTERVAL, operation.as_mut()).await
        {
            return Some(result);
        }
    }
}

async fn maybe_convert_chinese_variant(
    effective_language: &str,
    transcription: &str,
) -> Option<String> {
    // Gate on the language the model actually transcribed in (the effective
    // language), not the persisted intent. A leftover zh-Hans/zh-Hant intent
    // from a previously selected model must not run OpenCC S2T/T2S over output a
    // non-Chinese model produced — that would silently rewrite any shared CJK
    // characters (e.g. Japanese kanji) in the result.
    let is_simplified = effective_language == "zh-Hans";
    let is_traditional = effective_language == "zh-Hant";

    if is_blank_transcription(transcription) || (!is_simplified && !is_traditional) {
        debug!("effective language is not Simplified or Traditional Chinese; skipping conversion");
        return None;
    }

    debug!(
        "Starting Chinese variant conversion using OpenCC for language: {}",
        effective_language
    );

    // Use OpenCC to convert based on selected language
    let config = if is_simplified {
        // Convert Traditional Chinese to Simplified Chinese
        BuiltinConfig::Tw2sp
    } else {
        // Convert Simplified Chinese to Traditional Chinese
        BuiltinConfig::S2tw
    };

    match OpenCC::from_config(config) {
        Ok(converter) => {
            let converted = converter.convert(transcription);
            debug!(
                "OpenCC translation completed. Input length: {}, Output length: {}",
                transcription.len(),
                converted.len()
            );
            Some(converted)
        }
        Err(e) => {
            error!("Failed to initialize OpenCC converter: {}. Falling back to original transcription.", e);
            None
        }
    }
}

pub(crate) struct ProcessedTranscription {
    pub final_text: String,
    pub post_processed_text: Option<String>,
}

/// Resolve the persisted language *intent* into the language the currently-loaded
/// model will actually use — the same capability-aware coercion the transcription
/// paths apply (see [`crate::managers::model::effective_language`]). Post-processing
/// resolves it independently so it agrees with the language the transcription ran
/// in, without threading a value through the pipeline.
fn resolve_effective_language(app: &AppHandle, settings: &AppSettings) -> String {
    let tm = app.state::<Arc<TranscriptionManager>>();
    let model_manager = app.state::<Arc<ModelManager>>();
    let active_model = tm
        .get_current_model()
        .unwrap_or_else(|| settings.selected_model.clone());
    match model_manager.get_model_info(&active_model) {
        Some(info) => crate::managers::model::effective_language(
            &settings.selected_language,
            &info.supported_languages,
            info.supports_language_detection,
        ),
        None => settings.selected_language.clone(),
    }
}

pub(crate) async fn process_transcription_output(
    app: &AppHandle,
    transcription: &str,
    emphatic: bool,
) -> ProcessedTranscription {
    let settings = get_settings(app);

    // Resolve the language the transcription actually ran in (the persisted
    // intent coerced against the loaded model's capabilities) so OpenCC keys off
    // the effective language rather than a possibly-stale intent.
    let effective_language = resolve_effective_language(app, &settings);
    let converted = maybe_convert_chinese_variant(&effective_language, transcription).await;
    let final_text = format_dictation(
        converted.as_deref().unwrap_or(transcription),
        settings.effective_dictation_profile(),
        emphatic,
    );
    let post_processed_text = (final_text != transcription).then(|| final_text.clone());

    ProcessedTranscription {
        final_text,
        post_processed_text,
    }
}

fn format_dictation(text: &str, profile: DictationProfile, emphatic: bool) -> String {
    use crate::audio_toolkit::symbols::{format_symbols, Dictation};

    // A symbol or equation is complete on its own. Preserve variable case
    // and don't add sentence punctuation, even for an emphatic command.
    let symbols = match format_symbols(text) {
        Dictation::Notation(expression) => return expression,
        Dictation::Text(text) => text,
    };
    let mut text = crate::audio_toolkit::text::format_percentages(&symbols);
    if emphatic && profile != DictationProfile::Formal {
        // Only upgrade a plain ending. Keep questions, ellipses and existing
        // exclamations, including those inside closing quotes.
        let end = text.trim_end_matches(['"', '\'', '”', '’', ')', ']', '}']);
        let stem = end.strip_suffix('.').unwrap_or(end);
        if stem.ends_with(char::is_alphanumeric)
            || stem
                .strip_suffix('%')
                .is_some_and(|s| s.ends_with(char::is_numeric))
        {
            let range = stem.len()..end.len();
            text.to_mut().replace_range(range, "!");
        }
    }
    match profile {
        DictationProfile::Standard => text.into_owned(),
        DictationProfile::Casual => casual_dictation_text(&text),
        DictationProfile::Informal => {
            // Keep sentence boundaries, questions, ellipses and initialisms.
            if let Some(stem) = text.strip_suffix('.') {
                let word = stem.split_whitespace().next_back().unwrap_or_default();
                if !word.contains('.')
                    && (word.ends_with(char::is_alphanumeric) || word.ends_with('%'))
                {
                    let len = stem.len();
                    text.to_mut().truncate(len);
                }
            }
            text.into_owned()
        }
        DictationProfile::Formal | DictationProfile::BusinessCasual => {
            let mut text = text.into_owned();
            // A plain lowercase opening can be capitalized without changing
            // mixed-case names, URLs or other custom spellings like iPhone.
            if let Some(first) = text.split_whitespace().next() {
                let word = first.trim_end_matches(['.', ',', '?', '!', ':']);
                if !word.is_empty()
                    && word
                        .chars()
                        .all(|c| c.is_ascii_lowercase() || matches!(c, '\'' | '’'))
                    && text.starts_with(first)
                    && word.starts_with(|c: char| c.is_ascii_lowercase())
                {
                    text[..1].make_ascii_uppercase();
                }
            }
            if text.ends_with(|c: char| c.is_ascii_alphanumeric())
                || text
                    .strip_suffix('%')
                    .is_some_and(|s| s.ends_with(char::is_numeric))
            {
                text.push('.');
            }
            text
        }
    }
}

fn casual_dictation_text(text: &str) -> String {
    static PUNCTUATION: Lazy<regex::Regex> =
        Lazy::new(|| regex::Regex::new(r"[.!?]+|\p{P}").expect("valid punctuation pattern"));
    let mut formatted = String::with_capacity(text.len());
    let mut end = 0;
    for mark in PUNCTUATION.find_iter(text) {
        formatted.push_str(&text[end..mark.start()]);
        end = mark.end();
        let before = text[..mark.start()].chars().next_back();
        let after = text[end..].chars().next();
        let between_digits =
            before.is_some_and(|c| c.is_ascii_digit()) && after.is_some_and(|c| c.is_ascii_digit());
        match mark.as_str() {
            "/" | "%" => formatted.push_str(mark.as_str()),
            "." if before.is_some_and(char::is_alphanumeric)
                && after.is_some_and(char::is_alphanumeric) =>
            {
                formatted.push('.')
            }
            marks
                if marks.starts_with(['.', '!', '?'])
                    && after.is_none_or(|c| {
                        c.is_whitespace() || matches!(c, '"' | '\'' | '”' | '’' | ')' | ']' | '}')
                    })
                    && (formatted.trim_end().ends_with(char::is_alphanumeric)
                        || formatted.trim_end().ends_with('%')) =>
            {
                formatted.truncate(formatted.trim_end().len());
                if marks.contains('?') {
                    formatted.push('?');
                } else if marks.contains('!') {
                    formatted.push('!');
                }
            }
            "," if between_digits => {}
            "'" | "’"
                if before.is_some_and(char::is_alphanumeric)
                    && after.is_some_and(char::is_alphanumeric) => {}
            _ => formatted.push(' '),
        }
    }
    formatted.push_str(&text[end..]);
    formatted
        .split_whitespace()
        .collect::<Vec<_>>()
        .join(" ")
        .to_lowercase()
}

impl ShortcutAction for TranscribeAction {
    fn start(&self, app: &AppHandle, binding_id: &str, _shortcut_str: &str) {
        let start_time = Instant::now();
        debug!("TranscribeAction::start called for binding: {}", binding_id);

        // Load model in the background
        let tm = app.state::<Arc<TranscriptionManager>>();
        let rm = app.state::<Arc<AudioRecordingManager>>();

        // Load ASR model and VAD model in parallel
        let kickoff_started = Instant::now();
        tm.initiate_model_load();
        let rm_clone = Arc::clone(&rm);
        std::thread::spawn(move || {
            if let Err(e) = rm_clone.preload_vad() {
                debug!("VAD pre-load failed: {}", e);
            }
        });
        let kickoff_elapsed = kickoff_started.elapsed();

        let binding_id = binding_id.to_string();

        // Get the microphone mode to determine audio feedback timing
        let plan_started = Instant::now();
        let settings = get_settings(app);
        let is_always_on = settings.always_on_microphone;

        let selected_model_info = app
            .state::<Arc<ModelManager>>()
            .get_model_info(&settings.selected_model);

        // Use the app-facing model capability as the single pre-recording source
        // for live streaming decisions. Unknown support is represented as false
        // until the model registry is updated by discovery or runtime load.
        let model_supports_streaming = selected_model_info
            .as_ref()
            .map(|m| m.supports_streaming)
            .unwrap_or(false);
        let vad_policy = if !settings.vad_enabled {
            VadPolicy::Disabled
        } else if model_supports_streaming {
            VadPolicy::Streaming
        } else {
            VadPolicy::Offline
        };
        if model_supports_streaming {
            tm.start_stream();
        }
        let plan_elapsed = plan_started.elapsed();

        // Everything above runs before capture can begin, so keep it off the
        // critical path where possible. Recording UI is deliberately deferred
        // until the recorder confirms its first real input callback.
        debug!(
            "start-path pre-recording steps: model_kickoff={:?} settings+stream_plan={:?}",
            kickoff_elapsed, plan_elapsed
        );
        debug!("Microphone mode - always_on: {}", is_always_on);

        let mut recording_error: Option<String> = None;
        if is_always_on {
            // Start successfully before scheduling feedback/mute. Otherwise a
            // failed start can mute the machine after this action has returned.
            match rm.try_start_recording(&binding_id, vad_policy) {
                Ok(()) => {
                    debug!("Always-on mode: Playing audio feedback immediately");
                    let mute_session = rm.begin_mute_session();
                    let rm_clone = Arc::clone(&rm);
                    let app_clone = app.clone();
                    std::thread::spawn(move || {
                        play_feedback_sound_blocking(&app_clone, SoundType::Start);
                        rm_clone.apply_mute_for_session(mute_session);
                    });
                }
                Err(e) => {
                    debug!("Recording failed: {}", e);
                    recording_error = Some(e);
                }
            }
        } else {
            // On-demand mode: Start recording first, then play audio feedback, then apply mute
            // This allows the microphone to be activated before playing the sound
            debug!("On-demand mode: Starting recording first, then audio feedback");
            let recording_start_time = Instant::now();
            match rm.try_start_recording(&binding_id, vad_policy) {
                Ok(()) => {
                    debug!("Recording started in {:?}", recording_start_time.elapsed());
                    let mute_session = rm.begin_mute_session();
                    // Small delay to ensure microphone stream is active
                    let app_clone = app.clone();
                    let rm_clone = Arc::clone(&rm);
                    std::thread::spawn(move || {
                        std::thread::sleep(std::time::Duration::from_millis(100));
                        debug!("Handling delayed audio feedback/mute sequence");
                        // Helper handles disabled audio feedback by returning early, so we reuse it
                        // to keep mute sequencing consistent in every mode.
                        play_feedback_sound_blocking(&app_clone, SoundType::Start);
                        rm_clone.apply_mute_for_session(mute_session);
                    });
                }
                Err(e) => {
                    debug!("Failed to start recording: {}", e);
                    recording_error = Some(e);
                }
            }
        }

        if recording_error.is_none() {
            // Cancel must be active before the overlay tells the user that the
            // session is recording. Registration is synchronous and
            // generation-aware, so there is no hidden async collision window.
            shortcut::register_cancel_shortcut(app);
            // Kora shows live words only for a model that streams them.
            if model_supports_streaming {
                utils::show_streaming(app)
            } else {
                show_recording(app)
            }
        } else {
            // Starting failed (for example due to blocked microphone permissions).
            // Revert UI state so we don't stay stuck in the recording overlay.
            tm.cancel_stream();
            utils::show_idle(app);
            if let Some(err) = recording_error {
                let error_type = if is_microphone_access_denied(&err) {
                    "microphone_permission_denied"
                } else if is_no_input_device_error(&err) {
                    "no_input_device"
                } else {
                    "unknown"
                };
                let _ = app.emit(
                    "recording-error",
                    RecordingErrorEvent {
                        error_type: error_type.to_string(),
                        detail: Some(err),
                    },
                );
            }
        }

        debug!(
            "TranscribeAction::start completed in {:?}",
            start_time.elapsed()
        );
    }

    fn stop(&self, app: &AppHandle, binding_id: &str, _shortcut_str: &str) {
        // Unregister the cancel shortcut when transcription stops
        shortcut::unregister_cancel_shortcut(app);

        let stop_time = Instant::now();
        debug!("TranscribeAction::stop called for binding: {}", binding_id);

        let ah = app.clone();
        let rm = Arc::clone(&app.state::<Arc<AudioRecordingManager>>());
        let tm = Arc::clone(&app.state::<Arc<TranscriptionManager>>());
        let hm = Arc::clone(&app.state::<Arc<HistoryManager>>());

        // Stop gives immediate feedback: Kora switches from listening to its
        // working spinner. Captured before the stream finalizes so every later
        // working state follows the same path as this transcription.
        let use_streaming_overlay = tm.is_streaming();
        if use_streaming_overlay {
            tm.emit_stream_working(StreamWorkKind::Transcribing);
        } else {
            show_transcribing(app);
        }

        // Unmute before playing audio feedback so the stop sound is audible
        rm.finish_mute_session();

        // Play audio feedback for recording stop
        play_feedback_sound(app, SoundType::Stop);

        let binding_id = binding_id.to_string(); // Clone binding_id for the async task
        let cancel_generation = rm.cancel_generation();

        tauri::async_runtime::spawn(async move {
            let _guard = FinishGuard(ah.clone());
            debug!(
                "Starting async transcription task for binding: {}",
                binding_id
            );

            let stop_recording_time = Instant::now();
            if let Some(stopped_recording) =
                rm.stop_recording(&binding_id, cancel_generation, stop_time)
            {
                let samples = stopped_recording.samples;
                let recording_elapsed = stopped_recording.recording_elapsed;
                debug!(
                    "Recording stopped and samples retrieved in {:?}, sample count: {}",
                    stop_recording_time.elapsed(),
                    samples.len()
                );

                if rm.was_cancelled_since(cancel_generation) {
                    debug!("Transcription operation cancelled after recording stop");
                    tm.cancel_stream();
                    utils::show_idle(&ah);
                    return;
                }

                if samples.is_empty() {
                    debug!("Recording produced no audio samples; skipping persistence");
                    // Tear down any streaming worker so its channel doesn't leak
                    // and block the next start_stream.
                    tm.cancel_stream();
                    utils::show_idle(&ah);
                } else {
                    // Save WAV concurrently with transcription
                    let sample_count = samples.len();
                    let recording_attempt = new_recording_attempt();
                    let file_name = recording_attempt.wav_file_name();
                    let wav_path = hm.recordings_dir().join(&file_name);
                    let wav_path_for_verify = wav_path.clone();
                    let samples_for_wav = samples.clone();
                    let wav_handle = tauri::async_runtime::spawn_blocking(move || {
                        crate::audio_toolkit::save_wav_file(&wav_path, &samples_for_wav)
                    });

                    // Transcribe concurrently with WAV save. If a live stream was
                    // running, finalize it and use its text (all audio was already
                    // fed to the stream); otherwise batch-transcribe the samples.
                    let transcription_time = Instant::now();
                    let emphatic = has_emphatic_ending(&samples);
                    let transcription_result = match tm.finalize_stream() {
                        // A finalized stream with usable text wins. An empty result
                        // (no active stream, produced nothing, or a finalize error
                        // after the engine was returned) falls back to a full batch
                        // transcription of the same audio. A finalize timeout is
                        // surfaced instead — the worker may still hold the engine,
                        // so a batch fallback would contend with it.
                        Ok(Some(text)) if !text.trim().is_empty() => Ok(text),
                        Ok(_) => tm.transcribe(samples),
                        Err(err) => Err(err),
                    };

                    // Await WAV save and verify
                    let wav_saved = match wav_handle.await {
                        Ok(Ok(())) => {
                            match crate::audio_toolkit::verify_wav_file(
                                &wav_path_for_verify,
                                sample_count,
                            ) {
                                Ok(()) => true,
                                Err(e) => {
                                    error!("WAV verification failed: {}", e);
                                    false
                                }
                            }
                        }
                        Ok(Err(e)) => {
                            error!("Failed to save WAV file: {}", e);
                            false
                        }
                        Err(e) => {
                            error!("WAV save task panicked: {}", e);
                            false
                        }
                    };
                    if !wav_saved {
                        // A failed or panicked write may still leave a partial
                        // file. It is not a recoverable recording and must not
                        // be imported as an orphan on the next startup.
                        remove_uncommitted_recording(&wav_path_for_verify);
                    }

                    if rm.was_cancelled_since(cancel_generation) {
                        debug!("Transcription operation cancelled before output handling");
                        remove_uncommitted_recording(&wav_path_for_verify);
                        utils::show_idle(&ah);
                        return;
                    }

                    match transcription_result {
                        Ok(transcription) => {
                            debug!(
                                "Transcription completed in {:?} ({} characters, {} bytes)",
                                transcription_time.elapsed(),
                                transcription.chars().count(),
                                transcription.len()
                            );

                            let Some(processed) = complete_unless_cancelled(
                                process_transcription_output(&ah, &transcription, emphatic),
                                || rm.was_cancelled_since(cancel_generation),
                            )
                            .await
                            else {
                                debug!("Transcription operation cancelled during output handling");
                                remove_uncommitted_recording(&wav_path_for_verify);
                                utils::show_idle(&ah);
                                return;
                            };

                            if rm.was_cancelled_since(cancel_generation) {
                                debug!("Transcription operation cancelled before paste");
                                remove_uncommitted_recording(&wav_path_for_verify);
                                utils::show_idle(&ah);
                                return;
                            }

                            // Save to history if WAV was saved
                            let saved_history_id = if wav_saved {
                                match hm.save_entry(
                                    file_name,
                                    transcription,
                                    processed.post_processed_text.clone(),
                                    false,
                                ) {
                                    Ok(entry) => Some(entry.id),
                                    Err(err) => {
                                        error!("Failed to save history entry: {}", err);
                                        remove_uncommitted_recording(&wav_path_for_verify);
                                        None
                                    }
                                }
                            } else {
                                None
                            };

                            // Cancellation may arrive while the synchronous DB
                            // insert is running. Remove the committed row/audio
                            // before either the empty-output or paste branch can
                            // return, so startup recovery cannot resurrect it.
                            if rm.was_cancelled_since(cancel_generation) {
                                debug!("Transcription operation cancelled while saving history");
                                if let Some(history_id) = saved_history_id {
                                    if let Err(error) = hm.discard_entry(history_id).await {
                                        error!("Could not remove cancelled history entry: {error}");
                                    }
                                } else {
                                    remove_uncommitted_recording(&wav_path_for_verify);
                                }
                                utils::show_idle(&ah);
                                return;
                            }

                            if processed.final_text.is_empty() {
                                utils::show_idle(&ah);
                            } else {
                                let productivity_measurement = ProductivityMeasurement::from_output(
                                    &processed.final_text,
                                    recording_elapsed,
                                );
                                let ah_clone = ah.clone();
                                let paste_time = Instant::now();
                                let final_text = processed.final_text;
                                let rm_for_paste = Arc::clone(&rm);
                                let hm_for_cancel = Arc::clone(&hm);
                                let hm_for_paste = Arc::clone(&hm);
                                let wav_for_cancel = wav_path_for_verify.clone();
                                ah.run_on_main_thread(move || {
                                    if rm_for_paste.was_cancelled_since(cancel_generation) {
                                        debug!("Transcription operation cancelled before paste");
                                        if let Some(history_id) = saved_history_id {
                                            tauri::async_runtime::spawn(async move {
                                                if let Err(error) =
                                                    hm_for_cancel.discard_entry(history_id).await
                                                {
                                                    error!("Could not remove cancelled history entry: {error}");
                                                }
                                            });
                                        } else {
                                            remove_uncommitted_recording(&wav_for_cancel);
                                        }
                                        utils::show_idle(&ah_clone);
                                        return;
                                    }

                                    crate::kora_bridge::publish_text(&final_text);
                                    match utils::paste(final_text, ah_clone.clone()) {
                                        Ok(utils::PasteOutcome::Pasted) => {
                                            debug!(
                                                "Text pasted successfully in {:?}",
                                                paste_time.elapsed()
                                            );
                                            if let Some(measurement) = productivity_measurement {
                                                let successful_paste =
                                                    SuccessfulPaste::at_current_time(
                                                        recording_attempt,
                                                        measurement,
                                                        stop_time.elapsed(),
                                                    );
                                                tauri::async_runtime::spawn_blocking(move || {
                                                    if let Err(error) = hm_for_paste
                                                        .record_successful_paste(successful_paste)
                                                    {
                                                        error!(
                                                            "Failed to record local productivity event: {error}"
                                                        );
                                                    }
                                                });
                                            }
                                        }
                                        Ok(utils::PasteOutcome::Skipped) => {
                                            debug!("Paste skipped by configured paste method");
                                        }
                                        Err(e) => {
                                            error!("Failed to paste transcription: {}", e);
                                            let _ = ah_clone.emit("paste-error", ());
                                            crate::kora_bridge::publish_state("paste-error");
                                        }
                                    }
                                    utils::show_idle(&ah_clone);
                                })
                                .unwrap_or_else(|e| {
                                    error!("Failed to run paste on main thread: {:?}", e);
                                    utils::show_idle(&ah);
                                });
                            }
                        }
                        Err(_) => {
                            if rm.was_cancelled_since(cancel_generation) {
                                debug!(
                                    "Transcription operation cancelled after transcription error"
                                );
                                remove_uncommitted_recording(&wav_path_for_verify);
                                utils::show_idle(&ah);
                                return;
                            }

                            // Native engine errors can include prompt/output
                            // fragments. Keep persistent logs and renderer IPC
                            // content-free; the failed WAV remains in History
                            // for a safe retry.
                            error!("Transcription engine failed; sensitive details were redacted");
                            let _ = ah.emit("transcription-error", ());
                            crate::kora_bridge::publish_state("error");
                            // Save entry with empty text so user can retry
                            if wav_saved {
                                let saved_history_id =
                                    match hm.save_entry(file_name, String::new(), None, false) {
                                        Ok(entry) => Some(entry.id),
                                        Err(save_err) => {
                                            error!(
                                                "Failed to save failed history entry: {}",
                                                save_err
                                            );
                                            remove_uncommitted_recording(&wav_path_for_verify);
                                            None
                                        }
                                    };

                                if rm.was_cancelled_since(cancel_generation) {
                                    debug!("Operation cancelled while saving failed history entry");
                                    if let Some(history_id) = saved_history_id {
                                        if let Err(error) = hm.discard_entry(history_id).await {
                                            error!(
                                                "Could not remove cancelled failed entry: {error}"
                                            );
                                        }
                                    } else {
                                        remove_uncommitted_recording(&wav_path_for_verify);
                                    }
                                }
                            }
                            utils::show_idle(&ah);
                        }
                    }
                }
            } else {
                debug!("No samples retrieved from recording stop");
                // Tear down any streaming worker so its channel doesn't leak.
                tm.cancel_stream();
                utils::show_idle(&ah);
            }
        });

        debug!(
            "TranscribeAction::stop completed in {:?}",
            stop_time.elapsed()
        );
    }
}

// Cancel Action
struct CancelAction;

impl ShortcutAction for CancelAction {
    fn start(&self, app: &AppHandle, _binding_id: &str, _shortcut_str: &str) {
        utils::cancel_current_operation(app);
    }

    fn stop(&self, _app: &AppHandle, _binding_id: &str, _shortcut_str: &str) {
        // Nothing to do on stop for cancel
    }
}

// Test Action
struct TestAction;

impl ShortcutAction for TestAction {
    fn start(&self, app: &AppHandle, binding_id: &str, shortcut_str: &str) {
        log::info!(
            "Shortcut ID '{}': Started - {} (App: {})", // Changed "Pressed" to "Started" for consistency
            binding_id,
            shortcut_str,
            app.package_info().name
        );
    }

    fn stop(&self, app: &AppHandle, binding_id: &str, shortcut_str: &str) {
        log::info!(
            "Shortcut ID '{}': Stopped - {} (App: {})", // Changed "Released" to "Stopped" for consistency
            binding_id,
            shortcut_str,
            app.package_info().name
        );
    }
}

// Static Action Map
pub static ACTION_MAP: Lazy<HashMap<String, Arc<dyn ShortcutAction>>> = Lazy::new(|| {
    let mut map = HashMap::new();
    map.insert(
        "transcribe".to_string(),
        Arc::new(TranscribeAction) as Arc<dyn ShortcutAction>,
    );
    map.insert(
        "cancel".to_string(),
        Arc::new(CancelAction) as Arc<dyn ShortcutAction>,
    );
    map.insert(
        "test".to_string(),
        Arc::new(TestAction) as Arc<dyn ShortcutAction>,
    );
    map
});

#[cfg(test)]
mod tests {
    use super::{complete_unless_cancelled, is_blank_transcription, new_recording_attempt};
    use crate::settings::DictationProfile::*;
    use std::future;
    use std::sync::atomic::{AtomicBool, Ordering};
    use std::sync::Arc;
    use std::thread;
    use std::time::Duration;

    #[test]
    fn profiles_control_endings_and_emphasis_without_rewriting_words() {
        use super::format_dictation;
        assert_eq!(format_dictation("thanks", Standard, false), "thanks");
        assert_eq!(format_dictation("thanks", Formal, true), "Thanks.");
        assert_eq!(format_dictation("thanks", BusinessCasual, true), "Thanks!");
        assert_eq!(
            format_dictation("iPhone costs 10 percent", BusinessCasual, false),
            "iPhone costs 10%."
        );
        assert_eq!(format_dictation("Ready?", Formal, true), "Ready?");
        assert_eq!(
            format_dictation("thanks, I'll go.", Formal, true),
            "Thanks, I'll go."
        );
        assert_eq!(format_dictation("Percent.", Formal, true), "%");
        assert_eq!(
            format_dictation("Yes. I'll go.", Informal, false),
            "Yes. I'll go"
        );
        assert_eq!(format_dictation("Wait...", Informal, false), "Wait...");
        assert_eq!(format_dictation("The U.S.", Informal, false), "The U.S.");
        assert_eq!(
            format_dictation("Yes. I'll go.", Casual, false),
            "yes ill go"
        );
        assert_eq!(format_dictation("", Formal, false), "");
    }

    #[test]
    fn profile_selection_overrides_legacy_casual_and_survives_storage() {
        use crate::settings::AppSettings;
        let mut settings = AppSettings::default();
        assert_eq!(settings.effective_dictation_profile(), Standard);
        settings.casual_dictation = true;
        assert_eq!(settings.effective_dictation_profile(), Casual);
        settings.dictation_profile = Some(BusinessCasual);
        let value = serde_json::to_value(&settings).unwrap();
        assert_eq!(value["dictation_profile"], "business_casual");
        let loaded: AppSettings = serde_json::from_value(value).unwrap();
        assert_eq!(loaded.effective_dictation_profile(), BusinessCasual);
    }

    #[test]
    fn casual_dictation_drops_sentence_periods() {
        assert_eq!(
            super::casual_dictation_text("Hey, Kora! I’ll be there at 3.50. Yes—really?"),
            "hey kora! ill be there at 3.50 yes really?"
        );
        assert_eq!(
            super::casual_dictation_text("It was 1,250. /"),
            "it was 1250 /"
        );
        assert_eq!(
            super::casual_dictation_text("She asked, “Ready?!” Then we left."),
            "she asked ready? then we left"
        );
        assert_eq!(super::casual_dictation_text("…?!"), "");
    }

    #[test]
    fn spoken_symbols_are_complete_commands_in_every_profile() {
        for profile in [Standard, Formal, BusinessCasual, Informal, Casual] {
            for (input, expected) in [
                ("Plus or minus.", "±"),
                ("Square root!", "√"),
                ("Squared.", "²"),
                ("Alt code plus-or-minus.", "±"),
                ("ALTCODE for square root", "√"),
                ("Alt-code, squared.", "²"),
                ("Less than or equal to symbol.", "≤"),
                ("Alt code omega.", "Ω"),
                ("X squared plus Y squared equals Z squared.", "X² + Y² = Z²"),
                ("10 plus or minus 0.2.", "10 ± 0.2"),
                ("Square root of 16.", "√16"),
                ("Square root of nine.", "√9"),
                ("Five plus or minus two.", "5 ± 2"),
                ("a squared plus b squared.", "a² + b²"),
                ("Plus or minus, square root, squared.", "±, √, ²"),
                ("x alt code squared", "x²"),
            ] {
                assert_eq!(
                    super::format_dictation(input, profile, true),
                    expected,
                    "{input}"
                );
            }
        }
    }

    #[test]
    fn symbols_in_sentences_preserve_the_surrounding_text() {
        for (input, expected) in [
            ("Use alt code pi and alt code infinity.", "Use π and ∞."),
            ("Type the square root sign here.", "Type the √ here."),
            ("The answer is x squared.", "The answer is x²."),
            ("Try square root of 9 or 2 cubed.", "Try √9 or 2³."),
            ("Allow plus or minus 3.", "Allow ± 3."),
            ("At 10 percent, use alt code copyright.", "At 10%, use ©."),
        ] {
            assert_eq!(super::format_dictation(input, Standard, false), expected);
        }
        for input in [
            "We squared the account.",
            "Explain the square root of a number.",
            "Plus or minus a few days.",
            "Three times a week.",
            "Three times.",
            "A degree.",
            "I need a degree in physics.",
            "The altitude code is unknown.",
            "Alt code made up symbol.",
            "squaredance",
        ] {
            assert_eq!(super::format_dictation(input, Standard, false), input);
        }
    }

    #[test]
    fn dictation_formats_percentages_in_both_styles() {
        for (input, standard, casual) in [
            ("Percent.", "%", "%"),
            ("Percent symbol", "%", "%"),
            ("Type a percent sign.", "Type a %.", "type a %"),
            ("At 12.5 percent!", "At 12.5%!", "at 12.5%!"),
            ("Is it 50 %?", "Is it 50%?", "is it 50%?"),
            ("At 100%.", "At 100%.", "at 100%"),
            ("Five per cent", "5%", "5%"),
            (
                "Twenty-five percent to one hundred percent.",
                "25% to 100%.",
                "25% to 100%",
            ),
            (
                "What percent of it?",
                "What percent of it?",
                "what percent of it?",
            ),
            ("A percentage", "A percentage", "a percentage"),
        ] {
            assert_eq!(super::format_dictation(input, Standard, false), standard);
            assert_eq!(super::format_dictation(input, Casual, false), casual);
        }
    }

    #[test]
    fn emphasis_only_changes_plain_endings() {
        for (input, standard, casual) in [
            ("We did it.", "We did it!", "we did it!"),
            ("Done", "Done!", "done!"),
            ("We hit 90 percent.", "We hit 90%!", "we hit 90%!"),
            ("Is it 90%?", "Is it 90%?", "is it 90%?"),
            ("“Ready?”", "“Ready?”", "ready?"),
            ("Great!", "Great!", "great!"),
            ("Wait...", "Wait...", "wait"),
            ("", "", ""),
            ("Percent.", "%", "%"),
        ] {
            assert_eq!(super::format_dictation(input, Standard, true), standard);
            assert_eq!(super::format_dictation(input, Casual, true), casual);
        }
    }

    #[test]
    fn blank_transcription_is_detected() {
        assert!(is_blank_transcription(""));
        assert!(is_blank_transcription("   "));
        assert!(is_blank_transcription("\t\n  \r\n"));
    }

    #[test]
    fn non_blank_transcription_is_kept() {
        assert!(!is_blank_transcription("hello"));
        assert!(!is_blank_transcription("  hello  "));
    }

    #[test]
    fn completed_operation_returns_its_output() {
        let result = tauri::async_runtime::block_on(complete_unless_cancelled(
            future::ready("done"),
            || false,
        ));

        assert_eq!(result, Some("done"));
    }

    #[test]
    fn pending_operation_stops_after_cancellation() {
        let cancelled = Arc::new(AtomicBool::new(false));
        let cancelled_for_thread = Arc::clone(&cancelled);
        let cancel_thread = thread::spawn(move || {
            thread::sleep(Duration::from_millis(10));
            cancelled_for_thread.store(true, Ordering::Release);
        });

        let result = tauri::async_runtime::block_on(complete_unless_cancelled(
            future::pending::<()>(),
            || cancelled.load(Ordering::Acquire),
        ));

        cancel_thread.join().unwrap();
        assert_eq!(result, None);
    }

    #[test]
    fn recording_file_names_are_flat_unique_wav_names() {
        let first = new_recording_attempt().wav_file_name();
        let second = new_recording_attempt().wav_file_name();
        assert_ne!(first, second);
        for name in [first, second] {
            assert!(name.starts_with("voice-"));
            assert!(name.ends_with(".wav"));
            assert!(!name.contains('/'));
            assert!(!name.contains('\\'));
        }
    }
}
