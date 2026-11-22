// YRT-GPT. Exercise native Chromium pointer events on an owned, loopback-only page.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using YrtMusic;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class GequhaiNativeClickAcceptance
{
    private const BindingFlags Instance = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
    private static readonly MethodInfo Click = typeof(ChromeSession).GetMethod("ClickPagePointAsync", Instance);
    private static readonly MethodInfo Move = typeof(ChromeSession).GetMethod("MovePagePointerAsync", Instance);
    private static readonly FieldInfo BrowserProcess = typeof(ChromeSession).GetField("browserProcess", Instance);
    private static readonly List<object> Checks = new List<object>();

    private delegate bool WindowVisitor(IntPtr handle, IntPtr ignored);
    [DllImport("user32.dll")]
    private static extern bool EnumWindows(WindowVisitor visitor, IntPtr ignored);
    [DllImport("user32.dll")]
    private static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")]
    private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);

    private const string Page = @"<!doctype html><meta charset='utf-8'><title>Native click fixture</title>
<style>
body{margin:0;}
#cover,#overlay{position:absolute;left:284px;top:129px;width:156px;height:92px;}
#cover{border:0;border-radius:46px;background:#007459;color:white;}
#overlay{display:none;background:#ccc;}
</style>
<button id='cover' type='button'>Play</button><div id='overlay'></div>
<script>
const cover=document.getElementById('cover'),overlay=document.getElementById('overlay');
let events=[],accepted=0;
for(const type of ['pointermove','pointerdown','pointerup','pointercancel','mousedown','mouseup','click'])
 document.addEventListener(type,e=>events.push({event:e.type,target:e.target.id||e.target.tagName,trusted:e.isTrusted,
  x:e.clientX,y:e.clientY,buttons:e.buttons,pointer:e.pointerType||''}),true);
