// YRT-GPT. Short-lived artwork processes use redirected streams, without an exposed service.
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.Globalization;
using System.IO;
using System.Net;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    internal static class ArtworkLoaderProcess
    {
        internal const string Argument = "--artwork-load-worker";
        private const int MaximumOutputCharacters = 640 * 1024;

        internal static void Run()
        {
            string source = Console.ReadLine(), address = Console.ReadLine();
            string verified = TrackArtworkSource.Address(new MusicItem { SourcePage = source }, address);
            if (verified == null) return;
            try
            {
                using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(9)))
                using (Bitmap bitmap = TrackArtworkImage.DownloadAsync(verified, deadline.Token).GetAwaiter().GetResult())
                {
                    if (bitmap == null) return;
                    using (var output = new MemoryStream())
                    {
                        bitmap.Save(output, ImageFormat.Png);
                        Console.WriteLine(Convert.ToBase64String(output.ToArray()));
                    }
                }
            }
            catch (WebException failure)
            {
                var response = failure.Response as HttpWebResponse;
                if (response != null)
                {
                    using (response)
                    {
                        DateTime? waitUntil = ArtworkSourceAttentionException.GetWaitUntil(response);
                        if (waitUntil.HasValue) Console.WriteLine("WAIT " + waitUntil.Value.Ticks.ToString(CultureInfo.InvariantCulture));
                    }
                }
            }
            catch (IOException) { }
            catch (OperationCanceledException) { }
            catch (ArgumentException) { }
        }

        internal static async Task<Bitmap> LoadAsync(string source, string address, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            using (var child = new Process
            {
                StartInfo = new ProcessStartInfo(typeof(ArtworkLoaderProcess).Assembly.Location, Argument)
                {
                    CreateNoWindow = true, UseShellExecute = false, WindowStyle = ProcessWindowStyle.Hidden,
                    RedirectStandardInput = true, RedirectStandardOutput = true
                }
            })
            {
                deadline.CancelAfter(TimeSpan.FromSeconds(12));
                if (!child.Start()) return null;
                using (deadline.Token.Register(delegate { Stop(child); }))
                {
                    try
                    {
                        await child.StandardInput.WriteLineAsync(source).ConfigureAwait(false);
                        await child.StandardInput.WriteLineAsync(address).ConfigureAwait(false);
                        child.StandardInput.Close();
                        char[] buffer = new char[8192];
                        var output = new System.Text.StringBuilder();
                        while (true)
                        {
                            int received = await child.StandardOutput.ReadAsync(buffer, 0, buffer.Length).ConfigureAwait(false);
                            deadline.Token.ThrowIfCancellationRequested();
                            if (received == 0) break;
                            if (output.Length + received > MaximumOutputCharacters) return null;
                            output.Append(buffer, 0, received);
                        }
                        string line = output.ToString().Trim();
                        long ticks;
                        if (line.StartsWith("WAIT ", StringComparison.Ordinal) &&
                            Int64.TryParse(line.Substring(5), NumberStyles.None, CultureInfo.InvariantCulture, out ticks) &&
                            ticks > 0 && ticks <= DateTime.MaxValue.Ticks)
                            throw new ArtworkSourceAttentionException(new DateTime(ticks, DateTimeKind.Utc));
                        if (line.Length == 0 || !child.WaitForExit(500) || child.ExitCode != 0) return null;
                        return TrackArtworkImage.Decode(Convert.FromBase64String(line));
                    }
                    finally
                    {
                        Stop(child);
                        child.WaitForExit(500);
                    }
                }
            }
        }

        private static void Stop(Process child)
        {
            try { if (!child.HasExited) child.Kill(); }
            catch (InvalidOperationException) { }
            catch (Win32Exception) { }
        }
    }

    internal sealed class ArtworkSourceAttentionException : IOException
    {
        internal DateTime WaitUntilUtc { get; private set; }
        internal ArtworkSourceAttentionException(DateTime waitUntilUtc) { WaitUntilUtc = waitUntilUtc; }

        internal static DateTime? GetWaitUntil(HttpWebResponse response)
        {
            if (response.StatusCode == HttpStatusCode.Forbidden) return DateTime.MaxValue;
            if ((int)response.StatusCode != 429) return null;
            DateTime now = DateTime.UtcNow;
            DateTime defaultWait = now.AddMinutes(8);
            string retryAfter = response.Headers["Retry-After"];
            DateTime retry;
            long seconds;
            if (Int64.TryParse(retryAfter, NumberStyles.None, CultureInfo.InvariantCulture, out seconds))
            {
                long maximum = (DateTime.MaxValue.Ticks - now.Ticks) / TimeSpan.TicksPerSecond;
                retry = seconds > maximum ? DateTime.MaxValue : now.AddTicks(seconds * TimeSpan.TicksPerSecond);
            }
            else
            {
                DateTimeOffset date;
                if (!DateTimeOffset.TryParse(retryAfter, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out date))
                    return defaultWait;
                retry = date.UtcDateTime;
            }
            return retry > defaultWait ? retry : defaultWait;
        }
    }
}
