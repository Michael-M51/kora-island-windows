use std::{
    collections::VecDeque,
    io::Error,
    sync::{
        atomic::{AtomicBool, AtomicU32, AtomicU64, AtomicUsize, Ordering},
        mpsc, Arc, Mutex,
    },
    time::{Duration, Instant},
};

use cpal::{
    traits::{DeviceTrait, HostTrait, StreamTrait},
    Device, Sample, SizedSample,
};

use crate::audio_toolkit::{
    audio::{AudioVisualiser, FrameResampler},
    constants,
    vad::{self, VadFrame},
    VoiceActivityDetector,
};

enum Cmd {
    /// Begin capturing. Carries the send timestamp so the consumer can log how
    /// long the command sat in the channel (and how much audio was dropped
    /// before it was seen). The reply is delayed until a real input buffer has
    /// been accepted, so callers cannot announce "ready" while the device is
    /// still warming up.
    Start {
        policy: VadPolicy,
        sent_at: Instant,
        /// Audio callbacks and Start commands share one monotonic timeline.
        /// Only sample callbacks whose sequence is strictly newer than this
        /// boundary belong to this capture.
        capture_after_sequence: u64,
        ready_tx: mpsc::Sender<Result<(), String>>,
    },
    /// Cancel a start whose caller stopped waiting for the first input buffer.
    /// This keeps a late device callback from starting a ghost recording after
    /// the UI has already reported a timeout.
    AbortStart,
    Stop(mpsc::Sender<Result<Vec<f32>, String>>),
    Shutdown,
}

enum AudioChunk {
    Samples { sequence: u64, samples: Vec<f32> },
    EndOfStream,
}

/// A total order shared by callback entry and capture start. Claiming the
/// sample sequence at callback entry (before format conversion) means a
/// callback already in flight when Start is issued remains unambiguously
/// pre-start, even if it does not reach the queue until later.
struct AudioTimeline {
    next_sequence: AtomicU64,
    start_publication_in_flight: AtomicBool,
    pending_start_after_sequence: AtomicU64,
    /// Serialize the boundary claim with command publication so concurrent
    /// callers cannot publish Start commands in the opposite order.
    start_lock: Mutex<()>,
}

const NO_PENDING_START_SEQUENCE: u64 = u64::MAX;

impl AudioTimeline {
    fn new() -> Self {
        Self {
            next_sequence: AtomicU64::new(0),
            start_publication_in_flight: AtomicBool::new(false),
            pending_start_after_sequence: AtomicU64::new(NO_PENDING_START_SEQUENCE),
            start_lock: Mutex::new(()),
        }
    }

    fn claim_sequence(&self) -> u64 {
        self.next_sequence
            .fetch_update(Ordering::AcqRel, Ordering::Acquire, |sequence| {
                sequence.checked_add(1)
            })
            .expect("audio callback sequence exhausted")
    }

    fn begin_start_publication(&self) -> u64 {
        self.start_publication_in_flight
            .store(true, Ordering::Release);
        let boundary = self.claim_sequence();
        self.pending_start_after_sequence
            .store(boundary, Ordering::Release);
        boundary
    }

    fn finish_start_publication(&self, boundary: u64, published: bool) {
        if !published {
            let _ = self.pending_start_after_sequence.compare_exchange(
                boundary,
                NO_PENDING_START_SEQUENCE,
                Ordering::AcqRel,
                Ordering::Acquire,
            );
        }
        self.start_publication_in_flight
            .store(false, Ordering::Release);
    }

    fn mark_start_received(&self, boundary: u64) {
        let _ = self.pending_start_after_sequence.compare_exchange(
            boundary,
            NO_PENDING_START_SEQUENCE,
            Ordering::AcqRel,
            Ordering::Acquire,
        );
    }

    fn sample_may_belong_to_unreceived_start(&self, sample_sequence: u64) -> bool {
        if self.start_publication_in_flight.load(Ordering::Acquire) {
            return true;
        }
        let boundary = self.pending_start_after_sequence.load(Ordering::Acquire);
        boundary != NO_PENDING_START_SEQUENCE && sample_sequence > boundary
    }
}

/// Maximum number of device-rate audio buffers waiting for the consumer.
/// One additional channel slot is reserved exclusively for EndOfStream, so a
/// full sample backlog can never strand Stop without its completion marker.
const SAMPLE_QUEUE_CAPACITY: usize = 256;

#[derive(Debug, PartialEq, Eq)]
enum SampleEnqueueResult {
    Enqueued,
    DroppedFull,
    Disconnected,
}

#[derive(Debug, Default, PartialEq, Eq)]
struct AudioQueueReport {
    dropped_chunks: u64,
    dropped_samples: u64,
    end_of_stream_retries: u64,
}

struct AudioQueueStats {
    sample_capacity: usize,
    queued_sample_chunks: AtomicUsize,
    dropped_chunks: AtomicU64,
    dropped_samples: AtomicU64,
    /// Never reset: Stop can still detect a post-start overflow when its
    /// counter was observed/reset by the consumer while processing Start.
    latest_dropped_sample_sequence: AtomicU64,
    end_of_stream_retries: AtomicU64,
}

impl AudioQueueStats {
    fn new(sample_capacity: usize) -> Self {
        Self {
            sample_capacity,
            queued_sample_chunks: AtomicUsize::new(0),
            dropped_chunks: AtomicU64::new(0),
            dropped_samples: AtomicU64::new(0),
            latest_dropped_sample_sequence: AtomicU64::new(0),
            end_of_stream_retries: AtomicU64::new(0),
        }
    }

    fn try_reserve_sample_slot(&self) -> bool {
        self.queued_sample_chunks
            .fetch_update(Ordering::Relaxed, Ordering::Relaxed, |queued| {
                (queued < self.sample_capacity).then_some(queued + 1)
            })
            .is_ok()
    }

    fn release_sample_slot(&self) {
        let released = self.queued_sample_chunks.fetch_update(
            Ordering::Relaxed,
            Ordering::Relaxed,
            |queued| queued.checked_sub(1),
        );
        debug_assert!(released.is_ok(), "audio queue sample count underflow");
    }

    fn record_sample_drop(&self, sequence: u64, sample_count: usize) {
        self.dropped_chunks.fetch_add(1, Ordering::Relaxed);
        self.dropped_samples
            .fetch_add(sample_count as u64, Ordering::Relaxed);
        self.latest_dropped_sample_sequence
            .fetch_max(sequence, Ordering::Release);
    }

    fn samples_dropped_after(&self, sequence: u64) -> bool {
        self.latest_dropped_sample_sequence.load(Ordering::Acquire) > sequence
    }

    fn take_report(&self) -> AudioQueueReport {
        AudioQueueReport {
            dropped_chunks: self.dropped_chunks.swap(0, Ordering::Relaxed),
            dropped_samples: self.dropped_samples.swap(0, Ordering::Relaxed),
            end_of_stream_retries: self.end_of_stream_retries.swap(0, Ordering::Relaxed),
        }
    }
}

struct AudioQueueProducer {
    tx: mpsc::SyncSender<AudioChunk>,
    stats: Arc<AudioQueueStats>,
    timeline: Arc<AudioTimeline>,
}

impl AudioQueueProducer {
    /// Copy and enqueue one mono buffer without ever blocking the audio callback.
    /// The capacity reservation happens before allocation, so overload drops do
    /// only atomic bookkeeping on the real-time thread.
    #[cfg(test)]
    fn try_send_samples(&self, samples: &[f32]) -> SampleEnqueueResult {
        let sequence = self.timeline.claim_sequence();
        self.try_send_samples_with_sequence(sequence, samples)
    }

    fn try_send_samples_with_sequence(
        &self,
        sequence: u64,
        samples: &[f32],
    ) -> SampleEnqueueResult {
        if !self.stats.try_reserve_sample_slot() {
            self.stats.record_sample_drop(sequence, samples.len());
            return SampleEnqueueResult::DroppedFull;
        }

        match self.tx.try_send(AudioChunk::Samples {
            sequence,
            samples: samples.to_vec(),
        }) {
            Ok(()) => SampleEnqueueResult::Enqueued,
            Err(mpsc::TrySendError::Full(AudioChunk::Samples { samples, .. })) => {
                self.stats.release_sample_slot();
                self.stats.record_sample_drop(sequence, samples.len());
                SampleEnqueueResult::DroppedFull
            }
            Err(mpsc::TrySendError::Disconnected(AudioChunk::Samples { .. })) => {
                self.stats.release_sample_slot();
                SampleEnqueueResult::Disconnected
            }
            // This sender only constructs Samples above.
            Err(mpsc::TrySendError::Full(AudioChunk::EndOfStream))
            | Err(mpsc::TrySendError::Disconnected(AudioChunk::EndOfStream)) => unreachable!(),
        }
    }

    /// EndOfStream uses the channel's reserved control slot. Full is still
    /// handled defensively: returning false makes the cpal callback retry on
    /// its next invocation rather than silently losing the stop marker.
    fn try_send_end_of_stream(&self) -> bool {
        match self.tx.try_send(AudioChunk::EndOfStream) {
            Ok(()) => true,
            Err(mpsc::TrySendError::Full(AudioChunk::EndOfStream)) => {
                self.stats
                    .end_of_stream_retries
                    .fetch_add(1, Ordering::Relaxed);
                false
            }
            Err(mpsc::TrySendError::Disconnected(AudioChunk::EndOfStream)) => true,
            // This sender only constructs EndOfStream above.
            Err(mpsc::TrySendError::Full(AudioChunk::Samples { .. }))
            | Err(mpsc::TrySendError::Disconnected(AudioChunk::Samples { .. })) => unreachable!(),
        }
    }

    /// Deliver one marker for each Stop generation. A generation advances even
    /// if the callback never observed the brief running state between two fast
    /// recording cycles, avoiding a stale `eos_sent` latch. Failed delivery is
    /// left unacknowledged so the next callback retries it.
    fn ensure_end_of_stream(&self, requested_generation: u64, sent_generation: &mut u64) -> bool {
        if requested_generation == 0 || requested_generation == *sent_generation {
            return true;
        }
        if self.try_send_end_of_stream() {
            *sent_generation = requested_generation;
            true
        } else {
            false
        }
    }
}

struct AudioQueueConsumer {
    rx: mpsc::Receiver<AudioChunk>,
    stats: Arc<AudioQueueStats>,
    timeline: Arc<AudioTimeline>,
}

impl AudioQueueConsumer {
    fn mark_dequeued(&self, chunk: &AudioChunk) {
        if matches!(chunk, AudioChunk::Samples { .. }) {
            self.stats.release_sample_slot();
        }
    }

    fn recv_timeout(&self, timeout: Duration) -> Result<AudioChunk, mpsc::RecvTimeoutError> {
        let chunk = self.rx.recv_timeout(timeout)?;
        self.mark_dequeued(&chunk);
        Ok(chunk)
    }

    fn take_report(&self) -> AudioQueueReport {
        self.stats.take_report()
    }

    fn samples_dropped_after(&self, sequence: u64) -> bool {
        self.stats.samples_dropped_after(sequence)
    }

    fn sample_may_belong_to_unreceived_start(&self, sequence: u64) -> bool {
        self.timeline
            .sample_may_belong_to_unreceived_start(sequence)
    }

