// YRT-GPT. Read real visible-song artwork from the already open public source site.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace YrtMusic
{
    public sealed partial class MusicService
    {
        private const int ConcurrentGequhaiCoverRequests = 4;
        // Each request returns as soon as its song metadata is ready. All four share the
        // usual browser identity and provider cooldown, with no new browsing windows.
        private readonly SemaphoreSlim gequhaiArtworkTurn =
            new SemaphoreSlim(ConcurrentGequhaiCoverRequests, ConcurrentGequhaiCoverRequests);
        private volatile ChromeSession artworkDeniedBrowser;

        internal async Task<string> ResolveVisibleGequhaiArtworkAsync(MusicItem item, CancellationToken token)
        {
            string id, source;
            Uri target;
            if (item == null || !SearchCollector.TrySongUrl(item.SourcePage, out id, out source) ||
                !TrySiteUri(source, out target) || target.Scheme != Uri.UriSchemeHttps) return null;
            string known = GetTrackArtwork(item);
            if (known != null) return known;

            await gequhaiArtworkTurn.WaitAsync(token).ConfigureAwait(false);
            try
            {
                ChromeSession current = browser;
                Uri activePage;
                if (disposed || current == null || !current.IsRunning || current == artworkDeniedBrowser ||
                    gequhaiRequests.RemainingWait > TimeSpan.Zero || !TrySiteUri(current.PageUrl, out activePage) ||
                    !String.Equals(activePage.GetLeftPart(UriPartial.Authority), target.GetLeftPart(UriPartial.Authority),
                        StringComparison.OrdinalIgnoreCase)) return null;
                known = GetTrackArtwork(item);
                if (known != null) return known;

                string key = "__yrtCover" + Guid.NewGuid().ToString("N");
                Dictionary<string, object> result = null;
                bool interrupted = false;
                try
                {
                    result = AsDict(await current.EvaluateAsync(GequhaiArtworkScript(target, key), token).ConfigureAwait(false));
                }
                catch (OperationCanceledException) { interrupted = true; }
                catch (InvalidOperationException) { return null; }
                if (interrupted)
                {
                    // Navigation can replace the document while this optional same-origin fetch is in flight.
                    if (current.IsRunning)
                        using (var abort = new CancellationTokenSource(TimeSpan.FromMilliseconds(500)))
                            try { await current.EvaluateAsync(SearchHtmlReader.AbortScript(key), abort.Token).ConfigureAwait(false); }
                            catch (Exception) { /* The document already changed or the browser closed. */ }
                    token.ThrowIfCancellationRequested();
                    return null;
                }
                if (disposed || current != browser || result == null || !ObserveGequhaiArtworkResponse(current, result)) return null;

                string address = TrackArtworkSource.Address(item, Text(result, "artwork"));
                if (address == null) return null;
                token.ThrowIfCancellationRequested();
                RememberTrackArtwork(item, address);
                return address;
            }
            finally { gequhaiArtworkTurn.Release(); }
        }

        private bool ObserveGequhaiArtworkResponse(ChromeSession current, Dictionary<string, object> result)
        {
            string status = Text(result, "status");
            string attention = Text(result, "attention");
            GequhaiAttentionKind kind;
            string marker;
            int? waitSeconds;
            bool sourceAttention = GequhaiAttentionParser.TryRead(attention, out kind, out marker, out waitSeconds);
            if (status == "429" || kind == GequhaiAttentionKind.RateLimited)
            {
                int headerDelay;
                DateTimeOffset retryAt;
                string retry = Text(result, "retryAfter");
                if (Int32.TryParse(retry, NumberStyles.None, CultureInfo.InvariantCulture, out headerDelay))
                    waitSeconds = Math.Max(waitSeconds ?? 0, headerDelay);
                else if (DateTimeOffset.TryParse(retry, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out retryAt))
                    waitSeconds = Math.Max(waitSeconds ?? 0, (int)Math.Ceiling(Math.Max(0, (retryAt - DateTimeOffset.UtcNow).TotalSeconds)));
                if (waitSeconds.HasValue)
                    gequhaiRequests.Observe(new GequhaiSiteAttentionException(marker, GequhaiAttentionKind.RateLimited, waitSeconds));
                else artworkDeniedBrowser = current;
                return false;
            }
            if (status == "401" || status == "403" || sourceAttention) artworkDeniedBrowser = current;
            return status == "200" && !sourceAttention;
        }

        private static string GequhaiArtworkScript(Uri target, string key)
        {
            var json = new JavaScriptSerializer();
            return @"(async()=>{
const u=new URL(" + json.Serialize(target.AbsoluteUri) + @"),key=" + json.Serialize(key) + @";
if(location.origin!==u.origin)return null;
const abort=new AbortController();globalThis[key]=abort;
const timer=setTimeout(()=>abort.abort(),3500);
try{
 const res=await fetch(u.href,{credentials:'same-origin',redirect:'manual',signal:abort.signal});
 const result={status:res.status,retryAfter:res.headers.get('Retry-After')};
 if(!res.ok || res.url!==u.href || !res.body || !/^text\/html\b/i.test(res.headers.get('Content-Type')||''))return result;
 const reader=res.body.getReader(),decoder=new TextDecoder();
 let html='',bytes=0;
 for(;;){
   const part=await reader.read();if(part.done)break;
   bytes+=part.value.length;if(bytes>262144){await reader.cancel();return result;}
   html+=decoder.decode(part.value,{stream:true});
 }
 const doc=new DOMParser().parseFromString(html+decoder.decode(),'text/html');
 const cover=doc.querySelector('img[alt=""cover""],img.song-cover,img.album-cover');
 const meta=doc.querySelector('meta[property=""og:image""]');
 const url=(meta&&meta.getAttribute('content'))||(cover&&(cover.getAttribute('data-src')||cover.getAttribute('src')));
 result.attention=(doc.title+' '+(doc.body?doc.body.textContent:'')).slice(0,4096);
 if(!url)return result;
 try{result.artwork=new URL(url,u.href).href;}catch(e){}
 return result;
}catch(e){return null;}
finally{clearTimeout(timer);delete globalThis[key];}
})()";
        }
    }
}
