//! defreal-audio: device I/O, buffering, clock sync, offline rendering.

pub mod aec;
pub mod calibration;
pub mod device;
pub mod engine;
pub mod input_condition;
pub mod offline;
pub mod opuscope;
pub mod resample;
pub mod syncdelay;
pub mod signaltruth;
pub mod tap_capture;
pub mod telemetry;

pub use engine::{
    AudioEngine, EngineCommand, EngineConfig, EngineError, MonitorBranch, MonitorConfig, Pump,
    INTERNAL_RATE,
};
#[doc(hidden)]
pub use engine::dispatch;
pub use telemetry::{EngineState, SharedTelemetry, TelemetrySnapshot};
