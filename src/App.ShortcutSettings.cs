// YRT-GPT. Optional Windows media shortcuts and in-app seeking keys.
using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private const int ShortcutFirstId = 0x5100;
        private static readonly string[] ShortcutActions = { "Play / pause", "Previous track", "Next track",
            "Increase volume", "Decrease volume", "Like the current track", "Show or hide YRT Music",
            "Show or hide desktop lyrics", "Seek backward 5 seconds", "Seek forward 5 seconds" };
        private static readonly Keys[] DefaultShortcuts = { Keys.Control | Keys.Alt | Keys.F5, Keys.Control | Keys.Alt | Keys.Left,
            Keys.Control | Keys.Alt | Keys.Right, Keys.Control | Keys.Alt | Keys.Up, Keys.Control | Keys.Alt | Keys.Down,
            Keys.Control | Keys.Alt | Keys.V, Keys.Control | Keys.Alt | Keys.Q, Keys.Control | Keys.Alt | Keys.W,
            Keys.Control | Keys.Left, Keys.Control | Keys.Right };
        private const int GlobalShortcutCount = 8;
        private readonly HashSet<int> activeShortcutIds = new HashSet<int>();
        private readonly HashSet<int> conflictShortcutIds = new HashSet<int>();

        private Keys ShortcutFor(int index)
        {
            var current = desktop.ShortcutKeys;
            return current != null && current.Length == DefaultShortcuts.Length ? (Keys)current[index] : DefaultShortcuts[index];
        }

        private void BuildShortcutSettings()
        {
            BeginSettingsGroup("Keyboard shortcuts", "SettingsShortcutGroup");
            AddSettingsToggle("Enable global shortcuts", "SettingsGlobalShortcuts", () => desktop.GlobalShortcuts,
                enabled => desktop.GlobalShortcuts = enabled, ApplyGlobalShortcuts);
            AddSettingsButton(null, "Restore defaults", "SettingsResetShortcuts", delegate
            {
                var previous = desktop.ShortcutKeys;
                desktop.ShortcutKeys = null;
                if (!SaveSettings()) { desktop.ShortcutKeys = previous; ShowSettingsSaveError(); return; }
                ApplyGlobalShortcuts();
                RebuildSettingsPage();
            });

            for (int i = 0; i < ShortcutActions.Length; i++)
            {
                int index = i;
                var editor = new TextBox { Name = "SettingsShortcut" + i, ReadOnly = true, ShortcutsEnabled = false };
                UpdateShortcutEditor(editor, index);
                editor.Enter += delegate { UnregisterGlobalShortcuts(); };
                editor.Leave += delegate { ApplyGlobalShortcuts(); };
                editor.KeyDown += delegate(object sender, KeyEventArgs e)
                {
                    if (e.KeyCode == Keys.Tab || e.KeyCode == Keys.Escape) return;
                    e.Handled = e.SuppressKeyPress = true;
                    if (e.KeyCode == Keys.ControlKey || e.KeyCode == Keys.ShiftKey || e.KeyCode == Keys.Menu) return;
                    if (e.Modifiers == Keys.None || index < GlobalShortcutCount && (e.Modifiers & (Keys.Control | Keys.Alt)) == Keys.None)
                    {
                        editor.Text = I18n.T("Use a key with Ctrl or Alt");
                        return;
                    }
                    if (Enumerable.Range(0, DefaultShortcuts.Length).Any(n => n != index && ShortcutFor(n) == e.KeyData))
                    {
                        editor.Text = I18n.T("Shortcut conflict");
                        return;
                    }
                    var previous = desktop.ShortcutKeys;
                    var updated = Enumerable.Range(0, DefaultShortcuts.Length).Select(n => (int)ShortcutFor(n)).ToArray();
                    updated[index] = (int)e.KeyData;
                    desktop.ShortcutKeys = updated;
                    if (!SaveSettings()) { desktop.ShortcutKeys = previous; ShowSettingsSaveError(); }
                    UpdateShortcutEditor(editor, index);
                };
                AddSettingsField(ShortcutActions[i], editor);
            }
        }

        private void UpdateShortcutEditor(TextBox editor, int index)
        {
            editor.Text = new KeysConverter().ConvertToString(ShortcutFor(index));
            if (conflictShortcutIds.Contains(index)) editor.Text += " · " + I18n.T("Shortcut conflict");
        }

        private void ApplyGlobalShortcuts()
        {
            UnregisterGlobalShortcuts();
            conflictShortcutIds.Clear();
            if (desktopSessionFeatures && desktop.GlobalShortcuts && IsHandleCreated && !closing)
            {
                for (int n = 0; n < GlobalShortcutCount; n++)
                {
                    Keys key = ShortcutFor(n);
                    uint modifiers = 0x4000;
                    if ((key & Keys.Alt) != 0) modifiers |= 1;
                    if ((key & Keys.Control) != 0) modifiers |= 2;
                    if ((key & Keys.Shift) != 0) modifiers |= 4;
                    if (RegisterHotKey(Handle, ShortcutFirstId + n, modifiers, (uint)(key & Keys.KeyCode)))
                        activeShortcutIds.Add(n);
                    else conflictShortcutIds.Add(n);
                }
            }
            for (int i = 0; i < ShortcutActions.Length; i++)
            {
                var editor = FindSettingsControl<TextBox>("SettingsShortcut" + i);
                if (editor != null) UpdateShortcutEditor(editor, i);
            }
        }

        private void UnregisterGlobalShortcuts()
        {
            if (IsHandleCreated)
                foreach (int index in activeShortcutIds) UnregisterHotKey(Handle, ShortcutFirstId + index);
            activeShortcutIds.Clear();
        }

        private bool HandleSettingsHotkey(ref Message message)
        {
            if (closing) return false;
            if (message.Msg == 0x0312)
            {
                int index = message.WParam.ToInt32() - ShortcutFirstId;
                if (!activeShortcutIds.Contains(index)) return false;
                PerformSettingsShortcut(index);
                return true;
            }
            if (message.Msg != 0x0319 || !desktop.MultimediaKeys) return false;
            int command = (int)((message.LParam.ToInt64() >> 16) & 0x0fff);
            switch (command)
            {
                case 11: PerformSettingsShortcut(2); break;
                case 12: PerformSettingsShortcut(1); break;
                case 13: StopPreview(); break;
                case 14: PerformSettingsShortcut(0); break;
                default: return false;
            }
            message.Result = new IntPtr(1);
            return true;
        }

        private bool HandleLocalPlaybackKeys(Keys key)
        {
            if (ActiveControl is TextBoxBase || SettingsPageVisible && settingsHighlightedSection == SettingsSection.Keys)
                return false;
            for (int index = GlobalShortcutCount; index < ShortcutActions.Length; index++)
                if (key == ShortcutFor(index)) { PerformSettingsShortcut(index); return true; }
            return false;
        }

        private async void PerformSettingsShortcut(int index)
        {
            if (closing) return;
            switch (index)
            {
                case 0: await TogglePlaybackAsync(); break;
                case 1: await NavigatePlaybackAsync(-1); break;
                case 2: await NavigatePlaybackAsync(1); break;
                case 3: playbackVolume.Value = Math.Min(100, playbackVolume.Value + 5); break;
                case 4: playbackVolume.Value = Math.Max(0, playbackVolume.Value - 5); break;
                case 5: if (currentTrack != null) ToggleLiked(currentTrack); break;
                case 6:
                    if (Visible && WindowState != FormWindowState.Minimized && ContainsFocus) Hide();
                    else RestoreFromTray();
                    break;
                case 7:
                    bool previous = desktop.DesktopLyrics;
                    desktop.DesktopLyrics = !previous;
                    if (!SaveSettings()) { desktop.DesktopLyrics = previous; ShowSettingsSaveError(); return; }
                    RefreshDesktopLyricsPreference();
                    if (SettingsPageVisible) RebuildSettingsPage();
                    break;
                case 8: case 9:
                    if (playback == null || !playback.CanSeek || !playback.DurationSeconds.HasValue) break;
                    double target = Math.Max(0, Math.Min(playback.DurationSeconds.Value,
                        playback.PositionSeconds + (index == 8 ? -5 : 5)));
                    PrepareLyricsSeek(target);
                    player.SeekForGeneration(target, playback.Generation);
                    break;
            }
        }

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool RegisterHotKey(IntPtr window, int id, uint modifiers, uint key);
        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnregisterHotKey(IntPtr window, int id);
    }
}

