// YRT-GPT. Rounded workspace actions and song-list buttons.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace YrtMusic
{
    internal sealed class RoundedWorkspaceButton : Button
    {
        private bool hovered, pressed, showCaption = true;

        internal bool ShowCaption
        {
            get { return showCaption; }
            set { if (showCaption != value) { showCaption = value; Invalidate(); } }
        }

        internal RoundedWorkspaceButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            FlatStyle = FlatStyle.Flat;
            UseVisualStyleBackColor = false;
            AccessibleRole = AccessibleRole.PushButton;
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovered = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovered = false; pressed = false; Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); pressed = e.Button == MouseButtons.Left; Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }
        protected override void OnMouseCaptureChanged(EventArgs e) { base.OnMouseCaptureChanged(e); if (!Capture) pressed = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); pressed = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            Graphics graphics = e.Graphics;
            float scale = graphics.DpiX / 96f;
            using (var background = new SolidBrush(Parent == null ? BackColor : Parent.BackColor))
                graphics.FillRectangle(background, ClientRectangle);

            Color fill = BackColor;
            Color active = pressed ? FlatAppearance.MouseDownBackColor : FlatAppearance.MouseOverBackColor;
            if (Enabled && (hovered || pressed) && !active.IsEmpty) fill = active;
            Color outline = FlatAppearance.BorderSize > 0 ? FlatAppearance.BorderColor : Color.Empty;
            WorkspaceButtonFace.Draw(graphics, ClientRectangle, fill, outline, ForeColor,
                Focused && ShowFocusCues);

            Rectangle caption = Rectangle.Inflate(ClientRectangle, -(int)Math.Ceiling(8 * scale), 0);
            if (Image != null)
            {
                int iconWidth = Image.Width + (int)Math.Ceiling(4 * scale);
                int left = ShowCaption ? caption.Left : (Width - Image.Width) / 2;
                graphics.DrawImageUnscaled(Image, left, (Height - Image.Height) / 2);
                caption.X += iconWidth;
                caption.Width -= iconWidth;
            }
            if (ShowCaption && caption.Width > 0)
                TextRenderer.DrawText(graphics, Text, Font, caption, ForeColor, WorkspaceButtonFace.TextFlags);
        }
    }

    internal sealed class RoundedWorkspaceButtonColumn : DataGridViewButtonColumn
    {
        internal RoundedWorkspaceButtonColumn() { CellTemplate = new RoundedWorkspaceButtonCell(); }
        internal ThemePalette Palette { get; set; }
    }

    internal sealed class RoundedWorkspaceButtonCell : DataGridViewButtonCell
    {
        protected override void OnMouseEnter(int rowIndex)
        {
            base.OnMouseEnter(rowIndex);
            if (DataGridView != null && rowIndex >= 0) DataGridView.InvalidateCell(ColumnIndex, rowIndex);
        }

        protected override void OnMouseLeave(int rowIndex)
        {
            base.OnMouseLeave(rowIndex);
            if (DataGridView != null && rowIndex >= 0) DataGridView.InvalidateCell(ColumnIndex, rowIndex);
        }

        protected override void Paint(Graphics graphics, Rectangle clipBounds, Rectangle cellBounds,
            int rowIndex, DataGridViewElementStates cellState, object value, object formattedValue,
            string errorText, DataGridViewCellStyle cellStyle, DataGridViewAdvancedBorderStyle borderStyle,
            DataGridViewPaintParts paintParts)
        {
            const DataGridViewPaintParts backgroundParts = DataGridViewPaintParts.Background |
                DataGridViewPaintParts.SelectionBackground | DataGridViewPaintParts.Border;
            base.Paint(graphics, clipBounds, cellBounds, rowIndex, cellState, value, formattedValue,
                errorText, cellStyle, borderStyle, paintParts & backgroundParts);
            if ((paintParts & DataGridViewPaintParts.ContentForeground) == 0 || DataGridView == null) return;
            string caption = formattedValue as string;
            if (String.IsNullOrWhiteSpace(caption)) return;

            float scale = graphics.DpiX / 96f;
            Rectangle face = Rectangle.Inflate(cellBounds, -(int)Math.Ceiling(4 * scale), -(int)Math.Ceiling(5 * scale));
            if (face.Width < 4 || face.Height < 4) return;
            ThemePalette palette = ((RoundedWorkspaceButtonColumn)OwningColumn).Palette;
            Color fill = palette == null ? cellStyle.BackColor : palette.Surface;
            Color outline = palette == null ? DataGridView.GridColor : palette.Border;
            Color ink = palette == null ? cellStyle.ForeColor : palette.Text;
            Point cursor = DataGridView.PointToClient(Cursor.Position);
            if (palette != null && face.Contains(cursor))
            {
                fill = Control.MouseButtons == MouseButtons.Left ? palette.Selection : palette.Alternate;
                outline = palette.Accent;
            }
            bool focused = (paintParts & DataGridViewPaintParts.Focus) != 0 && DataGridView.Focused &&
                DataGridView.CurrentCellAddress == new Point(ColumnIndex, rowIndex);
            WorkspaceButtonFace.Draw(graphics, face, fill, outline, ink, focused);
            Rectangle textBounds = Rectangle.Inflate(face, -(int)Math.Ceiling(5 * scale), 0);
            if (textBounds.Width > 0)
                TextRenderer.DrawText(graphics, caption, cellStyle.Font ?? DataGridView.Font, textBounds,
                    ink, WorkspaceButtonFace.TextFlags);
        }
    }

    internal static class WorkspaceButtonFace
    {
        internal const TextFormatFlags TextFlags = TextFormatFlags.HorizontalCenter |
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis |
            TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping;

        internal static void Draw(Graphics graphics, Rectangle bounds, Color fill, Color outline, Color focusInk,
            bool focused)
        {
            float scale = graphics.DpiX / 96f;
            float stroke = Math.Max(1, scale);
            RectangleF shape = RectangleF.Inflate(bounds, -stroke, -stroke);
            if (shape.Width <= 0 || shape.Height <= 0) return;
            GraphicsState previous = graphics.Save();
            try
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath path = PlayerArt.Rounded(shape, shape.Height / 2))
                using (var brush = new SolidBrush(fill))
                {
                    graphics.FillPath(brush, path);
                    if (!outline.IsEmpty)
                        using (var pen = new Pen(outline, stroke)) graphics.DrawPath(pen, path);
                }
                shape.Inflate(-3 * scale, -3 * scale);
                if (focused && shape.Width > 0 && shape.Height > 0)
                    using (GraphicsPath path = PlayerArt.Rounded(shape, shape.Height / 2))
                    using (var pen = new Pen(focusInk, stroke) { DashStyle = DashStyle.Dot })
                        graphics.DrawPath(pen, path);
            }
            finally { graphics.Restore(previous); }
        }
    }
}
