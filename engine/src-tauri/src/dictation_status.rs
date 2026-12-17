//! Dictation status for Kora Island, which draws the recording pill, live
//! words and the working spinner in the island. The engine has no windows of
//! its own; these only report the state change across the Kora bridge.

use tauri::AppHandle;

/// Recording with a model that returns text as a whole when you stop.
pub fn show_recording(_app: &AppHandle) {
    crate::kora_bridge::publish_state("recording");
}

/// Recording with a streaming model: live words follow.
pub fn show_streaming(_app: &AppHandle) {
    crate::kora_bridge::publish_state("streaming");
}

pub fn show_transcribing(_app: &AppHandle) {
    crate::kora_bridge::publish_state("transcribing");
}

pub fn show_idle(_app: &AppHandle) {
    crate::kora_bridge::publish_state("idle");
}

/// Microphone spectrum for the island's meter; throttled in the bridge.
pub fn emit_levels(_app: &AppHandle, levels: &[f32]) {
    crate::kora_bridge::publish_levels(levels);
}
