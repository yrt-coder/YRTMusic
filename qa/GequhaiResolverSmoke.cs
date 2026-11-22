// YRT-GPT. Opens only the first validated audio bytes from one public gequhai player result.
using System;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using YrtMusic;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class GequhaiResolverSmoke
{
    private sealed class Outcome
    {
        public string phase { get; set; }
        public bool circleRoute { get; set; }
        public long? sourceResolvedMs { get; set; }
        public long? validatedAudioMs { get; set; }
        public string mimeType { get; set; }
        public long? declaredLength { get; set; }
        public string errorType { get; set; }
        public string rejectedDetectedMime { get; set; }
        public string transportPhase { get; set; }
        public string transportCause { get; set; }
        public long? audioOpenElapsedMs { get; set; }
        public int? httpStatus { get; set; }
        public string siteAttention { get; set; }
        public int? reportedWaitSeconds { get; set; }
        public long elapsedMs { get; set; }
    }

    private static async Task<Outcome> ProbeAsync(string data, string songId)
    {
        var result = new Outcome { phase = "Prepare" };
        var elapsed = Stopwatch.StartNew();
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55)))
        {
            try
            {
                var resolver = typeof(MusicService).GetMethod("GetGequhaiPlayerResolutionAsync",
                    BindingFlags.Instance | BindingFlags.NonPublic, null,
                    new[] { typeof(MusicItem), typeof(CancellationToken) }, null);
                var playerRoute = typeof(PreviewResolution).GetProperty("GequhaiPlayer",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                if (resolver == null || playerRoute == null) throw new MissingMemberException();
                using (var service = new MusicService(data))
                {
                    var song = new MusicItem {
                        ProviderId = "gequhai", SourceId = songId, Artist = "Beyond",
                        Title = songId == "478" ? "光辉岁月" : "喜欢你",
                        SourcePage = "https://www.gequhai.com/play/" + songId
                    };
                    result.phase = "ResolvePlayer";
                    var task = (Task<PreviewResolution>)resolver.Invoke(service, new object[] { song, timeout.Token });
                    PreviewResolution resolution = await task.ConfigureAwait(false);
                    result.sourceResolvedMs = elapsed.ElapsedMilliseconds;
                    result.circleRoute = (bool)playerRoute.GetValue(resolution, null);
                    Uri address;
                    if (!result.circleRoute || resolution.WasCached ||
                        !Uri.TryCreate(resolution.Url, UriKind.Absolute, out address) ||
                        address.Scheme != Uri.UriSchemeHttps)
                    {
                        result.phase = "ValidatePlayerResolution";
                        throw new InvalidDataException();
                    }
                    result.phase = "OpenAudio";
                    var audioOpen = Stopwatch.StartNew();
                    try
                    {
                        using (AudioResponse response = await AudioSources.OpenResolvedAsync(resolution, timeout.Token).ConfigureAwait(false))
                        {
                            result.mimeType = response.MimeType;
                            result.declaredLength = response.Length;
                            result.validatedAudioMs = elapsed.ElapsedMilliseconds;
                        }
                    }
                    finally { result.audioOpenElapsedMs = audioOpen.ElapsedMilliseconds; }
                    result.phase = "ValidatedAudio";
                }
            }
            catch (Exception exception)
            {
                var error = exception as TargetInvocationException;
                Exception failure = error != null && error.InnerException != null ? error.InnerException : exception;
                result.errorType = failure.GetType().Name;
                if (failure is InvalidDataException)
                    result.rejectedDetectedMime = KnownDetectedAudioMime(failure.Data["DetectedAudioMime"] as string);
                if (failure.GetType().FullName == "YrtMusic.AudioTransportException")
                {
                    result.transportPhase = ReadTransportCode(failure, "Phase");
                    result.transportCause = ReadTransportCode(failure, "Cause");
                }
                var http = failure as AudioSourceHttpException;
                if (http != null) result.httpStatus = http.StatusCode;
                var attention = failure as GequhaiSiteAttentionException;
                if (attention != null)
                {
                    result.siteAttention = attention.Kind.ToString();
                    result.reportedWaitSeconds = attention.ReportedWaitSeconds;
                }
            }
        }
        result.elapsedMs = elapsed.ElapsedMilliseconds;
        return result;
    }

    private static string KnownDetectedAudioMime(string value)
    {
        switch (value)
        {
            case "audio/mpeg":
            case "audio/aac":
            case "audio/wav":
            case "audio/mp4":
            case "audio/ogg":
            case "audio/flac":
                return value;
            default:
                return null;
        }
    }

    private static string ReadTransportCode(Exception failure, string member)
    {
        var property = failure.GetType().GetProperty(member, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        var code = property == null ? null : property.GetValue(failure, null) as string;
        if (String.IsNullOrEmpty(code) || code.Length > 64) return null;
        foreach (char ch in code)
            if (ch < 'A' || ch > 'Z' && ch < 'a' || ch > 'z') return null;
        return code;
    }

    private static string Hash(string path)
    {
        using (var input = File.OpenRead(path))
        using (var digest = SHA256.Create())
            return BitConverter.ToString(digest.ComputeHash(input)).Replace("-", "");
    }

    private static int Main(string[] args)
    {
        if (args.Length != 2 || (args[1] != "478" && args[1] != "480")) return 2;
        string output = Path.GetFullPath(args[0]);
        string songId = args[1];
        string data = Path.Combine(output, "Data");
        Directory.CreateDirectory(data);
        string executable = typeof(MusicService).Assembly.Location;
        string before = Hash(executable);
        Outcome outcome = ProbeAsync(data, songId).GetAwaiter().GetResult();
        string after = Hash(executable);
        bool passed = before == after && outcome.phase == "ValidatedAudio" && outcome.errorType == null;
        var report = new {
            schemaVersion = 3, passed,
            applicationVersion = typeof(MusicService).Assembly.GetName().Version.ToString(),
            applicationSha256 = before, applicationSha256After = after,
            source = "https://www.gequhai.com/play/" + songId,
            executionScope = "ActualWindowsHost",
            historicalStandardMp3Length = songId == "478" ? (long?)4845204 : null,
            outcome,
            scope = "One fresh public player resolution and one audio open through the application. The opener validates the header. No further read, full playback, download or cache write."
        };
        File.WriteAllText(Path.Combine(output, "GequhaiResolverSmoke.json"), new JavaScriptSerializer().Serialize(report));
        Console.WriteLine("GequhaiResolverSmoke: " + outcome.phase + " / " + (outcome.errorType ?? "recognized audio") +
            (outcome.transportPhase == null ? "" : " / " + outcome.transportPhase + " / " + outcome.transportCause) +
            (outcome.rejectedDetectedMime == null ? "" : " / rejected " + outcome.rejectedDetectedMime) +
            (outcome.audioOpenElapsedMs.HasValue ? " / audio open " + outcome.audioOpenElapsedMs.Value + " ms" : ""));
        return passed ? 0 : 1;
    }
}
