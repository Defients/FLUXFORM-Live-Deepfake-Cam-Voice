import json
from collections import OrderedDict

P = []


def add(pid, label, subsystem, tab, group, desc, type_, min_, max_, neutral, default,
        precision, scale, unit, engine_field, hot_reload=True, reset_class="none",
        persist="profile", availability="replace_only", options=None, notes=""):
    e = OrderedDict()
    e["id"] = pid
    e["label"] = label
    e["subsystem"] = subsystem
    e["tab"] = tab
    e["group"] = group
    e["description"] = desc
    e["type"] = type_
    e["min"] = min_
    e["max"] = max_
    e["neutral"] = neutral
    e["default"] = default
    e["precision"] = precision
    e["scale"] = scale
    e["unit"] = unit
    if options is not None:
        e["options"] = options
    e["engine_field"] = engine_field
    e["hot_reload"] = hot_reload
    e["reset_class"] = reset_class
    e["persist"] = persist
    e["availability"] = availability
    e["notes"] = notes
    P.append(e)


# A. NEOTRIX geometry (19, signed ints, -100..100, scale 1)
GEO_GROUPS = OrderedDict([
    ("Upper Face & Eyes", [
        ("eye_width", "Eye Width"), ("eye_height", "Eye Height"),
        ("eye_roundness", "Eye Roundness"), ("iris_scale", "Iris Scale"),
        ("eye_spacing", "Eye Spacing"), ("eyebrow_geometry", "Eyebrow Geometry")]),
    ("Midface & Nose", [
        ("nose_width", "Nose Width"), ("nose_length", "Nose Length"),
        ("midface_compression", "Midface Compression"), ("cheek_volume", "Cheek Volume"),
        ("cheek_contour", "Cheek Contour")]),
    ("Jaw & Chin", [
        ("jaw_width", "Jaw Width"), ("jaw_taper", "Jaw Taper"),
        ("chin_length", "Chin Length"), ("chin_width", "Chin Width"),
        ("chin_curvature", "Chin Curvature"), ("lower_face_compression", "Lower Face Compression"),
        ("forehead", "Forehead"), ("temples", "Temples")]),
])
for group, keys in GEO_GROUPS.items():
    for key, label in keys:
        add(key, label, "neotrix_geometry", "Appearance", group,
            "NEOTRIX geometric " + label.lower() + " sculpting.",
            "int", -100, 100, 0, 0, 0, 1, "%",
            "neotrix.settings.geometry." + key,
            availability="always")

# B. NEOTRIX master & structure
add("neotrix_strength", "NEOTRIX Strength", "neotrix_master", "Appearance", "Master",
    "Master strength of the whole NEOTRIX pass.", "int", 0, 100, 100, 100, 0, 1, "%",
    "neotrix.settings.strength", availability="replace_only")
add("neotrix_pose_adaptation", "Pose Guard", "neotrix_master", "Appearance", "Master",
    "Pose-adaptive geometry guarded by the FLUXPOSE gate.", "bool", None, None, True, True, 0, 1, "",
    "neotrix.settings.pose_adaptation", availability="replace_only")
add("neotrix_geometry_stage", "Geometry Stage", "neotrix_master", "Appearance", "Master",
    "Apply geometry pre-swap crop or post-composite.", "enum", None, None, "post", "post", 0, 1, "",
    "neotrix.settings.geometry_stage", reset_class="alignment",
    options=["post", "pre"], availability="replace_only",
    notes="Pre-swap geometry resets the crop alignment.")
add("midline_align", "Midline Align", "midline", "Appearance", "Master",
    "Nose, philtrum and mouth midline alignment strength.", "decimal", 0.0, 100.0, 0.0, 0.0, 2, 0.01, "%",
    "opt.midline_align", availability="replace_only")

