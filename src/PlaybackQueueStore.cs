// YRT-GPT. Persist the queue without saving temporary playback URLs or transfer status.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace YrtMusic
{
    internal sealed class PlaybackQueueDocument
    {
        public int SchemaVersion { get; set; }
        public int CurrentIndex { get; set; }
        public List<LibrarySong> Tracks { get; set; }
        public List<int> PlayNext { get; set; }

        internal static PlaybackQueueDocument Empty()
        {
            return new PlaybackQueueDocument { SchemaVersion = 1, CurrentIndex = -1,
                Tracks = new List<LibrarySong>(), PlayNext = new List<int>() };
        }
    }

    internal sealed class PlaybackQueueStore : IDisposable
    {
        private const int MaximumBytes = 32 * 1024 * 1024;
        private readonly string path;
        private FileStream lease;
        internal string Warning { get; private set; }

        internal PlaybackQueueStore(string directory)
        {
            path = Path.Combine(directory, "playback-queue.json");
            string lockFile = path + ".lock";
            try
            {
                RejectLink(lockFile);
                lease = new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            }
            catch (IOException) { Warning = "Another instance or a storage error prevents saving this playback queue."; }
            catch (UnauthorizedAccessException) { Warning = "Another instance or a storage error prevents saving this playback queue."; }
        }

        internal PlaybackQueueDocument Read()
        {
            try
            {
                if (!File.Exists(path)) return PlaybackQueueDocument.Empty();
                RejectLink(path);
                if (new FileInfo(path).Length > MaximumBytes)
                    throw new InvalidDataException("The playback queue exceeds its supported size.");
                PlaybackQueueDocument document = Serializer().Deserialize<PlaybackQueueDocument>(File.ReadAllText(path, Encoding.UTF8));
                Validate(document);
                return document;
            }
            catch (Exception error)
            {
                if (!(error is IOException) && !(error is UnauthorizedAccessException) &&
                    !(error is InvalidDataException) && !(error is ArgumentException) &&
                    !(error is InvalidOperationException) && !(error is FormatException) && !(error is NotSupportedException)) throw;
                Warning = "The saved playback queue could not be read. Its file has been kept.";
                return PlaybackQueueDocument.Empty();
            }
        }

        internal void Save(PlaybackQueueDocument document)
        {
            if (lease == null || Warning != null) return;
            Validate(document);
            byte[] bytes = new UTF8Encoding(false).GetBytes(Serializer().Serialize(document) + Environment.NewLine);
            if (bytes.Length > MaximumBytes) throw new InvalidDataException("The playback queue exceeds its supported size.");
            RejectLink(path);
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    output.Write(bytes, 0, bytes.Length);
                    output.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }

        private static void Validate(PlaybackQueueDocument document)
        {
            if (document == null || document.SchemaVersion != 1 || document.Tracks == null || document.PlayNext == null ||
                document.CurrentIndex < -1 || document.CurrentIndex >= document.Tracks.Count ||
                document.PlayNext.Distinct().Count() != document.PlayNext.Count ||
                document.PlayNext.Any(index => index < 0 || index >= document.Tracks.Count || index == document.CurrentIndex))
                throw new InvalidDataException("The playback queue structure is invalid.");
            foreach (LibrarySong track in document.Tracks)
            {
                if (track == null || String.IsNullOrWhiteSpace(track.Key) || Double.IsNaN(track.DurationSeconds) ||
                    Double.IsInfinity(track.DurationSeconds) || track.DurationSeconds < 0 ||
                    !String.Equals(track.Key, LibraryStore.KeyFor(track.ToMusicItem()), StringComparison.Ordinal))
                    throw new InvalidDataException("The playback queue contains an invalid song.");
            }
        }

        private static JavaScriptSerializer Serializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = MaximumBytes, RecursionLimit = 32 };
        }

        private static void RejectLink(string file)
        {
            if (File.Exists(file) && (File.GetAttributes(file) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked playback queue files are not supported.");
        }

        public void Dispose()
        {
            if (lease != null) lease.Dispose();
            lease = null;
        }
    }
}
