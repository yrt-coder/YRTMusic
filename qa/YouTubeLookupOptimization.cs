// YRT-GPT. Deterministic worker invocation, expiration, and fallback acceptance.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using YrtMusic;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

#if FIXTURE_WORKER
internal static class FixtureWorker
{
    private static int Main(string[] args)
    {
        bool direct = args.Contains("--ignore-no-formats-error");
        bool flat = args.Contains("--flat-playlist");
        int selectorIndex = Array.IndexOf(args, "-f");
        bool selection = selectorIndex >= 0;
        const string expectedSelector = "bestaudio[ext=m4a][protocol=https]/bestaudio[ext=m4a]";
        bool correctSelector = !selection || selectorIndex + 1 < args.Length && args[selectorIndex + 1] == expectedSelector;
        bool correctShape = flat ? args.Contains("--dump-json") && !direct && !selection :
            args.Contains("--no-playlist") && args.Contains("--dump-single-json") && (direct || selection);
        bool malformedKeyword = flat && args.Last().EndsWith(":fixture malformed keyword", StringComparison.Ordinal);
        string id = flat ? (malformedKeyword ? "FlatBad1234" : "FlatSong123") :
            args.Last().Substring(args.Last().Length - 11);
        string label = flat ? "Flat" : direct ? "Exact" : "Resolve";
        string parameterStyle = !correctShape || !correctSelector ? "Unexpected" : selection ? "Selector" : "Default";
        File.AppendAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "calls.txt"),
            new[] { label + ":" + id + ":" + parameterStyle });

        if (direct && id == "Cancel12345") { Thread.Sleep(15000); return 0; }
        if (direct && id == "NoAuth12345") { Console.Error.WriteLine("ERROR: Sign in to confirm"); return 1; }
        if (direct && id == "NoRate12345") { Console.Error.WriteLine("ERROR: HTTP Error 429"); return 1; }
        if (direct && id == "Generic1234") { Console.Error.WriteLine("ERROR: Worker failure fixture"); return 1; }
        if (direct && id == "BadUtf12345")
        {
            using (Stream stdout = Console.OpenStandardOutput()) stdout.Write(new byte[] { 0xff, 0x0a }, 0, 2);
            return 0;
        }

        var metadata = new {
            id, title = direct && !selection ? "Legacy recovered fixture song" : "Fixture song",
            channel = "Fixture artist", duration = 150,
            url = direct && id == "BadHost1234" ? "https://example.invalid/blocked" :
                direct && id == "Expired1234" ? "https://fixture.googlevideo.com/audio?expire=1" : "https://fixture.googlevideo.com/audio",
            format_id = "140", acodec = "mp4a.40.2", vcodec = "none", ext = "m4a", protocol = "https",
            filesize = 100, http_headers = new Dictionary<string, string> { { "User-Agent", "Fixture only" } }
        };
        Console.WriteLine(new JavaScriptSerializer().Serialize(metadata));
        if (malformedKeyword || direct && (id == "BothBad1234" || id == "BadJson1234" && selection))
            Console.WriteLine("{ malformed fixture line");
        if (direct && id == "BadExit1234") { Console.Error.WriteLine("ERROR: Video unavailable"); return 1; }
        return 0;
    }
}
#else
internal static class YouTubeLookupOptimization
{
    private const string ValidId = "SkVqJ1SGeL0";
    private static readonly BindingFlags Hidden = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly List<object> Checks = new List<object>();
    private static string callsPath;

    private static void Check(string name, bool passed)
    {
        Checks.Add(new { name, passed });
        if (!passed) throw new InvalidDataException(name);
    }

    private static string Digest(string path)
    {
        using (var stream = File.OpenRead(path))
        using (var sha = SHA256.Create())
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }

