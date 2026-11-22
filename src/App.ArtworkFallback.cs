// YRT-GPT. Draw a local, clearly distinct cover when the source has no usable image.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private static readonly Color[] generatedCoverColors =
        {
            Color.FromArgb(22, 87, 89),
            Color.FromArgb(76, 51, 108),
            Color.FromArgb(38, 73, 121),
            Color.FromArgb(110, 58, 64)
        };

        private Bitmap CreateGeneratedTrackCover(MusicItem item)
        {
            const int side = 384;
            string title = item.Title.Trim();
            string artist = (item.Artist ?? "").Trim();
            int index = 0;
            foreach (char character in title + artist)
                index = (index + character) % generatedCoverColors.Length;

            Color studio = generatedCoverColors[index];
            Color canvas = Color.FromArgb(17, 20, 27);
            Color accent = BlendLyricsColor(studio, palette.Accent, .35);
            var bitmap = new Bitmap(side, side);
            using (Graphics graphics = Graphics.FromImage(bitmap))
            using (var background = new LinearGradientBrush(new Rectangle(0, 0, side, side), studio, canvas, 114f))
            using (var matte = new LinearGradientBrush(new Rectangle(0, -1, side, side + 2),
                Color.FromArgb(0, canvas), Color.FromArgb(215, canvas), LinearGradientMode.Vertical))
            using (var outer = new Pen(Color.FromArgb(124, accent), 1.6f))
            using (var inner = new Pen(Color.FromArgb(80, Color.White), 1f))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                graphics.FillRectangle(background, 0, 0, side, side);
                Point center = new Point(253, 128);
                for (int diameter = 62; diameter <= 247; diameter += 31)
                {
                    var disc = new Rectangle(center.X - diameter / 2, center.Y - diameter / 2, diameter, diameter);
                    graphics.DrawEllipse(outer, disc);
                    graphics.DrawArc(inner, disc, 213, 60);
                }
                Color clear = Color.FromArgb(0, canvas);
                matte.InterpolationColors = new ColorBlend
                {
                    Colors = new[] { clear, clear, Color.FromArgb(215, canvas) },
                    Positions = new[] { 0f, .32f, 1f }
                };
                graphics.FillRectangle(matte, 0, 0, side, side);
                using (var text = new SolidBrush(Color.FromArgb(250, 249, 247)))
                using (var subtitle = new SolidBrush(Color.FromArgb(206, 215, 221)))
                using (var titleFont = new Font("Microsoft YaHei UI", 32, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var artistFont = new Font("Microsoft YaHei UI", 20, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var flow = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.LineLimit })
                using (var singleLine = new StringFormat { Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                {
                    graphics.DrawString(title, titleFont, text, new RectangleF(28, 242, 328, 85), flow);
                    if (artist.Length != 0)
                        graphics.DrawString(artist, artistFont, subtitle, new RectangleF(29, 333, 326, 29), singleLine);
                }
            }
            return bitmap;
        }
    }
}

