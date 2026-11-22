// YRT-GPT. Isolated experimental text cache; no music files are changed.
using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace YrtMusic
{
    internal static class ExperimentalLyricsCache
    {
        private const int MaximumBytes = 1024 * 1024;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);
        private static readonly object[] RecordLocks = CreateRecordLocks();

        private static object[] CreateRecordLocks()
        {
            var locks = new object[32];
            for (int i = 0; i < locks.Length; i++) locks[i] = new object();
            return locks;
        }

        private static object RecordLock(string root, string identity)
        {
            string full = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            int hash = StringComparer.OrdinalIgnoreCase.GetHashCode(full);
            return RecordLocks[(hash ^ identity.GetHashCode()) & (RecordLocks.Length - 1)];
        }

        internal static string Identity(MusicItem item)
        {
            string id, normalized;
            if (AudioSources.TryYouTubeId(item.SourcePage, out id)) return "youtube:" + id;
            if (SearchCollector.TrySongUrl(item.SourcePage, out id, out normalized)) return "gequhai:" + id;
            return null;
        }

        internal static string Key(string identity)
        {
            using (SHA256 hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(Utf8.GetBytes(identity))).Replace("-", "").ToLowerInvariant();
        }

        internal static ExperimentalLyricsResult TryRead(string root, string identity, out string verified)
        {
            verified = null;
            try { return Read(root, identity, out verified); }
            catch (IOException) { }
            catch (InvalidDataException) { }
            catch (UnauthorizedAccessException) { }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            return null;
        }

        internal static ExperimentalLyricsResult Read(string root, string identity, out string verified)
        {
            lock (RecordLock(root, identity))
                return ReadRecord(root, identity, out verified);
        }

        private static ExperimentalLyricsResult ReadRecord(string root, string identity, out string verified)
        {
            verified = null;
            string directory = DirectoryPath(root); string stem = System.IO.Path.Combine(directory, Key(identity));
            string proof = stem + ".json";
            if (!File.Exists(proof)) return null;
            RejectReparse(proof);
            if (new FileInfo(proof).Length > 16384) throw new InvalidDataException("The experimental lyrics cache record is too large.");
            var record = new JavaScriptSerializer { MaxJsonLength = 16384 }.Deserialize<Dictionary<string, object>>(ReadText(proof, 16384));
            string format = Value(record, "Format");
            if (Value(record, "Schema") != "1" || Value(record, "Identity") != identity || (format != "lrc" && format != "txt")) throw new InvalidDataException("The experimental lyrics cache record is invalid.");
            string path = stem + "." + format;
            RejectReparse(path);
            if (!File.Exists(path)) throw new InvalidDataException("The experimental lyrics cache text is missing.");
            string text = ReadText(path, MaximumBytes);
            if (Hash(text) != Value(record, "Sha256")) throw new InvalidDataException("The experimental lyrics cache text did not match its record.");
            string source = Value(record, "SourceUrl");
            ExperimentalLyricsDocument checkedText = ExperimentalLyricsParser.FromOriginalText(text, source, Value(record, "Evidence"));
            if (!SourceMatches(identity, source) || checkedText == null || checkedText.Format != format) throw new InvalidDataException("The experimental lyrics cache source or text is invalid.");
            verified = checkedText.Text;
            return new ExperimentalLyricsResult(ExperimentalLyricsStatus.Found, path, source, format, checkedText.Evidence, null);
        }

        internal static ExperimentalLyricsResult Write(string root, string identity, ExperimentalLyricsDocument document, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (document == null || !SourceMatches(identity, document.SourceUrl)) throw new InvalidDataException("The experimental lyrics source does not match the requested track.");
            ExperimentalLyricsDocument checkedText = ExperimentalLyricsParser.FromOriginalText(document.Text, document.SourceUrl, document.Evidence);
            if (checkedText == null || checkedText.Format != document.Format) throw new InvalidDataException("Only confirmed original-source lyrics can be saved.");
            lock (RecordLock(root, identity))
                return WriteRecord(root, identity, checkedText, token);
        }

        private static ExperimentalLyricsResult WriteRecord(string root, string identity, ExperimentalLyricsDocument checkedText, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string directory = DirectoryPath(root);
            Directory.CreateDirectory(directory); RejectReparse(directory);
            string stem = System.IO.Path.Combine(directory, Key(identity));
            string path = stem + "." + checkedText.Format;
            var record = new Dictionary<string, object> {
                { "Schema", "1" }, { "Identity", identity }, { "Format", checkedText.Format },
                { "Sha256", Hash(checkedText.Text) }, { "SourceUrl", checkedText.SourceUrl },
                { "Evidence", checkedText.Evidence }, { "RetrievedUtc", DateTime.UtcNow.ToString("o") }
            };
            string tempText = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            string tempProof = stem + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                WriteNew(tempText, checkedText.Text); WriteNew(tempProof, new JavaScriptSerializer().Serialize(record));
                token.ThrowIfCancellationRequested();
                Commit(tempText, path);
                Commit(tempProof, stem + ".json");
            }
            finally
            {
                // Only this request's uniquely named temporary files are removed.
                if (File.Exists(tempText)) File.Delete(tempText);
                if (File.Exists(tempProof)) File.Delete(tempProof);
            }
            return new ExperimentalLyricsResult(ExperimentalLyricsStatus.Found, path, checkedText.SourceUrl, checkedText.Format, checkedText.Evidence, null);
        }

        internal static bool SourceMatches(string identity, string source)
        {
            if (String.IsNullOrEmpty(identity) || String.IsNullOrEmpty(source)) return false;
            var sourceItem = new MusicItem { SourcePage = source };
            Uri uri; if (!Uri.TryCreate(source, UriKind.Absolute, out uri) || uri.Scheme != Uri.UriSchemeHttps || !String.IsNullOrEmpty(uri.UserInfo) || !String.IsNullOrEmpty(uri.Fragment)) return false;
            return Identity(sourceItem) == identity;
        }

        private static string DirectoryPath(string root)
        {
            string full = System.IO.Path.GetFullPath(root);
            string directory = System.IO.Path.Combine(full, "lyrics");
            for (string part = directory; !String.IsNullOrEmpty(part); part = System.IO.Path.GetDirectoryName(part))
                RejectReparse(part);
            return directory;
        }
        private static void RejectReparse(string path)
        {
            if ((File.Exists(path) || Directory.Exists(path)) && (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0)
                throw new IOException("Linked paths are not valid experimental lyrics cache locations.");
        }
        private static string ReadText(string path, int maximum)
        {
            using (FileStream stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (stream.Length <= 0 || stream.Length > maximum) throw new InvalidDataException("The experimental lyrics text exceeds its supported size.");
                byte[] bytes = new byte[checked((int)stream.Length)]; int offset = 0, read;
                while (offset < bytes.Length && (read = stream.Read(bytes, offset, bytes.Length - offset)) > 0) offset += read;
                if (offset != bytes.Length || stream.ReadByte() != -1) throw new InvalidDataException("The experimental lyrics text changed while being read.");
                return Utf8.GetString(bytes).TrimStart('\uFEFF');
            }
        }
        private static void WriteNew(string path, string text)
        {
            byte[] bytes = Utf8.GetBytes(text); if (bytes.Length > MaximumBytes) throw new InvalidDataException("The experimental lyrics text is too large.");
            using (FileStream stream = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            { stream.Write(bytes, 0, bytes.Length); stream.Flush(true); }
        }
        private static void Commit(string temporary, string destination)
        {
            RejectReparse(destination);
            if (File.Exists(destination)) File.Replace(temporary, destination, null);
            else File.Move(temporary, destination);
        }
        private static string Hash(string text)
        {
            using (SHA256 hash = SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(Utf8.GetBytes(text))).Replace("-", "");
        }
        private static string Value(Dictionary<string, object> record, string key)
        { object value; return record != null && record.TryGetValue(key, out value) && value != null ? Convert.ToString(value, System.Globalization.CultureInfo.InvariantCulture) : null; }
    }
}
