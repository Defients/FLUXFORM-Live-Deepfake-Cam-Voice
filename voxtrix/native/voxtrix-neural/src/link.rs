use crate::ipc::{self, EventHandle, IpcResult, SharedMap};
use ringbuf::traits::{Consumer, Observer, Producer, Split};
use ringbuf::{HeapCons, HeapProd, HeapRb};
use serde::Serialize;
use serde_json::json;
use std::fs::File;
use std::path::PathBuf;
use std::process::{Child, Command, Stdio};
use std::sync::atomic::{AtomicBool, AtomicU32, AtomicU64, Ordering};
use std::sync::{Arc, Mutex};
use std::thread::{self, JoinHandle};
use std::time::{Duration, Instant};

#[cfg(windows)]
use std::os::windows::process::CommandExt;
#[cfg(windows)]
use windows_sys::Win32::System::Threading::CREATE_NO_WINDOW;

#[derive(Clone, Debug)]
pub struct NeuralConfig {
    pub python: PathBuf,
    pub worker: PathBuf,
    pub core: PathBuf,
    pub model: PathBuf,
    pub index: Option<PathBuf>,
    pub sample_rate: u32,
    pub block_ms: f32,
    pub crossfade_ms: f32,
    pub extra_ms: f32,
    pub pitch: f32,
    pub formant: f32,
    pub index_rate: f32,
    pub rms_mix: f32,
    pub threshold: f32,
    pub f0_method: u32,
    pub seed: i32,
    /// Output silence prebuffer in inference blocks. Two blocks mirrors the
    /// proven RVC realtime bridge behavior and covers inference/scheduling time.
    pub latency_blocks: usize,
}

impl Default for NeuralConfig {
    fn default() -> Self {
        Self {
            python: PathBuf::new(),
            worker: PathBuf::new(),
            core: PathBuf::new(),
            model: PathBuf::new(),
            index: None,
            sample_rate: 48000,
            block_ms: 130.0,
            crossfade_ms: 80.0,
            extra_ms: 2000.0,
            pitch: 0.0,
            formant: 0.0,
            index_rate: 0.0,
            rms_mix: 0.5,
            threshold: -60.0,
            f0_method: 0,
            seed: 1337,
            latency_blocks: 2,
        }
    }
}

impl NeuralConfig {
    pub fn block_frames(&self) -> usize {
        let zc = (self.sample_rate / 100).max(1) as f32;
        ((self.block_ms / 1000.0 * self.sample_rate as f32 / zc).round() * zc) as usize
    }
}

#[derive(Debug)]
pub struct NeuralStats {
    state: AtomicU32,
    pub input_drops: AtomicU64,
    pub output_drops: AtomicU64,
    pub output_underruns: AtomicU64,
    pub converted_blocks: AtomicU64,
    pub last_infer_us: AtomicU32,
    /// supervisor restarts after unexpected worker death (bounded, backoff)
    pub worker_restarts: AtomicU64,
    /// current model-load stage reported by the worker (1..=LOAD_STEPS), 0 when unknown
    pub load_step: AtomicU32,
    last_error: Mutex<Option<String>>,
}

/// Number of worker load stages reported as "n/LOAD_STEPS|message".
pub const LOAD_STEPS: u32 = 4;

/// Parses the stage number from a worker status message such as "2/4|Validating…".
/// Free text without the prefix yields 0 (unknown stage).
pub fn load_step_from_text(text: &str) -> u32 {
    text.split_once('|')
        .and_then(|(stage, _)| stage.split_once('/'))
        .and_then(|(step, total)| {
            let step: u32 = step.trim().parse().ok()?;
            let total: u32 = total.trim().parse().ok()?;
            (total == LOAD_STEPS && (1..=LOAD_STEPS).contains(&step)).then_some(step)
        })
        .unwrap_or(0)
}

#[cfg(test)]
mod load_step_tests {
    use super::load_step_from_text;

    #[test]
    fn parses_stage_prefix_and_rejects_free_text() {
        assert_eq!(load_step_from_text("1/4|Loading Python and CUDA"), 1);
        assert_eq!(load_step_from_text("4/4|Ready (actual CF 80 ms)"), 4);
        assert_eq!(load_step_from_text("Loading Python and CUDA"), 0);
        assert_eq!(load_step_from_text("5/4|out of range"), 0);
        assert_eq!(load_step_from_text("2/3|wrong total"), 0);
        assert_eq!(load_step_from_text("x/4|bad step"), 0);
    }
}

