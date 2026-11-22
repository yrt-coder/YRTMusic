// YRT-GPT. Optional desktop lyrics with independent layout and the existing lyric resolver.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private DesktopLyricsOverlay desktopLyricsOverlay;
        private CancellationTokenSource desktopLyricsRequest;
        private LyricsTimeline desktopLyricsTimeline;
        private string desktopLyricTrack;
        private long announcedPlayback = -1;

        private void BuildDesktopLyricsSettings()
        {
            BeginSettingsGroup("Desktop lyrics", "SettingsDesktopLyrics");
            AddSettingsToggle("Show desktop lyrics", "SettingsShowDesktopLyrics", () => desktop.DesktopLyrics,
                value => desktop.DesktopLyrics = value, RefreshDesktopLyricsPreference);
            AddSettingsToggle("Show the next line", "SettingsTwoLyricLines", () => desktop.TwoLyricLines,
                value => desktop.TwoLyricLines = value, RefreshDesktopLyricsPreference);
            AddSettingsField("Alignment", SettingsChoice("SettingsLyricAlignment",
                new[] { "Centered", "Align left", "Align right" }, Math.Max(0, Math.Min(2, desktop.LyricAlignment)),
                index => SaveLyricStyle(() => desktop.LyricAlignment, x => desktop.LyricAlignment = x, index)));

            string[] fonts = { "Microsoft YaHei UI", "Segoe UI", "Meiryo", "SimSun" };
            AddSettingsField("Font", SettingsChoice("SettingsLyricFont", fonts, Math.Max(0, Array.IndexOf(fonts, desktop.LyricFont)),
                index => SaveLyricStyle(() => desktop.LyricFont, x => desktop.LyricFont = x, fonts[index])));
            int[] sizes = { 18, 22, 26, 30, 34, 38, 42, 48 };
            AddSettingsField("Font size", SettingsChoice("SettingsLyricSize", sizes.Select(x => x + " pt").ToArray(),
                Array.IndexOf(sizes, desktop.LyricSize), index => SaveLyricStyle(() => desktop.LyricSize, x => desktop.LyricSize = x, sizes[index])));
            AddSettingsButton("Current line color", "Choose color...", "SettingsLyricColor",
                () => PickDesktopLyricColor(() => desktop.LyricColor, value => desktop.LyricColor = value));
            AddSettingsButton("Next line color", "Choose color...", "SettingsLyricNextColor",
                () => PickDesktopLyricColor(() => desktop.LyricNextColor, value => desktop.LyricNextColor = value));
            AddSettingsToggle("Outline text", "SettingsLyricOutline", () => desktop.LyricOutline,
                value => desktop.LyricOutline = value, RefreshDesktopLyricsPreference);
            AddSettingsToggle("Bold text", "SettingsLyricBold", () => desktop.LyricBold,
                value => desktop.LyricBold = value, RefreshDesktopLyricsPreference);
            int[] opacities = { 25, 50, 65, 80, 90, 100 };
            AddSettingsField("Text opacity", SettingsChoice("SettingsLyricOpacity", opacities.Select(x => x + "%").ToArray(),
                Array.IndexOf(opacities, desktop.LyricOpacity), index => SaveLyricStyle(() => desktop.LyricOpacity, x => desktop.LyricOpacity = x, opacities[index])));
            Screen[] screens = Screen.AllScreens;
            AddSettingsField("Display", SettingsChoice("SettingsLyricDisplay",
                new[] { "Same display as YRT Music" }.Concat(screens.Select(screen => screen.DeviceName + " · " + screen.Bounds.Width + " × " + screen.Bounds.Height)).ToArray(),
                1 + Array.FindIndex(screens, x => x.DeviceName == desktop.LyricDisplay),
                index => SaveLyricStyle(() => desktop.LyricDisplay, x => desktop.LyricDisplay = x, index == 0 ? null : screens[index - 1].DeviceName)));
            AddSettingsToggle("Allow lyrics over the taskbar", "SettingsLyricsCoverTaskbar", () => desktop.LyricsAboveTaskbar,
                value => desktop.LyricsAboveTaskbar = value, RefreshDesktopLyricsPreference);
            AddSettingsButton(null, "Restore defaults", "SettingsDesktopLyricsReset", ResetDesktopLyricStyle);
        }

        private void SaveLyricStyle<T>(Func<T> read, Action<T> set, T value)
        {
            T previous = read();
            set(value);
            if (SaveSettings()) { RefreshDesktopLyricsPreference(); return; }
            set(previous);
            RebuildSettingsPage();
            ShowSettingsSaveError();
        }

        private void ResetDesktopLyricStyle()
        {
            var previous = desktop;
            var temporary = new DesktopPreferences();
            CopyGeneralDesktopPreferences(previous, temporary);
            desktop = temporary;
            if (!SaveSettings()) { desktop = previous; ShowSettingsSaveError(); return; }
            RefreshDesktopLyricsPreference();
            RebuildSettingsPage();
        }

        private static void CopyGeneralDesktopPreferences(DesktopPreferences from, DesktopPreferences to)
        {
            to.SilentStartup = from.SilentStartup;
            to.AutoPlay = from.AutoPlay;
            to.OpenLyricsOnStartup = from.OpenLyricsOnStartup;
            to.WarmHome = from.WarmHome;
            to.StayAwake = from.StayAwake;
            to.DisableWebMediaHardwareAcceleration = from.DisableWebMediaHardwareAcceleration;
            to.MultimediaKeys = from.MultimediaKeys;
            to.PlaybackNotifications = from.PlaybackNotifications;
            to.AppendOnly = from.AppendOnly;
            to.PreferDownloads = from.PreferDownloads;
            to.NativeBalance = from.NativeBalance;
            to.AutomaticUpdates = from.AutomaticUpdates;
            to.NativeBufferingMs = from.NativeBufferingMs;
            to.GlobalShortcuts = from.GlobalShortcuts;
            to.ShortcutKeys = from.ShortcutKeys;
            to.DesktopLyrics = from.DesktopLyrics;
        }

        private void PickDesktopLyricColor(Func<string> read, Action<string> set)
        {
            using (var dialog = new ColorDialog { Color = DesktopLyricsOverlay.SafeColor(read(), Color.White), FullOpen = true })
                if (dialog.ShowDialog(this) == DialogResult.OK) SaveLyricStyle(read, set, ColorTranslator.ToHtml(dialog.Color));
        }

        private void RefreshDesktopLyricsPreference()
        {
            if (!desktop.DesktopLyrics) { DisposeDesktopLyrics(); return; }
            if (desktopLyricsOverlay == null || desktopLyricsOverlay.IsDisposed)
                desktopLyricsOverlay = new DesktopLyricsOverlay();
            var target = Screen.AllScreens.FirstOrDefault(screen => screen.DeviceName == desktop.LyricDisplay) ?? Screen.FromControl(this);
            desktopLyricsOverlay.Apply(desktop, target);
            ObserveDesktopPlayback(playback);
        }

        private async void ObserveDesktopPlayback(PlaybackSnapshot snapshot)
        {
            if (snapshot != null && currentTrack != null && desktop.PlaybackNotifications && trayIcon != null &&
                snapshot.State == "Playing" && announcedPlayback != snapshot.Generation)
            {
                announcedPlayback = snapshot.Generation;
                trayIcon.ShowBalloonTip(3000, I18n.T("YRT Music"), currentTrack.Title ?? "", ToolTipIcon.None);
            }
            var overlay = desktopLyricsOverlay;
            if (overlay == null || overlay.IsDisposed) return;
            if (snapshot == null || currentTrack == null || snapshot.State == "Stopped" || snapshot.State == "Ended" || snapshot.State == "Failed")
            {
                overlay.Hide();
                return;
            }

            var track = currentTrack;
            string identity = ItemKey(track);
            if (String.Equals(identity, desktopLyricTrack, StringComparison.Ordinal))
            {
                RenderDesktopLyric(snapshot);
                return;
            }

            if (desktopLyricsRequest != null) desktopLyricsRequest.Cancel();
            desktopLyricTrack = identity;
            desktopLyricsTimeline = null;
            RenderDesktopLyric(snapshot);
            var pending = new CancellationTokenSource();
            desktopLyricsRequest = pending;
            try
            {
                var result = await ResolveDisplayedLyricsAsync(track, audioCacheRoot ?? Path.Combine(dataDir, "LyricsCache"), pending.Token);
                if (pending.IsCancellationRequested || !ReferenceEquals(pending, desktopLyricsRequest) || closing) return;
                desktopLyricsTimeline = result;
                RenderDesktopLyric(playback);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) { DebugDesktopLyricsFailure(e); }
            finally
            {
                if (ReferenceEquals(pending, desktopLyricsRequest)) desktopLyricsRequest = null;
                pending.Dispose();
            }
        }

        private void DebugDesktopLyricsFailure(Exception e)
        { System.Diagnostics.Debug.WriteLine(e.GetType().Name); }

        private void RenderDesktopLyric(PlaybackSnapshot snapshot)
        {
            if (snapshot == null || currentTrack == null || desktopLyricsOverlay == null) return;
            var timeline = desktopLyricsTimeline;
            int cue = timeline == null ? -1 : timeline.CueAt(snapshot.PositionSeconds);
            string current = currentTrack.Title, next = "";
            if (timeline != null && cue >= 0)
            {
                current = timeline.Text.Substring(timeline.CueStart(cue), timeline.CueLength(cue));
                if (cue + 1 < timeline.CueCount)
                    next = timeline.Text.Substring(timeline.CueStart(cue + 1), timeline.CueLength(cue + 1));
            }
            desktopLyricsOverlay.SetLines(current, next);
            if (!desktopLyricsOverlay.Visible && snapshot.State != "Stopped" && snapshot.State != "Failed" && snapshot.State != "Ended")
                desktopLyricsOverlay.Show();
        }

        private void DisposeDesktopLyrics()
        {
            if (desktopLyricsRequest != null) { desktopLyricsRequest.Cancel(); desktopLyricsRequest = null; }
            if (desktopLyricsOverlay != null) { desktopLyricsOverlay.Dispose(); desktopLyricsOverlay = null; }
            desktopLyricsTimeline = null;
            desktopLyricTrack = null;
        }

        private sealed class DesktopLyricsOverlay : Form
        {
            private DesktopPreferences options;
            private string primary, secondary;

            internal DesktopLyricsOverlay()
            {
                Name = "YrtDesktopLyrics";
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                ShowInTaskbar = false;
                TopMost = true;
                BackColor = TransparencyKey = Color.Magenta;
                DoubleBuffered = true;
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override CreateParams CreateParams
            {
                get { var options = base.CreateParams; options.ExStyle |= 0x080000A0; return options; }
            }

            internal static Color SafeColor(string value, Color fallback)
            {
                try { return String.IsNullOrWhiteSpace(value) ? fallback : ColorTranslator.FromHtml(value); }
                catch (Exception error) { if (error is ArgumentException || error is FormatException) return fallback; throw; }
            }

            internal void Apply(DesktopPreferences preferences, Screen screen)
            {
                options = preferences;
                Opacity = Math.Max(.25, Math.Min(1, preferences.LyricOpacity / 100.0));
                Rectangle area = preferences.LyricsAboveTaskbar ? screen.Bounds : screen.WorkingArea;
                int height = Math.Min(area.Height / 3, Math.Max(70, options.LyricSize * (preferences.TwoLyricLines ? 5 : 3)));
                Bounds = new Rectangle(area.X + area.Width / 20, area.Bottom - height - 18, area.Width * 9 / 10, height);
                Invalidate();
            }

            internal void SetLines(string current, string next)
            {
                if (String.Equals(primary, current) && String.Equals(secondary, next)) return;
                primary = current;
                secondary = next;
                Invalidate();
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                base.OnPaint(e);
                if (options == null) return;
                var graphics = e.Graphics;
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                float size = Math.Max(14, Math.Min(60, options.LyricSize)) * graphics.DpiY / 72;
                int lineHeight = options.TwoLyricLines ? ClientSize.Height / 2 : ClientSize.Height;
                using (var font = new Font(options.LyricFont ?? "Microsoft YaHei UI", 12,
                    options.LyricBold ? FontStyle.Bold : FontStyle.Regular))
                using (var format = new StringFormat { Alignment = options.LyricAlignment == 1 ? StringAlignment.Near :
                    options.LyricAlignment == 2 ? StringAlignment.Far : StringAlignment.Center,
                    LineAlignment = StringAlignment.Center, Trimming = StringTrimming.EllipsisCharacter, FormatFlags = StringFormatFlags.NoWrap })
                {
                    DrawLine(graphics, font, format, primary, size, 0, lineHeight, SafeColor(options.LyricColor, Color.Gold));
                    if (options.TwoLyricLines)
                        DrawLine(graphics, font, format, secondary, size * .82f, lineHeight, lineHeight, SafeColor(options.LyricNextColor, Color.White));
                }
            }

            private void DrawLine(Graphics graphics, Font font, StringFormat format, string text, float size, int y, int lineHeight, Color color)
            {
                if (String.IsNullOrWhiteSpace(text) || ClientSize.Width < 25 || lineHeight <= 0) return;
                using (var shape = new GraphicsPath())
                using (var fill = new SolidBrush(color))
                using (var edge = new Pen(Color.FromArgb(215, 13, 15, 20), 3) { LineJoin = LineJoin.Round })
                {
                    shape.AddString(text, font.FontFamily, (int)font.Style, size,
                        new RectangleF(12, y, ClientSize.Width - 24, lineHeight), format);
                    if (options.LyricOutline) graphics.DrawPath(edge, shape);
                    graphics.FillPath(fill, shape);
                }
            }
        }
    }
}

