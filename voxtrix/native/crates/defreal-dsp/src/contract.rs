//! Acoustic chain contract, version 1.
//!
//! One schema shared by the native host and the FLUXFORM shell. Field names
//! are the serde names of [`ChainParams`]. Live patches clamp out-of-range
//! numbers and report the applied value. Wrong types and unknown keys are
//! rejected per field. `program_bypass` cannot be enabled: it blends the raw
//! microphone into the program and would defeat fail-closed conversion.
//!
//! `bypass` is the acoustic-chain bypass. Settled, it copies the chain input
//! (already converted audio, when conversion is running) and does not pass
//! the raw microphone around conversion.
//!
//! Resonant modes:
//! - `legacy` — stored chain, including the historical engine default.
//! - `acoustic` — stored chain, no neural worker.
//! - `conversion` — stored chain is kept, but the published snapshot forces
//!   acoustic bypass and disables SONITRIX. Conversion safety is unchanged.
//! - `resonance` — stored chain, with conversion running.
//!
//! Device routing is not part of this contract.

use crate::chain::ChainParams;
use crate::preset::{self, clamp_chain, factory_presets, Preset};
use crate::realism;
use serde::Serialize;
use serde_json::{json, Value};

pub const ACOUSTIC_CONTRACT_VERSION: u32 = 1;

#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize)]
#[serde(rename_all = "kebab-case")]
pub enum ResonantMode {
    Legacy,
    Acoustic,
    Conversion,
    Resonance,
}

impl ResonantMode {
    pub fn parse(text: &str) -> Option<Self> {
        match text {
            "legacy" => Some(Self::Legacy),
            "acoustic" => Some(Self::Acoustic),
            "conversion" => Some(Self::Conversion),
            "resonance" => Some(Self::Resonance),
            _ => None,
        }
    }

    pub fn as_str(self) -> &'static str {
        match self {
            Self::Legacy => "legacy",
            Self::Acoustic => "acoustic",
            Self::Conversion => "conversion",
            Self::Resonance => "resonance",
        }
    }
}

impl Default for ResonantMode {
    fn default() -> Self {
        Self::Legacy
    }
}

#[derive(Clone, Debug, PartialEq, Serialize)]
pub struct FieldNote {
    pub field: String,
    pub reason: String,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub requested: Option<Value>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub applied: Option<Value>,
}

#[derive(Clone, Debug)]
pub struct AcousticUpdate {
    pub params: ChainParams,
    pub mode: ResonantMode,
    pub changed: bool,
    pub rejected: Vec<FieldNote>,
    pub clamped: Vec<FieldNote>,
    pub unsupported: Vec<String>,
}

#[derive(Clone, Debug)]
pub struct ProfileSpec {
    pub id: &'static str,
    pub label: &'static str,
    pub kind: &'static str,
    pub summary: &'static str,
    pub params: ChainParams,
}

/// Snapshot the engine actually reads. Conversion mode bypasses acoustics
/// without enabling the raw-program blend.
pub fn publish_for_mode(params: &ChainParams, mode: ResonantMode) -> ChainParams {
    let mut published = params.clone();
    published.program_bypass = false;
    if mode == ResonantMode::Conversion {
        published.bypass = true;
        published.sonitrix.enabled = false;
        published.sonitrix.bypass = true;
    }
    published
}

/// Replace acoustic authoring while keeping session conditioning, sync delay,
/// and mute. Those belong to the route, not to a preset.
pub fn install_preset(current: &ChainParams, incoming: ChainParams) -> ChainParams {
    let mut params = incoming;
    params.noise_suppress = current.noise_suppress;
    params.echo_cancel = current.echo_cancel;
    params.output_delay_ms = current.output_delay_ms;
    params.output_mute = current.output_mute;
    params.output_volume = current.output_volume;
    params.program_bypass = false;
    params
}

pub fn state_json(params: &ChainParams, mode: ResonantMode, revision: u64) -> Value {
    let published = publish_for_mode(params, mode);
    let effective = realism::apply(&published);
    json!({
        "acoustic_contract": ACOUSTIC_CONTRACT_VERSION,
        "revision": revision,
        "mode": mode.as_str(),
        "desired": params,
        "published": published,
        "effective": effective,
        "wet": realism::wet_dry(&published),
        "acoustic_bypass": published.bypass,
        "output_mute": params.output_mute,
    })
}

