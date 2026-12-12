// YRT-GPT. Offline provider metadata, decoding and library projection checks.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Web.Script.Serialization;
using YrtMusic;

internal static class ArtworkFixture
{
    private const string Video = "https://www.youtube.com/watch?v=abcdefghijk";
    private const string Thumbnail = "https://i.ytimg.com/vi/abcdefghijk/hqdefault.jpg";
    private const string SongPage = "https://www.gequhai.com/play/331";
    private const string SongCover = "https://img1.kuwo.cn/star/starheads/120/s4s10/51/2049562487.jpg";
    private static readonly Assembly Application = typeof(MusicItem).Assembly;
    private static readonly List<string> Checks = new List<string>();

    public static int Main(string[] args)
    {
        if (args.Length != 1) return 2;
        string evidence = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(evidence);
        string error = null;
        try
        {
            var song = new MusicItem { SourcePage = SongPage, Title = "Owned fixture track", Artist = "Fixture artist", ArtworkUrl = SongCover };
            var video = new MusicItem { SourcePage = Video, ProviderId = "youtube", SourceId = "abcdefghijk" };
            Check("gequhai accepts the matching source's supported HTTPS cover", Address(song, SongCover) == SongCover);
            Check("gequhai site decorations are not artwork", Address(song, "https://www.gequhai.com/static/img/logo.png") == null);
            Check("gequhai rejects cleartext covers and hostname suffix attacks",
                Address(song, "http://img1.kuwo.cn/cover.jpg") == null &&
                Address(song, "https://img1.kuwo.cn.example.invalid/cover.jpg") == null);
            Check("YouTube accepts a thumbnail for the same video", Address(video, Thumbnail) == Thumbnail);
            Check("YouTube rejects unrelated thumbnails, embedded credentials and non-default ports",
                Address(video, "https://i.ytimg.com/vi/zyxwvutsrqp/hqdefault.jpg") == null &&
                Address(video, "https://u@i.ytimg.com/vi/abcdefghijk/hqdefault.jpg") == null &&
                Address(video, "https://i.ytimg.com:444/vi/abcdefghijk/hqdefault.jpg") == null);
            Type client = Application.GetType("YrtMusic.YouTubeClient", true);
            MethodInfo read = PrivateStatic(client, "ReadTrackThumbnail");
            const string sized = "https://i.ytimg.com/vi/abcdefghijk/hq720.jpg?sqp=dimensions&rs=signature";
            Check("YouTube metadata with no image still selects a same-video JPEG",
                (string)read.Invoke(null, new object[] { video, new Dictionary<string, object>() }) == Thumbnail);
            var sizedMetadata = new Dictionary<string, object> {
                { "thumbnails", new object[] { new Dictionary<string, object> { { "url", sized }, { "width", 360 } } } }
            };
            Check("YouTube resize URLs that can return WebP choose a stable JPEG",
                (string)read.Invoke(null, new object[] { video, sizedMetadata }) == Thumbnail);
            using (var existingService = new MusicService(Path.Combine(evidence, "StoredArtwork")))
            {
                MethodInfo getArtwork = typeof(MusicService).GetMethod("GetTrackArtwork", BindingFlags.Instance | BindingFlags.NonPublic);
                video.ArtworkUrl = sized;
                Check("Previously saved YouTube resize URLs are normalized when displayed",
                    (string)getArtwork.Invoke(existingService, new object[] { video }) == Thumbnail);
            }
            var metadata = new Dictionary<string, object> {
                { "thumbnail", "https://i.ytimg.com/vi_webp/abcdefghijk/maxresdefault.webp" },
                { "thumbnails", new object[] { new Dictionary<string, object> { { "url", Thumbnail }, { "width", 320 } } } }
            };
            Check("YouTube chooses supplied same-video JPEG when preferred metadata is WebP", (string)read.Invoke(null, new object[] { video, metadata }) == Thumbnail);
            Check("collected and memory-cached rows preserve exact cover URL",
                ((MusicItem)PrivateStatic(Application.GetType("YrtMusic.SearchCollector", true), "Clone").Invoke(null, new object[] { song })).ArtworkUrl == SongCover &&
                ((SearchResult)PrivateStatic(Application.GetType("YrtMusic.MusicMemoryCache", true), "Clone").Invoke(null, new object[] { new SearchResult { Items = new List<MusicItem> { song } } })).Items.Single().ArtworkUrl == SongCover);
            using (var service = new MusicService(Path.Combine(evidence, "ServiceData")))
            {
                EventInfo coverFound = typeof(MusicService).GetEvent("TrackArtworkFound", BindingFlags.Instance | BindingFlags.NonPublic);
                Check("cover notifications identify the exact provider track", coverFound.EventHandlerType == typeof(Action<string>));
                var changed = new List<string>();
                coverFound.GetAddMethod(true).Invoke(service, new object[] { new Action<string>(changed.Add) });
                MethodInfo remember = typeof(MusicService).GetMethod("RememberTrackArtwork", BindingFlags.Instance | BindingFlags.NonPublic);
                remember.Invoke(service, new object[] { song, SongCover });
                remember.Invoke(service, new object[] { song, SongCover });
                Check("same artwork metadata emits one stable identity", changed.SequenceEqual(new[] { "gequhai:331" }));
                MethodInfo parse = typeof(MusicService).GetMethod("ReadResults", BindingFlags.Instance | BindingFlags.NonPublic);
                var rows = new object[] { new Dictionary<string, object> { { "title", song.Title }, { "url", SongPage }, { "artwork", SongCover } } };
                var state = new Dictionary<string, object> { { "url", "https://www.gequhai.com/search?s=fixture" }, { "rows", rows } };
                SearchResult projected = (SearchResult)parse.Invoke(service, new object[] { state, "fixture" });
                Check("HTTPS result rows can carry a provided cover", projected.Items.Single().ArtworkUrl == SongCover);
                state["url"] = "http://www.gequhai.com/search?s=fixture";
                projected = (SearchResult)parse.Invoke(service, new object[] { state, "fixture" });
                Check("HTTP result rows keep songs but do not convey artwork provenance", projected.Items.Single().ArtworkUrl == null);
            }
            string library = Path.Combine(evidence, "LibraryData");
            using (var store = new LibraryStore(library))
            {
                store.ToggleFavorite(song);
                store.RecordPlayed(song, DateTime.UtcNow);
            }
            using (var store = new LibraryStore(library))
            {
                Check("source cover survives a favorite and recent-play restart",
                    store.GetFavorites().Single().ToMusicItem().ArtworkUrl == SongCover &&
                    store.GetRecent().Single().ToMusicItem().ArtworkUrl == SongCover);
            }
            byte[] png = FixtureImage(ImageFormat.Png);
            using (Bitmap decoded = Decode(png))
                Check("owned PNG produces a square cover", decoded != null && decoded.Width == 192 && decoded.Height == 192);
            using (Bitmap decoded = Decode(FixtureImage(ImageFormat.Jpeg)))
                Check("owned JPEG produces a square cover", decoded != null && decoded.Width == 192 && decoded.Height == 192);
            png[16] = 0; png[17] = 0; png[18] = 8; png[19] = 1;
            Check("oversized dimensions are rejected before GDI+ decodes", Decode(png) == null);
            Check("non-image data is ignored", Decode(new byte[] { 1, 2, 3, 4 }) == null);
        }
        catch (Exception ex) { error = ex.ToString(); }
        var serializer = new JavaScriptSerializer();
        File.WriteAllText(Path.Combine(evidence, "ArtworkFixture.json"), serializer.Serialize(new
        {
            passed = error == null,
            applicationVersion = Application.GetName().Version.ToString(),
            networkUsed = false,
            guiUsed = false,
            checks = Checks,
            error
        }));
        Console.WriteLine(error == null ? "Artwork fixture: " + Checks.Count + " checks passed." : error);
        return error == null ? 0 : 1;
    }

    private static MethodInfo PrivateStatic(Type type, string name)
    {
        return type.GetMethod(name, BindingFlags.Static | BindingFlags.NonPublic);
    }

    private static string Address(MusicItem item, string address)
    {
        return (string)PrivateStatic(Application.GetType("YrtMusic.TrackArtworkSource", true), "Address")
            .Invoke(null, new object[] { item, address });
    }

    private static Bitmap Decode(byte[] bytes)
    {
        return (Bitmap)PrivateStatic(Application.GetType("YrtMusic.TrackArtworkImage", true), "Decode")
            .Invoke(null, new object[] { bytes });
    }

    private static byte[] FixtureImage(ImageFormat format)
    {
        using (var image = new Bitmap(48, 64))
        using (Graphics graphics = Graphics.FromImage(image))
        using (var data = new MemoryStream())
        {
            graphics.Clear(Color.SeaGreen);
            graphics.FillRectangle(Brushes.White, 18, 16, 12, 32);
            image.Save(data, format);
            return data.ToArray();
        }
    }

    private static void Check(string name, bool passed)
    {
        if (!passed) throw new InvalidOperationException(name);
        Checks.Add(name);
    }
}
