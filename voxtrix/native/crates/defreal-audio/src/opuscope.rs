//! A native Opus monitor on a bounded, disposable worker. All PCM sent to
//! this worker is a copy. Device callbacks and the program never wait for it.

use crate::signaltruth::{SignalBlock, Timing, TimingSnapshot, REMOTE};
use crate::SharedTelemetry;
use libloading::Library;
use realfft::RealFftPlanner;
use ringbuf::traits::{Consumer, Observer, Producer, Split};
use ringbuf::{HeapCons, HeapProd, HeapRb};
use serde::{Deserialize, Serialize};
use std::ffi::{c_char, c_int, c_void, CStr};
use std::path::PathBuf;
use std::ptr::NonNull;
use std::sync::atomic::{AtomicBool, AtomicU32, AtomicU64, Ordering::*};
use std::sync::Arc;
use std::time::{Duration, Instant};

pub const RATE: usize = 48000;
pub const FRAME: usize = 960;
pub const BITRATES: [u32; 8] = [16, 32, 48, 64, 96, 128, 256, 384];
const STEREO: usize = FRAME * 2;
const BANDS: usize = 24;

#[derive(Clone, Copy, Debug, Default, Eq, PartialEq, Serialize, Deserialize)]
#[serde(rename_all = "kebab-case")]
pub enum MonitorTap {
    #[default]
    Direct,
    Raw,
    Baseline,
    Mastered,
    Remote,
    Delta,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(default)]
pub struct PreviewConfig {
    pub enabled: bool,
    pub bitrate: u32,
    pub mono: bool,
    pub encode_baseline: bool,
    pub tap: MonitorTap,
    pub spectrum: bool,
}

impl Default for PreviewConfig {
    fn default() -> Self {
        Self {
            enabled: false,
            bitrate: 64,
            mono: false,
            encode_baseline: false,
            tap: MonitorTap::Direct,
            spectrum: false,
        }
    }
}

impl PreviewConfig {
    pub fn validated(mut self) -> Self {
        if !BITRATES.contains(&self.bitrate) {
            self.bitrate = 64;
        }
        self
    }
}

type Create = unsafe extern "C" fn(c_int, c_int, c_int, *mut c_int) -> *mut c_void;
type DecodeCreate = unsafe extern "C" fn(c_int, c_int, *mut c_int) -> *mut c_void;
type Destroy = unsafe extern "C" fn(*mut c_void);
type Ctl = unsafe extern "C" fn(*mut c_void, c_int, ...) -> c_int;
type Encode = unsafe extern "C" fn(*mut c_void, *const f32, c_int, *mut u8, c_int) -> c_int;
type Decode = unsafe extern "C" fn(*mut c_void, *const u8, c_int, *mut f32, c_int, c_int) -> c_int;
type Version = unsafe extern "C" fn() -> *const c_char;

struct NativeOpus {
    encoder: Create,
    decoder: DecodeCreate,
    destroy_encoder: Destroy,
    destroy_decoder: Destroy,
    encoder_ctl: Ctl,
    encode: Encode,
    decode: Decode,
    version: Version,
    _lib: Library,
}

impl NativeOpus {
    fn load() -> Result<Arc<Self>, String> {
        let path = codec_path()?;
        // Load only an absolute application or explicitly configured path.
        // Windows also searches the selected library's parent for its dependencies.
        #[cfg(windows)]
        let lib = unsafe {
            libloading::os::windows::Library::load_with_flags(&path, 0x00000100 | 0x00001000)
        }
        .map(Library::from)
        .map_err(|e| format!("Could not load libopus: {e}"))?;
        #[cfg(not(windows))]
        let lib =
            unsafe { Library::new(&path) }.map_err(|e| format!("Could not load libopus: {e}"))?;
        unsafe fn symbol<T: Copy>(lib: &Library, name: &[u8]) -> Result<T, String> {
            Ok(*unsafe { lib.get::<T>(name) }.map_err(|e| format!("Invalid libopus API: {e}"))?)
        }
        // All signatures match the public libopus C API.
        unsafe {
            Ok(Arc::new(Self {
                encoder: symbol(&lib, b"opus_encoder_create\0")?,
                decoder: symbol(&lib, b"opus_decoder_create\0")?,
                destroy_encoder: symbol(&lib, b"opus_encoder_destroy\0")?,
                destroy_decoder: symbol(&lib, b"opus_decoder_destroy\0")?,
                encoder_ctl: symbol(&lib, b"opus_encoder_ctl\0")?,
                encode: symbol(&lib, b"opus_encode_float\0")?,
                decode: symbol(&lib, b"opus_decode_float\0")?,
                version: symbol(&lib, b"opus_get_version_string\0")?,
                _lib: lib,
            }))
        }
    }

