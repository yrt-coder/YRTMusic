// YRT-GPT. Observe one real play-cover click in the isolated bundled browser.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using YrtMusic;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class GequhaiCircleProbe
{
    private const BindingFlags HiddenInstance = BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly MethodInfo BrowserCommand = typeof(ChromeSession).GetMethod("CommandAsync", HiddenInstance);
    private static readonly FieldInfo BrowserPage = typeof(ChromeSession).GetField("pageSession", HiddenInstance);
    private static readonly MethodInfo DetectAttention = typeof(MusicService).Assembly
        .GetType("YrtMusic.GequhaiAttentionParser").GetMethod("TryRead", BindingFlags.Static | BindingFlags.NonPublic);

    // Sanitize observed URLs in the browser: retain origins and known audio extensions only.
    // Do not request any URL other than through the website's normal play control.
    private const string Snapshot = @"(()=>{
const cover=document.querySelector('.aplayer .aplayer-pic');
const rect=cover?cover.getBoundingClientRect():null;
const x=rect?rect.left+rect.width/2:0,y=rect?rect.top+rect.height/2:0;
const hit=rect?document.elementFromPoint(x,y):null;
const probe=window.__yrtCircleProbe;
const origin=(s)=>{try{const u=new URL(s,location.href);return /^https?:$/.test(u.protocol)?u.origin:u.protocol}catch(_){return ''}};
const ext=(s)=>{try{const u=new URL(s,location.href);const m=u.pathname.match(/\.(mp3|m4a|aac|ogg|wav|flac|opus|m3u8)$/i);return m?m[1].toLowerCase():''}catch(_){return ''}};
const media=cover?[...cover.closest('.aplayer').querySelectorAll('audio')]:[];
const take=(p)=>{if(p&&p.container instanceof Element&&p.container.contains(cover)&&p.audio instanceof HTMLAudioElement&&!media.includes(p.audio))media.push(p.audio)};
if(typeof ap!=='undefined')take(ap);
if(typeof APlayer==='function')for(const key of Object.getOwnPropertyNames(window)){
 const own=Object.getOwnPropertyDescriptor(window,key);
 if(own&&own.value instanceof APlayer)take(own.value);
}
const state=media.slice(0,6).map(a=>({origin:a.currentSrc?origin(a.currentSrc):'',extension:a.currentSrc?ext(a.currentSrc):'',
time:Number.isFinite(a.currentTime)?a.currentTime:0,duration:Number.isFinite(a.duration)?a.duration:null,
paused:a.paused,ready:a.readyState,error:a.error?a.error.code:0}));
const requests=probe?performance.getEntriesByType('resource')
 .filter(e=>e.startTime>=probe.at&&['audio','video','fetch','xmlhttprequest'].includes(e.initiatorType)).slice(-16)
 .map(e=>({origin:origin(e.name),extension:ext(e.name),kind:e.initiatorType,status:Number(e.responseStatus)||0,
 startsAfterClickMs:Math.round(e.startTime-probe.at)})):[];
return {scheme:location.protocol,host:location.hostname,path:location.pathname,ready:document.readyState,
 cover:!!cover,clickable:!!(hit&&cover.contains(hit)&&rect.width>0&&rect.height>0),x,y,
 attention:(document.body?document.body.innerText:'').slice(0,9000),
 trustedCoverClicks:probe?probe.trustedCover:0,downloadClicks:probe?probe.download:0,state,requests};
})()";
    private const string Observe = @"(()=>{