    /// Remove queued control markers and leading samples captured on or before
    /// Start's timeline boundary. The first provably post-start sample remains
    /// in `pending`; later arrivals are filtered by the same sequence check in
    /// the normal consumer path.
    fn discard_pre_start_backlog(
        &self,
        pending: &mut Option<AudioChunk>,
        capture_after_sequence: u64,
    ) -> usize {
        let mut discarded_samples = 0;
        loop {
            let discard_pending = match pending.as_ref() {
                Some(AudioChunk::Samples { sequence, .. }) => *sequence <= capture_after_sequence,
                // A marker already queued when Start is processed belongs to
                // an older stop generation and must not terminate this one.
                Some(AudioChunk::EndOfStream) => true,
                None => false,
            };

            if discard_pending && matches!(pending.take(), Some(AudioChunk::Samples { .. })) {
                discarded_samples += 1;
            }

            if pending.is_some() {
                break;
            }

            match self.rx.try_recv() {
                Ok(chunk) => {
                    self.mark_dequeued(&chunk);
                    *pending = Some(chunk);
                }
                Err(mpsc::TryRecvError::Empty | mpsc::TryRecvError::Disconnected) => break,
            }
        }
        discarded_samples
    }
}

fn bounded_audio_queue(sample_capacity: usize) -> (AudioQueueProducer, AudioQueueConsumer) {
    // The extra slot is never used by samples; see try_reserve_sample_slot.
    let channel_capacity = sample_capacity
        .checked_add(1)
        .expect("audio queue capacity overflow");
    let (tx, rx) = mpsc::sync_channel(channel_capacity);
    let stats = Arc::new(AudioQueueStats::new(sample_capacity));
    let timeline = Arc::new(AudioTimeline::new());
    (
        AudioQueueProducer {
            tx,
            stats: Arc::clone(&stats),
            timeline: Arc::clone(&timeline),
        },
        AudioQueueConsumer {
            rx,
            stats,
            timeline,
        },
    )
}

#[derive(Clone)]
struct StreamErrorNotifier {
    tx: mpsc::SyncSender<String>,
    unhealthy: Arc<AtomicBool>,
    reported: Arc<AtomicBool>,
}

impl StreamErrorNotifier {
    /// CPAL may invoke this on a backend-owned thread. Publish at most the first
    /// failure without blocking; the shared flag lets callers reject the stale
    /// stream immediately while the worker tears itself down.
    fn notify(&self, message: String) {
        if self
            .reported
            .compare_exchange(false, true, Ordering::AcqRel, Ordering::Acquire)
            .is_ok()
        {
            // Capacity is one and only the successful compare_exchange sends.
            // Disconnection means the consumer has already exited.
            let _ = self.tx.try_send(message);
            // Publish health last: an Acquire reader that sees this flag can
            // also receive the already-published diagnostic without a race.
            self.unhealthy.store(true, Ordering::Release);
        }
    }
}

struct StreamErrorMonitor {
    rx: mpsc::Receiver<String>,
    unhealthy: Arc<AtomicBool>,
}

impl StreamErrorMonitor {
    fn take_if_unhealthy(&self) -> Option<String> {
        if !self.unhealthy.load(Ordering::Acquire) {
            return None;
        }
        Some(
            self.rx
                .try_recv()
                .unwrap_or_else(|_| "audio backend reported an unknown stream error".to_string()),
        )
    }
}

fn stream_error_signal(unhealthy: Arc<AtomicBool>) -> (StreamErrorNotifier, StreamErrorMonitor) {
    let (tx, rx) = mpsc::sync_channel(1);
    let reported = Arc::new(AtomicBool::new(false));
    (
        StreamErrorNotifier {
            tx,
            unhealthy: Arc::clone(&unhealthy),
            reported,
        },
        StreamErrorMonitor { rx, unhealthy },
    )
}

struct StreamCallbackControl {
    stop_flag: Arc<AtomicBool>,
    stop_generation: Arc<AtomicU64>,
    stream_error_tx: StreamErrorNotifier,
    /// Linear input gain, stored as `f32::to_bits`, so the slider can retune a
    /// live stream without rebuilding it. The decibel-to-linear conversion
    /// happens on the settings thread; the audio callback only ever loads a
    /// value and multiplies.
    input_gain: Arc<AtomicU32>,
}

fn report_audio_queue_overflow(queue: &AudioQueueConsumer, context: &str) {
    let report = queue.take_report();
    log_audio_queue_report(&report, context);
}

fn log_audio_queue_report(report: &AudioQueueReport, context: &str) {
    if report.dropped_chunks > 0 {
        log::warn!(
            "Audio queue overflow {context}: dropped {} chunks ({} device-rate samples); capture callback remained nonblocking",
            report.dropped_chunks,
            report.dropped_samples
        );
    }
    if report.end_of_stream_retries > 0 {
        log::warn!(
            "Audio queue retried EndOfStream {} time(s) {context}",
            report.end_of_stream_retries
        );
    }
}

fn complete_capture(
    samples: Vec<f32>,
    report: &AudioQueueReport,
    capture_overflowed: bool,
) -> Result<Vec<f32>, String> {
    if capture_overflowed {
        let dropped = if report.dropped_chunks > 0 {
            report.dropped_chunks.to_string()
        } else {
            "one or more".to_string()
        };
        Err(format!(
            "Audio capture overloaded and dropped {dropped} buffer(s); the partial recording was discarded"
        ))
    } else {
        Ok(samples)
    }
}

const WORKER_INIT_TIMEOUT: Duration = Duration::from_secs(5);
const CAPTURE_READY_TIMEOUT: Duration = Duration::from_secs(5);
const STOP_RESPONSE_TIMEOUT: Duration = Duration::from_secs(5);
const WORKER_SHUTDOWN_TIMEOUT: Duration = Duration::from_secs(3);

#[derive(Clone, Copy)]
struct ConsumerTiming {
    command_poll_interval: Duration,
    end_of_stream_timeout: Duration,
}

const DEFAULT_CONSUMER_TIMING: ConsumerTiming = ConsumerTiming {
    // Commands used to be read only when an audio callback arrived. A short
    // tick keeps Stop/Shutdown live when WASAPI or a disconnected device stops
    // producing callbacks.
    command_poll_interval: Duration::from_millis(100),
    end_of_stream_timeout: Duration::from_secs(2),
};

enum SamplePoll<T> {
    Item(T),
    Idle,
    Disconnected,
}

struct ConsumerPoll<S, C> {
    sample: SamplePoll<S>,
    commands: Vec<C>,
    command_disconnected: bool,
}

fn drain_commands<C>(cmd_rx: &mpsc::Receiver<C>, commands: &mut Vec<C>) -> bool {
    loop {
        match cmd_rx.try_recv() {
            Ok(command) => commands.push(command),
            Err(mpsc::TryRecvError::Empty) => return false,
            Err(mpsc::TryRecvError::Disconnected) => return true,
        }
    }
}

fn wait_for_commands<C>(cmd_rx: &mpsc::Receiver<C>, timeout: Duration) -> (Vec<C>, bool) {
    let mut commands = Vec::new();
    let mut disconnected = drain_commands(cmd_rx, &mut commands);
    if commands.is_empty() && !disconnected {
        match cmd_rx.recv_timeout(timeout) {
            Ok(command) => commands.push(command),
            Err(mpsc::RecvTimeoutError::Timeout) => {}
            Err(mpsc::RecvTimeoutError::Disconnected) => disconnected = true,
        }
        disconnected |= drain_commands(cmd_rx, &mut commands);
    }
    (commands, disconnected)
}

/// Poll both unselectable std mpsc channels without making commands depend on
/// sample delivery. Commands are drained before and after the bounded sample
/// wait, and any sample already in flight is returned alongside them so Start
/// and Stop can account for it rather than dropping it.
fn poll_consumer_channels<S, C>(
    sample_rx: &mpsc::Receiver<S>,
    cmd_rx: &mpsc::Receiver<C>,
    timeout: Duration,
) -> ConsumerPoll<S, C> {
    let mut commands = Vec::new();
    let mut command_disconnected = drain_commands(cmd_rx, &mut commands);
    let sample = if commands.is_empty() {
        match sample_rx.recv_timeout(timeout) {
            Ok(sample) => SamplePoll::Item(sample),
            Err(mpsc::RecvTimeoutError::Timeout) => SamplePoll::Idle,
            Err(mpsc::RecvTimeoutError::Disconnected) => SamplePoll::Disconnected,
        }
    } else {
        match sample_rx.try_recv() {
            Ok(sample) => SamplePoll::Item(sample),
            Err(mpsc::TryRecvError::Empty) => SamplePoll::Idle,
            Err(mpsc::TryRecvError::Disconnected) => SamplePoll::Disconnected,
        }
    };
    command_disconnected |= drain_commands(cmd_rx, &mut commands);

    ConsumerPoll {
        sample,
        commands,
        command_disconnected,
    }
}

/// Join on a helper rather than the caller so a blocked cpal stream destructor
/// cannot freeze shutdown forever. Returns whether the worker finished within
/// the bound; on timeout the small reaper thread remains detached.
fn join_worker_with_timeout(worker: std::thread::JoinHandle<()>, timeout: Duration) -> bool {
    let (done_tx, done_rx) = mpsc::sync_channel(1);
    std::thread::spawn(move || {
        let _ = worker.join();
        let _ = done_tx.send(());
    });
    done_rx.recv_timeout(timeout).is_ok()
}

/// How 16 kHz mono frames should be filtered for one recording session.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub enum VadPolicy {
    /// Bypass VAD and forward every frame.
    Disabled,
    /// Current offline-tuned VAD profile.
    Offline,
    /// VAD profile with a longer post-speech tail for streaming-capable models.
    Streaming,
}

/// A single VAD engine plus the two hangover-tail lengths its smoothing wrapper
/// should use. The offline and streaming policies are never active
/// concurrently, so one detector is reconfigured per session (see `Cmd::Start`)
/// rather than kept as two resident engines.
#[derive(Clone)]
struct VadConfig {
    detector: Arc<Mutex<Box<dyn vad::VoiceActivityDetector>>>,
    offline_hangover_frames: usize,
    streaming_hangover_frames: usize,
}

impl VadConfig {
    /// Post-speech hangover tail (in 30 ms frames) for the given policy.
    /// `Disabled` never reaches the detector, so it maps to the offline value.
    fn hangover_for(&self, policy: VadPolicy) -> usize {
        match policy {
            VadPolicy::Streaming => self.streaming_hangover_frames,
            VadPolicy::Offline | VadPolicy::Disabled => self.offline_hangover_frames,
        }
    }
}

/// Callback invoked with each 16 kHz mono frame that passes the active capture
/// policy while recording. Used to feed a live streaming transcription as audio arrives.
pub type AudioFrameCallback = Arc<dyn Fn(&[f32]) + Send + Sync + 'static>;

fn track_quiet_samples(quiet_samples: &AtomicU64, frame: &[f32], voice: Option<bool>) {
    const QUIET_POWER: f32 = 0.000_031_623; // -45 dBFS mean square.

    // Fall back to level only when detection is disabled or failed.
    let active = voice.unwrap_or_else(|| {
        let energy: f32 = frame.iter().map(|sample| sample * sample).sum();
        energy >= QUIET_POWER * frame.len() as f32
    });
    if !active {
        quiet_samples.fetch_add(frame.len() as u64, Ordering::Relaxed);
    } else {
        quiet_samples.store(0, Ordering::Relaxed);
    }
}

pub struct AudioRecorder {
    device: Option<Device>,
    cmd_tx: Option<mpsc::Sender<Cmd>>,
    audio_timeline: Option<Arc<AudioTimeline>>,
    worker_handle: Option<std::thread::JoinHandle<()>>,
    /// Set directly by CPAL's stream-error callback. Keeping this outside the
    /// worker handle closes the race where the next start arrives before the
    /// consumer thread has finished unwinding.
    stream_unhealthy: Option<Arc<AtomicBool>>,
    vad: Option<VadConfig>,
    level_cb: Option<Arc<dyn Fn(Vec<f32>) + Send + Sync + 'static>>,
    audio_cb: Option<AudioFrameCallback>,
    /// Which input channel to use. None = average all (original behavior).
    selected_channel: Option<usize>,
    /// Linear input gain as `f32::to_bits`, shared with the live capture
    /// callback so the setting can change mid-stream. See
    /// [`crate::audio_toolkit::audio::apply_gain`].
    input_gain: Arc<AtomicU32>,
    /// Milliseconds of audio to retain ahead of a capture. Shared with the
    /// consumer so the setting applies without reopening the device.
    pre_roll_ms: Arc<AtomicU64>,
    quiet_samples: Arc<AtomicU64>,
    /// Preferred stream config cached per device name. The two HAL property
    /// queries in `get_preferred_config` cost ~40-85ms per open (worse on
    /// USB/Bluetooth), which lands on the keypress->capture path in on-demand
    /// mode. Keyed by name so a system-default change misses naturally;
    /// cleared whenever an open fails so a stale rate/format self-heals on the
    /// caller's retry.
    config_cache: Arc<Mutex<Option<(String, cpal::SupportedStreamConfig)>>>,
}