    fn version(&self) -> String {
        unsafe { CStr::from_ptr((self.version)()) }
            .to_string_lossy()
            .into_owned()
    }
}

fn codec_path() -> Result<PathBuf, String> {
    if let Some(path) = std::env::var_os("DEFREAL_OPUS_DLL") {
        let path = PathBuf::from(path);
        return if path.is_absolute() {
            Ok(path)
        } else {
            Err("DEFREAL_OPUS_DLL must be absolute".into())
        };
    }
    let exe = std::env::current_exe().map_err(|e| e.to_string())?;
    let dir = exe.parent().ok_or("Application directory unavailable")?;
    let names = if cfg!(windows) {
        ["opus.dll", "libopus-0.dll"]
    } else {
        ["libopus.so.0", "libopus.dylib"]
    };
    if let Some(path) = names
        .into_iter()
        .map(|name| dir.join(name))
        .find(|path| path.is_file())
    {
        return Ok(path);
    }
    #[cfg(all(windows, target_arch = "x86_64"))]
    {
        // Cargo dev/test executables are not assembled by the Tauri bundler.
        // The Tauri bundler layout uses src-tauri/vendor; the extracted VOXTRIX
        // workspace keeps the same pinned runtime at native/vendor instead.
        for candidate in [
            "../../src-tauri/vendor/opus/windows-x64/opus.dll",
            "../../vendor/opus/windows-x64/opus.dll",
        ] {
            let vendored = PathBuf::from(env!("CARGO_MANIFEST_DIR")).join(candidate);
            if vendored.is_file() {
                return Ok(vendored);
            }
        }
    }
    Err("libopus unavailable. Reinstall DefReal or set DEFREAL_OPUS_DLL.".into())
}

pub fn codec_version() -> Result<String, String> {
    Ok(NativeOpus::load()?.version())
}

struct Codec {
    api: Arc<NativeOpus>,
    enc: NonNull<c_void>,
    dec: NonNull<c_void>,
    mono: bool,
    delay: usize,
    pcm: [f32; STEREO],
    packet: [u8; 4000],
}

impl Codec {
    fn open(api: Arc<NativeOpus>, cfg: PreviewConfig) -> Result<Self, String> {
        let channels = if cfg.mono { 1 } else { 2 };
        let mut error = 0;
        // 2048 = OPUS_APPLICATION_VOIP, 4002 = OPUS_SET_BITRATE,
        // 4006 = OPUS_SET_VBR and 4027 = OPUS_GET_LOOKAHEAD.
        let enc = NonNull::new(unsafe { (api.encoder)(RATE as c_int, channels, 2048, &mut error) })
            .ok_or_else(|| format!("Opus encoder creation failed ({error})"))?;
        let dec = NonNull::new(unsafe { (api.decoder)(RATE as c_int, channels, &mut error) });
        let Some(dec) = dec else {
            unsafe { (api.destroy_encoder)(enc.as_ptr()) };
            return Err(format!("Opus decoder creation failed ({error})"));
        };
        let mut codec = Self {
            api,
            enc,
            dec,
            mono: cfg.mono,
            delay: 0,
            pcm: [0.0; STEREO],
            packet: [0; 4000],
        };
        let mut delay: c_int = 0;
        let ctl = codec.api.encoder_ctl;
        let enc = codec.enc.as_ptr();
        if unsafe { ctl(enc, 4002, (cfg.bitrate * 1000) as c_int) } != 0
            || unsafe { ctl(enc, 4006, 1 as c_int) } != 0
            || unsafe { ctl(enc, 4027, &mut delay as *mut c_int) } != 0
            || !(0..FRAME as c_int).contains(&delay)
        {
            return Err("Opus rejected the preview configuration".into());
        }
        codec.delay = delay as usize;
        Ok(codec)
    }

