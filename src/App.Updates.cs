// YRT-GPT. Manual public Release checks and themed product information windows.
using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace YrtMusic
{
    public sealed partial class MainForm
    {
        private const string GitHubProjectUrl = "https://github.com/yrt-coder/YRTMusic";
        private const string GitHubReleasesUrl = GitHubProjectUrl + "/releases";
        private Action<string> githubPageOpener;
        private Func<CancellationToken, Task<UpdateCheckResult>> updateCheckOverride;

        private Form CreateProductDialog(string title, string name)
        {
            Rectangle area = Screen.FromControl(this).WorkingArea;
            return new Form { Name = name, Text = I18n.T(title) + " · " + I18n.T("YRT Music"), StartPosition = FormStartPosition.CenterParent,
                Font = new Font("Microsoft YaHei UI", readingPoints, GraphicsUnit.Point), AutoScaleMode = AutoScaleMode.None,
                BackColor = palette.Background, ForeColor = palette.Text, MinimizeBox = false, MaximizeBox = false,
                ShowInTaskbar = false, Padding = new Padding(Math.Max(16, Font.Height / 2)),
                Size = new Size(Math.Min(area.Width - 60, Font.Height * 29), Math.Min(area.Height - 60, Font.Height * 22)),
                Icon = Icon == null ? null : (Icon)Icon.Clone() };
        }

        private Button ProductButton(string text, string name)
        {
            return new RoundedWorkspaceButton { Name = name, Text = I18n.T(text), AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(14, 7, 14, 7), Margin = new Padding(6), UseVisualStyleBackColor = false };
        }

        private Label ProductLabel(string text, string name)
        {
            return new Label { Name = name, Text = text, AutoSize = true, Anchor = AnchorStyles.None,
                TextAlign = ContentAlignment.MiddleCenter, Margin = new Padding(8) };
        }

        private TableLayoutPanel ProductContent(Form dialog)
        {
            Panel scroll = new Panel { Dock = DockStyle.Fill, AutoScroll = true };
            TableLayoutPanel content = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 1, GrowStyle = TableLayoutPanelGrowStyle.AddRows };
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            scroll.Controls.Add(content); dialog.Controls.Add(scroll);
            return content;
        }

        private void AddProductIdentity(Form dialog, TableLayoutPanel content, bool updates)
        {
            int side = Math.Max(64, Font.Height * 3);
            PictureBox image = new PictureBox { Name = "ProductLogo", Size = new Size(side, side), SizeMode = PictureBoxSizeMode.Zoom,
                Anchor = AnchorStyles.None, Image = ExtractBrandImage(Icon), Margin = new Padding(8, 12, 8, 8) };
            content.Controls.Add(image);
            Label name = ProductLabel(I18n.T("YRT Music"), "ProductName");
            name.Font = new Font("Microsoft YaHei UI", readingPoints * 1.4f, FontStyle.Bold, GraphicsUnit.Point);
            content.Controls.Add(name);
            content.Controls.Add(ProductLabel(I18n.T("Version: {0}", ReleaseHistory.CurrentVersion), updates ? "UpdateCurrentVersion" : "AboutVersion"));
            string date = ReleaseHistory.CurrentFormalDate;
            content.Controls.Add(ProductLabel(String.IsNullOrEmpty(date) ? I18n.T("Not yet formally published") : I18n.T("Date: {0}", ReleaseHistory.FormatDate(date)), updates ? "UpdateCurrentDate" : "AboutFormalDate"));
            if (!updates)
            {
                content.Controls.Add(ProductLabel("MIT", "AboutLicense"));
                Label summary = ProductLabel(I18n.T("Search, play and download music."), "AboutDescription");
                summary.MaximumSize = new Size(Math.Max(240, dialog.ClientSize.Width - dialog.Padding.Horizontal - 40), 0);
                content.Controls.Add(summary);
            }
            dialog.FormClosed += delegate { if (image.Image != null) { image.Image.Dispose(); image.Image = null; } name.Font.Dispose(); };
        }

        private Form CreateAboutWindow()
        {
            Form dialog = CreateProductDialog("About", "ProductAboutWindow");
            TableLayoutPanel content = ProductContent(dialog);
            AddProductIdentity(dialog, content, false);
            FlowLayoutPanel actions = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.None, WrapContents = true, Margin = new Padding(8) };
            Button check = ProductButton("Check for updates...", "AboutCheckUpdates");
            Button log = ProductButton("Change log", "AboutChangeLog");
            check.Click += delegate { using (Form updates = CreateUpdateWindow()) updates.ShowDialog(dialog); };
            log.Click += delegate { using (Form changes = CreateTextWindow("Change log", ReleaseHistory.RenderVersionHistory(), false)) { changes.Name = "ProductChangeLogWindow"; changes.ShowDialog(dialog); } };
            actions.Controls.Add(check); actions.Controls.Add(log); content.Controls.Add(actions);
            LinkLabel project = new LinkLabel { Name = "AboutGitHubProject", Text = "github.com/yrt-coder/YRTMusic", AutoSize = true,
                Anchor = AnchorStyles.None, Margin = new Padding(12, 20, 12, 12) };
            project.LinkClicked += delegate { OpenGitHubPage(GitHubProjectUrl); };
            content.Controls.Add(project);
            Button close = ProductButton("OK", "AboutOK"); close.DialogResult = DialogResult.OK; content.Controls.Add(close);
            dialog.AcceptButton = dialog.CancelButton = close;
            palette.Apply(dialog); return dialog;
        }

        private Form CreateUpdateWindow()
        {
            Form dialog = CreateProductDialog("Check for updates...", "ProductUpdateWindow");
            TableLayoutPanel content = ProductContent(dialog);
            AddProductIdentity(dialog, content, true);
            Label result = ProductLabel(I18n.T("Click Check for updates (Beta) to check GitHub."), "UpdateStatus");
            result.MaximumSize = new Size(Math.Max(240, dialog.ClientSize.Width - dialog.Padding.Horizontal - 50), 0);
            content.Controls.Add(result);
            Button check = ProductButton("Check for updates (Beta)", "CheckUpdatesBeta");
            Button open = ProductButton("Go to GitHub downloads", "OpenGitHubRelease");
            Button close = ProductButton("Close", "UpdateClose"); close.DialogResult = DialogResult.Cancel;
            content.Controls.Add(check); content.Controls.Add(open); content.Controls.Add(close);
            dialog.CancelButton = close;
            string target = GitHubReleasesUrl;
            CancellationTokenSource request = null;
            dialog.FormClosing += delegate { if (request != null) request.Cancel(); };
            open.Click += delegate { OpenGitHubPage(target); };
            check.Click += async delegate
            {
                if (request != null) return;
                CancellationTokenSource pending = new CancellationTokenSource(); request = pending;
                check.Enabled = false; result.Text = I18n.T("Checking GitHub...");
                palette.Apply(dialog);
                try
                {
                    UpdateCheckResult response = updateCheckOverride == null
                        ? await new UpdateClient().CheckStableAsync(ReleaseHistory.CurrentVersion, "v" + ReleaseHistory.CurrentVersion, ReleaseHistory.CurrentFormalDate, pending.Token)
                        : await updateCheckOverride(pending.Token);
                    if (pending.IsCancellationRequested || dialog.IsDisposed || dialog.Disposing) return;
                    result.Text = UpdateStatusText(response);
                    if (response.StableRelease != null && response.StableRelease.ReleasePageUri != null) target = response.StableRelease.ReleasePageUri.AbsoluteUri;
                    if (!String.IsNullOrEmpty(response.CurrentFormalDate))
                    {
                        Control[] dates = dialog.Controls.Find("UpdateCurrentDate", true);
                        if (dates.Length == 1) dates[0].Text = I18n.T("Date: {0}", ReleaseHistory.FormatDate(response.CurrentFormalDate));
                    }
                }
                catch (OperationCanceledException) { }
                catch (Exception) { if (!dialog.IsDisposed && !dialog.Disposing) result.Text = I18n.T("Unable to check for updates. Please try again later."); }
                finally
                {
                    if (Object.ReferenceEquals(request, pending)) request = null;
                    pending.Dispose();
                    if (!dialog.IsDisposed && !dialog.Disposing) { check.Enabled = true; palette.Apply(dialog); }
                }
            };
            palette.Apply(dialog); return dialog;
        }

        private static string UpdateStatusText(UpdateCheckResult response)
        {
            string version = response.StableRelease == null ? "" : response.StableRelease.NormalizedVersion;
            switch (response.Status)
            {
                case UpdateCheckStatus.UpdateAvailable: return I18n.T("Software update available: v{0}", version);
                case UpdateCheckStatus.UpToDate: return I18n.T("You are using the latest version.");
                case UpdateCheckStatus.LocalAhead: return I18n.T("This version is newer than the GitHub release. GitHub has not caught up yet.");
                case UpdateCheckStatus.NoStableRelease: return I18n.T("No formal release is available on GitHub.");
                case UpdateCheckStatus.InvalidResponse: return I18n.T("The GitHub release could not be verified.");
                default: return I18n.T("Unable to check for updates. Please try again later.");
            }
        }

        private void OpenGitHubPage(string target)
        {
            Uri address;
            if (target == GitHubProjectUrl || target == GitHubReleasesUrl || target == DiagnosticIssuesUrl && !betaDiagnostics) address = new Uri(target);
            else
            {
                const string releaseTagPrefix = GitHubReleasesUrl + "/tag/";
                if (String.IsNullOrEmpty(target) || !target.StartsWith(releaseTagPrefix, StringComparison.Ordinal) ||
                    !UpdateClient.TryValidateReleasePage(target, target.Substring(releaseTagPrefix.Length), out address)) return;
            }
            try
            {
                if (githubPageOpener != null) githubPageOpener(address.AbsoluteUri);
                else Process.Start(new ProcessStartInfo(address.AbsoluteUri) { UseShellExecute = true });
            }
            catch (Exception error) { MessageBox.Show(this, error.Message, I18n.T("{0} · Notice", I18n.T("YRT Music")), MessageBoxButtons.OK, MessageBoxIcon.Information); }
        }
    }
}
