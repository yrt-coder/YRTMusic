// YRT-GPT. In-window settings shared with the application menu.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private enum SettingsSection { General, Files, Lyrics, Keys, Effects, Network, Audio }
        private static readonly SettingsSection[] SettingsOrder =
        {
            SettingsSection.General, SettingsSection.Files, SettingsSection.Lyrics, SettingsSection.Keys,
            SettingsSection.Effects, SettingsSection.Network, SettingsSection.Audio
        };
        private static readonly string[] SettingsThemeModes = { "System", "Light", "Dark", "Custom" };
        private SettingsSection settingsSection, settingsHighlightedSection;
        private string settingsRouteGroup;
        private Panel settingsPage;
        private SettingsScrollPanel settingsScroll;
        private FlowLayoutPanel settingsDocument;
        private TableLayoutPanel settingsFields, settingsGroup;
        private FlowLayoutPanel settingsTabs;
        private Label settingsHeading;
        private readonly Dictionary<SettingsSection, TableLayoutPanel> settingsSections =
            new Dictionary<SettingsSection, TableLayoutPanel>();
        private readonly Timer settingsFillTimer = new Timer { Interval = 32 };
        private bool changingSettingsPage, applyingInlineCacheSettings, refreshingSettingsValues, settingsDocumentDirty;
        private int settingsDocumentDpi;
        private string settingsDisplaySignature;

        private void BuildSettingsPage(Panel content)
        {
            settingsPage = new Panel { Name = "SettingsPage", Tag = "card", Dock = DockStyle.Fill, Visible = false };
            RoundWorkspaceSurface(settingsPage, 12);
            settingsScroll = new SettingsScrollPanel { Name = "SettingsScroll", Dock = DockStyle.Fill };
            settingsHeading = new Label { Name = "SettingsHeading", Dock = DockStyle.Top, AutoSize = false,
                TextAlign = ContentAlignment.MiddleLeft };
            settingsTabs = new FlowLayoutPanel { Name = "SettingsTabs", Dock = DockStyle.Top, AutoSize = true,
                WrapContents = true, Tag = "card" };
            settingsPage.Controls.Add(settingsScroll.Host);
            settingsPage.Controls.Add(settingsTabs);
            settingsPage.Controls.Add(settingsHeading);
            content.Controls.Add(settingsPage);
            settingsPage.SizeChanged += delegate { AlignSettingsPage(); };
            settingsPage.VisibleChanged += delegate
            {
                if (!settingsPage.Visible) settingsFillTimer.Stop();
                else if (SettingsPageVisible) ScheduleRemainingSettings();
            };
            settingsPage.Disposed += delegate { settingsFillTimer.Dispose(); };
            settingsFillTimer.Tick += BuildNextSettingsSection;
            Activated += delegate { RefreshSettingsAudioOutput(); };
            settingsScroll.ViewportMoved += delegate { UpdateSettingsHighlight(); };
            foreach (SettingsSection section in SettingsOrder) AddSettingsTab(section);
        }

        private bool SettingsPageVisible { get { return settingsPage != null && !layout.Visible && settingsPage.Visible; } }

        private void ShowSettingsPage(SettingsSection section)
        { ShowSettingsGroup(section, null); }

        private void ShowSettingsGroup(SettingsSection section, string group)
        {
            if (closing || settingsPage == null || applyingInlineCacheSettings) return;
            bool entering = !SettingsPageVisible;
            HideLyricsDisplay();
            changingSettingsPage = true;
            try
            {
                if (settingsDocument == null || settingsDocumentDirty || settingsDocumentDpi != DeviceDpi ||
                    entering && settingsDisplaySignature != null && settingsDisplaySignature != SettingsDisplaySignature())
                    CreateSettingsDocument();
                EnsureSettingsSection(section);
                if (entering)
                {
                    RefreshSettingsValues();
                    SuspendSettingsLayout(settingsDocument, true);
                    try { settingsPage.Visible = true; }
                    finally { SuspendSettingsLayout(settingsDocument, false); }
                    settingsPage.BringToFront();
                    HideWorkspaceHome();
                    layout.Visible = false;
                    RefreshWorkspaceCommands();
                    UpdateWorkspaceSearchVisibility();
                    settingsScroll.PerformLayout();
                    RefreshWorkspaceNavigation();
                }

                settingsSection = section;
                settingsRouteGroup = group;
                Control target = settingsSections[section];
                if (group != null)
                {
                    Control[] anchors = target.Controls.Find(group, true);
                    if (anchors.Length == 1) target = anchors[0];
                }
                MoveSettingsViewport(SettingsOffset(target));
                SetSettingsHighlight(section);
            }
            finally { changingSettingsPage = false; }
            ScheduleRemainingSettings();
            RecordWorkspaceRoute();
            RefreshSettingsReleaseControls();
            RefreshSettingsAudioOutput();
        }

        private static void SuspendSettingsLayout(Control parent, bool suspend)
        {
            if (suspend) parent.SuspendLayout();
            foreach (Control child in parent.Controls) SuspendSettingsLayout(child, suspend);
            if (!suspend) parent.ResumeLayout(false);
        }
        private void HideSettingsPage()
        {
            if (settingsPage == null || !settingsPage.Visible) return;
            settingsScroll.StopWheelScroll();
            settingsFillTimer.Stop();
            settingsPage.Visible = false;
            RefreshWorkspaceCommands();
            layout.Visible = libraryPage != "Home";
            UpdateWorkspaceSearchVisibility();
        }

        private void RebuildSettingsPage()
        {
            if (settingsDocument == null || changingSettingsPage || applyingInlineCacheSettings) return;
            settingsDocumentDirty = true;
            if (!SettingsPageVisible) return;
            SettingsSection visibleSection = settingsHighlightedSection;
            int relative = -settingsScroll.AutoScrollPosition.Y - SettingsOffset(settingsSections[visibleSection]);
            changingSettingsPage = true;
            try
            {
                CreateSettingsDocument();
                EnsureSettingsSection(visibleSection);
                MoveSettingsViewport(SettingsOffset(settingsSections[visibleSection]) + relative);
                SetSettingsHighlight(visibleSection);
            }
            finally { changingSettingsPage = false; }
            ScheduleRemainingSettings();
            RefreshSettingsReleaseControls();
            RefreshSettingsAudioOutput();
        }

        private void CreateSettingsDocument()
        {
            settingsFillTimer.Stop();
            settingsScroll.StopWheelScroll();
            settingsScroll.SuspendLayout();
            try
            {
                if (settingsDocument != null) settingsDocument.Dispose();
                settingsDocument = new FlowLayoutPanel { Name = "SettingsFields", Dock = DockStyle.Top,
                    FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty, Tag = "card",
                    BackColor = palette.Surface };
                settingsSections.Clear();
                settingsDocumentDirty = false;
                settingsDocumentDpi = DeviceDpi;
                settingsDisplaySignature = null;
                RefreshSettingsChrome();
                settingsScroll.Controls.Add(settingsDocument);
            }
            finally { settingsScroll.ResumeLayout(true); }
        }

        private void EnsureSettingsSection(SettingsSection section)
        {
            if (settingsSections.ContainsKey(section)) return;

            var content = CreateSettingsStack("SettingsSection" + section);
            content.Padding = new Padding(0, DesignPixels(11), 0, DesignPixels(7));
            SizeSettingsSection(content);
            settingsFields = content;
            content.SuspendLayout();
            try
            {
                var title = new Label { Text = I18n.T(SettingsSectionLabel(section)), Name = content.Name + "Heading",
                    AutoSize = true, UseMnemonic = false, Font = WorkspaceFont(readingPoints + 1, FontStyle.Bold),
                    Margin = new Padding(0, 0, 0, DesignPixels(14)) };
                AddSettingsRow(content, title);
                switch (section)
                {
                    case SettingsSection.General: BuildGeneralSettings(); break;
                    case SettingsSection.Files: BuildFileSettings(); break;
                    case SettingsSection.Lyrics:
                        BuildDesktopLyricsSettings();
                        settingsDisplaySignature = SettingsDisplaySignature();
                        break;
                    case SettingsSection.Keys: BuildShortcutSettings(); break;
                    case SettingsSection.Network: BuildNetworkSettings(); break;
                    case SettingsSection.Audio: BuildAudioSettings(); break;
                    case SettingsSection.Effects: BuildPlaybackEffectsSettings(); break;
                }
                AlignSettingsFields(content);
                foreach (Control group in content.Controls) group.ResumeLayout(false);
                palette.Apply(content);
            }
            finally
            {
                settingsFields = settingsGroup = null;
                content.ResumeLayout(false);
            }

            int index = 0;
            foreach (SettingsSection candidate in SettingsOrder)
            {
                if (candidate == section) break;
                if (settingsSections.ContainsKey(candidate)) index++;
            }
            settingsScroll.SuspendLayout();
            settingsDocument.SuspendLayout();
            try
            {
                settingsSections.Add(section, content);
                settingsDocument.Controls.Add(content);
                settingsDocument.Controls.SetChildIndex(content, index);
            }
            finally
            {
                settingsDocument.ResumeLayout(true);
                settingsScroll.ResumeLayout(true);
            }
        }

        private void ScheduleRemainingSettings()
        {
            if (!closing && settingsSections.Count < SettingsOrder.Length) settingsFillTimer.Start();
        }

        private void BuildNextSettingsSection(object sender, EventArgs e)
        {
            if (closing || !SettingsPageVisible || settingsSections.Count == SettingsOrder.Length)
            {
                settingsFillTimer.Stop();
                return;
            }
            if (changingSettingsPage || settingsScroll.Capture || settingsScroll.WheelScrollActive) return;

            TableLayoutPanel anchor = settingsSections[settingsHighlightedSection];
            int relative = -settingsScroll.AutoScrollPosition.Y - SettingsOffset(anchor);
            changingSettingsPage = true;
            try
            {
                foreach (SettingsSection section in SettingsOrder)
                {
                    if (settingsSections.ContainsKey(section)) continue;
                    EnsureSettingsSection(section);
                    break;
                }
                int offset = Math.Max(0, SettingsOffset(anchor) + relative);
                if (-settingsScroll.AutoScrollPosition.Y != offset) MoveSettingsViewport(offset);
            }
            finally { changingSettingsPage = false; }
            if (settingsSections.Count == SettingsOrder.Length) settingsFillTimer.Stop();
        }

        private static string SettingsDisplaySignature()
        {
            return String.Join("|", Array.ConvertAll(Screen.AllScreens, screen => screen.DeviceName + screen.Bounds));
        }

        private void RefreshSettingsValues()
        {
            refreshingSettingsValues = true;
            try
            {
                var startup = FindSettingsControl<CheckBox>("SettingsWindowsStartup");
                if (startup != null) startup.Checked = StartupIsEnabled();
                var desktopLyrics = FindSettingsControl<CheckBox>("SettingsShowDesktopLyrics");
                if (desktopLyrics != null) desktopLyrics.Checked = desktop.DesktopLyrics;
                var volume = FindSettingsControl<TrackBar>("SettingsPlaybackVolume");
                if (volume != null) volume.Value = playbackVolume.Value;

                var audioFolder = FindSettingsControl<TextBox>("SettingsAudioFolder");
                if (audioFolder != null) audioFolder.Text = outputDir;
                var cacheFolder = FindSettingsControl<TextBox>("InlineCachePath");
                if (cacheFolder != null) cacheFolder.Text = audioCacheRoot ?? selectedCacheDirectory ?? "";
                var capacity = FindSettingsControl<NumericUpDown>("InlineCacheCapacity");
                if (capacity != null) capacity.Value = Math.Min(capacity.Maximum, cacheLimitBytes / (1024m * 1024 * 1024));
                int loadingMode = IsExtendedLoading(cachePrefetchMode) ? 1 : 0;
                SetSettingsChoice("InlineCacheSpeed", loadingMode);
                SetSettingsChoice("SettingsNetworkLoading", loadingMode);
                SetSettingsChoice("InlineCacheRetention", Math.Max(0, Array.IndexOf(new[] { 30, 60, 90, 0 }, cacheRetentionDays)));
                var format = FindSettingsControl<ComboBox>("SettingsDownloadFormat");
                if (format != null) format.SelectedItem = NormalizeDownloadFormat(service.DownloadFormat);
                RefreshMp3EditorControls();
            }
            finally { refreshingSettingsValues = false; }
        }

        private void SetSettingsChoice(string name, int index)
        {
            var choice = FindSettingsControl<ComboBox>(name);
            if (choice != null) choice.SelectedIndex = index;
        }

        private static TableLayoutPanel CreateSettingsStack(string name)
        {
            var stack = new TableLayoutPanel { Name = name, Dock = DockStyle.Fill, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, RowCount = 0, Margin = Padding.Empty, Tag = "card" };
            stack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            return stack;
        }

        private static void AddSettingsRow(TableLayoutPanel stack, Control control)
        {
            int row = stack.RowCount++;
            stack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            stack.Controls.Add(control, 0, row);
        }

        private int SettingsOffset(Control anchor)
        {
            int offset = 0;
            for (Control current = anchor; current != null && current != settingsDocument; current = current.Parent)
                offset += current.Top;
            return offset;
        }

        private void MoveSettingsViewport(int offset)
        {
            settingsScroll.StopWheelScroll();
            settingsScroll.AutoScrollPosition = new Point(0, Math.Max(0, offset));
        }

        private void UpdateSettingsHighlight()
        {
            if (changingSettingsPage || !SettingsPageVisible || settingsSections.Count == 0) return;
            var section = settingsHighlightedSection;
            int offset = -settingsScroll.AutoScrollPosition.Y;
            int maximum = settingsScroll.VerticalScroll.Maximum - settingsScroll.VerticalScroll.LargeChange + 1;
            if (settingsSections.Count == SettingsOrder.Length && maximum > 0 && offset >= maximum)
                section = SettingsSection.Audio;
            else
            {
                foreach (SettingsSection candidate in SettingsOrder)
                {
                    TableLayoutPanel content;
                    if (!settingsSections.TryGetValue(candidate, out content)) continue;
                    if (content.Top > offset + DesignPixels(10)) break;
                    section = candidate;
                }
            }
            if (settingsHighlightedSection == section) return;
            SetSettingsHighlight(section);
            RefreshSettingsAudioOutput();
        }

        private void SetSettingsHighlight(SettingsSection section)
        {
            settingsHighlightedSection = section;
            ApplySettingsTabAppearance();
        }

        private void UpdateSettingsHeadingMetrics()
        {
            if (settingsHeading == null) return;
            bool compact = settingsPage.ClientSize.Height < DesignPixels(405);
            settingsHeading.Font = WorkspaceFont(readingPoints + (compact ? 3 : 5), FontStyle.Bold);
            settingsHeading.Height = settingsHeading.Font.Height + DesignPixels(compact ? 12 : 26);
            foreach (Control tab in settingsTabs.Controls)
                tab.Height = Math.Max(DesignPixels(compact ? 31 : 35), tab.Font.Height + DesignPixels(compact ? 7 : 11));
        }

        private void AlignSettingsPage()
        {
            if (settingsPage == null || settingsTabs == null) return;
            int width = settingsPage.ClientSize.Width;
            int gutter = Math.Max(DesignPixels(16), (width - DesignPixels(840)) / 2);
            int scrollbar = SystemInformation.VerticalScrollBarWidth;
            settingsHeading.Padding = new Padding(gutter, 0, 0, 0);
            bool compact = settingsPage.ClientSize.Height < DesignPixels(405);
            settingsTabs.Padding = new Padding(gutter, 0, gutter, DesignPixels(compact ? 4 : 8));
            UpdateSettingsHeadingMetrics();
            settingsScroll.Padding = new Padding(gutter, 0, Math.Max(0, gutter - scrollbar), 0);
            if (settingsDocument == null) return;
            settingsDocument.SuspendLayout();
            try
            {
                foreach (TableLayoutPanel section in settingsSections.Values)
                {
                    SizeSettingsSection(section);
                    AlignSettingsFields(section);
                }
            }
            finally { settingsDocument.ResumeLayout(true); }
        }

        private void SizeSettingsSection(TableLayoutPanel section)
        {
            int width = Math.Max(1, settingsPage.ClientSize.Width - settingsScroll.Padding.Horizontal -
                SystemInformation.VerticalScrollBarWidth);
            var limit = new Size(width, 0);
            if (section.MinimumSize == limit && section.MaximumSize == limit) return;
            section.Dock = DockStyle.None;
            section.MinimumSize = Size.Empty;
            section.MaximumSize = limit;
            section.MinimumSize = limit;
        }

        private void AlignSettingsFields(TableLayoutPanel fields)
        {
            int width = settingsPage.ClientSize.Width;
            int gutter = settingsHeading.Padding.Left;
            int scrollbar = SystemInformation.VerticalScrollBarWidth;
            bool compact = width - 2 * gutter < DesignPixels(540);
            foreach (Control childRow in fields.Controls)
            {
                var group = childRow as TableLayoutPanel;
                if (group == null) continue;
                int groupWidth = Math.Max(1, width - 2 * gutter - group.Padding.Horizontal - scrollbar);
                foreach (Control child in group.Controls)
                {
                    var row = child as SettingsFieldRow;
                    if (row != null) row.Fit(compact, groupWidth);
                    else if (child is Label && Equals(child.Tag, "muted")) child.MaximumSize = new Size(groupWidth, 0);
                }
            }
        }

        private void RefreshSettingsChrome()
        {
            settingsTabs.SuspendLayout();
            try
            {
                settingsHeading.Text = I18n.T("Settings");
                foreach (LibraryTabButton tab in settingsTabs.Controls)
                {
                    var section = (SettingsSection)tab.Tag;
                    string key = SettingsSectionLabel(section);
                    tab.Text = tab.AccessibleName = I18n.T(key);
                    tab.Font = WorkspaceFont(Math.Max(10, readingPoints - 1));
                    tab.Margin = new Padding(0, 0, DesignPixels(8), 0);
                    tab.Width = TextRenderer.MeasureText(tab.Text, tab.Font).Width + DesignPixels(22);
                }
                AlignSettingsPage();
            }
            finally { settingsTabs.ResumeLayout(true); }
        }

        private void AddSettingsTab(SettingsSection section)
        {
            var tab = new LibraryTabButton
            {
                Name = "SettingsTab" + section, Tag = section, UseMnemonic = false, Cursor = Cursors.Hand,
            };
            tab.Click += delegate
            {
                ShowSettingsPage(section);
                tab.Focus();
            };
            settingsTabs.Controls.Add(tab);
        }

        private Button SettingsButton(string key, string name)
        {
            return new RoundedWorkspaceButton { Text = I18n.T(key), Name = name, AutoSize = true, UseMnemonic = false,
                Padding = new Padding(DesignPixels(10), DesignPixels(4), DesignPixels(10), DesignPixels(4)),
                Margin = new Padding(0, DesignPixels(3), DesignPixels(8), DesignPixels(3)) };
        }

        private void BeginSettingsGroup(string key, string name)
        {
            settingsGroup = CreateSettingsStack(name);
            settingsGroup.Padding = new Padding(0, DesignPixels(12), 0, DesignPixels(7));
            settingsGroup.Margin = new Padding(0, 0, 0, DesignPixels(7));
            settingsGroup.SuspendLayout();
            settingsGroup.Paint += delegate(object sender, PaintEventArgs e)
            {
                Control group = (Control)sender;
                Color canvas = group.BackColor;
                Color border = SystemInformation.HighContrast ? SystemColors.WindowText :
                    Color.FromArgb((canvas.R + palette.Border.R) / 2, (canvas.G + palette.Border.G) / 2,
                        (canvas.B + palette.Border.B) / 2);
                using (var line = new Pen(border))
                    e.Graphics.DrawLine(line, 0, 0, group.ClientSize.Width, 0);
            };
            AddSettingsRow(settingsFields, settingsGroup);
            AddSettingsAction(new Label { Text = I18n.T(key), AutoSize = true, UseMnemonic = false,
                Font = WorkspaceFont(readingPoints, FontStyle.Bold),
                Margin = new Padding(0, 0, 0, DesignPixels(8)), Name = name + "Heading" });
        }

        private void AddSettingsField(string key, Control value, string explanation = null)
        {
            string caption = I18n.T(key);
            value.AccessibleName = caption;
            foreach (Control field in value.Controls)
                if (field is TextBoxBase || field is NumericUpDown) field.AccessibleName = caption;
            Label note = explanation == null ? null : SettingsNote(I18n.T(explanation), value.Name + "Hint");
            if (note != null) value.AccessibleDescription = note.Text;
            AddSettingsAction(new SettingsFieldRow(caption, value, note, value is TableLayoutPanel,
                DesignPixels(268), DesignPixels(222), DesignPixels(9), DesignPixels(4)));
        }

        private void AddSettingsAction(Control value)
        { AddSettingsRow(settingsGroup, value); }

        private ComboBox SettingsChoice(string name, string[] labels, int index, Action<int> apply)
        {
            var choice = new RoundedComboBox { Name = name, DropDownStyle = ComboBoxStyle.DropDownList,
                Font = WorkspaceFont(readingPoints) };
            foreach (string key in labels) choice.Items.Add(I18n.T(key));
            choice.SelectedIndex = index;
            if (apply != null) choice.SelectionChangeCommitted += delegate { apply(choice.SelectedIndex); };
            return choice;
        }

        private void BuildGeneralSettings()
        {
            AddStartupPreferences();
            BeginSettingsGroup("Window and language", "SettingsWindowGroup");
            AddSettingsField("When closing the window", SettingsChoice("CloseWindowBehavior",
                new[] { "Minimize to system tray", "Exit application" }, minimizeOnClose ? 0 : 1, index =>
                {
                    bool previous = minimizeOnClose;
                    minimizeOnClose = index == 0;
                    if (SaveSettings()) return;
                    minimizeOnClose = previous;
                    RebuildSettingsPage();
                    ShowSettingsSaveError();
                }));
            AddSettingsField("Language", SettingsChoice("SettingsLanguage", new[] { "English", "简体中文", "繁體中文" },
                Array.IndexOf(new[] { "en", "zh-CN", "zh-TW" }, I18n.Language),
                index => ChangeLanguage(new[] { "en", "zh-CN", "zh-TW" }[index])));
            AddPlaybackPreferences();
            BuildAppearanceSettings();
            BuildCommandSettings();
            BeginSettingsGroup("Diagnostics", "SettingsDiagnosticsGroup");
            BuildDiagnosticSettings();
            BuildAboutSettings();
        }

        private void BuildAppearanceSettings()
        {
            BeginSettingsGroup("Interface", "SettingsAppearanceGroup");
            ComboBox theme = null;
            theme = SettingsChoice("SettingsTheme", new[] { "Follow system", "Light", "Dark", "Custom..." },
                Array.IndexOf(SettingsThemeModes, themeMode), index =>
                {
                    if (index == 3) ChooseCustomTheme();
                    else { themeMode = SettingsThemeModes[index]; ApplyTheme(); SaveSettings(); }
                    theme.SelectedIndex = Array.IndexOf(SettingsThemeModes, themeMode);
                });
            AddSettingsField("Theme", theme);
            AddSettingsField("Font size", SettingsChoice("SettingsFontSize", new[] { "12 pt", "14 pt", "16 pt" },
                Array.IndexOf(new[] { 12, 14, 16 }, readingPoints), index =>
                {
                    readingPoints = new[] { 12, 14, 16 }[index];
                    ApplyReadingSize(true);
                    SaveSettings();
                    RebuildSettingsPage();
                }));
        }

        private void BuildFileSettings()
        {
            BeginSettingsGroup("Downloads", "SettingsDownloadsGroup");
            AddSettingsField("Download folder", SettingsPath("SettingsAudioFolder", outputDir, path =>
            {
                string prior = outputDir;
                outputDir = path;
                if (SaveSettings()) return true;
                outputDir = prior;
                return false;
            }, "Choose a music download folder", null));
            AddSettingsButton(null, "Open download folder", "SettingsOpenDownloads", OpenOutputDirectory);
            AddSettingsField("Lyrics download folder", SettingsPath("SettingsLyricsFolder", LyricsDownloadFolder, path =>
            {
                string prior = lyricsDownloadFolder;
                LyricsDownloadFolder = path;
                if (SaveSettings()) return true;
                LyricsDownloadFolder = prior;
                return false;
            }, "Choose a lyrics download folder", () => Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)));
            string[] formats = Array.ConvertAll(AudioFormats.All, AudioFormats.Name);
            int selectedFormat = Array.IndexOf(formats, NormalizeDownloadFormat(service.DownloadFormat));
            ComboBox formatChoice = SettingsChoice("SettingsDownloadFormat", formats, selectedFormat, null);
            formatChoice.Enabled = !busy && !closing;
            formatChoice.SelectionChangeCommitted += delegate
            {
                if (formatChoice.SelectedIndex < 0) return;
                string previous = NormalizeDownloadFormat(service.DownloadFormat);
                if (!busy && !closing)
                {
                    service.DownloadFormat = formats[formatChoice.SelectedIndex];
                    if (SaveSettings()) { RefreshMp3EditorControls(); return; }
                    service.DownloadFormat = previous;
                    ShowSettingsSaveError();
                }
                formatChoice.SelectedItem = previous;
            };
            AddSettingsField("Download format", formatChoice);
            AddMp3EncodingSettings();
            AddDownloadFilePreferences();
            BeginSettingsGroup("Download actions", "SettingsDownloadActions");
            AddMenuSettingsCommand(downloadMenu, true);
            AddMenuSettingsCommand(retryMenu, true);
            BeginSettingsGroup("Audio cache", "SettingsCacheGroup");
            AddInlineCacheSettings();
            BeginSettingsGroup("Recycle bin", "SettingsRecycleGroup");
            AddSettingsButton(null, "Recycle bin", "SettingsOpenRecycle", () => ShowLibraryPage("Recycle"));
            AddSettingsRecycleRetention();
        }

        private Control SettingsPath(string name, string initialPath, Func<string, bool> update, string pickerDescription, Func<string> defaultPath)
        {
            var row = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, RowCount = 2, Name = name + "Row",
                Tag = "card", Margin = Padding.Empty };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var path = new TextBox { Name = name, ReadOnly = true, Text = initialPath };
            Button browse = SettingsButton("Browse...", name + "Browse");
            browse.Click += delegate
            {
                string chosen = PickSettingsFolder(path.Text, pickerDescription);
                if (chosen == null) return;
                if (update(chosen)) path.Text = chosen;
                else ShowSettingsSaveError();
            };
            row.Controls.Add(SettingsPathField(path), 0, 0);
            row.Controls.Add(browse, 1, 0);
            if (defaultPath != null)
            {
                Button reset = SettingsButton("Restore default folder", name + "Reset");
                reset.Anchor = AnchorStyles.Left;
                reset.Click += delegate
                {
                    string chosen = defaultPath();
                    if (String.IsNullOrWhiteSpace(chosen)) return;
                    if (update(chosen)) path.Text = chosen;
                    else ShowSettingsSaveError();
                };
                row.Controls.Add(reset, 0, 1);
                row.SetColumnSpan(reset, 2);
            }
            return row;
        }

        private RoundedFieldHost SettingsPathField(TextBox path)
        {
            path.BorderStyle = BorderStyle.None;
            tips.SetToolTip(path, path.Text);
            path.TextChanged += delegate { tips.SetToolTip(path, path.Text); };
            return new RoundedFieldHost(path)
            {
                Name = path.Name + "Field", Anchor = AnchorStyles.Left | AnchorStyles.Right,
                Margin = new Padding(0, 0, DesignPixels(8), 0)
            };
        }

        private string PickSettingsFolder(string initialPath, string description)
        {
            using (var picker = new FolderBrowserDialog { Description = I18n.T(description), ShowNewFolderButton = true })
            {
                if (Directory.Exists(initialPath)) picker.SelectedPath = initialPath;
                return picker.ShowDialog(this) == DialogResult.OK ? Path.GetFullPath(picker.SelectedPath) : null;
            }
        }

        private void ShowSettingsSaveError()
        {
            MessageBox.Show(this, I18n.T("Could not save the settings."), I18n.T("Settings"),
                MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private void AddInlineCacheSettings()
        {
            var selectedPath = new TextBox { Name = "InlineCachePath", ReadOnly = true,
                Text = audioCacheRoot ?? selectedCacheDirectory ?? "" };
            var pathRow = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, RowCount = 1, Tag = "card", Margin = Padding.Empty };
            pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            Button browse = SettingsButton("Browse...", "InlineCacheBrowse");
            browse.Click += delegate
            {
                string chosen = PickSettingsFolder(selectedPath.Text, "Choose a cache folder");
                if (chosen != null) selectedPath.Text = chosen;
            };
            pathRow.Controls.Add(SettingsPathField(selectedPath), 0, 0);
            pathRow.Controls.Add(browse, 1, 0);
            AddSettingsField("Cache folder", pathRow);
            int[] days = { 30, 60, 90, 0 };
            ComboBox retention = SettingsChoice("InlineCacheRetention", new[] { "30 days", "60 days", "90 days", "No time cleanup" },
                Math.Max(0, Array.IndexOf(days, cacheRetentionDays)), null);
            for (int i = 0; i < 3; i++) retention.Items[i] = I18n.T("{0} days", days[i]);
            retention.SelectedIndex = Math.Max(0, Array.IndexOf(days, cacheRetentionDays));
            AddSettingsField("Retention", retention);
            var capacity = new NumericUpDown { Name = "InlineCacheCapacity", Minimum = 0, Maximum = 65536, DecimalPlaces = 2, Increment = 1 };
            capacity.Value = Math.Min(capacity.Maximum, cacheLimitBytes / (1024m * 1024 * 1024));
            var capacityField = new RoundedFieldHost(capacity) { Name = "InlineCacheCapacityField" };
            AddSettingsField("Capacity (GB)", capacityField, "Enter 0 to remove the size limit. When a limit is set, the oldest unused audio is removed first.");
            ComboBox speed = SettingsChoice("InlineCacheSpeed", new[] { "Standard loading", "Extended preloading" },
                IsExtendedLoading(cachePrefetchMode) ? 1 : 0, null);
            AddSettingsField("Loading mode", speed);
            var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Dock = DockStyle.Fill, Margin = Padding.Empty, Tag = "card" };
            Button apply = SettingsButton("Apply", "InlineCacheApply");
            Button open = SettingsButton("Open folder", "InlineCacheOpen");
            Button clear = SettingsButton("Clear cache", "InlineCacheClear");
            apply.Tag = "primary";
            actions.Controls.AddRange(new Control[] { apply, open, clear });
            AddSettingsAction(actions);
            AddSettingsAction(SettingsNote(I18n.T("Cache changes take effect after you select Apply. Clearing the cache does not delete saved downloads."),
                "CacheApplyHint"));
            Func<bool> activeFolder = () => String.Equals(selectedPath.Text, audioCacheRoot, StringComparison.OrdinalIgnoreCase);
            clear.Enabled = activeFolder();
            selectedPath.TextChanged += delegate { clear.Enabled = activeFolder(); };
            open.Click += delegate
            {
                try { Process.Start(new ProcessStartInfo(selectedPath.Text) { UseShellExecute = true }); }
                catch (Exception) { MessageBox.Show(this, I18n.T("Could not open the cache folder."), I18n.T("Settings")); }
            };
            clear.Click += async delegate
            {
                if (busy || closing || audioCacheSettingsOpen || applyingInlineCacheSettings ||
                    !String.Equals(selectedPath.Text, audioCacheRoot, StringComparison.OrdinalIgnoreCase)) return;
                if (MessageBox.Show(this, I18n.T("Clear cache?"), I18n.T("Cache settings"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                applyingInlineCacheSettings = true;
                actions.Enabled = false;
                try
                {
                    AudioCacheRuntime runtime = await WaitForAudioCacheAsync(audioCacheLifetime.Token);
                    if (runtime != null && !closing) await ClearAudioCacheAsync(runtime);
                }
                catch (Exception)
                {
                    if (!closing) MessageBox.Show(this, I18n.T("Could not apply cache settings. Check the cache folder."), I18n.T("Settings"));
                }
                finally { applyingInlineCacheSettings = false; if (!actions.IsDisposed) actions.Enabled = true; }
            };
            apply.Click += async delegate
            {
                if (busy || closing || audioCacheSettingsOpen || applyingInlineCacheSettings || String.IsNullOrWhiteSpace(selectedPath.Text)) return;
                string folder = selectedPath.Text;
                int retentionDays = days[retention.SelectedIndex];
                long limitBytes = (long)Decimal.Round(capacity.Value * 1024m * 1024 * 1024);
                string mode = speed.SelectedIndex == 1 ? "Extended preloading" : "Standard loading";
                applyingInlineCacheSettings = true;
                audioCacheSettingsOpen = true;
                actions.Enabled = pathRow.Enabled = retention.Enabled = capacityField.Enabled = speed.Enabled = false;
                try
                {
                    AudioCacheRuntime runtime = await WaitForAudioCacheAsync(audioCacheLifetime.Token);
                    if (!closing) await ApplyCacheSettingsAndSpeedAsync(runtime, folder, retentionDays, limitBytes, mode);
                }
                catch (Exception)
                {
                    if (!closing) MessageBox.Show(this, I18n.T("Could not apply cache settings. Check the cache folder."), I18n.T("Settings"));
                }
                finally
                {
                    applyingInlineCacheSettings = false;
                    audioCacheSettingsOpen = false;
                    if (!actions.IsDisposed)
                        actions.Enabled = pathRow.Enabled = retention.Enabled = capacityField.Enabled = speed.Enabled = true;
                    if (!closing) { ResumeAudioPrefetch(); RefreshAudioCacheUi(); RebuildSettingsPage(); }
                }
            };
        }

        private void AddSettingsRecycleRetention()
        {
            int[] recycleDays = { 30, 60, 90, 0 };
            ComboBox recycle = SettingsChoice("SettingsRecycleRetention", new[] { "30 days", "60 days", "90 days", "Never clean automatically" },
                Math.Max(0, Array.IndexOf(recycleDays, library.RetentionDays)), index =>
                {
                    try { library.RetentionDays = recycleDays[index]; RefreshLibraryLanguage(); }
                    catch (Exception) { RebuildSettingsPage(); ShowSettingsSaveError(); }
                });
            for (int i = 0; i < 3; i++) recycle.Items[i] = I18n.T("{0} days", recycleDays[i]);
            recycle.SelectedIndex = Math.Max(0, Array.IndexOf(recycleDays, library.RetentionDays));
            AddSettingsField("Recycle bin retention", recycle);
        }

        private void ApplySettingsPageTheme()
        {
            if (settingsPage == null) return;
            settingsScroll.ApplyPalette(palette);
            var theme = FindSettingsControl<ComboBox>("SettingsTheme");
            if (theme != null) theme.SelectedIndex = Array.IndexOf(SettingsThemeModes, themeMode);
            ApplySettingsTabAppearance();
        }

        private T FindSettingsControl<T>(string name) where T : Control
        {
            if (settingsScroll == null) return null;
            Control[] controls = settingsScroll.Controls.Find(name, true);
            return controls.Length == 0 ? null : controls[0] as T;
        }

        private void ApplySettingsTabAppearance()
        {
            Color canvas = palette.Surface;
            foreach (LibraryTabButton tab in settingsTabs.Controls)
                tab.SetAppearance(tab.Tag is SettingsSection && (SettingsSection)tab.Tag == settingsHighlightedSection, canvas,
                    palette.Text, palette.Selection, palette.Success, LibraryMarker);
        }

        private sealed class SettingsFieldRow : TableLayoutPanel
        {
            private readonly Label caption;
            private readonly Control editor;
            private readonly Label note;
            private readonly bool pathRow;
            private readonly int preferredWidth, labelLimit, gap;
            private int fittedWidth = -1, fittedDpi, fittedComboHeight;
            private bool stacked;

            internal SettingsFieldRow(string text, Control value, Label explanation, bool path, int width, int maxLabelWidth, int spacing, int labelGap)
            {
                SuspendLayout();
                editor = value;
                note = explanation;
                pathRow = path;
                preferredWidth = width;
                labelLimit = maxLabelWidth;
                gap = spacing;
                Dock = DockStyle.Fill;
                AutoSize = true;
                AutoSizeMode = AutoSizeMode.GrowAndShrink;
                Tag = "card";
                Margin = new Padding(0, 0, 0, spacing);
                ColumnCount = 2;
                RowCount = 3;
                ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, labelLimit));
                ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                RowStyles.Add(new RowStyle(SizeType.AutoSize));
                RowStyles.Add(new RowStyle(SizeType.AutoSize));
                caption = new Label { Text = text, AutoSize = true, Dock = DockStyle.Fill,
                    UseMnemonic = false, TextAlign = ContentAlignment.MiddleLeft, Tag = "muted",
                    Margin = new Padding(0, 0, spacing, labelGap) };
                editor.Anchor = AnchorStyles.Left;
                editor.Margin = Padding.Empty;
                Controls.Add(caption, 0, 0);
                Controls.Add(editor, 1, 0);
                if (note != null)
                {
                    note.Margin = new Padding(0, labelGap, 0, 0);
                    Controls.Add(note, 1, 2);
                }
                ResumeLayout(false);
            }

            internal void Fit(bool compact, int width)
            {
                bool stack = compact;
                var combo = editor as ComboBox;
                int comboHeight = combo == null ? 0 : Math.Max(combo.Height, combo.ItemHeight + gap);
                if (fittedWidth == width && fittedDpi == DeviceDpi && fittedComboHeight == comboHeight && stacked == stack) return;
                fittedWidth = width;
                fittedDpi = DeviceDpi;
                fittedComboHeight = comboHeight;
                SuspendLayout();
                try
                {
                    if (stacked != stack)
                    {
                        if (stack)
                        {
                            SetCellPosition(editor, new TableLayoutPanelCellPosition(0, 1));
                            SetColumnSpan(caption, 2);
                            SetColumnSpan(editor, 2);
                            if (note != null)
                            {
                                SetCellPosition(note, new TableLayoutPanelCellPosition(0, 2));
                                SetColumnSpan(note, 2);
                            }
                        }
                        else
                        {
                            SetColumnSpan(caption, 1);
                            SetColumnSpan(editor, 1);
                            SetCellPosition(editor, new TableLayoutPanelCellPosition(1, 0));
                            if (note != null)
                            {
                                SetColumnSpan(note, 1);
                                SetCellPosition(note, new TableLayoutPanelCellPosition(1, 2));
                            }
                        }
                        stacked = stack;
                    }
                    int labelWidth = stack ? width : Math.Min(labelLimit, (int)(width * .42));
                    ColumnStyles[0].Width = stack ? 0 : labelWidth;
                    caption.MaximumSize = new Size(Math.Max(1, labelWidth - gap), 0);
                    if (note != null) note.MaximumSize = new Size(Math.Max(1, stack ? width : width - labelWidth), 0);
                    if (pathRow) editor.Dock = DockStyle.Fill;
                    else editor.Width = Math.Min(preferredWidth, Math.Max(1, stack ? width : width - labelWidth));
                    if (combo != null)
                    {
                        // WinForms can reserve only the label's preferred height even though the native
                        // owner-drawn ComboBox needs a taller window at the current DPI.
                        RowStyles[0].SizeType = stack ? SizeType.AutoSize : SizeType.Absolute;
                        RowStyles[0].Height = Math.Max(comboHeight, caption.PreferredHeight + caption.Margin.Vertical);
                        RowStyles[1].SizeType = stack ? SizeType.Absolute : SizeType.AutoSize;
                        RowStyles[1].Height = comboHeight;
                    }
                }
                finally { ResumeLayout(true); }
            }
        }
    }
}
