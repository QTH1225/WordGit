using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WordGit
{
    // WordGit no longer requires Git for Windows: when the kernel finds no Git, the add-in offers to
    // download the pinned MinGit (domestic mirrors first, SHA-256 checked by the kernel) or to
    // install it from a ZIP the user downloaded elsewhere.
    internal static class GitSetup
    {
        // The kernel reports a missing Git with the error code git_missing.
        internal static bool IsMissingGit(Exception error)
        {
            for (var current = error; current != null; current = current.InnerException)
            {
                var service = current as ServiceException;
                if (service != null && service.Code == "git_missing") return true;
            }
            return false;
        }

        // Asks how to get Git, then runs the install in the usual background progress window.
        internal static void Offer(IWin32Window owner, string reason = null, Action finished = null)
        {
            string archive;
            using (var dialog = new GitSetupDialog(reason))
            {
                if (dialog.ShowDialog(DialogPlacement.Prepare(dialog, owner)) != DialogResult.OK) return;
                archive = dialog.Archive;
            }
            Install(owner, archive, finished);
        }

        internal static void Install(IWin32Window owner, string archive, Action finished = null)
        {
            var operation = Guid.NewGuid().ToString("N");
            Dialogs.ShowBackgroundOperation(owner, archive == null ? UiText.GitDownload : UiText.GitInstall, async token =>
            {
                if (token.CanBeCanceled)
                    token.Register(() =>
                    {
                        try { ServiceClient.Connect().CancelOperation(operation); }
                        catch (Exception error) { AppPaths.LogError("cancel git install: " + error); }
                    });
                var client = ServiceClient.Connect();
                return await Task.Run(() => client.InstallGit(archive, operation));
            }, finished, archive == null ? UiText.GitDownloadingProgress : UiText.GitVerifyingProgress, operation);
        }
    }

    internal sealed class GitSetupDialog : Form
    {
        internal string Archive { get; private set; }

        internal GitSetupDialog(string reason)
        {
            Text = UiText.GitTitle;
            Font = DialogLayout.UiFont;
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(DialogLayout.ScaleWidth(500, Font), 200);

            var layout = DialogLayout.Stack(3);
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var intro = DialogLayout.Label((String.IsNullOrWhiteSpace(reason) ? "" : reason.Trim() + Environment.NewLine + Environment.NewLine) +
                UiText.GitSetupIntro);
            intro.Name = "gitSetupIntro";
            layout.Controls.Add(intro, 0, 0);
            var note = DialogLayout.Label(UiText.GitSetupNote);
            DialogTheme.MarkMuted(note);
            layout.Controls.Add(note, 0, 1);

            var actions = DialogLayout.Buttons(true);
            var cancel = DialogLayout.Button(UiText.CommonCancel);
            cancel.Name = "gitSetupCancel";
            cancel.DialogResult = DialogResult.Cancel;
            var local = DialogLayout.Button(UiText.GitChooseLocal);
            local.Name = "gitSetupLocal";
            local.Click += (sender, args) => ChooseArchive();
            var download = DialogLayout.Button(UiText.GitAutoDownload);
            download.Name = "gitSetupDownload";
            download.Click += (sender, args) => { Archive = null; DialogResult = DialogResult.OK; };
            actions.Controls.Add(cancel);
            actions.Controls.Add(local);
            actions.Controls.Add(download);
            layout.Controls.Add(actions, 0, 2);
            AcceptButton = download;
            CancelButton = cancel;
            Controls.Add(layout);
            DialogLayout.UseCrispText(this);
            DialogLayout.FitContentHeight(this, layout, width =>
            {
                intro.MaximumSize = new Size(width, 0);
                note.MaximumSize = new Size(width, 0);
            });
        }

        private void ChooseArchive()
        {
            using (var picker = new OpenFileDialog
            {
                Title = UiText.GitPickArchive,
                Filter = UiText.GitArchiveFilter,
                CheckFileExists = true
            })
            {
                if (picker.ShowDialog(this) != DialogResult.OK) return;
                Archive = Path.GetFullPath(picker.FileName);
                DialogResult = DialogResult.OK;
            }
        }
    }
}
