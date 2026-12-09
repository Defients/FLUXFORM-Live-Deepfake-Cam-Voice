//! voxtrix-host: the single native process owned by the FLUXFORM C# shell.
//!
//! Protocol (ADR-002): JSON-lines on stdin/stdout, protocol_version 1.
//! Audio never crosses this channel — lifecycle, parameters, telemetry only.
//! Commands:
//!   {"cmd":"handshake","protocol_version":1}
//!   {"cmd":"configure", ...neural fields...}
//!   {"cmd":"start","synthetic":bool,"input_device":null,"output_device":null}
//!   {"cmd":"stop"}
//!   {"cmd":"set_voice","pitch":-2.0,"formant":0.0,"index_rate":0.0,
//!     "rms_mix":0.5,"threshold":-60.0,"f0_method":0}
//!   {"cmd":"get_telemetry"}
//!   {"cmd":"ping"}
//!   {"cmd":"shutdown"}
//! Responses: {"type":"ack","cmd":...,"ok":true} or {"type":"error","cmd":...,"message":...}
//! Telemetry:   {"type":"telemetry", ...}

use arc_swap::ArcSwap;
use defreal_audio::engine::{AudioEngine, EngineCommand, EngineConfig, Pump, INTERNAL_RATE};
use defreal_audio::tap_capture::{Tap, TapCapture};
use defreal_audio::telemetry::SharedTelemetry;
use ringbuf::traits::{Consumer, Producer, Split};
use ringbuf::HeapRb;
use serde::Deserialize;
use serde_json::{json, Value};
use std::io::{BufRead, Write};
use std::path::PathBuf;
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::mpsc::{channel, Sender};
use std::sync::Arc;
use std::thread::{self, JoinHandle};
use std::time::{Duration, Instant};
use voxtrix_neural::{NeuralConfig, NeuralLink, VoiceParams};

const PROTOCOL_VERSION: u32 = 1;

#[derive(Clone, Debug, Deserialize)]
struct ConfigureCmd {
    python: String,
    worker: String,
    core: String,
    model: String,
    index: Option<String>,
    sample_rate: Option<u32>,
    block_ms: Option<f32>,
    crossfade_ms: Option<f32>,
    extra_ms: Option<f32>,
    pitch: Option<f32>,
    formant: Option<f32>,
    index_rate: Option<f32>,
    rms_mix: Option<f32>,
    threshold: Option<f32>,
    f0_method: Option<u32>,
    seed: Option<i32>,
    latency_blocks: Option<usize>,
}

impl ConfigureCmd {
    fn into_config(self) -> NeuralConfig {
        NeuralConfig {
            python: PathBuf::from(self.python),
            worker: PathBuf::from(self.worker),
            core: PathBuf::from(self.core),
            model: PathBuf::from(self.model),
            index: self.index.filter(|s| !s.is_empty()).map(PathBuf::from),
            sample_rate: self.sample_rate.unwrap_or(48000),
            block_ms: self.block_ms.unwrap_or(130.0),
            crossfade_ms: self.crossfade_ms.unwrap_or(80.0),
            extra_ms: self.extra_ms.unwrap_or(2000.0),
            pitch: self.pitch.unwrap_or(0.0),
            formant: self.formant.unwrap_or(0.0),
            index_rate: self.index_rate.unwrap_or(0.0),
            rms_mix: self.rms_mix.unwrap_or(0.5),
            threshold: self.threshold.unwrap_or(-60.0),
            f0_method: self.f0_method.unwrap_or(0),
            seed: self.seed.unwrap_or(1337),
            latency_blocks: self.latency_blocks.unwrap_or(2),
        }
    }
}

// ---------------------------------------------------------------------------
// synthetic driver: production Pump + NeuralLink without physical devices.
// Feeds a voice-like harmonic tone at realtime pacing; validates the whole
// conversion path in environments where capture endpoints are unavailable.
// ---------------------------------------------------------------------------

