//! Leak-surface measurement probe for the ambient-classifier hardening pass.
//!
//! The shipped gate classifies voice purely by RNNoise speech probability.
//! Its documented leak surface is speech the model mistakes for noise:
//! whispers, isolated fricatives, steady humming. This probe measures
//! INDEPENDENT evidence channels alongside the RNNoise probability across a
//! synthesized corpus — leak types on one side, false-positive risks on the
//! other — so a hardened rule rests on measured separation, not theory.
//!
//! Not part of the shipped binary — a development measurement tool.

use nnnoiseless::DenoiseState;
use std::f32::consts::PI;

const FRAME: usize = DenoiseState::FRAME_SIZE; // 480 = 10 ms at 48 kHz
const RATE: f32 = 48000.0;

fn lcg(seed: &mut u32) -> f32 {
    *seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
    *seed as f32 / u32::MAX as f32 - 0.5
}

// ---------------------------------------------------------------------------
// corpus generators — each returns samples at 48 kHz mono
// ---------------------------------------------------------------------------

fn voice_speech(frames: usize) -> Vec<f32> {
    let mut phase = 0.0f32;
    (0..frames)
        .map(|i| {
            let t = i as f32 / RATE;
            let f0 = 140.0 + 25.0 * (2.0 * PI * 0.5 * t).sin();
            phase += 2.0 * PI * f0 / RATE;
            let gate = (2.2 * t).sin() > -0.6;
            if gate {
                0.25 * phase.sin() + 0.12 * (2.0 * phase).sin() + 0.06 * (3.0 * phase).sin()
            } else {
                0.0
            }
        })
        .collect()
}

/// Whispered speech: no vocal-fold periodicity at all — shaped noise with
/// syllabic envelope rhythm and two formant-ish resonant bands. This is the
/// leak class RNNoise is documented to miss.
fn whisper_like(frames: usize, seed: &mut u32) -> Vec<f32> {
    let mut out = vec![0.0f32; frames];
    let mut bp1 = 0.0f32;
    let mut bp2 = 0.0f32;
    for i in 0..frames {
        let t = i as f32 / RATE;
        // syllabic amplitude rhythm, 3-5 Hz with irregularities
        let env = (0.5 + 0.5 * (2.0 * PI * (3.4 + 0.8 * (2.0 * PI * 0.23 * t).sin()) * t).sin()).powi(2);
        let w = lcg(seed) * 2.0;
        // two bandpass-ish resonances: low formant region plus fricative band
        bp1 = bp1 * 0.88 + w * 0.12;
        bp2 = bp2 * 0.72 + w * 0.28;
        let shaped = (w - bp1) * 0.6 + (bp1 - bp2) * 0.9 + bp2 * 0.5;
        out[i] = shaped * env * 0.22;
    }
    out
}

/// Realistic vocal humming: pitch with vibrato, slow drift, amplitude
/// micro-modulation and breath noise.
fn hum_voice(frames: usize, seed: &mut u32) -> Vec<f32> {
    let mut phase = 0.0f32;
    (0..frames)
        .map(|i| {
            let t = i as f32 / RATE;
            let f0 = 150.0 + 6.0 * (2.0 * PI * 5.2 * t).sin() + 9.0 * (2.0 * PI * 0.11 * t).sin();
            phase += 2.0 * PI * f0 / RATE;
            let breath = lcg(seed) * 0.02;
            let am = 1.0 + 0.12 * (2.0 * PI * 3.1 * t).sin();
            am * (0.25 * phase.sin() + 0.12 * (2.0 * phase).sin()) + breath
        })
        .collect()
}

/// Perfectly invariant machine-like drone — the known-blind case. Acoustically
/// identical to equipment hum; included to bound what no classifier can do.
fn hum_steady(frames: usize) -> Vec<f32> {
    let mut phase = 0.0f32;
    (0..frames)
        .map(|_| {
            phase += 2.0 * PI * 150.0 / RATE;
            0.25 * phase.sin() + 0.12 * (2.0 * phase).sin()
        })
        .collect()
}

