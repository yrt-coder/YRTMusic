// YRT-GPT. Playlists reference recordings without owning their audio files.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace YrtMusic
{
    public sealed class MusicPlaylist
    {
        public string Id { get; set; }
        public string Name { get; set; }
        public bool IsFavorite { get; set; }
        public List<LibrarySong> Tracks { get; set; }
        public override string ToString() { return Name ?? ""; }
    }

    public sealed class PlaylistDocument
    {
        public int SchemaVersion { get; set; }
        public List<MusicPlaylist> Playlists { get; set; }
    }

    internal sealed class PlaylistStore : IDisposable
    {
        internal const int MaximumNameLength = 100;
        private const int MaximumDocumentSize = 32 * 1024 * 1024;
        private readonly object sync = new object();
        private readonly string file;
        private FileStream lease;
        private PlaylistDocument document = new PlaylistDocument { SchemaVersion = 1, Playlists = new List<MusicPlaylist>() };
        private bool disposed;
        internal string LoadWarning { get; private set; }
        internal bool CanEdit { get { lock (sync) return !disposed && LoadWarning == null; } }

        internal PlaylistStore(string dataDirectory)
        {
            file = Path.Combine(dataDirectory, "playlists.json");
            try
            {
                string lockFile = Path.Combine(dataDirectory, "playlists.lock");
                RejectLinkedFile(lockFile);
                lease = new FileStream(lockFile, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read);
            }
            catch (Exception error)
            {
                if (!(error is IOException) && !(error is UnauthorizedAccessException)) throw;
                LoadWarning = "The playlists could not be locked. Changes are paused.";
            }
            try
            {
                if (!File.Exists(file)) return;
                RejectLinkedFile(file);
                if (new FileInfo(file).Length > MaximumDocumentSize) throw new InvalidDataException("The playlists file is too large.");
                PlaylistDocument loaded = Serializer().Deserialize<PlaylistDocument>(File.ReadAllText(file, Encoding.UTF8));
                Validate(loaded);
                document = loaded;
            }
            catch (Exception error)
            {
                if (!(error is IOException) && !(error is UnauthorizedAccessException) && !(error is InvalidDataException) &&
                    !(error is ArgumentException) && !(error is InvalidOperationException)) throw;
                LoadWarning = "The playlists could not be read. The original file is preserved.";
            }
        }

        internal List<MusicPlaylist> GetPlaylists(bool favoritesOnly = false)
        {
            lock (sync)
            {
                return document.Playlists.Where(playlist => !favoritesOnly || playlist.IsFavorite)
                    .Select(playlist => new MusicPlaylist { Id = playlist.Id, Name = playlist.Name, IsFavorite = playlist.IsFavorite })
                    .ToList();
            }
        }

        internal MusicPlaylist GetPlaylist(string id)
        {
            lock (sync)
            {
                MusicPlaylist playlist = document.Playlists.FirstOrDefault(value => value.Id == id);
                return playlist == null ? null : Serializer().Deserialize<MusicPlaylist>(Serializer().Serialize(playlist));
            }
        }

        internal string Create(string name, IEnumerable<MusicItem> items = null)
        {
            string id = Guid.NewGuid().ToString("N");
            Update(playlists =>
            {
                var playlist = new MusicPlaylist { Id = id, Name = UniqueName(playlists, name, null), Tracks = new List<LibrarySong>() };
                if (items != null) AppendTracks(playlist, items);
                playlists.Add(playlist);
                return true;
            });
            return id;
        }

        internal void Rename(string id, string name)
        {
            Update(playlists =>
            {
                MusicPlaylist playlist = RequirePlaylist(playlists, id);
                string newName = UniqueName(playlists, name, id);
                if (String.Equals(playlist.Name, newName, StringComparison.Ordinal)) return false;
                playlist.Name = newName;
                return true;
            });
        }

        internal void Delete(string id)
        {
            Update(playlists => playlists.Remove(RequirePlaylist(playlists, id)));
        }

        internal void ToggleFavorite(string id)
        {
            Update(playlists =>
            {
                MusicPlaylist playlist = RequirePlaylist(playlists, id);
                playlist.IsFavorite = !playlist.IsFavorite;
                return true;
            });
        }

        internal int AddTracks(string id, IEnumerable<MusicItem> items)
        {
            int added = 0;
            Update(playlists =>
            {
                added = AppendTracks(RequirePlaylist(playlists, id), items);
                return added > 0;
            });
            return added;
        }

        internal void RemoveTracks(string id, IEnumerable<string> keys)
        {
            var remove = new HashSet<string>(keys, StringComparer.Ordinal);
            Update(playlists => RequirePlaylist(playlists, id).Tracks.RemoveAll(track => remove.Contains(track.Key)) > 0);
        }

        internal bool MoveTrack(string id, string key, int direction)
        {
            if (direction != -1 && direction != 1) throw new ArgumentOutOfRangeException("direction");
            return Update(playlists =>
            {
                List<LibrarySong> tracks = RequirePlaylist(playlists, id).Tracks;
                int index = tracks.FindIndex(track => track.Key == key);
                if (index < 0 || index + direction < 0 || index + direction >= tracks.Count) return false;
                LibrarySong selected = tracks[index];
                tracks.RemoveAt(index);
                tracks.Insert(index + direction, selected);
                return true;
            });
        }

        private static int AppendTracks(MusicPlaylist playlist, IEnumerable<MusicItem> items)
        {
            var keys = new HashSet<string>(playlist.Tracks.Select(track => track.Key), StringComparer.Ordinal);
            int added = 0;
            foreach (MusicItem item in items)
            {
                string key = LibraryStore.KeyFor(item);
                if (!keys.Add(key)) continue;
                bool local = String.Equals(item.ProviderId, "local", StringComparison.OrdinalIgnoreCase);
                if (local && String.IsNullOrWhiteSpace(item.SourceId))
                    throw new ArgumentException("Select a track from the local library.");
                playlist.Tracks.Add(new LibrarySong { Key = key, ProviderId = local ? "local" : item.ProviderId,
                    SourceId = item.SourceId, SourcePage = local ? null : item.SourcePage, ArtworkUrl = item.ArtworkUrl,
                    Title = item.Title, Artist = item.Artist, DurationSeconds = item.DurationSeconds });
                added++;
            }
            return added;
        }

        private static string UniqueName(IEnumerable<MusicPlaylist> playlists, string name, string exceptId)
        {
            name = (name ?? "").Trim();
            if (!ValidName(name)) throw new ArgumentException("Enter a playlist name.");
            if (playlists.Any(playlist => playlist.Id != exceptId && String.Equals(playlist.Name, name, StringComparison.OrdinalIgnoreCase)))
                throw new ArgumentException("A playlist with this name already exists.");
            return name;
        }

        private static bool ValidName(string name)
        {
            return !String.IsNullOrWhiteSpace(name) && name.Length <= MaximumNameLength && !name.Any(Char.IsControl);
        }

        private static MusicPlaylist RequirePlaylist(IEnumerable<MusicPlaylist> playlists, string id)
        {
            MusicPlaylist match = playlists.FirstOrDefault(playlist => playlist.Id == id);
            if (match == null) throw new ArgumentException("This playlist is no longer available.");
            return match;
        }

        private bool Update(Func<List<MusicPlaylist>, bool> change)
        {
            lock (sync)
            {
                if (disposed) throw new ObjectDisposedException("PlaylistStore");
                if (LoadWarning != null) throw new IOException(LoadWarning);
                JavaScriptSerializer serializer = Serializer();
                PlaylistDocument next = serializer.Deserialize<PlaylistDocument>(serializer.Serialize(document));
                if (!change(next.Playlists)) return false;
                Validate(next);
                byte[] bytes = new UTF8Encoding(false).GetBytes(serializer.Serialize(next) + Environment.NewLine);
                if (bytes.Length > MaximumDocumentSize) throw new IOException("The playlists file is too large.");
                RejectLinkedFile(file);
                string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var output = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    { output.Write(bytes, 0, bytes.Length); output.Flush(true); }
                    if (File.Exists(file)) File.Replace(temporary, file, null);
                    else File.Move(temporary, file);
                    document = next;
                    return true;
                }
                finally { if (File.Exists(temporary)) File.Delete(temporary); }
            }
        }

        private static void Validate(PlaylistDocument value)
        {
            if (value == null || value.SchemaVersion != 1 || value.Playlists == null)
                throw new InvalidDataException("The playlists file is invalid.");
            var ids = new HashSet<string>(StringComparer.Ordinal);
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (MusicPlaylist playlist in value.Playlists)
            {
                Guid id;
                if (playlist == null || !Guid.TryParseExact(playlist.Id, "N", out id) || !ids.Add(playlist.Id) ||
                    !ValidName(playlist.Name) || !names.Add(playlist.Name) || playlist.Tracks == null)
                    throw new InvalidDataException("A playlist is invalid.");
                var keys = new HashSet<string>(StringComparer.Ordinal);
                foreach (LibrarySong track in playlist.Tracks)
                    if (track == null || !String.IsNullOrEmpty(track.FilePath) || !keys.Add(track.Key) ||
                        !String.Equals(track.Key, LibraryStore.KeyFor(track.ToMusicItem()), StringComparison.Ordinal))
                        throw new InvalidDataException("A playlist track is invalid.");
            }
        }

        private static void RejectLinkedFile(string path)
        {
            if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked playlist files are not supported.");
        }

        private static JavaScriptSerializer Serializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = MaximumDocumentSize, RecursionLimit = 64 };
        }

        public void Dispose()
        {
            lock (sync)
            {
                if (disposed) return;
                disposed = true;
                if (lease != null) lease.Dispose();
            }
        }
    }
}
