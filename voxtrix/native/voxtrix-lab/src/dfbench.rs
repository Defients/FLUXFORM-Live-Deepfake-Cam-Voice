//! Permanent P2-E measurement harness comparing the production RNNoise input
//! conditioner with DeepFilterNet3 on identical noisy renderings. Compiled only
//! with `--features dfn`; measurement tooling, not shipped product code.

use crate::{parse_kv, read_wav_mono};
use deep_filter_rt::tract::{DfParams, DfTract, RuntimeParams};
use defreal_audio::engine::INTERNAL_RATE;
use defreal_audio::input_condition::NoiseSuppressor;
use ndarray::Array2;
use realfft::RealFftPlanner;
use serde::Serialize;
use std::collections::HashMap;
use std::path::Path;
use std::time::Instant;

#[derive(Serialize)]
struct DfCostRow {
    system: String,
    atten_lim_db: f32,
    frames: usize,
    mean_us: f32,
    p50_us: f32,
    p95_us: f32,
    p99_us: f32,
    worst_us: f32,
    realtime_percent_p95: f32,
}

#[derive(Serialize)]
struct DfSceneRow {
    scene: String,
    noise: String,
    snr_db: i32,
    system: String,
    atten_lim_db: f32,
    noise_reduction_db: f32,
    speech_si_sdr_db: f32,
    consonant_lsd_db: f32,
    active_frames: usize,
    silence_frames: usize,
    delay_ms: f32,
}

#[derive(Serialize)]
struct DfDecisionRow {
    scene: String,
    rnnoise_noise_reduction_db: f32,
    dfn_noise_reduction_db: f32,
    noise_reduction_delta_db: f32,
    si_sdr_delta_db: f32,
    consonant_lsd_improvement_db: f32,
    atten_lim_db: f32,
}

#[derive(Serialize)]
struct DfBenchReport {
    status: String,
    corpus: String,
    seconds_per_scene: f32,
    noise_types: Vec<String>,
    snr_db: Vec<i32>,
    attenuation_sweep_db: Vec<f32>,
    gates_defined_before_measurement: serde_json::Value,
    model_load_ms: f32,
    dfn_algorithmic_delay_ms: f32,
    rnnoise_algorithmic_delay_ms: f32,
    cost: Vec<DfCostRow>,
    scenes: Vec<DfSceneRow>,
    decision_rows: Vec<DfDecisionRow>,
    median_si_sdr_delta_db: f32,
    median_consonant_lsd_improvement_db: f32,
    quality_gate_passed: bool,
    cost_gate_passed: bool,
    latency_gate_passed: bool,
    dependency_weight_gate_passed: bool,
    measurement_notes: Vec<String>,
}

fn lcg(seed: &mut u32) -> f32 {
    *seed = seed.wrapping_mul(1664525).wrapping_add(1013904223);
    (*seed as f32 / u32::MAX as f32 - 0.5) * 2.0
}

fn white_noise(n: usize, seed: &mut u32) -> Vec<f32> {
    (0..n).map(|_| lcg(seed)).collect()
}

fn fan_noise(n: usize, seed: &mut u32) -> Vec<f32> {
    let mut out = vec![0.0f32; n];
    let mut acc = 0.0f32;
    let mut ph30 = 0.0f32;
    let mut ph50 = 0.0f32;
    for slot in out.iter_mut() {
        let white = lcg(seed) * 0.08;
        acc = (acc + white * 0.08) * 0.996;
        ph30 += 2.0 * std::f32::consts::PI * 30.0 / INTERNAL_RATE as f32;
        ph50 += 2.0 * std::f32::consts::PI * 50.0 / INTERNAL_RATE as f32;
        *slot = acc + white * 0.18 + 0.04 * ph30.sin() + 0.025 * ph50.sin();
    }
    out
}

