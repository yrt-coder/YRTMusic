using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

internal static class HomeSnapshotCacheAcceptance
{
    private const BindingFlags Static = BindingFlags.Static | BindingFlags.NonPublic;
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static MainForm form;
    private static Type store;
    private static readonly List<string> checks = new List<string>();
    private static string fault;
    private static double cachedRowsObservedAfterShownMs;
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();

    [STAThread]
    private static int Main(string[] args)
    {
        string evidence = args[0];
        var warm = Path.Combine(evidence, "Warm");
        var cold = Path.Combine(evidence, "Cold");
        Directory.CreateDirectory(warm);
        Directory.CreateDirectory(cold);
        try
        {
            var assembly = typeof(MainForm).Assembly;
            store = assembly.GetType("YrtMusic.HomeSnapshotCache", true);
            var source = assembly.GetType("YrtMusic.GequhaiHome", true);
            var valid = Seed();
            object snapshot = source.GetMethod("ReadSnapshot", Static).Invoke(null, new object[] { valid });
            Write(warm, snapshot);
            Check(File.Exists(Path.Combine(warm, "home-discovery.json")) && Read(warm) != null, "Valid public Home entries round-trip through the cache");
            Write(warm, snapshot);
            Check(Directory.GetFiles(warm, "*.tmp").Length == 0, "Repeated replacement leaves no temporary files");
            Check(Read(cold) == null, "First launch cannot manufacture Home results without a cache");
            string invalidPath = Path.Combine(cold, "home-discovery.json");
            valid["latest"] = new[] { new { label = "Untrusted", url = "https://example.invalid/search?s=outside" } };
            File.WriteAllText(invalidPath, Json.Serialize(valid));
            Check(Read(cold) == null, "An off-site cached search is rejected");
            File.WriteAllText(invalidPath, new string('x', 129 * 1024));
            Check(Read(cold) == null, "Oversized cache is ignored");
            File.Delete(invalidPath);
            valid = Seed();
            valid["rankings"] = new[] { new { label = "Untrusted", url = "https://www.gequhai.com/private" } };
            File.WriteAllText(invalidPath, Json.Serialize(valid));
            object validated = Read(cold);
            var charts = (System.Collections.IEnumerable)validated.GetType().GetProperty("Rankings", Instance).GetValue(validated);
            Check(!charts.GetEnumerator().MoveNext(), "Cached chart URLs are checked against published routes");
            File.Delete(invalidPath);
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Run(warm, true, false);
            if (fault == null) Run(cold, false, false);
            if (fault == null) Run(warm, true, true);
        }
        catch (Exception ex) { fault = ex.ToString(); }
        File.WriteAllText(Path.Combine(evidence, "HomeCacheAcceptance.json"),
            Json.Serialize(new { passed = fault == null, checks, cachedRowsObservedAfterShownMs, fault,
                applicationSha256 = args[1],
                isolation = "Bundled website unavailable by fixture; no network request is sent. Timer observes row state after Shown, not physical screen paint." }));
        return fault == null ? 0 : 1;
    }

    private static void Run(string directory, bool hasCache, bool cancelInitially)
    {
        File.WriteAllText(Path.Combine(directory, "settings.json"), "{\"Language\":\"zh-CN\",\"MinimizeOnClose\":false}");
        using (form = new MainForm(directory, Path.Combine(directory, "Downloads")))
        {
            form.ShowInTaskbar = false;
            var service = Field<object>("service");
            service.GetType().GetField("background", Instance).SetValue(service, false);
            form.Shown += async delegate
            {
                try
                {
                    if (cancelInitially)
                    {
                        var navigation = Stopwatch.StartNew();
                        while (Field<bool>("libraryOperation") && navigation.ElapsedMilliseconds < 2000)
                            await Task.Delay(10);
                        Check(!Field<bool>("libraryOperation"), "Initial library cleanup is finished before exercising page changes");
                        typeof(MainForm).GetMethod("CancelHomeRequest", Instance).Invoke(form, null);
                        typeof(MainForm).GetField("homeSnapshot", Instance).SetValue(form, null);
                        typeof(MainForm).GetField("homeReadCache", Instance).SetValue(form, false);
                        var pending = (Task)typeof(MainForm).GetMethod("RefreshWorkspaceHomeAsync", Instance).Invoke(form, null);
                        object previouslyDisplayed = Field<object>("homeSnapshot");
                        typeof(MainForm).GetMethod("ShowLibraryPage", Instance).Invoke(form, new object[] { "Search" });
                        await pending;
                        Check(Field<string>("libraryPage") == "Search" && !form.Controls.Find("HomeWorkspace", true)[0].Visible &&
                            ReferenceEquals(previouslyDisplayed, Field<object>("homeSnapshot")),
                            "A cancelled Home load does not display its cached data on another page");
                        typeof(MainForm).GetMethod("ShowWorkspaceHome", Instance).Invoke(form, null);
                    }
                    var clock = Stopwatch.StartNew();
                    var status = form.Controls.Find("HomeStatus", true)[0];
                    while (clock.ElapsedMilliseconds < 3500 &&
                        (Field<object>("homeRequest") != null || hasCache && Field<object>("homeSnapshot") == null))
                    {
                        if (hasCache && !cancelInitially && cachedRowsObservedAfterShownMs == 0 && Field<object>("homeSnapshot") != null)
                            cachedRowsObservedAfterShownMs = clock.Elapsed.TotalMilliseconds;
                        await Task.Delay(5);
                    }
                    if (hasCache && !cancelInitially && cachedRowsObservedAfterShownMs == 0 && Field<object>("homeSnapshot") != null)
                        cachedRowsObservedAfterShownMs = clock.Elapsed.TotalMilliseconds;
                    if (hasCache)
                    {
                        Check(form.Controls.Find("HomeLatestSearchesEntry0", true)[0].Text == "缓存歌曲",
                            "Warm Home renders cached public entries even when fresh access fails");
                        Check(status.Text == "刷新暂不可用，保留上次结果。" && !(bool)Field<object>("homeLiveLoaded"),
                            "Warm Home still attempts refresh and makes cached status explicit");
                    }
                    else
                        Check(status.Text == "歌曲海首页暂时无法加载。" && Field<object>("homeSnapshot") == null,
                            "Cold Home reports fresh failure instead of falsely showing success");
                }
                catch (Exception ex) { fault = ex.ToString(); }
                finally { typeof(MainForm).GetMethod("RequestExit", Instance).Invoke(form, null); }
            };
            Application.Run(form);
        }
    }

    private static T Field<T>(string name)
    { return (T)typeof(MainForm).GetField(name, Instance).GetValue(form); }
    private static object Read(string path)
    { return store.GetMethod("Read", Static).Invoke(null, new object[] { path }); }
    private static void Write(string path, object data)
    { store.GetMethod("Write", Static).Invoke(null, new object[] { path, data }); }
    private static Dictionary<string, object> Seed()
    {
        var raw = new
        {
            schema = 1, url = "https://www.gequhai.com/",
            latest = new[] { new { label = "缓存歌曲", url = "/search?s=Test" } },
            popular = new object[0], artists = new object[0], rankings = new object[0], more = new object[0]
        };
        return (Dictionary<string, object>)Json.DeserializeObject(Json.Serialize(raw));
    }

    private static void Check(bool passed, string description)
    {
        if (!passed) throw new InvalidOperationException(description);
        checks.Add(description);
    }
}