impl AudioRecorder {
    pub fn new() -> Result<Self, Box<dyn std::error::Error>> {
        Ok(AudioRecorder {
            device: None,
            cmd_tx: None,
            audio_timeline: None,
            worker_handle: None,
            stream_unhealthy: None,
            vad: None,
            level_cb: None,
            audio_cb: None,
            selected_channel: None,
            input_gain: Arc::new(AtomicU32::new(1.0f32.to_bits())),
            pre_roll_ms: Arc::new(AtomicU64::new(0)),
            quiet_samples: Arc::new(AtomicU64::new(0)),
            config_cache: Arc::new(Mutex::new(None)),
        })
    }

    pub(crate) fn release_input(&self, duration: Duration) -> Option<super::ReleaseInput> {
        let timeline = self.audio_timeline.as_ref()?;
        let samples = self.quiet_samples.load(Ordering::Relaxed);
        let quiet = u128::from(samples) * 1000
            >= duration.as_millis() * u128::from(constants::WHISPER_SAMPLE_RATE);
        Some(if quiet {
            super::ReleaseInput::Quiet
        } else {
            super::ReleaseInput::Active(timeline.next_sequence.load(Ordering::Acquire))
        })
    }

    /// Retain this many milliseconds of audio ahead of each capture.
    ///
    /// Only has an effect while the stream stays open between recordings
    /// (always-on microphone mode). On demand there is no earlier audio to
    /// keep, because the device was not running. `0` disables it.
    ///
    /// Safe to call while a stream is running: the consumer reads it per chunk.
    pub fn set_pre_roll_ms(&self, ms: u64) {
        self.pre_roll_ms.store(ms, Ordering::Relaxed);
    }

    pub fn with_pre_roll_ms(self, ms: u64) -> Self {
        self.set_pre_roll_ms(ms);
        self
    }

    /// Set the software input gain in decibels. `0.0` is a bypass.
    ///
    /// Safe to call while a stream is running: the capture callback reads the
    /// converted linear value on its next block, so the slider retunes live
    /// rather than forcing the device to reopen.
    pub fn set_input_gain_db(&self, gain_db: f32) {
        let linear = super::db_to_linear(gain_db);
        self.input_gain.store(linear.to_bits(), Ordering::Relaxed);
    }

    pub fn with_input_gain_db(self, gain_db: f32) -> Self {
        self.set_input_gain_db(gain_db);
        self
    }

    /// Attach a single VAD engine, reconfigured per session for the offline vs
    /// streaming hangover tail. The two policies are mutually exclusive within a
    /// recording, so one engine covers both instead of two resident instances.
    pub fn with_vad(
        mut self,
        detector: Box<dyn VoiceActivityDetector>,
        offline_hangover_frames: usize,
        streaming_hangover_frames: usize,
    ) -> Self {
        self.vad = Some(VadConfig {
            detector: Arc::new(Mutex::new(detector)),
            offline_hangover_frames,
            streaming_hangover_frames,
        });
        self
    }

    pub fn with_level_callback<F>(mut self, cb: F) -> Self
    where
        F: Fn(Vec<f32>) + Send + Sync + 'static,
    {
        self.level_cb = Some(Arc::new(cb));
        self
    }

    /// Register a callback that receives real-time 16 kHz frames after the active
    /// VAD policy has been applied. Frames arrive in real time, in order, on the
    /// recorder's consumer thread — keep the callback cheap (e.g. forward to a
    /// channel) so it never stalls capture.
    pub fn with_audio_callback<F>(mut self, cb: F) -> Self
    where
        F: Fn(&[f32]) + Send + Sync + 'static,
    {
        self.audio_cb = Some(Arc::new(cb));
        self
    }

    pub fn with_selected_channel(mut self, channel: Option<u16>) -> Self {
        self.set_selected_channel(channel);
        self
    }

    pub fn set_selected_channel(&mut self, channel: Option<u16>) {
        self.selected_channel = channel.map(usize::from);
    }

    pub fn open(&mut self, device: Option<Device>) -> Result<(), Box<dyn std::error::Error>> {
        if self.worker_handle.is_some() {
            if !self.is_capture_worker_dead() {
                return Ok(()); // already open
            }
            // The worker exited on its own (see `is_capture_worker_dead`). Reap
            // it so we rebuild the stream below instead of handing the caller
            // back a recorder whose channels are already closed.
            log::warn!("Capture worker exited; rebuilding microphone stream");
            let _ = self.close();
        }

        let (sample_tx, sample_queue) = bounded_audio_queue(SAMPLE_QUEUE_CAPACITY);
        let audio_timeline = Arc::clone(&sample_tx.timeline);
        let (cmd_tx, cmd_rx) = mpsc::channel::<Cmd>();
        let (init_tx, init_rx) = mpsc::sync_channel::<Result<(), String>>(1);
        let stream_unhealthy = Arc::new(AtomicBool::new(false));
        let (stream_error_tx, stream_error_rx) = stream_error_signal(Arc::clone(&stream_unhealthy));
        let stream_unhealthy_for_worker = Arc::clone(&stream_unhealthy);

        let host = crate::audio_toolkit::get_cpal_host();
        let device = match device {
            Some(dev) => dev,
            None => host
                .default_input_device()
                .ok_or_else(|| Error::new(std::io::ErrorKind::NotFound, "No input device found"))?,
        };

        let thread_device = device.clone();
        let vad = self.vad.clone();
        // Move the optional level callback into the worker thread
        let level_cb = self.level_cb.clone();
        // Move the optional real-time audio frame callback into the worker thread
        let audio_cb = self.audio_cb.clone();
        let selected_channel = self.selected_channel;
        let input_gain_for_stream = Arc::clone(&self.input_gain);
        let quiet_samples = Arc::clone(&self.quiet_samples);
        let pre_roll_for_consumer = Arc::clone(&self.pre_roll_ms);
        let config_cache = Arc::clone(&self.config_cache);

        let worker = std::thread::spawn(move || {
            let stop_flag = Arc::new(AtomicBool::new(false));
            let stop_flag_for_stream = stop_flag.clone();
            let stop_generation = Arc::new(AtomicU64::new(0));
            let stop_generation_for_stream = Arc::clone(&stop_generation);
            let stream_callback_control = StreamCallbackControl {
                stop_flag: stop_flag_for_stream,
                stop_generation: stop_generation_for_stream,
                stream_error_tx,
                input_gain: input_gain_for_stream,
            };
            let init_result = (|| -> Result<(cpal::Stream, u32), String> {
                let config_started = Instant::now();
                let device_name = thread_device.name().unwrap_or_default();
                let cached_config = config_cache
                    .lock()
                    .unwrap()
                    .as_ref()
                    .filter(|(name, _)| !device_name.is_empty() && *name == device_name)
                    .map(|(_, cfg)| cfg.clone());
                let config_was_cached = cached_config.is_some();
                let config = match cached_config {
                    Some(cfg) => cfg,
                    None => AudioRecorder::get_preferred_config(&thread_device)
                        .map_err(|e| format!("Failed to fetch preferred config: {e}"))?,
                };
                let config_elapsed = config_started.elapsed();

                let sample_rate = config.sample_rate().0;
                let channels = config.channels() as usize;

                log::info!(
                    "Using device: {:?}\nSample rate: {}\nChannels: {}\nFormat: {:?}",
                    thread_device.name(),
                    sample_rate,
                    channels,
                    config.sample_format()
                );

                if let Some(channel) = selected_channel {
                    if channel < channels {
                        log::info!("Using selected input channel: {}", channel + 1);
                    } else {
                        log::warn!(
                            "Selected input channel {} is out of range for a {}-channel device; averaging all channels instead",
                            channel + 1,
                            channels
                        );
                    }
                } else {
                    log::info!("Averaging all {} input channels", channels);
                }

                let build_started = Instant::now();
                let stream = match config.sample_format() {
                    cpal::SampleFormat::U8 => AudioRecorder::build_stream::<u8>(
                        &thread_device,
                        &config,
                        sample_tx,
                        channels,
                        selected_channel,
                        stream_callback_control,
                    )
                    .map_err(|e| format!("Failed to build input stream: {e}"))?,
                    cpal::SampleFormat::I8 => AudioRecorder::build_stream::<i8>(
                        &thread_device,
                        &config,
                        sample_tx,
                        channels,
                        selected_channel,
                        stream_callback_control,
                    )
                    .map_err(|e| format!("Failed to build input stream: {e}"))?,
                    cpal::SampleFormat::I16 => AudioRecorder::build_stream::<i16>(
                        &thread_device,
                        &config,
                        sample_tx,
                        channels,
                        selected_channel,
                        stream_callback_control,
                    )
                    .map_err(|e| format!("Failed to build input stream: {e}"))?,
                    cpal::SampleFormat::I32 => AudioRecorder::build_stream::<i32>(
                        &thread_device,
                        &config,
                        sample_tx,
                        channels,
                        selected_channel,
                        stream_callback_control,
                    )
                    .map_err(|e| format!("Failed to build input stream: {e}"))?,
                    cpal::SampleFormat::F32 => AudioRecorder::build_stream::<f32>(
                        &thread_device,
                        &config,
                        sample_tx,
                        channels,
                        selected_channel,
                        stream_callback_control,
                    )
                    .map_err(|e| format!("Failed to build input stream: {e}"))?,
                    sample_format => {
                        return Err(format!("Unsupported sample format: {sample_format:?}"));
                    }
                };
                let build_elapsed = build_started.elapsed();

                let play_started = Instant::now();
                stream
                    .play()
                    .map_err(|e| format!("Failed to start microphone stream: {e}"))?;
                log::debug!(
                    "mic worker init: fetch_config={:?} (cached={}) build_stream={:?} play={:?}",
                    config_elapsed,
                    config_was_cached,
                    build_elapsed,
                    play_started.elapsed()
                );

                // The device accepted this config; remember it so the next
                // open skips the HAL property queries entirely.
                if !config_was_cached && !device_name.is_empty() {
                    *config_cache.lock().unwrap() = Some((device_name, config));
                }

                Ok((stream, sample_rate))
            })();

            match init_result {
                Ok((stream, sample_rate)) => {
                    let _ = init_tx.send(Ok(()));
                    // Timestamp for the play()-returned -> first-samples gap the
                    // init handshake can't see (hardware dependent).
                    let stream_running_at = Instant::now();
                    // Keep the stream alive while we process samples.
                    run_consumer(
                        sample_rate,
                        vad,
                        sample_queue,
                        cmd_rx,
                        level_cb,
                        audio_cb,
                        stop_flag,
                        stop_generation,
                        stream_error_rx,
                        stream_running_at,
                        DEFAULT_CONSUMER_TIMING,
                        pre_roll_for_consumer,
                        quiet_samples,
                    );
                    if stream_unhealthy_for_worker.load(Ordering::Acquire) {
                        // Device invalidation can also make a formerly valid
                        // cached format stale. Force the rebuilt stream to ask
                        // the backend for a fresh config.
                        *config_cache.lock().unwrap() = None;
                    }
                    drop(stream);
                }
                Err(error_message) => {
                    // A failed open may mean the cached config went stale
                    // (device re-plugged, rate/format changed in the OS).
                    // Drop it so the next attempt re-queries the device.
                    *config_cache.lock().unwrap() = None;
                    log::error!("{error_message}");
                    let _ = init_tx.send(Err(error_message));
                }
            }
        });

        match init_rx.recv_timeout(WORKER_INIT_TIMEOUT) {
            Ok(Ok(())) => {
                if stream_unhealthy.load(Ordering::Acquire) {
                    drop(cmd_tx);
                    if !join_worker_with_timeout(worker, WORKER_SHUTDOWN_TIMEOUT) {
                        log::warn!(
                            "Microphone stream failed during startup and its worker did not exit within {:?}",
                            WORKER_SHUTDOWN_TIMEOUT
                        );
                    }
                    return Err(Box::new(Error::new(
                        std::io::ErrorKind::BrokenPipe,
                        "Microphone input stream failed during startup",
                    )));
                }
                self.device = Some(device);
                self.cmd_tx = Some(cmd_tx);
                self.audio_timeline = Some(audio_timeline);
                self.worker_handle = Some(worker);
                self.stream_unhealthy = Some(stream_unhealthy);
                Ok(())
            }
            Ok(Err(error_message)) => {
                drop(cmd_tx);
                if !join_worker_with_timeout(worker, WORKER_SHUTDOWN_TIMEOUT) {
                    log::warn!(
                        "Failed microphone init worker did not exit within {:?}; detaching it",
                        WORKER_SHUTDOWN_TIMEOUT
                    );
                }
                let kind = if is_microphone_access_denied(&error_message) {
                    std::io::ErrorKind::PermissionDenied
                } else {
                    std::io::ErrorKind::Other
                };
                Err(Box::new(Error::new(kind, error_message)))
            }
            Err(mpsc::RecvTimeoutError::Timeout) => {
                // Dropping the command sender ensures that, if cpal eventually
                // returns from a wedged initialization, the consumer exits on
                // its next command tick instead of leaving a ghost stream.
                drop(cmd_tx);
                if !join_worker_with_timeout(worker, WORKER_SHUTDOWN_TIMEOUT) {
                    log::warn!(
                        "Microphone worker initialization exceeded {:?}; detaching the wedged worker",
                        WORKER_INIT_TIMEOUT
                    );
                }
                Err(Box::new(Error::new(
                    std::io::ErrorKind::TimedOut,
                    format!(
                        "Microphone initialization timed out after {:?}",
                        WORKER_INIT_TIMEOUT
                    ),
                )))
            }
            Err(mpsc::RecvTimeoutError::Disconnected) => {
                drop(cmd_tx);
                if !join_worker_with_timeout(worker, WORKER_SHUTDOWN_TIMEOUT) {
                    log::warn!(
                        "Disconnected microphone init worker did not exit within {:?}; detaching it",
                        WORKER_SHUTDOWN_TIMEOUT
                    );
                }
                Err(Box::new(Error::other(
                    "Failed to initialize microphone worker: init channel disconnected",
                )))
            }
        }
    }

