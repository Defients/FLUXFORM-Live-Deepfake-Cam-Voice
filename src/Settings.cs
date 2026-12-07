using System;
using System.Globalization;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Drawing;
using System.Windows.Forms;

namespace Fluxform
{
    internal sealed partial class Portal
    {
        private FluxDropdown Combo(string name)
        {
            var box = new FluxDropdown { Width = Math.Min(262, Math.Max(220, RowWidth - 10)),
                AccessibleName = name };
            right.Controls.Add(box);
            return box;
        }

        private void DrawCamera()
        {
            TextBlock(cameraNote, Theme.Ash);
            var box = Combo("Camera endpoint");
            box.Items.AddRange(cameras.Cast<object>().ToArray());
            box.SelectedItem = camera;
            ConfigureCameraPicker(box);
            box.Enabled = engine == null && !querying;
            box.SelectionChangeCommitted += (s, e) => {
                camera = box.SelectedItem as CameraChoice;
                lastCameraId = camera == null ? null : camera.Id;
                lastCameraBackend = camera == null ? null : camera.Backend;
                Remember();
                BeginInvoke(new Action(() => Navigate(page)));
            };
            Add("Discover cameras", () => Query(false), engine == null && !querying).Kind = FluxButtonKind.Accent;
            Add("View advertised modes", () => Query(true), camera != null && engine == null && !querying);
            TextBlock(string.Format("Requested  {0} × {1} at {2} FPS", width, height, fps), Theme.Cyan);
            Add("Capture presets", () => Navigate("Performance"));
            Add("Runtime setup", () => Navigate("Advanced"));
        }

        internal static T[] QueryItems<T>(Dictionary<string, object> query, string key)
        {
            object value;
            if (!query.TryGetValue(key, out value) || !(value is System.Collections.IList))
                throw new InvalidDataException("Camera response field '" + key + "' must be a JSON array.");
            var items = (System.Collections.IList)value;
            var result = new T[items.Count];
            for (int index = 0; index < items.Count; index++)
            {
                if (!(items[index] is T))
                    throw new InvalidDataException("Invalid item " + index + " in camera response field '" + key + "'.");
                result[index] = (T)items[index];
            }
            return result;
        }

        private async void Query(bool modes)
        {
            if (querying || engine != null) return;
            querying = true;
            Buttons();
            Navigate(page);
            try
            {
                var running = OpenEngine(modes ? "caps" : "discover");
                probe = running;
                var result = await Task.Run(() => WaitQuery(running));
                if (closing) return;
                if (result.Error != null || result.Query == null)
                    throw new InvalidOperationException(result.Error ?? "Hardware query returned no data.");
                if (modes)
                {
                    var rows = QueryItems<Dictionary<string, object>>(result.Query, "formats");
                    string lines = string.Join("\r\n", rows.Select(m => m["width"] + " × " + m["height"] +
                        "    " + (m["fps"] ?? m["max_fps"] ?? "?") + " FPS    " + m["pixel_format"]).Distinct());
                    Details("Advertised camera modes", string.IsNullOrEmpty(lines) ? "No modes found." : lines);
                }
                else
                {
                    var previous = camera;
                    cameras.Clear();
                    foreach (var row in QueryItems<Dictionary<string, object>>(result.Query, "devices"))
                        cameras.Add(new CameraChoice { Id = (string)row["device"], Name = (string)row["name"],
                            Backend = (string)row["backend"], Class = (string)row["classification"] });
                    camera = cameras.FirstOrDefault(d => d.Id == (previous == null ? lastCameraId : previous.Id) &&
                        d.Backend == (previous == null ? lastCameraBackend : previous.Backend));
                    if (camera == null)
                        camera = cameras.FirstOrDefault(d => d.Class == "physical") ?? cameras.FirstOrDefault();
                    if (camera != null)
                    {
                        lastCameraId = camera.Id;
                        lastCameraBackend = camera.Backend;
                        Remember();
                    }
                    gpu = (string)result.Query["gpu"];
                    string[] errors = QueryItems<string>(result.Query, "backend_errors");
                    cameraNote = cameras.Count == 0 ? "No camera endpoints found." : "Choose a camera endpoint.";
                    if (errors.Length != 0) cameraNote += " Discovery unavailable for " + string.Join(", ", errors) + ".";
                }
            }
            catch (Exception error)
            {
                if (!closing) Clear(error.Message, true);
            }
            finally
            {
                if (probe != null) { probe.Dispose(); probe = null; }
                querying = false;
                if (!closing) { Buttons(); Navigate(page); }
            }
        }

