// YRT-GPT. Optional companion files are saved alongside completed audio.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;

namespace YrtMusic
{
    public sealed partial class MusicService
    {
        private async Task<string> SaveDownloadCompanionsAsync(MusicItem item, AudioConversionService.Export export,
            DownloadFileOptions files, CancellationToken token)
        {
            var notices = new List<string>();
            if (files.DownloadArtwork)
            {
                try
                {
                    if (!await SaveDownloadArtworkAsync(item, export, token).ConfigureAwait(false))
                        notices.Add(I18n.T("Album artwork was not available."));
                }
                catch (Exception)
                {
                    notices.Add(I18n.T("Album artwork could not be saved."));
                }
            }
            if (files.DownloadLyrics)
            {
                try
                {
                    token.ThrowIfCancellationRequested();
                    using (ExperimentalLyricsClient client = CreateLyricsDownloadClient())
                    {
                        ExperimentalLyricsResult result = await client.DownloadCompanionAsync(item, export.Path,
                            PlaybackLyricsCacheRoot, token).ConfigureAwait(false);
                        if (result.Status == ExperimentalLyricsStatus.NotFound) notices.Add(I18n.T("Lyrics not found"));
                        else if (result.Status != ExperimentalLyricsStatus.Found) notices.Add(I18n.T("Lyrics source is unavailable."));
                    }
                }
                catch (Exception)
                {
                    notices.Add(I18n.T("Could not save lyrics."));
                }
            }
            return String.Join(" ", notices);
        }

        private async Task<bool> SaveDownloadArtworkAsync(MusicItem item, AudioConversionService.Export export, CancellationToken token)
        {
            byte[] picture = export.Picture;
            string mimeType = export.PictureMime;
            if (picture == null)
            {
                string address = GetTrackArtwork(item);
                if (address == null) return false;
                picture = await TrackArtworkImage.DownloadOriginalAsync(address, token).ConfigureAwait(false);
                if (picture == null) return false;
                using (Bitmap checkedImage = TrackArtworkImage.Decode(picture))
                    if (checkedImage == null) return false;
                mimeType = picture[0] == 0x89 ? "image/png" : "image/jpeg";
            }
            string extension = mimeType == "image/png" ? ".png" : ".jpg";
            DownloadFileOptions.WriteCompanion(Path.ChangeExtension(export.Path, extension), picture, token);
            return true;
        }
    }
}
