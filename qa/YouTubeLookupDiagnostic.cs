// YRT-GPT. Compare the actual signed app's worker output without persisting provider URLs.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Runtime.Serialization.Json;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Xml;
using YrtMusic;

internal static class YouTubeLookupDiagnostic
{
    private const string Sample = "https://www.youtube.com/watch?v=SkVqJ1SGeL0";
    private const string VideoId = "SkVqJ1SGeL0";
    private const string Selector = "bestaudio[ext=m4a][protocol=https]/bestaudio[ext=m4a]";

    private static string Hash(string file)
    {
        using (var sha = SHA256.Create())
        using (Stream stream = File.OpenRead(file))
            return BitConverter.ToString(sha.ComputeHash(stream)).Replace("-", "");
    }

    private static string Category(Exception error)
    {
        string message = error.Message.ToLowerInvariant();
        if (message.Contains("recursion") || message.Contains("depth")) return "Depth";
        if (message.Contains("maxjsonlength") || message.Contains("maximum length")) return "Length";
        if (message.Contains("illegal characters in path")) return "IllegalPath";
        if (message.Contains("invalid primitive")) return "Primitive";
        if (message.Contains("invalid object passed")) return "ObjectSyntax";
        if (message.Contains("invalid array")) return "ArraySyntax";
        if (message.Contains("unexpected end") || message.Contains("unexpected eof")) return "UnexpectedEnd";
        if (message.Contains("type resolver") || message.Contains("__type")) return "TypeMetadata";
        return "Other";
    }

    private static bool Same(object entry, string expected)
    { return String.Equals(entry as string, expected, StringComparison.Ordinal); }

