//! Reads Kora's requests from `<name>-cmd`, one JSON object per line:
//! `{"id":7,"m":"download_model","p":{"model_id":"…"}}`. Each request runs on
//! the async runtime and is answered on the event pipe with the same id.

use serde_json::Value;
use std::io::{BufRead, BufReader, Read};
use std::sync::atomic::{AtomicU64, Ordering};
use std::time::Duration;
use tauri::AppHandle;

/// Kora never sends anything near this; a longer line is dropped unread.
const MAX_LINE: usize = 1 << 20;
const RETRY: Duration = Duration::from_secs(1);

/// Bumped on every attach so a reader for an old pipe name stops.
static GENERATION: AtomicU64 = AtomicU64::new(0);

#[derive(Debug, PartialEq)]
pub(super) struct Request {
    pub id: i64,
    pub method: String,
    pub params: Value,
}

pub(super) fn parse_request(line: &str) -> Option<Request> {
    let value: Value = serde_json::from_str(line).ok()?;
    let id = value.get("id")?.as_i64()?;
    let method = value.get("m")?.as_str()?.to_string();
    let params = match value.get("p") {
        None | Some(Value::Null) => Value::Object(Default::default()),
        Some(Value::Object(map)) => Value::Object(map.clone()),
        Some(_) => return None,
    };
    Some(Request { id, method, params })
}

pub(super) fn listen(app: AppHandle, name: String) {
    let generation = GENERATION.fetch_add(1, Ordering::SeqCst) + 1;
    let spawned = std::thread::Builder::new()
        .name("kora-requests".into())
        .spawn(move || read_loop(app, name, generation));
    if let Err(error) = spawned {
        log::error!("Could not start the Kora request reader: {error}");
    }
}

fn read_loop(app: AppHandle, name: String, generation: u64) {
    let path = super::pipe_path(&name);
    let mut warned = false;
    while GENERATION.load(Ordering::SeqCst) == generation {
        let pipe = match std::fs::OpenOptions::new().read(true).open(&path) {
            Ok(pipe) => pipe,
            Err(error) => {
                if !warned {
                    log::warn!("Kora bridge: request pipe not ready: {error}");
                    warned = true;
                }
                std::thread::sleep(RETRY);
                continue;
            }
        };
        warned = false;
        log::info!("Kora bridge: request pipe connected");
        let mut reader = BufReader::new(pipe);
        let mut buffer = Vec::new();
        loop {
            buffer.clear();
            match Read::take(&mut reader, MAX_LINE as u64 + 1).read_until(b'\n', &mut buffer) {
                Ok(0) => break,
                Ok(_) if buffer.len() > MAX_LINE => {
                    log::warn!("Kora bridge: dropped an oversized request");
                    // Skip the rest of the line before reading the next one.
                    let mut rest = Vec::new();
                    if reader.read_until(b'\n', &mut rest).unwrap_or(0) == 0 {
                        break;
                    }
                }
                Ok(_) => handle(&app, &buffer),
                Err(error) => {
                    log::info!("Kora bridge: request pipe closed: {error}");
                    break;
                }
            }
        }
        if GENERATION.load(Ordering::SeqCst) == generation {
            std::thread::sleep(RETRY);
        }
    }
}

fn handle(app: &AppHandle, bytes: &[u8]) {
    let Ok(text) = std::str::from_utf8(bytes) else {
        log::warn!("Kora bridge: request was not UTF-8");
        return;
    };
    let text = text.trim();
    if text.is_empty() {
        return;
    }
    let Some(request) = parse_request(text) else {
        log::warn!("Kora bridge: malformed request");
        return;
    };
    let app = app.clone();
    tauri::async_runtime::spawn(async move {
        let result = super::dispatch::dispatch(&app, &request.method, request.params).await;
        if let Err(error) = &result {
            log::warn!("Kora request {} failed: {error}", request.method);
        }
        super::publish_reply(request.id, result);
    });
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    #[test]
    fn parses_id_method_and_params() {
        let request =
            parse_request(r#"{"id":7,"m":"change_ptt_setting","p":{"enabled":true}}"#).unwrap();
        assert_eq!(request.id, 7);
        assert_eq!(request.method, "change_ptt_setting");
        assert_eq!(request.params, json!({"enabled": true}));
    }

    #[test]
    fn missing_params_become_an_empty_object() {
        assert_eq!(
            parse_request(r#"{"id":1,"m":"x"}"#).unwrap().params,
            json!({})
        );
        assert_eq!(
            parse_request(r#"{"id":1,"m":"x","p":null}"#)
                .unwrap()
                .params,
            json!({})
        );
    }

    #[test]
    fn rejects_malformed_requests() {
        for line in [
            "",
            "not json",
            "[]",
            r#"{"m":"x"}"#,
            r#"{"id":"1","m":"x"}"#,
            r#"{"id":1}"#,
            r#"{"id":1,"m":5}"#,
            r#"{"id":1,"m":"x","p":[1]}"#,
        ] {
            assert!(parse_request(line).is_none(), "{line}");
        }
    }
}