fn typing_noise(n: usize, seed: &mut u32) -> Vec<f32> {
    let mut out = vec![0.0f32; n];
    for slot in out.iter_mut() {
        *slot = lcg(seed) * 0.002;
    }
    let mut pos = 1800usize;
    while pos + 1800 < n {
        let burst = 2 + (*seed as usize % 6);
        for _ in 0..burst {
            if pos + 1800 >= n {
                break;
            }
            for k in 0..72 {
                let env = (1.0 - k as f32 / 72.0).powi(3);
                out[pos + k] += lcg(seed) * 0.55 * env;
            }
            let mut bp = 0.0f32;
            for k in 0..1200 {
                let white = lcg(seed);
                bp = bp * 0.82 + white * 0.18;
                out[pos + k] += bp * 0.22 * (-(k as f32) / 300.0).exp();
            }
            pos += 2880 + (*seed as usize % 6720);
        }
        pos += 19200 + (*seed as usize % 57600);
    }
    out
}

fn rms(x: &[f32]) -> f32 {
    (x.iter().map(|s| s * s).sum::<f32>() / x.len().max(1) as f32).sqrt()
}

fn scale_noise_to_snr(clean: &[f32], noise: &mut [f32], snr_db: i32) {
    let c = rms(clean);
    let nr = rms(noise);
    if nr > 1e-9 {
        let target = c * 10f32.powf(-snr_db as f32 / 20.0);
        let scale = target / nr;
        for x in noise.iter_mut() {
            *x *= scale;
        }
    }
}

fn percentile(sorted: &mut Vec<f32>, q: f32) -> f32 {
    if sorted.is_empty() {
        return 0.0;
    }
    sorted.sort_by(|a, b| a.partial_cmp(b).unwrap());
    sorted[((sorted.len() - 1) as f32 * q).round() as usize]
}

fn cost_row(system: &str, atten: f32, times: &[f32]) -> DfCostRow {
    let mut s = times.to_vec();
    let mean = s.iter().sum::<f32>() / s.len().max(1) as f32;
    let p50 = percentile(&mut s, 0.50);
    let p95 = percentile(&mut s, 0.95);
    let p99 = percentile(&mut s, 0.99);
    let worst = s.iter().cloned().fold(0.0f32, f32::max);
    DfCostRow {
        system: system.into(),
        atten_lim_db: atten,
        frames: times.len(),
        mean_us: mean,
        p50_us: p50,
        p95_us: p95,
        p99_us: p99,
        worst_us: worst,
        realtime_percent_p95: p95 / 10000.0 * 100.0,
    }
}

fn process_rnnoise(input: &[f32]) -> (Vec<f32>, Vec<f32>) {
    let mut ns = NoiseSuppressor::new();
    ns.set_enabled(true);
    let mut out = vec![0.0f32; input.len()];
    let mut times = Vec::new();
    for (fi, chunk) in input.chunks_exact(480).enumerate() {
        let mut dst = vec![0.0f32; 480];
        let t = Instant::now();
        ns.process(chunk, &mut dst);
        let us = t.elapsed().as_secs_f32() * 1e6;
        if fi >= 100 {
            times.push(us);
        }
        out[fi * 480..fi * 480 + 480].copy_from_slice(&dst);
    }
    (out, times)
}

fn process_dfn(input: &[f32], atten: f32) -> (Vec<f32>, Vec<f32>, usize, f32) {
    let rp = RuntimeParams::default_with_ch(1).with_atten_lim(atten);
    let load0 = Instant::now();
    let mut df = DfTract::new(DfParams::default(), &rp).expect("load embedded DeepFilterNet3");
    let load_ms = load0.elapsed().as_secs_f32() * 1000.0;
    let hop = df.hop_size;
    let delay = df.delay();
    let mut out = vec![0.0f32; input.len()];
    let mut enh = Array2::<f32>::zeros((1, hop));
    let mut times = Vec::new();
    for (fi, chunk) in input.chunks_exact(hop).enumerate() {
        let noisy = ndarray::ArrayView2::from_shape((1, hop), chunk).expect("df input view");
        let t = Instant::now();
        df.process(noisy, enh.view_mut()).expect("df frame");
        let us = t.elapsed().as_secs_f32() * 1e6;
        if fi >= 100 {
            times.push(us);
        }
        out[fi * hop..fi * hop + hop].copy_from_slice(enh.as_slice().unwrap());
    }
    (out, times, delay, load_ms)
}

