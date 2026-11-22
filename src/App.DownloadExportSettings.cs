// YRT-GPT. The existing settings file also persists audio export options.
using System;

namespace YrtMusic
{
    internal sealed partial class SavedSettings
    {
        public string DownloadMp3Mode;
        public int DownloadMp3BitrateKbps = 192;
        public int DownloadMp3Quality = 2;
        public string DownloadMp3TagMode;
        public string DownloadFolderMode;
        public string DownloadFileNameMode;
        public bool DownloadLyricsWithAudio;
        public bool DownloadArtworkWithAudio;

        internal Mp3EncodingOptions RestoreMp3Encoding()
        {
            Mp3EncodingMode mode;
            if (!Enum.TryParse(DownloadMp3Mode, true, out mode)) mode = Mp3EncodingMode.Automatic;
            Mp3TagMode tags;
            if (!Enum.TryParse(DownloadMp3TagMode, true, out tags)) tags = Mp3TagMode.Automatic;
            return new Mp3EncodingOptions(mode, DownloadMp3BitrateKbps, DownloadMp3Quality, tags);
        }

        internal void CaptureMp3Encoding(Mp3EncodingOptions options)
        {
            DownloadMp3Mode = options.Mode.ToString();
            DownloadMp3BitrateKbps = options.BitrateKbps;
            DownloadMp3Quality = options.Quality;
            DownloadMp3TagMode = options.TagMode.ToString();
        }

        internal DownloadFileOptions RestoreDownloadFiles()
        {
            DownloadFolderRule folder;
            DownloadFileNameRule name;
            if (!Enum.TryParse(DownloadFolderMode, true, out folder)) folder = DownloadFolderRule.None;
            if (!Enum.TryParse(DownloadFileNameMode, true, out name)) name = DownloadFileNameRule.TitleArtist;
            return new DownloadFileOptions(folder, name, DownloadLyricsWithAudio, DownloadArtworkWithAudio);
        }

        internal void CaptureDownloadFiles(DownloadFileOptions options)
        {
            DownloadFolderMode = options.FolderRule.ToString();
            DownloadFileNameMode = options.FileNameRule.ToString();
            DownloadLyricsWithAudio = options.DownloadLyrics;
            DownloadArtworkWithAudio = options.DownloadArtwork;
        }
    }
}
