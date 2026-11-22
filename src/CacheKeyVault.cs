// YRT-GPT. Separate random cache keys, protected for the current Windows user.
using System;
using System.IO;
using System.Security.Cryptography;
using System.Text;

namespace YrtMusic
{
    internal sealed class CacheKeyMaterial : IDisposable
    {
        internal readonly byte[] Encryption = new byte[32];
        internal readonly byte[] Authentication = new byte[32];
        internal readonly byte[] Names = new byte[32];
        internal CacheKeyMaterial(byte[] clear)
        {
            if (clear == null || clear.Length != 96) throw new InvalidDataException("The cache key format is invalid.");
            Buffer.BlockCopy(clear, 0, Encryption, 0, 32); Buffer.BlockCopy(clear, 32, Authentication, 0, 32); Buffer.BlockCopy(clear, 64, Names, 0, 32);
        }
        public void Dispose() { Array.Clear(Encryption, 0, Encryption.Length); Array.Clear(Authentication, 0, Authentication.Length); Array.Clear(Names, 0, Names.Length); }
    }

    internal static class CacheKeyVault
    {
        private static readonly byte[] Magic = Encoding.ASCII.GetBytes("YRTKEY01");
        private static readonly byte[] Entropy = Encoding.UTF8.GetBytes("YRT Music encrypted audio cache format 1");
        internal static CacheKeyMaterial Open(string path, bool existingCache)
        {
            byte[] clear = null;
            try
            {
                if (File.Exists(path))
                {
                    byte[] value;
                    using (FileStream input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                    {
                        long size = input.Length;
                        if (size < Magic.Length + 16 || size > 65536) throw new InvalidDataException("The protected cache key is invalid.");
                        value = new byte[(int)size]; int read = 0;
                        while (read < value.Length) { int count = input.Read(value, read, value.Length - read); if (count == 0) throw new EndOfStreamException("The protected cache key is incomplete."); read += count; }
                    }
                    if (value.Length < Magic.Length + 16 || value.Length > 65536) throw new InvalidDataException("The protected cache key is invalid.");
                    for (int i = 0; i < Magic.Length; i++) if (value[i] != Magic[i]) throw new InvalidDataException("The protected cache key has an unknown format.");
                    byte[] protectedValue = new byte[value.Length - Magic.Length]; Buffer.BlockCopy(value, Magic.Length, protectedValue, 0, protectedValue.Length);
                    clear = ProtectedData.Unprotect(protectedValue, Entropy, DataProtectionScope.CurrentUser);
                    return new CacheKeyMaterial(clear);
                }
                if (existingCache) throw new CryptographicException("The cache key is missing. Existing encrypted cache was preserved; clear or restore it explicitly before creating a new cache.");
                clear = Random(96);
                byte[] sealedValue = ProtectedData.Protect(clear, Entropy, DataProtectionScope.CurrentUser);
                using (FileStream file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(Magic, 0, Magic.Length); file.Write(sealedValue, 0, sealedValue.Length); file.Flush(true);
                }
                return new CacheKeyMaterial(clear);
            }
            catch (CryptographicException error)
            {
                throw new CryptographicException("The encrypted cache key cannot be opened for this Windows user. Existing cache was not replaced.", error);
            }
            finally { if (clear != null) Array.Clear(clear, 0, clear.Length); }
        }
        internal static byte[] Random(int length) { byte[] value = new byte[length]; using (RandomNumberGenerator random = RandomNumberGenerator.Create()) random.GetBytes(value); return value; }
        internal static string FileId(CacheKeyMaterial keys, AudioCacheIdentity identity)
        { using (HMACSHA256 hmac = new HMACSHA256(keys.Names)) return Hex(hmac.ComputeHash(Encoding.UTF8.GetBytes(identity.CanonicalKey))); }
        internal static byte[] IdentityDigest(CacheKeyMaterial keys, AudioCacheIdentity identity)
        { using (HMACSHA256 hmac = new HMACSHA256(keys.Names)) return hmac.ComputeHash(Encoding.UTF8.GetBytes(identity.CanonicalKey)); }
        internal static string Hex(byte[] value) { return BitConverter.ToString(value).Replace("-", "").ToLowerInvariant(); }
    }
}
