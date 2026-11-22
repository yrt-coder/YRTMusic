// YRT-GPT. Rounded faces for standard Windows input controls.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace YrtMusic
{
    internal static class RoundedControlShape
    {
        internal static void Clip(Control control, int radius)
        {
            if (control.ClientSize.Width < 2 || control.ClientSize.Height < 2) return;
            using (GraphicsPath shape = PlayerArt.Rounded(control.ClientRectangle, radius * control.DeviceDpi / 96f))
                control.Region = new Region(shape);
        }

        internal static void Paint(Graphics graphics, RectangleF bounds, float radius, Color fill, Color outline)
        {
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            GraphicsState previous = graphics.Save();
            try
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath shape = PlayerArt.Rounded(bounds, radius))
                using (var brush = new SolidBrush(fill))
                {
                    graphics.FillPath(brush, shape);
                    if (!outline.IsEmpty)
                        using (var pen = new Pen(outline, Math.Max(1f, graphics.DpiX / 96f)))
                            graphics.DrawPath(pen, shape);
                }
            }
            finally { graphics.Restore(previous); }
        }

        internal static void RoundDropDown(ToolStripDropDown menu)
        {
            menu.SizeChanged -= ShapeDropDown;
            menu.SizeChanged += ShapeDropDown;
            menu.VisibleChanged -= ShapeDropDown;
            menu.VisibleChanged += ShapeDropDown;
            ShapeDropDown(menu, EventArgs.Empty);
        }

        private static void ShapeDropDown(object sender, EventArgs args)
        { Clip((ToolStripDropDown)sender, 8); }
    }

    internal sealed class RoundedFieldHost : Panel
    {
        private readonly Control editor;
        private readonly Button trailingAction;
        private Color border, accent;
        internal bool SearchPill { get; set; }

        internal RoundedFieldHost(Control editor, Button trailingAction = null)
        {
            if (editor == null) throw new ArgumentNullException("editor");
            this.editor = editor;
            this.trailingAction = trailingAction;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            TabStop = false;
            editor.Dock = DockStyle.None;
            editor.Anchor = AnchorStyles.None;
            editor.Margin = Padding.Empty;
            Controls.Add(editor);
            if (trailingAction != null)
            {
                Controls.Add(trailingAction);
                trailingAction.GotFocus += EditorFocusChanged;
                trailingAction.LostFocus += EditorFocusChanged;
            }
            AutoSizeMode = AutoSizeMode.GrowAndShrink;
            AutoSize = true;
            editor.GotFocus += EditorFocusChanged;
            editor.LostFocus += EditorFocusChanged;
            editor.FontChanged += delegate { PerformLayout(); };
            editor.SizeChanged += delegate { CenterEditor(); };
        }

        internal void UsePalette(ThemePalette palette, Color? searchFill = null)
        {
            BackColor = SearchPill ? searchFill ?? palette.Alternate : palette.Surface;
            if (SearchPill) editor.BackColor = BackColor;
            border = SearchPill ? Color.Empty : palette.Border;
            accent = palette.Accent;
            Invalidate();
        }

        private int HorizontalInset { get { return Math.Max(8, (int)Math.Ceiling(DeviceDpi / 12d)); } }
        private int ActionReservation { get { return trailingAction == null ? 0 : (int)Math.Ceiling(DeviceDpi * 31d / 96d); } }
        private int VerticalInset { get { return Math.Max(3, (int)Math.Ceiling(DeviceDpi / 32d)); } }

        public override Size GetPreferredSize(Size proposedSize)
        {
            Size preferred = editor.GetPreferredSize(Size.Empty);
            return new Size(preferred.Width + HorizontalInset * 2 + ActionReservation, preferred.Height + VerticalInset * 2);
        }

        protected override void OnLayout(LayoutEventArgs e)
        {
            base.OnLayout(e);
            if (editor == null) return;
            int editorHeight = editor.GetPreferredSize(Size.Empty).Height;
            editor.SetBounds(0, 0, Math.Max(0, ClientSize.Width - HorizontalInset * 2 - ActionReservation), editorHeight,
                BoundsSpecified.Size);
            if (trailingAction != null)
            {
                int inset = Math.Max(3, (int)Math.Round(DeviceDpi * 5d / 96d));
                int side = Math.Max(0, Math.Min(ActionReservation - inset, Math.Min(ClientSize.Width - inset, ClientSize.Height - 2 * inset)));
                trailingAction.SetBounds(Math.Max(0, ClientSize.Width - side - inset), (ClientSize.Height - side) / 2, side, side);
            }
            CenterEditor();
        }

        private void CenterEditor()
        {
            // Native single-line editors may select a different height than the preferred size.
            Point centered = new Point(HorizontalInset, Math.Max(0, (ClientSize.Height - editor.Height) / 2));
            if (editor.Location != centered) editor.Location = centered;
        }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button == MouseButtons.Left && editor.CanFocus) editor.Focus();
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            using (var brush = new SolidBrush(Parent == null ? BackColor : Parent.BackColor))
                e.Graphics.FillRectangle(brush, e.ClipRectangle);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            base.OnPaint(e);
            float scale = e.Graphics.DpiX / 96f;
            RoundedControlShape.Paint(e.Graphics, RectangleF.Inflate(ClientRectangle, -scale, -scale),
                (SearchPill ? 11 : 8) * scale, BackColor, ContainsFocus ? accent : border);
        }

        private void EditorFocusChanged(object sender, EventArgs e) { Invalidate(); }
    }

    internal sealed class RoundedComboBox : ComboBox
    {
        private const int PaintMessage = 0x000F, EraseBackgroundMessage = 0x0014, PrintClientMessage = 0x0318;
        private ThemePalette palette;
        private bool hovered;

        internal RoundedComboBox()
        {
            FlatStyle = FlatStyle.Flat;
            DrawMode = DrawMode.OwnerDrawFixed;
        }

        internal void UsePalette(ThemePalette value) { palette = value; Invalidate(); }

        public override Size GetPreferredSize(Size proposedSize)
        {
            Size preferred = base.GetPreferredSize(proposedSize);
            // Native owner-drawn dropdowns keep their actual closed height when a layout assigns bounds.
            return new Size(preferred.Width, Height);
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); UpdateShape(); }
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); UpdateShape(); }
        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            ItemHeight = Math.Max(1, Font.Height + (int)Math.Ceiling(DeviceDpi / 16d));
            UpdateShape();
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }
        protected override void OnEnabledChanged(EventArgs e) { base.OnEnabledChanged(e); Invalidate(); }
        protected override void OnSelectedIndexChanged(EventArgs e) { base.OnSelectedIndexChanged(e); Invalidate(); }
        protected override void OnChangeUICues(UICuesEventArgs e) { base.OnChangeUICues(e); Invalidate(); }

        protected override void WndProc(ref Message message)
        {
            // OwnerDraw applies to the list items. Paint the full closed field to avoid the
            // native button and border in a different theme. Leave input and list behavior native.
            if (palette != null && DropDownStyle == ComboBoxStyle.DropDownList && Width > 2 && Height > 2)
            {
                if (message.Msg == EraseBackgroundMessage)
                {
                    message.Result = new IntPtr(1);
                    return;
                }
                if (message.Msg == PaintMessage || message.Msg == PrintClientMessage && message.WParam != IntPtr.Zero)
                {
                    if (message.WParam != IntPtr.Zero) PaintField(message.WParam);
                    else
                    {
                        NativePaint paint;
                        IntPtr context = BeginPaint(message.HWnd, out paint);
                        try { if (context != IntPtr.Zero) PaintField(context); }
                        finally { EndPaint(message.HWnd, ref paint); }
                    }
                    message.Result = IntPtr.Zero;
                    return;
                }
            }
            base.WndProc(ref message);
        }

        private void PaintField(IntPtr context)
        {
            bool highContrast = SystemInformation.HighContrast;
            bool expanded = DroppedDown;
            bool keyboardFocus = Focused && ShowFocusCues;
            Color fill = highContrast ? SystemColors.Window :
                Enabled && (hovered || expanded) ? palette.Alternate : BackColor;
            Color ink = highContrast ? (Enabled ? SystemColors.WindowText : SystemColors.GrayText) :
                Enabled ? ForeColor : palette.Muted;
            Color border = highContrast ? SystemColors.WindowText : palette.Border;
            if (Enabled && (keyboardFocus || expanded))
            {
                Color emphasis = highContrast ? SystemColors.Highlight : palette.Accent;
                border = ThemePalette.ContrastRatio(emphasis, fill) >= 3 ? emphasis : ink;
            }

            using (Graphics graphics = Graphics.FromHdc(context))
            {
                float scale = graphics.DpiX / 96f;
                using (var outside = new SolidBrush(highContrast ? SystemColors.Control : Parent == null ? BackColor : Parent.BackColor))
                    graphics.FillRectangle(outside, ClientRectangle);
                RectangleF face = RectangleF.Inflate(ClientRectangle, -scale / 2, -scale / 2);
                RoundedControlShape.Paint(graphics, face, 7 * scale, fill, border);

                bool rightToLeft = RightToLeft == RightToLeft.Yes;
                int inset = (int)Math.Ceiling(7 * scale);
                int arrowWidth = (int)Math.Ceiling(23 * scale);
                int start = rightToLeft ? arrowWidth : inset;
                int end = rightToLeft ? Width - inset : Width - arrowWidth;
                if (end > start)
                {
                    string label = SelectedIndex >= 0 ? GetItemText(SelectedItem) : Text;
                    TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping;
                    if (rightToLeft) flags |= TextFormatFlags.RightToLeft | TextFormatFlags.Right;
                    TextRenderer.DrawText(graphics, label, Font, new Rectangle(start, 0, end - start, Height), ink, flags);
                }

                if (Width < arrowWidth || Height < 8 * scale) return;
                float centerX = rightToLeft ? arrowWidth * .55f : Width - arrowWidth * .55f;
                float centerY = Height * .5f;
                float direction = expanded ? -1 : 1;
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var pen = new Pen(ink, Math.Max(1, 1.5f * scale)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    graphics.DrawLines(pen, new[] { new PointF(centerX - 4 * scale, centerY - direction * 2 * scale),
                        new PointF(centerX, centerY + direction * 2 * scale),
                        new PointF(centerX + 4 * scale, centerY - direction * 2 * scale) });
            }
        }

        protected override void OnDrawItem(DrawItemEventArgs e)
        {
            bool selected = (e.State & DrawItemState.Selected) != 0;
            bool closed = (e.State & DrawItemState.ComboBoxEdit) != 0;
            bool highContrast = SystemInformation.HighContrast;
            Color selection = palette == null || highContrast ? SystemColors.Highlight : palette.Selection;
            Color selectionText = palette == null || highContrast ? SystemColors.HighlightText : palette.SelectionText;
            Color normalText = highContrast ? (Enabled ? SystemColors.WindowText : SystemColors.GrayText) :
                !Enabled && palette != null ? palette.Muted : ForeColor;
            Color background = highContrast ? SystemColors.Window : BackColor;
            using (var fill = new SolidBrush(selected && !closed ? selection : background))
                e.Graphics.FillRectangle(fill, e.Bounds);
            string text = e.Index >= 0 && e.Index < Items.Count ? GetItemText(Items[e.Index]) : Text;
            int inset = Math.Max(4, (int)Math.Ceiling(e.Graphics.DpiX / 16f));
            Rectangle label = Rectangle.FromLTRB(e.Bounds.Left + inset, e.Bounds.Top,
                Math.Max(e.Bounds.Left + inset, e.Bounds.Right - inset), e.Bounds.Bottom);
            if (label.Width > 0)
                TextRenderer.DrawText(e.Graphics, text, Font, label,
                    selected && !closed ? selectionText : normalText,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (selected && !closed || closed && Focused && ShowFocusCues) e.DrawFocusRectangle();
        }

        protected override void OnDropDown(EventArgs e)
        {
            base.OnDropDown(e);
            Invalidate();
            if (IsHandleCreated) BeginInvoke((MethodInvoker)RoundNativeList);
        }

        protected override void OnDropDownClosed(EventArgs e) { base.OnDropDownClosed(e); Invalidate(); }

        private void RoundNativeList()
        {
            if (IsDisposed || !IsHandleCreated || !DroppedDown) return;
            var info = new ComboBoxInfo { Size = Marshal.SizeOf(typeof(ComboBoxInfo)) };
            NativeRectangle bounds;
            if (!GetComboBoxInfo(Handle, ref info) || info.List == IntPtr.Zero || !GetWindowRect(info.List, out bounds)) return;
            int diameter = Math.Max(8, (int)Math.Round(14 * DeviceDpi / 96d));
            IntPtr region = CreateRoundRectRgn(0, 0, bounds.Right - bounds.Left, bounds.Bottom - bounds.Top, diameter, diameter);
            if (region != IntPtr.Zero && SetWindowRgn(info.List, region, true) == 0) DeleteObject(region);
        }

        private void UpdateShape() { RoundedControlShape.Clip(this, 7); }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRectangle { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePaint
        {
            public IntPtr Context;
            public int Erase;
            public NativeRectangle Bounds;
            public int Restore, Incremental;
            [MarshalAs(UnmanagedType.ByValArray, SizeConst = 32)]
            public byte[] Reserved;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct ComboBoxInfo
        {
            public int Size;
            public NativeRectangle ItemBounds, ButtonBounds;
            public int ButtonState;
            public IntPtr Combo, Item, List;
        }

        [DllImport("user32.dll")] private static extern bool GetComboBoxInfo(IntPtr window, ref ComboBoxInfo info);
        [DllImport("user32.dll")] private static extern IntPtr BeginPaint(IntPtr window, out NativePaint paint);
        [DllImport("user32.dll")] private static extern bool EndPaint(IntPtr window, ref NativePaint paint);
        [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out NativeRectangle bounds);
        [DllImport("user32.dll")] private static extern int SetWindowRgn(IntPtr window, IntPtr region, bool redraw);
        [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int width, int height);
        [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr handle);
    }
    internal sealed class RoundedProgressBar : ProgressBar
    {
        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); RoundedControlShape.Clip(this, 12); }
        protected override void OnSizeChanged(EventArgs e) { base.OnSizeChanged(e); RoundedControlShape.Clip(this, 12); }
    }

}
