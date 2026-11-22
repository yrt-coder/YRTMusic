// YRT-GPT. Exercise native Home on a private Windows desktop.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class HomeWorkspaceAcceptance
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    private static readonly List<object> Checks = new List<object>();
    private static readonly string[] Groups = { "HomeLatestSearches", "HomePopularSearches", "HomeHotArtists" };
    private static bool allPassed = true;
    private static MainForm form;
    private static string evidence;
    private static bool live;
    private static string failure;
    private static object dataEvidence;
    private static object chartEvidence;
    private static object scrollEvidence;
    private static readonly Stopwatch startup = new Stopwatch();
    private static readonly TaskCompletionSource<bool> firstHomePaint =
        new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
    private static double constructedAt, loadAt, shownAt, firstHomePaintAt, firstPostedTurnAt;
    private static double? firstSnapshotApplyMilliseconds;
    private static string firstLoadingText;
    private static Size clientSize;
    private static int dpi;

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool PostMessage(IntPtr window, uint message, IntPtr wParam, IntPtr lParam);

    [STAThread]
    private static int Main(string[] args)
    {
        evidence = Path.GetFullPath(args[0]);
        string fixture = Path.Combine(evidence, "Data");
        live = args[2] == "live";
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            startup.Start();
            using (form = new MainForm(fixture, Path.Combine(fixture, "Downloads")))
            {
                constructedAt = startup.Elapsed.TotalMilliseconds;
                form.ShowInTaskbar = false;
                Named<Control>("HomeSourceHeading").Parent.Paint += delegate
                {
                    if (firstHomePaintAt != 0) return;
                    firstHomePaintAt = startup.Elapsed.TotalMilliseconds;
                    firstHomePaint.TrySetResult(true);
                };
                form.Load += delegate
                {
                    loadAt = startup.Elapsed.TotalMilliseconds;
                    firstLoadingText = Named<Control>("HomeStatus").Text;
                };
                form.Shown += delegate
                {
                    shownAt = startup.Elapsed.TotalMilliseconds;
                    form.BeginInvoke(new Action(async delegate
                    {
                        firstPostedTurnAt = startup.Elapsed.TotalMilliseconds;
                        try
                        {
                            await Task.WhenAny(firstHomePaint.Task, Task.Delay(2000));
                            Check("Home paints before the test injects a snapshot or requests a screen capture",
                                firstHomePaint.Task.IsCompleted);
                            await Run(args[4]);
                        }
                        catch (Exception error) { failure = error.ToString(); }
                        finally { Call("RequestExit"); }
                    }));
                };
                Application.Run(form);
            }
        }
        catch (Exception error) { failure = error.ToString(); }

        bool passed = allPassed && failure == null;
        File.WriteAllText(Path.Combine(evidence, "HomeWorkspaceAcceptance.json"), Json.Serialize(new
        {
            passed,
            applicationSha256 = args[1],
            mode = args[2],
            theme = args[3],
            language = args[4],
            dpi,
            clientSize = new { clientSize.Width, clientSize.Height },
            dataEvidence,
            chartEvidence,
            scrollEvidence,
            startupEvidence = new { constructedAt, loadAt, shownAt, firstHomePaintAt, firstPostedTurnAt,
                firstSnapshotApplyMilliseconds },
            failure,
            checks = Checks
        }));
        return passed ? 0 : 1;
    }

    private static async Task Run(string language)
    {
        var home = Named<Control>("HomeWorkspace");
        var sidebarHome = Named<Button>("SidebarHome");
        var sidebarSearch = Named<Button>("SidebarSearch");
        var sidebarFavorite = Named<Button>("SidebarFavorites");
        var source = Named<ComboBox>("SearchSource");
        var query = Named<TextBox>("SearchKeyword");
        var submit = Named<Button>("SubmitMusicSearch");
        var back = Named<Button>("WorkspaceBack");
        var forward = Named<Button>("WorkspaceForward");
        var player = Named<Control>("OnlinePlayerBar");
        var header = Named<Control>("HomeSourceHeading");
        var rankings = Named<Button>("HomeRankings");
        var more = Named<Button>("HomeMore");
        var status = Named<Control>("HomeStatus");
        clientSize = form.ClientSize;
        dpi = form.DeviceDpi;
        Check("Home is the visible startup workspace", home != null && home.Visible);
        Check("Home is accessible through its sidebar button", sidebarHome != null && sidebarHome.Visible &&
            !String.IsNullOrWhiteSpace(sidebarHome.AccessibleName ?? sidebarHome.Text));
        string expectedHeading;
        switch (language)
        {
            case "zh-CN": expectedHeading = "YRT音乐"; break;
            case "zh-TW": expectedHeading = "YRT音樂"; break;
            default: expectedHeading = "YRT Music"; break;
        }
        Check("The Home heading matches the localized app name", header != null &&
            header.Visible && header.Text == expectedHeading, new { expectedHeading, actual = header == null ? null : header.Text });
        Check("Rankings and More belong to the Home workspace", IsInside(rankings, home) && IsInside(more, home));
        Check("The status of loading, success or failure is part of Home", IsInside(status, home));
        Check("Home shows the search field and submit button, with source selection on the results page",
            source != null && query != null && submit != null && !source.Visible && query.Visible && submit.Visible);
        Check("The player remains visible with Home", player != null && player.Visible);
        Check("Startup Home is the first history page", back != null && forward != null && !back.Enabled && !forward.Enabled);
        Check("All three requested Home sections exist", Groups.All(name => IsInside(Named<Control>(name), home)));
        if (!allPassed) return;

        Capture("Home-startup.png");
        object snapshot;
        if (live)
        {
            snapshot = await WaitForSnapshot();
            Check("Startup reached a live snapshot", snapshot != null,
                new { status = status.Text });
            if (snapshot == null) return;
        }
        else
        {
            Call("CancelHomeRequest");
            snapshot = BuildFixture(extraRows: 8, extraLatest: 17);
            var timer = Stopwatch.StartNew();
            Call("ApplyHomeSnapshot", snapshot);
            firstSnapshotApplyMilliseconds = timer.Elapsed.TotalMilliseconds;
        }

        VerifyDisplayedSnapshot(snapshot, home);
        await VerifyNativeScroll(snapshot, sidebarHome, language);
        VerifyCardColors();
        VerifyMenus(rankings, more);
        Capture("Home.png");
        VerifyMenuCorners(rankings, more);
        VerifyCompactHome(snapshot, home);
        if (live) await VerifyLiveChart(snapshot, home, rankings);

        await WaitForLibraryStartup();
        sidebarSearch.PerformClick();
        Check("Search still shows its source and text controls", !home.Visible && source.Visible && query.Visible);
        query.Text = "fixture-history-query";
        if (source.Items.Count > 1) source.SelectedIndex = 1;
        int selectedSource = source.SelectedIndex;
        Check("Search is reached through the regular history", back.Enabled && !forward.Enabled);
        back.PerformClick();
        Check("Back restores Home", home.Visible && query.Visible && !source.Visible && !back.Enabled && forward.Enabled);
        forward.PerformClick();
        Check("Forward restores the existing search context", !home.Visible && source.Visible &&
            source.SelectedIndex == selectedSource && query.Text == "fixture-history-query");
        sidebarFavorite.PerformClick();
        Check("Home and search are hidden in the library", !home.Visible && !source.Visible && !query.Visible);
        sidebarHome.PerformClick();
        Check("The sidebar brings Home back without hiding the player", home.Visible && player.Visible &&
            !source.Visible && query.Visible);
        VerifyDisplayedSnapshot(snapshot, home);
        if (live)
        {
            object top = ((IEnumerable)Property(snapshot, "LatestSearches")).Cast<object>().First();
            Named<Button>("HomeLatestSearchesEntry0").PerformClick();
            Check("The live site entry opens native Gequhai Search with its original term",
                !home.Visible && source.Visible && source.SelectedIndex == 0 && query.Visible &&
                query.Text == Convert.ToString(Property(top, "SearchTerm")) &&
                !Application.OpenForms.Cast<Form>().Any(window => window != form && window.Visible));
        }
        else
        {
            sidebarSearch.PerformClick();
            source.SelectedIndex = 2;
            sidebarHome.PerformClick();
            query.Text = " ";
            submit.PerformClick();
            Check("Submitting an empty Home query keeps Home open", home.Visible);
            query.Text = "https://127.0.0.1:1/fixture-home-search.wav";
            Check("Typing in the Home search field keeps Home open until submission", home.Visible && !source.Visible);
            submit.PerformClick();
            var results = Named<DataGridView>("SearchResults");
            Check("Home search submits into the existing results view using the selected source",
                !home.Visible && source.Visible && source.SelectedIndex == 2 &&
                results != null && results.Visible && results.Rows.Count == 1 &&
                Convert.ToString(Property(results.Rows[0].DataBoundItem, "Title")) == "fixture-home-search");
            sidebarHome.PerformClick();
            query.Text = "https://127.0.0.1:1/fixture-home-enter.wav";
            query.Focus();
            bool posted = PostMessage(query.Handle, 0x0100, new IntPtr((int)Keys.Enter), IntPtr.Zero);
            await Task.Delay(120);
            Check("Enter in the Home search field opens the same results view",
                posted && !home.Visible && source.Visible && results.Rows.Count == 2 &&
                results.Rows.Cast<DataGridViewRow>().Any(row =>
                    Convert.ToString(Property(row.DataBoundItem, "Title")) == "fixture-home-enter"));
        }
    }

    private static async Task<object> WaitForSnapshot()
    {
        var field = typeof(MainForm).GetField("homeSnapshot", Hidden);
        if (field == null) return null;
        var timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < 25000)
        {
            object snapshot = field.GetValue(form);
            if (snapshot != null) return snapshot;
            await Task.Delay(120);
        }
        return null;
    }

    private static async Task WaitForLibraryStartup()
    {
        var field = typeof(MainForm).GetField("libraryOperation", Hidden);
        var timer = Stopwatch.StartNew();
        while (field != null && (bool)field.GetValue(form) && timer.ElapsedMilliseconds < 3000)
            await Task.Delay(20);
    }

    private static async Task VerifyLiveChart(object snapshot, Control home, Button rankings)
    {
        object sourceLink = ((IEnumerable)Property(snapshot, "Rankings")).Cast<object>().FirstOrDefault(link =>
            ((Uri)Property(link, "Uri")).AbsolutePath.TrimEnd('/') == "/hot-music");
        rankings.PerformClick();
        ContextMenuStrip menu = rankings.ContextMenuStrip;
        ToolStripItem item = sourceLink == null || menu == null ? null : menu.Items.Cast<ToolStripItem>()
            .FirstOrDefault(command => command.Text == Convert.ToString(Property(sourceLink, "Label")));
        Check("The native dropdown exposes the Gequhai-published hot music chart", item != null && menu.Visible);
        if (item == null) { if (menu != null) menu.Close(); return; }

        var heading = Named<Control>("HomeHotArtistsTitle");
        string previousHeading = heading.Text;
        string previousFirst = Named<Control>("HomeHotArtistsEntry0").Text;
        item.PerformClick();
        menu.Close();
        var wait = Stopwatch.StartNew();
        while (heading.Text == previousHeading && wait.ElapsedMilliseconds < 18000)
            await Task.Delay(120);
        var entries = Descendants(Named<Control>("HomeHotArtists"))
            .Where(control => control.Name.StartsWith("HomeHotArtistsEntry", StringComparison.Ordinal)).ToArray();
        bool displayed = home.Visible && heading.Text != previousHeading && entries.Length > 0 &&
            entries[0].Text != previousFirst && !Application.OpenForms.Cast<Form>().Any(window => window != form && window.Visible);
        chartEvidence = new { path = ((Uri)Property(sourceLink, "Uri")).AbsolutePath, title = heading.Text,
            rowCount = entries.Length, first = entries.Length == 0 ? null : entries[0].Text };
        Check("The hot music chart loads real entries inside the same workspace", displayed, chartEvidence);
        if (displayed) Capture("Home-hot-chart.png");
        rankings.PerformClick();
        ToolStripItem restore = menu.Items.Find("HomeRankArtists", true).SingleOrDefault();
        if (restore != null) restore.PerformClick();
        menu.Close();
        var restored = Named<Control>("HomeHotArtistsEntry0");
        Check("The dropdown restores the original homepage artist chart", restored != null &&
            heading.Text == previousHeading && restored.Text == previousFirst);
    }

    private static async Task VerifyNativeScroll(object original, Button sidebarHome, string language)
    {
        string expected = language == "zh-CN" ? "正在加载" : language == "zh-TW" ? "正在載入" : "Loading";
        Check("The startup loading message contains only the loading status", firstLoadingText != null &&
            firstLoadingText.TrimEnd('.', '…') == expected, new { expected, actual = firstLoadingText });

        var viewport = Named<Panel>("HomeScroll");
        object tall = BuildFixture(26);
        try
        {
            sidebarHome.Focus();
            var watch = Stopwatch.StartNew();
            Call("ApplyHomeSnapshot", tall);
            watch.Stop();
            int contentRange = viewport.VerticalScroll.Maximum;
            bool scrollbarImmediatelyAvailable = viewport.VerticalScroll.Visible &&
                contentRange > viewport.ClientSize.Height;
            Check("A tall snapshot exposes the vertical scroll range as soon as it is applied",
                scrollbarImmediatelyAvailable, new { maximum = contentRange, height = viewport.ClientSize.Height });

            viewport.AutoScrollPosition = Point.Empty;
            var entry = Named<Button>("HomeLatestSearchesEntry0");
            Point overEntry = entry.PointToScreen(new Point(entry.Width / 2, entry.Height / 2));
            Point overSidebar = sidebarHome.PointToScreen(new Point(sidebarHome.Width / 2, sidebarHome.Height / 2));
            bool postedFromSidebar = QueueWheel(sidebarHome, overEntry, -120);
            await Task.Delay(60);
            int viaFocus = -viewport.AutoScrollPosition.Y;
            Check("A queued wheel over Home scrolls immediately when the sidebar owns the wheel message",
                postedFromSidebar && viaFocus > 0, new { position = viaFocus, focus = sidebarHome.Focused });

            viewport.AutoScrollPosition = Point.Empty;
            bool postedFromEntry = QueueWheel(entry, overEntry, -120);
            await Task.Delay(60);
            int viaEntry = -viewport.AutoScrollPosition.Y;
            Check("A queued wheel over a Home entry scrolls when Windows routes to the hovered control",
                postedFromEntry && viaEntry > 0, new { position = viaEntry });
            int beforeOutside = -viewport.AutoScrollPosition.Y;
            bool postedOutside = QueueWheel(sidebarHome, overSidebar, -120);
            await Task.Delay(50);
            Check("A wheel outside Home leaves its scroll position alone", postedOutside &&
                -viewport.AutoScrollPosition.Y == beforeOutside);
            scrollEvidence = new { snapshotApplyMilliseconds = watch.Elapsed.TotalMilliseconds, contentRange,
                viewportHeight = viewport.ClientSize.Height, viaFocus, viaEntry };
        }
        finally
        {
            viewport.AutoScrollPosition = Point.Empty;
            Call("ApplyHomeSnapshot", original);
        }
    }

    private static bool QueueWheel(Control receiver, Point at, short delta)
    {
        int packedPoint = (at.X & 0xffff) | ((at.Y & 0xffff) << 16);
        return PostMessage(receiver.Handle, 0x020A, new IntPtr(delta << 16), new IntPtr(packedPoint));
    }

    private static object BuildFixture(int extraRows = 0, int extraLatest = 0)
    {
        Assembly app = typeof(MainForm).Assembly;
        Type snapshot = app.GetType("YrtMusic.GequhaiHomeSnapshot", true);
        Type entry = app.GetType("YrtMusic.GequhaiHomeEntry", true);
        Type link = app.GetType("YrtMusic.GequhaiHomeLink", true);
        Array latest = Array.CreateInstance(entry, 3 + extraLatest);
        Array popular = Array.CreateInstance(entry, 2 + extraRows);
        Array artists = Array.CreateInstance(entry, 2 + extraRows);
        string[] recent = { "午夜车站", "After Rain", "远山" };
        string[] trends = { "雨和灯火", "Between the Lines" };
        string[] names = { "林间小组", "Quiet Avenue" };
        for (int i = 0; i < recent.Length; i++)
            latest.SetValue(Create(entry, recent[i], recent[i], null), i);
        for (int i = recent.Length; i < latest.Length; i++)
        {
            string search = "Recent query " + (i + 1);
            latest.SetValue(Create(entry, search, search, null), i);
        }
        for (int i = 0; i < trends.Length; i++)
            popular.SetValue(Create(entry, trends[i], trends[i], i + 1), i);
        for (int i = 0; i < names.Length; i++)
            artists.SetValue(Create(entry, names[i], names[i], i + 1), i);
        for (int i = 2; i < artists.Length; i++)
        {
            string trend = "Trend " + (i + 1), artist = "Artist " + (i + 1);
            popular.SetValue(Create(entry, trend, trend, i + 1), i);
            artists.SetValue(Create(entry, artist, artist, i + 1), i);
        }
        return Create(snapshot, latest, popular, artists, Array.CreateInstance(link, 0), Array.CreateInstance(link, 0));
    }

    private static void VerifyDisplayedSnapshot(object snapshot, Control home)
    {
        var total = new Dictionary<string, int>();
        var samples = new Dictionary<string, string>();
        foreach (string group in Groups)
        {
            IEnumerable entries = (IEnumerable)Property(snapshot, group.Substring(4));
            var sourceEntries = entries.Cast<object>().ToArray();
            total.Add(group, sourceEntries.Length);
            if (sourceEntries.Length > 0)
                samples.Add(group, Convert.ToString(Property(sourceEntries[0], "Label")));
            var first = Named<Control>(group + "Entry0");
            var holder = Named<Control>(group);
            Check(group + " shows data from the displayed snapshot",
                sourceEntries.Length > 0 && IsInside(first, holder) && first.Visible &&
                Descendants(first).Prepend(first).Any(control => control.Text.IndexOf(samples[group], StringComparison.Ordinal) >= 0));
            Check(group + " keeps every snapshot entry available in its section",
                holder != null && Descendants(holder)
                    .Where(control => control.Name.StartsWith(group + "Entry", StringComparison.Ordinal))
                    .Select(control => control.Text).SequenceEqual(sourceEntries.Select(entry => Convert.ToString(Property(entry, "Label")))));
            if (sourceEntries.Length > 0 && group != "HomeLatestSearches")
            {
                object rank = Property(sourceEntries[0], "Rank");
                Check(group + " conveys its source rank in the accessible name", rank != null && first != null &&
                    (first.AccessibleName ?? "").StartsWith(rank + ". ", StringComparison.Ordinal));
            }
        }
        dataEvidence = new { total, firstLabels = samples };
        Rectangle area = home.RectangleToScreen(home.ClientRectangle);
        var headline = Named<Control>("HomeSourceHeading");
        var rankButton = Named<Control>("HomeRankings");
        var moreButton = Named<Control>("HomeMore");
        Rectangle[] bounds = new[] { headline, rankButton, moreButton }
            .Select(control => control.RectangleToScreen(control.ClientRectangle)).ToArray();
        Check("The source heading and both toolbar controls fit inside the Home width",
            bounds.All(item => item.Left >= area.Left && item.Right <= area.Right) &&
            !bounds[0].IntersectsWith(bounds[1]) && !bounds[0].IntersectsWith(bounds[2]) &&
            !bounds[1].IntersectsWith(bounds[2]),
            new { home = area.ToString(), heading = bounds[0].ToString(), rank = bounds[1].ToString(), more = bounds[2].ToString() });
        Check("The source brand label fits without truncation",
            TextRenderer.MeasureText(headline.Text, headline.Font).Width <= bounds[0].Width);
    }

    private static void VerifyCardColors()
    {
        Control[] groups = Groups.Select(Named<Control>).ToArray();
        if (!SystemInformation.HighContrast)
            Check("The three sections have distinct background colors",
                groups.Select(group => group.BackColor.ToArgb()).Distinct().Count() == groups.Length);

        Type palette = typeof(MainForm).Assembly.GetType("YrtMusic.ThemePalette", true);
        MethodInfo contrast = palette.GetMethod("ContrastRatio", BindingFlags.Public | BindingFlags.Static);
        foreach (Control group in groups)
        {
            var heading = Named<Control>(group.Name + "Title");
            var ratio = (double)contrast.Invoke(null, new object[] { heading.ForeColor, group.BackColor });
            Check(group.Name + " section heading has at least 4.5:1 contrast",
                ratio >= 4.5, new { ratio });
        }
    }

    private static void VerifyMenus(Button rankings, Button more)
    {
        VerifyMenu(rankings, "HomeRankPopular", "HomeRankArtists");
        VerifyMenu(more, "HomeMoreLatest", "HomeMoreRefresh");
    }

    private static void VerifyMenu(Button button, params string[] commandNames)
    {
        button.PerformClick();
        ContextMenuStrip menu = button.ContextMenuStrip;
        Check(button.Name + " opens a menu embedded in the app",
            menu != null && menu.Visible && menu.SourceControl == button);
        if (menu == null) return;
        foreach (string command in commandNames)
        {
            var item = menu.Items.Find(command, true).FirstOrDefault();
            Check(command + " is present and enabled", item != null && item.Enabled);
        }
        if (menu.Visible) Capture(button.Name + ".png", menu);
        menu.Close();
    }

    private static void VerifyMenuCorners(params Button[] buttons)
    {
        string path = Path.Combine(evidence, "Home.png");
        if (!File.Exists(path)) { Check("Native Home screenshot is available", false); return; }
        using (var image = new Bitmap(path))
        {
            foreach (Button button in buttons)
            {
                Point windowOrigin = form.Location;
                Point pill = button.PointToScreen(Point.Empty);
                int x = pill.X - windowOrigin.X + 2;
                int y = pill.Y - windowOrigin.Y;
                if (!new Rectangle(Point.Empty, image.Size).Contains(new Rectangle(x, y - 4, 1, 7)))
                { Check(button.Name + " corner is measurable in the native capture", false); continue; }
                Color outside = image.GetPixel(x, y - 4);
                Color corner = image.GetPixel(x, y + 2);
                int difference = Math.Abs(outside.R - corner.R) + Math.Abs(outside.G - corner.G) + Math.Abs(outside.B - corner.B);
                Check(button.Name + " rounded corner blends into the banner", difference <= 10,
                    new { x, y, outside = outside.ToArgb(), corner = corner.ToArgb(), difference });
            }
        }
    }

    private static void VerifyCompactHome(object snapshot, Control home)
    {
        Size full = form.Size;
        int minimum = form.MinimumSize.Width;
        if (minimum <= 0 || minimum >= full.Width) return;
        try
        {
            form.Size = new Size(minimum, full.Height);
            form.PerformLayout();
            home.PerformLayout();
            VerifyDisplayedSnapshot(snapshot, home);
            Rectangle latest = Named<Control>("HomeLatestSearches").Bounds;
            Rectangle popular = Named<Control>("HomePopularSearches").Bounds;
            Rectangle artists = Named<Control>("HomeHotArtists").Bounds;
            Check("At minimum window width sections remain separate and readable",
                !latest.IntersectsWith(popular) && !latest.IntersectsWith(artists) && !popular.IntersectsWith(artists),
                new { width = form.ClientSize.Width, latest = latest.ToString(), popular = popular.ToString(), artists = artists.ToString() });
            Capture("Home-compact.png");
        }
        finally
        {
            form.Size = full;
            form.PerformLayout();
            home.PerformLayout();
        }
    }

    private static object Create(Type type, params object[] args)
    { return Activator.CreateInstance(type, Instance, null, args, null); }

    private static object Property(object owner, string name)
    {
        var property = owner.GetType().GetProperty(name, Instance);
        if (property != null) return property.GetValue(owner, null);
        var field = owner.GetType().GetField(name, Instance);
        if (field != null) return field.GetValue(owner);
        throw new MissingMemberException(owner.GetType().FullName, name);
    }

    private static T Named<T>(string name) where T : Control
    { return form.Controls.Find(name, true).OfType<T>().SingleOrDefault(); }

    private static object Call(string method, params object[] args)
    { return typeof(MainForm).GetMethod(method, Hidden).Invoke(form, args); }

    private static bool IsInside(Control child, Control parent)
    {
        if (child == null || parent == null) return false;
        for (Control current = child.Parent; current != null; current = current.Parent)
            if (current == parent) return true;
        return false;
    }

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (Control descendant in Descendants(child)) yield return descendant;
        }
    }

    private static void Check(string name, bool passed, object detail = null)
    {
        allPassed &= passed;
        Checks.Add(new { name, passed, detail });
    }

    private static void Capture(string name, Control control = null)
    {
        control = control ?? form;
        control.Update();
        using (var screenshot = new Bitmap(control.Width, control.Height))
        using (Graphics canvas = Graphics.FromImage(screenshot))
        {
            IntPtr dc = canvas.GetHdc();
            bool rendered;
            try { rendered = PrintWindow(control.Handle, dc, 2) || PrintWindow(control.Handle, dc, 0); }
            finally { canvas.ReleaseHdc(dc); }
            if (rendered) screenshot.Save(Path.Combine(evidence, name), ImageFormat.Png);
        }
    }
}
