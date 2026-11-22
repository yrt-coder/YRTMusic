// YRT-GPT. Download destination settings opened from the File menu.
using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private void ChooseDirectory()
        {
            if (busy || closing) return;
            using (Form dialog = CreateDownloadFolderWindow())
                dialog.ShowDialog(this);
        }

        private Form CreateDownloadFolderWindow()
        {
            var dialog = CreateProductDialog("Download folder", "DownloadFolderWindow");
            dialog.FormBorderStyle = FormBorderStyle.FixedDialog;
            Rectangle area = Screen.FromControl(this).WorkingArea;
            dialog.ClientSize = new Size(Math.Min(area.Width - 48, Math.Max(520, Font.Height * 23)),
                Math.Min(area.Height - 48, Math.Max(190, Font.Height * 6)));

            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 4 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            dialog.Controls.Add(layout);

            var label = new Label { Text = I18n.T("Download folder"), AutoSize = true };
            layout.Controls.Add(label, 0, 0);
            layout.SetColumnSpan(label, 2);
            var path = new TextBox { Name = "DownloadFolderPath", Text = outputDir,
                AccessibleName = label.Text, ReadOnly = true, BorderStyle = BorderStyle.FixedSingle,
                Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0, 5, 8, 5) };
            layout.Controls.Add(path, 0, 1);
            Button browse = ProductButton("Browse...", "BrowseDownloadFolder");
            layout.Controls.Add(browse, 1, 1);

            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft,
                AutoSize = true, WrapContents = false, Margin = Padding.Empty };
            Button apply = ProductButton("Apply", "ApplyDownloadFolder");
            apply.Tag = "primary";
            Button cancel = ProductButton("Cancel", "CancelDownloadFolder");
            cancel.DialogResult = DialogResult.Cancel;
            actions.Controls.Add(cancel);
            actions.Controls.Add(apply);
            layout.Controls.Add(actions, 0, 3);
            layout.SetColumnSpan(actions, 2);
            dialog.AcceptButton = apply;
            dialog.CancelButton = cancel;

            browse.Click += delegate
            {
                using (var picker = new FolderBrowserDialog())
                {
                    picker.Description = I18n.T("Choose a music download folder");
                    picker.ShowNewFolderButton = true;
                    picker.SelectedPath = Directory.Exists(path.Text) ? path.Text :
                        Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory);
                    if (picker.ShowDialog(dialog) == DialogResult.OK) path.Text = picker.SelectedPath;
                }
            };
            apply.Click += delegate
            {
                try
                {
                    string selected = Path.GetFullPath(path.Text);
                    if (!String.Equals(outputDir, selected, StringComparison.OrdinalIgnoreCase))
                    {
                        string previous = outputDir;
                        outputDir = selected;
                        if (!SaveSettings())
                        {
                            outputDir = previous;
                            throw new IOException(I18n.T("Could not save the download folder."));
                        }
                        var settingsPath = FindSettingsControl<TextBox>("SettingsAudioFolder");
                        if (settingsPath != null) settingsPath.Text = outputDir;
                    }
                    dialog.DialogResult = DialogResult.OK;
                }
                catch (Exception error)
                {
                    if (!(error is ArgumentException) && !(error is IOException) && !(error is NotSupportedException))
                        throw;
                    MessageBox.Show(dialog, I18n.T("Download folder not confirmed: {0}", error.Message), dialog.Text,
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            dialog.Shown += delegate { browse.Focus(); };
            palette.Apply(dialog);
            return dialog;
        }
    }
}
