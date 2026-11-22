using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;
using YrtMusic;

internal static partial class LyricsTransitionAcceptance
{
    [DllImport("user32.dll")] private static extern IntPtr GetDC(IntPtr handle);
    [DllImport("user32.dll")] private static extern int ReleaseDC(IntPtr handle, IntPtr source);
    [DllImport("gdi32.dll")] private static extern bool BitBlt(IntPtr destination, int x, int y, int width, int height,
        IntPtr source, int sourceX, int sourceY, uint operation);
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();

    private static readonly List<SurfaceFrame> surfaceFrames = new List<SurfaceFrame>();
    private static readonly List<SurfacePaint> paintSamples = new List<SurfacePaint>();

    private sealed class SurfaceFrame
    {
        public double ms { get; set; }
        public string route { get; set; }
        public bool copyWorked { get; set; }
        public bool lyricsBackgroundVisible { get; set; }
        public Dictionary<string, int> colors { get; set; }
        public Dictionary<string, int> boxGraySamples { get; set; }
        public int footerLightStripWidth { get; set; }
    }

    private sealed class SurfacePaint
    {
        public string route { get; set; }
        public string control { get; set; }
        public string message { get; set; }
        public double ms { get; set; }
        public int centerRgb { get; set; }
    }

    private sealed class SurfaceWatch : NativeWindow, IDisposable
    {
        private readonly Control control;
        private readonly string route;
        private readonly long start;

        internal SurfaceWatch(Control control, string route, long start)
        {
            this.control = control;
            this.route = route;
            this.start = start;
            if (control.IsHandleCreated) AssignHandle(control.Handle);
            else control.HandleCreated += AttachToNativeHandle;
        }

        private void AttachToNativeHandle(object sender, EventArgs args)
        {
            AssignHandle(control.Handle);
        }

        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            if ((message.Msg == 0x000f || message.Msg == 0x0014) && control.Visible
                && control.ClientSize.Width > 3 && control.ClientSize.Height > 3 && paintSamples.Count < 1200)
            {
                IntPtr source = GetDC(Handle);
                if (source == IntPtr.Zero) return;
                try
                {
                    uint pixel = GetPixel(source, control.ClientSize.Width / 2, control.ClientSize.Height / 2);
                    paintSamples.Add(new SurfacePaint
                    {
                        route = route,
                        control = control.Name,
                        message = message.Msg == 0x000f ? "WM_PAINT" : "WM_ERASEBKGND",
                        ms = ElapsedSince(start),
                        centerRgb = pixel == UInt32.MaxValue ? -1 :
                            (int)(((pixel & 255) << 16) | (pixel & 65280) | ((pixel >> 16) & 255)),
                    });
                }
                finally { ReleaseDC(Handle, source); }
            }
        }