    fn frame(
        &mut self,
        source: &[f32; STEREO],
        output: &mut [f32; STEREO],
    ) -> Result<usize, String> {
        let input = if self.mono {
            for (pcm, stereo) in self.pcm.iter_mut().zip(source.chunks_exact(2)) {
                *pcm = stereo[0] * 0.5 + stereo[1] * 0.5;
            }
            self.pcm.as_ptr()
        } else {
            source.as_ptr()
        };
        let bytes = unsafe {
            (self.api.encode)(
                self.enc.as_ptr(),
                input,
                FRAME as c_int,
                self.packet.as_mut_ptr(),
                self.packet.len() as c_int,
            )
        };
        if bytes < 0 {
            return Err(format!("Opus encoding failed ({bytes})"));
        }
        let frames = unsafe {
            (self.api.decode)(
                self.dec.as_ptr(),
                self.packet.as_ptr(),
                bytes,
                output.as_mut_ptr(),
                FRAME as c_int,
                0,
            )
        };
        if frames != FRAME as c_int {
            return Err(format!("Unexpected Opus decode length ({frames})"));
        }
        if self.mono {
            for i in (0..FRAME).rev() {
                output[i * 2] = output[i];
                output[i * 2 + 1] = output[i];
            }
        }
        Ok(bytes as usize)
    }
}

impl Drop for Codec {
    fn drop(&mut self) {
        unsafe {
            (self.api.destroy_encoder)(self.enc.as_ptr());
            (self.api.destroy_decoder)(self.dec.as_ptr());
        }
    }
}

/// Offline, time-aligned float PCM. Includes encoder padding to keep the tail.
pub fn roundtrip(
    source: &[f32],
    cfg: PreviewConfig,
    cancel: &AtomicBool,
) -> Result<(Vec<f32>, f32), String> {
    if source.len() % 2 != 0 || source.is_empty() {
        return Err("Expected nonempty stereo PCM".into());
    }
    let mut codec = Codec::open(NativeOpus::load()?, cfg.validated())?;
    let skip = codec.delay * 2;
    let mut input = [0.0; STEREO];
    let mut decoded = [0.0; STEREO];
    let mut result = Vec::with_capacity(source.len());
    let mut bytes = 0;
    let packets = (source.len() + skip).div_ceil(STEREO);
    for packet in 0..packets {
        if cancel.load(Relaxed) {
            return Err("Cancelled".into());
        }
        let start = packet * STEREO;
        input.fill(0.0);
        if start < source.len() {
            let count = (source.len() - start).min(STEREO);
            input[..count].copy_from_slice(&source[start..start + count]);
        }
        bytes += codec.frame(&input, &mut decoded)?;
        let from = skip.saturating_sub(start);
        let count = (source.len() - result.len()).min(STEREO - from);
        result.extend_from_slice(&decoded[from..from + count]);
    }
    Ok((result, bytes as f32 * 0.4 / packets as f32))
}

#[derive(Default)]
pub struct PreviewTelemetry {
    generation: AtomicU64,
    status: AtomicU32,
    input_drops: AtomicU64,
    output_drops: AtomicU64,
    errors: AtomicU64,
    bitrate: AtomicU32,
    delay: AtomicU32,
    timing: Timing,
    spectrum_valid: AtomicBool,
    remote_spectrum_valid: AtomicBool,
    spectrum_baseline: [AtomicU32; BANDS],
    spectrum_mastered: [AtomicU32; BANDS],
    spectrum_remote: [AtomicU32; BANDS],
}

#[derive(Clone, Debug, Serialize)]
pub struct PreviewSnapshot {
    pub status: &'static str,
    pub input_drops: u64,
    pub output_drops: u64,
    pub errors: u64,
    pub actual_kbps: Option<f32>,
    pub codec_delay_ms: Option<f32>,
    pub worker: TimingSnapshot,
    pub spectrum_baseline: Option<[f32; BANDS]>,
    pub spectrum_mastered: Option<[f32; BANDS]>,
    pub spectrum_remote: Option<[f32; BANDS]>,
}

impl PreviewTelemetry {
    pub fn clear(&self) {
        self.generation.fetch_add(1, AcqRel);
        self.status.store(0, Release);
        self.spectrum_valid.store(false, Release);
        self.remote_spectrum_valid.store(false, Release);
    }
    pub fn snapshot(&self) -> PreviewSnapshot {
        let code = self.status.load(Acquire);
        let read = |values: &[AtomicU32; BANDS]| {
            values.each_ref().map(|v| f32::from_bits(v.load(Relaxed)))
        };
        PreviewSnapshot {
            status: match code {
                1 => "buffering",
                2 => "active",
                3 => "libopus unavailable",
                4 => "codec error",
                5 => "worker unavailable",
                _ => "disabled",
            },
            input_drops: self.input_drops.load(Relaxed),
            output_drops: self.output_drops.load(Relaxed),
            errors: self.errors.load(Relaxed),
            actual_kbps: (code == 2).then(|| f32::from_bits(self.bitrate.load(Relaxed))),
            codec_delay_ms: (code == 2).then(|| self.delay.load(Relaxed) as f32 / 48.0),
            worker: self.timing.snapshot(),
            spectrum_baseline: self
                .spectrum_valid
                .load(Acquire)
                .then(|| read(&self.spectrum_baseline)),
            spectrum_mastered: self
                .spectrum_valid
                .load(Acquire)
                .then(|| read(&self.spectrum_mastered)),
            spectrum_remote: self
                .remote_spectrum_valid
                .load(Acquire)
                .then(|| read(&self.spectrum_remote)),
        }
    }
}

