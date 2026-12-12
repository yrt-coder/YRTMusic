// YRT-GPT. Read the same public Songs catalogue before the flat worker drops its bylines.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;

namespace YrtMusic
{
    public sealed partial class YouTubeClient
    {
        // yt-dlp emits the public Songs response before the flat rows it produces from it.
        // Keep only exact-ID song facts. The intermediate response stays in memory.
        private static void ReadMusicCatalogDump(string line, Dictionary<string, MusicItem> catalog)
        {
            try
            {
                byte[] bytes = Convert.FromBase64String(line);
                var response = Json(Encoding.UTF8.GetString(bytes));
                var shelf = FirstMusicShelf(response) ?? ObjectAt(response, "continuationContents", "musicShelfContinuation");
                foreach (var entry in Records(shelf, "contents"))
                {
                    var song = ReadCatalogSong(ObjectAt(entry, "musicResponsiveListItemRenderer"));
                    if (song != null && catalog.Count < MaximumSearchResults && !catalog.ContainsKey(song.SourceId))
                        catalog.Add(song.SourceId, song);
                }
            }
            catch (FormatException) { }
            catch (YouTubeSourceException) { }
        }

        private static bool IsMusicCatalogDump(string line)
        {
            const string prefix = "Dumping request to ";
            int location = line.IndexOf(prefix, StringComparison.Ordinal);
            Uri address;
            return location >= 0 && Uri.TryCreate(line.Substring(location + prefix.Length), UriKind.Absolute, out address) &&
                address.Scheme == Uri.UriSchemeHttps && address.IsDefaultPort && address.IdnHost == "music.youtube.com" &&
                address.AbsolutePath == "/youtubei/v1/search";
        }

        private static Dictionary<string, object> FirstMusicShelf(Dictionary<string, object> response)
        {
            var tabs = ObjectAt(response, "contents", "tabbedSearchResultsRenderer");
            var tab = ObjectAt(Records(tabs, "tabs").FirstOrDefault(), "tabRenderer", "content", "sectionListRenderer");
            return Records(tab, "contents").Select(row => ObjectAt(row, "musicShelfRenderer")).FirstOrDefault(row => row != null);
        }

        private static MusicItem ReadCatalogSong(Dictionary<string, object> row)
        {
            string id = Text(ObjectAt(row, "playlistItemData"), "videoId");
            if (!ValidId(id)) return null;
            var columns = Records(row, "flexColumns").Take(2).ToArray();
            if (columns.Length < 2) return null;
            var titleRuns = Records(ObjectAt(columns[0], "musicResponsiveListItemFlexColumnRenderer", "text"), "runs");
            string title = CleanText(String.Concat(titleRuns.Select(run => Text(run, "text"))), 1000);
            if (title.Length == 0) return null;

            var byline = Records(ObjectAt(columns[1], "musicResponsiveListItemFlexColumnRenderer", "text"), "runs").ToArray();
            string artist = String.Join(" / ", byline.Where(IsCatalogArtist).Select(run => Text(run, "text"))
                .Where(name => !String.IsNullOrWhiteSpace(name)).Distinct());
            if (artist.Length == 0)
            {
                IEnumerable<Dictionary<string, object>> credit = byline;
                string first = (Text(byline.FirstOrDefault(), "text") ?? "").Trim();
                if (first == "Song" || first == "Video") credit = credit.Skip(2);
                var leadingCredit = credit.TakeWhile(run => (Text(run, "text") ?? "").Trim() != "•").ToArray();
                if (leadingCredit.All(run => Value(run, "navigationEndpoint") == null))
                {
                    string unlinked = String.Concat(leadingCredit.Select(run => Text(run, "text"))).Trim();
                    if (unlinked.Length > 0 && unlinked != "歌曲" && unlinked != "影片" &&
                        !unlinked.All(ch => Char.IsDigit(ch) || ch == ':' || Char.IsWhiteSpace(ch)))
                        artist = unlinked;
                }
            }
            TimeSpan duration = TimeSpan.Zero;
            foreach (var run in byline)
            {
                string time = Text(run, "text");
                if (time != null && TimeSpan.TryParseExact(time, new[] { @"m\:ss", @"mm\:ss", @"h\:mm\:ss", @"hh\:mm\:ss" },
                    CultureInfo.InvariantCulture, out duration)) break;
            }
            var item = new MusicItem
            {
                SourceId = id, ProviderId = "youtube", SourcePage = MusicCanonical(id), Title = title,
                Artist = CleanText(artist, 500), DurationSeconds = duration.TotalSeconds,
                State = "Ready", Detail = "", ProgressText = ""
            };
            item.ArtworkUrl = TrackArtworkSource.DisplayAddress(item, null);
            return item;
        }

        private static bool IsCatalogArtist(Dictionary<string, object> run)
        {
            var browse = ObjectAt(run, "navigationEndpoint", "browseEndpoint");
            var config = ObjectAt(browse, "browseEndpointContextSupportedConfigs", "browseEndpointContextMusicConfig");
            string type = Text(config, "pageType");
            return type == "MUSIC_PAGE_TYPE_ARTIST" || type == "MUSIC_PAGE_TYPE_USER_CHANNEL";
        }

        private static Dictionary<string, object> ObjectAt(Dictionary<string, object> source, params string[] path)
        {
            foreach (string key in path) source = Value(source, key) as Dictionary<string, object>;
            return source;
        }

        private static IEnumerable<Dictionary<string, object>> Records(Dictionary<string, object> source, string key)
        {
            var entries = Value(source, key) as object[];
            return entries == null ? Enumerable.Empty<Dictionary<string, object>>() : entries.OfType<Dictionary<string, object>>();
        }
    }
}

