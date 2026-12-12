// YRT-GPT. YouTube operations run in-process UI workflows with isolated hidden helpers.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    public sealed partial class MusicService
    {
        private readonly YouTubeClient youtube = new YouTubeClient(Path.Combine(Path.GetDirectoryName(typeof(MusicService).Assembly.Location), "Components", "YouTube"));
        public string YouTubeDownloadFormat { get; set; }
        internal Func<MusicItem, AudioResponse> OpenCachedYouTubeAudio;
        private static void NormalizeYouTubeItem(MusicItem item)
        {
            string id;
            if (item == null || !AudioSources.TryYouTubeId(item.SourcePage, out id)) throw new ArgumentException("A valid YouTube source is required.");
            item.ProviderId = "youtube"; item.SourceId = id;
            if (item.SourcePage != YouTubeClient.MusicCanonical(id))
                item.SourcePage = "https://www.youtube.com/watch?v=" + id;
        }

        public async Task<SearchResult> SearchYouTubeAsync(string keyword, int limit, CancellationToken token)
        {
            if (disposed) throw new ObjectDisposedException("MusicService");
            string query = (keyword ?? "").Trim();
            if (query.Length == 0 || query.Length > 300) throw new ArgumentException(I18n.T("Enter an artist, song title, or YouTube link (up to 300 characters)."));
            var partial = new List<MusicItem>();
            try
            {
                List<MusicItem> found = await youtube.SearchAsync(query, limit, token, delegate(MusicItem item)
                {
                    partial.Add(item);
                    var handler = SearchProgressChanged;
                    if (handler != null) handler(new SearchProgress { QueryUsed = query, Items = partial.ToList(), PagesVisited = (partial.Count + 19) / 20, PagesDiscovered = (limit + 19) / 20, IsComplete = false });
                }).ConfigureAwait(false);
                return new SearchResult { Items = found, QueryUsed = query, Pages = new List<SearchPage>(),
                    PagesVisited = (found.Count + 19) / 20, PagesDiscovered = (limit + 19) / 20,
                    IsComplete = found.Count < limit, LastUpdatedUtc = DateTime.UtcNow.ToString("o") };
            }
            catch (YouTubeSourceException error)
            {
                if (error.Code != "NotYouTubeMusicSong") throw;
                throw new YouTubeSourceException(error.Code, I18n.T(error.Message));
            }
            catch (OperationCanceledException)
            { return new SearchResult { Items = partial, QueryUsed = query, Pages = new List<SearchPage>(), Cancelled = true, IsComplete = false }; }
        }

        private async Task DownloadYouTubeAsync(MusicItem item, string output, CancellationToken token)
        {
            NormalizeYouTubeItem(item);
            Change(item, "Checking source", I18n.T("Opening the full YouTube audio."));
            AudioResponse audio = OpenCachedYouTubeAudio == null ? null : OpenCachedYouTubeAudio(item);
            try
            {
                if (audio == null)
                {
                    PreviewResolution source = await GetPreviewResolutionAsync(item, token).ConfigureAwait(false);
                    audio = await AudioSources.OpenResolvedAsync(source, token).ConfigureAwait(false);
                }
                Change(item, "Downloading", I18n.T("Saving the full audio. MP3 conversion does not increase source quality."));
                item.FilePath = await YouTubeDownload.SaveAsync(item, output, YouTubeDownloadFormat == "original", audio,
                    youtube, token, delegate(long received, long total) { OnDirectProgress(item, received, total, token); }).ConfigureAwait(false);
                Change(item, "Completed", I18n.T("Saved: {0}", item.FilePath));
                WriteLog(I18n.T("Saved: {0}", item.FilePath));
            }
            finally { if (audio != null) audio.Dispose(); }
        }
    }
}
