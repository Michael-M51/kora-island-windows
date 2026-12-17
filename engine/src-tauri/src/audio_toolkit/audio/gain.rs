//! Software input gain for captured microphone audio.
//!
//! Some microphones are quiet even with the operating system's own capture
//! level at maximum. Kora Voice applies this gain in the capture callback, upstream
//! of the resampler, the voice activity detector and the spectrum visualiser,
//! so a boosted signal reaches every consumer consistently. Placing it
//! upstream of the VAD matters: quiet frames would otherwise be classified as
//! noise and discarded before transcription ever sees them.
//!
//! Boosting a signal pushes peaks past full scale, and hard clamping there
//! produces audible distortion on exactly the loud syllables a transcriber
//! needs most. So samples pass through a soft knee instead, which is an
//! identity below [`SOFT_CLIP_KNEE`] and approaches full scale asymptotically
//! above it. The knee is chosen so the transfer function is smooth: its slope
//! is exactly 1.0 on both sides of the boundary, leaving no discontinuity to
//! hear.

/// Bounds for the user-facing gain control, in decibels.
///
/// The range is deliberately asymmetric. Boost is the point of the control, so
/// it reaches +30 dB (about 31.6x) for genuinely quiet capture chains, while
/// the cut side only needs enough range to tame a microphone that runs hot.
pub const MIN_GAIN_DB: f32 = -20.0;
pub const MAX_GAIN_DB: f32 = 30.0;

/// Neutral gain. At this value [`apply_gain`] is a guaranteed bypass.
pub const UNITY_GAIN_DB: f32 = 0.0;

/// Amplitude above which the soft knee begins compressing toward full scale.
const SOFT_CLIP_KNEE: f32 = 0.8;

/// Clamp a decibel value to the supported range, mapping NaN to unity.
///
/// Settings arrive from a JSON store that a user can hand-edit, so this treats
/// an unusable value as "no gain" rather than propagating it into the audio
/// thread.
pub fn clamp_gain_db(db: f32) -> f32 {
    if db.is_nan() {
        return UNITY_GAIN_DB;
    }
    db.clamp(MIN_GAIN_DB, MAX_GAIN_DB)
}

/// Convert a decibel gain to a linear multiplier, clamped to the valid range.
pub fn db_to_linear(db: f32) -> f32 {
    10f32.powf(clamp_gain_db(db) / 20.0)
}

/// Apply a smooth limiter to a single sample.
///
/// Below the knee this returns the sample unchanged. Above it, the excess is
/// compressed by `over / (over + range)`, which is 0 at the knee and tends to
/// 1 as the input grows, so the output approaches but never reaches full
/// scale. Both the value and the slope are continuous at the knee.
pub fn soft_clip(sample: f32) -> f32 {
    let magnitude = sample.abs();

    // An infinite or NaN sample would poison the arithmetic below; a broken
    // driver should cost one clipped sample, not a buffer of NaN.
    if !magnitude.is_finite() {
        return if sample.is_nan() {
            0.0
        } else {
            1.0f32.copysign(sample)
        };
    }

    if magnitude <= SOFT_CLIP_KNEE {
        return sample;
    }

    let over = magnitude - SOFT_CLIP_KNEE;
    let range = 1.0 - SOFT_CLIP_KNEE;
    let compressed = SOFT_CLIP_KNEE + range * (over / (over + range));
    compressed.copysign(sample)
}

