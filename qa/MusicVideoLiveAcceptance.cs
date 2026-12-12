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

internal static class MusicVideoLiveAcceptance
{
    private static string videoId;
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 24 * 1024 * 1024 };
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr hwnd, uint message, IntPtr flags, IntPtr point);
    private static readonly string StateScript = @"(function(){
        var player=window.yrtMv || {};
        var frame=document.querySelector('iframe');
        var rect=frame && frame.getBoundingClientRect();
        var controls=document.querySelectorAll('button, input, select, video, #video-transport');
        return { url:location.href, frame:frame ? frame.src : '', ready:!!player.ready,
            pageState:document.readyState, state:typeof player.state==='number' ? player.state : -1,
            progress:typeof player.position==='function' ? player.position() : 0,
            duration:typeof player.duration==='function' ? player.duration() : 0,
            speed:typeof player.speed==='function' ? player.speed() : 1,
            volume:typeof player.volume==='function' ? player.volume() : 100,
            muted:typeof player.muted==='function' && player.muted(),
            viewportWidth:document.documentElement.clientWidth, viewportHeight:document.documentElement.clientHeight,
            playerWidth:rect ? rect.width : 0, playerHeight:rect ? rect.height : 0,
            appControlCount:controls.length,
            errorNoticeVisible:!!document.getElementById('video-message:not([hidden])'),
            fullscreen:!!document.fullscreenElement,
            x:rect && rect.width ? rect.left+rect.width/2 : 0,
            y:rect && rect.height ? rect.top+rect.height/2 : 0,
            devicePixelRatio:devicePixelRatio,
            error:player.error || '' };
        })()";

    [STAThread]
    private static int Main(string[] args)
    {
        string evidence = Path.GetFullPath(args[0]);
        videoId = args[2];
        string language = args.Length > 3 ? args[3] : "en";
        string title = args.Length > 4 ? args[4] : "YouTube embedded player example";
        bool fromFavorite = args.Length > 5;
        string pageUrl = "https://yrtmusic.app/player/" + videoId;
        string data = Path.Combine(evidence, "Data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.json"), Json.Serialize(new
        {
            Language = language, MinimizeOnClose = false, Volume = 0, CacheDirectory = Path.Combine(evidence, "Cache"),
            Desktop = new { UseBuiltInYouTubePlayer = true, WarmHome = false }
        }));
        var track = new MusicItem { ProviderId = "youtube", SourceId = videoId,
            SourcePage = fromFavorite ? args[6] : "https://www.youtube.com/watch?v=" + videoId, Title = title,
            Artist = fromFavorite ? args[5] : "",
            DurationSeconds = fromFavorite ? Double.Parse(args[7], CultureInfo.InvariantCulture) : 0 };
        if (fromFavorite)
        {
            using (var library = new LibraryStore(data)) library.ToggleFavorite(track);
        }
        Dictionary<string, object> state = null;
        bool opened = false, played = false, closed = false, blockedNavigation = false, blockedPopup = false;
        var checks = new Dictionary<string, bool>();
        var interactions = new Dictionary<string, object>();
        int windowDpi = 0;
        string playbackStartedBy = null;
        string failure = null;
        string nativeStatus = null;
        bool nativeStatusVisible = false;
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        using (var form = new MainForm(data, Path.Combine(evidence, "Downloads")))
        using (var poll = new Timer { Interval = 100 })
        {
            form.ShowInTaskbar = false;
            FieldInfo browserLauncher = typeof(MainForm).GetField("youTubeVideoBrowserLauncher", Instance);
            if (browserLauncher != null)
            {
                browserLauncher.SetValue(form, (Action<ProcessStartInfo>)(request =>
                {
                    failure = "Built-in playback acceptance unexpectedly tried to launch the Windows browser.";
                }));
            }
            Stopwatch waited = new Stopwatch();
            Form dialog = null;
            bool checking = false, clicked = false;
            poll.Tick += async delegate
            {
                if (checking) return;
                checking = true;
                try
                {
                    dialog = Application.OpenForms.Cast<Form>().FirstOrDefault(candidate => candidate.Name == "YouTubeVideoDialog");
                    opened |= dialog != null && dialog.Visible && dialog.Owner == null;
                    if (dialog != null)
                    {
                        Control status = dialog.Controls.Find("YouTubeVideoStatus", true).FirstOrDefault();
                        nativeStatus = status == null ? null : status.Text;
                        nativeStatusVisible = status != null && status.Visible;
                    }
                    object controller = dialog == null ? null : dialog.GetType().GetField("controller", Instance).GetValue(dialog);
                    if (controller != null)
                    {
                        object core = controller.GetType().GetProperty("CoreWebView2").GetValue(controller, null);
                        PropertyInfo muted = core.GetType().GetProperty("IsMuted");
                        if (muted != null && muted.CanWrite) muted.SetValue(core, true, null);
                        state = await ReadState(core);
                        string location = Value(state, "url");
                        string providerError = Value(state, "error");
                        if (location == pageUrl && !String.IsNullOrWhiteSpace(providerError))
                            failure = "YouTube player error " + providerError;
                        if (Number(state, "progress") >= 3.0 && Number(state, "state") == 1 &&
                            Value(state, "frame").StartsWith("https://www.youtube.com/embed/" + videoId, StringComparison.Ordinal))
                        {
                            played = true;
                            interactions["playingAtSeconds"] = Number(state, "progress");
                            windowDpi = dialog.DeviceDpi;
                            playbackStartedBy = "pointer click inside the official YouTube iframe";
                            Capture(dialog, Path.Combine(evidence, "MV-in-window.png"));
                            await CaptureWebView(core, Path.Combine(evidence, "MV-playing.png"));
                            await VerifyWindowAndTransport(dialog, form, core, evidence, checks, interactions);
                            blockedPopup = await CheckBlockedPopup(core);
                            core.GetType().GetMethod("Navigate").Invoke(core, new object[] { "https://example.invalid/mv-test" });
                            await Task.Delay(250);
                            blockedNavigation = Convert.ToString(core.GetType().GetProperty("Source").GetValue(core, null)) == pageUrl;
                        }
                        if (!clicked && failure == null && !nativeStatusVisible && Value(state, "ready") == "True" &&
                            Number(state, "x") > 0 && Number(state, "y") > 0)
                        {
                            clicked = true;
                            interactions["readyAtSeconds"] = Number(state, "progress");
                            Capture(dialog, Path.Combine(evidence, "MV-before-play.png"));
                            await CaptureWebView(core, Path.Combine(evidence, "MV-player-ready.png"));
                            await PressPlayerPoint(core, Number(state, "x"), Number(state, "y"));
                        }
                    }
                    if (waited.ElapsedMilliseconds > 35000 && !played && failure == null)
                        failure = "The official player did not advance within the test window.";
                }
                catch (Exception error)
                {
                    if (played || waited.ElapsedMilliseconds > 35000) failure = error.ToString();
                }
                finally
                {
                    checking = false;
                    if (played || failure != null)
                    {
                        poll.Stop();
                        if (dialog != null && !dialog.IsDisposed) dialog.Close();
                        closed = !Application.OpenForms.Cast<Form>().Any(window => window.Name == "YouTubeVideoDialog") &&
                            form.Visible && form.Enabled && !form.IsDisposed;
                        form.BeginInvoke((MethodInvoker)delegate { Call(form, "RequestExit"); });
                    }
                }
            };
            if (!fromFavorite) form.Load += delegate { Call(form, "ShowLibraryPage", "Search"); };
            form.Shown += async delegate
            {
                try
                {
                    typeof(MainForm).GetField("audioCacheSettingsOpen", Instance).SetValue(form, true);
                    if (fromFavorite)
                    {
                        var libraryOperation = typeof(MainForm).GetField("libraryOperation", Instance);
                        var startup = Stopwatch.StartNew();
                        while ((bool)libraryOperation.GetValue(form) && startup.ElapsedMilliseconds < 3000) await Task.Delay(20);
                        Check(checks, "Startup library cleanup completes before input", !(bool)libraryOperation.GetValue(form));
                        var page = typeof(MainForm).GetField("libraryPage", Instance);
                        var favorites = (Button)form.Controls.Find("SidebarFavorites", true).Single();
                        favorites.PerformClick();
                        var deadline = Stopwatch.StartNew();
                        while ((string)page.GetValue(form) != "Favorites" && deadline.ElapsedMilliseconds < 3000) await Task.Delay(20);
                        Check(checks, "Sidebar opens Favorites", (string)page.GetValue(form) == "Favorites");
                    }
                    else
                    {
                        ((ComboBox)form.Controls.Find("SearchSource", true).Single()).SelectedIndex = 1;
                        Call(form, "ClearSearchRows");
                        Call(form, "AppendSearchRows", (object)new[] { track });
                    }
                    var grid = (DataGridView)form.Controls.Find("SearchResults", true).Single();
                    if (fromFavorite)
                        Check(checks, "Favorites shows the saved recording", grid.Rows.Count == 1 &&
                            Convert.ToString(grid.Rows[0].Cells["Title"].Value) == title);
                    grid.CurrentCell = grid.Rows[0].Cells["Title"];
                    grid.Focus();
                    Capture(form, Path.Combine(evidence, fromFavorite ? "MV-in-favorites.png" : "MV-in-results.png"));
                    waited.Start();
                    poll.Start();
                    if (fromFavorite) ClickFavoriteVideo(form, grid);
                    else grid.GetType().GetMethod("OnKeyDown", Instance).Invoke(grid, new object[] { new KeyEventArgs(Keys.Control | Keys.Enter) });
                }
                catch (Exception error)
                {
                    failure = error.ToString();
                    poll.Stop();
                    form.BeginInvoke((MethodInvoker)delegate { Call(form, "RequestExit"); });
                }
            };
            Application.Run(form);
        }
        File.WriteAllText(Path.Combine(evidence, "MusicVideoLiveAcceptance.json"), Json.Serialize(new
        {
            applicationSha256 = args[1], videoId = videoId, title = title, language = language,
            entryPoint = fromFavorite ? "saved Favorites row, inline MV icon click" : "Search row, Ctrl+Enter", openedInsideApp = opened,
            playbackAdvanced = played, videoWindowClosedWithMainStillUsable = closed,
            externalNavigationBlocked = blockedNavigation, browserPopupBlocked = blockedPopup, checks = checks, windowDpi = windowDpi,
            playbackStartedBy = playbackStartedBy, interactions = interactions,
            providerState = state, nativeStatus = nativeStatus, nativeStatusVisible = nativeStatusVisible, error = failure,
            checkedAtUtc = DateTime.UtcNow.ToString("o")
        }));
        return opened && played && closed && blockedNavigation && blockedPopup && failure == null ? 0 : 1;
    }

    private static void ClickFavoriteVideo(MainForm form, DataGridView grid)
    {
        Rectangle cell = grid.GetCellDisplayRectangle(grid.Columns["Title"].Index, 0, false);
        MethodInfo hitTest = typeof(MainForm).GetMethod("IsTrackVideoPosition", Instance);
        for (int y = 4; y < cell.Height; y += 5)
        {
            for (int x = 4; x < cell.Width; x += 5)
            {
                if (!(bool)hitTest.Invoke(form, new object[] { 0, new Point(x, y) })) continue;
                IntPtr coordinates = (IntPtr)((cell.Top + y) << 16 | (cell.Left + x));
                SendMessage(grid.Handle, 0x0201, (IntPtr)1, coordinates); // WM_LBUTTONDOWN
                SendMessage(grid.Handle, 0x0202, IntPtr.Zero, coordinates); // WM_LBUTTONUP
                return;
            }
        }
        throw new InvalidOperationException("No clickable MV icon on the saved Favorites row.");
    }

    private const string ProgressControl = ".ytPlayerProgressBarDragContainer, .ytp-progress-bar, .ytp-progress-bar-container, [role=slider][class*=progress], [role=slider][aria-label*=seek]";
    private const string SettingsControl = ".player-settings-icon, .ytp-settings-button, button[aria-label*=Settings], button[aria-label*=设置], button[aria-label*=設定]";
    private const string FullScreenControl = ".fullscreen-icon, .ytp-fullscreen-button, button[aria-label*=Full], button[aria-label*=全屏], button[aria-label*=全螢幕]";

    private static async Task VerifyWindowAndTransport(Form dialog, Form form, object core, string evidence,
        Dictionary<string, bool> checks, Dictionary<string, object> interactions)
    {
        var before = await ReadState(core);
        Check(checks, "Official player fills the host and no duplicate app controls are present",
            Number(before, "appControlCount") == 0 && Value(before, "errorNoticeVisible") == "False" &&
            Math.Abs(Number(before, "playerWidth") - Number(before, "viewportWidth")) < 2 &&
            Math.Abs(Number(before, "playerHeight") - Number(before, "viewportHeight")) < 2);
        await Task.Delay(1100);
        var later = await ReadState(core);
        Check(checks, "The official provider clock advances", Number(later, "progress") > Number(before, "progress") + .35);
        await CaptureWebView(core, Path.Combine(evidence, "MV-playing-later.png"));
        var settings = (Button)form.Controls.Find("SidebarSettings", true).Single();
        settings.PerformClick();
        await Task.Delay(220);
        Check(checks, "The main window remains usable while the MV plays",
            form.Controls.Find("SettingsPage", true).Single().Visible && Number(await ReadState(core), "progress") > Number(before, "progress"));
        Capture(form, Path.Combine(evidence, "MV-main-while-playing.png"));
        form.Controls.Find("SidebarSearch", true).OfType<Button>().Single().PerformClick();
        dialog.Activate();

        string session = await AttachPlayerFrame(core);
        await PressPlayerPoint(core, Number(later, "x"), Number(later, "y"));
        var paused = await WaitForState(core, state => Number(state, "state") == 2);
        Check(checks, "Clicking the provider player pauses playback", Number(paused, "state") == 2);
        await PlayerMouse(core, "mouseMoved", Number(paused, "x"), Number(paused, "viewportHeight") * .92);
        var timeline = await FindPlayerControl(core, session, ProgressControl, null, null);
        double playbackPosition = Number(paused, "progress");
        double duration = Number(paused, "duration");
        double xStart = Number(timeline, "left") + Number(timeline, "width") * playbackPosition / duration;
        double xEnd = Number(timeline, "left") + Number(timeline, "width") * .5;
        double y = Number(timeline, "y");
        await PlayerMouse(core, "mouseMoved", xStart, y);
        await PlayerMouse(core, "mousePressed", xStart, y);
        for (int step = 1; step <= 8; step++) await PlayerMouse(core, "mouseMoved", xStart + (xEnd - xStart) * step / 8, y, true);
        await PlayerMouse(core, "mouseReleased", xEnd, y);
        var sought = await WaitForState(core, state => Math.Abs(Number(state, "progress") - duration * .5) < 4);
        interactions["seek"] = new { beforeSeconds = playbackPosition, targetSeconds = duration * .5,
            providerSeconds = Number(sought, "progress") };
        Check(checks, "Dragging the official progress control seeks the provider",
            Math.Abs(Number(sought, "progress") - duration * .5) < 4);
        await CaptureWebView(core, Path.Combine(evidence, "MV-after-pointer-seek.png"));

        await ClickPlayerControl(core, session, SettingsControl);
        await Task.Delay(900);
        await CaptureWebView(core, Path.Combine(evidence, "MV-native-settings.png"));
        await ClickPlayerControl(core, session, ".ytp-menuitem, yt-list-item-view-model, ytm-menu-item, [class*=ListItemViewModel], [role=menuitem], button", "Playback speed", "播放速度|播放速率|倍速|^速度");
        await ClickPlayerControl(core, session, ".ytp-menuitem, yt-list-item-view-model, ytm-menu-item, [class*=ListItemViewModel], [role=menuitemradio], [role=menuitem], button", null, @"^1[.,]5(?:\s*[x×])?$");
        var paced = await WaitForState(core, state => Math.Abs(Number(state, "speed") - 1.5) < .01);
        interactions["playbackRate"] = new { before = Number(sought, "speed"), selected = 1.5, after = Number(paced, "speed") };
        Check(checks, "YouTube's playback speed menu sets 1.5x", Math.Abs(Number(paced, "speed") - 1.5) < .01);
        await CaptureWebView(core, Path.Combine(evidence, "MV-after-speed-change.png"));

        await PressPlayerPoint(core, Number(later, "x"), Number(later, "y"));
        var resumed = await WaitForState(core, state => Number(state, "state") == 1);
        Check(checks, "Clicking the provider player resumes playback", Number(resumed, "state") == 1);

        dialog.Size = dialog.MinimumSize;
        await Task.Delay(350);
        var compact = await ReadState(core);
        Check(checks, "Minimum window still fills its valid official player viewport",
            Number(compact, "playerWidth") >= 200 && Number(compact, "playerHeight") >= 200 &&
            Math.Abs(Number(compact, "playerHeight") - Number(compact, "viewportHeight")) < 2 && Number(compact, "appControlCount") == 0);
        await CaptureWebView(core, Path.Combine(evidence, "MV-minimum-player.png"));
        dialog.WindowState = FormWindowState.Maximized;
        await Task.Delay(350);
        var maximized = await ReadState(core);
        Check(checks, "Maximizing grows the embedded viewport", dialog.WindowState == FormWindowState.Maximized &&
            Number(maximized, "viewportWidth") > Number(compact, "viewportWidth"));
        await CaptureWebView(core, Path.Combine(evidence, "MV-maximized-player.png"));
        await PlayerMouse(core, "mouseMoved", Number(maximized, "viewportWidth") - 32, Number(maximized, "viewportHeight") - 34);
        await ClickPlayerControl(core, session, FullScreenControl);
        var full = await WaitForState(core, state => Value(state, "fullscreen") == "True" && dialog.FormBorderStyle == FormBorderStyle.None);
        Check(checks, "YouTube fullscreen fills the display", Value(full, "fullscreen") == "True" &&
            dialog.FormBorderStyle == FormBorderStyle.None && dialog.Bounds == Screen.FromControl(dialog).Bounds);
        await PlayerMouse(core, "mouseMoved", Number(full, "viewportWidth") - 32, Number(full, "viewportHeight") - 34);
        await ClickPlayerControl(core, session, FullScreenControl);
        var restored = await WaitForState(core, state => Value(state, "fullscreen") == "False" && dialog.FormBorderStyle == FormBorderStyle.Sizable);
        Check(checks, "YouTube fullscreen exit restores the maximized window",
            Value(restored, "fullscreen") == "False" && dialog.FormBorderStyle == FormBorderStyle.Sizable &&
            dialog.WindowState == FormWindowState.Maximized);
        await DevTools(core, "Target.detachFromTarget", new { sessionId = session });
    }

    private static async Task<string> AttachPlayerFrame(object core)
    {
        var response = await DevTools(core, "Target.getTargets", new { });
        foreach (var frame in ((System.Collections.IEnumerable)response["targetInfos"]).OfType<Dictionary<string, object>>())
        {
            if (!Value(frame, "url").StartsWith("https://www.youtube.com/embed/" + videoId + "?", StringComparison.Ordinal)) continue;
            var result = await DevTools(core, "Target.attachToTarget", new { targetId = Value(frame, "targetId"), flatten = true });
            return Value(result, "sessionId");
        }
        throw new InvalidOperationException("Cannot inspect the official YouTube iframe in the isolated test desktop.");
    }

    private static async Task<Dictionary<string, object>> FindPlayerControl(object core, string session, string selector,
        string exactText, string textPattern)
    {
        string expression = @"(() => {
            const exact=EXACT, pattern=PATTERN;
            for (const element of document.querySelectorAll(SELECTOR)) {
                const box=element.getBoundingClientRect(), style=getComputedStyle(element);
                const text=element.textContent.trim().replace(/\s+/g,' ');
                if(!box.width || !box.height || style.visibility==='hidden' ||
                    (exact || pattern) && text!==exact && !(pattern && new RegExp(pattern,'i').test(text))) continue;
                return { x:box.left+box.width/2,y:box.top+box.height/2,left:box.left,width:box.width };
            }
            return null;
        })()".Replace("EXACT", Json.Serialize(exactText)).Replace("PATTERN", Json.Serialize(textPattern))
            .Replace("SELECTOR", Json.Serialize(selector));
        Stopwatch timer = Stopwatch.StartNew();
        do
        {
            var result = await DevTools(core, "Runtime.evaluate", new { expression, returnByValue = true }, session);
            var value = result["result"] as Dictionary<string, object>;
            object item;
            if (value != null && value.TryGetValue("value", out item) && item is Dictionary<string, object>)
                return (Dictionary<string, object>)item;
            await Task.Delay(120);
        } while (timer.ElapsedMilliseconds < 4500);
        throw new InvalidOperationException("Official player control was not available: " + selector + " " + (exactText ?? textPattern));
    }

    private static async Task ClickPlayerControl(object core, string session, string selector, string text = null, string pattern = null)
    {
        var point = await FindPlayerControl(core, session, selector, text, pattern);
        await PressPlayerPoint(core, Number(point, "x"), Number(point, "y"));
    }

    private static async Task PressPlayerPoint(object core, double x, double y)
    {
        await PlayerMouse(core, "mouseMoved", x, y);
        await PlayerMouse(core, "mousePressed", x, y);
        await PlayerMouse(core, "mouseReleased", x, y);
    }

    private static Task PlayerMouse(object core, string type, double x, double y, bool dragging = false)
    {
        bool pressed = type == "mousePressed";
        bool moving = type == "mouseMoved";
        return DevTools(core, "Input.dispatchMouseEvent", new { type, x, y,
            button = moving && !dragging ? "none" : "left", buttons = pressed || dragging ? 1 : 0, clickCount = moving ? 0 : 1 });
    }

    private static async Task<Dictionary<string, object>> DevTools(object core, string command, object args, string session = null)
    {
        MethodInfo send = core.GetType().GetMethod(session == null ? "CallDevToolsProtocolMethodAsync" : "CallDevToolsProtocolMethodForSessionAsync");
        object[] parameters = session == null ? new object[] { command, Json.Serialize(args) } : new object[] { session, command, Json.Serialize(args) };
        string result = await (Task<string>)send.Invoke(core, parameters);
        return Json.Deserialize<Dictionary<string, object>>(result);
    }

    private static void Check(Dictionary<string, bool> checks, string name, bool passed)
    {
        checks.Add(name, passed);
        if (!passed) throw new InvalidOperationException(name);
    }

    private static Task<string> Execute(object core, string script)
    { return (Task<string>)core.GetType().GetMethod("ExecuteScriptAsync").Invoke(core, new object[] { script }); }

    private static async Task<Dictionary<string, object>> ReadState(object core)
    { return Json.Deserialize<Dictionary<string, object>>(await Execute(core, StateScript)); }

    private static async Task<Dictionary<string, object>> WaitForState(object core, Func<Dictionary<string, object>, bool> accept)
    {
        Stopwatch time = Stopwatch.StartNew();
        var state = await ReadState(core);
        while (!accept(state) && time.ElapsedMilliseconds < 5000)
        {
            await Task.Delay(120);
            state = await ReadState(core);
        }
        return state;
    }

    private static async Task CaptureWebView(object core, string file)
    {
        MethodInfo send = core.GetType().GetMethod("CallDevToolsProtocolMethodAsync");
        var raw = await (Task<string>)send.Invoke(core, new object[] { "Page.captureScreenshot", "{\"format\":\"png\"}" });
        var result = Json.Deserialize<Dictionary<string, object>>(raw);
        string bitmap = Value(result, "data");
        if (bitmap.Length > 0) File.WriteAllBytes(file, Convert.FromBase64String(bitmap));
    }

    private static async Task RunWithGesture(object core, string expression)
    {
        MethodInfo send = core.GetType().GetMethod("CallDevToolsProtocolMethodAsync");
        await (Task<string>)send.Invoke(core, new object[] { "Runtime.evaluate", Json.Serialize(new { expression, userGesture = true }) });
    }

    private static async Task<bool> CheckBlockedPopup(object core)
    {
        EventInfo popup = core.GetType().GetEvent("NewWindowRequested");
        var observer = new PopupObserver();
        Delegate handler = Delegate.CreateDelegate(popup.EventHandlerType, observer, typeof(PopupObserver).GetMethod("Observe"));
        popup.AddEventHandler(core, handler);
        try
        {
            await RunWithGesture(core, "window.open('about:blank','_blank');");
            Task finished = await Task.WhenAny(observer.Handled.Task, Task.Delay(1500));
            return finished == observer.Handled.Task && observer.Handled.Task.Result;
        }
        finally { popup.RemoveEventHandler(core, handler); }
    }

    private sealed class PopupObserver
    {
        internal readonly TaskCompletionSource<bool> Handled = new TaskCompletionSource<bool>();
        public void Observe(object sender, EventArgs args)
        { Handled.TrySetResult((bool)args.GetType().GetProperty("Handled").GetValue(args, null)); }
    }

    private static object Call(MainForm form, string method, params object[] args)
    { return typeof(MainForm).GetMethod(method, Instance).Invoke(form, args); }

    private static void Capture(Control control, string path)
    {
        using (var image = new Bitmap(control.Width, control.Height))
        using (Graphics graphics = Graphics.FromImage(image))
        {
            IntPtr dc = graphics.GetHdc();
            bool painted;
            try { painted = PrintWindow(control.Handle, dc, 2) || PrintWindow(control.Handle, dc, 0); }
            finally { graphics.ReleaseHdc(dc); }
            if (painted) image.Save(path, ImageFormat.Png);
        }
    }

    private static string Value(Dictionary<string, object> state, string field)
    { object value; return state != null && state.TryGetValue(field, out value) ? Convert.ToString(value) : ""; }

    private static double Number(Dictionary<string, object> state, string field)
    { double value; return Double.TryParse(Value(state, field), NumberStyles.Float, CultureInfo.InvariantCulture, out value) ? value : 0; }
}