/// Apply a partial patch. Fatal errors leave the caller unchanged because the
/// caller only commits the returned update.
pub fn apply_patch(
    current: &ChainParams,
    mode: ResonantMode,
    patch: &Value,
) -> Result<AcousticUpdate, String> {
    let obj = patch
        .as_object()
        .ok_or_else(|| "acoustic patch must be a JSON object".to_string())?;
    if let Some(version) = obj.get("acoustic_contract") {
        let version = version
            .as_u64()
            .ok_or_else(|| "acoustic_contract must be an integer".to_string())?;
        if version != ACOUSTIC_CONTRACT_VERSION as u64 {
            return Err(format!(
                "acoustic_contract {version} is not supported (host speaks {ACOUSTIC_CONTRACT_VERSION})"
            ));
        }
    }
    if obj.get("program_bypass").and_then(|v| v.as_bool()) == Some(true) {
        return Err(
            "program_bypass cannot be enabled; it would blend the raw microphone into the program"
                .into(),
        );
    }

    let mut working = serde_json::to_value(current).map_err(|e| e.to_string())?;
    let mut rejected = Vec::new();
    let mut unsupported = Vec::new();
    let mut applied = 0u32;
    let mut next_mode = mode;

    for (key, value) in obj {
        if matches!(
            key.as_str(),
            "cmd" | "acoustic_contract" | "revision" | "type"
        ) {
            continue;
        }
        if key == "program_bypass" {
            unsupported.push(key.clone());
            continue;
        }
        if key == "resonant_mode" {
            match value.as_str().and_then(ResonantMode::parse) {
                Some(parsed) => {
                    if parsed != mode {
                        applied += 1;
                    }
                    next_mode = parsed;
                }
                None => rejected.push(FieldNote {
                    field: key.clone(),
                    reason: "mode must be legacy, acoustic, conversion, or resonance".into(),
                    requested: Some(value.clone()),
                    applied: None,
                }),
            }
            continue;
        }
        match working.get_mut(key) {
            Some(slot) => {
                if merge_value(slot, value, key, &mut rejected) {
                    applied += 1;
                }
            }
            None => unsupported.push(key.clone()),
        }
    }

    if applied == 0 {
        let why = if !rejected.is_empty() {
            format!("rejected {}", rejected[0].field)
        } else if !unsupported.is_empty() {
            format!("unsupported {}", unsupported[0])
        } else {
            "no acoustic fields".into()
        };
        return Err(format!("set_chain changed nothing ({why})"));
    }

    let mut params: ChainParams = serde_json::from_value(working).map_err(|e| {
        format!("acoustic patch did not match the chain contract: {e}")
    })?;
    let before = serde_json::to_value(&params).unwrap_or(Value::Null);
    clamp_chain(&mut params);
    let after = serde_json::to_value(&params).unwrap_or(Value::Null);
    let mut clamped = Vec::new();
    diff_changed(&before, &after, "", &mut clamped);
    params.program_bypass = false;

    let changed = next_mode != mode || params_changed(current, &params);
    Ok(AcousticUpdate {
        params,
        mode: next_mode,
        changed,
        rejected,
        clamped,
        unsupported,
    })
}

pub fn factory_catalog() -> Value {
    Value::Array(
        factory_presets()
            .into_iter()
            .map(|preset| {
                json!({
                    "id": preset.name,
                    "label": preset.name,
                    "kind": "factory",
                    "factory": true,
                    "description": preset.description,
                    "params": preset.params,
                })
            })
            .collect(),
    )
}

pub fn profile_catalog() -> Value {
    Value::Array(
        conversational_profiles()
            .into_iter()
            .map(|profile| {
                json!({
                    "id": profile.id,
                    "label": profile.label,
                    "kind": profile.kind,
                    "summary": profile.summary,
                    "params": profile.params,
                })
            })
            .collect(),
    )
}

pub fn find_profile(id: &str) -> Option<ChainParams> {
    if let Some(profile) = conversational_profiles().into_iter().find(|p| p.id == id) {
        return Some(profile.params);
    }
    factory_presets()
        .into_iter()
        .find(|p| p.name == id)
        .map(|p| p.params)
}

