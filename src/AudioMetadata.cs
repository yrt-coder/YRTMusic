// YRT-GPT. Preserve source tags and artwork without consulting another network source.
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
    internal sealed class AudioMetadata
    {
        internal readonly Dictionary<string, string> Tags = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        internal string Container, Codec, VideoCodec;
        internal long AudioPackets, VideoPackets;
        internal double DurationSeconds;
        internal int PictureStream = -1, Width, Height, SampleRate;
        internal bool AddedSourceFields;
        internal byte[] Picture;
        internal string PictureMime;

        internal static async Task<AudioMetadata> ReadAsync(string url, string probe, MusicItem item, CancellationToken token)
        {
            Uri input = new Uri(url); if (input.Scheme != "http" || input.Host != "127.0.0.1") throw new ArgumentException("An owned local audio ticket is required.");
            return await ReadCoreAsync(url, probe, item, "http,tcp,file,pipe", token).ConfigureAwait(false);
        }
        internal static Task<AudioMetadata> ReadFileAsync(string file, string verifiedProbe, CancellationToken token)
        {
            if (!Path.IsPathRooted(file) || !File.Exists(file)) throw new ArgumentException("A complete local music file is required.");
            return ReadCoreAsync(Path.GetFullPath(file), verifiedProbe, null, "file,pipe", token);
        }
        internal static Task<AudioMetadata> ReadVideoFileAsync(string file, string verifiedProbe, CancellationToken token)
        {
            if (!Path.IsPathRooted(file) || !File.Exists(file)) throw new ArgumentException("A complete local video file is required.");
            return ReadCoreAsync(Path.GetFullPath(file), verifiedProbe, null, "file,pipe", token, true);
        }
        private static async Task<AudioMetadata> ReadCoreAsync(string input, string probe, MusicItem item, string protocols, CancellationToken token, bool countVideoPackets = false)
        {
            string packetCount = countVideoPackets ? " -f mov -count_packets" : "";
            string json = Encoding.UTF8.GetString(await RunAsync(probe, "-v error -protocol_whitelist " + protocols + " -rw_timeout 15000000" + packetCount + " -i " + Quote(input) + " -show_entries format=format_name,duration:format_tags:stream=index,codec_name,codec_type,width,height,nb_read_packets,sample_rate:stream_tags:stream_disposition=attached_pic -of json", 4 * 1024 * 1024, token).ConfigureAwait(false));
            var root = new JavaScriptSerializer { MaxJsonLength = 4 * 1024 * 1024 }.Deserialize<Dictionary<string, object>>(json);
            var result = new AudioMetadata(); object value;
            Dictionary<string, object> format = root.TryGetValue("format", out value) ? value as Dictionary<string, object> : null;
            if (format != null) { result.Container = Text(format, "format_name"); result.AddTags(format); Double.TryParse(Text(format, "duration"), NumberStyles.Float, CultureInfo.InvariantCulture, out result.DurationSeconds); }
            if (root.TryGetValue("streams", out value)) foreach (object raw in (IEnumerable)value)
            {
                var stream = raw as Dictionary<string, object>; if (stream == null) continue;
                string type = Text(stream, "codec_type");
                if (type == "audio" && result.Codec == null)
                {
                    result.Codec = Text(stream, "codec_name");
                    Int32.TryParse(Text(stream, "sample_rate"), NumberStyles.None, CultureInfo.InvariantCulture, out result.SampleRate);
                    if (countVideoPackets) Int64.TryParse(Text(stream, "nb_read_packets"), NumberStyles.None, CultureInfo.InvariantCulture, out result.AudioPackets);
                    result.AddTags(stream);
                }
                var disposition = stream.TryGetValue("disposition", out value) ? value as Dictionary<string, object> : null;
                if (countVideoPackets && type == "video" && result.VideoCodec == null &&
                    (disposition == null || Text(disposition, "attached_pic") != "1"))
                {
                    result.VideoCodec = Text(stream, "codec_name");
                    Int64.TryParse(Text(stream, "nb_read_packets"), NumberStyles.None, CultureInfo.InvariantCulture, out result.VideoPackets);
                }
                if (type == "video" && result.PictureStream < 0 && disposition != null && Text(disposition, "attached_pic") == "1")
                {
                    result.PictureStream = Int32.Parse(Text(stream, "index"), CultureInfo.InvariantCulture);
                    Int32.TryParse(Text(stream, "width"), out result.Width); Int32.TryParse(Text(stream, "height"), out result.Height);
                }
            }
            if (item != null) { result.Fill("title", item.Title); result.Fill("artist", item.Artist); }
            return result;
        }
        private void AddTags(Dictionary<string, object> source)
        {
            object raw; var tags = source.TryGetValue("tags", out raw) ? raw as Dictionary<string, object> : null;
            if (tags == null) return;
            foreach (var entry in tags)
            {
                string value = Convert.ToString(entry.Value, CultureInfo.InvariantCulture);
                if (!String.IsNullOrWhiteSpace(value) && !Tags.ContainsKey(entry.Key)) Tags.Add(entry.Key, value);
            }
        }
        private void Fill(string key, string value)
        {
            string old; if (!String.IsNullOrWhiteSpace(value) && (!Tags.TryGetValue(key, out old) || String.IsNullOrWhiteSpace(old))) { Tags[key] = value; AddedSourceFields = true; }
        }
        private static string Text(Dictionary<string, object> value, string key) { object raw; return value.TryGetValue(key, out raw) ? Convert.ToString(raw, CultureInfo.InvariantCulture) : null; }

        internal async Task ReadPictureAsync(string url, string ffmpeg, CancellationToken token)
        {
            if (PictureStream < 0) return;
            // Preserve original PNG/JPEG bytes, without adding an image encoder dependency.
            Picture = await RunAsync(ffmpeg, "-v error -nostdin -protocol_whitelist http,tcp,file,pipe -rw_timeout 15000000 -i " + Quote(url) + " -map 0:" + PictureStream.ToString(CultureInfo.InvariantCulture) + " -frames:v 1 -c:v copy -f image2pipe pipe:1", 16 * 1024 * 1024, token).ConfigureAwait(false);
            if (Picture.Length >= 24 && Picture[0] == 137 && Picture[1] == 80 && Picture[2] == 78 && Picture[3] == 71)
            { PictureMime = "image/png"; Width = Big32(Picture, 16); Height = Big32(Picture, 20); }
            else if (Picture.Length >= 4 && Picture[0] == 255 && Picture[1] == 216)
            {
                PictureMime = "image/jpeg";
                for (int at = 2; at + 9 <= Picture.Length;)
                {
                    if (Picture[at++] != 255) break; byte marker = Picture[at++]; while (marker == 255 && at < Picture.Length) marker = Picture[at++];
                    if (marker == 216 || marker == 1 || marker >= 208 && marker <= 215) continue;
                    int size = (Picture[at] << 8) | Picture[at + 1]; if (size < 2 || at + size > Picture.Length) break;
                    if (marker >= 192 && marker <= 207 && marker != 196 && marker != 200 && marker != 204) { Height = (Picture[at + 3] << 8) | Picture[at + 4]; Width = (Picture[at + 5] << 8) | Picture[at + 6]; break; }
                    at += size;
                }
            }
            else throw new InvalidDataException("The source artwork format is not supported by the selected music container.");
            if (Width <= 0 || Height <= 0) throw new InvalidDataException("The source artwork dimensions are invalid.");
        }

        internal static Task<byte[]> ReadFileThumbnailAsync(string file, int pictureStream, string verifiedFfmpeg, CancellationToken token)
        {
            if (!Path.IsPathRooted(file) || pictureStream < 0) throw new ArgumentException("A local attached artwork stream is required.");
            // Decode and downscale inside the bounded worker. Only this exact attached stream is read.
            string filters = "crop=min(iw\\,ih):min(iw\\,ih),scale=" + TrackArtworkImage.DisplayDimension + ":" +
                TrackArtworkImage.DisplayDimension + ":flags=lanczos";
            return RunAsync(verifiedFfmpeg, "-v error -nostdin -protocol_whitelist file,pipe -i " + Quote(file) +
                " -map 0:" + pictureStream.ToString(CultureInfo.InvariantCulture) + " -frames:v 1 -vf " + Quote(filters) +
                " -threads 1 -c:v png -f image2pipe pipe:1", 512 * 1024, token);
        }
        internal void WriteFfmetadata(string path, bool oggPicture, bool id3v1)
        {
            var text = new StringBuilder(";FFMETADATA1\n");
            foreach (var tag in Tags)
            {
                // These describe the old container/encoder, rather than the recording.
                if (tag.Key.Equals("major_brand", StringComparison.OrdinalIgnoreCase) || tag.Key.Equals("minor_version", StringComparison.OrdinalIgnoreCase) || tag.Key.Equals("compatible_brands", StringComparison.OrdinalIgnoreCase) || tag.Key.Equals("encoder", StringComparison.OrdinalIgnoreCase) || tag.Key.Equals("metadata_block_picture", StringComparison.OrdinalIgnoreCase)) continue;
                text.Append(Escape(id3v1 ? Id3v1Key(tag.Key) : tag.Key)).Append('=').Append(Escape(tag.Value)).Append('\n');
            }
            if (oggPicture && Picture != null) text.Append("METADATA_BLOCK_PICTURE=").Append(Convert.ToBase64String(FlacPicture())).Append('\n');
            File.WriteAllText(path, text.ToString(), new UTF8Encoding(false));
        }
        private static string Id3v1Key(string key)
        {
            // When ID3v2 is disabled, FFmpeg's ID3v1 writer consumes frame keys directly.
            switch (key.ToLowerInvariant())
            {
                case "title": return "TIT2";
                case "artist": return "TPE1";
                case "album": return "TALB";
                case "date": return "TDRC";
                case "year": return "TYER";
                case "track": return "TRCK";
                case "genre": return "TCON";
                default: return key;
            }
        }
        private static string Escape(string value) { return value.Replace("\\", "\\\\").Replace("=", "\\=").Replace(";", "\\;").Replace("#", "\\#").Replace("\r", "").Replace("\n", "\\\n").Replace("\0", ""); }
        private byte[] FlacPicture()
        {
            using (var memory = new MemoryStream())
            {
                Write32(memory, 3); byte[] mime = Encoding.ASCII.GetBytes(PictureMime); Write32(memory, mime.Length); memory.Write(mime, 0, mime.Length);
                Write32(memory, 0); Write32(memory, Width); Write32(memory, Height); Write32(memory, 32); Write32(memory, 0); Write32(memory, Picture.Length); memory.Write(Picture, 0, Picture.Length); return memory.ToArray();
            }
        }
        internal void WriteCompatibleId3(string file, AudioFormat format)
        {
            if (format != AudioFormat.Aac && format != AudioFormat.Wav) return;
            byte[] tag = Id3Tag();
            if (format == AudioFormat.Wav)
            {
                using (var stream = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                {
                    stream.Position = stream.Length; byte[] name = Encoding.ASCII.GetBytes("id3 "); stream.Write(name, 0, 4); byte[] size = BitConverter.GetBytes(tag.Length); stream.Write(size, 0, 4); stream.Write(tag, 0, tag.Length); if ((tag.Length & 1) != 0) stream.WriteByte(0);
                    // Current output is bounded below 4 GiB. FFmpeg may create RF64
                    // only for larger files; retain its ds64 chunk if present.
                    stream.Position = 0; byte[] header = new byte[4]; stream.Read(header, 0, 4);
                    if (Encoding.ASCII.GetString(header) == "RIFF") { byte[] length = BitConverter.GetBytes(checked((uint)(stream.Length - 8))); stream.Write(length, 0, 4); }
                }
            }
            else
            {
                string temporary = file + ".id3";
                bool owned = false;
                try
                {
                    using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        owned = true;
                        using (var input = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read)) { output.Write(tag, 0, tag.Length); input.CopyTo(output); }
                    }
                    File.Replace(temporary, file, null);
                    owned = false;
                }
                finally { if (owned && File.Exists(temporary)) File.Delete(temporary); }
            }
        }
        private byte[] Id3Tag()
        {
            var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase) { {"title","TIT2"},{"artist","TPE1"},{"album","TALB"},{"album_artist","TPE2"},{"albumartist","TPE2"},{"composer","TCOM"},{"genre","TCON"},{"track","TRCK"},{"disc","TPOS"},{"date","TDRC"},{"year","TDRC"},{"copyright","TCOP"},{"publisher","TPUB"} };
            using (var body = new MemoryStream())
            {
                var written = new HashSet<string>(StringComparer.Ordinal);
                foreach (var entry in Tags)
                {
                    string id; byte[] data;
                    if (known.TryGetValue(entry.Key, out id)) { if (!written.Add(id)) continue; data = Utf8Text(entry.Value); }
                    else { id = "TXXX"; data = Utf8Text(entry.Key + "\0" + entry.Value); }
                    Frame(body, id, data);
                }
                if (Picture != null)
                {
                    using (var image = new MemoryStream()) { image.WriteByte(3); byte[] mime = Encoding.ASCII.GetBytes(PictureMime); image.Write(mime, 0, mime.Length); image.WriteByte(0); image.WriteByte(3); image.WriteByte(0); image.Write(Picture, 0, Picture.Length); Frame(body, "APIC", image.ToArray()); }
                }
                byte[] content = body.ToArray();
                using (var result = new MemoryStream()) { byte[] header = { 73, 68, 51, 4, 0, 0 }; result.Write(header, 0, header.Length); SyncSafe(result, content.Length); result.Write(content, 0, content.Length); return result.ToArray(); }
            }
        }
        private static byte[] Utf8Text(string text) { byte[] value = Encoding.UTF8.GetBytes(text); byte[] result = new byte[value.Length + 1]; result[0] = 3; Buffer.BlockCopy(value, 0, result, 1, value.Length); return result; }
        private static void Frame(Stream output, string id, byte[] data) { byte[] name = Encoding.ASCII.GetBytes(id); output.Write(name, 0, 4); SyncSafe(output, data.Length); output.WriteByte(0); output.WriteByte(0); output.Write(data, 0, data.Length); }
        private static void SyncSafe(Stream output, int value) { if (value < 0 || value >= 1 << 28) throw new InvalidDataException("The audio metadata is too large."); output.WriteByte((byte)((value >> 21) & 127)); output.WriteByte((byte)((value >> 14) & 127)); output.WriteByte((byte)((value >> 7) & 127)); output.WriteByte((byte)(value & 127)); }
        private static void Write32(Stream output, int value) { output.WriteByte((byte)(value >> 24)); output.WriteByte((byte)(value >> 16)); output.WriteByte((byte)(value >> 8)); output.WriteByte((byte)value); }
        private static int Big32(byte[] value, int start) { return checked((value[start] << 24) | (value[start + 1] << 16) | (value[start + 2] << 8) | value[start + 3]); }
        internal static int Id3PrefixLength(byte[] value, int count)
        {
            if (value == null || count < 10 || value[0] != 'I' || value[1] != 'D' || value[2] != '3') return 0;
            if (value[3] < 2 || value[3] > 4 || value[4] == 255 || (value[6] | value[7] | value[8] | value[9]) >= 128) throw new InvalidDataException("The audio metadata header is invalid.");
            int size = (value[6] << 21) | (value[7] << 14) | (value[8] << 7) | value[9];
            if (size > 32 * 1024 * 1024) throw new InvalidDataException("The audio metadata header is too large.");
            return checked(10 + size + (value[3] == 4 && (value[5] & 16) != 0 ? 10 : 0));
        }
        private static string Quote(string value) { if (value == null || value.IndexOfAny(new[] { '\r', '\n', '\0', '"' }) >= 0) throw new ArgumentException("Invalid metadata tool argument."); return "\"" + value + "\""; }
        internal static Task<byte[]> ExtractLocalVideoPosterAsync(string path, string verifiedFfmpeg,
            double seconds, int maximum, CancellationToken token)
        {
            return RunAsync(verifiedFfmpeg, "-v error -nostdin -protocol_whitelist file,pipe -f mov -ss " +
                seconds.ToString("0.###", CultureInfo.InvariantCulture) + " -threads 1 -i " + Quote(path) +
                " -map 0:V:0 -an -sn -dn -frames:v 1 -filter_threads 1 -vf " +
                Quote("scale=320:180:force_original_aspect_ratio=decrease,setsar=1") +
                " -threads 1 -c:v png -f image2pipe pipe:1", maximum, token);
        }

        private static async Task<byte[]> RunAsync(string tool, string arguments, int maximum, CancellationToken token)
        {
            using (var process = new Process())
            using (var lifetime = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                lifetime.CancelAfter(TimeSpan.FromMinutes(2));
                process.StartInfo = new ProcessStartInfo { FileName = tool, Arguments = arguments, UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, RedirectStandardOutput = true, RedirectStandardError = true, StandardErrorEncoding = Encoding.UTF8 };
                if (!process.Start()) throw new IOException("The audio metadata tool could not start.");
                using (lifetime.Token.Register(delegate { try { if (!process.HasExited) process.Kill(); } catch { } }))
                using (var memory = new MemoryStream())
                {
                    Task<string> errors = ReadDiagnosticsAsync(process.StandardError);
                    StopOnFault(errors, process);
                    try
                    {
                        byte[] buffer = new byte[65536];
                        for (;;) { int read = await process.StandardOutput.BaseStream.ReadAsync(buffer, 0, buffer.Length, lifetime.Token).ConfigureAwait(false); if (read == 0) break; if (memory.Length + read > maximum) throw new InvalidDataException("The source metadata exceeds the supported size."); await memory.WriteAsync(buffer, 0, read, lifetime.Token).ConfigureAwait(false); }
                        await Task.Run((Action)process.WaitForExit).ConfigureAwait(false); string diagnostic = await errors.ConfigureAwait(false); token.ThrowIfCancellationRequested();
                        if (lifetime.IsCancellationRequested) throw new TimeoutException("Reading the source metadata timed out.");
                        if (process.ExitCode != 0 || !String.IsNullOrWhiteSpace(diagnostic)) throw new InvalidDataException("The source metadata could not be read."); return memory.ToArray();
                    }
                    finally { try { if (!process.HasExited) process.Kill(); } catch { } }
                }
            }
        }
        private static void StopOnFault(Task task, Process process)
        { task.ContinueWith(delegate(Task completed) { if (completed.IsFaulted) { var ignored = completed.Exception; try { if (!process.HasExited) process.Kill(); } catch { } } }, TaskScheduler.Default); }
        private static async Task<string> ReadDiagnosticsAsync(StreamReader reader)
        {
            var text = new StringBuilder(); char[] buffer = new char[1024];
            for (;;) { int count = await reader.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false); if (count == 0) return text.ToString(); if (text.Length + count > 8192) throw new InvalidDataException("The source metadata returned excessive diagnostic data."); text.Append(buffer, 0, count); }
        }
    }
}
