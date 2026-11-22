// YRT-GPT. Back and Forward for the main workspace.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private const int MaximumWorkspaceHistory = 64;
        private readonly PlayerIconButton workspaceBack = new PlayerIconButton { Name = "WorkspaceBack", Glyph = PlayerGlyph.Back };
        private readonly PlayerIconButton workspaceForward = new PlayerIconButton { Name = "WorkspaceForward", Glyph = PlayerGlyph.Forward };
        private readonly List<WorkspaceRoute> workspaceHistory = new List<WorkspaceRoute> { new WorkspaceRoute("Home") };
        private int workspaceHistoryIndex;
        private bool restoringWorkspaceHistory;

        private sealed class WorkspaceRoute
        {
            internal readonly string Page;
            internal readonly SettingsSection Section;
            internal readonly bool FavoritePlaylists;
            internal readonly string SettingsGroup;
            internal string PlaylistId;

            internal WorkspaceRoute(string page, SettingsSection section = SettingsSection.General,
                bool favoritePlaylists = false, string playlistId = null, string settingsGroup = null)
            {
                Page = page;
                Section = section;
                SettingsGroup = settingsGroup;
                FavoritePlaylists = favoritePlaylists;
                PlaylistId = playlistId;
            }

            internal bool HasSameView(WorkspaceRoute other)
            {
                return Page == other.Page && (Page != "Settings" || Section == other.Section && SettingsGroup == other.SettingsGroup) &&
                    (Page != "Playlist" || FavoritePlaylists == other.FavoritePlaylists);
            }
        }

        private Control BuildWorkspaceHistory()
        {
            var navigation = new FlowLayoutPanel { Name = "WorkspaceHistory", Dock = DockStyle.Fill,
                Margin = Padding.Empty, WrapContents = false, TabIndex = 0 };
            workspaceBack.Click += delegate { NavigateWorkspaceHistory(-1); };
            workspaceForward.Click += delegate { NavigateWorkspaceHistory(1); };
            navigation.Controls.Add(workspaceBack);
            navigation.Controls.Add(workspaceForward);
            RefreshWorkspaceHistoryButtons();
            return navigation;
        }

        private void RefreshWorkspaceHistoryLayout()
        {
            int width = DesignPixels(76);
            if (workspaceTopBar.ColumnStyles[0].Width != width) workspaceTopBar.ColumnStyles[0].Width = width;
            Size size = new Size(DesignPixels(30), DesignPixels(30));
            int inset = Math.Max(0, (workspaceTopBar.ClientSize.Height - size.Height) / 2);
            workspaceBack.Size = workspaceForward.Size = size;
            workspaceBack.Margin = new Padding(0, inset, DesignPixels(7), 0);
            workspaceForward.Margin = new Padding(0, inset, 0, 0);
        }

        private void RefreshWorkspaceHistoryAppearance()
        {
            SetPlayerButtonName(workspaceBack, I18n.T("Go back"));
            SetPlayerButtonName(workspaceForward, I18n.T("Go forward"));
            workspaceBack.UsePalette(palette);
            workspaceForward.UsePalette(palette);
        }

        private WorkspaceRoute GetWorkspaceRoute()
        {
            return SettingsPageVisible ? new WorkspaceRoute("Settings", settingsSection, settingsGroup: settingsRouteGroup) :
                new WorkspaceRoute(libraryPage, favoritePlaylists: favoritePlaylistsOnly, playlistId: openPlaylistId);
        }

        private void RecordWorkspaceRoute()
        {
            if (restoringWorkspaceHistory || lyricsDisplayOpen) return;
            WorkspaceRoute route = GetWorkspaceRoute();
            WorkspaceRoute current = workspaceHistory[workspaceHistoryIndex];
            if (current.HasSameView(route) && (route.Page != "Playlist" || current.PlaylistId == route.PlaylistId)) return;

            int forwardCount = workspaceHistory.Count - workspaceHistoryIndex - 1;
            workspaceHistory.RemoveRange(workspaceHistoryIndex + 1, forwardCount);
            workspaceHistory.Add(route);
            if (workspaceHistory.Count > MaximumWorkspaceHistory) workspaceHistory.RemoveAt(0);
            workspaceHistoryIndex = workspaceHistory.Count - 1;
            RefreshWorkspaceHistoryButtons();
        }

        private void NavigateWorkspaceHistory(int delta)
        {
            if (closing || lyricsDisplayOpen || libraryOperation || busy && collecting || applyingInlineCacheSettings) return;
            int index = workspaceHistoryIndex + delta;
            if (index < 0 || index >= workspaceHistory.Count) return;

            WorkspaceRoute route = workspaceHistory[index];
            restoringWorkspaceHistory = true;
            try
            {
                if (route.Page == "Settings") ShowSettingsGroup(route.Section, route.SettingsGroup);
                else if (route.Page == "Playlist")
                {
                    if (openPlaylistId != route.PlaylistId) ClearPlaylistSongSelection();
                    openPlaylistId = route.PlaylistId;
                    ShowPlaylists(route.FavoritePlaylists);
                }
                else ShowLibraryPage(route.Page);

                WorkspaceRoute actual = GetWorkspaceRoute();
                if (route.HasSameView(actual))
                {
                    route.PlaylistId = actual.PlaylistId;
                    workspaceHistoryIndex = index;
                }
            }
            finally
            {
                restoringWorkspaceHistory = false;
                RefreshWorkspaceHistoryButtons();
            }
        }

        private void RefreshWorkspaceHistoryButtons()
        {
            workspaceBack.Enabled = workspaceHistoryIndex > 0;
            workspaceForward.Enabled = workspaceHistoryIndex < workspaceHistory.Count - 1;
        }
    }
}
