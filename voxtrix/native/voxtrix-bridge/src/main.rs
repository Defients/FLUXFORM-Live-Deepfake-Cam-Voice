use serde::Serialize;
use serde_json::json;
use std::collections::HashMap;
use std::ffi::c_void;
use std::fs::File;
use std::path::{Path, PathBuf};
use std::process::{Child, Command, Stdio};
use std::os::windows::process::CommandExt;
use std::ptr;
use std::thread;
use std::time::{Duration, Instant};

use windows_sys::Win32::Foundation::{CloseHandle, INVALID_HANDLE_VALUE, WAIT_OBJECT_0, WAIT_TIMEOUT, HANDLE};
use windows_sys::Win32::System::Memory::{CreateFileMappingW, MapViewOfFile, UnmapViewOfFile, FILE_MAP_ALL_ACCESS, PAGE_READWRITE};
use windows_sys::Win32::System::Threading::{CreateEventW, SetEvent, WaitForSingleObject, CREATE_NO_WINDOW};

const MAGIC: u32 = 0x5056_4352;
// matches the worker's strict v2 check; this legacy dev bridge never
// writes the ambient-passthrough flag, so it never passes raw audio
const PROTOCOL_VERSION: u32 = 2;
const HEADER_BYTES: usize = 4096;
const MAX_FRAMES: usize = 131072;
const MAP_BYTES: usize = HEADER_BYTES + MAX_FRAMES * 4 * 2;
const INPUT_OFFSET: usize = HEADER_BYTES;
const OUTPUT_OFFSET: usize = HEADER_BYTES + MAX_FRAMES * 4;
const STATUS_TEXT_OFFSET: usize = 128;
const STATUS_TEXT_BYTES: usize = 512;
const STATUS_READY: i32 = 3;
const STATUS_STOP: i32 = -2;

type BridgeResult<T> = Result<T, Box<dyn std::error::Error>>;

fn wide(text: &str) -> Vec<u16> {
    text.encode_utf16().chain(std::iter::once(0)).collect()
}

struct OwnedHandle(HANDLE);
impl Drop for OwnedHandle {
    fn drop(&mut self) {
        unsafe {
            if !self.0.is_null() {
                CloseHandle(self.0);
            }
        }
    }
}

struct SharedMap {
    _mapping: OwnedHandle,
    view: *mut c_void,
}
impl Drop for SharedMap {
    fn drop(&mut self) {
        unsafe {
            if !self.view.is_null() {
                UnmapViewOfFile(windows_sys::Win32::System::Memory::MEMORY_MAPPED_VIEW_ADDRESS { Value: self.view });
            }
        }
    }
}

impl SharedMap {
    fn create(name: &str) -> BridgeResult<Self> {
        let name_w = wide(name);
        unsafe {
            let mapping = CreateFileMappingW(
                INVALID_HANDLE_VALUE,
                ptr::null(),
                PAGE_READWRITE,
                0,
                MAP_BYTES as u32,
                name_w.as_ptr(),
            );
            if mapping.is_null() {
                return Err(format!("CreateFileMappingW failed: {}", std::io::Error::last_os_error()).into());
            }
            let mapping = OwnedHandle(mapping);
            let view_addr = MapViewOfFile(mapping.0, FILE_MAP_ALL_ACCESS, 0, 0, MAP_BYTES);
            if view_addr.Value.is_null() {
                return Err(format!("MapViewOfFile failed: {}", std::io::Error::last_os_error()).into());
            }
            ptr::write_bytes(view_addr.Value as *mut u8, 0, MAP_BYTES);
            let shared = Self { _mapping: mapping, view: view_addr.Value };
            shared.write_u32(0, MAGIC);
            shared.write_u32(4, PROTOCOL_VERSION);
            shared.write_i32(8, 1);
            Ok(shared)
        }
    }

    fn write<T: Copy>(&self, offset: usize, value: T) {
        unsafe { ptr::write_unaligned((self.view as *mut u8).add(offset) as *mut T, value) }
    }
    fn read<T: Copy>(&self, offset: usize) -> T {
        unsafe { ptr::read_unaligned((self.view as *const u8).add(offset) as *const T) }
    }
    fn write_u32(&self, offset: usize, value: u32) { self.write(offset, value) }
    fn write_i32(&self, offset: usize, value: i32) { self.write(offset, value) }
    fn write_f32(&self, offset: usize, value: f32) { self.write(offset, value) }
    fn read_u32(&self, offset: usize) -> u32 { self.read(offset) }
    fn read_i32(&self, offset: usize) -> i32 { self.read(offset) }
    fn read_f32(&self, offset: usize) -> f32 { self.read(offset) }

