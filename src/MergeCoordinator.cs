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
            context.RunInBackground(historyPath, "合并分支", token => GenerateBranchMerge(document, path,
                source, null), false, initialStatus: "正在生成 Word 修订合并稿…");
        }

        internal void MergeVersions(string path, string historyPath, string basis, string other)
        {
            var versions = Kernel.MergeVersions(path, basis, other, context.Author);
            context.RunInBackground(historyPath, "合并两个历史版本", async token =>
            {
                await OpenBackgroundReview(versions.Draft, worker => worker.BuildVersionReviewFile(
                    versions.Original, versions.Revised, null, true, versions.Draft), versions.Review);
                return versions.Notice ?? "已打开合并稿。处理修订后点击右侧的「完成合并」。";
            }, false, initialStatus: "正在生成 Word 修订合并稿…");
        }

        // A merge draft only makes sense on top of committed work; the kernel enforces the same
        // rule, this check fails before the user waits for anything.
        private static void CheckMergeTarget(string path)
        {
            WordDocuments.EnsureReplaceable(path);
            if (ServiceClient.Connect().Status(path).WorkingState == "changed")
                throw new InvalidOperationException("请先提交当前分支的修改，再生成合并稿。");
        }

        internal async Task<string> GenerateBranchMerge(object document, string path, string source, string submitted)
        {
            if (!(bool)((dynamic)document).Saved)
                throw new InvalidOperationException("请先提交当前分支的修改，再生成合并稿。");
            CheckMergeTarget(path);
            var client = Kernel;
            var plan = await Task.Run(() => client.MergeContext(path, source, submitted));
            if (plan.UpToDate) return plan.Message ?? "来源分支的提交已包含在当前分支。";
            if (plan.Draft == null) throw new InvalidOperationException("没能准备合并稿，请稍后重试。");
            if (!plan.BasisIsTarget && plan.SubmittedBase == null && plan.Review != null &&
                (plan.Review.SourceBranch ?? "").StartsWith("refs/remotes/", StringComparison.Ordinal))
                return await GenerateCollaborationReview(plan, document, path);
            await OpenBackgroundReview(plan.Draft, worker => worker.BuildBranchMergeFile(plan, plan.Draft), plan.Review);
            return plan.Notice ?? "已打开合并稿。处理修订后点击右侧的「完成合并」。";
        }

        private async Task<string> GenerateCollaborationReview(MergePlan plan, object document, string path)
        {
            var staging = Path.Combine(Path.GetDirectoryName(plan.Draft), "协作修订暂存.docx");
            try
            {
                CollaborationReview review = null;
                var executable = Path.Combine((string)context.App.Path, "WINWORD.EXE");
                await QuietWord.Run(executable, worker => review = worker.PrepareCollaboration(plan, staging));
                var selected = review.Choose(Word.Owner);
                if (selected == null) return null;
                await OpenBackgroundReview(plan.Draft, worker => worker.CompleteCollaboration(review, selected, plan.Draft),
                    plan.Review, () => {
                        if (!(bool)((dynamic)document).Saved)
                            throw new InvalidOperationException("合并期间主稿有未保存修改，请先提交再重试。");
                        CheckMergeTarget(path);
                    });
                return "双方修改已合入审阅稿。核对正文和批注后，点击「完成合并」。";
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
                var draft = Word.Open(resultPath, false);
                opened = true;
                if (review != null && showPane) ShowMergePane(draft);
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
                if (picker.ShowDialog(Word.Owner) != DialogResult.OK) return false;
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
                    message = context.AskCommitMessage(document, path, "提交当前稿并继续返稿合并", "");
                    if (message == null) return false;
                    if (!String.Equals(WordDocuments.LocalPath(document), path, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("当前稿路径已变化，请重新选择返稿。");
                    WordDocuments.SaveDocument(document);
                    author = context.Author;
                }
            }
            UiThread.EnsureContext();
            var client = Kernel;
            context.RunInBackground(path, options.CreateMergeDraft ? "生成返稿合并稿" : "保存返稿", async token =>
            {
                var expected = tip;
                if (message != null)
                {
                    var committed = await Task.Run(() => client.Commit(path, message, author, tip, branch));
                    expected = committed.Commit ?? tip;
                }
                var imported = await Task.Run(() => client.ImportReview(path, options.FilePath, basis.Id,
                    options.Branch, options.Reviewer, expected, branch));
                var saved = imported.Message ?? "已归档原始返稿。";
                if (!options.CreateMergeDraft) return saved + " 可在提交图中预览或对比返稿。";
                try
                {
                    return saved + " " + await GenerateBranchMerge(document, path, imported.Source, basis.Id);
                }
                catch (Exception error)
                {
                    AppPaths.LogError("import review merge: " + error);
                    return saved + Environment.NewLine + "生成合并稿未完成：" + error.Message +
                        Environment.NewLine + "再次选择同一返稿和送审版本时会继续使用这份记录。";
                }
            }, false, () => context.RefreshPane(path), options.CreateMergeDraft ? "正在准备返稿并生成 Word 修订合并稿…" : "正在保存返稿…");
            return false;
        }

        internal static void CheckReviewComplete(object document)
        {
            if (WordDocuments.DocumentRevisionCount(document) > 0 || WordDocuments.ReviewItems(document).Any(item => !item.IsComment))
                throw new InvalidOperationException("合并稿仍有待处理的修订，请先逐条接受或拒绝。");
        }

        internal void FinishWorkingCopyMerge(object document, string path, PendingReview review)
        {
            var fromBranch = review.SourceBranch != null && !review.SourceBranch.StartsWith(ReferenceText.ReviewArchivePrefix, StringComparison.Ordinal);
            var summary = fromBranch ? "合并分支 " + ReferenceText.Label(review.SourceBranch) : "合并返稿";
            var message = Dialogs.Ask(Word.Owner, "确认合并到「" + review.Branch + "」", summary);
            if (message == null) return;
            WordDocuments.SaveDocument(document);
            var author = context.Author;
            var original = review.Original;
            var client = Kernel;
            context.RunInBackground(original, "合并提交 · " + Path.GetFileName(original), async token =>
            {
                var prepared = await Task.Run(() => client.FinishMerge(path, message, author));
                if (prepared.Id == null) throw new InvalidOperationException("没能准备合并结果，请稍后重试。");
                return Word.ApplyReplacement(prepared.Document ?? original, prepared.Id, true);
            }, false, () => context.RefreshMergePanes(original, path));
        }
    }
}
