//! Explicit, bounded tap export with the configuration embedded in one WAV.

use ringbuf::traits::{Consumer, Producer, Split};
use ringbuf::{HeapProd, HeapRb};
use serde::{Deserialize, Serialize};
use std::io::{BufWriter, Seek, SeekFrom, Write};
use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering::*};
use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant, SystemTime, UNIX_EPOCH};

const CANCELLED: &str = "Cancelled.";

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize, Deserialize)]
#[serde(rename_all = "kebab-case")]
pub enum Tap {
    Raw,
    Acoustic,
    Baseline,
    Mastered,
    Endpoint,
    Remote,
    Delta,
}

#[derive(Default)]
pub struct TapCapture {
    latest: Mutex<Option<Arc<Job>>>,
}

struct Job {
    stopped: AtomicBool,
    finished: AtomicBool,
    full: AtomicBool,
    first_position: AtomicU64,
    first_timestamp_ms: AtomicU64,
    written: AtomicU64,
    result: Mutex<Option<Result<String, String>>>,
}

#[derive(Serialize)]
pub struct TapStatus {
    pub state: &'static str,
    pub frames: u64,
    pub detail: Option<String>,
}

pub struct TapWriter {
    pub tap: Tap,
    queue: HeapProd<[f32; 2]>,
    job: Arc<Job>,
    sent: u64,
    limit: u64,
}

impl TapWriter {
    pub fn frame(&mut self, position: u64, pcm: [f32; 2]) -> bool {
        if self.job.stopped.load(Relaxed) || self.sent >= self.limit {
            return false;
        }
        if self.sent == 0 {
            self.job.first_position.store(position, Relaxed);
            self.job.first_timestamp_ms.store(unix_ms(), Relaxed);
        }
        if self.queue.try_push(pcm).is_err() {
            self.job.full.store(true, Release);
            return false;
        }
        self.sent += 1;
        self.sent < self.limit
    }
}

impl Drop for TapWriter {
    fn drop(&mut self) {
        self.job.finished.store(true, Release);
    }
}

impl TapCapture {
    pub fn start(
        &self,
        tap: Tap,
        path: PathBuf,
        rate: u32,
        channels: u16,
        metadata: serde_json::Value,
    ) -> Result<TapWriter, String> {
        if !valid_destination(&path) {
            return Err("Enter an absolute path ending in .wav.".into());
        }
        if path.exists() {
            return Err("Choose a new WAV filename.".into());
        }
        let parent = path.parent().ok_or("Choose an output directory.")?;
        let temporary = tempfile::NamedTempFile::new_in(parent).map_err(|err| err.to_string())?;
        let limit = u64::from(rate) * 5;
        let (queue, mut input) = HeapRb::<[f32; 2]>::new(rate as usize / 2).split();
        let mut latest = self.latest.lock().unwrap();
        if let Some(old) = latest.as_ref() {
            if !old.stopped.load(Acquire) && old.result.lock().unwrap().is_none() {
                return Err("A tap capture is already running.".into());
            }
        }
        let job = Arc::new(Job {
            stopped: AtomicBool::new(false),
            finished: AtomicBool::new(false),
            full: AtomicBool::new(false),
            first_position: AtomicU64::new(0),
            first_timestamp_ms: AtomicU64::new(0),
            written: AtomicU64::new(0),
            result: Mutex::new(None),
        });
        let worker_job = job.clone();
        std::thread::Builder::new().name("defreal-tap-export".into()).spawn(move || {
            let job = worker_job;
            let run = || {
                let mut temporary = temporary;
                let mut writer = hound::WavWriter::new(BufWriter::new(temporary.as_file_mut()), hound::WavSpec {
                    channels, sample_rate: rate, bits_per_sample: 32, sample_format: hound::SampleFormat::Float,
                }).map_err(|err| err.to_string())?;
                let start = Instant::now();
                let mut frames = 0;
                while frames < limit {
                    if job.stopped.load(Acquire) { return Err(CANCELLED.into()); }
                    let closed = job.finished.load(Acquire);
                    while let Some(pcm) = input.try_pop() {
                        for sample in pcm.into_iter().take(channels as usize) {
                            writer.write_sample(sample).map_err(|err| err.to_string())?;
                        }
                        frames += 1;
                    }
                    job.written.store(frames, Relaxed);
                    if job.full.load(Acquire) { return Err("The tap queue overflowed.".into()); }
                    if frames >= limit { break; }
                    if closed || start.elapsed() > Duration::from_secs(15) {
                        job.stopped.store(true, Release);
                        return Err("The selected tap stopped before five seconds of PCM arrived.".into());
                    }
                    std::thread::sleep(Duration::from_millis(8));
                }
                writer.finalize().map_err(|err| err.to_string())?;
                let report = serde_json::json!({
                    "tap": tap, "sample_rate": rate, "channels": channels, "frame_count": frames,
                    "sample_format": "f32", "first_sample_position": job.first_position.load(Relaxed),
                    "timestamp_unix_ms": job.first_timestamp_ms.load(Relaxed),
                    "initial_context": metadata
                });
                let json = serde_json::to_vec(&report).map_err(|err| err.to_string())?;
                append_metadata(temporary.as_file_mut(), &json).map_err(|err| err.to_string())?;
                // Commit cancellation and publication under the same lock.
                let mut result = job.result.lock().unwrap();
                if job.stopped.load(Acquire) { return Err(CANCELLED.into()); }
                temporary.persist_noclobber(&path).map_err(|err| err.to_string())?;
                *result = Some(Ok(path.display().to_string()));
                Ok(())
            };
            if let Err(err) = run() {
                *job.result.lock().unwrap() = Some(Err(err));
            }
        }).map_err(|err| err.to_string())?;
        *latest = Some(job.clone());
        Ok(TapWriter {
            tap,
            queue,
            job,
            sent: 0,
            limit,
        })
    }