    fn write_audio(&self, offset: usize, data: &[f32]) {
        unsafe {
            ptr::copy_nonoverlapping(data.as_ptr(), (self.view as *mut u8).add(offset) as *mut f32, data.len());
        }
    }
    fn read_audio(&self, offset: usize, data: &mut [f32]) {
        unsafe {
            ptr::copy_nonoverlapping((self.view as *const u8).add(offset) as *const f32, data.as_mut_ptr(), data.len());
        }
    }
    fn status_text(&self) -> String {
        let mut bytes = vec![0u8; STATUS_TEXT_BYTES];
        unsafe {
            ptr::copy_nonoverlapping((self.view as *const u8).add(STATUS_TEXT_OFFSET), bytes.as_mut_ptr(), bytes.len());
        }
        let end = bytes.iter().position(|b| *b == 0).unwrap_or(bytes.len());
        String::from_utf8_lossy(&bytes[..end]).to_string()
    }
}

struct EventHandle(OwnedHandle);
impl EventHandle {
    fn create(name: &str) -> BridgeResult<Self> {
        let name_w = wide(name);
        unsafe {
            let handle = CreateEventW(ptr::null(), 0, 0, name_w.as_ptr());
            if handle.is_null() {
                return Err(format!("CreateEventW failed: {}", std::io::Error::last_os_error()).into());
            }
            Ok(Self(OwnedHandle(handle)))
        }
    }
    fn set(&self) -> BridgeResult<()> {
        unsafe {
            if SetEvent((self.0).0) == 0 {
                return Err(format!("SetEvent failed: {}", std::io::Error::last_os_error()).into());
            }
        }
        Ok(())
    }
    fn wait(&self, ms: u32) -> u32 {
        unsafe { WaitForSingleObject((self.0).0, ms) }
    }
}

fn read_wav_mono(path: &Path) -> BridgeResult<(Vec<f32>, u32)> {
    let mut reader = hound::WavReader::open(path)?;
    let spec = reader.spec();
    let channels = spec.channels.max(1) as usize;
    let samples: Vec<f32> = match (spec.sample_format, spec.bits_per_sample) {
        (hound::SampleFormat::Float, 32) => reader.samples::<f32>().collect::<Result<_, _>>()?,
        (hound::SampleFormat::Int, 16) => reader.samples::<i16>().map(|s| s.map(|v| v as f32 / 32768.0)).collect::<Result<_, _>>()?,
        (fmt, bits) => return Err(format!("unsupported wav format {fmt:?}/{bits}").into()),
    };
    if samples.is_empty() { return Err("empty input".into()); }
    let frames = samples.len() / channels;
    let mut mono = vec![0.0f32; frames];
    for f in 0..frames {
        let mut acc = 0.0;
        for c in 0..channels { acc += samples[f * channels + c]; }
        mono[f] = acc / channels as f32;
    }
    Ok((mono, spec.sample_rate))
}

fn write_wav_mono(path: &Path, data: &[f32], rate: u32) -> BridgeResult<()> {
    if let Some(parent) = path.parent() { std::fs::create_dir_all(parent)?; }
    let spec = hound::WavSpec { channels: 1, sample_rate: rate, bits_per_sample: 32, sample_format: hound::SampleFormat::Float };
    let mut writer = hound::WavWriter::create(path, spec)?;
    for sample in data { writer.write_sample(*sample)?; }
    writer.finalize()?;
    Ok(())
}

fn parse_args() -> HashMap<String, String> {
    let mut out = HashMap::new();
    let args: Vec<String> = std::env::args().skip(1).collect();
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

fn req<'a>(args: &'a HashMap<String, String>, key: &str) -> BridgeResult<&'a str> {
    args.get(key).map(|s| s.as_str()).ok_or_else(|| format!("missing --{key}").into())
}

fn num<T>(args: &HashMap<String, String>, key: &str, default: T) -> T
where
    T: std::str::FromStr + Copy,
{
    args.get(key).and_then(|s| s.parse::<T>().ok()).unwrap_or(default)
}

