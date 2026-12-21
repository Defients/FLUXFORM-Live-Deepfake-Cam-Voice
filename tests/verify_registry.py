"""0.3.0-a3 verification — parameter registry reconciliation.

Verifies engine/parameter_registry.json matches the audited DOT reference
sources 100%: OCULATRIX groups/signed/default/presets, NEOTRIX geometry &
appearance, PHILTRIX/LIPTRIX params+presets+clamps, color-match modes and
non-zero neutrals. Also proves the constrained YAML subset used by the C#
importer parses the real UNLEASHED configs and rejects unsafe constructs.

Usage: python tests/verify_registry.py [dot_src] [registry_json]

Without arguments the audited vendored DOT tree is preferred; the historical
portable staging tree remains only a compatibility fallback for older dev
checkouts.  Explicit paths always win.
"""
import ast
import json
import re
import sys
from pathlib import Path

HERE = Path(__file__).resolve().parent
ROOT = HERE.parent

results = []


def check(name, condition, detail=""):
    results.append((name, bool(condition), detail))
    if not condition:
        print("FAIL  {}  {}".format(name, detail))


def main():
    vendored_dot = ROOT / "vendor" / "dot" / "src" / "dot"
    portable_dot = ROOT / "dist" / "PORTABLE" / "FLUXFORM" / "vendor" / "dot" / "src" / "dot"
    default_dot = vendored_dot if vendored_dot.is_dir() else portable_dot
    dot_src = Path(sys.argv[1]) if len(sys.argv) > 1 else default_dot
    registry_path = Path(sys.argv[2]) if len(sys.argv) > 2 else \
        ROOT / "engine" / "parameter_registry.json"
    doc = json.loads(registry_path.read_text(encoding="utf-8"))
    params = {p["id"]: p for p in doc["parameters"]}
    presets = doc["presets"]

    check("schema_version", doc["schema_version"] == 1)
    check("parameter count", len(params) == 166, str(len(params)))
    check("unique ids", len(params) == len(doc["parameters"]))

    # ---- OCULATRIX: import the audited ocular_settings module directly ----
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    from dot_test_shim import import_dot_module
    sys.path.insert(0, str(dot_src.parent))
    ocular = import_dot_module(dot_src, "dot.ocular_settings")
    eye_ids = [p for p in params if p.startswith("eye_fx_")]
    check("ocular param count", len(eye_ids) == 37, str(len(eye_ids)))
    effect_ids = [k for k in eye_ids if k not in ("eye_fx_strength", "eye_fx_iris_color")]
    group_keys = [k for keys in ocular.GROUPS.values() for k in keys]
    gate = {"ring_width", "ring_softness", "left_gain", "right_gain"}
    check("ocular group count", len(effect_ids) == len(group_keys) == 35,
          "{} vs {}".format(len(effect_ids), len(group_keys)))
    check("ocular EFFECTS = 31 active", sorted(ocular.EFFECTS) ==
          sorted(k for k in group_keys if k not in gate),
          "{} active effects".format(len(ocular.EFFECTS)))
    for group, keys in ocular.GROUPS.items():
        for key in keys:
            pid = "eye_fx_" + key
            check("ocular key " + pid, pid in params and params[pid]["group"] == group)
            if pid in params:
                p = params[pid]
                signed = key in ocular.SIGNED
                check(pid + " signed", (p["min"] == -100) == signed,
                      "min {}".format(p["min"]))
                default = ocular.DEFAULT[key]
                check(pid + " neutral", p["neutral"] == int(round(default * 100)),
                      "{} vs {}".format(p["neutral"], default * 100))
                check(pid + " type/scale",
                      p["type"] == "int" and p["scale"] == 0.01 and p["precision"] == 0)
    check("ocular strength", params["eye_fx_strength"]["neutral"] == 100)
    check("ocular color", params["eye_fx_iris_color"]["neutral"] == "#75928e")
    check("ocular engine_fields",
          all(params["eye_fx_" + k]["engine_field"] == "opt.ocular." + k
              for k in ocular.EFFECTS))
    ocular_presets = presets["ocular"]
    check("ocular preset order", ocular_presets["order"] ==
          ["Custom", "Natural", "Soft Feminine", "Expressive", "Defined", "Performance"])
    for name in ocular_presets["order"]:
        if name == "Custom":
            check("Custom preset empty", ocular_presets["Custom"] == {})
            continue
        source = ocular.PRESETS[name]
        expect = {"eye_fx_" + k: int(round(v * 100)) for k, v in source.items()}
        check("ocular preset " + name, ocular_presets[name] == expect,
              "{} vs {}".format(ocular_presets[name], expect))

    # ---- NEOTRIX geometry & appearance ----
    neotrix_settings = import_dot_module(dot_src, "dot.neotrix.settings")
    geo_ids = [p["id"] for p in params.values() if p["subsystem"] == "neotrix_geometry"]
    check("geometry count", len(geo_ids) == 19)
    check("geometry keys", sorted(geo_ids) == sorted(neotrix_settings.GEOMETRY),
          "{} vs {}".format(sorted(geo_ids), sorted(neotrix_settings.GEOMETRY)))
    look_ids = [p["id"] for p in params.values() if p["subsystem"] == "neotrix_complexion"]
    check("complexion count", len(look_ids) == 8)
    derma_ids = [p["id"] for p in params.values() if p["subsystem"] == "dermatrix"]
    check("dermatrix count", len(derma_ids) == 6, str(len(derma_ids)))
    check("dermatrix keys", sorted(derma_ids) == sorted((
        "complexion_blemish_enabled", "complexion_blemish_mode", "complexion_blemish_strength",
        "complexion_blemish_sensitivity", "complexion_blemish_texture", "complexion_blemish_brush_size")))
    if "complexion_blemish_enabled" in params:
        check("dermatrix neutral disabled", params["complexion_blemish_enabled"]["neutral"] is False)
        check("dermatrix mode neutral", params["complexion_blemish_mode"]["neutral"] == "hybrid" and
              params["complexion_blemish_mode"]["options"] == ["hybrid", "automatic", "manual"])
        check("dermatrix contracts", all(params[k]["hot_reload"] and params[k]["persist"] == "profile" and
              params[k]["availability"] == "always" and params[k]["tab"] == "Skin" for k in derma_ids))
    check("complexion keys",
          sorted(k[5:] for k in look_ids) == sorted(neotrix_settings.APPEARANCE))
    for pid in geo_ids + look_ids:
        p = params[pid]
        check(pid + " domain", p["min"] == -100 and p["max"] == 100 and
              p["neutral"] == 0 and p["scale"] == 1 and p["precision"] == 0)
    check("neotrix_strength", params["neotrix_strength"]["neutral"] == 100 and
          params["neotrix_strength"]["engine_field"] == "neotrix.settings.strength")
    check("pose_adaptation", params["neotrix_pose_adaptation"]["neutral"] is True)
    check("geometry_stage", params["neotrix_geometry_stage"]["options"] == ["post", "pre"]
          and params["neotrix_geometry_stage"]["neutral"] == "post" and
          params["neotrix_geometry_stage"]["reset_class"] == "alignment")

    # ---- hard execution switches: off must mean the section is not entered ----
    for pid, tab, group in (
        ("neotrix_enabled", "Appearance", "Master"),
        ("refinement_enabled", "Appearance", "Master"),
        ("midline_enabled", "Appearance", "Master"),
        ("oculatrix_enabled", "Eyes", "Master"),
        ("philtrix_enabled", "Lips", "PHILTRIX"),
        ("liptrix_enabled", "Lips", "LIPTRIX"),
        ("crease_enabled", "Lips", "Perioral"),
        ("gpen_enabled", "Skin", "Restoration"),
    ):
        check(pid, pid in params and params[pid]["type"] == "bool" and
              params[pid]["neutral"] is True and params[pid]["tab"] == tab and
              params[pid]["group"] == group and params[pid]["hot_reload"] is True)

    # ---- PHILTRIX / LIPTRIX: parsed textually to avoid heavy imports ----
    def clamp_bounds(path, class_name):
        source = (dot_src / "simswap" / "util" / path).read_text(encoding="utf-8")
        tree = ast.parse(source)
        params_out = {}
        for node in ast.walk(tree):
            if not (isinstance(node, ast.ClassDef) and node.name == class_name):
                continue
            for sub in ast.walk(node):
                if isinstance(sub, ast.Call) and getattr(sub.func, "attr", "") == "clip" \
                        and len(sub.args) == 3 and isinstance(sub.args[0], ast.Attribute):
                    field = sub.args[0].attr
                    lo = ast.literal_eval(sub.args[1])
                    hi = ast.literal_eval(sub.args[2])
                    params_out[field] = (lo, hi)
        return params_out

    phil_bounds = clamp_bounds("philtrix.py", "PhiltrumParams")
    check("philtrix clamps", phil_bounds == {
        "shorten": (0.0, 0.20), "soften": (0.0, 0.50), "flatten": (0.0, 0.40),
        "width": (-0.15, 0.15), "shadow_reduce": (0.0, 0.50)},
        str(phil_bounds))
    for key, (lo, hi) in phil_bounds.items():
        pid = "philtrum_" + key
        check(pid, pid in params and params[pid]["precision"] == 2 and
              abs(params[pid]["scale"] * params[pid]["min"] - lo) < 1e-9 and
              abs(params[pid]["scale"] * params[pid]["max"] - hi) < 1e-9,
              "scale {} bounds {}..{} vs engine {}..{}".format(
                  params[pid]["scale"] if pid in params else None,
                  params[pid]["min"] if pid in params else None,
                  params[pid]["max"] if pid in params else None, lo, hi))
    lip_bounds = clamp_bounds("liptrix.py", "LipParams")
    check("liptrix clamps", lip_bounds == {
        "width": (-0.15, 0.15), "upper_fullness": (-0.25, 0.25),
        "lower_fullness": (-0.25, 0.25), "cupid_definition": (-0.15, 0.15),
        "corner_lift": (-0.08, 0.08), "edge_soften": (0.0, 0.30)},
        str(lip_bounds))
    for key, (lo, hi) in lip_bounds.items():
        pid = "lip_" + key
        check(pid, pid in params and params[pid]["precision"] == 2 and
              abs(params[pid]["scale"] * params[pid]["min"] - lo) < 1e-9 and
              abs(params[pid]["scale"] * params[pid]["max"] - hi) < 1e-9,
              "scale {} bounds {}..{} vs engine {}..{}".format(
                  params[pid]["scale"] if pid in params else None,
                  params[pid]["min"] if pid in params else None,
                  params[pid]["max"] if pid in params else None, lo, hi))

    # ---- presets converted exactly to UI units ----
    def literal_presets(path, name):
        source = (dot_src / "simswap" / "util" / path).read_text(encoding="utf-8")
        tree = ast.parse(source)
        for node in ast.walk(tree):
            if isinstance(node, ast.Assign):
                for target in node.targets:
                    if isinstance(target, ast.Name) and target.id == name:
                        return ast.literal_eval(node.value)
        return None

    phil_presets = literal_presets("philtrix.py", "PHILTRUM_PRESETS") or \
        literal_presets("philtrix.py", "PRESETS")
    check("philtrix presets present", phil_presets is not None)
    if phil_presets:
        check("philtrix preset names",
              presets["philtrix"]["order"] == list(phil_presets.keys()),
              "{} vs {}".format(presets["philtrix"]["order"], list(phil_presets)))
        for name, values in phil_presets.items():
            expect = {}
            for key, value in values.items():
                pid = key
                if pid not in params:
                    continue
                expect[pid] = round(value / params[pid]["scale"], 2)
            check("philtrix preset " + name,
                  all(abs(presets["philtrix"][name].get(k, 0) - v) < 0.005
                      for k, v in expect.items()),
                  "{} vs {}".format(presets["philtrix"][name], expect))
    lip_presets = literal_presets("liptrix.py", "LIP_PRESETS") or \
        literal_presets("liptrix.py", "PRESETS")
    check("liptrix presets present", lip_presets is not None)
    if lip_presets:
        check("liptrix preset names",
              presets["liptrix"]["order"] == list(lip_presets.keys()),
              "{} vs {}".format(presets["liptrix"]["order"], list(lip_presets)))
        for name, values in lip_presets.items():
            expect = {}
            for key, value in values.items():
                pid = key
                if pid not in params:
                    continue
                expect[pid] = round(value / params[pid]["scale"], 2)
            check("liptrix preset " + name,
                  all(abs(presets["liptrix"][name].get(k, 0) - v) < 0.005
                      for k, v in expect.items()),
                  "{} vs {}".format(presets["liptrix"][name], expect))

    # ---- skin + misc params ----
    check("crease_smooth", params["crease_smooth"]["scale"] == 0.01 and
          params["crease_smooth"]["reset_class"] == "residency_audit" and
          params["crease_smooth"]["precision"] == 2)
    check("midline_align", params["midline_align"]["scale"] == 0.01 and
          params["midline_align"]["max"] == 100.0)
    check("fluxshadow", params["fluxshadow_strength"]["scale"] == 0.01 and
          params["fluxshadow_strength"]["engine_field"] == "neotrix_runtime.SHADOW_STRENGTH")
    check("color_match", params["color_match_mode"]["options"] == ["off", "subtle", "adaptive"]
          and params["color_match_mode"]["neutral"] == "off")
    check("gpen_strength", params["gpen_strength"]["neutral"] == 70.0 and
          params["gpen_strength"]["precision"] == 2 and
          params["gpen_strength"]["reset_class"] == "residency_audit")
    # ---- split sculpting presets + bounded extended entry ----
    check("split neotrix preset groups exist",
          "neotrix_face" in presets and "neotrix_nose" in presets and
          "extreme_sculpted" in presets["neotrix_face"] and
          "extreme_narrow" in presets["neotrix_nose"])
    if "neotrix_face" in presets:
        check("extreme face preset uses extended jaw range",
              presets["neotrix_face"]["extreme_sculpted"].get("jaw_width") == -85 and
              presets["neotrix_face"]["extreme_sculpted"].get("cheek_contour") == 65)
    if "neotrix_nose" in presets:
        check("extreme nose preset uses extended nose range",
              presets["neotrix_nose"]["extreme_narrow"].get("nose_width") == -120 and
              presets["neotrix_nose"]["extreme_narrow"].get("midface_compression") == 36)
    geometry_rows = [p for p in params.values() if p["subsystem"] == "neotrix_geometry"]
    complexion_rows = [p for p in params.values() if p["subsystem"] == "neotrix_complexion"]
    check("neotrix extended-entry schema bounds",
          all(p.get("entry_min") == -200 and p.get("entry_max") == 200 for p in geometry_rows) and
          all(p.get("entry_min") == -200 and p.get("entry_max") == 200 for p in complexion_rows))

    cosmetrix = [p for p in params.values() if p["subsystem"] == "cosmetrix"]
    check("cosmetrix count", len(cosmetrix) == 62, str(len(cosmetrix)))
    check("cosmetrix master", params["cosmetrix_enabled"]["neutral"] is False and
          params["cosmetrix_identity_swap"]["neutral"] is True)
    check("cosmetrix lip hole contract", params["lip_color_enabled"]["type"] == "bool" and
          params["lip_color_finish"]["options"] == ["satin", "matte", "gloss"])
    check("cosmetrix stubble contract", params["facial_hair_stubble_enabled"]["type"] == "bool" and
          params["facial_hair_stubble_enabled"]["group"] == "Facial Hair" and
          params["facial_hair_stubble_enabled"]["tab"] == "Skin" and
          params["facial_hair_stubble_color"]["type"] == "color" and
          params["facial_hair_stubble_density"]["max"] == 100 and
          params["facial_hair_stubble_opacity"]["max"] == 100 and
          params["facial_hair_stubble_softness"]["max"] == 100 and
          params["facial_hair_stubble_mode"]["options"] == ["add", "remove"] and
          params["facial_hair_stubble_mode"]["neutral"] == "add" and
          params["facial_hair_stubble_removal_strength"]["max"] == 100 and
          params["facial_hair_stubble_removal_shadow"]["max"] == 100 and
          params["facial_hair_stubble_removal_detail"]["max"] == 100)
    check("cosmetrix hot profile persistence", all(p["hot_reload"] and p["persist"] == "profile" and
          p["availability"] == "always" for p in cosmetrix))
    cosmetrix_presets = presets["cosmetrix"]
    check("cosmetrix preset order", cosmetrix_presets["order"] ==
          ["Bare", "Natural", "Soft Glam", "Full Glam", "E-Girl", "Gothic",
           "Androgynous", "Editorial", "Masculine Stubble", "CosmoTech"])
    check("masculine stubble preset enabled", cosmetrix_presets["Masculine Stubble"]["cosmetrix_enabled"] is True and
          cosmetrix_presets["Masculine Stubble"]["facial_hair_stubble_enabled"] is True and
          cosmetrix_presets["Masculine Stubble"]["facial_hair_stubble_mode"] == "add")
    check("cosmetrix preset completeness", all(
          set(cosmetrix_presets[name]) == {p["id"] for p in cosmetrix}
          for name in cosmetrix_presets["order"]))
    check("bare preset disabled", cosmetrix_presets["Bare"]["cosmetrix_enabled"] is False)
    check("tabs", {p["tab"] for p in params.values()} ==
          {"Appearance", "Eyes", "Lips", "Skin"})

    # ---- constrained YAML subset: mirror of the C# parser semantics ----
    def constrained_yaml(text):
        out = {}
        for index, line in enumerate(text.replace("\r\n", "\n").split("\n"), 1):
            stripped = line.strip()
            if not stripped or stripped.startswith("#"):
                continue
            if line[0] in " \t":
                raise ValueError("nested YAML at line {}".format(index))
            if stripped.startswith("-"):
                raise ValueError("sequence at line {}".format(index))
            match = re.match(r"^([^#:\s][^:]*?):[ \t]*(.*?)[ \t]*$", line)
            if not match:
                raise ValueError("invalid line {}".format(index))
            key, raw = match.group(1).strip(), match.group(2)
            if raw.startswith(("!!", "&", "*", "[", "|", ">")) or \
                    (raw.startswith("{") and raw != "{}"):
                raise ValueError("unsafe construct at line {} ({})".format(index, key))
            cut = len(raw)
            single = dbl = False
            for i, ch in enumerate(raw):
                if ch == "'" and not dbl:
                    single = not single
                elif ch == '"' and not single:
                    dbl = not dbl
                elif ch == "#" and not single and not dbl and (i == 0 or raw[i - 1] == " "):
                    cut = i
                    break
            value = raw[:cut].strip()
            if key in out:
                raise ValueError("duplicate key " + key)
            out[key] = value
        return out

    dot_root = dot_src.parent.parent
    for name in ("simswap.aesthetrix.ocular.yaml", "simswap.aesthetrix.yaml"):
        config = dot_root / "configs" / name
        parsed = constrained_yaml(config.read_text(encoding="utf-8-sig"))
        check(name + " parses", len(parsed) > 5, str(len(parsed)))
    ocular_cfg = constrained_yaml((dot_root / "configs" / "simswap.aesthetrix.ocular.yaml")
                                  .read_text(encoding="utf-8-sig"))
    check("ocular yaml strength", ocular_cfg.get("strength") == "0.67")
    check("ocular yaml color", ocular_cfg.get("color") == "'#400080'")
    check("ocular yaml upper_lash", ocular_cfg.get("upper_lash") == "0.9")
    engine_cfg = constrained_yaml((dot_root / "configs" / "simswap.aesthetrix.yaml")
                                  .read_text(encoding="utf-8-sig"))
    check("aesthetrix philtrum_shorten", engine_cfg.get("philtrum_shorten") == "0.0")

    for bad, label in [
            ("key: !!python/object/new:os.system ['calc']", "unsafe tag"),
            ("key: &anchor 1", "anchor"),
            ("key: *alias", "alias"),
            ("key: [1, 2]", "flow sequence"),
            ("key: {a: 1}", "non-empty flow map"),
            ("key: |\n  block", "block scalar"),
            ("- item", "sequence entry"),
            ("  nested: 1", "nested map"),
            ("key: 1\nkey: 2", "duplicate key"),
            ("no colon here", "unstructured")]:
        try:
            constrained_yaml(bad)
            check("yaml rejects " + label, False, "accepted {!r}".format(bad))
        except ValueError:
            check("yaml rejects " + label, True)

    failed = [r for r in results if not r[1]]
    print("\n{} checks, {} failed".format(len(results), len(failed)))
    return 2 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
