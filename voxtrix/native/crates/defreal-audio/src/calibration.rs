//! Explicit, temporary local calibration. Analysis and codec search run on
//! a worker. Only the selected acoustic reference enters the capture queue.

use crate::offline::{read_wav_mono, to_internal};
use crate::opuscope::{self, PreviewConfig};
use defreal_dsp::biquad::BiquadCoeffs;
use defreal_dsp::envelope::{from_db, to_db};
use defreal_dsp::sonitrix::{Mastering, MasteringParams, Profile, ProgramGuard};
use ringbuf::traits::{Consumer, Producer, Split};
use ringbuf::{HeapProd, HeapRb};
use serde::Serialize;
use std::io::Cursor;
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, AtomicUsize, Ordering::*};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

const RATE: usize = opuscope::RATE;
const CHECK_RATES: [u32; 4] = [32, 64, 96, 128];

#[derive(Default)]
pub struct Calibration {
    current: Mutex<Option<Arc<Job>>>,
}

struct Job {
    cancelled: AtomicBool,
    closed: AtomicBool,
    overrun: AtomicBool,
    frames: AtomicUsize,
    step: AtomicUsize,
    target: usize,
    preset: String,
    source: &'static str,
    outcome: Mutex<Option<Result<Outcome, String>>>,
}

pub struct Capture {
    output: HeapProd<[f32; 2]>,
    job: Arc<Job>,
    sent: usize,
}

impl Capture {
    /// False once the engine can release the queue.
    pub fn push(&mut self, stereo: &[f32]) -> bool {
        if self.job.cancelled.load(Relaxed) || self.job.closed.load(Relaxed) {
            return false;
        }
        for frame in stereo.chunks_exact(2).take(self.job.target - self.sent) {
            if self.output.try_push([frame[0], frame[1]]).is_err() {
                self.job.overrun.store(true, Release);
                return false;
            }
            self.sent += 1;
        }
        self.sent < self.job.target
    }
}

impl Drop for Capture {
    fn drop(&mut self) {
        self.job.closed.store(true, Release);
    }
}

#[derive(Clone, Serialize)]
pub struct CalibrationSnapshot {
    pub state: &'static str,
    pub captured_s: f32,
    pub target_s: f32,
    pub step: usize,
    pub preset: Option<String>,
    pub source: Option<&'static str>,
    pub error: Option<String>,
    pub result: Option<CalibrationResult>,
}

#[derive(Clone, Serialize)]
pub struct CalibrationResult {
    pub levels: Levels,
    pub recommendation: Option<MasteringParams>,
    pub minimal: MasteringParams,
    pub resilient: Option<MasteringParams>,
    pub scores: Vec<CandidateScore>,
    pub comparison_bitrate: u32,
    pub matching_lu: f32,
    pub matched_lufs: [Option<f32>; 4],
    pub preview_seconds: f32,
    pub codec: String,
    pub evaluation_seconds: f32,
}

#[derive(Clone, Serialize)]
pub struct CandidateScore {
    pub label: &'static str,
    pub by_bitrate: [f32; 4],
    pub dynamic_error_db: f32,
    pub render_us_per_5ms: f32,
}

#[derive(Clone, Serialize)]
pub struct Levels {
    pub integrated_lufs: Option<f32>,
    pub max_momentary_lufs: Option<f32>,
    pub max_short_term_lufs: Option<f32>,
    pub sample_peak_db: f32,
    pub true_peak_dbtp: f32,
    pub crest_db: f32,
    pub active_range_db: f32,
    pub noise_p10_db: f32,
    pub activity_pct: f32,
    pub clipped_samples: usize,
    pub band_db: [f32; 5],
    pub sibilance_p95_db: f32,
}

struct Outcome {
    report: CalibrationResult,
    samples: [Vec<f32>; 4],
}

