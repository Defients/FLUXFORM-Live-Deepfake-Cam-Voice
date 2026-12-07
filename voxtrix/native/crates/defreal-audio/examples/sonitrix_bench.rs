//! Release-mode measurement with deterministic PCM and synthetic device clocks.

use arc_swap::ArcSwap;
use defreal_audio::{Pump, SharedTelemetry};
use defreal_dsp::sonitrix::{MasteringParams, Profile};
use defreal_dsp::ChainParams;
use ringbuf::traits::{Consumer, Producer, Split};
use ringbuf::HeapRb;
use std::sync::Arc;
use std::time::Instant;

const BLOCK: usize = 240;

fn main() {
    let blocks = std::env::args()
        .nth(1)
        .and_then(|s| s.parse().ok())
        .unwrap_or(6000);
    run(
        "Legacy preset, mastering off",
        ChainParams::default(),
        blocks,
    );
    let mut balance = MasteringParams::for_profile(Profile::Balance);
    balance.enabled = true;
    run(
        "Balance",
        ChainParams {
            sonitrix: balance,
            ..Default::default()
        },
        blocks,
    );
    for band in &mut balance.eq {
        band.enabled = true;
        band.db = -1.0;
    }
    run(
        "Balance, all 6 EQ bands",
        ChainParams {
            sonitrix: balance,
            ..Default::default()
        },
        blocks,
    );
}

fn run(label: &str, config: ChainParams, blocks: usize) {
    let (mut input, read) = HeapRb::<f32>::new(48000).split();
    let (write, mut output) = HeapRb::<f32>::new(24000).split();
    let telemetry = Arc::new(SharedTelemetry::new());
    let mut pump = Pump::new(
        read,
        write,
        48000,
        48000,
        5.0,
        telemetry.clone(),
        Arc::new(ArcSwap::from_pointee(config)),
        42,
    )
    .unwrap();
    pump.prefill(576);
    let waveform = (0..48000)
        .map(|i| {
            let t = i as f32 / 48000.0;
            (std::f32::consts::TAU * 211.0 * t).sin() * 0.16
                + (std::f32::consts::TAU * 6200.0 * t).sin() * 0.07
        })
        .collect::<Vec<_>>();
    let mut elapsed_us = Vec::with_capacity(blocks);
    let mut empty = 0;
    let mut checksum = 0xcbf29ce484222325u64;
    for block in 0..blocks + 200 {
        for i in 0..BLOCK {
            input
                .try_push(waveform[(block * BLOCK + i) % waveform.len()])
                .unwrap();
        }
        let before = Instant::now();
        pump.tick();
        let us = before.elapsed().as_secs_f64() * 1e6;
        if block >= 200 {
            elapsed_us.push(us);
        }
        for _ in 0..BLOCK * 2 {
            match output.try_pop() {
                Some(sample) if block >= 200 => {
                    checksum = (checksum ^ u64::from(sample.to_bits())).wrapping_mul(0x100000001b3);
                }
                None if block >= 200 => empty += 1,
                _ => {}
            }
        }
    }
    elapsed_us.sort_by(f64::total_cmp);
    let quantile = |p: usize| elapsed_us[(elapsed_us.len() * p).div_ceil(100).saturating_sub(1)];
    println!("{label}: {} blocks, Pump wall µs p50={:.2}, p95={:.2}, p99={:.2}, max={:.2}, missing samples={empty}, PCM={checksum:016x}",
        blocks, quantile(50), quantile(95), quantile(99), quantile(100));
    report_phases(&telemetry);
}

fn report_phases(telemetry: &SharedTelemetry) {
    use defreal_audio::signaltruth::{MASTERING, TOTAL};
    let s = telemetry.snapshot(None).signaltruth;
    println!(
        "  histogram normalized p99: mastering={} µs, complete={} µs, main stage drops={}",
        s.timings[MASTERING].p99_us, s.timings[TOTAL].p99_us, s.main_staging_drops
    );
}
