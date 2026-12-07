//! Input conditioning: neural noise suppression (RNNoise via nnnoiseless)
//! applied to the 48 kHz mono input before neural conversion and the acoustic
//! chain. The stage is fully bypassed (bit-transparent) when disabled.
//!
//! Frame adaptation: the pump produces variable-size resampled chunks while
//! RNNoise consumes exactly 480-sample (10 ms) frames. Input accumulates into
//! complete frames; output drains 1:1. The only starve window is the initial
//! partial frame after (re)enabling — a bounded one-time priming delay of at
//! most 10 ms, emitted as silence.
//!
//! Scaling: nnnoiseless follows the RNNoise convention — samples are in the
//! 16-bit integer range ±32768, not ±1.0.

use nnnoiseless::DenoiseState;
use std::collections::VecDeque;

const SCALE: f32 = 32768.0;
const INV_SCALE: f32 = 1.0 / 32768.0;

pub struct NoiseSuppressor {
    state: Box<DenoiseState<'static>>,
    inbuf: Vec<f32>,
    outbuf: VecDeque<f32>,
    enabled: bool,
    /// cumulative input frames processed — for diagnostics/telemetry
    frames: u64,
}

impl NoiseSuppressor {
    pub fn new() -> Self {
        Self {
            state: DenoiseState::new(),
            inbuf: Vec::with_capacity(DenoiseState::FRAME_SIZE * 2),
            outbuf: VecDeque::with_capacity(DenoiseState::FRAME_SIZE * 2),
            enabled: false,
            frames: 0,
        }
    }

    /// Toggle live. Enabling resets adaptation buffers so stale audio from
    /// before the disabled window can never leak into the output; the RNN
    /// state itself is recreated for deterministic behavior.
    pub fn set_enabled(&mut self, enabled: bool) {
        if enabled == self.enabled {
            return;
        }
        self.enabled = enabled;
        self.inbuf.clear();
        self.outbuf.clear();
        self.state = DenoiseState::new();
        self.frames = 0;
    }

    pub fn enabled(&self) -> bool {
        self.enabled
    }

    pub fn frames(&self) -> u64 {
        self.frames
    }

