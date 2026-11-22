using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class DownloadedVideoLibraryAcceptance
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    private static readonly Dictionary<string, bool> Checks = new Dictionary<string, bool>();
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);

    [STAThread]
    private static int Main(string[] args)
    {
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        string output = args[0], fixture = args[2], title = args[3];
        double duration = Double.Parse(args[4], CultureInfo.InvariantCulture);
        string data = Path.Combine(output, "Data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.json"), Json.Serialize(new { Language = "zh-CN", ThemeMode = "Light",
            MinimizeOnClose = false, CacheDirectory = Path.Combine(output, "Cache") }));
        string error = null;
        using (var main = new MainForm(data, Path.Combine(output, "Downloads")))
        {
            main.Load += delegate { Call(main, "ShowLibraryPage", "Local"); };
            main.Shown += async delegate
            {
                try { await Verify(main, data, output, fixture, title, duration); }
                catch (Exception failure) { error = failure.ToString(); }
                finally { Call(main, "RequestExit"); }
            };
            Application.Run(main);
        }
        bool passed = error == null && Checks.Count >= 12 && Checks.All(check => check.Value);
        File.WriteAllText(Path.Combine(output, "DownloadedVideoLibraryAcceptance.json"),
            Json.Serialize(new { passed, applicationSha256 = args[1], fixture = new { title, duration, bytes = new FileInfo(fixture).Length },
                checks = Checks, error }));
        return passed ? 0 : 1;
    }

    private static async Task Verify(MainForm main, string data, string output, string fixture, string title, double duration)
    {
        await WaitFor(() => !(bool)Field(main, "libraryOperation"));
        var tabs = Named<Control>(main, "LocalLibraryTabs");
        var tab = Named<Button>(main, "DownloadedVideosTab");
        Check("Downloaded Videos is between Downloaded Songs and Active", tabs.Controls.GetChildIndex(tab) == 2);
        var hiddenSongs = (IList<MusicItem>)Field(main, "libraryItems");
        hiddenSongs.Add(new MusicItem
        {
            Title = "Hidden audio selection", ProviderId = "local", Selected = true,
            FilePath = Path.Combine(output, "hidden-audio.mp3")
        });
        tab.PerformClick();
        var list = Named<DataGridView>(main, "DownloadedVideoList");
        var empty = Named<Label>(main, "DownloadedVideoEmpty");
        Check("Empty local video library shows a localized download hint", empty.Visible && !list.Visible &&
            empty.Text.StartsWith("暂无下载视频", StringComparison.Ordinal) && empty.Text.Contains("YouTube"));
        Check("Video library has no independent song grid or search source", !Named<DataGridView>(main, "SearchResults").Visible &&
            !Named<ComboBox>(main, "SearchSource").Visible);
        var displayed = (IList<MusicItem>)main.GetType().GetProperty("DisplayedItems", Instance).GetValue(main, null);
        Check("Video context does not pass hidden audio to shared selection actions", displayed.Count == 0);
        var service = Field(main, "service");
        var store = service.GetType().GetProperty("VideoDownloads", Instance).GetValue(service, null);
        var saved = new DownloadedVideoRecord
        {
            VideoId = "testvideo01", Title = title, DurationSeconds = duration,
            FileBytes = new FileInfo(fixture).Length, FilePath = fixture, CompletedUtc = DateTime.UtcNow
        };
        Call(store, "Add", saved);
        var reopened = Activator.CreateInstance(store.GetType(), Instance, null, new object[] { data }, null);
        var reopenedRows = (List<DownloadedVideoRecord>)Call(reopened, "Read");
        Check("Completed video persists separately and is readable by a new store", reopenedRows.Count == 1 && reopenedRows[0].FilePath == fixture);
        Call(main, "RefreshDownloadedVideoLibrary");
        string durationText = TimeSpan.FromSeconds(Math.Floor(duration)).ToString(duration >= 3600 ? @"h\:mm\:ss" : @"m\:ss",
            CultureInfo.InvariantCulture);
        string sizeText = Convert.ToString(typeof(MainForm).GetMethod("FormatBytes", BindingFlags.Static | BindingFlags.NonPublic)
            .Invoke(null, new object[] { saved.FileBytes }), CultureInfo.InvariantCulture);
        Check("Video library updates count and actual metadata", list.Visible && list.Rows.Count == 1 &&
            Convert.ToString(list.Rows[0].Cells["VideoTitle"].Value) == saved.Title &&
            Convert.ToString(list.Rows[0].Cells["VideoDuration"].Value) == durationText &&
            Convert.ToString(list.Rows[0].Cells["VideoSize"].Value) == sizeText && tab.Text.Contains("1"));
        Check("The play column uses a localized visible label", list.Columns["PlayDownloadedVideo"].HeaderText == "播放");
        main.Size = main.MinimumSize;
        await Task.Delay(150);
        Check("Only the video grid owns a visible native window", IsWindowVisible(list.Handle) &&
            !IsWindowVisible(Named<DataGridView>(main, "SearchResults").Handle));
        Check("Video actions and metadata fit at the native minimum width", new[] { "VideoTitle", "VideoDuration", "VideoSize", "PlayDownloadedVideo" }
            .All(name => list.GetColumnDisplayRectangle(list.Columns[name].Index, true).Width == list.Columns[name].Width));
        var posters = (IDictionary<string, Image>)Field(main, "downloadedVideoPosters");
        await WaitFor(() => posters.ContainsKey(fixture));
        Check("The saved video row loads its actual preview image", posters[fixture].Width > 64 && posters[fixture].Height > 36);
        await Task.Delay(120);
        Capture(main, Path.Combine(output, "DownloadedVideos-175-Minimum.png"));

        // A click on the saved row runs the same local playback handler as ordinary interaction.
        Call(list, "OnCellContentClick", new DataGridViewCellEventArgs(list.Columns["PlayDownloadedVideo"].Index, 0));
        var dialog = Application.OpenForms.Cast<Form>().Single(form => form.Name == "YouTubeVideoDialog");
        Check("Downloaded video opens in a resizable branded window", dialog.Visible && dialog.Owner == null &&
            dialog.FormBorderStyle == FormBorderStyle.Sizable && dialog.Icon != null && dialog.Text.Contains(saved.Title) &&
            dialog.DeviceDpi == 168);
        await WaitFor(() => Field(dialog, "controller") != null);
        var controller = Field(dialog, "controller");
        var core = controller.GetType().GetProperty("CoreWebView2").GetValue(controller, null);
        core.GetType().GetProperty("IsMuted").SetValue(core, true, null);
        var time = new Stopwatch();
        time.Start();
        Dictionary<string, object> state = null;
        do
        {
            await Task.Delay(100);
            state = await State(core);
            if (Number(state, "ready") >= 2) break;
        } while (time.ElapsedMilliseconds < 13000);
        Check("Offline MP4 decodes with native controls without a remote provider", Number(state, "ready") >= 2 &&
            Math.Abs(Number(state, "duration") - duration) < .3 && Convert.ToString(state["location"]).StartsWith("http://127.0.0.1:") &&
            Convert.ToBoolean(state["controls"]) && Number(state, "error") == 0);
        if (!Checks.Values.Last()) throw new InvalidOperationException("Local player state: " + Json.Serialize(state));
        string url = Convert.ToString(state["src"]);
        Check("Loopback media range accepts seeking", CheckRange(url));
        double seekTarget = duration * .6;
        await Execute(core, "document.querySelector('video').currentTime=" + seekTarget.ToString(CultureInfo.InvariantCulture) + ";");
        await Task.Delay(400);
        double actual = Number(await State(core), "time");
        Check("Native seek reaches the requested point", actual >= seekTarget - .05 && actual <= seekTarget + 1.2);
        // Restart actual playback with an explicit user gesture if the private test surface has no autoplay grant.
        await Gesture(core, "document.querySelector('video').play()");
        await Task.Delay(300);
        Check("The saved video advances", Number(await State(core), "time") > actual);
        Named<Button>(main, "LocalSongsTab").PerformClick();
        Check("The native song tab can be used while the video window is open", Named<DataGridView>(main, "SearchResults").Visible && dialog.Visible);
        Check("Leaving the video tab releases in-memory preview images", posters.Count == 0);
        dialog.Size = dialog.MinimumSize;
        await Task.Delay(120);
        await Execute(core, "var savedVideo=document.querySelector('video'); savedVideo.pause(); savedVideo.currentTime=" +
            seekTarget.ToString(CultureInfo.InvariantCulture) + ";");
        var viewport = Json.Deserialize<Dictionary<string, object>>(
            await Execute(core, "({ x:Math.floor(innerWidth/2), y:innerHeight-18 })"));
        await (Task<string>)Call(core, "CallDevToolsProtocolMethodAsync", "Input.dispatchMouseEvent",
            Json.Serialize(new { type = "mouseMoved", x = viewport["x"], y = viewport["y"] }));
        await Task.Delay(140);
        Capture(dialog, Path.Combine(output, "DownloadedVideoPlayer-175-Minimum.png"));
        dialog.Close();
        Check("Closing the video revokes its local media lease", CheckRevoked(url));
        using (var reopenedFile = new FileStream(fixture, FileMode.Open, FileAccess.Read, FileShare.None))
            Check("Closing the video releases the file handle", reopenedFile.Length == saved.FileBytes);
    }

    private static async Task WaitFor(Func<bool> predicate)
    {
        var time = Stopwatch.StartNew();
        while (!predicate() && time.ElapsedMilliseconds < 14000) await Task.Delay(100);
        if (!predicate()) throw new TimeoutException("The expected native state did not settle.");
    }

    private static Task<string> Execute(object core, string script)
    { return (Task<string>)Call(core, "ExecuteScriptAsync", script); }

    private static Task<string> Gesture(object core, string expression)
    {
        return (Task<string>)Call(core, "CallDevToolsProtocolMethodAsync", "Runtime.evaluate",
            Json.Serialize(new { expression, userGesture = true, awaitPromise = true }));
    }

    private static async Task<Dictionary<string, object>> State(object core)
    {
        string json = await Execute(core, "(function(){var v=document.querySelector('video'); " +
            "return {ready:v?v.readyState:0,duration:v&&Number.isFinite(v.duration)?v.duration:0," +
            "controls:!!(v&&v.controls),time:v?v.currentTime:0,location:location.href,src:v?v.currentSrc:'',error:v&&v.error?v.error.code:0};})()");
        return Json.Deserialize<Dictionary<string, object>>(json) ?? new Dictionary<string, object>();
    }

    private static double Number(Dictionary<string, object> state, string name)
    { object value; return state.TryGetValue(name, out value) ? Convert.ToDouble(value) : 0; }

    private static bool CheckRange(string url)
    {
        var request = (HttpWebRequest)WebRequest.Create(url);
        request.Proxy = null;
        request.Timeout = 2200;
        request.AddRange(100, 199);
        using (var response = (HttpWebResponse)request.GetResponse())
            return response.StatusCode == HttpStatusCode.PartialContent && response.ContentType == "video/mp4" &&
                response.ContentLength == 100 && response.Headers["Content-Range"].StartsWith("bytes 100-199/");
    }

    private static bool CheckRevoked(string url)
    {
        var request = (HttpWebRequest)WebRequest.Create(url);
        request.Proxy = null;
        request.Timeout = 2200;
        try { using (request.GetResponse()) return false; }
        catch (WebException error)
        {
            using (var response = error.Response as HttpWebResponse)
                return response != null && response.StatusCode == HttpStatusCode.NotFound;
        }
    }

    private static void Capture(Control window, string path)
    {
        using (var bitmap = new Bitmap(window.Width, window.Height))
        using (var graphics = Graphics.FromImage(bitmap))
        {
            var dc = graphics.GetHdc();
            try { PrintWindow(window.Handle, dc, 2); }
            finally { graphics.ReleaseHdc(dc); }
            bitmap.Save(path, ImageFormat.Png);
        }
    }

    private static void Check(string label, bool passed) { Checks[label] = passed; }
    private static object Field(object owner, string field) { return owner.GetType().GetField(field, Instance).GetValue(owner); }
    private static object Call(object owner, string method, params object[] args)
    { return owner.GetType().GetMethod(method, Instance).Invoke(owner, args); }
    private static T Named<T>(Control owner, string name) where T : Control { return owner.Controls.Find(name, true).Cast<T>().Single(); }
}