impl Calibration {
    pub fn start_recording(
        &self,
        seconds: u32,
        preset: String,
        codec_cfg: PreviewConfig,
    ) -> Result<Capture, String> {
        let job = self.new_job(
            seconds.clamp(60, 120) as usize * RATE,
            preset,
            "live acoustic tap",
        )?;
        let (output, mut input) = HeapRb::new(RATE / 2).split();
        let worker_job = job.clone();
        let record = move || {
            let job = worker_job;
            let mut samples = Vec::with_capacity(job.target * 2);
            let started = Instant::now();
            while samples.len() < job.target * 2 {
                check_cancel(&job.cancelled)?;
                let closed = job.closed.load(Acquire);
                while let Some(pair) = input.try_pop() {
                    samples.extend(pair);
                }
                job.frames.store(samples.len() / 2, Relaxed);
                if job.overrun.load(Acquire) {
                    return Err("Capture queue overflowed. Try again with less system load.".into());
                }
                if samples.len() >= job.target * 2 {
                    break;
                }
                if closed {
                    return Err("Audio engine stopped before calibration finished.".into());
                }
                if started.elapsed() > Duration::from_secs((job.target / RATE + 20) as u64) {
                    return Err("Capture did not deliver enough audio in time.".into());
                }
                std::thread::sleep(Duration::from_millis(8));
            }
            evaluate(&samples, &job, codec_cfg)
        };
        self.spawn(job.clone(), record)?;
        Ok(Capture {
            output,
            job,
            sent: 0,
        })
    }

    pub fn import_wav(
        &self,
        path: PathBuf,
        preset: String,
        codec_cfg: PreviewConfig,
    ) -> Result<(), String> {
        let job = self.new_job(0, preset, "WAV downmix")?;
        let worker_job = job.clone();
        self.spawn(job, move || {
            let wav = hound::WavReader::open(&path).map_err(|e| e.to_string())?;
            let spec = wav.spec();
            if !(8000..=192000).contains(&spec.sample_rate)
                || !(1..=2).contains(&spec.channels)
                || wav.duration() > spec.sample_rate * 120
            {
                return Err("Use a mono or stereo WAV up to 120 seconds at 8–192 kHz.".into());
            }
            drop(wav);
            let (samples, rate) = read_wav_mono(&path).map_err(|e| e.to_string())?;
            check_cancel(&worker_job.cancelled)?;
            let mono = to_internal(&samples, rate).map_err(|e| e.to_string())?;
            let stereo: Vec<f32> = mono.into_iter().flat_map(|sample| [sample; 2]).collect();
            worker_job.frames.store(stereo.len() / 2, Relaxed);
            evaluate(&stereo, &worker_job, codec_cfg)
        })
    }

    fn new_job(
        &self,
        target: usize,
        preset: String,
        source: &'static str,
    ) -> Result<Arc<Job>, String> {
        let mut current = self.current.lock().unwrap();
        if let Some(job) = current.as_ref() {
            if !job.cancelled.load(Acquire) && job.outcome.lock().unwrap().is_none() {
                return Err("Calibration is already running.".into());
            }
        }
        let job = Arc::new(Job {
            target,
            preset,
            source,
            cancelled: AtomicBool::new(false),
            closed: AtomicBool::new(false),
            overrun: AtomicBool::new(false),
            frames: AtomicUsize::new(0),
            step: AtomicUsize::new(0),
            outcome: Mutex::new(None),
        });
        *current = Some(job.clone());
        Ok(job)
    }

    fn spawn(
        &self,
        job: Arc<Job>,
        run: impl FnOnce() -> Result<Outcome, String> + Send + 'static,
    ) -> Result<(), String> {
        let worker_job = job.clone();
        if let Err(err) = std::thread::Builder::new()
            .name("defreal-calibration".into())
            .spawn(move || {
                #[cfg(windows)]
                unsafe {
                    // Below normal priority so a busy audio thread retains its deadlines.
                    #[link(name = "kernel32")]
                    extern "system" {
                        fn GetCurrentThread() -> isize;
                        fn SetThreadPriority(thread: isize, priority: i32) -> i32;
                    }
                    SetThreadPriority(GetCurrentThread(), -1);
                }
                let result = run();
                if !worker_job.cancelled.load(Acquire) {
                    *worker_job.outcome.lock().unwrap() = Some(result);
                }
            })
        {
            let error = err.to_string();
            *job.outcome.lock().unwrap() = Some(Err(error.clone()));
            return Err(error);
        }
        Ok(())
    }