impl NeuralStats {
    fn new() -> Self {
        Self {
            state: AtomicU32::new(0),
            input_drops: AtomicU64::new(0),
            output_drops: AtomicU64::new(0),
            output_underruns: AtomicU64::new(0),
            converted_blocks: AtomicU64::new(0),
            last_infer_us: AtomicU32::new(0),
            worker_restarts: AtomicU64::new(0),
            load_step: AtomicU32::new(0),
            last_error: Mutex::new(None),
        }
    }
    fn set_state(&self, state: u32) { self.state.store(state, Ordering::Release); }
    fn set_error(&self, message: String) {
        if let Ok(mut error) = self.last_error.lock() { *error = Some(message); }
        self.set_state(2);
    }
    pub fn snapshot(&self) -> NeuralStatus {
        NeuralStatus {
            state: self.state.load(Ordering::Acquire),
            input_drops: self.input_drops.load(Ordering::Relaxed),
            output_drops: self.output_drops.load(Ordering::Relaxed),
            output_underruns: self.output_underruns.load(Ordering::Relaxed),
            converted_blocks: self.converted_blocks.load(Ordering::Relaxed),
            last_infer_ms: self.last_infer_us.load(Ordering::Relaxed) as f32 / 1000.0,
            worker_restarts: self.worker_restarts.load(Ordering::Relaxed),
            load_step: self.load_step.load(Ordering::Relaxed),
            error: self.last_error.lock().ok().and_then(|e| e.clone()),
        }
    }
}

/// Live voice parameters. Updated atomically; the bridge thread reads them
/// at every block boundary, so retunes never tear mid-block.
#[derive(Clone, Copy, Debug)]
pub struct VoiceParams {
    pub pitch: f32,
    pub formant: f32,
    pub index_rate: f32,
    pub rms_mix: f32,
    pub threshold: f32,
    pub f0_method: u32,
}

pub struct SharedVoiceParams {
    pitch: AtomicU32,
    formant: AtomicU32,
    index_rate: AtomicU32,
    rms_mix: AtomicU32,
    threshold: AtomicU32,
    f0_method: AtomicU32,
}

impl SharedVoiceParams {
    fn new(p: VoiceParams) -> Self {
        Self {
            pitch: AtomicU32::new(p.pitch.to_bits()),
            formant: AtomicU32::new(p.formant.to_bits()),
            index_rate: AtomicU32::new(p.index_rate.to_bits()),
            rms_mix: AtomicU32::new(p.rms_mix.to_bits()),
            threshold: AtomicU32::new(p.threshold.to_bits()),
            f0_method: AtomicU32::new(p.f0_method),
        }
    }
    fn load(&self) -> VoiceParams {
        VoiceParams {
            pitch: f32::from_bits(self.pitch.load(Ordering::Relaxed)),
            formant: f32::from_bits(self.formant.load(Ordering::Relaxed)),
            index_rate: f32::from_bits(self.index_rate.load(Ordering::Relaxed)),
            rms_mix: f32::from_bits(self.rms_mix.load(Ordering::Relaxed)),
            threshold: f32::from_bits(self.threshold.load(Ordering::Relaxed)),
            f0_method: self.f0_method.load(Ordering::Relaxed),
        }
    }
    fn store(&self, p: VoiceParams) {
        self.pitch.store(p.pitch.to_bits(), Ordering::Relaxed);
        self.formant.store(p.formant.to_bits(), Ordering::Relaxed);
        self.index_rate.store(p.index_rate.to_bits(), Ordering::Relaxed);
        self.rms_mix.store(p.rms_mix.to_bits(), Ordering::Relaxed);
        self.threshold.store(p.threshold.to_bits(), Ordering::Relaxed);
        self.f0_method.store(p.f0_method, Ordering::Relaxed);
    }
}

impl NeuralConfig {
    pub fn voice_params(&self) -> VoiceParams {
        VoiceParams {
            pitch: self.pitch,
            formant: self.formant,
            index_rate: self.index_rate,
            rms_mix: self.rms_mix,
            threshold: self.threshold,
            f0_method: self.f0_method,
        }
    }
}

