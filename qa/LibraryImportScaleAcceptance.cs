using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using YrtMusic;

internal static class LibraryScaleAcceptance
{
    private static readonly JavaScriptSerializer Json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
    private static readonly DateTime FixtureTime = new DateTime(2026, 11, 28, 0, 0, 0, DateTimeKind.Utc);
    private static readonly FieldInfo DocumentField = typeof(LibraryStore).GetField("document", BindingFlags.NonPublic | BindingFlags.Instance);
    private static readonly Dictionary<string, bool> Checks = new Dictionary<string, bool>();
    private static readonly Dictionary<string, object> Measurements = new Dictionary<string, object>();

    public sealed class SerializationProbe : LibrarySong
    {
        public string WouldCopy { get { throw new InvalidOperationException("No-change import attempted to serialize the library."); } }
    }

    private static int Main(string[] args)
    {
        string root = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(root);
        string executable = typeof(LibraryStore).Assembly.Location;
        string executableSha = ShaFile(executable);
        string error = null;
        try
        {
            Verify("Exact candidate SHA-256", String.Equals(executableSha, args[1], StringComparison.OrdinalIgnoreCase));
            Run(root, 0);
            Run(root, 10000);
        }
        catch (Exception failure) { error = failure.ToString(); }
        bool passed = error == null && Checks.Count > 0 && Checks.Values.All(value => value);
        File.WriteAllText(Path.Combine(root, "LibraryScaleAcceptance.json"),
            Json.Serialize(new { passed, executable, executableSha, checks = Checks,
                measurementScope = "LibraryStore.ImportHistory only; excludes application startup and disk fixture creation",
                measurements = Measurements, error }), new UTF8Encoding(false));
        return passed ? 0 : 1;
    }

