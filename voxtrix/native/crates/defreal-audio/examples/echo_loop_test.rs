// reproduction harness: close the acoustic loop in software.
// pump output is delayed (60ms) and attenuated (-6 dB), then mixed back into
// the input ring - a synthetic acoustic echo path. A burst seed starts the
// loop; without cancellation the echo repeats indefinitely.
use arc_swap::ArcSwap;
use defreal_audio::engine::Pump;
use defreal_audio::telemetry::SharedTelemetry;
use defreal_dsp::ChainParams;
use ringbuf::traits::{Consumer, Observer, Producer, Split};
use ringbuf::HeapRb;
use std::collections::VecDeque;
use std::sync::Arc;

fn main() {
    let args: Vec<String> = std::env::args().collect();
    let echo_cancel = args.iter().any(|a| a == "--aec");
    let in_rate = 48000u32;
    let out_rate = 48000u32;
    let (mut in_prod, in_cons) = HeapRb::<f32>::new(in_rate as usize).split();
    let (out_prod, mut out_cons) = HeapRb::<f32>::new(out_rate as usize).split();
    let telemetry = Arc::new(SharedTelemetry::new());
    let mut chain = ChainParams::default();
    chain.echo_cancel = echo_cancel;
    chain.bypass = true; // voice path passthrough: isolates the AEC behavior itself
    let params = Arc::new(ArcSwap::from_pointee(chain));
    let mut pump = Pump::new(in_cons, out_prod, in_rate, out_rate, 5.0, telemetry.clone(), params.clone(), 42).expect("pump");

    // acoustic path: 60 ms delay, -6 dB
    let delay = (0.060 * 48000.0) as usize;
    let gain = 0.85f32;
    let mut acoustic: VecDeque<f32> = VecDeque::with_capacity(delay + 4096);
    for _ in 0..delay { acoustic.push_back(0.0); }

    // seed: one 30ms noise-ish burst into the mic at t=0, then silence -
    // a repeating echo loop turns this into periodic repeats.
    let frames_per_tick = 240usize;
    let total_ticks = 1600; // 8 seconds
    let mut seed_frames = (0.030 * 48000.0) as usize;
    let mut rng: u32 = 0x12345;
    let mut out_level_series: Vec<f32> = Vec::new();
    let mut drained = vec![0.0f32; 2 * frames_per_tick * 4];
    for tick in 0..total_ticks {
        // 1. drain output, feed echo back through the acoustic path
        let avail = out_cons.occupied_len();
        let mut mono_out = Vec::new();
        let mut got = 0usize;
        for i in 0..avail.min(drained.len()) {
            if let Some(s) = out_cons.try_pop() {
                drained[i] = s;
                got += 1;
            }
        }
        for i in (0..got).step_by(2) {
            mono_out.push((drained[i] + drained[i + 1]) * 0.5);
        }
        for &m in mono_out.iter() {
            acoustic.push_back(m);
        }
        // 2. build input block: echo from acoustic path + seed burst
        let mut block_in = Vec::with_capacity(frames_per_tick);
        for _ in 0..frames_per_tick {
            let echo = if acoustic.len() > delay { acoustic.pop_front().unwrap_or(0.0) * gain } else { 0.0 };
            let mut mic = echo;
            if seed_frames > 0 {
                rng = rng.wrapping_mul(1664525).wrapping_add(1013904223);
                mic += ((rng >> 8) as f32 / 16777216.0 - 1.0) * 0.2;
                seed_frames -= 1;
            }
            block_in.push(mic);
        }
        for &s in block_in.iter() {
            while in_prod.try_push(s).is_err() { pump.tick(); }
        }
        // 3. run the pump a few times per block
        for _ in 0..3 { pump.tick(); }
        if tick % 40 == 0 {
            let rms = if mono_out.is_empty() { 0.0 } else {
                (mono_out.iter().map(|x| x * x).sum::<f32>() / mono_out.len() as f32).sqrt()
            };
            out_level_series.push(20.0 * rms.max(1e-9).log10());
        }
    }
    println!("mode: {}", if echo_cancel { "AEC ON" } else { "AEC OFF" });
    print!("output level trajectory (dB, every 200ms):");
    for v in out_level_series.iter() { print!(" {:.0}", v); }
    println!();
    let n = out_level_series.len();
    let early = out_level_series[2.min(n-1)];
    let late = out_level_series[n - 2];
    println!("early(0.4s)={:.1}dB late(~12s)={:.1}dB delta={:.1}dB", early, late, late - early);
    if echo_cancel {
        println!("{}", if late < -60.0 { "PASS: echo loop decays to silence" } else if late < early - 12.0 { "PARTIAL: echo decaying but not dead" } else { "FAIL: echo persists or regenerates" });
    } else {
        println!("{}", if late > early - 6.0 { "CONFIRMED: uncancelled echo loop persists (baseline reproduction)" } else { "unexpected: loop decayed even without AEC" });
    }
}
