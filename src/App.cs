using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using Microsoft.Win32;

[assembly: AssemblyTitle("YRT Music")]
[assembly: AssemblyDescription("Search, preview, and download music from supported sources.")]
[assembly: AssemblyCompany("YRT Music")]
[assembly: AssemblyProduct("YRT Music")]
[assembly: AssemblyVersion("1.4.1.0")]
[assembly: AssemblyFileVersion("1.4.1.0")]
#if YRT_ARM64
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8.1", FrameworkDisplayName = ".NET Framework 4.8.1")]
#else
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8", FrameworkDisplayName = ".NET Framework 4.8")]
#endif

namespace YrtMusic
{
    internal static class Program
    {
        [STAThread]
        public static void Main(string[] args)
        {
            if (args.Length == 1 && args[0] == ArtworkLoaderProcess.Argument) { ArtworkLoaderProcess.Run(); return; }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            try
            {
                string data = Argument(args, "--data-dir=", Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "data"));
                string output = Argument(args, "--output-dir=", null);
                Directory.CreateDirectory(data);
                FileStream profileOwner;
                try
                {
                    profileOwner = new FileStream(Path.Combine(data, ".yrt-music-profile.lock"),
                        FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
                }
                catch (IOException error)
                {
                    int reason = error.HResult & 0xffff;
                    if (reason != 32 && reason != 33) throw;
                    MessageBox.Show(I18n.T("YRT Music is already using this data folder. Open the running window from the taskbar or system tray."),
                        I18n.T("YRT Music"), MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                using (profileOwner)
                using (MainForm form = new MainForm(data, output))
                {
                    form.SetDiagnosticsEdition(String.Equals(Argument(args, "--diagnostics-beta=", "off"), "on", StringComparison.OrdinalIgnoreCase));
                    form.SetExperimentalLyricsMode(String.Equals(Argument(args, "--lyrics-test=", "off"), "on", StringComparison.OrdinalIgnoreCase));
                    ThreadExceptionEventHandler onError = delegate(object sender, ThreadExceptionEventArgs e)
                    {
                        form.RecordApplicationError(e.Exception);
                        MessageBox.Show(e.Exception.Message, I18n.T("{0} · Notice", I18n.T("YRT Music")), MessageBoxButtons.OK, MessageBoxIcon.Error);
                    };
                    form.EnableDesktopSessionFeatures(args.Contains("--windows-startup", StringComparer.OrdinalIgnoreCase));
                    Application.ThreadException += onError;
                    try { Application.Run(form); }
                    catch (Exception error) { form.RecordApplicationError(error); throw; }
                    finally
                    {
                        Application.ThreadException -= onError;
                        form.FlushDiagnostics();
                    }
                }
            }
            catch (Exception ex)
            { MessageBox.Show(I18n.T("Startup failed: {0}\r\nExtract the complete application folder to a writable location and try again.", ex.Message), I18n.T("YRT Music"), MessageBoxButtons.OK, MessageBoxIcon.Error); }
        }
        private static string Argument(string[] args, string prefix, string fallback)
        {
            string value = args.FirstOrDefault(x => x.StartsWith(prefix, StringComparison.OrdinalIgnoreCase));
            return value == null ? fallback : value.Substring(prefix.Length).Trim('"');
        }
    }

    internal sealed partial class SavedSettings
    {
        public int ReadingPoints = 14;
        public string OutputDirectory;
        public string Keyword;
        public bool Background = true;
        public string ThemeMode = "System";
        public string CustomBackground = "#F1F5F2";
        public string CustomAccent = "#126B4C";
        public string Language;
        public int Volume = 35;
        public string PlaybackMode;
        public int CacheRetentionDays = 30;
        public long CacheLimitBytes = 5L * 1024 * 1024 * 1024;
        public string YouTubeDownloadFormat = "mp3";
        public string CacheDirectory;
        public string CachePrefetchMode = "Standard loading";
        public bool SidebarCollapsed;
        public bool MinimizeOnClose = true;
        public string LyricsDownloadFolder;
        public bool DiagnosticsEnabled;
        public bool BetaDiagnosticsEnabled;
        public DesktopPreferences Desktop;
    }

    public sealed partial class MainForm : Form
    {
        private ThemePalette palette = ThemePalette.Create("System", "#F1F5F2", "#126B4C");
        private Color Ink { get { return palette.Text; } }
        private Color Muted { get { return palette.Muted; } }
        private Color Green { get { return palette.Accent; } }
        private Color Pale { get { return palette.Selection; } }
        private Color Amber { get { return palette.Error; } }
        private readonly string dataDir;
        private string outputDir;
        private readonly MusicService service;
        private readonly OnlinePlayer player;
        private readonly BindingList<MusicItem> items = new BindingList<MusicItem>();
        private readonly TextBox keyword = new TextBox();
        private readonly ComboBox searchSource = new RoundedComboBox();
        private readonly Label notice = new Label(), status = new Label(), selection = new Label(), brandTitle = new Label(), brandHint = new Label(), transferText = new Label();
        private readonly PictureBox brandIcon = new PictureBox();
        private readonly PlayerIconButton search = new PlayerIconButton { Name = "SubmitMusicSearch", Glyph = PlayerGlyph.Search };
        private readonly Button retryGequhaiSearch = new RoundedWorkspaceButton { Name = "RetryGequhaiSearch" };
        private readonly Button cancel = new RoundedWorkspaceButton();
        private readonly Button retryFailed = new RoundedWorkspaceButton();
        private readonly ProgressBar transferProgress = new RoundedProgressBar();
        private readonly TableLayoutPanel progressHost = new TableLayoutPanel();
        private readonly SmoothResultsGrid results = new SmoothResultsGrid();
        private readonly Dictionary<string, int> itemIndices = new Dictionary<string, int>(StringComparer.Ordinal);
        private readonly TableLayoutPanel playerHost = new TableLayoutPanel();
        private readonly Label playbackTitle = new Label(), playbackTime = new Label(), volumeLabel = new Label();
        private readonly PlayerIconButton playPause = new PlayerIconButton();
        private readonly PlayerSeekBar playbackSeek = new PlayerSeekBar();
        private readonly Win11VolumeSlider playbackVolume = new Win11VolumeSlider();
        private readonly MenuStrip menu = new MenuStrip();
        private readonly ContextMenuStrip resultMenu = new ContextMenuStrip();
        private readonly ToolTip tips = new ToolTip();
        private readonly System.Windows.Forms.Timer settingsSaveTimer = new System.Windows.Forms.Timer { Interval = 300 };
        private readonly object searchUiSync = new object();
        private SearchProgress pendingSearchProgress;
        private int pendingSearchGeneration;
        private bool searchProgressQueued;
        private readonly List<Button> buttons = new List<Button>();
        private readonly Dictionary<Tuple<int, FontStyle>, Font> workspaceFonts = new Dictionary<Tuple<int, FontStyle>, Font>();
        private readonly List<ToolStripMenuItem> sizeItems = new List<ToolStripMenuItem>();
        private readonly StringBuilder history = new StringBuilder();
        private readonly ToolStripMenuItem downloadMenu = new ToolStripMenuItem("Download selected (&D)"), retryMenu = new ToolStripMenuItem("Retry failed"), chooseDirectoryMenu = new ToolStripMenuItem("Download folder..."), openDirectoryMenu = new ToolStripMenuItem("Open download folder");
        private readonly List<ToolStripMenuItem> themeItems = new List<ToolStripMenuItem>();
        private readonly List<ToolStripMenuItem> languageItems = new List<ToolStripMenuItem>();
        private readonly Dictionary<Control, string> controlTexts = new Dictionary<Control, string>();
        private readonly Dictionary<ToolStripItem, string> menuTexts = new Dictionary<ToolStripItem, string>();
        private readonly Dictionary<DataGridViewColumn, string> headerTexts = new Dictionary<DataGridViewColumn, string>();
        private readonly ToolStripMenuItem backgroundMenu = new ToolStripMenuItem("Run bundled browser in background"), browserMenu = new ToolStripMenuItem("Open verification browser"), selectAllMenu = new ToolStripMenuItem("Select all results"), unselectMenu = new ToolStripMenuItem("Clear selection");
        private readonly ToolStripMenuItem refreshSearchMenu = new ToolStripMenuItem("Refresh results");
        private TableLayoutPanel layout, searchRow;
        private CancellationTokenSource cancellation;
        private Task activeTask;
        private Task browserWarmTask;
        private CancellationTokenSource browserWarmCancellation;
        private bool busy, closing, finalClose, closeWaiting, loading, browserUsed, disposedService;
        private bool background = true;
        private int readingPoints = 14;
        private int cacheRetentionDays = 30;
        private long cacheLimitBytes = 5L * 1024 * 1024 * 1024;
        private DownloadHistoryForm historyWindow;
        private MusicItem contextItem;
        private string themeMode = "System", customBackground = "#F1F5F2", customAccent = "#126B4C";
        private bool downloading, downloadHadFailures;
        private MusicProgress lastProgress;
        private sealed class WorkspaceStatus
        {
            internal string Key;
            internal bool Error;
            internal object[] Values;
        }
        private readonly Dictionary<string, WorkspaceStatus> workspaceStatuses = new Dictionary<string, WorkspaceStatus>();
        private string statusKey = "Ready", transferKey = "Preparing download...", transferPage;
        private object[] transferValues = new object[0];
        private bool hasSearchResult;
        private bool collecting, appending, openingPreview, seeking, updatingPlayback;
        private int searchGeneration, pagesVisited, pagesDiscovered;
        private bool searchComplete, searchCancelled;
        private bool searchCached;
        private string searchUpdatedUtc;
        private string searchError;
        private string gequhaiRetryQuery;
        private MusicItem currentTrack;
        private PlaybackSnapshot playback;
        private long playbackGeneration = -1, playbackSequence = -1, seekingGeneration;
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr SendMessage(IntPtr handle, uint message, IntPtr wParam, string lParam);

        public MainForm(string dataDirectory, string requestedOutputDirectory)
            : this(dataDirectory, requestedOutputDirectory, null)
        {
        }

        internal MainForm(string dataDirectory, string requestedOutputDirectory,
            Func<PreviewResolution, CancellationToken, Task<AudioResponse>> fixtureAudioTransport)
        {
            playbackAudioFixtureTransport = fixtureAudioTransport;
            dataDir = Path.GetFullPath(dataDirectory);
            Directory.CreateDirectory(dataDir);
            outputDir = String.IsNullOrWhiteSpace(requestedOutputDirectory) ? SongTools.DefaultOutputDirectory() : Path.GetFullPath(requestedOutputDirectory);
            service = new MusicService(dataDir);
            player = new OnlinePlayer(dataDir);
            player.Changed += delegate(PlaybackSnapshot snapshot) { Ui(delegate { RefreshPlayback(snapshot); }); };
            service.Log += delegate(string text) { Ui(delegate { AppendHistory(text); }); };
            service.ItemChanged += delegate(MusicItem item) { Ui(delegate { RefreshItem(item); }); };
            service.ProgressChanged += delegate(MusicProgress progress) { Ui(delegate { RefreshProgress(progress); }); };
            settingsSaveTimer.Tick += delegate { settingsSaveTimer.Stop(); SaveSettings(); };
            InitializeLibrary();
            InitializePlaylists();
            BuildUi();
            BuildLibraryUi();
            BuildPlaylistUi();
            LoadSettings(String.IsNullOrWhiteSpace(requestedOutputDirectory));
            RestorePlaybackQueue();
            InitializeTray();
            InitializeAudioCache();
            player.SetVolume(playbackVolume.Value);
            RefreshPlayback(player.Current);
            ApplyLanguageAndMetrics(false);
            ApplyTheme();
            UpdateActions();
            ShowWorkspaceHome();
            Shown += delegate
            {
                SetDiagnosticsEdition(false);
                palette.ApplyTitleBar(this);
                if (desktop.WarmHome && !(launchFromWindows && desktop.SilentStartup)) StartWorkspaceHomeLoad();
            };
            FormClosing += HandleFormClosing;
            SystemEvents.UserPreferenceChanged += HandleSystemThemeChange;
            FormClosed += delegate { SaveSettings(); };
        }

        private void BuildUi()
        {
            Text = I18n.T("YRT Music") + " v" + ReleaseHistory.CurrentVersion;
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.Sizable;
            ControlBox = true;
            MinimizeBox = MaximizeBox = true;
            Icon = ExtractApplicationIcon();
            BackColor = palette.Background;
            ForeColor = Ink;
            Panel host = new Panel { Dock = DockStyle.Fill, Padding = new Padding(16) };
            Controls.Add(host);
            BuildMenus();
            // The settings page presents these commands; the top bar contains navigation and search.
            layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            BuildV1352Shell(host);

            TableLayoutPanel brand = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, Margin = new Padding(0, 0, 0, 14) };
            brand.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            brand.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            brandIcon.Name = "ApplicationBrandIcon";
            brandIcon.SizeMode = PictureBoxSizeMode.Zoom;
            brandIcon.Margin = new Padding(0, 2, 12, 2);
            brandIcon.Image = ExtractBrandImage(Icon);
            brand.Controls.Add(brandIcon, 0, 0);
            brand.SetRowSpan(brandIcon, 2);
            Bind(brandTitle, "YRT Music");
            brandTitle.Tag = "brand";
            SetWrap(brandTitle);
            brand.Controls.Add(brandTitle, 1, 0);
            Bind(brandHint, "Search music, listen, and download.");
            brandHint.Tag = "muted";
            SetWrap(brandHint);
            brand.Controls.Add(brandHint, 1, 1);
            layout.Controls.Add(brand, 0, 0);

            searchRow = new TableLayoutPanel { Name = "WorkspaceSearch", Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            searchRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            searchRow.RowStyles.Add(new RowStyle(SizeType.Absolute, searchSource.Height));
            searchSource.Name = "SearchSource";
            searchSource.TabIndex = 1;
            searchSource.DropDownStyle = ComboBoxStyle.DropDownList;
            searchSource.Margin = Padding.Empty;
            searchSource.Anchor = AnchorStyles.Top | AnchorStyles.Left;
            searchSource.SelectedIndexChanged += delegate { if (!loading) { if (searchSource.SelectedIndex != 0) CancelBrowserWarmUp(); UpdateSourceUi(); } };
            RefreshSourceChoices();
            searchRow.Controls.Add(searchSource, 1, 0);
            keyword.Name = "SearchKeyword";
            keyword.TabIndex = 0;
            keyword.KeyPress += delegate(object sender, KeyPressEventArgs e) { if (!Char.IsControl(e.KeyChar)) WarmBrowserAfterTyping(); };
            keyword.KeyDown += delegate(object sender, KeyEventArgs e) { if ((e.Control && e.KeyCode == Keys.V) || (e.Shift && e.KeyCode == Keys.Insert)) WarmBrowserAfterTyping(); };
            keyword.AccessibleName = "Artist or song title";
            keyword.BorderStyle = BorderStyle.None;
            keyword.MaxLength = 4096;
            keyword.HandleCreated += delegate { UpdateSearchCue(); };
            keyword.KeyDown += async delegate(object sender, KeyEventArgs e)
            {
                if (e.KeyCode != Keys.Enter) return;
                e.SuppressKeyPress = true;
                if (!busy) await SearchKeywordAsync();
            };
            Bind(search, "Search");
            search.Click += async delegate { await SearchKeywordAsync(); };
            search.TabIndex = 1;
            search.Margin = Padding.Empty;
            searchRow.Controls.Add(new RoundedFieldHost(keyword, search) { Name = "SearchField", Dock = DockStyle.Fill,
                SearchPill = true, TabIndex = 0, AutoSize = false, Margin = new Padding(0, 0, DesignPixels(9), 0) }, 0, 0);
            layout.Controls.Add(searchRow, 0, 1);
            searchSource.SizeChanged += delegate { SizeSearchRow(); };
            SizeSearchRow();

            SetWrap(notice);
            notice.Name = "SearchNotice";
            notice.ForeColor = Muted;
            notice.Tag = "muted";
            notice.Text = "";
            notice.Visible = false;
            notice.TextChanged += delegate { notice.Visible = libraryPage == "Search" && !SettingsPageVisible && !String.IsNullOrWhiteSpace(notice.Text); };
            notice.Margin = new Padding(0, 9, 0, 10);
            ConfigureResults();
            InitializeTrackArtwork();
            layout.Controls.Add(results, 0, 3);

            BuildPlayerBar();

            FlowLayoutPanel actions = new FlowLayoutPanel { Name = "WorkspaceActions", Dock = DockStyle.Top, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true,
                Margin = new Padding(0, 12, 0, 0), Padding = Padding.Empty };
            ConfigureButton(retryGequhaiSearch, "Retry search", false, delegate
            {
                if (busy || closing || String.IsNullOrWhiteSpace(gequhaiRetryQuery)) return;
                keyword.Text = gequhaiRetryQuery;
                refreshSearchMenu.PerformClick();
            });
            retryGequhaiSearch.Visible = false;
            ConfigureButton(retryFailed, "Retry failed", false, async delegate { await RetryFailedAsync(); });
            retryFailed.Name = "RetryFailedDownloads";
            retryFailed.Visible = false;
            ConfigureButton(cancel, "Cancel", false, delegate { CancelOperation(); });
            cancel.Visible = false;
            SetWrap(selection);
            selection.Name = "ResultSelectionCount";
            selection.ForeColor = Muted;
            selection.Tag = "muted";
            selection.Margin = new Padding(4, 12, 0, 6);
            actions.Controls.AddRange(new Control[] { retryGequhaiSearch, retryFailed, cancel, selection });
            results.UserScrolledDown += QueueNextYouTubeBatch;

            progressHost.Name = "TransferProgressArea";
            progressHost.Tag = "card";
            progressHost.Dock = DockStyle.Top;
            progressHost.AutoSize = true;
            progressHost.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            progressHost.ColumnCount = 1;
            progressHost.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            progressHost.Margin = new Padding(0, 10, 0, 0);
            progressHost.Padding = new Padding(10, 8, 10, 8);
            SetWrap(transferText);
            transferText.Name = "DownloadProgressText";
            transferText.Tag = "muted";
            SetTransfer("Preparing download...");
            transferProgress.Name = "DownloadProgressBar";
            transferProgress.Dock = DockStyle.Top;
            transferProgress.MarqueeAnimationSpeed = 30;
            transferProgress.Margin = new Padding(0, 6, 0, 0);
            progressHost.Controls.Add(transferText, 0, 0);
            progressHost.Controls.Add(transferProgress, 0, 1);
            progressHost.Visible = false;

            SetWrap(status);
            status.Name = "OperationStatus";
            SetStatus("Ready", false);
            layout.SizeChanged += delegate { UpdateWrapWidths(); };
            ConfigureV1352Workspace(brand, searchRow, actions);
        }

        private void BuildMenus()
        {
            menu.Name = "ApplicationMenu";
            menu.Dock = DockStyle.Top;
            menu.RenderMode = ToolStripRenderMode.System;
            menu.BackColor = SystemColors.Control;
            menu.ForeColor = SystemColors.ControlText;
            ToolStripMenuItem file = new ToolStripMenuItem("File (&F)"), edit = new ToolStripMenuItem("Edit (&E)"), view = new ToolStripMenuItem("View (&V)"), settings = new ToolStripMenuItem("Settings (&S)"), help = new ToolStripMenuItem("Help (&H)");
            file.Name = "WorkspaceFileCommands";
            edit.Name = "WorkspaceEditCommands";
            view.Name = "WorkspaceViewCommands";
            downloadMenu.Name = "WorkspaceDownload";
            retryMenu.Name = "WorkspaceRetryFailed";
            selectAllMenu.Name = "WorkspaceSelectAll";
            unselectMenu.Name = "WorkspaceUnselect";
            downloadMenu.ShortcutKeys = Keys.Control | Keys.D;
            downloadMenu.Click += async delegate { await DownloadSelectedAsync(); };
            retryMenu.Click += async delegate { await RetryFailedAsync(); };
            chooseDirectoryMenu.ShortcutKeys = Keys.Control | Keys.Shift | Keys.D;
            chooseDirectoryMenu.Click += delegate { ChooseDirectory(); };
            openDirectoryMenu.ShortcutKeys = Keys.Control | Keys.O;
            openDirectoryMenu.Click += delegate { OpenOutputDirectory(); };
            ToolStripMenuItem exit = new ToolStripMenuItem("Exit (&X)");
            exit.Name = "WorkspaceExitCommand";
            exit.Click += delegate { RequestExit(); };
            file.DropDownItems.AddRange(new ToolStripItem[] { downloadMenu, retryMenu, new ToolStripSeparator(), chooseDirectoryMenu, openDirectoryMenu, new ToolStripSeparator(), exit });

            ToolStripMenuItem cut = new ToolStripMenuItem("Cut search text"), copy = new ToolStripMenuItem("Copy search text"), paste = new ToolStripMenuItem("Paste into search");
            cut.Name = "WorkspaceSearchTextCut";
            copy.Name = "WorkspaceSearchTextCopy";
            paste.Name = "WorkspaceSearchTextPaste";
            cut.ShortcutKeys = Keys.Control | Keys.X;
            copy.ShortcutKeys = Keys.Control | Keys.C;
            paste.ShortcutKeys = Keys.Control | Keys.V;
            cut.Click += delegate { if (!keyword.ReadOnly) keyword.Cut(); keyword.Focus(); };
            copy.Click += delegate { keyword.Copy(); keyword.Focus(); };
            paste.Click += delegate { if (!keyword.ReadOnly) keyword.Paste(); keyword.Focus(); };
            paste.Click += delegate { if (!keyword.ReadOnly) WarmBrowserAfterTyping(); };
            selectAllMenu.ShortcutKeys = Keys.Control | Keys.A;
            selectAllMenu.Click += delegate { SetAllSelected(true); };
            unselectMenu.Click += delegate { SetAllSelected(false); };
            var addSelectedToPlaylist = new ToolStripMenuItem("Add selected to playlist") { Name = "WorkspaceAddToPlaylist" };
            addSelectedToPlaylist.Click += delegate { AddToPlaylist(DisplayedItems.Where(item => item.Selected)); };
            edit.DropDownOpening += delegate
            { addSelectedToPlaylist.Enabled = !closing && !SettingsPageVisible && libraryPage != "Recycle" && DisplayedItems.Any(item => item.Selected); };
            edit.DropDownItems.AddRange(new ToolStripItem[] { cut, copy, paste, new ToolStripSeparator(), selectAllMenu, unselectMenu, addSelectedToPlaylist });
            refreshSearchMenu.Name = "RefreshSearchMenu";
            refreshSearchMenu.ShortcutKeys = Keys.Control | Keys.R;
            refreshSearchMenu.Click += async delegate
            {
                if (busy || closing) return;
                if (SettingsPageVisible) ShowLibraryPage("Search");
                await SearchWorkspaceAsync(true);
            };

            ToolStripMenuItem sizes = new ToolStripMenuItem("Font size");
            foreach (int size in new[] { 12, 14, 16 })
            {
                int chosen = size;
                ToolStripMenuItem item = new ToolStripMenuItem(size + " pt") { Tag = size, CheckOnClick = false };
                item.Click += delegate { readingPoints = chosen; ApplyReadingSize(true); SaveSettings(); RebuildSettingsPage(); };
                sizeItems.Add(item);
                sizes.DropDownItems.Add(item);
            }
            ToolStripMenuItem themes = new ToolStripMenuItem("Theme");
            string[] themeLabels = { "Follow system", "Light", "Dark", "Custom..." };
            string[] themeModes = { "System", "Light", "Dark", "Custom" };
            for (int i = 0; i < themeModes.Length; i++)
            {
                string chosenMode = themeModes[i];
                ToolStripMenuItem themeItem = new ToolStripMenuItem(themeLabels[i]) { Tag = chosenMode };
                themeItem.Click += delegate
                {
                    if (chosenMode == "Custom") { ChooseCustomTheme(); return; }
                    themeMode = chosenMode;
                    ApplyTheme();
                    SaveSettings();
                };
                themeItems.Add(themeItem);
                themes.DropDownItems.Add(themeItem);
            }
            backgroundMenu.Checked = true;
            backgroundMenu.CheckOnClick = false;
            backgroundMenu.Click += async delegate
            {
                if (busy || closing) return;
                background = !background;
                backgroundMenu.Checked = background;
                SaveSettings();
                if (browserUsed) await RunOperationAsync(background ? "Switching to background..." : "Opening website verification...", async delegate(CancellationToken token)
                { await service.SetBrowserVisibleAsync(!background, token); SetStatus(background ? "Website component is running in background" : "Website verification window is open", false); });
            };
            ToolStripMenuItem languages = new ToolStripMenuItem("Language");
            string[] languageCodes = { "en", "zh-CN", "zh-TW" };
            string[] languageNames = { "English", "简体中文", "繁體中文" };
            for (int i = 0; i < languageCodes.Length; i++)
            {
                string chosenLanguage = languageCodes[i];
                ToolStripMenuItem languageItem = new ToolStripMenuItem(languageNames[i]) { Tag = chosenLanguage };
                languageItem.Click += delegate { ChangeLanguage(chosenLanguage); };
                languageItems.Add(languageItem);
                languages.DropDownItems.Add(languageItem);
            }
            view.DropDownItems.AddRange(new ToolStripItem[] { refreshSearchMenu, new ToolStripSeparator(), sizes, themes, languages, new ToolStripSeparator(), backgroundMenu });

            ToolStripMenuItem instructions = new ToolStripMenuItem("How to use");
            instructions.Click += delegate
            {
                ShowTextWindow("How to use", I18n.T(I18n.HelpTextKey), false);
            };
            browserMenu.Click += async delegate
            {
                if (busy || closing) return;
                await RunOperationAsync("Opening website verification...", async delegate(CancellationToken token)
                {
                    browserUsed = true;
                    await service.SetBrowserVisibleAsync(true, token);
                    background = false;
                    backgroundMenu.Checked = false;
                    SaveSettings();
                    SetStatus("Complete the website verification, then search again.", false);
                });
            };
            ToolStripMenuItem about = new ToolStripMenuItem("About");
            about.Name = "AboutMenu";
            about.Click += delegate { using (Form dialog = CreateAboutWindow()) dialog.ShowDialog(this); };
            ToolStripMenuItem checkUpdates = new ToolStripMenuItem("Check for updates...") { Name = "CheckUpdatesMenu" };
            checkUpdates.Click += delegate { using (Form dialog = CreateUpdateWindow()) dialog.ShowDialog(this); };
            help.DropDownItems.AddRange(new ToolStripItem[] { instructions, browserMenu, new ToolStripSeparator(), checkUpdates, about });
            ToolStripMenuItem audioCache = new ToolStripMenuItem("Audio cache...") { Name = "AudioCacheSettingsMenu" };
            audioCache.Click += delegate { ShowSettingsPage(SettingsSection.Files); };
            var loadingMenu = new ToolStripMenuItem("Loading mode") { Name = "LoadingModeMenu" };
            foreach (string mode in new[] { "Standard loading", "Extended preloading" })
            {
                string chosen = mode;
                var item = new ToolStripMenuItem(mode) { Tag = mode };
                item.Click += delegate { ChangeLoadingMode(chosen); };
                loadingMenu.DropDownItems.Add(item);
            }
            loadingMenu.DropDownOpening += delegate
            {
                foreach (ToolStripMenuItem item in loadingMenu.DropDownItems)
                {
                    item.Checked = (string)item.Tag == cachePrefetchMode;
                    item.Enabled = !busy && !closing && !audioCacheSettingsOpen;
                }
            };
            var settingsPageMenu = new ToolStripMenuItem("Open settings") { Name = "OpenSettingsMenu" };
            settingsPageMenu.Click += delegate { ShowSettingsPage(settingsSection); };
            settings.DropDownItems.AddRange(new ToolStripItem[] { settingsPageMenu, loadingMenu, audioCache });
            menu.Items.AddRange(new ToolStripItem[] { file, edit, view, settings, help });
            BindMenus(menu.Items);
        }

        private void BuildPlayerBar()
        {
            playbackSeek.Name = "PreviewSeek";
            playbackSeek.Minimum = 0;
            playbackSeek.Maximum = 10000;
            playbackSeek.AutoSize = false;
            playbackSeek.Dock = DockStyle.Fill;
            playbackSeek.Margin = new Padding(4, 4, 10, 0);
            playbackSeek.MouseDown += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left || playback == null || !playback.CanSeek) return;
                seeking = true; seekingGeneration = playback.Generation;
            };
            playbackSeek.MouseUp += delegate(object sender, MouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left || !seeking) return;
                long expected = seekingGeneration; seeking = false;
                SeekPreviewForGeneration(expected);
            };
            playbackSeek.MouseCaptureChanged += delegate
            {
                if (!seeking || playbackSeek.Capture || !IsHandleCreated) return;
                BeginInvoke(new Action(delegate { if (seeking && !playbackSeek.Capture) CancelSeekDrag(); }));
            };
            playbackSeek.LostFocus += delegate { if (seeking && !playbackSeek.Capture) CancelSeekDrag(); };
            playbackSeek.KeyDown += delegate(object sender, KeyEventArgs e) { if (e.KeyCode == Keys.Escape && seeking) { CancelSeekDrag(); e.SuppressKeyPress = true; } };
            playbackSeek.Scroll += delegate { if (seeking) ShowSeekTarget(); else if (playback != null) SeekPreviewForGeneration(playback.Generation); };
            playbackVolume.Name = "VerticalVolume";
            playbackVolume.Vertical = true;
            playbackVolume.Minimum = 0;
            playbackVolume.Maximum = 100;
            playbackVolume.Value = 35;
            playbackVolume.SmallChange = 1;
            playbackVolume.LargeChange = 10;
            playbackVolume.AutoSize = false;
            playbackVolume.Margin = new Padding(0, 4, 0, 0);
            playbackVolume.ValueChanged += delegate
            {
                RefreshVolumeSurface();
                if (loading || updatingPlayback) return;
                player.SetVolume(playbackVolume.Value);
                ScheduleSettingsSave();
            };
            BuildV1352PlayerBar();
        }

