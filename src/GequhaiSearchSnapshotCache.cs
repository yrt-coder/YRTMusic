// Previously verified search metadata for this app profile.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace YrtMusic
{
    internal sealed class GequhaiSearchSnapshotCache
    {
        private const int MaxEntries = 12;
        private const int MaxTracks = 500;
        private const int MaxBytes = 2 * 1024 * 1024;
        private readonly string path;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = MaxBytes, RecursionLimit = 12 };
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        internal GequhaiSearchSnapshotCache(string dataDirectory)
        { path = Path.Combine(dataDirectory, "gequhai-search-snapshots.json"); }

        // MusicService serializes these calls under its operation lock.
        internal SearchResult UseLastCompleteResult(string query, SearchResult live)
        {
            if (live.Cancelled || live.IsComplete || live.Items.Count > 0 || String.IsNullOrWhiteSpace(live.Error)) return live;
            Snapshot saved = Read().FirstOrDefault(value => String.Equals(value.Query, query, StringComparison.OrdinalIgnoreCase));
            if (saved == null) return live;
            live.IsCached = true;
            live.LastUpdatedUtc = saved.UpdatedUtc;
            live.Items = saved.Tracks.Select(track => new MusicItem
            {
                Title = track.Title, Artist = track.Artist, SourcePage = "https://www.gequhai.com/play/" + track.Id,
                State = "Not downloaded", FilePath = ""
            }).ToList();
            return live;
        }

        internal void Remember(string query, SearchResult result)
        {
            string canonical;
            long page;
            DateTimeOffset observed;
            if (!result.IsComplete || result.Cancelled || !String.IsNullOrEmpty(result.Error) ||
                result.PagesVisited < 1 || result.PagesVisited != result.PagesDiscovered ||
                !String.Equals(query, result.QueryUsed, StringComparison.OrdinalIgnoreCase) ||
                !SearchCollector.TrySearchUrl(result.SourceUrl, query, out canonical, out page) ||
                !TryDate(result.LastUpdatedUtc, out observed)) return;

            var saved = new Snapshot { Query = query, UpdatedUtc = observed.ToUniversalTime().ToString("o"), Tracks = new List<Track>() };
            bool saveRows = result.Items.Count > 0;
            if (saveRows)
            {
                if (result.Items.Count > MaxTracks) return;
                foreach (MusicItem item in result.Items)
                {
                    string id, source;
                    if (item == null || !SearchCollector.TrySongUrl(item.SourcePage, out id, out source)) return;
                    saved.Tracks.Add(new Track { Id = id, Title = item.Title, Artist = item.Artist ?? "" });
                }
                if (!Valid(saved)) return;
            }
            List<Snapshot> entries = Read();
            int replaced = entries.RemoveAll(value => String.Equals(value.Query, query, StringComparison.OrdinalIgnoreCase));
            if (saveRows) entries.Insert(0, saved);
            // A verified empty result clears any previously saved rows for this query.
            if (replaced > 0 || saveRows) Write(entries.Take(MaxEntries).ToList());
        }

        private List<Snapshot> Read()
        {
            try
            {
                using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
                {
                    if (file.Length > 0 && file.Length <= MaxBytes)
                        using (var reader = new StreamReader(file, Utf8, false))
                        {
                            var entries = json.Deserialize<List<Snapshot>>(reader.ReadToEnd());
                            if (entries != null && entries.Count <= MaxEntries) return entries.Where(Valid).ToList();
                        }
                }
            }
            catch (FileNotFoundException) { }
            catch (IOException error) { Debug.WriteLine(error.GetType().Name); }
            catch (UnauthorizedAccessException error) { Debug.WriteLine(error.GetType().Name); }
            catch (ArgumentException error) { Debug.WriteLine(error.GetType().Name); }
            catch (InvalidOperationException error) { Debug.WriteLine(error.GetType().Name); }
            return new List<Snapshot>();
        }

        private void Write(List<Snapshot> entries)
        {
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                var writer = new JavaScriptSerializer { MaxJsonLength = Int32.MaxValue, RecursionLimit = 12 };
                byte[] bytes = Utf8.GetBytes(writer.Serialize(entries));
                while (bytes.Length > MaxBytes)
                {
                    entries.RemoveAt(entries.Count - 1);
                    bytes = Utf8.GetBytes(writer.Serialize(entries));
                }
                using (var file = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    file.Write(bytes, 0, bytes.Length);
                    file.Flush(true);
                }
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            catch (IOException error) { Debug.WriteLine(error.GetType().Name); }
            catch (UnauthorizedAccessException error) { Debug.WriteLine(error.GetType().Name); }
            catch (ArgumentException error) { Debug.WriteLine(error.GetType().Name); }
            catch (InvalidOperationException error) { Debug.WriteLine(error.GetType().Name); }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException error) { Debug.WriteLine(error.GetType().Name); }
                catch (UnauthorizedAccessException error) { Debug.WriteLine(error.GetType().Name); }
            }
        }

        private static bool Valid(Snapshot entry)
        {
            DateTimeOffset parsed;
            return entry != null && !String.IsNullOrWhiteSpace(entry.Query) && entry.Query.Length <= 50 &&
                !entry.Query.Any(Char.IsControl) && TryDate(entry.UpdatedUtc, out parsed) &&
                entry.Tracks != null && entry.Tracks.Count > 0 && entry.Tracks.Count <= MaxTracks &&
                entry.Tracks.All(track => track != null && !String.IsNullOrWhiteSpace(track.Id) && track.Id.Length <= 24 &&
                    track.Id[0] != '0' && track.Id.All(c => c >= '0' && c <= '9') && ValidText(track.Title, 400) &&
                    !String.IsNullOrWhiteSpace(track.Title) && ValidText(track.Artist, 400)) &&
                entry.Tracks.Select(track => track.Id).Distinct(StringComparer.Ordinal).Count() == entry.Tracks.Count;
        }

        private static bool TryDate(string value, out DateTimeOffset date)
        {
            return DateTimeOffset.TryParse(value, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out date)
                && date <= DateTimeOffset.UtcNow.AddMinutes(5);
        }

        private static bool ValidText(string value, int max)
        { return value != null && value.Length <= max && !value.Any(Char.IsControl); }

        private sealed class Snapshot
        {
            public string Query { get; set; }
            public string UpdatedUtc { get; set; }
            public List<Track> Tracks { get; set; }
        }

        private sealed class Track
        {
            public string Id { get; set; }
            public string Title { get; set; }
            public string Artist { get; set; }
        }
    }
}
