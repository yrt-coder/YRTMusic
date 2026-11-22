// YRT-GPT. Bottom-player cover doubles as the song detail affordance.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace YrtMusic
{
    internal sealed class PlayerDetailCover : CoverMotionPictureBox
    {
        private bool hovering;

        internal PlayerDetailCover() { SetStyle(ControlStyles.Selectable, true); }
        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); hovering = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); hovering = false; Invalidate(); }
        protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
        protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (ArtworkHidden) return;
            base.OnPaint(e);
            if (!hovering && !Focused) return;
            using (var overlay = new SolidBrush(Color.FromArgb(110, Color.Black)))
                e.Graphics.FillRectangle(overlay, ClientRectangle);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float side = Math.Min(Width, Height);
            float left = (Width - side) / 2, top = (Height - side) / 2;
            using (var pen = new Pen(Color.White, Math.Max(1, side * .04f)))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                e.Graphics.DrawLines(pen, new PointF[] { new PointF(left + side * .76f, top + side * .43f), new PointF(left + side * .76f, top + side * .24f), new PointF(left + side * .57f, top + side * .24f) });
                e.Graphics.DrawLines(pen, new PointF[] { new PointF(left + side * .24f, top + side * .57f), new PointF(left + side * .24f, top + side * .76f), new PointF(left + side * .43f, top + side * .76f) });
            }
        }
    }
}
