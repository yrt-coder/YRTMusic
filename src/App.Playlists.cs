// YRT-GPT. Playlist actions share the main song list and player.
using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private PlaylistStore playlists;
        private string openPlaylistId;
        private bool favoritePlaylistsOnly, refreshingPlaylistPicker;
        private readonly RoundedComboBox playlistPicker = new RoundedComboBox
        {
            Name = "PlaylistPicker", DropDownStyle = ComboBoxStyle.DropDownList
        };
        private readonly Label playlistNotice = new Label
        {
            Name = "PlaylistNotice", AutoSize = true, Tag = "muted"
        };
        private readonly LibraryTabButton ownPlaylistsTab = new LibraryTabButton();
        private readonly LibraryTabButton favoritePlaylistsTab = new LibraryTabButton();
        private readonly RoundedWorkspaceButton createPlaylist = new RoundedWorkspaceButton();
        private readonly LibraryActionButton playlistMore = new LibraryActionButton(PlayerGlyph.More, false);
        private readonly ContextMenuStrip playlistActions = new ContextMenuStrip { Name = "PlaylistActionsMenu" };
        private ToolStripMenuItem renamePlaylist, favoritePlaylist, deletePlaylist, movePlaylistUp, movePlaylistDown, removePlaylistTracks;
        private Control[] playlistControls;

        private void InitializePlaylists()
        {
            playlists = new PlaylistStore(dataDir);
        }

        private void BuildPlaylistUi()
        {
            ConfigurePlaylistButton(ownPlaylistsTab, "My playlists", "MyPlaylistsTab", delegate { ShowPlaylists(false); });
            ConfigurePlaylistButton(favoritePlaylistsTab, "Favorite playlists", "FavoritePlaylistsTab", delegate { ShowPlaylists(true); });
            ConfigurePlaylistButton(createPlaylist, "New playlist", "NewPlaylist", delegate { CreatePlaylistFromUi(); });
            ConfigurePlaylistButton(playlistMore, "More actions", "PlaylistMore", delegate { ShowLocalLibraryMenu(playlistMore, playlistActions); });
            renamePlaylist = AddLocalMenuItem(playlistActions, "RenamePlaylist", "Rename", delegate { RenamePlaylistFromUi(); });
            favoritePlaylist = AddLocalMenuItem(playlistActions, "FavoritePlaylist", "Favorite playlist", delegate { TogglePlaylistFavorite(); });
            deletePlaylist = AddLocalMenuItem(playlistActions, "DeletePlaylist", "Delete playlist", delegate { DeletePlaylistFromUi(); });
            movePlaylistUp = AddLocalMenuItem(playlistActions, "MovePlaylistTrackUp", "Move up", delegate { MovePlaylistTrack(-1); });
            movePlaylistDown = AddLocalMenuItem(playlistActions, "MovePlaylistTrackDown", "Move down", delegate { MovePlaylistTrack(1); });
            removePlaylistTracks = AddLocalMenuItem(playlistActions, "RemovePlaylistTracks", "Remove songs", delegate { RemoveTracksFromPlaylist(); });
            playlistPicker.SelectedIndexChanged += delegate
            {
                if (refreshingPlaylistPicker || libraryPage != "Playlist") return;
                MusicPlaylist selected = playlistPicker.SelectedItem as MusicPlaylist;
                openPlaylistId = selected == null ? null : selected.Id;
                ClearPlaylistSongSelection();
                RefreshOpenPlaylist();
                RecordWorkspaceRoute();
            };
            results.CurrentCellChanged += delegate { if (libraryPage == "Playlist") RefreshPlaylistActionState(!busy && !closing); };
            playlistControls = new Control[] { ownPlaylistsTab, favoritePlaylistsTab, playlistPicker, createPlaylist,
                playlistMore, playlistNotice };
            foreach (Control control in playlistControls) control.Visible = false;
            libraryNavigation.Controls.AddRange(playlistControls);
        }

        private void ConfigurePlaylistButton(Button button, string label, string name, EventHandler click)
        {
            ConfigureButton(button, label, false, click);
            button.Name = name;
            button.AccessibleName = button.Text;
            button.Margin = new Padding(0, 0, DesignPixels(6), DesignPixels(4));
        }

        private void ShowPlaylists(bool favoritesOnly)
        {
            if (closing || libraryOperation || busy && collecting) return;
            bool filterChanged = favoritePlaylistsOnly != favoritesOnly;
            string previous = openPlaylistId;
            favoritePlaylistsOnly = favoritesOnly;
            RefreshPlaylistPicker();
            if (filterChanged || libraryPage != "Playlist" || previous != openPlaylistId) ClearPlaylistSongSelection();
            ShowLibraryPage("Playlist");
        }

        private void ConfigurePlaylistPage(bool visible)
        {
            if (playlistControls == null) return;
            foreach (Control control in playlistControls) control.Visible = visible;
            if (!visible) return;
            removeLibrary.Visible = false;
            libraryHeading.Visible = false;
            backToSearch.Visible = false;
            RefreshPlaylistsLanguage();
            RefreshPlaylistsTheme();
        }

        private string GetPlaylistHeading()
        {
            return I18n.T("Playlists");
        }

        private void RefreshPlaylistPicker()
        {
            List<MusicPlaylist> choices = playlists.GetPlaylists(favoritePlaylistsOnly);
            refreshingPlaylistPicker = true;
            playlistPicker.BeginUpdate();
            try
            {
                playlistPicker.Items.Clear();
                playlistPicker.Items.AddRange(choices.Cast<object>().ToArray());
                int index = choices.FindIndex(playlist => playlist.Id == openPlaylistId);
                if (index < 0 && choices.Count > 0) index = 0;
                playlistPicker.SelectedIndex = index;
                openPlaylistId = index < 0 ? null : choices[index].Id;
            }
            finally { playlistPicker.EndUpdate(); refreshingPlaylistPicker = false; }
        }

        private void LoadPlaylistTracks()
        {
            MusicPlaylist playlist = playlists.GetPlaylist(openPlaylistId);
            if (playlist == null) return;
            var available = library.GetFiles().Where(file => File.Exists(file.FilePath)).ToLookup(file => file.SongKey);
            foreach (LibrarySong track in playlist.Tracks)
            {
                MusicItem item = track.ToMusicItem();
                LibraryFile file = available[track.Key].FirstOrDefault();
                if (file != null)
                {
                    item.FilePath = file.FilePath;
                    item.State = "Completed";
                }
                else if (String.Equals(item.ProviderId, "local", StringComparison.OrdinalIgnoreCase))
                    item.State = "Missing file";
                libraryItems.Add(item);
            }
        }

        private void RefreshOpenPlaylist()
        {
            if (libraryPage != "Playlist") return;
            ReloadLibraryRows();
            RefreshPlaylistsLanguage();
            RefreshPlaylistsTheme();
            UpdateSelection();
            LayoutLibraryNavigation();
        }

        private void RefreshPlaylistsLanguage()
        {
            if (playlistControls == null || libraryPage != "Playlist") return;
            MusicPlaylist selected = playlistPicker.SelectedItem as MusicPlaylist;
            favoritePlaylist.Tag = selected != null && selected.IsFavorite ? "Unfavorite playlist" : "Favorite playlist";
            favoritePlaylist.Text = I18n.T((string)favoritePlaylist.Tag);
            int side = Math.Max(DesignPixels(32), playlistMore.Font.Height + DesignPixels(10));
            playlistMore.MinimumSize = playlistMore.MaximumSize = Size.Empty;
            playlistMore.Size = playlistMore.MinimumSize = playlistMore.MaximumSize = new Size(side, side);
            foreach (Button button in playlistControls.OfType<Button>()) button.AccessibleName = button.Text;
            playlistPicker.AccessibleName = I18n.T("Choose a playlist");
            int minimumWidth = Math.Max(DesignPixels(156), TextRenderer.MeasureText(playlistPicker.AccessibleName, Font).Width + DesignPixels(33));
            int selectedWidth = selected == null ? 0 : TextRenderer.MeasureText(selected.Name, Font).Width + DesignPixels(33);
            playlistPicker.Width = Math.Max(minimumWidth, Math.Min(selectedWidth, DesignPixels(240)));
            SizePlaylistPickerDropdown(playlistPicker);
            tips.SetToolTip(playlistPicker, selected == null ? playlistPicker.AccessibleName : selected.Name);
            playlistPicker.Margin = new Padding(0, 0, DesignPixels(6), DesignPixels(4));
            string label = playlists.LoadWarning;
            if (label == null && selected == null)
                label = favoritePlaylistsOnly ? "No favorite playlists yet." : "No playlists yet.";
            else if (label == null && libraryItems.Count == 0)
                label = "No songs in this playlist yet.";
            playlistNotice.Text = label == null ? "" : I18n.T(label);
            playlistNotice.Visible = label != null;
        }

        private void RefreshPlaylistsTheme()
        {
            if (playlistControls == null || libraryPage != "Playlist") return;
            Color canvas = palette.Background;
            ownPlaylistsTab.SetAppearance(!favoritePlaylistsOnly, canvas, palette.Text, palette.Selection, palette.Success, LibraryMarker);
            favoritePlaylistsTab.SetAppearance(favoritePlaylistsOnly, canvas, palette.Text, palette.Selection, palette.Success, LibraryMarker);
            ApplyLocalActionPalette(playlistMore);
            foreach (RoundedWorkspaceButton button in playlistControls.OfType<RoundedWorkspaceButton>())
            {
                button.BackColor = palette.Alternate;
                button.FlatAppearance.MouseOverBackColor = palette.Selection;
                button.FlatAppearance.BorderSize = 0;
            }
        }

        private void RefreshPlaylistActionState(bool idle)
        {
            if (playlistControls == null || libraryPage != "Playlist") return;
            bool writable = idle && playlists.CanEdit;
            bool selected = writable && openPlaylistId != null;
            int row = results.CurrentRow == null ? -1 : results.CurrentRow.Index;
            createPlaylist.Enabled = writable;
            playlistMore.Enabled = selected;
            renamePlaylist.Enabled = favoritePlaylist.Enabled = deletePlaylist.Enabled = selected;
            movePlaylistUp.Enabled = selected && row > 0 && row < libraryItems.Count;
            movePlaylistDown.Enabled = selected && row >= 0 && row < libraryItems.Count - 1;
            removePlaylistTracks.Enabled = selected && libraryItems.Count > 0;
        }

        private void ClearPlaylistSongSelection()
        {
            foreach (MusicItem item in libraryItems) item.Selected = false;
        }

        private void CreatePlaylistFromUi()
        {
            string name = AskPlaylistName("New playlist", "");
            if (name == null) return;
            UpdatePlaylistFromUi(delegate
            {
                openPlaylistId = playlists.Create(name);
                ClearPlaylistSongSelection();
                ShowPlaylists(false);
            });
        }

        private void RenamePlaylistFromUi()
        {
            MusicPlaylist selected = playlistPicker.SelectedItem as MusicPlaylist;
            if (selected == null) return;
            string name = AskPlaylistName("Rename playlist", selected.Name);
            if (name == null) return;
            UpdatePlaylistFromUi(delegate
            {
                playlists.Rename(selected.Id, name);
                RefreshPlaylistPicker();
                RefreshOpenPlaylist();
            });
        }

        private void TogglePlaylistFavorite()
        {
            string id = openPlaylistId;
            if (id == null) return;
            UpdatePlaylistFromUi(delegate
            {
                playlists.ToggleFavorite(id);
                RefreshPlaylistPicker();
                if (openPlaylistId != id) ClearPlaylistSongSelection();
                RefreshOpenPlaylist();
            });
        }

        private void DeletePlaylistFromUi()
        {
            MusicPlaylist selected = playlistPicker.SelectedItem as MusicPlaylist;
            if (selected == null || MessageBox.Show(this, I18n.T("Delete the playlist “{0}”? The audio files will be kept.", selected.Name),
                I18n.T("Delete playlist"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                return;
            UpdatePlaylistFromUi(delegate
            {
                playlists.Delete(selected.Id);
                RefreshPlaylistPicker();
                ClearPlaylistSongSelection();
                RefreshOpenPlaylist();
            });
        }

        private void RemoveTracksFromPlaylist()
        {
            string id = openPlaylistId;
            if (id == null) return;
            MusicItem[] selected = libraryItems.Where(item => item.Selected).ToArray();
            MusicItem focused = SelectedPlaybackItem();
            if (selected.Length == 0 && focused != null) selected = new[] { focused };
            if (selected.Length == 0) return;
            UpdatePlaylistFromUi(delegate
            {
                playlists.RemoveTracks(id, selected.Select(LibraryStore.KeyFor));
                RefreshOpenPlaylist();
            });
        }

        private void MovePlaylistTrack(int direction)
        {
            string id = openPlaylistId;
            MusicItem item = SelectedPlaybackItem();
            if (id == null || item == null) return;
            UpdatePlaylistFromUi(delegate
            {
                string key = LibraryStore.KeyFor(item);
                if (!playlists.MoveTrack(id, key, direction)) return;
                RefreshOpenPlaylist();
                for (int index = 0; index < libraryItems.Count; index++)
                {
                    if (LibraryStore.KeyFor(libraryItems[index]) != key) continue;
                    results.CurrentCell = results.Rows[index].Cells["Title"];
                    break;
                }
            });
        }

        private void AddToPlaylist(IEnumerable<MusicItem> itemsToAdd)
        {
            if (closing || busy || playlists == null || libraryPage == "Recycle") return;
            MusicItem[] tracks = itemsToAdd.Where(item => item != null).ToArray();
            if (tracks.Length == 0) return;
            if (!playlists.CanEdit)
            {
                SetStatus("Operation failed: {0}", true, I18n.T(playlists.LoadWarning));
                return;
            }
            List<MusicPlaylist> options = playlists.GetPlaylists();
            if (options.Count == 0)
            {
                CreatePlaylistWithTracks(tracks);
                return;
            }
            using (Form dialog = CreateProductDialog("Add to playlist", "ChoosePlaylistWindow"))
            {
                var picker = new RoundedComboBox { Name = "PlaylistDestination", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
                picker.Items.AddRange(options.Cast<object>().ToArray());
                SizePlaylistPickerDropdown(picker);
                int current = options.FindIndex(playlist => playlist.Id == openPlaylistId);
                picker.SelectedIndex = Math.Max(0, current);
                Button add = ProductButton("Add", "ConfirmPlaylistDestination");
                add.Tag = "primary";
                add.DialogResult = DialogResult.OK;
                Button create = ProductButton("New playlist", "CreatePlaylistDestination");
                create.DialogResult = DialogResult.Retry;
                var cancel = ProductButton("Cancel", "CancelPlaylistDestination");
                cancel.DialogResult = DialogResult.Cancel;
                LayoutPlaylistDialog(dialog, "Choose a playlist", picker, add, cancel, create);
                DialogResult result = dialog.ShowDialog(this);
                if (result == DialogResult.Retry) CreatePlaylistWithTracks(tracks);
                if (result == DialogResult.OK)
                {
                    var choice = (MusicPlaylist)picker.SelectedItem;
                    UpdatePlaylistFromUi(delegate
                    {
                        int count = playlists.AddTracks(choice.Id, tracks);
                        RefreshOpenPlaylist();
                        SetStatus(count == 0 ? "These songs are already in the playlist." : "Added {0} song(s) to the playlist.", false, count);
                    });
                }
            }
        }

        private void CreatePlaylistWithTracks(MusicItem[] tracks)
        {
            string name = AskPlaylistName("New playlist", "");
            if (name == null) return;
            UpdatePlaylistFromUi(delegate
            {
                string id = playlists.Create(name, tracks);
                RefreshPlaylistPicker();
                RefreshOpenPlaylist();
                SetStatus("Added {0} song(s) to the playlist.", false, playlists.GetPlaylist(id).Tracks.Count);
            });
        }

        private string AskPlaylistName(string title, string initial)
        {
            using (Form dialog = CreateProductDialog(title, "PlaylistNameWindow"))
            {
                var input = new TextBox { Name = "PlaylistName", Text = initial, Dock = DockStyle.Top, MaxLength = PlaylistStore.MaximumNameLength };
                Button apply = ProductButton("Save", "SavePlaylistName");
                apply.Tag = "primary";
                apply.DialogResult = DialogResult.OK;
                apply.Enabled = !String.IsNullOrWhiteSpace(initial);
                input.TextChanged += delegate { apply.Enabled = !String.IsNullOrWhiteSpace(input.Text); };
                Button cancel = ProductButton("Cancel", "CancelPlaylistName");
                cancel.DialogResult = DialogResult.Cancel;
                LayoutPlaylistDialog(dialog, "Playlist name", input, apply, cancel);
                dialog.Shown += delegate { input.Focus(); input.SelectAll(); };
                return dialog.ShowDialog(this) == DialogResult.OK ? input.Text.Trim() : null;
            }
        }

        private void LayoutPlaylistDialog(Form dialog, string label, Control input, Button accept, Button cancel, Button extra = null)
        {
            Rectangle area = Screen.FromControl(this).WorkingArea;
            dialog.FormBorderStyle = FormBorderStyle.FixedDialog;
            dialog.ClientSize = new Size(Math.Min(area.Width - 48, Math.Max(DesignPixels(360), Font.Height * 19)),
                Math.Min(area.Height - 48, Math.Max(DesignPixels(155), Font.Height * 6)));
            var content = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            content.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            content.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var caption = new Label { Text = I18n.T(label), AutoSize = true };
            input.AccessibleName = caption.Text;
            input.Margin = new Padding(0, DesignPixels(5), 0, 0);
            content.Controls.Add(caption, 0, 0);
            content.Controls.Add(input, 0, 1);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
            actions.Controls.Add(cancel);
            actions.Controls.Add(accept);
            if (extra != null) actions.Controls.Add(extra);
            content.Controls.Add(actions, 0, 3);
            dialog.Controls.Add(content);
            dialog.AcceptButton = accept;
            dialog.CancelButton = cancel;
            palette.Apply(dialog);
        }

        private void SizePlaylistPickerDropdown(ComboBox picker)
        {
            if (picker.Items.Count == 0) return;
            int widest = picker.Items.Cast<MusicPlaylist>().Max(choice => TextRenderer.MeasureText(choice.Name, Font).Width);
            picker.DropDownWidth = Math.Max(picker.Width, Math.Min(Screen.FromControl(this).WorkingArea.Width - DesignPixels(32),
                widest + DesignPixels(33)));
        }

        private void UpdatePlaylistFromUi(Action action)
        {
            if (closing || busy) return;
            try { action(); }
            catch (Exception error)
            {
                if (!(error is IOException) && !(error is UnauthorizedAccessException) && !(error is InvalidDataException) &&
                    !(error is ArgumentException) && !(error is InvalidOperationException)) throw;
                SetStatus("Operation failed: {0}", true, I18n.T(error.Message));
            }
        }

        private void DisposePlaylists()
        {
            playlistActions.Dispose();
            if (playlists != null) playlists.Dispose();
        }

    }

    internal static class PlaylistTexts
    {
        internal static void Register()
        {
            I18n.Add("Playlists", "歌单", "歌單");
            I18n.Add("My playlists", "自建歌单", "自建歌單");
            I18n.Add("Favorite playlists", "收藏歌单", "收藏歌單");
            I18n.Add("Choose a playlist", "选择歌单", "選擇歌單");
            I18n.Add("New playlist", "新建歌单", "新增歌單");
            I18n.Add("Rename", "重命名", "重新命名");
            I18n.Add("Rename playlist", "重命名歌单", "重新命名歌單");
            I18n.Add("Playlist name", "歌单名称", "歌單名稱");
            I18n.Add("Favorite playlist", "收藏歌单", "收藏歌單");
            I18n.Add("Unfavorite playlist", "取消收藏歌单", "取消收藏歌單");
            I18n.Add("Delete playlist", "删除歌单", "刪除歌單");
            I18n.Add("Move up", "上移", "上移");
            I18n.Add("Move down", "下移", "下移");
            I18n.Add("Remove songs", "移除歌曲", "移除歌曲");
            I18n.Add("Save", "保存", "儲存");
            I18n.Add("Add", "添加", "新增");
            I18n.Add("Add to playlist", "添加到歌单", "加入歌單");
            I18n.Add("Add selected to playlist", "将所选歌曲添加到歌单", "將所選歌曲加入歌單");
            I18n.Add("Added {0} song(s) to the playlist.", "已向歌单添加 {0} 首歌曲。", "已向歌單新增 {0} 首歌曲。");
            I18n.Add("These songs are already in the playlist.", "这些歌曲已在歌单中。", "這些歌曲已在歌單中。");
            I18n.Add("Delete the playlist “{0}”? The audio files will be kept.", "删除歌单「{0}」？音乐文件会保留。", "刪除歌單「{0}」？音樂檔案會保留。");
            I18n.Add("No playlists yet.", "还没有歌单。", "還沒有歌單。");
            I18n.Add("No favorite playlists yet.", "还没有收藏的歌单。", "還沒有收藏的歌單。");
            I18n.Add("No songs in this playlist yet.", "歌单里还没有歌曲。", "歌單裡還沒有歌曲。");
            I18n.Add("Enter a playlist name.", "请输入歌单名称。", "請輸入歌單名稱。");
            I18n.Add("A playlist with this name already exists.", "已有同名歌单。", "已有同名歌單。");
            I18n.Add("The playlists could not be locked. Changes are paused.", "无法锁定歌单文件，暂时不能修改。", "無法鎖定歌單檔案，暫時無法修改。");
            I18n.Add("The playlists could not be read. The original file is preserved.", "无法读取歌单，原文件已保留。", "無法讀取歌單，原始檔案已保留。");
            I18n.Add("Select a track from the local library.", "请选择本地曲库中的歌曲。", "請選擇本機曲庫中的歌曲。");
            I18n.Add("This playlist is no longer available.", "这个歌单已不存在。", "這個歌單已不存在。");
        }
    }
}
