// YRT-GPT. Artwork is optional metadata scoped to the exact provider and song.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace YrtMusic
{
    internal static class TrackArtworkSource
    {
        private static readonly Regex KuwoImageHost = new Regex(@"^img[0-9]{0,3}\.kuwo\.cn$", RegexOptions.CultureInvariant);
        private static readonly Regex YouTubeImageHost = new Regex(@"^i[0-9]?\.ytimg\.com$", RegexOptions.CultureInvariant);

        // Row art must be inside a link to the same song or marked as cover art in that row.
        internal const string GeQuHaiArtworkScript = @"
const artworkAddress=(raw,base)=>{
  if(!raw || raw.length>2048)return '';
  try { const u=new URL(raw,base);return u.protocol==='https:'?u.href:''; } catch(e){return '';}
};
const rowArtwork=(row,song,base)=>{
  const href=new URL(song.getAttribute('href'),base).href;
  let image=null;
  for(const link of row.querySelectorAll('a[href]')){
    try {
      if(new URL(link.getAttribute('href'),base).href===href)image=link.querySelector('img');
      if(image)break;
    }catch(e){}
  }
  if(!image)image=row.querySelector('img.song-cover,img.album-cover,img[data-role=""cover""],img[data-cover]');
  if(!image)return '';
  return artworkAddress(image.getAttribute('data-cover')||image.getAttribute('data-src')||image.currentSrc||image.getAttribute('src'),base);
};
const songArtwork=(doc,base)=>{
  const meta=doc.querySelector('meta[property=""og:image""]');
  return meta?artworkAddress(meta.getAttribute('content'),base):'';
};
";

        internal static string Identity(MusicItem item)
        {
            if (item == null) return null;
            string id, page;
            if (AudioSources.TryYouTubeId(item.SourcePage, out id)) return "youtube:" + id;
            return SearchCollector.TrySongUrl(item.SourcePage, out id, out page) ? "gequhai:" + id : null;
        }

        internal static string DisplayAddress(MusicItem item, string raw)
        {
            string address = Address(item, raw);
            string videoId;
            if (item == null || !AudioSources.TryYouTubeId(item.SourcePage, out videoId)) return address;

            // Size parameters can yield image/webp even on a URL ending in .jpg.
            // The standard same-video thumbnail serves JPEG without those parameters.
            if (address != null && address.IndexOf('?') < 0) return address;
            return "https://i.ytimg.com/vi/" + videoId + "/hqdefault.jpg";
        }
        internal static string Address(MusicItem item, string raw)
        {
            if (item == null || String.IsNullOrEmpty(raw) || raw.Length > 2048 || raw.Any(Char.IsControl)) return null;
            Uri uri;
            if (!Uri.TryCreate(raw, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps || !uri.IsDefaultPort ||
                !String.IsNullOrEmpty(uri.UserInfo) || !String.IsNullOrEmpty(uri.Fragment)) return null;
            string host = uri.IdnHost;
            string path = uri.AbsolutePath;
            if (!path.EndsWith(".jpg", StringComparison.OrdinalIgnoreCase) &&
                !path.EndsWith(".jpeg", StringComparison.OrdinalIgnoreCase) &&
                !path.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) return null;
            string id, page;
            if (AudioSources.TryYouTubeId(item.SourcePage, out id))
            {
                if (!YouTubeImageHost.IsMatch(host) && host != "img.youtube.com") return null;
                // GDI+ reads the provider's JPEG/PNG thumbnails. Keep that version
                // when the same metadata record offers both it and a WebP variant.
                if (!path.StartsWith("/vi/" + id + "/", StringComparison.Ordinal)) return null;
                return uri.AbsoluteUri;
            }
            if (!SearchCollector.TrySongUrl(item.SourcePage, out id, out page)) return null;
            if (KuwoImageHost.IsMatch(host)) return uri.AbsoluteUri;
            if ((host == "www.gequhai.com" || host == "gequhai.com") &&
                !path.StartsWith("/static/img/", StringComparison.OrdinalIgnoreCase)) return uri.AbsoluteUri;
            return null;
        }
    }

    internal sealed class TrackArtworkCatalog
    {
        private readonly object gate = new object();
        private readonly Dictionary<string, string> addresses = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly Queue<string> insertionOrder = new Queue<string>();

        internal string Get(MusicItem item)
        {
            string identity = TrackArtworkSource.Identity(item);
            if (identity == null) return null;
            lock (gate)
            {
                string address;
                return addresses.TryGetValue(identity, out address) ? address : null;
            }
        }

        internal bool Put(MusicItem item, string validAddress)
        {
            string identity = TrackArtworkSource.Identity(item);
            if (identity == null || validAddress == null) return false;
            lock (gate)
            {
                string previous;
                if (addresses.TryGetValue(identity, out previous))
                {
                    if (previous == validAddress) return false;
                }
                else
                {
                    if (insertionOrder.Count >= 1024) addresses.Remove(insertionOrder.Dequeue());
                    insertionOrder.Enqueue(identity);
                }
                addresses[identity] = validAddress;
                return true;
            }
        }
    }
}