    /// Process `input` into `output` (same length). When disabled the input is
    /// copied untouched. When enabled, output drains the denoised stream 1:1;
    /// the initial priming window emits zeros (never stale or raw audio).
    pub fn process(&mut self, input: &[f32], output: &mut [f32]) {
        debug_assert_eq!(input.len(), output.len());
        if !self.enabled {
            output.copy_from_slice(input);
            return;
        }
        self.inbuf.extend(input.iter().map(|s| s * SCALE));
        let frame = DenoiseState::FRAME_SIZE;
        let mut tmp_in = [0.0f32; DenoiseState::FRAME_SIZE];
        let mut tmp_out = [0.0f32; DenoiseState::FRAME_SIZE];
        while self.inbuf.len() >= frame {
            tmp_in.copy_from_slice(&self.inbuf[..frame]);
            self.state.process_frame(&mut tmp_out, &tmp_in);
            self.outbuf.extend(tmp_out.iter().map(|s| s * INV_SCALE));
            self.inbuf.drain(..frame);
            self.frames += 1;
        }
        for slot in output.iter_mut() {
            *slot = self.outbuf.pop_front().unwrap_or(0.0);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn tone(freq: f32, rate: f32, n: usize, phase: &mut f32) -> Vec<f32> {
        (0..n)
            .map(|_| {
                let s = (2.0 * std::f32::consts::PI * freq * *phase / rate).sin();
                *phase += 1.0;
                s
            })
            .collect()
    }

    #[test]
    fn bypass_is_bit_transparent() {
        let mut ns = NoiseSuppressor::new();
        let mut phase = 0.0;
        let input = tone(220.0, 48000.0, 1000, &mut phase);
        let mut output = vec![0.0f32; input.len()];
        ns.process(&input, &mut output);
        assert_eq!(input, output, "disabled stage must pass samples exactly");
    }

    #[test]
    fn enabled_output_length_matches_and_stays_finite() {
        let mut ns = NoiseSuppressor::new();
        ns.set_enabled(true);
        let mut phase = 0.0;
        // irregular chunk sizes stress the frame adaptation
        for chunk in &[237usize, 480, 113, 960, 240, 55] {
            let input = tone(220.0, 48000.0, *chunk, &mut phase);
            let mut output = vec![f32::NAN; input.len()];
            ns.process(&input, &mut output);
            assert_eq!(output.len(), input.len());
            assert!(output.iter().all(|s| s.is_finite()), "output must stay finite");
        }
        assert!(ns.frames() > 0, "complete frames must be processed");
    }

    #[test]
    fn steady_state_tracks_input_rate() {
        let mut ns = NoiseSuppressor::new();
        ns.set_enabled(true);
        let mut phase = 0.0;
        // after priming, output RMS must converge toward input RMS for a tone
        let mut tail_in = 0.0f32;
        let mut tail_out = 0.0f32;
        let mut count = 0.0f32;
        for _ in 0..200 {
            let input = tone(220.0, 48000.0, 480, &mut phase);
            let mut output = vec![0.0f32; input.len()];
            ns.process(&input, &mut output);
            // measure only the settled tail
            tail_in = input.iter().map(|s| s * s).sum::<f32>();
            tail_out = output.iter().map(|s| s * s).sum::<f32>();
            count = 1.0;
        }
        let _ = count;
        // a strong sustained tone must survive suppression: output energy is
        // a substantial fraction of input energy, not suppressed to noise floor
        assert!(
            tail_out > tail_in * 0.25,
            "tone was over-suppressed: in {tail_in} out {tail_out}"
        );
    }

    #[test]
    fn speech_in_noise_snr_improves() {
        // the user-relevant metric: a sustained voice-like tone in stationary
        // noise. The tone must survive within a fraction of a dB while the
        // noise floor drops — measured after model warm-up, steady state.
        fn measure(sig: &[f32], freq: f32, rate: f32) -> (f64, f64) {
            let mut re = 0.0f64;
            let mut im = 0.0f64;
            for (i, s) in sig.iter().enumerate() {
                let ph = 2.0 * std::f64::consts::PI * freq as f64 * i as f64 / rate as f64;
                re += *s as f64 * ph.cos();
                im -= *s as f64 * ph.sin();
            }
            let n = sig.len() as f64;
            let tone_power = 2.0 * (re * re + im * im).sqrt() / n;
            let tone_energy = tone_power * tone_power / 2.0;
            let total: f64 = sig.iter().map(|s| (*s as f64).powi(2)).sum::<f64>() / n;
            (tone_energy, (total - tone_energy).max(1e-12))
        }

        let mut ns = NoiseSuppressor::new();
        ns.set_enabled(true);
        let noise_amp = 0.05f32;
        let mut seed = 0x54321u32;
        let mut phase = 0.0f32;
        let mut in_sig = Vec::new();
        let mut out_sig = Vec::new();
        for frame_idx in 0..300 {
            let mut input = vec![0.0f32; 480];
            for slot in input.iter_mut() {
                seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
                let noise = (seed as f32 / u32::MAX as f32 - 0.5) * 2.0 * noise_amp;
                let t = phase;
                phase += 1.0;
                let tone = (2.0 * std::f32::consts::PI * 220.0 * t / 48000.0).sin() * 0.3;
                *slot = noise + tone;
            }
            let mut output = vec![0.0f32; 480];
            ns.process(&input, &mut output);
            if frame_idx >= 200 {
                in_sig.extend_from_slice(&input);
                out_sig.extend_from_slice(&output);
            }
        }
        let (it, ino) = measure(&in_sig, 220.0, 48000.0);
        let (ot, ono) = measure(&out_sig, 220.0, 48000.0);
        let tone_db = 10.0 * (ot / it).log10();
        let noise_db = 10.0 * (ono / ino).log10();
        assert!(
            tone_db > -1.0,
            "tone must survive suppression: {tone_db:.2} dB"
        );
        assert!(
            noise_db < -4.0,
            "noise floor must drop meaningfully: {noise_db:.2} dB"
        );
    }

    #[test]
    fn reenable_resets_priming_cleanly() {
        let mut ns = NoiseSuppressor::new();
        ns.set_enabled(true);
        let mut phase = 0.0;
        let input = tone(220.0, 48000.0, 480, &mut phase);
        let mut output = vec![0.0f32; 480];
        ns.process(&input, &mut output);
        ns.set_enabled(false);
        // disabled: bit transparent again
        let mut output2 = vec![0.0f32; 480];
        ns.process(&input, &mut output2);
        assert_eq!(input.to_vec(), output2);
        ns.set_enabled(true);
        assert_eq!(ns.frames(), 0, "re-enable must reset adaptation state");
    }
}
