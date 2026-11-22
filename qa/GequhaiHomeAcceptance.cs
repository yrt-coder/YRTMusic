// YRT-GPT. Validate public source metadata and the bundled live home read.
using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using YrtMusic;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class GequhaiHomeAcceptance
{
    private static readonly BindingFlags Private = BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

    private static int Main(string[] args)
    {
        try
        {
            Type source = typeof(MusicService).Assembly.GetType("YrtMusic.GequhaiHome", true);
            MethodInfo read = source.GetMethod("ReadSnapshot", Private);
            var good = new Dictionary<string, object>
            {
                { "url", "https://www.gequhai.com/" }, { "hasHomeSections", true },
                { "latest", new[] {
                    Link("100% 乐队", "/search?s=100%25%20%E4%B9%90%E9%98%9F", null),
                    Link("Duplicate", "/search?s=100%25+%E4%B9%90%E9%98%9F", null),
                    Link("Unknown ref", "https://www.gequhai.com.example.com/search?s=external", null),
                    Link("Blank ref", "/search", null),
                    Link("Plain HTTP", "http://www.gequhai.com/search?s=plain", null),
                } },
                { "popular", new[] {
                    Link("Álbum & 歌曲", "/search?s=%C3%81lbum%20%26%20%E6%AD%8C%E6%9B%B2", "4"),
                    Link("Invalid ranking", "/search?s=invalid", "x"),
                    Link("Unchecked page", "/pack/", "2"),
                } },
                { "artists", new[] { Link("周杰伦", "/search?s=%E5%91%A8%E6%9D%B0%E4%BC%A6", "1") } },
                { "rankings", new[] {
                    Link("热门榜", "/hot-music/", null),
                    Link("飙升榜", "/top/surge", null),
                    Link("Unknown rank", "/private-rank", null),
                    Link("Unexpected query", "/top/new?next=https://example.net", null),
                } },
                { "more", new[] {
                    Link("歌曲打包", "/pack/", null),
                    Link("我的收藏", "/user/record", null),
                    Link("Other action", "javascript:void(0)", null),
                } },
            };
            object snapshot = read.Invoke(null, new object[] { good });
            var latest = ReadList(snapshot, "LatestSearches");
            var popular = ReadList(snapshot, "PopularSearches");
            var artists = ReadList(snapshot, "HotArtists");
            Require(latest.Length == 1 && Equals(Get(latest[0], "SearchTerm"), "100% 乐队"), "Home terms decode and deduplicate");
            Require(popular.Length == 1 && Equals(Get(popular[0], "SearchTerm"), "Álbum & 歌曲") &&
                Equals(Get(popular[0], "Rank"), 4), "Ranking preserves the published integer and decoded title");
            Require(artists.Length == 1 && Equals(Get(artists[0], "Label"), "周杰伦"), "Artist metadata");
            Require(ReadList(snapshot, "Rankings").Length == 2, "Only published chart routes");
            Require(ReadList(snapshot, "More").Length == 2, "Only published website More references");
            good["url"] = "https://www.gequhai.com.example.net/";
            try { read.Invoke(null, new object[] { good }); throw new Exception("Foreign home snapshot was accepted."); }
            catch (TargetInvocationException ex) { Require(ex.InnerException is InvalidDataException, "Home source is checked independently"); }

            CheckReusableSearchForm();
            if (args.Length > 0) RunLive(args).GetAwaiter().GetResult();
            Console.WriteLine("PASS Gequhai home metadata and origin checks");
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error); return 1; }
    }

    private static void CheckReusableSearchForm()
    {
        MethodInfo reuse = typeof(MusicService).GetMethod("CanReuseSearchHome", Private);
        var page = new Dictionary<string, object> {
            { "url", "https://www.gequhai.com/" }, { "ready", "interactive" },
            { "domReady", true }, { "hasSearchForm", true }
        };
        Func<bool> canReuse = () => (bool)reuse.Invoke(null, new object[] { page });
        Require(canReuse(), "Reuse a ready canonical page with a usable search form");
        page["domReady"] = false;
        Require(!canReuse(), "A loading page falls back to ordinary navigation");
        page["ready"] = "complete";
        Require(canReuse(), "Complete readiness is usable even without a navigation timing sample");
        page["hasSearchForm"] = false;
        Require(!canReuse(), "A missing search button or input falls back to ordinary navigation");
        page["hasSearchForm"] = true;
        foreach (string url in new[] { "http://www.gequhai.com/", "https://www.gequhai.com/search",
            "https://www.gequhai.com/?redirect=1", "https://www.gequhai.com.example.net/", "about:blank" })
        {
            page["url"] = url;
            Require(!canReuse(), "Reuse rejects noncanonical pages");
        }
        page["url"] = "https://www.gequhai.com/";
        foreach (string notice in new[] { "Verify you are human", "429 Too Many", "Access denied" })
        {
            page["attentionPanels"] = new[] { notice };
            try { canReuse(); throw new Exception("An attention page was reused."); }
            catch (TargetInvocationException error)
            {
                Require(error.InnerException.GetType().Name == "SiteAttentionException",
                    "Normal website restrictions interrupt the search");
            }
        }
    }

    private static async Task RunLive(string[] args)
    {
        Directory.CreateDirectory(args[0]);
        using (var service = new MusicService(Path.Combine(args[0], "Data")))
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(55)))
        {
            var result = (Task)typeof(MusicService).GetMethod("LoadGequhaiHomeAsync", Private).Invoke(service, new object[] { deadline.Token });
            await result.ConfigureAwait(false);
            object home = result.GetType().GetProperty("Result").GetValue(result, null);
            var latest = ReadList(home, "LatestSearches");
            var popular = ReadList(home, "PopularSearches");
            var artists = ReadList(home, "HotArtists");
            var rankings = ReadList(home, "Rankings");
            Require(latest.Length > 0 && popular.Length > 0 && artists.Length > 0 && rankings.Length > 0,
                "The real homepage supplies all three sections and the chart menu");
            var chartLinks = rankings.Where(link => new[] { "/hot-music/", "/singer", "/top/new" }
                .Contains(((Uri)Get(link, "Uri")).AbsolutePath)).ToArray();
            var charts = new Dictionary<string, object>();
            if (args.Length == 2 && args[1] == "--charts")
            {
                var loadChart = typeof(MusicService).GetMethod("LoadGequhaiHomeChartAsync", Private);
                foreach (object link in chartLinks)
                {
                    Uri address = (Uri)Get(link, "Uri");
                    var task = (Task)loadChart.Invoke(service, new object[] { address, deadline.Token });
                    await task.ConfigureAwait(false);
                    object chart = task.GetType().GetProperty("Result").GetValue(task, null);
                    var entries = ReadList(chart, "Entries");
                    Require(entries.Length > 0, "Live chart entries for " + address.AbsolutePath);
                    charts.Add(address.AbsolutePath, new { title = Get(chart, "Title"), rows = entries.Length });
                }
            }
            string summary = Json.Serialize(new { passed = true, latest = latest.Length, popular = popular.Length,
                artists = artists.Length, rankings = rankings.Select(link => new { label = Get(link, "Label"),
                path = ((Uri)Get(link, "Uri")).AbsolutePath }).ToArray(), publicChartMetadata = charts });
            File.WriteAllText(Path.Combine(args[0], "GequhaiHomeAcceptance.json"), summary);
            Console.WriteLine(summary);
        }
    }

    private static Dictionary<string, object> Link(string label, string url, string rank)
    { return new Dictionary<string, object> { { "label", label }, { "url", url }, { "rank", rank } }; }
    private static object[] ReadList(object value, string name) { return ((IEnumerable)Get(value, name)).Cast<object>().ToArray(); }
    private static object Get(object value, string name)
    { return value.GetType().GetProperty(name, Private | BindingFlags.Public).GetValue(value, null); }
    private static void Require(bool passed, string message) { if (!passed) throw new Exception(message); }
}
