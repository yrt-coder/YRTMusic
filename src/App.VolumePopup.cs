// YRT-GPT. Compact player speaker and keyboard-accessible vertical volume flyout.
using System;
using System.Drawing;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private readonly ToolStripDropDown volumePopup = new ToolStripDropDown { Name = "VolumePopup" };
        private readonly TableLayoutPanel volumePopupContent = new TableLayoutPanel();
        private readonly RoundedWorkspaceButton volumeMute = new RoundedWorkspaceButton { Name = "VolumeMute" };
        private ToolStripControlHost volumePopupHost;
        private bool volumeDismissedByAnchor;

        private void BuildVolumePopup()
        {
            volumePopup.Padding = new Padding(DesignPixels(4));
            volumePopupContent.ColumnCount = 1;
            volumePopupContent.RowCount = 3;
            volumePopupContent.Margin = Padding.Empty;
            volumePopupContent.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            volumePopupContent.RowStyles.Add(new RowStyle(SizeType.Absolute, DesignPixels(28)));
            volumePopupContent.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            volumePopupContent.RowStyles.Add(new RowStyle(SizeType.Absolute, DesignPixels(28)));
            SetPlayerLabel(volumeLabel, "PreviewVolumeLabel", ContentAlignment.MiddleCenter, true);
            volumePopupContent.Controls.Add(volumeLabel, 0, 0);
            playbackVolume.Dock = DockStyle.Fill;
            playbackVolume.Margin = Padding.Empty;
            playbackVolume.TabIndex = 0;
            volumePopupContent.Controls.Add(playbackVolume, 0, 1);
            volumeMute.Dock = DockStyle.Fill;
            volumeMute.Margin = new Padding(DesignPixels(4), 0, DesignPixels(4), 0);
            volumeMute.TabIndex = 1;
            volumeMute.UseMnemonic = false;
            volumeMute.Click += delegate { playbackVolume.ToggleMute(); };
            volumePopupContent.Controls.Add(volumeMute, 0, 2);
            volumePopupHost = new ToolStripControlHost(volumePopupContent) { AutoSize = false, Margin = Padding.Empty, Padding = Padding.Empty };
            volumePopup.Items.Add(volumePopupHost);
            volumePopup.Closing += delegate(object sender, ToolStripDropDownClosingEventArgs e)
            {
                if (e.CloseReason == ToolStripDropDownCloseReason.AppClicked)
                    volumeDismissedByAnchor = volumeButton.RectangleToScreen(volumeButton.ClientRectangle).Contains(Cursor.Position);
            };
            volumePopup.Closed += delegate { volumeButton.Highlighted = false; };
            volumeButton.Click += delegate
            {
                if (volumeDismissedByAnchor) { volumeDismissedByAnchor = false; return; }
                if (volumePopup.Visible) { volumePopup.Close(); return; }
                ShowVolumePopup();
            };
            volumeButton.MouseLeave += delegate { volumeDismissedByAnchor = false; };
            playbackVolume.KeyDown += CloseVolumePopupOnEscape;
            volumeMute.KeyDown += CloseVolumePopupOnEscape;
            RefreshVolumeSurface();
        }

        private void ShowVolumePopup()
        {
            RefreshVolumeSurface();
            volumePopupContent.Font = Font;
            volumeMute.Font = volumeLabel.Font;
            int width = Math.Max(DesignPixels(64), TextRenderer.MeasureText(volumeMute.Text, volumeMute.Font).Width + DesignPixels(24));
            int labelHeight = Math.Max(DesignPixels(28), volumeLabel.Font.Height + DesignPixels(6));
            volumePopupContent.RowStyles[0].Height = volumePopupContent.RowStyles[2].Height = labelHeight;
            volumePopupHost.Size = new Size(width, DesignPixels(120) + 2 * labelHeight);
            volumePopup.PerformLayout();
            volumePopup.Show(volumeButton, new Point((volumeButton.Width - volumePopup.Width) / 2, -DesignPixels(5)),
                ToolStripDropDownDirection.AboveRight);
            volumeButton.Highlighted = true;
            playbackVolume.Focus();
        }

        private void CloseVolumePopupOnEscape(object sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Escape) return;
            e.Handled = e.SuppressKeyPress = true;
            volumePopup.Close(ToolStripDropDownCloseReason.Keyboard);
            volumeButton.Focus();
        }

        private void RefreshVolumeSurface()
        {
            int value = playbackVolume.Value;
            volumeLabel.Text = value + "%";
            volumeMute.Text = I18n.T(value == 0 ? "Unmute" : "Mute");
            volumeMute.AccessibleName = volumeMute.Text;
            playbackVolume.AccessibleName = I18n.T("Volume");
            SetPlayerButtonName(volumeButton, I18n.T("Volume {0}%", value));
            volumeButton.Glyph = value == 0 ? PlayerGlyph.VolumeMuted : PlayerGlyph.Volume;
        }

        private void ApplyVolumePopupPalette(ThemePalette controls, Color surface)
        {
            controls.Apply(volumePopup);
            volumePopup.BackColor = volumePopupContent.BackColor = playbackVolume.BackColor = surface;
            volumeLabel.ForeColor = controls.Text;
            volumeMute.BackColor = controls.Alternate;
            volumeMute.ForeColor = controls.Text;
            volumeMute.FlatAppearance.BorderSize = 0;
            volumeMute.FlatAppearance.MouseOverBackColor = controls.Selection;
            RoundedControlShape.RoundDropDown(volumePopup);
        }
    }
}
