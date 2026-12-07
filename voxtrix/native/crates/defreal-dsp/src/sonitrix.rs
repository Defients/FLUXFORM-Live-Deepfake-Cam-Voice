//! Stereo-linked, zero-lookahead transmission mastering.

use crate::biquad::{Biquad, BiquadKind};
use crate::dynamics::soft_knee_reduction;
use crate::envelope::{from_db, to_db, EnvelopeFollower};
use crate::smooth::SmoothedParam;
use serde::{Deserialize, Serialize};

#[derive(Clone, Copy, Debug, Default, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "kebab-case")]
pub enum Profile {
    #[default]
    Preserve,
    Balance,
    Resilient,
}

#[derive(Clone, Copy, Debug, PartialEq, Serialize, Deserialize)]
pub struct EqBand {
    pub enabled: bool,
    pub hz: f32,
    pub q: f32,
    pub db: f32,
}

#[derive(Clone, Copy, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default)]
pub struct Dynamics {
    pub enabled: bool,
    pub threshold_db: f32,
    pub ratio: f32,
    pub knee_db: f32,
    pub attack_ms: f32,
    pub release_ms: f32,
    pub max_db: f32,
}

impl Default for Dynamics {
    fn default() -> Self {
        Self {
            enabled: false,
            threshold_db: -18.0,
            ratio: 1.5,
            knee_db: 6.0,
            attack_ms: 18.0,
            release_ms: 140.0,
            max_db: 3.0,
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default)]
pub struct DeEsser {
    pub enabled: bool,
    pub hz: f32,
    pub sensitivity_db: f32,
    pub attack_ms: f32,
    pub release_ms: f32,
    pub max_db: f32,
}

impl Default for DeEsser {
    fn default() -> Self {
        Self {
            enabled: false,
            hz: 6200.0,
            sensitivity_db: -9.0,
            attack_ms: 3.0,
            release_ms: 65.0,
            max_db: 2.0,
        }
    }
}

#[derive(Clone, Copy, Debug, PartialEq, Serialize, Deserialize)]
#[serde(default)]
pub struct MasteringParams {
    pub enabled: bool,
    pub bypass: bool,
    pub intensity: f32,
    pub profile: Profile,
    pub input_db: f32,
    pub output_db: f32,
    /// High-pass, low shelf, two bells, high shelf, low-pass.
    pub eq: [EqBand; 6],
    pub compressor: Dynamics,
    pub deesser: DeEsser,
    pub protection: bool,
    pub ceiling_db: f32,
}

impl Default for MasteringParams {
    fn default() -> Self {
        Self {
            enabled: false,
            bypass: false,
            intensity: 1.0,
            profile: Profile::Preserve,
            input_db: 0.0,
            output_db: 0.0,
            eq: [75.0, 180.0, 350.0, 2600.0, 6500.0, 18000.0].map(|hz| EqBand {
                enabled: false,
                hz,
                q: 0.707,
                db: 0.0,
            }),
            compressor: Dynamics::default(),
            deesser: DeEsser::default(),
            protection: true,
            ceiling_db: -2.0,
        }
    }
}

fn bounded(x: f32, low: f32, high: f32, default: f32) -> f32 {
    if x.is_finite() {
        x.clamp(low, high)
    } else {
        default
    }
}

impl MasteringParams {
    pub fn active(&self) -> bool {
        self.enabled && !self.bypass && self.intensity > 0.0
    }

    pub fn for_profile(profile: Profile) -> Self {
        let mut params = Self {
            profile,
            ..Self::default()
        };
        if profile != Profile::Preserve {
            params.compressor.enabled = true;
            params.deesser.enabled = true;
        }
        if profile == Profile::Resilient {
            params.compressor.ratio = 1.8;
            params.compressor.max_db = 5.0;
            params.deesser.max_db = 3.0;
        }
        params
    }

