using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8",FrameworkDisplayName=".NET Framework 4.8")]

internal static class MusicVideoAcceptance
{
    private const string VideoId = "D9HJeYWDoHM", OtherVideoId = "M7lc1UVf-VE";
    private const string Watch = "https://www.youtube.com/watch?v=";
    private const string Embed = "https://www.youtube.com/embed/";
    private const string LocalPlayer = "https://yrtmusic.app/player/";
    private const string BrowserError = "Could not open the YouTube video in the Windows default browser.";
    private const BindingFlags PrivateInstance = BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly List<object> checks = new List<object>();
    private static readonly List<ProcessStartInfo> browserStarts = new List<ProcessStartInfo>();
    private static MainForm form;
    private static string failure;

    [STAThread]
    private static int Main(string[] args)
    {
        string output = Path.GetFullPath(args[0]);
        string data = Path.Combine(output, "Data");
        var serializer = new JavaScriptSerializer();
        Directory.CreateDirectory(data);
        string settings = Path.Combine(data, "settings.json");
        File.WriteAllText(settings, serializer.Serialize(new
        {
            Language = "en", ReadingPoints = 14, ThemeMode = "Light", MinimizeOnClose = false,
            CacheDirectory = Path.Combine(output, "Cache"), Volume = 0, Desktop = new { WarmHome = false }
        }));
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += delegate(object sender, System.Threading.ThreadExceptionEventArgs error)
        {
            failure = error.Exception.ToString();
            if (form != null && !form.IsDisposed) form.Close();
        };
        try
        {
            using (form = new MainForm(data, Path.Combine(output, "Downloads")))
            {
                form.ShowInTaskbar = false;
                form.Load += delegate { Invoke("ShowLibraryPage", "Search"); };
                form.Shown += async delegate
                {
                    try { await Run(settings); }
                    catch (Exception error) { failure = error.ToString(); }
                    finally { if (!form.IsDisposed) form.Close(); }
                };
                Application.Run(form);
            }
        }
        catch (Exception error) { failure = error.ToString(); }

        File.WriteAllText(Path.Combine(output, "MusicVideoAcceptance.json"), serializer.Serialize(new
        {
            passed = failure == null,
            application = args[2],
            testedCopy = typeof(MainForm).Assembly.Location,
            applicationSha256 = args[1],
            checks = checks,
            failure = failure
        }));
        return failure == null ? 0 : 1;
    }

