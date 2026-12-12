// YRT-GPT. Explorer owns the playback buttons; DWM requests the artwork and song information.
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private const int SendIconicThumbnail = 0x0323, SendIconicLivePreview = 0x0326;
        private const int ForceIconicRepresentation = 7, HasIconicBitmap = 10;
        private string taskbarPreviewTitle, taskbarPreviewArtist, taskbarPreviewState, taskbarPreviewArtwork, taskbarPreviewLanguage;
        private ThemePalette taskbarPreviewPalette;
        private bool taskbarPreviewEnabled, taskbarPreviewAttempted;
        private Size taskbarPreviewClientSize;

        private void RestartTaskbarPreview()
        {
            if (taskbarPreviewEnabled && IsHandleCreated) EnableTaskbarPreview(false);
            taskbarPreviewAttempted = false;
            RefreshTaskbarPreview();
        }

        private void RefreshTaskbarPreview()
        {
            if (closing || !IsHandleCreated) return;
            if (WindowState != FormWindowState.Minimized) taskbarPreviewClientSize = ClientSize;
            MusicItem track = currentTrack;
            string title = track == null ? null : track.Title;
            string artist = track == null ? null : track.Artist;
            string state = openingPreview ? "Loading" : playback == null ? "Idle" : playback.State;
            string artwork = nowPlayingArtworkImageKey;
            string language = I18n.Language;
            bool textChanged = title != taskbarPreviewTitle || artist != taskbarPreviewArtist ||
                state != taskbarPreviewState || language != taskbarPreviewLanguage;
            bool changed = textChanged || artwork != taskbarPreviewArtwork || !ReferenceEquals(palette, taskbarPreviewPalette);

            taskbarPreviewTitle = title;
            taskbarPreviewArtist = artist;
            taskbarPreviewState = state;
            taskbarPreviewArtwork = artwork;
            taskbarPreviewLanguage = language;
            taskbarPreviewPalette = palette;
            bool showTrack = TaskbarWindowVisible && !String.IsNullOrWhiteSpace(title);
            if (showTrack && !taskbarPreviewAttempted)
            {
                taskbarPreviewAttempted = true;
                EnableTaskbarPreview(true);
            }
            else if (!showTrack)
            {
                if (taskbarPreviewEnabled) EnableTaskbarPreview(false);
                taskbarPreviewAttempted = false;
            }
            if (textChanged) UpdateTaskbarPreviewTooltip();
            if (changed && taskbarPreviewEnabled) DwmInvalidateIconicBitmaps(Handle);
        }

        private void UpdateTaskbarPreviewTooltip()
        {
            if (taskbarPlayback == null || !TaskbarWindowVisible) return;
            string title = taskbarPreviewTitle, artist = taskbarPreviewArtist;
            string tip = String.IsNullOrWhiteSpace(title) ? null : title +
                (String.IsNullOrWhiteSpace(artist) ? "" : " · " + artist);
            if (tip != null)
            {
                tip = tip.Replace('\r', ' ').Replace('\n', ' ');
                if (tip.Length > 224) tip = tip.Substring(0, Char.IsHighSurrogate(tip[223]) ? 223 : 224) + "…";
                tip += "\n" + TaskbarPreviewStatus();
            }
            try { taskbarPlayback.SetThumbnailTooltip(Handle, tip); } catch (ExternalException) { }
        }

        private void EnableTaskbarPreview(bool enabled)
        {
            int value = enabled ? 1 : 0;
            IntPtr window = Handle;
            if (enabled && DwmSetWindowAttribute(window, HasIconicBitmap, ref value, sizeof(int)) >= 0 &&
                DwmSetWindowAttribute(window, ForceIconicRepresentation, ref value, sizeof(int)) >= 0)
            {
                taskbarPreviewEnabled = true;
                DwmInvalidateIconicBitmaps(window);
                return;
            }
            value = 0;
            DwmSetWindowAttribute(window, ForceIconicRepresentation, ref value, sizeof(int));
            DwmSetWindowAttribute(window, HasIconicBitmap, ref value, sizeof(int));
            taskbarPreviewEnabled = false;
            DwmInvalidateIconicBitmaps(window);
        }

        private bool HandleTaskbarPreviewMessage(ref Message message)
        {
            bool live = message.Msg == SendIconicLivePreview;
            if ((!live && message.Msg != SendIconicThumbnail) || !taskbarPreviewEnabled || closing) return false;
            try
            {
                int bounds = unchecked((int)message.LParam.ToInt64());
                using (Bitmap preview = live ? RenderTaskbarLivePreview() :
                    RenderTaskbarPreview((bounds >> 16) & 0xffff, bounds & 0xffff))
                {
                    if (preview != null)
                    {
                        IntPtr bitmap = preview.GetHbitmap();
                        try
                        {
                            int result = live ? DwmSetIconicLivePreviewBitmap(message.HWnd, bitmap, IntPtr.Zero, 1) :
                                DwmSetIconicThumbnail(message.HWnd, bitmap, 0);
                            if (result >= 0) { message.Result = IntPtr.Zero; return true; }
                        }
                        finally { DeleteObject(bitmap); }
                    }
                }
            }
            catch (ArgumentException) { }
            catch (ExternalException) { }
            // A failed Peek image must not take down an otherwise valid small thumbnail.
            if (!live) EnableTaskbarPreview(false);
            return false;
        }

        private Bitmap RenderTaskbarLivePreview()
        {
            Size size = taskbarPreviewClientSize;
            if (size.Width < 48 || size.Height < 24 || (long)size.Width * size.Height > 8388608) return null;
            using (Bitmap card = RenderTaskbarPreview((int)(size.Width * .8), (int)(size.Height * .8)))
            {
                if (card == null) return null;
                var preview = new Bitmap(size.Width, size.Height, PixelFormat.Format32bppPArgb);
                using (Graphics graphics = Graphics.FromImage(preview))
                {
                    graphics.Clear((taskbarPreviewPalette ?? palette).Background);
                    graphics.DrawImageUnscaled(card, (size.Width - card.Width) / 2, (size.Height - card.Height) / 2);
                }
                return preview;
            }
        }

        private Bitmap RenderTaskbarPreview(int maximumWidth, int maximumHeight)
        {
            const int width = 326, height = 158;
            if (String.IsNullOrWhiteSpace(taskbarPreviewTitle) || maximumWidth < 48 || maximumHeight < 24) return null;
            float scale = Math.Min(2.25f, Math.Min((float)maximumWidth / width, (float)maximumHeight / height));
            var result = new Bitmap((int)(width * scale), (int)(height * scale), PixelFormat.Format32bppPArgb);
            ThemePalette colors = taskbarPreviewPalette ?? palette;
            using (Graphics graphics = Graphics.FromImage(result))
            {
                graphics.Clear(colors.Surface);
                graphics.ScaleTransform(scale, scale);
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                var cover = new RectangleF(14, 14, 130, 130);
                if (nowPlayingArtworkImage == null) PaintArtworkPlaceholder(graphics, Rectangle.Round(cover));
                else
                {
                    GraphicsState saved = graphics.Save();
                    using (GraphicsPath clip = PlayerArt.Rounded(cover, 9))
                    {
                        graphics.SetClip(clip);
                        graphics.DrawImage(nowPlayingArtworkImage, cover);
                    }
                    graphics.Restore(saved);
                }

                using (var titleFont = new Font(Font.FontFamily, 21, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var artistFont = new Font(Font.FontFamily, 15, FontStyle.Regular, GraphicsUnit.Pixel))
                using (var text = new SolidBrush(colors.Text))
                using (var muted = new SolidBrush(colors.Muted))
                using (var selection = new SolidBrush(colors.Selection))
                using (var signal = new SolidBrush(taskbarPreviewState == "Playing" ? colors.Accent : colors.Muted))
                using (var format = new StringFormat { Trimming = StringTrimming.EllipsisCharacter,
                    LineAlignment = StringAlignment.Center, FormatFlags = StringFormatFlags.LineLimit })
                {
                    graphics.DrawString(taskbarPreviewTitle, titleFont, text, new RectangleF(158, 12, 155, 54), format);
                    format.FormatFlags = StringFormatFlags.NoWrap;
                    graphics.DrawString(taskbarPreviewArtist ?? "", artistFont, muted, new RectangleF(158, 67, 155, 24), format);
                    string state = TaskbarPreviewStatus();
                    float stateWidth = Math.Min(155, graphics.MeasureString(state, artistFont).Width + 24);
                    using (GraphicsPath pill = PlayerArt.Rounded(new RectangleF(159, 107, stateWidth, 26), 13))
                        graphics.FillPath(selection, pill);
                    graphics.FillEllipse(signal, 168, 116, 7, 7);
                    graphics.DrawString(state, artistFont, text, new RectangleF(181, 107, stateWidth - 22, 26), format);
                }
            }
            return result;
        }

        private string TaskbarPreviewStatus()
        {
            switch (taskbarPreviewState)
            {
                case "Loading": return I18n.T("Loading");
                case "Buffering": return I18n.T("Buffering");
                case "Playing": return I18n.T("Playing");
                case "Paused": return I18n.T("Paused");
                case "Failed": return I18n.T("Failed");
                case "Ended": return I18n.T("Ended");
                default: return I18n.T("Stopped");
            }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
        [DllImport("dwmapi.dll")]
        private static extern int DwmInvalidateIconicBitmaps(IntPtr window);
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetIconicThumbnail(IntPtr window, IntPtr bitmap, uint flags);
        [DllImport("dwmapi.dll")]
        private static extern int DwmSetIconicLivePreviewBitmap(IntPtr window, IntPtr bitmap, IntPtr offset, uint flags);
    }
}

