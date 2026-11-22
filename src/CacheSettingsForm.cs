// YRT-GPT. Large-text cache preferences; retention and capacity cleanup are separate.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace YrtMusic
{
    internal sealed class CacheSettingsForm : Form
    {
        private sealed class RetentionChoice
        {
            internal int Days;
            public override string ToString() { return Days == 0 ? I18n.T("No time cleanup") : I18n.T("{0} days", Days); }
        }
        private sealed class PrefetchChoice
        {
            internal string Value;
            public override string ToString() { return I18n.T(Value); }
        }
        private readonly ComboBox prefetchMode = new RoundedComboBox { Name = "CachePrefetchMode", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        private readonly ComboBox retention = new RoundedComboBox { Name = "CacheRetentionDays", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill };
        private readonly NumericUpDown capacity = new NumericUpDown { Name = "CacheLimitGB", Minimum = 0, Maximum = 65536, DecimalPlaces = 2, Increment = 1, ThousandsSeparator = true, BorderStyle = BorderStyle.None };
        private readonly Label usage = new Label { Name = "CacheUsage", AutoSize = true, Dock = DockStyle.Fill };
        private readonly Label result = new Label { Name = "CacheCleanupResult", AutoSize = true, Dock = DockStyle.Fill };
        private readonly Button clear = new RoundedWorkspaceButton { Name = "ClearAudioCache", AutoSize = true };
        private readonly TextBox folder = new TextBox { Name = "CacheRootPath", Dock = DockStyle.Fill, ReadOnly = true };
        private readonly Button browse = new RoundedWorkspaceButton { Name = "BrowseCacheFolder", AutoSize = true };
        private readonly Button openFolder = new RoundedWorkspaceButton { Name = "OpenCacheFolder", AutoSize = true };
        private readonly Button apply = new RoundedWorkspaceButton { Name = "ApplyCacheSettings", AutoSize = true };
        private readonly Button cancel = new RoundedWorkspaceButton { Name = "CancelCacheSettings", AutoSize = true };
        private readonly Func<Task<CacheUsageInfo>> query;
        private readonly Func<Task<CacheMaintenanceResult>> cleanup;
        private readonly ThemePalette palette;
        private readonly string unavailable;
        private readonly string originalRootPath;
        private bool working;
        private bool clearAvailable;
        private readonly Font readingFont;
        private readonly Font noteFont;

        internal CacheSettingsForm(Icon icon, int points, ThemePalette selectedPalette, int days, long limitBytes, string rootPath,
            string unavailableMessage, Func<Task<CacheUsageInfo>> queryUsage, Func<Task<CacheMaintenanceResult>> clearCache)
        {
            Name = "AudioCacheSettings";
            Text = I18n.T("Cache settings"); Icon = icon;
            AutoScaleMode = AutoScaleMode.None;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = MaximizeBox = false;
            StartPosition = FormStartPosition.CenterParent;
            readingFont = new Font("Microsoft YaHei UI", points, FontStyle.Regular, GraphicsUnit.Point); Font = readingFont;
            noteFont = new Font("Microsoft YaHei UI", Math.Max(9, points - 3), FontStyle.Regular, GraphicsUnit.Point);
            palette = selectedPalette; query = queryUsage; cleanup = clearCache; unavailable = unavailableMessage;
            originalRootPath = rootPath ?? "";

            Panel scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(18) };
            Controls.Add(scroll);
            TableLayoutPanel content = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Margin = Padding.Empty };
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 35)); content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 65));
            scroll.Controls.Add(content);
            int row = 0;
            AddSpan(content, usage, row++);
            prefetchMode.AccessibleName = I18n.T("Loading mode");
            prefetchMode.Items.Add(new PrefetchChoice { Value = "Standard loading" });
            prefetchMode.Items.Add(new PrefetchChoice { Value = "Extended preloading" });
            prefetchMode.SelectedIndex = 0;
            content.Controls.Add(TextLabel("Loading mode"), 0, row); content.Controls.Add(prefetchMode, 1, row++);
            content.Controls.Add(TextLabel("Retention"), 0, row); content.Controls.Add(retention, 1, row++);
            foreach (int value in new[] { 30, 60, 90, 0 }) retention.Items.Add(new RetentionChoice { Days = value });
            for (int index = 0; index < retention.Items.Count; index++) if (((RetentionChoice)retention.Items[index]).Days == days) retention.SelectedIndex = index;
            if (retention.SelectedIndex < 0) retention.SelectedIndex = 0;
            capacity.AccessibleName = I18n.T("Capacity (GB)");
            var capacityField = new RoundedFieldHost(capacity) { Name = "CacheCapacityField", Dock = DockStyle.Fill };
            content.Controls.Add(TextLabel("Capacity (GB)"), 0, row); content.Controls.Add(capacityField, 1, row++);
            decimal selected = Math.Max(0, limitBytes) / (1024m * 1024 * 1024);
            capacity.Value = Math.Min(capacity.Maximum, selected);
            AddSpan(content, NoteLabel("CacheCapacityNote", "0 = unlimited. Clears least recently used cache; keeps playing audio."), row++);
            AddSpan(content, TextLabel("Cache folder"), row++);
            folder.Text = rootPath ?? "";
            folder.AccessibleName = I18n.T("Cache folder");
            folder.Margin = new Padding(0, 6, 10, 5);
            TableLayoutPanel pathRow = new TableLayoutPanel { Name = "CacheFolderPickerRow", Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
            pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pathRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            browse.Text = I18n.T("Browse..."); browse.Padding = new Padding(12, 6, 12, 6); browse.Margin = Padding.Empty;
            browse.Click += delegate { ChooseFolder(); };
            pathRow.Controls.Add(folder, 0, 0); pathRow.Controls.Add(browse, 1, 0);
            AddSpan(content, pathRow, row++);
            clear.Text = I18n.T("Clear cache"); clear.Padding = new Padding(12, 6, 12, 6); clear.Click += async delegate { await ClearAsync(); };
            openFolder.Text = I18n.T("Open folder"); openFolder.Padding = new Padding(12, 6, 12, 6);
            openFolder.Click += delegate { OpenFolder(); };
            FlowLayoutPanel folderActions = new FlowLayoutPanel { Name = "CacheFolderActions", Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Margin = Padding.Empty };
            clear.Margin = new Padding(0, 6, 10, 0); openFolder.Margin = new Padding(0, 6, 0, 0);
            folderActions.Controls.Add(clear); folderActions.Controls.Add(openFolder);
            AddSpan(content, folderActions, row++);
            AddSpan(content, result, row++);

            FlowLayoutPanel actions = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, Padding = new Padding(14) };
            apply.Text = I18n.T("Apply"); apply.DialogResult = DialogResult.OK; apply.Padding = cancel.Padding = new Padding(18, 6, 18, 6);
            cancel.Text = I18n.T("Cancel"); cancel.DialogResult = DialogResult.Cancel;
            actions.Controls.Add(cancel); actions.Controls.Add(apply); Controls.Add(actions);
            AcceptButton = apply; CancelButton = cancel;
            Rectangle area = Screen.PrimaryScreen.WorkingArea;
            int width = Math.Min(area.Width - 48, Math.Max(760, Font.Height * 31));
            int height = Math.Min(area.Height - 64, Math.Max(600, Font.Height * 24));
            ClientSize = new Size(Math.Max(400, width), Math.Max(360, height));
            MinimumSize = new Size(Math.Min(area.Width - 32, 560), Math.Min(area.Height - 32, 420));
            content.SizeChanged += delegate
            {
                int maximum = Math.Max(180, content.ClientSize.Width - 12);
                foreach (Control control in content.Controls)
                    if (control is Label) control.MaximumSize = new Size(maximum, 0);
            };
            Shown += async delegate { await RefreshUsageAsync(); };
            FormClosing += delegate(object sender, FormClosingEventArgs e) { if (working) e.Cancel = true; };
            if (palette != null) palette.Apply(this);
            usage.Text = I18n.T("Refreshing...");
        }

        internal int SelectedRetentionDays { get { return ((RetentionChoice)retention.SelectedItem).Days; } }
        internal long SelectedLimitBytes { get { return checked((long)Decimal.Round(capacity.Value * 1024m * 1024 * 1024, 0, MidpointRounding.AwayFromZero)); } }
        internal string SelectedRootPath { get { return folder.Text; } }
        internal string SelectedPrefetchMode
        {
            get { return ((PrefetchChoice)prefetchMode.SelectedItem).Value; }
            set { prefetchMode.SelectedIndex = String.Equals(value, "Extended preloading", StringComparison.Ordinal) ? 1 : 0; }
        }

        private void ChooseFolder()
        {
            if (working) return;
            using (FolderBrowserDialog dialog = new FolderBrowserDialog())
            {
                dialog.Description = I18n.T("Choose a cache folder");
                dialog.ShowNewFolderButton = true;
                if (Directory.Exists(folder.Text)) dialog.SelectedPath = folder.Text;
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                folder.Text = Path.GetFullPath(dialog.SelectedPath);
                clear.Enabled = clearAvailable && SameRootPath();
                result.Text = "";
            }
        }

        private bool SameRootPath()
        {
            try
            {
                return String.Equals(Path.GetFullPath(folder.Text).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar),
                    Path.GetFullPath(originalRootPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase);
            }
            catch { return false; }
        }

        private void OpenFolder()
        {
            if (working) return;
            try
            {
                string path = Path.GetFullPath(folder.Text);
                if (!Directory.Exists(path)) throw new DirectoryNotFoundException();
                Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            catch
            {
                result.Text = I18n.T("Could not open the cache folder.");
                result.ForeColor = ForeColor;
            }
        }

        private static Label TextLabel(string key)
        { return new Label { AutoSize = true, Dock = DockStyle.Fill, Text = I18n.T(key), Margin = new Padding(0, 7, 10, 10) }; }
        private Label NoteLabel(string name, string key)
        { return new Label { Name = name, AutoSize = true, Dock = DockStyle.Fill, Text = I18n.T(key), Tag = "muted", Font = noteFont, ForeColor = palette == null ? SystemColors.GrayText : palette.Muted, Margin = new Padding(0, 3, 10, 8) }; }
        private static void AddSpan(TableLayoutPanel layout, Control control, int row)
        { layout.RowStyles.Add(new RowStyle(SizeType.AutoSize)); layout.Controls.Add(control, 0, row); layout.SetColumnSpan(control, 2); }

        internal static string FormatBytes(long bytes)
        {
            string[] units = { "B", "KB", "MB", "GB", "TB" }; double value = Math.Max(0, bytes); int unit = 0;
            while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
            return value.ToString(unit == 0 ? "0" : "0.0", CultureInfo.CurrentCulture) + " " + units[unit];
        }

        private async Task RefreshUsageAsync()
        {
            try
            {
                CacheUsageInfo current = query == null ? null : await query();
                if (IsDisposed || Disposing) return;
                if (current == null)
                {
                    usage.Text = unavailable ?? I18n.T("Cache is unavailable. Online playback is still available.");
                    clearAvailable = false;
                    clear.Enabled = false;
                }
                else
                {
                    usage.Text = I18n.T("Current use: {0} in {1} cached songs.", FormatBytes(current.TotalBytes), current.EntryCount);
                    clearAvailable = true;
                    clear.Enabled = !working && SameRootPath();
                }
            }
            catch
            {
                if (!IsDisposed && !Disposing) { usage.Text = I18n.T("Cache is unavailable. Online playback is still available."); clearAvailable = false; clear.Enabled = false; }
            }
        }

        private async Task ClearAsync()
        {
            if (working || cleanup == null || !SameRootPath()) return;
            working = true; clear.Enabled = browse.Enabled = openFolder.Enabled = prefetchMode.Enabled = apply.Enabled = cancel.Enabled = false;
            result.Text = I18n.T("Clearing cache...");
            try
            {
                CacheMaintenanceResult cleared = await cleanup();
                if (!IsDisposed && !Disposing)
                {
                    result.Text = I18n.T("Cleared {0} cached songs; {1} active items were kept.", cleared.RemovedEntries, cleared.SkippedActive);
                    // Inherit the form's current foreground if Windows changes theme while open.
                    result.ForeColor = ForeColor;
                }
            }
            catch
            {
                if (!IsDisposed && !Disposing)
                {
                    result.Text = I18n.T("Could not clear the cache. Try again after playback and background caching stop.");
                    result.ForeColor = ForeColor;
                }
            }
            finally
            {
                working = false;
                if (!IsDisposed && !Disposing) browse.Enabled = openFolder.Enabled = prefetchMode.Enabled = apply.Enabled = cancel.Enabled = true;
            }
            if (!IsDisposed && !Disposing) await RefreshUsageAsync();
        }
        protected override void Dispose(bool disposing)
        {
            base.Dispose(disposing);
            if (disposing) { readingFont.Dispose(); noteFont.Dispose(); }
        }
    }
}