struct SynthDriver {
    stop: Arc<AtomicBool>,
    join: Option<JoinHandle<()>>,
    voice_tx: Sender<VoiceParams>,
    frames: Arc<AtomicU64>,
    params: Arc<ArcSwap<defreal_dsp::ChainParams>>,
}

impl SynthDriver {
    fn start(cfg: Option<NeuralConfig>, telemetry: Arc<SharedTelemetry>, chain: defreal_dsp::ChainParams) -> Result<Self, String> {
        let stop = Arc::new(AtomicBool::new(false));
        let frames = Arc::new(AtomicU64::new(0));
        let (voice_tx, voice_rx) = channel::<VoiceParams>();
        let thread_stop = stop.clone();
        let thread_frames = frames.clone();
        let params = Arc::new(ArcSwap::from_pointee(chain));
        let thread_params = params.clone();
        let join = thread::Builder::new()
            .name("voxtrix-synth".into())
            .spawn(move || {
                let rate = INTERNAL_RATE;
                let (mut in_prod, in_cons) = HeapRb::<f32>::new(rate as usize).split();
                let (out_prod, mut out_cons) = HeapRb::<f32>::new(rate as usize).split();
                let params = thread_params;
                let mut pump = match Pump::new(in_cons, out_prod, rate, rate, 5.0, telemetry, params, 42) {
                    Ok(p) => p,
                    Err(_) => return,
                };
                if let Some(cfg) = cfg {
                    match NeuralLink::start(cfg) {
                        Ok(link) => pump.attach_neural(link),
                        Err(_) => pump.enable_neural_failclosed(),
                    }
                }
                let chunk = 240usize;
                let mut phase = 0.0f32;
                let mut t = 0u64;
                while !thread_stop.load(Ordering::Relaxed) {
                    let iter = Instant::now();
                    while let Ok(v) = voice_rx.try_recv() {
                        pump.set_voice(v);
                    }
                    // voice-like harmonic source with slow vibrato
                    for i in 0..chunk {
                        let time = (t + i as u64) as f32 / rate as f32;
                        let f0 = 130.0 + 18.0 * (2.0 * std::f32::consts::PI * 0.4 * time).sin();
                        phase += 2.0 * std::f32::consts::PI * f0 / rate as f32;
                        let gate = (0.25 * time).sin() > -0.7; // mostly voiced, brief gaps
                        let s = if gate {
                            0.22 * phase.sin()
                                + 0.11 * (2.0 * phase).sin()
                                + 0.05 * (3.0 * phase).sin()
                        } else {
                            0.0
                        };
                        while in_prod.try_push(s).is_err() {
                            pump.tick();
                        }
                    }
                    t += chunk as u64;
                    pump.tick();
                    while out_cons.try_pop().is_some() {}
                    thread_frames.fetch_add(chunk as u64, Ordering::Relaxed);
                    let elapsed = iter.elapsed();
                    if elapsed < Duration::from_millis(5) {
                        std::thread::sleep(Duration::from_millis(5) - elapsed);
                    }
                }
            })
            .map_err(|e| format!("synthetic driver spawn: {e}"))?;
        Ok(Self { stop, join: Some(join), voice_tx, frames, params })
    }

    fn set_voice(&self, v: VoiceParams) {
        let _ = self.voice_tx.send(v);
    }
}

impl Drop for SynthDriver {
    fn drop(&mut self) {
        self.stop.store(true, Ordering::Relaxed);
        if let Some(j) = self.join.take() {
            let _ = j.join();
        }
    }
}

// ---------------------------------------------------------------------------
// host state machine
// ---------------------------------------------------------------------------

enum Mode {
    Real(AudioEngine),
    Synth(SynthDriver),
}

struct Host {
    config: Option<NeuralConfig>,
    mode: Option<Mode>,
    telemetry: Arc<SharedTelemetry>,
    started_at: Option<Instant>,
    synth_frames: Option<Arc<AtomicU64>>,
    chain: defreal_dsp::ChainParams,
    resonant_mode: defreal_dsp::contract::ResonantMode,
    chain_revision: u64,
    monitor: defreal_audio::engine::MonitorConfig,
    preview: defreal_audio::opuscope::PreviewConfig,
    tap_capture: TapCapture,
}

