// Exercise the app's download, byte staging, and workspace navigation together.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

internal static class DownloadProgressAcceptance
{
    private const BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private const int Chunk = 128 * 1024;
    private static readonly Dictionary<string, bool> Checks = new Dictionary<string, bool>();
    private static readonly Dictionary<string, string> Samples = new Dictionary<string, string>();

    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string error = null;
        try
        {
            string data = Path.Combine(args[0], "Data");
            string output = Path.Combine(args[0], "Audio");
            Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, "settings.json"), "{\"Language\":\"en\",\"MinimizeOnClose\":false}");
            using (var main = new MainForm(data, output))
            using (var store = new AudioCacheStore(Path.Combine(args[0], "Cache"), 0, 0))
            {
                main.ShowInTaskbar = false;
                typeof(MainForm).GetField("homeLiveLoaded", Hidden).SetValue(main, true);
                main.Show();
                Wait(() => !(bool)Field<object>(main, "libraryOperation"), "library startup");
                TestTransfer(main, store, true, true);
                TestTransfer(main, store, false, false);
                main.Hide();
            }
        }
        catch (Exception failure) { error = failure.ToString(); }
        bool passed = error == null && Checks.Count != 0 && Checks.Values.All(value => value);
        File.WriteAllText(Path.Combine(args[0], "DownloadProgressAcceptance.json"),
            new JavaScriptSerializer().Serialize(new { passed, error, checks = Checks, samples = Samples }), new UTF8Encoding(false));
        return passed ? 0 : 1;
    }

    private static void TestTransfer(MainForm main, AudioCacheStore store, bool known, bool success)
    {
        const int bodyLength = 2 * 1024 * 1024;
        string label = known ? "Known" : "Unknown";
        Navigate(main, "Search");
        var track = new MusicItem { Title = label, Artist = "Fixture", ProviderId = "youtube",
            SourcePage = "https://www.youtube.com/watch?v=" + (known ? "NGgTRm88PDg" : "vv7d7KN6FX4"), State = "Not downloaded" };
        Call(main, "ClearSearchRows");
        Call(main, "AppendSearchRows", new object[] { new[] { track } });

        var service = Field<MusicService>(main, "service");
        service.DownloadFormat = "WAV";
        var next = new TaskCompletionSource<bool>();
        var input = new PausedAudioStream(AudioFixture(bodyLength), next.Task, !success);
        var stage = typeof(MainForm).GetMethod("StoreDownloadAudioAsync", BindingFlags.Static | BindingFlags.NonPublic);
        var leaseConstructor = typeof(DownloadAudioSource).GetConstructor(Hidden, null,
            new[] { typeof(AudioCacheReadLease), typeof(Action) }, null);
        var identity = new AudioCacheIdentity("youtube", label, "fixture");
        Func<MusicItem, CancellationToken, Action<long, long>, Task<DownloadAudioSource>> acquire = async (item, token, progress) =>
        {
            using (input)
            {
                var staged = (Task<AudioCacheEntryInfo>)stage.Invoke(null,
                    new object[] { store, identity, item, "audio/wav", known ? (long?)bodyLength : null, input, token, progress });
                await staged.ConfigureAwait(false);
            }
            AudioCacheReadLease lease;
            if (!store.TryAcquire(identity, out lease)) throw new InvalidOperationException("Fixture source was not cached");
            return (DownloadAudioSource)leaseConstructor.Invoke(new object[] { lease, null });
        };
        typeof(MusicService).GetField("AcquireDownloadSourceAsync", Hidden).SetValue(service, acquire);

        var progressText = Field<Label>(main, "transferText");
        var host = Field<Control>(main, "progressHost");
        var status = Field<Label>(main, "status");
        var bar = Field<ProgressBar>(main, "transferProgress");
        var grid = Field<DataGridView>(main, "results");
        var task = (Task)Call(main, "DownloadItemsAsync", new object[] { new[] { track } });
        string amount = known ? "0.13 MB / 2.00 MB" : "128.0 KB / Total unknown";
        Wait(() => progressText.Text.Contains(amount), label + " actual first chunk");
        Samples[label + "Transfer"] = progressText.Text;
        Checks[label + " Search shows actual amount and expected bar style"] = host.Visible &&
            bar.Style == (known ? ProgressBarStyle.Continuous : ProgressBarStyle.Marquee) && (!known || bar.Value == 6);
        Checks[label + " Search row shows the same amount"] = grid.Columns["ProgressText"].Visible &&
            Convert.ToString(grid.Rows[0].Cells["ProgressText"].FormattedValue) == amount;
        foreach (string page in new[] { "Favorites", "Local", "Recent", "Playlist", "Home" })
        {
            Navigate(main, page);
            Checks[label + " does not leak to " + page] = !host.Visible && !status.Visible && !grid.Columns["ProgressText"].Visible;
        }
        Navigate(main, "Search");
        var settings = typeof(MainForm).GetNestedType("SettingsSection", BindingFlags.NonPublic);
        Call(main, "ShowSettingsPage", Enum.Parse(settings, "General"));
        Checks[label + " does not leak to Settings"] = !host.Visible && !status.Visible;
        Navigate(main, "Active");
        Checks[label + " Active retains its queue row and hides Search feedback"] =
            grid.Rows.Count == 1 && grid.Columns["ProgressText"].Visible && !host.Visible &&
            Field<Button>(main, "cancel").Visible;
        Navigate(main, "Search");
        Checks[label + " returning to Search restores exact progress"] = host.Visible && progressText.Text.Contains(amount);
        Navigate(main, "Favorites");
        next.TrySetResult(true);
        Wait(() => task.IsCompleted, label + " operation settled");
        task.GetAwaiter().GetResult();
        Checks[label + " settle did not reveal feedback in Favorites"] = !host.Visible && !status.Visible;
        Navigate(main, "Local");
        Checks[label + " Local active count resets to zero"] = Field<Control>(main, "activeTab").Text.EndsWith("0") && !host.Visible;
        Navigate(main, "Active");
        Checks[label + " completed or failed action leaves the active list"] = grid.Rows.Count == 0;
        Navigate(main, "Search");
        Samples[label + "Terminal"] = progressText.Text;
        Checks[label + " Search renders coherent terminal state"] = host.Visible && status.Visible &&
            status.Text.Contains(success ? "1/1" : "0/1") &&
            progressText.Text.Contains(success ? "Verified and saved · 100%" : "Failed; you can retry") &&
            !progressText.Text.Contains("Downloading") && !progressText.Text.Contains("Total unknown") &&
            bar.Style == ProgressBarStyle.Continuous && bar.Value == (success ? 100 : 0);
        Checks[label + " operation settled as expected"] = success
            ? track.State == "Completed" && File.Exists(track.FilePath)
            : track.State == "Failed" && String.IsNullOrWhiteSpace(track.FilePath);
    }

    private static byte[] AudioFixture(int totalLength)
    {
        using (var output = new MemoryStream())
        using (var writer = new BinaryWriter(output))
        {
            writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(totalLength - 8);
            writer.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16); writer.Write((short)1); writer.Write((short)1);
            writer.Write(8000); writer.Write(16000); writer.Write((short)2); writer.Write((short)16);
            writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(totalLength - 44);
            writer.Write(new byte[totalLength - 44]); writer.Flush();
            return output.ToArray();
        }
    }

    private sealed class PausedAudioStream : MemoryStream
    {
        private readonly Task gate;
        private readonly bool fail;
        internal PausedAudioStream(byte[] audio, Task gate, bool fail) : base(audio, false)
        { this.gate = gate; this.fail = fail; }
        public override bool CanSeek { get { return false; } }
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token)
        {
            if (Position >= Chunk)
            {
                await gate.ConfigureAwait(false);
                if (fail) throw new IOException("Fixture transfer was interrupted");
            }
            return await base.ReadAsync(buffer, offset, count, token).ConfigureAwait(false);
        }
    }

    private static T Field<T>(MainForm main, string field)
    { return (T)typeof(MainForm).GetField(field, Hidden).GetValue(main); }

    private static object Call(MainForm main, string method, params object[] arguments)
    { return typeof(MainForm).GetMethod(method, Hidden).Invoke(main, arguments); }

    private static void Navigate(MainForm main, string page)
    {
        Call(main, "ShowLibraryPage", page);
        Application.DoEvents();
        if (Field<string>(main, "libraryPage") != page) throw new InvalidOperationException("Could not navigate to " + page);
    }

    private static void Wait(Func<bool> ready, string step)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(20);
        while (!ready() && DateTime.UtcNow < deadline)
        { Application.DoEvents(); Thread.Sleep(10); }
        if (!ready()) throw new TimeoutException(step);
        Application.DoEvents();
    }
}