    pub fn start(&self, vad_policy: VadPolicy) -> Result<(), Box<dyn std::error::Error>> {
        self.start_with_timeout(vad_policy, CAPTURE_READY_TIMEOUT)
    }

    fn start_with_timeout(
        &self,
        vad_policy: VadPolicy,
        timeout: Duration,
    ) -> Result<(), Box<dyn std::error::Error>> {
        let tx = self.cmd_tx.as_ref().ok_or_else(|| {
            Error::new(
                std::io::ErrorKind::NotConnected,
                "Microphone recorder is not open",
            )
        })?;
        let timeline = self.audio_timeline.as_ref().ok_or_else(|| {
            Error::new(
                std::io::ErrorKind::NotConnected,
                "Microphone recorder audio timeline is not open",
            )
        })?;
        let (ready_tx, ready_rx) = mpsc::channel();
        let start_guard = timeline
            .start_lock
            .lock()
            .map_err(|_| Error::other("Microphone recorder start lock was poisoned"))?;
        let capture_after_sequence = timeline.begin_start_publication();
        let send_result = tx.send(Cmd::Start {
            policy: vad_policy,
            sent_at: Instant::now(),
            capture_after_sequence,
            ready_tx,
        });
        timeline.finish_start_publication(capture_after_sequence, send_result.is_ok());
        drop(start_guard);
        send_result?;

        match ready_rx.recv_timeout(timeout) {
            Ok(Ok(())) => Ok(()),
            Ok(Err(message)) => Err(Box::new(Error::other(message))),
            Err(mpsc::RecvTimeoutError::Timeout) => {
                // The worker may recover after the caller gives up. Cancel the
                // armed start so that late samples are discarded rather than
                // recorded invisibly in the background.
                let _ = tx.send(Cmd::AbortStart);
                Err(Box::new(Error::new(
                    std::io::ErrorKind::TimedOut,
                    format!(
                        "Microphone did not deliver an input buffer within {:?}",
                        timeout
                    ),
                )))
            }
            Err(mpsc::RecvTimeoutError::Disconnected) => Err(Box::new(Error::new(
                std::io::ErrorKind::BrokenPipe,
                "Microphone worker exited before capture became ready",
            ))),
        }
    }

    pub fn stop(&self) -> Result<Vec<f32>, Box<dyn std::error::Error>> {
        let (resp_tx, resp_rx) = mpsc::channel();
        let tx = self.cmd_tx.as_ref().ok_or_else(|| {
            Error::new(
                std::io::ErrorKind::NotConnected,
                "Microphone recorder is not open",
            )
        })?;
        tx.send(Cmd::Stop(resp_tx))?;
        match resp_rx.recv_timeout(STOP_RESPONSE_TIMEOUT) {
            Ok(Ok(samples)) => Ok(samples),
            Ok(Err(message)) => Err(Box::new(Error::other(message))),
            Err(mpsc::RecvTimeoutError::Timeout) => Err(Box::new(Error::new(
                std::io::ErrorKind::TimedOut,
                format!(
                    "Microphone stop timed out after {:?}",
                    STOP_RESPONSE_TIMEOUT
                ),
            ))),
            Err(mpsc::RecvTimeoutError::Disconnected) => Err(Box::new(Error::new(
                std::io::ErrorKind::BrokenPipe,
                "Microphone worker exited before returning captured samples",
            ))),
        }
    }

    /// True once the capture worker has exited, or CPAL has reported that its
    /// still-live stream is unhealthy, without anyone calling `close`.
    ///
    /// CPAL can retain the callback objects after a device unplug/USB dropout,
    /// so channel disconnection alone is not a reliable liveness signal. The
    /// error callback sets `stream_unhealthy` before the worker finishes; this
    /// lets the manager close and rebuild on the very next start.
    pub fn is_capture_worker_dead(&self) -> bool {
        self.worker_handle.as_ref().is_some_and(|handle| {
            self.stream_unhealthy
                .as_ref()
                .is_some_and(|unhealthy| unhealthy.load(Ordering::Acquire))
                || handle.is_finished()
        })
    }

    pub fn close(&mut self) -> Result<(), Box<dyn std::error::Error>> {
        if let Some(tx) = self.cmd_tx.take() {
            let _ = tx.send(Cmd::Shutdown);
        }
        if let Some(h) = self.worker_handle.take() {
            if !join_worker_with_timeout(h, WORKER_SHUTDOWN_TIMEOUT) {
                log::warn!(
                    "Microphone worker did not shut down within {:?}; detaching it (audio stack wedged?)",
                    WORKER_SHUTDOWN_TIMEOUT
                );
            }
        }
        self.device = None;
        self.audio_timeline = None;
        self.stream_unhealthy = None;
        Ok(())
    }

    fn build_stream<T>(
        device: &cpal::Device,
        config: &cpal::SupportedStreamConfig,
        sample_tx: AudioQueueProducer,
        channels: usize,
        selected_channel: Option<usize>,
        control: StreamCallbackControl,
    ) -> Result<cpal::Stream, cpal::BuildStreamError>
    where
        T: Sample + SizedSample + Send + 'static,
        f32: cpal::FromSample<T>,
    {
        let StreamCallbackControl {
            stop_flag,
            stop_generation,
            stream_error_tx,
            input_gain,
        } = control;
        let mut output_buffer = Vec::new();
        let mut eos_generation_sent = 0;
        // Resolve the effective channel to use. If the selected channel is
        // out of range for this device, fall back to averaging all channels.
        let use_channel: Option<usize> = match selected_channel {
            Some(ch) if ch < channels => Some(ch),
            Some(_) => None, // out of range, fall back to average
            None => None,    // user chose "average all"
        };

        let stream_cb = move |data: &[T], _: &cpal::InputCallbackInfo| {
            // Claim before inspecting flags or converting samples. This is the
            // precise callback-entry side of Start's capture boundary.
            let sample_sequence = sample_tx.timeline.claim_sequence();
            if stop_flag.load(Ordering::Acquire) {
                let requested_generation = stop_generation.load(Ordering::Acquire);
                sample_tx.ensure_end_of_stream(requested_generation, &mut eos_generation_sent);
                return;
            }

            output_buffer.clear();

            if channels == 1 {
                output_buffer.extend(data.iter().map(|&sample| sample.to_sample::<f32>()));
            } else {
                let frame_count = data.len() / channels;
                output_buffer.reserve(frame_count);

                if let Some(ch) = use_channel {
                    for frame in data.chunks_exact(channels) {
                        let mono_sample = frame[ch].to_sample::<f32>();
                        output_buffer.push(mono_sample);
                    }
                } else {
                    for frame in data.chunks_exact(channels) {
                        let mono_sample = frame
                            .iter()
                            .map(|&sample| sample.to_sample::<f32>())
                            .sum::<f32>()
                            / channels as f32;
                        output_buffer.push(mono_sample);
                    }
                }
            }

            // Boost before anything else consumes these samples. The VAD
            // downstream discards frames it reads as noise, so a quiet
            // microphone has to be brought up here or its speech never
            // reaches transcription at all. The visualiser reads the same
            // buffer, which keeps the on-screen meter honest about what the
            // model actually receives.
            super::apply_gain(
                &mut output_buffer,
                f32::from_bits(input_gain.load(Ordering::Relaxed)),
            );

            let _ = sample_tx.try_send_samples_with_sequence(sample_sequence, &output_buffer);
        };

        device.build_input_stream(
            &config.clone().into(),
            stream_cb,
            move |err| stream_error_tx.notify(err.to_string()),
            None,
        )
    }

    pub fn preferred_input_channel_count(
        device: &cpal::Device,
    ) -> Result<u16, Box<dyn std::error::Error>> {
        Ok(Self::get_preferred_config(device)?.channels())
    }

