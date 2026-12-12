using Microsoft.Win32;
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private const int TaskbarPrevious = 0x7651, TaskbarPlayPause = 0x7652, TaskbarNext = 0x7653;
        private const int TaskbarCommand = 0x0111, TaskbarThumbnailClicked = 0x1800;
        private const int PreviousEnabled = 1, PlayEnabled = 2, NextEnabled = 4, ShowPause = 8, CancelOpening = 16;
        private static readonly uint taskbarButtonCreatedMessage = RegisterWindowMessage("TaskbarButtonCreated");
        private IThumbnailTaskbar taskbarPlayback;
        private int taskbarPlaybackState = -1;
        private string taskbarPlaybackLanguage;
        private Color taskbarIconInk;
        private Size taskbarIconSize;
        private bool taskbarButtonReady, taskbarToolbarRecoveryUsed;
        private int taskbarRegistrationGeneration;
        private bool TaskbarWindowVisible { get { return IsHandleCreated && ShowInTaskbar && IsWindowVisible(Handle); } }

        private bool HandleTaskbarPlaybackMessage(ref Message message)
        {
            if (HandleTaskbarPreviewMessage(ref message)) return true;
            if (taskbarButtonCreatedMessage != 0 && message.Msg == taskbarButtonCreatedMessage)
            {
                taskbarButtonReady = true;
                taskbarToolbarRecoveryUsed = false;
                ReleaseTaskbarToolbar();
                RestartTaskbarPreview();
                int generation = ++taskbarRegistrationGeneration;
                if (!TaskbarWindowVisible || !AttachTaskbarPlayback()) RegisterTaskbarToolbarAsync(generation);
                return true;
            }
            if (message.Msg == 0x031e) RestartTaskbarPreview(); // WM_DWMCOMPOSITIONCHANGED
            if (message.Msg != TaskbarCommand) return false;
            long command = message.WParam.ToInt64();
            if (((command >> 16) & 0xffff) != TaskbarThumbnailClicked) return false;
            int id = (int)(command & 0xffff);
            if (id != TaskbarPrevious && id != TaskbarPlayPause && id != TaskbarNext) return false;
            RunTaskbarPlaybackCommand(id);
            return true;
        }

        private async void RunTaskbarPlaybackCommand(int id)
        {
            if (closing || IsDisposed || Disposing || playerTransport == null) return;
            try
            {
                if (id == TaskbarPlayPause)
                {
                    if (playPause.Enabled) await TogglePlaybackAsync();
                }
                else if (id == TaskbarPrevious && previousTrack.Enabled)
                    await NavigatePlaybackAsync(-1);
                else if (id == TaskbarNext && nextTrack.Enabled)
                    await NavigatePlaybackAsync(1);
            }
            catch (Exception error)
            {
                if (!closing && !IsDisposed && !Disposing) SetStatus("Playback failed: {0}", true, error.Message);
            }
        }

        private async void RegisterTaskbarToolbarAsync(int generation)
        {
            // Explorer can announce the button while its thumbnail toolbar is still being built.
            foreach (int delay in new[] { 40, 180, 450 })
            {
                await Task.Delay(delay);
                if (generation != taskbarRegistrationGeneration || closing ||
                    !IsHandleCreated || !taskbarButtonReady || taskbarPlayback != null) return;
                if (TaskbarWindowVisible && AttachTaskbarPlayback()) return;
            }
        }

        private bool AttachTaskbarPlayback()
        {
            object instance = null;
            try
            {
                var taskbarClass = new Guid("56FDF344-FD6D-11D0-958A-006097C9A090");
                instance = Activator.CreateInstance(Type.GetTypeFromCLSID(taskbarClass, true));
                var toolbar = instance as IThumbnailTaskbar;
                if (toolbar == null || toolbar.HrInit() < 0) return false;
                taskbarIconInk = SystemTaskbarIconColor();
                taskbarIconSize = SystemTaskbarIconSize(DeviceDpi);
                int state = ReadTaskbarPlaybackState();
                if (!SendTaskbarPlaybackButtons(toolbar, true)) return false;
                taskbarPlayback = toolbar;
                taskbarPlaybackState = state;
                taskbarPlaybackLanguage = I18n.Language;
                instance = null;
                UpdateTaskbarPreviewTooltip();
                return true;
            }
            catch (ExternalException) { }
            catch (TargetInvocationException) { }
            finally { if (instance != null) Marshal.ReleaseComObject(instance); }
            return false;
        }

        private void RefreshTaskbarPlaybackAppearance()
        {
            if (taskbarPlayback == null || closing) return;
            Color ink = SystemTaskbarIconColor();
            Size size = SystemTaskbarIconSize(DeviceDpi);
            if (taskbarIconInk == ink && taskbarIconSize == size) return;
            taskbarIconInk = ink;
            taskbarIconSize = size;
            taskbarPlaybackState = -1;
            RefreshTaskbarPlayback();
        }

        private void RefreshTaskbarPlayback()
        {
            RefreshTaskbarPreview();
            if (taskbarPlayback == null || closing || !IsHandleCreated) return;
            int state = ReadTaskbarPlaybackState();
            string language = I18n.Language;
            if (taskbarPlaybackState == state && taskbarPlaybackLanguage == language) return;
            if (!SendTaskbarPlaybackButtons(taskbarPlayback, false))
            {
                ReleaseTaskbarToolbar();
                if (!taskbarToolbarRecoveryUsed && taskbarButtonReady)
                {
                    taskbarToolbarRecoveryUsed = true;
                    RegisterTaskbarToolbarAsync(++taskbarRegistrationGeneration);
                }
                return;
            }
            taskbarPlaybackState = state;
            taskbarPlaybackLanguage = language;
        }

        private bool SendTaskbarPlaybackButtons(IThumbnailTaskbar toolbar, bool add)
        {
            ThumbnailButton[] buttons = null;
            try
            {
                buttons = TaskbarPlaybackButtons();
                if (add && toolbar.ThumbBarAddButtons(Handle, (uint)buttons.Length, buttons) >= 0) return true;
                // Explorer can announce an existing taskbar button again after restoring from the tray.
                return toolbar.ThumbBarUpdateButtons(Handle, (uint)buttons.Length, buttons) >= 0;
            }
            catch (ExternalException) { return false; }
            finally { DestroyTaskbarIcons(buttons); }
        }

        private int ReadTaskbarPlaybackState()
        {
            if (playerTransport == null) return 0;
            return (previousTrack.Enabled ? PreviousEnabled : 0) |
                (playPause.Enabled ? PlayEnabled : 0) |
                (nextTrack.Enabled ? NextEnabled : 0) |
                (playPause.Glyph == PlayerGlyph.Pause ? ShowPause : 0) |
                (openingPreview ? CancelOpening : 0);
        }

        private ThumbnailButton[] TaskbarPlaybackButtons()
        {
            int state = ReadTaskbarPlaybackState();
            Size size = taskbarIconSize.IsEmpty ? SystemTaskbarIconSize(DeviceDpi) : taskbarIconSize;
            Color ink = taskbarIconInk.IsEmpty ? SystemTaskbarIconColor() : taskbarIconInk;
            var buttons = new ThumbnailButton[3];
            bool pause = (state & ShowPause) != 0;
            try
            {
                buttons[0] = BuildTaskbarButton(TaskbarPrevious, PlayerGlyph.Previous, "Previous track",
                    (state & PreviousEnabled) != 0, size, ink);
                buttons[1] = BuildTaskbarButton(TaskbarPlayPause, pause ? PlayerGlyph.Pause : PlayerGlyph.Play,
                    (state & CancelOpening) != 0 ? "Cancel opening" : pause ? "Pause" : "Play",
                    (state & PlayEnabled) != 0, size, ink);
                buttons[2] = BuildTaskbarButton(TaskbarNext, PlayerGlyph.Next, "Next track",
                    (state & NextEnabled) != 0, size, ink);
                return buttons;
            }
            catch
            {
                DestroyTaskbarIcons(buttons);
                throw;
            }
        }

        private static ThumbnailButton BuildTaskbarButton(uint id, PlayerGlyph glyph, string name, bool enabled,
            Size iconSize, Color ink)
        {
            using (var image = new Bitmap(iconSize.Width, iconSize.Height, PixelFormat.Format32bppArgb))
            {
                using (Graphics graphics = Graphics.FromImage(image))
                {
                    graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    float edge = Math.Min(iconSize.Width, iconSize.Height);
                    float glyphSize = edge * .78f;
                    PlayerArt.Draw(graphics, glyph,
                        new RectangleF((iconSize.Width - glyphSize) * .5f, (iconSize.Height - glyphSize) * .5f,
                            glyphSize, glyphSize), ink);
                }
                return new ThumbnailButton
                {
                    Mask = 0x2 | 0x4 | 0x8, // THB_ICON | THB_TOOLTIP | THB_FLAGS
                    Id = id,
                    Tooltip = I18n.T(name),
                    Flags = enabled ? 0u : 1u, // THBF_ENABLED / THBF_DISABLED
                    Icon = image.GetHicon()
                };
            }
        }

        private static Size SystemTaskbarIconSize(int dpi)
        {
            const int iconWidth = 11, iconHeight = 12; // SM_CXICON / SM_CYICON
            try
            {
                int width = GetSystemMetricsForDpi(iconWidth, (uint)dpi);
                int height = GetSystemMetricsForDpi(iconHeight, (uint)dpi);
                if (width > 0 && height > 0) return new Size(width, height);
            }
            catch (EntryPointNotFoundException) { }
            return SystemInformation.IconSize;
        }

        private static Color SystemTaskbarIconColor()
        {
            if (SystemInformation.HighContrast) return SystemColors.ControlText;
            try
            {
                using (RegistryKey key = Registry.CurrentUser.OpenSubKey(
                    @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object setting = key == null ? null : key.GetValue("SystemUsesLightTheme");
                    if (setting is int && (int)setting != 0) return Color.FromArgb(32, 32, 32);
                }
            }
            catch (SecurityException) { }
            catch (UnauthorizedAccessException) { }
            catch (IOException) { }
            return Color.FromArgb(245, 245, 245);
        }

        private static void DestroyTaskbarIcons(ThumbnailButton[] buttons)
        {
            if (buttons == null) return;
            foreach (ThumbnailButton button in buttons)
                if (button.Icon != IntPtr.Zero) DestroyIcon(button.Icon);
        }

        private void ReleaseTaskbarToolbar()
        {
            IThumbnailTaskbar toolbar = taskbarPlayback;
            taskbarPlayback = null;
            taskbarPlaybackState = -1;
            taskbarPlaybackLanguage = null;
            if (toolbar != null) Marshal.ReleaseComObject(toolbar);
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            if (!IsHandleCreated || closing) return;
            ++taskbarRegistrationGeneration;
            RestartTaskbarPreview();
            if (Visible && taskbarButtonReady)
            {
                taskbarToolbarRecoveryUsed = false;
                RegisterTaskbarToolbarAsync(taskbarRegistrationGeneration);
            }
            else if (!Visible) ReleaseTaskbarToolbar();
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            ++taskbarRegistrationGeneration;
            taskbarButtonReady = false;
            ReleaseTaskbarToolbar();
            taskbarPreviewEnabled = taskbarPreviewAttempted = false;
            taskbarPreviewClientSize = Size.Empty;
            base.OnHandleDestroyed(e);
        }

        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        private struct ThumbnailButton
        {
            internal uint Mask, Id, BitmapIndex;
            internal IntPtr Icon;
            [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 260)]
            internal string Tooltip;
            internal uint Flags;
        }

        // An IUnknown COM interface must include the preceding inherited methods in their ABI order.
        [ComImport, Guid("EA1AFB91-9E28-4B86-90E9-9E9F8A5EEFaf"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        private interface IThumbnailTaskbar
        {
            [PreserveSig] int HrInit();
            [PreserveSig] int AddTab(IntPtr window);
            [PreserveSig] int DeleteTab(IntPtr window);
            [PreserveSig] int ActivateTab(IntPtr window);
            [PreserveSig] int SetActiveAlt(IntPtr window);
            [PreserveSig] int MarkFullscreenWindow(IntPtr window, [MarshalAs(UnmanagedType.Bool)] bool fullScreen);
            [PreserveSig] int SetProgressValue(IntPtr window, ulong complete, ulong total);
            [PreserveSig] int SetProgressState(IntPtr window, uint flags);
            [PreserveSig] int RegisterTab(IntPtr tab, IntPtr window);
            [PreserveSig] int UnregisterTab(IntPtr tab);
            [PreserveSig] int SetTabOrder(IntPtr tab, IntPtr before);
            [PreserveSig] int SetTabActive(IntPtr tab, IntPtr window, uint flags);
            [PreserveSig] int ThumbBarAddButtons(IntPtr window, uint count, [In, MarshalAs(UnmanagedType.LPArray,
                SizeParamIndex = 1)] ThumbnailButton[] buttons);
            [PreserveSig] int ThumbBarUpdateButtons(IntPtr window, uint count, [In, MarshalAs(UnmanagedType.LPArray,
                SizeParamIndex = 1)] ThumbnailButton[] buttons);
            [PreserveSig] int ThumbBarSetImageList(IntPtr window, IntPtr images);
            [PreserveSig] int SetOverlayIcon(IntPtr window, IntPtr icon, [MarshalAs(UnmanagedType.LPWStr)] string description);
            [PreserveSig] int SetThumbnailTooltip(IntPtr window, [MarshalAs(UnmanagedType.LPWStr)] string text);
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern uint RegisterWindowMessage(string messageName);
        [DllImport("user32.dll")]
        private static extern int GetSystemMetricsForDpi(int metric, uint dpi);
        [DllImport("user32.dll")]
        private static extern bool DestroyIcon(IntPtr icon);
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr window);
    }
}
