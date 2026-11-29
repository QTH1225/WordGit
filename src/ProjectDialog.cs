using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace WordGit
{
    internal enum ProjectAction { None, Create, Fetch, Push, Receive, Open }

    // A WordGit project is a folder whose documents share one history repository and one remote,
    // each document keeping its own branches. Without a project the dialog offers to create one;
    // otherwise it lists the documents with their state and the project-wide actions.
    internal sealed class ProjectDialog : Form
    {
        internal readonly TextBox Folder = new TextBox { Dock = DockStyle.Fill, AccessibleName = "项目文件夹" };
        internal readonly ListView Documents = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            MultiSelect = false, HideSelection = false, AccessibleName = "项目稿件" };
        internal ProjectAction Action { get; private set; }
        internal string SelectedFolder { get; private set; }
        internal string SelectedDocument { get; private set; }

        private ProjectDialog(string title)
        {
            Text = title;
            Font = SystemFonts.MessageBoxFont;
            AutoScaleMode = AutoScaleMode.Font;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
        }

        // The document is not in a project: choose the folder that becomes one.
        internal static ProjectDialog ForFolder(string documentFolder)
        {
            var dialog = new ProjectDialog("WordGit · 设为项目") { ClientSize = new Size(600, 300), MinimumSize = new Size(540, 330) };
            var layout = DialogLayout.Stack(5);
            for (var row = 0; row < 5; row++) layout.RowStyles.Add(new RowStyle(row == 3 ? SizeType.Percent : SizeType.AutoSize, row == 3 ? 100 : 0));
            dialog.Controls.Add(layout);
            layout.Controls.Add(DialogLayout.Label("当前稿件不在 WordGit 项目中。选择要设为项目的文件夹："), 0, 0);
            var folderRow = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2 };
            folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            dialog.Folder.Text = documentFolder ?? "";
            var choose = DialogLayout.Button("选择…");
            choose.Margin = new Padding(8, 0, 0, 0);
            choose.Click += (sender, args) => {
                using (var picker = new FolderBrowserDialog { Description = "选择要设为 WordGit 项目的文件夹", SelectedPath = dialog.Folder.Text })
                    if (picker.ShowDialog(dialog) == DialogResult.OK) dialog.Folder.Text = picker.SelectedPath;
            };
            folderRow.Controls.Add(dialog.Folder, 0, 0);
            folderRow.Controls.Add(choose, 1, 0);
            layout.Controls.Add(folderRow, 0, 1);
            layout.Controls.Add(new Label { AutoSize = false, Height = 4 }, 0, 2);
            layout.Controls.Add(Note("文件夹（含子文件夹）中的所有 .docx 共用一个历史仓库和一个远程仓库，各自保留独立的分支与版本。" +
                "已有的单稿件历史会并入项目，提交不变。\r\n\r\n移动或重命名项目内的稿件不会丢失历史；项目文件夹中会生成一个名为 .wordgit 的小文件，请勿删除。"), 0, 3);
            var actions = DialogLayout.Buttons(true);
            var cancel = DialogLayout.Button("取消");
            cancel.DialogResult = DialogResult.Cancel;
            var accept = DialogLayout.Button("设为项目");
            dialog.Folder.TextChanged += (sender, args) => accept.Enabled = !String.IsNullOrWhiteSpace(dialog.Folder.Text);
            accept.Click += (sender, args) => {
                var folder = dialog.Folder.Text.Trim();
                if (!Directory.Exists(folder))
                {
                    MessageBox.Show(dialog, "请选择一个已经存在的文件夹。", "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                dialog.Finish(ProjectAction.Create, Path.GetFullPath(folder), null);
            };
            actions.Controls.Add(cancel);
            actions.Controls.Add(accept);
            layout.Controls.Add(actions, 0, 4);
            dialog.AcceptButton = accept;
            dialog.CancelButton = cancel;
            accept.Enabled = !String.IsNullOrWhiteSpace(dialog.Folder.Text);
            return dialog;
        }

        // The documents of a project and the actions that cover all of them.
        internal static ProjectDialog ForProject(ProjectOverview project)
        {
            var dialog = new ProjectDialog("WordGit · 项目「" + project.Name + "」") { ClientSize = new Size(720, 440), MinimumSize = new Size(600, 400) };
            var linked = !String.IsNullOrEmpty(project.Url);
            var layout = DialogLayout.Stack(5);
            for (var row = 0; row < 5; row++) layout.RowStyles.Add(new RowStyle(row == 2 ? SizeType.Percent : SizeType.AutoSize, row == 2 ? 100 : 0));
            dialog.Controls.Add(layout);
            var folder = DialogLayout.Label("项目文件夹：" + project.Root);
            folder.AutoEllipsis = true;
            layout.Controls.Add(folder, 0, 0);
            layout.Controls.Add(DialogLayout.Label(linked ? "远程仓库：" + project.Url : "远程仓库：尚未关联（在任一稿件中点击「关联仓库」，项目内所有稿件共用）"), 0, 1);
            var documents = dialog.Documents;
            documents.Columns.Add("稿件", 260);
            documents.Columns.Add("当前分支", 100);
            documents.Columns.Add("本地", 130);
            documents.Columns.Add("远程", 150);
            foreach (var file in project.Files)
            {
                var item = new ListViewItem(new[] { file.Path, file.Branch ?? "", WorkingText(file.WorkingState), linked ? RemoteText(file.Remote) : "—" });
                if (file.WorkingState != "missing") item.Tag = project.Absolute(file.Path);
                documents.Items.Add(item);
            }
            foreach (var file in project.IncomingFiles)
                documents.Items.Add(new ListViewItem(new[] { file.Path, "—", file.Blocked ? "同名文件已存在" : "尚未获取", "协作者新增" }) { ForeColor = SystemColors.GrayText });
            foreach (var path in project.Untracked)
                documents.Items.Add(new ListViewItem(new[] { path, "—", "尚未提交", "—" }) { Tag = project.Absolute(path), ForeColor = SystemColors.GrayText });
            layout.Controls.Add(documents, 0, 2);
            layout.Controls.Add(DialogLayout.Label("首次提交后，新稿件自动纳入项目。获取与推送一次覆盖全部稿件；拉取与合并在各稿件中进行。"), 0, 3);

            var actions = DialogLayout.Buttons(true);
            var close = DialogLayout.Button("关闭");
            close.DialogResult = DialogResult.Cancel;
            var open = DialogLayout.Button("打开所选");
            var receive = DialogLayout.Button("获取新稿件");
            var push = DialogLayout.Button("推送全部");
            var fetch = DialogLayout.Button("获取全部");
            fetch.Enabled = push.Enabled = linked;
            receive.Enabled = project.IncomingFiles.Any(file => !file.Blocked);
            Func<string> selected = () => documents.SelectedItems.Count == 1 ? documents.SelectedItems[0].Tag as string : null;
            documents.SelectedIndexChanged += (sender, args) => open.Enabled = selected() != null;
            documents.DoubleClick += (sender, args) => { if (selected() != null) dialog.Finish(ProjectAction.Open, project.Root, selected()); };
            open.Click += (sender, args) => dialog.Finish(ProjectAction.Open, project.Root, selected());
            receive.Click += (sender, args) => dialog.Finish(ProjectAction.Receive, project.Root, null);
            push.Click += (sender, args) => dialog.Finish(ProjectAction.Push, project.Root, null);
            fetch.Click += (sender, args) => dialog.Finish(ProjectAction.Fetch, project.Root, null);
            open.Enabled = false;
            actions.Controls.Add(close);
            actions.Controls.Add(open);
            actions.Controls.Add(receive);
            actions.Controls.Add(push);
            actions.Controls.Add(fetch);
            layout.Controls.Add(actions, 0, 4);
            dialog.CancelButton = close;
            return dialog;
        }

        private void Finish(ProjectAction action, string folder, string document)
        {
            Action = action;
            SelectedFolder = folder;
            SelectedDocument = document;
            DialogResult = DialogResult.OK;
        }

        internal static string WorkingText(string state)
        {
            switch (state)
            {
                case "clean": return "与最新提交一致";
                case "changed": return "有未提交修改";
                case "missing": return "文件不在原位置";
                default: return "尚无提交";
            }
        }

        internal static string RemoteText(RemoteState remote)
        {
            if (remote == null || remote.LocalTip == null) return "—";
            if (remote.RemoteTip == null) return "尚未推送";
            if (remote.Unrelated) return "没有共同历史";
            if (remote.Ahead == 0 && remote.Behind == 0) return "已同步";
            return "领先 " + remote.Ahead + " / 落后 " + remote.Behind;
        }

        private static TextBox Note(string text)
        {
            return new TextBox { Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None, BackColor = SystemColors.Control,
                ForeColor = SystemColors.ControlText, Dock = DockStyle.Fill, ScrollBars = ScrollBars.Vertical, TabStop = false, Text = text };
        }
    }
}
