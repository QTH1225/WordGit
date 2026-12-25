using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WordGit
{
    // Merge drafts: branch merges, merges of two historical versions, collaboration pulls,
    // returned review drafts, and finishing a merge back into the original document.
    internal sealed class MergeCoordinator
    {
        private readonly AddInContext context;

        internal MergeCoordinator(AddInContext context) { this.context = context; }

        private static ServiceClient Kernel { get { return AddInContext.Kernel; } }

        private WordDocuments Word { get { return context.Word; } }

        internal void MergeBranch(object document, string path, string historyPath, string source)
        {
            CheckMergeTarget(path);
            context.RunInBackground(historyPath, UiText.ActionMergeBranch, (token, report) => GenerateBranchMerge(document, path,
                source, null, report), false, initialStatus: UiText.MergeGenerating);
        }

        internal void MergeVersions(string path, string historyPath, string basis, string other)
        {
            var versions = Kernel.MergeVersions(path, basis, other, context.Author);
            context.RunInBackground(historyPath, UiText.MergeVersionsTitle, async token =>
            {
                await OpenBackgroundReview(versions.Draft, worker => worker.BuildVersionReviewFile(
                    versions.Original, versions.Revised, null, true, versions.Draft), versions.Review);
                return versions.Notice ?? UiText.MergeDraftOpened;
            }, false, initialStatus: UiText.MergeGenerating);
        }

        // A merge draft only makes sense on top of committed work; the kernel enforces the same
        // rule, this check fails before the user waits for anything.
        private static void CheckMergeTarget(string path)
        {
            WordDocuments.EnsureReplaceable(path);
            if (ServiceClient.Connect().Status(path).WorkingState == "changed")
                throw new InvalidOperationException(UiText.MergeCommitFirst);
        }

        internal async Task<string> GenerateBranchMerge(object document, string path, string source, string submitted,
            Action<string> reportProgress = null)
        {
            if (!(bool)((dynamic)document).Saved)
                throw new InvalidOperationException(UiText.MergeCommitFirst);
            CheckMergeTarget(path);
            if (reportProgress != null) reportProgress(UiText.MergeStepContext);
            var client = Kernel;
            var plan = await Task.Run(() => client.MergeContext(path, source, submitted));
            if (plan.UpToDate) return plan.Message ?? UiText.MergeUpToDate;
            if (plan.Draft == null) throw new InvalidOperationException(UiText.MergeDraftFailed);
            if (!plan.BasisIsTarget && plan.SubmittedBase == null && plan.Review != null &&
                (plan.Review.SourceBranch ?? "").StartsWith("refs/remotes/", StringComparison.Ordinal))
                return await GenerateCollaborationReview(plan, document, path, reportProgress);
            await OpenBackgroundReview(plan.Draft, worker => worker.BuildBranchMergeFile(plan, plan.Draft, reportProgress), plan.Review);
            return plan.Notice ?? UiText.MergeDraftOpened;
        }

        private async Task<string> GenerateCollaborationReview(MergePlan plan, object document, string path,
            Action<string> reportProgress = null)
        {
            var staging = Path.Combine(Path.GetDirectoryName(plan.Draft), "协作修订暂存.docx");
            try
            {
                if (reportProgress != null) reportProgress(UiText.MergeStepCollabAnalyze);
                CollaborationReview review = null;
                var executable = Path.Combine((string)context.App.Path, "WINWORD.EXE");
                await QuietWord.Run(executable, worker => review = worker.PrepareCollaboration(plan, staging));
                var selected = review.Choose(Word.Owner);
                if (selected == null) return null;
                if (reportProgress != null) reportProgress(UiText.MergeStepCollabApply);
                await OpenBackgroundReview(plan.Draft, worker => worker.CompleteCollaboration(review, selected, plan.Draft),
                    plan.Review, () => {
                        if (!(bool)((dynamic)document).Saved)
                            throw new InvalidOperationException(UiText.MergeUnsavedDuring);
                        CheckMergeTarget(path);
                    });
                return UiText.MergeCollaborationReady;
            }
            finally
            {
                try { File.Delete(staging); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        // The draft is produced by a second, hidden Word instance so the document the user is
        // reading keeps its focus and scroll position.
        internal async Task OpenBackgroundReview(string resultPath, Action<WordDocuments> build,
            PendingReview review = null, Action validate = null, bool showPane = true)
        {
            var wordExe = Word == null ? null : Path.Combine((string)context.App.Path, "WINWORD.EXE");
            var opened = false;
            try
            {
                await QuietWord.Run(wordExe, build);
                if (validate != null) validate();
                if (review != null) await Task.Run(() => ServiceClient.Connect().RegisterMerge(resultPath, review));
                if (context.Workspace != null && context.Workspace.IsVisible)
                {
                    context.Workspace.OpenDocumentInHost(resultPath, false);
                    opened = true;
                    if (review != null && showPane && context.Panes != null)
                    {
                        object activeWin = null;
                        try
                        {
                            activeWin = (object)context.App.ActiveWindow;
                            context.ShowPane(activeWin);
                        }
                        catch (Exception error) { AppPaths.LogError("open merge review pane: " + error); }
                        finally { WordDocuments.Release(activeWin); }
                    }
                }
                else
                {
                    var draft = Word.Open(resultPath, false);
                    opened = true;
                    if (review != null && showPane) ShowMergePane(draft);
                }
            }
            finally
            {
                if (!opened) AddInContext.DiscardReviewOutput(resultPath);
            }
        }

        // A freshly opened merge draft gets its own pane with the review list and「完成合并」.
        internal void ShowMergePane(object result)
        {
            if (context.Panes == null) return;
            try { context.ShowPane((object)((dynamic)result).ActiveWindow); }
            catch (Exception error) { AppPaths.LogError("open merge review pane: " + error); }
        }

        // Returns true when the user asked to merge two historical versions instead; the caller
        // then opens the version picker for that.
        internal bool ImportReturnedDraft(object document, string path, string branch, string tip, string[] branches)
        {
            ImportReviewOptions options;
            var history = Kernel.Status(path).History;
            using (var picker = new ImportReviewDialog(path, history, branch, branches))
            {
                if (picker.ShowDialog(DialogPlacement.Prepare(picker, Word.Owner)) != DialogResult.OK) return false;
                if (picker.ChooseHistoricalMerge) return true;
                options = picker.Options;
            }

            var basis = options.Basis;
            string message = null;
            string author = null;
            if (options.CreateMergeDraft)
            {
                WordDocuments.EnsureReplaceable(path);
                if (!(bool)((dynamic)document).Saved || Kernel.Status(path).WorkingState == "changed")
                {
                    if ((bool)((dynamic)document).ReadOnly)
                        throw new InvalidOperationException(UiText.DocumentReadOnlySave);
                    message = context.AskCommitMessage(document, path, UiText.ImportCommitFirstTitle, "");
                    if (message == null) return false;
                    if (!String.Equals(WordDocuments.LocalPath(document), path, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException(UiText.ImportPathChanged);
                    WordDocuments.SaveDocument(document);
                    author = context.Author;
                }
            }
            UiThread.EnsureContext();
            var client = Kernel;
            context.RunInBackground(path, options.CreateMergeDraft ? UiText.ImportMergeTitle : UiText.ImportSaveTitle, async (token, report) =>
            {
                var expected = tip;
                if (message != null)
                {
                    var committed = await Task.Run(() => client.Commit(path, message, author, tip, branch));
                    expected = committed.Commit ?? tip;
                }
                var imported = await Task.Run(() => client.ImportReview(path, options.FilePath, basis.Id,
                    options.Branch, options.Reviewer, expected, branch));
                var saved = imported.Message ?? UiText.ImportArchived;
                if (!options.CreateMergeDraft) return UiText.Format(UiText.ImportSavedOnly, saved);
                try
                {
                    return saved + " " + await GenerateBranchMerge(document, path, imported.Source, basis.Id, report);
                }
                catch (Exception error)
                {
                    AppPaths.LogError("import review merge: " + error);
                    return saved + Environment.NewLine + UiText.Format(UiText.ImportMergeIncomplete, error.Message) +
                        Environment.NewLine + UiText.ImportMergeResume;
                }
            }, false, () => context.RefreshPane(path), options.CreateMergeDraft ? UiText.ImportMergingProgress : UiText.ImportSavingProgress);
            return false;
        }

        internal static void CheckReviewComplete(object document)
        {
            if (WordDocuments.HasDocumentRevisions(document))
                throw new InvalidOperationException(UiText.MergeUnresolved);
        }

        // `dialog` is the draft's status.view.commitDialog: "确认合并到「分支」" and the default message.
        internal void FinishWorkingCopyMerge(object document, string path, PendingReview review, CommitDialogView dialog)
        {
            var message = Dialogs.Ask(Word.Owner, dialog.Title, dialog.DefaultMessage, false, null, dialog.Ok);
            if (message == null) return;
            WordDocuments.SaveDocument(document);
            var author = context.Author;
            var original = review.Original;
            var client = Kernel;
            context.RunInBackground(original, UiText.Format(UiText.MergeCommitTitle, Path.GetFileName(original)), async token =>
            {
                var prepared = await Task.Run(() => client.FinishMerge(path, message, author));
                if (prepared.Id == null) throw new InvalidOperationException(UiText.MergeResultFailed);
                return Word.ApplyReplacement(prepared.Document ?? original, prepared.Id, true);
            }, false, () => context.RefreshMergePanes(original, path));
        }
    }
}
