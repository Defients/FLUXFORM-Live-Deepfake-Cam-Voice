using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace Fluxform
{
    // SYMMETRIX macro editor.  This control deliberately owns only gesture
    // input, keyboard focus and presentation; the mutation coordinator owns
    // canonical state.  A preview therefore never becomes history here, and
    // Escape means restore-the-gesture-origin rather than return-to-zero.
    internal sealed class SymmetrixMacroControl : UserControl
    {
        private readonly Label caption = new Label();
        private readonly FluxTextBox editor = new FluxTextBox();
        private readonly Label state = new Label();
        private readonly Label low = new Label();
        private readonly Label center = new Label();
        private readonly Label high = new Label();
        private readonly ToolTip tips = Ui.SharedTooltip();
        private readonly Timer wheelCommitClock = new Timer { Interval = 450 };
        private readonly HashSet<Keys> heldAdjustmentKeys = new HashSet<Keys>();
        private bool syncing, editing, invalidEntry, gestureActive, wheelGestureActive;
        private bool mouseGestureActive, keyboardGestureActive;
        private double position, gestureOriginPosition;
        private string statusText = "Starting look";
        private string detailText = "";
        private bool unavailable, degraded, positiveExhausted, negativeExhausted;
        private int activeMemberCount, saturatedMemberCount, clippedMemberCount;

        public event EventHandler AdjustmentStarted;
        public event Action<double> AdjustmentPreviewed;
        public event Action<double> AdjustmentCommitted;
        public event EventHandler AdjustmentCancelled;

        public SymmetrixRecipeDefinition Recipe { get; private set; }

        public SymmetrixMacroControl(SymmetrixRecipeDefinition recipe)
        {
            if (recipe == null) throw new ArgumentNullException("recipe");
            Recipe = recipe;
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.UserPaint | ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            Height = Ui.S(66);
            Width = Ui.S(320);
            BackColor = Ui.Obsidian;
            TabStop = true;
            AccessibleName = recipe.Title + " macro";
            AccessibleDescription = "Adjusts " + recipe.Title + " relative to the captured starting look. Escape cancels an active gesture.";

            caption.Text = recipe.Title;
            caption.Font = Ui.Body;
            caption.ForeColor = Ui.Spectral;
            caption.AutoSize = false;
            caption.AutoEllipsis = true;
            caption.TextAlign = ContentAlignment.MiddleLeft;
            caption.UseMnemonic = false;
            caption.BackColor = BackColor;

            editor.BorderStyle = BorderStyle.None;
            editor.BackColor = Ui.Blend(BackColor, Ui.Spectral, .045);
            editor.ForeColor = Ui.Spectral;
            editor.Font = Ui.Value;
            editor.TextAlign = HorizontalAlignment.Center;
            editor.Text = FormatPosition(0);
            editor.AccessibleName = recipe.Title + " raw macro position";

            state.Font = Ui.MonoSmall;
            state.ForeColor = Ui.Muted;
            state.AutoSize = false;
            state.AutoEllipsis = true;
            state.TextAlign = ContentAlignment.MiddleRight;
            state.UseMnemonic = false;
            state.BackColor = BackColor;

            low.Text = recipe.LowLabel;
            center.Text = recipe.CenterLabel;
            high.Text = recipe.HighLabel;
            foreach (var label in new[] { low, center, high })
            {
                label.Font = Ui.MonoSmall;
                label.ForeColor = Ui.Faint;
                label.BackColor = BackColor;
                label.AutoSize = false;
                label.AutoEllipsis = true;
                label.UseMnemonic = false;
            }
            low.TextAlign = ContentAlignment.MiddleLeft;
            center.TextAlign = ContentAlignment.MiddleCenter;
            high.TextAlign = ContentAlignment.MiddleRight;

            Controls.Add(caption);
            Controls.Add(editor);
            Controls.Add(state);
            Controls.Add(low);
            Controls.Add(center);
            Controls.Add(high);

            string description = recipe.Title + " macro. Range " + FormatPosition(recipe.MinOffset) +
                " to " + FormatPosition(recipe.MaxOffset) + " " + recipe.Unit +
                ". Zero is the captured starting look, not necessarily neutral underlying parameters. " +
                "Arrow keys adjust; Shift uses fine increments; Page keys move faster; Escape cancels an active gesture.";
            tips.SetToolTip(this, description);
            tips.SetToolTip(caption, description);
            tips.SetToolTip(editor, "Type a raw macro position, then press Enter. Valid travel is clamped to the reviewed recipe domain. Escape restores the current gesture text.");
            editor.KeyDown += EditorKey;
            editor.TextChanged += (s, e) => { if (!syncing) { invalidEntry = false; Invalidate(); } };
            editor.Leave += (s, e) => CommitEditor();
            editor.GotFocus += (s, e) => { editing = true; Invalidate(); };
            editor.LostFocus += (s, e) => { editing = false; Invalidate(); };

            wheelCommitClock.Tick += (s, e) => {
                wheelCommitClock.Stop();
                if (wheelGestureActive) EndGesture(true);
            };
            UpdateText();
        }

        public double Position
        {
            get { return position; }
        }

        public void SetPositionSilently(double value)
        {
            position = ClampPosition(value);
            syncing = true;
            try { editor.Text = FormatPosition(position); }
            finally { syncing = false; }
            UpdateText();
            Invalidate();
        }

        public void SetEvidence(SymmetrixAvailability availability, SymmetrixEvaluation evaluation)
        {
            unavailable = availability != null && !availability.Available;
            degraded = availability != null && availability.Available && availability.Degraded;
            if (evaluation != null)
            {
                activeMemberCount = evaluation.ActiveMembers.Count;
                saturatedMemberCount = evaluation.SaturatedMembers.Count;
                clippedMemberCount = 0;
                positiveExhausted = evaluation.PositiveExhausted;
                negativeExhausted = evaluation.NegativeExhausted;
                detailText = evaluation.Explanation ?? "";
            }
            else
            {
                activeMemberCount = saturatedMemberCount = clippedMemberCount = 0;
                positiveExhausted = negativeExhausted = false;
                detailText = availability == null ? "" : availability.Reason;
            }
            statusText = availability != null && !availability.Available ? "Unavailable" :
                positiveExhausted || negativeExhausted ? "At limit" :
                degraded ? "Degraded" :
                activeMemberCount == 0 ? "No active members" : "Starting look";
            if (activeMemberCount != 0 && !unavailable)
                statusText = saturatedMemberCount != 0 || clippedMemberCount != 0 ? "At limit" :
                    degraded ? "Degraded" : "Live";
            UpdateText();
            Invalidate();
        }

        private string FormatPosition(double value)
        {
            return Ui.FormatNumber(value, Math.Abs(value % 1) < .000001 ? 0 : 1) + " " + Recipe.Unit;
        }

        private double ClampPosition(double value)
        {
            if (double.IsNaN(value) || double.IsInfinity(value)) return position;
            return Math.Max(Recipe.MinOffset, Math.Min(Recipe.MaxOffset, value));
        }

        private void UpdateText()
        {
            state.Text = statusText;
            caption.ForeColor = unavailable ? Ui.Faint : Math.Abs(position) > .000001 ? Ui.Gold : Ui.Spectral;
            state.ForeColor = unavailable ? Ui.Error : positiveExhausted || negativeExhausted ? Ui.Gold :
                degraded ? Ui.Cyan : Ui.Muted;
            string members = string.Join(", ", Recipe.Members.Select(m => m.Id).ToArray());
            string tip = Recipe.Title + " (" + (Recipe.Experimental ? "experimental" : "calibrated") +
                "). Range " + FormatPosition(Recipe.MinOffset) + " to " + FormatPosition(Recipe.MaxOffset) + " " + Recipe.Unit +
                ". Zero is the captured starting look.\nMembers: " + members + ".";
            if (!string.IsNullOrEmpty(detailText)) tip += "\n" + detailText;
            tip += "\nArrow keys adjust (Shift fine, Page fast); Ctrl+wheel when focused; Escape cancels active gesture.";
            tips.SetToolTip(this, tip);
            tips.SetToolTip(caption, tip);
            AccessibleDescription = tip;
        }

        protected override void OnBackColorChanged(EventArgs e)
        {
            base.OnBackColorChanged(e);
            caption.BackColor = BackColor;
            state.BackColor = BackColor;
            low.BackColor = BackColor;
            center.BackColor = BackColor;
            high.BackColor = BackColor;
            editor.BackColor = Ui.Blend(BackColor, Ui.Spectral, .045);
        }

        private void BeginGesture(bool wheel)
        {
            if (gestureActive || unavailable) return;
            gestureActive = true;
            wheelGestureActive = wheel;
            gestureOriginPosition = position;
            var started = AdjustmentStarted;
            if (started != null) started(this, EventArgs.Empty);
        }

        private void PreviewGesture(double value)
        {
            if (!gestureActive) return;
            double next = ClampPosition(value);
            if (Math.Abs(next - position) < .000001) return;
            position = next;
            syncing = true;
            try { if (!editing) editor.Text = FormatPosition(position); }
            finally { syncing = false; }
            UpdateText();
            Invalidate();
            var previewed = AdjustmentPreviewed;
            if (previewed != null) previewed(position);
        }

        private void EndGesture(bool commit)
        {
            if (!gestureActive) return;
            double finalPosition = position;
            gestureActive = false;
            wheelGestureActive = false;
            mouseGestureActive = false;
            keyboardGestureActive = false;
            heldAdjustmentKeys.Clear();
            wheelCommitClock.Stop();
            if (commit)
            {
                var committed = AdjustmentCommitted;
                if (committed != null) committed(finalPosition);
            }
            else
            {
                position = gestureOriginPosition;
                syncing = true;
                try { editor.Text = FormatPosition(position); }
                finally { syncing = false; }
                UpdateText();
                Invalidate();
                var cancelled = AdjustmentCancelled;
                if (cancelled != null) cancelled(this, EventArgs.Empty);
            }
        }

        private double PositionAt(int x)
        {
            var track = TrackBounds();
            double amount = track.Width <= 1 ? 0 : (double)(x - track.Left) / track.Width;
            amount = Math.Max(0, Math.Min(1, amount));
            return Recipe.MinOffset + amount * (Recipe.MaxOffset - Recipe.MinOffset);
        }

        private Rectangle TrackBounds()
        {
            int margin = Ui.S(9);
            return new Rectangle(margin, Ui.S(31), Math.Max(Ui.S(50), Width - margin * 2), Ui.S(13));
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && !unavailable)
            {
                Focus();
                BeginGesture(false);
                mouseGestureActive = gestureActive;
                Capture = true;
                PreviewGesture(PositionAt(e.X));
            }
            base.OnMouseDown(e);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (mouseGestureActive) PreviewGesture(PositionAt(e.X));
            base.OnMouseMove(e);
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (e.Button == MouseButtons.Left && mouseGestureActive)
            {
                mouseGestureActive = false;
                Capture = false;
                EndGesture(true);
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture && mouseGestureActive)
            {
                mouseGestureActive = false;
                EndGesture(false);
            }
            base.OnMouseCaptureChanged(e);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            // Directive contract: ordinary wheel input must scroll the inspector
            // without silently editing a live look.  Only explicit focus plus
            // Ctrl adjusts this macro, and handled events are consumed once.
            bool focused = Focused || ContainsFocus;
            bool ctrl = (Control.ModifierKeys & Keys.Control) == Keys.Control;
            if (!unavailable && focused && ctrl)
            {
                if (!gestureActive) BeginGesture(true);
                if (wheelGestureActive)
                {
                    double step = (Control.ModifierKeys & Keys.Shift) == Keys.Shift ? .1 : 1.0;
                    PreviewGesture(position + (e.Delta > 0 ? step : -step));
                    wheelCommitClock.Stop();
                    wheelCommitClock.Start();
                }
                var handled = e as HandledMouseEventArgs;
                if (handled != null) handled.Handled = true;
            }
            base.OnMouseWheel(e);
        }

        private static bool AdjustmentKey(Keys key)
        {
            return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down ||
                key == Keys.PageUp || key == Keys.PageDown || key == Keys.Home || key == Keys.End;
        }

        private double KeyDelta(Keys key, bool shift)
        {
            double fine = shift ? .1 : 1.0;
            if (key == Keys.Left || key == Keys.Down) return -fine;
            if (key == Keys.Right || key == Keys.Up) return fine;
            if (key == Keys.PageDown) return -10;
            if (key == Keys.PageUp) return 10;
            return 0;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            if (!editing && !unavailable && AdjustmentKey(e.KeyCode))
            {
                if (!gestureActive) BeginGesture(false);
                keyboardGestureActive = true;
                heldAdjustmentKeys.Add(e.KeyCode);
                if (e.KeyCode == Keys.Home) PreviewGesture(Recipe.MinOffset);
                else if (e.KeyCode == Keys.End) PreviewGesture(Recipe.MaxOffset);
                else PreviewGesture(position + KeyDelta(e.KeyCode, e.Shift));
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Escape && gestureActive)
            {
                EndGesture(false);
                e.SuppressKeyPress = true;
            }
            base.OnKeyDown(e);
        }

        protected override void OnKeyUp(KeyEventArgs e)
        {
            if (keyboardGestureActive && AdjustmentKey(e.KeyCode))
            {
                heldAdjustmentKeys.Remove(e.KeyCode);
                if (heldAdjustmentKeys.Count == 0) EndGesture(true);
                e.SuppressKeyPress = true;
            }
            base.OnKeyUp(e);
        }

        protected override void OnLostFocus(EventArgs e)
        {
            if (keyboardGestureActive && !ContainsFocus) EndGesture(false);
            base.OnLostFocus(e);
        }

        private void EditorKey(object sender, KeyEventArgs e)
        {
            if (e.KeyCode == Keys.Enter)
            {
                CommitEditor();
                e.SuppressKeyPress = true;
            }
            else if (e.KeyCode == Keys.Escape)
            {
                syncing = true;
                editor.Text = FormatPosition(position);
                syncing = false;
                invalidEntry = false;
                Invalidate();
                e.SuppressKeyPress = true;
            }
        }

        private void CommitEditor()
        {
            if (syncing || !editing) return;
            string text = editor.Text.Trim();
            if (text.EndsWith(Recipe.Unit, StringComparison.OrdinalIgnoreCase))
                text = text.Substring(0, text.Length - Recipe.Unit.Length).Trim();
            double parsed;
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out parsed) &&
                !double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out parsed))
            {
                syncing = true;
                editor.Text = FormatPosition(position);
                syncing = false;
                invalidEntry = true;
                Invalidate();
                return;
            }
            invalidEntry = false;
            if (unavailable)
            {
                syncing = true;
                editor.Text = FormatPosition(position);
                syncing = false;
                return;
            }
            BeginGesture(false);
            PreviewGesture(parsed);
            EndGesture(true);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            int margin = Ui.S(8);
            int rowHeight = Ui.S(25);
            int editorWidth = Ui.S(64);
            int stateWidth = Math.Max(Ui.S(70), Width / 4);
            editor.SetBounds(Width - margin - editorWidth, Ui.S(2), editorWidth, rowHeight - Ui.S(3));
            state.SetBounds(editor.Left - Ui.S(5) - stateWidth, Ui.S(4), stateWidth, rowHeight - Ui.S(6));
            caption.SetBounds(margin, 0, Math.Max(Ui.S(40), state.Left - margin - Ui.S(4)), rowHeight);
            int labelY = Height - Ui.S(17);
            int labelH = Ui.S(13);
            int end = Math.Max(Ui.S(52), Width / 4);
            low.SetBounds(margin, labelY, end, labelH);
            center.SetBounds(Width / 2 - end / 2, labelY, end, labelH);
            high.SetBounds(Width - margin - end, labelY, end, labelH);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            using (var brush = new SolidBrush(BackColor))
                g.FillRectangle(brush, ClientRectangle);
            Color underline = invalidEntry ? Ui.Error : editing ? Ui.GoldDim : Ui.StructureSoft;
            using (var path = Ui.Rounded(Rectangle.Inflate(editor.Bounds, Ui.S(3), Ui.S(1)), Ui.S(5)))
            {
                Ui.FillPath(g, path, editor.BackColor);
                Ui.StrokePath(g, path, underline, 1);
            }

            var track = TrackBounds();
            int railY = track.Y + track.Height / 2;
            using (var pen = new Pen(unavailable ? Ui.StructureSoft : Ui.Blend(Ui.StructureSoft, Ui.Spectral, .16), 1))
                g.DrawLine(pen, track.Left, railY, track.Right, railY);
            double span = Recipe.MaxOffset - Recipe.MinOffset;
            double zeroAmount = span == 0 ? 0 : (0 - Recipe.MinOffset) / span;
            int zeroX = track.Left + (int)Math.Round(zeroAmount * track.Width);
            using (var pen = new Pen(Ui.Faint, 1))
                g.DrawLine(pen, zeroX, railY - Ui.S(5), zeroX, railY + Ui.S(5));

            double amount = span == 0 ? 0 : (position - Recipe.MinOffset) / span;
            int x = track.Left + (int)Math.Round(Math.Max(0, Math.Min(1, amount)) * track.Width);
            int cx = Math.Min(x, zeroX), cw = Math.Abs(x - zeroX);
            if (cw > 0)
                using (var pen = new Pen(position >= 0 ? Ui.Gold : Ui.Cyan, 2))
                    g.DrawLine(pen, cx, railY, cx + cw, railY);
            if ((positiveExhausted && position > 0) || (negativeExhausted && position < 0))
                using (var pen = new Pen(Ui.GoldDim, 1))
                    g.DrawLine(pen, x, railY - Ui.S(7), x, railY + Ui.S(7));
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(unavailable ? Ui.Faint : position >= 0 ? Ui.Gold : Ui.Cyan))
                g.FillEllipse(brush, x - Ui.S(4), railY - Ui.S(4), Ui.S(8), Ui.S(8));
            using (var pen = new Pen(Ui.Void, 1))
                g.DrawEllipse(pen, x - Ui.S(4), railY - Ui.S(4), Ui.S(8), Ui.S(8));
            if (saturatedMemberCount != 0 || clippedMemberCount != 0)
            {
                string marker = "limit " + Math.Max(saturatedMemberCount, clippedMemberCount).ToString(CultureInfo.InvariantCulture);
                using (var brush = new SolidBrush(Ui.GoldDim))
                    g.DrawString(marker, Ui.MonoSmall, brush, track.Right - Ui.S(56), track.Y - Ui.S(8));
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                wheelCommitClock.Stop();
                wheelCommitClock.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
