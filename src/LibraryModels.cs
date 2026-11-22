// YRT-GPT. Personal library records are separate from source audio cache entries.
using System;
using System.Collections.Generic;

namespace YrtMusic
{
    public class LibrarySong
    {
        public string Key { get; set; }
        public string ProviderId { get; set; }
        public string SourceId { get; set; }
        public string SourcePage { get; set; }
        public string ArtworkUrl { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }
        public double DurationSeconds { get; set; }
        public string FilePath { get; set; }
        public string State { get; set; }
        public bool Favorite { get; set; }
        public DateTime AddedUtc { get; set; }
        public DateTime? LastPlayedUtc { get; set; }
        public MusicItem ToMusicItem()
        {
            return new MusicItem { Title = Title, Artist = Artist, ProviderId = ProviderId, SourceId = SourceId,
                SourcePage = SourcePage, ArtworkUrl = ArtworkUrl, DurationSeconds = DurationSeconds, FilePath = FilePath,
                State = String.IsNullOrWhiteSpace(State) ? "Not downloaded" : State, Detail = "", ProgressText = "" };
        }
    }

    public sealed class LibraryFile : LibrarySong
    {
        public string Id { get; set; }
        public string SongKey { get; set; }
        public bool IsDownloaded { get; set; }
        public bool IsImported { get; set; }
    }

    public sealed class RecycledFile
    {
        public string Id { get; set; }
        public LibraryFile File { get; set; }
        public string OriginalPath { get; set; }
        public string PayloadName { get; set; }
        public DateTime DeletedUtc { get; set; }
        public long Length { get; set; }
        public string Sha256 { get; set; }
        public string Title { get { return File == null ? "" : File.Title; } }
        public string Artist { get { return File == null ? "" : File.Artist; } }
        public string ProviderId { get { return File == null ? "" : File.ProviderId; } }
        public string SourceId { get { return File == null ? "" : File.SourceId; } }
        public string SongKey { get { return File == null ? "" : File.SongKey; } }
        public string SourcePage { get { return File == null ? "" : File.SourcePage; } }
        public MusicItem ToMusicItem() { return File == null ? null : File.ToMusicItem(); }
    }

    public sealed class LibraryCleanupResult
    {
        public int Removed { get; set; }
        public int Failed { get; set; }
    }

    internal sealed class LibraryDocument
    {
        public int SchemaVersion { get; set; }
        public int RetentionDays { get; set; }
        public List<LibrarySong> Songs { get; set; }
        public List<LibraryFile> Files { get; set; }
        public List<RecycledFile> RecycleBin { get; set; }
        public List<string> ImportedHistoryIds { get; set; }
        public LibraryOperation PendingOperation { get; set; }
        internal static LibraryDocument Empty()
        {
            return new LibraryDocument { SchemaVersion = 1, RetentionDays = 30, Songs = new List<LibrarySong>(),
                Files = new List<LibraryFile>(), RecycleBin = new List<RecycledFile>(), ImportedHistoryIds = new List<string>() };
        }
    }

    internal sealed class LibraryOperation
    {
        public string Kind { get; set; }
        public RecycledFile Entry { get; set; }
        public string RestorePath { get; set; }
    }
}
