// YRT-GPT. Original-source lyrics for explicit downloads and the independent development test.
using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    public enum ExperimentalLyricsStatus { Found, NotFound, Unavailable }

    public sealed class ExperimentalLyricsResult
    {
        public ExperimentalLyricsStatus Status { get; private set; }
        public string Path { get; private set; }
        public string SourceUrl { get; private set; }
        public string Format { get; private set; }
        public string Detail { get; private set; }
        public int? RetryAfterSeconds { get; private set; }
        internal ExperimentalLyricsResult(ExperimentalLyricsStatus status, string path, string source, string format, string detail, int? retryAfter)
        { Status = status; Path = path; SourceUrl = source; Format = format; Detail = detail; RetryAfterSeconds = retryAfter; }
        internal static ExperimentalLyricsResult Missing()
        { return new ExperimentalLyricsResult(ExperimentalLyricsStatus.NotFound, null, null, null, "No confirmed original-source lyrics were found.", null); }
        internal static ExperimentalLyricsResult Unavailable(string detail, int? retryAfter)
        { return new ExperimentalLyricsResult(ExperimentalLyricsStatus.Unavailable, null, null, null, detail, retryAfter); }
    }

    // These documents are created only from an original site's explicit lyrics entry,
    // or an explicitly marked lyrics block in the original YouTube description.
    // Captions, speech recognition and cross-site title matching are not providers.
    public sealed class ExperimentalLyricsDocument
    {
        public string Text { get; private set; }
        public string Format { get; private set; }
        public string SourceUrl { get; private set; }
        public string Evidence { get; private set; }
        public ExperimentalLyricsDocument(string text, string format, string sourceUrl, string evidence)
        { Text = text; Format = format; SourceUrl = sourceUrl; Evidence = evidence; }
    }

    internal static class ExperimentalLyricsParser
    {
        internal const int MaximumCharacters = 262144;
        private const string TimestampPattern = @"\[([0-9]{1,3}):([0-5][0-9])(?:[.:]([0-9]{1,3}))?\]";
        private static readonly Regex Timestamp = new Regex(TimestampPattern, RegexOptions.CultureInvariant);
        private static readonly Regex TimedLine = new Regex(@"^\s*(?:" + TimestampPattern + ")+", RegexOptions.CultureInvariant);
        private static readonly Regex Heading = new Regex(@"^(?:lyrics|歌词|歌詞)\s*[:：]?$|^\[(?:lyrics|歌词|歌詞)\]$|^【(?:lyrics|歌词|歌詞)】$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Ending = new Regex(@"^(?:\[?(?:end(?: of)? lyrics|lyrics end)\]?|歌词结束|歌詞結束)\s*[:：]?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Link = new Regex(@"(?:https?://|www\.)[^\s]+", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
        private static readonly Regex Footer = new Regex(
            @"^[\p{P}\p{S}\s]*(?:(?:follow|subscribe|stream|download|listen|watch)\s+(?:us\b|on\b|our\b|now\b|here\b|more\b|the\s+(?:official\s+)?(?:video|playlist|album)\b)|(?:follow|subscribe|stream|download|listen|watch|credits|copyright|producer|produced by|director|directed by|music video|links?|social|spotify|apple music|youtube music|amazon music|instagram|facebook|twitter|tiktok|演唱|作词|作詞|作曲|编曲|編曲|制作|製作|录音|錄音|混音)\s*[:：]|(?:all rights reserved|all new (?:episodes|videos))\b|[©℗])",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

        internal static ExperimentalLyricsDocument FromOriginalText(string text, string sourceUrl, string evidence)
        {
            text = Normalize(text);
            if (!HasLyrics(text)) return null;
            bool timed = HasTimeline(text);
            return new ExperimentalLyricsDocument(text + "\n", timed ? "lrc" : "txt", sourceUrl, evidence);
        }

        internal static ExperimentalLyricsDocument FromYouTubeDescription(string description, string sourceUrl)
        {
            if (description == null || description.Length > MaximumCharacters) return null;
            string[] lines = Normalize(description).Split('\n');
            int start = -1;
            for (int i = 0; i < lines.Length; i++)
                if (Heading.IsMatch(lines[i].Trim())) { start = i + 1; break; }
            if (start < 0) return null;
            StringBuilder block = new StringBuilder(); int blanks = 0;
            for (int i = start; i < lines.Length; i++)
            {
                string line = lines[i].TrimEnd(); string trimmed = line.Trim();
                if (Ending.IsMatch(trimmed) || Link.IsMatch(trimmed) || Footer.IsMatch(trimmed) || (i > start && Heading.IsMatch(trimmed))) break;
                if (trimmed.Length == 0) { if (++blanks >= 2) break; }
                else blanks = 0;
                block.AppendLine(line);
            }
            return FromOriginalText(block.ToString(), sourceUrl, "Original YouTube video description: explicit lyrics block");
        }

        private static string Normalize(string text)
        {
            if (text == null || text.Length > MaximumCharacters) return "";
            return text.TrimStart('\uFEFF').Replace("\r\n", "\n").Replace('\r', '\n').Trim();
        }
        private static bool HasTimeline(string text)
        {
            int? firstTime = null;
            foreach (string line in text.Split('\n'))
            {
                Match prefix = TimedLine.Match(line);
                if (!prefix.Success || !HasLetters(line.Substring(prefix.Length))) continue;
                if (firstTime.HasValue && Timestamp.Matches(prefix.Value).Cast<Match>().Any(tag => TimeInMilliseconds(tag) != firstTime.Value)) return true;
                if (!firstTime.HasValue) firstTime = TimeInMilliseconds(Timestamp.Match(prefix.Value));
            }
            return false;
        }
        private static int TimeInMilliseconds(Match tag)
        {
            return Int32.Parse(tag.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture) * 60000 +
                Int32.Parse(tag.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture) * 1000 +
                Int32.Parse(tag.Groups[3].Value.PadRight(3, '0'), System.Globalization.CultureInfo.InvariantCulture);
        }
        private static bool HasLyrics(string text)
        {
            if (String.IsNullOrWhiteSpace(text) || text.IndexOf('\0') >= 0 || text.IndexOf('\uFFFD') >= 0) return false;
            if (Regex.IsMatch(text, @"<\s*(?:!doctype|html|script|body|head)\b|WEBVTT|-->.*[0-9]|auto[- ]generated|自动(?:生成|字幕)|自動(?:生成|字幕)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return false;
            if (Regex.IsMatch(text, @"暂无歌词|暫無歌詞|没有歌词|沒有歌詞|歌词暂无|纯音乐|純音樂|请欣赏|請欣賞|\bno lyrics\b|\binstrumental\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)) return false;
            string[] body = text.Split('\n').Where(line => !Regex.IsMatch(line.Trim(), @"^\[(?:ar|ti|al|by|offset|re|ve|length):", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)).Select(line => Timestamp.Replace(line, "")).Where(HasLetters).ToArray();
            return body.Length >= 2 && body.Sum(line => line.Count(Char.IsLetter)) >= 12;
        }
        private static bool HasLetters(string line) { return !String.IsNullOrWhiteSpace(line) && line.Any(Char.IsLetter); }
    }

    public sealed partial class ExperimentalLyricsClient : IDisposable
    {
        private readonly string componentDirectory;
        private readonly Func<MusicItem, CancellationToken, Task<ExperimentalLyricsDocument>> fixtureProvider;
        private readonly SemaphoreSlim serial = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private readonly GequhaiRequestPolicy gequhaiRequests;
        private YouTubeClient youtube;
        private ChromeSession browser;
        private bool disposed;

        // Construction has no network, file or browser side effects.
        public ExperimentalLyricsClient(string youtubeComponentDirectory) : this(youtubeComponentDirectory, new GequhaiRequestPolicy()) { }
        internal ExperimentalLyricsClient(string youtubeComponentDirectory, GequhaiRequestPolicy sitePolicy)
        {
            componentDirectory = youtubeComponentDirectory;
            gequhaiRequests = sitePolicy;
        }
        internal ExperimentalLyricsClient(Func<MusicItem, CancellationToken, Task<ExperimentalLyricsDocument>> provider)
            : this(null, new GequhaiRequestPolicy())
        {
            if (provider == null) throw new ArgumentNullException("provider");
            fixtureProvider = provider;
        }

        public async Task<ExperimentalLyricsResult> FetchAsync(MusicItem item, string cacheRoot, CancellationToken token)
        {
            if (String.IsNullOrWhiteSpace(cacheRoot)) throw new ArgumentNullException("cacheRoot");
            return await FetchAndSaveAsync(item, cacheRoot, cacheRoot, true, token).ConfigureAwait(false);
        }

        internal Task<ExperimentalLyricsResult> DownloadAsync(MusicItem item, string directory, CancellationToken token)
        { return DownloadWithCacheAsync(item, directory, null, token); }

        internal Task<ExperimentalLyricsResult> DownloadWithCacheAsync(MusicItem item, string directory, string cacheRoot, CancellationToken token)
        {
            if (String.IsNullOrWhiteSpace(directory)) throw new ArgumentNullException("directory");
            return FetchAndSaveAsync(item, directory, cacheRoot, false, token);
        }

        internal Task<ExperimentalLyricsResult> DownloadCompanionAsync(MusicItem item, string audio, string cacheRoot, CancellationToken token)
        {
            string path = Path.GetFullPath(audio);
            return FetchAndSaveAsync(item, Path.GetDirectoryName(path), cacheRoot, false, token, path);
        }

        private async Task<ExperimentalLyricsResult> FetchAndSaveAsync(MusicItem item, string directory, string cacheRoot, bool developmentCache, CancellationToken token, string companionAudio = null)
        {
            if (item == null) throw new ArgumentNullException("item");
            // Snapshot source identity before yielding; a view refresh cannot retarget a request.
            MusicItem snapshot = new MusicItem { Title = item.Title, Artist = item.Artist, SourcePage = item.SourcePage, ProviderId = item.ProviderId, SourceId = item.SourceId };
            string key = ExperimentalLyricsCache.Identity(snapshot);
            if (key == null) return ExperimentalLyricsResult.Missing();
            using (CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token))
            {
                bool entered = false;
                try
                {
                    await serial.WaitAsync(linked.Token).ConfigureAwait(false); entered = true;
                    linked.Token.ThrowIfCancellationRequested();
                    if (!String.IsNullOrWhiteSpace(cacheRoot))
                    {
                        string text = null;
                        ExperimentalLyricsResult cached = await Task.Run(() => ExperimentalLyricsCache.TryRead(cacheRoot, key, out text),
                            linked.Token).ConfigureAwait(false);
                        linked.Token.ThrowIfCancellationRequested();
                        if (cached != null)
                        {
                            if (developmentCache) return cached;
                            return LyricsFile.Save(directory, key, snapshot,
                                new ExperimentalLyricsDocument(text, cached.Format, cached.SourceUrl, cached.Detail), linked.Token, companionAudio);
                        }
                    }
                    if (AudioSources.IsGequhai(snapshot))
                    {
                        if (developmentCache) await gequhaiRequests.WaitAsync(linked.Token).ConfigureAwait(false);
                        else
                        {
                            TimeSpan remaining = gequhaiRequests.RemainingWait;
                            if (remaining > TimeSpan.Zero)
                                return ExperimentalLyricsResult.Unavailable("gequhai is asking clients to wait.", (int)Math.Ceiling(remaining.TotalSeconds));
                        }
                    }
                    ExperimentalLyricsDocument document;
                    try
                    {
                        document = fixtureProvider == null
                            ? await FetchOriginalAsync(snapshot, linked.Token).ConfigureAwait(false)
                            : await fixtureProvider(snapshot, linked.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) { throw; }
                    catch (GequhaiSiteAttentionException) { throw; }
                    catch (Exception)
                    {
                        linked.Token.ThrowIfCancellationRequested();
                        return ExperimentalLyricsResult.Unavailable("The original lyrics source could not be read.", null);
                    }
                    linked.Token.ThrowIfCancellationRequested();
                    if (document == null) return ExperimentalLyricsResult.Missing();
                    return developmentCache
                        ? ExperimentalLyricsCache.Write(directory, key, document, linked.Token)
                        : LyricsFile.Save(directory, key, snapshot, document, linked.Token, companionAudio);
                }
                catch (OperationCanceledException) { linked.Token.ThrowIfCancellationRequested(); throw; }
                catch (GequhaiSiteAttentionException attention)
                {
                    gequhaiRequests.Observe(attention);
                    return ExperimentalLyricsResult.Unavailable(attention.Message, attention.ReportedWaitSeconds);
                }
                catch (Exception)
                {
                    linked.Token.ThrowIfCancellationRequested();
                    if (!developmentCache) throw;
                    return ExperimentalLyricsResult.Unavailable("The experimental lyrics cache could not be read or saved.", null);
                }
                finally { if (entered) serial.Release(); }
            }
        }

        private async Task<ExperimentalLyricsDocument> FetchOriginalAsync(MusicItem item, CancellationToken token)
        {
            if (AudioSources.IsYouTube(item))
            {
                if (youtube == null) youtube = new YouTubeClient(componentDirectory);
                string description = await youtube.GetOriginalLyricsDescriptionAsync(item, token).ConfigureAwait(false);
                string id; if (!AudioSources.TryYouTubeId(item.SourcePage, out id)) return null;
                return ExperimentalLyricsParser.FromYouTubeDescription(description, "https://www.youtube.com/watch?v=" + id);
            }
            return AudioSources.IsGequhai(item) ? await FetchGequhaiAsync(item, token).ConfigureAwait(false) : null;
        }

        public void Dispose()
        {
            if (disposed) return; disposed = true; lifetime.Cancel();
            if (youtube != null) youtube.Dispose();
            if (browser != null) browser.Dispose();
            // The unique temporary profile is never a user's regular browser profile.
            // It is left for the operating system's temporary-file cleanup if still locked.
        }
    }
}
