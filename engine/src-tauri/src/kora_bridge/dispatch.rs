//! Maps Kora's requests onto the engine's command functions.
//!
//! Only the methods listed here can be called. Parameters use the functions'
//! own argument names. Commands that were synchronous Tauri commands run on the
//! main thread, as Tauri ran them; async ones run on the async runtime.

use crate::managers::history::HistoryManager;
use crate::managers::model::ModelManager;
use crate::managers::transcription::TranscriptionManager;
use crate::{commands, helpers, settings, shortcut, signal_handle};
use serde::de::DeserializeOwned;
use serde::Serialize;
use serde_json::{json, Value};
use std::sync::Arc;
use tauri::{AppHandle, Manager};

fn arg<T: DeserializeOwned>(params: &Value, name: &str) -> Result<T, String> {
    serde_json::from_value(params.get(name).cloned().unwrap_or(Value::Null))
        .map_err(|error| format!("Invalid parameter '{name}': {error}"))
}

fn ok<T: Serialize>(value: T) -> Result<Value, String> {
    serde_json::to_value(value).map_err(|error| error.to_string())
}

fn res<T: Serialize>(result: Result<T, String>) -> Result<Value, String> {
    result.and_then(ok)
}

/// Runs a formerly synchronous command on the main thread and waits for it.
async fn on_main<T, F>(app: &AppHandle, f: F) -> Result<T, String>
where
    T: Send + 'static,
    F: FnOnce(AppHandle) -> T + Send + 'static,
{
    let (tx, rx) = std::sync::mpsc::channel();
    let handle = app.clone();
    app.run_on_main_thread(move || {
        let _ = tx.send(f(handle));
    })
    .map_err(|error| error.to_string())?;
    tauri::async_runtime::spawn_blocking(move || rx.recv())
        .await
        .map_err(|error| error.to_string())?
        .map_err(|_| "The engine stopped before answering".to_string())
}

/// `main!(app, |a| call(a, x))` for commands returning `Result<T, String>`.
macro_rules! main {
    ($app:expr, $f:expr) => {
        res(on_main($app, $f).await?)
    };
}

/// `main_ok!(app, |a| call(a))` for commands returning a plain value.
macro_rules! main_ok {
    ($app:expr, $f:expr) => {
        ok(on_main($app, $f).await?)
    };
}

