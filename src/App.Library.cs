// YRT-GPT. In-window personal library, source-specific favorites and recoverable file deletion.
using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private LibraryStore library;
        private string libraryPage = "Search";
        private readonly BindingList<MusicItem> libraryItems = new BindingList<MusicItem>();
        private readonly Dictionary<MusicItem, string> libraryFileIds = new Dictionary<MusicItem, string>();
        private readonly Dictionary<MusicItem, string> libraryDates = new Dictionary<MusicItem, string>();
        private readonly FlowLayoutPanel libraryNavigation = new FlowLayoutPanel { Name = "LibraryNavigation", Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Visible = false, Margin = Padding.Empty };
        private readonly Button backToSearch = new RoundedWorkspaceButton();
        private readonly LibraryTabButton localTab = new LibraryTabButton(), downloadedTab = new LibraryTabButton(), activeTab = new LibraryTabButton();
        private readonly RoundedWorkspaceButton recycleButton = new RoundedWorkspaceButton();
        private readonly Button removeLibrary = new RoundedWorkspaceButton();
        private readonly Button restoreLibrary = new RoundedWorkspaceButton();
        private readonly Label libraryHeading = new Label { Name = "LibraryHeading", AutoSize = true, Margin = new Padding(6, 10, 16, 0) };
        private readonly ComboBox recycleRetention = new RoundedComboBox { Name = "RecycleRetention", DropDownStyle = ComboBoxStyle.DropDownList, Width = 170 };
        private readonly System.Windows.Forms.Timer libraryTimer = new System.Windows.Forms.Timer { Interval = 60000 };
        private TableLayoutPanel resultArea;
        private TableLayoutPanel libraryBar;
        private long recordedPlayGeneration = -1;
        private bool libraryOperation, layingOutLibraryNavigation;
        private static readonly IList<MusicItem> NoDisplayedItems = new MusicItem[0];
        private IList<MusicItem> DisplayedItems
        {
            get
            {
                if (libraryPage == "Home" || IsVideoLibraryPage) return NoDisplayedItems;
                return libraryPage == "Search" ? (IList<MusicItem>)items : libraryItems;
            }
        }

        private void InitializeLibrary()
        {
            library = new LibraryStore(dataDir);
            if (String.IsNullOrEmpty(library.LoadWarning)) library.ImportHistory(service.GetDownloadHistory());
        }

        private void BuildLibraryUi()
        {
            layout.Controls.Remove(results);
            resultArea = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = Padding.Empty };
            resultArea.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            resultArea.RowStyles.Add(new RowStyle(SizeType.Absolute, 0));
            resultArea.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            libraryBar = new TableLayoutPanel { Name = "LibraryToolbar", Dock = DockStyle.Fill, AutoSize = false, ColumnCount = 2, Visible = false, Margin = Padding.Empty };
            libraryBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            libraryBar.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 0));
            libraryBar.Controls.Add(libraryNavigation, 0, 0);
            libraryBar.Controls.Add(recycleButton, 1, 0);
            resultArea.Controls.Add(libraryBar, 0, 0);
            var listHost = new Panel { Dock = DockStyle.Fill, Margin = Padding.Empty };
            listHost.Controls.Add(results);
            BuildDownloadedVideoLibrary(listHost);
            resultArea.Controls.Add(listHost, 0, 1);
            layout.Controls.Add(resultArea, 0, 3);
            ConfigureButton(backToSearch, "Back to search", false, delegate { ShowLibraryPage("Search"); });
            ConfigureButton(localTab, "Local songs", false, delegate { ShowLibraryPage("Local"); });
            ConfigureButton(downloadedTab, "Downloaded", false, delegate { ShowLibraryPage("Downloaded"); });
            ConfigureButton(activeTab, "Downloading", false, delegate { ShowLibraryPage("Active"); });
            ConfigureButton(recycleButton, "Recycle bin", false, delegate { ShowLibraryPage("Recycle"); });
            ConfigureButton(removeLibrary, "Remove selected", false, async delegate { await RemoveLibraryItemsAsync(); });
            ConfigureButton(restoreLibrary, "Restore selected", false, async delegate { await RestoreLibraryItemsAsync(libraryItems.Where(x => x.Selected).ToArray()); });
            backToSearch.Name = "BackToSearch"; localTab.Name = "LocalSongsTab"; downloadedTab.Name = "DownloadedTab"; activeTab.Name = "DownloadingTab";
            recycleButton.Name = "OpenRecycleBin";
            removeLibrary.Name = "RemoveLibrarySelected"; restoreLibrary.Name = "RestoreLibrarySelected";
            recycleButton.Image = LibraryArtwork.Recycle(DesignPixels(14), palette.Text);
            recycleButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
            recycleButton.Margin = new Padding(DesignPixels(6), 0, 0, 0);
            BuildLocalLibraryLayout();
            libraryNavigation.Controls.AddRange(new Control[] { backToSearch, libraryHeading, restoreLibrary, removeLibrary, recycleRetention });
            recycleRetention.SelectedIndexChanged += delegate
            {
                if (loading || recycleRetention.SelectedIndex < 0) return;
                try { library.RetentionDays = new[] { 30, 60, 90, 0 }[recycleRetention.SelectedIndex]; }
                catch (Exception error) { SetStatus("Operation failed: {0}", true, error.Message); }
            };
            libraryTimer.Tick += async delegate { await CleanLibraryAsync(); };
            Shown += async delegate { libraryTimer.Start(); if (!String.IsNullOrWhiteSpace(library.LoadWarning)) SetStatus("Library update failed: {0}", true, library.LoadWarning); await CleanLibraryAsync(); };
            resultArea.SizeChanged += delegate { LayoutLibraryNavigation(); };
            RefreshLibraryLanguage();
        }

        private async Task CleanLibraryAsync()
        {
            if (closing || libraryOperation || busy) return;
            libraryOperation = true;
            try { await Task.Run(() => library.CleanupExpired(DateTime.UtcNow)); if (libraryPage == "Recycle") ReloadLibraryRows(); }
            catch (Exception error) { AppendHistory(I18n.T("Recycle bin cleanup failed: {0}", error.Message)); }
            finally { libraryOperation = false; }
        }

        private void ShowLibraryPage(string page)
        {
            if (page == "Home") { ShowWorkspaceHome(); return; }
            if (closing || libraryOperation || busy && collecting) return;
            if (handoffLibrarySelection && page == libraryPage && SettingsPageVisible)
            {
                HideSettingsPage();
                UpdateWorkspaceSearchVisibility();
                RefreshWorkspaceNavigation();
                RecordWorkspaceRoute();
                return;
            }
            layout.SuspendLayout();
            resultArea.SuspendLayout();
            libraryBar.SuspendLayout();
            libraryNavigation.SuspendLayout();
            try
            {
                HideLyricsDisplay();
                HideSettingsPage();
                HideWorkspaceHome();
                layout.Visible = true;
                results.BeginRowsUpdate();
                try
                {
                    results.EndEdit();
                    if (page != "Local" && page != "Downloaded") localBatchSelection = false;
                    bool wasRecycle = libraryPage == "Recycle";
                    libraryPage = page;
                    bool searchPage = page == "Search";
                    bool recyclePage = page == "Recycle";
                    bool localPage = IsLocalLibraryPage || recyclePage;
                    UpdateWorkspaceSearchVisibility();
                    libraryNavigation.Visible = libraryBar.Visible = !searchPage && !IsVideoLibraryPage;
                    results.DataSource = null;
                    if (IsVideoLibraryPage)
                    {
                        downloadedVideoLibrary.Visible = true;
                        downloadedVideoLibrary.BringToFront();
                        RefreshDownloadedVideoLibrary();
                    }
                    else
                    {
                        if (!searchPage) ReloadLibraryRows();
                        results.DataSource = searchPage ? (object)items : libraryItems;
                    }
                    results.Columns["ProgressText"].Visible = page == "Active" || searchPage && downloading;
                    results.Columns["PlayedDate"].Visible = page == "Recent" || recyclePage;
                    results.Columns["Favorite"].Visible = !recyclePage;
                    results.Columns["SongActions"].Visible = results.Columns["SongAdd"].Visible = !recyclePage;
                    if (wasRecycle != recyclePage) RefreshSongDownloadWidth();
                    RefreshLocalMediaColumns();
                    localLibraryTabs.Visible = recycleButton.Visible = localPage;
                    restoreLibrary.Visible = recycleRetention.Visible = recyclePage;
                    if (searchPage) UpdateSearchNotice(); else notice.Text = "";
                    ConfigurePlaylistPage(page == "Playlist");
                    RefreshLibraryPageLabels();
                    RefreshWorkspaceNavigation();
                    RefreshLocalLibraryLayout();
                    RefreshLibraryTabStyles();
                    UpdateSelection();
                }
                finally
                {
                    results.EndRowsUpdate();
                    results.Visible = !IsVideoLibraryPage;
                    downloadedVideoLibrary.Visible = IsVideoLibraryPage;
                }
            }
            finally
            {
                libraryNavigation.ResumeLayout(true);
                libraryBar.ResumeLayout(true);
                resultArea.ResumeLayout(true);
                layout.ResumeLayout(true);
            }
            LayoutLibraryNavigation();
            results.Invalidate();
            RecordWorkspaceRoute();
        }

        private void ReloadLibraryRows()
        {
            if (libraryPage == "Search" || IsVideoLibraryPage) return;
            var selected = new HashSet<string>(libraryItems.Where(x => x.Selected).Select(LibraryViewKey));
            libraryItems.RaiseListChangedEvents = false;
            try
            {
                libraryItems.Clear(); libraryFileIds.Clear(); libraryDates.Clear();
                if (libraryPage == "Playlist") LoadPlaylistTracks();
                else if (libraryPage == "Favorites" || libraryPage == "Recent")
                {
                    foreach (LibrarySong song in libraryPage == "Favorites" ? library.GetFavorites() : library.GetRecent())
                    {
                        MusicItem item = song.ToMusicItem();
                        libraryItems.Add(item);
                        if (song.LastPlayedUtc.HasValue) libraryDates[item] = song.LastPlayedUtc.Value.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    }
                }
                else if (libraryPage == "Recycle")
                {
                    foreach (RecycledFile file in library.GetRecycleBin())
                    {
                        MusicItem item = file.ToMusicItem(); libraryItems.Add(item); libraryFileIds[item] = file.Id;
                        libraryDates[item] = file.DeletedUtc.ToLocalTime().ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    }
                }
                else if (libraryPage == "Active")
                {
                    foreach (MusicItem item in pendingDownloads) libraryItems.Add(item);
                }
                else
                {
                    foreach (LibraryFile file in library.GetFiles().Where(x => libraryPage == "Local" || x.IsDownloaded))
                    { MusicItem item = file.ToMusicItem(); libraryItems.Add(item); libraryFileIds[item] = file.Id; }
                }
                foreach (MusicItem item in libraryItems) item.Selected = selected.Contains(LibraryViewKey(item));
            }
            finally { libraryItems.RaiseListChangedEvents = true; libraryItems.ResetBindings(); }
            if (localLibraryTabs.Visible) RefreshLocalLibraryTabCaptions();
            ScheduleLocalMediaDetails();
        }

        private readonly List<MusicItem> pendingDownloads = new List<MusicItem>();
        private void OnLibraryItemChanged(MusicItem item)
        {
            if (library == null) return;
            if (item.State == "Completed" && !String.IsNullOrEmpty(item.FilePath))
            { try { library.RecordDownloaded(item); } catch (Exception error) { AppendHistory(I18n.T("Library update failed: {0}", error.Message)); } }
            if (libraryPage == "Playlist")
            {
                if (item.State == "Completed") ReloadLibraryRows();
                return;
            }
            if (libraryPage == "Active" || libraryPage == "Downloaded" || libraryPage == "Local") ReloadLibraryRows();
            else for (int i = 0; i < libraryItems.Count; i++)
                if (LibraryStore.KeyFor(libraryItems[i]) == LibraryStore.KeyFor(item)) { bool selected = libraryItems[i].Selected; libraryItems[i] = item; item.Selected = selected; }
        }

        private void ToggleLiked(MusicItem item)
        {
            if (library == null || libraryOperation) return;
            try
            {
                library.ToggleFavorite(item);
                RefreshPlayerFavorite();
                RefreshTrayPlayback();
                if (libraryPage == "Favorites") ReloadLibraryRows();
                results.Invalidate();
                UpdateSelection();
            }
            catch (Exception error) { SetStatus("Operation failed: {0}", true, error.Message); }
        }

        private async void RecordLibraryPlayback(PlaybackSnapshot snapshot)
        {
            if (library == null || currentTrack == null || snapshot.State != "Playing" || snapshot.Generation == recordedPlayGeneration || String.IsNullOrEmpty(snapshot.Url)) return;
            recordedPlayGeneration = snapshot.Generation;
            DateTime observed = DateTime.UtcNow;
            MusicItem played = new MusicItem { ProviderId = currentTrack.ProviderId, SourceId = currentTrack.SourceId,
                SourcePage = currentTrack.SourcePage, Title = currentTrack.Title, Artist = currentTrack.Artist, ArtworkUrl = currentTrack.ArtworkUrl,
                DurationSeconds = currentTrack.DurationSeconds, FilePath = currentTrack.FilePath };
            try { await Task.Run(() => library.RecordPlayed(played, observed)); if (!closing && libraryPage == "Recent") ReloadLibraryRows(); }
            catch (Exception error) { if (!closing) AppendHistory(I18n.T("Library update failed: {0}", error.Message)); }
        }

        private string FindLibraryAudio(MusicItem item)
        {
            if (item == null) return null;
            if (library == null) return null;
            string key = LibraryStore.KeyFor(item);
            var files = library.GetFiles().Where(x => x.SongKey == key && File.Exists(x.FilePath)).ToList();
            LibraryFile file = files.FirstOrDefault(x => String.Equals(x.FilePath, item.FilePath, StringComparison.OrdinalIgnoreCase)) ?? files.FirstOrDefault();
            return file == null ? null : file.FilePath;
        }

        private static string LocalAudioMime(string path)
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".flac": return "audio/flac";
                case ".wav": return "audio/wav";
                case ".m4a": case ".mp4": return "audio/mp4";
                case ".aac": return "audio/aac";
                case ".ogg": case ".opus": return "audio/ogg";
                default: return "audio/mpeg";
            }
        }

        private async Task<string> PlayLibraryFileAsync(MusicItem item, string path)
        {
            return await RunPlaybackOpeningAsync(item, async delegate(long request, CancellationToken token)
            {
                FileStream pin = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
                CachePlaybackTicket ticket;
                try
                {
                    if (youtubeStreamingServer == null) youtubeStreamingServer = new CachePlaybackServer();
                    ticket = youtubeStreamingServer.RegisterForBrowser(
                        () => new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read),
                        pin.Length, LocalAudioMime(path), pin.Dispose);
                }
                catch { pin.Dispose(); throw; }
                try { await PlayRegisteredSourceAsync(item, ticket, request, true, token); }
                catch { ReleaseSelectedCacheTicket(ticket); throw; }
            });
        }

        private async Task ImportLibraryFilesAsync(bool folder)
        {
            if (busy || closing || libraryOperation) return;
            var files = new List<string>();
            string chosenFolder = null;
            if (folder)
            {
                using (var picker = new FolderBrowserDialog { Description = I18n.T("Choose a music folder"), ShowNewFolderButton = false })
                { if (picker.ShowDialog(this) != DialogResult.OK) return; chosenFolder = picker.SelectedPath; }
            }
            else using (var picker = new OpenFileDialog { Multiselect = true, Filter = "Audio|*.mp3;*.flac;*.wav;*.m4a;*.aac;*.ogg;*.opus|All files|*.*", Title = I18n.T("Add local songs") })
            { if (picker.ShowDialog(this) != DialogResult.OK) return; files.AddRange(picker.FileNames); }
            string page = libraryPage;
            await RunOperationAsync("Adding local songs...", async delegate(CancellationToken token)
            {
                if (chosenFolder != null) await Task.Run(() => CollectAudioFiles(chosenFolder, files, token), token);
                int count = 0;
                string probe;
                using (var components = new YouTubeClient(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Components", "YouTube"))) probe = components.ValidateExecutable("ffprobe.exe");
                foreach (string path in files.Distinct(StringComparer.OrdinalIgnoreCase))
                {
                    token.ThrowIfCancellationRequested();
                    string title = Path.GetFileNameWithoutExtension(path), artist = "";
                    try { AudioMetadata metadata = await AudioMetadata.ReadFileAsync(path, probe, token); string tag; if (metadata.Tags.TryGetValue("title", out tag)) title = tag; if (metadata.Tags.TryGetValue("artist", out tag)) artist = tag; }
                    catch (OperationCanceledException) { throw; }
                    catch { /* A readable untagged audio file can still be added by filename. */ }
                    library.ImportFile(path, title, artist); count++;
                }
                SetWorkspaceStatus(page, "Added {0} local song(s).", false, count);
            }, false);
            ReloadLibraryRows(); UpdateSelection();
        }

        private static void CollectAudioFiles(string folder, List<string> files, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if ((File.GetAttributes(folder) & FileAttributes.ReparsePoint) != 0) return;
            try
            {
                foreach (string file in Directory.GetFiles(folder)) if (new[] { ".mp3", ".flac", ".wav", ".m4a", ".aac", ".ogg", ".opus" }.Contains(Path.GetExtension(file).ToLowerInvariant())) files.Add(file);
                foreach (string child in Directory.GetDirectories(folder)) CollectAudioFiles(child, files, token);
            }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
        }

        private async Task RemoveLibraryItemsAsync()
        {
            if (busy || closing || libraryOperation) return;
            MusicItem[] chosen = libraryItems.Where(x => x.Selected).ToArray();
            if (chosen.Length == 0) return;
            if (libraryPage == "Favorites")
            {
                foreach (MusicItem item in chosen) if (library.IsFavorite(item)) library.ToggleFavorite(item);
                RefreshPlayerFavorite();
                RefreshTrayPlayback();
                ReloadLibraryRows();
                UpdateSelection();
                return;
            }
            if (libraryPage == "Recent") { foreach (MusicItem item in chosen) library.RemoveRecent(item); ReloadLibraryRows(); UpdateSelection(); return; }
            bool permanent = libraryPage == "Recycle";
            string message = I18n.T(permanent ? "Permanently delete {0} item(s)? This cannot be undone." : "Move {0} audio file(s) to the YRT Music recycle bin? The original files will leave their current folders.", chosen.Length);
            if (MessageBox.Show(this, message, I18n.T("YRT Music"), MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            if (!permanent && chosen.Any(IsCurrentTrack)) StopPreview();
            var missing = !permanent ? chosen.Where(x => !File.Exists(x.FilePath)).ToArray() : new MusicItem[0];
            if (missing.Length > 0 && MessageBox.Show(this, I18n.T("{0} file(s) are already missing. Remove only their library records?", missing.Length), I18n.T("YRT Music"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            libraryOperation = true;
            try
            {
                await RunOperationAsync(permanent ? "Deleting selected files..." : "Moving files to recycle bin...", async delegate(CancellationToken token)
                {
                    foreach (MusicItem item in chosen)
                    {
                        token.ThrowIfCancellationRequested(); string id; if (!libraryFileIds.TryGetValue(item, out id)) continue;
                        await Task.Run(delegate { if (permanent) library.PermanentlyDelete(id); else if (missing.Contains(item)) library.RemoveMissingFileRecord(id); else library.Recycle(id); }, token);
                    }
                }, false);
            }
            finally { libraryOperation = false; ReloadLibraryRows(); UpdateSelection(); }
        }

        private async Task RestoreLibraryItemsAsync(IEnumerable<MusicItem> selected)
        {
            if (busy || closing || libraryOperation) return;
            MusicItem[] chosen = selected.ToArray(); if (chosen.Length == 0) return;
            libraryOperation = true;
            try
            {
                await RunOperationAsync("Restoring selected files...", async delegate(CancellationToken token)
                {
                    foreach (MusicItem item in chosen) { token.ThrowIfCancellationRequested(); string id; if (libraryFileIds.TryGetValue(item, out id)) await Task.Run(() => library.Restore(id), token); }
                }, false);
            }
            finally { libraryOperation = false; ReloadLibraryRows(); UpdateSelection(); }
        }

        private void RefreshLibraryLanguage()
        {
            if (library == null) return;
            RefreshLibraryPageLabels();
            bool wasLoading = loading; loading = true;
            try { recycleRetention.Items.Clear(); foreach (int days in new[] { 30, 60, 90, 0 }) recycleRetention.Items.Add(days == 0 ? I18n.T("Never clean automatically") : I18n.T("Keep {0} days", days)); recycleRetention.SelectedIndex = Array.IndexOf(new[] { 30, 60, 90, 0 }, library.RetentionDays); }
            finally { loading = wasLoading; }
            recycleRetention.AccessibleName = I18n.T("Recycle bin retention");
            recycleButton.AccessibleName = I18n.T("Recycle bin");
            tips.SetToolTip(recycleButton, recycleButton.AccessibleName);
            RefreshLocalLibraryTabCaptions();
        }

        private void RefreshLibraryPageLabels()
        {
            string key = libraryPage == "Recycle" ? "Permanently delete" : "Remove selected";
            controlTexts[removeLibrary] = key;
            string text = I18n.T(key);
            if (removeLibrary.Text != text)
            {
                removeLibrary.Text = text;
                removeLibrary.MinimumSize = removeLibrary.MaximumSize = Size.Empty;
                Size size = TextRenderer.MeasureText(text, removeLibrary.Font);
                removeLibrary.Size = new Size(size.Width + Math.Max(36, DesignPixels(20)), size.Height + 20);
                removeLibrary.MinimumSize = removeLibrary.MaximumSize = removeLibrary.Size;
            }

            DataGridViewColumn date = results.Columns["PlayedDate"];
            string heading = I18n.T(libraryPage == "Recycle" ? "Deleted on" : "Played on");
            date.HeaderText = heading;
        }

        private void UpdateLibraryActions(bool idle)
        {
            foreach (Control c in new Control[] { localAdd, localMore, recycleRetention }) c.Enabled = idle && !libraryOperation;
            localPlayAll.Enabled = !closing && libraryItems.Count != 0;
            bool selected = libraryItems.Any(x => x.Selected);
            removeLibrary.Enabled = restoreLibrary.Enabled = idle && !libraryOperation && selected;
            selection.Visible = IsSavedMediaPage && localBatchSelection;
            RefreshPlaylistActionState(idle);
        }
        private void ApplyLibraryTheme()
        {
            libraryNavigation.ForeColor = palette.Text;
            Image previousIcon = recycleButton.Image;
            recycleButton.Image = LibraryArtwork.Recycle(DesignPixels(14), palette.Text);
            if (previousIcon != null) previousIcon.Dispose();
            RefreshLibraryTabStyles();
            ApplyLocalLibrarySurface();
        }

        private void RefreshLibraryTabStyles()
        {
            LibraryTabButton[] tabs = { localTab, downloadedTab, downloadedVideoTab, activeTab };
            string[] pages = { "Local", "Downloaded", DownloadedVideosPage, "Active" };
            for (int i = 0; i < tabs.Length; i++)
                tabs[i].SetAppearance(libraryPage == pages[i], LibraryCanvas, LibraryInk,
                    LibraryHover, palette.Success, LibraryMarker);
        }
        private string LibraryViewKey(MusicItem item) { string id; return libraryFileIds.TryGetValue(item, out id) ? "file:" + id : LibraryStore.KeyFor(item); }
        private void LayoutLibraryNavigation()
        {
            if (resultArea == null || libraryBar == null || layingOutLibraryNavigation) return;
            layingOutLibraryNavigation = true;
            try
            {
                int recycleSpace = 0;
                if (recycleButton.Visible)
                {
                    Size label = TextRenderer.MeasureText(recycleButton.Text, recycleButton.Font, Size.Empty,
                        TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                    int imageWidth = recycleButton.Image == null ? 0 : recycleButton.Image.Width;
                    int buttonHeight = label.Height + 20;
                    int fullWidth = label.Width + imageWidth + DesignPixels(30);
                    int compactWidth = Math.Max(buttonHeight, imageWidth + DesignPixels(20));
                    int actionsWidth = libraryNavigation.Controls.Cast<Control>().Where(control => control.Visible)
                        .Sum(control => control.Width + control.Margin.Horizontal);
                    recycleButton.ShowCaption = resultArea.ClientSize.Width >=
                        actionsWidth + fullWidth + recycleButton.Margin.Horizontal + DesignPixels(3);
                    Size size = new Size(recycleButton.ShowCaption ? fullWidth : compactWidth, buttonHeight);
                    if (recycleButton.Size != size)
                    {
                        recycleButton.MinimumSize = recycleButton.MaximumSize = Size.Empty;
                        recycleButton.Size = size;
                        recycleButton.MinimumSize = recycleButton.MaximumSize = size;
                    }
                    recycleSpace = size.Width + recycleButton.Margin.Horizontal;
                }
                if ((int)libraryBar.ColumnStyles[1].Width != recycleSpace) libraryBar.ColumnStyles[1].Width = recycleSpace;
                int width = Math.Max(200, resultArea.ClientSize.Width - recycleSpace);
                int height = libraryPage == "Search" || IsVideoLibraryPage ? 0
                    : Math.Max(Font.Height + 22, libraryNavigation.GetPreferredSize(new Size(width, 0)).Height + 6);
                if (Math.Abs(resultArea.RowStyles[0].Height - height) > 1) resultArea.RowStyles[0].Height = height;
            }
            finally { layingOutLibraryNavigation = false; }
        }
        private string LibraryRowDate(MusicItem item) { string date; return libraryDates.TryGetValue(item, out date) ? date : "—"; }
        private string ProviderText(MusicItem item) { return item.ProviderId == "local" ? I18n.T("Local") : I18n.T(AudioSources.GetProviderLabel(item)); }
        private float CreateGraphicsDpi() { using (Graphics graphics = CreateGraphics()) return graphics.DpiX; }
        private void DisposeLibraryUi()
        {
            DisposeLocalMediaDetails();
            libraryTimer.Stop();
            libraryTimer.Dispose();
            localAddMenu.Dispose();
            localMoreMenu.Dispose();
            Image recycleIcon = recycleButton.Image;
            recycleButton.Image = null;
            if (recycleIcon != null) recycleIcon.Dispose();
            if (library != null) library.Dispose();
        }
    }
}
