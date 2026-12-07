//! Send synthetic markers through two explicitly selected, idle virtual cables.
//! No microphone, recordings, physical playback, or voice client is required.

use cpal::traits::{DeviceTrait, StreamTrait};
use cpal::{FromSample, Sample, SampleFormat, SizedSample, Stream, StreamConfig, StreamInstant};
use defreal_audio::device::{find_input, find_output};
use defreal_audio::opuscope::{MonitorTap, PreviewConfig};
use defreal_audio::{AudioEngine, EngineConfig};
use defreal_dsp::sonitrix::{MasteringParams, Profile};
use defreal_dsp::ChainParams;
use std::error::Error;
use std::sync::atomic::{AtomicU64, Ordering::Relaxed};
use std::sync::Arc;
use std::time::{Duration, Instant};

const PERIOD: Duration = Duration::from_millis(500);

fn main() -> Result<(), Box<dyn Error>> {
    let args: Vec<String> = std::env::args().skip(1).collect();
    if !(4..=5).contains(&args.len()) {
        return Err("Pass source playback, source capture, destination playback, destination capture, and optional seconds per pass.".into());
    }
    let [source_out, source_in, dest_out, dest_in] = &args[..4] else {
        unreachable!()
    };
    if source_out == dest_out
        || source_in == dest_in
        || args[..4].iter().any(|name| !name.contains("CABLE"))
    {
        return Err("Use distinct, explicitly named virtual cable pairs.".into());
    }
    let seconds = args
        .get(4)
        .map_or(Ok(15u64), |seconds| seconds.parse::<u64>())?
        .clamp(5, 4 * 60 * 60);
    run(
        "Baseline", source_out, source_in, dest_out, dest_in, seconds, false,
    )?;
    run(
        "Balance + OPUSCOPE changes",
        source_out,
        source_in,
        dest_out,
        dest_in,
        seconds,
        true,
    )?;
    Ok(())
}

fn run(
    label: &str,
    source_out: &str,
    source_in: &str,
    dest_out: &str,
    dest_in: &str,
    seconds: u64,
    enabled: bool,
) -> Result<(), Box<dyn Error>> {
    let tx = find_output(Some(source_out))?;
    let rx = find_input(Some(dest_in))?;
    let tx_supported = tx.default_output_config()?;
    let rx_supported = rx.default_input_config()?;
    let input_cfg = EngineConfig {
        input_device: Some(source_in.into()),
        output_device: Some(dest_out.into()),
        ..EngineConfig::default()
    };
    let count = ((seconds - 2) * 2) as usize;
    let sent: Arc<[AtomicU64]> = (0..count)
        .map(|_| AtomicU64::new(0))
        .collect::<Vec<_>>()
        .into();
    let received: Arc<[AtomicU64]> = (0..count + 8)
        .map(|_| AtomicU64::new(0))
        .collect::<Vec<_>>()
        .into();
    let io_errors = Arc::new(AtomicU64::new(0));
    let mut engine = AudioEngine::new();
    let mut params = MasteringParams::for_profile(Profile::Balance);
    params.enabled = enabled;
    engine.set_params(ChainParams {
        realism: 0.0,
        sonitrix: params,
        ..Default::default()
    });
    engine.set_preview(PreviewConfig {
        enabled,
        ..Default::default()
    });
    engine.start(input_cfg)?;
    let origin = Instant::now();
    let receiver = match rx_supported.sample_format() {
        SampleFormat::F32 => receive::<f32>(
            &rx,
            &rx_supported.into(),
            received.clone(),
            io_errors.clone(),
            origin,
        )?,
        SampleFormat::I16 => receive::<i16>(
            &rx,
            &rx_supported.into(),
            received.clone(),
            io_errors.clone(),
            origin,
        )?,
        SampleFormat::U16 => receive::<u16>(
            &rx,
            &rx_supported.into(),
            received.clone(),
            io_errors.clone(),
            origin,
        )?,
        other => return Err(format!("Unsupported input format {other}").into()),
    };
    let feeder = match tx_supported.sample_format() {
        SampleFormat::F32 => feed::<f32>(
            &tx,
            &tx_supported.into(),
            sent.clone(),
            io_errors.clone(),
            origin,
        )?,
        SampleFormat::I16 => feed::<i16>(
            &tx,
            &tx_supported.into(),
            sent.clone(),
            io_errors.clone(),
            origin,
        )?,
        SampleFormat::U16 => feed::<u16>(
            &tx,
            &tx_supported.into(),
            sent.clone(),
            io_errors.clone(),
            origin,
        )?,
        other => return Err(format!("Unsupported output format {other}").into()),
    };
    receiver.play()?;
    feeder.play()?;
    let started = Instant::now();
    let mut settled = None;
    let telemetry = engine.telemetry();
    let mut next_opus = 2;
    while started.elapsed() < Duration::from_secs(seconds) && engine.is_running() {
        std::thread::sleep(Duration::from_millis(100));
        let seconds = started.elapsed().as_secs();
        if seconds >= 1 && settled.is_none() {
            settled = Some(telemetry.snapshot(None));
        }
        if enabled && seconds >= next_opus {
            let bitrate = [32, 64, 96, 128][(next_opus / 2) as usize % 4];
            engine.set_preview(PreviewConfig {
                enabled: true,
                bitrate,
                mono: next_opus % 4 == 0,
                spectrum: true,
                tap: MonitorTap::Mastered,
                encode_baseline: next_opus % 4 == 0,
            });
            next_opus += 2;
        }
    }
    let snapshot = telemetry.snapshot(engine.last_error());
    drop(feeder);
    drop(receiver);
    engine.stop();
    let elapsed = started.elapsed().as_secs_f32();
    let sent: Vec<u64> = sent
        .iter()
        .map(|x| x.load(Relaxed))
        .filter(|&x| x != 0)
        .collect();
    let got: Vec<u64> = received
        .iter()
        .map(|x| x.load(Relaxed))
        .filter(|&x| x != 0)
        .collect();
    let mut latencies = sent
        .iter()
        .filter_map(|&s| {
            let first = got.partition_point(|&r| r < s);
            let delay = *got.get(first)? - s;
            (delay < 400_000_000).then_some(delay as f64 / 1e6)
        })
        .collect::<Vec<_>>();
    latencies.sort_by(f64::total_cmp);
    if latencies.is_empty() {
        return Err(format!(
            "{label}: no matched markers, {} sent, {} received",
            sent.len(),
            got.len()
        )
        .into());
    }
    let q = |p: usize| latencies[(p * latencies.len()).div_ceil(100) - 1];
    let warm = settled.as_ref().map_or(0, |s| s.output_underflows);
    println!("{label}: {elapsed:.2} s, {} / {} markers, {} received, latencies ms p50={:.2}, p95={:.2}, max={:.2}",
        latencies.len(), sent.len(), got.len(), q(50), q(95), q(100));
    println!("  {:?}, capture overflow {}, main underflows after warmup {}, staging drops {}, I/O errors {}, Opus {:?}, Opus drops {} / {}, Pump p99 {} µs",
        snapshot.state, snapshot.input_overflows, snapshot.output_underflows.saturating_sub(warm),
        snapshot.signaltruth.main_staging_drops, io_errors.load(Relaxed), snapshot.opuscope.status,
        snapshot.opuscope.input_drops, snapshot.opuscope.output_drops,
        snapshot.signaltruth.timings[defreal_audio::signaltruth::TOTAL].p99_us);
    if let Some(error) = snapshot.error {
        return Err(error.into());
    }
    Ok(())
}