/// Multiply `samples` in place by `linear_gain`, limiting the result.
///
/// A linear gain of exactly 1.0 is a bypass, so leaving the control at
/// [`UNITY_GAIN_DB`] reproduces the untouched capture path bit for bit.
pub fn apply_gain(samples: &mut [f32], linear_gain: f32) {
    if linear_gain == 1.0 {
        return;
    }

    for sample in samples {
        *sample = soft_clip(*sample * linear_gain);
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    /// Sweep helper: every sample the soft knee could ever see, and then some.
    fn sweep() -> Vec<f32> {
        (-4000..=4000).map(|step| step as f32 / 1000.0).collect()
    }

    #[test]
    fn unity_gain_leaves_samples_bit_for_bit_untouched() {
        let original = vec![0.0, 0.25, -0.25, 0.9, -0.9, 1.0, -1.0];
        let mut samples = original.clone();

        apply_gain(&mut samples, db_to_linear(UNITY_GAIN_DB));

        assert_eq!(samples, original);
    }

    #[test]
    fn db_to_linear_matches_known_decibel_values() {
        assert!((db_to_linear(0.0) - 1.0).abs() < 1e-6);
        assert!((db_to_linear(20.0) - 10.0).abs() < 1e-4);
        assert!((db_to_linear(-20.0) - 0.1).abs() < 1e-6);
        // +6 dB is the conventional "double the amplitude" step.
        assert!((db_to_linear(6.0) - 2.0).abs() < 0.01);
    }

    #[test]
    fn gain_is_clamped_to_the_supported_range() {
        assert_eq!(clamp_gain_db(1000.0), MAX_GAIN_DB);
        assert_eq!(clamp_gain_db(-1000.0), MIN_GAIN_DB);
        assert_eq!(clamp_gain_db(f32::NAN), UNITY_GAIN_DB);
        assert_eq!(db_to_linear(f32::INFINITY), db_to_linear(MAX_GAIN_DB));
    }

    #[test]
    fn a_quiet_signal_is_boosted_proportionally() {
        let mut samples = vec![0.01, -0.01, 0.02];
        apply_gain(&mut samples, db_to_linear(20.0));

        // 20 dB is 10x, and all of these stay well below the knee, so the
        // boost must be exact rather than compressed.
        assert!((samples[0] - 0.1).abs() < 1e-5);
        assert!((samples[1] + 0.1).abs() < 1e-5);
        assert!((samples[2] - 0.2).abs() < 1e-5);
    }

    #[test]
    fn soft_clip_leaves_samples_below_the_knee_untouched() {
        for sample in sweep().into_iter().filter(|s| s.abs() <= SOFT_CLIP_KNEE) {
            assert_eq!(soft_clip(sample), sample);
        }
    }

    #[test]
    fn soft_clip_never_exceeds_full_scale() {
        for sample in sweep() {
            assert!(soft_clip(sample).abs() <= 1.0, "escaped at {sample}");
        }
        // Full scale is the asymptote, and f32 precision means an extreme
        // input rounds onto it exactly rather than merely approaching it.
        // Landing on full scale is correct; overshooting it would not be.
        assert!(soft_clip(1.0e9).abs() <= 1.0);
        assert!(soft_clip(-1.0e9).abs() <= 1.0);
    }

    #[test]
    fn soft_clip_stays_strictly_below_full_scale_for_realistic_audio() {
        // Anything a capture device can actually produce, boosted as far as
        // the control allows, must leave headroom rather than sit on the rail.
        let loudest_possible_input = 1.0 * db_to_linear(MAX_GAIN_DB);
        assert!(soft_clip(loudest_possible_input).abs() < 1.0);
    }

    #[test]
    fn soft_clip_preserves_sign_and_is_odd_symmetric() {
        for sample in sweep() {
            assert!(
                (soft_clip(sample) + soft_clip(-sample)).abs() < 1e-6,
                "asymmetric at {sample}"
            );
        }
    }

    #[test]
    fn soft_clip_is_monotonic_so_the_waveform_keeps_its_shape() {
        let mut previous = f32::NEG_INFINITY;
        for sample in sweep() {
            let clipped = soft_clip(sample);
            assert!(clipped >= previous, "went backwards at {sample}");
            previous = clipped;
        }
    }

    #[test]
    fn soft_clip_is_continuous_across_the_knee() {
        let below = soft_clip(SOFT_CLIP_KNEE - 1e-4);
        let at = soft_clip(SOFT_CLIP_KNEE);
        let above = soft_clip(SOFT_CLIP_KNEE + 1e-4);

        assert!((at - SOFT_CLIP_KNEE).abs() < 1e-6);
        // No audible step: the jump across the boundary stays on the order of
        // the step size itself, which is what "slope 1.0 on both sides" means.
        assert!((at - below).abs() < 1e-3);
        assert!((above - at).abs() < 1e-3);
    }

    #[test]
    fn boosting_never_pushes_a_buffer_past_full_scale() {
        let mut samples = sweep();
        apply_gain(&mut samples, db_to_linear(MAX_GAIN_DB));

        for sample in samples {
            assert!(sample.abs() <= 1.0, "clipped sample escaped: {sample}");
        }
    }

    #[test]
    fn non_finite_samples_are_contained_rather_than_propagated() {
        let mut samples = vec![f32::INFINITY, f32::NEG_INFINITY, f32::NAN];
        apply_gain(&mut samples, db_to_linear(6.0));

        assert_eq!(samples[0], 1.0);
        assert_eq!(samples[1], -1.0);
        assert_eq!(samples[2], 0.0);
    }

    #[test]
    fn cutting_attenuates_without_engaging_the_knee() {
        let mut samples = vec![1.0, -1.0];
        apply_gain(&mut samples, db_to_linear(-20.0));

        assert!((samples[0] - 0.1).abs() < 1e-5);
        assert!((samples[1] + 0.1).abs() < 1e-5);
    }
}
