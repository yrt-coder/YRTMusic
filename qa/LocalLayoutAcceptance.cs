// YRT-GPT. Inspect the local library using freshly staged recordings and the real WinForms application.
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

internal static class LocalLayoutAcceptance
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly List<object> Checks = new List<object>();
    private static readonly string[] TabIds = { "LocalSongsTab", "DownloadedTab", "DownloadedVideosTab", "DownloadingTab" };
    private static MainForm form;
    private static DataGridView grid;
    private static string error, evidence;
    private static bool failed;

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr window, IntPtr deviceContext, uint flags);

    [STAThread]
    private static int Main(string[] args)
    {
        string data = args[0], report = args[1];
        evidence = Path.GetDirectoryName(report);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
        try
        {
            using (form = new MainForm(data, Path.Combine(data, "Downloads")))
            {
                form.ShowInTaskbar = false;
                form.Load += delegate
                {
                    if (Field<string>("libraryPage") == "Home") Call("ShowLibraryPage", "Search");
                };
                form.Shown += async delegate
                {
                    try { await Run(data); }
                    catch (Exception failure) { error = failure.ToString(); }
                    finally { if (!form.IsDisposed) Call("RequestExit"); }
                };
                Application.Run(form);
            }
        }
        catch (Exception failure) { error = failure.ToString(); }

        bool passed = error == null && !failed;
        File.WriteAllText(report, new JavaScriptSerializer().Serialize(new { passed, error, checks = Checks }));
        return error != null ? 2 : passed ? 0 : 1;
    }

    private static async Task Run(string data)
    {
        grid = Find<DataGridView>("SearchResults");
        var library = Field<LibraryStore>("library");
        string aurora = Path.Combine(data, "Aurora.wav"), estuary = Path.Combine(data, "Estuary.wav");
        string ridge = Path.Combine(data, "Ridge.wav");
        await Until(() => !Field<bool>("libraryOperation"), "Initial library cleanup", 6000);
        library.ImportFile(aurora, "Aurora", "Valley Ensemble");
        library.ImportFile(estuary, "Estuary", "River Ensemble");
        library.RecordDownloaded(new MusicItem
        {
            Title = "Ridge", Artist = "Valley Ensemble", ProviderId = "gequhai", SourceId = "2213",
            SourcePage = "https://www.gequhai.com/play/2213", FilePath = ridge, State = "Completed"
        });
        var online = AudioSources.CreateDirectItem("https://example.invalid/bookmarked.wav", "Bookmarked fixture", "Navigation QA");
        library.ToggleFavorite(online);
        library.RecordPlayed(online, DateTime.UtcNow);
        var transfer = AudioSources.CreateDirectItem("https://example.invalid/transfer.wav", "Pending fixture", "Navigation QA");
        transfer.State = "Downloading";
        transfer.DurationSeconds = 11;
        transfer.TotalBytes = 16384;
        transfer.ReceivedBytes = 8192;
        transfer.ProgressPercent = 50;
        Field<List<MusicItem>>("pendingDownloads").Add(transfer);
        var busy = typeof(MainForm).GetField("busy", Hidden);
        var cancellation = typeof(MainForm).GetField("cancellation", Hidden);

        ComboBox source = Find<ComboBox>("SearchSource");
        TextBox query = Find<TextBox>("SearchKeyword");
        source.SelectedIndex = 1;
        query.Text = "local-layout-test-search";
        Find<Button>("SidebarLocal").PerformClick();
        await Page("Local", 3);

        Button[] tabs = TabIds.Select(Find<Button>).ToArray();
        Check("Local", "Tabs appear in order on a single line", tabs.All(tab => tab != null && tab.Visible) &&
            tabs.Select(tab => Bounds(tab).Top).Distinct().Count() == 1 &&
            tabs.Zip(tabs.Skip(1), (previous, next) => Bounds(previous).Right < Bounds(next).Left).All(fits => fits),
            tabs.Select(tab => tab == null ? "" : Bounds(tab).ToString()).ToArray());
        FlowLayoutPanel tabRow = Find<FlowLayoutPanel>("LocalLibraryTabs");
        Check("Local", "Tabs have a dedicated row", tabRow != null && tabs.All(tab => tab.Parent == tabRow));
        Check("Local", "Tabs display local, downloaded audio, downloaded video and active counts",
            tabs.Select(tab => tab.Text.TrimEnd()).Zip(new[] { "3", "1", "0", "1" },
                (caption, count) => caption.EndsWith(count, StringComparison.Ordinal)).All(passed => passed),
            tabs.Select(tab => tab.Text).ToArray());
        CheckLocalActions(tabs);
        await CheckSavedMedia("Local", aurora, estuary, ridge);
        CheckFolderMenus();
        CheckLayout("Local", tabs, 0);
        CheckFavorite(library, "Aurora");
        CheckBatchMode();
        Capture("Local");

        tabs[1].PerformClick();
        await Page("Downloaded", 1);
        CheckLayout("Downloaded", tabs, 1);
        await CheckSavedMedia("Downloaded", null, null, ridge);
        Capture("Downloaded");

        tabs[3].PerformClick();
        await Page("Active", 1);
        CheckLayout("Active", tabs, 3);
        Check("Active", "Current transfer retains readable progress, duration and size",
            Visible("ProgressText") && Value("Pending fixture", "ProgressText").Contains("50") &&
            Value("Pending fixture", "Duration") == "0:11" && Value("Pending fixture", "Size") == "16.0 KB",
            new { Progress = Value("Pending fixture", "ProgressText"), Size = Value("Pending fixture", "Size") });
        using (var token = new System.Threading.CancellationTokenSource())
        {
            busy.SetValue(form, true);
            cancellation.SetValue(form, token);
            try
            {
                Call("UpdateActions");
                Button cancel = Field<Button>("cancel");
                bool enabled = cancel.Visible && cancel.Enabled;
                cancel.PerformClick();
                Check("Active", "A running transfer can still be cancelled", enabled && token.IsCancellationRequested);
            }
            finally
            {
                cancellation.SetValue(form, null);
                busy.SetValue(form, false);
                typeof(MainForm).GetMethod("SetStatus", Hidden).Invoke(form, new object[] { "Ready", false, new object[0] });
                Call("UpdateActions");
            }
        }
        Capture("Active");

        tabs[0].PerformClick();
        await Page("Local", 3);
        Check("Local", "Returning from the transfer tab restores three saved media rows",
            !Visible("ProgressText") && Visible("Album") && Value("Aurora", "Album") == "Fixture Album");
        foreach (string page in new[] { "Favorites", "Recent", "Playlist", "Settings" })
        {
            Find<Button>("Sidebar" + page).PerformClick();
            if (page == "Settings") await Until(() => Find<Panel>("SettingsPage").Visible, "Settings view", 5000);
            else await Page(page, page == "Playlist" ? 0 : 1);
            CheckNoDownloadToolbar(page);
            Check(page, "Search toolbar stays off the non-search page", !source.Visible && !query.Visible);
            if (page == "Favorites" || page == "Recent")
                Check(page, "Bookmarked online track retains the source and a context menu",
                    Visible("Provider") && Value("Bookmarked fixture", "Provider") == "Audio link" && grid.ContextMenuStrip != null);
        }
        Find<Button>("SidebarSearch").PerformClick();
        await Page("Search", 0);
        Check("Search", "Search controls, pending query and selected source remain available",
            source.Visible && query.Visible && query.Text == "local-layout-test-search" && source.SelectedIndex == 1);
        Check("Search", "Local controls and album leave the results workspace",
            !tabs.Any(tab => tab.Visible) && !Visible("Album") && !Visible("Size") && Visible("Download") && Visible("Selected") &&
            Find<Button>("SearchPlayResults").Visible && Find<ComboBox>("DownloadFormatSelector") == null);

        MenuItems(form.MainMenuStrip.Items)
            .First(menu => Equals(menu.Tag, "zh-CN")).PerformClick();
        Find<Button>("SidebarLocal").PerformClick();
        await Page("Local", 3);
        CheckLayout("Local (zh-CN)", tabs, 0);
        Check("Local (zh-CN)", "Local list displays localized controls and original album tags",
            tabs[0].Text.Any(character => character > 127) && Visible("Album") &&
            grid.Columns["Album"].HeaderText == "专辑" && Value("Aurora", "Album") == "Fixture Album");
        Capture("Local-zh-CN");
    }

    private static void CheckLocalActions(Button[] tabs)
    {
        Button play = Find<Button>("LocalPlayAll"), add = Find<Button>("LocalAdd"), more = Find<Button>("LocalMore");
        bool shown = play != null && add != null && more != null && play.Visible && add.Visible && more.Visible;
        int gap = shown ? Bounds(play).Top - tabs.Max(tab => Bounds(tab).Bottom) : -1;
        Check("Local", "Play, Add and More are enabled on a separate line in order",
            shown && play.Enabled && add.Enabled && more.Enabled &&
            Bounds(play).Left < Bounds(add).Left && Bounds(add).Left < Bounds(more).Left &&
            gap >= 0 &&
            Math.Abs(Bounds(play).Top - Bounds(more).Top) <= 2 && Bounds(play).Bottom < Bounds(grid).Top,
            shown ? new[] { play, add, more }.Select(action => Bounds(action).ToString()).ToArray() : null);
        double logicalGap = gap * 96d / form.DeviceDpi;
        Check("Local", "Action row follows the tabs without an empty band", shown && logicalGap <= 36,
            new
            {
                gap, logicalGap,
                layout = new[] { "WorkspaceHeader", "WorkspaceSearch", "WorkspaceCommands", "LibraryToolbar", "LibraryNavigation" }
                    .Select(name => DescribeLayout(Find<Control>(name))).ToArray(),
                outer = DescribeLayout(Find<ComboBox>("SearchSource").Parent.Parent)
            });
    }

    private static void CheckFolderMenus()
    {
        var add = Find<Button>("LocalAdd");
        var addMenu = Field<ContextMenuStrip>("localAddMenu");
        if (add != null) add.PerformClick();
        if (addMenu == null && add != null) addMenu = add.ContextMenuStrip;
        Check("Local", "Add opens actions for files and folders",
            addMenu != null && addMenu.Visible && Command(addMenu, "LocalAddFiles") != null && Command(addMenu, "LocalAddFolder") != null);
        if (addMenu != null) addMenu.Close();
    }

    private static void CheckLayout(string page, Button[] tabs, int selected)
    {
        ComboBox source = Find<ComboBox>("SearchSource");
        Control row = source.Parent;
        var layout = (TableLayoutPanel)row.Parent;
        bool collapsed = layout.Name == "WorkspaceTopBar" ? !row.Visible :
            layout.GetRowHeights()[layout.GetRow(row)] == 0;
        Check(page, "Search toolbar is hidden and consumes no vertical space", !source.Visible &&
            !Find<TextBox>("SearchKeyword").Visible && !Field<Button>("search").Visible && collapsed);
        int[] underline = tabs.Select(tab => LongestAccentStroke(tab)).ToArray();
        int[] filled = tabs.Select(tab => BodyAccentPixels(tab)).ToArray();
        int[] outline = tabs.Select(tab => SideAccentStroke(tab)).ToArray();
        Check(page, "Only the selected flat tab has a visible underline",
            underline[selected] >= 12 * form.DeviceDpi / 96 && filled.All(amount => amount == 0) &&
            outline.All(amount => amount < 8 * form.DeviceDpi / 96) &&
            underline.Where((amount, index) => index != selected).All(amount => amount < 8 * form.DeviceDpi / 96),
            new { selected, underline, bodyAccent = filled, outline, dpi = form.DeviceDpi });
        CheckNoDownloadToolbar(page);
        if (page != "Active")
            Check(page, "Normal saved lists hide batch checkboxes", !Visible("Selected"));
    }

    private static async Task CheckSavedMedia(string page, string aurora, string estuary, string ridge)
    {
        string[] ordered = { "Title", "Album", "Duration", "Size" };
        Check(page, "Song, album, duration and size are in order and source remains visible",
            Visible("Provider") && ordered.All(Visible) &&
            grid.Columns["Title"].DisplayIndex < grid.Columns["Provider"].DisplayIndex &&
            ordered.Select(name => grid.Columns[name].DisplayIndex)
                .SequenceEqual(ordered.Select(name => grid.Columns[name].DisplayIndex).OrderBy(index => index)),
            grid.Columns.Cast<DataGridViewColumn>().Where(column => column.Visible).OrderBy(column => column.DisplayIndex)
                .Select(column => column.Name).ToArray());
        Check(page, "Album and media details are read-only text",
            new[] { "Album", "Duration", "Size" }.All(name =>
                grid.Columns[name] is DataGridViewTextBoxColumn && grid.Columns[name].ReadOnly));

        bool ready = await Until(() => Value("Ridge", "Duration") == "0:09" && Value("Ridge", "Size") == SizeLabel(ridge) &&
            (aurora == null || Value("Aurora", "Duration") == "0:05" && Value("Estuary", "Duration") == "0:07"),
            "Local media probe", 8500, false);
        Check(page, "Duration and file size come from the staged actual recordings", ready &&
            (aurora == null || Value("Aurora", "Size") == SizeLabel(aurora) && Value("Estuary", "Size") == SizeLabel(estuary)),
            new { aurora = Value("Aurora", "Duration"), ridge = Value("Ridge", "Duration"), size = Value("Ridge", "Size") });
        Check(page, "Album comes from tags and untagged recordings have no invented album",
            Value("Ridge", "Album") == "Downloaded Album" &&
            (aurora == null || Value("Aurora", "Album") == "Fixture Album" && IsBlank(Value("Estuary", "Album"))),
            new { ridge = Value("Ridge", "Album"), aurora = Value("Aurora", "Album"), estuary = Value("Estuary", "Album") });
        foreach (string name in new[] { "Provider", "Album", "Duration", "Size" })
        {
            if (!Visible(name)) continue;
            DataGridViewCell cell = Row("Ridge").Cells[name];
            int physicalWidth = grid.GetCellDisplayRectangle(cell.ColumnIndex, cell.RowIndex, true).Width;
            int needed = cell.PreferredSize.Width;
            Check(page, name + " fits its complete value", physicalWidth >= needed,
                new { actual = Value("Ridge", name), physicalWidth, needed });
        }
        Rectangle mark = Visible("LocalAvailable") ? AccentBounds(grid,
            grid.GetCellDisplayRectangle(grid.Columns["LocalAvailable"].Index, Row("Ridge").Index, true)) : Rectangle.Empty;
        Check(page, "Saved recordings show a green completion mark and a favorite action",
            Visible("Favorite") && !mark.IsEmpty && !Visible("State"),
            new { favorite = Visible("Favorite"), statusTextVisible = Visible("State"), mark = mark.ToString() });
        double logicalWidth = mark.Width * 96d / grid.DeviceDpi, logicalHeight = mark.Height * 96d / grid.DeviceDpi;
        Check(page, "Completion mark is compact at the window's actual scale",
            logicalWidth >= 10 && logicalWidth <= 14.5 && logicalHeight >= 10 && logicalHeight <= 14.5,
            new { nativeWidth = mark.Width, nativeHeight = mark.Height, dpi = grid.DeviceDpi, logicalWidth, logicalHeight });
    }

    private static void CheckFavorite(LibraryStore library, string title)
    {
        DataGridViewRow row = Row(title);
        if (!Visible("Favorite") || row == null) { Check("Local", "Favorite action can add and remove a song", false); return; }
        var song = (MusicItem)row.DataBoundItem;
        int column = grid.Columns["Favorite"].Index;
        Rectangle bounds = grid.GetCellDisplayRectangle(column, row.Index, false);
        var click = new DataGridViewCellMouseEventArgs(column, row.Index, bounds.Width / 2, bounds.Height / 2,
            new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0));
        MethodInfo onCellClick = typeof(DataGridView).GetMethod("OnCellMouseClick", Hidden);
        bool initiallyLiked = library.IsFavorite(song);
        typeof(DataGridView).GetMethod("OnMouseLeave", Hidden).Invoke(grid, new object[] { EventArgs.Empty });
        onCellClick.Invoke(grid, new object[] { click });
        Check("Local", "Clicking an unrevealed favorite action does not change a song", library.IsFavorite(song) == initiallyLiked);
        typeof(DataGridView).GetMethod("OnCellMouseEnter", Hidden).Invoke(grid, new object[] { new DataGridViewCellEventArgs(column, row.Index) });
        onCellClick.Invoke(grid, new object[] { click });
        bool liked = library.IsFavorite(song);
        onCellClick.Invoke(grid, new object[] { click });
        Check("Local", "Favorite action can add and remove a song", !initiallyLiked && liked && !library.IsFavorite(song));
    }

    private static void CheckBatchMode()
    {
        Button more = Find<Button>("LocalMore");
        var menu = Field<ContextMenuStrip>("localMoreMenu");
        if (more != null) more.PerformClick();
        if (menu == null && more != null) menu = more.ContextMenuStrip;
        ToolStripMenuItem batch = Command(menu, "LocalBatchSelect");
        Check("Local", "More opens the batch and downloads-folder actions",
            menu != null && menu.Visible && batch != null && Command(menu, "LocalOpenDownloads") != null);
        if (batch != null) batch.PerformClick();
        if (menu != null) menu.Close();
        Check("Local batch", "Batch mode reveals checkboxes and Remove selected",
            Visible("Selected") && Find<Button>("RemoveLibrarySelected").Visible);
        CheckNoDownloadToolbar("Local batch");
        if (batch == null) return;
        Capture("Local-Batch");
        more.PerformClick();
        batch.PerformClick();
        if (menu != null) menu.Close();
        Check("Local", "Closing batch mode restores normal list layout", !Visible("Selected") && !Find<Button>("SearchPlayResults").Visible);
    }

    private static void CheckNoDownloadToolbar(string page)
    {
        bool rowDownload = grid.Visible && Visible("Download");
        bool playSearch = Find<Button>("SearchPlayResults").Visible;
        ComboBox formatSelector = Find<ComboBox>("DownloadFormatSelector");
        bool format = formatSelector != null && formatSelector.Visible;
        Check(page, "No Search Play, format selector or repeated row Download outside Search",
            !rowDownload && !playSearch && !format, new { rowDownload, playSearch, format });
    }

    private static int LongestAccentStroke(Control control)
    {
        using (var bitmap = new Bitmap(control.Width, control.Height))
        {
            control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
            int longest = 0;
            for (int y = bitmap.Height * 4 / 5; y < bitmap.Height; y++)
            {
                int run = 0;
                for (int x = bitmap.Width / 8; x < bitmap.Width * 7 / 8; x++)
                {
                    run = Accent(bitmap.GetPixel(x, y)) ? run + 1 : 0;
                    longest = Math.Max(longest, run);
                }
            }
            return longest;
        }
    }

    private static int BodyAccentPixels(Control control)
    {
        using (var bitmap = new Bitmap(control.Width, control.Height))
        {
            control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
            // A flat tab leaves the strip above its text background-colored.
            return Enumerable.Range(bitmap.Width / 4, bitmap.Width / 2)
                .Count(x => Accent(bitmap.GetPixel(x, bitmap.Height / 6)));
        }
    }

    private static int SideAccentStroke(Control control)
    {
        using (var bitmap = new Bitmap(control.Width, control.Height))
        {
            control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
            int longest = 0, edge = Math.Max(1, (int)Math.Ceiling(5 * control.DeviceDpi / 96d));
            var edgePixels = Enumerable.Range(0, edge).Concat(Enumerable.Range(bitmap.Width - edge, edge));
            foreach (int x in edgePixels)
            {
                int run = 0;
                for (int y = bitmap.Height / 5; y < bitmap.Height * 4 / 5; y++)
                {
                    run = Accent(bitmap.GetPixel(x, y)) ? run + 1 : 0;
                    longest = Math.Max(longest, run);
                }
            }
            return longest;
        }
    }

    private static Rectangle AccentBounds(Control control, Rectangle rectangle)
    {
        using (var bitmap = new Bitmap(control.Width, control.Height))
        {
            control.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
            Rectangle accent = Rectangle.Empty;
            for (int y = rectangle.Top; y < rectangle.Bottom && y < bitmap.Height; y++)
                for (int x = rectangle.Left; x < rectangle.Right && x < bitmap.Width; x++)
                {
                    if (!Accent(bitmap.GetPixel(x, y))) continue;
                    var pixel = new Rectangle(x, y, 1, 1);
                    accent = accent.IsEmpty ? pixel : Rectangle.Union(accent, pixel);
                }
            return accent;
        }
    }

    private static bool Accent(Color color)
    { return color.G > color.R + 25 && color.G > color.B + 12 && color.R < 105; }

    private static bool IsBlank(string value) { return value == "" || value == "—"; }

    private static object DescribeLayout(Control control)
    {
        if (control == null) return null;
        var table = control as TableLayoutPanel;
        return new
        {
            control.Name, control.Visible, bounds = Bounds(control).ToString(),
            rowHeights = table == null ? null : table.GetRowHeights(),
            children = control.Controls.Cast<Control>().Select(child => new
            {
                child.Name, child.Visible, bounds = Bounds(child).ToString(), type = child.GetType().Name,
                row = table == null ? -1 : table.GetRow(child)
            }).ToArray()
        };
    }
    private static string SizeLabel(string path)
    { return (new FileInfo(path).Length / 1024d).ToString("0.0", CultureInfo.InvariantCulture) + " KB"; }
    private static Rectangle Bounds(Control control) { return control.RectangleToScreen(control.ClientRectangle); }
    private static bool Visible(string column) { return grid.Columns[column] != null && grid.Columns[column].Visible; }
    private static DataGridViewRow Row(string title)
    { return grid.Rows.Cast<DataGridViewRow>().FirstOrDefault(row => ((MusicItem)row.DataBoundItem).Title == title); }
    private static string Value(string title, string column)
    {
        var row = Row(title);
        return row == null || !grid.Columns.Contains(column) ? "" : Convert.ToString(row.Cells[column].FormattedValue);
    }
    private static ToolStripMenuItem Command(ContextMenuStrip menu, string name)
    { return menu == null ? null : menu.Items.Find(name, true).OfType<ToolStripMenuItem>().FirstOrDefault(); }
    private static IEnumerable<ToolStripMenuItem> MenuItems(ToolStripItemCollection items)
    {
        foreach (ToolStripMenuItem item in items.OfType<ToolStripMenuItem>())
        {
            yield return item;
            foreach (ToolStripMenuItem child in MenuItems(item.DropDownItems)) yield return child;
        }
    }
    private static T Find<T>(string name) where T : Control
    { return form.Controls.Find(name, true).OfType<T>().SingleOrDefault(); }
    private static T Field<T>(string name)
    {
        FieldInfo field = typeof(MainForm).GetField(name, Hidden);
        return field == null ? default(T) : (T)field.GetValue(form);
    }
    private static void Call(string name, params object[] args) { typeof(MainForm).GetMethod(name, Hidden).Invoke(form, args); }

    private static async Task Page(string page, int rows)
    {
        await Until(() => Field<string>("libraryPage") == page && grid.RowCount == rows, page + " view with " + rows + " rows", 6000);
        form.Update();
        grid.Update();
    }

    private static async Task<bool> Until(Func<bool> ready, string label, int milliseconds, bool required = true)
    {
        await Task.Yield();
        var timer = Stopwatch.StartNew();
        while (!ready() && timer.ElapsedMilliseconds < milliseconds)
            await Task.Delay(40);
        bool done = ready();
        if (!done && required) throw new InvalidOperationException(label + " did not become ready.");
        return done;
    }

    private static void Check(string page, string name, bool passed, object detail = null)
    {
        Checks.Add(new { page, name, passed, detail });
        if (!passed) failed = true;
    }

    private static void Capture(string page)
    {
        form.Refresh();
        using (var bitmap = new Bitmap(form.Width, form.Height))
        {
            bool captured;
            using (Graphics graphics = Graphics.FromImage(bitmap))
            {
                IntPtr dc = graphics.GetHdc();
                try { captured = PrintWindow(form.Handle, dc, 2); }
                finally { graphics.ReleaseHdc(dc); }
            }
            if (!captured) form.DrawToBitmap(bitmap, new Rectangle(Point.Empty, bitmap.Size));
            bitmap.Save(Path.Combine(evidence, page + ".png"), ImageFormat.Png);
        }
    }
}
