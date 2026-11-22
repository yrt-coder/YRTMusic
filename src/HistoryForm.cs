using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace YrtMusic
{
    internal sealed class HistoryRow
    {
        public bool Selected { get; set; }
        public DownloadRecord Record { get; set; }
        public string Title { get { return Record.Title; } }
        public string Artist { get { return Record.Artist; } }
        public string State { get { return Record.State; } }
        public string Time
        {
            get
            {
                DateTimeOffset time;
                return DateTimeOffset.TryParse(Record.UpdatedAt, out time) ? time.ToOffset(TimeSpan.FromHours(8)).ToString("MM-dd HH:mm") : Record.UpdatedAt;
            }
        }
    }

    internal sealed class DownloadHistoryForm : Form
    {
        private readonly Func<List<DownloadRecord>> load;
        private readonly Func<IList<DownloadRecord>, Task> retry;
        private readonly Action clear;
        private readonly BindingList<HistoryRow> rows = new BindingList<HistoryRow>();
        private readonly SmoothResultsGrid grid = new SmoothResultsGrid();
        private readonly ComboBox filter = new RoundedComboBox();
        private readonly Button retryButton = new RoundedWorkspaceButton(), openButton = new RoundedWorkspaceButton(), clearButton = new RoundedWorkspaceButton();
        private readonly Label count = new Label(), detail = new Label();
        private readonly ToolTip tips = new ToolTip();
        private readonly List<Button> buttons = new List<Button>();
        private readonly Dictionary<Control, string> controlTexts = new Dictionary<Control, string>();
        private readonly Dictionary<DataGridViewColumn, string> headerTexts = new Dictionary<DataGridViewColumn, string>();
        private int readingPoints;
        private TableLayoutPanel body;
        private ThemePalette palette;
        private bool operationBusy, loading;

        public DownloadHistoryForm(Func<List<DownloadRecord>> loadRecords, Func<IList<DownloadRecord>, Task> retryRecords, Action clearRecords, Icon applicationIcon, int points, ThemePalette theme)
        {
            load = loadRecords;
            retry = retryRecords;
            clear = clearRecords;
            palette = theme;
            Bind(this, "Download history");
            Name = "DownloadHistoryWindow";
            Icon = applicationIcon == null ? null : (Icon)applicationIcon.Clone();
            StartPosition = FormStartPosition.CenterParent;
            AutoScaleMode = AutoScaleMode.None;
            ShowInTaskbar = false;
            Padding = new Padding(16);
            BuildUi();
            ApplyReadingSize(points);
            ApplyTheme(theme);
            Shown += delegate { ApplyTheme(palette); };
            RefreshRecords();
        }

        private void BuildUi()
        {
            body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Margin = Padding.Empty };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(body);
            FlowLayoutPanel toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 10) };
            Label filterLabel = new Label { AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 9, 10, 0) };
            Bind(filterLabel, "Show");
            filter.Name = "HistoryFilter";
            filter.DropDownStyle = ComboBoxStyle.DropDownList;
            filter.Items.AddRange(new object[] { I18n.T("All"), I18n.T("Completed"), I18n.T("Failed") });
            filter.Margin = new Padding(0, 4, 12, 4);
            filter.SelectedIndex = 0;
            filter.SelectedIndexChanged += delegate { if (!loading) RefreshRecords(); };
            ConfigureButton(retryButton, "Retry selected", true, async delegate { await RetrySelectedAsync(); });
            retryButton.Name = "HistoryRetrySelected";
            ConfigureButton(openButton, "Open file location", false, delegate { OpenSelectedLocation(); });
            openButton.Name = "HistoryOpenFileLocation";
            ConfigureButton(clearButton, "Clear history", false, delegate { ClearRecords(); });
            clearButton.Name = "HistoryClearRecords";
            toolbar.Controls.AddRange(new Control[] { filterLabel, filter, retryButton, openButton, clearButton });
            body.Controls.Add(toolbar, 0, 0);

            grid.Name = "DownloadHistoryGrid";
            grid.BorderStyle = BorderStyle.None;
            grid.Dock = DockStyle.Fill;
            grid.AutoGenerateColumns = false;
            grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = grid.AllowUserToResizeRows = false;
            grid.RowHeadersVisible = false;
            grid.MultiSelect = false;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.AutoSizeColumnsMode = DataGridViewAutoSizeColumnsMode.Fill;
            grid.AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None;
            grid.EnableHeadersVisualStyles = false;
            grid.DefaultCellStyle.Padding = new Padding(8, 6, 8, 6);
            grid.DefaultCellStyle.WrapMode = DataGridViewTriState.True;
            grid.Columns.Add(new DataGridViewCheckBoxColumn { Name = "Selected", DataPropertyName = "Selected", HeaderText = "Select", AutoSizeMode = DataGridViewAutoSizeColumnMode.None, Width = 100, MinimumWidth = 90 });
            AddColumn("Title", "Title", 40, 200);
            AddColumn("Artist", "Artist", 25, 160);
            AddColumn("State", "Status", 18, 130);
            AddColumn("Time", "Time", 17, 160);
            grid.DataSource = rows;
            grid.CurrentCellDirtyStateChanged += delegate { if (grid.IsCurrentCellDirty) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            grid.CellValueChanged += delegate { UpdateButtons(); };
            grid.SelectionChanged += delegate { UpdateButtons(); };
            grid.CellToolTipTextNeeded += delegate(object sender, DataGridViewCellToolTipTextNeededEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= rows.Count) return;
                DownloadRecord record = rows[e.RowIndex].Record;
                e.ToolTipText = record.Detail + (String.IsNullOrWhiteSpace(record.FilePath) ? "" : Environment.NewLine + record.FilePath) + Environment.NewLine + record.UpdatedAt;
            };
            grid.CellFormatting += delegate(object sender, DataGridViewCellFormattingEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= rows.Count || grid.Columns[e.ColumnIndex].Name != "State") return;
                DownloadRecord record = rows[e.RowIndex].Record;
                e.CellStyle.ForeColor = Failed(record) ? palette.Error : record.State == "Completed" ? palette.Success : palette.Text;
                e.Value = I18n.T(record.State);
                e.FormattingApplied = true;
            };
            grid.CellDoubleClick += delegate(object sender, DataGridViewCellEventArgs e) { if (e.RowIndex >= 0) OpenSelectedLocation(); };
            foreach (DataGridViewColumn column in grid.Columns) { headerTexts[column] = column.HeaderText; column.HeaderText = I18n.T(column.HeaderText); }
            body.Controls.Add(grid, 0, 1);
            count.Name = "HistoryCount";
            count.Tag = "muted";
            count.AutoSize = true;
            count.Dock = DockStyle.Top;
            count.Margin = new Padding(0, 10, 0, 0);
            body.Controls.Add(count, 0, 2);
            detail.Name = "HistoryDetail";
            detail.Tag = "muted";
            detail.Visible = false;
            detail.TextChanged += delegate { detail.Visible = !String.IsNullOrWhiteSpace(detail.Text); };
            detail.AutoSize = true;
            detail.Dock = DockStyle.Top;
            detail.UseMnemonic = false;
            detail.Margin = new Padding(0, 7, 0, 0);
            body.Controls.Add(detail, 0, 3);
            body.SizeChanged += delegate { detail.MaximumSize = new Size(Math.Max(200, body.ClientSize.Width - 8), 0); };
        }

        private void AddColumn(string name, string label, int weight, int minimum)
        {
            grid.Columns.Add(new DataGridViewTextBoxColumn { Name = name, DataPropertyName = name, HeaderText = label, ReadOnly = true, FillWeight = weight, MinimumWidth = minimum, SortMode = DataGridViewColumnSortMode.NotSortable });
        }

        public void RefreshRecords()
        {
            if (IsDisposed || Disposing) return;
            HashSet<string> selected = new HashSet<string>(rows.Where(x => x.Selected).Select(x => Key(x.Record)), StringComparer.Ordinal);
            string focused = grid.CurrentRow != null && grid.CurrentRow.Index < rows.Count ? Key(rows[grid.CurrentRow.Index].Record) : null;
            try
            {
                List<DownloadRecord> records = load() ?? new List<DownloadRecord>();
                IEnumerable<DownloadRecord> shown = records;
                if (filter.SelectedIndex == 1) shown = shown.Where(x => x.State == "Completed");
                if (filter.SelectedIndex == 2) shown = shown.Where(Failed);
                loading = true;
                rows.RaiseListChangedEvents = false;
                rows.Clear();
                foreach (DownloadRecord record in shown) rows.Add(new HistoryRow { Record = record, Selected = selected.Contains(Key(record)) });
                rows.RaiseListChangedEvents = true;
                rows.ResetBindings();
                loading = false;
                if (focused != null)
                    for (int i = 0; i < rows.Count; i++) if (Key(rows[i].Record) == focused) { grid.CurrentCell = grid.Rows[i].Cells["Title"]; break; }
                count.Text = I18n.T("{0} record(s) · {1} failed", rows.Count, rows.Count(x => Failed(x.Record)));
                UpdateButtons();
            }
            catch (Exception ex) { detail.Text = I18n.T("Could not read history: {0}", ex.Message); }
        }

        private static string Key(DownloadRecord record)
        { return String.IsNullOrEmpty(record.Id) ? record.SourcePage ?? record.Title ?? "" : record.Id; }
        private static bool Failed(DownloadRecord record)
        { return record != null && (record.State == "Failed" || record.State == "Action required"); }

        private async Task RetrySelectedAsync()
        {
            if (operationBusy) return;
            grid.EndEdit();
            List<DownloadRecord> chosen = rows.Where(x => x.Selected && Failed(x.Record)).Select(x => x.Record).ToList();
            if (chosen.Count == 0) return;
            try { await retry(chosen); }
            catch (Exception ex) { if (!IsDisposed) detail.Text = I18n.T("Could not retry: {0}", ex.Message); }
            finally { if (!IsDisposed) RefreshRecords(); }
        }

        private void OpenSelectedLocation()
        {
            DownloadRecord record = CurrentRecord();
            if (record == null || String.IsNullOrWhiteSpace(record.FilePath) || !File.Exists(record.FilePath)) return;
            try { Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + record.FilePath + "\"") { UseShellExecute = true }); }
            catch (Exception ex) { detail.Text = I18n.T("Cannot open file location: {0}", ex.Message); }
        }

        private DownloadRecord CurrentRecord()
        { return grid.CurrentRow != null && grid.CurrentRow.Index >= 0 && grid.CurrentRow.Index < rows.Count ? rows[grid.CurrentRow.Index].Record : null; }

        private void ClearRecords()
        {
            if (operationBusy) return;
            if (MessageBox.Show(this, I18n.T("Clear all download history?\r\nMusic files will be kept."), I18n.T("Clear history"), MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            try { clear(); RefreshRecords(); detail.Text = I18n.T("Download history was cleared. Music files are kept."); }
            catch (Exception ex) { detail.Text = I18n.T("Could not clear history: {0}", ex.Message); }
        }

        public void SetOperationBusy(bool busy)
        {
            operationBusy = busy;
            if (!IsDisposed) UpdateButtons();
        }

        private void UpdateButtons()
        {
            if (loading || IsDisposed) return;
            retryButton.Enabled = !operationBusy && rows.Any(x => x.Selected && Failed(x.Record));
            clearButton.Enabled = !operationBusy && rows.Count > 0;
            DownloadRecord current = CurrentRecord();
            openButton.Enabled = current != null && !String.IsNullOrWhiteSpace(current.FilePath) && File.Exists(current.FilePath);
            grid.Columns["Selected"].ReadOnly = operationBusy;
            if (current != null)
            {
                string full = current.Detail ?? "";
                detail.Text = full.Length > 240 ? full.Substring(0, 237) + "…" : full;
                tips.SetToolTip(detail, full);
            }
            else detail.Text = "";
            retryButton.BackColor = retryButton.Enabled ? palette.Accent : palette.Selection;
            retryButton.ForeColor = retryButton.Enabled ? palette.AccentText : palette.Muted;
        }

        public void ApplyTheme(ThemePalette theme)
        {
            palette = theme;
            theme.Apply(this);
            UpdateButtons();
            grid.Invalidate();
        }

        public void ApplyReadingSize(int points)
        {
            readingPoints = points;
            Font = new Font("Microsoft YaHei UI", points, GraphicsUnit.Point);
            foreach (Button button in buttons)
            {
                button.MinimumSize = button.MaximumSize = Size.Empty;
                Size text = TextRenderer.MeasureText(button.Text, button.Font);
                button.Size = new Size(text.Width + 32, text.Height + 20);
                button.MinimumSize = button.MaximumSize = button.Size;
            }
            filter.Width = TextRenderer.MeasureText(I18n.T("Completed") + "   ", Font).Width + 36;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersHeight = Font.Height + 20;
            grid.Columns["Selected"].Width = TextRenderer.MeasureText("Select", Font).Width + 40;
            grid.RowTemplate.Height = Font.Height * 2 + 16;
            foreach (DataGridViewRow row in grid.Rows) row.Height = grid.RowTemplate.Height;
            Rectangle area = Screen.FromControl(this).WorkingArea;
            MinimumSize = Size.Empty;
            Size = new Size(Math.Min(area.Width - 50, Math.Max(1000, Font.Height * 38)), Math.Min(area.Height - 50, Math.Max(680, Font.Height * 22)));
            MinimumSize = new Size(Math.Min(area.Width - 24, 900), Math.Min(area.Height - 24, 580));
        }

        private void ConfigureButton(Button button, string text, bool primary, EventHandler action)
        {
            Bind(button, text);
            button.Tag = primary ? "primary" : "secondary";
            button.UseMnemonic = false;
            button.FlatStyle = FlatStyle.Flat;
            button.Margin = new Padding(0, 0, 10, 0);
            button.EnabledChanged += delegate
            {
                bool isPrimary = button.Tag as string == "primary";
                button.BackColor = isPrimary ? (button.Enabled ? palette.Accent : palette.Selection) : palette.Surface;
                button.ForeColor = button.Enabled ? (isPrimary ? palette.AccentText : palette.Text) : palette.Muted;
            };
            button.Click += action;
            buttons.Add(button);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) tips.Dispose();
            base.Dispose(disposing);
        }

        private void Bind(Control control, string key)
        {
            controlTexts[control] = key;
            control.Text = I18n.T(key);
        }

        public void RefreshLanguage()
        {
            if (IsDisposed) return;
            foreach (KeyValuePair<Control, string> entry in controlTexts) if (!entry.Key.IsDisposed) entry.Key.Text = I18n.T(entry.Value);
            foreach (KeyValuePair<DataGridViewColumn, string> entry in headerTexts) entry.Key.HeaderText = I18n.T(entry.Value);
            int selected = filter.SelectedIndex;
            loading = true;
            filter.Items.Clear();
            filter.Items.AddRange(new object[] { I18n.T("All"), I18n.T("Completed"), I18n.T("Failed") });
            filter.SelectedIndex = Math.Max(0, selected);
            loading = false;
            RefreshRecords();
            ApplyReadingSize(readingPoints);
            grid.Invalidate();
        }
    }
}
