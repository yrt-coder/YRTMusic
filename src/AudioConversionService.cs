// YRT-GPT. Verified whole-source downloads reuse local cache without fetching the source again.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace YrtMusic
{
    public static class AudioConversionService
    {
        public const long MaximumOutputBytes = 4L * 1024 * 1024 * 1024 - 1;
        private const int MaximumErrorCharacters = 8192;
        internal sealed class Export
        {
            internal readonly string Path, PictureMime;
            internal readonly byte[] Picture;
            internal Export(string path, AudioMetadata metadata, bool includeArtwork)
            {
                Path = path;
                if (includeArtwork)
                {
                    Picture = metadata.Picture;
                    PictureMime = metadata.PictureMime;
                }
            }
        }

        public static async Task<string> SaveAsync(MusicItem item, string outputDirectory, AudioFormat format,
            Func<Stream> openSource, long sourceLength, string mimeType, YouTubeClient components,
            CancellationToken token, Action<long, long> progress)
        {
            Export result = await SaveExportAsync(item, outputDirectory, format, openSource, sourceLength, mimeType,
                components, token, progress, Mp3EncodingOptions.Default, DownloadFileOptions.Default).ConfigureAwait(false);
            return result.Path;
        }

        internal static Task<Export> SaveExportAsync(MusicItem item, string outputDirectory, AudioFormat format,
            Func<Stream> openSource, long sourceLength, string mimeType, YouTubeClient components,
            CancellationToken token, Action<long, long> progress, Mp3EncodingOptions mp3Encoding, DownloadFileOptions files)
        {
            if (components == null) throw new ArgumentNullException("components");
            return SaveExportWithToolsAsync(item, outputDirectory, format, openSource, sourceLength, mimeType,
                components.ValidateExecutable("ffmpeg.exe"), components.ValidateExecutable("ffprobe.exe"),
                token, progress, mp3Encoding, files);
        }

        // The normal entry validates pinned components. This overload permits isolated fixture tests.
        public static Task<string> SaveWithToolsAsync(MusicItem item, string outputDirectory, AudioFormat format,
            Func<Stream> openSource, long sourceLength, string mimeType, string verifiedFfmpeg, string verifiedFfprobe,
            CancellationToken token, Action<long, long> progress)
        {
            return SaveWithToolsAsync(item, outputDirectory, format, openSource, sourceLength, mimeType, verifiedFfmpeg,
                verifiedFfprobe, token, progress, Mp3EncodingOptions.Default, DownloadFileOptions.Default);
        }

        public static async Task<string> SaveWithToolsAsync(MusicItem item, string outputDirectory, AudioFormat format,
            Func<Stream> openSource, long sourceLength, string mimeType, string verifiedFfmpeg, string verifiedFfprobe,
            CancellationToken token, Action<long, long> progress, Mp3EncodingOptions mp3Encoding, DownloadFileOptions files)
        {
            Export result = await SaveExportWithToolsAsync(item, outputDirectory, format, openSource, sourceLength, mimeType,
                verifiedFfmpeg, verifiedFfprobe, token, progress, mp3Encoding, files).ConfigureAwait(false);
            return result.Path;
        }

        private static async Task<Export> SaveExportWithToolsAsync(MusicItem item, string outputDirectory, AudioFormat format,
            Func<Stream> openSource, long sourceLength, string mimeType, string verifiedFfmpeg, string verifiedFfprobe,
            CancellationToken token, Action<long, long> progress, Mp3EncodingOptions mp3Encoding, DownloadFileOptions files)
        {
            if (item == null || openSource == null) throw new ArgumentNullException();
            string extension = AudioFormats.Extension(format);
            if (sourceLength <= 0 || sourceLength > AudioSources.MaximumTrackBytes) throw new ArgumentOutOfRangeException("sourceLength");
            token.ThrowIfCancellationRequested();
            mp3Encoding = mp3Encoding ?? Mp3EncodingOptions.Default;
            files = files ?? DownloadFileOptions.Default;
            string root = Path.GetFullPath(outputDirectory);
            using (FileStream toolGuard = GuardTool(verifiedFfmpeg))
            using (FileStream probeGuard = GuardTool(verifiedFfprobe))
            using (CachePlaybackServer server = new CachePlaybackServer())
            using (CachePlaybackTicket ticket = server.Register(openSource, sourceLength, mimeType, null))
            {
                if (progress != null) progress(0, 1000);
                using (Stream source = openSource()) ValidateSource(source, sourceLength);
                AudioMetadata metadata = await AudioMetadata.ReadAsync(ticket.Url, probeGuard.Name, item, token).ConfigureAwait(false);
                string directory = files.DirectoryFor(root, item, metadata);
                int maxStem = Math.Min(150, 235 - directory.Length - extension.Length - 10);
                if (maxStem < 8) throw new PathTooLongException(I18n.T("Choose a shorter music folder path."));
                Directory.CreateDirectory(directory);
                if (directory != root && (File.GetAttributes(directory) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException(I18n.T("Choose a download folder without linked subfolders."));
                string stem = files.StemFor(item, maxStem);
                string temporary = Path.Combine(directory, ".yrt-" + Guid.NewGuid().ToString("N") + ".part");
                bool owned = false;
                try
                {
                    using (FileStream target = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.ReadWrite, 65536, true))
                    { owned = true; }
                    bool sameFormat = AudioFormats.Matches(format, metadata.Container, metadata.Codec);
                    bool streamCopy = sameFormat && (format != AudioFormat.Mp3 || mp3Encoding.Mode == Mp3EncodingMode.Automatic);
                    bool preserveAttachedArtwork = format != AudioFormat.Mp3 || mp3Encoding.SupportsAttachedArtwork;
                    bool exactCopy = streamCopy && !metadata.AddedSourceFields &&
                        (format != AudioFormat.Mp3 || mp3Encoding.TagMode == Mp3TagMode.Automatic);
                    if (!exactCopy && preserveAttachedArtwork)
                        await metadata.ReadPictureAsync(ticket.Url, toolGuard.Name, token).ConfigureAwait(false);
                    else if (files.DownloadArtwork)
                    {
                        try { await metadata.ReadPictureAsync(ticket.Url, toolGuard.Name, token).ConfigureAwait(false); }
                        catch (IOException) { token.ThrowIfCancellationRequested(); metadata.Picture = null; }
                        catch (TimeoutException) { token.ThrowIfCancellationRequested(); metadata.Picture = null; }
                        catch (InvalidDataException) { token.ThrowIfCancellationRequested(); metadata.Picture = null; }
                    }
                    if (exactCopy)
                    {
                        using (Stream source = openSource())
                        using (FileStream target = new FileStream(temporary, FileMode.Open, FileAccess.Write, FileShare.Read, 65536, true))
                        {
                            ValidateSource(source, sourceLength);
                            await CopyAsync(source, target, sourceLength, token, progress).ConfigureAwait(false);
                            await target.FlushAsync(token).ConfigureAwait(false);
                        }
                    }
                    else
                    {
                        string metadataPath = temporary + ".metadata", picturePath = temporary + (metadata.PictureMime == "image/jpeg" ? ".jpg" : ".png");
                        try
                        {
                            metadata.WriteFfmetadata(metadataPath, format == AudioFormat.Ogg, format == AudioFormat.Mp3 && mp3Encoding.TagMode == Mp3TagMode.Id3v1);
                            if (metadata.Picture != null && preserveAttachedArtwork && (format == AudioFormat.Mp3 || format == AudioFormat.Flac || format == AudioFormat.M4a)) File.WriteAllBytes(picturePath, metadata.Picture);
                            string encoding = streamCopy ? CopyEncodingArguments(format, mp3Encoding) : AudioFormats.EncodingArguments(format, mp3Encoding, metadata.SampleRate);
                            await ConvertAsync(ticket.Url, temporary, item.DurationSeconds, toolGuard.Name, metadataPath,
                                File.Exists(picturePath) ? picturePath : null, metadata.Width, metadata.Height, encoding, token, progress).ConfigureAwait(false);
                            metadata.WriteCompatibleId3(temporary, format);
                            if (format == AudioFormat.M4a) AudioMetadataMp4.Preserve(temporary, metadata.Tags, token);
                        }
                        finally { if (File.Exists(metadataPath)) File.Delete(metadataPath); if (File.Exists(picturePath)) File.Delete(picturePath); }
                    }

                    token.ThrowIfCancellationRequested();
                    if (new FileInfo(temporary).Length > MaximumOutputBytes) throw new InvalidDataException("The selected audio and metadata exceed the supported output size.");
                    await VerifyFormatAsync(temporary, format, probeGuard.Name, token).ConfigureAwait(false);
                    await AudioIntegrityVerifier.VerifyAsync(temporary, probeGuard.Name, item.DurationSeconds, token).ConfigureAwait(false);
                    for (int index = 1; index <= 10000; index++)
                    {
                        token.ThrowIfCancellationRequested();
                        string result = Path.Combine(directory, stem + (index == 1 ? "" : " (" + index.ToString(CultureInfo.InvariantCulture) + ")") + extension);
                        if (files.HasCompanionAt(result)) continue;
                        try
                        {
                            File.Move(temporary, result);
                            owned = false;
                            if (progress != null) progress(1000, 1000);
                            return new Export(result, metadata, files.DownloadArtwork);
                        }
                        catch (IOException) { if (File.Exists(result) || Directory.Exists(result)) continue; throw; }
                    }
                    throw new IOException(I18n.T("No unused music filename is available."));
                }
                finally { if (owned) try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            }
        }

        private static FileStream GuardTool(string value)
        {
            if (String.IsNullOrWhiteSpace(value) || !Path.IsPathRooted(value) || !String.Equals(Path.GetExtension(value), ".exe", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("A verified local audio executable is required.");
            return new FileStream(Path.GetFullPath(value), FileMode.Open, FileAccess.Read, FileShare.Read);
        }
        private static void ValidateSource(Stream source, long expected)
        { if (source == null || !source.CanRead || !source.CanSeek || source.CanWrite || source.Length != expected) throw new InvalidDataException("A complete read-only cached source is required."); source.Position = 0; }
        private static async Task CopyAsync(Stream source, Stream target, long expected, CancellationToken token, Action<long, long> progress)
        {
            byte[] buffer = new byte[65536]; long received = 0;
            try
            {
                for (;;)
                {
                    int count = await source.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
                    if (count == 0) break;
                    received = checked(received + count); if (received > expected) throw new InvalidDataException("The cached audio length changed.");
                    await target.WriteAsync(buffer, 0, count, token).ConfigureAwait(false);
                    if (progress != null) progress(Math.Min(990, received * 990 / expected), 1000);
                }
                if (received != expected) throw new InvalidDataException("The cached audio ended before its declared length.");
            }
            finally { Array.Clear(buffer, 0, buffer.Length); }
        }
        private static async Task ConvertAsync(string url, string output, double duration,
            string ffmpeg, string metadataPath, string picturePath, int pictureWidth, int pictureHeight, string encoding, CancellationToken token, Action<long, long> progress)
        {
            Uri input = new Uri(url); if (input.Scheme != "http" || input.Host != "127.0.0.1") throw new ArgumentException("Only an owned loopback audio ticket is accepted.");
            using (CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (Process process = new Process())
            {
                lifetime.CancelAfter(TimeSpan.FromMinutes(20));
                string artwork = picturePath == null ? "" : " -s:v " + pictureWidth.ToString(CultureInfo.InvariantCulture) + "x" + pictureHeight.ToString(CultureInfo.InvariantCulture) + " -i " + Quote(picturePath);
                string maps = " -map 0:a:0" + (picturePath == null ? "" : " -map 2:v:0 -c:v copy -disposition:v:0 attached_pic") + " -sn -dn -map_metadata 1";
                process.StartInfo = StartInfo(ffmpeg, "-hide_banner -loglevel error -nostdin -nostats -progress pipe:1 -protocol_whitelist http,tcp,file,pipe -rw_timeout 15000000 -i " + Quote(url) + " -f ffmetadata -i " + Quote(metadataPath) + artwork + maps + " " + encoding + " -y " + Quote(output));
                if (!process.Start()) throw new IOException("The audio converter could not start.");
                using (lifetime.Token.Register(delegate { Kill(process); }))
                {
                    Task<string> errors = ReadBoundedAsync(process.StandardError, MaximumErrorCharacters);
                    Task outputProgress = ReadProgressAsync(process.StandardOutput, duration, progress);
                    KillOnFault(errors, process); KillOnFault(outputProgress, process);
                    Task exit = Task.Run((Action)process.WaitForExit);
                    Task limit = WatchSizeAsync(output, exit, process, lifetime.Token);
                    KillOnFault(limit, process);
                    try
                    {
                        await Task.WhenAll(errors, outputProgress, exit, limit).ConfigureAwait(false);
                        token.ThrowIfCancellationRequested();
                        if (lifetime.IsCancellationRequested) throw new TimeoutException("The audio conversion timed out.");
                        if (process.ExitCode != 0) throw new InvalidDataException("The audio converter could not produce the selected format.");
                        if (!String.IsNullOrWhiteSpace(errors.Result)) throw new InvalidDataException("The source could not be fully decoded during conversion.");
                        if (new FileInfo(output).Length <= 0 || new FileInfo(output).Length > MaximumOutputBytes) throw new InvalidDataException("The converted audio size is invalid.");
                    }
                    catch { Kill(process); token.ThrowIfCancellationRequested(); throw; }
                }
            }
        }
        private static string CopyEncodingArguments(AudioFormat format, Mp3EncodingOptions mp3Encoding)
        {
            switch (format)
            {
                case AudioFormat.Mp3: return "-c:a copy" + mp3Encoding.TagArguments() + " -write_xing 1 -f mp3";
                case AudioFormat.Flac: return "-c:a copy -f flac";
                case AudioFormat.Wav: return "-c:a copy -rf64 auto -f wav";
                case AudioFormat.M4a: return "-c:a copy -movflags +faststart -f ipod";
                case AudioFormat.Aac: return "-c:a copy -f adts";
                case AudioFormat.Ogg: return "-c:a copy -f ogg";
                default: throw new ArgumentOutOfRangeException("format");
            }
        }
        private static async Task WatchSizeAsync(string output, Task exit, Process process, CancellationToken token)
        {
            while (!exit.IsCompleted)
            {
                if (new FileInfo(output).Length > MaximumOutputBytes) { Kill(process); throw new IOException("The selected format exceeds the supported output size."); }
                await Task.WhenAny(exit, Task.Delay(100, token)).ConfigureAwait(false);
                if (token.IsCancellationRequested) return;
            }
        }
        private static async Task ReadProgressAsync(StreamReader input, double duration, Action<long, long> progress)
        {
            char[] buffer = new char[1024]; StringBuilder line = new StringBuilder();
            for (;;)
            {
                int read = await input.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false); if (read == 0) return;
                for (int i = 0; i < read; i++)
                {
                    char ch = buffer[i];
                    if (ch == '\n')
                    {
                        string value = line.ToString(); line.Clear(); long micros;
                        if (duration > 0 && value.StartsWith("out_time_us=", StringComparison.Ordinal) && Int64.TryParse(value.Substring(12), NumberStyles.Integer, CultureInfo.InvariantCulture, out micros) && progress != null)
                            progress(Math.Max(0, Math.Min(990, (long)(micros / (duration * 1000.0)))), 1000);
                    }
                    else if (ch != '\r') { if (line.Length > 4096) throw new InvalidDataException("The audio converter returned invalid progress."); line.Append(ch); }
                }
            }
        }
        private static async Task<string> ReadBoundedAsync(StreamReader reader, int maximum)
        {
            char[] buffer = new char[2048]; StringBuilder result = new StringBuilder();
            for (;;) { int count = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false); if (count == 0) return result.ToString(); if (result.Length + count > maximum) throw new InvalidDataException("The audio tool returned excessive diagnostic data."); result.Append(buffer, 0, count); }
        }
        private static async Task VerifyFormatAsync(string file, AudioFormat expected, string ffprobe, CancellationToken token)
        {
            using (CancellationTokenSource lifetime = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (Process process = new Process())
            {
                lifetime.CancelAfter(TimeSpan.FromMinutes(2));
                process.StartInfo = StartInfo(ffprobe, "-v error -protocol_whitelist file,pipe -i " + Quote(file) + " -show_entries stream=codec_name,codec_type:stream_disposition=attached_pic:format=format_name -of json");
                if (!process.Start()) throw new IOException("The audio verification tool could not start.");
                using (lifetime.Token.Register(delegate { Kill(process); }))
                {
                    Task<string> data = ReadBoundedAsync(process.StandardOutput, 65536), errors = ReadBoundedAsync(process.StandardError, MaximumErrorCharacters);
                    KillOnFault(data, process); KillOnFault(errors, process);
                    Task exit = Task.Run((Action)process.WaitForExit);
                    try
                    {
                        await Task.WhenAll(data, errors, exit).ConfigureAwait(false); token.ThrowIfCancellationRequested();
                        if (lifetime.IsCancellationRequested) throw new TimeoutException("The format verification timed out.");
                        if (process.ExitCode != 0 || !String.IsNullOrWhiteSpace(errors.Result)) throw new InvalidDataException("The selected audio format could not be verified.");
                        JavaScriptSerializer serializer = new JavaScriptSerializer { MaxJsonLength = 65536 };
                        Dictionary<string, object> root = serializer.Deserialize<Dictionary<string, object>>(data.Result);
                        Dictionary<string, object> format = root["format"] as Dictionary<string, object>;
                        string container = Convert.ToString(format["format_name"], CultureInfo.InvariantCulture), codec = null;
                        int audioCount = 0;
                        foreach (object value in (IEnumerable)root["streams"])
                        {
                            Dictionary<string, object> stream = value as Dictionary<string, object>;
                            if (stream == null) throw new InvalidDataException("The download contains an invalid stream.");
                            if (Convert.ToString(stream["codec_type"], CultureInfo.InvariantCulture) != "audio")
                            {
                                // Attached artwork is metadata; an actual video stream
                                // still rejects a purported audio-only cached export.
                                object dispositionValue;
                                Dictionary<string, object> disposition = stream.TryGetValue("disposition", out dispositionValue) ? dispositionValue as Dictionary<string, object> : null;
                                object attached;
                                if (Convert.ToString(stream["codec_type"], CultureInfo.InvariantCulture) == "video" && disposition != null && disposition.TryGetValue("attached_pic", out attached) && Convert.ToInt32(attached, CultureInfo.InvariantCulture) == 1) continue;
                                throw new InvalidDataException("The download must contain audio only.");
                            }
                            codec = Convert.ToString(stream["codec_name"], CultureInfo.InvariantCulture); audioCount++;
                        }
                        if (audioCount != 1 || !AudioFormats.Matches(expected, container, codec)) throw new InvalidDataException("The downloaded file does not match the selected audio format.");
                    }
                    catch { Kill(process); token.ThrowIfCancellationRequested(); throw; }
                }
            }
        }
        private static ProcessStartInfo StartInfo(string tool, string arguments)
        { return new ProcessStartInfo { FileName = tool, Arguments = arguments, UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardError = true, RedirectStandardOutput = true }; }
        private static void Kill(Process process) { try { if (!process.HasExited) process.Kill(); } catch (InvalidOperationException) { } catch (System.ComponentModel.Win32Exception) { } }
        private static void KillOnFault(Task task, Process process)
        { task.ContinueWith(delegate(Task completed) { if (completed.IsFaulted || completed.IsCanceled) { var ignored = completed.Exception; Kill(process); } }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default); }
        private static string Quote(string value) { if (value == null || value.IndexOfAny(new[] { '\r', '\n', '\0', '"' }) >= 0) throw new ArgumentException("Invalid audio tool argument."); return "\"" + value + "\""; }
    }
}
