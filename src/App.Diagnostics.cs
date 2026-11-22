// YRT-GPT. The public report can be shared manually after preview.
using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private const string DiagnosticIssuesUrl = GitHubProjectUrl + "/issues/new";
        private DiagnosticJournal diagnostics;
        private bool betaDiagnostics;
        private bool diagnosticsRequested, betaDiagnosticsRequested;

        internal void SetDiagnosticsEdition(bool beta)
        {
            if (diagnostics != null) return;
            betaDiagnostics = beta;
            diagnostics = new DiagnosticJournal(dataDir, beta) { Enabled = beta ? betaDiagnosticsRequested : diagnosticsRequested };
            diagnostics.Record(DiagnosticArea.Session, DiagnosticOutcome.Started, 0, null);
        }

        internal void RecordApplicationError(Exception error)
        {
            if (diagnostics != null) diagnostics.Record(DiagnosticArea.Application, DiagnosticOutcome.Failed, 0, error);
        }

        internal void FlushDiagnostics()
        {
            if (diagnostics != null) diagnostics.Flush();
        }

        private long StartDiagnosticTiming()
        {
            return diagnostics != null && diagnostics.Enabled ? Stopwatch.GetTimestamp() : -1;
        }

        private void FinishDiagnostic(DiagnosticArea area, DiagnosticOutcome outcome, long start, Exception error = null)
        {
            if (diagnostics == null || start < 0) return;
            long elapsed = (long)((Stopwatch.GetTimestamp() - start) * (1000.0 / Stopwatch.Frequency));
            diagnostics.Record(area, outcome, elapsed, error);
        }

        private void BuildDiagnosticSettings()
        {
            SetDiagnosticsEdition(false);
            var choice = SettingsChoice("DiagnosticsChoice", new[] { "Diagnostics off", "Keep diagnostics on this device" },
                diagnostics.Enabled ? 1 : 0, index => SetDiagnosticsPreference(index == 1));
            AddSettingsField("User Experience Improvement Program", choice);
            var description = new Label
            {
                Name = "DiagnosticsDescription", AutoSize = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Tag = "muted",
                Margin = new Padding(0, 0, 0, DesignPixels(7)),
                Text = I18n.T("Records contain timings, outcomes and error categories.") + Environment.NewLine +
                    I18n.T(betaDiagnostics ? "Beta diagnostics are stored on this device. You can preview and export them." :
                        "Diagnostics stay on this device. Preview a report before sharing it yourself.")
            };
            description.Font = WorkspaceFont(Math.Max(9, readingPoints - 2));
            AddSettingsAction(description);

            var actions = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, WrapContents = true, Margin = Padding.Empty, Tag = "card" };
            Button view = SettingsButton("Preview diagnostic report", "PreviewDiagnosticReport");
            Button clear = SettingsButton("Clear diagnostic records", "ClearDiagnosticRecords");
            view.Click += async delegate { await ShowDiagnosticPreviewAsync(); };
            clear.Click += async delegate
            {
                if (MessageBox.Show(this, I18n.T("Clear stored diagnostic records?"), I18n.T("User Experience Improvement Program"),
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                try
                {
                    await Task.Run((Action)diagnostics.Clear);
                    if (!IsDisposed) SetStatus("Diagnostic records cleared.", false);
                }
                catch (Exception error)
                {
                    if (!IsDisposed) ReportDiagnosticFileError();
                    Debug.WriteLine(error.GetType().Name);
                }
            };
            actions.Controls.AddRange(new Control[] { view, clear });
            AddSettingsAction(actions);
        }

        private void SetDiagnosticsPreference(bool enabled)
        {
            bool previous = diagnostics.Enabled;
            if (betaDiagnostics) betaDiagnosticsRequested = enabled;
            else diagnosticsRequested = enabled;
            if (!SaveSettings())
            {
                if (betaDiagnostics) betaDiagnosticsRequested = previous;
                else diagnosticsRequested = previous;
                RebuildSettingsPage();
                ShowSettingsSaveError();
                return;
            }
            diagnostics.Enabled = enabled;
            if (enabled) diagnostics.Record(DiagnosticArea.Session, DiagnosticOutcome.Started, 0, null);
        }

        private async Task ShowDiagnosticPreviewAsync()
        {
            string report;
            try { report = await Task.Run((Func<string>)diagnostics.Preview); }
            catch (Exception error) { if (!IsDisposed) ReportDiagnosticFileError(); Debug.WriteLine(error.GetType().Name); return; }
            if (closing || IsDisposed) return;
            using (Form dialog = CreateDiagnosticPreview(report)) dialog.ShowDialog(this);
        }

        private Form CreateDiagnosticPreview(string report)
        {
            var dialog = CreateTextWindow("Preview diagnostic report", report, false);
            var text = (TextBox)dialog.Controls.Find("InformationText", true)[0];
            text.Name = "DiagnosticPreviewText";
            text.Text = AlignDiagnosticPreview(report);
            text.WordWrap = false;
            text.ScrollBars = ScrollBars.Both;
            text.TabStop = false;
            var reportFont = new Font("Consolas", Math.Max(10, readingPoints - 3), FontStyle.Regular, GraphicsUnit.Point);
            text.Font = reportFont;
            text.Disposed += delegate { reportFont.Dispose(); };
            var controls = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, WrapContents = true, Padding = new Padding(0, DesignPixels(10), 0, 0) };
            Button save = SettingsButton("Export report…", "ExportDiagnosticReport");
            save.Click += delegate
            {
                using (var picker = new SaveFileDialog { FileName = "YRT-Music-diagnostics.txt", DefaultExt = "txt", Filter = I18n.T("Text report|*.txt") })
                {
                    if (picker.ShowDialog(dialog) != DialogResult.OK) return;
                    try { SaveDiagnosticReport(picker.FileName, report); }
                    catch (IOException) { ReportDiagnosticFileError(); }
                    catch (UnauthorizedAccessException) { ReportDiagnosticFileError(); }
                }
            };
            controls.Controls.Add(save);
            if (!betaDiagnostics)
            {
                Button copy = SettingsButton("Copy report", "CopyDiagnosticReport");
                copy.Click += delegate
                {
                    try { Clipboard.SetText(report); }
                    catch (System.Runtime.InteropServices.ExternalException) { ReportDiagnosticFileError(); }
                };
                Button github = SettingsButton("Open GitHub Issues", "OpenDiagnosticIssues");
                github.Click += delegate { OpenGitHubPage(DiagnosticIssuesUrl); };
                controls.Controls.AddRange(new Control[] { copy, github });
            }
            Button close = SettingsButton("Close", "CloseDiagnosticPreview");
            close.DialogResult = DialogResult.Cancel;
            controls.Controls.Add(close);
            dialog.CancelButton = close;
            dialog.Controls.Add(controls);
            dialog.Shown += delegate
            {
                close.Focus();
                text.SelectionStart = 0;
                text.SelectionLength = 0;
            };
            palette.Apply(dialog);
            return dialog;
        }

        private static string AlignDiagnosticPreview(string report)
        {
            var contents = new StringBuilder();
            using (var reader = new StringReader(report))
            {
                contents.AppendLine(reader.ReadLine());
                string line;
                while ((line = reader.ReadLine()) != null)
                {
                    string[] fields = line.Split('\t');
                    if (fields.Length != 6) continue;
                    contents.AppendFormat("{0,-30}{1,-13}{2,-11}{3,-13}{4,12}  {5,11}",
                        fields[0], fields[1], fields[2], fields[3], fields[4], fields[5]).AppendLine();
                }
            }
            return contents.ToString();
        }

        internal static void SaveDiagnosticReport(string filePath, string report)
        {
            File.WriteAllText(filePath, report, new UTF8Encoding(false));
        }

        private void ReportDiagnosticFileError()
        {
            MessageBox.Show(this, I18n.T("Could not access diagnostic records."),
                I18n.T("User Experience Improvement Program"), MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}