        private void ConfigureResults()
        {
            results.Name = "SearchResults";
            results.Dock = DockStyle.Fill;
            results.Margin = Padding.Empty;
            results.AutoGenerateColumns = false;
            results.AllowUserToAddRows = results.AllowUserToDeleteRows = results.AllowUserToResizeRows = false;
            results.RowHeadersVisible = false;
            results.MultiSelect = false;
            results.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            results.BackgroundColor = Color.White;
            results.BorderStyle = BorderStyle.FixedSingle;
            results.GridColor = Color.FromArgb(219, 231, 224);
            results.EnableHeadersVisualStyles = false;
            results.ColumnHeadersDefaultCellStyle.BackColor = Pale;
            results.ColumnHeadersDefaultCellStyle.ForeColor = Ink;
            results.ColumnHeadersDefaultCellStyle.WrapMode = DataGridViewTriState.False;
            results.DefaultCellStyle.Padding = new Padding(8, 6, 8, 6);
            results.DefaultCellStyle.WrapMode = DataGridViewTriState.False;
            results.DefaultCellStyle.SelectionBackColor = Color.FromArgb(211, 235, 222);
            results.DefaultCellStyle.SelectionForeColor = Ink;
            results.AlternatingRowsDefaultCellStyle.BackColor = Color.FromArgb(248, 251, 249);
            results.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
            results.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            results.Columns.Add(new LargeSelectionColumn { Name = "Selected", DataPropertyName = "Selected", HeaderText = "Select", AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 100, MinimumWidth = 90, FlatStyle = FlatStyle.Standard });
            AddTextColumn("Title", "Title / artist", 65, 210);
            results.Columns.Add(new DataGridViewTextBoxColumn { Name = "Provider", HeaderText = "Source", FillWeight = 12, MinimumWidth = 130, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
            AddTextColumn("State", "Status", 14, 130);
            AddTextColumn("ProgressText", "Progress", 9, 130);
            results.Columns.Add(new DataGridViewTextBoxColumn { Name = "Duration", HeaderText = "Duration", MinimumWidth = 75,
                ReadOnly = true, FillWeight = 10, SortMode = DataGridViewColumnSortMode.NotSortable });
            BuildLocalMediaColumns();
            results.Columns.Add(new RoundedWorkspaceButtonColumn { Name = "Download", HeaderText = "", Text = "Download", UseColumnTextForButtonValue = false,
                AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = DesignPixels(38), MinimumWidth = DesignPixels(30), FlatStyle = FlatStyle.Flat });
            results.Columns.Add(new DataGridViewTextBoxColumn { Name = "PlayedDate", HeaderText = "Played on", Visible = false, ReadOnly = true, MinimumWidth = 150, Width = 160, AutoSizeMode = DataGridViewAutoSizeColumnMode.None, SortMode = DataGridViewColumnSortMode.NotSortable });
            results.Columns.Add(new HeartColumn { Name = "Favorite", HeaderText = "", ReadOnly = true,
                Width = DesignPixels(38), MinimumWidth = DesignPixels(30), AutoSizeMode = DataGridViewAutoSizeColumnMode.None });
            results.Columns.Add(new DataGridViewButtonColumn { Name = "SongAdd", HeaderText = "", Text = "Add to",
                UseColumnTextForButtonValue = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                Width = DesignPixels(34), MinimumWidth = DesignPixels(30), FlatStyle = FlatStyle.Flat });
            results.Columns.Add(new DataGridViewButtonColumn { Name = "SongActions", HeaderText = "", Text = "More actions",
                UseColumnTextForButtonValue = true, AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                Width = DesignPixels(34), MinimumWidth = DesignPixels(30), FlatStyle = FlatStyle.Flat });
            foreach (string name in new[] { "Provider", "State", "ProgressText", "Duration", "Size", "PlayedDate" })
            {
                DataGridViewColumn column = results.Columns[name];
                column.HeaderCell.Style.Alignment = column.DefaultCellStyle.Alignment = DataGridViewContentAlignment.MiddleCenter;
            }
            results.Columns["PlayedDate"].DisplayIndex = results.Columns["Download"].DisplayIndex;
            int actionIndex = results.Columns["Title"].DisplayIndex + 1;
            foreach (string action in new[] { "Favorite", "Download", "SongAdd", "SongActions" })
                results.Columns[action].DisplayIndex = actionIndex++;
            results.DataSource = items;
            results.CurrentCellDirtyStateChanged += delegate { if (results.IsCurrentCellDirty) results.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            results.CellValueChanged += delegate { if (!appending) UpdateSelection(); };
            results.DataError += delegate(object sender, DataGridViewDataErrorEventArgs e) { e.ThrowException = false; };
            results.CellMouseDoubleClick += async delegate(object sender, DataGridViewCellMouseEventArgs e)
            {
                if (e.Button == MouseButtons.Left && e.RowIndex >= 0 && e.RowIndex < DisplayedItems.Count &&
                    e.ColumnIndex == results.Columns["Title"].Index && !IsTrackCoverPosition(e.RowIndex, e.Location) &&
                    !IsTrackVideoPosition(e.RowIndex, e.Location))
                    await PlayItemAsync(DisplayedItems[e.RowIndex]);
            };
            results.CellMouseClick += async delegate(object sender, DataGridViewCellMouseEventArgs e)
            {
                if (e.Button != MouseButtons.Left || e.Clicks != 1 || e.RowIndex < 0 || e.RowIndex >= DisplayedItems.Count) return;
                if (e.ColumnIndex == results.Columns["Title"].Index)
                {
                    if (IsTrackVideoPosition(e.RowIndex, e.Location))
                    {
                        SetHoveredVideoRow(-1);
                        OpenYouTubeVideo(DisplayedItems[e.RowIndex]);
                    }
                    else if (IsTrackCoverPosition(e.RowIndex, e.Location))
                        await PlayItemAsync(DisplayedItems[e.RowIndex]);
                }
                else if (IsSongActionPosition(e.RowIndex, e.ColumnIndex, e.Location))
                    await InvokeSongRowActionAsync(e.RowIndex, results.Columns[e.ColumnIndex]);
            };
            KeyEventHandler rowCommand = async delegate(object sender, KeyEventArgs e)
            {
                if (results.CurrentCell == null) return;
                bool watchVideoShortcut = e.KeyData == (Keys.Control | Keys.Enter);
                bool contextShortcut = e.KeyData == Keys.Apps || e.KeyData == (Keys.Shift | Keys.F10);
                if (watchVideoShortcut || contextShortcut)
                {
                    int row = results.CurrentCell.RowIndex;
                    if (row < 0 || row >= DisplayedItems.Count || !CanWatchYouTubeVideo(DisplayedItems[row])) return;
                    e.Handled = e.SuppressKeyPress = true;
                    if (watchVideoShortcut) OpenYouTubeVideo(DisplayedItems[row]);
                    else
                    {
                        Rectangle cell = results.GetCellDisplayRectangle(results.Columns["Title"].Index, row, true);
                        ShowSongActions(row, new Point(cell.Left, cell.Bottom));
                    }
                    return;
                }
                if (e.Modifiers != Keys.None || (e.KeyCode != Keys.Enter && e.KeyCode != Keys.Space)) return;
                DataGridViewColumn column = results.CurrentCell.OwningColumn;
                if (IsSongActionColumn(column.Name))
                {
                    e.Handled = e.SuppressKeyPress = true;
                    await InvokeSongRowActionAsync(results.CurrentCell.RowIndex, column);
                    return;
                }
                if (column.Name != "Title") return;
                MusicItem selectedTrack = SelectedPlaybackItem();
                if (selectedTrack == null) return;
                e.Handled = e.SuppressKeyPress = true;
                await PlayItemAsync(selectedTrack);
            };
            results.KeyDown += rowCommand;
            results.RowDialogKey += rowCommand;
            results.CurrentCellChanged += delegate
            {
                if (playback != null && !closing) RefreshV1352Player(playback);
            };
            results.CellToolTipTextNeeded += delegate(object sender, DataGridViewCellToolTipTextNeededEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= DisplayedItems.Count) return;
                MusicItem item = DisplayedItems[e.RowIndex];
                string column = e.ColumnIndex >= 0 ? results.Columns[e.ColumnIndex].Name : "";
                if (IsSongActionColumn(column) && !SongActionsVisible(e.RowIndex)) { e.ToolTipText = ""; return; }
                if (column == "SongAdd") { e.ToolTipText = I18n.T("Add to"); return; }
                if (column == "SongActions") { e.ToolTipText = I18n.T("More actions"); return; }
                if (column == "Download") { e.ToolTipText = I18n.T(libraryPage == "Recycle" ? "Restore" : IsRetryable(item) ? "Retry" : "Download"); return; }
                if (column == "Favorite") { e.ToolTipText = I18n.T(library != null && library.IsFavorite(item) ? "Unlike" : "Like"); return; }
                if (column == "Title" && hoveredVideoRow == e.RowIndex) { e.ToolTipText = ""; return; }
                if (column == "Title" && hoveredCoverRow == e.RowIndex)
                { e.ToolTipText = I18n.T(IsTrackCoverPlaying(item) ? "Pause" : "Play"); return; }
                if (column == "Album" || column == "LocalAvailable")
                {
                    LocalMediaDetails detail;
                    localMediaDetails.TryGetValue(item.FilePath ?? "", out detail);
                    e.ToolTipText = column == "Album" ? (detail == null ? "" : detail.Album ?? "") : I18n.T(item.State);
                    return;
                }
                string extra = column == "Provider" ? ProviderText(item) : item.Detail ?? "";
                e.ToolTipText = item.Title + " · " + item.Artist + Environment.NewLine + extra;
            };
            results.CellFormatting += delegate(object sender, DataGridViewCellFormattingEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= DisplayedItems.Count) return;
                MusicItem item = DisplayedItems[e.RowIndex];
                string column = results.Columns[e.ColumnIndex].Name;
                if (column == "Favorite") { e.Value = library != null && library.IsFavorite(item); e.FormattingApplied = true; }
                if (column == "SongAdd" || column == "SongActions")
                { e.Value = I18n.T(column == "SongAdd" ? "Add to" : "More actions"); e.FormattingApplied = true; }
                if (column == "PlayedDate") { e.Value = LibraryRowDate(item); e.FormattingApplied = true; }
                if (column == "Provider") { e.Value = ProviderText(item); e.FormattingApplied = true; }
                FormatLocalMediaCell(e, item);
                if (column == "State") { e.CellStyle.ForeColor = IsRetryable(item) ? palette.Error : item.State == "Completed" ? palette.Success : palette.Text; e.Value = I18n.T(item.State == "Not downloaded" ? "Not saved" : item.State); e.FormattingApplied = true; }
                if (column == "Download") { e.Value = I18n.T(libraryPage == "Recycle" ? "Restore" : IsRetryable(item) ? "Retry" : "Download"); e.FormattingApplied = true; }
                if (column == "ProgressText")
                {
                    e.Value = item.State == "Downloading" ? I18n.T("{0} / {1}", TransferReceivedSize(item.ReceivedBytes, item.TotalBytes), TransferTotalSize(item.ReceivedBytes, item.TotalBytes))
                        : String.IsNullOrWhiteSpace(item.ProgressText) ? "—" : I18n.T(item.ProgressText);
                    e.FormattingApplied = true;
                }
            };
            ToolStripMenuItem playThis = new ToolStripMenuItem("Play this song"), downloadThis = new ToolStripMenuItem("Download this song"), locate = new ToolStripMenuItem("Locate downloaded file");
            playThis.Click += async delegate { if (contextItem != null) await PlayItemAsync(contextItem); };
            downloadThis.Click += async delegate { if (contextItem != null) await DownloadItemsAsync(new List<MusicItem> { contextItem }); };
            locate.Click += delegate { if (contextItem != null) LocateFile(contextItem.FilePath); };
            var lyrics = new ToolStripMenuItem("Download lyrics") { Name = "DownloadLyricsMenu" };
            lyrics.Click += async delegate { if (contextItem != null) await DownloadLyricsAsync(contextItem); };
            var watchVideo = new ToolStripMenuItem("Watch music video")
            { Name = "WatchMusicVideoMenu", Available = false, ShortcutKeyDisplayString = "Ctrl+Enter" };
            watchVideo.Click += delegate { OpenYouTubeVideo(contextItem); };
            var downloadVideo = new ToolStripMenuItem("Download music video")
            { Name = "DownloadMusicVideoMenu", Available = false };
            downloadVideo.Click += async delegate { await DownloadYouTubeVideoResultAsync(contextItem); };
            var loadMore = new ToolStripMenuItem("Load more") { Name = "LoadMoreYouTube", Available = false };
            loadMore.Click += async delegate { await LoadMoreYouTubeAsync(); };
            ToolStripMenuItem[] queueActions = CreateSongQueueActions();
            resultMenu.Items.Add(playThis);
            resultMenu.Items.Add(watchVideo);
            resultMenu.Items.AddRange(queueActions);
            resultMenu.Items.AddRange(new ToolStripItem[] { new ToolStripSeparator(), downloadThis, downloadVideo, lyrics, locate, loadMore });
            songAddMenu.Items.AddRange(CreateSongQueueActions());
            resultMenu.Opening += delegate(object sender, CancelEventArgs e)
            {
                if (libraryPage == "Recycle") { e.Cancel = true; return; }
                Point point = results.PointToClient(Cursor.Position);
                DataGridView.HitTestInfo hit = results.HitTest(point.X, point.Y);
                int rowIndex = songActionsRow >= 0 ? songActionsRow :
                    hit.RowIndex >= 0 ? hit.RowIndex : results.Focused && results.CurrentCell != null ? results.CurrentCell.RowIndex : -1;
                if (rowIndex < 0 || rowIndex >= DisplayedItems.Count) { contextItem = null; e.Cancel = true; return; }
                contextItem = DisplayedItems[rowIndex];
                results.CurrentCell = results.Rows[rowIndex].Cells["Title"];
                downloadThis.Text = I18n.T(IsRetryable(contextItem) ? "Retry this song" : "Download this song");
                downloadThis.Enabled = !busy && !closing;
                playThis.Enabled = !closing;
                watchVideo.Available = CanWatchYouTubeVideo(contextItem);
                downloadVideo.Available = IsYouTubeVideoResult(contextItem);
                downloadVideo.Enabled = !busy && !closing;
                loadMore.Available = libraryPage == "Search" && searchSource.SelectedIndex == 1 && youtubeHasMore;
                loadMore.Enabled = !busy && !closing && !youtubeLoading;
                foreach (ToolStripMenuItem action in queueActions) action.Enabled = !closing;
                lyrics.Enabled = !closing && CanDownloadLyrics(contextItem);
                locate.Enabled = !String.IsNullOrWhiteSpace(contextItem.FilePath) && File.Exists(contextItem.FilePath);
            };
            results.ContextMenuStrip = resultMenu;
            BindMenus(resultMenu.Items);
            BindMenus(songAddMenu.Items);
            foreach (DataGridViewColumn column in results.Columns) { headerTexts[column] = column.HeaderText; column.HeaderText = I18n.T(column.HeaderText); }
        }

        private int songActionsRow = -1;
        private readonly ContextMenuStrip songAddMenu = new ContextMenuStrip { Name = "SongAddMenu" };

        private ToolStripMenuItem[] CreateSongQueueActions()
        {
            var playNext = new ToolStripMenuItem("Play next");
            var appendQueue = new ToolStripMenuItem("Add to playback queue");
            var addPlaylist = new ToolStripMenuItem("Add to playlist");
            playNext.Click += delegate { if (contextItem != null) QueueTracks(new[] { contextItem }, true); };
            appendQueue.Click += delegate { if (contextItem != null) QueueTracks(new[] { contextItem }, false); };
            addPlaylist.Click += delegate { if (contextItem != null) AddToPlaylist(new[] { contextItem }); };
            return new[] { playNext, appendQueue, addPlaylist };
        }

        private async Task InvokeSongRowActionAsync(int row, DataGridViewColumn column)
        {
            if (closing || row < 0 || row >= DisplayedItems.Count || !column.Visible) return;
            MusicItem item = DisplayedItems[row];
            string name = column.Name;
            if (name == "SongAdd" || name == "SongActions")
            {
                if (libraryPage == "Recycle") return;
                Rectangle bounds = results.GetCellDisplayRectangle(column.Index, row, true);
                Point anchor = new Point(bounds.Left, bounds.Bottom);
                if (name == "SongActions") ShowSongActions(row, anchor);
                else
                {
                    contextItem = item;
                    songAddMenu.Show(results, anchor);
                }
                return;
            }
            if (busy) return;
            if (name == "Favorite") ToggleLiked(item);
            else if (name == "Download" && libraryPage == "Recycle") await RestoreLibraryItemsAsync(new[] { item });
            else if (name == "Download") await DownloadItemsAsync(new List<MusicItem> { item });
        }

        private void ShowSongActions(int rowIndex, Point anchor)
        {
            if (closing || libraryPage == "Recycle" || rowIndex < 0 || rowIndex >= DisplayedItems.Count) return;
            songActionsRow = rowIndex;
            try { resultMenu.Show(results, anchor); }
            finally { songActionsRow = -1; }
        }

        private void AddTextColumn(string property, string title, int weight, int minimum)
        {
            results.Columns.Add(new DataGridViewTextBoxColumn { Name = property, DataPropertyName = property, HeaderText = title, FillWeight = weight, MinimumWidth = minimum, ReadOnly = true, SortMode = DataGridViewColumnSortMode.NotSortable });
        }

        private bool IsCurrentTrack(MusicItem item)
        { return currentTrack != null && item != null && String.Equals(ItemKey(currentTrack), ItemKey(item), StringComparison.Ordinal); }

        private async Task PlayItemAsync(MusicItem item)
        {
            if (item == null || closing || libraryPage == "Recycle") return;
            await PlayExplicitSequentialItemAsync(item);
        }

        private async Task TogglePlaybackAsync()
        {
            if (closing) return;
            if (openingPreview)
            {
                StopPreview();
                return;
            }
            if (playback != null && (playback.State == "Playing" || playback.State == "Buffering")) { player.Pause(); return; }
            if (playback != null && playback.State == "Paused") { player.Resume(); return; }
            MusicItem selected = SelectedPlaybackItem();
            if (selected == null && HasRetainedPlaybackQueue) { await PlayRetainedQueueAsync(); return; }
            if (selected == null) selected = currentTrack;
            if (selected != null)
                await PlayExplicitSequentialItemAsync(selected);
        }

        private MusicItem SelectedPlaybackItem()
        {
            int row = results.CurrentCell == null ? -1 : results.CurrentCell.RowIndex;
            return !SettingsPageVisible && libraryPage != "Recycle" && row >= 0 && row < DisplayedItems.Count ? DisplayedItems[row] : null;
        }

        private void StopPreview()
        {
            if (closing) return;
            InvalidateSequentialPlayback(false);
            UpdatePlaybackPrefetch(null, -1);
            CancelExperimentalLyrics();
            CancelSeekDrag();
            CancelPlaybackOpening();
            player.Stop();
            ReleaseCachedPlayback();
        }

        private void SeekPreview()
        {
            if (playback != null) SeekPreviewForGeneration(playback.Generation);
        }

        private void SeekPreviewForGeneration(long expectedGeneration)
        {
            if (updatingPlayback || playback == null || !playback.CanSeek || !playback.DurationSeconds.HasValue || closing) return;
            if (playback.Generation != expectedGeneration) return;
            double target = playback.DurationSeconds.Value * playbackSeek.Value / playbackSeek.Maximum;
            PrepareLyricsSeek(target);
            try { player.SeekForGeneration(target, expectedGeneration); }
            catch (Exception ex) { SetStatus("Playback failed: {0}", true, ex.Message); }
        }

        private void CancelSeekDrag()
        {
            seeking = false;
            if (playbackSeek.Capture) playbackSeek.Capture = false;
            if (playback != null) RefreshPlayback(playback);
        }

        private void ShowSeekTarget()
        {
            if (playback == null || !playback.DurationSeconds.HasValue) return;
            double target = playback.DurationSeconds.Value * playbackSeek.Value / playbackSeek.Maximum;
            RefreshV1352SeekTarget(target, playback.DurationSeconds.Value);
            tips.SetToolTip(playbackSeek, I18n.T("Seek to {0}", FormatPlaybackTime(target)));
        }

        private void RefreshPlayback(PlaybackSnapshot snapshot)
        {
            if (snapshot == null || closing || IsDisposed || Disposing) return;
            if (snapshot.Generation < playbackGeneration || (snapshot.Generation == playbackGeneration && snapshot.Sequence < playbackSequence)) return;
            playbackGeneration = snapshot.Generation;
            playbackSequence = snapshot.Sequence;
            if (seeking && (snapshot.Generation != seekingGeneration || snapshot.State == "Stopped" || snapshot.State == "Ended" || snapshot.State == "Failed"))
            { seeking = false; if (playbackSeek.Capture) playbackSeek.Capture = false; }
            playback = snapshot;
            ApplyPlaybackPower(snapshot);
            ObserveDesktopPlayback(snapshot);
            RefreshLyricsDisplayPlayback(snapshot);
            RecordLibraryPlayback(snapshot);
            ObserveExperimentalLyrics(snapshot);
            if (snapshot.State == "Ended" || snapshot.State == "Failed") ReleaseCachedPlaybackForSnapshot(snapshot);
            updatingPlayback = true;
            try
            {
                bool hasDuration = snapshot.DurationSeconds.HasValue && snapshot.DurationSeconds.Value > 0 && !Double.IsNaN(snapshot.DurationSeconds.Value) && !Double.IsInfinity(snapshot.DurationSeconds.Value);
                playbackSeek.Enabled = hasDuration && snapshot.CanSeek;
                if (hasDuration)
                {
                    playbackSeek.SmallChange = (int)Math.Max(1, Math.Min(playbackSeek.Maximum, playbackSeek.Maximum / snapshot.DurationSeconds.Value));
                    playbackSeek.LargeChange = (int)Math.Max(playbackSeek.SmallChange, Math.Min(playbackSeek.Maximum, playbackSeek.Maximum * 10 / snapshot.DurationSeconds.Value));
                }
                double position = Double.IsNaN(snapshot.PositionSeconds) || Double.IsInfinity(snapshot.PositionSeconds) ? 0 : snapshot.PositionSeconds;
                if (!seeking) playbackSeek.Value = hasDuration ? (int)Math.Max(0, Math.Min(playbackSeek.Maximum, position / snapshot.DurationSeconds.Value * playbackSeek.Maximum)) : 0;
                RefreshV1352Player(snapshot);
                RefreshTrayPlayback();
                RefreshPlaybackFooter(snapshot);
                if (snapshot.State == "Failed" && !openingPreview && !sequentialAutoActive && !busy &&
                    !String.IsNullOrWhiteSpace(snapshot.Error)) SetStatus("Playback failed: {0}", true, snapshot.Error);
                RefreshTrackCoverPlayback(snapshot);
            }
            finally { updatingPlayback = false; }
            ObserveSequentialPlayback(snapshot);
        }

        private static bool IsRoutinePlaybackStatus(string key)
        {
            switch (key)
            {
                case "Opening audio: {0}":
                case "Opening the audio source...":
                case "Refreshing the audio source...":
                case AuditionLoadingStatus:
                case "Buffering":
                case "Audio is playing.":
                case "Playback is paused.":
                case "Playback has ended.":
                case "Playback stopped.":
                    return true;
                default:
                    return false;
            }
        }

        private void RefreshPlaybackFooter(PlaybackSnapshot snapshot)
        {
            if (busy || openingPreview || !IsRoutinePlaybackStatus(statusKey)) return;
            string key;
            switch (snapshot.State)
            {
                case "Buffering": key = "Buffering"; break;
                case "Playing": key = "Audio is playing."; break;
                case "Paused": key = "Playback is paused."; break;
                case "Ended": key = "Playback has ended."; break;
                case "Stopped": key = "Playback stopped."; break;
                default: return;
            }
            if (key != statusKey) SetStatus(key, false);
        }

        private static string FormatPlaybackTime(double seconds)
        {
            if (Double.IsNaN(seconds) || Double.IsInfinity(seconds)) seconds = 0;
            TimeSpan time = TimeSpan.FromSeconds(Math.Max(0, Math.Min(31536000, seconds)));
            return time.TotalHours >= 1 ? ((int)time.TotalHours).ToString() + ":" + time.Minutes.ToString("00") + ":" + time.Seconds.ToString("00") : ((int)time.TotalMinutes).ToString() + ":" + time.Seconds.ToString("00");
        }

        private Task SearchKeywordAsync()
        { return SearchWorkspaceAsync(false); }

        private async Task SearchWorkspaceAsync(bool refresh)
        {
            if (busy || closing) return;
            string query = keyword.Text.Trim();
            if (query.Length == 0)
            {
                SetWorkspaceStatus("Search", searchSource.SelectedIndex == 2 ? "Paste a public audio URL." : "Enter an artist, song title, or part of a title.", false);
                keyword.Focus(); return;
            }
            if (SettingsPageVisible || libraryPage != "Search")
            {
                ShowLibraryPage("Search");
                if (SettingsPageVisible || libraryPage != "Search") return;
            }
            if (transferPage == "Search") transferPage = null;
            PauseAudioPrefetch();
            if (searchSource.SelectedIndex == 1)
            {
                await SearchYouTubeResultsAsync(query, false);
                return;
            }
            if (searchSource.SelectedIndex == 2)
            {
                try
                {
                    Uri address;
                    if (!Uri.TryCreate(query, UriKind.Absolute, out address) || (address.Scheme != "http" && address.Scheme != "https") || !String.IsNullOrEmpty(address.UserInfo))
                        throw new ArgumentException(I18n.T("Enter a valid public HTTP or HTTPS audio link without embedded credentials."));
                    string title = Uri.UnescapeDataString(Path.GetFileNameWithoutExtension(address.AbsolutePath));
                    if (String.IsNullOrWhiteSpace(title)) title = address.Host;
                    MusicItem item = AudioSources.CreateDirectItem(query, title, "");
                    AppendSearchRows(new[] { item });
                    hasSearchResult = true; searchComplete = true; searchCancelled = false;
                    gequhaiRetryQuery = null;
                    searchError = null; searchCached = false; pagesVisited = pagesDiscovered = 1;
                    notice.Text = "";
                    SetStatus("Ready", false);
                    UpdateActions(); QueueAudioPrefetch();
                }
                catch (Exception error) { SetStatus("Operation failed: {0}", true, error.Message); }
                finally { ResumeAudioPrefetch(); }
                return;
            }
            int generation = ++searchGeneration;
            collecting = true;
            searchComplete = searchCancelled = false;
            searchError = null;
            searchCached = false; searchUpdatedUtc = null;
            pagesVisited = 0; pagesDiscovered = 1;
            ClearSearchRows();
            UpdateSearchNotice();
            Action<SearchProgress> onProgress = delegate(SearchProgress progress)
            {
                QueueSearchProgress(progress, generation);
            };
            service.SearchProgressChanged += onProgress;
            try
            {
                await RunOperationAsync("Searching all result pages for \"{0}\"...", async delegate(CancellationToken token)
                {
                    browserUsed = true;
                    SearchResult found = await service.SearchAsync(query, background, refresh, token);
                    if (generation == searchGeneration) ApplySearchResult(found);
                }, false, query);
            }
            finally
            {
                service.SearchProgressChanged -= onProgress;
                collecting = false;
                UpdateSearchNotice();
                UpdateActions();
            }
        }

        private void RefreshSourceChoices()
        {
            int selected = searchSource.SelectedIndex < 0 ? 0 : searchSource.SelectedIndex;
            bool wasLoading = loading; loading = true;
            try
            {
                searchSource.Items.Clear();
                searchSource.Items.AddRange(new object[] { "gequhai", "YouTube", I18n.T("Audio link") });
                searchSource.SelectedIndex = Math.Max(0, Math.Min(2, selected));
            }
            finally { loading = wasLoading; }
        }

        private void UpdateSourceUi()
        {
            string caption = searchSource.SelectedIndex == 2 ? "Add audio link" : "Search";
            Bind(search, caption);
            search.AccessibleName = search.Text;
            tips.SetToolTip(search, search.AccessibleName);
            searchSource.AccessibleName = I18n.T("Music source");
            tips.SetToolTip(searchSource, searchSource.AccessibleName);
            keyword.AccessibleName = I18n.T(searchSource.SelectedIndex == 2 ? "Public audio URL" : "Artist or song title");
            ResizeSourceChoice();
            UpdateSearchCue();
            if (searchSource.SelectedIndex != 0)
            {
                notice.Tag = "muted"; notice.ForeColor = palette.Muted;
                if (searchSource.SelectedIndex == 1) UpdateYouTubeSearchNotice();
                else notice.Text = "";
            }
            else if (hasSearchResult) UpdateSearchNotice();
            else notice.Text = "";
            UpdateActions();
        }

        private void ResizeSourceChoice()
        {
            SizeChoice(searchSource, DesignPixels(105));
            SizeSearchRow();
        }

        private void SizeSearchRow()
        {
            Control field = search.Parent;
            if (field == null) return;
            field.Margin = new Padding(0, 0, DesignPixels(9), 0);
            int height = Math.Max(DesignPixels(32), Math.Max(searchSource.Height, keyword.PreferredHeight + DesignPixels(6)));
            if (searchRow.RowStyles[0].Height != height) searchRow.RowStyles[0].Height = height;
            int sourceTop = (height - searchSource.Height) / 2;
            if (searchSource.Margin.Top != sourceTop) searchSource.Margin = new Padding(0, sourceTop, 0, 0);
            RefreshWorkspaceTopBar();
        }

        private void SizeChoice(ComboBox choice, int minimumWidth)
        {
            int textWidth = 0;
            foreach (object item in choice.Items)
                textWidth = Math.Max(textWidth, TextRenderer.MeasureText(Convert.ToString(item), choice.Font).Width);
            int arrowWidth = Math.Max(SystemInformation.VerticalScrollBarWidth, DesignPixels(18));
            choice.Width = Math.Max(minimumWidth, textWidth + arrowWidth + DesignPixels(17));
            choice.DropDownWidth = choice.Width;
        }

        private void WarmBrowserAfterTyping()
        {
            if (busy || closing || searchSource.SelectedIndex != 0 || !background || keyword.ReadOnly || browserWarmTask != null) return;
            browserWarmCancellation = new CancellationTokenSource();
            CancellationToken token = browserWarmCancellation.Token;
            browserWarmTask = Task.Run(async delegate
            {
                try { await service.WarmBrowserAsync(token).ConfigureAwait(false); }
                catch (OperationCanceledException) { }
                catch (Exception) { /* A normal Search remains available if optional warm-up fails. */ }
            });
        }

        private void CancelBrowserWarmUp()
        {
            if (browserWarmCancellation != null) try { browserWarmCancellation.Cancel(); } catch (ObjectDisposedException) { }
        }

        private static string ItemKey(MusicItem item)
        {
            if (item != null && item.ProviderId == "local") return LibraryStore.KeyFor(item);
            if (AudioSources.IsDirect(item) || AudioSources.IsYouTube(item))
                try { return AudioSources.Identity(item).CanonicalKey; } catch (ArgumentException) { }
            return String.IsNullOrWhiteSpace(item.SourcePage) ? (item.Title ?? "") + "\0" + (item.Artist ?? "") : item.SourcePage.Trim().TrimEnd('/');
        }

        private void QueueSearchProgress(SearchProgress progress, int generation)
        {
            if (progress == null || generation != Volatile.Read(ref searchGeneration) || closing || IsDisposed || Disposing) return;
            lock (searchUiSync)
            {
                if (generation != Volatile.Read(ref searchGeneration)) return;
                pendingSearchProgress = progress; pendingSearchGeneration = generation;
                if (searchProgressQueued) return;
                searchProgressQueued = true;
            }
            Ui(delegate
            {
                SearchProgress latest; int latestGeneration;
                lock (searchUiSync)
                {
                    latest = pendingSearchProgress; latestGeneration = pendingSearchGeneration;
                    pendingSearchProgress = null; searchProgressQueued = false;
                }
                if (collecting && latestGeneration == searchGeneration) ApplySearchProgress(latest);
            });
        }

        private void ClearSearchRows()
        {
            CancelSearchArtwork();
            appending = true;
            try { items.Clear(); itemIndices.Clear(); }
            finally { appending = false; }
            hasSearchResult = false;
            gequhaiRetryQuery = null;
            UpdateSelection();
        }

        private void AppendSearchRows(IEnumerable<MusicItem> incoming)
        {
            if (incoming == null || IsDisposed || Disposing) return;
            int top = -1, horizontal = 0;
            try { if (results.RowCount > 0) top = results.FirstDisplayedScrollingRowIndex; horizontal = results.HorizontalScrollingOffset; } catch (InvalidOperationException) { }
            appending = true;
            results.BeginRowsUpdate();
            try
            {
                foreach (MusicItem item in incoming)
                {
                    if (item == null) continue;
                    string key = ItemKey(item);
                    if (itemIndices.ContainsKey(key)) continue;
                    item.Selected = false;
                    itemIndices.Add(key, items.Count);
                    items.Add(item);
                }
            }
            finally
            {
                appending = false;
                if (top >= 0 && top < results.RowCount)
                    try { results.FirstDisplayedScrollingRowIndex = top; results.HorizontalScrollingOffset = horizontal; } catch (InvalidOperationException) { } catch (ArgumentOutOfRangeException) { }
                results.EndRowsUpdate();
            }
            UpdateSelection();
        }

        private void ApplySearchProgress(SearchProgress progress)
        {
            if (progress == null || !collecting || closing) return;
            hasSearchResult = true;
            pagesVisited = Math.Max(pagesVisited, progress.PagesVisited);
            pagesDiscovered = Math.Max(pagesVisited, Math.Max(pagesDiscovered, progress.PagesDiscovered));
            searchComplete = progress.IsComplete;
            searchCached = progress.IsCached; searchUpdatedUtc = progress.LastUpdatedUtc;
            AppendSearchRows(progress.Items);
            UpdateSearchNotice();
            SetWorkspaceStatus("Search", searchComplete ? "All pages collected: {0} songs from {1} pages." : "Collecting result pages: {0} songs, {1}/{2} pages.", false, items.Count, pagesVisited, pagesDiscovered);
        }

        private void ApplySearchResult(SearchResult result)
        {
            if (result == null) throw new InvalidOperationException(I18n.T("The website returned no readable search results. Try again later."));
            if (!collecting) ClearSearchRows();
            hasSearchResult = true;
            pagesVisited = result.PagesVisited;
            pagesDiscovered = Math.Max(result.PagesVisited, result.PagesDiscovered);
            searchComplete = result.IsComplete;
            searchCancelled = result.Cancelled;
            searchError = result.Error;
            gequhaiRetryQuery = searchComplete || searchCancelled ? null : result.QueryUsed;
            searchCached = result.IsCached; searchUpdatedUtc = result.LastUpdatedUtc;
            AppendSearchRows(result.Items);
            UpdateSearchNotice();
            if (searchComplete) SetWorkspaceStatus("Search", "All pages collected: {0} songs from {1} pages.", false, items.Count, pagesVisited);
            else if (searchCancelled) SetWorkspaceStatus("Search", "Search cancelled: {0} songs from {1}/{2} pages are available.", false, items.Count, pagesVisited, pagesDiscovered);
            else if (result.IsCached) SetWorkspaceStatus("Search", "Online search failed. Showing {0} previously saved songs.", false, items.Count);
            else if (items.Count > 0) SetWorkspaceStatus("Search", "Ready", false);
            else SetWorkspaceStatus("Search", "Search failed: {0}", true, String.IsNullOrWhiteSpace(searchError)
                ? I18n.T("The website returned no readable search results. Try again later.") : searchError);
            SaveSettings();
            if (!result.IsCached || result.IsComplete) QueueAudioPrefetch();
        }

        private void UpdateSearchNotice()
        {
            if (searchSource.SelectedIndex == 1)
            { UpdateYouTubeSearchNotice(); return; }
            if (searchSource.SelectedIndex == 2 || !hasSearchResult || collecting || searchCancelled ||
                (searchComplete ? items.Count > 0 : items.Count == 0 || gequhaiRetryQuery == null))
            { notice.Text = ""; tips.SetToolTip(notice, ""); return; }
            notice.Tag = "muted";
            notice.ForeColor = palette.Muted;
            notice.Text = searchComplete
                ? I18n.T("No songs found. Try an artist or a shorter part of the title.")
                : I18n.T("Showing {0} songs. Search did not finish.", items.Count);
            if (searchCached)
            {
                DateTimeOffset observed;
                string date = DateTimeOffset.TryParse(searchUpdatedUtc, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out observed) ? ReleaseHistory.FormatDate(observed.ToLocalTime().ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)) : I18n.T("Earlier search");
                notice.Text = searchComplete ? I18n.T("Cached result read on {0}. {1}", date, notice.Text) :
                    I18n.T("Showing results saved on {0}. Press Ctrl+R to retry the online search.", date);
            }
            tips.SetToolTip(notice, notice.Text + (String.IsNullOrWhiteSpace(searchError) ? "" : Environment.NewLine + searchError));
        }

