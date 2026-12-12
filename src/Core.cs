using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace YrtMusic
{
    public sealed class MusicItem
    {
        public bool Selected { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }
        public string SourcePage { get; set; }
        public string ProviderId { get; set; }
        public string SourceId { get; set; }
        public string ArtworkUrl { get; set; }
        public double DurationSeconds { get; set; }
        public string State { get; set; }
        public string Detail { get; set; }
        public string FilePath { get; set; }
        public long ReceivedBytes { get; set; }
        public long TotalBytes { get; set; }
        public double BytesPerSecond { get; set; }
        public double? ProgressPercent { get; set; }
        public string ProgressText { get; set; }
    }
    public sealed class MusicProgress
    {
        public string Title { get; set; }
        public long ReceivedBytes { get; set; }
        public long TotalBytes { get; set; }
        public double BytesPerSecond { get; set; }
        public double? Percent { get; set; }
        public int Index { get; set; }
        public int Count { get; set; }
        public string Stage { get; set; }
    }
    public sealed class SearchPage
    {
        public string Label { get; set; }
        public string Url { get; set; }
    }
    public sealed class SearchResult
    {
        public List<MusicItem> Items { get; set; }
        public List<SearchPage> Pages { get; set; }
        public string QueryUsed { get; set; }
        public string Notice { get; set; }
        public string SourceUrl { get; set; }
        public bool IsComplete { get; set; }
        public bool Cancelled { get; set; }
        public string Error { get; set; }
        public int PagesVisited { get; set; }
        public int PagesDiscovered { get; set; }
        public bool IsCached { get; set; }
        public string LastUpdatedUtc { get; set; }
    }
    public sealed class SearchProgress
    {
        public string QueryUsed { get; set; }
        public List<MusicItem> Items { get; set; }
        public int PagesVisited { get; set; }
        public int PagesDiscovered { get; set; }
        public bool IsComplete { get; set; }
        public string Notice { get; set; }
        public bool IsCached { get; set; }
        public string LastUpdatedUtc { get; set; }
    }
    public sealed partial class MusicService : IDisposable
    {
        private const string Home = "https://www.gequhai.com/";
        private readonly string dataDir;
        private readonly SemaphoreSlim operation = new SemaphoreSlim(1, 1);
        private readonly object logLock = new object();
        private ChromeSession browser;
        private readonly HistoryStore history;
        private readonly MusicMemoryCache memoryCache = new MusicMemoryCache();
        private readonly GequhaiSearchSnapshotCache searchSnapshots;
        private readonly TrackArtworkCatalog artworkCatalog = new TrackArtworkCatalog();
        private readonly GequhaiRequestPolicy gequhaiRequests = new GequhaiRequestPolicy();
        private bool gequhaiHttp11;
        private bool refreshingGequhai;
        private volatile bool lastPreviewWasCached;
        public bool LastPreviewWasCached { get { return lastPreviewWasCached; } }
        private readonly object progressSync = new object();
        private MusicItem progressItem;
        private string attemptId;
        private int progressIndex, progressCount;
        private DateTime progressStarted, progressSent;
        public event Action<MusicProgress> ProgressChanged;
        public event Action<SearchProgress> SearchProgressChanged;
        private bool background = true, disposed;
        public bool IsBackground { get { return background; } }
        public int GequhaiAutomaticRateLimitRetries
        {
            get { return gequhaiRequests.AutomaticRateLimitRetries; }
            set { gequhaiRequests.AutomaticRateLimitRetries = value; }
        }
        public TimeSpan GequhaiReportedCooldownRemaining { get { return gequhaiRequests.RemainingWait; } }
        public event Action<string> Log;
        public event Action<MusicItem> ItemChanged;
        internal event Action<string> TrackArtworkFound;

        internal string GetTrackArtwork(MusicItem item)
        {
            return TrackArtworkSource.DisplayAddress(item, artworkCatalog.Get(item) ?? (item == null ? null : item.ArtworkUrl));
        }

        private void RememberTrackArtwork(MusicItem item, string address)
        {
            string valid = TrackArtworkSource.Address(item, address);
            if (valid == null) return;
            item.ArtworkUrl = valid;
            if (!artworkCatalog.Put(item, valid)) return;
            Action<string> changed = TrackArtworkFound;
            if (changed == null) return;
            string identity = TrackArtworkSource.Identity(item);
            foreach (Action<string> observer in changed.GetInvocationList())
            {
                try { observer(identity); }
                catch (Exception) { /* Optional artwork observers cannot interrupt playback. */ }
            }
        }

        public MusicService(string directory)
        {
            dataDir = Path.GetFullPath(directory);
            Directory.CreateDirectory(dataDir);
            history = new HistoryStore(dataDir);
            searchSnapshots = new GequhaiSearchSnapshotCache(dataDir);
        }
        private bool historyWarningShown;
        internal string DownloadHistoryWarning { get { return history.LoadWarning; } }
        public List<DownloadRecord> GetDownloadHistory()
        {
            if (!historyWarningShown && !String.IsNullOrEmpty(history.LoadWarning)) { historyWarningShown = true; WriteLog(history.LoadWarning); }
            return history.Get();
        }
        public void ClearDownloadHistory() { history.Clear(); }
        // Called only after an actual user keystroke. It opens no website and plays no audio.
        public async Task WarmBrowserAsync(CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (disposed) throw new ObjectDisposedException("MusicService");
            if (!background) return;
            await operation.WaitAsync(token).ConfigureAwait(false);
            try { if (background) await EnsureBrowserAsync(token).ConfigureAwait(false); }
            finally { operation.Release(); }
        }
        private async Task EnsureBrowserAsync(CancellationToken token)
        {
            if (disposed) throw new ObjectDisposedException("MusicService");
            if (browser != null && browser.IsRunning) return;
            if (browser != null) browser.Dispose();
            browser = new ChromeSession();
            await browser.StartAsync(Path.Combine(dataDir, "chrome-profile"), background, gequhaiHttp11, token).ConfigureAwait(false);
            if (refreshingGequhai) await browser.DisablePageCacheAsync(token).ConfigureAwait(false);
            WriteLog(background ? I18n.T("The background browser is ready.") : I18n.T("The verification browser is open."));
        }

        private Task NavigateGequhaiSearchAsync(string url, CancellationToken token)
        {
            return NavigateGequhaiWithRecoveryAsync(url, background, gequhaiHttp11,
                async (http11, recoveredFrom, attemptToken) =>
                {
                    if (recoveredFrom != null)
                    {
                        await gequhaiRequests.WaitAsync(attemptToken).ConfigureAwait(false);
                        WriteLog(I18n.T("Reconnecting to Gequhai after {0}.", recoveredFrom));
                        if (http11 && !gequhaiHttp11)
                        {
                            WriteLog(I18n.T("Gequhai HTTP/2 failed. Retrying over HTTPS with HTTP/1.1."));
                            browser.Dispose();
                            browser = null;
                            gequhaiHttp11 = true;
                            await EnsureBrowserAsync(attemptToken).ConfigureAwait(false);
                        }
                    }
                    await browser.NavigateAsync(url, attemptToken).ConfigureAwait(false);
                }, token);
        }

        internal static async Task NavigateGequhaiWithRecoveryAsync(string url, bool background,
            bool http11, Func<bool, string, CancellationToken, Task> attempt, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (!background || !IsGequhaiHttpsSearchAddress(url))
            {
                await attempt(http11, null, token).ConfigureAwait(false);
                return;
            }
            ChromeNavigationException last = null;
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(12));
                try
                {
                    try
                    {
                        await attempt(http11, null, deadline.Token).ConfigureAwait(false);
                        return;
                    }
                    catch (ChromeNavigationException error)
                    {
                        if (!IsGequhaiTransportInterruption(error.NetError)) throw;
                        last = error;
                    }
                    // Retry only pre-response failures. After switching protocols, the second
                    // HTTP/1.1 attempt uses the existing browser and lets Chromium reconnect.
                    bool switchProtocol = CanRetryGequhaiOverHttp11(url, last.NetError, http11);
                    int remaining = switchProtocol ? 2 : 1;
                    http11 |= switchProtocol;
                    for (int retry = 0; retry < remaining; retry++)
                    {
                        await Task.Delay(retry == 0 ? 200 : 600, deadline.Token).ConfigureAwait(false);
                        try
                        {
                            await attempt(http11, last.NetError, deadline.Token).ConfigureAwait(false);
                            return;
                        }
                        catch (ChromeNavigationException error)
                        {
                            if (!IsGequhaiTransportInterruption(error.NetError)) throw;
                            last = error;
                        }
                    }
                }
                catch (OperationCanceledException error)
                {
                    token.ThrowIfCancellationRequested();
                    if (!deadline.IsCancellationRequested) throw;
                    throw new TimeoutException(I18n.T("Gequhai did not respond after reconnecting ({0}).",
                        last == null ? "net::ERR_TIMED_OUT" : last.NetError), error);
                }
            }
            token.ThrowIfCancellationRequested();
            throw new InvalidOperationException(I18n.T("Gequhai did not respond after reconnecting ({0}).", last.NetError), last);
        }

        private void EndGequhaiSearch()
        {
            if (!gequhaiHttp11 && !refreshingGequhai) return;
            gequhaiHttp11 = false;
            refreshingGequhai = false;
            if (browser != null) browser.Dispose();
            browser = null;
        }

        internal static bool CanRetryGequhaiOverHttp11(string url, string netError, bool alreadyHttp11)
        { return !alreadyHttp11 && netError == "net::ERR_HTTP2_PROTOCOL_ERROR" && IsGequhaiHttpsSearchAddress(url); }

        private static bool IsGequhaiHttpsSearchAddress(string url)
        {
            Uri target;
            return TrySiteUri(url, out target) && target.Scheme == Uri.UriSchemeHttps &&
                (target.AbsolutePath == "/" || target.AbsolutePath.TrimEnd('/') == "/search");
        }

        private static bool IsGequhaiTransportInterruption(string netError)
        {
            return netError == "net::ERR_HTTP2_PROTOCOL_ERROR" || netError == "net::ERR_EMPTY_RESPONSE" ||
                netError == "net::ERR_CONNECTION_CLOSED" || netError == "net::ERR_CONNECTION_RESET" ||
                netError == "net::ERR_TIMED_OUT" || netError == "net::ERR_CONNECTION_TIMED_OUT";
        }
        public async Task SetBrowserVisibleAsync(bool visible, CancellationToken token)
        {
            await operation.WaitAsync(token).ConfigureAwait(false);
            try
            {
                bool requestedBackground = !visible;
                string current = browser == null ? Home : browser.PageUrl;
                if (!IsSiteUrl(current)) current = Home;
                if (background != requestedBackground)
                {
                    if (browser != null) { browser.Dispose(); browser = null; }
                    background = requestedBackground;
                }
                await EnsureBrowserAsync(token).ConfigureAwait(false);
                await gequhaiRequests.WaitAsync(token).ConfigureAwait(false);
                await browser.NavigateAsync(current, token).ConfigureAwait(false);
                if (visible) await browser.BringToFrontAsync(token).ConfigureAwait(false);
            }
            finally { operation.Release(); }
        }
        public Task<SearchResult> SearchAsync(string keyword, CancellationToken token)
        { return SearchAsync(keyword, null, false, token); }

        internal async Task<SearchResult> SearchAsync(string keyword, bool? requestedBackground, bool refresh, CancellationToken token)
        {
            string query = CleanQuery(keyword);
            if (query.Length == 0) throw new ArgumentException(I18n.T("Enter a song title, artist, or part of a keyword."));
            if (query.Length > 50) throw new ArgumentException(I18n.T("The website supports up to 50 characters per search. Shorten the keyword."));
            SearchCollector collector = new SearchCollector(query);
            bool entered = false;
            try
            {
                token.ThrowIfCancellationRequested();
                if (disposed) throw new ObjectDisposedException("MusicService");
                SearchResult cached;
                if (!refresh && memoryCache.TrySearch(query, out cached))
                {
                    cached.Notice = I18n.T("Recent search results: {0} songs. Use Refresh results to check the website again.", cached.Items.Count);
                    SearchCollector.Publish(SearchProgressChanged, cached);
                    return cached;
                }
                await operation.WaitAsync(token).ConfigureAwait(false);
                entered = true;
                if (!refresh && memoryCache.TrySearch(query, out cached))
                {
                    cached.Notice = I18n.T("Recent search results: {0} songs. Use Refresh results to check the website again.", cached.Items.Count);
                    SearchCollector.Publish(SearchProgressChanged, cached);
                    return cached;
                }
                if (refresh)
                {
                    // WebView2 may keep pooled connections to the old proxy route after Windows settings change.
                    refreshingGequhai = true;
                    memoryCache.InvalidateSearch(query);
                }
                if (refresh || requestedBackground.HasValue && background != requestedBackground.Value)
                {
                    if (browser != null) browser.Dispose();
                    browser = null;
                    if (requestedBackground.HasValue) background = requestedBackground.Value;
                }
                await gequhaiRequests.WaitAsync(token).ConfigureAwait(false);
                SearchResult collected = await collector.CollectAsync(async ct =>
                {
                    return await ObserveSearchSourceAsync(sourceToken => ReadGequhaiFirstPageAsync(query, sourceToken), ct).ConfigureAwait(false);
                }, async (url, ct) =>
                {
                    return await ObserveSearchSourceAsync<SearchResult>(async sourceToken =>
                    {
                        var state = await ReadPaginationAsync(url, query, sourceToken).ConfigureAwait(false);
                        return ReadResults(state, query);
                    }, ct).ConfigureAwait(false);
                }, SearchProgressChanged, token).ConfigureAwait(false);
                memoryCache.PutSearch(query, collected);
                searchSnapshots.Remember(query, collected);
                return searchSnapshots.UseLastCompleteResult(query, collected);
            }
            catch (OperationCanceledException) { return collector.Partial(true, "", SearchProgressChanged); }
            catch (Exception error)
            {
                gequhaiRequests.Observe(error);
                SearchResult failure = collector.Partial(false, error.Message, SearchProgressChanged);
                return entered ? searchSnapshots.UseLastCompleteResult(query, failure) : failure;
            }
            finally
            {
                if (entered)
                {
                    try { EndGequhaiSearch(); }
                    finally { operation.Release(); }
                }
            }
        }

        private async Task<SearchResult> ReadGequhaiFirstPageAsync(string query, CancellationToken token)
        {
            await EnsureBrowserAsync(token).ConfigureAwait(false);
            WriteLog(I18n.T("Searching: {0}", query));
            string target = Home + "search?s=" + Uri.EscapeDataString(query);
            if (background)
            {
                await NavigateGequhaiSearchAsync(target, token).ConfigureAwait(false);
                try
                {
                    // A loaded document with the site's search form can still use that form if
                    // the public results address has no readable table.
                    var direct = await WaitPageAsync(s => GequhaiSearchPageReady(s, target, query), 8, token, true).ConfigureAwait(false);
                    return ReadResults(direct, query);
                }
                catch (GequhaiSearchLayoutException) { }
                await gequhaiRequests.WaitAsync(token).ConfigureAwait(false);
            }
            if (!await CanReuseBrowserSearchHomeAsync(token).ConfigureAwait(false))
            {
                await NavigateGequhaiSearchAsync(Home, token).ConfigureAwait(false);
                await WaitPageAsync(s => IsGequhaiHttpsHome(Text(s, "url")) && Flag(s, "hasSearchForm"), 12, token).ConfigureAwait(false);
            }
            string script = "(()=>{const i=document.querySelector('#s-input,#s-input-line'),b=document.querySelector('#s-btn,#s-btn-line');if(!i||!b)return false;i.value=" + new JavaScriptSerializer().Serialize(query) + ";i.dispatchEvent(new Event('input',{bubbles:true}));i.dispatchEvent(new Event('change',{bubbles:true}));b.click();return true;})()";
            object submitted = await browser.EvaluateAsync(script, token).ConfigureAwait(false);
            if (!(submitted is bool) || !(bool)submitted) throw new InvalidOperationException(I18n.T("The website search controls have changed. Try again later."));
            var state = await WaitPageAsync(s => GequhaiSearchPageReady(s, target, query), 16, token).ConfigureAwait(false);
            return ReadResults(state, query);
        }

        private static bool GequhaiSearchPageReady(Dictionary<string, object> state, string target, string query)
        {
            return ExpectedSearchPage(Text(state, "url"), target, query) && Flag(state, "hasResultTable") &&
                String.Equals(CleanQuery(Text(state, "searchKey")), query, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsGequhaiHttpsHome(string url)
        {
            Uri address;
            return TrySiteUri(url, out address) && address.Scheme == Uri.UriSchemeHttps && address.AbsolutePath == "/";
        }
        private async Task<T> ObserveSearchSourceAsync<T>(Func<CancellationToken, Task<T>> request, CancellationToken token)
        {
            try { return await request(token).ConfigureAwait(false); }
            catch (Exception error) { gequhaiRequests.Observe(error); throw; }
        }
        private async Task<bool> CanReuseBrowserSearchHomeAsync(CancellationToken token)
        {
            if (!IsCanonicalSearchHome(browser.PageUrl)) return false;
            using (var readyDeadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                // Discovery can finish while the normal search form's DOM event is still running.
                // Give that existing document a bounded turn before reloading the page.
                readyDeadline.CancelAfter(950);
                try
                {
                    while (IsCanonicalSearchHome(browser.PageUrl))
                    {
                        Dictionary<string, object> page = null;
                        try { page = AsDict(await browser.EvaluateAsync(PageSnapshot, readyDeadline.Token).ConfigureAwait(false)); }
                        catch (InvalidOperationException error)
                        {
                            if (!browser.IsRunning || (error.Message.IndexOf("context", StringComparison.OrdinalIgnoreCase) < 0 &&
                                error.Message.IndexOf("navigation", StringComparison.OrdinalIgnoreCase) < 0)) throw;
                        }
                        if (page != null)
                        {
                            if (!IsCanonicalSearchHome(Text(page, "url"))) return false;
                            if (CanReuseSearchHome(page)) return true;
                            if (IsSearchDomReady(page)) return false;
                        }
                        await Task.Delay(65, readyDeadline.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException) { token.ThrowIfCancellationRequested(); }
            }
            return false;
        }

        internal static bool CanReuseSearchHome(Dictionary<string, object> page)
        {
            if (!IsCanonicalSearchHome(Text(page, "url"))) return false;
            CheckPage(page);
            return IsSearchDomReady(page) && Flag(page, "hasSearchForm");
        }

        private static bool IsSearchDomReady(Dictionary<string, object> page)
        { return Text(page, "ready") == "complete" || Flag(page, "domReady"); }

        private static bool IsCanonicalSearchHome(string value)
        {
            Uri uri;
            return Uri.TryCreate(value, UriKind.Absolute, out uri) && String.Equals(uri.AbsoluteUri, Home, StringComparison.Ordinal);
        }

        private async Task<Dictionary<string, object>> ReadPaginationAsync(string url, string query, CancellationToken token)
        {
            await gequhaiRequests.WaitAsync(token).ConfigureAwait(false);
            Uri target, current;
            bool sameOrigin = TrySiteUri(url, out target) && TrySiteUri(browser.PageUrl, out current) &&
                String.Equals(target.GetLeftPart(UriPartial.Authority), current.GetLeftPart(UriPartial.Authority), StringComparison.OrdinalIgnoreCase);
            if (sameOrigin)
            {
                string key = "__yrtSearchFetch_" + Guid.NewGuid().ToString("N");
                Dictionary<string, object> page = null;
                Exception failure = null;
                try { page = AsDict(await browser.EvaluateAsync(SearchHtmlReader.Script(url, key), token).ConfigureAwait(false)); }
                catch (Exception error) { failure = error; }
                if (token.IsCancellationRequested && browser.IsRunning)
                {
                    using (var abort = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
                        try { await browser.EvaluateAsync(SearchHtmlReader.AbortScript(key), abort.Token).ConfigureAwait(false); } catch { }
                }
                if (failure != null) System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(failure).Throw();
                token.ThrowIfCancellationRequested();
                CheckPage(page);
                int status = Convert.ToInt32(page != null && page.ContainsKey("httpStatus") ? page["httpStatus"] : 0);
                if (status < 200 || status >= 300)
                    throw new SiteAttentionException(I18n.T("The website returned HTTP {0}. Collected results were kept. Complete any normal website check, then retry.", status));
                if (!ExpectedSearchPage(Text(page, "url"), url, query) || !String.Equals(CleanQuery(Text(page, "searchKey")), query, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException(I18n.T("The website returned a different query or page. Collected results were retained."));
                if (Flag(page, "hasResultTable")) return page;
                // A normally rendered page remains available if the site moves its table to JavaScript.
                // HTTP restrictions and wrong-query redirects above never enter this fallback.
            }
            await NavigateGequhaiSearchAsync(url, token).ConfigureAwait(false);
            return await WaitPageAsync(s => ExpectedSearchPage(Text(s, "url"), url, query) && String.Equals(CleanQuery(Text(s, "searchKey")), query, StringComparison.OrdinalIgnoreCase), 100, token).ConfigureAwait(false);
        }
        public async Task<SearchResult> LoadPageAsync(string url, CancellationToken token)
        {
            Uri target;
            if (!TrySiteUri(url, out target) || target.AbsolutePath.TrimEnd('/') != "/search") throw new ArgumentException(I18n.T("This address is not a search-results page provided by the website."));
            await operation.WaitAsync(token).ConfigureAwait(false);
            try
            {
                await gequhaiRequests.WaitAsync(token).ConfigureAwait(false);
                await EnsureBrowserAsync(token).ConfigureAwait(false);
                await NavigateGequhaiSearchAsync(url, token).ConfigureAwait(false);
                var state = await WaitPageAsync(s => SamePage(Text(s, "url"), url), 100, token).ConfigureAwait(false);
                return ReadResults(state, Text(state, "searchKey"));
            }
            catch (Exception error) { gequhaiRequests.Observe(error); throw; }
            finally
            {
                try { EndGequhaiSearch(); }
                finally { operation.Release(); }
            }
        }
        public async Task DownloadAsync(IList<MusicItem> items, string outputDirectory, CancellationToken token)
        {
            if (items == null || items.Count == 0) throw new ArgumentException(I18n.T("Select the songs to download."));
            if (String.IsNullOrWhiteSpace(outputDirectory)) throw new ArgumentException(I18n.T("Choose a download folder first."));
            string output = Path.GetFullPath(outputDirectory);
            MusicItem[] selected = items.ToArray();
            try
            {
                Directory.CreateDirectory(output);
                for (int index = 0; index < selected.Length; index++)
                {
                    MusicItem item = selected[index];
                    token.ThrowIfCancellationRequested();
                    lock (progressSync)
                    {
                        progressItem = item; progressIndex = index + 1; progressCount = selected.Length;
                        progressStarted = DateTime.UtcNow; progressSent = DateTime.MinValue;
                        attemptId = Guid.NewGuid().ToString("N");
                        item.ReceivedBytes = item.TotalBytes = 0; item.ProgressPercent = null;
                        item.BytesPerSecond = 0; item.ProgressText = I18n.T("Preparing");
                    }
                    string manual = null;
                    try { await DownloadOneAsync(item, output, token).ConfigureAwait(false); }
                    catch (OperationCanceledException) { Change(item, "Cancelled", I18n.T("This download was cancelled.")); throw; }
                    catch (SiteAttentionException ex) { Change(item, "Action required", ex.Message); manual = ex.Message; }
                    catch (Exception ex) { Change(item, "Failed", ex.Message); WriteLog(I18n.T("{0}: {1}", item.Title, ex.Message)); }
                    finally { lock (progressSync) { progressItem = null; attemptId = null; } }
                    if (manual != null) throw new InvalidOperationException(manual);
                    if (index + 1 < selected.Length && AudioSources.IsGequhai(item)) await Task.Delay(1200, token).ConfigureAwait(false);
                }
            }
            finally { }
        }
        public async Task<string> GetPreviewUrlAsync(MusicItem item, CancellationToken token)
        {
            PreviewResolution resolved = await GetPreviewResolutionAsync(item, token).ConfigureAwait(false);
            lastPreviewWasCached = resolved.WasCached;
            return resolved.Url;
        }
        public async Task<PreviewResolution> GetPreviewResolutionAsync(MusicItem item, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (disposed) throw new ObjectDisposedException("MusicService");
            if (item == null) throw new ArgumentNullException("item");
            if (AudioSources.IsYouTube(item))
            {
                NormalizeYouTubeItem(item);
                YouTubeAudioDescriptor media = await youtube.ResolveAsync(item, token).ConfigureAwait(false);
                RememberTrackArtwork(item, item.ArtworkUrl);
                if (media.DurationSeconds > 0) item.DurationSeconds = media.DurationSeconds;
                return new PreviewResolution { Url = media.Url, WasCached = false, YouTube = media };
            }
            if (AudioSources.IsDirect(item)) return new PreviewResolution { Url = AudioSources.PublicAudioUri(item.SourcePage).AbsoluteUri, WasCached = false };
            string id, source;
            if (!SearchCollector.TrySongUrl(item.SourcePage, out id, out source)) throw new InvalidDataException(I18n.T("This song has no valid source page. Search again."));
            string recent;
            if (memoryCache.TryPreview(source, out recent)) return new PreviewResolution { Url = recent, WasCached = true };
            await operation.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (memoryCache.TryPreview(source, out recent)) return new PreviewResolution { Url = recent, WasCached = true };
                await EnsureBrowserAsync(token).ConfigureAwait(false);
                string resolved = await ResolvePreviewUrlAsync(item, token).ConfigureAwait(false);
                memoryCache.PutPreview(source, resolved);
                return new PreviewResolution { Url = resolved, WasCached = false };
            }
            finally { operation.Release(); }
        }
        public void InvalidateSearch(string keyword) { memoryCache.InvalidateSearch(CleanQuery(keyword)); }
        public void InvalidatePreviewUrl(MusicItem item)
        {
            if (AudioSources.IsYouTube(item)) { NormalizeYouTubeItem(item); youtube.Invalidate(item); return; }
            string id, source;
            if (item != null && SearchCollector.TrySongUrl(item.SourcePage, out id, out source)) memoryCache.InvalidatePreview(source);
        }
        private async Task<string> ResolvePreviewUrlAsync(MusicItem item, CancellationToken token,
            string expectedSongId = null, string canonicalSource = null)
        {
            return await gequhaiRequests.ExecutePreviewAsync(
                ct => ResolvePreviewUrlOnceAsync(item, ct, expectedSongId, canonicalSource), token).ConfigureAwait(false);
        }
        private async Task<string> ResolvePreviewUrlOnceAsync(MusicItem item, CancellationToken token,
            string expectedSongId, string canonicalSource)
        {
            Uri source;
            if (item == null || !TrySiteUri(item.SourcePage, out source) || !System.Text.RegularExpressions.Regex.IsMatch(source.AbsolutePath, @"^/play/\d+/?$"))
                throw new InvalidDataException(I18n.T("This song has no valid source page. Search again."));
            string songPageAddress = canonicalSource ?? item.SourcePage;
            await browser.NavigateAsync(songPageAddress, token).ConfigureAwait(false);
            var songPage = await WaitPageAsync(s => (expectedSongId == null
                ? SamePage(Text(s, "url"), item.SourcePage)
                : GequhaiPlayerScripts.IsExpectedPage(Text(s, "url"), expectedSongId)) && Flag(s, "hasDownload"), 60, token).ConfigureAwait(false);
            Uri openedPage;
            if (Uri.TryCreate(Text(songPage, "url"), UriKind.Absolute, out openedPage) && openedPage.Scheme == Uri.UriSchemeHttps)
                RememberTrackArtwork(item, Text(songPage, "artwork"));
            const string click = "(()=>{const b=document.querySelector('#btn-download-mp3');if(!b)return false;b.click();return true;})()";
            object opened = await browser.EvaluateAsync(expectedSongId == null ? click :
                GequhaiPlayerScripts.OnSongPage(expectedSongId, click), token).ConfigureAwait(false);
            if (!(opened is bool) || !(bool)opened) throw new InvalidDataException(I18n.T("The website preview controls have changed. Collected search results were kept."));
            string media = await WaitQualityAsync(token, expectedSongId).ConfigureAwait(false);
            Uri mediaUri;
            if (!Uri.TryCreate(media, UriKind.Absolute, out mediaUri) || (mediaUri.Scheme != "https" && mediaUri.Scheme != "http") || !String.IsNullOrEmpty(mediaUri.UserInfo))
                throw new InvalidDataException(I18n.T("The website did not provide a direct preview download link."));
            return media;
        }
        private async Task LegacyDownloadOneAsync(MusicItem item, string output, CancellationToken token)
        {
            if (AudioSources.IsYouTube(item)) { await DownloadYouTubeAsync(item, output, token).ConfigureAwait(false); return; }
            if (AudioSources.IsDirect(item))
            {
                Change(item, "Downloading", I18n.T("Downloading the selected audio."));
                item.FilePath = await DirectAudioDownload.SaveAsync(item, output, token, delegate(long received, long total) { OnDirectProgress(item, received, total, token); }).ConfigureAwait(false);
                Change(item, "Completed", I18n.T("Saved: {0}", item.FilePath));
                WriteLog(I18n.T("Saved: {0}", item.FilePath));
                return;
            }
            Uri source;
            if (item == null || !TrySiteUri(item.SourcePage, out source) || !System.Text.RegularExpressions.Regex.IsMatch(source.AbsolutePath, @"^/play/\d+/?$"))
                throw new InvalidDataException(I18n.T("This song has no valid source page. Search again."));
            string existingReason;
            if (!String.IsNullOrWhiteSpace(item.FilePath) && File.Exists(item.FilePath) && item.State == "Completed" && String.Equals(Path.GetDirectoryName(Path.GetFullPath(item.FilePath)).TrimEnd(Path.DirectorySeparatorChar), output.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) && SongTools.IsMp3(item.FilePath, out existingReason))
            {
                Change(item, "Completed", I18n.T("The file is already in this folder. Double-click to show its location.")); return;
            }
            Change(item, "Checking source", I18n.T("Checking the selected song's preview MP3."));
            string media = await ResolvePreviewUrlAsync(item, token).ConfigureAwait(false);
            Change(item, "Downloading", I18n.T("Downloading the preview MP3."));
            string incoming = Path.Combine(dataDir, "incoming");
            ChromeDownload download = null;
            string capturedAttempt; lock (progressSync) capturedAttempt = attemptId;
            Action<ChromeDownloadProgress> onProgress = update => OnChromeProgress(update, item, capturedAttempt, token);
            browser.DownloadProgress += onProgress;
            try
            {
                download = await browser.DownloadAsync(media, incoming, token).ConfigureAwait(false);
                token.ThrowIfCancellationRequested();
                Change(item, "Verifying", I18n.T("Transfer complete. Checking the audio and saving the file."));
                string reason;
                if (!SongTools.IsMp3(download.FullPath, out reason)) throw new InvalidDataException(I18n.T("The downloaded file is not a valid MP3: {0}", reason));
                token.ThrowIfCancellationRequested();
                item.FilePath = SongTools.MoveToMusic(download.FullPath, output, item.Title, item.Artist);
                Change(item, "Completed", I18n.T("Saved: {0}", item.FilePath));
                WriteLog(I18n.T("Saved: {0}", item.FilePath));
            }
            finally
            {
                browser.DownloadProgress -= onProgress;
                if (download != null && File.Exists(download.FullPath))
                {
                    string path = Path.GetFullPath(download.FullPath), prefix = Path.GetFullPath(incoming).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                    if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) try { File.Delete(path); } catch (IOException) { }
                }
            }
        }
        private sealed class GequhaiSearchLayoutException : Exception { }

        private async Task<Dictionary<string, object>> WaitPageAsync(Func<Dictionary<string, object>, bool> ready, int seconds,
            CancellationToken token, bool allowSearchFormFallback = false)
        {
            bool receivedSiteDocument = false;
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(seconds));
                try
                {
                    while (true)
                    {
                        deadline.Token.ThrowIfCancellationRequested();
                        Dictionary<string, object> page = null;
                        try { page = AsDict(await browser.EvaluateAsync(PageSnapshot, deadline.Token).ConfigureAwait(false)); }
                        catch (InvalidOperationException ex)
                        {
                            if (!browser.IsRunning) throw new SiteAttentionException(I18n.T("The background browser has closed. Retry the search or download."));
                            if (ex.Message.IndexOf("context", StringComparison.OrdinalIgnoreCase) < 0 && ex.Message.IndexOf("navigation", StringComparison.OrdinalIgnoreCase) < 0) throw;
                        }
                        if (page != null)
                        {
                            CheckPage(page);
                            if (IsSearchDomReady(page))
                            {
                                if (ready(page)) return page;
                                if (allowSearchFormFallback && IsSiteUrl(Text(page, "url")) && Flag(page, "hasSearchForm"))
                                    receivedSiteDocument = true;
                            }
                        }
                        await Task.Delay(150, deadline.Token).ConfigureAwait(false);
                    }
                }
                catch (OperationCanceledException)
                {
                    token.ThrowIfCancellationRequested();
                    if (!deadline.IsCancellationRequested) throw;
                }
            }
            token.ThrowIfCancellationRequested();
            if (receivedSiteDocument) throw new GequhaiSearchLayoutException();
            throw new SiteAttentionException(I18n.T("The website is not responding. Retry, or use Help > Open verification browser to check it before searching again."));
        }
        private async Task<string> WaitQualityAsync(CancellationToken token, string expectedSongId = null)
        {
            string readQuality = expectedSongId == null ? QualitySnapshot :
                GequhaiPlayerScripts.OnSongPage(expectedSongId, QualitySnapshot);
            DateTime deadline = DateTime.UtcNow.AddSeconds(35);
            while (DateTime.UtcNow < deadline)
            {
                var state = AsDict(await browser.EvaluateAsync(PageSnapshot, token).ConfigureAwait(false));
                CheckPage(state);
                var quality = AsDict(await browser.EvaluateAsync(readQuality, token).ConfigureAwait(false));
                if (expectedSongId != null && quality == null)
                    throw new InvalidDataException(I18n.T("This song has no valid source page. Search again."));
                if (Flag(quality, "found") && !String.IsNullOrWhiteSpace(Text(quality, "url"))) return Text(quality, "url");
                await Task.Delay(150, token).ConfigureAwait(false);
            }
            throw new InvalidDataException(I18n.T("This song currently has no available public preview MP3 link."));
        }
        private SearchResult ReadResults(Dictionary<string, object> state, string query)
        {
            if (state.ContainsKey("hasResultTable") && !Flag(state, "hasResultTable"))
                throw new InvalidDataException(I18n.T("The website result table could not be confirmed. Search completion was not assumed."));
            var items = new List<MusicItem>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            Uri resultPage;
            bool secureArtworkSource = TrySiteUri(Text(state, "url"), out resultPage) && resultPage.Scheme == Uri.UriSchemeHttps;
            foreach (object entry in Values(state, "rows"))
            {
                var row = AsDict(entry); string url = Text(row, "url"); Uri uri;
                if (TrySiteUri(url, out uri) && System.Text.RegularExpressions.Regex.IsMatch(uri.AbsolutePath, @"^/play/\d+/?$") && seen.Add(uri.AbsoluteUri))
                {
                    var item = new MusicItem { Title = Text(row, "title"), Artist = Text(row, "artist"), SourcePage = uri.AbsoluteUri, State = "Not downloaded", Detail = I18n.T("Click Download to check and save the preview MP3."), FilePath = "" };
                    if (secureArtworkSource) item.ArtworkUrl = TrackArtworkSource.Address(item, Text(row, "artwork"));
                    items.Add(item);
                }
            }
            var pages = new List<SearchPage>();
            foreach (object entry in Values(state, "pages"))
            {
                var row = AsDict(entry); Uri uri; string url = Text(row, "url");
                if (TrySiteUri(url, out uri) && uri.AbsolutePath.TrimEnd('/') == "/search" && !pages.Any(p => p.Url == uri.AbsoluteUri)) pages.Add(new SearchPage { Label = Text(row, "label"), Url = uri.AbsoluteUri });
            }
            WriteLog(I18n.T("Search '{0}': {1} songs on this page, ready for selection. No songs have been downloaded.", query, items.Count));
            return new SearchResult { Items = items, Pages = pages, QueryUsed = query, SourceUrl = Text(state, "url"), IsComplete = false, PagesVisited = 1, PagesDiscovered = 1, Error = "", Notice = items.Count == 0 ? I18n.T("No matching songs were found. Try an artist name or a shorter keyword.") : I18n.T("{0} songs on this page. Select the ones to download.", items.Count) };
        }
        private static void CheckPage(Dictionary<string, object> page)
        {
            if (page == null) return;
            string text = Text(page, "text");
            // A visible dialog can occur after the first 14k body characters.
            // Read the panel separately without persisting raw page/response content.
            var attentionText = new StringBuilder();
            foreach (object panel in Values(page, "attentionPanels"))
                if (panel != null) attentionText.AppendLine(panel.ToString());
            attentionText.Append(text);
            CheckAttentionText(attentionText.ToString());
            string url = Text(page, "url");
            if (url == "about:blank" || String.IsNullOrEmpty(url)) return;
            if (!IsSiteUrl(url)) throw new SiteAttentionException(I18n.T("A normal Gequhai page is not loaded. Check the connection or use Help > Open verification browser, then retry."));
        }
        private static void CheckAttentionText(string text)
        {
            GequhaiAttentionKind kind; string marker; int? seconds;
            if (GequhaiAttentionParser.TryRead(text, out kind, out marker, out seconds))
            {
                string message = kind == GequhaiAttentionKind.RateLimited
                    ? seconds.HasValue ? I18n.T("The website asks you to wait {0} seconds before trying this song again.", seconds.Value)
                        : I18n.T("The website is limiting preview requests. Try again later.")
                    : I18n.T("The website displays '{0}'. Use Help > Open verification browser, complete the normal website check, then retry.", marker);
                throw new SiteAttentionException(message, kind, seconds);
            }
        }
        private static string HistorySourcePage(MusicItem item)
        {
            if (!AudioSources.IsDirect(item)) return item.SourcePage;
            Uri uri; return Uri.TryCreate(item.SourcePage, UriKind.Absolute, out uri) ? uri.GetLeftPart(UriPartial.Path) : "";
        }
        private void Change(MusicItem item, string state, string detail)
        {
            if (state == "Downloading" && item.State != "Downloading")
            {
                // Average transfer speed starts here; source-page checks are excluded.
                lock (progressSync) { progressStarted = DateTime.UtcNow; progressSent = DateTime.MinValue; }
            }
            item.State = state; item.Detail = detail;
            bool terminal = state == "Completed" || state == "Failed" || state == "Cancelled" || state == "Action required";
            if (state == "Completed") { item.ProgressPercent = 100; item.ProgressText = "100%"; }
            else if (state != "Downloading") { item.ProgressPercent = null; item.ProgressText = I18n.T(state); }
            var handler = ItemChanged; if (handler != null) handler(item);
            EmitStage(item, state);
            if (terminal)
            {
                string id; lock (progressSync) id = attemptId;
                try { history.Add(new DownloadRecord { Id = id ?? Guid.NewGuid().ToString("N"), Title = item.Title, Artist = item.Artist, SourcePage = HistorySourcePage(item), State = state, Detail = detail, FilePath = item.FilePath, UpdatedAt = DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("o") }); }
                catch (Exception historyError) { if (!(historyError is IOException) && !(historyError is UnauthorizedAccessException)) throw; WriteLog(I18n.T("The music result was preserved, but download history could not be saved: {0}", historyError.Message)); }
            }
            try
            {
                string line = new JavaScriptSerializer().Serialize(new { time = Now(), title = item.Title, artist = item.Artist, page = HistorySourcePage(item), state = state, detail = detail, file = item.FilePath });
                lock (logLock) File.AppendAllText(Path.Combine(dataDir, "downloads.jsonl"), line + Environment.NewLine, Encoding.UTF8);
            }
            catch (IOException) { }
        }
        private void OnDirectProgress(MusicItem item, long received, long total, CancellationToken token)
        {
            MusicProgress update;
            lock (progressSync)
            {
                if (token.IsCancellationRequested || !Object.ReferenceEquals(progressItem, item) || item.State != "Downloading") return;
                received = Math.Max(0, received); total = Math.Max(0, total);
                DateTime now = DateTime.UtcNow;
                if (received == 0) progressStarted = now;
                if (received > 0 && item.ReceivedBytes > 0 && received != total &&
                    (now - progressSent).TotalMilliseconds < 120) return;
                progressSent = now;
                item.ReceivedBytes = received; item.TotalBytes = total;
                item.BytesPerSecond = received / Math.Max(0.001, (now - progressStarted).TotalSeconds);
                item.ProgressPercent = total > 0 ? (double?)Math.Min(100, 100.0 * received / total) : null;
                item.ProgressText = item.ProgressPercent.HasValue ? item.ProgressPercent.Value.ToString("0") + "%" : I18n.T("Downloading");
                update = new MusicProgress { Title = item.Title, ReceivedBytes = received, TotalBytes = total, BytesPerSecond = item.BytesPerSecond, Percent = item.ProgressPercent, Index = progressIndex, Count = progressCount, Stage = "Downloading" };
            }
            var changed = ItemChanged; if (changed != null) changed(item);
            var progress = ProgressChanged; if (progress != null) progress(update);
        }
        private void OnChromeProgress(ChromeDownloadProgress update, MusicItem expectedItem, string expectedAttempt, CancellationToken token)
        {
            MusicProgress snapshot = null;
            lock (progressSync)
            {
                MusicItem item = progressItem;
                if (item == null || item.State != "Downloading" || !Object.ReferenceEquals(item, expectedItem) || attemptId != expectedAttempt || token.IsCancellationRequested) return;
                DateTime now = DateTime.UtcNow;
                item.ReceivedBytes = Math.Max(0, update.ReceivedBytes);
                item.TotalBytes = Math.Max(0, update.TotalBytes);
                item.BytesPerSecond = item.ReceivedBytes / Math.Max(0.1, (now - progressStarted).TotalSeconds);
                item.ProgressPercent = item.TotalBytes > 0 ? (double?)Math.Min(99, item.ReceivedBytes * 100.0 / item.TotalBytes) : null;
                item.ProgressText = item.ProgressPercent.HasValue ? item.ProgressPercent.Value.ToString("0") + "%" : I18n.T("Downloaded {0} MB", (item.ReceivedBytes / 1048576.0).ToString("0.0"));
                if ((now - progressSent).TotalMilliseconds < 200 && update.State == "inProgress") return;
                progressSent = now;
                snapshot = Snapshot(item, "Downloading");
            }
            var handler = ProgressChanged; if (handler != null) handler(snapshot);
        }
        private void EmitStage(MusicItem item, string stage)
        {
            MusicProgress snapshot;
            lock (progressSync) snapshot = Snapshot(item, stage);
            var handler = ProgressChanged; if (handler != null) handler(snapshot);
        }
        private MusicProgress Snapshot(MusicItem item, string stage)
        {
            return new MusicProgress { Title = item.Title, ReceivedBytes = item.ReceivedBytes, TotalBytes = item.TotalBytes, BytesPerSecond = item.BytesPerSecond, Percent = item.ProgressPercent, Index = progressIndex, Count = progressCount, Stage = stage };
        }
        private void WriteLog(string message)
        {
            string line = Now() + "  " + message;
            var handler = Log; if (handler != null) handler(line);
            try { lock (logLock) File.AppendAllText(Path.Combine(dataDir, "run.log"), line + Environment.NewLine, Encoding.UTF8); } catch (IOException) { }
        }
        private static string Now() { return DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss zzz"); }
        private static string CleanQuery(string value) { return System.Text.RegularExpressions.Regex.Replace((value ?? "").Normalize(NormalizationForm.FormKC).Replace("%", "").Trim(), @"\s+", " "); }
        private static bool TrySiteUri(string value, out Uri uri) { return Uri.TryCreate(value, UriKind.Absolute, out uri) && (uri.Scheme == "https" || uri.Scheme == "http") && uri.IsDefaultPort && String.IsNullOrEmpty(uri.UserInfo) && (uri.Host == "www.gequhai.com" || uri.Host == "gequhai.com"); }
        private static bool ExpectedSearchPage(string actual, string expected, string query)
        {
            string first, second; long a, b;
            return SearchCollector.TrySearchUrl(actual, query, out first, out a) && SearchCollector.TrySearchUrl(expected, query, out second, out b) && first == second;
        }
        private static bool IsSiteUrl(string value) { Uri uri; return TrySiteUri(value, out uri); }
        private static bool SamePage(string a, string b)
        {
            Uri first, second;
            return TrySiteUri(a, out first) && TrySiteUri(b, out second) && String.Equals(Uri.UnescapeDataString(first.PathAndQuery).Replace('+', ' '), Uri.UnescapeDataString(second.PathAndQuery).Replace('+', ' '), StringComparison.OrdinalIgnoreCase);
        }
        private static Dictionary<string, object> AsDict(object value) { return value as Dictionary<string, object>; }
        private static string Text(Dictionary<string, object> d, string key) { object value; return d != null && d.TryGetValue(key, out value) && value != null ? value.ToString() : ""; }
        private static bool Flag(Dictionary<string, object> d, string key) { object value; return d != null && d.TryGetValue(key, out value) && value is bool && (bool)value; }
        private static IEnumerable Values(Dictionary<string, object> d, string key) { object value; return d != null && d.TryGetValue(key, out value) && value is IEnumerable ? (IEnumerable)value : new object[0]; }
        public void Dispose() { if (disposed) return; disposed = true; youtube.Dispose(); if (browser != null) browser.Dispose(); }
        internal sealed class SiteAttentionException : GequhaiSiteAttentionException
        {
            public SiteAttentionException(string message) : base(message, GequhaiAttentionKind.Other, null) { }
            public SiteAttentionException(string message, GequhaiAttentionKind kind, int? seconds) : base(message, kind, seconds) { }
        }

        // The website DOM labels, source text, and access-check markers below remain in their original language.
        private const string PageSnapshot = @"(()=>{
" + TrackArtworkSource.GeQuHaiArtworkScript + @"
const searchInput=document.querySelector('#s-input,#s-input-line'),searchButton=document.querySelector('#s-btn,#s-btn-line');
return {url:location.href,path:location.pathname,title:document.title,ready:document.readyState,
domReady:document.readyState==='complete'||((performance.getEntriesByType('navigation')[0]||{}).domContentLoadedEventEnd||0)>0,
text:(document.body?document.body.innerText:'').slice(0,14000),
attentionPanels:[...document.querySelectorAll('.jconfirm-content,.jconfirm-content-pane,[role=""alert""],.alert')].filter(e=>e.getClientRects().length&&getComputedStyle(e).visibility!=='hidden'&&getComputedStyle(e).display!=='none').slice(0,8).map(e=>e.innerText.slice(0,2000)),
hasInput:!!searchInput,hasSearchForm:!!(searchInput&&searchButton&&!searchInput.disabled&&!searchButton.disabled),
hasResultTable:!!document.querySelector('table tbody'),hasDownload:!!document.querySelector('#btn-download-mp3'),
artwork:songArtwork(document,location.href),searchKey:(document.querySelector('#s-input-line')||{}).value||'',
rows:[...document.querySelectorAll('table tbody tr')].map(tr=>{const a=[...tr.querySelectorAll('a[href^=""/play/""]')].find(link=>link.textContent.trim()),td=tr.querySelectorAll('td');return a?{title:a.textContent.trim(),artist:td.length>=3?td[2].textContent.trim():'',url:a.href,artwork:rowArtwork(tr,a,location.href)}:null}).filter(Boolean),
pages:[...document.querySelectorAll('.pagination a[href],a.page-link[href],a[rel=""next""][href],a[rel=""prev""][href]')].filter(a=>!a.closest('.disabled')&&a.getAttribute('aria-disabled')!=='true').map(a=>({label:a.textContent.trim()||a.getAttribute('aria-label')||'More',url:a.href}))};
})()";
        private const string QualitySnapshot = @"(()=>{const toggle=document.querySelector('#dl-toggle'),collapse=document.querySelector('#dl-collapse');if(toggle&&collapse&&!collapse.classList.contains('open'))toggle.click();const a=[...document.querySelectorAll('.dl-btn-lq')].find(x=>/试听音质|标准品质\s*MP3/i.test(x.textContent));if(!a||!a.getClientRects().length)return {found:false};const href=a.getAttribute('href'),url=href&&/^https?:/i.test(href)?a.href:(typeof window.mp3_url==='string'?window.mp3_url:'');return {found:true,url:url,label:a.textContent.trim()};})()";
    }
}
