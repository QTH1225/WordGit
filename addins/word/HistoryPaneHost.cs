using System;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace WordGit
{
    // The history pane of each Word window: loads what it shows from the kernel and runs the
    // actions its buttons send back through the workflows.
    internal sealed class HistoryPaneHost
    {
        private readonly AddInContext context;
        private readonly VersionWorkflow versions;
        private readonly RemoteWorkflow remotes;

        internal HistoryPaneHost(AddInContext context, VersionWorkflow versions, RemoteWorkflow remotes)
        {
            this.context = context;
            this.versions = versions;
            this.remotes = remotes;
        }

        private static ServiceClient Kernel { get { return AddInContext.Kernel; } }

        private WordDocuments Word { get { return context.Word; } }

        // Ribbon「提交图」: toggles the pane of the active window open or closed.
        internal void ToggleActive()
        {
            if (context.App != null && context.Panes != null && (int)context.App.Windows.Count > 0)
            {
                object activeWindow = null;
                try
                {
                    activeWindow = (object)context.App.ActiveWindow;
                    if (activeWindow != null)
                    {
                        var handle = (int)((dynamic)activeWindow).Hwnd;
                        if (context.Panes.VisibleHistoryWidth(handle).HasValue)
                        {
                            context.Panes.HideHistory(handle);
                            if (context.Workspace != null) context.Workspace.CaptureHistoryWidth();
                            return;
                        }
                    }
                }
                finally { WordDocuments.Release(activeWindow); }
            }
            ShowActive();
        }

        internal void ShowActive()
        {
            Word.Current();
            Show((object)context.App.ActiveWindow);
            if (context.Workspace != null) context.Workspace.CaptureHistoryWidth();
        }

        internal void Show(object window, int? width = null) { Show(window, width, false); }

        internal void Show(object window, int? width, bool allowUnsaved)
        {
            var handle = (int)((dynamic)window).Hwnd;
            object paneDocument = ((dynamic)window).Document;
            string panePath;
            try
            {
                try { panePath = WordDocuments.LocalPath(paneDocument); }
                catch (InvalidOperationException)
                {
                    if (!width.HasValue && !allowUnsaved) throw;
                    // Keep the shared pane open and let it explain why this document has no history.
                    panePath = (string)((dynamic)paneDocument).FullName;
                }
            }
            finally { WordDocuments.Release(paneDocument); }
            context.Panes.Show(window, panePath, async () =>
            {
                var data = await LoadPaneAsync(DocumentForWindow(handle), Word);
                if (!String.Equals(WordDocuments.LocalPath(DocumentForWindow(handle)), data.DocumentPath, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(UiText.PaneDocumentChangedGraph);
                data.NavigateReviewItem = item => context.Guard(() => Word.GoToReviewItem(DocumentForWindow(handle), item));
                data.NavigateDiffBlock = (block, index) =>
                    DiffNavigation.JumpToDiffBlock(Word, context.App, data.DocumentPath, block, index);
                data.ResolveReviewItem = (item, accept) =>
                {
                    var resolved = false;
                    context.Guard(() =>
                    {
                        var document = DocumentForWindow(handle);
                        if (!String.Equals(WordDocuments.LocalPath(document), data.DocumentPath, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException(UiText.PaneDocumentChangedList);
                        Word.ResolveReviewItem(document, item, accept);
                        resolved = true;
                    });
                    return resolved;
                };
                return data;
            },
                (shownPath, action, revision, other) => context.Guard(() => RunAction(handle, shownPath, action, revision, other)), width);
        }

        private void RunAction(int handle, string shownPath, HistoryAction action, string revision, string other)
        {
            var document = DocumentForWindow(handle);
            var path = WordDocuments.LocalPath(document);
            if (!String.Equals(shownPath, path, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(UiText.PaneDocumentChanged);
            switch (action)
            {
                case HistoryAction.ImportReview:
                    Word.ActivateIfNeeded(document);
                    versions.ManageHistory(HistoryAction.ImportReview);
                    return;
                case HistoryAction.Commit:
                    Word.ActivateIfNeeded(document);
                    versions.CommitCurrent();
                    return;
                case HistoryAction.LinkRemote:
                    Word.ActivateIfNeeded(document);
                    remotes.LinkRemote();
                    return;
                case HistoryAction.FetchRemote:
                case HistoryAction.PullRemote:
                case HistoryAction.PushRemote:
                    Word.ActivateIfNeeded(document);
                    remotes.SyncRemote(action == HistoryAction.FetchRemote ? RemoteSync.Fetch
                        : action == HistoryAction.PullRemote ? RemoteSync.Pull : RemoteSync.Push);
                    return;
                case HistoryAction.CompareLatest:
                    var head = Kernel.Status(path).Head;
                    if (head == null) { context.Notice(UiText.PaneNoCommitToCompare); return; }
                    versions.CompareVersions(document, path, head, null);
                    return;
                case HistoryAction.Compare:
                    versions.CompareVersions(document, path, revision, other);
                    return;
                case HistoryAction.DiffSummary:
                    versions.ShowDiffSummary(path, revision, String.IsNullOrEmpty(revision) ? document : null);
                    return;
                case HistoryAction.Export:
                    versions.ExportVersion(path, revision);
                    return;
                case HistoryAction.Restore:
                    EnsureOriginal(document, path);
                    versions.RestoreVersion(document, path, revision);
                    return;
                case HistoryAction.CreateBranch:
                    EnsureOriginal(document, path);
                    if (versions.CreateBranch(path, revision)) context.RefreshPane(path);
                    return;
                case HistoryAction.CreateTag:
                    EnsureOriginal(document, path);
                    if (versions.CreateTag(path, revision)) context.RefreshPane(path);
                    return;
                case HistoryAction.DeleteTag:
                    EnsureOriginal(document, path);
                    if (versions.DeleteTag(path, other)) context.RefreshPane(path);
                    return;
                case HistoryAction.ManageHistory:
                    using (var dialog = new HistoryManagerDialog(path))
                    {
                        dialog.ShowDialog(DialogPlacement.Prepare(dialog, Word.Owner));
                        if (dialog.Changed) context.RefreshPane(path);
                    }
                    return;
                default:
                    using (AddInContext.Busy()) versions.PreviewVersion(path, revision);
                    return;
            }
        }

        // Actions that change the history run on the original document, never on a merge draft.
        private void EnsureOriginal(object document, string path)
        {
            if (Kernel.Status(path).Review != null)
                throw new InvalidOperationException(UiText.DocumentUseOriginalHere);
            Word.ActivateIfNeeded(document);
            context.EnsureIdle(path);
        }

        private object DocumentForWindow(int handle)
        {
            var application = context.App;
            if (application.Windows.Count > 0)
            {
                object active = application.ActiveWindow;
                if ((int)((dynamic)active).Hwnd == handle) return ((dynamic)active).Document;
                foreach (object window in application.Windows)
                    if ((int)((dynamic)window).Hwnd == handle) return ((dynamic)window).Document;
            }
            throw new InvalidOperationException(UiText.PaneWindowClosed);
        }

        private static async Task<HistoryPaneData> LoadPaneAsync(object document, WordDocuments word)
        {
            // Capture Word COM values on its UI thread; discovery, the service round trip and
            // the history read all run in the worker so nothing blocks Word before the pane paints.
            var path = WordDocuments.LocalPath(document);
            var readOnly = (bool)((dynamic)document).ReadOnly;
            var result = await Task.Run(() =>
            {
                var client = ServiceClient.Connect();
                var status = client.Status(path);
                var review = status.Review;
                var workingCopy = new WorkingCopy(path, unsaved => client.WorkingState(path, unsaved));
                return new HistoryPaneData
                {
                    DocumentPath = path, HistoryPath = AddInContext.HistoryPath(path, review),
                    Head = status.Head, InitialHistory = status.Commits,
                    View = status.View, Working = status.Working,
                    Load = name => client.History(path, name),
                    WorkingState = workingCopy.State, UnsavedState = workingCopy.Unsaved, Remote = status.Remote
                };
            });
            result.IsSaved = () => (bool)((dynamic)document).Saved;
            var pendingMerge = result.PendingMerge;
            result.LoadReviewItems = () => WordDocuments.ReviewItems(document, !pendingMerge,
                maxRevisions: WordDocuments.MaxPaneRevisions, maxComments: WordDocuments.MaxPaneComments);
            result.ReviewSignature = () => WordDocuments.ReviewSignature(document);
            result.DocumentCommentCount = () => WordDocuments.DocumentCommentCount(document);
            result.DocumentRevisionCount = () => WordDocuments.DocumentRevisionCount(document);
            result.CanResolveRevisions = !readOnly;
            if (!AppPaths.IsSessionFile(path))
            {
                result.ProbeLiveDiff = () => WordDocuments.ProbeLiveDiff(document, path);
                result.LoadWorkingDiffAsync = allowHeavyUnsaved => LoadWorkingDiffForPaneAsync(word, document, path, allowHeavyUnsaved);
            }
            return result;
        }

        private static async Task<DiffSummary> LoadWorkingDiffForPaneAsync(WordDocuments word, object document, string path, bool allowHeavyUnsaved)
        {
            bool saved;
            try
            {
                if (!String.Equals(WordDocuments.LocalPath(document), path, StringComparison.OrdinalIgnoreCase))
                    return null;
                saved = (bool)((dynamic)document).Saved;
            }
            catch (COMException) { return null; }
            catch (InvalidComObjectException) { return null; }
            catch (InvalidOperationException) { return null; }

            string snapshot = null;
            if (!saved)
            {
                if (!allowHeavyUnsaved)
                {
                    var probe = WordDocuments.ProbeLiveDiff(document, path);
                    if (!probe.Available || probe.HeavyForAutoXml)
                        return null;
                }
                snapshot = AddInContext.TryCaptureUnsavedSnapshot(document);
            }
            var summary = await Task.Run(() =>
            {
                try
                {
                    return ServiceClient.Connect().DiffSummary(path, null, snapshot);
                }
                finally
                {
                    if (!String.IsNullOrEmpty(snapshot))
                        AddInContext.DiscardReviewOutput(snapshot);
                }
            });
            if (summary != null && summary.Blocks != null && summary.Blocks.Length > 0)
            {
                try
                {
                    if (String.Equals(WordDocuments.LocalPath(document), path, StringComparison.OrdinalIgnoreCase))
                        DiffNavigation.EnrichBlockPages(word, document, summary.Blocks);
                }
                catch (COMException) { }
                catch (InvalidComObjectException) { }
                catch (InvalidOperationException) { }
            }
            return summary;
        }
    }
}
