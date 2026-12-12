using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

internal static class GequhaiOfflineSearchAcceptance
{
    private const string Query = "Beyond";
    private const string HistoricalTime = "2026-12-06T03:23:17.7942610Z";
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    private static readonly Dictionary<string, bool> Checks = new Dictionary<string, bool>();

    private sealed class HistoricalQueue
    {
        public List<MusicItem> Tracks { get; set; }
    }

    [STAThread]
    private static int Main(string[] args)
    {
        string run = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(run);
        var historic = Json.Deserialize<HistoricalQueue>(File.ReadAllText(args[1]));
        Check("owned historical rows", historic.Tracks.Count == 75 &&
            historic.Tracks.Select(item => item.SourcePage).Distinct().Count() == 75 &&
            historic.Tracks.All(item => item.SourcePage.StartsWith("https://www.gequhai.com/play/", StringComparison.Ordinal)));
        SearchResult original = Result(Query, true);
        original.Items = historic.Tracks;
        original.PagesVisited = original.PagesDiscovered = 5;

        string validation = Path.Combine(run, "validation");
        Directory.CreateDirectory(validation);
        using (var service = new MusicService(validation)) Remember(Cache(service), Query, original);
        using (var service = new MusicService(validation))
        {
            object reopened = Cache(service);
            service.InvalidateSearch(Query);
            SearchResult previous = Recover(reopened, "beyond", Result("beyond", false));
            Check("persists across service restart and refresh", previous.IsCached && previous.Items.Count == 75);
            Check("shows saved retrieval date and keeps failure", !previous.IsComplete && previous.Error == "fixture connection closed" &&
                DateTimeOffset.Parse(previous.LastUpdatedUtc) == DateTimeOffset.Parse(HistoricalTime));
            Check("keeps row order and canonical IDs", previous.Items.Select(item => item.SourcePage)
                .SequenceEqual(original.Items.Select(item => item.SourcePage)));
            Check("query isolation", !Recover(reopened, "different query", Result("different query", false)).IsCached);
            var partial = Result(Query, false);
            partial.Items.Add(original.Items[0]);
            Check("keeps fresh partial rows", !Recover(reopened, Query, partial).IsCached && partial.Items.Count == 1);
            var cancelled = Result(Query, false);
            cancelled.Cancelled = true;
            Check("cancellation does not restore rows", !Recover(reopened, Query, cancelled).IsCached);
            Remember(reopened, Query, partial);
            Check("partial failures do not overwrite a complete result", Recover(reopened, Query, Result(Query, false)).Items.Count == 75);
            var oversized = Result(Query, true);
            oversized.Items = Enumerable.Range(1, 501).Select(index => new MusicItem
                { Title = "Fixture", Artist = "", SourcePage = "https://www.gequhai.com/play/" + index }).ToList();
            Remember(reopened, Query, oversized);
            Check("oversized complete results keep the earlier saved result", Recover(reopened, Query, Result(Query, false)).Items.Count == 75);
            string file = Path.Combine(validation, "gequhai-search-snapshots.json");
            string content = File.ReadAllText(file);
            Check("stores public metadata only", !new[] { "SourcePage", "FilePath", "Favorite", "ArtworkUrl" }
                .Any(key => content.Contains("\"" + key + "\"")));
            if (args.Contains("--ui")) VerifySearchStatus(Path.Combine(run, "view-profile"), previous);
            Remember(reopened, Query, Result(Query, true));
            Check("verified zero hits invalidate prior results", !Recover(reopened, Query, Result(Query, false)).IsCached);
            File.WriteAllText(file, content.Replace("\"Id\":\"331\"", "\"Id\":\"https://example.invalid\""));
            Check("rejects invalid rows from disk", !Recover(reopened, Query, Result(Query, false)).IsCached);
            File.WriteAllText(file, "{ incomplete json");
            Check("ignores unreadable cache", !Recover(reopened, Query, Result(Query, false)).IsCached);
        }

        object outcome = null;
        bool refresh = args.Contains("--refresh-live");
        if (args.Contains("--live") || refresh)
        {
            string profile = Path.Combine(run, "isolated-profile");
            using (var service = new MusicService(profile)) Remember(Cache(service), Query, original);
            using (var service = new MusicService(profile))
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(40)))
            {
                if (refresh)
                {
                    object memory = typeof(MusicService).GetField("memoryCache", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(service);
                    memory.GetType().GetMethod("PutSearch", BindingFlags.Instance | BindingFlags.NonPublic)
                        .Invoke(memory, new object[] { Query, original });
                    service.WarmBrowserAsync(timeout.Token).GetAwaiter().GetResult();
                }
                else service.InvalidateSearch(Query);
                long initialBrowser = ReadBrowserPid(profile);
                var started = Stopwatch.StartNew();
                SearchResult returned;
                if (refresh)
                {
                    var retry = typeof(MusicService).GetMethod("SearchAsync", BindingFlags.Instance | BindingFlags.NonPublic,
                        null, new[] { typeof(string), typeof(bool?), typeof(bool), typeof(CancellationToken) }, null);
                    returned = ((System.Threading.Tasks.Task<SearchResult>)retry.Invoke(service,
                        new object[] { Query, true, true, timeout.Token })).GetAwaiter().GetResult();
                }
                else returned = service.SearchAsync(Query, timeout.Token).GetAwaiter().GetResult();
                long finalBrowser = ReadBrowserPid(profile);
                if (refresh) Check("explicit refresh starts a new browser session", initialBrowser != 0 && finalBrowser != 0 && initialBrowser != finalBrowser);
                bool live = returned.IsComplete && !returned.IsCached && returned.Items.Count > 0;
                bool partial = !returned.IsCached && !returned.IsComplete && returned.PagesVisited > 0 && returned.Items.Count > 0;
                bool cache = returned.IsCached && !returned.IsComplete && returned.Items.Count == 75 &&
                    !String.IsNullOrWhiteSpace(returned.Error) && returned.PagesVisited == 0;
                Check("normal search entry returns live or explicitly historical rows", live || partial || cache);
                if (refresh) Check("explicit refresh skips even a fresh in-memory snapshot",
                    live || partial || cache && returned.PagesVisited == 0 && !String.IsNullOrWhiteSpace(returned.Error));
                outcome = new { live, partial, cache, items = returned.Items.Count, returned.PagesVisited, returned.Error,
                    returned.LastUpdatedUtc, initialBrowser, finalBrowser, elapsedMs = started.ElapsedMilliseconds };
            }
        }
        string report = Json.Serialize(new { passed = Checks.Values.All(value => value), checks = Checks, outcome });
        File.WriteAllText(Path.Combine(run, refresh ? "GequhaiFreshRetryAcceptance.json" : "GequhaiOfflineSearchAcceptance.json"), report);
        Console.WriteLine(report);
        return Checks.Values.All(value => value) ? 0 : 1;
    }

    private static SearchResult Result(string query, bool complete)
    {
        return new SearchResult { QueryUsed = query, SourceUrl = "https://www.gequhai.com/search?s=" + Uri.EscapeDataString(query),
            Items = new List<MusicItem>(), IsComplete = complete, PagesVisited = complete ? 1 : 0,
            PagesDiscovered = complete ? 1 : 0, LastUpdatedUtc = HistoricalTime, Error = complete ? "" : "fixture connection closed" };
    }

    private static long ReadBrowserPid(string profile)
    {
        string file = Path.Combine(profile, "chrome-profile", "YrtBrowserHost.ready.json");
        if (!File.Exists(file)) return 0;
        var values = Json.Deserialize<Dictionary<string, object>>(File.ReadAllText(file));
        object pid;
        return values.TryGetValue("browserProcessId", out pid) ? Convert.ToInt64(pid) : 0;
    }

    private static void VerifySearchStatus(string profile, SearchResult fallback)
    {
        Directory.CreateDirectory(profile);
        File.WriteAllText(Path.Combine(profile, "settings.json"), "{\"Language\":\"zh-CN\",\"MinimizeOnClose\":false}");
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using (var window = new MainForm(profile, Path.Combine(profile, "Downloads")))
        {
            const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
            Type type = typeof(MainForm);
            type.GetMethod("ShowLibraryPage", Private).Invoke(window, new object[] { "Search" });
            type.GetMethod("ApplySearchResult", Private).Invoke(window, new object[] { fallback });
            var results = (DataGridView)type.GetField("results", Private).GetValue(window);
            var status = (Label)type.GetField("status", Private).GetValue(window);
            var notice = (Label)type.GetField("notice", Private).GetValue(window);
            Check("search UI shows all historical rows and the online failure", results.RowCount == 75 &&
                status.Text.Contains("联网搜索失败") && status.Text.Contains("75"));
            Check("search UI identifies the saved date and retries", notice.Text.Contains("2026年12月6日") &&
                notice.Text.Contains("Ctrl+R"));
        }
    }

    private static object Cache(MusicService service)
    { return typeof(MusicService).GetField("searchSnapshots", BindingFlags.Instance | BindingFlags.NonPublic).GetValue(service); }

    private static void Remember(object cache, string query, SearchResult result)
    { cache.GetType().GetMethod("Remember", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(cache, new object[] { query, result }); }

    private static SearchResult Recover(object cache, string query, SearchResult result)
    { return (SearchResult)cache.GetType().GetMethod("UseLastCompleteResult", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(cache, new object[] { query, result }); }

    private static void Check(string name, bool passed) { Checks.Add(name, passed); }
}