fn time_ns(origin: Instant, stamp: StreamInstant, callback: StreamInstant) -> u64 {
    let now = origin.elapsed().as_nanos() as u64;
    if let Some(after) = stamp.duration_since(&callback) {
        now.saturating_add(after.as_nanos() as u64)
    } else {
        let before = callback.duration_since(&stamp).unwrap_or_default();
        now.saturating_sub(before.as_nanos() as u64)
    }
}

fn feed<T: SizedSample + FromSample<f32>>(
    device: &cpal::Device,
    cfg: &StreamConfig,
    sent: Arc<[AtomicU64]>,
    errors: Arc<AtomicU64>,
    origin: Instant,
) -> Result<Stream, cpal::BuildStreamError> {
    let channels = cfg.channels as usize;
    let rate = u64::from(cfg.sample_rate.0);
    let period = rate * PERIOD.as_millis() as u64 / 1000;
    let mut sample_index = 0u64;
    let mut last = None;
    let pulse: Vec<f32> = (0..rate / 70)
        .map(|n| {
            let phase = n as f32 / rate as f32;
            let window = (std::f32::consts::PI * phase * 70.0).sin().powi(2);
            0.28 * window * (std::f32::consts::TAU * 1943.0 * phase).sin()
        })
        .collect();
    device.build_output_stream(
        cfg,
        move |data: &mut [T], info| {
            let stamp = info.timestamp();
            let timestamp = time_ns(origin, stamp.playback, stamp.callback);
            for (i, frame) in data.chunks_exact_mut(channels).enumerate() {
                let n = sample_index.saturating_sub(rate);
                let marker = (n / period) as usize;
                let s = if sample_index >= rate && marker < sent.len() {
                    pulse.get((n % period) as usize).copied().unwrap_or(0.0)
                } else {
                    0.0
                };
                if s.abs() >= 0.04 && last != Some(marker) {
                    last = Some(marker);
                    sent[marker].store(timestamp + i as u64 * 1_000_000_000 / rate, Relaxed);
                }
                frame.fill(T::from_sample(s));
                sample_index += 1;
            }
        },
        move |_| {
            errors.fetch_add(1, Relaxed);
        },
        None,
    )
}

fn receive<T: SizedSample>(
    device: &cpal::Device,
    cfg: &StreamConfig,
    received: Arc<[AtomicU64]>,
    errors: Arc<AtomicU64>,
    origin: Instant,
) -> Result<Stream, cpal::BuildStreamError>
where
    f32: FromSample<T>,
{
    let channels = cfg.channels as usize;
    let rate = u64::from(cfg.sample_rate.0);
    let mut sample_index = 0;
    let mut next_allowed = 0;
    let mut n = 0;
    device.build_input_stream(
        cfg,
        move |data: &[T], info| {
            let stamp = info.timestamp();
            let timestamp = time_ns(origin, stamp.capture, stamp.callback);
            for (i, frame) in data.chunks_exact(channels).enumerate() {
                if n < received.len()
                    && sample_index >= next_allowed
                    && f32::from_sample(frame[0]).abs() >= 0.04
                {
                    received[n].store(timestamp + i as u64 * 1_000_000_000 / rate, Relaxed);
                    next_allowed = sample_index + rate / 4;
                    n += 1;
                }
                sample_index += 1;
            }
        },
        move |_| {
            errors.fetch_add(1, Relaxed);
        },
        None,
    )
}
