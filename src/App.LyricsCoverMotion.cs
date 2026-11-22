// The shared artwork is the only surface passed to the window compositor.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private const int LyricsCoverMotionMilliseconds = 310;
        private LyricsCoverMotion lyricsCoverMotion;
        private System.Threading.Timer lyricsCoverMotionTimer;
        private TaskCompletionSource<bool> lyricsCoverMotionSettled;
        private int lyricsCoverFramePosted;
        private MusicItem lyricsCoverMotionTrack;
        private bool lyricsCoverOpening;

        private bool BeginLyricsCoverMotion(PictureBox source, bool opening)
        {
            if (!IsHandleCreated || !Visible || Opacity <= 0 || WindowState == FormWindowState.Minimized || !CanAnimateLyrics())
            {
                StopLyricsCoverMotion();
                return false;
            }

            if (lyricsCoverMotion == null)
            {
                Image art = source.Image;
                if (art == null || !source.IsHandleCreated || !source.Visible) return false;
                Rectangle start = CoverImageScreenBounds(source, art.Size);
                lyricsCoverMotion = LyricsCoverMotion.TryOpen(Handle, art, start, opening ? DesignPixels(8) : 0);
                if (lyricsCoverMotion == null) return false;
                lyricsCoverMotionTrack = currentTrack;
                lyricsCoverMotionSettled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                LocationChanged += CancelLyricsCoverMotion;
                ClientSizeChanged += CancelLyricsCoverMotion;
                Resize += StopLyricsCoverOnMinimize;
                Deactivate += CancelLyricsCoverMotion;
                VisibleChanged += StopLyricsCoverWhenHidden;
            }
            else if (lyricsCoverMotionTimer != null)
            {
                lyricsCoverMotionTimer.Change(Timeout.Infinite, Timeout.Infinite);
            }

            lyricsCoverOpening = opening;
            ((PlayerDetailCover)playerCover).ArtworkHidden = true;
            lyricsCover.ArtworkHidden = true;
            if (opening)
                lyricsPage.BeginCoverColorMotion(BlendLyricsColor(palette.Surface, palette.Accent, .32));
            else
                lyricsPage.EndCoverColorMotion();
            return true;
        }

        private void AimLyricsCoverMotion(PictureBox destination)
        {
            if (lyricsCoverMotion == null) return;
            // The layered artwork can reach the compositor before pending WM_PAINT messages.
            // Paint the newly exposed surfaces once before moving the artwork across them.
            PaintLyricsMotionSurface(lyricsCoverOpening ? (Control)lyricsPage : playerHost);
            if (lyricsCoverMotion == null) return;
            Rectangle target = CoverImageScreenBounds(destination, lyricsCoverMotion.ArtworkSize);
            if (!lyricsCoverMotion.Aim(target, lyricsCoverOpening ? 0 : DesignPixels(8)))
            {
                StopLyricsCoverMotion();
                return;
            }
            if (lyricsCoverMotionTimer == null)
            {
                lyricsCoverMotionTimer = new System.Threading.Timer(QueueLyricsCoverFrame, null,
                    Timeout.Infinite, Timeout.Infinite);
            }
            lyricsCoverMotionTimer.Change(0, 16);
        }

        private static void PaintLyricsMotionSurface(Control surface)
        {
            const uint invalidate = 0x0001, noErase = 0x0020, allChildren = 0x0080, updateNow = 0x0100;
            if (surface.IsHandleCreated && surface.Visible)
                RedrawWindow(surface.Handle, IntPtr.Zero, IntPtr.Zero, invalidate | noErase | allChildren | updateNow);
        }

        [DllImport("user32.dll", ExactSpelling = true)]
        private static extern bool RedrawWindow(IntPtr window, IntPtr updateRectangle, IntPtr updateRegion, uint flags);

        private void QueueLyricsCoverFrame(object state)
        {
            if (Interlocked.Exchange(ref lyricsCoverFramePosted, 1) != 0) return;
            try
            {
                // Post just one pending frame, even when the view is still painting.
                BeginInvoke((MethodInvoker)delegate
                {
                    Interlocked.Exchange(ref lyricsCoverFramePosted, 0);
                    AdvanceLyricsCoverMotion();
                });
            }
            catch (InvalidOperationException) { Interlocked.Exchange(ref lyricsCoverFramePosted, 0); }
        }

        private void AdvanceLyricsCoverMotion()
        {
            if (lyricsCoverMotion == null || closing || !Visible || WindowState == FormWindowState.Minimized ||
                !ReferenceEquals(currentTrack, lyricsCoverMotionTrack))
            {
                StopLyricsCoverMotion();
                return;
            }
            double elapsed = lyricsCoverMotion.ElapsedMilliseconds / LyricsCoverMotionMilliseconds;
            if (lyricsCoverOpening) lyricsPage.SetCoverColorMotion(elapsed);
            if (!lyricsCoverMotion.Advance(elapsed) || elapsed >= 1) StopLyricsCoverMotion();
        }

        private void CancelLyricsCoverMotion(object sender, EventArgs e) { StopLyricsCoverMotion(); }
        private void StopLyricsCoverOnMinimize(object sender, EventArgs e)
        { if (WindowState == FormWindowState.Minimized) StopLyricsCoverMotion(); }
        private void StopLyricsCoverWhenHidden(object sender, EventArgs e)
        { if (!Visible) StopLyricsCoverMotion(); }

        private void StopLyricsCoverMotion()
        {
            LyricsCoverMotion motion = lyricsCoverMotion;
            if (motion == null) return;
            lyricsCoverMotion = null;
            lyricsCoverMotionTrack = null;
            LocationChanged -= CancelLyricsCoverMotion;
            ClientSizeChanged -= CancelLyricsCoverMotion;
            Resize -= StopLyricsCoverOnMinimize;
            Deactivate -= CancelLyricsCoverMotion;
            VisibleChanged -= StopLyricsCoverWhenHidden;
            if (lyricsCoverMotionTimer != null) lyricsCoverMotionTimer.Change(Timeout.Infinite, Timeout.Infinite);
            TaskCompletionSource<bool> settled = lyricsCoverMotionSettled;
            lyricsCoverMotionSettled = null;
            try
            {
                if (!closing)
                {
                    if (lyricsDisplayOpen && lyricsFirstPaint == null) RefreshLyricsDisplayCover(currentTrack);
                    ((PlayerDetailCover)playerCover).ArtworkHidden = false;
                    lyricsCover.ArtworkHidden = false;
                    lyricsPage.EndCoverColorMotion();
                    // Keep the sprite in place until its native destination is drawn underneath.
                    PaintLyricsMotionSurface(lyricsDisplayOpen ? (Control)lyricsCover : playerCover);
                }
            }
            finally
            {
                motion.Dispose();
                settled.TrySetResult(true);
            }
        }

        private Task WaitForLyricsCoverMotion()
        { return lyricsCoverMotionSettled == null ? Task.CompletedTask : lyricsCoverMotionSettled.Task; }

        private void DisposeLyricsCoverMotion()
        {
            StopLyricsCoverMotion();
            if (lyricsCoverMotionTimer != null) lyricsCoverMotionTimer.Dispose();
        }

        private static Rectangle CoverImageScreenBounds(PictureBox control, Size artwork)
        {
            Rectangle area = control.ClientRectangle;
            if (area.Width <= 0 || area.Height <= 0 || artwork.Width <= 0 || artwork.Height <= 0)
                return Rectangle.Empty;
            double fit = Math.Min(area.Width / (double)artwork.Width, area.Height / (double)artwork.Height);
            int width = Math.Max(1, (int)(artwork.Width * fit));
            int height = Math.Max(1, (int)(artwork.Height * fit));
            return control.RectangleToScreen(new Rectangle((area.Width - width) / 2, (area.Height - height) / 2, width, height));
        }

        private sealed class LyricsCoverMotion : NativeWindow, IDisposable
        {
            private const int MaxCoverEdge = 2048;
            private readonly Bitmap artwork;
            private readonly TextureBrush artworkBrush;
            private readonly Stopwatch clock = new Stopwatch();
            private Bitmap frameBitmap;
            private Graphics frameGraphics;
            private IntPtr canvas, dib, previousBitmap;
            private float sourceRadius, targetRadius, currentRadius;

            internal Rectangle SourceBounds { get; private set; }
            internal Rectangle TargetBounds { get; private set; }
            internal Rectangle CurrentBounds { get; private set; }
            internal float CornerRadius { get { return currentRadius; } }
            internal double Progress { get; private set; }
            internal int FrameCount { get; private set; }
            internal IntPtr WindowHandle { get { return Handle; } }
            internal Bitmap FrameBitmap { get { return frameBitmap; } }
            internal Size ArtworkSize { get { return artwork.Size; } }
            internal double ElapsedMilliseconds { get { return clock.Elapsed.TotalMilliseconds; } }

            private LyricsCoverMotion(Image source)
            {
                artwork = new Bitmap(source);
                try { artworkBrush = new TextureBrush(artwork, WrapMode.TileFlipXY); }
                catch { artwork.Dispose(); throw; }
            }

            internal static LyricsCoverMotion TryOpen(IntPtr owner, Image source, Rectangle start, float radius)
            {
                if (!Supported(start.Size)) return null;
                LyricsCoverMotion motion = null;
                try
                {
                    motion = new LyricsCoverMotion(source);
                    motion.CreateHandle(new CreateParams
                    {
                        Parent = owner,
                        Caption = "YRT Lyrics Cover Motion",
                        Style = unchecked((int)0x80000000), // WS_POPUP
                        ExStyle = 0x080800A0, // NOACTIVATE, LAYERED, TOOLWINDOW, TRANSPARENT
                        X = start.X, Y = start.Y, Width = start.Width, Height = start.Height
                    });
                    motion.SourceBounds = motion.TargetBounds = start;
                    motion.sourceRadius = motion.targetRadius = radius;
                    if (motion.PaintFrame(start, radius))
                    {
                        ShowWindow(motion.Handle, 4); // SW_SHOWNOACTIVATE
                        return motion;
                    }
                }
                catch (ExternalException) { }
                catch (ArgumentException) { }
                if (motion != null) motion.Dispose();
                return null;
            }

            internal bool Aim(Rectangle target, float radius)
            {
                if (!Supported(target.Size) || target == CurrentBounds || Handle == IntPtr.Zero) return false;
                SourceBounds = CurrentBounds;
                TargetBounds = target;
                sourceRadius = currentRadius;
                targetRadius = radius;
                Progress = 0;
                clock.Restart();
                return true;
            }

            internal bool Advance(double amount)
            {
                try
                {
                    double t = Math.Max(0, Math.Min(1, amount));
                    double eased = t * t * (3 - 2 * t);
                    Rectangle from = SourceBounds, to = TargetBounds;
                    var next = new Rectangle(
                        Mix(from.X, to.X, eased), Mix(from.Y, to.Y, eased),
                        Mix(from.Width, to.Width, eased), Mix(from.Height, to.Height, eased));
                    float radius = sourceRadius + (targetRadius - sourceRadius) * (float)eased;
                    if (!PaintFrame(next, radius)) return false;
                    Progress = eased;
                    return true;
                }
                catch (ExternalException) { return false; }
                catch (ArgumentException) { return false; }
            }

            private static int Mix(int from, int to, double fraction)
            { return (int)Math.Round(from + (to - from) * fraction); }

            private static bool Supported(Size size)
            { return size.Width > 0 && size.Height > 0 && size.Width <= MaxCoverEdge && size.Height <= MaxCoverEdge; }

            private bool PaintFrame(Rectangle bounds, float radius)
            {
                if (Handle == IntPtr.Zero) return false;
                int width = Math.Max(bounds.Width, TargetBounds.Width), height = Math.Max(bounds.Height, TargetBounds.Height);
                if (!PrepareCanvas(width, height)) return false;
                var rect = new Rectangle(0, 0, bounds.Width, bounds.Height);
                frameGraphics.Clear(Color.Transparent);
                using (var transform = new Matrix())
                using (var shape = PlayerArt.Rounded(rect, radius))
                {
                    transform.Scale(bounds.Width / (float)artwork.Width, bounds.Height / (float)artwork.Height);
                    artworkBrush.Transform = transform;
                    frameGraphics.FillPath(artworkBrush, shape);
                }
                frameGraphics.Flush(FlushIntention.Sync);
                var position = new Point(bounds.X, bounds.Y);
                var size = bounds.Size;
                var origin = Point.Empty;
                var blend = new CoverBlend { ConstantAlpha = 255, PerPixelAlpha = 1 };
                if (!UpdateLayeredWindow(Handle, IntPtr.Zero, ref position, ref size, canvas, ref origin, 0, ref blend, 2))
                    return false;
                CurrentBounds = bounds;
                currentRadius = radius;
                FrameCount++;
                return true;
            }

            private bool PrepareCanvas(int width, int height)
            {
                if (frameBitmap != null && frameBitmap.Width >= width && frameBitmap.Height >= height) return true;
                ReleaseCanvas();
                canvas = CreateCompatibleDC(IntPtr.Zero);
                if (canvas == IntPtr.Zero) return false;
                var format = new CoverBitmapHeader
                {
                    HeaderSize = (uint)Marshal.SizeOf(typeof(CoverBitmapHeader)),
                    Width = width, Height = -height, Planes = 1, Bits = 32
                };
                IntPtr pixels;
                dib = CreateDIBSection(canvas, ref format, 0, out pixels, IntPtr.Zero, 0);
                if (dib == IntPtr.Zero || pixels == IntPtr.Zero) return false;
                previousBitmap = SelectObject(canvas, dib);
                if (previousBitmap == IntPtr.Zero || previousBitmap.ToInt64() == -1) return false;
                frameBitmap = new Bitmap(width, height, width * 4, PixelFormat.Format32bppPArgb, pixels);
                frameGraphics = Graphics.FromImage(frameBitmap);
                frameGraphics.SmoothingMode = SmoothingMode.AntiAlias;
                return true;
            }

            private void ReleaseCanvas()
            {
                if (frameGraphics != null) frameGraphics.Dispose();
                if (frameBitmap != null) frameBitmap.Dispose();
                if (previousBitmap != IntPtr.Zero && previousBitmap.ToInt64() != -1) SelectObject(canvas, previousBitmap);
                if (dib != IntPtr.Zero) DeleteObject(dib);
                if (canvas != IntPtr.Zero) DeleteDC(canvas);
                frameGraphics = null;
                frameBitmap = null;
                canvas = dib = previousBitmap = IntPtr.Zero;
            }

            public void Dispose()
            {
                clock.Stop();
                if (Handle != IntPtr.Zero) DestroyHandle();
                ReleaseCanvas();
                artworkBrush.Dispose();
                artwork.Dispose();
            }

            protected override void WndProc(ref Message message)
            {
                if (message.Msg == 0x84) { message.Result = new IntPtr(-1); return; } // HTTRANSPARENT
                if (message.Msg == 0x21) { message.Result = new IntPtr(3); return; } // MA_NOACTIVATE
                base.WndProc(ref message);
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct CoverBitmapHeader
            {
                internal uint HeaderSize;
                internal int Width, Height;
                internal ushort Planes, Bits;
                internal uint Compression, ImageSize;
                internal int PixelsPerMeterX, PixelsPerMeterY;
                internal uint ColorsUsed, ColorsImportant;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct CoverBlend
            {
                internal byte Operation, Flags, ConstantAlpha, PerPixelAlpha;
            }

            [DllImport("user32.dll")]
            private static extern bool ShowWindow(IntPtr window, int command);
            [DllImport("user32.dll")]
            private static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screen, ref Point position,
                ref Size size, IntPtr surface, ref Point origin, uint key, ref CoverBlend blend, uint flags);
            [DllImport("gdi32.dll")]
            private static extern IntPtr CreateCompatibleDC(IntPtr dc);
            [DllImport("gdi32.dll")]
            private static extern bool DeleteDC(IntPtr dc);
            [DllImport("gdi32.dll")]
            private static extern IntPtr CreateDIBSection(IntPtr dc, ref CoverBitmapHeader format,
                uint usage, out IntPtr pixels, IntPtr section, uint offset);
            [DllImport("gdi32.dll")]
            private static extern IntPtr SelectObject(IntPtr dc, IntPtr value);
            [DllImport("gdi32.dll")]
            private static extern bool DeleteObject(IntPtr value);
        }
    }

    internal class CoverMotionPictureBox : PictureBox
    {
        private bool artworkHidden;
        internal bool ArtworkHidden
        {
            get { return artworkHidden; }
            set
            {
                if (artworkHidden == value) return;
                artworkHidden = value;
                Invalidate();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (!artworkHidden) base.OnPaint(e);
        }

        protected override void WndProc(ref Message message)
        { if (!MainForm.EraseLyricsScene(this, ref message)) base.WndProc(ref message); }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            if (!artworkHidden || Parent == null) { base.OnPaintBackground(e); return; }
            GraphicsState state = e.Graphics.Save();
            try
            {
                e.Graphics.TranslateTransform(-Left, -Top);
                var clip = e.ClipRectangle;
                clip.Offset(Left, Top);
                InvokePaintBackground(Parent, new PaintEventArgs(e.Graphics, clip));
            }
            finally { e.Graphics.Restore(state); }
        }
    }
}