        private static Engine.Snapshot WaitQuery(Engine child, int timeout = 12000)
        {
            var timer = Stopwatch.StartNew();
            while (timer.ElapsedMilliseconds < timeout)
            {
                var result = child.Poll();
                if (result.Error != null || result.Query != null || result.Exited) return result;
                System.Threading.Thread.Sleep(25);
            }
            throw new TimeoutException("Worker timed out. Verify the configured prerequisites and retry.");
        }

        private static string NormalizeAffinityMask(string value, out string error)
        {
            error = null;
            string text = (value ?? "").Trim();
            if (text == "os" || text == "unleashed" || text == "first_8" || text == "first_16")
                return text;
            if (System.Text.RegularExpressions.Regex.IsMatch(text, "^0x[0-9A-Fa-f]{1,16}$"))
                return "0x" + text.Substring(2).ToUpperInvariant();
            error = "CPU affinity must be os, unleashed, first_8, first_16 or a 0x hex mask (1-16 hex digits).";
            return null;
        }

        private void DrawPerformance()
        {
            var box = Combo("Capture preset");
            box.Items.AddRange(new object[] { "Performance", "Balanced", "Fidelity", "Custom" });
            box.SelectedItem = preset;
            box.Enabled = engine == null;
            box.SelectionChangeCommitted += (s, e) => {
                preset = (string)box.SelectedItem;
                if (preset != "Custom")
                {
                    width = preset == "Fidelity" ? 1920 : 1280;
                    height = preset == "Fidelity" ? 1080 : 720;
                    fps = preset == "Performance" ? 60 : 30;
                }
                Remember();
                BeginInvoke(new Action(() => Navigate(page)));
            };
            TextBlock(preset == "Performance" ? "720p at 60 FPS. Requires an advertised 60 FPS mode." :
                preset == "Fidelity" ? "1080p at 30 FPS. Higher processing cost." :
                preset == "Balanced" ? "720p at 30 FPS. Default camera request." : "Choose a mode advertised by your camera.", Theme.Ash);
            if (preset == "Custom")
            {
                Number("Width", 320, 1920, width, v => width = v);
                Number("Height", 240, 1080, height, v => height = v);
                Number("Frames per second", 1, 60, fps, v => fps = v);
            }
            TextBlock("Scheduler profile", Theme.Gold);
            var sched = Combo("Scheduler profile");
            sched.Items.AddRange(new object[] { "Balanced", "Accelerated", "UNLEASHED Parity", "Custom" });
            sched.SelectedItem = schedulerProfile;
            sched.Enabled = engine == null;
            sched.SelectionChangeCommitted += (s, e) => {
                schedulerProfile = (string)sched.SelectedItem;
                if (schedulerProfile == "Balanced") { schedulerPriority = "normal"; schedulerAffinity = "os"; }
                else if (schedulerProfile == "Accelerated") { schedulerPriority = "above_normal"; schedulerAffinity = "os"; }
                else if (schedulerProfile == "UNLEASHED Parity") { schedulerPriority = "high"; schedulerAffinity = "unleashed"; }
                Remember();
                BeginInvoke(new Action(() => Navigate(page)));
            };
            if (schedulerProfile == "Custom")
            {
                TextBlock("Worker priority", Theme.Ash);
                var prio = Combo("Scheduler priority");
                prio.Items.AddRange(new object[] { "normal", "above_normal", "high" });
                prio.SelectedItem = schedulerPriority;
                prio.Enabled = engine == null;
                prio.SelectionChangeCommitted += (s, e) => {
                    schedulerPriority = (string)prio.SelectedItem;
                    Remember();
                };
                TextBlock("Worker CPU affinity", Theme.Ash);
                TextBox affinityInput = null;
                var aff = Combo("CPU affinity preset");
                aff.Items.AddRange(new object[] { "os", "unleashed", "first_8", "first_16", "0xFF", "0xFFFF", "0xFFFFFF" });
                if (!aff.Items.Contains(schedulerAffinity)) aff.Items.Add(schedulerAffinity);
                aff.SelectedItem = schedulerAffinity;
                aff.Enabled = engine == null;
                aff.SelectionChangeCommitted += (s, e) => {
                    string selected = (string)aff.SelectedItem;
                    string validationError;
                    string normalized = NormalizeAffinityMask(selected, out validationError);
                    if (normalized == null)
                    {
                        aff.SelectedItem = schedulerAffinity;
                        SetStatus(validationError, true);
                        return;
                    }
                    schedulerAffinity = normalized;
                    if (affinityInput != null) affinityInput.Text = normalized;
                    Remember();
                };
                TextBlock("Custom affinity mask (editable; validated before saving)", Theme.Ash);
                affinityInput = new TextBox { Width = 262, Text = schedulerAffinity,
                    BackColor = Theme.Graphite, ForeColor = Theme.Ivory,
                    BorderStyle = BorderStyle.FixedSingle, AccessibleName = "Custom CPU affinity hex mask",
                    Enabled = engine == null };
                right.Controls.Add(affinityInput);
                Action commitAffinity = () => {
                    string validationError;
                    string normalized = NormalizeAffinityMask(affinityInput.Text, out validationError);
                    if (normalized == null)
                    {
                        // Reject invalid input in-place: preferences and the
                        // active schedulerAffinity retain the last valid value.
                        affinityInput.Text = schedulerAffinity;
                        SetStatus(validationError + " Value not saved.", true);
                        return;
                    }
                    schedulerAffinity = normalized;
                    affinityInput.Text = normalized;
                    if (aff.Items.Contains(normalized)) aff.SelectedItem = normalized;
                    Remember();
                    SetStatus("CPU affinity mask accepted for the next engine start.", false);
                };
                var applyAffinity = ActionButton("Apply affinity mask", () => commitAffinity(), 254);
                applyAffinity.Enabled = engine == null;
                right.Controls.Add(applyAffinity);
                affinityInput.KeyDown += (s, e) => {
                    if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; commitAffinity(); }
                };
            }
            TextBlock("Compositor", Theme.Gold);
            var comp = Combo("Compositor mode");
            comp.Items.AddRange(new object[] { "full", "roi_bucket" });
            comp.SelectedItem = compositorMode;
            comp.Enabled = engine == null;
            comp.SelectionChangeCommitted += (s, e) => {
                compositorMode = (string)comp.SelectedItem;
                Remember();
            };
            TextBlock(engine == null ?
                "Scheduler and compositor apply on next start. UNLEASHED Parity runs the worker at high priority pinned to the first 16 logical CPUs. Realtime is never allowed." :
                "Scheduler and compositor apply on next start.", Theme.Ash);
            TextBlock("Interface motion", Theme.Gold);
            var motion = Combo("Interface motion");
            motion.Items.AddRange(new object[] { "Living", "Reduced", "Static" });
            motion.SelectedItem = Motion.Mode.ToString();
            motion.SelectionChangeCommitted += (s, e) => {
                MotionMode selectedMotion;
                if (Enum.TryParse((string)motion.SelectedItem, out selectedMotion))
                {
                    Motion.ApplyMode(selectedMotion);
                    Remember();
                }
            };
            TextBlock("Living is the full instrument language; Reduced shortens and simplifies movement; Static renders the same materials with animation removed. The first launch follows the Windows reduced-motion accessibility preference.", Theme.Ash);
            // Shared live state — the same control also lives on the Skin tab.
            DrawGpenBlend();
            TextBlock(engine == null ? "Capture mode applies on next start. GPEN blend can also be tuned live while replacing." :
                synthetic ? "GPEN blend is unavailable in the synthetic demo." :
                "GPEN blend hot-reloads live — no engine restart required.", Theme.Ash);
            TextBlock("NVIDIA inventory at discovery", Theme.Gold);
            TextBlock(gpu, Theme.Cyan);
            Add("Effective config", OpenEffectiveConfigInspector);
            Add("Session diagnostics", OpenSessionDiagnostics);
        }

