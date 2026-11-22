// YRT-GPT. Measure the same public YouTube sample through the real Windows window.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class YouTubePlaybackSupplement
{
    private const string BlenderVideoId = "SkVqJ1SGeL0";
    private static string videoId;
    private static string Sample { get { return "https://www.youtube.com/watch?v=" + videoId; } }
    private static readonly BindingFlags PrivateInstance = BindingFlags.Instance | BindingFlags.NonPublic;

    private static T Field<T>(object instance, string name)
    { return (T)instance.GetType().GetField(name, PrivateInstance).GetValue(instance); }

    private static string Digest(string path)
    {
        using (Stream stream = File.OpenRead(path))
        using (SHA256 sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }

    private static async Task<bool> Until(Func<bool> condition, TimeSpan allowance)
    {
        Stopwatch clock = Stopwatch.StartNew();
        while (!condition() && clock.Elapsed < allowance) await Task.Delay(100);
        return condition();
    }

    private static long? Difference(long? candidate, long? baseline)
    { return candidate.HasValue && baseline.HasValue ? candidate.Value - baseline.Value : (long?)null; }

    private static bool ExactRow(BindingList<MusicItem> rows)
    {
        string foundId;
        return rows.Count == 1 && AudioSources.TryYouTubeId(rows[0].SourcePage, out foundId) && foundId == videoId;
    }

    private static bool HasValidatedDescriptor(MainForm form)
    {
        var client = Field<YouTubeClient>(Field<MusicService>(form, "service"), "youtube");
        lock (Field<object>(client, "gate"))
        {
            var descriptors = Field<Dictionary<string, YouTubeAudioDescriptor>>(client, "resolved");
            YouTubeAudioDescriptor descriptor;
            return descriptors.TryGetValue(videoId, out descriptor) &&
                Field<DateTime>(descriptor, "ExpiresUtc") > DateTime.UtcNow;
        }
    }

    private static string ErrorCategory(string message)
    {
        string text = (message ?? "").ToLowerInvariant();
        if (text.Contains("sign in") || text.Contains("not a bot")) return "ProviderVerification";
        if (text.Contains("403") || text.Contains("access denied") || text.Contains("forbidden")) return "AccessDenied";
        if (text.Contains("429") || text.Contains("rate limit")) return "RateLimited";
        if (text.Contains("resolved to an address that requires a proxy")) return "WindowsProxyRequired";
        if (text.Contains("invalid metadata")) return "InvalidMetadata";
        if (text.Contains("timed out") || text.Contains("timeout")) return "Timeout";
        if (text.Contains("unavailable") || text.Contains("cannot be played")) return "SourceUnavailable";
        return "OperationIncomplete";
    }

    [STAThread]
    private static int Main(string[] args)
    {
        if (args.Length < 2 || args.Length > 3) return 2;
        videoId = args[1];
        string validatedId;
        if (!AudioSources.TryYouTubeId(Sample, out validatedId) || validatedId != videoId) return 2;
        bool blenderSample = videoId == BlenderVideoId;
        string output = Path.GetFullPath(args[0]);
        string data = Path.Combine(output, "Data");
        Directory.CreateDirectory(data);
        string executable = typeof(MainForm).Assembly.Location;
        string before = Digest(executable);
        var json = new JavaScriptSerializer();
        Dictionary<string, object> baseline = args.Length == 3
            ? json.Deserialize<Dictionary<string, object>>(File.ReadAllText(args[2])) : null;
        long? baselineLookupMs = baseline == null ? (long?)null : Convert.ToInt64(baseline["resultMs"]);
        long? baselinePlayMs = baseline == null ? (long?)null : Convert.ToInt64(baseline["playingMs"]);
        File.WriteAllText(Path.Combine(data, "settings.json"), json.Serialize(new {
            Language = "en", Volume = 0, CacheDirectory = Path.Combine(output, "Cache"), CachePrefetchMode = "Steady"
        }));

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        var checks = new List<object>();
        long? resultMs = null, playingMs = null, firstMatchingRowMs = null, totalElapsedMs = null, cacheObservedMs = null;
        double? duration = null, decodedDuration = null, expectedDuration = null;
        long? committedBytes = null, decodedFrames = null;
        bool coldBeforeLookup = false, cachedAtPlayClick = false, descriptorReadyAtPlayClick = false, sourceDurationCompared = false;
        string failurePhase = "ApplicationStart", classification = null;
        string sampleTitle = blenderSample ? "Caminandes 3: Llamigos" : null;
        string sampleCreator = blenderSample ? "Blender Studio" : null;
        bool requestStarted = false, passed = false;
        using (var form = new MainForm(data, Path.Combine(output, "Downloads")))
        {
            form.Shown += async delegate
            {
                try
                {
                    failurePhase = "InitializeColdCache";
                    Task initialization = Field<Task>(form, "audioCacheInitialization");
                    if (await Task.WhenAny(initialization, Task.Delay(5000)) != initialization)
                    { classification = "CacheInitializationTimeout"; return; }
                    await initialization;
                    AudioCacheStore cache = Field<AudioCacheStore>(Field<object>(form, "audioCacheRuntime"), "Store");
                    AudioCacheIdentity identity = AudioSources.Identity(new MusicItem { SourcePage = Sample });
                    coldBeforeLookup = !cache.Contains(identity);
                    checks.Add(new { name = "Fresh review cache contains no audio for the sample before link lookup", passed = coldBeforeLookup });
                    if (!coldBeforeLookup) { classification = "HarnessExpectedColdCache"; return; }

                    failurePhase = "LinkSearch";
                    if (!await Until(() => !Field<bool>(form, "libraryOperation") && !Field<bool>(form, "busy"), TimeSpan.FromSeconds(12)))
                    { classification = "HarnessWorkspaceStartupBusy"; return; }
                    typeof(MainForm).GetMethod("ShowLibraryPage", PrivateInstance).Invoke(form, new object[] { "Search" });
                    ComboBox source = Field<ComboBox>(form, "searchSource");
                    source.SelectedIndex = 1;
                    TextBox keyword = Field<TextBox>(form, "keyword");
                    keyword.Text = Sample;
                    Stopwatch searchClock = Stopwatch.StartNew();
                    Task searchTask = (Task)typeof(MainForm).GetMethod("SearchKeywordAsync", PrivateInstance).Invoke(form, null);
                    requestStarted = Field<bool>(form, "youtubeLoading") || Field<bool>(form, "busy");
                    if (!requestStarted)
                    {
                        await searchTask;
                        checks.Add(new { name = "Search operation started from the YouTube source", passed = false,
                            page = Field<string>(form, "libraryPage"), sourceIndex = source.SelectedIndex,
                            queryAccepted = keyword.Text == Sample, visible = keyword.Visible });
                        classification = "HarnessDidNotEnterSearch";
                        return;
                    }
                    BindingList<MusicItem> rows = Field<BindingList<MusicItem>>(form, "items");
                    bool searchFinished = await Until(() =>
                    {
                        if (!firstMatchingRowMs.HasValue && ExactRow(rows))
                            firstMatchingRowMs = searchClock.ElapsedMilliseconds;
                        return !Field<bool>(form, "youtubeLoading") && !Field<bool>(form, "busy");
                    }, TimeSpan.FromSeconds(70));
                    bool exactRow = searchFinished && ExactRow(rows);
                    checks.Add(new { name = "Official public link appears as the exact single in-app row", passed = exactRow });
                    if (!exactRow)
                    {
                        classification = searchFinished ? ErrorCategory(Field<Label>(form, "status").Text) : "Timeout";
                        return;
                    }

                    if (!blenderSample)
                    {
                        sampleTitle = rows[0].Title;
                        sampleCreator = rows[0].Artist;
                    }
                    expectedDuration = blenderSample ? 150 : rows[0].DurationSeconds;
                    if (!expectedDuration.HasValue || expectedDuration.Value <= 0) { classification = "ExpectedSourceDurationMissing"; return; }
                    double durationTolerance = Math.Max(2, expectedDuration.Value * 0.025);
                    resultMs = searchClock.ElapsedMilliseconds;
                    failurePhase = "Playback";
                    DataGridView grid = Field<DataGridView>(form, "results");
                    cachedAtPlayClick = cache.Contains(identity);
                    descriptorReadyAtPlayClick = HasValidatedDescriptor(form);
                    Stopwatch playClock = Stopwatch.StartNew();
                    typeof(DataGridView).GetMethod("OnCellMouseClick", PrivateInstance).Invoke(grid,
            new object[] { new DataGridViewCellMouseEventArgs(grid.Columns["Title"].Index, 0, grid.Rows[0].Cells["Title"].InheritedStyle.Padding.Left + 10, grid.Rows[0].Height / 2,
                new MouseEventArgs(MouseButtons.Left, 1, 0, 0, 0)) });
                    MusicItem opened = Field<MusicItem>(form, "currentTrack");
                    string openedId;
                    bool openedRow = opened != null && AudioSources.TryYouTubeId(opened.SourcePage, out openedId) &&
                        openedId == videoId;
                    checks.Add(new { name = "Real row Play event selected the exact returned recording", passed = openedRow });
                    if (!openedRow) { classification = "HarnessDidNotEnterPlayback"; return; }

                    bool advanced = false, stalled = false;
                    while (playClock.Elapsed < TimeSpan.FromSeconds(75))
                    {
                        PlaybackSnapshot media = Field<PlaybackSnapshot>(form, "playback");
                        if (media != null && media.State == "Playing" && media.PositionSeconds > 0.35)
                        {
                            if (!playingMs.HasValue)
                            {
                                playingMs = playClock.ElapsedMilliseconds;
                                totalElapsedMs = searchClock.ElapsedMilliseconds;
                            }
                            duration = media.DurationSeconds;
                            advanced = true;
                            if (duration.HasValue || playClock.ElapsedMilliseconds - playingMs.Value > 8000) break;
                        }
                        if (!Field<bool>(form, "openingPreview") && media != null &&
                            (media.State == "Failed" || media.State == "Stopped" || media.State == "Idle"))
                        {
                            stalled = true;
                            classification = ErrorCategory(media.Error ?? Field<Label>(form, "status").Text);
                            break;
                        }
                        await Task.Delay(85);
                    }

                    checks.Add(new { name = "YRT Music player advanced past 0.35 seconds", passed = advanced });
                    bool correctDuration = duration.HasValue && Math.Abs(duration.Value - expectedDuration.Value) <= durationTolerance;
                    checks.Add(new { name = "Playback reports the expected full source duration", passed = correctDuration });
                    if (!advanced && !stalled) classification = "Timeout";
                    if (advanced && !correctDuration) classification = "UnexpectedDuration";
                    if (!advanced || !correctDuration) return;

                    failurePhase = "CompleteCache";
                    bool committed = await Until(() => cache.Contains(identity), TimeSpan.FromSeconds(50));
                    checks.Add(new { name = "The same playback request committed the complete cache", passed = committed });
                    if (!committed) { classification = "CacheCommitTimeout"; return; }
                    cacheObservedMs = playClock.ElapsedMilliseconds;

                    AudioCacheReadLease lease;
                    if (!cache.TryAcquire(identity, out lease))
                    { classification = "CacheIntegrityCheckFailed"; return; }
                    using (lease)
                    {
                        committedBytes = lease.Entry.Length;
                        var idField = typeof(AudioCacheEntryInfo).GetField("FileId", PrivateInstance);
                        string objectPath = (string)typeof(AudioCacheStore).GetMethod("ObjectPath", PrivateInstance,
                            null, new[] { typeof(string) }, null).Invoke(cache, new[] { idField.GetValue(lease.Entry) });
                        using (var tools = new YouTubeClient(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Components", "YouTube")))
                        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(20)))
                        {
                            string ffprobe = tools.ValidateExecutable("ffprobe.exe");
                            AudioIntegrityResult decoded = await AudioIntegrityVerifier.VerifyAsync(objectPath, ffprobe, expectedDuration.Value, timeout.Token);
                            decodedDuration = decoded.MeasuredDurationSeconds;
                            decodedFrames = decoded.DecodedFrameCount;
                            sourceDurationCompared = decoded.SourceDurationCompared;
                        }
                    }
                    bool fullyDecoded = sourceDurationCompared && decodedFrames > 0 && decodedDuration.HasValue &&
                        Math.Abs(decodedDuration.Value - expectedDuration.Value) <= durationTolerance;
                    checks.Add(new { name = "Local full decode verifies the complete cached audio", passed = fullyDecoded });
                    passed = fullyDecoded;
                    if (passed) { failurePhase = null; classification = null; }
                    else classification = "UnexpectedDecodedAudio";
                }
                catch (Exception error) { classification = error.GetBaseException().GetType().Name; }
                finally { if (!form.IsDisposed) typeof(MainForm).GetMethod("RequestExit", PrivateInstance).Invoke(form, null); }
            };
            Application.Run(form);
        }

        string after = Digest(executable);
        checks.Add(new { name = "Exact executable stayed unchanged", passed = before == after });
        long? phaseSumMs = resultMs + playingMs;
        long? baselineSumMs = baselineLookupMs + baselinePlayMs;
        File.WriteAllText(Path.Combine(output, "YouTubePlaybackSupplement.json"), json.Serialize(new {
            schemaVersion = 2, passed = passed && before == after, applicationVersion = typeof(MainForm).Assembly.GetName().Version.ToString(),
            applicationSha256 = before, applicationSha256After = after, executionScope = "ActualWindowsHost",
            actualNetwork = requestStarted, source = Sample, work = sampleTitle,
            creator = sampleCreator, audioCredit = blenderSample ? "Torin Borrowdale" : null,
            licenseRecord = blenderSample ? "https://commons.wikimedia.org/wiki/File:Caminandes_3_-_Llamigos_-_Blender_Animated_Short.webm" : null,
            resultMs, playingMs, firstMatchingRowMs, phaseSumMs, totalElapsedMs, cacheObservedMs,
            coldBeforeLookup, cachedAtPlayClick, descriptorReadyAtPlayClick, expectedDuration, durationSeconds = duration, committedBytes, decodedDuration, decodedFrames,
            baselineComparison = baseline == null ? null : new {
                applicationSha256 = baseline["applicationSha256"], lookupMs = baselineLookupMs, playMs = baselinePlayMs,
                sumMs = baselineSumMs, lookupDeltaMs = Difference(resultMs, baselineLookupMs),
                playDeltaMs = Difference(playingMs, baselinePlayMs), sumDeltaMs = Difference(phaseSumMs, baselineSumMs)
            },
            failurePhase, classification, checks,
            scope = "One public video link in the native app's YouTube source, with full local decode of the same playback cache. No keyword catalog or source export."
        }));
        return passed && before == after ? 0 : 1;
    }
}
