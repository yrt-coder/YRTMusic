// YRT-GPT. Explicit user-initiated lyrics downloads use their own destination.
using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private string lyricsDownloadFolder;
        private ExperimentalLyricsClient lyricsDownloadClient;
        private CancellationTokenSource lyricsDownloadCancellation;
        private Func<MusicItem, string, CancellationToken, Task<ExperimentalLyricsResult>> lyricsDownloadOverride;
        private bool lyricsNotFoundPending;

        private string LyricsDownloadFolder
        {
            get
            {
                return String.IsNullOrWhiteSpace(lyricsDownloadFolder)
                    ? Environment.GetFolderPath(Environment.SpecialFolder.MyMusic, Environment.SpecialFolderOption.DoNotVerify)
                    : lyricsDownloadFolder;
            }
            set { lyricsDownloadFolder = String.IsNullOrWhiteSpace(value) ? null : Path.GetFullPath(value); }
        }

        private static bool CanDownloadLyrics(MusicItem item)
        {
            return item != null && (AudioSources.IsGequhai(item) || AudioSources.IsYouTube(item));
        }

        private async Task DownloadLyricsAsync(MusicItem item)
        {
            if (closing || IsDisposed || Disposing) return;
            if (!CanDownloadLyrics(item))
            {
                SetStatus("This song has no supported lyrics source.", false);
                return;
            }
            if (lyricsDownloadCancellation != null)
            {
                SetStatus("Downloading lyrics…", false);
                return;
            }
            string directory = LyricsDownloadFolder;
            if (String.IsNullOrWhiteSpace(directory))
            {
                SetStatus("Could not save lyrics.", true);
                return;
            }
            using (var pending = new CancellationTokenSource())
            {
                lyricsDownloadCancellation = pending;
                SetStatus("Downloading lyrics…", false);
                try
                {
                    if (lyricsDownloadClient == null && lyricsDownloadOverride == null)
                        lyricsDownloadClient = service.CreateLyricsDownloadClient();
                    string cacheRoot = audioCacheRoot ?? Path.Combine(dataDir, "LyricsCache");
                    ExperimentalLyricsResult result = lyricsDownloadOverride == null
                        ? await lyricsDownloadClient.DownloadWithCacheAsync(item, directory, cacheRoot, pending.Token)
                        : await lyricsDownloadOverride(item, directory, pending.Token);
                    if (pending.IsCancellationRequested || closing || IsDisposed || Disposing) return;
                    if (result.Status == ExperimentalLyricsStatus.Found)
                        SetStatus("Lyrics saved to {0}.", false, result.Path);
                    else if (result.Status == ExperimentalLyricsStatus.NotFound)
                    {
                        SetStatus("Lyrics not found", false);
                        lyricsNotFoundPending = true;
                        ShowPendingLyricsNotice();
                    }
                    else if (result.RetryAfterSeconds.HasValue)
                        SetStatus("The lyrics source asked to wait {0} seconds. Try again later.", true, result.RetryAfterSeconds.Value);
                    else SetStatus("Lyrics source is unavailable.", true);
                }
                catch (OperationCanceledException) { }
                catch (Exception)
                {
                    if (!pending.IsCancellationRequested && !closing && !IsDisposed && !Disposing)
                        SetStatus("Could not save lyrics.", true);
                }
                finally
                {
                    lyricsDownloadCancellation = null;
                }
            }
        }

        private void ShowPendingLyricsNotice()
        {
            if (!lyricsNotFoundPending || !Visible || WindowState == FormWindowState.Minimized || closing || IsDisposed || Disposing) return;
            lyricsNotFoundPending = false;
            using (Form dialog = CreateLyricsNoticeWindow())
            {
                dialog.Name = "LyricsDownloadNotice";
                dialog.ShowDialog(this);
            }
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            if (lyricsNotFoundPending && IsHandleCreated && Visible && WindowState != FormWindowState.Minimized)
                BeginInvoke((MethodInvoker)ShowPendingLyricsNotice);
        }

        private void DisposeLyricsDownload()
        {
            lyricsNotFoundPending = false;
            if (lyricsDownloadCancellation != null) lyricsDownloadCancellation.Cancel();
            if (lyricsDownloadClient != null)
            {
                lyricsDownloadClient.Dispose();
                lyricsDownloadClient = null;
            }
        }
    }

    public sealed partial class MusicService
    {
        internal ExperimentalLyricsClient CreateLyricsDownloadClient()
        {
            string components = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Components", "YouTube");
            return new ExperimentalLyricsClient(components, gequhaiRequests);
        }
    }
}