# C. OCULATRIX (35 group + strength + color)
OCU_GROUPS = OrderedDict([
    ("Morph", [("width", "Width"), ("upper_open", "Upper Open"), ("lower_open", "Lower Open"),
               ("outer_tilt", "Outer Tilt"), ("inner_tilt", "Inner Tilt"), ("almond", "Almond"),
               ("upper_arch", "Upper Arch"), ("lower_curve", "Lower Curve")]),
    ("Optics", [("iris_size", "Iris Size"), ("iris_brightness", "Iris Brightness"),
                ("iris_saturation", "Iris Saturation"), ("iris_contrast", "Iris Contrast"),
                ("iris_clarity", "Iris Clarity"), ("iris_warmth", "Iris Warmth"),
                ("iris_recolor", "Iris Recolor"), ("ring_strength", "Ring Strength"),
                ("ring_width", "Ring Width"), ("ring_softness", "Ring Softness")]),
    ("Sclera", [("sclera_light", "Sclera Light"), ("sclera_red", "Sclera Red"),
                ("sclera_neutral", "Sclera Neutral")]),
    ("Orbit", [("under_light", "Under-Eye Light"), ("trough", "Tear Trough"),
               ("texture", "Texture"), ("upper_shadow", "Upper Shadow")]),
    ("Brows", [("brow_lift", "Brow Lift"), ("brow_arch", "Brow Arch"),
               ("brow_tail", "Brow Tail"), ("brow_inner", "Brow Inner")]),
    ("Lashes", [("upper_lash", "Upper Lash"), ("lower_lash", "Lower Lash"),
                ("outer_lash", "Outer Lash")]),
    ("Balance", [("left_gain", "Left Gain"), ("right_gain", "Right Gain"), ("symmetry", "Symmetry")]),
])
OCU_SIGNED = (set(k for k, _ in OCU_GROUPS["Morph"]) | set(k for k, _ in OCU_GROUPS["Brows"]) |
              {"iris_size", "iris_brightness", "iris_saturation", "iris_contrast", "iris_warmth"})
OCU_NEUTRAL = {"ring_width": 40, "ring_softness": 60, "left_gain": 100, "right_gain": 100}

add("eye_fx_strength", "OCULATRIX Strength", "oculatrix", "Eyes", "Master",
    "Master strength of the OCULATRIX eye pass.", "int", 0, 100, 100, 100, 0, 0.01, "%",
    "opt.ocular.strength")
add("eye_fx_iris_color", "Iris Color", "oculatrix", "Eyes", "Master",
    "Recolor target iris tone.", "color", None, None, "#75928e", "#75928e", 0, 1, "",
    "opt.ocular.color")
for group, keys in OCU_GROUPS.items():
    for key, label in keys:
        signed = key in OCU_SIGNED
        neutral = OCU_NEUTRAL.get(key, 0)
        add("eye_fx_" + key, label, "oculatrix", "Eyes", group,
            "OCULATRIX " + group.lower() + " control " + label.lower() + ".",
            "int", -100 if signed else 0, 100, neutral, neutral, 0, 0.01, "%",
            "opt.ocular." + key)

# D. Lips
add("crease_smooth", "Crease Smooth", "crease", "Lips", "Perioral",
    "Nasolabial and lip-corner crease smoothing.", "decimal", 0.0, 100.0, 0.0, 0.0, 2, 0.01, "%",
    "opt.crease_smooth", reset_class="residency_audit")
PHIL = [
    ("philtrum_shorten", "Philtrum Shorten", 0.0, 100.0, 0.0020, "0.0..0.20"),
    ("philtrum_soften", "Philtrum Soften", 0.0, 100.0, 0.0050, "0.0..0.50"),
    ("philtrum_flatten", "Philtrum Flatten", 0.0, 100.0, 0.0040, "0.0..0.40"),
    ("philtrum_width", "Philtrum Width", -100.0, 100.0, 0.0015, "-0.15..0.15"),
    ("philtrum_shadow_reduce", "Philtrum Shadow Reduce", 0.0, 100.0, 0.0050, "0.0..0.50"),
]
for key, label, mn, mx, scale, rng in PHIL:
    add(key, label, "philtrix", "Lips", "PHILTRIX",
        "PHILTRIX " + label.lower() + " (" + rng + " engine units).",
        "decimal", mn, mx, 0.0, 0.0, 2, scale, "%", "opt." + key)