impl Host {
    fn new() -> Self {
        Self {
            config: None,
            mode: None,
            telemetry: Arc::new(SharedTelemetry::new()),
            started_at: None,
            synth_frames: None,
            chain: defreal_dsp::ChainParams::default(),
            resonant_mode: defreal_dsp::contract::ResonantMode::Legacy,
            chain_revision: 0,
            monitor: defreal_audio::engine::MonitorConfig::default(),
            preview: defreal_audio::opuscope::PreviewConfig::default(),
            tap_capture: TapCapture::default(),
        }
    }

    fn voice_params(&self) -> VoiceParams {
        self.config.as_ref().map(|c| c.voice_params()).unwrap_or(VoiceParams {
            pitch: 0.0, formant: 0.0, index_rate: 0.0,
            rms_mix: 0.5, threshold: -60.0, f0_method: 0,
        })
    }

    fn stop(&mut self) {
        if let Some(mode) = self.mode.take() {
            match mode {
                Mode::Real(mut engine) => engine.stop(),
                Mode::Synth(driver) => drop(driver),
            }
        }
        self.started_at = None;
        self.synth_frames = None;
        self.telemetry = Arc::new(SharedTelemetry::new());
    }

    fn published_chain(&self) -> defreal_dsp::ChainParams {
        defreal_dsp::contract::publish_for_mode(&self.chain, self.resonant_mode)
    }

    fn push_chain(&self) {
        let published = self.published_chain();
        match self.mode.as_ref() {
            Some(Mode::Real(engine)) => engine.set_params(published),
            Some(Mode::Synth(driver)) => driver.params.store(Arc::new(published)),
            None => {}
        }
    }

    fn commit_chain(&mut self, params: defreal_dsp::ChainParams, mode: defreal_dsp::contract::ResonantMode) {
        let changed = mode != self.resonant_mode
            || serde_json::to_value(&self.chain).ok() != serde_json::to_value(&params).ok();
        self.chain = params;
        self.resonant_mode = mode;
        if changed {
            self.chain_revision = self.chain_revision.saturating_add(1);
        }
        self.push_chain();
    }

    fn chain_message(&self, extra: Value) -> Value {
        let mut body = defreal_dsp::contract::state_json(&self.chain, self.resonant_mode, self.chain_revision);
        if let (Some(obj), Some(extra)) = (body.as_object_mut(), extra.as_object()) {
            for (key, value) in extra {
                obj.insert(key.clone(), value.clone());
            }
        }
        body
    }

    fn start(&mut self, synthetic: bool, acoustic_only: bool, input_device: Option<String>, output_device: Option<String>) -> Result<(), String> {
        if self.mode.is_some() {
            return Err("already running; stop first".into());
        }
        if acoustic_only {
            self.resonant_mode = defreal_dsp::contract::ResonantMode::Acoustic;
        }
        let acoustic = self.resonant_mode == defreal_dsp::contract::ResonantMode::Acoustic;
        let published = self.published_chain();
        if synthetic {
            let neural = if acoustic { None } else { Some(self.config.clone().ok_or("configure required before start")?) };
            let driver = SynthDriver::start(neural, self.telemetry.clone(), published)?;
            self.synth_frames = Some(driver.frames.clone());
            self.mode = Some(Mode::Synth(driver));
        } else {
            let neural = if acoustic {
                None
            } else {
                Some(self.config.clone().ok_or("configure required before start")?)
            };
            let mut engine = AudioEngine::new();
            self.telemetry = engine.telemetry();
            engine.set_params(published);
            engine.set_preview(self.preview);
            engine.start(EngineConfig {
                input_device,
                output_device,
                neural,
                ..EngineConfig::default()
            }).map_err(|e| format!("engine start: {e}"))?;
            if self.monitor.enabled {
                let _ = engine.send(EngineCommand::SetMonitor(self.monitor.clone()));
            }
            self.mode = Some(Mode::Real(engine));
        }
        self.started_at = Some(Instant::now());
        Ok(())
    }

