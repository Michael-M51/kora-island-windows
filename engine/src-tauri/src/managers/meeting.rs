//! Recording meetings: system audio plus the microphone, transcribed live.
//!
//! This owns its own `AudioRecorder`s, separate from the microphone recorder
//! that dictation uses, so a meeting and a push-to-talk dictation cannot fight
//! over one stream.
//!
//! Transcription goes through the shared `TranscriptionManager`, which uses
//! whichever model the user picked in Kora Voice's model selector. There is no
//! meeting-specific model and no second inference engine.
//!
//! The live transcript is chunked rather than streamed. Kora Voice's streaming path
//! only works for models that support it and allows one active stream, which
//! dictation already claims — so instead a ticker transcribes a chunk of
//! audio every `CHUNK_SECONDS` and appends the result. That works with any
//! model at the cost of coarser granularity.

use crate::audio_toolkit::audio::{list_output_devices, soft_clip, AudioRecorder, VadPolicy};
use crate::managers::history::HistoryManager;
use crate::managers::transcription::TranscriptionManager;
use anyhow::{anyhow, Result};
use serde::{Deserialize, Serialize};
use specta::Type;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::{Arc, Mutex};
use std::time::Duration;
use tauri::{AppHandle, Manager};
use tauri_specta::Event;

/// Kora Voice resamples every capture source to this rate before it reaches us.
const SAMPLE_RATE: usize = 16_000;

/// How much audio to accumulate before transcribing a chunk. Long enough for
/// the model to have sentence context, short enough that the transcript does
/// not feel frozen.
const CHUNK_SECONDS: usize = 20;
const CHUNK_SAMPLES: usize = SAMPLE_RATE * CHUNK_SECONDS;

/// How often the ticker looks for a full chunk.
const TICK: Duration = Duration::from_millis(500);

/// The transcript so far, emitted as it grows.
#[derive(Clone, Debug, Serialize, Deserialize, Type, Event)]
pub struct MeetingTranscriptEvent {
    pub text: String,
}

/// What a finished meeting leaves behind: the text, and the history row it was
/// saved to so a summary can be attached to it later.
#[derive(Clone, Debug, Serialize, Deserialize, Type)]
pub struct MeetingResult {
    pub transcript: String,
    /// `None` if the recording was empty or saving failed.
    pub history_id: Option<i64>,
}

/// Audio captured but not yet transcribed, filled from the recorder callbacks.
#[derive(Default)]
struct Pending {
    system: Vec<f32>,
    mic: Vec<f32>,
}

struct Session {
    system: AudioRecorder,
    /// Optional so an unplugged or busy microphone costs you your own voice
    /// rather than the whole recording.
    mic: Option<AudioRecorder>,
    /// Kept separately because `stop` takes `mic` before the final flush, and
    /// the flush still needs to know a mic buffer exists.
    has_mic: bool,
    pending: Arc<Mutex<Pending>>,
    /// Everything mixed so far, kept for the WAV written at stop.
    mixed: Arc<Mutex<Vec<f32>>>,
    transcript: Arc<Mutex<String>>,
    stop_ticker: Arc<AtomicBool>,
    ticker: Option<std::thread::JoinHandle<()>>,
    /// Base name shared by this meeting's WAV and its crash-recovery file.
    stem: String,
}

pub struct MeetingRecorder {
    session: Mutex<Option<Session>>,
}

impl MeetingRecorder {
    pub fn new() -> Self {
        Self {
            session: Mutex::new(None),
        }
    }

    pub fn is_recording(&self) -> bool {
        self.session.lock().unwrap().is_some()
    }

