using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WordGit
{
    internal static class UiSmoke
    {
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool PrintWindow(IntPtr hwnd, IntPtr hdcBlt, uint nFlags);

        private static IntPtr MakeMouseLParam(int x, int y)
        {
            return (IntPtr)(((y & 0xFFFF) << 16) | (x & 0xFFFF));
        }
        [STAThread]
        public static void Main(string[] args)
        {
            ServiceClient kernel = null;
            try
            {
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                PaneTheme.Override = PaneTheme.Light;
                // Own the service before any pane can start one implicitly.
                if (String.IsNullOrEmpty(Environment.GetEnvironmentVariable("WORDGIT_SERVICE_EXE")))
                    Environment.SetEnvironmentVariable("WORDGIT_SERVICE_EXE", Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "wordgit.exe"));
                kernel = TestKernel.Start();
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
                    PaneView("当前分支  main").BranchFilter, branch => branch == "review" ? Linear(items[2], items[3]) : graph))
                {
                    Render(history, Path.Combine(args[0], "history-graph.png"));
                    history.Size = history.MinimumSize;
                    Render(history, Path.Combine(args[0], "history-graph-min.png"));
                    var grid = Descendants(history).OfType<DataGridView>().Single();
                    if ((string)grid.Rows[1].Cells[2].Value != items[1].ShortId || (string)grid.Rows[1].Cells[4].Value != items[1].DateText)
                        throw new InvalidOperationException("Version list did not show the kernel's short id and time");
                    grid.Rows[2].Selected = true;
                    if (Named<Button>(history, HistoryDialog.ButtonName(HistoryAction.Preview)).Enabled ||
                        !Named<Button>(history, HistoryDialog.ButtonName(HistoryAction.Compare)).Enabled)
                        throw new InvalidOperationException("Invalid actions for multi-selection");
                    var filter = Descendants(history).OfType<ComboBox>().Single();
                    if (filter.Items.Count != 3 || filter.Text != "全部分支")
                        throw new InvalidOperationException("Version list did not show the kernel's branch filter");
                    SelectBranch(filter, "review");
                    if (grid.RowCount != 2 || history.SelectedBranch != "review" ||
                        !Named<Button>(history, HistoryDialog.ButtonName(HistoryAction.SwitchBranch)).Enabled ||
                        !Named<Button>(history, HistoryDialog.ButtonName(HistoryAction.MergeBranch)).Enabled)
                        throw new InvalidOperationException("Invalid filtered branch state");
                    Render(history, Path.Combine(args[0], "history-branch-min.png"));
                }
                VerifyRibbon(Path.GetDirectoryName(Path.GetFullPath(args[0])));
                VerifyAiSettingsAndDiffDialogs(args[0]);
                VerifyRemoteUi(args[0], items, graph);
                VerifyImportReview(args[0], items, graph);
                VerifyAboutDialog(args[0]);
                VerifyGitSetupDialog();
                VerifyUpdateDialog(args[0]);
                VerifyDarkDialogs(args[0], items, graph);
                VerifyBackgroundOperationCancel();
                VerifyHistoryPane(args[0], items, graph, one, three);
                VerifySavedWorkingCopy();
                VerifyRevisionActions(args[0]);
                VerifyAsyncHistoryPane(args[0], graph);
                VerifyBindingConflictCard();
                VerifyPaneReuse(graph);
                VerifyPaneDocking();
                VerifyFlexiblePanesAndTopTabs(args[0]);
                VerifyEmbeddedLiveDiff();
                VerifyJumpableObjectCards(args[0]);
                VerifyCaptionImeAndJumpStability();
                VerifyDarkScrollbars(args[0]);
                VerifySeamlessWindowSwitch();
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
            finally
            {
                UiThread.Shutdown();
                TestKernel.Stop(kernel);
            }
            Environment.Exit(Environment.ExitCode);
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
            // A merge draft's commit dialog comes entirely from the kernel's status view.
            var merge = StatusView.From(KernelJson("{ 'pendingMerge': true, 'commitDialog': { 'title': '完成合并到「论文.docx」 · main', " +
                "'defaultMessage': '合并审阅稿', 'ok': '完成合并' } }")).CommitDialog;
            using (var form = Dialogs.CommitForm(merge.Title, merge.DefaultMessage, out subject, out body, false, null, merge.Ok))
            {
                if (subject.Text != "合并审阅稿" || Named<Button>(form, "commitAccept").Text != "完成合并" ||
                    Named<Label>(form, "commitHeading").Text != "完成合并到「论文.docx」 · main")
                    throw new InvalidOperationException("The merge commit dialog did not show the kernel's texts");
            }
            // A merge/collaboration conflict carries its dialog title and heading.
            var plan = CollaborationPlan.From(KernelJson("{ 'decisions': [], 'conflicts': [ { 'original': '原文 很长', 'local': '本地改法', " +
                "'remote': '远端改法', 'title': 'WordGit · 处理冲突 1 / 2', 'heading': '双方修改了同一处 · 原文「原文 很长」' } ] }"));
            using (var conflict = CollaborationReview.ConflictForm(plan.Conflicts[0]))
            {
                Render(conflict, Path.Combine(output, "collaboration-conflict.png"));
                if (conflict.Text != "WordGit · 处理冲突 1 / 2" || Named<Label>(conflict, "conflictHeading").Text != "双方修改了同一处 · 原文「原文 很长」")
                    throw new InvalidOperationException("The conflict dialog did not show the kernel's title and heading");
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
            var pendingDiff = new System.Threading.Tasks.TaskCompletionSource<DiffSummary>();
            using (var form = Dialogs.CommitForm("提交到「论文独创性声明.docx」 · main", "", out subject, out body, false,
                null, null, null, null, null, token => pendingDiff.Task))
            {
                form.Show();
                Application.DoEvents();
                var diffText = Named<Label>(form, "commitDiffText");
                var diffBtn = Named<Button>(form, "commitDiffDetails");
                if (diffText.Text != UiText.CommitDiffLoading || diffBtn.Enabled)
                    throw new InvalidOperationException("Pre-commit mini diff bar did not start in loading state");
                subject.Focus();
                subject.Text = "";
                subject.SelectedText = "初";
                subject.SelectedText = "稿";
                if (subject.SelectionStart != 2)
                    throw new InvalidOperationException("Subject caret moved before async diff loaded");
                pendingDiff.SetResult(new DiffSummary
                {
                    HasHead = true,
                    ModifiedParagraphs = 2,
                    AddedParagraphs = 1,
                    ChangedSections = new[] { "2 实验方法" },
                    Glance = "修改 2 段，新增 1 段 · 涉及「2 实验方法」",
                    Title = "WordGit · 变更摘要",
                    Heading = "论文独创性声明.docx · 当前稿",
                    Subtitle = "建议标题：更新「2 实验方法」",
                    Text = "改动统计：修改 2 段，新增 1 段"
                });
                PumpUntil(() => diffBtn.Enabled);
                if (diffText.Text != "本次改动：修改 2 段，新增 1 段 · 涉及「2 实验方法」")
                    throw new InvalidOperationException("Pre-commit mini diff bar did not render glance text: " + diffText.Text);
                if (subject.Text != "初稿" || subject.SelectionStart != 2)
                    throw new InvalidOperationException("Async diff completion disturbed user typing or caret position");
                Render(form, Path.Combine(output, "commit-dialog-glance.png"));
                VerifyNoOverlap(form);
            }
        }

        private static AppSettings DemoSettings()
        {
            return new AppSettings
            {
                Languages = new[] { "zh-CN", "en" }, Theme = "auto", AuthorName = "张三", AuthorEmail = "zhang@example.com",
                AiBaseUrl = "https://api.deepseek.com/v1", AiModel = "deepseek-chat", AiLanguage = "en", AiExtraPrompt = "提及章节编号",
                HasApiKey = true, AutoCheckUpdates = true, AutoOpenWorkspace = true, AutoOpenHistory = false, RecentClosedLimit = 5, ReminderMinutes = 60
            };
        }

        private static void VerifyAiSettingsAndDiffDialogs(string output)
        {
            using (var dialog = new SettingsDialog(DemoSettings(), SettingsPage.Ai))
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
                var testButton = Named<Button>(dialog, "testAiConnection");
                if (!testButton.Visible || !testButton.Enabled)
                    throw new InvalidOperationException("AI connection test button is not visible or enabled");
                var keyBox = Named<TextBox>(dialog, "apiKey");
                var showCheck = Named<CheckBox>(dialog, "showApiKey");
                if (!keyBox.UseSystemPasswordChar) throw new InvalidOperationException("API Key must be masked by default");
                if (keyBox.Text.Length != 0 || !Named<Label>(dialog, "apiKeyKept").Visible)
                    throw new InvalidOperationException("A stored API key must not be shown, only noted as kept");
                showCheck.Checked = true;
                if (keyBox.UseSystemPasswordChar) throw new InvalidOperationException("Show key checkbox did not reveal the API Key");
                if (Named<TextBox>(dialog, "aiExtraPrompt").Text != "提及章节编号")
                    throw new InvalidOperationException("AI extra prompt did not load from settings");

                // Saving without typing a key keeps the stored one (no apiKey in the patch).
                Dictionary<string, object> sent = null;
                dialog.SaveSettings = patch => { sent = patch; return DemoSettings(); };
                if (!dialog.Accept() || sent == null)
                    throw new InvalidOperationException("Settings dialog did not accept valid input");
                var sentAi = (Dictionary<string, object>)sent["ai"];
                var sentUpdates = (Dictionary<string, object>)sent["updates"];
                var sentPanes = (Dictionary<string, object>)sent["panes"];
                if (sentAi.ContainsKey("apiKey") || (string)sentAi["language"] != "en" || (string)sentAi["extraPrompt"] != "提及章节编号" ||
                    (string)((Dictionary<string, object>)sent["author"])["email"] != "zhang@example.com" ||
                    (string)sent["language"] != "auto" || (string)sent["theme"] != "auto" || !(bool)sentUpdates["autoCheck"] ||
                    !(bool)sentPanes["autoOpenWorkspace"] || (bool)sentPanes["autoOpenHistory"] || (int)sentPanes["recentClosedLimit"] != 5)
                    throw new InvalidOperationException("Settings dialog did not build the expected patch");
            }
            using (var dialog = new SettingsDialog(DemoSettings(), SettingsPage.Ai))
            {
                dialog.Show();
                Application.DoEvents();
                Named<Button>(dialog, "clearAiSettings").PerformClick();
                Dictionary<string, object> sent = null;
                dialog.SaveSettings = patch => { sent = patch; return new AppSettings(); };
                if (!dialog.Accept() || !(bool)((Dictionary<string, object>)sent["ai"])["clear"])
                    throw new InvalidOperationException("Clear AI configuration button did not clear the settings");
            }
            using (var dialog = new SettingsDialog(DemoSettings(), SettingsPage.General))
            {
                dialog.Show();
                Application.DoEvents();
                Render(dialog, Path.Combine(output, "settings-general.png"));
                VerifyNoOverlap(dialog);
                if (Named<ComboBox>(dialog, "settingsTheme").Items.Count != 3 ||
                    !Named<Label>(dialog, "settingsNavVersion").Text.Contains(AppInfo.DisplayVersion))
                    throw new InvalidOperationException("Theme selector or sidebar version footer is missing");
                var autoWs = Named<CheckBox>(dialog, "autoOpenWorkspace");
                var autoHist = Named<CheckBox>(dialog, "autoOpenHistory");
                var recentCombo = Named<ComboBox>(dialog, "recentClosedLimit");
                var defaultTabsPos = Named<ComboBox>(dialog, "tabsPosition");
                var defaultHideSingle = Named<CheckBox>(dialog, "hideSingleTopTab");
                if (defaultTabsPos.SelectedIndex != 0 || !defaultHideSingle.Enabled)
                    throw new InvalidOperationException("SettingsDialog default tabsPosition should be top (first item) with hideSingleTopTab enabled");
                if (!autoWs.Checked || autoHist.Checked || recentCombo.Text != "5")
                    throw new InvalidOperationException("Startup pane checkboxes or recent closed limit did not reflect initial settings");
                autoWs.Checked = false;
                autoHist.Checked = true;
                recentCombo.SelectedIndex = 0; // 0 = Hide
                var toggledPatch = dialog.BuildPatch();
                var toggledPanes = toggledPatch == null ? null : (Dictionary<string, object>)toggledPatch["panes"];
                if (toggledPanes == null || (bool)toggledPanes["autoOpenWorkspace"] || !(bool)toggledPanes["autoOpenHistory"] || (int)toggledPanes["recentClosedLimit"] != 0)
                    throw new InvalidOperationException("Pane settings did not update the patch independently");
                Named<TextBox>(dialog, "authorEmail").Text = "not an email";
                string warned = null;
                dialog.Warning = message => warned = message;
                if (dialog.BuildPatch() != null || warned != UiText.SettingsAuthorEmailInvalid)
                    throw new InvalidOperationException("Invalid email was accepted");
                foreach (var page in new[] { SettingsPage.Storage, SettingsPage.Updates, SettingsPage.About })
                {
                    dialog.ShowPage((int)page);
                    if (!dialog.Visible) dialog.Show();
                    Application.DoEvents();
                    if (page == SettingsPage.About && (!Named<Button>(dialog, "resetSettings").Visible || !Named<PictureBox>(dialog, "settingsSponsorQr").Visible))
                        throw new InvalidOperationException("Reset to defaults button or sponsor QR is missing on the About page");
                    Render(dialog, Path.Combine(output, "settings-" + page.ToString().ToLowerInvariant() + ".png"));
                    VerifyNoOverlap(dialog);
                }
                Dictionary<string, object> resetPatch = null;
                dialog.ConfirmReset = () => true;
                dialog.SaveSettings = patch => { resetPatch = patch; return new AppSettings { Languages = new[] { "zh-CN", "en" } }; };
                if (!dialog.ResetToDefaults() || resetPatch == null || !(bool)resetPatch["reset"] ||
                    Named<TextBox>(dialog, "authorEmail").Text.Length != 0 ||
                    Named<CheckBox>(dialog, "autoOpenWorkspace").Checked ||
                    Named<CheckBox>(dialog, "autoOpenHistory").Checked ||
                    Named<ComboBox>(dialog, "recentClosedLimit").Text != "10" ||
                    Named<ComboBox>(dialog, "tabsPosition").SelectedIndex != 0 ||
                    !Named<CheckBox>(dialog, "hideSingleTopTab").Enabled)
                    throw new InvalidOperationException("Reset to defaults did not send reset patch or clear form fields");
            }
            VerifyDeleteDocumentHistoryDialogs(output);
            var tempSettings = Path.Combine(output, "startup-panes-check.json");
            try
            {
                File.WriteAllText(tempSettings, "{\"panes\":{\"autoOpenWorkspace\":false,\"autoOpenHistory\":true,\"recentClosedLimit\":0}}");
                bool readWs, readHist;
                SharedSettings.ReadStartupPanesFromFile(tempSettings, out readWs, out readHist);
                if (readWs || !readHist)
                    throw new InvalidOperationException("SharedSettings.ReadStartupPanesFromFile did not parse independent pane flags");
                if (SharedSettings.ReadRecentClosedLimitFromFile(tempSettings) != 0)
                    throw new InvalidOperationException("SharedSettings.ReadRecentClosedLimitFromFile did not preserve 0");
                File.WriteAllText(tempSettings, "{\"panes\":{\"autoOpenWorkspace\":false}}");
                if (SharedSettings.ReadRecentClosedLimitFromFile(tempSettings) != 10)
                    throw new InvalidOperationException("SharedSettings.ReadRecentClosedLimitFromFile did not default to 10 when absent");
                if (AppSettings.NormalizeTabsPosition(null) != "top" || AppSettings.NormalizeHistoryOrder(null) != "commits-first")
                    throw new InvalidOperationException("Pane layout defaults should normalize to top and commits-first");
            }
            finally { if (File.Exists(tempSettings)) File.Delete(tempSettings); }
            var summary = new DiffSummary
            {
                HasHead = true,
                ModifiedParagraphs = 3,
                AddedParagraphs = 1,
                RemovedParagraphs = 1,
                ChangedSections = new[] { "（二）专委会成员承办或参加的重要学术活动情况", "2 实验方法" },
                SuggestedSubject = "更新「2 实验方法」等 2 节",
                Glance = "修改 3 段，新增 1 段，删除 1 段 · 涉及「（二）专委会成员承办或参加的重要学术活动情况」「2 实验方法」",
                Blocks = new[]
                {
                    new DiffBlock
                    {
                        Kind = "modified",
                        Section = "（二）专委会成员承办或参加的重要学术活动情况",
                        Spans = new[]
                        {
                            new DiffSpan { Op = "eq", Text = "（3）2026年11月在成都召开的第二十三次中国岩石力学与工程学术年会（CHIN" },
                            new DiffSpan { Op = "ins", Text = "222" },
                            new DiffSpan { Op = "eq", Text = "A ROCK 2026）上，顾问专家委员会主任委员" },
                            new DiffSpan { Op = "ins", Text = "222" },
                            new DiffSpan { Op = "eq", Text = "陈祖煜院士担任大会顾问委员会委员。" }
                        }
                    },
                    new DiffBlock
                    {
                        Kind = "modified",
                        Section = "（二）专委会成员承办或参加的重要学术活动情况",
                        Spans = new[]
                        {
                            new DiffSpan { Op = "eq", Text = "2026年9月，顾问专家杨卫院士主编的教材荣获第二届全国教材建设奖（高等教育类" },
                            new DiffSpan { Op = "ins", Text = "22" },
                            new DiffSpan { Op = "eq", Text = "），并在全国教材工作会议上作为获奖代表发言。" }
                        }
                    },
                    new DiffBlock
                    {
                        Kind = "modified",
                        Section = "2 实验方法",
                        Spans = new[]
                        {
                            new DiffSpan { Op = "eq", Text = "采用" },
                            new DiffSpan { Op = "del", Text = "标准" },
                            new DiffSpan { Op = "ins", Text = "改进型复合" },
                            new DiffSpan { Op = "eq", Text = "试件进行三轴压缩试验。" }
                        }
                    },
                    new DiffBlock
                    {
                        Kind = "added",
                        Section = "2 实验方法",
                        Spans = new[] { new DiffSpan { Op = "ins", Text = "补充了恒温湿热养护 28 天的对照数据。" } }
                    },
                    new DiffBlock
                    {
                        Kind = "removed",
                        Section = "2 实验方法",
                        Spans = new[] { new DiffSpan { Op = "del", Text = "旧版临时备注段落已移除。" } }
                    }
                },
                DiffText = "改动统计：修改 3 段，新增 1 段，删除 1 段",
                Title = "WordGit · 变更摘要",
                Heading = "论文.docx · 当前稿",
                Subtitle = "建议标题：更新「2 实验方法」等 2 节",
                Text = "改动统计：修改 3 段，新增 1 段，删除 1 段"
            };
            using (var diffDialog = new DiffSummaryDialog(summary))
            {
                Render(diffDialog, Path.Combine(output, "diff-summary-dialog.png"));
                VerifyNoOverlap(diffDialog);
                if (diffDialog.Text != summary.Title ||
                    Named<Label>(diffDialog, "summaryHeading").Text != summary.Heading ||
                    !Named<Label>(diffDialog, "summarySubtitle").Text.Contains(summary.Subtitle) ||
                    diffDialog.VisibleBlockCount != 5 ||
                    Named<Label>(diffDialog, "summaryMatchCount").Text != "共 5 处变更")
                    throw new InvalidOperationException("Change summary dialog did not render inline diff blocks and count");

                diffDialog.Show();
                Application.DoEvents();
                var searchBox = Named<TextBox>(diffDialog, "summarySearch");
                var clearBtn = Named<Label>(diffDialog, "clearSummarySearch");
                var kindBox = Named<ComboBox>(diffDialog, "summaryKindFilter");
                searchBox.Text = "岩石力学";
                Application.DoEvents();
                if (!clearBtn.Visible || diffDialog.VisibleBlockCount != 1 ||
                    Named<Label>(diffDialog, "summaryMatchCount").Text != "匹配 1 / 5 处")
                    throw new InvalidOperationException("Searching diff summary did not filter blocks or update match count");
                Render(diffDialog, Path.Combine(output, "diff-summary-dialog-search.png"));
                VerifyNoOverlap(diffDialog);

                clearBtn.Focus();
                searchBox.Text = "";
                kindBox.SelectedIndex = 2; // 仅新增
                Application.DoEvents();
                if (diffDialog.VisibleBlockCount != 1 || diffDialog.VisibleBlocks[0].Kind != "added")
                    throw new InvalidOperationException("Kind filter did not isolate added blocks");
                kindBox.SelectedIndex = 0;
                Application.DoEvents();
                if (diffDialog.VisibleBlockCount != 5)
                    throw new InvalidOperationException("Resetting kind filter did not restore all diff blocks");
            }
            // Formatting-only paragraphs (#12): parsed from the kernel's JSON, badge measured, own filter entry.
            var formatted = DiffSummary.From(Json.Parse("{\"hasHead\":true,\"formatOnly\":true,\"blocks\":[" +
                "{\"kind\":\"formatted\",\"detail\":\"加粗、字号\",\"spans\":[{\"op\":\"eq\",\"text\":\"这是一段正文\"}]}," +
                "{\"kind\":\"added\",\"spans\":[{\"op\":\"ins\",\"text\":\"新增段\"}]}]}"));
            if (formatted.Blocks[0].Detail != "加粗、字号" || formatted.Blocks[1].Detail != null)
                throw new InvalidOperationException("Formatting details were not read from the kernel");
            using (var formatDialog = new DiffSummaryDialog(formatted))
            {
                formatDialog.Show();
                Application.DoEvents();
                Named<ComboBox>(formatDialog, "summaryKindFilter").SelectedIndex = 5; // 仅格式
                Application.DoEvents();
                if (formatDialog.VisibleBlockCount != 1 || formatDialog.VisibleBlocks[0].Kind != "formatted")
                    throw new InvalidOperationException("Kind filter did not isolate formatting blocks");
                Render(formatDialog, Path.Combine(output, "diff-summary-dialog-format.png"));
                VerifyNoOverlap(formatDialog);
            }
            // Verify pure jump helpers (whitespace normalization, offset mapping, exact first inline edit)
            // and clickable DiffSummaryDialog card activation + footer status feedback.
            string newText, firstIns;
            int changeStart, changeLen;
            var sampleMod = new DiffBlock
            {
                Kind = "modified",
                Section = "（二）学术活动",
                Spans = new[]
                {
                    new DiffSpan { Op = "eq", Text = "（3）2026年11月年会（CHIN" },
                    new DiffSpan { Op = "ins", Text = "222" },
                    new DiffSpan { Op = "eq", Text = "A ROCK）委员" },
                    new DiffSpan { Op = "ins", Text = "222" },
                    new DiffSpan { Op = "eq", Text = "陈祖煜。" }
                }
            };
            DiffNavigation.BuildNewParagraphTarget(sampleMod, out newText, out changeStart, out changeLen, out firstIns);
            if (newText != "（3）2026年11月年会（CHIN222A ROCK）委员222陈祖煜。" ||
                firstIns != "222" || newText.Substring(changeStart, changeLen) != "222" || changeStart != 18)
                throw new InvalidOperationException("DiffNavigation did not resolve exact first inserted span");
            int rawStart, rawLen;
            var rawDocPara = "  \t（3）2026年11月年会（CHIN222A ROCK）委员222陈祖煜。\r\a";
            if (!DiffNavigation.MapNormalizedOffsetToRaw(rawDocPara, changeStart, changeLen, out rawStart, out rawLen) ||
                rawDocPara.Substring(rawStart, rawLen) != "222" ||
                rawDocPara.Substring(rawStart - 4, 4) != "CHIN")
                throw new InvalidOperationException("MapNormalizedOffsetToRaw failed on tabs/table-end paragraph");
            int wsStart, wsLen;
            var rawSpaced = "A\u00A0\u00A0\t B  222 C\r\a";
            if (!DiffNavigation.MapNormalizedOffsetToRaw(rawSpaced, 4, 3, out wsStart, out wsLen) ||
                rawSpaced.Substring(wsStart, wsLen) != "222")
                throw new InvalidOperationException("MapNormalizedOffsetToRaw failed on collapsed NBSP/tab/spaces");
            int probeOffset;
            var probe = DiffNavigation.ExtractCleanProbe(newText, changeStart, changeLen, false, out probeOffset);
            if (probe.Length == 0 || probe.IndexOf("CHIN222A", StringComparison.Ordinal) < 0)
                throw new InvalidOperationException("ExtractCleanProbe did not focus around the edited span: " + probe);

            DiffBlock jumpedBlock = null;
            var jumpedNumber = -1;
            using (var jumpDialog = new DiffSummaryDialog(summary, (b, n) =>
            {
                jumpedBlock = b;
                jumpedNumber = n;
                return DiffJumpResult.Success(UiText.Format(UiText.SummaryJumped, n));
            }))
            {
                jumpDialog.Show();
                Application.DoEvents();
                var footer = Named<Label>(jumpDialog, "summaryMatchCount");
                if (!footer.Text.Contains(UiText.SummaryJumpHint))
                    throw new InvalidOperationException("Jumpable diff summary footer missing click hint: " + footer.Text);
                var view = Named<DiffBlocksView>(jumpDialog, "summaryBlocks");
                if (!view.ActivateBlockAtIndex(0) || jumpedBlock != summary.Blocks[0] || jumpedNumber != 1)
                    throw new InvalidOperationException("Activating first diff card did not invoke jump callback with #1");
                if (footer.Text != UiText.Format(UiText.SummaryJumped, 1))
                    throw new InvalidOperationException("Jump feedback was not displayed in footer: " + footer.Text);
                var kindBox = Named<ComboBox>(jumpDialog, "summaryKindFilter");
                kindBox.SelectedIndex = 2; // 仅新增 (block #4 in original summary)
                Application.DoEvents();
                if (!view.ActivateBlockAtIndex(0) || jumpedBlock.Kind != "added" || jumpedNumber != 4)
                    throw new InvalidOperationException("Filtered diff card jump did not preserve stable index #4: " + jumpedNumber);
                Console.WriteLine("PASS: diff summary click-to-jump navigation, offset mapping, and feedback verified.");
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
                if (directory.Text != path || directory.ReadOnly || directory.BackColor != PaneTheme.Light.Surface ||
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
            var state = CleanCopy;
            var saved = true;
            var selected = new List<string>();
            using (var host = new Form { ClientSize = new Size(420, 520), ForeColor = Color.White })
            using (var pane = new HistoryPane { Dock = DockStyle.Fill })
            {
                host.Controls.Add(pane);
                pane.Bind(() => new HistoryPaneData
                {
                    DocumentPath = @"C:\test\论文.docx", HistoryPath = @"C:\test\论文.docx",
                    Head = current == "main" ? mainTip : reviewTip, View = PaneView("当前分支  " + current),
                    Load = filter => filter == "review" ? Linear(items[2], items[3]) : graph,
                    WorkingState = () => state, IsSaved = () => saved,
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
                if (Descendants(pane).OfType<SplitContainer>().Single().Panel2Collapsed)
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
                if (filterBox.Text != "全部分支" || filterBox.Items.Count != 3)
                    throw new InvalidOperationException("The pane did not list the kernel's branch filter");
                SelectBranch(filterBox, "review");
                if (grid.RowCount != 2 || branchLabel.Text != "当前分支  main")
                    throw new InvalidOperationException("Branch filtering changed the current branch");
                var compareLatest = Named<Button>(pane, "compareLatest");
                compareLatest.PerformClick();
                if (selected.Last() != "CompareLatest::")
                    throw new InvalidOperationException("Latest comparison must ignore the selected row and filter");
                var commit = Named<Button>(pane, "commit");
                commit.PerformClick();
                if (!commit.Enabled || commit.Text != "提交版本" || selected.Last() != "Commit::")
                    throw new InvalidOperationException("Pane commit must target its current document and branch");
                var import = Named<Button>(pane, "importReview");
                import.PerformClick();
                if (!import.Enabled || selected.Last() != "ImportReview::")
                    throw new InvalidOperationException("Pane review import did not target its document");
                // The kernel's working lines are shown verbatim; Word's saved flag picks one of the two.
                PumpUntil(() => { pane.UpdateWorkingState(); return workingLabel.Text == "与最新提交一致"; });
                if (workingLabel.ForeColor != PaneTheme.Light.CleanInk || workingLabel.Cursor != Cursors.Default)
                    throw new InvalidOperationException("The clean tone was not mapped to the clean ink with default cursor");
                saved = false;
                PumpUntil(() => { pane.UpdateWorkingState(); return workingLabel.Text == "有未保存修改"; });
                if (workingLabel.ForeColor != PaneTheme.Light.DirtyInk || workingLabel.Cursor != Cursors.Hand)
                    throw new InvalidOperationException("Unsaved status was not displayed with dirty ink and hand cursor");
                saved = true;
                state = ChangedCopy;
                PumpUntil(() => { pane.UpdateWorkingState(); return workingLabel.Text == "有未提交修改"; });
                if (workingLabel.Cursor != Cursors.Hand)
                    throw new InvalidOperationException("Dirty working state should show clickable hand cursor");
                typeof(Control).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(workingLabel, new object[] { EventArgs.Empty });
                if (selected.Last() != "DiffSummary::")
                    throw new InvalidOperationException("Clicking dirty working state label did not open current-draft diff summary");
                current = "review";
                pane.Reload();
                if (SelectedBranchValue(filterBox) != "review" || branchLabel.Text != "当前分支  review")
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
                        var reviewHeight = hiSplit.Height - hiSplit.SplitterWidth - hiSplit.SplitterDistance;
                        if (reviewHeight < (int)(hiSplit.Height * 0.35))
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
                    Head = null, View = PaneView("当前分支  main", filter: "[ { 'value': '', 'label': '全部分支' } ]"),
                    Load = filter => CommitHistory.Empty, WorkingState = () => NoCommitCopy,
                    LoadReviewItems = () => new List<DocumentReviewItem>()
                }, (path, action, first, second) => { });
                host.Show();
                pane.Reload();
                if (!Descendants(pane).OfType<SplitContainer>().Single().Panel2Collapsed)
                    throw new InvalidOperationException("Empty review section did not auto-collapse");
                if (Named<Label>(pane, "paneWorkingState").Text != "尚无提交" || Named<Label>(pane, "remoteStatus").Text != "尚未关联远程仓库" ||
                    Named<Label>(pane, "remoteStatus").ForeColor != PaneTheme.Light.MutedInk || Named<ComboBox>(pane, "branchFilter").Enabled)
                    throw new InvalidOperationException("The empty document did not show the kernel's lines");
                // Verify 0->1 empty onboarding card and CTA button
                var emptyCard = Named<Panel>(pane, "emptyOnboardingCard");
                var emptyCta = Named<Button>(pane, "emptyFirstCommit");
                if (!emptyCard.Visible || !emptyCta.Visible || !emptyCta.Enabled)
                    throw new InvalidOperationException("Empty-history onboarding card or CTA button did not appear");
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
            // Verify commit search, milestone/merge filtering, milestone badge painting, and gentle OneDrive notice.
            var savedOneDrive = Environment.GetEnvironmentVariable("OneDriveCommercial");
            Environment.SetEnvironmentVariable("OneDriveCommercial", @"C:\Users\alice\OneDrive");
            try
            {
                using (var host = new Form { ClientSize = new Size(420, 680), ShowInTaskbar = false })
                using (var pane = new HistoryPane { Dock = DockStyle.Fill })
                {
                    var day = DateTimeOffset.Now;
                    var tagged = new List<Revision>
                    {
                        RevisionFor(new string('1', 40), new[] { new string('2', 40), new string('3', 40) }, day, "合并导师审阅稿", "HEAD -> main"),
                        RevisionFor(new string('2', 40), new[] { new string('4', 40) }, day.AddMinutes(-5), "完善第3章实验方法", "tag: 一审送审"),
                        RevisionFor(new string('3', 40), new[] { new string('4', 40) }, day.AddMinutes(-8), "导师批注版", "review"),
                        RevisionFor(new string('4', 40), new string[0], day.AddHours(-1), "文档初始化")
                    };
                    var taggedGraph = KernelGraph(tagged);
                    host.Controls.Add(pane);
                    pane.Bind(() => new HistoryPaneData
                    {
                        DocumentPath = @"C:\Users\alice\OneDrive\毕业论文.docx",
                        HistoryPath = @"C:\Users\alice\OneDrive\毕业论文.docx",
                        Head = tagged[0].Id,
                        View = PaneView("当前分支  main"),
                        Load = filter => taggedGraph,
                        WorkingState = () => CleanCopy,
                        LoadReviewItems = () => new List<DocumentReviewItem>()
                    }, (path, action, first, second) => { });
                    host.Show();
                    pane.Reload();
                    if (!Named<Panel>(pane, "oneDriveBanner").Visible)
                        throw new InvalidOperationException("OneDrive notice banner did not appear for a OneDrive document");
                    var search = Named<TextBox>(pane, "commitSearch");
                    var kind = Named<ComboBox>(pane, "commitKindFilter");
                    var grid = Named<DataGridView>(pane, "commitGraph");
                    if (grid.RowCount != 4) throw new InvalidOperationException("Unexpected initial commit count");
                    search.Text = "一审";
                    if (grid.RowCount != 1 || !Named<Label>(pane, "paneStatus").Text.Contains("匹配 1 / 4"))
                        throw new InvalidOperationException("Commit search did not filter by milestone tag");
                    search.Text = "";
                    kind.SelectedIndex = 1; // 仅里程碑
                    if (grid.RowCount != 1) throw new InvalidOperationException("Milestone filter did not isolate tagged commits");
                    Render(host, Path.Combine(output, "history-pane-milestones.png"));
                    kind.SelectedIndex = 2; // 仅合并
                    if (grid.RowCount != 1) throw new InvalidOperationException("Merge filter did not isolate merge commits");
                    kind.SelectedIndex = 0;
                    if (grid.RowCount != 4) throw new InvalidOperationException("Clearing filter did not restore full commit list");
                }
            }
            finally { Environment.SetEnvironmentVariable("OneDriveCommercial", savedOneDrive); }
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
                        Head = mainTip, View = PaneView("当前分支  main", LinkedRemote),
                        Load = filter => graph, WorkingState = () => ChangedCopy,
                        Remote = new RemoteState { Url = "https://github.com/owner/paper.git" },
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
                Head = items.Revisions[0].Id, View = PaneView("当前分支  " + branch), Working = CleanCopy,
                Load = filter => items, WorkingState = () => CleanCopy,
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

        private static void VerifyBindingConflictCard()
        {
            const string docPath = @"C:\temp\陈祖煜-李光伟.docx";
            string openedPath = null;
            HistoryAction? openedAction = null;
            using (var host = new Form { ClientSize = new Size(420, 720), Opacity = 0, ShowInTaskbar = false })
            using (var pane = new HistoryPane { Dock = DockStyle.Fill })
            {
                host.Controls.Add(pane);
                host.Show();
                pane.PrepareForShow(docPath);
                var conflict = new System.Threading.Tasks.TaskCompletionSource<HistoryPaneData>();
                conflict.SetException(new ServiceException("此路径可能已换成另一份文档。", "invalid", false, "binding_conflict", null));
                pane.BindAsync(() => conflict.Task, (path, action, first, second) =>
                {
                    openedPath = path;
                    openedAction = action;
                });
                var pending = pane.ReloadAsync();
                PumpUntil(() => pending.IsCompleted);
                var card = Named<Panel>(pane, "bindingConflictCard");
                var empty = Named<Panel>(pane, "emptyOnboardingCard");
                var manage = Named<Button>(pane, "openHistoryManager");
                var docLabel = Named<Label>(pane, "paneDocument");
                var workingLabel = Named<Label>(pane, "paneWorkingState");
                if (!card.Visible || empty.Visible || !manage.Enabled)
                    throw new InvalidOperationException("Binding conflict card or action button did not appear");
                if (docLabel.Text != "陈祖煜-李光伟.docx")
                    throw new InvalidOperationException("Binding conflict pane cleared the document name: " + docLabel.Text);
                if (workingLabel.Text != UiText.PaneConflictTitle)
                    throw new InvalidOperationException("Binding conflict working line mismatch: " + workingLabel.Text);
                manage.PerformClick();
                if (openedPath != docPath || openedAction != HistoryAction.ManageHistory)
                    throw new InvalidOperationException("History manager shortcut did not trigger ManageHistory for the document");

                var otherError = new System.Threading.Tasks.TaskCompletionSource<HistoryPaneData>();
                otherError.SetException(new ServiceException("磁盘 I/O 错误", "io", false, "io", null));
                pane.BindAsync(() => otherError.Task, (path, action, first, second) => { });
                var pending2 = pane.ReloadAsync();
                PumpUntil(() => pending2.IsCompleted);
                if (card.Visible)
                    throw new InvalidOperationException("Non-conflict error must not display the binding conflict card");
            }
            Console.WriteLine("PASS: binding conflict card guidance and History Manager shortcut verified.");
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
                    return CleanCopy;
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
                var state = CleanCopy;
                var reads = 0;
                var copy = new WorkingCopy(path, () => { reads++; return state; });
                if (copy.State() != CleanCopy || copy.State() != CleanCopy || reads != 1)
                    throw new InvalidOperationException("An unchanged saved file caused repeated checks");
                state = ChangedCopy;
                File.WriteAllText(path, "newer");
                File.SetLastWriteTimeUtc(path, modified.AddSeconds(1));
                if (copy.State() != ChangedCopy || copy.State() != ChangedCopy || reads != 2)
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
                    SelectBranch(filter, "review");
                    var preview = Named<Button>(pane, "preview");
                    PumpUntil(() => preview.Enabled);
                    var grid = Descendants(pane).OfType<DataGridView>().Single();
                    grid.CurrentCell = grid.Rows[2].Cells[1];
                    grid.ClearSelection();
                    grid.Rows[2].Selected = true;
                    var clock = System.Diagnostics.Stopwatch.StartNew();
                    for (var i = 0; i < 10; i++) panes.Show(window, path, load, open);
                    Application.DoEvents();
                    if (reads != 1 || frame.Visible || SelectedBranchValue(filter) != "review" ||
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
                    var expectedDefaultWidth = TaskPanes.DefaultSidebarWidthFor(window.Hwnd);
                    if (factory.Workspace.Width != expectedDefaultWidth || factory.Pane.Width != expectedDefaultWidth)
                        throw new InvalidOperationException("Default workspace and history sidebar widths must match to prevent horizontal document drift (left=" +
                            factory.Workspace.Width + ", right=" + factory.Pane.Width + ", expected=" + expectedDefaultWidth + ")");

                    // Simulate Word restoring the previous docking on window activation.
                    factory.Workspace.RestoreHostDock(2);
                    factory.Pane.RestoreHostDock(0);
                    panes.RestoreDocking(window.Hwnd);
                    if (factory.Workspace.DockPosition != 0 || factory.Workspace.DockPositionRestrict != 1 ||
                        factory.Pane.DockPosition != 2 || factory.Pane.DockPositionRestrict != 1 || factory.Creates != 2)
                        throw new InvalidOperationException("Changing windows did not restore both fixed sides");

                    // Live dock-side swap + TopTabsPane docking (DockPosition = 1 / Top).
                    var settingsFile = Path.Combine(ServiceClient.Root, "settings.json");
                    Directory.CreateDirectory(ServiceClient.Root);
                    try
                    {
                        File.WriteAllText(settingsFile,
                            "{\"panes\":{\"workspaceDock\":\"right\",\"historyDock\":\"left\",\"tabsPosition\":\"top\"}}");
                        SharedSettings.InvalidateCache();
                        panes.ApplyLayoutSettings();
                        panes.ShowTopTabs(window, top => { });
                        if (factory.Workspace.DockPosition != 2 || factory.Workspace.DockPositionRestrict != 1 ||
                            factory.Pane.DockPosition != 0 || factory.Pane.DockPositionRestrict != 1 ||
                            factory.TopTabs == null || factory.TopTabs.DockPosition != 1 || factory.TopTabs.DockPositionRestrict != 1 ||
                            factory.TopTabs.Height < 64 || !String.IsNullOrWhiteSpace(factory.LastTopTabsTitle))
                            throw new InvalidOperationException("Live dock swap or TopTabsPane top docking failed");
                    }
                    finally
                    {
                        if (File.Exists(settingsFile)) File.Delete(settingsFile);
                        SharedSettings.InvalidateCache();
                        panes.ApplyLayoutSettings();
                    }
                }
            }
        }

        private static void VerifyFlexiblePanesAndTopTabs(string output)
        {
            var settingsFile = Path.Combine(ServiceClient.Root, "settings.json");
            Directory.CreateDirectory(ServiceClient.Root);
            var layoutPatches = new List<Dictionary<string, object>>();
            SharedSettings.PersistPaneLayoutOverride = patch => layoutPatches.Add(patch);
            try
            {
                // 1. SettingsDialog General page layout pickers & BuildPatch
                var defaultSettings = DemoSettings();
                if (defaultSettings.TabsPosition != "top" || defaultSettings.HistoryOrder != "commits-first")
                    throw new InvalidOperationException("AppSettings defaults mismatch: expected tabsPosition=top and historyOrder=commits-first");
                var initial = DemoSettings();
                initial.WorkspaceDock = "right";
                initial.HistoryDock = "left";
                initial.HideSingleTopTab = true;
                using (var dlg = new SettingsDialog(initial, SettingsPage.General))
                {
                    dlg.Show();
                    Application.DoEvents();
                    var wsDock = Named<ComboBox>(dlg, "workspaceDock");
                    var histDock = Named<ComboBox>(dlg, "historyDock");
                    var tabsPos = Named<ComboBox>(dlg, "tabsPosition");
                    var hideSingle = Named<CheckBox>(dlg, "hideSingleTopTab");
                    if (wsDock.SelectedIndex != 1 || histDock.SelectedIndex != 1 || tabsPos.SelectedIndex != 0 ||
                        !hideSingle.Checked || !hideSingle.Enabled)
                        throw new InvalidOperationException("SettingsDialog did not select saved dock sides, tabsPosition, and hideSingleTopTab");
                    if (tabsPos.Items[0].ToString() != "窗口顶部横排（默认）" || tabsPos.Items[1].ToString() != "项目管理侧栏内")
                        throw new InvalidOperationException("tabsPosition default labels mismatch: " + tabsPos.Items[0] + " / " + tabsPos.Items[1]);

                    // Mouse wheel over focused/hovered settings dropdowns must scroll the page instead of flipping options.
                    dlg.ClientSize = new Size(dlg.ClientSize.Width, 430);
                    Application.DoEvents();
                    var generalPage = Named<Panel>(dlg, "settingsGeneral");
                    tabsPos.Focus();
                    Application.DoEvents();
                    SendMessage(tabsPos.Handle, 0x020A, (IntPtr)unchecked((int)((-240) << 16)), IntPtr.Zero);
                    Application.DoEvents();
                    if (tabsPos.SelectedIndex != 0)
                        throw new InvalidOperationException("Mouse wheel down accidentally changed tabsPosition selection");
                    if (generalPage.VerticalScroll.Visible && generalPage.VerticalScroll.Value <= 0)
                        throw new InvalidOperationException("Mouse wheel over dropdown did not forward scroll to settings page");
                    SendMessage(tabsPos.Handle, 0x020A, (IntPtr)(120 << 16), IntPtr.Zero);
                    Application.DoEvents();
                    if (tabsPos.SelectedIndex != 0)
                        throw new InvalidOperationException("Mouse wheel up accidentally changed tabsPosition selection");
                    var patch = dlg.BuildPatch();
                    var panesPatch = Json.Object(patch, "panes");
                    if (Json.String(panesPatch, "workspaceDock") != "right" ||
                        Json.String(panesPatch, "historyDock") != "left" ||
                        Json.String(panesPatch, "tabsPosition") != "top" ||
                        !Json.Bool(panesPatch, "hideSingleTopTab"))
                        throw new InvalidOperationException("SettingsDialog.BuildPatch did not serialize pane dock, tabsPosition & hideSingleTopTab fields");
                }

                // 2. WorkspacePane defaults (tabsPosition == "top" recent-closed mode), empty collapse, and sidebar-mode swap/split
                using (var host = new Form { ClientSize = new Size(340, 620), Opacity = 0, ShowInTaskbar = false })
                using (var wsPane = new WorkspacePane { Dock = DockStyle.Fill })
                {
                    host.Controls.Add(wsPane);
                    host.Show();
                    Application.DoEvents();
                    var split = Named<SplitContainer>(wsPane, "workspaceSectionSplit");
                    var newDocBtn = Named<Button>(wsPane, "newDocument");
                    var openFileBtn = Named<Button>(wsPane, "openFile");
                    var clearRecentBtn = Named<Button>(wsPane, "clearRecentClosed");
                    var outsideList = Descendants(wsPane).OfType<ListBox>().Single();
                    if (wsPane.SectionOrder != "files-first" || wsPane.FilesSplitPercent != 66 || !wsPane.TabsHidden)
                        throw new InvalidOperationException("WorkspacePane initial layout defaults mismatch");
                    if (!split.Panel2Collapsed || split.Panel1Collapsed)
                        throw new InvalidOperationException("WorkspacePane did not collapse bottom recent-closed panel when empty in top-tabs mode");

                    var recentTabs = new[]
                    {
                        new WorkspaceTab(new WorkspaceOpenDoc { Key = @"C:\稿件\打开中.docx", DisplayName = "打开中.docx", FullPath = @"C:\稿件\打开中.docx", Kind = WorkspaceDocKind.Normal }, false),
                        WorkspaceTab.Section(UiText.WorkspaceRecent),
                        new WorkspaceTab(@"C:\稿件\已关闭.docx", false),
                    };
                    var clearedRecent = 0;
                    var emptyCache = new Dictionary<string, WorkspaceListing>(StringComparer.OrdinalIgnoreCase);
                    var emptyExpanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    wsPane.Configure(@"C:\稿件", emptyExpanded, emptyCache, new WorkspaceHost
                    {
                        ReadFolder = p => new WorkspaceListing(),
                        ReadTabs = () => recentTabs,
                        ActiveFile = () => @"C:\稿件\打开中.docx",
                        ClearHistory = () =>
                        {
                            clearedRecent++;
                            recentTabs = new[] { recentTabs[0] };
                        }
                    }, null);
                    Application.DoEvents();
                    if (split.Panel1Collapsed || split.Panel2Collapsed)
                        throw new InvalidOperationException("WorkspacePane collapsed bottom recent-closed panel even though recent-closed items exist");
                    if (newDocBtn.Visible || openFileBtn.Visible || !clearRecentBtn.Visible)
                        throw new InvalidOperationException("WorkspacePane top-tabs mode did not hide newDoc/add and show clearRecentClosed");
                    if (outsideList.AccessibleName != UiText.WorkspaceRecent)
                        throw new InvalidOperationException("WorkspacePane top-tabs mode did not relabel bottom section to recent closed");
                    if (outsideList.Items.Count != 1 || !((WorkspaceTab)outsideList.Items[0]).History ||
                        ((WorkspaceTab)outsideList.Items[0]).Path != @"C:\稿件\已关闭.docx")
                        throw new InvalidOperationException("WorkspacePane top-tabs mode did not filter list to tab.History items");

                    clearRecentBtn.PerformClick();
                    Application.DoEvents();
                    if (clearedRecent != 1 || outsideList.Items.Count != 0 || clearRecentBtn.Visible || !split.Panel2Collapsed)
                        throw new InvalidOperationException("Clearing recent-closed items did not hide clearRecentClosed and collapse bottom panel");

                    File.WriteAllText(settingsFile,
                        "{\"panes\":{\"tabsPosition\":\"top\",\"workspaceOrder\":\"tabs-first\",\"workspaceSplit\":38}}");
                    SharedSettings.InvalidateCache();
                    wsPane.ApplyLayoutFromSettings(true);
                    if (!wsPane.TabsHidden || !split.Panel1Collapsed || split.Panel2Collapsed)
                        throw new InvalidOperationException("WorkspacePane did not collapse empty recent-closed panel when tabs-first and tabsPosition is top");

                    File.WriteAllText(settingsFile, "{\"panes\":{\"tabsPosition\":\"sidebar\"}}");
                    SharedSettings.InvalidateCache();
                    wsPane.ApplyLayoutFromSettings(true);
                    Application.DoEvents();
                    if (wsPane.TabsHidden || !newDocBtn.Visible || !openFileBtn.Visible || clearRecentBtn.Visible)
                        throw new InvalidOperationException("WorkspacePane sidebar mode did not restore newDoc/add buttons and hide clearRecentClosed");

                    wsPane.SwapSections();
                    Application.DoEvents();
                    if (wsPane.SectionOrder != "tabs-first" ||
                        layoutPatches.Count == 0 || (string)layoutPatches.Last()["workspaceOrder"] != "tabs-first")
                        throw new InvalidOperationException("WorkspacePane vertical header drag swap did not reorder sections and persist workspaceOrder");

                    wsPane.SetFilesSplitPercent(38, true);
                    if (wsPane.FilesSplitPercent != 38 || (int)layoutPatches.Last()["workspaceSplit"] != 38)
                        throw new InvalidOperationException("WorkspacePane splitter ratio did not clamp/persist workspaceSplit");

                    File.Delete(settingsFile);
                    SharedSettings.InvalidateCache();
                    wsPane.ApplyLayoutFromSettings(true);
                }

                // 3. HistoryPane section swapping (collapsed & expanded) + splitter ratio persistence
                using (var host = new Form { ClientSize = new Size(420, 640), Opacity = 0, ShowInTaskbar = false })
                using (var histPane = new HistoryPane { Dock = DockStyle.Fill })
                {
                    host.Controls.Add(histPane);
                    histPane.Bind(() => new HistoryPaneData
                    {
                        DocumentPath = @"C:\test\布局.docx",
                        HistoryPath = @"C:\test\布局.docx",
                        View = PaneView("当前分支  main"),
                        Load = b => CommitHistory.Empty,
                        WorkingState = () => CleanCopy,
                        LoadReviewItems = () => new List<DocumentReviewItem>
                        {
                            DocumentReviewItem.ForComment(new DocumentComment { Index = 1, Page = 1, Author = "审稿人", Text = "补充参考文献", ScopeStart = 4 })
                        }
                    }, (p, a, r1, r2) => { });
                    host.Show();
                    histPane.Reload();
                    Application.DoEvents();
                    if (histPane.SectionOrder != "commits-first" || !histPane.IsReviewExpanded)
                        throw new InvalidOperationException("HistoryPane did not start expanded in commits-first order");

                    histPane.SwapSections();
                    Application.DoEvents();
                    if (histPane.SectionOrder != "review-first" ||
                        (string)layoutPatches.Last()["historyOrder"] != "review-first")
                        throw new InvalidOperationException("HistoryPane vertical header drag swap did not switch to review-first and persist");

                    histPane.SwapSections();
                    Application.DoEvents();
                    if (histPane.SectionOrder != "commits-first" ||
                        (string)layoutPatches.Last()["historyOrder"] != "commits-first")
                        throw new InvalidOperationException("HistoryPane vertical header drag swap did not switch back to commits-first and persist");

                    histPane.SetReviewSplitPercent(52, true);
                    if (histPane.ReviewSplitPercent != 52 || (int)layoutPatches.Last()["historySplit"] != 52)
                        throw new InvalidOperationException("HistoryPane splitter ratio did not persist historySplit");
                }

                // 4. TopTabsPane rendering, tab click, close/unlock, drag-reorder, overflow scroll & context menu
                var topTabs = new List<WorkspaceTab>
                {
                    new WorkspaceTab(new WorkspaceOpenDoc { Key = @"C:\稿件\第一章.docx", DisplayName = "第一章.docx", FullPath = @"C:\稿件\第一章.docx", IsModified = true, Kind = WorkspaceDocKind.Normal }, false),
                    new WorkspaceTab(new WorkspaceOpenDoc { Key = @"C:\稿件\第二章-版本对比.docx", DisplayName = "第二章-版本对比.docx", FullPath = @"C:\稿件\第二章-版本对比.docx", EphemeralSession = true, Kind = WorkspaceDocKind.Compare }, true),
                    new WorkspaceTab(new WorkspaceOpenDoc { Key = @"C:\稿件\第三章.docx", DisplayName = "第三章.docx", FullPath = @"C:\稿件\第三章.docx", IsReadOnly = true, Kind = WorkspaceDocKind.Normal }, false),
                    WorkspaceTab.Section("最近关闭"),
                    new WorkspaceTab(@"C:\稿件\旧版附录.docx", false),
                };
                var activatedTab = "";
                var closedTab = "";
                var closedAfterTab = "";
                var unlockedTab = "";
                var detachedTab = "";
                var reattachedTab = "";
                var sideBySideTab = "";
                var newDocCount = 0;
                using (var topHost = new Form { ClientSize = new Size(760, 34), ShowInTaskbar = false })
                using (var bar = new TopTabsPane { Dock = DockStyle.Fill })
                {
                    topHost.Controls.Add(bar);
                    var wsHost = new WorkspaceHost
                    {
                        ReadTabs = () => topTabs.ToArray(),
                        ActiveFile = () => @"C:\稿件\第一章.docx",
                        OpenFile = (p, r) => activatedTab = p,
                        CloseFile = p => closedTab = p,
                        CloseAfterFiles = p => closedAfterTab = p,
                        ToggleLockTab = p => { unlockedTab = p; return false; },
                        DetachFile = p => detachedTab = p,
                        ReattachFile = p => reattachedTab = p,
                        SideBySideFile = p => sideBySideTab = p,
                        ReorderTab = (key, idx) => true,
                        NewDocument = () => newDocCount++,
                        PickDocument = () => { },
                        ClearHistory = () => { },
                    };
                    bar.Configure(@"C:\稿件", wsHost, null);
                    Render(topHost, Path.Combine(output, "top-tabs-bar.png"));
                    topHost.Show();
                    Application.DoEvents();
                    if (bar.OpenTabItems.Length != 3 || bar.ClosedTabItems.Length != 1 ||
                        bar.NewTabButtonBounds.IsEmpty ||
                        Descendants(bar).OfType<Button>().Any())
                        throw new InvalidOperationException("TopTabsPane should be a buttonless OfficeTab strip with an inline + icon");

                    PaneTheme.Override = PaneTheme.Dark;
                    try
                    {
                        bar.RefreshTheme();
                        Render(topHost, Path.Combine(output, "top-tabs-bar-dark.png"));
                    }
                    finally { PaneTheme.Override = PaneTheme.Light; bar.RefreshTheme(); }

                    var cancel = new System.ComponentModel.CancelEventArgs();
                    var menu = bar.TabMenuFor(bar.OpenTabItems[0], cancel);
                    if (cancel.Cancel ||
                        menu.Items.Cast<ToolStripItem>().All(i => i.Name != "saveTab") ||
                        menu.Items.Cast<ToolStripItem>().All(i => i.Name != "lockTab") ||
                        menu.Items.Cast<ToolStripItem>().All(i => i.Name != "detachTab") ||
                        menu.Items.Cast<ToolStripItem>().All(i => i.Name != "sideBySideTab") ||
                        menu.Items.Cast<ToolStripItem>().All(i => i.Name != "closeTab") ||
                        menu.Items.Cast<ToolStripItem>().Any(i => i.Name == "closeOtherTabs" || i.Name == "closeRightTabs" || i.Name == "closeBelowTabs" || i.Name == "closeAllTabs") ||
                        menu.Items.Cast<ToolStripItem>().All(i => i.Name != "newDocMenu") ||
                        menu.Items.Cast<ToolStripItem>().All(i => i.Name != "openFileMenu") ||
                        menu.Items.Cast<ToolStripItem>().All(i => i.Name != "reopenLastClosed") ||
                        menu.Items.Cast<ToolStripItem>().All(i => i.Name != "recentSubmenu"))
                        throw new InvalidOperationException("TopTabsPane context menu mismatch (missing expected items or retained redundant close items)");
                    var recentMenu = (ToolStripMenuItem)menu.Items.Cast<ToolStripItem>().First(i => i.Name == "recentSubmenu");
                    if (recentMenu.DropDown.ShowItemToolTips || recentMenu.DropDownItems.Cast<ToolStripItem>().Any(i => !String.IsNullOrEmpty(i.ToolTipText)))
                        throw new InvalidOperationException("TopTabsPane recentSubmenu should not attach native full-path ToolTipText");
                    if (WorkspaceTab.ShortLocation(@"F:\005OneDrive\OneDrive - cumt.edu.cn\桌面\论文独创性声明-1 - 副本 - 副本.docx") != "桌面" ||
                        WorkspaceTab.ShortLocation(@"F:\稿件\2026-12\模板.docx") != @"稿件\2026-12" ||
                        WorkspaceTab.ShortLocation(@"D:\Research\Papers\2026-12\模板.docx") != @"…\Papers\2026-12" ||
                        WorkspaceTab.ShortLocation(@"F:\桌面\foo.docx") != "桌面" ||
                        !String.IsNullOrEmpty(WorkspaceTab.ShortLocation("https://example.com/a/b.docx")) ||
                        !String.IsNullOrEmpty(WorkspaceTab.ShortLocation("doc.docx")))
                        throw new InvalidOperationException("WorkspaceTab.ShortLocation returned unexpected shortened directory");
                    if (WorkspaceTab.ParentFolder(@"F:\005OneDrive\OneDrive - cumt.edu.cn\桌面\论文独创性声明-1 - 副本 - 副本.docx") != "桌面" ||
                        WorkspaceTab.ParentFolder(@"F:\稿件\2026-12\模板.docx") != "2026-12" ||
                        WorkspaceTab.ParentFolder(@"C:\foo.docx") != @"C:\" ||
                        !String.IsNullOrEmpty(WorkspaceTab.ParentFolder("https://example.com/a/b.docx")) ||
                        !String.IsNullOrEmpty(WorkspaceTab.ParentFolder("doc.docx")))
                        throw new InvalidOperationException("WorkspaceTab.ParentFolder returned unexpected parent directory");
                    var barTips = (ToolTip)typeof(TopTabsPane).GetField("tips", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(bar);
                    if (!barTips.OwnerDraw || barTips.UseFading)
                        throw new InvalidOperationException("TopTabsPane ToolTip should use themed owner draw without fading");

                    menu.Items.Cast<ToolStripItem>().First(i => i.Name == "detachTab").PerformClick();
                    menu.Items.Cast<ToolStripItem>().First(i => i.Name == "sideBySideTab").PerformClick();
                    Application.DoEvents();
                    if (detachedTab != @"C:\稿件\第一章.docx" || sideBySideTab != @"C:\稿件\第一章.docx")
                        throw new InvalidOperationException("TopTabsPane detach/side-by-side callbacks did not fire for clicked tab");

                    var detachedModel = new WorkspaceTab(new WorkspaceOpenDoc { Key = @"C:\稿件\第三章.docx", DisplayName = "第三章.docx", FullPath = @"C:\稿件\第三章.docx", IsDetached = true }, false);
                    if (detachedModel.Badges().All(b => b.Text != UiText.WorkspaceBadgeDetached))
                        throw new InvalidOperationException("Detached tab missing detached badge");
                    var detachedCancel = new System.ComponentModel.CancelEventArgs();
                    var detachedMenu = bar.TabMenuFor(detachedModel, detachedCancel);
                    if (detachedCancel.Cancel || detachedMenu.Items.Cast<ToolStripItem>().All(i => i.Name != "reattachTab"))
                        throw new InvalidOperationException("TopTabsPane detached tab context menu missing reattachTab");
                    detachedMenu.Items.Cast<ToolStripItem>().First(i => i.Name == "reattachTab").PerformClick();
                    Application.DoEvents();
                    if (reattachedTab != @"C:\稿件\第三章.docx")
                        throw new InvalidOperationException("TopTabsPane reattachTab callback did not fire");

                    var windowState = new WorkspaceWindows();
                    var dummyHwnd = topHost.Handle.ToInt32();
                    windowState.Detach(dummyHwnd);
                    if (!windowState.IsDetached(dummyHwnd))
                        throw new InvalidOperationException("WorkspaceWindows.Detach did not record live window handle");
                    windowState.Reattach(dummyHwnd);
                    if (windowState.IsDetached(dummyHwnd))
                        throw new InvalidOperationException("WorkspaceWindows.Reattach did not clear window handle");

                    var emptyCancel = new System.ComponentModel.CancelEventArgs();
                    var emptyMenu = bar.TabMenuFor(null, emptyCancel);
                    if (emptyCancel.Cancel ||
                        emptyMenu.Items.Cast<ToolStripItem>().All(i => i.Name != "newDocMenu") ||
                        emptyMenu.Items.Cast<ToolStripItem>().All(i => i.Name != "reopenLastClosed") ||
                        emptyMenu.Items.Cast<ToolStripItem>().All(i => i.Name != "recentSubmenu"))
                        throw new InvalidOperationException("TopTabsPane blank-area context menu missing new/reopen/recent actions");

                    // Single-click on inline '+' icon immediately creates a new document.
                    var plusRect = bar.NewTabButtonBounds;
                    bar.SimulateSingleClickAt(new Point(plusRect.Left + plusRect.Width / 2, plusRect.Top + plusRect.Height / 2));
                    Application.DoEvents();
                    if (newDocCount != 1)
                        throw new InvalidOperationException("Single-clicking inline + icon on TopTabsPane did not trigger NewDocument");

                    // Single-click on an inactive tab switches documents immediately (no double-click required).
                    var secondBounds = bar.TabBounds(1);
                    var secondBody = new Point(secondBounds.Left + 24, secondBounds.Top + secondBounds.Height / 2);
                    bar.SimulateSingleClickAt(secondBody);
                    Application.DoEvents();
                    if (activatedTab != @"C:\稿件\第二章-版本对比.docx")
                        throw new InvalidOperationException("Single-clicking an inactive tab in TopTabsPane did not switch documents");
                    activatedTab = "";

                    // Narrow host triggers borderless horizontal overflow scroll arrows
                    topHost.ClientSize = new Size(320, 34);
                    topHost.Show();
                    Application.DoEvents();
                    if (!bar.HasOverflow || bar.MaxScrollOffset <= 0)
                        throw new InvalidOperationException("TopTabsPane did not detect horizontal overflow when narrow");
                    bar.ScrollBy(100);
                    if (bar.ScrollOffset <= 0 || activatedTab.Length != 0 || closedTab.Length != 0 || unlockedTab.Length != 0)
                        throw new InvalidOperationException("TopTabsPane ScrollBy did not advance horizontal scroll offset");
                }

                // 5. WordTopTabBarHost native _WwF / _WwB child injection, WM_WINDOWPOSCHANGING offset & clean restore
                using (var opusMock = new Form { ClientSize = new Size(640, 420), Opacity = 0, ShowInTaskbar = false })
                using (var frameMock = new Panel { Bounds = new Rectangle(0, 0, 640, 400) })
                using (var viewMock = new TextBox { Multiline = true, BorderStyle = BorderStyle.None, Bounds = new Rectangle(0, 0, 640, 400) })
                {
                    frameMock.Controls.Add(viewMock);
                    opusMock.Controls.Add(frameMock);
                    opusMock.Show();
                    Application.DoEvents();

                    var frameClass = WordTopTabBarHost.WindowClassOf(frameMock.Handle);
                    var viewClass = WordTopTabBarHost.WindowClassOf(viewMock.Handle);
                    if (String.IsNullOrEmpty(frameClass) || String.IsNullOrEmpty(viewClass) ||
                        String.Equals(frameClass, viewClass, StringComparison.Ordinal))
                        throw new InvalidOperationException("Mock frame and view Win32 classes must be distinct");

                    using (var barHost = new WordTopTabBarHost(opusMock.Handle, frameClass, viewClass))
                    {
                        barHost.Show();
                        Application.DoEvents();
                        var expectedBarH = barHost.BarHeight;
                        if (!barHost.IsVisible || barHost.Control.Width != 640 || barHost.Control.Height != expectedBarH ||
                            viewMock.Top != expectedBarH || viewMock.Height != 400 - expectedBarH)
                            throw new InvalidOperationException("WordTopTabBarHost did not attach inside frame and offset view");

                        // Simulate Word attempting to reset _WwB back to y = 0 on layout/resize.
                        viewMock.SetBounds(0, 0, 640, 400);
                        Application.DoEvents();
                        if (viewMock.Top != expectedBarH || viewMock.Height != 400 - expectedBarH)
                            throw new InvalidOperationException("WordTopTabBarHost WwbHook did not intercept WM_WINDOWPOSCHANGING");

                        // Single-tab auto-hide (hideSingleTopTab): collapses view to y=0 with 1 tab, expands with 2 tabs.
                        var dynamicTabs = new List<WorkspaceTab> { topTabs[0] };
                        barHost.Control.Configure(@"C:\稿件", new WorkspaceHost
                        {
                            ReadTabs = () => dynamicTabs.ToArray(),
                            ActiveFile = () => @"C:\稿件\第一章.docx"
                        }, null);
                        File.WriteAllText(settingsFile, "{\"panes\":{\"tabsPosition\":\"top\",\"hideSingleTopTab\":true}}");
                        SharedSettings.InvalidateCache();
                        barHost.ApplyLayout();
                        Application.DoEvents();
                        if (!barHost.IsVisible || !barHost.IsBarCollapsed || viewMock.Top != 0 || viewMock.Height != 400)
                            throw new InvalidOperationException("WordTopTabBarHost did not auto-hide for 1 open tab when hideSingleTopTab is enabled");

                        dynamicTabs.Add(topTabs[2]);
                        barHost.Control.RefreshExternal();
                        Application.DoEvents();
                        if (barHost.IsBarCollapsed || viewMock.Top != expectedBarH || viewMock.Height != 400 - expectedBarH)
                            throw new InvalidOperationException("WordTopTabBarHost did not auto-expand when a 2nd document opened");
                        File.Delete(settingsFile);
                        SharedSettings.InvalidateCache();

                        barHost.Hide();
                        Application.DoEvents();
                        if (barHost.IsVisible || viewMock.Top != 0 || viewMock.Height != 400)
                            throw new InvalidOperationException("WordTopTabBarHost.Hide did not restore view back to (0, 0, w, h)");
                    }

                    // 6. Early TopTabsPane preload: reserves bar height & offsets view BEFORE WorkspaceHost / sidebars exist,
                    //    never overwrites a real host once bound, and cleanly hands ownership to TaskPanes.AdoptTopTabHost.
                    using (var factoryHost = new Form { Opacity = 0, ShowInTaskbar = false })
                    {
                        var testFactory = new PaneTestFactory(factoryHost);
                        using (var adoptPanes = new TaskPanes(testFactory))
                        {
                            var preloadedHost = new WordTopTabBarHost(opusMock.Handle, frameClass, viewClass);
                            var attached = preloadedHost.Preload(@"C:\稿件\预加载.docx", "预加载.docx");
                            Application.DoEvents();
                            var barH = preloadedHost.BarHeight;
                            if (!attached || !preloadedHost.IsAttached || !preloadedHost.IsVisible ||
                                preloadedHost.Control.OpenTabItems.Length != 1 ||
                                preloadedHost.Control.OpenTabItems[0].DisplayName != "预加载.docx" ||
                                viewMock.Top != barH || viewMock.Height != 400 - barH)
                                throw new InvalidOperationException("WordTopTabBarHost.Preload did not reserve top bar height and offset view early");

                            // Calling SeedInitialActiveTab again or after Configure must not overwrite existing tabs.
                            preloadedHost.Control.SeedInitialActiveTab(@"C:\稿件\不应覆盖.docx", "不应覆盖.docx");
                            if (preloadedHost.Control.OpenTabItems[0].DisplayName != "预加载.docx")
                                throw new InvalidOperationException("SeedInitialActiveTab overwrote an already seeded tab");

                            if (!adoptPanes.AdoptTopTabHost(opusMock.Handle.ToInt32(), preloadedHost) ||
                                !adoptPanes.IsTopTabsOpen(opusMock.Handle.ToInt32()))
                                throw new InvalidOperationException("TaskPanes.AdoptTopTabHost did not adopt preloaded top tab bar host");

                            // Adopting a duplicate host for the same hwnd must fail safely and dispose the duplicate.
                            var dupHost = new WordTopTabBarHost(opusMock.Handle, frameClass, viewClass);
                            if (adoptPanes.AdoptTopTabHost(opusMock.Handle.ToInt32(), dupHost) || !dupHost.Control.IsDisposed)
                                throw new InvalidOperationException("TaskPanes.AdoptTopTabHost did not reject and dispose duplicate host");

                            // Binding full WorkspaceHost later replaces placeholder tabs cleanly with zero vertical shift.
                            adoptPanes.ShowTopTabs(new PaneTestWindow { Hwnd = opusMock.Handle.ToInt32() }, bar =>
                            {
                                bar.Configure(@"C:\稿件", new WorkspaceHost
                                {
                                    ReadTabs = () => new[] { WorkspaceTab.Placeholder(@"C:\稿件\预加载.docx", "预加载.docx") },
                                    ActiveFile = () => @"C:\稿件\预加载.docx"
                                }, @"C:\稿件\预加载.docx");
                            }, deferReveal: true);
                            Application.DoEvents();
                            if (viewMock.Top != barH || viewMock.Height != 400 - barH ||
                                preloadedHost.Control.OpenTabItems.Length != 1)
                                throw new InvalidOperationException("Binding WorkspaceHost after Preload shifted the document vertically");
                        }
                    }

                    // Placeholder tab respects hideSingleTopTab (collapses height when 1 tab & enabled).
                    using (var autoHideHost = new WordTopTabBarHost(opusMock.Handle, frameClass, viewClass))
                    {
                        File.WriteAllText(settingsFile, "{\"panes\":{\"tabsPosition\":\"top\",\"hideSingleTopTab\":true}}");
                        SharedSettings.InvalidateCache();
                        autoHideHost.Preload(@"C:\稿件\单标签.docx", "单标签.docx");
                        Application.DoEvents();
                        if (!autoHideHost.IsBarCollapsed || viewMock.Top != 0 || viewMock.Height != 400)
                            throw new InvalidOperationException("Preload did not collapse single tab when hideSingleTopTab is enabled");
                        File.Delete(settingsFile);
                        SharedSettings.InvalidateCache();
                    }
                }
                Console.WriteLine("PASS: configurable left/right pane docking, vertical section reordering, splitter ratio persistence, and TopTabsPane.");
            }
            finally
            {
                SharedSettings.PersistPaneLayoutOverride = null;
                if (File.Exists(settingsFile)) File.Delete(settingsFile);
            }
        }

        private static void VerifyEmbeddedLiveDiff()
        {
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var timerField = typeof(HistoryPane).GetField("liveDiffTimer", flags);
            var hintsField = typeof(HistoryPane).GetField("hints", flags);
            if (timerField == null || hintsField == null)
                throw new InvalidOperationException("HistoryPane missing liveDiffTimer or hints field");

            // 1. First commit (!HasHead) defaults collapsed with glance (or subtitle fallback) preview and click-to-expand.
            using (var host = new Form { ClientSize = new Size(420, 680), Opacity = 0, ShowInTaskbar = false })
            using (var pane = new HistoryPane { Dock = DockStyle.Fill })
            {
                var loadCalls = 0;
                var summary = new DiffSummary
                {
                    HasHead = false,
                    Unchanged = false,
                    Glance = "初稿 12 段",
                    Subtitle = "建议标题：初稿"
                };
                host.Controls.Add(pane);
                pane.Bind(() => new HistoryPaneData
                {
                    DocumentPath = @"C:\test\首稿.docx",
                    HistoryPath = @"C:\test\首稿.docx",
                    Head = null,
                    View = PaneView("当前分支  main", filter: "[ { 'value': '', 'label': '全部分支' } ]"),
                    Load = b => CommitHistory.Empty,
                    WorkingState = () => NoCommitCopy,
                    LoadReviewItems = () => new List<DocumentReviewItem>(),
                    ProbeLiveDiff = () => new LiveDiffProbe { Available = true, Saved = true, HeavyForAutoXml = false, Signature = "first-1" },
                    LoadWorkingDiffAsync = allowHeavy => { loadCalls++; return System.Threading.Tasks.Task.FromResult(summary); }
                }, (p, a, r1, r2) => { });
                host.Show();
                pane.Reload();
                PumpUntil(() => loadCalls == 1 && pane.IsChangesVisible &&
                    pane.ChangesTitleText == UiText.Format(UiText.PaneChangesTitleDetail, "初稿 12 段"));
                if (pane.IsChangesExpanded || pane.IsChangesHeavyHintVisible || pane.IsChangesHintVisible)
                    throw new InvalidOperationException("First-commit embedded changes section should default collapsed without visible hint banner");
                var collapsedHints = (ToolTip)hintsField.GetValue(pane);
                var collapsedTitle = Named<Label>(pane, "changesTitle");
                if (!collapsedHints.GetToolTip(collapsedTitle).Contains(UiText.PaneChangesManualHint))
                    throw new InvalidOperationException("Collapsed light-doc changes header tooltip did not note manual refresh hint");

                // Click header to expand preview.
                var titleLabel = Named<Label>(pane, "changesTitle");
                typeof(Control).GetMethod("OnClick", flags).Invoke(titleLabel, new object[] { EventArgs.Empty });
                Application.DoEvents();
                if (!pane.IsChangesExpanded)
                    throw new InvalidOperationException("Clicking collapsed first-commit changes header did not expand preview");

                // Subtitle fallback when Glance is empty.
                summary = new DiffSummary
                {
                    HasHead = false,
                    Unchanged = false,
                    Glance = "",
                    Subtitle = "建议标题：仅副标题"
                };
                var subtitleRefresh = pane.RefreshWorkingDiffNowAsync(true, true);
                PumpUntil(() => subtitleRefresh.IsCompleted && loadCalls == 2 &&
                    pane.ChangesTitleText == UiText.Format(UiText.PaneChangesTitleDetail, "建议标题：仅副标题"));
            }

            // 2. Clean (Unchanged) defaults collapsed with clean text.
            using (var host = new Form { ClientSize = new Size(420, 680), Opacity = 0, ShowInTaskbar = false })
            using (var pane = new HistoryPane { Dock = DockStyle.Fill })
            {
                var loadCalls = 0;
                host.Controls.Add(pane);
                pane.Bind(() => new HistoryPaneData
                {
                    DocumentPath = @"C:\test\干净稿.docx",
                    HistoryPath = @"C:\test\干净稿.docx",
                    Head = new string('a', 40),
                    View = PaneView("当前分支  main"),
                    Load = b => CommitHistory.Empty,
                    WorkingState = () => CleanCopy,
                    LoadReviewItems = () => new List<DocumentReviewItem>(),
                    ProbeLiveDiff = () => new LiveDiffProbe { Available = true, Saved = true, HeavyForAutoXml = false, Signature = "clean-1" },
                    LoadWorkingDiffAsync = allowHeavy =>
                    {
                        loadCalls++;
                        return System.Threading.Tasks.Task.FromResult(new DiffSummary { HasHead = true, Unchanged = true });
                    }
                }, (p, a, r1, r2) => { });
                host.Show();
                pane.Reload();
                PumpUntil(() => loadCalls == 1 && pane.IsChangesVisible &&
                    pane.ChangesTitleText == UiText.Format(UiText.PaneChangesTitleDetail, UiText.PaneChangesClean));
                if (pane.IsChangesExpanded || pane.IsChangesHeavyHintVisible || pane.IsChangesHintVisible)
                    throw new InvalidOperationException("Clean embedded changes section should default collapsed without visible hint banner");
                var cleanHints = (ToolTip)hintsField.GetValue(pane);
                if (!cleanHints.GetToolTip(Named<Label>(pane, "changesTitle")).Contains(UiText.PaneChangesManualHint))
                    throw new InvalidOperationException("Collapsed clean changes header tooltip did not note manual refresh hint");
            }

            // 3. Modified (HasHead && !Unchanged) expands with compact diff cards and invokes NavigateDiffBlock on jump.
            // 5. Debounced auto-refresh skips duplicate ProbeLiveDiff.Signature.
            using (var host = new Form { ClientSize = new Size(420, 680), Opacity = 0, ShowInTaskbar = false })
            using (var pane = new HistoryPane { Dock = DockStyle.Fill })
            {
                var loadCalls = 0;
                var returnNull = false;
                var probe = new LiveDiffProbe { Available = true, Saved = false, HeavyForAutoXml = false, Signature = "sig-1" };
                DiffBlock jumpedBlock = null;
                var jumpedIndex = -1;
                var modifiedSummary = new DiffSummary
                {
                    HasHead = true,
                    Unchanged = false,
                    Glance = "修改 1 段",
                    Blocks = new[]
                    {
                        new DiffBlock
                        {
                            Kind = "modified",
                            Section = "1 绪论",
                            Anchor = "anchor-intro-2",
                            Spans = new[]
                            {
                                new DiffSpan { Op = "del", Text = "旧句" },
                                new DiffSpan { Op = "ins", Text = "新句" }
                            }
                        }
                    }
                };
                host.Controls.Add(pane);
                pane.Bind(() => new HistoryPaneData
                {
                    DocumentPath = @"C:\test\修改稿.docx",
                    HistoryPath = @"C:\test\修改稿.docx",
                    Head = new string('a', 40),
                    View = PaneView("当前分支  main"),
                    Load = b => CommitHistory.Empty,
                    WorkingState = () => ChangedCopy,
                    LoadReviewItems = () => new List<DocumentReviewItem>(),
                    ProbeLiveDiff = () => probe,
                    LoadWorkingDiffAsync = allowHeavy =>
                    {
                        loadCalls++;
                        return System.Threading.Tasks.Task.FromResult(returnNull ? null : modifiedSummary);
                    },
                    NavigateDiffBlock = (block, index) =>
                    {
                        jumpedBlock = block;
                        jumpedIndex = index;
                        return DiffJumpResult.Success("已定位到修改处");
                    }
                }, (p, a, r1, r2) => { });
                host.Show();
                pane.Reload();
                PumpUntil(() => loadCalls == 1 && pane.IsChangesExpanded && pane.ChangesView.TotalBlockCount == 1);
                if (pane.ChangesTitleText != UiText.Format(UiText.PaneChangesTitleDetail, "修改 1 段"))
                    throw new InvalidOperationException("Modified embedded changes title mismatch: " + pane.ChangesTitleText);
                if (pane.IsChangesHeavy || pane.IsChangesManualOnly || pane.IsChangesHintVisible || pane.ChangesHintText != "")
                    throw new InvalidOperationException("Live-polling light doc should hide refresh-only hint banner");
                if (!pane.ChangesView.ActivateBlockAtIndex(0) || jumpedBlock == null || jumpedBlock.Anchor != "anchor-intro-2" || jumpedIndex != 1)
                    throw new InvalidOperationException("Clicking compact embedded diff card did not invoke NavigateDiffBlock (jumpedIndex=" + jumpedIndex + ")");
                var feedback = Named<Label>(pane, "changesFeedback");
                if (!feedback.Visible || feedback.Text != "已定位到修改处")
                    throw new InvalidOperationException("Embedded diff jump feedback was not shown");

                var timer = (Timer)timerField.GetValue(pane);
                if (timer.Interval != 2500)
                    throw new InvalidOperationException("Live diff debounce timer interval should be 2500ms, got " + timer.Interval);

                // Same signature must not arm debounce timer or reload.
                pane.PollLiveDiffNow();
                if (timer.Enabled || loadCalls != 1)
                    throw new InvalidOperationException("Duplicate ProbeLiveDiff.Signature armed debounce timer or triggered reload");
                var skipRefresh = pane.RefreshWorkingDiffNowAsync(false, true);
                PumpUntil(() => skipRefresh.IsCompleted);
                if (loadCalls != 1)
                    throw new InvalidOperationException("Non-manual RefreshWorkingDiffNowAsync did not skip duplicate signature");

                // Changed signature arms debounce timer without immediate reload; reverting stops timer.
                probe = new LiveDiffProbe { Available = true, Saved = false, HeavyForAutoXml = false, Signature = "sig-2" };
                pane.PollLiveDiffNow();
                if (!timer.Enabled || loadCalls != 1)
                    throw new InvalidOperationException("Changed ProbeLiveDiff.Signature did not arm debounce timer");
                probe = new LiveDiffProbe { Available = true, Saved = false, HeavyForAutoXml = false, Signature = "sig-1" };
                pane.PollLiveDiffNow();
                if (timer.Enabled || loadCalls != 1)
                    throw new InvalidOperationException("Reverting ProbeLiveDiff.Signature did not stop debounce timer");

                // Manual refresh bypasses signature dedup and records new signature.
                probe = new LiveDiffProbe { Available = true, Saved = false, HeavyForAutoXml = false, Signature = "sig-2" };
                var manualRefresh = pane.RefreshWorkingDiffNowAsync(true, true);
                PumpUntil(() => manualRefresh.IsCompleted && loadCalls == 2);

                // Transitioning Saved false -> true triggers immediate refresh without waiting for timer.
                probe = new LiveDiffProbe { Available = true, Saved = true, HeavyForAutoXml = false, Signature = "sig-2" };
                pane.PollLiveDiffNow();
                PumpUntil(() => loadCalls == 3 && !timer.Enabled);

                // Manual refresh clears jump feedback immediately even when refresh returns null.
                if (!pane.ChangesView.ActivateBlockAtIndex(0) || !feedback.Visible)
                    throw new InvalidOperationException("Expected jump feedback before testing manual refresh clear");
                returnNull = true;
                Named<Button>(pane, "changesRefresh").PerformClick();
                PumpUntil(() => loadCalls == 4);
                if (feedback.Visible || feedback.Text.Length != 0)
                    throw new InvalidOperationException("Manual refresh did not clear changesFeedback when refresh returned null");
            }

            // 4. Heavy doc (HeavyForAutoXml && !Saved and HeavyForAutoXml && Saved) shows heavy hint without auto-polling.
            using (var host = new Form { ClientSize = new Size(420, 680), Opacity = 0, ShowInTaskbar = false })
            using (var pane = new HistoryPane { Dock = DockStyle.Fill })
            {
                var loadCalls = 0;
                var allowHeavyArgs = new List<bool>();
                var probe = new LiveDiffProbe { Available = true, Saved = false, HeavyForAutoXml = true, Signature = "heavy-1" };
                host.Controls.Add(pane);
                pane.Bind(() => new HistoryPaneData
                {
                    DocumentPath = @"C:\test\超长图文稿.docx",
                    HistoryPath = @"C:\test\超长图文稿.docx",
                    Head = new string('a', 40),
                    View = PaneView("当前分支  main"),
                    Load = b => CommitHistory.Empty,
                    WorkingState = () => ChangedCopy,
                    LoadReviewItems = () => new List<DocumentReviewItem>(),
                    ProbeLiveDiff = () => probe,
                    LoadWorkingDiffAsync = allowHeavy =>
                    {
                        loadCalls++;
                        allowHeavyArgs.Add(allowHeavy);
                        return System.Threading.Tasks.Task.FromResult(new DiffSummary { HasHead = true, Unchanged = false, Glance = "手动刷新 1 段" });
                    }
                }, (p, a, r1, r2) => { });
                host.Show();
                pane.Reload();
                Application.DoEvents();
                var heavyTimer = (Timer)timerField.GetValue(pane);
                var heavyHints = (ToolTip)hintsField.GetValue(pane);
                if (loadCalls != 0 || !pane.IsChangesHeavy || !pane.IsChangesHeavyHintVisible || !pane.IsChangesHintVisible ||
                    pane.IsChangesManualOnly || pane.ChangesHintText != UiText.PaneChangesHeavyHint || heavyTimer.Enabled ||
                    Named<Label>(pane, "changesHeavyHint").Text != UiText.PaneChangesHeavyHint ||
                    !heavyHints.GetToolTip(Named<Label>(pane, "changesTitle")).Contains(UiText.PaneChangesHeavyHint))
                    throw new InvalidOperationException("Heavy unsaved document did not show heavy hint, tooltip, and skip auto snapshot");
                pane.PollLiveDiffNow();
                Application.DoEvents();
                if (loadCalls != 0 || heavyTimer.Enabled)
                    throw new InvalidOperationException("Polling a heavy unsaved document scheduled or ran an automatic snapshot");

                // Manual refresh button explicitly passes allowHeavyUnsaved = true.
                Named<Button>(pane, "changesRefresh").PerformClick();
                PumpUntil(() => loadCalls == 1 && allowHeavyArgs.Count == 1 && allowHeavyArgs[0]);

                // Heavy saved doc keeps heavy hint visible and does not arm liveDiffTimer on edits.
                probe = new LiveDiffProbe { Available = true, Saved = true, HeavyForAutoXml = true, Signature = "heavy-saved-1" };
                pane.PollLiveDiffNow();
                PumpUntil(() => loadCalls == 2);
                probe = new LiveDiffProbe { Available = true, Saved = true, HeavyForAutoXml = true, Signature = "heavy-saved-2" };
                pane.PollLiveDiffNow();
                Application.DoEvents();
                if (!pane.IsChangesHeavy || !pane.IsChangesHeavyHintVisible || !pane.IsChangesHintVisible ||
                    pane.ChangesHintText != UiText.PaneChangesHeavyHint || heavyTimer.Enabled || loadCalls != 2)
                    throw new InvalidOperationException("Heavy saved document hid heavy hint or armed auto-polling timer");
            }

            // 5. Unavailable probe (Available == false and ProbeLiveDiff == null) shows manual-only hint without auto-polling.
            foreach (var nullProbeDelegate in new[] { false, true })
            {
                using (var host = new Form { ClientSize = new Size(420, 680), Opacity = 0, ShowInTaskbar = false })
                using (var pane = new HistoryPane { Dock = DockStyle.Fill })
                {
                    var loadCalls = 0;
                    host.Controls.Add(pane);
                    Func<LiveDiffProbe> probeFunc = nullProbeDelegate
                        ? (Func<LiveDiffProbe>)null
                        : () => new LiveDiffProbe { Available = false, Saved = true, HeavyForAutoXml = false, Signature = "na-1" };
                    pane.Bind(() => new HistoryPaneData
                    {
                        DocumentPath = @"C:\test\手动刷新稿.docx",
                        HistoryPath = @"C:\test\手动刷新稿.docx",
                        Head = new string('a', 40),
                        View = PaneView("当前分支  main"),
                        Load = b => CommitHistory.Empty,
                        WorkingState = () => ChangedCopy,
                        LoadReviewItems = () => new List<DocumentReviewItem>(),
                        ProbeLiveDiff = probeFunc,
                        LoadWorkingDiffAsync = allowHeavy =>
                        {
                            loadCalls++;
                            return System.Threading.Tasks.Task.FromResult(new DiffSummary { HasHead = true, Unchanged = false, Glance = "手动 1 段" });
                        }
                    }, (p, a, r1, r2) => { });
                    host.Show();
                    pane.Reload();
                    PumpUntil(() => loadCalls == 1 && pane.IsChangesExpanded);
                    var manualTimer = (Timer)timerField.GetValue(pane);
                    var manualHints = (ToolTip)hintsField.GetValue(pane);
                    if (!pane.IsChangesManualOnly || pane.IsChangesHeavy || pane.IsChangesHeavyHintVisible ||
                        !pane.IsChangesHintVisible || pane.ChangesHintText != UiText.PaneChangesManualHint ||
                        manualTimer.Enabled || !manualHints.GetToolTip(Named<Label>(pane, "changesTitle")).Contains(UiText.PaneChangesManualHint))
                        throw new InvalidOperationException("Unavailable probe (null=" + nullProbeDelegate + ") did not show manual-only hint and disable polling");
                }
            }

            VerifyCompactDiffTruncation();
            Console.WriteLine("PASS: embedded live diff (first-commit collapsed, clean collapsed, modified jump, refresh-only hints, signature dedup, compact truncation).");
        }

        private static bool HasLoneSurrogate(string text)
        {
            if (String.IsNullOrEmpty(text)) return false;
            for (var i = 0; i < text.Length; i++)
            {
                if (Char.IsHighSurrogate(text[i]))
                {
                    if (i + 1 >= text.Length || !Char.IsLowSurrogate(text[i + 1])) return true;
                    i++;
                }
                else if (Char.IsLowSurrogate(text[i]))
                {
                    return true;
                }
            }
            return false;
        }

        private static void VerifyCompactDiffTruncation()
        {
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var ensureLayout = typeof(DiffBlocksView).GetMethod("EnsureLayout", flags);
            var cardsField = typeof(DiffBlocksView).GetField("cards", flags);
            if (ensureLayout == null || cardsField == null)
                throw new InvalidOperationException("DiffBlocksView missing EnsureLayout or cards field");

            var emojiRepeat = String.Concat(Enumerable.Repeat("😀𝐀测试", 40));
            var narrowRepeat = String.Concat(Enumerable.Repeat("ii11", 70));
            var testBlocks = new[]
            {
                new DiffBlock
                {
                    Kind = "modified",
                    Anchor = "surrogate-1",
                    Spans = new[]
                    {
                        new DiffSpan { Op = "eq", Text = emojiRepeat },
                        new DiffSpan { Op = "del", Text = "😀𝐀" },
                        new DiffSpan { Op = "ins", Text = "😀𝐀尾端关键词" }
                    }
                },
                new DiffBlock
                {
                    Kind = "modified",
                    Anchor = "narrow-1",
                    Spans = new[]
                    {
                        new DiffSpan { Op = "eq", Text = narrowRepeat },
                        new DiffSpan { Op = "ins", Text = "ii" },
                        new DiffSpan { Op = "del", Text = "1" }
                    }
                },
                new DiffBlock
                {
                    Kind = "modified",
                    Anchor = "narrow-tail-short",
                    Spans = new[]
                    {
                        new DiffSpan { Op = "eq", Text = narrowRepeat },
                        new DiffSpan { Op = "del", Text = "x" }
                    }
                }
            };

            foreach (var block in testBlocks)
            {
                foreach (var width in new[] { 180, 200, 220, 240, 260 })
                {
                    using (var host = new Form { ClientSize = new Size(width, 260), Opacity = 0, ShowInTaskbar = false })
                    using (var view = new DiffBlocksView(new[] { block }, 0, true, true) { Dock = DockStyle.Fill })
                    {
                        host.Controls.Add(view);
                        host.Show();
                        view.CreateControl();
                        Application.DoEvents();
                        ensureLayout.Invoke(view, null);

                        var cardList = (System.Collections.IList)cardsField.GetValue(view);
                        if (cardList.Count != 1)
                            throw new InvalidOperationException("Compact DiffBlocksView did not lay out 1 card");
                        var card = cardList[0];
                        var lines = (System.Collections.IList)card.GetType().GetField("Lines", flags).GetValue(card);
                        if (lines.Count != 4)
                            throw new InvalidOperationException("Compact block " + block.Anchor + " at width " + width + " expected 4 lines, got " + lines.Count);

                        var outerPadX = 4;
                        var cardWidth = Math.Max(120, view.ClientSize.Width - outerPadX * 2);
                        var textLeft = outerPadX + 9;
                        var textRight = outerPadX + cardWidth - 7;

                        for (var li = 0; li < lines.Count; li++)
                        {
                            var line = lines[li];
                            var runs = (System.Collections.IList)line.GetType().GetField("Runs", flags).GetValue(line);
                            for (var ri = 0; ri < runs.Count; ri++)
                            {
                                var run = runs[ri];
                                var text = (string)run.GetType().GetField("Text", flags).GetValue(run);
                                var op = (string)run.GetType().GetField("Op", flags).GetValue(run);
                                var x = (int)run.GetType().GetField("X", flags).GetValue(run);
                                var w = (int)run.GetType().GetField("Width", flags).GetValue(run);
                                if (HasLoneSurrogate(text))
                                    throw new InvalidOperationException("Lone UTF-16 surrogate in compact block " + block.Anchor + " width=" + width + " line=" + li);
                                if (li == 3 && ri == runs.Count - 1)
                                {
                                    if (op != "eq" || text != "…")
                                        throw new InvalidOperationException("Compact truncation tail run should be eq ellipsis, got op=" + op + " text=" + text);
                                    var isLoneAtLeft = runs.Count == 1 && x == textLeft;
                                    if (!isLoneAtLeft && x + w > textRight)
                                        throw new InvalidOperationException("Compact ellipsis overflowed textRight in " + block.Anchor + " width=" + width + ": " + (x + w) + " > " + textRight);
                                }
                            }
                        }
                    }
                }
            }

            // Search query lifts compact 4-line truncation cleanly; clearing restores 4-line cap.
            using (var host = new Form { ClientSize = new Size(220, 260), Opacity = 0, ShowInTaskbar = false })
            using (var view = new DiffBlocksView(new[] { testBlocks[0] }, 0, true, true) { Dock = DockStyle.Fill })
            {
                host.Controls.Add(view);
                host.Show();
                view.CreateControl();
                Application.DoEvents();
                view.ApplyFilter("尾端关键词", "all");
                ensureLayout.Invoke(view, null);
                var cardList = (System.Collections.IList)cardsField.GetValue(view);
                var card = cardList[0];
                var lines = (System.Collections.IList)card.GetType().GetField("Lines", flags).GetValue(card);
                if (lines.Count <= 4)
                    throw new InvalidOperationException("Search query did not lift compact 4-line truncation (lines=" + lines.Count + ")");
                var joined = new System.Text.StringBuilder();
                foreach (var line in lines)
                {
                    var runs = (System.Collections.IList)line.GetType().GetField("Runs", flags).GetValue(line);
                    foreach (var run in runs)
                        joined.Append((string)run.GetType().GetField("Text", flags).GetValue(run));
                }
                if (!joined.ToString().Contains("尾端关键词"))
                    throw new InvalidOperationException("Search-expanded compact block did not render matched tail keyword");

                view.ApplyFilter("", "all");
                ensureLayout.Invoke(view, null);
                cardList = (System.Collections.IList)cardsField.GetValue(view);
                lines = (System.Collections.IList)cardList[0].GetType().GetField("Lines", flags).GetValue(cardList[0]);
                if (lines.Count != 4)
                    throw new InvalidOperationException("Clearing search filter did not restore compact 4-line cap (lines=" + lines.Count + ")");
            }
        }

        private static void VerifyJumpableObjectCards(string output)
        {
            // 1. DiffNavigation.CanJump accepts table/image/chart blocks including kind == "note" with TargetType.
            if (DiffNavigation.CanJump(null) ||
                DiffNavigation.CanJump(new DiffBlock { Kind = "note" }) ||
                !DiffNavigation.CanJump(new DiffBlock { Kind = "note", TargetType = "table", TargetIndex = 1 }) ||
                !DiffNavigation.CanJump(new DiffBlock { Kind = "note", TargetType = "image", TargetIndex = 1 }) ||
                !DiffNavigation.CanJump(new DiffBlock { Kind = "note", TargetType = "chart", TargetIndex = 1 }) ||
                !DiffNavigation.CanJump(new DiffBlock { Kind = "added", TargetType = "image", TargetIndex = 2 }) ||
                !DiffNavigation.CanJump(new DiffBlock { Kind = "modified" }))
                throw new InvalidOperationException("DiffNavigation.CanJump did not handle note/object blocks properly");

            // 2. DiffNavigation.PickObjectByStart sorts mixed inline + floating objects by Start (IsInline wins ties).
            var logo1 = new DiffNavigation.ObjectAnchorItem { Start = 100, Target = "logo-p1", IsInline = true };
            var floatTie = new DiffNavigation.ObjectAnchorItem { Start = 120, Target = "float-tie", IsInline = false };
            var inlineTie = new DiffNavigation.ObjectAnchorItem { Start = 120, Target = "inline-tie", IsInline = true };
            var logo2 = new DiffNavigation.ObjectAnchorItem { Start = 350, Target = "logo-p2", IsInline = false };
            var mixed = new List<DiffNavigation.ObjectAnchorItem> { logo2, floatTie, logo1, inlineTie };
            if (!ReferenceEquals(DiffNavigation.PickObjectByStart(mixed, 1), logo1) ||
                !ReferenceEquals(DiffNavigation.PickObjectByStart(mixed, 2), inlineTie) ||
                !ReferenceEquals(DiffNavigation.PickObjectByStart(mixed, 3), floatTie) ||
                !ReferenceEquals(DiffNavigation.PickObjectByStart(mixed, 4), logo2) ||
                DiffNavigation.PickObjectByStart(mixed, 0) != null ||
                DiffNavigation.PickObjectByStart(mixed, -1) != null ||
                DiffNavigation.PickObjectByStart(mixed, 5) != null ||
                DiffNavigation.PickObjectByStart(null, 1) != null ||
                DiffNavigation.PickObjectByStart(new List<DiffNavigation.ObjectAnchorItem>(), 1) != null)
                throw new InvalidOperationException("DiffNavigation.PickObjectByStart sort/tie-break/range check failed");

            // Repeated logos at distinct positions map deterministically to 1-based indices 1 and 2.
            var logos = new List<DiffNavigation.ObjectAnchorItem>
            {
                new DiffNavigation.ObjectAnchorItem { Start = 400, Target = "logo-dup-2", IsInline = false },
                new DiffNavigation.ObjectAnchorItem { Start = 50, Target = "logo-dup-1", IsInline = true }
            };
            if (!String.Equals(DiffNavigation.PickObjectByStart(logos, 1).Target as string, "logo-dup-1", StringComparison.Ordinal) ||
                !String.Equals(DiffNavigation.PickObjectByStart(logos, 2).Target as string, "logo-dup-2", StringComparison.Ordinal))
                throw new InvalidOperationException("DiffNavigation.PickObjectByStart did not preserve repeated logo ordering");

            // 3. DiffNavigation.EnrichBlockPages fast-exits cleanly on null/empty/no-target blocks (never touches doc).
            var nonComDoc = new object();
            DiffNavigation.EnrichBlockPages(null, null, null);
            DiffNavigation.EnrichBlockPages(null, nonComDoc, null);
            DiffNavigation.EnrichBlockPages(null, nonComDoc, new DiffBlock[0]);
            DiffNavigation.EnrichBlockPages(null, nonComDoc, new[]
            {
                new DiffBlock { Kind = "modified", Section = "1 绪论" },
                new DiffBlock { Kind = "note", TargetType = "image", TargetIndex = 0 }
            });

            // 4. DiffSummary.From parses targetType/targetIndex/page and drops non-positive indices/pages.
            var parsed = DiffSummary.From(KernelJson(
                "{ 'hasHead': true, 'blocks': [ " +
                "{ 'kind': 'added', 'targetType': 'image', 'targetIndex': 1, 'page': 2, 'spans': [ { 'op': 'ins', 'text': '图片 1 · logo.png' } ] }, " +
                "{ 'kind': 'note', 'targetType': 'table', 'targetIndex': 0, 'page': 0, 'spans': [ { 'op': 'eq', 'text': '忽略零值' } ] } ] }"));
            if (parsed.Blocks.Length != 2 || parsed.Blocks[0].TargetType != "image" || parsed.Blocks[0].TargetIndex != 1 || parsed.Blocks[0].Page != 2 ||
                parsed.Blocks[1].TargetIndex.HasValue || parsed.Blocks[1].Page.HasValue)
                throw new InvalidOperationException("DiffSummary.From did not parse targetType/targetIndex/page properly");

            // 5. DiffBlocksView renders page labels in BOTH compact sidebar and full DiffSummaryDialog modes,
            //    preserves repeated logo cards, stays overlap-free & truncation-safe, and matches "第 2 页" in ApplyFilter.
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var ensureLayout = typeof(DiffBlocksView).GetMethod("EnsureLayout", flags);
            var cardsField = typeof(DiffBlocksView).GetField("cards", flags);
            if (ensureLayout == null || cardsField == null)
                throw new InvalidOperationException("DiffBlocksView missing EnsureLayout or cards field");

            var pageOneLabel = UiText.Format(UiText.SummaryPageLabel, 1);
            var pageTwoLabel = UiText.Format(UiText.SummaryPageLabel, 2);
            var longChartText = "图表 1 · 温度曲线" + String.Concat(Enumerable.Repeat("😀𝐀数据", 28));
            var summary = new DiffSummary
            {
                HasHead = true,
                Title = "WordGit · 变更摘要",
                Heading = "论文.docx · 当前稿",
                Subtitle = "新增 2 张图片、1 个表格，更新 1 个图表",
                Glance = "表格/图片/图表共 4 处",
                Blocks = new[]
                {
                    new DiffBlock
                    {
                        Kind = "note",
                        TargetType = "table",
                        TargetIndex = 1,
                        Page = 1,
                        Spans = new[] { new DiffSpan { Op = "eq", Text = "表格 1（3×4） · 实验参数" } }
                    },
                    new DiffBlock
                    {
                        Kind = "added",
                        TargetType = "image",
                        TargetIndex = 1,
                        Page = 1,
                        Spans = new[] { new DiffSpan { Op = "ins", Text = "图片 1 · logo.png" } }
                    },
                    new DiffBlock
                    {
                        Kind = "added",
                        TargetType = "image",
                        TargetIndex = 2,
                        Page = 2,
                        Spans = new[] { new DiffSpan { Op = "ins", Text = "图片 2 · logo.png" } }
                    },
                    new DiffBlock
                    {
                        Kind = "modified",
                        TargetType = "chart",
                        TargetIndex = 1,
                        Page = 2,
                        Spans = new[] { new DiffSpan { Op = "ins", Text = longChartText } }
                    }
                }
            };
            var expectedPages = new[] { pageOneLabel, pageOneLabel, pageTwoLabel, pageTwoLabel };

            Action<DiffBlocksView, bool, bool> assertView = (view, compact, allowOmitPageTag) =>
            {
                ensureLayout.Invoke(view, null);
                var cardList = (System.Collections.IList)cardsField.GetValue(view);
                if (cardList.Count != 4)
                    throw new InvalidOperationException("DiffBlocksView dropped a repeated logo or object card: count=" + cardList.Count);
                var outerPadX = compact ? 4 : 10;
                var cardWidth = Math.Max(120, view.ClientSize.Width - outerPadX * 2);
                var textRight = outerPadX + cardWidth - (compact ? 7 : 10);
                for (var i = 0; i < cardList.Count; i++)
                {
                    var card = cardList[i];
                    var displayIndex = (int)card.GetType().GetField("DisplayIndex", flags).GetValue(card);
                    if (displayIndex != i + 1)
                        throw new InvalidOperationException("Expected 1-based DisplayIndex " + (i + 1) + " including note+TargetType, got " + displayIndex);
                    var pageText = (string)card.GetType().GetField("PageText", flags).GetValue(card);
                    var pageBounds = (Rectangle)card.GetType().GetField("PageBounds", flags).GetValue(card);
                    var badgeBounds = (Rectangle)card.GetType().GetField("BadgeBounds", flags).GetValue(card);
                    if (pageText != expectedPages[i])
                        throw new InvalidOperationException("Card " + i + " page label mismatch: expected '" + expectedPages[i] + "', got '" + pageText + "'");
                    if (!allowOmitPageTag && pageBounds.IsEmpty)
                        throw new InvalidOperationException("Card " + i + " omitted page label unexpectedly (compact=" + compact + ", width=" + view.ClientSize.Width + ")");
                    if (!pageBounds.IsEmpty && (pageBounds.Left < badgeBounds.Right || pageBounds.Right > textRight))
                        throw new InvalidOperationException("Card " + i + " page bounds overlapped badge or exceeded textRight: badge=" + badgeBounds + " page=" + pageBounds + " textRight=" + textRight);
                    var lines = (System.Collections.IList)card.GetType().GetField("Lines", flags).GetValue(card);
                    if (compact && lines.Count > 4)
                        throw new InvalidOperationException("Compact card " + i + " exceeded 4-line cap: lines=" + lines.Count);
                    foreach (var line in lines)
                    {
                        var runs = (System.Collections.IList)line.GetType().GetField("Runs", flags).GetValue(line);
                        foreach (var run in runs)
                        {
                            var text = (string)run.GetType().GetField("Text", flags).GetValue(run);
                            if (HasLoneSurrogate(text))
                                throw new InvalidOperationException("Card " + i + " rendered a lone UTF-16 surrogate");
                        }
                    }
                }
            };

            var savedTheme = PaneTheme.Override;
            try
            {
                foreach (var theme in new[] { PaneTheme.Light, PaneTheme.Dark })
                {
                    PaneTheme.Override = theme;
                    var tag = theme == PaneTheme.Dark ? "dark" : "light";

                    // Compact sidebar view (standard 280px & narrow 150px)
                    using (var host = new Form { ClientSize = new Size(280, 420), Opacity = 0, ShowInTaskbar = false })
                    using (var compactView = new DiffBlocksView(summary.Blocks, 0, true, true) { Dock = DockStyle.Fill })
                    {
                        host.Controls.Add(compactView);
                        host.Show();
                        compactView.CreateControl();
                        Application.DoEvents();
                        assertView(compactView, true, false);
                        Render(host, Path.Combine(output, "diff-object-cards-compact-" + tag + ".png"));

                        compactView.ApplyFilter(pageTwoLabel, "all");
                        ensureLayout.Invoke(compactView, null);
                        var filtered = (System.Collections.IList)cardsField.GetValue(compactView);
                        if (filtered.Count != 2)
                            throw new InvalidOperationException("Compact ApplyFilter('" + pageTwoLabel + "') expected 2 cards, got " + filtered.Count);
                        for (var i = 0; i < filtered.Count; i++)
                        {
                            var hit = (bool)filtered[i].GetType().GetField("PageSearchHit", flags).GetValue(filtered[i]);
                            if (!hit)
                                throw new InvalidOperationException("Compact filtered card did not set PageSearchHit=true");
                        }
                        compactView.ApplyFilter("", "all");
                        assertView(compactView, true, false);
                    }

                    using (var narrowHost = new Form { ClientSize = new Size(150, 420), Opacity = 0, ShowInTaskbar = false })
                    using (var narrowView = new DiffBlocksView(summary.Blocks, 0, true, true) { Dock = DockStyle.Fill })
                    {
                        narrowHost.Controls.Add(narrowView);
                        narrowHost.Show();
                        narrowView.CreateControl();
                        Application.DoEvents();
                        assertView(narrowView, true, true);
                    }

                    // Full DiffSummaryDialog view + jump callback on note+TargetType table card
                    DiffBlock jumped = null;
                    var jumpedDisplayIdx = -1;
                    using (var dlg = new DiffSummaryDialog(summary, (block, idx) =>
                    {
                        jumped = block;
                        jumpedDisplayIdx = idx;
                        return DiffJumpResult.Success(UiText.Format(UiText.SummaryJumpedPage, block.Page ?? 1, idx));
                    }))
                    {
                        dlg.Show();
                        Application.DoEvents();
                        VerifyNoOverlap(dlg);
                        var fullView = Descendants(dlg).OfType<DiffBlocksView>().Single();
                        assertView(fullView, false, false);
                        Render(dlg, Path.Combine(output, "diff-summary-objects-" + tag + ".png"));
                        if (!fullView.ActivateBlockAtIndex(0) || jumped == null || jumped.TargetType != "table" || jumpedDisplayIdx != 1)
                            throw new InvalidOperationException("DiffSummaryDialog did not jump to note+TargetType table card with DisplayIndex=1");
                        fullView.ApplyFilter(pageTwoLabel, "all");
                        ensureLayout.Invoke(fullView, null);
                        var fullFiltered = (System.Collections.IList)cardsField.GetValue(fullView);
                        if (fullFiltered.Count != 2)
                            throw new InvalidOperationException("Full DiffSummaryDialog ApplyFilter('" + pageTwoLabel + "') expected 2 cards, got " + fullFiltered.Count);
                    }
                }
            }
            finally { PaneTheme.Override = savedTheme; }

            Console.WriteLine("PASS: jumpable table/image/chart cards, repeated logos, PickObjectByStart, EnrichBlockPages fast-exit, and page tag layout/search.");
        }

        private static void VerifyCaptionImeAndJumpStability()
        {
            var flags = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
            var timerField = typeof(HistoryPane).GetField("liveDiffTimer", flags);
            var onTick = typeof(Timer).GetMethod("OnTick", flags);
            if (timerField == null || onTick == null)
                throw new InvalidOperationException("HistoryPane.liveDiffTimer or Timer.OnTick not found");

            // 1. DiffNavigation.ClampParagraphSelectionEnd prevents crossing/splitting table cell \r\u0007 terminators.
            if (DiffNavigation.ClampParagraphSelectionEnd(10, 17, "单元格内容\r\u0007", 17) != 15 ||
                DiffNavigation.ClampParagraphSelectionEnd(10, 17, "单元格内容\r\u0007", 16) != 15 ||
                DiffNavigation.ClampParagraphSelectionEnd(10, 17, "单元格内容\r\u0007", 15) != 15 ||
                DiffNavigation.ClampParagraphSelectionEnd(10, 17, "单元格内容\r\u0007", 12) != 12 ||
                DiffNavigation.ClampParagraphSelectionEnd(10, 17, "单元格内容\r\u0007", 5) != 10 ||
                DiffNavigation.ClampParagraphSelectionEnd(20, 22, "\r\u0007", 22) != 20 ||
                DiffNavigation.ClampParagraphSelectionEnd(20, 22, "\r\u0007", 21) != 20 ||
                DiffNavigation.ClampParagraphSelectionEnd(0, 4, "正文\r\n", 4) != 2 ||
                DiffNavigation.ClampParagraphSelectionEnd(10, 13, "abcdef\r\u0007", 16) != 13 ||
                DiffNavigation.ClampParagraphSelectionEnd(10, 15, null, 14) != 10)
                throw new InvalidOperationException("DiffNavigation.ClampParagraphSelectionEnd did not safely clamp table cell selection");

            Func<string, string, string, int> findNote = (target, first, second) =>
                DiffNavigation.FindUniqueNoteIndex(target, 2, index => index == 1 ? first : second);
            var noteLimit = new string('字', 1200);
            var unicodeNote = new string('字', 1198) + "\U0001F600…";
            if (findNote("脚注 说明", "另一条脚注", "\u0002\t脚注\r说明\r") != 2 ||
                findNote("脚注", "另一条脚注", "脚注 说明") != 0 ||
                findNote("脚注", "脚注", "\u0002\t脚注\r") != 0 ||
                findNote(noteLimit, noteLimit + "甲", noteLimit) != 2 ||
                findNote(unicodeNote, unicodeNote + "甲", unicodeNote) != 2 ||
                findNote(unicodeNote + "…", unicodeNote, unicodeNote + "乙") != 2 ||
                findNote(noteLimit + "…", noteLimit + "甲", noteLimit + "乙") != 0)
                throw new InvalidOperationException("Note navigation must identify one exact or genuinely truncated note");

            var prefetchNow = DateTime.UtcNow;
            var slots = new Dictionary<string, DateTime> { { "expired", prefetchNow - PanePrefetch.Ttl }, { "fresh", prefetchNow } };
            PanePrefetch.MakeRoom(slots, prefetchNow, started => started);
            if (slots.Count != 1 || !slots.ContainsKey("fresh"))
                throw new InvalidOperationException("Unconsumed pane results must expire");
            for (var i = 1; i <= PanePrefetch.Capacity; i++)
            {
                PanePrefetch.MakeRoom(slots, prefetchNow.AddMilliseconds(i), started => started);
                slots.Add("doc" + i, prefetchNow.AddMilliseconds(i));
            }
            if (slots.Count != PanePrefetch.Capacity || slots.ContainsKey("fresh"))
                throw new InvalidOperationException("Pane prefetch must evict the oldest result at capacity");

            // 2a. Same-document ReloadAsync (even after transient load failure setting data=null) preserves expansion state.
            using (var host = new Form { ClientSize = new Size(420, 680), Opacity = 0, ShowInTaskbar = false })
            using (var pane = new HistoryPane { Dock = DockStyle.Fill })
            {
                host.Controls.Add(pane);
                host.Show();
                var loadCalls = 0;
                var headId = new string('a', 40);
                var docPath = @"C:\test\稳定性.docx";
                var otherPath = @"C:\test\另一稳定性.docx";

                var initialData = new HistoryPaneData
                {
                    DocumentPath = docPath,
                    HistoryPath = docPath,
                    Head = headId,
                    View = PaneView("当前分支  main"),
                    Load = b => CommitHistory.Empty,
                    WorkingState = () => ChangedCopy,
                    LoadReviewItems = () => new List<DocumentReviewItem>
                    {
                        DocumentReviewItem.ForComment(new DocumentComment { Index = 1, Page = 1, Author = "导师", Text = "核对", ScopeStart = 2 })
                    },
                    ProbeLiveDiff = () => new LiveDiffProbe { Available = true, Saved = true, HeavyForAutoXml = false, Signature = "stab-1" },
                    LoadWorkingDiffAsync = allowHeavy =>
                    {
                        loadCalls++;
                        return System.Threading.Tasks.Task.FromResult(new DiffSummary { HasHead = true, Unchanged = false, Glance = "修改 1 段" });
                    }
                };
                pane.BindAsync(() => System.Threading.Tasks.Task.FromResult(initialData), (p, a, r1, r2) => { });
                var reload1 = pane.ReloadAsync();
                PumpUntil(() => reload1.IsCompleted && loadCalls == 1 && pane.IsChangesExpanded && pane.IsReviewExpanded);

                // Simulate a transient load error (sets data = null on the pane).
                var failed = new System.Threading.Tasks.TaskCompletionSource<HistoryPaneData>();
                failed.SetException(new IOException("临时失败"));
                pane.BindAsync(() => failed.Task, (p, a, r1, r2) => { });
                var reloadFail = pane.ReloadAsync();
                PumpUntil(() => reloadFail.IsCompleted && !pane.CanReuse(docPath));

                // Re-load the SAME DocumentPath with clean diff & zero review items: expansion MUST stay preserved.
                var sameDocCalls = 0;
                var sameDocClean = new HistoryPaneData
                {
                    DocumentPath = docPath,
                    HistoryPath = docPath,
                    Head = headId,
                    View = PaneView("当前分支  main"),
                    Load = b => CommitHistory.Empty,
                    WorkingState = () => CleanCopy,
                    LoadReviewItems = () => new List<DocumentReviewItem>(),
                    ProbeLiveDiff = () => new LiveDiffProbe { Available = true, Saved = true, HeavyForAutoXml = false, Signature = "stab-2" },
                    LoadWorkingDiffAsync = allowHeavy =>
                    {
                        sameDocCalls++;
                        return System.Threading.Tasks.Task.FromResult(new DiffSummary { HasHead = true, Unchanged = true });
                    }
                };
                pane.BindAsync(() => System.Threading.Tasks.Task.FromResult(sameDocClean), (p, a, r1, r2) => { });
                var reload2 = pane.ReloadAsync();
                PumpUntil(() => reload2.IsCompleted && sameDocCalls == 1);
                if (!pane.IsChangesExpanded || !pane.IsReviewExpanded)
                    throw new InvalidOperationException("Same-document refresh after transient failure flipped expansion state (changes=" +
                        pane.IsChangesExpanded + ", review=" + pane.IsReviewExpanded + ")");

                var manualRefresh = pane.RefreshWorkingDiffNowAsync(true, true);
                PumpUntil(() => manualRefresh.IsCompleted && sameDocCalls == 2);
                if (!pane.IsChangesExpanded)
                    throw new InvalidOperationException("Manual refresh on same document collapsed expanded changes section");

                // Switching to a DIFFERENT DocumentPath resets expansion initialization cleanly.
                var otherCalls = 0;
                var otherDoc = new HistoryPaneData
                {
                    DocumentPath = otherPath,
                    HistoryPath = otherPath,
                    Head = headId,
                    View = PaneView("当前分支  main"),
                    Load = b => CommitHistory.Empty,
                    WorkingState = () => CleanCopy,
                    LoadReviewItems = () => new List<DocumentReviewItem>(),
                    ProbeLiveDiff = () => new LiveDiffProbe { Available = true, Saved = true, HeavyForAutoXml = false, Signature = "other-1" },
                    LoadWorkingDiffAsync = allowHeavy =>
                    {
                        otherCalls++;
                        return System.Threading.Tasks.Task.FromResult(new DiffSummary { HasHead = true, Unchanged = true });
                    }
                };
                pane.BindAsync(() => System.Threading.Tasks.Task.FromResult(otherDoc), (p, a, r1, r2) => { });
                var reload3 = pane.ReloadAsync();
                PumpUntil(() => reload3.IsCompleted && otherCalls == 1);
                if (pane.IsChangesExpanded || pane.IsReviewExpanded)
                    throw new InvalidOperationException("Switching to a different clean document did not reset expansion state");
            }

            // 2b. First-commit (!HasHead) manually expanded keeps expanded across refresh & reload on same document.
            using (var host = new Form { ClientSize = new Size(420, 680), Opacity = 0, ShowInTaskbar = false })
            using (var pane = new HistoryPane { Dock = DockStyle.Fill })
            {
                var loadCalls = 0;
                host.Controls.Add(pane);
                pane.Bind(() => new HistoryPaneData
                {
                    DocumentPath = @"C:\test\首稿稳定.docx",
                    HistoryPath = @"C:\test\首稿稳定.docx",
                    Head = null,
                    View = PaneView("当前分支  main", filter: "[ { 'value': '', 'label': '全部分支' } ]"),
                    Load = b => CommitHistory.Empty,
                    WorkingState = () => NoCommitCopy,
                    LoadReviewItems = () => new List<DocumentReviewItem>(),
                    ProbeLiveDiff = () => new LiveDiffProbe { Available = true, Saved = true, HeavyForAutoXml = false, Signature = "fc-1" },
                    LoadWorkingDiffAsync = allowHeavy =>
                    {
                        loadCalls++;
                        return System.Threading.Tasks.Task.FromResult(new DiffSummary { HasHead = false, Unchanged = false, Glance = "首稿" });
                    }
                }, (p, a, r1, r2) => { });
                host.Show();
                pane.Reload();
                PumpUntil(() => loadCalls == 1 && !pane.IsChangesExpanded);
                var titleLabel = Named<Label>(pane, "changesTitle");
                typeof(Control).GetMethod("OnClick", flags).Invoke(titleLabel, new object[] { EventArgs.Empty });
                Application.DoEvents();
                if (!pane.IsChangesExpanded)
                    throw new InvalidOperationException("Manual click did not expand first-commit changes section");
                var manual = pane.RefreshWorkingDiffNowAsync(true, true);
                PumpUntil(() => manual.IsCompleted && loadCalls == 2);
                pane.Reload();
                PumpUntil(() => loadCalls == 3);
                if (!pane.IsChangesExpanded)
                    throw new InvalidOperationException("Refresh or reload on same document collapsed manually expanded first-commit changes section");
            }

            // 3. UiThread.IsUserActivelyTyping defers PollLiveDiffNow and liveDiffTimer ticks until typing becomes idle.
            var savedIdle = UiThread.SimulatedTypingIdleMs;
            try
            {
                using (var host = new Form { ClientSize = new Size(420, 680), Opacity = 0, ShowInTaskbar = false })
                using (var pane = new HistoryPane { Dock = DockStyle.Fill })
                {
                    var loadCalls = 0;
                    var probe = new LiveDiffProbe { Available = true, Saved = false, HeavyForAutoXml = false, Signature = "ime-1" };
                    host.Controls.Add(pane);
                    pane.Bind(() => new HistoryPaneData
                    {
                        DocumentPath = @"C:\test\输入法防打断.docx",
                        HistoryPath = @"C:\test\输入法防打断.docx",
                        Head = new string('a', 40),
                        View = PaneView("当前分支  main"),
                        Load = b => CommitHistory.Empty,
                        WorkingState = () => ChangedCopy,
                        LoadReviewItems = () => new List<DocumentReviewItem>(),
                        ProbeLiveDiff = () => probe,
                        LoadWorkingDiffAsync = allowHeavy =>
                        {
                            loadCalls++;
                            return System.Threading.Tasks.Task.FromResult(new DiffSummary { HasHead = true, Unchanged = false, Glance = "输入法测试" });
                        }
                    }, (p, a, r1, r2) => { });
                    host.Show();
                    UiThread.SimulatedTypingIdleMs = 5000;
                    pane.Reload();
                    PumpUntil(() => loadCalls == 1 && pane.IsChangesExpanded);
                    var timer = (Timer)timerField.GetValue(pane);

                    // Active typing (< 3000ms): PollLiveDiffNow must not arm timer, and timer tick must defer & restart timer.
                    UiThread.SimulatedTypingIdleMs = 500;
                    if (!UiThread.IsUserActivelyTyping(3000))
                        throw new InvalidOperationException("UiThread.IsUserActivelyTyping did not honor SimulatedTypingIdleMs=500");
                    probe = new LiveDiffProbe { Available = true, Saved = false, HeavyForAutoXml = false, Signature = "ime-2" };
                    pane.PollLiveDiffNow();
                    if (timer.Enabled || loadCalls != 1)
                        throw new InvalidOperationException("PollLiveDiffNow armed timer or refreshed while user was actively typing");
                    onTick.Invoke(timer, new object[] { EventArgs.Empty });
                    Application.DoEvents();
                    if (loadCalls != 1 || !timer.Enabled)
                        throw new InvalidOperationException("liveDiffTimer.Tick did not defer and restart while user was actively typing");

                    // Idle (>= 3000ms): PollLiveDiffNow arms timer and timer tick runs refresh.
                    UiThread.SimulatedTypingIdleMs = 5000;
                    if (UiThread.IsUserActivelyTyping(3000))
                        throw new InvalidOperationException("UiThread.IsUserActivelyTyping did not honor SimulatedTypingIdleMs=5000");
                    pane.PollLiveDiffNow();
                    if (!timer.Enabled || loadCalls != 1)
                        throw new InvalidOperationException("PollLiveDiffNow did not arm timer once typing became idle");
                    onTick.Invoke(timer, new object[] { EventArgs.Empty });
                    PumpUntil(() => loadCalls == 2);
                }

                // Verify NotifySimulatedKeystroke flips IsUserActivelyTyping true when override is cleared.
                UiThread.SimulatedTypingIdleMs = null;
                UiThread.NotifySimulatedKeystroke();
                if (!UiThread.IsUserActivelyTyping(3000))
                    throw new InvalidOperationException("UiThread.NotifySimulatedKeystroke did not mark user as actively typing");
            }
            finally { UiThread.SimulatedTypingIdleMs = savedIdle; }

            // 4. changesRefresh shows text "刷新" / "Refresh" (CommonRefresh), is auto-sized without clipping,
            //    and double-clicking / rapid-clicking changesRefresh never toggles changesExpanded.
            using (var host = new Form { ClientSize = new Size(420, 680), Opacity = 0, ShowInTaskbar = false })
            using (var pane = new HistoryPane { Dock = DockStyle.Fill })
            {
                var loadCalls = 0;
                System.Threading.Tasks.TaskCompletionSource<DiffSummary> pendingManual = null;
                host.Controls.Add(pane);
                pane.Bind(() => new HistoryPaneData
                {
                    DocumentPath = @"C:\test\刷新按钮防误触.docx",
                    HistoryPath = @"C:\test\刷新按钮防误触.docx",
                    Head = new string('a', 40),
                    View = PaneView("当前分支  main"),
                    Load = b => CommitHistory.Empty,
                    WorkingState = () => ChangedCopy,
                    LoadReviewItems = () => new List<DocumentReviewItem>(),
                    ProbeLiveDiff = () => new LiveDiffProbe { Available = true, Saved = true, HeavyForAutoXml = false, Signature = "btn-1" },
                    LoadWorkingDiffAsync = allowHeavy =>
                    {
                        loadCalls++;
                        if (pendingManual != null) return pendingManual.Task;
                        return System.Threading.Tasks.Task.FromResult(new DiffSummary { HasHead = true, Unchanged = false, Glance = "修改 1 段" });
                    }
                }, (p, a, r1, r2) => { });
                host.Show();
                pane.Reload();
                PumpUntil(() => loadCalls == 1 && pane.IsChangesExpanded);

                var refreshBtn = Named<Button>(pane, "changesRefresh");
                var titleLabel = Named<Label>(pane, "changesTitle");
                if (refreshBtn.Text != UiText.CommonRefresh || !refreshBtn.AutoSize || refreshBtn.Width <= refreshBtn.Height)
                    throw new InvalidOperationException("changesRefresh must render full CommonRefresh text instead of square icon (text=" +
                        refreshBtn.Text + ", size=" + refreshBtn.Width + "x" + refreshBtn.Height + ")");
                var refreshCenter = new Point(refreshBtn.Left + refreshBtn.Width / 2, refreshBtn.Top + refreshBtn.Height / 2);
                var refreshEdge = new Point(Math.Max(0, refreshBtn.Left - 2), refreshBtn.Top + refreshBtn.Height / 2);
                var titleCenter = new Point(titleLabel.Left + 8, titleLabel.Top + titleLabel.Height / 2);
                if (pane.ShouldToggleChangesAtClientPoint(refreshCenter) ||
                    pane.ShouldToggleChangesAtClientPoint(refreshEdge) ||
                    !pane.ShouldToggleChangesAtClientPoint(titleCenter))
                    throw new InvalidOperationException("ShouldToggleChangesAtClientPoint did not guard changesRefresh bounds and margin");

                // Simulate double-click on changesRefresh while async refresh is in flight:
                // 1st click starts async manual refresh; button stays Enabled (no disabled-HWND pass-through),
                // 2nd click while in flight neither starts duplicate manual load nor collapses changesSection.
                pendingManual = new System.Threading.Tasks.TaskCompletionSource<DiffSummary>();
                refreshBtn.PerformClick();
                Application.DoEvents();
                if (loadCalls != 2 || !refreshBtn.Enabled || !pane.IsChangesExpanded)
                    throw new InvalidOperationException("First click on changesRefresh disabled button or altered expansion state");
                refreshBtn.PerformClick();
                Application.DoEvents();
                if (loadCalls != 2 || !pane.IsChangesExpanded)
                    throw new InvalidOperationException("Second click of double-click on changesRefresh duplicated load or collapsed section");
                pendingManual.SetResult(new DiffSummary { HasHead = true, Unchanged = false, Glance = "修改 2 段" });
                PumpUntil(() => pane.ChangesTitleText == UiText.Format(UiText.PaneChangesTitleDetail, "修改 2 段"));
                if (!pane.IsChangesExpanded)
                    throw new InvalidOperationException("Completing double-clicked manual refresh collapsed expanded changes section");
            }

            // 5. Instant preloaded startup & zero-skeleton document switching:
            //    ShowPreloaded with InitialWorkingDiff + Working renders branch, working state, and expanded
            //    current-changes section synchronously in 1 pass with PaneLoadingFrame hidden and 0 extra diff calls.
            using (var host = new Form { ClientSize = new Size(420, 680), Opacity = 0, ShowInTaskbar = false })
            {
                host.Show();
                var factory = new PaneTestFactory(host);
                using (var panes = new TaskPanes(factory))
                {
                    var window = new PaneTestWindow { Hwnd = host.Handle.ToInt32() };
                    var extraDiffCalls = 0;
                    var preloadedPath = @"C:\test\秒开首帧.docx";
                    var preloadedData = new HistoryPaneData
                    {
                        DocumentPath = preloadedPath,
                        HistoryPath = preloadedPath,
                        Head = new string('a', 40),
                        InitialHistory = CommitHistory.Empty,
                        View = PaneView("当前分支  main"),
                        Working = ChangedCopy,
                        IsSaved = () => true,
                        WorkingState = () => ChangedCopy,
                        Load = b => CommitHistory.Empty,
                        LoadReviewItems = () => new List<DocumentReviewItem>(),
                        DocumentCommentCount = () => 0,
                        DocumentRevisionCount = () => 0,
                        ProbeLiveDiff = () => new LiveDiffProbe { Available = true, Saved = true, HeavyForAutoXml = false, Signature = "pre-1" },
                        InitialWorkingDiffProbe = new LiveDiffProbe { Available = true, Saved = true, HeavyForAutoXml = false, Signature = "pre-1" },
                        InitialWorkingDiff = new DiffSummary { HasHead = true, Unchanged = false, Glance = "新增 7 段" },
                        LoadWorkingDiffAsync = allowHeavy =>
                        {
                            extraDiffCalls++;
                            return System.Threading.Tasks.Task.FromResult(new DiffSummary { HasHead = true, Unchanged = false, Glance = "额外请求" });
                        }
                    };
                    panes.ShowWorkspace(window, 0, ws => { }, deferReveal: true);
                    panes.Show(window, preloadedPath, () => System.Threading.Tasks.Task.FromResult(preloadedData),
                        (p, a, r1, r2) => { }, null, preloadedData, deferReveal: true);
                    if (factory.Workspace.Visible || factory.Pane.Visible)
                        throw new InvalidOperationException("deferReveal=true exposed workspace or history pane before RevealDeferredPanes");

                    var pane = factory.Pane.Control;
                    var frame = Descendants(pane).OfType<PaneLoadingFrame>().Single();
                    if (frame.Visible || !pane.HasLoadedData || !pane.IsChangesExpanded || extraDiffCalls != 0 ||
                        pane.ChangesTitleText != UiText.Format(UiText.PaneChangesTitleDetail, "新增 7 段") ||
                        Named<Label>(pane, "paneWorkingState").Text == UiText.PaneChecking)
                        throw new InvalidOperationException("ShowPreloaded did not populate full pane state synchronously without loading skeleton");

                    panes.RevealDeferredPanes(window.Hwnd, true, false, true);
                    if (!factory.Workspace.Visible || !factory.Pane.Visible || frame.Visible)
                        throw new InvalidOperationException("RevealDeferredPanes did not reveal both panes atomically without skeleton");

                    // Switching documents on an already-loaded pane keeps existing surface instead of flashing skeleton.
                    var nextPending = new System.Threading.Tasks.TaskCompletionSource<HistoryPaneData>();
                    panes.Show(window, @"C:\test\切档无骨架.docx", () => nextPending.Task, (p, a, r1, r2) => { });
                    if (frame.Visible)
                        throw new InvalidOperationException("Switching documents on an already-loaded pane flashed PaneLoadingFrame skeleton");
                    nextPending.SetResult(new HistoryPaneData
                    {
                        DocumentPath = @"C:\test\切档无骨架.docx",
                        HistoryPath = @"C:\test\切档无骨架.docx",
                        Head = new string('b', 40),
                        InitialHistory = CommitHistory.Empty,
                        View = PaneView("当前分支  dev"),
                        Working = CleanCopy,
                        IsSaved = () => true,
                        WorkingState = () => CleanCopy,
                        Load = b => CommitHistory.Empty,
                        LoadReviewItems = () => new List<DocumentReviewItem>()
                    });
                    PumpUntil(() => Named<Label>(pane, "paneBranch").Text == "当前分支  dev");
                }
            }

            // 6. UpdateLayeredWindow TransitionFrame uploads GDI bitmap before ShowWindow (zero white flash),
            //    runs mid-settle + pre-fade prepare callbacks, and smoothly fades CurrentAlpha 255 -> mid -> 0.
            var prepCalls = 0;
            byte observedMidAlpha = 255;
            using (var tf = WorkspaceWindows.TransitionFrame.CreateForTest(new Rectangle(-200, -200, 32, 32)))
            {
                tf.Show();
                if (tf.CurrentAlpha != 255)
                    throw new InvalidOperationException("TransitionFrame should start at full opacity (255)");
                tf.ReleaseSoon(150, 140, () => prepCalls++);
                PumpUntil(() =>
                {
                    if (!tf.IsDisposed && tf.CurrentAlpha < 245 && tf.CurrentAlpha > 0)
                        observedMidAlpha = tf.CurrentAlpha;
                    return tf.IsDisposed;
                });
                if (prepCalls < 2 || observedMidAlpha == 255)
                    throw new InvalidOperationException("TransitionFrame did not execute two-stage prepare + UpdateLayeredWindow alpha fade (prepCalls=" +
                        prepCalls + ", midAlpha=" + observedMidAlpha + ")");
            }

            Console.WriteLine("PASS: IME active-typing deferral, table cell \\r\\u0007 clamping, refresh button double-click guard, smooth layered transition, and same-document expansion retention.");
        }

        private static Bitmap CaptureWindow(Control control)
        {
            var bmp = new Bitmap(control.Width, control.Height);
            using (var g = Graphics.FromImage(bmp))
            {
                var hdc = g.GetHdc();
                try { PrintWindow(control.Handle, hdc, 2); }
                finally { g.ReleaseHdc(hdc); }
            }
            return bmp;
        }

        private static bool IsDarkPixel(Color c)
        {
            return c.R < 90 && c.G < 90 && c.B < 90;
        }

        private static int WindowsBuildNumber()
        {
            try
            {
                var val = Microsoft.Win32.Registry.GetValue(
                    @"HKEY_LOCAL_MACHINE\SOFTWARE\Microsoft\Windows NT\CurrentVersion",
                    "CurrentBuildNumber", null) as string;
                int build;
                if (!String.IsNullOrEmpty(val) && int.TryParse(val, out build)) return build;
            }
            catch { }
            return 0;
        }

        private static void VerifyDarkScrollbars(string output)
        {
            if (WindowsBuildNumber() < 18362) return;
            var savedOverride = PaneTheme.Override;
            PaneTheme.Override = PaneTheme.Dark;
            try
            {
                // 1. WorkspacePane instantiated directly in Dark Mode (handles created AFTER constructor ApplyTheme).
                var rootDir = Path.Combine(Path.GetTempPath(), "唐诗月亮阅读项目_表述优化版_文献材料_长路径滚动条测试_" + Guid.NewGuid().ToString("N"));
                Directory.CreateDirectory(rootDir);
                try
                {
                    var fakeEntries = Enumerable.Range(1, 24).Select(i => new WorkspaceEntry
                    {
                        Name = String.Format("{0:D2}_非常长的课题汇报材料与开题报告表名称用于触发横向和纵向双滚动条.docx", i),
                        Path = Path.Combine(rootDir, i + ".docx"),
                        Directory = false
                    }).ToArray();
                    var listing = new WorkspaceListing { Entries = fakeEntries, Limit = 200, Total = fakeEntries.Length };
                    var tabs = Enumerable.Range(1, 18).Select(i =>
                        new WorkspaceTab(new WorkspaceOpenDoc
                        {
                            Key = @"C:\稿件\" + i + ".docx",
                            DisplayName = "测试文档_" + i + ".docx",
                            FullPath = @"C:\稿件\" + i + ".docx",
                            Kind = WorkspaceDocKind.Normal
                        }, false)).ToArray();

                    using (var host = new Form { ClientSize = new Size(250, 480), StartPosition = FormStartPosition.Manual, Location = new Point(40, 40), ShowInTaskbar = false })
                    using (var ws = new WorkspacePane { Dock = DockStyle.Fill })
                    {
                        host.Controls.Add(ws);
                        host.Show();
                        var cache = new Dictionary<string, WorkspaceListing>(StringComparer.OrdinalIgnoreCase);
                        cache[rootDir] = listing;
                        ws.Configure(rootDir, new HashSet<string>(StringComparer.OrdinalIgnoreCase), cache, new WorkspaceHost
                        {
                            ReadFolder = p => listing,
                            ReadTabs = () => tabs,
                            ActiveFile = () => tabs[0].Path
                        }, tabs[0].Path);
                        Application.DoEvents();

                        var tree = Descendants(ws).OfType<TreeView>().Single();
                        using (var hostBmp = CaptureWindow(host))
                            hostBmp.Save(Path.Combine(output, "workspace-pane-dark.png"));
                        using (var treeBmp = CaptureWindow(tree))
                        {
                            var hTrack = treeBmp.GetPixel(10, tree.Height - 5);
                            var vTrack = treeBmp.GetPixel(tree.Width - 5, 10);
                            var corner = treeBmp.GetPixel(tree.Width - 4, tree.Height - 4);
                            if (!IsDarkPixel(hTrack) || !IsDarkPixel(vTrack) || !IsDarkPixel(corner))
                                throw new InvalidOperationException(
                                    "WorkspacePane TreeView scrollbar or corner remained light in Dark Mode: H=" +
                                    hTrack + " V=" + vTrack + " Corner=" + corner);
                        }
                    }
                }
                finally
                {
                    try { if (Directory.Exists(rootDir)) Directory.Delete(rootDir, true); } catch { }
                }

                // 2. DataGridView where rows arrive AFTER initial Show() so VScrollBar creates its HWND lazily.
                using (var dlg = new Form { ClientSize = new Size(240, 180), StartPosition = FormStartPosition.Manual, Location = new Point(40, 40), ShowInTaskbar = false })
                using (var dgv = new DataGridView { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, ScrollBars = ScrollBars.Both })
                {
                    dgv.Columns.Add("c1", "Col1");
                    dgv.Columns[0].Width = 420;
                    dlg.Controls.Add(dgv);
                    DialogTheme.Apply(dlg);
                    dlg.Show();
                    Application.DoEvents();
                    for (var i = 0; i < 20; i++) dgv.Rows.Add("Commit " + i);
                    Application.DoEvents();
                    using (var dgvBmp = CaptureWindow(dgv))
                    {
                        var hTrack = dgvBmp.GetPixel(24, dgv.Height - 5);
                        var vTrack = dgvBmp.GetPixel(dgv.Width - 5, 36);
                        var corner = dgvBmp.GetPixel(dgv.Width - 4, dgv.Height - 4);
                        if (!IsDarkPixel(hTrack) || !IsDarkPixel(vTrack) || !IsDarkPixel(corner))
                            throw new InvalidOperationException(
                                "DataGridView lazy scrollbar or corner remained light in Dark Mode: H=" +
                                hTrack + " V=" + vTrack + " Corner=" + corner);
                    }
                }
                Console.WriteLine("PASS: dark-mode scrollbars and dual-scrollbar corners on TreeView and DataGridView.");
            }
            finally
            {
                PaneTheme.Override = savedOverride;
            }
        }

        private static void VerifySeamlessWindowSwitch()
        {
            // 1. WorkspacePlacement.Apply(hwnd, true) must unhide a hidden maximized window even when
            // GetWindowPlacement already reports ShowCommand == Maximized and matching screen bounds.
            using (var source = new Form { StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(60, 60, 500, 360), ShowInTaskbar = false, Opacity = 0 })
            using (var target = new Form { StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(60, 60, 500, 360), WindowState = FormWindowState.Maximized, ShowInTaskbar = false, Opacity = 0 })
            {
                source.WindowState = FormWindowState.Maximized;
                source.Show();
                Application.DoEvents();
                var srcHwnd = (int)source.Handle.ToInt64();
                var dstHwnd = (int)target.Handle.ToInt64();
                var captured = WorkspacePlacement.Capture(srcHwnd);
                if (captured == null)
                    throw new InvalidOperationException("WorkspacePlacement.Capture failed on visible maximized window");
                if (WorkspaceWindows.IsVisibleOnScreen(dstHwnd))
                    throw new InvalidOperationException("Unshown target window should start hidden");
                captured.Apply(dstHwnd, true);
                Application.DoEvents();
                if (!WorkspaceWindows.IsVisibleOnScreen(dstHwnd))
                    throw new InvalidOperationException("WorkspacePlacement.Apply(hwnd, true) failed to reveal hidden maximized window");
            }

            // 2. WorkspaceWindows.Display must NEVER hide the existing visible window while an incoming
            // target window is still unmapped on screen (preventing the bare-desktop "crash-and-reopen" gap),
            // and must hide the old window immediately once the incoming window is actually visible.
            using (var formA = new Form { StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(80, 80, 420, 300), ShowInTaskbar = false, Opacity = 0 })
            using (var formB = new Form { StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(80, 80, 420, 300), ShowInTaskbar = false, Opacity = 0 })
            {
                var winA = new MockWordWindow(formA, @"C:\test\旧文档.docx", true);
                var winB = new MockWordWindow(formB, @"C:\test\新打开文档.docx", false) { AllowShowOnVisibleSet = false };
                var app = new MockWordApp { Windows = new MockWordWindowsCollection(new List<MockWordWindow> { winA, winB }) };
                var mgr = new WorkspaceWindows();

                // Simulate mid-Documents.Open where Word has not mapped formB to the screen yet:
                mgr.Display(app, winB.Hwnd);
                if (!winA.Visible || !WorkspaceWindows.IsVisibleOnScreen(winA.Hwnd))
                    throw new InvalidOperationException("WorkspaceWindows.Display hid the previous window before the incoming window was visible on screen");

                // Pre-cloak formB before Word maps it so floating/wrong-side TaskPane layout never flashes:
                mgr.CloakPendingSwitch(winB.Hwnd);
                if (WindowsBuildNumber() >= 10240 && !WorkspaceWindows.IsCloaked(winB.Hwnd))
                    throw new InvalidOperationException("CloakPendingSwitch did not cloak incoming window at DWM level");

                // Once Word maps formB onto the screen (still cloaked to DWM), Win32 visibility is true:
                winB.AllowShowOnVisibleSet = true;
                formB.Show();
                Application.DoEvents();
                if (!WorkspaceWindows.IsVisibleOnScreen(winB.Hwnd))
                    throw new InvalidOperationException("Cloaked incoming window must remain Win32-visible for TaskPane layout");
                if (WindowsBuildNumber() >= 10240 && !WorkspaceWindows.IsCloaked(winB.Hwnd))
                    throw new InvalidOperationException("Incoming window lost DWM cloak prematurely on Show()");

                mgr.Uncloak(winB.Hwnd);
                if (WindowsBuildNumber() >= 10240 && WorkspaceWindows.IsCloaked(winB.Hwnd))
                    throw new InvalidOperationException("Uncloak did not clear DWM cloak before revealing destination window");

                mgr.Display(app, winB.Hwnd);
                if (winA.Visible || !mgr.IsHiddenByWorkspace(winA.Hwnd) || !WorkspaceWindows.IsVisibleOnScreen(winB.Hwnd))
                    throw new InvalidOperationException("WorkspaceWindows.Display did not hide previous window after incoming window became visible");
                mgr.Restore(app);
                if (!winA.Visible)
                    throw new InvalidOperationException("WorkspaceWindows.Restore did not reveal hidden window");
            }

            // 3. Clicking '+' on TopTabsPane (Documents.Add(Visible: false)) must transition the hidden
            // window through Word COM Window.Visible = true BEFORE Win32 SetWindowPlacement(SW_SHOWMAXIMIZED),
            // otherwise Word skips mounting the Ribbon, Status Bar, and _WwB document canvas ("white-bar freeze").
            var settingsFile = Path.Combine(ServiceClient.Root, "settings.json");
            Directory.CreateDirectory(ServiceClient.Root);
            var createdForms = new List<Form>();
            try
            {
                File.WriteAllText(settingsFile, "{\"panes\":{\"tabsPosition\":\"top\"}}");
                SharedSettings.InvalidateCache();
                using (var hostCtp = new Form { ClientSize = new Size(800, 80), Opacity = 0, ShowInTaskbar = false })
                using (var form1 = new Form { StartPosition = FormStartPosition.Manual, Bounds = new Rectangle(60, 60, 640, 480), WindowState = FormWindowState.Maximized, ShowInTaskbar = false, Opacity = 0 })
                {
                    hostCtp.Show();
                    var win1 = new MockWordWindow(form1, @"C:\test\陈祖煜-李光伟.docx", true);
                    var app = new MockWordApp(win1, createdForms);
                    var factory = new PaneTestFactory(hostCtp);
                    using (var panes = new TaskPanes(factory))
                    {
                        var controller = new WorkspaceController(app, new WordDocuments(app), () => panes,
                            new OperationTracker(), action => action(), (w, width) => { }, (f, p) => { });
                        controller.Attach();
                        try
                        {
                            controller.ShowTopTabsOnly();
                            Application.DoEvents();
                            if (factory.TopTabs == null)
                                throw new InvalidOperationException("ShowTopTabsOnly did not create TopTabsPane");
                            var topBar = (TopTabsPane)factory.TopTabs.ContentControl;
                            topBar.Width = 760;
                            topBar.Height = TopTabsPane.RecommendedBarHeight(topBar.Font);
                            topBar.PerformLayout();
                            Application.DoEvents();
                            if (topBar.OpenTabItems.Length != 1)
                                throw new InvalidOperationException("Initial TopTabsPane should show 1 open tab");
                            var plus = topBar.NewTabButtonBounds;
                            if (plus.IsEmpty)
                                throw new InvalidOperationException("TopTabsPane '+' new-document button bounds were empty");

                            topBar.SimulateSingleClickAt(new Point(plus.X + plus.Width / 2, plus.Y + plus.Height / 2));
                            Application.DoEvents();

                            if (app.CreatedWindows.Count != 1)
                                throw new InvalidOperationException("Clicking '+' on TopTabsPane did not create a new document");
                            var createdWin = app.CreatedWindows[0];
                            if (!createdWin.ChromeInitialized)
                                throw new InvalidOperationException("ActivateDocument applied Win32 SetWindowPlacement(SW_SHOW*) before Word COM Window.Visible = true, leaving an uninitialized frozen Word shell");
                            if (win1.Visible || !createdWin.Visible)
                                throw new InvalidOperationException("New document switch did not cleanly transition visibility from previous window to new window");
                            var activeTopBar = (TopTabsPane)factory.TopTabs.ContentControl;
                            if (activeTopBar.OpenTabItems.Length != 2)
                                throw new InvalidOperationException("TopTabsPane after '+' click should list both open tabs, got " + activeTopBar.OpenTabItems.Length);

                            // 4. Closing the active window externally (e.g. Ctrl+W / File -> Close) activates
                            // a window that WorkspaceWindows itself hid; Follow must reveal and uncloak it
                            // rather than trapping it invisible behind !nextVisible.
                            app.CloseWindowExternally(createdWin, win1);
                            var deadline = Environment.TickCount + 900;
                            while (!win1.Visible && Environment.TickCount < deadline)
                            {
                                Application.DoEvents();
                                System.Threading.Thread.Sleep(25);
                            }
                            Application.DoEvents();
                            if (!win1.Visible || !WorkspaceWindows.IsVisibleOnScreen(win1.Hwnd))
                                throw new InvalidOperationException("Follow left hidden workspace window invisible after foreground window closed");
                            if (WindowsBuildNumber() >= 10240 && WorkspaceWindows.IsCloaked(win1.Hwnd))
                                throw new InvalidOperationException("Follow left recovered workspace window DWM-cloaked");
                            if (topBar.OpenTabItems.Length != 1)
                                throw new InvalidOperationException("Recovered TopTabsPane should show remaining 1 open tab, got " + topBar.OpenTabItems.Length);
                        }
                        finally
                        {
                            controller.Detach();
                        }
                    }
                }
            }
            finally
            {
                foreach (var f in createdForms) { try { f.Dispose(); } catch { } }
                if (File.Exists(settingsFile)) File.Delete(settingsFile);
                SharedSettings.InvalidateCache();
            }
            Console.WriteLine("PASS: seamless window switch cloaks incoming window layout and preserves visible window until mapped.");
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
                    DocumentPath = @"C:\test\审阅.docx", HistoryPath = @"C:\test\审阅.docx",
                    View = PaneView(merging ? "合入分支  main" : "当前分支  main", merging: merging),
                    Load = branch => CommitHistory.Empty, WorkingState = () => WorkingFor("review", "合并审阅稿", "dirty"),
                    LoadReviewItems = () => {
                        if (failReviewRead) throw new NullReferenceException("模拟 Word 读取修订时返回空对象");
                        return pending.ToList();
                    },
                    ReviewSignature = () => {
                        if (failReviewSignature) throw new NullReferenceException("模拟 Word 切换窗口时批注不可用");
                        return signature;
                    },
                    NavigateReviewItem = item => navigated.Add(item.Text),
                    CanResolveRevisions = editable,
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
                    Named<Label>(pane, "paneBranch").Text != "合入分支  main" || Named<Label>(pane, "paneWorkingState").Text != "合并审阅稿")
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

            // Large-document review fast paths:
            // 1) Non-merge documents with >30 revisions defer full COM enumeration while collapsed;
            // 2) Truncated 80-item batches show the true total count and truncation guidance;
            // 3) Single-click Accept on a >20-item list updates in-memory without re-enumeratingLoadReviewItems.
            var largeLoadCalls = 0;
            var totalLargeRevisions = 240;
            var totalLargeComments = 12;
            var isLargeMerge = false;
            var batch = new List<DocumentReviewItem>();
            for (var c = 1; c <= totalLargeComments; c++)
                batch.Add(DocumentReviewItem.ForComment(new DocumentComment { Index = c, Page = 0, Author = "导师", Text = "批注 " + c, ScopeStart = c * 10 }));
            for (var r = 1; r <= WordDocuments.MaxPaneRevisions; r++)
                batch.Add(new DocumentReviewItem { Index = r, StoryType = 1, StoryIndex = 0, Page = 0, RevisionType = 2, Author = "审阅人",
                    Text = "长文档修订 " + r, RangeText = "长文档修订 " + r, ScopeStart = 500 + r * 20, ScopeEnd = 510 + r * 20 });

            using (var host = new Form { ClientSize = new Size(420, 640), Opacity = 0 })
            using (var pane = new HistoryPane { Dock = DockStyle.Fill })
            {
                host.Controls.Add(pane);
                pane.Bind(() => new HistoryPaneData
                {
                    DocumentPath = @"C:\test\复杂长文档.docx", HistoryPath = @"C:\test\复杂长文档.docx",
                    View = PaneView(isLargeMerge ? "合入分支  main" : "当前分支  main", merging: isLargeMerge),
                    Load = branch => CommitHistory.Empty,
                    WorkingState = () => WorkingFor("clean", "与最新提交一致", "clean"),
                    DocumentCommentCount = () => totalLargeComments,
                    DocumentRevisionCount = () => totalLargeRevisions,
                    ReviewSignature = () => totalLargeComments + ":" + totalLargeRevisions,
                    CanResolveRevisions = true,
                    LoadReviewItems = () => { largeLoadCalls++; return batch.ToList(); },
                    ResolveReviewItem = (item, accept) =>
                    {
                        batch.Remove(item);
                        totalLargeRevisions--;
                        return true;
                    }
                }, (path, action, first, second) => { });
                host.Show();
                pane.Reload();
                var titleLabel = Named<Label>(pane, "reviewTitle");
                var statusLabel = Named<Label>(pane, "reviewStatus");
                var acceptBtn = Named<Button>(pane, "acceptRevision");
                var list = Named<ListBox>(pane, "reviewList");
                if (largeLoadCalls != 0 || pane.IsReviewExpanded || titleLabel.Text != "批注 12 · 修订 240")
                    throw new InvalidOperationException("Non-merge large document did not defer heavy review enumeration while collapsed");

                // Switch to a pending merge draft: auto-expands, loads capped 80 revisions, and shows truncation notice.
                isLargeMerge = true;
                pane.Reload();
                if (largeLoadCalls != 1 || !pane.IsReviewExpanded || titleLabel.Text != "剩余修订 240 条 · 批注 12" ||
                    !statusLabel.Text.Contains("80") || Named<Button>(pane, "commit").Enabled)
                    throw new InvalidOperationException("Large merge draft did not show true total count or truncation notice");

                // Select the first revision (after 12 comments) and click Accept: must NOT call LoadReviewItems again!
                var firstRevIdx = Enumerable.Range(0, list.Items.Count).First(i => ((string)list.Items[i]).Contains("长文档修订 1"));
                list.SelectedIndex = firstRevIdx;
                acceptBtn.PerformClick();
                if (largeLoadCalls != 1 || titleLabel.Text != "剩余修订 239 条 · 批注 12")
                    throw new InvalidOperationException("Single-click Accept on a large revision list triggered a full COM rescan");
            }

            // High-comment document with few revisions (e.g. 200 comments + 5 revisions):
            // must also defer while collapsed, and show comment truncation notice (80) when expanded.
            var commentHeavyLoads = 0;
            var commentHeavyBatch = new List<DocumentReviewItem>();
            for (var c = 1; c <= WordDocuments.MaxPaneComments; c++)
                commentHeavyBatch.Add(DocumentReviewItem.ForComment(new DocumentComment { Index = c, Page = 0, Author = "导师", Text = "批注 " + c, ScopeStart = c * 10 }));
            for (var r = 1; r <= 5; r++)
                commentHeavyBatch.Add(new DocumentReviewItem { Index = r, StoryType = 1, StoryIndex = 0, Page = 0, RevisionType = 1, Author = "审阅人",
                    Text = "少量修订 " + r, RangeText = "少量修订 " + r, ScopeStart = 2000 + r * 20, ScopeEnd = 2010 + r * 20 });
            using (var host = new Form { ClientSize = new Size(420, 640), Opacity = 0 })
            using (var pane = new HistoryPane { Dock = DockStyle.Fill })
            {
                host.Controls.Add(pane);
                pane.Bind(() => new HistoryPaneData
                {
                    DocumentPath = @"C:\test\多批注文档.docx", HistoryPath = @"C:\test\多批注文档.docx",
                    View = PaneView("当前分支  main", merging: false),
                    Load = branch => CommitHistory.Empty,
                    WorkingState = () => WorkingFor("clean", "与最新提交一致", "clean"),
                    DocumentCommentCount = () => 200,
                    DocumentRevisionCount = () => 5,
                    ReviewSignature = () => "200:5",
                    CanResolveRevisions = true,
                    LoadReviewItems = () => { commentHeavyLoads++; return commentHeavyBatch.ToList(); }
                }, (path, action, first, second) => { });
                host.Show();
                pane.Reload();
                var titleLabel = Named<Label>(pane, "reviewTitle");
                var statusLabel = Named<Label>(pane, "reviewStatus");
                if (commentHeavyLoads != 0 || pane.IsReviewExpanded || titleLabel.Text != "批注 200 · 修订 5")
                    throw new InvalidOperationException("High-comment document with few revisions did not defer COM enumeration while collapsed");
                typeof(Control).GetMethod("OnClick", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)
                    .Invoke(titleLabel, new object[] { EventArgs.Empty });
                if (commentHeavyLoads != 1 || !pane.IsReviewExpanded || titleLabel.Text != "批注 200 · 修订 5" || !statusLabel.Text.Contains("80"))
                    throw new InvalidOperationException("Expanded high-comment document did not show capped 80-comment truncation notice");
                Console.WriteLine("PASS: large-document review deferred loading, truncation notice, and O(1) single-item resolution.");
            }
        }

        private sealed class RibbonTestControl : IRibbonControl
        {
            public string Id { get; set; }
            public object Context { get { return null; } }
            public string Tag { get { return null; } }
        }

        private sealed class StubRibbonUI : IRibbonUI
        {
            internal int Invalidations;
            public void Invalidate() { Invalidations++; }
            public void InvalidateControl(string controlId) { }
        }

        private static void VerifyRibbon(string repoRoot)
        {
            var binDir = Path.Combine(repoRoot, "bin");
            VerifyRibbonMarkup(RibbonView.Markup());
            var connect = new Connect();
            if (connect.GetCustomUI("Microsoft.Word.Document") != RibbonView.Markup())
                throw new InvalidOperationException("Ribbon without a host must return the Word markup");
            var stubRibbon = new StubRibbonUI();
            connect.OnRibbonLoad(stubRibbon);
            connect.Context.InvalidateRibbon();
            if (stubRibbon.Invalidations != 1)
                throw new InvalidOperationException("Ribbon invalidation did not invoke IRibbonUI.Invalidate()");
            if (!connect.OnWordGitTabShown(null))
                throw new InvalidOperationException("Ribbon tab callback must keep WordGitSettings enabled");
            if (typeof(IWordGitActions).GetMethod("OnMergeReview") != null || typeof(IWordGitActions).GetMethod("OnCheckUpdates") != null)
                throw new InvalidOperationException("Ribbon callbacks without a button must stay removed");
            if (typeof(IWordGitActions).GetMethod("GetImage") == null || connect.GetImage(null) == null ||
                typeof(IWordGitActions).GetMethod("OnRibbonLoad") == null ||
                typeof(IWordGitActions).GetMethod("GetLabel") == null ||
                typeof(IWordGitActions).GetMethod("GetSupertip") == null)
                throw new InvalidOperationException("Ribbon dynamic COM callbacks are missing");
            if (RibbonMarkup.ButtonIds.Contains("WordGitAbout") || !RibbonMarkup.ButtonIds.Contains("WordGitSettings"))
                throw new InvalidOperationException("WordGitAbout should be merged into WordGitSettings in the Ribbon");
            var guardMethods = typeof(AddInContext).GetMethods(
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public)
                .Where(m => m.Name == "Guard").ToArray();
            if (guardMethods.Length != 1 || guardMethods[0].GetParameters().Length != 1)
                throw new InvalidOperationException("AddInContext.Guard must not carry an unconditional finally-refresh flag that flickers the pane on cancelled dialogs");

            // Switching language in memory must update GetLabel / GetSupertip immediately for IRibbonUI.Invalidate().
            var savedEnvLang = Environment.GetEnvironmentVariable("WORDGIT_LANGUAGE");
            var savedCode = UiLanguage.Code;
            try
            {
                if (UiText.PaneTitle != "提交图")
                    throw new InvalidOperationException("Chinese history pane title must be 提交图");
                Environment.SetEnvironmentVariable("WORDGIT_LANGUAGE", null);
                UiLanguage.Apply("en");
                if (UiText.PaneTitle != "Commit Graph" ||
                    connect.GetLabel(new RibbonTestControl { Id = "WordGitVersions" }) != "Commit & Review" ||
                    connect.GetLabel(new RibbonTestControl { Id = "WordGitInformation" }) != "WordGit" ||
                    connect.GetLabel(new RibbonTestControl { Id = "WordGitSettings" }) != "Settings" ||
                    !connect.GetSupertip(new RibbonTestControl { Id = "WordGitSettings" }).Contains("settings"))
                    throw new InvalidOperationException("Ribbon GetLabel/GetSupertip or pane title did not switch to English live");
            }
            finally
            {
                Environment.SetEnvironmentVariable("WORDGIT_LANGUAGE", null);
                UiLanguage.Apply(savedCode);
                Environment.SetEnvironmentVariable("WORDGIT_LANGUAGE", savedEnvLang);
            }

            // Both ribbons are generated from shared/ribbon.json: same tab, groups, sizes, tooltips and buttons in the same order.
            var word = new System.Xml.XmlDocument();
            word.LoadXml(RibbonView.Markup());
            var wps = new System.Xml.XmlDocument();
            wps.Load(Path.Combine(repoRoot, "addins", "wps", "ribbon.xml"));
            Func<System.Xml.XmlDocument, bool, string[]> ids = (document, dynamicText) => document.SelectNodes("//*[@id]").Cast<System.Xml.XmlElement>()
                .Where(node => node.LocalName != "box")
                .Select(node =>
                {
                    var id = node.GetAttribute("id");
                    var tip = dynamicText ? (node.LocalName == "button" ? connect.GetSupertip(new RibbonTestControl { Id = id }) : "") : node.GetAttribute("supertip");
                    return node.LocalName + ":" + id + ":" + node.GetAttribute("size") + ":" + tip;
                }).ToArray();
            if (!ids(word, true).SequenceEqual(ids(wps, false)) || ids(word, true).Length != 26)
                throw new InvalidOperationException("Word and WPS ribbons differ in ids, sizes, order or tooltips");
            var wpsBoxes = wps.GetElementsByTagName("box").Cast<System.Xml.XmlElement>().ToArray();
            if (wpsBoxes.Length != 3 || wpsBoxes.Any(b => b.GetAttribute("boxStyle") != "vertical"))
                throw new InvalidOperationException("WPS ribbon must wrap each 3-button normal stack in <box boxStyle=\"vertical\">");

            // Every button must have a unique icon, return a valid IPictureDisp, and render with transparent corners in light & dark themes.
            var seenIcons = new HashSet<string>(StringComparer.Ordinal);
            foreach (var buttonId in RibbonMarkup.ButtonIds)
            {
                bool large;
                var icon = RibbonMarkup.IconOf(buttonId, out large);
                if (!seenIcons.Add(icon))
                    throw new InvalidOperationException("Duplicate Ribbon icon assigned to " + buttonId + ": " + icon);
                if (connect.GetImage(new RibbonTestControl { Id = buttonId }) == null)
                    throw new InvalidOperationException("Ribbon GetImage callback returned null for " + buttonId);
                foreach (var dark in new[] { false, true })
                using (var bitmap = RibbonIcons.BitmapFor(icon, large ? 48 : 24, large, dark))
                {
                    var opaque = 0;
                    for (var y = 0; y < bitmap.Height; y++)
                        for (var x = 0; x < bitmap.Width; x++)
                            if (bitmap.GetPixel(x, y).A > 0) opaque++;
                    if (opaque < (large ? 60 : 18))
                        throw new InvalidOperationException("Custom Ribbon icon is empty: " + icon);
                    if (bitmap.GetPixel(0, 0).A != 0 || bitmap.GetPixel(bitmap.Width - 1, bitmap.Height - 1).A != 0)
                        throw new InvalidOperationException("Custom Ribbon icon lost alpha transparency: " + icon);
                }
            }
            if (Directory.Exists(binDir))
            {
                RenderRibbonPreview(word, Path.Combine(binDir, "ribbon-preview-light.png"), false);
                RenderRibbonPreview(word, Path.Combine(binDir, "ribbon-preview-dark.png"), true);
            }
        }

        private static void RenderRibbonPreview(System.Xml.XmlDocument ribbon, string outputPath, bool dark)
        {
            var bg = dark ? Color.FromArgb(38, 38, 38) : Color.FromArgb(243, 244, 246);
            var sep = dark ? Color.FromArgb(68, 68, 68) : Color.FromArgb(212, 216, 222);
            var textFg = dark ? Color.FromArgb(236, 236, 236) : Color.FromArgb(34, 40, 49);
            var groupFg = dark ? Color.FromArgb(156, 163, 175) : Color.FromArgb(107, 114, 128);
            var groups = ribbon.GetElementsByTagName("group").Cast<System.Xml.XmlElement>().ToArray();
            using (var font = new Font("Microsoft YaHei UI", 9f, FontStyle.Regular, GraphicsUnit.Point))
            using (var groupFont = new Font("Microsoft YaHei UI", 8f, FontStyle.Regular, GraphicsUnit.Point))
            using (var canvas = new Bitmap(1320, 126))
            using (var g = Graphics.FromImage(canvas))
            {
                g.Clear(bg);
                g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.HighQuality;
                var x = 14;
                foreach (var grp in groups)
                {
                    var groupStart = x;
                    var buttons = grp.ChildNodes.OfType<System.Xml.XmlElement>().Where(n => n.LocalName == "button").ToArray();
                    var idx = 0;
                    while (idx < buttons.Length)
                    {
                        var btn = buttons[idx];
                        bool large;
                        var icon = RibbonMarkup.IconOf(btn.GetAttribute("id"), out large);
                        if (large)
                        {
                            var caption = RibbonMarkup.LabelOf(btn.GetAttribute("id")).Replace("\u2060", "");
                            var textWidth = Math.Max(52, TextRenderer.MeasureText(caption, font).Width + 10);
                            using (var bmp = RibbonIcons.BitmapFor(icon, 36, true, dark))
                                g.DrawImage(bmp, x + (textWidth - 36) / 2, 10, 36, 36);
                            TextRenderer.DrawText(g, caption, font, new Rectangle(x, 50, textWidth, 44), textFg, bg,
                                TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak);
                            x += textWidth + 4;
                            idx++;
                        }
                        else
                        {
                            var colWidth = 0;
                            var count = 0;
                            while (idx + count < buttons.Length && count < 3 && buttons[idx + count].GetAttribute("size") == "normal")
                            {
                                var cap = RibbonMarkup.LabelOf(buttons[idx + count].GetAttribute("id")).Replace("\u2060", "");
                                colWidth = Math.Max(colWidth, 24 + TextRenderer.MeasureText(cap, font).Width + 10);
                                count++;
                            }
                            for (var row = 0; row < count; row++)
                            {
                                var sub = buttons[idx + row];
                                bool subLarge;
                                var subIcon = RibbonMarkup.IconOf(sub.GetAttribute("id"), out subLarge);
                                var cap = RibbonMarkup.LabelOf(sub.GetAttribute("id")).Replace("\u2060", "");
                                var ry = 10 + row * 28;
                                using (var bmp = RibbonIcons.BitmapFor(subIcon, 18, false, dark))
                                    g.DrawImage(bmp, x + 2, ry + 3, 18, 18);
                                TextRenderer.DrawText(g, cap, font, new Rectangle(x + 24, ry, colWidth - 24, 24), textFg, bg,
                                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                            }
                            x += colWidth + 6;
                            idx += count;
                        }
                    }
                    var groupCaption = RibbonMarkup.LabelOf(grp.GetAttribute("id"));
                    var groupWidth = Math.Max(x - groupStart, TextRenderer.MeasureText(groupCaption, groupFont).Width + 12);
                    x = groupStart + groupWidth;
                    TextRenderer.DrawText(g, groupCaption, groupFont, new Rectangle(groupStart, 98, groupWidth, 22), groupFg, bg,
                        TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
                    x += 8;
                    using (var pen = new Pen(sep, 1f))
                        g.DrawLine(pen, x, 10, x, 114);
                    x += 10;
                }
                using (var cropped = new Bitmap(Math.Min(canvas.Width, x + 6), canvas.Height))
                using (var cg = Graphics.FromImage(cropped))
                {
                    cg.DrawImage(canvas, 0, 0);
                    cropped.Save(outputPath);
                }
            }
        }

        private static void VerifyRibbonMarkup(string markup)
        {
            var ribbon = new System.Xml.XmlDocument();
            ribbon.LoadXml(markup);
            if (ribbon.DocumentElement == null || ribbon.DocumentElement.GetAttribute("onLoad") != "OnRibbonLoad")
                throw new InvalidOperationException("Word ribbon XML must declare onLoad=\"OnRibbonLoad\" for live invalidation");
            var tab = ribbon.GetElementsByTagName("tab").Cast<System.Xml.XmlElement>().Single();
            if (tab.GetAttribute("label") != "WordGit")
                throw new InvalidOperationException("Unexpected WordGit tab label");
            var groups = tab.ChildNodes.OfType<System.Xml.XmlElement>().Where(node => node.LocalName == "group").ToArray();
            if (groups.Any(group => group.GetAttribute("getLabel") != "GetLabel" || !String.IsNullOrEmpty(group.GetAttribute("label"))))
                throw new InvalidOperationException("Ribbon groups must use getLabel=\"GetLabel\" for live language switching");
            if (!groups.Select(group => RibbonMarkup.LabelOf(group.GetAttribute("id"))).SequenceEqual(new[] { "提交与审阅", "分支", "历史旧版", "项目管理", "远程协作", "WordGit" }))
                throw new InvalidOperationException("Unexpected Ribbon group order");
            if (groups.Any(group => group.ChildNodes.OfType<System.Xml.XmlElement>().Any(node => node.GetAttribute("onAction") == "OnCompressHistory")))
                throw new InvalidOperationException("Storage optimization is exposed as a primary Ribbon button");
            var buttons = ribbon.GetElementsByTagName("button").Cast<System.Xml.XmlElement>().ToArray();
            var callbacks = buttons.Select(button => button.GetAttribute("onAction")).ToArray();
            if (buttons.Length != 19 || callbacks.Distinct().Count() != 19 || !callbacks.Contains("OnDeleteBranch") ||
                callbacks.Contains("OnMergeReview") || callbacks.Contains("OnCheckUpdates") || callbacks.Contains("OnAbout") ||
                buttons.Any(button => button.GetAttribute("getLabel") != "GetLabel" || button.GetAttribute("getSupertip") != "GetSupertip") ||
                !buttons.Any(button => button.GetAttribute("id") == "WordGitImportReview" &&
                    RibbonMarkup.LabelOf(button.GetAttribute("id")) == "返稿\n合并" && button.GetAttribute("size") == "large") ||
                !buttons.Any(button => button.GetAttribute("id") == "WordGitWorkspace" &&
                    RibbonMarkup.LabelOf(button.GetAttribute("id")) == "项目\n侧栏" && button.GetAttribute("size") == "large") ||
                !buttons.Any(button => button.GetAttribute("id") == "WordGitProject" &&
                    RibbonMarkup.LabelOf(button.GetAttribute("id")) == "项目\n概览" && button.GetAttribute("size") == "large") ||
                !callbacks.Contains("OnImportReview") ||
                !buttons.Any(button => button.GetAttribute("onAction") == "OnSettings" &&
                    button.GetAttribute("getEnabled") == "OnWordGitTabShown" &&
                    RibbonMarkup.LabelOf(button.GetAttribute("id")).Replace("\u2060", "") == "设置" && button.GetAttribute("size") == "large") ||
                callbacks.Contains("OnDataDirectory") ||
                new[] { "OnWorkspace", "OnProject", "OnLinkRemote", "OnCloneRemote", "OnFetchRemote", "OnPullRemote", "OnPushRemote" }.Any(action => !callbacks.Contains(action)) ||
                callbacks.Contains("OnCompressHistory") || ribbon.GetElementsByTagName("menu").Cast<System.Xml.XmlElement>().Any(menu => menu.GetAttribute("id") == "WordGitMaintenance") ||
                buttons.Any(button => !String.IsNullOrEmpty(button.GetAttribute("imageMso")) || button.GetAttribute("getImage") != "GetImage") ||
                callbacks.Any(callback => typeof(IWordGitActions).GetMethod(callback) == null || typeof(Connect).GetMethod(callback) == null))
                throw new InvalidOperationException("Missing Ribbon button, icon, or COM callback");
            // Large 4-CJK-character captions wrap cleanly after the 2nd character; normal buttons stay single-line.
            foreach (var button in buttons)
            {
                var label = RibbonMarkup.LabelOf(button.GetAttribute("id"));
                var size = button.GetAttribute("size");
                var plain = label.Replace("\u2060", "").Replace("\u200B", "").Replace("\n", "").Replace("\r", "");
                if (size == "normal")
                {
                    if (label.Contains("\n") || label.Contains("\r"))
                        throw new InvalidOperationException("Normal-sized Ribbon button must stay on one line: " + button.GetAttribute("id"));
                }
                else if (plain.Length == 4 && plain.All(ch => ch >= 0x4E00 && ch <= 0x9FFF))
                {
                    if (label != plain.Substring(0, 2) + "\n" + plain.Substring(2, 2))
                        throw new InvalidOperationException("Four-character large Ribbon label must break after the 2nd character: " + button.GetAttribute("id"));
                }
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
                DocumentPath = @"C:\test\当前稿.docx", HistoryPath = @"C:\test\当前稿.docx", Head = items[0].Id,
                View = PaneView("当前分支  main", LinkedRemote, "[ { 'value': '', 'label': '全部分支' }, { 'value': 'main', 'label': 'main' }, " +
                    "{ 'value': 'refs/remotes/origin/main', 'label': '远程 origin/main' } ]"),
                Load = filter => { lastFilter = filter; return filter == null ? graph : Linear(items[0], items[1]); },
                WorkingState = () => CleanCopy,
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
                var remoteLine = Named<Label>(pane, "remoteStatus");
                if (remoteLine.Text != "项目「论文」 · origin/main · 领先 2 / 落后 1" || remoteLine.ForeColor != PaneTheme.Light.Ink)
                    throw new InvalidOperationException("Remote synchronization line is not the kernel's");
                host.Show();
                foreach (var name in new[] { "fetchRemote", "pullRemote", "pushRemote" })
                    Named<Button>(pane, name).PerformClick();
                if (!actions.SequenceEqual(new[] { HistoryAction.FetchRemote, HistoryAction.PullRemote, HistoryAction.PushRemote }))
                    throw new InvalidOperationException("Remote buttons sent the wrong actions");
                var filter = Named<ComboBox>(pane, "branchFilter");
                SelectBranch(filter, "refs/remotes/origin/main");
                if (filter.Text != "远程 origin/main" || lastFilter != "refs/remotes/origin/main" || Named<DataGridView>(pane, "commitGraph").RowCount != 2)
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
            // A project/status `project` as views.rs fills it in.
            const string files =
                "{ 'id': 'thesis-1111', 'path': '论文.docx', 'branch': 'main', 'workingState': 'clean', " +
                "  'view': { 'local': '与最新提交一致', 'remote': '领先 1 / 落后 0', 'state': '与最新提交一致 · 领先 1 / 落后 0', 'tone': 'normal' } }, " +
                "{ 'id': 'ch1-2222', 'path': '章节/第一章.docx', 'branch': '老师返稿', 'workingState': 'changed', " +
                "  'view': { 'local': '有未提交修改', 'remote': '尚未推送', 'state': '有未提交修改 · 尚未推送', 'tone': 'normal' } }";
            const string missing =
                ", { 'id': 'old-3333', 'path': '旧稿.docx', 'branch': 'main', 'workingState': 'missing', " +
                "  'view': { 'local': '文件不在原位置', 'remote': null, 'state': '文件不在原位置', 'tone': 'warning' } }";
            Func<string, ProjectOverview> project = extra => ProjectOverview.From(KernelJson(
                "{ 'root': 'C:\\\\稿件\\\\毕业设计', 'url': 'https://git.example.com/team/thesis.git', 'untracked': [ '附录/草稿.docx' ], " +
                "'files': [ " + files + extra + " ], " +
                "'incoming': [ { 'id': '答辩-3fa2', 'path': '答辩/答辩稿.docx', 'blocked': false, " +
                "  'view': { 'local': '尚未获取', 'remote': '协作者新增', 'state': '协作者新增 · 尚未获取', 'tone': 'muted' } } ], " +
                "'view': { 'name': '毕业设计', 'title': 'WordGit · 项目「毕业设计」', 'folder': '项目文件夹：C:\\\\稿件\\\\毕业设计', " +
                "  'remote': '远程仓库：https://git.example.com/team/thesis.git', " +
                "  'untracked': { 'local': '尚未提交', 'remote': null, 'state': '尚未提交', 'tone': 'muted' } } }"));
            var overview = project("");
            using (var dialog = ProjectDialog.ForProject(overview))
            {
                Render(dialog, Path.Combine(output, "project-overview.png"));
                dialog.Size = dialog.MinimumSize;
                Render(dialog, Path.Combine(output, "project-overview-min.png"));
                var list = dialog.Documents;
                if (list.Items.Count != 4 || list.Items[0].SubItems[3].Text != "领先 1 / 落后 0" || list.Items[1].SubItems[3].Text != "尚未推送" ||
                    list.Items[2].SubItems[2].Text != "尚未获取" || list.Items[2].SubItems[3].Text != "协作者新增" ||
                    list.Items[3].SubItems[2].Text != "尚未提交" || list.Items[3].SubItems[3].Text != "—" ||
                    list.Items[2].Tag != null || (string)list.Items[3].Tag != @"C:\稿件\毕业设计\附录\草稿.docx")
                    throw new InvalidOperationException("Project overview lists the wrong documents");
                if (dialog.Text != "WordGit · 项目「毕业设计」" || Named<Label>(dialog, "projectFolder").Text != @"项目文件夹：C:\稿件\毕业设计" ||
                    Named<Label>(dialog, "projectRemote").Text != "远程仓库：https://git.example.com/team/thesis.git" ||
                    list.Items[2].ForeColor != PaneTheme.Light.MutedInk)
                    throw new InvalidOperationException("Project overview did not show the kernel's texts");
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
            overview = project(missing);
            using (var dialog = ProjectDialog.ForProject(overview))
            {
                dialog.Show();
                var list = dialog.Documents;
                list.Items[2].Selected = true;
                if (Named<Button>(dialog, "projectOpen").Enabled || !Named<Button>(dialog, "projectRelink").Enabled ||
                    list.Items[2].SubItems[3].Text != "—" || list.Items[2].ForeColor != PaneTheme.Light.DirtyInk)
                    throw new InvalidOperationException("Missing project file must enable relink and disable open");
            }
            VerifyWorkspacePane(output);
        }

        private static void VerifyWorkspacePane(string output)
        {
            VerifyWorkspaceTabTracker();
            VerifySmartWorkspaceFolderFollow();
            var settingsFile = Path.Combine(ServiceClient.Root, "settings.json");
            Directory.CreateDirectory(ServiceClient.Root);
            File.WriteAllText(settingsFile, "{\"panes\":{\"tabsPosition\":\"sidebar\"}}");
            SharedSettings.InvalidateCache();
            try
            {
            using (var host = new Form { ClientSize = new Size(340, 620), ShowInTaskbar = false })
            using (var pane = new WorkspacePane { Dock = DockStyle.Fill })
            {
                host.Controls.Add(pane);
                var cache = new Dictionary<string, WorkspaceListing>(StringComparer.OrdinalIgnoreCase);
                var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                var selectedFolders = new List<string>();
                // workspace/list responses as the kernel sends them (views.rs adds every `view`).
                var inProject = true;
                var project = "'project': { 'root': 'C:\\\\稿件\\\\毕业设计', 'url': 'https://git.example.com/team/thesis.git', 'missingCount': 1, " +
                    "'view': { 'label': 'WordGit 项目 · 已关联远程 · 1 份待关联', 'tone': 'warning', " +
                    "'tooltip': '项目目录：C:\\\\稿件\\\\毕业设计\\n远程：https://git.example.com/team/thesis.git' } }";
                var appendix = WorkspaceListing.From(KernelJson("{ 'entries': [ { 'name': '实验数据.docx', 'path': 'C:\\\\稿件\\\\毕业设计\\\\附录\\\\实验数据.docx', " +
                    "'directory': false, 'gitState': 'clean', 'ahead': 0, 'behind': 0, " +
                    "'view': { 'badge': '', 'tone': 'normal', 'tooltip': '状态：与最新提交一致' } } ] }"));
                Func<WorkspaceListing> top = () => WorkspaceListing.From(KernelJson("{ 'truncated': true, 'limit': 500, 'total': 520, 'entries': [ " +
                    "{ 'name': '附录', 'path': 'C:\\\\稿件\\\\毕业设计\\\\附录', 'directory': true }, " +
                    "{ 'name': '论文.docx', 'path': 'C:\\\\稿件\\\\毕业设计\\\\论文.docx', 'directory': false, 'gitState': 'changed', 'ahead': 1, 'behind': 0, " +
                    "  'view': { 'badge': '● ↑1', 'tone': 'dirty', 'tooltip': '状态：有未提交修改\\n领先远程 1 个版本' } }, " +
                    "{ 'name': '草稿.docx', 'path': 'C:\\\\稿件\\\\毕业设计\\\\草稿.docx', 'directory': false, 'gitState': 'untracked', 'ahead': 0, 'behind': 0, " +
                    "  'view': { 'badge': '未提交', 'tone': 'muted', 'tooltip': '状态：尚未纳入版本' } } ]" +
                    (inProject ? ", " + project : "") + " }"));
                var newDocCount = 0;
                var tabs = new[]
                {
                    new WorkspaceTab(new WorkspaceOpenDoc { Key = @"C:\稿件\毕业设计\论文.docx", DisplayName = "论文.docx", FullPath = @"C:\稿件\毕业设计\论文.docx", IsModified = true, Kind = WorkspaceDocKind.Normal }, false),
                    new WorkspaceTab(new WorkspaceOpenDoc { Key = @"C:\稿件\甲方\论文.docx", DisplayName = "论文.docx", FullPath = @"C:\稿件\甲方\论文.docx", IsCompatibility = true, IsReadOnly = true, Kind = WorkspaceDocKind.Normal }, true),
                    new WorkspaceTab(new WorkspaceOpenDoc { Key = Path.Combine(AppPaths.Sessions, "demo", "论文-版本对比.docx"), DisplayName = "论文-版本对比.docx", FullPath = Path.Combine(AppPaths.Sessions, "demo", "论文-版本对比.docx"), EphemeralSession = true, Kind = WorkspaceDocKind.Compare }, false),
                    new WorkspaceTab(new WorkspaceOpenDoc { Key = @"pvw|C:\稿件\外审.docx", DisplayName = "外审.docx", FullPath = @"C:\稿件\外审.docx", IsProtectedView = true, IsReadOnly = true, Kind = WorkspaceDocKind.ProtectedView }, false),
                    WorkspaceTab.Section("最近关闭"),
                    new WorkspaceTab(@"C:\稿件\毕业设计\旧稿.docx", false),
                };
                var openedTabs = new List<string>();
                var activeFile = @"C:\稿件\毕业设计\论文.docx";
                var treeOps = new List<string>();
                var callbacks = new WorkspaceHost
                {
                    ReadFolder = folder => folder == @"C:\稿件\毕业设计\附录" ? appendix : top(),
                    ReadTabs = () => tabs,
                    ActiveFile = () => activeFile,
                    CreateDocInFolder = dir => { treeOps.Add("newDoc:" + dir); return Path.Combine(dir, "草稿.docx"); },
                    CreateFolderInFolder = dir => { treeOps.Add("newFolder:" + dir); return Path.Combine(dir, "附录"); },
                    DuplicateTreeFile = p => { treeOps.Add("dup:" + p); return @"C:\稿件\毕业设计\草稿.docx"; },
                    RenameTreeItem = (p, isDir) => { treeOps.Add("ren:" + isDir + ":" + p); return p; },
                    DeleteTreeItem = (p, isDir) => { treeOps.Add("del:" + isDir + ":" + p); return true; },
                    OpenFile = (p, r) => openedTabs.Add(p),
                    ReorderTab = (key, targetIndex) =>
                    {
                        var openLen = tabs.TakeWhile(t => !t.IsSection && !t.History).Count();
                        var fromIdx = Array.FindIndex(tabs, 0, openLen, t => String.Equals(t.Path, key, StringComparison.OrdinalIgnoreCase));
                        if (fromIdx < 0) return false;
                        var clamped = Math.Max(0, Math.Min(openLen - 1, targetIndex));
                        if (fromIdx == clamped) return false;
                        var listCopy = tabs.ToList();
                        var movedItem = listCopy[fromIdx];
                        listCopy.RemoveAt(fromIdx);
                        listCopy.Insert(clamped, movedItem);
                        tabs = listCopy.ToArray();
                        return true;
                    },
                    NewDocument = () => newDocCount++,
                    CloseFile = p => { },
                    CloseOtherFiles = p => { },
                    CloseAllFiles = () => { },
                    ToggleLockTab = p => true,
                    DetachFile = p => { },
                    ReattachFile = p => { },
                    SideBySideFile = p => { },
                    SaveFile = p => { },
                    SaveFileAs = p => { },
                    EnableEditing = p => { },
                    RenameFile = p => { },
                    RevealInExplorer = p => { },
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
                if (list.Items.Count != 6 || !((WorkspaceTab)list.Items[4]).IsSection)
                    throw new InvalidOperationException("Workspace tabs did not render all OfficeTab items and the history section divider");

                // Real Win32 HWND mouse drag simulation while ListBox already holds keyboard focus:
                // 1) Drag row 1 up above row 0 (y = -15) -> live swaps to slot 0 without triggering OpenFile!
                list.Focus();
                Application.DoEvents();
                var row0Rect = list.GetItemRectangle(0);
                var row1Rect = list.GetItemRectangle(1);
                var originalRow0Path = ((WorkspaceTab)list.Items[0]).Path;
                var originalRow1Path = ((WorkspaceTab)list.Items[1]).Path;
                SendMessage(list.Handle, 0x0201, (IntPtr)1, MakeMouseLParam(40, row1Rect.Top + row1Rect.Height / 2));
                SendMessage(list.Handle, 0x0200, (IntPtr)1, MakeMouseLParam(40, -15));
                SendMessage(list.Handle, 0x0202, IntPtr.Zero, MakeMouseLParam(40, -15));
                if (((WorkspaceTab)list.Items[0]).Path != originalRow1Path ||
                    ((WorkspaceTab)list.Items[1]).Path != originalRow0Path ||
                    openedTabs.Count != 0)
                    throw new InvalidOperationException("Focused ListBox upward drag failed or accidentally triggered OpenFile");

                // 2) Immediate rapid back-to-back drag (WM_LBUTTONDBLCLK 0x0203) dragging row 0 just 1/3 into row 1 -> swaps back!
                SendMessage(list.Handle, 0x0203, (IntPtr)1, MakeMouseLParam(40, row0Rect.Top + row0Rect.Height / 2));
                SendMessage(list.Handle, 0x0200, (IntPtr)1, MakeMouseLParam(40, row1Rect.Top + row1Rect.Height / 3));
                SendMessage(list.Handle, 0x0202, IntPtr.Zero, MakeMouseLParam(40, row1Rect.Top + row1Rect.Height / 3));
                if (((WorkspaceTab)list.Items[0]).Path != originalRow0Path ||
                    ((WorkspaceTab)list.Items[1]).Path != originalRow1Path ||
                    openedTabs.Count != 0)
                    throw new InvalidOperationException("Rapid WM_LBUTTONDBLCLK downward drag failed to swap back cleanly");

                // 3) Normal click without dragging still opens the clicked tab.
                SendMessage(list.Handle, 0x0201, (IntPtr)1, MakeMouseLParam(40, row0Rect.Top + row0Rect.Height / 2));
                SendMessage(list.Handle, 0x0202, IntPtr.Zero, MakeMouseLParam(40, row0Rect.Top + row0Rect.Height / 2));
                if (openedTabs.Count != 1 || openedTabs[0] != originalRow0Path)
                    throw new InvalidOperationException("Normal click after drag did not invoke OpenFile");
                var newDocButton = Named<Button>(pane, "newDocument");
                if (!newDocButton.Visible)
                    throw new InvalidOperationException("Workspace tabs toolbar did not render the New Document button");
                newDocButton.PerformClick();
                if (newDocCount != 1)
                    throw new InvalidOperationException("Clicking New Document button did not invoke host.NewDocument");
                var menuCancel = new System.ComponentModel.CancelEventArgs();
                var tabMenu = pane.TabMenuFor(tabs[0], menuCancel);
                var tabMenuNames = tabMenu.Items.Cast<ToolStripItem>().Select(i => i.Name ?? "").ToArray();
                foreach (var expectedItem in new[] { "saveTab", "saveAsTab", "renameTab", "lockTab", "detachTab", "sideBySideTab", "closeTab", "revealExplorer", "copyTabPath", "copyFileName" })
                    if (!tabMenuNames.Contains(expectedItem))
                        throw new InvalidOperationException("OfficeTab context menu missing item: " + expectedItem);
                if (tabMenuNames.Any(n => n == "closeOtherTabs" || n == "closeBelowTabs" || n == "closeRightTabs" || n == "closeAllTabs"))
                    throw new InvalidOperationException("OfficeTab context menu should omit redundant bulk close items");
                var detachedSidebarTab = new WorkspaceTab(new WorkspaceOpenDoc { Key = @"C:\稿件\独立稿.docx", DisplayName = "独立稿.docx", FullPath = @"C:\稿件\独立稿.docx", IsDetached = true }, false);
                var detachedSidebarMenu = pane.TabMenuFor(detachedSidebarTab, menuCancel);
                if (detachedSidebarMenu.Items.Cast<ToolStripItem>().All(i => i.Name != "reattachTab"))
                    throw new InvalidOperationException("Detached sidebar tab context menu missing reattachTab");
                var lockedMenu = pane.TabMenuFor(tabs[1], menuCancel);
                if (lockedMenu.Items.Cast<ToolStripItem>().Single(i => i.Name == "closeTab").Enabled)
                    throw new InvalidOperationException("Locked tab should disable Close in context menu");
                var protectedMenu = pane.TabMenuFor(tabs[3], menuCancel);
                if (protectedMenu.Items.Cast<ToolStripItem>().All(i => i.Name != "enableEditing") ||
                    protectedMenu.Items.Cast<ToolStripItem>().Any(i => i.Name == "detachTab" || i.Name == "sideBySideTab"))
                    throw new InvalidOperationException("Protected View tab context menu did not include Enable Editing or exposed detach actions");
                var projectButton = Named<Button>(pane, "projectOverview");
                if (!projectButton.Visible)
                    throw new InvalidOperationException("Workspace project bar should be visible inside a WordGit project");
                var projectLine = Named<Label>(pane, "projectStatus");
                Func<string, TreeNode> fileNode = name => tree.Nodes[0].Nodes.Cast<TreeNode>()
                    .Single(node => node.Tag is WorkspaceEntry && ((WorkspaceEntry)node.Tag).Name == name);
                var paper = fileNode("论文.docx");
                var draftNode = fileNode("草稿.docx");
                if (projectLine.Text != "WordGit 项目 · 已关联远程 · 1 份待关联" || projectLine.ForeColor != PaneTheme.Light.DirtyInk ||
                    !tree.ShowNodeToolTips ||
                    paper.Text != "论文.docx  ● ↑1" || paper.ForeColor != PaneTheme.Light.DirtyInk ||
                    paper.ToolTipText != "状态：有未提交修改\n领先远程 1 个版本" ||
                    draftNode.Text != "草稿.docx  未提交" || draftNode.ForeColor != PaneTheme.Light.MutedInk ||
                    draftNode.ToolTipText != "状态：尚未纳入版本" ||
                    !String.IsNullOrEmpty(tree.Nodes[0].Nodes[0].ToolTipText) || !String.IsNullOrEmpty(tree.Nodes[0].Nodes[1].ToolTipText))
                    throw new InvalidOperationException("Workspace pane did not show the kernel's badges, tones and state tooltips without folder paths");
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
                // Locate active document button: disables for unsaved/session docs, and auto-expands collapsed subfolders + selects active file.
                var locateButton = Named<Button>(pane, "locateActive");
                if (!locateButton.Visible || !locateButton.Enabled || locateButton.AccessibleName != UiText.WorkspaceLocateActiveTip)
                    throw new InvalidOperationException("Workspace path bar did not render an enabled locateActive button with tooltip");
                activeFile = "文档1";
                pane.RefreshExternal();
                if (locateButton.Enabled)
                    throw new InvalidOperationException("locateActive should be disabled for unsaved blank documents");
                activeFile = Path.Combine(AppPaths.Sessions, "demo", "论文-版本对比.docx");
                pane.RefreshExternal();
                if (locateButton.Enabled)
                    throw new InvalidOperationException("locateActive should be disabled for temporary session preview/compare files");
                subFolderNode.Collapse();
                activeFile = @"C:\稿件\毕业设计\附录\实验数据.docx";
                pane.RefreshExternal();
                if (!locateButton.Enabled)
                    throw new InvalidOperationException("locateActive should re-enable when switching to a saved local document");
                locateButton.PerformClick();
                PumpUntil(() => subFolderNode.IsExpanded && tree.SelectedNode == subFolderNode.Nodes[0]);
                if (!String.Equals(pane.CurrentLocateFlashPath, activeFile, StringComparison.OrdinalIgnoreCase) ||
                    pane.CurrentLocateFlashAlpha() < 0.85)
                    throw new InvalidOperationException("locateActive did not trigger a bright fading highlight on the revealed document");
                var prevOverride = PaneTheme.Override;
                PaneTheme.Override = PaneTheme.Dark;
                try
                {
                    pane.RefreshTheme();
                    Render(host, Path.Combine(output, "workspace-locate-flash-dark.png"));
                }
                finally
                {
                    PaneTheme.Override = prevOverride;
                    pane.RefreshTheme();
                }
                var preservedNode = subFolderNode.Nodes[0];
                pane.ReloadTreeInPlace();
                System.Threading.Thread.Sleep(80);
                Application.DoEvents();
                if (!ReferenceEquals(subFolderNode.Nodes[0], preservedNode))
                    throw new InvalidOperationException("Silent ReloadTreeInPlace wiped an unchanged TreeNode instead of preserving it");
                activeFile = @"C:\稿件\毕业设计\论文.docx";
                pane.RefreshExternal();
                // Right-click menus on subfolder, file, and root folder offer complete file operations while guarding root against deletion.
                var cancelArgs = new System.ComponentModel.CancelEventArgs();
                var contextMenu = pane.TreeMenuFor(subFolderNode, cancelArgs);
                var subMenuNames = contextMenu.Items.Cast<ToolStripItem>().Select(i => i.Name ?? "").ToArray();
                foreach (var expectedSub in new[] { "enterFolder", "toggleFolder", "newDocHere", "newFolderHere", "renameTreeItem", "deleteTreeItem", "revealTreeExplorer", "copyTreePath" })
                    if (cancelArgs.Cancel || !subMenuNames.Contains(expectedSub))
                        throw new InvalidOperationException("Subfolder context menu missing item: " + expectedSub);

                var fileCancel = new System.ComponentModel.CancelEventArgs();
                var fileMenu = pane.TreeMenuFor(paper, fileCancel);
                var fileMenuNames = fileMenu.Items.Cast<ToolStripItem>().Select(i => i.Name ?? "").ToArray();
                foreach (var expectedFile in new[] { "openTreeFile", "duplicateTreeFile", "renameTreeItem", "deleteTreeItem", "newDocHere", "newFolderHere", "revealTreeExplorer", "copyTreePath", "copyTreeFileName" })
                    if (fileCancel.Cancel || !fileMenuNames.Contains(expectedFile))
                        throw new InvalidOperationException("File context menu missing item: " + expectedFile);
                fileMenu.Items.Cast<ToolStripItem>().Single(i => i.Name == "duplicateTreeFile").PerformClick();
                if (!treeOps.Contains(@"dup:C:\稿件\毕业设计\论文.docx"))
                    throw new InvalidOperationException("Clicking duplicateTreeFile did not invoke DuplicateTreeFile");

                var rootCancel = new System.ComponentModel.CancelEventArgs();
                var rootMenu = pane.TreeMenuFor(tree.Nodes[0], rootCancel);
                var rootMenuNames = rootMenu.Items.Cast<ToolStripItem>().Select(i => i.Name ?? "").ToArray();
                if (rootCancel.Cancel || !rootMenuNames.Contains("newDocHere") || !rootMenuNames.Contains("newFolderHere") ||
                    !rootMenuNames.Contains("refreshFolder") || rootMenuNames.Contains("deleteTreeItem") || rootMenuNames.Contains("renameTreeItem"))
                    throw new InvalidOperationException("Root folder context menu had wrong items: " + String.Join(",", rootMenuNames));

                // F2 and Delete keyboard shortcuts on selected tree item invoke RenameTreeItem and DeleteTreeItem; root ignores both.
                tree.SelectedNode = tree.Nodes[0];
                SendMessage(tree.Handle, 0x0100, (IntPtr)Keys.F2, IntPtr.Zero);
                SendMessage(tree.Handle, 0x0100, (IntPtr)Keys.Delete, IntPtr.Zero);
                if (treeOps.Any(op => op.StartsWith("ren:") || op.StartsWith("del:")))
                    throw new InvalidOperationException("Root tree node should ignore F2 rename and Delete");
                tree.SelectedNode = paper;
                SendMessage(tree.Handle, 0x0100, (IntPtr)Keys.F2, IntPtr.Zero);
                SendMessage(tree.Handle, 0x0100, (IntPtr)Keys.Delete, IntPtr.Zero);
                if (!treeOps.Contains(@"ren:False:C:\稿件\毕业设计\论文.docx") || !treeOps.Contains(@"del:False:C:\稿件\毕业设计\论文.docx"))
                    throw new InvalidOperationException("Tree F2 / Delete shortcuts did not trigger rename and delete: " + String.Join("; ", treeOps));
                tree.SelectedNode = subFolderNode.Nodes[0];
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
                inProject = false;
                host.Show();
                pane.ReloadTreeInPlace();
                PumpUntil(() => tree.Nodes[0].Nodes.Count == 5 && !projectButton.Visible);
                Render(host, Path.Combine(output, "workspace-pane-plain.png"));
                Console.WriteLine("PASS: workspace pane renders tree parent node, wide path bar, conditional project bar, git badges, truncation note, and history divider.");
            }
            }
            finally
            {
                if (File.Exists(settingsFile)) File.Delete(settingsFile);
                SharedSettings.InvalidateCache();
            }
        }

        private static void VerifySmartWorkspaceFolderFollow()
        {
            var tempBase = Path.Combine(Path.GetTempPath(), "wordgit-smart-ws-" + Guid.NewGuid().ToString("N"));
            var staleOldDir = Path.Combine(tempBase, "唐诗月亮阅读项目");
            var standaloneDir = Path.Combine(tempBase, "独立论文");
            var standaloneSiblingPrefixDir = Path.Combine(tempBase, "独立论文2");
            var projectRoot = Path.Combine(tempBase, "课题总项目");
            var projectSubDir = Path.Combine(projectRoot, "子课题A");
            Directory.CreateDirectory(staleOldDir);
            Directory.CreateDirectory(standaloneDir);
            Directory.CreateDirectory(standaloneSiblingPrefixDir);
            Directory.CreateDirectory(projectSubDir);
            try
            {
                File.WriteAllText(Path.Combine(projectRoot, ".wordgit"), "{}");
                var standaloneDoc = Path.Combine(standaloneDir, "初稿.docx");
                var siblingPrefixDoc = Path.Combine(standaloneSiblingPrefixDir, "另一篇.docx");
                var projectSubDoc = Path.Combine(projectSubDir, "实验报告.docx");
                var sessionPreviewDoc = Path.Combine(AppPaths.Sessions, "preview-1", "初稿.docx");

                // 1. Boundary check: "独立论文2\另一篇.docx" must NEVER be treated as inside "独立论文".
                if (WorkspaceController.IsPathInsideFolder(siblingPrefixDoc, standaloneDir))
                    throw new InvalidOperationException("Prefix-sharing sibling folder falsely matched IsPathInsideFolder");
                if (!WorkspaceController.IsPathInsideFolder(projectSubDoc, projectRoot))
                    throw new InvalidOperationException("Nested project document did not match IsPathInsideFolder");

                // 2. Startup priority (Scheme A): active saved local doc beats stale LastFolder; .wordgit ancestor wins;
                //    Protected View unwraps cleanly; unsaved "文档1" and session files fall back to staleOldDir.
                if (!String.Equals(WorkspaceController.ResolveStartupWorkspace(standaloneDoc, staleOldDir), standaloneDir, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Startup workspace did not prioritize standalone active document directory over LastFolder");
                if (!String.Equals(WorkspaceController.ResolveStartupWorkspace(projectSubDoc, staleOldDir), projectRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Startup workspace did not resolve .wordgit project root for nested document");
                if (!String.Equals(WorkspaceController.ResolveStartupWorkspace("pvw|" + standaloneDoc, staleOldDir), standaloneDir, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Startup workspace did not unwrap Protected View active document");
                if (!String.Equals(WorkspaceController.ResolveStartupWorkspace("文档1", staleOldDir), staleOldDir, StringComparison.OrdinalIgnoreCase) ||
                    !String.Equals(WorkspaceController.ResolveStartupWorkspace(sessionPreviewDoc, staleOldDir), staleOldDir, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Startup workspace did not fall back to LastFolder for unsaved or session documents");

                // 3. Auto-follow vs manual pin:
                //    - Unpinned: external doc outside currentRoot switches root; subfolder doc inside currentRoot keeps currentRoot;
                //      session/unsaved docs keep currentRoot.
                //    - Pinned: external doc does NOT hijack user's manually opened folder.
                if (!String.Equals(WorkspaceController.ResolveAutoFollowWorkspace(standaloneDoc, staleOldDir, false), standaloneDir, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Unpinned workspace did not auto-follow newly opened external document");
                if (!String.Equals(WorkspaceController.ResolveAutoFollowWorkspace(siblingPrefixDoc, standaloneDir, false), standaloneSiblingPrefixDir, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Unpinned workspace did not auto-follow sibling prefix folder");
                if (!String.Equals(WorkspaceController.ResolveAutoFollowWorkspace(projectSubDoc, projectRoot, false), projectRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Opening a file inside a subfolder of currentRoot should keep currentRoot intact");
                if (!String.Equals(WorkspaceController.ResolveAutoFollowWorkspace(sessionPreviewDoc, standaloneDir, false), standaloneDir, StringComparison.OrdinalIgnoreCase) ||
                    !String.Equals(WorkspaceController.ResolveAutoFollowWorkspace("文档2", standaloneDir, false), standaloneDir, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Session or unsaved document hijacked current workspace folder");
                if (!String.Equals(WorkspaceController.ResolveAutoFollowWorkspace(standaloneDoc, staleOldDir, true), staleOldDir, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Manually pinned workspace folder was unexpectedly overwritten by auto-follow");

                // 4. Locate button resolution: unpins and jumps back to active document's preferred workspace even if user navigated up to tempBase.
                if (!String.Equals(WorkspaceController.ResolveLocateWorkspace(projectSubDoc, tempBase, true), projectRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("LocateActiveDocument after manual upward navigation did not jump back to project root");
                if (!String.Equals(WorkspaceController.ResolveLocateWorkspace(projectSubDoc, projectRoot, false), projectRoot, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("LocateActiveDocument inside current project root did not preserve project root");

                // 5. Cross-folder UI locate click: pane stuck on staleOldDir switches to projectRoot, expands 子课题A, and selects 实验报告.docx.
                using (var hostForm = new Form { ClientSize = new Size(260, 520), ShowInTaskbar = false, Opacity = 0 })
                using (var pane = new WorkspacePane { Dock = DockStyle.Fill })
                {
                    hostForm.Controls.Add(pane);
                    var currentRoot = staleOldDir;
                    var pinned = true;
                    var cache = new Dictionary<string, WorkspaceListing>(StringComparer.OrdinalIgnoreCase);
                    var expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    WorkspaceHost wsHost = null;
                    Func<string, WorkspaceListing> reader = folder =>
                    {
                        if (String.Equals(folder, staleOldDir, StringComparison.OrdinalIgnoreCase))
                            return new WorkspaceListing { Entries = new[] { new WorkspaceEntry { Name = "旧稿.docx", Path = Path.Combine(staleOldDir, "旧稿.docx") } } };
                        if (String.Equals(folder, projectRoot, StringComparison.OrdinalIgnoreCase))
                            return new WorkspaceListing { Entries = new[] { new WorkspaceEntry { Name = "子课题A", Path = projectSubDir, Directory = true } } };
                        if (String.Equals(folder, projectSubDir, StringComparison.OrdinalIgnoreCase))
                            return new WorkspaceListing { Entries = new[] { new WorkspaceEntry { Name = "实验报告.docx", Path = projectSubDoc } } };
                        return new WorkspaceListing();
                    };
                    wsHost = new WorkspaceHost
                    {
                        ReadFolder = reader,
                        ReadTabs = () => new[] { new WorkspaceTab(projectSubDoc, true) },
                        ActiveFile = () => projectSubDoc,
                        LocateActiveDocument = () =>
                        {
                            var nextRoot = WorkspaceController.ResolveLocateWorkspace(projectSubDoc, currentRoot, pinned);
                            if (String.IsNullOrEmpty(nextRoot)) return false;
                            pinned = false;
                            if (!String.Equals(currentRoot, nextRoot, StringComparison.OrdinalIgnoreCase))
                            {
                                currentRoot = nextRoot;
                                cache = new Dictionary<string, WorkspaceListing>(StringComparer.OrdinalIgnoreCase);
                                expanded = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                                pane.Configure(currentRoot, expanded, cache, wsHost, projectSubDoc);
                            }
                            pane.RevealFileInTree(projectSubDoc);
                            return true;
                        }
                    };
                    pane.Configure(currentRoot, expanded, cache, wsHost, projectSubDoc);
                    hostForm.Show();
                    var tree = Descendants(pane).OfType<TreeView>().Single();
                    PumpUntil(() => tree.Nodes.Count == 1 && tree.Nodes[0].Nodes.Count == 2);
                    VerifyNoOverlap(pane);
                    Named<Button>(pane, "locateActive").PerformClick();
                    PumpUntil(() => !pinned &&
                        String.Equals(Named<TextBox>(pane, "folderPath").Text, projectRoot, StringComparison.OrdinalIgnoreCase) &&
                        tree.SelectedNode != null &&
                        tree.SelectedNode.Tag is WorkspaceEntry &&
                        String.Equals(((WorkspaceEntry)tree.SelectedNode.Tag).Path, projectSubDoc, StringComparison.OrdinalIgnoreCase));
                }
                Console.WriteLine("PASS: smart workspace folder follow, manual folder pin, and one-click locate active document.");
            }
            finally
            {
                try { Directory.Delete(tempBase, true); } catch { }
            }
        }

        private static void VerifyWorkspaceTabTracker()
        {
            // Same-named documents get the shortest folder suffix that tells them apart; unique names get none.
            var hints = WorkspaceTab.FolderHints(new[]
            {
                new WorkspaceTab(@"C:\稿件\甲方\资料\报告.docx", true),
                new WorkspaceTab(@"C:\稿件\乙方\资料\报告.docx", true),
                new WorkspaceTab(@"D:\归档\报告.docx", false),
                WorkspaceTab.Section("最近关闭"),
                new WorkspaceTab(@"C:\稿件\方案.docx", false),
                new WorkspaceTab(@"C:\稿件\论文.docx", true),
                new WorkspaceTab(@"C:\备份\论文.DOCX", false),
            });
            string unique;
            if (hints.Count != 5 || hints[@"C:\稿件\甲方\资料\报告.docx"] != @"甲方\资料" || hints[@"C:\稿件\乙方\资料\报告.docx"] != @"乙方\资料" ||
                hints[@"D:\归档\报告.docx"] != @"D:\归档" || hints[@"C:\稿件\论文.docx"] != "稿件" || hints[@"C:\备份\论文.DOCX"] != "备份" ||
                hints.TryGetValue(@"C:\稿件\方案.docx", out unique))
                throw new InvalidOperationException("Workspace tab folder hints are wrong: " + String.Join("; ", hints.Select(pair => pair.Key + "=" + pair.Value)));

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

            // Display limit slices what Sync returns without deleting stored history; 0 hides the section cleanly.
            var visibleLimit = 2;
            var limited = new WorkspaceTabTracker(() => persisted.ToArray(), items => { }, 10, () => visibleLimit);
            var shown2 = limited.Sync(new[] { b }, b);
            if (shown2.Length != 4 || !shown2[1].IsSection || shown2[2].Path != d || shown2[3].Path != c)
                throw new InvalidOperationException("Workspace display limit did not cap visible recent closed tabs");
            visibleLimit = 0;
            var shown0 = limited.Sync(new[] { b }, b);
            if (shown0.Length != 1 || shown0[0].Path != b)
                throw new InvalidOperationException("Workspace display limit 0 did not hide the recently closed section");
            visibleLimit = 3;
            var shown3 = limited.Sync(new[] { b }, b);
            if (shown3.Length != 5 || shown3[4].Path != a)
                throw new InvalidOperationException("Raising workspace display limit did not restore stored recent closed tabs");

            // Remove single history item and clear all.
            tracker.RemoveHistory(c);
            if (!persisted.SequenceEqual(new[] { d, a }))
                throw new InvalidOperationException("Removing a single history item failed");
            tracker.ClearHistory();
            if (persisted.Count != 0)
                throw new InvalidOperationException("Clearing workspace history failed");

            // OfficeTab coverage: session comparison/preview, compatibility .doc, read-only, Protected View, unsaved blank doc,
            // lock/unlock, in-place rename, and scrubbing .wordgit / ~$ / sessions from Recently Closed.
            var officeSaved = new List<string>();
            var sessionCompare = Path.Combine(AppPaths.Sessions, "s1", "issue7-版本对比.docx");
            var sessionPreview = Path.Combine(AppPaths.Sessions, "s2", "a1b2c3d4-issue7.docx");
            var staleSidecar = @"C:\docs\导师反馈-2.docx.wordgit";
            var staleTemp = @"C:\docs\~$issue7.docx";
            var compatDoc = @"C:\docs\旧版论文.doc";
            var protectedKey = @"pvw|C:\docs\外审意见.docx";
            var officeTracker = new WorkspaceTabTracker(
                () => new[] { staleSidecar, staleTemp, sessionCompare, @"C:\docs\valid.docx" },
                items => { officeSaved = items.ToList(); }, 10);

            var openDocs = new[]
            {
                new WorkspaceOpenDoc { Key = @"C:\docs\issue7.docx", DisplayName = "issue7.docx", FullPath = @"C:\docs\issue7.docx", IsModified = true, Kind = WorkspaceDocKind.Normal },
                new WorkspaceOpenDoc { Key = sessionCompare, DisplayName = "issue7-版本对比.docx", FullPath = sessionCompare, EphemeralSession = true, Kind = WorkspaceDocKind.Compare },
                new WorkspaceOpenDoc { Key = sessionPreview, DisplayName = "a1b2c3d4-issue7.docx", FullPath = sessionPreview, EphemeralSession = true, IsReadOnly = true, Kind = WorkspaceDocKind.Preview },
                new WorkspaceOpenDoc { Key = compatDoc, DisplayName = "旧版论文.doc", FullPath = compatDoc, IsCompatibility = true, IsReadOnly = true, Kind = WorkspaceDocKind.Normal },
                new WorkspaceOpenDoc { Key = protectedKey, DisplayName = "外审意见.docx", FullPath = @"C:\docs\外审意见.docx", IsProtectedView = true, IsReadOnly = true, Kind = WorkspaceDocKind.ProtectedView },
                new WorkspaceOpenDoc { Key = "文档1", DisplayName = "文档1", FullPath = "", IsUnsavedNew = true, IsModified = true, Kind = WorkspaceDocKind.Normal },
            };
            officeTracker.ToggleLock(compatDoc);
            var officeTabs = officeTracker.Sync(openDocs, @"C:\docs\issue7.docx");
            if (!officeSaved.SequenceEqual(new[] { @"C:\docs\valid.docx" }))
                throw new InvalidOperationException("Stale .wordgit / ~$ / session items were not scrubbed from history: " + String.Join(", ", officeSaved));
            if (officeTabs.Length != 8 || !officeTabs[6].IsSection || officeTabs[7].Path != @"C:\docs\valid.docx")
                throw new InvalidOperationException("OfficeTab open + history count mismatch: " + officeTabs.Length);
            if (officeTabs[0].ToString() != "* issue7.docx" ||
                officeTabs[1].Badges().Select(x => x.Text).Single() != UiText.WorkspaceBadgeCompare ||
                officeTabs[2].Badges().Length != 2 ||
                !officeTabs[3].IsLocked || officeTabs[3].Badges().Length != 2 ||
                officeTabs[4].Badges().Select(x => x.Text).Single() != UiText.WorkspaceBadgeProtected ||
                !officeTabs[5].IsUnsavedNew)
                throw new InvalidOperationException("OfficeTab badges or flags were not populated accurately");

            // Rename compatDoc in place -> preserves slot index 3 and lock state!
            var renamedDoc = @"C:\docs\正式定稿.doc";
            officeTracker.ReplaceOpenKey(compatDoc, renamedDoc);
            if (!officeTracker.IsLocked(renamedDoc) || officeTracker.IsLocked(compatDoc))
                throw new InvalidOperationException("In-place rename lost tab lock state");

            // Close sessionCompare, sessionPreview, unsaved "文档1", and Protected View -> ONLY Protected View's underlying file enters history!
            officeTabs = officeTracker.Sync(new[]
            {
                openDocs[0],
                new WorkspaceOpenDoc { Key = renamedDoc, DisplayName = "正式定稿.doc", FullPath = renamedDoc, IsCompatibility = true, Kind = WorkspaceDocKind.Normal },
            }, @"C:\docs\issue7.docx");
            if (!officeSaved.SequenceEqual(new[] { @"C:\docs\外审意见.docx", @"C:\docs\valid.docx" }))
                throw new InvalidOperationException("Session or unsaved files leaked into Recently Closed, or Protected View source was missed: " + String.Join(", ", officeSaved));
            if (officeTabs[1].Path != renamedDoc || !officeTabs[1].IsLocked)
                throw new InvalidOperationException("Renamed tab did not keep its open tab position and lock state");

            // Drag-and-drop reorder open tab -> moves renamedDoc to slot 0 while preserving lock state and leaving Recently Closed untouched!
            if (!officeTracker.MoveOpenTab(renamedDoc, 0) || officeTracker.MoveOpenTab(renamedDoc, 0))
                throw new InvalidOperationException("MoveOpenTab return value mismatch on valid reorder and no-op slot");
            officeTabs = officeTracker.Sync(new[]
            {
                openDocs[0],
                new WorkspaceOpenDoc { Key = renamedDoc, DisplayName = "正式定稿.doc", FullPath = renamedDoc, IsCompatibility = true, Kind = WorkspaceDocKind.Normal },
            }, @"C:\docs\issue7.docx");
            if (officeTabs[0].Path != renamedDoc || !officeTabs[0].IsLocked || officeTabs[1].Path != @"C:\docs\issue7.docx")
                throw new InvalidOperationException("Reordered tab order or lock state was not preserved");
            if (!officeSaved.SequenceEqual(new[] { @"C:\docs\外审意见.docx", @"C:\docs\valid.docx" }))
                throw new InvalidOperationException("Tab reorder unexpectedly mutated Recently Closed history");

            Console.WriteLine("PASS: workspace tab MRU ordering, OfficeTab badges/lock/rename/reorder, session & sidecar history exclusion.");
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
                    if ((string)dialog.BasisPicker.Items[4] != items[3].Label)
                        throw new InvalidOperationException("The submission basis list did not show the kernel's revision label");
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

        // The kernel's git_missing code leads to the download offer; the dialog's choices are found by
        // their stable control names.
        private static void VerifyGitSetupDialog()
        {
            Func<string, ServiceException> kernelError = json => ServiceException.FromResponse(KernelJson(json), 400);
            var missing = kernelError("{ 'error': '找不到 Git。', 'kind': 'invalid', 'code': 'git_missing', 'hint': '重新执行这项操作，并在提示中选择「自动下载」安装 MinGit。' }");
            if (!GitSetup.IsMissingGit(missing) || !GitSetup.IsMissingGit(new InvalidOperationException("外层", missing)) ||
                GitSetup.IsMissingGit(kernelError("{ 'error': '找不到 Git 历史中的版本', 'kind': 'invalid', 'code': 'invalid', 'hint': null }")) ||
                GitSetup.IsMissingGit(new InvalidOperationException("找不到 Git。")))
                throw new InvalidOperationException("Missing-Git detection must follow the kernel's error code only");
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
                if (status.Visible || aboutButtons.Count != 6 || !aboutButtons.Any(button => button.Name == "installGit") ||
                    !aboutButtons.Any(button => button.Name == "exportDiagnostics") ||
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
                if (download.UseVisualStyleBackColor || download.BackColor != PaneTheme.Light.PrimaryBg ||
                    download.ForeColor != Color.White || !later.Focused)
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

        private static void VerifyDarkDialogs(string output, List<Revision> items, CommitHistory graph)
        {
            using (var lightMsg = ThemedMessageBox.CreateForm("是否确定将当前文档恢复为所选旧版？", "WordGit",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2))
            {
                Render(lightMsg, Path.Combine(output, "messagebox-light.png"));
                VerifyNoOverlap(lightMsg);
                if (lightMsg.BackColor != PaneTheme.Light.Canvas || !ReferenceEquals(lightMsg.ActiveControl, Named<Button>(lightMsg, "messageNo")))
                    throw new InvalidOperationException("Light themed message box did not honor theme and safe default button");
            }

            PaneTheme.Override = PaneTheme.Dark;
            try
            {
                using (var dialog = ProjectDialog.ForFolder(output))
                {
                    Render(dialog, Path.Combine(output, "project-create-dark.png"));
                    VerifyNoOverlap(dialog);
                    VerifyDarkSurface(dialog, "ProjectDialog.ForFolder");
                    var note = Named<Label>(dialog, "projectNote");
                    if (note.ForeColor != PaneTheme.Dark.MutedInk || ((Button)dialog.AcceptButton).BackColor != PaneTheme.Dark.PrimaryBg)
                        throw new InvalidOperationException("Dark project create dialog missing muted note or primary accent button");
                    // Live refresh back to Light must update all controls cleanly.
                    PaneTheme.Override = PaneTheme.Light;
                    try
                    {
                        DialogTheme.Refresh(dialog);
                        if (dialog.BackColor != PaneTheme.Light.Canvas || note.ForeColor != PaneTheme.Light.MutedInk)
                            throw new InvalidOperationException("Live theme refresh did not switch dialog back to light");
                    }
                    finally { PaneTheme.Override = PaneTheme.Dark; }
                }

                var overview = ProjectOverview.From(KernelJson(
                    "{ 'root': 'C:\\\\稿件\\\\毕业设计', 'url': 'https://git.example.com/team/thesis.git', 'untracked': [ '附录/草稿.docx' ], " +
                    "'files': [ { 'id': 'thesis-1111', 'path': '论文.docx', 'branch': 'main', 'workingState': 'clean', " +
                    "  'view': { 'local': '与最新提交一致', 'remote': '领先 1 / 落后 0', 'state': '与最新提交一致', 'tone': 'normal' } }, " +
                    "  { 'id': 'old-3333', 'path': '旧稿.docx', 'branch': 'main', 'workingState': 'missing', " +
                    "  'view': { 'local': '文件不在原位置', 'remote': null, 'state': '文件不在原位置', 'tone': 'warning' } } ], " +
                    "'incoming': [], 'view': { 'name': '毕业设计', 'title': 'WordGit · 项目「毕业设计」', " +
                    "'folder': '项目文件夹：C:\\\\稿件\\\\毕业设计', 'remote': '远程仓库：https://git.example.com/team/thesis.git', " +
                    "'untracked': { 'local': '尚未提交', 'remote': null, 'state': '尚未提交', 'tone': 'muted' } } }"));
                using (var dialog = ProjectDialog.ForProject(overview))
                {
                    Render(dialog, Path.Combine(output, "project-overview-dark.png"));
                    VerifyDarkSurface(dialog, "ProjectDialog.ForProject");
                    if (dialog.Documents.BackColor != PaneTheme.Dark.Surface ||
                        dialog.Documents.Items[1].ForeColor != PaneTheme.Dark.DirtyInk ||
                        dialog.Documents.Items[2].ForeColor != PaneTheme.Dark.MutedInk)
                        throw new InvalidOperationException("Dark project overview list did not apply dark surface and tones");
                }

                TextBox subject, body;
                using (var dialog = Dialogs.CommitForm("提交到「毕业论文.docx」 · main", "完善第 3 章实验分析", out subject, out body, false,
                    token => System.Threading.Tasks.Task.FromResult(new CommitSuggestion { Subject = "更新", Body = "" }),
                    null, null, null, null,
                    token => System.Threading.Tasks.Task.FromResult(new DiffSummary
                    {
                        HasHead = true,
                        Glance = "修改 2 段 · 涉及「第 3 章」",
                        Title = "WordGit · 变更摘要",
                        Heading = "毕业论文.docx · 当前稿",
                        Subtitle = "建议标题：更新「第 3 章」",
                        Text = "改动统计：修改 2 段"
                    })))
                {
                    Render(dialog, Path.Combine(output, "commit-dialog-dark.png"));
                    VerifyNoOverlap(dialog);
                    VerifyDarkSurface(dialog, "CommitForm");
                    if (Named<Button>(dialog, "commitAccept").BackColor != PaneTheme.Dark.PrimaryBg)
                        throw new InvalidOperationException("Dark commit dialog missing primary button color");
                    if (subject.BorderStyle != BorderStyle.None || body.BorderStyle != BorderStyle.None ||
                        !(subject.Parent is ThemedInputFrame) || !(body.Parent is ThemedInputFrame))
                        throw new InvalidOperationException("CommitForm inputs must be hosted in borderless ThemedInputFrame to eliminate uxtheme white-border flicker");

                    dialog.Show();
                    Application.DoEvents();
                    subject.Focus();
                    Application.DoEvents();
                    VerifyNoWhiteFramePixels((Panel)subject.Parent, "CommitForm.Subject(focused)");
                    VerifyNoWhiteFramePixels((Panel)body.Parent, "CommitForm.Body(unfocused)");
                    body.Focus();
                    Application.DoEvents();
                    VerifyNoWhiteFramePixels((Panel)subject.Parent, "CommitForm.Subject(unfocused)");
                    VerifyNoWhiteFramePixels((Panel)body.Parent, "CommitForm.Body(focused)");

                    // Verify modal dialog scope suppresses background sidebar polling and preserves sequential caret index.
                    if (UiThread.IsModalDialogOpen())
                        throw new InvalidOperationException("IsModalDialogOpen should be false when only modeless test form is open");
                    var backgroundReads = 0;
                    using (var wsHost = new Form { ClientSize = new Size(340, 560), Opacity = 0, ShowInTaskbar = false })
                    {
                        var ws = new WorkspacePane { Dock = DockStyle.Fill };
                        wsHost.Controls.Add(ws);
                        wsHost.Show();
                        ws.Configure(output, new HashSet<string>(StringComparer.OrdinalIgnoreCase),
                            new Dictionary<string, WorkspaceListing>(StringComparer.OrdinalIgnoreCase),
                            new WorkspaceHost
                            {
                                ReadFolder = p => new WorkspaceListing(),
                                ReadTabs = () => { backgroundReads++; return new WorkspaceTab[0]; },
                                ActiveFile = () => null
                            }, null);
                        Application.DoEvents();
                        var baselineReads = backgroundReads;
                        using (UiThread.EnterModalScope())
                        {
                            if (!UiThread.IsModalDialogOpen())
                                throw new InvalidOperationException("EnterModalScope did not report IsModalDialogOpen == true");
                            subject.Text = "";
                            body.Text = "";
                            subject.Focus();
                            var deadline = Environment.TickCount + 1150;
                            var digits = new[] { "1", "2", "3", "4" };
                            for (var d = 0; d < digits.Length; d++)
                            {
                                var pos = subject.SelectionStart;
                                subject.SelectedText = digits[d];
                                if (subject.SelectionStart != pos + 1)
                                    throw new InvalidOperationException("Subject caret jumped unexpectedly during typing");
                                var bpos = body.SelectionStart;
                                body.SelectedText = digits[d];
                                if (body.SelectionStart != bpos + 1)
                                    throw new InvalidOperationException("Body caret jumped unexpectedly during typing");
                                while (Environment.TickCount < deadline - (3 - d) * 260)
                                {
                                    Application.DoEvents();
                                    System.Threading.Thread.Sleep(20);
                                }
                            }
                            if (subject.Text != "1234" || body.Text != "1234")
                                throw new InvalidOperationException("Sequential input produced '" + subject.Text + "' / '" + body.Text + "' instead of '1234'");
                            if (backgroundReads != baselineReads)
                                throw new InvalidOperationException("Background WorkspacePane timer polled ReadTabs while modal CommitForm scope was active");
                        }
                        if (UiThread.IsModalDialogOpen())
                            throw new InvalidOperationException("IsModalDialogOpen stayed true after modal scope disposed");
                    }
                    dialog.Hide();
                }

                using (var dialog = new RemoteDialog(true, "https://github.com/QTH1225/WordGit.git", "main"))
                {
                    Render(dialog, Path.Combine(output, "remote-clone-dark.png"));
                    VerifyNoOverlap(dialog);
                    VerifyDarkSurface(dialog, "RemoteDialog");
                }

                using (var dialog = new ImportReviewDialog(Path.Combine(output, "论文.docx"), items, "main", new[] { "main", "review" }))
                {
                    Render(dialog, Path.Combine(output, "import-review-dark.png"));
                    VerifyNoOverlap(dialog);
                    VerifyDarkSurface(dialog, "ImportReviewDialog");
                }

                using (var dialog = new AboutDialog())
                {
                    Render(dialog, Path.Combine(output, "about-dialog-dark.png"));
                    VerifyNoOverlap(dialog);
                    VerifyDarkSurface(dialog, "AboutDialog");
                }

                using (var dialog = new DiffSummaryDialog( new DiffSummary
                {
                    HasHead = true,
                    Title = "WordGit · 变更摘要",
                    Heading = "专委会年度报告.docx · 当前稿",
                    Glance = "修改 3 段",
                    Subtitle = "建议标题：更新正文（修改 3 段）",
                    Text = "改动统计：修改 3 段",
                    Blocks = new[]
                    {
                        new DiffBlock
                        {
                            Kind = "modified",
                            Section = "（二）专委会成员承办或参加的重要学术活动情况",
                            Spans = new[]
                            {
                                new DiffSpan { Op = "eq", Text = "（3）2026年11月在成都召开的第二十三次中国岩石力学与工程学术年会（CHIN" },
                                new DiffSpan { Op = "ins", Text = "222" },
                                new DiffSpan { Op = "eq", Text = "A ROCK 2026）上，顾问专家委员会主任委员" },
                                new DiffSpan { Op = "ins", Text = "222" },
                                new DiffSpan { Op = "eq", Text = "陈祖煜院士担任大会顾问委员会委员。" }
                            }
                        },
                        new DiffBlock
                        {
                            Kind = "modified",
                            Section = "（二）专委会成员承办或参加的重要学术活动情况",
                            Spans = new[]
                            {
                                new DiffSpan { Op = "eq", Text = "2026年9月，顾问专家杨卫院士主编的教材荣获第二届全国教材建设奖（高等教育类" },
                                new DiffSpan { Op = "ins", Text = "22" },
                                new DiffSpan { Op = "eq", Text = "），并在全国教材工作会议上作为获奖代表发言。" }
                            }
                        },
                        new DiffBlock
                        {
                            Kind = "modified",
                            Section = "（二）专委会成员承办或参加的重要学术活动情况",
                            Spans = new[]
                            {
                                new DiffSpan { Op = "eq", Text = "链接：https://www.jfdaily.com/sgh/det" },
                                new DiffSpan { Op = "del", Text = "old" },
                                new DiffSpan { Op = "ins", Text = "22" },
                                new DiffSpan { Op = "eq", Text = "ail?id=4054894" }
                            }
                        }
                    }
                }))
                {
                    Render(dialog, Path.Combine(output, "diff-summary-dialog-dark.png"));
                    VerifyNoOverlap(dialog);
                    VerifyDarkSurface(dialog, "DiffSummaryDialog");
                }

                using (var dialog = new DataDirectoryDialog(@"F:\试验文档\WordGit 提交历史", true))
                {
                    Render(dialog, Path.Combine(output, "data-directory-dark.png"));
                    VerifyNoOverlap(dialog);
                    VerifyDarkSurface(dialog, "DataDirectoryDialog");
                }

                var update = new UpdateResult(UpdateState.Available, "当前版本 0.14.0  →  新版本 0.15.0",
                    "0.15.0", "优化深浅色弹窗主题适配。", AppInfo.ReleasesUrl + "/download/v0.15.0/WordGit-0.15.0-Setup.exe");
                using (var dialog = new UpdateDialog(update, version => true))
                {
                    Render(dialog, Path.Combine(output, "update-dialog-dark.png"));
                    VerifyNoOverlap(dialog);
                    VerifyDarkSurface(dialog, "UpdateDialog");
                }

                using (var dialog = new WorkspaceCloseDialog(3))
                {
                    Render(dialog, Path.Combine(output, "workspace-close-dark.png"));
                    VerifyNoOverlap(dialog);
                    VerifyDarkSurface(dialog, "WorkspaceCloseDialog");
                }

                using (var dialog = new SettingsDialog(DemoSettings(), SettingsPage.General))
                {
                    Render(dialog, Path.Combine(output, "settings-general-dark.png"));
                    VerifyNoOverlap(dialog);
                    VerifyDarkSurface(dialog, "SettingsDialog.General");
                    dialog.ShowPage((int)SettingsPage.Ai);
                    Application.DoEvents();
                    Render(dialog, Path.Combine(output, "ai-settings-dark.png"));
                    VerifyNoOverlap(dialog);
                    VerifyDarkSurface(dialog, "SettingsDialog.Ai");
                    dialog.ShowPage((int)SettingsPage.Storage);
                    Application.DoEvents();
                    Render(dialog, Path.Combine(output, "settings-storage-dark.png"));
                    VerifyNoOverlap(dialog);
                    VerifyDarkSurface(dialog, "SettingsDialog.Storage");
                    dialog.ShowPage((int)SettingsPage.About);
                    Application.DoEvents();
                    Render(dialog, Path.Combine(output, "settings-about-dark.png"));
                    VerifyNoOverlap(dialog);
                    VerifyDarkSurface(dialog, "SettingsDialog.About");
                }

                using (var delDark = new DeleteDocumentHistoryDialog("毕业论文_终稿.docx", "3.4 MB"))
                {
                    Render(delDark, Path.Combine(output, "delete-history-dark.png"));
                    VerifyNoOverlap(delDark);
                    VerifyDarkSurface(delDark, "DeleteDocumentHistoryDialog");
                }

                using (var dialog = new HistoryDialog("毕业论文.docx", graph, true, items[0].Id, "main",
                    PaneView("当前分支  main").BranchFilter))
                {
                    Render(dialog, Path.Combine(output, "history-graph-dark.png"));
                    VerifyDarkSurface(dialog, "HistoryDialog");
                }

                using (var dialog = new GitSetupDialog("当前未检测到 Git。"))
                {
                    Render(dialog, Path.Combine(output, "git-setup-dark.png"));
                    VerifyNoOverlap(dialog);
                    VerifyDarkSurface(dialog, "GitSetupDialog");
                }

                using (var darkMsg = ThemedMessageBox.CreateForm("当前文件夹不存在，请重新选择有效的项目目录。", "WordGit",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning))
                {
                    Render(darkMsg, Path.Combine(output, "messagebox-dark.png"));
                    VerifyNoOverlap(darkMsg);
                    VerifyDarkSurface(darkMsg, "ThemedMessageBox");
                }
            }
            finally { PaneTheme.Override = PaneTheme.Light; }
            Console.WriteLine("PASS: adaptive dark & light dialog themes, live refresh, and themed message boxes.");
        }

        private static void VerifyNoWhiteFramePixels(Panel frame, string label)
        {
            if (frame.Width < 4 || frame.Height < 4) return;
            using (var bmp = new Bitmap(frame.Width, frame.Height))
            {
                frame.DrawToBitmap(bmp, new Rectangle(0, 0, frame.Width, frame.Height));
                var cornersAndEdges = new[]
                {
                    new Point(0, 0),
                    new Point(frame.Width - 1, 0),
                    new Point(0, frame.Height - 1),
                    new Point(frame.Width - 1, frame.Height - 1),
                    new Point(frame.Width / 2, 0),
                    new Point(frame.Width / 2, frame.Height - 1),
                    new Point(0, frame.Height / 2)
                };
                for (var i = 0; i < cornersAndEdges.Length; i++)
                {
                    var px = bmp.GetPixel(cornersAndEdges[i].X, cornersAndEdges[i].Y);
                    if (px.R > 190 && px.G > 190 && px.B > 190)
                        throw new InvalidOperationException(label + " painted a bright white border pixel: " + px);
                }
            }
        }

        private static void VerifyDarkSurface(Form dialog, string name)
        {
            if (dialog.BackColor != PaneTheme.Dark.Canvas || dialog.ForeColor != PaneTheme.Dark.Ink)
                throw new InvalidOperationException(name + " did not apply dark canvas/ink colors");
            foreach (var box in Descendants(dialog).OfType<TextBoxBase>().Where(control => control.Visible))
            {
                if (box.BackColor.GetBrightness() > 0.3f || box.ForeColor.GetBrightness() < 0.7f)
                    throw new InvalidOperationException(name + " TextBox has light background or dark unreadable text in dark mode");
            }
            foreach (var button in Descendants(dialog).OfType<Button>().Where(control => control.Visible && control.Enabled))
            {
                if (button.ForeColor.GetBrightness() < 0.7f)
                    throw new InvalidOperationException(name + " button has dark unreadable text in dark mode: " + button.Text);
            }
            foreach (var label in Descendants(dialog).OfType<Label>().Where(control => control.Visible && !(control is LinkLabel)))
            {
                if (label.ForeColor.GetBrightness() < 0.5f)
                    throw new InvalidOperationException(name + " label has dark unreadable text in dark mode: " + label.Text);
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

        // A history entry as the kernel sends it, with its display fields (shortId, dateText, label, meta).
        private static Revision RevisionFor(string id, string[] parents, DateTimeOffset date, string title, params string[] refs)
        {
            var dateText = date.ToString("yyyy-MM-dd HH:mm");
            var revision = Revision.From(KernelJson("{ 'id': '" + id + "', 'author': '测试作者', 'date': '" + date.ToString("o") + "', " +
                "'subject': '" + title + "', 'shortId': '" + id.Substring(0, 8) + "', 'dateText': '" + dateText + "', " +
                "'label': '" + id.Substring(0, 8) + " · " + dateText + " · " + title + "', " +
                "'meta': '" + id.Substring(0, 8) + " · 测试作者 · " + dateText + "' }"));
            revision.Parents = parents;
            revision.References = refs;
            revision.Message = title + "\r\n\r\n保留原稿排版并记录关键修改。";
            return revision;
        }

        // Kernel JSON written with single quotes (none of the fixtures contains one).
        private static Dictionary<string, object> KernelJson(string json)
        {
            return Json.Parse(json.Replace('\'', '"'));
        }

        // Fixture lines exactly as crates/wordgit/src/views.rs writes them.
        private const string UnlinkedRemote = "{ 'label': '尚未关联远程仓库', 'tone': 'muted', 'tooltip': '尚未关联远程仓库' }";
        private const string LinkedRemote = "{ 'label': '项目「论文」 · origin/main · 领先 2 / 落后 1', 'tone': 'normal', " +
            "'tooltip': '项目内所有稿件共用这个远程仓库。\\nhttps://github.com/owner/paper.git\\norigin/main · 领先 2 / 落后 1\\n同步数量以最近一次获取为准。' }";
        private const string MainAndReview = "[ { 'value': '', 'label': '全部分支' }, { 'value': 'main', 'label': 'main' }, { 'value': 'review', 'label': 'review' } ]";
        private const string CommitLine = "{ 'label': '提交版本', 'tooltip': '保存当前文档，并提交到当前分支。' }";
        private const string FinishLine = "{ 'label': '完成合并', 'tooltip': '处理完剩余修订后，确认并提交合并结果。' }";

        // The `view` of a status response for the pane.
        private static StatusView PaneView(string branch, string remote = UnlinkedRemote, string filter = MainAndReview, bool merging = false)
        {
            return StatusView.From(KernelJson("{ 'pendingMerge': " + (merging ? "true" : "false") + ", " +
                "'branch': { 'label': '" + branch + "', 'tone': 'normal', 'tooltip': '" + branch + "' }, " +
                "'remote': " + remote + ", 'commit': " + (merging ? FinishLine : CommitLine) + ", 'branchFilter': " + filter + " }"));
        }

        // workingState and workingView of a status response; Unsaved is the same for every state.
        private static WorkingView WorkingFor(string state, string label, string tone)
        {
            return WorkingView.From(KernelJson("{ 'workingState': '" + state + "', 'workingView': { " +
                "'saved': { 'label': '" + label + "', 'tone': '" + tone + "', 'tooltip': '" + label + "' }, " +
                "'unsaved': { 'label': '有未保存修改', 'tone': 'dirty', 'tooltip': '有未保存修改' } } }"));
        }

        private static readonly WorkingView CleanCopy = WorkingFor("clean", "与最新提交一致", "clean");
        private static readonly WorkingView ChangedCopy = WorkingFor("changed", "有未提交修改", "dirty");
        private static readonly WorkingView NoCommitCopy = WorkingFor("noCommit", "尚无提交", "muted");

        // Selects the branch filter entry whose kernel value is `value`.
        private static void SelectBranch(ComboBox filter, string value)
        {
            filter.SelectedItem = filter.Items.Cast<BranchOption>().Single(option => option.Value == value);
        }

        private static string SelectedBranchValue(ComboBox filter)
        {
            var option = filter.SelectedItem as BranchOption;
            return option == null ? null : option.Value;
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

        private static void VerifyDeleteDocumentHistoryDialogs(string output)
        {
            using (var dialog = new DeleteDocumentHistoryDialog("毕业论文_终稿.docx", "3.4 MB"))
            {
                Render(dialog, Path.Combine(output, "delete-history.png"));
                VerifyNoOverlap(dialog);
                var originalFont = dialog.Font;
                using (var larger = new Font(originalFont.FontFamily, 13.5f))
                {
                    dialog.Font = larger;
                    try
                    {
                        Render(dialog, Path.Combine(output, "delete-history-large.png"));
                        VerifyNoOverlap(dialog);
                    }
                    finally { dialog.Font = originalFont; }
                }

                dialog.Show();
                Application.DoEvents();
                var ack = Named<CheckBox>(dialog, "deleteHistoryAck");
                var nameBox = Named<TextBox>(dialog, "deleteHistoryName");
                var confirm = Named<Button>(dialog, "confirmDeleteHistory");

                // Initially disabled
                if (confirm.Enabled)
                    throw new InvalidOperationException("Delete history button must be disabled initially");

                // Condition A only (checkbox checked, name empty or mismatched) -> still disabled
                ack.Checked = true;
                if (confirm.Enabled)
                    throw new InvalidOperationException("Delete history button enabled without matching file name");
                nameBox.Text = "毕业论文.docx";
                if (confirm.Enabled)
                    throw new InvalidOperationException("Delete history button enabled with wrong file name");
                nameBox.Text = "毕业论文_终稿.DOCX";
                if (confirm.Enabled)
                    throw new InvalidOperationException("Delete history button must require exact case-sensitive file name");

                // Condition B only (name matched, checkbox unchecked) -> still disabled
                nameBox.Text = "毕业论文_终稿.docx";
                ack.Checked = false;
                if (confirm.Enabled)
                    throw new InvalidOperationException("Delete history button enabled without checkbox acknowledgment");

                // A + B combined -> enabled with danger red background
                ack.Checked = true;
                if (!confirm.Enabled || !dialog.IsReadyToDelete || dialog.ConfirmedName != "毕业论文_终稿.docx" || !dialog.Acknowledged)
                    throw new InvalidOperationException("Delete history button did not enable when both A and B were satisfied");
                if (confirm.BackColor != Color.FromArgb(220, 38, 38))
                    throw new InvalidOperationException("Enabled delete history button must use danger red styling");
            }

            // Verify end-to-end SettingsDialog Storage page flow with a mock ISettingsHost
            var mockHost = new MockSettingsHost();
            using (var settings = new SettingsDialog(DemoSettings(), SettingsPage.Storage, mockHost))
            {
                settings.Show();
                Application.DoEvents();
                WaitUiTask(settings.RefreshStorageStatsAsync());

                var summaryLabel = Named<Label>(settings, "docHistorySummary");
                var deleteBtn = Named<Button>(settings, "deleteDocHistory");
                if (!deleteBtn.Enabled || !summaryLabel.Text.Contains("论文初稿.docx"))
                    throw new InvalidOperationException("Storage page did not enable delete history button for standalone document");

                settings.ConfirmDeleteHistory = info => Tuple.Create(info.FileName, true);
                WaitUiTask(settings.PromptAndDeleteDocumentHistoryAsync());

                if (mockHost.DeletedDoc != @"D:\Thesis\论文初稿.docx" || mockHost.DeletedConfirmName != "论文初稿.docx" ||
                    !mockHost.DeletedAcknowledged || mockHost.NotifiedDeleted != 1)
                    throw new InvalidOperationException("SettingsDialog did not invoke DeleteDocumentHistory and notify host");
                if (deleteBtn.Enabled || !Named<Label>(settings, "docHistoryStatus").Visible)
                    throw new InvalidOperationException("Storage page did not disable delete button and show status after deletion");
            }
        }

        private static void WaitUiTask(System.Threading.Tasks.Task task)
        {
            var deadline = DateTime.UtcNow.AddSeconds(10);
            while (!task.IsCompleted)
            {
                if (DateTime.UtcNow >= deadline)
                    throw new TimeoutException("Timed out waiting for UI async operation");
                Application.DoEvents();
                System.Threading.Thread.Sleep(5);
            }
            task.GetAwaiter().GetResult();
            Application.DoEvents();
        }
    }

    internal sealed class MockSettingsHost : ISettingsHost
    {
        internal bool HasStandaloneHistory = true;
        internal string DeletedDoc, DeletedConfirmName;
        internal bool DeletedAcknowledged;
        internal int NotifiedDeleted;

        public void OnSettingsApplied() { }
        public string DataDirectory() { return @"D:\WordGitData"; }
        public bool CanMoveDataDirectory { get { return true; } }
        public void MoveDataDirectory(IWin32Window owner) { }
        public void OpenDataDirectory(IWin32Window owner) { }
        public string ActiveDocumentPath() { return @"D:\Thesis\论文初稿.docx"; }
        public StorageStats StorageStats(string document)
        {
            return new StorageStats
            {
                DataDirectory = @"D:\WordGitData",
                Summary = HasStandaloneHistory ? "历史仓库 3.4 MB（1 项） · 临时缓存 0 B · 日志 12 KB" : "历史仓库 0 B（0 项） · 临时缓存 0 B · 日志 12 KB",
                DocumentHistory = HasStandaloneHistory
                    ? new DocumentHistoryInfo
                    {
                        CanDelete = true,
                        State = "standalone",
                        Document = document,
                        FileName = "论文初稿.docx",
                        Commits = 6,
                        Branches = 2,
                        Bytes = 3565158,
                        SizeText = "3.4 MB",
                        Summary = "「论文初稿.docx」 · 独立版本库 · 6 个提交（2 个分支） · 占用 3.4 MB"
                    }
                    : new DocumentHistoryInfo
                    {
                        CanDelete = false,
                        State = "noHistory",
                        Document = document,
                        FileName = "论文初稿.docx",
                        Summary = "「论文初稿.docx」尚无本地版本历史。"
                    }
            };
        }
        public CacheCleanResult CleanCache() { return new CacheCleanResult { Message = "ok", Stats = StorageStats(ActiveDocumentPath()) }; }
        public DeleteHistoryResult DeleteDocumentHistory(string document, string confirmName, bool acknowledged)
        {
            DeletedDoc = document;
            DeletedConfirmName = confirmName;
            DeletedAcknowledged = acknowledged;
            HasStandaloneHistory = false;
            return new DeleteHistoryResult
            {
                Deleted = true,
                Document = document,
                FileName = confirmName,
                FreedBytes = 3565158,
                Message = "已永久删除「论文初稿.docx」的本地版本历史，释放 3.4 MB（原稿文件保留未动）。",
                Stats = StorageStats(document)
            };
        }
        public void OnDocumentHistoryDeleted() { NotifiedDeleted++; }
        public string EnvironmentSummary() { return "WordGit 0.15.2"; }
        public string GitSummary() { return "git version 2.47.1"; }
        public void InstallGit(IWin32Window owner) { }
        public System.Threading.Tasks.Task<UpdateResult> CheckUpdatesAsync(bool includeBeta, System.Threading.CancellationToken token)
        {
            return System.Threading.Tasks.Task.FromResult((UpdateResult)null);
        }
        public string BuildDiagnosticsReport() { return "report"; }
        public string ExportDiagnostics() { return @"D:\WordGitData\diag.zip"; }
        public void OpenLogs(IWin32Window owner) { }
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
        internal PaneTestNative TopTabs;
        internal string LastTopTabsTitle;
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
            if (controlId == TopTabsPane.ProgId)
            {
                LastTopTabsTitle = title;
                TopTabs = new PaneTestNative(new TopTabsPane(), 1);
                host.Controls.Add((Control)TopTabs.ContentControl);
                return TopTabs;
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
        public int Height { get; set; }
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

    internal sealed class MockWordWindowsCollection
    {
        private readonly List<MockWordWindow> items;
        internal MockWordWindowsCollection(List<MockWordWindow> items) { this.items = items; }
        public int Count { get { return items.Count; } }
        public object Item(int oneBased) { return items[oneBased - 1]; }
    }

    internal sealed class MockWordDocumentsCollection
    {
        private readonly MockWordApp app;
        internal readonly List<MockWordDoc> Docs = new List<MockWordDoc>();
        private int nextBlank = 1;

        internal MockWordDocumentsCollection(MockWordApp app) { this.app = app; }
        public int Count { get { return Docs.Count; } }
        public object Item(int oneBased) { return Docs[oneBased - 1]; }

        public object Add(bool Visible = true)
        {
            var form = new Form
            {
                StartPosition = FormStartPosition.Manual,
                Bounds = new Rectangle(60, 60, 640, 480),
                WindowState = FormWindowState.Maximized,
                ShowInTaskbar = false,
                Opacity = 0
            };
            var forceHwnd = form.Handle;
            app.TrackCreatedForm(form);
            var title = "文档" + (nextBlank++);
            var win = new MockWordWindow(form, title, Visible, unsavedNew: true, ownerApp: app);
            app.RegisterDocument(win, mountWindow: Visible, activate: Visible);
            return win.Document;
        }
    }

    internal sealed class MockWordApp
    {
        private readonly List<MockWordWindow> windowList = new List<MockWordWindow>();
        private readonly List<Form> ownedForms;
        internal readonly List<MockWordWindow> CreatedWindows = new List<MockWordWindow>();

        public MockWordWindowsCollection Windows { get; set; }
        public MockWordDocumentsCollection Documents { get; private set; }
        public object ActiveWindow { get; set; }
        public object ActiveDocument { get; set; }
        public string Version { get { return "16.0"; } }
        public object ProtectedViewWindows { get { return null; } }
        public object ActiveProtectedViewWindow { get { return null; } }

        internal MockWordApp() { }

        internal MockWordApp(MockWordWindow initial, List<Form> formSink)
        {
            ownedForms = formSink;
            Documents = new MockWordDocumentsCollection(this);
            Windows = new MockWordWindowsCollection(windowList);
            initial.BindOwnerApp(this);
            windowList.Add(initial);
            Documents.Docs.Add((MockWordDoc)initial.Document);
            ActiveWindow = initial;
            ActiveDocument = initial.Document;
        }

        internal void TrackCreatedForm(Form form)
        {
            if (ownedForms != null) ownedForms.Add(form);
        }

        internal void EnsureWindowListed(MockWordWindow win)
        {
            if (!windowList.Contains(win)) windowList.Add(win);
        }

        internal void RegisterDocument(MockWordWindow win, bool mountWindow, bool activate)
        {
            if (mountWindow) EnsureWindowListed(win);
            CreatedWindows.Add(win);
            var doc = (MockWordDoc)win.Document;
            doc.OwnerApp = this;
            Documents.Docs.Add(doc);
            if (activate)
            {
                ActiveWindow = win;
                ActiveDocument = doc;
            }
        }

        internal void CloseWindowExternally(MockWordWindow closing, MockWordWindow nextActive)
        {
            windowList.Remove(closing);
            Documents.Docs.Remove((MockWordDoc)closing.Document);
            closing.CloseFormShell();
            ActiveWindow = nextActive;
            ActiveDocument = nextActive == null ? null : nextActive.Document;
        }
    }

    internal sealed class MockWordDoc
    {
        internal MockWordApp OwnerApp;
        internal MockWordWindow Window;
        internal readonly List<MockWordWindow> MountedWindows = new List<MockWordWindow>();
        public string FullName { get; set; }
        public string Name { get; set; }
        public string Path { get; set; }
        public bool Saved { get; set; }
        public bool ReadOnly { get { return false; } }
        public int CompatibilityMode { get { return 15; } }
        public object ActiveWindow { get { return Window; } }
        public MockWordWindowsCollection Windows { get; set; }

        public void Activate()
        {
            if (OwnerApp != null)
            {
                OwnerApp.ActiveDocument = this;
                if (Window != null) OwnerApp.ActiveWindow = Window;
            }
        }
    }

    internal sealed class MockWordWindow
    {
        private readonly Form form;
        private MockWordApp ownerApp;
        private bool comVisible;
        internal bool ChromeInitialized;

        internal MockWordWindow(Form form, string fullName, bool visible, bool unsavedNew = false, MockWordApp ownerApp = null)
        {
            this.form = form;
            this.ownerApp = ownerApp;
            var doc = new MockWordDoc
            {
                OwnerApp = ownerApp,
                FullName = fullName,
                Name = unsavedNew ? fullName : System.IO.Path.GetFileName(fullName),
                Path = unsavedNew ? "" : System.IO.Path.GetDirectoryName(fullName),
                Saved = !unsavedNew,
                Window = this
            };
            doc.Windows = new MockWordWindowsCollection(doc.MountedWindows);
            if (visible) doc.MountedWindows.Add(this);
            Document = doc;
            comVisible = visible;
            ChromeInitialized = visible;
            if (visible) form.Show();
        }

        internal void BindOwnerApp(MockWordApp app)
        {
            ownerApp = app;
            ((MockWordDoc)Document).OwnerApp = app;
        }

        internal void CloseFormShell()
        {
            comVisible = false;
            form.Hide();
        }

        public int Hwnd { get { return (int)form.Handle.ToInt64(); } }
        public object Document { get; private set; }
        public bool AllowShowOnVisibleSet = true;
        public bool Visible
        {
            get
            {
                // Matches real Word: flipping Win32 WS_VISIBLE via SetWindowPlacement causes
                // Window.Visible to read true even when doc.Windows.Count is still 0.
                return comVisible || (AllowShowOnVisibleSet && WorkspaceWindows.IsVisibleOnScreen(Hwnd));
            }
            set
            {
                if (value)
                {
                    // Matches real Word CWindow::FSetVisible(TRUE): only mounts doc.Windows / app.Windows
                    // and initializes Ribbon/_WwB chrome if Win32 WS_VISIBLE was not already set behind Word's back.
                    if (!comVisible && !WorkspaceWindows.IsVisibleOnScreen(Hwnd) && AllowShowOnVisibleSet)
                    {
                        ChromeInitialized = true;
                        var doc = (MockWordDoc)Document;
                        if (!doc.MountedWindows.Contains(this)) doc.MountedWindows.Add(this);
                        if (ownerApp != null) ownerApp.EnsureWindowListed(this);
                    }
                    comVisible = true;
                    if (AllowShowOnVisibleSet) form.Show();
                }
                else
                {
                    comVisible = false;
                    form.Hide();
                }
            }
        }
    }
}
