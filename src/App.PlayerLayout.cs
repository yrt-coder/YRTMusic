// YRT-GPT. Adaptive player and library workspace.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private TableLayoutPanel playerShell, sidebarBrand, playerIdentity, playerTransport, playerTimeline;
        private TableLayoutPanel workspaceTopBar;
        private Panel navigationSurface, workspaceHost;
        private SettingsScrollPanel sidebarNavigationScroll;
        private Padding workspaceHostPadding;
        private ThemePalette lyricsPlayerPalette;
        private FlowLayoutPanel sidebarActions;
        private readonly PlayerIconButton sidebarToggle = new PlayerIconButton { Name = "SidebarToggle" };
        private readonly PlayerIconButton sidebarSettings = new PlayerIconButton { Name = "SidebarSettings", Glyph = PlayerGlyph.Settings };
        private readonly PlayerIconButton queueButton = new PlayerIconButton { Name = "OpenPlaybackQueue", Glyph = PlayerGlyph.Queue };
        private readonly PlayerIconButton playerFavorite = new PlayerIconButton { Name = "NowPlayingFavorite", Glyph = PlayerGlyph.Heart, Enabled = false };
        private MusicItem favoritePlaybackTrack;
        private readonly PlayerIconButton volumeButton = new PlayerIconButton { Name = "PreviewVolume", Glyph = PlayerGlyph.Volume };
        private bool sidebarCollapsed;
        private readonly Label workspaceHeading = new Label { Name = "WorkspaceHeading", AutoEllipsis = true, Dock = DockStyle.Fill };
        private readonly Label navigationHeading = new Label { Name = "LibraryNavigationHeading", Tag = "muted", AutoEllipsis = true, Dock = DockStyle.Fill };
        private readonly Label playerArtist = new Label(), playerDuration = new Label();
        private readonly PictureBox playerCover = new PlayerDetailCover { Name = "NowPlayingCover", SizeMode = PictureBoxSizeMode.Zoom };
        private PlayerIconButton lyricsDisplayButton;
        private readonly PlayerIconButton playerModeButton = new PlayerIconButton { Name = "PlaybackModeButton" };
        private readonly PlayerIconButton previousTrack = new PlayerIconButton { Name = "PreviousTrack", Glyph = PlayerGlyph.Previous };
        private readonly PlayerIconButton nextTrack = new PlayerIconButton { Name = "NextTrack", Glyph = PlayerGlyph.Next };
        private readonly ContextMenuStrip playerModeMenu = new ContextMenuStrip { Name = "PlaybackModeMenu", ShowImageMargin = true, ShowCheckMargin = true };
        private readonly Dictionary<PlaybackMode, ToolStripMenuItem> playerModeItems = new Dictionary<PlaybackMode, ToolStripMenuItem>();
        private readonly List<SidebarEntry> sidebarEntries = new List<SidebarEntry>();
        private FlowLayoutPanel playerActions;
        private Font workspaceHeadingFont;
        private bool applyingLayoutMetrics;
        private int sidebarLayoutWidth;

        private sealed class SidebarEntry
        {
            internal string Page, Label;
            internal PlayerIconButton Button;
        }

        private int V1352SidebarWidth
        {
            get { return playerShell == null ? 0 : (int)playerShell.ColumnStyles[0].Width; }
        }

        private int DesignPixels(int logical)
        {
            return Math.Max(1, (int)Math.Round(logical * DeviceDpi / 96d));
        }

        private static TableLayoutPanel PlayerTable(string name, int columns, int rows)
        {
            return new TableLayoutPanel { Name = name, Tag = "card", Dock = DockStyle.Fill,
                ColumnCount = columns, RowCount = rows, Margin = Padding.Empty, Padding = Padding.Empty };
        }

        private void BuildV1352Shell(Panel host)
        {
            workspaceHost = host;
            workspaceHostPadding = host.Padding;
            playerShell = PlayerTable("MainWorkspace", 2, 3);
            playerShell.Tag = null;
            playerShell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, DesignPixels(166)));
            playerShell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            playerShell.RowStyles.Add(new RowStyle(SizeType.Absolute, DesignPixels(44)));
            playerShell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            playerShell.RowStyles.Add(new RowStyle(SizeType.Absolute, DesignPixels(98)));

            navigationSurface = new Panel { Name = "WorkspaceSidebar", Dock = DockStyle.Fill,
                Tag = "card", Margin = Padding.Empty };
            RoundWorkspaceSurface(navigationSurface, 8);
            sidebarNavigationScroll = new SettingsScrollPanel("SidebarNavigationScroll", false) { Tag = "card" };
            sidebarNavigationScroll.Host.Tag = "card";
            sidebarActions = new FlowLayoutPanel { Name = "SidebarActions", Dock = DockStyle.Bottom, WrapContents = true,
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Tag = "card", Margin = Padding.Empty };
            sidebarToggle.Click += delegate
            {
                sidebarCollapsed = !sidebarCollapsed;
                ApplyV1352LayoutMetrics();
                ScheduleSettingsSave();
            };
            sidebarSettings.Click += delegate { ShowSettingsPage(settingsSection); };
            sidebarActions.Controls.Add(sidebarToggle);
            sidebarActions.Controls.Add(sidebarSettings);
            TableLayoutPanel navigation = PlayerTable("WorkspaceNavigation", 1, 8);
            navigation.Dock = DockStyle.Top;
            navigation.AutoSize = true;
            navigation.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            navigation.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < navigation.RowCount; i++) navigation.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            sidebarBrand = PlayerTable("SidebarBrand", 2, 1);
            sidebarBrand.AutoSize = true;
            sidebarBrand.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            sidebarBrand.Dock = DockStyle.Top;
            sidebarBrand.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            sidebarBrand.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            sidebarBrand.RowStyles.Add(new RowStyle(SizeType.Absolute, DesignPixels(38)));
            navigation.Controls.Add(sidebarBrand, 0, 0);

            AddSidebarEntry(navigation, 1, "Home", "Home", PlayerGlyph.Home);
            AddSidebarEntry(navigation, 2, "Search", "Search", PlayerGlyph.Search);
            navigationHeading.UseMnemonic = false;
            navigationHeading.TextAlign = ContentAlignment.BottomLeft;
            navigation.Controls.Add(navigationHeading, 0, 3);
            AddSidebarEntry(navigation, 4, "Favorites", "Liked", PlayerGlyph.Heart);
            AddSidebarEntry(navigation, 5, "Recent", "Recently played", PlayerGlyph.Recent);
            AddSidebarEntry(navigation, 6, "Local", "Local and downloads", PlayerGlyph.Folder);
            AddSidebarEntry(navigation, 7, "Playlist", "Playlists", PlayerGlyph.Playlist);
            sidebarNavigationScroll.Controls.Add(navigation);
            navigationSurface.Controls.Add(sidebarNavigationScroll.Host);
            navigationSurface.Controls.Add(sidebarActions);

            playerShell.Controls.Add(navigationSurface, 0, 0);
            playerShell.SetRowSpan(navigationSurface, 3);
            var workspaceContent = new Panel { Name = "WorkspaceContent", Dock = DockStyle.Fill, Margin = Padding.Empty };
            layout.Padding = new Padding(DesignPixels(14), DesignPixels(6), DesignPixels(4), DesignPixels(4));
            workspaceContent.Controls.Add(layout);
            BuildWorkspaceHome(workspaceContent);
            BuildSettingsPage(workspaceContent);
            BuildLyricsDisplay(workspaceContent);
            workspaceContent.Controls.Add(CreatePlaybackQueuePanel());
            playerShell.Controls.Add(workspaceContent, 1, 1);
            playerShell.Controls.Add(playerHost, 1, 2);
            host.Controls.Add(playerShell);
            playerShell.SizeChanged += delegate { ApplyV1352LayoutMetrics(); };
        }

        private void AddSidebarEntry(TableLayoutPanel navigation, int row, string page, string label, PlayerGlyph glyph)
        {
            PlayerIconButton button = new PlayerIconButton
            {
                Name = "Sidebar" + page, Glyph = glyph, Dock = DockStyle.Top, ShowCaption = true,
                Margin = new Padding(0, 2, 0, 2)
            };
            button.Click += delegate
            {
                if (closing || !lyricsDisplayOpen && !SettingsPageVisible && libraryPage == page)
                {
                    if (page == "Search" && !closing) keyword.Focus();
                    return;
                }
                if (page == "Playlist") ShowPlaylists(false);
                else ShowLibraryPage(page);
                if (page == "Search" && libraryPage == "Search") keyword.Focus();
            };
            sidebarEntries.Add(new SidebarEntry { Page = page, Label = label, Button = button });
            navigation.Controls.Add(button, 0, row);
        }

        private bool IsSidebarPage(string page)
        {
            return !SettingsPageVisible && (libraryPage == page || page == "Local" &&
                (libraryPage == "Downloaded" || IsVideoLibraryPage || libraryPage == "Active" || libraryPage == "Recycle"));
        }

        private void ConfigureV1352Workspace(Control brand, Control searchRow, Control actions)
        {
            layout.SuspendLayout();
            try
            {
                layout.Controls.Remove(brand);
                brandIcon.Margin = new Padding(0, 0, DesignPixels(8), 0);
                brandIcon.Anchor = AnchorStyles.Left;
                brandTitle.AutoSize = false;
                brandTitle.Dock = DockStyle.Fill;
                brandTitle.AutoEllipsis = true;
                brandTitle.TextAlign = ContentAlignment.MiddleLeft;
                brandTitle.Margin = Padding.Empty;
                sidebarBrand.Controls.Add(brandIcon, 0, 0);
                // The old two-row header assigned the icon a row span of two.
                sidebarBrand.SetRowSpan(brandIcon, 1);
                sidebarBrand.Controls.Add(brandTitle, 1, 0);

                TableLayoutPanel header = PlayerTable("WorkspaceHeader", 1, 2);
                header.Tag = null;
                header.AutoSize = true;
                header.Dock = DockStyle.Top;
                header.Margin = new Padding(0, 0, 0, DesignPixels(8));
                header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                header.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                workspaceHeading.UseMnemonic = false;
                workspaceHeading.TextAlign = ContentAlignment.MiddleLeft;
                workspaceHeading.Margin = Padding.Empty;
                brandHint.Margin = new Padding(0, DesignPixels(3), 0, DesignPixels(2));
                header.Controls.Add(workspaceHeading, 0, 0);
                header.Controls.Add(brandHint, 0, 1);
                layout.Controls.Add(header, 0, 0);
                brand.Dispose();

                TableLayoutPanel commands = PlayerTable("WorkspaceCommands", 1, 4);
                commands.Tag = null;
                commands.AutoSize = false;
                commands.Dock = DockStyle.Top;
                commands.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                for (int row = 0; row < commands.RowCount; row++)
                    commands.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
                notice.Margin = new Padding(0, DesignPixels(5), 0, DesignPixels(4));
                actions.Margin = new Padding(0, DesignPixels(2), 0, DesignPixels(5));
                status.Margin = new Padding(0, 0, 0, DesignPixels(5));
                commands.Controls.Add(notice, 0, 0);
                commands.Controls.Add(actions, 0, 1);
                commands.Controls.Add(status, 0, 2);
                commands.Controls.Add(progressHost, 0, 3);
                ConfigureWorkspaceCommandHeight(commands);
                layout.Controls.Add(commands, 0, 2);
                searchRow.Margin = new Padding(0, 0, 0, DesignPixels(3));
                BuildWorkspaceTopBar(searchRow);
                results.BorderStyle = BorderStyle.None;
                results.CellBorderStyle = DataGridViewCellBorderStyle.None;
                results.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
                results.ColumnHeadersDefaultCellStyle.Padding = new Padding(DesignPixels(6), 0, 0, 0);
                results.DefaultCellStyle.Padding = new Padding(DesignPixels(6), 0, 0, 0);
                RoundWorkspaceSurface(results, 5);
                libraryHeading.Visible = false;
                backToSearch.Visible = false;
            }
            finally { layout.ResumeLayout(true); }
            RefreshV1352LayoutLanguage();
        }

        private void BuildWorkspaceTopBar(Control search)
        {
            layout.Controls.Remove(search);
            workspaceTopBar = PlayerTable("WorkspaceTopBar", 4, 1);
            workspaceTopBar.Tag = null;
            workspaceTopBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, DesignPixels(76)));
            workspaceTopBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            workspaceTopBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, DesignPixels(10)));
            workspaceTopBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            workspaceTopBar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            workspaceTopBar.Padding = new Padding(DesignPixels(20), 0, DesignPixels(9), 0);
            search.Dock = DockStyle.None;
            search.AutoSize = false;
            search.Anchor = AnchorStyles.Left;
            search.Margin = Padding.Empty;
            workspaceTopBar.Controls.Add(BuildWorkspaceHistory(), 0, 0);
            workspaceTopBar.Controls.Add(search, 1, 0);

            playerShell.Controls.Add(workspaceTopBar, 1, 0);
            workspaceTopBar.SizeChanged += delegate { RefreshWorkspaceTopBar(); };
        }

        private void UpdateWorkspaceSearchVisibility()
        {
            bool showSource = !SettingsPageVisible && libraryPage == "Search";
            searchRow.SuspendLayout();
            try
            {
                searchSource.Visible = showSource;
                searchRow.Visible = showSource || !SettingsPageVisible && libraryPage == "Home";
                RefreshWorkspaceTopBar();
            }
            finally { searchRow.ResumeLayout(true); }
        }

        private void RefreshWorkspaceTopBar()
        {
            if (workspaceTopBar == null) return;
            int searchHeight = (int)searchRow.RowStyles[0].Height;
            if (searchRow.Height != searchHeight) searchRow.Height = searchHeight;
            int historyWidth = workspaceTopBar.Controls.ContainsKey("WorkspaceHistory") ? (int)workspaceTopBar.ColumnStyles[0].Width : 0;
            int available = Math.Max(0, workspaceTopBar.ClientSize.Width - workspaceTopBar.Padding.Horizontal - historyWidth - DesignPixels(54));
            int sourceWidth = searchSource.Visible ? searchSource.Width : 0;
            int width = Math.Min(DesignPixels(210) + sourceWidth + DesignPixels(9), available);
            if (width > 0 && searchRow.Width != width) searchRow.Width = width;
            int barHeight = Math.Max(DesignPixels(39), searchHeight + DesignPixels(7));
            playerShell.RowStyles[0].Height = lyricsDisplayOpen ? 0 : barHeight;
            RefreshWorkspaceHistoryLayout();
        }

        protected override bool ProcessCmdKey(ref Message message, Keys keyData)
        {
            if (HandleLocalPlaybackKeys(keyData)) return true;
            if (!lyricsDisplayOpen && (keyData & Keys.Modifiers) == Keys.Alt)
            {
                switch (keyData & Keys.KeyCode)
                {
                    case Keys.Left: NavigateWorkspaceHistory(-1); return true;
                    case Keys.Right: NavigateWorkspaceHistory(1); return true;
                    case Keys.F:
                    case Keys.E: ShowSettingsGroup(SettingsSection.General, "SettingsCommonActions"); return true;
                    case Keys.V: ShowSettingsGroup(SettingsSection.General, "SettingsAppearanceGroup"); return true;
                    case Keys.S: ShowSettingsPage(settingsSection); return true;
                    case Keys.H: ShowSettingsGroup(SettingsSection.General, "SettingsProductGroup"); return true;
                }
            }
            if (keyData == (Keys.Control | Keys.R)) { refreshSearchMenu.PerformClick(); return true; }
            if (keyData == (Keys.Control | Keys.O)) { openDirectoryMenu.PerformClick(); return true; }
            if (keyData == (Keys.Control | Keys.Shift | Keys.D)) { chooseDirectoryMenu.PerformClick(); return true; }
            if (!SettingsPageVisible && keyData == (Keys.Control | Keys.D) && downloadMenu.Enabled)
            { downloadMenu.PerformClick(); return true; }
            return base.ProcessCmdKey(ref message, keyData);
        }

        private static void ConfigureWorkspaceCommandHeight(TableLayoutPanel commands)
        {
            bool measuring = false;
            Action measure = delegate
            {
                if (measuring || commands.ClientSize.Width == 0) return;
                measuring = true;
                try
                {
                    int totalHeight = 0;
                    foreach (Control control in commands.Controls)
                    {
                        int width = Math.Max(1, commands.ClientSize.Width - control.Margin.Horizontal);
                        int height = control.Visible
                            ? control.GetPreferredSize(new Size(width, 0)).Height + control.Margin.Vertical : 0;
                        RowStyle row = commands.RowStyles[commands.GetRow(control)];
                        if (row.Height != height) row.Height = height;
                        totalHeight += height;
                    }
                    if (commands.Height != totalHeight) commands.Height = totalHeight;
                }
                finally { measuring = false; }
            };
            commands.Layout += delegate { measure(); };
            foreach (Control control in commands.Controls)
            {
                control.VisibleChanged += delegate { measure(); };
                control.SizeChanged += delegate { measure(); };
            }
        }

        private bool CanRetryGequhaiSearch()
        {
            return libraryPage == "Search" && !SettingsPageVisible && searchSource.SelectedIndex == 0 &&
                !collecting && !searchComplete && !searchCancelled && !String.IsNullOrWhiteSpace(gequhaiRetryQuery);
        }

        private void RefreshWorkspaceCommands()
        {
            var commands = layout == null ? null : layout.Controls["WorkspaceCommands"];
            Control actions = commands == null ? null : commands.Controls["WorkspaceActions"];
            if (actions == null) return;
            bool transferVisible = RefreshWorkspaceFeedback();
            bool actionsVisible = CanRetryGequhaiSearch() || (busy && transferVisible) ||
                (libraryPage != "Search" && libraryPage != "Recycle" && DisplayedItems.Any(IsRetryable)) ||
                IsSavedMediaPage && localBatchSelection;
            actions.Visible = actionsVisible;
            commands.PerformLayout();
        }

        private void BuildV1352PlayerBar()
        {
            playerHost.Name = "OnlinePlayerBar";
            playerHost.Tag = "card";
            playerHost.Dock = DockStyle.Fill;
            playerHost.AutoSize = false;
            playerHost.ColumnCount = 3;
            playerHost.RowCount = 1;
            playerHost.Margin = new Padding(0, DesignPixels(1), 0, 0);
            playerHost.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, DesignPixels(232)));
            playerHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            playerHost.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, DesignPixels(180)));
            playerHost.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            EventHandler shape = delegate { UpdatePlayerHostShape(); };
            playerHost.HandleCreated += shape;
            playerHost.SizeChanged += shape;
            playerHost.DpiChangedAfterParent += shape;
            UpdatePlayerHostShape();

            playerIdentity = PlayerTable("NowPlayingIdentity", 2, 2);
            playerIdentity.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, DesignPixels(66)));
            playerIdentity.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            playerIdentity.RowStyles.Add(new RowStyle(SizeType.Percent, 54));
            playerIdentity.RowStyles.Add(new RowStyle(SizeType.Percent, 46));
            playerCover.Anchor = AnchorStyles.None;
            playerCover.TabStop = true;
            playerCover.AccessibleRole = AccessibleRole.PushButton;
            playerCover.Cursor = Cursors.Hand;
            playerCover.Click += delegate { if (lyricsDisplayButton != null) lyricsDisplayButton.PerformClick(); };
            playerCover.KeyDown += delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Space && e.KeyCode != Keys.Enter) return;
                e.Handled = e.SuppressKeyPress = true;
                if (lyricsDisplayButton != null) lyricsDisplayButton.PerformClick();
            };
            playerCover.Margin = Padding.Empty;
            RoundWorkspaceSurface(playerCover, 8);
            playerIdentity.Controls.Add(playerCover, 0, 0);
            playerIdentity.SetRowSpan(playerCover, 2);
            SetPlayerLabel(playbackTitle, "OnlineTrack", ContentAlignment.BottomLeft, false);
            SetPlayerLabel(playerArtist, "NowPlayingArtist", ContentAlignment.TopLeft, true);
            playerIdentity.Controls.Add(playbackTitle, 1, 0);
            playerIdentity.Controls.Add(playerArtist, 1, 1);
            playerHost.Controls.Add(playerIdentity, 0, 0);

            playerTransport = PlayerTable("PlayerTransport", 1, 2);
            playerTransport.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            playerTransport.RowStyles.Add(new RowStyle(SizeType.Percent, 62));
            playerTransport.RowStyles.Add(new RowStyle(SizeType.Percent, 38));
            playerActions = new FlowLayoutPanel { Name = "PlayerActions", Tag = "card",
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
                FlowDirection = FlowDirection.LeftToRight, Anchor = AnchorStyles.None, Margin = Padding.Empty };
            playerModeButton.AccessibleRole = AccessibleRole.ButtonDropDown;
            playerModeButton.Click += delegate { ShowPlayerModeMenu(); };
            previousTrack.Click += async delegate { await NavigatePlaybackAsync(-1); };
            playPause.Name = "PlayPausePreview";
            playPause.Primary = true;
            playPause.Glyph = PlayerGlyph.Play;
            playPause.Click += async delegate { await TogglePlaybackAsync(); };
            nextTrack.Click += async delegate { await NavigatePlaybackAsync(1); };
            playerActions.Controls.AddRange(new Control[] { playerModeButton, previousTrack, playPause, nextTrack });
            playerTransport.Controls.Add(playerActions, 0, 0);

            playerTimeline = PlayerTable("PlayerTimeline", 3, 1);
            playerTimeline.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            playerTimeline.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            playerTimeline.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            playerTimeline.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            SetPlayerLabel(playbackTime, "PreviewTime", ContentAlignment.MiddleRight, true);
            playbackTime.AutoSize = true;
            SetPlayerLabel(playerDuration, "PreviewDuration", ContentAlignment.MiddleLeft, true);
            playerDuration.AutoSize = true;
            playbackSeek.Dock = DockStyle.Fill;
            playerTimeline.Controls.Add(playbackTime, 0, 0);
            playerTimeline.Controls.Add(playbackSeek, 1, 0);
            playerTimeline.Controls.Add(playerDuration, 2, 0);
            playerTransport.Controls.Add(playerTimeline, 0, 1);
            playerHost.Controls.Add(playerTransport, 1, 0);

            TableLayoutPanel playerAudio = PlayerTable("PlayerAudio", 4, 2);
            playerAudio.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            playerAudio.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            playerAudio.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            playerAudio.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            playerAudio.RowStyles.Add(new RowStyle(SizeType.Percent, 62));
            playerAudio.RowStyles.Add(new RowStyle(SizeType.Percent, 38));
            playerFavorite.Anchor = AnchorStyles.Right;
            playerFavorite.Click += delegate { if (currentTrack != null) ToggleLiked(currentTrack); };
            playerAudio.Controls.Add(playerFavorite, 0, 0);
            playerAudio.SetRowSpan(playerFavorite, 2);
            volumeButton.Anchor = AnchorStyles.None;
            playerAudio.Controls.Add(volumeButton, 1, 0);
            playerAudio.SetRowSpan(volumeButton, 2);
            BuildVolumePopup();
            queueButton.Anchor = AnchorStyles.None;
            queueButton.Click += delegate { TogglePlaybackQueue(); };
            lyricsDisplayButton = CreateLyricsDisplayButton();
            lyricsDisplayButton.Anchor = AnchorStyles.None;
            playerAudio.Controls.Add(lyricsDisplayButton, 2, 0);
            playerAudio.SetRowSpan(lyricsDisplayButton, 2);
            playerAudio.Controls.Add(queueButton, 3, 0);
            playerAudio.SetRowSpan(queueButton, 2);
            playerHost.Controls.Add(playerAudio, 2, 0);

            AddPlayerMode(PlaybackMode.Shuffle);
            AddPlayerMode(PlaybackMode.Order);
            AddPlayerMode(PlaybackMode.RepeatOne);
            AddPlayerMode(PlaybackMode.RepeatList);
            RefreshV1352LayoutLanguage();
            ApplyV1352LayoutMetrics();
        }

        private static void RoundWorkspaceSurface(Control surface, int radius)
        {
            EventHandler round = delegate { RoundedControlShape.Clip(surface, radius); };
            surface.HandleCreated += round;
            surface.SizeChanged += round;
            surface.DpiChangedAfterParent += round;
            round(surface, EventArgs.Empty);
        }

        private static void SetPlayerLabel(Label label, string name, ContentAlignment align, bool muted)
        {
            label.Name = name;
            label.Tag = muted ? "muted" : null;
            label.AutoEllipsis = true;
            label.AutoSize = false;
            label.Dock = DockStyle.Fill;
            label.TextAlign = align;
            label.UseMnemonic = false;
            label.Margin = Padding.Empty;
        }

        private void AddPlayerMode(PlaybackMode mode)
        {
            ToolStripMenuItem item = new ToolStripMenuItem { Name = "PlaybackMode" + mode, CheckOnClick = false };
            item.Click += delegate { SetPlaybackMode(mode); RefreshPlayerModeButton(); };
            playerModeItems.Add(mode, item);
            playerModeMenu.Items.Add(item);
        }

        private static PlayerGlyph PlaybackModeGlyph(PlaybackMode mode)
        {
            switch (mode)
            {
                case PlaybackMode.Shuffle: return PlayerGlyph.Shuffle;
                case PlaybackMode.RepeatOne: return PlayerGlyph.RepeatOne;
                case PlaybackMode.RepeatList: return PlayerGlyph.RepeatList;
                default: return PlayerGlyph.Order;
            }
        }

        private void ShowPlayerModeMenu()
        {
            RefreshPlayerModeButton();
            playerModeMenu.Show(playerModeButton, new Point(0, 0), ToolStripDropDownDirection.AboveRight);
        }

        private void RefreshPlayerModeButton()
        {
            string current = I18n.T(PlaybackModeLabel(playbackMode));
            SetPlayerButtonName(playerModeButton, I18n.T("Playback mode") + " · " + current);
            playerModeButton.Glyph = PlaybackModeGlyph(playbackMode);
            foreach (KeyValuePair<PlaybackMode, ToolStripMenuItem> entry in playerModeItems)
                entry.Value.Checked = entry.Key == playbackMode;
        }

        private void SetPlayerButtonName(PlayerIconButton button, string text, string accessibleName = null)
        {
            accessibleName = accessibleName ?? text;
            if (button.Text == text && button.AccessibleName == accessibleName) return;
            button.Text = text;
            button.AccessibleName = accessibleName;
            tips.SetToolTip(button, accessibleName);
        }

        private static string SidebarCaption(SidebarEntry entry)
        {
            return entry.Page == "Local" && I18n.Language == "en"
                ? "Local & Downloads" : I18n.T(entry.Label);
        }

        private void RefreshV1352LayoutLanguage()
        {
            if (playerShell == null) return;
            navigationHeading.Text = I18n.T("Library");
            foreach (SidebarEntry entry in sidebarEntries)
                SetPlayerButtonName(entry.Button, SidebarCaption(entry), I18n.T(entry.Label));
            RefreshWorkspaceNavigation();
            RefreshVolumeSurface();
            SetPlayerButtonName(sidebarToggle, I18n.T(sidebarCollapsed ? "Expand sidebar" : "Collapse sidebar"));
            sidebarToggle.Glyph = sidebarCollapsed ? PlayerGlyph.Expand : PlayerGlyph.Collapse;
            SetPlayerButtonName(sidebarSettings, I18n.T("Open settings"));
            RefreshWorkspaceHistoryAppearance();
            SetPlayerButtonName(queueButton, I18n.T("Playback queue"));
            RefreshPlayerFavorite();
            playerCover.AccessibleName = I18n.T("Expand song details");
            tips.SetToolTip(playerCover, playerCover.AccessibleName);
            RefreshLyricsDisplayAppearance();
            SetPlayerButtonName(previousTrack, I18n.T("Previous track"));
            SetPlayerButtonName(nextTrack, I18n.T("Next track"));
            foreach (KeyValuePair<PlaybackMode, ToolStripMenuItem> entry in playerModeItems)
                entry.Value.Text = I18n.T(PlaybackModeLabel(entry.Key));
            RefreshPlayerModeButton();
        }

        private void RefreshWorkspaceNavigation()
        {
            foreach (SidebarEntry entry in sidebarEntries)
                entry.Button.Highlighted = IsSidebarPage(entry.Page);
            string title;
            switch (libraryPage)
            {
                case "Home": title = "Home"; break;
                case "Favorites": title = "Liked"; break;
                case "Recent": title = "Recently played"; break;
                case "Local":
                case "Downloaded":
                case DownloadedVideosPage:
                case "Active": title = "Local and downloads"; break;
                case "Recycle": title = "Recycle bin"; break;
                default: title = "Search"; break;
            }
            workspaceHeading.Text = I18n.T(title);
            if (libraryPage == "Playlist") workspaceHeading.Text = GetPlaylistHeading();
            brandHint.Visible = false;
            sidebarSettings.Highlighted = SettingsPageVisible;
        }

        private void RefreshV1352Player(PlaybackSnapshot snapshot)
        {
            if (snapshot == null || playerTransport == null) return;
            MusicItem item = currentTrack;
            if (!ReferenceEquals(item, favoritePlaybackTrack)) RefreshPlayerFavorite();
            playbackTitle.Text = item == null || String.IsNullOrWhiteSpace(item.Title)
                ? (String.IsNullOrWhiteSpace(snapshot.Title) ? I18n.T("Nothing playing") : snapshot.Title) : item.Title;
            playerArtist.Text = item == null ? "" : item.Artist ?? "";
            if (auditionPlaybackTicket != null && String.Equals(snapshot.Url, auditionPlaybackTicket.Url, StringComparison.Ordinal))
                playerArtist.Text = I18n.T("Audition") + (String.IsNullOrWhiteSpace(playerArtist.Text) ? "" : " · " + playerArtist.Text);
            if (item != null && (openingPreview || snapshot.State == "Loading" || snapshot.State == "Buffering" || snapshot.State == "Failed"))
            {
                string state = I18n.T(openingPreview ? "Loading" : snapshot.State);
                playerArtist.Text = String.IsNullOrWhiteSpace(playerArtist.Text) ? state : playerArtist.Text + " · " + state;
            }
            string tip = playbackTitle.Text + (String.IsNullOrWhiteSpace(playerArtist.Text) ? "" : " · " + playerArtist.Text);
            if (!String.IsNullOrWhiteSpace(snapshot.Error)) tip += Environment.NewLine + snapshot.Error;
            tips.SetToolTip(playbackTitle, tip);
            tips.SetToolTip(playerArtist, tip);

            double duration = snapshot.DurationSeconds.GetValueOrDefault();
            if (!seeking) RefreshV1352SeekTarget(snapshot.PositionSeconds, duration);
            else playerDuration.Text = DurationText(duration);
            bool pauseAction = openingPreview || snapshot.State == "Playing" || snapshot.State == "Buffering";
            playPause.Glyph = pauseAction ? PlayerGlyph.Pause : PlayerGlyph.Play;
            SetPlayerButtonName(playPause, I18n.T(openingPreview ? "Cancel opening" : (pauseAction ? "Pause" : "Play")));
            playPause.Enabled = !closing && (openingPreview || pauseAction || snapshot.State == "Paused" ||
                currentTrack != null || SelectedPlaybackItem() != null || HasRetainedPlaybackQueue);
            previousTrack.Enabled = !closing && CanNavigatePlayback(-1);
            nextTrack.Enabled = !closing && CanNavigatePlayback(1);
            RefreshTaskbarPlayback();
            playerModeButton.Enabled = !closing;
            RefreshPlayerModeButton();
            UpdateNowPlayingArtwork(playerCover, item);
        }

        private void RefreshPlayerFavorite()
        {
            favoritePlaybackTrack = currentTrack;
            playerFavorite.Enabled = !closing && currentTrack != null && library != null;
            bool liked = playerFavorite.Enabled && library.IsFavorite(currentTrack);
            playerFavorite.Glyph = liked ? PlayerGlyph.HeartFilled : PlayerGlyph.Heart;
            SetPlayerButtonName(playerFavorite, I18n.T(liked ? "Unlike" : "Like"));
        }

        private void RefreshV1352SeekTarget(double position, double duration)
        {
            playbackTime.Text = FormatPlaybackTime(position);
            playerDuration.Text = DurationText(duration);
        }

        private static string DurationText(double seconds)
        {
            return seconds > 0 && !Double.IsNaN(seconds) && !Double.IsInfinity(seconds)
                ? FormatPlaybackTime(seconds) : "—";
        }

        private void ApplyV1352LayoutMetrics()
        {
            if (playerShell == null || applyingLayoutMetrics || playerShell.IsDisposed) return;
            applyingLayoutMetrics = true;
            playerShell.SuspendLayout();
            try
            {
                int total = playerShell.ClientSize.Width;
                if (total <= 0) total = Math.Max(ClientSize.Width - DesignPixels(24), DesignPixels(640));
                bool compactNavigation = sidebarCollapsed;
                int sidePadding = DesignPixels(8);
                int brandSide = DesignPixels(28);
                int brandGap = compactNavigation ? 0 : DesignPixels(5);
                int widest = sidebarEntries.Max(x => TextRenderer.MeasureText(SidebarCaption(x), x.Button.Font,
                    Size.Empty, TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width);
                Size brandText = TextRenderer.MeasureText(I18n.T("YRT Music"), brandTitle.Font, Size.Empty,
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                int fullSidebar = Math.Max(DesignPixels(158), widest + DesignPixels(PlayerIconButton.CaptionChromeWidth) + 2 * sidePadding + 1);
                int brandWidth = brandSide + brandGap + brandText.Width + 2 * sidePadding;
                fullSidebar = Math.Max(fullSidebar, brandWidth);
                sidebarLayoutWidth = compactNavigation ? DesignPixels(62) : fullSidebar;
                playerShell.ColumnStyles[0].Width = lyricsDisplayOpen ? 0 : sidebarLayoutWidth;
                navigationSurface.Padding = new Padding(sidePadding, DesignPixels(10), sidePadding, DesignPixels(8));
                layout.Padding = new Padding(DesignPixels(20), DesignPixels(5), DesignPixels(12), DesignPixels(5));
                int sidebarActionSide = DesignPixels(37);
                sidebarToggle.Size = sidebarSettings.Size = new Size(sidebarActionSide, sidebarActionSide);
                sidebarToggle.Margin = sidebarSettings.Margin = new Padding(0, DesignPixels(3), DesignPixels(4), 0);
                foreach (SidebarEntry entry in sidebarEntries)
                {
                    entry.Button.ShowCaption = !compactNavigation;
                    entry.Button.Height = Math.Max(DesignPixels(36), entry.Button.Font.Height + DesignPixels(8));
                }
                navigationHeading.Visible = !compactNavigation;
                navigationHeading.Height = Math.Max(DesignPixels(30), navigationHeading.Font.Height + DesignPixels(8));
                navigationHeading.Margin = new Padding(DesignPixels(8), DesignPixels(4), 0, DesignPixels(4));
                sidebarBrand.Padding = new Padding(0, 0, 0, DesignPixels(10));
                brandTitle.Visible = !compactNavigation;
                brandTitle.MaximumSize = Size.Empty;
                brandIcon.Size = new Size(brandSide, brandSide);
                brandIcon.Margin = new Padding(0, 0, brandGap, 0);
                sidebarBrand.RowStyles[0].Height = compactNavigation
                    ? brandSide : Math.Max(brandSide, brandText.Height + DesignPixels(4));
                if (resultArea != null)
                {
                    RefreshLocalLibraryMetrics();
                    RefreshLocalLibraryTabCaptions();
                    if (IsVideoLibraryPage) RefreshDownloadedVideoAppearance();
                }
                workspaceHeading.Height = workspaceHeading.Font.Height + DesignPixels(4);
                RefreshV1352LayoutLanguage();
                RefreshWorkspaceTopBar();

                DataGridViewColumn titleColumn = results.Columns["Title"];
                int titleHeight = (titleColumn == null ? results.Font : titleColumn.DefaultCellStyle.Font ?? results.Font).Height;
                int detailHeight = (results.DefaultCellStyle.Font ?? results.Font).Height;
                int rowHeight = Math.Max(DesignPixels(52), titleHeight + detailHeight + DesignPixels(8));
                if (results.RowTemplate.Height != rowHeight)
                {
                    results.RowTemplate.Height = rowHeight;
                    foreach (DataGridViewRow row in results.Rows) if (row.Height != rowHeight) row.Height = rowHeight;
                }
                if (playerTransport == null) return;
                ResizeV1352Player(Math.Max(1, total - V1352SidebarWidth - playerHost.Margin.Horizontal));
                UpdateSettingsHeadingMetrics();
                RefreshPlaybackQueueAppearance();
            }
            finally
            {
                playerShell.ResumeLayout(true);
                applyingLayoutMetrics = false;
            }
        }

        private void ResizeV1352Player(int total)
        {
            bool compact = total < DesignPixels(740);
            int left = Math.Min(DesignPixels(compact ? 178 : 288), (int)(total * 0.27));
            int right = Math.Min(DesignPixels(compact ? 132 : 228), (int)(total * 0.24));
            playerHost.ColumnStyles[0].Width = left;
            playerHost.ColumnStyles[2].Width = right;
            playerHost.Padding = new Padding(DesignPixels(8), DesignPixels(5), DesignPixels(8), DesignPixels(5));
            int barHeight = Math.Max(DesignPixels(compact ? 72 : 79),
                playbackTitle.Font.Height + playerArtist.Font.Height + DesignPixels(23));
            playerShell.RowStyles[2].Height = barHeight;
            int coverSide = DesignPixels(compact ? 37 : 45);
            playerCover.Size = new Size(coverSide, coverSide);
            playerIdentity.ColumnStyles[0].Width = coverSide + DesignPixels(14);
            int buttonSide = DesignPixels(compact ? 31 : 35);
            int audioGap = DesignPixels(1);
            int audioSide = Math.Max(1, Math.Min(buttonSide, right / 4 - 2 * audioGap));
            foreach (Control button in playerHost.Controls["PlayerAudio"].Controls)
            {
                button.Size = new Size(audioSide, audioSide);
                button.Margin = new Padding(audioGap, 0, audioGap, 0);
            }
            foreach (Control button in playerActions.Controls)
            {
                button.Size = new Size(button == playPause ? buttonSide + DesignPixels(14) : buttonSide, buttonSide);
                button.Margin = new Padding(DesignPixels(3), 0, DesignPixels(3), 0);
            }
            playerTimeline.Margin = new Padding(DesignPixels(compact ? 5 : 18), 0, DesignPixels(compact ? 5 : 18), 0);
            playbackSeek.Margin = new Padding(DesignPixels(5), 0, DesignPixels(5), 0);
            playbackTime.MinimumSize = playerDuration.MinimumSize = new Size(TextRenderer.MeasureText("00:00", playbackTime.Font).Width, 0);
        }

        private void ApplyV1352LayoutTheme()
        {
            if (playerShell == null) return;
            sidebarNavigationScroll.ApplyPalette(palette);
            foreach (RoundedWorkspaceButtonColumn column in results.Columns.OfType<RoundedWorkspaceButtonColumn>())
                column.Palette = palette;
            foreach (SidebarEntry entry in sidebarEntries) entry.Button.UsePalette(palette);
            foreach (PlayerIconButton button in new[] { playerModeButton, previousTrack, playPause, nextTrack,
                sidebarToggle, sidebarSettings, queueButton, lyricsDisplayButton, volumeButton, workspaceBack, workspaceForward }.Where(x => x != null))
                button.UsePalette(palette);
            RefreshLyricsDisplayAppearance();
            if (workspaceTopBar != null)
            {
                workspaceTopBar.BackColor = menu.BackColor = palette.Background;
                var searchPill = searchRow.Controls["SearchField"] as RoundedFieldHost;
                if (searchPill != null) searchPill.UsePalette(palette,
                    UseReferenceLibraryColors ? Color.FromArgb(224, 224, 224) : (Color?)null);
                search.UsePalette(palette);
            }
            playbackSeek.UsePalette(palette);
            playbackSeek.BackColor = palette.Surface;
            playbackVolume.BackColor = palette.Surface;
            palette.Apply(playerModeMenu);
            int iconSize = DesignPixels(21);
            playerModeMenu.Font = playerHost.Font;
            playerModeMenu.ImageScalingSize = new Size(iconSize, iconSize);
            foreach (KeyValuePair<PlaybackMode, ToolStripMenuItem> entry in playerModeItems)
            {
                Image previous = entry.Value.Image;
                entry.Value.ImageScaling = ToolStripItemImageScaling.None;
                entry.Value.Image = PlayerArt.MenuIcon(PlaybackModeGlyph(entry.Key), iconSize, palette.Text);
                if (previous != null) previous.Dispose();
            }
            if (playerTransport != null) UpdateNowPlayingArtwork(playerCover, currentTrack);
            ApplyLyricsPlayerSurface();
        }

        private Color LyricsPlaybackAccent
        {
            get { return SystemInformation.HighContrast ? SystemColors.Highlight : Color.FromArgb(250, 77, 88); }
        }

        private void UpdateLyricsWorkspaceLayout()
        {
            if (playerShell == null || closing) return;
            bool wasApplyingMetrics = applyingLayoutMetrics;
            applyingLayoutMetrics = true;
            playerShell.SuspendLayout();
            try
            {
                navigationSurface.Visible = !lyricsDisplayOpen;
                workspaceTopBar.Visible = !lyricsDisplayOpen;
                workspaceHost.Padding = lyricsDisplayOpen ? Padding.Empty : workspaceHostPadding;
                playerHost.Margin = lyricsDisplayOpen ? Padding.Empty : new Padding(0, DesignPixels(1), 0, 0);
                playerShell.ColumnStyles[0].Width = lyricsDisplayOpen ? 0 : sidebarLayoutWidth;
                RefreshWorkspaceTopBar();
                int width = workspaceHost.ClientSize.Width - workspaceHost.Padding.Horizontal;
                ResizeV1352Player(Math.Max(1, width - V1352SidebarWidth - playerHost.Margin.Horizontal));
                ApplyLyricsPlayerSurface();
                RefreshWorkspaceNavigation();
            }
            finally
            {
                playerShell.ResumeLayout(true);
                applyingLayoutMetrics = wasApplyingMetrics;
            }
        }

        private void ApplyLyricsPlayerSurface()
        {
            if (playerTransport == null) return;
            bool shouldRound = !lyricsDisplayOpen;
            if (shouldRound != (playerHost.Region != null)) UpdatePlayerHostShape();
            playPause.PrimaryAccent = lyricsDisplayOpen ? LyricsPlaybackAccent :
                UseReferenceLibraryColors ? Color.FromArgb(0, 221, 124) : Color.Empty;
            playPause.Invalidate();
            Color surface = palette.Surface;
            ThemePalette controls = palette;
            if (lyricsDisplayOpen)
            {
                surface = SystemInformation.HighContrast ? SystemColors.Window : LyricsSceneBlack;
                lyricsPlayerPalette = ThemePalette.Create("Custom", ThemePalette.ColorToHex(surface),
                    ThemePalette.ColorToHex(LyricsPlaybackAccent));
                controls = lyricsPlayerPalette;
            }
            else lyricsPlayerPalette = null;
            (SystemInformation.HighContrast ? palette : controls).ApplyTitleBar(this);
            workspaceHost.BackColor = playerShell.BackColor = lyricsDisplayOpen ? surface : palette.Background;
            playerHost.BackColor = playerIdentity.BackColor = playerTransport.BackColor = playerActions.BackColor =
                playerTimeline.BackColor = playerHost.Controls["PlayerAudio"].BackColor = surface;
            Color text = lyricsDisplayOpen && SystemInformation.HighContrast ? SystemColors.WindowText : controls.Text;
            playbackTitle.ForeColor = text;
            playerArtist.ForeColor = playbackTime.ForeColor = playerDuration.ForeColor = volumeLabel.ForeColor =
                lyricsDisplayOpen && SystemInformation.HighContrast ? text : controls.Muted;
            foreach (PlayerIconButton button in new[] { playerModeButton, previousTrack, playPause, nextTrack, lyricsDisplayButton, queueButton, volumeButton, playerFavorite })
                button.UsePalette(controls);
            playbackSeek.UsePalette(controls);
            playbackSeek.SetTrackColors(lyricsDisplayOpen && !SystemInformation.HighContrast ? Color.FromArgb(102, 107, 111) :
                    UseReferenceLibraryColors ? Color.FromArgb(209, 209, 209) : Color.Empty,
                lyricsDisplayOpen && !SystemInformation.HighContrast ? Color.FromArgb(248, 248, 248) :
                    UseReferenceLibraryColors ? Color.FromArgb(28, 28, 28) : Color.Empty);
            playbackSeek.BackColor = playbackVolume.BackColor = surface;
            playbackVolume.ActiveColor = controls.Accent;
            playbackVolume.TrackColor = controls.Muted;
            playbackVolume.ThumbColor = controls.Surface;
            playbackVolume.ForeColor = text;
            ApplyVolumePopupPalette(controls, surface);
        }

        private void UpdatePlayerHostShape()
        {
            if (!lyricsDisplayOpen) RoundedControlShape.Clip(playerHost, 5);
            else if (playerHost.Region != null) playerHost.Region = null;
        }

        private void DisposeV1352Layout()
        {
            foreach (ToolStripMenuItem item in playerModeItems.Values)
            {
                Image image = item.Image;
                item.Image = null;
                if (image != null) image.Dispose();
            }
            playerModeMenu.Dispose();
            volumePopup.Dispose();

        }
    }
}
