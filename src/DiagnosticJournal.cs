// YRT-GPT. Local, opt-in diagnostics containing only predefined technical fields.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    internal enum DiagnosticArea { Session, Search, Download, Playback, Application, Library, Cache, Browser }
    internal enum DiagnosticOutcome { Started, Completed, Cancelled, Failed, Partial }
    internal enum DiagnosticReason { None, Timeout, Network, Access, InvalidData, File, Internal, Dns, Proxy, Connection, Tls, Stream, NoSource, Decoder }

    internal sealed class DiagnosticJournal
    {
        private const int FileLimit = 64 * 1024;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private readonly Queue<string> pending = new Queue<string>();
        private readonly object queueLock = new object(), fileLock = new object();
        private readonly string folder;
        private volatile int generation;
        private bool writerScheduled;
        private volatile bool enabled;

        internal DiagnosticJournal(string dataDirectory, bool beta)
        {
            folder = Path.Combine(dataDirectory, beta ? "BetaDiagnostics" : "Diagnostics");
        }

        internal bool Enabled
        {
            get { return enabled; }
            set
            {
                lock (queueLock)
                {
                    if (enabled == value) return;
                    enabled = value;
                    ++generation;
                    pending.Clear();
                }
            }
        }

        internal void Record(DiagnosticArea area, DiagnosticOutcome outcome, long elapsedMs, Exception error)
        {
            if (!enabled) return;
            while (error is MainForm.CachePlaybackOpeningException || error is MainForm.AuditionPlaybackOpeningException)
                error = error.InnerException;
            if (error is OperationCanceledException) outcome = DiagnosticOutcome.Cancelled;
            if (outcome == DiagnosticOutcome.Cancelled) error = null;
            var http = error as AudioSourceHttpException;
            int status = http == null ? 0 : http.StatusCode;
            if (status < 100 || status > 599) status = 0;
            DiagnosticReason reason = Classify(error);
            string row = String.Join("\t", DateTime.UtcNow.ToString("o", CultureInfo.InvariantCulture), area.ToString(),
                outcome.ToString(), reason.ToString(), Math.Min(86400000, Math.Max(0, elapsedMs)).ToString(CultureInfo.InvariantCulture),
                status.ToString(CultureInfo.InvariantCulture));
            lock (queueLock)
            {
                if (!enabled) return;
                if (pending.Count >= 128) pending.Dequeue();
                pending.Enqueue(row);
                if (writerScheduled) return;
                writerScheduled = true;
                Task.Run((Action)WritePending);
            }
        }

        internal static DiagnosticReason Classify(Exception error)
        {
            if (error == null || error is OperationCanceledException) return DiagnosticReason.None;
            var transport = error as AudioTransportException;
            if (transport != null)
            {
                switch (transport.Phase)
                {
                    case "SelectSystemProxy":
                    case "ConnectProxy":
                    case "ProxyTunnel":
                        return DiagnosticReason.Proxy;
                    case "ResolveAddress":
                        return DiagnosticReason.Dns;
                    case "NegotiateSourceTls":
                        return DiagnosticReason.Tls;
                    case "ConnectSource":
                        return transport.Cause == "TlsAuthentication" ? DiagnosticReason.Tls : DiagnosticReason.Connection;
                    case "SendAudioRequest":
                    case "ReadAudioHeaders":
                    case "ReadAudioPrefix":
                        return DiagnosticReason.Stream;
                    default:
                        return DiagnosticReason.Network;
                }
            }
            var http = error as AudioSourceHttpException;
            if (http != null)
            {
                if (http.StatusCode == 407) return DiagnosticReason.Proxy;
                if (http.StatusCode == 404 || http.StatusCode == 410) return DiagnosticReason.NoSource;
                return DiagnosticReason.Network;
            }
            var youtube = error as YouTubeSourceException;
            if (youtube != null)
            {
                switch (youtube.Code)
                {
                    case "ProxyConfiguration":
                    case "ProxyAuthentication":
                        return DiagnosticReason.Proxy;
                    case "UnsupportedAudio":
                    case "ExpiredAudio":
                    case "Unavailable":
                        return DiagnosticReason.NoSource;
                    case "SignInRequired":
                    case "RateLimited":
                        return DiagnosticReason.Access;
                    case "TimedOut":
                        return DiagnosticReason.Timeout;
                    case "ComponentMissing":
                    case "ComponentIntegrity":
                        return DiagnosticReason.File;
                    case "InvalidResponse":
                    case "AudioTooLarge":
                    case "OutputLimit":
                        return DiagnosticReason.InvalidData;
                    case "VideoTransferInterrupted":
                        return DiagnosticReason.Stream;
                    case "SourceFailed":
                        return DiagnosticReason.Network;
                    default:
                        return DiagnosticReason.Internal;
                }
            }
            if (error is AudioSourceProxyRequiredException) return DiagnosticReason.Proxy;
            if (error is GequhaiPlayerAudioUnavailableException) return DiagnosticReason.NoSource;
            if (error is AudioDecoderOpeningException) return DiagnosticReason.Decoder;
            if (error is TimeoutException) return DiagnosticReason.Timeout;
            if (error is UnauthorizedAccessException || error is GequhaiSiteAttentionException) return DiagnosticReason.Access;
            if (error is System.Net.WebException || error is System.Net.Sockets.SocketException) return DiagnosticReason.Network;
            if (error is InvalidDataException || error is FormatException) return DiagnosticReason.InvalidData;
            if (error is IOException) return DiagnosticReason.File;
            return DiagnosticReason.Internal;
        }

        private void WritePending()
        {
            while (true)
            {
                // Acquire the file lock before draining so preview and clear see a consistent batch.
                lock (fileLock)
                {
                    string[] batch;
                    int version;
                    lock (queueLock)
                    {
                        if (pending.Count == 0) { writerScheduled = false; return; }
                        batch = pending.ToArray();
                        pending.Clear();
                        version = generation;
                    }
                    if (!enabled || version != generation) continue;
                    try { Append(batch); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        private void Append(string[] batch)
        {
            Directory.CreateDirectory(folder);
            string current = CheckedPath("events.tsv");
            string previous = CheckedPath("events-previous.tsv");
            string rows = String.Join(Environment.NewLine, batch) + Environment.NewLine;
            if (File.Exists(current) && new FileInfo(current).Length + Utf8.GetByteCount(rows) > FileLimit)
            {
                if (File.Exists(previous)) File.Delete(previous);
                File.Move(current, previous);
            }
            File.AppendAllText(current, rows, Utf8);
        }

        internal string Preview()
        {
            lock (fileLock)
            {
                const int maximumReportRows = 450;
                var recent = new Queue<string>();
                foreach (string filename in new[] { "events-previous.tsv", "events.tsv" })
                {
                    string path = CheckedPath(filename);
                    if (!File.Exists(path) || new FileInfo(path).Length > FileLimit) continue;
                    foreach (string row in File.ReadLines(path, Utf8))
                        if (IsTechnicalRow(row)) recent.Enqueue(row);
                }
                // A preview requested immediately after an event also includes queued rows.
                lock (queueLock)
                    foreach (string row in pending) recent.Enqueue(row);
                while (recent.Count > maximumReportRows) recent.Dequeue();
                var result = new StringBuilder(I18n.T("{0} {1} diagnostic report", I18n.T("YRT Music"), ReleaseHistory.CurrentVersion));
                result.AppendLine().AppendLine("Time (UTC)\tArea\tOutcome\tReason\tElapsed (ms)\tHTTP status");
                foreach (string row in recent) result.AppendLine(row);
                return result.ToString();
            }
        }

        private static bool IsTechnicalRow(string row)
        {
            if (row.Length > 150) return false;
            string[] columns = row.Split('\t');
            DateTime timestamp;
            int elapsed, status;
            return columns.Length == 6 &&
                DateTime.TryParseExact(columns[0], "o", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out timestamp) &&
                timestamp.Kind == DateTimeKind.Utc &&
                Enum.GetNames(typeof(DiagnosticArea)).Contains(columns[1], StringComparer.Ordinal) &&
                Enum.GetNames(typeof(DiagnosticOutcome)).Contains(columns[2], StringComparer.Ordinal) &&
                Enum.GetNames(typeof(DiagnosticReason)).Contains(columns[3], StringComparer.Ordinal) &&
                Int32.TryParse(columns[4], NumberStyles.None, CultureInfo.InvariantCulture, out elapsed) &&
                elapsed >= 0 && elapsed <= 86400000 &&
                Int32.TryParse(columns[5], NumberStyles.None, CultureInfo.InvariantCulture, out status) &&
                (status == 0 || status >= 100 && status <= 599);
        }

        internal void Flush()
        {
            WritePending();
        }

        internal void Clear()
        {
            lock (fileLock)
            {
                lock (queueLock)
                {
                    ++generation;
                    pending.Clear();
                }
                foreach (string filename in new[] { "events.tsv", "events-previous.tsv" })
                {
                    string path = CheckedPath(filename);
                    if (File.Exists(path)) File.Delete(path);
                }
            }
        }

        private string CheckedPath(string name)
        {
            if (Directory.Exists(folder) && (File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked diagnostic location.");
            string path = Path.Combine(folder, name);
            if (File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked diagnostic file.");
            return path;
        }
    }
}

