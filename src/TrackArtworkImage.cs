// YRT-GPT. Bounded, optional image decoding away from playback and the UI thread.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    internal static class TrackArtworkImage
    {
        private const int MaximumBytes = 2 * 1024 * 1024;
        private const int MaximumDimension = 2048;
        internal const int DisplayDimension = 192;
        private const int MaximumCachedImages = 256;
        private const int MaximumCachedImageBytes = 256 * 1024;
        private static readonly object CacheWriteGate = new object();

        private static string CachePath(string directory, string address)
        {
            using (var hash = SHA256.Create())
                return Path.Combine(directory, BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(address)))
                    .Replace("-", "").ToLowerInvariant() + ".png");
        }

        internal static Bitmap ReadCache(string directory, string address)
        {
            try
            {
                using (var input = File.OpenRead(CachePath(directory, address)))
                {
                    if (input.Length < 24 || input.Length > MaximumCachedImageBytes) return null;
                    byte[] bytes = new byte[(int)input.Length];
                    int offset = 0;
                    while (offset < bytes.Length)
                    {
                        int read = input.Read(bytes, offset, bytes.Length - offset);
                        if (read == 0) return null;
                        offset += read;
                    }
                    return Decode(bytes);
                }
            }
            catch (Exception) { return null; }
        }

        internal static void WriteCache(string directory, string address, Bitmap image)
        {
            string path = CachePath(directory, address);
            string pending = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                lock (CacheWriteGate)
                {
                    Directory.CreateDirectory(directory);
                    image.Save(pending, ImageFormat.Png);
                    if (File.Exists(path)) File.Replace(pending, path, null);
                    else File.Move(pending, path);
                    foreach (FileInfo excess in new DirectoryInfo(directory).EnumerateFiles("*.png")
                        .Where(file => file.Name.Length == 68 && file.Name.Take(64).All(Uri.IsHexDigit))
                        .OrderByDescending(file => file.LastWriteTimeUtc).Skip(MaximumCachedImages))
                        excess.Delete();
                }
            }
            catch (Exception) { /* The cover can still be displayed when optional disk storage is unavailable. */ }
            finally
            {
                try { File.Delete(pending); }
                catch (Exception) { }
            }
        }

        internal static async Task<Bitmap> DownloadAsync(string validatedAddress, CancellationToken token)
        {
            byte[] bytes = await DownloadOriginalAsync(validatedAddress, token).ConfigureAwait(false);
            return bytes == null ? null : Decode(bytes);
        }

        internal static async Task<byte[]> DownloadOriginalAsync(string validatedAddress, CancellationToken token)
        {
            using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
            {
                deadline.CancelAfter(8000);
                CancellationToken active = deadline.Token;
                HttpWebRequest request = (HttpWebRequest)WebRequest.Create(validatedAddress);
                request.Method = "GET";
                request.AllowAutoRedirect = false;
                request.Credentials = null;
                request.UseDefaultCredentials = false;
                request.Accept = "image/jpeg,image/png";
                using (active.Register(request.Abort))
                using (var response = (HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false))
                {
                    string mediaType = (response.ContentType ?? "").Split(';')[0].Trim();
                    if (response.StatusCode != HttpStatusCode.OK || response.ContentLength > MaximumBytes ||
                        !(mediaType.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase) ||
                          mediaType.Equals("image/png", StringComparison.OrdinalIgnoreCase))) return null;
                    using (Stream body = response.GetResponseStream())
                    using (var data = new MemoryStream())
                    {
                        if (body == null) return null;
                        var buffer = new byte[16384];
                        for (;;)
                        {
                            int read = await body.ReadAsync(buffer, 0, buffer.Length, active).ConfigureAwait(false);
                            if (read == 0) break;
                            if (data.Length + read > MaximumBytes) return null;
                            data.Write(buffer, 0, read);
                        }
                        active.ThrowIfCancellationRequested();
                        return data.ToArray();
                    }
                }
            }
        }

        internal static Bitmap Decode(byte[] bytes)
        {
            int width, height;
            if (bytes == null || bytes.Length > MaximumBytes || !TryDimensions(bytes, out width, out height) ||
                width <= 0 || height <= 0 || width > MaximumDimension || height > MaximumDimension) return null;
            using (var input = new MemoryStream(bytes, false))
            using (Image decoded = Image.FromStream(input, false, true))
            {
                if (decoded.Width != width || decoded.Height != height) return null;
                var output = new Bitmap(DisplayDimension, DisplayDimension, PixelFormat.Format32bppPArgb);
                try
                {
                    int side = Math.Min(width, height);
                    using (Graphics graphics = Graphics.FromImage(output))
                    {
                        graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                        graphics.DrawImage(decoded, new Rectangle(0, 0, DisplayDimension, DisplayDimension),
                            new Rectangle((width - side) / 2, (height - side) / 2, side, side), GraphicsUnit.Pixel);
                    }
                    return output;
                }
                catch
                {
                    output.Dispose();
                    throw;
                }
            }
        }

        internal static bool TryDimensions(byte[] bytes, out int width, out int height)
        {
            width = height = 0;
            if (bytes.Length >= 24 && bytes[0] == 0x89 && bytes[1] == 0x50 && bytes[2] == 0x4e && bytes[3] == 0x47 &&
                bytes[4] == 0x0d && bytes[5] == 0x0a && bytes[6] == 0x1a && bytes[7] == 0x0a &&
                bytes[12] == 0x49 && bytes[13] == 0x48 && bytes[14] == 0x44 && bytes[15] == 0x52)
            {
                width = BigEndianInt32(bytes, 16);
                height = BigEndianInt32(bytes, 20);
                return true;
            }
            if (bytes.Length < 4 || bytes[0] != 0xff || bytes[1] != 0xd8) return false;
            int offset = 2;
            while (offset + 4 <= bytes.Length)
            {
                if (bytes[offset++] != 0xff) return false;
                while (offset < bytes.Length && bytes[offset] == 0xff) offset++;
                if (offset + 2 >= bytes.Length) return false;
                int marker = bytes[offset++];
                if (marker == 0xda || marker == 0xd9) return false;
                int length = (bytes[offset] << 8) | bytes[offset + 1];
                if (length < 2 || length > bytes.Length - offset) return false;
                if (marker >= 0xc0 && marker <= 0xcf && marker != 0xc4 && marker != 0xc8 && marker != 0xcc)
                {
                    if (length < 8) return false;
                    height = (bytes[offset + 3] << 8) | bytes[offset + 4];
                    width = (bytes[offset + 5] << 8) | bytes[offset + 6];
                    return true;
                }
                offset += length;
            }
            return false;
        }

        private static int BigEndianInt32(byte[] bytes, int offset)
        {
            return (bytes[offset] << 24) | (bytes[offset + 1] << 16) | (bytes[offset + 2] << 8) | bytes[offset + 3];
        }
    }
}
