// YRT-GPT. Stable recording identities and cache DTOs; never key audio by a search query.
using System;
using System.IO;
using System.Text;

namespace YrtMusic
{
    public sealed class AudioCacheIdentity : IEquatable<AudioCacheIdentity>
    {
        public string ProviderId { get; private set; }
        public string TrackId { get; private set; }
        public string VariantId { get; private set; }
        public string CanonicalKey { get; private set; }

        public AudioCacheIdentity(string providerId, string trackId, string variantId)
        {
            ProviderId = Part(providerId, "providerId", 128).ToLowerInvariant();
            TrackId = Part(trackId, "trackId", 512);
            VariantId = Part(variantId, "variantId", 256);
            CanonicalKey = Encode(ProviderId) + Encode(TrackId) + Encode(VariantId);
        }

        private static string Part(string value, string name, int limit)
        {
            if (String.IsNullOrWhiteSpace(value)) throw new ArgumentException("A nonempty cache identity part is required.", name);
            value = value.Trim();
            if (value.Length > limit) throw new ArgumentException("The cache identity part is too long.", name);
            for (int index = 0; index < value.Length; index++)
            {
                char character = value[index];
                if (Char.IsControl(character)) throw new ArgumentException("Control characters are not valid in a cache identity.", name);
                if (Char.IsHighSurrogate(character))
                {
                    if (index + 1 >= value.Length || !Char.IsLowSurrogate(value[index + 1])) throw new ArgumentException("The cache identity contains invalid Unicode.", name);
                    index++;
                }
                else if (Char.IsLowSurrogate(character)) throw new ArgumentException("The cache identity contains invalid Unicode.", name);
            }
            return value;
        }
        private static string Encode(string value) { return value.Length.ToString(System.Globalization.CultureInfo.InvariantCulture) + ":" + value; }
        public bool Equals(AudioCacheIdentity other) { return other != null && String.Equals(CanonicalKey, other.CanonicalKey, StringComparison.Ordinal); }
        public override bool Equals(object other) { return Equals(other as AudioCacheIdentity); }
        public override int GetHashCode() { return StringComparer.Ordinal.GetHashCode(CanonicalKey); }
        public override string ToString() { return ProviderId + ":" + TrackId + ":" + VariantId; }
    }

    public sealed class CacheWriteMetadata
    {
        public AudioCacheIdentity Identity { get; private set; }
        public string Title { get; private set; }
        public string Artist { get; private set; }
        public string MimeType { get; private set; }
        public long? ExpectedLength { get; set; }
        public CacheWriteMetadata(AudioCacheIdentity identity, string title, string artist, string mimeType)
        {
            if (identity == null) throw new ArgumentNullException("identity");
            Identity = identity; Title = Label(title); Artist = Label(artist);
            MimeType = String.IsNullOrWhiteSpace(mimeType) ? "audio/mpeg" : mimeType.Trim();
            if (MimeType.Length > 128 || MimeType.IndexOf('/') <= 0) throw new ArgumentException("A valid MIME type is required.", "mimeType");
            foreach (char value in MimeType) if (value < 33 || value > 126 || value == ';') throw new ArgumentException("The MIME type must not contain parameters or control characters.", "mimeType");
        }
        private static string Label(string value)
        {
            value = value ?? "";
            if (value.Length > 1024) throw new ArgumentException("Cache display metadata is too long.");
            return value;
        }
    }

    public sealed class AudioCacheEntryInfo
    {
        public AudioCacheIdentity Identity { get; internal set; }
        public string Title { get; internal set; }
        public string Artist { get; internal set; }
        public string MimeType { get; internal set; }
        public long Length { get; internal set; }
        public long StoredBytes { get; internal set; }
        public DateTime CreatedUtc { get; internal set; }
        public DateTime LastUsedUtc { get; internal set; }
        public string ContentSha256 { get; internal set; }
        internal string FileId;
        internal AudioCacheEntryInfo Copy()
        {
            return new AudioCacheEntryInfo { Identity = Identity, Title = Title, Artist = Artist, MimeType = MimeType,
                Length = Length, StoredBytes = StoredBytes, CreatedUtc = CreatedUtc, LastUsedUtc = LastUsedUtc,
                ContentSha256 = ContentSha256, FileId = FileId };
        }
    }

    public sealed class CacheUsageInfo
    {
        public long CommittedBytes { get; internal set; }
        public long PendingBytes { get; internal set; }
        public long ReservedBytes { get; internal set; }
        public long TotalBytes { get { return checked(CommittedBytes + PendingBytes); } }
        public long LimitBytes { get; internal set; }
        public int RetentionDays { get; internal set; }
        public int EntryCount { get; internal set; }
        public int ActiveLeases { get; internal set; }
        public int ActiveWriters { get; internal set; }
        public bool OverLimit { get; internal set; }
        public string LastWarning { get; internal set; }
    }

    public sealed class CacheMaintenanceResult
    {
        public int RemovedEntries { get; internal set; }
        public long RemovedBytes { get; internal set; }
        public int SkippedActive { get; internal set; }
        public int FailedEntries { get; internal set; }
        public bool OverLimit { get; internal set; }
        internal void Add(CacheMaintenanceResult other)
        {
            RemovedEntries += other.RemovedEntries; RemovedBytes += other.RemovedBytes;
            SkippedActive += other.SkippedActive; FailedEntries += other.FailedEntries; OverLimit = other.OverLimit;
        }
    }

    public sealed class CacheCapacityException : IOException
    {
        public CacheCapacityException(string message) : base(message) { }
    }

    public sealed class AudioCacheReadLease : IDisposable
    {
        private AudioCacheStore owner;
        private readonly string fileId;
        private readonly AudioCacheEntryInfo entry;
        private readonly object sync = new object();
        internal AudioCacheReadLease(AudioCacheStore store, string id, AudioCacheEntryInfo value) { owner = store; fileId = id; entry = value.Copy(); }
        public AudioCacheEntryInfo Entry { get { return entry.Copy(); } }
        public Stream OpenRead()
        {
            lock (sync)
            {
                if (owner == null) throw new ObjectDisposedException("AudioCacheReadLease");
                return owner.OpenLeasedStream(fileId);
            }
        }
        public void Dispose()
        {
            AudioCacheStore release;
            lock (sync) { release = owner; owner = null; }
            if (release != null) release.ReleasePin(fileId);
        }
    }
}
