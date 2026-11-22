// YRT-GPT. Public discovery metadata read from the Gequhai HTML in the existing browser session.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    internal sealed class GequhaiHomeEntry
    {
        internal GequhaiHomeEntry(string label, string searchTerm, int? rank)
            : this(label, searchTerm, rank, null) { }

        internal GequhaiHomeEntry(string label, string searchTerm, int? rank, string artist)
        {
            Label = label;
            SearchTerm = searchTerm;
            Rank = rank;
            Artist = artist;
        }

        internal string Label { get; private set; }
        internal string SearchTerm { get; private set; }
        internal int? Rank { get; private set; }
        internal string Artist { get; private set; }
    }

    internal sealed class GequhaiHomeLink
    {
        internal GequhaiHomeLink(string label, Uri uri) { Label = label; Uri = uri; }
        internal string Label { get; private set; }
        internal Uri Uri { get; private set; }
    }

    internal sealed class GequhaiHomeSnapshot
    {
        internal GequhaiHomeSnapshot(IEnumerable<GequhaiHomeEntry> latestSearches,
            IEnumerable<GequhaiHomeEntry> popularSearches, IEnumerable<GequhaiHomeEntry> hotArtists,
            IEnumerable<GequhaiHomeLink> rankings, IEnumerable<GequhaiHomeLink> more)
        {
            LatestSearches = Array.AsReadOnly(latestSearches.ToArray());
            PopularSearches = Array.AsReadOnly(popularSearches.ToArray());
            HotArtists = Array.AsReadOnly(hotArtists.ToArray());
            Rankings = Array.AsReadOnly(rankings.ToArray());
            More = Array.AsReadOnly(more.ToArray());
        }

        internal IReadOnlyList<GequhaiHomeEntry> LatestSearches { get; private set; }
        internal IReadOnlyList<GequhaiHomeEntry> PopularSearches { get; private set; }
        internal IReadOnlyList<GequhaiHomeEntry> HotArtists { get; private set; }
        internal IReadOnlyList<GequhaiHomeLink> Rankings { get; private set; }
        internal IReadOnlyList<GequhaiHomeLink> More { get; private set; }
    }

    internal sealed class GequhaiHomeChart
    {
        internal GequhaiHomeChart(string title, IEnumerable<GequhaiHomeEntry> entries)
        {
            Title = title;
            Entries = Array.AsReadOnly(entries.ToArray());
        }

        internal string Title { get; private set; }
        internal IReadOnlyList<GequhaiHomeEntry> Entries { get; private set; }
    }

    internal static class GequhaiHome
    {
        private static readonly HashSet<string> PublicCharts = new HashSet<string>(StringComparer.Ordinal)
        {
            "/hot-music", "/singer", "/top/surge", "/top/new", "/top/douyin",
            "/top/jingdian", "/top/dianyin", "/top/wwdj"
        };

        private static readonly HashSet<string> MoreReferences = new HashSet<string>(StringComparer.Ordinal)
        { "/pack", "/user/record" };

        private static readonly char[] Whitespace = { ' ', '\r', '\n', '\t', '\u00a0' };

        // Card and menu names are the original labels in the site's public HTML.
        internal const string SnapshotScript = @"(()=>{
const text=n=>((n&&n.textContent)||'').trim().slice(0,240);
function heading(n){
  const copy=n.cloneNode(true);
  copy.querySelectorAll('small').forEach(x=>x.remove());
  return text(copy);
}
function card(title){
  const h=[...document.querySelectorAll('.card-title')].find(n=>heading(n)===title);
  return h&&h.closest('.card');
}
function anchor(a,rank){return {label:text(a),url:a.getAttribute('href')||'',rank:rank||''};}
function rows(c){
  return c?[...c.querySelectorAll('table tbody tr')].slice(0,40).map(r=>{
    const link=r.querySelector('td a[href]');
    return link&&anchor(link,text(r.cells[0]));
  }).filter(Boolean):[];
}
function menu(title){
  const item=[...document.querySelectorAll('nav .nav-item')].find(n=>text(n.querySelector('.dropdown-toggle'))===title);
  return item?[...item.querySelectorAll('.dropdown-menu a[href]')].slice(0,24).map(a=>anchor(a,'')):[];
}
const recent=card('最新搜索'), popular=card('大家都在搜'), artists=card('热门歌手榜');
const hasHomeSections=!!(recent&&popular&&artists);
return {url:location.href,ready:document.readyState,hasHomeSections,
 text:hasHomeSections?'':((document.body&&document.body.innerText)||'').slice(0,6000),
 latest:recent?[...recent.querySelectorAll('.ilingku_singerlist a[href]')].slice(0,40).map(a=>anchor(a,'')):[],
 popular:rows(popular),artists:rows(artists),rankings:menu('排行'),more:menu('更多')};
})()";

        internal const string ChartScript = @"(()=>{
