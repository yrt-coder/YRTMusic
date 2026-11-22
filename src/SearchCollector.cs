using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    // YRT-GPT. Traverses only actual same-query links; it never invents unseen pages.
    internal sealed class SearchCollector
    {
        private readonly string query;
        private readonly SortedDictionary<long, string> discovered = new SortedDictionary<long, string>();
        private readonly HashSet<string> visited = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> identities = new HashSet<string>(StringComparer.Ordinal);
        private readonly Dictionary<string, string> fingerprints = new Dictionary<string, string>(StringComparer.Ordinal);
        private readonly List<MusicItem> items = new List<MusicItem>();
        private string firstSourceUrl;

        internal SearchCollector(string keyword) { query = NormalizeQuery(keyword); }

        internal async Task<SearchResult> CollectAsync(Func<CancellationToken, Task<SearchResult>> first,
            Func<string, CancellationToken, Task<SearchResult>> next, Action<SearchProgress> progress, CancellationToken token)
        {
            try
            {
                token.ThrowIfCancellationRequested();
                SearchResult page = await first(token).ConfigureAwait(false);
                Add(page, null);
                Publish(progress, Snapshot(false, false, "", I18n.T("Collecting website results: {0} unique songs, {1} of {2} discovered pages read.", items.Count, visited.Count, discovered.Count)));
                while (true)
                {
                    token.ThrowIfCancellationRequested();
                    string target = discovered.Values.FirstOrDefault(x => !visited.Contains(x));
                    if (target == null) break;
                    page = await next(target, token).ConfigureAwait(false);
                    Add(page, target);
                    Publish(progress, Snapshot(false, false, "", I18n.T("Collecting website results: {0} unique songs, {1} of {2} discovered pages read.", items.Count, visited.Count, discovered.Count)));
                }
                SearchResult complete = Snapshot(true, false, "", I18n.T("Search complete: {0} unique songs from all {1} discovered website pages. No songs were downloaded.", items.Count, visited.Count));
                Publish(progress, complete);
                return complete;
            }
            catch (OperationCanceledException) { return Partial(true, "", progress); }
            catch (Exception error) { return Partial(false, error.Message, progress); }
        }

        internal SearchResult Partial(bool cancelled, string error, Action<SearchProgress> progress)
        {
            string notice = cancelled ? I18n.T("Search cancelled: kept {0} songs from {1} pages. These are partial results.", items.Count, visited.Count) :
                I18n.T("Search incomplete: kept {0} songs from {1} pages. {2}", items.Count, visited.Count, error);
            SearchResult result = Snapshot(false, cancelled, error ?? "", notice);
            Publish(progress, result);
            return result;
        }

        private void Add(SearchResult page, string expected)
        {
            string actual;
            long pageNumber;
            if (page == null || !TrySearchUrl(page.SourceUrl, query, out actual, out pageNumber) ||
                !string.Equals(NormalizeQuery(page.QueryUsed), query, StringComparison.OrdinalIgnoreCase) ||
                (expected != null && actual != expected))
                throw new InvalidOperationException(I18n.T("The website returned a different query or page. Collected results were retained."));
            if (visited.Contains(actual)) return;
            List<MusicItem> valid = new List<MusicItem>();
            List<string> ids = new List<string>();
            foreach (MusicItem item in page.Items ?? new List<MusicItem>())
            {
                string id, url;
                if (item == null || !TrySongUrl(item.SourcePage, out id, out url)) continue;
                MusicItem copy = Clone(item); copy.SourcePage = url;
                valid.Add(copy); ids.Add(id);
            }
            string signature = string.Join("|", ids);
            string earlier;
            if (fingerprints.TryGetValue(signature, out earlier) && earlier != actual)
                throw new InvalidOperationException(I18n.T("The website repeated a result page under another address. Full completion could not be verified."));
            fingerprints[signature] = actual;
            discovered[pageNumber] = actual;
            if (firstSourceUrl == null) firstSourceUrl = actual;
            visited.Add(actual);
            foreach (MusicItem item in valid)
            {
                string id, ignored;
                TrySongUrl(item.SourcePage, out id, out ignored);
                if (identities.Add(id)) items.Add(item);
            }
            foreach (SearchPage link in page.Pages ?? new List<SearchPage>())
            {
                string canonical; long number;
                if (link != null && TrySearchUrl(link.Url, query, out canonical, out number)) discovered[number] = canonical;
            }
        }

        private SearchResult Snapshot(bool complete, bool cancelled, string error, string notice)
        {
            return new SearchResult {
                Items = items.Select(Clone).ToList(), Pages = discovered.Select(x => new SearchPage { Label = x.Key.ToString(CultureInfo.InvariantCulture), Url = x.Value }).ToList(),
                QueryUsed = query, SourceUrl = firstSourceUrl, Notice = notice, IsComplete = complete, Cancelled = cancelled, Error = error,
                PagesVisited = visited.Count, PagesDiscovered = discovered.Count, IsCached = false, LastUpdatedUtc = DateTime.UtcNow.ToString("o")
            };
        }

        internal static void Publish(Action<SearchProgress> observers, SearchResult state)
        {
            if (observers == null) return;
            foreach (Action<SearchProgress> observer in observers.GetInvocationList())
            {
                try { observer(new SearchProgress { QueryUsed = state.QueryUsed, Items = state.Items.Select(Clone).ToList(), PagesVisited = state.PagesVisited, PagesDiscovered = state.PagesDiscovered, IsComplete = state.IsComplete, Notice = state.Notice, IsCached = state.IsCached, LastUpdatedUtc = state.LastUpdatedUtc }); }
                catch (Exception) { /* A disposed UI subscriber must not discard a collected page. */ }
            }
        }

        private static MusicItem Clone(MusicItem item)
        {
            return new MusicItem { Selected = item.Selected, Title = item.Title, Artist = item.Artist, SourcePage = item.SourcePage, ArtworkUrl = item.ArtworkUrl, State = item.State, Detail = item.Detail,
                FilePath = item.FilePath, ReceivedBytes = item.ReceivedBytes, TotalBytes = item.TotalBytes, BytesPerSecond = item.BytesPerSecond, ProgressPercent = item.ProgressPercent, ProgressText = item.ProgressText };
        }

        internal static string NormalizeQuery(string value) { return Regex.Replace((value ?? "").Normalize(NormalizationForm.FormKC).Replace("%", "").Trim(), @"\s+", " "); }

        internal static bool TrySearchUrl(string value, string query, out string canonical, out long page)
        {
            canonical = null; page = 1; Uri uri;
            if (!SiteUri(value, out uri) || uri.AbsolutePath.TrimEnd('/') != "/search") return false;
            string keyword = null, pageText = null;
            foreach (string component in uri.Query.TrimStart('?').Split('&'))
            {
                string[] parts = component.Split(new char[] { '=' }, 2);
                string name = Uri.UnescapeDataString(parts[0].Replace('+', ' '));
                string content = parts.Length == 2 ? Uri.UnescapeDataString(parts[1].Replace('+', ' ')) : "";
                if (name == "s") { if (keyword != null) return false; keyword = content; }
                if (name == "page") { if (pageText != null) return false; pageText = content; }
            }
            if (keyword == null || !string.Equals(NormalizeQuery(keyword), NormalizeQuery(query), StringComparison.OrdinalIgnoreCase)) return false;
            if (pageText != null && (!long.TryParse(pageText, NumberStyles.None, CultureInfo.InvariantCulture, out page) || page <= 0)) return false;
            canonical = "https://www.gequhai.com/search?s=" + Uri.EscapeDataString(NormalizeQuery(query)) + (page == 1 ? "" : "&page=" + page.ToString(CultureInfo.InvariantCulture));
            return true;
        }

        internal static bool TrySongUrl(string value, out string id, out string canonical)
        {
            id = null; canonical = null; Uri uri;
            if (!SiteUri(value, out uri)) return false;
            Match match = Regex.Match(uri.AbsolutePath, @"^/play/([0-9]+)/?$", RegexOptions.CultureInvariant);
            if (!match.Success) return false;
            id = match.Groups[1].Value.TrimStart('0');
            if (id.Length == 0) return false;
            canonical = "https://www.gequhai.com/play/" + id;
            return true;
        }

        private static bool SiteUri(string value, out Uri uri)
        {
            return Uri.TryCreate(value, UriKind.Absolute, out uri) && (uri.Scheme == "https" || uri.Scheme == "http") && uri.IsDefaultPort &&
                string.IsNullOrEmpty(uri.UserInfo) && (uri.Host == "www.gequhai.com" || uri.Host == "gequhai.com");
        }
    }
}
