using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace WordGit
{
    internal enum ProjectAction { None, Create, Fetch, Push, Receive, Open, Relink, Commit }

    // A WordGit project is a folder whose documents share one history repository and one remote,
    // each document keeping its own branches. Without a project the dialog offers to create one;
    // otherwise it lists the documents with their state and the project-wide actions.
    internal sealed class ProjectDialog : Form
    {
        internal readonly TextBox Folder = new TextBox { Dock = DockStyle.Fill, AccessibleName = UiText.ProjectFolder };
        internal readonly ListView Documents = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true,
            MultiSelect = false, HideSelection = false, ShowItemToolTips = true, AccessibleName = UiText.ProjectDocuments };
        internal ProjectAction Action { get; private set; }
        internal string SelectedFolder { get; private set; }
        internal string SelectedDocument { get; private set; }
        internal string SelectedFileId { get; private set; }
        internal string RelinkTarget { get; private set; }
        // ProjectAction.Commit: the project paths to commit and the shared message.
        internal string[] CommitPaths { get; private set; }
        internal string CommitMessage { get; private set; }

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
            var dialog = new ProjectDialog(UiText.ProjectCreateTitle);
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
            var intro = DialogLayout.Label(UiText.ProjectCreateIntro);
            layout.Controls.Add(intro, 0, 0);
            var folderRow = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill, ColumnCount = 2 };
            folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            folderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            dialog.Folder.Text = documentFolder ?? "";
            var choose = DialogLayout.Button(UiText.CommonChoose);
            choose.Margin = new Padding(8, 0, 0, 0);
            choose.Click += (sender, args) => {
                using (var picker = new FolderBrowserDialog { Description = UiText.ProjectPickFolder, SelectedPath = dialog.Folder.Text })
                    if (picker.ShowDialog(dialog) == DialogResult.OK) dialog.Folder.Text = picker.SelectedPath;
            };
            folderRow.Controls.Add(dialog.Folder, 0, 0);
            folderRow.Controls.Add(choose, 1, 0);
            layout.Controls.Add(folderRow, 0, 1);
            var note = Note(UiText.ProjectCreateNote + "\r\n\r\n" + UiText.ProjectCreateNoteMove);
            note.Name = "projectNote";
            DialogTheme.MarkMuted(note);
            layout.Controls.Add(note, 0, 2);
            var actions = DialogLayout.Buttons(true);
            actions.WrapContents = true;
            var cancel = DialogLayout.Button(UiText.CommonCancel);
            cancel.DialogResult = DialogResult.Cancel;
            var accept = DialogLayout.Button(UiText.ProjectCreate);
            dialog.Folder.TextChanged += (sender, args) => accept.Enabled = !String.IsNullOrWhiteSpace(dialog.Folder.Text);
            accept.Click += (sender, args) => {
                var folder = dialog.Folder.Text.Trim();
                if (!Directory.Exists(folder))
                {
                    ThemedMessageBox.Show(dialog, UiText.ProjectNeedExistingFolder, "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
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
            DialogLayout.UseCrispText(dialog);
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
            var dialog = new ProjectDialog(view.Title);
            dialog.ClientSize = new Size(DialogLayout.ScaleWidth(780, dialog.Font), DialogLayout.ScaleWidth(450, dialog.Font));
            dialog.MinimumSize = new Size(DialogLayout.ScaleWidth(680, dialog.Font), DialogLayout.ScaleWidth(400, dialog.Font));
            var linked = !String.IsNullOrEmpty(project.Url);
            var layout = DialogLayout.Stack(5);
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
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
            var pathColumn = documents.Columns.Add(UiText.ProjectColumnDocument, 260);
            var branchColumn = documents.Columns.Add(UiText.ProjectColumnBranch, 112);
            var localColumn = documents.Columns.Add(UiText.ProjectColumnLocal, 130);
            var remoteColumn = documents.Columns.Add(UiText.ProjectColumnRemote, 150);
            Action fitColumns = () =>
            {
                branchColumn.Width = Math.Max(DialogLayout.ScaleWidth(112, dialog.Font),
                    TextRenderer.MeasureText(UiText.ProjectColumnBranch, dialog.Font).Width + 18);
                localColumn.Width = Math.Max(DialogLayout.ScaleWidth(130, dialog.Font),
                    TextRenderer.MeasureText(UiText.ProjectColumnLocal, dialog.Font).Width + 18);
                remoteColumn.Width = Math.Max(DialogLayout.ScaleWidth(150, dialog.Font),
                    TextRenderer.MeasureText(UiText.ProjectColumnRemote, dialog.Font).Width + 18);
                var available = documents.ClientSize.Width;
                if (available <= 0) return;
                var fixedWidth = branchColumn.Width + localColumn.Width + remoteColumn.Width;
                var target = Math.Max(180, available - fixedWidth);
                if (pathColumn.Width != target) pathColumn.Width = target;
            };
            documents.SizeChanged += (sender, args) => fitColumns();
            dialog.Shown += (sender, args) => fitColumns();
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
            var overviewNote = DialogLayout.Label(UiText.ProjectOverviewNote);
            DialogTheme.MarkMuted(overviewNote);
            layout.Controls.Add(overviewNote, 0, 3);

            var actions = DialogLayout.Buttons(true);
            actions.WrapContents = true;
            var close = DialogLayout.Button(UiText.CommonClose);
            close.DialogResult = DialogResult.Cancel;
            var relink = DialogLayout.Button(UiText.ProjectRelink);
            relink.Name = "projectRelink";
            var open = DialogLayout.Button(UiText.ProjectOpen);
            open.Name = "projectOpen";
            var receive = DialogLayout.Button(UiText.ProjectReceive);
            receive.Name = "projectReceive";
            var push = DialogLayout.Button(UiText.ProjectPushAll);
            push.Name = "projectPush";
            var fetch = DialogLayout.Button(UiText.ProjectFetchAll);
            fetch.Name = "projectFetch";
            var commitAll = DialogLayout.Button(UiText.ProjectCommitAll);
            commitAll.Name = "projectCommitAll";
            var commitCandidates = CommitCandidates(project);
            commitAll.Enabled = commitCandidates.Length > 0;
            commitAll.Click += (sender, args) =>
            {
                string message;
                var paths = PickCommitDocuments(dialog, commitCandidates, out message);
                if (paths == null) return;
                dialog.CommitPaths = paths;
                dialog.CommitMessage = message;
                dialog.Finish(ProjectAction.Commit, project.Root, null);
            };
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
            actions.Controls.Add(commitAll);
            actions.Controls.Add(receive);
            actions.Controls.Add(push);
            actions.Controls.Add(fetch);
            layout.Controls.Add(actions, 0, 4);
            dialog.CancelButton = close;
            Action syncWrap = () =>
            {
                var wrapW = Math.Max(200, dialog.ClientSize.Width - layout.Padding.Horizontal - 4);
                folder.MaximumSize = new Size(wrapW, 0);
                remote.MaximumSize = new Size(wrapW, 0);
                overviewNote.MaximumSize = new Size(wrapW, 0);
                fitColumns();
            };
            dialog.ClientSizeChanged += (sender, args) => syncWrap();
            dialog.FontChanged += (sender, args) =>
            {
                var minW = DialogLayout.ScaleWidth(680, dialog.Font);
                var minH = DialogLayout.ScaleWidth(400, dialog.Font);
                dialog.MinimumSize = new Size(minW, minH);
                syncWrap();
            };
            DialogLayout.UseCrispText(dialog);
            syncWrap();
            return dialog;
        }

        // Documents the batch commit offers: registered ones with changes or without a commit,
        // and documents of the folder not yet in the project.
        internal static string[] CommitCandidates(ProjectOverview project)
        {
            return project.Files.Where(file => file.WorkingState == "changed" || file.WorkingState == "noCommit")
                .Select(file => file.Path).Concat(project.Untracked ?? new string[0]).ToArray();
        }

        // Lets the user tick the documents to commit and write the shared message; null when cancelled.
        internal static string[] PickCommitDocuments(IWin32Window owner, string[] candidates, out string message)
        {
            message = null;
            if (candidates.Length == 0)
            {
                ThemedMessageBox.Show(owner, UiText.ProjectCommitAllNone, "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return null;
            }
            using (var form = CommitPicker(candidates))
            {
                if (form.ShowDialog(owner) != DialogResult.OK) return null;
                var list = (CheckedListBox)form.Controls.Find("commitDocuments", true)[0];
                message = ((TextBox)form.Controls.Find("commitAllMessage", true)[0]).Text.Trim();
                return list.CheckedItems.Cast<string>().ToArray();
            }
        }

        internal static Form CommitPicker(string[] candidates)
        {
            var form = new ProjectDialog(UiText.ProjectCommitAllTitle);
            form.FormBorderStyle = FormBorderStyle.Sizable;
            form.ShowInTaskbar = false;
            form.ClientSize = new Size(DialogLayout.ScaleWidth(560, form.Font), DialogLayout.ScaleWidth(400, form.Font));
            form.MinimumSize = new Size(DialogLayout.ScaleWidth(460, form.Font), DialogLayout.ScaleWidth(320, form.Font));
            var layout = DialogLayout.Stack(5);
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            form.Controls.Add(layout);
            var intro = DialogLayout.Label(UiText.ProjectCommitAllIntro);
            layout.Controls.Add(intro, 0, 0);
            var list = new CheckedListBox { Name = "commitDocuments", Dock = DockStyle.Fill, CheckOnClick = true, IntegralHeight = false,
                AccessibleName = UiText.ProjectDocuments };
            foreach (var path in candidates) list.Items.Add(path, true);
            layout.Controls.Add(list, 0, 1);
            layout.Controls.Add(DialogLayout.Label(UiText.ProjectCommitAllMessage), 0, 2);
            var message = new TextBox { Name = "commitAllMessage", Dock = DockStyle.Top, MaxLength = 400,
                AccessibleName = UiText.ProjectCommitAllMessage, Text = UiText.Format(UiText.ProjectCommitAllDefault, candidates.Length) };
            layout.Controls.Add(message, 0, 3);
            var buttons = DialogLayout.Buttons(true);
            var cancel = DialogLayout.Button(UiText.CommonCancel);
            cancel.DialogResult = DialogResult.Cancel;
            var accept = DialogLayout.Button(UiText.ProjectCommitAllOk);
            accept.Name = "commitAllAccept";
            accept.DialogResult = DialogResult.OK;
            DialogTheme.MarkPrimary(accept);
            Action update = () => accept.Enabled = list.CheckedItems.Count > 0 && !String.IsNullOrWhiteSpace(message.Text);
            // ItemCheck fires before the check state changes.
            list.ItemCheck += (sender, args) =>
            {
                if (form.IsDisposed || !form.IsHandleCreated) return;
                try { form.BeginInvoke(update); }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
            };
            message.TextChanged += (sender, args) => update();
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(accept);
            layout.Controls.Add(buttons, 0, 4);
            form.AcceptButton = accept;
            form.CancelButton = cancel;
            form.ActiveControl = message;
            layout.SizeChanged += (sender, args) => intro.MaximumSize = new Size(Math.Max(120, layout.ClientSize.Width - 8), 0);
            DialogLayout.UseCrispText(form);
            update();
            return form;
        }

        private static string PickRelinkTarget(Form owner, ProjectOverview project, ProjectOverview.File missing)
        {
            if (project.Untracked != null && project.Untracked.Length > 0)
            {
                using (var picker = new ProjectDialog(UiText.ProjectRelinkTitle) { ClientSize = new Size(560, 320), MinimumSize = new Size(500, 280) })
                {
                    var layout = DialogLayout.Stack(3);
                    layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                    layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                    layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                    picker.Controls.Add(layout);
                    layout.Controls.Add(DialogLayout.Label(UiText.Format(UiText.ProjectRelinkHint, missing.Path)), 0, 0);
                    var list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false };
                    list.Items.AddRange(project.Untracked);
                    list.SelectedIndex = 0;
                    layout.Controls.Add(list, 0, 1);

                    string chosen = null;
                    var buttons = DialogLayout.Buttons(true);
                    var cancel = DialogLayout.Button(UiText.CommonCancel);
                    cancel.DialogResult = DialogResult.Cancel;
                    var browse = DialogLayout.Button(UiText.ProjectRelinkBrowse);
                    var confirm = DialogLayout.Button(UiText.ProjectRelinkOk);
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
                    DialogLayout.UseCrispText(picker);
                    return picker.ShowDialog(DialogPlacement.Prepare(picker, owner)) == DialogResult.OK ? chosen : null;
                }
            }
            return BrowseDocx(owner, project.Root);
        }

        private static string BrowseDocx(IWin32Window owner, string folder)
        {
            using (var dialog = new OpenFileDialog
            {
                Title = UiText.ProjectRelinkPick,
                Filter = UiText.PickerWordDocuments + " (*.docx)|*.docx",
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
        // the current theme's tone colour.
        private static ListViewItem Row(string path, string branch, ProjectRowView view)
        {
            var item = new ListViewItem(new[] { path, branch, view.Local, view.Remote ?? "—" });
            DialogTheme.SetItemTone(item, view.Tone);
            item.ForeColor = PaneTheme.Current().ToneInk(view.Tone);
            item.ToolTipText = view.State;
            return item;
        }

        private static Label Note(string text)
        {
            return new Label
            {
                AutoSize = true,
                Margin = new Padding(0, 8, 0, 4), Text = text
            };
        }
    }
}
