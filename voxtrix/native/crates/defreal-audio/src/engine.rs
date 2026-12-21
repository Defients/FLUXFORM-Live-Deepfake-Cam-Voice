//! The real-time duplex engine.
//!
//! Threading model:
//!   - CPAL input callback:  convert to f32 mono -> push input ring buffer
//!                           (no alloc, no locks, bounded drop on overflow)
//!   - Processing thread:    drain input rb -> resample to 48k -> DspChain
//!                           -> resample per branch -> output rb(s)
//!                           (all DSP + alloc happens here, NOT in a callback)
//!   - CPAL output callback: pop interleaved f32 -> device buffer
//!                           (zero-fill + counter on underflow)
//!
//! ONE processed signal, TWO output branches. The monitor branch gets its own
//! staging buffer, resampler, drift control and lifecycle — it can never starve
//! or block the main output. Monitor streams are opened on a worker thread so
//! a slow/failed device open never stalls the live pump.
//!
//! Param changes go through an ArcSwap snapshot; event commands through an
//! mpsc channel consumed by the processing thread. Commands are NEVER dropped:
//! recv_timeout results are dispatched like any other.

use crate::device;
use crate::opuscope::{MonitorTap, Preview, PreviewConfig};
use crate::resample::{InputResampler, OutputResampler};
use crate::signaltruth as truth;
use crate::tap_capture::{Tap, TapWriter};
use crate::telemetry::{BufferStats, EngineState, MonitorState, SharedTelemetry};
use arc_swap::ArcSwap;
use cpal::traits::{DeviceTrait, StreamTrait};
use cpal::{SampleFormat, StreamConfig};
use defreal_dsp::motion::{MotionState, PositionState};
use defreal_dsp::smooth::SmoothedParam;
use defreal_dsp::sonitrix::{Mastering, ProgramGuard};
use defreal_dsp::{ChainParams, DspChain};
use voxtrix_neural::{NeuralConfig, NeuralLink};
use ringbuf::traits::{Consumer, Observer, Producer, Split};
use ringbuf::HeapRb;
use std::sync::atomic::{AtomicBool, Ordering};
use std::sync::mpsc::{channel, sync_channel, Receiver, Sender, SyncSender, TrySendError};
use std::sync::{Arc, Mutex};
use std::thread::JoinHandle;
use std::time::{Duration, Instant};
use thiserror::Error;

pub const INTERNAL_RATE: u32 = 48000;

#[derive(Clone, Debug)]
pub struct EngineConfig {
    /// None = system default
    pub input_device: Option<String>,
    pub output_device: Option<String>,
    /// processing block size at internal rate, ms
    pub block_ms: f32,
    /// output pre-buffer (covers scheduling jitter), ms
    pub prebuffer_ms: f32,
    /// Optional neural voice conversion. When set, converted audio feeds the
    /// acoustic chain and failure produces silence — never raw passthrough.
    pub neural: Option<NeuralConfig>,
}

impl Default for EngineConfig {
    fn default() -> Self {
        Self {
            input_device: None,
            output_device: None,
            block_ms: 5.0,
            prebuffer_ms: 12.0,
            neural: None,
        }
    }
}

/// Direct-monitor (second output) configuration. Device identity is the
/// disambiguated `DeviceInfo::id` ("name" or "name#n").
#[derive(Clone, Debug, Default)]
pub struct MonitorConfig {
    pub enabled: bool,
    pub device: Option<String>,
    pub gain_db: f32,
    pub muted: bool,
}