    private static async Task Run(string settings)
    {
        ComboBox playerChoice = OpenVideoSettings();
        Check("An older settings file defaults to Windows default browser",
            playerChoice.SelectedIndex == 0 && !BuiltInVideo());
        Invoke("HideSettingsPage");
        FieldInfo launcher = typeof(MainForm).GetField("youTubeVideoBrowserLauncher", PrivateInstance);
        Check("Browser launches can be observed without using the Windows handler",
            launcher != null && launcher.FieldType == typeof(Action<ProcessStartInfo>));
        launcher.SetValue(form, (Action<ProcessStartInfo>)browserStarts.Add);

        var grid = Field<DataGridView>("results");
        var menu = Field<ContextMenuStrip>("resultMenu");
        var source = Field<ComboBox>("searchSource");
        var videoAction = menu.Items["WatchMusicVideoMenu"] as ToolStripMenuItem;
        var downloadVideo = menu.Items["DownloadMusicVideoMenu"] as ToolStripMenuItem;
        Check("Search row menu exposes the named MV command", videoAction != null);
        Check("Search row menu exposes the named video download command", downloadVideo != null);
        VerifyNavigationPolicy();
        VerifyPlayerDocument();

        MusicItem supported = Item("YouTube video", "youtube", VideoId, Watch + VideoId);
        MusicItem second = Item("Second YouTube video", "youtube", OtherVideoId,
            "https://youtu.be/" + OtherVideoId + "?si=fixture");
        MusicItem gequhai = Item("gequhai song", "gequhai", "478", "https://www.gequhai.com/play/478");
        MusicItem direct = Item("Public audio link", "direct", "audio", "https://example.com/owned.mp3");
        MusicItem local = Item("Local file with copied YouTube page", "local", VideoId, Watch + VideoId);
        MusicItem malformed = Item("Malformed YouTube ID", "youtube", "invalid!", Watch + "invalid!");
        MusicItem mismatched = Item("Mismatched YouTube ID", "youtube", OtherVideoId, Watch + "Q8FeHMoo6vg");
        MusicItem otherHost = Item("YouTube lookalike hostname", "youtube", VideoId, "https://www.youtube.com.example.com/watch?v=" + VideoId);
        MusicItem[] tracks = { supported, second, gequhai, direct, local, malformed, mismatched, otherHost };

        await Task.Yield();
        Check("Search grid is visible before testing row video actions", grid.Visible && Field<string>("libraryPage") == "Search",
            new { grid.Visible, size = grid.Size.ToString() });
        source.SelectedIndex = 1;
        Invoke("ClearSearchRows");
        Invoke("AppendSearchRows", new object[] { tracks });
        foreach (MusicItem track in tracks)
        {
            bool hasVideo = track == supported || track == second;
            Check("YouTube identity validation for " + track.Title, (bool)Invoke("CanOpenYouTubeVideo", track) == hasVideo);
            int row = FindRow(grid, track.Title);
            Check("Search preserves the test song " + track.Title, row >= 0);
            grid.CurrentCell = grid.Rows[row].Cells["Title"];
            Check("Search inline MV hit area for " + track.Title, FindVideoTarget(grid, row).HasValue == hasVideo);
            Invoke("ShowSongActions", row, new Point(15, 28));
            Check("Search opens the row menu for " + track.Title, menu.Visible);
            Check("Search MV menu availability for " + track.Title, videoAction.Available == hasVideo);
            Check("Search video download availability for " + track.Title, downloadVideo.Available == hasVideo);
            menu.Close();
        }

        VerifyBrowserActions("Search", grid, menu, videoAction, supported, second);
        int requestCount = browserStarts.Count;
        foreach (MusicItem track in tracks.Skip(2))
            Check("Browser launch rejects " + track.Title, CaptureDialog(() => Invoke("OpenYouTubeVideo", track)) == null &&
                browserStarts.Count == requestCount);

        launcher.SetValue(form, (Action<ProcessStartInfo>)(request =>
        {
            browserStarts.Add(request);
            throw new Win32Exception(1155);
        }));
        int failedRow = FindRow(grid, supported.Title);
        grid.CurrentCell = grid.Rows[failedRow].Cells["Title"];
        Check("A Windows default-browser failure reports the error without opening a dialog or retrying",
            CaptureDialog(() => PressVideoShortcut(grid)) == null &&
            browserStarts.Count == requestCount + 1 && Field<string>("statusKey") == BrowserError &&
            Equals(Field<Label>("status").Tag, "statusError"));
        launcher.SetValue(form, (Action<ProcessStartInfo>)browserStarts.Add);

        int previousVideoRow = FindRow(grid, supported.Title);
        foreach (int nonVideoSource in new[] { 0, 2 })
        {
            source.SelectedIndex = nonVideoSource;
            grid.CurrentCell = grid.Rows[previousVideoRow].Cells["Title"];
            Invoke("ShowSongActions", previousVideoRow, new Point(15, 28));
            Check("Selecting " + source.Text + " suppresses the MV menu and inline hit on retained results",
                menu.Visible && !videoAction.Available && !downloadVideo.Available &&
                !FindVideoTarget(grid, previousVideoRow).HasValue);
            menu.Close();
            Check("Direct MV request is ignored for source " + source.Text,
                CaptureDialog(() => Invoke("OpenYouTubeVideo", supported)) == null);
        }
        source.SelectedIndex = 1;

        var library = Field<LibraryStore>("library");
        supported.DurationSeconds = 227;
        library.ToggleFavorite(supported);
        library.ToggleFavorite(direct);
        library.RecordPlayed(supported, DateTime.UtcNow);
        source.SelectedIndex = 0;
        await Task.Yield();
        await OpenWorkspacePage("Favorites");
        int favorite = FindRow(grid, supported.Title);
        Check("Favorites preserves the original YouTube recording", favorite >= 0);
        grid.CurrentCell = grid.Rows[favorite].Cells["Title"];
        Point? favoriteVideo = FindVideoTarget(grid, favorite);
        Check("Favorites exposes the inline MV hit area independently of the Search provider", favoriteVideo.HasValue);
        Check("Favorites keeps the duration and centers it under the centered header",
            Equals(grid.Rows[favorite].Cells["Duration"].FormattedValue, "3:47") &&
            grid.Rows[favorite].Cells["Duration"].InheritedStyle.Alignment == DataGridViewContentAlignment.MiddleCenter &&
            grid.Columns["Duration"].HeaderCell.InheritedStyle.Alignment == DataGridViewContentAlignment.MiddleCenter);
        Invoke("ShowSongActions", favorite, new Point(15, 28));
        Check("Favorites exposes Watch MV while video download remains limited to Search",
            menu.Visible && videoAction.Available && !downloadVideo.Available);
        menu.Close();
        VerifyBrowserActions("Favorites", grid, menu, videoAction, supported, supported);
        CommitVideoPreference(settings, true);
        favorite = FindRow(grid, supported.Title);
        grid.CurrentCell = grid.Rows[favorite].Cells["Title"];
        favoriteVideo = FindVideoTarget(grid, favorite);
        Invoke("ShowSongActions", favorite, new Point(15, 28));
        VerifyDialog("Favorites More menu", supported, videoAction.PerformClick);
        menu.Close();
        VerifyDialog("Favorites inline MV icon", supported, () => ClickVideo(grid, favorite, favoriteVideo.Value));
        grid.Focus();
        VerifyDialog("focused Favorites row Ctrl+Enter", supported, delegate
        {
            grid.GetType().GetMethod("ProcessDialogKey", PrivateInstance).Invoke(grid, new object[] { Keys.Control | Keys.Enter });
        });
        int directFavorite = FindRow(grid, direct.Title);
        Check("Favorites retains a public audio link with no inline MV", directFavorite >= 0 && !FindVideoTarget(grid, directFavorite).HasValue);
        Invoke("ShowSongActions", directFavorite, new Point(15, 28));
        Check("Favorites omits MV actions for a public audio link",
            menu.Visible && !videoAction.Available && !downloadVideo.Available);
        menu.Close();

        await OpenWorkspacePage("Recent");
        Check("Calling the MV command from Recent cannot open a window",
            CaptureDialog(() => Invoke("OpenYouTubeVideo", supported)) == null);

        source.SelectedIndex = 1;
        await OpenWorkspacePage("Search");
        int browserStartsBeforeBuiltIn = browserStarts.Count;
        VerifyPlayers(grid, menu, videoAction, supported, second);
        Check("Explicit built-in mode launches no Windows browser for the Search actions",
            browserStarts.Count == browserStartsBeforeBuiltIn);

        CommitVideoPreference(settings, false);
        VerifyBrowserActions("Search after choosing Windows default again", grid, menu, videoAction, supported, second);
    }