        private async Task DownloadSelectedAsync()
        {
            if (busy || closing) return;
            results.EndEdit();
            List<MusicItem> chosen = DisplayedItems.Where(x => x.Selected).ToList();
            if (chosen.Count == 0) { SetStatus("Select songs first, or click Download on a song row.", false); return; }
            await DownloadItemsAsync(chosen);
        }

        private async Task DownloadItemsAsync(IList<MusicItem> chosen)
        {
            if (busy || closing || chosen == null || chosen.Count == 0) return;
            pendingDownloads.Clear(); pendingDownloads.AddRange(chosen);
            if (libraryPage == "Active") ReloadLibraryRows();
            else RefreshLocalLibraryTabCaptions();
            string destination = outputDir;
            await RunOperationAsync("Downloading {0} song(s)...", async delegate(CancellationToken token)
            {
                if (chosen.Any(AudioSources.IsGequhai))
                {
                    browserUsed = true;
                    if (service.IsBackground != background) await service.SetBrowserVisibleAsync(!background, token);
                }
                await service.DownloadAsync(chosen, destination, token);
                token.ThrowIfCancellationRequested();
                // The final UI progress callback may still be queued when the batch finishes.
                MusicItem final = chosen[chosen.Count - 1];
                RefreshProgress(new MusicProgress { Title = final.Title, Index = chosen.Count, Count = chosen.Count, Stage = final.State });
                int complete = chosen.Count(x => x.State == "Completed");
                downloadHadFailures = complete != chosen.Count;
                SetWorkspaceStatus("Search", "Download finished: {0}/{1} saved. See each song's status.", false, complete, chosen.Count);
            }, true, chosen.Count);
        }

