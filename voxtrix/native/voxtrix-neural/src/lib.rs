//! Asynchronous neural voice conversion transport.
//!
//! The realtime audio pump sees only bounded ring-buffer operations. Python/RVC
//! inference is isolated in a separate process and driven by this worker-side
//! bridge thread. If conversion fails, output decays to silence rather than
//! accidentally passing the raw voice through.

pub mod ambient;
pub mod ipc;
mod link;

pub use ambient::{AmbientGate, AmbientGateStats};
pub use link::{load_step_from_text, NeuralConfig, NeuralLink, NeuralStats, NeuralStatus, VoiceParams, LOAD_STEPS};