    private static ComboBox OpenVideoSettings()
    {
        var settingsButton = (Button)form.Controls.Find("SidebarSettings", true).Single();
        settingsButton.PerformClick();
        var choice = form.Controls.Find("SettingsYouTubeVideoPlayer", true).OfType<ComboBox>().SingleOrDefault();
        Check("General settings offers both YouTube video players",
            choice != null && choice.Visible &&
            choice.Items.Cast<string>().SequenceEqual(new[] { "Windows default", "Built-in player" }));
        return choice;
    }

    private static void CommitVideoPreference(string settings, bool builtIn)
    {
        var choice = OpenVideoSettings();
        choice.SelectedIndex = builtIn ? 1 : 0;
        typeof(ComboBox).GetMethod("OnSelectionChangeCommitted", PrivateInstance).Invoke(choice, new object[] { EventArgs.Empty });

        string player = builtIn ? "Built-in player" : "Windows default";
        var serialized = new JavaScriptSerializer().Deserialize<Dictionary<string, object>>(File.ReadAllText(settings));
        var desktop = (Dictionary<string, object>)serialized["Desktop"];
        Check(player + " takes effect and is saved in desktop settings",
            BuiltInVideo() == builtIn && Equals(desktop["UseBuiltInYouTubePlayer"], builtIn));

        object desktopState = Field<object>("desktop");
        desktopState.GetType().GetField("UseBuiltInYouTubePlayer").SetValue(desktopState, !builtIn);
        Invoke("LoadSettings", true);
        Check(player + " is restored from the saved settings", BuiltInVideo() == builtIn);
        Invoke("HideSettingsPage");
    }