    pub fn status(&self) -> TapStatus {
        let latest = self.latest.lock().unwrap();
        let Some(job) = latest.as_ref() else {
            return TapStatus {
                state: "idle",
                frames: 0,
                detail: None,
            };
        };
        let result = job.result.lock().unwrap();
        let (state, detail) = match result.as_ref() {
            Some(Ok(path)) => ("saved", Some(path.clone())),
            Some(Err(error)) if error == CANCELLED => ("cancelled", None),
            Some(Err(error)) => ("error", Some(error.clone())),
            None if job.stopped.load(Acquire) => ("cancelled", None),
            None => ("recording", None),
        };
        TapStatus {
            state,
            frames: job.written.load(Relaxed),
            detail,
        }
    }

    pub fn cancel(&self) {
        if let Some(job) = self.latest.lock().unwrap().as_ref() {
            let result = job.result.lock().unwrap();
            if result.is_none() {
                job.stopped.store(true, Release);
            }
        }
    }
}

fn unix_ms() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map_or(0, |d| d.as_millis() as u64)
}

fn append_metadata(file: &mut std::fs::File, json: &[u8]) -> std::io::Result<()> {
    file.seek(SeekFrom::End(0))?;
    file.write_all(b"drmd")?;
    file.write_all(&(json.len() as u32).to_le_bytes())?;
    file.write_all(json)?;
    if json.len() % 2 != 0 {
        file.write_all(&[0])?;
    }
    let end = file.stream_position()?;
    file.seek(SeekFrom::Start(4))?;
    file.write_all(&((end - 8) as u32).to_le_bytes())?;
    file.sync_all()
}

fn valid_destination(path: &Path) -> bool {
    path.is_absolute()
        && path
            .extension()
            .is_some_and(|ext| ext.eq_ignore_ascii_case("wav"))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn tap_wav_exposes_its_first_sample_position_and_settings() {
        let directory = tempfile::tempdir().unwrap();
        let path = directory.path().join("reference.wav");
        let service = TapCapture::default();
        let mut writer = service
            .start(
                Tap::Raw,
                path.clone(),
                480,
                1,
                serde_json::json!({ "preset": "Test" }),
            )
            .unwrap();
        for frame in 0..2400 {
            assert_eq!(writer.frame(frame + 123, [0.125, 0.0]), frame < 2399);
            if frame % 60 == 59 {
                let start = Instant::now();
                while service.status().frames <= frame && start.elapsed() < Duration::from_secs(2) {
                    std::thread::sleep(Duration::from_millis(5));
                }
            }
        }
        drop(writer);
        let start = Instant::now();
        while service.status().state == "recording" && start.elapsed() < Duration::from_secs(2) {
            std::thread::sleep(Duration::from_millis(5));
        }
        let status = service.status();
        assert_eq!(status.state, "saved", "{:?}", status.detail);
        assert_eq!(hound::WavReader::open(&path).unwrap().duration(), 2400);
        let bytes = std::fs::read(path).unwrap();
        let data_end = 44 + 2400 * 4;
        let offset = bytes[data_end..]
            .windows(4)
            .position(|window| window == b"drmd")
            .unwrap()
            + data_end;
        let length = u32::from_le_bytes(bytes[offset + 4..offset + 8].try_into().unwrap()) as usize;
        let json: serde_json::Value =
            serde_json::from_slice(&bytes[offset + 8..offset + 8 + length]).unwrap();
        assert_eq!(json["first_sample_position"], 123);
        assert_eq!(json["initial_context"]["preset"], "Test");
    }
}