struct Input {
    config: PreviewConfig,
    generation: u64,
    sequence: u64,
    baseline: [f32; STEREO],
    mastered: [f32; STEREO],
}

struct Decoded {
    generation: u64,
    sequence: u64,
    pcm: [f32; STEREO],
    delta: [f32; STEREO],
}

pub struct Preview {
    input: HeapProd<Input>,
    output: HeapCons<Decoded>,
    stop: Arc<AtomicBool>,
    worker: Option<std::thread::JoinHandle<()>>,
    telemetry: Arc<SharedTelemetry>,
    config: PreviewConfig,
    generation: u64,
    input_index: usize,
    output_index: usize,
    buffered: bool,
    input_frame: Input,
    decoded: Option<Decoded>,
    last_sequence: Option<u64>,
}

impl Preview {
    pub fn is_available(&self) -> bool {
        self.worker
            .as_ref()
            .is_some_and(|worker| !worker.is_finished())
    }
    pub fn spawn(telemetry: Arc<SharedTelemetry>) -> Self {
        let (input, rx) = HeapRb::new(4).split();
        let (tx, output) = HeapRb::new(5).split();
        let stop = Arc::new(AtomicBool::new(false));
        let worker_stop = stop.clone();
        let worker_telemetry = telemetry.clone();
        let worker = std::thread::Builder::new()
            .name("defreal-opuscope".into())
            .spawn(move || run(rx, tx, worker_stop, worker_telemetry))
            .ok();
        Self {
            input,
            output,
            stop,
            worker,
            telemetry,
            config: PreviewConfig::default(),
            generation: 0,
            input_index: 0,
            output_index: 0,
            buffered: false,
            input_frame: Input {
                config: PreviewConfig::default(),
                generation: 0,
                sequence: 0,
                baseline: [0.0; STEREO],
                mastered: [0.0; STEREO],
            },
            decoded: None,
            last_sequence: None,
        }
    }

    pub fn configure(&mut self, config: PreviewConfig) {
        if self.config == config {
            return;
        }
        self.config = config.validated();
        self.generation = self.telemetry.preview.generation.fetch_add(1, AcqRel) + 1;
        self.input_frame.config = self.config;
        self.input_frame.generation = self.generation;
        self.input_frame.sequence = 0;
        self.input_index = 0;
        self.output_index = 0;
        self.buffered = false;
        self.decoded = None;
        self.last_sequence = None;
        self.output.clear();
        self.telemetry.preview.spectrum_valid.store(false, Release);
        self.telemetry
            .preview
            .remote_spectrum_valid
            .store(false, Release);
        self.telemetry.preview.status.store(
            if self.config.enabled {
                if self.is_available() {
                    1
                } else {
                    5
                }
            } else {
                0
            },
            Release,
        );
        if let Some(worker) = &self.worker {
            worker.thread().unpark();
        }
    }

    pub fn submit(&mut self, baseline: [f32; 2], mastered: [f32; 2]) {
        if !(self.config.enabled || self.config.spectrum) {
            return;
        }
        let range = self.input_index..self.input_index + 2;
        self.input_frame.baseline[range.clone()].copy_from_slice(&baseline);
        self.input_frame.mastered[range].copy_from_slice(&mastered);
        self.input_index += 2;
        if self.input_index == STEREO {
            if !self.is_available() {
                self.input_index = 0;
                if self.config.enabled {
                    self.telemetry.preview.status.store(5, Release);
                }
                return;
            }
            if !self.input.is_full() {
                let frame = Input { ..self.input_frame };
                let _ = self.input.try_push(frame);
            } else {
                self.telemetry.preview.input_drops.fetch_add(1, Relaxed);
            }
            self.input_frame.sequence += 1;
            self.input_index = 0;
        }
    }