    pub fn validated(mut self) -> Self {
        let fallback = Self::default();
        self.intensity = bounded(self.intensity, 0.0, 1.0, 1.0);
        self.input_db = bounded(self.input_db, -18.0, 9.0, 0.0);
        self.output_db = bounded(self.output_db, -12.0, 6.0, 0.0);
        self.ceiling_db = bounded(self.ceiling_db, -12.0, -0.1, -2.0);
        for (band, default) in self.eq.iter_mut().zip(fallback.eq) {
            band.hz = bounded(band.hz, 40.0, 20000.0, default.hz);
            band.q = bounded(band.q, 0.3, 4.0, default.q);
            band.db = bounded(band.db, -6.0, 6.0, 0.0);
        }
        let c = &mut self.compressor;
        c.threshold_db = bounded(c.threshold_db, -48.0, -3.0, -18.0);
        c.ratio = bounded(c.ratio, 1.0, 3.0, 1.5);
        c.knee_db = bounded(c.knee_db, 0.0, 12.0, 6.0);
        c.attack_ms = bounded(c.attack_ms, 1.0, 60.0, 18.0);
        c.release_ms = bounded(c.release_ms, 30.0, 500.0, 140.0);
        c.max_db = bounded(c.max_db, 0.0, 6.0, 3.0);
        let d = &mut self.deesser;
        d.hz = bounded(d.hz, 4500.0, 9000.0, 6200.0);
        d.sensitivity_db = bounded(d.sensitivity_db, -24.0, 0.0, -9.0);
        d.attack_ms = bounded(d.attack_ms, 0.5, 30.0, 3.0);
        d.release_ms = bounded(d.release_ms, 20.0, 250.0, 65.0);
        d.max_db = bounded(d.max_db, 0.0, 5.0, 2.0);
        self
    }
}

fn kind(index: usize, band: EqBand) -> BiquadKind {
    let EqBand {
        hz: freq,
        q,
        db: gain_db,
        ..
    } = band;
    match index {
        0 => BiquadKind::HighPass { freq, q },
        1 => BiquadKind::LowShelf { freq, gain_db },
        4 => BiquadKind::HighShelf { freq, gain_db },
        5 => BiquadKind::LowPass { freq, q },
        _ => BiquadKind::Peak { freq, q, gain_db },
    }
}

pub fn eq_response(params: &MasteringParams, hz: f32, rate: f32) -> f32 {
    let w = -std::f32::consts::TAU * hz / rate;
    let (sin, cos) = w.sin_cos();
    let (sin2, cos2) = (2.0 * w).sin_cos();
    params
        .eq
        .iter()
        .enumerate()
        .filter(|(_, band)| band.enabled)
        .map(|(i, band)| {
            let c = crate::biquad::BiquadCoeffs::design(kind(i, *band), rate);
            let num = (c.b0 + c.b1 * cos + c.b2 * cos2).hypot(c.b1 * sin + c.b2 * sin2);
            let den = (1.0 + c.a1 * cos + c.a2 * cos2).hypot(c.a1 * sin + c.a2 * sin2);
            to_db(num / den)
        })
        .sum()
}

#[derive(Clone, Copy)]
struct StereoFilter {
    current: Option<[Biquad; 2]>,
    next: Option<[Biquad; 2]>,
    pending: Option<Option<[Biquad; 2]>>,
    remaining: u32,
}

impl StereoFilter {
    fn new() -> Self {
        Self {
            current: None,
            next: None,
            pending: None,
            remaining: 0,
        }
    }

    fn change(&mut self, new: Option<BiquadKind>, rate: f32) {
        let next = new.map(|k| [Biquad::new(k, rate); 2]);
        if self.remaining > 0 {
            self.pending = Some(next);
        } else {
            self.next = next;
            self.remaining = 240;
        }
    }