    /// Start capturing the meeting and transcribing it as it goes.
    ///
    /// `device_name` of `None` means the system default output. `mic_gain_db`
    /// is the same setting the dictation path uses, so a quiet microphone is
    /// boosted here too.
    ///
    /// VAD is deliberately `Disabled` on both streams: a meeting recording must
    /// keep everything, including the pauses, so gating would silently drop
    /// audio.
    pub fn start(&self, app: AppHandle, device_name: Option<&str>, mic_gain_db: f32) -> Result<()> {
        let mut guard = self.session.lock().unwrap();
        if guard.is_some() {
            return Err(anyhow!("A meeting recording is already in progress"));
        }

        let devices =
            list_output_devices().map_err(|e| anyhow!("Failed to list output devices: {e}"))?;

        let selected = match device_name {
            Some(name) => devices
                .into_iter()
                .find(|d| d.name == name)
                .ok_or_else(|| anyhow!("Output device not found: {name}"))?,
            None => devices
                .into_iter()
                .find(|d| d.is_default)
                .ok_or_else(|| anyhow!("No default output device"))?,
        };

        let pending = Arc::new(Mutex::new(Pending::default()));

        let mut system = AudioRecorder::new()
            .map_err(|e| anyhow!("Failed to create recorder: {e}"))?
            .with_audio_callback({
                let pending = Arc::clone(&pending);
                move |frame: &[f32]| pending.lock().unwrap().system.extend_from_slice(frame)
            });
        system
            .open(Some(selected.device))
            .map_err(|e| anyhow!("Failed to open loopback device: {e}"))?;
        system
            .start(VadPolicy::Disabled)
            .map_err(|e| anyhow!("Failed to start loopback capture: {e}"))?;

        let mic = match Self::start_microphone(mic_gain_db, Arc::clone(&pending)) {
            Ok(recorder) => Some(recorder),
            Err(e) => {
                log::warn!("Meeting microphone unavailable, recording system audio only: {e}");
                None
            }
        };

        let mut session = Session {
            system,
            has_mic: mic.is_some(),
            mic,
            pending,
            mixed: Arc::new(Mutex::new(Vec::new())),
            transcript: Arc::new(Mutex::new(String::new())),
            stop_ticker: Arc::new(AtomicBool::new(false)),
            ticker: None,
            stem: format!(
                "meeting-{}",
                std::time::SystemTime::now()
                    .duration_since(std::time::UNIX_EPOCH)
                    .map(|d| d.as_millis())
                    .unwrap_or(0)
            ),
        };

        session.ticker = Some(spawn_ticker(app, &session));
        *guard = Some(session);
        Ok(())
    }

    /// The system default microphone. Meetings do not have their own device
    /// picker yet; the default is what the dictation path falls back to too.
    fn start_microphone(mic_gain_db: f32, pending: Arc<Mutex<Pending>>) -> Result<AudioRecorder> {
        let mut mic = AudioRecorder::new()
            .map_err(|e| anyhow!("Failed to create microphone recorder: {e}"))?
            .with_input_gain_db(mic_gain_db)
            .with_audio_callback(move |frame: &[f32]| {
                pending.lock().unwrap().mic.extend_from_slice(frame)
            });
        mic.open(None)
            .map_err(|e| anyhow!("Failed to open microphone: {e}"))?;
        mic.start(VadPolicy::Disabled)
            .map_err(|e| anyhow!("Failed to start microphone capture: {e}"))?;
        Ok(mic)
    }

    /// Stop capturing, transcribe whatever is left, save the recording, and
    /// return the full transcript.
    pub fn stop(&self, app: &AppHandle) -> Result<MeetingResult> {
        let mut session = self
            .session
            .lock()
            .unwrap()
            .take()
            .ok_or_else(|| anyhow!("No meeting recording in progress"))?;

        session.stop_ticker.store(true, Ordering::Release);

        // The recorders hand every frame to the callback before `stop` returns,
        // so `pending` already holds the tail; their return values would only
        // duplicate it.
        let _ = session.system.stop();
        let _ = session.system.close();
        if let Some(mut mic) = session.mic.take() {
            let _ = mic.stop();
            let _ = mic.close();
        }

        // The ticker may already have taken a chunk but still be transcribing
        // it. Finish its transcript and recovery file before appending the tail.
        if let Some(ticker) = session.ticker.take() {
            finish_ticker(ticker);
        }
        drain_and_transcribe(app, &session, 1);

        let transcript = session.transcript.lock().unwrap().clone();
        let mixed = session.mixed.lock().unwrap().clone();

        let history_id = match save_recording(app, &session.stem, &mixed, &transcript) {
            Ok(id) => id,
            Err(e) => {
                log::error!("Failed to save meeting recording: {e}");
                None
            }
        };

        // The history entry now holds the transcript, so the recovery file has
        // done its job. Losing it matters less than leaving stale copies of
        // meeting text lying around.
        if history_id.is_some() {
            if let Some(dir) = recordings_dir(app) {
                let _ = std::fs::remove_file(dir.join(format!("{}.partial.txt", session.stem)));
            }
        }

        Ok(MeetingResult {
            transcript,
            history_id,
        })
    }
}