#[derive(Debug, Error)]
pub enum EngineError {
    #[error("{0}")]
    Device(#[from] device::DeviceError),
    #[error("stream build failed: {0}")]
    Stream(String),
    #[error("resampler failed: {0}")]
    Resample(#[from] crate::resample::ResampleError),
    #[error("engine already running")]
    AlreadyRunning,
    #[error("engine thread died: {0}")]
    ThreadDied(String),
    #[error("audio command queue is full")]
    Busy,
}

pub enum EngineCommand {
    CaptureCalibration(crate::calibration::Capture),
    ExportTap(TapWriter),
    TriggerMotion(MotionState),
    SetManualPosition(PositionState),
    /// Timed manual move (acoustic actions / snapshot recall).
    SetManualPositionTimed(PositionState, f32),
    /// Timed move, hold, then auto-release to automation (engine-side sequencing).
    MoveThenRelease(PositionState, f32, f32, f32),
    ReleaseManual,
    /// Timed automation resume (TOUCH mode).
    ReleaseManualTimed(f32),
    /// Latch at the current position.
    FreezeMotion,
    ResetChain,
    Reseed(u64),
    ResetCounters,
    /// Reconfigure the monitor branch (device/gain/mute/enable).
    SetMonitor(MonitorConfig),
    /// Arm/disarm the sync-test click train: a sharp 2 kHz burst every second,
    /// injected into the main output upstream of the alignment delay so the
    /// user delay slider genuinely shifts it against the video reference.
    SyncClick(bool),
    /// DefDog: full config replace.
    DogSet(defreal_dsp::DogConfig),
    /// ROOMLOGIC scene config (enabled/door/room-b profile)
    SceneSet(defreal_dsp::SceneConfig),
    EmitterAdd(defreal_dsp::EmitterCfg),
    EmitterRemove(u32),
    EmitterUpdate(u32, defreal_dsp::EmitterCfg),
    /// DefDog: Come/Settle/Stay.
    DogCmd(defreal_dsp::DogCommand),
    /// DefDog: deliberate non-bark preview.
    DogPreview,
    /// VOXTRIX: live neural voice retune (pitch/formant/index/rms/threshold).
    SetVoice(voxtrix_neural::VoiceParams),
}

pub struct AudioEngine {
    telemetry: Arc<SharedTelemetry>,
    params: Arc<ArcSwap<ChainParams>>,
    preview: Arc<ArcSwap<PreviewConfig>>,
    cmd_tx: Option<SyncSender<EngineCommand>>,
    stop_flag: Arc<AtomicBool>,
    join: Option<JoinHandle<()>>,
    last_error: Arc<Mutex<Option<String>>>,
    config: EngineConfig,
}

impl Default for AudioEngine {
    fn default() -> Self {
        Self::new()
    }
}

impl AudioEngine {
    pub fn new() -> Self {
        Self {
            telemetry: Arc::new(SharedTelemetry::new()),
            params: Arc::new(ArcSwap::from_pointee(ChainParams::default())),
            preview: Arc::new(ArcSwap::from_pointee(PreviewConfig::default())),
            cmd_tx: None,
            stop_flag: Arc::new(AtomicBool::new(false)),
            join: None,
            last_error: Arc::new(Mutex::new(None)),
            config: EngineConfig::default(),
        }
    }

    pub fn telemetry(&self) -> Arc<SharedTelemetry> {
        self.telemetry.clone()
    }

    pub fn params_handle(&self) -> Arc<ArcSwap<ChainParams>> {
        self.params.clone()
    }

    /// Update DSP params (cheap; the processing thread picks it up next block).
    pub fn set_params(&self, p: ChainParams) {
        self.params.store(Arc::new(p));
    }

    pub fn set_preview(&self, config: PreviewConfig) {
        self.preview.store(Arc::new(config.validated()));
    }

    pub fn preview(&self) -> PreviewConfig {
        **self.preview.load()
    }

    pub fn send(&self, cmd: EngineCommand) -> Result<(), EngineError> {
        match &self.cmd_tx {
            Some(tx) => tx.try_send(cmd).map_err(|e| match e {
                TrySendError::Full(_) => {
                    self.telemetry
                        .truth
                        .command_drops
                        .fetch_add(1, Ordering::Relaxed);
                    EngineError::Busy
                }
                TrySendError::Disconnected(_) => {
                    EngineError::ThreadDied("cmd channel closed".into())
                }
            }),
            None => Err(EngineError::ThreadDied("not running".into())),
        }
    }

    /// Try to send; silently drops when not running (UI safety).
    pub fn try_send(&self, cmd: EngineCommand) {
        let _ = self.send(cmd);
    }

    pub fn is_running(&self) -> bool {
        self.telemetry.state() == EngineState::Running
    }

    pub fn last_error(&self) -> Option<String> {
        self.last_error.lock().ok().and_then(|e| e.clone())
    }

    pub fn config(&self) -> &EngineConfig {
        &self.config
    }

    /// Start the engine. Blocks until streams AND the processing pump are
    /// fully up (bounded ~5s), so the caller knows the real outcome.
    pub fn start(&mut self, config: EngineConfig) -> Result<(), EngineError> {
        self.start_with_neural_link(config, None)
    }

    /// Anticipatory prewarm adoption: a caller-owned link whose worker load
    /// already paid its cost before session start. The link moves into the
    /// pump exactly as a freshly started link would and takes precedence over
    /// `config.neural`; when absent the behavior is identical to `start`.
    pub fn start_with_neural_link(&mut self, config: EngineConfig, prewarmed_link: Option<NeuralLink>) -> Result<(), EngineError> {
        if self.is_running() {
            return Err(EngineError::AlreadyRunning);
        }
        self.config = config.clone();
        self.stop_flag = Arc::new(AtomicBool::new(false));
        if let Ok(mut e) = self.last_error.lock() {
            *e = None;
        }
        self.telemetry.reset_counters();
        self.telemetry.error_code.store(0, Ordering::Relaxed);
        self.telemetry.set_state(EngineState::Starting);

        let (cmd_tx, cmd_rx) = sync_channel::<EngineCommand>(128);
        let (ready_tx, ready_rx) = channel::<Result<String, EngineError>>();
        let telemetry = self.telemetry.clone();
        let params = self.params.clone();
        let preview = self.preview.clone();
        let preview_worker = Preview::spawn(telemetry.clone());
        let stop = self.stop_flag.clone();
        let last_error = self.last_error.clone();

        self.join = Some(
            std::thread::Builder::new()
                .name("defreal-engine".into())
                .spawn(move || {
                    engine_thread(
                        config,
                        prewarmed_link,
                        cmd_rx,
                        ready_tx,
                        telemetry,
                        params,
                        preview,
                        preview_worker,
                        stop,
                        last_error,
                    );
                })
                .map_err(|e| EngineError::ThreadDied(e.to_string()))?,
        );
        self.cmd_tx = Some(cmd_tx);

        match ready_rx.recv_timeout(Duration::from_secs(5)) {
            Ok(Ok(_msg)) => Ok(()),
            Ok(Err(e)) => {
                self.stop();
                Err(e)
            }
            Err(_) => {
                self.stop();
                Err(EngineError::Stream("timed out starting streams".into()))
            }
        }
    }

    /// Stop processing and release devices. Waits for thread exit, bounded:
    /// if a device open is wedged inside the backend (seen on some WASAPI
    /// devices), we abandon the thread rather than hang the UI forever.
    pub fn stop(&mut self) {
        self.telemetry.set_state(EngineState::Stopping);
        self.stop_flag.store(true, Ordering::SeqCst);
        self.cmd_tx.take(); // wake a receiver waiting for a command
        if let Some(j) = self.join.take() {
            if j.is_finished() {
                let _ = j.join();
            } else {
                // bounded join
                let t0 = Instant::now();
                while !j.is_finished() && t0.elapsed() < Duration::from_secs(2) {
                    std::thread::sleep(Duration::from_millis(10));
                }
                if j.is_finished() {
                    let _ = j.join();
                } else {
                    // A backend stalled during open is detached. Give future
                    // sessions independent counters and failure state.
                    self.telemetry = Arc::new(SharedTelemetry::new());
                    self.last_error = Arc::new(Mutex::new(None));
                }
            }
        }
        self.telemetry.set_state(EngineState::Idle);
    }
}

impl Drop for AudioEngine {
    fn drop(&mut self) {
        self.stop();
    }
}

// ---------------------------------------------------------------------------
// engine thread
// ---------------------------------------------------------------------------

/// What the run loop needs from stream construction.
struct LoopIo {
    in_stream: cpal::Stream,
    out_stream: cpal::Stream,
    in_cfg: StreamConfig,
    out_cfg: StreamConfig,
    in_cons: ringbuf::HeapCons<f32>,
    out_prod: ringbuf::HeapProd<f32>,
}

fn engine_thread(
    config: EngineConfig,
    prewarmed_link: Option<NeuralLink>,
    cmd_rx: Receiver<EngineCommand>,
    ready_tx: Sender<Result<String, EngineError>>,
    telemetry: Arc<SharedTelemetry>,
    params: Arc<ArcSwap<ChainParams>>,
    preview: Arc<ArcSwap<PreviewConfig>>,
    preview_worker: Preview,
    stop: Arc<AtomicBool>,
    last_error: Arc<Mutex<Option<String>>>,
) {
    match build_streams(&config, &telemetry) {
        _ if stop.load(Ordering::Acquire) => {}
        Ok(io) => run_loop(
            prewarmed_link,
            config,
            io,
            cmd_rx,
            Some(ready_tx),
            telemetry,
            params,
            preview,
            preview_worker,
            stop,
            last_error,
        ),
        Err(e) => {
            telemetry.set_state(EngineState::Failed);
            if let Ok(mut le) = last_error.lock() {
                *le = Some(e.to_string());
            }
            let _ = ready_tx.send(Err(e));
        }
    }
}

fn build_streams(
    config: &EngineConfig,
    telemetry: &Arc<SharedTelemetry>,
) -> Result<LoopIo, EngineError> {
    let in_dev = device::find_input(config.input_device.as_deref())?;
    let out_dev = device::find_output(config.output_device.as_deref())?;

    let in_supported = in_dev
        .default_input_config()
        .map_err(|e| EngineError::Stream(format!("input config: {e}")))?;
    let out_supported = out_dev
        .default_output_config()
        .map_err(|e| EngineError::Stream(format!("output config: {e}")))?;

    let in_cfg: StreamConfig = in_supported.clone().into();
    let out_cfg: StreamConfig = out_supported.clone().into();

    // ~1s mono input buffer; ~250ms interleaved output buffer
    let in_cap = in_cfg.sample_rate.0 as usize;
    let out_cap = (out_cfg.sample_rate.0 as usize / 4).max(4096) * 2; // interleaved
    let (in_prod, in_cons) = HeapRb::<f32>::new(in_cap.max(8192)).split();
    let (out_prod, out_cons) = HeapRb::<f32>::new(out_cap.max(8192)).split();

    telemetry.set_stream_info(
        in_cfg.sample_rate.0 as f32,
        out_cfg.sample_rate.0 as f32,
        in_cfg.channels as u8,
        out_cfg.channels as u8,
    );
    telemetry.truth.input_format.store(
        truth::format_tag(in_supported.sample_format()),
        Ordering::Relaxed,
    );
    telemetry.truth.output_format.store(
        truth::format_tag(out_supported.sample_format()),
        Ordering::Relaxed,
    );

    let in_stream = build_input(&in_dev, &in_cfg, in_supported.sample_format(), in_prod, telemetry.clone())?;
    let out_stream = build_output(
        &out_dev,
        &out_cfg,
        out_supported.sample_format(),
        out_cons,
        telemetry.clone(),
        OutBranch::Main,
        None,
    )?;

    in_stream
        .play()
        .map_err(|e| EngineError::Stream(format!("input play: {e}")))?;
    out_stream
        .play()
        .map_err(|e| EngineError::Stream(format!("output play: {e}")))?;

    Ok(LoopIo {
        in_stream,
        out_stream,
        in_cfg,
        out_cfg,
        in_cons,
        out_prod,
    })
}

// --- input callback: any sample format -> mono f32 -> ring buffer ----------

fn build_input(
    dev: &cpal::Device,
    cfg: &StreamConfig,
    fmt: SampleFormat,
    mut prod: ringbuf::HeapProd<f32>,
    telemetry: Arc<SharedTelemetry>,
) -> Result<cpal::Stream, EngineError> {
    let ch = cfg.channels as usize;
    let err_tel = telemetry.clone();
    let err_cb = move |_e: cpal::StreamError| {
        err_tel.error_code.store(1, Ordering::Relaxed);
    };

    // `push_mono` inlined per format: mix channels to mono, bounded push.
    macro_rules! build {
        ($ty:ty, $conv:expr, $positive_rail:expr) => {
            dev.build_input_stream(
                cfg,
                move |data: &[$ty], _| {
                    let conv: fn($ty) -> f32 = $conv;
                    let frames = data.len() / ch;
                    let tel = &telemetry;
                    let mut capture = truth::SignalBlock::default();
                    let mut drops = 0;
                    for f in 0..frames {
                        let mut acc = 0.0f32;
                        for c in 0..ch {
                            let sample = conv(data[f * ch + c]);
                            capture.add_with_rail(sample, $positive_rail);
                            if sample.is_finite() {
                                // An incrementally scaled fallback is unnecessary for PCM-range values.
                                acc += sample;
                            }
                        }
                        let mono = if acc.is_finite() { acc / ch as f32 } else { 0.0 };
                        // bounded, non-blocking; drop-newest on overload
                        if prod.try_push(mono).is_err() {
                            drops += 1;
                        }
                    }
                    tel.truth.signals[truth::CAPTURE].publish(capture);
                    tel.input_overflows.fetch_add(drops, Ordering::Relaxed);
                    tel.input_blocks.fetch_add(1, Ordering::Relaxed);
                },
                err_cb,
                None,
            )
        };
    }

    match fmt {
        SampleFormat::F32 => build!(f32, |x: f32| x, 1.0),
        SampleFormat::I16 => build!(i16, |x: i16| x as f32 / 32768.0, 32767.0 / 32768.0),
        SampleFormat::U16 => build!(
            u16,
            |x: u16| (x as f32 - 32768.0) / 32768.0,
            32767.0 / 32768.0
        ),
        other => Err(EngineError::Stream(format!(
            "unsupported input format {other}"
        )))?,
    }
    .map_err(|e| EngineError::Stream(format!("build input: {e}")))
}

// --- output callback: ring buffer -> interleaved device buffer -------------

/// Which output branch a stream belongs to — selects the underflow counter
/// so main and monitor starvation are reported independently.
#[derive(Clone, Copy)]
pub enum OutBranch {
    Main,
    Monitor,
}

/// Generic stereo-interleaved output callback.
fn build_output(
    dev: &cpal::Device,
    cfg: &StreamConfig,
    fmt: SampleFormat,
    mut cons: ringbuf::HeapCons<f32>,
    telemetry: Arc<SharedTelemetry>,
    branch: OutBranch,
    monitor_fault: Option<Arc<AtomicBool>>,
) -> Result<cpal::Stream, EngineError> {
    let ch = cfg.channels as usize;
    let err_tel = telemetry.clone();
    let err_cb = move |_e: cpal::StreamError| {
        if let Some(fault) = &monitor_fault {
            fault.store(true, Ordering::Release);
        } else {
            err_tel.error_code.store(2, Ordering::Release);
        }
    };

    macro_rules! build {
        ($ty:ty, $conv:expr, $back:expr) => {
            dev.build_output_stream(
                cfg,
                move |data: &mut [$ty], _| {
                    let conv: fn(f32) -> $ty = $conv;
                    let back: fn($ty) -> f32 = $back;
                    let frames = data.len() / ch;
                    let tel = &telemetry;
                    let mut converted = truth::SignalBlock::default();
                    let mut underflows = 0;
                    for f in 0..frames {
                        let mut pair = [0.0; 2];
                        if cons.pop_slice(&mut pair) != 2 {
                            underflows += 1;
                        }
                        let [l, r] = pair;
                        for c in 0..ch {
                            let s = device_channel(l, r, ch, c);
                            let device_value = conv(s);
                            data[f * ch + c] = device_value;
                            if matches!(branch, OutBranch::Main) {
                                converted.add(back(device_value));
                            }
                        }
                    }
                    match branch {
                        OutBranch::Main => {
                            tel.truth.signals[truth::DEVICE].publish(converted);
                            tel.output_underflows
                                .fetch_add(underflows, Ordering::Relaxed);
                            tel.output_blocks.fetch_add(1, Ordering::Relaxed);
                        }
                        OutBranch::Monitor => {
                            tel.mon_underflows.fetch_add(underflows, Ordering::Relaxed);
                        }
                    }
                },
                err_cb,
                None,
            )
        };
    }

    match fmt {
        SampleFormat::F32 => build!(f32, |x| x, |x| x),
        SampleFormat::I16 => build!(
            i16,
            |x: f32| (x.clamp(-1.0, 1.0) * 32767.0) as i16,
            |x: i16| x as f32 / 32767.0
        ),
        SampleFormat::U16 => build!(
            u16,
            |x: f32| (x.clamp(-1.0, 1.0) * 32767.0 + 32768.0) as u16,
            |x: u16| (x as f32 - 32768.0) / 32767.0
        ),
        other => Err(EngineError::Stream(format!(
            "unsupported output format {other}"
        )))?,
    }
    .map_err(|e| EngineError::Stream(format!("build output: {e}")))
}

fn device_channel(left: f32, right: f32, channels: usize, index: usize) -> f32 {
    match (channels, index) {
        (1, _) => left * 0.5 + right * 0.5,
        (_, 0) => left,
        (_, 1) => right,
        _ => 0.0,
    }
}

// ---------------------------------------------------------------------------
// monitor branch (second, independent output)
// ---------------------------------------------------------------------------

/// Everything the pump needs to feed a monitor stream. The stream itself is
/// !Send (WASAPI COM object) so it is created and destroyed on its own
/// worker thread — the engine holds only a MonitorHandle (stop signal +
/// join handle), and the pump only ever holds the Send producer half.
#[doc(hidden)]
pub struct MonitorBranch {
    prod: ringbuf::HeapProd<f32>,
    mid_l: HeapRb<f32>,
    mid_r: HeapRb<f32>,
    res: OutputResampler,
    chunk: usize,
    rate: u32,
    channels: u8,
    gain: SmoothedParam,
    // level metering (pump-side, cheap)
    sum_sq: f64,
    peak: f32,
    cnt: u32,
    output_left: Vec<f32>,
    output_right: Vec<f32>,
    fault: Arc<AtomicBool>,
}

/// Handle to a parked monitor-stream worker: signal stop + join (bounded).
/// Lives on the engine thread next to the pump, NOT inside the branch.
struct MonitorHandle {
    generation: u64,
    stop_tx: Sender<()>,
    join: JoinHandle<()>,
}

fn detach_monitor_handle(h: MonitorHandle) {
    let _ = h.stop_tx.send(());
}

fn stop_monitor_handle(h: MonitorHandle) {
    let _ = h.stop_tx.send(());
    let t0 = Instant::now();
    while !h.join.is_finished() && t0.elapsed() < Duration::from_millis(500) {
        std::thread::sleep(Duration::from_millis(5));
    }
    if h.join.is_finished() {
        let _ = h.join.join();
    }
}

/// What the worker sends back on success (all Send): the producer half and
/// stream format. The stream itself never crosses a thread boundary.
struct MonitorReady {
    prod: ringbuf::HeapProd<f32>,
    rate: u32,
    channels: u8,
    fault: Arc<AtomicBool>,
}

type MonitorOpenResult = (u64, Result<(MonitorBranch, u32), String>);

/// Spawn the monitor worker. The returned handle stops it (and the stream).
/// The worker opens the stream on ITS OWN thread — so the !Send stream is
/// never moved — reports the Send parts, then parks until stopped.
fn spawn_monitor_worker(
    device_sel: Option<String>,
    telemetry: Arc<SharedTelemetry>,
    result_tx: Sender<MonitorOpenResult>,
    generation: u64,
    gain_db: f32,
) -> Result<MonitorHandle, String> {
    let (stop_tx, stop_rx) = channel::<()>();
    let join = std::thread::Builder::new()
        .name("defreal-monitor".into())
        .spawn(move || {
            let opened = (|| -> Result<(MonitorBranch, u32, cpal::Stream), String> {
                let dev = device::find_output(device_sel.as_deref()).map_err(|e| e.to_string())?;
                let supported = dev
                    .default_output_config()
                    .map_err(|e| format!("monitor config: {e}"))?;
                let cfg: StreamConfig = supported.clone().into();
                let cap = (cfg.sample_rate.0 as usize / 4).max(4096) * 2;
                let (prod, cons) = HeapRb::<f32>::new(cap.max(8192)).split();
                let fault = Arc::new(AtomicBool::new(false));
                let stream = build_output(
                    &dev,
                    &cfg,
                    supported.sample_format(),
                    cons,
                    telemetry,
                    OutBranch::Monitor,
                    Some(fault.clone()),
                )
                .map_err(|e| e.to_string())?;
                let branch = MonitorBranch::from_parts(
                    MonitorReady {
                        prod,
                        rate: cfg.sample_rate.0,
                        channels: cfg.channels as u8,
                        fault,
                    },
                    gain_db,
                )
                .map_err(|error| error.to_string())?;
                stream.play().map_err(|e| format!("monitor play: {e}"))?;
                Ok((branch, truth::format_tag(supported.sample_format()), stream))
            })();

            match opened {
                Ok((branch, format, stream)) => {
                    let _ = result_tx.send((generation, Ok((branch, format))));
                    // park holding the stream; dropped here when stopped
                    let _stream = stream;
                    let _ = stop_rx.recv();
                }
                Err(e) => {
                    let _ = result_tx.send((generation, Err(e)));
                }
            }
        })
        .map_err(|e| format!("monitor thread: {e}"))?;
    Ok(MonitorHandle {
        stop_tx,
        join,
        generation,
    })
}

impl MonitorBranch {
    fn from_parts(parts: MonitorReady, gain_db: f32) -> Result<Self, EngineError> {
        let chunk = (5.0 * 0.001 * parts.rate as f32).max(16.0) as usize;
        let res = OutputResampler::new(parts.rate, INTERNAL_RATE, chunk)?;
        let mid_cap = INTERNAL_RATE as usize / 2;
        // prefill ~12 ms so playback starts without an underflow burst
        let prefill = (parts.rate as f32 * 0.012) as usize;
        let mut prod = parts.prod;
        for _ in 0..prefill.min(prod.capacity().get() / 2) {
            prod.push_slice(&[0.0; 2]);
        }
        Ok(Self {
            prod,
            mid_l: HeapRb::new(mid_cap),
            mid_r: HeapRb::new(mid_cap),
            res,
            chunk,
            rate: parts.rate,
            channels: parts.channels,
            // start silent: ramping up on enable avoids a burst on headphones
            gain: {
                let mut g = SmoothedParam::new(0.0, 30.0, parts.rate as f32);
                g.set(defreal_dsp::envelope::from_db(gain_db.clamp(-60.0, 0.0)));
                g
            },
            sum_sq: 0.0,
            peak: 0.0,
            cnt: 0,
            output_left: vec![0.0; chunk],
            output_right: vec![0.0; chunk],
            fault: parts.fault,
        })
    }

    /// Build a branch without a live stream (tests only): caller supplies the
    /// producer half of a ring buffer it can drain to verify fan-out.
    #[doc(hidden)]
    pub fn for_test(
        prod: ringbuf::HeapProd<f32>,
        rate: u32,
        channels: u8,
        gain_db: f32,
    ) -> Result<Self, EngineError> {
        Self::from_parts(
            MonitorReady {
                prod,
                rate,
                channels,
                fault: Arc::new(AtomicBool::new(false)),
            },
            gain_db,
        )
    }
}

// --- processing loop --------------------------------------------------------

/// The stream-independent processing core: drains the input ring buffer,
/// resamples to internal rate, runs the DspChain ONCE, fans the same stereo
/// result out to the main output and (if attached) the monitor branch.
/// Unit/integration tests drive `tick()` directly on synthetic ring buffers;
/// the live loop just calls it.
/// Sync-test click train: one sharp 2 kHz burst per second while armed.
/// Burst length 1.5 ms — short enough for precise visual alignment at the
/// receiver, loud enough to hear through the voice chain.
#[derive(Default)]
struct ClickTrain {
    armed: bool,
    /// absolute internal-position frame of the next burst start
    next_frame: u64,
}

impl ClickTrain {
    const BURST_LEN: u64 = 72; // 1.5 ms at 48 kHz
    const CADENCE: u64 = 48000; // 1 s

    fn arm(&mut self, armed: bool, now: u64) {
        if armed && !self.armed {
            self.next_frame = now + 4800; // first click 100 ms out
        }
        self.armed = armed;
    }

    #[inline]
    fn apply(&mut self, frame: [f32; 2], position: u64) -> [f32; 2] {
        if !self.armed || position < self.next_frame {
            return frame;
        }
        let phase = position - self.next_frame;
        if phase >= Self::BURST_LEN {
            self.next_frame += Self::CADENCE;
            return frame;
        }
        let t = phase as f32 / INTERNAL_RATE as f32;
        // sharp attack, fast decay — a click, not a beep
        let env = (1.0 - phase as f32 / Self::BURST_LEN as f32).powi(2);
        let sample = (2.0 * std::f32::consts::PI * 2000.0 * t).sin() * 0.5 * env;
        [frame[0] + sample, frame[1] + sample]
    }
}

pub struct Pump {
    in_cons: ringbuf::HeapCons<f32>,
    out_prod: ringbuf::HeapProd<f32>,
    mid_l: HeapRb<f32>,
    mid_r: HeapRb<f32>,
    in_res: InputResampler,
    out_res: OutputResampler,
    chain: DspChain,
    mastering: Mastering,
    main_guard: ProgramGuard,
    monitor_guard: ProgramGuard,
    endpoint_guard: ProgramGuard,
    ceiling: Option<f32>,
    baseline: Vec<f32>,
    output_channels: usize,
    last_tick: Option<Instant>,
    program_bypass: SmoothedParam,
    output_mute: SmoothedParam,
    output_volume: SmoothedParam,
    mute_tails_cleared: bool,
    preview: Option<Preview>,
    preview_config: PreviewConfig,
    monitor_last: [f32; 2],
    monitor_anchor: [f32; 2],
    monitor_fade: SmoothedParam,
    monitor_remote_ready: bool,
    calibration_capture: Option<crate::calibration::Capture>,
    tap_writer: Option<TapWriter>,
    internal_position: u64,
    endpoint_position: u64,
    remote_position: u64,
    telemetry: Arc<SharedTelemetry>,
    params: Arc<ArcSwap<ChainParams>>,
    // monitor (optional second output)
    mon: Option<MonitorBranch>,
    mon_cfg: MonitorConfig,
    // defdog: independent ambient source, mixed per-branch at fan-out
    dog: defreal_dsp::DogEngine,
    dog_cfg: defreal_dsp::DogConfig,
    dog_buf: Vec<f32>,
    // SOUNDSTAGE: environmental emitters in the shared ROOMLOGIC scene,
    // program-level bus fans out with the voice to every enabled branch
    stage: defreal_dsp::SoundStage,
    stage_buf: Vec<f32>,
    // VOXTRIX neural conversion: when `neural_active` the acoustic chain is
    // fed from the conversion output ring. Missing/failed conversion yields
    // silence (fail-closed), never raw passthrough.
    neural: Option<NeuralLink>,
    neural_active: bool,
    neural_buf: Vec<f32>,
    // input conditioning + output alignment: user-controllable voice-path stages
    noise_suppressor: crate::input_condition::NoiseSuppressor,
    cond_buf: Vec<f32>,
    cond2_buf: Vec<f32>,
    echo_canceller: crate::aec::EchoCanceller,
    aec_ref_scratch: Vec<f32>,
    sync_delay: crate::syncdelay::SyncDelay,
    click: ClickTrain,
    // preallocated scratch (allocated once, reused every tick)
    dev_in: Vec<f32>,
    res48: Vec<f32>,
    interleaved: Vec<f32>,
    il: Vec<f32>,
    ir: Vec<f32>,
    ol: Vec<f32>,
    or: Vec<f32>,
    ml: Vec<f32>,
    mr: Vec<f32>,
    in_capacity: usize,
    out_capacity: usize,
    in_chunk: usize,
    out_chunk: usize,
    mid_target: usize,
    in_rate: u32,
    out_rate: u32,
}

impl Pump {
    pub fn new(
        in_cons: ringbuf::HeapCons<f32>,
        out_prod: ringbuf::HeapProd<f32>,
        in_rate: u32,
        out_rate: u32,
        block_ms: f32,
        telemetry: Arc<SharedTelemetry>,
        params: Arc<ArcSwap<ChainParams>>,
        seed: u64,
    ) -> Result<Self, EngineError> {
        let block_frames = (block_ms * 0.001 * INTERNAL_RATE as f32) as usize;
        let in_chunk = (block_ms * 0.001 * in_rate as f32).max(16.0) as usize;
        let out_chunk = (block_ms * 0.001 * out_rate as f32).max(16.0) as usize;
        let in_capacity = in_cons.capacity().get();
        let out_capacity = out_prod.capacity().get();
        let in_res = InputResampler::new(in_rate, INTERNAL_RATE, in_chunk)?;
        let out_res = OutputResampler::new(out_rate, INTERNAL_RATE, out_chunk)?;
        let mid_cap = INTERNAL_RATE as usize / 2;
        Ok(Self {
            in_cons,
            out_prod,
            mid_l: HeapRb::new(mid_cap),
            mid_r: HeapRb::new(mid_cap),
            in_res,
            out_res,
            chain: DspChain::new(INTERNAL_RATE as f32, seed),
            mastering: Mastering::new(INTERNAL_RATE as f32),
            main_guard: ProgramGuard::new(INTERNAL_RATE as f32),
            monitor_guard: ProgramGuard::new(INTERNAL_RATE as f32),
            endpoint_guard: ProgramGuard::new(out_rate as f32),
            ceiling: None,
            baseline: vec![0.0; block_frames * 4 * 2],
            output_channels: 2,
            last_tick: None,
            program_bypass: SmoothedParam::new(0.0, 10.0, INTERNAL_RATE as f32),
            output_mute: SmoothedParam::new(0.0, 5.0, INTERNAL_RATE as f32),
            output_volume: SmoothedParam::new(1.0, 10.0, INTERNAL_RATE as f32),
            mute_tails_cleared: false,
            preview: None,
            preview_config: PreviewConfig::default(),
            monitor_last: [0.0; 2],
            monitor_anchor: [0.0; 2],
            monitor_fade: SmoothedParam::new(1.0, 8.0, INTERNAL_RATE as f32),
            monitor_remote_ready: false,
            calibration_capture: None,
            tap_writer: None,
            internal_position: 0,
            endpoint_position: 0,
            remote_position: 0,
            telemetry,
            params,
            mon: None,
            mon_cfg: MonitorConfig::default(),
            dog: defreal_dsp::DogEngine::new(INTERNAL_RATE as f32, seed ^ 0xD06),
            dog_cfg: defreal_dsp::DogConfig::default(),
            dog_buf: vec![0.0; block_frames * 4 * 2],
            stage: defreal_dsp::SoundStage::new(INTERNAL_RATE as f32, seed ^ 0x57A6E),
            stage_buf: vec![0.0; block_frames * 4 * 2],
            neural: None,
            neural_active: false,
            neural_buf: vec![0.0; block_frames * 4],
            noise_suppressor: crate::input_condition::NoiseSuppressor::new(),
            cond_buf: vec![0.0; block_frames * 4],
            cond2_buf: vec![0.0; block_frames * 4],
            echo_canceller: crate::aec::EchoCanceller::default_48k(),
            aec_ref_scratch: vec![0.0; block_frames * 4],
            sync_delay: crate::syncdelay::SyncDelay::new(INTERNAL_RATE as f32, 2000.0),
            click: ClickTrain::default(),
            dev_in: vec![0.0; in_chunk],
            res48: Vec::with_capacity(block_frames * 4),
            interleaved: vec![0.0; block_frames * 4 * 2],
            il: vec![0.0; block_frames * 4],
            ir: vec![0.0; block_frames * 4],
            ol: vec![0.0; out_chunk],
            or: vec![0.0; out_chunk],
            ml: vec![0.0; block_frames * 4],
            mr: vec![0.0; block_frames * 4],
            in_capacity,
            out_capacity,
            in_chunk,
            out_chunk,
            mid_target: (INTERNAL_RATE as f32 * 0.008) as usize,
            in_rate,
            out_rate,
        })
    }

    /// Estimate the echo-path depth in 48 kHz frames: how far behind emission
    /// the reference content sits that can physically echo into the input
    /// block being processed now. Output side: mid staging occupancy plus
    /// output ring occupancy (converted from device rate) plus resampler
    /// delay. Input side: capture-ring backlog (converted from device rate).
    fn echo_depth_frames(&self, _n: usize) -> usize {
        let mid = self.mid_l.occupied_len();
        let out_occ = self.out_prod.occupied_len() as f32
            * (INTERNAL_RATE as f32 / self.out_rate.max(1) as f32)
            / 2.0; // stereo frames -> mono frame count
        let in_backlog = self.in_cons.occupied_len() as f32
            * (INTERNAL_RATE as f32 / self.in_rate.max(1) as f32);
        let resamp = (self.out_res.output_delay() + self.in_res.output_delay()) as f32;
        (mid as f32 + out_occ + in_backlog + resamp) as usize
    }

    /// Prime the output buffer with silence so playback starts smoothly.
    pub fn prefill(&mut self, frames: usize) {
        for _ in 0..frames.min(self.out_capacity / 2) {
            self.out_prod.push_slice(&[0.0; 2]);
        }
    }

    pub fn chain_mut(&mut self) -> &mut DspChain {
        &mut self.chain
    }

    /// DefDog access (config handled via DogSet command; tests use this).
    #[doc(hidden)]
    pub fn dog_mut(&mut self) -> &mut defreal_dsp::DogEngine {
        &mut self.dog
    }
    #[doc(hidden)]
    /// SOUNDSTAGE access (config handled via commands; tests use this).
    pub fn stage_mut(&mut self) -> &mut defreal_dsp::SoundStage {
        &mut self.stage
    }

    pub fn dog_cfg_mut(&mut self) -> &mut defreal_dsp::DogConfig {
        &mut self.dog_cfg
    }

    /// Attach a ready monitor branch (constructed off-thread).
    #[doc(hidden)]
    pub fn attach_monitor(&mut self, b: MonitorBranch) {
        self.mon = Some(b);
        self.monitor_last = [0.0; 2];
        self.monitor_anchor = [0.0; 2];
        self.monitor_remote_ready = false;
    }

    /// Detach monitor stream + buffers (disable / device change).
    pub fn detach_monitor(&mut self) {
        self.mon = None;
        self.monitor_guard = ProgramGuard::new(INTERNAL_RATE as f32);
        self.telemetry
            .truth
            .monitor_format
            .store(0, Ordering::Relaxed);
    }

    #[doc(hidden)]
    pub fn set_preview(&mut self, config: PreviewConfig) {
        let config = config.validated();
        if config == self.preview_config && self.preview.is_some() {
            return;
        }
        if self
            .preview
            .as_ref()
            .is_none_or(|worker| !worker.is_available())
            && (config.enabled || config.spectrum)
        {
            self.preview = Some(Preview::spawn(self.telemetry.clone()));
        }
        if let Some(preview) = self.preview.as_mut() {
            preview.configure(config);
        }
        self.preview_config = config;
        self.start_monitor_fade();
    }

    /// Attach a running neural conversion link; the acoustic chain is then
    /// fed converted audio instead of the raw input.
    pub fn attach_neural(&mut self, link: NeuralLink) {
        self.neural = Some(link);
        self.neural_active = true;
    }

    /// Mark neural mode required even though the link failed to start:
    /// the voice path becomes silence rather than raw passthrough.
    pub fn enable_neural_failclosed(&mut self) {
        self.neural_active = true;
    }

    pub fn neural_status(&self) -> Option<voxtrix_neural::NeuralStatus> {
        self.neural.as_ref().map(|link| link.stats())
    }

    /// Live voice retune forwarded to the conversion link; applies at the
    /// next neural block boundary. No-op when conversion is absent.
    pub fn set_voice(&mut self, params: voxtrix_neural::VoiceParams) {
        if let Some(link) = self.neural.as_ref() {
            link.set_voice(params);
        }
    }

    fn start_monitor_fade(&mut self) {
        self.monitor_anchor = self.monitor_last;
        self.monitor_fade.snap(0.0);
        self.monitor_fade.set(1.0);
    }

    fn monitor_frame(
        &mut self,
        direct: [f32; 2],
        raw: f32,
        baseline: [f32; 2],
        mastered: [f32; 2],
        remote: Option<[f32; 2]>,
    ) -> [f32; 2] {
        let selected = match self.preview_config.tap {
            MonitorTap::Direct => direct,
            MonitorTap::Raw => [raw; 2],
            MonitorTap::Baseline => baseline,
            MonitorTap::Mastered => mastered,
            MonitorTap::Remote | MonitorTap::Delta => {
                if remote.is_some() != self.monitor_remote_ready {
                    self.monitor_remote_ready = remote.is_some();
                    self.start_monitor_fade();
                }
                remote.unwrap_or([0.0; 2])
            }
        };
        let fade = self.monitor_fade.next();
        self.monitor_last = if fade == 1.0 {
            selected
        } else {
            std::array::from_fn(|i| {
                self.monitor_anchor[i] + (selected[i] - self.monitor_anchor[i]) * fade
            })
        };
        self.monitor_last
    }

    fn export_tap(&mut self, position: u64, frame: [f32; 2]) {
        if let Some(writer) = &mut self.tap_writer {
            if !writer.frame(position, frame) {
                self.tap_writer = None;
            }
        }
    }

    /// Gain/mute/etc for the attached monitor (no stream rebuild).
    pub fn set_monitor_cfg(&mut self, cfg: MonitorConfig) {
        self.mon_cfg = cfg.clone();
        if let Some(m) = &mut self.mon {
            m.gain
                .set(defreal_dsp::envelope::from_db(cfg.gain_db.clamp(-60.0, 0.0)));
        }
        self.telemetry
            .set_monitor_gain(cfg.gain_db, cfg.muted || !cfg.enabled);
    }

    /// Drain one monitor chunk: staging -> resample -> gain/mute -> ring.
    fn pump_monitor(&mut self) {
        let Some(m) = &mut self.mon else { return };
        let muted = self.mon_cfg.muted || !self.mon_cfg.enabled;
        let mut signal = truth::SignalBlock::default();
        while m.mid_l.occupied_len() >= m.res.input_needed() && m.prod.vacant_len() >= m.chunk * 2 {
            let need = m.res.input_needed().min(self.ml.len());
            for i in 0..need {
                self.ml[i] = m.mid_l.try_pop().unwrap_or(0.0);
                self.mr[i] = m.mid_r.try_pop().unwrap_or(0.0);
            }
            if m.res
                .process(
                    &self.ml[..need],
                    &self.mr[..need],
                    &mut m.output_left,
                    &mut m.output_right,
                )
                .is_err()
            {
                m.fault.store(true, Ordering::Release);
                break;
            }
            // per-branch gain (ramped; mute -> gain 0) then push
            for i in 0..m.chunk {
                let g = if muted { 0.0 } else { m.gain.next() };
                let l = m.output_left[i] * g;
                let r = m.output_right[i] * g;
                m.prod.push_slice(&[l, r]);
                // meter on the post-gain signal
                m.sum_sq += ((l * l + r * r) * 0.5) as f64;
                m.peak = m.peak.max(l.abs()).max(r.abs());
                m.cnt += 1;
                signal.add(l);
                signal.add(r);
            }
            // drift control: keep monitor staging near the same 8ms target
            let fill = m.mid_l.occupied_len() as f64;
            let err = self.mid_target as f64 - fill;
            m.res.set_drift_correction(err, 3.0);
        }
        self.telemetry.truth.signals[truth::MONITOR].publish(signal);
        // publish branch stats every tick it's attached
        if m.cnt > 0 {
            let rms = (m.sum_sq / m.cnt as f64).sqrt() as f32;
            self.telemetry.publish_monitor(
                m.prod.occupied_len() as f32 / m.prod.capacity().get() as f32,
                defreal_dsp::envelope::to_db(rms),
                defreal_dsp::envelope::to_db(m.peak),
                m.rate as f32,
                m.channels,
            );
            m.sum_sq = 0.0;
            m.peak = 0.0;
            m.cnt = 0;
        }
    }

    /// One pump iteration: all queued input -> DSP -> staged -> output rb(s).
    /// Returns whether any work happened.
    pub fn tick(&mut self) -> bool {
        let tick_start = Instant::now();
        let mut input_frames = 0;
        let mut device_frames = 0;
        let mut did_work = false;

        // --- input: device rate -> 48k -> DSP -> mid staging (both branches) ---
        for _ in 0..8 {
            if self.in_cons.occupied_len() < self.in_chunk {
                break;
            }
            did_work = true;
            for s in self.dev_in.iter_mut() {
                *s = self.in_cons.try_pop().unwrap_or(0.0);
            }
            let src_start = Instant::now();
            let produced = match self.in_res.process(&self.dev_in, &mut self.res48) {
                Ok(v) => v,
                Err(_) => {
                    self.telemetry.error_code.store(3, Ordering::Relaxed);
                    return did_work;
                }
            };
            input_frames += self.in_chunk;
            self.telemetry.truth.timings[truth::INPUT_SRC].add(elapsed_us(src_start));
            if produced == 0 {
                continue;
            }
            let n = produced.min(self.interleaved.len() / 2);
            self.telemetry.truth.signals[truth::RAW]
                .publish(truth::SignalBlock::samples(&self.res48[..n]));
            // raw input level for the user-facing meter: the microphone as the
            // engine actually hears it, before conditioning/conversion. This is
            // the diagnostic that separates "mic dead" from "conversion dead".
            let mut in_ss = 0.0f32;
            let mut in_peak = 0.0f32;
            for &x in self.res48[..n].iter() {
                in_ss += x * x;
                in_peak = in_peak.max(x.abs());
            }
            let in_rms_db = 20.0 * (in_ss / n.max(1) as f32).sqrt().max(1e-8).log10();
            let t0 = Instant::now();
            let p = self.params.load();
            // input conditioning: neural noise suppression, live-toggleable.
            // Applies to the voice feeding conversion+chain only — the bypass
            // dry reference stays raw so bypass semantics remain untouched.
            self.noise_suppressor.set_enabled(p.noise_suppress);
            if p.echo_cancel {
                // echo cancellation first: echo of the converted voice must be
                // removed before suppression/conversion or it re-enters the
                // conversion as a feedback loop. In-place on the scratch copy
                // so the raw bypass reference (res48) stays untouched.
                // Depth positioning: the echo delay is dominated by internal
                // buffering — output staging + output ring occupancy ahead of
                // the DAC, plus the capture-side backlog. Measured live in
                // 48 kHz frames; device hardware latency stays inside the
                // adaptive filter's tail coverage.
                self.cond_buf[..n].copy_from_slice(&self.res48[..n]);
                let depth = self.echo_depth_frames(n);
                self.echo_canceller.process(&mut self.cond_buf[..n], depth);
                self.noise_suppressor
                    .process(&self.cond_buf[..n], &mut self.cond2_buf[..n]);
            } else {
                self.noise_suppressor
                    .process(&self.res48[..n], &mut self.cond2_buf[..n]);
            }
            let voice: &[f32] = if self.neural_active {
                if let Some(link) = self.neural.as_mut() {
                    link.push_input(&self.cond2_buf[..n]);
                    link.pop_output(&mut self.neural_buf[..n]);
                    let ns = link.stats();
                    self.telemetry.publish_neural(
                        ns.state,
                        (ns.last_infer_ms * 1000.0) as u32,
                        ns.converted_blocks,
                        ns.output_underruns,
                    );
                    self.telemetry.publish_neural_ambient(
                        ns.ambient_enabled,
                        ns.ambient_open,
                        ns.ambient_prob,
                        ns.ambient_passed_blocks,
                        ns.ambient_whisper_blocks,
                    );
                    self.telemetry
                        .neural_latency_frames
                        .store(link.latency_frames() as u64, Ordering::Relaxed);
                    self.telemetry
                        .neural_worker_restarts
                        .store(ns.worker_restarts, Ordering::Relaxed);
                    self.telemetry
                        .neural_load_step
                        .store(ns.load_step, Ordering::Relaxed);
                    // load detail text is UI-thread diagnostics; it only
                    // moves while the worker is starting, so the RT path
                    // never touches the mutex after the ready transition.
                    if ns.state == 0 {
                        if let Ok(mut text) = self.telemetry.neural_load_text.try_lock() {
                            if *text != ns.load_text {
                                *text = ns.load_text.clone();
                            }
                        }
                    }
                } else {
                    self.neural_buf[..n].fill(0.0);
                }
                &self.neural_buf[..n]
            } else {
                &self.cond2_buf[..n]
            };
            if p.output_mute {
                if self.output_mute.is_settled() && !self.mute_tails_cleared {
                    self.chain.clear_output_tails();
                    self.mute_tails_cleared = true;
                }
            } else {
                self.mute_tails_cleared = false;
            }
            self.chain.process(voice, &mut self.interleaved[..n * 2], &p);
            let proc_us = elapsed_us(t0);
            self.telemetry.truth.timings[truth::ACOUSTIC_DSP].add(nominal_us(
                proc_us,
                n,
                INTERNAL_RATE,
            ));
            self.telemetry.truth.signals[truth::ACOUSTIC]
                .publish(truth::SignalBlock::samples(&self.interleaved[..n * 2]));
            let capture_tap = self.tap_writer.as_ref().map(|writer| writer.tap);
            if matches!(capture_tap, Some(Tap::Raw | Tap::Acoustic)) {
                for i in 0..n {
                    let frame = if capture_tap == Some(Tap::Raw) {
                        [self.res48[i]; 2]
                    } else {
                        [self.interleaved[i * 2], self.interleaved[i * 2 + 1]]
                    };
                    self.export_tap(self.internal_position + i as u64, frame);
                }
            }
            if let Some(capture) = self.calibration_capture.as_mut() {
                if !capture.push(&self.interleaved[..n * 2]) {
                    self.calibration_capture = None;
                }
            }
            self.baseline[..n * 2].copy_from_slice(&self.interleaved[..n * 2]);
            let mastering_start = Instant::now();
            let mut mastering = p.sonitrix;
            mastering.bypass |= p.program_bypass;
            self.mastering.configure(mastering);
            let meters = self.mastering.process(&mut self.interleaved[..n * 2]);
            if mastering.active() {
                self.telemetry.truth.timings[truth::MASTERING].add(nominal_us(
                    elapsed_us(mastering_start),
                    n,
                    INTERNAL_RATE,
                ));
            }
            self.telemetry
                .truth
                .compressor_db
                .store(meters.compressor_db.to_bits(), Ordering::Relaxed);
            self.telemetry
                .truth
                .deesser_db
                .store(meters.deesser_db.to_bits(), Ordering::Relaxed);
            self.telemetry
                .truth
                .detector_db
                .store(meters.sibilance_db.to_bits(), Ordering::Relaxed);
            let protection = mastering.active() && mastering.protection;
            self.ceiling = protection
                .then(|| defreal_dsp::envelope::from_db(mastering.validated().ceiling_db));
            let bypass = if p.program_bypass { 1.0 } else { 0.0 };
            if bypass != self.program_bypass.target() {
                self.program_bypass.set(bypass);
            }

            // DefDog: update behavior at block rate, render the dog bus.
            // Same underlying events are fanned into whichever branch(es)
            // the route selects — never scheduled twice.
            let env_start = Instant::now();
            let speech_level = self.chain.metrics().speech_level;
            self.dog.update(n as f32 / INTERNAL_RATE as f32, speech_level);
            self.dog.sync_room(&p.roomspace);
            let output_delay_ms = p.output_delay_ms;
            let echo_enabled = p.echo_cancel;
            let output_mute = p.output_mute;
            let output_volume = p.output_volume;
            drop(p);
            let mute_target = if output_mute { 1.0 } else { 0.0 };
            if (self.output_mute.target() - mute_target).abs() > f32::EPSILON {
                self.output_mute.set(mute_target);
            }
            let volume_target = output_volume.clamp(0.0, 1.0);
            if (self.output_volume.target() - volume_target).abs() > f32::EPSILON {
                self.output_volume.set(volume_target);
            }
            self.sync_delay.set_delay_ms(output_delay_ms.clamp(0.0, 2000.0));
            self.telemetry
                .output_delay_ms
                .store(self.sync_delay.delay_ms().to_bits(), Ordering::Relaxed);
            self.dog.render(&mut self.dog_buf[..n * 2]);
            // SOUNDSTAGE: schedule + render the emitter bus (program level,
            // fans out alongside the voice to both branches).
            self.stage.update(n as f32 / INTERNAL_RATE as f32);
            self.stage.render(&mut self.stage_buf[..n * 2]);
            self.telemetry.truth.timings[truth::ENVIRONMENT].add(nominal_us(
                elapsed_us(env_start),
                n,
                INTERNAL_RATE,
            ));
            let (dog_main, dog_mon) = match self.dog_cfg.route {
                defreal_dsp::DogRoute::Both => (true, true),
                defreal_dsp::DogRoute::Main => (true, false),
                defreal_dsp::DogRoute::Monitor => (false, true),
            };

            // ONE processed signal fans out to every branch staging queue.
            // Bounded: a stalled branch drops here, never blocks the others.
            let mix_start = Instant::now();
            let mut baseline = truth::SignalBlock::default();
            let mut mastered = truth::SignalBlock::default();
            let mut main_drops = 0;
            let mut monitor_drops = 0;
            let mut out_ss = 0.0f32;
            let mut out_peak = 0.0f32;
            for i in 0..n {
                let dl = self.dog_buf[i * 2];
                let dr = self.dog_buf[i * 2 + 1];
                let vl = self.interleaved[i * 2] + self.stage_buf[i * 2];
                let vr = self.interleaved[i * 2 + 1] + self.stage_buf[i * 2 + 1];
                let main_dog = if dog_main { [dl, dr] } else { [0.0; 2] };
                let dry = self.res48[i];
                let bypass = self.program_bypass.next();
                let base = blend_bypass(
                    [
                        self.baseline[i * 2] + self.stage_buf[i * 2] + main_dog[0],
                        self.baseline[i * 2 + 1] + self.stage_buf[i * 2 + 1] + main_dog[1],
                    ],
                    dry,
                    bypass,
                );
                baseline.add(base[0]);
                baseline.add(base[1]);
                let main = blend_bypass(
                    self.main_guard
                        .process([vl + main_dog[0], vr + main_dog[1]], self.ceiling),
                    dry,
                    bypass,
                );
                mastered.add(main[0]);
                mastered.add(main[1]);
                self.interleaved[i * 2..i * 2 + 2].copy_from_slice(&main);
                // sync-test click train + alignment delay: main branch only,
                // upstream of the delay so the user slider shifts the click.
                let clicked = self.click.apply(main, self.internal_position + i as u64);
                let delayed = self.sync_delay.process_frame(clicked);
                // One shared program level: output mute ramp × output volume,
                // the same factor for the main and monitor branches.
                let level = (1.0 - self.output_mute.next()) * self.output_volume.next();
                let delayed = [delayed[0] * level, delayed[1] * level];
                main_drops += u64::from(!stage_frame(&mut self.mid_l, &mut self.mid_r, delayed));
                // AEC reference: the signal actually rendered to the main
                // output, post user-delay — this is what physically plays,
                // so the adaptive filter only absorbs device/acoustic latency.
                self.aec_ref_scratch[i] = (delayed[0] + delayed[1]) * 0.5;
                out_ss += delayed[0] * delayed[0] + delayed[1] * delayed[1];
                out_peak = out_peak.max(delayed[0].abs()).max(delayed[1].abs());
                let position = self.internal_position + i as u64;
                match capture_tap {
                    Some(Tap::Baseline) => self.export_tap(position, base),
                    Some(Tap::Mastered) => self.export_tap(position, main),
                    _ => {}
                }
                if let Some(preview) = &mut self.preview {
                    preview.submit(base, main);
                }
                let remote_tap = match self.preview_config.tap {
                    MonitorTap::Remote => Some(Tap::Remote),
                    MonitorTap::Delta => Some(Tap::Delta),
                    _ => None,
                };
                let capture_remote = remote_tap.is_some() && capture_tap == remote_tap;
                let remote = if remote_tap.is_some() && (self.mon.is_some() || capture_remote) {
                    self.preview.as_mut().and_then(Preview::monitor)
                } else {
                    None
                };
                if let Some(audio) = remote {
                    if capture_remote {
                        self.export_tap(self.remote_position, audio);
                    }
                    self.remote_position += 1;
                }
                if self.mon.is_some() {
                    let dog = if dog_mon { [dl, dr] } else { [0.0; 2] };
                    let direct = blend_bypass(
                        self.monitor_guard
                            .process([vl + dog[0], vr + dog[1]], self.ceiling),
                        dry,
                        bypass,
                    );
                    let frame = self.monitor_frame(direct, dry, base, main, remote);
                    let frame = [frame[0] * level, frame[1] * level];
                    let m = self.mon.as_mut().unwrap();
                    monitor_drops += u64::from(!stage_frame(&mut m.mid_l, &mut m.mid_r, frame));
                }
            }
            if echo_enabled {
                self.echo_canceller
                    .push_reference(&self.aec_ref_scratch[..n]);
            }
            self.internal_position += n as u64;
            self.telemetry.truth.signals[truth::BASELINE].publish(baseline);
            self.telemetry.truth.signals[truth::MASTERED].publish(mastered);
            self.telemetry
                .truth
                .main_staging_drops
                .fetch_add(main_drops, Ordering::Relaxed);
            self.telemetry
                .truth
                .monitor_staging_drops
                .fetch_add(monitor_drops, Ordering::Relaxed);
            self.telemetry.truth.timings[truth::MIX_PROTECTION].add(nominal_us(
                elapsed_us(mix_start),
                n,
                INTERNAL_RATE,
            ));

            let stats = BufferStats {
                in_fill: self.in_cons.occupied_len() as f32 / self.in_capacity as f32,
                out_fill: self.out_prod.occupied_len() as f32 / self.out_capacity as f32,
                drift_ppm: self.out_res.drift_ppm() as f32,
                latency_ms: estimate_latency_ms(
                    self.in_cons.occupied_len(),
                    self.mid_l.occupied_len(),
                    self.out_prod.occupied_len(),
                    self.in_rate,
                    self.out_rate,
                    self.in_res.output_delay(),
                    self.out_res.output_delay(),
                ),
            };
            self.telemetry.publish_block(
                &self.chain.metrics(),
                self.chain.motion_debug(),
                &stats,
                proc_us as f32,
            );
            let out_rms_db = 20.0 * (out_ss / (2 * n.max(1)) as f32).sqrt().max(1e-8).log10();
            self.telemetry.publish_io_levels(
                in_rms_db,
                out_rms_db,
                defreal_dsp::envelope::to_db(in_peak),
                defreal_dsp::envelope::to_db(out_peak),
            );
            {
                let (dr, dp) = self.dog.take_levels();
                let dd = self.dog.debug();
                self.telemetry.publish_dog(&dd, dr, dp);
                let (sr_, sp) = self.stage.take_levels();
                self.telemetry
                    .publish_stage(self.stage.door(), self.stage.enabled(), sr_, sp);
            }
        }

        // --- main output: mid staging -> device rate -> out rb ---
        while self.mid_l.occupied_len() >= self.out_res.input_needed()
            && self.out_prod.vacant_len() >= self.out_chunk * 2
        {
            did_work = true;
            let output_start = Instant::now();
            let need = self.out_res.input_needed().min(self.il.len());
            for i in 0..need {
                self.il[i] = self.mid_l.try_pop().unwrap_or(0.0);
                self.ir[i] = self.mid_r.try_pop().unwrap_or(0.0);
            }
            if self
                .out_res
                .process(&self.il[..need], &self.ir[..need], &mut self.ol, &mut self.or)
                .is_err()
            {
                self.telemetry.error_code.store(4, Ordering::Relaxed);
                break;
            }
            let mut endpoint = truth::SignalBlock::default();
            let capture_endpoint = self
                .tap_writer
                .as_ref()
                .is_some_and(|w| w.tap == Tap::Endpoint);
            for i in 0..self.out_chunk {
                let [l, r] = self
                    .endpoint_guard
                    .process([self.ol[i], self.or[i]], self.ceiling);
                for c in 0..self.output_channels.min(2) {
                    endpoint.add(device_channel(l, r, self.output_channels, c));
                }
                if capture_endpoint {
                    let pcm = if self.output_channels == 1 {
                        [device_channel(l, r, 1, 0); 2]
                    } else {
                        [l, r]
                    };
                    self.export_tap(self.endpoint_position + i as u64, pcm);
                }
                self.out_prod.push_slice(&[l, r]);
            }
            self.endpoint_position += self.out_chunk as u64;
            device_frames += self.out_chunk;
            self.telemetry.truth.signals[truth::ENDPOINT].publish(endpoint);
            self.telemetry.truth.guard_db.store(
                self.main_guard
                    .reduction_db()
                    .min(self.endpoint_guard.reduction_db())
                    .to_bits(),
                Ordering::Relaxed,
            );

            // drift control: keep the mid staging near target occupancy
            let fill = self.mid_l.occupied_len() as f64;
            let err = self.mid_target as f64 - fill;
            // err>0 = staging draining = produce faster (raise ratio)
            self.out_res.set_drift_correction(err, 3.0);
            self.telemetry.truth.timings[truth::OUTPUT_SRC].add(nominal_us(
                elapsed_us(output_start),
                self.out_chunk,
                self.out_rate,
            ));
        }

        // --- monitor output: independent staging -> own resampler -> own rb ---
        if self.mon.is_some() {
            let monitor_start = Instant::now();
            self.pump_monitor();
            if did_work {
                self.telemetry.truth.timings[truth::MONITOR_WORK].add(elapsed_us(monitor_start));
            }
        }

        self.telemetry
            .truth
            .main_staged
            .store(self.mid_l.occupied_len() as u64, Ordering::Relaxed);
        self.telemetry.truth.monitor_staged.store(
            self.mon.as_ref().map_or(0, |m| m.mid_l.occupied_len()) as u64,
            Ordering::Relaxed,
        );
        if did_work {
            let represented_us = (input_frames as u64 * 1_000_000 / u64::from(self.in_rate))
                .max(device_frames as u64 * 1_000_000 / u64::from(self.out_rate));
            self.telemetry.truth.timings[truth::TOTAL]
                .add(elapsed_us(tick_start) * 5000 / represented_us.max(1));
            if let Some(previous) = self.last_tick.replace(tick_start) {
                self.telemetry.truth.timings[truth::SCHEDULING_GAP]
                    .add(tick_start.duration_since(previous).as_micros() as u64);
            }
        }
        did_work
    }
}

fn elapsed_us(start: Instant) -> u64 {
    start.elapsed().as_nanos().div_ceil(1000) as u64
}

fn blend_bypass(wet: [f32; 2], dry: f32, amount: f32) -> [f32; 2] {
    if amount == 0.0 {
        return wet;
    }
    if amount == 1.0 {
        return [dry; 2];
    }
    wet.map(|sample| sample + (dry - sample) * amount)
}

fn nominal_us(micros: u64, frames: usize, rate: u32) -> u64 {
    (micros * u64::from(rate)).div_ceil(frames.max(1) as u64 * 200)
}

fn stage_frame(l: &mut HeapRb<f32>, r: &mut HeapRb<f32>, frame: [f32; 2]) -> bool {
    if l.is_full() {
        return false;
    }
    let _ = l.try_push(frame[0]);
    let _ = r.try_push(frame[1]);
    true
}

// --- command dispatch --------------------------------------------------------

/// Central command handler — every command lands here exactly once.
/// Extracted so the "dispatch commands received while idle" path is testable
/// and identical to the hot path.
#[doc(hidden)]
pub fn dispatch(cmd: EngineCommand, pump: &mut Pump, telemetry: &Arc<SharedTelemetry>) {
    match cmd {
        EngineCommand::CaptureCalibration(capture) => pump.calibration_capture = Some(capture),
        EngineCommand::ExportTap(capture) => pump.tap_writer = Some(capture),
        EngineCommand::TriggerMotion(s) => pump.chain_mut().motion_mut().trigger(s),
        EngineCommand::SetManualPosition(p) => {
            pump.chain_mut().motion_mut().set_manual(p)
        }
        EngineCommand::SetManualPositionTimed(p, d) => {
            pump.chain_mut().motion_mut().set_manual_timed(p, d)
        }
        EngineCommand::MoveThenRelease(p, md, hd, rd) => {
            pump.chain_mut().motion_mut().move_then_release(p, md, hd, rd)
        }
        EngineCommand::ReleaseManual => pump.chain_mut().motion_mut().release_manual(),
        EngineCommand::ReleaseManualTimed(d) => {
            pump.chain_mut().motion_mut().release_manual_timed(d)
        }
        EngineCommand::FreezeMotion => pump.chain_mut().motion_mut().freeze(),
        EngineCommand::ResetChain => pump.chain_mut().reset(),
        EngineCommand::Reseed(s) => {
            pump.chain_mut().reset();
            pump.chain_mut().motion_mut().reseed(s);
        }
        EngineCommand::ResetCounters => telemetry.reset_counters(),
        EngineCommand::SetMonitor(_) => {
            // handled in run_loop (needs the open-result channel), never here
        }
        EngineCommand::SyncClick(armed) => {
            let now = pump.internal_position;
            pump.click.arm(armed, now);
        }
        EngineCommand::DogSet(cfg) => {
            pump.dog_cfg = cfg.clone();
            let room = pump.params.load().roomspace.clone();
            pump.dog.configure(&cfg, &room);
        }
        EngineCommand::DogCmd(c) => pump.dog.command(c),
        EngineCommand::DogPreview => pump.dog.preview(),
        EngineCommand::SceneSet(cfg) => {
            pump.stage.set_enabled(cfg.enabled);
            pump.stage.set_door(cfg.door_open);
            pump.dog.set_door(cfg.door_open);
            let b = defreal_dsp::roomspace::RoomspaceParams {
                room: cfg.room_b,
                ..Default::default()
            };
            let a = pump.params.load().roomspace.clone();
            pump.stage.sync_rooms(&a, &b);
            telemetry.publish_emitters(&pump.stage.info());
        }
        EngineCommand::EmitterAdd(cfg) => {
            pump.stage.add(cfg);
            telemetry.publish_emitters(&pump.stage.info());
        }
        EngineCommand::EmitterRemove(id) => {
            pump.stage.remove(id);
            telemetry.publish_emitters(&pump.stage.info());
        }
        EngineCommand::EmitterUpdate(id, cfg) => {
            let ok = pump.stage.emitter_mut(id, |c| *c = cfg.clone());
            if ok {
                telemetry.publish_emitters(&pump.stage.info());
            }
        }
        EngineCommand::SetVoice(params) => pump.set_voice(params),
    }
}

fn run_loop(
    prewarmed_link: Option<NeuralLink>,
    config: EngineConfig,
    io: LoopIo,
    cmd_rx: Receiver<EngineCommand>,
    ready_tx: Option<Sender<Result<String, EngineError>>>,
    telemetry: Arc<SharedTelemetry>,
    params: Arc<ArcSwap<ChainParams>>,
    preview: Arc<ArcSwap<PreviewConfig>>,
    preview_worker: Preview,
    stop: Arc<AtomicBool>,
    last_error: Arc<Mutex<Option<String>>>,
) {
    let LoopIo {
        in_stream,
        out_stream,
        in_cfg,
        out_cfg,
        in_cons,
        out_prod,
        ..
    } = io;
    let _ = (&in_stream, &out_stream); // kept alive for the loop's duration

    let in_rate = in_cfg.sample_rate.0;
    let out_rate = out_cfg.sample_rate.0;
    let prebuffer_frames = (config.prebuffer_ms * 0.001 * out_rate as f32) as usize;

    let mut pump = match Pump::new(
        in_cons,
        out_prod,
        in_rate,
        out_rate,
        config.block_ms,
        telemetry.clone(),
        params.clone(),
        0xDEF1EA7,
    ) {
        Ok(p) => p,
        Err(e) => {
            telemetry.set_state(EngineState::Failed);
            if let Ok(mut le) = last_error.lock() {
                *le = Some(e.to_string());
            }
            if let Some(rt) = &ready_tx {
                let _ = rt.send(Err(e));
            }
            return;
        }
    };
    pump.output_channels = out_cfg.channels as usize;
    pump.preview = Some(preview_worker);
    pump.set_preview(**preview.load());
    pump.prefill(prebuffer_frames);

    // VOXTRIX: start the neural conversion worker/link. If startup itself
    // fails, keep the voice path fail-closed (silence) and record the cause.
    if let Some(prewarmed) = prewarmed_link {
        pump.attach_neural(prewarmed);
    } else if let Some(neural_cfg) = config.neural.clone() {
        match NeuralLink::start(neural_cfg) {
            Ok(link) => pump.attach_neural(link),
            Err(e) => {
                pump.enable_neural_failclosed();
                if let Ok(mut le) = last_error.lock() {
                    if le.is_none() {
                        *le = Some(format!("neural conversion unavailable: {e}"));
                    }
                }
            }
        }
    }

    // Fully ready only now: streams live, pump built, buffer primed.
    telemetry.set_state(EngineState::Running);
    if let Some(rt) = &ready_tx {
        let _ = rt.send(Ok("started".into()));
    }

    // monitor open results arrive here from worker threads
    let (mon_tx, mon_rx) = channel::<MonitorOpenResult>();
    // desired monitor config — gains/mute live-update without stream rebuild
    let mut mon_cfg = MonitorConfig::default();
    // handle to the parked monitor-stream worker (its stream never moves)
    let mut mon_handle: Option<MonitorHandle> = None;
    let mut monitor_generation = 0;
    let mut device_failed = false;
    telemetry.set_monitor_state(MonitorState::Disabled);

    while !stop.load(Ordering::Relaxed) {
        let code = telemetry.error_code.load(Ordering::Acquire);
        if matches!(code, 1 | 2) {
            let stream = if code == 1 { "Capture" } else { "Output" };
            *last_error.lock().unwrap() = Some(format!(
                "{stream} device stream failed. Check Routing, then restart the engine."
            ));
            device_failed = true;
            break;
        }
        if pump
            .mon
            .as_ref()
            .is_some_and(|branch| branch.fault.load(Ordering::Acquire))
        {
            pump.detach_monitor();
            if let Some(handle) = mon_handle.take() {
                detach_monitor_handle(handle);
            }
            telemetry.set_monitor_error(
                mon_cfg.device.clone().unwrap_or_default(),
                Some("Monitor stream failed. Reopen the selected monitor device.".into()),
            );
            telemetry.set_monitor_state(MonitorState::Error);
        }
        let selection = **preview.load();
        if selection != pump.preview_config {
            pump.set_preview(selection);
        }
        // Cap command work per turn so an active UI cannot starve PCM.
        for _ in 0..16 {
            let Ok(cmd) = cmd_rx.try_recv() else { break };
            if let EngineCommand::SetMonitor(cfg) = cmd {
                apply_monitor_cmd(
                    cfg,
                    &mut mon_cfg,
                    &mut pump,
                    &telemetry,
                    &mon_tx,
                    &mut mon_handle,
                    &mut monitor_generation,
                );
            } else {
                dispatch(cmd, &mut pump, &telemetry);
            }
        }

        // 2) pick up finished monitor-open results (non-blocking)
        for _ in 0..16 {
            let Ok((generation, res)) = mon_rx.try_recv() else {
                break;
            };
            if mon_handle
                .as_ref()
                .is_none_or(|handle| handle.generation != generation)
            {
                continue;
            }
            match res {
                Ok((branch, format)) => {
                    let dev_name = mon_cfg.device.clone().unwrap_or_default();
                    pump.attach_monitor(branch);
                    telemetry
                        .truth
                        .monitor_format
                        .store(format, Ordering::Relaxed);
                    pump.set_monitor_cfg(mon_cfg.clone());
                    telemetry.set_monitor_device(dev_name);
                    telemetry.set_monitor_state(MonitorState::Active);
                }
                Err(e) => {
                    telemetry
                        .set_monitor_error(mon_cfg.device.clone().unwrap_or_default(), Some(e));
                    telemetry.set_monitor_state(MonitorState::Error);
                }
            }
        }

        if !pump.tick() {
            // nothing to do: wait for input or a command.
            // FIX (v0.1.1): a command returned by recv_timeout was previously
            // DISCARDED — commands sent while the pump idled were silently
            // lost. Now we dispatch it like any other.
            match cmd_rx.recv_timeout(Duration::from_millis(2)) {
                Ok(EngineCommand::SetMonitor(cfg)) => apply_monitor_cmd(
                    cfg,
                    &mut mon_cfg,
                    &mut pump,
                    &telemetry,
                    &mon_tx,
                    &mut mon_handle,
                    &mut monitor_generation,
                ),
                Ok(cmd) => dispatch(cmd, &mut pump, &telemetry),
                Err(_) => {}
            }
        }
    }

    if let Some(h) = mon_handle.take() {
        stop_monitor_handle(h);
    }
    telemetry.preview.clear();
    telemetry.set_state(if device_failed {
        EngineState::Failed
    } else {
        EngineState::Idle
    });
}

/// Route a SetMonitor command: enable/device-change => async open on a worker
/// thread (never blocks the pump); gain/mute => live-update the attached
/// branch; disable => detach.
fn apply_monitor_cmd(
    cfg: MonitorConfig,
    mon_cfg: &mut MonitorConfig,
    pump: &mut Pump,
    telemetry: &Arc<SharedTelemetry>,
    mon_tx: &Sender<MonitorOpenResult>,
    mon_handle: &mut Option<MonitorHandle>,
    generation: &mut u64,
) {
    // device None is a first-class selection: the worker resolves it to the
    // system default output (device::find_output(None)), matching what the
    // UI offers as "System default". Gating activation on device.is_some()
    // here silently disabled monitoring for exactly that default choice.
    let wants_active = cfg.enabled;
    let device_changed = cfg.device != mon_cfg.device;

    if !wants_active {
        pump.detach_monitor();
        if let Some(h) = mon_handle.take() {
            detach_monitor_handle(h);
        }
        *mon_cfg = MonitorConfig {
            enabled: false,
            device: cfg.device,
            gain_db: cfg.gain_db,
            muted: cfg.muted,
        };
        pump.set_monitor_cfg(mon_cfg.clone());
        telemetry.set_monitor_state(MonitorState::Disabled);
        return;
    }

    // track the desired config immediately so late-arriving opens attach
    // correctly and device-change detection stays stable
    *mon_cfg = cfg.clone();

    if device_changed
        || !matches!(
            telemetry.monitor_state(),
            MonitorState::Active | MonitorState::Opening
        )
    {
        // stop any existing/pending worker first
        pump.detach_monitor();
        if let Some(h) = mon_handle.take() {
            detach_monitor_handle(h);
        }
        telemetry.set_monitor_state(MonitorState::Opening);
        telemetry.set_monitor_device(cfg.device.clone().unwrap_or_default());
        *generation = generation.wrapping_add(1);
        match spawn_monitor_worker(
            cfg.device.clone(),
            telemetry.clone(),
            mon_tx.clone(),
            *generation,
            cfg.gain_db,
        ) {
            Ok(h) => *mon_handle = Some(h),
            Err(e) => {
                telemetry.set_monitor_error(cfg.device.clone().unwrap_or_default(), Some(e));
                telemetry.set_monitor_state(MonitorState::Error);
            }
        }
    } else {
        // same device, already active: just update gain/mute live
        pump.set_monitor_cfg(cfg);
    }
}

fn estimate_latency_ms(
    in_fill: usize,
    mid_fill: usize,
    out_fill: usize,
    in_rate: u32,
    out_rate: u32,
    in_delay: usize,
    out_delay: usize,
) -> f32 {
    let in_ms = in_fill as f32 / in_rate as f32 * 1000.0;
    let mid_ms = mid_fill as f32 / INTERNAL_RATE as f32 * 1000.0;
    let out_ms = (out_fill as f32 / 2.0) / out_rate as f32 * 1000.0;
    let res_ms = (in_delay + out_delay) as f32 / INTERNAL_RATE as f32 * 1000.0;
    in_ms + mid_ms + out_ms + res_ms
}
