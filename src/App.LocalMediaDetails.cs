// YRT-GPT. Read media details on demand for the visible local library rows.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private enum LocalFilePresence { Unavailable, Missing, Present }

        private sealed class LocalMediaDetails
        {
            internal LocalFilePresence Presence;
            internal long Size;
            internal long Modified, Created;
            internal double Duration;
            internal string Album;
            internal int PictureStream = -1;
            internal bool ArtworkRead;
            internal Bitmap Artwork;
            internal DateTime CheckedUtc, NextProbeUtc;

            internal void CopyMetadata(LocalMediaDetails previous)
            {
                Duration = previous.Duration;
                Album = previous.Album;
                PictureStream = previous.PictureStream;
                ArtworkRead = previous.ArtworkRead;
                Artwork = previous.Artwork;
                NextProbeUtc = previous.NextProbeUtc;
            }
        }

        private readonly Dictionary<string, LocalMediaDetails> localMediaDetails =
            new Dictionary<string, LocalMediaDetails>(StringComparer.OrdinalIgnoreCase);
        private System.Windows.Forms.Timer localMediaTimer;
        private CancellationTokenSource localMediaScan;
        private bool localMediaRefreshRequested;
        private const int MaximumLocalArtworkEntries = 128;

        private bool IsSavedMediaPage { get { return libraryPage == "Local" || libraryPage == "Downloaded"; } }
        private bool IsLocalMediaViewVisible { get { return IsSavedMediaPage && results.Visible && !closing; } }

        private Bitmap FindLocalMediaArtwork(MusicItem item)
        {
            LocalMediaDetails details;
            return item != null && !String.IsNullOrEmpty(item.FilePath) &&
                localMediaDetails.TryGetValue(item.FilePath, out details) ? details.Artwork : null;
        }

        private void BuildLocalMediaColumns()
        {
            DataGridViewColumn duration = results.Columns["Duration"];
            var size = new DataGridViewTextBoxColumn { Name = "Size", HeaderText = "Size", MinimumWidth = 75,
                ReadOnly = true, Visible = false, FillWeight = 10, SortMode = DataGridViewColumnSortMode.NotSortable };
            results.Columns.Insert(duration.Index + 1, size);
            var album = new DataGridViewTextBoxColumn { Name = "Album", HeaderText = "Album", MinimumWidth = 90,
                ReadOnly = true, Visible = false, FillWeight = 20, SortMode = DataGridViewColumnSortMode.NotSortable };
            results.Columns.Insert(duration.Index, album);
            localMediaTimer = new System.Windows.Forms.Timer();
            localMediaTimer.Tick += async delegate { await RefreshLocalMediaDetailsAsync(); };
            results.Scroll += delegate(object sender, ScrollEventArgs e)
            {
                if (e.ScrollOrientation == ScrollOrientation.VerticalScroll) ScheduleLocalMediaDetails();
            };
            results.SizeChanged += delegate { ScheduleLocalMediaDetails(); };
            results.VisibleChanged += delegate { ScheduleLocalMediaDetails(); };
        }

        private void RefreshLocalMediaColumns()
        {
            results.Columns["Size"].Visible = IsSavedMediaPage || libraryPage == "Active";
            results.Columns["Album"].Visible = IsSavedMediaPage;
            ScheduleLocalMediaDetails();
        }

        private void FormatLocalMediaCell(DataGridViewCellFormattingEventArgs e, MusicItem item)
        {
            string column = results.Columns[e.ColumnIndex].Name;
            if (column != "Duration" && column != "Size" && column != "Album") return;
            LocalMediaDetails details = null;
            if (IsSavedMediaPage && !String.IsNullOrEmpty(item.FilePath))
                localMediaDetails.TryGetValue(item.FilePath, out details);
            if (column == "Duration")
                e.Value = DurationText(IsSavedMediaPage ? (details == null ? 0 : details.Duration) : item.DurationSeconds);
            else if (column == "Album")
                e.Value = details == null ? "" : details.Album ?? "";
            else if (libraryPage == "Active" && item.TotalBytes > 0)
                e.Value = FormatBytes(item.TotalBytes);
            else
                e.Value = details == null || details.Presence != LocalFilePresence.Present ? "—" : FormatBytes(details.Size);
            e.FormattingApplied = true;
        }

        private void ScheduleLocalMediaDetails()
        {
            if (localMediaTimer == null) return;
            localMediaTimer.Stop();
            if (!IsLocalMediaViewVisible)
            {
                if (localMediaScan != null) localMediaScan.Cancel();
                return;
            }
            if (localMediaScan != null)
            {
                localMediaRefreshRequested = true;
                return;
            }
            localMediaTimer.Interval = 120;
            localMediaTimer.Start();
        }

        private async Task RefreshLocalMediaDetailsAsync()
        {
            if (localMediaTimer == null) return;
            localMediaTimer.Stop();
            if (!IsLocalMediaViewVisible || localMediaScan != null) return;
            string[] paths = VisibleMediaRows()
                .Select(row => libraryItems[row].FilePath)
                .Where(path => !String.IsNullOrWhiteSpace(path))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            using (var scan = new CancellationTokenSource())
            {
                localMediaScan = scan;
                localMediaRefreshRequested = false;
                try
                {
                    for (int i = 0; i < paths.Length && !localMediaRefreshRequested; i += 2)
                    {
                        Task read = RefreshMediaPathAsync(paths[i], scan.Token);
                        if (i + 1 < paths.Length)
                            await Task.WhenAll(read, RefreshMediaPathAsync(paths[i + 1], scan.Token));
                        else await read;
                    }
                    var retained = localMediaDetails.OrderByDescending(x => x.Value.CheckedUtc).ToArray();
                    foreach (var stale in retained.Skip(512))
                    {
                        if (stale.Value.Artwork != null) stale.Value.Artwork.Dispose();
                        localMediaDetails.Remove(stale.Key);
                    }
                    foreach (var stale in retained.Take(512).Where(x => x.Value.Artwork != null).Skip(MaximumLocalArtworkEntries))
                    {
                        stale.Value.Artwork.Dispose();
                        stale.Value.Artwork = null;
                        stale.Value.ArtworkRead = false;
                    }
                }
                catch (OperationCanceledException) { }
                finally
                {
                    localMediaScan = null;
                    if (localMediaTimer != null && IsLocalMediaViewVisible)
                    {
                        localMediaTimer.Interval = localMediaRefreshRequested ? 120 : 2500;
                        localMediaTimer.Start();
                    }
                }
            }
        }

        private int[] VisibleMediaRows()
        {
            if (results.RowCount == 0) return new int[0];
            int first = results.FirstDisplayedScrollingRowIndex;
            int count = first < 0 ? 0 : Math.Min(results.DisplayedRowCount(true), Math.Min(results.RowCount, libraryItems.Count) - first);
            return count > 0 ? Enumerable.Range(first, count).ToArray() : new int[0];
        }

        private async Task RefreshMediaPathAsync(string path, CancellationToken token)
        {
            LocalMediaDetails previous;
            localMediaDetails.TryGetValue(path, out previous);
            LocalMediaDetails current = await Task.Run(() => ReadLocalFileStamp(path), token);
            if (token.IsCancellationRequested || !IsLocalMediaViewVisible) return;

            if (SameLocalMediaFile(current, previous)) current.CopyMetadata(previous);

            // Size and presence do not wait for the media probe.
            PublishLocalMediaDetails(path, current);

            if (current.Presence != LocalFilePresence.Present) return;
            if (current.Duration > 0 || current.NextProbeUtc > DateTime.UtcNow)
            {
                await RefreshLocalMediaArtworkAsync(path, current, token);
                return;
            }
            double duration = 0;
            string album = current.Album;
            int pictureStream = current.PictureStream;
            try
            {
                using (var probe = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    probe.CancelAfter(TimeSpan.FromSeconds(6));
                    AudioMetadata metadata = await Task.Run(() => service.ReadLocalMetadataAsync(path, probe.Token), probe.Token);
                    if (!String.IsNullOrWhiteSpace(metadata.Codec))
                    {
                        double seconds = metadata.DurationSeconds;
                        if (seconds > 0 && !Double.IsNaN(seconds) && !Double.IsInfinity(seconds)) duration = seconds;
                        metadata.Tags.TryGetValue("album", out album);
                        if (metadata.Width > 0 && metadata.Height > 0 && metadata.Width <= 8192 && metadata.Height <= 8192 &&
                            (long)metadata.Width * metadata.Height <= 32000000) pictureStream = metadata.PictureStream;
                    }
                }
            }
            catch (OperationCanceledException) { token.ThrowIfCancellationRequested(); }
            catch (Exception error)
            {
                if (!(error is ArgumentException || error is IOException || error is InvalidDataException || error is UnauthorizedAccessException ||
                    error is System.ComponentModel.Win32Exception || error is InvalidOperationException || error is TimeoutException ||
                    error is FormatException || error is NotSupportedException)) throw;
            }
            if (token.IsCancellationRequested || !IsLocalMediaViewVisible) return;

            LocalMediaDetails confirmed = await Task.Run(() => ReadLocalFileStamp(path), token);
            if (SameLocalMediaFile(current, confirmed))
            {
                confirmed.CopyMetadata(current);
                confirmed.Duration = duration;
                confirmed.Album = album;
                confirmed.PictureStream = pictureStream;
                confirmed.NextProbeUtc = DateTime.UtcNow.AddMinutes(1);
            }
            if (token.IsCancellationRequested || !IsLocalMediaViewVisible) return;
            PublishLocalMediaDetails(path, confirmed);
            await RefreshLocalMediaArtworkAsync(path, confirmed, token);
        }

        private async Task RefreshLocalMediaArtworkAsync(string path, LocalMediaDetails current, CancellationToken token)
        {
            if (current.ArtworkRead || current.PictureStream < 0) return;
            Bitmap image = null;
            try
            {
                using (var deadline = CancellationTokenSource.CreateLinkedTokenSource(token))
                {
                    deadline.CancelAfter(TimeSpan.FromSeconds(4));
                    try { image = await Task.Run(() => service.ReadLocalThumbnailAsync(path, current.PictureStream, deadline.Token), deadline.Token); }
                    catch (OperationCanceledException) { token.ThrowIfCancellationRequested(); }
                    catch (Exception error)
                    {
                        if (!(error is ArgumentException || error is IOException || error is InvalidDataException ||
                            error is UnauthorizedAccessException || error is System.ComponentModel.Win32Exception ||
                            error is System.Runtime.InteropServices.ExternalException || error is InvalidOperationException ||
                            error is TimeoutException || error is NotSupportedException)) throw;
                    }
                }
                if (token.IsCancellationRequested || !IsLocalMediaViewVisible) return;
                LocalMediaDetails confirmed = await Task.Run(() => ReadLocalFileStamp(path), token);
                if (token.IsCancellationRequested || !IsLocalMediaViewVisible || !SameLocalMediaFile(current, confirmed)) return;
                confirmed.CopyMetadata(current);
                confirmed.ArtworkRead = true;
                confirmed.Artwork = image;
                image = null;
                PublishLocalMediaDetails(path, confirmed);
            }
            finally { if (image != null) image.Dispose(); }
        }

        private static LocalMediaDetails ReadLocalFileStamp(string path)
        {
            var details = new LocalMediaDetails { CheckedUtc = DateTime.UtcNow };
            try
            {
                var file = new FileInfo(path);
                details.Size = file.Length;
                details.Modified = file.LastWriteTimeUtc.Ticks;
                details.Created = file.CreationTimeUtc.Ticks;
                details.Presence = LocalFilePresence.Present;
            }
            catch (FileNotFoundException) { details.Presence = LocalFilePresence.Missing; }
            catch (DirectoryNotFoundException) { details.Presence = LocalFilePresence.Missing; }
            catch (Exception error)
            {
                if (!(error is ArgumentException || error is IOException ||
                    error is UnauthorizedAccessException || error is NotSupportedException || error is System.Security.SecurityException)) throw;
            }
            return details;
        }

        private static bool SameLocalMediaFile(LocalMediaDetails first, LocalMediaDetails second)
        {
            return first != null && second != null && first.Presence == LocalFilePresence.Present &&
                second.Presence == LocalFilePresence.Present && first.Size == second.Size &&
                first.Modified == second.Modified && first.Created == second.Created;
        }

        private void PublishLocalMediaDetails(string path, LocalMediaDetails details)
        {
            LocalMediaDetails previous;
            localMediaDetails.TryGetValue(path, out previous);
            bool changed = previous == null || previous.Presence != details.Presence ||
                previous.Size != details.Size || previous.Duration != details.Duration || previous.Album != details.Album;
            Bitmap replaced = previous == null ? null : previous.Artwork;
            bool artworkChanged = replaced != details.Artwork;
            localMediaDetails[path] = details;
            if (artworkChanged && replaced != null) replaced.Dispose();
            if (!changed && !artworkChanged && details.Presence == LocalFilePresence.Unavailable) return;
            foreach (int row in VisibleMediaRows())
            {
                MusicItem item = libraryItems[row];
                if (!String.Equals(item.FilePath, path, StringComparison.OrdinalIgnoreCase)) continue;
                string state = item.State;
                if (details.Presence == LocalFilePresence.Missing) state = "Missing file";
                else if (details.Presence == LocalFilePresence.Present && state == "Missing file") state = "Completed";
                if (state != item.State)
                {
                    item.State = state;
                    results.InvalidateCell(results.Columns["State"].Index, row);
                }
                if (changed)
                {
                    results.InvalidateCell(results.Columns["Duration"].Index, row);
                    results.InvalidateCell(results.Columns["Size"].Index, row);
                    results.InvalidateCell(results.Columns["Album"].Index, row);
                    results.InvalidateCell(results.Columns["LocalAvailable"].Index, row);
                }
                if (artworkChanged) results.InvalidateCell(results.Columns["Title"].Index, row);
            }
            if (artworkChanged && currentTrack != null &&
                String.Equals(currentTrack.FilePath, path, StringComparison.OrdinalIgnoreCase))
            {
                UpdateNowPlayingArtwork(playerCover, currentTrack);
                if (lyricsDisplayOpen) RefreshLyricsDisplayCover(currentTrack);
            }
        }

        private void DisposeLocalMediaDetails()
        {
            if (localMediaTimer != null)
            {
                localMediaTimer.Dispose();
                localMediaTimer = null;
            }
            if (localMediaScan != null) localMediaScan.Cancel();
            foreach (LocalMediaDetails details in localMediaDetails.Values)
                if (details.Artwork != null) details.Artwork.Dispose();
            localMediaDetails.Clear();
        }
    }

    public sealed partial class MusicService
    {
        internal Task<AudioMetadata> ReadLocalMetadataAsync(string file, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string probe = youtube.ValidateExecutable("ffprobe.exe");
            token.ThrowIfCancellationRequested();
            return AudioMetadata.ReadFileAsync(file, probe, token);
        }

        internal async Task<Bitmap> ReadLocalThumbnailAsync(string file, int pictureStream, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            string ffmpeg = youtube.ValidateExecutable("ffmpeg.exe");
            token.ThrowIfCancellationRequested();
            byte[] image = await AudioMetadata.ReadFileThumbnailAsync(file, pictureStream, ffmpeg, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            return TrackArtworkImage.Decode(image);
        }
    }
}
