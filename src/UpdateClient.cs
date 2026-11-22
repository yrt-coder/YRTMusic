// YRT-GPT. Explicit, read-only stable-release checks for this public repository.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace YrtMusic
{
    internal enum UpdateCheckStatus
    {
        UpdateAvailable,
        UpToDate,
        LocalAhead,
        NoStableRelease,
        NetworkError,
        InvalidResponse
    }

    internal sealed class StableReleaseInfo
    {
        public string Tag { get; internal set; }
        public string NormalizedVersion { get; internal set; }
        public string Title { get; internal set; }
        public DateTimeOffset? PublishedAtUtc { get; internal set; }
        public string PublishedDateShanghai { get; internal set; }
        public Uri ReleasePageUri { get; internal set; }
    }

    internal sealed class UpdateCheckResult
    {
        public UpdateCheckStatus Status { get; internal set; }
        public string CurrentVersion { get; internal set; }
        public string CurrentFormalDate { get; internal set; }
        public StableReleaseInfo StableRelease { get; internal set; }
        public string ErrorCode { get; internal set; }
        public int? HttpStatusCode { get; internal set; }
        public DateTimeOffset? RetryAfterUtc { get; internal set; }
    }

    // The internal seam supplies owned offline fixtures, never a configurable URL.
    internal sealed class UpdateTransportResponse
    {
        public int StatusCode { get; set; }
        public string Body { get; set; }
        public DateTimeOffset? RetryAfterUtc { get; set; }
    }

    internal sealed class UpdateClient
    {
        internal const int MaximumResponseBytes = 1024 * 1024;
        internal const int TimeoutMilliseconds = 20000;
        internal const string LatestReleaseApi = "https://api.github.com/repos/yrt-coder/YRTMusic/releases/latest";
        private readonly Func<CancellationToken, Task<UpdateTransportResponse>> transport;
        private static readonly Encoding StrictUtf8 = new UTF8Encoding(false, true);

        internal UpdateClient() : this(ReadLatestAsync) { }

        internal UpdateClient(Func<CancellationToken, Task<UpdateTransportResponse>> offlineTransport)
        {
            if (offlineTransport == null) throw new ArgumentNullException("offlineTransport");
            transport = offlineTransport;
        }

        internal async Task<UpdateCheckResult> CheckStableAsync(string currentVersion, string currentReleaseTag,
            string trustedCurrentFormalDate, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Version version;
            if (!TryParseVersion(currentVersion, out version)) throw new ArgumentException("A numeric application version is required.", "currentVersion");
            string formalDate = ValidateFormalDate(trustedCurrentFormalDate);
            using (var timeout = new CancellationTokenSource())
            using (var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeout.Token))
            {
                timeout.CancelAfter(TimeoutMilliseconds);
                try
                {
                    Task<UpdateTransportResponse> pending = transport(linked.Token);
                    if (pending == null) return Failure(version, formalDate, UpdateCheckStatus.InvalidResponse, "InvalidTransport", null, null);
                    Task finished = await Task.WhenAny(pending, Task.Delay(Timeout.Infinite, linked.Token)).ConfigureAwait(false);
                    if (finished != pending)
                    {
                        ObserveAbandoned(pending);
                        cancellationToken.ThrowIfCancellationRequested();
                        return Failure(version, formalDate, UpdateCheckStatus.NetworkError, "Timeout", null, null);
                    }
                    UpdateTransportResponse response = await pending.ConfigureAwait(false);
                    cancellationToken.ThrowIfCancellationRequested();
                    return ParseResponse(response, version, currentReleaseTag, formalDate);
                }
                catch (OperationCanceledException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return Failure(version, formalDate, UpdateCheckStatus.NetworkError, "Timeout", null, null);
                }
                catch (WebException error)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return Failure(version, formalDate, UpdateCheckStatus.NetworkError,
                        timeout.IsCancellationRequested || error.Status == WebExceptionStatus.Timeout ? "Timeout" : "ConnectionFailed", null, null);
                }
                catch (InvalidDataException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return Failure(version, formalDate, UpdateCheckStatus.InvalidResponse, "ResponseTooLargeOrInvalid", null, null);
                }
                catch (IOException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return Failure(version, formalDate, UpdateCheckStatus.NetworkError, timeout.IsCancellationRequested ? "Timeout" : "ConnectionFailed", null, null);
                }
                catch (TimeoutException)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return Failure(version, formalDate, UpdateCheckStatus.NetworkError, "Timeout", null, null);
                }
            }
        }

        internal static bool TryParseVersion(string text, out Version version)
        {
            version = null;
            if (String.IsNullOrEmpty(text) || text.Length > 64) return false;
            if (text[0] == 'v' || text[0] == 'V') text = text.Substring(1);
            string[] parts = text.Split('.');
            if (parts.Length < 2 || parts.Length > 4) return false;
            int[] values = new int[4];
            for (int index = 0; index < parts.Length; index++)
            {
                if (parts[index].Length == 0) return false;
                foreach (char value in parts[index]) if (value < '0' || value > '9') return false;
                if (!Int32.TryParse(parts[index], NumberStyles.None, CultureInfo.InvariantCulture, out values[index])) return false;
            }
            version = new Version(values[0], values[1], values[2], values[3]);
            return true;
        }

        internal static bool TryValidateReleasePage(string text, string expectedTag, out Uri uri)
        {
            uri = null;
            if (String.IsNullOrEmpty(text) || text.Length > 512 || text.IndexOf('\\') >= 0 || text.IndexOf('%') >= 0) return false;
            // Numeric version tags need no escaping; reject ambiguous traversal before Uri normalizes it.
            if (text.IndexOf("/./", StringComparison.Ordinal) >= 0 || text.IndexOf("/../", StringComparison.Ordinal) >= 0) return false;
            Uri parsed;
            if (!Uri.TryCreate(text, UriKind.Absolute, out parsed) || parsed.Scheme != Uri.UriSchemeHttps ||
                !String.Equals(parsed.Host, "github.com", StringComparison.OrdinalIgnoreCase) || !parsed.IsDefaultPort ||
                parsed.UserInfo.Length != 0 || parsed.Query.Length != 0 || parsed.Fragment.Length != 0) return false;
            const string prefix = "/yrt-coder/YRTMusic/releases/tag/";
            if (!parsed.AbsolutePath.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) ||
                !String.Equals(parsed.AbsolutePath.Substring(prefix.Length), expectedTag, StringComparison.Ordinal)) return false;
            Version ignored;
            if (!TryParseVersion(expectedTag, out ignored)) return false;
            uri = parsed;
            return true;
        }

        private static UpdateCheckResult ParseResponse(UpdateTransportResponse response, Version currentVersion,
            string currentReleaseTag, string formalDate)
        {
            if (response == null) return Failure(currentVersion, formalDate, UpdateCheckStatus.InvalidResponse, "EmptyResponse", null, null);
            if (response.StatusCode == 404) return Failure(currentVersion, formalDate, UpdateCheckStatus.NoStableRelease, "NoStableRelease", 404, null);
            if (response.StatusCode != 200)
                return Failure(currentVersion, formalDate, UpdateCheckStatus.NetworkError,
                    response.StatusCode == 403 || response.StatusCode == 429 ? "RateLimitedOrDenied" : "HttpError", response.StatusCode, response.RetryAfterUtc);
            Dictionary<string, object> release;
            try
            {
                if (String.IsNullOrWhiteSpace(response.Body) || StrictUtf8.GetByteCount(response.Body) > MaximumResponseBytes)
                    return Failure(currentVersion, formalDate, UpdateCheckStatus.InvalidResponse, "ResponseTooLargeOrInvalid", 200, null);
                release = new JavaScriptSerializer { MaxJsonLength = MaximumResponseBytes, RecursionLimit = 32 }.DeserializeObject(response.Body) as Dictionary<string, object>;
            }
            catch (ArgumentException) { return Failure(currentVersion, formalDate, UpdateCheckStatus.InvalidResponse, "MalformedJson", 200, null); }
            catch (InvalidOperationException) { return Failure(currentVersion, formalDate, UpdateCheckStatus.InvalidResponse, "MalformedJson", 200, null); }
            if (release == null) return Failure(currentVersion, formalDate, UpdateCheckStatus.InvalidResponse, "MalformedJson", 200, null);
            object rawDraft, rawPrerelease;
            if (!release.TryGetValue("draft", out rawDraft) || !(rawDraft is bool) ||
                !release.TryGetValue("prerelease", out rawPrerelease) || !(rawPrerelease is bool))
                return Failure(currentVersion, formalDate, UpdateCheckStatus.InvalidResponse, "MissingReleaseFlags", 200, null);
            if ((bool)rawDraft || (bool)rawPrerelease)
                return Failure(currentVersion, formalDate, UpdateCheckStatus.NoStableRelease, "NonStableReleaseExcluded", 200, null);
            string tag = Text(release, "tag_name");
            Version remoteVersion;
            Uri page;
            if (!TryParseVersion(tag, out remoteVersion)) return Failure(currentVersion, formalDate, UpdateCheckStatus.InvalidResponse, "InvalidVersionTag", 200, null);
            if (!TryValidateReleasePage(Text(release, "html_url"), tag, out page))
                return Failure(currentVersion, formalDate, UpdateCheckStatus.InvalidResponse, "InvalidReleasePage", 200, null);
            DateTimeOffset? published = null;
            object rawDate;
            if (release.TryGetValue("published_at", out rawDate) && rawDate != null)
            {
                DateTimeOffset date;
                if (!(rawDate is string) || !DateTimeOffset.TryParseExact((string)rawDate,
                    new[] { "yyyy-MM-dd'T'HH:mm:ss'Z'", "yyyy-MM-dd'T'HH:mm:ss.FFFFFFF'Z'" }, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out date))
                    return Failure(currentVersion, formalDate, UpdateCheckStatus.InvalidResponse, "InvalidPublishedDate", 200, null);
                published = date;
            }
            string shanghaiDate = published.HasValue ? published.Value.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : null;
            int order = remoteVersion.CompareTo(currentVersion);
            // A different tag's publication date never becomes this build's formal date.
            if (published.HasValue && order == 0 && String.Equals(tag, currentReleaseTag, StringComparison.Ordinal)) formalDate = shanghaiDate;
            string title = Text(release, "name");
            if (String.IsNullOrWhiteSpace(title)) title = tag;
            if (title.Length > 512) title = title.Substring(0, 512);
            return new UpdateCheckResult
            {
                Status = order > 0 ? UpdateCheckStatus.UpdateAvailable : order == 0 ? UpdateCheckStatus.UpToDate : UpdateCheckStatus.LocalAhead,
                CurrentVersion = currentVersion.ToString(4), CurrentFormalDate = formalDate, HttpStatusCode = 200,
                StableRelease = new StableReleaseInfo { Tag = tag, NormalizedVersion = remoteVersion.ToString(4), Title = title,
                    PublishedAtUtc = published, PublishedDateShanghai = shanghaiDate, ReleasePageUri = page }
            };
        }

        private static string Text(Dictionary<string, object> values, string key)
        {
            object value;
            return values.TryGetValue(key, out value) ? value as string : null;
        }

        private static string ValidateFormalDate(string value)
        {
            if (String.IsNullOrEmpty(value)) return null;
            DateTime date;
            if (!DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
                throw new ArgumentException("A trusted formal date must use yyyy-MM-dd.", "trustedCurrentFormalDate");
            return value;
        }

        private static UpdateCheckResult Failure(Version version, string date, UpdateCheckStatus status, string code, int? httpStatus, DateTimeOffset? retryAfter)
        {
            return new UpdateCheckResult { Status = status, CurrentVersion = version.ToString(4), CurrentFormalDate = date,
                ErrorCode = code, HttpStatusCode = httpStatus, RetryAfterUtc = retryAfter };
        }

        private static void ObserveAbandoned(Task<UpdateTransportResponse> pending)
        {
            pending.ContinueWith(delegate(Task<UpdateTransportResponse> task) { var ignored = task.Exception; },
                CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private static async Task<UpdateTransportResponse> ReadLatestAsync(CancellationToken token)
        {
            Uri endpoint = new Uri(LatestReleaseApi);
            for (int redirect = 0; redirect <= 2; redirect++)
            {
                token.ThrowIfCancellationRequested();
                var request = (HttpWebRequest)WebRequest.Create(endpoint);
                request.Method = "GET";
                request.Accept = "application/vnd.github+json";
                request.UserAgent = "YRTMusic-UpdateCheck/" + ReleaseHistory.CurrentVersion + " (yrt-coder)";
                request.Headers["X-GitHub-Api-Version"] = "2026-03-10";
                request.Credentials = null;
                request.UseDefaultCredentials = false;
                request.AllowAutoRedirect = false;
                request.AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate;
                request.Timeout = TimeoutMilliseconds;
                request.ReadWriteTimeout = TimeoutMilliseconds;
                using (token.Register(delegate { request.Abort(); }))
                {
                    HttpWebResponse response;
                    try { response = (HttpWebResponse)await request.GetResponseAsync().ConfigureAwait(false); }
                    catch (WebException error)
                    {
                        token.ThrowIfCancellationRequested();
                        response = error.Response as HttpWebResponse;
                        if (response == null) throw;
                    }
                    using (response)
                    {
                        int status = (int)response.StatusCode;
                        if (status == 301 || status == 302 || status == 307 || status == 308)
                        {
                            Uri target;
                            if (redirect == 2 || !Uri.TryCreate(endpoint, response.Headers[HttpResponseHeader.Location], out target) ||
                                !String.Equals(target.AbsoluteUri, LatestReleaseApi, StringComparison.Ordinal))
                                throw new InvalidDataException("An unexpected update redirect was rejected.");
                            endpoint = target;
                            continue;
                        }
                        if (status != 200) return new UpdateTransportResponse { StatusCode = status, RetryAfterUtc = RetryDate(response) };
                        if (response.ContentLength > MaximumResponseBytes) throw new InvalidDataException("The update response exceeds the size limit.");
                        using (Stream stream = response.GetResponseStream())
                        using (var body = new MemoryStream())
                        {
                            if (stream == null) throw new InvalidDataException("The update response is empty.");
                            byte[] buffer = new byte[8192];
                            int count;
                            while ((count = await stream.ReadAsync(buffer, 0, buffer.Length, token).ConfigureAwait(false)) != 0)
                            {
                                if (body.Length + count > MaximumResponseBytes) throw new InvalidDataException("The update response exceeds the size limit.");
                                body.Write(buffer, 0, count);
                            }
                            token.ThrowIfCancellationRequested();
                            string text;
                            try { text = StrictUtf8.GetString(body.ToArray()); }
                            catch (DecoderFallbackException) { throw new InvalidDataException("The update response is not valid UTF-8."); }
                            return new UpdateTransportResponse { StatusCode = 200, Body = text };
                        }
                    }
                }
            }
            throw new InvalidDataException("The update redirect limit was reached.");
        }

        private static DateTimeOffset? RetryDate(HttpWebResponse response)
        {
            string retry = response.Headers["Retry-After"];
            long seconds;
            if (Int64.TryParse(retry, NumberStyles.None, CultureInfo.InvariantCulture, out seconds) && seconds >= 0 && seconds <= 86400)
                return DateTimeOffset.UtcNow.AddSeconds(seconds);
            DateTimeOffset date;
            if (DateTimeOffset.TryParse(retry, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out date)) return date;
            if (response.Headers["X-RateLimit-Remaining"] == "0" &&
                Int64.TryParse(response.Headers["X-RateLimit-Reset"], NumberStyles.None, CultureInfo.InvariantCulture, out seconds) && seconds >= 0 && seconds <= 253402300799)
                return new DateTimeOffset(1970, 1, 1, 0, 0, 0, TimeSpan.Zero).AddSeconds(seconds);
            return null;
        }
    }
}