LIPS = [
    ("lip_width", "Lip Width", -100.0, 100.0, 0.0015, "-0.15..0.15"),
    ("lip_upper_fullness", "Upper Lip Fullness", -100.0, 100.0, 0.0025, "-0.25..0.25"),
    ("lip_lower_fullness", "Lower Lip Fullness", -100.0, 100.0, 0.0025, "-0.25..0.25"),
    ("lip_cupid_definition", "Cupid Definition", -100.0, 100.0, 0.0015, "-0.15..0.15"),
    ("lip_corner_lift", "Lip Corner Lift", -100.0, 100.0, 0.0008, "-0.08..0.08"),
    ("lip_edge_soften", "Lip Edge Soften", 0.0, 100.0, 0.0030, "0.0..0.30"),
]
for key, label, mn, mx, scale, rng in LIPS:
    add(key, label, "liptrix", "Lips", "LIPTRIX",
        "LIPTRIX " + label.lower() + " (" + rng + " engine units).",
        "decimal", mn, mx, 0.0, 0.0, 2, scale, "%", "opt." + key)

# E. Skin
LOOK = [("look_brightness", "Brightness"), ("look_uniformity", "Uniformity"),
        ("look_contrast", "Contrast"), ("look_texture_preservation", "Texture Preservation"),
        ("look_contour_softness", "Contour Softness"), ("look_under_eye", "Under-Eye"),
        ("look_warmth", "Warmth"), ("look_redness", "Redness")]
for key, label in LOOK:
    add(key, label, "neotrix_complexion", "Skin", "Complexion",
        "NEOTRIX complexion " + label.lower() + ".",
        "int", -100, 100, 0, 0, 0, 1, "%",
        "neotrix.settings.appearance." + key[5:], availability="replace_only")
add("fluxshadow_strength", "FLUXSHADOW Strength", "fluxshadow", "Skin", "Shadow & Tone",
    "Post-swap neck and jawline shadow sculpting.", "int", 0, 100, 0, 0, 0, 0.01, "%",
    "neotrix_runtime.SHADOW_STRENGTH",
    notes="Presets Off 0 / Soft 60 / Strong 100.")
add("color_match_mode", "Color Match", "color_match", "Skin", "Shadow & Tone",
    "LAB color transfer onto swapped crops before GPEN.", "enum", None, None, "off", "off", 0, 1, "",
    "opt.color_match", options=["off", "subtle", "adaptive"],
    notes="Enabling color match uses host GPEN instead of GPU residency.")
add("color_match_strength", "Color Match Strength", "color_match", "Skin", "Shadow & Tone",
    "Color match blend strength.", "int", 0, 100, 0, 0, 0, 0.01, "%",
    "opt.color_match_strength")
add("gpen_strength", "GPEN-256 Blend", "restoration", "Skin", "Restoration",
    "GPEN-256 restoration blend. Shared live state with Performance.",
    "decimal", 0.0, 100.0, 70.0, 70.0, 2, 0.01, "%",
    "opt.gpen_strength", reset_class="residency_audit", persist="pref",
    availability="replace_only")