    pub fn cancel(&self, delete: bool) {
        let mut current = self.current.lock().unwrap();
        if let Some(job) = current.as_ref() {
            job.cancelled.store(true, Release);
            job.outcome.lock().unwrap().take();
        }
        if delete {
            *current = None;
        }
    }

    pub fn snapshot(&self) -> CalibrationSnapshot {
        let current = self.current.lock().unwrap();
        let Some(job) = current.as_ref() else {
            return CalibrationSnapshot {
                state: "idle",
                captured_s: 0.0,
                target_s: 0.0,
                step: 0,
                preset: None,
                source: None,
                error: None,
                result: None,
            };
        };
        let outcome = job.outcome.lock().unwrap();
        let step = job.step.load(Relaxed);
        let (state, error, result) = if job.cancelled.load(Acquire) {
            ("cancelled", None, None)
        } else {
            match outcome.as_ref() {
                Some(Ok(out)) => ("ready", None, Some(out.report.clone())),
                Some(Err(error)) => ("error", Some(error.clone()), None),
                None if step > 0 => ("evaluating", None, None),
                None if job.target > 0 => ("recording", None, None),
                None => ("importing", None, None),
            }
        };
        CalibrationSnapshot {
            state,
            captured_s: job.frames.load(Relaxed) as f32 / RATE as f32,
            target_s: job.target as f32 / RATE as f32,
            step,
            preset: Some(job.preset.clone()),
            source: Some(job.source),
            error,
            result,
        }
    }

    pub fn preview_wav(&self, index: usize) -> Result<Vec<u8>, String> {
        let current = self
            .current
            .lock()
            .unwrap()
            .clone()
            .ok_or("No calibration session")?;
        let stored = current.outcome.lock().unwrap();
        if current.cancelled.load(Acquire) {
            return Err("Calibration was cancelled".into());
        }
        let samples = match stored.as_ref() {
            Some(Ok(out)) => out.samples.get(index),
            _ => None,
        }
        .ok_or("Calibration preview unavailable")?;
        let mut wav = Cursor::new(Vec::new());
        let spec = hound::WavSpec {
            channels: 2,
            sample_rate: RATE as u32,
            bits_per_sample: 16,
            sample_format: hound::SampleFormat::Int,
        };
        let mut writer = hound::WavWriter::new(&mut wav, spec).map_err(|e| e.to_string())?;
        for &s in samples {
            writer
                .write_sample((s.clamp(-1.0, 1.0) * 32767.0) as i16)
                .map_err(|e| e.to_string())?;
        }
        writer.finalize().map_err(|e| e.to_string())?;
        Ok(wav.into_inner())
    }
}

fn check_cancel(cancel: &AtomicBool) -> Result<(), String> {
    if cancel.load(Acquire) {
        Err("Cancelled".into())
    } else {
        Ok(())
    }
}

