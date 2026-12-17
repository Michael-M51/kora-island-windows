//! The link between Kora Island and this engine.
//!
//! Kora creates two current-user-only named pipes with a random name and
//! passes the name with `--kora-pipe`, either at launch or forwarded through
//! the single-instance plugin. The engine writes one JSON object per line to
//! `<name>` (state, levels, live words, final text, stats, replies and events)
//! and reads requests from `<name>-cmd` (see `commands`). Writing is best
//! effort: the audio callback calls in here, so level messages never block and
//! are dropped while Kora is not listening. Replies and events wait briefly for
//! queue space instead, because Kora is waiting on them.

mod commands;
mod dispatch;
mod events;

use serde_json::json;
use std::fs::File;
use std::io::Write;
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::mpsc::{sync_channel, Receiver, RecvTimeoutError, SyncSender, TrySendError};
use std::sync::OnceLock;
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};
use tauri::AppHandle;

pub use events::forward_events;

enum Message {
    Attach(String),
    Line(String),
}

static SENDER: OnceLock<SyncSender<Message>> = OnceLock::new();
static CONNECTED: AtomicBool = AtomicBool::new(false);
static LAST_LEVEL_MS: AtomicU64 = AtomicU64::new(0);
const LEVEL_INTERVAL_MS: u64 = 33;
const RETRY_INTERVAL: Duration = Duration::from_secs(2);
const HEARTBEAT: Duration = Duration::from_secs(2);
const QUEUE: usize = 512;
/// How long a reply or event waits for queue space before it is dropped.
const RELIABLE_WAIT: Duration = Duration::from_secs(1);

/// True while Kora is connected and showing the dictation UI.
pub fn is_active() -> bool {
    CONNECTED.load(Ordering::Relaxed)
}

/// Accepts only the exact shape Kora generates, so an argument can never
/// point the writer at an arbitrary file.
pub fn is_valid_pipe_name(name: &str) -> bool {
    name.strip_prefix("kora-island-")
        .is_some_and(|id| id.len() == 32 && id.bytes().all(|b| b.is_ascii_hexdigit()))
}

/// Connects to Kora: the writer to `<name>`, the request reader to `<name>-cmd`.
pub fn attach(app: &AppHandle, name: &str) {
    if is_valid_pipe_name(name) {
        send(Message::Attach(name.to_string()));
        commands::listen(app.clone(), command_pipe_name(name));
    } else {
        log::warn!("Ignoring malformed --kora-pipe value");
    }
}

fn pipe_path(name: &str) -> String {
    format!(r"\\.\pipe\{name}")
}

/// Kora reads from `<name>` and writes requests to this second pipe. Two one-way
/// pipes, because Windows serializes all I/O on a synchronous handle: a blocking
/// read on a shared handle would stall every write behind it.
fn command_pipe_name(name: &str) -> String {
    format!("{name}-cmd")
}

/// Finds `--kora-pipe <name>` or `--kora-pipe=<name>` in forwarded raw arguments.
pub fn pipe_arg(args: &[String]) -> Option<&str> {
    args.iter().enumerate().find_map(|(i, arg)| {
        if arg == "--kora-pipe" {
            args.get(i + 1).map(String::as_str)
        } else {
            arg.strip_prefix("--kora-pipe=")
        }
    })
}

pub fn publish_state(state: &str) {
    line(json!({ "t": "state", "v": state }));
}

pub fn publish_text(text: &str) {
    line(json!({ "t": "text", "v": text }));
}

/// Productivity totals (all time and today), sent on connect and after each dictation.
pub fn publish_stats(history: &crate::managers::history::HistoryManager) {
    if SENDER.get().is_none() {
        return;
    }
    let midnight = chrono::Local::now()
        .date_naive()
        .and_hms_opt(0, 0, 0)
        .and_then(|t| t.and_local_timezone(chrono::Local).earliest())
        .map(|t| t.timestamp_millis())
        .unwrap_or(0);
    match history.get_productivity_since(midnight) {
        Ok((all, today)) => line(json!({ "t": "stats", "v": {
            "words": all.words_typed,
            "saved_ms": all.estimated_time_saved_ms,
            "dictations": all.successful_dictations,
            "words_today": today.words_typed,
            "saved_today_ms": today.estimated_time_saved_ms,
            "dictations_today": today.successful_dictations,
        } })),
        Err(error) => log::warn!("Kora bridge: could not read productivity totals: {error}"),
    }
}