        public void Dispose()
        {
            control.HandleCreated -= AttachToNativeHandle;
            ReleaseHandle();
        }
    }

    [DllImport("gdi32.dll")] private static extern uint GetPixel(IntPtr source, int x, int y);

    private static void PrepareAudiblePlaybackFixture()
    {
        const int sampleRate = 16000;
        const int seconds = 45;
        const short alignment = 2;
        int size = sampleRate * seconds * alignment;
        using (var wave = new BinaryWriter(File.Create(track.FilePath), Encoding.ASCII))
        {
            wave.Write(Encoding.ASCII.GetBytes("RIFF"));
            wave.Write(36 + size);
            wave.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            wave.Write(16);
            wave.Write((short)1);
            wave.Write((short)1);
            wave.Write(sampleRate);
            wave.Write(sampleRate * alignment);
            wave.Write(alignment);
            wave.Write((short)16);
            wave.Write(Encoding.ASCII.GetBytes("data"));
            wave.Write(size);
            for (int i = 0; i < sampleRate * seconds; ++i)
                wave.Write((short)(Math.Sin(i * 2 * Math.PI * 195 / sampleRate) * 900));
        }
        track.ProviderId = "local";
    }

    private static async Task TestNativeSurfaceAsync(string evidence)
    {
        await Task.Delay(140);
        dpi = window.DeviceDpi;
        clientWidth = window.ClientSize.Width;
        clientHeight = window.ClientSize.Height;
        var small = Field<PictureBox>("playerCover");
        PrepareAudiblePlaybackFixture();
        var playback = (Task<string>)Call("PlayLibraryFileAsync", track, track.FilePath);
        string error = await playback;
        if (!String.IsNullOrEmpty(error)) throw new InvalidOperationException("Local audio fixture playback failed. " + error);
        Check(true, "The local audio fixture opened");
        var started = Stopwatch.StartNew();
        while ((Field<PlaybackSnapshot>("playback") == null || Field<PlaybackSnapshot>("playback").State != "Playing")
            && started.ElapsedMilliseconds < 3500)
            await Task.Delay(50);
        Check(Field<PlaybackSnapshot>("playback") != null && Field<PlaybackSnapshot>("playback").State == "Playing",
            "Native audio playback is active when the cover is clicked");
        Call("UpdateNowPlayingArtwork", small, track);

        Rectangle initial = window.Bounds;
        await CaptureSurfaceRouteAsync(evidence, "regular", small);
        Call("HideLyricsDisplay");
        await Task.Delay(140);
        int width = Math.Max(window.MinimumSize.Width + 10, Math.Min(window.Width - 100, 1375));
        window.SetBounds(initial.X, initial.Y, width, Math.Min(initial.Height, 1076));
        await Task.Delay(180);
        await CaptureSurfaceRouteAsync(evidence, "narrow", small);
        Call("HideLyricsDisplay");
        await Task.Delay(140);
        File.Delete(Path.ChangeExtension(track.FilePath, ".lrc"));
        SetField("lyricsDisplayKey", null);
        await CaptureSurfaceRouteAsync(evidence, "no-lyrics", small);

        var captures = surfaceFrames.Where(frame => frame.copyWorked).ToArray();
        foreach (string route in new[] { "regular", "narrow", "no-lyrics" })
        {
            var routeFrames = captures.Where(frame => frame.route == route).ToArray();
            Check(routeFrames.Any(frame => frame.ms < 170) && routeFrames.Any(frame => frame.ms >= 600),
                route + " has captured native client pixels during opening and after the cover animation");
            Check(routeFrames.Any(frame => frame.lyricsBackgroundVisible) && routeFrames.Last().lyricsBackgroundVisible,
                route + " shows the dark lyrics background in the native client pixels");
        }
        var onPage = captures.Where(frame => frame.lyricsBackgroundVisible).ToArray();
        var gray = onPage.Where(frame =>
            frame.boxGraySamples.Any(section => section.Value >= 7)).ToArray();
        var footer = onPage.Where(frame => frame.footerLightStripWidth >= 30).ToArray();
        string footerEvidence = String.Join(", ", footer.Select(frame => frame.route + " " + frame.ms + " ms (" +
            frame.footerLightStripWidth + " px)"));
        Check(gray.Length == 0, "No WinForms #F0F0F0 blocks cover the stage, song headings, artwork gutter, or return control. " +
            String.Join(", ", gray.Select(frame => frame.route + " " + frame.ms + " ms " +
                String.Join(" / ", frame.boxGraySamples.Where(section => section.Value >= 7).Select(section => section.Key)))) +
            (footerEvidence.Length == 0 ? "" : " Stale footer strips: " + footerEvidence));
        Check(footer.Length == 0, "No light-theme #F5F5F5 strips remain in the lyrics player's transport. " + footerEvidence);
    }

    private static async Task CaptureSurfaceRouteAsync(string evidence, string route, PictureBox small)
    {
        Rectangle viewport = window.RectangleToScreen(window.ClientRectangle);
        var page = Field<Control>("lyricsPage");
        var art = Field<PictureBox>("lyricsCover");
        var lyrics = Field<Control>("lyricsStage");
        var chevron = Field<Control>("lyricsClose");
        var footer = Field<Control>("playerHost");
        var title = Field<Control>("lyricsTitle");
        var controls = new[] { page, lyrics, chevron, footer, Field<Control>("playerTransport"), art,
            title, title.Parent, Field<Control>("lyricsArtist"), art.Parent };
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var start = new TaskCompletionSource<long>(TaskCreationOptions.RunContinuationsAsynchronously);
        var layout = new TaskCompletionSource<KeyValuePair<string, Rectangle>[]>(TaskCreationOptions.RunContinuationsAsynchronously);
        var offsets = new[] { 35, 70, 105, 140, 175, 220, 265, 320, 380, 470, 650, 970 };
        IntPtr sourceWindow = window.Handle;
        var captureTask = Task.Run(() => ReadSurfaceFrames(evidence, route, sourceWindow, viewport,
            offsets, ready, start.Task, layout.Task));
        var native = new List<SurfaceWatch>();
        try
        {
            await ready.Task;
            long started = Stopwatch.GetTimestamp();
            foreach (var control in controls) native.Add(new SurfaceWatch(control, route, started));
            start.SetResult(started);
            Click(small);
            var areas = controls.Select(control => new KeyValuePair<string, Rectangle>(
                control.Name, control.RectangleToScreen(control.ClientRectangle))).ToArray();
            layout.SetResult(areas);
            Check(page.Visible, route + " shows the lyrics workspace after using the real cover action");
            var captured = await captureTask;
            surfaceFrames.AddRange(captured);
            Check(page.Visible && footer.Visible && chevron.Visible,
                route + " retains the native lyrics workspace, return control and footer");
            var lyricsText = Field<RichTextBox>("lyricsText");
            var status = Field<Label>("lyricsStatus");
            Check(route == "no-lyrics" ? status.Visible && status.Text.Length != 0 :
                lyricsText.Visible && lyricsText.Text.Contains("Fixture line"),
                route + " displays usable lyrics or a visible empty-state message");
        }
        finally
        {
            start.TrySetCanceled();
            layout.TrySetCanceled();
            foreach (var watch in native) watch.Dispose();
        }
    }

    private static List<SurfaceFrame> ReadSurfaceFrames(string evidence, string route, IntPtr sourceWindow,
        Rectangle viewport, int[] offsets, TaskCompletionSource<bool> ready, Task<long> startSignal,
        Task<KeyValuePair<string, Rectangle>[]> layout)
    {
        var output = new List<SurfaceFrame>();
        var bitmaps = new Bitmap[offsets.Length];
        try
        {
            for (int i = 0; i < bitmaps.Length; i++)
                bitmaps[i] = new Bitmap(viewport.Width, viewport.Height, PixelFormat.Format24bppRgb);
            ready.SetResult(true);
            long start = startSignal.GetAwaiter().GetResult();
            for (int i = 0; i < offsets.Length; i++)
            {
                int wait = (int)(offsets[i] - ElapsedSince(start));
                if (wait > 0) System.Threading.Thread.Sleep(wait);
                DwmFlush();
                Bitmap bitmap = bitmaps[i];
                bool copied = false;
                using (var graphics = Graphics.FromImage(bitmap))
                {
                    IntPtr source = GetDC(sourceWindow);
                    IntPtr target = graphics.GetHdc();
                    try
                    {
                        if (source != IntPtr.Zero)
                            copied = BitBlt(target, 0, 0, viewport.Width, viewport.Height, source, 0, 0, 0xcc0020u);
                    }
                    finally
                    {
                        graphics.ReleaseHdc(target);
                        if (source != IntPtr.Zero) ReleaseDC(sourceWindow, source);
                    }
                }
                output.Add(new SurfaceFrame
                {
                    route = route, ms = ElapsedSince(start), copyWorked = copied,
                    colors = new Dictionary<string, int>(), boxGraySamples = new Dictionary<string, int>(),
                });
            }
            var areas = layout.GetAwaiter().GetResult();
            for (int i = 0; i < output.Count; i++)
            {
                var frame = output[i];
                Bitmap bitmap = bitmaps[i];
                foreach (var area in areas)
                {
                    Rectangle bounds = area.Value;
                    bounds.Offset(-viewport.X, -viewport.Y);
                    frame.colors[area.Key] = ReadRgb(bitmap, bounds.Left + bounds.Width / 2, bounds.Top + bounds.Height / 2);
                    if (area.Key == "LyricsDisplayPage")
                    {
                        int upper = ReadRgb(bitmap, bounds.Left + bounds.Width / 2, bounds.Top + Math.Max(1, bounds.Height / 20));
                        frame.lyricsBackgroundVisible = upper >= 0 && upper != 0 && upper < 0x484848;
                    }
                    if (area.Key == "LyricsDisplayStage" || area.Key == "CloseLyricsDisplay" || area.Key == "LyricsArtworkHost" ||
                        area.Key == "LyricsDisplayTitle" || area.Key == "LyricsDisplayArtist")
                        frame.boxGraySamples[area.Key] = CountBoxGray(bitmap, bounds, area.Key == "LyricsArtworkHost");
                    if (area.Key == "PlayerTransport") frame.footerLightStripWidth = FindLightFooterStrip(bitmap, bounds);
                }
                if (output[i].copyWorked)
                    bitmaps[i].Save(Path.Combine(evidence, route + "-window-" + i.ToString("00") + ".png"), ImageFormat.Png);
            }
        }
        catch (Exception error)
        {
            ready.TrySetException(error);
            throw;
        }
        finally { foreach (Bitmap bitmap in bitmaps) if (bitmap != null) bitmap.Dispose(); }
        return output;
    }

    private static int CountBoxGray(Bitmap bitmap, Rectangle bounds, bool sampleArtworkGutter)
    {
        int count = 0;
        if (bounds.Width <= 10 || bounds.Height <= 10) return count;
        foreach (int row in new[] { 2, 5, 8 })
        foreach (int column in sampleArtworkGutter ? new[] { 1, 2, 9 } : new[] { 2, 5, 8 })
        {
            int x = bounds.Left + bounds.Width * column / 10;
            int y = bounds.Top + bounds.Height * row / 10;
            if (ReadRgb(bitmap, x, y) == 0xf0f0f0) count++;
        }
        return count;
    }

    private static int FindLightFooterStrip(Bitmap bitmap, Rectangle bounds)
    {
        int longest = 0;
        // The transport rectangle leaves out the cover, song labels and volume controls.
        for (int row = 1; row < 10; row++)
        {
            int y = bounds.Top + bounds.Height * row / 10;
            int run = 0;
            for (int x = bounds.Left; x < bounds.Right; x += 3)
            {
                run = ReadRgb(bitmap, x, y) == 0xf5f5f5 ? run + 3 : 0;
                longest = Math.Max(longest, run);
            }
        }
        return longest;
    }

    private static int ReadRgb(Bitmap bitmap, int x, int y)
    {
        return x < 0 || y < 0 || x >= bitmap.Width || y >= bitmap.Height
            ? -1 : (bitmap.GetPixel(x, y).ToArgb() & 0xffffff);
    }
}
