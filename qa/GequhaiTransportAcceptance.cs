using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using YrtMusic;

internal static class GequhaiTransportAcceptance
{
    private const string Home = "https://www.gequhai.com/";
    private const string ProtocolError = "net::ERR_HTTP2_PROTOCOL_ERROR";

    [STAThread]
    private static int Main(string[] args)
    {
        var classifier = typeof(MusicService).GetMethod("CanRetryGequhaiOverHttp11",
            BindingFlags.Static | BindingFlags.NonPublic);
        var checks = new Dictionary<string, bool>();
        if (classifier != null)
        {
            Func<string, string, bool, bool> retry = (url, error, http11) =>
                (bool)classifier.Invoke(null, new object[] { url, error, http11 });
            checks["canonical HTTPS homepage"] = retry(Home, ProtocolError, false);
            checks["canonical next result page"] = retry(Home + "search?s=Beyond&page=2", ProtocolError, false);
            checks["valid HTTPS alternate host"] = retry("https://gequhai.com/search?s=Beyond", ProtocolError, false);
            checks["no retry for playback"] = !retry(Home + "play/478", ProtocolError, false);
            checks["one switch per request"] = !retry(Home, ProtocolError, true);
            checks["no downgrade to plaintext"] = !retry("http://www.gequhai.com/", ProtocolError, false);
            checks["no alternate port"] = !retry("https://www.gequhai.com:8443/", ProtocolError, false);
            checks["no credentials in URL"] = !retry("https://someone@www.gequhai.com/", ProtocolError, false);
            checks["no other host"] = !retry("https://gequhai.com.example/", ProtocolError, false);
            checks["no generic or policy errors"] = new[] { "", "net::ERR_FAILED", "net::ERR_CONNECTION_RESET",
                "net::ERR_CERT_AUTHORITY_INVALID", "net::ERR_BLOCKED_BY_CLIENT", "net::ERR_HTTP_RESPONSE_CODE_FAILURE",
                "429", "403", "人机验证" }.All(error => !retry(Home, error, false));
            CheckRecovery(checks).GetAwaiter().GetResult();
            if (checks.Values.Any(passed => !passed)) throw new InvalidOperationException("The retry policy failed its checks.");
        }
        if (args.Length == 0)
        {
            Console.WriteLine(new JavaScriptSerializer().Serialize(checks));
            return checks.Count == 0 ? 1 : 0;
        }
        string evidence = Path.GetFullPath(args[0]);
        Directory.CreateDirectory(evidence);
        var clock = Stopwatch.StartNew();
        var serializer = new JavaScriptSerializer();
        SearchResult result;
        var transportLog = new List<string>();
        using (var service = new MusicService(Path.Combine(evidence, "profile")))
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45)))
        {
            service.Log += message => { if (message.Contains("HTTP/1.1")) transportLog.Add(message); };
            result = service.SearchAsync("Beyond", timeout.Token).GetAwaiter().GetResult();
        }
        bool? http11Host = null;
        string receipt = Path.Combine(evidence, "profile", "chrome-profile", "YrtBrowserHost.ready.json");
        if (File.Exists(receipt))
        {
            var host = serializer.Deserialize<Dictionary<string, object>>(File.ReadAllText(receipt));
            object flag;
            if (host.TryGetValue("http11", out flag) && flag is bool) http11Host = (bool)flag;
        }
        string json = serializer.Serialize(new
        {
            classifierChecks = checks,
            provider = "gequhai",
            query = "Beyond",
            elapsedMs = clock.ElapsedMilliseconds,
            items = result.Items.Count,
            visited = result.PagesVisited,
            discovered = result.PagesDiscovered,
            complete = result.IsComplete,
            cancelled = result.Cancelled,
            fromCache = result.IsCached,
            error = result.Error,
            retryCount = transportLog.Count,
            http11Host = http11Host,
            transportLog = transportLog
        });
        File.WriteAllText(Path.Combine(evidence, "GequhaiTransportAcceptance.json"), json);
        Console.WriteLine(json);
        return 0;
    }

    private static async Task CheckRecovery(IDictionary<string, bool> checks)
    {
        var recover = (Func<string, bool, bool, Func<bool, string, CancellationToken, Task>, CancellationToken, Task>)
            Delegate.CreateDelegate(typeof(Func<string, bool, bool, Func<bool, string, CancellationToken, Task>, CancellationToken, Task>),
                typeof(MusicService).GetMethod("NavigateGequhaiWithRecoveryAsync", BindingFlags.Static | BindingFlags.NonPublic));
        var navigation = typeof(MusicService).Assembly.GetType("YrtMusic.ChromeNavigationException").GetConstructor(
            BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(string), typeof(string) }, null);
        string target = Home + "search?s=Beyond";
        Func<string, Exception> fail = code => (Exception)navigation.Invoke(new object[] { code, target });
        const string empty = "net::ERR_EMPTY_RESPONSE";
        const string httpStatus = "net::ERR_HTTP_RESPONSE_CODE_FAILURE";
        var protocols = new List<bool>();
        var causes = new List<string>();
        await recover(target, true, false, (http11, cause, token) =>
        {
            protocols.Add(http11); causes.Add(cause);
            if (protocols.Count == 1) return Task.FromException(fail(ProtocolError));
            if (protocols.Count == 2) return Task.FromException(fail(empty));
            return Task.FromResult(0);
        }, CancellationToken.None);
        checks["protocol reset then empty response can recover"] = protocols.SequenceEqual(new[] { false, true, true }) &&
            causes.SequenceEqual(new[] { null, ProtocolError, empty });

        int attempts = 0;
        try
        {
            await recover(target, true, false, (http11, cause, token) =>
                Task.FromException(fail(++attempts == 1 ? ProtocolError : empty)), CancellationToken.None);
        }
        catch (InvalidOperationException error)
        {
            checks["persistent empty responses stop after two retries"] = attempts == 3 && error.Message.Contains(empty);
        }
        if (!checks.ContainsKey("persistent empty responses stop after two retries"))
            checks["persistent empty responses stop after two retries"] = false;

        attempts = 0;
        var policyError = fail(httpStatus);
        try
        {
            await recover(target, true, false, (http11, cause, token) =>
                Task.FromException(++attempts == 1 ? fail(ProtocolError) : policyError), CancellationToken.None);
        }
        catch (Exception error)
        {
            if (!ReferenceEquals(error, policyError)) throw;
            checks["HTTP status failure stops recovery"] = attempts == 2;
        }

        attempts = 0;
        using (var cancel = new CancellationTokenSource())
        {
            try
            {
                await recover(target, true, false, (http11, cause, token) =>
                {
                    attempts++;
                    cancel.Cancel();
                    return Task.FromException(fail(empty));
                }, cancel.Token);
            }
            catch (OperationCanceledException)
            { checks["cancellation stops before the reconnect"] = attempts == 1; }
        }
        foreach (string required in new[] { "HTTP status failure stops recovery", "cancellation stops before the reconnect" })
            if (!checks.ContainsKey(required)) checks[required] = false;
    }
}
