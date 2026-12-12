// YRT-GPT. Public audio transport respects the current system proxy without browser credentials.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    public sealed class AudioSourceHttpException : IOException
    {
        public int StatusCode { get; private set; }
        public AudioSourceHttpException(int statusCode) : base(statusCode == 407 ? "The system proxy requires authentication (HTTP 407). Configure its access in Windows." : "The audio source returned HTTP " + statusCode.ToString(CultureInfo.InvariantCulture) + ".") { StatusCode = statusCode; }
    }
    internal sealed class AudioSourceProxyRequiredException : InvalidOperationException
    {
        internal AudioSourceProxyRequiredException()
            : base(I18n.T("The audio hostname resolved to an address that requires a proxy, but Windows selected a direct connection. Check system proxy and DNS settings.")) { }
    }
    internal sealed class AudioTransportException : IOException
    {
        internal string Phase { get; private set; }
        internal string Cause { get; private set; }
        internal AudioTransportException(string phase, Exception failure) : base(I18n.T("The audio source could not be opened."))
        {
            Phase = phase;
            Cause = failure is TimeoutException ? "Timeout" : failure is EndOfStreamException ? "UnexpectedEof" :
                failure is SocketException ? ((SocketException)failure).SocketErrorCode.ToString() :
                failure is AuthenticationException ? "TlsAuthentication" : failure.GetType().Name;
        }
    }
    public sealed class PreviewResolution
    {
        public string Url { get; internal set; }
        public bool WasCached { get; internal set; }
        public YouTubeAudioDescriptor YouTube { get; internal set; }
        internal bool GequhaiPlayer { get; set; }
        internal bool GequhaiAudition { get; set; }
    }
    public static class AudioSources
    {
        public const long MaximumTrackBytes = 512L * 1024 * 1024;
        internal const int NetworkTimeoutMilliseconds = 20000;
        public static bool IsYouTube(MusicItem item) { string id; return item != null && TryYouTubeId(item.SourcePage, out id); }
        public static bool IsDirect(MusicItem item) { string id, normalized; return item != null && !IsYouTube(item) && !SearchCollector.TrySongUrl(item.SourcePage, out id, out normalized); }
        public static bool IsGequhai(MusicItem item) { string id, normalized; return item != null && SearchCollector.TrySongUrl(item.SourcePage, out id, out normalized); }
        public static string GetProviderLabel(MusicItem item) { return IsYouTube(item) ? "YouTube" : IsDirect(item) ? "Audio link" : "gequhai"; }
        public static bool TryYouTubeId(string value, out string id)
        {
            id = null; Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri) || uri.Scheme != "https" || !String.IsNullOrEmpty(uri.UserInfo) || !uri.IsDefaultPort) return false;
            string host = uri.IdnHost.ToLowerInvariant(), candidate = null;
            if (host == "youtu.be") candidate = uri.AbsolutePath.Trim('/');
            else if (host == "youtube.com" || host == "www.youtube.com" || host == "music.youtube.com")
            {
                if (uri.AbsolutePath == "/watch") { foreach (string part in uri.Query.TrimStart('?').Split('&')) if (part.StartsWith("v=", StringComparison.Ordinal)) { candidate = Uri.UnescapeDataString(part.Substring(2)); break; } }
                else if (uri.AbsolutePath.StartsWith("/shorts/", StringComparison.Ordinal) || uri.AbsolutePath.StartsWith("/embed/", StringComparison.Ordinal)) candidate = uri.AbsolutePath.Split('/').Last();
            }
            if (candidate == null || !System.Text.RegularExpressions.Regex.IsMatch(candidate, @"^[A-Za-z0-9_-]{11}$")) return false;
            id = candidate; return true;
        }
        public static AudioCacheIdentity Identity(MusicItem item)
        {
            if (item == null) throw new ArgumentNullException("item");
            string id, normalized;
            if (TryYouTubeId(item.SourcePage, out id)) return new AudioCacheIdentity("youtube", id, "aac-m4a-source-v1");
            // The legacy label is the stable song-cache key. Entry MIME identifies the
            // audio format, so existing verified MP3 files remain available after upgrade.
            if (SearchCollector.TrySongUrl(item.SourcePage, out id, out normalized)) return new AudioCacheIdentity("gequhai", id, "preview-mp3");
            Uri uri = PublicAudioUri(item.SourcePage);
            using (SHA256 hash = SHA256.Create()) return new AudioCacheIdentity("direct", BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(uri.AbsoluteUri))).Replace("-", ""), "original-audio");
        }
        public static MusicItem CreateDirectItem(string url, string title, string artist)
        {
            Uri uri = PublicAudioUri(url);
            if (String.IsNullOrWhiteSpace(title)) { title = Uri.UnescapeDataString(Path.GetFileNameWithoutExtension(uri.AbsolutePath)); if (String.IsNullOrWhiteSpace(title)) title = I18n.T("Audio link"); }
            return new MusicItem { Title = title, Artist = artist ?? "", SourcePage = uri.AbsoluteUri, State = "Ready", Detail = "", ProgressText = "" };
        }
        public static Uri PublicAudioUri(string value)
        {
            value = (value ?? "").Trim();
            if (value.Any(ch => ch < 32 || ch == 127)) throw new ArgumentException(I18n.T("Enter a public HTTP or HTTPS audio link."));
            Uri uri;
            if (!Uri.TryCreate(value, UriKind.Absolute, out uri) || (uri.Scheme != "http" && uri.Scheme != "https") || String.IsNullOrEmpty(uri.Host) || !String.IsNullOrEmpty(uri.UserInfo) || !String.IsNullOrEmpty(uri.Fragment)) throw new ArgumentException(I18n.T("Enter a public HTTP or HTTPS audio link."));
            string host = uri.IdnHost.ToLowerInvariant();
            if (host == "youtube.com" || host.EndsWith(".youtube.com") || host == "youtu.be" || host == "youtube-nocookie.com" || host.EndsWith(".youtube-nocookie.com")) throw new ArgumentException(I18n.T("Select YouTube to search or paste this video link."));
            return uri;
        }
        internal static bool PublicAddress(IPAddress address)
        {
            if (address == null) return false;
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            if (IPAddress.IsLoopback(address)) return false;
            byte[] b = address.GetAddressBytes();
            if (b.Length == 4) return b[0] != 0 && b[0] != 10 && b[0] != 127 && b[0] < 224 &&
                !(b[0] == 169 && b[1] == 254) && !(b[0] == 172 && b[1] >= 16 && b[1] <= 31) &&
                !(b[0] == 192 && (b[1] == 168 || b[1] == 0 || (b[1] == 88 && b[2] == 99))) &&
                !(b[0] == 100 && b[1] >= 64 && b[1] <= 127) && !(b[0] == 198 && (b[1] == 18 || b[1] == 19)) &&
                !(b[0] == 198 && b[1] == 51 && b[2] == 100) && !(b[0] == 203 && b[1] == 0 && b[2] == 113);
            if (b.Length != 16 || (b[0] & 0xe0) != 0x20 || (b[0] == 0x20 && b[1] == 0x02)) return false;
            if (b[0] == 0x20 && b[1] == 0x01 && ((b[2] == 0 && (b[3] == 0 || b[3] == 2 || (b[3] >= 0x10 && b[3] <= 0x2f))) || (b[2] == 0x0d && b[3] == 0xb8))) return false;
            return true;
        }
        public static Task<AudioResponse> OpenAsync(string url, CancellationToken token) { return OpenAsync(url, token, false); }
        public static Task<AudioResponse> OpenResolvedAsync(PreviewResolution source, CancellationToken token)
        {
            if (source == null) throw new ArgumentNullException("source");
            return OpenAsync(source.Url, token, false, null, null, source.YouTube == null ? null : source.YouTube.Headers,
                source.YouTube == null ? (long?)null : source.YouTube.Length ?? MaximumTrackBytes,
                source.YouTube != null && source.YouTube.Length.HasValue, source.GequhaiPlayer || source.GequhaiAudition);
        }
        internal static Task<AudioResponse> OpenAsync(string url, CancellationToken token, bool allowLoopbackFixture) { return OpenAsync(url, token, allowLoopbackFixture, null, null); }
        internal static async Task<AudioResponse> OpenAsync(string url, CancellationToken token, bool allowLoopbackFixture,
            Func<string, CancellationToken, Task<IPAddress[]>> addressResolver, Func<Uri, Uri> proxySelector)
        { return await OpenAsync(url, token, allowLoopbackFixture, addressResolver, proxySelector, null).ConfigureAwait(false); }
        private static async Task<AudioResponse> OpenAsync(string url, CancellationToken token, bool allowLoopbackFixture,
            Func<string, CancellationToken, Task<IPAddress[]>> addressResolver, Func<Uri, Uri> proxySelector, IDictionary<string, string> requestedHeaders, long? wholeAudioRangeLength = null, bool enforceWholeAudioLength = false, bool gequhaiPlayer = false)
        {
            Uri current = PublicAudioUri(url);
            bool youtubeMedia = wholeAudioRangeLength.HasValue && !allowLoopbackFixture;
            for (int redirect = 0; redirect < 6; redirect++)
            {
                token.ThrowIfCancellationRequested(); AudioConnection connection = null;
                string phase = "ResolveAddress";
                try
                {
                    if (youtubeMedia && !IsYouTubeMediaOrigin(current))
                        throw new InvalidDataException("YouTube returned an unsupported audio address.");
                    IPAddress literal; bool isLiteral = IPAddress.TryParse(current.DnsSafeHost, out literal);
                    // Reject local tickets before even evaluating a proxy/PAC for the URI.
                    if (!allowLoopbackFixture && (IsLocalHostName(current.IdnHost) || isLiteral && !PublicAddress(literal))) throw new InvalidDataException(I18n.T("This audio address does not point to a public server."));
                    IPAddress[] addresses = isLiteral ? new[] { literal } : await AudioConnection.AwaitAsync(addressResolver == null ? Dns.GetHostAddressesAsync(current.IdnHost) : addressResolver(current.IdnHost, token), token, NetworkTimeoutMilliseconds, null).ConfigureAwait(false);
                    bool fakeMappingAllowed = !isLiteral && IsPublicDnsName(current.IdnHost);
                    if (youtubeMedia && fakeMappingAllowed)
                        addresses = YouTubeProxyOnlyAnswers(addresses) ?? addresses;
                    if (addresses == null || addresses.Length == 0 || addresses.Length > 64 || addresses.Any(address => !PublicAddress(address) && !(allowLoopbackFixture && IPAddress.IsLoopback(address)) && !(fakeMappingAllowed && FakeProxyAddress(address)))) throw new InvalidDataException(I18n.T("This audio address does not point to a public server."));
                    phase = "SelectSystemProxy";
                    Uri proxy = allowLoopbackFixture ? null : proxySelector != null ? ValidateProxy(proxySelector(current), current) : await SelectSystemProxyAsync(current, gequhaiPlayer, youtubeMedia, addresses, token).ConfigureAwait(false);
                    if (proxy == null && addresses.Any(FakeProxyAddress)) throw new AudioSourceProxyRequiredException();
                    IPAddress proxyLiteral;
                    IPAddress[] endpoints = proxy == null ? addresses : IPAddress.TryParse(proxy.DnsSafeHost, out proxyLiteral) ? new[] { proxyLiteral } : await AudioConnection.AwaitAsync(Dns.GetHostAddressesAsync(proxy.IdnHost), token, NetworkTimeoutMilliseconds, null).ConfigureAwait(false);
                    if (endpoints == null || endpoints.Length == 0 || endpoints.Length > 64) throw new IOException(I18n.T("The audio source could not be opened."));
                    // Direct requests remain pinned to validated public IPs. A selected
                    // OS proxy is trusted as a proxy endpoint, never as a public target.
                    Exception connectionError = null;
                    foreach (IPAddress address in endpoints.OrderBy(a => a.AddressFamily == AddressFamily.InterNetwork ? 0 : 1).Take(4))
                    {
                        AudioConnection candidate = new AudioConnection(address.AddressFamily, token);
                        try
                        {
                            phase = proxy == null ? "ConnectSource" : "ConnectProxy";
                            string tlsHost = proxy == null
                                ? (current.Scheme == "https" ? current.IdnHost : null)
                                : (proxy.Scheme == "https" ? proxy.IdnHost : null);
                            await candidate.ConnectAsync(address, proxy == null ? current.Port : proxy.Port, tlsHost,
                                proxy == null && youtubeMedia).ConfigureAwait(false);
                            if (proxy != null && current.Scheme == "https")
                            {
                                phase = "ProxyTunnel";
                                string tunnelHost = HostHeader(current, true);
                                await candidate.WriteAsync(Encoding.ASCII.GetBytes("CONNECT " + tunnelHost + " HTTP/1.1\r\nHost: " + tunnelHost + "\r\nUser-Agent: YRTMusic/1.3.2\r\nProxy-Connection: Keep-Alive\r\n\r\n")).ConfigureAwait(false);
                                AudioHttpHeader tunnel = await new AudioWireReader(candidate).ReadHeaderAsync().ConfigureAwait(false);
                                if (tunnel.Status != 200) throw new AudioSourceHttpException(tunnel.Status);
                                string bodyLength;
                                if (tunnel.Values.ContainsKey("Transfer-Encoding") || tunnel.Values.TryGetValue("Content-Length", out bodyLength) && bodyLength != "0") throw new InvalidDataException("Unsupported proxy tunnel response.");
                                phase = "NegotiateSourceTls";
                                await candidate.UpgradeTlsAsync(current.IdnHost, youtubeMedia).ConfigureAwait(false);
                            }
                            connection = candidate; break;
                        }
                        catch (OperationCanceledException) { candidate.Dispose(); throw; }
                        catch (AudioSourceHttpException) { candidate.Dispose(); throw; }
                        catch (Exception failure) { candidate.Dispose(); token.ThrowIfCancellationRequested(); connectionError = failure; }
                    }
                    if (connection == null) throw new AudioTransportException(phase, connectionError ?? new IOException());
                    string host = HostHeader(current, false);
                    string target = proxy != null && current.Scheme == "http" ? current.Scheme + "://" + host + current.PathAndQuery : current.PathAndQuery;
                    string userAgent = "YRTMusic/1.3.4", extras = "";
                    foreach (var headerValue in requestedHeaders ?? new Dictionary<string, string>())
                    {
                        if (!new[] { "User-Agent", "Referer", "Origin", "Accept" }.Contains(headerValue.Key, StringComparer.OrdinalIgnoreCase)) continue;
                        string headerText = headerValue.Value ?? "";
                        if (headerText.Length > 2048 || headerText.Any(ch => ch < 32 || ch > 126)) throw new InvalidDataException("Invalid source request header.");
                        if (String.Equals(headerValue.Key, "User-Agent", StringComparison.OrdinalIgnoreCase)) userAgent = headerText;
                        else extras += headerValue.Key + ": " + headerText + "\r\n";
                    }
                    string rangeRequest = "";
                    if (wholeAudioRangeLength.HasValue)
                    {
                        if (wholeAudioRangeLength.Value <= 0 || wholeAudioRangeLength.Value > MaximumTrackBytes) throw new InvalidDataException("The audio size is outside the supported range.");
                        rangeRequest = "Range: bytes=0-" + (wholeAudioRangeLength.Value - 1).ToString(CultureInfo.InvariantCulture) + "\r\n";
                    }
                    string request = "GET " + target + " HTTP/1.1\r\nHost: " + host + "\r\nUser-Agent: " + userAgent + "\r\nAccept-Encoding: identity\r\nConnection: close\r\n" + rangeRequest + extras + "\r\n";
                    phase = "SendAudioRequest";
                    await connection.WriteAsync(Encoding.ASCII.GetBytes(request)).ConfigureAwait(false);
                    phase = "ReadAudioHeaders";
                    AudioWireReader reader = new AudioWireReader(connection); AudioHttpHeader header = null;
                    for (int interim = 0; interim < 4; interim++) { header = await reader.ReadHeaderAsync().ConfigureAwait(false); if (header.Status < 100 || header.Status >= 200) break; if (header.Status == 101 || interim == 3) throw new InvalidDataException("Unsupported audio response."); }
                    if (new[] { 301, 302, 303, 307, 308 }.Contains(header.Status))
                    {
                        string location;
                        if (!header.Values.TryGetValue("Location", out location) || String.IsNullOrWhiteSpace(location)) throw new InvalidDataException("The audio redirect has no target.");
                        Uri next = AudioRedirectUri(current, location);
                        current = next; connection.Dispose(); connection = null; continue;
                    }
                    if (header.Status != 200 && !(wholeAudioRangeLength.HasValue && header.Status == 206)) throw new AudioSourceHttpException(header.Status);
                    string encoding;
                    if (header.Values.TryGetValue("Content-Encoding", out encoding) && encoding != "" && !String.Equals(encoding, "identity", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Unsupported audio content encoding.");
                    string transfer, rawLength; bool chunked = header.Values.TryGetValue("Transfer-Encoding", out transfer); long? length = null;
                    if (header.Values.TryGetValue("Content-Length", out rawLength))
                    {
                        long parsed;
                        if (chunked || !Int64.TryParse(rawLength, NumberStyles.None, CultureInfo.InvariantCulture, out parsed) || parsed <= 0 || parsed > MaximumTrackBytes) throw new InvalidDataException(I18n.T("The audio source is unavailable or exceeds the per-track cache limit."));
                        length = parsed;
                    }
                    if (chunked && !String.Equals(transfer, "chunked", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Unsupported audio transfer encoding.");
                    if (enforceWholeAudioLength && (!length.HasValue || length.Value != wholeAudioRangeLength))
                        throw new InvalidDataException("The audio response does not contain the complete source length.");
                    if (header.Status == 206)
                    {
                        string contentRange; long lastByte, fullLength;
                        if (!header.Values.TryGetValue("Content-Range", out contentRange)) throw new InvalidDataException("The audio range response is incomplete.");
                        var match = System.Text.RegularExpressions.Regex.Match(contentRange, @"^bytes 0-([0-9]+)/([0-9]+)$");
                        if (!match.Success || !Int64.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out lastByte) ||
                            !Int64.TryParse(match.Groups[2].Value, NumberStyles.None, CultureInfo.InvariantCulture, out fullLength) || fullLength <= 0 ||
                            fullLength > MaximumTrackBytes || lastByte != fullLength - 1 || !length.HasValue || length.Value != fullLength)
                            throw new InvalidDataException("The audio server returned only part of the track. No partial song will be saved.");
                    }
                    string type; header.Values.TryGetValue("Content-Type", out type);
                    string declaredMime = (type ?? "").Split(';')[0].Trim().ToLowerInvariant();
                    if (declaredMime.Contains("html") || declaredMime.Contains("json") || declaredMime.StartsWith("text/") || declaredMime.StartsWith("video/")) throw new InvalidDataException(I18n.T("The address returned a page instead of supported audio."));
                    phase = "ReadAudioPrefix";
                    AudioBodyStream body = new AudioBodyStream(reader, connection, length, chunked);
                    byte[] prefix = new byte[32]; int count = 0;
                    while (count < prefix.Length) { int got = await body.ReadAsync(prefix, count, prefix.Length - count, token).ConfigureAwait(false); if (got == 0) break; count += got; }
                    int id3 = AudioMetadata.Id3PrefixLength(prefix, count);
                    if (id3 != 0)
                    {
                        byte[] expanded = new byte[checked(id3 + 32)]; Buffer.BlockCopy(prefix, 0, expanded, 0, count); prefix = expanded;
                        while (count < prefix.Length) { int got = await body.ReadAsync(prefix, count, prefix.Length - count, token).ConfigureAwait(false); if (got == 0) break; count += got; }
                    }
                    string mime = id3 == 0 ? DetectMime(prefix, count) : count > id3 ? DetectMime(prefix.Skip(id3).Take(32).ToArray(), count - id3) : null;
                    if (mime == null) throw new InvalidDataException(I18n.T("The address returned a page instead of supported audio."));
                    if (gequhaiPlayer && mime != "audio/mpeg" && mime != "audio/aac" && mime != "audio/mp4")
                    {
                        var unsupported = new InvalidDataException(I18n.T("The website player did not return a compatible audio stream."));
                        unsupported.Data["DetectedAudioMime"] = mime;
                        throw unsupported;
                    }
                    AudioResponse result = new AudioResponse(connection, default(CancellationTokenRegistration), new PrefixAudioStream(body, prefix, count), mime, length);
                    connection = null; return result;
                }
                catch (OperationCanceledException) { throw; }
                catch (AudioSourceHttpException) { token.ThrowIfCancellationRequested(); throw; }
                catch (ArgumentException) { token.ThrowIfCancellationRequested(); throw; }
                catch (InvalidDataException) { token.ThrowIfCancellationRequested(); throw; }
                catch (AudioSourceProxyRequiredException) { token.ThrowIfCancellationRequested(); throw; }
                catch (AudioTransportException) { token.ThrowIfCancellationRequested(); throw; }
                catch (Exception error) { token.ThrowIfCancellationRequested(); throw new AudioTransportException(phase, error); }
                finally { if (connection != null) connection.Dispose(); }
            }
            throw new InvalidDataException("The audio source returned too many redirects.");
        }
        private static string HostHeader(Uri uri, bool includeDefaultPort)
        {
            string host = uri.HostNameType == UriHostNameType.IPv6 ? "[" + uri.DnsSafeHost + "]" : uri.IdnHost;
            return includeDefaultPort || !uri.IsDefaultPort ? host + ":" + uri.Port.ToString(CultureInfo.InvariantCulture) : host;
        }
        internal static Uri AudioRedirectUri(Uri current, string location)
        {
            Uri next = PublicAudioUri(new Uri(current, location).AbsoluteUri);
            if (current.Scheme == "https" && next.Scheme != "https") throw new InvalidDataException("An insecure audio redirect was rejected.");
            return next;
        }
        private static bool IsLocalHostName(string value)
        {
            string host = value.TrimEnd('.').ToLowerInvariant();
            return host == "localhost" || host.EndsWith(".localhost", StringComparison.Ordinal) || host.EndsWith(".local", StringComparison.Ordinal) || host.EndsWith(".localdomain", StringComparison.Ordinal);
        }
        private static bool IsPublicDnsName(string value)
        {
            string host = value.TrimEnd('.');
            return host.IndexOf('.') > 0 && !IsLocalHostName(host) && Uri.CheckHostName(host) == UriHostNameType.Dns;
        }
        internal static bool IsYouTubeMediaOrigin(Uri target)
        {
            return target.Scheme == "https" && target.IsDefaultPort &&
                target.IdnHost.EndsWith(".googlevideo.com", StringComparison.OrdinalIgnoreCase);
        }
        internal static bool FakeProxyAddress(IPAddress address)
        {
            if (address == null) return false;
            if (address.IsIPv4MappedToIPv6) address = address.MapToIPv4();
            byte[] bytes = address.GetAddressBytes(); return bytes.Length == 4 && bytes[0] == 198 && (bytes[1] == 18 || bytes[1] == 19);
        }
        internal static IPAddress[] YouTubeProxyOnlyAnswers(IPAddress[] addresses)
        {
            if (addresses == null || addresses.Length < 2 || addresses.Length > 64) return null;
            IPAddress[] mapped = addresses.Where(FakeProxyAddress).ToArray();
            // Keep only fake IPv4 so the existing guard requires a proxy and can never connect directly.
            if (mapped.Length == 0 || mapped.Length == addresses.Length || addresses.Any(address =>
                !FakeProxyAddress(address) && (address == null || !address.IsIPv6Teredo))) return null;
            return mapped;
        }
        private static Uri ValidateProxy(Uri proxy, Uri target)
        {
            if (proxy == null || proxy == target) return null;
            if (!proxy.IsAbsoluteUri || (proxy.Scheme != "http" && proxy.Scheme != "https") || String.IsNullOrEmpty(proxy.Host) || !String.IsNullOrEmpty(proxy.UserInfo) || !String.IsNullOrEmpty(proxy.Query) || !String.IsNullOrEmpty(proxy.Fragment) || proxy.AbsolutePath != "/" || proxy.Port <= 0) throw new InvalidDataException("The configured system proxy is not supported. Check Windows proxy settings.");
            return proxy;
        }
        private static Task<Uri> SelectSystemProxyAsync(Uri target, bool gequhaiPlayer, bool youtubeMedia, IPAddress[] addresses, CancellationToken token)
        {
            // Read for every request/redirect. Never set DefaultWebProxy or any
            // OS option, and never copy Credentials, cookies, or proxy secrets.
            return AudioConnection.AwaitAsync(Task.Run(delegate
            {
                IWebProxy selected = WebRequest.GetSystemWebProxy();
                Uri proxy = selected == null ? null : ValidateProxy(selected.GetProxy(target), target);
                return proxy ?? WindowsAudioProxy.FindFlClash(target, gequhaiPlayer, addresses, youtubeMedia);
            }), token, NetworkTimeoutMilliseconds, null);
        }
        internal static string DetectMime(byte[] b, int n)
        {
            if (b == null || n < 0 || n > b.Length) return null;
            if (n >= 10 && b[0] == 'I' && b[1] == 'D' && b[2] == '3' && b[3] >= 2 && b[3] <= 4 && b[4] != 255 && b.Skip(6).Take(4).All(x => x < 128)) return "audio/mpeg";
            if (n >= 4 && b[0] == 255 && (b[1] & 224) == 224 && ((b[1] >> 3) & 3) != 1 && ((b[1] >> 1) & 3) == 1 && (b[2] >> 4) > 0 && (b[2] >> 4) < 15 && ((b[2] >> 2) & 3) != 3) return "audio/mpeg";
            if (n >= 7 && b[0] == 255 && (b[1] & 240) == 240 && (b[1] & 6) == 0 && ((b[2] >> 2) & 15) <= 12)
            {
                // ADTS uses a seven-byte header, or nine bytes when a CRC is present.
                // The complete frame need not fit in the 32-byte transport sniff prefix.
                int headerLength = (b[1] & 1) != 0 ? 7 : 9;
                int frameLength = ((b[3] & 3) << 11) | (b[4] << 3) | (b[5] >> 5);
                if (n > headerLength && frameLength > headerLength) return "audio/aac";
            }
            if (n >= 12 && Encoding.ASCII.GetString(b, 0, 4) == "RIFF" && Encoding.ASCII.GetString(b, 8, 4) == "WAVE") return "audio/wav";
            if (n >= 12 && Encoding.ASCII.GetString(b, 4, 4) == "ftyp") return "audio/mp4";
            if (n >= 27 && Encoding.ASCII.GetString(b, 0, 4) == "OggS" && b[4] == 0 && (b[5] & ~7) == 0) return "audio/ogg";
            if (n >= 8 && Encoding.ASCII.GetString(b, 0, 4) == "fLaC" && (b[4] & 127) == 0 && b[5] == 0 && b[6] == 0 && b[7] == 34) return "audio/flac";
            return null;
        }
    }
    public sealed class AudioResponse : IDisposable
    {
        private readonly IDisposable owner; private CancellationTokenRegistration abort; private int disposed;
        public Stream Stream { get; private set; } public string MimeType { get; private set; } public long? Length { get; private set; }
        internal AudioResponse(IDisposable value, CancellationTokenRegistration registration, Stream stream, string mime, long? length) { owner = value; abort = registration; Stream = stream; MimeType = mime; Length = length; }
        public void Dispose() { if (Interlocked.Exchange(ref disposed, 1) != 0) return; try { if (Stream != null) Stream.Dispose(); } finally { try { if (owner != null) owner.Dispose(); } finally { abort.Dispose(); } } }
    }
    internal sealed class AudioConnection : IDisposable
    {
        private const SslProtocols Tls13 = (SslProtocols)12288;
        private static readonly bool SupportsTls13 = Environment.OSVersion.Version.Build >= 22000;
        private readonly TcpClient client; private readonly CancellationToken token; private CancellationTokenRegistration cancellation; private Stream wire; private int disposed;
        internal AudioConnection(AddressFamily family, CancellationToken cancellationToken) { token = cancellationToken; client = new TcpClient(family); client.NoDelay = true; client.ReceiveTimeout = client.SendTimeout = AudioSources.NetworkTimeoutMilliseconds; cancellation = token.Register(delegate { try { client.Close(); } catch { } }); }
        private void Close() { try { client.Close(); } catch { } }
        internal async Task ConnectAsync(IPAddress address, int port, string tlsHost, bool offerTls13)
        {
            await AwaitAsync(client.ConnectAsync(address, port), token, 5000, Close).ConfigureAwait(false);
            wire = client.GetStream();
            if (tlsHost != null) await UpgradeTlsAsync(tlsHost, offerTls13).ConfigureAwait(false);
        }
        internal async Task UpgradeTlsAsync(string tlsHost, bool offerTls13)
        {
            var encrypted = new SslStream(wire, false);
            wire = encrypted;
            SslProtocols protocols = offerTls13 && SupportsTls13 ? SslProtocols.Tls12 | Tls13 : SslProtocols.Tls12;
            await AwaitAsync(encrypted.AuthenticateAsClientAsync(tlsHost, null, protocols, true),
                token, AudioSources.NetworkTimeoutMilliseconds, Close).ConfigureAwait(false);
        }
        internal Task WriteAsync(byte[] bytes) { return AwaitAsync(wire.WriteAsync(bytes, 0, bytes.Length, token), token, AudioSources.NetworkTimeoutMilliseconds, Close); }
        internal Task<int> ReadAsync(byte[] bytes, int offset, int count, int milliseconds) { return AwaitAsync(wire.ReadAsync(bytes, offset, count, token), token, milliseconds, Close); }
        private static async Task<bool> AsResult(Task task) { await task.ConfigureAwait(false); return true; }
        internal static async Task AwaitAsync(Task task, CancellationToken token, int milliseconds, Action timeoutAction) { await AwaitAsync(AsResult(task), token, milliseconds, timeoutAction).ConfigureAwait(false); }
        internal static async Task<T> AwaitAsync<T>(Task<T> task, CancellationToken token, int milliseconds, Action timeoutAction)
        {
            TaskCompletionSource<bool> stop = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            using (CancellationTokenRegistration cancelled = token.Register(() => stop.TrySetResult(true)))
            using (Timer deadline = new Timer(state => stop.TrySetResult(false), null, Math.Max(1, milliseconds), Timeout.Infinite))
            {
                if (await Task.WhenAny(task, stop.Task).ConfigureAwait(false) != task)
                {
                    if (timeoutAction != null) timeoutAction();
                    ObserveFault(task);
                    token.ThrowIfCancellationRequested(); throw new TimeoutException("The audio source did not respond in time.");
                }
                token.ThrowIfCancellationRequested(); return await task.ConfigureAwait(false);
            }
        }
        private static void ObserveFault(Task task) { task.ContinueWith(failed => { Exception ignored = failed.Exception; }, TaskContinuationOptions.OnlyOnFaulted); }
        public void Dispose() { if (Interlocked.Exchange(ref disposed, 1) != 0) return; try { Close(); if (wire != null) wire.Dispose(); } finally { cancellation.Dispose(); } }
    }
    internal sealed class AudioHttpHeader { internal int Status; internal readonly Dictionary<string, string> Values = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase); }
    internal sealed class AudioWireReader
    {
        private readonly AudioConnection source; private readonly byte[] buffer = new byte[4096]; private int offset, count;
        internal AudioWireReader(AudioConnection value) { source = value; }
        internal async Task<int> ReadAsync(byte[] target, int start, int length, int milliseconds) { if (offset < count) { int got = Math.Min(length, count - offset); Buffer.BlockCopy(buffer, offset, target, start, got); offset += got; return got; } return await source.ReadAsync(target, start, length, milliseconds).ConfigureAwait(false); }
        internal async Task<string> ReadLineAsync(int maximum, Stopwatch deadline)
        {
            StringBuilder result = new StringBuilder(); bool cr = false;
            while (result.Length <= maximum)
            {
                int remaining = AudioSources.NetworkTimeoutMilliseconds - (int)deadline.ElapsedMilliseconds;
                if (remaining <= 0) throw new IOException("The audio response header timed out.");
                if (offset == count) { count = await source.ReadAsync(buffer, 0, buffer.Length, remaining).ConfigureAwait(false); offset = 0; if (count == 0) throw new EndOfStreamException("The audio response was incomplete."); }
                byte value = buffer[offset++];
                if (cr) { if (value != 10) throw new InvalidDataException("Invalid audio response framing."); return result.ToString(); }
                if (value == 13) { cr = true; continue; }
                if (value == 10 || value == 0 || (value < 32 && value != 9)) throw new InvalidDataException("Invalid audio response framing.");
                result.Append((char)value);
            }
            throw new InvalidDataException("The audio response header is too large.");
        }
        internal async Task<AudioHttpHeader> ReadHeaderAsync()
        {
            Stopwatch deadline = Stopwatch.StartNew(); string status = await ReadLineAsync(8192, deadline).ConfigureAwait(false);
            string[] pieces = status.Split(' '); int number;
            if (pieces.Length < 2 || (pieces[0] != "HTTP/1.0" && pieces[0] != "HTTP/1.1") || !Int32.TryParse(pieces[1], NumberStyles.None, CultureInfo.InvariantCulture, out number) || number < 100 || number > 599) throw new InvalidDataException("Invalid audio response status.");
            AudioHttpHeader header = new AudioHttpHeader { Status = number }; int total = status.Length;
            for (int fields = 0; fields < 100; fields++)
            {
                string line = await ReadLineAsync(8192, deadline).ConfigureAwait(false); total += line.Length + 2;
                if (total > 32768) throw new InvalidDataException("The audio response header is too large.");
                if (line == "") return header;
                int colon = line.IndexOf(':'); if (colon < 1 || Char.IsWhiteSpace(line[0])) throw new InvalidDataException("Invalid audio response headers.");
                string name = line.Substring(0, colon);
                if (name.Any(ch => !(ch >= 'a' && ch <= 'z') && !(ch >= 'A' && ch <= 'Z') && !(ch >= '0' && ch <= '9') && "!#$%&'*+-.^_|~".IndexOf(ch) < 0 && ch != (char)96)) throw new InvalidDataException("Invalid audio response headers.");
                if (name.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)) continue;
                string value = line.Substring(colon + 1).Trim();
                if (header.Values.ContainsKey(name)) { if (new[] { "Content-Length", "Transfer-Encoding", "Location", "Content-Type", "Content-Encoding" }.Contains(name, StringComparer.OrdinalIgnoreCase)) throw new InvalidDataException("Ambiguous audio response headers."); continue; }
                header.Values.Add(name, value);
            }
            throw new InvalidDataException("The audio response has too many headers.");
        }
    }
    internal sealed class AudioBodyStream : Stream
    {
        private readonly AudioWireReader source; private readonly AudioConnection owner; private readonly long? length; private readonly bool chunked;
        private long received, chunkRemaining; private bool needChunkTerminator, finished; private int disposed;
        internal AudioBodyStream(AudioWireReader value, AudioConnection connection, long? declaredLength, bool isChunked) { source = value; owner = connection; length = declaredLength; chunked = isChunked; }
        public override bool CanRead { get { return disposed == 0; } } public override bool CanSeek { get { return false; } } public override bool CanWrite { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } } public override long Position { get { return received; } set { throw new NotSupportedException(); } }
        public override int Read(byte[] buffer, int offset, int count) { return ReadAsync(buffer, offset, count, CancellationToken.None).GetAwaiter().GetResult(); }
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            using (CancellationTokenRegistration abort = token.Register(owner.Dispose))
            { try { return await ReadCoreAsync(buffer, offset, count, token).ConfigureAwait(false); } catch { token.ThrowIfCancellationRequested(); throw; } }
        }
        private async Task<int> ReadCoreAsync(byte[] buffer, int offset, int count, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); if (disposed != 0) throw new ObjectDisposedException("AudioBodyStream");
            if (buffer == null) throw new ArgumentNullException("buffer"); if (offset < 0 || count < 0 || offset > buffer.Length - count) throw new ArgumentOutOfRangeException();
            if (count == 0 || finished) return 0;
            if (length.HasValue && received == length.Value) { finished = true; return 0; }
            if (chunked && chunkRemaining == 0)
            {
                Stopwatch deadline = Stopwatch.StartNew();
                if (needChunkTerminator && await source.ReadLineAsync(0, deadline).ConfigureAwait(false) != "") throw new InvalidDataException("Invalid audio chunk framing.");
                string line = await source.ReadLineAsync(1024, deadline).ConfigureAwait(false); string raw = line.Split(';')[0];
                if (raw.Length == 0 || !Int64.TryParse(raw, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, out chunkRemaining) || chunkRemaining < 0 || chunkRemaining > AudioSources.MaximumTrackBytes - received) throw new InvalidDataException("Audio size limit or chunk framing is invalid.");
                if (chunkRemaining == 0)
                {
                    int total = 0;
                    for (int trailer = 0; trailer < 32; trailer++) { string field = await source.ReadLineAsync(1024, deadline).ConfigureAwait(false); total += field.Length; if (total > 8192) throw new InvalidDataException("Audio trailers are too large."); if (field == "") { finished = true; return 0; } }
                    throw new InvalidDataException("Audio trailers are too large.");
                }
                needChunkTerminator = true;
            }
            int wanted = (int)Math.Min((long)count, AudioSources.MaximumTrackBytes - received + 1);
            if (length.HasValue) wanted = (int)Math.Min((long)wanted, length.Value - received); if (chunked) wanted = (int)Math.Min((long)wanted, chunkRemaining);
            int read = await source.ReadAsync(buffer, offset, wanted, AudioSources.NetworkTimeoutMilliseconds).ConfigureAwait(false);
            if (read == 0) { if (length.HasValue && received != length.Value || chunked) throw new EndOfStreamException("The audio response was incomplete."); finished = true; return 0; }
            received += read; if (received > AudioSources.MaximumTrackBytes) throw new InvalidDataException("Audio size limit exceeded."); if (chunked) chunkRemaining -= read; return read;
        }
        public override void Flush() { } public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long value) { throw new NotSupportedException(); } public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        protected override void Dispose(bool disposing) { if (Interlocked.Exchange(ref disposed, 1) == 0 && disposing) owner.Dispose(); base.Dispose(disposing); }
    }
    internal sealed class PrefixAudioStream : Stream
    {
        private readonly Stream source; private readonly byte[] prefix; private readonly int count; private int position; private long received;
        internal PrefixAudioStream(Stream stream, byte[] bytes, int length) { source = stream; prefix = bytes; count = length; }
        public override bool CanRead { get { return source.CanRead; } } public override bool CanSeek { get { return false; } } public override bool CanWrite { get { return false; } }
        public override long Length { get { throw new NotSupportedException(); } } public override long Position { get { return received; } set { throw new NotSupportedException(); } }
        public override int Read(byte[] buffer, int offset, int length) { return ReadAsync(buffer, offset, length, CancellationToken.None).GetAwaiter().GetResult(); }
        public override async Task<int> ReadAsync(byte[] buffer, int offset, int length, CancellationToken token)
        {
            token.ThrowIfCancellationRequested(); if (buffer == null) throw new ArgumentNullException("buffer"); if (offset < 0 || length < 0 || offset > buffer.Length - length) throw new ArgumentOutOfRangeException(); if (length == 0) return 0;
            int got;
            if (position < count) { got = Math.Min(length, count - position); Buffer.BlockCopy(prefix, position, buffer, offset, got); position += got; }
            else got = await source.ReadAsync(buffer, offset, length, token).ConfigureAwait(false);
            received += got; return got;
        }
        public override void Flush() { } public override long Seek(long offset, SeekOrigin origin) { throw new NotSupportedException(); }
        public override void SetLength(long value) { throw new NotSupportedException(); } public override void Write(byte[] buffer, int offset, int count) { throw new NotSupportedException(); }
        protected override void Dispose(bool disposing) { if (disposing) { try { source.Dispose(); } finally { Array.Clear(prefix, 0, prefix.Length); } } base.Dispose(disposing); }
    }
}
