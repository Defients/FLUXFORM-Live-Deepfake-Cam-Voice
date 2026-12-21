use defreal_audio::offline::{render_ab, render_wav};
use defreal_audio::engine::INTERNAL_RATE;
use defreal_dsp::{ChainParams, DspChain};
use defreal_dsp::preset::factory_presets;
use serde::Serialize;
use std::path::Path;
use std::time::Instant;

#[cfg(feature = "dfn")]
mod dfbench;

#[derive(Serialize)]
struct BenchReport {
    blocks: usize,
    block_ms: f32,
    mean_us: f32,
    p95_us: f32,
    p99_us: f32,
    worst_us: f32,
    realtime_factor_p95: f32,
    output_finite: bool,
    output_peak: f32,
}

fn preset_by_name(name: &str) -> defreal_dsp::Preset {
    let presets = factory_presets();
    presets
        .into_iter()
        .find(|p| p.name.eq_ignore_ascii_case(name))
        .unwrap_or_else(|| factory_presets().remove(0))
}

fn bench(blocks: usize) -> BenchReport {
    let sr = INTERNAL_RATE as f32;
    let block = (INTERNAL_RATE as f32 * 0.005) as usize;
    let mut chain = DspChain::new(sr, 0x707A1u64);
    let params = ChainParams::default();
    let input: Vec<f32> = (0..block)
        .map(|i| 0.2 * (2.0 * std::f32::consts::PI * 220.0 * i as f32 / sr).sin())
        .collect();
    let mut out = vec![0.0f32; block * 2];
    let mut times = Vec::with_capacity(blocks);
    for _ in 0..blocks {
        let t = Instant::now();
        chain.process(&input, &mut out, &params);
        times.push(t.elapsed().as_secs_f32() * 1_000_000.0);
    }
    times.sort_by(|a, b| a.partial_cmp(b).unwrap());
    let mean = times.iter().sum::<f32>() / times.len() as f32;
    let pick = |q: f32| times[((times.len() - 1) as f32 * q) as usize];
    let p95 = pick(0.95);
    let output_peak = out.iter().fold(0.0f32, |m, s| m.max(s.abs()));
    BenchReport {
        blocks,
        block_ms: 5.0,
        mean_us: mean,
        p95_us: p95,
        p99_us: pick(0.99),
        worst_us: *times.last().unwrap_or(&0.0),
        realtime_factor_p95: 5000.0 / p95.max(0.001),
        output_finite: out.iter().all(|s| s.is_finite()),
        output_peak,
    }
}

fn main() {
    let args: Vec<String> = std::env::args().collect();
    if args.len() < 2 {
        eprintln!("usage: voxtrix-lab bench [blocks] | render <in.wav> <out.wav> [preset] [ab_dir]");
        std::process::exit(2);
    }
    match args[1].as_str() {
        "bench" => {
            let blocks = args.get(2).and_then(|s| s.parse().ok()).unwrap_or(2000);
            println!("{}", serde_json::to_string_pretty(&bench(blocks)).unwrap());
        }
        "render" => {
            if args.len() < 4 {
                eprintln!("usage: voxtrix-lab render <in.wav> <out.wav> [preset] [ab_dir]");
                std::process::exit(2);
            }
            let preset = preset_by_name(args.get(4).map(|s| s.as_str()).unwrap_or("Natural Presence"));
            match render_wav(Path::new(&args[2]), Path::new(&args[3]), &preset, 0xDEF1EA7) {
                Ok(report) => println!("{}", serde_json::to_string_pretty(&report).unwrap()),
                Err(error) => {
                    eprintln!("render failed: {error}");
                    std::process::exit(1);
                }
            }
            if let Some(dir) = args.get(5) {
                std::fs::create_dir_all(dir).ok();
                match render_ab(Path::new(&args[2]), Path::new(dir), &preset, 0xDEF1EA7) {
                    Ok(report) => println!("{}", serde_json::to_string_pretty(&report).unwrap()),
                    Err(error) => {
                        eprintln!("ab render failed: {error}");
                        std::process::exit(1);
                    }
                }
            }
        }
        "neural-render" => match neural_render(&args[2..]) {
            Ok(report) => println!("{report}"),
            Err(error) => {
                eprintln!("neural-render failed: {error}");
                std::process::exit(1);
            }
        },
        "dfbench" => {
            #[cfg(feature = "dfn")]
            match dfbench::dfbench(&args[2..]) {
                Ok(report) => println!("{report}"),
                Err(error) => {
                    eprintln!("dfbench failed: {error}");
                    std::process::exit(1);
                }
            }
            #[cfg(not(feature = "dfn"))]
            {
                eprintln!("dfbench requires: cargo run -p voxtrix-lab --release --features dfn -- dfbench ...");
                std::process::exit(2);
            }
        }
        other => {
            eprintln!("unknown command: {other}");
            std::process::exit(2);
        }
    }
}

