//! Diagnostic probe: prints per-frame RNNoise speech probabilities for
//! synthetic voice-like / typing-like / noise signals so the ambient gate
//! thresholds rest on measured behavior rather than guesses.
//! Not part of the shipped binary — a development measurement tool.

use nnnoiseless::DenoiseState;
use std::f32::consts::PI;

const FRAME: usize = DenoiseState::FRAME_SIZE;

fn voice_like(rate: f32, frames: usize, t0: f32) -> Vec<f32> {
    let mut phase = 0.0f32;
    (0..frames)
        .map(|i| {
            let t = t0 + i as f32 / rate;
            let f0 = 140.0 + 25.0 * (2.0 * PI * 0.5 * t).sin();
            phase += 2.0 * PI * f0 / rate;
            let gate = (2.2 * t).sin() > -0.6;
            if gate {
                0.25 * phase.sin() + 0.12 * (2.0 * phase).sin() + 0.06 * (3.0 * phase).sin()
            } else {
                0.0
            }
        })
        .collect()
}

fn typing_like(frames: usize, seed: &mut u32) -> Vec<f32> {
    let mut out = vec![0.0f32; frames];
    for slot in out.iter_mut() {
        *seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
        *slot = (*seed as f32 / u32::MAX as f32 - 0.5) * 0.004;
    }
    let mut pos = 480;
    while pos + 96 < frames {
        for k in 0..48 {
            *seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
            let click = (*seed as f32 / u32::MAX as f32 - 0.5) * 0.5 * (1.0 - k as f32 / 48.0).powi(2);
            out[pos + k] += click;
        }
        pos += 4800 + (*seed as usize % 4800);
    }
    out
}

fn fan_noise(frames: usize, seed: &mut u32) -> Vec<f32> {
    // steady brown-ish noise floor, no transients
    let mut out = vec![0.0f32; frames];
    let mut acc = 0.0f32;
    for slot in out.iter_mut() {
        *seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
        let white = (*seed as f32 / u32::MAX as f32 - 0.5) * 0.02;
        acc = (acc + white * 0.1) * 0.995;
        *slot = acc + white * 0.15;
    }
    out
}

/// Physically-plausible key clicks: a 1-2 ms broadband attack plus a short
/// resonant case decay (bandpassed noise, ~20-40 ms tail), in irregular
/// bursts of 2-7 strikes separated by pauses — how typing actually sounds at
/// a headset mic, tens of dB below speech level.
fn realistic_typing(frames: usize, seed: &mut u32, click_amp: f32) -> Vec<f32> {
    let mut out = vec![0.0f32; frames];
    // quiet room floor
    for slot in out.iter_mut() {
        *seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
        *slot = (*seed as f32 / u32::MAX as f32 - 0.5) * 0.001;
    }
    let mut pos = 2400;
    while pos + 2400 < frames {
        // one burst of 2-7 clicks
        let burst = 2 + (*seed as usize % 6);
        for _ in 0..burst {
            if pos + 2400 >= frames {
                break;
            }
            // attack: 1.5 ms dense broadband click
            for k in 0..72 {
                *seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
                let env = (1.0 - k as f32 / 72.0).powi(3);
                out[pos + k] += (*seed as f32 / u32::MAX as f32 - 0.5) * 2.0 * click_amp * env;
            }
            // case resonance: decaying bandpassed rattle, ~25 ms
            let mut bp = 0.0f32;
            for k in 0..1200 {
                *seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
                let white = (*seed as f32 / u32::MAX as f32 - 0.5) * 2.0;
                bp = bp * 0.82 + white * 0.18; // crude bandpass character
                let env = (-(k as f32) / 300.0).exp();
                out[pos + k] += bp * click_amp * 0.35 * env;
            }
            // irregular inter-key gap 60-200 ms
            *seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
            pos += 2880 + (*seed as usize % 6720);
        }
        // inter-burst pause 400-1600 ms
        *seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
        pos += 19200 + (*seed as usize % 57600);
    }
    out
}

fn probe(name: &str, signal: &[f32]) {
    let mut state = DenoiseState::new();
    let mut input = [0.0f32; FRAME];
    let mut output = [0.0f32; FRAME];
    print!("{name}: ");
    let mut probs = Vec::new();
    for frame in signal.chunks_exact(FRAME) {
        for (slot, sample) in input.iter_mut().zip(frame.iter()) {
            *slot = sample * 32768.0;
        }
        let p = state.process_frame(&mut output, &input);
        probs.push(p);
    }
    // print compact histogram-ish trajectory: frame index and prob for prob > 0.1
    let max = probs.iter().cloned().fold(0.0f32, f32::max);
    let mean = probs.iter().sum::<f32>() / probs.len().max(1) as f32;
    let over_half = probs.iter().filter(|p| **p >= 0.5).count();
    let over_third = probs.iter().filter(|p| **p >= 0.35).count();
    println!(
        "frames={} max={:.3} mean={:.3} >=0.5:{} >=0.35:{}",
        probs.len(),
        max,
        mean,
        over_half,
        over_third
    );
    let traj: Vec<String> = probs.iter().map(|p| format!("{:.2}", p)).collect();
    println!("  traj: {}", traj.join(" "));
}

fn main() {
    let rate = 48000.0;
    let block = 480 * 13;
    println!("== voice-like tone (5s) ==");
    probe("voice", &voice_like(rate, block * 40, 0.0));
    println!("== realistic typing (quiet/loud) ==");
    let mut seed = 7u32;
    probe("typing-quiet", &realistic_typing(block * 40, &mut seed, 0.04));
    let mut seed = 7u32;
    probe("typing-loud", &realistic_typing(block * 40, &mut seed, 0.20));
    println!("== dense periodic clicks (worst case) ==");
    let mut seed = 7u32;
    probe("typing7", &typing_like(block * 40, &mut seed));
    println!("== fan noise (5s) ==");
    let mut seed = 3u32;
    probe("fan", &fan_noise(block * 40, &mut seed));
    println!("== silence ==");
    probe("silence", &vec![0.0f32; block * 10]);
    println!("== voice onset mid-stream: noise then voice ==");
    let mut seed = 5u32;
    let mut mixed = typing_like(block * 20, &mut seed);
    let voice = voice_like(rate, block * 20, 0.0);
    mixed.extend_from_slice(&voice);
    probe("noise-then-voice", &mixed);
}
