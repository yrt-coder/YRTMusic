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
    internal enum DiagnosticReason { None, Timeout, Network, Access, InvalidData, File, Internal }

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

        private static DiagnosticReason Classify(Exception error)
        {
            if (error == null) return DiagnosticReason.None;
            if (error is TimeoutException) return DiagnosticReason.Timeout;
            if (error is UnauthorizedAccessException || error is GequhaiSiteAttentionException) return DiagnosticReason.Access;
            if (error is AudioSourceHttpException || error is System.Net.WebException || error is System.Net.Sockets.SocketException) return DiagnosticReason.Network;
            if (error is InvalidDataException || error is FormatException || error is AudioDecoderOpeningException) return DiagnosticReason.InvalidData;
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

