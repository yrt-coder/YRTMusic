// YRT-GPT. Exercises the compiled MainForm and actual audio engine with an owned HTTP fixture.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using YrtMusic;

[assembly:System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8",FrameworkDisplayName=".NET Framework 4.8")]

internal static partial class ProgressivePlaybackAcceptance
{
    private const BindingFlags HiddenInstance = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly List<object> Checks = new List<object>();
    private static readonly MethodInfo LoopbackOpen = typeof(AudioSources).GetMethod("OpenAsync",
        BindingFlags.Static | BindingFlags.NonPublic, null, new[] { typeof(string), typeof(CancellationToken), typeof(bool) }, null);
    private static string output, failure;
    private static MainForm form;
    private static SlowAudioServer server;
    private const uint PowerContinuous = 0x80000000u;
    private const uint KeepSystemAndDisplayAwake = 0x00000003u;

    [DllImport("kernel32.dll")]
    private static extern uint SetThreadExecutionState(uint flags);

    private static T Field<T>(object owner, string name)
    {
        return (T)owner.GetType().GetField(name, HiddenInstance).GetValue(owner);
    }

    private static object Call(string name, params object[] values)
    {
        try { return typeof(MainForm).GetMethod(name, HiddenInstance).Invoke(form, values); }
        catch (TargetInvocationException error) { throw error.InnerException ?? error; }
    }

    private static void Check(string description, bool passed, object observed)
    {
        Checks.Add(new { name = description, passed = passed, detail = observed });
        File.AppendAllText(Path.Combine(output, "Progress.txt"), (passed ? "PASS " : "FAIL ") + description + Environment.NewLine);
        if (!passed) throw new InvalidOperationException(description);
    }

    private static string Hash(string path)
    {
        using (Stream stream = File.OpenRead(path))
        using (SHA256 sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }

    [STAThread]
    private static int Main(string[] args)
    {
        output = Path.GetFullPath(args[0]);
        bool nativeAudioOnly = args.Skip(1).Contains("--native-audio-only");
        Directory.CreateDirectory(output);
        string data = Path.Combine(output, "Data");
        Directory.CreateDirectory(data);
        File.WriteAllText(Path.Combine(data, "settings.json"), new JavaScriptSerializer().Serialize(new
        {
            Language = "en", Volume = 0, CachePrefetchMode = "Steady", CacheDirectory = Path.Combine(output, "Cache"),
            Desktop = new { NativeBufferingMs = 3000, NativeBalance = -35, StayAwake = true }
        }));
        string application = typeof(MainForm).Assembly.Location;
        string before = Hash(application);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.ThreadException += delegate(object sender, ThreadExceptionEventArgs e)
        {
            RecordFailure(e.Exception);
            if (form != null && !form.IsDisposed) Call("RequestExit");
        };

        try
        {
            using (server = new SlowAudioServer())
            {
                var signature = new[] { typeof(string), typeof(string), typeof(Func<PreviewResolution, CancellationToken, Task<AudioResponse>>) };
                var constructor = typeof(MainForm).GetConstructor(HiddenInstance, null, signature, null);
                Func<PreviewResolution, CancellationToken, Task<AudioResponse>> fixtureTransport = OpenOwnedAudioAsync;
                using (form = (MainForm)constructor.Invoke(new object[] { data, Path.Combine(output, "Downloads"), fixtureTransport }))
                {
                    if (Environment.GetEnvironmentVariable("YRTMUSIC_QA_OFFSCREEN") == "1")
                    {
                        form.StartPosition = FormStartPosition.Manual;
                        form.Location = new Point(-32000, -32000);
                        form.ShowInTaskbar = false;
                    }
                    form.Shown += async delegate
                    {
                        try { if (args.Skip(1).Contains("--gequhai-audition-only")) { await (Task)Field<object>(form, "audioCacheInitialization"); await VerifyGequhaiAuditionAsync(); } else await RunAsync(nativeAudioOnly); }
                        catch (Exception error) { RecordFailure(error); }
                        finally { if (!form.IsDisposed) Call("RequestExit"); }
                    };
                    Application.Run(form);
                }
            }
        }
        catch (Exception error) { RecordFailure(error); }

        string after = Hash(application);
        Checks.Add(new { name = "Executed application binary unchanged", passed = before == after });
        bool passed = failure == null && before == after;
        File.WriteAllText(Path.Combine(output, "ProgressivePlaybackAcceptance.json"),
            new JavaScriptSerializer().Serialize(new
            {
                schemaVersion = 1, passed = passed, error = failure, applicationSha256 = before,
                applicationSha256After = after, applicationVersion = typeof(MainForm).Assembly.GetName().Version.ToString(),
                executionScope = "ActualWindowsHost", fixtureOnly = true, actualNetwork = false,
                productionSourceCompiledIntoHarness = false, checks = Checks, checkedAtUtc = DateTime.UtcNow.ToString("o")
            }));
        return passed ? 0 : 1;
    }

    private static void RecordFailure(Exception error)
    {
        if (failure != null) return;
        failure = error.ToString();
        File.WriteAllText(Path.Combine(output, "Failure.txt"), failure);
    }

    private static Task<AudioResponse> OpenOwnedAudioAsync(PreviewResolution source, CancellationToken token)
    {
        if (source == null || !server.IsOwnedUrl(source.Url))
            throw new InvalidOperationException("Fixture transport cannot access any other address.");
        return (Task<AudioResponse>)LoopbackOpen.Invoke(null, new object[] { source.Url, token, true });
    }

    private static async Task<bool> Until(Func<bool> predicate, int milliseconds)
    {
        Stopwatch timer = Stopwatch.StartNew();
        while (timer.ElapsedMilliseconds < milliseconds)
        {
            if (predicate()) return true;
            await Task.Delay(25);
        }
        return predicate();
    }

    private static PlaybackSnapshot Current { get { return Field<PlaybackSnapshot>(form, "playback"); } }

    private static async Task RunAsync(bool nativeAudioOnly)
    {
        await (Task)Field<object>(form, "audioCacheInitialization");
        object runtime = Field<object>(form, "audioCacheRuntime");
        Check("Isolated cache initialized", runtime != null, null);
        await VerifyNativePlaybackPreferences();
        if (nativeAudioOnly) return;
        Call("ShowLibraryPage", "Search");
        AudioCacheStore cache = Field<AudioCacheStore>(runtime, "Store");
        CachePrefetchCoordinator prefetch = Field<CachePrefetchCoordinator>(runtime, "Prefetch");
        await RunTrackAsync("known", cache, prefetch, false, false);
        await RunTrackAsync("chunked", cache, prefetch, true, false);
        await RunTrackAsync("shared", cache, prefetch, false, true);
        await RunRecoveryAsync("invalidCache", cache, 1, null);
        await RunRecoveryAsync("truncatedShared", cache, 2, null);
        await RunRecoveryAsync("unavailable", cache, 2, "HTTP 503");
        await RunRecoveryAsync("rateLimited", cache, 1, "HTTP 429");
        await RunRecoveryAsync("forbidden", cache, 1, "HTTP 403");
    }

    private static async Task VerifyNativePlaybackPreferences()
    {
        var player = Field<OnlinePlayer>(form, "player");
        try
        {
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                await player.PlayAsync(server.Track("native", "Selected"), "Native preferences fixture", timeout.Token);
            bool advancing = await Until(() => Current.State == "Playing" && Current.PositionSeconds >= .3, 3000);
            PlaybackSnapshot observed = Current;
            Check("Windows Media Player advances with a saved buffer preference",
                advancing && observed.BufferingTargetMs == 3000,
                new { observed.PositionSeconds, observed.BufferingTargetMs, observed.State });
            uint playingPower = SetThreadExecutionState(PowerContinuous | KeepSystemAndDisplayAwake);
            Check("Playing audio requests both Windows system and display stay-awake",
                playingPower != 0 && (playingPower & KeepSystemAndDisplayAwake) == KeepSystemAndDisplayAwake, playingPower);
            player.SetNativeBufferingTargetMs(5000);
            Check("Changing the buffer preference leaves the current native stream playing",
                await Until(() => Current.Generation == observed.Generation && Current.State == "Playing" &&
                    Current.PositionSeconds >= observed.PositionSeconds + .25, 3000) &&
                    Current.BufferingTargetMs == 3000, Current.BufferingTargetMs);
            int beforeBalance = await ReadNativeStereoBalance(player);
            player.SetNativeBalance(50);
            int afterBalance = await ReadNativeStereoBalance(player);
            Check("Saved and live stereo balance use the actual native player settings",
                beforeBalance == -35 && afterBalance == 50 && Current.Generation == observed.Generation,
                new { beforeBalance, afterBalance });
        }
        finally { Call("StopPreview"); }
        await Until(() => Current.State == "Stopped", 2000);
        uint stoppedPower = SetThreadExecutionState(PowerContinuous);
        Check("Stopping playback releases the Windows playback power request",
            stoppedPower != 0 && (stoppedPower & KeepSystemAndDisplayAwake) == 0, stoppedPower);
        var nextOpening = new TaskCompletionSource<PlaybackSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
        Action<PlaybackSnapshot> observeOpening = snapshot =>
        {
            if (snapshot.Title == "Native preferences next stream" && snapshot.State == "Loading")
                nextOpening.TrySetResult(snapshot);
        };
        player.Changed += observeOpening;
        try
        {
            using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15)))
                await player.PlayAsync(server.Track("nativeNext", "Selected"), "Native preferences next stream", timeout.Token);
            bool nextPlaying = await Until(() => Current.Title == "Native preferences next stream" &&
                Current.State == "Playing" && Current.PositionSeconds >= .3, 3000);
            int nextBalance = await ReadNativeStereoBalance(player);
            int? openingBuffer = nextOpening.Task.Status == TaskStatus.RanToCompletion ? nextOpening.Task.Result.BufferingTargetMs : null;
            Check("A new Windows Media Player stream uses the updated buffer and balance preferences",
                nextPlaying && openingBuffer == 5000 && nextBalance == 50,
                new { openingBufferMs = openingBuffer, effectiveBufferMs = Current.BufferingTargetMs, nextBalance });
        }
        finally
        {
            player.Changed -= observeOpening;
            Call("StopPreview");
        }
    }

    private static void EnqueueSinglePrefetch(MusicItem item)
    {
        MethodInfo enqueue = typeof(MainForm).GetMethod("QueueAudioPrefetch", HiddenInstance, null,
            new[] { typeof(IEnumerable<MusicItem>) }, null);
        enqueue.Invoke(form, new object[] { new[] { item } });
    }

    private static async Task RunRecoveryAsync(string scenario, AudioCacheStore cache,
        int expectedSourceRequests, string expectedFailure)
    {
        MusicItem selected = AudioSources.CreateDirectItem(server.Track(scenario, "Selected"), scenario + " Selected", "YRT-GPT owned fixture");
        MusicItem next = AudioSources.CreateDirectItem(server.Track(scenario, "Next"), scenario + " Next", "YRT-GPT owned fixture");
        AudioCacheIdentity identity = AudioSources.Identity(selected);
        BindingList<MusicItem> items = Field<BindingList<MusicItem>>(form, "items");
        items.Clear();
        items.Add(selected);
        items.Add(next);
        byte[] rejectedBytes = new byte[512];
        if (scenario == "invalidCache")
        {
            using (var stream = new MemoryStream(rejectedBytes))
                await cache.StoreAsync(new CacheWriteMetadata(identity, selected.Title, selected.Artist, "audio/wav")
                    { ExpectedLength = stream.Length }, stream, CancellationToken.None);
            Check(scenario + ": seed cached bytes that pass integrity checking but are not decodable",
                cache.Contains(identity), null);
        }
        bool sharedWithdrawal = scenario == "truncatedShared";
        if (sharedWithdrawal)
        {
            EnqueueSinglePrefetch(selected);
            Check(scenario + ": background stream was requested before point playback",
                await Until(() => server.Requested(scenario).Length == 1, 4500), server.Requested(scenario));
        }

        Task opening = (Task)Call("PlayItemAsync", selected);
        try
        {
            if (sharedWithdrawal)
            {
                Check(scenario + ": the player was handed the incomplete shared transfer",
                    await Until(() => Current != null && !String.IsNullOrEmpty(Current.Url) &&
                        (Current.Title ?? "").StartsWith(selected.Title, StringComparison.Ordinal), 6000), null);
                server.ReleaseTail(scenario);
            }
            string expectedTitle = expectedFailure == null ? selected.Title : next.Title;
            Check(scenario + ": expected track reaches audible playback position",
                await Until(() => Current != null && Current.State == "Playing" && Current.PositionSeconds >= 0.3 &&
                    Current.Title.StartsWith(expectedTitle, StringComparison.Ordinal), 16500),
                new { expected = expectedTitle, requests = server.Requested(scenario) });
            if (expectedFailure == null)
            {
                Check(scenario + ": healthy replacement is committed in cache",
                    await Until(() => CachedLength(cache, identity) > rejectedBytes.Length, 4000), null);
                Check(scenario + ": no failure was reported for the recovered track",
                    Field<string>(form, "statusKey") != "Skipped {0}: {1}", Field<string>(form, "statusKey"));
            }
            else
            {
                var status = Field<Label>(form, "status");
                Check(scenario + ": next song plays while the failed song and reason remain visible",
                    Field<string>(form, "statusKey") == "Skipped {0}: {1}" &&
                        status.Text.Contains(selected.Title) && status.Text.Contains(expectedFailure), status.Text);
                Check(scenario + ": no failed source was committed in cache", !cache.Contains(identity), null);
            }
            Check(scenario + ": selected transfer count respects retry budget and provider response",
                server.Requested(scenario).Count(x => x == "Selected") == expectedSourceRequests, server.Requested(scenario));
        }
        finally
        {
            server.ReleaseTail(scenario);
            Call("StopPreview");
        }
        await opening;
    }

    private static long CachedLength(AudioCacheStore cache, AudioCacheIdentity identity)
    {
        AudioCacheReadLease lease;
        if (!cache.TryAcquire(identity, out lease)) return 0;
        using (lease) return lease.Entry.Length;
    }

    private static async Task RunTrackAsync(string scenario, AudioCacheStore cache,
        CachePrefetchCoordinator prefetch, bool concurrentOperation, bool existingPrefetch)
    {
        var names = new[] { "Prior", "Selected", "Next", "Last" };
        MusicItem[] tracks = names.Select(name => AudioSources.CreateDirectItem(server.Track(scenario, name), scenario + " " + name, "YRT-GPT owned fixture")).ToArray();
        AudioCacheIdentity chosen = AudioSources.Identity(tracks[1]);
        BindingList<MusicItem> items = Field<BindingList<MusicItem>>(form, "items");
        items.Clear();
        foreach (MusicItem track in tracks) items.Add(track);
        Check(scenario + ": selected track starts uncached and unrequested",
            !cache.Contains(chosen) && server.Requested(scenario).Length == 0, null);

        if (existingPrefetch)
        {
            // Simulate an earlier result batch whose only item was the selected song.
            EnqueueSinglePrefetch(tracks[1]);
            bool inFlight = await Until(() => server.Requested(scenario).Length == 1, 4500);
            Check(scenario + ": selected track already has one unfinished background transfer",
                inFlight && !cache.Contains(chosen) && !server.TailReleased(scenario), server.Requested(scenario));
        }

        Task operation = null;
        if (concurrentOperation)
        {
            Func<CancellationToken, Task> work = token => Task.Delay(Timeout.Infinite, token);
            operation = (Task)Call("RunOperationAsync", "Controlled operation", work, false, new object[0]);
            Check(scenario + ": another operation holds the busy state", Field<bool>(form, "busy"), null);
        }

        Stopwatch watch = Stopwatch.StartNew();
        Task opening = (Task)Call("PlayItemAsync", tracks[1]);
        try
        {
            bool playing = await Until(() => Current != null && Current.State == "Playing" &&
                Current.PositionSeconds >= 0.30 && Current.Title.StartsWith(scenario + " Selected", StringComparison.Ordinal), 14000);
            PlaybackSnapshot observed = Current;
            Check(scenario + ": selected track really advances with HTTP tail withheld",
                playing && !server.TailReleased(scenario) && !cache.Contains(chosen),
                new { positionSeconds = observed == null ? 0 : observed.PositionSeconds,
                    state = observed == null ? null : observed.State, error = observed == null ? null : observed.Error,
                    status = Field<Label>(form, "status").Text, elapsedMilliseconds = watch.ElapsedMilliseconds,
                    tailReleased = server.TailReleased(scenario), requests = server.Requested(scenario) });
            if (concurrentOperation)
            {
                Check(scenario + ": foreground advanced while the unrelated operation was still busy",
                    Field<bool>(form, "busy") && !operation.IsCompleted, null);
                long generation = observed.Generation;
                double position = observed.PositionSeconds;
                Call("CancelOperation");
                await operation;
                Check(scenario + ": canceling the unrelated operation leaves foreground audio advancing",
                    await Until(() => Current.Generation == generation && Current.State == "Playing" &&
                        Current.PositionSeconds > position + 0.20, 2500), null);
            }

            bool following = await Until(() => server.Requested(scenario).Length >= names.Length, 3500);
            string[] sequence = server.Requested(scenario);
            Check(scenario + ": background requests proceed from following songs then earlier songs before the tail is sent",
                following && !server.TailReleased(scenario) && sequence.SequenceEqual(new[] { "Selected", "Next", "Last", "Prior" }),
                sequence);
            Check(scenario + ": no second selected transfer and no incomplete cache commit",
                sequence.Count(x => x == "Selected") == 1 && !cache.Contains(chosen), sequence);

            Task idle = null;
            if (existingPrefetch)
            {
                var neighbors = new[] { tracks[0], tracks[2], tracks[3] }.Select(AudioSources.Identity).ToArray();
                Check(scenario + ": all background songs can finish while the reused transfer is still open",
                    await Until(() => neighbors.All(cache.Contains), 3500) && !server.TailReleased(scenario), null);
                idle = prefetch.WhenIdleAsync(CancellationToken.None);
                Check(scenario + ": the coordinator still tracks the reused cache writer after other work finishes",
                    !idle.IsCompleted, null);
            }

            server.ReleaseTail(scenario);
            Check(scenario + ": selected stream commits only after its tail completes",
                await Until(() => cache.Contains(chosen), 3500), null);
            if (idle != null)
                Check(scenario + ": the coordinator becomes idle once the reused writer finishes",
                    await Until(() => idle.Status == TaskStatus.RanToCompletion, 3500), null);
        }
        finally
        {
            server.ReleaseTail(scenario);
            Call("StopPreview");
        }
        await opening;
    }

    private static async Task<int> ReadNativeStereoBalance(OnlinePlayer player)
    {
        object engine = Field<object>(player, "engine");
        int value = 0;
        await (Task)engine.GetType().GetMethod("InvokeAsync", HiddenInstance).Invoke(engine, new object[] { (Action)delegate
        {
            object settings = Field<object>(engine, "settings");
            value = Convert.ToInt32(settings.GetType().InvokeMember("balance", BindingFlags.GetProperty,
                null, settings, new object[0], CultureInfo.InvariantCulture));
        } });
        return value;
    }

    private sealed class SlowAudioServer : IDisposable
    {
        private readonly TcpListener listener = new TcpListener(IPAddress.Loopback, 0);
        private readonly object sync = new object();
        private readonly List<TcpClient> clients = new List<TcpClient>();
        private readonly Dictionary<string, List<string>> requests = new Dictionary<string, List<string>>();
        private readonly Dictionary<string, TaskCompletionSource<bool>> tails = new Dictionary<string, TaskCompletionSource<bool>>();
        private readonly byte[] longWave = MakeWave(20, 440);
        private readonly byte[] shortWave = MakeWave(2, 580);
        private readonly Uri origin;
        private bool disposed;

        internal SlowAudioServer()
        {
            listener.Start();
            origin = new Uri("http://127.0.0.1:" + ((IPEndPoint)listener.LocalEndpoint).Port.ToString(CultureInfo.InvariantCulture));
            foreach (string name in new[] { "native", "nativeNext", "known", "chunked", "shared", "invalidCache", "truncatedShared",
                "unavailable", "rateLimited", "forbidden", "auditionOnline", "auditionSuccess", "auditionCancel", "auditionOverflow", "auditionFailed" })
            {
                requests.Add(name, new List<string>());
                tails.Add(name, new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously));
            }
            Task.Run((Func<Task>)AcceptAsync);
        }

        internal string Track(string scenario, string name) { return new Uri(origin, scenario + "/" + name + ".wav").AbsoluteUri; }
        internal bool IsOwnedUrl(string value)
        {
            Uri target;
            return Uri.TryCreate(value, UriKind.Absolute, out target) && target.Scheme == origin.Scheme &&
                target.Host == origin.Host && target.Port == origin.Port && String.IsNullOrEmpty(target.UserInfo);
        }
        internal string[] Requested(string scenario) { lock (sync) return requests[scenario].ToArray(); }
        internal bool TailReleased(string scenario) { return tails[scenario].Task.IsCompleted; }
        internal void ReleaseTail(string scenario) { tails[scenario].TrySetResult(true); }

        private async Task AcceptAsync()
        {
            try
            {
                while (true)
                {
                    TcpClient client = await listener.AcceptTcpClientAsync().ConfigureAwait(false);
                    lock (sync)
                    {
                        if (disposed) { client.Close(); return; }
                        clients.Add(client);
                    }
                    Task handling = ServeAsync(client);
                }
            }
            catch (ObjectDisposedException) { }
            catch (SocketException) { }
        }

        private async Task ServeAsync(TcpClient client)
        {
            try
            {
                using (client)
                using (NetworkStream wire = client.GetStream())
                using (var input = new StreamReader(wire, Encoding.ASCII, false, 1024, true))
                {
                    string line = await input.ReadLineAsync().ConfigureAwait(false);
                    if (line == null) return;
                    string[] parts = line.Split(' ');
                    if (parts.Length != 3 || parts[0] != "GET") return;
                    string[] route = parts[1].Trim('/').Split('/');
                    if (route.Length != 2 || !requests.ContainsKey(route[0]) ||
                        !new[] { "Prior.wav", "Selected.wav", "Next.wav", "Last.wav" }.Contains(route[1])) return;
                    string scenario = route[0], name = Path.GetFileNameWithoutExtension(route[1]);
                    for (int headers = 0; ; headers++)
                    {
                        if (headers == 32) return;
                        line = await input.ReadLineAsync().ConfigureAwait(false);
                        if (line == null) return;
                        if (line.Length == 0) break;
                    }
                    bool selected = name == "Selected", chunked = scenario == "chunked" || scenario == "auditionOverflow";
                    int requestNumber;
                    lock (sync)
                    {
                        requests[scenario].Add(name);
                        requestNumber = requests[scenario].Count(x => x == name);
                    }
                    int status = (scenario == "unavailable" || scenario == "auditionFailed") ? 503 : scenario == "rateLimited" ? 429 :
                        scenario == "forbidden" ? 403 : 0;
                    if (selected && status != 0)
                    {
                        await TextAsync(wire, "HTTP/1.1 " + status + " Unavailable\r\nContent-Length: 0\r\nConnection: close\r\n\r\n").ConfigureAwait(false);
                        return;
                    }
                    byte[] wave = selected ? longWave : shortWave;
                    string framing = chunked ? "Transfer-Encoding: chunked\r\n" :
                        "Content-Length: " + wave.Length.ToString(CultureInfo.InvariantCulture) + "\r\n";
                    await TextAsync(wire, "HTTP/1.1 200 OK\r\nContent-Type: audio/wav\r\n" + framing + "Connection: close\r\n\r\n").ConfigureAwait(false);
                    bool withhold = selected && (scenario == "known" || scenario == "chunked" || scenario == "shared" || scenario == "auditionSuccess" || scenario == "auditionCancel");
                    bool truncate = selected && scenario == "truncatedShared" && requestNumber == 1;
                    int prefix = truncate ? 128 : withhold ? 44 + 8 * 16000 * 2 : wave.Length;
                    await BodyAsync(wire, wave, 0, prefix, chunked).ConfigureAwait(false);
                    if (truncate)
                    {
                        await tails[scenario].Task.ConfigureAwait(false);
                        return;
                    }
                    if (withhold)
                    {
                        await tails[scenario].Task.ConfigureAwait(false);
                        await BodyAsync(wire, wave, prefix, wave.Length - prefix, chunked).ConfigureAwait(false);
                    }
                    if (chunked) await TextAsync(wire, "0\r\n\r\n").ConfigureAwait(false);
                }
            }
            catch (IOException) { }
            catch (ObjectDisposedException) { }
            finally { lock (sync) clients.Remove(client); }
        }

        private static async Task BodyAsync(NetworkStream wire, byte[] bytes, int offset, int count, bool chunked)
        {
            int end = offset + count;
            while (offset < end)
            {
                int size = Math.Min(16 * 1024, end - offset);
                if (chunked) await TextAsync(wire, size.ToString("X", CultureInfo.InvariantCulture) + "\r\n").ConfigureAwait(false);
                await wire.WriteAsync(bytes, offset, size).ConfigureAwait(false);
                if (chunked) await TextAsync(wire, "\r\n").ConfigureAwait(false);
                offset += size;
            }
        }

        private static Task TextAsync(NetworkStream wire, string value)
        {
            byte[] text = Encoding.ASCII.GetBytes(value);
            return wire.WriteAsync(text, 0, text.Length);
        }

        private static byte[] MakeWave(int seconds, int frequency)
        {
            const int rate = 16000;
            using (var stream = new MemoryStream())
            using (var writer = new BinaryWriter(stream))
            {
                int samples = rate * seconds;
                writer.Write(Encoding.ASCII.GetBytes("RIFF")); writer.Write(36 + samples * 2);
                writer.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); writer.Write(16);
                writer.Write((short)1); writer.Write((short)1); writer.Write(rate); writer.Write(rate * 2);
                writer.Write((short)2); writer.Write((short)16);
                writer.Write(Encoding.ASCII.GetBytes("data")); writer.Write(samples * 2);
                for (int i = 0; i < samples; i++) writer.Write((short)(Math.Sin(2 * Math.PI * frequency * i / rate) * 3000));
                return stream.ToArray();
            }
        }

        public void Dispose()
        {
            lock (sync)
            {
                disposed = true;
                listener.Stop();
                foreach (TcpClient client in clients) client.Close();
            }
            foreach (TaskCompletionSource<bool> tail in tails.Values) tail.TrySetResult(true);
        }
    }
}