cover.addEventListener('click',()=>accepted++);
window.clearTrace=()=>{events=[];accepted=0;};
window.point=()=>{
 const b=cover.getBoundingClientRect(),x=b.left+b.width/2,y=b.top+b.height/2;
 return {x,y,hit:document.elementFromPoint(x,y).id,ready:document.readyState,visibility:document.visibilityState,
  width:innerWidth,height:innerHeight,scale:devicePixelRatio};
};
window.trace=()=>({accepted,events});
</script>";

    private static object Value(Dictionary<string, object> values, string name)
    { object value; return values.TryGetValue(name, out value) ? value : null; }

    private static double Number(Dictionary<string, object> values, string name)
    { return Convert.ToDouble(Value(values, name), CultureInfo.InvariantCulture); }

    private static async Task<Dictionary<string, object>> Evaluate(ChromeSession browser, string expression, CancellationToken token)
    {
        return ((Dictionary<string, object>)await browser.EvaluateAsync(expression, token).ConfigureAwait(false));
    }

    private static Task Dispatch(MethodInfo command, ChromeSession browser, Dictionary<string, object> point, CancellationToken token)
    {
        return (Task)command.Invoke(browser, new object[] { Number(point, "x"), Number(point, "y"), token });
    }

    private static bool HasTrustedSequence(Dictionary<string, object> trace, string target)
    {
        var events = ((IEnumerable<object>)trace["events"]).Cast<Dictionary<string, object>>().Where(item =>
            Equals(Value(item, "target"), target) && Equals(Value(item, "trusted"), true)).ToList();
        int down = events.FindIndex(item => Equals(Value(item, "event"), "pointerdown") && Number(item, "buttons") == 1);
        int up = events.FindIndex(item => Equals(Value(item, "event"), "pointerup") && Number(item, "buttons") == 0);
        int click = events.FindIndex(item => Equals(Value(item, "event"), "click") && Number(item, "buttons") == 0);
        return down >= 0 && up > down && click > up &&
            events.Count(item => Equals(Value(item, "event"), "click")) == 1;
    }

    private static bool HasTrustedEvent(Dictionary<string, object> trace, string kind, string target)
    {
        return ((IEnumerable<object>)trace["events"]).Cast<Dictionary<string, object>>().Any(item =>
            Equals(Value(item, "target"), target) && Equals(Value(item, "event"), kind) && Equals(Value(item, "trusted"), true));
    }

    private static void Check(string name, bool passed, object data)
    { Checks.Add(new { name, passed, data }); }

    private static bool HasVisibleTopLevelWindow(int processId)
    {
        bool visible = false;
        EnumWindows(delegate(IntPtr handle, IntPtr ignored)
        {
            uint owner;
            GetWindowThreadProcessId(handle, out owner);
            if (owner != processId || !IsWindowVisible(handle)) return true;
            visible = true;
            return false;
        }, IntPtr.Zero);
        return visible;
    }

    private static async Task Run(string path, bool requiresMove)
    {
        int hostId;
        Process host;
        using (var fixture = new FixtureServer())
        using (var browser = new ChromeSession())
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30)))
        {
            CancellationToken token = deadline.Token;
            await browser.StartAsync(Path.Combine(path, "BrowserProfile"), true, token).ConfigureAwait(false);
            hostId = ((Process)BrowserProcess.GetValue(browser)).Id;
            host = Process.GetProcessById(hostId);
            await browser.NavigateAsync(fixture.Address, token).ConfigureAwait(false);
            Dictionary<string, object> point;
            while (true)
            {
                object state = await browser.EvaluateAsync("typeof window.point==='function'&&document.readyState==='complete'?window.point():null", token).ConfigureAwait(false);
                point = state as Dictionary<string, object>;
                if (point != null) break;
                await Task.Delay(30, token).ConfigureAwait(false);
            }
            Check("Bundled WebView2 loaded the owned circle page", Equals(Value(point, "hit"), "cover"), point);
            Check("The active browser helper has no visible top-level Windows window",
                !host.HasExited && !HasVisibleTopLevelWindow(hostId), new { hostId });

            // A synthetic DOM click must never satisfy the trusted-delivery check.
            await browser.EvaluateAsync("document.getElementById('cover').click()", token).ConfigureAwait(false);
            var trace = await Evaluate(browser, "window.trace()", token).ConfigureAwait(false);
            Check("A synthetic click is distinguishable from trusted pointer delivery",
                Number(trace, "accepted") == 1 && !HasTrustedEvent(trace, "click", "cover"), trace);

            await browser.EvaluateAsync("window.clearTrace()", token).ConfigureAwait(false);
            if (Move != null) await Dispatch(Move, browser, point, token).ConfigureAwait(false);
            trace = await Evaluate(browser, "window.trace()", token).ConfigureAwait(false);
            if (Move != null) Check("The first pointer move reaches the circle without clicking",
                Number(trace, "accepted") == 0 && HasTrustedEvent(trace, "pointermove", "cover"), trace);
            var initiallyRechecked = await Evaluate(browser, "window.point()", token).ConfigureAwait(false);
            if (Equals(Value(initiallyRechecked, "hit"), "cover"))
                await Dispatch(Click, browser, initiallyRechecked, token).ConfigureAwait(false);
            trace = await Evaluate(browser, "window.trace()", token).ConfigureAwait(false);
            Check("Normal circle receives a single trusted press, release and click",
                Number(trace, "accepted") == 1 && HasTrustedSequence(trace, "cover"), trace);

            await browser.EvaluateAsync("window.clearTrace();document.getElementById('overlay').style.display='block'", token).ConfigureAwait(false);
            var obstructed = await Evaluate(browser, "window.point()", token).ConfigureAwait(false);
            if (Move != null) await Dispatch(Move, browser, obstructed, token).ConfigureAwait(false);
            await Dispatch(Click, browser, obstructed, token).ConfigureAwait(false);
            trace = await Evaluate(browser, "window.trace()", token).ConfigureAwait(false);
            Check("An overlay intercepts the same coordinates without delivering a circle click",
                Equals(Value(obstructed, "hit"), "overlay") && Number(trace, "accepted") == 0 &&
                !HasTrustedEvent(trace, "click", "cover") && HasTrustedSequence(trace, "overlay"), trace);

            await browser.EvaluateAsync("window.clearTrace();document.getElementById('overlay').style.display='none';document.getElementById('cover').style.left='540px'", token).ConfigureAwait(false);
            await Dispatch(Click, browser, point, token).ConfigureAwait(false);
            trace = await Evaluate(browser, "window.trace()", token).ConfigureAwait(false);
            Check("Stale coordinates after reflow cannot be mistaken for a click on the circle",
                Number(trace, "accepted") == 0 && !HasTrustedEvent(trace, "click", "cover"), trace);

            await browser.EvaluateAsync("window.clearTrace()", token).ConfigureAwait(false);
            var moved = await Evaluate(browser, "window.point()", token).ConfigureAwait(false);
            if (Move != null)
            {
                await Dispatch(Move, browser, moved, token).ConfigureAwait(false);
                trace = await Evaluate(browser, "window.trace()", token).ConfigureAwait(false);
                Check("Native hover moves over the current circle without activating it",
                    Number(trace, "accepted") == 0 && HasTrustedEvent(trace, "pointermove", "cover") &&
                    !HasTrustedEvent(trace, "click", "cover"), trace);
            }
            else if (requiresMove)
                Check("Candidate supplies the native pointer move operation", false, null);
            await Dispatch(Click, browser, moved, token).ConfigureAwait(false);
            trace = await Evaluate(browser, "window.trace()", token).ConfigureAwait(false);
            Check("Re-reading the current point after reflow delivers one trusted click",
                Equals(Value(moved, "hit"), "cover") && Number(trace, "accepted") == 1 &&
                HasTrustedSequence(trace, "cover"), trace);

            if (Move != null)
            {
                await browser.EvaluateAsync("window.clearTrace();document.getElementById('cover').addEventListener('pointermove',e=>e.target.style.top='320px',{once:true})", token).ConfigureAwait(false);
                await Dispatch(Move, browser, moved, token).ConfigureAwait(false);
                var rechecked = await Evaluate(browser, "window.point()", token).ConfigureAwait(false);
                if (!Equals(Value(rechecked, "y"), Value(moved, "y")) && Equals(Value(rechecked, "hit"), "cover"))
                    await Dispatch(Click, browser, rechecked, token).ConfigureAwait(false);
                trace = await Evaluate(browser, "window.trace()", token).ConfigureAwait(false);
                Check("A pointer-triggered layout shift is detected before the next trusted click",
                    Number(rechecked, "y") > Number(moved, "y") && Number(trace, "accepted") == 1 &&
                    HasTrustedSequence(trace, "cover"), new { oldPoint = moved, rechecked, trace });
            }
            Check("The browser helper remains hidden after trusted pointer gestures",
                !host.HasExited && !HasVisibleTopLevelWindow(hostId), new { hostId });
        }
        using (host)
            Check("Disposing the browser session exits the exact fixture helper process",
                host.WaitForExit(3000), new { hostId });
    }

    private static string Hash(string path)
    {
        using (var stream = File.OpenRead(path))
        using (var digest = SHA256.Create())
            return BitConverter.ToString(digest.ComputeHash(stream)).Replace("-", "");
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length < 1 || args.Length > 2 || (args.Length == 2 && args[1] != "--require-move")) return 2;
        string output = Path.GetFullPath(args[0]);
        string binary = typeof(ChromeSession).Assembly.Location;
        string before = Hash(binary);
        string host = ChromeSession.BrowserExecutablePath;
        string hostBefore = Hash(host);
        string error = null;
        try { Run(output, args.Length == 2).GetAwaiter().GetResult(); }
        catch (Exception failure) { error = failure.GetBaseException().ToString(); }
        string after = Hash(binary);
        string hostAfter = Hash(host);
        var json = new JavaScriptSerializer();
        bool passed = error == null && before == after && hostBefore == hostAfter && Checks.Count > 0 &&
            Checks.All(check => (bool)check.GetType().GetProperty("passed").GetValue(check, null));
        File.WriteAllText(Path.Combine(output, "GequhaiNativeClickAcceptance.json"), json.Serialize(new
        {
            schemaVersion = 1, editor = "YRT-GPT", passed, error, checks = Checks, applicationSha256 = before,
            applicationSha256After = after, browserHostSha256 = hostBefore, browserHostSha256After = hostAfter, applicationVersion = typeof(ChromeSession).Assembly.GetName().Version.ToString(),
            executionScope = "WindowsHostOffscreen", externalNetworkUsed = false, nativeMoveAvailable = Move != null,
            fixtureScope = "Owned HTML served over an ephemeral loopback port. No gequhai, remote audio, or desktop input.",
            checkedAtUtc = DateTimeOffset.UtcNow.ToString("o")
        }));
        Console.WriteLine("Native WebView2 click: " + Checks.Count + " checks, passed: " + passed);
        return passed ? 0 : 1;
    }

    private sealed class FixtureServer : IDisposable
    {
        private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        internal string Address { get; private set; }

        internal FixtureServer()
        {
            listener.Start();
            Address = "http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture) + "/";
            Task.Run((Func<Task>)Accept);
        }

        private async Task Accept()
        {
            try
            {
                while (true)
                {
                    var connection = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    Task ignored = Task.Run(delegate { Serve(connection); });
                }
            }
            catch (ObjectDisposedException) { }
            catch (SocketException) { }
        }

        private static void Serve(TcpClient connection)
        {
            using (connection)
            {
                try
                {
                    connection.ReceiveTimeout = 2000;
                    connection.SendTimeout = 2000;
                    using (var stream = connection.GetStream())
                    using (var reader = new StreamReader(stream, Encoding.ASCII, false, 1024, true))
                    {
                        string first = reader.ReadLine();
                        bool page = first != null && first.StartsWith("GET / HTTP/", StringComparison.Ordinal);
                        string line;
                        do { line = reader.ReadLine(); } while (!String.IsNullOrEmpty(line));
                        byte[] body = page ? Encoding.UTF8.GetBytes(Page) : new byte[0];
                        byte[] header = Encoding.ASCII.GetBytes("HTTP/1.1 " + (page ? "200 OK" : "404 Not Found") +
                            "\r\nConnection: close\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: " +
                            body.Length.ToString(CultureInfo.InvariantCulture) + "\r\n\r\n");
                        stream.Write(header, 0, header.Length);
                        if (body.Length != 0) stream.Write(body, 0, body.Length);
                    }
                }
                catch (IOException) { }
            }
        }

        public void Dispose() { listener.Stop(); }
    }
}

