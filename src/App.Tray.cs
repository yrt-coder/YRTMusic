// YRT-GPT. Keep the player alive when the user closes its window.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private bool minimizeOnClose = true, exitRequested;
        private FormWindowState stateBeforeTray;
        private NotifyIcon trayIcon;
        private ContextMenuStrip trayMenu;
        private TrayMenuCommand trayOpen, trayExit, trayLyrics, traySettings;
        private ToolStripControlHost trayHost;
        private TrayPlaybackControls trayControls;
        private ThemePalette trayPalette;
        private int trayDpi;

        private void InitializeTray()
        {
            trayOpen = new TrayMenuCommand("TrayRestore");
            trayExit = new TrayMenuCommand("TrayExit");
            trayLyrics = new TrayMenuCommand("TrayLyrics");
            traySettings = new TrayMenuCommand("TraySettings");
            trayControls = new TrayPlaybackControls();
            trayHost = new ToolStripControlHost(trayControls)
            {
                Name = "TrayNowPlayingHost", AutoSize = false, Margin = Padding.Empty
            };
            trayMenu = new TrayDropDown(trayControls) { Name = "TrayMenu" };
            trayMenu.Items.AddRange(new ToolStripItem[]
            {
                trayHost, trayLyrics, new ToolStripSeparator(), traySettings,
                new ToolStripSeparator(), trayOpen, trayExit
            });
            trayIcon = new NotifyIcon { Icon = Icon, ContextMenuStrip = trayMenu };
            Shown += delegate
            {
                BeginInvoke((MethodInvoker)delegate
                {
                    if (!closing && trayIcon != null) trayIcon.Visible = true;
                });
            };
            Resize += delegate
            {
                if (Visible && WindowState != FormWindowState.Minimized) stateBeforeTray = WindowState;
            };
            trayMenu.Opening += delegate
            {
                ApplyTrayAppearance();
                RefreshTrayPlaybackCore();
            };
            trayControls.DpiChangedAfterParent += delegate { ApplyTrayAppearance(); };
            trayControls.Previous.Click += async delegate { await NavigatePlaybackAsync(-1); };
            trayControls.PlayPause.Click += async delegate
            {
                await TogglePlaybackAsync();
                RefreshTrayPlayback();
            };
            trayControls.Next.Click += async delegate { await NavigatePlaybackAsync(1); };
            trayControls.Favorite.Click += delegate
            {
                MusicItem song = currentTrack;
                if (song != null) ToggleLiked(song);
                RefreshTrayPlayback();
            };
            trayControls.Mode.Click += delegate
            {
                SetPlaybackMode(playbackMode == PlaybackMode.RepeatList ? PlaybackMode.Order : playbackMode + 1);
                RefreshTrayPlayback();
            };
            trayControls.Volume.ValueChanged += delegate
            {
                if (playbackVolume.Value != trayControls.Volume.Value)
                    playbackVolume.Value = trayControls.Volume.Value;
            };
            playbackVolume.ValueChanged += delegate { RefreshTrayPlayback(); };
            trayLyrics.Click += delegate
            {
                if (!lyricsDisplayOpen) ToggleLyricsDisplay();
                RestoreFromTray();
                if (lyricsClose != null) lyricsClose.Focus();
            };
            traySettings.Click += delegate
            {
                RestoreFromTray();
                ShowSettingsPage(settingsSection);
            };
            trayOpen.Click += delegate { RestoreFromTray(); };
            trayExit.Click += delegate { RequestExit(); };
            trayIcon.MouseDoubleClick += delegate(object sender, MouseEventArgs e)
            { if (e.Button == MouseButtons.Left) RestoreFromTray(); };
            RefreshTrayLanguage();
        }

        private void RefreshTrayLanguage()
        {
            if (trayIcon == null) return;
            trayIcon.Text = I18n.T("YRT Music");
            trayOpen.Text = I18n.T("Open YRT Music");
            trayExit.Text = I18n.T("Exit YRT Music");
            trayLyrics.Text = I18n.T("Show lyrics");
            traySettings.Text = I18n.T("Settings");
            trayControls.ConfigureText(I18n.T("Previous track"), I18n.T("Next track"),
                I18n.T("Mute"), I18n.T("Unmute"));
            RefreshTrayPlayback();
        }

        private void RefreshTrayPlayback()
        {
            if (trayMenu != null && trayMenu.Visible) RefreshTrayPlaybackCore();
        }

        private void RefreshTrayPlaybackCore()
        {
            if (closing || IsDisposed || Disposing || trayControls == null) return;
            PlaybackSnapshot snapshot = playback ?? player.Current;
            string state = snapshot == null ? "" : snapshot.State;
            bool pause = openingPreview || state == "Playing" || state == "Buffering";
            MusicItem song = currentTrack;
            string title = song == null || String.IsNullOrWhiteSpace(song.Title)
                ? snapshot == null ? "" : snapshot.Title : song.Title;
            bool favorite = song != null && library != null && library.IsFavorite(song);
            trayControls.SetPlayback(
                String.IsNullOrWhiteSpace(title) ? I18n.T("Nothing playing") : title,
                pause, I18n.T(openingPreview ? "Cancel opening" : pause ? "Pause" : "Play"),
                openingPreview || pause || state == "Paused" || song != null ||
                    SelectedPlaybackItem() != null || HasRetainedPlaybackQueue,
                CanNavigatePlayback(-1), CanNavigatePlayback(1), song != null && library != null,
                favorite, I18n.T(favorite ? "Unlike" : "Like"), PlaybackModeGlyph(playbackMode),
                I18n.T("Playback mode") + " · " + I18n.T(PlaybackModeLabel(playbackMode)));
            trayControls.SetVolume(playbackVolume.Value, I18n.T("Volume {0}%", playbackVolume.Value));
        }

        private void ApplyTrayAppearance()
        {
            if (trayMenu == null || trayMenu.IsDisposed || closing) return;
            int dpi = trayControls.DeviceDpi;
            if (trayPalette == palette && trayDpi == dpi) return;
            trayDpi = dpi;
            trayPalette = palette;
            trayControls.ApplyAppearance(palette, dpi);
            bool highContrast = SystemInformation.HighContrast;
            Func<int, int> px = unit => (int)Math.Round(unit * dpi / 96d);
            int side = px(15);
            Color ink = highContrast ? SystemColors.MenuText : palette.Muted;
            Color exitInk = highContrast ? SystemColors.MenuText : palette.Error;
            trayMenu.SuspendLayout();
            try
            {
                int width = trayControls.Width;
                trayMenu.Padding = new Padding(1, px(1), 1, px(2));
                trayMenu.BackColor = trayControls.BackColor;
                trayMenu.Renderer = new TrayMenuRenderer(
                    highContrast ? SystemColors.MenuText : palette.Border, px(14));
                trayHost.Size = trayControls.Size;
                foreach (ToolStripItem item in trayMenu.Items)
                {
                    var command = item as TrayMenuCommand;
                    if (command != null)
                        command.ApplyAppearance(dpi, width, palette, item == trayExit);
                    else if (item is ToolStripSeparator)
                    {
                        item.AutoSize = false;
                        item.Margin = Padding.Empty;
                        item.Size = new Size(width, px(4));
                    }
                }
            }
            finally { trayMenu.ResumeLayout(true); }
            SetTrayImage(trayLyrics, PlayerArt.MenuIcon(PlayerGlyph.Lyrics, side, ink));
            SetTrayImage(traySettings, PlayerArt.MenuIcon(PlayerGlyph.Settings, side, ink));
            SetTrayImage(trayOpen, PlayerArt.MenuIcon(PlayerGlyph.Home, side, ink));
            var exitImage = new Bitmap(side, side);
            using (Graphics canvas = Graphics.FromImage(exitImage))
            using (var pen = new Pen(exitInk, Math.Max(1, side / 12f)) { StartCap = LineCap.Round, EndCap = LineCap.Round })
            {
                canvas.SmoothingMode = SmoothingMode.AntiAlias;
                canvas.DrawEllipse(pen, side * .1f, side * .1f, side * .8f, side * .8f);
                canvas.DrawLine(pen, side * .5f, side * .29f, side * .5f, side * .53f);
                canvas.DrawLine(pen, side * .5f, side * .69f, side * .5f, side * .71f);
            }
            SetTrayImage(trayExit, exitImage);
        }

        private static void SetTrayImage(ToolStripMenuItem item, Image next)
        {
            Image previous = item.Image;
            item.ImageScaling = ToolStripItemImageScaling.None;
            item.Image = next;
            if (previous != null) previous.Dispose();
        }

        private bool TryCloseToTray(FormClosingEventArgs e)
        {
            if (e.CloseReason != CloseReason.UserClosing || exitRequested || closing || finalClose ||
                !minimizeOnClose || trayIcon == null) return false;
            e.Cancel = true;
            if (!Visible) return true;
            if (WindowState != FormWindowState.Minimized) stateBeforeTray = WindowState;
            trayIcon.Visible = true;
            Hide();
            return true;
        }

        private void RestoreFromTray()
        {
            if (closing || IsDisposed || Disposing) return;
            if (!Visible || WindowState == FormWindowState.Minimized)
            {
                WindowState = stateBeforeTray;
                Show();
            }
            Activate();
            ShowPendingLyricsNotice();
        }

        private void RequestExit()
        {
            if (IsDisposed || Disposing) return;
            exitRequested = true;
            Close();
        }

        private void DisposeTray()
        {
            if (trayIcon == null) return;
            trayIcon.Visible = false;
            trayIcon.Dispose();
            trayIcon = null;
            foreach (ToolStripMenuItem action in new[] { trayOpen, trayExit, trayLyrics, traySettings })
                SetTrayImage(action, null);
            trayMenu.Dispose();
            trayMenu = null;
            trayControls = null;
        }
    }
}
