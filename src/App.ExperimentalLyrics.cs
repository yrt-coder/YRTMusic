// YRT-GPT. Explicit independent test mode only; never enabled by a saved setting.
using System;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private bool experimentalLyricsEnabled;
        private long experimentalLyricsGeneration = -1;
        private CancellationTokenSource experimentalLyricsCancellation;
        private ExperimentalLyricsClient experimentalLyricsClient;
        private Form experimentalLyricsNotice;
        private Func<MusicItem, string, CancellationToken, Task<ExperimentalLyricsResult>> experimentalLyricsFetchOverride;

        internal void SetExperimentalLyricsMode(bool enabled)
        {
            experimentalLyricsEnabled = enabled;
            if (!enabled) CancelExperimentalLyrics();
        }

        private async void ObserveExperimentalLyrics(PlaybackSnapshot snapshot)
        {
            if (!experimentalLyricsEnabled || snapshot == null || closing || IsDisposed || Disposing) return;
            if (experimentalLyricsCancellation != null && snapshot.Generation != experimentalLyricsGeneration) CancelExperimentalLyrics();
            if (snapshot.State == "Stopped" || snapshot.State == "Failed" || snapshot.State == "Ended")
            { CancelExperimentalLyrics(); return; }
            if (snapshot.State != "Playing" || currentTrack == null || String.IsNullOrEmpty(snapshot.Url)) return;
            if (snapshot.Generation == experimentalLyricsGeneration) return;
            CancelExperimentalLyrics();
            experimentalLyricsGeneration = snapshot.Generation;
            long generation = snapshot.Generation;
            MusicItem item = new MusicItem { ProviderId = currentTrack.ProviderId, SourceId = currentTrack.SourceId,
                SourcePage = currentTrack.SourcePage, Title = currentTrack.Title, Artist = currentTrack.Artist };
            if (!AudioSources.IsGequhai(item) && !AudioSources.IsYouTube(item)) return;
            string root = audioCacheRoot;
            if (String.IsNullOrWhiteSpace(root)) return;
            CancellationTokenSource pending = new CancellationTokenSource();
            experimentalLyricsCancellation = pending;
            try
            {
                if (experimentalLyricsClient == null && experimentalLyricsFetchOverride == null)
                    experimentalLyricsClient = new ExperimentalLyricsClient(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Components", "YouTube"));
                ExperimentalLyricsResult result = experimentalLyricsFetchOverride == null
                    ? await experimentalLyricsClient.FetchAsync(item, root, pending.Token)
                    : await experimentalLyricsFetchOverride(item, root, pending.Token);
                if (pending.IsCancellationRequested || !experimentalLyricsEnabled || closing || IsDisposed || Disposing ||
                    playback == null || playback.Generation != generation || playback.State != "Playing" ||
                    !String.Equals(root, audioCacheRoot, StringComparison.OrdinalIgnoreCase)) return;
                if (result.Status == ExperimentalLyricsStatus.NotFound)
                {
                    using (Form dialog = CreateLyricsNoticeWindow())
                    {
                        experimentalLyricsNotice = dialog;
                        dialog.ShowDialog(this);
                        if (Object.ReferenceEquals(experimentalLyricsNotice, dialog)) experimentalLyricsNotice = null;
                    }
                }
                else if (result.Status == ExperimentalLyricsStatus.Unavailable)
                    AppendHistory("Lyrics experiment: " + result.Detail);
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { if (!closing && !IsDisposed) AppendHistory("Lyrics experiment: " + error.Message); }
            finally
            {
                if (Object.ReferenceEquals(experimentalLyricsCancellation, pending)) experimentalLyricsCancellation = null;
                pending.Dispose();
            }
        }

        private Form CreateLyricsNoticeWindow()
        {
            Form dialog = CreateProductDialog("Lyrics", "ExperimentalLyricsNotice");
            dialog.ClientSize = new Size(Math.Min(Screen.FromControl(this).WorkingArea.Width - 100, Font.Height * 18), Font.Height * 7);
            Label message = new Label { Name = "LyricsNotFoundMessage", Text = I18n.T("Lyrics not found"), Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter };
            Button ok = ProductButton("OK", "LyricsNoticeOK"); ok.DialogResult = DialogResult.OK;
            FlowLayoutPanel bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
            bottom.Controls.Add(ok); dialog.Controls.Add(message); dialog.Controls.Add(bottom);
            dialog.AcceptButton = dialog.CancelButton = ok;
            palette.Apply(dialog); return dialog;
        }

        private void CancelExperimentalLyrics()
        {
            CancellationTokenSource pending = experimentalLyricsCancellation;
            experimentalLyricsCancellation = null;
            if (pending != null) try { pending.Cancel(); } catch (ObjectDisposedException) { }
            if (experimentalLyricsNotice != null && !experimentalLyricsNotice.IsDisposed) experimentalLyricsNotice.Close();
            experimentalLyricsNotice = null;
        }

        private void DisposeExperimentalLyrics()
        {
            CancelExperimentalLyrics();
            if (experimentalLyricsClient != null) { experimentalLyricsClient.Dispose(); experimentalLyricsClient = null; }
        }
    }
}
