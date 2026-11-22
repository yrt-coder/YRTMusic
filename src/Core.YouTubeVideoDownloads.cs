// YRT-GPT. Commit verified, user-requested MP4s atomically within the selected folder.
using System;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    public sealed partial class MusicService
    {
        private DownloadedVideoStore videoDownloads;

        internal DownloadedVideoStore VideoDownloads
        {
            get { return LazyInitializer.EnsureInitialized(ref videoDownloads, () => new DownloadedVideoStore(dataDir)); }
        }

        public async Task<DownloadedVideoRecord> DownloadYouTubeVideoAsync(MusicItem item, string output,
            CancellationToken token, Action<long, long> progress)
        {
            if (disposed) throw new ObjectDisposedException("MusicService");
            token.ThrowIfCancellationRequested();
            string videoId;
            if (item == null || !AudioSources.TryYouTubeId(item.SourcePage, out videoId))
                throw new ArgumentException("A public YouTube video is required.", "item");
            var video = new MusicItem { Title = String.IsNullOrWhiteSpace(item.Title) ? videoId : item.Title,
                Artist = item.Artist, SourcePage = item.SourcePage, DurationSeconds = item.DurationSeconds };
            NormalizeYouTubeItem(video);

            string directory = Path.GetFullPath(output);
            string root = Path.GetPathRoot(directory);
            bool drivePath = root.Length == 3 && root[1] == ':';
            bool sharePath = root.StartsWith(@"\\", StringComparison.Ordinal) &&
                !root.StartsWith(@"\\?\", StringComparison.Ordinal) && !root.StartsWith(@"\\.\", StringComparison.Ordinal);
            if ((!drivePath && !sharePath) || directory.IndexOf(':', drivePath ? 2 : 0) >= 0)
                throw new ArgumentException(I18n.T("Choose a Windows folder for downloaded videos."), "output");
            if (directory.Length > 208)
                throw new PathTooLongException(I18n.T("Choose a shorter folder path for downloaded videos."));
            string stem = DirectAudioDownload.SafeStem(video.Title, Math.Min(150, 232 - directory.Length));
            Directory.CreateDirectory(directory);
            string staging = Path.Combine(directory, ".yrv-" + Guid.NewGuid().ToString("N").Substring(0, 16));
            Directory.CreateDirectory(staging);
            try
            {
                string temporary = Path.Combine(staging, "video.mp4");
                double duration = await youtube.DownloadMp4Async(video, staging, token, progress).ConfigureAwait(false);
                long bytes = new FileInfo(temporary).Length;
                var completed = new DownloadedVideoRecord { VideoId = videoId, Title = video.Title,
                    Artist = video.Artist, DurationSeconds = duration, FileBytes = bytes, CompletedUtc = DateTime.UtcNow };
                for (int index = 1; index <= 10000; index++)
                {
                    token.ThrowIfCancellationRequested();
                    string suffix = index == 1 ? "" : " (" + index.ToString(CultureInfo.InvariantCulture) + ")";
                    completed.FilePath = Path.Combine(directory, stem + suffix + ".mp4");
                    try { File.Move(temporary, completed.FilePath); }
                    catch (IOException)
                    {
                        if (File.Exists(completed.FilePath) || Directory.Exists(completed.FilePath)) continue;
                        throw;
                    }

                    try { VideoDownloads.Add(completed); }
                    catch
                    {
                        // Keep the index and output consistent if recording completion fails.
                        // Moving this newly created file back never overwrites a destination.
                        File.Move(completed.FilePath, temporary);
                        throw;
                    }
                    return completed;
                }
                throw new IOException(I18n.T("No unused video filename is available."));
            }
            finally
            {
                CleanVideoStaging(staging);
            }
        }

        private static void CleanVideoStaging(string staging)
        {
            try
            {
                if ((File.GetAttributes(staging) & FileAttributes.ReparsePoint) != 0) return;
                foreach (string file in Directory.EnumerateFiles(staging)) File.Delete(file);
                Directory.Delete(staging);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }
}
