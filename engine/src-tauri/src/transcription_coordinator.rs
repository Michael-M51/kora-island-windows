use crate::actions::ACTION_MAP;
use crate::audio_toolkit::audio::ReleaseInput;
use crate::managers::audio::AudioRecordingManager;
use log::{debug, error, warn};
use std::sync::atomic::{AtomicU64, Ordering};
use std::sync::mpsc::{self, Sender};
use std::sync::{Arc, Mutex, MutexGuard, OnceLock};
use std::thread;
use std::time::{Duration, Instant};
use tauri::{AppHandle, Manager};

const DEBOUNCE: Duration = Duration::from_millis(30);
const RELEASE_QUIET: Duration = Duration::from_millis(180);
const RELEASE_POLL: Duration = Duration::from_millis(20);
const INPUT_STALL_TIMEOUT: Duration = Duration::from_millis(1500);
const QUIESCE_TIMEOUT: Duration = Duration::from_secs(10);

static INPUT_QUIESCE_OPERATION: OnceLock<Mutex<()>> = OnceLock::new();

fn lock_input_quiesce_operation() -> MutexGuard<'static, ()> {
    INPUT_QUIESCE_OPERATION
        .get_or_init(|| Mutex::new(()))
        .lock()
        .unwrap_or_else(|poisoned| poisoned.into_inner())
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum PttAction {
    Passthrough,
    DeferRelease,
    CancelRelease,
}

struct PendingRelease {
    binding_id: String,
    hotkey_string: String,
    next_check: Instant,
    last_sequence: Option<u64>,
    stalled_at: Instant,
}

impl PendingRelease {
    fn new(binding_id: String, hotkey_string: String, now: Instant) -> Self {
        Self {
            binding_id,
            hotkey_string,
            next_check: now + RELEASE_QUIET,
            last_sequence: None,
            stalled_at: now + INPUT_STALL_TIMEOUT,
        }
    }

    fn should_stop(&mut self, now: Instant, input: Option<ReleaseInput>) -> bool {
        match input {
            Some(ReleaseInput::Quiet) => return true,
            Some(ReleaseInput::Active(seq)) if self.last_sequence != Some(seq) => {
                // Only a stalled microphone times out. Fresh input can continue
                // for as long as the speaker needs after releasing the button.
                self.last_sequence = Some(seq);
                self.stalled_at = now + INPUT_STALL_TIMEOUT;
            }
            _ => {}
        }
        self.next_check = now + RELEASE_POLL;
        now >= self.stalled_at
    }
}

/// Commands processed sequentially by the coordinator thread.
enum Command {
    Input {
        epoch: u64,
        binding_id: String,
        hotkey_string: String,
        is_pressed: bool,
        push_to_talk: bool,
    },
    Cancel {
        recording_was_active: bool,
    },
    ProcessingFinished,
    QuiesceInputs {
        epoch: u64,
        response: Sender<QuiesceReply>,
    },
    ResumeInputs {
        epoch: u64,
    },
}

/// Pipeline lifecycle, owned exclusively by the coordinator thread.
enum Stage {
    Idle,
    Recording {
        binding_id: String,
        push_to_talk: bool,
    },
    Processing,
}

#[derive(Debug, Clone, Copy, PartialEq, Eq)]
enum QuiesceReply {
    Ready,
    Busy,
}

fn accepts_input(command_epoch: u64, worker_epoch: u64) -> bool {
    worker_epoch.is_multiple_of(2) && command_epoch == worker_epoch
}

fn mutation_is_blocked(stage: &Stage, audio_recording: bool) -> bool {
    audio_recording || matches!(stage, Stage::Recording { .. })
}

fn apply_quiesce_barrier(
    stage: &Stage,
    audio_recording: bool,
    current_epoch: u64,
    requested_epoch: u64,
) -> (QuiesceReply, u64) {
    if mutation_is_blocked(stage, audio_recording) {
        (QuiesceReply::Busy, current_epoch)
    } else {
        (QuiesceReply::Ready, requested_epoch)
    }
}

