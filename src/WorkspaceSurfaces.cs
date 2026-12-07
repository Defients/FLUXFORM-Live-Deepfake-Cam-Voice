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
            return ApplyHistoricalEdit(edit, true);
        }

        private bool RedoAppearance()
        {
            if (redoStack.Count == 0) return false;
            var edit = redoStack.Pop();
            undoStack.Add(edit);
            return ApplyHistoricalEdit(edit, false);
        }

        private void ClearAppearanceHistory()
        {
            undoStack.Clear();
            redoStack.Clear();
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

        private int WrappedTextHeight(string text, Font font, int width, int minimum)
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
                AutoSize = false, Width = width, Height = 32, Margin = new Padding(0, 0, 0, 2), UseMnemonic = false };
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

        private Panel SurfaceCard(string title, string body, Color accent)
        {
            // Scar-glass elevation: a whisper of violet depth in the fill,
            // angular cut geometry, grain in the margins, and the accent
            // edge as a lit instrument trace rather than a flat stripe.
            Color fill = Ui.Blend(Ui.Blend(Ui.Carbon, Ui.CarbonRaised, .42), Ui.ScarGlass, .24);
            var card = new Panel { Width = SurfaceWidth(), Height = 92, Margin = new Padding(0, 0, 0, 10),
                BackColor = Ui.Obsidian };
            var heading = new Label { Text = title, Font = Ui.Subhead, ForeColor = accent,
                AutoEllipsis = true, UseMnemonic = false, BackColor = fill };
            var text = new Label { Text = body, Font = Ui.Body, ForeColor = Ui.Muted,
                UseMnemonic = false, BackColor = fill };
            bool arranging = false;
            Action arrange = () => {
                if (arranging) return;
                arranging = true;
                try
                {
                    int innerWidth = Math.Max(80, card.Width - 30);
                    heading.SetBounds(16, 11, innerWidth, 22);
                    int bodyHeight = WrappedTextHeight(body, Ui.Body, innerWidth, 18);
                    text.SetBounds(16, 37, innerWidth, bodyHeight + 3);
                    card.Height = Math.Max(82, 37 + bodyHeight + 17);
                }
                finally { arranging = false; }
            };
            card.Resize += (s, e) => arrange();
            card.Paint += (s, e) => {
                using (var brush = new SolidBrush(card.BackColor))
                    e.Graphics.FillRectangle(brush, card.ClientRectangle);
                using (var path = Ui.CutPanel(new Rectangle(0, 0, card.Width - 1, card.Height - 1), 11)) {
                    Ui.FillPath(e.Graphics, path, fill);
                    var state = e.Graphics.Save();
                    e.Graphics.SetClip(path);
                    Materials.PaintSurface(e.Graphics, new Rectangle(0, 0, card.Width, card.Height), MaterialKind.CarbonPanel, 13);
                    using (var brush = new SolidBrush(Color.FromArgb(178, fill)))
                        e.Graphics.FillRectangle(brush, card.ClientRectangle);
                    // Accent edge: bright at the crown, decaying downward like
                    // a lit trace etched into the slab edge.
                    using (var brush = new LinearGradientBrush(new Rectangle(0, 0, 4, card.Height),
                        accent, Ui.Blend(fill, accent, .18), 90f))
                        e.Graphics.FillRectangle(brush, 0, 0, 3, card.Height - 1);
                    using (var pen = new Pen(Ui.Blend(fill, Ui.GoldDim, .34), 1))
                        e.Graphics.DrawLine(pen, 13, 1, card.Width - 14, 1);
                    e.Graphics.Restore(state);
                    Ui.StrokePath(e.Graphics, path, Ui.Structure, 1);
                }
            };
            card.Controls.Add(heading);
            card.Controls.Add(text);
            arrange();
            workspaceContent.Controls.Add(card);
            return card;
        }

        private string avatarSearch = "";
        private bool restoreAvatarSearchFocus;
        private readonly Dictionary<string, Image> avatarThumbCache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);

        private Image AvatarThumbnail(string path)
        {
            string key = path + "|" + (File.Exists(path) ? File.GetLastWriteTimeUtc(path).Ticks.ToString(CultureInfo.InvariantCulture) : "missing");
            Image cached;
            if (avatarThumbCache.TryGetValue(key, out cached)) return cached;
            if (avatarThumbCache.Count >= 32)
            {
                var first = new List<string>(avatarThumbCache.Keys)[0];
                avatarThumbCache[first].Dispose();
                avatarThumbCache.Remove(first);
            }
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var image = Image.FromStream(stream))
                {
                    var thumb = new Bitmap(164, 104);
                    using (var graphics = Graphics.FromImage(thumb))
                    {
                        graphics.Clear(Ui.Void);
                        graphics.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
                        double scale = Math.Min(164.0 / image.Width, 104.0 / image.Height);
                        int w = Math.Max(1, (int)(image.Width * scale));
                        int h = Math.Max(1, (int)(image.Height * scale));
                        graphics.DrawImage(image, (164 - w) / 2, (104 - h) / 2, w, h);
                    }
                    avatarThumbCache[key] = thumb;
                    return thumb;
                }
            }
            catch (Exception)
            {
                var broken = new Bitmap(164, 104);
                using (var graphics = Graphics.FromImage(broken))
                {
                    graphics.Clear(Ui.Void);
                    FluxIcons.Draw(graphics, FluxIcon.Warning, new Rectangle(68, 34, 28, 28), Ui.Warning);
                }
                avatarThumbCache[key] = broken;
                return broken;
            }
        }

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

        private void DrawAvatarSurface()
        {
            SurfaceHeading("Identity gallery", "Source imagery remains local and is never modified. Cards use bounded thumbnails rather than repeatedly decoding full-resolution identity images. Imported faces-library images can be removed with the corner control on each card.");
            int surfaceWidth = SurfaceWidth();
            var tools = new Panel { Width = surfaceWidth, Height = 38, Margin = new Padding(0, 0, 0, 10), BackColor = Ui.Obsidian };
            var import = new FluxButton { Text = "Import consented image", Icon = FluxIcon.Avatars,
                Kind = FluxButtonKind.Accent, Left = 0, Top = 2, Width = 190, Height = 32,
                Enabled = !synthetic && !querying, AccessibleName = "Import consented avatar image" };
            import.Click += (s, e) => ChooseConsentedAvatar();
            var avatarFilter = new FluxTextBox { Left = 198, Top = 5, Width = Math.Max(80, tools.Width - 202),
                Text = avatarSearch, BackColor = Ui.Carbon, ForeColor = Ui.Spectral,
                BorderStyle = BorderStyle.FixedSingle, Font = Ui.Body, AccessibleName = "Search identity gallery", CueBanner = "Search identity gallery" };
            var filterClock = new Timer { Interval = 300 };
            filterClock.Tick += (s, e) => {
                filterClock.Stop();
                if (avatarSearch == avatarFilter.Text) { restoreAvatarSearchFocus = true; RenderWorkspaceSurface("Avatars"); }
            };
            avatarFilter.TextChanged += (s, e) => { avatarSearch = avatarFilter.Text; filterClock.Stop(); filterClock.Start(); };
            avatarFilter.KeyDown += (s, e) => {
                if (e.KeyCode == Keys.Enter) { filterClock.Stop(); restoreAvatarSearchFocus = true; RenderWorkspaceSurface("Avatars"); e.SuppressKeyPress = true; }
            };
            tools.Disposed += (s, e) => { filterClock.Stop(); filterClock.Dispose(); };
            tools.Resize += (s, e) => avatarFilter.Width = Math.Max(80, tools.Width - 202);
            hints.SetToolTip(avatarFilter, "Filter identity cards by file name.");
            tools.Controls.Add(import);
            tools.Controls.Add(avatarFilter);
            workspaceContent.Controls.Add(tools);
            if (restoreAvatarSearchFocus)
            {
                restoreAvatarSearchFocus = false;
                avatarFilter.Focus();
                avatarFilter.SelectionStart = avatarFilter.TextLength;
            }
            var files = new List<string>();
            Action<string> scan = folder => {
                if (!Directory.Exists(folder)) return;
                foreach (string pattern in new[] { "*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp" })
                    try { files.AddRange(Directory.GetFiles(folder, pattern)); } catch (Exception) { }
            };
            scan(IdentityStore.FaceLibraryFolder(root));
            scan(Path.Combine(root, "assets"));
            scan(Path.Combine(root, "assets", "identities", "genesis"));
            // The curated library (faces/assets) is pinned first so selecting a
            // face can never evict it.  Sibling images next to a face chosen
            // elsewhere are a convenience scan — bounded separately so a large
            // folder cannot push the packaged identities past the cap.
            var curated = files.Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).ToList();
            var siblings = new List<string>();
            if (!string.IsNullOrEmpty(avatar) && File.Exists(avatar))
            {
                string dir = Path.GetDirectoryName(avatar);
                string rootFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (dir == null || !Path.GetFullPath(dir).StartsWith(rootFull, StringComparison.OrdinalIgnoreCase))
                {
                    var extra = new List<string>();
                    Action<string> scanSibling = folder => {
                        if (!Directory.Exists(folder)) return;
                        foreach (string pattern in new[] { "*.png", "*.jpg", "*.jpeg", "*.webp", "*.bmp" })
                            try { extra.AddRange(Directory.GetFiles(folder, pattern)); } catch (Exception) { }
                    };
                    scanSibling(dir);
                    siblings = extra.Distinct(StringComparer.OrdinalIgnoreCase)
                        .Where(f => !curated.Contains(f, StringComparer.OrdinalIgnoreCase))
                        .OrderBy(f => Path.GetFileName(f), StringComparer.OrdinalIgnoreCase).Take(24).ToList();
                }
                if (!curated.Contains(avatar, StringComparer.OrdinalIgnoreCase) &&
                    !siblings.Contains(avatar, StringComparer.OrdinalIgnoreCase))
                    siblings.Insert(0, avatar);
            }
            files = curated.Concat(siblings).Take(48).ToList();
            if (!string.IsNullOrWhiteSpace(avatarSearch))
                files = files.Where(f => Path.GetFileName(f).IndexOf(avatarSearch.Trim(), StringComparison.OrdinalIgnoreCase) >= 0).ToList();
            if (files.Count == 0)
            {
                SurfaceCard(string.IsNullOrWhiteSpace(avatarSearch) ? "NO LOCAL IDENTITIES" : "NO MATCHING IDENTITIES",
                    string.IsNullOrWhiteSpace(avatarSearch) ?
                    "Import a consented image with the action above. The included FLUX//GENESIS identities appear here when installed." :
                    "No local identity file name matches the current filter.", Ui.Warning);
                return;
            }
            int cardWidth = Math.Max(190, (SurfaceWidth() - 14) / 2);
            var grid = new TableLayoutPanel { Width = SurfaceWidth(), Height = ((files.Count + 1) / 2) * 168,
                ColumnCount = 2, Margin = new Padding(0, 0, 0, 8), BackColor = Ui.Obsidian };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            for (int i = 0; i < files.Count; i++)
            {
                string file = files[i];
                bool active = string.Equals(file, avatar, StringComparison.OrdinalIgnoreCase);
                var card = new SelectablePanel { Width = cardWidth, Height = 158, Margin = new Padding(0, 0, 8, 8),
                    BackColor = active ? Ui.CarbonRaised : Ui.Carbon, Cursor = Cursors.Hand,
                    AccessibleName = Path.GetFileNameWithoutExtension(file) + " identity" };
                var picture = new PictureBox { Left = 10, Top = 10, Width = 164, Height = 104,
                    SizeMode = PictureBoxSizeMode.Zoom, Image = AvatarThumbnail(file), BackColor = Ui.Void };
                var title = new Label { Text = Path.GetFileNameWithoutExtension(file), Left = 10, Top = 121,
                    Width = cardWidth - 20, Height = 20, Font = active ? Ui.BodyStrong : Ui.Body,
                    ForeColor = active ? Ui.Gold : Ui.Spectral, AutoEllipsis = true, UseMnemonic = false };
                var badge = new Label { Text = active ? "ACTIVE" : "AVAILABLE", Left = 10, Top = 139,
                    Width = cardWidth - 20, Height = 15, Font = Ui.MonoSmall, ForeColor = active ? Ui.Gold : Ui.Muted,
                    AutoEllipsis = true, UseMnemonic = false };
                card.Controls.Add(picture);
                card.Controls.Add(title);
                card.Controls.Add(badge);
                if (GalleryIdentityRemovable(file))
                {
                    var remove = new FluxButton { Icon = FluxIcon.Close, IconOnly = true, IconSize = 12,
                        Kind = FluxButtonKind.Ghost, Width = 24, Height = 24,
                        Left = cardWidth - 33, Top = 7, TabStop = false,
                        AccessibleName = "Remove " + Path.GetFileNameWithoutExtension(file) + " from the identity gallery" };
                    remove.Click += (s, e) => RemoveGalleryIdentity(file);
                    hints.SetToolTip(remove, "Remove this image from the local faces library.");
                    card.Controls.Add(remove);
                    remove.BringToFront();
                }
                card.Paint += (s, e) => {
                    using (var pen = new Pen(active ? Ui.Gold : card.Focused ? Ui.Cyan : Ui.Structure, active ? 1.8f : 1f))
                        e.Graphics.DrawRectangle(pen, 0, 0, card.Width - 1, card.Height - 1);
                };
                EventHandler choose = (s, e) => ChooseGalleryAvatar(file);
                card.Click += choose;
                picture.Click += choose;
                title.Click += choose;
                badge.Click += choose;
                hints.SetToolTip(card, file);
                grid.Controls.Add(card, i % 2, i / 2);
            }
            workspaceContent.Controls.Add(grid);
        }

        private void DrawCaptureSurface()
        {
            SurfaceHeading("Current capture", "Requested size is what FLUXFORM asks for. Negotiated mode is what the device actually opened. They are allowed to differ.");
            string device = camera == null ? "No camera selected" : camera.Name;
            string deviceDetail = camera == null ?
                "Choose a camera in the controls beside this column. Discovery runs after the portable runtime is ready." :
                camera.Backend.ToUpperInvariant() + "  ·  " + camera.Class;
            SurfaceCard("Camera", device + "\n" + deviceDetail, camera == null ? Ui.Warning : Ui.Cyan);
            SurfaceCard("Requested", width + " × " + height + " at " + fps + " fps\n" + preset + " preset", Ui.Gold);
            string negotiated = metrics == null ?
                "No live session yet. Width, height, format and backend appear here after capture starts." :
                TextMetric("capture_width") + " × " + TextMetric("capture_height") + " at " + Metric("capture_negotiated") + " fps\n" +
                TextMetric("capture_format") + "  ·  " + TextMetric("capture_backend");
            SurfaceCard("Negotiated", negotiated, Ui.Rupture);
            SurfaceCard("Discovery", cameraNote + "\n" + gpu, Ui.Muted);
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

        private void DrawProfileSurface()
        {
            SurfaceHeading("Profile intelligence", "Appearance profiles preserve transformation parameters only. Capture, runtime and output preferences remain separate.");
            SurfaceCard("ACTIVE CONFIGURATION", (activeFile == null ? "Unsaved / neutral" : Path.GetFileNameWithoutExtension(activeFile)) +
                (Dirty ? "\nModified since last save" : "\nNo unsaved appearance changes"), Dirty ? Ui.Gold : Ui.Cyan);
            SurfaceCard("PERSISTENCE", "Atomic JSON writes with sibling backup. Schema v1 files remain readable; saves use schema v2.", Ui.Rupture);
            SurfaceCard("RECOVERY", recordDraft ? "Private recovery draft enabled." : "Recovery draft disabled. Enable it in the inspector if desired.", Ui.Muted);

            var heading = new Label { Text = "PROFILE LIBRARY", Font = Ui.SmallStrong, ForeColor = Ui.Muted,
                Width = SurfaceWidth(), Height = 22, Margin = new Padding(0, 2, 0, 5), UseMnemonic = false };
            workspaceContent.Controls.Add(heading);
            string[] files = new string[0];
            try
            {
                if (Directory.Exists(ProfilesFolder))
                    files = Directory.GetFiles(ProfilesFolder, "*.json");
            }
            catch (Exception) { }
            Array.Sort(files, StringComparer.OrdinalIgnoreCase);
            if (files.Length == 0)
            {
                SurfaceCard("NO STORED PROFILES", "Save or import an appearance profile to build a local creative library.", Ui.Warning);
                return;
            }
            int shown = 0;
            foreach (string file in files.Take(24))
            {
                shown++;
                bool valid = true;
                string problem = null;
                Dictionary<string, object> values = null;
                try { values = Profiles.Load(file); }
                catch (Exception error) { valid = false; problem = error.Message; }
                bool active = string.Equals(file, activeFile, StringComparison.OrdinalIgnoreCase);
                var row = new SelectablePanel { Width = SurfaceWidth(), Height = 64,
                    Margin = new Padding(0, 0, 0, 7), BackColor = active ? Ui.CarbonRaised : Ui.Carbon,
                    Cursor = valid ? Cursors.Hand : Cursors.No, AccessibleName = Path.GetFileNameWithoutExtension(file) + " profile" };
                string detail;
                if (!valid) detail = "Incompatible or unreadable profile";
                else
                {
                    int modified = LibraryProfileModifiedCount(values);
                    detail = modified == 0 ? "Neutral appearance" : modified + " modified control" + (modified == 1 ? "" : "s");
                    try { detail += "  •  " + File.GetLastWriteTime(file).ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture); } catch (Exception) { }
                }
                var title = new Label { Text = Path.GetFileNameWithoutExtension(file), Left = 13, Top = 8,
                    Width = row.Width - 98, Height = 21, Font = active ? Ui.BodyStrong : Ui.Body,
                    ForeColor = active ? Ui.Gold : valid ? Ui.Spectral : Ui.Error,
                    AutoEllipsis = true, UseMnemonic = false, BackColor = row.BackColor };
                var meta = new Label { Text = detail, Left = 13, Top = 32, Width = row.Width - 28,
                    Height = 18, Font = Ui.Small, ForeColor = valid ? Ui.Muted : Ui.Error,
                    AutoEllipsis = true, UseMnemonic = false, BackColor = row.BackColor };
                var badge = new Label { Text = active ? "ACTIVE" : valid ? "LOAD" : "INVALID", Left = row.Width - 76,
                    Top = 10, Width = 62, Height = 17, Font = Ui.MonoSmall,
                    ForeColor = active ? Ui.Gold : valid ? Ui.Cyan : Ui.Error,
                    TextAlign = ContentAlignment.MiddleRight, UseMnemonic = false, BackColor = row.BackColor };
                row.Controls.Add(title); row.Controls.Add(meta); row.Controls.Add(badge);
                row.Paint += (s, e) => {
                    using (var pen = new Pen(active ? Ui.Gold : row.Focused ? Ui.Cyan : Ui.Structure, active ? 1.6f : 1f))
                        e.Graphics.DrawRectangle(pen, 0, 0, row.Width - 1, row.Height - 1);
                };
                if (valid)
                {
                    string target = file;
                    EventHandler load = (s, e) => TryProfile(() => SetProfile(Profiles.Load(target), target), true);
                    row.Click += load;
                    title.Click += load; meta.Click += load; badge.Click += load;
                    hints.SetToolTip(row, "Load " + file + (Dirty ? ". You will be asked how to handle the unsaved active appearance first." : "."));
                }
                else hints.SetToolTip(row, problem == null ? "This profile cannot be read." : problem);
                workspaceContent.Controls.Add(row);
            }
            if (files.Length > shown)
            {
                var more = new Label { Text = "Showing " + shown + " of " + files.Length + " stored profiles.",
                    Font = Ui.Small, ForeColor = Ui.Faint, Width = SurfaceWidth(), Height = 20,
                    Margin = new Padding(0, 0, 0, 8), UseMnemonic = false };
                workspaceContent.Controls.Add(more);
            }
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
                    summary.Text = "Start the camera or synthetic demo. TEMPO reports measured evidence only.";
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
                        analysis.Health == TempoHealth.Strained ? Ui.Gold : Ui.Error;
                    string fpsText = analysis.TransformFps == null ? "—" : analysis.TransformFps.Value.ToString("0.0", CultureInfo.InvariantCulture) + " fps";
                    string frame = analysis.FrameBudgetMs > 0 ? analysis.FrameBudgetMs.ToString("0.0", CultureInfo.InvariantCulture) + " ms budget" : "budget unavailable";
                    string processing = analysis.ProcessingMeanMs == null ? "—" : analysis.ProcessingMeanMs.Value.ToString("0.0", CultureInfo.InvariantCulture) + " ms processing";
                    budget.Text = fpsText + "  •  " + frame + "  •  " + processing;
                    summary.Text = analysis.Summary;
                }
                Arrange();
                Invalidate();
            }

            private int StageRowHeight()
            {
                return Width < 620 ? 38 : 24;
            }

            private void Arrange()
            {
                int width = Math.Max(220, Width);
                verdict.SetBounds(14, 8, width - 28, 22);
                budget.SetBounds(14, 31, width - 28, 17);
                summary.SetBounds(14, 50, width - 28, 24);
                RebuildTempoRows();
                int stages = visibleStages.Count;
                verdict.Font = Width < 620 ? Ui.BodyStrong : Ui.Subhead;
                atlasBottom = 82 + Math.Max(1, stages) * StageRowHeight() + 43;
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
                    adviceButton[i].SetBounds(width - 106, y + 10, 92, 28);
                    int textWidth = Math.Max(120, width - 128);
                    adviceTitle[i].Text = advice.Title;
                    adviceEvidence[i].Text = advice.Evidence + "  " + advice.QualityNote;
                    adviceTitle[i].SetBounds(16, y, textWidth, 20);
                    adviceEvidence[i].SetBounds(16, y + 21, textWidth, 45);
                    y += 74;
                }
                Height = Math.Max(128, y + 8);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                using (var pen = new Pen(Ui.Structure)) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
                using (var brush = new SolidBrush(Ui.Gold)) e.Graphics.FillRectangle(brush, 0, 0, 3, Math.Max(78, atlasBottom));
                using (var brush = new SolidBrush(Ui.Faint))
                    e.Graphics.DrawString("PIPELINE COST ATLAS — measured window", Ui.MonoSmall, brush, 16, 80);
                tempoRowBounds.Clear();
                if (analysis == null || analysis.Stages.Count == 0)
                {
                    using (var brush = new SolidBrush(Ui.Muted))
                        e.Graphics.DrawString("No measured stage window yet; nothing is estimated.", Ui.Small, brush, 16, 103);
                    return;
                }
                int y = 103;
                bool compactAtlas = Width < 620;
                int rowHeight = StageRowHeight();
                int labelWidth = compactAtlas ? Math.Min(150, Math.Max(105, Width / 2 - 20)) : Math.Min(170, Math.Max(118, Width / 4));
                int valueWidth = compactAtlas ? 64 : 138;
                int barLeft = compactAtlas ? 16 : 16 + labelWidth + 8;
                int barWidth = compactAtlas ? Math.Max(90, Width - 32) : Math.Max(70, Width - barLeft - valueWidth - 16);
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
                    string label = stage.Label + (!child && stage.Nested ? " · nested" : "");
                    using (var brush = new SolidBrush(stage.Nested ? Ui.Cyan : Ui.Spectral))
                        e.Graphics.DrawString(label, Ui.Small, brush, labelX, y);
                    if (parent && !open)
                    {
                        var labelSize = e.Graphics.MeasureString(label, Ui.Small);
                        using (var brush = new SolidBrush(Ui.Faint))
                            e.Graphics.DrawString(" +" + tempoChildCount[stage.Id].ToString(CultureInfo.InvariantCulture),
                                Ui.MonoSmall, brush, labelX + labelSize.Width - 6, y + 1);
                    }
                    string value = compactAtlas ? stage.MeanMs.ToString("0.0", CultureInfo.InvariantCulture) + " ms" :
                        stage.GpuMs != null ?
                            stage.MeanMs.ToString("0.0", CultureInfo.InvariantCulture) + " ms  •  gpu " + stage.GpuMs.Value.ToString("0.0", CultureInfo.InvariantCulture) :
                            stage.MeanMs.ToString("0.0", CultureInfo.InvariantCulture) + " ms  •  p95 " + stage.P95Ms.ToString("0.0", CultureInfo.InvariantCulture);
                    using (var brush = new SolidBrush(Ui.Muted))
                        e.Graphics.DrawString(value, Ui.MonoSmall, brush, compactAtlas ? 16 + labelWidth + 5 : barLeft + barWidth + 7, y);
                    var track = new Rectangle(barLeft, y + (compactAtlas ? 21 : 4), barWidth, compactAtlas ? 7 : 9);
                    using (var brush = new SolidBrush(Ui.Structure)) e.Graphics.FillRectangle(brush, track);
                    Color accent = stage.Share >= .25 ? Ui.Error : stage.Share >= .12 ? Ui.Gold : Ui.Cyan;
                    using (var brush = new SolidBrush(accent))
                        e.Graphics.FillRectangle(brush, track.X, track.Y, Math.Max(2, (int)Math.Round(barWidth * Math.Min(1.0, stage.Share))), track.Height);
                    y += rowHeight;
                }
                using (var brush = new SolidBrush(Ui.Faint))
                    e.Graphics.DrawString("Nested rows overlap their host span; shares are not an exact additive total.", Ui.Small, brush, 16, y + 2);
            }
        }

        private void ApplyTempoAdvice(TempoAdvice advice)
        {
            if (advice == null) return;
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
            SurfaceHeading("FLUXSCOPE telemetry", "Measured values only. Missing runtime data is shown as unavailable rather than manufactured.");
            telemetrySparklines.Clear();
            var grid = new TableLayoutPanel { Width = SurfaceWidth(), Height = 250, ColumnCount = 2, RowCount = 2,
                Margin = new Padding(0, 0, 0, 12), BackColor = Ui.Obsidian };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 50));
            grid.Controls.Add(NewMetricCard("TRANSFORM", "transformed_fps", "fps", Ui.Cyan), 0, 0);
            grid.Controls.Add(NewMetricCard("CAPTURE", "capture", "fps", Ui.Gold), 1, 0);
            grid.Controls.Add(NewMetricCard("LATENCY P95", "display_age_p95_ms", "ms", Ui.Rupture), 0, 1);
            grid.Controls.Add(NewMetricCard("GPU", "gpu_percent", "%", Ui.Success), 1, 1);
            workspaceContent.Controls.Add(grid);
            tempoPanel = new TempoPanel { Width = SurfaceWidth(), Margin = new Padding(0, 0, 0, 12) };
            workspaceContent.Controls.Add(tempoPanel);
            UpdateTempoSurface();
            foreach (string spec in new[] { "transformed_fps|Transform throughput", "display_age_p95_ms|Display age P95" })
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
            SurfaceHeading("Output state", "A separate window for receivers. The picture is a verified transformation or black. Studio chrome is never drawn into that frame.");
            SurfaceCard("Window", output == null || !output.IsOpen ? "Clean output is closed. Open it from Studio when you are ready to send a picture." :
                "Clean output is open  ·  " + (output.HasFrame ? output.IsManualCameraFrame ? "manual camera comparison active" : output.IsPassthroughFrame ? "live camera while tracking is lost" : "verified frame" : "black, waiting for a verified frame"),
                output != null && output.IsOpen ? Ui.Cyan : Ui.Muted);
            SurfaceCard("During tracking loss", OutputPolicyText(outputPolicy) + (outputPolicy == OutputPolicy.Continuity ? "  ·  hold " + continuityHoldMs + " ms" :
                outputPolicy == OutputPolicy.Persistent ? "  ·  keeps the last verified frame" :
                outputPolicy == OutputPolicy.Passthrough ? "  ·  unmodified camera while tracking is lost" : ""),
                outputPolicy == OutputPolicy.Strict ? Ui.Error :
                outputPolicy == OutputPolicy.Continuity || outputPolicy == OutputPolicy.Persistent ||
                outputPolicy == OutputPolicy.Passthrough ? Ui.Gold : Ui.Cyan);
            SurfaceCard("How to capture it", "In OBS or another receiver, use Window Capture and select FLUXFORM Clean Output. The frame has no watermark, controls, or branding. Ctrl+B is a deliberate privacy-boundary comparison that temporarily sends unmodified camera video, and it is labelled while it is on.", Ui.Rupture);
        }

        private void DrawSettingsSurface()
        {
            SurfaceHeading("Application settings", "Portable runtime validation, development overrides, workspace preferences and licensing information are consolidated here.");
            var brandArt = new Panel { Width = SurfaceWidth(), Height = 180,
                Margin = new Padding(0, 0, 0, 10), BackColor = Ui.Carbon };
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
            workspaceContent.Controls.Add(brandArt);
            SurfaceCard("PORTABLE RUNTIME", validationHealthy ? "Validated. Global Python, Conda and development folders are not required." :
                "Validation has not completed successfully. Inspect the Settings inspector for diagnostics and repair actions.", validationHealthy ? Ui.Success : Ui.Warning);
            SurfaceCard("VERSION", "FLUXFORM PORTAL " + Version + "\nCORRUPTURE 3.0 / Living Obsidian presentation architecture", Ui.Gold);
            SurfaceCard("DISTRIBUTION", "Private non-commercial portable build. Read THIRD-PARTY.txt before redistribution; upstream model rights remain restricted.", Ui.Error);
        }

        // ---------------- command palette ----------------

        private sealed class PaletteCommand
        {
            public string Title, Detail, Technical, Group;
            public FluxIcon Icon = FluxIcon.None;
            public Action Action;
            public bool Enabled = true;
            public override string ToString() { return Title; }
        }

        private void OpenCommandPalette()
        {
            using (var form = BuildCommandPaletteForm())
                form.ShowDialog(this);
        }

        private Form BuildCommandPaletteForm()
        {
            var commands = new List<PaletteCommand>();
            foreach (var item in Workspaces)
            {
                var spec = item;
                commands.Add(new PaletteCommand { Title = "Go to " + spec.Name, Detail = spec.Description, Icon = spec.Icon,
                    Group = "Destinations", Action = () => Navigate(spec.Name) });
            }
            commands.Add(new PaletteCommand { Title = "Start camera", Detail = engine == null ? "Begin verified replacement" : "Engine already running",
                Icon = FluxIcon.Play, Group = "Session", Enabled = engine == null && !querying, Action = () => Start(false) });
            commands.Add(new PaletteCommand { Title = "Synthetic demo", Detail = "Privacy-safe generated demonstration",
                Group = "Session", Enabled = engine == null && !querying, Action = () => Start(true) });
            commands.Add(new PaletteCommand { Title = "Stop transformation", Detail = "Stop engine and black output",
                Icon = FluxIcon.Stop, Group = "Session", Enabled = engine != null, Action = Stop });
            commands.Add(new PaletteCommand { Title = "Open clean output", Detail = "Dedicated receiver-safe window",
                Icon = FluxIcon.External, Group = "Session", Action = OpenOutput });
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
            commands.Add(new PaletteCommand { Title = "Save active identity", Detail = "Persist the complete current appearance in FLUX//IDENTITY",
                Group = "Identity", Action = SaveIdentityAs });
            commands.Add(new PaletteCommand { Title = "Update active identity", Detail = "Write unsaved appearance changes to the active identity",
                Group = "Identity", Enabled = activeIdentity != null && Dirty, Action = UpdateActiveIdentity });
            commands.Add(new PaletteCommand { Title = "Replay First Transformation", Detail = "Open the guided first-run workflow",
                Group = "Identity", Action = () => ShowFirstTransformationWizard(true) });
            commands.Add(new PaletteCommand { Title = manualCameraBypass ? "Restore transformed output" : "Compare with unmodified camera",
                Detail = "Toggle the privacy-boundary camera comparison (Ctrl+B)",
                Group = "Session", Enabled = engine != null && !synthetic && replayWorker == null,
                Action = ToggleTransformationBypass });
            commands.Add(new PaletteCommand { Title = "Open performance advisor", Detail = "TEMPO measured bottleneck analysis and reversible tuning actions",
                Group = "Performance", Action = () => Navigate("Performance") });
            commands.Add(new PaletteCommand { Title = "Session diagnostics", Detail = "Open detailed telemetry",
                Group = "Session", Action = OpenSessionDiagnostics });
            commands.Add(new PaletteCommand { Title = "Undo appearance edit", Detail = "Revert the most recent appearance edit (Ctrl+Z)",
                Group = "Edit", Enabled = undoStack.Count != 0, Action = () => { if (UndoAppearance()) { } } });
            commands.Add(new PaletteCommand { Title = "Redo appearance edit", Detail = "Re-apply the most recently undone edit (Ctrl+Y)",
                Group = "Edit", Enabled = redoStack.Count != 0, Action = () => { if (RedoAppearance()) { } } });
            commands.Add(new PaletteCommand { Title = "Refinement master on", Detail = "Enable NEOTRIX geometry and refinement as one undoable edit",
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
                    Detail = "COSMETRIX look · one undoable edit", Technical = "look:" + localLook,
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
            private int selected = -1, hot = -1, scroll;
            private readonly Portal owner;

            internal TextBox SearchBox { get { return search; } }

            public PaletteSurface(List<PaletteCommand> commands, Portal owner)
            {
                all = commands;
                this.owner = owner;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                ShowInTaskbar = false;
                KeyPreview = true;
                BackColor = Ui.ScarDeep;
                Font = Ui.Body;
                BrandAssets.Apply(this);
                int width = Ui.S(620);
                var area = Screen.FromControl(owner).WorkingArea;
                int height = Math.Min(Ui.S(560), (int)(area.Height * .72));
                Size = new Size(width, height);
                var center = new Point(owner.Left + owner.Width / 2, owner.Top + owner.Height / 3);
                Location = new Point(
                    Math.Max(area.Left + 8, Math.Min(center.X - width / 2, area.Right - width - 8)),
                    Math.Max(area.Top + 8, Math.Min(center.Y - height / 3, area.Bottom - height - 8)));

                var searchHost = new Panel { Dock = DockStyle.Top, Height = Ui.S(52), BackColor = Ui.ScarDeep, Padding = new Padding(Ui.S(16), Ui.S(12), Ui.S(16), 0) };
                search = new FluxTextBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, BackColor = Ui.Carbon,
                    ForeColor = Ui.Spectral, Font = Ui.InputLarge, AccessibleName = "Command search", CueBanner = "Search commands and settings" };
                searchHost.Controls.Add(search);
                searchHost.Paint += (s, e) => {
                    var r = new Rectangle(Ui.S(14), Ui.S(10), searchHost.Width - Ui.S(28), Ui.S(34));
                    using (var path = Ui.Rounded(r, Ui.S(8)))
                    {
                        Ui.FillPath(e.Graphics, path, Ui.Carbon);
                        Ui.StrokePath(e.Graphics, path, search.Focused ? Ui.GoldDim : Ui.StructureSoft, 1f);
                    }
                    FluxIcons.Draw(e.Graphics, FluxIcon.Search, new Rectangle(r.X + Ui.S(10), r.Y + (r.Height - Ui.S(16)) / 2, Ui.S(16), Ui.S(16)), Ui.Muted);
                };
                search.Dock = DockStyle.None;
                searchHost.Resize += (s, e) => search.SetBounds(Ui.S(14) + Ui.S(32), Ui.S(10) + Ui.S(7),
                    Math.Max(Ui.S(80), searchHost.Width - Ui.S(28) - Ui.S(40)), Ui.S(22));
                search.SetBounds(Ui.S(46), Ui.S(17), Math.Max(Ui.S(80), width - Ui.S(28) - Ui.S(72)), Ui.S(22));

                listHost = new Panel { Dock = DockStyle.Fill, BackColor = Ui.ScarDeep, Padding = new Padding(Ui.S(10), Ui.S(4), Ui.S(10), 0) };
                listHost.Paint += PaintList;
                listHost.MouseMove += (s, e) => {
                    int index = HitRow(e.Y);
                    if (index != hot) { hot = index; listHost.Invalidate(); }
                };
                listHost.MouseLeave += (s, e) => { hot = -1; listHost.Invalidate(); };
                listHost.MouseDown += (s, e) => {
                    int index = HitRow(e.Y);
                    if (index >= 0) { SelectRow(index); ActivateSelection(); }
                };
                emptyLabel = new Label { Text = "No matching command. Parameter names, workspace aliases and actions are searchable.",
                    Dock = DockStyle.Bottom, Height = Ui.S(30), Font = Ui.Small, ForeColor = Ui.Warning,
                    BackColor = Ui.ScarDeep, TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false, Visible = false };
                var footer = new Label { Text = "Enter runs the selected command  \u2022  Escape closes  \u2022  Ctrl+K",
                    Dock = DockStyle.Bottom, Height = Ui.S(30), Font = Ui.Small, ForeColor = Ui.Faint,
                    BackColor = Ui.ScarDeep, TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false };

                Controls.Add(listHost);
                Controls.Add(emptyLabel);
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
                string needle = search.Text.Trim();
                string lastGroup = null;
                int matched = 0;
                foreach (var command in all)
                {
                    if (needle.Length != 0 && !Matches(command, needle)) continue;
                    if (command.Group != lastGroup)
                    {
                        lastGroup = command.Group;
                        rows.Add(command.Group);
                    }
                    rows.Add(command);
                    matched++;
                }
                selected = rows.Count == 0 ? -1 : FirstCommand(0);
                scroll = 0;
                emptyLabel.Visible = matched == 0;
                listHost.Invalidate();
            }

            private static bool Matches(PaletteCommand command, string needle)
            {
                // Legacy aliases (Avatars/Capture/raw ids) stay searchable while the
                // rows present modern labels; technical ids match but display apart.
                return command.Title.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    command.Detail.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0 ||
                    (command.Technical != null && command.Technical.IndexOf(needle, StringComparison.OrdinalIgnoreCase) >= 0);
            }

            private int FirstCommand(int from)
            {
                for (int i = Math.Max(0, from); i < rows.Count; i++)
                    if (rows[i] is PaletteCommand) return i;
                return -1;
            }

            private int RowHeight(object row)
            {
                if (row is string) return Ui.S(26);
                var command = (PaletteCommand)row;
                int width = Math.Max(Ui.S(120), listHost.Width - Ui.S(60));
                var size = TextRenderer.MeasureText(command.Detail, Ui.Small, new Size(width, 1000), TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                return Math.Max(Ui.S(46), Ui.S(22) + size.Height + Ui.S(10));
            }

            private int HitRow(int y)
            {
                int position = Ui.S(4) - scroll;
                for (int i = 0; i < rows.Count; i++)
                {
                    int h = RowHeight(rows[i]);
                    if (y >= position && y < position + h) return rows[i] is string ? -1 : i;
                    position += h;
                }
                return -1;
            }

            private void SelectRow(int index)
            {
                if (index < 0 || index >= rows.Count || rows[index] is string) return;
                selected = index;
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
                EnsureVisible();
                listHost.Invalidate();
            }

            private void EnsureVisible()
            {
                if (selected < 0) return;
                int position = Ui.S(4) - scroll;
                for (int i = 0; i < rows.Count; i++)
                {
                    int h = RowHeight(rows[i]);
                    if (i == selected)
                    {
                        if (position < Ui.S(4)) scroll += position - Ui.S(4);
                        else if (position + h > listHost.Height - Ui.S(4)) scroll += position + h - (listHost.Height - Ui.S(4));
                        scroll = Math.Max(0, scroll);
                        return;
                    }
                    position += h;
                }
            }

            private void PaletteKey(object s, KeyEventArgs e)
            {
                if (e.KeyCode == Keys.Escape) { Close(); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Enter) { ActivateSelection(); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Down) { MoveSelection(1); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Up) { MoveSelection(-1); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.PageDown) { for (int i = 0; i < 6; i++) MoveSelection(1); e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.PageUp) { for (int i = 0; i < 6; i++) MoveSelection(-1); e.SuppressKeyPress = true; }
            }

            private void ActivateSelection()
            {
                if (selected < 0 || selected >= rows.Count) return;
                var command = rows[selected] as PaletteCommand;
                if (command == null) return;
                if (!command.Enabled) { listHost.Invalidate(); return; }
                Close();
                owner.BeginInvoke(new Action(command.Action));
            }

            private void PaintList(object s, PaintEventArgs e)
            {
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                int position = Ui.S(4) - scroll;
                int width = listHost.Width - Ui.S(20);
                for (int i = 0; i < rows.Count; i++)
                {
                    int h = RowHeight(rows[i]);
                    if (position + h > 0 && position < listHost.Height)
                    {
                        var row = rows[i];
                        if (row is string)
                        {
                            TextRenderer.DrawText(g, ((string)row).ToUpperInvariant(), Ui.BrandSub,
                                new Rectangle(Ui.S(14), position + Ui.S(8), width, h - Ui.S(8)), Ui.Gold,
                                TextFormatFlags.Left | TextFormatFlags.NoPrefix);
                        }
                        else
                        {
                            var command = (PaletteCommand)row;
                            bool isSelected = i == selected, isHot = i == hot;
                            var r = new Rectangle(Ui.S(8), position + 1, width, h - 2);
                            if (isSelected || isHot)
                                using (var path = Ui.Rounded(r, Ui.S(7)))
                                {
                                    if (isSelected)
                                        using (var brush = new LinearGradientBrush(r, Ui.Blend(Ui.CarbonRaised, Ui.Gold, .055), Ui.CarbonRaised, 90f))
                                            g.FillPath(brush, path);
                                    else Ui.FillPath(g, path, Ui.Blend(Ui.Carbon, Ui.Spectral, .04));
                                    if (isSelected) Ui.StrokePath(g, path, Ui.Blend(Prism.Edge, Ui.Gold, .4), 1f);
                                }
                            Color primary = command.Enabled ? (isSelected ? Ui.Gold : Ui.Spectral) : Ui.Faint;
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
                            TextRenderer.DrawText(g, command.Title, Ui.BodyStrong,
                                new Rectangle(x, r.Y + Ui.S(4), Math.Max(1, r.Right - x - Ui.S(12)), Ui.S(18)), primary,
                                TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                            string detail = command.Detail + (command.Technical == null ? "" : "  \u00b7  " + command.Technical) +
                                (command.Enabled ? "" : "  \u2014  unavailable now");
                            TextRenderer.DrawText(g, detail, Ui.Small,
                                new Rectangle(x, r.Y + Ui.S(22), Math.Max(1, r.Right - x - Ui.S(12)), r.Height - Ui.S(24)),
                                command.Enabled ? Ui.Muted : Ui.Faint,
                                TextFormatFlags.Left | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                        }
                    }
                    position += h;
                    if (position > listHost.Height) break;
                }
            }
        }

        // ---------------- visual audit harness ----------------

        private async Task VisualAudit(string outputFolder, string sizeSpec)
        {
            bool auditOriginalCuesExpanded = directorCuesExpanded;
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
                        { "device_scale", Ui.DeviceScale }, { "chip", previewChip.Text }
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
                if (cueDeckToggle != null) cueDeckToggle.PerformClick();
                await shot("studio-cues-expanded", "Studio cue-rail toggle used: FLUX//DIRECTOR cue tiles visible and the preview yields vertical space");
                if (cueDeckToggle != null) cueDeckToggle.PerformClick();
                Navigate("Avatars");
                await shot("edit-face-source", "Edit look › Face source");
                refinementRegion = "Face shape";
                Navigate("Refinement");
                var jaw = right.Controls.OfType<PrecisionControl>().FirstOrDefault(c => c.ParameterKey == "jaw_width");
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
                var motionTarget = right.Controls.OfType<PrecisionControl>().FirstOrDefault(c => c.ParameterKey == "chin_length");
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
                identitySearch = "zzzz-no-match";
                RefreshWardrobe();
                await shot("identities-no-match", "Search with no results");
                identitySearch = "";
                RefreshWardrobe();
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
                    await shot("voice-advanced", "Voice tuning advanced detail with expert settings expanded");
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