fn evaluate(samples: &[f32], job: &Job, codec_cfg: PreviewConfig) -> Result<Outcome, String> {
    let started = Instant::now();
    job.step.store(1, Relaxed);
    if samples.len() < RATE * 4 {
        return Err("Calibration needs at least two seconds of representative speech.".into());
    }
    if samples.iter().any(|value| !value.is_finite()) {
        return Err("The calibration reference contains invalid PCM.".into());
    }
    let codec = opuscope::codec_version()?;
    let levels = measure(samples, &job.cancelled)?;
    if levels.integrated_lufs.is_none() || levels.activity_pct < 4.0 {
        return Err("Too little active audio for a reproducible calibration.".into());
    }
    let excerpt = select_excerpt(samples);
    let active_levels = analysis_frames(&excerpt);
    let mut levels_db: Vec<f32> = active_levels
        .iter()
        .map(|f| f.rms_db)
        .filter(|db| *db > -65.0)
        .collect();
    levels_db.sort_by(f32::total_cmp);
    let anchor = percentile(&levels_db, 0.8).clamp(-40.0, -7.0);

    let reference_peak = levels.true_peak_dbtp;
    let mut minimal = MasteringParams {
        enabled: true,
        ..MasteringParams::default()
    };
    minimal.input_db = (-3.0 - reference_peak).min(0.0).clamp(-9.0, 0.0);
    if levels.band_db[0] > levels.band_db[1] - 12.0 {
        minimal.eq[0].enabled = true;
    }
    let build = |profile| {
        let mut p = MasteringParams::for_profile(profile);
        p.enabled = true;
        p.input_db = minimal.input_db;
        p.eq[0] = minimal.eq[0];
        p.compressor.threshold_db = (anchor + minimal.input_db).clamp(-42.0, -7.0);
        p.deesser.enabled = levels.sibilance_p95_db > -19.0;
        p.deesser.sensitivity_db = (levels.sibilance_p95_db - 2.0).clamp(-18.0, -5.0);
        p
    };
    let balance = build(Profile::Balance);
    let resilient = build(Profile::Resilient);
    let mut alternate = balance;
    alternate.eq[4].enabled = levels.sibilance_p95_db > -11.0;
    alternate.eq[4].db = -1.0;
    alternate.compressor.threshold_db -= 3.0;
    let candidates = [
        ("Baseline", MasteringParams::default()),
        ("Preserve", minimal),
        ("Balance", balance),
        ("Balance with softer highs", alternate),
        ("Resilient", resilient),
    ];
    let mut scores = Vec::new();
    let evaluation_reference = if codec_cfg.mono {
        excerpt
            .chunks_exact(2)
            .flat_map(|f| [(f[0] + f[1]) * 0.5; 2])
            .collect::<Vec<_>>()
    } else {
        excerpt.clone()
    };
    let reference = analysis_frames(&evaluation_reference);
    for (i, (label, params)) in candidates.iter().enumerate() {
        job.step.store(i + 2, Relaxed);
        check_cancel(&job.cancelled)?;
        let start = Instant::now();
        let rendered = render(&excerpt, *params, &job.cancelled)?;
        let render_us_per_5ms =
            (start.elapsed().as_secs_f32() * 1_000_000.0) / (excerpt.len() as f32 / 480.0);
        let local = analysis_frames(&rendered);
        let dynamic_error_db = dynamic_error(&active_levels, &local);
        let mut by_bitrate = [0.0; 4];
        for (score, bitrate) in by_bitrate.iter_mut().zip(CHECK_RATES) {
            let cfg = PreviewConfig {
                bitrate,
                ..codec_cfg
            };
            let (decoded, _) = opuscope::roundtrip(&rendered, cfg, &job.cancelled)?;
            *score = error_score(&reference, &analysis_frames(&decoded)) + 0.35 * dynamic_error_db;
        }
        scores.push(CandidateScore {
            label,
            by_bitrate,
            dynamic_error_db,
            render_us_per_5ms,
        });
    }
    let mean = |v: &[f32; 4]| v.iter().sum::<f32>() / 4.0;
    let baseline = &scores[0].by_bitrate;
    let qualifies = |i: usize| {
        let s = &scores[i];
        mean(&s.by_bitrate) + 0.10 < mean(baseline)
            && s.by_bitrate
                .iter()
                .zip(baseline)
                .all(|(actual, base)| actual <= &(base + 0.2))
            && s.dynamic_error_db < 1.5
    };
    let choice = (1..candidates.len())
        .filter(|&i| qualifies(i))
        .min_by(|&a, &b| {
            (mean(&scores[a].by_bitrate) + a as f32 * 0.025)
                .total_cmp(&(mean(&scores[b].by_bitrate) + b as f32 * 0.025))
        });
    let suggestion = choice.map(|i| candidates[i].1);
    let comparison = suggestion.unwrap_or(minimal);
    let a = listening_excerpt(samples);
    let b = render(&a, comparison, &job.cancelled)?;
    let (c, _) = opuscope::roundtrip(&a, codec_cfg, &job.cancelled)?;
    let (d, _) = opuscope::roundtrip(&b, codec_cfg, &job.cancelled)?;
    let mut previews = [a, b, c, d];
    let (matching_lu, matched_lufs) = match_previews(&mut previews, &job.cancelled)?;
    Ok(Outcome {
        report: CalibrationResult {
            levels,
            recommendation: suggestion,
            minimal,
            resilient: qualifies(4).then_some(resilient),
            scores,
            comparison_bitrate: codec_cfg.bitrate,
            matching_lu,
            matched_lufs,
            preview_seconds: previews[0].len() as f32 / (RATE * 2) as f32,
            codec,
            evaluation_seconds: started.elapsed().as_secs_f32(),
        },
        samples: previews,
    })
}

