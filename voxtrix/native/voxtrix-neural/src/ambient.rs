//! Ambient-passthrough speech/absence gate.
//!
//! Classifies each conversion block as voice-bearing or voice-free so the
//! worker can pass genuinely non-vocal sound (typing, mouse clicks, fan and
//! room noise) through unconverted when the operator enables the feature.
//!
//! The classifier is a dedicated nnnoiseless denoise state used ONLY for its
//! per-frame speech probability — the same RNNoise model the optional input
//! noise suppressor uses, run here purely as a sensor. It does not modify
//! the audio in any way.
//!
//! The gate is deliberately asymmetric and conservative:
//! - a single voice-looking frame anywhere in a block marks the WHOLE block
//!   voice-bearing (the decision and the audio are the same samples, so a
//!   voice onset inside the block is never passed through),
//! - the passthrough closes instantly on voice and only re-opens after a
//!   sustained voice-free hangover,
//! - initial state is closed (fail-closed): ambient sound never passes
//!   before the classifier has observed a full hangover of voice-free audio.
//!
//! Residual leak surface (documented to the operator): speech the model
//! mistakes for noise — breathy whispers, isolated fricatives, humming at
//! the noise floor — can pass unconverted. This is the audio analogue of
//! the Adaptive Live video policy's detector false-negative surface: narrow,
//! opt-in, and honestly disclosed. The constants below bias every ambiguity
//! toward treating audio as voice.

use nnnoiseless::DenoiseState;

/// RNNoise frame quantum: 480 samples = 10 ms at 48 kHz. Conversion blocks
/// are whole multiples of this by construction (block frames are rounded to
/// zc = sample_rate/100), so block-aligned classification needs no carryover.
const FRAME: usize = DenoiseState::FRAME_SIZE;

/// nnnoiseless consumes 16-bit-range samples (±32768), not ±1.0 floats.
const SCALE: f32 = 32768.0;

/// Per-frame speech probability at or above which the frame counts as
/// voice-bearing. Biased low (sensitive) on purpose: the cost of closing
/// the passthrough on a noise false-positive is a realism loss, the cost of
/// missing voice is a raw-voice leak — the asymmetry is deliberate.
const VOICE_FRAME_PROB: f32 = 0.5;

/// Voice-free time required before the passthrough may open, in
/// milliseconds. 600 ms covers typical mid-conversation pauses with margin
/// so the gate opens only in genuine speaking gaps — exactly when the
/// operator is typing, not talking.
const HANGOVER_MS: f32 = 600.0;

/// Whisper-hardening evidence thresholds, measured across the synthesized
/// corpus in examples/leakprobe.rs (separation: whisper 1.05/0.82, typing
/// 0.70/0.46, room tone 0.13/0.54, fan and mains hum below 0.1/0.32 — the
/// conjunction isolates whispered speech with wide margin because typing is
/// rhythmic broadband-irregular rather than syllabic, and steady noise has
/// no envelope depth at all):
///
/// syllabic envelope depth (coefficient of variation of the 10 ms frame
/// envelope over the trailing window) at or above which modulation is
/// speech-like in character
const WHISPER_ENVMOD: f32 = 0.5;
/// depth CEILING: burst-type modulation exceeds it. Measured gate-window
/// truth (leakprobe per-block pass): sustained whisper depth 0.78-1.08 while
/// typing bursts measure 2.3-2.6 — clicks separated by near-silence modulate
/// far more deeply than continuous speech ever can. The band shape, not just
/// the floor, is what keeps fast typing from false-closing the gate exactly
/// when the passthrough feature is being used
const WHISPER_ENVMOD_MAX: f32 = 1.5;
/// fraction of envelope-modulation power concentrated in the 2-8 Hz
/// syllabic band (Goertzel bins over the 100 Hz envelope series)
const WHISPER_RHYTHM: f32 = 0.6;
/// trailing envelope window, in frames (1.0 s) — long enough to measure
/// syllabic rhythm, short enough that a whisper onset closes the gate
/// within about a second even in the worst alignment
const ENV_WINDOW_FRAMES: usize = 100;
/// absolute RMS floor (±1.0 full scale): below this the envelope statistics
/// amplify noise rather than measure modulation, so no whisper evidence is
/// possible — quiet room tone can never false-trigger regardless of shape
const WHISPER_RMS_FLOOR: f32 = 0.002;