impl Default for MeetingRecorder {
    fn default() -> Self {
        Self::new()
    }
}

/// Transcribe a chunk every time enough audio has accumulated.
fn spawn_ticker(app: AppHandle, session: &Session) -> std::thread::JoinHandle<()> {
    let stop = Arc::clone(&session.stop_ticker);
    let snapshot = TickerState {
        pending: Arc::clone(&session.pending),
        mixed: Arc::clone(&session.mixed),
        transcript: Arc::clone(&session.transcript),
        has_mic: session.has_mic,
        stem: session.stem.clone(),
    };

    std::thread::spawn(move || {
        while !stop.load(Ordering::Acquire) {
            std::thread::park_timeout(TICK);
            if stop.load(Ordering::Acquire) {
                break;
            }
            drain_and_transcribe_state(&app, &snapshot, CHUNK_SAMPLES);
        }
    })
}

fn finish_ticker(ticker: std::thread::JoinHandle<()>) {
    ticker.thread().unpark();
    if ticker.join().is_err() {
        log::warn!("Meeting ticker stopped unexpectedly. Saving the available recording.");
    }
}

/// The parts of a session the ticker needs, so it does not borrow the session.
struct TickerState {
    pending: Arc<Mutex<Pending>>,
    mixed: Arc<Mutex<Vec<f32>>>,
    transcript: Arc<Mutex<String>>,
    has_mic: bool,
    stem: String,
}

fn drain_and_transcribe(app: &AppHandle, session: &Session, min_samples: usize) {
    let state = TickerState {
        pending: Arc::clone(&session.pending),
        mixed: Arc::clone(&session.mixed),
        transcript: Arc::clone(&session.transcript),
        has_mic: session.has_mic,
        stem: session.stem.clone(),
    };
    drain_and_transcribe_state(app, &state, min_samples);
}

fn drain_and_transcribe_state(app: &AppHandle, state: &TickerState, min_samples: usize) {
    let Some(chunk) = take_chunk(&state.pending, state.has_mic, min_samples) else {
        return;
    };

    state.mixed.lock().unwrap().extend_from_slice(&chunk);

    let tm = app.state::<Arc<TranscriptionManager>>();
    let text = match tm.transcribe(chunk) {
        Ok(text) => text,
        Err(e) => {
            log::error!("Meeting chunk transcription failed: {e}");
            return;
        }
    };

    let trimmed = text.trim();
    if trimmed.is_empty() {
        return;
    }

    let full = {
        let mut transcript = state.transcript.lock().unwrap();
        if !transcript.is_empty() {
            transcript.push(' ');
        }
        transcript.push_str(trimmed);
        transcript.clone()
    };

    // An hour of transcript should not die with the process. The WAV is only
    // written at stop, so this plain-text sidecar is what survives a crash.
    // `stop` deletes it once the real history entry exists.
    if let Some(dir) = recordings_dir(app) {
        let path = dir.join(format!("{}.partial.txt", state.stem));
        if let Err(e) = std::fs::write(&path, &full) {
            log::warn!("Failed to write meeting recovery file {path:?}: {e}");
        }
    }

    if let Err(e) = (MeetingTranscriptEvent { text: full }).emit(app) {
        log::warn!("Failed to emit meeting transcript: {e}");
    }
}

fn recordings_dir(app: &AppHandle) -> Option<std::path::PathBuf> {
    app.try_state::<Arc<HistoryManager>>()
        .map(|hm| hm.recordings_dir().to_path_buf())
}

/// Take the longest prefix both sources have in common, mixed.
///
/// Returns `None` until that prefix reaches `min_samples`, so the ticker only
/// spends the model on a worthwhile amount of audio.
fn take_chunk(
    pending: &Arc<Mutex<Pending>>,
    has_mic: bool,
    min_samples: usize,
) -> Option<Vec<f32>> {
    let mut pending = pending.lock().unwrap();

    let available = if has_mic {
        pending.system.len().min(pending.mic.len())
    } else {
        pending.system.len()
    };

    if available < min_samples || available == 0 {
        return None;
    }

    let system: Vec<f32> = pending.system.drain(..available).collect();
    if !has_mic {
        return Some(system);
    }

    let mic: Vec<f32> = pending.mic.drain(..available).collect();
    Some(mix(&system, &mic))
}