fn calculate_block_frames(sample_rate: u32, block_ms: f32) -> usize {
    // Must match the worker (and NeuralConfig::block_frames): f64 math with
    // ties-to-even rounding — half-quantum block sizes like 185 ms (18.5 zc
    // units at 48 kHz) otherwise produce a frame count the worker rejects.
    let zc = (sample_rate / 100).max(1) as f64;
    ((block_ms as f64 / 1000.0 * sample_rate as f64 / zc).round_ties_even() * zc) as usize
}

#[derive(Serialize)]
struct BridgeReport {
    status: String,
    input: String,
    output: String,
    sample_rate: u32,
    frames: usize,
    blocks: usize,
    block_frames: usize,
    roundtrip_ms_mean: f32,
    roundtrip_ms_p95: f32,
    worker_infer_ms_mean: f32,
    worker_infer_ms_p95: f32,
    load_wait_ms: f32,
    output_peak: f32,
    output_finite: bool,
}

fn mean(v: &[f32]) -> f32 {
    if v.is_empty() { 0.0 } else { v.iter().sum::<f32>() / v.len() as f32 }
}

fn p95(v: &[f32]) -> f32 {
    if v.is_empty() { 0.0 } else { v[((v.len() - 1) as f32 * 0.95) as usize] }
}

fn main() {
    if let Err(error) = run() {
        eprintln!("voxtrix-bridge failed: {error}");
        std::process::exit(1);
    }
}