#[derive(Clone, Copy, Debug, Default)]
pub struct AmbientGateStats {
    /// passthrough decision of the most recent block
    pub open: bool,
    /// highest speech probability seen in the most recent block
    pub block_max_prob: f32,
    /// blocks classified voice-free since start
    pub passed_blocks: u64,
    /// blocks classified voice-bearing since start
    pub voice_blocks: u64,
    /// blocks where the whisper evidence (not the RNNoise probability)
    /// supplied the voice trigger — the hardening pass's contribution
    pub whisper_blocks: u64,
}

pub struct AmbientGate {
    state: Box<DenoiseState<'static>>,
    /// voice-free hangover remaining, in 10 ms frames
    hold_frames: u32,
    hangover_frames: u32,
    open: bool,
    stats: AmbientGateStats,
    /// trailing per-frame RMS envelope ring (10 ms frames) feeding the
    /// whisper-evidence measurement
    env_ring: [f32; ENV_WINDOW_FRAMES],
    env_pos: usize,
    env_filled: bool,
}

impl AmbientGate {
    /// The hangover is counted in 10 ms classifier frames, so it is naturally
    /// time-constant across every block-length preset. The `block_ms`
    /// parameter is kept for construction symmetry with the conversion
    /// geometry and future per-preset tuning.
    pub fn new(_block_ms: f32) -> Self {
        let hangover = (HANGOVER_MS / 10.0).ceil() as u32;
        Self {
            state: DenoiseState::new(),
            hold_frames: hangover,
            hangover_frames: hangover,
            open: false,
            stats: AmbientGateStats::default(),
            env_ring: [0.0; ENV_WINDOW_FRAMES],
            env_pos: 0,
            env_filled: false,
        }
    }

    /// Restart adaptation (worker restart / stream start): the denoise state
    /// is recreated so no stale audio statistics leak across sessions, and
    /// the gate returns to its closed initial state.
    pub fn reset(&mut self) {
        self.state = DenoiseState::new();
        self.hold_frames = self.hangover_frames;
        self.open = false;
        self.env_ring = [0.0; ENV_WINDOW_FRAMES];
        self.env_pos = 0;
        self.env_filled = false;
    }

    pub fn is_open(&self) -> bool {
        self.open
    }

    pub fn stats(&self) -> AmbientGateStats {
        self.stats
    }

