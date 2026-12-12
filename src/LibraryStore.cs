// YRT-GPT. Atomic personal-library storage with a private, recoverable file recycle bin.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace YrtMusic
{
    public sealed class LibraryStore : IDisposable
    {
        public const int RecentLimit = 500;
        private readonly object sync = new object();
        private readonly string directory, path, recycleDirectory;
        private FileStream lifetimeLock;
        // Published documents are immutable snapshots. UI readers do not wait for large file copies or hashes.
        private volatile LibraryDocument document;
        private bool writesBlocked, disposed;
        public string LoadWarning { get; private set; }
        public string RecycleDirectory { get { return recycleDirectory; } }

        public LibraryStore(string dataDirectory)
        {
            directory = Path.GetFullPath(dataDirectory);
            Directory.CreateDirectory(directory); RejectReparse(directory);
            path = Path.Combine(directory, "library.json");
            recycleDirectory = Path.Combine(directory, "RecycleBin");
            Directory.CreateDirectory(recycleDirectory); RejectReparse(recycleDirectory);
            document = LibraryDocument.Empty();
            try { lifetimeLock = new FileStream(Path.Combine(directory, "library.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read); }
            catch (IOException) { writesBlocked = true; LoadWarning = "The personal library is in use by another instance. Changes are paused."; }
            if (File.Exists(path))
            {
                try
                {
                    RejectReparse(path);
                    if (new FileInfo(path).Length > 32L * 1024 * 1024) throw new InvalidDataException("The library file exceeds its supported size.");
                    LibraryDocument loaded = Serializer().Deserialize<LibraryDocument>(File.ReadAllText(path, Encoding.UTF8));
                    ValidateDocument(loaded); document = loaded;
                }
                catch (Exception ex)
                {
                    if (!(ex is IOException) && !(ex is InvalidDataException) && !(ex is UnauthorizedAccessException) && !(ex is ArgumentException) && !(ex is InvalidOperationException)) throw;
                    writesBlocked = true;
                    LoadWarning = "The personal library could not be read. The original file is preserved and changes are paused: " + ex.Message;
                }
            }
            if (!writesBlocked && document.PendingOperation != null)
            {
                try { RecoverPending(); }
                catch (Exception ex)
                {
                    if (!(ex is IOException) && !(ex is InvalidDataException) && !(ex is UnauthorizedAccessException) && !(ex is ArgumentException) && !(ex is InvalidOperationException)) throw;
                    writesBlocked = true; LoadWarning = "An interrupted library operation needs attention. All remaining files are preserved: " + ex.Message;
                }
            }
        }

        public int RetentionDays
        {
            get { return document.RetentionDays; }
            set
            {
                if (value != 0 && value != 30 && value != 60 && value != 90) throw new ArgumentOutOfRangeException("value");
                lock (sync) { EnsureWritable(); LibraryDocument next = CopyDocument(); next.RetentionDays = value; Commit(next); }
            }
        }

        public static string GetSongKey(MusicItem item) { return KeyFor(item); }
        public static string KeyFor(MusicItem item)
        {
            if (item == null) throw new ArgumentNullException("item");
            if (String.Equals(item.ProviderId, "local", StringComparison.OrdinalIgnoreCase))
            {
                string id = String.IsNullOrWhiteSpace(item.SourceId) ? HashText(Path.GetFullPath(item.FilePath).ToUpperInvariant()) : item.SourceId;
                return Key("local", id);
            }
            AudioCacheIdentity source = AudioSources.Identity(item);
            return Key(source.ProviderId, source.TrackId);
        }

        public List<LibrarySong> GetFavorites()
        {
            LibraryDocument snapshot = document;
            return snapshot.Songs.Where(x => x.Favorite).OrderByDescending(x => x.AddedUtc).Select(x => WithAvailableFile(snapshot, x)).ToList();
        }
        public List<LibrarySong> GetRecent()
        {
            LibraryDocument snapshot = document;
            return snapshot.Songs.Where(x => x.LastPlayedUtc.HasValue).OrderByDescending(x => x.LastPlayedUtc.Value).Take(RecentLimit).Select(x => WithAvailableFile(snapshot, x)).ToList();
        }
        public List<LibraryFile> GetFiles()
        {
            LibraryDocument snapshot = document; return snapshot.Files.OrderByDescending(x => x.AddedUtc).Select(Clone).ToList();
        }
        internal void GetFileCounts(out int total, out int downloaded)
        {
            LibraryDocument snapshot = document;
            total = snapshot.Files.Count;
            downloaded = snapshot.Files.Count(file => file.IsDownloaded);
        }
        public List<RecycledFile> GetRecycleBin()
        {
            LibraryDocument snapshot = document; return snapshot.RecycleBin.OrderByDescending(x => x.DeletedUtc).Select(Clone).ToList();
        }
        public bool IsFavorite(MusicItem item)
        {
            string key = KeyFor(item); LibraryDocument snapshot = document; return snapshot.Songs.Any(x => x.Key == key && x.Favorite);
        }
        public bool ToggleFavorite(MusicItem item)
        {
            lock (sync)
            {
                EnsureWritable(); LibraryDocument next = CopyDocument(); LibrarySong song = Upsert(next, item, DateTime.UtcNow);
                song.Favorite = !song.Favorite; bool result = song.Favorite;
                CompactSongs(next); Commit(next); return result;
            }
        }
        public void RemoveFavorite(MusicItem item)
        {
            lock (sync)
            {
                EnsureWritable(); string key = KeyFor(item); LibraryDocument next = CopyDocument();
                LibrarySong song = next.Songs.FirstOrDefault(x => x.Key == key);
                if (song == null || !song.Favorite) return;
                song.Favorite = false; CompactSongs(next); Commit(next);
            }
        }
        public void RecordPlayed(MusicItem item, DateTime utcNow)
        {
            lock (sync)
            {
                EnsureWritable(); LibraryDocument next = CopyDocument(); LibrarySong song = Upsert(next, item, AsUtc(utcNow));
                song.LastPlayedUtc = AsUtc(utcNow);
                foreach (LibrarySong old in next.Songs.Where(x => x.LastPlayedUtc.HasValue).OrderByDescending(x => x.LastPlayedUtc.Value).Skip(RecentLimit)) old.LastPlayedUtc = null;
                CompactSongs(next); Commit(next);
            }
        }
        public void RemoveRecent(MusicItem item)
        {
            lock (sync)
            {
                EnsureWritable(); string key = KeyFor(item); LibraryDocument next = CopyDocument();
                LibrarySong song = next.Songs.FirstOrDefault(x => x.Key == key);
                if (song == null || !song.LastPlayedUtc.HasValue) return;
                song.LastPlayedUtc = null; CompactSongs(next); Commit(next);
            }
        }

        public LibraryFile ImportFile(string filePath, string title, string artist)
        {
            string fullPath = ValidateAudioFile(filePath);
            lock (sync)
            {
                EnsureWritable(); LibraryDocument next = CopyDocument();
                LibraryFile found = next.Files.FirstOrDefault(x => SamePath(x.FilePath, fullPath));
                if (found != null) return Clone(found);
                // A path can be reused for different audio after its original file is recycled.
                // Allocate a persistent recording identity only after active-path deduplication.
                MusicItem item = new MusicItem { Title = String.IsNullOrWhiteSpace(title) ? Path.GetFileNameWithoutExtension(fullPath) : title,
                    Artist = artist ?? "", ProviderId = "local", SourceId = Guid.NewGuid().ToString("N"), SourcePage = "", FilePath = fullPath, State = "Completed" };
                LibraryFile added = AddFile(next, item, false, true, DateTime.UtcNow); Commit(next); return Clone(added);
            }
        }
        public LibraryFile RecordDownloaded(MusicItem item)
        {
            if (item == null) throw new ArgumentNullException("item");
            string fullPath = ValidateAudioFile(item.FilePath);
            lock (sync)
            {
                EnsureWritable(); LibraryDocument next = CopyDocument(); LibraryFile found = next.Files.FirstOrDefault(x => SamePath(x.FilePath, fullPath));
                if (found != null)
                {
                    found.IsDownloaded = true; Commit(next); return Clone(found);
                }
                LibraryFile added = AddFile(next, item, true, false, DateTime.UtcNow); Commit(next); return Clone(added);
            }
        }

        // Legacy history is never rewritten. Import IDs include the path so separately saved formats remain distinct.
        public int ImportHistory(IEnumerable<DownloadRecord> records)
        {
            if (records == null) return 0;
            lock (sync)
            {
                EnsureWritable();
                LibraryDocument next = null;
                int count = 0;
                var imported = new HashSet<string>(document.ImportedHistoryIds, StringComparer.Ordinal);
                foreach (DownloadRecord record in records)
                {
                    if (record == null || String.IsNullOrWhiteSpace(record.FilePath) || !(record.State == "Completed" || record.State == "已完成")) continue;
                    string fullPath;
                    try { fullPath = NormalizePath(record.FilePath); }
                    catch (Exception ex) { if (ex is ArgumentException || ex is NotSupportedException || ex is PathTooLongException) continue; throw; }
                    if (!IsAudioExtension(Path.GetExtension(fullPath)) || IsWithin(fullPath, recycleDirectory)) continue;
                    string id = HashText((record.Id ?? "") + "\n" + fullPath.ToUpperInvariant());
                    if (!imported.Add(id)) continue;
                    if (next == null) next = CopyDocument();
                    next.ImportedHistoryIds.Add(id);
                    if (next.Files.Any(x => SamePath(x.FilePath, fullPath))) continue;
                    MusicItem item = new MusicItem { Title = record.Title, Artist = record.Artist, SourcePage = record.SourcePage,
                        FilePath = fullPath, State = "Completed" };
                    try { KeyFor(item); }
                    catch (ArgumentException) { item.ProviderId = "local"; item.SourceId = Guid.NewGuid().ToString("N"); }
                    DateTimeOffset parsed; DateTime added = DateTimeOffset.TryParse(record.UpdatedAt, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out parsed) ? parsed.UtcDateTime : DateTime.UtcNow;
                    AddFile(next, item, true, false, added); count++;
                }
                if (next != null) Commit(next);
                return count;
            }
        }

        public RecycledFile Recycle(string fileId) { return Recycle(fileId, DateTime.UtcNow); }
        public RecycledFile Recycle(string fileId, DateTime utcNow)
        {
            lock (sync)
            {
                EnsureWritable(); LibraryFile file = document.Files.FirstOrDefault(x => x.Id == fileId);
                if (file == null) throw new InvalidOperationException("The local music record no longer exists.");
                string original = NormalizePath(file.FilePath);
                RejectReparse(original);
                if (!File.Exists(original))
                {
                    // Keep a missing-file record until the user explicitly removes it; do not invent a recycled payload.
                    throw new FileNotFoundException("The music file is missing. Its record was retained.", original);
                }
                string id = Guid.NewGuid().ToString("N");
                RecycledFile recycled = new RecycledFile { Id = id, File = Clone(file), OriginalPath = original,
                    PayloadName = id + Path.GetExtension(original).ToLowerInvariant(), DeletedUtc = AsUtc(utcNow),
                    Length = new FileInfo(original).Length, Sha256 = FileHash(original) };
                LibraryDocument pending = CopyDocument(); pending.PendingOperation = new LibraryOperation { Kind = "Recycle", Entry = recycled };
                Commit(pending);
                string payload = PayloadPath(recycled);
                try
                {
                    TransferVerified(original, payload, recycled.Length, recycled.Sha256, recycled.Id);
                    LibraryDocument next = CopyDocument(); CompleteRecycle(next, recycled); next.PendingOperation = null; Commit(next);
                    return Clone(recycled);
                }
                catch
                {
                    // A completed file move with a failed metadata write is resolved from the saved operation on next startup.
                    TryRecoverAfterFailure(); throw;
                }
            }
        }

        public LibraryFile Restore(string recycleId)
        {
            lock (sync)
            {
                EnsureWritable(); RecycledFile recycled = FindRecycled(recycleId); string payload = PayloadPath(recycled);
                VerifyFile(payload, recycled.Length, recycled.Sha256);
                string original = NormalizePath(recycled.OriginalPath); string parent = Path.GetDirectoryName(original);
                RejectReparse(parent); Directory.CreateDirectory(parent); RejectReparse(parent);
                string target = UnusedPath(original);
                LibraryDocument pending = CopyDocument(); pending.PendingOperation = new LibraryOperation { Kind = "Restore", Entry = Clone(recycled), RestorePath = target };
                Commit(pending);
                try
                {
                    TransferVerified(payload, target, recycled.Length, recycled.Sha256, recycled.Id);
                    LibraryDocument next = CopyDocument(); LibraryFile restored = CompleteRestore(next, recycled, target); next.PendingOperation = null; Commit(next);
                    return Clone(restored);
                }
                catch { TryRecoverAfterFailure(); throw; }
            }
        }

        // The caller supplies the interactive confirmation. This method only deletes a verified, owned payload.
        public void PermanentlyDelete(string recycleId)
        {
            lock (sync)
            {
                EnsureWritable(); RecycledFile recycled = FindRecycled(recycleId); DeletePayload(recycled);
                LibraryDocument next = CopyDocument(); next.RecycleBin.RemoveAll(x => x.Id == recycleId); CompactSongs(next); Commit(next);
            }
        }
        public LibraryCleanupResult CleanupExpired(DateTime utcNow)
        {
            lock (sync)
            {
                EnsureWritable(); LibraryCleanupResult result = new LibraryCleanupResult();
                if (document.RetentionDays == 0) return result;
                DateTime now = AsUtc(utcNow); DateTime threshold = now.AddDays(-document.RetentionDays);
                foreach (RecycledFile entry in document.RecycleBin.Where(x => x.DeletedUtc <= threshold).Select(Clone).ToArray())
                {
                    try { PermanentlyDelete(entry.Id); result.Removed++; }
                    catch (IOException) { result.Failed++; }
                    catch (UnauthorizedAccessException) { result.Failed++; }
                }
                return result;
            }
        }
        public void RemoveMissingFileRecord(string fileId)
        {
            lock (sync)
            {
                EnsureWritable(); LibraryFile file = document.Files.FirstOrDefault(x => x.Id == fileId);
                if (file == null) return;
                if (File.Exists(file.FilePath)) throw new InvalidOperationException("Existing music files must be moved to the recycle bin first.");
                LibraryDocument next = CopyDocument(); next.Files.RemoveAll(x => x.Id == fileId); CompactSongs(next); Commit(next);
            }
        }

        private void RecoverPending()
        {
            LibraryOperation operation = document.PendingOperation;
            if (operation == null) return;
            RecycledFile entry = operation.Entry; ValidateRecycle(entry);
            string payload = PayloadPath(entry); string original = NormalizePath(entry.OriginalPath);
            LibraryDocument next = CopyDocument();
            if (operation.Kind == "Recycle")
            {
                if (File.Exists(original))
                {
                    // An unrelated file may have appeared at the original path after a completed move.
                    // Only abandon the owned payload when the original still contains the exact original bytes.
                    RejectReparse(original);
                    if (File.Exists(payload))
                    {
                        VerifyFile(payload, entry.Length, entry.Sha256);
                        if (new FileInfo(original).Length == entry.Length && String.Equals(FileHash(original), entry.Sha256, StringComparison.OrdinalIgnoreCase)) File.Delete(payload);
                        else CompleteRecycle(next, entry);
                    }
                }
                else if (File.Exists(payload)) { VerifyFile(payload, entry.Length, entry.Sha256); CompleteRecycle(next, entry); }
                else throw new IOException("Neither the original nor the recycled music file is available.");
            }
            else if (operation.Kind == "Restore")
            {
                string target = NormalizePath(operation.RestorePath);
                if (File.Exists(target))
                {
                    VerifyFile(target, entry.Length, entry.Sha256);
                    if (File.Exists(payload)) DeletePayload(entry);
                    CompleteRestore(next, entry, target);
                }
                else if (!File.Exists(payload)) throw new IOException("Neither the recycled nor the restored music file is available.");
            }
            else throw new InvalidDataException("The library operation type is invalid.");
            // Interrupted cross-volume copies use an operation-specific filename, never a generic user .part file.
            string part = (operation.Kind == "Restore" ? NormalizePath(operation.RestorePath) : payload) + ".yrt-" + entry.Id + ".part";
            if (File.Exists(part)) { RejectReparse(part); File.Delete(part); }
            next.PendingOperation = null; Commit(next);
        }
        private void TryRecoverAfterFailure()
        {
            try { RecoverPending(); }
            catch (Exception ex)
            {
                if (!(ex is IOException) && !(ex is InvalidDataException) && !(ex is UnauthorizedAccessException) && !(ex is ArgumentException) && !(ex is InvalidOperationException)) throw;
                writesBlocked = true; LoadWarning = "An interrupted library operation was preserved. Restart after resolving file access: " + ex.Message;
            }
        }

        private static void CompleteRecycle(LibraryDocument next, RecycledFile entry)
        {
            // Multiple records for the same path cannot leave a phantom local entry after the actual file is moved.
            next.Files.RemoveAll(x => SamePath(x.FilePath, entry.OriginalPath));
            if (!next.RecycleBin.Any(x => x.Id == entry.Id)) next.RecycleBin.Add(Clone(entry));
        }
        private static LibraryFile CompleteRestore(LibraryDocument next, RecycledFile entry, string target)
        {
            LibraryFile restored = Clone(entry.File); restored.FilePath = target; restored.State = "Completed";
            if (!next.Files.Any(x => x.Id == restored.Id)) next.Files.Add(restored);
            else
            {
                LibraryFile existing = next.Files.First(x => x.Id == restored.Id);
                existing.FilePath = target; restored = existing;
            }
            next.RecycleBin.RemoveAll(x => x.Id == entry.Id); return restored;
        }
        private void DeletePayload(RecycledFile entry)
        {
            string payload = PayloadPath(entry);
            if (!File.Exists(payload)) return;
            VerifyFile(payload, entry.Length, entry.Sha256); File.Delete(payload);
        }
        private RecycledFile FindRecycled(string id)
        {
            RecycledFile entry = document.RecycleBin.FirstOrDefault(x => x.Id == id);
            if (entry == null) throw new InvalidOperationException("The recycled music record no longer exists.");
            return Clone(entry);
        }
        private string PayloadPath(RecycledFile entry)
        {
            ValidateRecycle(entry); RejectReparse(recycleDirectory);
            string fullPath = Path.GetFullPath(Path.Combine(recycleDirectory, entry.PayloadName));
            if (!IsWithin(fullPath, recycleDirectory)) throw new InvalidDataException("The recycled payload is outside the owned recycle folder.");
            RejectReparse(fullPath); return fullPath;
        }

        private static void TransferVerified(string source, string target, long length, string hash, string operationId)
        {
            RejectReparse(source); RejectReparse(Path.GetDirectoryName(target));
            if (File.Exists(target) || Directory.Exists(target)) throw new IOException("The destination already exists.");
            VerifyFile(source, length, hash);
            try { File.Move(source, target); VerifyFile(target, length, hash); return; }
            catch (IOException)
            {
                if (!File.Exists(source) || File.Exists(target)) throw;
                // File.Move cannot cross volumes on the supported Windows framework. Copy, hash, then delete the original.
            }
            string temporary = target + ".yrt-" + operationId + ".part";
            bool temporaryOwned = false, targetOwned = false;
            try
            {
                using (FileStream input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read))
                using (FileStream output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                { temporaryOwned = true; input.CopyTo(output); output.Flush(true); }
                VerifyFile(temporary, length, hash);
                File.Move(temporary, target); temporaryOwned = false; targetOwned = true;
                VerifyFile(source, length, hash); RejectReparse(source); File.Delete(source);
                targetOwned = false;
            }
            finally
            {
                if (temporaryOwned) try { File.Delete(temporary); } catch (IOException) { } catch (UnauthorizedAccessException) { }
                if (targetOwned && File.Exists(source)) try { File.Delete(target); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }
        private static void VerifyFile(string value, long length, string hash)
        {
            RejectReparse(value);
            if (!File.Exists(value) || new FileInfo(value).Length != length || !String.Equals(FileHash(value), hash, StringComparison.OrdinalIgnoreCase))
                throw new IOException("The music file failed its length or SHA-256 verification. Existing files are preserved.");
        }
        private static string FileHash(string value)
        {
            using (FileStream stream = new FileStream(value, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (SHA256 hash = SHA256.Create()) return Hex(hash.ComputeHash(stream));
        }
        private static string HashText(string value)
        { using (SHA256 hash = SHA256.Create()) return Hex(hash.ComputeHash(Encoding.UTF8.GetBytes(value))); }
        private static string Hex(byte[] bytes) { return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant(); }
        private static string Key(string provider, string source)
        { return provider.Length.ToString(CultureInfo.InvariantCulture) + ":" + provider + source.Length.ToString(CultureInfo.InvariantCulture) + ":" + source; }
        private static LibrarySong WithAvailableFile(LibraryDocument snapshot, LibrarySong value)
        {
            LibrarySong result = Clone(value);
            LibraryFile file = snapshot.Files.Where(x => x.SongKey == result.Key && File.Exists(x.FilePath)).OrderByDescending(x => x.AddedUtc).FirstOrDefault();
            result.FilePath = file == null ? "" : file.FilePath;
            result.State = file == null ? "Not downloaded" : "Completed"; return result;
        }
        private static LibrarySong Upsert(LibraryDocument next, MusicItem item, DateTime now)
        {
            string key = KeyFor(item); LibrarySong song = next.Songs.FirstOrDefault(x => x.Key == key);
            AudioCacheIdentity identity = null;
            if (!String.Equals(item.ProviderId, "local", StringComparison.OrdinalIgnoreCase)) identity = AudioSources.Identity(item);
            if (song == null)
            {
                song = new LibrarySong { Key = key, ProviderId = identity == null ? "local" : identity.ProviderId,
                    SourceId = identity == null ? (String.IsNullOrWhiteSpace(item.SourceId) ? HashText(Path.GetFullPath(item.FilePath).ToUpperInvariant()) : item.SourceId) : identity.TrackId,
                    AddedUtc = now, SourcePage = item.SourcePage ?? "", State = "Not downloaded" };
                next.Songs.Add(song);
            }
            if (!String.IsNullOrWhiteSpace(item.Title)) song.Title = Limit(item.Title, 4096);
            if (!String.IsNullOrWhiteSpace(item.Artist)) song.Artist = Limit(item.Artist, 4096);
            if (!String.IsNullOrWhiteSpace(item.SourcePage)) song.SourcePage = Limit(item.SourcePage, 16384);
            string artwork = TrackArtworkSource.Address(item, item.ArtworkUrl);
            if (artwork != null) song.ArtworkUrl = artwork;
            if (!Double.IsNaN(item.DurationSeconds) && !Double.IsInfinity(item.DurationSeconds) && item.DurationSeconds > 0) song.DurationSeconds = item.DurationSeconds;
            return song;
        }
        private static LibraryFile AddFile(LibraryDocument next, MusicItem item, bool downloaded, bool imported, DateTime now)
        {
            LibrarySong song = Upsert(next, item, now);
            LibraryFile file = new LibraryFile { Id = Guid.NewGuid().ToString("N"), SongKey = song.Key, Key = song.Key,
                Title = song.Title, Artist = song.Artist, ProviderId = song.ProviderId, SourceId = song.SourceId,
                SourcePage = song.SourcePage, ArtworkUrl = song.ArtworkUrl, DurationSeconds = song.DurationSeconds, FilePath = NormalizePath(item.FilePath),
                AddedUtc = now, IsDownloaded = downloaded, IsImported = imported, State = "Completed" };
            next.Files.Add(file); return file;
        }
        private static void CompactSongs(LibraryDocument next)
        { next.Songs.RemoveAll(x => !x.Favorite && !x.LastPlayedUtc.HasValue && !next.Files.Any(f => f.SongKey == x.Key) && !next.RecycleBin.Any(f => f.File.SongKey == x.Key)); }
        private string ValidateAudioFile(string filePath)
        {
            string fullPath = NormalizePath(filePath);
            if (!IsAudioExtension(Path.GetExtension(fullPath))) throw new ArgumentException("Choose a supported audio file.");
            if (IsWithin(fullPath, recycleDirectory)) throw new ArgumentException("Restore recycled music before adding it to the library.");
            RejectReparse(fullPath);
            if (!File.Exists(fullPath)) throw new FileNotFoundException("The local music file does not exist.", fullPath);
            return fullPath;
        }
        public static bool IsAudioExtension(string value)
        { return new[] { ".mp3", ".flac", ".wav", ".m4a", ".aac", ".ogg", ".opus" }.Contains((value ?? "").ToLowerInvariant()); }
        private static string NormalizePath(string value)
        {
            if (String.IsNullOrWhiteSpace(value) || !Path.IsPathRooted(value)) throw new ArgumentException("An absolute local music file path is required.");
            string result = Path.GetFullPath(value);
            if (result.IndexOf(':', 2) >= 0 || result.StartsWith("\\\\", StringComparison.Ordinal)) throw new ArgumentException("Choose a local disk music file.");
            return result;
        }
        private static bool SamePath(string left, string right) { return String.Equals(left, right, StringComparison.OrdinalIgnoreCase); }
        private static bool IsWithin(string value, string parent)
        { return value.StartsWith(parent.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase); }
        private static string UnusedPath(string original)
        {
            if (!File.Exists(original) && !Directory.Exists(original)) return original;
            string parent = Path.GetDirectoryName(original), stem = Path.GetFileNameWithoutExtension(original), extension = Path.GetExtension(original);
            for (int i = 1; i <= 10000; i++)
            {
                string candidate = Path.Combine(parent, stem + " (restored " + i.ToString(CultureInfo.InvariantCulture) + ")" + extension);
                if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
            }
            throw new IOException("No unused restored music filename is available.");
        }
        private static void RejectReparse(string value)
        {
            string current = Path.GetFullPath(value);
            for (;;)
            {
                if ((File.Exists(current) || Directory.Exists(current)) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                    throw new IOException("Linked files and linked folders are not supported for library file operations.");
                string parent = Path.GetDirectoryName(current); if (String.IsNullOrEmpty(parent) || SamePath(parent, current)) break; current = parent;
            }
        }
        private static DateTime AsUtc(DateTime value) { return value.Kind == DateTimeKind.Utc ? value : value.Kind == DateTimeKind.Unspecified ? DateTime.SpecifyKind(value, DateTimeKind.Utc) : value.ToUniversalTime(); }
        private static string Limit(string value, int length) { return value == null ? "" : value.Length <= length ? value : value.Substring(0, length); }
        private LibraryDocument CopyDocument() { return Serializer().Deserialize<LibraryDocument>(Serializer().Serialize(document)); }
        private static LibrarySong Clone(LibrarySong song) { return Serializer().Deserialize<LibrarySong>(Serializer().Serialize(song)); }
        private static LibraryFile Clone(LibraryFile file) { return Serializer().Deserialize<LibraryFile>(Serializer().Serialize(file)); }
        private static RecycledFile Clone(RecycledFile file) { return Serializer().Deserialize<RecycledFile>(Serializer().Serialize(file)); }
        private static JavaScriptSerializer Serializer() { return new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024, RecursionLimit = 64 }; }
        private void Commit(LibraryDocument next)
        {
            EnsureWritable(); ValidateDocument(next); RejectReparse(directory); RejectReparse(path);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                byte[] bytes = new UTF8Encoding(false).GetBytes(Serializer().Serialize(next) + Environment.NewLine);
                using (FileStream output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) { output.Write(bytes, 0, bytes.Length); output.Flush(true); }
                if (File.Exists(path)) File.Replace(temporary, path, null); else File.Move(temporary, path);
                document = next;
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        private static void ValidateDocument(LibraryDocument value)
        {
            if (value == null || value.SchemaVersion != 1 || value.Songs == null || value.Files == null || value.RecycleBin == null || value.ImportedHistoryIds == null)
                throw new InvalidDataException("The personal library structure is invalid.");
            if (value.RetentionDays != 0 && value.RetentionDays != 30 && value.RetentionDays != 60 && value.RetentionDays != 90) throw new InvalidDataException("The recycle retention setting is invalid.");
            HashSet<string> songs = new HashSet<string>(StringComparer.Ordinal), files = new HashSet<string>(StringComparer.Ordinal), recycled = new HashSet<string>(StringComparer.Ordinal);
            foreach (LibrarySong song in value.Songs)
            {
                if (song == null || String.IsNullOrWhiteSpace(song.Key) || String.IsNullOrWhiteSpace(song.ProviderId) || String.IsNullOrWhiteSpace(song.SourceId) || !songs.Add(song.Key)) throw new InvalidDataException("A personal-library song is invalid.");
            }
            if (value.Songs.Count(x => x.LastPlayedUtc.HasValue) > RecentLimit) throw new InvalidDataException("Recent playback exceeds its fixed limit.");
            foreach (LibraryFile file in value.Files)
            {
                if (file == null || !GuidToken(file.Id) || !files.Add(file.Id) || String.IsNullOrWhiteSpace(file.SongKey) || !songs.Contains(file.SongKey)) throw new InvalidDataException("A local music record is invalid.");
                NormalizePath(file.FilePath);
            }
            foreach (RecycledFile entry in value.RecycleBin)
            {
                ValidateRecycle(entry); if (!recycled.Add(entry.Id) || !songs.Contains(entry.File.SongKey)) throw new InvalidDataException("A recycled music record is invalid.");
            }
            if (value.PendingOperation != null) { ValidateRecycle(value.PendingOperation.Entry); if (value.PendingOperation.Kind != "Recycle" && value.PendingOperation.Kind != "Restore") throw new InvalidDataException("An interrupted music operation is invalid."); if (value.PendingOperation.Kind == "Restore") NormalizePath(value.PendingOperation.RestorePath); }
        }
        private static void ValidateRecycle(RecycledFile value)
        {
            if (value == null || !GuidToken(value.Id) || value.File == null || !GuidToken(value.File.Id) || value.Length < 0 || value.Sha256 == null || value.Sha256.Length != 64 || value.Sha256.Any(c => !Uri.IsHexDigit(c))) throw new InvalidDataException("The recycle entry is invalid.");
            string original = NormalizePath(value.OriginalPath);
            if (value.PayloadName != value.Id + Path.GetExtension(original).ToLowerInvariant() || !IsAudioExtension(Path.GetExtension(original))) throw new InvalidDataException("The recycle payload name is invalid.");
        }
        private static bool GuidToken(string value) { Guid parsed; return value != null && value.Length == 32 && Guid.TryParseExact(value, "N", out parsed); }
        private void EnsureWritable()
        { if (disposed) throw new ObjectDisposedException("LibraryStore"); if (writesBlocked) throw new IOException(LoadWarning ?? "Personal-library changes are paused."); }
        public void Dispose()
        {
            lock (sync) { if (disposed) return; disposed = true; if (lifetimeLock != null) { lifetimeLock.Dispose(); lifetimeLock = null; } }
        }
    }
}