    fn process(&mut self, frame: [f32; 2]) -> [f32; 2] {
        let run = |filters: &mut Option<[Biquad; 2]>| match filters {
            Some([l, r]) => [l.process(frame[0]), r.process(frame[1])],
            None => frame,
        };
        if self.remaining == 0 {
            return run(&mut self.current);
        }
        let a = run(&mut self.current);
        let b = run(&mut self.next);
        let m = 1.0 - (self.remaining - 1) as f32 / 240.0;
        self.remaining -= 1;
        if self.remaining == 0 {
            self.current = self.next;
            if let Some(next) = self.pending.take() {
                self.next = next;
                self.remaining = 240;
            }
        }
        [a[0] + (b[0] - a[0]) * m, a[1] + (b[1] - a[1]) * m]
    }
}

#[derive(Clone, Copy, Debug)]
pub struct MasteringMeters {
    pub compressor_db: f32,
    pub sibilance_db: f32,
    pub deesser_db: f32,
}

impl Default for MasteringMeters {
    fn default() -> Self {
        Self {
            compressor_db: 0.0,
            sibilance_db: -120.0,
            deesser_db: 0.0,
        }
    }
}

pub struct Mastering {
    rate: f32,
    params: MasteringParams,
    mix: SmoothedParam,
    input: SmoothedParam,
    output: SmoothedParam,
    filters: [StereoFilter; 6],
    high: StereoFilter,
    speech: EnvelopeFollower,
    sibilance: EnvelopeFollower,
    comp_gain: SmoothedParam,
    ess_gain: SmoothedParam,
    meters: MasteringMeters,
}

impl Mastering {
    pub fn new(rate: f32) -> Self {
        let mut high = StereoFilter::new();
        let d = DeEsser::default();
        high.current = Some(
            [Biquad::new(
                BiquadKind::HighPass {
                    freq: d.hz,
                    q: 0.707,
                },
                rate,
            ); 2],
        );
        Self {
            rate,
            params: MasteringParams::default(),
            mix: SmoothedParam::new(0.0, 10.0, rate),
            input: SmoothedParam::new(1.0, 12.0, rate),
            output: SmoothedParam::new(1.0, 12.0, rate),
            filters: [StereoFilter::new(); 6],
            high,
            speech: EnvelopeFollower::new(18.0, 140.0, rate),
            sibilance: EnvelopeFollower::new(d.attack_ms, d.release_ms, rate),
            comp_gain: SmoothedParam::new(1.0, 5.0, rate),
            ess_gain: SmoothedParam::new(1.0, 3.0, rate),
            meters: MasteringMeters::default(),
        }
    }

    pub fn configure(&mut self, params: MasteringParams) {
        if params == self.params {
            return;
        }
        let params = params.validated();
        let previous = self.params;
        self.params = params;
        self.mix.set(if params.active() {
            params.intensity
        } else {
            0.0
        });
        if params.input_db != previous.input_db {
            self.input.set(from_db(params.input_db));
        }
        if params.output_db != previous.output_db {
            self.output.set(from_db(params.output_db));
        }
        for (i, (filter, band)) in self.filters.iter_mut().zip(params.eq).enumerate() {
            if band != previous.eq[i] {
                filter.change(band.enabled.then(|| kind(i, band)), self.rate);
            }
        }
        let c = params.compressor;
        let d = params.deesser;
        if c != previous.compressor {
            self.speech.set_times(c.attack_ms, c.release_ms, self.rate);
        }
        if d != previous.deesser {
            if d.hz != previous.deesser.hz {
                self.high.change(
                    Some(BiquadKind::HighPass {
                        freq: d.hz,
                        q: 0.707,
                    }),
                    self.rate,
                );
            }
            self.sibilance
                .set_times(d.attack_ms, d.release_ms, self.rate);
        }
    }

