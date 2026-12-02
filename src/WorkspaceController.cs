using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace WordGit
{
    // Pure tab/history state machine: preserves open order separately from most-recently-closed
    // (MRU) history so reopening appends cleanly and closing moves the file to the top of history.
    internal sealed class WorkspaceTabTracker
    {
        private readonly List<string> openOrder = new List<string>();
        private readonly List<string> history = new List<string>();
        private readonly Func<string[]> loadHistory;
        private readonly Action<IEnumerable<string>> saveHistory;
        private readonly int maxHistory;
        private bool loaded;

        internal WorkspaceTabTracker(Func<string[]> loadHistory, Action<IEnumerable<string>> saveHistory, int maxHistory = WorkspacePreferences.MaxHistory)
        {
            this.loadHistory = loadHistory;
            this.saveHistory = saveHistory;
            this.maxHistory = maxHistory;
        }

        internal static bool IsWorkspaceDocument(string path)
        {
            return !String.IsNullOrEmpty(path) && !AppPaths.IsSessionFile(path);
        }

        internal static bool CanReopen(string path)
        {
            return !String.IsNullOrEmpty(path) &&
                (path.StartsWith("https://", StringComparison.OrdinalIgnoreCase) || Path.IsPathRooted(path));
        }

        private void EnsureLoaded()
        {
            if (loaded) return;
            loaded = true;
            if (loadHistory == null) return;
            foreach (var item in loadHistory())
            {
                if (CanReopen(item) && !history.Contains(item, StringComparer.OrdinalIgnoreCase))
                {
                    history.Add(item);
                    if (history.Count >= maxHistory) break;
                }
            }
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
            EnsureLoaded();
            if (history.RemoveAll(existing => String.Equals(existing, path, StringComparison.OrdinalIgnoreCase)) > 0)
                Persist();
        }

        internal void RecordClosed(string path)
        {
            openOrder.RemoveAll(candidate => String.Equals(candidate, path, StringComparison.OrdinalIgnoreCase));
            if (!CanReopen(path)) return;
            EnsureLoaded();
            history.RemoveAll(existing => String.Equals(existing, path, StringComparison.OrdinalIgnoreCase));
            history.Insert(0, path);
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
            EnsureLoaded();
            var openList = openFiles.Where(IsWorkspaceDocument).ToList();
            var open = new HashSet<string>(openList, StringComparer.OrdinalIgnoreCase);
            if (openOrder.Count == 0 && IsWorkspaceDocument(activeFile) && open.Contains(activeFile))
                openOrder.Add(activeFile);

            var historyChanged = false;
            for (var index = openOrder.Count - 1; index >= 0; index--)
            {
                var previous = openOrder[index];
                if (open.Contains(previous)) continue;
                openOrder.RemoveAt(index);
                if (CanReopen(previous))
                {
                    history.RemoveAll(existing => String.Equals(existing, previous, StringComparison.OrdinalIgnoreCase));
                    history.Insert(0, previous);
                    historyChanged = true;
                }
            }
            foreach (var path in openList)
            {
                if (!openOrder.Contains(path, StringComparer.OrdinalIgnoreCase))
                    openOrder.Add(path);
                if (history.RemoveAll(existing => String.Equals(existing, path, StringComparison.OrdinalIgnoreCase)) > 0)
                    historyChanged = true;
            }
            if (historyChanged) Persist();

            var tabs = new List<WorkspaceTab>();
            foreach (var path in openOrder)
                tabs.Add(new WorkspaceTab(path, true));
            var closed = history.Where(path => CanReopen(path) && !open.Contains(path)).ToList();
            if (closed.Count > 0)
            {
                tabs.Add(WorkspaceTab.Section("最近关闭"));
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
        private static readonly string[] WordExtensions = { ".docx", ".doc", ".docm", ".rtf", ".odt" };
        private static readonly string[] ReferenceExtensions = { ".xlsx", ".xls", ".pptx", ".ppt", ".pdf", ".png", ".jpg", ".jpeg", ".gif", ".webp", ".bmp", ".txt", ".md", ".csv" };

        private readonly dynamic application;
        private readonly WordDocuments word;
        private readonly Func<TaskPanes> panesProvider;
        private readonly OperationTracker operations;
        private readonly Action<Action> guard;
        private readonly Action<object, int?> showHistory;
        private readonly Action<string, bool> showProjectForFolder;
        private readonly WorkspaceWindows windows = new WorkspaceWindows();
        private readonly WorkspaceTabTracker tabTracker = new WorkspaceTabTracker(WorkspacePreferences.LoadHistory, WorkspacePreferences.SaveHistory);

        private string workspaceFolder;
        private int workspaceWindow;
        private bool workspaceSwitching;
        private bool workspaceClosePending;
        private bool closingWorkspaceDocument;
        private WorkspaceCloseTrigger closeTrigger;
        private WorkspacePlacement placement;
        private int? historyWidth;
        private Dictionary<string, WorkspaceListing> entries = new Dictionary<string, WorkspaceListing>(StringComparer.OrdinalIgnoreCase);
        private HashSet<string> expandedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private System.Windows.Forms.Timer followTimer;
        private Action<object> documentOpened;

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

        internal void Attach()
        {
            if (word == null || word.IsWpsHost) return;
            closeTrigger = new WorkspaceCloseTrigger(QueueWindowClose);
            followTimer = new System.Windows.Forms.Timer { Interval = 120 };
            followTimer.Tick += Follow;
            documentOpened = document =>
            {
                var panes = Panes;
                if (workspaceWindow == 0 || panes == null) return;
                try
                {
                    if (panes.WorkspaceVisible(workspaceWindow))
                        tabTracker.RecordOpened((string)((dynamic)document).FullName);
                }
                catch (COMException error) { AppPaths.LogError("record workspace document: " + error); }
            };
            try { ComEventsHelper.Combine((object)application, WordEvents, DocumentOpen, documentOpened); }
            catch (COMException error) { AppPaths.LogError("subscribe workspace open: " + error); documentOpened = null; }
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
            if (followTimer != null) { followTimer.Dispose(); followTimer = null; }
        }

        internal void Stop()
        {
            if (followTimer != null) followTimer.Stop();
            if (closeTrigger != null) closeTrigger.Watch(0);
            windows.Restore((object)application);
            workspaceWindow = 0;
            placement = null;
            historyWidth = null;
        }

        internal void ShowDefault()
        {
            Show(workspaceFolder ?? InitialWorkspace());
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

        internal void OpenDocumentInHost(string path)
        {
            if (String.IsNullOrEmpty(path)) return;
            var panes = Panes;
            if (workspaceWindow != 0 && panes != null && panes.WorkspaceVisible(workspaceWindow))
                OpenFile(path, workspaceFolder);
            else
                word.Open(path, false);
        }

        internal string CurrentDocumentFolder()
        {
            var path = SafeActiveFile();
            if (String.IsNullOrWhiteSpace(path) || path.Contains("://") || !Path.IsPathRooted(path)) return null;
            var folder = Path.GetDirectoryName(path);
            return !String.IsNullOrEmpty(folder) && Directory.Exists(folder) ? folder : null;
        }

        private string InitialWorkspace()
        {
            var currentFolder = CurrentDocumentFolder();
            if (!String.IsNullOrEmpty(currentFolder))
            {
                for (var folder = new DirectoryInfo(currentFolder); folder != null; folder = folder.Parent)
                    if (File.Exists(Path.Combine(folder.FullName, ".wordgit"))) return folder.FullName;
            }
            var saved = WorkspacePreferences.LastFolder;
            if (!String.IsNullOrEmpty(saved) && Directory.Exists(saved)) return saved;
            return currentFolder;
        }

        private void Follow(object sender, EventArgs args)
        {
            if (workspaceSwitching) return;
            try
            {
                var panes = Panes;
                if (panes == null || workspaceWindow == 0 || (int)application.Windows.Count == 0 ||
                    !panes.WorkspaceVisible(workspaceWindow))
                {
                    Stop();
                    if (panes != null) panes.HideWorkspaces();
                    return;
                }
                var next = (int)application.ActiveWindow.Hwnd;
                if (next == workspaceWindow)
                {
                    historyWidth = panes.VisibleHistoryWidth(next);
                    placement = WorkspacePlacement.Capture(next) ?? placement;
                    return;
                }
                var path = ActiveFile();
                if (operations.Count != 0 || !WorkspaceTabTracker.IsWorkspaceDocument(path)) return;
                workspaceSwitching = true;
                try
                {
                    if (placement != null) placement.Apply(next, true);
                    Show(workspaceFolder, true);
                }
                finally { workspaceSwitching = false; }
            }
            catch (Exception error)
            {
                Stop();
                AppPaths.LogError("follow workspace: " + error);
            }
        }

        private string ActiveFile()
        {
            object document = application.ActiveDocument;
            try { return (string)((dynamic)document).FullName; }
            finally { WordDocuments.Release(document); }
        }

        private string SafeActiveFile()
        {
            try { return application != null && (int)application.Documents.Count > 0 ? ActiveFile() : null; }
            catch (COMException) { return null; }
        }

        private bool IsCurrentWorkspaceWindow(object document)
        {
            if (document == null || !WorkspaceWindows.IsAlive(workspaceWindow)) return false;
            object window = null;
            try
            {
                window = ((dynamic)document).ActiveWindow;
                return window != null && (int)((dynamic)window).Hwnd == workspaceWindow && (bool)((dynamic)window).Visible;
            }
            catch (COMException) { return false; }
            finally { WordDocuments.Release(window); }
        }

        internal void Show(string folder, bool switching = false)
        {
            var panes = Panes;
            if (panes == null || application.Windows.Count == 0)
                throw new InvalidOperationException("请先新建或打开一个 Word 窗口。");
            object editor = application.ActiveWindow;
            try
            {
                Bind(folder, editor, null);
                if (switching) ApplyHistory(editor);
                else historyWidth = panes.VisibleHistoryWidth(workspaceWindow);
                UpdateWindows(switching);
            }
            finally { WordDocuments.Release(editor); }
        }

        private static WorkspaceListing ReadListing(string path)
        {
            var response = ServiceClient.Connect().Call("workspace/list", ServiceClient.Args("folder", path));
            var items = Json.Array(response, "entries")
                .OfType<Dictionary<string, object>>().Select(item => new WorkspaceEntry
                {
                    Name = Json.String(item, "name"),
                    Path = Json.String(item, "path"),
                    Directory = Json.Bool(item, "directory"),
                    GitState = Json.String(item, "gitState"),
                    Ahead = Json.Int(item, "ahead"),
                    Behind = Json.Int(item, "behind"),
                }).ToArray();
            var projectObj = Json.Object(response, "project");
            var project = projectObj == null ? null : new WorkspaceProjectSummary
            {
                Root = Json.String(projectObj, "root"),
                Url = Json.String(projectObj, "url"),
                MissingCount = Json.Int(projectObj, "missingCount"),
            };
            return new WorkspaceListing
            {
                Entries = items,
                Truncated = Json.Bool(response, "truncated"),
                Limit = Json.Int(response, "limit"),
                Total = Json.Int(response, "total"),
                Project = project,
            };
        }

        private void Bind(string folder, object editor, string incomingDocument)
        {
            var panes = Panes;
            if (!String.Equals(workspaceFolder, folder, StringComparison.OrdinalIgnoreCase))
            {
                expandedFolders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                entries = new Dictionary<string, WorkspaceListing>(StringComparer.OrdinalIgnoreCase);
            }
            workspaceFolder = folder;
            if (!String.IsNullOrEmpty(folder)) WorkspacePreferences.LastFolder = folder;
            var host = new WorkspaceHost
            {
                ReadFolder = ReadListing,
                ReadTabs = () => tabTracker.Sync(OpenWordFiles(), SafeActiveFile()),
                ActiveFile = ActiveFile,
                OpenFile = (path, root) => guard(() => OpenFile(path, root)),
                CloseFile = path => guard(() => CloseFile(path)),
                RemoveHistory = tabTracker.RemoveHistory,
                ClearHistory = tabTracker.ClearHistory,
                SelectFolder = path => guard(() => Show(path)),
                OpenProject = (projectFolder, isProject) => guard(() => showProjectForFolder(projectFolder, isProject)),
                PickDocument = () => guard(PickDocument),
                RefreshTree = () => guard(RefreshTree),
            };
            workspaceWindow = panes.ShowWorkspace(editor, workspaceWindow,
                pane => pane.Configure(folder, expandedFolders, entries, host, incomingDocument));
        }

        private void UpdateWindows(bool switching)
        {
            if (followTimer == null) return;
            var panes = Panes;
            // Word can apply the destination window's layout again on activation.
            panes.RestoreDocking(workspaceWindow);
            if (switching) WorkspaceWindows.PaintReadyWindow(workspaceWindow);
            windows.Display((object)application, workspaceWindow);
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

        private IEnumerable<string> OpenWordFiles()
        {
            dynamic documents = application.Documents;
            try
            {
                for (int i = 1; i <= (int)documents.Count; i++)
                {
                    object document = documents.Item(i);
                    string path;
                    try { path = (string)((dynamic)document).FullName; }
                    finally { WordDocuments.Release(document); }
                    if (WorkspaceTabTracker.IsWorkspaceDocument(path)) yield return path;
                }
            }
            finally { WordDocuments.Release((object)documents); }
        }

        private void PickDocument()
        {
            using (var picker = new OpenFileDialog { Title = "打开文档",
                Filter = "文字文档|*" + String.Join(";*", WordExtensions) })
                if (picker.ShowDialog(word.Owner) == DialogResult.OK)
                    OpenFile(picker.FileName, workspaceFolder);
        }

        private void OpenFile(string path, string folder)
        {
            var selected = FindDocument(path);
            if (selected != null && IsCurrentWorkspaceWindow(selected))
            {
                WordDocuments.Release(selected);
                return;
            }
            if (selected == null)
            {
                var remoteDocument = path.StartsWith("https://", StringComparison.OrdinalIgnoreCase);
                if (!remoteDocument && !File.Exists(path)) throw new FileNotFoundException("找不到文件。", path);
                var extension = Path.GetExtension(path);
                if (!remoteDocument && ReferenceExtensions.Contains(extension, StringComparer.OrdinalIgnoreCase))
                {
                    using (System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true })) { }
                    return;
                }
                if (!remoteDocument && !IsWordFile(path))
                    throw new InvalidOperationException("不支持在项目管理中打开这种文件。");
            }

            workspaceSwitching = true;
            var switched = false;
            try
            {
                var panes = Panes;
                if (panes != null && WorkspaceWindows.IsAlive(workspaceWindow))
                    historyWidth = panes.VisibleHistoryWidth(workspaceWindow);
                if (selected == null)
                {
                    // Open hidden before covering the screen so any Word prompt (password, recovery)
                    // is never hidden behind the transition frame.
                    selected = word.Open(path, false, visible: false);
                }
                if (WorkspaceWindows.IsAlive(workspaceWindow))
                    windows.HoldCurrentFrame(workspaceWindow, WorkspacePlacement.Capture(workspaceWindow));
                ActivateDocument(selected, path, folder);
                switched = true;
                windows.ReleaseCurrentFrameAfterPaint();
            }
            catch
            {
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
            var currentPlacement = WorkspacePlacement.Capture(workspaceWindow) ?? placement;
            object targetWindow = ((dynamic)document).ActiveWindow;
            try
            {
                var hwnd = (int)((dynamic)targetWindow).Hwnd;
                if (!(bool)((dynamic)targetWindow).Visible)
                {
                    // A newly opened document was hidden by Documents.Open, not by Display.
                    windows.TrackHiddenTarget(targetWindow);
                    if (currentPlacement != null) currentPlacement.Apply(hwnd, false);
                }
                Bind(folder, targetWindow, path);
                ApplyHistory(targetWindow);
                windows.Reveal(targetWindow);
                word.ActivateIfNeeded(document);
                if (currentPlacement != null) currentPlacement.Apply(hwnd, true);
                UpdateWindows(true);
            }
            finally { WordDocuments.Release(targetWindow); }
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
            dynamic documents = application.Documents;
            try
            {
                for (int i = 1; i <= (int)documents.Count; i++)
                {
                    object candidate = documents.Item(i);
                    var matched = false;
                    try
                    {
                        matched = String.Equals((string)((dynamic)candidate).FullName, path, StringComparison.OrdinalIgnoreCase);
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

        private bool QueueWindowClose(int handle)
        {
            if (closingWorkspaceDocument || workspaceSwitching || operations.Count != 0 || workspaceWindow != handle || word == null)
                return false;
            if (workspaceClosePending) return true;
            try
            {
                var panes = Panes;
                if (panes == null || !panes.WorkspaceVisible(handle)) return false;
                var tabs = OpenWordFiles().Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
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
            if (application != null && (int)application.Documents.Count == 0)
            {
                Stop();
                application.Quit();
            }
        }

        private bool CloseFile(string path)
        {
            const int promptToSaveChanges = -2;
            const int closeCancelled = unchecked((int)0x800A1066);
            var document = FindDocument(path);
            if (document == null) return true;
            closingWorkspaceDocument = true;
            try
            {
                var active = IsCurrentWorkspaceWindow(document) ||
                    String.Equals(path, SafeActiveFile(), StringComparison.OrdinalIgnoreCase);
                var saved = (bool)((dynamic)document).Saved;
                if (!saved && !active)
                {
                    // Keep Word's save prompt on the document being closed.
                    OpenFile(path, workspaceFolder);
                    active = true;
                }
                else if (saved && active)
                {
                    var next = tabTracker.NextOpenAfterClosing(OpenWordFiles(), path);
                    if (next != null)
                    {
                        OpenFile(next, workspaceFolder);
                        active = false;
                    }
                }
                placement = WorkspacePlacement.Capture(workspaceWindow) ?? placement;
                var panes = Panes;
                if (WorkspaceWindows.IsAlive(workspaceWindow) && panes != null)
                    historyWidth = panes.VisibleHistoryWidth(workspaceWindow);
                ((dynamic)document).Close(SaveChanges: promptToSaveChanges);
                var closed = application == null || !OpenWordFiles().Contains(path, StringComparer.OrdinalIgnoreCase);
                if (closed) tabTracker.RecordClosed(path);
                if (closed && active && application != null)
                {
                    // Closing an unsaved active document destroys workspaceWindow while other
                    // tabs are still hidden; hand off immediately to the next open tab.
                    var next = tabTracker.NextOpenAfterClosing(OpenWordFiles(), path);
                    if (next != null) OpenFile(next, workspaceFolder);
                    else Stop();
                }
                else if (panes != null && WorkspaceWindows.IsAlive(workspaceWindow))
                {
                    panes.RefreshWorkspaceTabs(workspaceWindow);
                }
                return closed;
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
        }
    }
}
