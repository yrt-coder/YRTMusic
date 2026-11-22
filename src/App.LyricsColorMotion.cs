using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private sealed partial class LyricsCoverBackdrop
        {
            private const int InitialCoverWashOpacity = 224;
            private const int CoverColorSteps = 8;
            private double coverColorMotionProgress = 1;
            private Color coverOrigin, coverMotionTextureBase;
            private Bitmap coverMotionTexture, coverMotionFrame, coverMotionFrameSource;
            private LyricsFrameCopy coverMotionCopy;
            private ImageAttributes coverMotionAlpha;
            private ColorMatrix coverMotionMatrix;
            private Rectangle coverMotionBounds;
            private int coverMotionFrameOpacity;
            private System.Windows.Forms.Control coverMotionRepaintHost;

            internal double CoverColorMotionProgress { get { return coverColorMotionProgress; } }
            internal int CoverColorMotionOpacity { get; private set; }

            internal void BeginCoverColorMotion(Color origin)
            {
                DisposeCoverColorMotion();
                coverOrigin = origin;
                coverColorMotionProgress = 0;
                CoverColorMotionOpacity = InitialCoverWashOpacity;
                InvalidateCoverColorMotion();
            }

            internal void SetCoverColorMotion(double progress)
            {
                coverColorMotionProgress = Math.Max(0, Math.Min(1, progress));
                int step = (int)Math.Round((1 - Fade(coverColorMotionProgress)) * CoverColorSteps);
                int opacity = step * InitialCoverWashOpacity / CoverColorSteps;
                if (CoverColorMotionOpacity == opacity) return;
                CoverColorMotionOpacity = opacity;
                RefreshCoverMotionAlpha();
                InvalidateCoverColorMotion();
            }

            internal void EndCoverColorMotion()
            {
                bool changed = CoverColorMotionOpacity != 0 || coverMotionTexture != null;
                coverColorMotionProgress = 1;
                CoverColorMotionOpacity = 0;
                DisposeCoverColorMotion();
                Rectangle damage = CoverColorBounds();
                if (changed && IsHandleCreated && Visible && !damage.IsEmpty) Invalidate(damage, true);
            }

            private Rectangle CoverColorBounds()
            {
                if (Width < 1 || Height < 1) return Rectangle.Empty;
                int full = stacked ? Height : Width;
                int samples = stacked ? GradientHeight : GradientWidth;
                double fraction = readableStart > 0 ? Math.Min(1, readableStart / (double)samples) : .5;
                int stop = Math.Max(1, (int)Math.Ceiling(full * fraction));
                return stacked ? new Rectangle(0, 0, Width, stop) : new Rectangle(0, 0, stop, Height);
            }

            private void InvalidateCoverColorMotion()
            {
                Rectangle damage = CoverColorBounds();
                if (!IsHandleCreated || !Visible || damage.IsEmpty) return;
                Invalidate(damage);
                if (coverMotionRepaintHost == null)
                {
                    var targets = Controls.Find("LyricsArtworkHost", true);
                    if (targets.Length > 0) coverMotionRepaintHost = targets[0];
                }
                if (coverMotionRepaintHost != null && coverMotionRepaintHost.Visible)
                {
                    var local = coverMotionRepaintHost.RectangleToClient(RectangleToScreen(damage));
                    coverMotionRepaintHost.Invalidate(Rectangle.Intersect(local, coverMotionRepaintHost.ClientRectangle));
                }
            }

            private void RefreshCoverMotionAlpha()
            {
                if (coverMotionAlpha == null) return;
                coverMotionMatrix.Matrix33 = CoverColorMotionOpacity / 255f;
                coverMotionAlpha.SetColorMatrix(coverMotionMatrix);
            }

            private void RebuildCoverMotionTexture(Rectangle bounds)
            {
                DisposeCoverColorMotion();
                coverMotionAlpha = new ImageAttributes();
                coverMotionMatrix = new ColorMatrix();
                RefreshCoverMotionAlpha();
                coverMotionBounds = bounds;
                coverMotionTextureBase = sceneBase;
                coverMotionTexture = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
                Color tint = BlendLyricsColor(sceneBase, coverOrigin, .27);
                using (Graphics graphics = Graphics.FromImage(coverMotionTexture))
                using (var path = new GraphicsPath())
                {
                    graphics.Clear(sceneBase);
                    path.AddEllipse(new RectangleF(bounds.Width * .025f, bounds.Height * .07f,
                        bounds.Width * .93f, bounds.Height * .88f));
                    using (var brush = new PathGradientBrush(path) { CenterColor = tint, SurroundColors = new[] { sceneBase } })
                        graphics.FillPath(brush, path);
                }
            }

            private void PaintCoverColorMotion(Graphics graphics, Rectangle clip)
            {
                if (CoverColorMotionOpacity == 0) return;
                Rectangle bounds = CoverColorBounds();
                Rectangle damage = Rectangle.Intersect(bounds, clip);
                if (damage.IsEmpty) return;
                if ((long)bounds.Width * bounds.Height > MaximumFramePixels)
                {
                    using (var wash = new SolidBrush(Color.FromArgb(CoverColorMotionOpacity, sceneBase)))
                        graphics.FillRectangle(wash, damage);
                    return;
                }
                if (coverMotionTexture == null || coverMotionBounds != bounds || coverMotionTextureBase != sceneBase)
                    RebuildCoverMotionTexture(bounds);
                if (coverMotionFrame == null || coverMotionFrameSource != gradientFrame ||
                    coverMotionFrameOpacity != CoverColorMotionOpacity)
                    RenderCoverMotionFrame(bounds);
                coverMotionCopy.Draw(graphics, damage, new Rectangle(damage.X - bounds.X, damage.Y - bounds.Y,
                    damage.Width, damage.Height));
            }

            private void RenderCoverMotionFrame(Rectangle bounds)
            {
                if (coverMotionFrame == null)
                    coverMotionFrame = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppPArgb);
                var frame = new Rectangle(Point.Empty, bounds.Size);
                using (Graphics graphics = Graphics.FromImage(coverMotionFrame))
                {
                    graphics.CompositingMode = CompositingMode.SourceCopy;
                    graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                    if (gradientFrame == null) graphics.Clear(sceneBase);
                    else graphics.DrawImage(gradientFrame, frame, bounds, GraphicsUnit.Pixel);
                    graphics.CompositingMode = CompositingMode.SourceOver;
                    graphics.DrawImage(coverMotionTexture, frame, 0, 0, frame.Width, frame.Height,
                        GraphicsUnit.Pixel, coverMotionAlpha);
                }
                coverMotionFrameSource = gradientFrame;
                coverMotionFrameOpacity = CoverColorMotionOpacity;
                if (coverMotionCopy != null) coverMotionCopy.Dispose();
                coverMotionCopy = new LyricsFrameCopy(coverMotionFrame);
            }

            private void DisposeCoverColorMotion()
            {
                if (coverMotionTexture != null) coverMotionTexture.Dispose();
                coverMotionTexture = null;
                if (coverMotionFrame != null) coverMotionFrame.Dispose();
                coverMotionFrame = null;
                if (coverMotionCopy != null) coverMotionCopy.Dispose();
                coverMotionCopy = null;
                coverMotionFrameSource = null;
                if (coverMotionAlpha != null) coverMotionAlpha.Dispose();
                coverMotionAlpha = null;
                coverMotionMatrix = null;
            }
        }

        private sealed class LyricsFrameCopy : IDisposable
        {
            private readonly Bitmap frame;
            private IntPtr canvas, bitmap, original;

            internal LyricsFrameCopy(Bitmap frame)
            {
                this.frame = frame;
                canvas = CreateCompatibleDC(IntPtr.Zero);
                if (canvas == IntPtr.Zero) return;
                try
                {
                    bitmap = frame.GetHbitmap();
                    original = SelectObject(canvas, bitmap);
                }
                catch (ExternalException) { }
                if (original == new IntPtr(-1)) original = IntPtr.Zero;
                if (original == IntPtr.Zero) Dispose();
            }

            internal void Draw(Graphics graphics, Rectangle target, Rectangle source)
            {
                if (TryBlit(graphics, target, source)) return;
                GraphicsState state = graphics.Save();
                try
                {
                    graphics.CompositingMode = CompositingMode.SourceCopy;
                    graphics.InterpolationMode = InterpolationMode.NearestNeighbor;
                    graphics.DrawImage(frame, target, source, GraphicsUnit.Pixel);
                }
                finally { graphics.Restore(state); }
            }

            private bool TryBlit(Graphics graphics, Rectangle target, Rectangle source)
            {
                if (canvas == IntPtr.Zero || graphics.PageScale != 1) return false;
                using (Matrix transform = graphics.Transform)
                {
                    float[] m = transform.Elements;
                    if (m[0] != 1 || m[1] != 0 || m[2] != 0 || m[3] != 1 ||
                        m[4] != (int)m[4] || m[5] != (int)m[5]) return false;
                    target.Offset((int)m[4], (int)m[5]);
                }
                IntPtr destination = graphics.GetHdc();
                try { return BitBlt(destination, target.X, target.Y, target.Width, target.Height,
                    canvas, source.X, source.Y, 0x00CC0020); }
                finally { graphics.ReleaseHdc(destination); }
            }

            public void Dispose()
            {
                if (original != IntPtr.Zero) SelectObject(canvas, original);
                if (bitmap != IntPtr.Zero) DeleteObject(bitmap);
                if (canvas != IntPtr.Zero) DeleteDC(canvas);
                original = bitmap = canvas = IntPtr.Zero;
            }

            [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr source);
            [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr value);
            [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr value);
            [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr value);
            [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr destination, int x, int y, int width,
                int height, IntPtr source, int sourceX, int sourceY, uint operation);
        }
    }
}