    fn set_voice(&mut self, v: VoiceParams) -> Result<(), String> {
        if let Some(cfg) = self.config.as_mut() {
            cfg.pitch = v.pitch;
            cfg.formant = v.formant;
            cfg.index_rate = v.index_rate;
            cfg.rms_mix = v.rms_mix;
            cfg.threshold = v.threshold;
            cfg.f0_method = v.f0_method;
        }
        match self.mode.as_mut() {
            Some(Mode::Real(engine)) => engine
                .send(EngineCommand::SetVoice(v))
                .map_err(|e| format!("voice command: {e}")),
            Some(Mode::Synth(driver)) => {
                driver.set_voice(v);
                Ok(())
            }
            None => Ok(()), // stored in config; applies on next start
        }
    }

    /// Validated partial chain update. The caller emits the returned document,
    /// which includes the accepted revision and the canonical state. A rejected
    /// or empty patch returns Err and does not bump the revision.
    fn set_chain(&mut self, msg: &Value) -> Result<Value, String> {
        let update = defreal_dsp::contract::apply_patch(&self.chain, self.resonant_mode, msg)?;
        self.commit_chain(update.params, update.mode);
        Ok(self.chain_message(json!({
            "type": "ack",
            "cmd": "set_chain",
            "ok": true,
            "changed": update.changed,
            "rejected": update.rejected,
            "clamped": update.clamped,
            "unsupported": update.unsupported,
        })))
    }

    fn apply_named(&mut self, id: &str) -> Result<Value, String> {
        let params = defreal_dsp::contract::find_profile(id)
            .ok_or_else(|| format!("unknown acoustic profile '{id}'"))?;
        let installed = defreal_dsp::contract::install_preset(&self.chain, params);
        self.commit_chain(installed, self.resonant_mode);
        Ok(self.chain_message(json!({
            "type": "ack",
            "cmd": "apply_profile",
            "ok": true,
            "changed": true,
            "profile": id,
        })))
    }

    fn apply_preset_document(&mut self, document: &Value) -> Result<Value, String> {
        let unsupported = defreal_dsp::contract::unknown_preset_keys(document);
        let preset = defreal_dsp::contract::preset_from_value(document)?;
        let installed = defreal_dsp::contract::install_preset(&self.chain, preset.params);
        self.commit_chain(installed, self.resonant_mode);
        Ok(self.chain_message(json!({
            "type": "ack",
            "cmd": "apply_preset",
            "ok": true,
            "changed": true,
            "name": preset.name,
            "factory": preset.factory,
            "unsupported": unsupported,
        })))
    }

    fn reset_acoustics(&mut self) -> Value {
        let fresh = defreal_dsp::contract::install_preset(&self.chain, defreal_dsp::ChainParams::default());
        self.commit_chain(fresh, self.resonant_mode);
        self.chain_message(json!({
            "type": "ack",
            "cmd": "reset_acoustics",
            "ok": true,
            "changed": true,
        }))
    }

    fn set_preview(&mut self, msg: &Value) -> Result<(), String> {
        let current = self.preview;
        let bitrate = msg.get("bitrate").and_then(|v| v.as_u64()).map(|v| v as u32).unwrap_or(current.bitrate);
        let tap = match msg.get("tap").and_then(|v| v.as_str()).unwrap_or("") {
            "raw" => defreal_audio::opuscope::MonitorTap::Raw,
            "baseline" => defreal_audio::opuscope::MonitorTap::Baseline,
            "mastered" => defreal_audio::opuscope::MonitorTap::Mastered,
            "remote" => defreal_audio::opuscope::MonitorTap::Remote,
            "delta" => defreal_audio::opuscope::MonitorTap::Delta,
            "direct" => defreal_audio::opuscope::MonitorTap::Direct,
            "" => current.tap,
            other => return Err(format!("unknown codec preview tap '{other}'")),
        };
        self.preview = defreal_audio::opuscope::PreviewConfig {
            enabled: msg.get("enabled").and_then(|v| v.as_bool()).unwrap_or(current.enabled),
            bitrate,
            mono: msg.get("mono").and_then(|v| v.as_bool()).unwrap_or(current.mono),
            encode_baseline: msg.get("encode_baseline").and_then(|v| v.as_bool()).unwrap_or(current.encode_baseline),
            tap,
            spectrum: msg.get("spectrum").and_then(|v| v.as_bool()).unwrap_or(current.spectrum),
        }
        .validated();
        if let Some(Mode::Real(engine)) = self.mode.as_ref() {
            engine.set_preview(self.preview);
        }
        Ok(())
    }

