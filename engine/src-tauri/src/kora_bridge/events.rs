//! Engine events Kora's pages react to, forwarded as `{"t":"event","n":…,"v":…}`.

use tauri::{AppHandle, Listener};

/// Everything the voice pages and the Voice tab listen for.
pub(super) const FORWARDED: &[&str] = &[
    "model-download-progress",
    "model-download-complete",
    "model-download-failed",
    "model-download-cancelled",
    "model-deleted",
    "model-extraction-started",
    "model-extraction-completed",
    "model-verification-started",
    "model-verification-completed",
    "models-updated",
    "model-state-changed",
    "history-update-payload",
    "productivity-summary",
    "meeting-transcript-event",
    "transcription-error",
    "recording-error",
    "paste-error",
    "key-capture",
    // Only emitted while debug mode is on (see WEBVIEW_LOG_STREAMING).
    "log://log",
];

/// Registers the listeners once at startup; nothing is sent until Kora attaches.
pub fn forward_events(app: &AppHandle) {
    for &name in FORWARDED {
        app.listen_any(name, move |event| {
            super::publish_event(name, event.payload());
        });
    }
}

#[cfg(test)]
mod tests {
    use super::FORWARDED;

    #[test]
    fn forwarded_names_are_unique() {
        let mut names = FORWARDED.to_vec();
        names.sort_unstable();
        names.dedup();
        assert_eq!(names.len(), FORWARDED.len());
    }
}