    pub fn process(&mut self, stereo: &mut [f32]) -> MasteringMeters {
        if self.mix.get() == 0.0 && self.mix.is_settled() {
            return MasteringMeters::default();
        }
        let c = self.params.compressor;
        let d = self.params.deesser;
        let use_deesser = d.enabled || !self.ess_gain.is_settled() || self.ess_gain.get() < 1.0;
        let use_detector = c.enabled || use_deesser;
        if !use_deesser {
            self.sibilance.reset();
        }
        for group in stereo.chunks_mut(48) {
            let mut ess_peak: f32 = 0.0;
            let mut full_peak: f32 = 0.0;
            let mut speech_level = 0.0;
            for frame in group.chunks_exact_mut(2) {
                let m = self.mix.next();
                if m == 0.0 {
                    continue;
                }
                let dry = [finite(frame[0]), finite(frame[1])];
                let input = self.input.next();
                let mut wet = [dry[0] * input, dry[1] * input];
                for filter in &mut self.filters {
                    if filter.current.is_some() || filter.remaining > 0 {
                        wet = filter.process(wet);
                    }
                }
                let peak = wet[0].abs().max(wet[1].abs());
                if use_detector {
                    speech_level = self.speech.process(peak);
                }
                let high = if use_deesser {
                    let high = self.high.process(wet);
                    ess_peak = self.sibilance.process(high[0].abs().max(high[1].abs()));
                    high
                } else {
                    [0.0; 2]
                };
                full_peak = full_peak.max(peak);
                let ess = self.ess_gain.next();
                let gain = self.comp_gain.next() * self.output.next();
                for i in 0..2 {
                    let processed = (wet[i] - high[i] * (1.0 - ess)) * gain;
                    frame[i] = if processed.is_finite() {
                        dry[i] + (processed - dry[i]) * m
                    } else {
                        dry[i]
                    };
                }
            }
            let comp_db = if c.enabled {
                soft_knee_reduction(to_db(speech_level), c.threshold_db, c.ratio, c.knee_db)
                    .max(-c.max_db)
            } else {
                0.0
            };
            let relative_db = to_db(ess_peak) - to_db(speech_level.max(full_peak));
            let ess_db = if d.enabled && ess_peak > 0.008 {
                (-(relative_db - d.sensitivity_db).max(0.0) * 0.65).max(-d.max_db)
            } else {
                0.0
            };
            self.comp_gain.set(from_db(comp_db));
            self.ess_gain.set(from_db(ess_db));
            let mix = self.mix.get();
            self.meters = MasteringMeters {
                compressor_db: to_db(1.0 + (self.comp_gain.get() - 1.0) * mix),
                sibilance_db: to_db(ess_peak),
                deesser_db: to_db(1.0 + (self.ess_gain.get() - 1.0) * mix),
            };
        }
        self.meters
    }
}

fn finite(sample: f32) -> f32 {
    if sample.is_finite() {
        sample
    } else {
        0.0
    }
}

/// Instant linked attack and a smooth release. Bounds sample peaks at this
/// exact point in the signal path. Inter-sample peaks require measurement.
pub struct ProgramGuard {
    gain: f32,
    release: f32,
}

impl ProgramGuard {
    pub fn new(rate: f32) -> Self {
        Self {
            gain: 1.0,
            release: 1.0 - (-1.0 / (rate * 0.05)).exp(),
        }
    }

    pub fn process(&mut self, mut frame: [f32; 2], ceiling: Option<f32>) -> [f32; 2] {
        if ceiling.is_none() && self.gain == 1.0 {
            return frame;
        }
        frame = frame.map(finite);
        let peak = frame[0].abs().max(frame[1].abs());
        let limit = ceiling.map_or(1.0, |c| (c / peak.max(c)).min(1.0));
        self.gain = (self.gain + (1.0 - self.gain) * self.release).min(limit);
        if ceiling.is_none() && self.gain > 0.9999 {
            self.gain = 1.0;
        }
        let max = ceiling.unwrap_or(f32::MAX);
        frame.map(|s| (s * self.gain).clamp(-max, max))
    }

    pub fn reduction_db(&self) -> f32 {
        to_db(self.gain).min(0.0)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn disabled_and_settled_zero_are_bit_transparent() {
        let mut unit = Mastering::new(48000.0);
        let original = [-0.0, 0.9, -0.8, 0.00001];
        let mut sample = original;
        unit.process(&mut sample);
        assert_eq!(sample.map(f32::to_bits), original.map(f32::to_bits));
        let mut params = MasteringParams {
            enabled: true,
            input_db: -6.0,
            ..MasteringParams::default()
        };
        unit.configure(params);
        unit.process(&mut [0.1; 2000]);
        params.intensity = 0.0;
        unit.configure(params);
        unit.process(&mut [0.1; 2000]);
        unit.process(&mut sample);
        assert_eq!(sample.map(f32::to_bits), original.map(f32::to_bits));
    }

    #[test]
    fn linked_guard_bounds_both_channels() {
        let mut guard = ProgramGuard::new(48000.0);
        let out = guard.process([1.6, -0.8], Some(0.8));
        assert_eq!(out, [0.8, -0.4]);
        assert!(guard.process([f32::NAN, 0.0], Some(0.8))[0].is_finite());
    }

    #[test]
    fn highpass_response_and_settings_survive_hostile_values() {
        let mut params = MasteringParams::default();
        params.eq[0].enabled = true;
        params.eq[0].q = f32::NAN;
        let params = params.validated();
        assert!(eq_response(&params, 20.0, 48000.0) < -18.0);
        assert!(eq_response(&params, 1000.0, 48000.0).abs() < 0.1);
    }
}
