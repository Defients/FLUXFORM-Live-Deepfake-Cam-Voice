//! Bounded signal, queue and work measurements. Snapshots contain no PCM.

use serde::Serialize;
use std::sync::atomic::{AtomicU32, AtomicU64, Ordering::Relaxed};

pub const STAGES: usize = 9;
pub const TIMERS: usize = 9;
pub const CAPTURE: usize = 0;
pub const RAW: usize = 1;
pub const ACOUSTIC: usize = 2;
pub const BASELINE: usize = 3;
pub const MASTERED: usize = 4;
pub const ENDPOINT: usize = 5;
pub const DEVICE: usize = 6;
pub const MONITOR: usize = 7;
pub const REMOTE: usize = 8;
pub const INPUT_SRC: usize = 0;
pub const ACOUSTIC_DSP: usize = 1;
pub const MASTERING: usize = 2;
pub const ENVIRONMENT: usize = 3;
pub const MIX_PROTECTION: usize = 4;
pub const OUTPUT_SRC: usize = 5;
pub const MONITOR_WORK: usize = 6;
pub const TOTAL: usize = 7;
pub const SCHEDULING_GAP: usize = 8;

#[derive(Default)]
pub struct SignalBlock {
    peak: f32,
    sum_square: f64,
    count: u64,
    clipped: u64,
    full_scale: u64,
    nonfinite: u64,
    clipped_run: u64,
    max_run: u64,
    leading: u64,
}

impl SignalBlock {
    #[inline]
    pub fn add(&mut self, sample: f32) {
        self.add_with_rail(sample, 1.0);
    }

    #[inline]
    pub fn add_with_rail(&mut self, sample: f32, positive_rail: f32) {
        self.count += 1;
        let a = sample.abs();
        if !a.is_finite() {
            self.nonfinite += 1;
            self.clipped_run = 0;
            return;
        }
        self.peak = self.peak.max(a);
        self.sum_square += f64::from(a) * f64::from(a);
        if sample >= positive_rail || sample <= -1.0 {
            self.full_scale += 1;
            self.clipped_run += 1;
            self.max_run = self.max_run.max(self.clipped_run);
            if self.count == self.clipped_run {
                self.leading = self.clipped_run;
            }
            self.clipped += u64::from(a > 1.0);
        } else {
            self.clipped_run = 0;
        }
    }

    pub fn samples(samples: &[f32]) -> Self {
        let mut block = Self::default();
        for &sample in samples {
            block.add(sample);
        }
        block
    }
}

#[derive(Default)]
pub struct SignalMeter {
    peak: AtomicU32,
    peak_hold: AtomicU32,
    rms: AtomicU32,
    count: AtomicU64,
    clipped: AtomicU64,
    full_scale: AtomicU64,
    nonfinite: AtomicU64,
    max_run: AtomicU64,
    trailing: AtomicU64,
}

impl SignalMeter {
    pub fn publish(&self, block: SignalBlock) {
        if block.count == 0 {
            return;
        }
        self.peak.store(block.peak.to_bits(), Relaxed);
        self.peak_hold.fetch_max(block.peak.to_bits(), Relaxed);
        self.rms.store(
            ((block.sum_square / block.count as f64).sqrt() as f32).to_bits(),
            Relaxed,
        );
        self.count.fetch_add(block.count, Relaxed);
        self.clipped.fetch_add(block.clipped, Relaxed);
        self.full_scale.fetch_add(block.full_scale, Relaxed);
        self.nonfinite.fetch_add(block.nonfinite, Relaxed);
        let tail = self.trailing.load(Relaxed);
        self.max_run
            .fetch_max(block.max_run.max(tail + block.leading), Relaxed);
        self.trailing.store(
            if block.leading == block.count {
                tail + block.count
            } else {
                block.clipped_run
            },
            Relaxed,
        );
    }

    fn snapshot(&self) -> SignalSnapshot {
        let db = |v: &AtomicU32| {
            defreal_dsp::envelope::to_db(f32::from_bits(v.load(Relaxed))).max(-120.0)
        };
        SignalSnapshot {
            peak_db: db(&self.peak),
            peak_hold_db: db(&self.peak_hold),
            rms_db: db(&self.rms),
            samples: self.count.load(Relaxed),
            over_range: self.clipped.load(Relaxed),
            full_scale: self.full_scale.load(Relaxed),
            nonfinite: self.nonfinite.load(Relaxed),
            longest_full_scale_run: self.max_run.load(Relaxed),
        }
    }

    fn reset(&self) {
        for value in [
            &self.count,
            &self.clipped,
            &self.full_scale,
            &self.nonfinite,
            &self.max_run,
            &self.trailing,
        ] {
            value.store(0, Relaxed);
        }
        for value in [&self.peak, &self.peak_hold, &self.rms] {
            value.store(0, Relaxed);
        }
    }
}

#[derive(Clone, Debug, Serialize)]
pub struct SignalSnapshot {
    pub peak_db: f32,
    pub peak_hold_db: f32,
    pub rms_db: f32,
    pub samples: u64,
    pub over_range: u64,
    pub full_scale: u64,
    pub nonfinite: u64,
    pub longest_full_scale_run: u64,
}