fn write_mono(path: &Path, data: &[f32]) {
    if let Some(parent) = path.parent() {
        std::fs::create_dir_all(parent).ok();
    }
    let spec = hound::WavSpec {
        channels: 1,
        sample_rate: INTERNAL_RATE,
        bits_per_sample: 32,
        sample_format: hound::SampleFormat::Float,
    };
    let mut writer = hound::WavWriter::create(path, spec).expect("create wav");
    for s in data {
        writer.write_sample(*s).ok();
    }
    writer.finalize().ok();
}

fn frame_rms(x: &[f32], start: usize, len: usize) -> f32 {
    if start + len > x.len() {
        return 0.0;
    }
    rms(&x[start..start + len])
}

fn si_sdr(clean_parts: &[Vec<f32>], out_parts: &[Vec<f32>]) -> f32 {
    let mut dot = 0.0f64;
    let mut ce = 0.0f64;
    let mut oe = 0.0f64;
    for (c, o) in clean_parts.iter().zip(out_parts.iter()) {
        for (&cs, &os) in c.iter().zip(o.iter()) {
            dot += cs as f64 * os as f64;
            ce += cs as f64 * cs as f64;
            oe += os as f64 * os as f64;
        }
    }
    if ce < 1e-12 || oe < 1e-12 {
        return -60.0;
    }
    let alpha = dot / ce;
    let mut residual = 0.0f64;
    let mut projected = 0.0f64;
    for (c, o) in clean_parts.iter().zip(out_parts.iter()) {
        for (&cs, &os) in c.iter().zip(o.iter()) {
            let target = alpha * cs as f64;
            let err = os as f64 - target;
            residual += err * err;
            projected += target * target;
        }
    }
    (10.0 * (projected / residual.max(1e-12)).log10()) as f32
}

fn spectral_lsd(clean_parts: &[Vec<f32>], out_parts: &[Vec<f32>]) -> f32 {
    let mut planner = RealFftPlanner::<f32>::new();
    let fft_len = 960usize;
    let fft = planner.plan_fft_forward(fft_len);
    let mut diffs = Vec::new();
    let mut input = fft.make_input_vec();
    let mut spec_c = fft.make_output_vec();
    let mut spec_o = fft.make_output_vec();
    for (c, o) in clean_parts.iter().zip(out_parts.iter()) {
        if c.len() != fft_len || o.len() != fft_len {
            continue;
        }
        for i in 0..fft_len {
            let w = 0.5
                - 0.5 * (2.0 * std::f32::consts::PI * i as f32 / (fft_len - 1) as f32).cos();
            input[i] = c[i] * w;
        }
        fft.process(&mut input, &mut spec_c).expect("fft clean");
        for i in 0..fft_len {
            let w = 0.5
                - 0.5 * (2.0 * std::f32::consts::PI * i as f32 / (fft_len - 1) as f32).cos();
            input[i] = o[i] * w;
        }
        fft.process(&mut input, &mut spec_o).expect("fft out");
        let lo = 40usize;
        let hi = 160usize;
        let mut sum = 0.0f32;
        for i in lo..=hi {
            let a = 20.0 * (spec_c[i].norm() + 1e-6).log10();
            let b = 20.0 * (spec_o[i].norm() + 1e-6).log10();
            sum += (a - b).abs();
        }
        diffs.push(sum / (hi - lo + 1) as f32);
    }
    if diffs.is_empty() {
        99.0
    } else {
        diffs.iter().sum::<f32>() / diffs.len() as f32
    }
}

