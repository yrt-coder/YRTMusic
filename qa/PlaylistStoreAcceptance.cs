// YRT-GPT. Focused regression checks for playlist references and atomic storage.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;
using YrtMusic;

internal static class PlaylistStoreAcceptance
{
    private static readonly List<string> Checks = new List<string>();

    public static int Main(string[] args)
    {
        if (args.Length != 1) return 2;
        string root = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(root);
        bool passed = false;
        string error = null;
        try { Run(root); passed = true; }
        catch (Exception failure) { error = failure.ToString(); }
        File.WriteAllText(Path.Combine(root, "PlaylistStoreAcceptance.json"),
            new JavaScriptSerializer().Serialize(new { passed = passed, checks = Checks, error = error }), Encoding.UTF8);
        Console.WriteLine("{0}: {1} playlist checks", passed ? "PASS" : "FAIL", Checks.Count);
        if (!passed) Console.Error.WriteLine(error);
        return passed ? 0 : 1;
    }

    private static void Run(string root)
    {
        MusicItem youtube = new MusicItem { ProviderId = "youtube", SourceId = "D9HJeYWDoHM", Title = "同名", Artist = "YRT-GPT",
            SourcePage = "https://www.youtube.com/watch?v=D9HJeYWDoHM", DurationSeconds = 164 };
        MusicItem gequhai = new MusicItem { ProviderId = "gequhai", SourceId = "478", Title = "同名", Artist = "YRT-GPT",
            SourcePage = "https://www.gequhai.com/play/478", DurationSeconds = 300 };
        MusicItem direct = AudioSources.CreateDirectItem("https://example.com/music.mp3", "Direct", "YRT-GPT");
        string localPath = Path.Combine(root, "local-fixture.wav");
        byte[] localContent = { 1, 2, 3, 4 };
        File.WriteAllBytes(localPath, localContent);
        MusicItem local = new MusicItem { ProviderId = "local", SourceId = Guid.NewGuid().ToString("N"), Title = "Local", FilePath = localPath };
        string firstId, secondId;
        string path = Path.Combine(root, "playlists.json");

        using (var store = new PlaylistStore(root))
        {
            Check(store.CanEdit && store.GetPlaylists().Count == 0, "Fresh store has no playlists");
            firstId = store.Create("  收藏音樂  ", new[] { youtube, gequhai, local });
            secondId = store.Create("Second");
            Check(store.GetPlaylist(firstId).Name == "收藏音樂", "Create trims and preserves Unicode names");
            Check(store.GetPlaylist(firstId).Tracks.Count == 3, "Same-title recordings from different providers coexist");
            Check(store.AddTracks(firstId, new[] { youtube, gequhai, direct }) == 1, "Adding repeated recordings preserves unique source identity");
            Check(!store.MoveTrack(firstId, LibraryStore.KeyFor(youtube), -1), "Cannot move a first song above the playlist");
            Check(store.MoveTrack(firstId, LibraryStore.KeyFor(local), -1), "Move song within playlist");
            Check(store.GetPlaylist(firstId).Tracks[1].Key == LibraryStore.KeyFor(local), "Moved song has correct position");
            Check(String.IsNullOrEmpty(store.GetPlaylist(firstId).Tracks[1].FilePath), "Local track references library identity without owning a path");
            store.Rename(firstId, "Morning");
            Check(store.GetPlaylist(firstId).Name == "Morning", "Rename preserves the playlist ID");
            Expect<ArgumentException>(() => store.Rename(secondId, "morning"));
            Check(store.GetPlaylist(secondId).Name == "Second", "Failed rename leaves existing data intact");
            store.ToggleFavorite(firstId);
            Check(store.GetPlaylists(true).Select(value => value.Id).SequenceEqual(new[] { firstId }), "Favorite view refers to the existing playlist");
            store.RemoveTracks(firstId, new[] { LibraryStore.KeyFor(gequhai) });
            Check(store.GetPlaylist(firstId).Tracks.Select(track => track.Key).SequenceEqual(new[] {
                LibraryStore.KeyFor(youtube), LibraryStore.KeyFor(local), LibraryStore.KeyFor(direct)
            }), "Removing tracks preserves the remaining order");
            byte[] beforeConcurrent = File.ReadAllBytes(path);
            using (var secondInstance = new PlaylistStore(root))
            {
                Check(!secondInstance.CanEdit && secondInstance.GetPlaylist(firstId) != null, "Second instance reads but cannot update");
                Expect<IOException>(() => secondInstance.Create("Concurrent"));
                Check(beforeConcurrent.SequenceEqual(File.ReadAllBytes(path)), "Concurrent update does not overwrite the active document");
            }
        }
        using (var reopened = new PlaylistStore(root))
        {
            Check(reopened.CanEdit && reopened.GetPlaylist(firstId).Tracks.Count == 3, "Playlist tracks survive reopening");
            Check(reopened.GetPlaylist(firstId).IsFavorite, "Favorite status survives reopening");
            Check(reopened.GetPlaylist(firstId).Tracks[0].DurationSeconds == 164, "Song metadata survives reopening");
            reopened.ToggleFavorite(firstId);
            Check(reopened.GetPlaylists(true).Count == 0 && reopened.GetPlaylist(firstId) != null,
                "Unfavorite leaves the playlist and its tracks intact");
            reopened.ToggleFavorite(firstId);
            reopened.Delete(firstId);
            Check(reopened.GetPlaylist(firstId) == null && reopened.GetPlaylists(true).Count == 0, "Delete removes the same ID from both views");
            Check(localContent.SequenceEqual(File.ReadAllBytes(localPath)), "Deleting playlist preserves local audio bytes");
        }
        byte[] corrupt = Encoding.UTF8.GetBytes("{ invalid playlist");
        File.WriteAllBytes(path, corrupt);
        using (var store = new PlaylistStore(root))
        {
            Check(!store.CanEdit && store.LoadWarning != null, "Unreadable saved data blocks edits");
            Expect<IOException>(() => store.Create("Do not overwrite"));
            Check(corrupt.SequenceEqual(File.ReadAllBytes(path)), "Corrupt document remains byte-for-byte intact");
        }
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
        Checks.Add(name);
    }

    private static void Expect<T>(Action action) where T : Exception
    {
        try { action(); }
        catch (T) { return; }
        throw new InvalidOperationException("Expected " + typeof(T).Name);
    }
}