    private static string[] Calls()
    {
        if (!File.Exists(callsPath)) return new string[0];
        var calls = new List<string>();
        using (var stream = new FileStream(callsPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        using (var reader = new StreamReader(stream))
        {
            string line;
            while ((line = reader.ReadLine()) != null) calls.Add(line);
        }
        return calls.ToArray();
    }

    private static string Watch(string id)
    { return "https://www.youtube.com/watch?v=" + id; }

    private static Dictionary<string, YouTubeAudioDescriptor> Resolved(YouTubeClient client)
    {
        return (Dictionary<string, YouTubeAudioDescriptor>)typeof(YouTubeClient).GetField("resolved", Hidden).GetValue(client);
    }

    private static async Task<string> SearchFailureAsync(YouTubeClient client, string query, Action<MusicItem> publish)
    {
        try { await client.SearchAsync(query, 1, CancellationToken.None, publish); }
        catch (YouTubeSourceException error) { return error.Code; }
        return null;
    }

    private static async Task RunRetryChecksAsync(YouTubeClient client)
    {
        int before = Calls().Length;
        var published = new List<MusicItem>();
        var recovered = await client.SearchAsync(Watch("BadJson1234"), 1, CancellationToken.None, published.Add);
        Check("Malformed optimized JSON retries once with the exact previous arguments",
            Calls().Skip(before).SequenceEqual(new[] { "Exact:BadJson1234:Selector", "Exact:BadJson1234:Default" }));
        Check("Legacy lookup publishes one clean row, with no optimized partial row or descriptor",
            recovered.Count == 1 && published.Count == 1 && Object.ReferenceEquals(recovered[0], published[0]) &&
            recovered[0].Title == "Legacy recovered fixture song" && !Resolved(client).ContainsKey("BadJson1234"));

        before = Calls().Length;
        published.Clear();
        string bothMalformed = await SearchFailureAsync(client, Watch("BothBad1234"), published.Add);
        Check("Malformed optimized and legacy JSON stops after exactly two attempts",
            bothMalformed == "InvalidResponse" && published.Count == 0 && !Resolved(client).ContainsKey("BothBad1234") &&
            Calls().Skip(before).SequenceEqual(new[] { "Exact:BothBad1234:Selector", "Exact:BothBad1234:Default" }));

        var nonRetryable = new Dictionary<string, string> {
            { "BadExit1234", "Unavailable" }, { "NoAuth12345", "SignInRequired" },
            { "NoRate12345", "RateLimited" }, { "Generic1234", "SourceFailed" }, { "BadUtf12345", "InvalidResponse" }
        };
        foreach (var scenario in nonRetryable)
        {
            before = Calls().Length;
            published.Clear();
            string failure = await SearchFailureAsync(client, Watch(scenario.Key), published.Add);
            Check("Worker failure " + scenario.Value + " (" + scenario.Key + ") never retries or publishes a row",
                failure == scenario.Value && published.Count == 0 && !Resolved(client).ContainsKey(scenario.Key) &&
                Calls().Skip(before).SequenceEqual(new[] { "Exact:" + scenario.Key + ":Selector" }));
        }

        before = Calls().Length;
        string keywordFailure = await SearchFailureAsync(client, "fixture malformed keyword", null);
        Check("Malformed keyword JSON does not enter the exact-link fallback",
            keywordFailure == "InvalidResponse" && Calls().Skip(before).SequenceEqual(new[] { "Flat:FlatBad1234:Default" }));

        before = Calls().Length;
        published.Clear();
        using (var cancellation = new CancellationTokenSource())
        {
            Task pending = client.SearchAsync(Watch("Cancel12345"), 1, cancellation.Token, published.Add);
            for (int poll = 0; Calls().Length == before && !pending.IsCompleted && poll < 100; poll++)
                await Task.Delay(20);
            bool started = Calls().Length == before + 1;
            cancellation.Cancel();
            bool canceled = false;
            try { await pending; }
            catch (OperationCanceledException) { canceled = true; }
            Check("Cancelling an in-flight exact lookup stops the worker without fallback or publishing",
                started && canceled && published.Count == 0 && !Resolved(client).ContainsKey("Cancel12345") &&
                Calls().Skip(before).SequenceEqual(new[] { "Exact:Cancel12345:Selector" }));
        }
    }

    private static async Task RunAsync(YouTubeClient client)
    {
        CancellationToken token = CancellationToken.None;
        bool descriptorReadyInCallback = false;
        var valid = await client.SearchAsync(Watch(ValidId), 1, token,
            row => { descriptorReadyInCallback = row.SourceId == ValidId && Resolved(client).ContainsKey(ValidId); });
        Check("Exact link lookup selected audio once and seeded before publishing its row",
            valid.Count == 1 && descriptorReadyInCallback && Calls().SequenceEqual(new[] { "Exact:" + ValidId + ":Selector" }));
        YouTubeAudioDescriptor first = await client.ResolveAsync(valid[0], token);
        first.Headers.Clear();
        YouTubeAudioDescriptor second = await client.ResolveAsync(valid[0], token);
        Check("Repeated resolution reuses one worker result with defensive descriptor copies",
            Calls().Length == 1 && second.Length == 100 && second.Headers.ContainsKey("User-Agent"));
        typeof(YouTubeAudioDescriptor).GetField("ExpiresUtc", Hidden).SetValue(Resolved(client)[ValidId], DateTime.UtcNow.AddSeconds(-1));
        await client.ResolveAsync(valid[0], token);
        Check("Expired descriptor is discarded and exactly one fresh resolve is made",
            Calls().Length == 2 && Calls().Last() == "Resolve:" + ValidId + ":Selector");

        foreach (string id in new[] { "BadHost1234", "Expired1234" })
        {
            int before = Calls().Length;
            var rows = await client.SearchAsync(Watch(id), 1, token);
            Check(id + ": unsafe or expired lookup metadata preserves the row without seeding audio",
                rows.Count == 1 && !Resolved(client).ContainsKey(id) && Calls().Length == before + 1);
            YouTubeAudioDescriptor fallback = await client.ResolveAsync(rows[0], token);
            Check(id + ": normal on-demand audio resolution still works once",
                fallback.Length == 100 && Calls().Length == before + 2 && Calls().Last() == "Resolve:" + id + ":Selector");
        }

        await RunRetryChecksAsync(client);
        var flat = await client.SearchAsync("fixture keyword", 1, token);
        Check("Keyword lookup remains flat and does not try selecting or priming media",
            flat.Count == 1 && Calls().Last() == "Flat:FlatSong123:Default" && !Resolved(client).ContainsKey("FlatSong123"));
    }

    private static int Main(string[] args)
    {
        if (args.Length != 2) return 2;
        string output = Path.GetFullPath(args[0]), fixture = Path.GetFullPath(args[1]);
        string app = typeof(YouTubeClient).Assembly.Location;
        string before = Digest(app);
        string failure = null;
        callsPath = Path.Combine(fixture, "calls.txt");
        try
        {
            var constructor = typeof(YouTubeClient).GetConstructor(Hidden, null,
                new[] { typeof(string), typeof(string), typeof(Func<Uri, Uri>), typeof(int) }, null);
            using (var client = (YouTubeClient)constructor.Invoke(new object[] { fixture,
                Digest(Path.Combine(fixture, "component-manifest.json")), new Func<Uri, Uri>(address => null), 5000 }))
                RunAsync(client).GetAwaiter().GetResult();
        }
        catch (Exception error)
        {
            failure = error is InvalidDataException ? error.Message : error.GetBaseException().GetType().Name;
        }
        string after = Digest(app);
        bool passed = failure == null && before == after;
        Checks.Add(new { name = "Executable stayed unchanged", passed = before == after });
        File.WriteAllText(Path.Combine(output, "YouTubeLookupOptimization.json"), new JavaScriptSerializer().Serialize(new {
            schemaVersion = 2, passed, applicationSha256 = before, applicationSha256After = after,
            actualNetwork = false, workerCalls = Calls(), failure, checks = Checks,
            scope = "Bundled-worker interface exercised with a local fake metadata executable, using the candidate's real process, parser, and in-memory descriptor cache."
        }));
        Console.WriteLine("YouTube lookup worker fixture: " + (passed ? "passed" : "not verified"));
        return passed ? 0 : 1;
    }
}
#endif
