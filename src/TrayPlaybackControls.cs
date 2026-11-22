using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace YrtMusic
{
    internal sealed class TrayDropDown : ContextMenuStrip
    {
        private readonly TrayPlaybackControls controls;

        internal TrayDropDown(TrayPlaybackControls playbackControls)
        {
            controls = playbackControls;
            TabStop = true;
            ShowImageMargin = false;
            ShowCheckMargin = false;
        }

        public override Size GetPreferredSize(Size proposedSize)
        {
            Size size = base.GetPreferredSize(proposedSize);
            // The menu items draw their own icons, so the standard text/image column is unnecessary.
            if (controls != null) size.Width = controls.Width + Padding.Horizontal;
            return size;
        }

        protected override bool ProcessDialogKey(Keys keyData)
        {
            if ((keyData & Keys.KeyCode) != Keys.Tab ||
                (keyData & (Keys.Alt | Keys.Control)) != Keys.None)
                return base.ProcessDialogKey(keyData);

            bool backward = (keyData & Keys.Shift) != Keys.None;
            if (controls.ContainsFocus)
            {
                if (controls.FocusAdjacent(backward, false)) return true;
                return FocusCommand(backward);
            }
            if (FocusAdjacentCommand(backward)) return true;
            return controls.FocusAdjacent(backward, true) || FocusCommand(backward);
        }

        private bool FocusAdjacentCommand(bool backward)
        {
            bool selected = false;
            for (int i = backward ? Items.Count - 1 : 0; i >= 0 && i < Items.Count; i += backward ? -1 : 1)
            {
                var item = Items[i] as ToolStripMenuItem;
                if (item == null || !item.Available || !item.Enabled) continue;
                if (selected) { item.Select(); return true; }
                selected = item.Selected;
            }
            return false;
        }

        private bool FocusCommand(bool backward)
        {
            for (int i = backward ? Items.Count - 1 : 0; i >= 0 && i < Items.Count; i += backward ? -1 : 1)
            {
                var item = Items[i] as ToolStripMenuItem;
                if (item == null || !item.Available || !item.Enabled) continue;
                Focus();
                item.Select();
                return true;
            }
            return false;
        }
    }

    internal sealed class TrayMenuCommand : ToolStripMenuItem
    {
        private int iconLeft, textLeft, textRight;
        private Color selection, selectedText;

        internal TrayMenuCommand(string name)
        {
            Name = name;
            AutoSize = false;
            Margin = Padding.Empty;
        }

        internal void ApplyAppearance(int dpi, int width, ThemePalette palette, bool isExit)
        {
            Func<int, int> px = unit => (int)Math.Round(unit * dpi / 96d);
            iconLeft = px(15);
            textLeft = px(40);
            textRight = px(14);
            Size = new Size(width, Math.Max(px(24), Font.Height + px(7)));
            bool highContrast = SystemInformation.HighContrast;
            ForeColor = highContrast ? SystemColors.MenuText : isExit ? palette.Error : palette.Muted;
            selection = highContrast ? SystemColors.Highlight : palette.Selection;
            selectedText = highContrast ? SystemColors.HighlightText : palette.SelectionText;
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var bounds = new Rectangle(Point.Empty, Size);
            bool highlighted = Enabled && (Selected || Pressed);
            if (highlighted)
            {
                using (var brush = new SolidBrush(selection)) e.Graphics.FillRectangle(brush, bounds);
            }
            if (Image != null)
                e.Graphics.DrawImageUnscaled(Image, iconLeft, (bounds.Height - Image.Height) / 2);
            bounds = Rectangle.FromLTRB(textLeft, 0, Math.Max(textLeft, bounds.Width - textRight), bounds.Height);
            TextRenderer.DrawText(e.Graphics, Text, Font, bounds, highlighted ? selectedText : ForeColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }
    }

    internal sealed class TrayMenuRenderer : ToolStripRenderer
    {
        private readonly Color border;
        private readonly int inset;

        internal TrayMenuRenderer(Color line, int horizontalInset) { border = line; inset = horizontalInset; }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using (var fill = new SolidBrush(e.ToolStrip.BackColor)) e.Graphics.FillRectangle(fill, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            Rectangle bounds = e.ToolStrip.ClientRectangle;
            using (var pen = new Pen(border)) e.Graphics.DrawRectangle(pen, 0, 0, bounds.Width - 1, bounds.Height - 1);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            Rectangle bounds = new Rectangle(Point.Empty, e.Item.Size);
            using (var pen = new Pen(border))
                e.Graphics.DrawLine(pen, inset, bounds.Height / 2, bounds.Width - inset, bounds.Height / 2);
        }
    }

    internal sealed class TrayPlaybackControls : Panel
    {
        internal readonly TrayActionButton Previous = new TrayActionButton("TrayPrevious", PlayerGlyph.Previous, true);
        internal readonly TrayActionButton PlayPause = new TrayActionButton("TrayPlayPause", PlayerGlyph.Play, true, true);
        internal readonly TrayActionButton Next = new TrayActionButton("TrayNext", PlayerGlyph.Next, true);
        internal readonly TrayActionButton Favorite = new TrayActionButton("TrayFavorite", PlayerGlyph.Heart, false);
        internal readonly TrayActionButton Mode = new TrayActionButton("TrayMode", PlayerGlyph.Order, false);
        internal readonly Win11VolumeSlider Volume = new Win11VolumeSlider { Name = "TrayVolume", CompactTrack = true };
        private readonly Label track = new Label
        {
            Name = "TrayTrack", AutoEllipsis = true, TextAlign = ContentAlignment.MiddleCenter, UseMnemonic = false,
            AccessibleRole = AccessibleRole.StaticText
        };
        private readonly ToolTip tips = new ToolTip();
        private readonly Control[] actions;
        private Color divider = SystemColors.ControlDark;
        private int dividerY, dividerInset;

        internal TrayPlaybackControls()
        {
            Name = "TrayNowPlaying";
            SetStyle(ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            actions = new Control[] { Previous, PlayPause, Next, Favorite, Mode, Volume };
            for (int i = 0; i < actions.Length; i++) actions[i].TabIndex = i;
            Controls.AddRange(actions);
            Controls.Add(track);
            Size = new Size(211, 112);
        }

        internal bool FocusAdjacent(bool backward, bool fromEdge)
        {
            int direction = backward ? -1 : 1;
            int focused = Array.FindIndex(actions, control => control.Focused);
            if (fromEdge || focused < 0) focused = backward ? actions.Length : -1;
            for (int i = focused + direction; i >= 0 && i < actions.Length; i += direction)
                if (actions[i].CanFocus && actions[i].Focus()) return true;
            return false;
        }

        internal void ConfigureText(string previous, string next, string mute, string unmute)
        {
            NameControl(Previous, previous);
            NameControl(Next, next);
            Volume.MuteAccessibleName = mute;
            Volume.UnmuteAccessibleName = unmute;
        }

        internal void SetVolume(int value, string name)
        {
            Volume.Value = value;
            NameControl(Volume, name);
        }

        private void NameControl(Control control, string description)
        {
            if (control.AccessibleName == description) return;
            control.AccessibleName = description;
            tips.SetToolTip(control, description);
        }

        internal void SetPlayback(string title, bool pause, string playName, bool canPlay, bool hasPrevious,
            bool hasNext, bool canFavorite, bool favorite, string favoriteName, PlayerGlyph currentMode, string modeName)
        {
            if (track.Text != title)
            {
                track.Text = title;
                NameControl(track, title);
            }
            PlayPause.SetGlyph(pause ? PlayerGlyph.Pause : PlayerGlyph.Play);
            PlayPause.Enabled = canPlay;
            Previous.Enabled = hasPrevious;
            Next.Enabled = hasNext;
            Favorite.Enabled = canFavorite;
            Favorite.SetActive(favorite);
            Mode.SetGlyph(currentMode);
            NameControl(PlayPause, playName);
            NameControl(Favorite, favoriteName);
            NameControl(Mode, modeName);
        }

        internal void ApplyAppearance(ThemePalette palette, int dpi)
        {
            bool highContrast = SystemInformation.HighContrast;
            SuspendLayout();
            try
            {
                BackColor = highContrast ? SystemColors.Menu : palette.Surface;
                ForeColor = highContrast ? SystemColors.MenuText : palette.Text;
                track.BackColor = BackColor;
                track.ForeColor = ForeColor;
                divider = highContrast ? SystemColors.MenuText : palette.Border;
                Previous.UsePalette(palette);
                PlayPause.UsePalette(palette);
                Next.UsePalette(palette);
                Favorite.UsePalette(palette);
                Mode.UsePalette(palette);
                Volume.BackColor = BackColor;
                Volume.ForeColor = highContrast ? ForeColor : palette.Muted;
                Volume.ActiveColor = highContrast ? SystemColors.Highlight : palette.Muted;
                Volume.TrackColor = highContrast ? SystemColors.GrayText : palette.Border;
                Volume.ThumbColor = highContrast ? SystemColors.HighlightText : palette.Surface;

                float scale = dpi / 96f;
                Func<int, int> px = logical => (int)Math.Round(logical * scale);
                Size = new Size(px(211), px(112));
                int center = Width / 2;
                Place(Previous, center - px(53), px(14), px(32));
                Place(PlayPause, center, px(10), px(40));
                Place(Next, center + px(53), px(14), px(32));
                Place(Favorite, px(28), px(55), px(27));
                Place(Mode, Width - px(28), px(55), px(27));
                track.SetBounds(px(44), px(55), Width - 2 * px(44), px(27));
                dividerY = px(86);
                dividerInset = px(14);
                Volume.SetBounds(px(10), px(88), Width - 2 * px(10), px(24));
            }
            finally { ResumeLayout(false); }
            Invalidate();
        }

        private static void Place(Control control, int centerX, int y, int side)
        { control.SetBounds(centerX - side / 2, y, side, side); }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            if (dividerY <= 0) return;
            using (var pen = new Pen(divider))
                e.Graphics.DrawLine(pen, dividerInset, dividerY, Width - dividerInset, dividerY);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
        }
    }

    internal sealed class TrayActionButton : Button
    {
        private readonly bool outlined, primary;
        private PlayerGlyph glyph;
        private bool active, hovered;
        private ThemePalette palette;

        internal TrayActionButton(string name, PlayerGlyph initial, bool drawOutline, bool main = false)
        {
            Name = name;
            glyph = initial;
            outlined = drawOutline;
            primary = main;
            FlatStyle = FlatStyle.Flat;
            FlatAppearance.BorderSize = 0;
            UseVisualStyleBackColor = false;
            AccessibleRole = AccessibleRole.PushButton;
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        internal void SetGlyph(PlayerGlyph newGlyph)
        {
            if (glyph == newGlyph) return;
            glyph = newGlyph;
            Invalidate();
        }

        internal void SetActive(bool value)
        {
            if (active == value) return;
            active = value;
            Invalidate();
        }

        internal void UsePalette(ThemePalette value)
        {
            palette = value;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (palette == null || Parent == null || Width < 4 || Height < 4) { base.OnPaint(e); return; }
            Graphics canvas = e.Graphics;
            canvas.Clear(Parent.BackColor);
            canvas.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = canvas.DpiX / 96f;
            bool highContrast = SystemInformation.HighContrast;
            Color ink = highContrast ? Enabled ? SystemColors.MenuText : SystemColors.GrayText : palette.Muted;
            Color border = highContrast ? ink : Enabled ? palette.Muted : palette.Border;
            Color fill = highContrast ? SystemColors.Highlight : palette.Selection;
            if (hovered && Enabled)
            {
                fill = highContrast ? SystemColors.Highlight : palette.Selection;
                ink = highContrast ? SystemColors.HighlightText : palette.SelectionText;
                if (!highContrast) border = palette.Accent;
            }
            RectangleF face = RectangleF.Inflate(ClientRectangle, -2 * scale, -2 * scale);
            if (Enabled && hovered)
                using (var brush = new SolidBrush(fill)) canvas.FillEllipse(brush, face);
            if (outlined)
                using (var pen = new Pen(border, Math.Max(1f, 1.65f * scale))) canvas.DrawEllipse(pen, face);

            float side = (primary ? 20 : outlined ? 15 : 17) * scale;
            RectangleF icon = new RectangleF((Width - side) / 2, (Height - side) / 2, side, side);
            if (glyph == PlayerGlyph.Heart && active)
            {
                Color favoriteInk = highContrast ? ink : palette.Error;
                using (GraphicsPath path = LibraryArtwork.Heart(RectangleF.Inflate(icon, -scale, -scale)))
                using (var brush = new SolidBrush(favoriteInk)) canvas.FillPath(brush, path);
            }
            else PlayerArt.Draw(canvas, glyph, icon, ink);

            if (Focused && ShowFocusCues)
                ControlPaint.DrawFocusRectangle(canvas, Rectangle.Inflate(ClientRectangle, -2, -2), ink,
                    hovered ? fill : Parent.BackColor);
        }
    }
}