        private async Task RetryFailedAsync()
        {
            if (busy || closing) return;
            List<MusicItem> failed = DisplayedItems.Where(IsRetryable).ToList();
            if (failed.Count == 0) { SetStatus("There are no failed songs to retry.", false); return; }
            await DownloadItemsAsync(failed);
        }

        private async Task RetryHistoryAsync(IList<DownloadRecord> chosen)
        {
            if (busy || closing || chosen == null || chosen.Count == 0) return;
            var retried = new List<MusicItem>();
            var sources = new HashSet<string>(StringComparer.Ordinal);
            foreach (DownloadRecord record in chosen)
            {
                string source = DownloadHistoryForm.RetrySource(record);
                if (source == null || !sources.Add(source)) continue;
                retried.Add(new MusicItem { Title = record.Title, Artist = record.Artist, SourcePage = source });
            }
            await DownloadItemsAsync(retried);
        }

        private static bool IsRetryable(MusicItem item)
        { return item != null && (item.State == "Failed" || item.State == "Action required"); }

        private Task RunOperationAsync(string initialStatus, Func<CancellationToken, Task> operation, bool isDownload = false, params object[] initialValues)
        {
            return RunWorkspaceOperationAsync(isDownload || collecting ? "Search" : libraryPage,
                initialStatus, operation, isDownload, initialValues);
        }

