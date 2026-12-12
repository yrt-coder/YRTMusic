// YRT-GPT. Settings for Windows integration, playback and release checks.
using Microsoft.Win32;
using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace YrtMusic
{
    internal sealed class DesktopPreferences
    {
        public bool SilentStartup;
        public bool AutoPlay;
        public bool OpenLyricsOnStartup;
        public bool WarmHome = true;
        public bool StayAwake;
        public bool DisableWebMediaHardwareAcceleration;
        public bool MultimediaKeys = true;
        public bool PlaybackNotifications;
        public bool AppendOnly;
        public bool PreferDownloads = true;
        public bool UseBuiltInYouTubePlayer;
        public int NativeBalance;
        public bool AutomaticUpdates = true;
        public bool DesktopLyrics;
        public int NativeBufferingMs = OnlinePlayer.DefaultNativeBufferingTargetMs;
        public bool TwoLyricLines;
        public bool LyricOutline = true;
        public bool LyricBold = true;
        public int LyricAlignment;
        public int LyricSize = 26;
        public int LyricOpacity = 100;
        public string LyricFont = "Microsoft YaHei UI";
        public string LyricColor = "#F4CE6B";
        public string LyricNextColor = "#F7F8FC";
        public string LyricDisplay;
        public bool LyricsAboveTaskbar;
        public bool GlobalShortcuts;
        public int[] ShortcutKeys;
    }

    public sealed partial class MainForm
    {
        private const string WindowsRunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
        private const string RunValue = "YRTMusic";
        private DesktopPreferences desktop = new DesktopPreferences();
        private System.Windows.Forms.Timer automaticUpdateTimer;
        private CancellationTokenSource automaticUpdateRequest;
        private string settingsReleaseTarget = GitHubReleasesUrl;
        private UpdateCheckResult settingsReleaseResult;
        private bool checkingSettingsRelease, settingsReleaseFailed;
        private bool launchFromWindows;
        private bool keepScreenOn;
        private bool desktopSessionFeatures;
        private bool handoffLibrarySelection;

        internal void EnableDesktopSessionFeatures(bool windowsStartup)
        {
            launchFromWindows = windowsStartup;
            desktopSessionFeatures = true;
            if (launchFromWindows && desktop.SilentStartup) Opacity = 0;
            Shown += async delegate
            {
                ApplyGlobalShortcuts();
                if (launchFromWindows && desktop.SilentStartup && trayIcon != null)
                {
                    trayIcon.Visible = true;
                    Hide();
                }
                if (Opacity == 0) Opacity = 1;
                if (desktop.OpenLyricsOnStartup) ToggleLyricsDisplay();
                if (desktop.DesktopLyrics) RefreshDesktopLyricsPreference();
                ScheduleAutomaticUpdateCheck();
                if (desktop.AutoPlay && HasRetainedPlaybackQueue) await PlayRetainedQueueAsync();
            };
        }

        private string StartupCommand
        {
            get { return "\"" + Application.ExecutablePath + "\" --windows-startup"; }
        }

        private bool StartupIsEnabled()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(WindowsRunKey))
                    return key != null && String.Equals(key.GetValue(RunValue) as string, StartupCommand, StringComparison.OrdinalIgnoreCase);
            }
            catch (System.Security.SecurityException) { return false; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private void SetWindowsStartup(bool on)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(WindowsRunKey))
                {
                    if (on)
                    {
                        var existing = key.GetValue(RunValue) as string;
                        if (!String.IsNullOrEmpty(existing) && !String.Equals(existing, StartupCommand, StringComparison.OrdinalIgnoreCase))
                        {
                            if (MessageBox.Show(this, I18n.T("Use this copy of YRT Music at sign-in?"), I18n.T("YRT Music"),
                                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
                        }
                        key.SetValue(RunValue, StartupCommand, RegistryValueKind.String);
                    }
                    else if (String.Equals(key.GetValue(RunValue) as string, StartupCommand, StringComparison.OrdinalIgnoreCase))
                        key.DeleteValue(RunValue, false);
                }
            }
            catch (System.Security.SecurityException) { ShowSettingsSaveError(); }
            catch (UnauthorizedAccessException) { ShowSettingsSaveError(); }
            catch (IOException) { ShowSettingsSaveError(); }
        }

        private void ScheduleAutomaticUpdateCheck()
        {
            if (automaticUpdateTimer != null) { automaticUpdateTimer.Stop(); automaticUpdateTimer.Dispose(); automaticUpdateTimer = null; }
            if (!desktopSessionFeatures || !desktop.AutomaticUpdates || closing) return;
            automaticUpdateTimer = new System.Windows.Forms.Timer { Interval = 6000 };
            automaticUpdateTimer.Tick += async delegate
            {
                automaticUpdateTimer.Stop();
                await CheckSettingsReleaseAsync();
            };
            automaticUpdateTimer.Start();
        }

        private async Task CheckSettingsReleaseAsync()
        {
            if (checkingSettingsRelease || closing || IsDisposed) return;
            checkingSettingsRelease = true;
            settingsReleaseFailed = false;
            RefreshSettingsReleaseControls();
            var request = new CancellationTokenSource();
            automaticUpdateRequest = request;
            try
            {
                var response = updateCheckOverride == null
                    ? await new UpdateClient().CheckStableAsync(ReleaseHistory.CurrentVersion, "v" + ReleaseHistory.CurrentVersion,
                        ReleaseHistory.CurrentFormalDate, request.Token)
                    : await updateCheckOverride(request.Token);
                if (request.IsCancellationRequested) return;
                settingsReleaseResult = response;
                settingsReleaseTarget = response.StableRelease == null || response.StableRelease.ReleasePageUri == null
                    ? GitHubReleasesUrl : response.StableRelease.ReleasePageUri.AbsoluteUri;
            }
            catch (OperationCanceledException) { }
            catch (Exception) { settingsReleaseFailed = true; }
            finally
            {
                checkingSettingsRelease = false;
                automaticUpdateRequest = null;
                request.Dispose();
                if (!IsDisposed && !Disposing && !closing) RefreshSettingsReleaseControls();
            }
        }

        private void RefreshSettingsReleaseControls()
        {
            var check = FindSettingsControl<Button>("SettingsCheckRelease");
            var statusLabel = FindSettingsControl<Label>("SettingsReleaseStatus");
            if (check != null) check.Enabled = !checkingSettingsRelease;
            if (statusLabel != null)
                statusLabel.Text = checkingSettingsRelease ? I18n.T("Checking GitHub...") :
                    settingsReleaseFailed ? I18n.T("Unable to check for updates. Please try again later.") :
                    settingsReleaseResult == null ? I18n.T("GitHub release status has not been checked.") : UpdateStatusText(settingsReleaseResult);
        }

        private void ApplyPlaybackPower(PlaybackSnapshot snapshot)
        {
            bool active = desktop.StayAwake && snapshot != null && (snapshot.State == "Playing" || snapshot.State == "Buffering");
            if (active == keepScreenOn) return;
            SetThreadExecutionState(active ? 0x80000003u : 0x80000000u);
            keepScreenOn = active;
        }

        private void DisposeDesktopPreferences()
        {
            if (keepScreenOn) SetThreadExecutionState(0x80000000u);
            if (automaticUpdateTimer != null) { automaticUpdateTimer.Dispose(); automaticUpdateTimer = null; }
            if (automaticUpdateRequest != null) automaticUpdateRequest.Cancel();
            DisposeDesktopLyrics();
            UnregisterGlobalShortcuts();
            menu.Dispose();
        }

        [DllImport("kernel32.dll")]
        private static extern uint SetThreadExecutionState(uint flags);

        private static void OpenWindowsSettings(string target)
        {
            Process.Start(new ProcessStartInfo(target) { UseShellExecute = true });
        }
    }
}

