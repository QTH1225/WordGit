using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WordGit
{
    // Pure tab/history state machine: preserves open order separately from most-recently-closed
    // (MRU) history so reopening appends cleanly and closing moves the file to the top of history.
    internal sealed class WorkspaceTabTracker
    {
        private readonly List<string> openOrder = new List<string>();
        private readonly Dictionary<string, WorkspaceOpenDoc> openMeta =
            new Dictionary<string, WorkspaceOpenDoc>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> lockedTabs = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> history = new List<string>();
        private readonly Func<string[]> loadHistory;
        private readonly Action<IEnumerable<string>> saveHistory;
        private readonly int maxHistory;
        private readonly Func<int> displayLimit;
        private readonly Func<string, bool> historyFilter;
        private bool loaded;

        internal WorkspaceTabTracker(Func<string[]> loadHistory, Action<IEnumerable<string>> saveHistory,
            int maxHistory = WorkspacePreferences.MaxHistory, Func<int> displayLimit = null,
            Func<string, bool> historyFilter = null)
        {
            this.loadHistory = loadHistory;
            this.saveHistory = saveHistory;
            this.maxHistory = maxHistory;
            this.displayLimit = displayLimit;
            this.historyFilter = historyFilter;
        }

        internal static bool IsWorkspaceDocument(string path)
        {
            return !String.IsNullOrEmpty(path);
        }

        internal static bool CanReopen(string path)
        {
            if (String.IsNullOrEmpty(path) || WorkspaceOpenDoc.IsProtectedKey(path)) return false;
            var rooted = path.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || Path.IsPathRooted(path);
            if (!rooted || AppPaths.IsSessionFile(path)) return false;
            if (path.EndsWith(".wordgit", StringComparison.OrdinalIgnoreCase) ||
                path.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                return false;
            var fileName = Path.GetFileName(path);
            if (String.IsNullOrEmpty(fileName) || fileName.StartsWith("~$", StringComparison.Ordinal))
                return false;
            return true;
        }

        private bool CanRecordHistory(string path)
        {
            return CanReopen(path) && (historyFilter == null || historyFilter(path));
        }

        internal bool IsLocked(string key)
        {
            return !String.IsNullOrEmpty(key) && lockedTabs.Contains(key);
        }

        internal bool ToggleLock(string key)
        {
            if (String.IsNullOrEmpty(key)) return false;
            if (lockedTabs.Contains(key))
            {
                lockedTabs.Remove(key);
                return false;
            }
            lockedTabs.Add(key);
            return true;
        }

        internal bool MoveOpenTab(string key, int targetIndex)
        {
            if (String.IsNullOrEmpty(key) || openOrder.Count < 2) return false;
            var from = openOrder.FindIndex(candidate => String.Equals(candidate, key, StringComparison.OrdinalIgnoreCase));
            if (from < 0) return false;
            var clamped = Math.Max(0, Math.Min(openOrder.Count - 1, targetIndex));
            if (from == clamped) return false;
            var moved = openOrder[from];
            openOrder.RemoveAt(from);
            openOrder.Insert(clamped, moved);
            return true;
        }

        internal void ReplaceOpenKey(string oldKey, string newKey)
        {
            if (String.IsNullOrEmpty(oldKey) || String.IsNullOrEmpty(newKey)) return;
            for (var i = 0; i < openOrder.Count; i++)
            {
                if (String.Equals(openOrder[i], oldKey, StringComparison.OrdinalIgnoreCase))
                    openOrder[i] = newKey;
            }
            openMeta.Remove(oldKey);
            if (lockedTabs.Remove(oldKey)) lockedTabs.Add(newKey);
            EnsureLoaded();
            if (history.RemoveAll(existing => String.Equals(existing, newKey, StringComparison.OrdinalIgnoreCase)) > 0)
                Persist();
        }

        private void EnsureLoaded()
        {
            if (loaded) return;
            loaded = true;
            if (loadHistory == null) return;
            var cleaned = false;
            var raw = loadHistory() ?? new string[0];
            foreach (var item in raw)
            {
                if (CanRecordHistory(item) && !history.Contains(item, StringComparer.OrdinalIgnoreCase))
                {
                    history.Add(item);
                    if (history.Count >= maxHistory) break;
                }
                else
                {
                    cleaned = true;
                }
            }
            if (cleaned && saveHistory != null) saveHistory(history);
        }

        private void Persist()
        {
            if (history.Count > maxHistory)
                history.RemoveRange(maxHistory, history.Count - maxHistory);
            if (saveHistory != null) saveHistory(history);
        }

        internal void RecordOpened(string path)
        {
            if (!IsWorkspaceDocument(path)) return;
            if (!openOrder.Contains(path, StringComparer.OrdinalIgnoreCase))
                openOrder.Add(path);
            var raw = WorkspaceOpenDoc.UnwrapProtectedPath(path);
            EnsureLoaded();
            if (history.RemoveAll(existing =>
                String.Equals(existing, path, StringComparison.OrdinalIgnoreCase) ||
                String.Equals(existing, raw, StringComparison.OrdinalIgnoreCase)) > 0)
                Persist();
        }

        internal void RecordClosed(string path)
        {
            WorkspaceOpenDoc meta;
            openMeta.TryGetValue(path ?? "", out meta);
            openMeta.Remove(path ?? "");
            lockedTabs.Remove(path ?? "");
            openOrder.RemoveAll(candidate => String.Equals(candidate, path, StringComparison.OrdinalIgnoreCase));
            if (meta != null && meta.EphemeralSession) return;
            var historyPath = meta != null && !String.IsNullOrEmpty(meta.FullPath)
                ? meta.FullPath
                : WorkspaceOpenDoc.UnwrapProtectedPath(path);
            if (!CanRecordHistory(historyPath)) return;
            EnsureLoaded();
            history.RemoveAll(existing => String.Equals(existing, historyPath, StringComparison.OrdinalIgnoreCase));
            history.Insert(0, historyPath);
            Persist();
        }

        internal void RemoveHistory(string path)
        {
            EnsureLoaded();
            if (history.RemoveAll(existing => String.Equals(existing, path, StringComparison.OrdinalIgnoreCase)) > 0)
                Persist();
        }

        internal void ClearHistory()
        {
            EnsureLoaded();
            if (history.Count == 0) return;
            history.Clear();
            Persist();
        }

        internal string NextOpenAfterClosing(IEnumerable<string> openFiles, string closingPath)
        {
            var open = new HashSet<string>(openFiles, StringComparer.OrdinalIgnoreCase);
            var ordered = openOrder.Where(candidate => open.Contains(candidate)).ToList();
            foreach (var candidate in open)
                if (!ordered.Contains(candidate, StringComparer.OrdinalIgnoreCase)) ordered.Add(candidate);
            var index = ordered.FindIndex(candidate => String.Equals(candidate, closingPath, StringComparison.OrdinalIgnoreCase));
            if (index >= 0)
            {
                if (index + 1 < ordered.Count) return ordered[index + 1];
                if (index - 1 >= 0) return ordered[index - 1];
            }
            return ordered.FirstOrDefault(candidate => !String.Equals(candidate, closingPath, StringComparison.OrdinalIgnoreCase));
        }

        internal WorkspaceTab[] Sync(IEnumerable<string> openFiles, string activeFile)
        {
            var docs = (openFiles ?? Enumerable.Empty<string>())
                .Where(IsWorkspaceDocument)
                .Select(WorkspaceOpenDoc.FromPath)
                .Where(doc => doc != null);
            return Sync(docs, activeFile);
        }

        internal WorkspaceTab[] Sync(IEnumerable<WorkspaceOpenDoc> openDocs, string activeFile)
        {
            EnsureLoaded();
            var docList = new List<WorkspaceOpenDoc>();
            var open = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var openFullPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (openDocs != null)
            {
                foreach (var doc in openDocs)
                {
                    if (doc == null || !IsWorkspaceDocument(doc.Key) || !open.Add(doc.Key)) continue;
                    docList.Add(doc);
                    if (!String.IsNullOrEmpty(doc.FullPath)) openFullPaths.Add(doc.FullPath);
                }
            }
            if (openOrder.Count == 0 && IsWorkspaceDocument(activeFile) && open.Contains(activeFile))
                openOrder.Add(activeFile);

            var historyChanged = false;
            for (var index = openOrder.Count - 1; index >= 0; index--)
            {
                var previous = openOrder[index];
                if (open.Contains(previous)) continue;
                openOrder.RemoveAt(index);
                lockedTabs.Remove(previous);
                WorkspaceOpenDoc previousMeta;
                openMeta.TryGetValue(previous, out previousMeta);
                openMeta.Remove(previous);
                if (previousMeta != null && previousMeta.EphemeralSession) continue;
                var candidate = previousMeta != null && !String.IsNullOrEmpty(previousMeta.FullPath)
                    ? previousMeta.FullPath
                    : WorkspaceOpenDoc.UnwrapProtectedPath(previous);
                if (CanRecordHistory(candidate))
                {
                    history.RemoveAll(existing => String.Equals(existing, candidate, StringComparison.OrdinalIgnoreCase));
                    history.Insert(0, candidate);
                    historyChanged = true;
                }
            }
            foreach (var doc in docList)
            {
                openMeta[doc.Key] = doc;
                if (!openOrder.Contains(doc.Key, StringComparer.OrdinalIgnoreCase))
                    openOrder.Add(doc.Key);
                if (history.RemoveAll(existing =>
                    String.Equals(existing, doc.Key, StringComparison.OrdinalIgnoreCase) ||
                    (!String.IsNullOrEmpty(doc.FullPath) && String.Equals(existing, doc.FullPath, StringComparison.OrdinalIgnoreCase))) > 0)
                    historyChanged = true;
            }
            if (history.RemoveAll(existing => !CanRecordHistory(existing)) > 0)
                historyChanged = true;
            if (historyChanged) Persist();

            var tabs = new List<WorkspaceTab>();
            foreach (var key in openOrder)
            {
                WorkspaceOpenDoc doc;
                if (!openMeta.TryGetValue(key, out doc) || doc == null)
                    doc = WorkspaceOpenDoc.FromPath(key);
                tabs.Add(new WorkspaceTab(doc, IsLocked(key)));
            }
            var limit = displayLimit == null ? maxHistory : Math.Max(0, Math.Min(maxHistory, displayLimit()));
            var closed = limit == 0
                ? new List<string>()
                : history.Where(path => CanRecordHistory(path) && !open.Contains(path) && !openFullPaths.Contains(path))
                    .Take(limit).ToList();
            if (closed.Count > 0)
            {
                tabs.Add(WorkspaceTab.Section(UiText.WorkspaceRecent));
                foreach (var path in closed)
                    tabs.Add(new WorkspaceTab(path, false));
            }
            return tabs.ToArray();
        }
    }

    // Owns the left "项目管理" pane lifecycle, single-window tab switching, close interception,
    // and synchronization with the right history pane and project overview dialog.
    internal sealed class WorkspaceController
    {
        // Word's ApplicationEvents3 connection point avoids requiring an Office PIA at build time.
        private static readonly Guid WordEvents = new Guid("00020A00-0000-0000-C000-000000000046");
        private const int DocumentOpen = 4;
        private const int NewDocumentDispId = 9;
        private const int WindowActivateDispId = 10;
        private static readonly string[] WordExtensions = { ".docx", ".doc", ".docm", ".rtf", ".odt" };
        private static readonly string[] ReferenceExtensions = { ".xlsx", ".xls", ".pptx", ".ppt", ".pdf", ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".txt", ".md", ".csv" };

        private sealed class FolderPrefetchSlot
        {
            public Task<WorkspaceListing> Task;
            public DateTime StartedUtc;
        }

        private static readonly object FolderPrefetchGate = new object();
        private static readonly Dictionary<string, FolderPrefetchSlot> FolderPrefetches =
            new Dictionary<string, FolderPrefetchSlot>(StringComparer.OrdinalIgnoreCase);

        internal static Task BeginPrefetchFolder(string folder)
        {
            if (String.IsNullOrEmpty(folder) || folder.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return null;
            string key;
            try { key = Path.IsPathRooted(folder) ? Path.GetFullPath(folder) : null; }
            catch (Exception) { return null; }
            if (key == null) return null;
            var now = DateTime.UtcNow;
            lock (FolderPrefetchGate)
            {
                FolderPrefetchSlot existing;
                if (FolderPrefetches.TryGetValue(key, out existing) && existing != null &&
                    (now - existing.StartedUtc) < PanePrefetch.Ttl &&
                    !existing.Task.IsFaulted && !existing.Task.IsCanceled)
                {
                    return existing.Task;
                }
                PanePrefetch.MakeRoom(FolderPrefetches, now, slot => slot.StartedUtc);
                var task = Task.Run(() => ReadListing(key));
                FolderPrefetches[key] = new FolderPrefetchSlot { Task = task, StartedUtc = now };
                return task;
            }
        }

        private static WorkspaceListing TryConsumePrefetchedFolder(string folder, int waitMs)
        {
            if (String.IsNullOrEmpty(folder) || folder.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                return null;
            string key;
            try { key = Path.IsPathRooted(folder) ? Path.GetFullPath(folder) : null; }
            catch (Exception) { return null; }
            if (key == null) return null;
            Task<WorkspaceListing> task = null;
            lock (FolderPrefetchGate)
            {
                FolderPrefetchSlot existing;
                if (FolderPrefetches.TryGetValue(key, out existing) && existing != null &&
                    (DateTime.UtcNow - existing.StartedUtc) < PanePrefetch.Ttl &&
                    !existing.Task.IsFaulted && !existing.Task.IsCanceled)
                {
                    task = existing.Task;
                }
            }
            if (task == null) return null;
            if (!task.IsCompleted && waitMs > 0)
            {
                try { task.Wait(waitMs); }
                catch (Exception) { }
            }
            if (task.Status != TaskStatus.RanToCompletion) return null;
            lock (FolderPrefetchGate) FolderPrefetches.Remove(key);
            return task.Result;
        }

        private readonly dynamic application;
        private readonly WordDocuments word;
        private readonly Func<TaskPanes> panesProvider;
        private readonly OperationTracker operations;
        private readonly Action<Action> guard;
        private readonly Action<object, int?> showHistory;
        private readonly Action<string, bool> showProjectForFolder;
        private readonly WorkspaceWindows windows = new WorkspaceWindows();
        private readonly WorkspaceTabTracker tabTracker = new WorkspaceTabTracker(
            WorkspacePreferences.LoadHistory, WorkspacePreferences.SaveHistory,
            WorkspacePreferences.MaxHistory, SharedSettings.ReadRecentClosedLimit,
            IsReopenableHistoryFile);

        private string workspaceFolder;
        private int workspaceWindow;
        private bool sidebarWanted;
        private bool folderManuallyPinned;
        private string lastObservedActivePath;
        private bool workspaceSwitching;
        private bool workspaceClosePending;
        private bool closingWorkspaceDocument;
        private WorkspaceCloseTrigger closeTrigger;
        private WorkspacePlacement placement;
        private int? historyWidth;
        private Dictionary<string, WorkspaceListing> entries = new Dictionary<string, WorkspaceListing>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> expandedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private System.Windows.Forms.Timer followTimer;
        private bool followQueued;
        private int suppressExternalEvents;
        private Action<object> documentOpened;
        private Action<object> newDocumentCreated;
        private Action<object, object> windowActivated;

        internal WorkspaceController(object application, WordDocuments word, Func<TaskPanes> panesProvider,
            OperationTracker operations, Action<Action> guard, Action<object, int?> showHistory,
            Action<string, bool> showProjectForFolder)
        {
            this.application = application;
            this.word = word;
            this.panesProvider = panesProvider;
            this.operations = operations;
            this.guard = guard;
            this.showHistory = showHistory;
            this.showProjectForFolder = showProjectForFolder;
        }

        private TaskPanes Panes { get { return panesProvider(); } }

        internal string CurrentFolder { get { return workspaceFolder; } }

        internal bool IsFolderManuallyPinned { get { return folderManuallyPinned; } }

        internal bool IsVisible
        {
            get
            {
                var panes = Panes;
                return workspaceWindow != 0 && panes != null && WorkspaceWindows.IsAlive(workspaceWindow) && panes.IsWorkspaceOpen(workspaceWindow);
            }
        }

        internal bool IsTopTabsVisible
        {
            get
            {
                var panes = Panes;
                return workspaceWindow != 0 && panes != null && WorkspaceWindows.IsAlive(workspaceWindow) && panes.IsTopTabsOpen(workspaceWindow);
            }
        }

        internal bool IsTabConsolidationActive
        {
            get
            {
                var panes = Panes;
                return workspaceWindow != 0 && panes != null && WorkspaceWindows.IsAlive(workspaceWindow) && panes.AnyTabSurfaceVisible(workspaceWindow);
            }
        }

        internal void ReloadAfterLanguageChange(string folder)
        {
            workspaceWindow = 0;
            Show(folder ?? workspaceFolder ?? InitialWorkspace());
        }

        internal void ShowTopTabsOnly(bool deferReveal = false)
        {
            var panes = Panes;
            if (panes == null || application == null || (int)application.Windows.Count == 0) return;
            sidebarWanted = false;
            object editor = application.ActiveWindow;
            try
            {
                var target = ResolveAutoFollowWorkspace(ActiveTabKey(), workspaceFolder, folderManuallyPinned) ?? workspaceFolder ?? InitialWorkspace();
                Bind(target, editor, null, false, deferReveal);
                historyWidth = panes.VisibleHistoryWidth(workspaceWindow);
                UpdateWindows(false, deferReveal);
            }
            finally { WordDocuments.Release(editor); }
        }

        internal void ApplyPaneSettings()
        {
            var panes = Panes;
            if (panes == null || application == null || (int)application.Windows.Count == 0) return;
            var topMode = SharedSettings.ReadTabsPosition() == "top";
            var sidebarOpen = IsVisible;
            if (topMode)
            {
                if (sidebarOpen)
                    Show(workspaceFolder ?? InitialWorkspace());
                else
                    ShowTopTabsOnly();
            }
            else
            {
                panes.HideTopTabs();
                if (!sidebarOpen && workspaceWindow != 0)
                    Stop();
            }
        }

        internal void Attach()
        {
            if (word == null) return;
            closeTrigger = new WorkspaceCloseTrigger(QueueWindowClose);
            followTimer = new System.Windows.Forms.Timer { Interval = 120 };
            followTimer.Tick += Follow;
            documentOpened = OnExternalDocumentArrived;
            newDocumentCreated = OnExternalDocumentArrived;
            windowActivated = OnExternalWindowActivated;
            if (application != null && Marshal.IsComObject((object)application))
            {
                try { ComEventsHelper.Combine((object)application, WordEvents, DocumentOpen, documentOpened); }
                catch (COMException error) { AppPaths.LogError("subscribe workspace open: " + error); documentOpened = null; }
                try { ComEventsHelper.Combine((object)application, WordEvents, NewDocumentDispId, newDocumentCreated); }
                catch (COMException error) { AppPaths.LogError("subscribe workspace new doc: " + error); newDocumentCreated = null; }
                try { ComEventsHelper.Combine((object)application, WordEvents, WindowActivateDispId, windowActivated); }
                catch (COMException error) { AppPaths.LogError("subscribe workspace activate: " + error); windowActivated = null; }
            }
            else
            {
                documentOpened = null;
                newDocumentCreated = null;
                windowActivated = null;
            }
        }

        private void OnExternalDocumentArrived(object document)
        {
            var panes = Panes;
            if (workspaceWindow == 0 || panes == null) return;
            try
            {
                if (!panes.AnyTabSurfaceVisible(workspaceWindow)) return;
                if (suppressExternalEvents == 0 && operations.Count == 0)
                    tabTracker.RecordOpened(DocumentTabKey(document));
                if (suppressExternalEvents == 0 &&
                    (workspaceSwitching || closingWorkspaceDocument || operations.Count != 0 || UiThread.IsModalDialogOpen())) return;
                object targetWindow = null;
                try
                {
                    targetWindow = DocumentWindow(document);
                    if (targetWindow == null) return;
                    var nextHwnd = (int)((dynamic)targetWindow).Hwnd;
                    if (nextHwnd != 0 && nextHwnd != workspaceWindow && !windows.IsHiddenByWorkspace(nextHwnd) && !windows.IsDetached(nextHwnd))
                    {
                        windows.DisableTransitionsPendingSwitch(workspaceWindow, nextHwnd);
                        windows.CloakPendingSwitch(nextHwnd);
                    }
                }
                finally { WordDocuments.Release(targetWindow); }
            }
            catch (COMException error) { AppPaths.LogError("record workspace document: " + error); }
        }

        private void OnExternalWindowActivated(object document, object window)
        {
            if (suppressExternalEvents > 0 || workspaceSwitching || closingWorkspaceDocument || operations.Count != 0 || workspaceWindow == 0 || window == null || UiThread.IsModalDialogOpen())
                return;
            try
            {
                var panes = Panes;
                if (panes == null || !panes.AnyTabSurfaceVisible(workspaceWindow)) return;
                var nextHwnd = (int)((dynamic)window).Hwnd;
                if (nextHwnd == 0 || nextHwnd == workspaceWindow || windows.IsDetached(nextHwnd)) return;
                windows.DisableTransitionsPendingSwitch(workspaceWindow, nextHwnd);
                windows.CloakPendingSwitch(nextHwnd);
                QueueImmediateFollow();
            }
            catch (COMException) { }
        }

        private void QueueImmediateFollow()
        {
            if (followQueued) return;
            UiThread.EnsureContext();
            var context = SynchronizationContext.Current;
            if (context == null) return;
            followQueued = true;
            // Posted messages run ahead of WM_PAINT and WM_TIMER in Win32, allowing task panes and
            // placement to attach to a newly activated Word window before its first naked frame paints.
            context.Post(_ =>
            {
                followQueued = false;
                Follow(null, EventArgs.Empty);
            }, null);
        }

        internal void Detach()
        {
            Stop();
            if (documentOpened != null)
            {
                try { ComEventsHelper.Remove((object)application, WordEvents, DocumentOpen, documentOpened); }
                catch (COMException) { }
                documentOpened = null;
            }
            if (newDocumentCreated != null)
            {
                try { ComEventsHelper.Remove((object)application, WordEvents, NewDocumentDispId, newDocumentCreated); }
                catch (COMException) { }
                newDocumentCreated = null;
            }
            if (windowActivated != null)
            {
                try { ComEventsHelper.Remove((object)application, WordEvents, WindowActivateDispId, windowActivated); }
                catch (COMException) { }
                windowActivated = null;
            }
            if (followTimer != null) { followTimer.Dispose(); followTimer = null; }
        }

        internal void Stop()
        {
            if (followTimer != null) followTimer.Stop();
            if (closeTrigger != null) closeTrigger.Watch(0);
            windows.Restore((object)application);
            workspaceWindow = 0;
            sidebarWanted = false;
            folderManuallyPinned = false;
            lastObservedActivePath = null;
            placement = null;
            historyWidth = null;
        }

        internal void ShowDefault(bool deferReveal = false)
        {
            var target = ResolveAutoFollowWorkspace(ActiveTabKey(), workspaceFolder, folderManuallyPinned) ?? workspaceFolder ?? InitialWorkspace();
            ShowCore(target, false, true, deferReveal);
        }

        internal void ToggleDefault()
        {
            var panes = Panes;
            var activeHwnd = workspaceWindow;
            if (activeHwnd == 0 && application != null)
            {
                object activeWin = null;
                try
                {
                    if ((int)application.Windows.Count > 0)
                    {
                        activeWin = (object)application.ActiveWindow;
                        if (activeWin != null) activeHwnd = (int)((dynamic)activeWin).Hwnd;
                    }
                }
                catch (Exception) { }
                finally { WordDocuments.Release(activeWin); }
            }

            if (IsVisible && panes != null)
            {
                using (var transition = WorkspaceWindows.CaptureSmoothTransition(activeHwnd))
                {
                    if (SharedSettings.ReadTabsPosition() == "top")
                    {
                        sidebarWanted = false;
                        panes.HideWorkspace(workspaceWindow);
                    }
                    else
                    {
                        panes.HideWorkspaces();
                        Stop();
                    }
                    transition.Complete(75, 175);
                }
                return;
            }
            using (var transition = WorkspaceWindows.CaptureSmoothTransition(activeHwnd))
            {
                ShowDefault();
                var targetHwnd = workspaceWindow != 0 ? workspaceWindow : activeHwnd;
                transition.Complete(130, 195, () =>
                {
                    if (panes != null) panes.FlushPaint(targetHwnd);
                });
            }
        }

        internal void CaptureHistoryWidth()
        {
            var panes = Panes;
            if (panes != null && WorkspaceWindows.IsAlive(workspaceWindow))
                historyWidth = panes.VisibleHistoryWidth(workspaceWindow);
        }

        internal void RefreshTreeInPlace()
        {
            var panes = Panes;
            if (panes != null && WorkspaceWindows.IsAlive(workspaceWindow))
                panes.RefreshWorkspaceTree(workspaceWindow);
        }

        internal void RefreshTabsInPlace()
        {
            var panes = Panes;
            if (panes != null && WorkspaceWindows.IsAlive(workspaceWindow))
                panes.RefreshWorkspaceTabs(workspaceWindow);
        }

        private static bool IsReopenableHistoryFile(string path)
        {
            if (String.IsNullOrEmpty(path)) return false;
            if (path.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) return true;
            try { return File.Exists(path); }
            catch (Exception) { return false; }
        }

        internal void OpenDocumentInHost(string path, bool readOnly = false)
        {
            if (String.IsNullOrEmpty(path)) return;
            var panes = Panes;
            if (workspaceWindow != 0 && panes != null && panes.AnyTabSurfaceVisible(workspaceWindow))
                OpenFile(path, workspaceFolder, readOnly);
            else
                word.Open(path, readOnly);
        }

        // Adopts a document produced in-process (such as CompareDocuments saved into sessions/)
        // without closing and reopening it from disk, while keeping helper input documents out of
        // the tab strip and DWM-cloaking the incoming window during transition.
        internal void OpenProducedDocumentInHost(Func<object> produce)
        {
            if (produce == null) return;
            var panes = Panes;
            if (workspaceWindow == 0 || panes == null || !panes.AnyTabSurfaceVisible(workspaceWindow))
            {
                object plain = null;
                suppressExternalEvents++;
                try { plain = produce(); }
                finally { suppressExternalEvents--; }
                if (plain != null)
                {
                    try { word.EnsureVisibleAndActive(plain); }
                    finally { WordDocuments.Release(plain); }
                }
                return;
            }

            object produced = null;
            workspaceSwitching = true;
            suppressExternalEvents++;
            var switched = false;
            try
            {
                if (WorkspaceWindows.IsAlive(workspaceWindow))
                {
                    windows.DisableTransitionsPendingSwitch(workspaceWindow);
                    historyWidth = panes.VisibleHistoryWidth(workspaceWindow);
                    windows.HoldCurrentFrame(workspaceWindow, WorkspacePlacement.Capture(workspaceWindow));
                }
                produced = produce();
                if (produced == null) return;
                var resolvedKey = DocumentTabKey(produced);
                var targetFolder = ResolveAutoFollowWorkspace(resolvedKey, workspaceFolder, folderManuallyPinned);
                ActivateDocument(produced, resolvedKey, targetFolder);
                switched = true;
                windows.ReleaseCurrentFrameAfterPaint();
            }
            catch
            {
                windows.ReleaseCurrentFrame();
                throw;
            }
            finally
            {
                suppressExternalEvents--;
                windows.UncloakAll();
                if (!switched) windows.ReleaseCurrentFrame();
                WordDocuments.Release(produced);
                workspaceSwitching = false;
            }
        }

        internal static bool IsLocatableDocumentPath(string docPath)
        {
            var raw = WorkspaceOpenDoc.UnwrapProtectedPath(docPath);
            if (String.IsNullOrWhiteSpace(raw) || raw.Contains("://") || !Path.IsPathRooted(raw) || AppPaths.IsSessionFile(raw))
                return false;
            try { return !String.IsNullOrEmpty(Path.GetDirectoryName(raw)); }
            catch (ArgumentException) { return false; }
        }

        internal static bool IsPathInsideFolder(string candidatePath, string folderPath)
        {
            var rawCandidate = WorkspaceOpenDoc.UnwrapProtectedPath(candidatePath);
            if (String.IsNullOrWhiteSpace(rawCandidate) || String.IsNullOrWhiteSpace(folderPath)) return false;
            if (rawCandidate.Contains("://") || folderPath.Contains("://")) return false;
            try
            {
                if (!Path.IsPathRooted(rawCandidate) || !Path.IsPathRooted(folderPath)) return false;
                var fullCandidate = Path.GetFullPath(rawCandidate).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var fullFolder = Path.GetFullPath(folderPath).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (String.Equals(fullCandidate, fullFolder, StringComparison.OrdinalIgnoreCase)) return true;
                return fullCandidate.Length > fullFolder.Length &&
                    fullCandidate.StartsWith(fullFolder, StringComparison.OrdinalIgnoreCase) &&
                    (fullCandidate[fullFolder.Length] == Path.DirectorySeparatorChar ||
                     fullCandidate[fullFolder.Length] == Path.AltDirectorySeparatorChar);
            }
            catch (Exception) { return false; }
        }

        internal static string PreferredWorkspaceForDocument(string docPath, bool requireExistingDirectory = true)
        {
            if (!IsLocatableDocumentPath(docPath)) return null;
            var raw = WorkspaceOpenDoc.UnwrapProtectedPath(docPath);
            string dir;
            try { dir = Path.GetDirectoryName(raw); }
            catch (ArgumentException) { return null; }
            if (String.IsNullOrEmpty(dir)) return null;
            var exists = Directory.Exists(dir);
            if (requireExistingDirectory && !exists) return null;
            if (exists)
            {
                for (var folder = new DirectoryInfo(dir); folder != null; folder = folder.Parent)
                    if (File.Exists(Path.Combine(folder.FullName, ".wordgit"))) return folder.FullName;
            }
            return dir;
        }

        internal static string ResolveStartupWorkspace(string activeDocPath, string savedLastFolder)
        {
            var preferred = PreferredWorkspaceForDocument(activeDocPath);
            if (!String.IsNullOrEmpty(preferred)) return preferred;
            if (!String.IsNullOrEmpty(savedLastFolder) && Directory.Exists(savedLastFolder)) return savedLastFolder;
            return null;
        }

        internal static string ResolveAutoFollowWorkspace(string docPath, string currentRoot, bool manuallyPinned)
        {
            if (manuallyPinned) return currentRoot;
            var preferred = PreferredWorkspaceForDocument(docPath);
            if (String.IsNullOrEmpty(preferred)) return currentRoot;
            if (!String.IsNullOrEmpty(currentRoot) && Directory.Exists(currentRoot) && IsPathInsideFolder(docPath, currentRoot))
                return currentRoot;
            return preferred;
        }

        internal static string ResolveLocateWorkspace(string docPath, string currentRoot, bool wasManuallyPinned)
        {
            var preferred = PreferredWorkspaceForDocument(docPath);
            if (String.IsNullOrEmpty(preferred)) return null;
            if (!wasManuallyPinned && !String.IsNullOrEmpty(currentRoot) && Directory.Exists(currentRoot) && IsPathInsideFolder(docPath, currentRoot))
                return currentRoot;
            return preferred;
        }

        internal string CurrentDocumentFolder()
        {
            var path = SafeActiveFile();
            if (!IsLocatableDocumentPath(path)) return null;
            var folder = Path.GetDirectoryName(WorkspaceOpenDoc.UnwrapProtectedPath(path));
            return !String.IsNullOrEmpty(folder) && Directory.Exists(folder) ? folder : null;
        }

        private string InitialWorkspace()
        {
            return ResolveStartupWorkspace(ActiveTabKey(), WorkspacePreferences.LastFolder);
        }

        internal void SelectFolderManually(string folder)
        {
            folderManuallyPinned = true;
            Show(folder);
        }

        internal bool LocateActiveDocument()
        {
            var active = ActiveTabKey();
            var raw = WorkspaceOpenDoc.UnwrapProtectedPath(active);
            var targetRoot = ResolveLocateWorkspace(raw, workspaceFolder, folderManuallyPinned);
            if (String.IsNullOrEmpty(targetRoot)) return false;
            folderManuallyPinned = false;
            lastObservedActivePath = active;
            if (!IsVisible || !String.Equals(workspaceFolder, targetRoot, StringComparison.OrdinalIgnoreCase))
                Show(targetRoot);
            var panes = Panes;
            if (panes != null && WorkspaceWindows.IsAlive(workspaceWindow))
                panes.RevealWorkspaceFile(workspaceWindow, raw);
            return true;
        }

        private void Follow(object sender, EventArgs args)
        {
            if (suppressExternalEvents > 0 || workspaceSwitching) return;
            if (UiThread.IsModalDialogOpen())
            {
                windows.UncloakAll();
                return;
            }
            try
            {
                var panes = Panes;
                if (panes == null || workspaceWindow == 0 || (int)application.Windows.Count == 0 ||
                    !panes.AnyTabSurfaceVisible(workspaceWindow))
                {
                    Stop();
                    if (panes != null) { panes.HideWorkspaces(); panes.HideTopTabs(); }
                    return;
                }
                if (WorkspaceWindows.IsAlive(workspaceWindow))
                    sidebarWanted = panes.IsWorkspaceOpen(workspaceWindow);
                if (!String.IsNullOrEmpty(TryActiveProtectedViewKey())) return;
                int next;
                bool nextVisible;
                if (!TryActiveWindowHwnd(out next, out nextVisible)) return;
                if (windows.IsDetached(next)) return;
                if (next == workspaceWindow)
                {
                    if (nextVisible)
                    {
                        historyWidth = panes.VisibleHistoryWidth(next);
                        placement = WorkspacePlacement.Capture(next) ?? placement;
                    }
                    if (operations.Count == 0)
                    {
                        var currentKey = ActiveTabKey();
                        if (!String.IsNullOrEmpty(currentKey) &&
                            !String.Equals(currentKey, lastObservedActivePath, StringComparison.OrdinalIgnoreCase))
                        {
                            lastObservedActivePath = currentKey;
                            var sameWinFolder = ResolveAutoFollowWorkspace(currentKey, workspaceFolder, folderManuallyPinned);
                            if (!String.IsNullOrEmpty(sameWinFolder) &&
                                !String.Equals(sameWinFolder, workspaceFolder, StringComparison.OrdinalIgnoreCase))
                                ShowCore(sameWinFolder, false, sidebarWanted);
                        }
                    }
                    return;
                }
                var path = SafeActiveFile();
                if (operations.Count != 0 || !WorkspaceTabTracker.IsWorkspaceDocument(path)) return;
                if (!nextVisible && !windows.IsHiddenByWorkspace(next) && WorkspaceWindows.IsVisibleOnScreen(workspaceWindow))
                {
                    // Word has created the incoming document window and set ActiveWindow, but has not
                    // mapped it onto the screen yet (add-ins' DocumentOpen handlers are still running).
                    // Pre-suppress DWM animations and cloak the incoming window so its initial floating
                    // frame and TaskPane docking relayouts never appear on screen.
                    windows.DisableTransitionsPendingSwitch(workspaceWindow, next);
                    windows.CloakPendingSwitch(next);
                    return;
                }
                workspaceSwitching = true;
                var previousHwnd = workspaceWindow;
                var keepSidebar = sidebarWanted;
                try
                {
                    windows.DisableTransitionsPendingSwitch(previousHwnd, next);
                    windows.CloakPendingSwitch(next);
                    object activeWindow = null;
                    object activeDocument = null;
                    try
                    {
                        activeWindow = application.ActiveWindow;
                        if (activeWindow != null && (int)((dynamic)activeWindow).Hwnd == next)
                        {
                            try { activeDocument = ((dynamic)activeWindow).Document; }
                            catch (COMException) { }
                            EnsureDocumentWindowMounted(activeDocument, activeWindow, previousHwnd, next);
                        }
                    }
                    finally
                    {
                        WordDocuments.Release(activeDocument);
                        WordDocuments.Release(activeWindow);
                    }
                    var targetHistory = panes.VisibleHistoryWidth(next);
                    if (!historyWidth.HasValue && targetHistory.HasValue)
                        historyWidth = targetHistory;
                    if (placement != null) placement.Apply(next, true);
                    var followFolder = ResolveAutoFollowWorkspace(path, workspaceFolder, folderManuallyPinned);
                    lastObservedActivePath = path;
                    ShowCore(followFolder, true, keepSidebar);
                }
                finally
                {
                    windows.UncloakAll();
                    windows.CompleteSwitchTransitions(previousHwnd, next);
                    workspaceSwitching = false;
                }
            }
            catch (Exception error)
            {
                Stop();
                AppPaths.LogError("follow workspace: " + error);
            }
        }

        private bool TryActiveWindowHwnd(out int hwnd, out bool visible)
        {
            hwnd = 0;
            visible = false;
            object active = null;
            try
            {
                active = application.ActiveWindow;
                if (active == null) return false;
                hwnd = (int)((dynamic)active).Hwnd;
                if (hwnd == 0) return false;
                visible = (bool)((dynamic)active).Visible && WorkspaceWindows.IsVisibleOnScreen(hwnd);
                return true;
            }
            catch (COMException) { return false; }
            finally { WordDocuments.Release(active); }
        }

        private static string DocumentTabKey(object document)
        {
            if (document == null) return null;
            var full = (string)((dynamic)document).FullName;
            if (!String.IsNullOrEmpty(full)) return full;
            return (string)((dynamic)document).Name;
        }

        private string ActiveFile()
        {
            object document = application.ActiveDocument;
            try { return DocumentTabKey(document); }
            finally { WordDocuments.Release(document); }
        }

        private string SafeActiveFile()
        {
            try { return application != null && (int)application.Documents.Count > 0 ? ActiveFile() : null; }
            catch (COMException) { return null; }
        }

        private string ActiveTabKey()
        {
            var protectedKey = TryActiveProtectedViewKey();
            if (!String.IsNullOrEmpty(protectedKey)) return protectedKey;
            return SafeActiveFile();
        }

        private string TryActiveProtectedViewKey()
        {
            if (application == null) return null;
            object pvw = null;
            try
            {
                pvw = application.ActiveProtectedViewWindow;
                if (pvw == null) return null;
                string displayName;
                var fullPath = ProtectedViewSourceFullPath(pvw, out displayName);
                var target = String.IsNullOrEmpty(fullPath) ? displayName : fullPath;
                return String.IsNullOrEmpty(target) ? null : WorkspaceOpenDoc.ProtectedPrefix + target;
            }
            catch (Exception) { return null; }
            finally { WordDocuments.Release(pvw); }
        }

        private static string ProtectedViewSourceFullPath(object pvwObj, out string displayName)
        {
            dynamic pvw = pvwObj;
            var sourceName = "";
            var sourcePath = "";
            try { sourceName = (string)pvw.SourceName ?? ""; } catch (Exception) { }
            try { sourcePath = (string)pvw.SourcePath ?? ""; } catch (Exception) { }
            if (String.IsNullOrEmpty(sourceName))
            {
                try { sourceName = (string)pvw.Caption ?? "Protected"; }
                catch (Exception) { sourceName = "Protected"; }
            }
            displayName = sourceName;
            if (!String.IsNullOrEmpty(sourcePath))
            {
                if (sourcePath.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                    sourcePath.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    return sourcePath.TrimEnd('/') + "/" + sourceName;
                try { return Path.Combine(sourcePath, sourceName); }
                catch (ArgumentException) { return sourcePath + "\\" + sourceName; }
            }
            return "";
        }

        private bool IsCurrentWorkspaceWindow(object document)
        {
            if (document == null || !WorkspaceWindows.IsAlive(workspaceWindow)) return false;
            object window = null;
            try
            {
                window = DocumentWindow(document);
                return window != null && (int)((dynamic)window).Hwnd == workspaceWindow && (bool)((dynamic)window).Visible;
            }
            catch (COMException) { return false; }
            finally { WordDocuments.Release(window); }
        }

        private static object DocumentWindow(object document)
        {
            if (document == null) return null;
            try
            {
                object active = ((dynamic)document).ActiveWindow;
                if (active != null) return active;
            }
            catch (COMException) { }
            dynamic docWindows = null;
            try
            {
                docWindows = ((dynamic)document).Windows;
                return (int)docWindows.Count > 0 ? docWindows.Item(1) : null;
            }
            catch (COMException) { return null; }
            finally { WordDocuments.Release((object)docWindows); }
        }

        internal void Show(string folder, bool switching = false)
        {
            ShowCore(folder, switching, true, false);
        }

        private void ShowCore(string folder, bool switching, bool showSidebar, bool deferReveal = false)
        {
            var panes = Panes;
            if (panes == null || application.Windows.Count == 0)
                throw new InvalidOperationException(UiText.WorkspaceNeedWindow);
            sidebarWanted = showSidebar;
            object editor = application.ActiveWindow;
            try
            {
                Bind(folder, editor, null, showSidebar, deferReveal);
                if (switching) ApplyHistory(editor);
                else historyWidth = panes.VisibleHistoryWidth(workspaceWindow);
                UpdateWindows(switching, deferReveal);
            }
            finally { WordDocuments.Release(editor); }
        }

        private static WorkspaceListing ReadListing(string path)
        {
            return ServiceClient.Connect().WorkspaceList(path);
        }

        private void Bind(string folder, object editor, string incomingDocument, bool showSidebar, bool deferReveal = false)
        {
            var panes = Panes;
            if (!String.Equals(workspaceFolder, folder, StringComparison.OrdinalIgnoreCase))
            {
                expandedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                entries = new Dictionary<string, WorkspaceListing>(StringComparer.OrdinalIgnoreCase);
            }
            if (showSidebar && entries != null && !String.IsNullOrEmpty(folder) && !entries.ContainsKey(folder))
            {
                var prefetched = TryConsumePrefetchedFolder(folder, deferReveal ? 0 : 35);
                if (prefetched != null) entries[folder] = prefetched;
            }
            workspaceFolder = folder;
            lastObservedActivePath = incomingDocument ?? ActiveTabKey();
            if (!String.IsNullOrEmpty(folder)) WorkspacePreferences.LastFolder = folder;
            var host = new WorkspaceHost
            {
                ReadFolder = ReadListing,
                ReadTabs = () => tabTracker.Sync(EnumerateOpenDocuments(), ActiveTabKey()),
                ActiveFile = ActiveTabKey,
                OpenFile = (path, root) => guard(() => OpenFile(path, root)),
                NewDocument = () => guard(NewDocument),
                CloseFile = path => guard(() => CloseFile(path, true)),
                CloseOtherFiles = path => guard(() => CloseOtherFiles(path)),
                CloseAfterFiles = path => guard(() => CloseAfterFiles(path)),
                CloseAllFiles = () => guard(CloseAllFiles),
                ToggleLockTab = path => tabTracker.ToggleLock(path),
                ReorderTab = (path, index) => tabTracker.MoveOpenTab(path, index),
                DetachFile = path => guard(() => DetachFile(path)),
                ReattachFile = path => guard(() => ReattachFile(path)),
                SideBySideFile = path => guard(() => SideBySideFile(path)),
                SaveFile = path => guard(() => SaveFile(path)),
                SaveFileAs = path => guard(() => SaveFileAs(path)),
                EnableEditing = path => guard(() => EnableProtectedEditing(path)),
                RenameFile = path => guard(() => RenameFile(path)),
                CreateDocInFolder = targetDir =>
                {
                    string created = null;
                    guard(() => { created = CreateDocInFolder(targetDir); });
                    return created;
                },
                CreateFolderInFolder = targetDir =>
                {
                    string created = null;
                    guard(() => { created = CreateFolderInFolder(targetDir); });
                    return created;
                },
                DuplicateTreeFile = sourcePath =>
                {
                    string copied = null;
                    guard(() => { copied = DuplicateTreeFile(sourcePath); });
                    return copied;
                },
                RenameTreeItem = (itemPath, isDir) =>
                {
                    string renamed = null;
                    guard(() => { renamed = RenameTreeItem(itemPath, isDir); });
                    return renamed;
                },
                DeleteTreeItem = (itemPath, isDir) =>
                {
                    var deleted = false;
                    guard(() => { deleted = DeleteTreeItem(itemPath, isDir); });
                    return deleted;
                },
                RevealInExplorer = RevealInExplorer,
                RemoveHistory = tabTracker.RemoveHistory,
                ClearHistory = tabTracker.ClearHistory,
                SelectFolder = path => guard(() => SelectFolderManually(path)),
                LocateActiveDocument = () =>
                {
                    var located = false;
                    guard(() => { located = LocateActiveDocument(); });
                    return located;
                },
                OpenProject = (projectFolder, isProject) => guard(() => showProjectForFolder(projectFolder, isProject)),
                PickDocument = () => guard(PickDocument),
                RefreshTree = () => guard(RefreshTree),
            };
            var handle = (int)((dynamic)editor).Hwnd;
            if (showSidebar)
            {
                workspaceWindow = panes.ShowWorkspace(editor, workspaceWindow,
                    pane => pane.Configure(folder, expandedFolders, entries, host, incomingDocument), deferReveal);
            }
            else
            {
                workspaceWindow = handle;
                panes.HideWorkspace(handle);
            }
            if (SharedSettings.ReadTabsPosition() == "top")
                panes.ShowTopTabs(editor, top => top.Configure(folder, host, incomingDocument), deferReveal);
            else
                panes.HideTopTabs();
        }

        private void UpdateWindows(bool switching, bool deferReveal = false)
        {
            if (followTimer == null) return;
            var panes = Panes;
            if (deferReveal)
            {
                placement = WorkspacePlacement.Capture(workspaceWindow) ?? placement;
                closeTrigger.Watch(workspaceWindow);
                followTimer.Start();
                return;
            }
            // Word can apply the destination window's layout again on activation.
            panes.RestoreDocking(workspaceWindow);
            panes.FlushPaint(workspaceWindow);
            if (switching)
            {
                WorkspaceWindows.PaintReadyWindow(workspaceWindow);
                WorkspaceWindows.FlushCompositor();
            }
            windows.Uncloak(workspaceWindow);
            windows.Display((object)application, workspaceWindow);
            if (switching)
            {
                WorkspaceWindows.PaintReadyWindow(workspaceWindow);
                WorkspaceWindows.FlushCompositor();
            }
            placement = WorkspacePlacement.Capture(workspaceWindow) ?? placement;
            closeTrigger.Watch(workspaceWindow);
            followTimer.Start();
        }

        private void RefreshTree()
        {
            entries = new Dictionary<string, WorkspaceListing>(StringComparer.OrdinalIgnoreCase);
            Show(workspaceFolder);
        }

        private static bool IsWordFile(string path)
        {
            return WordExtensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);
        }

        private int WordMajorVersion()
        {
            try
            {
                var version = (string)application.Version;
                if (!String.IsNullOrEmpty(version))
                {
                    var dot = version.IndexOf('.');
                    int major;
                    if (Int32.TryParse(dot > 0 ? version.Substring(0, dot) : version, out major) && major > 0)
                        return major;
                }
            }
            catch (Exception) { }
            return 15;
        }

        private bool HasUserWindow(object document)
        {
            if (document == null) return false;
            dynamic docWindows = null;
            try
            {
                docWindows = ((dynamic)document).Windows;
                var count = (int)docWindows.Count;
                for (int i = 1; i <= count; i++)
                {
                    object win = docWindows.Item(i);
                    try
                    {
                        if ((bool)((dynamic)win).Visible || windows.IsHiddenByWorkspace((int)((dynamic)win).Hwnd))
                            return true;
                    }
                    finally { WordDocuments.Release(win); }
                }
                return false;
            }
            catch (COMException) { return false; }
            finally { WordDocuments.Release((object)docWindows); }
        }

        private List<WorkspaceOpenDoc> EnumerateOpenDocuments()
        {
            var list = new List<WorkspaceOpenDoc>();
            var currentCompatCeiling = Math.Min(15, WordMajorVersion());
            dynamic documents = null;
            try
            {
                documents = application.Documents;
                var count = (int)documents.Count;
                for (int i = 1; i <= count; i++)
                {
                    object document = documents.Item(i);
                    try
                    {
                        if (!HasUserWindow(document)) continue;
                        dynamic doc = document;
                        var key = DocumentTabKey(document);
                        if (String.IsNullOrEmpty(key)) continue;
                        var name = (string)doc.Name ?? Path.GetFileName(key);
                        var folderPath = "";
                        try { folderPath = (string)doc.Path ?? ""; } catch (COMException) { }
                        var unsavedNew = String.IsNullOrEmpty(folderPath);
                        var fullPath = unsavedNew ? "" : key;
                        var saved = true;
                        try { saved = (bool)doc.Saved; } catch (COMException) { }
                        var readOnly = false;
                        try { readOnly = (bool)doc.ReadOnly; } catch (COMException) { }
                        var compatMode = currentCompatCeiling;
                        try { compatMode = (int)doc.CompatibilityMode; } catch (Exception) { }
                        var ext = unsavedNew ? "" : Path.GetExtension(fullPath);
                        var isCompat = (compatMode > 0 && compatMode < currentCompatCeiling) ||
                            String.Equals(ext, ".doc", StringComparison.OrdinalIgnoreCase) ||
                            String.Equals(ext, ".rtf", StringComparison.OrdinalIgnoreCase);
                        var isSession = !unsavedNew && AppPaths.IsSessionFile(fullPath);
                        var kind = WorkspaceOpenDoc.ClassifyKind(fullPath, name, isSession, readOnly);
                        var isDetached = false;
                        var docWindow = DocumentWindow(document);
                        if (docWindow != null)
                        {
                            try { isDetached = windows.IsDetached((int)((dynamic)docWindow).Hwnd); }
                            catch (COMException) { }
                            finally { WordDocuments.Release(docWindow); }
                        }
                        list.Add(new WorkspaceOpenDoc
                        {
                            Key = key,
                            DisplayName = String.IsNullOrEmpty(name) ? key : name,
                            FullPath = fullPath,
                            IsModified = !saved,
                            IsReadOnly = readOnly,
                            IsCompatibility = isCompat,
                            IsProtectedView = false,
                            IsUnsavedNew = unsavedNew,
                            IsDetached = isDetached,
                            EphemeralSession = isSession,
                            Kind = kind,
                        });
                    }
                    catch (COMException) { }
                    finally { WordDocuments.Release(document); }
                }
            }
            catch (COMException) { }
            finally { WordDocuments.Release((object)documents); }

            dynamic protectedWindows = null;
            try
            {
                protectedWindows = application.ProtectedViewWindows;
                if (protectedWindows != null)
                {
                    var pvwCount = (int)protectedWindows.Count;
                    for (int i = 1; i <= pvwCount; i++)
                    {
                        object pvw = protectedWindows.Item(i);
                        try
                        {
                            string displayName;
                            var fullPath = ProtectedViewSourceFullPath(pvw, out displayName);
                            var rawTarget = String.IsNullOrEmpty(fullPath) ? displayName : fullPath;
                            if (String.IsNullOrEmpty(rawTarget)) continue;
                            var ext = String.IsNullOrEmpty(fullPath) ? Path.GetExtension(displayName) : Path.GetExtension(fullPath);
                            var isCompat = String.Equals(ext, ".doc", StringComparison.OrdinalIgnoreCase) ||
                                String.Equals(ext, ".rtf", StringComparison.OrdinalIgnoreCase);
                            list.Add(new WorkspaceOpenDoc
                            {
                                Key = WorkspaceOpenDoc.ProtectedPrefix + rawTarget,
                                DisplayName = displayName,
                                FullPath = fullPath,
                                IsModified = false,
                                IsReadOnly = true,
                                IsCompatibility = isCompat,
                                IsProtectedView = true,
                                IsUnsavedNew = false,
                                EphemeralSession = !String.IsNullOrEmpty(fullPath) && AppPaths.IsSessionFile(fullPath),
                                Kind = WorkspaceDocKind.ProtectedView,
                            });
                        }
                        catch (Exception) { }
                        finally { WordDocuments.Release(pvw); }
                    }
                }
            }
            catch (Exception) { }
            finally { WordDocuments.Release((object)protectedWindows); }

            return list;
        }

        private List<string> OpenRegularDocumentKeys()
        {
            return EnumerateOpenDocuments()
                .Where(doc => !doc.IsProtectedView)
                .Select(doc => doc.Key)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        private void PickDocument()
        {
            using (var picker = new OpenFileDialog { Title = UiText.WorkspaceOpenDocument,
                Filter = UiText.WorkspaceDocumentFilter + "|*" + String.Join(";*", WordExtensions) })
                if (picker.ShowDialog(word.Owner) == DialogResult.OK)
                    OpenFile(picker.FileName, workspaceFolder);
        }

        private void NewDocument()
        {
            workspaceSwitching = true;
            var switched = false;
            object created = null;
            try
            {
                var panes = Panes;
                if (WorkspaceWindows.IsAlive(workspaceWindow))
                {
                    windows.DisableTransitionsPendingSwitch(workspaceWindow);
                    if (panes != null) historyWidth = panes.VisibleHistoryWidth(workspaceWindow);
                }
                created = application.Documents.Add(Visible: false);
                var key = DocumentTabKey(created);
                if (WorkspaceWindows.IsAlive(workspaceWindow))
                    windows.HoldCurrentFrame(workspaceWindow, WorkspacePlacement.Capture(workspaceWindow));
                ActivateDocument(created, key, workspaceFolder);
                switched = true;
                windows.ReleaseCurrentFrameAfterPaint();
            }
            catch
            {
                if (!switched && created != null)
                {
                    try { ((dynamic)created).Close(SaveChanges: false); } catch { }
                }
                windows.ReleaseCurrentFrame();
                Stop();
                throw;
            }
            finally
            {
                if (!switched) windows.ReleaseCurrentFrame();
                WordDocuments.Release(created);
                workspaceSwitching = false;
            }
        }

        private void OpenFile(string path, string folder, bool readOnly = false)
        {
            if (WorkspaceOpenDoc.IsProtectedKey(path))
            {
                object pvw = FindProtectedViewWindow(path);
                try
                {
                    if (pvw != null) ((dynamic)pvw).Activate();
                }
                finally { WordDocuments.Release(pvw); }
                RefreshTabsInPlace();
                return;
            }

            var selected = FindDocument(path);
            if (selected != null)
            {
                if (IsCurrentWorkspaceWindow(selected))
                {
                    WorkspaceWindows.BringToFront(workspaceWindow);
                    WordDocuments.Release(selected);
                    RefreshTabsInPlace();
                    return;
                }
                var existingWindow = DocumentWindow(selected);
                if (existingWindow != null)
                {
                    try
                    {
                        var existingHwnd = (int)((dynamic)existingWindow).Hwnd;
                        if (windows.IsDetached(existingHwnd))
                        {
                            WorkspaceWindows.BringToFront(existingHwnd);
                            WordDocuments.Release(selected);
                            RefreshTabsInPlace();
                            return;
                        }
                    }
                    finally { WordDocuments.Release(existingWindow); }
                }
            }
            if (selected == null)
            {
                var remoteDocument = path.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
                if (!remoteDocument && !File.Exists(path)) throw new FileNotFoundException(UiText.WorkspaceFileNotFound, path);
                var extension = Path.GetExtension(path);
                if (!remoteDocument && ReferenceExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
                {
                    using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true })) { }
                    return;
                }
                if (!remoteDocument && !IsWordFile(path))
                    throw new InvalidOperationException(UiText.WorkspaceUnsupported);
            }

            workspaceSwitching = true;
            var switched = false;
            var openedHere = false;
            try
            {
                var panes = Panes;
                if (WorkspaceWindows.IsAlive(workspaceWindow))
                {
                    windows.DisableTransitionsPendingSwitch(workspaceWindow);
                    if (panes != null) historyWidth = panes.VisibleHistoryWidth(workspaceWindow);
                }
                if (selected == null)
                {
                    if (!path.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                    {
                        if (historyWidth.HasValue) HistoryPaneHost.BeginPrefetch(path, true);
                        try
                        {
                            if (IsVisible)
                            {
                                var root = ResolveAutoFollowWorkspace(path, folder, folderManuallyPinned);
                                if (!String.IsNullOrEmpty(root) && (!String.Equals(root, workspaceFolder, StringComparison.OrdinalIgnoreCase) ||
                                    !entries.ContainsKey(root)))
                                    BeginPrefetchFolder(root);
                            }
                        }
                        catch (Exception) { }
                    }
                    // Open hidden before covering the screen so any Word prompt (password, recovery)
                    // is never hidden behind the transition frame.
                    selected = word.Open(path, readOnly, visible: false);
                    openedHere = true;
                }
                if (WorkspaceWindows.IsAlive(workspaceWindow))
                    windows.HoldCurrentFrame(workspaceWindow, WorkspacePlacement.Capture(workspaceWindow));
                var resolvedKey = DocumentTabKey(selected) ?? path;
                var targetFolder = ResolveAutoFollowWorkspace(resolvedKey, folder, folderManuallyPinned);
                ActivateDocument(selected, resolvedKey, targetFolder);
                switched = true;
                windows.ReleaseCurrentFrameAfterPaint();
            }
            catch
            {
                if (!switched && openedHere && selected != null)
                {
                    try { ((dynamic)selected).Close(SaveChanges: false); } catch { }
                }
                windows.ReleaseCurrentFrame();
                Stop();
                throw;
            }
            finally
            {
                if (!switched) windows.ReleaseCurrentFrame();
                WordDocuments.Release(selected);
                workspaceSwitching = false;
            }
        }

        private void ActivateDocument(object document, string path, string folder)
        {
            var panes = Panes;
            var previousHwnd = workspaceWindow;
            var showSidebar = panes != null && WorkspaceWindows.IsAlive(previousHwnd)
                ? panes.IsWorkspaceOpen(previousHwnd)
                : sidebarWanted;
            sidebarWanted = showSidebar;
            var currentPlacement = WorkspacePlacement.Capture(previousHwnd) ?? placement;
            object targetWindow = DocumentWindow(document);
            var hwnd = 0;
            try
            {
                if (targetWindow == null)
                {
                    word.ActivateIfNeeded(document);
                    targetWindow = DocumentWindow(document);
                }
                hwnd = (int)((dynamic)targetWindow).Hwnd;
                windows.DisableTransitionsPendingSwitch(previousHwnd, hwnd);
                if (hwnd != previousHwnd)
                    windows.CloakPendingSwitch(hwnd);
                EnsureDocumentWindowMounted(document, targetWindow, previousHwnd, hwnd);
                word.ActivateIfNeeded(document);
                object activeTarget = DocumentWindow(document);
                if (activeTarget != null)
                {
                    var activeHwnd = 0;
                    try { activeHwnd = (int)((dynamic)activeTarget).Hwnd; }
                    catch (COMException) { }
                    if (activeHwnd != 0 && activeHwnd != hwnd)
                    {
                        WordDocuments.Release(targetWindow);
                        targetWindow = activeTarget;
                        activeTarget = null;
                        hwnd = activeHwnd;
                        windows.DisableTransitionsPendingSwitch(previousHwnd, hwnd);
                        if (hwnd != previousHwnd)
                            windows.CloakPendingSwitch(hwnd);
                        EnsureDocumentWindowMounted(document, targetWindow, previousHwnd, hwnd);
                    }
                    WordDocuments.Release(activeTarget);
                }
                if (currentPlacement != null) currentPlacement.Apply(hwnd, true);
                tabTracker.RecordOpened(path);
                Bind(folder, targetWindow, path, showSidebar);
                ApplyHistory(targetWindow);
                UpdateWindows(true);
            }
            finally
            {
                windows.UncloakAll();
                windows.CompleteSwitchTransitions(previousHwnd, hwnd);
                WordDocuments.Release(targetWindow);
            }
        }

        private static bool HasMountedDocumentWindow(object document)
        {
            if (document == null) return false;
            dynamic docWindows = null;
            try
            {
                docWindows = ((dynamic)document).Windows;
                return docWindows != null && (int)docWindows.Count > 0;
            }
            catch (Exception) { return true; }
            finally { WordDocuments.Release((object)docWindows); }
        }

        private void EnsureDocumentWindowMounted(object document, object targetWindow, int previousHwnd, int hwnd)
        {
            if (targetWindow == null) return;
            if (!(bool)((dynamic)targetWindow).Visible)
            {
                // A newly opened document was hidden by Documents.Open / Documents.Add, not by Display.
                // Reveal it through Word's COM Window.Visible = true FIRST (while DWM-cloaked) so Word
                // mounts its Ribbon, Status Bar, _WwB canvas, and Document.Windows entry; calling Win32
                // SetWindowPlacement(SW_SHOW*) beforehand flips WS_VISIBLE behind Word's back and causes
                // Word to short-circuit Window.Visible = true, leaving a frozen blank 'Word' shell.
                windows.TrackHiddenTarget(targetWindow);
                windows.Reveal(targetWindow);
                if (hwnd != 0 && hwnd != previousHwnd)
                    windows.CloakPendingSwitch(hwnd);
            }
            if (document != null && Marshal.IsComObject(document) && !HasMountedDocumentWindow(document))
            {
                WorkspaceWindows.ResetNativeVisibilityForComMount(hwnd);
                ((dynamic)targetWindow).Visible = true;
                if (hwnd != 0 && hwnd != previousHwnd)
                    windows.CloakPendingSwitch(hwnd);
            }
        }

        private void ApplyHistory(object window)
        {
            var panes = Panes;
            if (panes == null) return;
            if (historyWidth.HasValue) showHistory(window, historyWidth);
            else panes.HideHistory(workspaceWindow);
        }

        private object FindDocument(string path)
        {
            if (String.IsNullOrEmpty(path) || WorkspaceOpenDoc.IsProtectedKey(path)) return null;
            dynamic documents = application.Documents;
            try
            {
                for (int i = 1; i <= (int)documents.Count; i++)
                {
                    object candidate = documents.Item(i);
                    var matched = false;
                    try
                    {
                        var key = DocumentTabKey(candidate);
                        matched = String.Equals(key, path, StringComparison.OrdinalIgnoreCase);
                        if (matched) return candidate;
                    }
                    finally
                    {
                        if (!matched) WordDocuments.Release(candidate);
                    }
                }
                return null;
            }
            finally { WordDocuments.Release((object)documents); }
        }

        private object FindProtectedViewWindow(string protectedKey)
        {
            if (!WorkspaceOpenDoc.IsProtectedKey(protectedKey) || application == null) return null;
            var target = WorkspaceOpenDoc.UnwrapProtectedPath(protectedKey);
            dynamic protectedWindows = null;
            try
            {
                protectedWindows = application.ProtectedViewWindows;
                if (protectedWindows == null) return null;
                var count = (int)protectedWindows.Count;
                for (int i = 1; i <= count; i++)
                {
                    object candidate = protectedWindows.Item(i);
                    var matched = false;
                    try
                    {
                        string displayName;
                        var fullPath = ProtectedViewSourceFullPath(candidate, out displayName);
                        var raw = String.IsNullOrEmpty(fullPath) ? displayName : fullPath;
                        matched = String.Equals(raw, target, StringComparison.OrdinalIgnoreCase);
                        if (matched) return candidate;
                    }
                    finally
                    {
                        if (!matched) WordDocuments.Release(candidate);
                    }
                }
                return null;
            }
            catch (Exception) { return null; }
            finally { WordDocuments.Release((object)protectedWindows); }
        }

        private void EnableProtectedEditing(string protectedKey)
        {
            object pvw = FindProtectedViewWindow(protectedKey);
            if (pvw == null) return;
            object edited = null;
            workspaceSwitching = true;
            var switched = false;
            try
            {
                var panes = Panes;
                if (panes != null && WorkspaceWindows.IsAlive(workspaceWindow))
                    historyWidth = panes.VisibleHistoryWidth(workspaceWindow);
                edited = ((dynamic)pvw).Edit();
                if (edited == null) return;
                var newKey = DocumentTabKey(edited);
                tabTracker.ReplaceOpenKey(protectedKey, newKey);
                if (WorkspaceWindows.IsAlive(workspaceWindow))
                    windows.HoldCurrentFrame(workspaceWindow, WorkspacePlacement.Capture(workspaceWindow));
                var editedFolder = ResolveAutoFollowWorkspace(newKey, workspaceFolder, folderManuallyPinned);
                ActivateDocument(edited, newKey, editedFolder);
                switched = true;
                windows.ReleaseCurrentFrameAfterPaint();
            }
            catch
            {
                windows.ReleaseCurrentFrame();
                throw;
            }
            finally
            {
                if (!switched) windows.ReleaseCurrentFrame();
                WordDocuments.Release(edited);
                WordDocuments.Release(pvw);
                workspaceSwitching = false;
            }
        }

        private void SaveFile(string key)
        {
            var document = FindDocument(key);
            if (document == null) return;
            try
            {
                var beforeKey = DocumentTabKey(document);
                var folderPath = "";
                try { folderPath = (string)((dynamic)document).Path ?? ""; } catch (COMException) { }
                var readOnly = false;
                try { readOnly = (bool)((dynamic)document).ReadOnly; } catch (COMException) { }
                if (String.IsNullOrEmpty(folderPath) || readOnly)
                {
                    if (!IsCurrentWorkspaceWindow(document)) OpenFile(key, workspaceFolder);
                    if (readOnly) ShowSaveAsDialog();
                    else ((dynamic)document).Save();
                }
                else
                {
                    ((dynamic)document).Save();
                }
                var afterKey = DocumentTabKey(document);
                if (!String.IsNullOrEmpty(afterKey) && !String.Equals(beforeKey, afterKey, StringComparison.OrdinalIgnoreCase))
                    tabTracker.ReplaceOpenKey(beforeKey, afterKey);
                var savedFolder = ResolveAutoFollowWorkspace(afterKey, workspaceFolder, folderManuallyPinned);
                lastObservedActivePath = afterKey;
                if (!String.IsNullOrEmpty(savedFolder) && !String.Equals(savedFolder, workspaceFolder, StringComparison.OrdinalIgnoreCase))
                    ShowCore(savedFolder, false, sidebarWanted);
                else
                {
                    RefreshTabsInPlace();
                    RefreshTreeInPlace();
                }
            }
            finally { WordDocuments.Release(document); }
        }

        private void SaveFileAs(string key)
        {
            var document = FindDocument(key);
            if (document == null) return;
            try
            {
                var beforeKey = DocumentTabKey(document);
                if (!IsCurrentWorkspaceWindow(document)) OpenFile(key, workspaceFolder);
                ShowSaveAsDialog();
                var afterKey = DocumentTabKey(document);
                if (!String.IsNullOrEmpty(afterKey) && !String.Equals(beforeKey, afterKey, StringComparison.OrdinalIgnoreCase))
                    tabTracker.ReplaceOpenKey(beforeKey, afterKey);
                var savedAsFolder = ResolveAutoFollowWorkspace(afterKey, workspaceFolder, folderManuallyPinned);
                lastObservedActivePath = afterKey;
                if (!String.IsNullOrEmpty(savedAsFolder) && !String.Equals(savedAsFolder, workspaceFolder, StringComparison.OrdinalIgnoreCase))
                    ShowCore(savedAsFolder, false, sidebarWanted);
                else
                {
                    RefreshTabsInPlace();
                    RefreshTreeInPlace();
                }
            }
            finally { WordDocuments.Release(document); }
        }

        private void ShowSaveAsDialog()
        {
            const int wdDialogFileSaveAs = 84;
            object dialog = null;
            try
            {
                dialog = application.Dialogs.Item(wdDialogFileSaveAs);
                ((dynamic)dialog).Show();
            }
            finally { WordDocuments.Release(dialog); }
        }

        private void RenameFile(string key)
        {
            if (String.IsNullOrEmpty(key) || WorkspaceOpenDoc.IsProtectedKey(key) ||
                key.Contains("://") || !Path.IsPathRooted(key) || AppPaths.IsSessionFile(key))
                return;
            var document = FindDocument(key);
            if (document == null) return;
            try
            {
                RenameOpenDocumentCore(document, key);
            }
            finally { WordDocuments.Release(document); }
        }

        private string RenameOpenDocumentCore(object document, string key)
        {
            if ((bool)((dynamic)document).ReadOnly) return null;
            var directory = Path.GetDirectoryName(key);
            var oldName = Path.GetFileName(key);
            var oldExt = Path.GetExtension(key);
            if (String.IsNullOrEmpty(directory) || String.IsNullOrEmpty(oldName)) return null;
            var input = Dialogs.Ask(word.Owner, oldName, oldName, true, null,
                UiText.CommonOk, UiText.WorkspaceRenamePrompt, key, UiText.WorkspaceRenameTitle);
            if (String.IsNullOrWhiteSpace(input)) return null;
            var newName = input.Trim();
            if (newName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException(UiText.WorkspaceUnsupported);
            if (String.IsNullOrEmpty(Path.GetExtension(newName)) && !String.IsNullOrEmpty(oldExt))
                newName += oldExt;
            var newPath = Path.Combine(directory, newName);
            if (String.Equals(key, newPath, StringComparison.Ordinal)) return newPath;
            var caseOnly = String.Equals(key, newPath, StringComparison.OrdinalIgnoreCase);
            if (String.Equals(oldExt, ".docx", StringComparison.OrdinalIgnoreCase) &&
                !String.Equals(Path.GetExtension(newName), ".docx", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(UiText.DocumentDocxOnly);
            if (!caseOnly && File.Exists(newPath))
                throw new InvalidOperationException(UiText.Format(UiText.WorkspaceRenameExists, newName));
            var historyToken = "";
            if (String.Equals(oldExt, ".docx", StringComparison.OrdinalIgnoreCase) &&
                String.Equals(Path.GetExtension(newName), ".docx", StringComparison.OrdinalIgnoreCase))
                historyToken = Json.String(ServiceClient.Connect().Bindings("beforeRename", key, target: newPath), "token");
            if (caseOnly)
            {
                var staging = Path.Combine(directory, "~wordgit-rename-" + Guid.NewGuid().ToString("N").Substring(0, 8) + oldExt);
                ((dynamic)document).SaveAs2(FileName: staging, AddToRecentFiles: false);
                if (!File.Exists(staging)) throw new IOException(UiText.DocumentNotSaved);
                File.Delete(key);
                try
                {
                    ((dynamic)document).SaveAs2(FileName: newPath, AddToRecentFiles: true);
                    if (!File.Exists(newPath)) throw new IOException(UiText.DocumentNotSaved);
                }
                catch
                {
                    try
                    {
                        if (!File.Exists(key) && File.Exists(staging))
                            ((dynamic)document).SaveAs2(FileName: key, AddToRecentFiles: false);
                    }
                    catch { /* keep staging copy intact */ }
                    throw;
                }
                try { if (File.Exists(staging)) File.Delete(staging); } catch (IOException) { }
            }
            else
            {
                ((dynamic)document).SaveAs2(FileName: newPath, AddToRecentFiles: true);
                if (!File.Exists(newPath)) throw new IOException(UiText.DocumentNotSaved);
                try { if (File.Exists(key)) File.Delete(key); }
                catch (IOException error) { AppPaths.LogError("remove renamed source " + key + ": " + error.Message); }
                catch (UnauthorizedAccessException error) { AppPaths.LogError("remove renamed source " + key + ": " + error.Message); }
            }
            tabTracker.ReplaceOpenKey(key, newPath);
            if (!String.IsNullOrEmpty(historyToken))
                ServiceClient.Connect().Bindings("rename", key, token: historyToken, target: newPath);
            lastObservedActivePath = ActiveTabKey();
            RefreshTabsInPlace();
            RefreshTreeInPlace();
            var panes = Panes;
            if (panes != null && application.Windows.Count > 0)
            {
                object activeWin = null;
                try
                {
                    activeWin = application.ActiveWindow;
                    panes.Refresh(activeWin);
                }
                catch (COMException) { }
                finally { WordDocuments.Release(activeWin); }
            }
            return newPath;
        }

        private string CreateDocInFolder(string targetFolder)
        {
            if (String.IsNullOrEmpty(targetFolder) || !Directory.Exists(targetFolder)) return null;
            var defaultName = UiText.WorkspaceNewDocDefaultName;
            var input = Dialogs.Ask(word.Owner, defaultName, defaultName, true, null,
                UiText.CommonOk, UiText.WorkspaceNewDocHerePrompt, targetFolder, UiText.WorkspaceNewDocHereTitle);
            if (String.IsNullOrWhiteSpace(input)) return null;
            var createdPath = ServiceClient.Connect().WorkspaceCreateDoc(targetFolder, input.Trim());
            if (!String.IsNullOrEmpty(createdPath))
            {
                if (expandedFolders != null && !String.Equals(targetFolder, workspaceFolder, StringComparison.OrdinalIgnoreCase))
                    expandedFolders.Add(targetFolder);
                RefreshTreeInPlace();
                OpenFile(createdPath, workspaceFolder);
            }
            return createdPath;
        }

        private string CreateFolderInFolder(string targetFolder)
        {
            if (String.IsNullOrEmpty(targetFolder) || !Directory.Exists(targetFolder)) return null;
            var defaultName = UiText.WorkspaceNewFolderDefaultName;
            var input = Dialogs.Ask(word.Owner, defaultName, defaultName, true, null,
                UiText.CommonOk, UiText.WorkspaceNewFolderPrompt, targetFolder, UiText.WorkspaceNewFolderTitle);
            if (String.IsNullOrWhiteSpace(input)) return null;
            var createdFolder = ServiceClient.Connect().WorkspaceCreateFolder(targetFolder, input.Trim());
            if (!String.IsNullOrEmpty(createdFolder))
            {
                if (expandedFolders != null && !String.Equals(targetFolder, workspaceFolder, StringComparison.OrdinalIgnoreCase))
                    expandedFolders.Add(targetFolder);
                RefreshTreeInPlace();
            }
            return createdFolder;
        }

        private string DuplicateTreeFile(string sourcePath)
        {
            if (String.IsNullOrEmpty(sourcePath) || sourcePath.Contains("://") || !Path.IsPathRooted(sourcePath))
                return null;
            var copiedPath = ServiceClient.Connect().WorkspaceDuplicate(sourcePath);
            if (!String.IsNullOrEmpty(copiedPath))
                RefreshTreeInPlace();
            return copiedPath;
        }

        private string RenameOnDisk(string path, string name)
        {
            string warning;
            var renamed = ServiceClient.Connect().WorkspaceRename(path, name, out warning);
            if (!String.IsNullOrEmpty(warning))
                ThemedMessageBox.Show(word.Owner, warning, UiText.WorkspaceRenameTitle, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            return renamed;
        }

        private string RenameTreeItem(string itemPath, bool isDirectory)
        {
            if (String.IsNullOrEmpty(itemPath) || itemPath.Contains("://") || !Path.IsPathRooted(itemPath) || AppPaths.IsSessionFile(itemPath))
                return null;
            if (!isDirectory)
            {
                var openDoc = FindDocument(itemPath);
                if (openDoc != null)
                {
                    try
                    {
                        if (!(bool)((dynamic)openDoc).ReadOnly)
                            return RenameOpenDocumentCore(openDoc, itemPath);
                    }
                    finally { WordDocuments.Release(openDoc); }
                }
                var oldFileName = Path.GetFileName(itemPath);
                if (String.IsNullOrEmpty(oldFileName)) return null;
                var inputName = Dialogs.Ask(word.Owner, oldFileName, oldFileName, true, null,
                    UiText.CommonOk, UiText.WorkspaceRenamePrompt, itemPath, UiText.WorkspaceRenameTitle);
                if (String.IsNullOrWhiteSpace(inputName)) return null;

                // Close any ReadOnly or Protected View window holding the file before renaming on disk.
                var matchingOpen = EnumerateOpenDocuments()
                    .Where(doc => !String.IsNullOrEmpty(doc.FullPath) && String.Equals(doc.FullPath, itemPath, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                var reopenReadOnly = matchingOpen.Count > 0;
                foreach (var doc in matchingOpen)
                    if (!CloseFile(doc.Key)) return null;

                var renamedFile = RenameOnDisk(itemPath, inputName.Trim());
                if (!String.IsNullOrEmpty(renamedFile))
                {
                    tabTracker.RemoveHistory(itemPath);
                    RefreshTreeInPlace();
                    RefreshTabsInPlace();
                    if (reopenReadOnly && IsWordFile(renamedFile))
                        OpenFile(renamedFile, workspaceFolder, true);
                }
                return renamedFile;
            }

            var trimmedFolder = itemPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var oldFolderName = Path.GetFileName(trimmedFolder);
            if (String.IsNullOrEmpty(oldFolderName)) return null;
            var folderInput = Dialogs.Ask(word.Owner, oldFolderName, oldFolderName, true, null,
                UiText.CommonOk, UiText.WorkspaceRenameFolderPrompt, trimmedFolder, UiText.WorkspaceRenameFolderTitle);
            if (String.IsNullOrWhiteSpace(folderInput)) return null;

            var openInside = EnumerateOpenDocuments()
                .Where(doc => !String.IsNullOrEmpty(doc.FullPath) && IsPathInsideFolder(doc.FullPath, trimmedFolder))
                .ToList();
            var activeBefore = WorkspaceOpenDoc.UnwrapProtectedPath(ActiveTabKey());
            foreach (var doc in openInside)
                if (!CloseFile(doc.Key)) return null;

            var renamedFolder = RenameOnDisk(trimmedFolder, folderInput.Trim());
            if (!String.IsNullOrEmpty(renamedFolder))
            {
                RemapExpandedFolders(trimmedFolder, renamedFolder);
                foreach (var doc in openInside)
                {
                    var mapped = RemapSubPath(doc.FullPath, trimmedFolder, renamedFolder);
                    tabTracker.RemoveHistory(doc.FullPath);
                    if (!String.IsNullOrEmpty(mapped) && File.Exists(mapped) && IsWordFile(mapped))
                        OpenFile(mapped, workspaceFolder, doc.IsReadOnly && !doc.IsProtectedView);
                }
                if (!String.IsNullOrEmpty(activeBefore) && IsPathInsideFolder(activeBefore, trimmedFolder))
                {
                    var mappedActive = RemapSubPath(activeBefore, trimmedFolder, renamedFolder);
                    if (!String.IsNullOrEmpty(mappedActive) && File.Exists(mappedActive) && IsWordFile(mappedActive))
                        OpenFile(mappedActive, workspaceFolder);
                }
                RefreshTreeInPlace();
                RefreshTabsInPlace();
            }
            return renamedFolder;
        }

        private bool DeleteTreeItem(string itemPath, bool isDirectory)
        {
            if (String.IsNullOrEmpty(itemPath) || itemPath.Contains("://") || !Path.IsPathRooted(itemPath) || AppPaths.IsSessionFile(itemPath))
                return false;
            var trimmed = itemPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (!String.IsNullOrEmpty(workspaceFolder) &&
                String.Equals(trimmed, workspaceFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar), StringComparison.OrdinalIgnoreCase))
                return false;
            var displayName = Path.GetFileName(trimmed);
            if (String.IsNullOrEmpty(displayName)) return false;
            var prompt = isDirectory
                ? UiText.Format(UiText.WorkspaceDeleteFolderConfirm, displayName)
                : UiText.Format(UiText.WorkspaceDeleteFileConfirm, displayName);
            if (ThemedMessageBox.Show(word.Owner, prompt, UiText.WorkspaceDeleteTitle,
                MessageBoxButtons.OKCancel, MessageBoxIcon.Warning) != DialogResult.OK)
                return false;

            var affectedOpen = EnumerateOpenDocuments()
                .Where(doc => !String.IsNullOrEmpty(doc.FullPath) &&
                    (isDirectory ? IsPathInsideFolder(doc.FullPath, trimmed) : String.Equals(doc.FullPath, trimmed, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            foreach (var doc in affectedOpen)
                if (!CloseFile(doc.Key)) return false;

            ServiceClient.Connect().WorkspaceTrash(trimmed);
            if (isDirectory && expandedFolders != null)
            {
                var stale = expandedFolders.Where(f => IsPathInsideFolder(f, trimmed)).ToList();
                foreach (var folder in stale) expandedFolders.Remove(folder);
            }
            if (!isDirectory) tabTracker.RemoveHistory(trimmed);
            foreach (var doc in affectedOpen)
                if (!String.IsNullOrEmpty(doc.FullPath)) tabTracker.RemoveHistory(doc.FullPath);
            RefreshTreeInPlace();
            RefreshTabsInPlace();
            return true;
        }

        private void RemapExpandedFolders(string oldPrefix, string newPrefix)
        {
            if (expandedFolders == null) return;
            var matching = expandedFolders.Where(f => IsPathInsideFolder(f, oldPrefix)).ToList();
            foreach (var oldDir in matching)
            {
                expandedFolders.Remove(oldDir);
                var mapped = RemapSubPath(oldDir, oldPrefix, newPrefix);
                if (!String.IsNullOrEmpty(mapped)) expandedFolders.Add(mapped);
            }
        }

        private static string RemapSubPath(string fullPath, string oldFolder, string newFolder)
        {
            if (String.IsNullOrEmpty(fullPath)) return null;
            var cleanOld = oldFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            var cleanNew = newFolder.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
            if (String.Equals(fullPath, cleanOld, StringComparison.OrdinalIgnoreCase)) return cleanNew;
            if (fullPath.Length > cleanOld.Length &&
                fullPath.StartsWith(cleanOld, StringComparison.OrdinalIgnoreCase) &&
                (fullPath[cleanOld.Length] == Path.DirectorySeparatorChar || fullPath[cleanOld.Length] == Path.AltDirectorySeparatorChar))
                return cleanNew + fullPath.Substring(cleanOld.Length);
            return fullPath;
        }

        private static void RevealInExplorer(string path)
        {
            if (String.IsNullOrEmpty(path) || path.Contains("://") || !Path.IsPathRooted(path)) return;
            try
            {
                if (File.Exists(path))
                {
                    using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "/select,\"" + path + "\"") { UseShellExecute = true })) { }
                    return;
                }
                var folder = Path.GetDirectoryName(path);
                if (!String.IsNullOrEmpty(folder) && Directory.Exists(folder))
                    using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("explorer.exe", "\"" + folder + "\"") { UseShellExecute = true })) { }
            }
            catch (Exception error) { AppPaths.LogError("reveal in explorer: " + error.Message); }
        }

        private void CloseOtherFiles(string keepKey)
        {
            var targets = EnumerateOpenDocuments()
                .Where(doc => !String.Equals(doc.Key, keepKey, StringComparison.OrdinalIgnoreCase) && !tabTracker.IsLocked(doc.Key))
                .Select(doc => doc.Key)
                .ToList();
            if (targets.Count == 0) return;
            if (!String.IsNullOrEmpty(keepKey) && !WorkspaceOpenDoc.IsProtectedKey(keepKey))
            {
                var keepDoc = FindDocument(keepKey);
                try
                {
                    if (keepDoc != null && !IsCurrentWorkspaceWindow(keepDoc))
                        OpenFile(keepKey, workspaceFolder);
                }
                finally { WordDocuments.Release(keepDoc); }
            }
            foreach (var key in targets)
                if (!CloseFile(key)) return;
        }

        private void CloseAfterFiles(string pivotKey)
        {
            if (String.IsNullOrEmpty(pivotKey)) return;
            var ordered = tabTracker.Sync(EnumerateOpenDocuments(), ActiveTabKey())
                .Where(tab => tab != null && !tab.IsSection && !tab.History && tab.CanClose)
                .ToList();
            var pivotIndex = ordered.FindIndex(tab => String.Equals(tab.Path, pivotKey, StringComparison.OrdinalIgnoreCase));
            if (pivotIndex < 0) return;
            var targets = ordered.Skip(pivotIndex + 1)
                .Where(tab => !tab.IsLocked)
                .Select(tab => tab.Path)
                .ToList();
            if (targets.Count == 0) return;

            var active = ActiveTabKey();
            if (!String.IsNullOrEmpty(active) &&
                targets.Any(key => String.Equals(key, active, StringComparison.OrdinalIgnoreCase)) &&
                !WorkspaceOpenDoc.IsProtectedKey(pivotKey))
            {
                var pivotDoc = FindDocument(pivotKey);
                try
                {
                    if (pivotDoc != null && !IsCurrentWorkspaceWindow(pivotDoc))
                        OpenFile(pivotKey, workspaceFolder);
                }
                finally { WordDocuments.Release(pivotDoc); }
            }
            foreach (var key in targets)
                if (!CloseFile(key)) return;
        }

        private void CloseAllFiles()
        {
            var current = ActiveTabKey();
            var targets = EnumerateOpenDocuments()
                .Where(doc => !tabTracker.IsLocked(doc.Key))
                .Select(doc => doc.Key)
                .OrderBy(key => String.Equals(key, current, StringComparison.OrdinalIgnoreCase))
                .ToList();
            foreach (var key in targets)
                if (!CloseFile(key)) return;
            QuitIfNoDocumentsOpen();
        }

        private bool QueueWindowClose(int handle)
        {
            if (closingWorkspaceDocument || workspaceSwitching || operations.Count != 0 || workspaceWindow != handle || word == null)
                return false;
            if (workspaceClosePending) return true;
            try
            {
                var panes = Panes;
                if (panes == null || !panes.AnyTabSurfaceVisible(handle)) return false;
                var tabs = OpenRegularDocumentKeys().ToArray();
                if (tabs.Length < 2) return false;
                var current = ActiveFile();
                if (!tabs.Contains(current, StringComparer.OrdinalIgnoreCase)) return false;
                UiThread.EnsureContext();
                var context = SynchronizationContext.Current;
                if (context == null) return false;
                workspaceClosePending = true;
                // Return from the native close message before showing a modal Word-owned dialog.
                context.Post(_ =>
                {
                    try
                    {
                        if (word != null && workspaceWindow == handle)
                            guard(() => CloseWindow(current, tabs));
                    }
                    finally { workspaceClosePending = false; }
                }, null);
                return true;
            }
            catch (Exception error)
            {
                workspaceClosePending = false;
                AppPaths.LogError("window close request: " + error);
                return false;
            }
        }

        private void CloseWindow(string current, string[] tabs)
        {
            var action = WorkspaceClosePreferences.Action;
            var remember = false;
            if (action == WorkspaceCloseAction.Ask)
            {
                using (var dialog = new WorkspaceCloseDialog(tabs.Length))
                {
                    if (dialog.ShowDialog(DialogPlacement.Prepare(dialog, word.Owner)) != DialogResult.OK) return;
                    action = dialog.Choice;
                    remember = dialog.Remember;
                }
            }

            if (action == WorkspaceCloseAction.Current)
            {
                if (CloseFile(current) && remember) WorkspaceClosePreferences.Action = action;
                return;
            }

            // Keep the foreground document available until the other tabs have closed.
            var ordered = tabs.OrderBy(path => String.Equals(path, current, StringComparison.OrdinalIgnoreCase));
            foreach (var path in ordered)
                if (!CloseFile(path)) return;

            if (remember) WorkspaceClosePreferences.Action = action;
            QuitIfNoDocumentsOpen();
        }

        private bool HasAnyOpenDocumentOrProtectedView()
        {
            if (application == null) return false;
            try
            {
                if ((int)application.Documents.Count > 0) return true;
            }
            catch (COMException) { return true; }
            catch (InvalidComObjectException) { return false; }
            try
            {
                if ((int)application.ProtectedViewWindows.Count > 0) return true;
            }
            catch (COMException) { /* older hosts without ProtectedViewWindows */ }
            catch (InvalidComObjectException) { return false; }
            return false;
        }

        private void QuitIfNoDocumentsOpen()
        {
            if (application == null || HasAnyOpenDocumentOrProtectedView()) return;
            Stop();
            try { application.Quit(); }
            catch (COMException) { }
            catch (InvalidComObjectException) { }
        }

        private void DetachFile(string path)
        {
            if (String.IsNullOrEmpty(path) || WorkspaceOpenDoc.IsProtectedKey(path)) return;
            var attached = EnumerateOpenDocuments()
                .Where(doc => !doc.IsProtectedView && !doc.IsDetached)
                .Select(doc => doc.Key)
                .ToList();
            if (attached.Count < 2) return;
            var document = FindDocument(path);
            if (document == null) return;
            try
            {
                if (IsCurrentWorkspaceWindow(document))
                {
                    var replacement = attached.FirstOrDefault(key => !String.Equals(key, path, StringComparison.OrdinalIgnoreCase));
                    if (String.IsNullOrEmpty(replacement)) return;
                    OpenFile(replacement, workspaceFolder);
                }
                var targetWindow = DocumentWindow(document);
                if (targetWindow == null)
                {
                    word.ActivateIfNeeded(document);
                    targetWindow = DocumentWindow(document);
                }
                if (targetWindow == null) return;
                try
                {
                    var targetHwnd = EnsureDetachedWindowVisible(document, targetWindow, true);
                    WorkspaceWindows.BringToFront(targetHwnd);
                }
                finally { WordDocuments.Release(targetWindow); }
                RefreshTabsInPlace();
            }
            finally { WordDocuments.Release(document); }
        }

        private void ReattachIfDetached(string path)
        {
            if (String.IsNullOrEmpty(path) || WorkspaceOpenDoc.IsProtectedKey(path)) return;
            var document = FindDocument(path);
            if (document == null) return;
            try
            {
                var targetWindow = DocumentWindow(document);
                if (targetWindow == null) return;
                try { windows.Reattach((int)((dynamic)targetWindow).Hwnd); }
                finally { WordDocuments.Release(targetWindow); }
            }
            finally { WordDocuments.Release(document); }
        }

        private void ReattachFile(string path)
        {
            if (String.IsNullOrEmpty(path) || WorkspaceOpenDoc.IsProtectedKey(path)) return;
            var document = FindDocument(path);
            if (document == null) return;
            try
            {
                var targetWindow = DocumentWindow(document);
                if (targetWindow == null) return;
                try
                {
                    var hwnd = (int)((dynamic)targetWindow).Hwnd;
                    windows.Reattach(hwnd);
                }
                finally { WordDocuments.Release(targetWindow); }
                if (WorkspaceWindows.IsAlive(workspaceWindow))
                    windows.Display((object)application, workspaceWindow);
                RefreshTabsInPlace();
            }
            finally { WordDocuments.Release(document); }
        }

        private void SideBySideFile(string path)
        {
            if (String.IsNullOrEmpty(path) || WorkspaceOpenDoc.IsProtectedKey(path)) return;
            var allRegular = EnumerateOpenDocuments().Where(doc => !doc.IsProtectedView).ToList();
            if (allRegular.Count < 2) return;
            var targetDoc = FindDocument(path);
            if (targetDoc == null) return;
            object partnerDoc = null;
            try
            {
                object secondaryDoc = targetDoc;
                if (IsCurrentWorkspaceWindow(targetDoc))
                {
                    var partnerKey = allRegular
                        .OrderByDescending(doc => doc.IsDetached)
                        .Select(doc => doc.Key)
                        .FirstOrDefault(key => !String.Equals(key, path, StringComparison.OrdinalIgnoreCase));
                    if (String.IsNullOrEmpty(partnerKey)) return;
                    partnerDoc = FindDocument(partnerKey);
                    if (partnerDoc == null) return;
                    secondaryDoc = partnerDoc;
                }
                var secondaryWindow = DocumentWindow(secondaryDoc);
                if (secondaryWindow == null)
                {
                    word.ActivateIfNeeded(secondaryDoc);
                    secondaryWindow = DocumentWindow(secondaryDoc);
                }
                if (secondaryWindow == null || !WorkspaceWindows.IsAlive(workspaceWindow)) return;
                try
                {
                    var secondaryHwnd = EnsureDetachedWindowVisible(secondaryDoc, secondaryWindow, false);
                    WorkspaceWindows.ArrangeSideBySide(workspaceWindow, secondaryHwnd);
                    placement = WorkspacePlacement.Capture(workspaceWindow) ?? placement;
                    WorkspaceWindows.BringToFront(secondaryHwnd);
                }
                finally { WordDocuments.Release(secondaryWindow); }
                RefreshTabsInPlace();
            }
            finally
            {
                WordDocuments.Release(partnerDoc);
                WordDocuments.Release(targetDoc);
            }
        }

        private int EnsureDetachedWindowVisible(object document, object targetWindow, bool cascade)
        {
            var hwnd = (int)((dynamic)targetWindow).Hwnd;
            if (hwnd == 0 || hwnd == workspaceWindow) return hwnd;
            windows.Detach(hwnd);
            try
            {
                EnsureDocumentWindowMounted(document, targetWindow, workspaceWindow, hwnd);
                if (!(bool)((dynamic)targetWindow).Visible)
                    ((dynamic)targetWindow).Visible = true;
            }
            finally { windows.Uncloak(hwnd); }
            if (cascade && WorkspaceWindows.IsAlive(workspaceWindow))
            {
                var work = Screen.FromHandle(new IntPtr(workspaceWindow)).WorkingArea;
                WorkspacePlacement.CascadeFrom(workspaceWindow, hwnd, work);
            }
            return hwnd;
        }

        private bool CloseFile(string path, bool quitWhenEmpty = false)
        {
            const int promptToSaveChanges = -2;
            const int closeCancelled = unchecked((int)0x800A1066);
            if (WorkspaceOpenDoc.IsProtectedKey(path))
            {
                object pvw = FindProtectedViewWindow(path);
                if (pvw == null) return true;
                var closedProtected = false;
                try
                {
                    ((dynamic)pvw).Close();
                    tabTracker.RecordClosed(path);
                    RefreshTabsInPlace();
                    closedProtected = true;
                }
                catch (COMException error)
                {
                    if (error.ErrorCode != closeCancelled) throw;
                    return false;
                }
                finally { WordDocuments.Release(pvw); }
                if (quitWhenEmpty && closedProtected) QuitIfNoDocumentsOpen();
                return true;
            }

            var document = FindDocument(path);
            if (document == null) return true;
            var closedRegular = false;
            closingWorkspaceDocument = true;
            try
            {
                var active = IsCurrentWorkspaceWindow(document);
                var saved = (bool)((dynamic)document).Saved;
                var openRegular = OpenRegularDocumentKeys();
                var attachedRegular = EnumerateOpenDocuments()
                    .Where(d => !d.IsProtectedView && !d.IsDetached)
                    .Select(d => d.Key)
                    .ToList();
                var nextCandidates = attachedRegular.Count > 1 ? attachedRegular : openRegular;
                if (!saved && !active)
                {
                    // Keep Word's save prompt on the document being closed.
                    OpenFile(path, workspaceFolder);
                    active = IsCurrentWorkspaceWindow(document);
                }
                else if (saved && active)
                {
                    var next = tabTracker.NextOpenAfterClosing(nextCandidates, path);
                    if (next != null)
                    {
                        ReattachIfDetached(next);
                        OpenFile(next, workspaceFolder);
                        active = false;
                    }
                }
                placement = WorkspacePlacement.Capture(workspaceWindow) ?? placement;
                var closingHwnd = workspaceWindow;
                var panes = Panes;
                if (WorkspaceWindows.IsAlive(workspaceWindow) && panes != null)
                    historyWidth = panes.VisibleHistoryWidth(workspaceWindow);
                WorkspaceWindows.SetTransitionsDisabled(closingHwnd, true);
                try { ((dynamic)document).Close(SaveChanges: promptToSaveChanges); }
                finally { WorkspaceWindows.RestoreTransitionsSoon(closingHwnd); }
                var remainingRegular = application == null ? new List<string>() : OpenRegularDocumentKeys();
                var closed = application == null || !remainingRegular.Contains(path, StringComparer.OrdinalIgnoreCase);
                if (closed)
                {
                    windows.PruneDetached();
                    tabTracker.RecordClosed(path);
                }
                if (closed && active && application != null)
                {
                    // Closing an unsaved active document destroys workspaceWindow while other
                    // tabs are still hidden; hand off immediately to the next open tab.
                    var attachedRemaining = EnumerateOpenDocuments()
                        .Where(d => !d.IsProtectedView && !d.IsDetached)
                        .Select(d => d.Key)
                        .ToList();
                    var next = tabTracker.NextOpenAfterClosing(attachedRemaining.Count > 0 ? attachedRemaining : remainingRegular, path);
                    if (next != null)
                    {
                        ReattachIfDetached(next);
                        OpenFile(next, workspaceFolder);
                    }
                    else Stop();
                }
                else if (panes != null && WorkspaceWindows.IsAlive(workspaceWindow))
                {
                    panes.RefreshWorkspaceTabs(workspaceWindow);
                }
                closedRegular = closed;
            }
            catch (COMException error)
            {
                if (error.ErrorCode != closeCancelled) throw;
                return false;
            }
            finally
            {
                closingWorkspaceDocument = false;
                WordDocuments.Release(document);
            }
            if (quitWhenEmpty && closedRegular) QuitIfNoDocumentsOpen();
            return closedRegular;
        }
    }
}