fn effective_push_to_talk(stage: &Stage, binding_id: &str, reported: bool) -> bool {
    match stage {
        Stage::Recording {
            binding_id: active_binding,
            push_to_talk,
        } if active_binding == binding_id => *push_to_talk,
        _ => reported,
    }
}

fn classify_ptt_event(
    pending_release_binding: Option<&str>,
    is_pressed: bool,
    push_to_talk: bool,
    binding_id: &str,
    recording_binding: Option<&str>,
) -> PttAction {
    if !push_to_talk {
        return PttAction::Passthrough;
    }

    if is_pressed {
        if pending_release_binding == Some(binding_id) {
            PttAction::CancelRelease
        } else {
            PttAction::Passthrough
        }
    } else if recording_binding == Some(binding_id) && pending_release_binding.is_none() {
        PttAction::DeferRelease
    } else {
        PttAction::Passthrough
    }
}

/// Serialises all transcription lifecycle events through a single thread
/// to eliminate race conditions between keyboard shortcuts, signals, and
/// the async transcribe-paste pipeline.
pub struct TranscriptionCoordinator {
    tx: Sender<Command>,
    /// Even generations accept shortcut input. Odd generations are a
    /// coordinator-confirmed quiescent window used while native shortcuts are
    /// being replaced or removed.
    input_epoch: Arc<AtomicU64>,
}

/// RAII lease proving the coordinator has drained all earlier shortcut input
/// and will not start another recording until the native shortcut transaction
/// completes.
pub(crate) struct TranscriptionInputQuiesce {
    tx: Sender<Command>,
    input_epoch: Arc<AtomicU64>,
    quiesced_epoch: u64,
    _operation: MutexGuard<'static, ()>,
}

impl Drop for TranscriptionInputQuiesce {
    fn drop(&mut self) {
        let resumed_epoch = self.quiesced_epoch.wrapping_add(1);

        // Queue Resume before publishing the even generation. An input sender
        // that observes the new generation therefore cannot overtake Resume;
        // an older sender remains tagged with a stale generation and is dropped.
        if self
            .tx
            .send(Command::ResumeInputs {
                epoch: resumed_epoch,
            })
            .is_err()
        {
            warn!("Transcription coordinator channel closed while resuming shortcut input");
        }
        self.input_epoch.store(resumed_epoch, Ordering::Release);
    }
}

pub fn is_transcribe_binding(id: &str) -> bool {
    id == "transcribe"
}

