using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace Fluxform
{
    // Identities destination: a portrait-led wardrobe.  Clicking or focusing a
    // card only selects it (browsing); "Use identity" applies it through the
    // same ApplyIdentityRecord path as Studio quick switching.  The Active
    // marker follows the application's accepted identity: while a switch is
    // awaiting the engine's acknowledgment the target reads "Applying…", and a
    // rejected switch rolls activeIdentity back, restoring the previous marker.
    internal sealed partial class Portal
    {
        private PrismPanel wardrobeMain, wardrobeBar;
        private FluxLabel wardrobeTitle;
        private StatusChip wardrobeCount;
        private FluxButton wardrobeNew, wardrobeMenu, wardrobeFavorites;
        private readonly HashSet<string> favoriteIdentities = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private bool wardrobeFavoritesOnly;
        private FluxTextBox wardrobeSearch;
        private FluxInputWell wardrobeField;
        private FluxScrollView wardrobeScroll;
        private FlowLayoutPanel wardrobeGrid;
        private Timer wardrobeSearchClock;
        private string wardrobeSelectedPath;
        private readonly List<PortraitCard> wardrobeCards = new List<PortraitCard>();
        private readonly List<IdentityLibraryEntry> wardrobeEntries = new List<IdentityLibraryEntry>();
        private Control wardrobeEmpty;
        private WardrobeSummary wardrobeSummary;
        private FluxButton wardrobeSecondary, wardrobePrimary, wardrobeRevert;

        // ---------------- bounded portrait cache ----------------

        // Cover-cropped portrait thumbnails keyed by file, timestamp and size.
        // Cards borrow images at paint time only, so the cache may dispose an
        // evicted bitmap safely.  Bounded to PortraitCacheLimit entries.
        private const int PortraitCacheLimit = 96;
        private readonly Dictionary<string, Image> portraitCache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        private readonly LinkedList<string> portraitOrder = new LinkedList<string>();
        private readonly HashSet<string> portraitFailed = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        internal Image PortraitThumb(string path, Size size)
        {
            if (string.IsNullOrEmpty(path) || size.Width < 4 || size.Height < 4) return null;
            long stamp;
            try { if (!File.Exists(path)) return null; stamp = File.GetLastWriteTimeUtc(path).Ticks; }
            catch (Exception) { return null; }
            // Quantize so small layout jitters reuse one entry.
            int w = Math.Max(16, (size.Width + 15) / 16 * 16), h = Math.Max(16, (size.Height + 15) / 16 * 16);
            string key = path + "|" + stamp.ToString(CultureInfo.InvariantCulture) + "|" + w + "x" + h;
            Image cached;
            if (portraitCache.TryGetValue(key, out cached))
            {
                portraitOrder.Remove(key);
                portraitOrder.AddLast(key);
                return cached;
            }
            if (portraitFailed.Contains(key)) return null;
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
                using (var source = Image.FromStream(stream, false, false))
                {
                    var thumb = new Bitmap(w, h);
                    using (var g = Graphics.FromImage(thumb))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        double scale = Math.Max(w / (double)source.Width, h / (double)source.Height);
                        int sw = (int)Math.Ceiling(source.Width * scale), sh = (int)Math.Ceiling(source.Height * scale);
                        g.DrawImage(source, new Rectangle((w - sw) / 2, Math.Min(0, (h - sh) / 3), sw, sh));
                    }
                    portraitCache[key] = thumb;
                    portraitOrder.AddLast(key);
                    while (portraitOrder.Count > PortraitCacheLimit)
                    {
                        string oldest = portraitOrder.First.Value;
                        portraitOrder.RemoveFirst();
                        Image evicted;
                        if (portraitCache.TryGetValue(oldest, out evicted)) { portraitCache.Remove(oldest); evicted.Dispose(); }
                    }
                    return thumb;
                }
            }
            catch (Exception)
            {
                portraitFailed.Add(key);
                return null;
            }
        }

        private void ReleasePortraitCache()
        {
            foreach (var image in portraitCache.Values) image.Dispose();
            portraitCache.Clear();
            portraitOrder.Clear();
        }

        private Image IdentityBaseThumb(Size size)
        {
            if (size.Width < 4 || size.Height < 4) return null;
            int w = Math.Max(16, (size.Width + 15) / 16 * 16), h = Math.Max(16, (size.Height + 15) / 16 * 16);
            string key = "fluxform-identity-base|" + w + "x" + h;
            Image cached;
            if (portraitCache.TryGetValue(key, out cached))
            {
                portraitOrder.Remove(key);
                portraitOrder.AddLast(key);
                return cached;
            }
            if (portraitFailed.Contains(key)) return null;
            try
            {
                var source = BrandAssets.Artwork;
                if (source == null) return null;
                var thumb = new Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
                using (var g = Graphics.FromImage(thumb))
                {
                    g.Clear(Ui.Void);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.SmoothingMode = SmoothingMode.HighQuality;
                    double scale = Math.Max(w / (double)source.Width, h / (double)source.Height) * 1.10;
                    int sw = (int)Math.Ceiling(source.Width * scale), sh = (int)Math.Ceiling(source.Height * scale);
                    g.DrawImage(source, new Rectangle((w - sw) / 2, (h - sh) / 2, sw, sh));
                }
                portraitCache[key] = thumb;
                portraitOrder.AddLast(key);
                while (portraitOrder.Count > PortraitCacheLimit)
                {
                    string oldest = portraitOrder.First.Value;
                    portraitOrder.RemoveFirst();
                    Image evicted;
                    if (portraitCache.TryGetValue(oldest, out evicted)) { portraitCache.Remove(oldest); evicted.Dispose(); }
                }
                return thumb;
            }
            catch (Exception)
            {
                portraitFailed.Add(key);
                return null;
            }
        }

        private string IdentityImagePath(IdentityRecord record)
        {
            string previewPath = IdentityStore.ResolvePreview(root, record);
            if (!string.IsNullOrEmpty(previewPath) && File.Exists(previewPath)) return previewPath;
            if (!GenesisCatalog.IsBundled(record.Id)) return null;
            string face = IdentityStore.ResolveAvatar(root, record);
            return !string.IsNullOrEmpty(face) && File.Exists(face) ? face : null;
        }

        private Image IdentityThumb(IdentityRecord record, Size size)
        {
            string imagePath = IdentityImagePath(record);
            return imagePath == null ? IdentityBaseThumb(size) : PortraitThumb(imagePath, size);
        }

        // ---------------- construction ----------------

        private void BuildWardrobe()
        {
            wardrobeMain = new PrismPanel { Seed = 83, Lit = true, Radius = Ui.S(14) };
            wardrobeTitle = new FluxLabel { Text = "Your identities", Font = Prism.Display, ForeColor = Prism.Text, BackColor = Prism.Panel,
                TextAlign = ContentAlignment.MiddleLeft };
            wardrobeCount = new StatusChip { BackColor = Prism.Panel, Font = Ui.SmallStrong, Framed = true,
                AccessibleName = "Identity count" };
            wardrobeNew = new FluxButton { Text = "New identity", Icon = FluxIcon.Plus, Kind = FluxButtonKind.Outline, BackColor = Prism.Panel,
                TextAlignCenteredWithIcon = true, AccessibleName = "New identity from the current look" };
            wardrobeNew.Click += (s, e) => SaveIdentityAs();
            hints.SetToolTip(wardrobeNew, "Save face source, refinements, makeup and optional voice as a new identity.");
            wardrobeSearch = new FluxTextBox { BackColor = Ui.Carbon, ForeColor = Prism.Text, BorderStyle = BorderStyle.None,
                Font = Ui.Body, AccessibleName = "Search identities", CueBanner = "Search identities" };
            wardrobeField = new FluxInputWell(wardrobeSearch);
            wardrobeFavorites = new FluxButton { Text = "Favorites", Icon = FluxIcon.Star, Kind = FluxButtonKind.Secondary,
                BackColor = Prism.Panel, TextAlignCenteredWithIcon = true, AccessibleName = "Show favorite identities" };
            wardrobeFavorites.Click += (s, e) => {
                wardrobeFavoritesOnly = !wardrobeFavoritesOnly;
                identitySearch = wardrobeSearch.Text;
                wardrobeSearchClock.Stop();
                RefreshWardrobe();
            };
            hints.SetToolTip(wardrobeFavorites, "Filter by favorites. Click a portrait’s star or focus it and press F to save a favorite.");
            wardrobeSearchClock = new Timer { Interval = 120 };
            wardrobeSearchClock.Tick += (s, e) => { wardrobeSearchClock.Stop(); identitySearch = wardrobeSearch.Text; RefreshWardrobe(); };
            wardrobeSearch.TextChanged += (s, e) => { wardrobeSearchClock.Stop(); wardrobeSearchClock.Start(); };
            wardrobeSearch.KeyDown += (s, e) => {
                if (e.KeyCode == Keys.Escape && wardrobeSearch.Text.Length != 0) { wardrobeSearch.Text = ""; e.SuppressKeyPress = true; }
                else if (e.KeyCode == Keys.Down && wardrobeCards.Count != 0) { wardrobeCards[0].Focus(); e.SuppressKeyPress = true; }
            };
            hints.SetToolTip(wardrobeSearch, "Filter identities by name (Ctrl+F). Press Esc to clear or ↓ to browse.");
            wardrobeMenu = new FluxButton { Icon = FluxIcon.More, IconOnly = true, Kind = FluxButtonKind.Secondary, BackColor = Prism.Panel,
                AccessibleName = "Identity management: import, export, sort and profile conversion" };
            wardrobeMenu.Click += (s, e) => ShowWardrobeMenu();
            hints.SetToolTip(wardrobeMenu, "Import, export, sorting and profile-to-identity conversion.");
            wardrobeScroll = new FluxScrollView { InheritBackdrop = true, BackColor = Prism.Panel };
            wardrobeScroll.Content.BackColor = Prism.Panel;
            wardrobeScroll.Content.Padding = new Padding(0);
            wardrobeGrid = new FlowLayoutPanel { BackColor = Prism.Panel, WrapContents = true, FlowDirection = FlowDirection.LeftToRight,
                Margin = new Padding(0), Padding = new Padding(0), AccessibleRole = AccessibleRole.List, AccessibleName = "Identities" };
            wardrobeScroll.Content.Controls.Add(wardrobeGrid);
            foreach (Control c in new Control[] { wardrobeTitle, wardrobeCount, wardrobeNew, wardrobeFavorites, wardrobeField, wardrobeMenu, wardrobeScroll })
                wardrobeMain.Controls.Add(c);
            var searchIcon = new FluxPanel { BackColor = Prism.Panel, Name = "wardrobeSearchIcon" };
            searchIcon.Paint += (s, e) => {
                var material = searchIcon.Parent as PrismPanel;
                if (material != null) material.PaintBackdrop(e.Graphics, searchIcon);
                else using (var brush = new SolidBrush(searchIcon.BackColor)) e.Graphics.FillRectangle(brush, searchIcon.ClientRectangle);
                FluxIcons.Draw(e.Graphics, FluxIcon.Search, new Rectangle(Ui.S(3), Ui.S(3), Ui.S(18), Ui.S(18)), Ui.GoldDim);
            };
            wardrobeMain.Controls.Add(searchIcon);
            wardrobeMain.Resize += (s, e) => LayoutWardrobe();
            wardrobeMain.Paint += (s, e) => {
                int pad = Ui.S(22);
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var brush = new LinearGradientBrush(new Rectangle(pad, Ui.S(66), Ui.S(220), 2), Ui.Gold, Color.FromArgb(0, Ui.Gold), 0f))
                    e.Graphics.FillRectangle(brush, pad, Ui.S(66), Ui.S(220), 1);
                int jewelX = pad + Ui.S(226), jewelY = Ui.S(66);
                var jewel = new[] { new Point(jewelX, jewelY - Ui.S(4)), new Point(jewelX + Ui.S(4), jewelY),
                    new Point(jewelX, jewelY + Ui.S(4)), new Point(jewelX - Ui.S(4), jewelY) };
                using (var jewelBrush = new SolidBrush(Ui.GoldDim)) e.Graphics.FillPolygon(jewelBrush, jewel);
            };
            body.Controls.Add(wardrobeMain);

            wardrobeBar = new PrismPanel { Seed = 89, Radius = Ui.S(18), Lit = true };
            wardrobeSummary = new WardrobeSummary { Owner = this, BackColor = Prism.Panel };
            wardrobeSecondary = new FluxButton { Kind = FluxButtonKind.Outline, Icon = FluxIcon.Pencil, BackColor = Prism.Panel, TextAlignCenteredWithIcon = true };
            wardrobePrimary = new FluxButton { Kind = FluxButtonKind.Primary, Icon = FluxIcon.Play, BackColor = Prism.Panel, Font = Prism.TabStrong, TextAlignCenteredWithIcon = true };
            wardrobeRevert = new FluxButton { Text = "Revert", Icon = FluxIcon.Undo, Kind = FluxButtonKind.Ghost, BackColor = Prism.Panel,
                TextAlignCenteredWithIcon = true, AccessibleName = "Revert unsaved changes to the active identity" };
            wardrobeRevert.Click += (s, e) => RevertActiveIdentity();
            hints.SetToolTip(wardrobeRevert, "Discard unsaved changes and return to the saved version of the active identity.");
            wardrobeSecondary.Click += (s, e) => WardrobeSecondaryAction();
            wardrobePrimary.Click += (s, e) => WardrobePrimaryAction();
            foreach (Control c in new Control[] { wardrobeSummary, wardrobeRevert, wardrobeSecondary, wardrobePrimary })
                wardrobeBar.Controls.Add(c);
            wardrobeBar.Resize += (s, e) => LayoutWardrobeBar();
            body.Controls.Add(wardrobeBar);
        }

        private void LayoutWardrobe()
        {
            if (wardrobeMain == null) return;
            int pad = Ui.S(22), w = wardrobeMain.Width, top = Ui.S(16), rowH = Ui.S(44);
            wardrobeMenu.SetBounds(w - pad - Ui.S(42), top + (rowH - Ui.S(40)) / 2, Ui.S(42), Ui.S(40));
            bool dense = w < Ui.S(960);
            int newW = dense ? Ui.S(146) : Ui.S(176);
            int searchLeft = Math.Max(pad + Ui.S(240), wardrobeMenu.Left - Ui.S(8) - (dense ? Ui.S(156) : Ui.S(256)));
            int searchW = Math.Max(Ui.S(120), wardrobeMenu.Left - Ui.S(8) - searchLeft);
            wardrobeField.SetBounds(searchLeft, top + (rowH - Ui.S(36)) / 2, searchW, Ui.S(36));
            var icon = wardrobeMain.Controls["wardrobeSearchIcon"];
            if (icon != null) icon.SetBounds(wardrobeField.Left - Ui.S(30),
                wardrobeField.Top + (wardrobeField.Height - Ui.S(24)) / 2, Ui.S(24), Ui.S(24));
            int favoriteW = dense ? Ui.S(42) : Ui.S(130);
            wardrobeFavorites.IconOnly = dense;
            wardrobeFavorites.SetBounds(wardrobeField.Left - Ui.S(38) - favoriteW, top + (rowH - Ui.S(40)) / 2, favoriteW, Ui.S(40));
            wardrobeNew.SetBounds(wardrobeFavorites.Left - Ui.S(8) - newW, wardrobeFavorites.Top, newW, Ui.S(40));
            int titleW = Math.Max(Ui.S(120), Math.Min(Math.Min(Ui.S(280), wardrobeNew.Left - pad - Ui.S(80)),
                TextRenderer.MeasureText(wardrobeTitle.Text, wardrobeTitle.Font).Width + Ui.S(6)));
            wardrobeTitle.SetBounds(pad, top, titleW, rowH);
            int countW = Math.Min(Ui.S(148), Math.Max(Ui.S(82), wardrobeCount.PreferredWidthFor(wardrobeCount.Text)));
            wardrobeCount.SetBounds(wardrobeTitle.Right + Ui.S(10), top + (rowH - Ui.S(30)) / 2,
                Math.Min(countW, Math.Max(Ui.S(70), wardrobeNew.Left - wardrobeTitle.Right - Ui.S(18))), Ui.S(30));
            var area = new Rectangle(pad - Ui.S(4), Ui.S(84), w - pad * 2 + Ui.S(8), Math.Max(10, wardrobeMain.Height - Ui.S(84) - Ui.S(12)));
            wardrobeScroll.Bounds = area;
            ArrangeWardrobeCards();
            if (wardrobeEmpty != null)
                wardrobeEmpty.Bounds = new Rectangle(area.X, area.Y, area.Width, area.Height);
            wardrobeMain.Invalidate();
        }

        // Portrait cards keep a near-square face window.  Column count is chosen
        // so a small collection does not leave a 3+1 orphan, and so a short
        // window narrows the cards instead of cropping them into eye strips.
        private void ArrangeWardrobeCards()
        {
            if (wardrobeGrid == null || wardrobeScroll == null) return;
            int width = Math.Max(Ui.S(200), wardrobeScroll.ContentWidth);
            int viewH = Math.Max(Ui.S(140), wardrobeScroll.Height);
            int gap = Ui.S(14);
            int shown = wardrobeCards.Count;
            int minW = Ui.S(156);
            int maxW = Ui.S(420);
            const double minAspect = 0.92;
            int maxCols = 1;
            int countable = Math.Max(1, shown);
            for (int c = 1; c <= countable; c++)
            {
                if ((width - gap * (c - 1)) / c < minW) break;
                maxCols = c;
            }
            if (shown > 12) maxCols = Math.Min(maxCols, 6);
            int bestC = 1, bestW = Math.Min(width, maxW), bestH = (int)Math.Round(bestW * minAspect);
            int bestScore = int.MinValue;
            for (int cols = 1; cols <= maxCols; cols++)
            {
                int rows = Math.Max(1, (Math.Max(1, shown) + cols - 1) / cols);
                int cardW = (width - gap * (cols - 1)) / cols;
                cardW = Math.Min(Math.Max(minW, cardW), maxW);
                int naturalH = (int)Math.Round(cardW * minAspect);
                naturalH = Math.Max(Ui.S(150), Math.Min(naturalH, Ui.S(520)));
                int rowsGap = gap * Math.Max(0, rows - 1);
                bool fits = rows * naturalH + rowsGap <= viewH + Ui.S(6);
                int cardH = naturalH;
                if (!fits)
                {
                    int allowedH = Math.Max(Ui.S(148), (viewH - rowsGap) / Math.Max(1, rows));
                    int aspectW = (int)Math.Floor(allowedH / minAspect);
                    cardW = Math.Max(minW, Math.Min(cardW, aspectW));
                    cardH = (int)Math.Round(cardW * minAspect);
                    if (cardH > allowedH) cardH = allowedH;
                    fits = rows * cardH + rowsGap <= viewH + Ui.S(6);
                }
                int aspectMilli = cardW <= 0 ? 0 : cardH * 1000 / cardW;
                int orphan = shown <= 0 ? 0 : shown % cols;
                int score = aspectMilli >= 880 ? 900 : -1600;
                if (fits) score += 420;
                if (shown <= 0 || orphan == 0) score += 520;
                else score -= 220 * (cols - orphan);
                // Reward balanced small grids without favoring a single narrow
                // column in the middle of a wide desktop.
                if (shown > 0 && shown <= 6 && cols > 1 && rows > 1 && fits && aspectMilli >= 880) score += 180;
                if (aspectMilli >= 880) score += Math.Min(220, cardW / 3);
                int used = cols * cardW + gap * Math.Max(0, cols - 1);
                if (aspectMilli >= 880 && width - used < width / 3) score += 80;
                if (cardH < Ui.S(156)) score -= 500;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestC = cols;
                    bestW = cardW;
                    bestH = cardH;
                }
            }
            int gridW = bestC * bestW + gap * Math.Max(0, bestC - 1);
            int lead = Math.Max(0, (width - gridW) / 2);
            int rowsOut = Math.Max(1, (Math.Max(1, shown) + bestC - 1) / bestC);
            wardrobeGrid.SuspendLayout();
            wardrobeGrid.Margin = new Padding(lead, 0, 0, 0);
            wardrobeGrid.Size = new Size(gridW + Ui.S(2), Math.Max(Ui.S(10), rowsOut * (bestH + gap)));
            for (int i = 0; i < wardrobeCards.Count; i++)
            {
                var card = wardrobeCards[i];
                card.Size = new Size(bestW, bestH);
                card.Margin = new Padding(0, 0, (i + 1) % bestC == 0 ? 0 : gap, gap);
            }
            wardrobeGrid.ResumeLayout(true);
        }

        // ---------------- content ----------------

        private bool IsFavoriteIdentity(IdentityRecord record)
        {
            return record != null && favoriteIdentities.Contains(record.Id);
        }

        private void ToggleIdentityFavorite(IdentityLibraryEntry entry)
        {
            if (entry == null || !entry.Valid) return;
            string id = entry.Record.Id;
            bool added = favoriteIdentities.Add(id);
            if (!added) favoriteIdentities.Remove(id);
            if (!SaveVoicePreferences())
            {
                if (added) favoriteIdentities.Remove(id);
                else favoriteIdentities.Add(id);
                SetStatus("Could not save favorites. Check the settings folder.", true);
                return;
            }
            if (wardrobeFavoritesOnly && !added)
            {
                // Let the click or key handler unwind before retiring its card.
                BeginInvoke(new Action(() => {
                    if (IsDisposed || destination != DestIdentities) return;
                    RefreshWardrobe();
                    if (wardrobeCards.Count == 0) wardrobeFavorites.Focus();
                    else wardrobeCards[0].Focus();
                }));
            }
            else RefreshWardrobeSelection();
        }

        // Search always browses. Only the explicit apply routes can go live.
        private void BrowseWardrobe(string path, bool favoritesOnly)
        {
            wardrobeSearchClock.Stop();
            identitySearch = "";
            wardrobeFavoritesOnly = favoritesOnly;
            wardrobeSelectedPath = path;
            Navigate(DestIdentities);
            int i = wardrobeEntries.FindIndex(x => string.Equals(x.Path, path, StringComparison.OrdinalIgnoreCase));
            if (i >= 0)
            {
                SelectWardrobeEntry(path);
                wardrobeCards[i].Focus();
                wardrobeScroll.ScrollTo(Math.Max(0, wardrobeCards[i].Top - Ui.S(10)));
            }
            else
            {
                wardrobeSearch.Focus();
                if (!string.IsNullOrEmpty(path)) SetStatus("This identity is no longer in the wardrobe.", true);
            }
        }

        private void RefreshWardrobe()
        {
            if (wardrobeGrid == null) return;
            if (wardrobeSearch.Text != identitySearch)
            {
                wardrobeSearch.Text = identitySearch;
                wardrobeSearchClock.Stop();
            }
            bool restoreFocus = wardrobeGrid.ContainsFocus;
            string focusPath = restoreFocus ? wardrobeSelectedPath : null;
            wardrobeGrid.SuspendLayout();
            foreach (var card in wardrobeCards) card.Dispose();
            wardrobeCards.Clear();
            wardrobeEntries.Clear();
            if (wardrobeEmpty != null) { wardrobeEmpty.Dispose(); wardrobeEmpty = null; }
            List<IdentityLibraryEntry> entries;
            // Reuse the cue library's filename, size and timestamp invalidation.
            // Filtering no longer reparses every unchanged identity document.
            try { entries = DirectorEntries(); }
            catch (Exception error) { entries = new List<IdentityLibraryEntry>(); SetStatus("Identities could not be read. " + error.Message, true); }
            string needle = (identitySearch ?? "").Trim();
            IEnumerable<IdentityLibraryEntry> filtered = entries;
            wardrobeFavorites.Kind = wardrobeFavoritesOnly ? FluxButtonKind.Primary : FluxButtonKind.Secondary;
            wardrobeFavorites.Selected = wardrobeFavoritesOnly;
            wardrobeFavorites.AccessibleName = wardrobeFavoritesOnly ? "Favorites only. Show all identities" : "Show favorite identities";
            if (wardrobeFavoritesOnly) filtered = filtered.Where(x => x.Valid && IsFavoriteIdentity(x.Record));
            if (needle.Length != 0)
                filtered = filtered.Where(entry => (entry.Valid ? entry.Record.Name : Path.GetFileName(entry.Path))
                    .IndexOf(needle, StringComparison.CurrentCultureIgnoreCase) >= 0);
            var sorted = identitySort == "name"
                ? filtered.OrderBy(entry => entry.Valid ? entry.Record.Name : Path.GetFileName(entry.Path), StringComparer.CurrentCultureIgnoreCase)
                : filtered.OrderByDescending(entry => { try { return File.GetLastWriteTimeUtc(entry.Path).Ticks; } catch (Exception) { return 0L; } });
            // The included GENESIS collection leads in canonical ÆON, LYRA, ORION, VESPER order.
            var ordered = sorted.OrderBy(entry => entry.Valid ? GenesisCatalog.Rank(entry.Record.Id) : int.MaxValue);
            wardrobeEntries.AddRange(ordered);
            int valid = entries.Count(x => x.Valid);
            string countText = entries.Count == 0 ? "" : needle.Length != 0 || wardrobeFavoritesOnly ? wardrobeEntries.Count + " of " + entries.Count :
                valid + (valid == 1 ? " identity" : " identities") + (valid != entries.Count ? " · " + (entries.Count - valid) + " unreadable" : "");
            wardrobeCount.Set(countText, valid != entries.Count ? PrismTone.Warning : PrismTone.Idle);
            wardrobeCount.Visible = countText.Length != 0;
            if (wardrobeSelectedPath == null || !wardrobeEntries.Any(x => string.Equals(x.Path, wardrobeSelectedPath, StringComparison.OrdinalIgnoreCase)))
            {
                var activeEntry = wardrobeEntries.FirstOrDefault(x => x.Valid && activeIdentity != null && x.Record.Id == activeIdentity.Id);
                wardrobeSelectedPath = activeEntry != null ? activeEntry.Path : wardrobeEntries.Count != 0 ? wardrobeEntries[0].Path : null;
            }
            foreach (var entry in wardrobeEntries)
            {
                var local = entry;
                var card = new PortraitCard { BackColor = Prism.Panel };
                card.Title = entry.Valid ? entry.Record.Name : Path.GetFileNameWithoutExtension(entry.Path);
                card.AccessibleName = card.Title;
                OverflowTip.Set(card, card.Title);
                card.Invalid = !entry.Valid;
                card.Initials = Initials(card.Title);
                card.ImageProvider = size => local.Valid ? IdentityThumb(local.Record, size) : null;
                card.FavoriteRequested += (s, e) => ToggleIdentityFavorite(local);
                card.Chosen2 += (s, e) => SelectWardrobeEntry(local.Path);
                card.Invoked += (s, e) => SelectWardrobeEntry(local.Path);
                card.MenuRequested += (s, e) => { SelectWardrobeEntry(local.Path); ShowIdentityCardMenu(card, local); };
                card.KeyDown += (s, e) => WardrobeCardKey(card, e);
                wardrobeCards.Add(card);
                wardrobeGrid.Controls.Add(card);
            }
            wardrobeGrid.ResumeLayout(false);
            if (wardrobeEntries.Count == 0)
            {
                var empty = new EmptyState {
                    Emblem = needle.Length != 0 ? FluxIcon.Search : wardrobeFavoritesOnly ? FluxIcon.Star : FluxIcon.Profiles,
                    Title = needle.Length != 0 ? "No identity matches “" + needle + "”" : wardrobeFavoritesOnly ? "No favorites yet" : "No saved identities yet",
                    Detail = needle.Length != 0 ? (wardrobeFavoritesOnly ? "Clear the search or turn off Favorites." : "Clear the search to see every identity.") :
                        wardrobeFavoritesOnly ? "Turn off Favorites, then click a portrait’s star or focus a card and press F." :
                        "Choose New identity to save your face source, refinements, makeup and optional voice. Import from the ⋯ menu.",
                    Accent = Ui.Gold, BackColor = Prism.Panel };
                wardrobeMain.Controls.Add(empty);
                empty.BringToFront();
                wardrobeEmpty = empty;
            }
            RefreshWardrobeSelection();
            LayoutWardrobe();
            if (focusPath != null)
            {
                int index = wardrobeEntries.FindIndex(x => string.Equals(x.Path, focusPath, StringComparison.OrdinalIgnoreCase));
                if (index >= 0) wardrobeCards[index].Focus();
            }
        }

        private static string Initials(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "?";
            var parts = name.Trim().Split(new[] { ' ', '-', '_' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length == 0) return "?";
            string text = parts.Length >= 2 ? char.ConvertFromUtf32(char.ConvertToUtf32(parts[0], 0)) + char.ConvertFromUtf32(char.ConvertToUtf32(parts[1], 0))
                : char.ConvertFromUtf32(char.ConvertToUtf32(parts[0], 0));
            return text.ToUpper(CultureInfo.CurrentCulture);
        }

        private void WardrobeCardKey(PortraitCard card, KeyEventArgs e)
        {
            int index = wardrobeCards.IndexOf(card);
            if (index < 0) return;
            int columns = 1;
            for (int i = 1; i < wardrobeCards.Count; i++)
            {
                if (wardrobeCards[i].Top != wardrobeCards[0].Top) break;
                columns++;
            }
            int target = index;
            if (e.KeyCode == Keys.Right) target = index + 1;
            else if (e.KeyCode == Keys.Left) target = index - 1;
            else if (e.KeyCode == Keys.Down) target = index + columns;
            else if (e.KeyCode == Keys.Up) target = index - columns;
            else if (e.KeyCode == Keys.Home) target = 0;
            else if (e.KeyCode == Keys.End) target = wardrobeCards.Count - 1;
            else return;
            if (target >= 0 && target < wardrobeCards.Count)
            {
                wardrobeCards[target].Focus();
                wardrobeScroll.ScrollTo(Math.Max(0, wardrobeCards[target].Top - Ui.S(10)));
            }
            else if (target < 0 && e.KeyCode == Keys.Up) wardrobeSearch.Focus();
            e.Handled = true;
        }

        private IdentityLibraryEntry SelectedWardrobeEntry()
        {
            return wardrobeEntries.FirstOrDefault(x => string.Equals(x.Path, wardrobeSelectedPath, StringComparison.OrdinalIgnoreCase));
        }

        private void SelectWardrobeEntry(string path)
        {
            if (string.Equals(path, wardrobeSelectedPath, StringComparison.OrdinalIgnoreCase)) return;
            wardrobeSelectedPath = path;
            RefreshWardrobeSelection();
        }

        private bool IsActiveEntry(IdentityLibraryEntry entry)
        {
            return entry != null && entry.Valid && activeIdentity != null && entry.Record.Id == activeIdentity.Id;
        }

        private void RefreshWardrobeSelection()
        {
            if (wardrobeBar == null) return;
            bool pending = IdentityOperationInProgress();
            for (int i = 0; i < wardrobeCards.Count && i < wardrobeEntries.Count; i++)
            {
                var entry = wardrobeEntries[i];
                var card = wardrobeCards[i];
                bool active = IsActiveEntry(entry);
                var missing = entry.Valid ? IdentityStore.MissingAssets(root, entry.Record).Count + IdentityStore.MissingVoiceAssets(root, entry.Record).Count : 0;
                card.Active = active && !pending;
                card.Chosen = string.Equals(entry.Path, wardrobeSelectedPath, StringComparison.OrdinalIgnoreCase);
                card.Badge = !entry.Valid ? "Unreadable" : active && pending ? "Applying…" : active ? (Dirty ? "Active · unsaved changes" : "Active") :
                    missing != 0 ? "Files missing" : GenesisCatalog.IsBundled(entry.Record.Id) ? GenesisCatalog.CollectionLabel : "";
                card.BadgeTone = !entry.Valid ? PrismTone.Fault : active && pending ? PrismTone.Busy : active ? PrismTone.Live :
                    missing != 0 ? PrismTone.Warning : PrismTone.Idle;
                card.Favorite = entry.Valid && IsFavoriteIdentity(entry.Record);
                card.AccessibleName = card.Title + (card.Favorite ? ", favorite" : "") +
                    (card.Badge.Length == 0 ? "" : ", " + card.Badge) + (card.Chosen ? ", selected" : "");
                card.AccessibleDescription = entry.Valid ? "Press F to " + (card.Favorite ? "remove from" : "add to") + " favorites." : "";
                card.Invalidate();
            }
            var selected = SelectedWardrobeEntry();
            wardrobeSummary.Entry = selected;
            wardrobeSummary.Invalidate();
            bool isActive = IsActiveEntry(selected);
            wardrobeRevert.Visible = isActive && Dirty;
            if (selected == null)
            {
                wardrobeSecondary.Visible = false;
                bool filtered = wardrobeFavoritesOnly || !string.IsNullOrWhiteSpace(identitySearch);
                wardrobePrimary.Text = filtered ? "Show all identities" : "Save current look";
                wardrobePrimary.Icon = filtered ? FluxIcon.Reset : FluxIcon.Save;
                wardrobePrimary.Enabled = true;
                hints.SetToolTip(wardrobePrimary, filtered ? "Clear the search and favorites filter." : "Save the current look as your first identity.");
            }
            else if (!selected.Valid)
            {
                wardrobeSecondary.Visible = true;
                wardrobeSecondary.Text = "Show file";
                wardrobeSecondary.Icon = FluxIcon.External;
                wardrobePrimary.Text = "Use identity";
                wardrobePrimary.Icon = FluxIcon.Play;
                wardrobePrimary.Enabled = false;
                hints.SetToolTip(wardrobePrimary, "This identity file could not be read: " + selected.Error);
            }
            else if (isActive)
            {
                wardrobeSecondary.Visible = true;
                wardrobeSecondary.Text = "Edit look";
                wardrobeSecondary.Icon = FluxIcon.Pencil;
                hints.SetToolTip(wardrobeSecondary, "Open the editors in Studio for the active identity.");
                wardrobePrimary.Text = pending ? "Applying…" : "Update identity";
                wardrobePrimary.Icon = FluxIcon.Save;
                wardrobePrimary.Enabled = !pending && Dirty;
                hints.SetToolTip(wardrobePrimary, pending ? "Waiting for the engine to accept this identity." :
                    Dirty ? "Write your unsaved changes into “" + selected.Record.Name + "”." : "No unsaved changes — this identity matches your current look.");
            }
            else
            {
                var missing = IdentityStore.MissingAssets(root, selected.Record);
                missing.AddRange(IdentityStore.MissingVoiceAssets(root, selected.Record));
                wardrobeSecondary.Visible = true;
                wardrobeSecondary.Text = "Edit details";
                wardrobeSecondary.Icon = FluxIcon.Pencil;
                hints.SetToolTip(wardrobeSecondary, "Rename, relink files, capture a preview, export or delete this identity.");
                wardrobePrimary.Text = pending ? "Applying…" : "Use identity";
                wardrobePrimary.Icon = FluxIcon.Play;
                wardrobePrimary.Enabled = !pending && missing.Count == 0;
                hints.SetToolTip(wardrobePrimary, missing.Count != 0 ? "Files are missing: " + string.Join("; ", missing.ToArray()) + ". Relink them in Edit details." :
                    pending ? "Another identity switch is still being applied." :
                    "Apply “" + selected.Record.Name + "”" + (engine != null ? " live. The preview holds a blurred frame until the new face is verified." : "."));
            }
            wardrobePrimary.AccessibleName = wardrobePrimary.Text + (selected != null && selected.Valid ? " " + selected.Record.Name : "");
            wardrobePrimary.Invalidate();
            wardrobeSecondary.Invalidate();
            LayoutWardrobeBar();
        }

        private void LayoutWardrobeBar()
        {
            if (wardrobeBar == null) return;
            int h = wardrobeBar.Height, pad = Ui.S(16), ch = Ui.S(44), y = (h - ch) / 2;
            int primaryW = Ui.S(184), secondaryW = Ui.S(170);
            wardrobePrimary.SetBounds(wardrobeBar.Width - pad - primaryW, y, primaryW, ch);
            wardrobeSecondary.SetBounds(wardrobePrimary.Left - Ui.S(12) - secondaryW, y, secondaryW, ch);
            int left = wardrobeSecondary.Visible ? wardrobeSecondary.Left : wardrobePrimary.Left;
            if (wardrobeRevert.Visible)
            {
                wardrobeRevert.SetBounds(left - Ui.S(10) - Ui.S(110), y, Ui.S(110), ch);
                left = wardrobeRevert.Left;
            }
            wardrobeSummary.SetBounds(Ui.S(10), Ui.S(8), Math.Max(0, left - Ui.S(24)), h - Ui.S(16));
        }

        private void WardrobePrimaryAction()
        {
            var selected = SelectedWardrobeEntry();
            if (selected == null)
            {
                if (wardrobeFavoritesOnly || !string.IsNullOrWhiteSpace(identitySearch)) BrowseWardrobe(null, false);
                else SaveIdentityAs();
                return;
            }
            if (!selected.Valid) return;
            if (IsActiveEntry(selected)) UpdateActiveIdentity();
            else ApplyIdentityRecord(selected.Record, selected.Path, false);
            RefreshWardrobeSelection();
        }

        private void WardrobeSecondaryAction()
        {
            var selected = SelectedWardrobeEntry();
            if (selected == null) return;
            if (!selected.Valid)
            {
                try { System.Diagnostics.Process.Start("explorer.exe", "/select,\"" + selected.Path + "\""); }
                catch (Exception error) { SetStatus("Could not open the identities folder. " + error.Message, true); }
            }
            else if (IsActiveEntry(selected)) Navigate("Refinement");
            else { ShowIdentityEditor(selected); RefreshWardrobe(); }
        }

        private void ShowIdentityCardMenu(PortraitCard card, IdentityLibraryEntry entry)
        {
            var menu = new ContextMenuStrip();
            if (!entry.Valid)
            {
                menu.Items.Add(new ToolStripMenuItem("Unreadable: " + entry.Error) { Enabled = false });
            }
            else
            {
                bool active = IsActiveEntry(entry);
                var record = entry.Record;
                var use = new ToolStripMenuItem("Use identity") { Enabled = !active && !IdentityOperationInProgress() &&
                    IdentityStore.MissingAssets(root, record).Count == 0 && IdentityStore.MissingVoiceAssets(root, record).Count == 0 };
                use.Click += (s, e) => ApplyIdentityRecord(record, entry.Path, false);
                menu.Items.Add(use);
                var star = new ToolStripMenuItem(IsFavoriteIdentity(record) ? "Remove from favorites" : "Add to favorites") { ShortcutKeyDisplayString = "F" };
                star.Click += (s, e) => ToggleIdentityFavorite(entry);
                menu.Items.Add(star);
                var assign = new ToolStripMenuItem("Assign to director cue");
                for (int cueIndex = 0; cueIndex < DirectorCueCount; cueIndex++)
                {
                    int localSlot = cueIndex;
                    string cueText = "Cue " + (cueIndex + 1).ToString(CultureInfo.InvariantCulture);
                    if (DirectorCueSlotFor(record.Id) == cueIndex) cueText += "  (assigned)";
                    var slotItem = new ToolStripMenuItem(cueText);
                    slotItem.Click += (s, e) => { AssignIdentityToCue(record, localSlot); RefreshWardrobeSelection(); };
                    assign.DropDownItems.Add(slotItem);
                }
                menu.Items.Add(assign);
                var edit = new ToolStripMenuItem("Edit details…");
                edit.Click += (s, e) => { ShowIdentityEditor(entry); RefreshWardrobe(); };
                menu.Items.Add(edit);
                var rename = new ToolStripMenuItem("Rename…");
                rename.Click += (s, e) => { RenameIdentity(record, entry.Path); RefreshWardrobe(); };
                menu.Items.Add(rename);
                var duplicate = new ToolStripMenuItem("Duplicate");
                duplicate.Click += (s, e) => { DuplicateIdentity(record); RefreshWardrobe(); };
                menu.Items.Add(duplicate);
                var capture = new ToolStripMenuItem(File.Exists(IdentityStore.ResolvePreview(root, record) ?? "") ? "Replace preview from live output" : "Capture preview from live output") {
                    Enabled = active && CanCaptureIdentityPreview(),
                    ToolTipText = active ? "Uses the current verified transformed frame." : "Use this identity with the camera running to capture its preview." };
                capture.Click += (s, e) => { CapturePreviewFor(record, entry.Path); RefreshWardrobe(); };
                menu.Items.Add(capture);
                var export = new ToolStripMenuItem("Export…");
                export.Click += (s, e) => ExportIdentity(record);
                menu.Items.Add(export);
                menu.Items.Add(new ToolStripSeparator());
                var delete = new ToolStripMenuItem("Delete…");
                delete.Click += (s, e) => { if (DeleteIdentity(record, entry.Path)) { wardrobeSelectedPath = null; RefreshWardrobe(); } };
                menu.Items.Add(delete);
            }
            Ui.StyleMenu(menu);
            menu.Closed += (s, e) => BeginInvoke(new Action(() => { menu.Dispose(); if (!card.IsDisposed) card.Focus(); }));
            menu.Show(card, card.MenuAnchor());
        }

        private void ShowWardrobeMenu()
        {
            var menu = new ContextMenuStrip();
            var import = new ToolStripMenuItem("Import identity…");
            import.Click += (s, e) => { ImportIdentity(); RefreshWardrobe(); };
            menu.Items.Add(import);
            var selected = SelectedWardrobeEntry();
            var export = new ToolStripMenuItem("Export selected identity…") { Enabled = selected != null && selected.Valid };
            export.Click += (s, e) => { if (selected != null && selected.Valid) ExportIdentity(selected.Record); };
            menu.Items.Add(export);
            menu.Items.Add(new ToolStripSeparator());
            var byModified = new ToolStripMenuItem("Sort by last modified") { Checked = identitySort != "name" };
            byModified.Click += (s, e) => { identitySort = "modified"; Remember(); RefreshWardrobe(); };
            var byName = new ToolStripMenuItem("Sort by name") { Checked = identitySort == "name" };
            byName.Click += (s, e) => { identitySort = "name"; Remember(); RefreshWardrobe(); };
            menu.Items.Add(byModified);
            menu.Items.Add(byName);
            menu.Items.Add(new ToolStripSeparator());
            var profileImport = new ToolStripMenuItem("Import profile as identity…");
            profileImport.Click += (s, e) => { ImportProfileAsIdentity(); RefreshWardrobe(); };
            menu.Items.Add(profileImport);
            menu.Items.Add(new ToolStripSeparator());
            var folder = new ToolStripMenuItem("Open identities folder");
            folder.Click += (s, e) => {
                try { Directory.CreateDirectory(IdentityStore.Folder(root)); System.Diagnostics.Process.Start("explorer.exe", "\"" + IdentityStore.Folder(root) + "\""); }
                catch (Exception error) { SetStatus("Could not open the identities folder. " + error.Message, true); }
            };
            menu.Items.Add(folder);
            var restoreIncluded = new ToolStripMenuItem("Restore included GENESIS identities");
            restoreIncluded.Click += (s, e) => { SeedGenesisIdentities(true); RefreshWardrobe(); };
            menu.Items.Add(restoreIncluded);
            Ui.StyleMenu(menu);
            menu.Closed += (s, e) => BeginInvoke(new Action(() => { menu.Dispose(); if (!wardrobeMenu.IsDisposed) wardrobeMenu.Focus(); }));
            menu.Show(wardrobeMenu, new Point(wardrobeMenu.Width - menu.PreferredSize.Width, wardrobeMenu.Height));
        }

        // Selected identity summary for the wardrobe action bar.
        private sealed class WardrobeSummary : Control
        {
            public Portal Owner;
            public IdentityLibraryEntry Entry;

            public WardrobeSummary()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                AccessibleRole = AccessibleRole.StaticText;
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var g = e.Graphics;
                var material = Parent as PrismPanel;
                if (material != null) material.PaintBackdrop(g, this);
                else using (var brush = new SolidBrush(BackColor)) g.FillRectangle(brush, ClientRectangle);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                if (Entry == null || Owner == null)
                {
                    TextRenderer.DrawText(g, "Select an identity to see what it contains.", Ui.Body, new Rectangle(Ui.S(10), 0, Width - Ui.S(10), Height),
                        Ui.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
                    AccessibleName = "No identity selected";
                    return;
                }
                int thumb = Height - Ui.S(4);
                var art = new Rectangle(Ui.S(8), (Height - thumb) / 2, thumb, thumb);
                Image image = Entry.Valid ? Owner.IdentityThumb(Entry.Record, art.Size) : null;
                using (var path = Ui.Rounded(art, Ui.S(8)))
                {
                    if (image != null)
                    {
                        var state = g.Save();
                        g.SetClip(path);
                        g.DrawImage(image, art);
                        g.Restore(state);
                    }
                    else
                    {
                        Ui.FillPath(g, path, Prism.PanelRaised);
                        FluxIcons.Draw(g, FluxIcon.Person, Rectangle.Inflate(art, -thumb / 4, -thumb / 4), Ui.Faint);
                    }
                    bool active = Owner.IsActiveEntry(Entry);
                    Ui.StrokePath(g, path, active ? Ui.Gold : Prism.Edge, active ? 1.6f : 1f);
                }
                int x = art.Right + Ui.S(16);
                string name = Entry.Valid ? Entry.Record.Name : Path.GetFileName(Entry.Path);
                int nameW = Math.Min(Ui.S(240), Math.Max(Ui.S(80), Width / 3));
                TextRenderer.DrawText(g, Prism.Ellipsize(name, Prism.Name, nameW), Prism.Name, new Rectangle(x, 0, nameW, Height), Prism.Text,
                    TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix);
                x += Math.Min(nameW, TextRenderer.MeasureText(name, Prism.Name).Width) + Ui.S(22);
                var facts = Owner.IdentityFacts(Entry);
                var spoken = new List<string> { name };
                foreach (var fact in facts)
                {
                    int iconSize = Ui.S(18);
                    int textW = TextRenderer.MeasureText(fact.Value, Ui.Body).Width;
                    if (x + iconSize + Ui.S(8) + Math.Min(textW, Ui.S(60)) > Width) break;
                    using (var pen = new Pen(Prism.Edge))
                        g.DrawLine(pen, x - Ui.S(12), Ui.S(14), x - Ui.S(12), Height - Ui.S(14));
                    FluxIcons.Draw(g, fact.Key, new Rectangle(x, (Height - iconSize) / 2, iconSize, iconSize), Prism.Quiet);
                    int available = Math.Min(textW, Width - x - iconSize - Ui.S(10));
                    TextRenderer.DrawText(g, fact.Value, Ui.Body, new Rectangle(x + iconSize + Ui.S(8), 0, available, Height), Prism.Text,
                        TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                    x += iconSize + Ui.S(8) + available + Ui.S(26);
                    spoken.Add(fact.Value);
                }
                AccessibleName = string.Join(", ", spoken.ToArray());
            }
        }

        private List<KeyValuePair<FluxIcon, string>> IdentityFacts(IdentityLibraryEntry entry)
        {
            var facts = new List<KeyValuePair<FluxIcon, string>>();
            if (entry == null || !entry.Valid)
            {
                facts.Add(new KeyValuePair<FluxIcon, string>(FluxIcon.Warning, entry == null ? "" : "Unreadable identity file"));
                return facts;
            }
            var record = entry.Record;
            string face = IdentityStore.ResolveAvatar(root, record);
            bool faceMissing = !string.IsNullOrEmpty(record.AvatarReference) && (face == null || !File.Exists(face));
            facts.Add(new KeyValuePair<FluxIcon, string>(FluxIcon.Camera, string.IsNullOrEmpty(record.AvatarReference) ? "Camera only" :
                faceMissing ? "Face image missing" : Path.GetFileNameWithoutExtension(face)));
            var cosmetic = new HashSet<string>(CosmeticIds(), StringComparer.Ordinal);
            bool refineOn = Profiles.GetBool(record.Appearance, "neotrix_enabled") && Profiles.GetBool(record.Appearance, "refinement_enabled");
            int changed = Registry.Params.Count(p => {
                if (cosmetic.Contains(p.Id) || p.Id == "neotrix_enabled" || p.Id == "refinement_enabled") return false;
                object value;
                return record.Appearance.TryGetValue(p.Id, out value) && value != null && !object.Equals(Registry.Get(p.Id).Coerce(value), p.Coerce(p.Neutral));
            });
            facts.Add(new KeyValuePair<FluxIcon, string>(FluxIcon.Refinement, !refineOn ? "Refinement off" :
                changed == 0 ? "Neutral" : changed + (changed == 1 ? " adjustment" : " adjustments")));
            facts.Add(new KeyValuePair<FluxIcon, string>(FluxIcon.Makeup, Profiles.GetBool(record.Appearance, "cosmetrix_enabled") ?
                (record.MakeupPreset ?? "Makeup on") : "Makeup off"));
            if (record.Voice != null)
            {
                bool voiceMissing = IdentityStore.MissingVoiceAssets(root, record).Count != 0;
                facts.Add(new KeyValuePair<FluxIcon, string>(FluxIcon.Voice, voiceMissing ? "Voice model missing" :
                    Path.GetFileNameWithoutExtension(IdentityStore.ResolveReference(root, record.Voice.ModelReference) ?? record.Voice.ModelReference)));
            }
            return facts;
        }
    }
}
