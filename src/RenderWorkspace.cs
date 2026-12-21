using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Fluxform
{
    internal static class RenderIdentity
    {
        private static string Digest(string path)
        {
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var hash = SHA256.Create())
                return BitConverter.ToString(hash.ComputeHash(input)).Replace("-", "").ToLowerInvariant();
        }

        public static void Write(string root, string identityPath, string snapshot)
        {
            identityPath = Path.GetFullPath(identityPath);
            string digest = Digest(identityPath);
            var record = IdentityStore.Load(identityPath, root);
            if (digest != Digest(identityPath)) throw new IOException("The Identity changed during import.");
            string avatar = IdentityStore.ResolveAvatar(root, record);
            if (string.IsNullOrEmpty(avatar) || !File.Exists(avatar))
                throw new IOException("The Identity needs a readable avatar image.");
            var document = new Dictionary<string, object> {
                { "schema", 1 }, { "id", record.Id }, { "name", record.Name },
                { "identity_file", identityPath }, { "identity_file_sha256", digest },
                { "avatar", avatar }, { "avatar_sha256", Digest(avatar) },
                { "appearance", Profiles.Clone(record.Appearance) }
            };
            string path = Path.GetFullPath(snapshot);
            // Snapshot tooling never overwrites an existing file, including an
            // Identity reached through an alias.
            byte[] data = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(document));
            using (var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                output.Write(data, 0, data.Length);
                output.Flush(true);
            }
        }
    }

    internal sealed partial class Portal
    {
        private Panel renderSurface;
        private Action<int> renderShowSelection;
        private Label renderStatus;
        private Label renderSourceLabel, renderQualityNote;
        private FluxDropdown renderVideo, renderAudio, renderWorkflow, renderIdentity, renderQuality;
        private FluxList renderQueue;
        private Panel renderQueueHeader, renderQueueEmpty;
        private FluxButton renderImport, renderSubjects, renderRestyleSettings, renderAdd, renderRun, renderPause, renderCancel, renderReveal, renderCompare, renderClean;
        private string renderSource, renderActiveId, renderExportDirectory;
        private bool renderReady, renderBusy, renderYielding, renderSubjectSupport;
        private bool renderRestyleAdvertised, renderRestyleTransformAdvertised, renderRestyleLocalReady, renderRestyleDepthReady, renderRestyleCloudKey;
        private string renderRestyleBackend = "wan-vace-local", renderRestyleControl = "gray", renderRestyleReference, renderRestyleReferenceKind;
        private static readonly string[] RenderRestyleReferenceExtensions = new[] { ".png", ".jpg", ".jpeg", ".webp" };
        private static readonly string[] RenderRestyleUserReferenceStems = new[] {
            "restyle-realism-reference", "restyle-first-frame-anchor", "restyle-reference" };
        private string renderRestylePrompt = "Photorealistic live-action footage of the same performer and scene, captured by a real camera with clean, balanced natural exposure, preserving the original motion, timing, camera framing, pose, facial expressions, gestures, composition, and scene layout without adding or removing people or objects. Realistic human skin texture with subtle pores and natural imperfections, detailed natural eyes, individual hair strands, fabric texture, natural lighting, shadows, depth, and ordinary camera detail. Stable identity and temporally consistent clean detail across every frame.";
        private string renderRestyleNegative = "cartoon, anime, CGI, doll-like skin, plastic texture, wax figure, blur, low resolution, compression artifacts, sensor noise, film grain, scanlines, banding, underexposed, flicker, temporal jitter, warped anatomy, changing facial identity, identity drift, melted hands, unstable eyes, mouth flicker, unrealistic lighting, over-smoothing, overexposed, worst quality, low quality, deformed, disfigured, extra fingers, extra people, crowd, added objects, text, subtitles, watermark, logo, picture-in-picture, screen border, monitor, television, poorly drawn hands, poorly drawn faces";
        private decimal renderRestyleStrength = .8m, renderRestyleAdherence = .6m, renderRestyleGuidance = 5m;
        private int renderRestyleSeed = 20261211, renderRestyleSteps;
        private bool renderRestyleRestoreFirst = true, renderRestyleTemporalReference = true, renderRestyleCloudConsent, renderRestyleCloudCost;
        private RenderChoice renderRestyleChoice, renderRestyleTransformChoice;
        private List<RenderAnchor> renderAnchors = new List<RenderAnchor>();
        private string renderAnchorBytes, renderAnchorModified;

        private sealed class RenderAnchor
        {
            public int Frame;
            public decimal X, Y;
            public override string ToString() { return "Frame " + Frame.ToString(CultureInfo.InvariantCulture); }
        }

        private sealed class RenderChoice
        {
            public string Text, Value;
            public override string ToString() { return Text; }
        }

        private sealed class RenderReferenceSelection
        {
            public string Path, Kind;
            public RenderReferenceSelection(string path, string kind) { Path = path; Kind = kind; }
        }

        private FluxButton renderSetup;
        private bool renderInstalling;
        private string renderTrial;
        private string RenderUserBase
        {
            get { return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "FLUXFORM", "RenderStudio", typeof(RenderDelivery).Module.ModuleVersionId.ToString("N")); }
        }
        private string RenderRoot
        {
            get
            {
                string custom = Environment.GetEnvironmentVariable("FLUXFORM_CHRONOTRIX_ROOT");
                if (custom != null) return custom;
                if (renderTrial != null) return renderTrial;
                string local = Path.Combine(RenderUserBase, "active");
                return File.Exists(Path.Combine(local, "managed.version")) ? local : Path.Combine(root, "chronotrix");
            }
        }

        private bool RenderStudioAvailable
        {
            get { return File.Exists(Path.Combine(RenderRoot, "worker.py")) ||
                typeof(RenderDelivery).Assembly.GetManifestResourceInfo("Render.worker.py") != null; }
        }

        private async void InstallRenderRuntime()
        {
            if (renderBusy || renderInstalling || renderActiveId != null) return;
            if (FluxDialog.Show(this,"Render Studio setup","Download about 53 MiB from Python.org and PyPI for this Windows account?",
                "Includes Python, PyAV with FFmpeg and NumPy. Optional AI models are separate. Your projects and videos stay local.",
                FluxIcon.Info,
                new FluxDialog.ActionSpec { Text="Download", Kind=FluxButtonKind.Primary, Default=true },
                new FluxDialog.ActionSpec { Text="Cancel", Kind=FluxButtonKind.Ghost, Cancel=true }) != 0) return;

            string home = RenderUserBase;
            string stage = Path.Combine(home, "stage-" + Guid.NewGuid().ToString("N"));
            string live = Path.Combine(home, "active");
            string backup = Path.Combine(home, "previous-" + Guid.NewGuid().ToString("N"));
            bool success = false;
            renderInstalling = true;
            await RenderAction(async () => {
                try
                {
                    var progress = new Progress<string>(message => { if (!closing) renderStatus.Text = message; });
                    await Task.Run(() => RenderDelivery.Stage(stage, Path.Combine(home, "cache"),
                        ((IProgress<string>)progress).Report, delegate { if (closing) throw new OperationCanceledException(); }));
                    renderTrial = stage;
                    var rows = await RenderCommand(new[] { "hello" });
                    if (!rows.Any(r => RenderValue(r, "event") == "hello" && RenderValue(r, "protocol") == "1"))
                        throw new IOException("Render Studio failed its compatibility check.");
                    if (Directory.Exists(live)) Directory.Move(live, backup);
                    try { Directory.Move(stage, live); }
                    catch { if (Directory.Exists(backup)) Directory.Move(backup, live); throw; }
                    success = true;
                    renderStatus.Text = "Render Studio verified and ready.";
                    try { if (Directory.Exists(backup)) Directory.Delete(backup, true); } catch (IOException) { }
                }
                finally
                {
                    renderTrial = null;
                    renderInstalling = false;
                    try { if (Directory.Exists(stage)) Directory.Delete(stage, true); } catch (IOException) { }
                }
            });
            if (!closing && success && !renderReady) await ConnectRenderRuntime();
        }

        private string RenderPython
        {
            get { return Environment.GetEnvironmentVariable("FLUXFORM_CHRONOTRIX_PYTHON") ?? Path.Combine(RenderRoot, "runtime", "python.exe"); }
        }

        private string RenderVisualRoot
        {
            get { return Environment.GetEnvironmentVariable("FLUXFORM_CHRONOTRIX_VISUAL_ROOT") ?? root; }
        }

        private string RenderQueueRoot { get { return Path.Combine(IdentityStore.StateRoot(root), "chronotrix", "jobs"); } }

        private static string RenderValue(Dictionary<string, object> row, string key)
        {
            object value;
            return row != null && row.TryGetValue(key, out value) ? Convert.ToString(value, CultureInfo.InvariantCulture) : "";
        }

        private static Dictionary<string, object> RenderChild(Dictionary<string, object> row, string key)
        {
            object value;
            return row != null && row.TryGetValue(key, out value) ? value as Dictionary<string, object> : null;
        }

        private static string RenderSelected(FluxDropdown choices)
        {
            var selected = choices.SelectedItem as RenderChoice;
            return selected == null ? null : selected.Value;
        }

        private async void EnterRenderStudio()
        {
            if (renderSurface != null)
            {
                if (renderReady && renderActiveId == null) await RenderAction(() => RenderLoadQueue());
                return;
            }
            BuildRenderSurface();
            await ConnectRenderRuntime();
        }

        private async Task ConnectRenderRuntime()
        {
            if (!File.Exists(RenderPython) || !File.Exists(Path.Combine(RenderRoot, "worker.py")))
            {
                renderStatus.Text = "Select Install Render Studio to download the local video runtime.";
                RenderButtons();
                return;
            }
            await RenderAction(async () => {
                var hello = await RenderCommand(new[] { "hello" });
                var capabilities = hello.FirstOrDefault(row => RenderValue(row, "event") == "hello");
                if (capabilities == null || RenderValue(capabilities, "protocol") != "1")
                    throw new IOException("The runtime does not support this shell. Install a matching render runtime.");
                renderSubjectSupport = RenderValue(capabilities, "subject_anchors") == "True";
                object workflowRows;
                var advertisedWorkflows = capabilities.TryGetValue("workflows", out workflowRows) ?
                    ((System.Collections.IEnumerable)workflowRows).Cast<object>().Select(item => Convert.ToString(item)).ToList() :
                    new List<string>();
                renderRestyleAdvertised = advertisedWorkflows.Contains("restyle");
                renderRestyleTransformAdvertised = advertisedWorkflows.Contains("restyle-transform");
                if (!renderRestyleAdvertised && renderRestyleChoice != null) renderWorkflow.Items.Remove(renderRestyleChoice);
                if (!renderRestyleTransformAdvertised && renderRestyleTransformChoice != null) renderWorkflow.Items.Remove(renderRestyleTransformChoice);
                var restyleInfo = RenderChild(capabilities, "restyle");
                var backends = RenderChild(restyleInfo, "backends");
                var localBackend = RenderChild(backends, "wan-vace-local");
                var cloudBackend = RenderChild(backends, "fal-ltx23-render-to-real");
                renderRestyleLocalReady = RenderValue(localBackend, "runtime_ready") == "True" && RenderValue(localBackend, "model_ready") == "True";
                renderRestyleDepthReady = RenderValue(localBackend, "depth_model_ready") == "True";
                renderRestyleCloudKey = RenderValue(cloudBackend, "key_present") == "True";
                var defaults = RenderChild(restyleInfo, "default_config");
                if (defaults != null)
                {
                    renderRestyleBackend = RenderValue(defaults, "backend");
                    renderRestyleControl = RenderValue(defaults, "control_mode");
                    renderRestylePrompt = RenderValue(defaults, "prompt");
                    renderRestyleNegative = RenderValue(defaults, "negative_prompt");
                    decimal numeric;
                    if (decimal.TryParse(RenderValue(defaults, "transformation_strength"), NumberStyles.Number, CultureInfo.InvariantCulture, out numeric)) renderRestyleStrength = numeric;
                    if (decimal.TryParse(RenderValue(defaults, "source_adherence"), NumberStyles.Number, CultureInfo.InvariantCulture, out numeric)) renderRestyleAdherence = numeric;
                    if (decimal.TryParse(RenderValue(defaults, "guidance_scale"), NumberStyles.Number, CultureInfo.InvariantCulture, out numeric)) renderRestyleGuidance = numeric;
                    int seed;
                    if (int.TryParse(RenderValue(defaults, "seed"), NumberStyles.Integer, CultureInfo.InvariantCulture, out seed)) renderRestyleSeed = seed;
                    renderRestyleTemporalReference = RenderValue(defaults, "temporal_reference") == "True";
                    renderRestyleRestoreFirst = RenderValue(defaults, "restore_first") == "True";
                }
                if (RenderValue(capabilities, "max_quality") == "True")
                    renderQuality.Items.Add(new RenderChoice { Text = "Max quality", Value = "max-quality/1" });
                foreach (IdentityLibraryEntry item in IdentityStore.List(root).Where(item => item.Valid))
                    renderIdentity.Items.Add(new RenderChoice { Text = item.Record.Name, Value = item.Path });
                renderReady = true;
                await RenderLoadQueue();
                renderStatus.Text = "Local rendering · Source-sized BT.709 MP4 through 1080p";
            });
        }

        private void BuildRenderSurface()
        {
            var initialReference = RenderDefaultRestyleReference();
            renderRestyleReference = initialReference.Path;
            renderRestyleReferenceKind = initialReference.Kind;
            renderSurface = new PrismPanel { Padding = new Padding(Ui.S(18)), BackColor = Ui.Obsidian };
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 6, BackColor = Ui.Obsidian };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Ui.S(32)));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Ui.S(55)));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Ui.S(98)));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Ui.S(38)));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Ui.S(52)));
            var headingRow = new FluxPanel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            headingRow.Controls.Add(new Label { Text = DestRender, Font = Ui.Heading, ForeColor = Ui.Spectral,
                Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft });
            renderSetup = RenderButton("Install Render Studio", InstallRenderRuntime, 196);
            renderSetup.Dock = DockStyle.Right;
            renderSetup.Visible = Environment.GetEnvironmentVariable("FLUXFORM_CHRONOTRIX_ROOT") == null &&
                Environment.GetEnvironmentVariable("FLUXFORM_CHRONOTRIX_PYTHON") == null;
            headingRow.Controls.Add(renderSetup);
            renderSetup.BringToFront();
            layout.Controls.Add(headingRow, 0, 0);
            var sourceRow = new TableLayoutPanel { ColumnCount = 4, Dock = DockStyle.Fill, Margin = Padding.Empty };
            sourceRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.S(166)));
            sourceRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            sourceRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.S(132)));
            sourceRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.S(158)));
            sourceRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            renderImport = RenderButton("Import video", async () => await RenderPickSource(), 158);
            sourceRow.Controls.Add(renderImport, 0, 0);
            renderSourceLabel = new Label { Text = "Choose a local video", AutoEllipsis = true, Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleLeft, ForeColor = Ui.Muted, Font = Ui.Body };
            sourceRow.Controls.Add(renderSourceLabel, 1, 0);
            renderRestyleSettings = RenderButton("Restyle settings", RenderEditRestyleSettings, 124);
            sourceRow.Controls.Add(renderRestyleSettings, 2, 0);
            renderSubjects = RenderButton("Select subject", RenderPickSubjects, 148);
            sourceRow.Controls.Add(renderSubjects, 3, 0);
            sourceRow.AllowDrop = renderSourceLabel.AllowDrop = true;
            foreach (Control drop in new Control[] { sourceRow, renderSourceLabel })
            {
                drop.DragEnter += (s, e) => { if (renderReady && !renderBusy && e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
                drop.DragDrop += async (s, e) => {
                    var paths = e.Data.GetData(DataFormats.FileDrop) as string[];
                    if (renderReady && paths != null && paths.Length == 1) await RenderImportSource(paths[0]);
                };
            }
            layout.Controls.Add(sourceRow, 0, 1);

            var settings = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 2, Margin = Padding.Empty };
            settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
            settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35));
            settings.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 30));
            settings.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            settings.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            renderWorkflow = RenderAddChoice(settings, "Workflow", 0, 0);
            renderWorkflow.PopupMinimumWidth = Ui.S(390);
            renderVideo = RenderAddChoice(settings, "Video stream", 1, 0);
            renderVideo.PlaceholderText = "Import a video first";
            renderVideo.SelectedIndexChanged += (s, e) => {
                renderAnchors.Clear();
                renderAnchorBytes = renderAnchorModified = null;
                RenderButtons();
            };
            renderIdentity = RenderAddChoice(settings, "Identity", 0, 1);
            renderAudio = RenderAddChoice(settings, "Audio stream", 1, 1);
            renderAudio.PlaceholderText = "Import a video first";
            renderQuality = RenderAddChoice(settings, "Quality", 2, 0);
            renderQuality.Items.Add(new RenderChoice { Text = "Standard", Value = "refine-dev/1" });
            renderQuality.SelectedIndex = 0;
            renderQualityNote = new Label { Dock = DockStyle.Fill, Font = Ui.Body, ForeColor = Ui.Muted,
                TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 0, Ui.S(9), 0) };
            settings.Controls.Add(renderQualityNote, 2, 1);
            renderRestyleChoice = new RenderChoice { Text = "Hyper-Realistic Restyle · generative", Value = "restyle" };
            renderRestyleTransformChoice = new RenderChoice { Text = "Transform + Hyper-Realistic · face-safe chain", Value = "restyle-transform" };
            renderWorkflow.Items.AddRange(new object[] {
                new RenderChoice { Text = "Restore · conservative detail", Value = "restore" },
                new RenderChoice { Text = "Transform · apply a saved Identity", Value = "transform" },
                renderRestyleTransformChoice,
                renderRestyleChoice,
                new RenderChoice { Text = "Bypass · media diagnostic", Value = "bypass" }
            });
            renderWorkflow.SelectedIndex = 0;
            var compose = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            compose.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0));
            compose.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var monitor = new FluxPanel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, Ui.S(14), 0) };
            var picture = new RenderPreview { Dock = DockStyle.Fill, AccessibleName = "Source frame preview" };
            var strip = new FlowLayoutPanel { Dock = DockStyle.Bottom, WrapContents = false, Height = Ui.S(40) };
            var cursor = new FluxNumberBox { Minimum = 1, Maximum = 60000, Value = 1, Width = Ui.S(78), AccessibleName = "Preview frame" };
            var stamp = new Label { AutoSize = true, ForeColor = Ui.GoldDim, Font = Ui.Small, Margin = new Padding(4, 9, 0, 0) };
            int shownFrame = 0;
            picture.Paint += delegate(object sender, PaintEventArgs e) {
                if (shownFrame == 0 || picture.Image == null || !renderSubjects.Visible) return;
                var point = renderAnchors.FirstOrDefault(a => a.Frame == shownFrame);
                if (point == null) return;
                var r = RenderImageBounds(picture.ClientSize, picture.Image.Size);
                int x = r.Left + (int)(r.Width * point.X), y = r.Top + (int)(r.Height * point.Y);
                using (var pen = new Pen(Ui.Cyan, Ui.S(2))) e.Graphics.DrawEllipse(pen, x-Ui.S(7), y-Ui.S(7), Ui.S(14), Ui.S(14));
            };
            renderWorkflow.SelectedIndexChanged += delegate { picture.Invalidate(); };
            var scrub = new System.Windows.Forms.Timer { Interval = 320 };
            CancellationTokenSource frameRequest = null;
            Action clearFrame = () => {
                scrub.Stop();
                if (frameRequest != null) frameRequest.Cancel();
                var old = picture.Image; picture.Image = null; if (old != null) old.Dispose();
            };
            Action requestFrame = () => {
                clearFrame();
                if (renderSource == null || RenderSelected(renderVideo) == null) return;
                stamp.Text = "Opening...";
                scrub.Start();
            };
            scrub.Tick += async delegate {
                scrub.Stop();
                var input = renderSource; var stream = RenderSelected(renderVideo);
                if (input == null || stream == null || closing) return;
                var token = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                frameRequest = token;
                int ordinal = (int)cursor.Value;
                try {
                    var row = (await RenderCommand(new[] { "source-frame", input, stream, ordinal.ToString(CultureInfo.InvariantCulture) }, null, token.Token)).Last();
                    if (token.IsCancellationRequested || picture.IsDisposed || input != renderSource || stream != RenderSelected(renderVideo)) return;
                    using (var bytes = new MemoryStream(Convert.FromBase64String(RenderValue(row, "image"))))
                    using (var sourceImage = Image.FromStream(bytes)) picture.Image = new Bitmap(sourceImage);
                    shownFrame = ordinal;
                    stamp.Text = Convert.ToDouble(row["time_seconds"], CultureInfo.InvariantCulture).ToString("0.000") + " s";
                }
                catch (Exception error) { if (!picture.IsDisposed && !token.IsCancellationRequested) { stamp.Text = "Unavailable"; hints.SetToolTip(stamp, error.Message); } }
                finally { if (frameRequest == token) frameRequest = null; token.Dispose(); }
            };
            strip.Controls.AddRange(new Control[] { RenderButton("Prev", () => cursor.Value = Math.Max(1, cursor.Value - 1), 60), cursor,
                RenderButton("Next", () => cursor.Value = Math.Min(60000, cursor.Value + 1), 60), stamp });
            cursor.ValueChanged += delegate { requestFrame(); };
            monitor.Controls.Add(picture); monitor.Controls.Add(strip);
            compose.Controls.Add(monitor, 0, 0); compose.Controls.Add(settings, 1, 0);
            layout.Controls.Add(compose, 0, 2);
            bool previewOnly = false;
            Action arrangeSource = null;
            var switchView = RenderButton("Preview", delegate { previewOnly = !previewOnly; arrangeSource(); }, 132);
            switchView.Name = "RenderPreviewToggle";
            switchView.Dock = DockStyle.Right;
            headingRow.Controls.Add(switchView);
            arrangeSource = () => {
                bool loaded = renderSource != null && RenderSelected(renderVideo) != null;
                bool show = loaded && renderSurface.Height >= Ui.S(550) && renderSurface.Width >= Ui.S(995);
                if (!loaded || show) previewOnly = false;
                switchView.Visible = loaded && !show;
                switchView.Text = switchView.AccessibleName = previewOnly ? "Settings" : "Preview";
                settings.Visible = !previewOnly;
                monitor.Visible = show || previewOnly;
                compose.ColumnStyles[0].SizeType = previewOnly ? SizeType.Percent : SizeType.Absolute;
                if (previewOnly) {
                    compose.ColumnStyles[0].Width = 100;
                    compose.ColumnStyles[1].Width = 0;
                    layout.RowStyles[2].Height = Math.Max(Ui.S(98), Math.Min(Ui.S(230), renderSurface.Height - Ui.S(220)));
                    return;
                }
                compose.ColumnStyles[1].Width = 100;
                compose.ColumnStyles[0].Width = show ? Math.Max(Ui.S(316), renderSurface.Width * .34f) : 0;
                layout.RowStyles[2].Height = show ? Math.Min(Ui.S(310), renderSurface.Height * .36f) : Ui.S(renderSurface.Height < Ui.S(560) ? 98 : 110);
            };
            renderShowSelection = ordinal => {
                if (ordinal > 0 && cursor.Value != ordinal) cursor.Value = ordinal;
                picture.Invalidate();
            };
            renderVideo.SelectedIndexChanged += delegate { cursor.Value = 1; arrangeSource(); requestFrame(); };
            monitor.Disposed += delegate { clearFrame(); scrub.Dispose(); };

            renderQueue = new FluxList { Dock = DockStyle.Fill, BackColor = Ui.ScarDeep, ItemHeight = Ui.S(52),
                AccessibleName = "Saved render queue", Display = item => RenderValue((Dictionary<string, object>)item, "destination") };
            renderQueueHeader = new FluxPanel { Dock = DockStyle.Top, Height = Ui.S(28), BackColor = Ui.ScarDeep,
                AccessibleName = "Export, workflow, identity, status, committed frames" };
            renderQueueHeader.Paint += (sender, e) => PaintRenderRow(e.Graphics,
                new Rectangle(0, 0, renderQueue.Visible ? renderQueue.ContentWidth : renderQueueHeader.Width, renderQueueHeader.Height), null);
            renderQueue.Resize += delegate {
                renderQueue.ItemHeight = Math.Max(Ui.S(26), Math.Min(Ui.S(52), renderQueue.ClientSize.Height));
                renderQueueHeader.Invalidate();
            };
            renderQueue.DrawItem += (sender, e) => PaintRenderRow(e.Graphics, e.Bounds, (Dictionary<string, object>)renderQueue.Items[e.Index]);
            renderQueue.SelectedIndexChanged += (sender, e) => RenderSelectionChanged();
            var queuePanel = new PrismPanel { Dock = DockStyle.Fill, BackColor = Ui.Obsidian, Material = MaterialKind.ScarGlass,
                Padding = new Padding(Ui.S(6)), Margin = new Padding(0, Ui.S(3), 0, Ui.S(6)) };
            renderQueueEmpty = new FluxPanel { BackColor = Ui.ScarDeep, Dock = DockStyle.Fill, Visible = false,
                AccessibleRole = AccessibleRole.Pane, AccessibleName = "Render queue empty. Use Import video to start." };
            renderQueueEmpty.Paint += (sender, e) => {
                var area = renderQueueEmpty.ClientRectangle;
                if (area.Width < 8 || area.Height < 8) return;
                var g = e.Graphics;
                Materials.PaintSurface(g, area, MaterialKind.ScarGlass, 209);
                int icon = Math.Max(0, Math.Min(Ui.S(64), area.Height - Ui.S(75)));
                int h = Math.Min(area.Height, Ui.S(54) + icon);
                int top = (area.Height - h) / 2;
                if (icon > Ui.S(16))
                    FluxIcons.Draw(g, FluxIcon.Output, new Rectangle((area.Width - icon) / 2, top, icon, icon),
                        Ui.Blend(Ui.Structure, Ui.Gold, .56), Math.Max(1.5f, Ui.S(2f)));
                bool compact = area.Height < Ui.S(50);
                var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
                if (!compact) TextRenderer.DrawText(g, "No exports queued", Ui.Subhead,
                    new Rectangle(0, top + icon, area.Width, Ui.S(28)), Ui.Spectral, flags);
                TextRenderer.DrawText(g, "Use Import video, choose a workflow, then select Add to queue.", compact ? Ui.Small : Ui.Body,
                    new Rectangle(0, compact ? 0 : top + icon + Ui.S(28), area.Width, compact ? area.Height : Ui.S(24)),
                    Ui.Muted, flags | TextFormatFlags.WordBreak);
            };
            queuePanel.Controls.Add(renderQueueEmpty);
            queuePanel.Controls.Add(renderQueue);
            queuePanel.Controls.Add(renderQueueHeader);
            RenderUpdateQueueEmpty();
            layout.Controls.Add(queuePanel, 0, 3);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, WrapContents = false, Margin = Padding.Empty };
            renderAdd = RenderButton("Add to queue", async () => await RenderEnqueue(), 115);
            renderRun = RenderButton("Run queue item", async () => await RenderRunSelected(), 105);
            renderPause = RenderButton("Pause", async () => await RenderSignal("pause"), 64);
            renderCancel = RenderButton("Cancel job", async () => await RenderSignal("cancel"), 84);
            renderReveal = RenderButton("Reveal", RenderRevealOutput, 67);
            renderCompare = RenderButton("Compare", RenderCompareOutput, 77);
            renderClean = RenderButton("Clear cache", async () => await RenderSignal("cleanup"), 89);
            renderImport.Icon = FluxIcon.Plus;
            renderImport.TextAlignCenteredWithIcon = true;
            renderAdd.Kind = FluxButtonKind.Primary;
            renderRun.Kind = FluxButtonKind.Accent;
            var commands = new[] { renderAdd, renderRun, renderPause, renderCancel, renderReveal, renderCompare, renderClean };
            var glyphs = new[] { FluxIcon.Output, FluxIcon.Play, FluxIcon.Pause, FluxIcon.Stop, FluxIcon.External, FluxIcon.Split, FluxIcon.Clean };
            actions.Controls.AddRange(commands);
            actions.Resize += delegate {
                int full = commands.Sum(b => TextRenderer.MeasureText(b.Text, Ui.Button).Width + Ui.S(52));
                int available = actions.ClientSize.Width;
                bool compact = available < full;
                int remaining = available;
                for (int i = 0; i < commands.Length; i++)
                {
                    var b = commands[i];
                    b.Icon = glyphs[i];
                    b.IconOnly = compact && i >= (available < Ui.S(550) ? 1 : 2);
                    int w = b.IconOnly ? Math.Min(Ui.S(44), remaining / (commands.Length - i)) :
                        TextRenderer.MeasureText(b.Text, Ui.Button).Width + Ui.S(52);
                    b.Size = new Size(Math.Max(1, w - b.Margin.Horizontal), Math.Max(1, actions.Height - Ui.S(4)));
                    remaining -= w;
                }
            };
            foreach (var b in commands) hints.SetToolTip(b, b.Text);
            layout.Controls.Add(actions, 0, 4);
            renderStatus = new Label { Text = "Checking the local runtime…", Dock = DockStyle.Fill, Font = Ui.Body,
                TextAlign = ContentAlignment.MiddleLeft, ForeColor = Ui.Muted, AccessibleName = "Render status" };
            renderStatus.Click += delegate { if (!string.IsNullOrEmpty(renderFailure)) Details("Render details", renderFailure); };
            layout.Controls.Add(renderStatus, 0, 5);
            Action applyRenderDensity = () => {
                bool compactRender = renderSurface.Height > 0 && renderSurface.Height < Ui.S(560);
                int pad = compactRender ? Ui.S(4) : Ui.S(12);
                if (renderSurface.Padding.All != pad) renderSurface.Padding = new Padding(pad);
                layout.RowStyles[0].Height = Ui.S(compactRender ? 26 : 32);
                layout.RowStyles[1].Height = Ui.S(compactRender ? 39 : 55);
                arrangeSource();
                layout.RowStyles[4].Height = Ui.S(compactRender ? 34 : 40);
                renderQueueHeader.Height = Ui.S(compactRender ? 22 : 28);
                queuePanel.Padding = new Padding(Ui.S(compactRender ? 3 : 6));
                layout.RowStyles[5].Height = Ui.S(compactRender ? 27 : 52);
            };
            renderSurface.Resize += (sender, e) => applyRenderDensity();
            applyRenderDensity();
            // Keep the opaque table inside the rounded inset, including at compact heights.
            var inset = new FluxPanel { Dock = DockStyle.Fill, Padding = new Padding(Ui.S(10), Ui.S(6), Ui.S(10), Ui.S(6)) };
            inset.Paint += (sender, e) => {
                if (inset.Width < 2 || inset.Height < 2) return;
                PrismPanel.PaintAncestorBackdrop(e.Graphics, inset);
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var path = Ui.Rounded(new Rectangle(0, 0, inset.Width - 1, inset.Height - 1), Ui.S(12)))
                {
                    Ui.FillPath(e.Graphics, path, Ui.Obsidian);
                    Ui.StrokePath(e.Graphics, path, Prism.Edge, 1f);
                }
            };
            inset.Controls.Add(layout);
            renderSurface.Controls.Add(inset);
            body.Controls.Add(renderSurface);
            RenderButtons();
        }

        private FluxButton RenderButton(string text, Action action, int width)
        {
            var button = new FluxButton { Text = text, Kind = FluxButtonKind.Secondary, Width = Ui.S(width), Height = Ui.S(32),
                Margin = new Padding(0, Ui.S(2), Ui.S(6), 0), AccessibleName = text };
            button.Click += (s, e) => action();
            return button;
        }

        private static void RenderCell(Graphics graphics, Rectangle bounds, string text, Font font, Color color)
        {
            bounds.Inflate(-Ui.S(8), 0);
            TextRenderer.DrawText(graphics, text, font, bounds, color,
                TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private void RenderUpdateQueueEmpty()
        {
            if (renderQueueEmpty == null || renderQueue == null) return;
            bool empty = renderQueue.Items.Count == 0;
            if (renderQueueEmpty.Visible != empty) renderQueueEmpty.Visible = empty;
            renderQueue.Visible = !empty;
            if (empty) renderQueueEmpty.BringToFront();
            renderQueueHeader.Invalidate();
            renderQueueEmpty.Invalidate();
        }

        internal static Color RenderTone(string state)
        {
            switch (state)
            {
                case "completed": return Ui.Success;
                case "running": return Ui.GoldDim;
                case "paused": return Ui.Warning;
                case "failed": case "canceled": return Ui.Error;
                case "queued": return Ui.Cyan;
                default: return Ui.Muted;
            }
        }

        private static void PaintRenderRow(Graphics g, Rectangle bounds, Dictionary<string, object> job)
        {
            bool header = job == null, narrow = bounds.Width < Ui.S(770);
            int frames = Ui.S(narrow ? 82 : 116);
            int chip = Ui.S(105);
            int workflow = Math.Min(Ui.S(212), bounds.Width / 4);
            int identity = narrow ? 0 : Math.Min(Ui.S(220), bounds.Width / 5);
            int name = Math.Max(1, bounds.Width - frames - chip - workflow - identity - Ui.S(16));
            int x = bounds.Left + Ui.S(8);
            Action<int, string, Font, Color> cell = (width, text, font, color) => {
                RenderCell(g, new Rectangle(x, bounds.Top, width, bounds.Height), text, font, color);
                x += width;
            };
            if (header)
            {
                cell(name, "Export", Ui.SmallStrong, Ui.Muted);
                cell(workflow, narrow ? "Workflow / identity" : "Workflow", Ui.SmallStrong, Ui.Muted);
                if (!narrow) cell(identity, "Identity", Ui.SmallStrong, Ui.Muted);
                cell(chip, "Status", Ui.SmallStrong, Ui.Muted);
                cell(frames, narrow ? "Frames" : "Committed", Ui.SmallStrong, Ui.Muted);
                return;
            }
            cell(name, Path.GetFileName(RenderValue(job, "destination")), Ui.BodyStrong, Ui.Spectral);
            string label = RenderValue(job, "workflow");
            string person = RenderValue(job, "display_identity");
            if (string.IsNullOrEmpty(person)) person = "—";
            if (narrow && bounds.Height < Ui.S(42))
                cell(workflow, person == "—" ? label : label + " · " + person, Ui.Small, Ui.Spectral);
            else if (narrow)
            {
                int half = bounds.Height / 2;
                RenderCell(g, new Rectangle(x, bounds.Top, workflow, half), label, Ui.SmallStrong, Ui.Spectral);
                RenderCell(g, new Rectangle(x, bounds.Top + half, workflow, half), person, Ui.Small, Ui.Muted);
                x += workflow;
            }
            else
            {
                cell(workflow, label, Ui.Body, Ui.Spectral);
                cell(identity, person, Ui.Body, Ui.Muted);
            }
            string state = RenderValue(job, "state");
            Color tone = RenderTone(state);
            int pillHeight = Math.Min(Ui.S(24), bounds.Height - Ui.S(6));
            var pill = new Rectangle(x + Ui.S(4), bounds.Top + (bounds.Height - pillHeight) / 2, chip - Ui.S(12), pillHeight);
            using (var path = Ui.Rounded(pill, pill.Height / 2))
            {
                Ui.FillPath(g, path, Ui.Blend(Ui.ScarDeep, tone, .09));
                Ui.StrokePath(g, path, Ui.Blend(Ui.Structure, tone, .42), 1);
            }
            TextRenderer.DrawText(g, state, Ui.SmallStrong, pill, tone, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            x += chip;
            cell(frames, RenderValue(job, "committed"), Ui.BodyStrong, Ui.Spectral);
        }

        private static string RenderNormalizeReferenceToken(string value)
        {
            var normalized = new StringBuilder();
            foreach (char character in value)
                if (char.IsLetterOrDigit(character)) normalized.Append(char.ToLowerInvariant(character));
            return normalized.ToString();
        }

        private static bool RenderIsReferenceImage(string path)
        {
            string extension = Path.GetExtension(path);
            foreach (string supported in RenderRestyleReferenceExtensions)
                if (string.Equals(extension, supported, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        private static int RenderFirstFrameAnchorRank(string suffix)
        {
            if (suffix.IndexOf("firstframeanchor", StringComparison.Ordinal) >= 0) return 0;
            if (suffix.IndexOf("firstframe", StringComparison.Ordinal) >= 0) return 1;
            if (suffix.IndexOf("frameanchor", StringComparison.Ordinal) >= 0) return 2;
            if (suffix.IndexOf("realismreference", StringComparison.Ordinal) >= 0) return 3;
            if (suffix.IndexOf("reference", StringComparison.Ordinal) >= 0) return 4;
            if (suffix.IndexOf("anchor", StringComparison.Ordinal) >= 0) return 5;
            return int.MaxValue;
        }

        private static string RenderFindFirstFrameAnchor(string input)
        {
            try
            {
                string full = Path.GetFullPath(input);
                string directory = Path.GetDirectoryName(full);
                string stem = RenderNormalizeReferenceToken(Path.GetFileNameWithoutExtension(full));
                if (string.IsNullOrEmpty(directory) || stem.Length == 0 || !Directory.Exists(directory)) return null;
                string best = null;
                int bestRank = int.MaxValue, bestLength = int.MaxValue;
                foreach (string candidate in Directory.GetFiles(directory))
                {
                    if (!RenderIsReferenceImage(candidate)) continue;
                    string name = RenderNormalizeReferenceToken(Path.GetFileNameWithoutExtension(candidate));
                    if (!name.StartsWith(stem, StringComparison.Ordinal)) continue;
                    int rank = RenderFirstFrameAnchorRank(name.Substring(stem.Length));
                    if (rank == int.MaxValue) continue;
                    if (rank < bestRank || rank == bestRank && (name.Length < bestLength ||
                        name.Length == bestLength && string.Compare(candidate, best, StringComparison.OrdinalIgnoreCase) < 0))
                    {
                        best = candidate;
                        bestRank = rank;
                        bestLength = name.Length;
                    }
                }
                return best;
            }
            catch (Exception) { return null; }
        }

        private RenderReferenceSelection RenderDefaultRestyleReference()
        {
            string settings = Path.Combine(IdentityStore.StateRoot(root), "settings");
            foreach (string stem in RenderRestyleUserReferenceStems)
                foreach (string extension in RenderRestyleReferenceExtensions)
                {
                    string candidate = Path.Combine(settings, stem + extension);
                    if (File.Exists(candidate) && new FileInfo(candidate).Length != 0)
                        return new RenderReferenceSelection(candidate, "user-default");
                }
            return new RenderReferenceSelection(null, "generate");
        }

        private RenderReferenceSelection RenderAutomaticRestyleReference(string input)
        {
            if (!string.IsNullOrEmpty(input))
            {
                string anchor = RenderFindFirstFrameAnchor(input);
                if (anchor != null) return new RenderReferenceSelection(anchor, "first-frame-anchor");
            }
            return RenderDefaultRestyleReference();
        }

        private void RenderApplyAutomaticRestyleReference(string input)
        {
            if (renderRestyleReferenceKind == "manual" || renderRestyleReferenceKind == "cleared") return;
            var selection = RenderAutomaticRestyleReference(input);
            renderRestyleReference = selection.Path;
            renderRestyleReferenceKind = selection.Kind;
        }

        private static string RenderRestyleReferenceText(string kind, string path)
        {
            if (kind == "generate") return "Generate reference image from the source video";
            if (string.IsNullOrEmpty(path)) return "Reference image generated at render time";
            string label = "Custom reference image";
            if (kind == "first-frame-anchor") label = "Reference image from video folder";
            else if (kind == "user-default") label = "Default reference image";
            else if (kind == "built-in-default") label = "Built-in reference image (generic fallback)";
            return label + " · " + path;
        }

        private string RenderRestyleProblem()
        {
            if (!renderRestyleAdvertised) return "This render runtime does not advertise Hyper-Realistic Restyle.";
            if (renderRestyleBackend == "fal-ltx23-render-to-real")
            {
                if (!renderRestyleCloudKey) return "Cloud backend selected · FAL_KEY is not configured.";
                if (!renderRestyleCloudConsent || !renderRestyleCloudCost)
                    return "Cloud backend requires explicit upload and per-job cost authorization.";
                return null;
            }
            if (!renderRestyleLocalReady) return "Local Wan VACE model is not installed. Run worker.py acquire-restyle.";
            if (renderRestyleControl == "depth" && !renderRestyleDepthReady)
                return "Depth control model is not installed. Run worker.py acquire-restyle.";
            return null;
        }

        private void RenderEditRestyleSettings()
        {
            using (var dialog = new FluxWindow { Text = "Hyper-Realistic Restyle settings", Size = new Size(Ui.S(806), Ui.S(708)),
                MinimumSize = new Size(Ui.S(740), Ui.S(664)), StartPosition = FormStartPosition.CenterParent,
                BackColor = Ui.Obsidian, ForeColor = Ui.Spectral, ShowInTaskbar = false })
            {
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 9,
                    Padding = new Padding(Ui.S(12)), BackColor = Ui.Obsidian };
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Ui.S(62)));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Ui.S(62)));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Ui.S(62)));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 42));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 36));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Ui.S(88)));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Ui.S(48)));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Ui.S(58)));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, Ui.S(48)));
                Func<string, Label> caption = text => new Label { Text = text, Dock = DockStyle.Top, Height = Ui.S(17),
                    Font = Ui.SmallStrong, ForeColor = Ui.Muted };
                Func<Control, Panel> wrap = control => {
                    var panel = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, Ui.S(8), Ui.S(2)) };
                    control.Dock = DockStyle.Bottom;
                    panel.Controls.Add(control);
                    return panel;
                };

                var backend = new FluxDropdown { AccessibleName = "Restyle backend" };
                backend.Items.AddRange(new object[] {
                    new RenderChoice { Text = "Local Wan2.1 VACE · private · offline", Value = "wan-vace-local" },
                    new RenderChoice { Text = "fal.ai LTX 2.3 render-to-real · cloud · paid", Value = "fal-ltx23-render-to-real" }
                });
                backend.SelectedIndex = renderRestyleBackend == "fal-ltx23-render-to-real" ? 1 : 0;
                var controlMode = new FluxDropdown { AccessibleName = "Source adherence control" };
                controlMode.Items.AddRange(new object[] {
                    new RenderChoice { Text = "Luminance structure · balanced fidelity", Value = "gray" },
                    new RenderChoice { Text = "Depth geometry · experimental", Value = "depth" }
                });
                controlMode.SelectedIndex = renderRestyleControl == "depth" ? 1 : 0;
                var firstRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
                firstRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
                firstRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
                firstRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                var backendPanel = wrap(backend); backendPanel.Controls.Add(caption("Backend"));
                var controlPanel = wrap(controlMode); controlPanel.Controls.Add(caption("Motion/scene control"));
                firstRow.Controls.Add(backendPanel, 0, 0);
                firstRow.Controls.Add(controlPanel, 1, 0);
                layout.Controls.Add(firstRow, 0, 0);

                Func<string, decimal, decimal, decimal, decimal, Panel> numberPanel = (text, value, minimum, maximum, increment) => {
                    var number = new FluxNumberBox { Minimum = minimum, Maximum = maximum, Value = value, Increment = increment,
                        DecimalPlaces = increment < 1m ? 2 : 0, Width = Ui.S(110), AccessibleName = text,
                        BackColor = Ui.Carbon, ForeColor = Ui.Spectral, Font = Ui.Body };
                    var panel = wrap(number);
                    panel.Controls.Add(caption(text));
                    panel.Tag = number;
                    return panel;
                };
                var secondRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
                secondRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
                secondRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
                secondRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                var strengthPanel = numberPanel("Transformation strength (0–1)", renderRestyleStrength, 0m, 1m, .05m);
                var adherencePanel = numberPanel("Source adherence / motion fidelity (0–1)", renderRestyleAdherence, 0m, 1m, .05m);
                secondRow.Controls.Add(strengthPanel, 0, 0);
                secondRow.Controls.Add(adherencePanel, 1, 0);
                layout.Controls.Add(secondRow, 0, 1);

                var thirdRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3 };
                thirdRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34));
                thirdRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
                thirdRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33));
                thirdRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                var seedPanel = numberPanel("Seed", renderRestyleSeed, 0m, 2147483647m, 1m);
                var stepsPanel = numberPanel("Steps (0 = quality default)", renderRestyleSteps, 0m, 100m, 1m);
                var guidancePanel = numberPanel("Guidance", renderRestyleGuidance, 1m, 20m, .5m);
                thirdRow.Controls.Add(seedPanel, 0, 0);
                thirdRow.Controls.Add(stepsPanel, 1, 0);
                thirdRow.Controls.Add(guidancePanel, 2, 0);
                layout.Controls.Add(thirdRow, 0, 2);

                var promptPanel = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, Ui.S(4)) };
                var prompt = new FluxTextBox { Multiline = true, Dock = DockStyle.Fill,
                    Text = renderRestylePrompt, BackColor = Ui.Carbon, ForeColor = Ui.Spectral, Font = Ui.Body,
                    BorderStyle = BorderStyle.None, AccessibleName = "Positive restyle prompt" };
                promptPanel.Controls.Add(new FluxInputWell(prompt) { Dock = DockStyle.Fill });
                promptPanel.Controls.Add(caption("Positive prompt"));
                layout.Controls.Add(promptPanel, 0, 3);
                var negativePanel = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, 0, Ui.S(4)) };
                var negative = new FluxTextBox { Multiline = true, Dock = DockStyle.Fill,
                    Text = renderRestyleNegative, BackColor = Ui.Carbon, ForeColor = Ui.Spectral, Font = Ui.Body,
                    BorderStyle = BorderStyle.None, AccessibleName = "Negative restyle prompt" };
                negativePanel.Controls.Add(new FluxInputWell(negative) { Dock = DockStyle.Fill });
                negativePanel.Controls.Add(caption("Negative prompt"));
                layout.Controls.Add(negativePanel, 0, 4);

                var options = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2, Margin = Padding.Empty };
                options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 55));
                options.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 45));
                options.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
                options.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
                var restoreFirst = new FluxToggleRow { Text = "Restore/denoise input before restyle", Checked = renderRestyleRestoreFirst,
                    Dock = DockStyle.Fill, Font = Ui.Body, ForeColor = Ui.Spectral, AccessibleName = "Restore before restyle" };
                var temporal = new FluxToggleRow { Text = "Frame consistency", Checked = renderRestyleTemporalReference,
                    Dock = DockStyle.Fill, Font = Ui.Body, ForeColor = Ui.Spectral, AccessibleName = "Frame consistency" };
                var cloudUpload = new FluxToggleRow { Text = "I authorize uploading this video and reference images to fal.ai", Checked = renderRestyleCloudConsent,
                    Dock = DockStyle.Fill, Font = Ui.Body, ForeColor = Ui.Spectral, AccessibleName = "Authorize cloud video upload" };
                var cloudCost = new FluxToggleRow { Text = "I authorize per-job cloud charges", Checked = renderRestyleCloudCost,
                    Dock = DockStyle.Fill, Font = Ui.Body, ForeColor = Ui.Spectral, AccessibleName = "Authorize cloud charges" };
                hints.SetToolTip(temporal, "Guide the next generated chunk with the previous frame to reduce visual jumps.");
                options.Controls.AddRange(new Control[] { restoreFirst, temporal, cloudUpload, cloudCost });
                layout.Controls.Add(options, 0, 5);

                var referenceRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4 };
                referenceRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                referenceRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.S(68)));
                referenceRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.S(105)));
                referenceRow.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, Ui.S(80)));
                referenceRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                var referenceLabel = new Label { Text = RenderRestyleReferenceText(renderRestyleReferenceKind, renderRestyleReference),
                    AutoEllipsis = true, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft,
                    Font = Ui.Body, ForeColor = Ui.Muted, AccessibleName = "Realism reference selection" };
                string chosenReference = renderRestyleReference, chosenKind = renderRestyleReferenceKind;
                var thumb = new RenderPreview { Dock = DockStyle.Left, Width = Ui.S(56), AccessibleName = "Reference image" };
                var referenceHost = new FluxPanel { Dock = DockStyle.Fill };
                referenceHost.Controls.Add(referenceLabel);
                referenceHost.Controls.Add(thumb);
                Action showReference = () => {
                    if (thumb.Image != null) { thumb.Image.Dispose(); thumb.Image = null; }
                    thumb.Visible = false;
                    if (!File.Exists(chosenReference)) return;
                    try
                    {
                        using (var file = File.OpenRead(chosenReference))
                        using (var image = Image.FromStream(file))
                            thumb.Image = new Bitmap(image, new Size(Math.Max(1, image.Width * 72 / Math.Max(image.Width, image.Height)), Math.Max(1, image.Height * 72 / Math.Max(image.Width, image.Height))));
                        thumb.Visible = true;
                    }
                    catch (Exception ex) { if (!(ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is OutOfMemoryException)) throw; }
                };
                thumb.Disposed += delegate { if (thumb.Image != null) thumb.Image.Dispose(); };
                referenceLabel.TextChanged += delegate { showReference(); };
                showReference();
                referenceRow.Controls.Add(referenceHost, 0, 0);
                referenceRow.Controls.Add(RenderButton("Auto", () => {
                    var automatic = RenderAutomaticRestyleReference(renderSource);
                    chosenReference = automatic.Path;
                    chosenKind = automatic.Kind;
                    referenceLabel.Text = RenderRestyleReferenceText(chosenKind, chosenReference);
                }, 58), 1, 0);
                referenceRow.Controls.Add(RenderButton("Browse…", () => {
                    using (var pick = new FluxPathDialog(FluxPathDialog.Purpose.Open) { Filter = "Images (*.png;*.jpg;*.jpeg;*.webp)|*.png;*.jpg;*.jpeg;*.webp",
                        Title = "Choose realism reference image" })
                        if (pick.ShowDialog(dialog) == DialogResult.OK)
                        {
                            chosenReference = pick.FileName;
                            chosenKind = "manual";
                            referenceLabel.Text = RenderRestyleReferenceText(chosenKind, chosenReference);
                        }
                }, 95), 2, 0);
                referenceRow.Controls.Add(RenderButton("Clear", () => {
                    chosenReference = null;
                    chosenKind = "cleared";
                    referenceLabel.Text = RenderRestyleReferenceText(chosenKind, chosenReference);
                }, 70), 3, 0);
                layout.Controls.Add(referenceRow, 0, 6);

                var warning = new Label { Dock = DockStyle.Fill, Font = Ui.Body, ForeColor = Ui.Muted,
                    TextAlign = ContentAlignment.MiddleLeft,
                    Text = "Reference image priority: <video>-first-frame.png beside the source, then settings/restyle-realism-reference.png, otherwise a reference image is generated automatically once per job. Cloud is optional, paid, and never falls back silently." };
                layout.Controls.Add(warning, 0, 7);

                var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false };
                buttons.Controls.Add(RenderButton("Use settings", () => {
                    if (string.IsNullOrWhiteSpace(prompt.Text) || string.IsNullOrWhiteSpace(negative.Text))
                    {
                        warning.Text = "Prompt and negative prompt must not be empty.";
                        return;
                    }
                    renderRestyleBackend = RenderSelected(backend);
                    renderRestyleControl = RenderSelected(controlMode);
                    renderRestyleStrength = ((FluxNumberBox)strengthPanel.Tag).Value;
                    renderRestyleAdherence = ((FluxNumberBox)adherencePanel.Tag).Value;
                    renderRestyleSeed = (int)((FluxNumberBox)seedPanel.Tag).Value;
                    renderRestyleSteps = (int)((FluxNumberBox)stepsPanel.Tag).Value;
                    renderRestyleGuidance = ((FluxNumberBox)guidancePanel.Tag).Value;
                    renderRestylePrompt = string.Join(" ", prompt.Text.Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries));
                    renderRestyleNegative = string.Join(" ", negative.Text.Split(new[] { ' ', '\r', '\n', '\t' }, StringSplitOptions.RemoveEmptyEntries));
                    renderRestyleReference = chosenReference;
                    renderRestyleReferenceKind = chosenKind;
                    renderRestyleRestoreFirst = restoreFirst.Checked;
                    renderRestyleTemporalReference = temporal.Checked;
                    renderRestyleCloudConsent = cloudUpload.Checked;
                    renderRestyleCloudCost = cloudCost.Checked;
                    dialog.Close();
                }, 105));
                buttons.Controls.Add(RenderButton("Cancel", () => dialog.Close(), 72));
                ((FluxButton)buttons.Controls[0]).Kind = FluxButtonKind.Primary;
                layout.Controls.Add(buttons, 0, 8);
                dialog.Controls.Add(layout);
                dialog.ShowDialog(this);
            }
            RenderButtons();
        }

        private FluxDropdown RenderAddChoice(TableLayoutPanel parent, string caption, int column, int row)
        {
            var panel = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0, 0, Ui.S(9), Ui.S(3)) };
            var label = new Label { Text = caption, Dock = DockStyle.Top, Height = Ui.S(18), Font = Ui.SmallStrong, ForeColor = Ui.Muted };
            var box = new FluxDropdown { AccessibleName = caption, Dock = DockStyle.Top };
            box.SelectedIndexChanged += (sender, e) => RenderButtons();
            panel.Controls.Add(box);
            panel.Controls.Add(label);
            parent.Controls.Add(panel, column, row);
            return box;
        }

        private Dictionary<string, object> RenderSelectedJob
        {
            get { return renderQueue.SelectedItem as Dictionary<string, object>; }
        }

        private void RenderButtons()
        {
            if (renderSetup != null)
            {
                renderSetup.Enabled = !renderBusy && !renderInstalling && renderActiveId == null;
                renderSetup.AccessibleName = renderSetup.Text = renderInstalling ? "Installing..." :
                    File.Exists(RenderPython) ? "Repair Render Studio" : "Install Render Studio";
            }
            if (renderAdd == null) return;
            var job = RenderSelectedJob;
            string phase = job == null ? "" : RenderValue(job, "state");
            string workflow = RenderSelected(renderWorkflow);
            bool transform = workflow == "transform" || workflow == "restyle-transform";
            bool restyle = workflow == "restyle" || workflow == "restyle-transform";
            bool chain = workflow == "restyle-transform";
            bool max = RenderSelected(renderQuality) == "max-quality/1";
            renderIdentity.Enabled = renderReady && transform && !renderBusy;
            renderImport.Enabled = renderReady && !renderBusy;
            renderImport.Text = renderSource == null ? "Import video" : "Import another";
            renderVideo.Enabled = renderReady && !renderBusy && renderVideo.Items.Count != 0;
            renderAudio.Enabled = renderReady && !renderBusy && renderSource != null && renderAudio.Items.Count != 0;
            renderQuality.Enabled = renderReady && !renderBusy;
            if (restyle)
            {
                string chainPrefix = chain ? "Restyle first, Transform last · " : "";
                string problem = RenderRestyleProblem();
                if (problem != null) renderQualityNote.Text = problem;
                else if (renderRestyleBackend == "fal-ltx23-render-to-real")
                    renderQualityNote.Text = chainPrefix + (max ? "Cloud 720p · strong-v2 · detail refine · 30 steps" : "Cloud 480p · strong · 15 steps");
                else
                {
                    int steps = renderRestyleSteps > 0 ? renderRestyleSteps : max ? 50 : 30;
                    renderQualityNote.Text = chainPrefix + "Local · " + steps.ToString(CultureInfo.InvariantCulture) + " steps · " +
                        (max ? "higher internal resolution" : "lower internal resolution");
                }
            }
            else renderQualityNote.Text = max ? (RenderSelected(renderWorkflow) == "restore" ?
                "Fine-detail cleanup · slower export" : "Finer compression · slower export") : "Source size · H.264 MP4";
            renderRestyleSettings.Visible = restyle;
            renderRestyleSettings.Enabled = renderReady && restyle && !renderBusy;
            renderSubjects.Visible = transform && renderSubjectSupport;
            renderSubjects.Enabled = renderReady && renderSource != null && RenderSelected(renderVideo) != null && !renderBusy;
            renderImport.Text = renderSource == null ? "Import video" : "Import another";
            renderSubjects.Text = renderAnchors.Count == 0 ? "Select subject" :
                renderAnchors.Count == 1 ? "Edit selection" : renderAnchors.Count.ToString(CultureInfo.InvariantCulture) + " selections";
            renderSubjects.AccessibleName = renderSubjects.Text;
            renderAdd.Enabled = renderReady && !renderBusy && renderSource != null &&
                RenderSelected(renderVideo) != null && RenderSelected(renderAudio) != null &&
                (!transform || RenderSelected(renderIdentity) != null) && (!restyle || RenderRestyleProblem() == null);
            bool resumable = phase == "queued" || phase == "paused" || phase == "interrupted" || phase == "failed";
            bool running = phase == "analyzing" || phase == "running" || phase == "finalizing";
            string runText = phase == "paused" || phase == "interrupted" ? "Resume" : phase == "failed" ? "Retry" : "Run selected";
            if (renderRun.Text != runText) { renderRun.Text = renderRun.AccessibleName = runText; hints.SetToolTip(renderRun, runText); }
            renderRun.Enabled = renderReady && !renderBusy && renderActiveId == null && resumable;
            renderPause.Enabled = renderReady && running;
            renderCancel.Enabled = renderReady && (running || resumable);
            renderReveal.Enabled = phase == "completed";
            renderCompare.Enabled = renderReady && phase == "completed";
            renderClean.Enabled = renderReady && (phase == "completed" || phase == "canceled") &&
                RenderValue(job, "cache_cleared") != "True";
        }

        private string renderFailure;
        private static string RenderRecovery(string error)
        {
            string t = error.ToLowerInvariant();
            string action = t.Contains("timestamp") || t.Contains("pts") ? "Source timing error. Remux the clip and import it again." :
                t.Contains("space") || t.Contains("disk") ? "Storage error. Check free space and destination access." :
                t.Contains("subject") || t.Contains("ambiguous") ? "Subject unclear. Check the face selection and queue a new job." :
                t.Contains("cache") || t.Contains("fingerprint") ? "Incompatible cache. Queue a new export with this runtime." :
                t.Contains("stream") || t.Contains("codec") ? "Unsupported media. Choose a compatible stream." :
                t.Contains("memory") || t.Contains("cuda") ? "Processing error. Free GPU memory before retrying." :
                t.Contains("model") || t.Contains("missing") ? "Missing assets. Check source files and model availability." :
                "Render failed. Review details before retrying.";
            return action;
        }

        private void RenderSelectionChanged()
        {
            var job = RenderSelectedJob;
            if (job != null)
            {
                string error = RenderValue(job, "error");
                string status = RenderValue(job, "state");
                var proof = job.ContainsKey("verification") ? job["verification"] as Dictionary<string, object> : null;
                renderFailure = error;
                renderStatus.Cursor = error != "" ? Cursors.Hand : Cursors.Default;
                hints.SetToolTip(renderStatus, error != "" ? "Show failure details" : RenderValue(job, "destination"));
                renderStatus.ForeColor = error != "" ? Ui.Warning : Ui.Muted;
                renderStatus.Text = error != "" ? RenderRecovery(error) + "  Details..." : status + " · " + RenderValue(job, "committed") + " saved frames";
                if (error == "" && RenderValue(job, "preset") == "max-quality/1") renderStatus.Text += " · Max quality";
                if (proof != null && proof.ContainsKey("unmodified_frames"))
                    renderStatus.Text += " · " + RenderValue(proof, "unmodified_frames") + " frames without a verified face replacement. Review the export.";
                var events = RenderChild(proof, "subject_events");
                if (events != null)
                {
                    Func<string, int> count = key => {
                        var list = events.ContainsKey(key) ? events[key] as System.Collections.ICollection : null;
                        return list == null ? 0 : list.Count;
                    };
                    if (count("reacquired") > 0) renderStatus.Text += " · Subject re-acquired automatically " + count("reacquired") + "×";
                    if (count("drifted") > 0) renderStatus.Text += " · Tracking drifted " + count("drifted") + "× and was repaired";
                    if (count("review_spans") > 0) renderStatus.Text += " · " + count("review_spans") + " uncertain span(s) need review";
                }
            }
            RenderButtons();
        }

        private async Task RenderAction(Func<Task> action)
        {
            if (renderBusy) return;
            renderBusy = true;
            RenderButtons();
            try { await action(); }
            catch (Exception error) { if (!closing) renderStatus.Text = error.Message; }
            finally { renderBusy = false; if (!closing) RenderButtons(); }
        }

        private Task<List<Dictionary<string, object>>> RenderCommand(string[] args, Action<Dictionary<string, object>> progress = null,
            CancellationToken cancellation = default(CancellationToken))
        {
            string script = Path.Combine(RenderRoot, "worker.py");
            string interpreter = RenderPython;
            return Task.Run(() => {
                var rows = new List<Dictionary<string, object>>();
                var serializer = new JavaScriptSerializer { MaxJsonLength = 262144 };
                using (var process = new Process { StartInfo = new ProcessStartInfo {
                    FileName = interpreter, Arguments = Engine.Join(new[] { "-I", "-B", "-u", script }.Concat(args).ToArray()),
                    WorkingDirectory = RenderRoot, UseShellExecute = false, CreateNoWindow = true,
                    RedirectStandardOutput = true, RedirectStandardError = true } })
                {
                    process.ErrorDataReceived += (s, e) => { };
                    process.Start();
                    using (cancellation.Register(() => {
                        try { if (!process.HasExited) process.Kill(); }
                        catch (InvalidOperationException) { }
                        catch (System.ComponentModel.Win32Exception) { }
                    }))
                    {
                        process.BeginErrorReadLine();
                        for (string line; (line = process.StandardOutput.ReadLine()) != null; )
                        {
                            var row = serializer.Deserialize<Dictionary<string, object>>(line);
                            if (RenderValue(row, "protocol") != "1") throw new IOException("render runtime protocol mismatch.");
                            if (progress != null) progress(row);
                            if (rows.Count == 100) rows.RemoveAt(0);
                            rows.Add(row);
                        }
                        process.WaitForExit();
                        cancellation.ThrowIfCancellationRequested();
                    }
                    if (process.ExitCode != 0)
                    {
                        var problem = rows.LastOrDefault(row => RenderValue(row, "event") == "error");
                        throw new IOException(problem == null ? "render stopped unexpectedly. Check the runtime and reopen the queue." : RenderValue(problem, "detail"));
                    }
                }
                return rows;
            });
        }

        private async Task RenderPickSource()
        {
            using (var dialog = new FluxPathDialog(FluxPathDialog.Purpose.Open) { Filter = "Video (*.mp4;*.mov;*.mkv;*.webm)|*.mp4;*.mov;*.mkv;*.webm", Title = "Import local video" })
                if (dialog.ShowDialog(this) == DialogResult.OK) await RenderImportSource(dialog.FileName);
        }

        private Task RenderImportSource(string input)
        {
            return RenderAction(async () => {
                renderSource = null;
                renderVideo.Items.Clear();
                renderAudio.Items.Clear();
                renderVideo.SelectedItem = null;
                renderAudio.SelectedItem = null;
                renderVideo.PlaceholderText = "Checking video stream...";
                renderAudio.PlaceholderText = "Checking audio stream...";
                renderVideo.Invalidate();
                renderAudio.Invalidate();
                renderSourceLabel.Text = "Checking " + Path.GetFileName(input);
                renderSourceLabel.ForeColor = Ui.Muted;
                hints.SetToolTip(renderSourceLabel, input);
                hints.SetToolTip(renderVideo, "Checking video stream compatibility.");
                Dictionary<string, object> row;
                try { row = (await RenderCommand(new[] { "probe", input })).Last(); }
                catch (Exception error)
                {
                    RenderShowUnsupportedSource(input, error.Message);
                    throw;
                }
                var streams = (System.Collections.IEnumerable)row["streams"];
                int audioCount = 0, defaultAudio = -1;
                string unsupportedVideo = null;
                foreach (Dictionary<string, object> stream in streams)
                {
                    string index = RenderValue(stream, "index"), codec = RenderValue(stream, "codec");
                    if (RenderValue(stream, "kind") == "video" && !(bool)stream["attached"])
                    {
                        string unsupported = RenderValue(stream, "unsupported");
                        if (unsupported == "") renderVideo.Items.Add(new RenderChoice { Value = index, Text = index + " · " + codec + " · " +
                            RenderValue(stream, "width") + "×" + RenderValue(stream, "height") });
                        else if (unsupportedVideo == null) unsupportedVideo = unsupported;
                    }
                    else if (RenderValue(stream, "kind") == "audio")
                    {
                        audioCount++;
                        if ((bool)stream["copy_supported"])
                        {
                            if (defaultAudio < 0 && RenderValue(stream, "default") == "True") defaultAudio = renderAudio.Items.Count;
                            renderAudio.Items.Add(new RenderChoice { Value = index, Text = index + " · " + codec + " · " + RenderValue(stream, "language") });
                        }
                    }
                }
                renderSourceLabel.Text = Path.GetFileName(input);
                renderSource = renderVideo.Items.Count != 0 ? input : null;
                if (renderSource == null)
                {
                    string problem = unsupportedVideo ?? "The file has no supported video stream.";
                    RenderShowUnsupportedSource(input, problem);
                    throw new IOException(problem);
                }
                renderVideo.PlaceholderText = "Choose a supported video stream";
                renderAudio.PlaceholderText = "Choose an audio stream";
                hints.SetToolTip(renderVideo, "Choose which supported video stream to render.");
                RenderApplyAutomaticRestyleReference(input);
                int copyCount = renderAudio.Items.Count;
                renderAudio.Items.Add(new RenderChoice { Value = "silent", Text = "Export without audio" });
                renderVideo.SelectedIndex = 0;
                if (audioCount == 0 || copyCount != 0) renderAudio.SelectedIndex = Math.Max(0, defaultAudio);
                renderStatus.Text = renderAudio.SelectedIndex < 0 ?
                    "This audio cannot be copied to MP4. Choose another source or select Export without audio." :
                    audioCount > 1 ? "A compatible audio track is selected. Change it in Audio stream if needed." :
                    "Choose a workflow and quality, then queue your export.";
            });
        }

        private void RenderShowUnsupportedSource(string input, string problem)
        {
            renderVideo.PlaceholderText = "No supported video stream";
            renderAudio.PlaceholderText = "Video stream required";
            renderVideo.Invalidate();
            renderAudio.Invalidate();
            renderSourceLabel.Text = Path.GetFileName(input) + " - " + problem;
            renderSourceLabel.ForeColor = Ui.Warning;
            hints.SetToolTip(renderSourceLabel, problem);
            hints.SetToolTip(renderVideo, problem);
        }

        private async Task RenderEnqueue()
        {
            string suggested = RenderSuggestedExportPath();
            using (var dialog = new FluxPathDialog(FluxPathDialog.Purpose.Save) { Filter = "MP4 video (*.mp4)|*.mp4", AddExtension = true,
                InitialDirectory = Path.GetDirectoryName(suggested), FileName = Path.GetFileName(suggested),
                OverwritePrompt = false })
            {
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                await RenderQueueExport(dialog.FileName);
            }
        }

        private string RenderSuggestedExportPath()
        {
            string directory = Directory.Exists(renderExportDirectory) ? renderExportDirectory : Path.GetDirectoryName(renderSource);
            string stem = Path.GetFileNameWithoutExtension(renderSource) + "-render";
            var reserved = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Dictionary<string, object> row in renderQueue.Items)
            {
                if (RenderValue(row, "state") != "canceled") reserved.Add(RenderValue(row, "destination"));
            }
            string candidate = Path.Combine(directory, stem + ".mp4");
            for (int suffix = 2; reserved.Contains(candidate) || File.Exists(candidate) || Directory.Exists(candidate); suffix++)
                candidate = Path.Combine(directory, stem + "-" + suffix.ToString(CultureInfo.InvariantCulture) + ".mp4");
            return candidate;
        }

        private Task RenderQueueExport(string destinationPath)
        {
            return RenderAction(async () => {
                string audio = RenderSelected(renderAudio), workflow = RenderSelected(renderWorkflow);
                var args = new List<string> { "create", RenderQueueRoot, renderSource, destinationPath,
                    "--video", RenderSelected(renderVideo), "--workflow", workflow };
                if (RenderSelected(renderQuality) == "max-quality/1") args.AddRange(new[] { "--quality", "max-quality/1" });
                if (audio == "silent") args.Add("--silent");
                else args.AddRange(new[] { "--audio", audio });
                string snapshot = null;
                try
                {
                    bool useTransform = workflow == "transform" || workflow == "restyle-transform";
                    bool useRestyle = workflow == "restyle" || workflow == "restyle-transform";
                    if (useTransform)
                    {
                        string directory = Path.Combine(IdentityStore.StateRoot(root), "chronotrix");
                        Directory.CreateDirectory(directory);
                        snapshot = Path.Combine(directory, "identity-" + Guid.NewGuid().ToString("N") + ".json");
                        string identity = RenderSelected(renderIdentity);
                        await Task.Run(() => RenderIdentity.Write(root, identity, snapshot));
                        args.AddRange(new[] { "--identity-snapshot", snapshot, "--visual-root", RenderVisualRoot });
                        foreach (var anchor in renderAnchors)
                            args.AddRange(new[] { "--subject-anchor", anchor.Frame.ToString(CultureInfo.InvariantCulture),
                                anchor.X.ToString(CultureInfo.InvariantCulture), anchor.Y.ToString(CultureInfo.InvariantCulture) });
                        if (renderAnchors.Count != 0)
                            args.AddRange(new[] { "--subject-source-stamp", renderAnchorBytes, renderAnchorModified });
                    }
                    if (useRestyle)
                    {
                        RenderApplyAutomaticRestyleReference(renderSource);
                        args.AddRange(new[] { "--restyle-backend", renderRestyleBackend,
                            "--restyle-control", renderRestyleControl,
                            "--restyle-strength", renderRestyleStrength.ToString(CultureInfo.InvariantCulture),
                            "--restyle-adherence", renderRestyleAdherence.ToString(CultureInfo.InvariantCulture),
                            "--restyle-seed", renderRestyleSeed.ToString(CultureInfo.InvariantCulture),
                            "--restyle-guidance", renderRestyleGuidance.ToString(CultureInfo.InvariantCulture),
                            "--prompt", renderRestylePrompt, "--negative-prompt", renderRestyleNegative });
                        if (renderRestyleSteps > 0)
                            args.AddRange(new[] { "--restyle-steps", renderRestyleSteps.ToString(CultureInfo.InvariantCulture) });
                        if (renderRestyleReferenceKind == "manual" && !string.IsNullOrEmpty(renderRestyleReference))
                            args.AddRange(new[] { "--restyle-reference", renderRestyleReference });
                        else if (renderRestyleReferenceKind == "cleared") args.Add("--restyle-no-reference");
                        args.Add(renderRestyleRestoreFirst ? "--restyle-restore-first" : "--restyle-no-restore-first");
                        if (!renderRestyleTemporalReference) args.Add("--restyle-no-temporal-reference");
                        if (renderRestyleCloudConsent) args.Add("--restyle-cloud-consent");
                        if (renderRestyleCloudCost) args.Add("--restyle-cloud-cost-acknowledged");
                    }
                    var row = (await RenderCommand(args.ToArray())).Last();
                    renderExportDirectory = Path.GetDirectoryName(destinationPath);
                    RenderUpdateQueue(row, RenderValue(row, "id"));
                }
                finally { if (snapshot != null && File.Exists(snapshot)) File.Delete(snapshot); }
            });
        }

        private static string RenderSubjectCheckSummary(Dictionary<string, object> report)
        {
            var problems = new List<string>();
            var anchors = report["anchors"] as System.Collections.IEnumerable;
            if (anchors != null)
                foreach (var item in anchors)
                {
                    var anchor = item as Dictionary<string, object>;
                    if (anchor == null) continue;
                    string state = Convert.ToString(anchor["status"], CultureInfo.InvariantCulture);
                    if (state == "resolved") continue;
                    string reason = state == "ambiguous" ? "overlaps more than one face"
                        : state == "no-face-at-point" ? "does not land on a detected face"
                        : state == "no-faces" ? "has no detectable face"
                        : "has no usable identity";
                    problems.Add("frame " + Convert.ToString(anchor["frame"], CultureInfo.InvariantCulture) + " " + reason);
                }
            var visibility = report["visibility"] as Dictionary<string, object>;
            Func<string, int> Count = key => visibility != null && visibility.ContainsKey(key)
                ? Convert.ToInt32(visibility[key], CultureInfo.InvariantCulture) : 0;
            int confident = Count("confident"), marginal = Count("marginal"), missing = Count("missing"), unanchored = Count("unanchored");
            int total = confident + marginal + missing + unanchored;
            string text = problems.Count > 0 ? "Fix before rendering: " + string.Join("; ", problems) + ". " : "Each selection resolved to one face. ";
            if (total > 0)
                text += "Of " + total + " sampled frames the subject is confidently visible in " + confident +
                    (marginal > 0 ? ", uncertain in " + marginal + " (flagged for review)" : "") +
                    (missing > 0 ? ", absent in " + missing : "") +
                    (unanchored > 0 ? ", before the first selection in " + unanchored : "") + ".";
            return text;
        }

        private void RenderPickSubjects()
        {
            string input = renderSource, video = RenderSelected(renderVideo);
            if (input == null || video == null) return;
            using (var dialog = new FluxWindow { Text = "Select subject", Size = new Size(Ui.S(744), Ui.S(536)),
                MinimumSize = new Size(Ui.S(690), Ui.S(430)), StartPosition = FormStartPosition.CenterParent,
                BackColor = Ui.Obsidian, ForeColor = Ui.Spectral, ShowInTaskbar = false })
            using (var preview = new RenderPreview { BackColor = Ui.Ink, Dock = DockStyle.Fill })
            {
                var edits = new SortedDictionary<int, RenderAnchor>();
                foreach (var anchor in renderAnchors) edits.Add(anchor.Frame, anchor);
                string bytes = renderAnchorBytes, modified = renderAnchorModified;
                var list = new FluxList { Dock = DockStyle.Right, Width = Ui.S(140), BackColor = Ui.Carbon,
                    ForeColor = Ui.Spectral, Font = Ui.Body, AccessibleName = "Draft subject selections" };
                var status = new Label { Text = "Select a face, then confirm the draft or check it first.", Dock = DockStyle.Bottom,
                    Height = Ui.S(38), ForeColor = Ui.Muted, Font = Ui.Body, TextAlign = ContentAlignment.MiddleLeft };
                var tools = new FlowLayoutPanel { Dock = DockStyle.Top, Height = Ui.S(40), WrapContents = false, Padding = new Padding(Ui.S(5)) };
                var frame = new FluxNumberBox { Minimum = 1, Maximum = 60000, Width = Ui.S(82), AccessibleName = "Source frame number",
                    BackColor = Ui.Carbon, ForeColor = Ui.Spectral, Font = Ui.Body };
                var actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, Height = Ui.S(76), AutoScroll = true, Padding = new Padding(Ui.S(5)) };
                var x = RenderSubjectAxis("Horizontal position, percent");
                var y = RenderSubjectAxis("Vertical position, percent");
                CancellationTokenSource pending = null;
                int displayed = 0;
                bool updatingPoint = false;
                Action refreshList = () => {
                    list.ClearItems();
                    foreach (var anchor in edits.Values) list.Items.Add(anchor);
                };
                CancellationTokenSource checking = null;
                bool marked = false;
                Action invalidateCheck = () => { if (checking != null) checking.Cancel(); };
                Action draft = () => {
                    if (updatingPoint || displayed == 0 || displayed != (int)frame.Value) return;
                    invalidateCheck();
                    if (edits.Count == 32 && !edits.ContainsKey(displayed)) { status.Text = "Remove a selection before adding another."; return; }
                    marked = true;
                    edits[displayed] = new RenderAnchor { Frame = displayed, X = x.Value / 100m, Y = y.Value / 100m };
                    refreshList();
                    status.Text = "Frame " + displayed + " - unverified. Check faces or confirm. Add another frame after a cut.";
                    preview.Invalidate();
                };
                frame.ValueChanged += delegate {
                    invalidateCheck();
                    if (pending != null) pending.Cancel();
                    if (displayed != (int)frame.Value) { displayed = 0; marked = false; preview.Invalidate(); status.Text = "Load the selected frame to place a marker."; }
                };
                Action load = async () => {
                    if (pending != null) pending.Cancel();
                    var request = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                    pending = request;
                    displayed = 0;
                    invalidateCheck(); marked = false;
                    var previous = preview.Image;
                    preview.Image = null;
                    if (previous != null) previous.Dispose();
                    status.Text = "Opening source frame…";
                    int number = (int)frame.Value;
                    try
                    {
                        var row = (await RenderCommand(new[] { "source-frame", input, video, number.ToString(CultureInfo.InvariantCulture) },
                            null, request.Token)).Last();
                        if (request.IsCancellationRequested || dialog.IsDisposed) return;
                        string nextBytes = RenderValue(row, "source_bytes"), nextModified = RenderValue(row, "source_modified_ns");
                        bool changed = bytes != null && (nextBytes != bytes || nextModified != modified);
                        if (changed) { edits.Clear(); refreshList(); }
                        bytes = nextBytes;
                        modified = nextModified;
                        using (var stream = new MemoryStream(Convert.FromBase64String(RenderValue(row, "image"))))
                        using (var image = Image.FromStream(stream)) preview.Image = new Bitmap(image);
                        RenderAnchor saved;
                        bool previouslySelected = edits.TryGetValue(number, out saved);
                        updatingPoint = true;
                        x.Value = previouslySelected ? saved.X * 100 : 50;
                        y.Value = previouslySelected ? saved.Y * 100 : 50;
                        updatingPoint = false;
                        displayed = number;
                        marked = previouslySelected;
                        string clock = Convert.ToDouble(row["time_seconds"], CultureInfo.InvariantCulture).ToString("0.000", CultureInfo.InvariantCulture);
                        status.Text = changed ? "Source changed. Select the subject again." : "Frame " + number + " · " + clock + " s · Click a face to mark it.";
                        preview.Invalidate();
                    }
                    catch (OperationCanceledException) { if (pending == request && !dialog.IsDisposed) status.Text = "Source frame request timed out or was canceled."; }
                    catch (Exception error) { if (!dialog.IsDisposed && !request.IsCancellationRequested) status.Text = error.Message; }
                    finally { if (pending == request) pending = null; request.Dispose(); }
                };
                tools.Controls.Add(new Label { Text = "Frame", AutoSize = true, Font = Ui.Body, Margin = new Padding(0, Ui.S(6), Ui.S(6), 0) });
                tools.Controls.Add(frame);
                tools.Controls.Add(RenderButton("Load frame", load, 98));
                actions.Controls.AddRange(new Control[] {
                    new Label { Text = "X %", AutoSize = true }, x, new Label { Text = "Y %", AutoSize = true }, y,
                    RenderButton("Remove", () => { var selected = list.SelectedItem as RenderAnchor;
                        if (selected != null || marked) {
                        invalidateCheck();
                        int remove = selected == null ? displayed : selected.Frame;
                        edits.Remove(remove); if (remove == displayed) marked = false;
                        refreshList(); preview.Invalidate(); status.Text = "Selection removed.";
                    } }, 77),
                    RenderButton("Clear", () => { invalidateCheck(); edits.Clear(); marked = false; refreshList(); preview.Invalidate(); status.Text = "No selection."; }, 72),
                    RenderButton("Check faces", async () => {
                        if (checking != null || pending != null) return;
                        if (edits.Count == 0) { status.Text = "Select a face before checking."; return; }
                        status.Text = "Checking faces across the clip. Loading models may take a minute.";
                        var check = new CancellationTokenSource(TimeSpan.FromMinutes(4));
                        checking = check;
                        try
                        {
                            var args = new List<string> { "check-subjects", input, video, "--visual-root", RenderVisualRoot };
                            foreach (var anchor in edits.Values)
                                args.AddRange(new[] { "--subject-anchor", anchor.Frame.ToString(CultureInfo.InvariantCulture),
                                    anchor.X.ToString(CultureInfo.InvariantCulture), anchor.Y.ToString(CultureInfo.InvariantCulture) });
                            var report = (await RenderCommand(args.ToArray(), null, check.Token)).Last();
                            if (!dialog.IsDisposed && !check.IsCancellationRequested && input == renderSource && video == RenderSelected(renderVideo)) status.Text = RenderSubjectCheckSummary(report);
                        }
                        catch (Exception error) { if (!dialog.IsDisposed && !check.IsCancellationRequested) status.Text = error.Message; }
                        finally { checking = null; check.Dispose(); }
                    }, 120),
                    RenderButton("Cancel", () => { dialog.DialogResult = DialogResult.Cancel; dialog.Close(); }, 78),
                    RenderButton("Confirm", () => {
                        if (input != renderSource || video != RenderSelected(renderVideo)) { status.Text = "Source changed. Reopen subject selection."; return; }
                        if (pending != null) { status.Text = "Wait for the frame to load."; return; }
                        dialog.DialogResult = DialogResult.OK; dialog.Close();
                    }, 94)
                });
                EventHandler pointChanged = (s, e) => draft();
                x.ValueChanged += pointChanged;
                y.ValueChanged += pointChanged;
                preview.MouseClick += (s, e) => {
                    if (e.Button != MouseButtons.Left || preview.Image == null || displayed == 0) return;
                    Rectangle bounds = RenderImageBounds(preview.ClientSize, preview.Image.Size);
                    if (!bounds.Contains(e.Location)) return;
                    updatingPoint = true;
                    x.Value = Math.Min(x.Maximum, decimal.Round((e.X - bounds.X) * 100m / bounds.Width, 1));
                    y.Value = Math.Min(y.Maximum, decimal.Round((e.Y - bounds.Y) * 100m / bounds.Height, 1));
                    updatingPoint = false;
                    draft();
                };
                preview.Paint += (s, e) => {
                    if (preview.Image == null || !marked) return;
                    Rectangle bounds = RenderImageBounds(preview.ClientSize, preview.Image.Size);
                    int px = bounds.Left + (int)(bounds.Width * x.Value / 100m), py = bounds.Top + (int)(bounds.Height * y.Value / 100m);
                    using (var pen = new Pen(Ui.Cyan, Ui.S(2))) e.Graphics.DrawEllipse(pen, px - Ui.S(7), py - Ui.S(7), Ui.S(14), Ui.S(14));
                };
                list.DoubleClick += (s, e) => { var selected = list.SelectedItem as RenderAnchor;
                    if (selected != null) { frame.Value = selected.Frame; load(); } };
                var confirm = actions.Controls.OfType<FluxButton>().Single(b => b.Text == "Confirm");
                confirm.Kind = FluxButtonKind.Primary;
                dialog.CancelButton = actions.Controls.OfType<FluxButton>().Single(b => b.Text == "Cancel");
                dialog.Controls.Add(preview);
                dialog.Controls.Add(list);
                dialog.Controls.Add(status);
                dialog.Controls.Add(actions);
                dialog.Controls.Add(tools);
                dialog.Shown += (s, e) => { refreshList(); load(); };
                dialog.FormClosed += (s, e) => { invalidateCheck(); if (pending != null) pending.Cancel(); };
                if (dialog.ShowDialog(this) == DialogResult.OK)
                {
                    renderAnchors = edits.Values.ToList();
                    renderAnchorBytes = bytes;
                    renderAnchorModified = modified;
                    RenderButtons();
                    if (renderShowSelection != null) renderShowSelection(renderAnchors.Count == 0 ? 0 : renderAnchors[0].Frame);
                }
                if (preview.Image != null) preview.Image.Dispose();
            }
        }

        private static FluxNumberBox RenderSubjectAxis(string caption)
        {
            return new FluxNumberBox { Minimum = 0, Maximum = 99.9m, Value = 50, DecimalPlaces = 1, Increment = .5m,
                Width = Ui.S(78), AccessibleName = caption, BackColor = Ui.Carbon, ForeColor = Ui.Spectral, Font = Ui.Body };
        }

        private sealed class RenderPreview : Control
        {
            private Image image;
            internal Image Image { get { return image; } set { image = value; Invalidate(); } }
            internal RenderPreview() { DoubleBuffered = true; ResizeRedraw = true; }
            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.Clear(Ui.Obsidian);
                if (Width < 6 || Height < 6) return;
                WizardChrome.PaintCardFace(g, Rectangle.Inflate(ClientRectangle, -1, -1), Ui.Cyan);
                if (image != null) g.DrawImage(image, RenderImageBounds(ClientSize, image.Size));
                base.OnPaint(e);
            }
        }

        private static Rectangle RenderImageBounds(Size area, Size image)
        {
            int gap = Ui.S(16);
            double scale = Math.Min(Math.Max(1, area.Width - gap) / (double)image.Width, Math.Max(1, area.Height - gap) / (double)image.Height);
            int width = (int)(image.Width * scale), height = (int)(image.Height * scale);
            return new Rectangle((area.Width - width) / 2, (area.Height - height) / 2, width, height);
        }

        private async Task RenderLoadQueue(string selectedId = null)
        {
            var rows = await RenderCommand(new[] { "list", RenderQueueRoot });
            if (closing) return;
            renderQueue.SuspendLayout();
            try
            {
                renderQueue.ClearItems();
                foreach (var row in rows.Where(row => RenderValue(row, "event") == "job"))
                    RenderUpdateQueue(row, selectedId);
            }
            finally { renderQueue.ResumeLayout(); RenderUpdateQueueEmpty(); }
        }

        private int RenderIndex(string id)
        {
            return renderQueue.Items.FindIndex(item => RenderValue((Dictionary<string, object>)item, "id") == id);
        }

        private string RenderIdentityCaption(string id)
        {
            // The immutable request is the authority even if the identity has since been renamed.
            try
            {
                string path = Path.Combine(RenderQueueRoot, id, "request.json");
                if (new FileInfo(path).Length > 2097152) return "Unavailable";
                var request = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(path));
                return RenderValue(RenderChild(request, "identity"), "name");
            }
            catch (Exception) { return "Unavailable"; }
        }

        private void RenderUpdateQueue(Dictionary<string, object> row, string selectedId)
        {
            string id = RenderValue(row, "id");
            Guid parsed;
            if (!Guid.TryParseExact(id, "N", out parsed)) return;
            int index = RenderIndex(id);
            if (RenderValue(row, "workflow").EndsWith("transform", StringComparison.Ordinal))
                row["display_identity"] = index < 0 ? RenderIdentityCaption(id) :
                    RenderValue((Dictionary<string, object>)renderQueue.Items[index], "display_identity");
            if (index < 0)
            {
                index = renderQueue.Items.Count;
                renderQueue.Items.Add(row);
            }
            else renderQueue.Items[index] = row;
            if (id == selectedId) renderQueue.SelectedIndex = index;
            if (renderQueue.SelectedIndex == index) RenderSelectionChanged();
            renderQueue.Invalidate();
            RenderUpdateQueueEmpty();
        }

        private async Task RenderRunSelected()
        {
            var row = RenderSelectedJob;
            if (row == null || renderActiveId != null) return;
            string id = RenderValue(row, "id");
            if (engine != null || voiceAudioStarted || voicePrewarmRequested)
            {
                renderStatus.Text = "Stop live video and voice processing before running a development render.";
                return;
            }
            renderActiveId = id;
            RenderButtons();
            try
            {
                var rows = await RenderCommand(new[] { "run", Path.Combine(RenderQueueRoot, id) }, progress => {
                    if (RenderValue(progress, "event") != "job" || closing || !IsHandleCreated) return;
                    try { BeginInvoke(new Action(() => { if (!closing) RenderUpdateQueue(progress, null); })); }
                    catch (InvalidOperationException) { }
                });
                var latest = rows.LastOrDefault(update => RenderValue(update, "event") == "job");
                if (!closing && latest != null) RenderUpdateQueue(latest, null);
            }
            catch (Exception error) { if (!closing) renderStatus.Text = error.Message; }
            finally { renderActiveId = null; if (!closing) RenderButtons(); }
        }

        private bool RenderYieldForLive(Action startLive)
        {
            if (renderActiveId == null) return false;
            if (!renderYielding) YieldRender(startLive, renderActiveId);
            return true;
        }

        private async void YieldRender(Action startLive, string id)
        {
            renderYielding = true;
            SetStatus("Pausing the offline render for Live Studio.", false);
            try
            {
                string job = Path.Combine(RenderQueueRoot, id);
                for (int tick = 0; tick < 20 && renderActiveId == id && !closing; tick++)
                {
                    await RenderCommand(new[] { "pause", job });
                    await Task.Delay(250);
                }
                if (closing) return;
                if (renderActiveId == null) startLive();
                else SetStatus("Render is still yielding. Wait for the job to pause, then start again.", true);
            }
            catch (Exception) { if (!closing) SetStatus("Could not pause the render. Open Render Studio and retry.", true); }
            finally { renderYielding = false; }
        }

        private async Task RenderSignal(string signal)
        {
            var selected = RenderSelectedJob;
            if (selected == null) return;
            string id = RenderValue(selected, "id");
            try
            {
                var row = (await RenderCommand(new[] { signal, Path.Combine(RenderQueueRoot, id) })).Last();
                if (!closing) RenderUpdateQueue(row, id);
            }
            catch (Exception error) { if (!closing) renderStatus.Text = error.Message; }
        }

        private void RenderRevealOutput()
        {
            string path = RenderValue(RenderSelectedJob, "destination");
            if (File.Exists(path)) Process.Start("explorer.exe", "/select," + Engine.Join(path));
        }

        private async Task RenderStudioTest(string clip, string export, string report)
        {
            var result = new Dictionary<string, object>();
            try
            {
                GoDestination(DestRender);
                for (int i = 0; i < 120 && renderBusy; i++) await Task.Delay(100);
                if (!renderReady || destination != DestRender || renderSurface.Width < 100)
                    throw new IOException(renderStatus.Text);
                if (renderQueue.Handle == IntPtr.Zero) throw new IOException("The queue control did not initialize.");
                string unsupportedFixture = Environment.GetEnvironmentVariable("FLUXFORM_CHRONOTRIX_TEST_UNSUPPORTED_CLIP");
                if (!string.IsNullOrEmpty(unsupportedFixture))
                {
                    await RenderImportSource(unsupportedFixture);
                    if (renderSource != null || renderVideo.Enabled || renderAdd.Enabled ||
                        renderVideo.PlaceholderText != "No supported video stream" ||
                        renderSourceLabel.ForeColor != Ui.Warning || !renderSourceLabel.Text.Contains(renderStatus.Text))
                        throw new IOException("Unsupported input did not explain the video admission refusal: " + renderSourceLabel.Text);
                    result["unsupported_video_import"] = renderStatus.Text;
                }
                await RenderImportSource(clip);
                if (!string.IsNullOrEmpty(unsupportedFixture) && (renderSource != clip || !renderVideo.Enabled ||
                    RenderSelected(renderVideo) == null || renderSourceLabel.ForeColor == Ui.Warning))
                    throw new IOException("Importing a supported video did not recover from the refused input.");
                if (Environment.GetEnvironmentVariable("FLUXFORM_CHECK_COMPACT_RENDER") == "1")
                {
                    var old = Size;
                    PlaceOnPrimary(Ui.S(760), Ui.S(420));
                    await Task.Delay(300);
                    var toggle = DescendantControls<FluxButton>(renderSurface).Single(v => v.Name == "RenderPreviewToggle");
                    if (!toggle.Visible) throw new IOException("Compact preview action missing.");
                    toggle.PerformClick();
                    var monitor = DescendantControls<RenderPreview>(renderSurface).Single(v => v.AccessibleName == "Source frame preview");
                    for (int n = 0; n < 150 && monitor.Image == null; n++) await Task.Delay(100);
                    if (!monitor.Visible || monitor.Image == null || renderVideo.Visible || renderQueue.Height < Ui.S(24))
                        throw new IOException("Compact source preview missing or obscured queue.");
                    CaptureHandle(Handle, Path.ChangeExtension(report, ".compact.png"));
                    toggle.PerformClick();
                    if (monitor.Visible || !renderVideo.Visible) throw new IOException("Compact settings not restored.");
                    PlaceOnPrimary(old.Width, old.Height);
                    await Task.Delay(200);
                    result["compact_preview"] = "passed";
                }
                string identityFixture = Environment.GetEnvironmentVariable("FLUXFORM_CHRONOTRIX_TEST_IDENTITY");
                if (!string.IsNullOrEmpty(identityFixture))
                {
                    var identity = IdentityStore.Load(identityFixture, root);
                    var choice = new RenderChoice { Text = identity.Name, Value = identityFixture };
                    renderIdentity.Items.Add(choice);
                    renderIdentity.SelectedItem = choice;
                    renderWorkflow.SelectedIndex = 1;
                    RenderSubjectPickerTest(Path.ChangeExtension(report, ".subjects.png"));
                    result["subject_picker"] = "passed";
                }
                if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FLUXFORM_CHRONOTRIX_TEST_RESTYLE_SETTINGS")))
                {
                    RenderRestyleSettingsTest(Path.ChangeExtension(report, ".restyle.png"));
                    result["restyle_settings"] = "passed";
                    result["restyle_reference_kind"] = renderRestyleReferenceKind;
                }
                if (!renderAdd.Enabled) throw new IOException(renderStatus.Text);
                await RenderQueueExport(export);
                if (!renderRun.Enabled || RenderSelectedJob == null) throw new IOException(renderStatus.Text);
                string id = RenderValue(RenderSelectedJob, "id");
                string nextClip = Environment.GetEnvironmentVariable("FLUXFORM_CHRONOTRIX_TEST_SECOND_CLIP");
                if (string.IsNullOrEmpty(nextClip)) await RenderRunSelected();
                else
                {
                    Task first = RenderRunSelected();
                    await RenderImportSource(nextClip);
                    if (renderActiveId != id || !renderAdd.Enabled || RenderSelected(renderAudio) != "2")
                        throw new IOException("Could not prepare a second source with its default audio while rendering. " + renderStatus.Text);
                    string nextExport = RenderSuggestedExportPath();
                    if (string.Equals(nextExport, export, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("The suggested export reused a queued destination.");
                    renderQuality.SelectedIndex = 1;
                    await RenderQueueExport(nextExport);
                    string nextId = RenderSelectedJob == null ? "" : RenderValue(RenderSelectedJob, "id");
                    if (nextId == "" || nextId == id || renderQueue.Items.Count != 2)
                        throw new IOException("Both jobs were not persisted in the queue. " + renderStatus.Text);
                    await first;
                    if (RenderValue(RenderSelectedJob, "id") != nextId || RenderValue(RenderSelectedJob, "state") != "queued")
                        throw new IOException("Finishing the first render changed selection or consumed the second job.");
                    await RenderRunSelected();
                    if (RenderValue(RenderSelectedJob, "state") != "completed" ||
                        RenderValue(RenderSelectedJob, "preset") != "max-quality/1" || !File.Exists(nextExport))
                        throw new IOException("The second Max quality export did not complete. " + renderStatus.Text);
                    result["second_job"] = RenderSelectedJob;
                    renderQueue.SelectedIndex = RenderIndex(id);
                }
                if (!renderCompare.Enabled || !File.Exists(export)) throw new IOException(renderStatus.Text);
                GoDestination(DestStudio);
                GoDestination(DestRender);
                for (int i = 0; i < 120 && renderBusy; i++) await Task.Delay(100);
                if (RenderIndex(id) < 0) throw new IOException("The export disappeared after reopening Render Studio.");
                renderQueue.SelectedIndex = RenderIndex(id);
                var preview = (await RenderCommand(new[] { "preview", Path.Combine(RenderQueueRoot, id), "0" })).Last();
                if (RenderValue(preview, "event") != "preview" || RenderValue(preview, "processed").Length < 50)
                    throw new IOException("The comparison did not return a matched frame.");
                if (!string.IsNullOrEmpty(identityFixture) && (RenderValue(preview, "subject_track") != "1" ||
                    RenderValue(preview, "subject_outcome") != "transformed"))
                    throw new IOException("The selected subject did not reach the exported comparison.");
                if (!string.IsNullOrEmpty(Environment.GetEnvironmentVariable("FLUXFORM_CHRONOTRIX_TEST_RESTYLE_SETTINGS")))
                {
                    RenderComparisonTest(Path.ChangeExtension(report, ".comparison.png"));
                    result["comparison_slider"] = "passed";
                }
                var before = new FileInfo(export).Length;
                await RenderSignal("cleanup");
                if (RenderValue(RenderSelectedJob, "cache_cleared") != "True" || new FileInfo(export).Length != before)
                    throw new IOException("Cache cleanup did not preserve the export.");
                CaptureHandle(Handle, Path.ChangeExtension(report, ".png"));
                result["status"] = "passed";
                result["job"] = RenderSelectedJob;
                result["comparison_frame"] = preview["frame"];
                result["export_bytes"] = before;
            }
            catch (Exception error) { result["status"] = "failed"; result["error"] = error.ToString(); }
            File.WriteAllText(report, new JavaScriptSerializer().Serialize(result));
            Application.Exit();
        }

        private static IEnumerable<Control> RenderControlTree(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (Control nested in RenderControlTree(child)) yield return nested;
            }
        }

        private void RenderRestyleSettingsTest(string capture)
        {
            int originalWorkflow = renderWorkflow.SelectedIndex;
            Exception failure = null;
            try
            {
                renderWorkflow.SelectedItem = renderRestyleChoice;
                if (!renderRestyleSettings.Enabled) throw new IOException("Restyle settings are not available. " + renderStatus.Text);
                using (var clock = new System.Windows.Forms.Timer { Interval = 320 })
                {
                    clock.Tick += (s, e) => {
                        Form dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Text == "Hyper-Realistic Restyle settings");
                        if (dialog == null) return;
                        try
                        {
                            var controls = RenderControlTree(dialog).ToList();
                            var selection = controls.OfType<Label>().SingleOrDefault(control => control.AccessibleName == "Realism reference selection");
                            if (selection == null) throw new IOException("The restyle settings dialog does not expose the reference selection.");
                            if (selection.Text.StartsWith("No realism reference", StringComparison.Ordinal))
                                throw new IOException("The restyle settings dialog still has no automatic reference.");
                            if (selection.Text.IndexOf("reference", StringComparison.OrdinalIgnoreCase) < 0)
                                throw new IOException("The automatic reference is not identified honestly in the dialog.");
                            if (!controls.OfType<FluxButton>().Any(button => button.Text == "Auto") ||
                                !controls.OfType<FluxButton>().Any(button => button.Text == "Browse…") ||
                                !controls.OfType<FluxButton>().Any(button => button.Text == "Clear"))
                                throw new IOException("The automatic/manual/clear reference controls are incomplete.");
                            if (controls.OfType<FluxNumberBox>().Count() != 5 || controls.OfType<FluxToggleRow>().Count() != 4 ||
                                controls.OfType<FluxInputWell>().Count(w => w.Input.Multiline) != 2)
                                throw new IOException("Restyle controls are incomplete.");
                            dialog.Refresh();
                            CaptureHandle(dialog.Handle, capture);
                            controls.OfType<FluxButton>().Single(button => button.Text == "Use settings").PerformClick();
                        }
                        catch (Exception error) { failure = error; dialog.Close(); }
                    };
                    clock.Start();
                    renderRestyleSettings.PerformClick();
                }
                if (failure != null) throw failure;
                if (string.IsNullOrEmpty(renderRestyleReferenceKind) ||
                    renderRestyleReferenceKind != "generate" && string.IsNullOrEmpty(renderRestyleReference))
                    throw new IOException("Using the restyle settings did not retain an automatic reference.");
            }
            finally
            {
                renderWorkflow.SelectedIndex = originalWorkflow;
                RenderButtons();
            }
        }

        private void RenderSubjectPickerTest(string capture)
        {
            Exception failure = null;
            using (var clock = new System.Windows.Forms.Timer { Interval = 150 })
            {
                int polls = 0;
                clock.Tick += (s, e) => {
                    Form picker = Application.OpenForms.Cast<Form>().FirstOrDefault(form => form.Text == "Select subject");
                    if (picker == null) return;
                    try
                    {
                        var image = picker.Controls.OfType<RenderPreview>().Single();
                        if (image.Image == null || picker.Opacity < 1)
                        {
                            if (++polls > 100) throw new IOException("No source frame arrived in the subject picker. " +
                                string.Join(" ", picker.Controls.OfType<Label>().Select(label => label.Text)));
                            return;
                        }
                        var inputs = picker.Controls.OfType<FlowLayoutPanel>().SelectMany(panel => panel.Controls.Cast<Control>()).ToList();
                        inputs.OfType<FluxNumberBox>().Single(box => box.AccessibleName == "Horizontal position, percent").Value = 25;
                        inputs.OfType<FluxNumberBox>().Single(box => box.AccessibleName == "Vertical position, percent").Value = 49;
                        if (renderAnchors.Count != 0) throw new IOException("Selection committed before confirmation.");
                        if (picker.Controls.OfType<FluxList>().Single().Items.Count != 1)
                            throw new IOException("The anchor list did not update.");
                        picker.Refresh();
                        CaptureHandle(picker.Handle, capture);
                        inputs.OfType<FluxButton>().Single(button => button.Text == "Confirm").PerformClick();
                    }
                    catch (Exception error) { failure = error; picker.Close(); }
                };
                clock.Start();
                renderSubjects.PerformClick();
            }
            if (failure != null) throw failure;
            if (renderAnchors.Count != 1 || renderAnchors[0].Frame != 1 || renderAnchors[0].X != .25m)
                throw new IOException("The native subject picker did not save the chosen location.");
        }

        private void RenderComparisonTest(string capture)
        {
            Exception failure = null;
            bool captured = false, requested = false;
            int polls = 0;
            using (var clock = new System.Windows.Forms.Timer { Interval = 150 })
            {
                clock.Tick += delegate {
                    var dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(f => f.Text == "Render comparison");
                    if (dialog == null) return;
                    try
                    {
                        var timeline = dialog.Controls.OfType<FluxSlider>().Single();
                        var wipe = dialog.Controls.OfType<RenderWipe>().Single();
                        if (!requested)
                        {
                            timeline.Value = Math.Floor(timeline.Maximum / 4);
                            requested = true;
                            return;
                        }
                        if (!wipe.HasFrames)
                        {
                            if (++polls > 100) throw new IOException("Comparison frames did not arrive.");
                            return;
                        }
                        if (timeline.Value != Math.Floor(timeline.Maximum / 4))
                            throw new IOException("Presentation frame changed during lookup.");
                        dialog.Refresh();
                        CaptureHandle(dialog.Handle, capture);
                        captured = true;
                    }
                    catch (Exception error) { failure = error; }
                    dialog.Close();
                };
                clock.Start();
                renderCompare.PerformClick();
            }
            if (failure != null) throw failure;
            if (!captured) throw new IOException("Comparison surface was unavailable.");
        }

        private void RenderCompareOutput()
        {
            var selected = RenderSelectedJob;
            if (selected == null) return;
            int frames;
            if (!int.TryParse(RenderValue(selected, "committed"), out frames) || frames < 1) return;
            string job = Path.Combine(RenderQueueRoot, RenderValue(selected, "id"));
            using (var dialog = new FluxWindow { Text = "Render comparison", Size = new Size(Ui.S(650), Ui.S(482)),
                MinimumSize = new Size(Ui.S(420), Ui.S(340)), BackColor = Ui.Obsidian, ForeColor = Ui.Spectral,
                StartPosition = FormStartPosition.CenterParent, ShowInTaskbar = false })
            using (var debounce = new System.Windows.Forms.Timer { Interval = 165 })
            using (var comparison = new RenderWipe())
            {
                var timeline = new FluxSlider { WholeFrames = true, MouseWheelAdjust = true, Dock = DockStyle.Bottom, Minimum = 0, Maximum = frames - 1,
                    AccessibleName = "Presentation frame", Height = Ui.S(32) };
                var status = new Label { Dock = DockStyle.Bottom, Height = Ui.S(40), Font = Ui.Body,
                    TextAlign = ContentAlignment.MiddleCenter, Text = "Loading verified comparison…" };
                comparison.Dock = DockStyle.Fill;
                dialog.Controls.Add(comparison);
                dialog.Controls.Add(timeline);
                dialog.Controls.Add(status);
                CancellationTokenSource pending = null;
                Action refresh = () => {
                    if (pending != null) pending.Cancel();
                    debounce.Stop();
                    debounce.Start();
                    comparison.ShowFrames(null, null);
                    status.Text = "Loading requested source time…";
                };
                timeline.ValueChanged += (sender, e) => refresh();
                dialog.Shown += (sender, e) => refresh();
                dialog.FormClosed += (sender, e) => { debounce.Stop(); if (pending != null) pending.Cancel(); };
                debounce.Tick += async (sender, e) => {
                    debounce.Stop();
                    var request = new CancellationTokenSource();
                    pending = request;
                    int frame = (int)timeline.Value;
                    try
                    {
                        var row = (await RenderCommand(new[] { "preview", job, frame.ToString(CultureInfo.InvariantCulture) },
                            null, request.Token)).Last();
                        if (request.IsCancellationRequested || dialog.IsDisposed) return;
                        using (var a = new MemoryStream(Convert.FromBase64String(RenderValue(row, "original"))))
                        using (var b = new MemoryStream(Convert.FromBase64String(RenderValue(row, "processed"))))
                        using (var original = Image.FromStream(a))
                        using (var processed = Image.FromStream(b))
                            comparison.ShowFrames(new Bitmap(original), new Bitmap(processed));
                        string time = Convert.ToDouble(row["time_seconds"], CultureInfo.InvariantCulture).ToString("0.000", CultureInfo.InvariantCulture);
                        status.Text = "Original   |   " + time + " s · Frame " + (frame + 1) + "   |   Export";
                        string subject = RenderValue(row, "subject_outcome");
                        if (subject != "") status.Text += "   ·   " + subject.Replace('_', ' ');
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception error) { if (!dialog.IsDisposed && !request.IsCancellationRequested) status.Text = error.Message; }
                    finally { if (pending == request) pending = null; request.Dispose(); }
                };
                dialog.ShowDialog(this);
            }
        }
    }

    internal sealed class RenderWipe : Control
    {
        private Bitmap original, processed;
        internal bool HasFrames { get { return original != null && processed != null; } }
        private int position = 50;

        public RenderWipe()
        {
            DoubleBuffered = true;
            TabStop = true;
            AccessibleName = "Original and export wipe. Use left and right arrows to move the divide.";
            BackColor = Ui.Ink;
        }

        public void ShowFrames(Bitmap a, Bitmap b)
        {
            if (original != null) original.Dispose();
            if (processed != null) processed.Dispose();
            original = a;
            processed = b;
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(BackColor);
            base.OnPaint(e);
            if (!HasFrames) return;
            double scale = Math.Min(Width / (double)original.Width, Height / (double)original.Height);
            int w = (int)(original.Width * scale), h = (int)(original.Height * scale);
            var bounds = new Rectangle((Width - w) / 2, (Height - h) / 2, w, h);
            int split = bounds.Left + w * position / 100;
            e.Graphics.DrawImage(processed, bounds);
            var saved = e.Graphics.Save();
            e.Graphics.SetClip(Rectangle.FromLTRB(bounds.Left, bounds.Top, split, bounds.Bottom));
            e.Graphics.DrawImage(original, bounds);
            e.Graphics.Restore(saved);
            using (var pen = new Pen(Focused ? Ui.Cyan : Ui.Spectral, Ui.S(2))) e.Graphics.DrawLine(pen, split, bounds.Top, split, bounds.Bottom);
        }

        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); Focus(); MoveWipe(e); }
        protected override void OnMouseMove(MouseEventArgs e) { base.OnMouseMove(e); if (e.Button == MouseButtons.Left) MoveWipe(e); }
        private void MoveWipe(MouseEventArgs e)
        {
            if (original == null || Width == 0) return;
            int contentWidth = Math.Max(1, Math.Min(Width, Height * original.Width / original.Height));
            position = Math.Max(0, Math.Min(100, (e.X - (Width - contentWidth) / 2) * 100 / contentWidth));
            Invalidate();
        }
        protected override bool IsInputKey(Keys key) { return key == Keys.Left || key == Keys.Right || base.IsInputKey(key); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.KeyCode != Keys.Left && e.KeyCode != Keys.Right) return;
            position = Math.Max(0, Math.Min(100, position + (e.KeyCode == Keys.Left ? -5 : 5)));
            e.Handled = true;
            Invalidate();
        }
        protected override void Dispose(bool disposing) { if (disposing) ShowFrames(null, null); base.Dispose(disposing); }
    }
}
