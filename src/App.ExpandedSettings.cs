// YRT-GPT. Build the expanded settings pages with the same controls as the music workspace.
using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private static string SettingsSectionLabel(SettingsSection section)
        {
            switch (section)
            {
                case SettingsSection.General: return "General settings";
                case SettingsSection.Files: return "Downloads and cache";
                case SettingsSection.Lyrics: return "Desktop lyrics";
                case SettingsSection.Keys: return "Keyboard shortcuts";
                case SettingsSection.Audio: return "Audio devices";
                case SettingsSection.Effects: return "Audio effects and plugins";
                case SettingsSection.Network: return "Network";
                default: return "Settings";
            }
        }

        private CheckBox SettingsToggle(string name, bool value, Action<bool> change)
        {
            var box = new CheckBox { Name = name, AutoSize = true, Checked = value,
                Text = I18n.T(value ? "On" : "Off"), Margin = new Padding(0, DesignPixels(6), 0, DesignPixels(6)),
                Anchor = AnchorStyles.Left };
            box.CheckedChanged += delegate
            {
                box.Text = I18n.T(box.Checked ? "On" : "Off");
                if (!refreshingSettingsValues) change(box.Checked);
            };
            return box;
        }

        private void AddSettingsToggle(string caption, string name, Func<bool> read, Action<bool> update, Action apply = null, string explanation = null)
        {
            bool resetting = false;
            CheckBox box = null;
            box = SettingsToggle(name, read(), value =>
            {
                if (resetting) return;
                bool previous = read();
                update(value);
                if (SaveSettings()) { if (apply != null) apply(); return; }
                update(previous);
                resetting = true;
                box.Checked = previous;
                resetting = false;
                ShowSettingsSaveError();
            });
            AddSettingsField(caption, box, explanation);
        }

        private void AddSettingsButton(string label, string key, string name, Action action)
        {
            var button = SettingsButton(key, name);
            button.Anchor = AnchorStyles.Left;
            button.Click += delegate { action(); };
            if (String.IsNullOrEmpty(label)) AddSettingsAction(button);
            else AddSettingsField(label, button);
        }

        private Label SettingsNote(string text, string name)
        {
            return new Label { Name = name, AutoSize = true, Text = text, Tag = "muted", UseMnemonic = false,
                Font = WorkspaceFont(Math.Max(10, readingPoints - 2)),
                Margin = new Padding(0, DesignPixels(4), 0, DesignPixels(8)) };
        }

        private void AddStartupPreferences()
        {
            BeginSettingsGroup("Startup and background", "SettingsStartupGroup");
            CheckBox startup = null;
            bool refreshing = false;
            startup = SettingsToggle("SettingsWindowsStartup", StartupIsEnabled(), on =>
            {
                if (refreshing) return;
                SetWindowsStartup(on);
                refreshing = true;
                startup.Checked = StartupIsEnabled();
                refreshing = false;
            });
            AddSettingsField("Start with Windows", startup);
            AddSettingsToggle("Hide to tray when started by Windows", "SettingsSilentStartup",
                () => desktop.SilentStartup, on => desktop.SilentStartup = on);
            AddSettingsToggle("Load Home on startup", "SettingsWarmHome",
                () => desktop.WarmHome, on => desktop.WarmHome = on);
            AddSettingsToggle("Resume the saved queue on startup", "SettingsStartupPlayback",
                () => desktop.AutoPlay, on => desktop.AutoPlay = on);
            AddSettingsToggle("Open the lyrics page on startup", "SettingsStartupLyrics",
                () => desktop.OpenLyricsOnStartup, on => desktop.OpenLyricsOnStartup = on);
            AddSettingsToggle("Disable hardware acceleration for the built-in media player", "SettingsUseSoftwareMedia",
                () => desktop.DisableWebMediaHardwareAcceleration, on => desktop.DisableWebMediaHardwareAcceleration = on,
                explanation: "This change takes effect after restarting YRT Music.");
            AddSettingsToggle("Keep the computer awake while playing", "SettingsPreventSleep",
                () => desktop.StayAwake, on => desktop.StayAwake = on, () => ApplyPlaybackPower(playback));
        }

        private void AddPlaybackPreferences()
        {
            BeginSettingsGroup("Playback and notifications", "SettingsPlaybackGroup");
            AddSettingsField("Open YouTube videos with", SettingsChoice("SettingsYouTubeVideoPlayer",
                new[] { "Windows default", "Built-in player" }, desktop.UseBuiltInYouTubePlayer ? 1 : 0, index =>
                {
                    bool previous = desktop.UseBuiltInYouTubePlayer;
                    desktop.UseBuiltInYouTubePlayer = index == 1;
                    if (SaveSettings()) return;
                    desktop.UseBuiltInYouTubePlayer = previous;
                    RebuildSettingsPage();
                    ShowSettingsSaveError();
                }));
            AddSettingsToggle("Respond to multimedia keys", "SettingsMultimedia",
                () => desktop.MultimediaKeys, value => desktop.MultimediaKeys = value);
            AddSettingsToggle("Show a tray notification when a track changes", "SettingsTrackNotification",
                () => desktop.PlaybackNotifications, value => desktop.PlaybackNotifications = value);
            AddSettingsField("Playing a track in the library", SettingsChoice("SettingsQueueOnPlay",
                new[] { "Replace the queue with this list", "Add only this track to the queue" },
                desktop.AppendOnly ? 1 : 0, index =>
                {
                    bool prior = desktop.AppendOnly;
                    desktop.AppendOnly = index == 1;
                    if (SaveSettings()) return;
                    desktop.AppendOnly = prior;
                    RebuildSettingsPage();
                    ShowSettingsSaveError();
                }));
            AddSettingsToggle("Prefer downloaded audio", "SettingsPreferDownloadedAudio",
                () => desktop.PreferDownloads, value => desktop.PreferDownloads = value,
                explanation: "When a downloaded copy is available, it plays in place of the online source.");
            AddSettingsButton("Default music player", "Open Windows default apps", "SettingsDefaultApps",
                () => OpenSystemSoundOrApps("ms-settings:defaultapps"));
        }

        private void BuildNetworkSettings()
        {
            BeginSettingsGroup("Connection and preloading", "SettingsNetworkGroup");
            string[] modes = { "Standard loading", "Extended preloading" };
            AddSettingsField("Loading mode", SettingsChoice("SettingsNetworkLoading", modes,
                Math.Max(0, Array.IndexOf(modes, cachePrefetchMode)), index => ChangeLoadingMode(modes[index])));
            AddSettingsButton("Windows proxy settings", "Open Windows proxy settings", "SettingsWindowsProxy",
                () => OpenSystemSoundOrApps("ms-settings:network-proxy"));
            AddSettingsAction(SettingsNote(I18n.T("Online audio uses Windows proxy settings. Some providers can also use a detected local FlClash proxy."),
                "SettingsNetworkProxyHint"));
            BeginSettingsGroup("Website component", "SettingsWebsiteGroup");
            AddMenuSettingsCommand(backgroundMenu, false);
            AddMenuSettingsCommand(browserMenu, false);
        }

        private void BuildAudioSettings()
        {
            BeginSettingsGroup("Output", "SettingsAudioGroup");
            var device = SettingsNote(I18n.T("Windows default output device"), "SettingsDefaultAudioOutput");
            var sharedFormat = SettingsNote("—", "SettingsDefaultAudioFormat");
            AddSettingsField("Playback device", device);
            AddSettingsField("Current audio format", sharedFormat);
            AddSettingsButton("Audio devices and per-app output", "Open Windows sound settings", "SettingsSystemSound",
                () => OpenSystemSoundOrApps("ms-settings:sound"));
            AddSettingsButton("Audio properties and advanced formats", "Open the Sound control panel", "SettingsSystemSoundPanel",
                () => OpenSystemSoundOrApps("mmsys.cpl"));
            var volume = new TrackBar { Name = "SettingsPlaybackVolume", Minimum = 0, Maximum = 100,
                Value = playbackVolume.Value, AutoSize = false, Height = DesignPixels(30), TickStyle = TickStyle.None };
            volume.ValueChanged += delegate { if (playbackVolume.Value != volume.Value) playbackVolume.Value = volume.Value; };
            AddSettingsField("Volume", volume);
            var buffer = new NumericUpDown { Name = "SettingsBufferTarget", Minimum = 0, Maximum = OnlinePlayer.MaximumNativeBufferingTargetMs,
                Increment = 250, Value = Math.Max(0, Math.Min(OnlinePlayer.MaximumNativeBufferingTargetMs, desktop.NativeBufferingMs)) };
            buffer.Validated += delegate
            {
                int previous = desktop.NativeBufferingMs, chosen = (int)buffer.Value;
                if (previous == chosen) return;
                desktop.NativeBufferingMs = chosen;
                if (SaveSettings()) player.SetNativeBufferingTargetMs(chosen);
                else { desktop.NativeBufferingMs = previous; buffer.Value = previous; ShowSettingsSaveError(); }
            };
            AddSettingsField("Native playback buffer (ms)", buffer, "Buffer changes apply when the next native track opens.");
        }

        private bool readingAudioOutput;

        private async void RefreshSettingsAudioOutput()
        {
            if (readingAudioOutput || closing || settingsHighlightedSection != SettingsSection.Audio || !SettingsPageVisible) return;
            var name = FindSettingsControl<Label>("SettingsDefaultAudioOutput");
            var format = FindSettingsControl<Label>("SettingsDefaultAudioFormat");
            if (name == null || format == null) return;
            readingAudioOutput = true;
            try
            {
                var output = await System.Threading.Tasks.Task.Run(() => WindowsAudioOutput.ReadDefault());
                if (name.IsDisposed || format.IsDisposed || closing) return;
                name.Text = output != null && !String.IsNullOrWhiteSpace(output.Name) ?
                    output.Name : I18n.T("Windows default output device");
                format.Text = output != null && output.SampleRate.HasValue && output.BitDepth.HasValue && output.ChannelCount.HasValue ?
                    I18n.T("{0} Hz · {1} bits · {2} channels", output.SampleRate.Value, output.BitDepth.Value, output.ChannelCount.Value) : "—";
            }
            finally { readingAudioOutput = false; }
        }

        private void BuildPlaybackEffectsSettings()
        {
            BeginSettingsGroup("Sound effects", "SettingsEffectsGroup");
            var balance = new TrackBar { Name = "SettingsNativeBalance", Minimum = -100, Maximum = 100, TickFrequency = 50,
                SmallChange = 5, LargeChange = 10, Value = Math.Max(-100, Math.Min(100, desktop.NativeBalance)),
                AutoSize = false, Height = DesignPixels(38) };
            balance.ValueChanged += delegate { player.SetNativeBalance(balance.Value); };
            balance.Validated += delegate { SaveNativeBalance(balance.Value); };
            balance.MouseUp += delegate { SaveNativeBalance(balance.Value); };
            AddSettingsField("Native stereo balance", balance, "Stereo balance applies to the native Windows audio player.");
            AddSettingsButton(null, "Center balance", "SettingsResetNativeBalance", delegate
            {
                balance.Value = 0;
                SaveNativeBalance(0);
            });
        }

        private void SaveNativeBalance(int value)
        {
            int previous = desktop.NativeBalance;
            if (value == previous) return;
            desktop.NativeBalance = value;
            if (SaveSettings()) return;
            desktop.NativeBalance = previous;
            player.SetNativeBalance(previous);
            RebuildSettingsPage();
            ShowSettingsSaveError();
        }

        private void OpenSystemSoundOrApps(string target)
        {
            try { OpenWindowsSettings(target); }
            catch (System.ComponentModel.Win32Exception) { ShowSettingsSaveError(); }
        }

        private void BuildAboutSettings()
        {
            BeginSettingsGroup("About YRT Music", "SettingsProductGroup");
            AddSettingsField("Version", SettingsNote(ReleaseHistory.CurrentVersion, "SettingsCurrentVersion"));
            string date = ReleaseHistory.CurrentFormalDate;
            AddSettingsField("Formal release", SettingsNote(String.IsNullOrEmpty(date) ? I18n.T("Not yet formally published") :
                ReleaseHistory.FormatDate(date), "SettingsFormalRelease"));
            AddSettingsField("License", SettingsNote("MIT", "SettingsProductLicense"));
            AddSettingsButton(null, "Change log", "SettingsChangeLog",
                () => ShowTextWindow("Change log", ReleaseHistory.RenderVersionHistory(), false));
            AddSettingsButton(null, "How to use", "SettingsHelp", () => ShowTextWindow("How to use", I18n.T(I18n.HelpTextKey), false));
            AddSettingsButton("Project", "Open the GitHub project", "SettingsGitHubProject", () => OpenGitHubPage(GitHubProjectUrl));

            BeginSettingsGroup("Updates", "SettingsReleaseGroup");
            AddSettingsToggle("Automatically check for updates", "SettingsAutoUpdate", () => desktop.AutomaticUpdates,
                value => desktop.AutomaticUpdates = value, ScheduleAutomaticUpdateCheck);
            AddSettingsButton(null, "Check for updates...", "SettingsCheckRelease", async () => await CheckSettingsReleaseAsync());
            AddSettingsAction(SettingsNote("", "SettingsReleaseStatus"));
            AddSettingsButton(null, "Go to GitHub downloads", "SettingsGitHubDownloads", () => OpenGitHubPage(settingsReleaseTarget));
            var check = settingsGroup.Controls.Find("SettingsCheckRelease", true).OfType<Button>().FirstOrDefault();
            var status = settingsGroup.Controls.Find("SettingsReleaseStatus", true).OfType<Label>().FirstOrDefault();
            if (check != null) check.Enabled = !checkingSettingsRelease;
            if (status != null) status.Text = checkingSettingsRelease ? I18n.T("Checking GitHub...") :
                settingsReleaseFailed ? I18n.T("Unable to check for updates. Please try again later.") :
                settingsReleaseResult == null ? I18n.T("GitHub release status has not been checked.") : UpdateStatusText(settingsReleaseResult);
        }

        private void BuildCommandSettings()
        {
            BeginSettingsGroup("Common actions", "SettingsCommonActions");
            var actions = new FlowLayoutPanel { AutoSize = true, WrapContents = true, Dock = DockStyle.Fill,
                Margin = Padding.Empty, Tag = "card" };
            AddSettingsAction(actions);
            foreach (ToolStripMenuItem group in menu.Items.OfType<ToolStripMenuItem>())
            {
                if (group.Name != "WorkspaceFileCommands" && group.Name != "WorkspaceEditCommands" &&
                    group.Name != "WorkspaceViewCommands") continue;
                foreach (ToolStripMenuItem command in group.DropDownItems.OfType<ToolStripMenuItem>())
                {
                    if (command.HasDropDownItems || command == backgroundMenu ||
                        command == chooseDirectoryMenu || command == openDirectoryMenu || command == downloadMenu ||
                        command == retryMenu) continue;
                    AddMenuSettingsCommand(command, command != refreshSearchMenu && command.Name != "WorkspaceExitCommand", actions);
                }
            }
        }

        private void AddMenuSettingsCommand(ToolStripMenuItem command, bool goToLibrary, FlowLayoutPanel actions = null)
        {
            string label;
            if (!menuTexts.TryGetValue(command, out label)) return;
            var button = SettingsButton(label, String.IsNullOrEmpty(command.Name) ? "SettingsCommand" : "Settings" + command.Name);
            button.Anchor = AnchorStyles.Left;
            button.Text = button.Text.Replace("&", "");
            if (command.ShortcutKeys != Keys.None)
                button.AccessibleDescription = new KeysConverter().ConvertToString(command.ShortcutKeys);
            button.Click += delegate
            {
                if (closing || IsDisposed) return;
                if (goToLibrary)
                {
                    handoffLibrarySelection = true;
                    try { ShowLibraryPage(libraryPage == "Home" || command.Name.StartsWith("WorkspaceSearchText", StringComparison.Ordinal) ? "Search" : libraryPage); }
                    finally { handoffLibrarySelection = false; }
                    UpdateActions();
                }
                if (command.Enabled) command.PerformClick();
            };
            if (actions == null) AddSettingsAction(button);
            else actions.Controls.Add(button);
        }
    }
}

