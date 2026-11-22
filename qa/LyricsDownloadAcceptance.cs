// YRT-GPT. Exercise manual lyrics behavior in the built assembly with owned text and no website requests.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

internal static class LyricsDownloadAcceptance
{
    private const string Gequhai = "https://www.gequhai.com/play/480";
    private const string YouTube = "https://www.youtube.com/watch?v=A1b2C3d4E5f";
    private const string Plain = "Owned morning rises softly\nOwned river follows home\n";
    private const string Timed = "[00:00.00]Owned morning rises softly\n[00:01.25]Owned river follows home\n";
    private static readonly List<object> Checks = new List<object>();
    private static readonly BindingFlags Instance = BindingFlags.NonPublic | BindingFlags.Instance;
    private static readonly Type Parser = typeof(ExperimentalLyricsClient).Assembly.GetType("YrtMusic.ExperimentalLyricsParser", true);
    private static readonly Type Translations = typeof(MainForm).Assembly.GetType("YrtMusic.I18n", true);

    private static MusicItem Song(string url)
    {
        return new MusicItem { Title = "Owned: Morning", Artist = "YRT-GPT", SourcePage = url };
    }

    private static void Check(string name, bool passed)
    {
        Checks.Add(new { name = name, passed = passed });
        if (!passed) throw new InvalidOperationException(name);
    }

