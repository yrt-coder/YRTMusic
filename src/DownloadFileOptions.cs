// YRT-GPT. Download layout and companion files share the final audio basename.
using System;
using System.IO;
using System.Threading;

namespace YrtMusic
{
    public enum DownloadFolderRule { None, Artist, Album }
    public enum DownloadFileNameRule { Title, ArtistTitle, TitleArtist }

    public sealed class DownloadFileOptions
    {
        public static readonly DownloadFileOptions Default = new DownloadFileOptions(DownloadFolderRule.None, DownloadFileNameRule.TitleArtist, false, false);
        public DownloadFolderRule FolderRule { get; private set; }
        public DownloadFileNameRule FileNameRule { get; private set; }
        public bool DownloadLyrics { get; private set; }
        public bool DownloadArtwork { get; private set; }

        public DownloadFileOptions(DownloadFolderRule folderRule, DownloadFileNameRule fileNameRule, bool downloadLyrics, bool downloadArtwork)
        {
            FolderRule = Enum.IsDefined(typeof(DownloadFolderRule), folderRule) ? folderRule : DownloadFolderRule.None;
            FileNameRule = Enum.IsDefined(typeof(DownloadFileNameRule), fileNameRule) ? fileNameRule : DownloadFileNameRule.TitleArtist;
            DownloadLyrics = downloadLyrics;
            DownloadArtwork = downloadArtwork;
        }

        internal string DirectoryFor(string root, MusicItem item, AudioMetadata metadata)
        {
            string name = null;
            if (FolderRule == DownloadFolderRule.Artist)
            {
                name = item.Artist;
                if (String.IsNullOrWhiteSpace(name)) metadata.Tags.TryGetValue("artist", out name);
            }
            else if (FolderRule == DownloadFolderRule.Album) metadata.Tags.TryGetValue("album", out name);
            if (String.IsNullOrWhiteSpace(name)) return root;
            int maximum = Math.Min(100, 235 - root.Length - 24);
            if (maximum < 8) throw new PathTooLongException(I18n.T("Choose a shorter music folder path."));
            return Path.Combine(root, DirectAudioDownload.SafeStem(name, maximum));
        }

        internal string StemFor(MusicItem item, int maximum)
        {
            string title = item.Title, artist = item.Artist;
            if (!String.IsNullOrWhiteSpace(artist) && FileNameRule != DownloadFileNameRule.Title)
            {
                if (String.IsNullOrWhiteSpace(title)) title = artist;
                else
                {
                    title = FileNameRule == DownloadFileNameRule.ArtistTitle
                        ? artist + " - " + title : title + " - " + artist;
                }
            }
            return DirectAudioDownload.SafeStem(title, maximum);
        }

        internal bool HasCompanionAt(string audio)
        {
            return DownloadLyrics && (Exists(Path.ChangeExtension(audio, ".lrc")) || Exists(Path.ChangeExtension(audio, ".txt"))) ||
                DownloadArtwork && (Exists(Path.ChangeExtension(audio, ".jpg")) || Exists(Path.ChangeExtension(audio, ".png")));
        }

        private static bool Exists(string path) { return File.Exists(path) || Directory.Exists(path); }

        internal static void WriteCompanion(string destination, byte[] bytes, CancellationToken token)
        {
            string pending = Path.Combine(Path.GetDirectoryName(destination), ".yrt-" + Guid.NewGuid().ToString("N") + ".part");
            bool owned = false;
            try
            {
                using (var stream = new FileStream(pending, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    owned = true;
                    stream.Write(bytes, 0, bytes.Length);
                    stream.Flush(true);
                }
                token.ThrowIfCancellationRequested();
                File.Move(pending, destination);
                owned = false;
            }
            finally
            {
                if (owned) try { File.Delete(pending); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
