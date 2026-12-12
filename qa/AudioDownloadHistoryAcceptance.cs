// Audio download history behavior on an isolated desktop and a fresh user directory.
using System;
using System.Collections.Generic;
using System.ComponentModel;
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

internal static class AudioDownloadHistoryAcceptance
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private const string Header = "Audio download history";
    private static readonly Dictionary<string, bool> Checks = new Dictionary<string, bool>();
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

    private static void Check(string name, bool success)
    {
        Checks.Add(name, success);
        Console.WriteLine((success ? "PASS " : "FAIL ") + name);
    }

    public sealed class SerializationProbeSong : LibrarySong
    {
        public bool WouldCopy { get { throw new InvalidOperationException("No-change history copied the library document."); } }
    }

    [DllImport("user32.dll")]
    private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);

    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Directory.CreateDirectory(args[0]);
        string error = null;
        try
        {
            LibraryChecks(args[0]);
            HistoryChecks(args[0]);
            DamagedHistoryChecks(args[0]);
        }
        catch (Exception failure)
        {
            error = failure.ToString();
            Console.Error.WriteLine(error);
        }
        bool passed = error == null && Checks.Count != 0 && Checks.Values.All(x => x);
        File.WriteAllText(Path.Combine(args[0], "AudioDownloadHistoryAcceptance.json"),
            Json.Serialize(new { passed, error, checks = Checks }), new UTF8Encoding(false));
        return passed ? 0 : 1;
    }

    private static void LibraryChecks(string root)
    {
        string data = Path.Combine(root, "Library");
        Directory.CreateDirectory(data);
        string file = Path.Combine(data, "Finished.wav");
        File.WriteAllText(file, "isolated audio fixture");
        var old = new DownloadRecord
        {
            Id = "old", State = "已完成", FilePath = file, Title = "Finished",
            SourcePage = "https://www.gequhai.com/play/541", UpdatedAt = "2026-11-27T00:00:00+08:00"
        };
        using (var store = new LibraryStore(data))
        {
            Check("Existing Chinese completion is imported", store.ImportHistory(new[] { old, old }) == 1);
            string documentPath = Path.Combine(data, "library.json");
            var initial = File.ReadAllBytes(documentPath);
            object document = typeof(LibraryStore).GetField("document", Hidden).GetValue(store);
            var songs = (List<LibrarySong>)document.GetType().GetProperty("Songs").GetValue(document, null);
            songs.Add(new SerializationProbeSong());
            try
            {
                int imported = store.ImportHistory(new[] { null, old, old,
                    new DownloadRecord { Id = "pending", State = "Cancelled", FilePath = file },
                    new DownloadRecord { Id = "video", State = "Completed", FilePath = Path.ChangeExtension(file, ".mp4") } });
                Check("No-change history skips the full document copy", imported == 0);
            }
            catch (Exception failure)
            {
                Check("No-change history skips the full document copy", false);
                Console.WriteLine(failure.GetBaseException().Message);
            }
            finally { songs.RemoveAt(songs.Count - 1); }
            Check("Unchanged library bytes are preserved", initial.SequenceEqual(File.ReadAllBytes(documentPath)));
            var knownFile = new DownloadRecord { Id = "existing-path", State = "Completed", FilePath = file };
            Check("Same path with a new history ID is still deduplicated", store.ImportHistory(new[] { knownFile }) == 0);
            string registered = File.ReadAllText(documentPath);
            Check("New ID for a known path is still persisted", registered != Encoding.UTF8.GetString(initial) && store.GetFiles().Count == 1);
        }
        using (var reloaded = new LibraryStore(data))
            Check("Imported records survive restart without duplicates", reloaded.ImportHistory(new[] { old, old }) == 0 &&
                reloaded.GetFiles().Count == 1);
    }

    private static void HistoryChecks(string root)
    {
        string data = Path.Combine(root, "Ui");
        Directory.CreateDirectory(data);
        string saved = Path.Combine(data, "Finished.wav");
        var savedBytes = new byte[] { 18, 29, 47, 93 };
        File.WriteAllBytes(saved, savedBytes);
        string historyPath = Path.Combine(data, "history.json");
        const string youtube = "https://www.youtube.com/watch?v=audioQa0001";
        const string direct = "https://clips.example.invalid/archive.wav";
        string video = Path.Combine(data, "Duplicate source.mp4");
        var videoBytes = new byte[] { 0, 32, 64, 128 };
        File.WriteAllBytes(video, videoBytes);
        string videoRecords = Path.Combine(data, "downloaded-videos");
        Directory.CreateDirectory(videoRecords);
        string videoEntry = Path.Combine(videoRecords, "4e90beda50ac40b4afe2b789cd66c577.json");
        File.WriteAllText(videoEntry, Json.Serialize(new DownloadedVideoRecord
        {
            VideoId = "audioQa0001", Title = "Video of the same track", FilePath = video,
            FileBytes = videoBytes.Length, CompletedUtc = DateTime.UtcNow
        }));
        var videoHistoryBytes = File.ReadAllBytes(videoEntry);
        File.WriteAllText(historyPath, Json.Serialize(new[]
        {
            Record("finished", "Already saved", "Completed", youtube, saved),
            Record("cancelled", "Retry this", "已取消", youtube + "&ignored=private"),
            Record("same-source", "Retry this earlier", "Failed", youtube),
            Record("unselected", "Unselected failure", "Failed", "https://www.gequhai.com/play/542"),
            Record("manual", "Verification required", "Action required", "https://www.gequhai.com/play/543",
                detail: "Complete the source verification first."),
            Record("direct", "Legacy direct URL", "Failed", direct)
        }));
        var attempts = new List<MusicItem>();
        using (var main = new MainForm(data, data))
        {
            main.ShowInTaskbar = false;
            typeof(MainForm).GetMethod("ShowLibraryPage", Hidden).Invoke(main, new object[] { "Local" });
            main.Show();
            Pump(() => !(bool)typeof(MainForm).GetField("libraryOperation", Hidden).GetValue(main));
            var service = (MusicService)typeof(MainForm).GetField("service", Hidden).GetValue(main);
            typeof(MusicService).GetField("AcquireDownloadSourceAsync", Hidden).SetValue(service,
                (Func<MusicItem, CancellationToken, Action<long, long>, Task<DownloadAudioSource>>)delegate(MusicItem track, CancellationToken token, Action<long, long> progress)
                {
                    attempts.Add(track);
                    var failure = new TaskCompletionSource<DownloadAudioSource>();
                    failure.SetException(new InvalidOperationException("Isolated retry fixture"));
                    return failure.Task;
                });
            var more = (ContextMenuStrip)typeof(MainForm).GetField("localMoreMenu", Hidden).GetValue(main);
            var menu = more.Items.Cast<ToolStripItem>().FirstOrDefault(item => item.Name == "LocalAudioDownloadHistory");
            Check("Local More exposes audio download history", menu != null);
            if (menu == null) return;
            menu.PerformClick();
            Pump(() => Application.OpenForms.Cast<Form>().Any(form => form.Name == "DownloadHistoryWindow"));
            Form history = Application.OpenForms.Cast<Form>().SingleOrDefault(form => form.Name == "DownloadHistoryWindow");
            Check("Download history opens modeless with the main form as owner", history != null && history.Owner == main && main.Enabled);
            if (history == null) return;
            var grid = (DataGridView)history.Controls.Find("DownloadHistoryGrid", true).Single();
            var retry = (Button)history.Controls.Find("HistoryRetrySelected", true).Single();
            var detail = (Label)history.Controls.Find("HistoryDetail", true).Single();
            Check("Restarted history displays all four recorded states and excludes MP4 records", grid.Rows.Count == 6 &&
                !grid.Rows.Cast<DataGridViewRow>().Any(row => (string)row.Cells["Title"].Value == "Video of the same track"));
            var filter = (ComboBox)history.Controls.Find("HistoryFilter", true).Single();
            filter.SelectedIndex = 3;
            Check("The cancelled filter finds the legacy state", grid.Rows.Count == 1 &&
                (string)grid.Rows[0].Cells["Title"].Value == "Retry this");
            filter.SelectedIndex = 0;
            DataGridViewRow directRow = grid.Rows.Cast<DataGridViewRow>().Single(row => (string)row.Cells["Title"].Value == "Legacy direct URL");
            grid.CurrentCell = directRow.Cells["Title"];
            Check("Legacy direct audio requires pasting again and cannot retry", directRow.Cells["Selected"].ReadOnly &&
                !String.IsNullOrWhiteSpace(detail.Text) && !detail.Text.Contains(direct) && !retry.Enabled);
            var verifyRow = grid.Rows.Cast<DataGridViewRow>().Single(row => (string)row.Cells["Title"].Value == "Verification required");
            grid.CurrentCell = verifyRow.Cells["Title"];
            Check("Verification-required record retains the source guidance", verifyRow.Cells["Selected"].ReadOnly &&
                detail.Text.Contains("Complete the source verification first."));
            DataGridViewRow selected = grid.Rows.Cast<DataGridViewRow>().Single(row => (string)row.Cells["Title"].Value == "Retry this");
            grid.CurrentCell = selected.Cells["Title"];
            Check("Saved track and direct links are never selected automatically", attempts.Count == 0 && !retry.Enabled);
            selected.Cells["Selected"].Value = true;
            grid.Rows.Cast<DataGridViewRow>().Single(row => (string)row.Cells["Title"].Value == "Retry this earlier").Cells["Selected"].Value = true;
            Check("A selected compatible cancelled track can be retried", retry.Enabled);
            MethodInfo setBusy = history.GetType().GetMethod("SetOperationBusy");
            setBusy.Invoke(history, new object[] { true });
            Check("Busy history cannot start a second download", !retry.Enabled && selected.Cells["Selected"].ReadOnly);
            setBusy.Invoke(history, new object[] { false });
            Check("Returning to idle preserves source restrictions", retry.Enabled && directRow.Cells["Selected"].ReadOnly);
            Capture(history, Path.Combine(root, "AudioDownloadHistory.png"));
            retry.PerformClick();
            Pump(() => attempts.Count > 0 && !(bool)typeof(MainForm).GetField("busy", Hidden).GetValue(main));
            Check("Two selected records for the same canonical source are retried only once", attempts.Count == 1 && attempts[0].SourcePage == youtube);
            Check("Already saved audio and its separate video record are unchanged", savedBytes.SequenceEqual(File.ReadAllBytes(saved)) &&
                videoBytes.SequenceEqual(File.ReadAllBytes(video)) && videoHistoryBytes.SequenceEqual(File.ReadAllBytes(videoEntry)));
            Check("One failed retry was persisted separately", service.GetDownloadHistory().Count(record =>
                record.State == "Failed" && record.Detail.Contains("Isolated retry fixture")) == 1);
            history.Close();
            typeof(MainForm).GetMethod("RequestExit", Hidden).Invoke(main, null);
        }
    }

    private static void DamagedHistoryChecks(string root)
    {
        string data = Path.Combine(root, "Damaged");
        Directory.CreateDirectory(data);
        string historyPath = Path.Combine(data, "history.json");
        byte[] damaged = Encoding.UTF8.GetBytes("{unterminated-history");
        File.WriteAllBytes(historyPath, damaged);
        using (var main = new MainForm(data, data))
        {
            main.ShowInTaskbar = false;
            main.Show();
            typeof(MainForm).GetMethod("ShowHistory", Hidden).Invoke(main, null);
            Form history = Application.OpenForms.Cast<Form>().Single(form => form.Name == "DownloadHistoryWindow");
            var warning = (Label)history.Controls.Find("HistoryWarning", true).Single();
            Check("Damaged history remains intact and the window explains recovery",
                warning.Visible && !String.IsNullOrWhiteSpace(warning.Text) &&
                damaged.SequenceEqual(File.ReadAllBytes(historyPath)) && !File.Exists(Path.Combine(data, "history-recovered.json")));
            history.Close();
            typeof(MainForm).GetMethod("RequestExit", Hidden).Invoke(main, null);
        }
    }

    private static DownloadRecord Record(string id, string title, string state, string page, string file = "", string detail = "")
    {
        return new DownloadRecord { Id = id, Title = title, Artist = "Fixture", State = state,
            SourcePage = page, FilePath = file, Detail = detail, UpdatedAt = "2026-11-27T00:00:00+08:00" };
    }

    private static void Pump(Func<bool> condition)
    {
        DateTime until = DateTime.UtcNow.AddSeconds(6);
        while (DateTime.UtcNow < until)
        {
            Application.DoEvents();
            if (condition()) return;
            Thread.Sleep(20);
        }
    }

    private static void Capture(Form window, string path)
    {
        using (var frame = new Bitmap(window.Width, window.Height))
        using (Graphics graphics = Graphics.FromImage(frame))
        {
            IntPtr dc = graphics.GetHdc();
            try { if (!PrintWindow(window.Handle, dc, 2)) return; }
            finally { graphics.ReleaseHdc(dc); }
            frame.Save(path, ImageFormat.Png);
        }
    }
}