    fn get_preferred_config(
        device: &cpal::Device,
    ) -> Result<cpal::SupportedStreamConfig, Box<dyn std::error::Error>> {
        // Use the device's native/default sample rate and let the FrameResampler
        // in run_consumer() downsample to 16kHz. This avoids forcing hardware into
        // a non-native rate which can cause issues on some devices (Bluetooth
        // codecs, certain ALSA drivers, etc.).
        // Output devices opened for loopback capture have no input-side config,
        // so fall back to their output config. Their `supported_input_configs()`
        // then enumerates empty, which the no-match path below already handles.
        // See audio/loopback.rs.
        let default_config = match device.default_input_config() {
            Ok(config) => config,
            Err(_) => super::output_capture_config(device)
                .map_err(|e| -> Box<dyn std::error::Error> { e.into() })?,
        };
        let target_rate = default_config.sample_rate();

        // Try to find the best sample format at the device's default rate
        let supported_configs = match device.supported_input_configs() {
            Ok(configs) => configs,
            Err(e) => {
                log::warn!("Could not enumerate input configs ({e}), using device default");
                return Ok(default_config);
            }
        };
        let mut best_config: Option<cpal::SupportedStreamConfigRange> = None;

        for config_range in supported_configs {
            if config_range.min_sample_rate() <= target_rate
                && config_range.max_sample_rate() >= target_rate
            {
                match best_config {
                    None => best_config = Some(config_range),
                    Some(ref current) => {
                        // Prioritize F32 > I16 > I32 > others
                        let score = |fmt: cpal::SampleFormat| match fmt {
                            cpal::SampleFormat::F32 => 4,
                            cpal::SampleFormat::I16 => 3,
                            cpal::SampleFormat::I32 => 2,
                            _ => 1,
                        };

                        if score(config_range.sample_format()) > score(current.sample_format()) {
                            best_config = Some(config_range);
                        }
                    }
                }
            }
        }

        if let Some(config) = best_config {
            return Ok(config.with_sample_rate(target_rate));
        }

        // Fall back to device default if no config matched (exotic/virtual devices)
        log::warn!(
            "No supported config matched device default rate {:?}, using default config",
            target_rate
        );
        Ok(default_config)
    }
}

pub fn is_microphone_access_denied(error_message: &str) -> bool {
    let normalized = error_message.to_lowercase();
    normalized.contains("access is denied")
        || normalized.contains("permission denied")
        || normalized.contains("0x80070005")
}

pub fn is_no_input_device_error(error_message: &str) -> bool {
    let normalized = error_message.to_lowercase();
    normalized.contains("no input device found")
        || (normalized.contains("failed to fetch preferred config")
            && normalized.contains("coreaudio"))
}

#[cfg(test)]
#[allow(clippy::items_after_test_module)]
mod tests {
    #[test]
    fn loud_background_during_vad_hangover_allows_release() {
        use super::{vad::SmoothedVad, VadFrame, VoiceActivityDetector};

        struct ScriptedVad(std::vec::IntoIter<bool>);
        impl VoiceActivityDetector for ScriptedVad {
            fn push_frame<'a>(&'a mut self, frame: &'a [f32]) -> anyhow::Result<VadFrame<'a>> {
                Ok(if self.0.next().unwrap_or(false) {
                    VadFrame::Speech(frame)
                } else {
                    VadFrame::Noise
                })
            }
        }

        let script = ScriptedVad(vec![true, true, false, false, true].into_iter());
        let mut detector = SmoothedVad::new(Box::new(script), 15, 55, 2);
        let quiet = super::AtomicU64::new(0);
        let frame = [0.1; 480];
        for (index, count) in [0, 0, 1, 2, 0, 1, 2, 3, 4, 5, 6].into_iter().enumerate() {
            // Only the first onset frame is withheld from transcription.
            assert_eq!(detector.push_frame(&frame).unwrap().is_speech(), index > 0);
            super::track_quiet_samples(&quiet, &frame, detector.last_frame_voice());
            assert_eq!(quiet.load(super::Ordering::Relaxed), count * 480);
        }
        detector.reset();
        assert_eq!(detector.last_frame_voice(), None);
    }

    #[test]
    fn renewed_input_resets_the_quiet_window() {
        let mut recorder = super::AudioRecorder::new().unwrap();
        recorder.audio_timeline = Some(Arc::new(super::AudioTimeline::new()));
        let window = Duration::from_millis(180);
        let quiet = || {
            matches!(
                recorder.release_input(window),
                Some(super::super::ReleaseInput::Quiet)
            )
        };
        for _ in 0..5 {
            super::track_quiet_samples(&recorder.quiet_samples, &[0.0; 480], None);
        }
        assert!(!quiet());
        super::track_quiet_samples(&recorder.quiet_samples, &[0.1; 480], None);
        for _ in 0..5 {
            super::track_quiet_samples(&recorder.quiet_samples, &[0.0; 480], None);
        }
        assert!(!quiet());
        super::track_quiet_samples(&recorder.quiet_samples, &[0.0; 480], None);
        assert!(quiet());
    }

    use std::{
        sync::{
            atomic::{AtomicBool, AtomicU64, Ordering},
            mpsc, Arc,
        },
        thread,
        time::{Duration, Instant},
    };

    use super::{
        bounded_audio_queue, complete_capture, is_microphone_access_denied,
        is_no_input_device_error, poll_consumer_channels, run_consumer, stream_error_signal,
        AudioChunk, AudioQueueConsumer, AudioQueueProducer, AudioQueueReport, AudioRecorder,
        AudioTimeline, Cmd, ConsumerTiming, PreRoll, SampleEnqueueResult, SamplePoll,
        StreamErrorNotifier, VadPolicy, SAMPLE_QUEUE_CAPACITY,
    };

    #[test]
    fn a_zero_window_retains_nothing_and_drops_what_it_held() {
        let mut ring = PreRoll::default();
        ring.push(&[0.1, 0.2, 0.3], 8);
        assert!(!ring.is_empty());

        // Turning the feature off mid-session must not leave stale audio to be
        // prepended to the next capture.
        ring.push(&[0.4], 0);
        assert!(ring.is_empty());
        assert!(ring.take().is_empty());
    }

    #[test]
    fn the_window_keeps_only_the_most_recent_samples() {
        let mut ring = PreRoll::default();
        for value in [1.0, 2.0, 3.0, 4.0, 5.0] {
            ring.push(&[value], 3);
        }
        assert_eq!(ring.take(), vec![3.0, 4.0, 5.0]);
    }

    #[test]
    fn a_chunk_longer_than_the_window_contributes_only_its_tail() {
        let mut ring = PreRoll::default();
        ring.push(&[1.0, 2.0, 3.0, 4.0, 5.0], 2);
        assert_eq!(ring.take(), vec![4.0, 5.0]);
    }

    #[test]
    fn taking_empties_the_window_so_audio_is_never_prepended_twice() {
        let mut ring = PreRoll::default();
        ring.push(&[1.0, 2.0], 4);

        assert_eq!(ring.take(), vec![1.0, 2.0]);
        assert!(ring.is_empty());
        assert!(ring.take().is_empty());
    }

    #[test]
    fn retained_samples_come_back_oldest_first() {
        let mut ring = PreRoll::default();
        ring.push(&[1.0, 2.0], 10);
        ring.push(&[3.0, 4.0], 10);
        assert_eq!(ring.take(), vec![1.0, 2.0, 3.0, 4.0]);
    }

    const TEST_TIMING: ConsumerTiming = ConsumerTiming {
        command_poll_interval: Duration::from_millis(5),
        end_of_stream_timeout: Duration::from_millis(40),
    };
    const TEST_WAIT_TIMEOUT: Duration = Duration::from_secs(2);

    fn send_test_start(
        sample_tx: &AudioQueueProducer,
        cmd_tx: &mpsc::Sender<Cmd>,
    ) -> (u64, mpsc::Receiver<Result<(), String>>) {
        let capture_after_sequence = sample_tx.timeline.begin_start_publication();
        let (ready_tx, ready_rx) = mpsc::channel();
        cmd_tx
            .send(Cmd::Start {
                policy: VadPolicy::Disabled,
                sent_at: Instant::now(),
                capture_after_sequence,
                ready_tx,
            })
            .expect("start send");
        sample_tx
            .timeline
            .finish_start_publication(capture_after_sequence, true);
        (capture_after_sequence, ready_rx)
    }

    fn wait_for_queued_sample_chunks(sample_tx: &AudioQueueProducer, expected: usize) {
        let deadline = Instant::now() + TEST_WAIT_TIMEOUT;
        while sample_tx.stats.queued_sample_chunks.load(Ordering::Acquire) != expected {
            assert!(
                Instant::now() < deadline,
                "sample queue did not reach length {expected}"
            );
            thread::yield_now();
        }
    }

    fn spawn_test_consumer(
        sample_queue: AudioQueueConsumer,
        cmd_rx: mpsc::Receiver<Cmd>,
    ) -> mpsc::Receiver<()> {
        let (done_rx, _stream_error_tx, _unhealthy) =
            spawn_test_consumer_with_health(sample_queue, cmd_rx);
        done_rx
    }

    fn spawn_test_consumer_with_health(
        sample_queue: AudioQueueConsumer,
        cmd_rx: mpsc::Receiver<Cmd>,
    ) -> (mpsc::Receiver<()>, StreamErrorNotifier, Arc<AtomicBool>) {
        let (done_tx, done_rx) = mpsc::channel();
        let unhealthy = Arc::new(AtomicBool::new(false));
        let (stream_error_tx, stream_error_rx) = stream_error_signal(Arc::clone(&unhealthy));
        thread::spawn(move || {
            run_consumer(
                16_000,
                None,
                sample_queue,
                cmd_rx,
                None,
                None,
                Arc::new(AtomicBool::new(false)),
                Arc::new(AtomicU64::new(0)),
                stream_error_rx,
                Instant::now(),
                TEST_TIMING,
                Arc::new(AtomicU64::new(0)),
                Arc::new(AtomicU64::new(0)),
            );
            let _ = done_tx.send(());
        });
        (done_rx, stream_error_tx, unhealthy)
    }

    #[test]
    fn unopened_recorder_is_not_reported_dead() {
        // No worker has been spawned yet, so there is nothing to reap. Guards
        // against inverting the "no worker" case, which would make every first
        // open() take the rebuild path.
        let recorder = AudioRecorder::new().expect("recorder");
        assert!(!recorder.is_capture_worker_dead());
    }

    #[test]
    fn unhealthy_stream_is_reported_dead_before_worker_finishes() {
        let mut recorder = AudioRecorder::new().expect("recorder");
        let unhealthy = Arc::new(AtomicBool::new(false));
        recorder.stream_unhealthy = Some(Arc::clone(&unhealthy));
        let (release_tx, release_rx) = mpsc::channel();
        recorder.worker_handle = Some(thread::spawn(move || {
            let _ = release_rx.recv();
        }));
        let (stream_error_tx, _stream_error_rx) = stream_error_signal(unhealthy);

        assert!(!recorder.is_capture_worker_dead());
        stream_error_tx.notify("WASAPI device invalidated".to_string());
        assert!(recorder.is_capture_worker_dead());
        assert!(!recorder
            .worker_handle
            .as_ref()
            .expect("worker")
            .is_finished());

        release_tx.send(()).expect("release worker");
        recorder
            .worker_handle
            .take()
            .expect("worker")
            .join()
            .expect("worker join");
    }

    #[test]
    fn unopened_recorder_start_and_stop_fail_without_waiting() {
        let recorder = AudioRecorder::new().expect("recorder");

        let start_error = recorder
            .start(VadPolicy::Disabled)
            .expect_err("start should fail while closed");
        assert!(start_error.to_string().contains("not open"));

        let stop_error = recorder.stop().expect_err("stop should fail while closed");
        assert!(stop_error.to_string().contains("not open"));
    }

    #[test]
    fn start_timeout_cancels_the_armed_capture() {
        let mut recorder = AudioRecorder::new().expect("recorder");
        let (cmd_tx, cmd_rx) = mpsc::channel();
        recorder.cmd_tx = Some(cmd_tx);
        recorder.audio_timeline = Some(Arc::new(AudioTimeline::new()));

        let worker = thread::spawn(move || {
            let ready_tx = match cmd_rx
                .recv_timeout(TEST_WAIT_TIMEOUT)
                .expect("start command")
            {
                Cmd::Start { ready_tx, .. } => ready_tx,
                _ => panic!("expected start command"),
            };
            let aborted = matches!(cmd_rx.recv_timeout(TEST_WAIT_TIMEOUT), Ok(Cmd::AbortStart));
            drop(ready_tx);
            aborted
        });

        let error = recorder
            .start_with_timeout(VadPolicy::Disabled, Duration::from_millis(20))
            .expect_err("missing first sample must time out");
        let io_error = error
            .downcast_ref::<std::io::Error>()
            .expect("timeout should retain io::ErrorKind");
        assert_eq!(io_error.kind(), std::io::ErrorKind::TimedOut);
        assert!(worker.join().expect("fake worker"));
    }

