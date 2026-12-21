using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Fluxform
{
    // SYMMETRIX host glue.  The pure coordinator in Symmetrix.cs owns draft
    // mutation and macro baselines; this partial Portal surface translates UI
    // gestures into those mutations and translates mutations back into the
    // existing appearance history/apply/preference funnels.  Nothing here ever
    // writes a second, parallel copy of appearance truth.
    internal sealed partial class Portal
    {
        private SymmetrixMutationCoordinator symmetrixCoordinator;
        private readonly Dictionary<PrecisionControl, SymmetrixDirectGestureSession> symmetrixPrecisionSessions =
            new Dictionary<PrecisionControl, SymmetrixDirectGestureSession>();
        private readonly Dictionary<SymmetrixMacroControl, SymmetrixGestureSession> symmetrixMacroSessions =
            new Dictionary<SymmetrixMacroControl, SymmetrixGestureSession>();
        private readonly Dictionary<AppearanceEdit, SymmetrixMutation> symmetrixHistoryEvidence =
            new Dictionary<AppearanceEdit, SymmetrixMutation>();
        private int symmetrixDraftGenerationCounter;
        private SymmetrixPinCatalog.LayoutState symmetrixPinLayout;
        private string symmetrixPinsPreference;
        private bool symmetrixPinsPreferencePresent;
        private bool symmetrixQuickExpanded = true;
        private bool symmetrixQuickCustomizeOpen;
        private bool symmetrixCompareExpanded;
        private Panel symmetrixQuickSection, symmetrixQuickBodyHost, symmetrixQuickPinsHost, symmetrixQuickPickerHost;
        private FluxButton symmetrixQuickToggle, symmetrixQuickCustomizeButton;
        private FluxPanel symmetrixQuickHeader;
        private int symmetrixQuickCount = -1;

        private void SetQuickCount(int count)
        {
            if (symmetrixQuickCount == count) return;
            symmetrixQuickCount = count;
            if (symmetrixQuickHeader == null || symmetrixQuickHeader.IsDisposed) return;
            symmetrixQuickHeader.AccessibleName = "Quick adjustments, " + count + " pinned";
            symmetrixQuickHeader.Invalidate();
        }
        private Panel symmetrixCompareSection, symmetrixCompareBodyHost;
        private FluxButton symmetrixCompareToggle;
        private MotionChannel symmetrixQuickHeightChannel, symmetrixCompareHeightChannel;
        private double symmetrixQuickBodyHeight = -1, symmetrixCompareBodyHeight = -1;
        private int symmetrixQuickBodyTarget, symmetrixCompareBodyTarget;
        private bool symmetrixQuickHeightAnimating, symmetrixCompareHeightAnimating;
        private SymmetrixComparePanel symmetrixComparePanel;
        private readonly Dictionary<string, PrecisionControl> symmetrixRegistryControls =
            new Dictionary<string, PrecisionControl>(StringComparer.Ordinal);
        private readonly Dictionary<string, Label> symmetrixRegistryNotes =
            new Dictionary<string, Label>(StringComparer.Ordinal);
        private readonly Dictionary<string, SymmetrixMacroControl> symmetrixMacroControls =
            new Dictionary<string, SymmetrixMacroControl>(StringComparer.Ordinal);
        private readonly Dictionary<Control, bool> symmetrixActiveDirectDrags = new Dictionary<Control, bool>();
        private int symmetrixInspectorRowWidth = 340;
        private bool symmetrixInternalEdit;

        private SymmetrixMutationCoordinator SymmetrixMutations()
        {
            if (symmetrixCoordinator == null)
                symmetrixCoordinator = new SymmetrixMutationCoordinator(() => geometry, next => geometry = next);
            return symmetrixCoordinator;
        }

        private string CurrentSymmetrixGeneration()
        {
            int avatar = engine == null ? 0 : engine.ExpectedAvatarGeneration;
            return "draft-" + symmetrixDraftGenerationCounter.ToString(CultureInfo.InvariantCulture) +
                "-avatar-" + avatar.ToString(CultureInfo.InvariantCulture);
        }

        private string NextSymmetrixGeneration()
        {
            symmetrixDraftGenerationCounter++;
            return CurrentSymmetrixGeneration();
        }

        private void RecordSymmetrixHistory(SymmetrixMutation mutation)
        {
            if (mutation == null || !mutation.Accepted || !mutation.RecordHistory || suppressAppearanceHistory) return;
            var edit = new AppearanceEdit {
                Key = AppearanceSnapshotKey,
                Before = Profiles.Clone(mutation.HistoryBeforeDraft ?? mutation.BeforeDraft),
                After = Profiles.Clone(mutation.AfterDraft),
                TimeUtcTicks = DateTime.UtcNow.Ticks
            };
            undoStack.Add(edit);
            if (undoStack.Count > AppearanceHistoryLimit) undoStack.RemoveAt(0);
            redoStack.Clear();
            symmetrixHistoryEvidence[edit] = mutation;
        }

        private void CompleteSymmetrixMutation(SymmetrixMutation mutation, bool rebuildPage)
        {
            if (mutation == null) return;
            if (!mutation.Accepted)
            {
                if (!string.IsNullOrEmpty(mutation.Refusal)) SetStatus(mutation.Refusal, true);
                return;
            }
            SyncGpenFromGeometry();
            if (mutation.RecordHistory) RecordSymmetrixHistory(mutation);
            if (mutation.RequiresApply) Changed();
            else Title();
            if (mutation.RequiresPreferencePersist) Remember();
            if (KeyStartsWithBlemish(mutation.ChangedIds)) UpdateBlemishControlState();
            RefreshSymmetrixQuickControls();
            if (rebuildPage && !IsDisposed) BeginInvoke(new Action(() => { if (!IsDisposed) Navigate(page); }));
        }

        private static bool KeyStartsWithBlemish(string[] ids)
        {
            if (ids == null) return false;
            foreach (var id in ids)
                if (id.StartsWith("complexion_blemish", StringComparison.Ordinal) || id == "cosmetrix_enabled") return true;
            return false;
        }

        private SymmetrixMutation SymmetrixDirectEdit(string key, object value)
        {
            var mutation = SymmetrixMutations().DirectEdit(key, value);
            CompleteSymmetrixMutation(mutation, false);
            return mutation;
        }

        private SymmetrixMutation SymmetrixReplaceDraft(Dictionary<string, object> replacement, bool recordHistory)
        {
            var mutation = SymmetrixMutations().ReplaceDraft(replacement, NextSymmetrixGeneration());
            if (!recordHistory) mutation.RecordHistory = false;
            CompleteSymmetrixMutation(mutation, false);
            return mutation;
        }

        private void RestoreSymmetrixHistoryState(AppearanceEdit edit, bool undo)
        {
            SymmetrixMutation mutation;
            if (edit == null || !symmetrixHistoryEvidence.TryGetValue(edit, out mutation) || mutation == null) return;
            var snapshot = undo ? mutation.BaselinesBefore : mutation.BaselinesAfter;
            string generation = undo ? mutation.GenerationBefore : mutation.GenerationAfter;
            if (snapshot != null) SymmetrixMutations().RestoreBaselines(snapshot, generation);
        }

        private void ClearSymmetrixHistoryState()
        {
            symmetrixHistoryEvidence.Clear();
        }

        private void NotifySymmetrixDirectParameterEdited(string key)
        {
            if (symmetrixInternalEdit || symmetrixCoordinator == null || string.IsNullOrEmpty(key)) return;
            var rebased = symmetrixCoordinator.NotifyDirectEdit(key);
            if (rebased != null && rebased.Length != 0)
            {
                foreach (var recipeId in rebased)
                {
                    SymmetrixMacroControl control;
                    if (symmetrixMacroControls.TryGetValue(recipeId, out control))
                        UpdateSymmetrixMacroEvidence(control, false);
                }
            }
        }

        private void ResetSymmetrixIdentityContext()
        {
            InvalidateSymmetrixCompare(SymmetrixCompareInvalidationReason.IdentityOrAvatarChange);
            if (symmetrixCoordinator != null)
                symmetrixCoordinator.Invalidate(NextSymmetrixGeneration());
            else
                NextSymmetrixGeneration();
            symmetrixHistoryEvidence.Clear();
            RefreshSymmetrixQuickControls();
        }

        private void InvalidateSymmetrixCompare(SymmetrixCompareInvalidationReason reason)
        {
            if (symmetrixCompareController == null) return;
            if (!symmetrixCompareController.HasReference && !symmetrixCompareController.Holding) return;
            symmetrixCompareController.Invalidate(reason);
            if (symmetrixOutputObserver != null) symmetrixOutputObserver.Clear();
            if (symmetrixComparePanel != null && !symmetrixComparePanel.IsDisposed)
                UpdateSymmetrixComparePanel(symmetrixComparePanel,
                    reason == SymmetrixCompareInvalidationReason.PrivacyInterlock ?
                        "Before reference released by privacy cut." :
                    reason == SymmetrixCompareInvalidationReason.IdentityOrAvatarChange ?
                        "Before reference released after identity change." :
                    reason == SymmetrixCompareInvalidationReason.PassthroughOrManualCamera ?
                        "Before reference released because raw comparison started." :
                    reason == SymmetrixCompareInvalidationReason.EngineSessionChange ?
                        "Before reference released after camera stop or restart." :
                        "Before reference released.");
        }

        private void ShutdownSymmetrix()
        {
            InvalidateSymmetrixCompare(SymmetrixCompareInvalidationReason.Disposed);
            if (symmetrixObservedOutput != null && symmetrixOutputObserver != null)
                symmetrixObservedOutput.RemoveProgramOutputSink(symmetrixOutputObserver);
            symmetrixObservedOutput = null;
            if (symmetrixCompareController != null)
            {
                symmetrixCompareController.Dispose();
                symmetrixCompareController = null;
            }
        }

        private void WireSymmetrixPrecisionControl(PrecisionControl control)
        {
            if (control == null) return;
            control.AdjustmentStarted += (s, e) => {
                symmetrixActiveDirectDrags[control] = true;
                var session = SymmetrixMutations().BeginDirectGesture(control.ParameterKey, CurrentSymmetrixGeneration());
                if (session != null) symmetrixPrecisionSessions[control] = session;
            };
            control.ValueCommitted += (key, number) => {
                SymmetrixDirectGestureSession session;
                object value = Registry.Get(key).Type == "int" ? (object)(int)Math.Round(number) : (object)Math.Round(number, Math.Max(0, Registry.Get(key).Precision));
                symmetrixInternalEdit = true;
                try
                {
                    if (symmetrixPrecisionSessions.TryGetValue(control, out session) && session.Active)
                    {
                        var preview = SymmetrixMutations().PreviewDirectGesture(session, value);
                        CompleteSymmetrixMutation(preview, false);
                    }
                    else SymmetrixDirectEdit(key, value);
                }
                finally { symmetrixInternalEdit = false; }
            };
            control.AdjustmentEnded += (s, e) => {
                symmetrixActiveDirectDrags.Remove(control);
                SymmetrixDirectGestureSession session;
                if (!symmetrixPrecisionSessions.TryGetValue(control, out session)) return;
                symmetrixPrecisionSessions.Remove(control);
                object value = Profiles.Get(geometry, control.ParameterKey);
                symmetrixInternalEdit = true;
                try
                {
                    var commit = SymmetrixMutations().CommitDirectGesture(session, value);
                    CompleteSymmetrixMutation(commit, false);
                }
                finally { symmetrixInternalEdit = false; }
            };
            control.Disposed += (s, e) => {
                symmetrixActiveDirectDrags.Remove(control);
                SymmetrixDirectGestureSession session;
                if (!symmetrixPrecisionSessions.TryGetValue(control, out session)) return;
                symmetrixPrecisionSessions.Remove(control);
                if (session.Active)
                {
                    symmetrixInternalEdit = true;
                    try
                    {
                        var cancel = SymmetrixMutations().CancelDirectGesture(session);
                        CompleteSymmetrixMutation(cancel, false);
                    }
                    finally { symmetrixInternalEdit = false; }
                }
            };
        }

        private void UpdateSymmetrixMacroEvidence(SymmetrixMacroControl control, bool preservePosition)
        {
            if (control == null || control.IsDisposed) return;
            var recipe = control.Recipe;
            var baseline = SymmetrixMutations().BaselineFor(recipe, CurrentSymmetrixGeneration(), null, null);
            bool replacementUnavailable = synthetic && engine != null &&
                recipe.Members.Any(member => { ParamDef def; return Registry.TryGet(member.Id, out def) && def.ReplaceOnly; });
            var availability = SymmetrixAvailabilityEvaluator.Evaluate(recipe, baseline, geometry, replacementUnavailable);
            var evaluation = SymmetrixEvaluator.Evaluate(recipe, baseline, preservePosition ? control.Position : baseline.Position);
            if (!preservePosition) control.SetPositionSilently(baseline.Position);
            control.SetEvidence(availability, evaluation);
        }

        private SymmetrixMacroControl BuildSymmetrixMacroControl(SymmetrixRecipeDefinition recipe)
        {
            int width = Math.Max(Ui.S(180), symmetrixInspectorRowWidth - Ui.S(12));
            var control = new SymmetrixMacroControl(recipe) {
                Width = width,
                BackColor = Ui.Obsidian,
                Margin = new Padding(0)
            };
            control.AdjustmentStarted += (s, e) => {
                var session = SymmetrixMutations().BeginMacroGesture(recipe, CurrentSymmetrixGeneration(), null, null);
                if (session != null) symmetrixMacroSessions[control] = session;
            };
            control.AdjustmentPreviewed += position => {
                SymmetrixGestureSession session;
                if (!symmetrixMacroSessions.TryGetValue(control, out session)) return;
                symmetrixInternalEdit = true;
                try
                {
                    var mutation = SymmetrixMutations().PreviewMacroGesture(session, position);
                    CompleteSymmetrixMutation(mutation, false);
                }
                finally { symmetrixInternalEdit = false; }
                UpdateSymmetrixMacroEvidence(control, true);
            };
            control.AdjustmentCommitted += position => {
                SymmetrixGestureSession session;
                if (!symmetrixMacroSessions.TryGetValue(control, out session)) return;
                symmetrixMacroSessions.Remove(control);
                symmetrixInternalEdit = true;
                try
                {
                    var mutation = SymmetrixMutations().CommitMacroGesture(session, position);
                    CompleteSymmetrixMutation(mutation, false);
                }
                finally { symmetrixInternalEdit = false; }
                if (!control.IsDisposed) UpdateSymmetrixMacroEvidence(control, false);
            };
            control.AdjustmentCancelled += (s, e) => {
                SymmetrixGestureSession session;
                if (!symmetrixMacroSessions.TryGetValue(control, out session)) return;
                symmetrixMacroSessions.Remove(control);
                symmetrixInternalEdit = true;
                try
                {
                    var mutation = SymmetrixMutations().CancelMacroGesture(session);
                    CompleteSymmetrixMutation(mutation, false);
                }
                finally { symmetrixInternalEdit = false; }
                if (!control.IsDisposed) UpdateSymmetrixMacroEvidence(control, false);
            };
            control.Disposed += (s, e) => {
                SymmetrixGestureSession session;
                if (!symmetrixMacroSessions.TryGetValue(control, out session)) return;
                symmetrixMacroSessions.Remove(control);
                if (session.Active)
                {
                    symmetrixInternalEdit = true;
                    try
                    {
                        var mutation = SymmetrixMutations().CancelMacroGesture(session);
                        CompleteSymmetrixMutation(mutation, false);
                    }
                    finally { symmetrixInternalEdit = false; }
                }
            };
            UpdateSymmetrixMacroEvidence(control, false);
            return control;
        }

        private sealed class SymmetrixPinChoice
        {
            public string PinId = "";
            public string Label = "";
            public string Group = "";
            public override string ToString() { return Label; }
        }

        private static readonly string[] SymmetrixSelectableMacroIds = {
            SymmetrixRecipes.MakeupLinearId,
            SymmetrixRecipes.SkinCoefficientV3Id,
            SymmetrixRecipes.ShapeWithLipsId
        };

        private static string SymmetrixPinControlLabel(ParamDef p)
        {
            if (p == null) return "";
            switch (p.Id)
            {
                case "gpen_strength": return "Face restoration · GPEN";
                case "look_uniformity": return "Skin Uniformity";
                case "hybratrix_face_harmony": return "Face Harmony";
                case "hybratrix_natural_detail": return "Natural Detail";
                case "hybratrix_brightness": return "Brightness · lighting";
                case "hybratrix_warmth": return "Warmth · lighting";
                default: return FunctionalLabel(p);
            }
        }

        private static string SymmetrixSubsystemLabel(ParamDef p)
        {
            if (p == null) return "Parameters";
            switch (p.Subsystem)
            {
                case "neotrix_complexion": return "Skin Finish";
                case "neotrix_geometry": return "Shape";
                case "cosmetrix": return "Makeup";
                case "hybratrix": return "Lighting";
                case "restoration": return "Restoration";
                case "liptrix": return "Lip shape";
                case "oculatrix": return "Eye shape";
                default:
                    return string.IsNullOrEmpty(p.Group) ? p.Subsystem : p.Group;
            }
        }

        private string SymmetrixPinDisplayName(string pinId)
        {
            string parameterId, recipeId;
            if (SymmetrixPinCatalog.TryParseRegistryPin(pinId, out parameterId))
            {
                ParamDef def;
                if (!Registry.TryGet(parameterId, out def)) return parameterId;
                string unit = string.IsNullOrEmpty(def.Unit) ? "" : " · " + def.Unit;
                return SymmetrixSubsystemLabel(def) + " · " + FunctionalLabel(def) + unit;
            }
            if (SymmetrixPinCatalog.TryParseMacroPin(pinId, out recipeId))
            {
                var recipe = SymmetrixRecipes.Get(recipeId);
                if (recipe == null) return recipeId;
                return recipe.Title + " · " + recipe.Unit + (recipe.Experimental ? " · experimental" : "");
            }
            return pinId;
        }

        private SymmetrixPinCatalog.LayoutState SymmetrixPins()
        {
            if (symmetrixPinLayout == null)
                symmetrixPinLayout = SymmetrixPinCatalog.LoadLayout(symmetrixPinsPreference, symmetrixPinsPreferencePresent);
            return symmetrixPinLayout;
        }

        private event Action pinLayoutChanged;
        private bool CommitSymmetrixPinLayout(IList<string> pins, out string error)
        {
            error = "";
            var state = SymmetrixPins();
            if (!state.ReplacePins(pins, out error))
            {
                SetStatus(error, true);
                return false;
            }
            symmetrixPinsPreference = state.Serialize();
            symmetrixPinsPreferencePresent = true;
            Remember();
            if (pinLayoutChanged != null) pinLayoutChanged();
            return true;
        }

        private void MoveSymmetrixPin(string pinId, int delta)
        {
            var pins = SymmetrixPins().Pins.ToList();
            int index = pins.IndexOf(pinId);
            int target = index + delta;
            if (index < 0 || target < 0 || target >= pins.Count) return;
            pins.RemoveAt(index);
            pins.Insert(target, pinId);
            string error;
            if (CommitSymmetrixPinLayout(pins, out error) && !IsDisposed) RebuildSymmetrixQuickPins();
        }

        private void RemoveSymmetrixPin(string pinId)
        {
            var pins = SymmetrixPins().Pins.ToList();
            if (!pins.Remove(pinId)) return;
            string error;
            if (CommitSymmetrixPinLayout(pins, out error) && !IsDisposed) RebuildSymmetrixQuickPins();
        }

        private void AddSymmetrixPin(string pinId, Control anchor)
        {
            var pins = SymmetrixPins().Pins.ToList();
            if (pins.Contains(pinId)) return;
            if (pins.Count >= SymmetrixPinCatalog.MaxPins)
            {
                OfferSymmetrixPinReplacement(pinId, anchor);
                return;
            }
            pins.Add(pinId);
            string error;
            if (CommitSymmetrixPinLayout(pins, out error) && !IsDisposed) RebuildSymmetrixQuickPins();
        }

        private ContextMenuStrip activeReplacement;
        private void OfferSymmetrixPinReplacement(string pinId, Control anchor)
        {
            if (activeReplacement != null) activeReplacement.Close();
            var menu = activeReplacement = new ContextMenuStrip();
            menu.Closed += delegate { if (activeReplacement == menu) activeReplacement = null; };
            var pins = SymmetrixPins().Pins.ToArray();
            for (int i = 0; i < pins.Length; i++)
            {
                int slot = i;
                string existing = pins[i];
                var item = new ToolStripMenuItem("Replace " + SymmetrixPinDisplayName(existing));
                item.Click += (s, e) => {
                    var replacement = SymmetrixPins().Pins.ToList();
                    if (slot >= replacement.Count) return;
                    replacement[slot] = pinId;
                    string error;
                    if (CommitSymmetrixPinLayout(replacement, out error) && !IsDisposed) RebuildSymmetrixQuickPins();
                };
                menu.Items.Add(item);
            }
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add(new ToolStripMenuItem("Cancel — keep the current pins"));
            Ui.StyleMenu(menu);
            menu.Closed += (s, e) => BeginInvoke(new Action(() => { if (!menu.IsDisposed) menu.Dispose(); }));
            if (anchor != null && !anchor.IsDisposed) menu.Show(anchor, new Point(0, anchor.Height));
            else menu.Show(Cursor.Position);
        }

        private static bool SymmetrixPinChoiceMatches(SymmetrixPinChoice choice, string needle)
        {
            if (string.IsNullOrWhiteSpace(needle)) return true;
            return choice.Label.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0 ||
                choice.Group.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0 ||
                choice.PinId.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private IEnumerable<SymmetrixPinChoice> SymmetrixPinChoices(string filter)
        {
            var existing = new HashSet<string>(SymmetrixPins().Pins, StringComparer.Ordinal);
            foreach (var id in SymmetrixSelectableMacroIds)
            {
                var recipe = SymmetrixRecipes.Get(id);
                string pin = SymmetrixPinCatalog.MacroPin(id);
                if (recipe == null || existing.Contains(pin)) continue;
                var choice = new SymmetrixPinChoice {
                    PinId = pin,
                    Label = recipe.Title + " · " + recipe.Unit + (recipe.Experimental ? " · experimental" : ""),
                    Group = "Macro adjustments"
                };
                if (SymmetrixPinChoiceMatches(choice, filter)) yield return choice;
            }
            foreach (var p in Registry.Params
                .OrderBy(x => SymmetrixSubsystemLabel(x), StringComparer.Ordinal)
                .ThenBy(x => x.Label, StringComparer.Ordinal))
            {
                string reason;
                string pin = SymmetrixPinCatalog.RegistryPin(p.Id);
                if (!SymmetrixPinCatalog.EligibleParameter(p, out reason) || existing.Contains(pin)) continue;
                string unit = string.IsNullOrEmpty(p.Unit) ? "" : " · " + p.Unit;
                var choice = new SymmetrixPinChoice {
                    PinId = pin,
                    Label = FunctionalLabel(p) + unit,
                    Group = SymmetrixSubsystemLabel(p)
                };
                if (SymmetrixPinChoiceMatches(choice, filter)) yield return choice;
            }
        }

        private Control BuildSymmetrixPinHeader(string pinId, int index, int count, int cardInnerWidth)
        {
            var header = new Panel {
                Width = cardInnerWidth,
                Height = Ui.S(22),
                BackColor = Ui.Obsidian,
                Margin = new Padding(0, 0, 0, Ui.S(2))
            };
            var label = new Label {
                Text = SymmetrixPinDisplayName(pinId),
                Font = Ui.MonoSmall,
                ForeColor = Ui.Muted,
                BackColor = Ui.Obsidian,
                AutoSize = false,
                AutoEllipsis = true,
                TextAlign = ContentAlignment.MiddleLeft,
                UseMnemonic = false
            };
            int button = Ui.S(20);
            Func<FluxIcon, string, EventHandler, FluxButton> make = (icon, name, handler) => {
                var b = new FluxButton {
                    Icon = icon,
                    IconOnly = true,
                    Kind = FluxButtonKind.Ghost,
                    Width = button,
                    Height = button,
                    BackColor = Ui.Obsidian,
                    AccessibleName = name + " " + SymmetrixPinDisplayName(pinId)
                };
                if (handler != null) b.Click += handler;
                return b;
            };
            var remove = make(FluxIcon.Close, "Remove", (s, e) => RemoveSymmetrixPin(pinId));
            var down = make(FluxIcon.ChevronDown, "Move down", (s, e) => MoveSymmetrixPin(pinId, 1));
            var up = make(FluxIcon.ChevronUp, "Move up", (s, e) => MoveSymmetrixPin(pinId, -1));
            down.Enabled = index < count - 1;
            up.Enabled = index > 0;
            Action layoutHeader = () => {
                int right = header.Width - Ui.S(2);
                remove.SetBounds(right - (button + Ui.S(2)), Ui.S(1), button, button);
                down.SetBounds(right - 2 * (button + Ui.S(2)), Ui.S(1), button, button);
                up.SetBounds(right - 3 * (button + Ui.S(2)), Ui.S(1), button, button);
                label.SetBounds(Ui.S(2), 0, Math.Max(Ui.S(60), up.Left - Ui.S(6)), header.Height);
            };
            header.Resize += (s, e) => layoutHeader();
            layoutHeader();
            header.Controls.Add(label);
            header.Controls.Add(up);
            header.Controls.Add(down);
            header.Controls.Add(remove);
            return header;
        }

        private bool SymmetrixDirectPinLive(ParamDef p, out string reason)
        {
            reason = "";
            if (p == null) return false;
            if (!Live(p))
            {
                reason = p.Label + " is temporarily unavailable while the synthetic demo source is active. The pinned value is retained and will apply to a live replacement.";
                return false;
            }
            bool on = Profiles.GetBool(geometry, "neotrix_enabled") && Profiles.GetBool(geometry, "refinement_enabled");
            if ((p.Subsystem == "neotrix_geometry" || p.Subsystem == "neotrix_complexion") && !on)
            {
                reason = "Face shape and refinement are off. " + p.Label + " is retained and resumes when refinement is enabled.";
                return false;
            }
            if (p.Subsystem == "cosmetrix" && !Profiles.GetBool(geometry, "cosmetrix_enabled"))
            {
                reason = "Makeup is off. " + p.Label + " is retained and resumes when makeup is enabled.";
                return false;
            }
            if (p.Subsystem == "hybratrix" && !Profiles.GetBool(geometry, "hybratrix_lighting_enabled"))
            {
                reason = "lighting is off. " + p.Label + " is retained and resumes when lighting is enabled.";
                return false;
            }
            if (p.Subsystem == "restoration" && !Profiles.GetBool(geometry, "gpen_enabled"))
            {
                reason = "Restoration is off. " + p.Label + " is retained and resumes when restoration is enabled.";
                return false;
            }
            if (p.Subsystem == "liptrix" && !Profiles.GetBool(geometry, "liptrix_enabled"))
            {
                reason = "Lip shape is off. " + p.Label + " is retained and resumes when lip shaping is enabled.";
                return false;
            }
            if (p.Subsystem == "oculatrix" && p.Id != "eye_fx_strength" && !Profiles.GetBool(geometry, "oculatrix_enabled"))
            {
                reason = "Eye refinement is off. " + p.Label + " is retained and resumes when eye refinement is enabled.";
                return false;
            }
            bool refinementOn = Profiles.GetBool(geometry, "neotrix_enabled") && Profiles.GetBool(geometry, "refinement_enabled");
            if ((p.Subsystem == "liptrix" || p.Subsystem == "oculatrix" || p.Subsystem == "philtrix" ||
                 p.Subsystem == "dermatrix" || p.Subsystem == "crease" || p.Subsystem == "midline") &&
                p.Id != "eye_fx_strength" && !refinementOn)
            {
                reason = "Face shape and refinement are off. " + p.Label + " is retained and resumes when refinement is enabled.";
                return false;
            }

            string featureGate = null, featureName = null;
            if (p.Id.StartsWith("complexion_foundation_", StringComparison.Ordinal)) { featureGate = "complexion_foundation_enabled"; featureName = "Foundation"; }
            else if (p.Id.StartsWith("complexion_concealer_", StringComparison.Ordinal)) { featureGate = "complexion_concealer_enabled"; featureName = "Concealer"; }
            else if (p.Id.StartsWith("complexion_contour_", StringComparison.Ordinal)) { featureGate = "complexion_contour_enabled"; featureName = "Contour"; }
            else if (p.Id.StartsWith("complexion_highlight_", StringComparison.Ordinal)) { featureGate = "complexion_highlight_enabled"; featureName = "Highlight"; }
            else if (p.Id.StartsWith("complexion_blush_", StringComparison.Ordinal)) { featureGate = "complexion_blush_enabled"; featureName = "Blush"; }
            else if (p.Id.StartsWith("lip_color_", StringComparison.Ordinal)) { featureGate = "lip_color_enabled"; featureName = "Lip color"; }
            else if (p.Id.StartsWith("lip_gradient_", StringComparison.Ordinal)) { featureGate = "lip_gradient_enabled"; featureName = "Gradient lips"; }
            else if (p.Id.StartsWith("eyeshadow_", StringComparison.Ordinal)) { featureGate = "eyeshadow_enabled"; featureName = "Eyeshadow"; }
            else if (p.Id.StartsWith("eyebrow_", StringComparison.Ordinal)) { featureGate = "eyebrow_enabled"; featureName = "Eyebrows"; }
            else if (p.Id.StartsWith("creative_freckles_", StringComparison.Ordinal)) { featureGate = "creative_freckles_enabled"; featureName = "Freckles"; }
            else if (p.Id.StartsWith("facial_hair_stubble_", StringComparison.Ordinal)) { featureGate = "facial_hair_stubble_enabled"; featureName = "Facial hair"; }
            else if (p.Id.StartsWith("complexion_blemish_", StringComparison.Ordinal)) { featureGate = "complexion_blemish_enabled"; featureName = "Blemish refinement"; }
            else if (p.Id == "crease_smooth") { featureGate = "crease_enabled"; featureName = "Crease refinement"; }
            else if (p.Id == "midline_align") { featureGate = "midline_enabled"; featureName = "Midline alignment"; }
            else if (p.Id.StartsWith("philtrum_", StringComparison.Ordinal)) { featureGate = "philtrix_enabled"; featureName = "Philtrum refinement"; }
            if (featureGate != null && !Profiles.GetBool(geometry, featureGate))
            {
                reason = featureName + " is off. " + p.Label + " is retained and resumes when the feature is enabled.";
                return false;
            }
            if (p.Id == "color_match_strength" && string.Equals(Convert.ToString(Profiles.Get(geometry, "color_match_mode"), CultureInfo.InvariantCulture), "off", StringComparison.OrdinalIgnoreCase))
            {
                reason = "Color matching is off. Choose a color-match mode before its strength can affect the image; the value is retained.";
                return false;
            }
            return true;
        }

        private sealed class BufferedPinFlow : FlowLayoutPanel
        {
            public BufferedPinFlow()
            {
                SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.ResizeRedraw, true);
            }
        }

        private Control BuildSymmetrixRegistryPin(string parameterId, int innerWidth)
        {
            ParamDef p = Registry.Get(parameterId);
            double neutral = Convert.ToDouble(p.Neutral, CultureInfo.InvariantCulture);
            double value = p.Type == "int" ? Profiles.GetInt(geometry, p.Id) : Profiles.GetDouble(geometry, p.Id);
            var precision = new PrecisionControl(p.Id, SymmetrixPinControlLabel(p), p.Min, p.Max, value, neutral,
                p.Type == "int" ? 0 : Math.Max(1, p.Precision), p.Description, p.EntryMin, p.EntryMax) {
                Width = innerWidth,
                Margin = new Padding(0)
            };
            string unavailable;
            bool live = SymmetrixDirectPinLive(p, out unavailable);
            precision.SetControlEnabled(live);
            WireSymmetrixPrecisionControl(precision);
            symmetrixRegistryControls[parameterId] = precision;
            var wrapper = new BufferedPinFlow {
                Width = innerWidth,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Margin = new Padding(0),
                Padding = new Padding(0),
                BackColor = Ui.Obsidian
            };
            var note = new Label {
                Text = live ? "" : unavailable,
                Font = Ui.Small,
                ForeColor = Ui.Warning,
                BackColor = Ui.Obsidian,
                AutoSize = false,
                Width = innerWidth,
                Height = live ? 0 : WrappedTextHeight(unavailable, Ui.Small, innerWidth, Ui.S(14)) + Ui.S(2),
                Visible = !live,
                UseMnemonic = false,
                Margin = new Padding(0, live ? 0 : Ui.S(2), 0, 0)
            };
            if (!live) hints.SetToolTip(note, unavailable);
            symmetrixRegistryNotes[parameterId] = note;
            wrapper.Controls.Add(precision);
            wrapper.Controls.Add(note);
            return wrapper;
        }

        private Panel CreateSymmetrixCardPanel(int width, Color backdropTone)
        {
            var card = new BufferedPinFlow {
                Width = width,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Margin = new Padding(0, 0, 0, Ui.S(8)),
                Padding = new Padding(Ui.S(6), Ui.S(8), Ui.S(6), Ui.S(9)),
                BackColor = Ui.Obsidian
            };
            card.Paint += (s, e) => {
                var g = e.Graphics;
                if (!PrismPanel.PaintAncestorBackdrop(g, card))
                    using (var bg = new SolidBrush(backdropTone))
                        g.FillRectangle(bg, card.ClientRectangle);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                var rect = new Rectangle(0, 0, Math.Max(1, card.Width - 1), Math.Max(1, card.Height - 1));
                using (var path = Materials.MachinedEdge(rect, Ui.S(7)))
                {
                    Ui.FillPath(g, path, Ui.Obsidian);
                    if (Prism.HighContrast) Ui.StrokePath(g, path, SystemColors.WindowText, 1f);
                    else
                        using (var rim = new System.Drawing.Drawing2D.LinearGradientBrush(rect,
                            Color.FromArgb(75, 56, 98), Color.FromArgb(39, 45, 64), 24f))
                        using (var pen = new Pen(rim, 1f)) g.DrawPath(pen, path);
                }
            };
            return card;
        }

        private Control BuildSymmetrixPinnedControl(string pinId, int index, int count, Color backdropTone)
        {
            int width = Math.Max(Ui.S(190), symmetrixInspectorRowWidth);
            int innerWidth = Math.Max(Ui.S(160), width - Ui.S(12));
            var card = CreateSymmetrixCardPanel(width, backdropTone);
            if (symmetrixQuickCustomizeOpen)
                card.Controls.Add(BuildSymmetrixPinHeader(pinId, index, count, innerWidth));
            string parameterId, recipeId;
            Control body;
            if (SymmetrixPinCatalog.TryParseRegistryPin(pinId, out parameterId))
                body = BuildSymmetrixRegistryPin(parameterId, innerWidth);
            else if (SymmetrixPinCatalog.TryParseMacroPin(pinId, out recipeId))
            {
                var macro = BuildSymmetrixMacroControl(SymmetrixRecipes.Get(recipeId));
                macro.Width = innerWidth;
                symmetrixMacroControls[recipeId] = macro;
                body = macro;
            }
            else
                body = new Label { Text = "Unknown quick adjustment.", ForeColor = Ui.Warning, BackColor = Ui.Obsidian, AutoSize = true };
            card.Controls.Add(body);
            return card;
        }

        private Control BuildSymmetrixPinPicker(Color backdropTone)
        {
            int width = Math.Max(Ui.S(190), symmetrixInspectorRowWidth);
            var wrapper = new FlowLayoutPanel {
                Width = width,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                Margin = new Padding(0, Ui.S(2), 0, Ui.S(4)),
                Padding = new Padding(0),
                BackColor = backdropTone
            };
            var search = new FluxTextBox {
                Width = width,
                BorderStyle = BorderStyle.None,
                BackColor = Ui.Carbon,
                ForeColor = Ui.Spectral,
                Font = Ui.Body,
                CueBanner = "Search quick adjustments",
                AccessibleName = "Search pinnable quick adjustments",
                Margin = new Padding(0, 0, 0, Ui.S(4))
            };
            var picker = new FluxDropdown {
                Width = width,
                PlaceholderText = SymmetrixPins().Pins.Length >= SymmetrixPinCatalog.MaxPins ?
                    "Choose a pin to replace…" : "Add quick adjustment…",
                MaxPopupRows = 9,
                Margin = new Padding(0, 0, 0, Ui.S(4))
            };
            picker.ItemGroup = item => ((SymmetrixPinChoice)item).Group;
            picker.GroupTitle = group => group;
            Action repopulate = () => {
                picker.Items.Clear();
                foreach (var choice in SymmetrixPinChoices(search.Text)) picker.Items.Add(choice);
                picker.Enabled = picker.Items.Count != 0;
            };
            search.TextChanged += (s, e) => repopulate();
            search.KeyDown += (s, e) => {
                if (e.KeyCode == Keys.Escape && search.Text.Length != 0)
                {
                    search.Text = "";
                    e.SuppressKeyPress = true;
                }
            };
            repopulate();
            picker.SelectionChangeCommitted += (s, e) => {
                var choice = picker.SelectedItem as SymmetrixPinChoice;
                if (choice == null) return;
                picker.SelectedItem = null;
                AddSymmetrixPin(choice.PinId, picker);
            };
            var restore = new FluxButton {
                Text = "Restore defaults",
                Icon = FluxIcon.Reset,
                Kind = FluxButtonKind.Ghost,
                BackColor = backdropTone,
                Width = width,
                Height = Ui.S(26),
                AccessibleName = "Restore the default four quick adjustments",
                Margin = new Padding(0)
            };
            restore.Click += (s, e) => {
                string error;
                if (CommitSymmetrixPinLayout(SymmetrixPinCatalog.DefaultLayout(), out error) && !IsDisposed)
                    RebuildSymmetrixQuickPins();
            };
            wrapper.Controls.Add(new FluxInputWell(search) { Width = width, Margin = search.Margin });
            wrapper.Controls.Add(picker);
            wrapper.Controls.Add(restore);
            return wrapper;
        }

        private int SymmetrixQuickTargetBodyHeight()
        {
            if (!symmetrixQuickExpanded || symmetrixQuickPinsHost == null || symmetrixQuickPinsHost.IsDisposed) return 0;
            int height = symmetrixQuickPinsHost.PreferredSize.Height;
            if (symmetrixQuickCustomizeOpen && symmetrixQuickPickerHost != null && !symmetrixQuickPickerHost.IsDisposed)
                height += symmetrixQuickPickerHost.Height;
            return Math.Max(0, height);
        }

        private int SymmetrixCompareTargetBodyHeight()
        {
            if (!symmetrixCompareExpanded || symmetrixComparePanel == null || symmetrixComparePanel.IsDisposed) return 0;
            return Ui.S(224) + Ui.S(4);
        }

        private static int SymmetrixHeightPixels(double height)
        {
            return Math.Max(0, (int)Math.Round(height));
        }

        private void ApplySymmetrixQuickDisplayedHeight()
        {
            if (symmetrixQuickBodyHost == null || symmetrixQuickBodyHost.IsDisposed) return;
            int height = SymmetrixHeightPixels(symmetrixQuickBodyHeight);
            if (symmetrixQuickBodyHost.Height != height) symmetrixQuickBodyHost.Height = height;
        }

        private void ApplySymmetrixCompareDisplayedHeight()
        {
            if (symmetrixCompareBodyHost == null || symmetrixCompareBodyHost.IsDisposed) return;
            int height = SymmetrixHeightPixels(symmetrixCompareBodyHeight);
            if (symmetrixCompareBodyHost.Height != height) symmetrixCompareBodyHost.Height = height;
        }

        private void SymmetrixQuickHeightChanged()
        {
            if (symmetrixQuickHeightChannel == null) return;
            symmetrixQuickBodyHeight = symmetrixQuickHeightChannel.Value;
            ApplySymmetrixQuickDisplayedHeight();
            LayoutLookPanelContent();
        }

        private void SymmetrixCompareHeightChanged()
        {
            if (symmetrixCompareHeightChannel == null) return;
            symmetrixCompareBodyHeight = symmetrixCompareHeightChannel.Value;
            ApplySymmetrixCompareDisplayedHeight();
            LayoutLookPanelContent();
        }

        private void SymmetrixQuickHeightCompleted()
        {
            symmetrixQuickHeightAnimating = false;
            symmetrixQuickBodyHeight = symmetrixQuickBodyTarget;
            if (!symmetrixQuickCustomizeOpen) ClearSymmetrixQuickPicker();
            ApplySymmetrixQuickDisplayedHeight();
            ApplySymmetrixSectionVisibility();
            LayoutLookPanelContent();
        }

        private void SymmetrixCompareHeightCompleted()
        {
            symmetrixCompareHeightAnimating = false;
            symmetrixCompareBodyHeight = symmetrixCompareBodyTarget;
            ApplySymmetrixCompareDisplayedHeight();
            ApplySymmetrixSectionVisibility();
            LayoutLookPanelContent();
        }

        private void EnsureSymmetrixQuickHeightChannel()
        {
            if (symmetrixQuickHeightChannel != null || symmetrixQuickSection == null) return;
            symmetrixQuickHeightChannel = new MotionChannel(symmetrixQuickSection);
            symmetrixQuickHeightChannel.ValueChanged += SymmetrixQuickHeightChanged;
            symmetrixQuickHeightChannel.Completed += SymmetrixQuickHeightCompleted;
        }

        private void EnsureSymmetrixCompareHeightChannel()
        {
            if (symmetrixCompareHeightChannel != null || symmetrixCompareSection == null) return;
            symmetrixCompareHeightChannel = new MotionChannel(symmetrixCompareSection);
            symmetrixCompareHeightChannel.ValueChanged += SymmetrixCompareHeightChanged;
            symmetrixCompareHeightChannel.Completed += SymmetrixCompareHeightCompleted;
        }

        private void StartSymmetrixQuickHeightTransition(double fromHeight)
        {
            if (symmetrixQuickSection == null || symmetrixQuickSection.IsDisposed ||
                symmetrixQuickBodyHost == null || symmetrixQuickBodyHost.IsDisposed) return;
            EnsureSymmetrixQuickHeightChannel();
            symmetrixQuickHeightAnimating = true;
            ApplySymmetrixSectionVisibility();
            int target = SymmetrixQuickTargetBodyHeight();
            symmetrixQuickBodyTarget = target;
            if (fromHeight < 0) fromHeight = target;
            if (!Motion.InteractionEnabled || Math.Abs(fromHeight - target) < .5)
            {
                symmetrixQuickHeightAnimating = false;
                symmetrixQuickBodyHeight = target;
                if (!symmetrixQuickCustomizeOpen) ClearSymmetrixQuickPicker();
                ApplySymmetrixQuickDisplayedHeight();
                ApplySymmetrixSectionVisibility();
                symmetrixQuickHeightChannel.Snap(target);
                LayoutLookPanelContent();
                return;
            }
            symmetrixQuickBodyHeight = fromHeight;
            symmetrixQuickHeightChannel.Snap(fromHeight);
            symmetrixQuickHeightChannel.To(target, Motion.ExpandMs, true);
            LayoutLookPanelContent();
        }

        private void StartSymmetrixCompareHeightTransition(double fromHeight)
        {
            if (symmetrixCompareSection == null || symmetrixCompareSection.IsDisposed ||
                symmetrixCompareBodyHost == null || symmetrixCompareBodyHost.IsDisposed) return;
            EnsureSymmetrixCompareHeightChannel();
            symmetrixCompareHeightAnimating = true;
            ApplySymmetrixSectionVisibility();
            int target = SymmetrixCompareTargetBodyHeight();
            symmetrixCompareBodyTarget = target;
            if (fromHeight < 0) fromHeight = target;
            if (!Motion.InteractionEnabled || Math.Abs(fromHeight - target) < .5)
            {
                symmetrixCompareHeightAnimating = false;
                symmetrixCompareBodyHeight = target;
                ApplySymmetrixCompareDisplayedHeight();
                ApplySymmetrixSectionVisibility();
                symmetrixCompareHeightChannel.Snap(target);
                LayoutLookPanelContent();
                return;
            }
            symmetrixCompareBodyHeight = fromHeight;
            symmetrixCompareHeightChannel.Snap(fromHeight);
            symmetrixCompareHeightChannel.To(target, Motion.ExpandMs, true);
            LayoutLookPanelContent();
        }

        private void SyncSymmetrixQuickHeightForLayout()
        {
            int target = SymmetrixQuickTargetBodyHeight();
            if (symmetrixQuickBodyHeight < 0)
            {
                symmetrixQuickBodyHeight = target;
                symmetrixQuickBodyTarget = target;
            }
            else if (!symmetrixQuickHeightAnimating)
            {
                symmetrixQuickBodyHeight = target;
                symmetrixQuickBodyTarget = target;
            }
            else if (target != symmetrixQuickBodyTarget)
            {
                symmetrixQuickBodyTarget = target;
                if (symmetrixQuickHeightChannel != null)
                    symmetrixQuickHeightChannel.To(target, Motion.ExpandMs, true);
            }
            ApplySymmetrixQuickDisplayedHeight();
        }

        private void SyncSymmetrixCompareHeightForLayout()
        {
            int target = SymmetrixCompareTargetBodyHeight();
            if (symmetrixCompareBodyHeight < 0)
            {
                symmetrixCompareBodyHeight = target;
                symmetrixCompareBodyTarget = target;
            }
            else if (!symmetrixCompareHeightAnimating)
            {
                symmetrixCompareBodyHeight = target;
                symmetrixCompareBodyTarget = target;
            }
            else if (target != symmetrixCompareBodyTarget)
            {
                symmetrixCompareBodyTarget = target;
                if (symmetrixCompareHeightChannel != null)
                    symmetrixCompareHeightChannel.To(target, Motion.ExpandMs, true);
            }
            ApplySymmetrixCompareDisplayedHeight();
        }

        private Panel BuildSymmetrixQuickSection(Color backdropTone)
        {
            var section = new FluxPanel {
                Width = Math.Max(Ui.S(190), symmetrixInspectorRowWidth),
                BackColor = backdropTone,
                Margin = new Padding(Ui.S(16), Ui.S(2), 0, Ui.S(6))
            };
            section.Paint += (s, e) => {
                if (!PrismPanel.PaintAncestorBackdrop(e.Graphics, section))
                    using (var fill = new SolidBrush(backdropTone)) e.Graphics.FillRectangle(fill, section.ClientRectangle);
            };
            // Compose the title, count and material in one buffered pass. Separate
            // child labels could expose their erase pass while scrolling.
            var header = symmetrixQuickHeader = new FluxPanel {
                Height = Ui.S(26), BackColor = backdropTone, Dock = DockStyle.Top
            };
            symmetrixQuickCount = -1;
            const string title = "Quick adjustments";
            Rectangle titleBox = Rectangle.Empty, pill = Rectangle.Empty;
            header.Paint += (s, e) => {
                var g = e.Graphics;
                if (!PrismPanel.PaintAncestorBackdrop(g, header))
                    using (var fill = new SolidBrush(backdropTone)) g.FillRectangle(fill, header.ClientRectangle);
                if (pill.Width <= 0 || pill.Height <= 0) return;
                var flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter;
                TextRenderer.DrawText(g, title, Ui.SmallStrong, titleBox, Ui.Muted, flags | TextFormatFlags.EndEllipsis);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var path = Ui.Rounded(pill, pill.Height / 2))
                    Ui.FillPath(g, path, Color.FromArgb(34, Ui.GoldDim));
                TextRenderer.DrawText(g, symmetrixQuickCount.ToString(CultureInfo.InvariantCulture), Ui.MonoSmall,
                    pill, Ui.GoldDim, flags | TextFormatFlags.HorizontalCenter);
            };
            symmetrixQuickCustomizeButton = new FluxButton {
                Text = symmetrixQuickCustomizeOpen ? "Done" : "Pins",
                Kind = FluxButtonKind.Ghost, InheritBackdrop = true,
                BackColor = backdropTone,
                Font = Ui.Small,
                MarqueeEnabled = false,
                Width = Ui.S(48),
                Height = Ui.S(22),
                AccessibleName = "Add, remove or reorder Studio quick adjustments"
            };
            symmetrixQuickCustomizeButton.Click += (s, e) => {
                double fromHeight = symmetrixQuickBodyHeight;
                symmetrixQuickCustomizeOpen = !symmetrixQuickCustomizeOpen;
                symmetrixQuickCustomizeButton.Text = symmetrixQuickCustomizeOpen ? "Done" : "Pins";
                if (symmetrixQuickCustomizeOpen && !symmetrixQuickExpanded)
                {
                    symmetrixQuickExpanded = true;
                    Remember();
                }
                RebuildSymmetrixQuickPins(false, !symmetrixQuickCustomizeOpen);
                StartSymmetrixQuickHeightTransition(fromHeight);
            };
            symmetrixQuickToggle = new FluxButton {
                Icon = symmetrixQuickExpanded ? FluxIcon.ChevronDown : FluxIcon.ChevronRight,
                IconOnly = true,
                Kind = FluxButtonKind.Ghost, InheritBackdrop = true,
                BackColor = backdropTone,
                Width = Ui.S(22),
                Height = Ui.S(22),
                AccessibleName = "Show or hide Studio quick adjustments"
            };
            symmetrixQuickToggle.Click += (s, e) => {
                double fromHeight = symmetrixQuickBodyHeight;
                symmetrixQuickExpanded = !symmetrixQuickExpanded;
                symmetrixQuickToggle.Icon = symmetrixQuickExpanded ? FluxIcon.ChevronDown : FluxIcon.ChevronRight;
                Remember();
                StartSymmetrixQuickHeightTransition(fromHeight);
            };
            header.Resize += (s, e) => {
                symmetrixQuickToggle.SetBounds(0, Ui.S(2), Ui.S(22), Ui.S(22));
                int pinsW = Math.Max(Ui.S(48), new[] { "Pins", "Done" }.Max(caption =>
                    TextRenderer.MeasureText(caption, symmetrixQuickCustomizeButton.Font,
                        new Size(int.MaxValue, header.Height), TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width) + Math.Max(12, Ui.S(14)));
                symmetrixQuickCustomizeButton.SetBounds(Math.Max(0, header.Width - pinsW), Ui.S(2), pinsW, Ui.S(22));
                int countW = Ui.S(22);
                int measuredTitle = TextRenderer.MeasureText(title, Ui.SmallStrong,
                    new Size(int.MaxValue, header.Height), TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine).Width;
                int maxTitleW = Math.Max(1, symmetrixQuickCustomizeButton.Left - symmetrixQuickToggle.Right - countW - Ui.S(12));
                int titleW = Math.Min(maxTitleW, measuredTitle + Ui.S(2));
                titleBox = new Rectangle(symmetrixQuickToggle.Right + Ui.S(2), 0, titleW, header.Height);
                pill = new Rectangle(titleBox.Right + Ui.S(4), Ui.S(4), countW - 1, header.Height - Ui.S(8));
            };
            header.Controls.Add(symmetrixQuickToggle);
            header.Controls.Add(symmetrixQuickCustomizeButton);
            hints.SetToolTip(symmetrixQuickCustomizeButton, "Arrange up to 6 controls. Skin Finish, Makeup Strength and Shape Strength are experimental.");

            symmetrixQuickPinsHost = new BufferedPinFlow {
                FlowDirection = FlowDirection.TopDown,
                WrapContents = false,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Margin = new Padding(0),
                Padding = new Padding(0, Ui.S(2), 0, 0),
                BackColor = backdropTone,
                Dock = DockStyle.Top
            };
            symmetrixQuickPinsHost.Paint += (s, e) => {
                if (!PrismPanel.PaintAncestorBackdrop(e.Graphics, symmetrixQuickPinsHost))
                    using (var fill = new SolidBrush(backdropTone)) e.Graphics.FillRectangle(fill, symmetrixQuickPinsHost.ClientRectangle);
            };
            symmetrixQuickPickerHost = new FluxPanel {
                BackColor = backdropTone,
                Dock = DockStyle.Top
            };
            symmetrixQuickPickerHost.Paint += (s, e) => {
                if (!PrismPanel.PaintAncestorBackdrop(e.Graphics, symmetrixQuickPickerHost))
                    using (var fill = new SolidBrush(backdropTone)) e.Graphics.FillRectangle(fill, symmetrixQuickPickerHost.ClientRectangle);
            };
            symmetrixQuickBodyHost = new FluxPanel {
                BackColor = backdropTone,
                Dock = DockStyle.Top,
                Height = 0
            };
            symmetrixQuickBodyHost.Paint += (s, e) => {
                if (!PrismPanel.PaintAncestorBackdrop(e.Graphics, symmetrixQuickBodyHost))
                    using (var fill = new SolidBrush(backdropTone)) e.Graphics.FillRectangle(fill, symmetrixQuickBodyHost.ClientRectangle);
            };
            symmetrixQuickBodyHost.Controls.Add(symmetrixQuickPickerHost);
            symmetrixQuickBodyHost.Controls.Add(symmetrixQuickPinsHost);
            section.Controls.Add(symmetrixQuickBodyHost);
            section.Controls.Add(header);
            symmetrixQuickSection = section;
            RebuildSymmetrixQuickPins(false);
            return section;
        }

        private Panel BuildSymmetrixCompareSection(Color backdropTone)
        {
            var section = new Panel {
                Width = Math.Max(Ui.S(190), symmetrixInspectorRowWidth),
                BackColor = backdropTone,
                Margin = new Padding(Ui.S(16), Ui.S(2), 0, Ui.S(8))
            };
            section.Paint += (s, e) => {
                if (!PrismPanel.PaintAncestorBackdrop(e.Graphics, section))
                    using (var fill = new SolidBrush(backdropTone)) e.Graphics.FillRectangle(fill, section.ClientRectangle);
            };
            var header = new Panel {
                Height = Ui.S(26),
                BackColor = backdropTone,
                Dock = DockStyle.Top
            };
            header.Paint += (s, e) => {
                if (!PrismPanel.PaintAncestorBackdrop(e.Graphics, header))
                    using (var fill = new SolidBrush(backdropTone)) e.Graphics.FillRectangle(fill, header.ClientRectangle);
            };
            symmetrixCompareToggle = new FluxButton {
                Icon = symmetrixCompareExpanded ? FluxIcon.ChevronDown : FluxIcon.ChevronRight,
                IconOnly = true,
                Kind = FluxButtonKind.Ghost,
                BackColor = backdropTone,
                Width = Ui.S(22),
                Height = Ui.S(22),
                AccessibleName = "Show or hide local before and after comparison"
            };
            var heading = new FluxLabel {
                Text = "Before / After",
                Font = Ui.SmallStrong,
                ForeColor = Ui.Muted,
                BackColor = backdropTone,
                TextAlign = ContentAlignment.MiddleLeft,
                AutoSize = false
            };
            var tag = new FluxLabel {
                Text = "Preview only",
                Font = Ui.MonoSmall,
                ForeColor = Ui.Cyan,
                BackColor = backdropTone,
                TextAlign = ContentAlignment.MiddleRight,
                AutoSize = false
            };
            symmetrixCompareToggle.Click += (s, e) => {
                double fromHeight = symmetrixCompareBodyHeight;
                symmetrixCompareExpanded = !symmetrixCompareExpanded;
                symmetrixCompareToggle.Icon = symmetrixCompareExpanded ? FluxIcon.ChevronDown : FluxIcon.ChevronRight;
                if (symmetrixCompareExpanded && symmetrixComparePanel == null)
                {
                    var built = BuildSymmetrixAuthoredComparison();
                    symmetrixCompareBodyHost.Controls.Add(built);
                }
                else if (!symmetrixCompareExpanded && symmetrixCompareController != null && symmetrixCompareController.Holding)
                {
                    symmetrixCompareController.EndHold();
                    if (symmetrixComparePanel != null)
                        UpdateSymmetrixComparePanel(symmetrixComparePanel, "Comparison released; before reference remains local.");
                }
                StartSymmetrixCompareHeightTransition(fromHeight);
            };
            header.Resize += (s, e) => {
                symmetrixCompareToggle.SetBounds(0, Ui.S(2), Ui.S(22), Ui.S(22));
                tag.SetBounds(Math.Max(Ui.S(110), header.Width - Ui.S(92)), Ui.S(1), Ui.S(92), header.Height);
                heading.SetBounds(symmetrixCompareToggle.Right + Ui.S(2), 0, Math.Max(Ui.S(60), tag.Left - symmetrixCompareToggle.Right - Ui.S(4)), header.Height);
            };
            header.Controls.Add(symmetrixCompareToggle);
            header.Controls.Add(heading);
            header.Controls.Add(tag);
            hints.SetToolTip(heading, "Capture one local still from fresh verified output and hold to compare side by side. Never sent to Clean Output or any sink.");

            symmetrixCompareBodyHost = new Panel {
                BackColor = backdropTone,
                Dock = DockStyle.Top,
                Height = 0
            };
            section.Controls.Add(symmetrixCompareBodyHost);
            section.Controls.Add(header);
            symmetrixCompareSection = section;
            ApplySymmetrixSectionVisibility();
            return section;
        }

        private void ApplySymmetrixSectionVisibility()
        {
            if (symmetrixQuickToggle != null && !symmetrixQuickToggle.IsDisposed)
                symmetrixQuickToggle.Icon = symmetrixQuickExpanded ? FluxIcon.ChevronDown : FluxIcon.ChevronRight;
            bool quickPresent = symmetrixQuickExpanded || symmetrixQuickHeightAnimating;
            if (!quickPresent && symmetrixQuickBodyHost != null && symmetrixQuickBodyHost.ContainsFocus &&
                symmetrixQuickToggle != null && !symmetrixQuickToggle.IsDisposed)
                symmetrixQuickToggle.Focus();
            if (symmetrixQuickBodyHost != null) symmetrixQuickBodyHost.Visible = quickPresent;
            if (symmetrixQuickPinsHost != null) symmetrixQuickPinsHost.Visible = quickPresent;
            if (symmetrixQuickPickerHost != null)
            {
                bool pickerClosing = !symmetrixQuickCustomizeOpen && symmetrixQuickHeightAnimating &&
                    symmetrixQuickPickerHost.Controls.Count != 0;
                symmetrixQuickPickerHost.Visible = quickPresent && (symmetrixQuickCustomizeOpen || pickerClosing);
            }
            bool comparePresent = symmetrixCompareExpanded || symmetrixCompareHeightAnimating;
            if (!comparePresent && symmetrixCompareBodyHost != null && symmetrixCompareBodyHost.ContainsFocus &&
                symmetrixCompareToggle != null && !symmetrixCompareToggle.IsDisposed)
                symmetrixCompareToggle.Focus();
            if (symmetrixCompareBodyHost != null) symmetrixCompareBodyHost.Visible = comparePresent;
        }

        private void ClearSymmetrixQuickPicker()
        {
            if (symmetrixQuickPickerHost == null || symmetrixQuickPickerHost.IsDisposed) return;
            while (symmetrixQuickPickerHost.Controls.Count != 0)
            {
                var old = symmetrixQuickPickerHost.Controls[0];
                symmetrixQuickPickerHost.Controls.RemoveAt(0);
                old.Dispose();
            }
            symmetrixQuickPickerHost.Height = 0;
        }

        private void RebuildSymmetrixQuickPins()
        {
            RebuildSymmetrixQuickPins(true);
        }

        private void RebuildSymmetrixQuickPins(bool relayoutHost)
        {
            RebuildSymmetrixQuickPins(relayoutHost, false);
        }

        private void RebuildSymmetrixQuickPins(bool relayoutHost, bool preservePicker)
        {
            if (symmetrixQuickPinsHost == null || symmetrixQuickPinsHost.IsDisposed) return;
            Color backdropTone = symmetrixQuickSection != null ? symmetrixQuickSection.BackColor : Materials.BaseTone(MaterialKind.BrushedPanel);
            symmetrixQuickPinsHost.SuspendLayout();
            try
            {
                while (symmetrixQuickPinsHost.Controls.Count != 0)
                {
                    var old = symmetrixQuickPinsHost.Controls[0];
                    symmetrixQuickPinsHost.Controls.RemoveAt(0);
                    old.Dispose();
                }
                if (!preservePicker) ClearSymmetrixQuickPicker();
                symmetrixRegistryControls.Clear();
                symmetrixRegistryNotes.Clear();
                symmetrixMacroControls.Clear();

                var state = SymmetrixPins();
                SetQuickCount(state.Pins.Length);
                if (state.HasRecoveryIssue)
                {
                    string detail = state.RecoveryReason;
                    if (state.UnknownPins.Length != 0)
                        detail = state.UnknownPins.Length + " pinned adjustment" + (state.UnknownPins.Length == 1 ? " is" : "s are") +
                            " unavailable in this build; the saved layout was left untouched.";
                    else if (state.InvalidPins.Length != 0)
                        detail = state.InvalidPins.Length + " pinned adjustment" + (state.InvalidPins.Length == 1 ? " is" : "s are") +
                            " invalid; the saved layout was left untouched.";
                    symmetrixQuickPinsHost.Controls.Add(new Label {
                        Text = detail,
                        Font = Ui.Small,
                        ForeColor = Ui.Warning,
                        BackColor = backdropTone,
                        AutoSize = false,
                        Width = Math.Max(Ui.S(180), symmetrixInspectorRowWidth),
                        Height = WrappedTextHeight(detail, Ui.Small, Math.Max(Ui.S(180), symmetrixInspectorRowWidth), Ui.S(14)) + Ui.S(4),
                        Margin = new Padding(0, 0, 0, Ui.S(4))
                    });
                }
                for (int i = 0; i < state.Pins.Length; i++)
                    symmetrixQuickPinsHost.Controls.Add(BuildSymmetrixPinnedControl(state.Pins[i], i, state.Pins.Length, backdropTone));
                if (symmetrixQuickCustomizeOpen)
                {
                    if (!preservePicker || symmetrixQuickPickerHost.Controls.Count == 0)
                    {
                        var picker = BuildSymmetrixPinPicker(backdropTone);
                        symmetrixQuickPickerHost.Controls.Add(picker);
                    }
                    if (symmetrixQuickPickerHost.Controls.Count != 0)
                        symmetrixQuickPickerHost.Height = symmetrixQuickPickerHost.Controls[0].PreferredSize.Height + Ui.S(4);
                }
                else if (!preservePicker) symmetrixQuickPickerHost.Height = 0;
            }
            finally { symmetrixQuickPinsHost.ResumeLayout(true); }
            ApplySymmetrixSectionVisibility();
            if (relayoutHost) LayoutLookPanelContent();
        }

        private void LayoutSymmetrixInspector(int rowWidth)
        {
            int nextWidth = Math.Max(Ui.S(190), rowWidth);
            int innerWidth = Math.Max(Ui.S(160), nextWidth - Ui.S(12));
            bool widthChanged = Math.Abs(nextWidth - symmetrixInspectorRowWidth) > 1;
            symmetrixInspectorRowWidth = nextWidth;
            if (symmetrixQuickSection != null && !symmetrixQuickSection.IsDisposed)
            {
                if (widthChanged)
                {
                    // Resize existing pin cards in place so window resizing
                    // never disposes controls, loses focus/typing, or interrupts
                    // an active gesture.
                    foreach (Control card in symmetrixQuickPinsHost.Controls)
                    {
                        card.Width = nextWidth;
                        foreach (Control child in card.Controls)
                        {
                            // Do not stomp individual button widths inside the
                            // pin header Panel; its Resize handler repositions them.
                            if (child is FlowLayoutPanel)
                            {
                                child.Width = innerWidth;
                                foreach (Control nested in child.Controls)
                                    nested.Width = innerWidth;
                            }
                            else child.Width = innerWidth;
                        }
                    }
                    foreach (Control picker in symmetrixQuickPickerHost.Controls)
                    {
                        picker.Width = nextWidth;
                        foreach (Control child in picker.Controls)
                            child.Width = nextWidth;
                    }
                    if (symmetrixQuickCustomizeOpen && symmetrixQuickPickerHost.Controls.Count != 0)
                        symmetrixQuickPickerHost.Height = symmetrixQuickPickerHost.Controls[0].PreferredSize.Height + Ui.S(4);
                }
                symmetrixQuickSection.Width = nextWidth;
                SyncSymmetrixQuickHeightForLayout();
                symmetrixQuickSection.Height = Ui.S(26) + SymmetrixHeightPixels(symmetrixQuickBodyHeight);
            }
            if (symmetrixCompareSection != null && !symmetrixCompareSection.IsDisposed)
            {
                symmetrixCompareSection.Width = nextWidth;
                if (symmetrixComparePanel != null && !symmetrixComparePanel.IsDisposed)
                {
                    symmetrixComparePanel.Width = nextWidth;
                    symmetrixComparePanel.Height = Ui.S(224);
                }
                SyncSymmetrixCompareHeightForLayout();
                symmetrixCompareSection.Height = Ui.S(26) + SymmetrixHeightPixels(symmetrixCompareBodyHeight);
            }
        }

        private void RefreshSymmetrixQuickControls()
        {
            if (symmetrixQuickSection == null || symmetrixQuickSection.IsDisposed) return;
            SetQuickCount(SymmetrixPins().Pins.Length);
            foreach (var pair in symmetrixRegistryControls)
            {
                var control = pair.Value;
                if (control == null || control.IsDisposed) continue;
                ParamDef p;
                if (!Registry.TryGet(pair.Key, out p)) continue;
                string unavailable;
                bool live = SymmetrixDirectPinLive(p, out unavailable);
                control.SetControlEnabled(live);
                bool interacting = symmetrixActiveDirectDrags.ContainsKey(control) || control.ContainsFocus;
                if (!interacting)
                {
                    double value = p.Type == "int" ? Profiles.GetInt(geometry, p.Id) : Profiles.GetDouble(geometry, p.Id);
                    control.SetValueSilently(value);
                }
                Label note;
                if (symmetrixRegistryNotes.TryGetValue(pair.Key, out note) && note != null && !note.IsDisposed)
                {
                    note.Visible = !live;
                    note.Text = live ? "" : unavailable;
                    note.Height = live ? 0 : WrappedTextHeight(unavailable, Ui.Small, Math.Max(Ui.S(140), note.Width), Ui.S(14)) + Ui.S(2);
                    if (!live) hints.SetToolTip(note, unavailable);
                }
            }
            foreach (var pair in symmetrixMacroControls)
            {
                var macro = pair.Value;
                if (macro == null || macro.IsDisposed) continue;
                bool active = symmetrixMacroSessions.ContainsKey(macro);
                UpdateSymmetrixMacroEvidence(macro, active);
            }
        }

        private sealed class SymmetrixProgramOutputObserver : IProgramOutputSink
        {
            private readonly object sync = new object();
            private ProgramOutputEvent latestVerified;

            public void OnProgramOutputEvent(ProgramOutputEvent outputEvent)
            {
                if (outputEvent == null) return;
                lock (sync)
                {
                    if (outputEvent.Kind != ProgramOutputEventKind.Present)
                    {
                        latestVerified = null;
                        return;
                    }
                    if (outputEvent.Held || outputEvent.Passthrough || outputEvent.ManualCamera ||
                        outputEvent.Payload == null || outputEvent.PayloadFormat == ProgramOutputPayloadFormat.None)
                    {
                        latestVerified = null;
                        return;
                    }
                    latestVerified = outputEvent;
                }
            }

            public ProgramOutputEvent LatestVerified()
            {
                lock (sync) return latestVerified;
            }

            public void Clear()
            {
                lock (sync) latestVerified = null;
            }
        }

        private SymmetrixCompareController symmetrixCompareController;
        private SymmetrixProgramOutputObserver symmetrixOutputObserver;
        private Engine symmetrixCompareEngine;
        private CleanOutputHost symmetrixObservedOutput;

        private SymmetrixCompareController SymmetrixComparison()
        {
            if (symmetrixCompareController == null) symmetrixCompareController = new SymmetrixCompareController();
            return symmetrixCompareController;
        }

        private void EnsureSymmetrixComparePipeline(bool createHost)
        {
            if (symmetrixOutputObserver == null) symmetrixOutputObserver = new SymmetrixProgramOutputObserver();
            if (!ReferenceEquals(engine, symmetrixCompareEngine))
            {
                symmetrixCompareEngine = engine;
                symmetrixOutputObserver.Clear();
                if (symmetrixCompareController != null)
                    symmetrixCompareController.Invalidate(SymmetrixCompareInvalidationReason.EngineSessionChange);
            }
            if (createHost && engine != null && (output == null || !output.IsAlive)) OpenOutput(false);
            if (!ReferenceEquals(output, symmetrixObservedOutput))
            {
                if (symmetrixObservedOutput != null)
                    symmetrixObservedOutput.RemoveProgramOutputSink(symmetrixOutputObserver);
                symmetrixObservedOutput = output;
            }
            if (output != null) output.AddProgramOutputSink(symmetrixOutputObserver);
        }

        private static long SymmetrixCaptureDeadline(long captureQpc)
        {
            if (captureQpc <= 0) return long.MaxValue;
            long window = (long)(System.Diagnostics.Stopwatch.Frequency * 0.300);
            return captureQpc > long.MaxValue - window ? long.MaxValue : captureQpc + window;
        }

        private ProgramOutputEvent SymmetrixCurrentVerifiedOutputEvent()
        {
            EnsureSymmetrixComparePipeline(false);
            if (symmetrixOutputObserver == null || engine == null) return null;
            var outputEvent = symmetrixOutputObserver.LatestVerified();
            if (outputEvent == null || outputEvent.Kind != ProgramOutputEventKind.Present) return null;
            if (synthetic || applying || privacyCut || manualCameraBypass || identityVisualTransitionActive) return null;
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            long freshness = Math.Min(outputEvent.DeadlineQpc, SymmetrixCaptureDeadline(outputEvent.CaptureQpc));
            if (now >= freshness) return null;
            if (outputEvent.Revision <= 0 || outputEvent.Revision != engine.RequestedRevision ||
                engine.AppliedRevision != outputEvent.Revision) return null;
            if (outputEvent.AvatarGeneration != (uint)engine.ExpectedAvatarGeneration) return null;
            if (preview != null && preview.FrameGeneration != outputEvent.Generation) return null;
            if (output != null && output.IsIdentityTransitionActive) return null;
            return outputEvent;
        }

        private static Bitmap SymmetrixDecodeProgramBitmap(ProgramOutputEvent outputEvent)
        {
            if (outputEvent == null || outputEvent.Payload == null || outputEvent.Width <= 0 || outputEvent.Height <= 0) return null;
            if (outputEvent.PayloadFormat == ProgramOutputPayloadFormat.Jpeg)
            {
                int offset = Math.Max(0, Math.Min(outputEvent.JpegOffset, outputEvent.Payload.Length - 1));
                using (var stream = new System.IO.MemoryStream(outputEvent.Payload, offset, outputEvent.Payload.Length - offset))
                    return new Bitmap(stream);
            }
            if (outputEvent.PayloadFormat != ProgramOutputPayloadFormat.Bgr24) return null;
            int rowBytes = outputEvent.Width * 3;
            int stride = Math.Max(rowBytes, outputEvent.Stride);
            if ((long)stride * outputEvent.Height > outputEvent.Payload.Length) return null;
            var bitmap = new Bitmap(outputEvent.Width, outputEvent.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            var area = new Rectangle(0, 0, outputEvent.Width, outputEvent.Height);
            var data = bitmap.LockBits(area, System.Drawing.Imaging.ImageLockMode.WriteOnly,
                System.Drawing.Imaging.PixelFormat.Format24bppRgb);
            try
            {
                for (int y = 0; y < outputEvent.Height; y++)
                    System.Runtime.InteropServices.Marshal.Copy(outputEvent.Payload, y * stride,
                        data.Scan0 + y * data.Stride, rowBytes);
            }
            finally { bitmap.UnlockBits(data); }
            return bitmap;
        }

        private bool TryBuildSymmetrixCompareFacts(out SymmetrixCompareFrameFacts facts, out string error)
        {
            facts = null;
            error = null;
            var outputEvent = SymmetrixCurrentVerifiedOutputEvent();
            if (outputEvent == null)
            {
                error = synthetic ? "Demo and synthetic input cannot be used for an authored-before comparison." :
                    engine == null ? "Start the camera before capturing an authored comparison." :
                    privacyCut ? "Release the privacy cut before capturing an authored comparison." :
                    manualCameraBypass ? "Restore the transformation before capturing an authored comparison." :
                    applying || engine.AppliedRevision != engine.RequestedRevision ?
                        "Wait for the exact edited output revision to be acknowledged." :
                    "Wait for a fresh verified transformed output frame.";
                return false;
            }
            Bitmap bitmap;
            try { bitmap = SymmetrixDecodeProgramBitmap(outputEvent); }
            catch (Exception) { bitmap = null; }
            if (bitmap == null)
            {
                error = "The verified program-output frame could not be decoded for comparison.";
                return false;
            }
            facts = new SymmetrixCompareFrameFacts {
                Bitmap = bitmap,
                BitmapCurrent = true,
                EngineRunning = engine != null,
                SameEngineSession = ReferenceEquals(engine, symmetrixCompareEngine),
                Applying = applying || engine.AppliedRevision != engine.RequestedRevision,
                HeldFrame = outputEvent.Held,
                PassthroughFrame = outputEvent.Passthrough,
                ManualCameraFrame = outputEvent.ManualCamera,
                SyntheticOrDemo = synthetic,
                IdentityTransition = identityVisualTransitionActive ||
                    (preview != null && preview.IsIdentityTransitionActive) ||
                    (output != null && output.IsIdentityTransitionActive),
                ProgramBlack = privacyCut || applyBarrier,
                UncertainOutput = false,
                VerifiedOutput = true,
                RequireAcknowledgement = true,
                NowQpc = System.Diagnostics.Stopwatch.GetTimestamp(),
                FrameDeadlineQpc = outputEvent.DeadlineQpc,
                CaptureDeadlineQpc = SymmetrixCaptureDeadline(outputEvent.CaptureQpc),
                FrameSequence = outputEvent.Sequence,
                FrameGeneration = outputEvent.Generation,
                ExpectedFrameGeneration = preview == null ? outputEvent.Generation : preview.FrameGeneration,
                FrameRevision = outputEvent.Revision,
                RequestedRevision = engine.RequestedRevision,
                AppliedRevision = engine.AppliedRevision,
                AvatarGeneration = outputEvent.AvatarGeneration,
                ExpectedAvatarGeneration = (uint)engine.ExpectedAvatarGeneration
            };
            return true;
        }

        private void UpdateSymmetrixComparePanel(SymmetrixComparePanel panel, string text)
        {
            if (panel == null || panel.IsDisposed) return;
            panel.SetCompareState(SymmetrixComparison().HasReference, SymmetrixComparison().Holding, text);
        }

        private void CaptureSymmetrixCompareReference(SymmetrixComparePanel panel)
        {
            EnsureSymmetrixComparePipeline(true);
            SymmetrixCompareFrameFacts facts;
            string error;
            if (!TryBuildSymmetrixCompareFacts(out facts, out error))
            {
                UpdateSymmetrixComparePanel(panel, error);
                SetStatus(error, false);
                return;
            }
            using (facts.Bitmap)
            {
                if (!SymmetrixComparison().TryCapture(facts, out error))
                {
                    UpdateSymmetrixComparePanel(panel, error);
                    SetStatus(error, false);
                    return;
                }
            }
            string message = "Before reference captured from verified transformed output.";
            UpdateSymmetrixComparePanel(panel, message);
            SetStatus(message, false);
        }

        private void ToggleSymmetrixCompare(SymmetrixComparePanel panel, bool start)
        {
            EnsureSymmetrixComparePipeline(true);
            if (!start)
            {
                SymmetrixComparison().EndHold();
                UpdateSymmetrixComparePanel(panel, "Comparison released; the before reference remains local.");
                return;
            }
            SymmetrixCompareFrameFacts facts;
            string error;
            if (!TryBuildSymmetrixCompareFacts(out facts, out error))
            {
                UpdateSymmetrixComparePanel(panel, error);
                SetStatus(error, false);
                return;
            }
            using (facts.Bitmap)
            {
                if (!SymmetrixComparison().TryBeginHold(facts, out error))
                {
                    UpdateSymmetrixComparePanel(panel, error);
                    SetStatus(error, false);
                    return;
                }
            }
            string message = "Comparing the frozen before with current verified output.";
            UpdateSymmetrixComparePanel(panel, message);
            SetStatus(message, false);
        }

        private void ClearSymmetrixCompareReference(SymmetrixComparePanel panel)
        {
            SymmetrixComparison().Invalidate(SymmetrixCompareInvalidationReason.OperatorReleased);
            if (symmetrixOutputObserver != null) symmetrixOutputObserver.Clear();
            string message = "Before comparison reference released.";
            UpdateSymmetrixComparePanel(panel, message);
            SetStatus(message, false);
        }

        private Control BuildSymmetrixAuthoredComparison()
        {
            EnsureSymmetrixComparePipeline(false);
            var panel = new SymmetrixComparePanel(SymmetrixComparison(), SymmetrixCurrentVerifiedOutputEvent) {
                Width = Math.Max(Ui.S(190), symmetrixInspectorRowWidth),
                Height = Ui.S(224),
                Margin = new Padding(0, Ui.S(4), 0, 0)
            };
            panel.CaptureRequested += (s, e) => CaptureSymmetrixCompareReference(panel);
            panel.CompareStartRequested += (s, e) => ToggleSymmetrixCompare(panel, true);
            panel.CompareEndRequested += (s, e) => ToggleSymmetrixCompare(panel, false);
            panel.ClearRequested += (s, e) => ClearSymmetrixCompareReference(panel);
            symmetrixComparePanel = panel;
            UpdateSymmetrixComparePanel(panel, SymmetrixComparison().HasReference ?
                "Before reference is ready." : "Set a before reference from verified output.");
            return panel;
        }
    }
}