        private void Number(string title, int min, int max, int value, Action<int> change)
        {
            var control = new PrecisionControl("capture_" + title.Replace(' ', '_').ToLowerInvariant(),
                title, min, max, value, value, 0, "Capture request applies on the next engine start.") {
                Width = Math.Max(240, RowWidth - 12) };
            control.SetControlEnabled(engine == null);
            control.ValueCommitted += (key, number) => { change((int)Math.Round(number)); Remember(); };
            right.Controls.Add(control);
        }

        private static string OutputPolicyText(OutputPolicy policy)
        {
            return policy == OutputPolicy.Passthrough ? "Live Camera" : policy.ToString();
        }

        private static OutputPolicy OutputPolicyFromText(string text)
        {
            return text == "Live Camera" ? OutputPolicy.Passthrough :
                (OutputPolicy)Enum.Parse(typeof(OutputPolicy), text);
        }

        private void DrawOutput()
        {
            TextBlock("Use Window Capture in OBS and select FLUXFORM Clean Output. OBS Virtual Camera is optional.", Theme.Ash);
            Add("Open clean output", OpenOutput).Kind = FluxButtonKind.Accent;
            Toggle("Mirror Studio preview", preview.Mirror, v => preview.Mirror = v);
            Toggle("Native-size Studio preview", preview.NativeSize, v => { preview.NativeSize = v; RefreshContextChips(); });
            TextBlock("Output policy", Theme.Gold);
            var policy = Combo("Output policy");
            policy.Items.AddRange(new object[] { "Strict", "Balanced", "Continuity", "Persistent", "Live Camera" });
            policy.SelectedItem = OutputPolicyText(outputPolicy);
            policy.SelectionChangeCommitted += (s, e) => {
                ApplyOutputPolicy(OutputPolicyFromText((string)policy.SelectedItem), continuityHoldMs);
                Remember();
                BeginInvoke(new Action(() => Navigate(page)));
            };
            TextBlock(
                outputPolicy == OutputPolicy.Strict ?
                    "Strict privacy: immediate blackout on any tracking loss — zero hold, absolute 300 ms maximum frame age." :
                outputPolicy == OutputPolicy.Continuity ?
                    "Continuity (explicit opt-in): holds the last verified transformed frame up to the configured hold. This intentionally relaxes the 300 ms freshness invariant for that frame only." :
                outputPolicy == OutputPolicy.Persistent ?
                    "Persistent hold (explicit opt-in): keeps the last verified transformed frame during tracking loss until tracking recovers or a hard privacy/error state clears it. Startup still requires a first verified frame." :
                outputPolicy == OutputPolicy.Passthrough ?
                    "Live Camera (explicit opt-in): during tracking loss, shows the live unmodified camera image so the stream keeps acting normal. This can reveal your real camera image; stale frames, camera loss, worker errors and avatar failures still black out." :
                    "Balanced (recommended): briefly holds the last verified transformed frame during transient tracking loss, strictly capped at 300 ms total frame age from capture.",
                Theme.Ash);
            if (outputPolicy == OutputPolicy.Continuity)
            {
                TextBlock("Continuity hold (0–1500 ms)", Theme.Ivory);
                var hold = new PrecisionControl("continuity_hold", "Continuity hold (ms)",
                    0, 1500, continuityHoldMs, 750, 0,
                    "Continuity policy only: how long the last verified frame may persist during tracking loss.") {
                    Width = Math.Max(240, RowWidth - 12) };
                hold.ValueCommitted += (key, number) => {
                    ApplyOutputPolicy(outputPolicy, (int)Math.Round(number));
                    Remember();
                };
                right.Controls.Add(hold);
                var presets = new FlowLayoutPanel { FlowDirection = FlowDirection.LeftToRight,
                    AutoSize = true, WrapContents = false };
                presets.Controls.Add(ActionButton("750 ms", () => { ApplyOutputPolicy(outputPolicy, 750);
                    Remember(); Navigate(page); }, 68));
                presets.Controls.Add(ActionButton("1500 ms", () => { ApplyOutputPolicy(outputPolicy, 1500);
                    Remember(); Navigate(page); }, 72));
                right.Controls.Add(presets);
            }
            Toggle("Blackout during appearance edits (strict)", strictApplyBlackout,
                v => strictApplyBlackout = v);
            TextBlock("Double-click the clean window for fullscreen. Esc restores it.", Theme.Ash);
            TextBlock("The clean window displays verified transformed frames or black unless Live Camera is explicitly selected; that policy can show the unmodified camera image during tracking loss. Disclose transformed video to viewers.", Theme.Ash);
        }

