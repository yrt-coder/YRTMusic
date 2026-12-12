// YRT-GPT. Pinned, hidden YouTube metadata worker. Media URLs never leave RAM here.
using System;
using System.Collections;
using System.Collections.Generic;
using System.ComponentModel;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace YrtMusic
{
    public sealed partial class YouTubeClient : IDisposable
    {
        public const int MaximumSearchResults = 1000;
        public const string AudioCacheVariant = "aac-m4a-source-v1";
        private const string AudioFormatSelector = "bestaudio[ext=m4a][protocol=https]/bestaudio[ext=m4a]";
        private const string AudioMetadataFields = "%(.{id,title,track,artist,channel,uploader,duration,thumbnail,thumbnails,acodec,vcodec,ext,protocol,url,filesize,format_id,http_headers})j";
#if YRT_X86 || YRT_ARM64
        // The non-x64 build embeds its reviewed exact manifest into the signed
        // application. The runtime file must match those build-time bytes.
        public static readonly string ComponentManifestSha256 = EmbeddedManifestDigest();
        private static string EmbeddedManifestDigest()
        {
            using (Stream stream = typeof(YouTubeClient).Assembly.GetManifestResourceStream("YrtMusic.YouTubeManifest"))
            {
                if (stream == null || stream.Length <= 0 || stream.Length > 65536) throw new InvalidDataException("The architecture-specific YouTube manifest was not embedded at build time.");
                return Hash(stream);
            }
        }
#else
        public const string ComponentManifestSha256 = "C5722736EF272FA33B14E7B512836426FAE3360D743E3123FBBFCBC440CFB29C";
#endif
        private readonly string directory, manifestDigest;
        private readonly Func<Uri, Uri> proxyOverride;
        private readonly int timeoutOverride;
        private readonly object gate = new object();
        private readonly Dictionary<string, FileStream> lockedTools = new Dictionary<string, FileStream>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> expectedTools = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, YouTubeAudioDescriptor> resolved = new Dictionary<string, YouTubeAudioDescriptor>(StringComparer.Ordinal);
        private readonly SemaphoreSlim worker = new SemaphoreSlim(1, 1);
        private readonly SemaphoreSlim searchWorker = new SemaphoreSlim(1, 1);
        private readonly CancellationTokenSource lifetime = new CancellationTokenSource();
        private bool manifestLoaded, disposed;

        public YouTubeClient(string componentDirectory) : this(componentDirectory, ComponentManifestSha256, null, 0) { }
        internal YouTubeClient(string componentDirectory, string expectedManifestDigest) : this(componentDirectory, expectedManifestDigest, null, 0) { }
        internal YouTubeClient(string componentDirectory, string expectedManifestDigest, Func<Uri, Uri> testProxySelector, int testTimeoutMilliseconds)
        {
            if (String.IsNullOrWhiteSpace(componentDirectory)) throw new ArgumentNullException("componentDirectory");
            directory = Path.GetFullPath(componentDirectory).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            manifestDigest = expectedManifestDigest;
            proxyOverride = testProxySelector; timeoutOverride = testTimeoutMilliseconds;
        }

        public string ValidateExecutable(string filename)
        {
            if (!new[] { "yt-dlp.exe", ArchitectureConfig.JavaScriptExecutable, "ffmpeg.exe", "ffprobe.exe" }.Contains(filename, StringComparer.OrdinalIgnoreCase)) throw new ArgumentException("Unknown YouTube component executable.", "filename");
            lock (gate)
            {
                ThrowIfDisposed(); EnsureManifest();
                string path = Path.Combine(directory, filename);
                if (lockedTools.ContainsKey(filename)) return path;
                FileStream stream = null;
                try
                {
                    RejectReparse(path); stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                    if (stream.Length <= 0 || stream.Length > 512L * 1024 * 1024 || Hash(stream) != expectedTools[filename]) throw Failure("ComponentIntegrity", "A YouTube component failed its integrity check. Reinstall the complete application folder.");
                    stream.Position = 0; lockedTools.Add(filename, stream); stream = null; return path;
                }
                catch (YouTubeSourceException) { throw; }
                catch { throw Failure("ComponentMissing", "A YouTube component is missing or cannot be opened. Reinstall the complete application folder."); }
                finally { if (stream != null) stream.Dispose(); }
            }
        }
        private void EnsureManifest()
        {
            if (manifestLoaded) return;
            try
            {
                RejectReparse(directory); string path = Path.Combine(directory, "component-manifest.json"); RejectReparse(path);
                byte[] bytes = File.ReadAllBytes(path);
                if (bytes.Length > 65536 || !Regex.IsMatch(manifestDigest ?? "", "^[A-Fa-f0-9]{64}$") || Hash(bytes) != manifestDigest.ToUpperInvariant()) throw Failure("ComponentIntegrity", "The YouTube component manifest does not match this application. Reinstall the complete application folder.");
                Dictionary<string, object> document = Json(Encoding.UTF8.GetString(bytes).TrimStart('\ufeff'));
                if (Integer(document, "schemaVersion") != 1) throw new InvalidDataException();
                foreach (object raw in Objects(Value(document, "files")))
                {
                    Dictionary<string, object> item = raw as Dictionary<string, object>;
                    string name = Text(item, "name"), digest = Text(item, "sha256").ToUpperInvariant();
                    if (!new[] { "yt-dlp.exe", ArchitectureConfig.JavaScriptExecutable, "ffmpeg.exe", "ffprobe.exe" }.Contains(name, StringComparer.OrdinalIgnoreCase) || !Regex.IsMatch(digest, "^[A-F0-9]{64}$") || expectedTools.ContainsKey(name)) throw new InvalidDataException();
                    expectedTools.Add(name, digest);
                }
                if (expectedTools.Count != 4) throw new InvalidDataException();
                manifestLoaded = true;
            }
            catch (YouTubeSourceException) { expectedTools.Clear(); throw; }
            catch { expectedTools.Clear(); throw Failure("ComponentMissing", "The YouTube components are incomplete. Reinstall the complete application folder."); }
        }

        public Task<List<MusicItem>> SearchAsync(string query, int limit, CancellationToken token) { return SearchAsync(query, limit, token, null); }
        public async Task<List<MusicItem>> SearchAsync(string query, int limit, CancellationToken token, Action<MusicItem> callback)
        {
            query = (query ?? "").Trim();
            if (query.Length == 0 || query.Length > 300 || query.Any(Char.IsControl)) throw new ArgumentException("Enter a search phrase or a public YouTube video link.", "query");
            if (limit <= 0 || limit > MaximumSearchResults) throw new ArgumentOutOfRangeException("limit", "The YouTube search limit is outside the supported range.");
            string id; bool direct = TryVideoId(query, out id); Uri typed;
            if (!direct && Uri.TryCreate(query, UriKind.Absolute, out typed) && (typed.Scheme == "http" || typed.Scheme == "https")) throw new ArgumentException("Enter a public YouTube video link for this source.", "query");
            if (!direct) return await SearchSongsAsync(query, limit, token, callback).ConfigureAwait(false);

            List<MusicItem> items = new List<MusicItem>(); HashSet<string> seen = new HashSet<string>(StringComparer.Ordinal);
            Dictionary<string, object> exactMetadata = null;
            YouTubeSourceException lineParserFailure = null;
            string[] args = { "--no-playlist", "--ignore-no-formats-error", "--print", AudioMetadataFields, "-f", AudioFormatSelector, Canonical(id) };
            Action<string> readResult = delegate(string line)
            {
                Dictionary<string, object> json;
                try { json = Json(line); }
                catch (YouTubeSourceException error)
                {
                    if (error.Code == "InvalidResponse") lineParserFailure = error;
                    throw;
                }
                string videoId = Text(json, "id");
                if (videoId == id) exactMetadata = json;
            };
            bool useLegacyLookup = false;
            try
            {
                await InvokeAsync(args, true, 60000, 32 * 1024 * 1024, 8 * 1024 * 1024, token, readResult).ConfigureAwait(false);
            }
            catch (YouTubeSourceException error)
            {
                // The worker and other failures can also use InvalidResponse. Only retry this parser's exception.
                if (!Object.ReferenceEquals(error, lineParserFailure)) throw;
                useLegacyLookup = true;
            }
            if (useLegacyLookup)
            {
                token.ThrowIfCancellationRequested();
                exactMetadata = null;
                await InvokeAsync(new[] { "--no-playlist", "--ignore-no-formats-error", "--print", AudioMetadataFields, Canonical(id) },
                    true, 60000, 32 * 1024 * 1024, 8 * 1024 * 1024, token, readResult).ConfigureAwait(false);
            }
            token.ThrowIfCancellationRequested();
            if (exactMetadata == null) return items;
            MusicItem song = ReadSong(id, exactMetadata);
            if (song.Title.Length == 0) return items;
            string phrase = CleanText(song.Title + " " + song.Artist, 300);
            List<MusicItem> catalog = await SearchSongsAsync(phrase, 20, token, null).ConfigureAwait(false);
            MusicItem catalogMatch = catalog.FirstOrDefault(candidate => candidate.SourceId == id);
            if (catalogMatch == null)
                throw Failure("NotYouTubeMusicSong", "This link could not be confirmed as a song in YouTube Music.");
            if (!String.IsNullOrWhiteSpace(catalogMatch.Artist)) song.Artist = catalogMatch.Artist;

            if (!useLegacyLookup) RememberLookupAudio(id, exactMetadata);
            items.Add(song);
            if (callback != null) callback(song);
            return items;
        }

        private async Task<List<MusicItem>> SearchSongsAsync(string phrase, int limit, CancellationToken token, Action<MusicItem> callback)
        {
            var items = new List<MusicItem>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var catalog = new Dictionary<string, MusicItem>(StringComparer.Ordinal);
            bool readDump = false;
            var address = new Uri("https://music.youtube.com/search?q=" + Uri.EscapeDataString(phrase) + "#songs");
            var args = new List<string> { "--flat-playlist", "--dump-json", "--playlist-end", limit.ToString(CultureInfo.InvariantCulture), address.AbsoluteUri };
            if (proxyOverride == null) args.InsertRange(0, new[] { "--dump-pages", "--no-quiet" });
            await InvokeAsync(args, false, 90000, 32 * 1024 * 1024, proxyOverride == null ? 8 * 1024 * 1024 : 512 * 1024, token, delegate(string line)
            {
                if (line.Length == 0) return;
                if (readDump)
                {
                    readDump = false;
                    ReadMusicCatalogDump(line, catalog);
                    return;
                }
                if (line[0] == '[') { readDump = IsMusicCatalogDump(line); return; }
                if (proxyOverride == null && line[0] != '{') return;
                Dictionary<string, object> json = Json(line);
                string id = Text(json, "id");
                if (!ValidId(id) || Text(json, "url") != MusicCanonical(id) || !seen.Add(id)) return;
                if (items.Count >= limit) throw Failure("OutputLimit", "The YouTube search returned more results than requested.");
                MusicItem song = ReadSong(id, json);
                if (song.Title.Length == 0) return;
                MusicItem official;
                if (catalog.TryGetValue(id, out official))
                {
                    if (!String.IsNullOrWhiteSpace(official.Artist)) song.Artist = official.Artist;
                    if (song.DurationSeconds <= 0) song.DurationSeconds = official.DurationSeconds;
                }
                items.Add(song);
                if (callback != null) callback(song);
            }, proxyTarget: address, searchCatalog: true).ConfigureAwait(false);
            return items;
        }

        private static MusicItem ReadSong(string id, Dictionary<string, object> metadata)
        {
            var song = new MusicItem
            {
                ProviderId = "youtube", SourceId = id, SourcePage = MusicCanonical(id),
                Title = CleanText(Text(metadata, "track") ?? Text(metadata, "title"), 1000),
                Artist = ReadArtist(metadata), DurationSeconds = Number(metadata, "duration"),
                State = "Ready", Detail = "", ProgressText = ""
            };
            song.ArtworkUrl = ReadTrackThumbnail(song, metadata);
            return song;
        }

        private static string ReadArtist(Dictionary<string, object> metadata)
        {
            return CleanText(Text(metadata, "artist") ?? Text(metadata, "channel") ?? Text(metadata, "uploader"), 500);
        }

        public async Task<YouTubeAudioDescriptor> ResolveAsync(MusicItem item, CancellationToken token)
        {
            string id = ItemId(item); token.ThrowIfCancellationRequested();
            YouTubeAudioDescriptor result = null;
            Func<bool> alreadyResolved = delegate
            {
                lock (gate)
                {
                    ThrowIfDisposed(); PurgeDescriptors(); YouTubeAudioDescriptor hit;
                    if (!resolved.TryGetValue(id, out hit)) return false;
                    result = hit.Copy();
                    return true;
                }
            };
            if (alreadyResolved()) return result;
            Dictionary<string, object> metadata = null;
            var address = new Uri(item.SourcePage == MusicCanonical(id) ? MusicCanonical(id) : Canonical(id));
            string[] options = { "--no-playlist", "--print", AudioMetadataFields, "-f", AudioFormatSelector, address.AbsoluteUri };
            await InvokeAsync(options, true, 60000, 8 * 1024 * 1024, 8 * 1024 * 1024, token,
                delegate(string line) { if (metadata != null) throw Failure("InvalidResponse", "YouTube returned unexpected metadata."); metadata = Json(line); },
                proxyTarget: address, skipWork: alreadyResolved, onSuccess: delegate
                {
                    // Publish before the next request acquires the worker.
                    result = ReadAudioDescriptor(id, metadata);
                    RememberAudioDescriptor(id, result);
                }).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            if (metadata == null) return result;
            if (String.IsNullOrWhiteSpace(item.Artist)) item.Artist = ReadArtist(metadata);
            string thumbnail = ReadTrackThumbnail(item, metadata);
            if (thumbnail != null) item.ArtworkUrl = thumbnail;
            return result;
        }

        private void RememberLookupAudio(string id, Dictionary<string, object> metadata)
        {
            YouTubeAudioDescriptor descriptor;
            try { descriptor = ReadAudioDescriptor(id, metadata); }
            catch (YouTubeSourceException) { return; } // An exact link can still be listed and resolved on demand.
            RememberAudioDescriptor(id, descriptor);
        }

        private void RememberAudioDescriptor(string id, YouTubeAudioDescriptor descriptor)
        {
            lock (gate) { ThrowIfDisposed(); PurgeDescriptors(); resolved[id] = descriptor.Copy(); }
        }

        private static YouTubeAudioDescriptor ReadAudioDescriptor(string id, Dictionary<string, object> metadata)
        {
            string codec = Text(metadata, "acodec") ?? "";
            if (metadata == null || Text(metadata, "id") != id || Text(metadata, "vcodec") != "none" || Text(metadata, "ext") != "m4a" || Text(metadata, "protocol") != "https" || !(codec.StartsWith("mp4a", StringComparison.OrdinalIgnoreCase) || codec.Equals("aac", StringComparison.OrdinalIgnoreCase))) throw Failure("UnsupportedAudio", "This video has no supported direct M4A audio stream.");
            string url = Text(metadata, "url"); Uri media;
            if (!Uri.TryCreate(url, UriKind.Absolute, out media) || !AudioSources.IsYouTubeMediaOrigin(media) || !String.IsNullOrEmpty(media.UserInfo) || !String.IsNullOrEmpty(media.Fragment) || media.AbsolutePath.EndsWith(".m3u8", StringComparison.OrdinalIgnoreCase) || media.AbsolutePath.EndsWith(".mpd", StringComparison.OrdinalIgnoreCase)) throw Failure("UnsupportedAudio", "YouTube returned an unsupported audio address.");
            long length = Integer(metadata, "filesize");
            if (length > 512L * 1024 * 1024) throw Failure("AudioTooLarge", "This audio exceeds the supported per-track size.");
            DateTime expires = DateTime.UtcNow.AddSeconds(60); long providerExpiry = QueryInteger(media, "expire");
            if (providerExpiry > 0)
            {
                DateTime remote; try { remote = new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddSeconds(providerExpiry).AddSeconds(-5); } catch { throw Failure("InvalidResponse", "YouTube returned invalid audio metadata."); }
                if (remote <= DateTime.UtcNow) throw Failure("ExpiredAudio", "The YouTube audio address expired. Try opening the song again.");
                if (remote < expires) expires = remote;
            }
            return new YouTubeAudioDescriptor { Url = media.AbsoluteUri, Headers = Headers(metadata), FormatId = CleanText(Text(metadata, "format_id"), 80), MimeType = "audio/mp4", Extension = "m4a", Length = length > 0 ? (long?)length : null, DurationSeconds = Number(metadata, "duration"), ExpiresUtc = expires };
        }
        private static string ReadTrackThumbnail(MusicItem item, Dictionary<string, object> metadata)
        {
            string primary = TrackArtworkSource.Address(item, Text(metadata, "thumbnail"));
            if (primary != null && primary.IndexOf('?') < 0) return primary;
            IEnumerable candidates = Value(metadata, "thumbnails") as IEnumerable;
            string jpeg = candidates == null || candidates is string ? null :
                candidates.Cast<object>().OfType<Dictionary<string, object>>()
                    .OrderBy(x => Math.Abs(Number(x, "width") - 320))
                    .Select(x => TrackArtworkSource.Address(item, Text(x, "url")))
                    .FirstOrDefault(x => x != null && x.IndexOf('?') < 0);
            return TrackArtworkSource.DisplayAddress(item, jpeg);
        }
        public void Invalidate(MusicItem item) { string id = ItemId(item); lock (gate) resolved.Remove(id); }
        private void PurgeDescriptors() { foreach (string id in resolved.Where(pair => pair.Value.ExpiresUtc <= DateTime.UtcNow).Select(pair => pair.Key).ToArray()) resolved.Remove(id); }

        private async Task InvokeAsync(IEnumerable<string> options, bool needsRuntime, int timeout, int maxBytes,
            int maxLine, CancellationToken token, Action<string> receive, bool downloadVideo = false, Uri proxyTarget = null,
            Func<bool> skipWork = null, Action onSuccess = null, bool searchCatalog = false)
        {
            using (CancellationTokenSource linked = CancellationTokenSource.CreateLinkedTokenSource(token, lifetime.Token))
            {
                SemaphoreSlim slot = downloadVideo ? videoWorker : searchCatalog ? searchWorker : worker;
                bool entered = false;
                try
                {
                    await slot.WaitAsync(linked.Token).ConfigureAwait(false); entered = true; linked.Token.ThrowIfCancellationRequested();
                    if (skipWork != null && skipWork()) return;
                    Uri target = proxyTarget ?? new Uri("https://www.youtube.com/");
                    Task<Uri> proxyQuery = proxyOverride == null
                        ? SystemProxyAsync(target, linked.Token)
                        : Task.FromResult(proxyOverride(target));
                    Tuple<string, string> components;
                    try
                    {
                        components = await Task.Run(() => Tuple.Create(ValidateExecutable("yt-dlp.exe"),
                            needsRuntime ? ValidateExecutable(ArchitectureConfig.JavaScriptExecutable) : null),
                            linked.Token).ConfigureAwait(false);
                    }
                    catch { ObserveFault(proxyQuery); throw; }
                    Uri proxy = await proxyQuery.ConfigureAwait(false);
                    string exe = components.Item1, runtime = components.Item2;
                    List<string> args = new List<string> { "--ignore-config", "--no-update", "--no-cache-dir", "--no-plugin-dirs", "--no-colors", "--encoding", "utf-8", "--no-check-formats", "--socket-timeout", "12", "--retries", "0", "--extractor-retries", "0", "--sleep-requests", "0.75", "--proxy", proxy == null ? "" : proxy.AbsoluteUri };
                    if (!downloadVideo) args.Add("--skip-download");
                    if (runtime != null) args.AddRange(new[] { "--js-runtimes", ArchitectureConfig.JavaScriptRuntime + ":" + runtime }); else args.Add("--no-js-runtimes");
                    args.AddRange(options);
                    using (OwnedProcess process = new OwnedProcess(exe, args, directory))
                    using (linked.Token.Register(process.Kill))
                    {
                        StringBuilder error = new StringBuilder();
                        Task stdout = ReadLinesAsync(process.Output, maxBytes, maxLine, receive, process.Kill);
                        Task stderr = ReadLinesAsync(process.Error, 128 * 1024, 32 * 1024, delegate(string line) { if (error.Length < 32768) error.AppendLine(line.Substring(0, Math.Min(line.Length, 32768 - error.Length))); }, process.Kill);
                        bool exited = await Task.Run(() => process.Wait(timeoutOverride > 0 ? timeoutOverride : timeout)).ConfigureAwait(false);
                        // Even a successfully exited parent must not leave a child
                        // holding a pipe open beyond the request's lifetime.
                        process.Kill();
                        await Task.WhenAll(stdout, stderr).ConfigureAwait(false);
                        linked.Token.ThrowIfCancellationRequested();
                        if (!exited) throw Failure("TimedOut", "YouTube did not respond in time. Try again later.");
                        if (process.ExitCode != 0) throw WorkerFailure(error.ToString(), downloadVideo);
                    }
                    if (onSuccess != null) onSuccess();
                }
                catch (YouTubeSourceException) { linked.Token.ThrowIfCancellationRequested(); throw; }
                catch { linked.Token.ThrowIfCancellationRequested(); throw Failure("InvalidResponse", "The YouTube component returned an invalid response."); }
                finally { if (entered) slot.Release(); }
            }
        }
        private static async Task ReadLinesAsync(Stream stream, int maximumBytes, int maximumLine, Action<string> receive, Action kill)
        {
            byte[] bytes = new byte[8192]; char[] chars = new char[8192]; Decoder decoder = new UTF8Encoding(false, true).GetDecoder(); StringBuilder line = new StringBuilder(); int total = 0;
            try
            {
                int count;
                while ((count = await stream.ReadAsync(bytes, 0, bytes.Length).ConfigureAwait(false)) > 0)
                {
                    total += count; if (total > maximumBytes) throw Failure("OutputLimit", "The YouTube response exceeded its supported size.");
                    int got = decoder.GetChars(bytes, 0, count, chars, 0, false);
                    for (int index = 0; index < got; index++)
                    {
                        char value = chars[index]; if (value == '\n') { if (line.Length > 0) receive(line.ToString().TrimEnd('\r')); line.Clear(); }
                        else { line.Append(value); if (line.Length > maximumLine) throw Failure("OutputLimit", "A YouTube metadata record exceeded its supported size."); }
                    }
                }
                if (decoder.GetCharCount(new byte[0], 0, 0, true) != 0) throw Failure("InvalidResponse", "YouTube returned invalid text metadata.");
                if (line.Length > 0) receive(line.ToString().TrimEnd('\r'));
            }
            catch { kill(); throw; }
            finally { Array.Clear(bytes, 0, bytes.Length); Array.Clear(chars, 0, chars.Length); }
        }
        private static YouTubeSourceException WorkerFailure(string text, bool downloadVideo)
        {
            if (Regex.IsMatch(text, "HTTP(?: Error)? 429|Too Many Requests", RegexOptions.IgnoreCase)) return Failure("RateLimited", "YouTube is limiting requests. Pause and try again later.");
            if (text.IndexOf("Sign in to confirm", StringComparison.OrdinalIgnoreCase) >= 0 || text.IndexOf("login required", StringComparison.OrdinalIgnoreCase) >= 0) return Failure("SignInRequired", "This YouTube video requires account access and cannot be opened here.");
            if (text.IndexOf("JavaScript runtime", StringComparison.OrdinalIgnoreCase) >= 0 || text.IndexOf("challenge solving", StringComparison.OrdinalIgnoreCase) >= 0) return Failure("RuntimeUnavailable", "The YouTube JavaScript component could not resolve this video. Check the installed component version.");
            if (text.IndexOf("Video unavailable", StringComparison.OrdinalIgnoreCase) >= 0 || text.IndexOf("not available", StringComparison.OrdinalIgnoreCase) >= 0 || text.IndexOf("Private video", StringComparison.OrdinalIgnoreCase) >= 0) return Failure("Unavailable", "This YouTube video is unavailable from the current connection.");
            if (Regex.IsMatch(text, "HTTP(?: Error)? 407|Proxy Authentication", RegexOptions.IgnoreCase)) return Failure("ProxyAuthentication", "The Windows proxy requires authentication. Check its access settings.");
            if (downloadVideo)
            {
                if (Regex.IsMatch(text, @"(?im)^ERROR:.*(?:HTTP(?: Error)? 403|Forbidden)"))
                    return Failure("Unavailable", "This YouTube video is unavailable from the current connection.");
                if (Regex.IsMatch(text, @"(?im)^ERROR:.*(?:UNEXPECTED_EOF_WHILE_READING|connection reset|connection broken|remote end closed|timed out|incomplete read|incompleteread|did not get any data blocks)"))
                    return Failure("VideoTransferInterrupted", "The YouTube video transfer was interrupted. Try again.");
                return Failure("SourceFailed", "YouTube could not provide a downloadable copy of this video.");
            }
            return Failure("SourceFailed", "YouTube could not provide this audio. Check the connection or try another result.");
        }
        private static async Task<Uri> SystemProxyAsync(Uri target, CancellationToken token)
        {
            Task<Uri> selection = Task.Run(delegate
            {
                IWebProxy settings = WebRequest.GetSystemWebProxy();
                Uri value = settings == null ? null : settings.GetProxy(target);
                if (value == null || value == target)
                {
                    try { return WindowsAudioProxy.FindFlClash(target, false, Dns.GetHostAddresses(target.IdnHost), true); }
                    catch (System.Net.Sockets.SocketException) { return null; }
                }
                if ((value.Scheme != "http" && value.Scheme != "https" && value.Scheme != "socks5") || !String.IsNullOrEmpty(value.UserInfo) || !String.IsNullOrEmpty(value.Query) || !String.IsNullOrEmpty(value.Fragment)) throw Failure("ProxyConfiguration", "The Windows proxy configuration is not supported. Check its settings.");
                return value;
            });
            Task cancelled = Task.Delay(15000, token);
            if (await Task.WhenAny(selection, cancelled).ConfigureAwait(false) != selection) { ObserveFault(selection); token.ThrowIfCancellationRequested(); throw Failure("TimedOut", "Windows proxy selection did not respond in time."); }
            token.ThrowIfCancellationRequested(); return await selection.ConfigureAwait(false);
        }
        private static Dictionary<string, string> Headers(Dictionary<string, object> metadata)
        {
            Dictionary<string, string> result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); Dictionary<string, object> values = Value(metadata, "http_headers") as Dictionary<string, object>;
            if (values == null) return result;
            foreach (string name in new[] { "User-Agent", "Accept", "Accept-Language", "Referer", "Origin" })
            {
                object raw; if (!values.TryGetValue(name, out raw)) continue; string value = Convert.ToString(raw, CultureInfo.InvariantCulture);
                if (value.Length > 4096 || value.Any(Char.IsControl)) throw Failure("InvalidResponse", "YouTube returned invalid audio headers.");
                if (name == "Referer" || name == "Origin") { Uri uri; if (!Uri.TryCreate(value, UriKind.Absolute, out uri) || uri.Scheme != "https" || !YouTubeHost(uri.IdnHost) || !String.IsNullOrEmpty(uri.UserInfo)) throw Failure("InvalidResponse", "YouTube returned invalid audio headers."); }
                result[name] = value;
            }
            return result;
        }
        private static bool ValidId(string value) { return value != null && Regex.IsMatch(value, "^[A-Za-z0-9_-]{11}$"); }
        private static bool YouTubeHost(string host) { return new[] { "youtube.com", "www.youtube.com", "music.youtube.com", "m.youtube.com" }.Contains(host, StringComparer.OrdinalIgnoreCase); }
        private static string Canonical(string id) { return "https://www.youtube.com/watch?v=" + id; }
        internal static string MusicCanonical(string id) { return "https://music.youtube.com/watch?v=" + id; }
        public static bool TryVideoId(string value, out string id)
        {
            id = null; Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri) || (uri.Scheme != "http" && uri.Scheme != "https") || !String.IsNullOrEmpty(uri.UserInfo)) return false;
            if (String.Equals(uri.IdnHost, "youtu.be", StringComparison.OrdinalIgnoreCase)) id = uri.AbsolutePath.Trim('/');
            else if (YouTubeHost(uri.IdnHost))
            {
                string[] parts = uri.AbsolutePath.Trim('/').Split('/');
                if (parts.Length == 2 && (parts[0] == "shorts" || parts[0] == "embed")) id = parts[1];
                else if (uri.AbsolutePath == "/watch") foreach (string field in uri.Query.TrimStart('?').Split('&')) { string[] pair = field.Split(new[] { '=' }, 2); if (pair[0] == "v" && pair.Length == 2) { id = Uri.UnescapeDataString(pair[1]); break; } }
            }
            if (!ValidId(id)) { id = null; return false; } return true;
        }
        private static string ItemId(MusicItem item)
        {
            string id;
            if (item == null || !TryVideoId(item.SourcePage, out id) || !String.Equals(item.ProviderId, "youtube", StringComparison.OrdinalIgnoreCase) || !ValidId(item.SourceId) || id != item.SourceId) throw new ArgumentException("A YouTube result with a matching video ID is required.", "item");
            return id;
        }
        private static string CleanText(string value, int maximum) { value = new string((value ?? "").Where(ch => !Char.IsControl(ch)).ToArray()).Trim(); return value.Length > maximum ? value.Substring(0, maximum) : value; }
        private static Dictionary<string, object> Json(string value) { try { JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024, RecursionLimit = 48 }; Dictionary<string, object> item = json.DeserializeObject(value) as Dictionary<string, object>; if (item == null) throw new InvalidDataException(); return item; } catch { throw Failure("InvalidResponse", "YouTube returned invalid metadata."); } }
        private static object Value(Dictionary<string, object> item, string key) { object value; return item != null && item.TryGetValue(key, out value) ? value : null; }
        private static string Text(Dictionary<string, object> item, string key) { object value = Value(item, key); return value == null ? null : Convert.ToString(value, CultureInfo.InvariantCulture); }
        private static long Integer(Dictionary<string, object> item, string key) { long value; return Int64.TryParse(Text(item, key), NumberStyles.Integer, CultureInfo.InvariantCulture, out value) ? value : 0; }
        private static double Number(Dictionary<string, object> item, string key) { double value; return Double.TryParse(Text(item, key), NumberStyles.Float, CultureInfo.InvariantCulture, out value) && !Double.IsInfinity(value) && !Double.IsNaN(value) && value > 0 ? value : 0; }
        private static IEnumerable<object> Objects(object value) { IEnumerable list = value as IEnumerable; if (list == null || value is string) throw new InvalidDataException(); foreach (object item in list) yield return item; }
        private static long QueryInteger(Uri uri, string key) { foreach (string field in uri.Query.TrimStart('?').Split('&')) { string[] pair = field.Split(new[] { '=' }, 2); long number; if (pair[0] == key && pair.Length == 2 && Int64.TryParse(pair[1], NumberStyles.None, CultureInfo.InvariantCulture, out number)) return number; } return 0; }
        private static string Hash(byte[] bytes) { using (SHA256 hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-", ""); }
        private static void ObserveFault(Task task) { task.ContinueWith(failed => { Exception ignored = failed.Exception; }, TaskContinuationOptions.OnlyOnFaulted); }
        private static string Hash(Stream stream) { using (SHA256 hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", ""); }
        private static void RejectReparse(string path) { if ((File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0) throw Failure("ComponentIntegrity", "The YouTube component path must be a regular local file or folder."); }
        private static YouTubeSourceException Failure(string code, string message) { return new YouTubeSourceException(code, message); }
        private void ThrowIfDisposed() { if (disposed) throw new ObjectDisposedException("YouTubeClient"); }
        public void Dispose()
        {
            lock (gate) { if (disposed) return; disposed = true; resolved.Clear(); }
            lifetime.Cancel();
            lock (gate) { foreach (FileStream stream in lockedTools.Values) stream.Dispose(); lockedTools.Clear(); }
        }

        private sealed class OwnedProcess : IDisposable
        {
            private readonly object sync = new object(); private IntPtr job, process; private bool disposed;
            internal Stream Output { get; private set; } internal Stream Error { get; private set; }
            internal int ExitCode { get { uint code; if (!GetExitCodeProcess(process, out code)) throw new Win32Exception(); return unchecked((int)code); } }
            internal OwnedProcess(string exe, IEnumerable<string> args, string workingDirectory)
            {
                IntPtr outputRead = IntPtr.Zero, outputWrite = IntPtr.Zero, errorRead = IntPtr.Zero, errorWrite = IntPtr.Zero, nul = IntPtr.Zero, attributes = IntPtr.Zero, handles = IntPtr.Zero; PROCESS_INFORMATION info = new PROCESS_INFORMATION(); bool assigned = false;
                try
                {
                    SECURITY_ATTRIBUTES security = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf(typeof(SECURITY_ATTRIBUTES)), bInheritHandle = true };
                    if (!CreatePipe(out outputRead, out outputWrite, ref security, 0) || !CreatePipe(out errorRead, out errorWrite, ref security, 0) || !SetHandleInformation(outputRead, 1, 0) || !SetHandleInformation(errorRead, 1, 0)) throw new Win32Exception();
                    nul = CreateFile("NUL", 0x80000000, 3, ref security, 3, 0, IntPtr.Zero); if (nul == new IntPtr(-1)) throw new Win32Exception();
                    job = CreateJobObject(IntPtr.Zero, null); if (job == IntPtr.Zero) throw new Win32Exception();
                    JOBOBJECT_EXTENDED_LIMIT_INFORMATION limits = new JOBOBJECT_EXTENDED_LIMIT_INFORMATION(); limits.BasicLimitInformation.LimitFlags = 0x2000;
                    if (!SetInformationJobObject(job, 9, ref limits, (uint)Marshal.SizeOf(typeof(JOBOBJECT_EXTENDED_LIMIT_INFORMATION)))) throw new Win32Exception();
                    IntPtr size = IntPtr.Zero; InitializeProcThreadAttributeList(IntPtr.Zero, 1, 0, ref size); attributes = Marshal.AllocHGlobal(size); if (!InitializeProcThreadAttributeList(attributes, 1, 0, ref size)) throw new Win32Exception();
                    handles = Marshal.AllocHGlobal(IntPtr.Size * 3); Marshal.WriteIntPtr(handles, 0, nul); Marshal.WriteIntPtr(handles, IntPtr.Size, outputWrite); Marshal.WriteIntPtr(handles, IntPtr.Size * 2, errorWrite);
                    if (!UpdateProcThreadAttribute(attributes, 0, new IntPtr(0x20002), handles, new IntPtr(IntPtr.Size * 3), IntPtr.Zero, IntPtr.Zero)) throw new Win32Exception();
                    STARTUPINFOEX start = new STARTUPINFOEX(); start.StartupInfo.cb = Marshal.SizeOf(typeof(STARTUPINFOEX)); start.StartupInfo.dwFlags = 0x101; start.StartupInfo.hStdInput = nul; start.StartupInfo.hStdOutput = outputWrite; start.StartupInfo.hStdError = errorWrite; start.lpAttributeList = attributes;
                    string command = Quote(exe) + " " + String.Join(" ", args.Select(Quote));
                    if (!CreateProcess(exe, new StringBuilder(command), IntPtr.Zero, IntPtr.Zero, true, 0x08000000 | 0x00000004 | 0x00080000, IntPtr.Zero, workingDirectory, ref start, out info)) throw new Win32Exception();
                    process = info.hProcess;
                    if (!AssignProcessToJobObject(job, process)) throw new Win32Exception(); assigned = true;
                    Output = new FileStream(new SafeFileHandle(outputRead, true), FileAccess.Read, 8192, false); outputRead = IntPtr.Zero;
                    Error = new FileStream(new SafeFileHandle(errorRead, true), FileAccess.Read, 8192, false); errorRead = IntPtr.Zero;
                    if (ResumeThread(info.hThread) == UInt32.MaxValue) throw new Win32Exception();
                }
                catch
                {
                    if (process != IntPtr.Zero && !assigned) TerminateProcess(process, 1); Dispose(); throw Failure("WorkerStart", "The YouTube component could not be started. Check the complete application folder and Windows access settings.");
                }
                finally
                {
                    if (info.hThread != IntPtr.Zero) CloseHandle(info.hThread);
                    foreach (IntPtr handle in new[] { outputRead, outputWrite, errorRead, errorWrite, nul }) if (handle != IntPtr.Zero && handle != new IntPtr(-1)) CloseHandle(handle);
                    if (attributes != IntPtr.Zero) { DeleteProcThreadAttributeList(attributes); Marshal.FreeHGlobal(attributes); }
                    if (handles != IntPtr.Zero) Marshal.FreeHGlobal(handles);
                }
            }
            internal bool Wait(int milliseconds) { uint result = WaitForSingleObject(process, (uint)milliseconds); if (result == 0) return true; if (result == 258) return false; throw Failure("WorkerWait", "The YouTube component could not finish its request."); }
            internal void Kill() { lock (sync) { if (job != IntPtr.Zero) TerminateJobObject(job, 1); } }
            public void Dispose() { lock (sync) { if (disposed) return; disposed = true; if (job != IntPtr.Zero) { TerminateJobObject(job, 1); CloseHandle(job); job = IntPtr.Zero; } if (Output != null) Output.Dispose(); if (Error != null) Error.Dispose(); if (process != IntPtr.Zero) { CloseHandle(process); process = IntPtr.Zero; } } }
            private static string Quote(string value)
            {
                StringBuilder text = new StringBuilder("\""); int slashes = 0;
                foreach (char ch in value) { if (ch == '\\') { slashes++; continue; } if (ch == '"') { text.Append('\\', slashes * 2 + 1); text.Append('"'); } else { text.Append('\\', slashes); text.Append(ch); } slashes = 0; }
                text.Append('\\', slashes * 2); text.Append('"'); return text.ToString();
            }
            [StructLayout(LayoutKind.Sequential)] private struct SECURITY_ATTRIBUTES { internal int nLength; internal IntPtr lpSecurityDescriptor; [MarshalAs(UnmanagedType.Bool)] internal bool bInheritHandle; }
            [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)] private struct STARTUPINFO { internal int cb; internal string lpReserved, lpDesktop, lpTitle; internal uint dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags; internal ushort wShowWindow, cbReserved2; internal IntPtr lpReserved2, hStdInput, hStdOutput, hStdError; }
            [StructLayout(LayoutKind.Sequential)] private struct STARTUPINFOEX { internal STARTUPINFO StartupInfo; internal IntPtr lpAttributeList; }
            [StructLayout(LayoutKind.Sequential)] private struct PROCESS_INFORMATION { internal IntPtr hProcess, hThread; internal uint dwProcessId, dwThreadId; }
            [StructLayout(LayoutKind.Sequential)] private struct JOBOBJECT_BASIC_LIMIT_INFORMATION { internal long PerProcessUserTimeLimit, PerJobUserTimeLimit; internal uint LimitFlags; internal UIntPtr MinimumWorkingSetSize, MaximumWorkingSetSize; internal uint ActiveProcessLimit; internal UIntPtr Affinity; internal uint PriorityClass, SchedulingClass; }
            [StructLayout(LayoutKind.Sequential)] private struct IO_COUNTERS { internal ulong ReadOperationCount, WriteOperationCount, OtherOperationCount, ReadTransferCount, WriteTransferCount, OtherTransferCount; }
            [StructLayout(LayoutKind.Sequential)] private struct JOBOBJECT_EXTENDED_LIMIT_INFORMATION { internal JOBOBJECT_BASIC_LIMIT_INFORMATION BasicLimitInformation; internal IO_COUNTERS IoInfo; internal UIntPtr ProcessMemoryLimit, JobMemoryLimit, PeakProcessMemoryUsed, PeakJobMemoryUsed; }
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CreatePipe(out IntPtr read, out IntPtr write, ref SECURITY_ATTRIBUTES attributes, uint size);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetHandleInformation(IntPtr handle, uint mask, uint flags);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateFile(string name, uint access, uint share, ref SECURITY_ATTRIBUTES security, uint creation, uint flags, IntPtr template);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr CreateJobObject(IntPtr security, string name);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetInformationJobObject(IntPtr job, int kind, ref JOBOBJECT_EXTENDED_LIMIT_INFORMATION information, uint size);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool AssignProcessToJobObject(IntPtr job, IntPtr process);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TerminateJobObject(IntPtr job, uint code);
            [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CreateProcess(string application, StringBuilder command, IntPtr processSecurity, IntPtr threadSecurity, bool inherit, uint flags, IntPtr environment, string directory, ref STARTUPINFOEX start, out PROCESS_INFORMATION information);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, uint flags, ref IntPtr size);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size, IntPtr previous, IntPtr returned);
            [DllImport("kernel32.dll")] private static extern void DeleteProcThreadAttributeList(IntPtr list);
            [DllImport("kernel32.dll", SetLastError = true)] private static extern uint ResumeThread(IntPtr thread);
            [DllImport("kernel32.dll", SetLastError = true)] private static extern uint WaitForSingleObject(IntPtr handle, uint milliseconds);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool GetExitCodeProcess(IntPtr process, out uint code);
            [DllImport("kernel32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool TerminateProcess(IntPtr process, uint code);
            [DllImport("kernel32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool CloseHandle(IntPtr handle);
        }
    }
}
