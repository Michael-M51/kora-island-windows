use anyhow::Result;
use hound::{WavReader, WavSpec, WavWriter};
use log::debug;
use std::fs::OpenOptions;
use std::path::Path;

/// Look for a sustained rise in the last 400 ms of speech. Work backwards
/// from the last audible frame so trailing silence and recorder padding
/// don't hide an emphasized ending.
pub(crate) fn has_emphatic_ending(samples: &[f32]) -> bool {
    const FRAME: usize = crate::audio_toolkit::constants::WHISPER_SAMPLE_RATE as usize / 25;
    const QUIET: f32 = 0.0001; // -40 dBFS, mean square
    let mut power = samples
        .rchunks_exact(FRAME)
        .map(|frame| frame.iter().map(|x| x * x).sum::<f32>() / FRAME as f32)
        .skip_while(|p| *p < QUIET);
    let ending: Vec<_> = power.by_ref().take(10).collect();
    let mut baseline = 0.0;
    let mut count = 0;
    for p in power.take(60).filter(|p| *p >= QUIET) {
        baseline += p;
        count += 1;
    }

    // Require a 6 dB rise over nearby speech and at least -20 dBFS.
    // For a short shout with no reference level, require -12 dBFS instead.
    let threshold = if count >= 8 {
        (4.0 * baseline / count as f32).max(0.01)
    } else {
        0.063
    };
    ending.iter().take(5).any(|&p| p >= threshold)
        && ending.iter().filter(|&&p| p >= threshold).count() >= 4
}

/// Read a WAV file and return normalised f32 samples.
pub fn read_wav_samples<P: AsRef<Path>>(file_path: P) -> Result<Vec<f32>> {
    let reader = WavReader::open(file_path.as_ref())?;
    let samples = reader
        .into_samples::<i16>()
        .map(|s| s.map(|v| v as f32 / i16::MAX as f32))
        .collect::<Result<Vec<f32>, _>>()?;
    Ok(samples)
}

/// Verify a WAV file by reading it back and checking the sample count.
pub fn verify_wav_file<P: AsRef<Path>>(file_path: P, expected_samples: usize) -> Result<()> {
    let reader = WavReader::open(file_path.as_ref())?;
    let actual_samples = reader.len() as usize;
    if actual_samples != expected_samples {
        anyhow::bail!(
            "WAV sample count mismatch: expected {}, got {}",
            expected_samples,
            actual_samples
        );
    }
    Ok(())
}

/// Save audio samples as a WAV file
pub fn save_wav_file<P: AsRef<Path>>(file_path: P, samples: &[f32]) -> Result<()> {
    let spec = WavSpec {
        channels: 1,
        sample_rate: 16000,
        bits_per_sample: 16,
        sample_format: hound::SampleFormat::Int,
    };

    // History recordings are immutable. Refuse to overwrite an existing file
    // even if a future filename regression accidentally produces a collision.
    let file = OpenOptions::new()
        .write(true)
        .create_new(true)
        .open(file_path.as_ref())?;
    let mut writer = WavWriter::new(file, spec)?;

    // Convert f32 samples to i16 for WAV
    for sample in samples {
        let sample_i16 = (sample * i16::MAX as f32) as i16;
        writer.write_sample(sample_i16)?;
    }

    writer.finalize()?;
    debug!("Saved WAV file: {:?}", file_path.as_ref());
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn emphasis_detects_a_loud_finish_or_short_shout_despite_silence() {
        let mut audio = vec![0.04; 16000];
        audio.extend([0.18; 4800]);
        audio.extend([0.0; 16000]);
        assert!(has_emphatic_ending(&audio));
        assert!(has_emphatic_ending(&[0.35; 6400]));
    }

    #[test]
    fn emphasis_ignores_normal_speech_quiet_changes_and_brief_peaks() {
        assert!(!has_emphatic_ending(&[]));
        assert!(!has_emphatic_ending(&[0.0; 16000]));
        assert!(!has_emphatic_ending(&[0.12; 16000]));
        let mut audio = vec![0.015; 16000];
        audio.extend([0.08; 6400]);
        assert!(!has_emphatic_ending(&audio));
        audio.extend([0.9; 640]);
        assert!(!has_emphatic_ending(&audio));
        audio.extend([0.4; 6400]);
        audio.extend([0.04; 6400]);
        assert!(!has_emphatic_ending(&audio));
    }

    #[test]
    fn saving_a_recording_never_overwrites_an_existing_file() {
        let directory = tempfile::tempdir().unwrap();
        let path = directory.path().join("recording.wav");
        save_wav_file(&path, &[0.0, 0.25, -0.25]).unwrap();
        let original = std::fs::read(&path).unwrap();

        assert!(save_wav_file(&path, &[1.0]).is_err());
        assert_eq!(std::fs::read(&path).unwrap(), original);
    }
}