# Presets in UI units
presets = OrderedDict()
presets["ocular"] = OrderedDict([
    ("order", ["Custom", "Natural", "Soft Feminine", "Expressive", "Defined", "Performance"]),
    ("Custom", {}),
    ("Natural", {"eye_fx_upper_open": 10, "eye_fx_iris_contrast": 12, "eye_fx_under_light": 15}),
    ("Soft Feminine", {"eye_fx_width": 18, "eye_fx_upper_open": 42, "eye_fx_lower_open": 12,
                       "eye_fx_almond": 32, "eye_fx_outer_tilt": 30, "eye_fx_brow_tail": 18,
                       "eye_fx_upper_lash": 24, "eye_fx_iris_contrast": 16,
                       "eye_fx_under_light": 32, "eye_fx_trough": 18}),
    ("Expressive", {"eye_fx_width": 32, "eye_fx_upper_open": 58, "eye_fx_lower_open": 22,
                    "eye_fx_outer_tilt": 25, "eye_fx_upper_arch": 32, "eye_fx_iris_size": 30,
                    "eye_fx_iris_contrast": 25, "eye_fx_upper_lash": 25}),
    ("Defined", {"eye_fx_upper_lash": 58, "eye_fx_lower_lash": 18, "eye_fx_outer_lash": 45,
                 "eye_fx_iris_contrast": 38, "eye_fx_iris_clarity": 25,
                 "eye_fx_ring_strength": 32, "eye_fx_trough": 24}),
    ("Performance", {"eye_fx_upper_open": 38, "eye_fx_width": 15, "eye_fx_almond": 24,
                     "eye_fx_outer_tilt": 22}),
])
presets["philtrix"] = OrderedDict([
    ("order", ["off", "subtle", "moderate"]),
    ("off", {}),
    ("subtle", {"philtrum_shorten": 12.5, "philtrum_soften": 30.0, "philtrum_flatten": 12.5,
                "philtrum_width": 0.0, "philtrum_shadow_reduce": 20.0}),
    ("moderate", {"philtrum_shorten": 30.0, "philtrum_soften": 56.0, "philtrum_flatten": 35.0,
                  "philtrum_width": -26.67, "philtrum_shadow_reduce": 40.0}),
])
presets["liptrix"] = OrderedDict([
    ("order", ["off", "natural", "delicate", "petite", "full"]),
    ("off", {}),
    ("natural", {"lip_width": 0.0, "lip_upper_fullness": -10.0, "lip_lower_fullness": -16.0,
                 "lip_cupid_definition": 0.0, "lip_corner_lift": 0.0, "lip_edge_soften": 8.33}),
    ("delicate", {"lip_width": -10.0, "lip_upper_fullness": -16.0, "lip_lower_fullness": -26.0,
                  "lip_cupid_definition": 16.67, "lip_corner_lift": 12.5, "lip_edge_soften": 16.67}),
    ("petite", {"lip_width": -30.0, "lip_upper_fullness": -34.0, "lip_lower_fullness": -48.0,
                "lip_cupid_definition": 23.33, "lip_corner_lift": 6.25, "lip_edge_soften": 16.67}),
    ("full", {"lip_width": 10.0, "lip_upper_fullness": 32.0, "lip_lower_fullness": 40.0,
              "lip_cupid_definition": 13.33, "lip_corner_lift": 6.25, "lip_edge_soften": 8.33}),
])
presets["fluxshadow"] = OrderedDict([("order", ["Off", "Soft", "Strong"]),
                                     ("Off", 0), ("Soft", 60), ("Strong", 100)])
presets["color_match"] = OrderedDict([("order", ["Off", "Subtle", "Adaptive"]),
                                      ("Off", "off"), ("Subtle", "subtle"), ("Adaptive", "adaptive")])
presets["neotrix"] = OrderedDict([("order", ["neutral", "conservative", "experimental"]),
    ("neutral", {}),
    ("conservative", {"eye_width": 9, "eye_height": 13, "nose_width": -7,
                      "jaw_width": -10, "chin_length": -9}),
    ("experimental", {"eye_width": 18, "eye_height": 24, "eye_roundness": 12,
                      "eye_spacing": 5, "nose_width": -14, "nose_length": -7,
                      "cheek_volume": 9, "jaw_width": -18, "jaw_taper": 7,
                      "chin_length": -16, "lower_face_compression": 8,
                      "look_brightness": 8, "look_under_eye": 8}),
])

doc = OrderedDict([("schema_version", 1), ("parameters", P), ("presets", presets)])
out = json.dumps(doc, indent=2)
open("engine/parameter_registry.json", "w", encoding="utf-8", newline="\n").write(out + "\n")
print("wrote", len(P), "parameters")