pub async fn dispatch(app: &AppHandle, method: &str, p: Value) -> Result<Value, String> {
    let models = || app.state::<Arc<ModelManager>>();
    let transcription = || app.state::<Arc<TranscriptionManager>>();
    let history = || app.state::<Arc<HistoryManager>>();
    match method {
        // Dictation control.
        "toggle_transcription" => main_ok!(app, |a| signal_handle::send_transcription_input(
            &a,
            "transcribe",
            "Kora"
        )),
        "cancel_operation" => main_ok!(app, commands::cancel_operation),

        // Settings.
        "get_app_settings" => main!(app, commands::get_app_settings),
        "get_default_settings" => res(commands::get_default_settings()),
        "change_binding" => {
            let (id, binding): (String, String) = (arg(&p, "id")?, arg(&p, "binding")?);
            main!(app, move |a| shortcut::change_binding(a, id, binding))
        }
        "reset_binding" => {
            let id: String = arg(&p, "id")?;
            main!(app, move |a| shortcut::reset_binding(a, id))
        }
        "suspend_all_bindings" => {
            let owner: String = arg(&p, "owner")?;
            main!(app, move |a| shortcut::suspend_all_bindings(a, owner))
        }
        "resume_all_bindings" => {
            let owner: String = arg(&p, "owner")?;
            main!(app, move |a| shortcut::resume_all_bindings(a, owner))
        }
        "start_key_recording" => {
            let binding_id: String = arg(&p, "binding_id")?;
            main!(app, move |a| shortcut::keys::start_key_recording(
                a, binding_id
            ))
        }
        "stop_key_recording" => {
            let binding_id: String = arg(&p, "binding_id")?;
            main!(app, move |a| shortcut::keys::stop_key_recording(
                a, binding_id
            ))
        }
        "change_keyboard_implementation_setting" => {
            let implementation: String = arg(&p, "implementation")?;
            main!(app, move |a| {
                shortcut::change_keyboard_implementation_setting(a, implementation)
            })
        }
        "get_keyboard_implementation" => main_ok!(app, shortcut::get_keyboard_implementation),
        "change_ptt_setting" => bool_setting(app, &p, shortcut::change_ptt_setting).await,
        "change_smart_mouse_button_setting" => {
            bool_setting(app, &p, shortcut::change_smart_mouse_button_setting).await
        }
        "change_smart_mouse_button_hold_ms_setting" => {
            let hold_ms: u64 = arg(&p, "hold_ms")?;
            main!(app, move |a| {
                shortcut::change_smart_mouse_button_hold_ms_setting(a, hold_ms)
            })
        }
        "change_audio_feedback_setting" => {
            bool_setting(app, &p, shortcut::change_audio_feedback_setting).await
        }
        "change_audio_feedback_volume_setting" => {
            let volume: f32 = arg(&p, "volume")?;
            main!(
                app,
                move |a| shortcut::change_audio_feedback_volume_setting(a, volume)
            )
        }
        "change_sound_theme_setting" => {
            let theme: String = arg(&p, "theme")?;
            main!(app, move |a| shortcut::change_sound_theme_setting(a, theme))
        }
        "change_translate_to_english_setting" => {
            bool_setting(app, &p, shortcut::change_translate_to_english_setting).await
        }
        "change_selected_language_setting" => {
            let language: String = arg(&p, "language")?;
            main!(app, move |a| shortcut::change_selected_language_setting(
                a, language
            ))
        }
        "change_debug_mode_setting" => {
            bool_setting(app, &p, shortcut::change_debug_mode_setting).await
        }
        "change_word_correction_threshold_setting" => {
            let threshold: f64 = arg(&p, "threshold")?;
            main!(app, move |a| {
                shortcut::change_word_correction_threshold_setting(a, threshold)
            })
        }
        "change_extra_recording_buffer_setting" => {
            ms_setting(app, &p, shortcut::change_extra_recording_buffer_setting).await
        }
        "change_pre_roll_setting" => ms_setting(app, &p, shortcut::change_pre_roll_setting).await,
        "change_paste_delay_ms_setting" => {
            ms_setting(app, &p, shortcut::change_paste_delay_ms_setting).await
        }
        "change_paste_delay_after_ms_setting" => {
            ms_setting(app, &p, shortcut::change_paste_delay_after_ms_setting).await
        }
        "change_reliable_paste_setting" => {
            bool_setting(app, &p, shortcut::change_reliable_paste_setting).await
        }
        "change_paste_method_setting" => {
            let method: String = arg(&p, "method")?;
            main!(app, move |a| shortcut::change_paste_method_setting(
                a, method
            ))
        }
        "change_external_script_path_setting" => {
            let path: Option<String> = arg(&p, "path")?;
            main!(app, move |a| shortcut::change_external_script_path_setting(
                a, path
            ))
        }
        "change_external_script_uses_stdin_setting" => {
            bool_setting(app, &p, shortcut::change_external_script_uses_stdin_setting).await
        }
        "change_clipboard_handling_setting" => {
            let handling: String = arg(&p, "handling")?;
            main!(app, move |a| shortcut::change_clipboard_handling_setting(
                a, handling
            ))
        }
        "change_auto_submit_setting" => {
            bool_setting(app, &p, shortcut::change_auto_submit_setting).await
        }
        "change_auto_submit_key_setting" => {
            let key: String = arg(&p, "key")?;
            main!(app, move |a| shortcut::change_auto_submit_key_setting(
                a, key
            ))
        }
        "change_mute_while_recording_setting" => {
            bool_setting(app, &p, shortcut::change_mute_while_recording_setting).await
        }
        "change_append_trailing_space_setting" => {
            bool_setting(app, &p, shortcut::change_append_trailing_space_setting).await
        }
        "change_lazy_stream_close_setting" => {
            bool_setting(app, &p, shortcut::change_lazy_stream_close_setting).await
        }
        "change_vad_enabled_setting" => {
            bool_setting(app, &p, shortcut::change_vad_enabled_setting).await
        }
        "change_filler_word_removal_enabled_setting" => {
            bool_setting(
                app,
                &p,
                shortcut::change_filler_word_removal_enabled_setting,
            )
            .await
        }
        "change_experimental_enabled_setting" => {
            bool_setting(app, &p, shortcut::change_experimental_enabled_setting).await
        }
        "update_custom_words" => {
            let words: Vec<String> = arg(&p, "words")?;
            main!(app, move |a| shortcut::update_custom_words(a, words))
        }
        "update_word_replacements" => {
            let replacements: Vec<settings::WordReplacement> = arg(&p, "replacements")?;
            main!(app, move |a| shortcut::update_word_replacements(
                a,
                replacements
            ))
        }
        "change_dictation_profile_setting" => {
            let profile: settings::DictationProfile = arg(&p, "profile")?;
            main!(app, move |a| commands::change_dictation_profile_setting(
                a, profile
            ))
        }
        "change_transcription_prompt_setting" => {
            let prompt: String = arg(&p, "prompt")?;
            main!(app, move |a| commands::change_transcription_prompt_setting(
                a, prompt
            ))
        }
        "change_transcribe_accelerator_setting" => {
            let accelerator: settings::TranscribeAcceleratorSetting = arg(&p, "accelerator")?;
            main!(app, move |a| {
                shortcut::change_transcribe_accelerator_setting(a, accelerator)
            })
        }
        "change_ort_accelerator_setting" => {
            let accelerator: settings::OrtAcceleratorSetting = arg(&p, "accelerator")?;
            main!(app, move |a| shortcut::change_ort_accelerator_setting(
                a,
                accelerator
            ))
        }
        "change_transcribe_gpu_device" => {
            let device: i32 = arg(&p, "device")?;
            main!(app, move |a| shortcut::change_transcribe_gpu_device(
                a, device
            ))
        }
        "get_available_accelerators" => ok(shortcut::get_available_accelerators().await),
        "set_model_unload_timeout" => {
            let timeout: settings::ModelUnloadTimeout = arg(&p, "timeout")?;
            main_ok!(app, move |a| {
                commands::transcription::set_model_unload_timeout(a, timeout)
            })
        }
        "set_log_level" => {
            let level: settings::LogLevel = arg(&p, "level")?;
            main!(app, move |a| commands::set_log_level(a, level))
        }

        // Models.
        "get_available_models" => res(commands::models::get_available_models(models()).await),
        "download_model" => {
            let model_id: String = arg(&p, "model_id")?;
            res(commands::models::download_model(app.clone(), models(), model_id).await)
        }
        "cancel_download" => {
            let model_id: String = arg(&p, "model_id")?;
            res(commands::models::cancel_download(models(), model_id).await)
        }
        "delete_model" => {
            let model_id: String = arg(&p, "model_id")?;
            res(
                commands::models::delete_model(app.clone(), models(), transcription(), model_id)
                    .await,
            )
        }
        "set_active_model" => {
            let model_id: String = arg(&p, "model_id")?;
            res(commands::models::set_active_model(
                app.clone(),
                models(),
                transcription(),
                model_id,
            )
            .await)
        }
        "get_current_model" => res(commands::models::get_current_model(app.clone()).await),
        "is_model_loading" => res(commands::models::is_model_loading(transcription()).await),
        "rescan_local_models" => res(commands::models::rescan_local_models(models()).await),
        "get_model_load_status" => {
            let manager = transcription();
            ok(
                json!({ "is_loaded": manager.is_model_loaded(), "current_model": manager.get_current_model() }),
            )
        }
        "unload_model_manually" => res(transcription()
            .unload_model()
            .map_err(|error| format!("Failed to unload model: {error}"))),

        // Audio devices.
        "get_available_microphones" => res(commands::audio::get_available_microphones().await),
        "set_selected_microphone" => {
            let device_name: String = arg(&p, "device_name")?;
            res(commands::audio::set_selected_microphone(app.clone(), device_name).await)
        }
        "get_available_output_devices" => {
            res(commands::audio::get_available_output_devices().await)
        }
        "set_selected_output_device" => {
            let device_name: String = arg(&p, "device_name")?;
            main!(app, move |a| commands::audio::set_selected_output_device(
                a,
                device_name
            ))
        }
        "get_microphone_channels" => {
            let device_name: String = arg(&p, "device_name")?;
            res(commands::audio::get_microphone_channels(device_name).await)
        }
        "set_selected_channel" => {
            let channel: Option<u16> = arg(&p, "channel")?;
            res(commands::audio::set_selected_channel(app.clone(), channel).await)
        }
        "set_microphone_gain_db" => {
            let gain_db: f32 = arg(&p, "gain_db")?;
            res(commands::audio::set_microphone_gain_db(app.clone(), gain_db).await)
        }
        "update_microphone_mode" => {
            let always_on: bool = arg(&p, "always_on")?;
            res(commands::audio::update_microphone_mode(app.clone(), always_on).await)
        }
        "set_clamshell_microphone" => {
            let device_name: String = arg(&p, "device_name")?;
            main!(app, move |a| commands::audio::set_clamshell_microphone(
                a,
                device_name
            ))
        }
        "play_test_sound" => {
            let sound_type: String = arg(&p, "sound_type")?;
            commands::audio::play_test_sound(app.clone(), sound_type).await;
            ok(())
        }
        "check_custom_sounds" => main_ok!(app, commands::audio::check_custom_sounds),
        "get_windows_microphone_permission_status" => {
            ok(commands::audio::get_windows_microphone_permission_status())
        }
        "open_microphone_privacy_settings" => {
            res(commands::audio::open_microphone_privacy_settings())
        }
        "is_recording" => main_ok!(app, commands::audio::is_recording),
        "is_laptop" => res(helpers::clamshell::is_laptop()),

        // Meeting recording.
        "check_system_audio_support" => res(commands::meeting::check_system_audio_support().await),
        "start_meeting_recording" => {
            let device_name: Option<String> = arg(&p, "device_name")?;
            res(commands::meeting::start_meeting_recording(app.clone(), device_name).await)
        }
        "stop_meeting_recording" => {
            res(commands::meeting::stop_meeting_recording(app.clone()).await)
        }
        "is_meeting_recording" => res(commands::meeting::is_meeting_recording(app.clone()).await),

        // History.
        "get_history_entries" => {
            let (cursor, limit): (Option<i64>, Option<usize>) =
                (arg(&p, "cursor")?, arg(&p, "limit")?);
            res(commands::history::get_history_entries(app.clone(), history(), cursor, limit).await)
        }
        "get_productivity_summary" => {
            res(commands::history::get_productivity_summary(history()).await)
        }
        "toggle_history_entry_saved" => {
            let id: i64 = arg(&p, "id")?;
            res(commands::history::toggle_history_entry_saved(app.clone(), history(), id).await)
        }
        "delete_history_entry" => {
            let id: i64 = arg(&p, "id")?;
            res(commands::history::delete_history_entry(app.clone(), history(), id).await)
        }
        "retry_history_entry_transcription" => {
            let id: i64 = arg(&p, "id")?;
            res(commands::history::retry_history_entry_transcription(
                app.clone(),
                history(),
                transcription(),
                id,
            )
            .await)
        }
        "update_history_limit" => {
            let limit: usize = arg(&p, "limit")?;
            res(commands::history::update_history_limit(app.clone(), limit).await)
        }
        "update_recording_retention_period" => {
            let period: String = arg(&p, "period")?;
            res(commands::history::update_recording_retention_period(app.clone(), period).await)
        }
        // Kora plays recordings itself, so it needs the validated path rather than the bytes.
        "get_history_audio_path" => {
            let id: i64 = arg(&p, "id")?;
            let manager = history();
            let entry = manager
                .get_entry_by_id(id)
                .await
                .map_err(|_| "Failed to load history entry".to_string())?
                .ok_or_else(|| "History entry not found".to_string())?;
            let path = manager
                .get_audio_file_path(&entry.file_name)
                .map_err(|_| "History entry has an invalid recording file path".to_string())?;
            ok(path.to_string_lossy())
        }

        // Folders.
        "get_app_dir_path" => main!(app, commands::get_app_dir_path),
        "get_log_dir_path" => main!(app, commands::get_log_dir_path),
        "open_recordings_folder" => main!(app, commands::open_recordings_folder),
        "open_log_dir" => main!(app, commands::open_log_dir),
        "open_app_data_dir" => main!(app, commands::open_app_data_dir),

        _ => Err(format!("Unknown method '{method}'")),
    }
}