    #[test]
    fn stream_error_fails_pending_start_and_exits_without_more_callbacks() {
        let (sample_tx, sample_queue) = bounded_audio_queue(2);
        let (cmd_tx, cmd_rx) = mpsc::channel();
        let (done_rx, stream_error_tx, unhealthy) =
            spawn_test_consumer_with_health(sample_queue, cmd_rx);
        let (_, ready_rx) = send_test_start(&sample_tx, &cmd_tx);

        assert!(matches!(
            ready_rx.recv_timeout(Duration::from_millis(20)),
            Err(mpsc::RecvTimeoutError::Timeout)
        ));
        stream_error_tx.notify("WASAPI device invalidated".to_string());

        let error = ready_rx
            .recv_timeout(TEST_WAIT_TIMEOUT)
            .expect("pending start reply")
            .expect_err("invalidated stream cannot become ready");
        assert!(error.contains("device invalidated"));
        done_rx
            .recv_timeout(TEST_WAIT_TIMEOUT)
            .expect("unhealthy consumer shutdown");
        assert!(unhealthy.load(Ordering::Acquire));
        assert!(cmd_tx.send(Cmd::Shutdown).is_err());
    }

    #[test]
    fn command_poll_does_not_depend_on_audio_delivery() {
        let (_sample_tx, sample_rx) = mpsc::channel::<u8>();
        let (cmd_tx, cmd_rx) = mpsc::channel::<u8>();
        cmd_tx.send(7).expect("command send");

        let poll = poll_consumer_channels(&sample_rx, &cmd_rx, Duration::from_secs(1));

        assert!(matches!(poll.sample, SamplePoll::Idle));
        assert_eq!(poll.commands, vec![7]);
        assert!(!poll.command_disconnected);
    }

    #[test]
    fn bounded_audio_queue_drops_and_counts_overflow() {
        let (producer, consumer) = bounded_audio_queue(2);

        assert_eq!(
            producer.try_send_samples(&[0.1; 4]),
            SampleEnqueueResult::Enqueued
        );
        assert_eq!(
            producer.try_send_samples(&[0.2; 6]),
            SampleEnqueueResult::Enqueued
        );
        assert_eq!(
            producer.try_send_samples(&[0.3; 8]),
            SampleEnqueueResult::DroppedFull
        );
        assert_eq!(
            consumer.take_report(),
            AudioQueueReport {
                dropped_chunks: 1,
                dropped_samples: 8,
                end_of_stream_retries: 0,
            }
        );

        assert!(matches!(
            consumer.recv_timeout(TEST_WAIT_TIMEOUT),
            Ok(AudioChunk::Samples { samples, .. }) if samples == vec![0.1; 4]
        ));
        assert!(matches!(
            consumer.recv_timeout(TEST_WAIT_TIMEOUT),
            Ok(AudioChunk::Samples { samples, .. }) if samples == vec![0.2; 6]
        ));
    }

    #[test]
    fn end_of_stream_has_a_reserved_slot_when_samples_are_full() {
        let (producer, consumer) = bounded_audio_queue(2);
        assert_eq!(
            producer.try_send_samples(&[0.1; 4]),
            SampleEnqueueResult::Enqueued
        );
        assert_eq!(
            producer.try_send_samples(&[0.2; 4]),
            SampleEnqueueResult::Enqueued
        );

        assert!(producer.try_send_end_of_stream());
        assert!(matches!(
            consumer.recv_timeout(TEST_WAIT_TIMEOUT),
            Ok(AudioChunk::Samples { .. })
        ));
        assert!(matches!(
            consumer.recv_timeout(TEST_WAIT_TIMEOUT),
            Ok(AudioChunk::Samples { .. })
        ));
        assert!(matches!(
            consumer.recv_timeout(TEST_WAIT_TIMEOUT),
            Ok(AudioChunk::EndOfStream)
        ));
    }

    #[test]
    fn full_control_slot_retries_end_of_stream_after_space_frees() {
        let (producer, consumer) = bounded_audio_queue(0);
        assert!(producer.try_send_end_of_stream());
        let mut sent_generation = 0;
        assert!(!producer.ensure_end_of_stream(1, &mut sent_generation));
        assert_eq!(sent_generation, 0);
        assert!(matches!(
            consumer.recv_timeout(TEST_WAIT_TIMEOUT),
            Ok(AudioChunk::EndOfStream)
        ));
        assert!(producer.ensure_end_of_stream(1, &mut sent_generation));
        assert_eq!(sent_generation, 1);
        assert_eq!(
            consumer.take_report(),
            AudioQueueReport {
                dropped_chunks: 0,
                dropped_samples: 0,
                end_of_stream_retries: 1,
            }
        );
    }

    #[test]
    fn each_stop_generation_gets_an_end_of_stream_marker() {
        let (producer, consumer) = bounded_audio_queue(0);
        let mut sent_generation = 0;

        assert!(producer.ensure_end_of_stream(1, &mut sent_generation));
        assert!(matches!(
            consumer.recv_timeout(TEST_WAIT_TIMEOUT),
            Ok(AudioChunk::EndOfStream)
        ));
        // No callback that observed a running state is needed to re-arm EOS.
        assert!(producer.ensure_end_of_stream(2, &mut sent_generation));
        assert!(matches!(
            consumer.recv_timeout(TEST_WAIT_TIMEOUT),
            Ok(AudioChunk::EndOfStream)
        ));
        assert_eq!(sent_generation, 2);
    }

    #[test]
    fn stop_and_shutdown_complete_without_audio_callbacks() {
        let (sample_tx, sample_queue) = bounded_audio_queue(2);
        let (cmd_tx, cmd_rx) = mpsc::channel();
        let done_rx = spawn_test_consumer(sample_queue, cmd_rx);

        let (_, ready_rx) = send_test_start(&sample_tx, &cmd_tx);
        let (stop_tx, stop_rx) = mpsc::channel();
        cmd_tx.send(Cmd::Stop(stop_tx)).expect("stop send");

        assert!(stop_rx
            .recv_timeout(TEST_WAIT_TIMEOUT)
            .expect("stop reply")
            .expect("capture should stop cleanly")
            .is_empty());
        assert!(ready_rx
            .recv_timeout(TEST_WAIT_TIMEOUT)
            .expect("start cancellation reply")
            .is_err());

        cmd_tx.send(Cmd::Shutdown).expect("shutdown send");
        done_rx
            .recv_timeout(TEST_WAIT_TIMEOUT)
            .expect("consumer shutdown");
    }

    #[test]
    fn start_discards_a_full_idle_backlog_without_prepending_it() {
        let (sample_tx, sample_queue) = bounded_audio_queue(SAMPLE_QUEUE_CAPACITY);
        for _ in 0..SAMPLE_QUEUE_CAPACITY {
            assert_eq!(
                sample_tx.try_send_samples(&[-0.75; 480]),
                SampleEnqueueResult::Enqueued
            );
        }

        let (cmd_tx, cmd_rx) = mpsc::channel();
        let (_, ready_rx) = send_test_start(&sample_tx, &cmd_tx);
        let done_rx = spawn_test_consumer(sample_queue, cmd_rx);

        // Start drains all 256 stale chunks in one pass, freeing capacity for
        // the first post-boundary callback rather than making it overflow.
        wait_for_queued_sample_chunks(&sample_tx, 0);
        assert_eq!(
            sample_tx.try_send_samples(&[0.25; 480]),
            SampleEnqueueResult::Enqueued
        );
        assert!(ready_rx
            .recv_timeout(TEST_WAIT_TIMEOUT)
            .expect("ready reply")
            .is_ok());

        let (stop_tx, stop_rx) = mpsc::channel();
        cmd_tx.send(Cmd::Stop(stop_tx)).expect("stop send");
        assert!(sample_tx.try_send_end_of_stream());
        let samples = stop_rx
            .recv_timeout(TEST_WAIT_TIMEOUT)
            .expect("stop reply")
            .expect("capture should stop cleanly");
        assert_eq!(samples, vec![0.25; 480]);

        cmd_tx.send(Cmd::Shutdown).expect("shutdown send");
        done_rx
            .recv_timeout(TEST_WAIT_TIMEOUT)
            .expect("consumer shutdown");
    }

    #[test]
    fn callback_claimed_before_start_is_rejected_even_when_enqueued_after_it() {
        let (sample_tx, sample_queue) = bounded_audio_queue(4);
        let (cmd_tx, cmd_rx) = mpsc::channel();

        // Model a callback that entered before Start, was descheduled during
        // conversion, and reached the queue only after Start's boundary.
        let delayed_pre_start_sequence = sample_tx.timeline.claim_sequence();
        let capture_after_sequence = sample_tx.timeline.begin_start_publication();
        let (ready_tx, ready_rx) = mpsc::channel();
        assert!(delayed_pre_start_sequence <= capture_after_sequence);

        // This callback entered after Start but before the consumer processed
        // the command. It is provably post-start and must be retained even
        // when the older callback reaches the queue after it.
        let post_start_sequence = sample_tx.timeline.claim_sequence();
        assert!(post_start_sequence > capture_after_sequence);
        assert_eq!(
            sample_tx.try_send_samples_with_sequence(post_start_sequence, &[0.5; 480]),
            SampleEnqueueResult::Enqueued
        );
        assert_eq!(
            sample_tx.try_send_samples_with_sequence(delayed_pre_start_sequence, &[-0.5; 480]),
            SampleEnqueueResult::Enqueued
        );

        let done_rx = spawn_test_consumer(sample_queue, cmd_rx);
        // Let the consumer observe the post-start callback before the command
        // is published. It must defer, not discard, across the two channels.
        wait_for_queued_sample_chunks(&sample_tx, 1);
        cmd_tx
            .send(Cmd::Start {
                policy: VadPolicy::Disabled,
                sent_at: Instant::now(),
                capture_after_sequence,
                ready_tx,
            })
            .expect("start send");
        sample_tx
            .timeline
            .finish_start_publication(capture_after_sequence, true);
        assert!(ready_rx
            .recv_timeout(TEST_WAIT_TIMEOUT)
            .expect("ready reply")
            .is_ok());
        let (stop_tx, stop_rx) = mpsc::channel();
        cmd_tx.send(Cmd::Stop(stop_tx)).expect("stop send");
        assert!(sample_tx.try_send_end_of_stream());
        let samples = stop_rx
            .recv_timeout(TEST_WAIT_TIMEOUT)
            .expect("stop reply")
            .expect("capture should stop cleanly");
        assert_eq!(samples, vec![0.5; 480]);

        cmd_tx.send(Cmd::Shutdown).expect("shutdown send");
        done_rx
            .recv_timeout(TEST_WAIT_TIMEOUT)
            .expect("consumer shutdown");
    }

    #[test]
    fn post_start_overflow_survives_counter_reset_and_discards_capture() {
        let (sample_tx, sample_queue) = bounded_audio_queue(1);
        assert_eq!(
            sample_tx.try_send_samples(&[0.1; 480]),
            SampleEnqueueResult::Enqueued
        );
        let capture_after_sequence = sample_tx.timeline.claim_sequence();
        assert_eq!(
            sample_tx.try_send_samples(&[0.2; 480]),
            SampleEnqueueResult::DroppedFull
        );

        let first_report = sample_queue.take_report();
        assert_eq!(first_report.dropped_chunks, 1);
        let reset_report = sample_queue.take_report();
        assert_eq!(reset_report.dropped_chunks, 0);
        assert!(sample_queue.samples_dropped_after(capture_after_sequence));
        assert!(complete_capture(Vec::new(), &reset_report, true).is_err());
    }