    fn set_monitor(&mut self, msg: &Value) -> Result<(), String> {
        let cur = self.monitor.clone();
        self.monitor = defreal_audio::engine::MonitorConfig {
            enabled: msg.get("enabled").and_then(|x| x.as_bool()).unwrap_or(cur.enabled),
            device: msg.get("device").and_then(|x| x.as_str()).map(|s| s.to_string()).or(cur.device),
            gain_db: numf(msg, "gain_db", cur.gain_db),
            muted: msg.get("muted").and_then(|x| x.as_bool()).unwrap_or(cur.muted),
        };
        match self.mode.as_mut() {
            Some(Mode::Real(engine)) => engine
                .send(EngineCommand::SetMonitor(self.monitor.clone()))
                .map_err(|e| format!("monitor command: {e}")),
            Some(Mode::Synth(_)) => Err("monitor output requires realtime mode (synthetic discards audio)".into()),
            None => Ok(()), // stored; applied on next realtime start
        }
    }

    fn sync_click(&mut self, armed: bool) -> Result<(), String> {
        match self.mode.as_mut() {
            Some(Mode::Real(engine)) => engine
                .send(EngineCommand::SyncClick(armed))
                .map_err(|e| format!("sync click command: {e}")),
            Some(Mode::Synth(_)) => Err("sync click requires realtime mode (synthetic discards audio)".into()),
            None => Err("voice engine is not running".into()),
        }
    }

    fn start_tap(&mut self, tap: Tap, path: PathBuf) -> Result<(), String> {
        let voice = self.voice_params();
        match self.mode.as_mut() {
            Some(Mode::Real(engine)) => {
                let metadata = json!({
                    "source": "voxtrix-host",
                    "protocol_version": PROTOCOL_VERSION,
                    "tap": tap,
                    "voice": {
                        "pitch": voice.pitch,
                        "formant": voice.formant,
                        "index_rate": voice.index_rate,
                        "rms_mix": voice.rms_mix,
                        "threshold": voice.threshold,
                        "f0_method": voice.f0_method,
                    },
                });
                let writer = self.tap_capture.start(tap, path, INTERNAL_RATE, 2, metadata)?;
                engine.send(EngineCommand::ExportTap(writer))
                    .map_err(|e| format!("tap export command: {e}"))
            }
            Some(Mode::Synth(_)) => Err("local A/B capture requires realtime mode (synthetic discards audio)".into()),
            None => Err("voice engine is not running".into()),
        }
    }

    fn cancel_tap(&mut self) {
        self.tap_capture.cancel();
    }

    fn tap_status_json(&self) -> Value {
        let status = self.tap_capture.status();
        json!({
            "type": "tap_status",
            "cmd": "tap_status",
            "state": status.state,
            "frames": status.frames,
            "detail": status.detail,
        })
    }