async fn bool_setting(
    app: &AppHandle,
    params: &Value,
    command: fn(AppHandle, bool) -> Result<(), String>,
) -> Result<Value, String> {
    let enabled: bool = arg(params, "enabled")?;
    main!(app, move |a| command(a, enabled))
}

async fn ms_setting(
    app: &AppHandle,
    params: &Value,
    command: fn(AppHandle, u64) -> Result<(), String>,
) -> Result<Value, String> {
    let ms: u64 = arg(params, "ms")?;
    main!(app, move |a| command(a, ms))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn arguments_decode_by_name() {
        let params = json!({ "enabled": true, "hold_ms": 250, "path": null });
        assert!(arg::<bool>(&params, "enabled").unwrap());
        assert_eq!(arg::<u64>(&params, "hold_ms").unwrap(), 250);
        assert_eq!(arg::<Option<String>>(&params, "path").unwrap(), None);
        // A missing optional argument is None, like an omitted Tauri argument.
        assert_eq!(arg::<Option<i64>>(&params, "cursor").unwrap(), None);
    }

    #[test]
    fn wrong_or_missing_arguments_are_errors_not_panics() {
        let params = json!({ "enabled": "yes" });
        let error = arg::<bool>(&params, "enabled").unwrap_err();
        assert!(error.contains("enabled"), "{error}");
        assert!(arg::<String>(&params, "model_id").is_err());
    }

    #[test]
    fn engine_enums_decode_from_their_stored_names() {
        let params = json!({ "timeout": "min_5", "level": "debug", "accelerator": "gpu" });
        assert!(arg::<settings::ModelUnloadTimeout>(&params, "timeout").is_ok());
        assert!(arg::<settings::LogLevel>(&params, "level").is_ok());
        assert!(arg::<settings::TranscribeAcceleratorSetting>(&params, "accelerator").is_ok());
    }
}
