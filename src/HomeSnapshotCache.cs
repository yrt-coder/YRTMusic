using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace YrtMusic
{
    internal static class HomeSnapshotCache
    {
        private const int MaxBytes = 128 * 1024;
        private const string FileName = "home-discovery.json";
        private static readonly Encoding Utf8 = new UTF8Encoding(false, true);

        internal static GequhaiHomeSnapshot Read(string directory)
        {
            try
            {
                string document;
                using (var file = new FileStream(Path.Combine(directory, FileName), FileMode.Open, FileAccess.Read,
                    FileShare.Read | FileShare.Delete))
                {
                    if (file.Length == 0 || file.Length > MaxBytes) return null;
                    using (var reader = new StreamReader(file, Utf8, false)) document = reader.ReadToEnd();
                }
                var page = Serializer().DeserializeObject(document) as Dictionary<string, object>;
                object schema;
                if (page == null || !page.TryGetValue("schema", out schema) || !Object.Equals(schema, 1)) return null;
                if (!ValidRows(page, "latest", 40) || !ValidRows(page, "popular", 40) ||
                    !ValidRows(page, "artists", 40) || !ValidRows(page, "rankings", 24) ||
                    !ValidRows(page, "more", 24)) return null;
                GequhaiHomeSnapshot snapshot = GequhaiHome.ReadSnapshot(page);
                return HasResults(snapshot) ? snapshot : null;
            }
            catch (FileNotFoundException) { return null; }
            catch (IOException error) { Debug.WriteLine(error); return null; }
            catch (UnauthorizedAccessException error) { Debug.WriteLine(error); return null; }
            catch (ArgumentException error) { Debug.WriteLine(error); return null; }
            catch (InvalidOperationException error) { Debug.WriteLine(error); return null; }
        }

        internal static bool HasResults(GequhaiHomeSnapshot snapshot)
        {
            return snapshot != null &&
                snapshot.LatestSearches.Count + snapshot.PopularSearches.Count + snapshot.HotArtists.Count > 0;
        }

        internal static void Write(string directory, GequhaiHomeSnapshot snapshot)
        {
            if (!HasResults(snapshot)) return;
            string file = Path.Combine(directory, FileName);
            string temporary = file + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                // Regenerate only validated search routes and store the already allowed chart links.
                var page = new Dictionary<string, object>
                {
                    { "schema", 1 },
                    { "url", "https://www.gequhai.com/" },
                    { "latest", SearchRows(snapshot.LatestSearches) },
                    { "popular", SearchRows(snapshot.PopularSearches) },
                    { "artists", SearchRows(snapshot.HotArtists) },
                    { "rankings", LinkRows(snapshot.Rankings) },
                    { "more", LinkRows(snapshot.More) }
                };
                byte[] document = Utf8.GetBytes(Serializer().Serialize(page));
                if (document.Length > MaxBytes) return;
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(document, 0, document.Length);
                    stream.Flush(true);
                }
                if (File.Exists(file)) File.Replace(temporary, file, null);
                else File.Move(temporary, file);
            }
            catch (IOException error) { Debug.WriteLine(error); }
            catch (UnauthorizedAccessException error) { Debug.WriteLine(error); }
            catch (ArgumentException error) { Debug.WriteLine(error); }
            catch (InvalidOperationException error) { Debug.WriteLine(error); }
            finally
            {
                try { File.Delete(temporary); }
                catch (IOException error) { Debug.WriteLine(error); }
                catch (UnauthorizedAccessException error) { Debug.WriteLine(error); }
            }
        }

        private static bool ValidRows(Dictionary<string, object> page, string name, int maximum)
        {
            object value;
            if (!page.TryGetValue(name, out value) || !(value is IList)) return false;
            var rows = (IList)value;
            if (rows.Count > maximum) return false;
            foreach (object valueRow in rows)
            {
                var row = valueRow as Dictionary<string, object>;
                if (row == null || !ValidString(row, "label", 240) || !ValidString(row, "url", 1024)) return false;
            }
            return true;
        }

        private static bool ValidString(Dictionary<string, object> row, string key, int max)
        {
            object value;
            return row.TryGetValue(key, out value) && value is string &&
                ((string)value).Length <= max && !((string)value).Any(Char.IsControl);
        }

        private static object[] SearchRows(IEnumerable<GequhaiHomeEntry> entries)
        {
            return entries.Take(40).Select(entry => new
            {
                label = entry.Label,
                url = "/search?s=" + Uri.EscapeDataString(entry.SearchTerm),
                rank = entry.Rank.HasValue ? entry.Rank.Value.ToString(CultureInfo.InvariantCulture) : ""
            }).ToArray();
        }

        private static object[] LinkRows(IEnumerable<GequhaiHomeLink> links)
        {
            return links.Take(24).Select(link => new { label = link.Label, url = link.Uri.AbsoluteUri }).ToArray();
        }

        private static JavaScriptSerializer Serializer()
        { return new JavaScriptSerializer { MaxJsonLength = MaxBytes, RecursionLimit = 12 }; }
    }
}
