// YRT-GPT. Explicit user downloads are separate from encrypted preview caching.
using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    public static class DirectAudioDownload
    {
        public static Task<string> SaveAsync(MusicItem item, string output, CancellationToken token, Action<long, long> progress = null)
        { return SaveAsync(item, output, token, progress, AudioSources.OpenAsync); }

        internal static async Task<string> SaveAsync(MusicItem item, string output, CancellationToken token, Action<long, long> progress, Func<string, CancellationToken, Task<AudioResponse>> open)
        {
            if (item == null) throw new ArgumentNullException("item");
            if (String.IsNullOrWhiteSpace(output)) throw new ArgumentException("Choose a music folder.", "output");
            if (open == null) throw new ArgumentNullException("open");
            token.ThrowIfCancellationRequested();
            string directory = Path.GetFullPath(output).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (directory.Length == 2 && directory[1] == ':') directory += Path.DirectorySeparatorChar;
            Directory.CreateDirectory(directory);
            string partial = null;
            bool owned = false;
            try
            {
                using (AudioResponse response = await open(item.SourcePage, token).ConfigureAwait(false))
                {
                    string mime = (response.MimeType ?? "").Trim().ToLowerInvariant();
                    string extension = Extension(mime);
                    long total = response.Length ?? 0;
                    if (total < 0 || total > AudioSources.MaximumTrackBytes) throw new InvalidDataException("The audio length is invalid.");
                    int maximumStem = Math.Min(160, 238 - directory.Length - 1 - extension.Length - 9);
                    if (maximumStem < 8) throw new PathTooLongException("Choose a shorter music folder path.");
                    string stem = SafeStem(String.IsNullOrWhiteSpace(item.Artist) ? item.Title : item.Title + " - " + item.Artist, maximumStem);
                    partial = Path.Combine(directory, ".yrt-" + Guid.NewGuid().ToString("N") + ".part");
                    long received = 0;
                    using (FileStream file = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
                    {
                        owned = true;
                        if (progress != null) progress(0, total);
                        byte[] buffer = new byte[65536];
                        try
                        {
                            while (true)
                            {
                                token.ThrowIfCancellationRequested();
                                int count = await response.Stream.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
                                if (count == 0) break;
                                if (received > AudioSources.MaximumTrackBytes - count) throw new InvalidDataException("Audio size limit exceeded.");
                                await file.WriteAsync(buffer, 0, count, token).ConfigureAwait(false);
                                received += count;
                                if (total > 0 && received > total) throw new InvalidDataException("The audio response length did not match.");
                                if (progress != null) progress(received, total);
                            }
                            await file.FlushAsync(token).ConfigureAwait(false);
                        }
                        finally { Array.Clear(buffer, 0, buffer.Length); }
                    }
                    token.ThrowIfCancellationRequested();
                    if (received == 0 || (response.Length.HasValue && received != response.Length.Value)) throw new InvalidDataException("The audio response length did not match.");
                    ValidateSaved(partial, mime, received);
                    // Finish the transport before the atomic commit so a disposal
                    // failure cannot turn an already-created music file into a failed task.
                    response.Dispose();
                    for (int number = 1; number <= 10000; number++)
                    {
                        token.ThrowIfCancellationRequested();
                        string suffix = number == 1 ? "" : " (" + number.ToString(CultureInfo.InvariantCulture) + ")";
                        string destination = Path.Combine(directory, stem + suffix + extension);
                        if (!String.Equals(Path.GetDirectoryName(Path.GetFullPath(destination)).TrimEnd(Path.DirectorySeparatorChar), directory.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Invalid music filename.");
                        try { File.Move(partial, destination); owned = false; return destination; }
                        catch (IOException) { if (File.Exists(destination) || Directory.Exists(destination)) continue; throw; }
                    }
                    throw new IOException("No unused music filename was available.");
                }
            }
            finally
            {
                if (owned && partial != null) { try { File.Delete(partial); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
            }
        }

        private static string Extension(string mime)
        {
            if (mime == "audio/mpeg") return ".mp3";
            if (mime == "audio/wav" || mime == "audio/x-wav") return ".wav";
            if (mime == "audio/mp4" || mime == "audio/x-m4a") return ".m4a";
            if (mime == "audio/ogg") return ".ogg";
            if (mime == "audio/flac" || mime == "audio/x-flac") return ".flac";
            throw new InvalidDataException("The source did not return a supported audio format.");
        }

        internal static string SafeStem(string value, int maximum)
        {
            StringBuilder text = new StringBuilder();
            foreach (char ch in value ?? "")
            {
                if (Char.IsControl(ch) || CharUnicodeInfo.GetUnicodeCategory(ch) == UnicodeCategory.Format || Array.IndexOf(Path.GetInvalidFileNameChars(), ch) >= 0 || ch == '/' || ch == '\\') text.Append('_');
                else text.Append(ch);
            }
            string stem = text.ToString().Trim().TrimEnd('.', ' ');
            if (stem.Length > maximum) stem = stem.Substring(0, maximum).TrimEnd('.', ' ');
            if (stem.Length > 0 && Char.IsHighSurrogate(stem[stem.Length - 1])) stem = stem.Substring(0, stem.Length - 1);
            if (stem == "" || stem == "." || stem == "..") stem = "Audio";
            string device = stem.Split('.')[0].TrimEnd(' ', '.').ToUpperInvariant();
            if (device == "CON" || device == "PRN" || device == "AUX" || device == "NUL" ||
                (device.Length == 4 && (device.StartsWith("COM", StringComparison.Ordinal) || device.StartsWith("LPT", StringComparison.Ordinal)) && "123456789¹²³".IndexOf(device[3]) >= 0)) stem = "_" + stem;
            return stem;
        }

        private static void ValidateSaved(string path, string mime, long length)
        {
            if (mime == "audio/mpeg")
            {
                string reason;
                if (!SongTools.IsMp3(path, out reason)) throw new InvalidDataException("The download was not valid MP3 audio.");
                return;
            }
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                byte[] header = new byte[64]; int count = stream.Read(header, 0, header.Length);
                string detected = AudioSources.DetectMime(header, count);
                string expected = mime == "audio/x-wav" ? "audio/wav" : mime == "audio/x-m4a" ? "audio/mp4" : mime == "audio/x-flac" ? "audio/flac" : mime;
                if (stream.Length != length || detected != expected) throw new InvalidDataException("The downloaded audio header did not match its format.");
                if (expected == "audio/wav" && (length < 44 || (long)BitConverter.ToUInt32(header, 4) + 8 != length)) throw new InvalidDataException("The WAV container length did not match.");
                if (expected == "audio/mp4")
                {
                    long size = ((long)header[0] << 24) | ((long)header[1] << 16) | ((long)header[2] << 8) | header[3];
                    if (length < 16 || size < 12 || size > length) throw new InvalidDataException("The M4A container header was incomplete.");
                }
                if (expected == "audio/ogg" && (count < 27 || length < 27 + header[26])) throw new InvalidDataException("The Ogg container header was incomplete.");
                if (expected == "audio/flac" && length < 42) throw new InvalidDataException("The FLAC stream header was incomplete.");
            }
        }
    }
}
