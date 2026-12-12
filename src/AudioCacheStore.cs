// YRT-GPT. Persistent whole-audio cache with SHA-256 verification, leases, current-result protection and LRU.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace YrtMusic
{
    public sealed class AudioCacheStore : IDisposable
    {
        private sealed class EntryState { internal AudioCacheEntryInfo Info; internal int Pins; internal bool Invalid; }
        private sealed class WriterState
        {
            internal string Id, Path;
            internal long Written, Reserved;
            internal readonly TaskCompletionSource<AudioCacheEntryInfo> Completion = new TaskCompletionSource<AudioCacheEntryInfo>(TaskCreationOptions.RunContinuationsAsynchronously);
        }
        private sealed class CatalogRecord { public int Version; public List<UseRecord> Entries; }
        private sealed class UseRecord { public string Id; public long CreatedTicks; public long LastUsedTicks; public string ContentSha256; }

        private readonly object sync = new object();
        private readonly string root, objects, catalogPath;
        private readonly Func<DateTime> clock;
        private readonly Dictionary<string, EntryState> entries = new Dictionary<string, EntryState>(StringComparer.Ordinal);
        private readonly Dictionary<string, WriterState> writers = new Dictionary<string, WriterState>(StringComparer.Ordinal);
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly HashSet<string> currentResults = new HashSet<string>(StringComparer.Ordinal);
        private FileStream processLock;
        private bool disposed, fullyDisposed, cancellationSent, relocating;
        private long maximumBytes;
        private long untrackedBytes;
        private int retention;
        private string warning;

        public AudioCacheStore(string rootPath, int retentionDays, long maxBytes) : this(rootPath, retentionDays, maxBytes, () => DateTime.UtcNow) { }
        public AudioCacheStore(string rootPath, int retentionDays, long maxBytes, Func<DateTime> utcClock)
        {
            if (String.IsNullOrWhiteSpace(rootPath) || !Path.IsPathRooted(rootPath)) throw new ArgumentException("An explicit absolute cache directory is required.", "rootPath");
            ValidatePolicy(retentionDays, maxBytes);
            if (utcClock == null) throw new ArgumentNullException("utcClock");
            root = Path.GetFullPath(rootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (String.IsNullOrEmpty(root) || String.Equals(root, Path.GetPathRoot(rootPath).TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("A drive root cannot be used as the application cache.", "rootPath");
            objects = Path.Combine(root, "objects"); catalogPath = Path.Combine(root, "catalog.json");
            clock = utcClock; retention = retentionDays; maximumBytes = maxBytes;
            try
            {
                Directory.CreateDirectory(root); CheckDirectory(root);
                Directory.CreateDirectory(objects); CheckDirectory(objects);
                string lockPath = Path.Combine(root, "cache.lock"); RejectReparse(lockPath);
                processLock = new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                RejectReparse(catalogPath);
                if (!File.Exists(catalogPath) && (File.Exists(Path.Combine(root, "catalog.yrti")) || Directory.GetFiles(objects, "*.yrtc").Length > 0)) ImportLegacy();
                LoadCatalog();
            }
            catch
            {
                if (processLock != null) processLock.Dispose(); lifetime.Dispose(); throw;
            }
        }

        public string RootPath { get { return root; } }
        public int RetentionDays { get { lock (sync) return retention; } }
        public long MaxBytes { get { lock (sync) return maximumBytes; } }

        public bool Contains(AudioCacheIdentity identity)
        {
            if (identity == null) return false;
            lock (sync)
            {
                Check(); EntryState entry; string id = FileId(identity);
                return entries.TryGetValue(id, out entry) && !entry.Invalid && !Expired(entry.Info, Now()) && FileMatchesLength(entry.Info);
            }
        }

        public bool TryAcquire(AudioCacheIdentity identity, out AudioCacheReadLease lease)
        {
            lease = null;
            if (identity == null) return false;
            lock (sync)
            {
                Check(); string id = FileId(identity); EntryState entry;
                if (!entries.TryGetValue(id, out entry) || entry.Invalid) return false;
                if (Expired(entry.Info, Now()) && entry.Pins == 0)
                { RemoveLocked(id, entry, null); SaveBestEffort(); return false; }
                try
                {
                    EnsureDirectories(); RejectReparse(ObjectPath(id));
                    VerifyEntryFile(ObjectPath(id), entry.Info);
                }
                catch (Exception error)
                {
                    if (!IsCacheReadFailure(error)) throw;
                    entry.Invalid = true; warning = "An invalid audio cache entry was rejected.";
                    if (entry.Pins == 0) RemoveLocked(id, entry, null);
                    SaveBestEffort(); return false;
                }
                entry.Pins++;
                entry.Info.LastUsedUtc = Max(entry.Info.LastUsedUtc, Now());
                SaveBestEffort();
                lease = new AudioCacheReadLease(this, id, entry.Info);
                return true;
            }
        }

        public bool AcquirePlay(AudioCacheIdentity identity, out AudioCacheReadLease lease) { return TryAcquire(identity, out lease); }

        internal void RetirePlaybackEntry(AudioCacheEntryInfo rejected)
        {
            lock (sync)
            {
                EntryState entry;
                if (disposed || !entries.TryGetValue(rejected.FileId, out entry) ||
                    entry.Info.CreatedUtc != rejected.CreatedUtc || entry.Info.ContentSha256 != rejected.ContentSha256) return;
                entry.Invalid = true;
                if (entry.Pins == 0) RemoveLocked(rejected.FileId, entry, null);
                SaveBestEffort();
            }
        }

        public Task<AudioCacheEntryInfo> StoreAsync(CacheWriteMetadata metadata, Stream input, CancellationToken token)
        { return StoreAsync(metadata, input, token, null); }

        internal async Task<AudioCacheEntryInfo> StoreAsync(CacheWriteMetadata metadata, Stream input, CancellationToken token, Action<long, long> progress)
        {
            if (metadata == null) throw new ArgumentNullException("metadata");
            if (input == null || !input.CanRead) throw new ArgumentException("A readable source stream is required.", "input");
            token.ThrowIfCancellationRequested();
            WriterState writer = null, duplicate = null;
            AudioCacheEntryInfo existing = null;
            long? length = metadata.ExpectedLength;
            if (length.HasValue && length.Value <= 0) throw new InvalidDataException("The expected audio length must be positive.");
            if (!length.HasValue && input.CanSeek) length = checked(input.Length - input.Position);
            if (length.HasValue && length.Value <= 0) throw new InvalidDataException("Empty audio cannot be cached.");
            long initialReservation = length.HasValue ? length.Value : 0;
            lock (sync)
            {
                Check(); EnsureDirectories();
                string id = FileId(metadata.Identity);
                // Reject a single oversized item before evicting any existing music.
                if (maximumBytes != 0 && initialReservation > maximumBytes && !currentResults.Contains(id)) throw new CacheCapacityException("This audio item exceeds the cache capacity.");
                EntryState entry;
                if (entries.TryGetValue(id, out entry))
                {
                    if (!entry.Invalid && !Expired(entry.Info, Now()) && FileMatchesLength(entry.Info)) existing = entry.Info.Copy();
                    else if (entry.Pins > 0) throw new CacheCapacityException("The previous cache entry is still in use.");
                    else { RemoveLocked(id, entry, null); SaveBestEffort(); }
                }
                if (existing == null)
                {
                    if (!writers.TryGetValue(id, out duplicate))
                    {
                        EnsureCapacityLocked(initialReservation, id);
                        writer = new WriterState { Id = id, Path = Path.Combine(objects, "write-" + Guid.NewGuid().ToString("N") + ".part"), Reserved = initialReservation };
                        writers.Add(id, writer);
                    }
                }
            }
            if (existing != null) return existing;
            if (duplicate != null) return (await AwaitWithCancellation(duplicate.Completion.Task, token).ConfigureAwait(false)).Copy();

            using (CancellationTokenSource combined = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token))
            {
                try
                {
                    var normalized = new CacheWriteMetadata(metadata.Identity, metadata.Title, metadata.Artist, metadata.MimeType) { ExpectedLength = length };
                    AudioCacheEntryInfo complete = await WritePlainAsync(writer.Path, normalized, Now(), input,
                        value => ReserveWriter(writer, value), combined.Token, progress).ConfigureAwait(false);
                    combined.Token.ThrowIfCancellationRequested();
                    // Verify the complete authenticated file before it becomes discoverable.
                    VerifyEntryFile(writer.Path, complete);
                    lock (sync)
                    {
                        Check(); combined.Token.ThrowIfCancellationRequested(); EnsureDirectories();
                        string destination = ObjectPath(writer.Id, complete.MimeType); RejectReparse(destination);
                        if (File.Exists(destination))
                        {
                            // Only a known current entry may be atomically replaced.
                            EntryState previous;
                            if (!entries.TryGetValue(writer.Id, out previous) || previous.Pins > 0) throw new IOException("An unexpected file occupies the cache destination.");
                            File.Replace(writer.Path, destination, null);
                        }
                        else File.Move(writer.Path, destination);
                        writers.Remove(writer.Id);
                        entries[writer.Id] = new EntryState { Info = complete.Copy() };
                        SaveBestEffort(); writer.Completion.TrySetResult(complete.Copy());
                    }
                    return complete.Copy();
                }
                catch (Exception error)
                {
                    lock (sync)
                    {
                        writers.Remove(writer.Id); DeletePartial(writer.Path);
                        if (error is OperationCanceledException) writer.Completion.TrySetCanceled(); else writer.Completion.TrySetException(error);
                        // Observe the internal completion when there were no duplicate waiters.
                        if (writer.Completion.Task.IsFaulted) { var observed = writer.Completion.Task.Exception; }
                        FinalizeDisposeLocked();
                    }
                    throw;
                }
                finally { lock (sync) FinalizeDisposeLocked(); }
            }
        }

        internal Stream OpenLeasedStream(string id)
        {
            lock (sync)
            {
                Check(); EntryState entry;
                if (!entries.TryGetValue(id, out entry) || entry.Invalid || entry.Pins <= 0) throw new InvalidOperationException("The audio cache lease is no longer valid.");
                entry.Pins++;
                try { EnsureDirectories(); RejectReparse(ObjectPath(id)); return new PlainReadStream(ObjectPath(id), entry.Info, () => ReleasePin(id)); }
                catch { entry.Pins--; throw; }
            }
        }

        internal void ReleasePin(string id)
        {
            lock (sync)
            {
                try
                {
                    EntryState entry;
                    if (entries.TryGetValue(id, out entry) && entry.Pins > 0)
                    {
                        entry.Pins--;
                        if (entry.Pins == 0 && entry.Invalid) RemoveLocked(id, entry, null);
                        if (!disposed) { EvictLocked(0, null); SaveBestEffort(); }
                    }
                }
                catch (IOException) { warning = "Cache maintenance was deferred because its directory is unavailable."; }
                catch (UnauthorizedAccessException) { warning = "Cache maintenance was deferred because its directory is unavailable."; }
                finally { FinalizeDisposeLocked(); }
            }
        }

        public CacheMaintenanceResult CleanupExpired(DateTime nowUtc)
        {
            lock (sync)
            {
                Check(); EnsureDirectories(); var result = new CacheMaintenanceResult(); DateTime now = Utc(nowUtc);
                if (retention != 0)
                    foreach (var pair in entries.ToArray())
                        if (Expired(pair.Value.Info, now))
                        {
                            if (pair.Value.Pins > 0 || writers.ContainsKey(pair.Key) || currentResults.Contains(pair.Key)) result.SkippedActive++;
                            else RemoveLocked(pair.Key, pair.Value, result);
                        }
                result.Add(EvictLocked(0, null)); SaveBestEffort(); return result;
            }
        }

        public CacheMaintenanceResult Clear()
        {
            lock (sync)
            {
                Check(); EnsureDirectories(); var result = new CacheMaintenanceResult();
                foreach (var pair in entries.ToArray())
                    if (pair.Value.Pins > 0 || writers.ContainsKey(pair.Key)) result.SkippedActive++;
                    else RemoveLocked(pair.Key, pair.Value, result);
                result.SkippedActive += writers.Count; result.OverLimit = OverLimitLocked(); SaveBestEffort(); return result;
            }
        }

        public CacheMaintenanceResult SetPolicy(int retentionDays, long maxBytes)
        {
            ValidatePolicy(retentionDays, maxBytes);
            lock (sync)
            {
                Check(); retention = retentionDays; maximumBytes = maxBytes;
                CacheMaintenanceResult result = EvictLocked(0, null); SaveBestEffort(); return result;
            }
        }

        public CacheMaintenanceResult EvictToLimit()
        {
            lock (sync) { Check(); CacheMaintenanceResult result = EvictLocked(0, null); SaveBestEffort(); return result; }
        }

        public CacheUsageInfo GetUsage()
        {
            lock (sync)
            {
                Check(); return new CacheUsageInfo {
                    CommittedBytes = checked(entries.Values.Sum(x => x.Info.StoredBytes) + untrackedBytes), PendingBytes = writers.Values.Sum(x => x.Written),
                    ReservedBytes = writers.Values.Sum(x => x.Reserved), EntryCount = entries.Values.Count(x => !x.Invalid),
                    ActiveLeases = entries.Values.Sum(x => x.Pins), ActiveWriters = writers.Count,
                    LimitBytes = maximumBytes, RetentionDays = retention, OverLimit = OverLimitLocked(), LastWarning = warning };
            }
        }

        private void ReserveWriter(WriterState writer, long total)
        {
            lock (sync)
            {
                Check();
                if (maximumBytes != 0 && Math.Max(total, writer.Reserved) > maximumBytes && !currentResults.Contains(writer.Id)) throw new CacheCapacityException("This audio item exceeds the cache capacity.");
                long difference = Math.Max(0, total - writer.Reserved);
                EnsureCapacityLocked(difference, writer.Id);
                writer.Reserved = Math.Max(writer.Reserved, total); writer.Written = total;
            }
        }
        private void EnsureCapacityLocked(long additional, string exclude)
        {
            CacheMaintenanceResult result = EvictLocked(additional, exclude);
            if (result.RemovedEntries > 0) SaveBestEffort();
            if (maximumBytes != 0 && EffectiveBytesLocked() > maximumBytes - additional && !currentResults.Contains(exclude ?? ""))
                throw new CacheCapacityException("The cache is full because the remaining entries or transfers are in use.");
        }
        private CacheMaintenanceResult EvictLocked(long additional, string exclude)
        {
            EnsureDirectories(); var result = new CacheMaintenanceResult();
            if (maximumBytes != 0)
            {
                foreach (var pair in entries.OrderBy(x => x.Value.Info.LastUsedUtc).ThenBy(x => x.Value.Info.CreatedUtc).ThenBy(x => x.Key, StringComparer.Ordinal).ToArray())
                {
                    if (EffectiveBytesLocked() <= maximumBytes - additional) break;
                    if (pair.Key == exclude || pair.Value.Pins > 0 || writers.ContainsKey(pair.Key) || currentResults.Contains(pair.Key)) { result.SkippedActive++; continue; }
                    RemoveLocked(pair.Key, pair.Value, result);
                }
            }
            result.OverLimit = maximumBytes != 0 && EffectiveBytesLocked() > maximumBytes - additional; return result;
        }
        private long EffectiveBytesLocked() { return checked(entries.Values.Sum(x => x.Info.StoredBytes) + untrackedBytes + writers.Values.Sum(x => x.Reserved)); }
        private bool OverLimitLocked() { return maximumBytes != 0 && EffectiveBytesLocked() > maximumBytes; }

        private void RemoveLocked(string id, EntryState entry, CacheMaintenanceResult result)
        {
            if (entry.Pins > 0 || writers.ContainsKey(id)) { if (result != null) result.SkippedActive++; return; }
            try
            {
                EnsureDirectories(); string path = ObjectPath(id); RejectReparse(path);
                if (File.Exists(path)) File.Delete(path);
                entries.Remove(id);
                if (result != null) { result.RemovedEntries++; result.RemovedBytes += entry.Info.StoredBytes; }
            }
            catch (IOException) { warning = "A cache entry could not be removed."; if (result != null) result.FailedEntries++; }
            catch (UnauthorizedAccessException) { warning = "A cache entry could not be removed."; if (result != null) result.FailedEntries++; }
        }

        private sealed class PlainCatalog
        { public int Version; public List<PlainRecord> Entries; }
        private sealed class PlainRecord
        {
            public string ProviderId, TrackId, VariantId, Title, Artist, MimeType, FileId, ContentSha256;
            public long Length, CreatedTicks, LastUsedTicks;
        }
        private void LoadCatalog()
        {
            if (File.Exists(catalogPath))
            {
                if (new FileInfo(catalogPath).Length > 32 * 1024 * 1024) throw new InvalidDataException("The cache catalog is too large.");
                var value = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 }.Deserialize<PlainCatalog>(File.ReadAllText(catalogPath, Encoding.UTF8));
                if (value == null || value.Version != 2 || value.Entries == null) throw new InvalidDataException("The cache catalog format is invalid.");
                foreach (PlainRecord record in value.Entries)
                {
                    try
                    {
                        var identity = new AudioCacheIdentity(record.ProviderId, record.TrackId, record.VariantId);
                        string id = FileId(identity);
                        if (id != record.FileId || !IsId(record.ContentSha256) || record.Length <= 0 ||
                            record.CreatedTicks < DateTime.MinValue.Ticks || record.CreatedTicks > DateTime.MaxValue.Ticks ||
                            record.LastUsedTicks < DateTime.MinValue.Ticks || record.LastUsedTicks > DateTime.MaxValue.Ticks) throw new InvalidDataException("Cache metadata is invalid.");
                        var checkedMetadata = new CacheWriteMetadata(identity, record.Title, record.Artist, record.MimeType);
                        var entry = new AudioCacheEntryInfo { Identity = identity, Title = checkedMetadata.Title, Artist = checkedMetadata.Artist,
                            MimeType = checkedMetadata.MimeType, Length = record.Length, StoredBytes = record.Length, ContentSha256 = record.ContentSha256,
                            CreatedUtc = new DateTime(record.CreatedTicks, DateTimeKind.Utc), LastUsedUtc = new DateTime(record.LastUsedTicks, DateTimeKind.Utc), FileId = id };
                        string path = ObjectPath(id, entry.MimeType); RejectReparse(path);
                        if (File.Exists(path) && new FileInfo(path).Length == entry.Length) entries[id] = new EntryState { Info = entry };
                    }
                    catch (Exception error)
                    { if (!IsCacheReadFailure(error)) throw; warning = "An invalid audio cache record was ignored."; }
                }
            }
            foreach (string path in Directory.GetFiles(objects, "write-*.part"))
                if (Regex.IsMatch(Path.GetFileName(path), "^write-[a-f0-9]{32}\\.part$", RegexOptions.CultureInvariant)) DeletePartial(path);
            foreach (string path in Directory.GetFiles(root, "catalog-*.tmp"))
                if (Regex.IsMatch(Path.GetFileName(path), "^catalog-[a-f0-9]{32}\\.tmp$", RegexOptions.CultureInvariant))
                    try { RejectReparse(path); File.Delete(path); } catch (IOException) { }
            var owned = new HashSet<string>(entries.Select(pair => ObjectPath(pair.Key)), StringComparer.OrdinalIgnoreCase);
            foreach (string path in Directory.GetFiles(objects))
            {
                if (owned.Contains(path)) continue;
                RejectReparse(path); untrackedBytes = checked(untrackedBytes + new FileInfo(path).Length);
            }
            SaveBestEffort();
        }
        private void SaveBestEffort()
        {
            if (fullyDisposed) return;
            string temporary = Path.Combine(root, "catalog-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                EnsureDirectories(); RejectReparse(catalogPath);
                var catalog = new PlainCatalog { Version = 2, Entries = entries.Where(pair => !pair.Value.Invalid).Select(pair => ToRecord(pair.Value.Info)).ToList() };
                string content = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 }.Serialize(catalog);
                using (FileStream file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    byte[] bytes = new UTF8Encoding(false).GetBytes(content); file.Write(bytes, 0, bytes.Length); file.Flush(true);
                }
                if (File.Exists(catalogPath)) File.Replace(temporary, catalogPath, null); else File.Move(temporary, catalogPath);
            }
            catch (Exception error)
            {
                if (!(error is IOException) && !(error is UnauthorizedAccessException)) throw;
                warning = "The audio cache catalog could not be saved.";
            }
            finally
            {
                try { if (File.Exists(temporary)) File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        private static PlainRecord ToRecord(AudioCacheEntryInfo entry)
        {
            return new PlainRecord { ProviderId = entry.Identity.ProviderId, TrackId = entry.Identity.TrackId, VariantId = entry.Identity.VariantId,
                Title = entry.Title, Artist = entry.Artist, MimeType = entry.MimeType, FileId = entry.FileId, ContentSha256 = entry.ContentSha256,
                Length = entry.Length, CreatedTicks = entry.CreatedUtc.Ticks, LastUsedTicks = entry.LastUsedUtc.Ticks };
        }

        private bool FileMatchesLength(AudioCacheEntryInfo entry)
        {
            try { string path = ObjectPath(entry.FileId); RejectReparse(path); return File.Exists(path) && new FileInfo(path).Length == entry.StoredBytes; }
            catch (IOException) { return false; } catch (UnauthorizedAccessException) { return false; }
        }
        private string ObjectPath(string id)
        {
            EntryState entry;
            if (!entries.TryGetValue(id, out entry)) throw new InvalidDataException("The cache entry is not registered.");
            return ObjectPath(id, entry.Info.MimeType);
        }
        private string ObjectPath(string id, string mime)
        {
            if (!IsId(id)) throw new InvalidDataException("The cache object identity is invalid.");
            string value = Path.GetFullPath(Path.Combine(objects, id + Extension(mime)));
            if (!value.StartsWith(objects + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("The cache path is outside its objects directory.");
            return value;
        }
        private void DeletePartial(string path)
        {
            try
            {
                string absolute = Path.GetFullPath(path);
                if (!absolute.StartsWith(objects + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) || !Regex.IsMatch(Path.GetFileName(absolute), "^write-[a-f0-9]{32}\\.part$")) throw new InvalidDataException("Refusing to remove a file outside the cache writer directory.");
                RejectReparse(absolute); if (File.Exists(absolute)) File.Delete(absolute);
            }
            catch (IOException) { warning = "An incomplete cache transfer could not be removed."; }
            catch (UnauthorizedAccessException) { warning = "An incomplete cache transfer could not be removed."; }
        }
        private void EnsureDirectories() { CheckDirectory(root); CheckDirectory(objects); }
        private static void CheckDirectory(string path)
        { if (!Directory.Exists(path)) throw new DirectoryNotFoundException("The configured cache directory is missing."); if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Reparse-point cache directories are not supported."); }
        private static void RejectReparse(string path)
        { if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("Reparse-point cache files are not supported."); }
        private static bool IsId(string value) { return value != null && Regex.IsMatch(value, "^[a-f0-9]{64}$", RegexOptions.CultureInvariant); }
        private static bool IsCacheReadFailure(Exception error)
        { return error is IOException || error is InvalidDataException || error is UnauthorizedAccessException || error is CryptographicException || error is ArgumentException || error is InvalidOperationException || error is DecoderFallbackException; }
        private bool Expired(AudioCacheEntryInfo entry, DateTime now)
        { return retention != 0 && now >= entry.LastUsedUtc && now - entry.LastUsedUtc >= TimeSpan.FromDays(retention); }
        private DateTime Now() { return Utc(clock()); }
        private static DateTime Utc(DateTime value) { return value.Kind == DateTimeKind.Utc ? value : value.Kind == DateTimeKind.Local ? value.ToUniversalTime() : DateTime.SpecifyKind(value, DateTimeKind.Utc); }
        private static DateTime Max(DateTime first, DateTime second) { return first >= second ? first : second; }
        private static void ValidatePolicy(int days, long bytes)
        { if (days != 0 && days != 30 && days != 60 && days != 90) throw new ArgumentOutOfRangeException("retentionDays"); if (bytes < 0) throw new ArgumentOutOfRangeException("maxBytes"); }
        private void Check() { if (disposed) throw new ObjectDisposedException("AudioCacheStore"); if (relocating) throw new InvalidOperationException("The cache is being moved to another folder."); }

        internal CacheRelocationSnapshot BeginRelocation(CancellationToken token)
        {
            lock (sync)
            {
                Check(); EnsureDirectories();
                if (writers.Count != 0 || entries.Values.Any(entry => entry.Pins != 0))
                    throw new InvalidOperationException("Stop playback and wait for cache transfers before changing its folder.");
                token.ThrowIfCancellationRequested();
                SaveBestEffort();
                var snapshot = new CacheRelocationSnapshot { RootPath = root, RetentionDays = retention, MaxBytes = maximumBytes };
                // Full authentication must pass before any source entry is accepted for migration.
                foreach (var pair in entries.OrderBy(value => value.Key, StringComparer.Ordinal))
                {
                    token.ThrowIfCancellationRequested();
                    if (pair.Value.Invalid) throw new InvalidDataException("The existing cache contains an invalid audio entry.");
                    VerifyEntryFile(ObjectPath(pair.Key), pair.Value.Info);
                    snapshot.Entries.Add(pair.Value.Info.Copy());
                }
                var paths = new List<string> { "catalog.json" };
                paths.AddRange(snapshot.Entries.Select(entry => Path.Combine("objects", entry.FileId + Extension(entry.MimeType))));
                foreach (string relative in paths)
                {
                    token.ThrowIfCancellationRequested();
                    string path = Path.Combine(root, relative); RejectReparse(path);
                    snapshot.Files.Add(CacheRelocationFile.Read(path, relative));
                }
                relocating = true;
                return snapshot;
            }
        }
        internal void CancelRelocation()
        { lock (sync) if (!disposed) relocating = false; }
        internal void ValidateRelocation(CacheRelocationSnapshot expected, CancellationToken token)
        {
            lock (sync)
            {
                Check(); EnsureDirectories();
                if (entries.Count != expected.Entries.Count) throw new InvalidDataException("The migrated cache entry count does not match.");
                foreach (AudioCacheEntryInfo wanted in expected.Entries)
                {
                    token.ThrowIfCancellationRequested(); EntryState actual;
                    if (!entries.TryGetValue(wanted.FileId, out actual) || actual.Invalid ||
                        actual.Info.ContentSha256 != wanted.ContentSha256 || actual.Info.Length != wanted.Length ||
                        !actual.Info.Identity.Equals(wanted.Identity)) throw new InvalidDataException("A migrated audio entry does not match its source.");
                    VerifyEntryFile(ObjectPath(wanted.FileId), wanted);
                }
            }
        }
        internal bool CommitRelocation(CacheRelocationSnapshot snapshot)
        {
            lock (sync)
            {
                if (disposed || !relocating || snapshot.RootPath != root) throw new InvalidOperationException("The cache relocation is no longer active.");
                if (writers.Count != 0 || entries.Values.Any(entry => entry.Pins != 0)) throw new InvalidOperationException("The source cache is still in use.");
                // Validate every source path before deleting any file. Unrelated files are never touched.
                CacheRelocation.ValidateDirectoryChain(root);
                foreach (CacheRelocationFile file in snapshot.Files) file.Verify(Path.Combine(root, file.RelativePath));
                disposed = true; bool cleaned = true;
                foreach (CacheRelocationFile file in snapshot.Files.Where(file => file.RelativePath.StartsWith("objects" + Path.DirectorySeparatorChar, StringComparison.Ordinal)))
                    try { File.Delete(Path.Combine(root, file.RelativePath)); }
                    catch (IOException) { cleaned = false; } catch (UnauthorizedAccessException) { cleaned = false; }
                if (cleaned)
                    foreach (string name in new[] { "catalog.json" })
                        try { File.Delete(Path.Combine(root, name)); }
                        catch (IOException) { cleaned = false; } catch (UnauthorizedAccessException) { cleaned = false; }
                try { if (Directory.Exists(objects) && !Directory.EnumerateFileSystemEntries(objects).Any()) Directory.Delete(objects, false); }
                catch (IOException) { cleaned = false; } catch (UnauthorizedAccessException) { cleaned = false; }
                // Keep the harmless zero-byte lock file: deleting a released lock could race a new owner.
                cancellationSent = true; FinalizeDisposeLocked(); return cleaned;
            }
        }

        public void SetCurrentResults(IEnumerable<AudioCacheIdentity> identities)
        {
            lock (sync)
            {
                Check(); currentResults.Clear();
                foreach (AudioCacheIdentity identity in identities ?? Enumerable.Empty<AudioCacheIdentity>()) if (identity != null) currentResults.Add(FileId(identity));
                EvictLocked(0, null); SaveBestEffort();
            }
        }
        private static string FileId(AudioCacheIdentity identity)
        { using (SHA256 hash = SHA256.Create()) return Hex(hash.ComputeHash(Encoding.UTF8.GetBytes(identity.CanonicalKey))); }
        private static string Hex(byte[] bytes) { return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant(); }
        internal static string Extension(string mime)
        {
            switch ((mime ?? "").ToLowerInvariant())
            {
                case "audio/mpeg": case "audio/mp3": return ".mp3";
                case "audio/mp4": case "audio/x-m4a": case "audio/m4a": return ".m4a";
                case "audio/wav": case "audio/wave": case "audio/x-wav": return ".wav";
                case "audio/flac": case "audio/x-flac": return ".flac";
                case "audio/aac": case "audio/aacp": return ".aac";
                case "audio/opus": return ".opus";
                case "audio/ogg": case "application/ogg": return ".ogg";
                default: return ".audio";
            }
        }
        private static void VerifyEntryFile(string path, AudioCacheEntryInfo entry)
        {
            RejectReparse(path);
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)) VerifyStream(file, entry);
        }
        private static void VerifyStream(Stream input, AudioCacheEntryInfo entry)
        {
            if (input.Length != entry.Length) throw new InvalidDataException("The cached audio length is invalid.");
            using (SHA256 hash = SHA256.Create())
                if (Hex(hash.ComputeHash(input)) != entry.ContentSha256) throw new InvalidDataException("The cached audio checksum is invalid.");
            input.Position = 0;
        }
        private static async Task<AudioCacheEntryInfo> WritePlainAsync(string path, CacheWriteMetadata metadata, DateTime created, Stream input, Action<long> reserve, CancellationToken token, Action<long, long> progress)
        {
            long length = 0, expected = metadata.ExpectedLength.GetValueOrDefault();
            string digest; byte[] buffer = new byte[128 * 1024];
            using (var file = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.Asynchronous))
            using (SHA256 hash = SHA256.Create())
            {
                if (progress != null) progress(0, expected);
                for (;;)
                {
                    token.ThrowIfCancellationRequested(); int count = await input.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false); if (count == 0) break;
                    length = checked(length + count);
                    if (metadata.ExpectedLength.HasValue && length > metadata.ExpectedLength.Value) throw new InvalidDataException("The audio response is longer than its declared length.");
                    reserve(length); hash.TransformBlock(buffer, 0, count, null, 0); await file.WriteAsync(buffer, 0, count, token).ConfigureAwait(false);
                    if (progress != null) progress(length, expected);
                }
                if (length == 0 || metadata.ExpectedLength.HasValue && length != metadata.ExpectedLength.Value) throw new InvalidDataException("The audio response ended before its declared length.");
                hash.TransformFinalBlock(new byte[0], 0, 0); digest = Hex(hash.Hash);
                await file.FlushAsync(token).ConfigureAwait(false); file.Flush(true); token.ThrowIfCancellationRequested();
            }
            return new AudioCacheEntryInfo { Identity = metadata.Identity, Title = metadata.Title, Artist = metadata.Artist, MimeType = metadata.MimeType,
                Length = length, StoredBytes = length, CreatedUtc = created, LastUsedUtc = created, ContentSha256 = digest, FileId = FileId(metadata.Identity) };
        }
        private sealed class PlainReadStream : Stream
        {
            private FileStream file; private Action released;
            internal PlainReadStream(string path, AudioCacheEntryInfo entry, Action onReleased)
            {
                file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 64 * 1024, FileOptions.RandomAccess);
                try { VerifyStream(file, entry); released = onReleased; } catch { file.Dispose(); file = null; throw; }
            }
            private FileStream Current { get { if (file == null) throw new ObjectDisposedException("PlainReadStream"); return file; } }
            public override bool CanRead { get { return file != null; } } public override bool CanSeek { get { return file != null; } } public override bool CanWrite { get { return false; } }
            public override long Length { get { return Current.Length; } } public override long Position { get { return Current.Position; } set { Current.Position = value; } }
            public override int Read(byte[] buffer, int offset, int count) { return Current.Read(buffer, offset, count); }
            public override long Seek(long offset, SeekOrigin origin) { return Current.Seek(offset, origin); }
            public override void Flush() { } public override void SetLength(long value) { throw new NotSupportedException(); } public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
            protected override void Dispose(bool disposing)
            {
                if (disposing && file != null) { file.Dispose(); file = null; Action action = released; released = null; if (action != null) action(); }
                base.Dispose(disposing);
            }
        }
        private void ImportLegacy()
        {
            string keyPath = Path.Combine(root, "cache.key"), legacyCatalog = Path.Combine(root, "catalog.yrti");
            RejectReparse(keyPath); RejectReparse(legacyCatalog);
            var imported = new List<AudioCacheEntryInfo>(); var created = new List<string>(); var legacyFiles = new List<string>();
            bool published = false;
            using (CacheKeyMaterial legacyKeys = CacheKeyVault.Open(keyPath, true))
            {
                try
                {
                    var lastUses = new Dictionary<string, UseRecord>(StringComparer.Ordinal);
                    if (File.Exists(legacyCatalog))
                    {
                        byte[] clear = EncryptedAudioFile.UnprotectCatalog(File.ReadAllBytes(legacyCatalog), legacyKeys);
                        try
                        {
                            var catalog = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 }.Deserialize<CatalogRecord>(new UTF8Encoding(false, true).GetString(clear));
                            if (catalog == null || catalog.Version != 1 || catalog.Entries == null) throw new InvalidDataException("The old cache catalog is invalid.");
                            foreach (UseRecord record in catalog.Entries) if (record != null) lastUses[record.Id] = record;
                        }
                        finally { Array.Clear(clear, 0, clear.Length); }
                    }
                    foreach (string oldPath in Directory.GetFiles(objects, "*.yrtc"))
                    {
                        string oldId = Path.GetFileNameWithoutExtension(oldPath); if (!IsId(oldId)) continue;
                        RejectReparse(oldPath);
                        AudioCacheEntryInfo old = EncryptedAudioFile.Inspect(oldPath, oldId, null, legacyKeys, true);
                        UseRecord use;
                        if (lastUses.TryGetValue(oldId, out use) && use.CreatedTicks == old.CreatedUtc.Ticks && use.ContentSha256 == old.ContentSha256 && use.LastUsedTicks >= old.CreatedUtc.Ticks && use.LastUsedTicks <= DateTime.MaxValue.Ticks)
                            old.LastUsedUtc = new DateTime(use.LastUsedTicks, DateTimeKind.Utc);
                        string id = FileId(old.Identity), destination = ObjectPath(id, old.MimeType); RejectReparse(destination);
                        var next = old.Copy(); next.FileId = id; next.StoredBytes = next.Length;
                        if (File.Exists(destination)) VerifyEntryFile(destination, next);
                        else
                        {
                            string partial = Path.Combine(objects, "write-" + Guid.NewGuid().ToString("N") + ".part");
                            try
                            {
                                using (Stream input = EncryptedAudioFile.OpenRead(oldPath, oldId, old.Identity, legacyKeys, null))
                                using (var output = new FileStream(partial, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { input.CopyTo(output); output.Flush(true); }
                                VerifyEntryFile(partial, next); File.Move(partial, destination); created.Add(destination);
                            }
                            finally { if (File.Exists(partial)) DeletePartial(partial); }
                        }
                        imported.Add(next); legacyFiles.Add(oldPath);
                    }
                    foreach (AudioCacheEntryInfo item in imported) entries[item.FileId] = new EntryState { Info = item };
                    SaveBestEffort();
                    if (!File.Exists(catalogPath)) throw new IOException("The converted cache catalog could not be saved.");
                    published = true;
                }
                catch
                {
                    if (!published)
                    {
                        entries.Clear();
                        foreach (string path in created) try { RejectReparse(path); File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                    }
                    throw;
                }
            }
            bool removed = true;
            foreach (string path in legacyFiles) try { File.Delete(path); } catch (IOException) { removed = false; } catch (UnauthorizedAccessException) { removed = false; }
            if (removed)
                foreach (string path in new[] { legacyCatalog, keyPath }) try { if (File.Exists(path)) File.Delete(path); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            warning = "The previous cache was verified and converted to ordinary audio files.";
        }

        private static async Task<T> AwaitWithCancellation<T>(Task<T> task, CancellationToken token)
        {
            var cancelled = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (token.Register(() => cancelled.TrySetResult(true)))
                if (task != await Task.WhenAny(task, cancelled.Task).ConfigureAwait(false)) token.ThrowIfCancellationRequested();
            return await task.ConfigureAwait(false);
        }
        private void FinalizeDisposeLocked()
        {
            if (disposed && cancellationSent && !fullyDisposed && writers.Count == 0 && entries.Values.All(x => x.Pins == 0))
            {
                fullyDisposed = true;
                if (processLock != null) processLock.Dispose(); processLock = null; lifetime.Dispose();
            }
        }
        public void Dispose()
        {
            lock (sync)
            {
                if (disposed) return;
                SaveBestEffort(); disposed = true;
            }
            // A source stream may register arbitrary cancellation callbacks; run them outside our lock.
            try { lifetime.Cancel(); } catch (AggregateException) { lock (sync) warning = "A source stream reported an error while its cache transfer was cancelled."; }
            lock (sync) { cancellationSent = true; FinalizeDisposeLocked(); }
        }
    }
}
