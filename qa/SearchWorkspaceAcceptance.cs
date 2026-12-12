// YRT-GPT. Exercise the search workspace, format settings and playback on a private Windows desktop.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class SearchWorkspaceAcceptance
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    private static readonly List<CheckResult> Checks = new List<CheckResult>();
    private static MainForm form;
    private static string output, hash, failure;
    private static bool liveCatalog;
    private static int dpi;

    private sealed class CheckResult
    {
        public string name { get; set; }
        public bool passed { get; set; }
        public object observation { get; set; }
    }

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessage(IntPtr window, int message, IntPtr wParam, IntPtr lParam);

    [STAThread]
    private static int Main(string[] args)
    {
        output = Path.GetFullPath(args[0]);
        hash = args[1];
        liveCatalog = args.Length == 3 && args[2] == "live";
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            RunWindow(false);
            if (failure == null && !liveCatalog) RunWindow(true);
        }
        catch (Exception error) { failure = error.ToString(); }
        bool passed = failure == null && Checks.All(check => check.passed);
        File.WriteAllText(Path.Combine(output, "SearchWorkspaceAcceptance.json"), Json.Serialize(new
        {
            passed, applicationSha256 = hash, dpi, failure, checks = Checks,
            scope = liveCatalog ? "Native YouTube Music search using the configured Windows network and an isolated profile." :
                "Actual Windows desktop at the fixture's DPI. Search fixture rows use locally synthesized PCM audio."
        }));
        return passed ? 0 : 1;
    }

    private static void RunWindow(bool reopened)
    {
        string fixture = Path.Combine(output, "Data");
        using (form = new MainForm(fixture, Path.Combine(output, "Downloads")))
        {
            form.ShowInTaskbar = false;
            typeof(MainForm).GetField("homeLiveLoaded", Hidden).SetValue(form, true);
            form.Shown += delegate
            {
                form.BeginInvoke(new Action(async delegate
                {
                    try
                    {
                        await Until(() => !Field<bool>("libraryOperation"), 5000);
                        // Small native window, retaining readability of title, controls and columns.
                        Size minimum = form.MinimumSize;
                        form.Size = new Size(Math.Max(minimum.Width, 1380), Math.Max(minimum.Height, 860));
                        await Task.Delay(50);
                        if (liveCatalog) await VerifyLiveCatalog();
                        else if (reopened) VerifyReopenedFormat();
                        else await VerifySearch();
                    }
                    catch (Exception error) { failure = error.ToString(); }
                    finally { Call("RequestExit"); }
                }));
            };
            Application.Run(form);
        }
    }

    private static async Task VerifyLiveCatalog()
    {
        dpi = form.DeviceDpi;
        Named<Button>("SidebarSearch").PerformClick();
        Named<ComboBox>("SearchSource").SelectedIndex = 1;
        Named<TextBox>("SearchKeyword").Text = "Sia Unstoppable";
        var grid = Named<DataGridView>("SearchResults");
        var timer = Stopwatch.StartNew();
        await (Task)typeof(MainForm).GetMethod("SearchKeywordAsync", Hidden).Invoke(form, null);
        double initialMs = timer.Elapsed.TotalMilliseconds;
        var rows = grid.Rows.Cast<DataGridViewRow>().Select(row => row.DataBoundItem).OfType<MusicItem>().ToArray();
        var target = rows.FirstOrDefault(row => row.SourceId == "cfhwSpSDA9c");
        Check("YouTube Music search shows the official track and Sia before opening audio",
            target != null && target.Title == "Unstoppable" && target.Artist == "Sia" && target.DurationSeconds > 0,
            new { initialMs, count = rows.Length, withArtist = rows.Count(row => !String.IsNullOrWhiteSpace(row.Artist)),
                artist = target == null ? null : target.Artist, duration = target == null ? 0 : target.DurationSeconds });
        Check("Live Search has no redundant Play button", Optional<Button>("SearchPlayResults") == null);
        await Task.Delay(400);
        Capture("Search-YouTube-Music-175.png");
        if (rows.Length >= 20)
        {
            timer.Restart();
            await (Task)typeof(MainForm).GetMethod("LoadMoreYouTubeAsync", Hidden).Invoke(form, null);
            var next = grid.Rows.Cast<DataGridViewRow>().Select(row => row.DataBoundItem).OfType<MusicItem>()
                .Where(row => !rows.Any(previous => previous.SourceId == row.SourceId)).ToArray();
            Check("More results retain official artist credits",
                next.Length > 0 && next.Any(row => !String.IsNullOrWhiteSpace(row.Artist)),
                new { elapsedMs = timer.Elapsed.TotalMilliseconds, added = next.Length,
                    withArtist = next.Count(row => !String.IsNullOrWhiteSpace(row.Artist)) });
        }
    }

    private static async Task VerifySearch()
    {
        dpi = form.DeviceDpi;
        var home = Named<Control>("HomeWorkspace");
        var source = Named<ComboBox>("SearchSource");
        var keyword = Named<TextBox>("SearchKeyword");
        var search = Named<Button>("SidebarSearch");
        Check("Home has the top search field and source choice is hidden until Search",
            home.Visible && keyword.Visible && !source.Visible);
        Check("Sidebar Search remains available", search.Visible && search.Enabled);
        search.PerformClick();
        await Task.Delay(70);
        var grid = Named<DataGridView>("SearchResults");
        Check("Search opens with source picker, input and result table",
            !home.Visible && source.Visible && keyword.Visible && grid.Visible);
        Check("Search has no standalone Play button or reserved action row",
            Optional<Button>("SearchPlayResults") == null && ((TableLayoutPanel)Named<Control>("WorkspaceCommands")).GetRowHeights()[1] == 0);
        Check("Format can no longer be changed from the search toolbar", !Visible("DownloadFormatSelector"));
        var applicationMenu = Optional<MenuStrip>("ApplicationMenu");
        Check("The download format submenu was replaced by the Settings choice",
            applicationMenu == null || !ContainsMenuItem(applicationMenu.Items, "DownloadFormatMenu"));
        Check("Search does not show the selected/result count", !Visible("ResultSelectionCount"));
        Check("The State column is absent from the search table", !ColumnVisible(grid, "State"));
        Check("The Progress column is absent without an active download", !ColumnVisible(grid, "ProgressText"));
        Check("Source and duration are retained in the search table",
            ColumnVisible(grid, "Provider") && ColumnVisible(grid, "Duration"));

        VerifyGequhaiPartialSearch(source, grid);
        await VerifySearchCueIme(keyword, grid);
        VerifyArtworkViewport(grid);
        Call("ClearSearchRows");
        await VerifyPlaybackAndExport(grid);

        Check("Settings still offers all six formats", OpenFormat().Items.Count == 6);
        Named<Panel>("SettingsScroll").ScrollControlIntoView(Named<ComboBox>("SettingsDownloadFormat"));
        Capture("Settings-download-format-175.png");
    }

    private static void VerifyGequhaiPartialSearch(ComboBox source, DataGridView grid)
    {
        var song = new MusicItem { Title = "Beyond fixture", Artist = "Beyond", SourcePage = "https://www.gequhai.com/play/478" };
        var notice = Named<Label>("SearchNotice");
        var status = Named<Label>("OperationStatus");
        var partial = new SearchResult { QueryUsed = "Beyond", Items = new List<MusicItem> { song },
            PagesVisited = 1, PagesDiscovered = 1, Error = "The site did not finish loading all result pages." };
        Call("ApplySearchResult", partial);
        var retry = Optional<Button>("RetryGequhaiSearch");
        Check("Usable Gequhai partial results show one muted notice and omit the misleading page fraction",
            grid.RowCount == 1 && notice.Visible && Equals(notice.Tag, "muted") &&
            !notice.Text.Contains("1/1") && !status.Visible, new { notice = notice.Text, status = status.Text });
        Check("Gequhai retry is visible, enabled and fits within the search actions row",
            retry != null && retry.Visible && retry.Enabled && retry.Parent.ClientRectangle.Contains(retry.Bounds));
        Capture("Search-gequhai-partial-175.png");

        source.SelectedIndex = 1;
        Check("Other search sources do not show the Gequhai retry", retry == null || !retry.Visible);
        source.SelectedIndex = 0;
        ApplyFixtureSearch(song);
        Check("Completed searches do not show the Gequhai retry", retry == null || !retry.Visible);

        partial.Items.Clear();
        partial.PagesVisited = 0;
        Call("ApplySearchResult", partial);
        Check("A Gequhai failure without usable results shows a clear error",
            grid.RowCount == 0 && status.Visible && Equals(status.Tag, "statusError") && !notice.Visible);
    }

    private static async Task VerifySearchCueIme(TextBox keyword, DataGridView grid)
    {
        const int startComposition = 0x010D, composition = 0x010F, endComposition = 0x010E, imeChar = 0x0286;
        keyword.Clear();
        grid.Focus();
        int unfocused = CaptureSearchFieldInk(keyword, "cue-blurred.png");
        Check("The empty search field shows its hint after focus leaves", !keyword.Focused && unfocused > 24, unfocused);

        keyword.Focus();
        int focused = CaptureSearchFieldInk(keyword, "cue-focused.png");
        SendMessage(keyword.Handle, startComposition, IntPtr.Zero, IntPtr.Zero);
        SendMessage(keyword.Handle, composition, IntPtr.Zero, new IntPtr(8)); // GCS_COMPSTR: native pre-edit update.
        int composing = CaptureSearchFieldInk(keyword, "cue-ime-start.png");
        Check("The native search hint is gone before and during IME composition",
            keyword.Focused && keyword.TextLength == 0 && focused <= 8 && composing <= 8,
            new { blurredInk = unfocused, focusedInk = focused, imeInk = composing });

        SendMessage(keyword.Handle, composition, IntPtr.Zero, IntPtr.Zero);
        SendMessage(keyword.Handle, endComposition, IntPtr.Zero, IntPtr.Zero);
        int cancelled = CaptureSearchFieldInk(keyword, "cue-ime-cancelled.png");
        Check("Cancelling IME leaves a focused blank field without its hint",
            keyword.TextLength == 0 && cancelled <= 8, cancelled);

        SendMessage(keyword.Handle, startComposition, IntPtr.Zero, IntPtr.Zero);
        SendMessage(keyword.Handle, imeChar, new IntPtr('大'), IntPtr.Zero);
        SendMessage(keyword.Handle, imeChar, new IntPtr('地'), IntPtr.Zero);
        SendMessage(keyword.Handle, endComposition, IntPtr.Zero, IntPtr.Zero);
        await Task.Delay(40);
        Check("Committed Unicode IME characters become the actual search text", keyword.Text == "大地", keyword.Text);
        grid.Focus();
        CaptureSearchFieldInk(keyword, "cue-ime-committed.png");

        keyword.Clear();
        int restored = CaptureSearchFieldInk(keyword, "cue-restored.png");
        Check("The hint returns only once the search field is both empty and unfocused", !keyword.Focused && restored == unfocused,
            new { blurredInk = unfocused, restoredInk = restored });
    }

    private static int CaptureSearchFieldInk(TextBox keyword, string evidenceFile)
    {
        keyword.Refresh();
        int ink = 0;
        using (var window = new Bitmap(form.Width, form.Height))
        {
            using (var graphics = Graphics.FromImage(window))
            {
                IntPtr dc = graphics.GetHdc();
                bool copied;
                try { copied = PrintWindow(form.Handle, dc, 2) || PrintWindow(form.Handle, dc, 0); }
                finally { graphics.ReleaseHdc(dc); }
                if (!copied)
                {
                    Check("Captured native search field", false, evidenceFile);
                    return -1;
                }
            }
            Point origin = keyword.PointToScreen(Point.Empty) - new Size(form.Location);
            using (var image = window.Clone(new Rectangle(origin, keyword.ClientSize), window.PixelFormat))
            {
                image.Save(Path.Combine(output, evidenceFile), ImageFormat.Png);
                Color background = image.GetPixel(image.Width - 3, 3);
                for (int y = 3; y < image.Height - 3; y++)
                for (int x = 3; x < image.Width - 3; x++)
                {
                    Color pixel = image.GetPixel(x, y);
                    if (Math.Abs(background.R - pixel.R) + Math.Abs(background.G - pixel.G) +
                        Math.Abs(background.B - pixel.B) > 42) ink++;
                }
            }
        }
        return ink;
    }

    private static void VerifyArtworkViewport(DataGridView grid)
    {
        const string cover = "https://img1.kuwo.cn/v141-fixture.jpg";
        var first = new MusicItem { SourcePage = "https://www.gequhai.com/play/331", ArtworkUrl = cover, Title = "A1" };
        var sameCover = new MusicItem { SourcePage = "https://www.gequhai.com/play/332", ArtworkUrl = cover, Title = "A2" };
        var other = new MusicItem { SourcePage = "https://www.gequhai.com/play/333", Title = "B" };
        ApplyFixtureSearch(first, sameCover);
        Call("CancelSearchArtwork");
        var stale = new CancellationTokenSource();
        typeof(MainForm).GetField("searchArtworkCancellation", Hidden).SetValue(form, stale);
        CancellationToken staleToken = stale.Token;
        ApplyFixtureSearch(other);
        Check("Replacing the result set cancels its list cover generation", staleToken.IsCancellationRequested);
        Call("ApplyTrackArtworkResult", cover, new Bitmap(1, 1), false, staleToken);

        ApplyFixtureSearch(first, sameCover, other);
        grid.Update();
        var cache = (System.Collections.IDictionary)Field<object>("trackArtworkCache");
        Check("A late cover from the first A does not enter the second A's memory cache", !cache.Contains(cover));
        var invalidated = new List<Rectangle>();
        InvalidateEventHandler record = (sender, args) => invalidated.Add(args.InvalidRect);
        grid.Invalidated += record;
        try { Call("ApplyTrackArtworkResult", cover, new Bitmap(1, 1), false, CancellationToken.None); }
        finally { grid.Invalidated -= record; }
        int column = grid.Columns["Title"].Index;
        Rectangle firstCell = grid.GetCellDisplayRectangle(column, 0, true);
        Rectangle secondCell = grid.GetCellDisplayRectangle(column, 1, true);
        Rectangle unrelated = grid.GetCellDisplayRectangle(column, 2, true);
        Check("A matching cover repaints both visible cells without invalidating an unrelated song",
            invalidated.Any(x => x.IntersectsWith(firstCell)) && invalidated.Any(x => x.IntersectsWith(secondCell)) &&
            !invalidated.Any(x => x.IntersectsWith(unrelated)), invalidated.ToArray());
    }

    private static void ApplyFixtureSearch(params MusicItem[] items)
    {
        Call("ApplySearchResult", new SearchResult { Items = items.ToList(), IsComplete = true, PagesVisited = 1, PagesDiscovered = 1 });
    }

    private static async Task VerifyPlaybackAndExport(DataGridView grid)
    {
        var format = OpenFormat();
        Check("MP3 is the default download format", Convert.ToString(format.SelectedItem) == "MP3");
        var tracks = new[] { MakeFixture("Morning light", 270), MakeFixture("Night bridge", 370),
            MakeFixture("Hillside guitar", 470), MakeFixture("8 PM rehearsal", 570) };
        Named<Button>("SidebarSearch").PerformClick();
        // The successful-result callback is the same one used by the live search service.
        Call("ApplySearchResult", new SearchResult { Items = tracks.ToList(),
            IsComplete = true, PagesVisited = 1, PagesDiscovered = 1 });
        await Task.Delay(120);
        Check("Populated Search still has no standalone Play button", Optional<Button>("SearchPlayResults") == null);
        {
            grid.CurrentCell = grid.Rows[2].Cells["Title"];
            ClickCover(grid, 0);
            Check("First result cover starts that song regardless of the focused row",
                await MakesProgress(tracks[0].Title));
            var heart = Optional<Button>("NowPlayingFavorite");
            Check("The current track has an enabled, visible favorite button", heart != null && heart.Visible && heart.Enabled);
            if (heart != null)
            {
                var store = Field<LibraryStore>("library");
                var glyph = heart.GetType().GetProperty("Glyph", Hidden);
                Check("An unliked track shows the outline heart", Convert.ToString(glyph.GetValue(heart, null)) == "Heart");
                heart.PerformClick();
                Check("Clicking the player heart persists the favorite and fills the heart",
                    store.IsFavorite(tracks[0]) && glyph.GetValue(heart, null).ToString() == "HeartFilled");
                Capture("Playing-liked-175.png");
                Call("ToggleLiked", tracks[0]);
                Check("Removing a favorite from the list immediately updates the player button",
                    !store.IsFavorite(tracks[0]) && glyph.GetValue(heart, null).ToString() == "Heart");
                Size prior = form.Size;
                form.Size = form.MinimumSize;
                await Task.Delay(50);
                Check("The player buttons stay fully visible at the minimum window size",
                    heart.Parent.Controls.Cast<Control>().All(button =>
                        button.Visible && heart.Parent.ClientRectangle.Contains(button.Bounds)));
                form.Size = prior;
                heart.PerformClick();
            }
            Call("StopPreview");
            await Task.Delay(80);
            grid.Rows[1].Cells["Selected"].Value = true;
            Check("Checking the second result updates the song selection", tracks[1].Selected);
            ClickCover(grid, 1);
            Check("Clicking the second cover starts the second song",
                await MakesProgress(tracks[1].Title));
            if (heart != null)
                Check("A different track displays its own favorite state",
                    Field<LibraryStore>("library").IsFavorite(tracks[0]) &&
                    heart.GetType().GetProperty("Glyph", Hidden).GetValue(heart, null).ToString() == "Heart");
            Call("StopPreview");
            await Task.Delay(80);
        }

        grid.CurrentCell = grid.Rows[0].Cells["Title"];
        Named<TextBox>("SearchKeyword").Text = "本地验收样本";
        var commands = Named<Control>("WorkspaceCommands");
        var searchToolbarButtons = Descendants(commands).OfType<Button>()
            .Where(control => control.Visible).Select(control => control.Name).ToArray();
        Check("The ordinary search has no toolbar buttons or blank action row",
            searchToolbarButtons.Length == 0 && ((TableLayoutPanel)commands).GetRowHeights()[1] == 0, searchToolbarButtons);
        Check("A successful search does not display a generic result message", !Visible("SearchNotice"));
        Capture("Search-results-175.png");
        Check("An idle row still has its Download action", ColumnVisible(grid, "Download"));
        await DownloadRow(grid, tracks[2], 2, ".mp3");
        format = OpenFormat();
        format.SelectedItem = "FLAC";
        typeof(ComboBox).GetMethod("OnSelectionChangeCommitted", Hidden).Invoke(format, new object[] { EventArgs.Empty });
        Check("Download format can be changed to FLAC in Settings",
            Convert.ToString(format.SelectedItem) == "FLAC");
        Named<Button>("SidebarSearch").PerformClick();
        await DownloadRow(grid, tracks[3], 3, ".flac");
    }

    private static void ClickCover(DataGridView grid, int row)
    {
        Rectangle cell = grid.GetCellDisplayRectangle(grid.Columns["Title"].Index, row, true);
        int mid = cell.Height / 2;
        for (int offset = 2; offset < cell.Width; offset++)
        {
            var cover = typeof(MainForm).GetMethod("IsTrackCoverPosition", Hidden);
            if (!(bool)cover.Invoke(form, new object[] { row, new Point(offset, mid) })) continue;
            int x = cell.Left + offset;
            int y = cell.Top + mid;
            IntPtr point = (IntPtr)((y << 16) | x);
            SendMessage(grid.Handle, 0x0201, (IntPtr)1, point);
            SendMessage(grid.Handle, 0x0202, IntPtr.Zero, point);
            return;
        }
        throw new InvalidOperationException("Could not locate the result cover.");
    }

    private static Task<bool> MakesProgress(string title)
    {
        return Until(() =>
        {
            var playback = Field<PlaybackSnapshot>("playback");
            return playback != null && playback.State == "Playing" && playback.PositionSeconds > 0.06
                && (playback.Title ?? "").StartsWith(title + " · ", StringComparison.Ordinal);
        }, 6500);
    }

    private static async Task DownloadRow(DataGridView grid, MusicItem track, int row, string extension)
    {
        var column = grid.Columns["Download"];
        if (!column.Visible)
        {
            Check("The search row downloads and verifies " + extension, false);
            return;
        }
        grid.CurrentCell = grid.Rows[row].Cells[column.Index];
        var key = new KeyEventArgs(Keys.Enter);
        typeof(Control).GetMethod("OnKeyDown", Hidden).Invoke(grid, new object[] { key });
        bool active = Field<bool>("downloading");
        var transfer = Optional<Control>("TransferProgressArea");
        Check("The search row shows download feedback for " + extension, active &&
            (ColumnVisible(grid, "ProgressText") || transfer != null && transfer.Visible));
        await Until(() => !Field<bool>("busy"), 18000);
        bool saved = key.Handled && track.State == "Completed" && File.Exists(track.FilePath) &&
            Path.GetExtension(track.FilePath) == extension && Path.GetDirectoryName(track.FilePath) == Path.Combine(output, "Downloads");
        Check("The search row downloads and verifies " + extension, saved, new
        {
            keyHandled = key.Handled, state = track.State, matchedExtension = Path.GetExtension(track.FilePath) == extension,
            error = saved || track.State != "Failed" ? null : track.Detail
        });
        Check("The search row returns to its idle layout after downloading " + extension,
            !ColumnVisible(grid, "ProgressText"));
    }

    private static ComboBox OpenFormat()
    {
        var sidebar = Named<Button>("SidebarSettings");
        var tab = Named<Button>("SettingsTabFiles");
        if (!tab.Visible) sidebar.PerformClick();
        if (!Visible("SettingsDownloadFormat")) tab.PerformClick();
        return Named<ComboBox>("SettingsDownloadFormat");
    }

    private static void VerifyReopenedFormat()
    {
        Check("Settings retains FLAC after a restart", Convert.ToString(OpenFormat().SelectedItem) == "FLAC");
    }

    private static MusicItem MakeFixture(string title, int frequency)
    {
        string directory = Path.Combine(output, "FixtureMusic");
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, title + ".wav");
        int rate = 16000, samples = rate * 8;
        using (var writer = new BinaryWriter(File.Create(path)))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + samples * 2);
            writer.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16);
            writer.Write((short)1); writer.Write((short)1);
            writer.Write(rate); writer.Write(rate * 2); writer.Write((short)2); writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(samples * 2);
            for (int index = 0; index < samples; index++)
                writer.Write((short)(Math.Sin(index * 2 * Math.PI * frequency / rate) * 1300));
        }
        MusicItem track = Field<LibraryStore>("library").ImportFile(path, title, "QA studio").ToMusicItem();
        track.DurationSeconds = 8;
        track.State = "Ready";
        return track;
    }

    private static async Task<bool> Until(Func<bool> condition, int milliseconds)
    {
        var timer = Stopwatch.StartNew();
        while (!condition() && timer.ElapsedMilliseconds < milliseconds) await Task.Delay(25);
        return condition();
    }

    private static bool ColumnVisible(DataGridView grid, string name)
    { return grid.Columns.Contains(name) && grid.Columns[name].Visible; }

    private static bool ContainsMenuItem(ToolStripItemCollection items, string name)
    {
        foreach (ToolStripItem item in items)
        {
            if (item.Name == name) return true;
            var dropDown = item as ToolStripDropDownItem;
            if (dropDown != null && ContainsMenuItem(dropDown.DropDownItems, name)) return true;
        }
        return false;
    }

    private static IEnumerable<Control> Descendants(Control root)
    {
        foreach (Control child in root.Controls)
        {
            yield return child;
            foreach (Control descendant in Descendants(child)) yield return descendant;
        }
    }

    private static T Named<T>(string name) where T : Control
    {
        T control = Optional<T>(name);
        if (control == null) throw new InvalidOperationException("Missing fixture control: " + name);
        return control;
    }

    private static T Optional<T>(string name) where T : Control
    { return form.Controls.Find(name, true).OfType<T>().FirstOrDefault(); }

    private static bool Visible(string name)
    {
        Control control = Optional<Control>(name);
        return control != null && control.Visible;
    }

    private static T Field<T>(string name)
    { return (T)typeof(MainForm).GetField(name, Hidden).GetValue(form); }

    private static void Call(string name, params object[] args)
    { typeof(MainForm).GetMethod(name, Hidden).Invoke(form, args); }

    private static void Check(string name, bool passed, object observation = null)
    { Checks.Add(new CheckResult { name = name, passed = passed, observation = observation }); }

    private static void Capture(string name)
    {
        using (var bitmap = new Bitmap(form.Width, form.Height))
        using (Graphics graphics = Graphics.FromImage(bitmap))
        {
            IntPtr dc = graphics.GetHdc();
            bool captured;
            try { captured = PrintWindow(form.Handle, dc, 2) || PrintWindow(form.Handle, dc, 0); }
            finally { graphics.ReleaseHdc(dc); }
            if (captured) bitmap.Save(Path.Combine(output, name), ImageFormat.Png);
            Check("Captured native " + name, captured);
        }
    }
}
