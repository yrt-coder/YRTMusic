// YRT-GPT. Save confirmed lyrics beside the user's music without overwriting files.
using System;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace YrtMusic
{
    internal static class LyricsFile
    {
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false, true);

        internal static ExperimentalLyricsResult Save(string folder, string identity, MusicItem item,
            ExperimentalLyricsDocument document, CancellationToken token, string companionAudio = null)
        {
            token.ThrowIfCancellationRequested();
            if (document == null || !ExperimentalLyricsCache.SourceMatches(identity, document.SourceUrl))
                throw new InvalidDataException("The lyrics source does not match the requested track.");
            ExperimentalLyricsDocument verified = ExperimentalLyricsParser.FromOriginalText(document.Text, document.SourceUrl, document.Evidence);
            if (verified == null || verified.Format != document.Format)
                throw new InvalidDataException("Only confirmed original-source lyrics can be saved.");

            byte[] bytes = Utf8.GetBytes(verified.Text);
            if (companionAudio != null)
            {
                string companion = Path.ChangeExtension(companionAudio, "." + verified.Format);
                DownloadFileOptions.WriteCompanion(companion, bytes, token);
                return new ExperimentalLyricsResult(ExperimentalLyricsStatus.Found, companion,
                    verified.SourceUrl, verified.Format, verified.Evidence, null);
            }

            string directory = Path.GetFullPath(folder);
            int maxStem = Math.Min(150, 238 - directory.Length - 12);
            if (maxStem < 12) throw new PathTooLongException(I18n.T("Choose a shorter music folder path."));
            string title = String.IsNullOrWhiteSpace(item.Artist) ? item.Title : item.Title + " - " + item.Artist;
            string stem = DirectAudioDownload.SafeStem(title, maxStem);
            string temporary = Path.Combine(directory, ".yrt-lyrics-" + Guid.NewGuid().ToString("N") + ".part");
            Directory.CreateDirectory(directory);
            bool ownsTemporary = false;
            try
            {
                using (FileStream stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    ownsTemporary = true;
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                for (int number = 1; number <= 10000; number++)
                {
                    token.ThrowIfCancellationRequested();
                    string suffix = number == 1 ? "" : " (" + number.ToString(CultureInfo.InvariantCulture) + ")";
                    string destination = Path.Combine(directory, stem + suffix + "." + verified.Format);
                    try
                    {
                        File.Move(temporary, destination);
                        ownsTemporary = false;
                        return new ExperimentalLyricsResult(ExperimentalLyricsStatus.Found, destination,
                            verified.SourceUrl, verified.Format, verified.Evidence, null);
                    }
                    catch (IOException)
                    {
                        if (!File.Exists(destination) && !Directory.Exists(destination)) throw;
                    }
                }
                throw new IOException(I18n.T("Too many files have this name. The download cannot be saved safely."));
            }
            finally
            {
                if (ownsTemporary)
                {
                    try { File.Delete(temporary); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }
    }
}