pub fn unknown_preset_keys(document: &Value) -> Vec<String> {
    let Some(obj) = document.as_object() else {
        return vec!["document".into()];
    };
    let known: Vec<String> = serde_json::to_value(ChainParams::default())
        .ok()
        .and_then(|v| v.as_object().cloned())
        .map(|m| m.keys().cloned().collect())
        .unwrap_or_default();
    obj.keys()
        .filter(|key| {
            !matches!(
                key.as_str(),
                "version" | "name" | "description" | "factory" | "calibration"
            ) && !known.iter().any(|k| k == *key)
        })
        .cloned()
        .collect()
}

pub fn preset_from_value(document: &Value) -> Result<Preset, String> {
    let text = serde_json::to_string(document).map_err(|e| e.to_string())?;
    preset::Preset::from_json(&text).map_err(|e| e.to_string())
}

/// FLUXFORM conversational profiles. These are authored here for speech
/// communication. They are not the DEFREAL factory presets and they are not
/// a claim about any particular call client's processing.
pub fn conversational_profiles() -> Vec<ProfileSpec> {
    vec![
        neutral_profile(),
        conversation_profile(),
        broadcast_profile(),
        close_warm_profile(),
    ]
}

fn neutral_profile() -> ProfileSpec {
    let mut params = ChainParams::default();
    params.realism = 0.0;
    params.master_amount = 1.0;
    params.input_gain_db = 0.0;
    params.output_gain_db = 0.0;
    params.bypass = false;
    params.ambience.enabled = false;
    params.ambience.texture = crate::ambience::AmbienceTexture::None;
    params.motion.enabled = false;
    params.sonitrix.enabled = false;
    ProfileSpec {
        id: "flux-neutral",
        label: "Natural",
        kind: "conversation",
        summary: "Acoustic wet mix at zero. Gains stay at unity. No ambience and no motion.",
        params,
    }
}

fn conversation_profile() -> ProfileSpec {
    let mut params = ChainParams::default();
    params.realism = 0.42;
    params.master_amount = 0.80;
    params.micprint.profile = crate::micprint::MicProfile::CleanDeskMic;
    params.micprint.color_amount = 0.35;
    params.micprint.compression = 0.12;
    params.micprint.saturation = 0.02;
    params.micprint.hp_hz = 90.0;
    params.humanize.compression = 0.32;
    params.humanize.wander = 0.08;
    params.humanize.saturation = 0.02;
    params.proximity.mode = crate::proximity::PositionMode::Manual;
    params.proximity.manual_distance_m = 0.40;
    params.proximity.manual_angle_deg = 0.0;
    params.proximity.direct_trim_db = 0.0;
    params.proximity.room_coupling = 0.40;
    params.roomspace.room = crate::roomspace::RoomProfile::HomeOffice;
    params.roomspace.level = 0.22;
    params.roomspace.size = 0.90;
    params.roomspace.decay_scale = 0.80;
    params.roomspace.er_level = 0.45;
    params.roomspace.tail_level = 0.22;
    params.roomspace.damping_hz = 6200.0;
    params.ambience.enabled = false;
    params.ambience.texture = crate::ambience::AmbienceTexture::None;
    params.motion.enabled = true;
    params.motion.activity = 0.12;
    params.motion.range = 0.28;
    params.motion.speed = 0.80;
    params.sonitrix = crate::sonitrix::MasteringParams::for_profile(crate::sonitrix::Profile::Balance);
    params.sonitrix.enabled = true;
    params.sonitrix.intensity = 0.55;
    params.sonitrix.protection = true;
    ProfileSpec {
        id: "flux-conversation",
        label: "Conversation",
        kind: "conversation",
        summary: "Low-overhead speech voicing. Restrained room, ambience off, mono-safe mastering.",
        params,
    }
}

