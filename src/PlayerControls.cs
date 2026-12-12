// YRT-GPT. Original vector playback and navigation controls.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Windows.Forms;

namespace YrtMusic
{
    internal enum PlayerGlyph
    {
        Play, Pause, Previous, Next, Order, Shuffle, RepeatOne, RepeatList,
        Search, Heart, Recent, Folder, Recycle, Settings, Collapse, Expand, Queue, Playlist, Lyrics, Add, More,
        Volume, VolumeMuted, Back, Forward, Home, HeartFilled
    }

    internal sealed class PlayerIconButton : Button
    {
        private const int CaptionInset = 7, CaptionIconSide = 18, CaptionGap = 5, CaptionTrailing = 4;
        internal const int CaptionChromeWidth = CaptionInset + CaptionIconSide + CaptionGap + CaptionTrailing;
        private bool hover, pressed;
        private PlayerGlyph glyph;
        private ThemePalette palette;
        private bool caption, highlighted;

        internal PlayerIconButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            UseMnemonic = false;
            AccessibleRole = AccessibleRole.PushButton;
            Cursor = Cursors.Hand;
        }

        internal PlayerGlyph Glyph
        {
            get { return glyph; }
            set { if (glyph != value) { glyph = value; Invalidate(); } }
        }

        internal bool ShowCaption
        {
            get { return caption; }
            set { if (caption != value) { caption = value; Invalidate(); } }
        }

        internal bool Highlighted
        {
            get { return highlighted; }
            set { if (highlighted != value) { highlighted = value; Invalidate(); } }
        }

        internal bool Primary { get; set; }
        internal Color PrimaryAccent { get; set; }

        internal void UsePalette(ThemePalette value)
        {
            palette = value;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hover = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hover = false; pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = e.Button == MouseButtons.Left; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) pressed = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Color background = Parent == null ? BackColor : Parent.BackColor;
            e.Graphics.Clear(background);
            if (palette == null) { base.OnPaint(e); return; }
            if (Width < 2 || Height < 2) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = e.Graphics.DpiX / 96f;
            RectangleF shape = new RectangleF(1, 1, Width - 2, Height - 2);
            Color ink = Enabled ? palette.Text : palette.Muted;
            if ((Glyph == PlayerGlyph.Back || Glyph == PlayerGlyph.Forward) && !SystemInformation.HighContrast)
                ink = Enabled ? palette.Muted : Blend(palette.Muted, background, 0.57f);
            if (Glyph == PlayerGlyph.HeartFilled && Enabled && !SystemInformation.HighContrast) ink = palette.Error;
            Color fill = Color.Empty;
            if (Primary)
            {
                fill = Enabled ? (PrimaryAccent.IsEmpty ? palette.Accent : PrimaryAccent) : palette.Selection;
                ink = !Enabled ? palette.Muted : PrimaryAccent.IsEmpty ? palette.AccentText :
                    ThemePalette.ContrastRatio(fill, Color.Black) >= ThemePalette.ContrastRatio(fill, Color.White) ? Color.Black : Color.White;
                if (Enabled && (hover || pressed))
                    fill = Blend(fill, ink, pressed ? 0.18f : 0.09f);
            }
            else if (Enabled && (Highlighted || pressed)) fill = palette.Selection;
            else if (Enabled && hover) fill = palette.Alternate;
            if (!fill.IsEmpty)
                using (GraphicsPath outline = PlayerArt.Rounded(shape, Primary ? shape.Height / 2 : 7 * scale))
                using (SolidBrush brush = new SolidBrush(fill)) e.Graphics.FillPath(brush, outline);

