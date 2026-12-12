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
            await RunWorkspaceOperationAsync("Search", "Downloading video: {0}", async token =>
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
                        SetWorkspaceStatus("Search", "Video saved. See Downloaded videos in Local & Downloads.", false);
                    }
                }
                finally { receiving = false; }
            }, false, item.Title);
        }

        private void ShowVideoDownloadProgress(long received, long total)
        {
            SetTransferBar(received, total);
            SetTransfer("Downloading video · {0} / {1}", TransferReceivedSize(received, total), TransferTotalSize(received, total));
        }
    }
}