fn broadcast_profile() -> ProfileSpec {
    let mut params = ChainParams::default();
    params.realism = 0.50;
    params.master_amount = 0.85;
    params.micprint.profile = crate::micprint::MicProfile::WarmBroadcast;
    params.micprint.color_amount = 0.75;
    params.micprint.proximity_db = 2.0;
    params.micprint.compression = 0.35;
    params.micprint.saturation = 0.08;
    params.humanize.compression = 0.50;
    params.humanize.wander = 0.05;
    params.humanize.attack_ms = 8.0;
    params.humanize.release_ms = 280.0;
    params.proximity.mode = crate::proximity::PositionMode::Manual;
    params.proximity.manual_distance_m = 0.28;
    params.proximity.room_coupling = 0.30;
    params.roomspace.room = crate::roomspace::RoomProfile::TreatedStudio;
    params.roomspace.level = 0.16;
    params.roomspace.tail_level = 0.18;
    params.roomspace.er_level = 0.40;
    params.ambience.enabled = false;
    params.ambience.texture = crate::ambience::AmbienceTexture::None;
    params.motion.enabled = true;
    params.motion.activity = 0.08;
    params.motion.range = 0.20;
    params.sonitrix = crate::sonitrix::MasteringParams::for_profile(crate::sonitrix::Profile::Resilient);
    params.sonitrix.enabled = true;
    params.sonitrix.intensity = 0.70;
    params.sonitrix.protection = true;
    ProfileSpec {
        id: "flux-broadcast",
        label: "Broadcast",
        kind: "conversation",
        summary: "Closer broadcast color with resilient de-essing and peak protection. Ambience stays off.",
        params,
    }
}

fn close_warm_profile() -> ProfileSpec {
    let mut params = ChainParams::default();
    params.realism = 0.48;
    params.master_amount = 0.82;
    params.micprint.profile = crate::micprint::MicProfile::WarmBroadcast;
    params.micprint.color_amount = 0.55;
    params.micprint.proximity_db = 2.5;
    params.micprint.presence_db = 1.5;
    params.micprint.saturation = 0.06;
    params.humanize.compression = 0.28;
    params.humanize.wander = 0.05;
    params.proximity.mode = crate::proximity::PositionMode::Manual;
    params.proximity.manual_distance_m = 0.22;
    params.proximity.direct_trim_db = 1.0;
    params.proximity.room_coupling = 0.35;
    params.roomspace.room = crate::roomspace::RoomProfile::Bedroom;
    params.roomspace.level = 0.18;
    params.roomspace.tail_level = 0.20;
    params.roomspace.er_level = 0.40;
    params.ambience.enabled = false;
    params.ambience.texture = crate::ambience::AmbienceTexture::None;
    params.motion.enabled = false;
    params.sonitrix = crate::sonitrix::MasteringParams::for_profile(crate::sonitrix::Profile::Balance);
    params.sonitrix.enabled = true;
    params.sonitrix.intensity = 0.45;
    params.sonitrix.protection = true;
    ProfileSpec {
        id: "flux-close-warm",
        label: "Close / warm",
        kind: "conversation",
        summary: "Simulated close distance and a warm mic profile. Motion is off so the tone stays still.",
        params,
    }
}

fn merge_value(slot: &mut Value, src: &Value, path: &str, rejected: &mut Vec<FieldNote>) -> bool {
    match (&*slot, src) {
        (Value::Object(_), Value::Object(incoming)) => {
            let mut any = false;
            for (key, value) in incoming {
                let child = format!("{path}.{key}");
                let Some(dest) = slot.get_mut(key) else {
                    rejected.push(FieldNote {
                        field: child,
                        reason: "unknown field".into(),
                        requested: Some(value.clone()),
                        applied: None,
                    });
                    continue;
                };
                if merge_value(dest, value, &child, rejected) {
                    any = true;
                }
            }
            any
        }
        (Value::Array(current), Value::Array(incoming)) => {
            if current.len() != incoming.len() {
                rejected.push(FieldNote {
                    field: path.into(),
                    reason: format!("expected {} items", current.len()),
                    requested: Some(src.clone()),
                    applied: None,
                });
                return false;
            }
            *slot = src.clone();
            true
        }
        (Value::Bool(_), Value::Bool(_)) => {
            *slot = src.clone();
            true
        }
        (Value::Number(_), Value::Number(number)) => {
            match number.as_f64() {
                Some(value) if value.is_finite() => {
                    *slot = src.clone();
                    true
                }
                _ => {
                    rejected.push(FieldNote {
                        field: path.into(),
                        reason: "number must be finite".into(),
                        requested: Some(src.clone()),
                        applied: None,
                    });
                    false
                }
            }
        }
        (Value::String(_), Value::String(text)) => {
            if !enum_ok(path, text) {
                rejected.push(FieldNote {
                    field: path.into(),
                    reason: "unsupported choice".into(),
                    requested: Some(src.clone()),
                    applied: None,
                });
                return false;
            }
            *slot = src.clone();
            true
        }
        _ => {
            rejected.push(FieldNote {
                field: path.into(),
                reason: "wrong type".into(),
                requested: Some(src.clone()),
                applied: None,
            });
            false
        }
    }
}

