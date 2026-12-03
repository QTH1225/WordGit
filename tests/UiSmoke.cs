using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace WordGit
{
    internal static class UiSmoke
    {
        [STAThread]
        public static void Main(string[] args)
        {
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                PaneTheme.Override = PaneTheme.Light;
                // The pane talks to the core; keep it away from real history.
                if (String.IsNullOrEmpty(Environment.GetEnvironmentVariable("WORDGIT_HOME")))
                    Environment.SetEnvironmentVariable("WORDGIT_HOME", Path.Combine(Path.GetTempPath(), "wordgit-ui-" + Guid.NewGuid().ToString("N")));
                var day = DateTimeOffset.Now;
                var one = new string('a', 40);
                var two = new string('b', 40);
                var three = new string('c', 40);
                var four = new string('d', 40);
                var items = new List<Revision> {
                    RevisionFor(one, new[] { two, three }, day, "合并导师审阅稿", "HEAD -> main"),
                    RevisionFor(two, new[] { four }, day.AddMinutes(-5), "调整页眉并补充试验条件"),
                    RevisionFor(three, new[] { four }, day.AddMinutes(-8), "导师审阅版", "review"),
                    RevisionFor(four, new string[0], day.AddHours(-1), "初稿", "v0.1")
                };
                var graph = KernelGraph(items);
                VerifyKernelGraph(graph);
                VerifyCommitDialog(args[0]);
                VerifyDialogPlacement();
                VerifyWorkspaceCloseDialog(args[0]);
                VerifyDataDirectoryDialog(args[0]);
                using (var history = new HistoryDialog("论文独创性声明.docx", graph, true, one, "main",
                    new[] { "main", "review" }, branch => branch == "review" ? Linear(items[2], items[3]) : graph))
                {
                    Render(history, Path.Combine(args[0], "history-graph.png"));
                    history.Size = history.MinimumSize;
                    Render(history, Path.Combine(args[0], "history-graph-min.png"));
                    var grid = Descendants(history).OfType<DataGridView>().Single();
                    grid.Rows[2].Selected = true;
                    if (Named<Button>(history, HistoryDialog.ButtonName(HistoryAction.Preview)).Enabled ||
                        !Named<Button>(history, HistoryDialog.ButtonName(HistoryAction.Compare)).Enabled)
                        throw new InvalidOperationException("Invalid actions for multi-selection");
                    var filter = Descendants(history).OfType<ComboBox>().Single();
                    filter.SelectedItem = "review";
                    if (grid.RowCount != 2 || !Named<Button>(history, HistoryDialog.ButtonName(HistoryAction.SwitchBranch)).Enabled ||
                        !Named<Button>(history, HistoryDialog.ButtonName(HistoryAction.MergeBranch)).Enabled)
                        throw new InvalidOperationException("Invalid filtered branch state");
                    Render(history, Path.Combine(args[0], "history-branch-min.png"));
                }
                VerifyRibbon();
                VerifyAiSettingsAndDiffDialogs(args[0]);
                VerifyRemoteUi(args[0], items, graph);
                VerifyImportReview(args[0], items, graph);
                VerifyAboutDialog(args[0]);
                VerifyGitSetupDialog();
                VerifyUpdateDialog(args[0]);
                VerifyBackgroundOperationCancel();
                VerifyHistoryPane(args[0], items, graph, one, three);
                VerifySavedWorkingCopy();
                VerifyRevisionActions(args[0]);
                VerifyAsyncHistoryPane(args[0], graph);
                VerifyPaneReuse(graph);
                VerifyPaneDocking();
                VerifyMergeDraftPane(args[0], one, three);
                using (var compare = new HistoryDialog("论文独创性声明.docx", graph, true, one, command: HistoryAction.Compare))
                {
                    compare.Size = compare.MinimumSize;
                    Render(compare, Path.Combine(args[0], "compare-picker.png"));
                    var grid = Descendants(compare).OfType<DataGridView>().Single();
                    var button = (Button)compare.AcceptButton;
                    if (!grid.MultiSelect || button.Name != HistoryDialog.ButtonName(HistoryAction.Compare) || Descendants(compare).OfType<Button>().Count() != 2)
                        throw new InvalidOperationException("Compare entry should show only its own action and Cancel");
                    compare.Show();
                    grid.Rows[2].Selected = true;
                    button.PerformClick();
                    if (compare.DialogResult != DialogResult.OK || compare.Action != HistoryAction.Compare ||
                        compare.Basis.Id != three || compare.Other.Id != one)
                        throw new InvalidOperationException("Compare entry did not return the two chosen revisions");
                }
                using (var create = new HistoryDialog("论文独创性声明.docx", graph, true, three, command: HistoryAction.CreateBranch))
                {
                    create.Show();
                    var grid = Descendants(create).OfType<DataGridView>().Single();
                    if (grid.MultiSelect || grid.SelectedRows.Count != 1 || grid.SelectedRows[0].Index != 2)
                        throw new InvalidOperationException("Create entry should preselect the current tip");
                    ((Button)create.AcceptButton).PerformClick();
                    if (create.DialogResult != DialogResult.OK || create.Action != HistoryAction.CreateBranch || create.Basis.Id != three)
                        throw new InvalidOperationException("Create entry did not return the selected revision");
                }
                ComboBox branchChoice;
                using (var picker = Dialogs.BranchForm("论文独创性声明.docx", "main", new[] { "review", "draft" }, HistoryAction.MergeBranch, out branchChoice))
                {
                    picker.Size = picker.MinimumSize;
                    Render(picker, Path.Combine(args[0], "branch-picker.png"));
                    if ((string)branchChoice.SelectedItem != "review" || ((Button)picker.AcceptButton).Text != "生成修订稿")
                        throw new InvalidOperationException("Invalid branch merge picker");
                }
                Console.WriteLine("PASS: Ribbon XML and callbacks, focused version and branch pickers, history pane, kernel graph rows, graph selection, default and minimum-size layouts.");
            }
            catch (Exception error)
            {
                Console.Error.WriteLine(error.GetType().Name + ": " + error.Message);
                Environment.ExitCode = 1;
            }
        }

        private static void VerifyWorkspaceCloseDialog(string output)
        {
            using (var dialog = new WorkspaceCloseDialog(3))
            {
                Render(dialog, Path.Combine(output, "workspace-close.png"));
                dialog.Show();
                Application.DoEvents();
                var check = Descendants(dialog).OfType<CheckBox>().Single();
                VerifyWorkspaceCloseControls(dialog);
                if (check.Checked || ((Button)dialog.AcceptButton).Name != "closeCurrentTab")
                    throw new InvalidOperationException("Window close must start with a fresh checkbox and a current-tab default");
                ((Button)dialog.AcceptButton).PerformClick();
                if (dialog.DialogResult != DialogResult.OK || dialog.Choice != WorkspaceCloseAction.Current || dialog.Remember)
                    throw new InvalidOperationException("The current-tab choice should not be remembered by default");
            }
            using (var dialog = new WorkspaceCloseDialog(3))
            {
                dialog.Show();
                Descendants(dialog).OfType<CheckBox>().Single().Checked = true;
                Named<Button>(dialog, "closeAllTabs").PerformClick();
                if (dialog.DialogResult != DialogResult.OK || dialog.Choice != WorkspaceCloseAction.All || !dialog.Remember)
                    throw new InvalidOperationException("The all-tabs choice should carry the checked remember option");
            }
            using (var dialog = new WorkspaceCloseDialog(3))
            {
                dialog.Show();
                Descendants(dialog).OfType<CheckBox>().Single().Checked = true;
                ((Button)dialog.CancelButton).PerformClick();
                if (dialog.DialogResult != DialogResult.Cancel || dialog.Choice != WorkspaceCloseAction.Ask)
                    throw new InvalidOperationException("Cancelling a close dialog should not choose an action");
            }
            using (var dialog = new WorkspaceCloseDialog(12))
            using (var larger = new Font(dialog.Font.FontFamily, dialog.Font.Size * 1.5f))
            {
                dialog.Font = larger;
                Render(dialog, Path.Combine(output, "workspace-close-large.png"));
                dialog.Show();
                Application.DoEvents();
                VerifyWorkspaceCloseControls(dialog);
            }
            Console.WriteLine("PASS: close choices, remember checkbox, and full button edges at normal and large text sizes.");
        }

        private static void VerifyWorkspaceCloseControls(WorkspaceCloseDialog dialog)
        {
            var controls = Descendants(dialog).Where(control => control is Label || control is Button || control is CheckBox).ToArray();
            if (controls.Length != 5) throw new InvalidOperationException("Close-window controls are missing");
            foreach (var control in controls)
            {
                var bounds = control.Parent.RectangleToScreen(control.Bounds);
                for (var container = control.Parent; container != null; container = container.Parent)
                    if (!container.RectangleToScreen(container.ClientRectangle).Contains(bounds))
                        throw new InvalidOperationException("Clipped close-window control: " + control.Text);
                if (control is Button && dialog.ClientSize.Height - dialog.RectangleToClient(bounds).Bottom < 8)
                    throw new InvalidOperationException("Close-window button is missing its bottom margin: " + control.Text);
            }
        }

        private static void VerifyCommitDialog(string output)
        {
            TextBox subject, body;
            using (var form = Dialogs.CommitForm("提交到「论文独创性声明.docx」 · main", "", out subject, out body))
            {
                if (DialogLayout.AppIcon == null || !ReferenceEquals(form.Icon, DialogLayout.AppIcon))
                    throw new InvalidOperationException("Commit dialog is missing the embedded WordGit brand icon");
                var submit = Named<Button>(form, "commitAccept");
                if (submit.Enabled || subject.Multiline || !body.Multiline || !body.AcceptsReturn)
                    throw new InvalidOperationException("Commit title/body inputs are invalid");
                body.Text = "补充试验条件。";
                if (submit.Enabled) throw new InvalidOperationException("A commit without a title was accepted");
                subject.Text = "校正封面";
                body.Text = "补充 Word 版本管理记录。\r\n\r\n第二段保留换行。";
                if (!submit.Enabled || Dialogs.ComposeMessage(subject.Text, body.Text) !=
                    "校正封面\n\n补充 Word 版本管理记录。\n\n第二段保留换行。" ||
                    Dialogs.ComposeMessage("  标题  ", "  ") != "标题")
                    throw new InvalidOperationException("Commit title/body message formatting changed");
                Render(form, Path.Combine(output, "commit-dialog.png"));
                VerifyNoOverlap(form);
                if (body.Height < 180) throw new InvalidOperationException("Commit details area is too small");
                form.Size = form.MinimumSize;
                Render(form, Path.Combine(output, "commit-dialog-min.png"));
                VerifyNoOverlap(form);
            }
            using (var form = Dialogs.CommitForm("确认合并", "旧标题\n\n第一段\n第二段", out subject, out body))
            {
                if (subject.Text != "旧标题" || body.Text.Replace("\r\n", "\n") != "第一段\n第二段")
                    throw new InvalidOperationException("Existing commit text was not split correctly");
                form.Font = new Font(form.Font.FontFamily, 13.5f);
                Render(form, Path.Combine(output, "commit-dialog-large-font.png"));
                VerifyNoOverlap(form);
            }
            using (var branch = Dialogs.CommitForm("从旧版新建分支", "review/老师", out subject, out body, true))
            {
                if (body != null || subject.Multiline || branch.AcceptButton == null)
                    throw new InvalidOperationException("The branch-name dialog acquired a commit body field");
                Render(branch, Path.Combine(output, "create-branch-input.png"));
            }
            using (var form = Dialogs.CommitForm("提交到「论文独创性声明.docx」 · main", "", out subject, out body, false,
                token => System.Threading.Tasks.Task.FromResult(new CommitSuggestion
                {
                    Subject = "更新「2 实验方法」",
                    Body = "- 涉及章节：2 实验方法\n- 变更概览：修改 1 段，新增 2 段",
                    UsedAi = false,
                    StatusNote = "已按本地改动生成；点击「AI 设置…」可接入大模型。"
                })))
            {
                Render(form, Path.Combine(output, "commit-dialog-ai.png"));
                VerifyNoOverlap(form);
                form.Show();
                Application.DoEvents();
                var generate = Named<Button>(form, "generateCommitMessage");
                var settings = Named<Button>(form, "aiSettings");
                if (!generate.Visible || !settings.Visible)
                    throw new InvalidOperationException("AI commit assistant buttons are not visible");
                generate.PerformClick();
                var deadline = DateTime.UtcNow.AddSeconds(3);
                while (String.IsNullOrEmpty(subject.Text) && DateTime.UtcNow < deadline) Application.DoEvents();
                if (subject.Text != "更新「2 实验方法」" || !body.Text.Contains("变更概览"))
                    throw new InvalidOperationException("Commit suggestion button did not populate subject and details");
                var originalFont = form.Font;
                using (var larger = new Font(originalFont.FontFamily, 13.5f))
                {
                    form.Font = larger;
                    try
                    {
                        Render(form, Path.Combine(output, "commit-dialog-ai-large.png"));
                        VerifyNoOverlap(form);
                    }
                    finally { form.Font = originalFont; }
                }
                form.Size = form.MinimumSize;
                Render(form, Path.Combine(output, "commit-dialog-ai-min.png"));
                VerifyNoOverlap(form);
            }
        }

        private static void VerifyAiSettingsAndDiffDialogs(string output)
        {
            using (var dialog = new AiSettingsDialog(new AiCommitSettings { BaseUrl = "https://api.deepseek.com/v1", Model = "deepseek-chat", ApiKey = "sk-demo", Style = "detailed" }))
            {
                Render(dialog, Path.Combine(output, "ai-settings.png"));
                VerifyNoOverlap(dialog);
                var originalFont = dialog.Font;
                using (var larger = new Font(originalFont.FontFamily, 13.5f))
                {
                    dialog.Font = larger;
                    try
                    {
                        Render(dialog, Path.Combine(output, "ai-settings-large.png"));
                        VerifyNoOverlap(dialog);
                    }
                    finally { dialog.Font = originalFont; }
                }
                dialog.Show();
                Application.DoEvents();
                var keyBox = Named<TextBox>(dialog, "apiKey");
                var showCheck = Named<CheckBox>(dialog, "showApiKey");
                if (!keyBox.UseSystemPasswordChar) throw new InvalidOperationException("API Key must be masked by default");
                showCheck.Checked = true;
                if (keyBox.UseSystemPasswordChar) throw new InvalidOperationException("Show key checkbox did not reveal the API Key");
                Named<Button>(dialog, "clearAiSettings").PerformClick();
                if (dialog.DialogResult != DialogResult.OK || !dialog.Cleared)
                    throw new InvalidOperationException("Clear AI configuration button did not mark settings cleared");
            }
            var summary = new DiffSummary
            {
                HasHead = true,
                ModifiedParagraphs = 2,
                AddedParagraphs = 1,
                ChangedSections = new[] { "2 实验方法" },
                SuggestedSubject = "更新「2 实验方法」",
                DiffText = "改动统计：修改 2 段，新增 1 段\n涉及章节：2 实验方法\n\n## 2 实验方法\n- 旧试件描述\n+ 新复合试件描述"
            };
            using (var diffDialog = new DiffSummaryDialog("论文.docx · 提交 1a2b3c4d", summary))
            {
                Render(diffDialog, Path.Combine(output, "diff-summary-dialog.png"));
                VerifyNoOverlap(diffDialog);
            }
        }

        private static void VerifyDataDirectoryDialog(string output)
        {
            const string path = @"F:\试验文档\WordGit 提交历史";
            using (var dialog = new DataDirectoryDialog(path, true))
            {
                Render(dialog, Path.Combine(output, "data-directory-dialog.png"));
                VerifyNoOverlap(dialog);
                var directory = Named<TextBox>(dialog, "dataDirectory");
                var browse = Named<Button>(dialog, "browseDataDirectory");
                var move = Named<Button>(dialog, "moveDataDirectory");
                if (directory.Text != path || directory.ReadOnly || directory.BackColor != SystemColors.Window ||
                    directory.ClientSize.Height < directory.Font.Height || !browse.Enabled || browse.Left <= directory.Right ||
                    move.Enabled || dialog.SelectedDirectory != null ||
                    ((Button)dialog.CancelButton).DialogResult != DialogResult.Cancel)
                    throw new InvalidOperationException("The data directory should be editable with a folder picker on the right");
                directory.Text = path + "\\";
                if (move.Enabled) throw new InvalidOperationException("A trailing separator should not make the directory a new destination");
                const string target = @"F:\试验文档\新历史";
                directory.Text = target;
                if (!move.Enabled || dialog.SelectedDirectory != null)
                    throw new InvalidOperationException("Editing the location should wait for an explicit migration");
                dialog.Show();
                move.PerformClick();
                if (dialog.DialogResult != DialogResult.OK || dialog.SelectedDirectory != target)
                    throw new InvalidOperationException("The migration should use the edited directory");
            }
            using (var dialog = new DataDirectoryDialog(path, false))
            {
                var directory = Named<TextBox>(dialog, "dataDirectory");
                if (directory.Text != path || !directory.ReadOnly ||
                    Named<Button>(dialog, "browseDataDirectory").Enabled)
                    throw new InvalidOperationException("A busy WordGit must still display the current directory");
            }
        }

        private static void VerifyNoOverlap(Control root)
        {
            var form = root as Form;
            var show = form != null && !form.Visible;
            if (show) { form.Show(); Application.DoEvents(); }
            try
            {
                foreach (Control parent in Descendants(root).Concat(new[] { root }))
                {
                    var controls = parent.Controls.Cast<Control>().Where(control => control.Visible &&
                        (control is Label || control is TextBoxBase || control is Button)).ToArray();
                    for (var i = 0; i < controls.Length; i++)
                        for (var j = i + 1; j < controls.Length; j++)
                            if (controls[i].Bounds.IntersectsWith(controls[j].Bounds))
                                throw new InvalidOperationException("Overlapping controls: " + controls[i].Text + " / " + controls[j].Text);
                }
            }
            finally { if (show) form.Hide(); }
        }

        private static void VerifyDialogPlacement()
        {
            var area = Screen.PrimaryScreen.WorkingArea;
            using (var owner = new Form { StartPosition = FormStartPosition.Manual,
                Bounds = new Rectangle(area.Left + 80, area.Top + 60, Math.Min(900, area.Width - 120), Math.Min(680, area.Height - 100)),
                Opacity = 0, ShowInTaskbar = false })
            {
                owner.Show();
                var gate = new System.Threading.Tasks.TaskCompletionSource<string>();
                Dialogs.ShowBackgroundOperation(owner, "居中测试", () => gate.Task);
                var dialog = Application.OpenForms.Cast<Form>().Single(form => form.Name == "backgroundOperation");
                Application.DoEvents();
                var expected = DialogPlacement.CenteredBounds(dialog.Size, owner.Bounds, Screen.FromControl(owner).WorkingArea);
                if (Math.Abs(dialog.Left - expected.Left) > 2 || Math.Abs(dialog.Top - expected.Top) > 2)
                    throw new InvalidOperationException("The modeless status dialog was not centered on its document owner");
                gate.SetResult("完成。");
                PumpUntil(() => Named<Button>(dialog, "operationClose").Enabled);
                dialog.Close();
            }
            var clipped = DialogPlacement.CenteredBounds(new Size(460, 220), new Rectangle(-3000, -900, 500, 300),
                new Rectangle(-1920, 0, 1920, 1080));
            if (clipped.Left < -1920 || clipped.Top < 0 || clipped.Right > 0 || clipped.Bottom > 1080)
                throw new InvalidOperationException("The centered dialog escaped its monitor");
        }

        private static void VerifyHistoryPane(string output, List<Revision> items, CommitHistory graph, string mainTip, string reviewTip)
        {
            var current = "main";
            var state = WorkingCopyState.Clean;
            var selected = new List<string>();
            using (var host = new Form { ClientSize = new Size(420, 520), ForeColor = Color.White })
            using (var pane = new HistoryPane { Dock = DockStyle.Fill })
            {
                host.Controls.Add(pane);
                pane.Bind(() => new HistoryPaneData
                {
                    DocumentPath = @"C:\test\论文.docx", HistoryPath = @"C:\test\论文.docx", Branch = current,
                    Head = current == "main" ? mainTip : reviewTip, Branches = new[] { "main", "review" },
                    Load = filter => filter == "review" ? Linear(items[2], items[3]) : graph,
                    WorkingState = () => state,
                    LoadReviewItems = () => new List<DocumentReviewItem> {
                        DocumentReviewItem.ForComment(new DocumentComment { Index = 1, Page = 2, Author = "导师", Text = "请补充试验条件。", ScopeStart = 12 }),
                        DocumentReviewItem.ForComment(new DocumentComment { Index = 2, Page = 5, Author = "作者", Text = "这一段需要核对数据。", ScopeStart = 80 }),
                        new DocumentReviewItem { Index = 1, Page = 3, Author = "作者", Text = "新增试验方法。", ScopeStart = 40, RevisionType = 1 },
                        new DocumentReviewItem { Index = 2, Page = 4, Author = "导师", Text = "删除重复描述。", ScopeStart = 60, RevisionType = 2 },
                        new DocumentReviewItem { Index = 3, Page = 5, Author = "导师", Text = "字体：加粗。", ScopeStart = 90, RevisionType = 3 }
                    },
                    NavigateReviewItem = item => selected.Add(item.IsComment ? "comment:" + item.Page : "change:" + item.RevisionType + ":" + item.Page)
                }, (path, action, first, second) =>
                {
                    if (path != @"C:\test\论文.docx") throw new InvalidOperationException("History pane lost the source path");
                    selected.Add(action + ":" + first + ":" + second);
                });
                pane.Reload();
                var commentList = Named<ListBox>(pane, "reviewList");
                if (commentList.Items.Count != 5) throw new InvalidOperationException("Review list is incomplete");
                var reviewFilter = Named<ComboBox>(pane, "reviewFilter");
                reviewFilter.SelectedItem = "修订";
                if (commentList.Items.Count != 3) throw new InvalidOperationException("Revision filter is incomplete");
                commentList.SelectedIndex = 0;
                if (selected.Last() != "change:1:3") throw new InvalidOperationException("Revision navigation sent the wrong change");
                reviewFilter.SelectedItem = "批注";
                if (commentList.Items.Count != 2) throw new InvalidOperationException("Comment filter is incomplete");
                commentList.SelectedIndex = 1;
                if (selected.Last() != "comment:5") throw new InvalidOperationException("Comment navigation sent the wrong page");
                reviewFilter.SelectedItem = "全部";
                selected.Clear();
                Render(host, Path.Combine(output, "history-pane.png"));
                if (Descendants(pane).OfType<Button>().Any(button => button.BackColor.GetBrightness() > 0.6f && button.ForeColor.GetBrightness() > 0.6f))
                    throw new InvalidOperationException("The pane inherited dark theme text on its light surface");
                if (Descendants(pane).Any(control => (control.Text ?? "").Contains(AppInfo.Author)))
                    throw new InvalidOperationException("The history pane should not display the author footer");
                if (Descendants(pane).OfType<SplitContainer>().Single().Panel1Collapsed)
                    throw new InvalidOperationException("Review section should auto-expand when items are present");
                if (new[] { "fetchRemote", "pullRemote", "pushRemote" }.Any(name => Named<Button>(pane, name).Visible))
                    throw new InvalidOperationException("Unlinked remote should collapse sync buttons to one row");
                var grid = Named<DataGridView>(pane, "commitGraph");
                var filterBox = Named<ComboBox>(pane, "branchFilter");
                var preview = Named<Button>(pane, "preview");
                var compare = Named<Button>(pane, "compare");
                host.Opacity = 0;
                host.Show();
                preview.PerformClick();
                grid.Rows[2].Selected = true;
                compare.PerformClick();
                if (preview.Enabled || compare.Text != "对比所选版本" ||
                    !selected.SequenceEqual(new[] { "Preview:" + mainTip + ":", "Compare:" + reviewTip + ":" + mainTip }))
                    throw new InvalidOperationException("History pane sent the wrong revisions");
                var branchLabel = Named<Label>(pane, "paneBranch");
                var workingLabel = Named<Label>(pane, "paneWorkingState");
                filterBox.SelectedItem = "review";
                if (grid.RowCount != 2 || branchLabel.Text != "当前分支  main")
                    throw new InvalidOperationException("Branch filtering changed the current branch");
                var compareLatest = Named<Button>(pane, "compareLatest");
                compareLatest.PerformClick();
                if (selected.Last() != "CompareLatest::")
                    throw new InvalidOperationException("Latest comparison must ignore the selected row and filter");
                var commit = Named<Button>(pane, "commit");
                commit.PerformClick();
                if (!commit.Enabled || selected.Last() != "Commit::")
                    throw new InvalidOperationException("Pane commit must target its current document and branch");
                var import = Named<Button>(pane, "importReview");
                import.PerformClick();
                if (!import.Enabled || selected.Last() != "ImportReview::")
                    throw new InvalidOperationException("Pane review import did not target its document");
                state = WorkingCopyState.Unsaved;
                pane.UpdateWorkingState();
                if (workingLabel.Text != "有未保存修改")
                    throw new InvalidOperationException("Unsaved status was not displayed");
                state = WorkingCopyState.Changed;
                pane.UpdateWorkingState();
                if (workingLabel.Text != "有未提交修改")
                    throw new InvalidOperationException("Uncommitted status was not displayed");
                current = "review";
                pane.Reload();
                if ((string)filterBox.SelectedItem != "review" || branchLabel.Text != "当前分支  review")
                    throw new InvalidOperationException("History pane did not refresh the current branch");
                host.ClientSize = new Size(300, 440);
                Render(host, Path.Combine(output, "history-pane-narrow.png"));
                // Simulate high-DPI (150%+) font scaling inside Word and verify no compact button truncates.
                host.ClientSize = new Size(540, 760);
                using (var scaledFont = new Font(pane.Font.FontFamily, pane.Font.Size * 1.55f))
                {
                    var originalFont = pane.Font;
                    pane.Font = scaledFont;
                    try
                    {
                        Render(host, Path.Combine(output, "history-pane-hidpi.png"));
                        var hiSplit = Descendants(pane).OfType<SplitContainer>().Single();
                        if (hiSplit.SplitterDistance < (int)(hiSplit.Height * 0.35))
                            throw new InvalidOperationException("Expanded review height did not scale proportionally on tall pane");
                        foreach (var button in Descendants(pane).OfType<Button>().Where(b => b.Visible))
                        {
                            var textWidth = TextRenderer.MeasureText(button.Text, button.Font).Width;
                            if (button.Width < textWidth + 10)
                                throw new InvalidOperationException("Button text truncated at high DPI: " + button.Text +
                                    " (width=" + button.Width + ", text=" + textWidth + ")");
                        }
                    }
                    finally { pane.Font = originalFont; }
                }
            }
            // Verify the empty-document state: review auto-collapses, remote stays 1 row, graph gets primary space.
            using (var host = new Form { ClientSize = new Size(340, 640), ShowInTaskbar = false })
            using (var pane = new HistoryPane { Dock = DockStyle.Fill })
            {
                host.Controls.Add(pane);
                pane.Bind(() => new HistoryPaneData
                {
                    DocumentPath = @"C:\test\独立备忘.docx", HistoryPath = @"C:\test\独立备忘.docx",
                    Branch = "main", Head = null, Branches = new string[0], ProjectName = "项目外文件",
                    Load = filter => CommitHistory.Empty, WorkingState = () => WorkingCopyState.NoCommit,
                    LoadReviewItems = () => new List<DocumentReviewItem>()
                }, (path, action, first, second) => { });
                pane.Reload();
                if (!Descendants(pane).OfType<SplitContainer>().Single().Panel1Collapsed)
                    throw new InvalidOperationException("Empty review section did not auto-collapse");
                Render(host, Path.Combine(output, "history-pane-empty.png"));
                var emptyGrid = Descendants(pane).OfType<DataGridView>().Single();
                if (emptyGrid.Height < 300)
                    throw new InvalidOperationException("Empty history graph did not reclaim collapsed review space");

                // Switch live to dark theme and verify surface contrast and empty-state rendering.
                PaneTheme.Override = PaneTheme.Dark;
                try
                {
                    pane.RefreshTheme();
                    if (pane.BackColor.GetBrightness() > 0.3f || pane.ForeColor.GetBrightness() < 0.7f)
                        throw new InvalidOperationException("History pane did not apply dark theme colors");
                    Render(host, Path.Combine(output, "history-pane-empty-dark.png"));
                }
                finally { PaneTheme.Override = PaneTheme.Light; }
            }
            // Render dark theme with populated commits, expanded review list, and linked remote.
            PaneTheme.Override = PaneTheme.Dark;
            try
            {
                using (var host = new Form { ClientSize = new Size(420, 680), ShowInTaskbar = false })
                using (var pane = new HistoryPane { Dock = DockStyle.Fill })
                {
                    host.Controls.Add(pane);
                    pane.Bind(() => new HistoryPaneData
                    {
                        DocumentPath = @"C:\test\论文.docx", HistoryPath = @"C:\test\论文.docx",
                        Branch = "main", Head = mainTip, Branches = new[] { "main", "review" },
                        Load = filter => graph, WorkingState = () => WorkingCopyState.Changed,
                        Remote = new RemoteState { Url = "https://github.com/owner/paper.git", RemoteBranch = "main", RemoteTip = reviewTip, LocalTip = mainTip, Ahead = 2, Behind = 1 },
                        LoadReviewItems = () => new List<DocumentReviewItem> {
                            DocumentReviewItem.ForComment(new DocumentComment { Index = 1, Page = 2, Author = "导师", Text = "请补充试验条件。", ScopeStart = 12 }),
                            new DocumentReviewItem { Index = 1, Page = 3, Author = "作者", Text = "新增试验方法。", ScopeStart = 40, RevisionType = 1 }
                        }
                    }, (path, action, first, second) => { });
                    pane.Reload();
                    Render(host, Path.Combine(output, "history-pane-dark.png"));
                    if (Descendants(pane).OfType<Button>().Any(b => b.Visible && b.Enabled && b.ForeColor.GetBrightness() < 0.7f))
                        throw new InvalidOperationException("Dark theme history button has dark unreadable text");
                }
            }
            finally { PaneTheme.Override = PaneTheme.Light; }
        }

        private static HistoryPaneData AsyncPaneData(CommitHistory items, string branch)
        {
            return new HistoryPaneData {
                DocumentPath = @"C:\test\异步稿件.docx", HistoryPath = @"C:\test\异步稿件.docx",
                Branch = branch, Head = items.Revisions[0].Id, Branches = new[] { "main", "review" },
                Load = filter => items, WorkingState = () => WorkingCopyState.Clean,
                LoadReviewItems = () => new List<DocumentReviewItem>()
            };
        }

        private static void PumpUntil(Func<bool> complete, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
        {
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!complete() && DateTime.UtcNow < deadline)
            {
                Application.DoEvents();
                System.Threading.Thread.Sleep(1);
            }
            if (!complete()) throw new InvalidOperationException("Asynchronous pane check timed out at line " + line);
        }

        private static void VerifyAsyncHistoryPane(string output, CommitHistory items)
        {
            var uiThread = System.Threading.Thread.CurrentThread.ManagedThreadId;
            var metadata = new System.Threading.Tasks.TaskCompletionSource<HistoryPaneData>();
            using (var graphEntered = new System.Threading.ManualResetEventSlim())
            using (var graphRelease = new System.Threading.ManualResetEventSlim())
            using (var workingEntered = new System.Threading.ManualResetEventSlim())
            using (var workingRelease = new System.Threading.ManualResetEventSlim())
            using (var host = new Form { ClientSize = new Size(420, 720), Opacity = 0, ShowInTaskbar = false })
            using (var pane = new HistoryPane { Dock = DockStyle.Fill })
            using (var heartbeat = new Timer { Interval = 15 })
            {
                host.Controls.Add(pane);
                host.Show();
                var ticks = 0;
                heartbeat.Tick += (sender, args) => ticks++;
                heartbeat.Start();
                pane.BindAsync(() => metadata.Task, (path, action, first, second) => { });
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var pending = pane.ReloadAsync();
                var dispatchMs = clock.ElapsedMilliseconds;
                PumpUntil(() => ticks > 0);
                var frame = Descendants(pane).OfType<PaneLoadingFrame>().Single();
                if (!frame.Visible || frame.Bounds != pane.ClientRectangle)
                    throw new InvalidOperationException("The initial loading surface did not cover the pane");
                Render(host, Path.Combine(output, "history-loading.png"));
                host.Show();
                var commit = Named<Button>(pane, "commit");
                if (pending.IsCompleted || commit.Enabled)
                    throw new InvalidOperationException("The pane did not remain responsive while metadata was pending");

                var saved = true;
                var snapshot = AsyncPaneData(items, "main");
                snapshot.Load = filter => {
                    if (System.Threading.Thread.CurrentThread.ManagedThreadId == uiThread)
                        throw new InvalidOperationException("History I/O ran on the UI thread");
                    graphEntered.Set();
                    if (!graphRelease.Wait(4000)) throw new InvalidOperationException("History gate timed out");
                    return items;
                };
                snapshot.IsSaved = () => {
                    if (System.Threading.Thread.CurrentThread.ManagedThreadId != uiThread)
                        throw new InvalidOperationException("A Word saved-state query left its UI thread");
                    return saved;
                };
                snapshot.WorkingState = () => {
                    if (System.Threading.Thread.CurrentThread.ManagedThreadId == uiThread)
                        throw new InvalidOperationException("Document hashing ran on the UI thread");
                    workingEntered.Set();
                    if (!workingRelease.Wait(4000)) throw new InvalidOperationException("Working-state gate timed out");
                    return WorkingCopyState.Clean;
                };
                metadata.SetResult(snapshot);
                PumpUntil(() => graphEntered.IsSet);
                var before = ticks;
                PumpUntil(() => ticks > before);
                if (pending.IsCompleted || !frame.Visible) throw new InvalidOperationException("The loading frame was removed before history was ready");
                graphRelease.Set();
                PumpUntil(() => pending.IsCompleted && workingEntered.IsSet);
                pending.GetAwaiter().GetResult();
                saved = false;
                workingRelease.Set();
                PumpUntil(() => Named<Label>(pane, "paneWorkingState").Text == "有未保存修改");
                if (frame.Visible || Named<DataGridView>(pane, "commitGraph").RowCount != items.Count || !commit.Enabled)
                    throw new InvalidOperationException("The asynchronous pane did not apply its result");

                host.ClientSize = new Size(300, 520);
                pane.PrepareForShow();
                Render(host, Path.Combine(output, "history-loading-narrow.png"));
                host.Show();
                var reopened = pane.ReloadAsync();
                PumpUntil(() => reopened.IsCompleted);
                reopened.GetAwaiter().GetResult();
                if (frame.Visible) throw new InvalidOperationException("Reopening left the loading frame visible");

                var stale = new System.Threading.Tasks.TaskCompletionSource<HistoryPaneData>();
                var requests = 0;
                pane.BindAsync(() => ++requests == 1 ? stale.Task :
                    System.Threading.Tasks.Task.FromResult(AsyncPaneData(items, "review")),
                    (path, action, first, second) => { });
                var older = pane.ReloadAsync();
                var newer = pane.ReloadAsync();
                PumpUntil(() => newer.IsCompleted);
                newer.GetAwaiter().GetResult();
                stale.SetResult(AsyncPaneData(items, "main"));
                PumpUntil(() => older.IsCompleted);
                older.GetAwaiter().GetResult();
                if (Named<Label>(pane, "paneBranch").Text != "当前分支  review")
                    throw new InvalidOperationException("An older request replaced the newest branch");

                var failed = new System.Threading.Tasks.TaskCompletionSource<HistoryPaneData>();
                pane.BindAsync(() => failed.Task, (path, action, first, second) => { });
                pane.PrepareForShow();
                var failedLoad = pane.ReloadAsync();
                failed.SetException(new IOException("读取失败测试"));
                PumpUntil(() => failedLoad.IsCompleted);
                failedLoad.GetAwaiter().GetResult();
                if (frame.Visible || Named<Label>(pane, "paneStatus").Text != "读取失败测试")
                    throw new InvalidOperationException("A failed request left the loading cover stuck");

                var closing = new System.Threading.Tasks.TaskCompletionSource<HistoryPaneData>();
                pane.BindAsync(() => closing.Task, (path, action, first, second) => { });
                var unfinished = pane.ReloadAsync();
                pane.Dispose();
                closing.SetResult(AsyncPaneData(items, "main"));
                PumpUntil(() => unfinished.IsCompleted);
                unfinished.GetAwaiter().GetResult();
                Console.WriteLine("PASS: pane dispatch " + dispatchMs + " ms; UI heartbeat, background history/hash, UI-only saved state, stale results and close.");
            }
        }

        private static void VerifySavedWorkingCopy()
        {
            var path = Path.GetTempFileName();
            try
            {
                File.WriteAllText(path, "first");
                var modified = File.GetLastWriteTimeUtc(path);
                var state = "clean";
                var reads = 0;
                var copy = new WorkingCopy(path, () => { reads++; return state; });
                if (copy.State() != WorkingCopyState.Clean || copy.State() != WorkingCopyState.Clean || reads != 1)
                    throw new InvalidOperationException("An unchanged saved file caused repeated checks");
                state = "changed";
                File.WriteAllText(path, "newer");
                File.SetLastWriteTimeUtc(path, modified.AddSeconds(1));
                if (copy.State() != WorkingCopyState.Changed || copy.State() != WorkingCopyState.Changed || reads != 2)
                    throw new InvalidOperationException("A same-size save did not refresh the working state");
            }
            finally { File.Delete(path); }
        }

        private static void VerifyPaneReuse(CommitHistory items)
        {
            using (var host = new Form { ClientSize = new Size(420, 720), Opacity = 0, ShowInTaskbar = false })
            {
                host.Show();
                var factory = new PaneTestFactory(host);
                using (var panes = new TaskPanes(factory))
                {
                    var window = new PaneTestWindow { Hwnd = host.Handle.ToInt32() };
                    var path = @"C:\test\异步稿件.docx";
                    var otherPath = @"C:\test\另一稿件.docx";
                    var result = new System.Threading.Tasks.TaskCompletionSource<HistoryPaneData>();
                    var reads = 0;
                    Func<System.Threading.Tasks.Task<HistoryPaneData>> load = () => { reads++; return result.Task; };
                    Action<string, HistoryAction, string, string> open = (p, action, one, two) => { };
                    panes.Show(window, path, load, open);
                    panes.Show(window, path, load, open);
                    PumpUntil(() => reads == 1);
                    var pane = factory.Pane.Control;
                    var frame = Descendants(pane).OfType<PaneLoadingFrame>().Single();
                    panes.Show(window, path, load, open);
                    Application.DoEvents();
                    if (reads != 1 || !frame.Visible || factory.Creates != 1)
                        throw new InvalidOperationException("Repeated clicks restarted a pending pane load");
                    var data = AsyncPaneData(items, "main");
                    data.InitialHistory = items;
                    result.SetResult(data);
                    var submit = Named<Button>(pane, "commit");
                    PumpUntil(() => !frame.Visible && submit.Enabled);
                    var filter = Named<ComboBox>(pane, "branchFilter");
                    filter.SelectedItem = "review";
                    var preview = Named<Button>(pane, "preview");
                    PumpUntil(() => preview.Enabled);
                    var grid = Descendants(pane).OfType<DataGridView>().Single();
                    grid.CurrentCell = grid.Rows[2].Cells[1];
                    grid.ClearSelection();
                    grid.Rows[2].Selected = true;
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    for (var i = 0; i < 10; i++) panes.Show(window, path, load, open);
                    Application.DoEvents();
                    if (reads != 1 || frame.Visible || (string)filter.SelectedItem != "review" ||
                        grid.SelectedRows.Count != 1 || grid.SelectedRows[0].Index != 2)
                        throw new InvalidOperationException("Showing an open pane reloaded or reset its selection");
                    Console.WriteLine("PASS: ten repeated pane clicks " + clock.ElapsedMilliseconds + " ms, zero extra loads.");
                    factory.Pane.Visible = false;
                    panes.Show(window, path, load, open);
                    if (reads != 1 || frame.Visible || !factory.Pane.Visible)
                        throw new InvalidOperationException("Reopening a cached pane restarted loading");
                    if (!panes.Refresh(window)) throw new InvalidOperationException("Explicit refresh was ignored");
                    PumpUntil(() => reads == 2 && submit.Enabled);
                    result = new System.Threading.Tasks.TaskCompletionSource<HistoryPaneData>();
                    panes.Show(window, otherPath, load, open);
                    PumpUntil(() => reads == 3);
                    var other = AsyncPaneData(items, "review");
                    other.DocumentPath = other.HistoryPath = otherPath;
                    other.InitialHistory = items;
                    result.SetResult(other);
                    PumpUntil(() => !frame.Visible && submit.Enabled);
                    if (pane.DocumentPath != otherPath) throw new InvalidOperationException("A changed document reused the previous content");
                    result = new System.Threading.Tasks.TaskCompletionSource<HistoryPaneData>();
                    panes.Show(window, path, load, open);
                    panes.Show(window, otherPath, load, open);
                    PumpUntil(() => reads == 4);
                    result.SetException(new IOException("加载失败"));
                    PumpUntil(() => !frame.Visible && !pane.CanReuse(otherPath));
                    result = new System.Threading.Tasks.TaskCompletionSource<HistoryPaneData>();
                    result.SetResult(other);
                    panes.Show(window, otherPath, load, open);
                    PumpUntil(() => reads == 5 && !frame.Visible && submit.Enabled);
                    factory.Pane.Visible = false;
                    if (panes.Refresh(window)) throw new InvalidOperationException("A hidden pane reported a visible refresh");
                    Application.DoEvents();
                    if (reads != 5) throw new InvalidOperationException("A hidden pane loaded eagerly");
                    panes.Show(window, otherPath, load, open);
                    PumpUntil(() => reads == 6 && !frame.Visible && submit.Enabled);
                    Console.WriteLine("PASS: queued loads, cached reopening, explicit refresh, document changes, retry and hidden-pane invalidation.");
                }
            }
        }

        private static void VerifyPaneDocking()
        {
            using (var host = new Form { Opacity = 0, ShowInTaskbar = false })
            {
                host.Show();
                var factory = new PaneTestFactory(host);
                using (var panes = new TaskPanes(factory))
                {
                    var window = new PaneTestWindow { Hwnd = host.Handle.ToInt32() };
                    panes.ShowWorkspace(window, 0, control => { });
                    panes.Show(window, @"C:\test\文档.docx",
                        () => System.Threading.Tasks.Task.FromResult(new HistoryPaneData()), null);
                    if (factory.Workspace.DockPosition != 0 || factory.Workspace.DockPositionRestrict != 1 ||
                        factory.Pane.DockPosition != 2 || factory.Pane.DockPositionRestrict != 1)
                        throw new InvalidOperationException("Workspace and history panes did not open on their fixed sides");

                    // Simulate Word restoring the previous docking on window activation.
                    factory.Workspace.RestoreHostDock(2);
                    factory.Pane.RestoreHostDock(0);
                    panes.RestoreDocking(window.Hwnd);
                    if (factory.Workspace.DockPosition != 0 || factory.Workspace.DockPositionRestrict != 1 ||
                        factory.Pane.DockPosition != 2 || factory.Pane.DockPositionRestrict != 1 || factory.Creates != 2)
                        throw new InvalidOperationException("Changing windows did not restore both fixed sides");
                }
            }
        }

        private static void VerifyMergeDraftPane(string output, string head, string sourceTip)
        {
            using (var host = new Form { ClientSize = new Size(420, 720), Opacity = 0, ShowInTaskbar = false })
            {
                host.Show();
                var original = Path.Combine(output, "原稿.docx");
                var resultPath = Path.Combine(output, "分支合并稿.docx");
                var draftWindow = new PaneTestWindow { Hwnd = host.Handle.ToInt32() };
                var draft = new PaneTestDraft { ActiveWindow = draftWindow };
                draftWindow.Document = draft;
                var originalWindow = new PaneTestWindow { Hwnd = 0 };
                dynamic application = new System.Dynamic.ExpandoObject();
                application.ActiveWindow = originalWindow;
                application.Windows = new List<PaneTestWindow> { originalWindow, draftWindow };

                var connect = new Connect();
                connect.Context.App = application;
                var factory = new PaneTestFactory(host);
                connect.CTPFactoryAvailable(factory);
                Array custom = null;
                try
                {
                    // The core owns the sidecar now; the add-in only reads it through status.
                    File.WriteAllLines(resultPath + ".wordgit", new[] { original, head, "main", "review", sourceTip });
                    draft.FullName = resultPath;
                    connect.Merges.ShowMergePane(draft);
                    if (factory.Creates != 1 || !factory.Pane.Visible || !factory.Pane.Control.CanReuse(resultPath) ||
                        !File.ReadAllLines(resultPath + ".wordgit").SequenceEqual(new[] { original, head, "main", "review", sourceTip }))
                        throw new InvalidOperationException("The saved merge draft did not get its own visible review pane");
                    Console.WriteLine("PASS: the saved merge draft opens its own pane while preserving both history parents.");
                }
                finally
                {
                    connect.OnDisconnection(0, ref custom);
                    File.Delete(resultPath + ".wordgit");
                }
            }
        }

        private static void VerifyRevisionActions(string output)
        {
            var pending = new List<DocumentReviewItem> {
                DocumentReviewItem.ForComment(new DocumentComment { Index = 1, Page = 1, Author = "导师", Text = "核对数据", ScopeStart = 2 }),
                new DocumentReviewItem { Index = 1, StoryType = 1, Page = 1, RevisionType = 1, Author = "作者", Text = "新增方法", RangeText = "新增方法", ScopeStart = 10 },
                new DocumentReviewItem { Index = 2, StoryType = 1, Page = 2, RevisionType = 2, Author = "导师", Text = "重复段落", RangeText = "重复段落", ScopeStart = 30 },
                new DocumentReviewItem { Index = 3, StoryType = 1, Page = 2, RevisionType = 3, Author = "导师", Text = "字体加粗", RangeText = "试验结果", ScopeStart = 50 }
            };
            var navigated = new List<string>();
            var decisions = new List<string>();
            var fail = false;
            var editable = true;
            var merging = true;
            var failReviewRead = false;
            var failReviewSignature = false;
            var signature = "initial";
            var nativeCount = 0;
            var commits = 0;
            using (var host = new Form { ClientSize = new Size(420, 640), Opacity = 0 })
            using (var pane = new HistoryPane { Dock = DockStyle.Fill })
            {
                host.Controls.Add(pane);
                pane.Bind(() => new HistoryPaneData {
                    DocumentPath = @"C:\test\审阅.docx", HistoryPath = @"C:\test\审阅.docx", Branch = "main",
                    Branches = new string[0], Load = branch => CommitHistory.Empty, WorkingState = () => WorkingCopyState.Unsaved,
                    LoadReviewItems = () => {
                        if (failReviewRead) throw new NullReferenceException("模拟 Word 读取修订时返回空对象");
                        return pending.ToList();
                    },
                    ReviewSignature = () => {
                        if (failReviewSignature) throw new NullReferenceException("模拟 Word 切换窗口时批注不可用");
                        return signature;
                    },
                    NavigateReviewItem = item => navigated.Add(item.Text),
                    CanResolveRevisions = editable, MergeTargetBranch = merging ? "main" : null,
                    DocumentRevisionCount = () => nativeCount,
                    ResolveReviewItem = (item, accept) => {
                        if (fail) return false;
                        decisions.Add((accept ? "accept:" : "reject:") + item.Text);
                        pending.Remove(item);
                        if (item.RevisionType == 14 || item.RevisionType == 15)
                            pending.RemoveAll(entry => !entry.IsComment && entry.RangeText == item.RangeText &&
                                entry.RevisionType == (item.RevisionType == 14 ? 15 : 14));
                        var number = 1;
                        foreach (var change in pending.Where(entry => !entry.IsComment)) change.Index = number++;
                        return true;
                    }
                }, (path, action, first, second) => {
                    if (action == HistoryAction.Commit) commits++;
                });
                host.Show();
                pane.Reload();
                var finish = Named<Button>(pane, "commit");
                var reviewTitle = Named<Label>(pane, "reviewTitle");
                var reviewFilter = Named<ComboBox>(pane, "reviewFilter");
                reviewFilter.SelectedItem = "批注";
                if (finish.Enabled || finish.Text != "完成合并" || reviewTitle.Text != "剩余修订 3 条 · 批注 1" ||
                    Named<Label>(pane, "paneBranch").Text != "合入分支  main")
                    throw new InvalidOperationException("Filtering comments hid the pending revisions or enabled merge");
                reviewFilter.SelectedItem = "全部";
                var list = Named<ListBox>(pane, "reviewList");
                var acceptButton = Named<Button>(pane, "acceptRevision");
                var rejectButton = Named<Button>(pane, "rejectRevision");
                list.SelectedIndex = 0;
                if (acceptButton.Enabled || rejectButton.Enabled) throw new InvalidOperationException("A comment can be resolved as a revision");
                list.SelectedIndex = 1;
                if (!acceptButton.Enabled || !rejectButton.Enabled) throw new InvalidOperationException("Revision actions are disabled");
                Render(host, Path.Combine(output, "revision-actions.png"));
                host.Show();
                acceptButton.PerformClick();
                if (decisions.Single() != "accept:新增方法" || navigated.Last() != "重复段落" || list.SelectedIndex != 1 ||
                    reviewTitle.Text != "剩余修订 2 条 · 批注 1" || finish.Enabled)
                    throw new InvalidOperationException("Accept did not update the remaining count or advance to the next revision");
                fail = true;
                var navigationCount = navigated.Count;
                rejectButton.PerformClick();
                if (pending.Count != 3 || navigated.Count != navigationCount || list.SelectedIndex != 1)
                    throw new InvalidOperationException("A failed resolution advanced the selection");
                fail = false;
                rejectButton.PerformClick();
                if (decisions.Last() != "reject:重复段落" || navigated.Last() != "字体加粗")
                    throw new InvalidOperationException("Reject did not advance to the next revision");
                acceptButton.PerformClick();
                if (pending.Count != 1 || list.SelectedIndex != -1 || acceptButton.Enabled || rejectButton.Enabled ||
                    Named<Label>(pane, "reviewStatus").Text != "修订已全部处理。")
                    throw new InvalidOperationException("Finished revisions left an enabled action or lost a comment");
                if (!finish.Enabled || reviewTitle.Text != "剩余修订 0 条 · 批注 1")
                    throw new InvalidOperationException("Remaining comments should not block a finished merge");
                Action refreshReview = pane.PollReviewSignatureNow;
                var commitGraph = Named<DataGridView>(pane, "commitGraph");
                signature = "changed";
                failReviewRead = true;
                refreshReview();
                if (finish.Enabled || list.Enabled || list.Items.Count != 1 || !commitGraph.Enabled ||
                    reviewTitle.Text != "批注与修订 · 稍后重试")
                    throw new InvalidOperationException("A failed timed revision read escaped, cleared the pane or enabled an unsafe merge");
                failReviewRead = false;
                failReviewSignature = true;
                refreshReview();
                if (finish.Enabled || !commitGraph.Enabled)
                    throw new InvalidOperationException("A missing review signature blocked the commit graph or enabled an unsafe merge");
                failReviewSignature = false;
                refreshReview();
                if (!finish.Enabled || !list.Enabled || list.Items.Count != 1 ||
                    reviewTitle.Text != "剩余修订 0 条 · 批注 1")
                    throw new InvalidOperationException("The next successful poll did not restore the review list or its actions");
                Console.WriteLine("PASS: the commit pane survives null objects during timed review reads and recovers on the next poll.");
                nativeCount = 1;
                pane.ReloadComments();
                if (finish.Enabled) throw new InvalidOperationException("A remaining Word revision was ignored");
                nativeCount = 0;
                pane.ReloadComments();
                finish.PerformClick();
                if (commits != 1) throw new InvalidOperationException("The finish button did not use the existing commit flow");

                pending.Add(new DocumentReviewItem { Index = 1, StoryType = 1, Page = 1, RevisionType = 1, Author = "作者", Text = "前一条", RangeText = "前一条", ScopeStart = 10 });
                pending.Add(new DocumentReviewItem { Index = 2, StoryType = 1, Page = 2, RevisionType = 1, Author = "作者", Text = "最后一条", RangeText = "最后一条", ScopeStart = 30 });
                pane.Reload();
                list.SelectedIndex = 2;
                rejectButton.PerformClick();
                if (navigated.Last() != "前一条") throw new InvalidOperationException("Last revision did not wrap to an unprocessed revision");
                pending.RemoveAll(item => !item.IsComment);
                pending.Add(new DocumentReviewItem { Index = 1, StoryType = 1, Page = 1, RevisionType = 14, Author = "作者", Text = "移动来源", RangeText = "同一移动段落", ScopeStart = 10 });
                pending.Add(new DocumentReviewItem { Index = 2, StoryType = 1, Page = 1, RevisionType = 1, Author = "作者", Text = "移动之前", RangeText = "移动之前", ScopeStart = 20 });
                pending.Add(new DocumentReviewItem { Index = 3, StoryType = 1, Page = 1, RevisionType = 15, Author = "作者", Text = "移动目标", RangeText = "同一移动段落", ScopeStart = 30 });
                pending.Add(new DocumentReviewItem { Index = 4, StoryType = 1, Page = 1, RevisionType = 2, Author = "导师", Text = "移动之后", RangeText = "移动之后", ScopeStart = 40 });
                pane.Reload();
                list.SelectedIndex = 3;
                acceptButton.PerformClick();
                if (navigated.Last() != "移动之后" || pending.Count != 3)
                    throw new InvalidOperationException("A linked move caused next-revision navigation to skip or jump backwards");
                editable = false;
                pane.Reload();
                if (acceptButton.Enabled || rejectButton.Enabled) throw new InvalidOperationException("Read-only review actions are enabled");
                host.ClientSize = new Size(300, 440);
                Render(host, Path.Combine(output, "revision-actions-narrow.png"));
                var graph = Named<DataGridView>(pane, "commitGraph");
                if (graph.Height < pane.Font.Height + 8) throw new InvalidOperationException("Review actions hid the commit graph");
                merging = false;
                pane.Reload();
                if (finish.Text != "提交版本" || !finish.Enabled)
                    throw new InvalidOperationException("The normal commit button did not return after merge completion");
            }
        }

        private static void VerifyRibbon()
        {
            VerifyRibbonMarkup(RibbonView.Markup());
            var connect = new Connect();
            if (connect.GetCustomUI("Microsoft.Word.Document") != RibbonView.Markup())
                throw new InvalidOperationException("Ribbon without a host must return the Word markup");
            if (!connect.OnWordGitTabShown(null))
                throw new InvalidOperationException("Ribbon tab callback must keep WordGitAbout enabled");
        }

        private static void VerifyRibbonMarkup(string markup)
        {
            var ribbon = new System.Xml.XmlDocument();
            ribbon.LoadXml(markup);
            var tab = ribbon.GetElementsByTagName("tab").Cast<System.Xml.XmlElement>().Single();
            if (tab.GetAttribute("label") != "WordGit")
                throw new InvalidOperationException("Unexpected WordGit tab label");
            var groups = tab.ChildNodes.OfType<System.Xml.XmlElement>().Where(node => node.LocalName == "group").ToArray();
            if (!groups.Select(group => group.GetAttribute("label")).SequenceEqual(new[] { "本地提交", "分支", "比较与审阅", "项目管理", "远程协作", "取回版本", "关于与更新" }))
                throw new InvalidOperationException("Unexpected Ribbon group order");
            if (groups.Any(group => group.ChildNodes.OfType<System.Xml.XmlElement>().Any(node => node.GetAttribute("onAction") == "OnCompressHistory")))
                throw new InvalidOperationException("Storage optimization is exposed as a primary Ribbon button");
            var buttons = ribbon.GetElementsByTagName("button").Cast<System.Xml.XmlElement>().ToArray();
            var callbacks = buttons.Select(button => button.GetAttribute("onAction")).ToArray();
            if (buttons.Length != 20 || callbacks.Distinct().Count() != 20 || !callbacks.Contains("OnDeleteBranch") ||
                callbacks.Contains("OnMergeReview") || callbacks.Contains("OnCheckUpdates") ||
                !buttons.Any(button => button.GetAttribute("id") == "WordGitImportReview" &&
                    button.GetAttribute("label") == "返稿\n合并") ||
                !buttons.Any(button => button.GetAttribute("label").Replace('\u00A0', ' ') == "WordGit " + AppInfo.DisplayVersion && button.GetAttribute("onAction") == "OnAbout") ||
                !callbacks.Contains("OnImportReview") ||
                !buttons.Any(button => button.GetAttribute("onAction") == "OnDataDirectory" &&
                    button.GetAttribute("label") == "数据\n目录") ||
                new[] { "OnWorkspace", "OnProject", "OnLinkRemote", "OnCloneRemote", "OnFetchRemote", "OnPullRemote", "OnPushRemote" }.Any(action => !callbacks.Contains(action)) ||
                callbacks.Contains("OnCompressHistory") || ribbon.GetElementsByTagName("menu").Cast<System.Xml.XmlElement>().Any(menu => menu.GetAttribute("id") == "WordGitMaintenance") ||
                buttons.Any(button => String.IsNullOrEmpty(button.GetAttribute("imageMso")) == String.IsNullOrEmpty(button.GetAttribute("getImage"))) ||
                callbacks.Any(callback => typeof(IWordGitActions).GetMethod(callback) == null || typeof(Connect).GetMethod(callback) == null))
                throw new InvalidOperationException("Missing Ribbon button, icon, or COM callback");
            // Every 4-CJK-character Ribbon caption must wrap cleanly after the 2nd character.
            foreach (var button in buttons)
            {
                var label = button.GetAttribute("label");
                var plain = label.Replace("\u2060", "").Replace("\u200B", "").Replace("\n", "").Replace("\r", "");
                if (plain.Length == 4 && plain.All(ch => ch >= 0x4E00 && ch <= 0x9FFF))
                {
                    if (label != plain.Substring(0, 2) + "\n" + plain.Substring(2, 2))
                        throw new InvalidOperationException("Four-character Ribbon label must break after the 2nd character: " + button.GetAttribute("id"));
                }
            }
            foreach (var pair in new[]
                {
                    new { Id = "WordGitHistory", Icon = "ViewOutlineView" },
                    new { Id = "WordGitPreview", Icon = "FilePrintPreview" },
                    new { Id = "WordGitCreateBranch", Icon = "FileNew" },
                    new { Id = "WordGitSwitchBranch", Icon = "WindowSwitchWindowsMenuWord" },
                    new { Id = "WordGitMergeBranch", Icon = "ReviewAcceptChange" },
                    new { Id = "WordGitDeleteBranch", Icon = "ReviewRejectChange" },
                    new { Id = "WordGitCompare", Icon = "ReviewCompareMenu" }
                })
            {
                var button = buttons.Single(item => item.GetAttribute("id") == pair.Id);
                if (button.GetAttribute("imageMso") != pair.Icon)
                    throw new InvalidOperationException("Wrong native icon for " + pair.Id);
            }
        }

        private static void VerifyRemoteUi(string output, List<Revision> items, CommitHistory graph)
        {
            foreach (var clone in new[] { false, true })
            using (var dialog = new RemoteDialog(clone, clone ? null : "https://github.com/owner/paper.git", "main", clone ? null : "毕业设计"))
            {
                Render(dialog, Path.Combine(output, clone ? "remote-clone.png" : "remote-link.png"));
                if (!clone && !Descendants(dialog).OfType<Label>().Any(label => label.Text.Contains("毕业设计")))
                    throw new InvalidOperationException("Project link dialog does not name the project");
                dialog.Url.Text = "https://github.com/owner/paper";
                dialog.Folder.Text = Path.Combine(output, "远程克隆");
                dialog.Size = dialog.MinimumSize;
                Render(dialog, Path.Combine(output, clone ? "remote-clone-min.png" : "remote-link-min.png"));
                var note = Descendants(dialog).OfType<Label>().Single(label => label.Name == "remoteNote");
                if (note.Bottom > ((Button)dialog.AcceptButton).Parent.Top)
                    throw new InvalidOperationException("Remote instructions overlap buttons");
                using (var scaled = new Font(dialog.Font.FontFamily, dialog.Font.Size * 1.55f))
                {
                    var originalFont = dialog.Font;
                    dialog.Font = scaled;
                    try
                    {
                        Render(dialog, Path.Combine(output, clone ? "remote-clone-hidpi.png" : "remote-link-hidpi.png"));
                        if (note.Bottom > ((Button)dialog.AcceptButton).Parent.Top ||
                            dialog.ClientSize.Height < note.Parent.Height)
                            throw new InvalidOperationException("Remote dialog clipped instructions at high DPI");
                    }
                    finally { dialog.Font = originalFont; }
                }
                dialog.Show();
                ((Button)dialog.AcceptButton).PerformClick();
                if (dialog.Options == null || dialog.Options.Url != "https://github.com/owner/paper" || dialog.Options.Branch != "main" ||
                    (clone && dialog.Options.Folder != Path.Combine(output, "远程克隆")))
                    throw new InvalidOperationException("Remote dialog lost connection options");
            }
            VerifyProjectDialogs(output);
            var actions = new List<HistoryAction>();
            string lastFilter = null;
            var data = new HistoryPaneData {
                DocumentPath = @"C:\test\当前稿.docx", HistoryPath = @"C:\test\当前稿.docx", Branch = "main", Head = items[0].Id,
                Branches = new[] { "main", ReferenceText.RemotePrefix + "main" },
                Load = filter => { lastFilter = filter; return filter == null ? graph : Linear(items[0], items[1]); },
                WorkingState = () => WorkingCopyState.Clean,
                LoadReviewItems = () => new List<DocumentReviewItem>(),
                Remote = new RemoteState { Url = "https://github.com/owner/paper.git", RemoteBranch = "main", RemoteTip = items[2].Id, LocalTip = items[0].Id, Ahead = 2, Behind = 1 }
            };
            using (var host = new Form { ClientSize = new Size(420, 720) })
            using (var pane = new HistoryPane { Dock = DockStyle.Fill })
            {
                host.Controls.Add(pane);
                pane.Bind(() => data, (path, action, first, second) => actions.Add(action));
                pane.Reload();
                Render(host, Path.Combine(output, "remote-history-pane.png"));
                if (!Named<Label>(pane, "remoteStatus").Text.Contains("领先 2 / 落后 1"))
                    throw new InvalidOperationException("Remote synchronization state is missing");
                host.Show();
                foreach (var name in new[] { "fetchRemote", "pullRemote", "pushRemote" })
                    Named<Button>(pane, name).PerformClick();
                if (!actions.SequenceEqual(new[] { HistoryAction.FetchRemote, HistoryAction.PullRemote, HistoryAction.PushRemote }))
                    throw new InvalidOperationException("Remote buttons sent the wrong actions");
                var filter = Named<ComboBox>(pane, "branchFilter");
                filter.SelectedItem = ReferenceText.RemotePrefix + "main";
                if (lastFilter != ReferenceText.RemotePrefix + "main" || Named<DataGridView>(pane, "commitGraph").RowCount != 2)
                    throw new InvalidOperationException("Remote branch view did not load its own history");
                host.ClientSize = new Size(300, 520);
                Render(host, Path.Combine(output, "remote-history-narrow.png"));
                data.DocumentPath = @"C:\test\合并稿.docx";
                pane.Reload();
                if (new[] { "linkRemote", "fetchRemote", "pullRemote", "pushRemote" }.Any(name =>
                    Named<Button>(pane, name).Enabled))
                    throw new InvalidOperationException("Unfinished review can synchronize as the source document");
            }
        }

        private static void VerifyProjectDialogs(string output)
        {
            using (var dialog = ProjectDialog.ForFolder(output))
            {
                dialog.Size = dialog.MinimumSize;
                Render(dialog, Path.Combine(output, "project-create.png"));
                VerifyNoOverlap(dialog);
                var note = Descendants(dialog).OfType<Label>().Single(label => label.Name == "projectNote");
                if (Descendants(dialog).OfType<TextBox>().Any(box => box.Multiline))
                    throw new InvalidOperationException("Project creation note should not use a scrolling TextBox");
                using (var scaled = new Font(dialog.Font.FontFamily, dialog.Font.Size * 1.55f))
                {
                    var originalFont = dialog.Font;
                    dialog.Font = scaled;
                    try
                    {
                        Render(dialog, Path.Combine(output, "project-create-hidpi.png"));
                        VerifyNoOverlap(dialog);
                        if (note.Bottom > ((Button)dialog.AcceptButton).Parent.Top ||
                            dialog.ClientSize.Height < note.Parent.Height)
                            throw new InvalidOperationException("Project creation dialog clipped note at high DPI");
                    }
                    finally { dialog.Font = originalFont; }
                }
                dialog.Show();
                ((Button)dialog.AcceptButton).PerformClick();
                if (dialog.Action != ProjectAction.Create || dialog.SelectedFolder != Path.GetFullPath(output))
                    throw new InvalidOperationException("Project creation lost the folder");
            }
            var overview = new ProjectOverview { Root = @"C:\稿件\毕业设计", Url = "https://git.example.com/team/thesis.git",
                Untracked = new[] { "附录/草稿.docx" } };
            overview.Files.Add(new ProjectOverview.File { Id = "thesis-1111", Path = "论文.docx", Branch = "main", WorkingState = "clean",
                Remote = new RemoteState { Url = overview.Url, LocalTip = "a", RemoteTip = "b", Ahead = 1, Behind = 0 } });
            overview.Files.Add(new ProjectOverview.File { Id = "ch1-2222", Path = "章节/第一章.docx", Branch = "老师返稿", WorkingState = "changed",
                Remote = new RemoteState { Url = overview.Url, LocalTip = "a" } });
            overview.IncomingFiles.Add(new ProjectOverview.Incoming { Id = "答辩-3fa2", Path = "答辩/答辩稿.docx" });
            using (var dialog = ProjectDialog.ForProject(overview))
            {
                Render(dialog, Path.Combine(output, "project-overview.png"));
                dialog.Size = dialog.MinimumSize;
                Render(dialog, Path.Combine(output, "project-overview-min.png"));
                var list = dialog.Documents;
                if (list.Items.Count != 4 || list.Items[0].SubItems[3].Text != "领先 1 / 落后 0" || list.Items[1].SubItems[3].Text != "尚未推送" ||
                    list.Items[2].Tag != null || (string)list.Items[3].Tag != @"C:\稿件\毕业设计\附录\草稿.docx")
                    throw new InvalidOperationException("Project overview lists the wrong documents");
                if (!Named<Button>(dialog, "projectFetch").Enabled || !Named<Button>(dialog, "projectPush").Enabled ||
                    !Named<Button>(dialog, "projectReceive").Enabled ||
                    Named<Button>(dialog, "projectOpen").Enabled || Named<Button>(dialog, "projectRelink").Enabled)
                    throw new InvalidOperationException("Project actions are enabled wrongly");
                dialog.Show();
                list.Items[1].Selected = true;
                Named<Button>(dialog, "projectOpen").PerformClick();
                if (dialog.Action != ProjectAction.Open || dialog.SelectedDocument != @"C:\稿件\毕业设计\章节\第一章.docx")
                    throw new InvalidOperationException("Project overview opened the wrong document");
            }
            overview.Files.Add(new ProjectOverview.File { Id = "old-3333", Path = "旧稿.docx", Branch = "main", WorkingState = "missing" });
            using (var dialog = ProjectDialog.ForProject(overview))
            {
                dialog.Show();
                var list = dialog.Documents;
                list.Items[2].Selected = true;
                if (Named<Button>(dialog, "projectOpen").Enabled || !Named<Button>(dialog, "projectRelink").Enabled)
                    throw new InvalidOperationException("Missing project file must enable relink and disable open");
            }
            VerifyWorkspacePane(output);
        }

        private static void VerifyWorkspacePane(string output)
        {
            VerifyWorkspaceTabTracker();
            using (var host = new Form { ClientSize = new Size(340, 620), ShowInTaskbar = false })
            using (var pane = new WorkspacePane { Dock = DockStyle.Fill })
            {
                host.Controls.Add(pane);
                var cache = new Dictionary<string, WorkspaceListing>(StringComparer.OrdinalIgnoreCase);
                var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var selectedFolders = new List<string>();
                WorkspaceProjectSummary projectSummary = new WorkspaceProjectSummary
                {
                    Root = @"C:\稿件\毕业设计",
                    Url = "https://git.example.com/team/thesis.git",
                    MissingCount = 1
                };
                var tabs = new[]
                {
                    new WorkspaceTab(@"C:\稿件\毕业设计\论文.docx", true),
                    WorkspaceTab.Section("最近关闭"),
                    new WorkspaceTab(@"C:\稿件\毕业设计\旧稿.docx", false),
                };
                var callbacks = new WorkspaceHost
                {
                    ReadFolder = folder => folder == @"C:\稿件\毕业设计\附录" ? new WorkspaceListing
                    {
                        Entries = new[] { new WorkspaceEntry { Name = "实验数据.docx", Path = @"C:\稿件\毕业设计\附录\实验数据.docx", GitState = "clean" } }
                    } : new WorkspaceListing
                    {
                        Entries = new[]
                        {
                            new WorkspaceEntry { Name = "附录", Path = @"C:\稿件\毕业设计\附录", Directory = true },
                            new WorkspaceEntry { Name = "论文.docx", Path = @"C:\稿件\毕业设计\论文.docx", GitState = "changed", Ahead = 1 },
                            new WorkspaceEntry { Name = "草稿.docx", Path = @"C:\稿件\毕业设计\草稿.docx", GitState = "untracked" },
                        },
                        Truncated = true,
                        Limit = 500,
                        Total = 520,
                        Project = projectSummary
                    },
                    ReadTabs = () => tabs,
                    ActiveFile = () => @"C:\稿件\毕业设计\论文.docx",
                    OpenFile = (p, r) => { },
                    CloseFile = p => { },
                    RemoveHistory = p => { },
                    ClearHistory = () => { },
                    SelectFolder = f => selectedFolders.Add(f),
                    OpenProject = (f, isProj) => { },
                    PickDocument = () => { },
                    RefreshTree = () => { },
                };
                pane.Configure(@"C:\稿件\毕业设计", expanded, cache, callbacks, null);
                host.Opacity = 0;
                host.Show();
                var tree = Descendants(pane).OfType<TreeView>().Single();
                // 5 children: "..（上级目录）" + 1 subfolder + 2 files + truncation notice.
                PumpUntil(() => tree.Nodes[0].Nodes.Count == 5);
                if (!tree.Nodes[0].IsExpanded || !tree.Nodes[0].Nodes[0].IsVisible ||
                    tree.Nodes[0].Nodes[0].Text != "..（上级目录）")
                    throw new InvalidOperationException("Workspace tree did not render the parent directory item");
                var pathBox = Named<TextBox>(pane, "folderPath");
                if (pathBox.Text != @"C:\稿件\毕业设计" || !pathBox.ReadOnly)
                    throw new InvalidOperationException("Workspace path box did not show the full current folder path");
                var list = Descendants(pane).OfType<ListBox>().Single();
                if (list.Items.Count != 3 || !((WorkspaceTab)list.Items[1]).IsSection)
                    throw new InvalidOperationException("Workspace tabs did not render the history section divider");
                var projectButton = Named<Button>(pane, "projectOverview");
                if (!projectButton.Visible)
                    throw new InvalidOperationException("Workspace project bar should be visible inside a WordGit project");
                if (Descendants(pane).OfType<Button>().Any(b => b.Name == "currentFolder" || b.Text == "↑"))
                    throw new InvalidOperationException("Toolbar should not contain redundant current-folder or up buttons");
                // Activating the parent entry goes up, activating a subfolder enters it, activating root is a no-op.
                var subFolderNode = tree.Nodes[0].Nodes[1];
                pane.Activate(tree.Nodes[0].Nodes[0]);
                if (selectedFolders.LastOrDefault() != @"C:\稿件")
                    throw new InvalidOperationException("Activating parent tree node did not navigate to the parent directory");
                pane.Activate(subFolderNode);
                if (selectedFolders.LastOrDefault() != @"C:\稿件\毕业设计\附录")
                    throw new InvalidOperationException("Double-clicking subfolder node did not enter the subfolder");
                var countBeforeRoot = selectedFolders.Count;
                pane.Activate(tree.Nodes[0]);
                if (selectedFolders.Count != countBeforeRoot)
                    throw new InvalidOperationException("Activating the root folder should not re-enter itself");
                // Single-click toggle expands the subfolder in place.
                pane.ToggleAfterClick(subFolderNode);
                PumpUntil(() => subFolderNode.IsExpanded && subFolderNode.Nodes.Count == 1 && subFolderNode.Nodes[0].Text == "实验数据.docx");
                // Right-click menu on a subfolder offers entering it.
                var cancelArgs = new System.ComponentModel.CancelEventArgs();
                var contextMenu = pane.TreeMenuFor(subFolderNode, cancelArgs);
                if (cancelArgs.Cancel || contextMenu.Items.Cast<ToolStripItem>().All(i => i.Name != "enterFolder"))
                    throw new InvalidOperationException("Subfolder context menu did not include enter-folder item");
                Render(host, Path.Combine(output, "workspace-pane.png"));

                // Switch live to dark theme and verify workspace pane dark rendering.
                PaneTheme.Override = PaneTheme.Dark;
                try
                {
                    pane.RefreshTheme();
                    if (pane.BackColor.GetBrightness() > 0.3f || tree.BackColor.GetBrightness() > 0.3f)
                        throw new InvalidOperationException("Workspace pane did not apply dark theme colors");
                    Render(host, Path.Combine(output, "workspace-pane-dark.png"));
                }
                finally { PaneTheme.Override = PaneTheme.Light; pane.RefreshTheme(); }

                // Non-project folder hides the project bar completely (Scheme A).
                projectSummary = null;
                host.Show();
                pane.ReloadTreeInPlace();
                PumpUntil(() => tree.Nodes[0].Nodes.Count == 5 && !projectButton.Visible);
                Render(host, Path.Combine(output, "workspace-pane-plain.png"));
                Console.WriteLine("PASS: workspace pane renders tree parent node, wide path bar, conditional project bar, git badges, truncation note, and history divider.");
            }
        }

        private static void VerifyWorkspaceTabTracker()
        {
            var persisted = new List<string>();
            var tracker = new WorkspaceTabTracker(() => new[] { @"C:\docs\old.docx" }, items => { persisted = items.ToList(); }, 3);
            var a = @"C:\docs\a.docx";
            var b = @"C:\docs\b.docx";
            var c = @"C:\docs\c.docx";
            var d = @"C:\docs\d.docx";

            // Initial sync with 3 open tabs and 1 persisted history item.
            var tabs = tracker.Sync(new[] { a, b, c }, a);
            if (tabs.Length != 5 || !tabs[3].IsSection || tabs[4].Path != @"C:\docs\old.docx")
                throw new InvalidOperationException("Initial workspace tab layout is wrong");

            // Adjacent selection: closing middle selects next, closing last selects previous.
            if (tracker.NextOpenAfterClosing(new[] { a, b, c }, b) != c ||
                tracker.NextOpenAfterClosing(new[] { a, b, c }, c) != b ||
                tracker.NextOpenAfterClosing(new[] { a }, a) != null)
                throw new InvalidOperationException("Adjacent tab selection after closing is wrong");

            // Close a then b -> history MRU must be [b, a, old].
            tracker.RecordClosed(a);
            tracker.RecordClosed(b);
            tabs = tracker.Sync(new[] { c }, c);
            if (!persisted.SequenceEqual(new[] { b, a, @"C:\docs\old.docx" }) ||
                tabs.Length != 5 || tabs[2].Path != b || tabs[3].Path != a)
                throw new InvalidOperationException("Closed documents did not move to history in MRU order");

            // Reopen a -> a appends after c (does not jump before c) and leaves history [b, old].
            tabs = tracker.Sync(new[] { c, a }, a);
            if (tabs[0].Path != c || tabs[1].Path != a || !persisted.SequenceEqual(new[] { b, @"C:\docs\old.docx" }))
                throw new InvalidOperationException("Reopened document jumped order or stayed in history");

            // History cap (maxHistory = 3) evicts oldest when closing a, c, d.
            tracker.RecordClosed(a);
            tracker.RecordClosed(c);
            tracker.RecordClosed(d);
            if (!persisted.SequenceEqual(new[] { d, c, a }))
                throw new InvalidOperationException("Workspace history cap did not evict oldest items");

            // Remove single history item and clear all.
            tracker.RemoveHistory(c);
            if (!persisted.SequenceEqual(new[] { d, a }))
                throw new InvalidOperationException("Removing a single history item failed");
            tracker.ClearHistory();
            if (persisted.Count != 0)
                throw new InvalidOperationException("Clearing workspace history failed");
            Console.WriteLine("PASS: workspace tab MRU ordering, reopen append, adjacent close handoff, cap, remove, and clear.");
        }

        private static void VerifyImportReview(string output, List<Revision> items, CommitHistory graph)
        {
            using (var picker = new HistoryDialog("论文.docx", graph, true, items[1].Id, command: HistoryAction.Merge))
            {
                picker.Show();
                var grid = Descendants(picker).OfType<DataGridView>().Single();
                var confirm = (Button)picker.AcceptButton;
                if (confirm.Enabled) throw new InvalidOperationException("Historical merge enabled before two versions were selected");
                grid.ClearSelection();
                grid.Rows[3].Selected = true;
                grid.Rows[1].Selected = true;
                confirm.PerformClick();
                if (picker.Action != HistoryAction.Merge || picker.Basis.Id != items[3].Id || picker.Other.Id != items[1].Id)
                    throw new InvalidOperationException("Historical merge lost the selected versions");
            }
            var file = Path.Combine(output, "导入界面测试返稿.docx");
            File.WriteAllBytes(file, new byte[] { 1, 2, 3 });
            try
            {
                foreach (var mode in new[] { "直接合并", "先保存再合并", "仅保存为分支" })
                using (var dialog = new ImportReviewDialog(Path.Combine(output, "当前稿.docx"), items, "main", new[] { "main", "review" }))
                {
                    if (((Button)dialog.AcceptButton).Enabled || dialog.BasisPicker.SelectedIndex != 0)
                        throw new InvalidOperationException("The submission basis must not default to a commit");
                    Render(dialog, Path.Combine(output, "returned-draft-empty.png"));
                    dialog.FilePath.Text = file;
                    var saveDraft = Named<Button>(dialog, "saveReviewOnly");
                    if (((Button)dialog.AcceptButton).Enabled || saveDraft.Enabled)
                        throw new InvalidOperationException("Choosing only the return file enabled the workflow");
                    var target = Named<TextBox>(dialog, "targetBranch");
                    if (!target.ReadOnly || target.Text != "main") throw new InvalidOperationException("The checked-out target branch is not visible");
                    dialog.BasisPicker.SelectedIndex = 4;
                    if (!dialog.BranchName.Text.StartsWith("review-", StringComparison.Ordinal))
                        throw new InvalidOperationException("Default review branch conflicts with an existing review branch");
                    dialog.BranchName.Text = "review-老师一审";
                    dialog.Reviewer.Text = "导师甲";
                    dialog.Size = dialog.MinimumSize;
                    dialog.Font = new Font(dialog.Font.FontFamily, 16f);
                    var keep = mode != "直接合并";
                    dialog.SaveOriginal.Checked = keep;
                    if (!keep) dialog.BranchName.Text = "";
                    Render(dialog, Path.Combine(output, "返稿合并-" + mode + ".png"));
                    dialog.Show();
                    var historical = Named<LinkLabel>(dialog, "historicalMerge");
                    var scroll = Descendants(dialog).OfType<Panel>().Single(panel => panel.AutoScroll);
                    var linkBounds = dialog.RectangleToClient(historical.Parent.RectangleToScreen(historical.Bounds));
                    var scrollBounds = dialog.RectangleToClient(scroll.Parent.RectangleToScreen(scroll.Bounds));
                    if (!historical.Visible || !dialog.ClientRectangle.Contains(linkBounds) || linkBounds.Top < scrollBounds.Bottom)
                        throw new InvalidOperationException("Historical merge link is clipped by the scrolling form");
                    var merge = Named<Button>(dialog, "createMergeDraft");
                    var saveOnly = Named<Button>(dialog, "saveReviewOnly");
                    if (dialog.BranchName.Visible != keep || !dialog.Reviewer.Visible || saveOnly.Visible != keep || !merge.Enabled)
                        throw new InvalidOperationException("Optional review branch settings did not follow the checkbox");
                    foreach (var button in Descendants(dialog).OfType<Button>().Where(button => button.Visible))
                        if (!dialog.ClientRectangle.Contains(dialog.RectangleToClient(button.Parent.RectangleToScreen(button.Bounds))))
                            throw new InvalidOperationException("Review merge action is outside the visible dialog");
                    var createMerge = mode != "仅保存为分支";
                    (createMerge ? merge : saveOnly).PerformClick();
                    if (dialog.DialogResult != DialogResult.OK || dialog.Options.FilePath != file || dialog.Options.Basis.Id != items[3].Id ||
                        dialog.Options.Branch != (keep ? "review-老师一审" : null) ||
                        dialog.Options.Reviewer != "导师甲" || dialog.Options.CreateMergeDraft != createMerge)
                        throw new InvalidOperationException("Review merge lost selected options");
                }
            }
            finally { File.Delete(file); }
        }

        // The kernel's "no Git" error leads to the download offer; the dialog's choices are found by
        // their stable control names.
        private static void VerifyGitSetupDialog()
        {
            if (!GitSetup.IsMissingGit(new ServiceException("找不到 Git。请在 WordGit 中点击「安装 Git」自动下载", "invalid")) ||
                !GitSetup.IsMissingGit(new InvalidOperationException("外层", new ServiceException("无法启动 git，请确认已安装 Git。", "invalid"))) ||
                GitSetup.IsMissingGit(new InvalidOperationException("Git 操作失败：fatal: bad object")))
                throw new InvalidOperationException("Missing-Git detection is wrong");
            if (!(Diagnostics.ActionableHint(null, "找不到 Git。") ?? "").Contains("安装 / 修复 Git"))
                throw new InvalidOperationException("Missing-Git hint does not point to the installer");
            using (var dialog = new GitSetupDialog("这项操作需要 Git。"))
            {
                dialog.Show();
                var names = Descendants(dialog).OfType<Button>().Select(button => button.Name).OrderBy(name => name).ToArray();
                if (!names.SequenceEqual(new[] { "gitSetupCancel", "gitSetupDownload", "gitSetupLocal" }))
                    throw new InvalidOperationException("Git setup dialog has unexpected buttons: " + String.Join(",", names));
                if (!Named<Label>(dialog, "gitSetupIntro").Text.StartsWith("这项操作需要 Git。"))
                    throw new InvalidOperationException("Git setup dialog lost the reason");
                Named<Button>(dialog, "gitSetupDownload").PerformClick();
                if (dialog.DialogResult != DialogResult.OK || dialog.Archive != null)
                    throw new InvalidOperationException("Choosing download did not close the dialog with no archive");
            }
            Console.WriteLine("PASS: missing Git is detected and the setup dialog offers download, local archive and cancel.");
        }

        private static void VerifyAboutDialog(string output)
        {
            var pending = new System.Threading.Tasks.TaskCompletionSource<UpdateResult>();
            var calls = 0;
            var diagnosticsCalls = 0;
            using (var dialog = new AboutDialog(token => { calls++; return pending.Task; }, () => { diagnosticsCalls++; return "=== WordGit 诊断信息 ===\n版本：测试"; }))
            {
                var links = Descendants(dialog).OfType<LinkLabel>().ToList();
                var urls = new[] { AppInfo.AuthorUrl, AppInfo.LicenseUrl, AppInfo.ProjectUrl, AppInfo.ReleasesUrl, AppInfo.IssuesUrl };
                if (!links.Select(link => (string)link.Tag).SequenceEqual(urls) ||
                    links.Any(link => link.Text.Contains("://")) || links.Single(link => (string)link.Tag == AppInfo.ProjectUrl).Text != "GitHub 仓库")
                    throw new InvalidOperationException("About dialog lost a named link or shows a raw URL");
                var status = Named<Label>(dialog, "updateStatus");
                VerifyAboutContent(dialog);
                var aboutButtons = Descendants(dialog).OfType<Button>().ToList();
                if (status.Visible || aboutButtons.Count != 5 || !aboutButtons.Any(button => button.Name == "installGit") ||
                    Named<Label>(dialog, "aboutVersion").Text != "版本 " + AppInfo.DisplayVersion)
                    throw new InvalidOperationException("About overview has unexpected buttons or lacks the current version");
                Render(dialog, Path.Combine(output, "about-dialog.png"));
                var origFont = dialog.Font;
                using (var largeFont = new Font(origFont.FontFamily, 18f))
                {
                    dialog.Font = largeFont;
                    try
                    {
                        VerifyAboutContent(dialog);
                        Render(dialog, Path.Combine(output, "about-dialog-largest-font.png"));
                    }
                    finally { dialog.Font = origFont; }
                }
                dialog.Show();
                var copied = dialog.CopyDiagnostics();
                if (diagnosticsCalls != 1 || !copied.Contains("WordGit 诊断信息") || !status.Visible)
                    throw new InvalidOperationException("Copy diagnostics did not generate report or show status");
                var running = dialog.CheckForUpdatesAsync();
                var duplicate = dialog.CheckForUpdatesAsync();
                var check = Descendants(dialog).OfType<Button>().Single(button => button.Name == "checkUpdates");
                if (calls != 1 || running.IsCompleted || check.Enabled || !status.Visible)
                    throw new InvalidOperationException("Update check blocked the UI or did not show progress");
                pending.SetResult(new UpdateResult(UpdateState.Available,
                    "发现新版本 0.9.10。请打开发布页下载安装；安装前保存并关闭 Word，现有历史会保留。"));
                var deadline = DateTime.UtcNow.AddSeconds(3);
                while (!running.IsCompleted && DateTime.UtcNow < deadline) Application.DoEvents();
                if (!running.IsCompleted || !check.Enabled || !status.Visible || !status.Text.Contains("0.9.10"))
                    throw new InvalidOperationException("Update result was not displayed");
                VerifyAboutContent(dialog);
                Render(dialog, Path.Combine(output, "about-update-result.png"));
                using (var largeFont = new Font(origFont.FontFamily, 18f))
                {
                    dialog.Font = largeFont;
                    try
                    {
                        VerifyAboutContent(dialog);
                        Render(dialog, Path.Combine(output, "about-update-large-font.png"));
                    }
                    finally { dialog.Font = origFont; }
                }
            }
            var cancellation = new System.Threading.Tasks.TaskCompletionSource<UpdateResult>();
            var closing = new AboutDialog(token => {
                token.Register(() => cancellation.TrySetCanceled());
                return cancellation.Task;
            });
            closing.Show();
            var checking = closing.CheckForUpdatesAsync();
            closing.Close();
            Application.DoEvents();
            closing.Dispose();
            if (!cancellation.Task.IsCanceled) throw new InvalidOperationException("Closed update dialog kept its request alive");
        }

        private static void VerifyUpdateDialog(string output)
        {
            var result = new UpdateResult(UpdateState.Available, "当前版本 0.12.0  →  新版本 0.12.1-beta.2",
                "0.12.1-beta.2", String.Join("\n", Enumerable.Repeat("更新日志：修复和改进。", 40)),
                AppInfo.ReleasesUrl + "/download/v0.12.1-beta.2/WordGit-0.12.1-beta.2-Setup.exe");
            string ignored = null;
            Func<string, bool> ignore = version => { ignored = version; return true; };
            using (var dialog = new UpdateDialog(result, ignore))
            {
                dialog.Show();
                Application.DoEvents();
                var versions = Descendants(dialog).OfType<Label>().Single(label => label.Name == "releaseVersions");
                var notes = Descendants(dialog).OfType<TextBox>().Single(box => box.Name == "releaseNotes");
                var download = Descendants(dialog).OfType<Button>().Single(button => button.Name == "downloadUpdate");
                var later = Descendants(dialog).OfType<Button>().Single(button => button.Name == "remindLater");
                var skip = Descendants(dialog).OfType<Button>().Single(button => button.Name == "skipVersion");
                if (versions.Text != result.Message || !notes.ReadOnly || !notes.Text.Contains("更新日志") ||
                    !download.Visible || !download.Enabled)
                    throw new InvalidOperationException("Update popup lacks version, notes or download");
                if (skip.Left != 0 || later.Left <= skip.Right ||
                    download.Right != download.Parent.ClientSize.Width || download.Left <= later.Right)
                    throw new InvalidOperationException("Update actions are not aligned to the left and right edges");
                if (download.UseVisualStyleBackColor || download.BackColor != SystemColors.Highlight ||
                    download.ForeColor != SystemColors.HighlightText || !later.Focused)
                    throw new InvalidOperationException("Download must have its primary color independently of keyboard focus");
                VerifyNoOverlap(dialog);
                Render(dialog, Path.Combine(output, "update-dialog.png"));
                later.PerformClick();
                if (ignored != null || dialog.Visible)
                    throw new InvalidOperationException("Later should close without saving a decision");
            }
            using (var dialog = new UpdateDialog(result, ignore))
            {
                dialog.Size = dialog.MinimumSize;
                dialog.Show();
                Application.DoEvents();
                VerifyNoOverlap(dialog);
                var skip = Descendants(dialog).OfType<Button>().Single(button => button.Name == "skipVersion");
                skip.PerformClick();
                if (ignored != result.Version || dialog.Visible)
                    throw new InvalidOperationException("Ignore must save the offered version and close the window");
            }
        }
        private static void VerifyAboutContent(AboutDialog dialog)
        {
            if (!dialog.Visible) dialog.Show();
            Application.DoEvents();
            VerifyNoOverlap(dialog);
            if (Descendants(dialog).OfType<ScrollableControl>().Any(control => control.AutoScroll) ||
                Descendants(dialog).OfType<TextBoxBase>().Any())
                throw new InvalidOperationException("About information requires scrolling");
            foreach (var control in Descendants(dialog).Where(control => control.Visible && (control is Label || control is Button)))
                if (!dialog.ClientRectangle.Contains(dialog.RectangleToClient(control.Parent.RectangleToScreen(control.Bounds))))
                    throw new InvalidOperationException("About information is outside the window: " + control.Text);
        }

        private static void VerifyBackgroundOperationCancel()
        {
            var gate = new System.Threading.Tasks.TaskCompletionSource<string>();
            var finished = 0;
            Dialogs.ShowBackgroundOperation(null, "取消测试", token =>
            {
                token.Register(() => gate.TrySetCanceled());
                return gate.Task;
            }, () => finished++);
            var dialog = Application.OpenForms.OfType<Form>().Last(form => form.Name == "backgroundOperation");
            var cancel = Descendants(dialog).OfType<Button>().Single(button => button.Name == "operationCancel");
            var close = Descendants(dialog).OfType<Button>().Single(button => button.Name == "operationClose");
            cancel.PerformClick();
            var deadline = DateTime.UtcNow.AddSeconds(5);
            while (!close.Enabled && DateTime.UtcNow < deadline) Application.DoEvents();
            var status = Descendants(dialog).OfType<TextBox>().Single();
            if (!close.Enabled || cancel.Enabled || !status.Text.Contains("已取消") || finished != 1)
                throw new InvalidOperationException("Background operation did not finish after cancel");
            dialog.Close();
            Application.DoEvents();

            Dialogs.ShowBackgroundOperation(null, "普通测试", () => System.Threading.Tasks.Task.FromResult("完成。"));
            var plain = Application.OpenForms.OfType<Form>().Last(form => form.Name == "backgroundOperation");
            if (Descendants(plain).OfType<Button>().Any(button => button.Name == "operationCancel"))
                throw new InvalidOperationException("Non-cancellable operation shows a cancel button");
            deadline = DateTime.UtcNow.AddSeconds(5);
            var plainClose = Descendants(plain).OfType<Button>().Single(button => button.Name == "operationClose");
            while (!plainClose.Enabled && DateTime.UtcNow < deadline) Application.DoEvents();
            if (!plainClose.Enabled || !Descendants(plain).OfType<TextBox>().Single().Text.Contains("完成。"))
                throw new InvalidOperationException("Background operation did not finish");
            plain.Close();
            Application.DoEvents();
        }

        private static Revision RevisionFor(string id, string[] parents, DateTimeOffset date, string title, params string[] refs)
        {
            return new Revision { Id = id, Parents = parents, References = refs, Author = "测试作者", Date = date,
                Subject = title, Message = title + "\r\n\r\n保留原稿排版并记录关键修改。" };
        }

        private static IEnumerable<Control> Descendants(Control parent)
        {
            foreach (Control child in parent.Controls)
            {
                yield return child;
                foreach (var nested in Descendants(child)) yield return nested;
            }
        }

        // Controls are found by their stable Name, never by their (Chinese) caption.
        private static T Named<T>(Control root, string name) where T : Control
        {
            return Descendants(root).OfType<T>().Single(control => control.Name == name);
        }

        // The lane layout the kernel (crates/wordgit-core/src/graph.rs) returns for the four fixture
        // revisions: the head merges two branches that both start from the root. Parsed from the
        // service's snake_case JSON so the add-in's reader is exercised too.
        private static CommitHistory KernelGraph(List<Revision> items)
        {
            const string json = @"{ ""graph"": [
                { ""node"": 0, ""node_color"": 0, ""columns"": 2, ""is_head"": true, ""edges"": [
                    { ""from"": 0, ""to"": 0, ""color"": 0, ""start"": 1, ""end"": 2 },
                    { ""from"": 0, ""to"": 1, ""color"": 1, ""start"": 1, ""end"": 2 } ] },
                { ""node"": 0, ""node_color"": 0, ""columns"": 2, ""is_head"": false, ""edges"": [
                    { ""from"": 0, ""to"": 0, ""color"": 0, ""start"": 0, ""end"": 1 },
                    { ""from"": 1, ""to"": 1, ""color"": 1, ""start"": 0, ""end"": 2 },
                    { ""from"": 0, ""to"": 0, ""color"": 0, ""start"": 1, ""end"": 2 } ] },
                { ""node"": 1, ""node_color"": 1, ""columns"": 2, ""is_head"": false, ""edges"": [
                    { ""from"": 0, ""to"": 0, ""color"": 0, ""start"": 0, ""end"": 2 },
                    { ""from"": 1, ""to"": 1, ""color"": 1, ""start"": 0, ""end"": 1 },
                    { ""from"": 1, ""to"": 0, ""color"": 0, ""start"": 1, ""end"": 2 } ] },
                { ""node"": 0, ""node_color"": 0, ""columns"": 1, ""is_head"": false, ""edges"": [
                    { ""from"": 0, ""to"": 0, ""color"": 0, ""start"": 0, ""end"": 1 } ] }
            ] }";
            return new CommitHistory(items, GraphRow.List(Json.Parse(json), "graph"));
        }

        // The kernel's layout for a straight line of revisions: one lane, each row joining the next.
        private static CommitHistory Linear(params Revision[] revisions)
        {
            var rows = new List<GraphRow>();
            for (var index = 0; index < revisions.Length; index++)
            {
                var row = new GraphRow { Columns = 1, IsHead = index == 0 };
                if (index > 0) row.Edges.Add(new GraphEdge(0, 0, 0, 0, 1));
                if (index < revisions.Length - 1) row.Edges.Add(new GraphEdge(0, 0, 0, 1, 2));
                rows.Add(row);
            }
            return new CommitHistory(revisions.ToList(), rows);
        }

        // The add-in paints the kernel rows as they are: same expectations as graph.rs's own test.
        private static void VerifyKernelGraph(CommitHistory graph)
        {
            var rows = graph.Graph;
            if (rows.Count != 4 || graph.Lanes != 2 || !rows[0].IsHead || rows[0].Columns != 2 ||
                rows[1].Node != 0 || rows[2].Node != 1 || rows[2].NodeColor != 1 || rows[3].Node != 0 || rows[3].Columns != 1)
                throw new InvalidOperationException("Kernel graph rows were not read as sent");
            var joins = rows[2].Edges.Where(edge => edge.Start == 1).ToArray();
            if (joins.Length != 1 || joins[0].To != 0 || joins[0].From != 1 || joins[0].End != 2)
                throw new InvalidOperationException("A branch joining an existing lane lost its edge");
            var missing = graph.Row(rows.Count);
            if (missing.Columns != 1 || missing.Edges.Count != 0 || missing.IsHead)
                throw new InvalidOperationException("A revision without a kernel row must draw as a lone node");
            if (CommitHistory.Empty.Lanes != 1 || CommitHistory.Empty.Count != 0)
                throw new InvalidOperationException("An empty history must still reserve one lane");
            Console.WriteLine("PASS: kernel graph rows are parsed from snake_case JSON and painted without a local layout.");
        }

        private static void Render(Form form, string path)
        {
            form.ShowInTaskbar = false;
            form.Opacity = 0;
            if (!form.Visible) form.Show();
            Application.DoEvents();
            form.PerformLayout();
            foreach (var control in Descendants(form)) { var handle = control.Handle; }
            form.PerformLayout();
            foreach (var control in Descendants(form).Where(control => control.Visible && (control is Button || control is Label)))
                if (!control.Parent.ClientRectangle.Contains(control.Bounds) ||
                    control.Height < TextRenderer.MeasureText(control.Text, control.Font).Height)
                    throw new InvalidOperationException("Clipped control: " + control.Text);
            using (var image = new Bitmap(form.Width, form.Height))
            {
                form.DrawToBitmap(image, new Rectangle(Point.Empty, image.Size));
                // DrawToBitmap visits child windows in reverse z-order; reapply the visible cover.
                foreach (var frame in Descendants(form).OfType<PaneLoadingFrame>().Where(control => control.Visible))
                {
                    var origin = form.PointToClient(frame.PointToScreen(Point.Empty));
                    origin.Offset((form.Width - form.ClientSize.Width) / 2,
                        form.Height - form.ClientSize.Height - (form.Width - form.ClientSize.Width) / 2);
                    frame.DrawToBitmap(image, new Rectangle(origin, frame.Size));
                }
                image.Save(path);
            }
            form.Hide();
        }
    }

    internal sealed class PaneTestWindow
    {
        public int Hwnd { get; set; }
        public object Document { get; set; }
    }

    internal sealed class PaneTestDraft
    {
        public PaneTestWindow ActiveWindow { get; set; }
        public string FullName { get; set; }
        public string Path { get { return System.IO.Path.GetDirectoryName(FullName); } }
    }

    internal sealed class PaneTestFactory : ICTPFactory
    {
        private readonly Form host;
        internal PaneTestNative Pane;
        internal PaneTestNative Workspace;
        internal int Creates;
        internal PaneTestFactory(Form host) { this.host = host; }
        public object CreateCTP(string controlId, string title, object window)
        {
            Creates++;
            if (controlId == WorkspacePane.ProgId)
            {
                Workspace = new PaneTestNative(new WorkspacePane(), 2);
                host.Controls.Add((Control)Workspace.ContentControl);
                return Workspace;
            }
            Pane = new PaneTestNative(new HistoryPane { Dock = DockStyle.Fill }, 0);
            host.Controls.Add(Pane.Control);
            return Pane;
        }
    }

    internal sealed class PaneTestNative
    {
        private readonly Control control;
        private readonly int savedDock;
        private int dockPosition = 2;
        internal HistoryPane Control { get { return (HistoryPane)control; } }
        public object ContentControl { get { return control; } }

        internal PaneTestNative(Control control, int savedDock)
        {
            this.control = control;
            this.savedDock = savedDock;
        }

        public int DockPosition
        {
            get { return dockPosition; }
            set
            {
                if (DockPositionRestrict == 1) throw new InvalidOperationException("The pane dock is locked");
                dockPosition = value;
            }
        }

        public int DockPositionRestrict { get; set; }
        public int Width { get; set; }
        public bool Visible
        {
            get { return control.Visible; }
            set
            {
                control.Visible = value;
                if (value) RestoreHostDock(savedDock);
            }
        }

        internal void RestoreHostDock(int position) { dockPosition = position; }
        public void Delete() { control.Dispose(); }
    }
}
