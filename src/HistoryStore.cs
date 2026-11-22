using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace YrtMusic
{
    public sealed class DownloadRecord
    {
        public string Id { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }
        public string SourcePage { get; set; }
        public string State { get; set; }
        public string Detail { get; set; }
        public string FilePath { get; set; }
        public string UpdatedAt { get; set; }
    }
    internal sealed class HistoryStore
    {
        private readonly string path;
        private readonly object sync = new object();
        private List<DownloadRecord> records = new List<DownloadRecord>();
        internal string LoadWarning { get; private set; }
        private bool writesBlocked;
        internal HistoryStore(string directory)
        {
            string primary = Path.Combine(directory, "history.json");
            var candidates = new List<string> { primary };
            candidates.AddRange(Directory.GetFiles(directory, "history-recovered*.json").OrderBy(p => p, StringComparer.Ordinal));
            var damaged = new List<string>();
            foreach (string candidate in candidates)
            {
                if (!File.Exists(candidate)) continue;
                string text;
                try { text = File.ReadAllText(candidate, Encoding.UTF8); }
                catch (Exception ex)
                {
                    if (!(ex is IOException) && !(ex is UnauthorizedAccessException)) throw;
                    path = candidate; writesBlocked = true;
                    LoadWarning = I18n.T("Download history cannot be read right now. The original file is preserved and writing is paused. Close the program using it, then restart: {0}", ex.Message);
                    return;
                }
                try
                {
                    var loaded = Serializer().Deserialize<List<DownloadRecord>>(text);
                    if (loaded == null) throw new InvalidOperationException("Record list is null.");
                    records = loaded.Where(r => r != null && !String.IsNullOrEmpty(r.Id)).Select(Clone).Take(1000).ToList();
                    path = candidate;
                    if (damaged.Count != 0) LoadWarning = I18n.T("Some older download records are damaged. The original files are preserved; available recovery records have been loaded.");
                    return;
                }
                catch (Exception ex)
                {
                    if (!(ex is ArgumentException) && !(ex is InvalidOperationException)) throw;
                    damaged.Add(candidate);
                }
            }
            path = primary;
            if (damaged.Count != 0)
            {
                path = Path.Combine(directory, "history-recovered.json");
                for (int suffix = 2; File.Exists(path); suffix++)
                    path = Path.Combine(directory, "history-recovered-" + suffix + ".json");
                LoadWarning = I18n.T("Older download records are damaged. All original files are preserved; new records will use a separate recovery file.");
            }
        }
        internal List<DownloadRecord> Get()
        {
            lock (sync) return records.OrderByDescending(r => r.UpdatedAt, StringComparer.Ordinal).Select(Clone).ToList();
        }
        internal void Add(DownloadRecord record)
        {
            lock (sync)
            {
                var next = records.Where(r => r.Id != record.Id).ToList();
                next.Insert(0, Clone(record));
                next = next.OrderByDescending(r => r.UpdatedAt, StringComparer.Ordinal).Take(1000).ToList();
                Save(next);
                records = next;
            }
        }
        internal void Clear()
        {
            lock (sync) { Save(new List<DownloadRecord>()); records.Clear(); }
        }
        private void Save(List<DownloadRecord> value)
        {
            if (writesBlocked) throw new IOException(I18n.T("The original download history could not be read and will not be overwritten. Close the program using it, then restart."));
            string temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                File.WriteAllText(temporary, Serializer().Serialize(value) + Environment.NewLine, new UTF8Encoding(false));
                if (File.Exists(path)) File.Replace(temporary, path, null);
                else File.Move(temporary, path);
            }
            finally { if (File.Exists(temporary)) File.Delete(temporary); }
        }
        // Legacy record states are data compatibility labels, never translated application state values.
        internal static string NormalizeState(string state)
        {
            switch (state)
            {
                case "未下载": case "未下載": return "Not downloaded";
                case "检查音源": case "檢查音源": return "Checking source";
                case "下载中": case "下載中": return "Downloading";
                case "校验中": case "校驗中": return "Verifying";
                case "已完成": return "Completed";
                case "失败": case "失敗": return "Failed";
                case "已取消": return "Cancelled";
                case "需处理": case "需處理": return "Action required";
                case "待处理": case "待處理": case "准备下载": case "準備下載": return "Preparing";
                default: return state ?? "";
            }
        }
        private static JavaScriptSerializer Serializer() { return new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 }; }
        private static DownloadRecord Clone(DownloadRecord r)
        {
            return new DownloadRecord { Id = r.Id, Title = r.Title, Artist = r.Artist, SourcePage = r.SourcePage, State = NormalizeState(r.State), Detail = r.Detail, FilePath = r.FilePath, UpdatedAt = r.UpdatedAt };
        }
    }
}