        private async Task RunWorkspaceOperationAsync(string page, string initialStatus, Func<CancellationToken, Task> operation,
            bool isDownload, params object[] initialValues)
        {
            if (busy || closing) return;
            long diagnosticStart = StartDiagnosticTiming();
            DiagnosticArea diagnosticArea = isDownload ? DiagnosticArea.Download : collecting ? DiagnosticArea.Search :
                initialStatus == "Opening website verification..." || initialStatus == "Switching to background..." ? DiagnosticArea.Browser : DiagnosticArea.Library;
            PauseAudioPrefetch();
            busy = true;
            downloading = isDownload;
            downloadHadFailures = false;
            lastProgress = null;
            cancellation = new CancellationTokenSource();
            transferPage = page;
            transferProgress.Value = 0;
            transferProgress.Style = ProgressBarStyle.Marquee;
            if (isDownload) SetTransfer("Preparing download..."); else SetTransfer(initialStatus, initialValues);
            SetWorkspaceStatus(page, initialStatus, false, initialValues);
            UpdateActions();
            SaveSettings();
            try
            {
                activeTask = operation(cancellation.Token);
                await activeTask;
                bool partial = isDownload && downloadHadFailures ||
                    diagnosticArea == DiagnosticArea.Search && searchError != null;
                FinishDiagnostic(diagnosticArea, cancellation.IsCancellationRequested ? DiagnosticOutcome.Cancelled :
                    partial ? DiagnosticOutcome.Partial : DiagnosticOutcome.Completed, diagnosticStart);
            }
            catch (OperationCanceledException)
            {
                FinishDiagnostic(diagnosticArea, DiagnosticOutcome.Cancelled, diagnosticStart);
                if (!closing)
                {
                    if (collecting) { searchCancelled = true; searchComplete = false; SetWorkspaceStatus(page, "Search cancelled: {0} songs from {1}/{2} pages are available.", false, items.Count, pagesVisited, pagesDiscovered); }
                    else SetWorkspaceStatus(page, openingPreview ? "Online preview was cancelled." : "The operation was cancelled. Downloaded files are kept.", false);
                }
                transferProgress.Style = ProgressBarStyle.Continuous;
                transferProgress.Value = 0;
                SetTransfer("Cancelled. Downloaded files are kept.");
            }
            catch (Exception ex)
            {
                FinishDiagnostic(diagnosticArea, DiagnosticOutcome.Failed, diagnosticStart, ex);
                if (!closing) SetWorkspaceStatus(page, "Operation failed: {0}", true, ex.Message);
                transferProgress.Style = ProgressBarStyle.Continuous;
                transferProgress.Value = 0;
                SetTransfer("The operation did not finish. Check the error and retry.");
                AppendHistory(I18n.T("Operation failed: {0}", ex.Message));
            }
            finally
            {
                activeTask = null;
                if (cancellation != null) { cancellation.Dispose(); cancellation = null; }
                busy = false;
                ResumeAudioPrefetch();
                downloading = false;
                if (!isDownload) transferPage = null;
                else
                {
                    if (transferProgress.Style == ProgressBarStyle.Marquee) transferProgress.Style = ProgressBarStyle.Continuous;
                    pendingDownloads.Clear();
                    if (libraryPage == "Active") ReloadLibraryRows();
                    else RefreshLocalLibraryTabCaptions();
                }
                UpdateActions();
                if (libraryPage == "Search") QueueViewportArtwork();
                if (historyWindow != null && !historyWindow.IsDisposed) historyWindow.RefreshRecords();
                SaveSettings();
            }
        }

