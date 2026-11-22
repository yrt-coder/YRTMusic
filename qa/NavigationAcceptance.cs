// YRT-GPT. Exercise the built Windows workspace on an inactive desktop.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class NavigationAcceptance
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Query = "navigation-fixture-query";
    private const string InvalidAudioLink = "navigation-fixture-not-a-url";
    private static readonly string[] Pages = { "Favorites", "Recent", "Local", "Playlist", "Settings", "Search" };
    private static readonly List<object> Checks = new List<object>();
    private static readonly List<object> Samples = new List<object>();
    private static MainForm form;
    private static DataGridView grid;
    private static ComboBox source;
    private static TextBox query;
    private static Button search;
    private static Control searchRow;
    private static Panel settings, workspace, navigation;
    private static Control player;
    private static Dictionary<string, Button> sidebar;
    private static Size userSize;
    private static int trackCount, rounds;
    private static string failure, evidence, fixtureData;
    private static bool failed;

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr window, IntPtr deviceContext, uint options);

    [STAThread]
    private static int Main(string[] args)
    {
        fixtureData = args[0];
        string report = args[1];
        evidence = Path.GetDirectoryName(report);
        trackCount = Int32.Parse(args[2]);
        rounds = Int32.Parse(args[3]);
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            using (form = new MainForm(fixtureData, Path.Combine(fixtureData, "Downloads")))
            {
                form.ShowInTaskbar = false;
                form.Shown += async delegate
                {
                    try { await Run(); }
                    catch (Exception error) { failure = error.ToString(); }
                    finally { Call("RequestExit"); }
                };
                Application.Run(form);
            }
        }
        catch (Exception error) { failure = error.ToString(); }

        bool passed = failure == null && !failed;
        string json = new JavaScriptSerializer().Serialize(new
        {
            passed, failure, fixtureTracksPerList = trackCount, rounds,
            clientSize = new { userSize.Width, userSize.Height }, checks = Checks, samples = Samples
        });
        File.WriteAllText(report, json);
        return failure != null ? 2 : passed ? 0 : 1;
    }

    private static async Task Run()
    {
        grid = Named<DataGridView>("SearchResults");
        source = Named<ComboBox>("SearchSource");
        query = Named<TextBox>("SearchKeyword");
        search = Field<Button>("search");
        searchRow = source.Parent;
        settings = Named<Panel>("SettingsPage");
        workspace = Named<Panel>("WorkspaceContent");
        navigation = Named<Panel>("WorkspaceSidebar");
        player = Named<Control>("OnlinePlayerBar");
        sidebar = Pages.ToDictionary(page => page, page => Named<Button>("Sidebar" + page));
        await Until(() => !Field<bool>("libraryOperation"), "initial library cleanup");
        var back = Named<Button>("WorkspaceBack");
        var forward = Named<Button>("WorkspaceForward");
        Check("History", "Initial Home has no preceding or following route",
            Named<Control>("HomeWorkspace").Visible && !back.Enabled && !forward.Enabled);
        sidebar["Search"].PerformClick();

        source.SelectedIndex = 1;
        query.Text = Query;
        if (trackCount > 0)
        {
            MusicItem[] tracks = new JavaScriptSerializer().Deserialize<MusicItem[]>(
                File.ReadAllText(Path.Combine(fixtureData, "search-results.json")));
            Call("AppendSearchRows", new object[] { tracks });
        }

        form.ClientSize = new Size(form.ClientSize.Width + 104, form.ClientSize.Height + 54);
        userSize = form.ClientSize;
        CheckPage("Search");
        CheckChrome();
        await CheckWorkspaceHistory();
        CheckSettingsShortcut();

        string previous = "Search";
        for (int round = 0; round <= rounds; round++)
        {
            foreach (string page in Pages)
            {
                form.ClientSize = userSize;
                var stopwatch = Stopwatch.StartNew();
                sidebar[page].PerformClick();
                double clickMs = stopwatch.Elapsed.TotalMilliseconds;
                await Until(() => IsPageReady(page), page);
                form.Update();
                if (page == "Settings") settings.Update(); else grid.Update();
                double readyMs = stopwatch.Elapsed.TotalMilliseconds;
                Samples.Add(new { from = previous, to = page, round, clickMs, readyMs });
                if (round == 0) CheckPage(page);
                previous = page;
            }
        }

        if (trackCount > 0)
        {
            Capture("Search");
            foreach (string page in new[] { "Recent", "Playlist", "Settings" })
            {
                sidebar[page].PerformClick();
                await Until(() => IsPageReady(page), page + " screenshot");
                Capture(page);
            }
        }
        await CheckRecycleDate();
        await CheckCompactSidebar();
        await CheckRefreshShortcut();
    }

    private static async Task CheckWorkspaceHistory()
    {
        Button back = Named<Button>("WorkspaceBack"), forward = Named<Button>("WorkspaceForward");
        Check("History", "Search follows Home and the arrows have accessible names",
            back.Enabled && !forward.Enabled && !String.IsNullOrWhiteSpace(back.AccessibleName) &&
            !String.IsNullOrWhiteSpace(forward.AccessibleName));
        Rectangle navigationBounds = back.RectangleToScreen(back.ClientRectangle);
        Rectangle nextBounds = forward.RectangleToScreen(forward.ClientRectangle);
        Rectangle queryBounds = query.RectangleToScreen(query.ClientRectangle);
        Check("History", "Back and Forward sit to the left of Search without overlap",
            navigationBounds.Right <= nextBounds.Left && nextBounds.Right <= queryBounds.Left,
            new { back = navigationBounds.ToString(), forward = nextBounds.ToString(), search = queryBounds.ToString() });

        sidebar["Favorites"].PerformClick();
        sidebar["Favorites"].PerformClick();
        back.PerformClick();
        await Until(() => IsPageReady("Search"), "back to Search after a repeated page");
        Check("History", "A repeated page does not duplicate history; Search restores query, source and results",
            back.Enabled && forward.Enabled && query.Text == Query && source.SelectedIndex == 1 && grid.RowCount == trackCount);
        back.PerformClick();
        Check("History", "One more Back returns to the initial Home",
            Named<Control>("HomeWorkspace").Visible && query.Visible && !source.Visible && !back.Enabled && forward.Enabled);
        forward.PerformClick();
        await Until(() => IsPageReady("Search"), "forward to Search from Home");
        Message message = new Message();
        var keyHandler = typeof(MainForm).GetMethod("ProcessCmdKey", Hidden);
        bool usesShortcut = (bool)keyHandler.Invoke(form, new object[] { message, Keys.Alt | Keys.Right });
        await Until(() => IsPageReady("Favorites"), "keyboard Forward to Favorites");
        Check("History", "Alt+Right goes forward and disables Forward at the end", usesShortcut && back.Enabled && !forward.Enabled);

        sidebar["Local"].PerformClick();
        Named<Button>("DownloadedTab").PerformClick();
        sidebar["Settings"].PerformClick();
        Named<Button>("SettingsTabFiles").PerformClick();
        back.PerformClick();
        Check("History", "Back restores the previous Settings tab", settings.Visible && Field<object>("settingsSection").ToString() == "General");
        back.PerformClick();
        Check("History", "Back restores the previously visited local tab", !settings.Visible && Field<string>("libraryPage") == "Downloaded");
        back.PerformClick();
        Check("History", "Back visits Local independently of Downloaded", Field<string>("libraryPage") == "Local");
        sidebar["Recent"].PerformClick();
        await Until(() => IsPageReady("Recent"), "branch to Recently played");
        Check("History", "A new navigation prunes the old Forward branch", back.Enabled && !forward.Enabled);

        sidebar["Playlist"].PerformClick();
        if (trackCount > 0)
        {
            ComboBox picker = Named<ComboBox>("PlaylistPicker");
            string originalPlaylist = Field<string>("openPlaylistId");
            picker.SelectedIndex = 1;
            string secondPlaylist = Field<string>("openPlaylistId");
            back.PerformClick();
            Check("History", "Back restores the previously selected playlist", originalPlaylist != secondPlaylist &&
                Field<string>("openPlaylistId") == originalPlaylist && picker.SelectedIndex == 0);
            forward.PerformClick();
            Check("History", "Forward restores the explicitly selected second playlist",
                Field<string>("openPlaylistId") == secondPlaylist && picker.SelectedIndex == 1);
        }
        Named<Button>("FavoritePlaylistsTab").PerformClick();
        back.PerformClick();
        Check("History", "Back restores the ordinary Playlists view from Favorite Playlists",
            Field<string>("libraryPage") == "Playlist" && !Field<bool>("favoritePlaylistsOnly"));
        forward.PerformClick();
        Check("History", "Forward restores Favorite Playlists", Field<bool>("favoritePlaylistsOnly"));

        sidebar["Settings"].PerformClick();
        Named<Button>("OpenLyricsDisplay").PerformClick();
        Check("History", "Expanded lyrics temporarily hide the history controls", !back.Visible && !forward.Visible);
        Named<Button>("OpenLyricsDisplay").PerformClick();
        Check("History", "Closing lyrics restores the same Settings route", settings.Visible && back.Visible && !forward.Enabled);
        back.PerformClick();
        Check("History", "Lyrics added no step between Settings and Favorite Playlists", !settings.Visible &&
            Field<string>("libraryPage") == "Playlist" && Field<bool>("favoritePlaylistsOnly"));
        sidebar["Search"].PerformClick();
        await Until(() => IsPageReady("Search"), "return to Search after testing history");
    }

    private static bool IsPageReady(string page)
    {
        if (page == "Settings") return settings.Visible;
        return !settings.Visible && grid.Visible && Field<string>("libraryPage") == page && grid.RowCount == trackCount;
    }

    private static async Task Until(Func<bool> ready, string name)
    {
        await Task.Yield();
        var wait = Stopwatch.StartNew();
        while (!ready())
        {
            if (wait.ElapsedMilliseconds >= 5000)
                throw new InvalidOperationException(name + " did not become ready; grid rows: " + grid.RowCount);
            await Task.Delay(5);
        }
    }

    private static void CheckPage(string page)
    {
        bool isSearch = page == "Search";
        CheckShell(page);
        Check(page, "search toolbar visibility", source.Visible == isSearch && query.Visible == isSearch &&
            search.Visible == isSearch,
            new { source = source.Visible, query = query.Visible, button = search.Visible });

        if (page == "Settings")
        {
            Check(page, "settings starts at the top of its workspace", settings.Visible && settings.Top == 0,
                new { settings.Top, settings.Height });
        }
        else
        {
            var layout = searchRow.Parent as TableLayoutPanel;
            int searchHeight = layout == null ? 0 : layout.Name == "WorkspaceTopBar" ?
                (searchRow.Visible ? searchRow.Height : 0) : layout.GetRowHeights()[layout.GetRow(searchRow)];
            Check(page, "search row occupies space only on Search", isSearch ? searchHeight > 0 : searchHeight == 0,
                searchHeight);
            Check(page, "results grid and source column remain visible",
                grid.Visible && grid.Columns["Provider"].Visible && grid.Columns["Provider"].HeaderText == "Source" &&
                grid.Columns["SongActions"].Visible && grid.ContextMenuStrip != null,
                new { grid.RowCount, sourceHeader = grid.Columns["Provider"].HeaderText });
            if (trackCount > 0)
            {
                CheckRow(page);
                CheckFullCellText(page);
            }
        }

        Check(page, "preserves the user-resized window", form.ClientSize == userSize,
            new { actual = form.ClientSize.ToString(), expected = userSize.ToString() });
        if (isSearch)
        {
            Check(page, "retains the pending query and source choice", query.Text == Query && source.SelectedIndex == 1,
                new { query = query.Text, source = source.SelectedItem });
            CheckSearchControlOrder(page, "Music source");
        }
    }

    private static void CheckSearchControlOrder(string page, string accessibleName)
    {
        Rectangle queryBounds = query.RectangleToScreen(query.ClientRectangle);
        Rectangle sourceBounds = source.RectangleToScreen(source.ClientRectangle);
        Rectangle searchBounds = search.RectangleToScreen(search.ClientRectangle);
        Control field = Named<Control>("SearchField"), topBar = Named<Control>("WorkspaceTopBar");
        Rectangle fieldBounds = field.RectangleToScreen(field.ClientRectangle);
        Rectangle topBounds = topBar.RectangleToScreen(topBar.ClientRectangle);
        int center = fieldBounds.Top + fieldBounds.Bottom;
        int tolerance = 2 * (int)Math.Ceiling(form.DeviceDpi / 96d);
        bool sameCenter = new[] { queryBounds, searchBounds, sourceBounds }
            .All(bounds => Math.Abs(bounds.Top + bounds.Bottom - center) <= tolerance);
        string[] labels = searchRow.Controls.OfType<Label>().Where(label => label.Visible)
            .Select(label => label.Text).ToArray();
        Check(page, "The query and right-side search button share a centered pill before the external source selector",
            query.Visible && source.Visible && search.Visible && sameCenter &&
            fieldBounds.Contains(queryBounds) && fieldBounds.Contains(searchBounds) &&
            topBounds.Contains(sourceBounds) && queryBounds.Right <= searchBounds.Left && fieldBounds.Right <= sourceBounds.Left,
            new { field = fieldBounds.ToString(), query = queryBounds.ToString(), source = sourceBounds.ToString(),
                button = searchBounds.ToString(), topBar = topBounds.ToString() });
        Check(page, "The source selector has a localized accessible name with no separate visible label",
            labels.Length == 0 && source.AccessibleName == accessibleName && source.AccessibilityObject.Name == accessibleName,
            new { visibleLabels = labels, source.AccessibleName, accessibilityObject = source.AccessibilityObject.Name });
    }

    private static void CheckRow(string page)
    {
        DataGridViewRow row = grid.Rows[0];
        var song = (MusicItem)row.DataBoundItem;
        string expectedProvider = ExpectedProvider((MusicItem)row.DataBoundItem);
        string expectedTitlePrefix = "Fixture " + expectedProvider + " ";
        string displayedProvider = Convert.ToString(row.Cells["Provider"].FormattedValue);
        Check(page, "populated content shows the source of the displayed song",
            displayedProvider == expectedProvider && song.Title.StartsWith(expectedTitlePrefix, StringComparison.Ordinal),
            new { song.Title, displayedProvider });

        var menu = grid.ContextMenuStrip;
        try
        {
            int column = grid.Columns["SongActions"].Index;
            Rectangle bounds = grid.GetCellDisplayRectangle(column, 0, false);
            typeof(DataGridView).GetMethod("OnCellMouseEnter", Hidden).Invoke(grid, new object[] { new DataGridViewCellEventArgs(column, 0) });
            typeof(DataGridView).GetMethod("OnCellMouseClick", Hidden).Invoke(grid, new object[] {
                new DataGridViewCellMouseEventArgs(column, 0, bounds.Width / 2, bounds.Height / 2,
                    new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0)) });
            string[] enabled = menu.Items.OfType<ToolStripMenuItem>().Where(item => item.Enabled).Select(item => item.Text).ToArray();
            var contextSong = Field<MusicItem>("contextItem");
            Check(page, "the row action opens a menu for the displayed song", menu.Visible &&
                contextSong == song && enabled.Contains("Play next") && enabled.Contains("Add to playlist"),
                new { menu.Visible, context = contextSong == null ? null : contextSong.Title, enabled });
        }
        finally { menu.Close(); }
    }

    private static string ExpectedProvider(MusicItem song)
    {
        switch (song.ProviderId)
        {
            case "youtube": return "YouTube";
            case "gequhai": return "gequhai";
            case "direct": return "Audio link";
            case "local": return "Local";
            default: throw new InvalidOperationException("Unexpected fixture provider " + song.ProviderId);
        }
    }

    private static void CheckShell(string page)
    {
        Point workTop = workspace.PointToScreen(Point.Empty);
        Point navTop = navigation.PointToScreen(Point.Empty);
        Point playerTop = player.PointToScreen(Point.Empty);
        Control chrome = form.Controls.Find("WorkspaceTopBar", true).SingleOrDefault();
        int top = chrome == null ? workTop.Y : chrome.PointToScreen(Point.Empty).Y;
        int logicalWidth = (int)Math.Round(navigation.Width * 96d / form.DeviceDpi);
        Check(page, "player aligns to both edges of the content workspace",
            player.Visible && playerTop.X == workTop.X && player.Width == workspace.Width,
            new { leftDelta = playerTop.X - workTop.X, widthDelta = player.Width - workspace.Width, dpi = form.DeviceDpi });
        Check(page, "sidebar spans alongside the full-height content and player",
            navTop.Y == top && navTop.Y + navigation.Height == playerTop.Y + player.Height &&
            navTop.X + navigation.Width <= workTop.X,
            new { sidebarHeight = navigation.Height, playerHeight = player.Height, bottomDelta = navTop.Y +
                navigation.Height - playerTop.Y - player.Height, sidebarPixels = navigation.Width, logicalWidth });
    }

    private static void CheckFullCellText(string page)
    {
        foreach (DataGridViewRow row in grid.Rows.Cast<DataGridViewRow>().Take(3))
        {
            var song = (MusicItem)row.DataBoundItem;
            CheckCellText(page, row.Cells["Provider"], ExpectedProvider(song));
            if (page == "Recent")
                CheckCellText(page, row.Cells["PlayedDate"], new DateTime(2024, 1, 1, 12, 0, 0, DateTimeKind.Utc)
                    .ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        }
    }

    private static void CheckCellText(string page, DataGridViewCell cell, string expected)
    {
        string actual = Convert.ToString(cell.FormattedValue);
        Rectangle viewport = grid.GetCellDisplayRectangle(cell.ColumnIndex, cell.RowIndex, true);
        int preferredWidth = cell.PreferredSize.Width;
        DataGridViewCellStyle style = cell.InheritedStyle;
        int textWidth = TextRenderer.MeasureText(actual, style.Font, Size.Empty,
            TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
        int needed = Math.Max(preferredWidth, textWidth + style.Padding.Horizontal);
        Check(page, cell.OwningColumn.Name + " cell can show its complete value", actual == expected && viewport.Width >= needed,
            new { cell.RowIndex, actual, expected, width = viewport.Width, preferredWidth, textWidth,
                padding = style.Padding.Horizontal, needed, remaining = viewport.Width - needed, fontPoints = style.Font.SizeInPoints });
    }

    private static async Task CheckRecycleDate()
    {
        if (trackCount == 0) return;

        var library = Field<LibraryStore>("library");
        LibraryFile file = library.GetFiles().First();
        DateTime deletedAt = DateTime.UtcNow;
        library.Recycle(file.Id, deletedAt);
        sidebar["Local"].PerformClick();
        Named<Button>("OpenRecycleBin").PerformClick();
        await Until(() => Field<string>("libraryPage") == "Recycle" && grid.RowCount == 1, "Recycle bin");
        CheckShell("Recycle");
        var layout = searchRow.Parent as TableLayoutPanel;
        Check("Recycle", "search toolbar has no reserved space", !source.Visible &&
            (layout.Name == "WorkspaceTopBar" ? !searchRow.Visible : layout.GetRowHeights()[layout.GetRow(searchRow)] == 0), null);
        Check("Recycle", "dates use the deleted-on heading", grid.Columns["PlayedDate"].Visible &&
            grid.Columns["PlayedDate"].HeaderText == "Deleted on", grid.Columns["PlayedDate"].HeaderText);
        CheckCellText("Recycle", grid.Rows[0].Cells["Provider"], "Local");
        CheckCellText("Recycle", grid.Rows[0].Cells["PlayedDate"], deletedAt.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
        Capture("Recycle");
        sidebar["Search"].PerformClick();
        await Until(() => IsPageReady("Search"), "Search after Recycle");
    }

    private static async Task CheckCompactSidebar()
    {
        CheckSidebarCaptions("Search (en)");
        source.SelectedIndex = 1;
        query.Text = Query;
        ChangeLanguage("zh-CN");
        await Task.Yield();
        int width = (int)Math.Round(navigation.Width * 96d / form.DeviceDpi);
        Check("Search (zh-CN)", "expanded sidebar is no wider than 190 logical pixels at the default font",
            width <= 190, new { width, dpi = form.DeviceDpi, fontPoints = form.Font.SizeInPoints });
        CheckSidebarCaptions("Search (zh-CN)");
        CheckShell("Search (zh-CN)");
        CheckSearchControlOrder("Search (zh-CN)", "音乐来源");
        if (trackCount > 0) Capture("Search-zh-CN");

        Button toggle = Named<Button>("SidebarToggle");
        toggle.PerformClick();
        await Task.Yield();
        int collapsedWidth = (int)Math.Round(navigation.Width * 96d / form.DeviceDpi);
        Check("Search (zh-CN)", "sidebar still collapses to icons", collapsedWidth < width,
            new { expanded = width, collapsed = collapsedWidth });
        CheckShell("Search (zh-CN, collapsed)");
        toggle.PerformClick();
        ChangeLanguage("en");
        await Task.Yield();
    }

    private static void ChangeLanguage(string language)
    {
        sidebar["Settings"].PerformClick();
        ComboBox choice = Named<ComboBox>("SettingsLanguage");
        choice.SelectedIndex = Array.IndexOf(new[] { "en", "zh-CN", "zh-TW" }, language);
        typeof(ComboBox).GetMethod("OnSelectionChangeCommitted", Hidden)
            .Invoke(choice, new object[] { EventArgs.Empty });
        sidebar["Search"].PerformClick();
    }

    private static void CheckChrome()
    {
        Control chrome = form.Controls.Find("WorkspaceTopBar", true).SingleOrDefault();
        int logicalHeight = chrome == null ? 0 : (int)Math.Round(chrome.Height * 96d / form.DeviceDpi);
        Check("Search", "Search uses compact top chrome without an application ellipsis",
            chrome != null && chrome.Visible && searchRow.Parent == chrome &&
            chrome.Controls.Find("ApplicationMenu", true).Length == 0 && logicalHeight <= 58,
            new { logicalHeight });
        Check("Search", "Native window controls and resizable frame remain available",
            form.ControlBox && form.MinimizeBox && form.MaximizeBox && form.FormBorderStyle == FormBorderStyle.Sizable, null);
        Check("Search", "Light sidebar and bottom player use neutral surfaces",
            IsNeutral(navigation.BackColor) && IsNeutral(player.BackColor),
            new { sidebar = navigation.BackColor.ToString(), player = player.BackColor.ToString() });
    }

    private static void CheckSettingsShortcut()
    {
        Message message = Message.Create(form.Handle, 0x104, new IntPtr((int)Keys.V), IntPtr.Zero);
        bool keyboard = (bool)typeof(MainForm).GetMethod("ProcessCmdKey", Hidden).Invoke(form, new object[] { message, Keys.Alt | Keys.V });
        Check("Settings", "Alt+V opens the appearance group under General", keyboard && settings.Visible &&
            Field<object>("settingsSection").ToString() == "General" && Field<string>("settingsRouteGroup") == "SettingsAppearanceGroup");
        Named<Button>("WorkspaceBack").PerformClick();
    }
    private static bool IsNeutral(Color color)
    {
        byte light = Math.Min(color.R, Math.Min(color.G, color.B));
        byte bright = Math.Max(color.R, Math.Max(color.G, color.B));
        return light >= 210 && bright - light <= 5;
    }

    private static void CheckSidebarCaptions(string page)
    {
        foreach (string item in Pages.Where(item => item != "Settings"))
        {
            Button button = sidebar[item];
            float scale = button.DeviceDpi / 96f;
            FieldInfo chrome = button.GetType().GetField("CaptionChromeWidth", BindingFlags.Static | BindingFlags.NonPublic);
            int chromeWidth = chrome == null ? 46 : (int)chrome.GetRawConstantValue();
            int textSpace = button.Width - (int)Math.Ceiling(chromeWidth * scale);
            int textWidth;
            using (Graphics device = button.CreateGraphics())
                textWidth = TextRenderer.MeasureText(device, button.Text, button.Font, Size.Empty,
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
            Check(page, item + " sidebar caption fits fully", button.Visible && textSpace >= textWidth,
                new { caption = button.Text, chromeWidth, textSpace, textWidth });
        }
    }

    private static async Task CheckRefreshShortcut()
    {
        source.SelectedIndex = 2;
        query.Text = InvalidAudioLink;
        sidebar["Settings"].PerformClick();
        await Until(() => settings.Visible, "Settings before Ctrl+R");
        var item = Field<ToolStripMenuItem>("refreshSearchMenu");
        Message keyboard = Message.Create(form.Handle, 0x100, new IntPtr((int)Keys.R), IntPtr.Zero);
        bool handled = (bool)typeof(Form).GetMethod("ProcessCmdKey", Hidden).Invoke(form,
            new object[] { keyboard, Keys.Control | Keys.R });
        await Task.Yield();
        string status = Field<Label>("status").Text;
        bool ranValidation = status.Contains("Enter a valid public HTTP or HTTPS audio link");
        Check("Search", "Ctrl+R from Settings restores Search and runs the shortcut", handled &&
            item.ShortcutKeys == (Keys.Control | Keys.R) && !settings.Visible && source.Visible &&
            query.Text == InvalidAudioLink && ranValidation && grid.RowCount == trackCount,
            new { handled, searchVisible = source.Visible, settingsVisible = settings.Visible, status });
    }

    private static void Capture(string page)
    {
        form.Refresh();
        using (var bitmap = new Bitmap(form.Width, form.Height))
        {
            bool printed;
            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                IntPtr deviceContext = graphics.GetHdc();
                try { printed = PrintWindow(form.Handle, deviceContext, 2); }
                finally { graphics.ReleaseHdc(deviceContext); }
            }
            if (!printed)
                form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
            bitmap.Save(Path.Combine(evidence, page + ".png"), ImageFormat.Png);
        }
    }

    private static void Check(string page, string name, bool passed, object detail = null)
    {
        Checks.Add(new { page, name, passed, detail });
        if (!passed) failed = true;
    }

    private static T Named<T>(string name) where T : Control
    {
        return form.Controls.Find(name, true).OfType<T>().Single();
    }

    private static T Field<T>(string name)
    {
        return (T)typeof(MainForm).GetField(name, Hidden).GetValue(form);
    }

    private static void Call(string name, params object[] args)
    {
        typeof(MainForm).GetMethod(name, Hidden).Invoke(form, args);
    }
}
