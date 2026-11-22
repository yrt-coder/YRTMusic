using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static partial class LyricsTransitionAcceptance
{
    private const BindingFlags MotionFields = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly List<CoverMotionAttempt> coverMotionAttempts = new List<CoverMotionAttempt>();
    private static readonly FieldInfo coverMotionField = typeof(YrtMusic.MainForm).GetField("lyricsCoverMotion", Private);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeBounds
    {
        internal int Left, Top, Right, Bottom;
        internal Rectangle ToRectangle() { return Rectangle.FromLTRB(Left, Top, Right, Bottom); }
    }

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool GetWindowRect(IntPtr handle, out NativeBounds bounds);

    [DllImport("user32.dll", ExactSpelling = true)]
    private static extern bool PrintWindow(IntPtr handle, IntPtr destination, uint options);

    private sealed class CoverMotionAttempt
    {
        public string route { get; set; }
        public double handlerMs { get; set; }
        public double firstNativeFrameMs { get; set; }
        public double firstMovedNativeFrameMs { get; set; }
        public double largestNativeFrameGapMs { get; set; }
        public double firstPostedCallbackMs { get; set; }
        public double settledMs { get; set; }
        public double largestObservationGapMs { get; set; }
        public int submittedFrameCount { get; set; }
        public Rectangle expectedSource { get; set; }
        public Rectangle expectedTarget { get; set; }
        public List<CoverMotionFrame> frames { get; set; }
        public List<MotionPaintEvent> slowPaints { get; set; }
        public List<NativePosition> nativePositions { get; set; }
    }

    private sealed class NativePosition
    {
        public double milliseconds { get; set; }
        public Rectangle bounds { get; set; }
    }

    private sealed class MotionPaintEvent
    {
        public string control { get; set; }
        public int message { get; set; }
        public double startMs { get; set; }
        public double elapsedMs { get; set; }
    }

    private sealed class MotionPaintTrace : NativeWindow, IDisposable
    {
        private readonly Control control;
        private readonly CoverMotionAttempt attempt;
        private readonly long origin;

        internal MotionPaintTrace(Control control, CoverMotionAttempt attempt, long origin)
        {
            this.control = control;
            this.attempt = attempt;
            this.origin = origin;
            control.HandleCreated += Attach;
            control.HandleDestroyed += Detach;
            if (control.IsHandleCreated) AssignHandle(control.Handle);
        }

        private void Attach(object sender, EventArgs args) { AssignHandle(control.Handle); }
        private void Detach(object sender, EventArgs args) { ReleaseHandle(); }

        protected override void WndProc(ref Message message)
        {
            int id = message.Msg;
            if (id != 0x00f && id != 0x014 && id != 0x318)
            {
                base.WndProc(ref message);
                return;
            }
            double started = ElapsedSince(origin);
            long start = Stopwatch.GetTimestamp();
            base.WndProc(ref message);
            double elapsed = ElapsedSince(start);
            if (elapsed >= 10)
                attempt.slowPaints.Add(new MotionPaintEvent {
                    control = control.Name, message = id, startMs = started, elapsedMs = elapsed
                });
        }

        public void Dispose()
        {
            control.HandleCreated -= Attach;
            control.HandleDestroyed -= Detach;
            ReleaseHandle();
        }
    }

    private sealed class CoverMotionFrame
    {
        public double milliseconds { get; set; }
        public int frame { get; set; }
        public double progress { get; set; }
        public double backdropProgress { get; set; }
        public int backdropOpacity { get; set; }
        public Rectangle source { get; set; }
        public Rectangle target { get; set; }
        public Rectangle bounds { get; set; }
        public Rectangle nativeBounds { get; set; }
    }

    private static async Task TestCoverMotionAsync(string evidence)
    {
        await Task.Delay(160);
        dpi = window.DeviceDpi;
        clientWidth = window.ClientSize.Width;
        clientHeight = window.ClientSize.Height;

        Check(coverMotionField != null,
            "The application provides a shared cover transition");
        MethodInfo animation = typeof(YrtMusic.MainForm).GetMethod("CanAnimateLyrics", MotionFields | BindingFlags.Static);
        Check(animation != null && (bool)animation.Invoke(animation.IsStatic ? null : (object)window, null),
            "Windows animation effects are enabled on this desktop");

        var smallCover = Field<PictureBox>("playerCover");
        var largeCover = Field<PictureBox>("lyricsCover");
        var lyricPage = Field<Control>("lyricsPage");
        Call("UpdateNowPlayingArtwork", smallCover, track);
        Check(HasFixtureArtwork(smallCover), "The clickable bottom-left control displays the prepared artwork");
        await ObserveCoverMotionAsync("cold-player-cover", smallCover, largeCover, () => Click(smallCover), true);
        await WaitForContentAsync();
        Check(lyricPage.Visible && HasFixtureArtwork(largeCover),
            "The native lyrics view and the full artwork remain after the moving sprite is removed");

        await ObserveCoverMotionAsync("return-to-player-cover", largeCover, smallCover,
            () => Click(Field<Control>("lyricsClose")), false);
        Check(!lyricPage.Visible && Field<Control>("homeView").Visible && HasFixtureArtwork(smallCover),
            "Closing the lyrics returns the artwork to the player and restores Home");

        await ObserveCoverMotionAsync("warm-keyboard-cover", smallCover, largeCover, () =>
            SendWindowMessage(smallCover.Handle, 0x0100, new IntPtr((int)Keys.Enter), new IntPtr(1)), true);
        await WaitForContentAsync();
        Click(Field<Control>("lyricsClose"));
        await WaitForMotionToEndAsync();

        Click(smallCover);
        Click(Field<Control>("lyricsClose"));
        await WaitForMotionToEndAsync();
        Check(!lyricPage.Visible && Field<Control>("homeView").Visible,
            "Rapidly returning during the cover animation does not leave a poster or page visible");

        Rectangle previous = window.Bounds;
        Click(smallCover);
        window.Width = Math.Max(window.MinimumSize.Width, previous.Width - 120);
        await WaitForMotionToEndAsync();
        Check(lyricPage.Visible && !largeCover.IsDisposed && HasFixtureArtwork(largeCover),
            "Changing window size during the animation leaves the actual lyric artwork visible");
        window.Bounds = previous;
        Click(Field<Control>("lyricsClose"));
        await WaitForMotionToEndAsync();

        await CaptureCoverMotionPreviewAsync(evidence, smallCover);
    }

    private static object ActiveCoverMotion()
    {
        return coverMotionField == null ? null : coverMotionField.GetValue(window);
    }

    private static T MotionMember<T>(object target, string name)
    {
        Type type = target.GetType();
        PropertyInfo property = type.GetProperty(name, MotionFields);
        if (property != null) return (T)property.GetValue(target, null);
        FieldInfo field = type.GetField(name, MotionFields);
        if (field != null) return (T)field.GetValue(target);
        throw new MissingMemberException(type.FullName, name);
    }

    private static Rectangle ControlScreenBounds(Control control)
    {
        return control.RectangleToScreen(control.ClientRectangle);
    }

    private static CoverMotionFrame ReadCoverFrame(long start, object motion)
    {
        IntPtr nativeHandle = MotionMember<IntPtr>(motion, "WindowHandle");
        NativeBounds rectangle;
        Rectangle native = nativeHandle != IntPtr.Zero && GetWindowRect(nativeHandle, out rectangle)
            ? rectangle.ToRectangle() : Rectangle.Empty;
        var backdrop = Field<Control>("lyricsPage");
        return new CoverMotionFrame
        {
            milliseconds = ElapsedSince(start),
            frame = MotionMember<int>(motion, "FrameCount"),
            progress = MotionMember<double>(motion, "Progress"),
            source = MotionMember<Rectangle>(motion, "SourceBounds"),
            target = MotionMember<Rectangle>(motion, "TargetBounds"),
            bounds = MotionMember<Rectangle>(motion, "CurrentBounds"),
            nativeBounds = native,
            backdropProgress = MotionMember<double>(backdrop, "CoverColorMotionProgress"),
            backdropOpacity = MotionMember<int>(backdrop, "CoverColorMotionOpacity"),
        };
    }

    private static async Task ObserveCoverMotionAsync(string route, Control origin, Control destination, Action activate, bool opening)
    {
        var attempt = new CoverMotionAttempt
        {
            route = route, expectedSource = ControlScreenBounds(origin),
            firstNativeFrameMs = -1, firstMovedNativeFrameMs = -1,
            firstPostedCallbackMs = -1, settledMs = -1,
            frames = new List<CoverMotionFrame>(),
            slowPaints = new List<MotionPaintEvent>(),
        };
        coverMotionAttempts.Add(attempt);
        long start = Stopwatch.GetTimestamp();
        using (var page = new MotionPaintTrace(Field<Control>("lyricsPage"), attempt, start))
        using (var body = new MotionPaintTrace(Field<Control>("lyricsPageBody"), attempt, start))
        using (var text = new MotionPaintTrace(Field<Control>("lyricsText"), attempt, start))
        using (var art = new MotionPaintTrace(Field<Control>("lyricsCover"), attempt, start))
        {
            activate();
            attempt.handlerMs = ElapsedSince(start);
            object publishedMotion = ActiveCoverMotion();
            Task<List<NativePosition>> independentCapture = publishedMotion == null ? null
                : ObserveNativePositionsAsync(MotionMember<IntPtr>(publishedMotion, "WindowHandle"), start);
            window.BeginInvoke(new Action(() => attempt.firstPostedCallbackMs = ElapsedSince(start)));
            int reportedFrame = -1;
            double lastObservation = attempt.handlerMs;
            for (bool sawMotion = false; ElapsedSince(start) < 1350; )
            {
                double now = ElapsedSince(start);
                attempt.largestObservationGapMs = Math.Max(attempt.largestObservationGapMs, now - lastObservation);
                lastObservation = now;
                object motion = ActiveCoverMotion();
                if (motion == null)
                {
                    if (sawMotion) { attempt.settledMs = now; break; }
                    if (now > 280) break;
                }
                else
                {
                    sawMotion = true;
                    CoverMotionFrame frame = ReadCoverFrame(start, motion);
                    if (frame.frame != reportedFrame && !frame.nativeBounds.IsEmpty)
                    {
                        if (attempt.firstNativeFrameMs < 0) attempt.firstNativeFrameMs = frame.milliseconds;
                        attempt.frames.Add(frame);
                        reportedFrame = frame.frame;
                    }
                }
                await Task.Delay(14);
            }
            if (publishedMotion != null) attempt.submittedFrameCount = MotionMember<int>(publishedMotion, "FrameCount");
            attempt.nativePositions = independentCapture == null ? new List<NativePosition>() : await independentCapture;
        }
        attempt.expectedTarget = ControlScreenBounds(destination);
        NativePosition firstMove = attempt.nativePositions.FirstOrDefault(position =>
            EdgeDistance(position.bounds, attempt.expectedSource) >= 4);
        if (firstMove != null) attempt.firstMovedNativeFrameMs = firstMove.milliseconds;
        attempt.largestNativeFrameGapMs = attempt.nativePositions
            .Zip(attempt.nativePositions.Skip(1), (earlier, later) => later.milliseconds - earlier.milliseconds)
            .DefaultIfEmpty(0).Max();
        List<CoverMotionFrame> frames = attempt.frames;
        Check(frames.Count >= 5, route + " presents at least five distinct native artwork frames");
        Check(attempt.submittedFrameCount >= 5 && attempt.nativePositions.Count >= 5,
            route + " publishes several actual window positions observed without using the UI queue");
        CoverMotionFrame first = frames.First(), last = frames.Last();
        Check(EdgeDistance(first.source, attempt.expectedSource) <= 3 &&
              EdgeDistance(first.target, attempt.expectedTarget) <= 3,
            route + " uses actual widget bounds for both the player and lyrics endpoints");
        Check(frames.All(frame => EdgeDistance(frame.bounds, frame.nativeBounds) <= 2),
            route + " presents the artwork at its declared device-pixel coordinates");
        Check(first.progress <= .30 && last.progress >= .80 &&
              frames.Zip(frames.Skip(1), (left, right) => right.progress >= left.progress).All(ordered => ordered),
            route + " gradually progresses from the source to the destination");
        Check((opening ? last.bounds.Width >= first.bounds.Width * 2
                       : first.bounds.Width >= last.bounds.Width * 2) &&
              EdgeDistance(last.bounds, attempt.expectedTarget) < EdgeDistance(first.bounds, attempt.expectedTarget) / 4,
            route + " shifts the poster and changes its size as it approaches the target");
        Check(attempt.firstPostedCallbackMs >= 0 && attempt.firstPostedCallbackMs < attempt.settledMs &&
              attempt.firstNativeFrameMs >= 0 && attempt.firstNativeFrameMs < attempt.settledMs &&
              attempt.firstMovedNativeFrameMs >= 0 && attempt.firstMovedNativeFrameMs < attempt.settledMs &&
              attempt.handlerMs < attempt.settledMs,
            route + " submits a frame and processes posted UI input before the transition settles");
        if (opening)
        {
            Check(frames.Select(frame => frame.backdropOpacity).Distinct().Count() >= 3 &&
                  first.backdropOpacity > last.backdropOpacity &&
                  frames.Zip(frames.Skip(1), (left, right) => right.backdropOpacity <= left.backdropOpacity).All(ordered => ordered),
                route + " displays several progressively softer lyric backdrop colors");
        }
    }

    private static Task<List<NativePosition>> ObserveNativePositionsAsync(IntPtr handle, long start)
    {
        return Task.Run(delegate
        {
            var positions = new List<NativePosition>();
            Rectangle previous = Rectangle.Empty;
            NativeBounds bounds;
            while (ElapsedSince(start) < 1200 && GetWindowRect(handle, out bounds))
            {
                Rectangle current = bounds.ToRectangle();
                if (current != previous)
                {
                    positions.Add(new NativePosition { milliseconds = ElapsedSince(start), bounds = current });
                    previous = current;
                }
                Thread.Sleep(8);
            }
            return positions;
        });
    }

    private static int EdgeDistance(Rectangle left, Rectangle right)
    {
        return Math.Max(Math.Max(Math.Abs(left.Left - right.Left), Math.Abs(left.Top - right.Top)),
            Math.Max(Math.Abs(left.Right - right.Right), Math.Abs(left.Bottom - right.Bottom)));
    }

    private static async Task WaitForMotionToEndAsync()
    {
        for (int wait = 0; wait < 85 && ActiveCoverMotion() != null; ++wait) await Task.Delay(12);
        Check(ActiveCoverMotion() == null, "The shared cover layer finished or was disposed");
    }

    private static async Task CaptureCoverMotionPreviewAsync(string evidence, PictureBox playerArtwork)
    {
        string directory = Path.Combine(evidence, "CoverMotionFrames");
        Directory.CreateDirectory(directory);
        var ambient = new List<int[]> { CaptureCoverWindow(directory, 0, null) };
        var timecodes = new List<double> { 0 };
        Click(playerArtwork);
        object motion = ActiveCoverMotion();
        Check(motion != null, "The normal activation starts a native sprite for the visual preview");
        // PrintWindow repaints synchronously. Capture this separate visual replay at selected
        // fractions so recording cannot influence the natural timing measurements above.
        var timer = Field<System.Threading.Timer>("lyricsCoverMotionTimer");
        timer.Change(Timeout.Infinite, Timeout.Infinite);
        Control backdrop = Field<Control>("lyricsPage");
        MethodInfo shade = backdrop.GetType().GetMethod("SetCoverColorMotion", MotionFields);
        MethodInfo draw = motion.GetType().GetMethod("Advance", MotionFields);
        var durationSetting = typeof(YrtMusic.MainForm).GetField("LyricsCoverMotionMilliseconds",
            BindingFlags.NonPublic | BindingFlags.Static);
        double duration = Convert.ToDouble(durationSetting.GetRawConstantValue());
        var fractions = new[] { .0, .08, .16, .26, .38, .51, .64, .77, .87, .95 };
        foreach (double fraction in fractions)
        {
            shade.Invoke(backdrop, new object[] { fraction });
            if (!(bool)draw.Invoke(motion, new object[] { fraction }))
                throw new InvalidOperationException("Windows rejected a sprite frame in the visual replay");
            timecodes.Add(Math.Round(fraction * duration, 2));
            ambient.Add(CaptureCoverWindow(directory, timecodes.Count - 1, motion));
        }
        Call("StopLyricsCoverMotion");
        await WaitForContentAsync();
        timecodes.Add(duration);
        ambient.Add(CaptureCoverWindow(directory, timecodes.Count - 1, null));
        var json = new System.Web.Script.Serialization.JavaScriptSerializer();
        File.WriteAllText(Path.Combine(directory, "timecodes.json"), json.Serialize(timecodes));
        File.WriteAllText(Path.Combine(directory, "ambient-colors.json"), json.Serialize(ambient));
        Check(timecodes.Count >= 5, "Several actual animation states were captured for the user preview");
        Check(ambient.Skip(1).Take(ambient.Count - 2)
              .Select(samples => String.Join(",", samples)).Distinct().Count() >= 3,
            "The native window paints at least three intermediate ambient color values");
    }

    private static int[] CaptureCoverWindow(string directory, int frame, object motion)
    {
        NativeBounds windowPosition;
        Rectangle windowBounds = GetWindowRect(window.Handle, out windowPosition)
            ? windowPosition.ToRectangle() : window.Bounds;
        using (var nativeImage = new Bitmap(windowBounds.Width, windowBounds.Height, PixelFormat.Format32bppArgb))
        using (var graphics = Graphics.FromImage(nativeImage))
        {
            IntPtr device = graphics.GetHdc();
            bool success;
            try { success = PrintWindow(window.Handle, device, 2) || PrintWindow(window.Handle, device, 0); }
            finally { graphics.ReleaseHdc(device); }
            if (!success) throw new InvalidOperationException("The native application window could not be captured");
            int[] ambient = new[] {
                nativeImage.GetPixel(windowBounds.Width / 14, windowBounds.Height / 2).ToArgb(),
                nativeImage.GetPixel(windowBounds.Width / 9, windowBounds.Height / 3).ToArgb(),
                nativeImage.GetPixel(windowBounds.Width / 10, windowBounds.Height * 2 / 3).ToArgb(),
            };
            if (motion != null) DrawCapturedCover(graphics, motion, windowBounds.Location);
            const int previewWidth = 940;
            int previewHeight = Math.Max(1, windowBounds.Height * previewWidth / windowBounds.Width);
            using (var preview = new Bitmap(previewWidth, previewHeight, PixelFormat.Format24bppRgb))
            using (var draw = Graphics.FromImage(preview))
            {
                draw.InterpolationMode = InterpolationMode.HighQualityBicubic;
                draw.DrawImage(nativeImage, new Rectangle(0, 0, previewWidth, previewHeight));
                preview.Save(Path.Combine(directory, "frame-" + frame.ToString("000") + ".png"), ImageFormat.Png);
            }
            return ambient;
        }
    }

    private static void DrawCapturedCover(Graphics graphics, object motion, Point windowOrigin)
    {
        Rectangle bounds = MotionMember<Rectangle>(motion, "CurrentBounds");
        bounds.Offset(-windowOrigin.X, -windowOrigin.Y);
        Bitmap image = MotionMember<Bitmap>(motion, "FrameBitmap");
        if (image != null && bounds.Width != 0 && bounds.Height != 0)
            graphics.DrawImage(image, bounds, new Rectangle(0, 0, bounds.Width, bounds.Height), GraphicsUnit.Pixel);
    }
}