        private void CancelOperation()
        {
            if (cancellation == null || cancellation.IsCancellationRequested) return;
            cancellation.Cancel();
            SetWorkspaceStatus(transferPage, "Cancelling, please wait...", false);
            SetTransfer("Cancelling...");
            UpdateActions();
        }

        private void RefreshItem(MusicItem item)
        {
            int index;
            if (itemIndices.TryGetValue(ItemKey(item), out index) && index >= 0 && index < items.Count)
            {
                if (!Object.ReferenceEquals(items[index], item)) { item.Selected = items[index].Selected; items[index] = item; }
                else items.ResetItem(index);
            }
            if (item.State == "Completed" || item.State == "Failed" || item.State == "Cancelled" || item.State == "Action required")
                pendingDownloads.Remove(item);
            OnLibraryItemChanged(item);
            UpdateSelection();
        }

        private void RefreshProgress(MusicProgress progress)
        {
            if (!busy || !downloading || closing || cancellation == null || cancellation.IsCancellationRequested || progress == null) return;
            if (lastProgress != null && (lastProgress.Index > progress.Index ||
                lastProgress.Index == progress.Index && (lastProgress.Stage == "Completed" || lastProgress.Stage == "Failed" ||
                lastProgress.Stage == "Action required" || lastProgress.Stage == "Cancelled"))) return;
            bool firstStage = lastProgress == null;
            lastProgress = progress;
            if (firstStage) SetWorkspaceStatus("Search", "Ready", false);
            object batch = progress.Count > 0 ? I18n.K("Song {0}/{1} · ", progress.Index, progress.Count) : (object)"";

            if (progress.Stage == "Downloading")
            {
                SetTransferBar(progress.ReceivedBytes, progress.TotalBytes);
                string speed = progress.BytesPerSecond > 0 && !Double.IsInfinity(progress.BytesPerSecond)
                    ? " · " + FormatBytes((long)progress.BytesPerSecond) + "/s" : "";
                SetTransfer("{0}{1} · {2} · {3} / {4}{5}", batch, progress.Title, I18n.K("Downloading"),
                    TransferReceivedSize(progress.ReceivedBytes, progress.TotalBytes),
                    TransferTotalSize(progress.ReceivedBytes, progress.TotalBytes), speed);
                return;
            }

            bool failed = progress.Stage == "Failed" || progress.Stage == "Action required";
            bool completed = progress.Stage == "Completed";
            transferProgress.Style = failed || completed || progress.Stage == "Cancelled"
                ? ProgressBarStyle.Continuous : ProgressBarStyle.Marquee;
            transferProgress.Value = completed ? 100 : 0;
            if (completed) SetTransfer("{0} · Verified and saved · 100%", progress.Title);
            else if (failed) SetTransfer("{0} · {1}; you can retry", progress.Title, I18n.K(progress.Stage));
            else SetTransfer("{0}{1} · {2}", batch, progress.Title, I18n.K(progress.Stage));
        }

        private void SetTransferBar(long received, long total)
        {
            transferProgress.Style = total > 0 ? ProgressBarStyle.Continuous : ProgressBarStyle.Marquee;
            transferProgress.Value = total > 0 ? (int)Math.Min(99, Math.Max(0, Math.Floor(100.0 * received / total))) : 0;
        }

        private static string TransferReceivedSize(long received, long total)
        { return FormatTransferBytes(received, Math.Max(received, total) >= 1048576L); }

        private static object TransferTotalSize(long received, long total)
        { return total > 0 ? (object)FormatTransferBytes(total, Math.Max(received, total) >= 1048576L) : I18n.K("Total unknown"); }

        private static string FormatTransferBytes(long bytes, bool megabytes)
        { return megabytes ? (bytes / 1048576d).ToString("0.00") + " MB" : (bytes / 1024d).ToString("0.0") + " KB"; }

        private static string FormatBytes(long bytes)
        {
            if (bytes >= 1024L * 1024 * 1024) return (bytes / (1024d * 1024 * 1024)).ToString("0.00") + " GB";
            if (bytes >= 1024L * 1024) return (bytes / (1024d * 1024)).ToString("0.00") + " MB";
            if (bytes >= 1024) return (bytes / 1024d).ToString("0.0") + " KB";
            return Math.Max(0, bytes).ToString() + " B";
        }

        private void SetAllSelected(bool selected)
        {
            if ((busy && !collecting) || closing) return;
            if (selected && IsSavedMediaPage && !localBatchSelection) SetLocalBatchSelection(true);
            foreach (MusicItem item in DisplayedItems) item.Selected = selected;
            results.InvalidateColumn(results.Columns["Selected"].Index);
            UpdateSelection();
        }

        private void UpdateSelection()
        {
            selection.Text = I18n.T("{0} song(s) · {1} selected", DisplayedItems.Count, DisplayedItems.Count(x => x.Selected));
            UpdateActions();
        }

        private void UpdateActions()
        {
            bool idle = !busy && !closing;
            var settingsFormat = FindSettingsControl<ComboBox>("SettingsDownloadFormat");
            if (settingsFormat != null) settingsFormat.Enabled = idle;
            RefreshMp3EditorControls();
            searchSource.Enabled = idle;
            search.Enabled = idle;
            refreshSearchMenu.Enabled = idle;
            retryGequhaiSearch.Visible = CanRetryGequhaiSearch();
            retryGequhaiSearch.Enabled = idle;
            keyword.ReadOnly = !idle;
            chooseDirectoryMenu.Enabled = idle;
            downloadMenu.Enabled = idle && libraryPage != "Recycle" && DisplayedItems.Any(x => x.Selected);
            results.Columns["ProgressText"].Visible = libraryPage == "Active" || libraryPage == "Search" && downloading;
            cancel.Enabled = busy && !closing && cancellation != null && !cancellation.IsCancellationRequested;
            bool hasFailures = libraryPage != "Recycle" && DisplayedItems.Any(IsRetryable);
            retryFailed.Visible = hasFailures && libraryPage != "Search";
            retryFailed.Enabled = retryMenu.Enabled = idle && hasFailures;
            browserMenu.Enabled = backgroundMenu.Enabled = idle;
            bool canSelect = !closing && (!busy || collecting);
            selectAllMenu.Enabled = unselectMenu.Enabled = canSelect && DisplayedItems.Count > 0;
            results.Columns["Selected"].ReadOnly = !canSelect;
            UpdateLibraryActions(idle);
            RefreshWorkspaceCommands();
            if (historyWindow != null && !historyWindow.IsDisposed) historyWindow.SetOperationBusy(!idle);
            if (playback != null) RefreshPlayback(playback);
        }

        private void OpenOutputDirectory()
        {
            try { Directory.CreateDirectory(outputDir); Process.Start(new ProcessStartInfo(outputDir) { UseShellExecute = true }); }
            catch (Exception ex) { SetStatus("Cannot open folder: {0}", true, ex.Message); }
        }