/// Live words while streaming: `committed` is settled, `tentative` may still change.
pub fn publish_live(committed: &str, tentative: &str) {
    line(json!({ "t": "live", "v": format!("{committed}{tentative}") }));
}

pub fn publish_levels(levels: &[f32]) {
    if !is_active() {
        return;
    }
    let now = SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .unwrap_or_default()
        .as_millis() as u64;
    if now.saturating_sub(LAST_LEVEL_MS.load(Ordering::Relaxed)) < LEVEL_INTERVAL_MS {
        return;
    }
    LAST_LEVEL_MS.store(now, Ordering::Relaxed);
    line(json!({ "t": "level", "v": levels }));
}

/// Answers request `id`. The value never goes to the log: it can hold API keys or transcripts.
pub(crate) fn publish_reply(id: i64, result: Result<serde_json::Value, String>) {
    reliable(reply_line(id, result));
}

/// Forwards an engine event whose payload is already JSON text.
pub(crate) fn publish_event(name: &str, payload: &str) {
    let line = event_line(name, payload);
    if name == LOG_EVENT {
        // Best effort, like levels. Logging happens on every thread, the writer's included, and
        // waiting here could wait on the very thread that drains the queue.
        if SENDER.get().is_some() {
            send(Message::Line(line));
        }
    } else {
        reliable(line);
    }
}

/// The live log's event (debug mode only).
const LOG_EVENT: &str = "log://log";
static DROPPED_WARNED: AtomicBool = AtomicBool::new(false);

fn reply_line(id: i64, result: Result<serde_json::Value, String>) -> String {
    match result {
        Ok(value) => json!({ "t": "reply", "id": id, "ok": value }),
        Err(error) => json!({ "t": "reply", "id": id, "err": error }),
    }
    .to_string()
}

/// Splices the payload in as raw JSON; an empty or invalid payload becomes null.
fn event_line(name: &str, payload: &str) -> String {
    let payload = if serde_json::from_str::<serde::de::IgnoredAny>(payload).is_ok() {
        payload
    } else {
        "null"
    };
    format!(
        r#"{{"t":"event","n":{},"v":{}}}"#,
        serde_json::Value::String(name.to_string()),
        payload
    )
}

fn line(value: serde_json::Value) {
    if SENDER.get().is_some() {
        send(Message::Line(value.to_string()));
    }
}

fn reliable(text: String) {
    let Some(sender) = SENDER.get() else { return };
    let deadline = Instant::now() + RELIABLE_WAIT;
    let mut message = Message::Line(text);
    loop {
        match sender.try_send(message) {
            Ok(()) => return,
            Err(TrySendError::Disconnected(_)) => return,
            Err(TrySendError::Full(back)) => {
                if Instant::now() >= deadline {
                    // Not through `log`: in debug mode every log line is itself an event for this queue.
                    if !DROPPED_WARNED.swap(true, Ordering::Relaxed) {
                        eprintln!("Kora bridge: queue full, dropped a reply or event");
                    }
                    return;
                }
                message = back;
                std::thread::sleep(Duration::from_millis(5));
            }
        }
    }
}

fn send(message: Message) {
    let sender = SENDER.get_or_init(|| {
        let (tx, rx) = sync_channel(QUEUE);
        if let Err(error) = std::thread::Builder::new()
            .name("kora-bridge".into())
            .spawn(move || writer(rx))
        {
            log::error!("Could not start the Kora bridge: {error}");
        }
        tx
    });
    // try_send: a slow or stalled reader must never back-pressure audio.
    let _ = sender.try_send(message);
}

