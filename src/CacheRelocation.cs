// YRT-GPT. Copy, checksum-verify and commit the complete audio cache transactionally.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    internal sealed class CacheRelocationFile
    {
        internal string RelativePath, Sha256;
        internal long Length;
        internal static CacheRelocationFile Read(string path, string relative)
        {
            CacheRelocation.ValidateDirectoryChain(Path.GetDirectoryName(path));
            using (var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var hash = SHA256.Create())
                return new CacheRelocationFile { RelativePath = relative, Length = input.Length, Sha256 = BitConverter.ToString(hash.ComputeHash(input)).Replace("-", "") };
        }
        internal void Verify(string path)
        {
            if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw new IOException("A cache relocation path was replaced by a link.");
            CacheRelocationFile actual = Read(path, RelativePath);
            if (Length != actual.Length || Sha256 != actual.Sha256) throw new InvalidDataException("A cache relocation file does not match its source.");
        }
    }
    internal sealed class CacheRelocationSnapshot
    {
        internal string RootPath;
        internal int RetentionDays;
        internal long MaxBytes;
        internal readonly List<CacheRelocationFile> Files = new List<CacheRelocationFile>();
        internal readonly List<AudioCacheEntryInfo> Entries = new List<AudioCacheEntryInfo>();
    }

    public sealed class CacheRelocation : IDisposable
    {
        private readonly AudioCacheStore source;
        private readonly CacheRelocationSnapshot snapshot;
        private readonly string destinationPath;
        private readonly bool directoryCreated;
        private readonly List<string> createdFiles = new List<string>();
        private AudioCacheStore destination;
        private bool committed, disposed;
        public AudioCacheStore DestinationStore { get { if (disposed) throw new ObjectDisposedException("CacheRelocation"); return destination; } }
        public bool SourceCleanupComplete { get; private set; }
        private CacheRelocation(AudioCacheStore original, CacheRelocationSnapshot captured, string path, bool created)
        { source = original; snapshot = captured; destinationPath = path; directoryCreated = created; }

        public static Task<CacheRelocation> PrepareAsync(AudioCacheStore source, string destinationRoot, CancellationToken token)
        {
            if (source == null) throw new ArgumentNullException("source");
            return Task.Run(() => Prepare(source, destinationRoot, token), token);
        }
        private static CacheRelocation Prepare(AudioCacheStore source, string destinationRoot, CancellationToken token)
        {
            string target = NormalizeRoot(destinationRoot), original = NormalizeRoot(source.RootPath);
            if (Within(target, original) || Within(original, target)) throw new IOException("The new cache folder must be separate from the current cache folder.");
            ValidateDirectoryChain(original); ValidateDirectoryChain(target);
            if (File.Exists(target)) throw new IOException("The selected cache destination is a file.");
            bool created = !Directory.Exists(target);
            if (!created && Directory.EnumerateFileSystemEntries(target).Any()) throw new IOException("Select an empty folder for the cache. Existing files will not be overwritten.");
            CacheRelocationSnapshot captured = source.BeginRelocation(token);
            var move = new CacheRelocation(source, captured, target, created);
            try
            {
                token.ThrowIfCancellationRequested(); Directory.CreateDirectory(target); ValidateDirectoryChain(target);
                if (Directory.EnumerateFileSystemEntries(target).Any()) throw new IOException("The selected folder changed before the cache could be copied.");
                Directory.CreateDirectory(Path.Combine(target, "objects"));
                foreach (CacheRelocationFile file in captured.Files)
                {
                    token.ThrowIfCancellationRequested(); ValidateDirectoryChain(target);
                    string from = Path.Combine(original, file.RelativePath), to = Path.Combine(target, file.RelativePath);
                    file.Verify(from);
                    using (var input = new FileStream(from, FileMode.Open, FileAccess.Read, FileShare.Read))
                    using (var output = new FileStream(to, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        move.createdFiles.Add(to); byte[] buffer = new byte[128 * 1024]; int count;
                        while ((count = input.Read(buffer, 0, buffer.Length)) != 0)
                        { token.ThrowIfCancellationRequested(); output.Write(buffer, 0, count); }
                        output.Flush(true);
                    }
                    file.Verify(to);
                }
                token.ThrowIfCancellationRequested();
                string lockPath = Path.Combine(target, "cache.lock");
                if (File.Exists(lockPath)) throw new IOException("An unrelated lock file appeared in the selected cache destination.");
                move.createdFiles.Add(lockPath);
                move.destination = new AudioCacheStore(target, captured.RetentionDays, captured.MaxBytes);
                move.destination.ValidateRelocation(captured, token);
                var expected = new HashSet<string>(captured.Files.Select(file => Path.GetFullPath(Path.Combine(target, file.RelativePath))), StringComparer.OrdinalIgnoreCase);
                expected.Add(Path.Combine(target, "cache.lock"));
                string objectRoot = Path.Combine(target, "objects");
                ValidateDirectoryChain(objectRoot);
                foreach (string path in Directory.GetFileSystemEntries(target))
                {
                    if (String.Equals(path, objectRoot, StringComparison.OrdinalIgnoreCase)) continue;
                    if (Directory.Exists(path) || !expected.Contains(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("An unrelated file appeared in the selected cache destination.");
                }
                foreach (string path in Directory.GetFileSystemEntries(objectRoot))
                    if (Directory.Exists(path) || !expected.Contains(path) || (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("An unrelated file appeared in the selected cache destination.");
                token.ThrowIfCancellationRequested(); return move;
            }
            catch { move.Dispose(); throw; }
        }

        // Persist the new preference and prepare its runtime before committing. Rollback disposal keeps the source active.
        public AudioCacheStore Commit()
        {
            if (disposed || committed || destination == null) throw new InvalidOperationException("The cache relocation cannot be committed.");
            ValidateDirectoryChain(destinationPath);
            destination.ValidateRelocation(snapshot, CancellationToken.None);
            SourceCleanupComplete = source.CommitRelocation(snapshot);
            committed = true; AudioCacheStore selected = destination; destination = null; return selected;
        }
        public void Dispose()
        {
            if (disposed) return; disposed = true;
            if (committed) return;
            if (destination != null) { destination.Dispose(); destination = null; }
            source.CancelRelocation();
            // Explicitly named new files only; never recursively delete a user-selected directory.
            foreach (string path in createdFiles.Distinct(StringComparer.OrdinalIgnoreCase).Reverse())
                try
                {
                    if (Within(Path.GetFullPath(path), destinationPath) && File.Exists(path) &&
                        (File.GetAttributes(path) & FileAttributes.ReparsePoint) == 0) File.Delete(path);
                }
                catch (IOException) { } catch (UnauthorizedAccessException) { }
            try
            {
                string objects = Path.Combine(destinationPath, "objects");
                if (Directory.Exists(objects) && (File.GetAttributes(objects) & FileAttributes.ReparsePoint) == 0 && !Directory.EnumerateFileSystemEntries(objects).Any()) Directory.Delete(objects, false);
                if (directoryCreated && Directory.Exists(destinationPath) && (File.GetAttributes(destinationPath) & FileAttributes.ReparsePoint) == 0 && !Directory.EnumerateFileSystemEntries(destinationPath).Any()) Directory.Delete(destinationPath, false);
            }
            catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
        internal static void ValidateDirectoryChain(string path)
        {
            string selected = Path.GetFullPath(path);
            for (DirectoryInfo directory = new DirectoryInfo(selected); directory != null; directory = directory.Parent)
                if (directory.Exists && (directory.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Linked cache folders are not supported.");
        }
        private static string NormalizeRoot(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || !Path.IsPathRooted(path)) throw new ArgumentException("Select an absolute cache directory.");
            string normalized = Path.GetFullPath(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (String.Equals(normalized, Path.GetPathRoot(path).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("A drive root cannot be used as the cache directory.");
            return normalized;
        }
        private static bool Within(string path, string root)
        { return String.Equals(path, root, StringComparison.OrdinalIgnoreCase) || path.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase); }
    }
}
