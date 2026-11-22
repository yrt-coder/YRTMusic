// YRT-GPT. Loopback-only, revocable HTTP access to authenticated cache streams.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace YrtMusic
{
    public sealed class CachePlaybackTicket : IDisposable
    {
        private CachePlaybackServer server;
        private readonly CachePlaybackServer.Registration registration;
        private readonly string url;

        internal CachePlaybackTicket(CachePlaybackServer owner, CachePlaybackServer.Registration entry, string address)
        {
            server = owner;
            registration = entry;
            url = address;
        }

        public string Url { get { return url; } }

        public void Dispose()
        {
            CachePlaybackServer owner = Interlocked.Exchange(ref server, null);
            if (owner != null) owner.Revoke(registration);
        }
    }

    public sealed class CachePlaybackServer : IDisposable
    {
        internal const int MaximumConnections = 8;
        internal const int MaximumHeaderBytes = 8192;
        internal const int HeaderTimeoutMilliseconds = 5000;
        internal const int RequestTimeoutMilliseconds = 15 * 60 * 1000;
        internal const long MaximumStreamLength = 4L * 1024 * 1024 * 1024;
        private readonly object gate = new object();
        private readonly Dictionary<string, Registration> entries = new Dictionary<string, Registration>(StringComparer.Ordinal);
        private readonly HashSet<Connection> connections = new HashSet<Connection>();
        private readonly TcpListener listener;
        private readonly Thread acceptThread;
        private readonly string authority;
        private bool disposed;

        internal sealed class Registration
        {
            internal string Path;
            internal Func<Stream> OpenStream;
            internal long Length;
            internal string ContentType;
            internal Action OnRevoked;
            internal bool Revoked;
            internal bool CallbackTaken;
            internal bool AllowSameOriginBrowser;
            internal bool ForwardOnly;
            internal readonly HashSet<Connection> Readers = new HashSet<Connection>();
        }

        internal sealed class Connection : IDisposable
        {
            internal readonly TcpClient Client;
            internal Registration Entry;
            private readonly Timer deadline;
            private int closed;

            internal Connection(TcpClient client)
            {
                Client = client;
                deadline = new Timer(delegate { Dispose(); }, null, HeaderTimeoutMilliseconds, Timeout.Infinite);
            }

            internal bool Closed { get { return Interlocked.CompareExchange(ref closed, 0, 0) != 0; } }

            internal void HeaderComplete()
            {
                if (Closed) return;
                try { deadline.Change(RequestTimeoutMilliseconds, Timeout.Infinite); }
                catch (ObjectDisposedException) { }
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref closed, 1) != 0) return;
                Timer timer = deadline;
                if (timer != null) timer.Dispose();
                try { Client.Close(); }
                catch (SocketException) { }
                catch (ObjectDisposedException) { }
            }
        }

        private sealed class Request
        {
            internal string Method;
            internal string Target;
            internal readonly Dictionary<string, string> Headers = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        }

        private sealed class HttpFailure : Exception
        {
            internal readonly int Status;
            internal HttpFailure(int status) { Status = status; }
        }

        public CachePlaybackServer()
        {
            listener = new TcpListener(IPAddress.Loopback, 0);
            try
            {
                listener.Server.ExclusiveAddressUse = true;
                listener.Start(MaximumConnections * 2);
                int port = ((IPEndPoint)listener.LocalEndpoint).Port;
                authority = "127.0.0.1:" + port.ToString(CultureInfo.InvariantCulture);
                acceptThread = new Thread(AcceptConnections);
                acceptThread.IsBackground = true;
                acceptThread.Name = "YRT cache playback";
                acceptThread.Start();
            }
            catch
            {
                listener.Stop();
                throw new InvalidOperationException("Local cache playback could not be started.");
            }
        }

        public CachePlaybackTicket Register(Func<Stream> openStream, long length, string contentType, Action onRevoked)
        { return RegisterCore(openStream, length, ValidateAudioContentType(contentType), onRevoked, false); }
        public CachePlaybackTicket RegisterForBrowser(Func<Stream> openStream, long length, string contentType, Action onRevoked)
        { return RegisterCore(openStream, length, ValidateAudioContentType(contentType), onRevoked, true); }
        internal CachePlaybackTicket RegisterForwardOnlyForBrowser(Func<Stream> openStream, string contentType, Action onRevoked)
        { return RegisterCore(openStream, 0, ValidateAudioContentType(contentType), onRevoked, true, true); }
        internal CachePlaybackTicket RegisterVideoForBrowser(Func<Stream> openStream, long length, Action onRevoked)
        { return RegisterCore(openStream, length, "video/mp4", onRevoked, true); }
        private CachePlaybackTicket RegisterCore(Func<Stream> openStream, long length, string mediaType, Action onRevoked, bool allowBrowser, bool forwardOnly = false)
        {
            if (openStream == null) throw new ArgumentNullException("openStream");
            long limit = mediaType == "video/mp4" ? Int64.MaxValue : MaximumStreamLength;
            if (!forwardOnly && (length <= 0 || length > limit)) throw new ArgumentOutOfRangeException("length", "The media length must be known and within the supported limit.");
            lock (gate) { if (disposed) throw new ObjectDisposedException("CachePlaybackServer"); }
            // Registration does not take ownership of the caller's lease on failure.
            try
            {
                using (Stream probe = openStream()) ValidateStream(probe, length, forwardOnly);
            }
            catch
            {
                throw new ArgumentException("The playback stream must be readable, read-only, and match its declared length when seekable.", "openStream");
            }
            Registration entry = new Registration { OpenStream = openStream, Length = length, ContentType = mediaType, OnRevoked = onRevoked, AllowSameOriginBrowser = allowBrowser, ForwardOnly = forwardOnly };
            string token;
            lock (gate)
            {
                if (disposed) throw new ObjectDisposedException("CachePlaybackServer");
                do { token = RandomToken(); entry.Path = "/cache/" + token + "/" + FixedMediaName(mediaType); } while (entries.ContainsKey(entry.Path));
                entries.Add(entry.Path, entry);
            }
            return new CachePlaybackTicket(this, entry, "http://" + authority + entry.Path);
        }

        private static string FixedMediaName(string mediaType)
        {
            // WMP uses a URI suffix to select a native reader before streaming.
            // Only fixed MIME-derived names are exposed, never paths or media titles.
            switch (mediaType.ToLowerInvariant())
            {
                case "audio/mpeg": case "audio/mp3": return "audio.mp3";
                case "audio/wav": case "audio/x-wav": return "audio.wav";
                case "audio/mp4": case "audio/x-m4a": return "audio.m4a";
                case "audio/aac": case "audio/aacp": return "audio.aac";
                case "audio/ogg": return "audio.ogg";
                case "audio/flac": case "audio/x-flac": return "audio.flac";
                case "video/mp4": return "video.mp4";
                default: return "audio.bin";
            }
        }

        private static string ValidateAudioContentType(string value)
        {
            if (String.IsNullOrWhiteSpace(value)) return "application/octet-stream";
            value = value.Trim();
            if (value.Length > 100) throw new ArgumentException("Invalid audio content type.", "contentType");
            bool allowed = value.StartsWith("audio/", StringComparison.OrdinalIgnoreCase) || String.Equals(value, "application/octet-stream", StringComparison.OrdinalIgnoreCase);
            int slash = value.IndexOf('/');
            if (!allowed || slash < 1 || slash == value.Length - 1 || value.LastIndexOf('/') != slash) throw new ArgumentException("Invalid audio content type.", "contentType");
            for (int index = 0; index < value.Length; index++)
            {
                char ch = value[index];
                if (!(ch >= 'a' && ch <= 'z') && !(ch >= 'A' && ch <= 'Z') && !(ch >= '0' && ch <= '9') && ch != '/' && ch != '-' && ch != '+' && ch != '.' && ch != '_')
                    throw new ArgumentException("Invalid audio content type.", "contentType");
            }
            return value;
        }

        private static void ValidateStream(Stream stream, long length, bool forwardOnly)
        {
            if (stream == null || !stream.CanRead || stream.CanWrite || (!forwardOnly && (!stream.CanSeek || stream.Length != length)))
                throw new InvalidDataException();
        }

        private static string RandomToken()
        {
            byte[] bytes = new byte[32];
            using (RandomNumberGenerator random = RandomNumberGenerator.Create()) random.GetBytes(bytes);
            return BitConverter.ToString(bytes).Replace("-", "").ToLowerInvariant();
        }

        private void AcceptConnections()
        {
            while (true)
            {
                TcpClient client;
                try { client = listener.AcceptTcpClient(); }
                catch (SocketException) { Dispose(); return; }
                catch (ObjectDisposedException) { return; }
                Connection connection = null;
                bool accepted = false;
                try
                {
                    client.NoDelay = true;
                    client.ReceiveTimeout = HeaderTimeoutMilliseconds;
                    client.SendTimeout = 10000;
                    lock (gate)
                    {
                        if (!disposed && connections.Count < MaximumConnections)
                        {
                            connection = new Connection(client);
                            connections.Add(connection);
                            accepted = true;
                        }
                    }
                    if (!accepted)
                    {
                        RejectBusy(client);
                        continue;
                    }
                    ThreadPool.QueueUserWorkItem(delegate { Serve(connection); });
                }
                catch
                {
                    if (connection != null) Finish(connection);
                    else client.Close();
                }
            }
        }

        private static void RejectBusy(TcpClient client)
        {
            // Closing with an unread request can reset TCP before the small 503
            // reaches its peer. Drain only a bounded header; never spawn another
            // worker or invoke a stream factory when the connection budget is full.
            byte[] bytes = new byte[MaximumHeaderBytes];
            try
            {
                NetworkStream network = client.GetStream();
                Stopwatch elapsed = Stopwatch.StartNew();
                int used = 0, marker = 0;
                while (used < bytes.Length && marker != 4 && elapsed.ElapsedMilliseconds < 200)
                {
                    client.ReceiveTimeout = Math.Max(1, 200 - (int)elapsed.ElapsedMilliseconds);
                    int count;
                    try { count = network.Read(bytes, used, Math.Min(1024, bytes.Length - used)); }
                    catch (IOException) { break; }
                    if (count <= 0) break;
                    for (int index = used; index < used + count; index++)
                    {
                        int expected = marker == 0 || marker == 2 ? 13 : 10;
                        marker = bytes[index] == expected ? marker + 1 : bytes[index] == 13 ? 1 : 0;
                        if (marker == 4) break;
                    }
                    used += count;
                }
                client.SendTimeout = 500;
                WriteResponse(network, 503, 0, null, null);
                try { client.Client.Shutdown(SocketShutdown.Send); }
                catch (SocketException) { }
            }
            catch (IOException) { }
            catch (SocketException) { }
            catch (ObjectDisposedException) { }
            finally { Array.Clear(bytes, 0, bytes.Length); client.Close(); }
        }

        private void Serve(Connection connection)
        {
            bool responseStarted = false;
            try
            {
                NetworkStream network = connection.Client.GetStream();
                Request request = ReadRequest(network);
                connection.HeaderComplete();
                string host;
                if (!request.Headers.TryGetValue("Host", out host) || !String.Equals(host, authority, StringComparison.Ordinal)) throw new HttpFailure(403);
                if (request.Method != "GET" && request.Method != "HEAD") throw new HttpFailure(405);
                if (request.Headers.ContainsKey("Transfer-Encoding")) throw new HttpFailure(400);
                string contentLength;
                if (request.Headers.TryGetValue("Content-Length", out contentLength) && contentLength != "0") throw new HttpFailure(400);
                Registration entry;
                lock (gate)
                {
                    if (disposed || connection.Closed || !entries.TryGetValue(request.Target, out entry) || entry.Revoked) throw new HttpFailure(404);
                    bool browserHeaders = request.Headers.ContainsKey("Origin") || request.Headers.ContainsKey("Sec-Fetch-Site") || request.Headers.ContainsKey("Sec-Fetch-Mode");
                    if (browserHeaders)
                    {
                        string site, mode, origin;
                        if (!entry.AllowSameOriginBrowser || !request.Headers.TryGetValue("Sec-Fetch-Site", out site) || site != "same-origin" ||
                            !request.Headers.TryGetValue("Sec-Fetch-Mode", out mode) || (mode != "no-cors" && mode != "cors" && mode != "same-origin") ||
                            request.Headers.TryGetValue("Origin", out origin) && origin != "http://" + authority) throw new HttpFailure(403);
                    }
                    connection.Entry = entry;
                    entry.Readers.Add(connection);
                }
                long first = 0, last = entry.Length - 1;
                int status = 200;
                string range;
                if (!entry.ForwardOnly && request.Method == "GET" && request.Headers.TryGetValue("Range", out range) && !request.Headers.ContainsKey("If-Range"))
                {
                    if (!ParseRange(range, entry.Length, out first, out last))
                    {
                        WriteResponse(network, 416, 0, null, "bytes */" + entry.Length.ToString(CultureInfo.InvariantCulture));
                        return;
                    }
                    status = 206;
                }
                using (Stream source = entry.OpenStream())
                {
                    ValidateStream(source, entry.Length, entry.ForwardOnly);
                    if (connection.Closed) return;
                    long count = last - first + 1;
                    string contentRange = status == 206 ? "bytes " + first.ToString(CultureInfo.InvariantCulture) + "-" + last.ToString(CultureInfo.InvariantCulture) + "/" + entry.Length.ToString(CultureInfo.InvariantCulture) : null;
                    if (!entry.ForwardOnly) source.Seek(first, SeekOrigin.Begin);
                    // Unknown-length HTTP bodies use connection-close framing; a
                    // range is ignored and the browser can start before EOF.
                    WriteResponse(network, status, entry.ForwardOnly ? (long?)null : count, entry.ContentType, contentRange);
                    responseStarted = true;
                    if (request.Method == "HEAD") return;
                    byte[] buffer = new byte[64 * 1024];
                    try
                    {
                        while ((entry.ForwardOnly || count > 0) && !connection.Closed)
                        {
                            int wanted = entry.ForwardOnly ? buffer.Length : (int)Math.Min((long)buffer.Length, count);
                            int read = source.Read(buffer, 0, wanted);
                            if (entry.ForwardOnly && read == 0) break;
                            if (read <= 0 || read > wanted) throw new InvalidDataException();
                            if (connection.Closed) return;
                            network.Write(buffer, 0, read);
                            if (!entry.ForwardOnly) count -= read;
                        }
                    }
                    finally { Array.Clear(buffer, 0, buffer.Length); }
                }
            }
            catch (HttpFailure failure)
            {
                if (!responseStarted) TryError(connection, failure.Status);
            }
            catch
            {
                // HTTP errors deliberately omit exception, source, key, and path details.
                if (!responseStarted) TryError(connection, 500);
            }
            finally { Finish(connection); }
        }

        private static Request ReadRequest(NetworkStream network)
        {
            byte[] bytes = new byte[MaximumHeaderBytes];
            int used = 0, end = -1;
            while (used < bytes.Length)
            {
                int read = network.Read(bytes, used, Math.Min(1024, bytes.Length - used));
                if (read <= 0) throw new HttpFailure(400);
                int oldUsed = used;
                used += read;
                for (int index = Math.Max(0, oldUsed - 3); index + 3 < used; index++)
                {
                    if (bytes[index] == 13 && bytes[index + 1] == 10 && bytes[index + 2] == 13 && bytes[index + 3] == 10) { end = index + 4; break; }
                }
                if (end >= 0) break;
            }
            if (end < 0) throw new HttpFailure(431);
            if (end != used) throw new HttpFailure(400);
            for (int index = 0; index < end; index++)
            {
                byte value = bytes[index];
                if (value > 126 || (value < 32 && value != 13 && value != 10 && value != 9)) throw new HttpFailure(400);
            }
            string[] lines = Encoding.ASCII.GetString(bytes, 0, end).Split(new[] { "\r\n" }, StringSplitOptions.None);
            string[] first = lines[0].Split(' ');
            if (first.Length != 3 || first[0].Length == 0 || first[1].Length == 0 || first[1][0] != '/' || (first[2] != "HTTP/1.1" && first[2] != "HTTP/1.0")) throw new HttpFailure(400);
            Request request = new Request { Method = first[0], Target = first[1] };
            for (int index = 1; index < lines.Length - 2; index++)
            {
                string line = lines[index];
                int colon = line.IndexOf(':');
                if (colon < 1 || Char.IsWhiteSpace(line[0])) throw new HttpFailure(400);
                string name = line.Substring(0, colon);
                for (int token = 0; token < name.Length; token++)
                {
                    char ch = name[token];
                    if (!(ch >= 'a' && ch <= 'z') && !(ch >= 'A' && ch <= 'Z') && !(ch >= '0' && ch <= '9') && ch != '-') throw new HttpFailure(400);
                }
                if (request.Headers.ContainsKey(name)) throw new HttpFailure(400);
                string value = line.Substring(colon + 1).Trim(' ', '\t');
                if (value.IndexOf('\r') >= 0 || value.IndexOf('\n') >= 0) throw new HttpFailure(400);
                request.Headers.Add(name, value);
            }
            return request;
        }

        private static bool ParseRange(string value, long length, out long first, out long last)
        {
            first = 0; last = length - 1;
            if (!value.StartsWith("bytes=", StringComparison.OrdinalIgnoreCase)) return false;
            value = value.Substring(6).Trim();
            if (value.IndexOf(',') >= 0) return false;
            int dash = value.IndexOf('-');
            if (dash < 0 || value.LastIndexOf('-') != dash) return false;
            string before = value.Substring(0, dash), after = value.Substring(dash + 1);
            long number;
            if (before.Length == 0)
            {
                if (!Int64.TryParse(after, NumberStyles.None, CultureInfo.InvariantCulture, out number) || number <= 0) return false;
                first = number >= length ? 0 : length - number;
                return true;
            }
            if (!Int64.TryParse(before, NumberStyles.None, CultureInfo.InvariantCulture, out number) || number < 0 || number >= length) return false;
            first = number;
            if (after.Length == 0) return true;
            if (!Int64.TryParse(after, NumberStyles.None, CultureInfo.InvariantCulture, out number) || number < first) return false;
            last = Math.Min(number, length - 1);
            return true;
        }

        private static void WriteResponse(Stream stream, int status, long? length, string contentType, string contentRange)
        {
            string reason = status == 200 ? "OK" : status == 206 ? "Partial Content" : status == 400 ? "Bad Request" : status == 403 ? "Forbidden" : status == 404 ? "Not Found" : status == 405 ? "Method Not Allowed" : status == 416 ? "Range Not Satisfiable" : status == 431 ? "Request Header Fields Too Large" : status == 503 ? "Service Unavailable" : "Internal Server Error";
            StringBuilder text = new StringBuilder();
            text.Append("HTTP/1.1 ").Append(status.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(reason).Append("\r\n");
            if (length.HasValue) text.Append("Content-Length: ").Append(length.Value.ToString(CultureInfo.InvariantCulture)).Append("\r\n");
            text.Append("Connection: close\r\nCache-Control: no-store\r\nPragma: no-cache\r\nX-Content-Type-Options: nosniff\r\n");
            text.Append("Date: ").Append(DateTime.UtcNow.ToString("R", CultureInfo.InvariantCulture)).Append("\r\n");
            if (contentType != null)
            {
                text.Append("Content-Type: ").Append(contentType).Append("\r\n");
                if (length.HasValue) text.Append("Accept-Ranges: bytes\r\n");
            }
            if (contentRange != null) text.Append("Content-Range: ").Append(contentRange).Append("\r\n");
            if (status == 405) text.Append("Allow: GET, HEAD\r\n");
            text.Append("\r\n");
            byte[] bytes = Encoding.ASCII.GetBytes(text.ToString());
            stream.Write(bytes, 0, bytes.Length);
        }

        private static void TryError(Connection connection, int status)
        {
            if (connection.Closed) return;
            try { WriteResponse(connection.Client.GetStream(), status, 0, null, null); }
            catch { }
        }

        internal void Revoke(Registration entry)
        {
            Connection[] readers;
            Action callback = null;
            lock (gate)
            {
                if (entry.Revoked) return;
                entry.Revoked = true;
                entries.Remove(entry.Path);
                readers = new Connection[entry.Readers.Count];
                entry.Readers.CopyTo(readers);
                callback = TakeCallback(entry);
            }
            foreach (Connection reader in readers) reader.Dispose();
            InvokeCallback(callback);
        }

        private static Action TakeCallback(Registration entry)
        {
            if (!entry.Revoked || entry.Readers.Count != 0 || entry.CallbackTaken) return null;
            entry.CallbackTaken = true;
            return entry.OnRevoked;
        }

        private void Finish(Connection connection)
        {
            connection.Dispose();
            Action callback = null;
            lock (gate)
            {
                connections.Remove(connection);
                if (connection.Entry != null)
                {
                    connection.Entry.Readers.Remove(connection);
                    callback = TakeCallback(connection.Entry);
                }
            }
            InvokeCallback(callback);
        }

        private static void InvokeCallback(Action callback)
        {
            if (callback == null) return;
            try { callback(); }
            catch { }
        }

        public void Dispose()
        {
            List<Action> callbacks = new List<Action>();
            Connection[] clients;
            lock (gate)
            {
                if (disposed) return;
                disposed = true;
                foreach (Registration entry in entries.Values)
                {
                    entry.Revoked = true;
                    Action callback = TakeCallback(entry);
                    if (callback != null) callbacks.Add(callback);
                }
                entries.Clear();
                clients = new Connection[connections.Count];
                connections.CopyTo(clients);
            }
            listener.Stop();
            foreach (Connection client in clients) client.Dispose();
            foreach (Action callback in callbacks) InvokeCallback(callback);
        }
    }
}
