using System;
using System.Drawing;
using System.IO;
using System.Windows.Forms;

namespace WordGit
{
    internal sealed class RemoteOptions
    {
        internal string Url, Branch, Folder;
    }

    internal sealed class RemoteDialog : Form
    {
        internal readonly TextBox Url = new TextBox { Dock = DockStyle.Fill, AccessibleName = "远程仓库地址" };
        internal readonly TextBox Branch = new TextBox { Dock = DockStyle.Fill, AccessibleName = UiText.RemoteBranch };
        internal readonly TextBox Folder = new TextBox { Dock = DockStyle.Fill, AccessibleName = "克隆到的文件夹" };
        internal RemoteOptions Options { get; private set; }

        internal const string InsecureRemoteWarning = UiText.RemoteInsecure;

        // clone: download a project or a standalone document into a folder; otherwise link the
        // current document (or its whole project, when `project` names one) to a remote.
        internal RemoteDialog(bool clone, string url = null, string branch = "main", string project = null)
        {
            Text = clone ? UiText.RemoteCloneTitle : project != null ? UiText.RemoteLinkProjectTitle : UiText.RemoteLinkTitle;
            Font = DialogLayout.UiFont;
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterParent;
            var width = DialogLayout.ScaleWidth(620, Font);
            ClientSize = new Size(width, clone ? 400 : 340);
            MinimumSize = new Size(Math.Min(width, DialogLayout.ScaleWidth(560, Font)), clone ? 400 : 340);
            MinimizeBox = false;
            MaximizeBox = false;
            var layout = DialogLayout.Stack(9);
            layout.Dock = DockStyle.Top;
            layout.AutoSize = true;
            layout.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (var row = 0; row < 9; row++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);
            var intro = DialogLayout.Label(clone ? "支持 GitHub、Gitee 或自建的 Gitea / GitLab 上的 WordGit 仓库。"
                : project != null ? UiText.Format(UiText.RemoteProjectIntro, project)
                : UiText.RemoteDocumentIntro);
            var urlLabel = DialogLayout.Label("仓库地址（HTTPS / SSH，例如 https://git.example.com/用户/仓库.git）");
            layout.Controls.Add(intro, 0, 0);
            layout.Controls.Add(urlLabel, 0, 1);
            Url.Text = url ?? "";
            Url.ReadOnly = false;
            layout.Controls.Add(Url, 0, 2);
            var branchLabel = DialogLayout.Label(clone ? UiText.RemoteBranchClone : UiText.RemoteBranch);
            layout.Controls.Add(branchLabel, 0, 3);
            Branch.Text = branch;
            layout.Controls.Add(Branch, 0, 4);
            var folderRow = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, ColumnCount = 2, Visible = clone };
            folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var choose = DialogLayout.Button("选择文件夹…");
            choose.Margin = new Padding(8, 0, 0, 0);
            choose.Click += (sender, args) => {
                using (var picker = new FolderBrowserDialog { Description = "选择克隆到的文件夹（项目会还原其中的目录结构）", ShowNewFolderButton = true })
                    if (picker.ShowDialog(this) == DialogResult.OK) Folder.Text = picker.SelectedPath;
            };
            folderRow.Controls.Add(Folder, 0, 0);
            folderRow.Controls.Add(choose, 1, 0);
            var folderLabel = DialogLayout.Label(UiText.RemoteFolder);
            folderLabel.Visible = clone;
            layout.Controls.Add(folderLabel, 0, 5);
            layout.Controls.Add(folderRow, 0, 6);
            var note = new Label
            {
                Name = "remoteNote", AutoSize = true,
                Margin = new Padding(0, 10, 0, 4),
                Text = clone ? UiText.RemoteCloneNote + "\r\n\r\n" + UiText.RemoteCloneLogin
                    : UiText.RemoteLinkNote + "\r\n\r\n首次 HTTPS 连接可能由 Git 凭据管理器打开浏览器登录。获取不会覆盖当前稿，双方修改通过 Word 修订合并。"
            };
            DialogTheme.MarkMuted(note);
            layout.Controls.Add(note, 0, 7);
            var actions = DialogLayout.Buttons(true);
            var cancel = DialogLayout.Button(UiText.CommonCancel);
            cancel.DialogResult = DialogResult.Cancel;
            var accept = DialogLayout.Button(clone ? UiText.RemoteClone : UiText.RemoteLinkFetch);
            accept.Enabled = false;
            EventHandler validate = (sender, args) => accept.Enabled = !String.IsNullOrWhiteSpace(Url.Text) &&
                !String.IsNullOrWhiteSpace(Branch.Text) && (!clone || !String.IsNullOrWhiteSpace(Folder.Text));
            Url.TextChanged += validate;
            Branch.TextChanged += validate;
            Folder.TextChanged += validate;
            accept.Click += (sender, args) => {
                try {
                    var normalized = Url.Text.Trim();
                    var folder = clone ? Path.GetFullPath(Folder.Text.Trim()) : null;
                    if (clone && File.Exists(folder))
                        throw new IOException("请选择一个文件夹作为克隆位置。");
                    if (normalized.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                        ThemedMessageBox.Show(this, InsecureRemoteWarning, UiText.RemoteInsecureTitle, MessageBoxButtons.YesNo,
                            MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
                    Options = new RemoteOptions { Url = normalized, Branch = Branch.Text.Trim(), Folder = folder };
                    DialogResult = DialogResult.OK;
                } catch (Exception error) { ThemedMessageBox.Show(this, error.Message, "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            };
            actions.Controls.Add(cancel);
            actions.Controls.Add(accept);
            layout.Controls.Add(actions, 0, 8);
            AcceptButton = accept;
            CancelButton = cancel;
            validate(this, EventArgs.Empty);
            DialogLayout.UseCrispText(this);
            DialogLayout.FitContentHeight(this, layout, wrapWidth =>
            {
                intro.MaximumSize = new Size(wrapWidth, 0);
                urlLabel.MaximumSize = new Size(wrapWidth, 0);
                branchLabel.MaximumSize = new Size(wrapWidth, 0);
                note.MaximumSize = new Size(wrapWidth, 0);
            });
        }
    }
}
