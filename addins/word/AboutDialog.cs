using System;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WordGit
{
    internal sealed class AboutDialog : Form
    {
        private readonly CancellationTokenSource cancellation = new CancellationTokenSource();
        private readonly Func<CancellationToken, Task<UpdateResult>> check;
        private readonly Func<string> buildDiagnostics;
        private readonly Button checkButton = DialogLayout.Button(UiText.AboutCheckUpdates);
        private readonly Button copyDiagnosticsButton = DialogLayout.Button(UiText.AboutCopyDiagnostics);
        private readonly Button exportDiagnosticsButton = DialogLayout.Button(UiText.DiagnosticsExport);
        private readonly Button openLogsButton = DialogLayout.Button(UiText.AboutOpenLogs);
        private readonly Button gitButton = DialogLayout.Button(UiText.AboutInstallGit);
        private readonly Label updateStatus = new Label
        {
            Name = "updateStatus", AccessibleName = UiText.AboutUpdateStatus, AutoSize = true, Dock = DockStyle.Fill,
            BackColor = SystemColors.Window, ForeColor = SystemColors.WindowText, Visible = false,
            Padding = new Padding(10, 7, 10, 7), Margin = new Padding(0, 8, 0, 0)
        };
        private bool checking;

        internal AboutDialog(Func<CancellationToken, Task<UpdateResult>> check = null, Func<string> buildDiagnostics = null)
        {
            this.check = check ?? (token => UpdateChecker.CheckAsync(AppInfo.DisplayVersion, UpdatePreferences.IncludeBeta, token));
            this.buildDiagnostics = buildDiagnostics ?? (() =>
            {
                string serviceError;
                var info = ServiceClient.TryReadRunningInfo(out serviceError);
                return Diagnostics.BuildReport(info, serviceError, "Microsoft Word / COM Add-in");
            });
            Text = UiText.AboutTitle;
            Font = DialogLayout.UiFont;
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ClientSize = new Size(DialogLayout.ScaleWidth(490, Font), 210);
            ShowInTaskbar = false;
            MinimizeBox = MaximizeBox = false;

            var layout = DialogLayout.Stack(6);
            layout.Dock = DockStyle.Top;
            layout.AutoSize = true;
            layout.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            layout.Padding = new Padding(18, 14, 18, 12);
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (var row = 0; row < 6; row++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var header = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 0, 0, 8) };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var title = DialogLayout.Label("WordGit");
            title.Font = new Font(Font.FontFamily, 19, FontStyle.Bold);
            title.Margin = new Padding(0, 0, 14, 0);
            var version = DialogLayout.Label(UiText.Format(UiText.AboutVersion, AppInfo.DisplayVersion));
            version.Name = "aboutVersion";
            version.Anchor = AnchorStyles.Left;
            DialogTheme.MarkMuted(version);
            version.Margin = new Padding(0);
            header.Controls.Add(title, 0, 0);
            header.Controls.Add(version, 1, 0);
            layout.Controls.Add(header, 0, 0);

            var metadata = DialogLayout.Buttons(false);
            metadata.Margin = new Padding(0);
            metadata.WrapContents = true;
            metadata.Controls.Add(Link(UiText.Format(UiText.AboutAuthorLink, AppInfo.Author), AppInfo.AuthorUrl));
            metadata.Controls.Add(Link("GPL-3.0-only", AppInfo.LicenseUrl));
            layout.Controls.Add(metadata, 0, 1);

            var links = DialogLayout.Buttons(false);
            links.Margin = new Padding(0, 2, 0, 0);
            links.WrapContents = true;
            links.Controls.Add(Link(UiText.AboutRepository, AppInfo.ProjectUrl));
            links.Controls.Add(Link(UiText.AboutReleases, AppInfo.ReleasesUrl));
            links.Controls.Add(Link(UiText.AboutIssues, AppInfo.IssuesUrl));
            layout.Controls.Add(links, 0, 2);

            var supportTools = DialogLayout.Buttons(false);
            supportTools.Margin = new Padding(0, 6, 0, 0);
            supportTools.WrapContents = true;
            copyDiagnosticsButton.Name = "copyDiagnostics";
            checkButton.Name = "checkUpdates";
            copyDiagnosticsButton.Click += (sender, args) => CopyDiagnostics();
            exportDiagnosticsButton.Name = "exportDiagnostics";
            exportDiagnosticsButton.Click += async (sender, args) => await ExportDiagnosticsAsync();
            openLogsButton.Name = "openLogs";
            openLogsButton.Click += (sender, args) => Diagnostics.OpenLogDirectory(this);
            gitButton.Name = "installGit";
            gitButton.Click += (sender, args) => GitSetup.Offer(this, GitSummary());
            supportTools.Controls.Add(exportDiagnosticsButton);
            supportTools.Controls.Add(copyDiagnosticsButton);
            supportTools.Controls.Add(openLogsButton);
            supportTools.Controls.Add(gitButton);
            layout.Controls.Add(supportTools, 0, 3);

            DialogTheme.MarkCard(updateStatus);
            layout.Controls.Add(updateStatus, 0, 4);

            var actions = DialogLayout.Buttons(true);
            actions.WrapContents = true;
            var close = DialogLayout.Button(UiText.CommonClose);
            close.Click += (sender, args) => Close();
            CancelButton = close;
            DialogTheme.MarkPrimary(checkButton);
            checkButton.Click += async (sender, args) => await CheckForUpdatesAsync();
            actions.Controls.Add(close);
            actions.Controls.Add(checkButton);
            layout.Controls.Add(actions, 0, 5);

            // Keep the window width stable (growing if large fonts require it) and let height follow visible rows.
            Action wrap = () =>
            {
                var targetWidth = DialogLayout.ScaleWidth(490, Font);
                if (ClientSize.Width < targetWidth) ClientSize = new Size(targetWidth, ClientSize.Height);
                updateStatus.MaximumSize = new Size(Math.Max(140, ClientSize.Width - layout.Padding.Horizontal), 0);
                layout.PerformLayout();
                if (ClientSize.Height != layout.Height && layout.Height > 0)
                    ClientSize = new Size(ClientSize.Width, layout.Height);
            };
            ClientSizeChanged += (sender, args) => updateStatus.MaximumSize = new Size(Math.Max(140, ClientSize.Width - layout.Padding.Horizontal), 0);
            FontChanged += (sender, args) => wrap();
            layout.SizeChanged += (sender, args) => {
                if (ClientSize.Height != layout.Height) ClientSize = new Size(ClientSize.Width, layout.Height);
            };
            Controls.Add(layout);
            DialogLayout.UseCrispText(this);
            wrap();
        }

        // Current Git as the running kernel reports it ("当前 Git：…"), shown above the install choices.
        private static string GitSummary()
        {
            string serviceError;
            var info = ServiceClient.TryReadRunningInfo(out serviceError);
            return info == null || info.Git == null ? null : info.Git.Summary;
        }

        internal string CopyDiagnostics()
        {
            var report = buildDiagnostics();
            try
            {
                Clipboard.SetText(report);
                updateStatus.Text = UiText.AboutDiagnosticsCopied;
            }
            catch (ExternalException)
            {
                updateStatus.Text = UiText.AboutClipboardFailed;
            }
            updateStatus.Visible = true;
            return report;
        }

        // Writes the redacted diagnostics package through the kernel and shows it in Explorer.
        internal async Task ExportDiagnosticsAsync()
        {
            exportDiagnosticsButton.Enabled = false;
            updateStatus.Text = UiText.DiagnosticsExporting;
            updateStatus.Visible = true;
            try
            {
                var report = buildDiagnostics();
                var file = await Task.Run(() => ServiceClient.Connect().ExportDiagnostics(report, null, null));
                if (IsDisposed || Disposing) return;
                updateStatus.Text = UiText.Format(UiText.DiagnosticsExported, file);
                try
                {
                    using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "/select,\"" + file + "\"") { UseShellExecute = true })) { }
                }
                catch (Exception error) { AppPaths.LogError("reveal diagnostics: " + error.Message); }
            }
            catch (Exception error)
            {
                if (!IsDisposed && !Disposing) updateStatus.Text = Diagnostics.FormatUserError(error);
            }
            finally
            {
                if (!IsDisposed && !Disposing) exportDiagnosticsButton.Enabled = true;
            }
        }

        private LinkLabel Link(string text, string url)
        {
            var link = new LinkLabel { Text = text, AutoSize = true, Margin = new Padding(0, 3, 16, 5),
                AccessibleName = text, LinkBehavior = LinkBehavior.HoverUnderline, Tag = url };
            link.LinkClicked += (sender, args) => AppInfo.OpenLink(this, url);
            return link;
        }

        internal async Task CheckForUpdatesAsync()
        {
            if (checking || IsDisposed || Disposing) return;
            checking = true;
            checkButton.Enabled = false;
            updateStatus.Text = UiText.UpdateChecking;
            updateStatus.Visible = true;
            try
            {
                var result = await check(cancellation.Token);
                if (!IsDisposed && !Disposing)
                {
                    updateStatus.Text = result.Message;
                    UpdateDialog.ShowResult(this, result, true);
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception) { if (!IsDisposed && !Disposing) updateStatus.Text = UiText.AboutUpdateFailed; }
            finally
            {
                checking = false;
                if (!IsDisposed && !Disposing) checkButton.Enabled = true;
            }
        }

        internal static void ShowWindow(IWin32Window owner, bool checkUpdates)
        {
            var dialog = Application.OpenForms.OfType<AboutDialog>().FirstOrDefault(form => !form.IsDisposed);
            if (dialog == null) { dialog = new AboutDialog(); DialogPlacement.Show(dialog, owner); }
            else { if (dialog.WindowState == FormWindowState.Minimized) dialog.WindowState = FormWindowState.Normal; DialogPlacement.Center(dialog, owner); dialog.Activate(); }
            if (checkUpdates && !dialog.IsDisposed && dialog.IsHandleCreated)
            {
                try { dialog.BeginInvoke(new Action(async () => await dialog.CheckForUpdatesAsync())); }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !IsDisposed) { cancellation.Cancel(); cancellation.Dispose(); }
            base.Dispose(disposing);
        }
    }
}
