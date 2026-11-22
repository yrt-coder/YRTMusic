// YRT-GPT. One embedded source for the human-readable About page and change log.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using System.Web.Script.Serialization;

namespace YrtMusic
{
    internal static class ReleaseHistory
    {
        private sealed class Document
        {
            public int schemaVersion { get; set; }
            public string product { get; set; }
            public string author { get; set; }
            public string currentVersion { get; set; }
            public string releaseDate { get; set; }
            public string license { get; set; }
            public List<Entry> entries { get; set; }
        }
        private sealed class Entry
        {
            public string version { get; set; }
            public string date { get; set; }
            public string status { get; set; }
            public Dictionary<string, List<string>> changes { get; set; }
        }

        internal static string CurrentVersion
        {
            get { Version version = typeof(ReleaseHistory).Assembly.GetName().Version; return version.ToString(version.Revision > 0 ? 4 : 3); }
        }

        // Only the embedded formal publication source supplies the current date.
        internal static string CurrentFormalDate
        {
            get
            {
                using (Stream stream = typeof(ReleaseHistory).Assembly.GetManifestResourceStream("YrtMusic.ChangeLog"))
                {
                    if (stream == null) return null;
                    using (StreamReader reader = new StreamReader(stream, Encoding.UTF8, true))
                    {
                        Document document = new JavaScriptSerializer().Deserialize<Document>(reader.ReadToEnd());
                        if (document == null || document.currentVersion != CurrentVersion || document.author != "YRT-GPT") return null;
                        return String.IsNullOrWhiteSpace(document.releaseDate) ? null : document.releaseDate;
                    }
                }
            }
        }

        internal static string RenderVersionHistory()
        {
            string full = Render();
            string heading = I18n.T("Version history");
            int start = full.IndexOf(Environment.NewLine + heading + Environment.NewLine, StringComparison.Ordinal);
            return start < 0 ? full : full.Substring(start + Environment.NewLine.Length);
        }

        internal static string Render()
        {
            Document document;
            using (Stream stream = typeof(ReleaseHistory).Assembly.GetManifestResourceStream("YrtMusic.ChangeLog"))
            {
                if (stream == null) throw new InvalidDataException(I18n.T("Version history is unavailable in this build."));
                using (StreamReader reader = new StreamReader(stream, Encoding.UTF8, true))
                    document = new JavaScriptSerializer().Deserialize<Document>(reader.ReadToEnd());
            }
            if (document == null || document.schemaVersion != 1 || document.currentVersion != CurrentVersion || document.author != "YRT-GPT" || document.entries == null || document.entries.Count == 0)
                throw new InvalidDataException(I18n.T("Version history does not match this application."));
            StringBuilder text = new StringBuilder();
            text.AppendLine(I18n.T("YRT Music"));
            text.AppendLine(I18n.T("Version: {0}", CurrentVersion));
            text.AppendLine(String.IsNullOrWhiteSpace(document.releaseDate) ? I18n.T("Not yet formally published") : I18n.T("Date: {0}", FormatDate(document.releaseDate)));
            text.AppendLine(I18n.T("Software license: {0}", document.license));
            text.AppendLine();
            text.AppendLine(I18n.T("Version history"));
            
            foreach (Entry entry in document.entries)
            {
                if (entry == null || String.IsNullOrWhiteSpace(entry.version) || entry.changes == null)
                    throw new InvalidDataException(I18n.T("Version history does not match this application."));
                string status = entry.status == "published" ? I18n.T("Published") : I18n.T("Not yet formally published");
                text.AppendLine();
                text.AppendLine("v" + entry.version + (String.IsNullOrWhiteSpace(entry.date) ? "" : "  ·  " + FormatDate(entry.date)) + "  ·  " + status);
                List<string> changes;
                if (!entry.changes.TryGetValue(I18n.Language, out changes) && !entry.changes.TryGetValue("en", out changes))
                    throw new InvalidDataException(I18n.T("Version history does not match this application."));
                foreach (string change in changes) text.AppendLine("• " + change);
            }
            return text.ToString().TrimEnd();
        }

        internal static string FormatDate(string value)
        {
            DateTime date;
            if (!DateTime.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date))
                throw new InvalidDataException(I18n.T("Version history contains an invalid date."));
            return I18n.Language == "en" ? date.ToString("MMMM d, yyyy", CultureInfo.GetCultureInfo("en-US")) : date.ToString("yyyy年M月d日", CultureInfo.InvariantCulture);
        }
    }
}
