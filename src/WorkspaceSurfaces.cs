using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

namespace Fluxform
{
    internal sealed partial class Portal
    {
        private static IEnumerable<T> DescendantControls<T>(Control root) where T : Control
        {
            if (root == null) yield break;
            foreach (Control child in root.Controls)
            {
                var match = child as T;
                if (match != null) yield return match;
                foreach (var nested in DescendantControls<T>(child)) yield return nested;
            }
        }

        // ---------------- bounded appearance adjustment history ----------------

        private sealed class AppearanceEdit
        {
            public string Key;
            public object Before, After;
            public long TimeUtcTicks;
        }

        private readonly List<AppearanceEdit> undoStack = new List<AppearanceEdit>();
        private readonly Stack<AppearanceEdit> redoStack = new Stack<AppearanceEdit>();
        private bool suppressAppearanceHistory;
        private const int AppearanceHistoryLimit = 96;
        private const long AppearanceCoalesceTicks = TimeSpan.TicksPerMillisecond * 850;
        private const string AppearanceSnapshotKey = "__appearance_snapshot__";

        private void RecordAppearanceEdit(string key, object before, object after)
        {
            if (suppressAppearanceHistory || object.Equals(before, after)) return;
            long now = DateTime.UtcNow.Ticks;
            if (undoStack.Count != 0)
            {
                var last = undoStack[undoStack.Count - 1];
                if (last.Key == key && object.Equals(last.After, before) && now - last.TimeUtcTicks < AppearanceCoalesceTicks)
                {
                    last.After = after;
                    last.TimeUtcTicks = now;
                    redoStack.Clear();
                    return;
                }
            }
            undoStack.Add(new AppearanceEdit { Key = key, Before = before, After = after, TimeUtcTicks = now });
            if (undoStack.Count > AppearanceHistoryLimit) undoStack.RemoveAt(0);
            redoStack.Clear();
        }

        private void RecordAppearanceSnapshot(Dictionary<string, object> before, Dictionary<string, object> after)
        {
            if (suppressAppearanceHistory) return;
            undoStack.Add(new AppearanceEdit {
                Key = AppearanceSnapshotKey,
                Before = Profiles.Clone(before),
                After = Profiles.Clone(after),
                TimeUtcTicks = DateTime.UtcNow.Ticks
            });
            if (undoStack.Count > AppearanceHistoryLimit) undoStack.RemoveAt(0);
            redoStack.Clear();
        }

        private bool ApplyHistoricalEdit(AppearanceEdit edit, bool undo)
        {
            suppressAppearanceHistory = true;
            try
            {
                if (edit.Key == AppearanceSnapshotKey)
                {
                    var snapshot = (Dictionary<string, object>)(undo ? edit.Before : edit.After);
                    geometry = Profiles.Clone(snapshot);
                }
                else Profiles.Set(geometry, edit.Key, undo ? edit.Before : edit.After);
                object blend;
                if (geometry.TryGetValue("gpen_strength", out blend) && blend != null)
                    gpen = (decimal)Convert.ToDouble(blend, CultureInfo.InvariantCulture);
                Changed();
                Navigate(page);
                RefreshSymmetrixQuickControls();
                return true;
            }
            finally { suppressAppearanceHistory = false; }
        }

        private bool UndoAppearance()
        {
            if (undoStack.Count == 0) return false;
            var edit = undoStack[undoStack.Count - 1];
            undoStack.RemoveAt(undoStack.Count - 1);
            redoStack.Push(edit);
            bool result = ApplyHistoricalEdit(edit, true);
            RestoreSymmetrixHistoryState(edit, true);
            RefreshSymmetrixQuickControls();
            return result;
        }

        private bool RedoAppearance()
        {
            if (redoStack.Count == 0) return false;
            var edit = redoStack.Pop();
            undoStack.Add(edit);
            bool result = ApplyHistoricalEdit(edit, false);
            RestoreSymmetrixHistoryState(edit, false);
            RefreshSymmetrixQuickControls();
            return result;
        }

        private void ClearAppearanceHistory()
        {
            undoStack.Clear();
            redoStack.Clear();
            ClearSymmetrixHistoryState();
        }

        private sealed class SelectablePanel : Panel
        {
            public SelectablePanel()
            {
                SetStyle(ControlStyles.Selectable, true);
                TabStop = true;
            }

            protected override void OnKeyDown(KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space)
                {
                    OnClick(EventArgs.Empty);
                    e.SuppressKeyPress = true;
                }
                base.OnKeyDown(e);
            }

            protected override void OnGotFocus(EventArgs e) { Invalidate(); base.OnGotFocus(e); }
            protected override void OnLostFocus(EventArgs e) { Invalidate(); base.OnLostFocus(e); }
        }

        private int SurfaceWidth()
        {
            return Math.Max(180, workspaceContent.Width - workspaceContent.Padding.Horizontal - 2);
        }

        private static int WrappedTextHeight(string text, Font font, int width, int minimum)
        {
            if (string.IsNullOrEmpty(text)) return minimum;
            var measured = TextRenderer.MeasureText(text, font, new Size(Math.Max(40, width), 2000),
                TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            return Math.Max(minimum, measured.Height);
        }

        private Label SurfaceHeading(string title, string detail)
        {
            int width = SurfaceWidth();
            var label = new Label { Text = title, Font = Ui.Heading, ForeColor = Ui.Spectral,
                AutoSize = false, Width = width, Height = Math.Max(32, Ui.Heading.Height + 3), Margin = new Padding(0, 0, 0, 2), UseMnemonic = false };
            workspaceContent.Controls.Add(label);
            if (!string.IsNullOrEmpty(detail))
            {
                var sub = new Label { Text = detail, Font = Ui.Small, ForeColor = Ui.Muted,
                    AutoSize = false, Width = width, Height = WrappedTextHeight(detail, Ui.Small, width, 16) + 4,
                    Margin = new Padding(0, 0, 0, 13), UseMnemonic = false };
                workspaceContent.Controls.Add(sub);
            }
            return label;
        }

        private sealed class SummaryCard : FluxPanel
        {
            private readonly string heading;
            private int headingHeight;
            private string detail;
            private Color accent;
            private readonly Color fill = Ui.Blend(Ui.Blend(Ui.Carbon, Ui.CarbonRaised, .42), Ui.ScarGlass, .24);

            public SummaryCard(string title)
            {
                heading = title;
                AccessibleName = title;
                AccessibleRole = AccessibleRole.StaticText;
                BackColor = Ui.Obsidian;
                Margin = new Padding(0, 0, 0, 10);
            }

            public void SetContent(int width, string body, Color color)
            {
                if (Width == width && detail == body && accent == color) return;
                detail = body;
                accent = color;
                AccessibleDescription = body;
                int bodyHeight = WrappedTextHeight(body, Ui.Body, Math.Max(80, width - 30), 18);
                headingHeight = WrappedTextHeight(heading, Ui.Subhead, Math.Max(80, width - 30), 22);
                Size = new Size(width, Math.Max(82, 32 + headingHeight + bodyHeight));
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                using (var path = Ui.Rounded(new Rectangle(0, 0, Width - 1, Height - 1), Ui.S(12)))
                {
                    using (var gradient = new System.Drawing.Drawing2D.LinearGradientBrush(ClientRectangle,
                        Ui.Blend(fill, accent, .092), Ui.Blend(fill, Ui.Carbon, .22), 14f))
                        g.FillPath(gradient, path);
                    Ui.StrokePath(g, path, Ui.Blend(fill, accent, .27), 1);
                }
                TextRenderer.DrawText(g, heading, Ui.Subhead, new Rectangle(16, 11, Width - 30, headingHeight),
                    accent, TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak);
                TextRenderer.DrawText(g, detail, Ui.Body, new Rectangle(16, headingHeight + 15, Width - 30, Height - headingHeight - 26),
                    Ui.Spectral, TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak);
            }
        }

        private SummaryCard SurfaceCard(string title, string body, Color accent)
        {
            var card = new SummaryCard(title);
            card.SetContent(SurfaceWidth(), body, accent);
            workspaceContent.Controls.Add(card);
            return card;
        }

        private readonly Dictionary<string, Image> avatarThumbCache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);

        private void ChooseGalleryAvatar(string path)
        {
            if (engine != null && !synthetic) SwitchAvatarLive(path);
            else
            {
                avatar = path;
                Clear("Avatar selected · camera standby");
                Remember();
            }
            Navigate("Avatars");
        }