fn select_excerpt(samples: &[f32]) -> Vec<f32> {
    let size = (RATE * 3 * 2).min(samples.len() / 4 * 2);
    let mut result = samples[..size].to_vec();
    let end = samples.len() - size;
    let center = (samples.len() / 2 - size / 2) & !1;
    result.extend_from_slice(&samples[center..center + size]);
    result.extend_from_slice(&samples[end..]);
    result
}

fn listening_excerpt(samples: &[f32]) -> Vec<f32> {
    let length = (RATE * 8 * 2).min(samples.len());
    let step = (RATE * 2).min(length);
    let blocks: Vec<_> = samples
        .chunks(step)
        .map(|pcm| pcm.iter().map(|x| x * x).sum::<f32>())
        .collect();
    let width = length.div_ceil(step);
    let start = blocks
        .windows(width)
        .enumerate()
        .max_by(|(_, a), (_, b)| a.iter().sum::<f32>().total_cmp(&b.iter().sum::<f32>()))
        .map_or(0, |(start, _)| (start * step).min(samples.len() - length));
    samples[start..start + length].to_vec()
}

fn render(
    samples: &[f32],
    params: MasteringParams,
    cancel: &AtomicBool,
) -> Result<Vec<f32>, String> {
    if !params.active() {
        return Ok(samples.to_vec());
    }
    let mut unit = Mastering::new(RATE as f32);
    let mut guard = ProgramGuard::new(RATE as f32);
    let ceiling = params.protection.then(|| from_db(params.ceiling_db));
    unit.configure(params);
    let mut rendered = samples.to_vec();
    for block in rendered.chunks_mut(480) {
        check_cancel(cancel)?;
        unit.process(block);
        if ceiling.is_some() {
            for pair in block.chunks_exact_mut(2) {
                pair.copy_from_slice(&guard.process([pair[0], pair[1]], ceiling));
            }
        }
    }
    Ok(rendered)
}

// 48 kHz K-weighting coefficients from BS.1770 Annex 1.
const K_SHELF: BiquadCoeffs = BiquadCoeffs {
    b0: 1.5351249,
    b1: -2.6916962,
    b2: 1.1983929,
    a1: -1.6906593,
    a2: 0.73248076,
};
const K_HIGH: BiquadCoeffs = BiquadCoeffs {
    b0: 1.0,
    b1: -2.0,
    b2: 1.0,
    a1: -1.9900475,
    a2: 0.99007225,
};

fn biquad(x: f64, state: &mut [f64; 2], c: BiquadCoeffs) -> f64 {
    let y = f64::from(c.b0) * x + state[0];
    state[0] = f64::from(c.b1) * x - f64::from(c.a1) * y + state[1];
    state[1] = f64::from(c.b2) * x - f64::from(c.a2) * y;
    y
}