    fn telemetry_json(&self) -> Value {
        let tel = &self.telemetry;
        let neural_state = tel.neural_state.load(Ordering::Relaxed);
        json!({
            "type": "telemetry",
            "protocol_version": PROTOCOL_VERSION,
            "running": self.mode.is_some(),
            "mode": match self.mode {
                Some(Mode::Real(_)) => "realtime",
                Some(Mode::Synth(_)) => "synthetic",
                None => "idle",
            },
            "engine_state": format!("{:?}", tel.state()),
            "engine_error": match &self.mode {
                Some(Mode::Real(engine)) => engine.last_error(),
                _ => None,
            },
            "uptime_seconds": self.started_at.map(|t| t.elapsed().as_secs_f32()),
            "input_overflows": tel.input_overflows.load(Ordering::Relaxed),
            "output_underflows": tel.output_underflows.load(Ordering::Relaxed),
            "input_blocks": tel.input_blocks.load(Ordering::Relaxed),
            "output_blocks": tel.output_blocks.load(Ordering::Relaxed),
            "neural": {
                "active": neural_state != u32::MAX,
                "state": neural_state,
                "state_text": match neural_state {
                    0 => "starting", 1 => "ready", 2 => "failed", 3 => "stopped",
                    _ => "inactive",
                },
                "infer_ms": tel.neural_infer_us.load(Ordering::Relaxed) as f32 / 1000.0,
                "converted_blocks": tel.neural_blocks.load(Ordering::Relaxed),
                "output_underruns": tel.neural_underruns.load(Ordering::Relaxed),
                "load_step": tel.neural_load_step.load(Ordering::Relaxed),
                "load_steps": voxtrix_neural::LOAD_STEPS,
                "load_detail": tel.neural_load_text.lock().map(|t| t.clone()).unwrap_or_default(),
            },
            "synthetic_frames": self.synth_frames.as_ref().map(|f| f.load(Ordering::Relaxed)),
            "input_rms_db": tel.in_rms_db(),
            "output_rms_db": tel.out_rms_db(),
            "output_delay_ms": f32::from_bits(tel.output_delay_ms.load(Ordering::Relaxed)),
            "noise_suppress": self.chain.noise_suppress,
            "echo_cancel": self.chain.echo_cancel,
            "input_peak_db": tel.in_peak_db(),
            "output_peak_db": tel.out_peak_db(),
            "proc_avg_us": tel.proc_avg_us(),
            "resonant_mode": self.resonant_mode.as_str(),
            "acoustic_bypass": self.published_chain().bypass,
            "output_mute": self.chain.output_mute,
            "chain_revision": self.chain_revision,
            "realism": self.chain.realism,
            "wet": defreal_dsp::realism::wet_dry(&self.published_chain()),
            "codec_preview": self.preview.enabled,
            "monitor": {
                "enabled": self.monitor.enabled,
                "muted": self.monitor.muted,
                "device": self.monitor.device,
                "gain_db": self.monitor.gain_db,
            },
            "voice_latency_ms": self.latency_estimate_ms(tel),
            "worker_restarts": tel.neural_worker_restarts.load(Ordering::Relaxed),
            "fail_closed": true
        })
    }

    /// Analytic voice-path latency estimate in ms: neural output prebuffer
    /// plus one input-accumulation block plus the last measured inference
    /// time. Device buffering and SOLA-window effects are excluded (small,
    /// implementation-dependent) — this is an honest lower-bound guide for
    /// lip-sync alignment, not a promise.
    fn latency_estimate_ms(&self, tel: &SharedTelemetry) -> Option<f32> {
        if tel.neural_state.load(Ordering::Relaxed) != 1 {
            return None;
        }
        let latency_frames = tel.neural_latency_frames.load(Ordering::Relaxed) as f32;
        let prebuffer_ms = latency_frames / 48.0;
        let block_ms = self.config.as_ref().map(|c| c.block_ms).unwrap_or(130.0);
        let infer_ms = tel.neural_infer_us.load(Ordering::Relaxed) as f32 / 1000.0;
        let delay_ms = f32::from_bits(tel.output_delay_ms.load(Ordering::Relaxed));
        Some(prebuffer_ms + block_ms + infer_ms + delay_ms)
    }
}

fn emit(out: &mut impl Write, value: &Value) {
    let _ = writeln!(out, "{value}");
    let _ = out.flush();
}

fn ack(out: &mut impl Write, cmd: &str) {
    emit(out, &json!({"type": "ack", "cmd": cmd, "ok": true}));
}