    #[test]
    fn capture_ready_waits_for_samples_and_stop_drains_through_sentinel() {
        let (sample_tx, sample_queue) = bounded_audio_queue(4);
        let (cmd_tx, cmd_rx) = mpsc::channel();
        let done_rx = spawn_test_consumer(sample_queue, cmd_rx);

        let (_, ready_rx) = send_test_start(&sample_tx, &cmd_tx);
        assert!(matches!(
            ready_rx.recv_timeout(Duration::from_millis(20)),
            Err(mpsc::RecvTimeoutError::Timeout)
        ));

        assert_eq!(
            sample_tx.try_send_samples(&[0.1; 480]),
            SampleEnqueueResult::Enqueued
        );
        assert!(ready_rx
            .recv_timeout(TEST_WAIT_TIMEOUT)
            .expect("ready reply")
            .is_ok());

        let (stop_tx, stop_rx) = mpsc::channel();
        cmd_tx.send(Cmd::Stop(stop_tx)).expect("stop send");
        assert_eq!(
            sample_tx.try_send_samples(&[0.2; 480]),
            SampleEnqueueResult::Enqueued
        );
        assert_eq!(
            sample_tx.try_send_samples(&[0.3; 480]),
            SampleEnqueueResult::Enqueued
        );
        assert!(sample_tx.try_send_end_of_stream());

        let samples = stop_rx
            .recv_timeout(TEST_WAIT_TIMEOUT)
            .expect("stop reply")
            .expect("capture should stop cleanly");
        assert_eq!(samples.len(), 1_440);
        assert!(samples[..480].iter().all(|sample| *sample == 0.1));
        assert!(samples[480..960].iter().all(|sample| *sample == 0.2));
        assert!(samples[960..].iter().all(|sample| *sample == 0.3));

        cmd_tx.send(Cmd::Shutdown).expect("shutdown send");
        done_rx
            .recv_timeout(TEST_WAIT_TIMEOUT)
            .expect("consumer shutdown");
    }

    #[test]
    fn capture_overflow_discards_partial_audio_with_a_visible_error() {
        let report = AudioQueueReport {
            dropped_chunks: 2,
            dropped_samples: 960,
            end_of_stream_retries: 0,
        };

        let error = complete_capture(vec![0.1; 480], &report, true)
            .expect_err("partial audio must never look like a successful capture");
        assert!(error.contains("dropped 2 buffer"));
    }

    #[test]
    fn detects_access_is_denied() {
        assert!(is_microphone_access_denied("Access is denied"));
    }

    #[test]
    fn detects_permission_denied() {
        assert!(is_microphone_access_denied("permission denied"));
    }

    #[test]
    fn detects_windows_error_code() {
        assert!(is_microphone_access_denied("WASAPI error: 0x80070005"));
    }

    #[test]
    fn does_not_match_unrelated_errors() {
        assert!(!is_microphone_access_denied("device not found"));
    }

    #[test]
    fn detects_no_input_device() {
        assert!(is_no_input_device_error("No input device found"));
    }

    #[test]
    fn detects_coreaudio_config_error() {
        assert!(is_no_input_device_error(
            "Failed to fetch preferred config: A backend-specific error has occurred: An unknown error unknown to the coreaudio-rs API occurred"
        ));
    }

    #[test]
    fn does_not_match_other_errors_for_no_device() {
        assert!(!is_no_input_device_error("permission denied"));
        assert!(!is_no_input_device_error("device not found"));
    }
}

fn reject_starts_after_stream_error(
    pending_start: &mut Option<(Instant, mpsc::Sender<Result<(), String>>)>,
    commands: Vec<Cmd>,
    error: &str,
) {
    let message = format!("Microphone input stream failed: {error}");
    if let Some((_, ready_tx)) = pending_start.take() {
        let _ = ready_tx.send(Err(message.clone()));
    }
    for command in commands {
        if let Cmd::Start { ready_tx, .. } = command {
            let _ = ready_tx.send(Err(message.clone()));
        }
        // Dropping a queued Stop sender makes stop() return BrokenPipe now,
        // rather than waiting for its outer timeout after the worker exits.
    }
}

/// A rolling window of the most recent native-rate audio, kept while idle.
///
/// Capture can begin later than the user started speaking. The largest case is
/// the side-mouse binding: `shortcut/dual_role.rs` withholds the press for
/// `smart_mouse_button_hold_ms` so a quick tap can still replay Browser Back,
/// which means recording starts that long after the button went down. A device
/// opened on demand costs another 40-110 ms. This keeps the audio from that
/// window instead of discarding it, so `Cmd::Start` can prepend it.
///
/// Held at the device's native rate rather than resampled: the idle path
/// deliberately skips the resampler (see `run_consumer`), and buffering raw
/// keeps idle work to a memcpy at ~192 KB per second of window. The resampling
/// is paid once, when a capture actually starts.
#[derive(Default)]
struct PreRoll {
    samples: VecDeque<f32>,
}

impl PreRoll {
    /// Append a chunk, keeping at most `capacity` samples.
    ///
    /// `capacity` is passed per call rather than stored so the setting can
    /// change mid-session without rebuilding anything; a capacity of 0 disables
    /// the buffer and drops whatever it held.
    fn push(&mut self, chunk: &[f32], capacity: usize) {
        if capacity == 0 {
            if !self.samples.is_empty() {
                self.samples.clear();
            }
            return;
        }

        // A chunk longer than the window contributes only its tail.
        let keep_from = chunk.len().saturating_sub(capacity);
        self.samples.extend(&chunk[keep_from..]);

        let excess = self.samples.len().saturating_sub(capacity);
        self.samples.drain(..excess);
    }

    /// Remove and return everything held, oldest first.
    fn take(&mut self) -> Vec<f32> {
        self.samples.drain(..).collect()
    }

    fn is_empty(&self) -> bool {
        self.samples.is_empty()
    }
}

