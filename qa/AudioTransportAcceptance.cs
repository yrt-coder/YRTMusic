// YRT-GPT. Exercises the signed application's audio transport against owned loopback responses.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using YrtMusic;

[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]

internal static class AudioTransportAcceptance
{
    private static readonly MethodInfo LoopbackOpen = typeof(AudioSources).GetMethod("OpenAsync",
        BindingFlags.Static | BindingFlags.NonPublic, null,
        new[] { typeof(string), typeof(CancellationToken), typeof(bool),
            typeof(Func<string, CancellationToken, Task<IPAddress[]>>), typeof(Func<Uri, Uri>),
            typeof(IDictionary<string, string>), typeof(long?), typeof(bool), typeof(bool) }, null);
    private static readonly List<object> Checks = new List<object>();
    private static bool passed = true;

    private static async Task AcceptedPlayerAudio(string label, byte[] fixture, string mimeType)
    {
        using (var listener = new OwnedListener())
        {
            string length = fixture.Length.ToString(CultureInfo.InvariantCulture);
            Task sent = listener.RespondAsync("HTTP/1.1 200 OK\r\nContent-Type: application/octet-stream\r\nContent-Length: " +
                length + "\r\nConnection: close\r\n\r\n", fixture, 0);
            using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
            using (AudioResponse response = await Open(listener.Address, deadline.Token, true).ConfigureAwait(false))
            using (var body = new MemoryStream())
            {
                await response.Stream.CopyToAsync(body, 8192, deadline.Token).ConfigureAwait(false);
                Check(label, response.MimeType == mimeType && response.Length == fixture.Length && body.ToArray().SequenceEqual(fixture),
                    new { mime = response.MimeType, declaredBytes = response.Length, actualBytes = body.Length });
            }
            await sent.ConfigureAwait(false);
        }
    }