    private static object Inspect(string line)
    {
        string trimmed = line.Trim();
        var entry = new Dictionary<string, object>();
        entry["characters"] = line.Length;
        entry["startsObject"] = trimmed.StartsWith("{", StringComparison.Ordinal);
        entry["endsObject"] = trimmed.EndsWith("}", StringComparison.Ordinal);
        entry["empty"] = trimmed.Length == 0;
        entry["hasBom"] = line.Length > 0 && line[0] == '\ufeff';
        entry["sha256"] = null;
        using (var sha = SHA256.Create())
            entry["sha256"] = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(line))).Replace("-", "");
        try
        {
            var serializer = new JavaScriptSerializer { MaxJsonLength = 8 * 1024 * 1024, RecursionLimit = 48 };
            var parsed = serializer.DeserializeObject(line) as Dictionary<string, object>;
            entry["dotNetObject"] = parsed != null;
            if (parsed != null)
            {
                object id, ext, codec;
                entry["sampleIdMatches"] = parsed.TryGetValue("id", out id) && Same(id, VideoId);
                entry["selectedM4a"] = parsed.TryGetValue("ext", out ext) && Same(ext, "m4a");
                entry["audioOnly"] = parsed.TryGetValue("vcodec", out codec) && Same(codec, "none");
                entry["containsFormats"] = parsed.ContainsKey("formats");
                entry["containsRequestedFormats"] = parsed.ContainsKey("requested_formats");
            }
        }
        catch (Exception error)
        {
            entry["dotNetObject"] = false;
            entry["serializerException"] = error.GetType().Name;
            entry["serializerCategory"] = Category(error);
        }

        try
        {
            using (XmlDictionaryReader other = JsonReaderWriterFactory.CreateJsonReader(Encoding.UTF8.GetBytes(line),
                new XmlDictionaryReaderQuotas { MaxDepth = 128, MaxStringContentLength = 8 * 1024 * 1024, MaxArrayLength = 8 * 1024 * 1024 }))
            {
                if (other.MoveToContent() == XmlNodeType.Element)
                {
                    entry["independentRootKind"] = other.GetAttribute("type");
                    while (other.Read()) { }
                    entry["independentAccepted"] = true;
                }
            }
        }
        catch (Exception error)
        {
            entry["independentAccepted"] = false;
            entry["independentException"] = error.GetType().Name;
            entry["independentCategory"] = Category(error);
            var xml = error as XmlException;
            if (xml != null) entry["independentColumn"] = xml.LinePosition;
        }
        return entry;
    }

    private static async Task<object> Probe(YouTubeClient client, bool selectedFormat, CancellationToken token)
    {
        var lines = new List<object>();
        var arguments = new List<string> { "--no-playlist", "--ignore-no-formats-error", "--dump-single-json" };
        if (selectedFormat) arguments.AddRange(new[] { "-f", Selector });
        arguments.Add(Sample);
        var clock = Stopwatch.StartNew();
        string code = null;
        string exception = null;
        try
        {
            MethodInfo invoke = typeof(YouTubeClient).GetMethod("InvokeAsync", BindingFlags.Instance | BindingFlags.NonPublic);
            var task = (Task)invoke.Invoke(client, new object[] { arguments, true, 60000, 32 * 1024 * 1024,
                8 * 1024 * 1024, token, (Action<string>)(line => lines.Add(Inspect(line))), false });
            await task.ConfigureAwait(false);
        }
        catch (Exception failure)
        {
            Exception root = failure.GetBaseException();
            var typed = root as YouTubeSourceException;
            code = typed == null ? null : typed.Code;
            exception = root.GetType().Name;
        }
        return new { mode = selectedFormat ? "r9ForcedM4a" : "r8OriginalLookup", workerCode = code,
            workerException = exception, elapsedMs = clock.ElapsedMilliseconds, lines };
    }

    private static async Task<object> ProbePlayback(YouTubeClient client, CancellationToken token)
    {
        var evidence = new Dictionary<string, object>();
        string phase = "Lookup";
        try
        {
            var items = await client.SearchAsync(Sample, 1, token).ConfigureAwait(false);
            evidence["results"] = items.Count;
            phase = "ResolveAsCatalogItem";
            var item = new MusicItem { ProviderId = "youtube", SourceId = VideoId, SourcePage = Sample };
            client.Invalidate(item);
            var descriptor = await client.ResolveAsync(item, token).ConfigureAwait(false);
            phase = "MediaNetworkPolicy";
            var media = new Uri(descriptor.Url);
            var target = new Uri("https://www.youtube.com/");
            var proxy = WebRequest.GetSystemWebProxy();
            evidence["usesSystemProxyForMetadata"] = proxy != null && proxy.GetProxy(target) != target;
            evidence["usesSystemProxyForMedia"] = proxy != null && proxy.GetProxy(media) != media;
            evidence["mediaUsesSyntheticDns"] = Dns.GetHostAddresses(media.IdnHost).Any(a => a.GetAddressBytes()[0] == 198 && (a.GetAddressBytes()[1] == 18 || a.GetAddressBytes()[1] == 19));
            phase = "OpenMedia";
            var resolution = new PreviewResolution();
            typeof(PreviewResolution).GetProperty("Url").SetValue(resolution, media.AbsoluteUri, null);
            typeof(PreviewResolution).GetProperty("YouTube").SetValue(resolution, descriptor, null);
            using (var response = await AudioSources.OpenResolvedAsync(resolution, token).ConfigureAwait(false))
            {
                evidence["mime"] = response.MimeType;
                evidence["expectedBytes"] = response.Length;
                phase = "TransferMedia";
                byte[] buffer = new byte[65536];
                long received = 0;
                for (int read; (read = await response.Stream.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) != 0;)
                    received += read;
                evidence["receivedBytes"] = received;
            }
            phase = "Complete";
        }
        catch (Exception error)
        {
            var source = error as YouTubeSourceException;
            var http = error as AudioSourceHttpException;
            evidence["exception"] = error.GetType().Name;
            evidence["workerCode"] = source == null ? null : source.Code;
            evidence["statusCode"] = http == null ? (int?)null : http.StatusCode;
            foreach (string propertyName in new[] { "Phase", "Cause" })
            {
                var property = error.GetType().GetProperty(propertyName, BindingFlags.Instance | BindingFlags.NonPublic);
                if (property != null) evidence[propertyName] = property.GetValue(error, null);
            }
        }
        evidence["phase"] = phase;
        return evidence;
    }

    private static int Main(string[] args)
    {
        string application = typeof(YouTubeClient).Assembly.Location;
        string before = Hash(application);
        string componentPath = Path.Combine(Path.GetDirectoryName(application), "Components", "YouTube");
        var serializer = new JavaScriptSerializer();
        using (var client = new YouTubeClient(componentPath))
        using (var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(185)))
        {
            object baseline = Probe(client, false, timeout.Token).GetAwaiter().GetResult();
            object optimized = Probe(client, true, timeout.Token).GetAwaiter().GetResult();
            object playback = ProbePlayback(client, timeout.Token).GetAwaiter().GetResult();
            string after = Hash(application);
            File.WriteAllText(Path.Combine(args[0], "YouTubeLookupDiagnostic.json"), serializer.Serialize(new {
                schemaVersion = 1, applicationSha256 = before, applicationSha256After = after,
                actualNetwork = true, sample = Sample, baseline, optimized, playback,
                scope = "Metadata and one stream using the pinned worker and normal connection. Only structure, transfer counts and error classifications retained."
            }), new UTF8Encoding(false));
            return before == after ? 0 : 1;
        }
    }
}
