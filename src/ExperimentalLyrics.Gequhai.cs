// YRT-GPT. Read only the original site's published lyrics control and text.
using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace YrtMusic
{
    public sealed partial class ExperimentalLyricsClient
    {
        internal const string GequhaiSnapshotScript = @"(function(){
function text(n){if(!n)return '';var c=n.cloneNode(true);c.querySelectorAll('br').forEach(function(b){b.replaceWith(document.createTextNode('\n'));});c.querySelectorAll('script,style').forEach(function(s){s.remove();});return(c.textContent||'').slice(0,262145);}
var b=document.getElementById('btn-download-lrc');
return {url:location.href,ready:document.readyState==='complete',songPage:!!document.getElementById('aplayer'),attention:(document.body?document.body.innerText:'').slice(0,4096),button:!!b,href:b?(b.getAttribute('href')||''):'',raw:text(document.getElementById('content-lrc2')),plain:text(document.getElementById('content-lrc'))};
})()";

        private async Task<ExperimentalLyricsDocument> FetchGequhaiAsync(MusicItem item, CancellationToken token)
        {
            string id, canonical;
            if (!SearchCollector.TrySongUrl(item.SourcePage, out id, out canonical)) return null;
            using (CancellationTokenSource deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(45));
                try
                {
                    if (browser == null) await StartGequhaiLyricsBrowserAsync(deadline.Token).ConfigureAwait(false);
                    await browser.NavigateAsync(canonical, deadline.Token).ConfigureAwait(false);
                    Dictionary<string, object> page;
                    string finalCanonical;
                    for (;;)
                    {
                        deadline.Token.ThrowIfCancellationRequested();
                        page = await browser.EvaluateAsync(GequhaiSnapshotScript, deadline.Token).ConfigureAwait(false) as Dictionary<string, object>;
                        if (page != null && Flag(page, "ready"))
                        {
                            string actualUrl = Value(page, "url");
                            string loadedId, loadedCanonical;
                            if (TrySecureLyricsSongPage(actualUrl, out loadedId, out finalCanonical) && loadedId == id) break;
                            if (SearchCollector.TrySongUrl(actualUrl, out loadedId, out loadedCanonical) && loadedId == id)
                                throw new InvalidDataException("The selected original song page did not use HTTPS.");
                        }
                        await Task.Delay(150, deadline.Token).ConfigureAwait(false);
                    }
                    ThrowIfGequhaiAttention(Value(page, "attention"));
                    if (!Flag(page, "songPage")) throw new InvalidDataException("The selected original song page could not be confirmed.");
                    if (!Flag(page, "button")) return null;

                    ExperimentalLyricsDocument published = ReadPublishedGequhaiLyrics(page, id);
                    if (published != null && published.Format == "lrc") return published;

                    // A public link attached to the download control may add timing when the page exposes only plain text.
                    Uri link = PublishedGequhaiLyricsLink(page);
                    if (link != null)
                    {
                        string script = OriginalLinkScript(link.AbsoluteUri);
                        var fetched = await browser.EvaluateAsync(script, deadline.Token).ConfigureAwait(false) as Dictionary<string, object>;
                        return ReadGequhaiLyricsLink(fetched, finalCanonical, published);
                    }
                    return published;
                }
                catch (OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    throw new TimeoutException("The original lyrics page did not respond within the request limit.");
                }
            }
        }

        internal static ExperimentalLyricsDocument ReadGequhaiLyricsLink(Dictionary<string, object> response, string canonical,
            ExperimentalLyricsDocument published)
        {
            if (!Flag(response, "ok"))
            {
                ThrowIfGequhaiAttention(Value(response, "attention"));
                if (published != null) return published;
                throw new IOException("The original public lyrics download could not be read.");
            }
            string body = Value(response, "text");
            ThrowIfGequhaiAttention(body);
            return ExperimentalLyricsParser.FromOriginalText(body, canonical, "Original gequhai public lyrics-download link") ?? published;
        }

        internal static ExperimentalLyricsDocument ReadPublishedGequhaiLyrics(Dictionary<string, object> page, string songId)
        {
            string actualId, canonical;
            if (!TrySecureLyricsSongPage(Value(page, "url"), out actualId, out canonical) || actualId != songId ||
                !Flag(page, "ready") || !Flag(page, "songPage") || !Flag(page, "button")) return null;
            ThrowIfGequhaiAttention(Value(page, "attention"));
            const string evidence = "Original gequhai lyrics-download control and published lyrics text";
            return ExperimentalLyricsParser.FromOriginalText(Value(page, "raw"), canonical, evidence)
                ?? ExperimentalLyricsParser.FromOriginalText(Value(page, "plain"), canonical, evidence);
        }

        internal static Uri PublishedGequhaiLyricsLink(Dictionary<string, object> page)
        {
            Uri origin, link;
            string href = Value(page, "href");
            return !String.IsNullOrWhiteSpace(href) && Uri.TryCreate(Value(page, "url"), UriKind.Absolute, out origin) &&
                Uri.TryCreate(origin, href, out link) && SameGequhaiOrigin(origin, link) ? link : null;
        }

        private async Task StartGequhaiLyricsBrowserAsync(CancellationToken token)
        {
            string profile = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "YrtMusic-Lyrics-" + Guid.NewGuid().ToString("N"));
            var session = new ChromeSession();
            browser = session;
            try { await session.StartAsync(profile, true, token).ConfigureAwait(false); }
            catch
            {
                session.Dispose();
                browser = null;
                throw;
            }
        }

        private static string OriginalLinkScript(string url)
        {
            string encoded = new JavaScriptSerializer().Serialize(url);
            // Ordinary same-origin fetch, with redirects refused and no credentials exported.
            // Read the response incrementally so an unexpected binary download cannot grow unbounded.
            return @"(async function(){var u=" + encoded + @";var stop=new AbortController(),timer=setTimeout(function(){stop.abort();},15000);try{
var target=new URL(u,location.href);if(target.origin!==location.origin||target.protocol!=='https:')return {ok:false};
var r=await fetch(target.href,{credentials:'same-origin',redirect:'error',signal:stop.signal});
if(!r.ok){var wait=(r.headers.get('retry-after')||'').trim();if(wait&&!/^\d+$/.test(wait)){var date=Date.parse(wait);wait=isFinite(date)?String(Math.max(0,Math.ceil((date-Date.now())/1000))):'';}return {ok:false,attention:r.status===429?'429 Too Many'+(/^\d{1,8}$/.test(wait)?' '+wait+' 秒后再试':''):r.status===401||r.status===403?'Access denied':'HTTP '+r.status};}
var mime=(r.headers.get('content-type')||'').toLowerCase();if(mime.indexOf('text/html')>=0||mime.indexOf('audio/')>=0||mime.indexOf('video/')>=0)return {ok:false};
var len=Number(r.headers.get('content-length')||0);if(len>1048576)return {ok:false};
var reader=r.body.getReader(),parts=[],size=0;for(;;){var p=await reader.read();if(p.done)break;size+=p.value.length;if(size>1048576){await reader.cancel();return {ok:false};}parts.push(p.value);}
var bytes=new Uint8Array(size),at=0;parts.forEach(function(p){bytes.set(p,at);at+=p.length;});var charset=(/charset\s*=\s*['"" ]?([a-z0-9_-]+)/i.exec(mime)||[])[1]||'utf-8';if(!/^(utf-8|utf8|gbk|gb18030)$/i.test(charset))return {ok:false};
var text=new TextDecoder(charset,{fatal:true}).decode(bytes);if(text.length>262144)return {ok:false};return {ok:true,text:text};
}catch(e){return {ok:false};}finally{clearTimeout(timer);}})()";
        }
        private static bool TrySecureLyricsSongPage(string value, out string id, out string canonical)
        {
            id = null;
            canonical = null;
            Uri actual;
            return Uri.TryCreate(value, UriKind.Absolute, out actual) &&
                actual.Scheme == Uri.UriSchemeHttps &&
                SearchCollector.TrySongUrl(value, out id, out canonical);
        }

        private static bool SameGequhaiOrigin(Uri page, Uri target)
        {
            return target.Scheme == Uri.UriSchemeHttps && target.IsDefaultPort && String.IsNullOrEmpty(target.UserInfo) && String.IsNullOrEmpty(target.Fragment) &&
                String.Equals(page.IdnHost, target.IdnHost, StringComparison.OrdinalIgnoreCase) && target.AbsolutePath != page.AbsolutePath;
        }
        private static void ThrowIfGequhaiAttention(string text)
        {
            GequhaiAttentionKind kind; string marker; int? seconds;
            if (GequhaiAttentionParser.TryRead(text, out kind, out marker, out seconds))
                throw new GequhaiSiteAttentionException("The original lyrics source requires attention: " + marker, kind, seconds);
        }
        private static bool Flag(Dictionary<string, object> values, string name)
        { object value; return values != null && values.TryGetValue(name, out value) && value is bool && (bool)value; }
        private static string Value(Dictionary<string, object> values, string name)
        { object value; return values != null && values.TryGetValue(name, out value) && value is string ? (string)value : ""; }
    }
}
