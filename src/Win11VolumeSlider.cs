// YRT-GPT. Original vector volume control. All geometry is drawn at the current DPI.
using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace YrtMusic
{
    internal sealed class Win11VolumeSlider : Control
    {
        private int selectedValue = 35, lastAudibleValue = 35, smallChange = 1, largeChange = 10;
        private int wheelRemainder;
        private bool dragging, speakerPressed, hoverThumb, hoverSpeaker;
        private float dragOffset;
        private Color activeColor = Color.FromArgb(0, 103, 192), trackColor = Color.FromArgb(160, 160, 160), thumbColor = Color.White;
        private string muteAccessibleName = "Mute", unmuteAccessibleName = "Unmute";

        public Win11VolumeSlider()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                ControlStyles.ResizeRedraw | ControlStyles.Selectable | ControlStyles.SupportsTransparentBackColor, true);
            TabStop = true; Size = new Size(240, 36); BackColor = Color.Transparent;
            ForeColor = SystemColors.ControlText; AccessibleRole = AccessibleRole.Slider; Cursor = Cursors.Hand;
        }

        [DefaultValue(35)]
        public int Value { get { return selectedValue; } set { SetValue(value, false); } }
        [DefaultValue(0)]
        public int Minimum { get { return 0; } set { if (value != 0) throw new ArgumentOutOfRangeException("value", "Volume minimum is 0."); } }
        [DefaultValue(100)]
        public int Maximum { get { return 100; } set { if (value != 100) throw new ArgumentOutOfRangeException("value", "Volume maximum is 100."); } }
        [DefaultValue(1)]
        public int SmallChange { get { return smallChange; } set { CheckChange(value); smallChange = value; } }
        [DefaultValue(10)]
        public int LargeChange { get { return largeChange; } set { CheckChange(value); largeChange = value; } }
        public Color ActiveColor { get { return activeColor; } set { if (activeColor != value) { activeColor = value; Invalidate(); } } }
        public Color TrackColor { get { return trackColor; } set { if (trackColor != value) { trackColor = value; Invalidate(); } } }
        public Color ThumbColor { get { return thumbColor; } set { if (thumbColor != value) { thumbColor = value; Invalidate(); } } }
        public string MuteAccessibleName { get { return muteAccessibleName; } set { muteAccessibleName = value ?? ""; } }
        public string UnmuteAccessibleName { get { return unmuteAccessibleName; } set { unmuteAccessibleName = value ?? ""; } }
        public event EventHandler ValueChanged;
        public event EventHandler Scroll;

        private static void CheckChange(int value)
        { if (value < 1 || value > 100) throw new ArgumentOutOfRangeException("value", "A volume change must be between 1 and 100."); }
        private void SetValue(long value, bool userInput)
        {
            int bounded = (int)Math.Max(0, Math.Min(100, value));
            if (selectedValue == bounded) return;
            selectedValue = bounded; if (bounded > 0) lastAudibleValue = bounded;
            Invalidate(); AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
            EventHandler changed = ValueChanged; if (changed != null) changed(this, EventArgs.Empty);
            if (userInput) { EventHandler scrolled = Scroll; if (scrolled != null) scrolled(this, EventArgs.Empty); }
        }
        internal void ToggleMute()
        { SetValue(selectedValue == 0 ? Math.Max(1, lastAudibleValue) : 0, true); }

        internal bool Vertical { get; set; }
        internal bool CompactTrack { get; set; }

        private sealed class Geometry
        {
            internal RectangleF SpeakerHit, SpeakerIcon, ThumbBounds, ThumbHit;
            internal float StartX, EndX, CenterY, ThumbX, OuterDiameter, Scale;
        }
        private Geometry Measure(Rectangle bounds, int dpi)
        {
            float scale = Math.Max(1, dpi) / 96f;
            float outer = Math.Max(4, Math.Min((CompactTrack ? 9 : 20) * scale, bounds.Height - 4 * scale));
            float centerY = bounds.Top + bounds.Height / 2f;
            float start = bounds.Left + Padding.Left + (CompactTrack ? 34 : 40) * scale + outer / 2;
            float end = bounds.Right - Padding.Right - 8 * scale - outer / 2;
            if (end < start + scale) { start = bounds.Left + Math.Min(bounds.Width / 2f, 24 * scale); end = Math.Max(start + scale, bounds.Right - outer / 2 - 2 * scale); }
            float fraction = selectedValue / 100f;
            if (RightToLeft == RightToLeft.Yes) fraction = 1 - fraction;
            float thumbX = start + fraction * (end - start);
            RectangleF thumb = new RectangleF(thumbX - outer / 2, centerY - outer / 2, outer, outer);
            RectangleF hit = thumb; hit.Inflate(4 * scale, 4 * scale);
            return new Geometry { Scale = scale, StartX = start, EndX = end, CenterY = centerY, ThumbX = thumbX,
                OuterDiameter = outer, ThumbBounds = thumb, ThumbHit = hit,
                SpeakerHit = new RectangleF(bounds.Left + Padding.Left + 2 * scale, centerY - 16 * scale, 32 * scale, 32 * scale),
                SpeakerIcon = new RectangleF(bounds.Left + Padding.Left + 8 * scale, centerY - 10 * scale, 20 * scale, 20 * scale) };
        }
        private void SetFromPointer(float x)
        {
            Geometry layout = Measure(ClientRectangle, DeviceDpi);
            double fraction = (x - layout.StartX) / Math.Max(1, layout.EndX - layout.StartX);
            if (RightToLeft == RightToLeft.Yes) fraction = 1 - fraction;
            SetValue((long)Math.Round(fraction * 100, MidpointRounding.AwayFromZero), true);
        }

        private void DrawVerticalVolume(Graphics graphics, bool focusCue)
        {
            float scale = DeviceDpi / 96f;
            float x = Width / 2f, inset = 12 * scale, bottom = Height - inset;
            float thumb = bottom - selectedValue / 100f * Math.Max(1, bottom - inset);
            float radius = (dragging ? 4.5f : 5.5f) * scale;
            var state = graphics.Save();
            try
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var rail = new Pen(trackColor, Math.Max(1, 3 * scale)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                using (var filled = new Pen(activeColor, rail.Width) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                using (var brush = new SolidBrush(activeColor))
                {
                    graphics.DrawLine(rail, x, inset, x, bottom);
                    if (selectedValue > 0) graphics.DrawLine(filled, x, bottom, x, thumb);
                    graphics.FillEllipse(brush, x - radius, thumb - radius, radius * 2, radius * 2);
                }
                if (focusCue) ControlPaint.DrawFocusRectangle(graphics, Rectangle.Inflate(ClientRectangle, -1, -1), ForeColor, BackColor);
            }
            finally { graphics.Restore(state); }
        }

        private void SetFromVerticalPointer(float y)
        {
            float inset = 12 * DeviceDpi / 96f;
            double fraction = (Height - inset - y) / Math.Max(1, Height - 2 * inset);
            SetValue((long)Math.Round(fraction * 100, MidpointRounding.AwayFromZero), true);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Vertical) DrawVerticalVolume(e.Graphics, Focused && ShowFocusCues);
            else DrawVolume(e.Graphics, ClientRectangle, DeviceDpi, Focused && ShowFocusCues);
        }
        // The same vector renderer is used by actual painting and explicit-DPI QA.
        private void DrawVolume(Graphics graphics, Rectangle bounds, int dpi, bool focusCue)
        {
            Geometry layout = Measure(bounds, dpi);
            GraphicsState state = graphics.Save();
            try
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias; graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                float scale = layout.Scale, thickness = Math.Max(1, (CompactTrack ? 2 : 4) * scale);
                Color accent = Enabled ? activeColor : SystemColors.GrayText;
                Color remaining = Enabled ? trackColor : Color.FromArgb(100, trackColor);
                using (Pen track = new Pen(remaining, thickness))
                using (Pen fill = new Pen(accent, thickness))
                {
                    track.StartCap = track.EndCap = LineCap.Round; fill.StartCap = fill.EndCap = LineCap.Round;
                    graphics.DrawLine(track, layout.StartX, layout.CenterY, layout.EndX, layout.CenterY);
                    float from = RightToLeft == RightToLeft.Yes ? layout.EndX : layout.StartX;
                    if (selectedValue > 0) graphics.DrawLine(fill, from, layout.CenterY, layout.ThumbX, layout.CenterY);
                }
                if (CompactTrack)
                {
                    using (Brush brush = new SolidBrush(accent)) graphics.FillEllipse(brush, layout.ThumbBounds);
                }
                else
                {
                    RectangleF shadow = layout.ThumbBounds; shadow.Offset(0, Math.Max(0.5f, 0.7f * scale));
                    using (Brush brush = new SolidBrush(Color.FromArgb(32, Color.Black))) graphics.FillEllipse(brush, shadow);
                    using (Brush brush = new SolidBrush(Enabled ? thumbColor : Color.FromArgb(230, thumbColor))) graphics.FillEllipse(brush, layout.ThumbBounds);
                    using (Pen border = new Pen(Color.FromArgb(85, 115, 115, 115), Math.Max(0.5f, scale * 0.6f))) graphics.DrawEllipse(border, layout.ThumbBounds);
                    float centerDiameter = Math.Min(layout.OuterDiameter - 2 * scale, (dragging ? 10 : hoverThumb ? 14 : 12) * scale);
                    centerDiameter = Math.Max(1, centerDiameter);
                    using (Brush brush = new SolidBrush(accent)) graphics.FillEllipse(brush, layout.ThumbX - centerDiameter / 2, layout.CenterY - centerDiameter / 2, centerDiameter, centerDiameter);
                }
                DrawSpeaker(graphics, layout.SpeakerIcon, Enabled ? ForeColor : SystemColors.GrayText, selectedValue, speakerPressed || hoverSpeaker);
                if (focusCue)
                {
                    Rectangle focus = Rectangle.Ceiling(new RectangleF(layout.StartX - layout.OuterDiameter / 2 - 3 * scale,
                        layout.CenterY - layout.OuterDiameter / 2 - 3 * scale,
                        layout.EndX - layout.StartX + layout.OuterDiameter + 6 * scale, layout.OuterDiameter + 6 * scale));
                    focus.Intersect(bounds); ControlPaint.DrawFocusRectangle(graphics, focus, ForeColor, BackColor.A == 255 ? BackColor : SystemColors.Control);
                }
            }
            finally { graphics.Restore(state); }
        }
        internal static void DrawSpeaker(Graphics graphics, RectangleF icon, Color color, int volume, bool highlight)
        {
            GraphicsState state = graphics.Save();
            try
            {
                graphics.TranslateTransform(icon.X, icon.Y); graphics.ScaleTransform(icon.Width / 20, icon.Height / 20);
                if (highlight) using (Brush hover = new SolidBrush(Color.FromArgb(24, color))) graphics.FillEllipse(hover, -4, -4, 28, 28);
                using (GraphicsPath body = new GraphicsPath())
                using (Brush fill = new SolidBrush(color))
                using (Pen line = new Pen(color, 1.5f))
                {
                    line.StartCap = line.EndCap = LineCap.Round;
                    body.AddPolygon(new[] { new PointF(1.5f, 7), new PointF(5.5f, 7), new PointF(11, 2.5f), new PointF(11, 17.5f), new PointF(5.5f, 13), new PointF(1.5f, 13) });
                    graphics.FillPath(fill, body);
                    if (volume == 0) { graphics.DrawLine(line, 14, 7, 19, 12); graphics.DrawLine(line, 19, 7, 14, 12); }
                    else
                    {
                        graphics.DrawArc(line, 9.5f, 5, 7, 10, -60, 120);
                        if (volume > 50) graphics.DrawArc(line, 9, 1.5f, 14, 17, -55, 110);
                    }
                }
            }
            finally { graphics.Restore(state); }
        }

        protected override bool IsInputKey(Keys keyData)
        {
            Keys key = keyData & Keys.KeyCode;
            return key == Keys.Left || key == Keys.Right || key == Keys.Up || key == Keys.Down || key == Keys.Home || key == Keys.End || key == Keys.PageUp || key == Keys.PageDown || base.IsInputKey(keyData);
        }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e); if (!Enabled) return;
            long value = selectedValue;
            switch (e.KeyCode)
            {
                case Keys.Left: case Keys.Down: value -= smallChange; break;
                case Keys.Right: case Keys.Up: value += smallChange; break;
                case Keys.PageDown: value -= largeChange; break;
                case Keys.PageUp: value += largeChange; break;
                case Keys.Home: value = 0; break;
                case Keys.End: value = 100; break;
                case Keys.Space: ToggleMute(); e.Handled = e.SuppressKeyPress = true; return;
                default: return;
            }
            SetValue(value, true); e.Handled = e.SuppressKeyPress = true;
        }
        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e); if (!Enabled || e.Button != MouseButtons.Left) return;
            if (Vertical) { Focus(); dragging = Capture = true; SetFromVerticalPointer(e.Y); Invalidate(); return; }
            Focus(); Geometry layout = Measure(ClientRectangle, DeviceDpi);
            speakerPressed = layout.SpeakerHit.Contains(e.Location); dragging = !speakerPressed;
            dragOffset = dragging && layout.ThumbHit.Contains(e.Location) ? e.X - layout.ThumbX : 0;
            Capture = true; if (dragging) SetFromPointer(e.X - dragOffset); Invalidate();
        }
        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (Vertical) { if (Enabled && dragging && Capture) SetFromVerticalPointer(e.Y); return; }
            Geometry layout = Measure(ClientRectangle, DeviceDpi);
            bool thumb = layout.ThumbHit.Contains(e.Location), speaker = layout.SpeakerHit.Contains(e.Location);
            if (thumb != hoverThumb || speaker != hoverSpeaker) { hoverThumb = thumb; hoverSpeaker = speaker; Invalidate(); }
            if (Enabled && dragging && Capture) SetFromPointer(e.X - dragOffset);
        }
        protected override void OnMouseUp(MouseEventArgs e)
        {
            base.OnMouseUp(e); if (e.Button != MouseButtons.Left) return;
            if (Vertical)
            {
                if (Enabled && dragging && Capture) SetFromVerticalPointer(e.Y);
                dragging = Capture = false;
                Invalidate();
                return;
            }
            bool toggle = speakerPressed && Measure(ClientRectangle, DeviceDpi).SpeakerHit.Contains(e.Location);
            if (Enabled && dragging && Capture) SetFromPointer(e.X - dragOffset);
            dragging = speakerPressed = false; Capture = false;
            if (Enabled && toggle) ToggleMute(); Invalidate();
        }
        protected override void OnMouseCaptureChanged(EventArgs e)
        { base.OnMouseCaptureChanged(e); if (!Capture) { dragging = speakerPressed = false; Invalidate(); } }
        protected override void OnMouseLeave(EventArgs e)
        { base.OnMouseLeave(e); hoverThumb = hoverSpeaker = false; Invalidate(); }
        protected override void OnMouseWheel(MouseEventArgs e)
        {
            base.OnMouseWheel(e); if (!Enabled) return;
            long delta = wheelRemainder + (long)e.Delta; long steps = delta / 120; wheelRemainder = (int)(delta % 120);
            if (steps != 0) SetValue(selectedValue + steps * smallChange, true);
            HandledMouseEventArgs handled = e as HandledMouseEventArgs; if (handled != null) handled.Handled = true;
        }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e)
        { base.OnEnabledChanged(e); if (!Enabled) { dragging = speakerPressed = false; Capture = false; wheelRemainder = 0; } Invalidate(); }
        protected override void OnFontChanged(EventArgs e) { base.OnFontChanged(e); Invalidate(); }
        protected override void OnForeColorChanged(EventArgs e) { base.OnForeColorChanged(e); Invalidate(); }
        protected override void OnDpiChangedAfterParent(EventArgs e) { base.OnDpiChangedAfterParent(e); Invalidate(); }
        public override Size GetPreferredSize(Size proposedSize)
        { return new Size(proposedSize.Width > 0 ? proposedSize.Width : (int)Math.Round(240 * DeviceDpi / 96f), Math.Max(Font.Height + 10, (int)Math.Ceiling(24 * DeviceDpi / 96f))); }

        protected override AccessibleObject CreateAccessibilityInstance() { return new SliderAccessibleObject(this); }
        private sealed class SliderAccessibleObject : Control.ControlAccessibleObject
        {
            private readonly Win11VolumeSlider owner;
            private readonly SpeakerAccessibleObject speaker;
            internal SliderAccessibleObject(Win11VolumeSlider owner) : base(owner) { this.owner = owner; speaker = new SpeakerAccessibleObject(owner, this); }
            public override AccessibleRole Role { get { return AccessibleRole.Slider; } }
            public override string Name { get { return String.IsNullOrEmpty(owner.AccessibleName) ? "Volume" : owner.AccessibleName; } set { owner.AccessibleName = value; } }
            public override string Value
            {
                get { return owner.Value.ToString(CultureInfo.InvariantCulture); }
                set { int number; if (!Int32.TryParse((value ?? "").Trim().TrimEnd('%').Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out number)) throw new ArgumentException("Enter a volume from 0 to 100.", "value"); owner.SetValue(number, true); }
            }
            public override AccessibleStates State { get { return base.State | AccessibleStates.Focusable; } }
            public override int GetChildCount() { return owner.Vertical ? 0 : 1; }
            public override AccessibleObject GetChild(int index) { return index == 0 && !owner.Vertical ? speaker : null; }
        }
        private sealed class SpeakerAccessibleObject : AccessibleObject
        {
            private readonly Win11VolumeSlider owner; private readonly AccessibleObject parent;
            internal SpeakerAccessibleObject(Win11VolumeSlider owner, AccessibleObject parent) { this.owner = owner; this.parent = parent; }
            public override AccessibleRole Role { get { return AccessibleRole.PushButton; } }
            public override string Name { get { return owner.Value == 0 ? owner.UnmuteAccessibleName : owner.MuteAccessibleName; } }
            public override string DefaultAction { get { return Name; } }
            public override AccessibleObject Parent { get { return parent; } }
            public override Rectangle Bounds { get { return owner.RectangleToScreen(Rectangle.Ceiling(owner.Measure(owner.ClientRectangle, owner.DeviceDpi).SpeakerHit)); } }
            public override AccessibleStates State { get { return owner.Enabled ? AccessibleStates.Focusable : AccessibleStates.Unavailable; } }
            public override void DoDefaultAction() { if (owner.Enabled) { owner.Focus(); owner.ToggleMute(); } }
        }
    }
}