        private void Toggle(string title, bool value, Action<bool> change)
        {
            var row = new Panel { Width = Math.Max(240, RowWidth - 8), Height = 38,
                BackColor = Ui.Obsidian, Margin = new Padding(0, 0, 0, 4) };
            row.Paint += (s, e) => {
                using (var pen = new Pen(Ui.StructureSoft, 1))
                    e.Graphics.DrawLine(pen, 0, row.Height - 1, row.Width, row.Height - 1);
            };
            var label = new Label { Text = title, Left = 0, Top = 8, Width = row.Width - 52,
                Height = 22, Font = Ui.Body, ForeColor = Ui.Spectral, UseMnemonic = false, AutoEllipsis = true };
            var box = new FluxToggle { Left = row.Width - 44, Top = 8, Checked = value, AccessibleName = title };
            box.CheckedChanged += (s, e) => { change(box.Checked); preview.Invalidate(); };
            row.Controls.Add(label);
            row.Controls.Add(box);
            row.Resize += (s, e) => { label.Width = row.Width - 52; box.Left = row.Width - 44; };
            right.Controls.Add(row);
        }

        private void DrawAdvanced()
        {
            bool idle = engine == null && !querying;
            DrawDependencies();
            TextBlock("Portable runtime", Theme.Gold);
            TextBlock(validationHealthy ? "Validated. Global Python, Conda and development folders are not used." :
                "Validation runs automatically at launch. Use validation again after repair or a manual override.", Theme.Ash);
            Add("Validate portable runtime", ValidatePortableInteractive, idle);
            Add("Repair portable runtime", RepairPortable, idle);
            Add("Open diagnostics folder", OpenDiagnostics, true);
            TextBlock("Bundled layout: runtime\\python.exe, vendor\\dot, vendor\\fluxrefine\\rc3. Models and CUDA-enabled PyTorch are private to this folder.", Theme.Cyan);
            TextBlock("Development and troubleshooting overrides", Theme.Violet);
            Add("Override Python executable", () => Pick("Python executable|python.exe", value => python = value), idle);
            Add("Override DOT package folder", () => {
                using (var dialog = new FolderBrowserDialog { Description = "Select a DOT src\\dot folder for development only",
                    ShowNewFolderButton = false, SelectedPath = Directory.Exists(source) ? source : "" })
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        source = dialog.SelectedPath;
                        RuntimeChanged();
                    }
            }, idle);
            Add("Override FLUXREFINE RC3 folder", () => {
                using (var dialog = new FolderBrowserDialog { Description = "Select a FLUXREFINE RC3 folder for development only",
                    ShowNewFolderButton = false, SelectedPath = Directory.Exists(rc3) ? rc3 : "" })
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        rc3 = dialog.SelectedPath;
                        Remember();
                        Navigate(page);
                    }
            }, idle);
            Add("Reset portable defaults", ResetPortableDefaults, idle);
            Add("Model startup probe only", ProbeEngine, idle);
            TextBlock("Overrides are remembered only for troubleshooting. Reset portable defaults before normal portable use.", Theme.Ash);
        }

        private void Pick(string filter, Action<string> use)
        {
            using (var dialog = new OpenFileDialog { Filter = filter, RestoreDirectory = true })
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    use(dialog.FileName);
                    RuntimeChanged();
                }
        }

        private void RuntimeChanged()
        {
            cameras.Clear();
            camera = null;
            cameraNote = "Discover cameras to continue.";
            Remember();
            Navigate(page);
        }

        private async void ProbeEngine()
        {
            if (querying || engine != null) return;
            querying = true;
            Clear("Checking CUDA and RC3 models");
            Buttons();
            Navigate(page);
            try
            {
                var child = OpenEngine("engine-probe");
                probe = child;
                var snapshot = await Task.Run(() => WaitQuery(child, 90000));
                if (closing) return;
                if (snapshot.Query == null) throw new InvalidOperationException(snapshot.Error ?? "Engine probe exited without confirming model initialization.");
                var data = snapshot.Query;
                Clear("SimSwap and GPEN initialized on CUDA");
                Details("Engine model check", data["state"] + "\r\n" + data["device"] +
                    "\r\nGPEN route: " + data["gpen_route"] + "\r\nGPEN blend: " + data["gpen_strength"]);
            }
            catch (Exception error)
            {
                if (!closing) Clear(error.Message, true);
            }
            finally
            {
                if (probe != null) { probe.Dispose(); probe = null; }
                querying = false;
                if (!closing) { Buttons(); Navigate(page); }
            }
        }

        private void DrawAbout()
        {
            var brandArt = new Panel { Width = Math.Max(180, RowWidth - 10), Height = 180,
                Margin = new Padding(0, 2, 0, 10), BackColor = Ui.Carbon };
            brandArt.Paint += (s, e) => {
                using (var path = Ui.CutPanel(new Rectangle(0, 0, brandArt.Width - 1, brandArt.Height - 1), 13))
                {
                    var state = e.Graphics.Save();
                    e.Graphics.SetClip(path);
                    BrandAssets.DrawArtwork(e.Graphics, brandArt.ClientRectangle);
                    e.Graphics.Restore(state);
                    Ui.StrokePath(e.Graphics, path, Ui.Structure, 1);
                }
            };
            right.Controls.Add(brandArt);
            TextBlock("FLUXFORM", Theme.Gold, 17);
            TextBlock("Real-Time Virtual Appearance Engine", Theme.Ivory);
            TextBlock("PORTAL " + Version + "  •  Private RC3 integration", Theme.Ash);
            TextBlock("Created and maintained by Deffy Pyah Urz", Theme.Ivory);
            Add("deffy.me", () => Process.Start(new ProcessStartInfo("https://deffy.me") { UseShellExecute = true }));
            TextBlock("CORRUPTURE™ Design System", Theme.Violet);
            TextBlock("Upstream DOT by Sensity B.V. The local runtime uses CAMTRIX, NEOTRIX, OpenCV, NumPy, PyYAML and MediaPipe.", Theme.Ash);
            TextBlock("See the included notices for licensing status. Use consented input and disclose synthetic media.", Theme.Ash);
        }

        private void Details(string title, string value)
        {
            using (var box = new Form { Text = title, Size = new System.Drawing.Size(535, 405),
                StartPosition = FormStartPosition.CenterParent, BackColor = Theme.Glass, Font = Font, MinimizeBox = false })
            {
                BrandAssets.Apply(box);
                box.Controls.Add(new TextBox { Text = value, ReadOnly = true, Multiline = true,
                    ScrollBars = ScrollBars.Vertical, BackColor = Theme.Graphite, ForeColor = Theme.Ivory, Dock = DockStyle.Fill });
                box.ShowDialog(this);
            }
        }

        private string DiagValue(string key)
        {
            object value;
            return metrics != null && metrics.TryGetValue(key, out value) && value != null
                ? Convert.ToString(value, CultureInfo.InvariantCulture) : "—";
        }

        private string RenderDiagnostics()
        {
            if (metrics == null) return "Start a session to collect metrics.";
            var lines = new List<string>();
            lines.Add("FLUXFORM HEARTLINK  •  session diagnostics");
            lines.Add("");
            lines.Add("THROUGHPUT");
            lines.Add("  Capture arrivals / interval / distinct   " + Metric("capture") + " / " +
                Metric("capture_interval") + " / " + Metric("capture_distinct") + " FPS");
            lines.Add("  Detection / transform                    " + Metric("detection_mean") + " ms / " +
                TransformFpsMetric() + " FPS");
            lines.Add("  Offered / sent                           " + Metric("offered") + " / " +
                Metric("sent") + " FPS");
            lines.Add("  Wire received / accepted                 " + Metric("wire_received_fps") + " / " +
                Metric("wire_accepted_fps") + " FPS");
            lines.Add("  Studio acc / unique / held               " + Metric("studio_accepted_fps") + " / " +
                Metric("studio_paint_unique_fps") + " / " + Metric("studio_paint_held_fps") + " FPS");
            lines.Add("  Clean acc / unique / held                " +
                (output == null ? "closed" : Metric("clean_accepted_fps") + " / " +
                 Metric("clean_paint_unique_fps") + " / " + Metric("clean_paint_held_fps") + " FPS"));
            lines.Add("");
            lines.Add("LATENCY & AGE  (ms)");
            lines.Add("  Capture-to-display P50 / P95 / P99       " + Metric("display_age_p50_ms") + " / " +
                Metric("display_age_p95_ms") + " / " + Metric("display_age_p99_ms"));
            lines.Add("  Worker age P50 / P95 / P99               " + Metric("age50") + " / " +
                Metric("age95") + " / " + Metric("age99"));
            lines.Add("  Input age mean / P95                     " + Metric("input_age_mean") + " / " +
                Metric("input_age_p95"));
            lines.Add("  Processing mean / P95                    " + Metric("mean") + " / " +
                Metric("processing_p95"));
            lines.Add("  SimSwap / GPEN / OCULATRIX               " + Metric("simswap_mean") + " / " +
                Metric("gpen_mean") + " / " + Metric("ocular_mean"));
            lines.Add("  Composite / NEOTRIX geom / look / shadow " + Metric("composite_mean") + " / " +
                Metric("neotrix_geom_mean") + " / " + Metric("neotrix_look_mean") + " / " + Metric("shadow_mean"));
            lines.Add("  SHM write / copy / bitmap update         " + Metric("shm_write_mean_ms") + " / " +
                Metric("shm_copy_mean_ms") + " / " + Metric("bitmap_update_mean_ms"));
            lines.Add("  Studio paint cost / interval P95         " + Metric("studio_paint_cost_mean_ms") +
                " / " + Metric("studio_paint_interval_p95_ms"));
            lines.Add("  Clean paint cost / interval P95          " + Metric("clean_paint_cost_mean_ms") +
                " / " + Metric("clean_paint_interval_p95_ms"));
            lines.Add("");
            lines.Add("DROPS, CONTINUITY & REVISIONS");
            lines.Add("  Queue / SHM / wire / display drops       " + Metric("queue_drops") + " / " +
                Metric("shm_drops") + " / " + Metric("wire_invalid") + " / " + Metric("display_expired"));
            lines.Add("  Wire overwritten / pool empty / expired  " + Metric("wire_overwritten") + " / " +
                Metric("wire_pool_empty") + " / " + Metric("wire_expired"));
            lines.Add("  Output policy / held / live camera       " + DiagValue("output_policy") + " / " +
                DiagValue("held_active") + " / " + DiagValue("live_camera_active"));
            lines.Add("  Stabilizer resets                        " + Metric("stabilizer_resets"));
            lines.Add("  Requested / applied revision             " + DiagValue("requested_revision") + " / " +
                DiagValue("applied_revision_csharp"));
            lines.Add("  Revision latency                         " + Metric("last_revision_latency_ms") + " ms");
            lines.Add("  Residency audits / resident returns      " + Metric("residency_audit_calls") + " / " +
                Metric("residency_resident_returned"));
            lines.Add("  Last rejected command                    " + DiagValue("last_rejected_command"));
            lines.Add("");
            lines.Add("RESOURCES & EXECUTION PROFILE");
            lines.Add("  GPU util / VRAM                          " + DiagValue("gpu_percent") + " % / " +
                DiagValue("gpu_vram_used_mib") + " MiB");
            lines.Add("  Managed / working set                    " + Metric("managed_mib") + " / " +
                Metric("working_set_mib") + " MiB");
            lines.Add("  GC gen0 / gen1 / gen2                    " + Metric("gc_gen0") + " / " +
                Metric("gc_gen1") + " / " + Metric("gc_gen2"));
            lines.Add("  GDI objects / process handles            " + Metric("gdi_objects") + " / " +
                Metric("process_handles"));
            lines.Add("  Transport / fallback                     " + DiagValue("transport_mode") + " / " +
                DiagValue("transport_fallback_reason"));
            lines.Add("  Scheduler req / effective                " + DiagValue("priority_requested") + " " +
                DiagValue("affinity_requested") + "  /  " + DiagValue("priority_effective") + " " +
                DiagValue("affinity_effective_hex"));
            lines.Add("  Logical CPUs / scheduler note            " + DiagValue("logical_cpus") + " / " +
                DiagValue("scheduler_note"));
            lines.Add("  Compositor req / effective               " + DiagValue("composite_requested") + " / " +
                DiagValue("composite_effective"));
            lines.Add("  Negotiated capture                       " + TextMetric("capture_width") + "x" +
                TextMetric("capture_height") + " @ " + Metric("capture_negotiated") + " FPS " +
                TextMetric("capture_format") + " / " + TextMetric("capture_backend"));
            lines.Add("  Output / inference / SHM slot            " + DiagValue("output_width") + "x" +
                DiagValue("output_height") + " / " + DiagValue("inference_size") + " / " +
                DiagValue("shm_slot_bytes") + " B");
            return string.Join("\r\n", lines);
        }

        private object SessionSummary()
        {
            var summary = new Dictionary<string, object>();
            foreach (string key in new[] { "processed", "sent", "age50", "age95", "age99",
                "display_age_p50_ms", "display_age_p95_ms", "studio_paint_unique_fps",
                "clean_paint_unique_fps", "managed_mib", "working_set_mib", "gdi_objects",
                "process_handles", "wire_invalid" })
            {
                var values = metricHistory.Where(row => row.ContainsKey(key) && row[key] is double ||
                    row.ContainsKey(key) && row[key] is int)
                    .Select(row => Convert.ToDouble(row[key], CultureInfo.InvariantCulture)).ToList();
                if (values.Count == 0) continue;
                summary[key] = new Dictionary<string, object> {
                    { "mean", MetricMath.Mean(values) }, { "p50", MetricMath.Percentile(values, 50) },
                    { "p95", MetricMath.Percentile(values, 95) }, { "samples", values.Count } };
            }
            return summary;
        }

        private void ExportDiagnostics()
        {
            using (var dialog = new SaveFileDialog {
                Title = "Export session metrics",
                Filter = "JSON|*.json", FileName = "fluxform-metrics.json", RestoreDirectory = true })
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    var payload = new Dictionary<string, object> {
                        { "exported_at", DateTime.Now.ToString("o", CultureInfo.InvariantCulture) },
                        { "session_summary_percentiles", SessionSummary() },
                        { "latest", metrics }, { "metric_history", metricHistory } };
                    File.WriteAllText(dialog.FileName,
                        new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(payload));
                    SetStatus("Metrics exported", false);
                }
        }

        private void OpenSessionDiagnostics()
        {
            if (diagForm != null && !diagForm.IsDisposed) { diagForm.Activate(); return; }
            var form = new Form { Text = "FLUXFORM  /  SESSION DIAGNOSTICS", Width = 780, Height = 660,
                BackColor = Theme.Obsidian, ForeColor = Theme.Ivory, StartPosition = FormStartPosition.CenterScreen,
                Font = new System.Drawing.Font("Segoe UI", 9) };
            BrandAssets.Apply(form);
            var text = new TextBox { Multiline = true, ReadOnly = true, Dock = DockStyle.Fill,
                ScrollBars = ScrollBars.Vertical, BackColor = Theme.Glass, ForeColor = Theme.Ivory,
                Font = new System.Drawing.Font("Consolas", 9), BorderStyle = BorderStyle.None,
                Text = RenderDiagnostics() };
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = 44,
                FlowDirection = FlowDirection.LeftToRight, BackColor = Theme.Obsidian, Padding = new Padding(8, 6, 8, 6) };
            var copy = ActionButton("Copy diagnostics", () => Clipboard.SetText(text.Text), 150);
            var export = ActionButton("Export metrics JSON", ExportDiagnostics, 170);
            buttons.Controls.Add(copy);
            buttons.Controls.Add(export);
            var clock = new Timer { Interval = 1000 };
            clock.Tick += (s, e) => text.Text = RenderDiagnostics();
            form.Controls.Add(text);
            form.Controls.Add(buttons);
            form.FormClosed += (s, e) => { clock.Stop(); clock.Dispose(); if (diagForm == form) diagForm = null; };
            diagForm = form;
            clock.Start();
            form.Show(this);
        }
    }
}