fn enum_ok(path: &str, value: &str) -> bool {
    match path {
        "micprint.profile" => matches!(
            value,
            "neutral" | "clean-desk-mic" | "casual-headset" | "webcam-mic" | "warm-broadcast"
        ),
        "proximity.mode" => matches!(value, "auto" | "manual"),
        "roomspace.room" => {
            matches!(value, "bedroom" | "home-office" | "treated-studio" | "small-living-room")
        }
        "ambience.texture" => {
            matches!(value, "none" | "room-tone" | "computer-fan" | "ventilation" | "electric-hum")
        }
        "sonitrix.profile" => matches!(value, "preserve" | "balance" | "resilient"),
        _ => true,
    }
}

fn diff_changed(before: &Value, after: &Value, path: &str, out: &mut Vec<FieldNote>) {
    match (before, after) {
        (Value::Object(left), Value::Object(right)) => {
            for (key, left_value) in left {
                if let Some(right_value) = right.get(key) {
                    let child = if path.is_empty() {
                        key.clone()
                    } else {
                        format!("{path}.{key}")
                    };
                    diff_changed(left_value, right_value, &child, out);
                }
            }
        }
        (Value::Array(left), Value::Array(right)) => {
            for (index, (left_value, right_value)) in left.iter().zip(right.iter()).enumerate() {
                diff_changed(left_value, right_value, &format!("{path}.{index}"), out);
            }
        }
        (Value::Number(left), Value::Number(right)) if left != right => out.push(FieldNote {
            field: path.into(),
            reason: "clamped to the supported range".into(),
            requested: Some(before.clone()),
            applied: Some(after.clone()),
        }),
        (Value::Bool(left), Value::Bool(right)) if left != right => out.push(FieldNote {
            field: path.into(),
            reason: "adjusted by the contract".into(),
            requested: Some(before.clone()),
            applied: Some(after.clone()),
        }),
        _ => {}
    }
}