fn loudness(samples: &[f32]) -> (Option<f32>, Option<f32>, Option<f32>) {
    let mut states = [[[0.0; 2]; 2]; 2];
    let energy: Vec<f64> = samples
        .chunks_exact(RATE / 5)
        .map(|pcm| {
            let mut energy = 0.0;
            for frame in pcm.chunks_exact(2) {
                for (x, state) in frame.iter().zip(&mut states) {
                    let y = biquad(f64::from(*x), &mut state[0], K_SHELF);
                    let y = biquad(y, &mut state[1], K_HIGH);
                    energy += y * y;
                }
            }
            energy / (RATE / 10) as f64
        })
        .collect();
    let lufs = |e: f64| (-0.691 + 10.0 * e.log10()) as f32;
    let windows = |width: usize| {
        energy
            .windows(width)
            .map(move |w| w.iter().sum::<f64>() / width as f64)
    };
    let absolute: Vec<f64> = windows(4).filter(|&e| lufs(e) >= -70.0).collect();
    let integrated = (!absolute.is_empty()).then(|| {
        let gate = (absolute.iter().sum::<f64>() / absolute.len() as f64) / 10.0;
        let (sum, n) = absolute
            .iter()
            .filter(|&&e| e >= gate)
            .fold((0.0, 0), |(s, n), e| (s + e, n + 1));
        lufs(sum / f64::from(n))
    });
    let max = |width| {
        windows(width)
            .max_by(f64::total_cmp)
            .filter(|&e| e > 0.0)
            .map(lufs)
    };
    (integrated, max(4), max(30))
}

// BS.1770-5 Annex 2 four-phase interpolation kernel, 48 kHz to 192 kHz.
const TRUE_PEAK: [[f32; 12]; 4] = [
    [
        0.0017089844,
        0.010986328,
        -0.01965332,
        0.033203125,
        -0.059448242,
        0.1373291,
        0.97216797,
        -0.10229492,
        0.047607422,
        -0.026611328,
        0.014892578,
        -0.008300781,
    ],
    [
        -0.029174805,
        0.029296875,
        -0.051757813,
        0.08911133,
        -0.1665039,
        0.4650879,
        0.77978516,
        -0.20031738,
        0.1015625,
        -0.05822754,
        0.033081055,
        -0.018920898,
    ],
    [
        -0.018920898,
        0.033081055,
        -0.05822754,
        0.1015625,
        -0.20031738,
        0.77978516,
        0.4650879,
        -0.1665039,
        0.08911133,
        -0.051757813,
        0.029296875,
        -0.029174805,
    ],
    [
        -0.008300781,
        0.014892578,
        -0.026611328,
        0.047607422,
        -0.10229492,
        0.97216797,
        0.1373291,
        -0.059448242,
        0.033203125,
        -0.01965332,
        0.010986328,
        0.0017089844,
    ],
];

fn true_peak(samples: &[f32], cancel: &AtomicBool) -> Result<f32, String> {
    let mut history = [[0.0; 2]; 12];
    let mut peak = 0.0_f32;
    for (i, frame) in samples
        .chunks_exact(2)
        .chain(std::iter::repeat_n([0.0, 0.0].as_slice(), 12))
        .enumerate()
    {
        if i % 4800 == 0 {
            check_cancel(cancel)?;
        }
        history.rotate_left(1);
        history[11] = [frame[0], frame[1]];
        peak = peak.max(frame[0].abs()).max(frame[1].abs());
        for coeff in TRUE_PEAK {
            let value = coeff
                .into_iter()
                .zip(history)
                .fold([0.0, 0.0], |[l, r], (tap, x)| {
                    [l + tap * x[0], r + tap * x[1]]
                });
            peak = peak.max(value[0].abs()).max(value[1].abs());
        }
    }
    Ok(peak)
}

#[derive(Clone, Copy)]
struct FrameAnalysis {
    rms_db: f32,
    bands_db: [f32; 5],
}

fn analysis_frames(samples: &[f32]) -> Vec<FrameAnalysis> {
    use defreal_dsp::biquad::{Biquad, BiquadKind};
    let mut bands = [
        (0.0, 100.0),
        (100.0, 350.0),
        (350.0, 1900.0),
        (1900.0, 4500.0),
        (4500.0, 0.0),
    ]
    .map(|(low, high)| {
        let hp = (low > 0.0).then(|| {
            Biquad::new(
                BiquadKind::HighPass {
                    freq: low,
                    q: 0.707,
                },
                RATE as f32,
            )
        });
        let lp = (high > 0.0).then(|| {
            Biquad::new(
                BiquadKind::LowPass {
                    freq: high,
                    q: 0.707,
                },
                RATE as f32,
            )
        });
        [[hp, lp]; 2]
    });
    samples
        .chunks_exact(opuscope::FRAME * 2)
        .map(|pcm| {
            let mut energy = [0.0f64; 5];
            let mut full = 0.0f64;
            for pair in pcm.chunks_exact(2) {
                for (ch, &x) in pair.iter().enumerate() {
                    full += f64::from(x) * f64::from(x);
                    for (band, filters) in energy.iter_mut().zip(&mut bands) {
                        let y = filters[ch]
                            .iter_mut()
                            .flatten()
                            .fold(x, |v, f| f.process(v));
                        *band += f64::from(y) * f64::from(y);
                    }
                }
            }
            let db = |energy: f64| to_db((energy / pcm.len() as f64).sqrt() as f32).max(-100.0);
            FrameAnalysis {
                rms_db: db(full),
                bands_db: energy.map(db),
            }
        })
        .collect()
}