    pub fn monitor(&mut self) -> Option<[f32; 2]> {
        if !self.config.enabled {
            return None;
        }
        if self.decoded.is_none() {
            if !self.buffered && self.output.occupied_len() < 2 {
                return None;
            }
            while let Some(packet) = self.output.try_pop() {
                if packet.generation != self.generation {
                    continue;
                }
                if self
                    .last_sequence
                    .is_some_and(|seq| seq + 1 != packet.sequence)
                {
                    self.buffered = false;
                    self.last_sequence = None;
                    return None;
                }
                self.last_sequence = Some(packet.sequence);
                self.decoded = Some(packet);
                self.buffered = true;
                break;
            }
            if self.decoded.is_none() {
                self.buffered = false;
                self.last_sequence = None;
            }
        }
        let packet = self.decoded.as_ref()?;
        let pcm = if self.config.tap == MonitorTap::Delta {
            &packet.delta
        } else {
            &packet.pcm
        };
        let pair = [pcm[self.output_index], pcm[self.output_index + 1]];
        self.output_index += 2;
        if self.output_index == STEREO {
            self.decoded = None;
            self.output_index = 0;
        }
        Some(pair)
    }
}

impl Drop for Preview {
    fn drop(&mut self) {
        self.stop.store(true, Release);
        if let Some(worker) = self.worker.take() {
            worker.thread().unpark();
        }
    }
}

fn run(
    mut input: HeapCons<Input>,
    mut output: HeapProd<Decoded>,
    stop: Arc<AtomicBool>,
    tel: Arc<SharedTelemetry>,
) {
    let stats = &tel.preview;
    let mut generation = u64::MAX;
    let mut sequence = u64::MAX;
    let mut codec = None;
    let mut failed = false;
    let mut kbps: f32 = 0.0;
    let mut previous = [0.0; STEREO];
    let mut spectrum = Spectrum::new();
    while !stop.load(Acquire) {
        let Some(packet) = input.try_pop() else {
            if generation != stats.generation.load(Acquire) {
                codec = None;
            }
            std::thread::park_timeout(Duration::from_millis(
                if generation == stats.generation.load(Acquire) || stats.status.load(Acquire) == 1 {
                    2
                } else {
                    20
                },
            ));
            continue;
        };
        if stats.generation.load(Acquire) != packet.generation {
            continue;
        }
        let start = Instant::now();
        if generation != packet.generation {
            failed = false;
            generation = packet.generation;
            sequence = u64::MAX;
        }
        if sequence.wrapping_add(1) != packet.sequence || packet.sequence == 0 {
            codec = None;
            kbps = 0.0;
            previous.fill(0.0);
        }
        sequence = packet.sequence;
        let cfg = packet.config;
        let mut remote = None;
        if cfg.enabled && !failed {
            if codec.is_none() {
                match NativeOpus::load() {
                    Ok(api) => match Codec::open(api, cfg) {
                        Ok(new) => codec = Some(new),
                        Err(_) => {
                            failed = true;
                            publish_error(stats, generation, 4);
                        }
                    },
                    Err(_) => {
                        failed = true;
                        publish_error(stats, generation, 3);
                    }
                }
            }
            if let Some(codec) = codec.as_mut() {
                let source = if cfg.encode_baseline {
                    &packet.baseline
                } else {
                    &packet.mastered
                };
                let mut decoded = Decoded {
                    generation,
                    sequence,
                    pcm: [0.0; STEREO],
                    delta: [0.0; STEREO],
                };
                match codec.frame(source, &mut decoded.pcm) {
                    Ok(bytes) if stats.generation.load(Acquire) == generation => {
                        if kbps == 0.0 {
                            kbps = bytes as f32 * 0.4;
                        }
                        kbps += (bytes as f32 * 0.4 - kbps) * 0.05;
                        stats.bitrate.store(kbps.to_bits(), Relaxed);
                        stats.delay.store(codec.delay as u32, Relaxed);
                        stats.status.store(2, Release);
                        tel.truth.signals[REMOTE].publish(SignalBlock::samples(&decoded.pcm));
                        if cfg.tap == MonitorTap::Delta {
                            for i in 0..FRAME {
                                let (reference, offset) = if i < codec.delay {
                                    (&previous, FRAME + i - codec.delay)
                                } else {
                                    (source, i - codec.delay)
                                };
                                let l = reference[2 * offset];
                                let r = reference[2 * offset + 1];
                                let dry = if cfg.mono { [(l + r) * 0.5; 2] } else { [l, r] };
                                for (ch, d) in dry.into_iter().enumerate() {
                                    decoded.delta[2 * i + ch] =
                                        ((d - decoded.pcm[2 * i + ch]) * 0.25).clamp(-0.5, 0.5);
                                }
                            }
                            previous.copy_from_slice(source);
                        }
                        remote = Some(decoded);
                    }
                    Ok(_) => {}
                    Err(_) => {
                        failed = true;
                        publish_error(stats, generation, 4);
                    }
                }
            }
        }
        if stats.generation.load(Acquire) != generation {
            continue;
        }
        if cfg.spectrum && sequence % 6 == 0 {
            spectrum.measure(&packet.baseline, &stats.spectrum_baseline);
            spectrum.measure(&packet.mastered, &stats.spectrum_mastered);
            stats.spectrum_valid.store(true, Release);
            if let Some(decoded) = &remote {
                spectrum.measure(&decoded.pcm, &stats.spectrum_remote);
                stats.remote_spectrum_valid.store(true, Release);
            }
        }
        if matches!(cfg.tap, MonitorTap::Remote | MonitorTap::Delta) {
            if let Some(decoded) = remote {
                if output.try_push(decoded).is_err() {
                    stats.output_drops.fetch_add(1, Relaxed);
                }
            }
        }
        stats
            .timing
            .add(start.elapsed().as_nanos().div_ceil(1000) as u64);
    }
}

