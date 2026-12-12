// YRT-GPT. User exports always use the verified local source when available.
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    public sealed class DownloadAudioSource : IDisposable
    {
        public Func<Stream> OpenRead { get; private set; }
        public long Length { get; private set; }
        public string MimeType { get; private set; }
        internal AudioCacheEntryInfo CachedEntry { get; private set; }
        private Action release;
        internal DownloadAudioSource(AudioCacheReadLease lease, Action afterRelease)
        {
            if (lease == null) throw new ArgumentNullException("lease");
            CachedEntry = lease.Entry;
            OpenRead = lease.OpenRead; Length = CachedEntry.Length; MimeType = CachedEntry.MimeType;
            release = delegate { try { lease.Dispose(); } finally { if (afterRelease != null) afterRelease(); } };
        }
        internal DownloadAudioSource(Func<Stream> openRead, long length, string mimeType, Action onRelease)
        { OpenRead = openRead; Length = length; MimeType = mimeType; release = onRelease; }
        public void Dispose() { Action owned = Interlocked.Exchange(ref release, null); if (owned != null) owned(); }
    }
    public sealed partial class MusicService
    {
        internal Func<MusicItem, CancellationToken, Action<long, long>, Task<DownloadAudioSource>> AcquireDownloadSourceAsync;
        public string DownloadFormat = "MP3";
        public Mp3EncodingOptions DownloadMp3Encoding = Mp3EncodingOptions.Default;
        public DownloadFileOptions DownloadFiles = DownloadFileOptions.Default;

        private async Task DownloadOneAsync(MusicItem item, string output, CancellationToken token)
        {
            if (AcquireDownloadSourceAsync == null) throw new InvalidOperationException(I18n.T("The download service is not ready. Please retry."));
            Mp3EncodingOptions mp3Encoding = DownloadMp3Encoding ?? Mp3EncodingOptions.Default;
            DownloadFileOptions files = DownloadFiles ?? DownloadFileOptions.Default;
            MusicItem inputItem = new MusicItem { Title = item.Title, Artist = item.Artist, SourcePage = item.SourcePage,
                ProviderId = item.ProviderId, SourceId = item.SourceId, DurationSeconds = item.DurationSeconds,
                FilePath = item.FilePath, ArtworkUrl = item.ArtworkUrl };
            item.FilePath = ""; // A failed new attempt must not report the previous format's file.
            AudioFormat format = AudioFormats.Parse(DownloadFormat);
            Change(item, "Preparing", I18n.T("Preparing download..."));
            AudioConversionService.Export export;
            using (DownloadAudioSource source = await AcquireDownloadSourceAsync(inputItem, token, (received, total) =>
            {
                if (item.State != "Downloading") Change(item, "Downloading", I18n.T("Downloading the selected audio."));
                OnDirectProgress(item, received, total, token);
            }).ConfigureAwait(false))
            {
                if (inputItem.DurationSeconds > 0) item.DurationSeconds = inputItem.DurationSeconds;
                Change(item, "Processing", I18n.T("Processing"));
                export = await AudioConversionService.SaveExportAsync(inputItem, output, format,
                    source.OpenRead, source.Length, source.MimeType, youtube, token, null,
                    mp3Encoding, files).ConfigureAwait(false);
                item.FilePath = export.Path;
            }
            string detail = I18n.T("Saved: {0}", item.FilePath);
            if (files.DownloadLyrics || files.DownloadArtwork)
            {
                string notice = await SaveDownloadCompanionsAsync(inputItem, export, files, token).ConfigureAwait(false);
                if (!String.IsNullOrEmpty(notice)) detail += Environment.NewLine + notice;
            }
            Change(item, "Completed", detail);
            WriteLog(detail);
        }
    }
}