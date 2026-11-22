// YRT-GPT. User-selected music output is distinct from encrypted preview cache.
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    public static class YouTubeDownload
    {
        public static async Task<string> SaveAsync(MusicItem item, string output, bool original,
            AudioResponse source, YouTubeClient components, CancellationToken token, Action<long, long> progress)
        {
            if (item == null || source == null || components == null) throw new ArgumentNullException();
            string directory = Path.GetFullPath(output);
            Directory.CreateDirectory(directory);
            string extension = original ? ".m4a" : ".mp3";
            int maxStem = Math.Min(150, 235 - directory.Length - extension.Length - 10);
            if (maxStem < 8) throw new PathTooLongException(I18n.T("Choose a shorter music folder path."));
            string stem = DirectAudioDownload.SafeStem(item.Title + (String.IsNullOrWhiteSpace(item.Artist) ? "" : " - " + item.Artist), maxStem);
            string temporary = Path.Combine(directory, ".yrt-" + Guid.NewGuid().ToString("N") + ".part");
            bool owned = false;
            try
            {
                using (FileStream file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, original ? FileShare.None : FileShare.ReadWrite, 65536, true))
                {
                    owned = true;
                    if (original) await CopyAsync(source.Stream, file, source.Length, progress, token).ConfigureAwait(false);
                    else await ConvertMp3Async(source, temporary, components.ValidateExecutable("ffmpeg.exe"), progress, token).ConfigureAwait(false);
                    await file.FlushAsync(token).ConfigureAwait(false);
                }
                token.ThrowIfCancellationRequested();
                if (original)
                {
                    using (FileStream input = File.OpenRead(temporary))
                    { byte[] header = new byte[64]; int read = input.Read(header, 0, header.Length); if (AudioSources.DetectMime(header, read) != "audio/mp4" || input.Length < 16) throw new InvalidDataException(I18n.T("The source did not return complete M4A audio.")); }
                }
                else { string reason; if (!SongTools.IsMp3(temporary, out reason)) throw new InvalidDataException(I18n.T("MP3 conversion did not produce valid audio.")); }
                await AudioIntegrityVerifier.VerifyAsync(temporary, components.ValidateExecutable("ffprobe.exe"), item.DurationSeconds, token).ConfigureAwait(false);
                for (int index = 1; index <= 10000; index++)
                {
                    token.ThrowIfCancellationRequested();
                    string path = Path.Combine(directory, stem + (index == 1 ? "" : " (" + index.ToString(CultureInfo.InvariantCulture) + ")") + extension);
                    try { File.Move(temporary, path); owned = false; return path; }
                    catch (IOException) { if (File.Exists(path) || Directory.Exists(path)) continue; throw; }
                }
                throw new IOException(I18n.T("No unused music filename is available."));
            }
            finally { if (owned) try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { } }
        }

        private static async Task CopyAsync(Stream source, Stream destination, long? length, Action<long, long> progress, CancellationToken token)
        {
            byte[] buffer = new byte[65536]; long received = 0;
            try
            {
                if (progress != null) progress(0, length ?? 0);
                for (;;)
                {
                    token.ThrowIfCancellationRequested();
                    int count = await source.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false);
                    if (count == 0) break;
                    received = checked(received + count);
                    if (received > AudioSources.MaximumTrackBytes || length.HasValue && received > length.Value) throw new InvalidDataException(I18n.T("The audio response length did not match."));
                    await destination.WriteAsync(buffer, 0, count, token).ConfigureAwait(false);
                    if (progress != null) progress(received, length ?? 0);
                }
                if (received == 0 || length.HasValue && received != length.Value) throw new InvalidDataException(I18n.T("The audio response length did not match."));
            }
            finally { Array.Clear(buffer, 0, buffer.Length); }
        }

        private static async Task ConvertMp3Async(AudioResponse audio, string ownedOutput, string executable, Action<long, long> progress, CancellationToken token)
        {
            using (var timeout = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (var process = new Process())
            {
                timeout.CancelAfter(TimeSpan.FromMinutes(20));
                process.StartInfo = new ProcessStartInfo { FileName = executable,
                    Arguments = "-hide_banner -loglevel error -nostdin -i pipe:0 -map 0:a:0 -vn -c:a libmp3lame -q:a 2 -write_xing 1 -f mp3 -y \"" + ownedOutput + "\"",
                    UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden,
                    RedirectStandardInput = true, RedirectStandardError = true };
                if (!process.Start()) throw new IOException(I18n.T("The audio converter could not start."));
                using (timeout.Token.Register(delegate { try { if (!process.HasExited) process.Kill(); } catch { } }))
                {
                    Task errors = DrainErrorsAsync(process.StandardError);
                    Task write = Task.Run(async delegate
                    {
                        try { await CopyAsync(audio.Stream, process.StandardInput.BaseStream, audio.Length, progress, timeout.Token).ConfigureAwait(false); }
                        finally { try { process.StandardInput.Close(); } catch { } }
                    });
                    Task exited = Task.Run((Action)process.WaitForExit);
                    try
                    {
                        Task first = await Task.WhenAny(write, exited).ConfigureAwait(false);
                        if (first.IsFaulted || first.IsCanceled) timeout.Cancel();
                        await Task.WhenAll(write, exited).ConfigureAwait(false);
                        await errors.ConfigureAwait(false);
                        timeout.Token.ThrowIfCancellationRequested();
                        if (process.ExitCode != 0) throw new InvalidDataException(I18n.T("The audio converter could not read this source. Try the original format."));
                        if (new FileInfo(ownedOutput).Length > AudioSources.MaximumTrackBytes) throw new InvalidDataException("Converted audio exceeds the size limit.");
                    }
                    catch { try { if (!process.HasExited) process.Kill(); } catch { } token.ThrowIfCancellationRequested(); throw; }
                }
            }
        }
        private static async Task CopyConvertedAsync(Stream input, Stream output, CancellationToken token)
        {
            byte[] buffer = new byte[65536]; long received = 0;
            try
            {
                for (;;) { int count = await input.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false); if (count == 0) return; received += count; if (received > AudioSources.MaximumTrackBytes) throw new InvalidDataException("Converted audio exceeds the size limit."); await output.WriteAsync(buffer, 0, count, token).ConfigureAwait(false); }
            }
            finally { Array.Clear(buffer, 0, buffer.Length); }
        }
        private static async Task DrainErrorsAsync(StreamReader errors)
        { char[] buffer = new char[2048]; while (await errors.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false) != 0) { } Array.Clear(buffer, 0, buffer.Length); }
    }
}