    private static void Run(string root, int size)
    {
        string prefix = size.ToString(CultureInfo.InvariantCulture) + "-track";
        string data = Path.Combine(root, prefix);
        Directory.CreateDirectory(data);
        string libraryPath = Path.Combine(data, "library.json"), historyPath = Path.Combine(data, "history.json");
        var songs = new List<LibrarySong>();
        var files = new List<LibraryFile>();
        var legacy = new List<DownloadRecord>();
        var imported = new List<string>();
        for (int i = 0; i < size; i++)
        {
            string id = (500000 + i).ToString(CultureInfo.InvariantCulture);
            string page = "https://www.gequhai.com/play/" + id;
            string path = Path.Combine(data, "saved", id + ".mp3");
            string key = LibraryStore.KeyFor(new MusicItem { SourcePage = page });
            songs.Add(new LibrarySong { Title = "Fixture " + id, Key = key, ProviderId = "gequhai", SourceId = id,
                SourcePage = page, AddedUtc = FixtureTime, Favorite = i == 0, State = "Completed" });
            files.Add(new LibraryFile { Id = (i + 1).ToString("x32"), SongKey = key, Key = key, ProviderId = "gequhai",
                SourceId = id, SourcePage = page, FilePath = path, AddedUtc = FixtureTime, State = "Completed", IsDownloaded = true });
            if (i < 998)
            {
                var record = new DownloadRecord { Id = "earlier-" + id, State = i % 2 == 0 ? "已完成" : "Completed",
                    FilePath = path, Title = "Fixture " + id, SourcePage = page, UpdatedAt = FixtureTime.ToString("o") };
                legacy.Add(record);
                imported.Add(HistoryId(record));
            }
        }
        if (size > 0)
            File.WriteAllText(libraryPath, Json.Serialize(new { SchemaVersion = 1, RetentionDays = 60,
                Songs = songs, Files = files, RecycleBin = new object[0], ImportedHistoryIds = imported }), new UTF8Encoding(false));
        legacy.Add(new DownloadRecord { Id = "cancelled", State = "已取消", FilePath = Path.Combine(data, "cancelled.mp3") });
        legacy.Add(new DownloadRecord { Id = "video", State = "Completed", FilePath = Path.Combine(data, "video.mp4") });
        File.WriteAllText(historyPath, Json.Serialize(legacy), new UTF8Encoding(false));
        string originalLibrary = ShaFile(libraryPath), originalHistory = ShaFile(historyPath);
        using (var music = new MusicService(data))
        using (var library = new LibraryStore(data))
        {
            object document = DocumentField.GetValue(library);
            var loaded = (List<LibrarySong>)document.GetType().GetProperty("Songs").GetValue(document, null);
            var readHistory = music.GetDownloadHistory();
            Verify(prefix + " accepts isolated persisted fixture", library.LoadWarning == null &&
                loaded.Count == size && readHistory.Count == legacy.Count);
            var probe = new SerializationProbe();
            loaded.Add(probe);
            var elapsed = new List<double>();
            try
            {
                for (int iteration = 0; iteration < 20; iteration++)
                {
                    var watch = Stopwatch.StartNew();
                    int count = library.ImportHistory(readHistory);
                    watch.Stop();
                    if (count != 0 || !Object.ReferenceEquals(document, DocumentField.GetValue(library)))
                        throw new InvalidOperationException("History unexpectedly changed the library.");
                    elapsed.Add(watch.Elapsed.TotalMilliseconds);
                }
                Verify(prefix + " skips entire document copying for duplicate and skipped records", true);
            }
            finally { loaded.Remove(probe); }
            elapsed.Sort();
            Measurements[prefix] = new { iterations = elapsed.Count, p50Ms = elapsed[9], p95Ms = elapsed[18], maxMs = elapsed[19] };
            Verify(prefix + " leaves the original library and history bytes unchanged", originalLibrary == ShaFile(libraryPath) && originalHistory == ShaFile(historyPath));

            string newFile = Path.Combine(data, "new.mp3");
            File.WriteAllBytes(newFile, new byte[] { 1, 2, 3, 45 });
            var added = new DownloadRecord { Id = "new", State = "已完成", FilePath = newFile,
                Title = "New fixture", SourcePage = "https://www.gequhai.com/play/987651", UpdatedAt = FixtureTime.ToString("o") };
            Verify(prefix + " imports one new completion only once", library.ImportHistory(new[] { added, added }) == 1);
            Verify(prefix + " rereading a newly imported record becomes no-op", library.ImportHistory(new[] { added }) == 0);
            Verify(prefix + " import preserves prior history and saved media", originalHistory == ShaFile(historyPath) &&
                File.ReadAllBytes(newFile).SequenceEqual(new byte[] { 1, 2, 3, 45 }));
        }
        using (var reopened = new LibraryStore(data))
        {
            object state = DocumentField.GetValue(reopened);
            var reopenedSongs = (List<LibrarySong>)state.GetType().GetProperty("Songs").GetValue(state, null);
            var reopenedFiles = (List<LibraryFile>)state.GetType().GetProperty("Files").GetValue(state, null);
            Verify(prefix + " retains exact record totals after restart", reopened.LoadWarning == null &&
                reopenedSongs.Count == size + 1 && reopenedFiles.Count == size + 1 &&
                reopenedFiles.Count(file => file.Title == "New fixture") == 1 &&
                (size == 0 || reopened.RetentionDays == 60 && reopenedSongs.Count(song => song.Favorite) == 1));
        }
    }

    private static void Verify(string label, bool passed)
    {
        Checks.Add(label, passed);
        if (!passed) throw new InvalidOperationException(label);
    }

    private static string HistoryId(DownloadRecord record)
    {
        using (var hash = SHA256.Create())
            return Hex(hash.ComputeHash(Encoding.UTF8.GetBytes(record.Id + "\n" + record.FilePath.ToUpperInvariant())));
    }

    private static string ShaFile(string path)
    {
        if (!File.Exists(path)) return "(absent)";
        using (var stream = File.OpenRead(path))
        using (var hash = SHA256.Create()) return Hex(hash.ComputeHash(stream));
    }

    private static string Hex(byte[] bytes) { return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant(); }
}
