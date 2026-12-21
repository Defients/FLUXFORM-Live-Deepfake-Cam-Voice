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
    ambient_passthrough: Option<bool>,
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
            ambient_passthrough: self.ambient_passthrough.unwrap_or(false),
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
    fn start(cfg: Option<NeuralConfig>, prewarmed: Option<NeuralLink>, telemetry: Arc<SharedTelemetry>, chain: defreal_dsp::ChainParams) -> Result<Self, String> {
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
                if let Some(link) = prewarmed {
                    pump.attach_neural(link);
                } else if let Some(cfg) = cfg {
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

/// Anticipatory prewarm: a neural link parked ahead of session start so the
/// worker's multi-second load (python + torch + transformers + model + first
/// inference) is paid during idle operator time rather than after "start" is
/// pressed. Ownership transfers to the first structurally matching session;
/// an unparked-expired slot drops the link, killing the worker — nothing is
/// held resident indefinitely.
struct PrewarmSlot {
    link: NeuralLink,
    config: NeuralConfig,
    parked_at: Instant,
}

/// Idle eviction horizon for a parked link. GPU/system memory is held for
/// the worker the whole time, so the park is only honest while a session is
/// plausibly imminent. Commands flow constantly while the voice surface is
/// open (telemetry polls), which is what makes eviction timely in practice.
const PREWARM_EVICT_SECS: u64 = 600;

/// Structural identity for adoption: everything except the live voice
/// parameters, which ride the link's atomic shared cell and are refreshed at
/// adoption — an operator retune between prewarm and start must never force
/// a wasteful reload of the exact same model.
fn structurally_matches(a: &NeuralConfig, b: &NeuralConfig) -> bool {
    a.python == b.python
        && a.worker == b.worker
        && a.core == b.core
        && a.model == b.model
        && a.index == b.index
        && a.sample_rate == b.sample_rate
        && a.block_ms == b.block_ms
        && a.crossfade_ms == b.crossfade_ms
        && a.extra_ms == b.extra_ms
        && a.seed == b.seed
        && a.latency_blocks == b.latency_blocks
}

struct Host {
    config: Option<NeuralConfig>,
    prewarm_slot: Option<PrewarmSlot>,
    prewarm_adopted: bool,
    mode: Option<Mode>,
    telemetry: Arc<SharedTelemetry>,
    started_at: Option<Instant>,
    synth_frames: Option<Arc<AtomicU64>>,
    chain: defreal_dsp::ChainParams,
    resonant_mode: defreal_dsp::contract::ResonantMode,
    chain_revision: u64,
    monitor: defreal_audio::engine::MonitorConfig,
    preview: defreal_audio::opuscope::PreviewConfig,
    calibration: defreal_audio::calibration::Calibration,
    tap_capture: TapCapture,
}

impl Host {
    fn new() -> Self {
        Self {
            config: None,
            prewarm_slot: None,
            prewarm_adopted: false,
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
            calibration: defreal_audio::calibration::Calibration::default(),
        }
    }

    /// Park a neural link loaded from the current configure snapshot.
    /// Refuses while a session runs (the session already owns a link — a park
    /// would be pure waste) and replaces any stale or mismatched slot.
    fn prewarm(&mut self) -> Result<(), String> {
        if self.mode.is_some() {
            return Err("session already running; prewarm only helps before start".into());
        }
        let cfg = self.config.clone().ok_or("configure required before prewarm")?;
        if let Some(slot) = &self.prewarm_slot {
            let state = slot.link.stats().state;
            if structurally_matches(&slot.config, &cfg) && (state == 0 || state == 1) {
                return Ok(()); // already parked, loading or ready
            }
        }
        self.prewarm_slot = None; // drop first: a failed/mismatched worker dies here
        let link = NeuralLink::start(cfg.clone()).map_err(|e| format!("prewarm link: {e}"))?;
        self.prewarm_slot = Some(PrewarmSlot { link, config: cfg, parked_at: Instant::now() });
        Ok(())
    }

    fn evict_prewarm_if_expired(&mut self) {
        let expired = self.prewarm_slot.as_ref()
            .map(|slot| slot.parked_at.elapsed().as_secs() >= PREWARM_EVICT_SECS)
            .unwrap_or(false);
        if expired {
            self.prewarm_slot = None;
        }
    }

    /// Adopt the parked link for a session start when the configure snapshot
    /// is structurally identical. Voice parameters are refreshed onto the
    /// link so a retune since parking is honored at the first block.
    fn take_adoptable_prewarm(&mut self) -> Option<NeuralLink> {
        let current = self.config.clone()?;
        let slot = self.prewarm_slot.take()?;
        if !structurally_matches(&slot.config, &current) {
            self.prewarm_slot = Some(slot); // not ours — keep it parked
            return None;
        }
        let mut link = slot.link;
        link.set_voice(current.voice_params());
        self.prewarm_adopted = true;
        Some(link)
    }

    fn voice_params(&self) -> VoiceParams {
        self.config.as_ref().map(|c| c.voice_params()).unwrap_or(VoiceParams {
            pitch: 0.0, formant: 0.0, index_rate: 0.0,
            rms_mix: 0.5, threshold: -60.0, f0_method: 0,
            ambient_passthrough: false,
        })
    }

    fn stop(&mut self) {
        self.prewarm_adopted = false;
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
        let prewarmed = if acoustic { None } else { self.take_adoptable_prewarm() };
        if synthetic {
            let neural = if acoustic { None } else { Some(self.config.clone().ok_or("configure required before start")?) };
            let driver = SynthDriver::start(neural, prewarmed, self.telemetry.clone(), published)?;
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
            engine.start_with_neural_link(EngineConfig {
                input_device,
                output_device,
                neural,
                ..EngineConfig::default()
            }, prewarmed).map_err(|e| format!("engine start: {e}"))?;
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
            cfg.ambient_passthrough = v.ambient_passthrough;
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
            // Patch semantics with one exception: an explicit JSON null clears
            // the device back to system default — otherwise a previously
            // chosen device could never be un-chosen. Absent key keeps the
            // current selection.
            device: match msg.get("device") {
                Some(Value::String(s)) => Some(s.clone()),
                Some(Value::Null) => None,
                _ => cur.device,
            },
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

    // Offline A/B rehearsal: render a reference recording through the chain
    // dry vs wet, level-matched, and write the comparison WAVs to a caller-
    // chosen directory. Synchronous by design — this is a rehearsal tool for
    // before going live, and the input is capped so the control-plane stall
    // stays bounded. The wire carries the report only; audio stays in files.
    fn render_ab(&mut self, msg: &Value) -> Value {
        let input = match msg.get("path").and_then(|v| v.as_str()) {
            Some(p) if !p.is_empty() => std::path::PathBuf::from(p),
            _ => return err_value("render_ab", "path is required"),
        };
        if !input.is_file() {
            return err_value("render_ab", "input file does not exist");
        }
        let out_dir = match msg.get("out_dir").and_then(|v| v.as_str()) {
            Some(p) if !p.is_empty() => std::path::PathBuf::from(p),
            _ => return err_value("render_ab", "out_dir is required"),
        };
        if let Err(e) = std::fs::create_dir_all(&out_dir) {
            return err_value("render_ab", &format!("create out_dir: {e}"));
        }
        // Default preset: the current chain exactly as configured, so the
        // operator hears what their live settings would do to the reference.
        // An explicit preset document auditions a candidate instead.
        let preset = match msg.get("preset") {
            Some(document) if document.is_object() => {
                match defreal_dsp::contract::preset_from_value(document) {
                    Ok(p) => p,
                    Err(e) => return err_value("render_ab", &format!("preset: {e}")),
                }
            }
            _ => defreal_dsp::Preset::new("current chain", self.published_chain()),
        };
        match defreal_audio::offline::render_ab(&input, &out_dir, &preset, 0xAB) {
            Ok(report) => json!({
                "type": "ack",
                "cmd": "render_ab",
                "ok": true,
                "report": serde_json::to_value(&report).unwrap_or(Value::Null),
            }),
            Err(e) => err_value("render_ab", &format!("render: {e}")),
        }
    }

    // Calibration lifecycle. The evaluation-heavy work already lives in
    // defreal_audio::calibration; the host owns session state and exposes it
    // as commands. Preview audio is written to a caller-specified file — the
    // JSON plane carries the path and byte count, never sample data.
    fn calibrate_start(&mut self, msg: &Value) -> Value {
        let seconds = msg.get("seconds").and_then(|v| v.as_u64()).unwrap_or(90) as u32;
        let preset = msg.get("preset").and_then(|v| v.as_str()).unwrap_or("flux-conversation").to_string();
        match self.mode.as_ref() {
            Some(Mode::Real(engine)) => {
                match self.calibration.start_recording(seconds, preset, self.preview) {
                    Ok(capture) => {
                        if let Err(e) = engine.send(EngineCommand::CaptureCalibration(capture)) {
                            self.calibration.cancel(true);
                            return err_value("calibrate_start", &format!("engine capture attach: {e}"));
                        }
                        json!({"type":"ack","cmd":"calibrate_start","ok":true})
                    }
                    Err(e) => err_value("calibrate_start", &e),
                }
            }
            Some(Mode::Synth(_)) => err_value("calibrate_start",
                "live calibration recording requires the realtime engine; import a WAV instead in synthetic mode"),
            None => err_value("calibrate_start", "start the voice engine before recording a calibration capture"),
        }
    }

    fn calibrate_import(&mut self, msg: &Value) -> Value {
        let path = match msg.get("path").and_then(|v| v.as_str()) {
            Some(p) if !p.is_empty() => std::path::PathBuf::from(p),
            _ => return err_value("calibrate_import", "path is required"),
        };
        if !path.is_file() {
            return err_value("calibrate_import", "file does not exist");
        }
        let preset = msg.get("preset").and_then(|v| v.as_str()).unwrap_or("flux-conversation").to_string();
        match self.calibration.import_wav(path, preset, self.preview) {
            Ok(()) => json!({"type":"ack","cmd":"calibrate_import","ok":true}),
            Err(e) => err_value("calibrate_import", &e),
        }
    }

    fn calibrate_cancel(&mut self) -> Value {
        self.calibration.cancel(true);
        json!({"type":"ack","cmd":"calibrate_cancel","ok":true})
    }

    fn calibrate_preview(&mut self, msg: &Value) -> Value {
        let index = msg.get("index").and_then(|v| v.as_u64()).unwrap_or(0) as usize;
        let path = match msg.get("path").and_then(|v| v.as_str()) {
            Some(p) if !p.is_empty() => std::path::PathBuf::from(p),
            _ => return err_value("calibrate_preview", "path is required"),
        };
        match self.calibration.preview_wav(index) {
            Ok(bytes) => match std::fs::write(&path, &bytes) {
                Ok(()) => json!({
                    "type":"ack","cmd":"calibrate_preview","ok":true,
                    "index": index,
                    "path": path.to_string_lossy(),
                    "bytes": bytes.len(),
                }),
                Err(e) => err_value("calibrate_preview", &format!("write preview: {e}")),
            },
            Err(e) => err_value("calibrate_preview", &e),
        }
    }

    fn telemetry_json(&self) -> Value {
        let tel = &self.telemetry;
        let neural_state = tel.neural_state.load(Ordering::Relaxed);
        // Built outside the main json! invocation: the telemetry object is at
        // the macro recursion ceiling, and this nested match-json pushes it
        // over. Same wire shape either way.
        let prewarm_json = match &self.prewarm_slot {
            Some(slot) => {
                let st = slot.link.stats();
                json!({
                    "state": match st.state {
                        0 => "loading", 1 => "ready", 2 => "failed", _ => "stopped",
                    },
                    "load_step": st.load_step,
                    "load_detail": st.load_text,
                    "parked_secs": slot.parked_at.elapsed().as_secs_f32(),
                    "error": st.error,
                    "adopted": false,
                })
            }
            None => json!({
                "state": "none",
                "adopted": self.prewarm_adopted,
            }),
        };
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
                // operator honesty: exactly when raw non-voice audio is on
                // the wire. `open` is only ever true while conversion is
                // healthy — failure paths stay silent (fail-closed) because
                // passthrough substitutes inside the conversion output, never
                // around it.
                "ambient_enabled": tel.neural_ambient_enabled.load(Ordering::Relaxed) != 0,
                "ambient_open": tel.neural_ambient_open.load(Ordering::Relaxed) != 0,
                "ambient_prob": f32::from_bits(tel.neural_ambient_prob.load(Ordering::Relaxed)),
                "ambient_passed_blocks": tel.neural_ambient_passed.load(Ordering::Relaxed),
                "ambient_whisper_blocks": tel.neural_ambient_whisper.load(Ordering::Relaxed),
            },
            "synthetic_frames": self.synth_frames.as_ref().map(|f| f.load(Ordering::Relaxed)),
            "calibration": serde_json::to_value(self.calibration.snapshot()).unwrap_or(Value::Null),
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
            // SIGNALTRUTH: bounded per-stage signal meters and pipeline timing
            // percentiles measured inside the production pump. Snapshots carry
            // no PCM — levels, counts and timings only. The stages are fed in
            // both realtime and synthetic modes because both drive the same
            // Pump, so harnesses can validate this surface without hardware.
            "signaltruth": tel.truth.snapshot(),
            // OPUSCOPE codec-preview health: worker status, drop counters and
            // measured bitrate/delay while the monitor-path preview is active.
            "opuscope": tel.preview.snapshot(),
            // Anticipatory prewarm honesty: the parked link's own load state,
            // separate from any running session's neural telemetry. "adopted"
            // is reported for the session that consumed the park — the wire
            // proof that the early load actually served a start.
            "prewarm": prewarm_json,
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

// ---------------------------------------------------------------------------
// probe_devices: real-endpoint validation matrix. For every endpoint the host
// can enumerate, attempt exactly what the engine would need — open a stream
// in the device's default configuration and run it briefly. The matrix records
// the honest outcome per device: opened, or the exact OS/driver error. It is
// diagnostic-only and must never run while the engine is up: probing endpoints
// the pump is using would contend for the same hardware.
// ---------------------------------------------------------------------------

fn probe_stream_open(device: &cpal::Device, input: bool) -> Result<(), String> {
    use cpal::traits::{DeviceTrait, StreamTrait};
    use std::sync::mpsc;
    let (err_tx, err_rx) = mpsc::channel::<String>();
    let config = if input {
        device.default_input_config().map_err(|e| format!("default input config: {e}"))?
    } else {
        device.default_output_config().map_err(|e| format!("default output config: {e}"))?
    };
    let stream_config: cpal::StreamConfig = config.clone().into();
    macro_rules! build {
        ($ty:ty) => {{
            let err_tx2 = err_tx.clone();
            let data = |_data: &[$ty], _: &cpal::InputCallbackInfo| {};
            let out_data = |data: &mut [$ty], _: &cpal::OutputCallbackInfo| {
                for sample in data.iter_mut() { *sample = <$ty as cpal::Sample>::EQUILIBRIUM; }
            };
            let err = move |e: cpal::StreamError| { let _ = err_tx2.send(format!("{e}")); };
            if input {
                device.build_input_stream::<$ty, _, _>(&stream_config, data, err, None)
            } else {
                device.build_output_stream::<$ty, _, _>(&stream_config, out_data, err, None)
            }
        }};
    }
    let stream = match config.sample_format() {
        cpal::SampleFormat::F32 => build!(f32),
        cpal::SampleFormat::I16 => build!(i16),
        cpal::SampleFormat::U16 => build!(u16),
        other => return Err(format!("unsupported sample format {other}")),
    }
    .map_err(|e| format!("build stream: {e}"))?;
    stream.play().map_err(|e| format!("stream play: {e}"))?;
    std::thread::sleep(Duration::from_millis(180));
    drop(stream);
    // Asynchronous driver errors (underrun-class noise excluded — they are not
    // open failures) surface through the error callback; anything here means
    // the endpoint could not actually stream.
    if let Ok(text) = err_rx.try_recv() {
        return Err(format!("stream error: {text}"));
    }
    Ok(())
}

// ---------------------------------------------------------------------------
// measure_loopback: true wire-latency measurement. A click train is written
// to a chosen output while a chosen input is recorded; returning click onsets
// are matched against emission instants. Both sides anchor on cpal callback
// timestamps, which on WASAPI share one QueryPerformanceCounter clock across
// all endpoints, so the delta is the real output-buffer + transport +
// input-buffer latency of the exact path the audience's audio travels —
// something no in-process estimate can know. Diagnostic-only, never while the
// engine runs: opening the same endpoints twice would contend for hardware.
// ---------------------------------------------------------------------------

struct ClickEvents {
    emitted: Vec<(i128, i128)>,   // (click index, emission instant in nanos)
    detected: Vec<i128>,          // onset instants in nanos
}

fn instant_nanos(i: &cpal::StreamInstant, base: &cpal::StreamInstant) -> i128 {
    i.duration_since(base).map(|d| d.as_nanos() as i128).unwrap_or(-1)
}

fn err_value(cmd: &str, message: &str) -> Value {
    json!({ "type": "err", "cmd": cmd, "message": message })
}

// Pure matching logic, separated so it can be reasoned about without devices:
// pair each emission with the first later detection inside a 1 s window;
// detections with no plausible emission are counted separately (echoes of
// other audio, double triggers). Anything else would be inventing precision.
fn analyze_loopback(emitted: &[(i128, i128)], detected: &[i128]) -> (Vec<f64>, usize) {
    let mut em: Vec<(i128, i128)> = emitted.to_vec();
    em.sort_by_key(|e| e.1);
    let mut det: Vec<i128> = detected.to_vec();
    det.sort();
    let mut latencies = Vec::new();
    let mut used = vec![false; det.len()];
    for &(_, emission) in &em {
        for (i, &d) in det.iter().enumerate() {
            if used[i] { continue; }
            let delta = d - emission;
            if delta >= 0 && delta < 1_000_000_000 {
                used[i] = true;
                latencies.push(delta as f64 / 1e6);
                break;
            }
        }
    }
    let unmatched = used.iter().filter(|u| !**u).count();
    (latencies, unmatched)
}

fn measure_loopback(output_sel: Option<&str>, input_sel: Option<&str>, duration_ms: u64) -> Value {
    use cpal::traits::{DeviceTrait, StreamTrait};
    use std::sync::{Arc, Mutex};

    let out_dev = match defreal_audio::device::find_output(output_sel) {
        Ok(d) => d,
        Err(e) => return err_value("measure_loopback", &format!("output device: {e}")),
    };
    let in_dev = match defreal_audio::device::find_input(input_sel) {
        Ok(d) => d,
        Err(e) => return err_value("measure_loopback", &format!("input device: {e}")),
    };
    let out_cfg = match out_dev.default_output_config() {
        Ok(c) => c,
        Err(e) => return err_value("measure_loopback", &format!("output config: {e}")),
    };
    let in_cfg = match in_dev.default_input_config() {
        Ok(c) => c,
        Err(e) => return err_value("measure_loopback", &format!("input config: {e}")),
    };
    let out_rate = out_cfg.sample_rate().0 as f64;
    let in_rate = in_cfg.sample_rate().0 as f64;
    let out_ch = out_cfg.channels() as usize;
    let in_ch = in_cfg.channels() as usize;
    let duration_ms = duration_ms.clamp(1500, 15000);

    // Click train: first click at 300 ms, then every 400 ms — 8 ms bursts of
    // 3 kHz at half scale. Wide spacing keeps detection trivially separable
    // and the narrow burst keeps onset timing sharp.
    let click_len_frames = (0.008 * out_rate) as u64;
    let mut click_starts: Vec<u64> = Vec::new();
    let mut t = (0.300 * out_rate) as u64;
    while t * 1000 < (duration_ms - 200) * out_rate as u64 {
        click_starts.push(t);
        t += (0.400 * out_rate) as u64;
    }

    let events = Arc::new(Mutex::new(ClickEvents { emitted: Vec::new(), detected: Vec::new() }));
    let base_out = Arc::new(Mutex::new(None::<cpal::StreamInstant>));
    let base_in = Arc::new(Mutex::new(None::<cpal::StreamInstant>));
    let out_err = Arc::new(Mutex::new(String::new()));
    let in_err = Arc::new(Mutex::new(String::new()));

    // ---- output stream ----
    let events_o = events.clone();
    let out_pos = Arc::new(Mutex::new(0u64));
    let out_pos_o = out_pos.clone();
    let base_out_c = base_out.clone();
    let starts = click_starts.clone();
    let out_err_c = out_err.clone();
    let write_click = move |data: &mut [f32], info: &cpal::OutputCallbackInfo| {
        let frames = data.len() / out_ch.max(1);
        let playback = info.timestamp().playback;
        {
            let mut b = base_out_c.lock().unwrap();
            if b.is_none() { *b = Some(playback); }
        }
        let base = base_out_c.lock().unwrap().unwrap();
        let mut pos = out_pos_o.lock().unwrap();
        let buffer_start = *pos;
        // record emission instants for clicks whose start lands in this buffer
        for (idx, &st) in starts.iter().enumerate() {
            if st >= buffer_start && st < buffer_start + frames as u64 {
                let offset_secs = (st - buffer_start) as f64 / out_rate;
                if let Some(inst) = playback.add(std::time::Duration::from_secs_f64(offset_secs)) {
                    let nanos = instant_nanos(&inst, &base);
                    events_o.lock().unwrap().emitted.push((idx as i128, nanos));
                }
            }
        }
        for f in 0..frames {
            let global = buffer_start + f as u64;
            let mut sample = 0.0f32;
            for &st in starts.iter() {
                if global >= st && global < st + click_len_frames {
                    let phase = (global - st) as f64 / out_rate;
                    sample = 0.5 * (2.0 * std::f64::consts::PI * 3000.0 * phase).sin() as f32;
                    break;
                }
            }
            for c in 0..out_ch {
                data[f * out_ch + c] = sample;
            }
        }
        *pos += frames as u64;
    };
    let out_err_c2 = out_err.clone();
    let out_stream = {
        let cfg: cpal::StreamConfig = out_cfg.clone().into();
        let cb = write_click;
        let errf = move |e: cpal::StreamError| { *out_err_c2.lock().unwrap() = format!("{e}"); };
        match out_cfg.sample_format() {
            cpal::SampleFormat::F32 => out_dev.build_output_stream::<f32, _, _>(&cfg, cb, errf, None),
            cpal::SampleFormat::I16 => build_output_shim_i16(&out_dev, &cfg, cb, errf),
            cpal::SampleFormat::U16 => build_output_shim_u16(&out_dev, &cfg, cb, errf),
            other => return err_value("measure_loopback", &format!("unsupported output format {other}")),
        }
    };
    let out_stream = match out_stream {
        Ok(st) => st,
        Err(e) => return err_value("measure_loopback", &format!("output stream: {e}")),
    };

    // ---- input stream ----
    let events_i = events.clone();
    let base_in_c = base_in.clone();
    let in_err_c = in_err.clone();
    let last_detect = Arc::new(Mutex::new(-1.0f64));
    let last_detect_c = last_detect.clone();
    let read_click = move |data: &[f32], info: &cpal::InputCallbackInfo| {
        let frames = data.len() / in_ch.max(1);
        let capture = info.timestamp().capture;
        {
            let mut b = base_in_c.lock().unwrap();
            if b.is_none() { *b = Some(capture); }
        }
        let base = base_in_c.lock().unwrap().unwrap();
        let capture_secs = instant_nanos(&capture, &base) as f64 / 1e9;
        for f in 0..frames {
            let mut peak = 0.0f32;
            for c in 0..in_ch {
                let v = data[f * in_ch + c].abs();
                if v > peak { peak = v; }
            }
            if peak > 0.08 {
                let t_secs = capture_secs + f as f64 / in_rate;
                let mut last = last_detect_c.lock().unwrap();
                if t_secs - *last > 0.200 {
                    *last = t_secs;
                    events_i.lock().unwrap().detected.push((t_secs * 1e9) as i128);
                }
            }
        }
    };
    let in_err_c2 = in_err.clone();
    let in_stream = {
        let cfg: cpal::StreamConfig = in_cfg.clone().into();
        let cb = read_click;
        let errf = move |e: cpal::StreamError| { *in_err_c2.lock().unwrap() = format!("{e}"); };
        match in_cfg.sample_format() {
            cpal::SampleFormat::F32 => in_dev.build_input_stream::<f32, _, _>(&cfg, cb, errf, None),
            cpal::SampleFormat::I16 => build_input_shim_i16(&in_dev, &cfg, cb, errf),
            cpal::SampleFormat::U16 => build_input_shim_u16(&in_dev, &cfg, cb, errf),
            other => return err_value("measure_loopback", &format!("unsupported input format {other}")),
        }
    };
    let in_stream = match in_stream {
        Ok(st) => st,
        Err(e) => return err_value("measure_loopback", &format!("input stream: {e}")),
    };

    if let Err(e) = out_stream.play() {
        return err_value("measure_loopback", &format!("output play: {e}"));
    }
    if let Err(e) = in_stream.play() {
        return err_value("measure_loopback", &format!("input play: {e}"));
    }
    std::thread::sleep(Duration::from_millis(duration_ms));
    drop(in_stream);
    drop(out_stream);

    let ev = events.lock().unwrap();
    let analyze = analyze_loopback(&ev.emitted, &ev.detected);
    let mut latencies = analyze.0.clone();
    latencies.sort_by(|a, b| a.partial_cmp(b).unwrap_or(std::cmp::Ordering::Equal));
    let median = if latencies.is_empty() { -1.0 } else { latencies[latencies.len() / 2] };
    let min = latencies.first().copied().unwrap_or(-1.0);
    let max = latencies.last().copied().unwrap_or(-1.0);
    json!({
        "type": "ack",
        "cmd": "measure_loopback",
        "ok": true,
        "output_device": out_dev.name().unwrap_or_default(),
        "input_device": in_dev.name().unwrap_or_default(),
        "output_rate": out_rate,
        "input_rate": in_rate,
        "clicks_emitted": ev.emitted.len(),
        "clicks_detected": ev.detected.len(),
        "clicks_matched": analyze.0.len(),
        "latencies_ms": analyze.0,
        "latency_median_ms": median,
        "latency_min_ms": min,
        "latency_max_ms": max,
        "unmatched_detections": analyze.1,
        "stream_errors": format!("{}{}", out_err.lock().unwrap(), in_err.lock().unwrap()),
    })
}

// Format shims: endpoints commonly default to integer formats; normalize to
// f32 in both directions so the click math lives in exactly one place.
fn build_output_shim_i16(
    dev: &cpal::Device, cfg: &cpal::StreamConfig,
    cb: impl FnMut(&mut [f32], &cpal::OutputCallbackInfo) + Send + 'static,
    errf: impl FnMut(cpal::StreamError) + Send + 'static,
) -> Result<cpal::Stream, cpal::BuildStreamError> {
    use cpal::traits::DeviceTrait;
    shim_out(dev, cfg, cb, errf, |v: f32| (v.clamp(-1.0, 1.0) * 32767.0) as i16)
}

fn build_output_shim_u16(
    dev: &cpal::Device, cfg: &cpal::StreamConfig,
    cb: impl FnMut(&mut [f32], &cpal::OutputCallbackInfo) + Send + 'static,
    errf: impl FnMut(cpal::StreamError) + Send + 'static,
) -> Result<cpal::Stream, cpal::BuildStreamError> {
    use cpal::traits::DeviceTrait;
    shim_out(dev, cfg, cb, errf, |v: f32| ((v.clamp(-1.0, 1.0) * 0.5 + 0.5) * 65535.0) as u16)
}

fn shim_out<T: cpal::Sample + cpal::SizedSample + Send + 'static>(
    dev: &cpal::Device, cfg: &cpal::StreamConfig,
    mut cb: impl FnMut(&mut [f32], &cpal::OutputCallbackInfo) + Send + 'static,
    errf: impl FnMut(cpal::StreamError) + Send + 'static,
    conv: impl Fn(f32) -> T + Send + Sync + 'static,
) -> Result<cpal::Stream, cpal::BuildStreamError> {
    use cpal::traits::DeviceTrait;
    let conv = std::sync::Arc::new(conv);
    dev.build_output_stream::<T, _, _>(cfg, move |data: &mut [T], info| {
        let mut buf = vec![0.0f32; data.len()];
        cb(&mut buf, info);
        for (i, v) in buf.iter().enumerate() { data[i] = conv(*v); }
    }, errf, None)
}

fn build_input_shim_i16(
    dev: &cpal::Device, cfg: &cpal::StreamConfig,
    cb: impl FnMut(&[f32], &cpal::InputCallbackInfo) + Send + 'static,
    errf: impl FnMut(cpal::StreamError) + Send + 'static,
) -> Result<cpal::Stream, cpal::BuildStreamError> {
    shim_in(dev, cfg, cb, errf, |v: i16| v as f32 / 32768.0)
}

fn build_input_shim_u16(
    dev: &cpal::Device, cfg: &cpal::StreamConfig,
    cb: impl FnMut(&[f32], &cpal::InputCallbackInfo) + Send + 'static,
    errf: impl FnMut(cpal::StreamError) + Send + 'static,
) -> Result<cpal::Stream, cpal::BuildStreamError> {
    shim_in(dev, cfg, cb, errf, |v: u16| (v as f32 / 32768.0) - 1.0)
}

fn shim_in<T: cpal::Sample + cpal::SizedSample + Send + 'static>(
    dev: &cpal::Device, cfg: &cpal::StreamConfig,
    mut cb: impl FnMut(&[f32], &cpal::InputCallbackInfo) + Send + 'static,
    errf: impl FnMut(cpal::StreamError) + Send + 'static,
    conv: impl Fn(T) -> f32 + Send + Sync + 'static,
) -> Result<cpal::Stream, cpal::BuildStreamError> {
    use cpal::traits::DeviceTrait;
    dev.build_input_stream::<T, _, _>(cfg, move |data: &[T], info| {
        let buf: Vec<f32> = data.iter().map(|v| conv(*v)).collect();
        cb(&buf, info);
    }, errf, None)
}

fn probe_devices() -> Value {
    let mut rows = Vec::new();
    for input in [true, false] {
        let list = if input {
            defreal_audio::device::list_inputs().unwrap_or_default()
        } else {
            defreal_audio::device::list_outputs().unwrap_or_default()
        };
        for info in list {
            // Each endpoint is probed on its own short-lived thread with a hard
            // deadline: broken drivers (Bluetooth-class devices in particular)
            // can hang inside stream creation indefinitely, and a synchronous
            // probe would wedge the whole control plane. A timed-out probe
            // leaks its thread — acceptable for an on-demand diagnostic, and
            // far better than killing the host.
            let id = info.id.clone();
            let (tx, rx) = std::sync::mpsc::channel::<(bool, String)>();
            std::thread::spawn(move || {
                let found = if input {
                    defreal_audio::device::find_input(Some(&id))
                } else {
                    defreal_audio::device::find_output(Some(&id))
                };
                let outcome = match found {
                    Err(e) => (false, format!("resolve: {e}")),
                    Ok(device) => match probe_stream_open(&device, input) {
                        Ok(()) => (true, String::new()),
                        Err(e) => (false, e),
                    },
                };
                let _ = tx.send(outcome);
            });
            let (opened, error) = match rx.recv_timeout(Duration::from_secs(6)) {
                Ok(outcome) => outcome,
                Err(_) => (false, "probe timed out after 6s — driver-level hang, endpoint treated as unusable".to_string()),
            };
            rows.push(json!({
                "direction": if input { "input" } else { "output" },
                "id": info.id,
                "name": info.name,
                "is_default": info.is_default,
                "default_rate": info.default_rate,
                "default_channels": info.default_channels,
                "min_rate": info.min_rate,
                "max_rate": info.max_rate,
                "opened": opened,
                "error": error,
            }));
        }
    }
    json!({
        "type": "ack",
        "cmd": "probe_devices",
        "ok": true,
        "devices": rows,
    })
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
        host.evict_prewarm_if_expired();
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
            "prewarm" => {
                match host.prewarm() {
                    Ok(()) => ack(&mut stdout, "prewarm"),
                    Err(e) => err(&mut stdout, "prewarm", e),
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
                    ambient_passthrough: msg.get("ambient_passthrough").and_then(|x| x.as_bool()).unwrap_or(cur.ambient_passthrough),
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
            "render_ab" => emit(&mut stdout, &host.render_ab(&msg)),
            "calibrate_start" => emit(&mut stdout, &host.calibrate_start(&msg)),
            "calibrate_import" => emit(&mut stdout, &host.calibrate_import(&msg)),
            "calibrate_cancel" => emit(&mut stdout, &host.calibrate_cancel()),
            "calibrate_preview" => emit(&mut stdout, &host.calibrate_preview(&msg)),
            "probe_devices" => {
                if host.mode.is_some() {
                    err(&mut stdout, "probe_devices", "stop the voice engine before probing endpoints");
                } else {
                    emit(&mut stdout, &probe_devices());
                }
            }
            "measure_loopback" => {
                if host.mode.is_some() {
                    err(&mut stdout, "measure_loopback", "stop the voice engine before measuring loopback");
                } else {
                    let outsel = msg.get("output_device").and_then(|x| x.as_str()).map(|s| s.to_string());
                    let insel = msg.get("input_device").and_then(|x| x.as_str()).map(|s| s.to_string());
                    let dur = msg.get("duration_ms").and_then(|x| x.as_u64()).unwrap_or(4000);
                    emit(&mut stdout, &measure_loopback(outsel.as_deref(), insel.as_deref(), dur));
                }
            }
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