fn percentile(sorted: &[f32], q: f32) -> f32 {
    sorted
        .get(((sorted.len().saturating_sub(1)) as f32 * q).round() as usize)
        .copied()
        .unwrap_or(-100.0)
}

fn measure(samples: &[f32], cancel: &AtomicBool) -> Result<Levels, String> {
    let (integrated, momentary, short) = loudness(samples);
    let peak = to_db(samples.iter().map(|s| s.abs()).fold(0.0, f32::max));
    let true_peak = to_db(true_peak(samples, cancel)?);
    let frames = analysis_frames(samples);
    let mut rms = frames.iter().map(|f| f.rms_db).collect::<Vec<_>>();
    rms.sort_by(f32::total_cmp);
    let floor = percentile(&rms, 0.1);
    let active_gate = (percentile(&rms, 0.95) - 30.0).max(-65.0);
    let active = rms.partition_point(|&v| v < active_gate);
    let active = &rms[active..];
    let mut ess: Vec<f32> = frames
        .iter()
        .filter(|f| f.rms_db >= active_gate)
        .map(|f| f.bands_db[4] - f.rms_db)
        .collect();
    ess.sort_by(f32::total_cmp);
    let total = samples
        .iter()
        .map(|x| f64::from(*x) * f64::from(*x))
        .sum::<f64>();
    Ok(Levels {
        integrated_lufs: integrated,
        max_momentary_lufs: momentary,
        max_short_term_lufs: short,
        sample_peak_db: peak,
        true_peak_dbtp: true_peak,
        crest_db: peak - to_db((total / samples.len() as f64).sqrt() as f32),
        active_range_db: percentile(active, 0.95) - percentile(active, 0.1),
        noise_p10_db: floor,
        activity_pct: 100.0 * active.len() as f32 / rms.len().max(1) as f32,
        clipped_samples: samples.iter().filter(|s| s.abs() >= 1.0).count(),
        band_db: std::array::from_fn(|i| {
            let energy: f64 = frames
                .iter()
                .map(|f| 10.0_f64.powf(f64::from(f.bands_db[i]) / 10.0))
                .sum();
            10.0 * (energy as f32 / frames.len().max(1) as f32)
                .max(1e-10)
                .log10()
        }),
        sibilance_p95_db: percentile(&ess, 0.95),
    })
}

fn dynamic_error(a: &[FrameAnalysis], b: &[FrameAnalysis]) -> f32 {
    let diffs: Vec<_> = a
        .iter()
        .zip(b)
        .filter(|(x, _)| x.rms_db > -65.0)
        .map(|(x, y)| x.rms_db - y.rms_db)
        .collect();
    let count = diffs.len().max(1) as f32;
    let mean = diffs.iter().sum::<f32>() / count;
    diffs.iter().map(|&x| (x - mean).abs()).sum::<f32>() / count
}

fn error_score(a: &[FrameAnalysis], b: &[FrameAnalysis]) -> f32 {
    let active = a.iter().zip(b).filter(|(base, _)| base.rms_db > -65.0);
    let (gain, n) = active.clone().fold((0.0, 0), |(sum, n), (a, b)| {
        (sum + a.rms_db - b.rms_db, n + 1)
    });
    let gain = gain / n.max(1) as f32;
    let (total, weight) = active
        .flat_map(|(a, b)| {
            a.bands_db.into_iter().zip(b.bands_db).map(move |(x, y)| {
                let w = if x > a.rms_db - 24.0 { 1.0 } else { 0.15 };
                ((x - y - gain).abs().min(25.0) * w, w)
            })
        })
        .fold((0.0, 0.0f32), |(sum, weight), (err, w)| {
            (sum + err, weight + w)
        });
    total / weight.max(1.0)
}