// Fine buckets around the nominal 5 ms budget, wide buckets for stalls.
const LIMITS: [u64; 25] = [
    2, 5, 10, 15, 20, 30, 50, 75, 100, 125, 150, 200, 250, 350, 500, 750, 1000, 1500, 2000, 2500,
    3500, 5000, 10000, 25000, 100000,
];

#[derive(Default)]
pub struct Timing {
    buckets: [AtomicU64; LIMITS.len() + 1],
    max: AtomicU64,
}

impl Timing {
    pub fn add(&self, micros: u64) {
        self.max.fetch_max(micros, Relaxed);
        self.buckets[LIMITS.partition_point(|&limit| limit < micros)].fetch_add(1, Relaxed);
    }

    pub fn snapshot(&self) -> TimingSnapshot {
        let counts = self.buckets.each_ref().map(|b| b.load(Relaxed));
        let count: u64 = counts.iter().sum();
        let max_us = self.max.load(Relaxed);
        let quantile = |p: u64| {
            if count == 0 {
                return 0;
            }
            let target = (count * p).div_ceil(100);
            let mut sum = 0;
            for (i, n) in counts.iter().enumerate() {
                sum += n;
                if sum >= target {
                    return LIMITS.get(i).copied().unwrap_or(max_us).min(max_us);
                }
            }
            max_us
        };
        TimingSnapshot {
            samples: count,
            p50_us: quantile(50),
            p95_us: quantile(95),
            p99_us: quantile(99),
            max_us,
        }
    }

    fn reset(&self) {
        self.max.store(0, Relaxed);
        for bucket in &self.buckets {
            bucket.store(0, Relaxed);
        }
    }
}

#[derive(Clone, Debug, Serialize)]
pub struct TimingSnapshot {
    pub samples: u64,
    pub p50_us: u64,
    pub p95_us: u64,
    pub p99_us: u64,
    pub max_us: u64,
}

#[derive(Default)]
pub struct SignalTruth {
    pub signals: [SignalMeter; STAGES],
    pub timings: [Timing; TIMERS],
    pub main_staging_drops: AtomicU64,
    pub monitor_staging_drops: AtomicU64,
    pub command_drops: AtomicU64,
    pub main_staged: AtomicU64,
    pub monitor_staged: AtomicU64,
    pub input_format: AtomicU32,
    pub output_format: AtomicU32,
    pub monitor_format: AtomicU32,
    pub compressor_db: AtomicU32,
    pub deesser_db: AtomicU32,
    pub detector_db: AtomicU32,
    pub guard_db: AtomicU32,
}

pub fn format_tag(format: cpal::SampleFormat) -> u32 {
    match format {
        cpal::SampleFormat::F32 => 1,
        cpal::SampleFormat::I16 => 2,
        cpal::SampleFormat::U16 => 3,
        _ => 0,
    }
}

fn format_name(tag: &AtomicU32) -> &'static str {
    match tag.load(Relaxed) {
        1 => "f32",
        2 => "i16",
        3 => "u16",
        _ => "unknown",
    }
}

impl SignalTruth {
    pub fn snapshot(&self) -> SignalTruthSnapshot {
        SignalTruthSnapshot {
            signals: self.signals.each_ref().map(SignalMeter::snapshot),
            timings: self.timings.each_ref().map(Timing::snapshot),
            main_staging_drops: self.main_staging_drops.load(Relaxed),
            monitor_staging_drops: self.monitor_staging_drops.load(Relaxed),
            command_drops: self.command_drops.load(Relaxed),
            main_staged: self.main_staged.load(Relaxed),
            monitor_staged: self.monitor_staged.load(Relaxed),
            input_format: format_name(&self.input_format),
            output_format: format_name(&self.output_format),
            monitor_format: format_name(&self.monitor_format),
            compressor_db: f32::from_bits(self.compressor_db.load(Relaxed)),
            deesser_db: f32::from_bits(self.deesser_db.load(Relaxed)),
            detector_db: f32::from_bits(self.detector_db.load(Relaxed)),
            guard_db: f32::from_bits(self.guard_db.load(Relaxed)),
        }
    }

    pub fn reset(&self) {
        for signal in &self.signals {
            signal.reset();
        }
        for timing in &self.timings {
            timing.reset();
        }
        for counter in [
            &self.main_staging_drops,
            &self.monitor_staging_drops,
            &self.command_drops,
        ] {
            counter.store(0, Relaxed);
        }
    }
}

#[derive(Clone, Debug, Serialize)]
pub struct SignalTruthSnapshot {
    pub signals: [SignalSnapshot; STAGES],
    pub timings: [TimingSnapshot; TIMERS],
    pub main_staging_drops: u64,
    pub monitor_staging_drops: u64,
    pub command_drops: u64,
    pub main_staged: u64,
    pub monitor_staged: u64,
    pub input_format: &'static str,
    pub output_format: &'static str,
    pub monitor_format: &'static str,
    pub compressor_db: f32,
    pub deesser_db: f32,
    pub detector_db: f32,
    pub guard_db: f32,
}