fn params_changed(before: &ChainParams, after: &ChainParams) -> bool {
    serde_json::to_value(before).ok() != serde_json::to_value(after).ok()
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::DspChain;

    #[test]
    fn partial_patch_keeps_unmentioned_fields() {
        let mut current = ChainParams::default();
        current.noise_suppress = true;
        current.output_delay_ms = 40.0;
        let update = apply_patch(&current, ResonantMode::Legacy, &json!({"realism": 0.2})).unwrap();
        assert!((update.params.realism - 0.2).abs() < 1e-6);
        assert!(update.params.noise_suppress);
        assert_eq!(update.params.output_delay_ms, 40.0);
        assert!(!update.params.program_bypass);
    }

    #[test]
    fn out_of_range_is_clamped_and_reported() {
        let update = apply_patch(&ChainParams::default(), ResonantMode::Legacy, &json!({"realism": 4.0})).unwrap();
        assert_eq!(update.params.realism, 1.0);
        assert!(update.clamped.iter().any(|n| n.field == "realism"));
    }

    #[test]
    fn wrong_type_does_not_ack_as_success() {
        let err = apply_patch(&ChainParams::default(), ResonantMode::Legacy, &json!({"realism": "high"})).unwrap_err();
        assert!(err.contains("changed nothing") || err.contains("realism"), "{err}");
    }

    #[test]
    fn raw_program_bypass_is_rejected() {
        let err = apply_patch(
            &ChainParams::default(),
            ResonantMode::Resonance,
            &json!({"program_bypass": true, "realism": 0.2}),
        )
        .unwrap_err();
        assert!(err.contains("program_bypass"), "{err}");
    }

    #[test]
    fn conversion_publish_bypasses_acoustics_without_raw_leak() {
        let mut params = ChainParams::default();
        params.realism = 0.8;
        params.sonitrix.enabled = true;
        params.bypass = false;
        let published = publish_for_mode(&params, ResonantMode::Conversion);
        assert!(published.bypass);
        assert!(!published.sonitrix.enabled);
        assert!(!published.program_bypass);
        assert!(!params.bypass, "stored authoring stays intact");
    }

    #[test]
    fn factory_names_and_conversation_ambience() {
        let names: Vec<_> = factory_presets().into_iter().map(|p| p.name).collect();
        assert_eq!(
            names,
            vec![
                "Natural Presence",
                "Casual Headset",
                "Lived-In Room",
                "Warm Broadcast",
                "Across the Room"
            ]
        );
        for profile in conversational_profiles() {
            assert!(!profile.params.ambience.enabled, "{}", profile.id);
            assert!(!profile.params.program_bypass);
            let mut check = profile.params.clone();
            clamp_chain(&mut check);
            assert_eq!(check.realism, profile.params.realism);
        }
        let neutral = find_profile("flux-neutral").unwrap();
        assert_eq!(realism::wet_dry(&neutral), 0.0);
    }

    #[test]
    fn preset_install_preserves_delay_and_conditioning() {
        let mut current = ChainParams::default();
        current.noise_suppress = true;
        current.output_delay_ms = 85.0;
        current.output_mute = true;
        let incoming = find_profile("Natural Presence").unwrap();
        let installed = install_preset(&current, incoming);
        assert!(installed.noise_suppress);
        assert_eq!(installed.output_delay_ms, 85.0);
        assert!(installed.output_mute);
        assert!((installed.realism - 0.45).abs() < 1e-6);
    }

    #[test]
    fn realism_changes_the_signal() {
        let input: Vec<f32> = (0..240).map(|i| 0.25 * (i as f32 * 0.13).sin()).collect();
        let mut dry = DspChain::new(48000.0, 3);
        let mut wet = DspChain::new(48000.0, 3);
        let mut dry_params = find_profile("flux-neutral").unwrap();
        dry_params.bypass = true;
        let wet_params = find_profile("Natural Presence").unwrap();
        let mut dry_out = vec![0.0; 480];
        let mut wet_out = vec![0.0; 480];
        for _ in 0..30 {
            dry.process(&input, &mut dry_out, &dry_params);
            wet.process(&input, &mut wet_out, &wet_params);
        }
        let diff = dry_out
            .iter()
            .zip(wet_out.iter())
            .map(|(a, b)| (a - b).abs())
            .fold(0.0f32, f32::max);
        assert!(diff > 1e-4, "factory presence did not change the signal ({diff})");
        assert!(wet_out.iter().all(|s| s.is_finite()));
    }

    #[test]
    fn clear_output_tails_does_not_invent_energy() {
        let mut chain = DspChain::new(48000.0, 9);
        let params = ChainParams { bypass: true, ..ChainParams::default() };
        let silence = vec![0.0f32; 240];
        let mut out = vec![0.0; 480];
        for _ in 0..6 {
            chain.process(&silence, &mut out, &params);
        }
        chain.clear_output_tails();
        chain.process(&silence, &mut out, &params);
        assert!(out.iter().all(|sample| *sample == 0.0));
    }

    #[test]
    fn conversational_block_cost_is_bounded() {
        let mut chain = DspChain::new(48000.0, 11);
        let params = find_profile("flux-conversation").unwrap();
        let input: Vec<f32> = (0..240).map(|i| 0.2 * (i as f32 * 0.07).sin()).collect();
        let mut out = vec![0.0; 480];
        for _ in 0..30 {
            chain.process(&input, &mut out, &params);
        }
        let mut times = Vec::with_capacity(200);
        for _ in 0..200 {
            let started = std::time::Instant::now();
            chain.process(&input, &mut out, &params);
            times.push(started.elapsed().as_secs_f64() * 1.0e6);
        }
        times.sort_by(|a, b| a.partial_cmp(b).unwrap());
        let p95 = times[(times.len() as f64 * 0.95) as usize];
        eprintln!("flux-conversation 240-frame p95 {p95:.1} us");
        assert!(out.iter().all(|s| s.is_finite()));
        assert!(p95 < 5000.0, "p95 {p95} us exceeds the debug safety ceiling");
    }

    #[test]
    fn unknown_preset_field_is_listed() {
        let unknown = unknown_preset_keys(&json!({"version": 2, "name": "X", "mystery": 1}));
        assert_eq!(unknown, vec!["mystery".to_string()]);
    }
}
