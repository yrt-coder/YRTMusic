// YRT-GPT. Keep completed videos separate from the audio library and preview cache.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace YrtMusic
{
    public sealed class DownloadedVideoRecord
    {
        public string VideoId { get; set; }
        public string Title { get; set; }
        public string Artist { get; set; }
        public string FilePath { get; set; }
        public double? DurationSeconds { get; set; }
        public long FileBytes { get; set; }
        public DateTime CompletedUtc { get; set; }

        internal DownloadedVideoRecord Copy() { return (DownloadedVideoRecord)MemberwiseClone(); }
    }

    internal sealed class DownloadedVideoStore
    {
        private readonly string directory;
        private readonly object gate = new object();
        private List<DownloadedVideoRecord> records;

        internal DownloadedVideoStore(string dataDirectory)
        {
            directory = Path.Combine(Path.GetFullPath(dataDirectory), "downloaded-videos");
        }

        internal List<DownloadedVideoRecord> Read()
        {
            lock (gate)
            {
                if (records == null) records = LoadRecords();
                return records.Select(record => record.Copy()).ToList();
            }
        }

        internal void Add(DownloadedVideoRecord completed)
        {
            lock (gate)
            {
                Directory.CreateDirectory(directory);
                string key = Guid.NewGuid().ToString("N");
                string pending = Path.Combine(directory, key + ".tmp");
                string persistent = Path.Combine(directory, key + ".json");
                try
                {
                    using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                    {
                        byte[] json = Encoding.UTF8.GetBytes(Serializer().Serialize(completed));
                        stream.Write(json, 0, json.Length);
                        stream.Flush(true);
                    }
                    File.Move(pending, persistent);
                    if (records != null) records.Insert(0, completed.Copy());
                }
                finally
                {
                    try { File.Delete(pending); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        private List<DownloadedVideoRecord> LoadRecords()
        {
            var available = new List<DownloadedVideoRecord>();
            if (!Directory.Exists(directory)) return available;
            foreach (string path in Directory.EnumerateFiles(directory, "*.json"))
            {
                try
                {
                    Guid key;
                    if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(path), "N", out key)) continue;
                    var details = new FileInfo(path);
                    if (details.Length > 16 * 1024 || (details.Attributes & FileAttributes.ReparsePoint) != 0) continue;
                    var item = Serializer().Deserialize<DownloadedVideoRecord>(File.ReadAllText(path, Encoding.UTF8));
                    string videoId;
                    if (item != null && AudioSources.TryYouTubeId("https://www.youtube.com/watch?v=" + item.VideoId, out videoId) &&
                        videoId == item.VideoId && !String.IsNullOrWhiteSpace(item.Title) && item.FileBytes > 0 &&
                        item.CompletedUtc != default(DateTime) && Path.IsPathRooted(item.FilePath) &&
                        String.Equals(Path.GetExtension(item.FilePath), ".mp4", StringComparison.OrdinalIgnoreCase))
                        available.Add(item);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                catch (ArgumentException) { }
                catch (InvalidOperationException) { }
            }
            return available.OrderByDescending(item => item.CompletedUtc).ToList();
        }

        private static JavaScriptSerializer Serializer()
        {
            return new JavaScriptSerializer { MaxJsonLength = 16 * 1024, RecursionLimit = 12 };
        }
    }
}