        private void LocateFile(string path)
        {
            if (String.IsNullOrWhiteSpace(path) || !File.Exists(path)) return;
            try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true }); }
            catch (Exception ex) { SetStatus("Cannot locate file: {0}", true, ex.Message); }
        }

        private void SetStatus(string key, bool error, params object[] values)
        { SetWorkspaceStatus(libraryPage, key, error, values); }

        private void SetWorkspaceStatus(string page, string key, bool error, params object[] values)
        {
            workspaceStatuses[page] = new WorkspaceStatus { Key = key, Error = error, Values = values };
            if (page == libraryPage && !SettingsPageVisible) RefreshWorkspaceCommands();
        }

        private bool RefreshWorkspaceFeedback()
        {
            bool settingsVisible = SettingsPageVisible;
            bool transferVisible = !settingsVisible && transferPage == libraryPage;
            progressHost.Visible = transferVisible;
            bool cancelVisible = !settingsVisible && busy && (transferVisible || downloading && libraryPage == "Active");
            cancel.Visible = cancelVisible;
            notice.Visible = !settingsVisible && libraryPage == "Search" && !String.IsNullOrWhiteSpace(notice.Text);
            WorkspaceStatus current;
            workspaceStatuses.TryGetValue(libraryPage, out current);
            string key = current == null ? "Ready" : current.Key;
            statusKey = key;
            bool error = current != null && current.Error;
            string text = current == null ? "" : I18n.T(key, current.Values);
            status.Text = text.Length > 260 ? text.Substring(0, 257) + "…" : text;
            status.ForeColor = error ? Amber : key == AuditionLoadingStatus ? Muted : Green;
            status.Tag = error ? "statusError" : key == AuditionLoadingStatus ? "muted" : "status";
            status.Visible = !settingsVisible && (error || (key != "Ready" && (!IsRoutinePlaybackStatus(key) || key == AuditionLoadingStatus) &&
                text != notice.Text && (!transferVisible || key != transferKey) &&
                key != "Collecting result pages: {0} songs, {1}/{2} pages." &&
                key != "All pages collected: {0} songs from {1} pages." &&
                key != "YouTube: {0} results. Choose Play or Download."));
            tips.SetToolTip(status, text);
            return transferVisible || cancelVisible;
        }

        private void SetTransfer(string key, params object[] values)
        {
            transferKey = key;
            transferValues = values;
            transferText.Text = I18n.T(key, values);
            tips.SetToolTip(transferText, transferText.Text);
        }

        private void AppendHistory(string text)
        {
            string line = "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + text + Environment.NewLine;
            history.Append(line);
            if (history.Length > 200000) history.Remove(0, history.Length - 150000);
            try { File.AppendAllText(Path.Combine(dataDir, "ui.log"), line, Encoding.UTF8); } catch { }
        }

        private void ShowHistory()
        {
            if (closing) return;
            if (historyWindow == null || historyWindow.IsDisposed)
            {
                historyWindow = new DownloadHistoryForm(service.GetDownloadHistory, RetryHistoryAsync,
                    () => service.DownloadHistoryWarning, Icon, readingPoints, palette);
                historyWindow.SetOperationBusy(busy);
                historyWindow.Show(this);
            }
            else
            {
                historyWindow.RefreshRecords();
                if (historyWindow.WindowState == FormWindowState.Minimized)
                    historyWindow.WindowState = FormWindowState.Normal;
                historyWindow.Activate();
            }
        }

        private string AboutInformation() { return ReleaseHistory.Render(); }

        private void ShowTextWindow(string title, string text, bool about)
        {
            using (Form dialog = CreateTextWindow(title, text, about)) dialog.ShowDialog(this);
        }

        private Form CreateTextWindow(string title, string text, bool about)
        {
            Form dialog = new Form { Text = I18n.T(title) + " · " + I18n.T("YRT Music"), StartPosition = FormStartPosition.CenterParent, Font = new Font("Microsoft YaHei UI", readingPoints, GraphicsUnit.Point), AutoScaleMode = AutoScaleMode.None, BackColor = palette.Surface, MinimizeBox = true, MaximizeBox = true, ShowInTaskbar = false, Padding = new Padding(16), Icon = Icon == null ? null : (Icon)Icon.Clone() };
            Rectangle area = Screen.FromControl(this).WorkingArea;
            dialog.Size = new Size(Math.Min(area.Width - 80, Font.Height * 39), Math.Min(area.Height - 80, Font.Height * 25));
            dialog.MinimumSize = new Size(Math.Min(760, area.Width - 40), Math.Min(520, area.Height - 40));
            TextBox textBox = new TextBox { Name = about ? "AboutInformation" : "InformationText", Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, WordWrap = true, ScrollBars = ScrollBars.Vertical, BorderStyle = BorderStyle.None, BackColor = Color.White, Text = text };
            dialog.Controls.Add(textBox);
            palette.Apply(dialog);
            dialog.Shown += delegate { textBox.SelectionStart = 0; textBox.SelectionLength = 0; };
            return dialog;
        }

        private void LoadSettings(bool useSavedOutput)
        {
            loading = true;
            try
            {
                string file = Path.Combine(dataDir, "settings.json");
                if (!File.Exists(file)) file = Path.Combine(dataDir, "设置.json");
                if (File.Exists(file))
                {
                    SavedSettings saved = new JavaScriptSerializer().Deserialize<SavedSettings>(File.ReadAllText(file, Encoding.UTF8));
                    if (saved != null)
                    {
                        if (saved.ReadingPoints == 12 || saved.ReadingPoints == 14 || saved.ReadingPoints == 16) readingPoints = saved.ReadingPoints;
                        keyword.Text = saved.Keyword ?? "";
                        background = true; // Browser visibility always requires an explicit action in this session.
                        service.YouTubeDownloadFormat = saved.YouTubeDownloadFormat == "original" ? "original" : "mp3";
                        playbackVolume.Value = Math.Max(0, Math.Min(100, saved.Volume));
                        RestorePlaybackMode(saved.PlaybackMode);
                        sidebarCollapsed = saved.SidebarCollapsed;
                        minimizeOnClose = saved.MinimizeOnClose;
                        desktop = saved.Desktop ?? new DesktopPreferences();
                        WebMediaAcceleration.UseSoftwareRendering = desktop.DisableWebMediaHardwareAcceleration;
                        player.SetNativeBufferingTargetMs(desktop.NativeBufferingMs);
                        player.SetNativeBalance(desktop.NativeBalance);
                        service.DownloadMp3Encoding = saved.RestoreMp3Encoding();
                        service.DownloadFiles = saved.RestoreDownloadFiles();
                        diagnosticsRequested = saved.DiagnosticsEnabled;
                        betaDiagnosticsRequested = saved.BetaDiagnosticsEnabled;
                        if (!String.IsNullOrWhiteSpace(saved.LyricsDownloadFolder) && Path.IsPathRooted(saved.LyricsDownloadFolder))
                            LyricsDownloadFolder = Path.GetFullPath(saved.LyricsDownloadFolder);
                        selectedCacheDirectory = saved.CacheDirectory;
                        cachePrefetchMode = NormalizeCachePrefetchMode(saved.CachePrefetchMode);
                        service.DownloadFormat = NormalizeDownloadFormat(saved.YouTubeDownloadFormat);
                        cacheRetentionDays = new[] { 0, 30, 60, 90 }.Contains(saved.CacheRetentionDays) ? saved.CacheRetentionDays : 30;
                        cacheLimitBytes = saved.CacheLimitBytes >= 0 ? saved.CacheLimitBytes : 5L * 1024 * 1024 * 1024;
                        if (new[] { "en", "zh-CN", "zh-TW" }.Contains(saved.Language)) I18n.Language = saved.Language;
                        if (new[] { "System", "Light", "Dark", "Custom" }.Contains(saved.ThemeMode)) themeMode = saved.ThemeMode;
                        if (!String.IsNullOrWhiteSpace(saved.CustomBackground)) customBackground = saved.CustomBackground;
                        if (!String.IsNullOrWhiteSpace(saved.CustomAccent)) customAccent = saved.CustomAccent;
                        if (useSavedOutput && !String.IsNullOrWhiteSpace(saved.OutputDirectory) && Path.IsPathRooted(saved.OutputDirectory)) outputDir = Path.GetFullPath(saved.OutputDirectory);
                    }
                }
                string record = Path.Combine(dataDir, "ui.log");
                if (!File.Exists(record)) record = Path.Combine(dataDir, "界面记录.txt");
                if (File.Exists(record)) { string prior = File.ReadAllText(record, Encoding.UTF8); history.Append(prior.Length > 150000 ? prior.Substring(prior.Length - 150000) : prior); }
            }
            catch (Exception ex) { AppendHistory(I18n.T("Could not read previous settings: {0}", ex.Message)); }
            backgroundMenu.Checked = background;
            loading = false;
        }

        private bool SaveSettings()
        {
            if (loading) return false;
            settingsSaveTimer.Stop();
            try
            {
                SavedSettings saved = new SavedSettings { ReadingPoints = readingPoints, OutputDirectory = outputDir, Keyword = SearchKeywordForSettings(), Background = true, ThemeMode = themeMode, CustomBackground = customBackground, CustomAccent = customAccent, Language = I18n.Language, Volume = playbackVolume.Value, PlaybackMode = playbackMode.ToString(), CacheRetentionDays = cacheRetentionDays, CacheLimitBytes = cacheLimitBytes, CacheDirectory = selectedCacheDirectory, CachePrefetchMode = NormalizeCachePrefetchMode(cachePrefetchMode), YouTubeDownloadFormat = AudioFormats.Name(AudioFormats.Parse(service.DownloadFormat)) };
                saved.SidebarCollapsed = sidebarCollapsed;
                saved.MinimizeOnClose = minimizeOnClose;
                saved.Desktop = desktop;
                saved.CaptureMp3Encoding(service.DownloadMp3Encoding);
                saved.CaptureDownloadFiles(service.DownloadFiles);
                saved.LyricsDownloadFolder = lyricsDownloadFolder;
                saved.DiagnosticsEnabled = diagnosticsRequested;
                saved.BetaDiagnosticsEnabled = betaDiagnosticsRequested;
                string target = Path.Combine(dataDir, "settings.json");
                string temporary = target + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    File.WriteAllText(temporary, new JavaScriptSerializer().Serialize(saved), Encoding.UTF8);
                    if (File.Exists(target)) File.Replace(temporary, target, null); else File.Move(temporary, target);
                    return true;
                }
                finally { if (File.Exists(temporary)) try { File.Delete(temporary); } catch (IOException) { } }
            }
            catch { return false; }
        }

        private string SearchKeywordForSettings()
        {
            if (searchSource.SelectedIndex == 2) return "";
            Uri address;
            if (Uri.TryCreate(keyword.Text.Trim(), UriKind.Absolute, out address) && (address.Scheme == "http" || address.Scheme == "https")) return "";
            return keyword.Text;
        }

        private void ScheduleSettingsSave()
        {
            if (loading || closing || IsDisposed || Disposing) return;
            settingsSaveTimer.Stop(); settingsSaveTimer.Start();
        }

        private async void HandleFormClosing(object sender, FormClosingEventArgs e)
        {
            if (TryCloseToTray(e)) return;
            CancelHomeRequest();
            CancelExperimentalLyrics();
            InvalidateSequentialPlayback(false);
            CancelPlaybackOpening();
            CancelBrowserWarmUp();
            if (finalClose || !busy) return;
            e.Cancel = true;
            if (closeWaiting) return;
            closeWaiting = true;
            closing = true;
            SaveSettings();
            SetStatus("Cancelling the current operation before exit. Please wait...", false);
            UpdateActions();
            Task wait = activeTask;
            if (cancellation != null) cancellation.Cancel();
            try { if (wait != null) await wait; } catch { }
            finalClose = true;
            if (!IsDisposed) Close();
        }

        private void Ui(Action action)
        {
            if (IsDisposed || Disposing || !IsHandleCreated) return;
            if (!InvokeRequired) { action(); return; }
            try { BeginInvoke(action); } catch (InvalidOperationException) { }
        }

        private Font WorkspaceFont(int points, FontStyle style = FontStyle.Regular)
        {
            var key = Tuple.Create(points, style);
            Font font;
            if (!workspaceFonts.TryGetValue(key, out font))
            {
                font = new Font("Microsoft YaHei UI", points, style, GraphicsUnit.Point);
                workspaceFonts.Add(key, font);
            }
            return font;
        }

        private void ApplyReadingSize(bool keepLocation)
        {
            Point previous = Location;
            SuspendLayout();
            try
            {
                Font = WorkspaceFont(readingPoints);
                homeView.RefreshAppearance(palette, Font);
                int bodyPoints = Math.Max(10, readingPoints - 3);
                Font body = WorkspaceFont(bodyPoints);
                Font detail = WorkspaceFont(Math.Max(9, readingPoints - 4));
                layout.Font = navigationSurface.Font = playerHost.Font = body;
                brandTitle.Font = WorkspaceFont(readingPoints + 1, FontStyle.Bold);
                brandHint.Font = notice.Font = selection.Font = detail;
                volumeLabel.Font = playbackTime.Font = playerDuration.Font = playerArtist.Font = detail;
                navigationHeading.Font = detail;
                workspaceHeading.Font = workspaceHeadingFont = WorkspaceFont(readingPoints + 9, FontStyle.Bold);
                results.Columns["Title"].DefaultCellStyle.Font = body;
                results.DefaultCellStyle.Font = detail;
                results.ColumnHeadersDefaultCellStyle.Font = detail;
                search.Font = searchSource.Font = keyword.Font = WorkspaceFont(Math.Max(10, readingPoints - 2));
                menu.Font = resultMenu.Font = songAddMenu.Font = body;
                ApplyMenuFont(menu.Items, menu.Font);
                foreach (ToolStripMenuItem item in sizeItems) item.Checked = (int)item.Tag == readingPoints;
                foreach (Button button in buttons)
                {
                    button.Font = body;
                    if (button == recycleButton) continue;
                    button.MinimumSize = button.MaximumSize = Size.Empty;
                    Size text = TextRenderer.MeasureText(button.Text, button.Font);
                    button.Size = new Size(text.Width + Math.Max(36, DesignPixels(20)), text.Height + 20);
                    button.MinimumSize = button.MaximumSize = button.Size;
                }
                ResizeSourceChoice();
                SizeChoice(recycleRetention, 170);
                results.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
                results.ColumnHeadersHeight = Math.Max(DesignPixels(29), detail.Height + DesignPixels(10));
                foreach (DataGridViewColumn column in results.Columns)
                {
                    if (column.Name == "LocalAvailable") continue;
                    if (IsSongActionColumn(column.Name))
                    {
                        if (column.Name == "Download") RefreshSongDownloadWidth();
                        else column.MinimumWidth = column.Width = DesignPixels(38);
                        continue;
                    }
                    int measured = TextRenderer.MeasureText(column.HeaderText, detail).Width + DesignPixels(17);
                    if (column.Name == "State")
                    {
                        Font cellFont = results.DefaultCellStyle.Font ?? Font;
                        foreach (string state in new[] { "Ready", "Not saved", "Completed", "Cancelled", "Failed",
                            "Action required", "Checking source", "Downloading", "Verifying", "Missing file", "Recycled" })
                            measured = Math.Max(measured, TextRenderer.MeasureText(I18n.T(state), cellFont).Width +
                                results.DefaultCellStyle.Padding.Horizontal + 16);
                    }
                    if (column.Name == "Provider")
                        measured = Math.Max(measured, SongColumnTextWidth(column, "gequhai", "YouTube", I18n.T("Audio link"), I18n.T("Local")));
                    if (column.Name == "Duration")
                        measured = Math.Max(measured, SongColumnTextWidth(column, "00:00:00"));
                    if (column.Name == "PlayedDate")
                    {
                        int alternateHeader = Math.Max(TextRenderer.MeasureText(I18n.T("Played on"), detail).Width,
                            TextRenderer.MeasureText(I18n.T("Deleted on"), detail).Width) + DesignPixels(17);
                        Font dateFont = column.DefaultCellStyle.Font ?? results.DefaultCellStyle.Font ?? Font;
                        char widestDigit = "0123456789".OrderByDescending(digit => TextRenderer.MeasureText(digit.ToString(),
                            dateFont, Size.Empty, TextFormatFlags.NoPadding | TextFormatFlags.SingleLine).Width).First();
                        string pair = new string(widestDigit, 2);
                        int dateWidth = Math.Max(alternateHeader, SongColumnTextWidth(column, pair + pair + "-" + pair + "-" + pair));
                        column.MinimumWidth = column.Width = dateWidth;
                        continue;
                    }
                    if (column.Name == "Selected") { column.MinimumWidth = measured + 15; column.Width = measured + 15; }
                    else
                    {
                        int contentFloor = column.Name == "Title" ? body.Height * 5 : detail.Height * 3;
                        column.MinimumWidth = Math.Max(measured, contentFloor);
                    }
                }
                ApplyV1352LayoutMetrics();
                Rectangle area = (IsHandleCreated ? Screen.FromControl(this) : Screen.FromRectangle(Bounds)).WorkingArea;
                Size frame = SizeFromClientSize(Size.Empty);
                MinimumSize = Size.Empty;
                int gridMinimum = results.Columns.Cast<DataGridViewColumn>().Sum(column => column.Visible ? column.MinimumWidth : 0) + 52 + V1352SidebarWidth;
                ClientSize = new Size(Math.Min(area.Width - frame.Width - 24, Math.Max(1120, Math.Max(Font.Height * 45, gridMinimum + Font.Height * 4))), Math.Min(area.Height - frame.Height - 24, Math.Max(780, Font.Height * 30)));
                MinimumSize = new Size(Math.Min(area.Width - 24, Math.Max(960, gridMinimum + frame.Width)), Math.Min(area.Height - 24, Math.Max(640, Font.Height * 17)));
                if (keepLocation) Location = new Point(Math.Max(area.Left, Math.Min(previous.X, area.Right - Width)), Math.Max(area.Top, Math.Min(previous.Y, area.Bottom - Height)));
                if (historyWindow != null && !historyWindow.IsDisposed) historyWindow.ApplyReadingSize(readingPoints);
                transferProgress.Height = Math.Max(12, Font.Height / 3);
                UpdateWrapWidths();
                LayoutLibraryNavigation();
            }
            finally { ResumeLayout(true); }
        }

        private void RefreshSongDownloadWidth()
        {
            DataGridViewColumn column = results.Columns["Download"];
            int width = DesignPixels(38);
            if (libraryPage == "Recycle") width = Math.Max(width, SongColumnTextWidth(column, I18n.T("Restore")) + DesignPixels(14));
            column.MinimumWidth = column.Width = width;
        }

        private int SongColumnTextWidth(DataGridViewColumn column, params string[] values)
        {
            DataGridViewCellStyle style = column.InheritedStyle;
            return values.Max(value => TextRenderer.MeasureText(value, style.Font ?? results.Font, Size.Empty,
                TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width) + style.Padding.Horizontal + DesignPixels(5);
        }

        private static void ApplyMenuFont(ToolStripItemCollection items, Font font)
        {
            foreach (ToolStripItem item in items)
            {
                item.Font = font;
                ToolStripDropDownItem nested = item as ToolStripDropDownItem;
                if (nested != null) ApplyMenuFont(nested.DropDownItems, font);
            }
        }

        private void UpdateWrapWidths()
        {
            if (layout == null) return;
            int width = Math.Max(240, layout.ClientSize.Width - 6);
            notice.MaximumSize = new Size(width, 0);
            status.MaximumSize = new Size(Math.Max(180, width - 12), 0);
            transferText.MaximumSize = new Size(Math.Max(240, width - 30), 0);
            brandHint.MaximumSize = new Size(Math.Max(240, width - brandIcon.Width - 50), 0);
        }

        private Label MakeLabel(string text, bool bold)
        {
            Label label = new Label { AutoSize = true, UseMnemonic = false, Margin = Padding.Empty };
            Bind(label, text);
            return label;
        }

        private static void SetWrap(Label label)
        {
            label.AutoSize = true;
            label.Dock = DockStyle.Top;
            label.UseMnemonic = false;
        }

        private void Bind(Control control, string englishKey)
        {
            controlTexts[control] = englishKey;
            control.Text = I18n.T(englishKey);
        }

        private void BindMenus(ToolStripItemCollection collection)
        {
            foreach (ToolStripItem item in collection)
            {
                if (!languageItems.Contains(item as ToolStripMenuItem) && !String.IsNullOrWhiteSpace(item.Text))
                { menuTexts[item] = item.Text; item.Text = I18n.T(item.Text); }
                ToolStripDropDownItem nested = item as ToolStripDropDownItem;
                if (nested != null) BindMenus(nested.DropDownItems);
            }
        }

        private void ChangeLanguage(string language)
        {
            I18n.Language = language;
            ApplyLanguage();
            SaveSettings();
        }

        private void ApplyLanguage()
        {
            ApplyLanguageAndMetrics(true);
        }

        private void ApplyLanguageAndMetrics(bool keepLocation)
        {
            Text = I18n.T("YRT Music") + " v" + ReleaseHistory.CurrentVersion;
            foreach (KeyValuePair<Control, string> entry in controlTexts) if (!entry.Key.IsDisposed) entry.Key.Text = I18n.T(entry.Value);
            foreach (KeyValuePair<ToolStripItem, string> entry in menuTexts) if (!entry.Key.IsDisposed) entry.Key.Text = I18n.T(entry.Value);
            foreach (KeyValuePair<DataGridViewColumn, string> entry in headerTexts) entry.Key.HeaderText = I18n.T(entry.Value);
            foreach (ToolStripMenuItem item in sizeItems) item.Text = I18n.T("{0} pt", (int)item.Tag);
            foreach (ToolStripMenuItem item in languageItems) item.Checked = String.Equals(item.Tag as string, I18n.Language, StringComparison.Ordinal);
            RefreshSourceChoices();
            UpdateSourceUi();
            playbackSeek.AccessibleName = I18n.T("Playback position");
            RefreshAudioCacheUi();
            UpdateSearchNotice();
            SetTransfer(transferKey, transferValues);
            RefreshWorkspaceCommands();
            UpdateSearchCue();
            UpdateSelection();
            RefreshLibraryLanguage();
            RefreshPlaylistsLanguage();
            RefreshTrayLanguage();
            RefreshV1352LayoutLanguage();
            homeView.RefreshAppearance(palette, Font);
            results.Invalidate();
            if (playback != null) RefreshPlayback(playback);
            if (historyWindow != null && !historyWindow.IsDisposed) historyWindow.RefreshLanguage();
            ApplyReadingSize(keepLocation);
            RebuildSettingsPage();
        }

        private void ConfigureButton(Button button, string text, bool primary, EventHandler handler)
        {
            Bind(button, text);
            button.UseMnemonic = false;
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = primary ? 0 : 1;
            button.FlatAppearance.BorderColor = Color.FromArgb(179, 205, 189);
            button.BackColor = primary ? Green : Color.White;
            button.ForeColor = primary ? Color.White : Green;
            button.Margin = new Padding(0, 0, 10, 0);
            button.Cursor = Cursors.Hand;
            button.Tag = primary ? "primary" : "secondary";
            button.EnabledChanged += delegate { ApplyButtonState(button); };
            button.Click += handler;
            buttons.Add(button);
        }

        private void ApplyButtonState(Button button)
        {
            bool primary = button.Tag as string == "primary";
            button.BackColor = primary ? (button.Enabled ? palette.Accent : palette.Selection) : palette.Surface;
            button.ForeColor = button.Enabled ? (primary ? palette.AccentText : palette.Text) : palette.Muted;
        }

        private void DisposeService()
        {
            if (disposedService) return;
            disposedService = true;
            CancelHomeRequest();
            DisposeAudioCache();
            CancelBrowserWarmUp();
            if (browserWarmCancellation != null) { browserWarmCancellation.Dispose(); browserWarmCancellation = null; }
            SystemEvents.UserPreferenceChanged -= HandleSystemThemeChange;
            service.Dispose();
            player.Dispose();
            if (historyWindow != null && !historyWindow.IsDisposed) historyWindow.Close();
        }
        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed && !Disposing)
            {
                closing = true;
                DisposeDesktopPreferences();
                DisposeTray();
                settingsSaveTimer.Dispose();
                DisposePlaybackQueue();
                DisposeExperimentalLyrics();
                DisposeLyricsDownload();
                DisposeLyricsDisplay();
                DisposeExtendedPreload();
                DisposeTrackArtwork();
                DisposePlaylists();
                DisposeLibraryUi();
                DisposeService();

                // Release grid columns while their parent layout is intact. WinForms can
                // otherwise flush stale displayed-column indices as it tears down the form.
                results.Dispose();
                if (playbackQueueGrid != null) playbackQueueGrid.Dispose();

                DisposeV1352Layout();
                tips.Dispose();
                resultMenu.Dispose();
                songAddMenu.Dispose();
                if (brandIcon.Image != null) brandIcon.Image.Dispose();
            }
            try { base.Dispose(disposing); }
            finally
            {
                if (disposing)
                {
                    foreach (Font font in workspaceFonts.Values) font.Dispose();
                    workspaceFonts.Clear();
                }
            }
        }

        private static Icon ExtractApplicationIcon()
        {
            try { return Icon.ExtractAssociatedIcon(typeof(MainForm).Assembly.Location); }
            catch { return null; }
        }

        private static Image ExtractBrandImage(Icon applicationIcon)
        {
            try
            {
                using (Stream resource = typeof(MainForm).Assembly.GetManifestResourceStream("YrtMusic.BrandLogo"))
                    if (resource != null) using (Image image = Image.FromStream(resource)) return new Bitmap(image);
            }
            catch { }
            return applicationIcon == null ? null : applicationIcon.ToBitmap();
        }

        private void UpdateSearchCue()
        {
            string cue = searchSource.SelectedIndex == 2 ? "Public audio URL" : "Search music";
            if (keyword.IsHandleCreated) SendMessage(keyword.Handle, 0x1501, IntPtr.Zero, I18n.T(cue));
        }

        private void ChooseCustomTheme()
        {
            Color chosenBackground, chosenAccent;
            using (ColorDialog backgroundDialog = new ColorDialog())
            {
                backgroundDialog.FullOpen = true;
                backgroundDialog.Color = palette.Background;
                if (backgroundDialog.ShowDialog(this) != DialogResult.OK) return;
                chosenBackground = backgroundDialog.Color;
            }
            using (ColorDialog accentDialog = new ColorDialog())
            {
                accentDialog.FullOpen = true;
                accentDialog.Color = palette.Accent;
                if (accentDialog.ShowDialog(this) != DialogResult.OK) return;
                chosenAccent = accentDialog.Color;
            }
            customBackground = ThemePalette.ColorToHex(chosenBackground);
            customAccent = ThemePalette.ColorToHex(chosenAccent);
            themeMode = "Custom";
            ApplyTheme();
            SaveSettings();
        }

        private void ApplyTheme()
        {
            palette = ThemePalette.Create(themeMode, customBackground, customAccent);
            foreach (ToolStripMenuItem item in themeItems) item.Checked = String.Equals(item.Tag as string, themeMode, StringComparison.Ordinal);
            foreach (Form form in Application.OpenForms)
                if (form != this) palette.Apply(form);
            palette.Apply(this);
            palette.Apply(resultMenu);
            palette.Apply(songAddMenu);
            playbackVolume.ActiveColor = palette.Accent;
            playbackVolume.TrackColor = palette.Muted;
            playbackVolume.ThumbColor = palette.Surface;
            playbackVolume.ForeColor = palette.Text;
            ApplyLibraryTheme();
            RefreshPlaylistsTheme();
            ApplyV1352LayoutTheme();
            homeView.RefreshAppearance(palette, Font);
            ApplySettingsPageTheme();
            RefreshPlaybackQueueAppearance();
            UpdateSearchCue();
            if (historyWindow != null && !historyWindow.IsDisposed) historyWindow.ApplyTheme(palette);
            UpdateActions();
            results.Invalidate();
        }

        private void HandleSystemThemeChange(object sender, UserPreferenceChangedEventArgs e)
        {
            if (themeMode == "System") Ui(delegate { if (themeMode == "System") ApplyTheme(); });
        }

        protected override void WndProc(ref Message message)
        {
            if (HandleSettingsHotkey(ref message) || HandleTaskbarPlaybackMessage(ref message)) return;
            base.WndProc(ref message);
            if (message.Msg == 0x02E0 || message.Msg == 0x001A || message.Msg == 0x031A || message.Msg == 0x0320)
                RefreshTaskbarPlaybackAppearance();
            if (message.Msg == 0x02E0 && IsHandleCreated && layout != null && !closing)
                BeginInvoke(new Action(delegate { if (!closing) { ApplyReadingSize(true); Invalidate(true); } }));
            if ((message.Msg == 0x1A || message.Msg == 0x320) && themeMode == "System" && IsHandleCreated)
                Ui(delegate { if (themeMode == "System") ApplyTheme(); });
        }
    }
}