const text=n=>((n&&n.textContent)||'').trim().slice(0,240);
const title=document.querySelector('.jumbotron h1'),table=document.querySelector('#myTable');
const singer=location.pathname.replace(/\/$/,'')==='/singer';
const hasChart=!!(title&&table&&table.tBodies.length);
const rows=hasChart?[...table.tBodies[0].rows].slice(0,100).map(row=>{
  if(row.cells.length<4)return null;
  const link=singer?row.cells[3].querySelector('a[href]'):row.cells[2].querySelector('a[href]');
  if(!link)return null;
  return {label:text(singer?row.cells[2]:link),url:link.getAttribute('href')||'',rank:text(row.cells[0]),
    artist:singer?'':text(row.cells[3])};
}).filter(Boolean):[];
const h=title&&title.cloneNode(true);
if(h)h.querySelectorAll('small').forEach(x=>x.remove());
return {url:location.href,ready:document.readyState,hasChart,title:text(h),rows,
 text:hasChart?'':((document.body&&document.body.innerText)||'').slice(0,6000)};
})()";

        internal static GequhaiHomeSnapshot ReadSnapshot(Dictionary<string, object> page)
        {
            Uri origin;
            if (!TryPublicUri(null, Field(page, "url"), out origin) || !IsDocument(origin, "/"))
                throw new InvalidDataException("The public Gequhai homepage could not be confirmed.");
            return new GequhaiHomeSnapshot(
                ReadSearchEntries(page, "latest", origin, false),
                ReadSearchEntries(page, "popular", origin, true),
                ReadSearchEntries(page, "artists", origin, true),
                ReadLinks(page, "rankings", origin, PublicCharts),
                ReadLinks(page, "more", origin, MoreReferences));
        }

        internal static GequhaiHomeChart ReadChart(Dictionary<string, object> page, Uri expected)
        {
            Uri origin;
            if (!TryPublicUri(null, Field(page, "url"), out origin) || !IsChart(origin) ||
                !IsChart(expected) || !IsDocument(origin, expected.AbsolutePath))
                throw new InvalidDataException("The public Gequhai chart page could not be confirmed.");
            string title = Compact(Field(page, "title"));
            bool singers = IsDocument(origin, "/singer");
            var entries = singers ? ReadSearchEntries(page, "rows", origin, true) : ReadTrackEntries(page, origin);
            if (title.Length == 0 || entries.Count == 0)
                throw new InvalidDataException("The public Gequhai chart contains no readable entries.");
            return new GequhaiHomeChart(title, entries);
        }

        internal static bool IsChart(Uri uri)
        {
            Uri normalized;
            return uri != null && uri.IsAbsoluteUri && TryPublicUri(null, uri.AbsoluteUri, out normalized) &&
                uri.Query.Length == 0 && PublicCharts.Contains(uri.AbsolutePath.TrimEnd('/'));
        }

        internal static bool IsDocument(Uri uri, string path)
        {
            return uri.Query.Length == 0 && String.Equals(uri.AbsolutePath.TrimEnd('/'), path.TrimEnd('/'), StringComparison.Ordinal);
        }

        internal static bool TryPublicUri(Uri origin, string value, out Uri uri)
        {
            uri = null;
            if (String.IsNullOrWhiteSpace(value) || value.Any(Char.IsControl)) return false;
            bool resolved = origin == null ? Uri.TryCreate(value, UriKind.Absolute, out uri) : Uri.TryCreate(origin, value, out uri);
            return resolved && uri.Scheme == Uri.UriSchemeHttps && uri.IsDefaultPort && uri.UserInfo.Length == 0 &&
                uri.Fragment.Length == 0 && (uri.IdnHost == "www.gequhai.com" || uri.IdnHost == "gequhai.com");
        }

        private static List<GequhaiHomeEntry> ReadSearchEntries(Dictionary<string, object> page, string key, Uri origin, bool ranked)
        {
            var entries = new List<GequhaiHomeEntry>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (Dictionary<string, object> row in Rows(page, key))
            {
                Uri url;
                string label = Compact(Field(row, "label"));
                string term;
                int rank;
                bool hasRank = PositiveRank(row, out rank);
                if (label.Length == 0 || !TryPublicUri(origin, Field(row, "url"), out url) ||
                    !TrySearchTerm(url, out term) || (ranked && !hasRank) || !seen.Add(term)) continue;
                entries.Add(new GequhaiHomeEntry(label, term, hasRank ? (int?)rank : null));
            }
            return entries;
        }

        private static List<GequhaiHomeEntry> ReadTrackEntries(Dictionary<string, object> page, Uri origin)
        {
            var entries = new List<GequhaiHomeEntry>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (Dictionary<string, object> row in Rows(page, "rows"))
            {
                Uri link;
                string sourceId, normalized;
                int rank;
                string label = Compact(Field(row, "label"));
                if (label.Length == 0 || !TryPublicUri(origin, Field(row, "url"), out link) ||
                    !SearchCollector.TrySongUrl(link.AbsoluteUri, out sourceId, out normalized) ||
                    !PositiveRank(row, out rank) || !seen.Add(sourceId)) continue;
                string artist = Compact(Field(row, "artist"));
                string searchTerm = artist.Length > 0 && label.Length + artist.Length < 50 ? label + " " + artist : label;
                entries.Add(new GequhaiHomeEntry(label, searchTerm, rank, artist));
            }
            return entries;
        }

        private static List<GequhaiHomeLink> ReadLinks(Dictionary<string, object> page, string key, Uri origin, HashSet<string> routes)
        {
            var links = new List<GequhaiHomeLink>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (Dictionary<string, object> row in Rows(page, key))
            {
                Uri url;
                string label = Compact(Field(row, "label"));
                if (label.Length == 0 || !TryPublicUri(origin, Field(row, "url"), out url) || url.Query.Length != 0) continue;
                string path = url.AbsolutePath.TrimEnd('/');
                if (routes.Contains(path) && seen.Add(path)) links.Add(new GequhaiHomeLink(label, url));
            }
            return links;
        }

        private static bool TrySearchTerm(Uri url, out string term)
        {
            term = null;
            if (url.AbsolutePath.TrimEnd('/') != "/search") return false;
            string query = url.Query.TrimStart('?');
            if (!query.StartsWith("s=", StringComparison.Ordinal) || query.Contains("&")) return false;
            string decoded = WebUtility.UrlDecode(query.Substring(2));
            if (decoded.Any(Char.IsControl)) return false;
            term = Compact(decoded);
            return term.Length > 0 && term.Length <= 50;
        }

        private static bool PositiveRank(Dictionary<string, object> row, out int rank)
        { return Int32.TryParse(Field(row, "rank"), NumberStyles.None, CultureInfo.InvariantCulture, out rank) && rank > 0; }

        private static IEnumerable<Dictionary<string, object>> Rows(Dictionary<string, object> d, string key)
        {
            object rows;
            return d != null && d.TryGetValue(key, out rows) && rows is IEnumerable
                ? ((IEnumerable)rows).OfType<Dictionary<string, object>>()
                : Enumerable.Empty<Dictionary<string, object>>();
        }

        private static string Field(Dictionary<string, object> d, string key)
        {
            object value;
            return d != null && d.TryGetValue(key, out value) ? Convert.ToString(value, CultureInfo.InvariantCulture) : "";
        }

        private static string Compact(string value)
        { return String.Join(" ", value.Split(Whitespace, StringSplitOptions.RemoveEmptyEntries)); }
    }

    public sealed partial class MusicService
    {
        internal async Task<GequhaiHomeSnapshot> LoadGequhaiHomeAsync(CancellationToken token)
        {
            var page = await ReadGequhaiHomeDocumentAsync(new Uri(Home), GequhaiHome.SnapshotScript,
                "hasHomeSections", token).ConfigureAwait(false);
            return GequhaiHome.ReadSnapshot(page);
        }

        internal async Task<GequhaiHomeChart> LoadGequhaiHomeChartAsync(Uri page, CancellationToken token)
        {
            if (!GequhaiHome.IsChart(page)) throw new ArgumentException("This address is not a published Gequhai chart.", "page");
            var document = await ReadGequhaiHomeDocumentAsync(page, GequhaiHome.ChartScript,
                "hasChart", token).ConfigureAwait(false);
            return GequhaiHome.ReadChart(document, page);
        }

        private async Task<Dictionary<string, object>> ReadGequhaiHomeDocumentAsync(Uri destination,
            string script, string contentFlag, CancellationToken token)
        {
            await operation.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (disposed) throw new ObjectDisposedException("MusicService");
                // Automatic discovery must never bring the optional verification window to the foreground.
                if (!background) throw new InvalidOperationException("Close the verification browser before loading discovery.");
                await gequhaiRequests.WaitAsync(token).ConfigureAwait(false);
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    deadline.CancelAfter(TimeSpan.FromSeconds(16));
                    try
                    {
                        await EnsureBrowserAsync(deadline.Token).ConfigureAwait(false);
                        await browser.NavigateAsync(destination.AbsoluteUri, deadline.Token).ConfigureAwait(false);
                        while (true)
                        {
                            Dictionary<string, object> page = null;
                            try { page = AsDict(await browser.EvaluateAsync(script, deadline.Token).ConfigureAwait(false)); }
                            catch (InvalidOperationException ex)
                            {
                                if (!browser.IsRunning || (ex.Message.IndexOf("context", StringComparison.OrdinalIgnoreCase) < 0 &&
                                    ex.Message.IndexOf("navigation", StringComparison.OrdinalIgnoreCase) < 0)) throw;
                            }
                            Uri actual;
                            if (GequhaiHome.TryPublicUri(null, Text(page, "url"), out actual) &&
                                GequhaiHome.IsDocument(actual, destination.AbsolutePath))
                            {
                                if (Flag(page, contentFlag)) return page;
                                if (Text(page, "ready") == "complete") CheckPage(page);
                            }
                            await Task.Delay(150, deadline.Token).ConfigureAwait(false);
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        token.ThrowIfCancellationRequested();
                        throw new TimeoutException("The public Gequhai page did not return discovery data within the request limit.");
                    }
                }
            }
            catch (Exception error) { gequhaiRequests.Observe(error); throw; }
            finally { operation.Release(); }
        }
    }
}
