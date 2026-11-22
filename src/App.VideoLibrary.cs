using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private const string DownloadedVideosPage = "DownloadedVideos";
        private const int VideoPosterLimit = 48;
        private readonly LibraryTabButton downloadedVideoTab = new LibraryTabButton { Name = "DownloadedVideosTab" };
        private readonly Dictionary<string, Image> downloadedVideoPosters = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> requestedVideoPosters = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Queue<string> videoPosterOrder = new Queue<string>();
        private Panel downloadedVideoLibrary;
        private SmoothResultsGrid videoList;
        private Label videoLibraryEmpty;
        private CancellationTokenSource videoPosterLoader;
        private bool videoPosterLoadPosted;
        private bool IsVideoLibraryPage { get { return libraryPage == DownloadedVideosPage; } }

        private void BuildDownloadedVideoLibrary(Panel host)
        {
            ConfigureButton(downloadedVideoTab, "Downloaded videos", false, delegate { ShowLibraryPage(DownloadedVideosPage); });
            downloadedVideoLibrary = new Panel { Name = "DownloadedVideoLibrary", Dock = DockStyle.Fill, Visible = false };
            videoList = new SmoothResultsGrid
            {
                Name = "DownloadedVideoList", Dock = DockStyle.Fill, ReadOnly = true, MultiSelect = false,
                AutoGenerateColumns = false, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false, AllowUserToResizeColumns = false, RowHeadersVisible = false,
                EnableHeadersVisualStyles = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                CellBorderStyle = DataGridViewCellBorderStyle.None, BorderStyle = BorderStyle.None,
                ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None
            };
            videoList.Columns.Add(new DataGridViewTextBoxColumn
            {
                Name = "VideoTitle", AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                SortMode = DataGridViewColumnSortMode.NotSortable
            });
            foreach (string name in new[] { "VideoDuration", "VideoSize", "VideoDate" })
                videoList.Columns.Add(new DataGridViewTextBoxColumn { Name = name, SortMode = DataGridViewColumnSortMode.NotSortable });
            videoList.Columns.Add(new RoundedWorkspaceButtonColumn { Name = "PlayDownloadedVideo", UseColumnTextForButtonValue = true });
            videoList.CellContentClick += delegate(object sender, DataGridViewCellEventArgs e)
            {
                if (e.ColumnIndex >= 0 && videoList.Columns[e.ColumnIndex].Name == "PlayDownloadedVideo")
                    PlayVideoLibraryRow(e.RowIndex);
            };
            videoList.CellDoubleClick += delegate(object sender, DataGridViewCellEventArgs e)
            {
                if (e.ColumnIndex >= 0 && videoList.Columns[e.ColumnIndex].Name != "PlayDownloadedVideo")
                    PlayVideoLibraryRow(e.RowIndex);
            };
            videoList.RowDialogKey += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Enter || videoList.CurrentRow == null) return;
                e.Handled = true;
                PlayVideoLibraryRow(videoList.CurrentRow.Index);
            };
            videoList.SizeChanged += delegate { FitVideoColumns(); QueueVisibleVideoPosters(); };
            videoList.Scroll += delegate { QueueVisibleVideoPosters(); };
            videoList.CellPainting += PaintVideoTitle;
            downloadedVideoLibrary.VisibleChanged += delegate
            {
                if (downloadedVideoLibrary.Visible) QueueVisibleVideoPosters();
                else ClearVideoPosters();
            };
            downloadedVideoLibrary.Disposed += delegate { ClearVideoPosters(); };
            videoLibraryEmpty = new Label
            {
                Name = "DownloadedVideoEmpty", Tag = "muted", Dock = DockStyle.Fill,
                TextAlign = ContentAlignment.MiddleCenter
            };
            downloadedVideoLibrary.Controls.Add(videoList);
            downloadedVideoLibrary.Controls.Add(videoLibraryEmpty);
            host.Controls.Add(downloadedVideoLibrary);
        }

        private void RefreshDownloadedVideoLibrary()
        {
            if (videoList == null) return;
            RefreshLocalLibraryTabCaptions();
            if (!IsVideoLibraryPage) return;
            ClearVideoPosters();
            var videos = service.VideoDownloads.Read();
            var previous = videoList.CurrentRow == null ? null : videoList.CurrentRow.Tag as DownloadedVideoRecord;
            string previousPath = previous == null ? null : previous.FilePath;
            videoList.BeginRowsUpdate();
            try
            {
                videoList.Rows.Clear();
                foreach (DownloadedVideoRecord video in videos)
                {
                    var date = video.CompletedUtc == default(DateTime) ? "—"
                        : video.CompletedUtc.ToLocalTime().ToString("d", CultureInfo.CurrentCulture);
                    var row = videoList.Rows[videoList.Rows.Add(video.Title,
                        video.DurationSeconds.HasValue ? FormatPlaybackTime(video.DurationSeconds.Value) : "—",
                        video.FileBytes > 0 ? FormatBytes(video.FileBytes) : "—", date)];
                    row.Tag = video;
                    row.Cells[0].ToolTipText = video.Title;
                    if (String.Equals(previousPath, video.FilePath, StringComparison.OrdinalIgnoreCase))
                        videoList.CurrentCell = row.Cells[0];
                }
            }
            finally { videoList.EndRowsUpdate(); }
            videoList.Visible = videos.Count != 0;
            videoLibraryEmpty.Visible = videos.Count == 0;
            RefreshDownloadedVideoAppearance();
            QueueVisibleVideoPosters();
        }

        private void RefreshDownloadedVideoAppearance()
        {
            if (videoList == null) return;
            downloadedVideoLibrary.BackColor = videoLibraryEmpty.BackColor = LibraryCanvas;
            videoLibraryEmpty.ForeColor = LibraryMuted;
            videoLibraryEmpty.Text = I18n.T("No downloaded videos yet. Open a YouTube result’s More menu and choose Download music video.");
            videoList.AccessibleName = I18n.T("Downloaded videos");
            videoList.Font = WorkspaceFont(Math.Max(9, readingPoints - 4));
            palette.Apply(videoList);
            videoList.BackgroundColor = LibraryCanvas;
            videoList.RowsDefaultCellStyle.BackColor = LibraryCanvas;
            videoList.ColumnHeadersDefaultCellStyle.BackColor = LibraryCanvas;
            videoList.ColumnHeadersDefaultCellStyle.ForeColor = LibraryMuted;
            videoList.Columns["VideoTitle"].HeaderText = I18n.T("Video title");
            videoList.Columns["VideoDuration"].HeaderText = I18n.T("Duration");
            videoList.Columns["VideoSize"].HeaderText = I18n.T("Size");
            videoList.Columns["VideoDate"].HeaderText = I18n.T("Downloaded on");
            var play = (RoundedWorkspaceButtonColumn)videoList.Columns["PlayDownloadedVideo"];
            play.Palette = palette;
            play.HeaderText = I18n.T("Play");
            play.Text = I18n.T("Play");
            videoList.DefaultCellStyle.Padding = videoList.ColumnHeadersDefaultCellStyle.Padding = new Padding(DesignPixels(6), 0, DesignPixels(4), 0);
            int height = Math.Max(DesignPixels(46), videoList.Font.Height + DesignPixels(14));
            if (videoList.RowTemplate.Height != height)
            {
                videoList.RowTemplate.Height = height;
                foreach (DataGridViewRow row in videoList.Rows) row.Height = height;
            }
            FitVideoColumns();
        }

        private void FitVideoColumns()
        {
            if (videoList == null || videoList.Columns.Count != 5) return;
            // Keep the play control and the two media values visible at the smallest supported width.
            videoList.Columns["VideoDate"].Visible = videoList.ClientSize.Width >= DesignPixels(555);
            videoList.Columns["VideoDate"].Width = DesignPixels(118);
            videoList.Columns["VideoDuration"].Width = DesignPixels(72);
            videoList.Columns["VideoSize"].Width = DesignPixels(85);
            videoList.Columns["PlayDownloadedVideo"].Width = DesignPixels(76);
        }

        private void PaintVideoTitle(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || e.ColumnIndex != videoList.Columns["VideoTitle"].Index) return;
            var video = videoList.Rows[e.RowIndex].Tag as DownloadedVideoRecord;
            if (video == null) return;
            Rectangle bounds = e.CellBounds;
            var poster = new Rectangle(bounds.Left + DesignPixels(6), bounds.Top + (bounds.Height - DesignPixels(36)) / 2,
                DesignPixels(64), DesignPixels(36));
            e.Paint(e.ClipBounds, DataGridViewPaintParts.Background | DataGridViewPaintParts.SelectionBackground |
                DataGridViewPaintParts.Border);
            Image image;
            if (downloadedVideoPosters.TryGetValue(video.FilePath, out image))
            {
                float scale = Math.Max((float)poster.Width / image.Width, (float)poster.Height / image.Height);
                float sourceWidth = poster.Width / scale, sourceHeight = poster.Height / scale;
                InterpolationMode previous = e.Graphics.InterpolationMode;
                e.Graphics.InterpolationMode = InterpolationMode.HighQualityBilinear;
                e.Graphics.DrawImage(image, poster, (image.Width - sourceWidth) / 2, (image.Height - sourceHeight) / 2,
                    sourceWidth, sourceHeight, GraphicsUnit.Pixel);
                e.Graphics.InterpolationMode = previous;
            }
            else
            {
                using (var fill = new SolidBrush(palette.Alternate)) e.Graphics.FillRectangle(fill, poster);
                int side = DesignPixels(17);
                var glyph = new RectangleF(poster.Left + (poster.Width - side) / 2f, poster.Top + (poster.Height - side) / 2f, side, side);
                PlayerArt.Draw(e.Graphics, PlayerGlyph.Play, glyph, palette.Muted);
            }
            int textLeft = poster.Right + DesignPixels(9);
            var text = new Rectangle(textLeft, bounds.Top, Math.Max(0, bounds.Right - textLeft - DesignPixels(4)), bounds.Height);
            if (text.Width > 0)
            {
                bool selected = (e.State & DataGridViewElementStates.Selected) != 0;
                TextRenderer.DrawText(e.Graphics, video.Title, e.CellStyle.Font ?? videoList.Font, text,
                    selected ? e.CellStyle.SelectionForeColor : e.CellStyle.ForeColor,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine |
                    TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
            }
            e.Paint(e.ClipBounds, DataGridViewPaintParts.Focus);
            e.Handled = true;
        }

        private void ClearVideoPosters()
        {
            var active = videoPosterLoader;
            videoPosterLoader = null;
            if (active != null) active.Cancel();
            foreach (Image image in downloadedVideoPosters.Values) image.Dispose();
            downloadedVideoPosters.Clear();
            requestedVideoPosters.Clear();
            videoPosterOrder.Clear();
        }

        private void QueueVisibleVideoPosters()
        {
            if (closing || videoPosterLoadPosted || videoPosterLoader != null || !IsHandleCreated ||
                videoList == null || !videoList.Visible || !IsVideoLibraryPage) return;
            videoPosterLoadPosted = true;
            BeginInvoke(new Action(delegate
            {
                videoPosterLoadPosted = false;
                LoadVisibleVideoPosters();
            }));
        }

        private async void LoadVisibleVideoPosters()
        {
            if (closing || videoPosterLoader != null || !IsVideoLibraryPage || !videoList.Visible) return;
            var current = new CancellationTokenSource();
            videoPosterLoader = current;
            try
            {
                int index;
                while (!current.IsCancellationRequested && (index = UnrequestedVisibleVideo()) >= 0)
                {
                    var video = (DownloadedVideoRecord)videoList.Rows[index].Tag;
                    string path = video.FilePath;
                    requestedVideoPosters.Add(path);
                    Image image;
                    try { image = await GetDownloadedVideoPosterAsync(video, current.Token); }
                    catch (OperationCanceledException) { return; }
                    catch (Exception error) { Debug.WriteLine(error); continue; }
                    if (image == null) continue;
                    if (current.IsCancellationRequested || closing || !IsVideoLibraryPage || !videoList.Visible)
                    {
                        image.Dispose();
                        return;
                    }
                    if (videoPosterOrder.Count >= VideoPosterLimit)
                    {
                        string oldest = videoPosterOrder.Dequeue();
                        downloadedVideoPosters[oldest].Dispose();
                        downloadedVideoPosters.Remove(oldest);
                        requestedVideoPosters.Remove(oldest);
                    }
                    downloadedVideoPosters.Add(path, image);
                    videoPosterOrder.Enqueue(path);
                    videoList.InvalidateColumn(videoList.Columns["VideoTitle"].Index);
                }
            }
            finally
            {
                if (ReferenceEquals(videoPosterLoader, current)) videoPosterLoader = null;
                current.Dispose();
            }
        }

        private int UnrequestedVisibleVideo()
        {
            int start = videoList.FirstDisplayedScrollingRowIndex;
            if (start < 0) return -1;
            int end = Math.Min(videoList.Rows.Count, start + videoList.DisplayedRowCount(true));
            for (int index = start; index < end; index++)
            {
                var video = videoList.Rows[index].Tag as DownloadedVideoRecord;
                if (video != null && !requestedVideoPosters.Contains(video.FilePath)) return index;
            }
            return -1;
        }

        private void PlayVideoLibraryRow(int rowIndex)
        {
            if (!IsVideoLibraryPage || closing || rowIndex < 0 || rowIndex >= videoList.Rows.Count) return;
            var video = videoList.Rows[rowIndex].Tag as DownloadedVideoRecord;
            if (video == null || !File.Exists(video.FilePath))
            {
                SetStatus("The downloaded video file is missing.", true);
                return;
            }
            try { OpenDownloadedVideo(video); }
            catch (Exception error) { SetStatus("Operation failed: {0}", true, error.Message); }
        }
    }
}
