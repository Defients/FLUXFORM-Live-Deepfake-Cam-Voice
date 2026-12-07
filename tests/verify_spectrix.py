"""Deterministic FLUX//SPECTRIX registry, anatomy and isolation validation."""
import json
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
results = []


def check(name, condition, detail=""):
    results.append((name, bool(condition)))
    print(("PASS" if condition else "FAIL"), name, detail)


def main():
    registry = json.loads((ROOT / "engine" / "parameter_registry.json").read_text(encoding="utf-8"))
    influence_doc = json.loads((ROOT / "engine" / "spectrix_influence.json").read_text(encoding="utf-8"))
    landmarks_doc = json.loads((ROOT / "engine" / "spectrix_landmarks.json").read_text(encoding="utf-8"))
    params = {row["id"]: row for row in registry["parameters"]}
    influences = influence_doc["influences"]
    primitives = set(influence_doc["region_primitives"])

    check("schema versions", influence_doc["schema_version"] == 1 and landmarks_doc["schema_version"] == 1)
    check("parameter coverage exact", len(influences) == len(params) and len(params) >= 143,
          "%s/%s" % (len(influences), len(params)))
    check("ids exact", sorted(influences) == sorted(params))
    check("unique registry ids", len({row["id"] for row in registry["parameters"]}) == len(registry["parameters"]))

    classifications = {"local geometry", "regional geometry", "global geometry", "optical", "photometric",
                       "cosmetic mask", "local repair", "conditional or dependent", "non-spatial"}
    accuracies = {"derived", "approximation", "conditional", "non-spatial"}
    invalid_class = [pid for pid, row in influences.items() if row["classification"] not in classifications]
    invalid_accuracy = [pid for pid, row in influences.items() if row["accuracy"] not in accuracies]
    unknown_regions = [(pid, region) for pid, row in influences.items()
                       for region in row["regions"] if region not in primitives]
    duplicate_regions = [pid for pid, row in influences.items()
                         if len(row["regions"]) != len(set(row["regions"]))]
    check("classifications valid", not invalid_class, repr(invalid_class[:4]))
    check("accuracy classes valid", not invalid_accuracy, repr(invalid_accuracy[:4]))
    check("all region identifiers resolve", not unknown_regions, repr(unknown_regions[:4]))
    check("no duplicate region references", not duplicate_regions, repr(duplicate_regions[:4]))

    drift = [pid for pid, row in influences.items()
             if (row["tab"], row["group"], row["subsystem"]) !=
                (params[pid]["tab"], params[pid]["group"], params[pid]["subsystem"])]
    check("companion category metadata matches registry", not drift, repr(drift[:6]))
    bad_nonspatial = [pid for pid, row in influences.items()
                      if (row["accuracy"] == "non-spatial") !=
                         (row["classification"] == "non-spatial" and not row["regions"])]
    check("non-spatial classifications intentional", not bad_nonspatial, repr(bad_nonspatial))
    empty_spatial = [pid for pid, row in influences.items()
                     if row["accuracy"] != "non-spatial" and not row["regions"]]
    check("spatial classifications have geometry", not empty_spatial, repr(empty_spatial))
    explanations = [pid for pid, row in influences.items() if len(row.get("explanation", "")) < 24]
    check("human anatomical explanations complete", not explanations, repr(explanations[:5]))

    # Canonical anatomy fixture: finite normalized 478-point topology plus the
    # refined iris points used by OCULATRIX.
    points = landmarks_doc["points"]
    check("canonical point count", len(points) == 478, str(len(points)))
    check("canonical coordinates normalized", all(0 <= p["x"] <= 1 and 0 <= p["y"] <= 1 for p in points))
    check("canonical tessellation nontrivial", len(landmarks_doc["tessellation"]) > 1000,
          str(len(landmarks_doc["tessellation"])))
    check("canonical contours present", all(k in landmarks_doc["contours"] for k in
          ("face_oval", "lips", "left_eye", "right_eye", "left_eyebrow", "right_eyebrow", "left_iris", "right_iris")))

    def regions(pid):
        return set(influences[pid]["regions"])

    pairs = [
        ("outer/inner tilt distinct", "eye_fx_outer_tilt", "eye_fx_inner_tilt"),
        ("upper/lower eyelid distinct", "eye_fx_upper_open", "eye_fx_lower_open"),
        ("iris/sclera distinct", "eye_fx_iris_size", "eye_fx_sclera_light"),
        ("upper/lower lip distinct", "lip_upper_fullness", "lip_lower_fullness"),
        ("philtrum/perioral distinct", "philtrum_shorten", "crease_smooth"),
        ("jaw/chin distinct", "jaw_width", "chin_width"),
    ]
    for name, a, b in pairs:
        check(name, regions(a) != regions(b), "%s vs %s" % (sorted(regions(a)), sorted(regions(b))))
    check("outer tilt lateral only", regions("eye_fx_outer_tilt") == {"outer_canthus"})
    check("inner tilt medial only", regions("eye_fx_inner_tilt") == {"inner_canthus"})
    check("cupid central upper lip", regions("lip_cupid_definition") == {"cupids_bow"})
    check("lip corner commissures", "lip_corners" in regions("lip_corner_lift"))
    check("tear trough specific", regions("eye_fx_trough") == {"tear_trough"})
    check("brow tail lateral", regions("eye_fx_brow_tail") == {"brow_tail"})
    check("chin width lateral", regions("chin_width") == {"chin_lateral"})

    for pid in ("neotrix_geometry_stage", "color_match_mode", "color_match_strength",
                "complexion_blemish_mode", "complexion_blemish_sensitivity"):
        row = influences[pid]
        check("no fabricated local geometry " + pid,
              row["accuracy"] == "non-spatial" and row["regions"] == [])

    # Canonical category unions use registry membership, never labels.
    def union(rows):
        out = []
        for row in rows:
            for region in influences[row["id"]]["regions"]:
                if region not in out:
                    out.append(region)
        return set(out)
    for tab, group, required in [
        ("Eyes", "Morph", {"eye_aperture", "outer_canthus", "inner_canthus", "upper_eyelid", "lower_eyelid"}),
        ("Lips", "PHILTRIX", {"philtrum", "philtrum_columns", "philtrum_groove", "philtrum_upper_shadow"}),
        ("Lips", "LIPTRIX", {"lips", "upper_lip", "lower_lip", "cupids_bow", "lip_corners", "lip_border"}),
        ("Appearance", "Jaw & Chin", {"jawline", "chin", "chin_lateral", "lower_face"}),
        ("Skin", "Complexion", {"complexion", "under_eye"}),
    ]:
        rows = [row for row in registry["parameters"] if row["tab"] == tab and row["group"] == group]
        check("category union " + group, rows and required <= union(rows),
              "%d rows missing %s" % (len(rows), sorted(required - union(rows))))

    counts = {}
    for row in influences.values():
        counts[row["accuracy"]] = counts.get(row["accuracy"], 0) + 1
    check("accuracy inventory plausible", counts.get("derived", 0) >= 100 and counts.get("approximation", 0) >= 8,
          repr(counts))

    # Architectural output isolation: these files form the worker, transport,
    # live video or clean-output path and must have no SPECTRIX dependency.
    isolated = [
        "src/CleanOutput.cs", "src/Engine.cs", "src/ShmTransport.cs",
        "engine/portal_worker.py", "engine/heartlink.py", "engine/shm_transport.py",
    ]
    for rel in isolated:
        text = (ROOT / rel).read_text(encoding="utf-8", errors="ignore")
        check("output isolation " + rel, "Spectrix" not in text and "spectrix" not in text)
    spectrix_source = (ROOT / "src" / "Spectrix.cs").read_text(encoding="utf-8")
    check("inspection surface never references frame bitmaps",
          "VideoSurface" not in spectrix_source and "Camera" not in spectrix_source and "Bitmap frame" not in spectrix_source)
    # PRISMATIX IV moved the unified viewport into StudioSurface.cs and the
    # workspace router into Shell.cs; the behavioral contract is unchanged.
    portal_source = (ROOT / "src" / "StudioSurface.cs").read_text(encoding="utf-8")
    workspace_source = (ROOT / "src" / "Shell.cs").read_text(encoding="utf-8")
    integration_source = (ROOT / "src" / "SpectrixIntegration.cs").read_text(encoding="utf-8")
    design_source = (ROOT / "src" / "DesignSystem.cs").read_text(encoding="utf-8")
    check("unified viewport hosts independent surfaces",
          "previewBody.Controls.Add(preview)" in portal_source and
          "previewBody.Controls.Add(spectrixSurface)" in portal_source and
          "previewCard.Controls.Add(previewBody)" in portal_source)
    check("refinement secondary workspace column eliminated",
          'if (destination != DestSettings) return;' in workspace_source and
          'case "Refinement": DrawSpectrixWorkspaceSurface' not in workspace_source)
    check("viewport state switches before media ownership",
          "spectrixSurface.Visible = active" in integration_source and
          "preview.Visible = !active" in integration_source and
          "screenshotButton.Enabled = !active" in integration_source)
    check("category union fill avoids alpha accumulation",
          "union.Union(path)" in spectrix_source and
          ("g.FillRegion(brush, union)" in spectrix_source or
           ("g.FillRegion(heat, union)" in spectrix_source and "g.FillRegion(hatch, union)" in spectrix_source)))
    check("active parameter linkage uses restrained design token",
          "SpectrixLinked" in design_source and "Ui.SpectrixCrimson" in design_source)


    failed = [name for name, ok in results if not ok]
    print("\n{} checks, {} failed".format(len(results), len(failed)))
    if failed:
        print("failed:", ", ".join(failed[:20]))
    return 2 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
