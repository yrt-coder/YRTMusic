// YRT-GPT. Observe only the public APlayer associated with the selected HTTPS song page.
using System;
using System.Globalization;
using System.Net;

namespace YrtMusic
{
    internal static class GequhaiPlayerScripts
    {
        private const string SelectedPage = @"
const selectedPage=location.protocol==='https:'&&(!location.port||location.port==='443')&&
 (location.hostname==='www.gequhai.com'||location.hostname==='gequhai.com')&&
 location.pathname.replace(/\/$/,'')==='/play/'+songId;
";
        private const string Access = SelectedPage + @"
const circle=selectedPage?document.querySelector('.aplayer .aplayer-pic'):null;
const container=circle?circle.closest('.aplayer'):null;
function selectedPlayer(){
 if(!container)return null;
 const matches=[];
 const take=p=>{
  if(p&&p.container===container&&p.audio instanceof HTMLAudioElement&&!matches.some(other=>other.audio===p.audio))matches.push(p);
 };
 if(typeof ap!=='undefined')take(ap);
 if(typeof APlayer==='function')for(const key of Object.getOwnPropertyNames(window)){
  const entry=Object.getOwnPropertyDescriptor(window,key);
  if(entry&&entry.value instanceof APlayer)take(entry.value);
 }
 if(matches.length!==0)return matches.length===1?matches[0]:null;
 const audio=container.querySelectorAll('audio');
 return audio.length===1?{audio:audio[0]}:null;
}
function circlePoint(){
 if(!circle)return {clickable:false};
 const rect=circle.getBoundingClientRect();
 const x=rect.left+rect.width/2,y=rect.top+rect.height/2;
 const hit=rect.width>0&&rect.height>0?document.elementFromPoint(x,y):null;
 return hit&&circle.contains(hit)?{clickable:true,x:x,y:y}:{clickable:false};
}
";

        private const string Read = @"
const player=selectedPlayer();
const audio=player?player.audio:null;
const address=audio?(audio.currentSrc||(audio.getAttribute('src')?audio.src:'')):'';
const sourceElement=audio?audio.querySelector('source[src]'):null;
const point=circlePoint(), state=selectedPage?window.__yrtGequhaiPlayer:null;
return {page:page,audio:address,audioError:!!(audio&&audio.error),
 unselectedSource:!!(sourceElement&&sourceElement.getAttribute('src')),hasPlayer:!!circle,
 clickable:!!audio&&point.clickable,x:point.x,y:point.y,
 armed:!!state,pressed:!!(state&&state.pressed),released:!!(state&&state.released),
 delivered:!!(state&&state.delivered),gestureObserved:!!(state&&state.gestureObserved),
 lyrics:address&&readLyrics?readLyrics():null};
";

        private const string Prepare = @"
const point=circlePoint();
const player=point.clickable?selectedPlayer():null;
if(!player||(expectedPoint&&(Math.abs(expectedPoint.x-point.x)>1||Math.abs(expectedPoint.y-point.y)>1)))
 return {clickable:false};
const existing=window.__yrtGequhaiPlayer;
if(existing)return existing.circle===circle&&existing.audio===player.audio?point:{clickable:false};
const audio=player.audio;
const originalMuted=audio.muted;
const state={player:player,audio:audio,circle:circle,stop:false,pressed:false,released:false,delivered:false,gestureObserved:false};
const events=['pointerdown','pointerup','mousedown','mouseup','click'];
const observe=e=>{
 if(!e.isTrusted||e.button!==0)return;
 state.gestureObserved=true;
 const original=e.composedPath?e.composedPath()[0]:e.target;
 if(!original||!circle.contains(original))return;
 if(e.type==='pointerdown'||e.type==='mousedown')state.pressed=true;
 if(e.type==='pointerup'||e.type==='mouseup')state.released=true;
 if(e.type==='click')state.delivered=true;
};
for(const type of events)document.addEventListener(type,observe,true);
state.stopObserving=()=>{for(const type of events)document.removeEventListener(type,observe,true);};
const silence=()=>{
 audio.muted=true;
 if(state.stop){
  audio.pause();
  audio.removeEventListener('play',silence);
  audio.muted=originalMuted;
 }
};
state.restore=()=>{
 audio.removeEventListener('play',silence);
 audio.muted=originalMuted;
};
audio.muted=true;
audio.addEventListener('play',silence);
window.__yrtGequhaiPlayer=state;
return point;
";

        private const string Finish = @"
const state=selectedPage?window.__yrtGequhaiPlayer:null;
if(!state)return false;
delete window.__yrtGequhaiPlayer;
state.stopObserving();
state.stop=true;
const audio=state.audio;
if(typeof state.player.pause==='function')state.player.pause();
else audio.pause();
if(audio.currentSrc||audio.getAttribute('src')||(!state.pressed&&!state.delivered))state.restore();
return true;
";

        internal static bool IsExpectedPage(string address, string id)
        {
            Uri page;
            return Uri.TryCreate(address, UriKind.Absolute, out page) && page.Scheme == Uri.UriSchemeHttps && page.IsDefaultPort &&
                String.IsNullOrEmpty(page.UserInfo) && (page.Host == "www.gequhai.com" || page.Host == "gequhai.com") &&
                String.Equals(page.AbsolutePath.TrimEnd('/'), "/play/" + id, StringComparison.Ordinal);
        }

        internal static string SecureAudioAddress(string address)
        {
            if (String.IsNullOrWhiteSpace(address)) return null;
            try
            {
                Uri uri = AudioSources.PublicAudioUri(address);
                IPAddress literal;
                return uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && !uri.IsLoopback &&
                    (!IPAddress.TryParse(uri.DnsSafeHost, out literal) || AudioSources.PublicAddress(literal)) ? uri.AbsoluteUri : null;
            }
            catch (ArgumentException) { return null; }
        }

        internal static string OnSongPage(string id, string expression)
        { return "(()=>{const songId='" + id + "';" + SelectedPage + "return selectedPage?(" + expression + "):null;})()"; }

        internal static string Snapshot(string id, string pageSnapshot, bool includeLyrics)
        {
            string lyrics = includeLyrics ? "function(){return " + ExperimentalLyricsClient.GequhaiSnapshotScript + ";}" : "null";
            return "(()=>{const songId='" + id + "',page=" + pageSnapshot + ",readLyrics=" + lyrics + ";" + Access + Read + "})()";
        }

        internal static string Arm(string id, double x, double y)
        {
            return "(()=>{const songId='" + id + "',expectedPoint={x:" + x.ToString("R", CultureInfo.InvariantCulture) +
                ",y:" + y.ToString("R", CultureInfo.InvariantCulture) + "};" + Access + Prepare + "})()";
        }
        internal static string Stop(string id) { return "(()=>{const songId='" + id + "';" + Access + Finish + "})()"; }
    }
}