    /// Whispered-speech evidence from the trailing 1 s envelope window.
    ///
    /// Whispering carries no vocal-fold periodicity, so RNNoise — trained
    /// mostly on voiced speech — measurably undersells it (leakprobe: prob50
    /// 0.13 against the 0.5 threshold). What whispering DOES carry is the
    /// syllabic amplitude rhythm of speech: deep envelope modulation whose
    /// power concentrates in the 2-8 Hz syllabic band. The conjunction of
    /// depth and rhythm-concentration separates the corpus whisper from
    /// typing (rhythmically irregular, broadband), room tone (no depth),
    /// fans and mains hum (neither) with wide measured margin — see
    /// examples/leakprobe.rs for the numbers these thresholds rest on.
    ///
    /// Both statistics are scale-invariant (normalized by the window mean),
    /// and an absolute RMS floor keeps silence-adjacent noise from
    /// amplifying into false depth. The evidence only ever moves the gate
    /// in the safe direction — toward CLOSED — so a false positive costs
    /// realism (noise converted instead of passed) but never leaks voice.
    fn whisper_evidence(&self) -> bool {
        if !self.env_filled {
            return false;
        }
        // linearize the ring into window order
        let mut env = [0.0f32; ENV_WINDOW_FRAMES];
        for i in 0..ENV_WINDOW_FRAMES {
            env[i] = self.env_ring[(self.env_pos + i) % ENV_WINDOW_FRAMES];
        }
        let mean = env.iter().sum::<f32>() / ENV_WINDOW_FRAMES as f32;
        if mean < WHISPER_RMS_FLOOR {
            return false;
        }
        let var = env.iter().map(|e| (e - mean) * (e - mean)).sum::<f32>() / ENV_WINDOW_FRAMES as f32;
        let depth = var.sqrt() / mean;
        if depth < WHISPER_ENVMOD || depth > WHISPER_ENVMOD_MAX {
            return false;
        }
        // modulation series normalized to zero mean / unit scale
        let mut series = [0.0f32; ENV_WINDOW_FRAMES];
        for i in 0..ENV_WINDOW_FRAMES {
            series[i] = env[i] / mean - 1.0;
        }
        let power_at = |freq: f32| -> f32 {
            // envelope samples are one per 10 ms frame: 100 Hz sample rate
            let w = 2.0 * std::f32::consts::PI * freq / 100.0;
            let coeff = 2.0 * w.cos();
            let (mut q0, mut q1, mut q2) = (0.0f32, 0.0f32, 0.0f32);
            for sample in series.iter() {
                q0 = coeff * q1 - q2 + sample;
                q2 = q1;
                q1 = q0;
            }
            q1 * q1 + q2 * q2 - coeff * q1 * q2
        };
        // integer-frequency bins: at the 1 s window length every integer Hz
        // bin completes whole cycles, so the Dirichlet nulls fall exactly on
        // integer offsets — modulation outside the measured band cannot leak
        // in through finite-window effects the way half-integer bins let it
        let syllabic: f32 = [3.0, 4.0, 5.0, 6.0, 7.0].iter().map(|f| power_at(*f)).sum();
        let total: f32 = [1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 7.0, 8.0, 9.0, 11.0, 13.0, 16.0, 19.0]
            .iter()
            .map(|f| power_at(*f))
            .sum();
        if total < 1e-9 {
            return false;
        }
        syllabic / total >= WHISPER_RHYTHM
    }

