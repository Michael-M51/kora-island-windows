use crate::audio_toolkit::audio::{probe_default_output, LoopbackSupport};
use crate::managers::meeting::{MeetingRecorder, MeetingResult};
use serde::{Deserialize, Serialize};
use specta::Type;
use std::sync::Arc;
use tauri::{AppHandle, Manager};

/// Whether this machine can capture system audio, and why not if it cannot.
#[derive(Serialize, Deserialize, Type)]
pub struct SystemAudioSupport {
    pub supported: bool,
    pub device_name: Option<String>,
    pub detail: String,
}

#[tauri::command]
#[specta::specta]
pub async fn check_system_audio_support() -> Result<SystemAudioSupport, String> {
    // cpal enumeration can stall, so keep it off the webview run loop.
    tokio::task::spawn_blocking(|| match probe_default_output() {
        LoopbackSupport::Supported {
            device_name,
            config,
        } => SystemAudioSupport {
            supported: true,
            device_name: Some(device_name),
            detail: config,
        },
        LoopbackSupport::Unsupported {
            device_name,
            reason,
        } => SystemAudioSupport {
            supported: false,
            device_name: Some(device_name),
            detail: reason,
        },
        LoopbackSupport::NoOutputDevice => SystemAudioSupport {
            supported: false,
            device_name: None,
            detail: "No output device found".to_string(),
        },
    })
    .await
    .map_err(|e| format!("system audio probe failed: {e}"))
}

#[tauri::command]
#[specta::specta]
pub async fn start_meeting_recording(
    app: AppHandle,
    device_name: Option<String>,
) -> Result<(), String> {
    let recorder = app.state::<Arc<MeetingRecorder>>().inner().clone();
    // Meetings honour the same microphone gain as dictation.
    let mic_gain_db = crate::settings::get_settings(&app).microphone_gain_db;
    tokio::task::spawn_blocking(move || recorder.start(app, device_name.as_deref(), mic_gain_db))
        .await
        .map_err(|e| format!("meeting task join failed: {e}"))?
        .map_err(|e| e.to_string())
}

/// Stop the recording and transcribe it with the model the user has selected.
#[tauri::command]
#[specta::specta]
pub async fn stop_meeting_recording(app: AppHandle) -> Result<MeetingResult, String> {
    let recorder = app.state::<Arc<MeetingRecorder>>().inner().clone();

    tokio::task::spawn_blocking(move || recorder.stop(&app).map_err(|e| e.to_string()))
        .await
        .map_err(|e| format!("meeting task join failed: {e}"))?
}

#[tauri::command]
#[specta::specta]
pub async fn is_meeting_recording(app: AppHandle) -> Result<bool, String> {
    Ok(app.state::<Arc<MeetingRecorder>>().is_recording())
}