impl TranscriptionCoordinator {
    pub fn new(app: AppHandle) -> Self {
        let (tx, rx) = mpsc::channel();
        let input_epoch = Arc::new(AtomicU64::new(0));
        let worker_input_epoch = Arc::clone(&input_epoch);

        thread::spawn(move || loop {
            let result = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
                let mut stage = Stage::Idle;
                let mut last_press: Option<Instant> = None;
                let mut pending_release: Option<PendingRelease> = None;
                let mut accepted_input_epoch = worker_input_epoch.load(Ordering::Acquire);

                loop {
                    let cmd = if let Some(pending) = &mut pending_release {
                        match rx.recv_timeout(
                            pending.next_check.saturating_duration_since(Instant::now()),
                        ) {
                            Ok(cmd) => cmd,
                            Err(mpsc::RecvTimeoutError::Timeout) => {
                                let input = app
                                    .try_state::<Arc<AudioRecordingManager>>()
                                    .and_then(|audio| audio.release_input(RELEASE_QUIET));
                                if !pending.should_stop(Instant::now(), input) {
                                    continue;
                                }
                                if let Some(pending) = pending_release.take() {
                                    if matches!(&stage, Stage::Recording { binding_id, .. } if binding_id == &pending.binding_id)
                                    {
                                        stop(
                                            &app,
                                            &mut stage,
                                            &pending.binding_id,
                                            &pending.hotkey_string,
                                        );
                                    }
                                }
                                continue;
                            }
                            Err(mpsc::RecvTimeoutError::Disconnected) => break,
                        }
                    } else {
                        match rx.recv() {
                            Ok(cmd) => cmd,
                            Err(_) => break,
                        }
                    };

                    match cmd {
                        Command::Input {
                            epoch,
                            binding_id,
                            hotkey_string,
                            is_pressed,
                            push_to_talk,
                        } => {
                            if !accepts_input(epoch, accepted_input_epoch) {
                                debug!(
                                    "Ignoring shortcut input for '{binding_id}' during a shortcut registry transaction"
                                );
                                continue;
                            }

                            // A session's activation mode is fixed at its
                            // accepted press. Settings UI updates and stale
                            // callbacks cannot reinterpret the matching release
                            // as a toggle event and strand recording active.
                            let push_to_talk =
                                effective_push_to_talk(&stage, &binding_id, push_to_talk);
                            let pending_release_binding = pending_release
                                .as_ref()
                                .map(|pending| pending.binding_id.as_str());
                            let recording_binding = match &stage {
                                Stage::Recording { binding_id, .. } => Some(binding_id.as_str()),
                                _ => None,
                            };

                            match classify_ptt_event(
                                pending_release_binding,
                                is_pressed,
                                push_to_talk,
                                &binding_id,
                                recording_binding,
                            ) {
                                PttAction::CancelRelease => {
                                    pending_release = None;
                                    continue;
                                }
                                PttAction::DeferRelease => {
                                    pending_release = Some(PendingRelease::new(
                                        binding_id,
                                        hotkey_string,
                                        Instant::now(),
                                    ));
                                    continue;
                                }
                                PttAction::Passthrough => {}
                            }

                            // Debounce rapid-fire press events (key repeat / double-tap).
                            // Push-to-talk releases may be deferred above to absorb X11 auto-repeat.
                            if is_pressed {
                                let now = Instant::now();
                                if last_press.is_some_and(|t| now.duration_since(t) < DEBOUNCE) {
                                    debug!("Debounced press for '{binding_id}'");
                                    continue;
                                }
                                last_press = Some(now);
                            }

                            if push_to_talk {
                                if is_pressed && matches!(stage, Stage::Idle) {
                                    start(
                                        &app,
                                        &mut stage,
                                        &binding_id,
                                        &hotkey_string,
                                        push_to_talk,
                                    );
                                }
                            } else if is_pressed {
                                match &stage {
                                    Stage::Idle => {
                                        start(
                                            &app,
                                            &mut stage,
                                            &binding_id,
                                            &hotkey_string,
                                            push_to_talk,
                                        );
                                    }
                                    Stage::Recording { binding_id: id, .. }
                                        if id == &binding_id =>
                                    {
                                        stop(&app, &mut stage, &binding_id, &hotkey_string);
                                    }
                                    _ => {
                                        debug!("Ignoring press for '{binding_id}': pipeline busy")
                                    }
                                }
                            }
                        }
                        Command::Cancel {
                            recording_was_active,
                        } => {
                            pending_release = None;
                            // Don't reset during processing — wait for the pipeline to finish.
                            if !matches!(stage, Stage::Processing)
                                && (recording_was_active
                                    || matches!(stage, Stage::Recording { .. }))
                            {
                                stage = Stage::Idle;
                            }
                        }
                        Command::ProcessingFinished => {
                            stage = Stage::Idle;
                        }
                        Command::QuiesceInputs { epoch, response } => {
                            let audio_recording = app
                                .try_state::<Arc<AudioRecordingManager>>()
                                .is_some_and(|manager| manager.is_recording());
                            let (reply, next_epoch) = apply_quiesce_barrier(
                                &stage,
                                audio_recording,
                                accepted_input_epoch,
                                epoch,
                            );
                            // A rejected barrier keeps the old epoch. A
                            // physical PTT Release racing the reply therefore
                            // remains deliverable and can stop recording.
                            accepted_input_epoch = next_epoch;
                            let _ = response.send(reply);
                        }
                        Command::ResumeInputs { epoch } => {
                            accepted_input_epoch = epoch;
                        }
                    }
                }
                debug!("Transcription coordinator exited");
            }));
            match result {
                Ok(()) => break,
                Err(_) => {
                    // Panic payloads can contain dictated text or provider
                    // output, so report only the failed stage.
                    error!("Transcription coordinator panicked; content details were redacted and the worker is recovering");
                    // A panic may have happened after recording started but
                    // before the local stage advanced. Reset the external
                    // pipeline best-effort, then recreate the coordinator's
                    // local state and continue consuming the same channel.
                    let _ = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
                        crate::utils::cancel_current_operation(&app);
                    }));
                    warn!("Transcription coordinator recovered and is accepting shortcuts again");
                }
            }
        });

        Self { tx, input_epoch }
    }

    /// Drain every shortcut input queued before this call and pause subsequent
    /// inputs for the duration of the returned lease. This must be acquired
    /// before the shortcut registry mutex: a drained Press may synchronously
    /// register Cancel while it starts recording.
    pub(crate) fn quiesce_shortcut_inputs(
        &self,
        operation: &str,
    ) -> Result<TranscriptionInputQuiesce, String> {
        let operation_guard = lock_input_quiesce_operation();
        let current_epoch = self.input_epoch.load(Ordering::Acquire);
        if !current_epoch.is_multiple_of(2) {
            return Err(format!(
                "Cannot {operation} while another shortcut update is in progress"
            ));
        }
        let quiesced_epoch = current_epoch.wrapping_add(1);
        let resumed_epoch = quiesced_epoch.wrapping_add(1);
        let (response_tx, response_rx) = mpsc::channel();

        self.tx
            .send(Command::QuiesceInputs {
                epoch: quiesced_epoch,
                response: response_tx,
            })
            .map_err(|_| "Transcription coordinator is unavailable".to_string())?;

        match response_rx.recv_timeout(QUIESCE_TIMEOUT) {
            Ok(QuiesceReply::Ready) => {
                let lease = TranscriptionInputQuiesce {
                    tx: self.tx.clone(),
                    input_epoch: Arc::clone(&self.input_epoch),
                    quiesced_epoch,
                    _operation: operation_guard,
                };
                self.input_epoch.store(quiesced_epoch, Ordering::Release);
                Ok(lease)
            }
            Ok(QuiesceReply::Busy) => Err(format!(
                "Cannot {operation} while a transcription shortcut is starting or recording"
            )),
            Err(error) => {
                // If the coordinator was merely slow, this command follows the
                // timed-out barrier and prevents a late Ready from leaving input
                // quiesced forever.
                let _ = self.tx.send(Command::ResumeInputs {
                    epoch: resumed_epoch,
                });
                Err(format!(
                    "Could not safely pause transcription shortcuts: {error}"
                ))
            }
        }
    }

    /// Send a keyboard/signal input event for a transcribe binding.
    /// For signal-based toggles, use `is_pressed: true` and `push_to_talk: false`.
    pub fn send_input(
        &self,
        binding_id: &str,
        hotkey_string: &str,
        is_pressed: bool,
        push_to_talk: bool,
    ) {
        let epoch = self.input_epoch.load(Ordering::Acquire);
        if self
            .tx
            .send(Command::Input {
                epoch,
                binding_id: binding_id.to_string(),
                hotkey_string: hotkey_string.to_string(),
                is_pressed,
                push_to_talk,
            })
            .is_err()
        {
            warn!("Transcription coordinator channel closed");
        }
    }

    pub fn notify_cancel(&self, recording_was_active: bool) {
        if self
            .tx
            .send(Command::Cancel {
                recording_was_active,
            })
            .is_err()
        {
            warn!("Transcription coordinator channel closed");
        }
    }

    pub fn notify_processing_finished(&self) {
        if self.tx.send(Command::ProcessingFinished).is_err() {
            warn!("Transcription coordinator channel closed");
        }
    }
}

