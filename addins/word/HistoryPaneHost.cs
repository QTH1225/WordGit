using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace WordGit
{
    internal static class PanePrefetch
    {
        internal static readonly TimeSpan Ttl = TimeSpan.FromSeconds(4);
        internal const int Capacity = 8;

        // Called under the cache lock. A cancelled document switch may leave a result unconsumed.
        internal static void MakeRoom<T>(Dictionary<string, T> cache, DateTime now, Func<T, DateTime> started)
        {
            var stale = cache.OrderByDescending(pair => started(pair.Value))
                .Where((pair, index) => index >= Capacity - 1 || now - started(pair.Value) >= Ttl)
                .Select(pair => pair.Key).ToArray();
            foreach (var key in stale) cache.Remove(key);
        }
    }

    // The history pane of each Word window: loads what it shows from the kernel and runs the
    // actions its buttons send back through the workflows.
    internal sealed class HistoryPaneHost
    {
        private sealed class PrefetchedKernelBundle
        {
            public string Path;
            public bool SavedAtFetch;
            public DocumentStatus Status;
            public WorkingCopy WorkingCopy;
            public DiffSummary InitialDiff;
            public DateTime FetchedUtc;
        }

        private sealed class PrefetchSlot
        {
            public Task<PrefetchedKernelBundle> Task;
            public DateTime StartedUtc;
            public bool Saved;
        }

        private static readonly object PrefetchGate = new object();
        private static readonly Dictionary<string, PrefetchSlot> Prefetches =
            new Dictionary<string, PrefetchSlot>(StringComparer.OrdinalIgnoreCase);

        private readonly AddInContext context;
        private readonly VersionWorkflow versions;
        private readonly RemoteWorkflow remotes;

        internal HistoryPaneHost(AddInContext context, VersionWorkflow versions, RemoteWorkflow remotes)
        {
            this.context = context;
            this.versions = versions;
            this.remotes = remotes;
        }

        private static string NormalizePrefetchKey(string path)
        {
            if (String.IsNullOrEmpty(path) || path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return null;
            try { return Path.IsPathRooted(path) ? Path.GetFullPath(path) : null; }
            catch (Exception) { return null; }
        }

        internal static Task BeginPrefetch(string path, bool saved = true)
        {
            return GetOrStartPrefetch(path, saved, false);
        }

        private static Task<PrefetchedKernelBundle> GetOrStartPrefetch(string path, bool saved, bool forceFresh)
        {
            var key = NormalizePrefetchKey(path);
            if (key == null) return null;
            var now = DateTime.UtcNow;
            lock (PrefetchGate)
            {
                PrefetchSlot existing;
                if (!forceFresh && Prefetches.TryGetValue(key, out existing) && existing != null &&
                    existing.Saved == saved && (now - existing.StartedUtc) < PanePrefetch.Ttl &&
                    !existing.Task.IsFaulted && !existing.Task.IsCanceled)
                {
                    return existing.Task;
                }
                PanePrefetch.MakeRoom(Prefetches, now, slot => slot.StartedUtc);
                var task = Task.Run(() => FetchKernelBundle(key, saved));
                Prefetches[key] = new PrefetchSlot { Task = task, StartedUtc = now, Saved = saved };
                return task;
            }
        }

        private static Task<PrefetchedKernelBundle> TryPeekPrefetch(string path, bool saved)
        {
            var key = NormalizePrefetchKey(path);
            if (key == null) return null;
            lock (PrefetchGate)
            {
                PrefetchSlot existing;
                if (Prefetches.TryGetValue(key, out existing) && existing != null &&
                    existing.Saved == saved && (DateTime.UtcNow - existing.StartedUtc) < PanePrefetch.Ttl &&
                    !existing.Task.IsFaulted && !existing.Task.IsCanceled)
                {
                    return existing.Task;
                }
                return null;
            }
        }

        internal static void InvalidatePrefetch(string path)
        {
            var key = NormalizePrefetchKey(path);
            if (key == null) return;
            lock (PrefetchGate) Prefetches.Remove(key);
        }

        private static PrefetchedKernelBundle FetchKernelBundle(string path, bool saved)
        {
            long fileSize = -1;
            var lastWrite = DateTime.MinValue;
            var creation = DateTime.MinValue;
            try
            {
                var info = new FileInfo(path);
                if (info.Exists)
                {
                    fileSize = info.Length;
                    lastWrite = info.LastWriteTimeUtc;
                    creation = info.CreationTimeUtc;
                }
            }
            catch (Exception) { }

            Task<DiffSummary> diffTask = null;
            if (saved && !AppPaths.IsSessionFile(path))
            {
                diffTask = Task.Run(() =>
                {
                    for (var attempt = 0; attempt < 2; attempt++)
                    {
                        try
                        {
                            var diff = ServiceClient.Connect().DiffSummary(path, null, null);
                            if (diff != null) return diff;
                        }
                        catch (Exception) { }
                        if (attempt == 0) System.Threading.Thread.Sleep(55);
                    }
                    return null;
                });
            }

            var client = ServiceClient.Connect();
            var status = client.Status(path);
            var workingCopy = new WorkingCopy(path, unsaved => client.WorkingState(path, unsaved));
            if (fileSize >= 0 && status.Working != null)
                workingCopy.Seed(status.Working, fileSize, lastWrite, creation);

            DiffSummary initialDiff = null;
            if (diffTask != null && status.Review == null)
            {
                try { initialDiff = diffTask.GetAwaiter().GetResult(); }
                catch (Exception) { initialDiff = null; }
            }

            return new PrefetchedKernelBundle
            {
                Path = path,
                SavedAtFetch = saved,
                Status = status,
                WorkingCopy = workingCopy,
                InitialDiff = initialDiff,
                FetchedUtc = DateTime.UtcNow
            };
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
                            using (var transition = WorkspaceWindows.CaptureSmoothTransition(handle))
                            {
                                context.Panes.HideHistory(handle);
                                if (context.Workspace != null) context.Workspace.CaptureHistoryWidth();
                                transition.Complete(75, 175);
                            }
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
            var document = Word.Current();
            object activeWindow = null;
            try
            {
                activeWindow = (object)context.App.ActiveWindow;
                if (activeWindow == null) return;
                var handle = (int)((dynamic)activeWindow).Hwnd;
                string localPath = null;
                var saved = true;
                try
                {
                    localPath = WordDocuments.LocalPath(document);
                    saved = (bool)((dynamic)document).Saved;
                }
                catch (Exception) { }

                if (!String.IsNullOrEmpty(localPath) && context.Panes != null && !context.Panes.VisibleHistoryWidth(handle).HasValue)
                {
                    var prefetch = BeginPrefetch(localPath, saved);
                    if (prefetch != null && !prefetch.IsCompleted)
                    {
                        var pending = ShowActiveAfterPrefetchAsync(handle, localPath, prefetch);
                        return;
                    }
                }
                ShowWithTransition(activeWindow, handle);
                if (context.Workspace != null) context.Workspace.CaptureHistoryWidth();
            }
            finally { WordDocuments.Release(activeWindow); }
        }

        private void ShowWithTransition(object window, int handle)
        {
            var panes = context.Panes;
            var wasHidden = panes != null && !panes.VisibleHistoryWidth(handle).HasValue;
            if (!wasHidden)
            {
                Show(window);
                return;
            }
            using (var transition = WorkspaceWindows.CaptureSmoothTransition(handle))
            {
                Show(window);
                transition.Complete(130, 195, () =>
                {
                    if (context.Panes != null) context.Panes.FlushPaint(handle);
                });
            }
        }

        private async Task ShowActiveAfterPrefetchAsync(int expectedHwnd, string expectedPath, Task prefetch)
        {
            try
            {
                await Task.WhenAny(prefetch, Task.Delay(160));
                if (context.App == null || context.Panes == null || (int)context.App.Windows.Count == 0) return;
                object activeWindow = null;
                object activeDoc = null;
                try
                {
                    activeWindow = (object)context.App.ActiveWindow;
                    if (activeWindow == null || (int)((dynamic)activeWindow).Hwnd != expectedHwnd) return;
                    activeDoc = ((dynamic)activeWindow).Document;
                    string nowPath;
                    try { nowPath = WordDocuments.LocalPath(activeDoc); }
                    catch (Exception) { return; }
                    if (!String.Equals(nowPath, expectedPath, StringComparison.OrdinalIgnoreCase)) return;
                    ShowWithTransition(activeWindow, expectedHwnd);
                    if (context.Workspace != null) context.Workspace.CaptureHistoryWidth();
                }
                finally
                {
                    WordDocuments.Release(activeDoc);
                    WordDocuments.Release(activeWindow);
                }
            }
            catch (Exception error)
            {
                AppPaths.LogError("show active history pane: " + error);
            }
        }

        internal void Show(object window, int? width = null) { Show(window, width, false, false); }

        internal void Show(object window, int? width, bool allowUnsaved, bool deferReveal = false)
        {
            var handle = (int)((dynamic)window).Hwnd;
            object paneDocument = ((dynamic)window).Document;
            string panePath;
            var isLocalSavedDoc = false;
            var docSaved = true;
            var docReadOnly = false;
            var keepDocumentAlive = false;
            HistoryPaneData preloaded = null;
            try
            {
                try
                {
                    panePath = WordDocuments.LocalPath(paneDocument);
                    isLocalSavedDoc = true;
                }
                catch (InvalidOperationException)
                {
                    if (!width.HasValue && !allowUnsaved) throw;
                    // Keep the shared pane open and let it explain why this document has no history.
                    panePath = (string)((dynamic)paneDocument).FullName;
                }

                if (isLocalSavedDoc)
                {
                    try { docSaved = (bool)((dynamic)paneDocument).Saved; }
                    catch (Exception) { docSaved = true; }
                    try { docReadOnly = (bool)((dynamic)paneDocument).ReadOnly; }
                    catch (Exception) { docReadOnly = false; }

                    var prefetch = TryPeekPrefetch(panePath, docSaved);
                    if (prefetch != null)
                    {
                        if (!prefetch.IsCompleted && !deferReveal)
                        {
                            try { prefetch.Wait(40); }
                            catch (Exception) { }
                        }
                        if (prefetch.Status == TaskStatus.RanToCompletion && prefetch.Result != null)
                        {
                            InvalidatePrefetch(panePath);
                            // Keep `paneDocument`'s RCW alive because BuildPaneDataFromBundle binds
                            // IsSaved / ProbeLiveDiff / LoadReviewItems / LoadWorkingDiffAsync to it.
                            keepDocumentAlive = true;
                            preloaded = AttachWindowCallbacks(
                                BuildPaneDataFromBundle(paneDocument, Word, docReadOnly, docSaved, prefetch.Result),
                                handle);
                        }
                    }
                }
            }
            finally
            {
                if (!keepDocumentAlive)
                    WordDocuments.Release(paneDocument);
            }

            context.Panes.Show(window, panePath, async () =>
            {
                var doc = DocumentForWindow(handle);
                var data = await LoadPaneAsync(doc, Word);
                if (!String.Equals(WordDocuments.LocalPath(DocumentForWindow(handle)), data.DocumentPath, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException(UiText.PaneDocumentChangedGraph);
                return AttachWindowCallbacks(data, handle);
            },
                (shownPath, action, revision, other) => context.Guard(() => RunAction(handle, shownPath, action, revision, other)),
                width, preloaded, deferReveal);
        }

        private HistoryPaneData AttachWindowCallbacks(HistoryPaneData data, int handle)
        {
            if (data == null) return null;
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

        private static HistoryPaneData BuildPaneDataFromBundle(object document, WordDocuments word, bool readOnly, bool savedNow, PrefetchedKernelBundle bundle)
        {
            var path = bundle.Path;
            var status = bundle.Status;
            var review = status.Review;
            var workingCopy = bundle.WorkingCopy;
            var result = new HistoryPaneData
            {
                DocumentPath = path,
                HistoryPath = AddInContext.HistoryPath(path, review),
                Head = status.Head,
                InitialHistory = status.Commits,
                View = status.View,
                Working = status.Working,
                Load = name => ServiceClient.Connect().History(path, name),
                WorkingState = workingCopy.State,
                UnsavedState = workingCopy.Unsaved,
                Remote = status.Remote
            };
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
                if (!pendingMerge && savedNow && bundle.SavedAtFetch && bundle.InitialDiff != null)
                {
                    if (bundle.InitialDiff.Blocks != null && bundle.InitialDiff.Blocks.Length > 0)
                    {
                        try { DiffNavigation.EnrichBlockPages(word, document, bundle.InitialDiff.Blocks); }
                        catch (Exception) { }
                    }
                    result.InitialWorkingDiff = bundle.InitialDiff;
                    try { result.InitialWorkingDiffProbe = WordDocuments.ProbeLiveDiff(document, path); }
                    catch (Exception) { }
                }
            }
            return result;
        }

        private static async Task<HistoryPaneData> LoadPaneAsync(object document, WordDocuments word)
        {
            // Capture Word COM values on its UI thread; discovery, the service round trip,
            // history read, and saved-doc initial diff summary run concurrently in the worker.
            var path = WordDocuments.LocalPath(document);
            var readOnly = (bool)((dynamic)document).ReadOnly;
            var saved = true;
            try { saved = (bool)((dynamic)document).Saved; }
            catch (Exception) { }
            var prefetch = TryPeekPrefetch(path, saved);
            var bundle = prefetch != null
                ? await prefetch
                : await Task.Run(() => FetchKernelBundle(path, saved));
            InvalidatePrefetch(path);
            var savedNow = saved;
            try { savedNow = (bool)((dynamic)document).Saved; }
            catch (Exception) { }
            return BuildPaneDataFromBundle(document, word, readOnly, savedNow, bundle);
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