fn typing_like(frames: usize, seed: &mut u32) -> Vec<f32> {
    let mut out = vec![0.0f32; frames];
    for slot in out.iter_mut() {
        *slot = lcg(seed) * 0.001;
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
                let env = (1.0 - k as f32 / 72.0).powi(3);
                out[pos + k] += lcg(seed) * 2.0 * click_amp * env;
            }
            let mut bp = 0.0f32;
            for k in 0..1200 {
                let white = lcg(seed) * 2.0;
                bp = bp * 0.82 + white * 0.18;
                out[pos + k] += bp * click_amp * 0.35 * (-(k as f32) / 300.0).exp();
            }
            pos += 2880 + (*seed as usize % 6720);
        }
        pos += 19200 + (*seed as usize % 57600);
    }
    out
}

/// Desk fan: broadband noise with a weak blade-rate periodic component
/// (~30 Hz fundamental — deliberately OUTSIDE the voice band).
fn fan_noise(frames: usize, seed: &mut u32) -> Vec<f32> {
    let mut out = vec![0.0f32; frames];
    let mut acc = 0.0f32;
    let mut phase = 0.0f32;
    for i in 0..frames {
        let white = lcg(seed) * 0.02;
        acc = (acc + white * 0.1) * 0.995;
        phase += 2.0 * PI * 30.0 / RATE;
        out[i] = acc + white * 0.15 + 0.02 * phase.sin();
    }
    out
}

/// Mains equipment hum: perfectly static 50 Hz plus weak harmonics.
fn mains_hum(frames: usize) -> Vec<f32> {
    let mut phase = 0.0f32;
    (0..frames)
        .map(|_| {
            phase += 2.0 * PI * 50.0 / RATE;
            0.08 * phase.sin() + 0.03 * (2.0 * phase).sin() + 0.015 * (3.0 * phase).sin()
        })
        .collect()
}

fn room_tone(frames: usize, seed: &mut u32) -> Vec<f32> {
    let mut out = vec![0.0f32; frames];
    let mut acc = 0.0f32;
    for slot in out.iter_mut() {
        let white = lcg(seed) * 0.006;
        acc = (acc + white * 0.06) * 0.998;
        *slot = acc + white * 0.08;
    }
    out
}

// ---------------------------------------------------------------------------
// evidence channels
// ---------------------------------------------------------------------------

/// Normalized autocorrelation peak over lags covering 75-400 Hz, plus the lag
/// of that peak. Returns (salience 0..1, best_lag in samples, freq Hz).
fn pitch_evidence(frame: &[f32]) -> (f32, usize, f32) {
    let n = frame.len();
    let mean = frame.iter().sum::<f32>() / n as f32;
    let mut energy = 0.0f32;
    for s in frame.iter() {
        energy += (s - mean) * (s - mean);
    }
    if energy < 1e-8 {
        return (0.0, 0, 0.0);
    }
    let lag_min = (RATE / 400.0) as usize; // 120 samples
    let lag_max = ((RATE / 75.0) as usize).min(n - 1); // 640 samples
    let mut best = 0.0f32;
    let mut best_lag = 0usize;
    for lag in lag_min..=lag_max {
        let mut acc = 0.0f32;
        for i in 0..(n - lag) {
            acc += (frame[i] - mean) * (frame[i + lag] - mean);
        }
        let norm = acc / energy;
        if norm > best {
            best = norm;
            best_lag = lag;
        }
    }
    let freq = if best_lag > 0 { RATE / best_lag as f32 } else { 0.0 };
    (best.max(0.0), best_lag, freq)
}

struct Row {
    rhythm: f32,
    name: &'static str,
    #[allow(dead_code)]
    leak: bool,
    prob_p50: f32,
    prob_max: f32,
    psal_p50: f32,
    psal_p95: f32,
    psal_max: f32,
    pfreq_med: f32,
    drift_cents: f32,
    envmod: f32,
}

fn percentile(mut v: Vec<f32>, q: f32) -> f32 {
    if v.is_empty() {
        return 0.0;
    }
    v.sort_by(|a, b| a.partial_cmp(b).unwrap());
    let idx = ((v.len() - 1) as f32 * q).round() as usize;
    v[idx]
}

