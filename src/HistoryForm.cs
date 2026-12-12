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
        public string RetrySourcePage { get; set; }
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
        private readonly Func<string> readWarning;
        private static readonly string[] FilterStates = { "All", "Completed", "Failed", "Cancelled", "Action required" };
        private readonly BindingList<HistoryRow> rows = new BindingList<HistoryRow>();
        private readonly SmoothResultsGrid grid = new SmoothResultsGrid();
        private readonly ComboBox filter = new RoundedComboBox();
        private readonly Button retryButton = new RoundedWorkspaceButton(), openButton = new RoundedWorkspaceButton();
        private readonly Label count = new Label(), detail = new Label(), warning = new Label();
        private readonly ToolTip tips = new ToolTip();
        private readonly List<Button> buttons = new List<Button>();
        private readonly Dictionary<Control, string> controlTexts = new Dictionary<Control, string>();
        private readonly Dictionary<DataGridViewColumn, string> headerTexts = new Dictionary<DataGridViewColumn, string>();
        private int readingPoints;
        private TableLayoutPanel body;
        private ThemePalette palette;
        private bool operationBusy, loading;

        public DownloadHistoryForm(Func<List<DownloadRecord>> loadRecords, Func<IList<DownloadRecord>, Task> retryRecords,
            Func<string> readWarning, Icon applicationIcon, int points, ThemePalette theme)
        {
            load = loadRecords;
            retry = retryRecords;
            this.readWarning = readWarning;
            palette = theme;
            Bind(this, "Audio download history");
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
            body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Margin = Padding.Empty };
            body.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            body.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(body);
            FlowLayoutPanel toolbar = new FlowLayoutPanel { Dock = DockStyle.Top, AutoSize = true, WrapContents = true, Margin = new Padding(0, 0, 0, 10) };
            Label filterLabel = new Label { AutoSize = true, UseMnemonic = false, Margin = new Padding(0, 9, 10, 0) };
            Bind(filterLabel, "Show");
            filter.Name = "HistoryFilter";
            filter.DropDownStyle = ComboBoxStyle.DropDownList;
            filter.Items.AddRange(FilterStates.Select(key => I18n.T(key)).ToArray());
            filter.Margin = new Padding(0, 4, 12, 4);
            filter.SelectedIndex = 0;
            filter.SelectedIndexChanged += delegate { if (!loading) RefreshRecords(); };
            ConfigureButton(retryButton, "Retry selected", true, async delegate { await RetrySelectedAsync(); });
            retryButton.Name = "HistoryRetrySelected";
            ConfigureButton(openButton, "Open file location", false, delegate { OpenSelectedLocation(); });
            openButton.Name = "HistoryOpenFileLocation";
            toolbar.Controls.AddRange(new Control[] { filterLabel, filter, retryButton, openButton });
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
            grid.CurrentCellChanged += delegate { UpdateButtons(); };
            grid.CellToolTipTextNeeded += delegate(object sender, DataGridViewCellToolTipTextNeededEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= rows.Count) return;
                DownloadRecord record = rows[e.RowIndex].Record;
                e.ToolTipText = RecordDetail(record) + (String.IsNullOrWhiteSpace(record.FilePath) ? "" : Environment.NewLine + record.FilePath) + Environment.NewLine + record.UpdatedAt;
            };
            grid.CellFormatting += delegate(object sender, DataGridViewCellFormattingEventArgs e)
            {
                if (e.RowIndex < 0 || e.RowIndex >= rows.Count || e.ColumnIndex < 0 || grid.Columns[e.ColumnIndex].Name != "State") return;
                DownloadRecord record = rows[e.RowIndex].Record;
                e.CellStyle.ForeColor = record.State == "Failed" || record.State == "Action required"
                    ? palette.Error : record.State == "Completed" ? palette.Success : palette.Text;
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
            warning.Name = "HistoryWarning";
            warning.Tag = "muted";
            warning.AutoSize = true;
            warning.Dock = DockStyle.Top;
            warning.UseMnemonic = false;
            warning.Visible = false;
            warning.Margin = new Padding(0, 7, 0, 0);
            warning.TextChanged += delegate { warning.Visible = !String.IsNullOrWhiteSpace(warning.Text); };
            body.Controls.Add(warning, 0, 4);
            body.SizeChanged += delegate { warning.MaximumSize = detail.MaximumSize = new Size(Math.Max(200, body.ClientSize.Width - 8), 0); };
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
                if (filter.SelectedIndex > 0)
                    shown = shown.Where(record => record.State == FilterStates[filter.SelectedIndex]);
                loading = true;
                rows.RaiseListChangedEvents = false;
                rows.Clear();
                foreach (DownloadRecord record in shown)
                {
                    string source = RetrySource(record);
                    rows.Add(new HistoryRow { Record = record, RetrySourcePage = source,
                        Selected = source != null && selected.Contains(Key(record)) });
                }
                rows.RaiseListChangedEvents = true;
                rows.ResetBindings();
                UpdateRetryCells();
                if (focused != null)
                    for (int i = 0; i < rows.Count; i++)
                        if (Key(rows[i].Record) == focused) { grid.CurrentCell = grid.Rows[i].Cells["Title"]; break; }
                warning.Text = readWarning() ?? "";
                count.Text = I18n.T("{0} audio record(s)", rows.Count);
            }
            catch (Exception ex) { warning.Text = I18n.T("Could not read history: {0}", ex.Message); }
            finally
            {
                rows.RaiseListChangedEvents = true;
                loading = false;
                UpdateButtons();
            }
        }

        private static string Key(DownloadRecord record)
        { return String.IsNullOrEmpty(record.Id) ? record.SourcePage ?? record.Title ?? "" : record.Id; }
        private static bool CanRetryState(DownloadRecord record)
        { return record != null && (record.State == "Failed" || record.State == "Cancelled"); }

        internal static string RetrySource(DownloadRecord record)
        {
            if (!CanRetryState(record)) return null;
            string id, canonical;
            if (AudioSources.TryYouTubeId(record.SourcePage, out id))
                return "https://www.youtube.com/watch?v=" + id;
            return SearchCollector.TrySongUrl(record.SourcePage, out id, out canonical) ? canonical : null;
        }

        private static string RecordDetail(DownloadRecord record)
        {
            if (CanRetryState(record) && RetrySource(record) == null)
            {
                Uri source;
                if (Uri.TryCreate(record.SourcePage, UriKind.Absolute, out source) &&
                    (source.Scheme == Uri.UriSchemeHttps || source.Scheme == Uri.UriSchemeHttp))
                    return I18n.T("Paste the original audio link again in Search to retry.");
                return I18n.T("This song has no valid source page. Search again.");
            }
            return record.Detail ?? "";
        }

        private async Task RetrySelectedAsync()
        {
            if (operationBusy) return;
            grid.EndEdit();
            var chosen = rows.Where(x => x.Selected && x.RetrySourcePage != null).ToList();
            if (chosen.Count == 0) return;
            foreach (HistoryRow row in chosen) row.Selected = false;
            try { await retry(chosen.Select(row => row.Record).ToList()); }
            catch (Exception ex) { if (!IsDisposed) warning.Text = I18n.T("Could not retry: {0}", ex.Message); }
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

        public void SetOperationBusy(bool busy)
        {
            if (IsDisposed || operationBusy == busy) return;
            operationBusy = busy;
            UpdateRetryCells();
            UpdateButtons();
        }

        private void UpdateRetryCells()
        {
            for (int i = 0; i < rows.Count; i++)
                grid.Rows[i].Cells["Selected"].ReadOnly = operationBusy || rows[i].RetrySourcePage == null;
        }

        private void UpdateButtons()
        {
            if (loading || IsDisposed) return;
            retryButton.Enabled = !operationBusy && rows.Any(x => x.Selected && x.RetrySourcePage != null);
            DownloadRecord current = CurrentRecord();
            openButton.Enabled = current != null && !String.IsNullOrWhiteSpace(current.FilePath) && File.Exists(current.FilePath);
            if (current != null)
            {
                string full = RecordDetail(current);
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
            filter.Width = FilterStates.Max(key => TextRenderer.MeasureText(I18n.T(key), Font).Width) + 36;
            grid.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.DisableResizing;
            grid.ColumnHeadersHeight = Font.Height + 20;
            grid.Columns["Selected"].Width = TextRenderer.MeasureText(I18n.T("Select"), Font).Width + 40;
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
            filter.Items.AddRange(FilterStates.Select(key => I18n.T(key)).ToArray());
            filter.SelectedIndex = Math.Max(0, selected);
            loading = false;
            RefreshRecords();
            ApplyReadingSize(readingPoints);
            grid.Invalidate();
        }
    }
}
