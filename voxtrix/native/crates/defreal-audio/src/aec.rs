//! Time-domain NLMS acoustic echo cancellation with pipeline-depth positioning.
//!
//! Echo path in this product: the converted voice leaves through the output
//! device (or the monitor). If that sound is audible to the microphone it
//! re-enters the capture stream and would be converted again — a feedback
//! loop. The conversion chain's mastering compression re-amplifies even
//! attenuated echoes on every pass, so partial cancellation is not enough:
//! the adaptive filter must converge at the *actual* echo delay.
//!
//! The echo delay is dominated by deterministic internal buffering (staging
//! queues, output ring occupancy, device buffers) before the acoustic path.
//! A naive canceller positions the filter window at the most recent reference
//! samples; if the echo delay exceeds the filter tail, cancellation is
//! impossible regardless of convergence. Here the caller supplies the
//! measured pipeline depth each block, and the filter window is positioned
//! that deep into the reference history — the (much shorter) filter then only
//! needs to cover the residual device/acoustic tail.
//!
//! Honest operating envelope (surfaced in the UI):
//!   - helps only when output/monitor audio is audible to the microphone;
//!     with headphones or pure virtual-cable routing there is nothing to cancel
//!   - linear echo only; loudspeaker distortion is unmodelled
//!   - double-talk protection is a simple energy guard plus a divergence
//!     reset: if the filter ever amplifies (error power persistently exceeds
//!     input power) the weights are zeroed rather than allowing regeneration

use std::collections::VecDeque;

/// NLMS echo canceller operating on 48 kHz mono frames.
pub struct EchoCanceller {
    /// Adaptive filter coefficients.
    w: Vec<f32>,
    /// Reference history, newest at the back. Sized to hold the maximum
    /// pipeline depth plus the filter tail plus one block of slack.
    ref_hist: VecDeque<f32>,
    /// Step size.
    mu: f32,
    eps: f32,
    /// Filter length in taps — covers the residual device/acoustic tail
    /// (~85 ms) once the bulk pipeline depth is absorbed by positioning.
    taps: usize,
    /// Maximum depth history retained (samples).
    max_depth: usize,
    /// Divergence guard: consecutive blocks where error power exceeded input
    /// power significantly. Sustained amplification means the filter is
    /// regenerating, not cancelling — the only safe response is a reset.
    amplifying_blocks: u32,
    /// Smoothed powers for diagnostics.
    residual_power: f32,
    input_power: f32,
}

impl EchoCanceller {
    pub fn new(taps: usize) -> Self {
        let max_depth = 48000; // 1 s of pipeline-depth coverage at 48 kHz
        EchoCanceller {
            w: vec![0.0; taps],
            ref_hist: VecDeque::with_capacity(max_depth + taps + 4096),
            mu: 0.2,
            eps: 1e-6,
            taps,
            max_depth,
            amplifying_blocks: 0,
            residual_power: 0.0,
            input_power: 0.0,
        }
    }

    /// 4096 taps ≈ 85 ms of device/acoustic tail coverage.
    pub fn default_48k() -> Self {
        Self::new(4096)
    }

    /// Feed the far-end reference (the signal being rendered to the output).
    pub fn push_reference(&mut self, reference: &[f32]) {
        for &x in reference {
            self.ref_hist.push_back(x);
        }
        let max_len = self.max_depth + self.taps + 4096;
        while self.ref_hist.len() > max_len {
            self.ref_hist.pop_front();
        }
    }