fn publish_error(stats: &PreviewTelemetry, generation: u64, code: u32) {
    if stats.generation.load(Acquire) == generation {
        stats.errors.fetch_add(1, Relaxed);
        stats.status.store(code, Release);
    }
}

struct Spectrum {
    fft: Arc<dyn realfft::RealToComplex<f32>>,
    input: Vec<f32>,
    output: Vec<realfft::num_complex::Complex32>,
    scratch: Vec<realfft::num_complex::Complex32>,
    window: Vec<f32>,
}

impl Spectrum {
    fn new() -> Self {
        let fft = RealFftPlanner::new().plan_fft_forward(FRAME);
        Self {
            input: fft.make_input_vec(),
            output: fft.make_output_vec(),
            scratch: fft.make_scratch_vec(),
            window: (0..FRAME)
                .map(|i| 0.5 - 0.5 * (std::f32::consts::TAU * i as f32 / FRAME as f32).cos())
                .collect(),
            fft,
        }
    }

    fn measure(&mut self, pcm: &[f32; STEREO], bands: &[AtomicU32; BANDS]) {
        for (i, pair) in pcm.chunks_exact(2).enumerate() {
            self.input[i] = (pair[0] + pair[1]) * 0.5 * self.window[i];
        }
        if self
            .fft
            .process_with_scratch(&mut self.input, &mut self.output, &mut self.scratch)
            .is_err()
        {
            return;
        }
        for (i, band) in bands.iter().enumerate() {
            let bin =
                |index: usize| (80.0 * 225.0f32.powf(index as f32 / BANDS as f32) / 50.0) as usize;
            let start = bin(i).max(1);
            let end = bin(i + 1).max(start + 1);
            let peak = self.output[start..end]
                .iter()
                .map(|c| c.norm())
                .fold(0.0, f32::max);
            let db = defreal_dsp::envelope::to_db(peak * 4.0 / FRAME as f32).max(-90.0);
            band.store(db.to_bits(), Relaxed);
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    #[cfg_attr(
        not(all(windows, target_arch = "x86_64")),
        ignore = "requires libopus; set DEFREAL_OPUS_DLL"
    )]
    fn reference_codec_handles_all_rates_and_channels() {
        println!("{}", codec_version().unwrap());
        let input = (0..5463)
            .flat_map(|i| {
                let s = (std::f32::consts::TAU * 440.0 * i as f32 / 48000.0).sin() * 0.2;
                [s, s * 0.6]
            })
            .collect::<Vec<_>>();
        for bitrate in BITRATES {
            for mono in [false, true] {
                let (output, actual) = roundtrip(
                    &input,
                    PreviewConfig {
                        bitrate,
                        mono,
                        ..PreviewConfig::default()
                    },
                    &AtomicBool::new(false),
                )
                .unwrap();
                assert_eq!(input.len(), output.len());
                assert_ne!(input, output);
                assert!(actual.is_finite() && actual > 0.0);
                let score = input.iter().zip(&output).map(|(a, b)| a * b).sum::<f32>();
                assert!(
                    score > 10.0,
                    "unaligned roundtrip {bitrate} {mono}: {score}"
                );
            }
        }
    }
}