#[derive(Clone, Debug, Serialize)]
pub struct NeuralStatus {
    /// 0 starting, 1 ready, 2 failed, 3 stopped
    pub state: u32,
    pub input_drops: u64,
    pub output_drops: u64,
    pub output_underruns: u64,
    pub converted_blocks: u64,
    pub last_infer_ms: f32,
    pub worker_restarts: u64,
    pub load_step: u32,
    pub error: Option<String>,
}

pub struct NeuralLink {
    input_prod: HeapProd<f32>,
    output_cons: HeapCons<f32>,
    stats: Arc<NeuralStats>,
    stop: Arc<AtomicBool>,
    join: Option<JoinHandle<()>>,
    block_frames: usize,
    latency_frames: usize,
    voice: Arc<SharedVoiceParams>,
}

impl NeuralLink {
    pub fn start(config: NeuralConfig) -> IpcResult<Self> {
        if config.python.as_os_str().is_empty() || config.worker.as_os_str().is_empty() || config.core.as_os_str().is_empty() || config.model.as_os_str().is_empty() {
            return Err("neural config requires python, worker, core, and model paths".into());
        }
        let block_frames = config.block_frames();
        if block_frames == 0 || block_frames > ipc::MAX_FRAMES {
            return Err("invalid neural block frame count".into());
        }
        let latency_frames = block_frames * config.latency_blocks.max(1);
        let capacity = (config.sample_rate as usize * 2).max(latency_frames * 3 + block_frames * 2);
        let (input_prod, input_cons) = HeapRb::<f32>::new(capacity).split();
        let (mut output_prod, output_cons) = HeapRb::<f32>::new(capacity).split();
        let zeros = [0.0f32; 4096];
        let mut remaining = latency_frames;
        while remaining > 0 {
            let n = remaining.min(zeros.len());
            let pushed = output_prod.push_slice(&zeros[..n]);
            if pushed == 0 { break; }
            remaining -= pushed;
        }

        let stats = Arc::new(NeuralStats::new());
        let stop = Arc::new(AtomicBool::new(false));
        let voice = Arc::new(SharedVoiceParams::new(config.voice_params()));
        let thread_config = config.clone();
        let thread_stats = stats.clone();
        let thread_stop = stop.clone();
        let thread_voice = voice.clone();
        let join = thread::Builder::new()
            .name("voxtrix-neural-bridge".into())
            .spawn(move || {
                if let Err(error) = bridge_main(thread_config, input_cons, output_prod, thread_stats.clone(), thread_stop, thread_voice) {
                    thread_stats.set_error(error.to_string());
                }
            })?;
        Ok(Self {
            input_prod,
            output_cons,
            stats,
            stop,
            join: Some(join),
            block_frames,
            latency_frames,
            voice,
        })
    }

    /// Update voice parameters live. Takes effect at the next conversion
    /// block boundary; never tears mid-block and never requires a restart.
    pub fn set_voice(&self, params: VoiceParams) {
        self.voice.store(params);
    }

    pub fn voice(&self) -> VoiceParams {
        self.voice.load()
    }

    pub fn block_frames(&self) -> usize { self.block_frames }
    pub fn latency_frames(&self) -> usize { self.latency_frames }
    pub fn stats(&self) -> NeuralStatus { self.stats.snapshot() }

    pub fn wait_ready(&self, timeout: Duration) -> bool {
        let started = Instant::now();
        while started.elapsed() < timeout {
            match self.stats.state.load(Ordering::Acquire) {
                1 => return true,
                2 | 3 => return false,
                _ => thread::sleep(Duration::from_millis(25)),
            }
        }
        false
    }

    /// Push mono internal-rate input. Returns the number of accepted frames.
    pub fn push_input(&mut self, input: &[f32]) -> usize {
        let pushed = self.input_prod.push_slice(input);
        let missing = (input.len() - pushed) as u64;
        if missing != 0 { self.stats.input_drops.fetch_add(missing, Ordering::Relaxed); }
        pushed
    }

    /// Pop converted mono output. Missing frames are zero-filled and counted;
    /// raw input is never substituted here.
    pub fn pop_output(&mut self, output: &mut [f32]) -> usize {
        let popped = self.output_cons.pop_slice(output);
        if popped < output.len() {
            output[popped..].fill(0.0);
            self.stats.output_underruns.fetch_add(1, Ordering::Relaxed);
        }
        popped
    }

    pub fn shutdown(&mut self) {
        self.stop.store(true, Ordering::Release);
        if let Some(join) = self.join.take() {
            let _ = join.join();
        }
        self.stats.set_state(3);
    }
}

