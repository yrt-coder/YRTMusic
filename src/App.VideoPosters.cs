// YRT-GPT. Generate saved-video previews from the local MP4 on a background thread.
using System;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private Task<Image> GetDownloadedVideoPosterAsync(DownloadedVideoRecord video, CancellationToken token)
        {
            return Task.Run(() => service.LoadSavedVideoPosterAsync(video, token), token);
        }
    }

    public sealed partial class MusicService
    {
        private const int MaximumVideoPosterBytes = 256 * 1024;
        private readonly SemaphoreSlim videoPosterSlot = new SemaphoreSlim(1, 1);

        internal async Task<Image> LoadSavedVideoPosterAsync(DownloadedVideoRecord video, CancellationToken token)
        {
            await videoPosterSlot.WaitAsync(token).ConfigureAwait(false);
            try
            {
                if (video == null || String.IsNullOrEmpty(video.FilePath)) return null;
                var input = new FileInfo(video.FilePath);
                if (!input.Exists || !String.Equals(input.Extension, ".mp4", StringComparison.OrdinalIgnoreCase)) return null;
                string identity = input.FullName.ToUpperInvariant() + "\n" +
                    input.Length.ToString(CultureInfo.InvariantCulture) + "\n" +
                    input.LastWriteTimeUtc.Ticks.ToString(CultureInfo.InvariantCulture);
                string key;
                using (SHA256 sha = SHA256.Create())
                    key = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(identity))).Replace("-", "");
                string cache = Path.Combine(dataDir, "video-posters", key + ".png");
                Image cached = TryReadVideoPoster(cache);
                if (cached != null) return cached;

                double duration = video.DurationSeconds.GetValueOrDefault();
                double sample = duration > 0 && !Double.IsInfinity(duration) ? Math.Min(3, duration * .25) : 0;
                using (var bounded = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    bounded.CancelAfter(TimeSpan.FromSeconds(8));
                    string ffmpeg = youtube.ValidateExecutable("ffmpeg.exe");
                    byte[] bytes = await AudioMetadata.ExtractLocalVideoPosterAsync(input.FullName, ffmpeg,
                        sample, MaximumVideoPosterBytes, bounded.Token).ConfigureAwait(false);
                    token.ThrowIfCancellationRequested();
                    Image poster = DecodeVideoPoster(bytes);
                    if (poster != null) SaveVideoPoster(cache, bytes);
                    return poster;
                }
            }
            catch (OperationCanceledException) { token.ThrowIfCancellationRequested(); return null; }
            catch (InvalidDataException) { return null; }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
            catch (Win32Exception) { return null; }
            catch (ArgumentException) { return null; }
            catch (TimeoutException) { return null; }
            finally { videoPosterSlot.Release(); }
        }

        private static Image TryReadVideoPoster(string path)
        {
            try
            {
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    if (stream.Length <= 0 || stream.Length > MaximumVideoPosterBytes) return null;
                    using (var reader = new BinaryReader(stream))
                        return DecodeVideoPoster(reader.ReadBytes((int)stream.Length));
                }
            }
            catch (IOException) { return null; }
            catch (UnauthorizedAccessException) { return null; }
        }

        private static Image DecodeVideoPoster(byte[] bytes)
        {
            int width, height;
            if (!TrackArtworkImage.TryDimensions(bytes, out width, out height) ||
                width < 1 || height < 1 || width > 320 || height > 180) return null;
            try
            {
                using (var stream = new MemoryStream(bytes, false))
                using (Image decoded = Image.FromStream(stream, false, true))
                    return decoded.Width == width && decoded.Height == height ? new Bitmap(decoded) : null;
            }
            catch (ArgumentException) { return null; }
            catch (System.Runtime.InteropServices.ExternalException) { return null; }
        }

        private static void SaveVideoPoster(string path, byte[] bytes)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllBytes(temporary, bytes);
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}

