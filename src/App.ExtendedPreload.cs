// YRT-GPT. Optional preparation keeps source limits and foreground playback distinct.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private ExperimentalLyricsClient preloadLyricsClient;
        private CancellationTokenSource preloadLyricsCancellation;
        private readonly HashSet<string> preparedLyrics = new HashSet<string>(StringComparer.Ordinal);
        private readonly HashSet<string> pausedLyricsProviders = new HashSet<string>(StringComparer.Ordinal);
        private string preloadLyricsIdentity;
        private Task<ExperimentalLyricsResult> preloadLyricsTask;
        private MusicItem[] preloadLyricsQueue = new MusicItem[0];
        private bool preloadLyricsRunning;
        private static bool IsExtendedLoading(string value) { return NormalizeCachePrefetchMode(value) == "Extended preloading"; }

        private void ChangeLoadingMode(string mode)
        {
            mode = NormalizeCachePrefetchMode(mode);
            if (mode == cachePrefetchMode || closing || busy || audioCacheSettingsOpen) return;
            string previous = cachePrefetchMode;
            cachePrefetchMode = mode;
            if (!SaveSettings())
            {
                cachePrefetchMode = previous;
                ShowSettingsSaveError();
                return;
            }
            ResumeAudioPrefetch();
            if (SettingsPageVisible) RebuildSettingsPage();
            QueueAudioPrefetch();
            results.Invalidate();
        }

        private void UpdateExtendedPreload(MusicItem[] tracks)
        {
            preloadLyricsQueue = tracks;
            RefreshExtendedArtwork();
        }

        private void CancelExtendedLyrics()
        {
            if (preloadLyricsCancellation != null) preloadLyricsCancellation.Cancel();
        }

        private Task<ExperimentalLyricsResult> GetActiveLyricsPrefetch(MusicItem item)
        {
            string key = item == null ? null : ExperimentalLyricsCache.Identity(item);
            return key != null && key == preloadLyricsIdentity ? preloadLyricsTask : null;
        }

        private async void RunExtendedLyrics()
        {
            if (preloadLyricsRunning || closing || audioPrefetchPaused || String.IsNullOrWhiteSpace(audioCacheRoot) || !IsExtendedLoading(cachePrefetchMode)) return;
            preloadLyricsRunning = true;
            var pending = new CancellationTokenSource();
            preloadLyricsCancellation = pending;
            try
            {
                while (!closing && IsExtendedLoading(cachePrefetchMode))
                {
                    if (pending.IsCancellationRequested || openingPreview || busy || audioCacheSettingsOpen) break;
                    MusicItem item = null;
                    string key = null;
                    foreach (MusicItem candidate in preloadLyricsQueue)
                    {
                        // gequhai lyrics are read from the page already used to resolve its audio.
                        if (!AudioSources.IsYouTube(candidate) || pausedLyricsProviders.Contains("youtube")) continue;
                        string identity = ExperimentalLyricsCache.Identity(candidate);
                        if (identity == null || preparedLyrics.Contains(identity)) continue;
                        item = candidate;
                        key = identity;
                        break;
                    }
                    if (item == null) break;
                    if (preparedLyrics.Count >= 2048) preparedLyrics.Clear();
                    preparedLyrics.Add(key);
                    if (preloadLyricsClient == null) preloadLyricsClient = service.CreateLyricsDownloadClient();
                    preloadLyricsIdentity = key;
                    preloadLyricsTask = preloadLyricsClient.FetchAsync(item, audioCacheRoot, pending.Token);
                    ExperimentalLyricsResult result = await preloadLyricsTask;
                    if (result.Status == ExperimentalLyricsStatus.Unavailable) pausedLyricsProviders.Add("youtube");
                    preloadLyricsTask = null;
                    preloadLyricsIdentity = null;
                    await Task.Delay(750, pending.Token);
                }
            }
            catch (OperationCanceledException) { if (preloadLyricsIdentity != null) preparedLyrics.Remove(preloadLyricsIdentity); }
            catch (Exception) { pausedLyricsProviders.Add("youtube"); }
            finally
            {
                bool wasCancelled = pending.IsCancellationRequested;
                preloadLyricsIdentity = null;
                preloadLyricsTask = null;
                preloadLyricsRunning = false;
                preloadLyricsCancellation = null;
                pending.Dispose();
                // The mode can be restored before the old request has observed cancellation.
                if (!closing && !audioPrefetchPaused && IsExtendedLoading(cachePrefetchMode) && wasCancelled)
                    RunExtendedLyrics();
            }
        }

        private void DisposeExtendedPreload()
        {
            service.PlaybackLyricsCacheRoot = null;
            CancelExtendedLyrics();
            CancelExtendedArtwork();
            if (preloadLyricsClient != null) { preloadLyricsClient.Dispose(); preloadLyricsClient = null; }
        }

        private void QueueViewportArtwork()
        {
            if (!closing && !trackArtworkDisposed && !viewportArtworkTimer.Enabled)
                viewportArtworkTimer.Start();
        }

        private void FillArtworkPreload()
        {
            if (closing || trackArtworkDisposed) return;
            bool extended = IsExtendedLoading(cachePrefetchMode);
            bool visibleSearch = results.Visible && libraryPage == "Search";
            int limit = visibleSearch ? VisibleSearchArtworkProcesses :
                extended ? ExtendedArtworkProcesses : StandardArtworkRequests;
            if (results.Visible && DisplayedItems.Count != 0)
            {
                IList<MusicItem> rows = DisplayedItems;
                int start = Math.Max(0, results.FirstDisplayedScrollingRowIndex);
                int visibleEnd = Math.Min(rows.Count, start + Math.Max(1, results.DisplayedRowCount(false)));
                if (visibleSearch && rowArtworkLoading == 0) searchArtworkFirstRow = start;
                for (int index = start; index < visibleEnd; index++)
                {
                    MusicItem item = rows[index];
                    if (rowArtworkLoading < limit) GetTrackArtworkCore(item, false, true, visibleSearch);
                    if (visibleSearch) LoadVisibleArtworkMetadata(item);
                }
                if (extended)
                    for (int index = visibleEnd; index < Math.Min(rows.Count, visibleEnd + 8) &&
                        rowArtworkLoading < limit; index++)
                        FindTrackArtwork(rows[index], false);
            }
            if (!extended) return;
            foreach (MusicItem item in preloadLyricsQueue.Take(35))
            {
                if (rowArtworkLoading >= limit) break;
                FindTrackArtwork(item, false);
            }
        }

        private void RefreshExtendedArtwork()
        {
            if (closing || !IsExtendedLoading(cachePrefetchMode)) CancelExtendedArtwork();
            QueueViewportArtwork();
        }

        private void RefreshExtendedPreload()
        {
            RefreshExtendedArtwork();
            if (closing || audioPrefetchPaused || !IsExtendedLoading(cachePrefetchMode)) CancelExtendedLyrics();
            else if (!preloadLyricsRunning) RunExtendedLyrics();
        }
    }
}
