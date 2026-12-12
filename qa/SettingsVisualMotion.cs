using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static partial class SettingsVisualAcceptance
{
    private static readonly List<object> SettingsTransitions = new List<object>();
    private static readonly List<object> WheelSamples = new List<object>();
    private static readonly List<object> NativeThumbRanges = new List<object>();

    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr target, int tx, int ty, int width, int height, IntPtr source, int sx, int sy, uint mode);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern bool GetScrollBarInfo(IntPtr window, int objectId, ref NativeScrollBar info);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr first, IntPtr second);
    [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr window, uint message, IntPtr first, IntPtr second);

    [StructLayout(LayoutKind.Sequential)]
    private struct NativeScrollBar
    {
        internal int Size, Left, Top, Right, Bottom, ArrowHeight, ThumbTop, ThumbBottom, Reserved;
        internal int State, UpState, PageUpState, ThumbState, PageDownState, DownState;
    }

    private static async Task CheckSettingsScroll(Form form, ScrollableControl viewport, string scenario, bool narrow)
    {
        if (!viewport.VerticalScroll.Visible || SystemInformation.HighContrast) return;
        Control rail = form.Controls.Find("SettingsScrollRail", true).FirstOrDefault();
        Check(scenario + " has a visible themed rail for overflow", rail != null && rail.Visible);
        if (rail == null || !rail.Visible) return; // Old exact baseline uses only the system rail.

        viewport.AutoScrollPosition = Point.Empty;
        var bar = new NativeScrollBar { Size = Marshal.SizeOf(typeof(NativeScrollBar)) };
        bool nativeBar = GetScrollBarInfo(viewport.Handle, -5, ref bar);
        Rectangle nativeBounds = Rectangle.FromLTRB(bar.Left, bar.Top, bar.Right, bar.Bottom);
        Check(scenario + " palette rail aligns over the existing native scrollbar", nativeBar && rail.RectangleToScreen(rail.ClientRectangle) == nativeBounds);
        Point thumb = new Point(bar.Left + (bar.Right - bar.Left) / 2, bar.Top + (bar.ThumbTop + bar.ThumbBottom) / 2);
        var hit = PackPoint(thumb);
        Check(scenario + " leaves thumb dragging to the native Windows scrollbar while painting an overlay",
            SendMessage(rail.Handle, 0x0084, IntPtr.Zero, hit).ToInt64() == -1 &&
            SendMessage(viewport.Handle, 0x0084, IntPtr.Zero, hit).ToInt64() == 7);
        SendMessage(viewport.Handle, 0x0115, new IntPtr(3), IntPtr.Zero); // SB_PAGEDOWN retains the native scroll path.
        Check(scenario + " responds to native scrollbar page scrolling", viewport.AutoScrollPosition.Y < 0);
        SendMessage(viewport.Handle, 0x0115, new IntPtr(7), IntPtr.Zero); // SB_BOTTOM
        var last = new NativeScrollBar { Size = Marshal.SizeOf(typeof(NativeScrollBar)) };
        bool hasEnd = GetScrollBarInfo(viewport.Handle, -5, ref last);
        int maximum = viewport.VerticalScroll.Maximum - viewport.VerticalScroll.LargeChange + 1;
        int bottomOffset = -viewport.AutoScrollPosition.Y;
        var thumbTopField = rail.GetType().GetField("thumbTop", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
        int themeThumbAtEnd = thumbTopField == null ? -1 : (int)thumbTopField.GetValue(rail);
        SendMessage(viewport.Handle, 0x0115, new IntPtr(6), IntPtr.Zero); // SB_TOP
        var first = new NativeScrollBar { Size = Marshal.SizeOf(typeof(NativeScrollBar)) };
        bool hasStart = GetScrollBarInfo(viewport.Handle, -5, ref first);
        int themeThumbAtStart = thumbTopField == null ? -1 : (int)thumbTopField.GetValue(rail);
        Check(scenario + " native scrollbar can reach both ends and the themed thumb mirrors its position",
            hasEnd && hasStart && maximum > 0 && bottomOffset == maximum && viewport.AutoScrollPosition.Y == 0 &&
            last.ThumbTop > first.ThumbTop && themeThumbAtEnd == last.ThumbTop && themeThumbAtStart == first.ThumbTop);
        NativeThumbRanges.Add(new { scenario, maximum, bottomOffset, startThumbY = first.ThumbTop,
            endThumbY = last.ThumbTop, themeThumbAtStart, themeThumbAtEnd,
            scope = "Native scrollbar endpoint messages plus hit testing on the inactive private desktop; no physical mouse drag." });

        if (SystemInformation.MouseWheelScrollLines != 0)
        {
            viewport.AutoScrollPosition = Point.Empty;
            var target = viewport.PointToScreen(new Point(viewport.ClientSize.Width / 2, viewport.ClientSize.Height / 2));
            const int wheelDown = unchecked((int)0xff880000);
            bool posted = PostMessage(viewport.Handle, 0x020a, new IntPtr(wheelDown), PackPoint(target));
            var positions = new List<int> { -viewport.AutoScrollPosition.Y };
            var elapsed = Stopwatch.StartNew();
            var offsets = new List<double> { 0 };
            for (int tick = 0; tick < 13; tick++)
            {
                await Task.Delay(14);
                positions.Add(-viewport.AutoScrollPosition.Y);
                offsets.Add(elapsed.Elapsed.TotalMilliseconds);
            }
            WheelSamples.Add(new { scenario, milliseconds = offsets, offsetPixels = positions });
            Check(scenario + " receives a posted wheel event and scrolls down monotonically", posted
                && positions.Last() > 0 && positions.Zip(positions.Skip(1), (a, b) => b >= a).All(value => value));
            if (SystemInformation.UIEffectsEnabled)
                Check(scenario + " wheel motion crosses intermediate positions", positions.Distinct().Count() >= 3);
            Capture((YrtMusic.MainForm)form, scenario + "-Files-Wheel", narrow, scenario.EndsWith("-Dark", StringComparison.Ordinal));
        }
    }

    private static void CheckSidebarScroll(Form form, string scenario)
    {
        var viewport = Named<ScrollableControl>(form, "SidebarNavigationScroll");
        if (!viewport.VerticalScroll.Visible || SystemInformation.HighContrast) return;
        var rail = form.Controls.Find("SidebarNavigationScrollRail", true).SingleOrDefault();
        var bar = new NativeScrollBar { Size = Marshal.SizeOf(typeof(NativeScrollBar)) };
        Rectangle nativeBounds;
        Check(scenario + " sidebar paints a themed rail without intercepting native thumb input",
            rail != null && rail.Visible && GetScrollBarInfo(viewport.Handle, -5, ref bar) &&
            rail.RectangleToScreen(rail.ClientRectangle) == (nativeBounds = Rectangle.FromLTRB(bar.Left, bar.Top, bar.Right, bar.Bottom)) &&
            SendMessage(rail.Handle, 0x0084, IntPtr.Zero, PackPoint(new Point(nativeBounds.Left + nativeBounds.Width / 2,
                nativeBounds.Top + (bar.ThumbTop + bar.ThumbBottom) / 2))).ToInt64() == -1);
    }

    private static void CheckSettingsRailPixels(Form form, Bitmap bitmap, string name, bool dark)
    {
        Control rail = form.Controls.Find("SettingsScrollRail", true).FirstOrDefault();
        if (rail == null || !rail.Visible || SystemInformation.HighContrast) return;
        Rectangle range = rail.RectangleToScreen(rail.ClientRectangle);
        range.Offset(-form.Left, -form.Top);
        range = Rectangle.Intersect(new Rectangle(Point.Empty, bitmap.Size), range);
        if (range.Width < 4 || range.Height < 8) return;
        int samples = 0, matching = 0;
        for (int y = range.Top + 4; y < range.Bottom - 4; y += 5)
        {
            Color ink = bitmap.GetPixel(range.Left + 2, y);
            int luminance = (ink.R * 30 + ink.G * 59 + ink.B * 11) / 100;
            samples++;
            if (dark ? luminance < 110 : luminance >= 190) matching++;
        }
        Check(name + " painted scrollbar track follows the application palette", samples > 0 && matching >= samples * .85);
    }

    private static IntPtr PackPoint(Point screen)
    { return new IntPtr(unchecked((ushort)screen.X | ((int)(ushort)screen.Y << 16))); }

    private sealed class TransitionSample
    {
        internal Bitmap Image;
        internal bool[] Ink;
        internal int InkCount, NearWhiteCount;
        internal double Milliseconds;
    }

    private static async Task MeasureSettingsTransition(Form form, Button button, string name, bool dark, Action afterClick = null)
    {
        var page = Named<Control>(form, "SettingsPage");
        var viewport = page.Controls.Find("SettingsScroll", true).FirstOrDefault();
        IntPtr window = form.Handle;
        double scale = GetDpiForWindow(window) / 96d;
        Rectangle area = form.RectangleToClient(page.Parent.RectangleToScreen(page.Parent.ClientRectangle));
        int top = page.Visible && viewport != null
            ? form.PointToClient(viewport.PointToScreen(Point.Empty)).Y
            : area.Top + (int)Math.Round(106 * scale);
        var sampleArea = Rectangle.Intersect(form.ClientRectangle, Rectangle.FromLTRB(
            area.Left + 12, top + 4, area.Right - 42, Math.Min(area.Bottom - 5, top + (int)(310 * scale))));
        if (sampleArea.Width <= 0 || sampleArea.Height <= 0)
        {
            button.PerformClick();
            if (afterClick != null) afterClick();
            return;
        }

        var ready = new TaskCompletionSource<bool>();
        var started = new TaskCompletionSource<long>();
        var sampling = Task.Run(() =>
        {
            var frames = new List<TransitionSample>();
            try
            {
                DwmFlush();
                var before = CopyTransitionFrame(window, sampleArea, dark, -1);
                if (before != null) frames.Add(before);
                ready.SetResult(true);
                long start = started.Task.GetAwaiter().GetResult();
                foreach (int offset in new[] { 0, 16, 32, 50, 75, 105, 145, 200, 280, 400, 550, 700, 820, 880, 930, 980, 1030, 1080, 1130, 1200, 1300, 1450, 1600 })
                {
                    int wait = (int)(offset - Since(start));
                    if (wait > 0) Thread.Sleep(wait);
                    DwmFlush();
                    var frame = CopyTransitionFrame(window, sampleArea, dark, Since(start));
                    if (frame != null) frames.Add(frame);
                }
                return frames;
            }
            catch (Exception error)
            {
                ready.TrySetException(error);
                foreach (var frame in frames) frame.Image.Dispose();
                throw;
            }
        });
        await ready.Task;
        long origin = Stopwatch.GetTimestamp();
        started.SetResult(origin);
        button.PerformClick();
        double handler = Since(origin);
        if (afterClick != null) afterClick();
        var firstUiTurn = new TaskCompletionSource<double>();
        form.BeginInvoke((Action)delegate { firstUiTurn.SetResult(Since(origin)); });
        var rendered = await sampling;
        double firstUiTurnMs = await firstUiTurn.Task;
        try
        {
            var initial = rendered.FirstOrDefault(frame => frame.Milliseconds < 0);
            var settled = rendered.LastOrDefault(frame => frame.Milliseconds >= 200);
            bool useful = initial != null && settled != null && initial.InkCount >= 40 && settled.InkCount >= 40;
            int sparseThreshold = useful ? Math.Max(10, Math.Min(initial.InkCount, settled.InkCount) / 5) : 0;
            var sparse = useful ? rendered.FirstOrDefault(frame => frame.Milliseconds >= 0 && frame.InkCount < sparseThreshold) : null;
            if (sparse != null)
                sparse.Image.Save(Path.Combine(evidence, name + "-transition-sparse.png"), ImageFormat.Png);
            var firstSettled = useful ? rendered.FirstOrDefault(frame => frame.Milliseconds >= 0 && Overlap(frame.Ink, settled.Ink) >= .92) : null;
            SettingsTransitions.Add(new
            {
                route = name,
                dpi = GetDpiForWindow(window),
                clickHandlerMs = handler,
                firstPostedUiTurnMs = firstUiTurnMs,
                nativeFrames = rendered.Count,
                usefulFrames = useful,
                firstSettledInkFrameMs = firstSettled == null ? (double?)null : firstSettled.Milliseconds,
                sparseFrames = useful ? rendered.Count(frame => frame.Milliseconds >= 0 && frame.InkCount < sparseThreshold) : (int?)null,
                darkNearWhiteFractions = dark ? rendered.Select(frame => new { atMs = frame.Milliseconds, nearWhite = (double)frame.NearWhiteCount / frame.Ink.Length }).ToArray() : null,
                frames = rendered.Select(frame => new { atMs = frame.Milliseconds, inkPixelsAtStrideTwo = frame.InkCount }).ToArray(),
                method = "Off-thread native client BitBlt without forced repaint; 2-pixel-stride foreground mask measured inside settings body. Native samples approximate presentation."
            });
        }
        finally { foreach (var frame in rendered) frame.Image.Dispose(); }
    }

    private static TransitionSample CopyTransitionFrame(IntPtr window, Rectangle bounds, bool dark, double ms)
    {
        var bitmap = new Bitmap(bounds.Width, bounds.Height, PixelFormat.Format32bppArgb);
        bool copied;
        using (var graphics = Graphics.FromImage(bitmap))
        {
            IntPtr source = GetDC(window);
            IntPtr destination = graphics.GetHdc();
            try { copied = source != IntPtr.Zero && BitBlt(destination, 0, 0, bounds.Width, bounds.Height, source, bounds.X, bounds.Y, 0x00CC0020); }
            finally
            {
                graphics.ReleaseHdc(destination);
                if (source != IntPtr.Zero) ReleaseDC(window, source);
            }
        }
        if (!copied) { bitmap.Dispose(); return null; }
        var ink = new bool[((bounds.Width + 1) / 2) * ((bounds.Height + 1) / 2)];
        int index = 0, inkCount = 0, nearWhiteCount = 0;
        var pixels = bitmap.LockBits(new Rectangle(Point.Empty, bitmap.Size), ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
        try
        {
            var buffer = new byte[bounds.Width * 4];
            for (int y = 0; y < bounds.Height; y += 2)
            {
                Marshal.Copy(IntPtr.Add(pixels.Scan0, y * pixels.Stride), buffer, 0, buffer.Length);
                for (int x = 0; x < bounds.Width; x += 2)
                {
                    int color = x * 4;
                    int luminance = (buffer[color] * 11 + buffer[color + 1] * 59 + buffer[color + 2] * 30) / 100;
                    bool foreground = dark ? luminance > 125 : luminance < 125;
                    ink[index++] = foreground;
                    if (foreground) inkCount++;
                    if (luminance >= 235) nearWhiteCount++;
                }
            }
        }
        finally { bitmap.UnlockBits(pixels); }
        return new TransitionSample { Image = bitmap, Ink = ink, InkCount = inkCount, NearWhiteCount = nearWhiteCount, Milliseconds = ms };
    }

    private static double Overlap(bool[] first, bool[] second)
    {
        int both = 0, either = 0;
        for (int i = 0; i < first.Length; i++)
        {
            if (first[i] || second[i]) either++;
            if (first[i] && second[i]) both++;
        }
        return either == 0 ? 0 : (double)both / either;
    }

    private static double Since(long timestamp)
    { return (Stopwatch.GetTimestamp() - timestamp) * 1000d / Stopwatch.Frequency; }
}
