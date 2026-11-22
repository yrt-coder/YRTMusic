// YRT-GPT. Short-lived metadata only; no audio, browser credentials or disk persistence.
using System;
using System.Collections.Generic;
using System.Linq;

namespace YrtMusic
{
    internal sealed class MusicMemoryCache
    {
        private sealed class SearchEntry { internal DateTime Updated; internal SearchResult Value; }
        private sealed class PreviewEntry { internal DateTime Updated; internal string Url; }
        private readonly object sync = new object();
        private readonly Dictionary<string, SearchEntry> searches = new Dictionary<string, SearchEntry>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, PreviewEntry> previews = new Dictionary<string, PreviewEntry>(StringComparer.Ordinal);
        private readonly Func<DateTime> clock;
        internal MusicMemoryCache() : this(() => DateTime.UtcNow) { }
        internal MusicMemoryCache(Func<DateTime> utcClock) { clock = utcClock; }
        internal bool TrySearch(string query, out SearchResult result)
        {
            lock (sync)
            {
                SearchEntry entry;
                if (!searches.TryGetValue(query, out entry) || !Fresh(entry.Updated, 120)) { searches.Remove(query); result = null; return false; }
                result = Clone(entry.Value); result.IsCached = true;
                return true;
            }
        }
        internal void PutSearch(string query, SearchResult value)
        {
            if (value == null || !value.IsComplete || value.Cancelled || !String.IsNullOrEmpty(value.Error) || value.PagesVisited != value.PagesDiscovered) return;
            lock (sync)
            {
                DateTime updated = clock();
                SearchResult saved = Clone(value); saved.IsCached = false;
                if (String.IsNullOrEmpty(saved.LastUpdatedUtc)) saved.LastUpdatedUtc = updated.ToString("o");
                searches[query] = new SearchEntry { Updated = updated, Value = saved };
                if (searches.Count > 12) searches.Remove(searches.OrderBy(x => x.Value.Updated).First().Key);
            }
        }
        internal void InvalidateSearch(string query) { lock (sync) searches.Remove(query); }
        internal bool TryPreview(string source, out string url)
        {
            lock (sync)
            {
                PreviewEntry entry;
                if (!previews.TryGetValue(source, out entry) || !Fresh(entry.Updated, 90)) { previews.Remove(source); url = null; return false; }
                url = entry.Url; return true;
            }
        }
        internal void PutPreview(string source, string url)
        {
            lock (sync)
            {
                previews[source] = new PreviewEntry { Updated = clock(), Url = url };
                if (previews.Count > 64) previews.Remove(previews.OrderBy(x => x.Value.Updated).First().Key);
            }
        }
        internal void InvalidatePreview(string source) { lock (sync) previews.Remove(source); }
        private bool Fresh(DateTime updated, int seconds) { TimeSpan age = clock() - updated; return age >= TimeSpan.Zero && age < TimeSpan.FromSeconds(seconds); }
        private static SearchResult Clone(SearchResult source)
        {
            return new SearchResult { Items = (source.Items ?? new List<MusicItem>()).Select(x => new MusicItem {
                Selected = false, Title = x.Title, Artist = x.Artist, SourcePage = x.SourcePage, ArtworkUrl = x.ArtworkUrl, State = "Not downloaded", Detail = I18n.T("Click Download to check and save the preview MP3."),
                FilePath = "", ProgressText = null, ProgressPercent = null, ReceivedBytes = 0, TotalBytes = 0, BytesPerSecond = 0 }).ToList(),
                Pages = (source.Pages ?? new List<SearchPage>()).Select(x => new SearchPage { Label = x.Label, Url = x.Url }).ToList(),
                QueryUsed = source.QueryUsed, Notice = source.Notice, SourceUrl = source.SourceUrl, IsComplete = source.IsComplete,
                Cancelled = source.Cancelled, Error = source.Error, PagesVisited = source.PagesVisited, PagesDiscovered = source.PagesDiscovered,
                IsCached = source.IsCached, LastUpdatedUtc = source.LastUpdatedUtc };
        }
    }
}