// ---------------------------------------------------------------------------
// neural-render: drive the real Pump through the NeuralLink conversion path
// with realtime-paced synthetic ring buffers (no physical devices needed).
// ---------------------------------------------------------------------------

use arc_swap::ArcSwap;
use defreal_audio::engine::Pump;
use defreal_audio::telemetry::SharedTelemetry;
use ringbuf::traits::{Consumer, Producer, Split};
use ringbuf::HeapRb;
use std::path::PathBuf;
use std::sync::Arc;
use std::time::Duration;
use voxtrix_neural::{NeuralConfig, NeuralLink};

fn read_wav_mono(path: &Path) -> (Vec<f32>, u32) {
    let mut reader = hound::WavReader::open(path).expect("open input wav");
    let spec = reader.spec();
    let channels = spec.channels.max(1) as usize;
    let mut frames: Vec<Vec<f32>> = vec![Vec::new(); channels];
    match (spec.sample_format, spec.bits_per_sample) {
        (hound::SampleFormat::Float, _) => {
            for (i, s) in reader.samples::<f32>().enumerate() {
                frames[i % channels].push(s.unwrap_or(0.0));
            }
        }
        (_, 16) => {
            for (i, s) in reader.samples::<i16>().enumerate() {
                frames[i % channels].push(s.unwrap_or(0) as f32 / 32768.0);
            }
        }
        (_, 32) => {
            for (i, s) in reader.samples::<i32>().enumerate() {
                frames[i % channels].push(s.unwrap_or(0) as f32 / 2147483648.0);
            }
        }
        other => panic!("unsupported wav format {other:?}"),
    }
    let n = frames.iter().map(|c| c.len()).min().unwrap_or(0);
    let mono = (0..n)
        .map(|i| frames.iter().map(|c| c.get(i).copied().unwrap_or(0.0)).sum::<f32>() / channels as f32)
        .collect();
    (mono, spec.sample_rate)
}

fn write_wav_stereo(path: &Path, data: &[f32], sample_rate: u32) {
    if let Some(parent) = path.parent() {
        std::fs::create_dir_all(parent).ok();
    }
    let spec = hound::WavSpec {
        channels: 2,
        sample_rate,
        bits_per_sample: 32,
        sample_format: hound::SampleFormat::Float,
    };
    let mut writer = hound::WavWriter::create(path, spec).expect("create output wav");
    for s in data {
        writer.write_sample(*s).ok();
    }
    writer.finalize().ok();
}

fn parse_kv(args: &[String]) -> std::collections::HashMap<String, String> {
    let mut out = std::collections::HashMap::new();
    let mut i = 0;
    while i < args.len() {
        if args[i].starts_with("--") {
            let key = args[i].trim_start_matches('-').to_string();
            if i + 1 < args.len() && !args[i + 1].starts_with("--") {
                out.insert(key, args[i + 1].clone());
                i += 2;
            } else {
                out.insert(key, "true".into());
                i += 1;
            }
        } else {
            i += 1;
        }
    }
    out
}

#[derive(Serialize)]
struct NeuralRenderReport {
    status: String,
    frames: usize,
    output_frames: usize,
    wall_seconds: f32,
    neural_state: u32,
    converted_blocks: u64,
    input_drops: u64,
    output_drops: u64,
    output_underruns: u64,
    last_infer_ms: f32,
    output_rms_after_onset: f32,
    output_peak: f32,
    output_finite: bool,
    error: Option<String>,
}

