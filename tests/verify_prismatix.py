"""Deterministic PRISMATIX IV refinement-authoring and library validation.

Static architectural invariants for the refinement studio, subsystem presets,
atomic undo integration and the COSMETRIX saved-look library.  These checks
complement the in-process functional cases in --alpha3-test by pinning the
source structure those mechanisms depend on.
"""
import sys
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
results = []


def check(name, condition, detail=""):
    results.append((name, bool(condition)))
    print(("PASS" if condition else "FAIL"), name, detail)


def read(rel):
    return (ROOT / rel).read_text(encoding="utf-8", errors="ignore")


def main():
    edit_look = read("src/EditLook.cs")
    studio = read("src/StudioSurface.cs")
    makeup = read("src/MakeupWorkspace.cs")
    aesthetrix = read("src/Aesthetrix.cs")
    shell = read("src/Shell.cs")
    palette = read("src/WorkspaceSurfaces.cs")
    validation = read("src/Validation.cs")
    designsystem = read("src/DesignSystem.cs")
    preferences = read("src/Preferences.cs")
    refinement = read("src/RefinementWorkspace.cs")

    # ---- refinement region studios expose presets + execution switches ----
    check("region specs carry presets and switches",
          "SwitchIds" in edit_look and "RegionPresetSpec" in edit_look and
          "DrawRegionPresetsAndSwitches" in edit_look)
    check("subsystem preset apply/detect pair implemented",
          "ApplySubsystemPreset" in edit_look and "DetectSubsystemPreset" in edit_look)
    check("preset application is one undoable snapshot",
          edit_look.count("RecordAppearanceSnapshot(snapshotBefore, geometry)") >= 1)
    check("region preset rows register spectrix categories",
          '"preset|"' in edit_look and "spectrixCategories[catKey]" in edit_look)
    check("dermatrix surfaces in the skin region without expanding all",
          'region.Name == "Skin" && !refinementAllOpen' in edit_look and
          "AddBlemishManualControls" in edit_look)
    check("region reset covers switches and preset targets",
          "RegionAllParameterIds" in edit_look)

    # ---- atomic master switch ----
    check("refinement master switch is atomic",
          "SetRefinementMasterEnabled" in studio and
          'Profiles.Set(geometry, "neotrix_enabled", enabled)' in studio and
          'Profiles.Set(geometry, "refinement_enabled", enabled)' in studio and
          "RecordAppearanceSnapshot(before, geometry)" in studio)
    check("master switches excluded from adjustment counts",
          "IsRefinementMasterSwitch" in studio)
    check("wardrobe reports refinement-off honestly",
          '"Refinement off"' in read("src/Wardrobe.cs"))

    # ---- saved cosmetic look library ----
    check("saved look library lives in user settings",
          'Path.Combine(root, "settings", "looks")' in makeup)
    check("saved look round-trip primitives present",
          "WriteCosmetrixLookFile" in makeup and "DetectCosmetrixLook" in makeup and
          "NormalizeLookName" in makeup and "DeleteCosmetrixLook" in makeup)
    check("built-in look names reserved against collisions",
          'Registry.PresetNames("cosmetrix")' in makeup and
          "is a built-in look name" in makeup)
    check("saved look application is validated decode",
          "DecodeCosmeticLook(customPath)" in makeup)
    check("look detection honest about manual edits",
          '"Custom"' in makeup and "DetectCosmetrixLook" in makeup)

    # ---- command palette exposes the new authoring surface ----
    check("palette carries undo/redo",
          '"Undo appearance edit"' in palette and '"Redo appearance edit"' in palette)
    check("palette carries refinement master + presets",
          '"Refinement master on"' in palette and "ApplySubsystemPreset(localGroup, localPreset)" in palette)
    check("palette carries cosmetic looks",
          "ApplyCosmetrixLook(localLook)" in palette and "SaveCosmetrixLook" in palette)

    # ---- dead legacy rendering tree removed ----
    for dead in ("DrawAppearance", "DrawEyes", "DrawLips", "private void DrawSkin",
                 "DrawPresetCombo", "DrawResetSection", "DrawIntRow", "DrawDecimalRow",
                 "DrawBoolRow", "DrawEnumRow", "DrawColorRow", "eyesFilter"):
        check("legacy aesthetrix tree removed " + dead, dead not in aesthetrix)
    check("aesthetrix retains live shared services",
          "ParamChanged" in aesthetrix and "RenderEffectiveConfig" in aesthetrix and
          "DrawGpenBlend" in aesthetrix)

    # ---- inspector reflow covers plain region rows ----
    check("inspector reflow tracks region rows",
          '"reflow_row"' in shell and 'Equals(control.Tag, "reflow_row")' in shell)

    # ---- PRISMATIX VI motion/material invariants ----
    motion = read("src/Motion.cs")
    design = read("src/DesignSystem.cs")
    prism = read("src/Prismatix.cs")
    prefs = read("src/Preferences.cs")
    settings = read("src/Settings.cs")
    portal = read("src/Portal.cs")
    check("central time-based motion clock present",
          "Stopwatch.GetTimestamp" in motion and "Interval = 33" in motion and
          "EaseOutCubic" in motion and "EaseInOutCubic" in motion)
    check("reduced/static motion modes are real rendering modes",
          "MotionMode { Living, Reduced, Static }" in motion and
          "InteractionEnabled" in motion and "AtmosphereEnabled" in motion)
    check("interface motion is user-controllable and persisted",
          '"motion_mode"' in prefs and '"Interface motion"' in settings and
          'Motion.ApplyMode(selectedMotion)' in settings)
    check("operating-system reduced-motion preference honored",
          "SystemParametersInfo" in motion and "OperatingSystemDefault" in portal)
    check("motion mode transitions complete in-flight channels",
          "internal void Complete" in motion and "channels[i].Complete()" in motion and
          "ValidateMotionModeCompletion(cases)" in validation)
    check("destination selection uses interruptible spatial motion",
          "selectionMotion" in prism and "CurrentSelectionBounds" in prism and
          "Motion.ToggleMs" in prism)
    check("shared controls consume centralized motion channels",
          design.count("new MotionChannel") >= 6 and "hoverGlow.To" in design)
    check("visual audit records destination motion frames",
          "motion-destination-t35" in palette and "motion-destination-t215" in palette)

    # ---- Creature Display typography invariants ----
    build = read("Build.ps1")
    check("creature font resource is embedded and staged",
          "Fluxform.Resources.creature.ttf" in build and "assets/fonts/creature.ttf" in read(".github/workflows/ci.yml"))
    check("private font loader registers both GDI and GDI+ paths",
          "AddFontMemResourceEx" in design and "PrivateFontCollection" in design and
          "DisplayFont" in design)
    check("display hierarchy uses creature-capable tokens",
          "Heading = DisplayFont" in design and "TabStrong = DisplayFont" in design and
          "Subhead = DisplayFont" in design and "DialogTitle = DisplayFont" in design)
    check("controls use legible native typography beneath the display hierarchy",
          'Button = F("Segoe UI"' in design and 'SmallStrong = F("Segoe UI Semibold"' in design and
          "Ui.TabStrong" in prism and "Ui.DisplayFont" in prism)
    check("body, control and mono typography remain exempt",
          'Body = F("Segoe UI"' in design and 'Mono = F("Consolas"' in design and
          'ButtonSmall = F("Segoe UI"' in design)

    # ---- FLUX//DIRECTOR cue deck invariants ----
    wardrobe = read("src/Wardrobe.cs")
    check("director cue deck is a first-class Studio control",
          "CueTile" in prism and "cueDeck" in studio and "RefreshDirectorCues" in studio)
    check("director cue rail is collapsed by default",
          "private bool directorCuesExpanded;" in studio and
          "directorCuesExpanded = true" not in studio)
    check("director cue rail has a production Studio toggle",
          "cueDeckToggle" in studio and "SetDirectorCuesExpanded" in studio and
          "FluxIcon.ChevronUp" in studio and "Collapse director cue rail" in studio)
    check("collapsed cue rail is omitted from Studio layout and returns its gap",
          "if (directorCuesExpanded)" in shell and "place(cueDeck, cue)" in shell and
          "bar.Top - gap - r.Y" in shell)
    check("director cue rail expansion is a portable strict preference",
          '"director_cues_expanded"' in prefs and
          'values.TryGetValue("director_cues_expanded", out uiText) && uiText == "true"' in prefs)
    check("director cue rail visibility is discoverable in the command palette",
          '"Show director cue rail"' in palette and '"Hide director cue rail"' in palette and
          '"ui:director-cue-rail"' in palette)
    check("visual audit uses the production cue-rail toggle path",
          "studio-cues-expanded" in palette and "cueDeckToggle.PerformClick()" in palette)
    check("hidden cue rail cannot strand keyboard focus",
          "cueDeck.ContainsFocus" in studio and "cueDeckToggle.Focus()" in studio)
    check("director activation reuses the verified wardrobe apply barrier",
          "ApplyIdentityRecord(entry.Record, entry.Path, false)" in studio and
          "IdentityOperationInProgress()" in studio)
    check("director wardrobe scan is cache-invalidated rather than reparsed per refresh",
          "DirectorEntries()" in studio and "directorEntriesSignature" in studio and
          "cueEntries = DirectorEntries()" in palette)
    check("director cue assignments are portable strict preferences",
          '"identity_cues"' in prefs and "SerializeDirectorCues" in studio and
          "ParseDirectorCues" in studio and "Guid.TryParse" in studio)
    check("director cues have global performance keyboard access",
          "cueKey >= Keys.D1 && cueKey <= Keys.D8" in shell and
          "ActivateDirectorCue(cueSlot)" in shell)
    check("director cues are discoverable in palette and wardrobe",
          '"Fire director cue "' in palette and '"Assign identities to director cues"' in palette and
          '"Assign to director cue"' in wardrobe)
    check("director missing references and assets fail without activation",
          "DirectorCueMissingAssets" in studio and "references an identity file that no longer exists" in studio)
    check("director deterministic validation is wired",
          "ValidateDirectorAuthoring(cases)" in validation and
          "dangling identity references fail closed" in validation and
          "visual+vocal identity applies through ApplyIdentityRecord" in validation)
    check("director cue rail deterministic layout validation is wired",
          "ValidateDirectorCueRailLayout(cases)" in validation and
          "collapsed default hides the deck" in validation and
          "reclaims rail height plus gap" in validation and
          "stranded focus" in validation)
    check("compact director cue rail geometry validation is wired",
          "Compact Studio action bar clips" in validation and
          "compact geometry: icon-only toggle" in validation)
    check("director cue rail preference round trip is validated",
          "cue-rail expansion state in both directions" in validation and
          "Collapsed director cue rail preference did not round trip" in validation)
    check("notice overlay validation expands the cue rail before overlap measurement",
          "directorCuesExpanded = true" in validation and
          "ValidateNoticeOverlay" in validation)

    # ---- manual camera comparison hotkey invariants ----
    studio_surface = read("src/StudioSurface.cs")
    shm_transport = read("src/ShmTransport.cs")
    engine_surface = read("src/Engine.cs")
    check("manual camera comparison has a global non-text hotkey",
          "Keys.Control | Keys.B" in shell and "ToggleTransformationBypass()" in shell)
    check("manual camera comparison is a revisioned privacy boundary",
          "engine.Apply(geometry, true, gpen, null, false, target)" in studio_surface and
          'command["camera_bypass"] = cameraBypass.Value' in engine_surface)
    check("manual camera provenance is explicit and freshness-bound",
          "ProvManualCamera = 0x800" in shm_transport and
          "ProvManualCameraRequired" in shm_transport)
    check("manual camera comparison is visible in session presentation",
          "SessionPhase.ManualCamera" in studio_surface and
          '"Camera only · comparison"' in studio_surface)
    check("manual camera comparison is discoverable in the command palette",
          '"Compare with unmodified camera"' in palette and "Ctrl+B" in palette)
    check("director live validation exercises the transition veil",
          "AssignIdentityToCue(recoveryIdentity, 0)" in validation and
          "ActivateDirectorCue(0)" in validation and
          "director cue recovery crossfaded" in validation)

    # ---- measured Transform FPS footer pacing invariants ----
    check("studio Transform footer uses measured pace semantics",
          "TransformPaceAnalyzer.Analyze(metricHistory, fps)" in studio_surface and
          "Color paceColor = transformStalled ? Ui.Error" in studio_surface and
          "TransformPaceColor(transformPace)" in studio_surface and
          "TransformPaceState.Steady" in studio_surface and
          "TransformPaceState.Uneven" in studio_surface and
          "TransformPaceState.Underperforming" in studio_surface)
    check("studio Transform footer deterministic validation is wired",
          "ValidateTransformPaceAuthoring(cases)" in validation and
          "negotiated 30 fps cap" in validation and
          "frame-pacing tail window" in validation)

    check("asynchronous voice endpoint notices cannot occlude foreign destinations",
          'text.StartsWith("Voice endpoints:", StringComparison.Ordinal)' in shell and
          "destination != DestVoice" in shell)

    voice_workspace = read("src/VoiceWorkspace.cs")
    tap_probe = voice_workspace.split("var status = await Task.Run(delegate", 1)[1].split("if (status.State", 1)[0] \
        if "var status = await Task.Run(delegate" in voice_workspace else ""
    timer_probe = voice_workspace.split("voiceTimer.Tick += delegate", 1)[1].split("voiceTimer.Start()", 1)[0] \
        if "voiceTimer.Tick += delegate" in voice_workspace else ""
    check("voice tap status polling serializes through the host lock",
          "lock (voiceHostLock)" in tap_probe and "return voxtrix.GetTapStatus()" in tap_probe and
          "Voice conversion stopped" in tap_probe)
    check("voice telemetry timer serializes through the host lock without blocking the UI",
          "Monitor.TryEnter(voiceHostLock)" in timer_probe and "voxtrix.RequestTelemetry()" in timer_probe and
          "Monitor.Exit(voiceHostLock)" in timer_probe)
    voice_studio = read("src/VoiceStudio.cs")
    addon_builder = read("packaging/build_voxtrix_addon.py")
    check("bundled starter voice is an explicit addon payload",
          'DEFAULT_VOICE_REL = Path("voices") / "deffy"' in addon_builder and
          "copy_default_voice" in addon_builder and '"default_voice"' in addon_builder)
    check("voice shell falls back to bundled starter only while unconfigured",
          "VoiceBundledModel" in voice_workspace and "VoiceApplyBundledDefault();" in voice_workspace and
          'Path.Combine("voices", "deffy", "deffy.pth")' in voice_workspace and
          "VoiceApplyBundledDefault();" in voice_studio and "bundled starter" in voice_studio)
    check("missing RMVPE warning exposes the elevated verified model helper",
          'VoiceRmvpeMissingProblem = "RMVPE pitch model missing."' in voice_workspace and
          '"GET-VOXTRIX-MODELS.cmd"' in voice_workspace and
          "VoiceLaunchModelHelper" in voice_workspace and
          'Verb = "runas"' in voice_workspace and
          '"model_helper", VoiceModelHelper' in voice_workspace and
          'action = helper ? "Get VOXTRIX models" : "Use acoustic mode"' in voice_studio and
          "verifies its bytes and SHA-256" in voice_studio)

    # ---- recent voice-model library ----
    check("dropdown primitive caps popup rows with a preserving default",
          "MaxPopupRows" in designsystem and "MaxPopupRows = 9;" in designsystem and
          "Math.Max(1, MaxPopupRows)" in designsystem)
    check("dropdown placeholder and per-row accessory plumbing exist",
          "PlaceholderText" in designsystem and "ItemHasAccessory" in designsystem and
          "ItemAccessoryInvoked" in designsystem and "ItemAccessoryBounds" in designsystem and
          "RowHasAccessory" in designsystem)
    check("dropdown accessory never commits and supports keyboard invocation",
          "Keys.F2" in designsystem and "Keys.Apps" in designsystem and
          "invokeAccessory" in designsystem)
    check("voice model picker shows five rows with placeholder and accessories",
          "MaxPopupRows = 5" in voice_studio and "PlaceholderText = VoiceBrowseItem" in voice_studio and
          "voiceModelBox.ItemHasAccessory" in voice_studio)
    check("voice model library is a bounded deduplicated MRU",
          "VoiceModelHistoryLimit = 12" in voice_workspace and
          "RememberVoiceModel" in voice_workspace and
          "VoicePathEqual(voiceModelHistory[i].ModelPath, path)" in voice_workspace)
    check("voice model history persists strictly inside the private preferences document",
          '"voice_model_history"' in preferences and "SerializeVoiceModelHistory" in preferences and
          "LoadVoiceModelHistory" in voice_workspace and
          "MaxCharactersInDocument = 65536" in preferences)
    check("voice model history seeds from the legacy singular preference",
          'values.TryGetValue("voice_model_history", out voiceText)' in preferences)
    check("voice model file rename migrates identity references atomically",
          "RenameVoiceModelFile" in voice_workspace and "VoiceIdentitiesUsingModel" in voice_workspace and
          "IdentityStore.PortableReference(root, target)" in voice_workspace and
          "WriteAtomicBytes(item.Path, originalBytes)" in voice_workspace and
          "bundled starter voice is application content" in voice_workspace)
    check("voice model gear menu offers safe nickname and guarded file rename",
          "Rename display nickname" in voice_studio and "Rename model file" in voice_studio and
          "Copy full path" in voice_studio and "Remove from history" in voice_studio)
    check("voice model library deterministic authoring validation is wired",
          "ValidateVoiceModelLibrary(cases)" in validation and
          "did not cap at five rows" in validation and
          "did not migrate the identity reference" in validation and
          "accessory committed a selection" in validation)
    # ---- FLUX//TEMPO performance intelligence invariants ----
    tempo = read("src/Tempo.cs")
    build = read("Build.ps1")
    check("tempo analyzer is compiled into the shell",
          "'Studio.cs'" in build and "'Tempo.cs'" in build and "'Validation.cs'" in build)
    check("tempo analyzer is pure and never mutates appearance state",
          "internal static class TempoAnalyzer" in tempo and
          "ParamChanged" not in tempo and "Profiles.Set" not in tempo and
          "IdentityStore.Save" not in tempo)
    check("tempo parses nested measured stage windows",
          "stage_window_ms" in tempo and "mouth_landmarks_warp" in tempo and
          "gpen_crop" in tempo and "cosmetrix_mean" in tempo)
    check("tempo preserves nested-span honesty",
          "Nested" in tempo and "overlap" in tempo and "not an exact additive total" in palette)
    check("tempo distinguishes camera-bound sessions from processor strain",
          "TempoHealth.CameraBound" in tempo and "inspect-capture" in tempo)
    check("performance workspace exposes measured cost atlas and advice",
          "TempoPanel" in palette and "PIPELINE COST ATLAS" in palette and
          "ApplyTempoAdvice" in palette and "UpdateTempoSurface" in palette)
    check("tempo parameter action uses the registry undo path",
          'ParamChanged(advice.ParameterKey, advice.ParameterValue)' in palette)
    check("tempo navigation actions focus exact refinement searches",
          'refinementSearch = advice.Search' in palette)
    check("performance advisor is discoverable in the command palette",
          '"Open performance advisor"' in palette and '"Performance"' in palette)
    check("tempo deterministic authoring validation is wired",
          "ValidateTempoAuthoring(cases)" in validation and
          "camera-bound windows do not blame refinement" in validation and
          "mutates nothing" in validation and
          "one reversible edit" in validation)
    check("visual audit uses a labelled populated tempo fixture",
          "populated TEMPO validation fixture" in palette and
          "production TEMPO consumes only live engine telemetry" in palette)
    check("manual comparison wording distinguishes privacy boundaries",
          "Ctrl+B is a deliberate privacy-boundary comparison" in palette and
          "manual camera comparison active" in palette)

    # ---- alpha3 in-process validation covers the new mechanisms ----
    for probe in ("SetRefinementMasterEnabled(false)", "ApplySubsystemPreset(\"neotrix\", \"conservative\")",
                  "DetectCosmetrixLook()", "WriteCosmetrixLookFile", "Alpha3Probe"):
        check("alpha3 validates " + probe.split("(")[0], probe in validation)
    check("alpha3 registry count current",
          "Registry.Params.Length != 164" in validation and "expected 164" in validation)

    # ---- camera picker backend tabs + first-run tips ----
    check("camera picker splits backends into ordered tabs",
          "ItemGroup" in designsystem and "GroupOrder" in designsystem and
          "GroupedItems" in designsystem)
    check("picker popup carries tip banner, footer actions and anchored open",
          "PopupTipText" in designsystem and "PopupTipShown" in designsystem and
          "FooterActions" in designsystem and "PickerAction" in designsystem and
          "OpenPopupAt" in designsystem)
    check("studio camera menu uses the tabbed picker drop-up",
          "OpenPopupAt" in studio and "CameraBackendOrder" in studio and
          "ConfigureCameraPicker" in studio and "ContextMenuStrip" not in
          studio.split("ShowCameraMenu")[1].split("private void ShowOutputMenu")[0])
    check("backend split wired into settings and onboarding pickers",
          "ConfigureCameraPicker" in read("src/Settings.cs") and
          "ConfigureCameraPicker" in read("src/Onboarding.cs"))
    check("tips preference persisted while hover help remains independent",
          "tips_enabled" in preferences and "tips_seen" in preferences and
          "ApplyTipsPreference" in preferences and "FirstRunTip" in preferences and
          "MarkTipSeen" in preferences and "hints.Active = true" in preferences and
          "Ui.SharedTooltip().Active = true" in preferences)
    check("tips toggle lives in the workspace settings section",
          '"Show tips"' in refinement and "ApplyTipsPreference" in refinement)
    check("slider reset guidance moved to first adjustment tip",
          "TipSliderReset" in portal and "ShowSliderResetTip" in preferences and
          "portal.ShowSliderResetTip(slider)" in read("src/DesignSystem.cs") and
          "Double-click the slider to reset" not in read("src/DesignSystem.cs"))
    check("camera backend tip id pinned",
          'TipCameraBackend = "camera_backend"' in read("src/Portal.cs"))

    dependencies = read("src/Dependencies.cs")
    first_run = read("engine/first_run_setup.py")
    check("voice output guidance action opens the real picker",
          '"Next: choose the converted-voice output."' in voice_studio and
          'voiceOutBox.OpenPopupAt(voiceOutBox, false)' in voice_studio and
          'handler = () => voiceOutBox.Focus();' not in voice_studio)
    check("first-run visual setup downloads only pinned official SimSwap artifacts",
          'neuralchen/SimSwap/releases/download/1.0/arcface_checkpoint.tar' in first_run and
          'neuralchen/SimSwap/releases/download/1.0/checkpoints.zip' in first_run and
          '24caf144e9aabd5acd1127b06f13ed3528240adb9e747d77a94ac3f33e672330' in first_run and
          '52ea5ce4902017b77a2bb811dd9a82f57dee3883e06c18a42d288437263c7a20' in first_run and
          'did not match the pinned upstream bytes; nothing was installed' in first_run and
          'os.replace' in first_run)
    check("first-run visual setup is packaged and exposed as the runtime action",
          'first_run_setup.py' in read("Build.ps1") and
          'LaunchFirstRunSetup' in dependencies and
          'Verb = "runas"' in dependencies and
          '"Set up models"' in studio and
          'case SessionPrimaryKind.Runtime: LaunchFirstRunSetup(); break;' in studio)
    check("first-run visual setup launch uses Windows-safe argument quoting",
          'Engine.Join("-u", script, "--root", setupRoot, "--status-json", statusPath)' in dependencies and
          'Arguments = FirstRunSetupArguments(script, root, statusPath)' in dependencies and
          'ValidateFirstRunSetupLaunch(cases)' in read("src/Validation.cs"))
    worker = read("engine/heartlink.py")
    check("public core degraded SimSwap mode is explicit",
          'VisualDegraded(root)' in dependencies and
          '"Start degraded"' in studio_surface and
          '"Transforming · degraded"' in studio_surface and
          '"restoration_degraded": degraded' in worker and
          '"restoration_provider": provider.get("id", "gpen-legacy") if not degraded else "none"' in worker and
          'option.gpen_type = gpen_type' in worker and
          'option.face_enhancer = None' in worker and
          'launch.extend(("--gpen_type", "gpen_256"))' in worker and
          '"gpen_residency": residency if restoration_available else "unavailable"' in worker)
    check("present but incomplete restoration provider remains fail-closed",
          'SessionPrimaryKind.Restoration' in studio_surface and
          'case SessionPrimaryKind.Restoration: Navigate("Advanced"); break;' in studio_surface and
          '!VisualDependenciesReady()' in studio_surface)
    check("model setup is in the first transformation guide",
          '"Models", "Camera"' in read("src/Onboarding.cs") and
          'BuildModels()' in read("src/Onboarding.cs") and
          'owner.LaunchFirstRunSetup' in read("src/Onboarding.cs"))
    check("first-run setup completion refreshes the session transport immediately",
          'RefreshContextChips();' in dependencies.split('BeginInvoke((Action)(() => {', 1)[1].split('}));', 1)[0] and
          'ApplySessionPrimary(sessionButton);' in studio_surface.split('private void RefreshSessionPresentation()', 1)[1].split('private void OnSessionStarted', 1)[0])

    failed = [name for name, ok in results if not ok]
    print("\n{} checks, {} failed".format(len(results), len(failed)))
    if failed:
        print("failed:", ", ".join(failed[:20]))
    return 2 if failed else 0


if __name__ == "__main__":
    sys.exit(main())