const probe={at:performance.now(),trustedCover:0,download:0};
window.__yrtCircleProbe=probe;
document.addEventListener('click',e=>{
 const target=e.target;
 if(!target||!target.closest)return;
 if(target.closest('#btn-download-mp3,.dl-btn-lq,#dl-toggle'))probe.download++;
 if(e.isTrusted&&target.closest('.aplayer .aplayer-pic'))probe.trustedCover++;
},{capture:true,passive:true});
return true;
})()";

    private static T Read<T>(Dictionary<string, object> value, string key, T otherwise = default(T))
    {
        object entry;
        return value != null && value.TryGetValue(key, out entry) && entry is T ? (T)entry : otherwise;
    }

    private static double Number(Dictionary<string, object> value, string key)
    {
        object entry;
        return value.TryGetValue(key, out entry) && entry != null ? Convert.ToDouble(entry, CultureInfo.InvariantCulture) : 0;
    }

    private static Dictionary<string, object> Clean(Dictionary<string, object> value)
    {
        // Page text is used only in memory to classify a public access limitation.
        if (value != null) value.Remove("attention");
        return value;
    }

    private static bool SameTrack(Dictionary<string, object> page, string id)
    {
        string host = Read(page, "host", "");
        return Read(page, "scheme", "") == "https:" && (host == "www.gequhai.com" || host == "gequhai.com") &&
            Read(page, "path", "").TrimEnd('/') == "/play/" + id;
    }

    private static bool IsLimited(Dictionary<string, object> page, Dictionary<string, object> report)
    {
        object[] arguments = { Read(page, "attention", ""), GequhaiAttentionKind.Other, null, null };
        if (!(bool)DetectAttention.Invoke(null, arguments)) return false;
        report["outcome"] = "SiteAttention";
        report["attentionKind"] = arguments[1].ToString();
        report["reportedWaitSeconds"] = arguments[3];
        return true;
    }

    private static double PlayingPosition(Dictionary<string, object> page)
    {
        double result = 0;
        foreach (object value in Read<System.Collections.IEnumerable>(page, "state", new object[0]))
        {
            var media = value as Dictionary<string, object>;
            if (media != null && !Read(media, "paused", true))
                result = Math.Max(result, Number(media, "time"));
        }
        return result;
    }

    private static Task<Dictionary<string, object>> MouseAsync(ChromeSession browser, string type, double x, double y, CancellationToken token)
    {
        var parameters = new Dictionary<string, object> {
            { "type", type }, { "x", x }, { "y", y }, { "button", "left" }, { "clickCount", 1 }
        };
        return (Task<Dictionary<string, object>>)BrowserCommand.Invoke(browser, new object[] {
            "Input.dispatchMouseEvent", parameters, BrowserPage.GetValue(browser), token, 5000
        });
    }

    private static async Task RunAsync(string output, string id, Dictionary<string, object> report)
    {
        var clock = Stopwatch.StartNew();
        using (var browser = new ChromeSession())
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(42)))
        {
            CancellationToken token = deadline.Token;
            await browser.StartAsync(Path.Combine(output, "BrowserProfile"), true, token).ConfigureAwait(false);
            await browser.NavigateAsync("https://www.gequhai.com/play/" + id, token).ConfigureAwait(false);
            var wait = Stopwatch.StartNew();
            Dictionary<string, object> page = null;
            while (wait.ElapsedMilliseconds < 13000)
            {
                page = (Dictionary<string, object>)await browser.EvaluateAsync(Snapshot, token).ConfigureAwait(false);
                if (IsLimited(page, report)) { report["before"] = Clean(page); return; }
                if (SameTrack(page, id) && Read(page, "clickable", false) && Read(page, "ready", "") != "loading") break;
                await Task.Delay(150, token).ConfigureAwait(false);
            }
            report["before"] = Clean(page);
            report["timeToCoverMs"] = clock.ElapsedMilliseconds;
            if (page == null || !SameTrack(page, id) || !Read(page, "clickable", false))
            { report["outcome"] = "CoverNotVerified"; return; }
            if (PlayingPosition(page) >= 0.10)
            { report["outcome"] = "AlreadyPlayingBeforeClick"; return; }

            await browser.EvaluateAsync(Observe, token).ConfigureAwait(false);
            double x = Number(page, "x"), y = Number(page, "y");
            await MouseAsync(browser, "mousePressed", x, y, token).ConfigureAwait(false);
            await MouseAsync(browser, "mouseReleased", x, y, token).ConfigureAwait(false);
            var afterClick = Stopwatch.StartNew();
            while (afterClick.ElapsedMilliseconds < 12500)
            {
                page = (Dictionary<string, object>)await browser.EvaluateAsync(Snapshot, token).ConfigureAwait(false);
                bool limited = IsLimited(page, report);
                report["after"] = Clean(page);
                if (limited) return;
                if (!SameTrack(page, id)) { report["outcome"] = "NavigatedAfterClick"; return; }
                if (PlayingPosition(page) >= 0.35)
                {
                    report["firstObservedProgressMs"] = afterClick.ElapsedMilliseconds;
                    bool trusted = Number(page, "trustedCoverClicks") == 1 && Number(page, "downloadClicks") == 0;
                    report["passed"] = trusted;
                    report["outcome"] = trusted ? "CirclePlaybackProgressed" : "UnexpectedClickPath";
                    return;
                }
                await Task.Delay(130, token).ConfigureAwait(false);
            }
            report["outcome"] = "NoObservedMediaProgress";
        }
    }

    private static string Hash(string file)
    {
        using (Stream stream = File.OpenRead(file))
        using (SHA256 digest = SHA256.Create())
            return BitConverter.ToString(digest.ComputeHash(stream)).Replace("-", "");
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length != 2 || !Regex.IsMatch(args[1], @"\A[1-9][0-9]{0,9}\z")) return 2;
        string output = Path.GetFullPath(args[0]), id = args[1], application = typeof(ChromeSession).Assembly.Location;
        Directory.CreateDirectory(output);
        string before = Hash(application);
        var report = new Dictionary<string, object> {
            { "schemaVersion", 1 }, { "editor", "YRT-GPT" }, { "passed", false },
            { "actualNetwork", true }, { "executionScope", "ActualWindowsHost" },
            { "applicationSha256", before }, { "source", "https://www.gequhai.com/play/" + id },
            { "scope", "One public page and one normal play-cover gesture in an isolated bundled browser; no download control or credentials." }
        };
        try { RunAsync(output, id, report).GetAwaiter().GetResult(); }
        catch (Exception error)
        {
            // Do not publish page/script details or unfiltered source URLs from exceptions.
            report["outcome"] = "BrowserProbeFailed";
            report["errorType"] = error.GetBaseException().GetType().FullName;
        }
        string after = Hash(application);
        report["applicationSha256After"] = after;
        if (before != after) report["passed"] = false;
        File.WriteAllText(Path.Combine(output, "GequhaiCircleProbe.json"), new JavaScriptSerializer().Serialize(report));
        return (bool)report["passed"] ? 0 : 1;
    }
}