fn run() -> BridgeResult<()> {
    let args = parse_args();
    let python = req(&args, "python")?;
    let worker = req(&args, "worker")?;
    let core = req(&args, "core")?;
    let model = req(&args, "model")?;
    let input_path = PathBuf::from(req(&args, "input")?);
    let output_path = PathBuf::from(req(&args, "output")?);
    let report_path = args.get("report").map(PathBuf::from);
    let index = args.get("index").cloned().unwrap_or_default();
    let pitch = num(&args, "pitch", 0.0f32);
    let formant = num(&args, "formant", 0.0f32);
    let index_rate = num(&args, "index-rate", 0.0f32);
    let rms_mix = num(&args, "rms-mix", 0.5f32);
    let threshold = num(&args, "threshold", -60.0f32);
    let block_ms = num(&args, "block-ms", 130.0f32);
    let crossfade_ms = num(&args, "crossfade-ms", 80.0f32);
    let extra_ms = num(&args, "extra-ms", 2000.0f32);
    let seed = num(&args, "seed", 1337i32);
    let f0_method = num(&args, "f0-method", 0u32);

    let (source, sample_rate) = read_wav_mono(&input_path)?;
    let block_frames = calculate_block_frames(sample_rate, block_ms);
    if block_frames == 0 || block_frames > MAX_FRAMES {
        return Err("invalid block frame count".into());
    }

    let pid = std::process::id();
    let unique = format!(
        "{}_{}",
        pid,
        std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH)?.as_millis()
    );
    let map_name = format!(r"Local\VOXTRIX_{}_map", unique);
    let request_name = format!(r"Local\VOXTRIX_{}_request", unique);
    let response_name = format!(r"Local\VOXTRIX_{}_response", unique);
    let shared = SharedMap::create(&map_name)?;
    let request = EventHandle::create(&request_name)?;
    let response = EventHandle::create(&response_name)?;

    let config_dir = std::env::temp_dir().join("voxtrix");
    std::fs::create_dir_all(&config_dir)?;
    let config_path = config_dir.join(format!("bridge_{}.json", unique));
    let config = json!({
        "rvc_root": core,
        "model_path": model,
        "index_path": index,
        "sample_rate": sample_rate,
        "block_ms": block_ms,
        "crossfade_ms": crossfade_ms,
        "extra_ms": extra_ms,
        "seed": seed,
    });
    std::fs::write(&config_path, serde_json::to_vec_pretty(&config)?)?;
    let log_path = config_dir.join(format!("bridge_{}.process.log", unique));
    let log_file = File::create(&log_path)?;

    let mut child: Child = Command::new(python)
        .arg("-I")
        .arg(worker)
        .arg("--map").arg(&map_name)
        .arg("--request").arg(&request_name)
        .arg("--response").arg(&response_name)
        .arg("--config").arg(&config_path)
        .stdout(Stdio::from(log_file.try_clone()?))
        .stderr(Stdio::from(log_file))
        .creation_flags(CREATE_NO_WINDOW)
        .spawn()?;

    let load_start = Instant::now();
    let mut ready = false;
    while load_start.elapsed() < Duration::from_secs(180) {
        let status = shared.read_i32(8);
        if status == STATUS_READY {
            ready = true;
            break;
        }
        if status < 0 && status != STATUS_STOP {
            return Err(format!("worker error: {}", shared.status_text()).into());
        }
        if let Some(exit) = child.try_wait()? {
            return Err(format!("worker exited before readiness: {exit}; log {}", log_path.display()).into());
        }
        thread::sleep(Duration::from_millis(50));
    }
    if !ready {
        return Err("worker readiness timeout".into());
    }
    let load_wait_ms = load_start.elapsed().as_secs_f32() * 1000.0;

    let frames = source.len();
    let blocks = frames.div_ceil(block_frames);
    let padded_len = blocks * block_frames;
    let mut padded = source.clone();
    padded.resize(padded_len, 0.0);
    let mut converted = vec![0.0f32; padded_len];
    let mut roundtrip = Vec::with_capacity(blocks);
    let mut worker_times = Vec::with_capacity(blocks);
    let mut sequence = 0u32;

    for block in 0..blocks {
        let start = block * block_frames;
        let chunk = &padded[start..start + block_frames];
        sequence += 1;
        shared.write_u32(12, sequence);
        shared.write_u32(20, block_frames as u32);
        shared.write_u32(24, sample_rate);
        shared.write_f32(32, pitch);
        shared.write_f32(36, formant);
        shared.write_f32(40, index_rate);
        shared.write_f32(44, rms_mix);
        shared.write_f32(48, threshold);
        shared.write_u32(52, 0);

        shared.write_u32(64, f0_method);
        shared.write_audio(INPUT_OFFSET, chunk);
        let t0 = Instant::now();
        request.set()?;
        let wait = response.wait(5000.max((block_ms * 8.0) as u32));
        if wait == WAIT_TIMEOUT {
            return Err(format!("worker response timeout at block {block}").into());
        }
        if wait != WAIT_OBJECT_0 {
            return Err(format!("worker response wait failed at block {block}: {wait}").into());
        }
        if shared.read_u32(16) != sequence {
            return Err(format!("sequence mismatch at block {block}").into());
        }
        let status = shared.read_i32(8);
        if status < 0 {
            return Err(format!("worker error at block {block}: {}", shared.status_text()).into());
        }
        worker_times.push(shared.read_f32(56));
        shared.read_audio(OUTPUT_OFFSET, &mut converted[start..start + block_frames]);
        roundtrip.push(t0.elapsed().as_secs_f32() * 1000.0);
    }

    shared.write_i32(8, STATUS_STOP);
    request.set()?;
    let stop_deadline = Instant::now();
    loop {
        if child.try_wait()?.is_some() {
            break;
        }
        if stop_deadline.elapsed() > Duration::from_secs(4) {
            let _ = child.kill();
            break;
        }
        thread::sleep(Duration::from_millis(40));
    }

    converted.truncate(frames);
    write_wav_mono(&output_path, &converted, sample_rate)?;
    roundtrip.sort_by(|a, b| a.partial_cmp(b).unwrap());
    worker_times.sort_by(|a, b| a.partial_cmp(b).unwrap());
    let output_peak = converted.iter().fold(0.0f32, |m, s| m.max(s.abs()));
    let report = BridgeReport {
        status: "passed".into(),
        input: input_path.display().to_string(),
        output: output_path.display().to_string(),
        sample_rate,
        frames,
        blocks,
        block_frames,
        roundtrip_ms_mean: mean(&roundtrip),
        roundtrip_ms_p95: p95(&roundtrip),
        worker_infer_ms_mean: mean(&worker_times),
        worker_infer_ms_p95: p95(&worker_times),
        load_wait_ms,
        output_peak,
        output_finite: converted.iter().all(|s| s.is_finite()),
    };
    let text = serde_json::to_string_pretty(&report)?;
    if let Some(path) = report_path {
        if let Some(parent) = path.parent() {
            std::fs::create_dir_all(parent)?;
        }
        std::fs::write(path, &text)?;
    }
    println!("{text}");
    Ok(())
}