fn match_previews(
    audio: &mut [Vec<f32>; 4],
    cancel: &AtomicBool,
) -> Result<(f32, [Option<f32>; 4]), String> {
    let mut available = [0.0; 4];
    let input_loudness = audio.each_ref().map(|samples| loudness(samples).0);
    for i in 0..4 {
        let Some(lufs) = input_loudness[i] else {
            return Ok((0.0, input_loudness));
        };
        let peak = to_db(true_peak(&audio[i], cancel)?);
        available[i] = lufs + (-1.0 - peak).min(0.0);
    }
    let target = available.into_iter().fold(f32::INFINITY, f32::min) - 0.05;
    for (clip, lufs) in audio.iter_mut().zip(input_loudness) {
        let gain = from_db(target - lufs.unwrap_or(target));
        for sample in clip {
            *sample *= gain;
        }
    }
    let matched = audio.each_ref().map(|samples| loudness(samples).0);
    let hi = matched
        .into_iter()
        .flatten()
        .fold(f32::NEG_INFINITY, f32::max);
    let lo = matched.into_iter().flatten().fold(f32::INFINITY, f32::min);
    Ok((
        if hi.is_finite() && lo.is_finite() {
            hi - lo
        } else {
            0.0
        },
        matched,
    ))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn phase_shifted_tone_has_intersample_peak_and_known_loudness() {
        let cancel = AtomicBool::new(false);
        let stimulus = (0..RATE)
            .flat_map(|i| {
                let x = ((i % 4) as f32 * std::f32::consts::FRAC_PI_2
                    + std::f32::consts::FRAC_PI_4)
                    .sin()
                    * 0.9;
                [x, x]
            })
            .collect::<Vec<_>>();
        let stats = measure(&stimulus, &cancel).unwrap();
        assert!(stats.true_peak_dbtp > stats.sample_peak_db + 2.0);
        let tone = (0..RATE)
            .flat_map(|i| {
                let x = (std::f32::consts::TAU * 1000.0 * i as f32 / RATE as f32).sin() * 0.1;
                [x, x]
            })
            .collect::<Vec<_>>();
        assert!((loudness(&tone).0.unwrap() + 20.0).abs() < 0.2);
    }

    #[test]
    #[cfg(all(windows, target_arch = "x86_64"))]
    fn real_codec_calibration_produces_repeatable_matched_comparisons() {
        let n = RATE * 3;
        let pcm: Vec<f32> = (0..n)
            .flat_map(|i| {
                let t = i as f32 / RATE as f32;
                let phrase = [0.02, 0.25, 0.12][i / RATE];
                let x = (t * 235.0 * std::f32::consts::TAU).sin() * phrase
                    + (t * 6000.0 * std::f32::consts::TAU).sin() * phrase * 0.1;
                [x, x]
            })
            .collect();
        let service = Calibration::default();
        let job = service
            .new_job(0, "Synthetic reference".into(), "test")
            .unwrap();
        let config = PreviewConfig {
            mono: true,
            ..Default::default()
        };
        let a = evaluate(&pcm, &job, config).unwrap();
        let b = evaluate(&pcm, &job, config).unwrap();
        assert_eq!(a.report.recommendation, b.report.recommendation);
        assert_eq!(a.samples, b.samples);
        assert_ne!(a.samples[0], a.samples[2]);
        assert!(a.report.matching_lu < 0.5, "{}", a.report.matching_lu);
        assert_eq!(a.report.scores.len(), 5);
        println!(
            "Synthetic score {:?}, comparison spread {:.3} LU",
            a.report
                .scores
                .iter()
                .map(|s| (s.label, s.by_bitrate))
                .collect::<Vec<_>>(),
            a.report.matching_lu
        );
    }
}
