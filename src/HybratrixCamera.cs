using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Fluxform
{
    // Independent hardware-control helper: one `portal_worker.py camera-control`
    // process bound to one physical endpoint.  It never streams; it only answers
    // JSON operations on stdin with wire events of kind 9 (correlated by op_id).
    // Closing the session ends the process, which discards any queued writes.
    internal sealed class CameraControlSession : IDisposable
    {
        private readonly Process child;
        private readonly Control ui;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 1024 * 1024 };
        private readonly HashSet<string> completed = new HashSet<string>(StringComparer.Ordinal);
        private bool disposed;

        public string DeviceId { get; private set; }
        public event Action<Dictionary<string, object>> Reported;
        public event Action Closed;

        public CameraControlSession(string root, string python, string worker, string source, string deviceId, Control ui)
        {
            if (!File.Exists(python)) throw new FileNotFoundException("Choose an existing Python executable.");
            if (!File.Exists(worker)) throw new FileNotFoundException("The camera worker is missing.");
            DeviceId = deviceId;
            this.ui = ui;
            var start = new ProcessStartInfo {
                FileName = python, WorkingDirectory = root,
                Arguments = "-I -B -u " + Quote(worker) + " camera-control --source " + Quote(source) +
                    " --device " + deviceId + " --backend dshow",
                UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            foreach (string key in new[] { "PYTHONPATH", "PYTHONHOME", "DOT_FLUXSCOPE_REPORT" })
                start.EnvironmentVariables.Remove(key);
            child = new Process { StartInfo = start };
            child.Start();
            child.BeginErrorReadLine();
            Task.Run((Action)Read);
        }

        private static string Quote(string path) { return "\"" + path + "\""; }

        // Blocks the UI thread, without needing it, until the helper has answered
        // operation `opId` or the process has ended.  Used only to confirm a revert
        // finished before the device is released.
        public bool WaitFor(string opId, int milliseconds)
        {
            int deadline = Environment.TickCount + milliseconds;
            while (Environment.TickCount < deadline && !child.HasExited)
            {
                lock (completed) if (completed.Contains(opId)) return true;
                System.Threading.Thread.Sleep(20);
            }
            lock (completed) return completed.Contains(opId);
        }

        private void Read()
        {
            try
            {
                using (var input = new BinaryReader(child.StandardOutput.BaseStream))
                {
                    while (true)
                    {
                        byte kind = input.ReadByte();
                        input.ReadInt32();
                        int count = input.ReadInt32();
                        if (count < 0 || count > 1024 * 1024) break;
                        byte[] bytes = input.ReadBytes(count);
                        if (bytes.Length != count) break;
                        if (kind != 9) continue;
                        var body = json.Deserialize<Dictionary<string, object>>(Encoding.UTF8.GetString(bytes));
                        lock (completed) completed.Add(Convert.ToString(body["op_id"], CultureInfo.InvariantCulture));
                        Post(() => { var handler = Reported; if (handler != null) handler(body); });
                    }
                }
            }
            catch (Exception) { }
            Post(() => { var handler = Closed; if (handler != null) handler(); });
        }

        private void Post(Action action)
        {
            if (!ui.IsDisposed && ui.IsHandleCreated) ui.BeginInvoke(action);
        }

        // Returns the operation id, or null when the helper has already exited.
        public string Submit(string op, Dictionary<string, object> fields)
        {
            if (disposed) return null;
            string id = Guid.NewGuid().ToString("N");
            var body = fields == null ? new Dictionary<string, object>() : new Dictionary<string, object>(fields);
            body["op"] = op;
            body["op_id"] = id;
            body["device"] = DeviceId;
            try
            {
                child.StandardInput.WriteLine(json.Serialize(body));
                child.StandardInput.Flush();
                return id;
            }
            catch (IOException) { return null; }
        }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            try
            {
                child.StandardInput.WriteLine("{\"stop\": true}");
                child.StandardInput.Flush();
                if (!child.WaitForExit(1500)) child.Kill();
            }
            catch (Exception) { }
            child.Dispose();
        }
    }

    // FLUX//HYBRATRIX Camera section: device target, discovery, verified writes,
    // restore-previous and driver-default actions.  Hardware is only written by
    // an explicit control action; opening the section performs discovery only.
    internal sealed partial class Portal
    {
        private static readonly string[] HardwareControlOrder = {
            "exposure", "gain", "white_balance", "focus", "zoom", "sharpness", "backlight", "brightness", "contrast", "saturation" };
        private CameraControlSession hardware;
        private string hardwareTargetId;
        private Dictionary<string, Dictionary<string, object>> hardwareCaps;
        private Dictionary<string, object> hardwareSnapshot;
        private string hardwareStatus = "";
        private string hardwareWriteSummary;
        private bool hardwareReading;
        private bool settingsDialogOpen;

        // ---------------- camera rigs ----------------
        // Named machine-local snapshots of the physical camera's driver values.
        // A rig is applied only by an explicit operator action through the same
        // restore op as "Restore previous settings" — never by identity apply
        // or a Director cue — and the write+readback summary is the same proof
        // the session already shows.  Device mismatch refuses: driver units are
        // not portable across endpoints.
        private sealed class CameraRig
        {
            public string Name, Device, DeviceName, SavedUtc;
            public Dictionary<string, object> Snapshot;
        }

        private readonly List<CameraRig> cameraRigs = new List<CameraRig>();
        private bool rigsLoaded, rigCaptureRequested;

        private string CameraRigStorePath { get { return Path.Combine(root, "settings", "camera-rigs.json"); } }

        private static Dictionary<string, object> CloneJson(Dictionary<string, object> source)
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = 1024 * 1024 };
            return serializer.Deserialize<Dictionary<string, object>>(serializer.Serialize(source));
        }

        private void LoadCameraRigs()
        {
            rigsLoaded = true;
            cameraRigs.Clear();
            string path = CameraRigStorePath;
            if (!File.Exists(path)) return;
            try
            {
                var body = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 }
                    .Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
                if (body == null || !body.ContainsKey("rigs")) return;
                foreach (var item in (System.Collections.IEnumerable)body["rigs"])
                {
                    var row = item as Dictionary<string, object>;
                    if (row == null || !(row["snapshot"] is Dictionary<string, object>)) continue;
                    cameraRigs.Add(new CameraRig {
                        Name = Convert.ToString(row["name"], CultureInfo.InvariantCulture),
                        Device = Convert.ToString(row["device"], CultureInfo.InvariantCulture),
                        DeviceName = Convert.ToString(row.ContainsKey("device_name") ? row["device_name"] : "", CultureInfo.InvariantCulture),
                        SavedUtc = Convert.ToString(row.ContainsKey("saved_utc") ? row["saved_utc"] : "", CultureInfo.InvariantCulture),
                        Snapshot = (Dictionary<string, object>)row["snapshot"] });
                }
                cameraRigs.RemoveAll(rig => string.IsNullOrEmpty(rig.Name) || string.IsNullOrEmpty(rig.Device));
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException || error is InvalidOperationException ||
                      error is ArgumentException)) throw;
                hardwareStatus = "Could not read the saved camera rigs.";
            }
        }

        private void SaveCameraRigs()
        {
            string path = CameraRigStorePath;
            string temp = null;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var rows = new List<Dictionary<string, object>>();
                foreach (var rig in cameraRigs)
                    rows.Add(new Dictionary<string, object> {
                        { "name", rig.Name }, { "device", rig.Device }, { "device_name", rig.DeviceName ?? "" },
                        { "saved_utc", rig.SavedUtc ?? "" }, { "snapshot", rig.Snapshot } });
                temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                File.WriteAllText(temp, new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 }.Serialize(
                    new Dictionary<string, object> { { "schema_version", 1 }, { "rigs", rows } }));
                if (File.Exists(path)) File.Replace(temp, path, null);
                else File.Move(temp, path);
            }
            catch (Exception error)
            {
                if (!(error is IOException || error is UnauthorizedAccessException)) throw;
                SetStatus("Could not save the camera rigs. Check the settings folder permissions.", true);
            }
            finally { if (temp != null) { try { File.Delete(temp); } catch (IOException) { } catch (UnauthorizedAccessException) { } } }
        }

        // Capture flow: the opening snapshot is reserved for "Restore previous
        // settings", so a rig requests a fresh driver read; the response is
        // routed here instead of the first-snapshot slot.
        private void HybratrixSaveRig()
        {
            if (hardware == null || HardwareBusy()) return;
            rigCaptureRequested = true;
            hardwareStatus = "Reading the current driver values for the rig…";
            HybratrixSubmit("snapshot", null);
        }

        private void CompleteRigCapture(Dictionary<string, object> snapshot)
        {
            var target = HardwareTarget();
            if (target == null) return;
            bool unused, unusedVoice;
            string name = PromptIdentityName("Save camera rig", target.Name + " rig", false, false, out unused, out unusedVoice);
            if (name == null) { hardwareStatus = "Rig not saved."; RedrawHybratrix(); return; }
            cameraRigs.RemoveAll(rig => rig.Device == target.Id && rig.Name == name);
            cameraRigs.Add(new CameraRig {
                Name = name, Device = target.Id, DeviceName = target.Name,
                SavedUtc = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture),
                Snapshot = CloneJson(snapshot) });
            SaveCameraRigs();
            hardwareStatus = "Rig '" + name + "' saved — " + snapshot.Count.ToString(CultureInfo.InvariantCulture) + " controls.";
            RedrawHybratrix();
        }

        private void HybratrixApplyRig(CameraRig rig)
        {
            var target = HardwareTarget();
            if (hardware == null || target == null || HardwareBusy()) return;
            if (rig.Device != target.Id)
            {
                hardwareStatus = "Rig '" + rig.Name + "' belongs to " + (string.IsNullOrEmpty(rig.DeviceName) ? "another camera" : rig.DeviceName) +
                    ". Driver units are not portable — nothing was written.";
                RedrawHybratrix();
                return;
            }
            hardwareStatus = "Applying rig '" + rig.Name + "'…";
            HybratrixSubmit("restore", new Dictionary<string, object> { { "snapshot", CloneJson(rig.Snapshot) } });
        }

        private void HybratrixDeleteRig(CameraRig rig)
        {
            cameraRigs.Remove(rig);
            SaveCameraRigs();
            RedrawHybratrix();
        }

        // Hardware writes are deliberately delayed a split second after the
        // committed value, and repeated commits coalesce into one write.
        private const int HardwareWriteDelayMs = 350;
        private readonly Dictionary<string, Dictionary<string, object>> pendingHardwareWrites =
            new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
        private Timer hardwareWriteDelay;

        private CameraChoice HardwareTarget()
        {
            if (camera != null && camera.Class == "physical") return camera;
            return cameras.FirstOrDefault(c => c.Id == hardwareTargetId && c.Class == "physical") ??
                cameras.FirstOrDefault(c => c.Class == "physical");
        }

        private List<CameraChoice> PhysicalChoices()
        {
            return cameras.Where(c => c.Class == "physical").GroupBy(c => c.Id).Select(g => g.First()).ToList();
        }

        private bool HardwareOwnedByEngine(CameraChoice target)
        {
            return engine != null && camera != null && target != null && camera.Id == target.Id;
        }

        // Releasing the device cancels any analysis and first reverts an
        // unconfirmed AutoTUNE trial, so a trial never outlives its session.
        private void CloseHardware()
        {
            string reverted = RevertTrialBeforeRelease();
            // A pending commit belongs to the device that is being released.
            if (hardwareWriteDelay != null) hardwareWriteDelay.Stop();
            pendingHardwareWrites.Clear();
            settingsDialogOpen = false;
            if (hardware != null) hardware.Dispose();
            hardware = null;
            hardwareCaps = null;
            hardwareSnapshot = null;
            hardwareReading = false;
            rigCaptureRequested = false;
            ClearAutotune();
            autotuneNote = reverted;
        }

        // Any pending hardware operation, including an AutoTUNE trial, locks manual
        // controls so the user cannot race a measurement.
        private bool HardwareBusy()
        {
            return hardwareReading || settingsDialogOpen || autotuneBusy || autotuneTrial != null;
        }

        // Rebuilding the panel disposes the slider under the pointer, so redraws
        // requested during a drag wait for the release.
        private bool hybratrixAdjusting, hybratrixRedrawPending;

        private void RedrawHybratrix()
        {
            if (hybratrixAdjusting) { hybratrixRedrawPending = true; return; }
            if (destination == DestStudio && editor == EditHybratrix) Navigate(page);
        }

        private void HybratrixCycleTarget()
        {
            var choices = PhysicalChoices();
            if (choices.Count == 0) return;
            var current = HardwareTarget();
            int index = current == null ? -1 : choices.FindIndex(c => c.Id == current.Id);
            hardwareTargetId = choices[(index + 1) % choices.Count].Id;
            CloseHardware();
            hardwareStatus = "Target changed. Read its controls to continue.";
            Remember();
            RedrawHybratrix();
        }

        private void HybratrixReadControls()
        {
            var target = HardwareTarget();
            if (target == null) { hardwareStatus = "No physical camera connected."; RedrawHybratrix(); return; }
            if (HardwareOwnedByEngine(target))
            {
                hardwareStatus = "Stop the camera to edit hardware settings.";
                RedrawHybratrix();
                return;
            }
            CloseHardware();
            hardwareTargetId = target.Id;
            CameraControlSession opened;
            try
            {
                opened = new CameraControlSession(root, python, Path.Combine(root, "engine", "portal_worker.py"),
                    source, target.Id, this);
                hardware = opened;
            }
            catch (Exception error)
            {
                hardware = null;
                hardwareStatus = "Could not open the control helper: " + error.Message;
                RedrawHybratrix();
                return;
            }
            // Callbacks from a superseded session must never touch the current one.
            hardware.Reported += body => { if (hardware == opened) HybratrixReported(body); };
            hardware.Closed += () => {
                if (hardware != opened) return;
                hardware = null;
                hardwareCaps = null;
                hardwareReading = false;
                string interrupted = autotuneTrial != null
                    ? " A trial change to " + PropertyLabel(autotuneTrial.Property) + " may remain; read the controls to check it." : "";
                ClearAutotune();
                hardwareStatus = "The camera is busy, unavailable, or disconnected. Lighting remains available." + interrupted;
                RedrawHybratrix();
            };
            hardwareReading = true;
            hardwareStatus = "Reading " + target.Name + "…";
            hardware.Submit("snapshot", null);
            hardware.Submit("enumerate", null);
            RedrawHybratrix();
        }

        private void HybratrixSubmit(string op, Dictionary<string, object> fields)
        {
            if (hardware == null) return;
            hardwareReading = true;
            if (hardware.Submit(op, fields) == null)
            {
                hardwareStatus = "The control helper stopped. Read the controls again.";
                CloseHardware();
            }
            RedrawHybratrix();
        }

        // A committed change is held for a split second so the physical write is
        // never sent inside the same instant as the release or Enter.  Further
        // commits restart the delay and merge into one write.
        private void HybratrixQueueWrite(string name, double requested, bool auto)
        {
            if (hardware == null || autotuneTrial != null) return;
            pendingHardwareWrites[name] = new Dictionary<string, object> { { "requested", requested }, { "auto", auto } };
            if (hardwareWriteDelay == null)
            {
                hardwareWriteDelay = new Timer { Interval = HardwareWriteDelayMs };
                hardwareWriteDelay.Tick += (s, e) => { hardwareWriteDelay.Stop(); HybratrixFlushWrites(); };
            }
            hardwareWriteDelay.Stop();
            hardwareWriteDelay.Start();
            hardwareStatus = "Sending " + PropertyLabel(name) + " to the camera in a moment…";
            RedrawHybratrix();
        }

        private void HybratrixFlushWrites()
        {
            if (hardwareWriteDelay != null) hardwareWriteDelay.Stop();
            if (hardware == null || pendingHardwareWrites.Count == 0) { pendingHardwareWrites.Clear(); return; }
            var writes = new Dictionary<string, object>();
            foreach (var pair in pendingHardwareWrites)
            {
                Dictionary<string, object> entry;
                if (hardwareCaps == null || !hardwareCaps.TryGetValue(pair.Key, out entry)) continue;
                long low = Convert.ToInt64(entry["min"]), high = Convert.ToInt64(entry["max"]);
                long step = Math.Max(1, Convert.ToInt64(entry["step"]));
                long value = Math.Min(high, Math.Max(low, (long)Math.Round(Convert.ToDouble(pair.Value["requested"], CultureInfo.InvariantCulture))));
                value = Math.Min(high, low + (value - low + step / 2) / step * step);
                writes[pair.Key] = new Dictionary<string, object> { { "value", value }, { "auto", (bool)pair.Value["auto"] } };
            }
            pendingHardwareWrites.Clear();
            if (writes.Count == 0) return;
            HybratrixSubmit("set", new Dictionary<string, object> { { "writes", writes } });
            hardwareStatus = writes.Count == 1
                ? "Writing " + PropertyLabel(writes.Keys.First()) + "…"
                : "Writing " + writes.Count.ToString(CultureInfo.InvariantCulture) + " controls…";
        }

        private static string PropertyLabel(string name)
        {
            var words = name.Replace('_', ' ');
            return char.ToUpperInvariant(words[0]) + words.Substring(1);
        }

        private void HybratrixOpenDeviceSettings()
        {
            if (hardware == null || settingsDialogOpen || !IsHandleCreated) return;
            HybratrixFlushWrites();
            settingsDialogOpen = true;
            hardwareStatus = "Opening the driver's own settings window…";
            var op = new Dictionary<string, object> { { "hwnd", this.Handle.ToInt64() } };
            HybratrixSubmit("property_page", op);
        }

        private void HybratrixReported(Dictionary<string, object> body)
        {
            string op = body.ContainsKey("op") ? Convert.ToString(body["op"], CultureInfo.InvariantCulture) : null;
            string status = body.ContainsKey("status") ? Convert.ToString(body["status"], CultureInfo.InvariantCulture) : "";
            if (op == "ready") return;
            if (op == "property_page")
            {
                settingsDialogOpen = false;
                hardwareReading = false;
                if (status == "ok")
                {
                    hardwareStatus = "Device settings closed. Refreshing values.";
                    if (hardware != null) { hardware.Submit("enumerate", null); hardwareReading = true; }
                }
                else if (status == "unsupported")
                    hardwareStatus = "This driver does not provide its own settings window.";
                else
                    hardwareStatus = "Could not open the device settings: " +
                        (body.ContainsKey("reason") ? Convert.ToString(body["reason"], CultureInfo.InvariantCulture) : status);
                RedrawHybratrix();
                return;
            }
            if (op == "autotune") { HandleAutotune(body); RedrawHybratrix(); return; }
            if (autotuneTrial != null && autotuneTrial.Stage == "writing" && op == "set") { HandleTrialWrite(body, status); return; }
            if (autotuneTrial != null && autotuneTrial.Stage == "reverting" && op == "restore") { HandleTrialRevert(body, status); return; }
            hardwareReading = false;
            if (status != "ok")
            {
                rigCaptureRequested = false;
                string reason = body.ContainsKey("reason") ? Convert.ToString(body["reason"], CultureInfo.InvariantCulture) : status;
                hardwareStatus = status == "stale" ? "That request targeted a different camera. Nothing was written." :
                    "Not applied: " + reason;
            }
            else if (op == "enumerate")
            {
                hardwareCaps = new Dictionary<string, Dictionary<string, object>>(StringComparer.Ordinal);
                var caps = (Dictionary<string, object>)body["capabilities"];
                foreach (var pair in caps) hardwareCaps[pair.Key] = (Dictionary<string, object>)pair.Value;
                hardwareStatus = hardwareWriteSummary ?? "Current driver values. Each control shows what the driver reports.";
                hardwareWriteSummary = null;
            }
            else if (op == "snapshot")
            {
                if (rigCaptureRequested)
                {
                    rigCaptureRequested = false;
                    CompleteRigCapture((Dictionary<string, object>)body["snapshot"]);
                    return;
                }
                if (hardwareSnapshot == null)
                    hardwareSnapshot = (Dictionary<string, object>)body["snapshot"];
            }
            else if (op == "set" || op == "restore" || op == "defaults")
            {
                hardwareWriteSummary = SummarizeWrites(body["results"]);
                hardwareReading = true;
                HybratrixSubmit("enumerate", null);
                return;
            }
            RedrawHybratrix();
        }

        private static string SummarizeWrites(object results)
        {
            var parts = new List<string>();
            foreach (var item in (System.Collections.IEnumerable)results)
            {
                var row = (Dictionary<string, object>)item;
                string name = row.ContainsKey("property") && row["property"] != null ? PropertyLabel(Convert.ToString(row["property"])) : "Control";
                string status = Convert.ToString(row["status"], CultureInfo.InvariantCulture);
                if (status == "confirmed")
                    parts.Add(name + " confirmed at " + Convert.ToString(row["readback"], CultureInfo.InvariantCulture));
                else if (status == "clamped")
                    parts.Add(name + " clamped: driver reports " + Convert.ToString(row["readback"], CultureInfo.InvariantCulture) +
                        " after " + Convert.ToString(row["requested"], CultureInfo.InvariantCulture));
                else
                    parts.Add(name + " not applied: " + Convert.ToString(row.ContainsKey("reason") ? row["reason"] : status, CultureInfo.InvariantCulture));
            }
            return parts.Count == 0 ? "Nothing was written." : string.Join(". ", parts) + ".";
        }

        private void DrawHybratrixCamera()
        {
            var target = HardwareTarget();
            if (camera != null)
                TextBlock("Input · " + camera.Name + (camera.Class == "physical" ? "" : " · Virtual feed"),
                    camera.Class == "physical" ? Ui.Muted : Ui.Warning, 9);
            var choices = PhysicalChoices();
            if (choices.Count == 0)
            {
                TextBlock("No physical camera connected.", Ui.Muted, 8);
                return;
            }
            var targetButton = new FluxButton {
                Text = target == null ? "Choose camera" : target.Name + (choices.Count > 1 ? "  ›" : ""),
                Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel, Width = RowWidth, Height = Ui.S(40),
                Enabled = choices.Count > 1 && !HardwareBusy(),
                AccessibleName = "Camera being adjusted: " + (target == null ? "none" : target.Name) };
            targetButton.Click += (s, e) => HybratrixCycleTarget();
            hints.SetToolTip(targetButton, "Choose a physical camera. Switching discards pending changes.");
            if (camera != null && camera.Class != "physical")
                TextBlock("Only the physical camera below can be adjusted.", Ui.Warning, 8);
            right.Controls.Add(targetButton);

            if (target == null) return;
            if (HardwareOwnedByEngine(target))
            {
                TextBlock("Stop the camera to edit hardware settings.", Ui.Warning, 8);
                return;
            }
            if (hardware == null || hardware.DeviceId != target.Id)
            {
                var read = new FluxButton { Text = "Read camera controls", Icon = FluxIcon.Refinement, Kind = FluxButtonKind.Primary,
                    BackColor = Prism.Panel, Width = RowWidth, Height = Ui.S(44), TextAlignCenteredWithIcon = true,
                    Enabled = !HardwareBusy(), AccessibleName = "Read camera controls for " + target.Name };
                read.Click += (s, e) => HybratrixReadControls();
                hints.SetToolTip(read, "Camera settings stay unchanged until you edit a control.");
                right.Controls.Add(read);
            }
            else if (hardwareCaps != null)
            {
                foreach (string name in HardwareControlOrder)
                {
                    Dictionary<string, object> entry;
                    if (!hardwareCaps.TryGetValue(name, out entry)) continue;
                    DrawHardwareControl(name, entry);
                }
                var deviceSettings = new FluxButton { Text = "Device settings", Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel,
                    Width = RowWidth, Height = Ui.S(34), Enabled = !HardwareBusy(),
                    AccessibleName = "Open the driver's own settings window for " + target.Name };
                deviceSettings.Click += (s, e) => HybratrixOpenDeviceSettings();
                hints.SetToolTip(deviceSettings, "Open driver settings. Values refresh when you close the window.");
                var restore = new FluxButton { Text = "Restore previous", Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel,
                    Width = RowWidth, Height = Ui.S(40), Enabled = hardwareSnapshot != null && !HardwareBusy(),
                    AccessibleName = "Restore the settings recorded before your first change" };
                restore.Click += (s, e) => HybratrixSubmit("restore", new Dictionary<string, object> { { "snapshot", hardwareSnapshot } });
                hints.SetToolTip(restore, "Restore values and auto/manual modes from when you opened these controls.");
                LookActions(deviceSettings, restore);
                if (HardwareSnapshotHasAutomatic())
                    TextBlock("Auto exposure hides the manual value. Restore may not recover it.", Ui.Warning, 8);
                var defaults = new FluxButton { Text = "Driver defaults", Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel,
                    Width = RowWidth, Height = Ui.S(40), Enabled = !HardwareBusy(), AccessibleName = "Set controls to the driver's defaults" };
                defaults.Click += (s, e) => HybratrixSubmit("defaults", null);
                hints.SetToolTip(defaults, "Sets each control to the default the driver advertises.");
                var saveRig = new FluxButton { Text = "Save rig…", Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel,
                    Width = RowWidth, Height = Ui.S(40), Enabled = !HardwareBusy(),
                    AccessibleName = "Save the camera's current driver values as a named rig" };
                saveRig.Click += (s, e) => HybratrixSaveRig();
                hints.SetToolTip(saveRig, "Records the driver values this camera reports right now under a name you choose. Rigs are machine-local; applying one writes every control back on purpose and shows the readback.");
                LookActions(defaults, saveRig);
            }
            if (!rigsLoaded) LoadCameraRigs();
            if (cameraRigs.Count != 0)
            {
                LookHeading("Saved rigs", FluxIcon.Save);
                foreach (var rig in cameraRigs.ToArray())
                {
                    bool mine = target != null && rig.Device == target.Id;
                    var row = new FluxButton { Text = rig.Name + (mine ? "" : "  ·  " + (string.IsNullOrEmpty(rig.DeviceName) ? "another camera" : rig.DeviceName)),
                        Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel, Width = RowWidth, Height = Ui.S(40),
                        Enabled = hardware != null && hardware.DeviceId == target.Id && mine && !HardwareBusy(),
                        AccessibleName = "Apply camera rig " + rig.Name };
                    var captured = rig;
                    row.Click += (s, e) => HybratrixApplyRig(captured);
                    var menu = new ContextMenuStrip();
                    menu.Items.Add("Delete this rig").Click += (s, e) => HybratrixDeleteRig(captured);
                    Ui.StyleMenu(menu);
                    row.ContextMenuStrip = menu;
                    hints.SetToolTip(row, mine ?
                        "Writes every recorded control to this camera on purpose and reads each one back. Saved " + rig.SavedUtc + ". Right-click to delete." :
                        "This rig belongs to " + (string.IsNullOrEmpty(rig.DeviceName) ? "another camera" : rig.DeviceName) + ". Driver units are not portable, so it cannot be applied here. Right-click to delete.");
                    right.Controls.Add(row);
                }
            }
            if (hardwareCaps != null) DrawAutotune(target);
            if (!string.IsNullOrEmpty(hardwareStatus)) TextBlock(hardwareStatus, Ui.Muted, 8);
        }

        // Automatic mode flag is bit 1 (AUTO) in the recorded snapshot flags.
        private bool HardwareSnapshotHasAutomatic()
        {
            if (hardwareSnapshot == null) return false;
            return hardwareSnapshot.Values.OfType<Dictionary<string, object>>()
                .Any(state => state.ContainsKey("flags") && (Convert.ToInt32(state["flags"], CultureInfo.InvariantCulture) & 1) != 0);
        }

        private void DrawHardwareControl(string name, Dictionary<string, object> entry)
        {
            long low = Convert.ToInt64(entry["min"]), high = Convert.ToInt64(entry["max"]);
            long current = Convert.ToInt64(entry["value"]);
            Dictionary<string, object> pendingWrite;
            if (pendingHardwareWrites.TryGetValue(name, out pendingWrite))
                current = (long)Math.Round(Convert.ToDouble(pendingWrite["requested"], CultureInfo.InvariantCulture));
            long fallback = entry.ContainsKey("default") ? Convert.ToInt64(entry["default"]) : current;
            bool autoCapable = entry.ContainsKey("auto") && Convert.ToBoolean(entry["auto"]);
            bool autoActive = autoCapable && entry.ContainsKey("auto_active") && Convert.ToBoolean(entry["auto_active"]);
            bool manualCapable = entry.ContainsKey("manual") && Convert.ToBoolean(entry["manual"]);
            string unit = entry.ContainsKey("unit_note") ? " (" + entry["unit_note"] + ")" : "";
            if (autoCapable)
            {
                var toggle = new FluxButton { Text = PropertyLabel(name) + ": " + (autoActive ? "Automatic" : "Manual " + current),
                    Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel, Width = RowWidth, Height = Ui.S(40),
                    Enabled = !HardwareBusy(), AccessibleName = PropertyLabel(name) + " mode, " + (autoActive ? "automatic" : "manual") };
                toggle.Click += (s, e) => HybratrixQueueWrite(name, current, !autoActive);
                hints.SetToolTip(toggle, "Switch between the driver's automatic control and your manual value.");
                right.Controls.Add(toggle);
            }
            if (manualCapable && !autoActive)
            {
                var precision = new PrecisionControl("hardware_" + name, PropertyLabel(name), low, high, current, fallback, 0,
                    "Driver units. Released value is written to the camera and read back." + unit) {
                    Width = Math.Max(250, RowWidth - 24) };
                precision.UseLookLayout();
                precision.ValueCommitted += (key, number) => HybratrixQueueWrite(name, number, false);
                precision.AdjustmentStarted += (s, e) => hybratrixAdjusting = true;
                precision.AdjustmentEnded += (s, e) => {
                    hybratrixAdjusting = false;
                    if (!hybratrixRedrawPending) return;
                    hybratrixRedrawPending = false;
                    RedrawHybratrix();
                };
                precision.SetControlEnabled(!HardwareBusy());
                right.Controls.Add(precision);
            }
        }
    }
}