impl Drop for NeuralLink {
    fn drop(&mut self) { self.shutdown(); }
}

fn write_request(
    shared: &SharedMap,
    sequence: u32,
    frames: usize,
    sample_rate: u32,
    voice: VoiceParams,
    input: &[f32],
) {
    shared.write_u32(12, sequence);
    shared.write_u32(20, frames as u32);
    shared.write_u32(24, sample_rate);
    shared.write_f32(32, voice.pitch);
    shared.write_f32(36, voice.formant);
    shared.write_f32(40, voice.index_rate);
    shared.write_f32(44, voice.rms_mix);
    shared.write_f32(48, voice.threshold);
    shared.write_u32(64, voice.f0_method);
    shared.write_audio(ipc::INPUT_OFFSET, input);
}

fn spawn_worker(
    config: &NeuralConfig,
    map_name: &str,
    request_name: &str,
    response_name: &str,
    config_path: &PathBuf,
    log_path: &PathBuf,
) -> IpcResult<Child> {
    let log_file = File::create(log_path)?;
    let mut command = Command::new(&config.python);
    command
        .arg("-I")
        .arg(&config.worker)
        .arg("--map").arg(map_name)
        .arg("--request").arg(request_name)
        .arg("--response").arg(response_name)
        .arg("--config").arg(config_path)
        .stdout(Stdio::from(log_file.try_clone()?))
        .stderr(Stdio::from(log_file));
    #[cfg(windows)]
    command.creation_flags(CREATE_NO_WINDOW);
    Ok(command.spawn()?)
}

/// One worker lifecycle: spawn, await readiness, convert until failure or
/// stop. Returns Ok(()) only on a clean shutdown request; any worker-side
/// failure is Err so the supervisor can decide on a restart.
#[allow(clippy::too_many_arguments)]
fn run_worker_session(
    config: &NeuralConfig,
    shared: &SharedMap,
    request: &EventHandle,
    response: &EventHandle,
    config_path: &PathBuf,
    log_path: &PathBuf,
    map_name: &str,
    request_name: &str,
    response_name: &str,
    input_cons: &mut HeapCons<f32>,
    output_prod: &mut HeapProd<f32>,
    stats: &Arc<NeuralStats>,
    stop: &Arc<AtomicBool>,
    voice: &Arc<SharedVoiceParams>,
    sequence: &mut u32,
) -> IpcResult<()> {
    // never trust stale status bytes from a previous (possibly dead) worker:
    // the readiness wait must observe this process's lifecycle only.
    shared.write_i32(8, 0);
    let mut child = spawn_worker(config, map_name, request_name, response_name, config_path, log_path)?;

    let load_start = Instant::now();
    let mut ready = false;
    while load_start.elapsed() < Duration::from_secs(180) && !stop.load(Ordering::Acquire) {
        let status = shared.read_i32(8);
        if status == ipc::STATUS_READY {
            ready = true;
            break;
        }
        if status == ipc::STATUS_LOADING {
            stats.load_step.store(load_step_from_text(&shared.status_text()), Ordering::Relaxed);
        }
        if status < 0 && status != ipc::STATUS_STOP {
            let _ = child.kill();
            return Err(format!("worker error: {}", shared.status_text()).into());
        }
        if let Some(exit) = child.try_wait()? {
            return Err(format!("worker exited before readiness: {exit}; log {}", log_path.display()).into());
        }
        thread::sleep(Duration::from_millis(40));
    }
    if !ready {
        let _ = child.kill();
        return Err("worker readiness timeout or shutdown".into());
    }
    stats.set_state(1);

    // discard input audio captured while the worker was unavailable: the
    // stream resumes from live input, never a stale replay.
    while input_cons.try_pop().is_some() {}

    let block_frames = config.block_frames();
    let mut input = vec![0.0f32; block_frames];
    let mut output = vec![0.0f32; block_frames];
    while !stop.load(Ordering::Acquire) {
        if input_cons.occupied_len() < block_frames {
            thread::sleep(Duration::from_millis(1));
            continue;
        }
        let popped = input_cons.pop_slice(&mut input);
        if popped != block_frames {
            continue;
        }
        *sequence = sequence.wrapping_add(1);
        write_request(shared, *sequence, block_frames, config.sample_rate, voice.load(), &input);
        request.set()?;
        let timeout = 5000.max((config.block_ms * 8.0) as u32);
        let wait = response.wait(timeout);
        if wait != 0 {
            let _ = child.kill();
            return Err(format!("worker response wait failed or timed out: {wait}").into());
        }
        if shared.read_u32(16) != *sequence {
            stats.output_drops.fetch_add(1, Ordering::Relaxed);
            continue;
        }
        let status = shared.read_i32(8);
        if status < 0 {
            let _ = child.kill();
            return Err(format!("worker inference error: {}", shared.status_text()).into());
        }
        stats.last_infer_us.store((shared.read_f32(56) * 1000.0) as u32, Ordering::Relaxed);
        shared.read_audio(ipc::OUTPUT_OFFSET, &mut output);
        let pushed = output_prod.push_slice(&output);
        let missing = (block_frames - pushed) as u64;
        if missing != 0 { stats.output_drops.fetch_add(missing, Ordering::Relaxed); }
        stats.converted_blocks.fetch_add(1, Ordering::Relaxed);
    }

    shared.write_i32(8, ipc::STATUS_STOP);
    let _ = request.set();
    let stop_deadline = Instant::now();
    loop {
        if child.try_wait()?.is_some() { break; }
        if stop_deadline.elapsed() > Duration::from_secs(3) {
            let _ = child.kill();
            break;
        }
        thread::sleep(Duration::from_millis(30));
    }
    Ok(())
}