    private static bool BuiltInVideo()
    {
        object desktop = Field<object>("desktop");
        return (bool)desktop.GetType().GetField("UseBuiltInYouTubePlayer").GetValue(desktop);
    }

    private static void VerifyBrowserActions(string page, DataGridView grid, ContextMenuStrip menu,
        ToolStripMenuItem videoAction, MusicItem first, MusicItem second)
    {
        int firstRow = FindRow(grid, first.Title), secondRow = FindRow(grid, second.Title);
        grid.CurrentCell = grid.Rows[firstRow].Cells["Title"];
        Invoke("ShowSongActions", firstRow, new Point(15, 28));
        Check(page + " shows Watch MV in the row menu", menu.Visible && videoAction.Available);
        VerifyBrowserLaunch(page + " More menu", first, videoAction.PerformClick);
        menu.Close();

        grid.CurrentCell = grid.Rows[secondRow].Cells["Title"];
        grid.Focus();
        Point? icon = FindVideoTarget(grid, secondRow);
        Check(page + " has a clickable inline MV icon", icon.HasValue);
        VerifyBrowserLaunch(page + " inline MV icon", second, () => ClickVideo(grid, secondRow, icon.Value));

        grid.CurrentCell = grid.Rows[firstRow].Cells["Title"];
        grid.Focus();
        VerifyBrowserLaunch(page + " Ctrl+Enter", first, () => PressVideoShortcut(grid));
    }

    private static void VerifyBrowserLaunch(string activation, MusicItem track, Action activate)
    {
        int before = browserStarts.Count;
        DialogObservation dialog = CaptureDialog(activate);
        ProcessStartInfo request = browserStarts.Count == before + 1 ? browserStarts[before] : null;
        Check(activation + " shells exactly once to the canonical watch URL without opening an app dialog",
            dialog == null && Field<object>("youtubeVideoWindow") == null && request != null &&
            request.UseShellExecute && request.FileName == Watch + track.SourceId && String.IsNullOrEmpty(request.Arguments));
    }

    private static void PressVideoShortcut(DataGridView grid)
    {
        grid.GetType().GetMethod("ProcessDialogKey", PrivateInstance).Invoke(grid, new object[] { Keys.Control | Keys.Enter });
    }

    private static async Task OpenWorkspacePage(string page)
    {
        var button = (Button)form.Controls.Find("Sidebar" + page, true).Single();
        button.PerformClick();
        DateTime deadline = DateTime.UtcNow.AddSeconds(2);
        while (Field<string>("libraryPage") != page && DateTime.UtcNow < deadline) await Task.Delay(15);
        Check("Sidebar opens " + page, Field<string>("libraryPage") == page, new
        {
            actual = Field<string>("libraryPage"), button.Visible, button.Enabled
        });
    }

    private static void VerifyPlayers(DataGridView grid, ContextMenuStrip menu, ToolStripMenuItem videoAction, MusicItem first, MusicItem second)
    {
        int firstRow = FindRow(grid, first.Title), secondRow = FindRow(grid, second.Title);
        Check("Search still contains both videos after navigation", firstRow >= 0 && secondRow >= 0);
        grid.CurrentCell = grid.Rows[firstRow].Cells["Title"];
        Invoke("ShowSongActions", firstRow, new Point(15, 28));
        DialogObservation fromMenu = VerifyDialog("Search More menu", first, videoAction.PerformClick);
        menu.Close();

        grid.CurrentCell = grid.Rows[secondRow].Cells["Title"];
        grid.Focus();
        Point? target = FindVideoTarget(grid, secondRow);
        Check("The second title retains a clickable inline MV icon", target.HasValue);
        DialogObservation fromIcon = VerifyDialog("Search inline MV icon", second, () => ClickVideo(grid, secondRow, target.Value));

        grid.CurrentCell = grid.Rows[firstRow].Cells["Title"];
        grid.Focus();
        DialogObservation fromKeyboard = VerifyDialog("focused Search row Ctrl+Enter", first, delegate
        {
            grid.GetType().GetMethod("ProcessDialogKey", PrivateInstance).Invoke(grid, new object[] { Keys.Control | Keys.Enter });
        });
        Check("Each MV open gets a fresh window and leaves Search results intact",
            fromMenu.Window != fromIcon.Window && fromIcon.Window != fromKeyboard.Window &&
            fromMenu.Window != fromKeyboard.Window && form.Visible && FindRow(grid, first.Title) >= 0 && FindRow(grid, second.Title) >= 0);
    }

