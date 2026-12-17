//! Capturing system audio ("what the speakers are playing").
//!
//! On Windows this is WASAPI loopback, which cpal exposes by building an
//! *input* stream on an *output* device. The device therefore reports its
//! capabilities through the output-side calls, so config resolution cannot go
//! through `default_input_config` the way microphone capture does.

use cpal::traits::{DeviceTrait, HostTrait};

/// What a loopback probe found, so callers can report something actionable
/// rather than a bare failure.
#[derive(Debug, Clone, PartialEq, Eq)]
pub enum LoopbackSupport {
    /// The default output device yielded a usable capture config.
    Supported { device_name: String, config: String },
    /// A device was found but no capture config could be resolved.
    Unsupported { device_name: String, reason: String },
    /// There is no output device at all.
    NoOutputDevice,
}

/// Resolve a capture config for an output device.
///
/// Tries the input-side call first, because some drivers and virtual cables
/// present a genuine input face, then falls back to the output-side config,
/// which is what a real WASAPI loopback device reports.
///
/// Measured on a WASAPI output device (FiiO K11, 2026-08-24):
/// `default_input_config()` returns `Err(StreamTypeNotSupported)`,
/// `default_output_config()` returns 48 kHz, and `supported_input_configs()`
/// returns `Ok` with **zero** entries rather than an error. That last detail
/// matters: config enumeration in `recorder.rs` sees an empty iterator, finds
/// no match, and falls through to its existing "use the device default" path —
/// so no extra branch is needed there.
pub fn output_capture_config(device: &cpal::Device) -> Result<cpal::SupportedStreamConfig, String> {
    if let Ok(config) = device.default_input_config() {
        return Ok(config);
    }

    device
        .default_output_config()
        .map_err(|e| format!("no capture or output config available: {e}"))
}

/// Probe the default output device to see whether loopback capture is possible.
pub fn probe_default_output() -> LoopbackSupport {
    let host = crate::audio_toolkit::get_cpal_host();

    let Some(device) = host.default_output_device() else {
        return LoopbackSupport::NoOutputDevice;
    };

    let device_name = device.name().unwrap_or_else(|_| "Unknown".into());

    match output_capture_config(&device) {
        Ok(config) => LoopbackSupport::Supported {
            device_name,
            config: format!(
                "{} Hz, {} ch, {:?}",
                config.sample_rate().0,
                config.channels(),
                config.sample_format()
            ),
        },
        Err(reason) => LoopbackSupport::Unsupported {
            device_name,
            reason,
        },
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Hardware-dependent, so it does not run in the normal suite. This is the
    /// gate for the whole meeting-recording feature: run it explicitly and read
    /// the output.
    ///
    /// Run with:
    ///   cargo test --lib loopback_probe -- --ignored --nocapture
    #[test]
    #[ignore]
    fn loopback_probe_reports_default_output_capability() {
        let result = probe_default_output();
        println!("loopback probe: {result:?}");

        match result {
            LoopbackSupport::Supported { .. } => {}
            other => panic!("loopback not available: {other:?}"),
        }
    }

    /// Which output devices can actually be opened for capture. Informational —
    /// virtual devices legitimately cannot be, so this only requires that at
    /// least one works.
    ///
    /// Run with:
    ///   cargo test --lib output_capture_config -- --ignored --nocapture
    #[test]
    #[ignore]
    fn output_capture_config_resolves_for_at_least_one_output_device() {
        let host = crate::audio_toolkit::get_cpal_host();
        let devices: Vec<_> = host
            .output_devices()
            .expect("enumerate output devices")
            .collect();

        assert!(!devices.is_empty(), "no output devices to test");

        let mut any_ok = false;
        for device in devices {
            let name = device.name().unwrap_or_else(|_| "Unknown".into());
            match output_capture_config(&device) {
                Ok(config) => {
                    any_ok = true;
                    println!(
                        "  OK   {name}: {} Hz, {} ch",
                        config.sample_rate().0,
                        config.channels()
                    );
                }
                Err(e) => println!("  FAIL {name}: {e}"),
            }
        }

        assert!(any_ok, "no output device could be opened for capture");
    }
}
