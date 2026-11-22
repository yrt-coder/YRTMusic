// YRT-GPT. Original vector artwork, painted at the display's native resolution.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace YrtMusic
{
    internal static class LibraryArtwork
    {
        internal static RectangleF CenteredSongActionGlyph(Rectangle cell, float scale, float logicalSide = 14.5f)
        {
            float side = Math.Min(logicalSide * scale, Math.Min(cell.Width, cell.Height));
            return new RectangleF(cell.X + (cell.Width - side) / 2, cell.Y + (cell.Height - side) / 2, side, side);
        }

        internal static float SongActionStroke(float scale) { return Math.Max(1f, 1.35f * scale); }

        internal static GraphicsPath Heart(RectangleF r)
        {
            GraphicsPath p = new GraphicsPath();
            p.StartFigure();
            p.AddBezier(r.X + r.Width / 2, r.Bottom, r.X + r.Width * .41f, r.Y + r.Height * .82f, r.X, r.Y + r.Height * .52f, r.X, r.Y + r.Height * .27f);
            p.AddBezier(r.X, r.Y + r.Height * .27f, r.X, r.Y - r.Height * .08f, r.X + r.Width * .4f, r.Y - r.Height * .07f, r.X + r.Width / 2, r.Y + r.Height * .18f);
            p.AddBezier(r.X + r.Width / 2, r.Y + r.Height * .18f, r.X + r.Width * .6f, r.Y - r.Height * .07f, r.Right, r.Y - r.Height * .08f, r.Right, r.Y + r.Height * .27f);
            p.AddBezier(r.Right, r.Y + r.Height * .27f, r.Right, r.Y + r.Height * .52f, r.X + r.Width * .59f, r.Y + r.Height * .82f, r.X + r.Width / 2, r.Bottom);
            p.CloseFigure(); return p;
        }
        internal static Bitmap Recycle(int size, Color ink)
        {
            Bitmap b = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(b))
            using (Pen pen = new Pen(ink, Math.Max(1.5f, size / 12f)))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                float u = size / 24f;
                g.DrawLine(pen, 4*u, 6*u, 20*u, 6*u); g.DrawLine(pen, 9*u, 3*u, 15*u, 3*u);
                using (GraphicsPath body = new GraphicsPath()) { body.AddLines(new[] { new PointF(6*u, 8*u), new PointF(7*u, 21*u), new PointF(17*u, 21*u), new PointF(18*u, 8*u) }); g.DrawPath(pen, body); }
                g.DrawArc(pen, 9*u, 10*u, 6*u, 7*u, 35, 285);
                g.DrawLines(pen, new[] { new PointF(14*u, 9*u), new PointF(16*u, 11*u), new PointF(13*u, 12*u) });
            }
            return b;
        }
        internal static Bitmap MenuIcon(int kind, int size, Color ink)
        {
            Bitmap result = new Bitmap(size,size);
            using (Graphics g=Graphics.FromImage(result)) using(Pen p=new Pen(ink,2))
            {
                g.SmoothingMode=SmoothingMode.AntiAlias;
                // Paint the original 24-unit design directly at the monitor's pixel density.
                // The menu displays these exact pixels; it never stretches a smaller bitmap.
                g.ScaleTransform(size / 24f, size / 24f);
                if(kind==0) using(GraphicsPath path=Heart(new RectangleF(2,3,20,18)))g.DrawPath(p,path);
                else if(kind==1) {g.DrawEllipse(p,2,2,19,19);g.DrawLines(p,new[]{new Point(12,5),new Point(12,12),new Point(18,12)});}
                else {g.DrawRectangle(p,3,2,17,19);g.DrawLine(p,12,5,12,16);g.DrawLines(p,new[]{new Point(8,12),new Point(12,16),new Point(16,12)});}
            }
            return result;
        }
    }

    internal sealed class LargeSelectionColumn : DataGridViewCheckBoxColumn
    { public LargeSelectionColumn() { CellTemplate = new LargeSelectionCell(); } }
    internal sealed class LargeSelectionCell : DataGridViewCheckBoxCell
    {
        protected override Rectangle GetContentBounds(Graphics graphics, DataGridViewCellStyle style, int rowIndex)
        { Rectangle r=base.GetContentBounds(graphics,style,rowIndex); int side=(int)Math.Ceiling(36*graphics.DpiX/96d); Size size=GetSize(rowIndex);return new Rectangle((size.Width-side)/2,(size.Height-side)/2,side,side); }
        protected override void Paint(Graphics g,Rectangle clip,Rectangle bounds,int row,DataGridViewElementStates state,object value,object formatted,string error,DataGridViewCellStyle style,DataGridViewAdvancedBorderStyle border,DataGridViewPaintParts parts)
        {
            base.Paint(g,clip,bounds,row,state,value,formatted,error,style,border,parts & ~DataGridViewPaintParts.ContentForeground);
            g.SmoothingMode=SmoothingMode.AntiAlias;
            float side=(float)(24*g.DpiX/96d); RectangleF box=new RectangleF(bounds.X+(bounds.Width-side)/2,bounds.Y+(bounds.Height-side)/2,side,side);
            bool on=value is bool && (bool)value;
            Color ink=on?Color.FromArgb(10,117,84):style.ForeColor;
            RoundedControlShape.Paint(g, box, 4 * g.DpiX / 96f, on ? ink : style.BackColor, ink);
            if(on) using(Pen tick=new Pen(Color.White,Math.Max(2,g.DpiX/48f))){tick.StartCap=tick.EndCap=LineCap.Round;g.DrawLines(tick,new[]{new PointF(box.X+side*.2f,box.Y+side*.5f),new PointF(box.X+side*.43f,box.Y+side*.74f),new PointF(box.X+side*.82f,box.Y+side*.25f)});}
            g.SmoothingMode=SmoothingMode.None;
        }
    }
    internal sealed class HeartColumn : DataGridViewTextBoxColumn
    { public HeartColumn() { CellTemplate=new HeartCell();SortMode=DataGridViewColumnSortMode.NotSortable; } }
    internal sealed class HeartCell : DataGridViewTextBoxCell
    {
        protected override void Paint(Graphics g,Rectangle clip,Rectangle bounds,int row,DataGridViewElementStates state,object value,object formatted,string error,DataGridViewCellStyle style,DataGridViewAdvancedBorderStyle border,DataGridViewPaintParts parts)
        {
            base.Paint(g,clip,bounds,row,state,value,formatted,error,style,border,parts & ~DataGridViewPaintParts.ContentForeground);
            if ((parts & DataGridViewPaintParts.ContentForeground) == 0) return;
            GraphicsState prior = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = g.DpiX / 96f;
            RectangleF box = LibraryArtwork.CenteredSongActionGlyph(bounds, scale);
            bool liked = formatted is bool && (bool)formatted;
            using (GraphicsPath path = LibraryArtwork.Heart(box))
            {
                if (liked)
                    using (Brush brush = new SolidBrush(SystemInformation.HighContrast ? style.ForeColor : Color.FromArgb(220, 38, 58)))
                        g.FillPath(brush, path);
                else
                    using (Pen pen = new Pen(style.ForeColor, LibraryArtwork.SongActionStroke(scale)))
                        g.DrawPath(pen, path);
            }
            g.Restore(prior);
        }
    }
    internal sealed class ThemedMeRenderer : ToolStripProfessionalRenderer
    {
        private readonly ThemePalette palette;
        internal ThemedMeRenderer(ThemePalette current) { palette = current; }
        internal static Color AccentFor(ThemePalette current) { return current.IsDark ? Color.FromArgb(89, 215, 175) : Color.FromArgb(10, 117, 84); }
        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        { using(Brush b=new SolidBrush(palette.Surface))e.Graphics.FillRectangle(b,e.AffectedBounds); }
        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected) return;
            float scale = e.Graphics.DpiX / 96f;
            var shape = RectangleF.Inflate(new Rectangle(Point.Empty, e.Item.Size), -3 * scale, -2 * scale);
            RoundedControlShape.Paint(e.Graphics, shape, 5 * scale,
                palette.IsDark ? Color.FromArgb(67,72,70) : Color.FromArgb(224,228,226), Color.Empty);
            RoundedControlShape.Paint(e.Graphics, new RectangleF(5 * scale, 5 * scale, 2 * scale, e.Item.Height - 10 * scale),
                scale, AccentFor(palette), Color.Empty);
        }
        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e) {e.TextColor=palette.Text;base.OnRenderItemText(e);}
        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            float scale = e.Graphics.DpiX / 96f;
            RoundedControlShape.Paint(e.Graphics, RectangleF.Inflate(e.ToolStrip.ClientRectangle, -scale, -scale),
                7 * scale, Color.Transparent, palette.Border);
        }
        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e) { }
    }
}
