using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WordGit
{
    // Commits and the version picker: preview, compare, export, restore, change summary, and
    // branch create / switch / delete. Merges are handed to MergeCoordinator.
    internal sealed class VersionWorkflow : ISettingsHost
    {
        private readonly AddInContext context;
        private readonly MergeCoordinator merges;
        private int lastAppliedLanguage = -1;
        private DiffSummaryDialog openSummaryDialog;

        internal VersionWorkflow(AddInContext context, MergeCoordinator merges)
        {
            this.context = context;
            this.merges = merges;
            lastAppliedLanguage = UiLanguage.Index;
        }

        private static ServiceClient Kernel { get { return AddInContext.Kernel; } }

        private static string NoCommitInfo { get { return UiText.VersionNoCommitInfo; } }

        private WordDocuments Word { get { return context.Word; } }

        // Ribbon entry: the version picker, focused on one action when a command is given.
        internal void OpenHistory(HistoryAction? command)
        {
            context.Guard(() => { while (ManageHistory(command) && !command.HasValue) { } });
        }

        internal void CommitCurrent()
        {
            var document = Word.Current();
            var path = WordDocuments.LocalPath(document, true);
            if ((bool)((dynamic)document).ReadOnly)
                throw new InvalidOperationException(UiText.DocumentReadOnlySave);
            var client = Kernel;
            var status = client.Status(path);
            var review = status.Review;
            var historyPath = AddInContext.HistoryPath(path, review);
            context.EnsureIdle(historyPath);
            var branch = status.Branch;
            var head = status.Head;
            if (review != null && (head != review.Head || branch != review.Branch))
                throw new InvalidOperationException(UiText.VersionHistoryChanged);
            var finishingMerge = review != null && review.IsPendingMerge;
            if (finishingMerge) MergeCoordinator.CheckReviewComplete(document);
            var dialog = status.View == null ? null : status.View.CommitDialog;
            if (dialog == null) throw new InvalidOperationException(NoCommitInfo);
            if (review != null && (review.SourceBranch != null || review.ApplyToOriginal))
            {
                merges.FinishWorkingCopyMerge(document, path, review, dialog);
                return;
            }
            var target = Path.GetFileName(historyPath);
            var message = context.AskCommitMessage(document, path, dialog.Title, dialog.DefaultMessage, dialog.Ok);
            if (message == null) return;
            WordDocuments.SaveDocument(document);
            var author = context.Author;
            context.RunInBackground(historyPath, UiText.Format(UiText.VersionCommitTitle, target), async token =>
            {
                var result = await Task.Run(() => client.Commit(path, message, author, head));
                return result.Message;
            }, false, () => {
                if (finishingMerge) context.RefreshMergePanes(historyPath, path);
                else context.RefreshPane(path);
            });
        }

        // Returns true when the picker should open again (after creating a branch).
        internal bool ManageHistory(HistoryAction? command)
        {
            var document = Word.Current();
            var activePath = WordDocuments.LocalPath(document);
            var client = Kernel;
            var status = client.Status(activePath);
            var review = status.Review;
            var historyPath = AddInContext.HistoryPath(activePath, review);
            var branch = status.Branch;
            var activeTip = status.Head;
            if (activeTip == null) { context.Notice(UiText.HistoryNoCommit); return false; }
            var branches = status.Branches ?? new string[0];
            var filename = Path.GetFileName(historyPath);
            var deleting = command == HistoryAction.DeleteBranch;
            var chooseBranch = command == HistoryAction.SwitchBranch || command == HistoryAction.MergeBranch || deleting;
            if (review != null && (chooseBranch || command == HistoryAction.CreateBranch || command == HistoryAction.Restore || command == HistoryAction.ImportReview))
                throw new InvalidOperationException(UiText.DocumentUseOriginalHere);

            if (command == HistoryAction.ImportReview)
            {
                context.EnsureIdle(historyPath);
                if (merges.ImportReturnedDraft(document, activePath, branch, activeTip, branches)) ManageHistory(HistoryAction.Merge);
                return false;
            }

            HistoryAction action;
            Revision basis = null, other = null;
            string selectedBranch;
            DeletableBranch[] deletable = null;
            if (chooseBranch)
            {
                if (deleting) deletable = client.DeletableBranches(activePath);
                var alternatives = (deleting ? deletable.Select(item => item.Name).ToArray() : branches)
                    .Where(name => !String.Equals(name, branch, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (alternatives.Length == 0)
                {
                    context.Notice(deleting ? UiText.BranchNoneDeletable : UiText.Format(UiText.BranchOnlyOne, branch));
                    return false;
                }
                action = command.Value;
                selectedBranch = Dialogs.ChooseBranch(Word.Owner, filename, branch, alternatives, action);
                if (selectedBranch == null) return false;
            }
            else
            {
                using (var dialog = new HistoryDialog(filename, status.Commits, review == null, activeTip, branch,
                    status.View == null ? null : status.View.BranchFilter, name => client.History(activePath, name), command))
                {
                    if (dialog.ShowDialog(DialogPlacement.Prepare(dialog, Word.Owner)) != DialogResult.OK) return false;
                    action = dialog.Action;
                    basis = dialog.Basis;
                    other = dialog.Other;
                    selectedBranch = dialog.SelectedBranch;
                }
            }
            UiThread.EnsureContext();
            var readOnlyAction = action == HistoryAction.Preview || action == HistoryAction.Compare || action == HistoryAction.Export;
            if (!readOnlyAction) context.EnsureIdle(historyPath);
            switch (action)
            {
                case HistoryAction.ImportReview:
                    if (merges.ImportReturnedDraft(document, activePath, branch, activeTip, branches)) ManageHistory(HistoryAction.Merge);
                    break;
                case HistoryAction.CreateBranch:
                    if (CreateBranch(activePath, basis.Id)) context.RefreshPane(activePath);
                    return true;
                case HistoryAction.SwitchBranch:
                    SwitchBranch(document, activePath, selectedBranch);
                    break;
                case HistoryAction.MergeBranch:
                    merges.MergeBranch(document, activePath, historyPath, selectedBranch);
                    break;
                case HistoryAction.DeleteBranch:
                    if (DeleteBranch(client, activePath, deletable.First(item => item.Name == selectedBranch)))
                        context.RefreshPane(activePath);
                    break;
                case HistoryAction.Preview:
                    using (AddInContext.Busy()) PreviewVersion(activePath, basis.Id);
                    break;
                case HistoryAction.DiffSummary:
                    ShowDiffSummary(activePath, basis.Id);
                    break;
                case HistoryAction.Compare:
                    CompareVersions(document, activePath, basis.Id, other == null ? null : other.Id);
                    break;
                case HistoryAction.Export:
                    ExportVersion(activePath, basis.Id);
                    break;
                case HistoryAction.Restore:
                    RestoreVersion(document, activePath, basis.Id);
                    break;
                case HistoryAction.Merge:
                    merges.MergeVersions(activePath, historyPath, basis.Id, other.Id);
                    break;
            }
            return false;
        }

        internal void PreviewVersion(string path, string revision)
        {
            var file = Kernel.PreviewVersion(path, revision, context.Author);
            if (file == null) throw new InvalidOperationException(UiText.VersionPrepareFailed);
            if (context.Workspace != null) context.Workspace.OpenDocumentInHost(file, true);
            else Word.Open(file, true);
        }

        internal void ShowDiffSummary(string path, string revision, object document = null)
        {
            var snapshot = String.IsNullOrEmpty(revision) ? AddInContext.TryCaptureUnsavedSnapshot(document) : null;
            DiffSummary summary;
            try
            {
                using (AddInContext.Busy()) summary = Kernel.DiffSummary(path, revision, snapshot);
            }
            finally
            {
                if (snapshot != null) AddInContext.DiscardReviewOutput(snapshot);
            }
            if (openSummaryDialog != null && !openSummaryDialog.IsDisposed)
            {
                try { openSummaryDialog.Close(); } catch { }
                openSummaryDialog.Dispose();
                openSummaryDialog = null;
            }
            var dialog = new DiffSummaryDialog(summary, String.IsNullOrEmpty(revision)
                ? (Func<DiffBlock, int, DiffJumpResult>)((block, index) =>
                    DiffNavigation.JumpToDiffBlock(Word, context.App, path, block, index))
                : null);
            openSummaryDialog = dialog;
            dialog.FormClosed += (sender, args) =>
            {
                if (ReferenceEquals(openSummaryDialog, dialog)) openSummaryDialog = null;
                dialog.Dispose();
            };
            // Modeless owned dialog stays above Word so users can jump across edits and keep editing.
            DialogPlacement.Show(dialog, Word.Owner);
        }

        // Word compares the chosen version with the current draft (other == null) or with a second
        // version directly inside the running Word instance, avoiding a cold QuietWord process spawn.
        internal void CompareVersions(object document, string path, string basis, string other)
        {
            context.EnsureIdle(path);
            var useMemorySnapshot = other == null && !(bool)((dynamic)document).Saved;
            var plan = Kernel.ComparePlan(path, basis, other, context.Author, useMemorySnapshot);
            var sessionFolder = !String.IsNullOrEmpty(plan.Session) ? plan.Session : AppPaths.NewSession();
            var resultPath = Path.Combine(sessionFolder, Path.GetFileNameWithoutExtension(path) + UiText.VersionCompareFileSuffix + ".docx");
            var savedResult = false;
            try
            {
                using (AddInContext.Busy())
                {
                    if (useMemorySnapshot)
                        WordDocuments.WriteOpenXmlStream((string)((dynamic)document).WordOpenXML, plan.Revised);
                    var revisedAuthor = other != null ? UiText.CompareSelected : UiText.CompareCurrent;
                    Func<object> produce = () =>
                    {
                        var compared = Word.CompareToSessionFile(plan.Original, plan.Revised, resultPath, revisedAuthor);
                        savedResult = File.Exists(resultPath);
                        return compared;
                    };
                    if (context.Workspace != null)
                        context.Workspace.OpenProducedDocumentInHost(produce);
                    else
                    {
                        var compared = produce();
                        try { Word.EnsureVisibleAndActive(compared); }
                        finally { WordDocuments.Release(compared); }
                    }
                }
            }
            finally
            {
                try { if (!String.IsNullOrEmpty(plan.Original) && File.Exists(plan.Original)) File.Delete(plan.Original); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                try { if (!String.IsNullOrEmpty(plan.Revised) && File.Exists(plan.Revised)) File.Delete(plan.Revised); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                if (!savedResult && !String.IsNullOrEmpty(plan.Session))
                {
                    try { Directory.Delete(plan.Session); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }

        internal void ExportVersion(string path, string revision)
        {
            using (AddInContext.Busy())
            {
                var exported = Kernel.ExportVersion(path, revision, context.Author);
                if (exported.File != null)
                {
                    if (context.Workspace != null) context.Workspace.OpenDocumentInHost(exported.File, false);
                    else Word.Open(exported.File, false);
                }
                context.Notice(exported.Message ?? UiText.VersionExported);
            }
        }

        private static string ShortId(string revision)
        {
            if (String.IsNullOrEmpty(revision)) return "";
            return revision.Length <= 8 ? revision : revision.Substring(0, 8);
        }

        // Returns false when the user cancelled the name prompt.
        internal bool CreateBranch(string path, string revision)
        {
            var name = Dialogs.Ask(Word.Owner, UiText.Format(UiText.BranchCreateFrom, ShortId(revision)), "", true);
            if (name == null) return false;
            using (AddInContext.Busy())
                context.Notice(Kernel.CreateBranch(path, name, revision, context.Author));
            return true;
        }

        internal bool CreateTag(string path, string revision)
        {
            var name = Dialogs.Ask(Word.Owner, UiText.Format(UiText.TagCreatePrompt, ShortId(revision)), "", true,
                null, UiText.TagCreateAccept, UiText.TagNameLabel, UiText.TagCreateTip, "WordGit · " + UiText.TagNameLabel);
            if (name == null) return false;
            using (AddInContext.Busy())
                context.Notice(Kernel.CreateTag(path, name, revision));
            return true;
        }

        internal bool DeleteTag(string path, string tagName)
        {
            if (String.IsNullOrWhiteSpace(tagName)) return false;
            if (ThemedMessageBox.Show(Word.Owner, UiText.Format(UiText.TagDeleteConfirm, tagName), UiText.TagDeleteTitle,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
            using (AddInContext.Busy())
                context.Notice(Kernel.DeleteTag(path, tagName));
            return true;
        }

        // The confirmation, naming the branch's last commit, comes from branch/deletable.
        private bool DeleteBranch(ServiceClient client, string path, DeletableBranch target)
        {
            if (ThemedMessageBox.Show(Word.Owner, target.Confirm, UiText.BranchDeleteTitle, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
            using (AddInContext.Busy())
                context.Notice(client.DeleteBranch(path, target.Name, context.Author));
            return true;
        }

        internal void RestoreVersion(object document, string path, string revision)
        {
            WordDocuments.EnsureRestorable(document);
            if (ThemedMessageBox.Show(Word.Owner, UiText.VersionRestoreConfirm, "WordGit",
                MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
            WordDocuments.SaveDocument(document);
            var author = context.Author;
            var client = Kernel;
            context.RunInBackground(path, UiText.Format(UiText.VersionRestoreTitle, ShortId(revision)), async token =>
            {
                var prepared = await Task.Run(() => client.RestoreVersion(path, revision, author));
                if (prepared.Unchanged) return prepared.Message ?? UiText.VersionUnchanged;
                if (prepared.Id == null) throw new InvalidOperationException(UiText.VersionPrepareFailed);
                return Word.ApplyReplacement(prepared.Document ?? path, prepared.Id, true);
            }, false, () => context.RefreshPane(path), AddInContext.ReplacingStatus);
        }

        private void SwitchBranch(object document, string path, string target)
        {
            WordDocuments.EnsureReplaceable(path);
            string message = null;
            var status = Kernel.Status(path);
            if (!(bool)((dynamic)document).Saved || status.WorkingState == "changed")
            {
                if ((bool)((dynamic)document).ReadOnly)
                    throw new InvalidOperationException(UiText.DocumentReadOnlySave);
                // The question and the commit dialog come from the kernel (status.view.switchDialog).
                var dialog = status.View == null ? null : status.View.SwitchDialog;
                if (dialog == null) throw new InvalidOperationException(NoCommitInfo);
                var answer = ThemedMessageBox.Show(Word.Owner, dialog.Confirm,
                    "WordGit", MessageBoxButtons.YesNo, MessageBoxIcon.Question);
                if (answer != DialogResult.Yes) return;
                message = context.AskCommitMessage(document, path, dialog.Title, dialog.DefaultMessage, dialog.Ok);
                if (message == null) return;
                WordDocuments.SaveDocument(document);
            }
            var author = context.Author;
            var client = Kernel;
            context.RunInBackground(path, UiText.Format(UiText.VersionSwitchTitle, target), async token =>
            {
                var prepared = await Task.Run(() => client.SwitchBranch(path, target, message, author));
                if (prepared.Id == null) throw new InvalidOperationException(UiText.VersionBranchFailed);
                return Word.ApplyReplacement(prepared.Document ?? path, prepared.Id, true);
            }, false, () => context.RefreshPane(path), AddInContext.ReplacingStatus);
        }

        // Where the commit history is stored; moving it waits until no operation is running.
        internal void ShowDataDirectory(IWin32Window owner = null)
        {
            var info = Kernel.Info();
            var current = info == null ? null : info.DataDirectory;
            if (String.IsNullOrEmpty(current)) throw new InvalidOperationException(UiText.DataDirectoryUpdateKernel);
            string target;
            using (var dialog = new DataDirectoryDialog(current, context.Operations.Count == 0))
            {
                if (dialog.ShowDialog(owner ?? DialogPlacement.Prepare(dialog, Word.Owner)) != DialogResult.OK) return;
                target = dialog.SelectedDirectory;
            }
            if (context.Operations.Count != 0) throw new InvalidOperationException(UiText.DataDirectoryWaitOperations);
            context.RunInBackground(current, UiText.DataDirectoryMoveTitle,
                token => Task.Run(() =>
                {
                    var result = Kernel.ChangeDataDirectory(target);
                    return result.Message + Environment.NewLine + result.DataDirectory;
                }), false, () => context.RefreshPane(context.VisiblePanePath()), UiText.DataDirectoryMoving);
        }

        // ---- Settings (ribbon) and what the settings dialog asks of the add-in ----

        internal void ShowSettings(SettingsPage page)
        {
            if (lastAppliedLanguage < 0) lastAppliedLanguage = UiLanguage.Index;
            var settings = SharedSettings.Load();
            Action<IWin32Window> deferred;
            bool applied;
            using (var dialog = new SettingsDialog(settings, page, this))
            {
                var result = dialog.ShowDialog(DialogPlacement.Prepare(dialog, Word.Owner));
                deferred = dialog.DeferredAction;
                applied = result == DialogResult.OK || dialog.Saved != null;
            }
            if (applied) ((ISettingsHost)this).OnSettingsApplied();
            if (deferred != null) deferred(Word.Owner);
        }

        void ISettingsHost.OnSettingsApplied()
        {
            // Refresh the Word Ribbon immediately (group/button labels, supertips, and theme icons).
            context.InvalidateRibbon();
            var languageChanged = lastAppliedLanguage >= 0 && lastAppliedLanguage != UiLanguage.Index;
            lastAppliedLanguage = UiLanguage.Index;
            if (languageChanged && context.Panes != null)
            {
                RecreatePanesForLanguageChange();
                return;
            }
            if (context.Panes != null)
            {
                context.Panes.ApplyLayoutSettings();
                context.Panes.RefreshThemes();
            }
            if (context.Workspace != null)
            {
                context.Workspace.ApplyPaneSettings();
                context.Workspace.RefreshTabsInPlace();
            }
            // The reminder interval or theme may have changed: refresh the pane with them.
            context.RefreshPane(context.VisiblePanePath());
        }

        private void RecreatePanesForLanguageChange()
        {
            object activeWindow = null;
            int? historyWidth = null;
            var workspaceVisible = context.Workspace != null && context.Workspace.IsVisible;
            var topTabsVisible = context.Workspace != null && context.Workspace.IsTopTabsVisible;
            var workspaceFolder = (workspaceVisible || topTabsVisible) ? context.Workspace.CurrentFolder : null;
            try
            {
                if (context.App != null && (int)context.App.Windows.Count > 0)
                {
                    activeWindow = (object)context.App.ActiveWindow;
                    var handle = (int)((dynamic)activeWindow).Hwnd;
                    historyWidth = context.Panes.VisibleHistoryWidth(handle);
                }
                context.Panes.ResetAll();
                if (workspaceVisible) context.Workspace.ReloadAfterLanguageChange(workspaceFolder);
                else if (topTabsVisible || SharedSettings.ReadTabsPosition() == "top") context.Workspace.ShowTopTabsOnly();
                if (activeWindow != null && historyWidth.HasValue) context.ShowPane(activeWindow, historyWidth);
            }
            catch (Exception error)
            {
                AppPaths.LogError("recreate panes after language change: " + error);
            }
            finally
            {
                WordDocuments.Release(activeWindow);
            }
        }

        string ISettingsHost.DataDirectory()
        {
            var info = Kernel.Info();
            return info == null ? null : info.DataDirectory;
        }

        bool ISettingsHost.CanMoveDataDirectory { get { return context.Operations.Count == 0; } }

        void ISettingsHost.MoveDataDirectory(IWin32Window owner) { ShowDataDirectory(owner); }

        void ISettingsHost.OpenDataDirectory(IWin32Window owner)
        {
            var folder = ((ISettingsHost)this).DataDirectory();
            if (String.IsNullOrEmpty(folder)) return;
            try
            {
                Directory.CreateDirectory(folder);
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true });
            }
            catch (Exception error)
            {
                ThemedMessageBox.Show(owner, error.Message, "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        string ISettingsHost.ActiveDocumentPath()
        {
            object document = null;
            try
            {
                if (context.App == null || (int)context.App.Documents.Count == 0) return null;
                document = (object)context.App.ActiveDocument;
                if (document == null) return null;
                return WordDocuments.LocalPath(document, false);
            }
            catch (Exception) { return null; }
            finally { WordDocuments.Release(document); }
        }

        StorageStats ISettingsHost.StorageStats(string document) { return Kernel.StorageStats(document); }

        CacheCleanResult ISettingsHost.CleanCache() { return Kernel.CleanCache(); }

        DeleteHistoryResult ISettingsHost.DeleteDocumentHistory(string document, string confirmName, bool acknowledged)
        {
            return Kernel.DeleteDocumentHistory(document, confirmName, acknowledged);
        }

        void ISettingsHost.OnDocumentHistoryDeleted()
        {
            if (context.Workspace != null) context.Workspace.RefreshTabsInPlace();
            context.RefreshPane(context.VisiblePanePath());
        }

        string ISettingsHost.EnvironmentSummary()
        {
            string serviceError;
            var info = ServiceClient.TryReadRunningInfo(out serviceError);
            if (info == null)
                return UiText.Format(UiText.DiagnosticsReportKernelError, Diagnostics.ScrubSecrets(serviceError ?? UiText.ServiceNotStarted));
            var kernelLine = UiText.Format(UiText.DiagnosticsReportKernel, info.Version, info.Os, info.Arch);
            var gitLine = info.Git == null
                ? UiText.DiagnosticsReportGitUnknown
                : UiText.Format(UiText.DiagnosticsReportGit, info.Git.Describe);
            return kernelLine + Environment.NewLine + gitLine;
        }

        string ISettingsHost.GitSummary()
        {
            string serviceError;
            var info = ServiceClient.TryReadRunningInfo(out serviceError);
            return info == null || info.Git == null ? null : info.Git.Summary;
        }

        void ISettingsHost.InstallGit(IWin32Window owner)
        {
            GitSetup.Offer(owner, ((ISettingsHost)this).GitSummary());
        }

        Task<UpdateResult> ISettingsHost.CheckUpdatesAsync(bool includeBeta, System.Threading.CancellationToken token)
        {
            return UpdateChecker.CheckAsync(AppInfo.DisplayVersion, includeBeta, token);
        }

        string ISettingsHost.BuildDiagnosticsReport()
        {
            string serviceError;
            var info = ServiceClient.TryReadRunningInfo(out serviceError);
            return Diagnostics.BuildReport(info, serviceError, "Microsoft Word / COM Add-in");
        }

        string ISettingsHost.ExportDiagnostics()
        {
            return Kernel.ExportDiagnostics(((ISettingsHost)this).BuildDiagnosticsReport(), null, null);
        }

        void ISettingsHost.OpenLogs(IWin32Window owner) { Diagnostics.OpenLogDirectory(owner); }
    }
}