    private static ExperimentalLyricsDocument Parse(string method, params object[] args)
    {
        return (ExperimentalLyricsDocument)Parser.GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, args);
    }

    private static ExperimentalLyricsClient Client(Func<MusicItem, CancellationToken, Task<ExperimentalLyricsDocument>> fetch)
    {
        ConstructorInfo constructor = typeof(ExperimentalLyricsClient).GetConstructor(Instance, null, new[] { fetch.GetType() }, null);
        return (ExperimentalLyricsClient)constructor.Invoke(new object[] { fetch });
    }

    private static Task<ExperimentalLyricsResult> Download(ExperimentalLyricsClient client, MusicItem song, string path, CancellationToken token)
    {
        return (Task<ExperimentalLyricsResult>)typeof(ExperimentalLyricsClient).GetMethod("DownloadAsync", Instance)
            .Invoke(client, new object[] { song, path, token });
    }

    private static Task<ExperimentalLyricsResult> DownloadWithCache(ExperimentalLyricsClient client, MusicItem song, string path, string cache, CancellationToken token)
    {
        MethodInfo method = typeof(ExperimentalLyricsClient).GetMethod("DownloadWithCacheAsync", Instance);
        Check("Explicit lyrics export supports the verified playback cache", method != null);
        return (Task<ExperimentalLyricsResult>)method.Invoke(client, new object[] { song, path, cache, token });
    }

    private static async Task CheckSourceAndSave(string output)
    {
        var timed = Parse("FromOriginalText", Timed, Gequhai, "Owned fixture");
        var plain = Parse("FromYouTubeDescription", "Video description\nLyrics:\n" + Plain + "Credits: Owned", YouTube);
        Check("Gequhai retains supplied LRC timestamps", timed != null && timed.Format == "lrc" && timed.Text == Timed);
        Check("Exact YouTube description lyrics export as TXT", plain != null && plain.Format == "txt" && plain.Text == Plain);
        var promoLink = Parse("FromYouTubeDescription", "Lyrics:\n" + Plain + "\n🍉Spotify: https://example.invalid/playlist\nExtra promotional material", YouTube);
        Check("A promotional link with an emoji is excluded after the lyric block", promoLink != null && promoLink.Text == Plain);
        var promoHeading = Parse("FromYouTubeDescription", "Lyrics:\n" + Plain + "\nWatch our playlist\nExtra promotional material", YouTube);
        Check("An unlinked promotional heading ends the lyric block", promoHeading != null && promoHeading.Text == Plain);
        var inlineLink = Parse("FromYouTubeDescription", "Lyrics:\n" + Plain + "\nOur playlist (https://example.invalid/watch)\nExtra promotional material", YouTube);
        Check("A URL inside a promotional line ends the lyric block", inlineLink != null && inlineLink.Text == Plain);
        Check("Unmarked video descriptions are skipped", Parse("FromYouTubeDescription", Plain, YouTube) == null);
        Check("Automatic captions are rejected", Parse("FromOriginalText", "Auto-generated captions\n" + Plain, YouTube, "Owned fixture") == null);
        var timestampOnly = Parse("FromOriginalText", "[00:00.00]Owned morning rises softly\n[00:00.000]Owned river follows home", Gequhai, "Owned fixture");
        Check("Repeated zero tags do not establish a timeline", timestampOnly != null && timestampOnly.Format == "txt");
        var embeddedTime = Parse("FromOriginalText", "Owned morning [01:30] rises softly\nOwned river [02:10] follows home", Gequhai, "Owned fixture");
        Check("Timestamps embedded in prose remain TXT", embeddedTime != null && embeddedTime.Format == "txt");

        MethodInfo secureSong = typeof(ExperimentalLyricsClient).GetMethod("TrySecureLyricsSongPage", BindingFlags.NonPublic | BindingFlags.Static);
        Check("Original HTTPS gequhai song page is recognized", (bool)secureSong.Invoke(null, new object[] { Gequhai, null, null }));
        Check("A downgrade to HTTP is refused", !(bool)secureSong.Invoke(null, new object[] { "http://www.gequhai.com/play/480", null, null }));
        CheckPublishedPage(plain);

        var folder = Path.Combine(output, "CustomLyrics");
        var cache = Path.Combine(output, "SeparateCache");
        using (var client = Client((item, token) => Task.FromResult(item.SourcePage == Gequhai ? timed : plain)))
        {
            var first = await Download(client, Song(Gequhai), folder, CancellationToken.None);
            Check("Manual request writes directly to its custom folder", first.Path == Path.Combine(folder, "Owned_ Morning - YRT-GPT.lrc"));
            Check("Manual LRC preserves source text and timing", File.ReadAllText(first.Path) == Timed);
            var duplicate = await Download(client, Song(Gequhai), folder, CancellationToken.None);
            Check("A same-name download cannot overwrite the first copy", duplicate.Path == Path.Combine(folder, "Owned_ Morning - YRT-GPT (2).lrc") &&
                File.ReadAllText(first.Path) == Timed && File.ReadAllText(duplicate.Path) == Timed);
            var secondSource = await Download(client, Song(YouTube), folder, CancellationToken.None);
            Check("Same-title YouTube lyrics save as a separate, plain TXT file", secondSource.Format == "txt" && File.ReadAllText(secondSource.Path) == Plain);
            Check("Manual downloads create no cache records or unfinished files", Directory.GetFiles(folder).Length == 3 &&
                Directory.GetDirectories(folder).Length == 0);
            var fixtureResult = await client.FetchAsync(Song(Gequhai), cache, CancellationToken.None);
            Check("Independent playback experiment still writes only into its own cache", File.Exists(fixtureResult.Path) &&
                Path.GetDirectoryName(fixtureResult.Path) == Path.Combine(cache, "lyrics") && Directory.GetFiles(folder).Length == 3);
            using (var offline = Client((item, token) => { throw new InvalidOperationException("A verified cache hit must not reach the provider."); }))
            {
                var cachedExport = await DownloadWithCache(offline, Song(Gequhai), Path.Combine(output, "CachedExport"), cache, CancellationToken.None);
                Check("Explicit export reuses verified playback lyrics and preserves the exact LRC", cachedExport.Status == ExperimentalLyricsStatus.Found &&
                    File.ReadAllText(cachedExport.Path) == Timed);
            }
            File.WriteAllText(fixtureResult.Path, "invalid cache text");
            using (var offline = Client((item, token) => Task.FromResult<ExperimentalLyricsDocument>(null)))
            {
                var badExport = await DownloadWithCache(offline, Song(Gequhai), Path.Combine(output, "InvalidCacheExport"), cache, CancellationToken.None);
                Check("A damaged cache never supplies lyrics for export", badExport.Status == ExperimentalLyricsStatus.NotFound &&
                    !Directory.Exists(Path.Combine(output, "InvalidCacheExport")));
            }
            var repaired = await client.FetchAsync(Song(Gequhai), cache, CancellationToken.None);
            Check("Damaged cache lyrics are fetched again and repaired", repaired.Status == ExperimentalLyricsStatus.Found &&
                File.ReadAllText(repaired.Path) == Timed);
        }

        var absent = Path.Combine(output, "Absent");
        using (var client = Client((item, token) => Task.FromResult<ExperimentalLyricsDocument>(null)))
        {
            var missing = await Download(client, Song(Gequhai), absent, CancellationToken.None);
            Check("Missing lyrics leave the destination untouched", missing.Status == ExperimentalLyricsStatus.NotFound && !Directory.Exists(absent));
        }

        using (var client = Client((item, token) => Task.FromResult(plain)))
        {
            bool rejected = false;
            try { await Download(client, Song(Gequhai), absent, CancellationToken.None); }
            catch (InvalidDataException) { rejected = true; }
            Check("An exact-track mismatch cannot write a file", rejected && !Directory.Exists(absent));
        }

        var waitDocument = new TaskCompletionSource<ExperimentalLyricsDocument>();
        using (var client = Client((item, token) => waitDocument.Task))
        using (var cancel = new CancellationTokenSource())
        {
            var song = Song(Gequhai);
            var pending = Download(client, song, absent, cancel.Token);
            cancel.Cancel();
            waitDocument.SetResult(timed);
            bool cancelled = false;
            try { await pending; }
            catch (OperationCanceledException) { cancelled = true; }
            Check("Cancelling an in-flight request creates no output", cancelled && !Directory.Exists(absent));
        }

        var newDocument = new TaskCompletionSource<ExperimentalLyricsDocument>();
        using (var client = Client((item, token) => newDocument.Task))
        {
            var song = Song(Gequhai);
            var pending = Download(client, song, Path.Combine(output, "TrackSnapshot"), CancellationToken.None);
            song.Title = "Different selection";
            song.SourcePage = YouTube;
            newDocument.SetResult(timed);
            var completed = await pending;
            Check("Changing the selected song cannot retarget a pending lyrics export", completed.SourceUrl == Gequhai &&
                Path.GetFileName(completed.Path) == "Owned_ Morning - YRT-GPT.lrc");
        }

        int calls = 0;
        using (var client = Client((item, token) =>
        {
            calls++;
            throw new GequhaiSiteAttentionException("Owned cooldown fixture", GequhaiAttentionKind.RateLimited, 8);
        }))
        {
            var first = await Download(client, Song(Gequhai), absent, CancellationToken.None);
            var second = await Download(client, Song(Gequhai), absent, CancellationToken.None);
            Check("Gequhai wait is reported and no retry occurs before it expires", first.RetryAfterSeconds == 8 &&
                second.RetryAfterSeconds.GetValueOrDefault() > 0 && calls == 1 && !Directory.Exists(absent));
        }
    }

    private static void CheckPublishedPage(ExperimentalLyricsDocument plain)
    {
        const BindingFlags flags = BindingFlags.NonPublic | BindingFlags.Static;
        var clientType = typeof(ExperimentalLyricsClient);
        var snapshot = new Dictionary<string, object>
        {
            { "url", "https://gequhai.com/play/480" }, { "ready", true }, { "songPage", true }, { "button", true },
            { "href", "/owned-fixture.lrc" }, { "raw", Timed }, { "plain", Plain }
        };
        MethodInfo readPage = clientType.GetMethod("ReadPublishedGequhaiLyrics", flags);
        var published = (ExperimentalLyricsDocument)readPage.Invoke(null, new object[] { snapshot, "480" });
        Check("Published timed text is accepted only from its confirmed original song page",
            published != null && published.Format == "lrc" && published.SourceUrl == Gequhai &&
            readPage.Invoke(null, new object[] { snapshot, "481" }) == null);
        MethodInfo readLink = clientType.GetMethod("PublishedGequhaiLyricsLink", flags);
        Check("An attached lyrics link resolves against the actual confirmed HTTPS host",
            ((Uri)readLink.Invoke(null, new object[] { snapshot })).AbsoluteUri == "https://gequhai.com/owned-fixture.lrc");
        snapshot["href"] = "https://example.invalid/owned-fixture.lrc";
        Check("A third-party lyrics link is refused", readLink.Invoke(null, new object[] { snapshot }) == null);
        MethodInfo readResponse = clientType.GetMethod("ReadGequhaiLyricsLink", flags);
        var unavailable = new Dictionary<string, object> { { "ok", false }, { "attention", "HTTP 500" } };
        Check("Broken optional link falls back to confirmed original page text",
            Object.ReferenceEquals(published, readResponse.Invoke(null, new object[] { unavailable, Gequhai, published })));
        unavailable["attention"] = "429 Too Many 18 秒后再试";
        bool waited = false;
        try { readResponse.Invoke(null, new object[] { unavailable, Gequhai, published }); }
        catch (TargetInvocationException e)
        {
            var attention = e.InnerException as GequhaiSiteAttentionException;
            waited = attention != null && attention.ReportedWaitSeconds == 18;
        }
        Check("An explicit wait takes precedence over optional page fallback", waited);
        var ready = new Dictionary<string, object> { { "ok", true }, { "text", Timed } };
        var linked = (ExperimentalLyricsDocument)readResponse.Invoke(null, new object[] { ready, Gequhai, plain });
        Check("A verified same-origin LRC takes precedence over plain page text", linked != null && linked.Format == "lrc" && linked.Text == Timed);
    }

    private static void CheckFolderSetting(string output)
    {
        string data = Path.Combine(output, "IsolatedSettings");
        string normalMusic = Path.Combine(output, "Audio");
        string lyricsPath = Path.Combine(output, "LyricsSetting");
        Type formType = typeof(MainForm);
        PropertyInfo property = formType.GetProperty("LyricsDownloadFolder", Instance);
        MethodInfo save = formType.GetMethod("SaveSettings", Instance);
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.json"),
            new JavaScriptSerializer().Serialize(new { CacheDirectory = Path.Combine(output, "PlaybackPageCache") }));
        using (var form = new MainForm(data, normalMusic))
        {
            var expected = Environment.GetFolderPath(Environment.SpecialFolder.MyMusic, Environment.SpecialFolderOption.DoNotVerify);
            Check("Default lyrics path is Windows Music, independent of the audio export path",
                (string)property.GetValue(form, null) == expected && expected != normalMusic);
            property.SetValue(form, lyricsPath, null);
            Check("Custom lyrics path can be saved independently", (bool)save.Invoke(form, new object[0]));
            CheckLocalSidecars(form, output);
            CheckPlaybackPageReuse(form);
        }
        using (var form = new MainForm(data, normalMusic))
        {
            Check("Custom lyrics path survives reopening the application settings", (string)property.GetValue(form, null) == lyricsPath);
        }
    }

    private static void CheckLocalSidecars(MainForm form, string output)
    {
        string audio = Path.Combine(output, "Owned local lyrics.wav");
        string lrc = Path.ChangeExtension(audio, "LRC");
        string txt = Path.ChangeExtension(audio, "TXT");
        File.WriteAllBytes(audio, new byte[] { 0 });
        File.WriteAllText(lrc, "[00:00.00]春风吹过\n[00:02.50]星光点点\n", Encoding.GetEncoding(54936));
        File.WriteAllText(txt, "Owned fallback text", new UTF8Encoding(true));
        var track = new MusicItem { Title = "Owned local lyrics", ProviderId = "local", FilePath = audio };
        MethodInfo read = typeof(MainForm).GetMethod("ReadLocalSidecarLyrics", Instance);
        object timeline = read.Invoke(form, new object[] { track });
        Check("Uppercase GB18030 LRC is preferred over the same-name TXT",
            TimelineValue<bool>(timeline, "HasTiming") && TimelineValue<string>(timeline, "Text") == "春风吹过\n\n星光点点");
        File.WriteAllBytes(lrc, new byte[] { 0xef, 0xbb, 0xbf, 0xff });
        timeline = read.Invoke(form, new object[] { track });
        Check("An invalid encoded LRC falls back to the same-name untimed TXT",
            !TimelineValue<bool>(timeline, "HasTiming") && TimelineValue<string>(timeline, "Text") == "Owned fallback text");
    }

    private static T TimelineValue<T>(object timeline, string name)
    { return timeline == null ? default(T) : (T)timeline.GetType().GetProperty(name, Instance).GetValue(timeline, null); }

    private static void CheckPlaybackPageReuse(MainForm form)
    {
        var service = (MusicService)typeof(MainForm).GetField("service", Instance).GetValue(form);
        Type serviceType = typeof(MusicService);
        string root = (string)typeof(MainForm).GetField("audioCacheRoot", Instance).GetValue(form);
        FieldInfo passiveRoot = serviceType.GetField("PlaybackLyricsCacheRoot", Instance);
        Check("Standard startup enables passive reuse of the existing playback page", passiveRoot.GetValue(service) as string == root);
        var page = new Dictionary<string, object>
        {
            { "url", Gequhai }, { "ready", true }, { "songPage", true }, { "button", true }, { "raw", Timed }, { "plain", Plain }
        };
        MethodInfo preload = serviceType.GetMethod("PreloadPublishedGequhaiLyrics", Instance);
        preload.Invoke(service, new object[] { root, "480", page, CancellationToken.None });
        bool found = SpinWait.SpinUntil(() => Directory.Exists(Path.Combine(root, "lyrics")) &&
            Directory.GetFiles(Path.Combine(root, "lyrics"), "*.json").Length == 1, TimeSpan.FromSeconds(4));
        Check("A verified timed playback snapshot writes one exact-track cache record without a provider request", found);
        var cacheType = serviceType.Assembly.GetType("YrtMusic.ExperimentalLyricsCache", true);
        MethodInfo readCache = cacheType.GetMethod("TryRead", BindingFlags.NonPublic | BindingFlags.Static);
        object[] args = { root, "gequhai:480", null };
        var cached = (ExperimentalLyricsResult)readCache.Invoke(null, args);
        Check("Audio-page reuse preserves the exact original timings and track URL",
            cached != null && cached.Format == "lrc" && cached.SourceUrl == Gequhai && (string)args[2] == Timed);
    }

    private static void CheckNativeNotice(string output)
    {
        var song = Song(Gequhai);
        Type formType = typeof(MainForm);
        MethodInfo download = formType.GetMethod("DownloadLyricsAsync", Instance);
        MethodInfo opening = typeof(ToolStripDropDown).GetMethod("OnOpening", Instance);
        MethodInfo showNotice = formType.GetMethod("ShowPendingLyricsNotice", Instance);
        MethodInfo requestExit = formType.GetMethod("RequestExit", Instance);
        string data = Path.Combine(output, "IsolatedNativeNotice");
        using (var form = new MainForm(data, Path.Combine(output, "Audio")))
        {
            var rows = (BindingList<MusicItem>)formType.GetField("items", Instance).GetValue(form);
            var grid = (DataGridView)formType.GetField("results", Instance).GetValue(form);
            var menu = (ContextMenuStrip)formType.GetField("resultMenu", Instance).GetValue(form);
            var lyrics = (ToolStripMenuItem)menu.Items["DownloadLyricsMenu"];
            Exception error = null;
            bool approvedFolder = false;
            Func<MusicItem, string, CancellationToken, Task<ExperimentalLyricsResult>> fetch =
                (track, folder, token) =>
                {
                    approvedFolder = track == song && folder == Path.Combine(output, "NoticeTarget");
                    return Task.FromResult(ClientMissing());
                };
            formType.GetField("lyricsDownloadOverride", Instance).SetValue(form, fetch);
            formType.GetProperty("LyricsDownloadFolder", Instance).SetValue(form, Path.Combine(output, "NoticeTarget"), null);
            form.Shown += delegate
            {
                form.BeginInvoke((Action)delegate
                {
                    try
                    {
                        bool centered = false, noticeWasShown = false;
                        var language = Translations.GetProperty("Language", BindingFlags.NonPublic | BindingFlags.Static);
                        string originalLanguage = (string)language.GetValue(null, null);
                        rows.Add(song);
                        grid.Focus();
                        grid.CurrentCell = grid.Rows[0].Cells["Title"];
                        var cursor = Cursor.Position;
                        try
                        {
                            Rectangle title = grid.GetCellDisplayRectangle(grid.Columns["Title"].Index, 0, true);
                            Cursor.Position = grid.PointToScreen(new Point(title.Left + title.Width / 2, title.Top + title.Height / 2));
                            opening.Invoke(menu, new object[] { new CancelEventArgs() });
                        }
                        finally { Cursor.Position = cursor; }
                        Check("A gequhai result exposes the real Download lyrics menu item", lyrics != null && lyrics.Enabled && lyrics.Text == Translate("Download lyrics"));
                        using (var watcher = new System.Windows.Forms.Timer { Interval = 50 })
                        {
                            watcher.Tick += delegate
                            {
                                Form notice = Application.OpenForms.Cast<Form>().FirstOrDefault(candidate => candidate.Name == "LyricsDownloadNotice");
                                if (notice == null) return;
                                noticeWasShown = true;
                                Label label = notice.Controls.Find("LyricsNotFoundMessage", true).OfType<Label>().FirstOrDefault();
                                Rectangle owner = form.Bounds, dialog = notice.Bounds;
                                centered = notice.Owner == form && label != null && label.Text == Translate("Lyrics not found") &&
                                    Math.Abs(owner.Left + owner.Width / 2 - dialog.Left - dialog.Width / 2) <= 4 &&
                                    Math.Abs(owner.Top + owner.Height / 2 - dialog.Top - dialog.Height / 2) <= 4;
                                notice.DialogResult = DialogResult.OK;
                            };
                            watcher.Start();
                            lyrics.PerformClick();
                            Check("Clicking Download lyrics uses the configured folder and shows a centered native notice", noticeWasShown && centered && approvedFolder);
                            Check("Missing lyrics notice preserves the setting, language, and empty destination",
                                (string)language.GetValue(null, null) == originalLanguage && !Directory.Exists(Path.Combine(output, "NoticeTarget")));

                            noticeWasShown = false;
                            form.Hide();
                            ((Task)download.Invoke(form, new object[] { song })).GetAwaiter().GetResult();
                            Check("A hidden window defers its missing-lyrics notice", !noticeWasShown &&
                                (bool)formType.GetField("lyricsNotFoundPending", Instance).GetValue(form));
                            form.Show();
                            showNotice.Invoke(form, new object[0]);
                            Check("Restoring the window shows its deferred centered notice", noticeWasShown && centered &&
                                !(bool)formType.GetField("lyricsNotFoundPending", Instance).GetValue(form));
                        }
                    }
                    catch (Exception failure) { error = failure; }
                    finally
                    {
                        if (requestExit == null) form.Close();
                        else requestExit.Invoke(form, new object[0]);
                    }
                });
            };
            Application.Run(form);
            if (error != null) throw error;
        }
    }

    private static ExperimentalLyricsResult ClientMissing()
    {
        return (ExperimentalLyricsResult)typeof(ExperimentalLyricsResult)
            .GetMethod("Missing", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[0]);
    }

    private static string Translate(string key)
    {
        return (string)Translations.GetMethod("T", BindingFlags.NonPublic | BindingFlags.Static)
            .Invoke(null, new object[] { key, new object[0] });
    }

    private static string Sha(string path)
    {
        using (var stream = File.OpenRead(path))
        using (var digest = SHA256.Create()) return BitConverter.ToString(digest.ComputeHash(stream)).Replace("-", "");
    }

    [STAThread]
    private static int Main(string[] args)
    {
        string folder = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(folder);
        string exe = typeof(MainForm).Assembly.Location;
        string hash = Sha(exe);
        string failure = null;
        try
        {
            CheckSourceAndSave(folder).GetAwaiter().GetResult();
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            CheckFolderSetting(folder);
            if (args.Length < 2 || args[1] != "backend-only") CheckNativeNotice(folder);
        }
        catch (Exception error) { failure = error.ToString(); }
        bool unchanged = Sha(exe) == hash;
        bool passed = failure == null && unchanged;
        File.WriteAllText(Path.Combine(folder, "LyricsDownloadAcceptance.json"), new JavaScriptSerializer().Serialize(new
        {
            passed = passed, applicationSha256 = hash, applicationVersion = typeof(MainForm).Assembly.GetName().Version.ToString(),
            actualNetwork = false, fixtureOnly = true, unchanged = unchanged, error = failure, checks = Checks
        }));
        Console.WriteLine(Checks.Count + " lyrics checks recorded. " + (passed ? "Passed." : failure));
        return passed ? 0 : 1;
    }
}
