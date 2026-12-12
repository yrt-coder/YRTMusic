// YRT-GPT. Incremental YouTube results stay inside the native application.
using System;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private const int YouTubeBatchSize = 20;
        private bool youtubeHasMore, youtubeLoading;
        private bool youtubeScrollLoadQueued;
        private int youtubeLimit;
        private string youtubeQuery;
        private static string NormalizeDownloadFormat(string value)
        {
            if (String.Equals(value, "original", StringComparison.OrdinalIgnoreCase)) return "M4A";
            try { return AudioFormats.Name(AudioFormats.Parse(value)); }
            catch (ArgumentException) { return "MP3"; }
        }
        private bool IsYouTubeScrollNearEnd()
        {
            if (searchSource.SelectedIndex != 1 || busy || youtubeLoading || !youtubeHasMore || results.RowCount == 0) return false;
            try { return results.FirstDisplayedScrollingRowIndex + results.DisplayedRowCount(false) >= results.RowCount - 2; }
            catch (InvalidOperationException) { return false; }
        }
        private async Task LoadMoreYouTubeAsync()
        {
            if (busy || closing || youtubeLoading || !youtubeHasMore || searchSource.SelectedIndex != 1 || String.IsNullOrWhiteSpace(youtubeQuery)) return;
            await SearchYouTubeResultsAsync(youtubeQuery, true);
        }
        private void QueueNextYouTubeBatch()
        {
            if (libraryPage != "Search") return;
            if (youtubeScrollLoadQueued || !IsHandleCreated || closing || busy || youtubeLoading || !youtubeHasMore || searchSource.SelectedIndex != 1) return;
            youtubeScrollLoadQueued = true;
            BeginInvoke(new Action(async delegate
            {
                youtubeScrollLoadQueued = false;
                if (!closing && IsYouTubeScrollNearEnd()) await LoadMoreYouTubeAsync();
            }));
        }
        private async Task SearchYouTubeResultsAsync(string query, bool append)
        {
            if (youtubeLoading || busy || closing) return;
            youtubeLoading = true;
            int generation = ++searchGeneration;
            if (!append) { youtubeQuery = query; youtubeLimit = 0; youtubeHasMore = false; ClearSearchRows(); hasSearchResult = false; }
            int requested = Math.Min(YouTubeClient.MaximumSearchResults, youtubeLimit + YouTubeBatchSize);
            collecting = true; searchError = null; searchCancelled = false; searchCached = false;
            Action<SearchProgress> changed = progress => QueueSearchProgress(progress, generation);
            service.SearchProgressChanged += changed;
            try
            {
                await RunOperationAsync("Searching YouTube: {0}", async delegate(CancellationToken token)
                {
                    SearchResult result = await service.SearchYouTubeAsync(query, requested, token);
                    token.ThrowIfCancellationRequested();
                    if (generation != searchGeneration || closing) return;
                    AppendSearchRows(result.Items);
                    hasSearchResult = true; youtubeLimit = requested;
                    youtubeHasMore = result.Items.Count >= requested && requested < YouTubeClient.MaximumSearchResults;
                    searchComplete = !youtubeHasMore; searchCancelled = result.Cancelled;
                    pagesVisited = (result.Items.Count + YouTubeBatchSize - 1) / YouTubeBatchSize; pagesDiscovered = pagesVisited;
                    searchUpdatedUtc = result.LastUpdatedUtc;
                    SetWorkspaceStatus("Search", "YouTube: {0} results. Choose Play or Download.", false, items.Count);
                    QueueAudioPrefetch();
                }, false, query);
            }
            finally
            {
                service.SearchProgressChanged -= changed;
                collecting = false; youtubeLoading = false;
                UpdateYouTubeSearchNotice(); UpdateActions();
            }
        }
        private void UpdateYouTubeSearchNotice()
        {
            notice.Tag = "muted"; notice.ForeColor = palette.Muted;
            notice.Text = "";
            if (libraryPage == "Search" && !youtubeLoading && hasSearchResult && !String.IsNullOrWhiteSpace(youtubeQuery))
            {
                if (items.Count == 0)
                    notice.Text = I18n.T("No songs found. Try an artist or a shorter part of the title.");
                else if (youtubeLimit >= YouTubeClient.MaximumSearchResults && items.Count >= YouTubeClient.MaximumSearchResults)
                    notice.Text = I18n.T("Showing the first {0} YouTube results. Refine the keyword to find other recordings.", YouTubeClient.MaximumSearchResults);
            }
            tips.SetToolTip(notice, notice.Text);
        }
    }
}
