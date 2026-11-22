// YRT-GPT. A single queue drives the player, its side panel and saved playback order.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private PlaybackQueueStore playbackQueueStore;
        private readonly Timer playbackQueueSaveTimer = new Timer { Interval = 300 };
        private bool playbackQueueDirty;
        private string playbackQueueWarningKey;
        private Panel playbackQueuePanel;
        private SmoothResultsGrid playbackQueueGrid;
        private Label playbackQueueHeading, playbackQueueSummary, playbackQueueNotice;
        private Button playbackQueueClose, playbackQueueUp, playbackQueueDown, playbackQueueRemove;
        private int hoveredQueueRow = -1;
        private FlowLayoutPanel playbackQueueActions;
        private TableLayoutPanel playbackQueueHeader;

        private bool HasRetainedPlaybackQueue { get { return sequentialQueue.Count != 0; } }

        private Control CreatePlaybackQueuePanel()
        {
            if (playbackQueuePanel != null) return playbackQueuePanel;
            playbackQueuePanel = new Panel { Name = "PlaybackQueuePanel", Dock = DockStyle.Right, Tag = "card", Visible = false };
            RoundWorkspaceSurface(playbackQueuePanel, 12);
            TableLayoutPanel content = PlayerTable("PlaybackQueueContents", 1, 4);
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            content.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            playbackQueueHeader = PlayerTable("PlaybackQueueHeader", 2, 1);
            playbackQueueHeader.AutoSize = true;
            playbackQueueHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            playbackQueueHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            playbackQueueHeader.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            playbackQueueHeading = new Label { Name = "PlaybackQueueHeading", AutoSize = true, Anchor = AnchorStyles.Left };
            playbackQueueClose = ProductButton("Close playback queue", "ClosePlaybackQueue");
            playbackQueueClose.AutoSize = false;
            playbackQueueClose.Text = "×";
            playbackQueueClose.Click += delegate { TogglePlaybackQueue(); };
            playbackQueueHeader.Controls.Add(playbackQueueHeading, 0, 0);
            playbackQueueHeader.Controls.Add(playbackQueueClose, 1, 0);
            content.Controls.Add(playbackQueueHeader, 0, 0);

            var details = new TableLayoutPanel { Name = "PlaybackQueueDetails", Dock = DockStyle.Fill, ColumnCount = 1,
                AutoSize = true, Margin = Padding.Empty };
            details.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            playbackQueueSummary = new Label { Name = "PlaybackQueueSummary", Tag = "muted", AutoSize = true };
            playbackQueueNotice = new Label { Name = "PlaybackQueueNotice", Tag = "statusError", AutoSize = true, Visible = false };
            details.Controls.Add(playbackQueueSummary);
            details.Controls.Add(playbackQueueNotice);
            content.Controls.Add(details, 0, 1);

            playbackQueueGrid = new SmoothResultsGrid { Name = "PlaybackQueueTracks", Dock = DockStyle.Fill,
                VirtualMode = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false, AllowUserToResizeColumns = false, ColumnHeadersVisible = false,
                RowHeadersVisible = false, ReadOnly = true, MultiSelect = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill, BorderStyle = BorderStyle.None,
                CellBorderStyle = DataGridViewCellBorderStyle.None, ScrollBars = ScrollBars.Vertical, Margin = Padding.Empty };
            playbackQueueGrid.Columns.Add(new DataGridViewTextBoxColumn { Name = "Track", SortMode = DataGridViewColumnSortMode.NotSortable });
            playbackQueueGrid.CellValueNeeded += delegate(object sender, DataGridViewCellValueEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= sequentialQueue.Count) return;
                MusicItem item = sequentialQueue[e.RowIndex];
                string detailsText = item.Title + (String.IsNullOrWhiteSpace(item.Artist) ? "" : " · " + item.Artist);
                e.Value = e.RowIndex == sequentialIndex ? I18n.T("Current track: {0}", detailsText) : detailsText;
            };
            playbackQueueGrid.CellPainting += PaintPlaybackQueueTrack;
            playbackQueueGrid.CurrentCellChanged += delegate { RefreshPlaybackQueueActions(); };
            playbackQueueGrid.CellMouseEnter += delegate(object sender, DataGridViewCellEventArgs e)
            { SetHoveredQueueRow(e.RowIndex); };
            playbackQueueGrid.MouseLeave += delegate { SetHoveredQueueRow(-1); };
            playbackQueueGrid.Scroll += delegate { SetHoveredQueueRow(-1); };
            playbackQueueGrid.CellMouseClick += async delegate(object sender, DataGridViewCellMouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && e.Clicks == 1 && e.ColumnIndex == 0 && IsQueueCoverPosition(e.RowIndex, e.Location))
                    await ToggleQueueCoverAsync(e.RowIndex);
            };
            playbackQueueGrid.CellMouseDoubleClick += async delegate(object sender, DataGridViewCellMouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && e.RowIndex >= 0 && !IsQueueCoverPosition(e.RowIndex, e.Location))
                    await ToggleQueueCoverAsync(e.RowIndex);
            };
            playbackQueueGrid.KeyDown += async delegate(object sender, KeyEventArgs e)
            {
                int selected = SelectedQueueIndex;
                if (selected < 0) return;
                if ((e.KeyCode == Keys.Enter || e.KeyCode == Keys.Space) && e.Modifiers == Keys.None)
                { e.Handled = e.SuppressKeyPress = true; await ToggleQueueCoverAsync(selected); }
                else if (e.KeyCode == Keys.Delete && e.Modifiers == Keys.None)
                { e.Handled = e.SuppressKeyPress = true; await RemovePlaybackQueueTrackAsync(selected); }
                else if (e.Modifiers == Keys.Alt && (e.KeyCode == Keys.Up || e.KeyCode == Keys.Down))
                { e.Handled = e.SuppressKeyPress = true; MovePlaybackQueueTrack(selected, e.KeyCode == Keys.Up ? -1 : 1); }
            };
            content.Controls.Add(playbackQueueGrid, 0, 2);

            playbackQueueActions = new FlowLayoutPanel { Name = "PlaybackQueueActions", Dock = DockStyle.Fill,
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = Padding.Empty };
            playbackQueueUp = ProductButton("Move up", "MoveQueuedTrackUp");
            playbackQueueDown = ProductButton("Move down", "MoveQueuedTrackDown");
            playbackQueueRemove = ProductButton("Remove from queue", "RemoveQueuedTrack");
            playbackQueueUp.Click += delegate { MovePlaybackQueueTrack(SelectedQueueIndex, -1); };
            playbackQueueDown.Click += delegate { MovePlaybackQueueTrack(SelectedQueueIndex, 1); };
            playbackQueueRemove.Click += async delegate { await RemovePlaybackQueueTrackAsync(SelectedQueueIndex); };
            playbackQueueActions.Controls.AddRange(new Control[] { playbackQueueUp, playbackQueueDown, playbackQueueRemove });
            content.Controls.Add(playbackQueueActions, 0, 3);
            playbackQueuePanel.Controls.Add(content);
            playbackQueuePanel.DpiChangedAfterParent += delegate { RefreshPlaybackQueueAppearance(); };
            playbackQueuePanel.SizeChanged += delegate { playbackQueueNotice.MaximumSize = new Size(Math.Max(1, playbackQueuePanel.ClientSize.Width - DesignPixels(24)), 0); };
            RefreshPlaybackQueueAppearance();
            RefreshPlaybackQueueRows(-1);
            return playbackQueuePanel;
        }

        private int SelectedQueueIndex
        {
            get { return playbackQueueGrid == null || playbackQueueGrid.CurrentCell == null ? -1 : playbackQueueGrid.CurrentCell.RowIndex; }
        }

        private void TogglePlaybackQueue()
        {
            if (closing || playbackQueuePanel == null || playbackQueuePanel.IsDisposed) return;
            bool visible = !playbackQueuePanel.Visible;
            playbackQueuePanel.Visible = visible;
            if (visible)
            {
                playbackQueuePanel.BringToFront();
                RefreshPlaybackQueueAppearance();
                RefreshPlaybackQueueRows(sequentialIndex);
                if (playbackQueueGrid.RowCount > 0) playbackQueueGrid.Focus();
                else playbackQueueClose.Focus();
            }
        }

        private void RefreshPlaybackQueueAppearance()
        {
            if (playbackQueuePanel == null || playbackQueuePanel.IsDisposed) return;
            playbackQueuePanel.SuspendLayout();
            try
            {
                playbackQueuePanel.AccessibleName = playbackQueueGrid.AccessibleName = I18n.T("Playback queue");
                playbackQueueHeading.Text = I18n.T("Playback queue");
                playbackQueueClose.AccessibleName = I18n.T("Close playback queue");
                tips.SetToolTip(playbackQueueClose, playbackQueueClose.AccessibleName);
                playbackQueueUp.Text = I18n.T("Move up");
                playbackQueueDown.Text = I18n.T("Move down");
                playbackQueueRemove.Text = I18n.T("Remove from queue");
                playbackQueuePanel.Width = Math.Max(DesignPixels(244),
                    Math.Min(DesignPixels(356), Math.Max(1, ClientSize.Width * 39 / 100)));
                playbackQueuePanel.Padding = new Padding(DesignPixels(12));
                int buttonSide = Math.Max(DesignPixels(30), Font.Height + DesignPixels(6));
                playbackQueueClose.Size = new Size(buttonSide, buttonSide);
                playbackQueueClose.Margin = new Padding(DesignPixels(6), 0, 0, DesignPixels(5));
                playbackQueueActions.Padding = new Padding(0, DesignPixels(5), 0, 0);
                foreach (Control button in playbackQueueActions.Controls)
                {
                    button.Padding = new Padding(DesignPixels(8), DesignPixels(3), DesignPixels(8), DesignPixels(3));
                    button.Margin = new Padding(0, DesignPixels(3), DesignPixels(4), DesignPixels(3));
                }
                playbackQueueGrid.RowTemplate.Height = QueueTrackHeight();
                for (int i = 0; i < playbackQueueGrid.Rows.Count; i++)
                    playbackQueueGrid.Rows[i].Height = playbackQueueGrid.RowTemplate.Height;
                palette.Apply(playbackQueuePanel);
                playbackQueueGrid.Invalidate();
                RefreshPlaybackQueueSummary();
                RefreshPlaybackQueueActions();
            }
            finally { playbackQueuePanel.ResumeLayout(); }
        }

        private int QueueTrackHeight() { return Math.Max(DesignPixels(46), Font.Height * 2 + DesignPixels(7)); }

        private void RefreshPlaybackQueueSummary()
        {
            playbackQueueSummary.Text = sequentialQueue.Count == 0 ? I18n.T("The playback queue is empty.") :
                I18n.T("{0} song(s) in queue", sequentialQueue.Count);
            playbackQueueNotice.Text = playbackQueueWarningKey == null ? "" : I18n.T(playbackQueueWarningKey);
            playbackQueueNotice.Visible = playbackQueueWarningKey != null;
        }

        private void RefreshPlaybackQueueRows(int selectedIndex)
        {
            if (playbackQueueGrid == null || playbackQueueGrid.IsDisposed) return;
            int previous = selectedIndex < 0 ? SelectedQueueIndex : selectedIndex;
            playbackQueueGrid.RowCount = sequentialQueue.Count;
            if (sequentialQueue.Count > 0 && previous >= 0)
                playbackQueueGrid.CurrentCell = playbackQueueGrid[0, Math.Min(previous, sequentialQueue.Count - 1)];
            playbackQueueGrid.Invalidate();
            RefreshPlaybackQueueSummary();
            RefreshPlaybackQueueActions();
        }

        private void RefreshPlaybackQueueActions()
        {
            if (playbackQueueRemove == null) return;
            int selected = SelectedQueueIndex;
            bool valid = selected >= 0 && selected < sequentialQueue.Count;
            playbackQueueRemove.Enabled = valid;
            playbackQueueUp.Enabled = valid && selected > 0;
            playbackQueueDown.Enabled = valid && selected + 1 < sequentialQueue.Count;
        }

        private void PaintPlaybackQueueTrack(object sender, DataGridViewCellPaintingEventArgs e)
        {
            if (e.RowIndex < 0 || e.RowIndex >= sequentialQueue.Count || e.ColumnIndex != 0) return;
            MusicItem item = sequentialQueue[e.RowIndex];
            Rectangle bounds = e.CellBounds;
            int inset = DesignPixels(7);
            Rectangle cover = QueueCoverBounds(bounds);
            int textLeft = cover.Right + inset;
            Rectangle top = Rectangle.FromLTRB(textLeft, bounds.Top + inset / 2, bounds.Right - inset, bounds.Top + bounds.Height / 2);
            Rectangle bottom = Rectangle.FromLTRB(textLeft, bounds.Top + bounds.Height / 2, bounds.Right - inset, bounds.Bottom - inset / 2);
            bool current = e.RowIndex == sequentialIndex;
            bool selected = (e.State & DataGridViewElementStates.Selected) != 0;
            using (var fill = new SolidBrush(selected || current || e.RowIndex == hoveredQueueRow ? palette.Selection : e.RowIndex % 2 == 0 ? palette.Surface : palette.Alternate))
                e.Graphics.FillRectangle(fill, bounds);
            if (current)
                using (var highlight = new SolidBrush(palette.Accent))
                    e.Graphics.FillRectangle(highlight, new Rectangle(bounds.Left, bounds.Top + inset, DesignPixels(3), bounds.Height - 2 * inset));
            Bitmap artwork = FindTrackArtwork(item, false);
            if (artwork == null) PaintArtworkPlaceholder(e.Graphics, cover);
            else e.Graphics.DrawImage(artwork, cover);
            bool playing = current && IsTrackCoverPlaying(item);
            if (playing || e.RowIndex == hoveredQueueRow)
                PaintCoverTransport(e.Graphics, cover, playing, false);
            var flags = TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping;
            TextRenderer.DrawText(e.Graphics, item.Title ?? "", playbackQueueGrid.Font, top, palette.Text, flags);
            TextRenderer.DrawText(e.Graphics, item.Artist ?? "", playbackQueueGrid.Font, bottom, palette.Muted, flags);
            if (selected && playbackQueueGrid.Focused)
                ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(bounds, -2, -2), palette.Text, palette.Selection);
            e.Handled = true;
        }

        private void SetHoveredQueueRow(int row)
        {
            if (row == hoveredQueueRow) return;
            if (hoveredQueueRow >= 0 && hoveredQueueRow < playbackQueueGrid.RowCount)
                playbackQueueGrid.InvalidateRow(hoveredQueueRow);
            hoveredQueueRow = row;
            if (row >= 0 && row < playbackQueueGrid.RowCount) playbackQueueGrid.InvalidateRow(row);
        }

        private Rectangle QueueCoverBounds(Rectangle bounds)
        {
            int inset = DesignPixels(7);
            int side = Math.Max(0, Math.Min(DesignPixels(37), bounds.Height - 2 * inset));
            return TrackCoverBounds(bounds, inset, side);
        }

        private bool IsQueueCoverPosition(int row, Point position)
        {
            if (row < 0 || row >= playbackQueueGrid.RowCount) return false;
            Size cell = playbackQueueGrid.GetCellDisplayRectangle(0, row, false).Size;
            return QueueCoverBounds(new Rectangle(Point.Empty, cell)).Contains(position);
        }

        private async Task ToggleQueueCoverAsync(int index)
        {
            if (index == sequentialIndex && index >= 0 && index < sequentialQueue.Count && IsTrackCoverPlaying(sequentialQueue[index]))
            { player.Pause(); return; }
            await PlayQueueIndexAsync(index);
        }

        private void RestorePlaybackQueue()
        {
            playbackQueueStore = new PlaybackQueueStore(dataDir);
            playbackQueueSaveTimer.Tick += delegate { playbackQueueSaveTimer.Stop(); SavePlaybackQueue(); };
            PlaybackQueueDocument saved = playbackQueueStore.Read();
            playbackQueueWarningKey = playbackQueueStore.Warning;
            sequentialQueue.AddRange(saved.Tracks.Select(track => track.ToMusicItem()));
            sequentialIndex = saved.CurrentIndex;
            queuePlayNext.AddRange(saved.PlayNext.Select(index => sequentialQueue[index]));
            ResetShuffle();
            RefreshPlaybackQueueRows(sequentialIndex);
        }

        private void SavePlaybackQueue()
        {
            if (playbackQueueStore == null || !playbackQueueDirty) return;
            try
            {
                PlaybackQueueDocument document = PlaybackQueueDocument.Empty();
                document.CurrentIndex = sequentialIndex;
                foreach (MusicItem item in sequentialQueue)
                {
                    string path = item.ProviderId == "local" && String.IsNullOrWhiteSpace(item.SourceId) ? item.FilePath : null;
                    document.Tracks.Add(new LibrarySong { Key = LibraryStore.KeyFor(item), ProviderId = item.ProviderId,
                        SourceId = item.SourceId, SourcePage = item.SourcePage, Title = item.Title, Artist = item.Artist,
                        DurationSeconds = item.DurationSeconds, ArtworkUrl = item.ArtworkUrl, FilePath = path });
                }
                document.PlayNext.AddRange(queuePlayNext.Select(item => sequentialQueue.IndexOf(item)));
                playbackQueueStore.Save(document);
                playbackQueueDirty = false;
                playbackQueueWarningKey = playbackQueueStore.Warning;
            }
            catch (Exception error)
            {
                if (!(error is IOException) && !(error is UnauthorizedAccessException) &&
                    !(error is InvalidDataException) && !(error is ArgumentException) &&
                    !(error is InvalidOperationException) && !(error is FormatException) && !(error is NotSupportedException)) throw;
                if (playbackQueueWarningKey == null)
                {
                    playbackQueueWarningKey = "Could not save the playback queue.";
                    AppendHistory(I18n.T(playbackQueueWarningKey));
                }
            }
            if (playbackQueueSummary != null && !playbackQueueSummary.IsDisposed) RefreshPlaybackQueueSummary();
        }

        private void DisposePlaybackQueue()
        {
            playbackQueueSaveTimer.Dispose();
            SavePlaybackQueue();
            if (playbackQueueStore != null) playbackQueueStore.Dispose();
            playbackQueueStore = null;
        }

        private void PlaybackQueueChanged(int selectedIndex)
        {
            playbackQueueDirty = true;
            if (playbackQueueStore != null)
            {
                playbackQueueSaveTimer.Stop();
                playbackQueueSaveTimer.Start();
            }
            RefreshPlaybackQueueRows(selectedIndex);
        }

        private void SetQueuePlaybackIndex(int index)
        {
            sequentialIndex = index;
            if (index >= 0) queuePlayNext.Remove(sequentialQueue[index]);
            PlaybackQueueChanged(index);
        }

        private void QueueTracks(IEnumerable<MusicItem> tracks, bool playNext)
        {
            if (tracks == null || closing || IsDisposed || Disposing) return;
            var added = tracks.Where(item => item != null).Select(CloneSequentialItem).ToList();
            if (added.Count == 0) return;
            int position = playNext ? sequentialIndex + 1 : sequentialQueue.Count;
            sequentialQueue.InsertRange(position, added);
            if (playNext) queuePlayNext.InsertRange(0, added);
            if (playbackMode == PlaybackMode.Shuffle && sequentialIndex >= 0)
            {
                ShuffleRows(added);
                shuffleOrder.AddRange(added);
            }
            PlaybackQueueChanged(position);
            if (sequentialAutoActive) UpdatePlaybackPrefetch(sequentialQueue, sequentialIndex);
            RefreshV1352Player(player.Current);
        }

        private async Task<bool> PlayRetainedQueueAsync()
        {
            if (!HasRetainedPlaybackQueue || closing) return false;
            await PlayQueueIndexAsync(sequentialIndex < 0 ? 0 : sequentialIndex);
            return true;
        }

        private async Task PlayQueueIndexAsync(int index)
        {
            if (closing || index < 0 || index >= sequentialQueue.Count) return;
            if (index == sequentialIndex && (openingPreview || IsContinuingPlayback(playback)))
            {
                if (!openingPreview && playback.State == "Paused") player.Resume();
                return;
            }
            InvalidateSequentialPlayback(false);
            sequentialAutoActive = true;
            SetQueuePlaybackIndex(index);
            ResetShuffle();
            await OpenExplicitQueueTrackAsync();
        }

        private void MovePlaybackQueueTrack(int index, int direction)
        {
            if (closing || (direction != -1 && direction != 1) || index < 0 || index >= sequentialQueue.Count ||
                index + direction < 0 || index + direction >= sequentialQueue.Count) return;
            MusicItem current = sequentialIndex < 0 ? null : sequentialQueue[sequentialIndex];
            MusicItem moved = sequentialQueue[index];
            sequentialQueue.RemoveAt(index);
            sequentialQueue.Insert(index + direction, moved);
            sequentialIndex = current == null ? -1 : sequentialQueue.IndexOf(current);
            queuePlayNext.Sort((first, second) => sequentialQueue.IndexOf(first).CompareTo(sequentialQueue.IndexOf(second)));
            PlaybackQueueChanged(index + direction);
            if (sequentialAutoActive) UpdatePlaybackPrefetch(sequentialQueue, sequentialIndex);
            RefreshV1352Player(player.Current);
        }

        private async Task RemovePlaybackQueueTrackAsync(int index)
        {
            if (closing || index < 0 || index >= sequentialQueue.Count) return;
            bool removeCurrent = index == sequentialIndex;
            bool wasActive = removeCurrent && (sequentialAutoActive || openingPreview || IsContinuingPlayback(playback));
            int next = -1;
            if (removeCurrent && sequentialQueue.Count > 1)
            {
                if (wasActive && playbackMode == PlaybackMode.Shuffle) next = MovePlaybackIndex(1, false, false);
                else if (index + 1 < sequentialQueue.Count) next = index + 1;
                else if (wasActive && playbackMode == PlaybackMode.RepeatList) next = 0;
            }

            MusicItem removed = sequentialQueue[index];
            if (wasActive) InvalidateSequentialPlayback(false);
            sequentialQueue.RemoveAt(index);
            queuePlayNext.Remove(removed);
            failedPlaybackRows.Remove(removed);
            int removedBeforePosition = 0;
            for (int i = shuffleOrder.Count - 1; i >= 0; i--)
            {
                if (!Object.ReferenceEquals(shuffleOrder[i], removed)) continue;
                if (i <= shufflePosition) removedBeforePosition++;
                shuffleOrder.RemoveAt(i);
            }
            shufflePosition = Math.Max(0, shufflePosition - removedBeforePosition);
            if (removeCurrent)
            {
                sequentialIndex = next > index ? next - 1 : next;
                if (sequentialIndex >= 0) queuePlayNext.Remove(sequentialQueue[sequentialIndex]);
                if (playbackMode != PlaybackMode.Shuffle || !wasActive) ResetShuffle();
            }
            else if (index < sequentialIndex) sequentialIndex--;

            PlaybackQueueChanged(removeCurrent && sequentialIndex >= 0 ? sequentialIndex : index);
            if (wasActive)
            {
                if (sequentialIndex < 0)
                {
                    currentTrack = null;
                    StopPreview();
                    RefreshV1352Player(player.Current);
                    return;
                }
                sequentialAutoActive = true;
                await OpenExplicitQueueTrackAsync();
            }
            else if (sequentialAutoActive) UpdatePlaybackPrefetch(sequentialQueue, sequentialIndex);
            RefreshV1352Player(player.Current);
        }
    }
}