/// Sum two 16 kHz mono sources into one, limiting the result.
///
/// ponytail: zip truncates to the shorter source, so two devices whose clocks
/// drift apart lose the tail of the longer one. Fine for a meeting-length
/// recording; resample against a shared clock if drift ever shows up as
/// desynced audio.
fn mix(a: &[f32], b: &[f32]) -> Vec<f32> {
    a.iter()
        .zip(b.iter())
        .map(|(x, y)| soft_clip(x + y))
        .collect()
}

/// Write the WAV and add a history entry, reusing the same storage, retention
/// and playback the dictation path already has.
fn save_recording(
    app: &AppHandle,
    stem: &str,
    samples: &[f32],
    transcript: &str,
) -> Result<Option<i64>> {
    if samples.is_empty() {
        return Ok(None);
    }

    let hm = app.state::<Arc<HistoryManager>>();
    let file_name = format!("{stem}.wav");

    crate::audio_toolkit::save_wav_file(hm.recordings_dir().join(&file_name), samples)
        .map_err(|e| anyhow!("Failed to write meeting WAV: {e}"))?;

    let entry = hm
        // Kept, so history cleanup cannot delete an hour of meeting audio to
        // stay under the dictation history limit.
        .save_entry(file_name, transcript.to_string(), None, true)
        .map_err(|e| anyhow!("Failed to save meeting history entry: {e}"))?;

    Ok(Some(entry.id))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn finishing_waits_for_an_in_flight_chunk_before_the_tail() {
        let transcript = Arc::new(Mutex::new(String::new()));
        let output = Arc::clone(&transcript);
        let (started, ready) = std::sync::mpsc::channel();
        let ticker = std::thread::spawn(move || {
            started.send(()).unwrap();
            std::thread::park_timeout(Duration::from_secs(2));
            output.lock().unwrap().push_str("chunk ");
        });
        ready.recv_timeout(Duration::from_secs(2)).unwrap();
        finish_ticker(ticker);
        transcript.lock().unwrap().push_str("tail");
        assert_eq!(*transcript.lock().unwrap(), "chunk tail");
    }

    #[test]
    fn a_new_recorder_is_not_recording() {
        assert!(!MeetingRecorder::new().is_recording());
    }

    #[test]
    fn mixing_sums_both_sources_and_limits_the_result() {
        assert_eq!(mix(&[0.1, -0.2], &[0.2, -0.1]), vec![0.3, -0.3]);
        // Two loud sources must not wrap past full scale.
        assert!(mix(&[0.9], &[0.9])[0] < 1.0);
        // Truncates to the shorter source rather than padding with silence.
        assert_eq!(mix(&[0.1, 0.2, 0.3], &[0.1]).len(), 1);
    }

    #[test]
    fn no_chunk_until_both_sources_have_enough() {
        let pending = Arc::new(Mutex::new(Pending::default()));
        pending.lock().unwrap().system = vec![0.1; 100];
        pending.lock().unwrap().mic = vec![0.2; 10];

        // The mic is the short one, so only 10 samples are really available.
        assert!(take_chunk(&pending, true, 50).is_none());

        let chunk = take_chunk(&pending, true, 5).expect("chunk");
        assert_eq!(chunk.len(), 10);
        // Consumed audio must not be handed out twice.
        assert_eq!(pending.lock().unwrap().system.len(), 90);
        assert_eq!(pending.lock().unwrap().mic.len(), 0);
    }

    #[test]
    fn without_a_mic_the_system_source_stands_alone() {
        let pending = Arc::new(Mutex::new(Pending::default()));
        pending.lock().unwrap().system = vec![0.5; 30];

        let chunk = take_chunk(&pending, false, 10).expect("chunk");
        assert_eq!(chunk, vec![0.5; 30]);
        assert!(pending.lock().unwrap().system.is_empty());
    }

    #[test]
    fn an_empty_buffer_yields_nothing_even_at_the_lowest_threshold() {
        let pending = Arc::new(Mutex::new(Pending::default()));
        assert!(take_chunk(&pending, false, 1).is_none());
    }
}
