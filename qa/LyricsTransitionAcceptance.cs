using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static partial class LyricsTransitionAcceptance
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const int PaintMessage = 0x000f;
    private static readonly List<string> checks = new List<string>();
    private static readonly List<Attempt> attempts = new List<Attempt>();
    private static MainForm window;
    private static Exception failure;
    private static int dpi;
    private static int clientWidth, clientHeight;
    private static PaintWatch page, title, cover, lyricText, library, results;
    private static MusicItem track;

    [DllImport("user32.dll")]
    private static extern bool GetLayeredWindowAttributes(IntPtr window, out uint key, out byte alpha, out uint flags);

    [DllImport("user32.dll")]
    private static extern bool ShowWindow(IntPtr handle, int command);

    [DllImport("user32.dll", EntryPoint = "SendMessageW")]
    private static extern IntPtr SendWindowMessage(IntPtr window, int message, IntPtr first, IntPtr second);

    public sealed class Attempt
    {
        public string route { get; set; }
        public int round { get; set; }
        public double actionReturnMs { get; set; }
        public double firstPostedCallbackMs { get; set; }
        public double firstPagePaintMs { get; set; }
        public double firstTitlePaintMs { get; set; }
        public double firstCoverPaintMs { get; set; }
        public double firstLyricTextPaintMs { get; set; }
        public double firstLibraryPaintMs { get; set; }
        public bool paintedLibraryBeforeLyrics { get; set; }
        public double readableFrameMs { get; set; }
        public double completelyUncoveredFrameMs { get; set; }
        public double lyricTextReadyMs { get; set; }
        public double artworkReadyMs { get; set; }
        public double firstCoverMotionFrameMs { get; set; }
        public double coverMotionSettledMs { get; set; }
        public bool outgoingSnapshot { get; set; }
        public double snapshotClearedMs { get; set; }
    }

    // Observe WM_PAINT after the genuine window procedure returns. Never force a repaint
    // while a measurement is in progress, and ignore WM_PRINT for outgoing snapshots.
    private sealed class PaintWatch : NativeWindow, IDisposable
    {
        private readonly Control control;
        private long started;
        internal double Delay;

        internal PaintWatch(Control control)
        {
            this.control = control;
            control.HandleCreated += Attach;
            control.HandleDestroyed += Detach;
            if (control.IsHandleCreated) Attach(control, EventArgs.Empty);
        }

        internal void Begin(long timestamp)
        {
            started = timestamp;
            Delay = -1;
        }

        private void Attach(object sender, EventArgs args) { AssignHandle(control.Handle); }

        private void Detach(object sender, EventArgs args) { ReleaseHandle(); }

        protected override void WndProc(ref Message message)
        {
            base.WndProc(ref message);
            if (message.Msg == PaintMessage && started != 0 && Delay < 0 && control.Visible)
                Delay = ElapsedSince(started);
        }

        public void Dispose()
        {
            control.HandleCreated -= Attach;
            control.HandleDestroyed -= Detach;
            ReleaseHandle();
        }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        string evidence = Path.GetFullPath(args[0]);
        bool coverMotion = args.Length > 1 && args[1] == "--cover-motion";
        bool nativeSurface = args.Length > 1 && args[1] == "--native-surface";
        string application = typeof(MainForm).Assembly.Location;
        string applicationHash = Hash(application);
        string data = Path.Combine(evidence, "Settings");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.json"),
            "{\"Language\":\"en\",\"Volume\":0,\"ThemeMode\":\"Light\",\"MinimizeOnClose\":true}");
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += delegate(object sender, System.Threading.ThreadExceptionEventArgs e)
            {
                failure = e.Exception;
                Call("RequestExit");
            };
            using (window = new MainForm(data, Path.Combine(evidence, "Downloads")))
            {
                PrepareOfflineHome();
                track = PrepareTrack(data);
                SetField("currentTrack", track);
                window.Shown += async delegate
                {
                    try
                    {
                        if (nativeSurface) await TestNativeSurfaceAsync(evidence);
                        else if (coverMotion) await TestCoverMotionAsync(evidence);
                        else await TestTransitionsAsync();
                    }
                    catch (Exception error) { failure = error; }
                    finally { if (!window.IsDisposed) Call("RequestExit"); }
                };
                Application.Run(window);
            }
        }
        catch (Exception error) { failure = error; }
        string after = Hash(application);
        bool passed = failure == null && applicationHash == after;
        string reportName = nativeSurface ? "LyricsNativeSurfaceAcceptance.json" :
            coverMotion ? "LyricsCoverMotionAcceptance.json" : "LyricsTransitionAcceptance.json";
        File.WriteAllText(Path.Combine(evidence, reportName), new JavaScriptSerializer().Serialize(new
        {
            passed,
            application = Path.GetFileName(application),
            applicationSha256 = applicationHash,
            applicationSha256After = after,
            dpi, scalePercent = dpi * 100 / 96, clientWidth, clientHeight,
            checks, attempts,
            coverMotionAttempts,
            surfaceFrames, paintSamples,
            coverPreviewScope = coverMotion
                ? "The preview is a separate replay rendered at selected fractions by the actual cover sprite and native lyrics controls. No capture calls run during the timed motion."
                : null,
            scope = nativeSurface
                ? "Fresh isolated Windows desktop. Active local playback and the real cover action. BitBlt copies existing native window client pixels at different opening times without PrintWindow or forcing a repaint. The private desktop is never activated. Capture does not include the separate layered animation window."
                : "Fresh isolated Windows desktop. Content timings use completed WM_PAINT messages, with no forced repaint during the measurement. A readable frame includes natural page, title and cover paints and an old outgoing snapshot reaching 12.5 percent opacity. A completely uncovered frame waits for the transition surface to disappear. The first cover motion frame is observed after Win32 publishes its sprite bounds and is reported separately from intentional animation duration. Results are estimates before Windows compositor presentation. The system-taskbar case calls the native OS minimize and restore commands. This private desktop does not contain Explorer.",
            error = failure == null ? null : failure.ToString()
        }));
        return passed ? 0 : 1;
    }

    private static async Task TestTransitionsAsync()
    {
        await Task.Delay(90);
        dpi = window.DeviceDpi;
        clientWidth = window.ClientSize.Width;
        clientHeight = window.ClientSize.Height;

        var action = Field<Button>("lyricsDisplayButton");
        var view = Field<Control>("lyricsPage");
        var heading = Field<Label>("lyricsTitle");
        var image = Field<PictureBox>("lyricsCover");
        var lyrics = Field<RichTextBox>("lyricsText");
        using (page = new PaintWatch(view))
        using (title = new PaintWatch(heading))
        using (cover = new PaintWatch(image))
        using (lyricText = new PaintWatch(lyrics))
        using (library = new PaintWatch(Field<Control>("layout")))
        using (results = new PaintWatch(Field<Control>("results")))
        {
            await MeasureAsync("player-cold-home", 0, action.PerformClick);
            Check(view.Visible && !Field<Control>("navigationSurface").Visible,
                "The lyrics view fills the original workspace");
            await ReturnToLibraryAsync("Home", Field<Control>("homeView"));

            Call("ShowLibraryPage", "Search");
            for (int round = 1; round <= 5; ++round)
            {
                await SettleAsync();
                await MeasureAsync("player-warm-search", round, action.PerformClick);
                await ReturnToLibraryAsync("Search", Field<Control>("layout"));
            }

            action.PerformClick();
            await WaitForContentAsync();
            for (int round = 1; round <= 3; ++round)
            {
                ShowWindow(window.Handle, 6);
                Check(window.WindowState == FormWindowState.Minimized, "The taskbar minimize command hides the window");
                await SettleAsync();
                await MeasureAsync("taskbar-restore-lyrics", round,
                    delegate { ShowWindow(window.Handle, 9); }, true);
                Check(window.WindowState != FormWindowState.Minimized, "The native restore command returns the window to its normal state");
            }

            var openFromTray = Field<ToolStripMenuItem>("trayOpen");
            var lyricsFromTray = Field<ToolStripMenuItem>("trayLyrics");
            for (int round = 1; round <= 3; ++round)
            {
                window.Close();
                Check(!window.Visible && !window.IsDisposed, "Closing with tray enabled keeps playback alive");
                await SettleAsync();
                await MeasureAsync("tray-restore-lyrics", round, openFromTray.PerformClick, true);
                await ReturnToLibraryAsync("Search", Field<Control>("layout"));

                window.Close();
                Check(!window.Visible && !window.IsDisposed, "The hidden window can also open lyrics from the tray menu");
                await SettleAsync();
                await MeasureAsync("tray-open-lyrics", round, lyricsFromTray.PerformClick);
            }

            await ReturnToLibraryAsync("Search", Field<Control>("layout"));
            Call("ShowSettingsPage", Field<object>("settingsSection"));
            await SettleAsync();
            await MeasureAsync("player-open-from-settings", 1, action.PerformClick);
            Check(Field<Control>("lyricsClose").Focused, "Opening lyrics transfers keyboard focus to Return");
            await ReturnToLibraryAsync("Settings", Field<Control>("settingsPage"));

            Call("ShowLibraryPage", "Search");
            action.PerformClick();
            Click(Field<Control>("lyricsClose"));
            action.PerformClick();
            await WaitForContentAsync();
            Check(view.Visible && !Field<Control>("navigationSurface").Visible,
                "Rapid open and return still show the current track");
            Call("ShowLibraryPage", "Favorites");
            Check(!view.Visible && Field<Control>("navigationSurface").Visible,
                "Navigation cancels an in-progress lyrics opening");
        }
    }

    private static async Task MeasureAsync(string route, int round, Action launch, bool mayReuseSurface = false)
    {
        var sample = new Attempt {
            route = route, round = round, firstCoverMotionFrameMs = -1, coverMotionSettledMs = -1,
        };
        attempts.Add(sample);
        var lyrics = Field<RichTextBox>("lyricsText");
        var image = Field<PictureBox>("lyricsCover");
        var heading = Field<Label>("lyricsTitle");
        double callback = -1, lyricReady = -1, artReady = -1, snapshotClear = -1, snapshotGone = -1;
        long start = Stopwatch.GetTimestamp();
        page.Begin(start);
        title.Begin(start);
        cover.Begin(start);
        lyricText.Begin(start);
        library.Begin(start);
        results.Begin(start);
        launch();
        sample.actionReturnMs = ElapsedSince(start);
        sample.outgoingSnapshot = SnapshotOpacity() >= 0;
        window.BeginInvoke(new Action(delegate { callback = ElapsedSince(start); }));
        long observationStart = Stopwatch.GetTimestamp();
        while (ElapsedSince(observationStart) < (mayReuseSurface ? 500 : 3000))
        {
            object motion = ActiveCoverMotion();
            if (motion != null && sample.firstCoverMotionFrameMs < 0 && MotionMember<int>(motion, "FrameCount") > 0)
                sample.firstCoverMotionFrameMs = ElapsedSince(start);
            if (motion == null && sample.firstCoverMotionFrameMs >= 0 && sample.coverMotionSettledMs < 0)
                sample.coverMotionSettledMs = ElapsedSince(start);
            int opacity = SnapshotOpacity();
            if (snapshotClear < 0 && opacity < 32) snapshotClear = ElapsedSince(start);
            if (snapshotGone < 0 && opacity < 0) snapshotGone = ElapsedSince(start);
            if (lyricReady < 0 && lyrics.Visible && lyrics.Text.Contains("Fixture line 45"))
                lyricReady = ElapsedSince(start);
            if (artReady < 0 && HasFixtureArtwork(image)) artReady = ElapsedSince(start);
            if (page.Delay >= 0 && title.Delay >= 0 && cover.Delay >= 0 && lyricText.Delay >= 0 &&
                snapshotGone >= 0 && callback >= 0 && lyricReady >= 0 && artReady >= 0 && motion == null) break;
            await Task.Delay(12);
        }
        sample.firstPostedCallbackMs = callback;
        sample.firstPagePaintMs = page.Delay;
        sample.firstTitlePaintMs = title.Delay;
        sample.firstCoverPaintMs = cover.Delay;
        sample.firstLyricTextPaintMs = lyricText.Delay;
        sample.firstLibraryPaintMs = MinObserved(library.Delay, results.Delay);
        sample.paintedLibraryBeforeLyrics = sample.firstLibraryPaintMs >= 0 &&
            (page.Delay < 0 || sample.firstLibraryPaintMs < page.Delay);
        sample.snapshotClearedMs = snapshotClear;
        bool observedFrame = page.Delay >= 0 && title.Delay >= 0 && cover.Delay >= 0;
        sample.readableFrameMs = observedFrame ? new[] { page.Delay, title.Delay, cover.Delay, snapshotClear }.Max() : -1;
        sample.completelyUncoveredFrameMs = observedFrame
            ? new[] { page.Delay, title.Delay, cover.Delay, snapshotGone, sample.coverMotionSettledMs }.Max() : -1;
        sample.lyricTextReadyMs = lyricReady;
        sample.artworkReadyMs = artReady;
        Check((mayReuseSurface || observedFrame) && callback >= 0 && snapshotGone >= 0 && window.Visible &&
            Field<Control>("lyricsPage").Visible,
            "The lyrics surface is visible and the UI accepts a posted message on " + route + " round " + round +
            " [" + page.Delay + ", " + title.Delay + ", " + cover.Delay + ", " + callback + ", " + snapshotClear + "]");
        Check(heading.Text == track.Title && lyricReady >= 0 && (mayReuseSurface || lyricText.Delay >= 0) && artReady >= 0,
            "The current artwork and timed lyrics finish on " + route + " round " + round);
    }

    private static double MinObserved(double first, double second)
    {
        if (first < 0) return second;
        if (second < 0) return first;
        return Math.Min(first, second);
    }

    private static int SnapshotOpacity()
    {
        FieldInfo previousTransition = typeof(MainForm).GetField("lyricsTransition", Private);
        Control snapshot = previousTransition == null ? null : previousTransition.GetValue(window) as Control;
        if (snapshot == null || snapshot.IsDisposed || !snapshot.IsHandleCreated) return -1;
        uint key, flags;
        byte alpha;
        return GetLayeredWindowAttributes(snapshot.Handle, out key, out alpha, out flags) && (flags & 2) != 0
            ? (int)alpha : -1;
    }

    private static async Task SettleAsync()
    {
        for (int poll = 0; poll < 65 && (SnapshotOpacity() >= 0 || ActiveCoverMotion() != null); ++poll)
            await Task.Delay(12);
        await Task.Delay(40);
    }

    private static async Task ReturnToLibraryAsync(string route, Control target)
    {
        var close = Field<Control>("lyricsClose");
        SendWindowMessage(close.Handle, 0x0100, new IntPtr((int)Keys.Enter), new IntPtr(1));
        Check(!Field<Control>("lyricsPage").Visible && target.Visible,
            "Enter on the lyrics return button restores " + route);
        await SettleAsync();
    }

    private static async Task WaitForContentAsync()
    {
        var lyrics = Field<RichTextBox>("lyricsText");
        for (int poll = 0; poll < 80 && (!lyrics.Visible || !lyrics.Text.Contains("Fixture line 45")); ++poll)
            await Task.Delay(12);
        Check(lyrics.Visible && lyrics.Text.Contains("Fixture line 45"), "The current timed lyrics reload");
        await SettleAsync();
    }

    private static bool HasFixtureArtwork(PictureBox picture)
    {
        return picture.Image != null && picture.Image.Width == 512 && picture.Image.Height == 512;
    }

    private static void PrepareOfflineHome()
    {
        Assembly assembly = typeof(MainForm).Assembly;
        Type entry = assembly.GetType("YrtMusic.GequhaiHomeEntry", true);
        Type link = assembly.GetType("YrtMusic.GequhaiHomeLink", true);
        Type snapshot = assembly.GetType("YrtMusic.GequhaiHomeSnapshot", true);
        Array latest = Array.CreateInstance(entry, 20), popular = Array.CreateInstance(entry, 10), artists = Array.CreateInstance(entry, 10);
        foreach (Array section in new[] { latest, popular, artists })
            for (int i = 0; i < section.Length; ++i)
            {
                string label = "Fixture ranking " + (i + 1);
                section.SetValue(Activator.CreateInstance(entry, Private, null, new object[] { label, label, (int?)(i + 1) }, null), i);
            }
        Array links = Array.CreateInstance(link, 0);
        Call("ApplyHomeSnapshot", Activator.CreateInstance(snapshot, Private, null,
            new object[] { latest, popular, artists, links, links }, null));
    }

    private static MusicItem PrepareTrack(string data)
    {
        const string address = "https://www.gequhai.com/covers/acceptance.jpg";
        string path = Path.Combine(data, "Fixture source.wav");
        using (var wave = new BinaryWriter(File.Create(path), Encoding.ASCII))
        {
            wave.Write(Encoding.ASCII.GetBytes("RIFF"));
            wave.Write(36 + 16000);
            wave.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            wave.Write(16);
            wave.Write((short)1);
            wave.Write((short)1);
            wave.Write(8000);
            wave.Write(16000);
            wave.Write((short)2);
            wave.Write((short)16);
            wave.Write(Encoding.ASCII.GetBytes("data"));
            wave.Write(16000);
            wave.Write(new byte[16000]);
        }
        File.WriteAllLines(Path.ChangeExtension(path, ".lrc"), Enumerable.Range(0, 45).Select(i =>
            "[00:" + i.ToString("00") + ".00]Fixture line " + (i + 1) + " with a second phrase"), Encoding.UTF8);

        var item = new MusicItem
        {
            Title = "Single cover and lyric timing fixture", Artist = "Acceptance",
            SourceId = "1234", ProviderId = "gequhai", SourcePage = "https://www.gequhai.com/play/1234",
            FilePath = path, ArtworkUrl = address
        };
        Type entry = typeof(MainForm).GetNestedType("ArtworkEntry", BindingFlags.NonPublic);
        object fixture = Activator.CreateInstance(entry, true);
        var art = new Bitmap(512, 512);
        using (Graphics graphics = Graphics.FromImage(art))
        using (var background = new LinearGradientBrush(new Rectangle(0, 0, 512, 512),
            Color.FromArgb(24, 39, 54), Color.FromArgb(43, 115, 120), 80f))
        using (var sun = new SolidBrush(Color.FromArgb(225, 178, 106)))
        {
            graphics.FillRectangle(background, 0, 0, 512, 512);
            graphics.FillEllipse(sun, 329, 72, 102, 102);
        }
        entry.GetField("Image").SetValue(fixture, art);
        entry.GetField("LastUsedUtc").SetValue(fixture, DateTime.UtcNow);
        Field<IDictionary>("trackArtworkCache").Add(address, fixture);
        return item;
    }

    private static double ElapsedSince(long timestamp)
    {
        return Math.Round((Stopwatch.GetTimestamp() - timestamp) * 1000.0 / Stopwatch.Frequency, 2);
    }

    private static void Click(Control control)
    {
        typeof(Control).GetMethod("OnClick", Private).Invoke(control, new object[] { EventArgs.Empty });
    }

    private static T Field<T>(string name) { return (T)typeof(MainForm).GetField(name, Private).GetValue(window); }

    private static void SetField(string name, object value) { typeof(MainForm).GetField(name, Private).SetValue(window, value); }

    private static object Call(string name, params object[] args) { return typeof(MainForm).GetMethod(name, Private).Invoke(window, args); }

    private static string Hash(string path)
    {
        using (SHA256 hash = SHA256.Create())
        using (FileStream stream = File.OpenRead(path))
            return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
    }

    private static void Check(bool passed, string text)
    {
        if (!passed) throw new InvalidOperationException(text);
        checks.Add(text);
    }
}