fn neural_render(args: &[String]) -> Result<String, String> {
    let kv = parse_kv(args);
    let get = |key: &str| -> Result<String, String> {
        kv.get(key).cloned().ok_or_else(|| format!("missing --{key}"))
    };
    let input_path = PathBuf::from(get("input")?);
    let output_path = PathBuf::from(get("output")?);
    let (pcm, rate) = read_wav_mono(&input_path);
    if rate != INTERNAL_RATE {
        return Err(format!("input must be {INTERNAL_RATE} Hz, got {rate}"));
    }
    let mut cfg = NeuralConfig {
        python: PathBuf::from(get("python")?),
        worker: PathBuf::from(get("worker")?),
        core: PathBuf::from(get("core")?),
        model: PathBuf::from(get("model")?),
        pitch: kv.get("pitch").and_then(|s| s.parse().ok()).unwrap_or(0.0),
        ..NeuralConfig::default()
    };
    if let Some(ix) = kv.get("index") {
        cfg.index = Some(PathBuf::from(ix));
        cfg.index_rate = kv.get("index-rate").and_then(|s| s.parse().ok()).unwrap_or(0.5);
    }

    // Rig mirrors pipeline.rs: real Pump on synthetic ring buffers, 48k/48k.
    let (mut in_prod, in_cons) = HeapRb::<f32>::new(48000).split();
    let (out_prod, mut out_cons) = HeapRb::<f32>::new(48000).split();
    let telemetry = Arc::new(SharedTelemetry::new());
    let mut chain_params = ChainParams::default();
    chain_params.realism = 0.0; // bit-transparent acoustic chain: isolates neural path
    let params = Arc::new(ArcSwap::from_pointee(chain_params));
    let mut pump = Pump::new(in_cons, out_prod, rate, rate, 5.0, telemetry, params, 42)
        .map_err(|e| format!("pump: {e}"))?;

    let link = NeuralLink::start(cfg).map_err(|e| format!("neural link: {e}"))?;
    if !link.wait_ready(Duration::from_secs(900)) {
        let status = link.stats();
        return Err(format!("neural worker not ready: state {} {:?}", status.state, status.error));
    }
    pump.attach_neural(link);

    let wall_start = Instant::now();
    let chunk = 240usize; // 5 ms at 48 kHz
    let frames = pcm.len();
    let mut produced: Vec<f32> = Vec::with_capacity(frames * 2 + 48000);
    let total_iters = frames.div_ceil(chunk) + 400; // tail drain
    let mut fed = 0usize;
    for _ in 0..total_iters {
        let iter_start = Instant::now();
        if produced.len() >= frames * 2 && fed >= frames {
            break;
        }
        let end = (fed + chunk).min(frames);
        if fed < frames {
            for &s in &pcm[fed..end] {
                while in_prod.try_push(s).is_err() {
                    pump.tick();
                }
            }
            fed = end;
        } else {
            for _ in 0..chunk {
                while in_prod.try_push(0.0).is_err() {
                    pump.tick();
                }
            }
        }
        pump.tick();
        while let Some(s) = out_cons.try_pop() {
            produced.push(s);
        }
        // realtime pacing: one 5 ms chunk per 5 ms wall time
        let elapsed = iter_start.elapsed();
        if elapsed < Duration::from_millis(5) {
            std::thread::sleep(Duration::from_millis(5) - elapsed);
        }
    }
    while let Some(s) = out_cons.try_pop() {
        produced.push(s);
    }

    produced.resize(frames * 2, 0.0);
    write_wav_stereo(&output_path, &produced, rate);
    let status = pump.neural_status().ok_or("neural status missing")?;
    let onset = 6000.min(frames); // skip neural latency/pre-roll region
    let left: Vec<f32> = produced.chunks_exact(2).map(|f| f[0]).skip(onset).collect();
    let rms = (left.iter().map(|s| s * s).sum::<f32>() / left.len().max(1) as f32).sqrt();
    let peak = produced.iter().fold(0.0f32, |m, s| m.max(s.abs()));
    let report = NeuralRenderReport {
        status: if status.converted_blocks > 0 && rms > 0.0001 { "passed".into() } else { "failed".into() },
        frames,
        output_frames: frames,
        wall_seconds: wall_start.elapsed().as_secs_f32(),
        neural_state: status.state,
        converted_blocks: status.converted_blocks,
        input_drops: status.input_drops,
        output_drops: status.output_drops,
        output_underruns: status.output_underruns,
        last_infer_ms: status.last_infer_ms,
        output_rms_after_onset: rms,
        output_peak: peak,
        output_finite: produced.iter().all(|s| s.is_finite()),
        error: status.error,
    };
    serde_json::to_string_pretty(&report).map_err(|e| e.to_string())
}

