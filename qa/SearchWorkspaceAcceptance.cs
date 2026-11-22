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
    private static int dpi;

    private sealed class CheckResult
    {
        public string name { get; set; }
        public bool passed { get; set; }
        public object observation { get; set; }
    }

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);

    [STAThread]
    private static int Main(string[] args)
    {
        output = Path.GetFullPath(args[0]);
        hash = args[1];
        try
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            RunWindow(false);
            if (failure == null) RunWindow(true);
        }
        catch (Exception error) { failure = error.ToString(); }
        bool passed = failure == null && Checks.All(check => check.passed);
        File.WriteAllText(Path.Combine(output, "SearchWorkspaceAcceptance.json"), Json.Serialize(new
        {
            passed, applicationSha256 = hash, dpi, failure, checks = Checks,
            scope = "Actual Windows desktop at the fixture's DPI. Search fixture rows use locally synthesized PCM audio. The app's actual export path uses the shipped FFmpeg components."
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
                        if (reopened) VerifyReopenedFormat();
                        else await VerifySearch();
                    }
                    catch (Exception error) { failure = error.ToString(); }
                    finally { Call("RequestExit"); }
                }));
            };
            Application.Run(form);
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
        var play = Optional<Button>("SearchPlayResults");
        Check("Search opens with source picker, input and result table",
            !home.Visible && source.Visible && keyword.Visible && grid.Visible);
        Check("Play is visible and disabled when there are no results", play != null && play.Visible && !play.Enabled);
        Check("Format can no longer be changed from the search toolbar", !Visible("DownloadFormatSelector"));
        Check("The download format submenu was replaced by the Settings choice",
            !ContainsMenuItem(Named<MenuStrip>("ApplicationMenu").Items, "DownloadFormatMenu"));
        Check("Search does not show the selected/result count", !Visible("ResultSelectionCount"));
        Check("The State column is absent from the search table", !ColumnVisible(grid, "State"));
        Check("The Progress column is absent without an active download", !ColumnVisible(grid, "ProgressText"));
        Check("Source and duration are retained in the search table",
            ColumnVisible(grid, "Provider") && ColumnVisible(grid, "Duration"));

        await VerifyPlaybackAndExport(grid, play);

        Check("Settings still offers all six formats", OpenFormat().Items.Count == 6);
        Named<Panel>("SettingsScroll").ScrollControlIntoView(Named<ComboBox>("SettingsDownloadFormat"));
        Capture("Settings-download-format-175.png");
    }

    private static async Task VerifyPlaybackAndExport(DataGridView grid, Button play)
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
        Check("Play enables when usable search results arrive", play != null && play.Visible && play.Enabled);
        if (play != null && play.CanSelect)
        {
            grid.CurrentCell = grid.Rows[2].Cells["Title"];
            play.PerformClick();
            Check("Play starts the first result when no songs are checked",
                await MakesProgress(tracks[0].Title));
            Call("StopPreview");
            await Task.Delay(80);
            grid.Rows[1].Cells["Selected"].Value = true;
            Check("Checking the second result updates the song selection", tracks[1].Selected);
            play.PerformClick();
            Check("Play starts the first checked song",
                await MakesProgress(tracks[1].Title));
            Call("StopPreview");
            await Task.Delay(80);
        }
        else
        {
            Check("Play starts the first result when no songs are checked", false);
            Check("Play starts the first checked song", false);
        }

        grid.CurrentCell = grid.Rows[0].Cells["Title"];
        Named<TextBox>("SearchKeyword").Text = "本地验收样本";
        var commands = Named<Control>("WorkspaceCommands");
        var searchToolbarButtons = Descendants(commands).OfType<Button>()
            .Where(control => control.Visible).Select(control => control.Name).ToArray();
        Check("The ordinary search toolbar has only the Play button",
            searchToolbarButtons.SequenceEqual(new[] { "SearchPlayResults" }), searchToolbarButtons);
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