/// Supervisor: runs worker sessions, restarting after unexpected death with
/// bounded backoff. Fail-closed throughout — restart gaps produce silence via
/// the output underrun path, never raw passthrough. A clean stop request ends
/// the bridge; exhausting restarts fails the link permanently.
fn bridge_main(
    config: NeuralConfig,
    mut input_cons: HeapCons<f32>,
    mut output_prod: HeapProd<f32>,
    stats: Arc<NeuralStats>,
    stop: Arc<AtomicBool>,
    voice: Arc<SharedVoiceParams>,
) -> IpcResult<()> {
    let unique = format!(
        "{}_{}",
        std::process::id(),
        std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH)?.as_millis()
    );
    let map_name = format!(r"Local\VOXTRIX_LINK_{}_map", unique);
    let request_name = format!(r"Local\VOXTRIX_LINK_{}_request", unique);
    let response_name = format!(r"Local\VOXTRIX_LINK_{}_response", unique);
    let shared = SharedMap::create(&map_name)?;
    let request = EventHandle::create(&request_name)?;
    let response = EventHandle::create(&response_name)?;

    let config_dir = std::env::temp_dir().join("voxtrix");
    std::fs::create_dir_all(&config_dir)?;
    let config_path = config_dir.join(format!("link_{}.json", unique));
    let worker_config = json!({
        "rvc_root": config.core,
        "model_path": config.model,
        "index_path": config.index.as_ref().map(|p| p.display().to_string()).unwrap_or_default(),
        "sample_rate": config.sample_rate,
        "block_ms": config.block_ms,
        "crossfade_ms": config.crossfade_ms,
        "extra_ms": config.extra_ms,
        "seed": config.seed,
    });
    std::fs::write(&config_path, serde_json::to_vec_pretty(&worker_config)?)?;
    let log_path = config_dir.join(format!("link_{}.process.log", unique));

    const MAX_RESTARTS: u32 = 3;
    let mut restarts = 0u32;
    let mut sequence = 0u32;
    loop {
        let session = run_worker_session(
            &config, &shared, &request, &response, &config_path, &log_path,
            &map_name, &request_name, &response_name,
            &mut input_cons, &mut output_prod, &stats, &stop, &voice, &mut sequence,
        );
        if stop.load(Ordering::Acquire) || session.is_ok() {
            return session;
        }
        let error = session.unwrap_err();
        if restarts >= MAX_RESTARTS {
            return Err(format!("worker failed permanently after {restarts} restarts: {error}").into());
        }
        restarts += 1;
        stats.worker_restarts.fetch_add(1, Ordering::Relaxed);
        // conversion drops back to "starting" so telemetry honestly reports
        // the reload gap instead of a stale ready state
        stats.set_state(0);
        stats.load_step.store(0, Ordering::Relaxed);
        let backoff = Duration::from_millis(500 * (1u64 << (restarts - 1)));
        let deadline = Instant::now() + backoff;
        while Instant::now() < deadline && !stop.load(Ordering::Acquire) {
            thread::sleep(Duration::from_millis(25));
        }
    }
}
