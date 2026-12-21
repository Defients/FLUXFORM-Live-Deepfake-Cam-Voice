use std::ffi::c_void;
use std::ptr;

use windows_sys::Win32::Foundation::{CloseHandle, INVALID_HANDLE_VALUE, HANDLE};
use windows_sys::Win32::System::Memory::{CreateFileMappingW, MapViewOfFile, UnmapViewOfFile, FILE_MAP_ALL_ACCESS, PAGE_READWRITE, MEMORY_MAPPED_VIEW_ADDRESS};
use windows_sys::Win32::System::Threading::{CreateEventW, SetEvent, WaitForSingleObject};

pub const MAGIC: u32 = 0x5056_4352;
/// Version 2 adds the per-block ambient-passthrough decision flag at offset
/// 52. The check is strict equality on both sides, so host and worker always
/// agree on whether raw non-voice audio may ever appear in the output — a
/// half-deployed pair can never silently disagree about that semantic.
pub const PROTOCOL_VERSION: u32 = 2;
pub const HEADER_BYTES: usize = 4096;
pub const MAX_FRAMES: usize = 131072;
pub const MAP_BYTES: usize = HEADER_BYTES + MAX_FRAMES * 4 * 2;
pub const INPUT_OFFSET: usize = HEADER_BYTES;
pub const OUTPUT_OFFSET: usize = HEADER_BYTES + MAX_FRAMES * 4;
pub const STATUS_TEXT_OFFSET: usize = 128;
pub const STATUS_TEXT_BYTES: usize = 512;
pub const STATUS_LOADING: i32 = 2;
pub const STATUS_READY: i32 = 3;
pub const STATUS_STOP: i32 = -2;
/// Per-block ambient-passthrough decision (u32, protocol v2): 1 means the
/// host-side classifier proved this block voice-free AND the operator enabled
/// ambient passthrough, so the worker may substitute the input block for the
/// conversion output. 0 means convert normally. The flag lives in the wire
/// gap between the threshold float (ends at 52) and the inference-time
/// telemetry float (56).
pub const AMBIENT_OFFSET: usize = 52;
/// Worker liveness counter (u32) in the reserved header region: the voice
/// parameter block ends at offset 68 and the status text begins at 128, so
/// 68..127 is unused wire space. Workers that write it tick once per second;
/// its absence (older workers) simply disables the liveness check.
pub const HEARTBEAT_OFFSET: usize = 68;

pub type IpcResult<T> = Result<T, Box<dyn std::error::Error + Send + Sync>>;

pub fn wide(text: &str) -> Vec<u16> {
    text.encode_utf16().chain(std::iter::once(0)).collect()
}

pub struct OwnedHandle(pub HANDLE);
impl Drop for OwnedHandle {
    fn drop(&mut self) {
        unsafe {
            if !self.0.is_null() {
                CloseHandle(self.0);
            }
        }
    }
}

pub struct SharedMap {
    _mapping: OwnedHandle,
    pub view: *mut c_void,
}
impl Drop for SharedMap {
    fn drop(&mut self) {
        unsafe {
            if !self.view.is_null() {
                UnmapViewOfFile(MEMORY_MAPPED_VIEW_ADDRESS { Value: self.view });
            }
        }
    }
}

impl SharedMap {
    pub fn create(name: &str) -> IpcResult<Self> {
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
            let view = MapViewOfFile(mapping.0, FILE_MAP_ALL_ACCESS, 0, 0, MAP_BYTES);
            if view.Value.is_null() {
                return Err(format!("MapViewOfFile failed: {}", std::io::Error::last_os_error()).into());
            }
            ptr::write_bytes(view.Value as *mut u8, 0, MAP_BYTES);
            let shared = Self { _mapping: mapping, view: view.Value };
            shared.write_u32(0, MAGIC);
            shared.write_u32(4, PROTOCOL_VERSION);
            shared.write_i32(8, 1);
            Ok(shared)
        }
    }

    pub fn write<T: Copy>(&self, offset: usize, value: T) {
        unsafe { ptr::write_unaligned((self.view as *mut u8).add(offset) as *mut T, value) }
    }
    pub fn read<T: Copy>(&self, offset: usize) -> T {
        unsafe { ptr::read_unaligned((self.view as *const u8).add(offset) as *const T) }
    }
    pub fn write_u32(&self, offset: usize, value: u32) { self.write(offset, value) }
    pub fn write_i32(&self, offset: usize, value: i32) { self.write(offset, value) }
    pub fn write_f32(&self, offset: usize, value: f32) { self.write(offset, value) }
    pub fn read_u32(&self, offset: usize) -> u32 { self.read(offset) }
    pub fn read_i32(&self, offset: usize) -> i32 { self.read(offset) }
    pub fn read_f32(&self, offset: usize) -> f32 { self.read(offset) }

    pub fn write_audio(&self, offset: usize, data: &[f32]) {
        unsafe { ptr::copy_nonoverlapping(data.as_ptr(), (self.view as *mut u8).add(offset) as *mut f32, data.len()) }
    }
    pub fn read_audio(&self, offset: usize, data: &mut [f32]) {
        unsafe { ptr::copy_nonoverlapping((self.view as *const u8).add(offset) as *const f32, data.as_mut_ptr(), data.len()) }
    }
    pub fn status_text(&self) -> String {
        let mut bytes = vec![0u8; STATUS_TEXT_BYTES];
        unsafe { ptr::copy_nonoverlapping((self.view as *const u8).add(STATUS_TEXT_OFFSET), bytes.as_mut_ptr(), bytes.len()) }
        let end = bytes.iter().position(|b| *b == 0).unwrap_or(bytes.len());
        String::from_utf8_lossy(&bytes[..end]).to_string()
    }
}

pub struct EventHandle(OwnedHandle);
impl EventHandle {
    pub fn create(name: &str) -> IpcResult<Self> {
        let name_w = wide(name);
        unsafe {
            let handle = CreateEventW(ptr::null(), 0, 0, name_w.as_ptr());
            if handle.is_null() {
                return Err(format!("CreateEventW failed: {}", std::io::Error::last_os_error()).into());
            }
            Ok(Self(OwnedHandle(handle)))
        }
    }
    pub fn set(&self) -> IpcResult<()> {
        unsafe {
            if SetEvent((self.0).0) == 0 {
                return Err(format!("SetEvent failed: {}", std::io::Error::last_os_error()).into());
            }
        }
        Ok(())
    }
    pub fn wait(&self, ms: u32) -> u32 {
        unsafe { WaitForSingleObject((self.0).0, ms) }
    }
}