fn err(out: &mut impl Write, cmd: &str, message: impl AsRef<str>) {
    emit(out, &json!({"type": "error", "cmd": cmd, "message": message.as_ref()}));
}

fn numf(v: &Value, key: &str, default: f32) -> f32 {
    v.get(key).and_then(|x| x.as_f64()).map(|x| x as f32).unwrap_or(default)
}

fn main() {
    let stdin = std::io::stdin();
    let mut stdout = std::io::stdout();
    emit(&mut stdout, &json!({
        "type": "hello",
        "name": "voxtrix-host",
        "protocol_version": PROTOCOL_VERSION,
        "fail_closed": true
    }));

    let mut host = Host::new();
    for line in stdin.lock().lines() {
        let Ok(line) = line else { break };
        let trimmed = line.trim();
        if trimmed.is_empty() {
            continue;
        }
        let parsed: Result<Value, _> = serde_json::from_str(trimmed);
        let msg = match parsed {
            Ok(v) => v,
            Err(e) => {
                err(&mut stdout, "parse", format!("invalid JSON: {e}"));
                continue;
            }
        };
        let cmd = msg.get("cmd").and_then(|c| c.as_str()).unwrap_or("").to_string();
        match cmd.as_str() {
            "handshake" => {
                let v = msg.get("protocol_version").and_then(|x| x.as_u64()).unwrap_or(0) as u32;
                if v != PROTOCOL_VERSION {
                    err(&mut stdout, "handshake", format!("protocol mismatch: host speaks {PROTOCOL_VERSION}, got {v}"));
                } else {
                    ack(&mut stdout, "handshake");
                }
            }
            "ping" => emit(&mut stdout, &json!({"type": "pong"})),
            "configure" => {
                match serde_json::from_value::<ConfigureCmd>(msg.clone()) {
                    Ok(cfg) => {
                        if host.mode.is_some() {
                            err(&mut stdout, "configure", "stop before reconfiguring");
                        } else {
                            host.config = Some(cfg.into_config());
                            ack(&mut stdout, "configure");
                        }
                    }
                    Err(e) => err(&mut stdout, "configure", format!("invalid configure: {e}")),
                }
            }
            "start" => {
                let synthetic = msg.get("synthetic").and_then(|x| x.as_bool()).unwrap_or(false);
                let acoustic_only = msg.get("acoustic_only").and_then(|x| x.as_bool()).unwrap_or(false);
                let input = msg.get("input_device").and_then(|x| x.as_str()).map(String::from);
                let output = msg.get("output_device").and_then(|x| x.as_str()).map(String::from);
                match host.start(synthetic, acoustic_only, input, output) {
                    Ok(()) => ack(&mut stdout, "start"),
                    Err(e) => err(&mut stdout, "start", e),
                }
            }
            "stop" => {
                host.stop();
                ack(&mut stdout, "stop");
            }
            "set_voice" => {
                let cur = host.voice_params();
                let v = VoiceParams {
                    pitch: numf(&msg, "pitch", cur.pitch),
                    formant: numf(&msg, "formant", cur.formant),
                    index_rate: numf(&msg, "index_rate", cur.index_rate),
                    rms_mix: numf(&msg, "rms_mix", cur.rms_mix),
                    threshold: numf(&msg, "threshold", cur.threshold),
                    f0_method: msg.get("f0_method").and_then(|x| x.as_u64()).map(|x| x as u32).unwrap_or(cur.f0_method),
                };
                match host.set_voice(v) {
                    Ok(()) => ack(&mut stdout, "set_voice"),
                    Err(e) => err(&mut stdout, "set_voice", e),
                }
            }
            "list_devices" => {
                let inputs = defreal_audio::device::list_inputs().unwrap_or_default();
                let outputs = defreal_audio::device::list_outputs().unwrap_or_default();
                emit(&mut stdout, &json!({
                    "type": "devices",
                    "cmd": "list_devices",
                    "inputs": inputs,
                    "outputs": outputs,
                }));
            }
            "set_chain" => match host.set_chain(&msg) {
                Ok(body) => emit(&mut stdout, &body),
                Err(e) => err(&mut stdout, "set_chain", e),
            },
            "get_chain" => emit(&mut stdout, &host.chain_message(json!({
                "type": "ack",
                "cmd": "get_chain",
                "ok": true,
            }))),
            "apply_profile" => {
                let id = msg.get("id").and_then(|v| v.as_str()).unwrap_or("");
                match host.apply_named(id) {
                    Ok(body) => emit(&mut stdout, &body),
                    Err(e) => err(&mut stdout, "apply_profile", e),
                }
            }
            "apply_preset" => {
                let document = msg.get("preset").cloned().unwrap_or(Value::Null);
                match host.apply_preset_document(&document) {
                    Ok(body) => emit(&mut stdout, &body),
                    Err(e) => err(&mut stdout, "apply_preset", e),
                }
            }
            "validate_preset" => {
                let document = msg.get("preset").cloned().unwrap_or(Value::Null);
                match defreal_dsp::contract::preset_from_value(&document) {
                    Ok(preset) => emit(&mut stdout, &json!({
                        "type": "ack",
                        "cmd": "validate_preset",
                        "ok": true,
                        "name": preset.name,
                        "factory": preset.factory,
                        "description": preset.description,
                        "params": preset.params,
                        "unsupported": defreal_dsp::contract::unknown_preset_keys(&document),
                    })),
                    Err(e) => err(&mut stdout, "validate_preset", e),
                }
            }
            "reset_acoustics" => emit(&mut stdout, &host.reset_acoustics()),
            "list_profiles" => emit(&mut stdout, &json!({
                "type": "ack",
                "cmd": "list_profiles",
                "ok": true,
                "factory": defreal_dsp::contract::factory_catalog(),
                "conversation": defreal_dsp::contract::profile_catalog(),
            })),
            "set_preview" => match host.set_preview(&msg) {
                Ok(()) => ack(&mut stdout, "set_preview"),
                Err(e) => err(&mut stdout, "set_preview", e),
            },
            "set_monitor" => {
                match host.set_monitor(&msg) {
                    Ok(()) => ack(&mut stdout, "set_monitor"),
                    Err(e) => err(&mut stdout, "set_monitor", e),
                }
            }
            "sync_click" => {
                let armed = msg.get("enabled").and_then(|x| x.as_bool()).unwrap_or(true);
                match host.sync_click(armed) {
                    Ok(()) => ack(&mut stdout, "sync_click"),
                    Err(e) => err(&mut stdout, "sync_click", e),
                }
            }
            "start_tap" => {
                let tap = match msg.get("tap").and_then(|x| x.as_str()).unwrap_or("") {
                    "raw" => Some(Tap::Raw),
                    "acoustic" => Some(Tap::Acoustic),
                    "baseline" => Some(Tap::Baseline),
                    "mastered" => Some(Tap::Mastered),
                    "endpoint" => Some(Tap::Endpoint),
                    "remote" => Some(Tap::Remote),
                    "delta" => Some(Tap::Delta),
                    _ => None,
                };
                let path = msg.get("path").and_then(|x| x.as_str()).map(PathBuf::from);
                let result = match (tap, path) {
                    (Some(tap), Some(path)) => host.start_tap(tap, path),
                    (None, _) => Err("unknown tap; use raw or endpoint for local A/B capture".into()),
                    (_, None) => Err("start_tap requires an absolute .wav path".into()),
                };
                match result {
                    Ok(()) => ack(&mut stdout, "start_tap"),
                    Err(e) => err(&mut stdout, "start_tap", e),
                }
            }
            "cancel_tap" => {
                host.cancel_tap();
                ack(&mut stdout, "cancel_tap");
            }
            "tap_status" => emit(&mut stdout, &host.tap_status_json()),
            "get_telemetry" => emit(&mut stdout, &host.telemetry_json()),
            "shutdown" => {
                host.stop();
                ack(&mut stdout, "shutdown");
                break;
            }
            other => err(&mut stdout, other, "unknown command"),
        }
    }
    host.stop();
}
