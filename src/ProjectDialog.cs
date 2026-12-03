using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace WordGit
{
    internal enum ProjectAction { None, Create, Fetch, Push, Receive, Open, Relink }

    // A WordGit project is a folder whose documents share one history repository and one remote,
    // each document keeping its own branches. Without a project the dialog offers to create one;
    // otherwise it lists the documents with their state and the project-wide actions.
    internal sealed class ProjectDialog : Form
    {
        internal readonly TextBox Folder = new TextBox { Dock = DockStyle.Fill, AccessibleName = "项目文件夹" };
        internal readonly ListView Documents = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            MultiSelect = false, HideSelection = false, ShowItemToolTips = true, AccessibleName = "项目稿件" };
        internal ProjectAction Action { get; private set; }
        internal string SelectedFolder { get; private set; }
        internal string SelectedDocument { get; private set; }
        internal string SelectedFileId { get; private set; }
        internal string RelinkTarget { get; private set; }

        private ProjectDialog(string title)
        {
            Text = title;
            Font = DialogLayout.UiFont;
            AutoScaleMode = AutoScaleMode.Font;
            if (DialogLayout.AppIcon != null) Icon = DialogLayout.AppIcon;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            MaximizeBox = false;
        }

        // The document is not in a project: choose the folder that becomes one.
        internal static ProjectDialog ForFolder(string documentFolder)
        {
            var dialog = new ProjectDialog("WordGit · 设为项目");
            var width = DialogLayout.ScaleWidth(600, dialog.Font);
            dialog.ClientSize = new Size(width, 280);
            dialog.MinimumSize = new Size(Math.Min(width, DialogLayout.ScaleWidth(540, dialog.Font)), 280);
            var layout = DialogLayout.Stack(4);
            layout.Dock = DockStyle.Top;
            layout.AutoSize = true;
            layout.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (var row = 0; row < 4; row++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            dialog.Controls.Add(layout);
            var intro = DialogLayout.Label("当前稿件不在 WordGit 项目中。选择要设为项目的文件夹：");
            layout.Controls.Add(intro, 0, 0);
            var folderRow = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, ColumnCount = 2 };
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
            var note = Note("文件夹（含子文件夹）中的所有 .docx 共用一个历史仓库和一个远程仓库，各自保留独立的分支与版本。" +
                "已有的单稿件历史会并入项目，提交不变。\r\n\r\n移动或重命名项目内的稿件不会丢失历史；项目文件夹中会生成一个名为 .wordgit 的小文件，请勿删除。");
            note.Name = "projectNote";
            layout.Controls.Add(note, 0, 2);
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
            layout.Controls.Add(actions, 0, 3);
            dialog.AcceptButton = accept;
            dialog.CancelButton = cancel;
            accept.Enabled = !String.IsNullOrWhiteSpace(dialog.Folder.Text);
            DialogLayout.FitContentHeight(dialog, layout, wrapWidth =>
            {
                intro.MaximumSize = new Size(wrapWidth, 0);
                note.MaximumSize = new Size(wrapWidth, 0);
            });
            return dialog;
        }

        // The documents of a project and the actions that cover all of them. Every text comes from
        // the kernel's project view (title, folder and remote lines, the local / remote columns).
        internal static ProjectDialog ForProject(ProjectOverview project)
        {
            var view = project.View;
            var dialog = new ProjectDialog(view.Title) { ClientSize = new Size(760, 440), MinimumSize = new Size(680, 400) };
            var linked = !String.IsNullOrEmpty(project.Url);
            var layout = DialogLayout.Stack(5);
            for (var row = 0; row < 5; row++) layout.RowStyles.Add(new RowStyle(row == 2 ? SizeType.Percent : SizeType.AutoSize, row == 2 ? 100 : 0));
            dialog.Controls.Add(layout);
            var folder = DialogLayout.Label(view.Folder);
            folder.Name = "projectFolder";
            folder.AutoEllipsis = true;
            layout.Controls.Add(folder, 0, 0);
            var remote = DialogLayout.Label(view.Remote);
            remote.Name = "projectRemote";
            layout.Controls.Add(remote, 0, 1);
            var documents = dialog.Documents;
            documents.Name = "projectDocuments";
            documents.Columns.Add("稿件", 260);
            documents.Columns.Add("当前分支", 100);
            documents.Columns.Add("本地", 130);
            documents.Columns.Add("远程", 150);
            var missingItems = new System.Collections.Generic.Dictionary<ListViewItem, ProjectOverview.File>();
            foreach (var file in project.Files)
            {
                var item = Row(file.Path, file.Branch ?? "", file.View);
                if (file.WorkingState != "missing") item.Tag = project.Absolute(file.Path);
                else missingItems[item] = file;
                documents.Items.Add(item);
            }
            foreach (var file in project.IncomingFiles)
                documents.Items.Add(Row(file.Path, "—", file.View));
            foreach (var path in project.Untracked)
            {
                var item = Row(path, "—", view.Untracked);
                item.Tag = project.Absolute(path);
                documents.Items.Add(item);
            }
            layout.Controls.Add(documents, 0, 2);
            layout.Controls.Add(DialogLayout.Label("首次提交后自动纳入项目；改名且修改后若失联，可选中点击「关联新路径…」接续历史。"), 0, 3);

            var actions = DialogLayout.Buttons(true);
            var close = DialogLayout.Button("关闭");
            close.DialogResult = DialogResult.Cancel;
            var relink = DialogLayout.Button("关联新路径…");
            relink.Name = "projectRelink";
            var open = DialogLayout.Button("打开所选");
            open.Name = "projectOpen";
            var receive = DialogLayout.Button("获取新稿件");
            receive.Name = "projectReceive";
            var push = DialogLayout.Button("推送全部");
            push.Name = "projectPush";
            var fetch = DialogLayout.Button("获取全部");
            fetch.Name = "projectFetch";
            fetch.Enabled = push.Enabled = linked;
            receive.Enabled = project.IncomingFiles.Any(file => !file.Blocked);
            Func<string> selected = () => documents.SelectedItems.Count == 1 ? documents.SelectedItems[0].Tag as string : null;
            Func<ProjectOverview.File> selectedMissing = () =>
            {
                if (documents.SelectedItems.Count != 1) return null;
                ProjectOverview.File missing;
                return missingItems.TryGetValue(documents.SelectedItems[0], out missing) ? missing : null;
            };
            documents.SelectedIndexChanged += (sender, args) =>
            {
                open.Enabled = selected() != null;
                var missing = selectedMissing();
                relink.Enabled = missing != null && !String.IsNullOrEmpty(missing.Id);
            };
            documents.DoubleClick += (sender, args) => { if (selected() != null) dialog.Finish(ProjectAction.Open, project.Root, selected()); };
            open.Click += (sender, args) => dialog.Finish(ProjectAction.Open, project.Root, selected());
            relink.Click += (sender, args) =>
            {
                var missing = selectedMissing();
                if (missing == null || String.IsNullOrEmpty(missing.Id)) return;
                var target = PickRelinkTarget(dialog, project, missing);
                if (!String.IsNullOrEmpty(target))
                    dialog.FinishRelink(project.Root, missing.Id, target);
            };
            receive.Click += (sender, args) => dialog.Finish(ProjectAction.Receive, project.Root, null);
            push.Click += (sender, args) => dialog.Finish(ProjectAction.Push, project.Root, null);
            fetch.Click += (sender, args) => dialog.Finish(ProjectAction.Fetch, project.Root, null);
            open.Enabled = false;
            relink.Enabled = false;
            actions.Controls.Add(close);
            actions.Controls.Add(relink);
            actions.Controls.Add(open);
            actions.Controls.Add(receive);
            actions.Controls.Add(push);
            actions.Controls.Add(fetch);
            layout.Controls.Add(actions, 0, 4);
            dialog.CancelButton = close;
            return dialog;
        }

        private static string PickRelinkTarget(Form owner, ProjectOverview project, ProjectOverview.File missing)
        {
            if (project.Untracked != null && project.Untracked.Length > 0)
            {
                using (var picker = new ProjectDialog("WordGit · 关联新路径") { ClientSize = new Size(560, 320), MinimumSize = new Size(500, 280) })
                {
                    var layout = DialogLayout.Stack(3);
                    layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                    layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                    layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                    picker.Controls.Add(layout);
                    layout.Controls.Add(DialogLayout.Label("为「" + missing.Path + "」选择改名或移动后的新文档，以接续原有分支和提交历史："), 0, 0);
                    var list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
                    list.Items.AddRange(project.Untracked);
                    list.SelectedIndex = 0;
                    layout.Controls.Add(list, 0, 1);

                    string chosen = null;
                    var buttons = DialogLayout.Buttons(true);
                    var cancel = DialogLayout.Button("取消");
                    cancel.DialogResult = DialogResult.Cancel;
                    var browse = DialogLayout.Button("浏览其他 .docx…");
                    var confirm = DialogLayout.Button("确认关联");
                    browse.Click += (sender, args) =>
                    {
                        var browsed = BrowseDocx(picker, project.Root);
                        if (!String.IsNullOrEmpty(browsed))
                        {
                            chosen = browsed;
                            picker.DialogResult = DialogResult.OK;
                        }
                    };
                    Action accept = () =>
                    {
                        var relative = list.SelectedItem as string;
                        if (String.IsNullOrEmpty(relative)) return;
                        chosen = project.Absolute(relative);
                        picker.DialogResult = DialogResult.OK;
                    };
                    confirm.Click += (sender, args) => accept();
                    list.DoubleClick += (sender, args) => accept();
                    buttons.Controls.Add(cancel);
                    buttons.Controls.Add(browse);
                    buttons.Controls.Add(confirm);
                    layout.Controls.Add(buttons, 0, 2);
                    picker.AcceptButton = confirm;
                    picker.CancelButton = cancel;
                    return picker.ShowDialog(owner) == DialogResult.OK ? chosen : null;
                }
            }
            return BrowseDocx(owner, project.Root);
        }

        private static string BrowseDocx(IWin32Window owner, string folder)
        {
            using (var dialog = new OpenFileDialog
            {
                Title = "选择改名或移动后的新稿件",
                Filter = "Word 文档 (*.docx)|*.docx",
                InitialDirectory = Directory.Exists(folder) ? folder : ""
            })
                return dialog.ShowDialog(owner) == DialogResult.OK ? dialog.FileName : null;
        }

        private void Finish(ProjectAction action, string folder, string document)
        {
            Action = action;
            SelectedFolder = folder;
            SelectedDocument = document;
            DialogResult = DialogResult.OK;
        }

        private void FinishRelink(string folder, string fileId, string target)
        {
            Action = ProjectAction.Relink;
            SelectedFolder = folder;
            SelectedFileId = fileId;
            RelinkTarget = target;
            DialogResult = DialogResult.OK;
        }

        // A document row: the kernel's local and remote columns ("—" without a remote column) in
        // the system colour of its tone (the dialog is not themed).
        private static ListViewItem Row(string path, string branch, ProjectRowView view)
        {
            var item = new ListViewItem(new[] { path, branch, view.Local, view.Remote ?? "—" });
            if (view.Tone == "warning") item.ForeColor = Color.FromArgb(176, 92, 0);
            else if (view.Tone == "muted") item.ForeColor = SystemColors.GrayText;
            item.ToolTipText = view.State;
            return item;
        }

        private static Label Note(string text)
        {
            return new Label
            {
                AutoSize = true, ForeColor = SystemColors.ControlText,
                Margin = new Padding(0, 8, 0, 4), Text = text
            };
        }
    }
}
