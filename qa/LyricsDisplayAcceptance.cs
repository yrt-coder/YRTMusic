// YRT-GPT. Verify the lyric reader and the real Windows lyric workspace with synthetic lyrics.
using System;
using System.Collections.Generic;
using System.Collections;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName=".NET Framework 4.8")]

internal static class LyricsDisplayAcceptance
{
    private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags AssemblyStatic = BindingFlags.Static | BindingFlags.NonPublic;
    private static readonly List<string> checks = new List<string>();
    private static MainForm form;
    private static string output;
    private static Exception failure;
    private static int dpi;
    private static readonly List<double> openMilliseconds = new List<double>();
    private static readonly List<object> centeredCueGeometry = new List<object>();

    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr device, uint flags);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern IntPtr SendMessage(IntPtr window, uint message, IntPtr param, IntPtr position);
    [DllImport("user32.dll", EntryPoint = "SendMessageW")] private static extern IntPtr SendScroll(IntPtr window, uint message, IntPtr unused, ref Point point);
    [DllImport("user32.dll", EntryPoint = "SystemParametersInfoW")] private static extern bool ReadWindowsSetting(uint action, uint parameter, out int result, uint flags);

    [STAThread]
    private static int Main(string[] args)
    {
        output = Path.GetFullPath(args[0]);
        string application = typeof(MainForm).Assembly.Location;
        string applicationHash = Hash(application);
        var json = new JavaScriptSerializer();
        try
        {
            TestTimeline();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
            {
                if (failure == null) failure = e.Exception;
                Call("RequestExit");
            };
            string data = Path.Combine(output, "Data");
            Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, "settings.json"),
                json.Serialize(new { Language = "en", Volume = 0, CacheDirectory = Path.Combine(output, "Cache") }));
            using (form = new MainForm(data, Path.Combine(output, "Downloads")))
            {
                form.ShowInTaskbar = false;
                form.Opacity = 0;
                form.Shown += async delegate
                {
                    try { await TestWorkspaceAsync(); }
                    catch (Exception error) { failure = error; }
                    finally { if (!form.IsDisposed) Call("RequestExit"); }
                };
                Application.Run(form);
            }
        }
        catch (Exception error) { failure = error; }
        string after = Hash(application);
        bool passed = failure == null && applicationHash == after;
        File.WriteAllText(Path.Combine(output, "LyricsDisplayAcceptance.json"), json.Serialize(new
        {
            schemaVersion = 1, applicationVersion = typeof(MainForm).Assembly.GetName().Version.ToString(),
            applicationSha256 = applicationHash, applicationSha256After = after, executionScope = "WindowsHostOffscreen",
            fixtureOnly = true, windowDpi = dpi, displayScalePercent = dpi * 100.0 / 96, passed = passed, error = failure == null ? null : failure.ToString(),
            checks = checks, openWithPaintMilliseconds = openMilliseconds, centeredCueGeometry,
            checkedAtUtc = DateTime.UtcNow.ToString("o")
        }));
        Console.WriteLine("Lyrics display: " + checks.Count + " checks, passed: " + passed);
        if (failure != null) Console.Error.WriteLine(failure);
        return passed ? 0 : 1;
    }

    private static void TestTimeline()
    {
        Type timelineType = typeof(MainForm).Assembly.GetType("YrtMusic.LyricsTimeline", true);
        MethodInfo parse = timelineType.GetMethod("Parse", AssemblyStatic);
        object timeline = parse.Invoke(null, new object[] {
            "[ar:Fixture]\n[00:09.125][00:03.02]Three or nine\n[00:03.020]Translation\n[00:04:500]Four\n[offset:+50]\nUntimed tail", "lrc" });
        Check(timeline != null && Cue(timeline, 3.069) == -1 && Cue(timeline, 3.071) == 0 &&
            Cue(timeline, 4.551) == 1 && Cue(timeline, 9.176) == 2, "LRC times sort and retain fractions, shared timestamps and global offset");
        string text = (string)timelineType.GetProperty("Text", Private).GetValue(timeline, null);
        Check(text == "Three or nine\nTranslation\n\nFour\n\nThree or nine\n\nUntimed tail",
            "LRC metadata stays out of the displayed text and different translations are kept");
        object plain = parse.Invoke(null, new object[] { "[00:04.00]A literal TXT line", "txt" });
        Check(Cue(plain, 5) == -1, "Plain TXT never acquires timing from its text");
        string repeated = String.Concat(Enumerable.Repeat("[00:00.00]", 3000)) + new string('a', 9000);
        Check(parse.Invoke(null, new object[] { repeated, "lrc" }) == null, "Repeated timestamp lines cannot multiply display text beyond the size limit");
    }

    private static async Task TestWorkspaceAsync()
    {
        Button open = Field<Button>("lyricsDisplayButton");
        Control page = Field<Control>("lyricsPage");
        RichTextBox lyrics = Field<RichTextBox>("lyricsText");
        Label status = Field<Label>("lyricsStatus");
        Label title = Field<Label>("lyricsTitle");
        string content = String.Join("\n", Enumerable.Range(1, 20).Select(i =>
            "[00:" + i.ToString("00") + ".00]Fixture line " + i +
            (i == 1 ? "  字幕测试行。用于检查窗口内自动换行。" : "")));
        MusicItem first = LocalFixture("Timed fixture", "lrc", content, Encoding.Unicode);
        SetField("currentTrack", first);
        open.PerformClick();
        Check(await Until(() => lyrics.Visible && lyrics.Text.Contains("Fixture line 20")),
            "Bottom lyrics button opens the main workspace and loads same-name local UTF-16 LRC");
        for (int attempt = 0; attempt < 6; attempt++)
        {
            Call("HideLyricsDisplay");
            await Task.Delay(15);
            var elapsed = Stopwatch.StartNew();
            open.PerformClick();
            page.Update();
            openMilliseconds.Add(Math.Round(elapsed.Elapsed.TotalMilliseconds, 2));
            Check(page.Visible, "The page becomes visible in the initiating click on repeat " + (attempt + 1));
        }
        var coverSurface = Field<PictureBox>("lyricsCover");
        Check(page.Region == null && coverSurface.Region == null && !Field<Control>("navigationSurface").Visible &&
            !Field<Control>("workspaceTopBar").Visible, "The immersive lyrics page and cover have square edges and use the full workspace");
        Check(openMilliseconds.OrderBy(value => value).ElementAt(3) < 150,
            "Median open plus first native repaint stays below 150 ms in the local fixture");
        Check(await Until(() => lyrics.Visible && lyrics.Text.Contains("Fixture line 20")),
            "Opening and closing the page repeatedly restores the correct lyric sidecar");
        Check(page.Visible && title.Text == first.Title && Field<PictureBox>("lyricsCover").Image != null &&
            !Field<Control>("layout").Visible, "Display includes track heading, cover placeholder and an in-window lyric area");
        int firstPosition = lyrics.GetPositionFromCharIndex(0).Y;
        SendMessage(lyrics.Handle, 0x020A, new IntPtr((-120 & 0xffff) << 16), IntPtr.Zero);
        Check(lyrics.GetPositionFromCharIndex(0).Y < firstPosition, "Wheel scroll remains available with the native scrollbar hidden");
        SeekFixture(15.3);
        Check(String.Equals(lyrics.Text, lyrics.Text.Replace("\r", ""), StringComparison.Ordinal) &&
            SelectedColor(lyrics, "Fixture line 15") == Field<Color>("lyricsActive") &&
            SelectedColor(lyrics, "Fixture line 14") == Field<Color>("lyricsMuted"),
            "Only the cue at the current playback position is highlighted");
        SeekFixture(1.2);
        Check(SelectedColor(lyrics, "Fixture line 1") == Field<Color>("lyricsActive") &&
            SelectedColor(lyrics, "Fixture line 15") == Field<Color>("lyricsMuted"),
            "Backward seek changes the highlight and restores the old cue");
        SeekFixture(0.25);
        Check(Field<int>("highlightedLyric") == -1, "Seeking earlier than the first cue clears the highlight");
        await CheckTimedScrolling(lyrics);
        CheckBrowseTimestamp(lyrics);
        Call("HideLyricsDisplay");
        string replacement = content.Replace("[00:20.00]Fixture line 20", "[00:21.00]Fixture line 20 (updated)");
        File.WriteAllText(Path.ChangeExtension(first.FilePath, "lrc"), replacement, Encoding.Unicode);
        open.PerformClick();
        Check(lyrics.Visible && lyrics.Text.Contains("Fixture line 20") && !lyrics.Text.Contains("(updated)"),
            "Reopening a ready lyric keeps its current text visible in the initiating click");
        Check(await Until(() => lyrics.Visible && lyrics.Text.Contains("Fixture line 20 (updated)")),
            "Reopening revalidates and displays the same song's updated local sidecar");
        File.WriteAllText(Path.ChangeExtension(first.FilePath, "lrc"), content, Encoding.Unicode);
        await CheckHoverTimestampAsync(lyrics);
        await CheckOpeningLyricContrastAsync(lyrics);

        MusicItem ignored = LocalFixture("Superseded fixture", "lrc", "[00:02]Unwanted stale line", Encoding.UTF8);
        MusicItem plain = LocalFixture("Plain fixture", "txt", "Plain line one\nPlain line two", Encoding.UTF8);
        Call("BeginLyricsDisplayRequest", ignored);
        SetField("currentTrack", plain);
        Call("BeginLyricsDisplayRequest", plain);
        Check(await Until(() => lyrics.Visible && lyrics.Text == "Plain line one\nPlain line two"),
            "Rapid track changes ignore a superseded request and show the current TXT");
        SeekFixture(19.0);
        Check(Field<int>("highlightedLyric") == -1 && SelectedColor(lyrics, "Plain line two") == Field<Color>("lyricsForeground"),
            "Untimed text stays readable without playback highlighting");
        MoveOverLyric(lyrics, "Plain line two");
        Check(!Field<Label>("lyricsHoverTime").Visible && lyrics.Cursor == Cursors.Default,
            "Untimed text keeps the arrow and shows no hover timestamp");

        var verified = new MusicItem { Title = "Morning by the River", Artist = "Fixture recording",
            ProviderId = "gequhai", SourceId = "1234", SourcePage = "https://www.gequhai.com/play/1234" };
        WriteVerifiedFixture(verified);
        PrepareArtworkFixture(verified);
        SetField("currentTrack", verified);
        Call("BeginLyricsDisplayRequest", verified);
        Check(await Until(() => lyrics.Visible && lyrics.Text.Contains("Verified fixture two")),
            "Online item uses verified same-source preloaded lyrics without a network request");
        TitleAndThemeScreenshots(lyrics);

        MusicItem missing = LocalFixture("Missing fixture", null, null, Encoding.UTF8);
        SetField("currentTrack", missing);
        Call("BeginLyricsDisplayRequest", missing);
        Check(await Until(() => !lyrics.Visible && status.Text == "Lyrics not found" && Field<Control>("lyricsRetry").Visible) &&
            status.TextAlign == ContentAlignment.MiddleCenter, "No known source displays a centered, retryable not-found message");
        Control close = Field<Control>("lyricsClose");
        Check(String.IsNullOrEmpty(close.Text) && close.AccessibleRole == AccessibleRole.PushButton &&
            close.AccessibleName == "Return to library" && close.ForeColor == Field<Color>("lyricsActive"),
            "The upper-right glyph shares the play accent and keeps an accessible Return name without an idle text label");
        close.AccessibilityObject.DoDefaultAction();
        Check(await Until(() => !page.Visible && Field<Control>("homeView").Visible &&
            !Field<Control>("layout").Visible), "Returning closes the panel and restores the underlying Home workspace");
        await CheckLocalPlaybackAsync(open, lyrics, first);
    }

    private static async Task CheckLocalPlaybackAsync(Button open, RichTextBox lyrics, MusicItem track)
    {
        WriteSilentWave(track.FilePath);
        string sidecar = Path.ChangeExtension(track.FilePath, "lrc");
        string text = File.ReadAllText(sidecar);
        File.WriteAllText(sidecar, text.Replace("[00:03.00]", "[00:03.45]"), Encoding.UTF8);
        object library = Field<object>("library");
        var registered = (LibraryFile)library.GetType().GetMethod("ImportFile").Invoke(library,
            new object[] { track.FilePath, track.Title, track.Artist });
        await (Task)Call("PlayItemAsync", registered.ToMusicItem());
        Check(await Until(() => Field<PlaybackSnapshot>("playback").State == "Playing" && Field<PlaybackSnapshot>("playback").CanSeek),
            "A real local WAV starts, exposes duration and can seek without a network request");
        open.PerformClick();
        Check(await Until(() => lyrics.Visible && lyrics.Text.Contains("Fixture line 20")),
            "Playing the local WAV opens its real matching lyric sidecar");
        SendMessage(lyrics.Handle, 0x020A, new IntPtr((-480 & 0xffff) << 16), IntPtr.Zero);
        int cue = Field<int>("browsedLyric");
        Button timestamp = Field<Button>("lyricsSeekCue");
        Check(cue >= 4 && timestamp.Visible && timestamp.Enabled, "Scrolling while a local audio file plays selects a later cue");
        Capture("Lyrics-Timestamp.png");
        timestamp.PerformClick();
        Check(await Until(() => Math.Abs(Field<PlaybackSnapshot>("playback").PositionSeconds - (cue + 1)) < 0.85),
            "Clicking the browsed lyric timestamp seeks the real local audio engine");
        var player = Field<OnlinePlayer>("player");
        player.Pause();
        Check(await Until(() => Field<PlaybackSnapshot>("playback").State == "Paused"), "The real WAV can be paused for precise lyric click verification");
        player.SeekForGeneration(1d, Field<PlaybackSnapshot>("playback").Generation);
        Check(await Until(() => Math.Abs(Field<PlaybackSnapshot>("playback").PositionSeconds - 1d) < .2),
            "Playback returns near the opening cue before clicking a different lyric");
        Point target = MoveOverLyric(lyrics, "Fixture line 3");
        Label hovered = Field<Label>("lyricsHoverTime");
        Check(hovered.Visible && hovered.Text == "0:03" && lyrics.Cursor == Cursors.Hand &&
            Math.Abs(Field<PlaybackSnapshot>("playback").PositionSeconds - 1d) < .2,
            "Hover shows time and the hand on a seekable cue without moving the real player");
        string clickTrace = ClickLyric(lyrics, target);
        bool targetReached = await Until(() => Math.Abs(Field<PlaybackSnapshot>("playback").PositionSeconds - 3.45) < .2 &&
            Field<PlaybackSnapshot>("playback").State == "Paused");
        Check(targetReached, targetReached ? "Clicking the lyric itself seeks the real paused audio to its exact fractional cue"
            : "Clicking the lyric itself did not seek the real paused audio. " + clickTrace + ", position " + Field<PlaybackSnapshot>("playback").PositionSeconds);
        Call("StopPreview");
    }

    private static void WriteSilentWave(string path)
    {
        const int sampleRate = 8000, bytesPerSample = 2, duration = 24;
        const int length = sampleRate * bytesPerSample * duration;
        using (var data = new BinaryWriter(File.Create(path)))
        {
            data.Write(Encoding.ASCII.GetBytes("RIFF"));
            data.Write(36 + length);
            data.Write(Encoding.ASCII.GetBytes("WAVEfmt "));
            data.Write(16);
            data.Write((short)1);
            data.Write((short)1);
            data.Write(sampleRate);
            data.Write(sampleRate * bytesPerSample);
            data.Write((short)bytesPerSample);
            data.Write((short)(bytesPerSample * 8));
            data.Write(Encoding.ASCII.GetBytes("data"));
            data.Write(length);
            data.Write(new byte[length]);
        }
    }

    private static async Task CheckTimedScrolling(RichTextBox lyrics)
    {
        AdvanceFixture(11.85, "Playing");
        int beginning = ScrollOffset(lyrics);
        AdvanceFixture(12.04, "Playing");
        int atCue = ScrollOffset(lyrics);
        Check(SelectedColor(lyrics, "Fixture line 12") == Field<Color>("lyricsActive") &&
            SelectedColor(lyrics, "Fixture line 11") == Field<Color>("lyricsMuted"),
            "Normal playback highlights the new lyric as soon as its timestamp passes");

        int animationSetting;
        bool animated = !SystemInformation.HighContrast &&
            ReadWindowsSetting(0x1042, 0, out animationSetting, 0) && animationSetting != 0;
        int between = 0;
        int previous = atCue;
        for (int sample = 0; sample < 8; sample++)
        {
            await Task.Delay(28);
            int current = ScrollOffset(lyrics);
            Check(current >= previous, "A naturally advancing lyric never scrolls backward");
            if (current > previous) between++;
            previous = current;
        }
        await Task.Delay(125);
        int settled = ScrollOffset(lyrics);
        Check(settled > beginning, "The following lyric moves the viewport forward");
        if (animated)
            Check(atCue == beginning && between > 1, "A normal lyric transition has multiple intermediate scroll positions");
        else
            Check(atCue == settled, "Disabled Windows animation scrolls immediately without intermediate frames");

        SeekFixture(5.20);
        int seeked = ScrollOffset(lyrics);
        await Task.Delay(300);
        Check(seeked < settled && ScrollOffset(lyrics) == seeked,
            "A manual seek repositions lyrics immediately without an animation tail");
        AdvanceFixture(10.88, "Playing");
        Call("PrepareLyricsSeek", 11.06);
        AdvanceFixture(11.06, "Playing");
        int shortSeek = ScrollOffset(lyrics);
        await Task.Delay(300);
        Check(ScrollOffset(lyrics) == shortSeek && Field<int>("highlightedLyric") == 10,
            "A short explicit seek crossing one cue also snaps without delayed movement");
    }

    private static int ScrollOffset(RichTextBox lyrics)
    {
        Point scroll = Point.Empty;
        SendScroll(lyrics.Handle, 0x04DD, IntPtr.Zero, ref scroll);
        return scroll.Y;
    }

    private static void CheckBrowseTimestamp(RichTextBox lyrics)
    {
        SeekFixture(12.2);
        SendMessage(lyrics.Handle, 0x020A, new IntPtr((-120 & 0xffff) << 16), IntPtr.Zero);
        Button timestamp = Field<Button>("lyricsSeekCue");
        int cue = Field<int>("browsedLyric");
        Check(cue >= 0 && timestamp.Visible && timestamp.Enabled &&
            timestamp.Text.EndsWith("00:" + (cue + 1).ToString("00"), StringComparison.Ordinal),
            "Manual scrolling shows the centered timed cue as mm:ss and enables its seek action");
        Check(Math.Abs(timestamp.Top + timestamp.Height / 2 - lyrics.ClientSize.Height / 2) <= 1,
            "The browsed timestamp sits on the vertical center line of the lyric view");
        Check(timestamp.Right < lyrics.Left, "The timestamp stays in the left gutter without covering lyric text");
        timestamp.PerformClick();
        Check(Field<double?>("lyricSeekTarget") == cue + 1 && !timestamp.Visible,
            "Clicking the timestamp routes the chosen lyric time through the player seek action");
        SeekFixture(cue + 1);
    }

    private static async Task CheckHoverTimestampAsync(RichTextBox lyrics)
    {
        MusicItem fixture = LocalFixture("Hover timing fixture", "lrc",
            "[01:12.10]First timed lyric\n[01:13.95]Second timed lyric\n[01:14.25]Third timed lyric\nUntimed tail",
            Encoding.UTF8);
        SetField("currentTrack", fixture);
        Call("BeginLyricsDisplayRequest", fixture);
        Check(await Until(() => lyrics.Visible && lyrics.Text.Contains("Second timed lyric")),
            "The hover fixture loads a timed local lyric");
        SeekFixture(73.96, 224);
        int playingCue = Field<int>("highlightedLyric");
        Point second = MoveOverLyric(lyrics, "Second timed lyric");
        Label timestamp = form.Controls.Find("HoveredLyricTimestamp", true).OfType<Label>().FirstOrDefault();
        Check(timestamp != null && timestamp.Visible && timestamp.Text == "1:13",
            "Moving the native pointer over a timed row shows its precise minute and floored second immediately");
        Check(timestamp.Right < lyrics.Left &&
            Math.Abs(timestamp.Top + timestamp.Height / 2 - (lyrics.Top + second.Y)) <= lyrics.Font.Height / 2,
            "The hover timestamp aligns with the chosen row in the left gutter");
        Capture("Lyrics-Hover-Timestamp.png");
        MoveOverLyric(lyrics, "Third timed lyric");
        Check(timestamp.Visible && timestamp.Text == "1:14" && Field<int>("highlightedLyric") == playingCue,
            "Moving over another cue updates the timestamp without changing the playback highlight");
        MoveOverLyric(lyrics, "Untimed tail");
        Check(!timestamp.Visible && lyrics.Cursor == Cursors.Default, "An untimed row in an LRC keeps the arrow without a timestamp");
        AdvanceFixture(73.96, "Paused", 224, false);
        Point unavailable = MoveOverLyric(lyrics, "Second timed lyric");
        Check(timestamp.Visible && timestamp.Text == "1:13" && lyrics.Cursor == Cursors.Default,
            "A timed cue still shows the timestamp when the stream cannot seek, using the arrow");
        ClickLyric(lyrics, unavailable);
        Check(!Field<double?>("lyricSeekTarget").HasValue, "Clicking a lyric in a non-seekable stream leaves the player alone");
        MoveOverLyric(lyrics, "Second timed lyric");
        SendMessage(lyrics.Handle, 0x02A3, IntPtr.Zero, IntPtr.Zero);
        Check(!timestamp.Visible, "Leaving the lyric view hides the hover timestamp");
    }

    private static Point MoveOverLyric(RichTextBox lyrics, string line)
    {
        int character = lyrics.Text.IndexOf(line, StringComparison.Ordinal);
        Point point = lyrics.GetPositionFromCharIndex(character);
        point.Offset(3, lyrics.Font.Height / 2);
        SendMessage(lyrics.Handle, 0x0200, IntPtr.Zero, new IntPtr((point.Y << 16) | (point.X & 0xffff)));
        return point;
    }

    private static string ClickLyric(RichTextBox lyrics, Point point)
    {
        var position = new IntPtr((point.Y << 16) | (point.X & 0xffff));
        int before = ScrollOffset(lyrics);
        SendMessage(lyrics.Handle, 0x0201, new IntPtr(1), position);
        int pressed = (int)lyrics.GetType().GetField("pressedCue", Private).GetValue(lyrics);
        int after = ScrollOffset(lyrics);
        bool captured = lyrics.Capture;
        SendMessage(lyrics.Handle, 0x0202, IntPtr.Zero, position);
        return "point " + point + ", pressed cue " + pressed + ", native scrolling " + before + " → " + after +
            ", captured " + captured + ", seek target " + Field<double?>("lyricSeekTarget");
    }

    private static async Task CheckOpeningLyricContrastAsync(RichTextBox lyrics)
    {
        const string firstLine = "潮声推开半扇窗";
        const string lastLine = "最后一盏灯停在海面";
        string[] lines = { firstLine, "灯影落在旧木桌", "夜色绕过山的背面", "树叶接住一滴雨", "我沿海边慢慢走",
            "远处的小船亮着灯", "有人把晚风装进信封", "直到天边透出薄蓝" };
        string content = "[00:00.45]" + firstLine + "\n" + String.Join("\n", Enumerable.Range(1, 29).Select(index =>
            "[00:" + (index + 1).ToString("00") + "]" + (index == 29 ? lastLine : lines[1 + (index - 1) % (lines.Length - 1)])));
        var fixture = LocalFixture("海边的夜", "lrc", content, Encoding.UTF8);
        fixture.Artist = "原创歌词测试";
        SetField("currentTrack", fixture);
        SeekFixture(0, 32);
        Call("BeginLyricsDisplayRequest", fixture);
        Check(await Until(() => lyrics.Visible && lyrics.Text.Contains(lastLine)),
            "Opening lyric contrast fixture loads at position zero");
        Check(form.DeviceDpi == 168, "Opening lyrics photographed at 175% Windows scaling");
        Check(SystemInformation.HighContrast || Field<Color>("lyricsActive") == Color.FromArgb(250, 77, 88),
            "The active cue uses the shared warm red accent");
        Size regular = form.Size;
        try
        {
            foreach (bool minimum in new[] { false, true })
            {
                form.Size = minimum ? form.MinimumSize : regular;
                await Task.Delay(130);
                string size = minimum ? "Minimum" : "Regular";
                SeekFixture(0, 32);
                await Task.Delay(80);
                int mutedPixels = CountLyricInk(lyrics, firstLine, Field<Color>("lyricsMuted"), "Lyrics-Opening-" + size + "-Before.png");
                Check(Field<int>("highlightedLyric") < 0 && mutedPixels >= 24,
                    size + " window opening lyrics stay clear before the first cue (ink pixels " + mutedPixels + ")");
                SeekFixture(.5, 32);
                await Task.Delay(80);
                int activePixels = CountLyricInk(lyrics, firstLine, Field<Color>("lyricsActive"), "Lyrics-Opening-" + size + ".png");
                Check(Field<int>("highlightedLyric") == 0 && activePixels >= 24,
                    size + " window opening lyric is fully visible when active at 0:00 (ink pixels " + activePixels + ")");
                CheckLyricCenter(lyrics, firstLine, size, "First");
                Check(!HasCaretInReadingSpace(lyrics, "Lyrics-Opening-" + size + ".png"),
                    size + " window has no insertion caret in the leading reading space");
                MoveOverLyric(lyrics, firstLine);
                Check(Field<Label>("lyricsHoverTime").Visible && Field<Label>("lyricsHoverTime").Text == "0:00",
                    size + " window still shows the first lyric time on hover");
                var leadingSpace = new IntPtr((lyrics.ClientSize.Height / 8 << 16) | 3);
                SendMessage(lyrics.Handle, 0x0200, IntPtr.Zero, leadingSpace);
                Check(!Field<Label>("lyricsHoverTime").Visible && lyrics.Cursor == Cursors.Default,
                    size + " window leading reading space has the arrow without a timestamp");
                ClickLyric(lyrics, new Point(3, lyrics.ClientSize.Height / 8));
                Check(!Field<double?>("lyricSeekTarget").HasValue, size + " window leading reading space cannot seek");
                SendMessage(lyrics.Handle, 0x02A3, IntPtr.Zero, IntPtr.Zero);
                SeekFixture(18.2, 32);
                Check(ScrollOffset(lyrics) > 0, size + " window still scrolls for later lyrics");
                SeekFixture(30.25, 32);
                await Task.Delay(80);
                int lastPixels = CountLyricInk(lyrics, lastLine, Field<Color>("lyricsActive"), "Lyrics-Last-" + size + ".png");
                Check(Field<int>("highlightedLyric") == 29 && lastPixels >= 24,
                    size + " window last lyric stays visibly highlighted");
                CheckLyricCenter(lyrics, lastLine, size, "Last");
                SeekFixture(.5, 32);
                await Task.Delay(80);
                int returnPixels = CountLyricInk(lyrics, firstLine, Field<Color>("lyricsActive"), "Lyrics-Opening-" + size + "-Return.png");
                Check(Field<int>("highlightedLyric") == 0 && returnPixels >= 24 &&
                    Math.Abs(returnPixels - activePixels) <= 8,
                    size + " window backward seek returns to the same clear first line (ink pixels " + returnPixels + ")");
                CheckLyricCenter(lyrics, firstLine, size, "Return");
            }
        }
        finally { form.Size = regular; }
    }

    private static void CheckLyricCenter(RichTextBox lyrics, string lyric, string size, string cue)
    {
        int index = lyrics.Text.IndexOf(lyric, StringComparison.Ordinal);
        int top = lyrics.GetPositionFromCharIndex(index).Y;
        int bottom = lyrics.GetPositionFromCharIndex(index + lyric.Length - 1).Y + lyrics.Font.Height;
        int center = (top + bottom) / 2;
        int anchor = lyrics.ClientSize.Height / 2;
        centeredCueGeometry.Add(new { size, cue, centerY = center, viewportCenterY = anchor, error = center - anchor });
        Check(Math.Abs(center - anchor) <= 4, size + " window " + cue + " cue centers on the reading area (" + (center - anchor) + " px)");
    }

    private static int CountLyricInk(RichTextBox lyrics, string lyric, Color ink, string screenshot)
    {
        Capture(screenshot);
        Point line = lyrics.PointToScreen(lyrics.GetPositionFromCharIndex(lyrics.Text.IndexOf(lyric, StringComparison.Ordinal)));
        using (var image = new Bitmap(Path.Combine(output, screenshot)))
        {
            var row = Rectangle.Intersect(new Rectangle(Point.Empty, image.Size),
                new Rectangle(line.X - form.Left, line.Y - form.Top,
                    Math.Min(lyrics.ClientSize.Width, lyrics.Font.Height * 10), lyrics.Font.Height));
            int count = 0;
            for (int y = row.Top; y < row.Bottom; y++)
                for (int x = row.Left; x < row.Right; x++)
                {
                    Color pixel = image.GetPixel(x, y);
                    if (Math.Abs(pixel.R - ink.R) <= 12 && Math.Abs(pixel.G - ink.G) <= 12 &&
                        Math.Abs(pixel.B - ink.B) <= 12) count++;
                }
            return count;
        }
    }

    private static bool HasCaretInReadingSpace(RichTextBox lyrics, string screenshot)
    {
        Point origin = lyrics.PointToScreen(Point.Empty);
        using (var image = new Bitmap(Path.Combine(output, screenshot)))
        {
            var blank = Rectangle.Intersect(new Rectangle(Point.Empty, image.Size),
                new Rectangle(origin.X - form.Left, origin.Y - form.Top, 6, lyrics.Font.Height));
            for (int x = blank.Left; x < blank.Right; x++)
            {
                int lit = 0;
                for (int y = blank.Top; y < blank.Bottom; y++)
                    if (image.GetPixel(x, y).GetBrightness() > .45f) lit++;
                if (lit > 8) return true;
            }
            return false;
        }
    }

    private static void WriteVerifiedFixture(MusicItem item)
    {
        Assembly assembly = typeof(MainForm).Assembly;
        Type parser = assembly.GetType("YrtMusic.ExperimentalLyricsParser", true);
        Type cache = assembly.GetType("YrtMusic.ExperimentalLyricsCache", true);
        object document = parser.GetMethod("FromOriginalText", AssemblyStatic).Invoke(null, new object[] {
            "[00:01.00]Verified fixture one\n[00:02.00]Verified fixture two\n" +
            "[00:03.00]A light along the forest trail\n[00:04.00]Quiet footsteps under stars\n" +
            "[00:05.00]晨光穿过树叶\n[00:06.00]For the turn beside the river\n" +
            "[00:07.00]Where water softens every sound\n[00:08.00]We pause before the open sky\n" +
            "[00:09.00]And watch the morning find us", item.SourcePage, "Local acceptance fixture" });
        string id = (string)cache.GetMethod("Identity", AssemblyStatic).Invoke(null, new object[] { item });
        cache.GetMethod("Write", AssemblyStatic).Invoke(null, new object[] {
            Field<string>("audioCacheRoot"), id, document, CancellationToken.None });
    }

    private static void PrepareArtworkFixture(MusicItem item)
    {
        const string address = "https://www.gequhai.com/covers/fixture.jpg";
        item.ArtworkUrl = address;
        Type entry = typeof(MainForm).GetNestedType("ArtworkEntry", BindingFlags.NonPublic);
        object fixture = Activator.CreateInstance(entry, true);
        var art = new Bitmap(512, 512);
        using (Graphics graphics = Graphics.FromImage(art))
        using (var background = new LinearGradientBrush(new Rectangle(0, 0, 512, 512),
            Color.FromArgb(24, 39, 54), Color.FromArgb(43, 115, 120), 80f))
        using (var sun = new SolidBrush(Color.FromArgb(225, 178, 106)))
        using (var ridge = new SolidBrush(Color.FromArgb(19, 60, 74)))
        using (var valley = new SolidBrush(Color.FromArgb(12, 34, 50)))
        using (var river = new SolidBrush(Color.FromArgb(76, 143, 143)))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.FillRectangle(background, 0, 0, 512, 512);
            graphics.FillEllipse(sun, 329, 72, 102, 102);
            graphics.FillPolygon(ridge, new[] { new Point(0, 320), new Point(160, 127), new Point(269, 264),
                new Point(340, 211), new Point(512, 345), new Point(512, 512), new Point(0, 512) });
            graphics.FillPolygon(valley, new[] { new Point(0, 359), new Point(118, 276), new Point(208, 327),
                new Point(291, 350), new Point(430, 281), new Point(512, 308), new Point(512, 512), new Point(0, 512) });
            graphics.FillPolygon(river, new[] { new Point(201, 512), new Point(331, 371),
                new Point(383, 346), new Point(343, 390), new Point(316, 512) });
        }
        entry.GetField("Image").SetValue(fixture, art);
        entry.GetField("LastUsedUtc").SetValue(fixture, DateTime.UtcNow);
        Field<IDictionary>("trackArtworkCache").Add(address, fixture);
    }

    private static void TitleAndThemeScreenshots(RichTextBox lyrics)
    {
        dpi = form.DeviceDpi;
        SetField("themeMode", "Light");
        Call("ApplyTheme");
        Color expandedBackground = lyrics.BackColor;
        lyrics.Select(lyrics.Text.IndexOf("晨光穿过树叶", StringComparison.Ordinal), 0);
        Check(lyrics.SelectionAlignment == HorizontalAlignment.Left &&
            Field<Label>("lyricsTitle").TextAlign == ContentAlignment.MiddleLeft,
            "Lyrics and titles use the same left-aligned reading column");
        if (!SystemInformation.HighContrast)
            Check(expandedBackground.GetBrightness() < 0.20 &&
                (bool)lyrics.GetType().GetProperty("FadeEdges", Private).GetValue(lyrics, null),
                "The expanded lyric view stays dark with fading edges in the light app theme");
        SeekFixture(6.20);
        Check(SelectedColor(lyrics, "For the turn beside the river") == Field<Color>("lyricsActive"),
            "Active lyric keeps readable highlight in the light theme");
        lyrics.Select(0, 0);
        Capture("Lyrics-Light.png");

        SetField("themeMode", "Dark");
        Call("ApplyTheme");
        Check(lyrics.BackColor == expandedBackground, "The expanded lyric backdrop stays consistent across app themes");
        SeekFixture(5.20);
        Check(SelectedColor(lyrics, "晨光穿过树叶") == Field<Color>("lyricsActive"),
            "Theme switch retains a readable active cue with CJK text");
        lyrics.Select(0, 0);
        Capture("Lyrics-Dark.png");
        if (!SystemInformation.HighContrast) CheckBackdropResize();
    }

    private static void CheckBackdropResize()
    {
        var page = Field<Control>("lyricsPage");
        var cachedFrame = page.GetType().GetField("gradientFrame", Private);
        Size originalWindow = form.ClientSize;
        Size originalPage = page.ClientSize;
        try
        {
            form.ClientSize = new Size(originalWindow.Width - 270, originalWindow.Height - 170);
            Capture("Lyrics-Resized.png");
            var resized = (Bitmap)cachedFrame.GetValue(page);
            Check(page.ClientSize != originalPage && resized != null && resized.Size == page.ClientSize,
                "Resizing rebuilt the artwork gradient for the actual new render size");
        }
        finally { form.ClientSize = originalWindow; }
        Capture("Lyrics-Dark.png");
        var restored = (Bitmap)cachedFrame.GetValue(page);
        Check(page.ClientSize == originalPage && restored != null && restored.Size == originalPage,
            "Restoring the prior window size regenerated its correctly sized backdrop");
    }

    private static void SeekFixture(double position, double duration = 20)
    { AdvanceFixture(position, "Paused", duration); }

    private static void AdvanceFixture(double position, string state, double duration = 20, bool canSeek = true)
    {
        PlaybackSnapshot previous = Field<PlaybackSnapshot>("playback");
        var snapshot = new PlaybackSnapshot();
        Type type = typeof(PlaybackSnapshot);
        type.GetProperty("Generation").SetValue(snapshot, previous.Generation, null);
        type.GetProperty("Sequence").SetValue(snapshot, previous.Sequence + 1, null);
        type.GetProperty("State").SetValue(snapshot, state, null);
        type.GetProperty("DurationSeconds").SetValue(snapshot, (double?)duration, null);
        type.GetProperty("PositionSeconds").SetValue(snapshot, position, null);
        type.GetProperty("CanSeek").SetValue(snapshot, canSeek, null);
        Call("RefreshPlayback", snapshot);
    }

    private static void Capture(string name)
    {
        using (var image = new Bitmap(form.Width, form.Height))
        using (Graphics graphics = Graphics.FromImage(image))
        {
            IntPtr device = graphics.GetHdc();
            bool captured;
            try { captured = PrintWindow(form.Handle, device, 2) || PrintWindow(form.Handle, device, 0); }
            finally { graphics.ReleaseHdc(device); }
            if (!captured || image.GetPixel(form.Width / 2, form.Height / 2).A == 0) return;
            image.Save(Path.Combine(output, name), ImageFormat.Png);
        }
    }

    private static MusicItem LocalFixture(string title, string format, string text, Encoding encoding)
    {
        string path = Path.Combine(output, title + ".wav");
        File.WriteAllBytes(path, new byte[1]);
        if (format != null) File.WriteAllText(Path.ChangeExtension(path, format), text, encoding);
        return new MusicItem { Title = title, Artist = "Acceptance fixture", ProviderId = "local", SourceId = title, FilePath = path };
    }

    private static Color SelectedColor(RichTextBox lyrics, string value)
    {
        lyrics.Select(lyrics.Text.IndexOf(value, StringComparison.Ordinal), value.Length);
        return lyrics.SelectionColor;
    }

    private static int Cue(object timeline, double seconds)
    { return (int)timeline.GetType().GetMethod("CueAt", Private).Invoke(timeline, new object[] { seconds }); }
    private static T Field<T>(string name)
    { return (T)typeof(MainForm).GetField(name, Private).GetValue(form); }
    private static void SetField(string name, object value)
    { typeof(MainForm).GetField(name, Private).SetValue(form, value); }
    private static object Call(string name, params object[] args)
    { return typeof(MainForm).GetMethod(name, Private).Invoke(form, args); }
    private static string Hash(string path)
    { using (var sha = SHA256.Create()) using (var input = File.OpenRead(path)) return BitConverter.ToString(sha.ComputeHash(input)).Replace("-", ""); }

    private static void Check(bool passed, string explanation)
    {
        if (!passed) throw new InvalidOperationException(explanation);
        checks.Add(explanation);
    }

    private static async Task<bool> Until(Func<bool> ready)
    {
        var elapsed = Stopwatch.StartNew();
        while (elapsed.ElapsedMilliseconds < 7500)
        {
            if (ready()) return true;
            await Task.Delay(35);
        }
        return ready();
    }
}