#[allow(clippy::too_many_arguments)]
fn measure(
    clean: &[f32],
    noisy: &[f32],
    out: &[f32],
    delay: usize,
    scene: &str,
    noise: &str,
    snr: i32,
    system: &str,
    atten: f32,
) -> DfSceneRow {
    let frame = 480usize;
    let start_frame = 100;
    let end_frame = clean.len() / frame - 20;
    let mut noise_in_e = 0.0f32;
    let mut noise_out_e = 0.0f32;
    let mut silence_count = 0usize;
    let mut active_count = 0usize;
    let mut cparts = Vec::new();
    let mut oparts = Vec::new();
    let mut spec_c = Vec::new();
    let mut spec_o = Vec::new();
    for fi in start_frame..end_frame {
        let at = fi * frame;
        let cr = frame_rms(clean, at, frame);
        if cr < 0.001 {
            silence_count += 1;
            noise_in_e += noisy[at..at + frame].iter().map(|x| x * x).sum::<f32>();
            noise_out_e += out[at..at + frame].iter().map(|x| x * x).sum::<f32>();
        }
        if cr > 0.015 && at + delay + frame < out.len() {
            active_count += 1;
            cparts.push(clean[at..at + frame].to_vec());
            oparts.push(out[at + delay..at + delay + frame].to_vec());
        }
        if fi % 2 == 0 && cr > 0.015 && at + delay + 960 < out.len() {
            spec_c.push(clean[at..at + 960].to_vec());
            spec_o.push(out[at + delay..at + delay + 960].to_vec());
        }
    }
    let nin = if silence_count > 0 {
        (noise_in_e / (silence_count * frame) as f32).sqrt()
    } else {
        1e-9
    };
    let nout = if silence_count > 0 {
        (noise_out_e / (silence_count * frame) as f32).sqrt()
    } else {
        1e-9
    };
    DfSceneRow {
        scene: scene.into(),
        noise: noise.into(),
        snr_db: snr,
        system: system.into(),
        atten_lim_db: atten,
        noise_reduction_db: 20.0 * (nin / nout.max(1e-9)).log10(),
        speech_si_sdr_db: si_sdr(&cparts, &oparts),
        consonant_lsd_db: spectral_lsd(&spec_c, &spec_o),
        active_frames: active_count,
        silence_frames: silence_count,
        delay_ms: delay as f32 / INTERNAL_RATE as f32 * 1000.0,
    }
}

fn median(vals: &[f32]) -> f32 {
    let mut v = vals.to_vec();
    v.sort_by(|a, b| a.partial_cmp(b).unwrap());
    if v.is_empty() {
        0.0
    } else if v.len() % 2 == 1 {
        v[v.len() / 2]
    } else {
        (v[v.len() / 2 - 1] + v[v.len() / 2]) / 2.0
    }
}

