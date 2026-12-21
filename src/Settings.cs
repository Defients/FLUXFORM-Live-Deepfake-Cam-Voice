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
            var box = new FluxDropdown { Width = Math.Max(Ui.S(180), RowWidth - 10),
                Margin = new Padding(0, Ui.S(3), 0, Ui.S(8)),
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

        private bool initialDiscoveryAttempted, initialDiscoverySucceeded;
        private int cameraDiscoverySerial;

        private async void Query(bool modes)
        {
            if (querying || engine != null) return;
            if (!modes) { initialDiscoveryAttempted = true; initialDiscoverySucceeded = false; }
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
                    initialDiscoverySucceeded = true;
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
                if (!modes) cameraDiscoverySerial++;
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
            box.Items.AddRange(new object[] { "Performance", "Balanced", "Quality", "Custom" });
            box.SelectedItem = preset;
            box.Enabled = engine == null;
            box.SelectionChangeCommitted += (s, e) => {
                preset = (string)box.SelectedItem;
                if (preset != "Custom")
                {
                    width = preset == "Quality" ? 1920 : 1280;
                    height = preset == "Quality" ? 1080 : 720;
                    fps = preset == "Performance" ? 60 : 30;
                }
                Remember();
                BeginInvoke(new Action(() => Navigate(page)));
            };
            TextBlock(preset == "Performance" ? "720p at 60 FPS. Requires an advertised 60 FPS mode." :
                preset == "Quality" ? "1080p at 30 FPS. Higher processing cost." :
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
                prio.OptionLabel = FluxDropdown.OptionCaption;
                prio.Items.AddRange(new object[] { "normal", "above_normal", "high" });
                prio.SelectedItem = schedulerPriority;
                prio.Enabled = engine == null;
                prio.SelectionChangeCommitted += (s, e) => {
                    schedulerPriority = (string)prio.SelectedItem;
                    Remember();
                };
                TextBlock("Worker CPU affinity", Theme.Ash);
                FluxTextBox affinityInput = null;
                var aff = Combo("CPU affinity preset");
                aff.OptionLabel = FluxDropdown.OptionCaption;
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
                affinityInput = new FluxTextBox { Width = 262, Text = schedulerAffinity,
                    BackColor = Theme.Graphite, ForeColor = Theme.Ivory,
                    BorderStyle = BorderStyle.None, AccessibleName = "Custom CPU affinity hex mask",
                    Enabled = engine == null };
                right.Controls.Add(new FluxInputWell(affinityInput));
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
            comp.OptionLabel = FluxDropdown.OptionCaption;
            comp.Items.AddRange(new object[] { "full", "roi_bucket" });
            comp.SelectedItem = compositorMode;
            comp.Enabled = engine == null;
            comp.SelectionChangeCommitted += (s, e) => {
                compositorMode = (string)comp.SelectedItem;
                Remember();
            };
            TextBlock(engine == null ?
                "Scheduler and compositor changes take effect next start. UNLEASHED Parity uses high priority on the first 16 logical CPUs. Realtime is blocked." :
                "Scheduler and compositor apply on next start.", Theme.Ash);
            // Shared live state — the same control also lives on the Skin tab.
            DrawGpenBlend();
            TextBlock(engine == null ? "Capture mode changes on next start. Adjust GPEN blend live during replacement." :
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
            return policy == OutputPolicy.Passthrough ? "Live Camera" :
                policy == OutputPolicy.Adaptive ? "Adaptive Live" : policy.ToString();
        }

        private static OutputPolicy OutputPolicyFromText(string text)
        {
            return text == "Live Camera" ? OutputPolicy.Passthrough :
                text == "Adaptive Live" ? OutputPolicy.Adaptive :
                (OutputPolicy)Enum.Parse(typeof(OutputPolicy), text);
        }

        private void DrawOutput()
        {
            TextBlock("In OBS, choose Window Capture → FLUXFORM Clean Output. OBS Virtual Camera is optional.", Theme.Ash);
            Add("Open clean output", OpenOutput).Kind = FluxButtonKind.Accent;
            Toggle("Mirror Studio preview", preview.Mirror, v => preview.Mirror = v);
            Toggle("Native-size Studio preview", preview.NativeSize, v => { preview.NativeSize = v; RefreshContextChips(); });
            SectionBlock("Output policy");
            var policy = Combo("Output policy");
            policy.Items.AddRange(new object[] { "Strict", "Balanced", "Continuity", "Persistent", "Adaptive Live", "Live Camera" });
            policy.SelectedItem = OutputPolicyText(outputPolicy);
            policy.SelectionChangeCommitted += (s, e) => {
                CompleteTip("adaptive_live");
                ApplyOutputPolicy(OutputPolicyFromText((string)policy.SelectedItem), continuityHoldMs);
                Remember();
                BeginInvoke(new Action(() => Navigate(page)));
            };
            TextBlock(
                outputPolicy == OutputPolicy.Strict ?
                    "Strict privacy blacks out immediately on tracking loss. Maximum frame age is 300 ms." :
                outputPolicy == OutputPolicy.Continuity ?
                    "Continuity holds the last verified frame during tracking loss or camera stalls for the set duration, even beyond 300 ms." :
                outputPolicy == OutputPolicy.Persistent ?
                    "Persistent requires a verified first frame. On tracking loss or camera stalls, it holds the last verified frame indefinitely until recovery, a privacy cut or a hard error." :
                outputPolicy == OutputPolicy.Adaptive ?
                    "After the first verified frame, video stays live when no face is detected. An unverified face holds the last frame. Camera loss, worker errors and avatar failures turn output black.\n\nA missed face can expose the real camera image. Choose Persistent to prevent this." :
                outputPolicy == OutputPolicy.Passthrough ?
                    "Live Camera (explicit opt-in): during tracking loss, shows the live unmodified camera image so the stream keeps acting normal. This can reveal your real camera image; stale frames, camera loss, worker errors and avatar failures still black out." :
                    "Balanced holds the last verified frame on tracking loss for up to 300 ms from capture.",
                Theme.Ash);
            if (outputPolicy == OutputPolicy.Continuity)
            {
                TextBlock("Continuity hold (0–1500 ms)", Theme.Ivory);
                var hold = new PrecisionControl("continuity_hold", "Continuity hold (ms)",
                    0, 1500, continuityHoldMs, 750, 0,
                    "Continuity only. Set the hold duration for tracking loss and camera stalls.") {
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
            SectionBlock("Virtual camera");
            Toggle("FLUXFORM Camera device", virtualCameraEnabled, v => {
                virtualCameraEnabled = v;
                VirtualCameraProbe.PreferenceEnabled = v;
                Remember();
                ApplyVirtualCameraToggle();
            });
            string cameraDriverCopy = VirtualCameraProbe.DriverInstalled ?
                "Driver installed. While FLUXFORM runs, camera apps can use the same video and privacy policy as clean output, including any live camera images.\n\nRepair the driver if the camera is missing or an update changes the driver." :
                "The FLUXFORM Camera driver is not installed on this machine. The one-time elevated driver install is required before this device can appear; the toggle is remembered and takes effect once the driver exists.";
            string cameraHostFailure = VirtualCameraProbe.Enabled && virtualCameraSink != null ? virtualCameraSink.Failure : null;
            if (VirtualCameraProbe.DriverInstalled && !string.IsNullOrEmpty(cameraHostFailure))
                cameraDriverCopy += "\nCurrent host status: " + cameraHostFailure + " — retrying automatically while the device is enabled.";
            TextBlock(cameraDriverCopy, Theme.Ash);
            if (!VirtualCameraProbe.DriverInstalled)
                Add("Install camera driver (one-time, elevated)", InstallVirtualCameraDriver, true);
            else
                Add("Repair/update camera driver (elevated)", InstallVirtualCameraDriver, true);
        }

        private void Toggle(string title, bool value, Action<bool> change)
        {
            var row = new FluxPanel { Width = Math.Max(Ui.S(240), RowWidth - Ui.S(8)), Height = Ui.S(38),
                BackColor = Ui.Obsidian, Margin = new Padding(0, 0, 0, Ui.S(4)) };
            row.Paint += (s, e) => {
                // Paint the divider in the same buffer as the row background.
                using (var brush = new SolidBrush(Ui.StructureSoft))
                    e.Graphics.FillRectangle(brush, 0, row.ClientSize.Height - 1, row.ClientSize.Width, 1);
            };
            var label = new Label { Text = title, Left = 0, Top = Ui.S(8), Width = row.Width - Ui.S(52),
                Height = Ui.S(22), Font = Ui.Body, ForeColor = Ui.Spectral, UseMnemonic = false, AutoEllipsis = true };
            var box = new FluxToggle { Left = row.Width - Ui.S(44), Top = (row.Height - Ui.S(20)) / 2, Checked = value, AccessibleName = title };
            box.CheckedChanged += (s, e) => { change(box.Checked); preview.Invalidate(); };
            row.Controls.Add(label);
            row.Controls.Add(box);
            row.Resize += (s, e) => { label.Width = row.Width - Ui.S(52); box.Left = row.Width - Ui.S(44); };
            right.Controls.Add(row);
        }

        private void DrawAdvanced()
        {
            bool idle = engine == null && !querying;
            DrawDependencies();
            TextBlock("Portable runtime", Theme.Gold);
            TextBlock(validationHealthy ? "Validated. Global Python, Conda and development folders are not used." :
                "Checks run at launch. Run again after repairs or manual overrides.", Theme.Ash);
            Add("Validate portable runtime", ValidatePortableInteractive, idle);
            Add("Repair portable runtime", RepairPortable, idle);
            Add("Open diagnostics folder", OpenDiagnostics, true);
            TextBlock("Bundled layout: runtime\\python.exe, vendor\\dot, vendor\\fluxrefine\\rc3. Models and CUDA-enabled PyTorch are private to this folder.", Theme.Cyan);
            TextBlock("Development and troubleshooting overrides", Theme.Violet);
            Add("Override Python executable", () => Pick("Python executable|python.exe", value => python = value), idle);
            Add("Override DOT package folder", () => {
                using (var dialog = new FluxPathDialog(FluxPathDialog.Purpose.Folder) { Description = "Select a DOT src\\dot folder for development only",
                    SelectedPath = Directory.Exists(source) ? source : "" })
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                    {
                        source = dialog.SelectedPath;
                        RuntimeChanged();
                    }
            }, idle);
            Add("Override FLUXREFINE RC3 folder", () => {
                using (var dialog = new FluxPathDialog(FluxPathDialog.Purpose.Folder) { Description = "Select a FLUXREFINE RC3 folder for development only",
                    SelectedPath = Directory.Exists(rc3) ? rc3 : "" })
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
            using (var dialog = new FluxPathDialog(FluxPathDialog.Purpose.Open) { Filter = filter })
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
                bool degraded = data.ContainsKey("restoration_degraded") && Convert.ToBoolean(data["restoration_degraded"]);
                Clear(degraded ? "SimSwap initialized on CUDA · neural restoration unavailable" :
                    "SimSwap and GPEN initialized on CUDA");
                Details("Engine model check", data["state"] + "\r\n" + data["device"] +
                    "\r\nRestoration provider: " + data["restoration_provider"] +
                    (degraded ? "\r\n" + data["restoration_reason"] :
                    "\r\nGPEN route: " + data["gpen_route"] + "\r\nGPEN blend: " + data["gpen_strength"]));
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

        private void DrawUpdateSettings()
        {
            Toggle("Check for updates on launch", updateCheckAutomatic, v => {
                updateCheckAutomatic = v;
                Remember();
            });
            TextBlock(updateStatusText + (updateCheckedUtc.HasValue ? "  Checked " + updateCheckedUtc.Value.ToString("yyyy-MM-dd HH:mm") + " UTC." : ""), updateAvailable == null ? Theme.Ash : Theme.Cyan);
            TextBlock("The check downloads only the small release manifest from the GitHub Releases endpoint. No identity, settings, usage or machine data is sent. Payloads are never downloaded or installed automatically; an update starts only after explicit confirmation.", Theme.Ash);
            Add("Check for updates", () => BeginUpdateCheck(true), !updateCheckInProgress && !updateLaunchInProgress);
            if (updateAvailable != null)
                Add("Update to FLUXFORM " + updateAvailable.Version, BeginUpdateInstall, !updateLaunchInProgress).Kind = FluxButtonKind.Accent;
        }

        private void DrawAbout()
        {
            SectionBlock("Credits and licenses");
            TextBlock("Created and maintained by Deffy Pyah Urz", Theme.Ivory);
            TextBlock("Upstream DOT by Sensity B.V. Includes OpenCV, NumPy, PyYAML and MediaPipe.", Theme.Ash);
            Add("Third-party notices", () => OpenTextDocument("Third-party notices", Path.Combine(root, "THIRD-PARTY.txt")));
            TextBlock("See the included notices for licensing status. Use consented input and disclose synthetic media.", Theme.Ash);
        }

        private void Details(string title, string value)
        {
            using (var box = new FluxTextWindow(title, value) { Width = 560, Height = 430 })
            {
                box.AddCloseAction();
                box.AddAction("Copy", () => Clipboard.SetText(value));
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
            lines.Add("FLUXFORM  •  session diagnostics");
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
            lines.Add("  SimSwap / GPEN / Eye effects               " + Metric("simswap_mean") + " / " +
                Metric("gpen_mean") + " / " + Metric("ocular_mean"));
            lines.Add("  Composite / Face shape geom / look / shadow " + Metric("composite_mean") + " / " +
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
            lines.Add("INTEGRITY & EXPRESSION  (observe-only — these never gate or hold output)");
            lines.Add("  Identity similarity last / EMA           " + MetricFine("witness_similarity") + " / " +
                MetricFine("witness_similarity_ema") + "  (ArcFace vs. chosen identity, not a verdict)");
            lines.Add("  Witness samples / errors / cost          " + DiagValue("witness_samples") + " / " +
                DiagValue("witness_errors") + " / " + Metric("witness_mean") + " ms every " +
                DiagValue("witness_cadence") + " frames");
            lines.Add("  Mouth aperture in / out (EMA)            " + MetricFine("expr_input_open_ema") + " / " +
                MetricFine("expr_output_open_ema") +
                (metrics.ContainsKey("expr_output_open_ema") && metrics["expr_output_open_ema"] == null
                    ? "  (output null while mouth/eye refinement is off)" : ""));
            lines.Add("  Expression transfer ratio                " + MetricFine("expr_transfer_open") +
                "  (1.0 = output mouth tracks input; lower = flattened)");
            lines.Add("  Eye / brow input (EMA)                   " + MetricFine("expr_input_eye_ema") + " / " +
                MetricFine("expr_input_brow_ema"));
            lines.Add("  Stabilizer strain EMA / window max       " + MetricFine("stab_strain_t_ema") + " / " +
                MetricFine("stab_strain_t_max") + "  crop px (legitimate fast motion also strains)");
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
            using (var dialog = new FluxPathDialog(FluxPathDialog.Purpose.Save) {
                Title = "Export session metrics",
                Filter = "JSON|*.json", FileName = "fluxform-metrics.json" })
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
            var form = new FluxTextWindow("FLUXFORM  /  SESSION DIAGNOSTICS", RenderDiagnostics()) {
                Width = 780, Height = 660, StartPosition = FormStartPosition.CenterScreen };
            var text = form.Content;
            form.AddCloseAction();
            form.AddAction("Export metrics JSON", ExportDiagnostics);
            form.AddAction("Copy diagnostics", () => Clipboard.SetText(text.Text));
            var clock = new Timer { Interval = 1000 };
            clock.Tick += (s, e) => text.Text = RenderDiagnostics();
            form.FormClosed += (s, e) => { clock.Stop(); clock.Dispose(); if (diagForm == form) diagForm = null; };
            diagForm = form;
            clock.Start();
            form.Show(this);
        }
    }
}