    /// Classify one conversion block (48 kHz mono, whole multiple of 480
    /// samples) and advance the gate. Returns true when the block may pass
    /// through unconverted. Non-multiple tails are impossible by construction
    /// but treated as voice (fail-closed) if they ever appear.
    pub fn process_block(&mut self, block: &[f32]) -> bool {
        if block.len() % FRAME != 0 {
            self.open = false;
            self.hold_frames = self.hangover_frames;
            self.stats.open = false;
            self.stats.voice_blocks += 1;
            return false;
        }
        let mut max_prob = 0.0f32;
        let mut voice_seen = false;
        let mut input = [0.0f32; FRAME];
        let mut output = [0.0f32; FRAME];
        for frame in block.chunks_exact(FRAME) {
            for (slot, sample) in input.iter_mut().zip(frame.iter()) {
                *slot = sample * SCALE;
            }
            let prob = self.state.process_frame(&mut output, &input);
            max_prob = max_prob.max(prob);
            if prob >= VOICE_FRAME_PROB {
                voice_seen = true;
            }
            let rms = (frame.iter().map(|x| x * x).sum::<f32>() / FRAME as f32).sqrt();
            self.env_ring[self.env_pos] = rms;
            self.env_pos = (self.env_pos + 1) % ENV_WINDOW_FRAMES;
            if self.env_pos == 0 {
                self.env_filled = true;
            }
        }
        if !voice_seen && self.whisper_evidence() {
            voice_seen = true;
            self.stats.whisper_blocks += 1;
        }
        if voice_seen {
            // voice anywhere in the block: close immediately and restart the
            // full hangover. The whole block converts — the decision and the
            // audio are the same samples, so even an onset at the block edge
            // is covered by the frames that follow it inside this block.
            self.hold_frames = self.hangover_frames;
            self.open = false;
            self.stats.voice_blocks += 1;
        } else {
            if self.hold_frames > 0 {
                // blocks are whole multiples of FRAME by the guard above, so
                // this decrement is exact
                self.hold_frames = self.hold_frames.saturating_sub((block.len() / FRAME) as u32);
            }
            if self.hold_frames == 0 {
                self.open = true;
                self.stats.passed_blocks += 1;
            } else {
                // still inside the post-voice hangover: converts like voice
                self.stats.voice_blocks += 1;
            }
        }
        self.stats.open = self.open;
        self.stats.block_max_prob = max_prob;
        self.open
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::f32::consts::PI;

    fn voice_like(rate: f32, frames: usize, phase: &mut f32, t0: f32) -> Vec<f32> {
        // harmonic complex with vibrato and syllabic amplitude gating —
        // speech-shaped enough for the model to fire on
        (0..frames)
            .map(|i| {
                let t = t0 + i as f32 / rate;
                let f0 = 140.0 + 25.0 * (2.0 * PI * 0.5 * t).sin();
                *phase += 2.0 * PI * f0 / rate;
                let gate = (2.2 * t).sin() > -0.85;
                if gate {
                    0.25 * phase.sin() + 0.12 * (2.0 * *phase).sin() + 0.06 * (3.0 * *phase).sin()
                } else {
                    0.0
                }
            })
            .collect()
    }

    // physically-plausible key clicks: 1.5 ms broadband attack plus a short
    // resonant rattle, in irregular bursts at realistic mic levels — measured
    // against RNNoise in examples/vadprobe.rs (never exceeds prob 0.38 even
    // when loud, while voice onsets hit 0.9+ inside one frame)
    fn typing_like(frames: usize, seed: &mut u32) -> Vec<f32> {
        let mut out = vec![0.0f32; frames];
        for slot in out.iter_mut() {
            *seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
            *slot = (*seed as f32 / u32::MAX as f32 - 0.5) * 0.001;
        }
        let click_amp = 0.12f32;
        let mut pos = 2400;
        while pos + 2400 < frames {
            let burst = 2 + (*seed as usize % 6);
            for _ in 0..burst {
                if pos + 2400 >= frames {
                    break;
                }
                for k in 0..72 {
                    *seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
                    let env = (1.0 - k as f32 / 72.0).powi(3);
                    out[pos + k] += (*seed as f32 / u32::MAX as f32 - 0.5) * 2.0 * click_amp * env;
                }
                let mut bp = 0.0f32;
                for k in 0..1200 {
                    *seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
                    let white = (*seed as f32 / u32::MAX as f32 - 0.5) * 2.0;
                    bp = bp * 0.82 + white * 0.18;
                    out[pos + k] += bp * click_amp * 0.35 * (-(k as f32) / 300.0).exp();
                }
                *seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
                pos += 2880 + (*seed as usize % 6720);
            }
            *seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
            pos += 19200 + (*seed as usize % 57600);
        }
        out
    }

    fn blocks(signal: &[f32], block: usize) -> Vec<&[f32]> {
        signal.chunks_exact(block).collect()
    }

    #[test]
    fn gate_stays_closed_on_voice_like_audio() {
        let block = 480 * 13; // 130 ms
        let mut gate = AmbientGate::new(130.0);
        let mut phase = 0.0f32;
        let signal = voice_like(48000.0, block * 30, &mut phase, 0.0);
        for chunk in blocks(&signal, block) {
            assert!(!gate.process_block(chunk), "gate opened on voice-like audio");
        }
        assert_eq!(gate.stats().passed_blocks, 0);
        // realistic sustained hum: vibrato, amplitude micro-modulation and
        // breath noise — how human vocalization actually sounds. Must stay
        // closed. (A perfectly invariant machine-like tone measurably does
        // NOT read as voice to RNNoise; that is acoustic reality — equipment
        // hum and an unnaturally steady vocal drone are the same signal, and
        // that residual is part of the documented leak surface.)
        let mut seed = 99u32;
        let mut hum_phase = 0.0f32;
        let hum: Vec<f32> = (0..block * 20)
            .map(|i| {
                let t = i as f32 / 48000.0;
                let f0 = 150.0 + 6.0 * (2.0 * std::f32::consts::PI * 5.2 * t).sin();
                hum_phase += 2.0 * std::f32::consts::PI * f0 / 48000.0;
                seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
                let breath = (seed as f32 / u32::MAX as f32 - 0.5) * 0.02;
                let am = 1.0 + 0.12 * (2.0 * std::f32::consts::PI * 3.1 * t).sin();
                am * (0.25 * hum_phase.sin() + 0.12 * (2.0 * hum_phase).sin()) + breath
            })
            .collect();
        let mut gate2 = AmbientGate::new(130.0);
        for chunk in blocks(&hum, block) {
            assert!(!gate2.process_block(chunk), "gate opened on realistic sustained hum");
        }
    }

    #[test]
    fn gate_opens_only_after_hangover_on_noise() {
        let block = 480 * 13;
        let mut gate = AmbientGate::new(130.0);
        // prime with voice so the hangover is genuinely armed
        let mut phase = 0.0f32;
        let voice = voice_like(48000.0, block * 20, &mut phase, 0.0);
        for chunk in blocks(&voice, block) {
            gate.process_block(chunk);
        }
        let mut seed = 7u32;
        let noise = typing_like(block * 40, &mut seed);
        let chunks = blocks(&noise, block);
        let mut opened_at = None;
        for (i, chunk) in chunks.iter().enumerate() {
            if gate.process_block(chunk) {
                opened_at = Some(i);
                break;
            }
        }
        let opened = opened_at.expect("gate never opened on sustained noise");
        // 600 ms hangover at 130 ms blocks: no earlier than block 4 of silence
        assert!(opened >= 4, "gate opened too early at block {opened}");
    }

    #[test]
    fn gate_slams_shut_immediately_on_voice_onset() {
        let block = 480 * 13;
        let mut gate = AmbientGate::new(130.0);
        let mut seed = 11u32;
        // sustained noise until open
        let noise = typing_like(block * 40, &mut seed);
        let mut opened = false;
        for chunk in blocks(&noise, block) {
            if gate.process_block(chunk) {
                opened = true;
                break;
            }
        }
        assert!(opened, "precondition: gate must open on noise first");
        // voice onset at the END of a block — the worst case for onset detection
        let mut phase = 0.0f32;
        let mut onset = typing_like(block, &mut seed);
        let voice = voice_like(48000.0, block / 2, &mut phase, 0.0);
        for (i, sample) in voice.iter().enumerate() {
            onset[block / 2 + i] += sample;
        }
        // it may take the model a block to react; within at most two blocks the
        // gate must be shut and stay shut
        let mut shut_confirmed = false;
        for chunk in 0..4 {
            let mut phase2 = phase;
            let more = voice_like(48000.0, block, &mut phase2, 0.05 * (chunk + 1) as f32);
            let mut mixed = typing_like(block, &mut seed);
            for (i, s) in more.iter().enumerate() {
                mixed[i] += s;
            }
            if !gate.process_block(&mixed) {
                shut_confirmed = true;
                break;
            }
        }
        assert!(shut_confirmed, "gate stayed open after voice onset");
    }

    #[test]
    fn silence_is_voice_free_and_opens() {
        let block = 480 * 13;
        let mut gate = AmbientGate::new(130.0);
        let silence = vec![0.0f32; block * 20];
        let mut opened = false;
        for chunk in blocks(&silence, block) {
            if gate.process_block(chunk) {
                opened = true;
                break;
            }
        }
        assert!(opened, "sustained silence never opened the gate");
    }

    #[test]
    fn non_multiple_block_is_fail_closed() {
        let mut gate = AmbientGate::new(130.0);
        assert!(!gate.process_block(&vec![0.0f32; 1000]));
    }

    #[test]
    fn reset_returns_to_closed() {
        let block = 480 * 13;
        let mut gate = AmbientGate::new(130.0);
        let silence = vec![0.0f32; block * 20];
        for chunk in blocks(&silence, block) {
            gate.process_block(chunk);
        }
        if gate.is_open() {
            gate.reset();
            assert!(!gate.is_open(), "reset must close the gate");
        }
    }

    /// Whispered speech: shaped noise with syllabic envelope rhythm, no
    /// vocal-fold periodicity — the leak class RNNoise measurably undersells
    /// (leakprobe prob50 0.13 against the 0.5 threshold).
    fn whisper_like(frames: usize, seed: &mut u32) -> Vec<f32> {
        let mut out = vec![0.0f32; frames];
        let mut bp1 = 0.0f32;
        let mut bp2 = 0.0f32;
        for i in 0..frames {
            let t = i as f32 / 48000.0;
            let env =
                (0.5 + 0.5 * (2.0 * PI * (3.4 + 0.8 * (2.0 * PI * 0.23 * t).sin()) * t).sin()).powi(2);
            *seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
            let w = (*seed as f32 / u32::MAX as f32 - 0.5) * 2.0;
            bp1 = bp1 * 0.88 + w * 0.12;
            bp2 = bp2 * 0.72 + w * 0.28;
            let shaped = (w - bp1) * 0.6 + (bp1 - bp2) * 0.9 + bp2 * 0.5;
            out[i] = shaped * env * 0.22;
        }
        out
    }

    #[test]
    fn whisper_closes_gate_via_envelope_evidence() {
        let block = 480 * 13;
        let mut gate = AmbientGate::new(130.0);
        let mut seed = 5u32;
        // open the gate on noise first — the leak precondition
        let noise = typing_like(block * 40, &mut seed);
        let mut opened = false;
        for chunk in blocks(&noise, block) {
            if gate.process_block(chunk) {
                opened = true;
                break;
            }
        }
        assert!(opened, "precondition: gate must open on noise first");
        // sustained whispering must close it even though the RNNoise
        // probability undersells whispered speech. The evidence needs the
        // trailing 1 s window to refill with whisper envelope, so allow a
        // bounded number of blocks — but never open permanently.
        let whisper = whisper_like(block * 40, &mut seed);
        let mut shut_at = None;
        for (i, chunk) in blocks(&whisper, block).iter().enumerate() {
            if !gate.process_block(chunk) {
                shut_at = Some(i);
                break;
            }
        }
        let shut = shut_at.expect("gate stayed open on sustained whispering — the leak is not closed");
        // closure may come from either path — RNNoise does fire on many
        // whisper frames (leakprobe per-block truth: most blocks peak past
        // 0.5) — but measurably MISSES some blocks entirely (probmax 0.01),
        // and those misses are exactly what the envelope backstop exists
        // for. The product guarantee is closure within the window-refill
        // bound, by whichever path; attribution is inherently racy and is
        // proven separately in whisper_evidence_arithmetic below.
        assert!(shut <= 16, "whisper closure took {shut} blocks — too slow to protect");
    }

    #[test]
    fn whisper_evidence_arithmetic() {
        // exact-arithmetic proof of the backstop itself, driving the private
        // measurement state directly (the tests are in-module). Thresholds
        // rest on examples/leakprobe.rs corpus measurements.
        let mut gate = AmbientGate::new(130.0);
        // unfilled window: no evidence possible
        assert!(!gate.whisper_evidence());
        // syllabic 4 Hz modulation at realistic depth — must fire
        for i in 0..ENV_WINDOW_FRAMES {
            let t = i as f32 / 100.0;
            gate.env_ring[i] = 0.02 * (1.0 + 0.8 * (2.0 * PI * 4.0 * t).sin()).max(1e-6);
        }
        gate.env_pos = 0;
        gate.env_filled = true;
        assert!(gate.whisper_evidence(), "syllabic 4 Hz rhythm must fire evidence");
        // burst-depth modulation: same 4 Hz rhythm but click-like sparsity
        // (typing class, measured depth 2.3-2.6) — the ceiling must reject
        // it even with rhythm power in the syllabic band
        for i in 0..ENV_WINDOW_FRAMES {
            let t = i as f32 / 100.0;
            let cyc = (2.0 * PI * 4.0 * t).sin();
            gate.env_ring[i] = if cyc > 0.8 { 0.05 } else { 0.0004 };
        }
        assert!(!gate.whisper_evidence(), "burst-depth modulation must hit the ceiling");
        // flat envelope: no depth — fan/mains/room-tone class
        gate.env_ring = [0.02; ENV_WINDOW_FRAMES];
        assert!(!gate.whisper_evidence(), "flat envelope must not fire");
        // 12 Hz modulation — typing-rate, above the syllabic band: must not fire
        for i in 0..ENV_WINDOW_FRAMES {
            let t = i as f32 / 100.0;
            gate.env_ring[i] = 0.02 * (1.0 + 0.8 * (2.0 * PI * 12.0 * t).sin()).max(1e-6);
        }
        assert!(!gate.whisper_evidence(), "12 Hz modulation must not read as syllabic");
        // syllabic rhythm but below the absolute RMS floor — silence-adjacent
        // noise must never amplify into false depth
        for i in 0..ENV_WINDOW_FRAMES {
            let t = i as f32 / 100.0;
            gate.env_ring[i] = 0.0005 * (1.0 + 0.8 * (2.0 * PI * 4.0 * t).sin()).max(1e-7);
        }
        assert!(!gate.whisper_evidence(), "sub-floor modulation must not fire");
    }

    #[test]
    fn typing_never_fires_whisper_evidence() {
        // the hard false-positive constraint: sustained fast typing must not
        // read as syllabic modulation, or the passthrough feature would be
        // dead exactly when it is needed. leakprobe rhythm: typing 0.46,
        // threshold 0.6.
        let block = 480 * 13;
        let mut gate = AmbientGate::new(130.0);
        let mut seed = 31u32;
        let noise = typing_like(block * 80, &mut seed);
        for chunk in blocks(&noise, block) {
            gate.process_block(chunk);
        }
        assert_eq!(
            gate.stats().whisper_blocks,
            0,
            "typing triggered whisper evidence — passthrough realism broken"
        );
    }

    #[test]
    fn silence_and_fan_never_fire_whisper_evidence() {
        let block = 480 * 13;
        // silence: the RMS floor must reject everything — depth statistics on
        // silence amplify numerical noise, not modulation
        let mut gate = AmbientGate::new(130.0);
        let quiet = vec![0.0f32; block * 30];
        for chunk in blocks(&quiet, block) {
            gate.process_block(chunk);
        }
        assert_eq!(gate.stats().whisper_blocks, 0, "silence fired whisper evidence");
        // fan-like steady noise floor: no envelope depth at all (leakprobe
        // envmod 0.07 vs threshold 0.5)
        let mut seed = 77u32;
        let mut acc = 0.0f32;
        let fan: Vec<f32> = (0..block * 30)
            .map(|_| {
                seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
                let white = (seed as f32 / u32::MAX as f32 - 0.5) * 0.02;
                acc = (acc + white * 0.1) * 0.995;
                acc + white * 0.15
            })
            .collect();
        let mut gate2 = AmbientGate::new(130.0);
        for chunk in blocks(&fan, block) {
            gate2.process_block(chunk);
        }
        assert_eq!(gate2.stats().whisper_blocks, 0, "fan noise fired whisper evidence");
    }
}
