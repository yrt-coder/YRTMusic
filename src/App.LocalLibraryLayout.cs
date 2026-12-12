// YRT-GPT. In-window local library tabs, actions and row presentation.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private readonly FlowLayoutPanel localLibraryTabs = new FlowLayoutPanel
        {
            Name = "LocalLibraryTabs", Dock = DockStyle.Top, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Visible = false
        };
        private readonly LibraryActionButton localPlayAll = new LibraryActionButton(PlayerGlyph.Play);
        private readonly LibraryActionButton localAdd = new LibraryActionButton(PlayerGlyph.Add);
        private readonly LibraryActionButton localMore = new LibraryActionButton(PlayerGlyph.More, false);
        private readonly TableLayoutPanel localActions = new TableLayoutPanel
        {
            Name = "LocalLibraryActions", ColumnCount = 3, RowCount = 1, Margin = Padding.Empty,
            AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Visible = false
        };
        private readonly ContextMenuStrip localAddMenu = new ContextMenuStrip(), localMoreMenu = new ContextMenuStrip();
        private ToolStripMenuItem localBatchMenuItem;
        private string[] regularLibraryColumnOrder;
        private bool localBatchSelection, savedColumnsApplied, localSurfaceApplied;

        private bool IsLocalLibraryPage { get { return IsSavedMediaPage || IsVideoLibraryPage || libraryPage == "Active"; } }
        private bool UseReferenceLibraryColors { get { return !palette.IsDark && themeMode != "Custom" && !SystemInformation.HighContrast; } }
        private Color LibraryCanvas { get { return UseReferenceLibraryColors ? Color.FromArgb(242, 242, 242) : palette.Background; } }
        private Color LibraryInk { get { return UseReferenceLibraryColors ? Color.FromArgb(24, 24, 24) : palette.Text; } }
        private Color LibraryMuted { get { return UseReferenceLibraryColors ? Color.FromArgb(92, 92, 92) : palette.Muted; } }
        private Color LibraryHover { get { return UseReferenceLibraryColors ? Color.FromArgb(220, 220, 220) : palette.Selection; } }
        private Color LibraryMarker { get { return UseReferenceLibraryColors ? Color.FromArgb(0, 189, 104) : palette.Success; } }

        private void BuildLocalLibraryLayout()
        {
            var header = (TableLayoutPanel)layout.Controls["WorkspaceHeader"];
            header.RowCount++;
            header.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
            header.Controls.Add(localLibraryTabs, 0, 2);
            header.SizeChanged += delegate { MeasureLocalTabsHeight(); };
            localLibraryTabs.Controls.AddRange(new Control[] { localTab, downloadedTab, downloadedVideoTab, activeTab });

            localPlayAll.Name = "LocalPlayAll";
            localAdd.Name = "LocalAdd";
            localMore.Name = "LocalMore";
            ConfigureButton(localPlayAll, "Play", false, async delegate
            {
                MusicItem item = libraryItems.FirstOrDefault();
                if (item != null) await PlayItemAsync(item);
            });
            ConfigureButton(localAdd, "Add", false, delegate { ShowLocalLibraryMenu(localAdd, localAddMenu); });
            ConfigureButton(localMore, "More actions", false, delegate { ShowLocalLibraryMenu(localMore, localMoreMenu); });
            for (int index = 0; index < 3; index++) localActions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            localActions.Controls.Add(localPlayAll, 0, 0);
            localActions.Controls.Add(localAdd, 1, 0);
            localActions.Controls.Add(localMore, 2, 0);
            libraryNavigation.Controls.Add(localActions);
            AddLocalMenuItem(localAddMenu, "LocalAddFiles", "Add files...", async delegate { await ImportLibraryFilesAsync(false); });
            AddLocalMenuItem(localAddMenu, "LocalAddFolder", "Add folder...", async delegate { await ImportLibraryFilesAsync(true); });
            localBatchMenuItem = AddLocalMenuItem(localMoreMenu, "LocalBatchSelect", "Batch selection",
                delegate { SetLocalBatchSelection(!localBatchSelection); });
            AddLocalMenuItem(localMoreMenu, "LocalAudioDownloadHistory", "Audio download history", delegate { ShowHistory(); });
            AddLocalMenuItem(localMoreMenu, "LocalOpenDownloads", "Open download folder", delegate { OpenOutputDirectory(); });
            AddLocalMenuItem(localMoreMenu, "LocalRecycleBin", "Recycle bin", delegate { ShowLibraryPage("Recycle"); });
            localMoreMenu.Opening += delegate
            {
                localBatchMenuItem.Visible = IsSavedMediaPage;
                localBatchMenuItem.Checked = localBatchSelection;
                localBatchMenuItem.Text = I18n.T(localBatchSelection ? "Exit batch selection" : "Batch selection");
            };
            foreach (Button action in new Button[] { localPlayAll, localAdd, localMore })
            {
                action.Visible = false;
                action.EnabledChanged += delegate { ApplyLocalActionPalette((LibraryActionButton)action); };
            }

            var availability = new DataGridViewTextBoxColumn
            {
                Name = "LocalAvailable", HeaderText = "", DataPropertyName = "State", Visible = false,
                ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = DesignPixels(40), MinimumWidth = 16
            };
            results.Columns.Add(availability);
            regularLibraryColumnOrder = results.Columns.Cast<DataGridViewColumn>().OrderBy(x => x.DisplayIndex)
                .Select(x => x.Name).ToArray();
        }

        private static ToolStripMenuItem AddLocalMenuItem(ContextMenuStrip menu, string name, string key, EventHandler handler)
        {
            var item = new ToolStripMenuItem(I18n.T(key)) { Name = name, Tag = key };
            item.Click += handler;
            menu.Items.Add(item);
            return item;
        }

        private void ShowLocalLibraryMenu(Control anchor, ContextMenuStrip menu)
        {
            menu.Font = layout.Font;
            foreach (ToolStripItem item in menu.Items) item.Text = I18n.T((string)item.Tag);
            palette.Apply(menu);
            menu.Show(anchor, new Point(0, anchor.Height));
        }

        private void SetLocalBatchSelection(bool enabled)
        {
            if (!IsSavedMediaPage) return;
            layout.SuspendLayout();
            try
            {
                localBatchSelection = enabled;
                if (!enabled) SetAllSelected(false);
                RefreshLocalLibraryLayout();
                UpdateSelection();
            }
            finally { layout.ResumeLayout(true); }
            LayoutLibraryNavigation();
        }

        private void RefreshLocalLibraryLayout()
        {
            localPlayAll.Visible = localAdd.Visible = IsSavedMediaPage;
            localMore.Visible = localActions.Visible = IsLocalLibraryPage && !IsVideoLibraryPage;
            removeLibrary.Visible = libraryPage != "Search" && libraryPage != "Active" &&
                libraryPage != "Playlist" && (!IsSavedMediaPage || localBatchSelection);
            results.Columns["Selected"].Visible = !IsSavedMediaPage || localBatchSelection;
            results.Columns["Download"].Visible = libraryPage == "Search" || libraryPage == "Recycle";
            results.Columns["State"].Visible = !IsSavedMediaPage && libraryPage != "Search";
            results.Columns["LocalAvailable"].Visible = IsSavedMediaPage;
            if (savedColumnsApplied != IsSavedMediaPage)
            {
                savedColumnsApplied = IsSavedMediaPage;
                string[] leading = { "Selected", "Title", "Favorite", "SongAdd", "SongActions", "LocalAvailable",
                    "Provider", "Album", "Duration", "Size" };
                string[] order = savedColumnsApplied
                    ? leading.Concat(regularLibraryColumnOrder.Except(leading)).ToArray() : regularLibraryColumnOrder;
                for (int index = 0; index < order.Length; index++) results.Columns[order[index]].DisplayIndex = index;
            }
            RefreshLocalLibraryMetrics();
            if (IsLocalLibraryPage) RefreshLocalLibraryTabCaptions();
            ApplyLocalLibrarySurface();
        }

        private void RefreshLocalLibraryTabCaptions()
        {
            if (library == null || !IsLocalLibraryPage && libraryPage != "Recycle") return;
            int total, downloads;
            library.GetFileCounts(out total, out downloads);
            SetLocalTabCaption(localTab, "Local songs", total);
            SetLocalTabCaption(downloadedTab, "Downloaded songs", downloads);
            SetLocalTabCaption(downloadedVideoTab, "Downloaded videos", service.VideoDownloads.Read().Count);
            SetLocalTabCaption(activeTab, "Active downloads", pendingDownloads.Count);
            MeasureLocalTabsHeight();
        }

        private void MeasureLocalTabsHeight()
        {
            var header = localLibraryTabs.Parent as TableLayoutPanel;
            if (header == null) return;
            int height = 0;
            if (IsLocalLibraryPage || libraryPage == "Recycle")
            {
                int rowWidth = 0;
                int rowHeight = 0;
                foreach (Control tab in localLibraryTabs.Controls)
                {
                    int width = tab.Width + tab.Margin.Horizontal;
                    if (rowWidth > 0 && rowWidth + width > header.ClientSize.Width)
                    { height += rowHeight; rowWidth = rowHeight = 0; }
                    rowWidth += width;
                    rowHeight = Math.Max(rowHeight, tab.Height + tab.Margin.Vertical);
                }
                height += rowHeight + localLibraryTabs.Margin.Vertical;
            }
            if (header.RowStyles[2].Height != height) header.RowStyles[2].Height = height;
        }

        private void SetLocalTabCaption(LibraryTabButton tab, string key, int count)
        {
            string caption = I18n.T(key);
            string text = caption + (I18n.Language == "en" ? " " : "") + count.ToString();
            if (tab.Text != text) tab.Text = text;
            tab.AccessibleName = caption + " · " + count.ToString();
            Size preferred = new Size(TextRenderer.MeasureText(text, tab.Font).Width + DesignPixels(6),
                Math.Max(DesignPixels(39), tab.Font.Height + DesignPixels(15)));
            if (tab.Size != preferred)
            {
                tab.MinimumSize = tab.MaximumSize = Size.Empty;
                tab.Size = preferred;
                tab.MinimumSize = tab.MaximumSize = preferred;
            }
            tab.Margin = new Padding(0, 0, DesignPixels(29), 0);
            tab.Invalidate();
        }

        private void RefreshLocalLibraryMetrics()
        {
            if (workspaceHeadingFont == null) return;
            localLibraryTabs.Margin = IsLocalLibraryPage ? new Padding(0, DesignPixels(9), 0, DesignPixels(5)) : Padding.Empty;
            DataGridViewColumn available = results.Columns["LocalAvailable"];
            if (available != null) available.Width = DesignPixels(38);
            DataGridViewColumn album = results.Columns["Album"], sizeColumn = results.Columns["Size"];
            album.FillWeight = 46;
            sizeColumn.MinimumWidth = Math.Max(DesignPixels(66), SongColumnTextWidth(sizeColumn, "999.9 MB"));
            foreach (LibraryActionButton button in new[] { localPlayAll, localAdd, localMore })
            {
                int height = Math.Max(DesignPixels(32), button.Font.Height + DesignPixels(10));
                int width = button == localMore ? height : TextRenderer.MeasureText(button.Text, button.Font).Width + DesignPixels(44);
                var size = new Size(width, height);
                if (button.Size != size)
                {
                    button.MinimumSize = button.MaximumSize = Size.Empty;
                    button.Size = size;
                    button.MinimumSize = button.MaximumSize = size;
                }
                button.Margin = new Padding(0, 0, DesignPixels(15), 0);
                button.AccessibleName = button.Text;
                tips.SetToolTip(button, button.Text);
            }
        }

        private void ApplyLocalLibrarySurface()
        {
            if (resultArea == null) return;
            if (IsVideoLibraryPage) RefreshDownloadedVideoAppearance();
            bool local = IsLocalLibraryPage;
            if (!local && !localSurfaceApplied) return;
            localSurfaceApplied = local;
            if (!local)
            {
                palette.Apply(layout);
                foreach (string name in new[] { "Album", "Duration", "Size", "Provider" })
                {
                    results.Columns[name].DefaultCellStyle.ForeColor = Color.Empty;
                    results.Columns[name].DefaultCellStyle.SelectionForeColor = Color.Empty;
                }
                ApplyLyricsPlayerSurface();
                return;
            }
            bool neutral = UseReferenceLibraryColors;
            Color surface = LibraryCanvas;
            layout.BackColor = resultArea.BackColor = libraryBar.BackColor = libraryNavigation.BackColor = localActions.BackColor = surface;
            localLibraryTabs.BackColor = surface;
            layout.Controls["WorkspaceHeader"].BackColor = surface;
            layout.Controls["WorkspaceCommands"].BackColor = surface;
            workspaceHeading.ForeColor = LibraryInk;
            results.BackgroundColor = surface;
            results.DefaultCellStyle.ForeColor = results.RowsDefaultCellStyle.ForeColor = LibraryInk;
            results.RowsDefaultCellStyle.BackColor = surface;
            results.AlternatingRowsDefaultCellStyle.BackColor = neutral ? Color.FromArgb(235, 235, 235) : palette.Alternate;
            Color selectionColor = LibraryHover;
            results.DefaultCellStyle.SelectionBackColor = results.RowsDefaultCellStyle.SelectionBackColor =
                results.AlternatingRowsDefaultCellStyle.SelectionBackColor = selectionColor;
            foreach (DataGridViewColumn column in results.Columns)
            {
                column.HeaderCell.Style.BackColor = surface;
                column.HeaderCell.Style.ForeColor = LibraryMuted;
            }
            foreach (string name in new[] { "Album", "Duration", "Size", "Provider" })
            {
                results.Columns[name].DefaultCellStyle.ForeColor = LibraryMuted;
                results.Columns[name].DefaultCellStyle.SelectionForeColor = LibraryInk;
            }
            foreach (LibraryActionButton button in new[] { localPlayAll, localAdd, localMore }) ApplyLocalActionPalette(button);
            ApplyLyricsPlayerSurface();
        }

        private void ApplyLocalActionPalette(LibraryActionButton button)
        {
            button.SetAppearance(LibraryCanvas, UseReferenceLibraryColors ? Color.FromArgb(222, 222, 222) : palette.Alternate,
                LibraryHover, button.Enabled ? LibraryInk : LibraryMuted);
        }

        private void PaintLocalAvailability(DataGridViewCellPaintingEventArgs e)
        {
            e.Paint(e.ClipBounds, DataGridViewPaintParts.Background | DataGridViewPaintParts.SelectionBackground |
                DataGridViewPaintParts.Focus);
            MusicItem item = DisplayedItems[e.RowIndex];
            LocalMediaDetails details;
            if (item.State == "Completed" && !String.IsNullOrEmpty(item.FilePath) &&
                localMediaDetails.TryGetValue(item.FilePath, out details) && details.Presence == LocalFilePresence.Present)
            {
                float scale = e.Graphics.DpiX / 96f;
                RectangleF badge = LibraryArtwork.CenteredSongActionGlyph(e.CellBounds, scale, 13);
                float x = badge.X, y = badge.Y, side = badge.Width;
                SmoothingMode previous = e.Graphics.SmoothingMode;
                e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                using (var fill = new SolidBrush(LibraryMarker))
                using (GraphicsPath shape = PlayerArt.Rounded(badge, 4 * scale))
                    e.Graphics.FillPath(fill, shape);
                using (var pen = new Pen(ThemePalette.ContrastRatio(LibraryMarker, Color.White) >= 2.4 ? Color.White : Color.Black,
                    LibraryArtwork.SongActionStroke(scale)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                    e.Graphics.DrawLines(pen, new[] { new PointF(x + side * .25f, y + side * .51f),
                        new PointF(x + side * .44f, y + side * .69f), new PointF(x + side * .76f, y + side * .34f) });
                e.Graphics.SmoothingMode = previous;
            }
            e.Handled = true;
        }
    }

    internal sealed class LibraryTabButton : Button
    {
        private Color canvas, ink, hover, activeInk, marker;
        private bool selected, mouseOver;

        internal LibraryTabButton()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        internal void SetAppearance(bool active, Color background, Color text, Color hoverColor, Color activeText, Color accent)
        { selected = active; canvas = background; ink = text; hover = hoverColor; activeInk = activeText; marker = accent; Invalidate(); }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); mouseOver = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); mouseOver = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (canvas.IsEmpty) { base.OnPaint(e); return; }
            e.Graphics.Clear(canvas);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float scale = e.Graphics.DpiX / 96f;
            if (mouseOver && !selected)
                using (var bg = new SolidBrush(hover))
                using (var outline = PlayerArt.Rounded(Rectangle.Inflate(ClientRectangle, 0, -3), 6 * scale)) e.Graphics.FillPath(bg, outline);
            var textArea = new Rectangle(0, 0, Width, Math.Max(1, Height - (int)(6 * scale)));
            TextRenderer.DrawText(e.Graphics, Text, Font, textArea, selected ? activeInk : ink,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            if (selected)
            {
                float width = Math.Min(25 * scale, Width / 3f), height = Math.Max(2, 3 * scale);
                using (var accent = new SolidBrush(marker))
                using (var line = PlayerArt.Rounded(new RectangleF((Width - width) / 2, Height - height - 1, width, height), height / 2))
                    e.Graphics.FillPath(accent, line);
            }
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(textArea, -2, -1), ink, canvas);
        }
    }

    internal sealed class LibraryActionButton : Button
    {
        private readonly PlayerGlyph glyph;
        private readonly bool showText;
        private Color canvas, fill, hover, ink;
        private bool mouseOver;

        internal LibraryActionButton(PlayerGlyph icon, bool caption = true)
        {
            glyph = icon;
            showText = caption;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }

        internal void SetAppearance(Color background, Color button, Color over, Color text)
        {
            if (canvas == background && fill == button && hover == over && ink == text) return;
            canvas = background; fill = button; hover = over; ink = text;
            Invalidate();
        }

        protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); mouseOver = true; Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); mouseOver = false; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (canvas.IsEmpty) { base.OnPaint(e); return; }
            e.Graphics.Clear(canvas);
            e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            Rectangle bounds = Rectangle.Inflate(ClientRectangle, -1, -1);
            using (var shape = PlayerArt.Rounded(bounds, bounds.Height / 2f))
            using (var color = new SolidBrush(mouseOver && Enabled ? hover : fill)) e.Graphics.FillPath(color, shape);
            float scale = e.Graphics.DpiX / 96f, side = Math.Min(19 * scale, Height - 6);
            float x = showText ? 11 * scale : (Width - side) / 2;
            PlayerArt.Draw(e.Graphics, glyph, new RectangleF(x, (Height - side) / 2, side, side), ink);
            if (showText)
            {
                int textX = (int)Math.Ceiling(x + side + 3 * scale);
                TextRenderer.DrawText(e.Graphics, Text, Font, new Rectangle(textX, 0, Width - textX, Height), ink,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
            }
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, Rectangle.Inflate(bounds, -5, -4), ink, fill);
        }
    }
}