            float side = Math.Min(Math.Min(Width, Height) - 4 * scale, (ShowCaption ? CaptionIconSide : Primary ? 24 : 21) * scale);
            if (side > 1)
            {
                float iconLeft = ShowCaption ? CaptionInset * scale : (Width - side) / 2;
                PlayerArt.Draw(e.Graphics, Glyph, new RectangleF(iconLeft, (Height - side) / 2, side, side), ink);
                if (ShowCaption)
                {
                    int textLeft = (int)Math.Ceiling(iconLeft + side + CaptionGap * scale);
                    Rectangle textBounds = new Rectangle(textLeft, 0, Math.Max(0, Width - textLeft - (int)(CaptionTrailing * scale)), Height);
                    TextRenderer.DrawText(e.Graphics, Text, Font, textBounds, ink,
                        TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix |
                        TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter);
                }
            }
            if (Focused && ShowFocusCues && Width > 8 && Height > 8)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -4, -4), ink, fill.IsEmpty ? background : fill);
        }

        private static Color Blend(Color a, Color b, float amount)
        {
            return Color.FromArgb((int)(a.R + (b.R - a.R) * amount),
                (int)(a.G + (b.G - a.G) * amount), (int)(a.B + (b.B - a.B) * amount));
        }
    }

    internal static class PlayerArt
    {
        internal static Bitmap MenuIcon(PlayerGlyph glyph, int side, Color ink)
        {
            Bitmap bitmap = new Bitmap(side, side);
            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                Draw(graphics, glyph, new RectangleF(1, 1, side - 2, side - 2), ink);
            }
            return bitmap;
        }

        internal static GraphicsPath Rounded(RectangleF bounds, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float diameter = Math.Min(Math.Min(bounds.Width, bounds.Height), radius * 2);
            if (diameter <= 0) { path.AddRectangle(bounds); return path; }
            path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
            path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
            path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
            path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
            path.CloseFigure();
            return path;
        }

        internal static void Draw(Graphics graphics, PlayerGlyph glyph, RectangleF bounds, Color ink)
        {
            GraphicsState state = graphics.Save();
            try
            {
                graphics.TranslateTransform(bounds.Left, bounds.Top);
                graphics.ScaleTransform(bounds.Width / 24f, bounds.Height / 24f);
                using (SolidBrush brush = new SolidBrush(ink))
                using (Pen pen = new Pen(ink, 1.8f))
                {
                    pen.StartCap = pen.EndCap = LineCap.Round;
                    pen.LineJoin = LineJoin.Round;
                    switch (glyph)
                    {
                        case PlayerGlyph.Play:
                            graphics.FillPolygon(brush, new[] { new PointF(6, 3), new PointF(21, 12), new PointF(6, 21) });
                            break;
                        case PlayerGlyph.Back:
                            Chevron(graphics, pen, 15, 4, 7, 12, 15, 20);
                            break;
                        case PlayerGlyph.Forward:
                            Chevron(graphics, pen, 9, 4, 17, 12, 9, 20);
                            break;
                        case PlayerGlyph.Add:
                            graphics.DrawLine(pen, 7, 12, 17, 12);
                            graphics.DrawLine(pen, 12, 7, 12, 17);
                            break;
                        case PlayerGlyph.More:
                            for (int x = 4; x <= 16; x += 6) graphics.FillEllipse(brush, x, 10, 4, 4);
                            break;
                        case PlayerGlyph.Volume:
                        case PlayerGlyph.VolumeMuted:
                            Win11VolumeSlider.DrawSpeaker(graphics, new RectangleF(2, 2, 20, 20), ink,
                                glyph == PlayerGlyph.VolumeMuted ? 0 : 75, false);
                            break;
                        case PlayerGlyph.Pause:
                            graphics.FillRectangle(brush, 6, 4, 4, 16);
                            graphics.FillRectangle(brush, 14, 4, 4, 16);
                            break;
                        case PlayerGlyph.Previous:
                        case PlayerGlyph.Next:
                            if (glyph == PlayerGlyph.Previous) { graphics.TranslateTransform(24, 0); graphics.ScaleTransform(-1, 1); }
                            graphics.FillPolygon(brush, new[] { new PointF(3, 5), new PointF(16, 12), new PointF(3, 19) });
                            graphics.FillRectangle(brush, 17, 5, 3, 14);
                            break;
                        case PlayerGlyph.Shuffle:
                            graphics.DrawBezier(pen, 3, 6, 10, 6, 12, 18, 20, 18);
                            graphics.DrawBezier(pen, 3, 18, 10, 18, 12, 6, 20, 6);
                            Chevron(graphics, pen, 17, 3, 21, 6, 17, 9);
                            Chevron(graphics, pen, 17, 15, 21, 18, 17, 21);
                            break;
                        case PlayerGlyph.Order:
                            graphics.DrawLine(pen, 3, 6, 17, 6);
                            graphics.DrawLine(pen, 3, 12, 13, 12);
                            graphics.DrawLine(pen, 3, 18, 13, 18);
                            graphics.FillPolygon(brush, new[] { new PointF(16, 12), new PointF(22, 16), new PointF(16, 20) });
                            break;
                        case PlayerGlyph.RepeatOne:
                        case PlayerGlyph.RepeatList:
                            DrawRepeat(graphics, pen, glyph == PlayerGlyph.RepeatOne);
                            break;
                        case PlayerGlyph.Search:
                            graphics.DrawEllipse(pen, 4, 4, 11, 11);
                            graphics.DrawLine(pen, 13.5f, 13.5f, 20, 20);
                            break;
                        case PlayerGlyph.Home:
                            graphics.DrawLines(pen, new[] { new PointF(3, 10), new PointF(12, 3), new PointF(21, 10) });
                            graphics.DrawLines(pen, new[] { new PointF(5, 9), new PointF(5, 20), new PointF(10, 20),
                                new PointF(10, 15), new PointF(14, 15), new PointF(14, 20), new PointF(19, 20), new PointF(19, 9) });
                            break;
                        case PlayerGlyph.Heart:
                        case PlayerGlyph.HeartFilled:
                            using (GraphicsPath heart = LibraryArtwork.Heart(new RectangleF(2, 3, 20, 18)))
                            {
                                if (glyph == PlayerGlyph.HeartFilled) graphics.FillPath(brush, heart);
                                else graphics.DrawPath(pen, heart);
                            }
                            break;
                        case PlayerGlyph.Recent:
                            graphics.DrawEllipse(pen, 3, 3, 18, 18);
                            graphics.DrawLines(pen, new[] { new PointF(12, 7), new PointF(12, 12), new PointF(16, 14) });
                            break;
                        case PlayerGlyph.Folder:
                            graphics.DrawPolygon(pen, new[] { new PointF(3, 6), new PointF(9, 6), new PointF(11, 9),
                                new PointF(21, 9), new PointF(21, 19), new PointF(3, 19) });
                            break;
                        case PlayerGlyph.Recycle:
                            graphics.DrawLine(pen, 4, 7, 20, 7);
                            graphics.DrawLines(pen, new[] { new PointF(6, 9), new PointF(7, 20), new PointF(17, 20), new PointF(18, 9) });
                            graphics.DrawLine(pen, 9, 4, 15, 4);
                            graphics.DrawLine(pen, 10, 11, 10, 17);
                            graphics.DrawLine(pen, 14, 11, 14, 17);
                            break;
                        case PlayerGlyph.Settings:
                            graphics.DrawPolygon(pen, new[] { new PointF(12, 2.5f), new PointF(20.5f, 7),
                                new PointF(20.5f, 17), new PointF(12, 21.5f), new PointF(3.5f, 17), new PointF(3.5f, 7) });
                            graphics.DrawEllipse(pen, 8.5f, 8.5f, 7, 7);
                            break;
                        case PlayerGlyph.Collapse:
                        case PlayerGlyph.Expand:
                            graphics.DrawEllipse(pen, 3, 3, 18, 18);
                            if (glyph == PlayerGlyph.Collapse) Chevron(graphics, pen, 14, 8, 10, 12, 14, 16);
                            else Chevron(graphics, pen, 10, 8, 14, 12, 10, 16);
                            break;
                        case PlayerGlyph.Lyrics:
                            using (GraphicsPath caption = Rounded(new RectangleF(2.5f, 3.5f, 19, 17), 3))
                                graphics.DrawPath(pen, caption);
                            graphics.DrawLine(pen, 6.5f, 9, 17.5f, 9);
                            graphics.DrawLine(pen, 6.5f, 13, 17.5f, 13);
                            graphics.DrawLine(pen, 6.5f, 17, 13, 17);
                            break;
                        case PlayerGlyph.Queue:
                        case PlayerGlyph.Playlist:
                            graphics.DrawLine(pen, 3, 5, 19, 5);
                            graphics.DrawLine(pen, 3, 10, 16, 10);
                            graphics.DrawLine(pen, 3, 15, 11, 15);
                            if (glyph == PlayerGlyph.Queue)
                                graphics.FillPolygon(brush, new[] { new PointF(15, 13), new PointF(22, 17), new PointF(15, 21) });
                            else
                            {
                                graphics.DrawLines(pen, new[] { new PointF(18, 18), new PointF(18, 11), new PointF(22, 10) });
                                graphics.FillEllipse(brush, 13, 17, 6, 4);
                            }
                            break;
                    }
                }
            }
            finally { graphics.Restore(state); }
        }

        private static void DrawRepeat(Graphics graphics, Pen pen, bool one)
        {
            using (GraphicsPath top = new GraphicsPath())
            using (GraphicsPath bottom = new GraphicsPath())
            {
                top.StartFigure();
                top.AddLine(4, 12, 4, 9);
                top.AddBezier(4, 9, 4, 6, 6, 5, 9, 5);
                top.AddLine(9, 5, 18, 5);
                bottom.StartFigure();
                bottom.AddLine(20, 12, 20, 15);
                bottom.AddBezier(20, 15, 20, 18, 18, 19, 15, 19);
                bottom.AddLine(15, 19, 6, 19);
                graphics.DrawPath(pen, top);
                graphics.DrawPath(pen, bottom);
            }
            Chevron(graphics, pen, 16, 2, 19, 5, 16, 8);
            Chevron(graphics, pen, 8, 16, 5, 19, 8, 22);
            if (one) graphics.DrawLines(pen, new[] { new PointF(10, 11), new PointF(12, 9.5f), new PointF(12, 15) });
        }

        private static void Chevron(Graphics graphics, Pen pen, float x1, float y1, float x2, float y2, float x3, float y3)
        {
            graphics.DrawLines(pen, new[] { new PointF(x1, y1), new PointF(x2, y2), new PointF(x3, y3) });
        }
    }

    internal sealed class PlayerSeekBar : Control
    {
        private int minimum, maximum = 10000, value;
        private bool dragging, pointerOver;
        private ThemePalette palette;
        private Color inactiveTrackColor, activeTrackColor;

        internal PlayerSeekBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw |
                ControlStyles.Selectable, true);
            TabStop = true;
            AccessibleRole = AccessibleRole.Slider;
            Cursor = Cursors.Hand;
            SmallChange = 1;
            LargeChange = 10;
        }

        public int Minimum { get { return minimum; } set { minimum = value; if (maximum < value) maximum = value; Value = this.value; } }
        public int Maximum { get { return maximum; } set { maximum = value; if (minimum > value) minimum = value; Value = this.value; } }
        public int SmallChange { get; set; }
        public int LargeChange { get; set; }
        public int Value { get { return value; } set { SetValue(value, false); } }
        public event EventHandler Scroll;

        internal void UsePalette(ThemePalette value)
        {
            palette = value;
            Invalidate();
        }

        internal void SetTrackColors(Color inactive, Color active)
        {
            inactiveTrackColor = inactive;
            activeTrackColor = active;
            Invalidate();
        }

        private void SetValue(int next, bool user)
        {
            int bounded = Math.Max(minimum, Math.Min(maximum, next));
            if (value == bounded) return;
            value = bounded;
            Invalidate();
            AccessibilityNotifyClients(AccessibleEvents.ValueChange, -1);
            if (user)
            {
                EventHandler moved = Scroll;
                if (moved != null) moved(this, EventArgs.Empty);
            }
        }

        private float Inset { get { return Math.Min(7f * DeviceDpi / 96f, Width / 3f); } }
        private float Fraction { get { return (value - minimum) / (float)Math.Max(1, maximum - minimum); } }
        private void SetFromPointer(int x)
        {
            float fraction = (x - Inset) / Math.Max(1, Width - 2 * Inset);
            SetValue(minimum + (int)Math.Round(Math.Max(0, Math.Min(1, fraction)) * (maximum - minimum)), true);
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            if (Enabled && e.Button == MouseButtons.Left) { Focus(); dragging = true; Capture = true; }
            base.OnMouseDown(e);
            if (dragging) SetFromPointer(e.X);
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (dragging) SetFromPointer(e.X);
        }

        protected override void OnMouseEnter(EventArgs e)
        {
            base.OnMouseEnter(e);
            pointerOver = true;
            Invalidate();
        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            pointerOver = false;
            Invalidate();
        }

        protected override void OnMouseUp(MouseEventArgs e)
        {
            if (dragging && e.Button == MouseButtons.Left)
            {
                SetFromPointer(e.X);
                dragging = false;
                base.OnMouseUp(e);
                Capture = false;
                return;
            }
            base.OnMouseUp(e);
        }

        protected override void OnMouseCaptureChanged(EventArgs e)
        {
            if (!Capture) dragging = false;
            base.OnMouseCaptureChanged(e);
        }

        protected override bool IsInputKey(Keys keyData)
        {
            switch (keyData & Keys.KeyCode)
            {
                case Keys.Left: case Keys.Right: case Keys.Up: case Keys.Down:
                case Keys.PageUp: case Keys.PageDown: case Keys.Home: case Keys.End: return true;
                default: return base.IsInputKey(keyData);
            }
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (e.Handled || !Enabled) return;
            int target;
            switch (e.KeyCode)
            {
                case Keys.Left: case Keys.Down: target = value - SmallChange; break;
                case Keys.Right: case Keys.Up: target = value + SmallChange; break;
                case Keys.PageDown: target = value - LargeChange; break;
                case Keys.PageUp: target = value + LargeChange; break;
                case Keys.Home: target = minimum; break;
                case Keys.End: target = maximum; break;
                default: return;
            }
            SetValue(target, true);
            e.Handled = true;
        }

        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (Width < 3 || Height < 3) return;
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = e.Graphics.DpiX / 96f;
            float start = Inset, end = Width - Inset, y = Height / 2f;
            float at = start + (end - start) * Fraction;
            Color trackColor = !inactiveTrackColor.IsEmpty ? inactiveTrackColor : palette == null ? SystemColors.ControlDark : palette.Border;
            Color activeColor = !activeTrackColor.IsEmpty ? activeTrackColor : palette == null ? SystemColors.Highlight : palette.Accent;
            bool emphasized = Enabled && (pointerOver || dragging);
            float thickness = (emphasized ? 3 : 2.4f) * scale;
            float knobRadius = (emphasized ? 4.5f : 2.6f) * scale;
            using (Pen track = new Pen(trackColor, thickness))
            using (Pen progress = new Pen(Enabled ? activeColor : trackColor, thickness))
            using (SolidBrush knob = new SolidBrush(Enabled ? activeColor : trackColor))
            {
                track.StartCap = track.EndCap = LineCap.Round;
                progress.StartCap = progress.EndCap = LineCap.Round;
                e.Graphics.DrawLine(track, start, y, end, y);
                if (at > start) e.Graphics.DrawLine(progress, start, y, at, y);
                if (Enabled) e.Graphics.FillEllipse(knob, at - knobRadius, y - knobRadius, knobRadius * 2, knobRadius * 2);
            }
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(ClientRectangle, -1, -2));
        }

        protected override AccessibleObject CreateAccessibilityInstance()
        {
            return new SeekAccessibleObject(this);
        }

        private sealed class SeekAccessibleObject : ControlAccessibleObject
        {
            private readonly PlayerSeekBar bar;
            internal SeekAccessibleObject(PlayerSeekBar bar) : base(bar) { this.bar = bar; }
            public override string Value
            {
                get { return (bar.Fraction * 100).ToString("0", CultureInfo.CurrentCulture) + "%"; }
                set
                {
                    double percentage;
                    if (bar.Enabled && Double.TryParse((value ?? "").Trim().TrimEnd('%'), out percentage) &&
                        !Double.IsNaN(percentage) && !Double.IsInfinity(percentage))
                        bar.SetValue(bar.Minimum + (int)Math.Round((bar.Maximum - bar.Minimum) * Math.Max(0, Math.Min(100, percentage)) / 100), true);
                }
            }
        }
    }
}