    private static void ClickVideo(DataGridView grid, int row, Point point)
    {
        var click = new DataGridViewCellMouseEventArgs(grid.Columns["Title"].Index, row, point.X, point.Y,
            new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0));
        typeof(DataGridView).GetMethod("OnCellMouseClick", PrivateInstance).Invoke(grid, new object[] { click });
    }

    private static DialogObservation VerifyDialog(string activation, MusicItem track, Action activate)
    {
        DialogObservation observation = CaptureDialog(activate);
        Check(activation + " opens one independent application MV window",
            observation != null && observation.IndependentWindow && observation.Window.Name == "YouTubeVideoDialog");
        Check(activation + " preserves main window interaction and has native window controls",
            observation.HasHost && observation.HasWindowControls);
        Check(activation + " opens the local player document for the selected recording", observation.DocumentUrl == LocalPlayer + track.SourceId);
        Check(activation + " closes and disposes its window", observation.Closed && observation.Window.IsDisposed);
        return observation;
    }

    private static void VerifyNavigationPolicy()
    {
        string expected = LocalPlayer + VideoId;
        Check("Top-level navigation permits the local player document for this recording",
            (bool)Invoke("IsYouTubeVideoNavigationAllowed", expected, expected));
        var blocked = new Dictionary<string, string>
        {
            { "the normal site watch page", Watch + VideoId },
            { "direct navigation to the official iframe", Embed + VideoId },
            { "the local document with altered parameters", expected + "?origin=https%3A%2F%2Fexample.com" },
            { "the local player for a different video", LocalPlayer + OtherVideoId },
            { "an unrelated host", "https://example.com/" },
            { "an app lookalike host", "https://yrtmusic.app.example.com/player/" + VideoId },
            { "an insecure HTTP player document", "http" + expected.Substring(5) },
            { "a custom app scheme", "ms-settings:privacy" },
            { "a script URL", "javascript:void(0)" },
            { "an absent destination", null }
        };
        foreach (KeyValuePair<string, string> entry in blocked)
            Check("Top-level navigation rejects " + entry.Key, !(bool)Invoke("IsYouTubeVideoNavigationAllowed", entry.Value, expected));
        Check("Top-level navigation fails closed when the expected URL is absent",
            !(bool)Invoke("IsYouTubeVideoNavigationAllowed", null, null));
    }

    private static void VerifyPlayerDocument()
    {
        foreach (string id in new[] { VideoId, OtherVideoId })
        {
            string html = (string)Invoke("BuildYouTubeVideoDocument", id, "offline-mv-fixture");
            MatchCollection iframe = Regex.Matches(html, @"<iframe\b[^>]*>", RegexOptions.IgnoreCase);
            Check("Local player serves one iframe for " + id, iframe.Count == 1);
            string tag = iframe[0].Value;
            Match source = Regex.Match(tag, @"\ssrc\s*=\s*[""']([^""']+)[""']", RegexOptions.IgnoreCase);
            string exactEmbed = Embed + id + "?enablejsapi=1&controls=1&fs=1&origin=https%3A%2F%2Fyrtmusic.app";
            Check("Local player iframe uses the exact official embed for " + id,
                source.Success && WebUtility.HtmlDecode(source.Groups[1].Value) == exactEmbed);
            Check("Official iframe sends the player's origin as its referrer for " + id,
                Regex.IsMatch(tag, @"\sreferrerpolicy\s*=\s*[""']strict-origin-when-cross-origin[""']", RegexOptions.IgnoreCase));
            Check("Only YouTube renders online video playback controls for " + id,
                !Regex.IsMatch(html, @"<(?:button|select|input|video)\b", RegexOptions.IgnoreCase) &&
                !html.Contains("video-transport"));
            Check("The official player retains native controls and full-screen permission for " + id,
                exactEmbed.Contains("&controls=1&fs=1&") && tag.Contains("allowfullscreen"));
            Check("Player error notice stays hidden until an error for " + id,
                html.Contains("id='video-message' role='status'") && html.Contains(" hidden>"));
        }
    }

    private sealed class DialogObservation
    {
        internal Form Window;
        internal bool IndependentWindow, HasHost, HasWindowControls, Closed;
        internal string DocumentUrl;
    }

    private static DialogObservation CaptureDialog(Action activate)
    {
        var before = new HashSet<Form>(Application.OpenForms.Cast<Form>());
        DialogObservation observation = null;
        Action inspect = delegate
        {
            List<Form> opened = Application.OpenForms.Cast<Form>().Where(window => !before.Contains(window)).ToList();
            if (opened.Count == 1)
            {
                Form window = opened[0];
                FieldInfo documentUrl = window.GetType().GetField("documentUrl", PrivateInstance);
                observation = new DialogObservation
                {
                    Window = window, IndependentWindow = window.Visible && !window.Modal && window.Owner == null && form.Enabled,
                    HasHost = window.Controls.Find("YouTubeVideoHost", true).Any(control => control is Panel),
                    HasWindowControls = window.ControlBox && window.MinimizeBox && window.MaximizeBox &&
                        window.FormBorderStyle == FormBorderStyle.Sizable,
                    DocumentUrl = documentUrl == null ? null : (string)documentUrl.GetValue(window)
                };
                window.Close();
                observation.Closed = !window.Visible || window.IsDisposed;
                if (observation.Closed) return;
            }
            foreach (Form window in opened)
                if (!window.IsDisposed && window.Visible) window.Close();
        };
        using (var watchdog = new Timer { Interval = 30 })
        {
            watchdog.Tick += delegate { inspect(); };
            watchdog.Start();
            activate();
            watchdog.Stop();
            inspect();
        }
        return observation;
    }

    private static Point? FindVideoTarget(DataGridView grid, int row)
    {
        int column = grid.Columns["Title"].Index;
        Rectangle cell = grid.GetCellDisplayRectangle(column, row, false);
        MethodInfo hitTest = typeof(MainForm).GetMethod("IsTrackVideoPosition", PrivateInstance);
        if (hitTest == null) throw new MissingMethodException(typeof(MainForm).FullName, "IsTrackVideoPosition");
        for (int y = 5; y < cell.Height; y += 8)
        {
            for (int x = 5; x < cell.Width; x += 8)
            {
                Point position = new Point(x, y);
                if ((bool)hitTest.Invoke(form, new object[] { row, position })) return position;
            }
        }
        return null;
    }

    private static MusicItem Item(string title, string provider, string id, string source)
    {
        return new MusicItem { Title = title, Artist = "MV fixture", ProviderId = provider, SourceId = id, SourcePage = source, State = "Ready" };
    }

    private static int FindRow(DataGridView grid, string title)
    {
        return grid.Rows.Cast<DataGridViewRow>()
            .Where(row => row.DataBoundItem is MusicItem && ((MusicItem)row.DataBoundItem).Title == title)
            .Select(row => row.Index).DefaultIfEmpty(-1).First();
    }

    private static T Field<T>(string name)
    {
        return (T)typeof(MainForm).GetField(name, PrivateInstance).GetValue(form);
    }

    private static object Invoke(string name, params object[] args)
    {
        MethodInfo method = typeof(MainForm).GetMethod(name, PrivateInstance | BindingFlags.Static);
        if (method == null) throw new MissingMethodException(typeof(MainForm).FullName, name);
        try { return method.Invoke(form, args); }
        catch (TargetInvocationException error) { throw error.InnerException ?? error; }
    }

    private static void Check(string name, bool passed, object detail = null)
    {
        checks.Add(new { name = name, passed = passed, detail = detail });
        Console.WriteLine((passed ? "PASS " : "FAIL ") + name);
        if (!passed) throw new InvalidOperationException(name);
    }
}