fn start(
    app: &AppHandle,
    stage: &mut Stage,
    binding_id: &str,
    hotkey_string: &str,
    push_to_talk: bool,
) {
    let Some(action) = ACTION_MAP.get(binding_id) else {
        warn!("No action in ACTION_MAP for '{binding_id}'");
        return;
    };
    action.start(app, binding_id, hotkey_string);
    if app
        .try_state::<Arc<AudioRecordingManager>>()
        .is_some_and(|a| a.is_recording())
    {
        *stage = Stage::Recording {
            binding_id: binding_id.to_string(),
            push_to_talk,
        };
    } else {
        debug!("Start for '{binding_id}' did not begin recording; staying idle");
    }
}

fn stop(app: &AppHandle, stage: &mut Stage, binding_id: &str, hotkey_string: &str) {
    let Some(action) = ACTION_MAP.get(binding_id) else {
        warn!("No action in ACTION_MAP for '{binding_id}'");
        return;
    };
    action.stop(app, binding_id, hotkey_string);
    *stage = Stage::Processing;
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn active_input_outlasts_the_old_release_limit() {
        let now = Instant::now();
        let mut pending = PendingRelease::new("transcribe".into(), String::new(), now);
        for seq in 1..=50 {
            let input = Some(ReleaseInput::Active(seq));
            assert!(!pending.should_stop(now + Duration::from_millis(seq * 200), input));
        }
        assert!(pending.should_stop(now + Duration::from_secs(11), Some(ReleaseInput::Quiet)));
    }

    #[test]
    fn stalled_or_missing_microphone_cannot_hold_recording_open() {
        let now = Instant::now();
        let mut pending = PendingRelease::new("transcribe".into(), String::new(), now);
        assert!(!pending.should_stop(now, Some(ReleaseInput::Active(42))));
        assert!(pending.should_stop(now + INPUT_STALL_TIMEOUT, Some(ReleaseInput::Active(42))));
        let mut missing = PendingRelease::new("transcribe".into(), String::new(), now);
        assert!(missing.should_stop(now + INPUT_STALL_TIMEOUT, None));
    }

    #[test]
    fn queued_press_blocks_mutation_without_losing_its_release() {
        let current_epoch = 8;
        let stage = Stage::Recording {
            binding_id: "transcribe".to_string(),
            push_to_talk: true,
        };

        // The FIFO Press has already started recording when the barrier runs.
        let (reply, worker_epoch) =
            apply_quiesce_barrier(&stage, false, current_epoch, current_epoch + 1);
        assert_eq!(reply, QuiesceReply::Busy);
        assert_eq!(worker_epoch, current_epoch);

        // A Release queued while the rejected mutation returns still belongs to
        // the accepted generation and cannot be swallowed by the barrier.
        assert!(accepts_input(current_epoch, worker_epoch));
    }

    #[test]
    fn late_press_cannot_cross_a_successful_mutation_barrier() {
        let current_epoch = 20;
        let (reply, quiesced_epoch) =
            apply_quiesce_barrier(&Stage::Idle, false, current_epoch, current_epoch + 1);
        assert_eq!(reply, QuiesceReply::Ready);

        // Events that raced the barrier carry the old generation; events sent
        // during mutation carry its odd generation. Neither can start audio.
        assert!(!accepts_input(current_epoch, quiesced_epoch));
        assert!(!accepts_input(quiesced_epoch, quiesced_epoch));

        let resumed_epoch = quiesced_epoch + 1;
        assert!(!accepts_input(current_epoch, resumed_epoch));
        assert!(accepts_input(resumed_epoch, resumed_epoch));
    }

    #[test]
    fn ptt_release_uses_mode_latched_when_recording_started() {
        let stage = Stage::Recording {
            binding_id: "transcribe".to_string(),
            push_to_talk: true,
        };

        // The settings UI now reports toggle mode, but this physical session
        // began as PTT and its Release must still stop it.
        let session_mode = effective_push_to_talk(&stage, "transcribe", false);
        assert!(session_mode);
        assert_eq!(
            classify_ptt_event(None, false, session_mode, "transcribe", Some("transcribe")),
            PttAction::DeferRelease
        );
    }

    #[test]
    fn toggle_session_ignores_release_after_reported_mode_changes() {
        let stage = Stage::Recording {
            binding_id: "transcribe".to_string(),
            push_to_talk: false,
        };
        assert!(!effective_push_to_talk(&stage, "transcribe", true));
    }

    #[test]
    fn push_to_talk_release_while_recording_defers_release() {
        assert_eq!(
            classify_ptt_event(None, false, true, "transcribe", Some("transcribe")),
            PttAction::DeferRelease
        );
    }

    #[test]
    fn push_to_talk_press_matching_pending_release_cancels_release() {
        assert_eq!(
            classify_ptt_event(
                Some("transcribe"),
                true,
                true,
                "transcribe",
                Some("transcribe")
            ),
            PttAction::CancelRelease
        );
    }

    #[test]
    fn toggle_mode_press_and_release_pass_through() {
        assert_eq!(
            classify_ptt_event(
                Some("transcribe"),
                true,
                false,
                "transcribe",
                Some("transcribe")
            ),
            PttAction::Passthrough
        );
        assert_eq!(
            classify_ptt_event(None, false, false, "transcribe", Some("transcribe")),
            PttAction::Passthrough
        );
    }

    #[test]
    fn press_for_different_binding_than_pending_release_passes_through() {
        assert_eq!(
            classify_ptt_event(
                Some("transcribe"),
                true,
                true,
                "other_binding",
                Some("transcribe")
            ),
            PttAction::Passthrough
        );
    }

    #[test]
    fn press_matching_pending_release_cancels_without_recording_state() {
        assert_eq!(
            classify_ptt_event(Some("transcribe"), true, true, "transcribe", None),
            PttAction::CancelRelease
        );
    }

    // ---------------------------------------------------------------------
    // Sequence-level regression coverage for issue #1539.
    //
    // Under X11 key auto-repeat, holding a push-to-talk key does not emit one
    // long press. It emits the initial press followed by a stream of
    // synthesized release/press pairs, then a single genuine release on key-up.
    // Before the fix, every synthesized release passed straight through and
    // stopped recording, so holding the key "rapidly toggled" recording on and
    // off. The fix defers each release for a short grace window and cancels it
    // when the matching auto-repeat press arrives.
    //
    // The unit tests above assert `classify_ptt_event` in isolation. The
    // simulator below threads that classifier through the same `pending_release`
    // / `stage` state transitions the coordinator loop performs (lines that
    // handle `Command::Input` and the `recv_timeout` grace expiry), so a whole
    // event burst can be exercised deterministically without a Tauri AppHandle
    // or real timers.
    // ---------------------------------------------------------------------

    const BINDING: &str = "transcribe";

    #[derive(Clone, Copy)]
    enum Ev {
        /// A key-down event (real initial press or a synthesized auto-repeat press).
        Press,
        /// A key-up event (synthesized auto-repeat release or the genuine key-up).
        Release,
        /// The quiet window elapsed with no cancelling press arriving.
        Grace,
    }

    #[derive(Debug, PartialEq, Eq)]
    enum SimStage {
        Idle,
        Recording,
        Processing,
    }

    struct SimResult {
        starts: u32,
        stops: u32,
        stage: SimStage,
    }

    /// Mirror of the coordinator loop's decision logic for a single push-to-talk
    /// binding: it calls the real `classify_ptt_event` and applies the exact same
    /// Defer / Cancel / debounce / start / stop transitions.
    fn simulate(events: &[Ev]) -> SimResult {
        let mut stage = SimStage::Idle;
        let mut pending: Option<String> = None;
        let mut last_press_ms: Option<u64> = None;
        let mut clock_ms: u64 = 0;
        let mut starts = 0u32;
        let mut stops = 0u32;
        let debounce_ms = DEBOUNCE.as_millis() as u64;

        for ev in events {
            // Auto-repeat events arrive a few ms apart, well inside DEBOUNCE.
            clock_ms += 5;

            match ev {
                Ev::Grace => {
                    // Coordinator's `RecvTimeoutError::Timeout` arm: fire the
                    // deferred release iff we are still recording that binding.
                    if let Some(pending_binding) = pending.take() {
                        if stage == SimStage::Recording && pending_binding == BINDING {
                            stage = SimStage::Processing;
                            stops += 1;
                        }
                    }
                }
                Ev::Press | Ev::Release => {
                    let is_pressed = matches!(ev, Ev::Press);
                    let pending_binding = pending.as_deref();
                    let recording_binding = if stage == SimStage::Recording {
                        Some(BINDING)
                    } else {
                        None
                    };

                    match classify_ptt_event(
                        pending_binding,
                        is_pressed,
                        true, // push_to_talk
                        BINDING,
                        recording_binding,
                    ) {
                        PttAction::CancelRelease => {
                            pending = None;
                            continue;
                        }
                        PttAction::DeferRelease => {
                            pending = Some(BINDING.to_string());
                            continue;
                        }
                        PttAction::Passthrough => {}
                    }

                    if is_pressed {
                        if last_press_ms.is_some_and(|t| clock_ms - t < debounce_ms) {
                            continue;
                        }
                        last_press_ms = Some(clock_ms);
                    }

                    if is_pressed && stage == SimStage::Idle {
                        stage = SimStage::Recording;
                        starts += 1;
                    }
                }
            }
        }

        SimResult {
            starts,
            stops,
            stage,
        }
    }

    #[test]
    fn duplicate_release_keeps_recording_until_quiet() {
        let result = simulate(&[Ev::Press, Ev::Release, Ev::Release]);
        assert_eq!(result.stage, SimStage::Recording);
        let result = simulate(&[Ev::Press, Ev::Release, Ev::Release, Ev::Grace]);
        assert_eq!(result.stops, 1);
        assert_eq!(result.stage, SimStage::Processing);
    }

    /// Initial press plus several synthesized release/press pairs, as X11 emits
    /// while a push-to-talk key is held down.
    fn autorepeat_burst() -> Vec<Ev> {
        let mut events = vec![Ev::Press];
        for _ in 0..6 {
            events.push(Ev::Release);
            events.push(Ev::Press);
        }
        events
    }

    /// Regression for #1539: a burst of X11 auto-repeat release/press pairs must
    /// not stop recording. Before the fix the first synthesized release stopped
    /// recording immediately (stops == 1, stage left Recording), which produced
    /// the rapid on/off toggling. With the fix the releases are coalesced and
    /// recording stays continuously active for the whole burst.
    #[test]
    fn x11_autorepeat_burst_does_not_toggle_recording() {
        let result = simulate(&autorepeat_burst());
        assert_eq!(result.starts, 1, "recording should start exactly once");
        assert_eq!(
            result.stops, 0,
            "synthesized auto-repeat releases must not stop recording mid-burst"
        );
        assert_eq!(
            result.stage,
            SimStage::Recording,
            "recording must remain active across the entire auto-repeat burst"
        );
    }

    /// Complements the burst test: once the key is genuinely released and the
    /// grace window elapses with no re-press, recording stops exactly once. This
    /// proves the debounce only coalesces synthesized releases and does not wedge
    /// the coordinator or swallow the real key-up.
    #[test]
    fn genuine_release_after_grace_stops_recording_once() {
        let mut events = autorepeat_burst();
        events.push(Ev::Release); // genuine key-up
        events.push(Ev::Grace); // grace window elapses, no cancelling press
        let result = simulate(&events);
        assert_eq!(result.starts, 1, "recording should start exactly once");
        assert_eq!(
            result.stops, 1,
            "a genuine release should stop recording exactly once"
        );
        assert_eq!(result.stage, SimStage::Processing);
    }
}