fn writer(rx: Receiver<Message>) {
    let mut name: Option<String> = None;
    let mut pipe: Option<File> = None;
    let mut last_attempt: Option<Instant> = None;
    // Log a failed connect once per outage; the heartbeat retries every few seconds and must not flood the log.
    let mut warned = false;
    loop {
        let message = match rx.recv_timeout(HEARTBEAT) {
            Ok(message) => message,
            // The heartbeat notices a closed Kora even when nothing is being said.
            Err(RecvTimeoutError::Timeout) => Message::Line(json!({ "t": "ping" }).to_string()),
            Err(RecvTimeoutError::Disconnected) => return,
        };
        let text = match message {
            Message::Attach(new_name) => {
                log::info!("Kora bridge: attach requested");
                name = Some(new_name);
                pipe = None;
                last_attempt = None;
                warned = false;
                json!({ "t": "hello", "v": env!("CARGO_PKG_VERSION") }).to_string()
            }
            Message::Line(text) => text,
        };
        if pipe.is_none() {
            let due = last_attempt.is_none_or(|at| at.elapsed() >= RETRY_INTERVAL);
            if let (Some(name), true) = (&name, due) {
                last_attempt = Some(Instant::now());
                pipe = match std::fs::OpenOptions::new()
                    .write(true)
                    .open(pipe_path(name))
                {
                    Ok(file) => {
                        warned = false;
                        Some(file)
                    }
                    Err(error) => {
                        if !warned {
                            log::warn!("Kora bridge: connect failed: {error}");
                            warned = true;
                        }
                        None
                    }
                };
            }
        }
        let written = pipe.as_mut().is_some_and(|p| {
            p.write_all(text.as_bytes())
                .and_then(|_| p.write_all(b"\n"))
                .is_ok()
        });
        if !written {
            pipe = None;
        }
        if CONNECTED.swap(written, Ordering::Relaxed) != written {
            log::info!(
                "Kora bridge: {}",
                if written { "connected" } else { "disconnected" }
            );
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn pipe_names_must_match_kora_shape() {
        assert!(is_valid_pipe_name(
            "kora-island-0123456789abcdef0123456789ABCDEF"
        ));
        assert!(!is_valid_pipe_name("kora-island-short"));
        assert!(!is_valid_pipe_name(
            r"kora-island-..\..\..\Windows\evil0000000000000"
        ));
        assert!(!is_valid_pipe_name(
            "other-0123456789abcdef0123456789abcdef"
        ));
    }

    #[test]
    fn pipe_path_is_the_local_named_pipe_namespace() {
        // A lost backslash turns this into a relative file path that never connects.
        assert_eq!(pipe_path("kora-island-x"), "\\\\.\\pipe\\kora-island-x");
    }

    #[test]
    fn command_pipe_sits_beside_the_event_pipe() {
        assert_eq!(command_pipe_name("kora-island-x"), "kora-island-x-cmd");
    }

    #[test]
    fn pipe_arg_supports_both_forms() {
        let split = vec![
            "voice.exe".into(),
            "--kora-pipe".into(),
            "kora-island-x".into(),
        ];
        assert_eq!(pipe_arg(&split), Some("kora-island-x"));
        let joined = vec!["voice.exe".into(), "--kora-pipe=kora-island-y".into()];
        assert_eq!(pipe_arg(&joined), Some("kora-island-y"));
        assert_eq!(pipe_arg(&["voice.exe".to_string()]), None);
    }

    #[test]
    fn replies_carry_the_id_and_either_a_value_or_an_error() {
        let ok: serde_json::Value =
            serde_json::from_str(&reply_line(7, Ok(json!({"a": 1})))).unwrap();
        assert_eq!(ok, json!({"t": "reply", "id": 7, "ok": {"a": 1}}));
        let err: serde_json::Value =
            serde_json::from_str(&reply_line(8, Err("nope".into()))).unwrap();
        assert_eq!(err, json!({"t": "reply", "id": 8, "err": "nope"}));
    }

    #[test]
    fn events_embed_the_payload_as_json() {
        let line: serde_json::Value =
            serde_json::from_str(&event_line("models-updated", r#"{"x":[1,2]}"#)).unwrap();
        assert_eq!(
            line,
            json!({"t": "event", "n": "models-updated", "v": {"x": [1, 2]}})
        );
    }

    #[test]
    fn events_with_an_invalid_payload_send_null() {
        for payload in ["", "{not json", "1 2"] {
            let line: serde_json::Value = serde_json::from_str(&event_line("x", payload)).unwrap();
            assert_eq!(line["v"], serde_json::Value::Null, "payload {payload:?}");
        }
    }

    #[test]
    fn event_names_are_escaped() {
        let line: serde_json::Value = serde_json::from_str(&event_line("a\"b", "1")).unwrap();
        assert_eq!(line["n"], "a\"b");
    }
}