fn measure(name: &'static str, leak: bool, signal: &[f32]) -> Row {
    let mut state = DenoiseState::new();
    let mut probs = Vec::new();
    let mut psals = Vec::new();
    let mut pfreqs = Vec::new();
    let mut envelope = Vec::new();
    let mut input = [0.0f32; FRAME];
    let mut output = [0.0f32; FRAME];
    for frame in signal.chunks_exact(FRAME) {
        for (slot, sample) in input.iter_mut().zip(frame.iter()) {
            *slot = sample * 32768.0;
        }
        let prob = state.process_frame(&mut output, &input);
        probs.push(prob);
        let (sal, _lag, freq) = pitch_evidence(frame);
        psals.push(sal);
        if sal > 0.4 {
            pfreqs.push(freq);
        }
        envelope.push(frame.iter().map(|s| s * s).sum::<f32>().sqrt() / FRAME as f32);
    }
    // pitch drift: spread of detected pitch frequency across the signal, in cents
    let drift_cents = if pfreqs.len() > 8 {
        let mut logf: Vec<f32> = pfreqs.iter().map(|f| (f / 100.0).log2()).collect();
        logf.sort_by(|a, b| a.partial_cmp(b).unwrap());
        let lo = logf[logf.len() / 10];
        let hi = logf[logf.len() * 9 / 10];
        (hi - lo) * 1200.0 // cents
    } else {
        0.0
    };
    // syllabic envelope modulation: rhythm in the 2-8 Hz band plus depth.
    // Envelope samples are at 100 Hz (one per 10 ms frame).
    let envmod = if envelope.len() > 50 {
        let mean = envelope.iter().sum::<f32>() / envelope.len() as f32;
        if mean < 1e-9 {
            0.0
        } else {
            let mut crossings = 0usize;
            let mut prev_sign = false;
            let w = 10; // ~100 ms pair separation for the derivative estimate
            for i in w..envelope.len() - w {
                let d = envelope[i + w] - envelope[i - w];
                let sign = d > mean * 0.05;
                if sign != prev_sign && d.abs() > mean * 0.1 {
                    crossings += 1;
                    prev_sign = sign;
                }
            }
            let dur_s = envelope.len() as f32 / 100.0;
            let rate = crossings as f32 / dur_s / 2.0; // full cycles per second
            let var = envelope.iter().map(|e| (e - mean) * (e - mean)).sum::<f32>() / envelope.len() as f32;
            let depth = var.sqrt() / mean;
            if rate >= 2.0 && rate <= 8.0 {
                depth
            } else {
                depth * 0.25 // rhythm out of band: weak evidence
            }
        }
    } else {
        0.0
    };
    // rhythm concentration: fraction of envelope-modulation power in the
    // syllabic 2-8 Hz band, measured by Goertzel bins at 100 Hz envelope
    // sample rate. Whispered/spoken syllable rhythm concentrates here;
    // typing spreads broadband and irregular across higher rates.
    let rhythm = if envelope.len() > 100 {
        let mean = envelope.iter().sum::<f32>() / envelope.len() as f32;
        if mean < 1e-9 {
            0.0
        } else {
            let env: Vec<f32> = envelope.iter().map(|e| e / mean - 1.0).collect();
            let n = env.len();
            let power_at = |freq: f32| -> f32 {
                let w = 2.0 * PI * freq / 100.0;
                let coeff = 2.0 * w.cos();
                let (mut q0, mut q1, mut q2) = (0.0f32, 0.0f32, 0.0f32);
                for sample in env.iter() {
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
            let total: f32 = [1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 7.0, 8.0, 9.0, 11.0, 13.0, 16.0, 19.0].iter().map(|f| power_at(*f)).sum();
            if total < 1e-9 { 0.0 } else { syllabic / total }
        }
    } else {
        0.0
    };
    Row {
        rhythm,
        name,
        leak,
        prob_p50: percentile(probs.clone(), 0.5),
        prob_max: percentile(probs, 1.0),
        psal_p50: percentile(psals.clone(), 0.5),
        psal_p95: percentile(psals.clone(), 0.95),
        psal_max: percentile(psals, 1.0),
        pfreq_med: percentile(pfreqs, 0.5),
        drift_cents,
        envmod,
    }
}

fn main() {
    let secs = 8;
    let frames = (RATE as usize) * secs;
    let mut seed = 42u32;
    let corpus: Vec<(&'static str, bool, Vec<f32>)> = vec![
        ("speech-like (voice)", true, voice_speech(frames)),
        ("whisper-like (voice)", true, whisper_like(frames, &mut seed)),
        ("vocal hum w/ vibrato (voice)", true, hum_voice(frames, &mut seed)),
        ("machine-steady drone (leak floor)", true, hum_steady(frames)),
        ("typing clicks (noise)", false, typing_like(frames, &mut seed)),
        ("desk fan 30Hz blade (noise)", false, fan_noise(frames, &mut seed)),
        ("mains hum 50Hz (noise)", false, mains_hum(frames)),
        ("room tone (noise)", false, room_tone(frames, &mut seed)),
    ];
    println!("{:<38} {:>6} {:>6} | {:>6} {:>6} {:>6} | {:>7} {:>7} {:>6} {:>6}",
        "signal", "prob50", "probmx", "psal50", "psal95", "psalmx", "pfreq", "drift", "envmod", "rhythm");
    for (name, leak, signal) in &corpus {
        let row = measure(name, *leak, signal);
        println!("{:<38} {:>6.2} {:>6.2} | {:>6.2} {:>6.2} {:>6.2} | {:>7.1} {:>7.0} {:>6.2} {:>6.2}",
            row.name, row.prob_p50, row.prob_max, row.psal_p50, row.psal_p95, row.psal_max,
            row.pfreq_med, row.drift_cents, row.envmod, row.rhythm);
    }

    // gate-truth pass: simulate the shipped sliding-window arithmetic —
    // per 130 ms block: max RNNoise prob, plus depth/rhythm of the trailing
    // 1 s window exactly as whisper_evidence() computes them. Both sides of
    // the line: whisper must fire, typing must not.
    for (label, signal) in [
        ("whisper", whisper_like(480 * 13 * 40, &mut 5u32)),
        ("typing", typing_like(480 * 13 * 40, &mut 31u32)),
    ] {
    println!("
per-block {} truth (gate window arithmetic):", label);
    println!("{:>5} {:>7} {:>6} {:>7}", "block", "probmx", "depth", "rhythm");
    let whisper = signal;
    let block = 480 * 13;
    let mut state = DenoiseState::new();
    let mut ring = vec![0.0f32; 100];
    let mut pos = 0usize;
    let mut filled = false;
    let mut input = [0.0f32; FRAME];
    let mut output = [0.0f32; FRAME];
    for (bi, chunk) in whisper.chunks_exact(block).enumerate().take(20) {
        let mut bmax = 0.0f32;
        for frame in chunk.chunks_exact(FRAME) {
            for (slot, sample) in input.iter_mut().zip(frame.iter()) {
                *slot = sample * 32768.0;
            }
            let prob = state.process_frame(&mut output, &input);
            bmax = bmax.max(prob);
            ring[pos] = (frame.iter().map(|x| x * x).sum::<f32>() / FRAME as f32).sqrt();
            pos = (pos + 1) % 100;
            if pos == 0 { filled = true; }
        }
        if !filled { println!("{:>5} {:>7.2}   (window filling)", bi, bmax); continue; }
        let mut env = vec![0.0f32; 100];
        for i in 0..100 { env[i] = ring[(pos + i) % 100]; }
        let mean = env.iter().sum::<f32>() / 100.0;
        let var = env.iter().map(|e| (e - mean) * (e - mean)).sum::<f32>() / 100.0;
        let depth = var.sqrt() / mean;
        let series: Vec<f32> = env.iter().map(|e| e / mean - 1.0).collect();
        let power_at = |freq: f32| -> f32 {
            let w = 2.0 * PI * freq / 100.0;
            let coeff = 2.0 * w.cos();
            let (mut q0, mut q1, mut q2) = (0.0f32, 0.0f32, 0.0f32);
            for sample in series.iter() {
                q0 = coeff * q1 - q2 + sample;
                q2 = q1; q1 = q0;
            }
            q1 * q1 + q2 * q2 - coeff * q1 * q2
        };
        let syllabic: f32 = [3.0, 4.0, 5.0, 6.0, 7.0].iter().map(|f| power_at(*f)).sum();
        let total: f32 = [1.0, 2.0, 3.0, 4.0, 5.0, 6.0, 7.0, 8.0, 9.0, 11.0, 13.0, 16.0, 19.0].iter().map(|f| power_at(*f)).sum();
        let rhythm = if total < 1e-9 { 0.0 } else { syllabic / total };
        println!("{:>5} {:>7.2} {:>6.2} {:>7.2}", bi, bmax, depth, rhythm);
    }
    }
}
