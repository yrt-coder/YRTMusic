// YRT-GPT. Explicit video exports use the validated YouTube worker and local MP4 verification.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    public sealed partial class YouTubeClient
    {
        internal const long MaximumVideoBytes = 4L * 1024 * 1024 * 1024;
        private const string MP4Video = "bestvideo[ext=mp4][vcodec^=avc1][height<=1080][protocol=https]";
        private const string AACAudio = "bestaudio[ext=m4a][acodec^=mp4a][protocol=https]";
        private const string CombinedMP4 = "best[ext=mp4][vcodec^=avc1][acodec^=mp4a][height<=1080][protocol=https]";
        private readonly SemaphoreSlim videoWorker = new SemaphoreSlim(1, 1);

        internal async Task<double> DownloadMp4Async(MusicItem item, string stagingDirectory,
            CancellationToken token, Action<long, long> progress)
        {
            string videoId = ItemId(item);
            string ffmpeg = ValidateExecutable("ffmpeg.exe");
            string ffprobe = ValidateExecutable("ffprobe.exe");
            string[] options = {
                "--no-playlist", "--no-mtime", "--no-overwrites", "--no-continue", "--abort-on-unavailable-fragments",
                "--match-filter", "availability =? public & !is_live & !is_upcoming",
                "--max-filesize", MaximumVideoBytes.ToString(CultureInfo.InvariantCulture),
                "--ffmpeg-location", ffmpeg, "--merge-output-format", "mp4",
                "--newline", "--progress", "--progress-delta", "0.25", "--no-simulate", "--no-quiet",
                "--print", "before_dl:YRTVideoSize\t%(filesize,filesize_approx|0)s\t%(requested_formats.0.format_id|none)s\t%(requested_formats.0.filesize,requested_formats.0.filesize_approx|0)s\t%(requested_formats.1.filesize,requested_formats.1.filesize_approx|0)s",
                "--progress-template", "download:YRTVideoProgress\t%(progress.filename)j\t%(progress.downloaded_bytes|0)s\t%(progress.total_bytes,progress.total_bytes_estimate|0)s",
                "-f", MP4Video + "+" + AACAudio + "/" + CombinedMP4,
                "-P", stagingDirectory, "-o", "video.%(ext)s", Canonical(videoId)
            };
            bool retryWithCombinedMp4 = false;
            try
            {
                await RunVideoWorkerAsync(options, token, progress).ConfigureAwait(false);
            }
            catch (YouTubeSourceException interrupted)
            {
                if (interrupted.Code != "VideoTransferInterrupted") throw;
                retryWithCombinedMp4 = true;
            }
            if (retryWithCombinedMp4)
            {
                token.ThrowIfCancellationRequested();
                foreach (string partial in Directory.EnumerateFiles(stagingDirectory)) File.Delete(partial);
                // On a transport interruption, try the source's one-file version once.
                // Access and availability errors are terminal and never reach this path.
                options[Array.IndexOf(options, "-f") + 1] = CombinedMP4;
                if (progress != null) progress(0, 0);
                await RunVideoWorkerAsync(options, token, progress).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            string mp4 = Path.Combine(stagingDirectory, "video.mp4");
            var file = new FileInfo(mp4);
            if (!file.Exists || file.Length == 0)
                throw new InvalidDataException(I18n.T("YouTube could not provide a downloadable copy of this video."));
            if (file.Length > MaximumVideoBytes) throw new InvalidDataException(I18n.T("The video exceeds the supported download size."));
            if ((file.Attributes & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException(I18n.T("The downloaded video could not be verified."));
            AudioMetadata info = await AudioMetadata.ReadVideoFileAsync(mp4, ffprobe, token).ConfigureAwait(false);
            if (info.Container == null || !info.Container.Split(',').Contains("mp4") ||
                info.VideoCodec != "h264" || info.Codec != "aac" || info.VideoPackets == 0 || info.AudioPackets == 0 ||
                !(info.DurationSeconds > 0) || Double.IsInfinity(info.DurationSeconds) ||
                (item.DurationSeconds > 0 && Math.Abs(info.DurationSeconds - item.DurationSeconds) > 3))
                throw new InvalidDataException(I18n.T("The downloaded video could not be verified."));
            return info.DurationSeconds;
        }

        private Task RunVideoWorkerAsync(string[] options, CancellationToken token, Action<long, long> progress)
        {
            var tracker = new VideoTransferProgress(progress);
            return InvokeAsync(options, true, 45 * 60 * 1000, 2 * 1024 * 1024, 8192, token, tracker.Accept, true);
        }
        private sealed class VideoTransferProgress
        {
            private readonly Action<long, long> update;
            private readonly Dictionary<string, long> receivedByFile = new Dictionary<string, long>(StringComparer.Ordinal);
            private long expected;
            private bool separateStreams;

            internal VideoTransferProgress(Action<long, long> progress) { update = progress; }

            internal void Accept(string line)
            {
                if (line.StartsWith("YRTVideoSize\t", StringComparison.Ordinal))
                {
                    string[] sizes = line.Split('\t');
                    if (sizes.Length != 5) return;
                    separateStreams = !String.Equals(sizes[2], "none", StringComparison.Ordinal);
                    expected = ReadByteCount(sizes[1]);
                    if (!separateStreams) return;
                    long video = ReadByteCount(sizes[3]), audio = ReadByteCount(sizes[4]);
                    if (video > 0 && audio > 0) expected = video + audio;
                    return;
                }
                if (!line.StartsWith("YRTVideoProgress\t", StringComparison.Ordinal)) return;
                string[] fields = line.Split('\t');
                if (fields.Length != 4 || fields[1] == "null") return;
                long previous, current = ReadByteCount(fields[2]);
                receivedByFile.TryGetValue(fields[1], out previous);
                if (current <= previous) return;
                receivedByFile[fields[1]] = current;
                long received = receivedByFile.Values.Sum();
                if (received > MaximumVideoBytes) throw Failure("VideoTooLarge", "The video exceeds the supported download size.");
                if (!separateStreams && expected == 0) expected = ReadByteCount(fields[3]);
                long total = expected > 0 ? Math.Max(expected, received) : 0;
                if (update != null) update(received, total);
            }

            private static long ReadByteCount(string value)
            {
                long bytes;
                return Int64.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out bytes) && bytes > 0
                    ? Math.Min(bytes, MaximumVideoBytes + 1) : 0;
            }
        }
    }
}
