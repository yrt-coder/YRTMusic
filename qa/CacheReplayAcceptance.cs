// YRT-GPT. Reopen a verified gequhai cache in a new Windows process without a browser.
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class CacheReplayAcceptance
{
    private const string TrackUrl = "https://www.gequhai.com/play/478";
    private const string TrackTitle = "光辉岁月";
    private static readonly BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;

    private sealed class Observation
    {
        public bool browserAbsent { get; set; }
        public bool catalogReopened { get; set; }
        public bool rowHandlerEntered { get; set; }
        public bool sourceResolutionAttempted { get; set; }
        public bool cacheLeaseObserved { get; set; }
        public bool cacheLoopbackTicketMatched { get; set; }
        public long? firstProgressMs { get; set; }
        public double? playerReportedDurationSeconds { get; set; }
        public string error { get; set; }
    }

    private static T Field<T>(object instance, string name)
    {
        return (T)instance.GetType().GetField(name, Hidden).GetValue(instance);
    }

    private static object Call(MainForm form, string name, params object[] arguments)
    {
        return typeof(MainForm).GetMethod(name, Hidden).Invoke(form, arguments);
    }

    private static string Hash(string path)
    {
        using (var input = File.OpenRead(path))
        using (var digest = SHA256.Create())
            return BitConverter.ToString(digest.ComputeHash(input)).Replace("-", "");
    }

    private static async Task ObserveAsync(MainForm form, Observation result)
    {
        Task initialization = Field<Task>(form, "audioCacheInitialization");
        if (await Task.WhenAny(initialization, Task.Delay(5000)) != initialization)
        { result.error = "CacheInitializationTimeout"; return; }
        await initialization;
        var cache = Field<AudioCacheStore>(Field<object>(form, "audioCacheRuntime"), "Store");
        var item = new MusicItem { Title = TrackTitle, Artist = "Beyond", ProviderId = "gequhai",
            SourceId = "478", SourcePage = TrackUrl, State = "Not downloaded" };
        result.catalogReopened = cache.Contains(AudioSources.Identity(item));
        if (!result.catalogReopened) { result.error = "PersistedCacheMissing"; return; }
        Call(form, "AppendSearchRows", (object)new[] { item });
        var grid = Field<DataGridView>(form, "results");
        if (grid.RowCount != 1) { result.error = "AcceptanceRowNotBound"; return; }
        var elapsed = Stopwatch.StartNew();
        typeof(DataGridView).GetMethod("OnCellMouseClick", Hidden).Invoke(grid,
            new object[] { new DataGridViewCellMouseEventArgs(grid.Columns["Title"].Index, 0, grid.Rows[0].Cells["Title"].InheritedStyle.Padding.Left + 10, grid.Rows[0].Height / 2,
                new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0)) });
        MusicItem opened = Field<MusicItem>(form, "currentTrack");
        result.rowHandlerEntered = opened != null && opened.SourcePage == TrackUrl;
        if (!result.rowHandlerEntered) { result.error = "PlaybackEntryNotReached"; return; }

        while (elapsed.ElapsedMilliseconds < 8000)
        {
            var service = Field<MusicService>(form, "service");
            result.sourceResolutionAttempted = Field<bool>(form, "browserUsed") ||
                Field<ChromeSession>(service, "browser") != null;
            if (result.sourceResolutionAttempted) { result.error = "UnexpectedProviderResolution"; return; }
            PlaybackSnapshot playback = Field<PlaybackSnapshot>(form, "playback");
            if (playback != null)
            {
                CachePlaybackTicket ticket = Field<CachePlaybackTicket>(form, "cachedPlaybackTicket");
                Uri address;
                if (ticket != null && String.Equals(ticket.Url, playback.Url, StringComparison.Ordinal) &&
                    Uri.TryCreate(ticket.Url, UriKind.Absolute, out address) && address.IsLoopback)
                    result.cacheLoopbackTicketMatched = true;
                if (cache.GetUsage().ActiveLeases > 0) result.cacheLeaseObserved = true;
                if (playback.State == "Playing" && playback.PositionSeconds > 0.35)
                {
                    result.firstProgressMs = elapsed.ElapsedMilliseconds;
                    result.playerReportedDurationSeconds = playback.DurationSeconds;
                    return;
                }
                if (playback.State == "Failed") { result.error = "LocalPlaybackFailed"; return; }
            }
            await Task.Delay(60);
        }
        result.error = "NoCachePlaybackProgressWithin8Seconds";
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 2) return 2;
        string output = Path.GetFullPath(args[0]);
        string data = Path.Combine(output, "Data");
        string executable = typeof(MainForm).Assembly.Location;
        string before = Hash(executable);
        var json = new JavaScriptSerializer();
        var observation = new Observation { browserAbsent = !Directory.Exists(ChromeSession.BrowserComponentDirectory) };
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.json"), json.Serialize(new {
            Language = "en", Volume = 0, CacheDirectory = Path.Combine(output, "Cache")
        }));
        if (!observation.browserAbsent) observation.error = "ExpectedProviderBrowserToBeUnavailable";
        if (observation.error == null)
        {
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            using (var form = new MainForm(data, Path.Combine(output, "Downloads")))
            {
                form.Shown += async delegate
                {
                    try { await ObserveAsync(form, observation); }
                    catch (Exception error) { observation.error = error.GetBaseException().GetType().Name; }
                    finally { Call(form, "RequestExit"); }
                };
                Application.Run(form);
            }
        }
        string after = Hash(executable);
        bool passed = observation.error == null && observation.browserAbsent && observation.catalogReopened &&
            observation.rowHandlerEntered && observation.cacheLeaseObserved && observation.cacheLoopbackTicketMatched &&
            observation.firstProgressMs.HasValue && !observation.sourceResolutionAttempted && before == after;
        var report = new {
            schemaVersion = 1, passed, applicationSha256 = before, applicationSha256After = after,
            applicationVersion = typeof(MainForm).Assembly.GetName().Version.ToString(),
            executionScope = "ActualWindowsHost", source = TrackUrl, sourceLiveReportSha256 = args[1],
            actualExternalNetwork = false, observation,
            checks = new[] {
                new { name = "Bundled provider browser unavailable in the isolated runtime", passed = observation.browserAbsent },
                new { name = "Fresh application process reopened the persisted cache", passed = observation.catalogReopened },
                new { name = "Search row triggered playback", passed = observation.rowHandlerEntered },
                new { name = "Native player used the leased cache loopback ticket", passed = observation.cacheLeaseObserved && observation.cacheLoopbackTicketMatched },
                new { name = "Playback advanced beyond 0.35 seconds", passed = observation.firstProgressMs.HasValue },
                new { name = "Provider source resolution was not attempted", passed = !observation.sourceResolutionAttempted },
                new { name = "Review executable did not change", passed = before == after }
            },
            scope = "A fresh Windows process replayed the known complete cache with gequhai network resolution unavailable. The original live cache and installed application were not changed."
        };
        File.WriteAllText(Path.Combine(output, "CacheReplayAcceptance.json"), json.Serialize(report));
        Console.WriteLine("Offline cache replay: " + (passed ? "passed" : "not verified") +
            " (first progress ms: " + observation.firstProgressMs + ")");
        return passed ? 0 : 1;
    }
}
