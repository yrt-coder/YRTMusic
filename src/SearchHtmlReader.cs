// YRT-GPT. Reads only ordinary same-origin pagination HTML; no private endpoint or script replay.
using System;
using System.Web.Script.Serialization;

namespace YrtMusic
{
    internal static class SearchHtmlReader
    {
        internal static string Script(string url, string key)
        {
            var json = new JavaScriptSerializer();
            return @"(async()=>{
const u=new URL(" + json.Serialize(url) + @",location.href),key=" + json.Serialize(key) + @";
if(u.origin!==location.origin)throw new Error('The result page is not on the current website origin.');
const controller=new AbortController();globalThis[key]=controller;
const timeout=setTimeout(()=>controller.abort(),20000);
try{
 const r=await fetch(u.href,{credentials:'same-origin',redirect:'follow',cache:'default',signal:controller.signal});
 const html=await r.text(),d=new DOMParser().parseFromString(html,'text/html');
 " + TrackArtworkSource.GeQuHaiArtworkScript + @"
 const body=d.body?d.body.cloneNode(true):null;
 if(body)body.querySelectorAll('script,style,noscript').forEach(x=>x.remove());
 return {url:r.url,path:new URL(r.url).pathname,title:d.title,ready:'parsed',httpStatus:r.status,
 text:(body?body.textContent:'').slice(0,14000),hasResultTable:!!d.querySelector('table tbody'),
 searchKey:(d.querySelector('#s-input-line')||{}).value||'',
 rows:[...d.querySelectorAll('table tbody tr')].map(tr=>{const a=[...tr.querySelectorAll('a[href^=""/play/""]')].find(link=>link.textContent.trim()),td=tr.querySelectorAll('td');return a?{title:a.textContent.trim(),artist:td.length>=3?td[2].textContent.trim():'',url:new URL(a.getAttribute('href'),r.url).href,artwork:rowArtwork(tr,a,r.url)}:null}).filter(Boolean),
 pages:[...d.querySelectorAll('.pagination a[href],a.page-link[href],a[rel=""next""][href],a[rel=""prev""][href]')].filter(a=>!a.closest('.disabled')&&a.getAttribute('aria-disabled')!=='true').map(a=>({label:a.textContent.trim()||a.getAttribute('aria-label')||'More',url:new URL(a.getAttribute('href'),r.url).href})),
 transport:'same-origin-html'};
}finally{clearTimeout(timeout);delete globalThis[key];}
})()";
        }
        internal static string AbortScript(string key)
        {
            return "(()=>{const k=" + new JavaScriptSerializer().Serialize(key) + ";if(globalThis[k]){globalThis[k].abort();delete globalThis[k];return true;}return false;})()";
        }
    }
}
