// YRT-GPT. Authenticated encrypted audio blocks; plaintext is only read into memory.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace YrtMusic
{
    internal static class EncryptedAudioFile
    {
        internal const int ChunkSize = 256 * 1024;
        internal const int HeaderSize = 16 * 1024;
        private const int TagSize = 32;
        private const int FullRecordSize = 4 + 16 + 4 + ChunkSize + 16 + TagSize;
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("YRTC132A");
        private static readonly byte[] BlobMagic = Encoding.ASCII.GetBytes("YRTIDX01");
        private static readonly byte[] BlockDomain = Encoding.ASCII.GetBytes("YRT audio block 1");

        private sealed class MetadataRecord
        {
            public string ProviderId;
            public string TrackId;
            public string VariantId;
            public string Title;
            public string Artist;
            public string MimeType;
            public string ContentSha256;
        }
        private sealed class Header
        {
            internal byte[] Nonce, IdentityDigest;
            internal int Chunks;
            internal AudioCacheEntryInfo Entry;
        }

        internal static long StoredLength(long plainLength)
        {
            if (plainLength <= 0) throw new InvalidDataException("Empty audio cannot be cached.");
            long chunks = (plainLength - 1) / ChunkSize + 1;
            if (chunks > Int32.MaxValue) throw new InvalidDataException("The audio is too large for this cache format.");
            int last = (int)(plainLength - (chunks - 1) * ChunkSize);
            return checked(HeaderSize + (chunks - 1) * FullRecordSize + 4 + 16 + 4 + CipherLength(last) + TagSize);
        }

        internal static async Task<AudioCacheEntryInfo> WriteAsync(string path, CacheWriteMetadata metadata, CacheKeyMaterial keys,
            DateTime createdUtc, Stream input, Action<long> reserveBytes, CancellationToken token)
        {
            if (input == null || !input.CanRead) throw new ArgumentException("A readable input stream is required.", "input");
            byte[] buffer = new byte[ChunkSize], nonce = CacheKeyVault.Random(16), identity = CacheKeyVault.IdentityDigest(keys, metadata.Identity);
            long length = 0;
            int chunks = 0;
            string contentHash;
            try
            {
                reserveBytes(HeaderSize);
                using (FileStream file = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024, FileOptions.Asynchronous))
                using (SHA256 hash = SHA256.Create())
                {
                    file.SetLength(HeaderSize); file.Position = HeaderSize;
                    while (true)
                    {
                        token.ThrowIfCancellationRequested();
                        int received = 0;
                        while (received < buffer.Length)
                        {
                            int count = await input.ReadAsync(buffer, received, buffer.Length - received, token).ConfigureAwait(false);
                            if (count == 0) break;
                            received += count;
                        }
                        if (received == 0) break;
                        token.ThrowIfCancellationRequested();
                        length = checked(length + received);
                        if (metadata.ExpectedLength.HasValue && length > metadata.ExpectedLength.Value) throw new InvalidDataException("The audio response is longer than its declared length.");
                        if (chunks == Int32.MaxValue) throw new InvalidDataException("The audio is too large for this cache format.");
                        hash.TransformBlock(buffer, 0, received, null, 0);
                        byte[] iv = CacheKeyVault.Random(16), cipher = Encrypt(keys.Encryption, iv, buffer, received);
                        byte[] tag = BlockTag(keys, nonce, identity, chunks, received, iv, cipher);
                        long nextLength = checked(file.Position + 4 + 16 + 4 + cipher.Length + tag.Length);
                        reserveBytes(nextLength);
                        byte[] prefix;
                        using (MemoryStream prefixStream = new MemoryStream())
                        using (BinaryWriter writer = new BinaryWriter(prefixStream))
                        { writer.Write(received); writer.Write(iv); writer.Write(cipher.Length); prefix = prefixStream.ToArray(); }
                        await file.WriteAsync(prefix, 0, prefix.Length, token).ConfigureAwait(false);
                        await file.WriteAsync(cipher, 0, cipher.Length, token).ConfigureAwait(false);
                        await file.WriteAsync(tag, 0, tag.Length, token).ConfigureAwait(false);
                        Array.Clear(buffer, 0, received);
                        chunks++;
                        if (received < buffer.Length) break;
                    }
                    if (length == 0) throw new InvalidDataException("Empty audio cannot be cached.");
                    if (metadata.ExpectedLength.HasValue && length != metadata.ExpectedLength.Value) throw new InvalidDataException("The audio response ended before its declared length.");
                    hash.TransformFinalBlock(new byte[0], 0, 0); contentHash = CacheKeyVault.Hex(hash.Hash);
                    var entry = new AudioCacheEntryInfo { Identity = metadata.Identity, Title = metadata.Title, Artist = metadata.Artist,
                        MimeType = metadata.MimeType, Length = length, StoredBytes = file.Length, CreatedUtc = createdUtc,
                        LastUsedUtc = createdUtc, ContentSha256 = contentHash, FileId = CacheKeyVault.FileId(keys, metadata.Identity) };
                    byte[] header = CreateHeader(keys, entry, nonce, identity, chunks);
                    file.Position = 0;
                    await file.WriteAsync(header, 0, header.Length, token).ConfigureAwait(false);
                    await file.FlushAsync(token).ConfigureAwait(false); file.Flush(true);
                    if (file.Length != StoredLength(length)) throw new InvalidDataException("The encrypted audio length is inconsistent.");
                    token.ThrowIfCancellationRequested();
                    return entry;
                }
            }
            finally { Array.Clear(buffer, 0, buffer.Length); }
        }

        private static byte[] CreateHeader(CacheKeyMaterial keys, AudioCacheEntryInfo entry, byte[] nonce, byte[] identity, int chunks)
        {
            var metadata = new MetadataRecord { ProviderId = entry.Identity.ProviderId, TrackId = entry.Identity.TrackId,
                VariantId = entry.Identity.VariantId, Title = entry.Title, Artist = entry.Artist,
                MimeType = entry.MimeType, ContentSha256 = entry.ContentSha256 };
            byte[] clear = Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(metadata));
            byte[] iv = CacheKeyVault.Random(16), cipher;
            try { cipher = Encrypt(keys.Encryption, iv, clear, clear.Length); }
            finally { Array.Clear(clear, 0, clear.Length); }
            if (cipher.Length > HeaderSize - TagSize - 112) throw new InvalidDataException("Cache metadata exceeds the authenticated header limit.");
            byte[] header = new byte[HeaderSize];
            using (MemoryStream stream = new MemoryStream(header, true))
            using (BinaryWriter writer = new BinaryWriter(stream))
            {
                writer.Write(Magic); writer.Write(1); writer.Write(HeaderSize); writer.Write(ChunkSize); writer.Write(1);
                writer.Write(nonce); writer.Write(identity); writer.Write(entry.Length); writer.Write(chunks);
                writer.Write(entry.CreatedUtc.Ticks); writer.Write(iv); writer.Write(cipher.Length); writer.Write(cipher);
            }
            byte[] tag;
            using (HMACSHA256 mac = new HMACSHA256(keys.Authentication)) tag = mac.ComputeHash(header, 0, header.Length - TagSize);
            Buffer.BlockCopy(tag, 0, header, header.Length - TagSize, TagSize);
            return header;
        }

        internal static AudioCacheEntryInfo Inspect(string path, string expectedFileId, AudioCacheIdentity expectedIdentity, CacheKeyMaterial keys, bool verifyAllBlocks)
        {
            using (FileStream file = OpenFile(path))
            {
                Header header = ReadHeader(file, expectedFileId, expectedIdentity, keys);
                if (verifyAllBlocks)
                    for (int i = 0; i < header.Chunks; i++) ReadBlock(file, header, keys, i, false);
                return header.Entry.Copy();
            }
        }

        internal static Stream OpenRead(string path, string expectedFileId, AudioCacheIdentity expectedIdentity, CacheKeyMaterial keys, Action released)
        {
            FileStream file = OpenFile(path);
            try { return new DecryptedStream(file, ReadHeader(file, expectedFileId, expectedIdentity, keys), keys, released); }
            catch { file.Dispose(); throw; }
        }

        private static FileStream OpenFile(string path)
        { return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.RandomAccess); }

        private static Header ReadHeader(FileStream file, string expectedFileId, AudioCacheIdentity expectedIdentity, CacheKeyMaterial keys)
        {
            if (file.Length < HeaderSize + 72) throw new InvalidDataException("The encrypted audio is incomplete.");
            byte[] value = ReadExactly(file, HeaderSize), actualTag = new byte[TagSize], calculated;
            using (HMACSHA256 hmac = new HMACSHA256(keys.Authentication)) calculated = hmac.ComputeHash(value, 0, value.Length - TagSize);
            Buffer.BlockCopy(value, value.Length - TagSize, actualTag, 0, TagSize);
            if (!Equal(calculated, actualTag)) throw new CryptographicException("The encrypted audio header failed authentication.");
            using (MemoryStream stream = new MemoryStream(value, false))
            using (BinaryReader reader = new BinaryReader(stream))
            {
                if (!Equal(reader.ReadBytes(8), Magic) || reader.ReadInt32() != 1 || reader.ReadInt32() != HeaderSize || reader.ReadInt32() != ChunkSize || reader.ReadInt32() != 1)
                    throw new InvalidDataException("The encrypted audio format is unsupported.");
                var header = new Header { Nonce = reader.ReadBytes(16), IdentityDigest = reader.ReadBytes(32) };
                long length = reader.ReadInt64(); int chunks = reader.ReadInt32(); long ticks = reader.ReadInt64();
                byte[] iv = reader.ReadBytes(16); int metadataLength = reader.ReadInt32();
                if (length <= 0 || chunks <= 0 || (length - 1) / ChunkSize + 1 != chunks || file.Length != StoredLength(length) ||
                    ticks < DateTime.MinValue.Ticks || ticks > DateTime.MaxValue.Ticks || metadataLength < 16 || metadataLength % 16 != 0 || metadataLength > HeaderSize - TagSize - stream.Position)
                    throw new InvalidDataException("The authenticated audio length or metadata is invalid.");
                byte[] clear = Decrypt(keys.Encryption, iv, reader.ReadBytes(metadataLength));
                try
                {
                    MetadataRecord record = new JavaScriptSerializer().Deserialize<MetadataRecord>(new UTF8Encoding(false, true).GetString(clear));
                    if (record == null) throw new InvalidDataException("Encrypted audio metadata is missing.");
                    var identity = new AudioCacheIdentity(record.ProviderId, record.TrackId, record.VariantId);
                    var checkedMetadata = new CacheWriteMetadata(identity, record.Title, record.Artist, record.MimeType);
                    if (!Equal(header.IdentityDigest, CacheKeyVault.IdentityDigest(keys, identity)) ||
                        !String.Equals(CacheKeyVault.FileId(keys, identity), expectedFileId, StringComparison.Ordinal) ||
                        expectedIdentity != null && !identity.Equals(expectedIdentity) ||
                        record.ContentSha256 == null || !System.Text.RegularExpressions.Regex.IsMatch(record.ContentSha256, "^[a-f0-9]{64}$"))
                        throw new CryptographicException("Encrypted audio belongs to a different recording.");
                    header.Chunks = chunks;
                    header.Entry = new AudioCacheEntryInfo { Identity = identity, Title = checkedMetadata.Title, Artist = checkedMetadata.Artist,
                        MimeType = checkedMetadata.MimeType, Length = length, StoredBytes = file.Length,
                        CreatedUtc = new DateTime(ticks, DateTimeKind.Utc), LastUsedUtc = new DateTime(ticks, DateTimeKind.Utc),
                        ContentSha256 = record.ContentSha256, FileId = expectedFileId };
                    return header;
                }
                finally { Array.Clear(clear, 0, clear.Length); }
            }
        }

        private static byte[] ReadBlock(FileStream file, Header header, CacheKeyMaterial keys, int index, bool decrypt)
        {
            if (index < 0 || index >= header.Chunks) throw new InvalidDataException("The encrypted audio block index is invalid.");
            file.Position = checked(HeaderSize + (long)index * FullRecordSize);
            byte[] prefix = ReadExactly(file, 24);
            int plain = BitConverter.ToInt32(prefix, 0), cipherLength = BitConverter.ToInt32(prefix, 20);
            int expectedPlain = index == header.Chunks - 1 ? (int)(header.Entry.Length - (long)index * ChunkSize) : ChunkSize;
            if (plain != expectedPlain || cipherLength != CipherLength(expectedPlain)) throw new InvalidDataException("The encrypted audio block length is invalid.");
            byte[] iv = new byte[16]; Buffer.BlockCopy(prefix, 4, iv, 0, iv.Length);
            byte[] cipher = ReadExactly(file, cipherLength), tag = ReadExactly(file, TagSize);
            if (!Equal(tag, BlockTag(keys, header.Nonce, header.IdentityDigest, index, plain, iv, cipher))) throw new CryptographicException("The encrypted audio block failed authentication.");
            if (!decrypt) return null;
            byte[] clear = Decrypt(keys.Encryption, iv, cipher);
            if (clear.Length != expectedPlain) { Array.Clear(clear, 0, clear.Length); throw new InvalidDataException("The decrypted audio block length is invalid."); }
            return clear;
        }

        private static int CipherLength(int count) { return checked((count / 16 + 1) * 16); }
        private static byte[] BlockTag(CacheKeyMaterial keys, byte[] nonce, byte[] identity, int index, int plain, byte[] iv, byte[] cipher)
        {
            using (MemoryStream buffer = new MemoryStream())
            using (BinaryWriter writer = new BinaryWriter(buffer))
            using (HMACSHA256 mac = new HMACSHA256(keys.Authentication))
            {
                writer.Write(BlockDomain); writer.Write(nonce); writer.Write(identity); writer.Write(index); writer.Write(plain); writer.Write(iv); writer.Write(cipher.Length); writer.Write(cipher);
                return mac.ComputeHash(buffer.GetBuffer(), 0, (int)buffer.Length);
            }
        }
        private static byte[] Encrypt(byte[] key, byte[] iv, byte[] clear, int count)
        {
            using (Aes algorithm = Aes.Create())
            {
                algorithm.KeySize = 256; algorithm.BlockSize = 128; algorithm.Mode = CipherMode.CBC; algorithm.Padding = PaddingMode.PKCS7;
                algorithm.Key = key; algorithm.IV = iv;
                using (ICryptoTransform transform = algorithm.CreateEncryptor()) return transform.TransformFinalBlock(clear, 0, count);
            }
        }
        private static byte[] Decrypt(byte[] key, byte[] iv, byte[] cipher)
        {
            using (Aes algorithm = Aes.Create())
            {
                algorithm.KeySize = 256; algorithm.BlockSize = 128; algorithm.Mode = CipherMode.CBC; algorithm.Padding = PaddingMode.PKCS7;
                algorithm.Key = key; algorithm.IV = iv;
                using (ICryptoTransform transform = algorithm.CreateDecryptor()) return transform.TransformFinalBlock(cipher, 0, cipher.Length);
            }
        }
        internal static byte[] ProtectCatalog(byte[] clear, CacheKeyMaterial keys)
        {
            byte[] iv = CacheKeyVault.Random(16), cipher = Encrypt(keys.Encryption, iv, clear, clear.Length);
            using (MemoryStream output = new MemoryStream())
            using (BinaryWriter writer = new BinaryWriter(output))
            using (HMACSHA256 mac = new HMACSHA256(keys.Authentication))
            {
                writer.Write(BlobMagic); writer.Write(iv); writer.Write(cipher.Length); writer.Write(cipher);
                writer.Write(mac.ComputeHash(output.GetBuffer(), 0, (int)output.Length)); return output.ToArray();
            }
        }
        internal static byte[] UnprotectCatalog(byte[] value, CacheKeyMaterial keys)
        {
            if (value == null || value.Length < 76 || value.Length > 32 * 1024 * 1024) throw new InvalidDataException("The cache catalog size is invalid.");
            byte[] tag = new byte[TagSize], actual;
            Buffer.BlockCopy(value, value.Length - TagSize, tag, 0, TagSize);
            using (HMACSHA256 mac = new HMACSHA256(keys.Authentication)) actual = mac.ComputeHash(value, 0, value.Length - TagSize);
            if (!Equal(tag, actual)) throw new CryptographicException("The encrypted cache catalog failed authentication.");
            using (MemoryStream input = new MemoryStream(value, false))
            using (BinaryReader reader = new BinaryReader(input))
            {
                if (!Equal(reader.ReadBytes(8), BlobMagic)) throw new InvalidDataException("The cache catalog format is invalid.");
                byte[] iv = reader.ReadBytes(16); int count = reader.ReadInt32();
                if (count < 16 || count % 16 != 0 || count != value.Length - 60) throw new InvalidDataException("The cache catalog length is invalid.");
                return Decrypt(keys.Encryption, iv, reader.ReadBytes(count));
            }
        }
        private static byte[] ReadExactly(Stream input, int count)
        {
            byte[] result = new byte[count]; int read = 0;
            while (read < result.Length) { int part = input.Read(result, read, result.Length - read); if (part == 0) throw new EndOfStreamException("The encrypted cache file is truncated."); read += part; }
            return result;
        }
        private static bool Equal(byte[] left, byte[] right)
        {
            if (left == null || right == null || left.Length != right.Length) return false;
            int difference = 0; for (int i = 0; i < left.Length; i++) difference |= left[i] ^ right[i]; return difference == 0;
        }

        private sealed class DecryptedStream : Stream
        {
            private FileStream file;
            private readonly Header header;
            private readonly CacheKeyMaterial keys;
            private Action released;
            private long position;
            private int cachedIndex = -1;
            private byte[] cached;
            internal DecryptedStream(FileStream input, Header value, CacheKeyMaterial material, Action onReleased)
            { file = input; header = value; keys = material; released = onReleased; }
            public override bool CanRead { get { return file != null; } }
            public override bool CanSeek { get { return file != null; } }
            public override bool CanWrite { get { return false; } }
            public override long Length { get { Check(); return header.Entry.Length; } }
            public override long Position { get { Check(); return position; } set { Seek(value, SeekOrigin.Begin); } }
            public override int Read(byte[] buffer, int offset, int count)
            {
                Check();
                if (buffer == null) throw new ArgumentNullException("buffer");
                if (offset < 0 || count < 0 || offset > buffer.Length - count) throw new ArgumentOutOfRangeException("offset");
                if (count == 0 || position >= header.Entry.Length) return 0;
                int requested = (int)Math.Min(count, header.Entry.Length - position), copied = 0;
                while (copied < requested)
                {
                    int index = (int)(position / ChunkSize), within = (int)(position % ChunkSize);
                    if (cachedIndex != index)
                    {
                        if (cached != null) Array.Clear(cached, 0, cached.Length);
                        cached = null; cachedIndex = -1;
                        cached = ReadBlock(file, header, keys, index, true); cachedIndex = index;
                    }
                    int part = Math.Min(requested - copied, cached.Length - within);
                    Buffer.BlockCopy(cached, within, buffer, offset + copied, part); copied += part; position += part;
                }
                return copied;
            }
            public override long Seek(long offset, SeekOrigin origin)
            {
                Check(); long target;
                try { target = checked((origin == SeekOrigin.Begin ? 0 : origin == SeekOrigin.Current ? position : origin == SeekOrigin.End ? header.Entry.Length : throwOrigin()) + offset); }
                catch (OverflowException) { throw new IOException("The requested cache position is outside the stream."); }
                if (target < 0) throw new IOException("Cannot seek before the cache stream."); position = target; return position;
            }
            private static long throwOrigin() { throw new ArgumentException("Unknown seek origin."); }
            public override void Flush() { Check(); }
            public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException("The decrypted cache stream is read-only."); }
            public override void SetLength(long value) { throw new NotSupportedException("The decrypted cache stream is read-only."); }
            private void Check() { if (file == null) throw new ObjectDisposedException("EncryptedAudioReadStream"); }
            protected override void Dispose(bool disposing)
            {
                if (disposing && file != null)
                {
                    FileStream closing = file; file = null;
                    Action callback = released; released = null;
                    try { closing.Dispose(); }
                    finally
                    {
                        if (cached != null) Array.Clear(cached, 0, cached.Length); cached = null;
                        if (callback != null) callback();
                    }
                }
                base.Dispose(disposing);
            }
        }
    }
}