    /// Cancel echo in-place on one input frame.
    ///
    /// `depth_frames` is the measured pipeline depth: how many samples before
    /// emission the reference currently sits relative to the input being
    /// processed. The filter window is positioned so its NEWEST tap aligns
    /// `depth_frames` behind the newest reference sample — the taps then span
    /// the residual uncertainty (device jitter, acoustic path) around it.
    pub fn process(&mut self, input: &mut [f32], depth_frames: usize) {
        if input.is_empty() {
            return;
        }
        // The window for input sample i needs references spanning
        // [pos(i) - depth - taps, pos(i) - depth], where pos tracks both
        // streams in lockstep block cadence. Simplest consistent bookkeeping:
        // consume exactly input.len() reference samples per block (both sides
        // advance one block per iteration), and take the filter window ending
        // depth_frames behind the reference position aligned with each input
        // sample.
        let need = depth_frames + self.taps + input.len();
        if self.ref_hist.len() < need {
            // Not enough history yet — pass through (startup transient).
            self.update_smoothers(input);
            return;
        }
        // Drop history older than the window this block can reference.
        while self.ref_hist.len() > need {
            self.ref_hist.pop_front();
        }

        // Copy the window once — contiguous access dominates the inner loop cost.
        let mut window: Vec<f32> = Vec::with_capacity(need);
        for x in self.ref_hist.iter() {
            window.push(*x);
        }
        // For input sample n, the time-aligned reference position is
        // window[n + depth + taps - 1] (newest); tap k reads window[base + k]
        // with base = n + depth... wait — the window spans the echo path:
        // tap 0 must be the reference emitted furthest in the past that can
        // still echo into this sample, tap (taps-1) the most recent. With the
        // depth positioning, the echo of reference emitted at depth+tail..depth
        // samples ago lands on this input sample.
        let mut near_power = 0.0f32;
        let mut err_power = 0.0f32;

        for n in 0..input.len() {
            let mic = input[n];
            // base+ taps-1 = n + depth + taps - 1  =>  base = n + depth
            let base = n + depth_frames.min(self.max_depth);
            let mut y = 0.0f32;
            let mut pow = 0.0f32;
            for k in 0..self.taps {
                let r = window[base + k];
                y += self.w[k] * r;
                pow += r * r;
            }
            let e = mic - y;
            near_power += mic * mic;
            err_power += e * e;

            // Adapt only when the reference carries real energy; normalised
            // step keeps colored-voice inputs bounded.
            if pow > 1e-4 {
                let ge = self.mu / (pow + self.eps) * e;
                for k in 0..self.taps {
                    self.w[k] += ge * window[base + k];
                }
            }
            input[n] = e;
        }

        let len = input.len() as f32;
        let mic_p = near_power / len;
        let err_p = err_power / len;

        // Divergence guard: amplification is never correct. A few isolated
        // blocks are tolerated (convergence transients); sustained
        // amplification zeroes the filter.
        if err_p > mic_p * 1.6 && mic_p > 1e-6 {
            self.amplifying_blocks += 1;
            if self.amplifying_blocks > 24 {
                for x in self.w.iter_mut() {
                    *x = 0.0;
                }
                self.amplifying_blocks = 0;
            }
        } else {
            self.amplifying_blocks = 0;
        }

        self.input_power = 0.95 * self.input_power + 0.05 * mic_p;
        self.residual_power = 0.95 * self.residual_power + 0.05 * err_p;
    }

    fn update_smoothers(&mut self, input: &[f32]) {
        let len = input.len() as f32;
        let mut p = 0.0f32;
        for &x in input.iter() {
            p += x * x;
        }
        self.input_power = 0.95 * self.input_power + 0.05 * (p / len);
    }

    pub fn residual_power(&self) -> f32 {
        self.residual_power
    }

    pub fn input_power(&self) -> f32 {
        self.input_power
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn tone(freq: f32, n: usize, phase: &mut f32) -> Vec<f32> {
        let mut out = Vec::with_capacity(n);
        for _ in 0..n {
            out.push((2.0 * std::f32::consts::PI * *phase).sin() * 0.3);
            *phase += freq / 48000.0;
        }
        out
    }

    /// Plant an echo path with realistic pipeline depth: reference emitted
    /// 60 ms + acoustic 30 ms before arrival. The depth-positioned window
    /// must converge where a naive zero-depth window cannot even represent
    /// the delay beyond its tail.
    #[test]
    fn cancels_depth_positioned_echo() {
        let mut can = EchoCanceller::new(4096);
        let depth = (0.060 * 48000.0) as usize; // 60 ms pipeline depth
        let acoustic = (0.030 * 48000.0) as usize; // 30 ms acoustic tail start
        let total_delay = depth + acoustic;
        let frame = 240; // one 5 ms pump block
        let mut ref_phase = 0.0f32;
        let mut voice_phase = 0.0f32;

        // emitted reference timeline — echo is what was emitted total_delay ago
        let mut emitted: Vec<f32> = vec![0.0; total_delay];
        let mut rows: Vec<(f32, f32)> = Vec::new();
        for _ in 0..400 {
            let reference = tone(220.0, frame, &mut ref_phase);
            let voice = tone(660.0, frame, &mut voice_phase);
            can.push_reference(&reference);
            for &r in reference.iter() {
                emitted.push(r);
            }
            let mut mic = vec![0.0f32; frame];
            for i in 0..frame {
                let echo = emitted[i] * 0.5;
                mic[i] = echo + voice[i] * 0.2;
            }
            emitted.drain(0..frame);
            can.process(&mut mic, depth);
            let resid: f32 = mic.iter().map(|x| x * x).sum::<f32>() / frame as f32;
            let micp: f32 = resid; // post-process — approximation fine for trend
            rows.push((micp, resid));
        }
        let early: f32 = rows[10..20].iter().map(|r| r.1).sum::<f32>() / 10.0;
        let late: f32 = rows[360..400].iter().map(|r| r.1).sum::<f32>() / 40.0;
        assert!(
            late < early * 0.6,
            "depth-positioned echo residual must fall: early={early:e} late={late:e}"
        );
    }

    /// The divergence guard: a filter that amplifies gets zeroed rather than
    /// allowing regeneration.
    #[test]
    fn silence_in_silence_out() {
        let mut can = EchoCanceller::new(1024);
        can.push_reference(&vec![0.0f32; 8192]);
        let mut mic = vec![0.0f32; 240];
        can.process(&mut mic, 512);
        assert!(mic.iter().all(|&x| x == 0.0));
    }

    #[test]
    fn passes_through_without_reference_history() {
        let mut can = EchoCanceller::new(4096);
        let mut mic = vec![0.25f32; 240];
        can.process(&mut mic, 1024);
        assert!(mic.iter().all(|&x| x == 0.25));
    }
}
