// YRT-GPT. Same-binary foreground playback and complete-cache check of one public track.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class LivePlaybackAcceptance
{
    private static string TrackTitle = "光辉岁月", TrackArtist = "Beyond", TrackId = "478";
    private static string TrackUrl { get { return "https://www.gequhai.com/play/" + TrackId; } }
    private static string ExpectedRoute = "Player";
    private const string AuditionVariant = "audition-download-v1";
    private const string AuditionLoading = "Online audio is unavailable. Downloading the audition…";
    private const string BothRoutesFailure = "Neither online nor audition audio could be played:";
    private const long HistoricalLength = 4845204;
    private const string HistoricalSha256 = "ED962E38D5D196C87DBF8620637A38E069CC47F653D2BE721CF731C0B45DBDCB";
    private const double HistoricalDurationSeconds = 302.733333;
    private static readonly BindingFlags Instance = BindingFlags.Instance | BindingFlags.NonPublic;

    private sealed class Observation
    {
        public bool coldStart { get; set; }
        public bool playHandlerEntered { get; set; }
        public bool browserRouteAttempted { get; set; }
        public long? circleRouteMs { get; set; }
        public string resolvedAudioHost { get; set; }
        public bool legacyDownloadRouteSeen { get; set; }
        public bool auditionLoadingSeen { get; set; }
        public long? firstAuditionLoadingMs { get; set; }
        public long? terminalFailureMs { get; set; }
        public bool auditionMarkerSeen { get; set; }
        public bool redWhileAuditionLoading { get; set; }
        public bool redTerminalStatus { get; set; }
        public bool mainCacheWritten { get; set; }
        public bool auditionCacheWritten { get; set; }
        public bool downloadsEmpty { get; set; }
        public long? firstPlayingMs { get; set; }
        public long? firstProgressMs { get; set; }
        public long? cacheCommittedMs { get; set; }
        public string playbackEngine { get; set; }
        public string reportedPlaybackTitle { get; set; }
        public int? playerVolumeAtFirstPlaying { get; set; }
        public double? firstPlayingPositionSeconds { get; set; }
        public double? advancedPlayingPositionSeconds { get; set; }
        public long? playingGeneration { get; set; }
        public long? firstPlayingSequence { get; set; }
        public long? advancedPlayingSequence { get; set; }
        public double? playerReportedDurationSeconds { get; set; }
        public long? responseDeclaredBytes { get; set; }
        public bool transportComplete { get; set; }
        public long? committedBytes { get; set; }
        public string mimeType { get; set; }
        public string committedSha256 { get; set; }
        public bool matchesCacheDigest { get; set; }
        public double? decodedDurationSeconds { get; set; }
        public long? decodedPacketCount { get; set; }
        public long? decodedFrameCount { get; set; }
        public bool sourceDurationCompared { get; set; }
        public bool historicalLengthMatches { get { return TrackId == "478" && committedBytes == HistoricalLength; } }
        public bool historicalDigestMatches { get { return TrackId == "478" && committedSha256 == HistoricalSha256; } }
        public string error { get; set; }
        public string uiStatusKey { get; set; }
        public string failureDetail { get; set; }
        public int? httpStatus { get; set; }
        public string failurePhase { get; set; }
        public List<object> transitions { get; set; }

        public Observation() { transitions = new List<object>(); }
    }

    private static T Field<T>(object instance, string name)
    {
        return (T)instance.GetType().GetField(name, Instance).GetValue(instance);
    }

    private static object Call(MainForm form, string name, params object[] arguments)
    {
        return typeof(MainForm).GetMethod(name, Instance).Invoke(form, arguments);
    }

    private static string Hash(string path)
    {
        using (var stream = File.OpenRead(path))
            return Hash(stream);
    }

    private static string Hash(Stream stream)
    {
        using (var digest = SHA256.Create())
            return BitConverter.ToString(digest.ComputeHash(stream)).Replace("-", "");
    }

    private static string ResolutionHost(object memory, string key)
    {
        object[] arguments = { key, null };
        bool found = (bool)memory.GetType().GetMethod("TryPreview", Instance).Invoke(memory, arguments);
        Uri address;
        return found && Uri.TryCreate(arguments[1] as string, UriKind.Absolute, out address) &&
            (address.Scheme == Uri.UriSchemeHttps || address.Scheme == Uri.UriSchemeHttp) ? address.Host : null;
    }

    private static void CaptureFailure(Observation result, string phase, string message, Exception error = null)
    {
        result.failurePhase = phase;
        // Audio requests can use signed URLs. The report only needs the error text and resolved hostname.
        string detail = Regex.Replace(message ?? "", @"https?://\S+", "[URL]", RegexOptions.IgnoreCase);
        result.failureDetail = detail.Length > 300 ? detail.Substring(0, 300) : detail;
        var typed = error as AudioSourceHttpException;
        Match http = Regex.Match(message ?? "", @"\bHTTP ([1-5][0-9]{2})\b", RegexOptions.CultureInvariant);
        if (typed != null) result.httpStatus = typed.StatusCode;
        else if (http.Success) result.httpStatus = Int32.Parse(http.Groups[1].Value);
        if (Contains(message, BothRoutesFailure)) result.error = "BothAudioRoutesFailed";
        else if (result.httpStatus.HasValue) result.error = "AudioHttpStatus";
        else if (error is GequhaiSiteAttentionException) result.error = "Gequhai" + ((GequhaiSiteAttentionException)error).Kind;
        else if (Contains(message, "Windows selected a direct connection") ||
            Contains(message, "Windows 当前选择直连")) result.error = "AudioSourceProxyRequiredException";
        else if (Contains(message, "no available public player audio")) result.error = "PlayerAudioUnavailable";
        else if (Contains(message, "does not currently offer a public preview")) result.error = "LegacyDownloadAudioUnavailable";
        else if (Contains(message, "returned a page instead of supported audio")) result.error = "UnrecognizedAudio";
        else if (Contains(message, "audio source could not be opened")) result.error = "AudioTransportFailure";
        else if (Contains(message, "Audio was interrupted")) result.error = "AudioInterrupted";
        else if (Contains(message, "Forbidden") || Contains(message, "Access denied")) result.error = "GequhaiAccessDenied";
        else if (Contains(message, "请求过于频繁") || Contains(message, "访问过于频繁")) result.error = "GequhaiRateLimited";
        else if (Contains(message, "人机验证") || Contains(message, "安全验证")) result.error = "GequhaiHumanVerification";
        else result.error = error == null ? "PlaybackFailed" : error.GetType().Name;
    }

    private static bool Contains(string value, string sample)
    {
        return value != null && value.IndexOf(sample, StringComparison.OrdinalIgnoreCase) >= 0;
    }

    private static async Task VerifyCommittedAsync(AudioCacheStore cache, AudioCacheIdentity identity, Observation result)
    {
        AudioCacheReadLease lease;
        if (!cache.TryAcquire(identity, out lease)) throw new InvalidDataException("Committed cache failed its application integrity check.");
        using (lease)
        {
            AudioCacheEntryInfo entry = lease.Entry;
            result.committedBytes = entry.Length;
            result.mimeType = entry.MimeType;
            using (Stream bytes = lease.OpenRead())
                result.committedSha256 = await Task.Run(() => Hash(bytes));
            result.matchesCacheDigest = String.Equals(entry.ContentSha256, result.committedSha256, StringComparison.OrdinalIgnoreCase);

            string fileId = Field<string>(entry, "FileId");
            string objectPath = (string)typeof(AudioCacheStore).GetMethod("ObjectPath", Instance, null,
                new[] { typeof(string) }, null).Invoke(cache, new object[] { fileId });
            string componentsPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Components", "YouTube");
            using (var components = new YouTubeClient(componentsPath))
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
            {
                string ffprobe = components.ValidateExecutable("ffprobe.exe");
                double expectedDuration = TrackId == "478" && ExpectedRoute == "Player"
                    ? HistoricalDurationSeconds : result.playerReportedDurationSeconds.GetValueOrDefault();
                AudioIntegrityResult integrity = await AudioIntegrityVerifier.VerifyAsync(objectPath, ffprobe, expectedDuration, timeout.Token);
                result.decodedDurationSeconds = integrity.MeasuredDurationSeconds;
                result.decodedPacketCount = integrity.PacketCount;
                result.decodedFrameCount = integrity.DecodedFrameCount;
                result.sourceDurationCompared = integrity.SourceDurationCompared;
            }
        }
    }

    private static async Task ObserveAsync(MainForm form, Observation result, bool playbackOnly)
    {
        result.failurePhase = "PrepareColdMainWindow";
        Task initialization = Field<Task>(form, "audioCacheInitialization");
        if (await Task.WhenAny(initialization, Task.Delay(5000)) != initialization)
        {
            result.error = "CacheInitializationTimeout";
            return;
        }
        await initialization;
        AudioCacheStore cache = Field<AudioCacheStore>(Field<object>(form, "audioCacheRuntime"), "Store");
        OnlinePlayer player = Field<OnlinePlayer>(form, "player");
        object memory = Field<object>(Field<MusicService>(form, "service"), "memoryCache");
        var track = new MusicItem { Title = TrackTitle, Artist = TrackArtist, ProviderId = "gequhai",
            SourceId = TrackId, SourcePage = TrackUrl, State = "Not downloaded" };
        AudioCacheIdentity identity = AudioSources.Identity(track);
        var auditionIdentity = new AudioCacheIdentity(identity.ProviderId, identity.TrackId, AuditionVariant);
        AudioCacheIdentity expectedCacheIdentity = ExpectedRoute == "Player" ? identity : auditionIdentity;
        result.coldStart = !cache.Contains(identity) && !cache.Contains(auditionIdentity) &&
            ResolutionHost(memory, "player:" + TrackUrl) == null && ResolutionHost(memory, TrackUrl) == null;
        if (!result.coldStart) { result.error = "ExpectedColdMainWindow"; return; }

        result.failurePhase = "OpenSearchWorkspace";
        var readiness = Stopwatch.StartNew();
        while (Field<bool>(form, "libraryOperation") && readiness.ElapsedMilliseconds < 5000)
            await Task.Delay(50);
        if (Field<bool>(form, "libraryOperation")) { result.error = "LibraryStartupTimeout"; return; }
        var search = (Button)form.Controls.Find("SidebarSearch", true)[0];
        search.PerformClick();
        Call(form, "AppendSearchRows", (object)new[] { track });
        DataGridView results = Field<DataGridView>(form, "results");
        if (!results.Visible || results.RowCount != 1 || results.Columns["Title"] == null)
            throw new InvalidOperationException("The single acceptance row was not visible in Search.");
        results.CurrentCell = results.Rows[0].Cells["Title"];
        long initialGeneration = player.Current.Generation;
        var timer = Stopwatch.StartNew();
        result.failurePhase = "OpenFromSearchRow";
        typeof(DataGridView).GetMethod("OnKeyDown", Instance).Invoke(results, new object[] { new KeyEventArgs(Keys.Enter) });

        MusicItem opened = Field<MusicItem>(form, "currentTrack");
        result.playHandlerEntered = opened != null && opened.SourcePage == TrackUrl && opened.SourceId == TrackId;
        if (!result.playHandlerEntered)
        {
            result.error = "PlaybackEntryNotReached";
            return;
        }

        ProgressiveAudioSession session = null;
        string prior = null;
        result.failurePhase = "WaitForPlaybackProgress";
        int openTimeoutSeconds = ExpectedRoute == "Player" ? 55 : 110;
        while (timer.Elapsed.TotalSeconds < openTimeoutSeconds + 20)
        {
            PlaybackSnapshot snapshot = player.Current;
            bool loading = Field<bool>(form, "openingPreview");
            result.browserRouteAttempted = Field<bool>(form, "browserUsed");
            if (!result.circleRouteMs.HasValue)
            {
                result.resolvedAudioHost = ResolutionHost(memory, "player:" + TrackUrl);
                if (result.resolvedAudioHost != null) result.circleRouteMs = timer.ElapsedMilliseconds;
            }
            Label statusLabel = Field<Label>(form, "status");
            string statusKey = Field<string>(form, "statusKey");
            bool statusIsRed = String.Equals(statusLabel.Tag as string, "statusError", StringComparison.Ordinal);
            if (ExpectedRoute != "Player" && loading) result.redWhileAuditionLoading |= statusIsRed;
            if (statusKey == AuditionLoading)
            {
                result.auditionLoadingSeen = true;
                if (!result.firstAuditionLoadingMs.HasValue) result.firstAuditionLoadingMs = timer.ElapsedMilliseconds;
            }
            if (Contains(Field<Label>(form, "playerArtist").Text, "Audition")) result.auditionMarkerSeen = true;
            if (ResolutionHost(memory, TrackUrl) != null)
            {
                result.legacyDownloadRouteSeen = true;
                if (ExpectedRoute == "Player")
                {
                    result.error = "UnexpectedLegacyDownloadRoute";
                    return;
                }
            }
            result.mainCacheWritten = cache.Contains(identity);
            result.auditionCacheWritten = cache.Contains(auditionIdentity);

            if (session == null)
            {
                object owner = Field<object>(form, "progressivePlaybackOwner");
                if (owner != null)
                {
                    session = Field<ProgressiveAudioSession>(owner, "Session");
                    if (session != null)
                        result.responseDeclaredBytes = (long?)typeof(ProgressiveAudioSession).GetProperty("ExpectedLength", Instance).GetValue(session, null);
                }
            }
            if (session != null)
            {
                result.transportComplete = session.Completion.Status == TaskStatus.RanToCompletion;
                if (session.Completion.IsFaulted)
                {
                    Exception failure = session.Completion.Exception.GetBaseException();
                    CaptureFailure(result, "ReadAudioToEnd", failure.Message, failure);
                    return;
                }
            }
            if (snapshot != null)
            {
                string state = loading ? "Opening / " + snapshot.State : snapshot.State;
                if (state != prior)
                {
                    result.transitions.Add(new { state, ms = timer.ElapsedMilliseconds });
                    prior = state;
                }
                if (snapshot.DurationSeconds.GetValueOrDefault() > 0)
                    result.playerReportedDurationSeconds = snapshot.DurationSeconds;
                if (snapshot.State == "Playing" && snapshot.Generation > initialGeneration &&
                    !String.IsNullOrWhiteSpace(snapshot.Url) && !result.firstProgressMs.HasValue &&
                    Field<MusicItem>(form, "currentTrack") == opened)
                {
                    if (result.playingGeneration != snapshot.Generation)
                    {
                        result.firstPlayingMs = timer.ElapsedMilliseconds;
                        result.playingGeneration = snapshot.Generation;
                        result.firstPlayingSequence = snapshot.Sequence;
                        result.firstPlayingPositionSeconds = snapshot.PositionSeconds;
                        result.playerVolumeAtFirstPlaying = snapshot.Volume;
                        result.reportedPlaybackTitle = snapshot.Title;
                        object engine = Field<object>(player, "engine");
                        result.playbackEngine = engine == null ? null : engine.GetType().Name;
                    }
                    else if (snapshot.Sequence > result.firstPlayingSequence &&
                        snapshot.PositionSeconds - result.firstPlayingPositionSeconds >= 0.35)
                    {
                        result.firstProgressMs = timer.ElapsedMilliseconds;
                        result.advancedPlayingSequence = snapshot.Sequence;
                        result.advancedPlayingPositionSeconds = snapshot.PositionSeconds;
                    }
                }
                if (!loading && (snapshot.State == "Failed" ||
                    (timer.ElapsedMilliseconds > 500 && (snapshot.State == "Idle" || snapshot.State == "Stopped"))))
                {
                    result.uiStatusKey = statusKey;
                    result.redTerminalStatus = statusIsRed;
                    result.terminalFailureMs = timer.ElapsedMilliseconds;
                    string detail = Contains(statusLabel.Text, BothRoutesFailure) || String.IsNullOrWhiteSpace(snapshot.Error)
                        ? statusLabel.Text : snapshot.Error;
                    CaptureFailure(result, "Playback", detail);
                    return;
                }
            }

            if (!result.cacheCommittedMs.HasValue && cache.Contains(expectedCacheIdentity))
                result.cacheCommittedMs = timer.ElapsedMilliseconds;
            if (ExpectedRoute == "Audition" && result.auditionCacheWritten && result.auditionMarkerSeen)
                result.transportComplete = true;
            if (playbackOnly && result.firstProgressMs.HasValue)
            {
                result.failurePhase = null;
                return;
            }
            if (result.firstProgressMs.HasValue && result.cacheCommittedMs.HasValue && result.transportComplete)
                break;
            if (!result.firstProgressMs.HasValue && timer.Elapsed.TotalSeconds >= openTimeoutSeconds)
            {
                result.error = "NoPlaybackProgressWithin" + openTimeoutSeconds + "Seconds";
                return;
            }
            await Task.Delay(80);
        }

        if (!result.firstProgressMs.HasValue)
        {
            result.error = "NoPlaybackProgressWithin" + openTimeoutSeconds + "Seconds";
            return;
        }
        if (!result.cacheCommittedMs.HasValue || !result.transportComplete)
        {
            result.failurePhase = "WaitForCacheCommit";
            result.error = "CompleteCacheNotObservedBeforeDeadline";
            return;
        }
        result.failurePhase = "VerifyCommittedAudio";
        await VerifyCommittedAsync(cache, expectedCacheIdentity, result);
        result.failurePhase = null;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length < 1) return 2;
        if (args.Length >= 2) TrackId = args[1];
        if (!Regex.IsMatch(TrackId, @"\A[1-9][0-9]{0,17}\z")) return 2;
        switch (TrackId)
        {
            case "478": break;
            case "480": TrackTitle = "喜欢你"; break;
            case "221045": TrackTitle = "My Love Mine All Mine"; TrackArtist = "Mitski"; break;
            default: TrackTitle = TrackArtist = null; break;
        }
        bool playbackOnly = false;
        for (int index = 2; index < args.Length; index++)
        {
            if (args[index] == "--playback-only") playbackOnly = true;
            else if (args[index].StartsWith("--track-title=", StringComparison.Ordinal)) TrackTitle = args[index].Substring(14);
            else if (args[index].StartsWith("--track-artist=", StringComparison.Ordinal)) TrackArtist = args[index].Substring(15);
            else if (args[index].StartsWith("--expected-route=", StringComparison.Ordinal)) ExpectedRoute = args[index].Substring(17);
            else return 2;
        }
        if (String.IsNullOrWhiteSpace(TrackTitle) || String.IsNullOrWhiteSpace(TrackArtist) ||
            (ExpectedRoute != "Player" && ExpectedRoute != "Audition" && ExpectedRoute != "Unavailable")) return 2;
        string output = Path.GetFullPath(args[0]);
        string data = Path.Combine(output, "Data");
        string executable = typeof(MainForm).Assembly.Location;
        string before = Hash(executable);
        var json = new JavaScriptSerializer();
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.json"), json.Serialize(new {
            Language = "en", CacheDirectory = Path.Combine(output, "Cache"),
            CachePrefetchMode = "Standard loading", Volume = 0
        }));
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var observation = new Observation();
        using (var form = new MainForm(data, Path.Combine(output, "Downloads")))
        {
            // This smoke supplies its own search row and does not need the separate Home charts request.
            typeof(MainForm).GetField("homeLiveLoaded", Instance).SetValue(form, true);
            form.Shown += async delegate
            {
                try { await ObserveAsync(form, observation, playbackOnly); }
                catch (Exception error)
                {
                    Exception failure = error.GetBaseException();
                    CaptureFailure(observation, observation.failurePhase, failure.Message, failure);
                }
                finally
                {
                    try { Call(form, "StopPreview"); }
                    catch (Exception error)
                    {
                        if (observation.error == null)
                        {
                            Exception failure = error.GetBaseException();
                            CaptureFailure(observation, "StopPlayback", failure.Message, failure);
                        }
                    }
                    finally { Call(form, "RequestExit"); }
                }
            };
            Application.Run(form);
        }

        string after = Hash(executable);
        string downloads = Path.Combine(output, "Downloads");
        observation.downloadsEmpty = !Directory.Exists(downloads) || Directory.GetFileSystemEntries(downloads).Length == 0;
        bool auditionPlayed = !observation.circleRouteMs.HasValue && !observation.legacyDownloadRouteSeen &&
            observation.auditionLoadingSeen && observation.auditionMarkerSeen &&
            !observation.mainCacheWritten && observation.downloadsEmpty;
        bool auditionFailed = observation.auditionLoadingSeen && !observation.redWhileAuditionLoading &&
            observation.redTerminalStatus && observation.error == "BothAudioRoutesFailed" &&
            !observation.firstProgressMs.HasValue && !observation.mainCacheWritten && observation.downloadsEmpty;
        bool correctRoute = ExpectedRoute == "Player"
            ? observation.circleRouteMs.HasValue && !observation.legacyDownloadRouteSeen
            : ExpectedRoute == "Audition" ? auditionPlayed : auditionFailed;
        bool lengthMatchesResponse = observation.committedBytes.GetValueOrDefault() > 0 &&
            (!observation.responseDeclaredBytes.HasValue || observation.responseDeclaredBytes == observation.committedBytes);
        bool fullAudioDecoded = observation.sourceDurationCompared && observation.decodedFrameCount.GetValueOrDefault() > 0;
        bool playbackVerified = observation.coldStart && observation.playHandlerEntered && correctRoute &&
            observation.playbackEngine != null && observation.firstProgressMs.HasValue && before == after;
        bool cacheVerified = observation.cacheCommittedMs.HasValue && observation.transportComplete &&
            lengthMatchesResponse && observation.matchesCacheDigest && fullAudioDecoded;
        bool passed = ExpectedRoute == "Unavailable"
            ? observation.coldStart && observation.playHandlerEntered && correctRoute && before == after
            : observation.error == null && playbackVerified && !observation.redWhileAuditionLoading && (playbackOnly || cacheVerified);
        var checks = new List<object> {
            new { name = "Review began with no local audio or resolved URL for the track", passed = observation.coldStart },
            new { name = "The search row triggered the application playback handler", passed = observation.playHandlerEntered },
            new { name = "Matched the selected route: " + ExpectedRoute, passed = correctRoute },
            new { name = ExpectedRoute == "Unavailable"
                ? "The terminal error followed a non-red audition attempt without starting playback"
                : "Two Playing snapshots of one player generation advanced by at least 0.35 seconds",
                passed = ExpectedRoute == "Unavailable" ? auditionFailed : observation.firstProgressMs.HasValue },
            new { name = "Review executable did not change", passed = before == after }
        };
        if (!playbackOnly && ExpectedRoute != "Unavailable")
        {
            checks.Add(new { name = "The same progressive transfer reached EOF and committed the expected bytes", passed = observation.transportComplete && observation.cacheCommittedMs.HasValue && lengthMatchesResponse });
            checks.Add(new { name = "Independent cache digest agrees with the catalog", passed = observation.matchesCacheDigest });
            checks.Add(new { name = "Local full decode agrees with the comparison duration", passed = fullAudioDecoded });
        }
        var report = new
        {
            schemaVersion = 3, passed, expectedRoute = ExpectedRoute, playbackVerified,
            completeCacheRequested = !playbackOnly && ExpectedRoute != "Unavailable",
            completeCacheVerified = cacheVerified, targetArchitecture = "x64", applicationSha256 = before,
            applicationSha256After = after, applicationVersion = typeof(MainForm).Assembly.GetName().Version.ToString(),
            executionScope = "ActualWindowsHost", checkedAtUtc = DateTimeOffset.UtcNow.ToString("o"),
            actualNetwork = observation.circleRouteMs.HasValue || observation.legacyDownloadRouteSeen ||
                observation.httpStatus.HasValue || observation.auditionLoadingSeen || observation.error == "PlayerAudioUnavailable" ||
                (observation.error ?? "").StartsWith("Gequhai", StringComparison.Ordinal),
            source = TrackUrl, track = TrackTitle, artist = TrackArtist, songId = TrackId, volume = 0,
            historicalAudio = TrackId == "478" ? new { bytes = HistoricalLength, sha256 = HistoricalSha256, durationSeconds = HistoricalDurationSeconds } : null,
            durationComparison = TrackId == "478" && ExpectedRoute == "Player" ? "Known recording duration" : "Independent decoded duration compared to player-reported duration",
            observation, checks,
            scope = "One Enter activation on a seeded Search row in the real MainForm, using the real gequhai playback resolver and audio transport with isolated data and muted audio. Full-duration verification, when requested, only reads the cache committed by playback."
        };
        File.WriteAllText(Path.Combine(output, "LivePlaybackAcceptance.json"), json.Serialize(report));
        string description = ExpectedRoute == "Unavailable" ? "Live dual-source failure" : playbackOnly ? "Live playback" : "Live playback and cache";
        Console.WriteLine(description + ": " + (passed ? "passed" : "not verified") +
            " (first progress ms: " + observation.firstProgressMs + ", cache commit ms: " + observation.cacheCommittedMs + ")");
        return passed ? 0 : 1;
    }
}
