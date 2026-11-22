using System;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private async Task DownloadYouTubeVideoResultAsync(MusicItem item)
        {
            if (busy || closing || !IsYouTubeVideoResult(item)) return;
            string destination = outputDir;
            await RunOperationAsync("Downloading video: {0}", async token =>
            {
                bool receiving = true;
                try
                {
                    await Task.Run(() => service.DownloadYouTubeVideoAsync(item, destination, token,
                        (received, total) => Ui(delegate
                        {
                            if (receiving && !closing && !token.IsCancellationRequested)
                                ShowVideoDownloadProgress(received, total);
                        })), token);
                    if (!closing)
                    {
                        RefreshDownloadedVideoLibrary();
                        SetStatus("Video saved. See Downloaded videos in Local & Downloads.", false);
                    }
                }
                finally { receiving = false; }
            }, false, item.Title);
        }

        private void ShowVideoDownloadProgress(long received, long total)
        {
            if (total > 0)
            {
                int percent = (int)Math.Max(0, Math.Min(99, Math.Floor(100.0 * received / total)));
                if (transferProgress.Style != ProgressBarStyle.Continuous)
                    transferProgress.Style = ProgressBarStyle.Continuous;
                if (percent > transferProgress.Value) transferProgress.Value = percent;
                SetTransfer("Downloading video · {0}%", transferProgress.Value);
            }
            else if (received > 0) SetTransfer("Downloading video · {0}", FormatBytes(received));
        }
    }
}

