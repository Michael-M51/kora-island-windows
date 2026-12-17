// Re-export all audio components
mod device;
mod gain;
mod loopback;
mod recorder;
mod resampler;
mod utils;
mod visualizer;

pub use device::{list_input_devices, list_output_devices, CpalDeviceInfo};
pub use gain::{
    apply_gain, clamp_gain_db, db_to_linear, soft_clip, MAX_GAIN_DB, MIN_GAIN_DB, UNITY_GAIN_DB,
};
pub use loopback::{output_capture_config, probe_default_output, LoopbackSupport};
pub use recorder::{
    is_microphone_access_denied, is_no_input_device_error, AudioRecorder, VadPolicy,
};
pub use resampler::FrameResampler;
pub(crate) use utils::has_emphatic_ending;
pub use utils::{read_wav_samples, save_wav_file, verify_wav_file};
pub use visualizer::AudioVisualiser;

/// Microphone state at a push-to-talk release check.
pub(crate) enum ReleaseInput {
    Quiet,
    /// Callback sequence distinguishes fresh input from a stalled stream.
    Active(u64),
}