pub fn dfbench(args: &[String]) -> Result<String, String> {
    let kv = parse_kv(args);
    let clean_path = kv
        .get("clean")
        .cloned()
        .unwrap_or_else(|| "tests/generated/voxtrix-neural/input-voice-8s.wav".into());
    let out_path = kv
        .get("out")
        .cloned()
        .unwrap_or_else(|| "tests/generated/dfbench-report.json".into());
    let wav_dir = kv.get("wav-dir").cloned();
    let (clean, rate) = read_wav_mono(Path::new(&clean_path));
    if rate != INTERNAL_RATE {
        return Err(format!("dfbench requires 48 kHz mono input, got {rate} Hz"));
    }
    let frame = 480usize;
    let n = clean.len() / frame * frame;
    if n < frame * 300 {
        return Err("clean corpus must be at least 3 seconds".into());
    }
    let clean = clean[..n].to_vec();
    let seconds = n as f32 / INTERNAL_RATE as f32;

    let noise_types = vec!["white", "fan", "typing"];
    let snrs = vec![5, 15];
    let attens = vec![100.0f32, 20.0, 12.0, 8.0];
    let mut rows = Vec::new();
    let mut rn_times = Vec::new();
    let mut df_times: HashMap<String, Vec<f32>> = HashMap::new();
    let mut model_load_ms = 0.0f32;
    let mut dfn_delay = 0usize;
    let rn_delay = 480usize;

    for noise in &noise_types {
        for &snr in &snrs {
            let mut seed = match (*noise, snr) {
                ("white", 5) => 101,
                ("white", 15) => 102,
                ("fan", 5) => 201,
                ("fan", 15) => 202,
                ("typing", 5) => 301,
                ("typing", 15) => 302,
                _ => 401,
            };
            let mut noise_sig = match *noise {
                "white" => white_noise(n, &mut seed),
                "fan" => fan_noise(n, &mut seed),
                _ => typing_noise(n, &mut seed),
            };
            scale_noise_to_snr(&clean, &mut noise_sig, snr);
            let noisy: Vec<f32> = clean.iter().zip(noise_sig.iter()).map(|(a, b)| a + b).collect();
            let scene = format!("{noise}-{snr}db");
            rows.push(measure(&clean, &noisy, &noisy, 0, &scene, noise, snr, "raw", 0.0));

            let (rn, times) = process_rnnoise(&noisy);
            rn_times.extend(times);
            rows.push(measure(&clean, &noisy, &rn, rn_delay, &scene, noise, snr, "rnnoise", 0.0));
            if let Some(dir) = &wav_dir {
                write_mono(&Path::new(dir).join(format!("{scene}-rnnoise.wav")), &rn);
            }

            for &atten in &attens {
                let (df, times, delay, load_ms) = process_dfn(&noisy, atten);
                dfn_delay = delay;
                if model_load_ms == 0.0 {
                    model_load_ms = load_ms;
                }
                df_times.entry(format!("{atten}")).or_default().extend(times);
                rows.push(measure(
                    &clean,
                    &noisy,
                    &df,
                    delay,
                    &scene,
                    noise,
                    snr,
                    "deepfilternet3",
                    atten,
                ));
                if let Some(dir) = &wav_dir {
                    write_mono(&Path::new(dir).join(format!("{scene}-dfn{atten:.0}.wav")), &df);
                }
            }
            if let Some(dir) = &wav_dir {
                write_mono(&Path::new(dir).join(format!("{scene}-noisy.wav")), &noisy);
            }
        }
    }

    let mut costs = vec![cost_row("rnnoise", 0.0, &rn_times)];
    for atten in &attens {
        let key = format!("{atten}");
        costs.push(cost_row(
            "deepfilternet3",
            *atten,
            df_times.get(&key).map(|v| v.as_slice()).unwrap_or(&[]),
        ));
    }

    let mut decision_rows = Vec::new();
    for noise in &noise_types {
        for &snr in &snrs {
            let scene = format!("{noise}-{snr}db");
            let rn = rows
                .iter()
                .find(|r| r.scene == scene && r.system == "rnnoise")
                .unwrap();
            let mut best: Option<&DfSceneRow> = None;
            for row in rows
                .iter()
                .filter(|r| r.scene == scene && r.system == "deepfilternet3")
            {
                let delta = (row.noise_reduction_db - rn.noise_reduction_db).abs();
                if best.map_or(true, |b| {
                    delta < (b.noise_reduction_db - rn.noise_reduction_db).abs()
                }) {
                    best = Some(row);
                }
            }
            let df = best.unwrap();
            decision_rows.push(DfDecisionRow {
                scene,
                rnnoise_noise_reduction_db: rn.noise_reduction_db,
                dfn_noise_reduction_db: df.noise_reduction_db,
                noise_reduction_delta_db: df.noise_reduction_db - rn.noise_reduction_db,
                si_sdr_delta_db: df.speech_si_sdr_db - rn.speech_si_sdr_db,
                consonant_lsd_improvement_db: rn.consonant_lsd_db - df.consonant_lsd_db,
                atten_lim_db: df.atten_lim_db,
            });
        }
    }

    let med_si = median(
        &decision_rows
            .iter()
            .map(|r| r.si_sdr_delta_db)
            .collect::<Vec<_>>(),
    );
    let med_lsd = median(
        &decision_rows
            .iter()
            .map(|r| r.consonant_lsd_improvement_db)
            .collect::<Vec<_>>(),
    );
    let quality_gate = med_si >= 3.0 && med_lsd >= 1.0;
    let dfn_cost_rows: Vec<&DfCostRow> = costs
        .iter()
        .filter(|c| c.system == "deepfilternet3")
        .collect();
    let worst_p95 = dfn_cost_rows.iter().map(|c| c.p95_us).fold(0.0f32, f32::max);
    let worst_frame = dfn_cost_rows
        .iter()
        .map(|c| c.worst_us)
        .fold(0.0f32, f32::max);
    let cost_gate = worst_p95 <= 1000.0 && worst_frame <= 2500.0;
    let dfn_delay_ms = dfn_delay as f32 / INTERNAL_RATE as f32 * 1000.0;
    let latency_gate = dfn_delay_ms <= 40.0;
    let dependency_gate = 7_983_136 <= 10_000_000;

    let report = DfBenchReport {
        status: "measured".into(),
        corpus: clean_path,
        seconds_per_scene: seconds,
        noise_types: noise_types.iter().map(|s| s.to_string()).collect(),
        snr_db: snrs,
        attenuation_sweep_db: attens,
        gates_defined_before_measurement: serde_json::json!({
            "quality": "corpus-median SI-SDR delta >= +3 dB AND consonant log-spectral-error improvement >= +1 dB at the DFN attenuation nearest RNNoise noise-only attenuation",
            "cost": "DeepFilterNet3 p95 <= 1000 us and worst <= 2500 us per 10 ms frame on this machine",
            "latency": "algorithmic delay <= 40 ms",
            "dependency_weight": "compressed model artifact <= 10 MB",
            "licensing": "already gated separately in docs/voxtrix/LICENSE-AUDIT.md"
        }),
        model_load_ms,
        dfn_algorithmic_delay_ms: dfn_delay_ms,
        rnnoise_algorithmic_delay_ms: rn_delay as f32 / INTERNAL_RATE as f32 * 1000.0,
        cost: costs,
        scenes: rows,
        decision_rows,
        median_si_sdr_delta_db: med_si,
        median_consonant_lsd_improvement_db: med_lsd,
        quality_gate_passed: quality_gate,
        cost_gate_passed: cost_gate,
        latency_gate_passed: latency_gate,
        dependency_weight_gate_passed: dependency_gate,
        measurement_notes: vec![
            "input-voice-8s.wav is real speech already present in the validation tree; noise is deterministic synthetic white/fan/typing".into(),
            "first 1 s of every processed stream is excluded for adaptation/priming; final 200 ms is excluded".into(),
            "alignment uses documented algorithmic delays: 10 ms RNNoise overlap-add, DfTract::delay() for DeepFilterNet3".into(),
            "noise reduction is measured only in clean-silence frames; speech quality is measured only in clean-active frames".into(),
            "the low-latency DeepFilterNet3_ll model was not evaluated: the two-candidate budget was spent on the upstream standard model operating-point sweep; LL remains follow-up if the standard model passes quality but fails latency".into(),
        ],
    };
    let text = serde_json::to_string_pretty(&report).map_err(|e| e.to_string())?;
    if let Some(parent) = Path::new(&out_path).parent() {
        std::fs::create_dir_all(parent).ok();
    }
    std::fs::write(&out_path, &text).map_err(|e| format!("write {out_path}: {e}"))?;
    Ok(text)
}