    private static async Task Run(byte[] fixture, byte[] m4a, byte[] wav)
    {
        await AcceptedPlayerAudio("The gequhai player accepts signature-verified ADTS AAC", fixture, "audio/aac").ConfigureAwait(false);
        await AcceptedPlayerAudio("The gequhai player accepts signature-verified AAC in MP4", m4a, "audio/mp4").ConfigureAwait(false);

        using (var listener = new OwnedListener())
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5)))
        {
            // The fixture URL and declared MIME both say AAC. The decoded prefix
            // must still reject an unsupported format in the gequhai player path.
            Task sent = listener.RespondAsync("HTTP/1.1 200 OK\r\nContent-Type: audio/aac\r\nContent-Length: " +
                wav.Length.ToString(CultureInfo.InvariantCulture) + "\r\nConnection: close\r\n\r\n", wav, 0);
            string detected = null;
            try { using (await Open(listener.Address, deadline.Token, true).ConfigureAwait(false)) { } }
            catch (InvalidDataException error) { detected = error.Data["DetectedAudioMime"] as string; }
            Check("The gequhai player rejects WAV even when the declared MIME and path say AAC",
                detected == "audio/wav", new { detectedMime = detected });
            await sent.ConfigureAwait(false);
        }

        await Failure("Premature EOF before headers has a safe phase and cause", true, "", null, 0,
            "ReadAudioHeaders", "UnexpectedEof").ConfigureAwait(false);
        await Failure("Truncated AAC prefix is distinguished from header EOF", true,
            "HTTP/1.1 200 OK\r\nContent-Type: audio/aac\r\nContent-Length: " + fixture.Length +
            "\r\nConnection: close\r\n\r\n", fixture.Take(7).ToArray(), 0, "ReadAudioPrefix", "UnexpectedEof").ConfigureAwait(false);
        await Failure("A server that accepts TCP but sends no response has a typed header timeout", true,
            "", null, 22000, "ReadAudioHeaders", "Timeout").ConfigureAwait(false);
        await Failure("Explicit HTTP 429 stays distinguishable from a connection or response timeout", false,
            "HTTP/1.1 429 Too Many Requests\r\nContent-Length: 0\r\nRetry-After: 5\r\nConnection: close\r\n\r\n",
            null, 0, null, null).ConfigureAwait(false);
    }

    private static async Task Failure(string label, bool phaseExpected, string headers, byte[] payload, int holdMs, string phase, string cause)
    {
        using (var listener = new OwnedListener())
        using (var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(27)))
        {
            Task sent = listener.RespondAsync(headers, payload, holdMs);
            var timer = Stopwatch.StartNew();
            Exception failure = null;
            try
            {
                using (await Open(listener.Address, deadline.Token).ConfigureAwait(false)) { }
            }
            catch (Exception error) { failure = error; }
            long elapsed = timer.ElapsedMilliseconds;
            string reportedPhase = SafeCode(failure, "Phase"), reportedCause = SafeCode(failure, "Cause");
            var http = failure as AudioSourceHttpException;
            bool expected = phaseExpected
                ? failure != null && failure.GetType().FullName == "YrtMusic.AudioTransportException" && phase == reportedPhase && cause == reportedCause
                : http != null && http.StatusCode == 429 && reportedPhase == null && reportedCause == null;
            if (holdMs > 0) expected &= elapsed >= 19000 && elapsed < 24000;
            bool privateDataExcluded = failure != null &&
                !failure.Message.Contains("127.0.0.1") && !failure.Message.Contains("local-fixture-marker");
            Check(label, expected && privateDataExcluded,
                new { errorType = failure == null ? null : failure.GetType().Name, phase = reportedPhase, cause = reportedCause,
                    status = http == null ? (int?)null : http.StatusCode, elapsedMs = elapsed, privateDataExcluded });
            await sent.ConfigureAwait(false);
        }
    }

    private static string SafeCode(Exception error, string name)
    {
        if (error == null || error.GetType().FullName != "YrtMusic.AudioTransportException") return null;
        PropertyInfo property = error.GetType().GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);
        var value = property == null ? null : property.GetValue(error, null) as string;
        return value != null && value.Length <= 64 && value.All(ch => ch >= 'A' && ch <= 'Z' || ch >= 'a' && ch <= 'z') ? value : null;
    }

    private static Task<AudioResponse> Open(string url, CancellationToken token, bool gequhaiPlayer = false)
    {
        if (LoopbackOpen == null) throw new MissingMethodException("The compiled loopback fixture transport was not found.");
        return (Task<AudioResponse>)LoopbackOpen.Invoke(null, new object[] { url, token, true, null, null, null, null, false, gequhaiPlayer });
    }

    private static void Check(string name, bool ok, object detail)
    {
        Checks.Add(new { name, passed = ok, detail });
        passed &= ok;
    }

    private static string Hash(string path)
    {
        using (var input = File.OpenRead(path))
        using (var digest = SHA256.Create())
            return BitConverter.ToString(digest.ComputeHash(input)).Replace("-", "");
    }

    private static int Main(string[] args)
    {
        if (args.Length != 4) return 2;
        string executable = typeof(AudioSources).Assembly.Location;
        string hash = Hash(executable), output = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(output);
        string error = null;
        try
        {
            byte[] audio = File.ReadAllBytes(args[1]);
            if (audio.Length < 32 || audio.Length > 2 * 1024 * 1024 ||
                audio[0] != 0xff || (audio[1] & 0xf6) != 0xf0)
                throw new InvalidDataException("An owned ADTS AAC tone less than 2 MiB is required.");
            byte[] m4a = File.ReadAllBytes(args[2]), wav = File.ReadAllBytes(args[3]);
            if (m4a.Length < 32 || m4a.Length > 2 * 1024 * 1024 || Encoding.ASCII.GetString(m4a, 4, 4) != "ftyp" ||
                wav.Length < 32 || wav.Length > 2 * 1024 * 1024 || Encoding.ASCII.GetString(wav, 0, 4) != "RIFF" ||
                Encoding.ASCII.GetString(wav, 8, 4) != "WAVE")
                throw new InvalidDataException("Owned M4A and WAV tones less than 2 MiB are required.");
            Run(audio, m4a, wav).GetAwaiter().GetResult();
        }
        catch (Exception failure) { error = failure.GetType().Name; passed = false; }
        string after = Hash(executable);
        passed &= hash == after;
        var report = new {
            schemaVersion = 1, passed, applicationSha256 = hash, applicationSha256After = after,
            applicationVersion = typeof(AudioSources).Assembly.GetName().Version.ToString(), executionScope = "WindowsHostOffscreen",
            fixtureOnly = true, actualNetwork = false, productionSourceCompiledIntoHarness = false, error, checks = Checks,
            scope = "Owned ADTS AAC, M4A and WAV exercised the app transport and gequhai player validation against a local loopback fixture."
        };
        File.WriteAllText(Path.Combine(output, "AudioTransportAcceptance.json"), new JavaScriptSerializer().Serialize(report));
        Console.WriteLine("Audio transport: " + Checks.Count + " checks; passed: " + passed);
        return passed ? 0 : 1;
    }

    private sealed class OwnedListener : IDisposable
    {
        private readonly TcpListener server = new TcpListener(IPAddress.Loopback, 0);
        internal OwnedListener() { server.Start(); }
        internal string Address { get { return "http://127.0.0.1:" + ((IPEndPoint)server.LocalEndpoint).Port + "/tone.aac?proof=local-fixture-marker"; } }

        internal async Task RespondAsync(string header, byte[] body, int holdMs)
        {
            using (TcpClient connection = await server.AcceptTcpClientAsync().ConfigureAwait(false))
            using (NetworkStream stream = connection.GetStream())
            {
                int matched = 0, used = 0;
                byte[] read = new byte[1], terminator = { 13, 10, 13, 10 };
                while (matched < terminator.Length && used < 8192 && await stream.ReadAsync(read, 0, 1).ConfigureAwait(false) != 0)
                {
                    matched = read[0] == terminator[matched] ? matched + 1 : read[0] == terminator[0] ? 1 : 0;
                    used++;
                }
                if (matched != terminator.Length) throw new InvalidDataException("Unterminated local fixture request.");
                if (holdMs > 0) await Task.Delay(holdMs).ConfigureAwait(false);
                byte[] prefix = Encoding.ASCII.GetBytes(header);
                if (prefix.Length > 0) await stream.WriteAsync(prefix, 0, prefix.Length).ConfigureAwait(false);
                if (body != null) await stream.WriteAsync(body, 0, body.Length).ConfigureAwait(false);
            }
        }

        public void Dispose() { server.Stop(); }
    }
}

