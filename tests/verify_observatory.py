"""Offline regression guard for the D1 data boundary. No file written or opened by FLUXFORM.

Run with zero arguments for source invariants or pass pairs of sibling .json/.md
reports by their JSON filename. An optional raw benchmark is never an input.
"""
import json
import math
import re
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
SRC = ROOT / "src"


def require(value, why):
    if not value:
        raise ValueError(why)


def source_checks():
    code = "\n".join((SRC / name).read_text(encoding="utf-8-sig")
                     for name in ("Diagnostics.cs", "Observatory.cs"))
    for forbidden in ("AddProgramOutputSink", "SetCleanOutputSuppressed", "engine.Poll(",
                      "ConsumePaintStats(", "ConsumeWireStats(", "RequestTelemetry(",
                      "MetricRowCreated", "Process.Start(", "WebClient(", "HttpClient(",
                      "File.Append", "DrawToBitmap(", "VoiceAudit.", "FrameReady +="):
        require(forbidden not in code, "Observer crossed ownership boundary: " + forbidden)
    studio = (SRC / "Studio.cs").read_text(encoding="utf-8-sig")
    require(studio.count("engine.ConsumeWireStats()") == 1, "Wire read changed")
    require(studio.index("object workerSeconds") < studio.index('row["window_seconds"] = seconds;')
            < studio.index("ObserveMetrics(row,"), "Interval capture order")
    require("MetricRowCreated != null ? 4 : 512" in studio, "History ownership changed")
    settings = (SRC / "Settings.cs").read_text(encoding="utf-8-sig")
    require("Review support report" in settings and "session_summary_percentiles" not in settings
            and 'Clipboard.SetText(text.Text)' not in settings, "Raw support action")
    print("PASS observer ownership and legacy action checks")


def fields(obj, allowed, required=""):
    require(type(obj) is dict, "Object expected")
    require(set(obj) <= set(allowed.split()), "Unexpected field")
    require(set(required.split()) <= set(obj), "Missing field")
    for value in obj.values():
        require(type(value) in (type(None), str, bool, int, float), "Nested value")
        if isinstance(value, str):
            require(len(value) <= 240 and not re.search(r"[\\/@<>\r\n]|SECRET|(?i:bearer )", value),
                    "Unreviewed text")
        if type(value) in (int, float):
            require(math.isfinite(value) and 0 <= value <= 2**53, "Invalid scalar")


def verify(path):
    md = path.with_suffix(".md")
    require(path.stat().st_size + md.stat().st_size <= 262144, "Export cap")
    text = md.read_text(encoding="utf-8")
    report = json.loads(path.read_bytes())
    require(set(report) <= set("schema rules level origin workload start_ms duration_ms coverage "
                               "current components windows events findings".split()), "Envelope")
    require(report["schema"] == "fluxform.support/1.0" and report["rules"] == 1
            and report["level"] == "D1" and report["origin"] == "shell", "Version")
    require(report["workload"] in ("live_camera", "generated_replay", "synthetic_demo", "unknown"),
            "Workload class")
    require(report["workload"] in text and report["schema"] in text, "Markdown origin")
    require(not re.search(r"(?i)https?://|[a-z]:\\|SECRET|\.pth\b|\.onnx\b|/users/|\\users\\", text),
            "Markdown exclusion")
    fields(report["coverage"], "windows session_gaps session_evictions adapter_errors truncated "
           "events_included resources_included complete")
    fields(report["components"], "core_models restoration vcam sharing voice render")
    fields(report["current"], "reason studio_visible studio_held studio_route comparison transition "
           "clean_open clean_held clean_route program_frame sink_attached virtual_camera product build "
           "stream_requested shm_layout_supported workload status worker fault age_ms component_age_ms "
           "portable_check cut barrier policy delay_ms selected_width selected_height selected_fps "
           "compositor_requested program_voice_mute voice_host neural prewarm monitor_muted ambient_enabled "
           "ambient_open voice_latency_ms render_state render_committed render_frames last_worker_refusal")
    windows = report["windows"]
    require(len(windows) == report["coverage"]["windows"] <= 120, "Window count")
    require(len(report.get("events", [])) <= 256 and len(report["findings"]) <= 16, "History cap")
    require(("events" in report) == report["coverage"]["events_included"], "Event consent")
    ids = []
    keys = """id end_ms worker epoch worker_s wire_s ui_s cut barrier partial backend format
        capture_state transport overlap composite provider capture_width capture_height capture_interval
        capture capture_distinct capture_requested capture_negotiated transformed_fps offered sent demo_sent_fps
        live_camera_fps manual_camera_fps split_reference_fps wire_received_fps wire_accepted_fps
        studio_accepted_fps clean_accepted_fps studio_paint_unique_fps studio_paint_held_fps
        clean_paint_unique_fps clean_paint_held_fps processing_p95 input_age_p95 age95 display_age_p95_ms
        clean_present_age_p95_ms clean_paint_age_p95_ms studio_paint_cost_mean_ms clean_paint_cost_mean_ms
        wire_expired wire_invalid wire_overwritten wire_pool_empty wire_revision_skips display_expired
        shm_drops requested_revision applied_revision applied_revision_csharp expected_avatar_generation
        applied_avatar_generation_csharp avatar_generation identity_transition_active held_active
        manual_camera_bypass split_compare live_camera_active clean_open clean_held comparison studio_visible
        program_frame sink_attached reason policy studio_repeat_fps clean_repeat_fps rejection_latched"""
    if report["coverage"]["resources_included"]:
        keys += " gpu_vram_used_mib managed_mib working_set_mib worker_working_set_mib gui_cpu_cores worker_cpu_cores gpu_percent"
    for w in windows:
        fields(w, keys, "id end_ms worker worker_s wire_s ui_s")
        require(report["start_ms"] <= w["end_ms"] <= report["start_ms"] + report["duration_ms"],
                "Window outside report")
        require("| {} | {} | {} |".format(w["id"], w["worker"], w["end_ms"]) in text, "Unpaired row")
        ids.append(w["id"])
    require(ids == sorted(set(ids)), "Window order")
    for e in report.get("events", []):
        fields(e, "first_ms last_ms worker subsystem severity code count origin")
        require(e["code"] in text and e["first_ms"] <= e["last_ms"], "Unpaired event")
    for f in report["findings"]:
        fields(f, "rule confidence evidence detail action")
        require(f["rule"] in text and f["confidence"] in ("Probable", "Confirmed", "Unknown"), "Finding")
        for key in re.findall(r"\d+", f["evidence"]):
            require(int(key) in ids, "Broken evidence link")
    print("PASS", path.name, len(ids), "paired windows")


if __name__ == "__main__":
    source_checks()
    for report_path in sys.argv[1:]:
        verify(Path(report_path))
