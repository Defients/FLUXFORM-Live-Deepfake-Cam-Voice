//! Stereo output delay line for voice/video lip-sync alignment.
//!
//! Sits in the main output path at the internal rate. Delay changes are
//! discrete (commit-only UI) and infrequent; each transition crossfades from
//! the old read position to the new one over a short window so adjustments
//! never click. Zero delay is exactly bit-transparent.
//!
//! History semantics: the ring always holds the most recent audio, so
//! increasing the delay replays already-captured content — never silence —
//! once the stream has run long enough to fill the requested depth.

/// crossfade window for delay transitions, frames (5 ms at 48 kHz)
const XFADE: usize = 240;

pub struct SyncDelay {
    /// interleaved stereo ring, capacity frames * 2
    ring: Vec<f32>,
    /// write cursor in frames
    write: usize,
    capacity_frames: usize,
    /// active delay in frames
    current: usize,
    /// delay being transitioned away from, with remaining xfade samples
    transition: Option<(usize, usize)>,
    /// last requested delay in ms — applied at block rate by the pump
    target_ms: f32,
    rate: f32,
}

impl SyncDelay {
    pub fn new(rate: f32, max_ms: f32) -> Self {
        let capacity_frames = (rate * max_ms / 1000.0).ceil() as usize + XFADE + 8;
        Self {
            ring: vec![0.0; capacity_frames * 2],
            write: 0,
            capacity_frames,
            current: 0,
            transition: None,
            target_ms: 0.0,
            rate,
        }
    }

    /// Block-rate parameter application. Only acts on actual change.
    pub fn set_delay_ms(&mut self, ms: f32) {
        if (ms - self.target_ms).abs() < 1e-6 {
            return;
        }
        self.target_ms = ms;
        let frames = (ms.max(0.0) * self.rate / 1000.0).round() as usize;
        let frames = frames.min(self.capacity_frames - XFADE - 1);
        if frames == self.current {
            return;
        }
        // carry any in-flight transition over: start the new xfade from the
        // delay the output is currently following (or mid-blend pair — the
        // older leg is dropped; the window is short enough that this is inaudible)
        let from = self.transition.map(|(old, _)| old).unwrap_or(self.current);
        if frames == from {
            self.transition = None;
        } else {
            self.transition = Some((self.current, XFADE));
        }
        self.current = frames;
    }

    pub fn delay_ms(&self) -> f32 {
        self.current as f32 * 1000.0 / self.rate
    }

    #[inline]
    fn read_at(&self, delay_frames: usize, l: &mut f32, r: &mut f32) {
        // read position trails the write cursor by delay_frames
        let back = delay_frames + 1; // +1: the current frame was just written
        let pos = (self.write + self.capacity_frames - (back % self.capacity_frames)) % self.capacity_frames;
        *l = self.ring[pos * 2];
        *r = self.ring[pos * 2 + 1];
    }

    /// Process one stereo frame. Bit-transparent at zero delay.
    #[inline]
    pub fn process_frame(&mut self, frame: [f32; 2]) -> [f32; 2] {
        self.ring[self.write * 2] = frame[0];
        self.ring[self.write * 2 + 1] = frame[1];
        let out = if self.current == 0 && self.transition.is_none() {
            frame
        } else {
            let mut l = 0.0;
            let mut r = 0.0;
            self.read_at(self.current, &mut l, &mut r);
            match self.transition {
                Some((old, remaining)) if remaining > 0 => {
                    let mut ol = 0.0;
                    let mut or_ = 0.0;
                    self.read_at(old, &mut ol, &mut or_);
                    let t = (XFADE - remaining) as f32 / XFADE as f32;
                    self.transition = Some((old, remaining - 1));
                    [
                        ol + (l - ol) * t,
                        or_ + (r - or_) * t,
                    ]
                }
                _ => [l, r],
            }
        };
        self.write = (self.write + 1) % self.capacity_frames;
        out
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn zero_delay_is_bit_transparent() {
        let mut d = SyncDelay::new(48000.0, 2000.0);
        for i in 0..2000usize {
            let frame = [i as f32 * 0.001, i as f32 * -0.001];
            assert_eq!(d.process_frame(frame), frame);
        }
    }

    #[test]
    fn impulse_is_delayed_exactly() {
        let mut d = SyncDelay::new(48000.0, 2000.0);
        d.set_delay_ms(100.0);
        // 100 ms at 48 kHz = 4800 frames
        let mut hit = None;
        for i in 0..12000usize {
            let frame = if i == 1000 { [1.0, 1.0] } else { [0.0, 0.0] };
            let out = d.process_frame(frame);
            if out[0] != 0.0 && hit.is_none() {
                hit = Some(i);
            }
        }
        let hit = hit.expect("impulse must emerge");
        // read trails write by delay+1 frames accounting for the just-written slot;
        // observed latency = delay frames (within one frame of quantization)
        let latency = hit - 1000;
        assert!(
            (4799..=4801).contains(&latency),
            "impulse latency {latency}, expected ~4800"
        );
    }

    #[test]
    fn transition_produces_no_click() {
        let mut d = SyncDelay::new(48000.0, 2000.0);
        // continuous tone; jump the delay mid-stream and verify continuity
        let mut max_step = 0.0f32;
        let mut prev = 0.0f32;
        for i in 0..20000usize {
            let t = 2.0 * std::f32::consts::PI * 440.0 * i as f32 / 48000.0;
            let frame = [t.sin() * 0.5, t.sin() * 0.5];
            if i == 10000 {
                d.set_delay_ms(500.0);
            }
            let out = d.process_frame(frame);
            let step = (out[0] - prev).abs();
            if i > 0 {
                max_step = max_step.max(step);
            }
            prev = out[0];
        }
        // a 440 Hz tone at 0.5 amplitude has natural per-sample slope up to
        // ~0.5 * 2pi * 440/48000 ≈ 0.029; a click would show a large multiple.
        // allow headroom for the crossfade blend but bound tightly:
        assert!(max_step < 0.12, "transition click detected: max step {max_step}");
    }

    #[test]
    fn increasing_delay_replays_history_not_silence() {
        let mut d = SyncDelay::new(48000.0, 2000.0);
        // run a second of tone at zero delay
        for i in 0..48000usize {
            let t = 2.0 * std::f32::consts::PI * 440.0 * i as f32 / 48000.0;
            d.process_frame([t.sin() * 0.5, 0.0]);
        }
        d.set_delay_ms(200.0);
        // after the xfade window the output must be actual tone energy, not zeros
        let mut energy = 0.0f32;
        for i in 0..4800usize {
            let t = 2.0 * std::f32::consts::PI * 440.0 * (48000 + i) as f32 / 48000.0;
            let out = d.process_frame([t.sin() * 0.5, 0.0]);
            if i >= XFADE + 100 {
                energy += out[0] * out[0];
            }
        }
        assert!(energy > 100.0, "delay increase must replay captured history, energy {energy}");
    }
}
