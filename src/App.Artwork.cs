// YRT-GPT. Load visible artwork and, in extended mode, prepare nearby tracks.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Net;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private sealed class ArtworkEntry
        {
            public Bitmap Image;
            public DateTime LastUsedUtc;
            public DateTime RetryAfterUtc;
        }

        private readonly CancellationTokenSource trackArtworkLifetime = new CancellationTokenSource();
        private CancellationTokenSource extendedArtworkCancellation, searchArtworkCancellation;
        private int searchArtworkFirstRow = -1;
        private readonly Dictionary<string, ArtworkEntry> trackArtworkCache = new Dictionary<string, ArtworkEntry>(StringComparer.Ordinal);
        private readonly HashSet<string> activeArtwork = new HashSet<string>(StringComparer.Ordinal);
        private const int StandardArtworkRequests = 2;
        private const int ExtendedArtworkProcesses = 8;
        private const int VisibleSearchArtworkProcesses = 8;
        // Use the remaining provider lane for the song currently playing.
        private const int VisibleArtworkMetadataLimit = 3;
        private readonly System.Windows.Forms.Timer viewportArtworkTimer = new System.Windows.Forms.Timer { Interval = 25 };
        private string trackArtworkDirectory;
        private const TextFormatFlags TrackTitleTextFlags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter |
            TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping;
        private int rowArtworkLoading;
        private bool playerArtworkLoading, trackArtworkDisposed;
        private CancellationTokenSource playerArtworkCancellation;
        private string currentArtworkIdentity, playerArtworkIdentity, playerArtworkCacheKey, activeArtworkMetadataIdentity;
        private int visibleArtworkMetadataLoading;
        private readonly Dictionary<string, CancellationTokenSource> artworkMetadataRequests =
            new Dictionary<string, CancellationTokenSource>(StringComparer.Ordinal);
        private int activeArtworkAttempts;
        private readonly System.Windows.Forms.Timer activeArtworkRetry = new System.Windows.Forms.Timer { Interval = 1400 };
        private readonly Dictionary<string, DateTime> artworkMetadataAttempts = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTime> artworkSourceWaitUntil = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        private int hoveredSongRow = -1, hoveredCoverRow = -1, hoveredActionColumn = -1, hoveredVideoRow = -1;
        private readonly System.Windows.Forms.Timer videoToolTipDelay = new System.Windows.Forms.Timer { Interval = 450 };
        private MusicItem paintedPlaybackTrack;
        private bool paintedPlaybackActive;
        private PictureBox nowPlayingArtworkTarget;
        private string nowPlayingArtworkImageKey;
        private Bitmap nowPlayingArtworkImage;

        private void InitializeTrackArtwork()
        {
            results.CellPainting += PaintTrackArtwork;
            results.CellMouseEnter += delegate(object sender, DataGridViewCellEventArgs e) { SetHoveredSongRow(e.RowIndex); };
            results.CellMouseMove += delegate(object sender, DataGridViewCellMouseEventArgs e)
            {
                SetHoveredSongRow(e.RowIndex);
                bool title = e.ColumnIndex == results.Columns["Title"].Index;
                bool cover = title && IsTrackCoverPosition(e.RowIndex, e.Location);
                SetHoveredCoverRow(cover ? e.RowIndex : -1);
                SetHoveredVideoRow(title && !cover && IsTrackVideoPosition(e.RowIndex, e.Location) ? e.RowIndex : -1);
                SetHoveredSongAction(e.RowIndex, IsSongActionPosition(e.RowIndex, e.ColumnIndex, e.Location) ? e.ColumnIndex : -1);
            };
            results.CellMouseLeave += delegate(object sender, DataGridViewCellEventArgs e)
            {
                if (e.RowIndex == hoveredCoverRow) SetHoveredCoverRow(-1);
                if (e.RowIndex == hoveredVideoRow) SetHoveredVideoRow(-1);
                if (e.ColumnIndex == hoveredActionColumn) SetHoveredSongAction(e.RowIndex, -1);
            };
            videoToolTipDelay.Tick += ShowSongVideoToolTip;
            results.MouseLeave += delegate { ClearSongRowHover(); };
            results.MouseMove += delegate(object sender, MouseEventArgs e)
            { if (results.HitTest(e.X, e.Y).RowIndex < 0) ClearSongRowHover(); };
            trackArtworkDirectory = System.IO.Path.Combine(dataDir, "artwork-cache");
            viewportArtworkTimer.Tick += delegate
            {
                viewportArtworkTimer.Stop();
                TryLoadActiveArtworkMetadata();
                FillArtworkPreload();
            };
            activeArtworkRetry.Tick += delegate
            {
                activeArtworkRetry.Stop();
                TryLoadActiveArtworkMetadata();
            };
            results.Scroll += delegate
            {
                ClearSongRowHover();
                if (results.Visible && libraryPage == "Search" && searchArtworkFirstRow >= 0 &&
                    Math.Abs(results.FirstDisplayedScrollingRowIndex - searchArtworkFirstRow) >= Math.Max(1, results.DisplayedRowCount(false)))
                    CancelSearchArtwork();
                QueueViewportArtwork();
            };
            results.DataSourceChanged += delegate { ClearSongRowHover(); CancelSearchArtwork(); QueueViewportArtwork(); };
            results.RowsAdded += delegate { QueueViewportArtwork(); };
            results.RowsRemoved += delegate { if (results.RowCount == 0) CancelSearchArtwork(); };
            results.SizeChanged += delegate { QueueViewportArtwork(); };
            results.VisibleChanged += delegate
            {
                if (!results.Visible) CancelSearchArtwork();
                QueueViewportArtwork();
            };
            results.KeyboardRowNavigation += ClearSongRowHover;
            searchSource.SelectedIndexChanged += delegate
            {
                if (trackArtworkDisposed || libraryPage != "Search") return;
                SetHoveredVideoRow(-1);
                CancelSearchArtwork();
                results.InvalidateColumn(results.Columns["Title"].Index);
                QueueViewportArtwork();
            };
            service.TrackArtworkFound += OnTrackArtworkFound;
        }

        private void SetHoveredCoverRow(int row)
        {
            if (row == hoveredCoverRow) return;
            int prior = hoveredCoverRow;
            hoveredCoverRow = row;
            UpdateSongRowCursor();
            int title = results.Columns["Title"].Index;
            if (prior >= 0 && prior < results.RowCount) results.InvalidateCell(title, prior);
            if (row >= 0 && row < results.RowCount) results.InvalidateCell(title, row);
        }

        private void SetHoveredVideoRow(int row)
        {
            if (trackArtworkDisposed || row == hoveredVideoRow) return;
            int prior = hoveredVideoRow;
            hoveredVideoRow = row;
            videoToolTipDelay.Stop();
            if (prior >= 0) tips.Hide(results);
            if (row >= 0) videoToolTipDelay.Start();
            UpdateSongRowCursor();
            int title = results.Columns["Title"].Index;
            if (prior >= 0 && prior < results.RowCount) results.InvalidateCell(title, prior);
            if (row >= 0 && row < results.RowCount) results.InvalidateCell(title, row);
        }

        private void ShowSongVideoToolTip(object sender, EventArgs e)
        {
            videoToolTipDelay.Stop();
            Point point = results.PointToClient(Cursor.Position);
            DataGridView.HitTestInfo hit = results.HitTest(point.X, point.Y);
            int title = results.Columns["Title"].Index;
            if (hit.RowIndex < 0 || hit.RowIndex != hoveredVideoRow || hit.ColumnIndex != title) return;
            Rectangle cell = results.GetCellDisplayRectangle(title, hit.RowIndex, false);
            if (!IsTrackVideoPosition(hit.RowIndex, new Point(point.X - cell.X, point.Y - cell.Y))) return;
            tips.Show(I18n.T("Watch music video") + " (Ctrl+Enter)", results, point.X + DesignPixels(7),
                point.Y + DesignPixels(18), 5000);
        }

        private void UpdateSongRowCursor()
        {
            results.Cursor = hoveredCoverRow >= 0 || hoveredVideoRow >= 0 || hoveredActionColumn >= 0 ?
                Cursors.Hand : Cursors.Default;
        }

        private bool IsTrackCoverPlaying(MusicItem item)
        {
            return playback != null && (playback.State == "Playing" || playback.State == "Buffering") &&
                SameSequentialRow(item, currentTrack);
        }

        private void RefreshTrackCoverPlayback(PlaybackSnapshot snapshot)
        {
            bool active = snapshot.State == "Playing" || snapshot.State == "Buffering";
            if (ReferenceEquals(paintedPlaybackTrack, currentTrack) && paintedPlaybackActive == active) return;
            paintedPlaybackTrack = currentTrack;
            paintedPlaybackActive = active;
            InvalidateTrackArtworkRows();
        }

        private void SetHoveredSongRow(int row)
        {
            if (row == hoveredSongRow) return;
            int prior = hoveredSongRow;
            SetHoveredSongAction(prior, -1);
            hoveredSongRow = row;
            if (prior >= 0 && prior < results.RowCount) results.InvalidateRow(prior);
            if (row >= 0 && row < results.RowCount) results.InvalidateRow(row);
            int keyboardRow = results.KeyboardRow;
            if (keyboardRow >= 0 && keyboardRow != prior && keyboardRow != row && keyboardRow < results.RowCount)
                results.InvalidateRow(keyboardRow);
        }

        private void ClearSongRowHover()
        {
            SetHoveredCoverRow(-1);
            SetHoveredVideoRow(-1);
            SetHoveredSongRow(-1);
        }

        private void SetHoveredSongAction(int row, int column)
        {
            if (column == hoveredActionColumn) return;
            int prior = hoveredActionColumn;
            hoveredActionColumn = column;
            UpdateSongRowCursor();
            if (row < 0 || row >= results.RowCount) return;
            if (prior >= 0) results.InvalidateCell(prior, row);
            if (column >= 0) results.InvalidateCell(column, row);
        }

        private bool SongActionsVisible(int row)
        { return row >= 0 && (hoveredSongRow >= 0 ? row == hoveredSongRow : row == results.KeyboardRow); }

        private static bool IsSongActionColumn(string name)
        { return name == "Download" || name == "Favorite" || name == "SongAdd" || name == "SongActions"; }

        private bool IsSongActionPosition(int row, int columnIndex, Point position)
        {
            if (row != hoveredSongRow || row < 0 || row >= results.RowCount || columnIndex < 0) return false;
            DataGridViewColumn column = results.Columns[columnIndex];
            if (!column.Visible || !IsSongActionColumn(column.Name)) return false;
            Rectangle bounds = results.GetCellDisplayRectangle(columnIndex, row, false);
            bounds.Location = Point.Empty;
            return SongActionBounds(column.Name, bounds).Contains(position);
        }

        private Rectangle SongActionBounds(string column, Rectangle cell)
        {
            if (column == "Download" && libraryPage == "Recycle")
                return Rectangle.Inflate(cell, -DesignPixels(4), -DesignPixels(5));
            int side = Math.Min(DesignPixels(32), Math.Min(cell.Width, cell.Height));
            return new Rectangle(cell.Left + (cell.Width - side) / 2, cell.Top + (cell.Height - side) / 2, side, side);
        }

        private Color SongRowHoverColor(Color background)
        {
            if (SystemInformation.HighContrast) return SystemColors.Highlight;
            if (UseReferenceLibraryColors) return BlendLyricsColor(background, Color.Black, .045);
            return BlendLyricsColor(background, palette.IsDark ? Color.White : Color.Black, palette.IsDark ? .13 : .08);
        }

        private void OnTrackArtworkFound(string identity)
        {
            Ui(delegate
            {
                if (trackArtworkDisposed || closing) return;
                InvalidateMatchingArtwork(identity);
                if (ArtworkMatches(currentTrack, identity)) RefreshActiveArtwork();
                QueueViewportArtwork();
            });
        }

        private void RefreshActiveArtwork()
        {
            if (nowPlayingArtworkTarget != null) UpdateNowPlayingArtwork(nowPlayingArtworkTarget, currentTrack);
            RefreshLyricsDisplayCover(currentTrack);
        }

        private bool ArtworkMatches(MusicItem item, string key)
        {
            return item != null && key != null &&
                (String.Equals(TrackArtworkSource.Identity(item), key, StringComparison.Ordinal) ||
                 String.Equals(service.GetTrackArtwork(item), key, StringComparison.Ordinal));
        }

        private void InvalidateMatchingArtwork(string key)
        {
            InvalidateMatchingArtwork(results, results.Columns["Title"], DisplayedItems, key);
            if (playbackQueueGrid != null && playbackQueueGrid.Columns.Count > 0)
                InvalidateMatchingArtwork(playbackQueueGrid, playbackQueueGrid.Columns[0], sequentialQueue, key);
        }

        private void InvalidateMatchingArtwork(DataGridView grid, DataGridViewColumn column, IList<MusicItem> items, string key)
        {
            if (!grid.Visible || column == null || !column.Visible) return;
            const DataGridViewElementStates displayed = DataGridViewElementStates.Displayed;
            for (int row = grid.Rows.GetFirstRow(displayed); row >= 0 && row < items.Count;
                row = grid.Rows.GetNextRow(row, displayed))
                if (ArtworkMatches(items[row], key)) grid.InvalidateCell(column.Index, row);
        }

        private void InvalidateTrackArtworkRows()
        {
            DataGridViewColumn title = results.Columns["Title"];
            if (title != null && title.Visible) results.InvalidateColumn(title.Index);
            if (playbackQueueGrid != null) playbackQueueGrid.Invalidate();
        }

        private void PaintTrackArtwork(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (trackArtworkDisposed || e.RowIndex < 0 || e.RowIndex >= DisplayedItems.Count || e.ColumnIndex < 0) return;
            bool selected = (e.State & DataGridViewElementStates.Selected) != 0;
            bool pointerRow = e.RowIndex == hoveredSongRow;
            bool reveal = SongActionsVisible(e.RowIndex);
            if (pointerRow) e.CellStyle.BackColor = SongRowHoverColor(e.CellStyle.BackColor);
            if (pointerRow && SystemInformation.HighContrast) e.CellStyle.ForeColor = SystemColors.HighlightText;
            e.CellStyle.SelectionBackColor = e.CellStyle.BackColor;
            e.CellStyle.SelectionForeColor = e.CellStyle.ForeColor;
            string column = results.Columns[e.ColumnIndex].Name;
            Color actionInk = UseReferenceLibraryColors ? LibraryMuted : e.CellStyle.ForeColor;
            Color activeActionInk = UseReferenceLibraryColors ? LibraryMarker : palette.Accent;
            if (column == "LocalAvailable") { PaintLocalAvailability(e); return; }
            if (IsSongActionColumn(column) && !reveal)
            {
                e.Paint(e.ClipBounds, DataGridViewPaintParts.Background | DataGridViewPaintParts.SelectionBackground |
                    DataGridViewPaintParts.Border | DataGridViewPaintParts.Focus);
                e.Handled = true;
                return;
            }
            if (column == "SongActions" || column == "SongAdd" || column == "Download" && libraryPage != "Recycle")
            {
                Color background = e.CellStyle.BackColor;
                bool hot = pointerRow && e.ColumnIndex == hoveredActionColumn;
                e.Paint(e.ClipBounds, DataGridViewPaintParts.Background | DataGridViewPaintParts.SelectionBackground |
                    DataGridViewPaintParts.Border);
                Color color = hot && !SystemInformation.HighContrast ? activeActionInk : actionInk;
                float scale = e.Graphics.DpiX / 96f;
                RectangleF icon = LibraryArtwork.CenteredSongActionGlyph(e.CellBounds, scale);
                if (icon.Width > 1 && icon.Height > 1)
                {
                    GraphicsState state = e.Graphics.Save();
                    e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    float centerX = icon.Left + icon.Width / 2, centerY = icon.Top + icon.Height / 2;
                    float arm = icon.Width * .23f;
                    using (var ink = new Pen(color, LibraryArtwork.SongActionStroke(scale)))
                    {
                        ink.StartCap = ink.EndCap = LineCap.Round;
                        ink.LineJoin = LineJoin.Round;
                        if (column == "Download")
                        {
                            using (GraphicsPath outline = PlayerArt.Rounded(icon, 3.5f * scale))
                                e.Graphics.DrawPath(ink, outline);
                        }
                        else e.Graphics.DrawEllipse(ink, icon);
                        if (column == "SongAdd")
                        {
                            e.Graphics.DrawLine(ink, centerX - arm, centerY, centerX + arm, centerY);
                            e.Graphics.DrawLine(ink, centerX, centerY - arm, centerX, centerY + arm);
                        }
                        else if (column == "Download")
                        {
                            e.Graphics.DrawLine(ink, centerX, centerY - arm, centerX, centerY + arm);
                            e.Graphics.DrawLines(ink, new[] { new PointF(centerX - arm, centerY), new PointF(centerX, centerY + arm),
                                new PointF(centerX + arm, centerY) });
                        }
                    }
                    if (column == "SongActions")
                    {
                        float diameter = 1.6f * scale;
                        using (var ink = new SolidBrush(color))
                            for (int offset = -1; offset <= 1; offset++)
                                e.Graphics.FillEllipse(ink, centerX + offset * 3.2f * scale - diameter / 2,
                                    centerY - diameter / 2, diameter, diameter);
                    }
                    e.Graphics.Restore(state);
                }
                if (results.Focused && results.CurrentCellAddress == new Point(e.ColumnIndex, e.RowIndex))
                    ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(e.CellBounds, -DesignPixels(3), -DesignPixels(4)),
                        e.CellStyle.ForeColor, background);
                e.Handled = true;
                return;
            }
            if (column == "Favorite" && !SystemInformation.HighContrast)
                e.CellStyle.ForeColor = e.CellStyle.SelectionForeColor =
                    pointerRow && e.ColumnIndex == hoveredActionColumn ? activeActionInk : actionInk;
            if (column != "Title") return;
            Rectangle bounds = e.CellBounds;
            Padding padding = e.CellStyle.Padding;
            int gap = Math.Max(4, DesignPixels(7));
            int side = TrackCoverSide(bounds.Height, gap, DeviceDpi);
            if (side <= 4 || bounds.Width <= padding.Horizontal + side + 2 * gap) return;
            MusicItem item = DisplayedItems[e.RowIndex];
            Rectangle cover = TrackCoverBounds(bounds, padding.Left, side);
            Rectangle text = TrackTextBounds(bounds, cover, padding, gap);
            e.Paint(e.ClipBounds, DataGridViewPaintParts.All & ~DataGridViewPaintParts.ContentForeground);
            Bitmap artwork = GetTrackArtwork(item, false, false);
            if (artwork == null) PaintArtworkPlaceholder(e.Graphics, cover);
            else
            {
                GraphicsState previous = e.Graphics.Save();
                using (GraphicsPath shape = PlayerArt.Rounded(cover, DesignPixels(4)))
                    e.Graphics.SetClip(shape, CombineMode.Intersect);
                e.Graphics.DrawImage(artwork, cover);
                e.Graphics.Restore(previous);
            }
            bool playing = IsTrackCoverPlaying(item);
            if (libraryPage != "Recycle" && reveal)
                PaintCoverTransport(e.Graphics, cover, playing, e.RowIndex == hoveredCoverRow);
            Font titleFont = e.CellStyle.Font ?? results.Font;
            Font artistFont = results.DefaultCellStyle.Font ?? titleFont;
            bool hasArtist = !String.IsNullOrWhiteSpace(item.Artist);
            Rectangle titleText = SongTitleBounds(text, titleFont, artistFont, hasArtist);
            Rectangle video = CanWatchYouTubeVideo(item) ? GetTrackVideoBounds(e.Graphics, item.Title, titleFont, titleText) : Rectangle.Empty;
            if (!video.IsEmpty) titleText.Width = video.Left - DesignPixels(4) - titleText.Left;
            TextRenderer.DrawText(e.Graphics, item.Title ?? "", titleFont, titleText,
                selected ? e.CellStyle.SelectionForeColor : e.CellStyle.ForeColor, TrackTitleTextFlags);
            if (!video.IsEmpty)
            {
                Color ink = e.RowIndex == hoveredVideoRow && !SystemInformation.HighContrast ? activeActionInk : actionInk;
                PaintTrackVideoIcon(e.Graphics, video, ink);
            }
            if (hasArtist)
            {
                Rectangle artistText = new Rectangle(text.Left, titleText.Bottom, text.Width, artistFont.Height);
                TextRenderer.DrawText(e.Graphics, item.Artist, artistFont, artistText,
                    IsLocalLibraryPage ? LibraryMuted : palette.Muted, TrackTitleTextFlags);
            }
            e.Handled = true;
        }

        private static Rectangle SongTitleBounds(Rectangle text, Font titleFont, Font artistFont, bool hasArtist)
        {
            if (!hasArtist) return text;
            return new Rectangle(text.X, text.Y + Math.Max(0, (text.Height - titleFont.Height - artistFont.Height) / 2),
                text.Width, titleFont.Height);
        }

        private bool IsYouTubeVideoResult(MusicItem item)
        { return libraryPage == "Search" && CanWatchYouTubeVideo(item); }

        private bool CanWatchYouTubeVideo(MusicItem item)
        {
            return !closing &&
                (libraryPage == "Favorites" || libraryPage == "Search" && searchSource.SelectedIndex == 1) &&
                CanOpenYouTubeVideo(item);
        }

        private Rectangle GetTrackVideoBounds(Graphics graphics, string trackTitle, Font titleFont, Rectangle title)
        {
            int width = DesignPixels(27), gap = DesignPixels(4);
            int space = title.Width - width - gap;
            if (space < DesignPixels(20) || title.Height <= 0) return Rectangle.Empty;
            int measured = TextRenderer.MeasureText(graphics, trackTitle ?? "", titleFont, Size.Empty,
                TrackTitleTextFlags & ~TextFormatFlags.EndEllipsis).Width;
            int height = Math.Min(title.Height, DesignPixels(24));
            return new Rectangle(title.X + Math.Min(measured, space) + gap,
                title.Y + (title.Height - height) / 2, width, height);
        }

        private bool IsTrackVideoPosition(int row, Point position)
        {
            if (row < 0 || row >= results.RowCount || row >= DisplayedItems.Count) return false;
            MusicItem item = DisplayedItems[row];
            if (!CanWatchYouTubeVideo(item)) return false;
            int column = results.Columns["Title"].Index;
            Rectangle cell = results.GetCellDisplayRectangle(column, row, false);
            cell.Location = Point.Empty;
            DataGridViewCellStyle style = results.Rows[row].Cells[column].InheritedStyle;
            int gap = Math.Max(4, DesignPixels(7));
            int side = TrackCoverSide(cell.Height, gap, DeviceDpi);
            if (side <= 4 || cell.Width <= style.Padding.Horizontal + side + 2 * gap) return false;
            Rectangle cover = TrackCoverBounds(cell, style.Padding.Left, side);
            Rectangle text = TrackTextBounds(cell, cover, style.Padding, gap);
            Font titleFont = style.Font ?? results.Font;
            Font artistFont = results.DefaultCellStyle.Font ?? titleFont;
            Rectangle title = SongTitleBounds(text, titleFont, artistFont, !String.IsNullOrWhiteSpace(item.Artist));
            if (!title.Contains(position)) return false;
            using (Graphics graphics = results.CreateGraphics())
                return GetTrackVideoBounds(graphics, item.Title, titleFont, title).Contains(position);
        }

        private void PaintTrackVideoIcon(Graphics graphics, Rectangle button, Color color)
        {
            int width = DesignPixels(19), height = DesignPixels(13);
            Rectangle icon = new Rectangle(button.X + (button.Width - width) / 2,
                button.Y + (button.Height - height) / 2, width, height);
            GraphicsState state = graphics.Save();
            try
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (GraphicsPath outline = PlayerArt.Rounded(icon, DesignPixels(3)))
                using (var ink = new Pen(color, Math.Max(1f, graphics.DpiX * 1.25f / 96f)))
                    graphics.DrawPath(ink, outline);
                int side = DesignPixels(9);
                PlayerArt.Draw(graphics, PlayerGlyph.Play, new Rectangle(icon.X + (icon.Width - side) / 2,
                    icon.Y + (icon.Height - side) / 2, side, side), color);
            }
            finally { graphics.Restore(state); }
        }

        private static int TrackCoverSide(int height, int gap, float dpi)
        { return Math.Min((int)Math.Round(dpi * 36 / 96), height - 2 * gap); }

        private static Rectangle TrackCoverBounds(Rectangle bounds, int leftPadding, int side)
        { return new Rectangle(bounds.Left + leftPadding, bounds.Top + (bounds.Height - side) / 2, side, side); }

        private static Rectangle TrackTextBounds(Rectangle bounds, Rectangle cover, Padding padding, int gap)
        { return Rectangle.FromLTRB(cover.Right + gap, bounds.Top, bounds.Right - padding.Right, bounds.Bottom); }

        private void PaintCoverTransport(Graphics graphics, Rectangle cover, bool playing, bool pointerOnCover)
        {
            if (cover.Width < 8) return;
            using (var shade = new SolidBrush(Color.FromArgb(116, 0, 0, 0)))
            using (GraphicsPath shape = PlayerArt.Rounded(cover, DesignPixels(4)))
                graphics.FillPath(shade, shape);
            Color ink = pointerOnCover || playing ? Color.FromArgb(94, 241, 176) : Color.White;
            PlayerArt.Draw(graphics, playing ? PlayerGlyph.Pause : PlayerGlyph.Play,
                Rectangle.Inflate(cover, -cover.Width / 4, -cover.Height / 4), ink);
        }

        private bool IsTrackCoverPosition(int row, Point position)
        {
            if (row < 0 || row >= results.RowCount || libraryPage == "Recycle") return false;
            int column = results.Columns["Title"].Index;
            Rectangle bounds = results.GetCellDisplayRectangle(column, row, false);
            int gap = Math.Max(4, DesignPixels(7));
            int side = TrackCoverSide(bounds.Height, gap, DeviceDpi);
            return side > 4 && TrackCoverBounds(new Rectangle(Point.Empty, bounds.Size),
                results.Rows[row].Cells[column].InheritedStyle.Padding.Left, side).Contains(position);
        }

        private Bitmap FindTrackArtwork(MusicItem item, bool playerPriority)
        {
            return GetTrackArtwork(item, playerPriority, true);
        }

        private Bitmap FindActiveTrackArtwork(MusicItem item)
        {
            if (trackArtworkDisposed || closing) return null;
            string identity = TrackArtworkSource.Identity(item);
            if (!String.Equals(currentArtworkIdentity, identity, StringComparison.Ordinal))
            {
                currentArtworkIdentity = identity;
                activeArtworkAttempts = 0;
                activeArtworkRetry.Stop();
                if (playerArtworkCancellation != null && playerArtworkIdentity != identity)
                    playerArtworkCancellation.Cancel();
                CancellationTokenSource previous;
                if (activeArtworkMetadataIdentity != null && activeArtworkMetadataIdentity != identity &&
                    artworkMetadataRequests.TryGetValue(activeArtworkMetadataIdentity, out previous))
                    previous.Cancel();
            }
            Bitmap image = FindTrackArtwork(item, true);
            if (image == null) TryLoadActiveArtworkMetadata();
            return image;
        }

        private string GeneratedTrackCoverKey(MusicItem item)
        {
            if (item == null || String.IsNullOrWhiteSpace(item.Title)) return null;
            return "generated:" + ItemKey(item) + "\n" + item.Title + "\n" + item.Artist + "\n" +
                palette.Alternate.ToArgb() + ":" + palette.Accent.ToArgb() + ":" + palette.Text.ToArgb() + ":" +
                SystemInformation.HighContrast;
        }

        private Bitmap GetTrackArtwork(MusicItem item, bool playerPriority, bool requestMissing)
        {
            return GetTrackArtworkCore(item, playerPriority, requestMissing, false);
        }

        private Bitmap GetTrackArtworkCore(MusicItem item, bool playerPriority, bool requestMissing, bool visibleSearch)
        {
            Bitmap local = FindLocalMediaArtwork(item);
            if (local != null) return local;
            if (trackArtworkDisposed) return null;
            string address = service.GetTrackArtwork(item);
            string identity = TrackArtworkSource.Identity(item);
            string cacheKey = address ?? identity;
            if (cacheKey == null) return null;
            if (address != null && item.ArtworkUrl != address) item.ArtworkUrl = address;
            ArtworkEntry entry;
            DateTime now = DateTime.UtcNow;
            if (trackArtworkCache.TryGetValue(cacheKey, out entry))
            {
                entry.LastUsedUtc = now;
                if (entry.Image != null || entry.RetryAfterUtc > now) return entry.Image;
            }
            // Older search results may have no stored URL. Reuse a validated disk image by track identity.
            if (address != null && identity != null && trackArtworkCache.TryGetValue(identity, out entry) && entry.Image != null)
            {
                entry.LastUsedUtc = now;
                return entry.Image;
            }
            if (!requestMissing) return null;
            string host = address == null ? null : new Uri(address).IdnHost;
            DateTime waitUntil;
            bool hostWaiting = host == null || artworkSourceWaitUntil.TryGetValue(host, out waitUntil) && waitUntil > now;
            bool extended = !playerPriority && IsExtendedLoading(cachePrefetchMode);
            int availableSlots = visibleSearch ? VisibleSearchArtworkProcesses :
                extended ? ExtendedArtworkProcesses : StandardArtworkRequests;
            if (playerPriority ? playerArtworkLoading :
                playerArtworkCacheKey == cacheKey || activeArtwork.Contains(cacheKey) || rowArtworkLoading >= availableSlots) return null;
            CancellationToken token = trackArtworkLifetime.Token;
            if (visibleSearch)
            {
                if (searchArtworkCancellation == null)
                {
                    searchArtworkCancellation = new CancellationTokenSource();
                    searchArtworkFirstRow = Math.Max(0, results.FirstDisplayedScrollingRowIndex);
                }
                token = searchArtworkCancellation.Token;
            }
            else if (extended)
            {
                if (extendedArtworkCancellation == null) extendedArtworkCancellation = new CancellationTokenSource();
                token = extendedArtworkCancellation.Token;
            }
            if (playerPriority)
            {
                playerArtworkIdentity = identity;
                playerArtworkCacheKey = cacheKey;
                playerArtworkCancellation = CancellationTokenSource.CreateLinkedTokenSource(trackArtworkLifetime.Token);
                token = playerArtworkCancellation.Token;
            }
            LoadTrackArtworkAsync(item.SourcePage, address, host, cacheKey, identity ?? address,
                playerPriority, visibleSearch || extended, hostWaiting, token);
            return null;
        }

        private void TryLoadActiveArtworkMetadata()
        {
            MusicItem item = currentTrack;
            string identity = currentArtworkIdentity;
            if (trackArtworkDisposed || closing || busy || openingPreview || item == null ||
                identity == null || identity != TrackArtworkSource.Identity(item) || !identity.StartsWith("gequhai:", StringComparison.Ordinal) ||
                activeArtworkAttempts >= 3 || activeArtworkRetry.Enabled ||
                service.GetTrackArtwork(item) != null) return;
            ArtworkEntry cached;
            // A pending or readable disk entry wins over another provider request.
            if (!trackArtworkCache.TryGetValue(identity, out cached) || cached.Image != null) return;
            if (activeArtworkMetadataIdentity != null || artworkMetadataRequests.ContainsKey(identity)) return;
            activeArtworkAttempts++;
            LoadArtworkMetadataAsync(item, identity, true);
        }

        private void LoadVisibleArtworkMetadata(MusicItem item)
        {
            if (visibleArtworkMetadataLoading >= VisibleArtworkMetadataLimit || closing || busy || openingPreview ||
                libraryPage != "Search" || searchSource.SelectedIndex != 0 || service.GetTrackArtwork(item) != null) return;
            string identity = TrackArtworkSource.Identity(item);
            ArtworkEntry local;
            if (identity == null || identity == currentArtworkIdentity || !identity.StartsWith("gequhai:", StringComparison.Ordinal) ||
                artworkMetadataRequests.ContainsKey(identity) || !trackArtworkCache.TryGetValue(identity, out local) ||
                local.Image != null) return;
            DateTime now = DateTime.UtcNow;
            DateTime retry;
            if (artworkMetadataAttempts.TryGetValue(identity, out retry) && retry > now) return;
            if (artworkMetadataAttempts.Count >= 256)
            {
                string oldest = artworkMetadataAttempts.OrderBy(attempt => attempt.Value).First().Key;
                artworkMetadataAttempts.Remove(oldest);
            }
            artworkMetadataAttempts[identity] = now.AddSeconds(25);
            LoadArtworkMetadataAsync(item, identity, false);
        }

        private async void LoadArtworkMetadataAsync(MusicItem item, string identity, bool foreground)
        {
            var pending = CancellationTokenSource.CreateLinkedTokenSource(trackArtworkLifetime.Token);
            artworkMetadataRequests.Add(identity, pending);
            if (foreground) activeArtworkMetadataIdentity = identity;
            else visibleArtworkMetadataLoading++;
            string address = null;
            try
            {
                address = await service.ResolveVisibleGequhaiArtworkAsync(item, pending.Token);
            }
            catch (OperationCanceledException) { }
            catch (Exception) { /* Optional metadata cannot interrupt search or playback. */ }
            finally
            {
                bool cancelled = pending.IsCancellationRequested;
                artworkMetadataRequests.Remove(identity);
                if (foreground) activeArtworkMetadataIdentity = null;
                else
                {
                    visibleArtworkMetadataLoading--;
                    if (cancelled) artworkMetadataAttempts.Remove(identity);
                }
                pending.Dispose();
                if (!trackArtworkDisposed && !closing && !cancelled && currentArtworkIdentity == identity)
                {
                    if (address == null && activeArtworkAttempts < 3)
                    {
                        if (!foreground) activeArtworkAttempts++;
                        activeArtworkRetry.Interval = activeArtworkAttempts <= 1 ? 1400 : 4000;
                        activeArtworkRetry.Start();
                    }
                    else if (address != null) RefreshActiveArtwork();
                }
                QueueViewportArtwork();
            }
        }

        private async void LoadTrackArtworkAsync(string source, string address, string host, string cacheKey,
            string diskKey, bool playerPriority, bool workerProcess, bool hostWaiting, CancellationToken token)
        {
            if (playerPriority) playerArtworkLoading = true;
            else
            {
                activeArtwork.Add(cacheKey);
                rowArtworkLoading++;
            }
            Bitmap image = null;
            try
            {
                image = await Task.Run(async delegate
                {
                    Bitmap cached = TrackArtworkImage.ReadCache(trackArtworkDirectory, diskKey);
                    if (cached != null || hostWaiting) return cached;
                    Bitmap downloaded = workerProcess
                        ? await ArtworkLoaderProcess.LoadAsync(source, address, token).ConfigureAwait(false)
                        : await TrackArtworkImage.DownloadAsync(address, token).ConfigureAwait(false);
                    if (downloaded != null && !token.IsCancellationRequested)
                        TrackArtworkImage.WriteCache(trackArtworkDirectory, diskKey, downloaded);
                    return downloaded;
                }, token);
            }
            catch (ArtworkSourceAttentionException error)
            {
                RememberArtworkWait(host, error.WaitUntilUtc);
            }
            catch (WebException error)
            {
                var response = error.Response as HttpWebResponse;
                if (response != null)
                    using (response)
                    {
                        DateTime? waitUntil = ArtworkSourceAttentionException.GetWaitUntil(response);
                        if (waitUntil.HasValue) RememberArtworkWait(host, waitUntil.Value);
                    }
            }
            catch (Exception) { /* Unavailable or invalid art is a normal placeholder case. */ }
            finally
            {
                if (playerPriority)
                {
                    playerArtworkLoading = false;
                    playerArtworkIdentity = null;
                    playerArtworkCacheKey = null;
                    playerArtworkCancellation.Dispose();
                    playerArtworkCancellation = null;
                }
                else
                {
                    activeArtwork.Remove(cacheKey);
                    rowArtworkLoading--;
                }
            }
            ApplyTrackArtworkResult(cacheKey, image, playerPriority, token);
        }

        private void ApplyTrackArtworkResult(string cacheKey, Bitmap image, bool playerPriority, CancellationToken token)
        {
            if (trackArtworkDisposed || closing || IsDisposed || Disposing)
            {
                if (image != null) image.Dispose();
                return;
            }
            if (token.IsCancellationRequested)
            {
                if (image != null) image.Dispose();
            }
            else if (RememberArtworkResult(cacheKey, image))
            {
                InvalidateMatchingArtwork(cacheKey);
                if (!playerPriority && ArtworkMatches(currentTrack, cacheKey)) RefreshActiveArtwork();
            }
            if (playerPriority) RefreshActiveArtwork();
            QueueViewportArtwork();
        }

        private void RememberArtworkWait(string host, DateTime waitUntil)
        {
            DateTime existing;
            if (!artworkSourceWaitUntil.TryGetValue(host, out existing) || waitUntil > existing)
                artworkSourceWaitUntil[host] = waitUntil;
        }

        private bool RememberArtworkResult(string address, Bitmap image)
        {
            ArtworkEntry previous;
            if (trackArtworkCache.TryGetValue(address, out previous) && previous.Image != null)
            {
                if (image != null) image.Dispose();
                return false;
            }
            DateTime now = DateTime.UtcNow;
            trackArtworkCache[address] = new ArtworkEntry { Image = image, LastUsedUtc = now, RetryAfterUtc = now.AddMinutes(3) };
            if (trackArtworkCache.Count > 96)
            {
                string oldest = trackArtworkCache.Where(x => x.Key != address).OrderBy(x => x.Value.LastUsedUtc).First().Key;
                Bitmap evicted = trackArtworkCache[oldest].Image;
                trackArtworkCache.Remove(oldest);
                if (evicted != null) evicted.Dispose();
            }
            return image != null;
        }

        private void CancelSearchArtwork()
        {
            CancelExtendedArtwork();
            CancellationTokenSource pending = searchArtworkCancellation;
            searchArtworkCancellation = null;
            searchArtworkFirstRow = -1;
            if (pending != null)
            {
                pending.Cancel();
                pending.Dispose();
            }
            foreach (var request in artworkMetadataRequests.ToArray())
                if (request.Key != activeArtworkMetadataIdentity && request.Key != currentArtworkIdentity)
                    request.Value.Cancel();
        }

        private void CancelExtendedArtwork()
        {
            CancellationTokenSource pending = extendedArtworkCancellation;
            extendedArtworkCancellation = null;
            if (pending == null) return;
            pending.Cancel();
            pending.Dispose();
        }

        private void UpdateNowPlayingArtwork(PictureBox cover, MusicItem item)
        {
            if (cover == null || cover.IsDisposed || trackArtworkDisposed) return;
            nowPlayingArtworkTarget = cover;
            Bitmap available = FindActiveTrackArtwork(item);
            string generatedKey = available == null ? GeneratedTrackCoverKey(item) : null;
            string key = available == null ? generatedKey ?? "placeholder:" + palette.Alternate.ToArgb() + ":" + palette.Muted.ToArgb()
                : "artwork:" + RuntimeHelpers.GetHashCode(available);
            if (key == nowPlayingArtworkImageKey && Object.ReferenceEquals(cover.Image, nowPlayingArtworkImage)) return;
            Bitmap image;
            if (available != null) image = new Bitmap(available);
            else if (generatedKey != null) image = CreateGeneratedTrackCover(item);
            else
            {
                int side = TrackArtworkImage.DisplayDimension;
                image = new Bitmap(side, side);
                using (Graphics graphics = Graphics.FromImage(image))
                    PaintArtworkPlaceholder(graphics, new Rectangle(0, 0, side, side));
            }
            Bitmap previous = nowPlayingArtworkImage;
            cover.Image = nowPlayingArtworkImage = image;
            nowPlayingArtworkImageKey = key;
            if (previous != null) previous.Dispose();
            RefreshTaskbarPreview();
        }

        private void PaintArtworkPlaceholder(Graphics graphics, Rectangle bounds)
        {
            var state = graphics.Save();
            try
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var note = new SolidBrush(palette.Muted))
                using (var stem = new Pen(palette.Muted, Math.Max(1, bounds.Width * 0.056f)))
                using (var shape = PlayerArt.Rounded(bounds, Math.Max(2, bounds.Width * .11f)))
                using (var background = new LinearGradientBrush(bounds, palette.Alternate, palette.Selection, 45f))
                {
                    graphics.FillPath(background, shape);
                    float x = bounds.Left + bounds.Width * 0.52f, top = bounds.Top + bounds.Height * 0.26f;
                    float bottom = bounds.Top + bounds.Height * 0.62f;
                    graphics.DrawLine(stem, x, top, x, bottom);
                    graphics.DrawLine(stem, x, top, x + bounds.Width * 0.17f, top + bounds.Height * 0.10f);
                    graphics.FillEllipse(note, x - bounds.Width * 0.19f, bottom - bounds.Height * 0.015f,
                        bounds.Width * 0.22f, bounds.Height * 0.15f);
                }
            }
            finally { graphics.Restore(state); }
        }

        private void DisposeTrackArtwork()
        {
            if (trackArtworkDisposed) return;
            trackArtworkDisposed = true;
            service.TrackArtworkFound -= OnTrackArtworkFound;
            results.CellPainting -= PaintTrackArtwork;
            viewportArtworkTimer.Dispose();
            activeArtworkRetry.Dispose();
            videoToolTipDelay.Dispose();
            CancelSearchArtwork();
            trackArtworkLifetime.Cancel();
            trackArtworkLifetime.Dispose();
            foreach (ArtworkEntry entry in trackArtworkCache.Values) if (entry.Image != null) entry.Image.Dispose();
            trackArtworkCache.Clear();
            if (nowPlayingArtworkTarget != null && !nowPlayingArtworkTarget.IsDisposed) nowPlayingArtworkTarget.Image = null;
            if (nowPlayingArtworkImage != null) nowPlayingArtworkImage.Dispose();
            nowPlayingArtworkImage = null;
        }
    }
}