        // Only images inside the curated faces library may be removed: that is
        // where consented imports are copied.  Packaged assets and sibling
        // images next to an externally chosen face are never deleted.
        private bool GalleryIdentityRemovable(string path)
        {
            try
            {
                string facesRoot = Path.GetFullPath(IdentityStore.FaceLibraryFolder(root))
                    .TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                return Path.GetFullPath(path).StartsWith(facesRoot, StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception) { return false; }
        }

        private void RemoveGalleryIdentity(string path)
        {
            if (!GalleryIdentityRemovable(path) || !File.Exists(path)) return;
            int referenced = 0;
            bool referencesKnown = true;
            try
            {
                string full = Path.GetFullPath(path);
                foreach (var entry in IdentityStore.List(root))
                    if (entry.Record != null && string.Equals(IdentityStore.ResolveAvatar(root, entry.Record) ?? "",
                        full, StringComparison.OrdinalIgnoreCase))
                        referenced++;
            }
            catch (Exception) { referencesKnown = false; }
            string detail = "The imported image file is deleted from the local faces library.";
            if (!referencesKnown)
                detail += "  Saved identities could not be checked. Removing the file leaves their configuration in place.";
            else if (referenced != 0)
                detail += "  " + referenced.ToString(CultureInfo.InvariantCulture) +
                    (referenced == 1 ? " saved identity references" : " saved identities reference") +
                    " this source image; its configuration is kept and can be relinked to another image.";
            int choice = FluxDialog.Show(this, "Remove identity image",
                "Remove " + Path.GetFileName(path) + " from the identity gallery?",
                detail, FluxIcon.Warning,
                new FluxDialog.ActionSpec { Text = "Remove image", Kind = FluxButtonKind.Danger, Default = true },
                new FluxDialog.ActionSpec { Text = "Cancel", Kind = FluxButtonKind.Ghost, Cancel = true });
            if (choice != 0) return;
            TryIdentity(() => {
                File.Delete(path);
                foreach (string key in avatarThumbCache.Keys
                    .Where(k => k.StartsWith(path + "|", StringComparison.OrdinalIgnoreCase)).ToList())
                {
                    avatarThumbCache[key].Dispose();
                    avatarThumbCache.Remove(key);
                }
                if (string.Equals(path, avatar, StringComparison.OrdinalIgnoreCase))
                {
                    avatar = null;
                    if (string.Equals(path, activeIdentityAvatar, StringComparison.OrdinalIgnoreCase))
                        activeIdentityAvatar = null;
                    if (engine == null) Clear("Avatar removed · camera standby");
                    Remember();
                    Title();
                }
                SetStatus("Identity image removed — " + Path.GetFileName(path), false);
                Navigate("Avatars");
            });
        }

        private SummaryCard cameraSummary, requestSummary, negotiatedSummary, discoverySummary;

        private void DrawCaptureSurface()
        {
            bool create = cameraSummary == null || cameraSummary.IsDisposed;
            if (create)
                SurfaceHeading("Current capture", "Requested is the size you chose. Negotiated is the mode the camera opened.");
            int cardWidth = SurfaceWidth();
            string device = camera == null ? "No camera selected" : camera.Name;
            string deviceDetail = camera == null ?
                "Choose a camera once the runtime is ready." :
                camera.Backend.ToUpperInvariant() + "  ·  " + camera.Class;
            if (create) cameraSummary = new SummaryCard("Camera");
            cameraSummary.SetContent(cardWidth, device + "\n" + deviceDetail, camera == null ? Ui.Warning : Ui.Cyan);
            if (create) requestSummary = new SummaryCard("Requested");
            requestSummary.SetContent(cardWidth, width + " × " + height + " at " + fps + " fps\n" + preset + " preset", Ui.Gold);
            string negotiated = metrics == null ?
                "Start capture to see size, format and backend." :
                TextMetric("capture_width") + " × " + TextMetric("capture_height") + " at " + Metric("capture_negotiated") + " fps\n" +
                TextMetric("capture_format") + "  ·  " + TextMetric("capture_backend");
            if (create) negotiatedSummary = new SummaryCard("Negotiated");
            negotiatedSummary.SetContent(cardWidth, negotiated, Ui.Rupture);
            if (create) discoverySummary = new SummaryCard("Discovery");
            discoverySummary.SetContent(cardWidth, cameraNote + "\n" + gpu, Ui.Muted);
            if (create) workspaceContent.Controls.AddRange(new Control[] {
                cameraSummary, requestSummary, negotiatedSummary, discoverySummary });
        }

        private int LibraryProfileModifiedCount(Dictionary<string, object> values)
        {
            int count = 0;
            foreach (var p in Registry.Params)
            {
                object value;
                if (values.TryGetValue(p.Id, out value) && !object.Equals(value, p.Neutral)) count++;
            }
            return count;
        }

        private readonly Dictionary<string, Sparkline> telemetrySparklines = new Dictionary<string, Sparkline>(StringComparer.Ordinal);
        private TempoPanel tempoPanel;

        // FLUX//TEMPO instrument: one bounded panel containing the verdict,
        // pipeline cost atlas and up to three explicit operator actions.  The
        // analyzer is pure; only a deliberate button click reaches ParamChanged.
        private sealed class TempoPanel : Panel
        {
            private readonly Label verdict = new Label();
            private readonly Label budget = new Label();
            private readonly Label summary = new Label();
            private readonly Label[] adviceTitle = new Label[3];
            private readonly Label[] adviceEvidence = new Label[3];
            private readonly FluxButton[] adviceButton = new FluxButton[3];
            private TempoAnalysis analysis;
            private Action<TempoAdvice> handler;
            private int atlasBottom = 78;
            // Collapsible atlas groups: parents with children default to
            // collapsed; clicking the row toggles. Expansion state persists
            // across telemetry refreshes for the life of the panel.
            private readonly HashSet<string> tempoExpanded = new HashSet<string>(StringComparer.Ordinal);
            private readonly List<TempoStage> visibleStages = new List<TempoStage>();
            private readonly Dictionary<string, int> tempoChildCount = new Dictionary<string, int>(StringComparer.Ordinal);
            private readonly Dictionary<string, List<TempoStage>> tempoChildren = new Dictionary<string, List<TempoStage>>(StringComparer.Ordinal);
            private readonly Dictionary<string, Rectangle> tempoRowBounds = new Dictionary<string, Rectangle>(StringComparer.Ordinal);

            public TempoPanel()
            {
                BackColor = Ui.Carbon;
                DoubleBuffered = true;
                AccessibleName = "TEMPO performance advisor";
                verdict.Font = Ui.Subhead; verdict.ForeColor = Ui.Muted; verdict.BackColor = BackColor; verdict.UseMnemonic = false;
                budget.Font = Ui.MonoSmall; budget.ForeColor = Ui.Cyan; budget.BackColor = BackColor; budget.UseMnemonic = false;
                summary.Font = Ui.Small; summary.ForeColor = Ui.Muted; summary.BackColor = BackColor; summary.UseMnemonic = false;
                Controls.Add(verdict); Controls.Add(budget); Controls.Add(summary);
                for (int i = 0; i < 3; i++)
                {
                    adviceTitle[i] = new Label { Font = Ui.BodyStrong, ForeColor = Ui.Spectral, BackColor = BackColor, UseMnemonic = false, Visible = false };
                    adviceEvidence[i] = new Label { Font = Ui.Small, ForeColor = Ui.Muted, BackColor = BackColor, UseMnemonic = false, Visible = false };
                    adviceButton[i] = new FluxButton { Kind = FluxButtonKind.Secondary, Width = 92, Height = 28, Visible = false };
                    int local = i;
                    adviceButton[i].Click += (s, e) => {
                        var advice = adviceButton[local].Tag as TempoAdvice;
                        if (advice != null && handler != null) handler(advice);
                    };
                    Controls.Add(adviceTitle[i]); Controls.Add(adviceEvidence[i]); Controls.Add(adviceButton[i]);
                }
                MouseClick += TempoAtlasClick;
                MouseMove += (s, e) => Cursor = TempoParentAt(e.Location) == null ? Cursors.Default : Cursors.Hand;
                Resize += (s, e) => Arrange();
            }

            // Top-level stages always render; child rows (ParentId set) are
            // appended under their parent only while that group is expanded.
            // Orphaned children degrade to top-level rows rather than hiding.
            private void RebuildTempoRows()
            {
                visibleStages.Clear();
                tempoChildren.Clear();
                tempoChildCount.Clear();
                if (analysis == null) return;
                var ids = new HashSet<string>(StringComparer.Ordinal);
                foreach (var s in analysis.Stages) ids.Add(s.Id);
                foreach (var s in analysis.Stages)
                {
                    if (s.ParentId == null || !ids.Contains(s.ParentId)) continue;
                    List<TempoStage> list;
                    if (!tempoChildren.TryGetValue(s.ParentId, out list))
                        tempoChildren[s.ParentId] = list = new List<TempoStage>();
                    list.Add(s);
                }
                foreach (var kv in tempoChildren) tempoChildCount[kv.Key] = kv.Value.Count;
                foreach (var s in analysis.Stages)
                {
                    if (s.ParentId != null && ids.Contains(s.ParentId)) continue;
                    visibleStages.Add(s);
                    List<TempoStage> kids;
                    if (tempoExpanded.Contains(s.Id) && tempoChildren.TryGetValue(s.Id, out kids))
                        visibleStages.AddRange(kids);
                }
            }

            private string TempoParentAt(Point location)
            {
                foreach (var kv in tempoRowBounds)
                    if (kv.Value.Contains(location)) return kv.Key;
                return null;
            }

            private void TempoAtlasClick(object sender, MouseEventArgs e)
            {
                string id = TempoParentAt(e.Location);
                if (id == null) return;
                if (!tempoExpanded.Remove(id)) tempoExpanded.Add(id);
                Arrange();
                Invalidate();
            }

            public void SetAnalysis(TempoAnalysis value, Action<TempoAdvice> actionHandler)
            {
                analysis = value;
                handler = actionHandler;
                if (analysis == null)
                {
                    verdict.Text = "TEMPO — waiting for live measurements";
                    budget.Text = "measured telemetry unavailable";
                    summary.Text = "Start the camera or demo to see performance.";
                }
                else
                {
                    string state = analysis.Health == TempoHealth.Critical ? "critically over budget" :
                        analysis.Health == TempoHealth.Strained ? "under strain" :
                        analysis.Health == TempoHealth.Healthy ? "within budget" :
                        analysis.Health == TempoHealth.CameraBound ? "capture limited" : "waiting for measurements";
                    verdict.Text = "TEMPO — " + state;
                    verdict.ForeColor = analysis.Health == TempoHealth.Healthy ? Ui.Success :
                        analysis.Health == TempoHealth.CameraBound ? Ui.Cyan :
                        analysis.Health == TempoHealth.Unavailable ? Ui.Muted :
                        analysis.Health == TempoHealth.Strained ? Ui.Warning : Ui.Error;
                    string fpsText = analysis.TransformFps == null ? "—" : analysis.TransformFps.Value.ToString("0.0", CultureInfo.InvariantCulture) + " fps";
                    string frame = analysis.FrameBudgetMs > 0 ? analysis.FrameBudgetMs.ToString("0.0", CultureInfo.InvariantCulture) + " ms budget" : "budget unavailable";
                    string processing = analysis.ProcessingMeanMs == null ? "—" : analysis.ProcessingMeanMs.Value.ToString("0.0", CultureInfo.InvariantCulture) + " ms processing";
                    budget.Text = fpsText + "  •  " + frame + "  •  " + processing;
                    summary.Text = analysis.Summary;
                }
                Arrange();
                Invalidate();
            }

            private int atlasHeaderY, firstRowY, labelWidth, valueWidth;
            private bool compactAtlas;
            private const string AtlasNote = "Nested rows overlap their host span. The shares are not an exact additive total.";

            private int StageRowHeight()
            {
                return Math.Max(Ui.Small.Height, Ui.MonoSmall.Height) + (compactAtlas ? 20 : 9);
            }

            private string StageLabel(TempoStage stage)
            {
                int count;
                string suffix = tempoChildCount.TryGetValue(stage.Id, out count) && !tempoExpanded.Contains(stage.Id) ?
                    "  +" + count.ToString(CultureInfo.InvariantCulture) : "";
                return stage.Label + (stage.ParentId == null && stage.Nested ? " \u00b7 nested" : "") + suffix;
            }

            private static string StageValue(TempoStage stage, bool compact)
            {
                string mean = stage.MeanMs.ToString("0.0", CultureInfo.InvariantCulture) + " ms";
                if (compact) return mean;
                return mean + (stage.GpuMs.HasValue ? "  \u2022  gpu " : "  \u2022  p95 ") +
                    (stage.GpuMs ?? stage.P95Ms).ToString("0.0", CultureInfo.InvariantCulture);
            }

            private void Arrange()
            {
                int width = Math.Max(220, Width);
                verdict.Font = Width < Ui.S(620) ? Ui.BodyStrong : Ui.Subhead;
                verdict.SetBounds(14, 8, width - 28, WrappedTextHeight(verdict.Text, verdict.Font, width - 28, 20) + 2);
                budget.SetBounds(14, verdict.Bottom + 1, width - 28, WrappedTextHeight(budget.Text, budget.Font, width - 28, 16) + 2);
                summary.SetBounds(14, budget.Bottom + 2, width - 28, WrappedTextHeight(summary.Text, summary.Font, width - 28, 16) + 2);
                RebuildTempoRows();
                atlasHeaderY = summary.Bottom + 8;
                firstRowY = atlasHeaderY + Ui.MonoSmall.Height + 6;
                labelWidth = valueWidth = 0;
                int meanWidth = 0;
                foreach (var stage in visibleStages)
                {
                    labelWidth = Math.Max(labelWidth, 18 + TextRenderer.MeasureText(StageLabel(stage), Ui.Small).Width);
                    valueWidth = Math.Max(valueWidth, TextRenderer.MeasureText(StageValue(stage, false), Ui.MonoSmall).Width);
                    meanWidth = Math.Max(meanWidth, TextRenderer.MeasureText(StageValue(stage, true), Ui.MonoSmall).Width);
                }
                compactAtlas = Width < Ui.S(620) || width < labelWidth + valueWidth + Ui.S(100) + 48;
                if (compactAtlas) valueWidth = meanWidth;
                atlasBottom = firstRowY + Math.Max(1, visibleStages.Count) * StageRowHeight() +
                    WrappedTextHeight(AtlasNote, Ui.Small, width - 32, 17) + 8;
                int y = atlasBottom + 8;
                int adviceCount = analysis == null ? 0 : analysis.Advice.Count;
                for (int i = 0; i < 3; i++)
                {
                    bool show = i < adviceCount;
                    adviceTitle[i].Visible = adviceEvidence[i].Visible = adviceButton[i].Visible = show;
                    if (!show) { adviceButton[i].Tag = null; continue; }
                    var advice = analysis.Advice[i];
                    adviceButton[i].Tag = advice;
                    adviceButton[i].Text = advice.ActionKind == TempoActionKind.Parameter ? "Apply" : "Open";
                    adviceButton[i].AccessibleName = adviceButton[i].Text + " — " + advice.Title;
                    int buttonWidth = Ui.S(86);
                    adviceButton[i].SetBounds(width - buttonWidth - 14, y + 4, buttonWidth, Ui.S(30));
                    int textWidth = Math.Max(64, width - buttonWidth - 40);
                    adviceTitle[i].Text = advice.Title;
                    adviceEvidence[i].Text = advice.Evidence + "  " + advice.QualityNote;
                    adviceTitle[i].SetBounds(16, y, textWidth, WrappedTextHeight(advice.Title, Ui.BodyStrong, textWidth, 18) + 2);
                    adviceEvidence[i].SetBounds(16, adviceTitle[i].Bottom + 2, textWidth,
                        WrappedTextHeight(adviceEvidence[i].Text, Ui.Small, textWidth, 24) + 3);
                    y = Math.Max(adviceEvidence[i].Bottom, adviceButton[i].Bottom) + 10;
                }
                Height = Math.Max(128, y + 8);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                using (var pen = new Pen(Ui.Structure)) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
                using (var brush = new SolidBrush(Ui.Gold)) e.Graphics.FillRectangle(brush, 0, 0, 3, Math.Max(78, atlasBottom));
                using (var brush = new SolidBrush(Ui.Faint))
                    e.Graphics.DrawString("PIPELINE COST ATLAS — measured window", Ui.MonoSmall, brush, 16, atlasHeaderY);
                tempoRowBounds.Clear();
                if (analysis == null || analysis.Stages.Count == 0)
                {
                    using (var brush = new SolidBrush(Ui.Muted))
                        e.Graphics.DrawString("No measured stage window yet; nothing is estimated.", Ui.Small, brush, 16, firstRowY);
                    return;
                }
                int y = firstRowY;
                int rowHeight = StageRowHeight();
                int barLeft = compactAtlas ? 16 : 16 + labelWidth + 8;
                int valueLeft = Width - 16 - valueWidth;
                int barWidth = Math.Max(1, (compactAtlas ? Width - 16 : valueLeft - 8) - barLeft);
                const TextFormatFlags flags = TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis;
                foreach (var stage in visibleStages)
                {
                    bool child = stage.ParentId != null;
                    bool parent = tempoChildCount.ContainsKey(stage.Id);
                    bool open = parent && tempoExpanded.Contains(stage.Id);
                    if (parent) tempoRowBounds[stage.Id] = new Rectangle(0, y, Width, rowHeight);
                    if (child)
                    {
                        int mid = y + (compactAtlas ? 18 : 12);
                        using (var pen = new Pen(Ui.Structure))
                        {
                            e.Graphics.DrawLine(pen, 21, y, 21, y + rowHeight);
                            e.Graphics.DrawLine(pen, 21, mid, 29, mid);
                        }
                    }
                    if (parent)
                    {
                        var tri = open
                            ? new[] { new Point(17, y + 8), new Point(26, y + 8), new Point(21, y + 13) }
                            : new[] { new Point(18, y + 5), new Point(18, y + 13), new Point(24, y + 9) };
                        using (var brush = new SolidBrush(Ui.Muted)) e.Graphics.FillPolygon(brush, tri);
                    }
                    int labelX = child ? 34 : parent ? 30 : 16;
                    int labelRight = (compactAtlas ? valueLeft : barLeft) - 6;
                    TextRenderer.DrawText(e.Graphics, StageLabel(stage), Ui.Small,
                        new Rectangle(labelX, y, Math.Max(1, labelRight - labelX), Ui.Small.Height + 2),
                        stage.Nested ? Ui.Cyan : Ui.Spectral, flags);
                    TextRenderer.DrawText(e.Graphics, StageValue(stage, compactAtlas), Ui.MonoSmall,
                        new Rectangle(valueLeft, y, valueWidth, Ui.MonoSmall.Height + 2), Ui.Muted, flags | TextFormatFlags.Right);
                    int trackY = compactAtlas ? rowHeight - 15 : Math.Max(1, (Ui.Small.Height - 9) / 2);
                    var track = new Rectangle(barLeft, y + trackY, barWidth, compactAtlas ? 7 : 9);
                    using (var brush = new SolidBrush(Ui.Structure)) e.Graphics.FillRectangle(brush, track);
                    Color accent = stage.Share >= .25 ? Ui.Error : stage.Share >= .12 ? Ui.Warning : Ui.Cyan;
                    using (var brush = new SolidBrush(accent))
                        e.Graphics.FillRectangle(brush, track.X, track.Y, Math.Max(2, (int)Math.Round(barWidth * Math.Min(1.0, stage.Share))), track.Height);
                    y += rowHeight;
                }
                TextRenderer.DrawText(e.Graphics, AtlasNote, Ui.Small,
                    new Rectangle(16, y + 2, Math.Max(1, Width - 32), Math.Max(1, atlasBottom - y)), Ui.Faint,
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
            }
        }

        private void ApplyTempoAdvice(TempoAdvice advice)
        {
            if (advice == null) return;
            CompleteTip("performance");
            if (advice.ActionKind == TempoActionKind.Parameter && !string.IsNullOrEmpty(advice.ParameterKey))
            {
                object before = Profiles.Get(geometry, advice.ParameterKey);
                if (!object.Equals(before, advice.ParameterValue))
                {
                    ParamChanged(advice.ParameterKey, advice.ParameterValue);
                    SetStatus("TEMPO action applied: " + advice.Title + ". Undo is available with Ctrl+Z.", false);
                }
                else SetStatus("TEMPO action is already in effect: " + advice.Title + ".", false);
                UpdateTempoSurface();
                return;
            }
            if (!string.IsNullOrEmpty(advice.Destination))
            {
                if (advice.Destination == "Refinement" && !string.IsNullOrEmpty(advice.Search))
                    refinementSearch = advice.Search;
                Navigate(advice.Destination);
            }
        }

        private void UpdateTempoSurface()
        {
            if (page != "Performance" || tempoPanel == null || tempoPanel.IsDisposed) return;
            tempoPanel.Width = SurfaceWidth();
            tempoPanel.SetAnalysis(TempoAnalyzer.Analyze(metrics, fps, geometry), ApplyTempoAdvice);
        }

        private void DrawPerformanceSurface()
        {
            SurfaceHeading("Performance overview", "A dash or unavailable value means no measurement.");
            telemetrySparklines.Clear();
            var grid = new TableLayoutPanel { Width = SurfaceWidth(), Height = Math.Max(250, 2 * (Ui.SmallStrong.Height + Ui.Heading.Height + Ui.Small.Height + 30)), ColumnCount = 2, RowCount = 2,
                Margin = new Padding(0, 0, 0, 12), BackColor = Ui.Obsidian };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            grid.Controls.Add(NewMetricCard("TRANSFORM", "transformed_fps", "fps", Ui.Cyan), 0, 0);
            grid.Controls.Add(NewMetricCard("CAPTURE", "capture", "fps", Ui.GoldDim), 1, 0);
            grid.Controls.Add(NewMetricCard("LATENCY P95", "display_age_p95_ms", "ms", Ui.Rupture), 0, 1);
            grid.Controls.Add(NewMetricCard("GPU", "gpu_percent", "%", Ui.Success), 1, 1);
            workspaceContent.Controls.Add(grid);
            tempoPanel = new TempoPanel { Width = SurfaceWidth(), Margin = new Padding(0, 0, 0, 12) };
            workspaceContent.Controls.Add(tempoPanel);
            UpdateTempoSurface();
            foreach (string spec in new[] { "transformed_fps|Transform throughput", "display_age_p95_ms|Studio acceptance P95" })
            {
                string key = spec.Split('|')[0];
                var label = new Label { Text = spec.Split('|')[1].ToUpperInvariant(), Font = Ui.SmallStrong,
                    ForeColor = Ui.Muted, Width = SurfaceWidth(), Height = 20, Margin = new Padding(0, 0, 0, 2), UseMnemonic = false };
                var line = new Sparkline(90) { Width = SurfaceWidth(), Height = 44, Margin = new Padding(0, 0, 0, 12) };
                telemetrySparklines[key] = line;
                workspaceContent.Controls.Add(label);
                workspaceContent.Controls.Add(line);
                foreach (var row in metricHistory.Take(Math.Min(metricHistory.Count, 90)))
                    if (row.ContainsKey(key) && row[key] != null && (row[key] is double || row[key] is int))
                        line.Add(Convert.ToDouble(row[key], CultureInfo.InvariantCulture));
            }
        }

        private MetricCard NewMetricCard(string title, string key, string unit, Color accent)
        {
            var card = new MetricCard { Title = title, Accent = accent, Dock = DockStyle.Fill,
                Margin = new Padding(0, 0, 8, 8), Tag = key + "|" + unit };
            UpdateMetricCard(card);
            return card;
        }

        private void UpdateMetricCard(MetricCard card)
        {
            string[] parts = Convert.ToString(card.Tag).Split('|');
            string key = parts[0], unit = parts.Length > 1 ? parts[1] : "";
            object value = metrics != null && metrics.ContainsKey(key) ? metrics[key] : null;
            if (value == null)
            {
                card.Value = "—";
                card.Detail = "unavailable";
            }
            else
            {
                double number = Convert.ToDouble(value, CultureInfo.InvariantCulture);
                card.Value = number.ToString("F1", CultureInfo.InvariantCulture) + " " + unit;
                card.Detail = "measured";
            }
            card.Invalidate();
        }

        private void UpdatePerformanceSurface()
        {
            if (page != "Performance" || metrics == null) return;
            foreach (Control control in workspaceContent.Controls)
            {
                var grid = control as TableLayoutPanel;
                if (grid == null) continue;
                foreach (Control child in grid.Controls)
                {
                    var card = child as MetricCard;
                    if (card != null) UpdateMetricCard(card);
                }
            }
            UpdateTempoSurface();
            foreach (var pair in telemetrySparklines)
                if (metrics.ContainsKey(pair.Key) && metrics[pair.Key] != null &&
                    (metrics[pair.Key] is double || metrics[pair.Key] is int))
                    pair.Value.Add(Convert.ToDouble(metrics[pair.Key], CultureInfo.InvariantCulture));
        }

        private void DrawOutputSurface()
        {
            SurfaceHeading("Output state", "A separate window for receivers, free of Studio controls.");
            SurfaceCard("Window", output == null || !output.IsOpen ? "Open Clean Output from Studio." :
                "Clean output is open  ·  " + (output.HasFrame ? output.IsManualCameraFrame ? "manual camera comparison active" : output.IsPassthroughFrame ? "live camera while tracking is lost" : "verified frame" : "black, waiting for a verified frame"),
                output != null && output.IsOpen ? Ui.Cyan : Ui.Muted);
            SurfaceCard("During tracking loss", OutputPolicyText(outputPolicy) + (outputPolicy == OutputPolicy.Continuity ? "  ·  hold " + continuityHoldMs + " ms" :
                outputPolicy == OutputPolicy.Persistent ? "  ·  keeps the last verified frame" :
                outputPolicy == OutputPolicy.Adaptive ? "  ·  live camera while no face is in frame" :
                outputPolicy == OutputPolicy.Passthrough ? "  ·  unmodified camera while tracking is lost" : ""),
                outputPolicy == OutputPolicy.Strict ? Ui.Error :
                outputPolicy == OutputPolicy.Continuity || outputPolicy == OutputPolicy.Persistent ||
                outputPolicy == OutputPolicy.Adaptive ||
                outputPolicy == OutputPolicy.Passthrough ? Ui.Warning : Ui.Cyan);
            SurfaceCard("How to capture it", "In OBS, choose Window Capture → FLUXFORM Clean Output. Ctrl+B temporarily sends raw camera video to viewers. A label appears while it’s on.", Ui.Rupture);
        }

        private SummaryCard runtimeSummary, settingsDetail, settingsMode;
        private string settingsSummaryPage;

        private void DrawSettingsSurface()
        {
            if (page == "Components")
            {
                if (runtimeSummary == null || runtimeSummary.IsDisposed)
                {
                    settingsSummaryPage = page;
                    SurfaceHeading("Optional components", "Manage what is installed and what runs on this PC.");
                    settingsMode = SurfaceCard("Installation", "", Ui.Gold);
                    runtimeSummary = SurfaceCard("Your work", "", Ui.Cyan);
                    settingsDetail = SurfaceCard("Network access", "", Ui.Gold);
                }
                int span = SurfaceWidth();
                settingsMode.SetContent(span, "FLUXFORM  " + Version + "    /    " +
                    (ComponentLayout.Managed(root) != null ? "Managed installation" : "Setup ownership unconfirmed"), Ui.Gold);
                runtimeSummary.SetContent(span, "Removing a runtime keeps your identities, saved voices and render jobs.", Ui.Cyan);
                settingsDetail.SetContent(span, "Installing the sharing helper does not enable uploads. Review permissions in Sharing.", Ui.GoldDim);
                return;
            }
            bool ui = page == "Interface", sharing = page == "Sharing";
            if (runtimeSummary == null || runtimeSummary.IsDisposed)
            {
                settingsSummaryPage = page;
                SurfaceHeading(ui ? "Interface" : sharing ? "Sharing preferences" : "FLUXFORM  " + Version,
                    ui ? "Adjust how the studio responds to you." : sharing ? "Manage the distribution of release files." : "Real-time appearance and voice studio");
                settingsMode = SurfaceCard(ui ? "Motion" : sharing ? "Release files" : "Local installation", "", Ui.Gold);
                runtimeSummary = SurfaceCard("Runtime", "", Ui.Cyan);
                settingsDetail = SurfaceCard(ui ? "First-use guidance" : sharing ? "Privacy" : "Voice routing", "", Ui.Gold);
            }
            int width = SurfaceWidth();
            settingsMode.SetContent(width, ui ? Motion.Mode.ToString() : sharing ? "Review transfer and cache controls before enabling sharing." :
                "Version " + Version + "    /    Windows 64-bit", Ui.Gold);
            runtimeSummary.SetContent(width, validationHealthy ? "Validated and ready" : "Readiness unconfirmed. Check runtime diagnostics.",
                validationHealthy ? Ui.Success : Ui.Warning);
            settingsDetail.SetContent(width, ui ? (tipsEnabled ? "Tips enabled" : "Tips off") :
                sharing ? "Only release content is eligible for sharing." :
                "Selected input   " + (string.IsNullOrEmpty(voiceInputDevice) ? "System default" : voiceInputDevice) +
                "\nSelected output   " + (string.IsNullOrEmpty(voiceOutputDevice) ? "System default" : voiceOutputDevice), Ui.GoldDim);
        }

        // ---------------- command palette ----------------

        private sealed class PaletteCommand
        {
            public string Title, Detail, Technical, Group, Shortcut;
            // These labels are immutable for the lifetime of an open palette.
            public string SearchIndex;
            public string Subtitle
            {
                get { return Detail + (Technical == null ? "" : "  ·  " + Technical) + (Enabled ? "" : "  —  unavailable now"); }
            }
            public int MeasuredWidth, MeasuredHeight;
            public FluxIcon Icon = FluxIcon.None;
            public Action Action;
            public bool Enabled = true, BrowsesIdentity;
            public override string ToString() { return Title; }
        }

        private void OpenCommandPalette()
        {
            using (var form = BuildCommandPaletteForm())
            {
                form.Shown += (s, e) => {
                    string tip = FirstRunTip("command_palette_wheel", "Type to filter. Use arrows or scroll to select. Enter runs, Esc closes.");
                    if (tip != null)
                    {
                        var bubble = FluxTipBubble.ShowAt(form, form.Bounds, tip);
                        var palette = form as PaletteSurface;
                        if (palette != null) palette.InstructionTip = bubble;
                        bubble.Dismissed += () => MarkTipSeen("command_palette_wheel");
                    }
                };
                form.ShowDialog(this);
            }
        }

        private static string DestinationShortcut(string name)
        {
            switch (name)
            {
                case DestStudio: return "Ctrl+1";
                case DestIdentities: return "Ctrl+2";
                case DestVoice: return "Ctrl+3";
                case DestRender: return "Ctrl+4";
                case "Settings": return "Ctrl+,";
                case "Help": return "F1";
                default: return null;
            }
        }

        private Form BuildCommandPaletteForm()
        {
            var commands = new List<PaletteCommand>();
            foreach (var item in Workspaces)
            {
                if (item.Name == DestRender && !RenderStudioAvailable) continue;
                var spec = item;
                commands.Add(new PaletteCommand { Title = "Go to " + spec.Name, Detail = spec.Description, Icon = spec.Icon,
                    Group = "Destinations", Shortcut = DestinationShortcut(spec.Name), Action = () => Navigate(spec.Name) });
            }
            commands.Add(new PaletteCommand { Title = "Start camera", Detail = engine == null ? "Open the next setup step or start your camera" : "Camera already running",
                Icon = FluxIcon.Play, Group = "Session", Enabled = engine == null && !querying, Shortcut = engine == null ? "Ctrl+Enter" : null,
                Action = () => { if (engine == null) InvokeSessionPrimary(); } });
            commands.Add(new PaletteCommand { Title = "Save preview screenshot", Detail = "Save the transformed frame as a PNG without overlays",
                Group = "Session", Icon = FluxIcon.Camera, Shortcut = "Ctrl+Shift+S", Enabled = PreviewFramesFresh(), Action = SaveLiveScreenshot });
            commands.Add(new PaletteCommand { Title = "Synthetic demo", Detail = "Privacy-safe generated demonstration",
                Group = "Session", Enabled = engine == null && !querying, Action = () => Start(true) });
            commands.Add(new PaletteCommand { Title = "Stop transformation", Detail = "Stop engine and black output",
                Icon = FluxIcon.Stop, Group = "Session", Enabled = engine != null, Shortcut = engine != null ? "Ctrl+Enter" : null, Action = UserStopCamera });
            commands.Add(new PaletteCommand { Title = "Open clean output", Detail = "Dedicated receiver-safe window",
                Icon = FluxIcon.External, Group = "Session", Action = OpenOutput });
            bool lookSheetHidden = compactLayout ? !sheetOpen : lookInspectorCollapsed;
            commands.Add(new PaletteCommand { Title = lookSheetHidden ? "Show Your look" : "Hide Your look",
                Detail = compactLayout ? "Open or dismiss the compact Your look sheet (Ctrl+Shift+L)" :
                    "Collapse or restore the Studio identity inspector and return its width to the preview (Ctrl+Shift+L)",
                Technical = "ui:your-look", Group = "Studio", Enabled = destination == DestStudio && editor == null,
                Action = () => SetLookInspectorCollapsed(compactLayout ? sheetOpen : !lookInspectorCollapsed) });
            commands.Add(new PaletteCommand { Title = directorCuesExpanded ? "Hide director cue rail" : "Show director cue rail",
                Detail = directorCuesExpanded ? "Collapse the Studio cue rail and return vertical space to the preview" :
                    "Expand the Studio cue rail; cue shortcuts remain available while it is hidden",
                Technical = "ui:director-cue-rail", Group = "Director cues",
                Action = () => SetDirectorCuesExpanded(!directorCuesExpanded) });
            List<IdentityLibraryEntry> cueEntries;
            try { cueEntries = DirectorEntries(); }
            catch (Exception) { cueEntries = new List<IdentityLibraryEntry>(); }
            for (int cueIndex = 0; cueIndex < DirectorCueCount; cueIndex++)
            {
                int localSlot = cueIndex;
                var cueEntry = DirectorCueEntry(localSlot, cueEntries);
                if (!DirectorIdentityId(directorCueIds[localSlot])) continue;
                string cueTitle = cueEntry != null ? cueEntry.Record.Name : "missing identity";
                bool cueUsable = cueEntry != null && !DirectorCueMissingAssets(cueEntry);
                commands.Add(new PaletteCommand { Title = "Fire director cue " + (localSlot + 1).ToString(CultureInfo.InvariantCulture) + " — " + cueTitle,
                    Detail = cueUsable ? "Apply this saved identity live (Ctrl+Shift+" + (localSlot + 1).ToString(CultureInfo.InvariantCulture) + ")" :
                        cueEntry != null ? "Required files are missing; relink the identity before firing" : "The referenced identity file no longer exists",
                    Technical = "cue:" + (localSlot + 1).ToString(CultureInfo.InvariantCulture), Group = "Director cues",
                    Enabled = cueUsable, Action = () => ActivateDirectorCue(localSlot) });
            }
            commands.Add(new PaletteCommand { Title = "Assign identities to director cues", Detail = "Open the wardrobe card menu assignment workflow",
                Group = "Director cues", Action = () => Navigate("Identities") });
            commands.Add(new PaletteCommand { Title = "Browse favorite identities", Icon = FluxIcon.Star,
                Detail = "Open your starred portraits without changing the live look", Group = "Wardrobe",
                Action = () => BrowseWardrobe(null, true) });
            foreach (var entry in cueEntries.Where(x => x.Valid).OrderByDescending(x => IsFavoriteIdentity(x.Record)).ThenBy(x => x.Record.Name))
            {
                var local = entry;
                bool favorite = IsFavoriteIdentity(local.Record);
                commands.Add(new PaletteCommand { Title = local.Record.Name, Group = "Wardrobe", BrowsesIdentity = true, Icon = favorite ? FluxIcon.Star : FluxIcon.Person,
                    Detail = (favorite ? "Favorite · " : "") + "Browse this identity without applying it",
                    Action = () => BrowseWardrobe(local.Path, false) });
            }
            commands.Add(new PaletteCommand { Title = "Save active identity", Detail = "Persist the complete current appearance in Identity",
                Group = "Identity", Action = SaveIdentityAs });
            commands.Add(new PaletteCommand { Title = "Update active identity", Detail = "Write unsaved appearance changes to the active identity",
                Group = "Identity", Enabled = activeIdentity != null && Dirty, Action = UpdateActiveIdentity });
            commands.Add(new PaletteCommand { Title = "Replay First Transformation", Detail = "Open the guided first-run workflow",
                Group = "Identity", Action = () => ShowFirstTransformationWizard(true) });
            commands.Add(new PaletteCommand { Title = manualCameraBypass ? "Restore transformed output" : "Compare with unmodified camera",
                Detail = "Toggle the privacy-boundary camera comparison (Ctrl+B)",
                Group = "Session", Enabled = engine != null && !synthetic && replayWorker == null,
                Action = ToggleTransformationBypass });
            commands.Add(new PaletteCommand { Title = privacyCut ? "Resume output after privacy cut" : "Privacy cut — black output, silence voice",
                Detail = "Black the clean output and silence program voice without stopping the engine (Ctrl+M)",
                Group = "Session", Enabled = engine != null || VoiceConversionRunning(),
                Action = TogglePrivacyCut });
            commands.Add(new PaletteCommand { Title = "Open performance advisor", Detail = "TEMPO measured bottleneck analysis and reversible tuning actions",
                Group = "Performance", Action = () => Navigate("Performance") });
            commands.Add(new PaletteCommand { Title = "Session diagnostics", Detail = "Open detailed telemetry",
                Group = "Session", Action = OpenSessionDiagnostics });
            commands.Add(new PaletteCommand { Title = "Undo appearance edit", Detail = "Revert the most recent appearance edit (Ctrl+Z)",
                Group = "Edit", Enabled = undoStack.Count != 0, Action = () => { if (UndoAppearance()) { } } });
            commands.Add(new PaletteCommand { Title = "Redo appearance edit", Detail = "Re-apply the most recently undone edit (Ctrl+Y)",
                Group = "Edit", Enabled = redoStack.Count != 0, Action = () => { if (RedoAppearance()) { } } });
            commands.Add(new PaletteCommand { Title = "Refinement master on", Detail = "Enable Face shape geometry and refinement as one undoable edit",
                Group = "Refinement",
                Enabled = !(Profiles.GetBool(geometry, "neotrix_enabled") && Profiles.GetBool(geometry, "refinement_enabled")),
                Action = () => SetRefinementMasterEnabled(true) });
            commands.Add(new PaletteCommand { Title = "Refinement master off", Detail = "Bypass every refinement pass as one undoable edit",
                Group = "Refinement",
                Enabled = Profiles.GetBool(geometry, "neotrix_enabled") || Profiles.GetBool(geometry, "refinement_enabled"),
                Action = () => SetRefinementMasterEnabled(false) });
            foreach (string group in new[] { "neotrix", "ocular", "philtrix", "liptrix" })
            {
                var localGroup = group;
                foreach (string preset in Registry.PresetNames(localGroup))
                {
                    var localPreset = preset;
                    if (localPreset == "Custom") continue;
                    commands.Add(new PaletteCommand { Title = "Apply " + localPreset + " " + localGroup.ToUpperInvariant() + " preset",
                        Detail = "One atomic undoable edit across the subsystem",
                        Technical = "preset:" + localGroup + ":" + localPreset, Group = "Refinement presets",
                        Action = () => ApplySubsystemPreset(localGroup, localPreset) });
                }
            }
            foreach (string look in Registry.PresetNames("cosmetrix").Concat(CustomCosmetrixLooks()))
            {
                var localLook = look;
                commands.Add(new PaletteCommand { Title = "Apply cosmetic look " + localLook,
                    Detail = "Makeup look · one undoable edit", Technical = "look:" + localLook,
                    Group = "Makeup looks", Action = () => ApplyCosmetrixLook(localLook) });
            }
            commands.Add(new PaletteCommand { Title = "Save cosmetic look", Detail = "Store current cosmetics as a named look in settings/looks",
                Group = "Makeup looks", Action = SaveCosmetrixLook });
            foreach (var p in Registry.Params)
            {
                var param = p;
                commands.Add(new PaletteCommand { Title = param.Label, Detail = param.Tab + " \u203a " + param.Group,
                    Technical = param.Id, Group = "Parameters",
                    Action = () => { refinementSearch = param.Label; Navigate("Refinement"); } });
            }
            return new PaletteSurface(commands, this);
        }

        // Keyboard-first themed command surface: borderless measured rows, group
        // headers, icons, human breadcrumbs, legacy-alias matching with modern
        // labels, technical identifiers shown separately.  Enter runs the
        // selected eligible command, Escape dismisses, focus returns to the owner.
        private sealed class PaletteSurface : Form
        {
            private readonly List<PaletteCommand> all;
            private readonly List<object> rows = new List<object>();  // string group header or PaletteCommand
            private readonly TextBox search;
            private readonly Panel listHost;
            private readonly Label emptyLabel;
            private readonly Panel footer;
            private string footerCaption;
            // One cumulative offset per row plus the end sentinel. The same
            // measurements drive paint, wheel limits, hit tests and navigation.
            private readonly List<int> offsets = new List<int>();
            private int measuredWidth;
            internal string SelectedTitle { get { return selected < 0 ? null : ((PaletteCommand)rows[selected]).Title; } }
            internal int MatchCount { get; private set; }
            private int selected = -1, hot = -1, cooling = -1, scroll;
            internal readonly MotionChannel Entrance;
            private readonly MotionChannel wheel, glow, fade, press;
            private void Highlight(int hit)
            {
                if (hit == hot) return;
                cooling = hot;
                fade.Snap(glow.Value);
                fade.To(0, Motion.HoverMs);
                hot = hit;
                glow.Snap(0);
                glow.To(1, Motion.HoverMs);
            }
            private readonly Portal owner;
            private FluxTipBubble instructionTip;
            private bool closingPalette;

            internal TextBox SearchBox { get { return search; } }
            internal FluxTipBubble InstructionTip { set { instructionTip = value; } }

            public PaletteSurface(List<PaletteCommand> commands, Portal owner)
            {
                all = commands;
                foreach (var c in all)
                    c.SearchIndex = string.Join("\n", c.Title, c.Detail, c.Technical, c.Group, c.Shortcut).ToUpperInvariant();
                this.owner = owner;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                ShowInTaskbar = false;
                KeyPreview = true;
                BackColor = Ui.ScarDeep;
                Font = Ui.Body;
                BrandAssets.Apply(this);
                var area = Screen.FromControl(owner).WorkingArea;
                int width = Math.Min(Ui.S(656), area.Width - Ui.S(20));
                int height = Math.Min(Ui.S(560), (int)(area.Height * .72));
                Size = new Size(width, height);
                var center = new Point(owner.Left + owner.Width / 2, owner.Top + owner.Height / 3);
                Location = new Point(
                    Math.Max(area.Left + 8, Math.Min(center.X - width / 2, area.Right - width - 8)),
                    Math.Max(area.Top + 8, Math.Min(center.Y - height / 3, area.Bottom - height - 8)));

                var searchHost = new Panel { Dock = DockStyle.Top, Height = Ui.S(62), BackColor = Ui.ScarDeep, Padding = new Padding(Ui.S(16), Ui.S(12), Ui.S(16), 0) };
                search = new FluxTextBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = Ui.Carbon,
                    ForeColor = Ui.Spectral, Font = Ui.InputLarge, AccessibleName = "Command search", CueBanner = "Find an action, identity or setting" };
                searchHost.Controls.Add(search);
                searchHost.Paint += (s, e) => {
                    var r = new Rectangle(Ui.S(12), Ui.S(12), searchHost.Width - Ui.S(24), Ui.S(40));
                    using (var path = Ui.Rounded(r, Ui.S(8)))
                    {
                        Ui.FillPath(e.Graphics, path, Ui.Carbon);
                        Ui.StrokePath(e.Graphics, path, search.Focused ? Ui.GoldDim : Ui.StructureSoft, 1f);
                    }
                    FluxIcons.Draw(e.Graphics, FluxIcon.Search, new Rectangle(r.X + Ui.S(10), r.Y + (r.Height - Ui.S(16)) / 2, Ui.S(16), Ui.S(16)), Ui.Muted);
                };
                search.Dock = DockStyle.None;
                Action sizeSearch = () => search.SetBounds(Ui.S(46),
                    Ui.S(12) + (Ui.S(40) - search.PreferredHeight) / 2,
                    Math.Max(Ui.S(80), searchHost.Width - Ui.S(72)), search.PreferredHeight);
                searchHost.Resize += (s, e) => sizeSearch();
                sizeSearch();

                listHost = new FluxPanel { Dock = DockStyle.Fill, BackColor = Ui.ScarDeep, Padding = new Padding(Ui.S(10), Ui.S(4), Ui.S(10), 0) };
                Entrance = WindowMotion.Enter(this);
                wheel = new MotionChannel(listHost);
                wheel.ValueChanged += delegate { scroll = (int)Math.Round(wheel.Value); };
                glow = new MotionChannel(listHost);
                fade = new MotionChannel(listHost);
                press = new MotionChannel(listHost);
                listHost.Paint += PaintList;
                listHost.Resize += (s, e) => {
                    if (measuredWidth != listHost.Width) MeasureRows();
                    wheel.Snap(Math.Min(scroll, MaxScroll));
                    listHost.Invalidate();
                };
                listHost.MouseMove += (s, e) => {
                    int index = HitRow(e.Y);
                    Highlight(index);
                };
                listHost.MouseLeave += (s, e) => { Highlight(-1); };
                listHost.MouseDown += (s, e) => {
                    if (e.Button != MouseButtons.Left) return;
                    int index = HitRow(e.Y);
                    if (index >= 0)
                    {
                        SelectRow(index);
                        press.Snap(1);
                        press.To(0, Motion.PressMs);
                        ActivateSelection();
                    }
                };
                listHost.MouseWheel += PaletteWheel;
                search.MouseWheel += PaletteWheel;
                emptyLabel = new Label { Text = "No matches. Try fewer words or a parameter ID.",
                    Dock = DockStyle.Fill, Font = Ui.Body, ForeColor = Ui.Muted, BackColor = Ui.ScarDeep,
                    TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false, Visible = false };
                listHost.Controls.Add(emptyLabel);
                // A native label repaints synchronously when its Text changes.
                // Coalesce result-count repaints with the rest of the palette.
                footer = new FluxPanel { Dock = DockStyle.Bottom, Height = Ui.S(36), BackColor = Ui.Obsidian,
                    AccessibleRole = AccessibleRole.StaticText };
                footer.Paint += (s, e) => TextRenderer.DrawText(e.Graphics, footerCaption, Ui.Small,
                    footer.ClientRectangle, Ui.Muted, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);

                Controls.Add(listHost);
                Controls.Add(footer);
                Controls.Add(searchHost);
                search.TextChanged += (s, e) => Refill();
                KeyDown += PaletteKey;
                search.KeyDown += PaletteKey;
                Paint += PaintFrame;
                Refill();
                Shown += (s, e) => search.Focus();
            }

            private void PaintFrame(object s, PaintEventArgs e)
            {
                var frame = new Rectangle(0, 0, Width - 1, Height - 1);
                using (var fill = new LinearGradientBrush(frame,
                    Ui.Blend(Ui.ScarDeep, Ui.Spectral, .025), Ui.Blend(Ui.ScarDeep, Ui.Ink, .12), 90f))
                    e.Graphics.FillRectangle(fill, frame);
                using (var path = Ui.Rounded(frame, Ui.S(10)))
                {
                    Ui.StrokePath(e.Graphics, path, Ui.Blend(Ui.Structure, Ui.Corruption, .28), 1.2f);
                    using (var pen = new Pen(Ui.WithAlpha(Ui.Spectral, 24), 1f))
                        e.Graphics.DrawLine(pen, Ui.S(16), 1, Width - Ui.S(16), 1);
                }
                TextRenderer.DrawText(e.Graphics, "FLUXFORM COMMAND", Ui.BrandSub,
                    new Rectangle(0, Ui.S(2), Width, Ui.S(14)), Ui.Faint,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.NoPrefix);
            }

            private void Refill()
            {
                rows.Clear();
                string needle = search.Text.Trim().ToUpperInvariant();
                string[] terms = needle.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                IEnumerable<PaletteCommand> results = all;
                if (terms.Length != 0)
                {
                    // Keep related results together. Exact identifiers and names
                    // precede titles, then matches across labels and breadcrumbs.
                    results = all.Select(c => new { Command = c, Rank = MatchRank(c, needle, terms) })
                        .Where(x => x.Rank >= 0).OrderBy(x => x.Rank)
                        // Favor browsing over a live cue with the same name.
                        .ThenByDescending(x => x.Command.BrowsesIdentity).Select(x => x.Command);
                }
                MatchCount = 0;
                foreach (var group in results.GroupBy(c => c.Group))
                {
                    rows.Add(group.Key);
                    foreach (var command in group) { rows.Add(command); MatchCount++; }
                }
                selected = FirstCommand(0);
                MeasureRows();
                wheel.Snap(0);
                hot = cooling = -1;
                emptyLabel.Visible = MatchCount == 0;
                footerCaption = MatchCount + (MatchCount == 1 ? " result" : " results") +
                    "      ↑ ↓  Move      Enter  Select      Esc  Close";
                listHost.AccessibleName = "Command results";
                listHost.AccessibleDescription = footer.AccessibleName = footerCaption;
                footer.Invalidate();
                UpdateSelectionLabel();
                listHost.Invalidate();
            }

            private void UpdateSelectionLabel()
            {
                search.AccessibleDescription = selected < 0 ? "No results" :
                    SelectedTitle + ". " + ((PaletteCommand)rows[selected]).Subtitle;
            }

            private static int MatchRank(PaletteCommand c, string needle, string[] terms)
            {
                foreach (string term in terms)
                    if (c.SearchIndex.IndexOf(term, StringComparison.Ordinal) < 0) return -1;
                const StringComparison cmp = StringComparison.OrdinalIgnoreCase;
                if (string.Equals(c.Technical, needle, cmp) || string.Equals(c.Title, needle, cmp) ||
                    string.Equals(c.Shortcut, needle, cmp)) return 0;
                if (c.Title.StartsWith(needle, cmp)) return 1;
                if (c.Title.IndexOf(needle, cmp) >= 0) return 2;
                foreach (string term in terms)
                    if (c.Title.IndexOf(term, cmp) < 0) return 4;
                return 3;
            }

            private int FirstCommand(int from)
            {
                for (int i = Math.Max(0, from); i < rows.Count; i++)
                    if (rows[i] is PaletteCommand) return i;
                return -1;
            }

            private int MaxScroll { get { return offsets.Count == 0 ? 0 : Math.Max(0, offsets[offsets.Count - 1] + Ui.S(4) - listHost.Height); } }

            private void MeasureRows()
            {
                measuredWidth = listHost.Width;
                int width = Math.Max(1, measuredWidth - Ui.S(72));
                offsets.Clear();
                int y = Ui.S(4);
                foreach (object row in rows)
                {
                    offsets.Add(y);
                    var command = row as PaletteCommand;
                    if (command == null) { y += Ui.S(29); continue; }
                    if (command.MeasuredWidth != width)
                    {
                        var size = TextRenderer.MeasureText(command.Subtitle, Ui.Small, new Size(width, 1000),
                            TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                        command.MeasuredHeight = Math.Max(Ui.S(50), Ui.S(34) + size.Height);
                        command.MeasuredWidth = width;
                    }
                    y += command.MeasuredHeight;
                }
                offsets.Add(y);
            }

            private int RowAt(int y)
            {
                int at = offsets.BinarySearch(y + scroll);
                return at >= 0 ? at : ~at - 1;
            }

            private int HitRow(int y)
            {
                int index = RowAt(y);
                return index < 0 || index >= rows.Count || rows[index] is string ? -1 : index;
            }

            private void SelectRow(int index)
            {
                if (index < 0 || index >= rows.Count || rows[index] is string) return;
                selected = index;
                UpdateSelectionLabel();
                listHost.Invalidate();
            }

            private void MoveSelection(int direction)
            {
                if (rows.Count == 0) return;
                int index = selected < 0 ? FirstCommand(0) : selected;
                for (int step = 0; step < rows.Count; step++)
                {
                    index += direction;
                    if (index < 0) index = rows.Count - 1;
                    if (index >= rows.Count) index = 0;
                    if (rows[index] is PaletteCommand) break;
                }
                selected = index;
                UpdateSelectionLabel();
                EnsureVisible();
                listHost.Invalidate();
            }

            private void EnsureVisible()
            {
                if (selected < 0) return;
                int y = scroll;
                if (offsets[selected] < y + Ui.S(4)) y = offsets[selected] - Ui.S(4);
                if (offsets[selected + 1] > y + listHost.Height - Ui.S(4)) y = offsets[selected + 1] + Ui.S(4) - listHost.Height;
                wheel.Snap(Math.Max(0, Math.Min(MaxScroll, y)));
            }

            private void PaletteWheel(object s, MouseEventArgs e)
            {
                wheel.To(Math.Max(0, Math.Min(MaxScroll, (int)wheel.Target - e.Delta)), Motion.HoverMs);
                listHost.Invalidate();
                var handled = e as HandledMouseEventArgs;
                if (handled != null) handled.Handled = true;
            }

            internal void TestInput(int kind)
            {
                if (kind==0)
                {
                    int y=0;
                    while(y<listHost.Height && HitRow(y)<0) y++;
                    typeof(Control).GetMethod("OnMouseDown", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                        .Invoke(listHost,new object[]{new MouseEventArgs(MouseButtons.Left,1,24,y,0)});
                }
                else PaletteKey(search,new KeyEventArgs(kind==2 ? Keys.Escape : Keys.Enter));
            }

            private void CompleteInstructionTip()
            {
                var bubble = instructionTip;
                instructionTip = null;
                if (bubble != null && !bubble.IsDisposed) bubble.FadeOutAndCloseDetached(owner);
            }

            private void PaletteKey(object s, KeyEventArgs e)
            {
                if (closingPalette) { e.SuppressKeyPress = true; return; }
                if (e.KeyCode == Keys.Escape) { closingPalette = true; e.SuppressKeyPress = true; CompleteInstructionTip(); Close(); }
                else if (e.KeyCode == Keys.Enter) { ActivateSelection(); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Down) { MoveSelection(1); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Up) { MoveSelection(-1); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.PageDown) { for (int i = 0; i < 6; i++) MoveSelection(1); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.PageUp) { for (int i = 0; i < 6; i++) MoveSelection(-1); e.SuppressKeyPress = true; }
            }

            private void ActivateSelection()
            {
                if (closingPalette || IsDisposed || Disposing || owner.IsDisposed || owner.Disposing) return;
                if (selected < 0 || selected >= rows.Count) return;
                var command = rows[selected] as PaletteCommand;
                if (command == null) return;
                if (!command.Enabled) { listHost.Invalidate(); return; }
                closingPalette = true;
                CompleteInstructionTip();
                ClosingSurface.Fade(this, owner, Opacity);
                Close();
                if (!owner.IsDisposed && !owner.Disposing && owner.IsHandleCreated)
                    owner.BeginInvoke(new Action(() => { if (!owner.IsDisposed && !owner.Disposing) command.Action(); }));
            }

            private void PaintList(object s, PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int width = listHost.Width - Ui.S(20);
                for (int i = Math.Max(0, RowAt(0)); i < rows.Count; i++)
                {
                    int position = offsets[i] - scroll;
                    int h = offsets[i + 1] - offsets[i];
                    if (position + h > 0 && position < listHost.Height)
                    {
                        var row = rows[i];
                        if (row is string)
                        {
                            TextRenderer.DrawText(g, ((string)row).ToUpperInvariant(), Ui.SmallStrong,
                                new Rectangle(Ui.S(14), position + Ui.S(8), width, h - Ui.S(8)), Ui.GoldDim,
                                TextFormatFlags.Left | TextFormatFlags.NoPrefix);
                        }
                        else
                        {
                            var command = (PaletteCommand)row;
                            bool isSelected = i == selected;
                            double light = i == hot ? glow.Value : i == cooling ? fade.Value : 0;
                            var r = new Rectangle(Ui.S(8), position + 1, width, h - 2);
                            if (isSelected) r.Inflate(-(int)Math.Round(press.Value * Ui.S(3)), 0);
                            if (isSelected || light > 0)
                                using (var path = Ui.Rounded(r, Ui.S(7)))
                                {
                                    if (isSelected)
                                        using (var brush = new LinearGradientBrush(r, Ui.Blend(Ui.CarbonRaised, Ui.Gold, .055), Ui.CarbonRaised, 90f))
                                            g.FillPath(brush, path);
                                    else Ui.FillPath(g, path, Ui.Blend(Ui.ScarDeep, Ui.Spectral, .08 * light));
                                    if (isSelected) Ui.StrokePath(g, path, Ui.Blend(Prism.Edge, Ui.Gold, .4), 1f);
                                }
                            Color primary = command.Enabled ? (isSelected ? Ui.GoldDim : Ui.Spectral) : Ui.Faint;
                            int x = r.X + Ui.S(12);
                            var icon = command.Icon;
                            if (icon == FluxIcon.None)
                                icon = command.Group == "Session" ? FluxIcon.Studio :
                                    command.Group == "Director cues" ? FluxIcon.Profiles :
                                    command.Group == "Identity" ? FluxIcon.Person :
                                    command.Group == "Refinement" || command.Group == "Refinement presets" ? FluxIcon.Refinement :
                                    command.Group == "Makeup looks" ? FluxIcon.Makeup :
                                    command.Group == "Performance" ? FluxIcon.Performance :
                                    command.Group == "Edit" ? FluxIcon.Undo : FluxIcon.Command;
                            int iconSize = Ui.S(17);
                            FluxIcons.Draw(g, icon, new Rectangle(x, r.Y + Ui.S(5), iconSize, iconSize),
                                command.Enabled ? Ui.Blend(Ui.Muted, primary, isSelected ? .85 : .28) : Ui.Faint, Math.Max(1.4f, Ui.S(1.4f)));
                            x += iconSize + Ui.S(10);
                            int shortcutWidth = 0;
                            if (command.Shortcut != null)
                            {
                                shortcutWidth = TextRenderer.MeasureText(command.Shortcut, Ui.SmallStrong).Width + Ui.S(18);
                                var key = new Rectangle(r.Right - shortcutWidth, r.Y + Ui.S(4), shortcutWidth - Ui.S(10), Ui.S(20));
                                using (var keyPath = Ui.Rounded(key, Ui.S(5)))
                                {
                                    Ui.FillPath(g, keyPath, Ui.Obsidian);
                                    Ui.StrokePath(g, keyPath, Ui.Structure, 1f);
                                }
                                TextRenderer.DrawText(g, command.Shortcut, Ui.SmallStrong, key, Ui.GoldDim,
                                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                            }
                            TextRenderer.DrawText(g, command.Title, Ui.BodyStrong,
                                new Rectangle(x, r.Y + Ui.S(4), Math.Max(1, r.Right - x - Ui.S(12) - shortcutWidth), Ui.S(20)), primary,
                                TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis);
                            TextRenderer.DrawText(g, command.Subtitle, Ui.Small,
                                new Rectangle(x, r.Y + Ui.S(25), Math.Max(1, listHost.Width - Ui.S(72)), r.Height - Ui.S(27)),
                                command.Enabled ? Ui.Muted : Ui.Faint,
                                TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                        }
                    }
                    if (position + h >= listHost.Height) break;
                }
                if (MaxScroll > 0)
                {
                    int rail = listHost.Height - Ui.S(6);
                    int thumb = Math.Min(rail, Math.Max(Ui.S(22), (int)((long)rail * rail / (rail + MaxScroll))));
                    int top = Ui.S(3) + (int)((long)(rail - thumb) * scroll / MaxScroll);
                    using (var ink = new SolidBrush(Ui.Blend(Ui.Structure, Ui.GoldDim, .55)))
                        g.FillRectangle(ink, listHost.Width - Ui.S(7), top, Ui.S(3), thumb);
                }
            }
        }

        // ---------------- visual audit harness ----------------

        private async Task VisualAudit(string outputFolder, string sizeSpec)
        {
            bool auditOriginalCuesExpanded = directorCuesExpanded;
            voiceDevicesQueried = true;
            voicePrewarmEnabled = false;
            try
            {
                Directory.CreateDirectory(outputFolder);
                int requestedWidth = 1600, requestedHeight = 940;
                var parts = (sizeSpec ?? "").ToLowerInvariant().Split('x');
                if (parts.Length == 2)
                {
                    int.TryParse(parts[0], out requestedWidth);
                    int.TryParse(parts[1], out requestedHeight);
                }
                PlaceOnPrimary(requestedWidth, requestedHeight);
                await Task.Delay(300);
                var manifest = new List<object>();
                Action<Control, string, string> surfaceShot = (control, name, note) => {
                    string file = Path.Combine(outputFolder, name + ".png");
                    control.Refresh();
                    CaptureHandle(control.Handle, file);
                    manifest.Add(new Dictionary<string, object> {
                        { "state", name }, { "file", file }, { "note", note }, { "scale", Ui.Scale },
                        { "compact", compactLayout }, { "motion_mode", Motion.Mode.ToString() } });
                };
                Func<Control, object> controlGeometry = control => {
                    if (control == null) return null;
                    float scale = Ui.Scale <= 0 ? 1f : Ui.Scale;
                    return new Dictionary<string, object> {
                        { "x", control.Left / scale }, { "y", control.Top / scale },
                        { "width", control.Width / scale }, { "height", control.Height / scale },
                        { "visible", control.Visible }
                    };
                };
                Func<object> studioGeometry = () => new Dictionary<string, object> {
                    { "bar", controlGeometry(studioBar) }, { "look_button", controlGeometry(lookButton) },
                    { "camera", controlGeometry(cameraSelect) }, { "cue_toggle", controlGeometry(cueDeckToggle) },
                    { "capture", controlGeometry(captureMetric) }, { "transform", controlGeometry(transformMetric) },
                    { "output", controlGeometry(outputButton) }, { "output_menu", controlGeometry(outputMenuButton) },
                    { "privacy_cut", controlGeometry(privacyCutControl) }, { "session", controlGeometry(sessionButton) }
                };
                Func<string, string, Task> shot = async (name, note) => {
                    LayoutShell();
                    Refresh();
                    await Task.Delay(200);
                    string file = Path.Combine(outputFolder, name + ".png");
                    CaptureHandle(Handle, file);
                    manifest.Add(new Dictionary<string, object> {
                        { "state", name }, { "file", file }, { "note", note },
                        { "client", ClientSize.Width + "x" + ClientSize.Height }, { "outer", Width + "x" + Height },
                        { "compact", compactLayout }, { "scale", Ui.Scale }, { "scale_simulated", Ui.ScaleSimulated },
                        { "device_scale", Ui.DeviceScale }, { "chip", previewChip.Text },
                        { "studio_footer", studioGeometry() }
                    });
                };
                // The included collection seeds into the isolated audit state exactly as on first run.
                int auditGenesisCreated;
                GenesisCatalog.Seed(root, false, out auditGenesisCreated);
                // Authorized procedural fixtures only.
                string faces = IdentityStore.FaceLibraryFolder(root);
                Directory.CreateDirectory(faces);
                var fixtures = new List<string>();
                // Developer fixtures come from FLUXFORM_FIXTURE_DIR (for example the
                // repository's tests/generated folder), never from the consumer library.
                string fixtureDir = Environment.GetEnvironmentVariable("FLUXFORM_FIXTURE_DIR");
                foreach (string candidate in new[] { "art0.png", "art1.png" })
                {
                    string path = Path.Combine(faces, candidate);
                    if (!string.IsNullOrWhiteSpace(fixtureDir) && File.Exists(Path.Combine(fixtureDir, candidate)))
                        path = Path.Combine(fixtureDir, candidate);
                    if (File.Exists(path)) fixtures.Add(path);
                }
                cameras.Clear();
                camera = null;
                avatar = null;
                directorCuesExpanded = false;
                Navigate("Studio");
                await shot("studio-first-run", "No camera selected; standby names the prerequisite and the cue rail starts collapsed");
                var replay = new CameraChoice { Id = "cam-" + new string('0', 24), Backend = "msmf", Name = "Replay fixture camera", Class = "virtual" };
                cameras.Add(replay);
                SelectCamera(replay);
                if (fixtures.Count != 0) avatar = fixtures[0];
                if (IdentityStore.List(root).Count(x => x.Valid) == 0 && fixtures.Count != 0)
                {
                    string pathA;
                    var values = Profiles.Neutral();
                    values["jaw_width"] = -18;
                    var a = TourIdentity("Replay fixture A", fixtures[0], values, out pathA);
                    if (fixtures.Count > 1) { string pathB; TourIdentity("Replay fixture B — Ünïcødé", fixtures[1], Profiles.Neutral(), out pathB); }
                    MarkIdentitySaved(a, pathA);
                }
                else
                {
                    var first = IdentityStore.List(root).FirstOrDefault(x => x.Valid);
                    if (first != null) { activeIdentity = first.Record.Clone(); activeIdentityFile = first.Path; avatar = IdentityStore.ResolveAvatar(root, first.Record) ?? avatar; }
                }
                var auditCues = IdentityStore.List(root).Where(x => x.Valid).Take(2).ToList();
                for (int auditCue = 0; auditCue < auditCues.Count && auditCue < 2; auditCue++)
                    directorCueIds[auditCue == 0 ? 0 : 3] = auditCues[auditCue].Record.Id;
                Navigate("Studio");
                await shot("studio-ready", "Returning user: camera, identity and Start camera visible; populated FLUX//DIRECTOR cues remain live while the rail is collapsed");
                // State A is an operational composition, not the generated
                // illustration's subject or pixels.  Start the authorized
                // synthetic demo through the real session path and wait for a
                // verified frame where the isolated dependency inventory permits.
                Start(true);
                var frameDeadline = DateTime.UtcNow.AddSeconds(90);
                while (engine != null && !sessionHadFrame && DateTime.UtcNow < frameDeadline)
                    await Task.Delay(500);
                // A missing-dependency start deliberately routes to the setup
                // workspace in production.  Composition evidence must return to
                // Studio either way rather than inheriting that navigation.
                Navigate("Studio");
                await shot("studio-transforming", sessionHadFrame ?
                    "State A: verified synthetic transformation with cue and voice rows hidden; uninterrupted video-only Studio" :
                    "State A requested through the real synthetic path; no verified frame arrived before the bounded visual-audit deadline");
                if (cueDeckToggle != null) cueDeckToggle.PerformClick();
                await shot("studio-cues-expanded", "Studio cue-rail toggle used: FLUX//DIRECTOR cue tiles visible and the preview yields vertical space");
                // Harness-only presenter fixture: production telemetry is not
                // synthesized or intercepted here; the audit fills the same
                // presentation snapshot the live presenter already owns so all
                // four row combinations can be inspected at native resolution.
                voiceStrip.SetPresentation(new VoiceStudioStrip.Presentation {
                    Status = "Voice converting", Model = "Deffy", InputAvailable = true, OutputAvailable = true,
                    InputDb = -18, OutputDb = -21, InputPeakDb = -7, OutputPeakDb = -9, LatencyMs = 84 });
                voiceStripShown = true;
                await shot("studio-cues-voice-expanded", "State B: eight DIRECTOR cues above the independent VOXTRIX row; the preview yields exactly both row heights");
                if (cueDeckToggle != null) cueDeckToggle.PerformClick();
                await shot("studio-voice-only", "VOXTRIX row without DIRECTOR cues: independent rows keep their own visibility and spacing");
                // SYMMETRIX before/after comparison instrument: expand the section
                // so the authored empty state enters the audited composition, then
                // exercise the real capture and hold paths where verified output
                // permits.  No state is synthesized — capture and hold run through
                // the same operator entry points the buttons raise.
                voiceStripShown = false;
                if (symmetrixCompareToggle != null && !symmetrixCompareToggle.IsDisposed && !symmetrixCompareExpanded)
                    symmetrixCompareToggle.PerformClick();
                await Task.Delay(200);
                if (lookScroll != null) lookScroll.ScrollTo(100000);
                await shot("studio-symmetrix-compare-empty", "SYMMETRIX Before / After expanded: the empty instrument names the capture step and the privacy boundary");
                if (symmetrixComparePanel != null && sessionHadFrame)
                {
                    // The audit session is synthetic, so capture MUST refuse here —
                    // authored-before comparison of demo input would be dishonest
                    // evidence.  These shots document that refusal surface and that
                    // the reason wraps in full rather than clipping.
                    CaptureSymmetrixCompareReference(symmetrixComparePanel);
                    await Task.Delay(200);
                    if (lookScroll != null) lookScroll.ScrollTo(100000);
                    await shot("studio-symmetrix-compare-refused", "Capture correctly refuses synthetic/demo input through the real validation lattice; the refusal reason wraps in full");
                }
                // The comparison rendering itself (divider grip, before/after tags,
                // rounded interior) cannot be evidenced through the synthetic
                // session, so the audit composes the instrument offline: the REAL
                // controller and panel, driven with a constructed-but-fully-valid
                // facts snapshot and the authorized fixture art — the same
                // presenter-fixture pattern the voice strip uses.  TryCapture and
                // TryBeginHold validation run for real; only frame provenance is
                // harness-constructed.
                using (var compareProbe = new SymmetrixCompareController())
                {
                    Bitmap probeBefore = null, probeAfter = null;
                    try
                    {
                        string probeFace = fixtures.Count == 0 ? null : fixtures[0];
                        if (probeFace != null && File.Exists(probeFace))
                        {
                            using (var source = new Bitmap(probeFace))
                            {
                                probeBefore = new Bitmap(source, new Size(320, 240));
                                probeAfter = new Bitmap(source, new Size(320, 240));
                            }
                        }
                        else
                        {
                            probeBefore = new Bitmap(320, 240);
                            probeAfter = new Bitmap(320, 240);
                            using (var g = Graphics.FromImage(probeBefore)) g.Clear(Color.FromArgb(112, 118, 124));
                            using (var g = Graphics.FromImage(probeAfter)) g.Clear(Color.FromArgb(112, 118, 124));
                        }
                        // The after side shifts warm-dark so the divider comparison
                        // reads as a treatment difference rather than two copies.
                        // Ownership of the warmed bitmap transfers to probeAfter
                        // (disposed in the finally below) — a using here would
                        // dispose it out from under the comparison.
                        var warm = new Bitmap(probeAfter.Width, probeAfter.Height);
                        using (var g = Graphics.FromImage(warm))
                        {
                            var matrix = new System.Drawing.Imaging.ColorMatrix(new[] {
                                new[] { 1.08f, 0f, 0f, 0f, 0f },
                                new[] { 0f, 0.97f, 0f, 0f, 0f },
                                new[] { 0f, 0f, 0.82f, 0f, 0f },
                                new[] { 0f, 0f, 0f, 1f, 0f },
                                new[] { 0f, 0f, 0f, 0f, 1f } });
                            var attributes = new System.Drawing.Imaging.ImageAttributes();
                            attributes.SetColorMatrix(matrix);
                            g.DrawImage(probeAfter, new Rectangle(0, 0, warm.Width, warm.Height),
                                0, 0, probeAfter.Width, probeAfter.Height, GraphicsUnit.Pixel, attributes);
                        }
                        probeAfter.Dispose();
                        probeAfter = warm;
                        Func<Bitmap, SymmetrixCompareFrameFacts> probeFacts = bitmap => {
                            long now = System.Diagnostics.Stopwatch.GetTimestamp();
                            long future = now + System.Diagnostics.Stopwatch.Frequency * 30;
                            return new SymmetrixCompareFrameFacts {
                                Bitmap = bitmap, BitmapCurrent = true, EngineRunning = true, SameEngineSession = true,
                                Applying = false, HeldFrame = false, PassthroughFrame = false, ManualCameraFrame = false,
                                SyntheticOrDemo = false, IdentityTransition = false, ProgramBlack = false,
                                UncertainOutput = false, VerifiedOutput = true, RequireAcknowledgement = true,
                                NowQpc = now, FrameDeadlineQpc = future, CaptureDeadlineQpc = future,
                                FrameSequence = 42, FrameGeneration = 3, ExpectedFrameGeneration = 3,
                                FrameRevision = 7, RequestedRevision = 7, AppliedRevision = 7,
                                AvatarGeneration = 2, ExpectedAvatarGeneration = 2
                            };
                        };
                        string probeError;
                        bool probeCaptured = compareProbe.TryCapture(probeFacts(probeBefore), out probeError);
                        bool probeHeld = probeCaptured && compareProbe.TryBeginHold(probeFacts(probeAfter), out probeError);
                        // After-side payload: top-down BGR rows exactly as the live
                        // verified-output events carry them.
                        byte[] probePayload;
                        using (var locked = new Bitmap(probeAfter.Width, probeAfter.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb))
                        {
                            using (var g = Graphics.FromImage(locked))
                                g.DrawImageUnscaled(probeAfter, 0, 0);
                            var area = new Rectangle(0, 0, locked.Width, locked.Height);
                            var bits = locked.LockBits(area, System.Drawing.Imaging.ImageLockMode.ReadOnly,
                                System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                            try
                            {
                                probePayload = new byte[locked.Width * 3 * locked.Height];
                                int rowBytes = locked.Width * 3;
                                for (int y = 0; y < locked.Height; y++)
                                    System.Runtime.InteropServices.Marshal.Copy(bits.Scan0 + y * bits.Stride, probePayload, y * rowBytes, rowBytes);
                            }
                            finally { locked.UnlockBits(bits); }
                        }
                        var probeEvent = new ProgramOutputEvent {
                            Kind = ProgramOutputEventKind.Present, Width = probeAfter.Width, Height = probeAfter.Height,
                            Stride = probeAfter.Width * 3, PayloadFormat = ProgramOutputPayloadFormat.Bgr24,
                            Payload = probePayload, Sequence = 42, PayloadHash = "audit-fixture",
                            Held = false, Passthrough = false, ManualCamera = false };
                        if (probeCaptured)
                        {
                            Color probeTone = Materials.BaseTone(MaterialKind.BrushedPanel);
                            using (var instrument = new SymmetrixComparePanel(compareProbe, () => probeEvent) {
                                Width = Math.Max(Ui.S(190), symmetrixInspectorRowWidth), Height = Ui.S(224) })
                            using (var host = new Form {
                                FormBorderStyle = FormBorderStyle.None, StartPosition = FormStartPosition.Manual,
                                BackColor = probeTone, ShowInTaskbar = false,
                                Width = instrument.Width + Ui.S(24), Height = instrument.Height + Ui.S(24) })
                            {
                                host.Location = new Point(Math.Max(0, Left + 40), Math.Max(0, Top + 60));
                                instrument.Location = new Point(Ui.S(12), Ui.S(12));
                                host.Controls.Add(instrument);
                                host.Show(this);
                                instrument.SetCompareState(true, false, "Before reference is ready.");
                                await Task.Delay(300);
                                string readyFile = Path.Combine(outputFolder, "symmetrix-instrument-ready.png");
                                CaptureHandle(host.Handle, readyFile);
                                manifest.Add(new Dictionary<string, object> {
                                    { "state", "symmetrix-instrument-ready" }, { "file", readyFile },
                                    { "note", "Offline instrument composition: reference captured through the real controller validation; idle state names the hold interaction" },
                                    { "scale", Ui.Scale } });
                                if (probeHeld)
                                {
                                    instrument.SetCompareState(true, true, "Comparing the frozen before reference with current verified output.");
                                    await Task.Delay(300);
                                    string holdFile = Path.Combine(outputFolder, "symmetrix-instrument-holding.png");
                                    CaptureHandle(host.Handle, holdFile);
                                    manifest.Add(new Dictionary<string, object> {
                                        { "state", "symmetrix-instrument-holding" }, { "file", holdFile },
                                        { "note", "Offline instrument composition: real controller hold render — frozen before beside current after, divider grip, stage tags, rounded interior" },
                                        { "scale", Ui.Scale } });
                                    compareProbe.EndHold();
                                }
                                host.Close();
                            }
                        }
                    }
                    finally
                    {
                        if (probeBefore != null) probeBefore.Dispose();
                        if (probeAfter != null) probeAfter.Dispose();
                    }
                }
                SetLookInspectorCollapsed(true);
                await shot("studio-look-collapsed", "Your look collapsed for this UI session: the live result reclaims the inspector width and the footer exposes the restore control");
                SetLookInspectorCollapsed(false);
                if (engine != null)
                {
                    Stop();
                    await Task.Delay(700);
                }
                Navigate("Avatars");
                await shot("edit-face-source", "Edit look › Face source");
                refinementRegion = "Face shape";
                Navigate("Refinement");
                var jaw = DescendantControls<PrecisionControl>(right).FirstOrDefault(c => c.ParameterKey == "jaw_width");
                if (jaw != null) jaw.Focus();
                await Task.Delay(250);
                await shot("edit-refinement-anatomy", "Edit look › Refinement, keyboard focus on Jaw width");
                refinementRegion = "Eyes";
                Navigate("Refinement");
                await shot("edit-refinement-eyes", "Eyes region");
                refinementRegion = "Nose";
                Navigate("Refinement");
                await shot("edit-refinement-nose", "Nose region");
                refinementRegion = "Lips";
                Navigate("Refinement");
                await shot("edit-refinement-lips", "Lips region");
                refinementRegion = "Skin";
                Navigate("Refinement");
                await shot("edit-refinement-skin", "Skin region");
                refinementRegion = "Face shape";
                refinementAllOpen = true;
                Navigate("Refinement");
                await shot("edit-refinement-all-parameters", "All parameters disclosure expanded (registry surface)");
                refinementAllOpen = false;
                refinementSearch = "iris";
                Navigate("Refinement");
                await shot("edit-refinement-search", "Parameter search auto-expands matches");
                refinementSearch = "";
                // §13 motion evidence: the SPECTRIX influence activation captured as
                // a timestamped sequence.  Focus moves the crimson heat-focus from
                // one anatomy target to another through the MotionChannel spring —
                // the sequence proves the transition is temporal, not a state snap.
                refinementRegion = "Face shape";
                Navigate("Refinement");
                var motionTarget = DescendantControls<PrecisionControl>(right).FirstOrDefault(c => c.ParameterKey == "chin_length");
                var motionClock = System.Diagnostics.Stopwatch.StartNew();
                if (motionTarget != null) motionTarget.Focus();
                // Instrumented evidence, not just frames: the MotionChannel value is
                // sampled on the UI thread at measured instants.  A snap transition
                // would read 1.0 at the first sample; the spring reads near zero and
                // climbs — capture latency cannot race this because the samples are
                // synchronous reads of the channel itself.
                double v0 = spectrixSurface == null ? -1 : spectrixSurface.VisualAmount;
                long t0ms = motionClock.ElapsedMilliseconds;
                await Task.Delay(55);
                double v1 = spectrixSurface == null ? -1 : spectrixSurface.VisualAmount;
                long t1ms = motionClock.ElapsedMilliseconds;
                await Task.Delay(90);
                double v2 = spectrixSurface == null ? -1 : spectrixSurface.VisualAmount;
                long t2ms = motionClock.ElapsedMilliseconds;
                await Task.Delay(200);
                double v3 = spectrixSurface == null ? -1 : spectrixSurface.VisualAmount;
                long t3ms = motionClock.ElapsedMilliseconds;
                string series = "influence-amount t/v: " + t0ms + "ms/" + v0.ToString("0.000", CultureInfo.InvariantCulture) +
                    " " + t1ms + "ms/" + v1.ToString("0.000", CultureInfo.InvariantCulture) +
                    " " + t2ms + "ms/" + v2.ToString("0.000", CultureInfo.InvariantCulture) +
                    " " + t3ms + "ms/" + v3.ToString("0.000", CultureInfo.InvariantCulture);
                await shot("motion-spectrix-t0", "SPECTRIX activation — " + series);
                await shot("motion-spectrix-settle", "SPECTRIX activation settled — final amount " + v3.ToString("0.000", CultureInfo.InvariantCulture));
                Navigate("Makeup");
                await shot("edit-makeup", "Edit look › Makeup");
                makeupCustomizeOpen = true;
                Navigate("Makeup");
                await shot("edit-makeup-customize", "Makeup customize expanded: colors, intensity and per-feature controls");
                makeupCustomizeOpen = false;
                Navigate("HYBRATRIX");
                await shot("edit-hybratrix", "Edit look › HYBRATRIX software lighting (bypass-free neutral state)");
                geometry["hybratrix_brightness"] = 10;
                geometry["hybratrix_warmth"] = 35;
                geometry["hybratrix_contrast"] = 8;
                Navigate("HYBRATRIX");
                await shot("edit-hybratrix-warm", "Edit look › HYBRATRIX Warm Studio treatment");
                ApplySubsystemPreset("hybratrix", "Neutral");
                Navigate("Identities");
                await shot("identities", "Wardrobe");
                var auditFavorite = wardrobeEntries.FirstOrDefault(x => x.Valid && !IsActiveEntry(x));
                if (auditFavorite != null)
                {
                    ToggleIdentityFavorite(auditFavorite);
                    wardrobeFavorites.PerformClick();
                    await shot("identities-favorites", "Starred portrait filter · no identity applied");
                    wardrobeFavorites.PerformClick();
                    ToggleIdentityFavorite(auditFavorite);
                }
                identitySearch = "zzzz-no-match";
                RefreshWardrobe();
                await shot("identities-no-match", "Search with no results");
                identitySearch = "";
                RefreshWardrobe();
                if (RenderStudioAvailable)
                {
                    Navigate(DestRender);
                    await Task.Delay(350);
                    for (int i = 0; renderBusy && i < 60; i++) await Task.Delay(50);
                    ValidateRenderChoiceBounds();
                    await shot("render-studio", "Render Studio job selection and queue surface");
                    if (renderQueue.Items.Count == 0)
                    {
                        string previousStatus = renderStatus.Text;
                        try
                        {
                            string[] phases = { "running", "queued", "paused", "completed", "failed", "canceled" };
                            string[] names = { "Dusk", "Arc", "Prism", "First light", "Midnight", "Reflection" };
                            int[] frames = { 274, 0, 186, 1440, 48, 32 };
                            for (int i = 0; i < phases.Length; i++)
                                renderQueue.Items.Add(new Dictionary<string, object> {
                                    { "id", "audit-" + names[i] }, { "destination", names[i] + ".mp4" }, { "state", phases[i] },
                                    { "total_frames", i == 3 ? 1440 : 720 },
                                    { "workflow", i % 2 == 0 ? "transform" : "restore" },
                                    { "display_identity", i % 2 == 0 ? "LYRA" : "—" }, { "committed", frames[i] } });
                            RenderUpdateQueueEmpty();
                            renderQueue.SelectedIndex = 0;
                            renderStatus.Text = "Queue preview  ·  Sample exports";
                            LayoutShell();
                            if (renderQueue.ItemHeight > renderQueue.ClientSize.Height ||
                                renderQueueHeader.Bottom > renderQueue.Top)
                                throw new InvalidOperationException("Render queue clips its first job at " + renderQueue.Bounds);
                            surfaceShot(this, "render-studio-jobs", "Presentation fixtures only. No job submitted.");
                        }
                        finally
                        {
                            renderQueue.ClearItems();
                            RenderUpdateQueueEmpty();
                            renderStatus.Text = previousStatus;
                            RenderButtons();
                        }
                    }
                    // A real popup closes on focus loss. Capture its own window in
                    // this UI turn, before an unrelated activation can dismiss it.
                    using (var popup = renderWorkflow.OpenPopupAt(renderWorkflow, false))
                    {
                        if (popup == null || popup.IsDisposed || !popup.Visible ||
                            !popup.Controls.OfType<FluxList>().Any(list => list.Items.Count > 0))
                            throw new InvalidOperationException("Workflow picker did not open with a populated list.");
                        renderWorkflow.PopupEntrance.Complete();
                        popup.Refresh();
                        surfaceShot(popup, "dropdown-popup-open", "Workflow picker with owner-drawn selection");
                        popup.Close();
                    }
                }
                Navigate("Voice");
                await Task.Delay(400);
                await shot("voice", "Voice destination (" + (VoiceRuntimeProblem() == null ? "add-on present" : "add-on absent") + ")");
                if (VoiceRuntimeProblem() == null)
                {
                    await shot("voice-tuning-simple", "Voice tuning simple detail: conversion essentials only");
                    voicePresenceExpanded = true;
                    RefreshVoiceStudio();
                    await shot("voice-presence", "Voice presence bar expanded: mode switch on a single row");
                    voicePresenceExpanded = false;
                    RefreshVoiceStudio();
                    voiceTuningSimple = false;
                    voiceAdvancedOpen = true;
                    RebuildVoiceTuning(false);
                    if (compactLayout && !sheetOpen) ToggleSheet();
                    await shot("voice-advanced", "Voice tuning advanced detail with expert settings expanded");
                    var calibration = voiceTuningContent.Controls.Cast<Control>().FirstOrDefault(c => c.Text == "Calibration");
                    if (calibration != null)
                    {
                        voiceTuningScroll.FitContent();
                        voiceTuningScroll.ScrollTo(Math.Max(0, calibration.Top - Ui.S(8)));
                        await shot("voice-calibration", "Calibration and static comparison actions");
                        voiceTuningScroll.ResetScroll();
                    }
                    voiceTuningSimple = true;
                    voiceAdvancedOpen = false;
                    RebuildVoiceTuning(false);
                }
                var visualMetricsBackup = metrics == null ? null : new Dictionary<string, object>(metrics);
                var tempoAuditStages = new Dictionary<string, object> {
                    { "processing", TempoWindowStage(50.0, 58.0, 30) },
                    { "mouth_landmarks_warp", TempoWindowStage(13.0, 14.5, 30) },
                    { "ocular", TempoWindowStage(4.7, 5.8, 30) },
                    { "gpen_crop", TempoWindowStage(17.0, 27.0, 30) },
                    { "simswap", TempoWindowStage(1.1, 1.8, 30) },
                    { "composite", TempoWindowStage(8.8, 10.4, 30) },
                    { "composite.upload", TempoWindowStage(0.8, 1.1, 30) },
                    { "composite.mask_prep", TempoWindowStage(1.1, 1.9, 30) },
                    { "composite.mask_finish", TempoWindowStage(1.3, 3.2, 30) },
                    { "composite.warp", TempoWindowStage(3.1, 5.1, 30) },
                    { "composite.blend", TempoWindowStage(0.3, 0.4, 30) },
                    { "composite.download", TempoWindowStage(1.4, 2.6, 30) },
                    { "cuda_span.composite.warp", TempoWindowStage(4.2, 4.9, 3) },
                    { "cuda_span.composite.download", TempoWindowStage(1.6, 1.8, 3) }
                };
                // Offline visual evidence intentionally uses this labelled fixture;
                // production TEMPO consumes only live engine telemetry.
                metrics = TempoMetrics(30.0, 14.0, 50.0, 58.0, tempoAuditStages);
                metrics["cosmetrix_mean"] = 2.4;
                metrics["cosmetrix_p95"] = 3.1;
                foreach (string section in SettingsSections)
                {
                    Navigate(SectionPage(section));
                    await shot("settings-" + section.ToLowerInvariant().Replace(' ', '-'),
                        section == "Performance" ? "Settings › Performance — populated TEMPO validation fixture" : "Settings › " + section);
                    if (section == "Interface")
                    {
                        var reduce = right.Controls.OfType<FluxDropdown>().Single(row => row.AccessibleName == "Interface motion");
                        rightScroll.FitContent();
                        rightScroll.ScrollTo(Math.Max(0, reduce.Top - Ui.S(86)));
                        await shot("settings-motion", "Motion, layout and first-use tips");
                        rightScroll.ResetScroll();
                    }
                }
                metrics = visualMetricsBackup;
                // Destination-selection motion evidence.  These are genuine frames
                // of the running shell at measured instants after Navigate(); in
                // Static mode the intermediate frames document the intentional
                // absence of movement rather than a stalled animation.
                Action<string, string> snap = (name, note) => {
                    string file = Path.Combine(outputFolder, name + ".png");
                    CaptureHandle(Handle, file);
                    manifest.Add(new Dictionary<string, object> {
                        { "state", name }, { "file", file }, { "note", note },
                        { "client", ClientSize.Width + "x" + ClientSize.Height }, { "outer", Width + "x" + Height },
                        { "compact", compactLayout }, { "scale", Ui.Scale }, { "scale_simulated", Ui.ScaleSimulated },
                        { "device_scale", Ui.DeviceScale }, { "chip", previewChip.Text }, { "motion_mode", Motion.Mode.ToString() }
                    });
                };
                Navigate("Studio");
                await Task.Delay(450);
                Navigate("Identities");
                Refresh();
                await Task.Delay(35);
                snap("motion-destination-t35", "Destination selection 35 ms after navigation — interruptible slide/fade sample");
                await Task.Delay(70);
                snap("motion-destination-t105", "Destination selection 105 ms after navigation");
                await Task.Delay(110);
                snap("motion-destination-t215", "Destination selection 215 ms after navigation — settled");
                noticeQueue.Clear();
                notice.Dismiss();
                ShowNotice("Choose an identity to inspect its saved appearance and voice settings.", false);
                LayoutShell();
                notice.Entrance.Complete();
                snap("notice-toast-visible", "Notice above the active workspace");
                notice.Dismiss();
                using (var prompt = new FluxInputDialog("Save identity", "Identity name", "Use a recognizable wardrobe name.",
                    "LYRA", "Save identity", IdentityStore.NormalizeName, new FluxToggleRow { Text = "Include voice settings", Checked = true }))
                {
                    prompt.Show(this);
                    await Task.Delay(320);
                    surfaceShot(prompt, "identity-name-prompt", "Shared input well, optional toggle and action row");
                    prompt.Close();
                }
                using (var wizard = new FirstTransformationWizard(this))
                {
                    wizard.Show(this);
                    await Task.Delay(350);
                    var actionBounds = wizard.RectangleToClient(wizard.next.RectangleToScreen(wizard.next.ClientRectangle));
                    if (!wizard.ClientRectangle.Contains(actionBounds) || wizard.Region == null ||
                        !wizard.Region.IsVisible(actionBounds.Right - 1, actionBounds.Bottom - 1))
                        throw new InvalidOperationException("Wizard region clipped the action row.");
                    string[] onboardingShots = { "onboarding-welcome", "onboarding-environment", "onboarding-models",
                        "onboarding-camera", "onboarding-appearance", "onboarding-output" };
                    for (int onboardingStep = 0; onboardingStep < onboardingShots.Length; onboardingStep++)
                    {
                        if (onboardingStep > 0)
                        {
                            // Prime the state each step guards on so the walk
                            // captures every page: a camera for step three, a
                            // GENESIS portrait for the appearance gate.
                            if (onboardingStep == 4 && string.IsNullOrEmpty(avatar) && GenesisCatalog.Definitions.Length != 0)
                            {
                                string genesis = IdentityStore.ResolveReference(root, GenesisCatalog.Definitions[0].AssetReference);
                                if (System.IO.File.Exists(genesis)) avatar = genesis;
                            }
                            wizard.next.PerformClick();
                            if (onboardingStep == 1)
                            {
                                var layer = DescendantControls<WizardStepTransition>(wizard).FirstOrDefault();
                                var rail = DescendantControls<StepRail>(wizard).Single();
                                if (Motion.InteractionEnabled && layer == null)
                                    throw new InvalidOperationException("Wizard step did not capture its outgoing page.");
                                // Deterministic samples. PrintWindow latency is not animation time.
                                int priorSample = 0;
                                foreach (int ms in new[] { 35, 105, 215 })
                                {
                                    if (layer != null) layer.Phase.Advance(ms - priorSample);
                                    rail.Position.Advance(ms - priorSample);
                                    rail.Settle.Advance(ms - priorSample);
                                    surfaceShot(wizard, "motion-wizard-t" + ms, "Wizard channels advanced to " + ms + " ms");
                                    priorSample = ms;
                                }
                            }
                            await Task.Delay(350);
                        }
                        string file = Path.Combine(outputFolder, onboardingShots[onboardingStep] + ".png");
                        CaptureHandle(wizard.Handle, file);
                        manifest.Add(new Dictionary<string, object> {
                            { "state", onboardingShots[onboardingStep] }, { "file", file },
                            { "note", "First Transformation guided setup step " + (onboardingStep + 1) },
                            { "compact", compactLayout }, { "scale", Ui.Scale } });
                    }
                    wizard.Close();
                }
                MotionMode originalMotion = Motion.Mode;
                try
                {
                    Motion.ApplyMode(MotionMode.Static);
                    using (var wizard = new FirstTransformationWizard(this))
                    {
                        wizard.Show(this);
                        wizard.next.PerformClick();
                        if (DescendantControls<WizardStepTransition>(wizard).Any()) throw new InvalidOperationException("Static retained a wizard layer.");
                        surfaceShot(wizard, "motion-wizard-static", "Immediate first step change in Static mode");
                        wizard.Close();
                    }
                }
                finally { Motion.ApplyMode(originalMotion); }
                using (var palette = BuildCommandPaletteForm())
                {
                    palette.Show(this);
                    await Task.Delay(350);
                    CaptureHandle(palette.Handle, Path.Combine(outputFolder, "command-palette.png"));
                    manifest.Add(new Dictionary<string, object> {
                        { "state", "command-palette" }, { "file", Path.Combine(outputFolder, "command-palette.png") },
                        { "note", "Ctrl+K command palette, unfiltered" }, { "compact", compactLayout }, { "scale", Ui.Scale } });
                    var box = palette is PaletteSurface ? ((PaletteSurface)palette).SearchBox : palette.Controls.OfType<TextBox>().FirstOrDefault();
                    if (box != null && !box.IsDisposed && !palette.IsDisposed)
                    {
                        box.Text = "jaw";
                        await Task.Delay(350);
                        CaptureHandle(palette.Handle, Path.Combine(outputFolder, "command-palette-search.png"));
                        manifest.Add(new Dictionary<string, object> {
                            { "state", "command-palette-search" }, { "file", Path.Combine(outputFolder, "command-palette-search.png") },
                            { "note", "Palette filtered to jaw commands" }, { "compact", compactLayout }, { "scale", Ui.Scale } });
                    }
                    // Keyboard-interaction validation — genuine evidence, not a
                    // visual claim: clear the filter so the first row is the
                    // Studio destination, drive real key messages, then verify
                    // the command chain fired (palette dismissed, navigation
                    // arrived at Studio).  SendMessage targets the box directly:
                    // SendKeys depends on desktop foreground/activation state and
                    // makes an otherwise deterministic harness flaky in CI.
                    if (box != null && !box.IsDisposed && !palette.IsDisposed)
                    {
                        box.Text = "";
                        await Task.Delay(200);
                        palette.Activate();
                        box.Focus();
                        await Task.Delay(80);
                        IntPtr boxHandle = box.Handle;
                        SendMessage(boxHandle, 0x0100, (IntPtr)(int)Keys.Enter, IntPtr.Zero); // WM_KEYDOWN
                        SendMessage(boxHandle, 0x0101, (IntPtr)(int)Keys.Enter, IntPtr.Zero); // WM_KEYUP
                        await Task.Delay(500);
                        bool executed = (palette.IsDisposed || !palette.Visible) && destination == DestStudio && editor == null;
                        manifest.Add(new Dictionary<string, object> {
                            { "state", "command-palette-interaction" }, { "file", "" },
                            { "note", executed ? "PASS — Enter on the first row dismissed the palette and navigated to Studio (real key messages)"
                                : "FAIL — Enter did not complete the command chain" },
                            { "compact", compactLayout }, { "scale", Ui.Scale } });
                        if (!executed && !palette.IsDisposed && palette.Visible) palette.Close();
                    }
                    else if (!palette.IsDisposed) palette.Close();
                }
                Navigate("Studio");
                if (compactLayout)
                {
                    ToggleSheet();
                    await shot("studio-compact-sheet", "Compact window: Your look as a dismissible sheet");
                    ToggleSheet();
                    Navigate("Refinement");
                    await shot("edit-compact-controls", "Compact window: stacked editor");
                    editShowsPreview = true;
                    LayoutShell();
                    RefreshEditChrome();
                    await shot("edit-compact-preview", "Compact window: viewport toggle");
                    editShowsPreview = false;
                }
                if (body != null && body.Width > 0 && body.Height > 0)
                {
                    var capture = Stopwatch.StartNew();
                    using (var sample = new Bitmap(body.Width, body.Height))
                        body.DrawToBitmap(sample, new Rectangle(0, 0, body.Width, body.Height));
                    capture.Stop();
                    Motion.NoteDissolve(capture.ElapsedMilliseconds, (long)body.Width * body.Height, engine != null, engine != null ? "live session would skip the veil" : "single capture sample");
                }
                File.WriteAllText(Path.Combine(outputFolder, "visual-audit.json"),
                    new JavaScriptSerializer().Serialize(new Dictionary<string, object> {
                        { "result", "captured" }, { "version", Version }, { "items", manifest },
                        { "dissolve_ms", Motion.LastDissolveMilliseconds },
                        { "dissolve_pixels", Motion.LastDissolvePixels },
                        { "dissolve_skipped", Motion.LastDissolveSkipped },
                        { "dissolve_reason", Motion.LastDissolveReason ?? "" }
                    }));
            }
            catch (Exception error)
            {
                File.WriteAllText(Path.Combine(outputFolder, "visual-audit-error.txt"), error.ToString());
                Environment.ExitCode = 2;
            }
            finally
            {
                voiceStripShown = false;
                if (lookInspectorCollapsed) lookInspectorCollapsed = false;
                if (directorCuesExpanded != auditOriginalCuesExpanded)
                {
                    directorCuesExpanded = auditOriginalCuesExpanded;
                    Remember();
                }
                Close();
            }
        }
    }
}