#[allow(clippy::too_many_arguments)]
fn run_consumer(
    in_sample_rate: u32,
    vad: Option<VadConfig>,
    sample_queue: AudioQueueConsumer,
    cmd_rx: mpsc::Receiver<Cmd>,
    level_cb: Option<Arc<dyn Fn(Vec<f32>) + Send + Sync + 'static>>,
    audio_cb: Option<AudioFrameCallback>,
    stop_flag: Arc<AtomicBool>,
    stop_generation: Arc<AtomicU64>,
    stream_errors: StreamErrorMonitor,
    stream_running_at: Instant,
    timing: ConsumerTiming,
    // How much audio to retain ahead of a capture, in milliseconds. Read per
    // chunk so the setting takes effect without restarting the stream.
    pre_roll_ms: Arc<AtomicU64>,
    quiet_samples: Arc<AtomicU64>,
) {
    let mut pre_roll = PreRoll::default();
    let pre_roll_capacity = |ms: u64| (in_sample_rate as usize).saturating_mul(ms as usize) / 1000;
    let mut frame_resampler = FrameResampler::new(
        in_sample_rate as usize,
        constants::WHISPER_SAMPLE_RATE as usize,
        Duration::from_millis(30),
    );

    let mut processed_samples = Vec::<f32>::new();
    let mut recording = false;
    let mut active_capture_after_sequence: Option<u64> = None;
    let mut vad_policy = VadPolicy::Offline;

    // ---------- latency instrumentation ---------------------------------- //
    // First-chunk arrival exposes the play()->samples-flowing gap; the
    // first-captured log confirms capture begins with the chunk in flight
    // when Cmd::Start lands.
    let mut first_chunk_logged = false;
    let mut pending_start: Option<(Instant, mpsc::Sender<Result<(), String>>)> = None;
    // A callback can cross Start's atomic boundary just before its command is
    // published to the separate command channel. Hold that one sample until
    // the consumer observes the command instead of treating it as idle audio.
    let mut deferred_for_unreceived_start: Option<AudioChunk> = None;

    // ---------- spectrum visualisation setup ---------------------------- //
    const BUCKETS: usize = 16;
    // Scale the FFT window to the device sample rate so the analysis window
    // (~33 ms) and frequency resolution (~30 Hz/bin) stay roughly constant
    // across devices. A fixed 512-sample window collapses the low vocal
    // buckets onto a single bin at 48 kHz (e.g. built-in laptop mics), and
    // would stutter at ~4-8 updates/sec on an 8-16 kHz Bluetooth headset.
    // Targets: 48 kHz -> 2048, 16 kHz -> 512, 8 kHz -> 256.
    let target_window = (f64::from(in_sample_rate) / 30.0).round() as usize;
    let window_size = [256usize, 512, 1024, 2048]
        .into_iter()
        .min_by_key(|w| w.abs_diff(target_window))
        .unwrap();
    let mut visualizer = AudioVisualiser::new(
        in_sample_rate,
        window_size,
        BUCKETS,
        400.0,  // vocal_min_hz
        4000.0, // vocal_max_hz
    );

    fn handle_frame(
        samples: &[f32],
        recording: bool,
        vad_policy: VadPolicy,
        vad: &Option<VadConfig>,
        audio_cb: &Option<AudioFrameCallback>,
        out_buf: &mut Vec<f32>,
    ) -> Option<bool> {
        if !recording {
            return None;
        }

        let mut emit = |buf: &[f32]| {
            out_buf.extend_from_slice(buf);
            if let Some(cb) = audio_cb {
                cb(buf);
            }
        };

        if vad_policy == VadPolicy::Disabled {
            emit(samples);
            return None;
        }

        if let Some(cfg) = vad {
            let mut det = cfg.detector.lock().unwrap();
            match det.push_frame(samples) {
                Ok(VadFrame::Speech(buf)) => emit(buf),
                Ok(VadFrame::Noise) => {}
                Err(_) => {
                    emit(samples);
                    return None;
                }
            }
            det.last_frame_voice()
        } else {
            emit(samples);
            None
        }
    }

    loop {
        if let Some(error) = stream_errors.take_if_unhealthy() {
            log::error!(
                "Microphone input stream became unhealthy ({error}); exiting the capture worker so the next start rebuilds it"
            );
            reject_starts_after_stream_error(&mut pending_start, Vec::new(), &error);
            report_audio_queue_overflow(&sample_queue, "before unhealthy-stream shutdown");
            stop_flag.store(true, Ordering::Release);
            return;
        }

        let poll: ConsumerPoll<AudioChunk, Cmd> = if deferred_for_unreceived_start.is_some() {
            let (commands, command_disconnected) =
                wait_for_commands(&cmd_rx, timing.command_poll_interval);
            ConsumerPoll {
                sample: SamplePoll::Idle,
                commands,
                command_disconnected,
            }
        } else {
            poll_consumer_channels(&sample_queue.rx, &cmd_rx, timing.command_poll_interval)
        };
        let sample_disconnected = matches!(&poll.sample, SamplePoll::Disconnected);
        let mut pending = match deferred_for_unreceived_start.take() {
            Some(chunk) => Some(chunk),
            None => match poll.sample {
                SamplePoll::Item(chunk) => {
                    sample_queue.mark_dequeued(&chunk);
                    Some(chunk)
                }
                SamplePoll::Idle | SamplePoll::Disconnected => None,
            },
        };

        // Prefer a backend failure over commands or samples collected in the
        // same tick. In particular, never acknowledge Start as ready after
        // WASAPI has already invalidated the device.
        if let Some(error) = stream_errors.take_if_unhealthy() {
            log::error!(
                "Microphone input stream became unhealthy ({error}); exiting the capture worker so the next start rebuilds it"
            );
            reject_starts_after_stream_error(&mut pending_start, poll.commands, &error);
            report_audio_queue_overflow(&sample_queue, "before unhealthy-stream shutdown");
            stop_flag.store(true, Ordering::Release);
            return;
        }

        // Handle pending commands BEFORE the in-flight chunk so Start can
        // classify it against the callback-entry boundary. The bounded channel
        // poll also reaches this block when no input callbacks arrive, which
        // keeps Stop and Shutdown responsive through WASAPI/device stalls.
        for cmd in poll.commands {
            match cmd {
                Cmd::Start {
                    policy,
                    sent_at,
                    capture_after_sequence,
                    ready_tx,
                } => {
                    sample_queue
                        .timeline
                        .mark_start_received(capture_after_sequence);
                    report_audio_queue_overflow(&sample_queue, "before capture start");
                    if let Some((_, previous_ready_tx)) = pending_start.take() {
                        let _ = previous_ready_tx.send(Err(
                            "Microphone capture start was superseded by another start".to_string(),
                        ));
                    }
                    active_capture_after_sequence = Some(capture_after_sequence);
                    let discarded = sample_queue
                        .discard_pre_start_backlog(&mut pending, capture_after_sequence);
                    if discarded > 0 {
                        log::debug!(
                            "Discarded {discarded} pre-start audio chunk(s) at capture boundary"
                        );
                    }
                    let has_in_flight_samples = matches!(
                        pending,
                        Some(AudioChunk::Samples {
                            sequence,
                            ref samples,
                        }) if sequence > capture_after_sequence && !samples.is_empty()
                    );
                    if has_in_flight_samples {
                        log::debug!(
                            "Cmd::Start processed {:?} after send; capture begins with the in-flight chunk",
                            sent_at.elapsed()
                        );
                    } else {
                        log::debug!(
                            "Cmd::Start processed {:?} after send; capture armed while waiting for the first input chunk",
                            sent_at.elapsed()
                        );
                    }
                    pending_start = Some((Instant::now(), ready_tx));
                    stop_flag.store(false, Ordering::Release);
                    quiet_samples.store(0, Ordering::Relaxed);
                    vad_policy = policy;
                    processed_samples.clear();
                    recording = true;
                    visualizer.reset();
                    frame_resampler.reset();
                    // Reconfigure the single VAD engine for this session's policy
                    // and clear its smoothing + recurrent state before it sees
                    // any frames.
                    if vad_policy != VadPolicy::Disabled {
                        if let Some(cfg) = &vad {
                            let mut det = cfg.detector.lock().unwrap();
                            det.set_hangover_frames(cfg.hangover_for(vad_policy));
                            det.reset();
                        }
                    }

                    // Prepend what was captured before this boundary, after the
                    // resampler and VAD have been reset so the retained audio
                    // and the live audio arrive as one continuous stream. The
                    // resampler is stateful and holds a partial frame, so the
                    // ordering here is what keeps the seam clean.
                    if !pre_roll.is_empty() {
                        let retained = pre_roll.take();
                        log::debug!(
                            "Pre-roll: prepending {:.0}ms captured before the start boundary",
                            retained.len() as f64 * 1000.0 / f64::from(in_sample_rate)
                        );
                        frame_resampler.push(&retained, &mut |frame: &[f32]| {
                            handle_frame(
                                frame,
                                true,
                                vad_policy,
                                &vad,
                                &audio_cb,
                                &mut processed_samples,
                            );
                        });
                    }
                }
                Cmd::AbortStart => {
                    if let Some((_, ready_tx)) = pending_start.take() {
                        let _ = ready_tx.send(Err(
                            "Microphone capture was cancelled before it became ready".to_string(),
                        ));
                    }
                    recording = false;
                    active_capture_after_sequence = None;
                    processed_samples.clear();
                    visualizer.reset();
                    frame_resampler.reset();
                }
                Cmd::Stop(reply_tx) => {
                    let capture_after_sequence = active_capture_after_sequence.take();
                    recording = false;
                    stop_generation.fetch_add(1, Ordering::AcqRel);
                    stop_flag.store(true, Ordering::Release);
                    if let Some((_, ready_tx)) = pending_start.take() {
                        let _ = ready_tx.send(Err(
                            "Microphone capture stopped before it became ready".to_string(),
                        ));
                    }

                    // If the chunk in hand crossed the active Start boundary,
                    // feed it ahead of the drain below. A delayed pre-start
                    // callback can reach this point too, so sequence-filter it.
                    let end_of_stream_received = match pending.take() {
                        Some(AudioChunk::Samples { sequence, samples }) => {
                            if capture_after_sequence.is_some_and(|boundary| sequence > boundary) {
                                frame_resampler.push(&samples, &mut |frame: &[f32]| {
                                    handle_frame(
                                        frame,
                                        true,
                                        vad_policy,
                                        &vad,
                                        &audio_cb,
                                        &mut processed_samples,
                                    );
                                });
                            }
                            false
                        }
                        Some(AudioChunk::EndOfStream) => true,
                        None => false,
                    };

                    // Drain all remaining audio until the producer confirms end-of-stream.
                    // The cpal callback sees the stop flag, sends EndOfStream, and goes
                    // silent — guaranteeing every captured sample is in the channel
                    // ahead of the sentinel.
                    if !end_of_stream_received {
                        let drain_deadline = Instant::now() + timing.end_of_stream_timeout;
                        loop {
                            if let Some(error) = stream_errors.take_if_unhealthy() {
                                log::error!(
                                    "Microphone input stream became unhealthy while stopping ({error}); exiting the capture worker"
                                );
                                report_audio_queue_overflow(
                                    &sample_queue,
                                    "before unhealthy-stream shutdown",
                                );
                                return;
                            }

                            let now = Instant::now();
                            if now >= drain_deadline {
                                log::warn!(
                                    "Timed out waiting {:?} for EndOfStream from audio callback",
                                    timing.end_of_stream_timeout
                                );
                                break;
                            }
                            let wait = drain_deadline
                                .saturating_duration_since(now)
                                .min(timing.command_poll_interval);
                            match sample_queue.recv_timeout(wait) {
                                Ok(AudioChunk::Samples { sequence, samples }) => {
                                    if capture_after_sequence
                                        .is_some_and(|boundary| sequence > boundary)
                                    {
                                        frame_resampler.push(&samples, &mut |frame: &[f32]| {
                                            handle_frame(
                                                frame,
                                                true,
                                                vad_policy,
                                                &vad,
                                                &audio_cb,
                                                &mut processed_samples,
                                            );
                                        });
                                    }
                                }
                                Ok(AudioChunk::EndOfStream) => break,
                                Err(mpsc::RecvTimeoutError::Timeout) => {
                                    // Wake periodically to observe a stream
                                    // error, but retain one total EOS deadline.
                                }
                                Err(mpsc::RecvTimeoutError::Disconnected) => {
                                    log::warn!(
                                        "Audio callback disconnected before sending EndOfStream"
                                    );
                                    break;
                                }
                            }
                        }
                    }

                    frame_resampler.finish(&mut |frame: &[f32]| {
                        handle_frame(
                            frame,
                            true,
                            vad_policy,
                            &vad,
                            &audio_cb,
                            &mut processed_samples,
                        );
                    });

                    let report = sample_queue.take_report();
                    log_audio_queue_report(&report, "while recording");
                    let capture_overflowed = capture_after_sequence
                        .is_some_and(|boundary| sample_queue.samples_dropped_after(boundary));
                    let captured = complete_capture(
                        std::mem::take(&mut processed_samples),
                        &report,
                        capture_overflowed,
                    );
                    let _ = reply_tx.send(captured);

                    // Resume the audio callback so the consumer loop can continue
                    // receiving chunks (important for always-on microphone mode).
                    stop_flag.store(false, Ordering::Release);
                }
                Cmd::Shutdown => {
                    stop_flag.store(true, Ordering::Release);
                    report_audio_queue_overflow(&sample_queue, "before recorder shutdown");
                    if let Some((_, ready_tx)) = pending_start.take() {
                        let _ = ready_tx.send(Err(
                            "Microphone worker shut down before capture became ready".to_string(),
                        ));
                    }
                    return;
                }
            }
        }

        // A failed/timed-out open drops cmd_tx. Once the worker eventually
        // reaches this loop, tear its stream down instead of leaving an orphan
        // capture thread alive.
        if poll.command_disconnected {
            stop_flag.store(true, Ordering::Release);
            report_audio_queue_overflow(&sample_queue, "before command-channel shutdown");
            if let Some((_, ready_tx)) = pending_start.take() {
                let _ = ready_tx.send(Err("Microphone command channel disconnected".to_string()));
            }
            return;
        }
        if sample_disconnected {
            stop_flag.store(true, Ordering::Release);
            report_audio_queue_overflow(&sample_queue, "before audio-channel shutdown");
            if let Some((_, ready_tx)) = pending_start.take() {
                let _ = ready_tx.send(Err(
                    "Audio callback disconnected before capture became ready".to_string(),
                ));
            }
            return;
        }

        let (sequence, raw) = match pending.take() {
            Some(AudioChunk::Samples { sequence, samples }) => (sequence, samples),
            // EndOfStream, or the chunk was consumed by a Stop above.
            _ => continue,
        };

        let chunk_ms = raw.len() as f64 * 1000.0 / in_sample_rate as f64;
        if !first_chunk_logged {
            first_chunk_logged = true;
            log::debug!(
                "first audio chunk arrived {:?} after stream start ({:.1}ms of audio)",
                stream_running_at.elapsed(),
                chunk_ms
            );
        }

        if !recording {
            if sample_queue.sample_may_belong_to_unreceived_start(sequence) {
                deferred_for_unreceived_start = Some(AudioChunk::Samples {
                    sequence,
                    samples: raw,
                });
            }
            continue;
        }

        // ---------- recording-time processing ---------------------------- //
        // In always-on mode the capture stream stays open continuously for
        // zero-latency start, so while idle (not recording) there is nothing to
        // do with a chunk: handle_frame returns early when not recording, which
        // means the resampled output would be discarded, and the level meter has
        // no idle consumer. Skip both the level-meter FFT and the resampler while
        // idle to avoid doing unnecessary work whose output is thrown away. Both
        // are reset on Cmd::Start (visualizer.reset() / frame_resampler.reset()),
        // so they resume cleanly the moment recording begins.
        let belongs_to_active_capture =
            recording && active_capture_after_sequence.is_some_and(|boundary| sequence > boundary);
        if belongs_to_active_capture {
            if let Some(buckets) = visualizer.feed(&raw) {
                if let Some(cb) = &level_cb {
                    cb(buckets);
                }
            }

            frame_resampler.push(&raw, &mut |frame: &[f32]| {
                let voice = handle_frame(
                    frame,
                    recording,
                    vad_policy,
                    &vad,
                    &audio_cb,
                    &mut processed_samples,
                );
                track_quiet_samples(&quiet_samples, frame, voice);
            });
        } else {
            // Idle. This chunk would otherwise be dropped here; retain the tail
            // of it so a capture starting late can still include it. Costs a
            // memcpy, and nothing at all while the window is 0.
            pre_roll.push(&raw, pre_roll_capacity(pre_roll_ms.load(Ordering::Relaxed)));
        }

        if belongs_to_active_capture && !raw.is_empty() {
            if let Some(error) = stream_errors.take_if_unhealthy() {
                log::error!(
                    "Microphone input stream became unhealthy before capture readiness ({error}); exiting the capture worker"
                );
                reject_starts_after_stream_error(&mut pending_start, Vec::new(), &error);
                report_audio_queue_overflow(&sample_queue, "before unhealthy-stream shutdown");
                stop_flag.store(true, Ordering::Release);
                return;
            }
            if let Some((started, ready_tx)) = pending_start.take() {
                let _ = ready_tx.send(Ok(()));
                log::debug!(
                    "first captured chunk ({:.1}ms of audio) processed {:?} after Cmd::Start",
                    chunk_ms,
                    started.elapsed()
                );
            }
        }
    }
}
