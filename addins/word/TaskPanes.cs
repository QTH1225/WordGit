using System;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;

namespace WordGit
{
    [ComImport, Guid("000C033D-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    public interface ICTPFactory
    {
        [DispId(1)]
        [return: MarshalAs(UnmanagedType.Interface)]
        object CreateCTP([MarshalAs(UnmanagedType.BStr)] string controlId, [MarshalAs(UnmanagedType.BStr)] string title,
            [MarshalAs(UnmanagedType.Struct)] object window);
    }

    [ComImport, Guid("000C033E-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsDual)]
    public interface ICustomTaskPaneConsumer
    {
        [DispId(1)] void CTPFactoryAvailable([MarshalAs(UnmanagedType.Interface)] ICTPFactory factory);
    }

    internal sealed class TaskPanes : IDisposable
    {
        private const int DockLeft = 0;
        private const int DockTop = 1;
        private const int DockRight = 2;
        private const int DockUnrestricted = 0;
        private const int DockLocked = 1;
        private readonly ICTPFactory factory;
        private readonly Dictionary<int, Pane> panes = new Dictionary<int, Pane>();
        private readonly Dictionary<int, object> workspaces = new Dictionary<int, object>();
        private readonly Dictionary<int, WordTopTabBarHost> topTabHosts = new Dictionary<int, WordTopTabBarHost>();
        private readonly Dictionary<int, object> topTabPanes = new Dictionary<int, object>();

        private static int WorkspaceDockPosition
        {
            get { return SharedSettings.ReadWorkspaceDock() == "right" ? DockRight : DockLeft; }
        }

        private static int HistoryDockPosition
        {
            get { return SharedSettings.ReadHistoryDock() == "left" ? DockLeft : DockRight; }
        }

        private static bool IsUsableCtp(object ctp)
        {
            if (ctp == null) return false;
            try
            {
                var ctrl = ((dynamic)ctp).ContentControl as System.Windows.Forms.Control;
                if (ctrl != null && ctrl.IsDisposed) return false;
                var ignored = (bool)((dynamic)ctp).Visible;
                return true;
            }
            catch (COMException) { return false; }
            catch (InvalidComObjectException) { return false; }
        }

        internal int ShowWorkspace(object window, int previous, Action<WorkspacePane> bind)
        {
            Prune();
            var dock = WorkspaceDockPosition;
            var handle = (int)((dynamic)window).Hwnd;
            object workspace;
            if (workspaces.TryGetValue(handle, out workspace) && !IsUsableCtp(workspace))
            {
                workspaces.Remove(handle);
                Delete(workspace);
                WordDocuments.Release(workspace);
                workspace = null;
            }
            if (!workspaces.TryGetValue(handle, out workspace))
            {
                workspace = factory.CreateCTP(WorkspacePane.ProgId, UiText.WorkspaceTitle, window);
                try
                {
                    dynamic native = workspace;
                    native.Visible = false;
                    PinDock(workspace, dock);
                    native.Width = 340;
                    workspaces.Add(handle, workspace);
                }
                catch
                {
                    Delete(workspace);
                    WordDocuments.Release(workspace);
                    throw;
                }
            }
            dynamic target = workspace;
            object source;
            if (previous != handle && workspaces.TryGetValue(previous, out source))
            {
                var width = (int)((dynamic)source).Width;
                if ((int)target.Width != width) target.Width = width;
            }
            bind((WorkspacePane)target.ContentControl);
            ShowDocked(workspace, dock);
            return handle;
        }

        private object CreateTopTabsCtp(object window)
        {
            foreach (var blankTitle in new[] { " ", "\u00A0" })
            {
                try { return factory.CreateCTP(TopTabsPane.ProgId, blankTitle, window); }
                catch (ArgumentException) { }
                catch (COMException) { }
            }
            return factory.CreateCTP(TopTabsPane.ProgId, UiText.WorkspaceTopTabsTitle, window);
        }

        private static void EnsureTopTabsHeight(dynamic native, TopTabsPane control)
        {
            var font = control == null ? null : control.Font;
            var targetHeight = TopTabsPane.RecommendedBarHeight(font) + 36;
            try { if ((int)native.Height < targetHeight) native.Height = targetHeight; }
            catch (Exception) { }
        }

        internal int ShowTopTabs(object window, Action<TopTabsPane> bind)
        {
            Prune();
            var handle = (int)((dynamic)window).Hwnd;
            var hwndPtr = new IntPtr(handle);
            WordTopTabBarHost topHost;
            if (topTabHosts.TryGetValue(handle, out topHost) || WordTopTabBarHost.CanHost(hwndPtr))
            {
                if (topHost == null)
                {
                    topHost = new WordTopTabBarHost(hwndPtr);
                    topTabHosts.Add(handle, topHost);
                }
                bind(topHost.Control);
                topHost.Show();
                return handle;
            }

            object topPane;
            if (topTabPanes.TryGetValue(handle, out topPane) && !IsUsableCtp(topPane))
            {
                topTabPanes.Remove(handle);
                Delete(topPane);
                WordDocuments.Release(topPane);
                topPane = null;
            }
            if (!topTabPanes.TryGetValue(handle, out topPane))
            {
                topPane = CreateTopTabsCtp(window);
                try
                {
                    dynamic native = topPane;
                    try { native.Visible = false; } catch (COMException) { }
                    PinDock(topPane, DockTop);
                    var initialControl = native.ContentControl as TopTabsPane;
                    try { native.Height = TopTabsPane.RecommendedBarHeight(initialControl == null ? null : initialControl.Font) + 36; } catch (Exception) { }
                    topTabPanes.Add(handle, topPane);
                }
                catch
                {
                    Delete(topPane);
                    WordDocuments.Release(topPane);
                    throw;
                }
            }
            dynamic target = topPane;
            var control = (TopTabsPane)target.ContentControl;
            bind(control);
            ShowDocked(topPane, DockTop);
            EnsureTopTabsHeight(target, control);
            return handle;
        }

        internal void RestoreDocking(int handle)
        {
            object workspace;
            if (workspaces.TryGetValue(handle, out workspace)) PinDock(workspace, WorkspaceDockPosition);
            WordTopTabBarHost topHost;
            if (topTabHosts.TryGetValue(handle, out topHost)) topHost.EnsureAttachedAndLayout();
            object topPane;
            if (topTabPanes.TryGetValue(handle, out topPane)) PinDock(topPane, DockTop);
            Pane pane;
            if (panes.TryGetValue(handle, out pane)) PinDock((object)pane.Native, HistoryDockPosition);
        }

        // Forces synchronous layout and painting of all docked surfaces on a destination window while
        // it is still DWM-cloaked, so the first composited frame already has stable sidebars and tabs.
        internal void FlushPaint(int handle)
        {
            if (handle == 0 || !IsWindow(new IntPtr(handle))) return;
            object workspace;
            if (workspaces.TryGetValue(handle, out workspace))
            {
                try
                {
                    var control = ((dynamic)workspace).ContentControl as WorkspacePane;
                    if (control != null && !control.IsDisposed)
                    {
                        control.PerformLayout();
                        control.Refresh();
                        control.Update();
                    }
                }
                catch (COMException) { }
                catch (InvalidComObjectException) { }
            }
            WordTopTabBarHost topHost;
            if (topTabHosts.TryGetValue(handle, out topHost) && !topHost.Control.IsDisposed)
            {
                topHost.EnsureAttachedAndLayout();
                topHost.Control.PerformLayout();
                topHost.Control.Refresh();
                topHost.Control.Update();
            }
            object topPane;
            if (topTabPanes.TryGetValue(handle, out topPane))
            {
                try
                {
                    var control = ((dynamic)topPane).ContentControl as TopTabsPane;
                    if (control != null && !control.IsDisposed)
                    {
                        control.PerformLayout();
                        control.Refresh();
                        control.Update();
                    }
                }
                catch (COMException) { }
                catch (InvalidComObjectException) { }
            }
            Pane pane;
            if (panes.TryGetValue(handle, out pane) && !pane.Control.IsDisposed)
            {
                pane.Control.PerformLayout();
                pane.Control.Refresh();
                pane.Control.Update();
            }
        }

        internal void ApplyLayoutSettings()
        {
            Prune();
            var wsDock = WorkspaceDockPosition;
            var histDock = HistoryDockPosition;
            var topMode = SharedSettings.ReadTabsPosition() == "top";
            foreach (var workspace in workspaces.Values)
            {
                try
                {
                    PinDock(workspace, wsDock);
                    ((WorkspacePane)((dynamic)workspace).ContentControl).ApplyLayoutFromSettings(true);
                }
                catch (COMException) { }
                catch (InvalidComObjectException) { }
            }
            foreach (var pane in panes.Values)
            {
                try
                {
                    PinDock((object)pane.Native, histDock);
                    if (!pane.Control.IsDisposed) pane.Control.ApplyLayoutFromSettings(true);
                }
                catch (COMException) { }
                catch (InvalidComObjectException) { }
            }
            foreach (var topHost in topTabHosts.Values)
            {
                if (!topMode) topHost.Hide();
                else topHost.Show();
            }
            foreach (var topPane in topTabPanes.Values)
            {
                try
                {
                    if (!topMode) ((dynamic)topPane).Visible = false;
                    else PinDock(topPane, DockTop);
                }
                catch (COMException) { }
                catch (InvalidComObjectException) { }
            }
        }

        private static void ShowDocked(object pane, int position)
        {
            dynamic native = pane;
            PinDock(pane, position);
            if (!(bool)native.Visible) native.Visible = true;
            // Word can restore a saved pane position when the pane becomes visible.
            PinDock(pane, position);
        }

        private static void PinDock(object pane, int position)
        {
            dynamic native = pane;
            if ((int)native.DockPosition != position)
            {
                native.DockPositionRestrict = DockUnrestricted;
                native.DockPosition = position;
            }
            if ((int)native.DockPositionRestrict != DockLocked)
                native.DockPositionRestrict = DockLocked;
        }

        internal void RefreshWorkspaceTabs(int handle)
        {
            Prune();
            if (!IsWindow(new IntPtr(handle))) return;
            object workspace;
            if (workspaces.TryGetValue(handle, out workspace))
                ((WorkspacePane)((dynamic)workspace).ContentControl).RefreshExternal();
            WordTopTabBarHost topHost;
            if (topTabHosts.TryGetValue(handle, out topHost) && !topHost.Control.IsDisposed)
                topHost.Control.RefreshExternal();
            object topPane;
            if (topTabPanes.TryGetValue(handle, out topPane))
                ((TopTabsPane)((dynamic)topPane).ContentControl).RefreshExternal();
        }

        internal void RefreshWorkspaceTree(int handle)
        {
            Prune();
            object workspace;
            if (IsWindow(new IntPtr(handle)) && workspaces.TryGetValue(handle, out workspace))
                ((WorkspacePane)((dynamic)workspace).ContentControl).ReloadTreeInPlace();
        }

        internal void RevealWorkspaceFile(int handle, string filePath)
        {
            Prune();
            object workspace;
            if (IsWindow(new IntPtr(handle)) && workspaces.TryGetValue(handle, out workspace))
                ((WorkspacePane)((dynamic)workspace).ContentControl).RevealFileInTree(filePath);
        }

        internal bool IsWorkspaceOpen(int handle)
        {
            object workspace;
            return IsWindow(new IntPtr(handle)) && workspaces.TryGetValue(handle, out workspace) && (bool)((dynamic)workspace).Visible;
        }

        internal bool IsTopTabsOpen(int handle)
        {
            if (!IsWindow(new IntPtr(handle))) return false;
            WordTopTabBarHost topHost;
            if (topTabHosts.TryGetValue(handle, out topHost) && topHost.IsVisible) return true;
            object topPane;
            return topTabPanes.TryGetValue(handle, out topPane) && (bool)((dynamic)topPane).Visible;
        }

        internal bool WorkspaceVisible(int handle)
        {
            // Closing a document can destroy its pane before the next window is activated.
            if (!IsWindow(new IntPtr(handle))) return true;
            return IsWorkspaceOpen(handle);
        }

        internal bool TopTabsVisible(int handle)
        {
            if (!IsWindow(new IntPtr(handle))) return true;
            return IsTopTabsOpen(handle);
        }

        internal bool AnyTabSurfaceVisible(int handle)
        {
            if (!IsWindow(new IntPtr(handle))) return true;
            return IsWorkspaceOpen(handle) || IsTopTabsOpen(handle);
        }

        internal void HideWorkspace(int handle)
        {
            object workspace;
            if (workspaces.TryGetValue(handle, out workspace))
            {
                try { if ((bool)((dynamic)workspace).Visible) ((dynamic)workspace).Visible = false; }
                catch (COMException) { }
            }
        }

        internal void HideWorkspaces()
        {
            Prune();
            foreach (var workspace in workspaces.Values) ((dynamic)workspace).Visible = false;
        }

        internal void HideTopTabs()
        {
            Prune();
            foreach (var topHost in topTabHosts.Values) topHost.Hide();
            foreach (var topPane in topTabPanes.Values)
            {
                try { ((dynamic)topPane).Visible = false; }
                catch (COMException) { }
            }
        }

        private sealed class Pane
        {
            public dynamic Native;
            public HistoryPane Control;
            public bool NeedsRefresh;
        }

        public TaskPanes(ICTPFactory factory) { this.factory = factory; }

        public void Show(object window, string documentPath, Func<Task<HistoryPaneData>> load,
            Action<string, HistoryAction, string, string> openVersion, int? width = null)
        {
            Prune();
            var dock = HistoryDockPosition;
            var handle = (int)((dynamic)window).Hwnd;
            Pane pane;
            if (panes.TryGetValue(handle, out pane) && !IsUsableCtp((object)pane.Native))
            {
                panes.Remove(handle);
                if (!pane.Control.IsDisposed) pane.Control.Detach();
                Delete((object)pane.Native);
                WordDocuments.Release((object)pane.Native);
                pane = null;
            }
            if (!panes.TryGetValue(handle, out pane))
            {
                dynamic native = factory.CreateCTP(HistoryPane.ProgId, UiText.PaneTitle, window);
                try
                {
                    // Keep the host from exposing an unpainted pane while the control is built.
                    try { native.Visible = false; }
                    catch (COMException) { }
                    var control = (HistoryPane)native.ContentControl;
                    PinDock((object)native, dock);
                    native.Width = width ?? 420;
                    pane = new Pane { Native = native, Control = control };
                    control.BindAsync(load, openVersion);
                    panes.Add(handle, pane);
                }
                catch
                {
                    Delete(native);
                    throw;
                }
            }
            if (width.HasValue && (int)pane.Native.Width != width.Value) pane.Native.Width = width.Value;
            if (!pane.NeedsRefresh && pane.Control.CanReuse(documentPath))
            {
                ShowDocked((object)pane.Native, dock);
                return;
            }
            pane.NeedsRefresh = false;
            pane.Control.PrepareForShow(documentPath);
            ShowDocked((object)pane.Native, dock);
            // Paint the single loading surface before posting the background-load callback.
            pane.Control.Refresh();
            pane.Control.Update();
            // Return to Word's message loop so the docked pane can paint before loading.
            pane.Control.QueueReload();
        }

        internal int? VisibleHistoryWidth(int handle)
        {
            Pane pane;
            if (!panes.TryGetValue(handle, out pane) || pane.Control.IsDisposed || !IsWindow(new IntPtr(handle))) return null;
            return (bool)pane.Native.Visible ? (int?)pane.Native.Width : null;
        }

        internal void HideHistory(int handle)
        {
            Pane pane;
            if (panes.TryGetValue(handle, out pane) && (bool)pane.Native.Visible) pane.Native.Visible = false;
        }

        public string VisiblePath(object window)
        {
            Pane pane;
            return panes.TryGetValue((int)((dynamic)window).Hwnd, out pane) && (bool)pane.Native.Visible ? pane.Control.DocumentPath : null;
        }

        public bool Refresh(object window)
        {
            Prune();
            Pane pane;
            return panes.TryGetValue((int)((dynamic)window).Hwnd, out pane) && Refresh(pane);
        }

        internal void RefreshDocument(string documentPath)
        {
            Prune();
            foreach (var pane in panes.Values)
                if (String.Equals(pane.Control.DocumentPath, documentPath, StringComparison.OrdinalIgnoreCase))
                    Refresh(pane);
        }

        internal void RefreshThemes()
        {
            Prune();
            foreach (var pane in panes.Values)
                if (!pane.Control.IsDisposed) pane.Control.RefreshTheme();
            foreach (var workspace in workspaces.Values)
            {
                try { ((WorkspacePane)((dynamic)workspace).ContentControl).RefreshTheme(); }
                catch (COMException) { }
                catch (InvalidComObjectException) { }
            }
            foreach (var topHost in topTabHosts.Values)
            {
                if (!topHost.Control.IsDisposed) topHost.Control.RefreshTheme();
            }
            foreach (var topPane in topTabPanes.Values)
            {
                try { ((TopTabsPane)((dynamic)topPane).ContentControl).RefreshTheme(); }
                catch (COMException) { }
                catch (InvalidComObjectException) { }
            }
        }

        // Tears down existing custom task panes so they can be recreated with fresh localized
        // titles, buttons, tooltips, and menus after an in-session language change.
        internal void ResetAll()
        {
            foreach (var pane in panes.Values)
            {
                if (!pane.Control.IsDisposed) pane.Control.Detach();
                Delete((object)pane.Native);
                WordDocuments.Release((object)pane.Native);
            }
            panes.Clear();
            foreach (var workspace in workspaces.Values)
            {
                Delete(workspace);
                WordDocuments.Release(workspace);
            }
            workspaces.Clear();
            foreach (var topHost in topTabHosts.Values) topHost.Dispose();
            topTabHosts.Clear();
            foreach (var topPane in topTabPanes.Values)
            {
                Delete(topPane);
                WordDocuments.Release(topPane);
            }
            topTabPanes.Clear();
        }

        private static bool Refresh(Pane pane)
        {
            if (!(bool)pane.Native.Visible)
            {
                pane.NeedsRefresh = true;
                return false;
            }
            pane.Control.Reload();
            return true;
        }

        public void Dispose()
        {
            foreach (var pane in panes.Values) Delete(pane.Native);
            panes.Clear();
            foreach (var workspace in workspaces.Values)
            {
                Delete(workspace);
                WordDocuments.Release(workspace);
            }
            workspaces.Clear();
            foreach (var topHost in topTabHosts.Values) topHost.Dispose();
            topTabHosts.Clear();
            foreach (var topPane in topTabPanes.Values)
            {
                Delete(topPane);
                WordDocuments.Release(topPane);
            }
            topTabPanes.Clear();
        }

        private void Prune()
        {
            foreach (var handle in workspaces.Keys.Where(handle => !IsWindow(new IntPtr(handle))).ToArray())
            {
                var workspace = workspaces[handle];
                workspaces.Remove(handle);
                Delete(workspace);
                WordDocuments.Release(workspace);
            }
            foreach (var handle in topTabHosts.Keys.Where(handle => !IsWindow(new IntPtr(handle))).ToArray())
            {
                var topHost = topTabHosts[handle];
                topTabHosts.Remove(handle);
                topHost.Dispose();
            }
            foreach (var handle in topTabPanes.Keys.Where(handle => !IsWindow(new IntPtr(handle))).ToArray())
            {
                var topPane = topTabPanes[handle];
                topTabPanes.Remove(handle);
                Delete(topPane);
                WordDocuments.Release(topPane);
            }
            foreach (var handle in panes.Where(entry => entry.Value.Control.IsDisposed || !IsWindow(new IntPtr(entry.Key))).Select(entry => entry.Key).ToArray())
            {
                var pane = panes[handle];
                panes.Remove(handle);
                // Stop the pane's timers and drop its document references before the host goes.
                if (!pane.Control.IsDisposed) pane.Control.Detach();
                Delete(pane.Native);
                WordDocuments.Release((object)pane.Native);
            }
        }

        private static void Delete(object pane)
        {
            if (pane == null) return;
            try { ((dynamic)pane).Delete(); }
            catch (COMException) { }
            catch (InvalidComObjectException) { }
        }

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr handle);
    }

    // Opens the left Workspace pane and/or right Commit Graph pane once on Word startup when
    // enabled in settings. Waits for the first visible non-session document window so both
    // direct .docx launch and launch via Word's Start Screen work smoothly.
    internal sealed class StartupPaneOpener : IDisposable
    {
        private readonly dynamic application;
        private readonly Func<TaskPanes> panesProvider;
        private readonly Func<WorkspaceController> workspaceProvider;
        private readonly Action<object> showHistory;
        private System.Windows.Forms.Timer timer;
        private bool done;
        private int seenWindowHandle;

        internal StartupPaneOpener(object application, Func<TaskPanes> panesProvider,
            Func<WorkspaceController> workspaceProvider, Action<object> showHistory)
        {
            this.application = application;
            this.panesProvider = panesProvider;
            this.workspaceProvider = workspaceProvider;
            this.showHistory = showHistory;
        }

        internal void Begin()
        {
            if (done || application == null) return;
            bool autoWorkspace, autoHistory;
            SharedSettings.ReadStartupPanes(out autoWorkspace, out autoHistory);
            var wantTopTabs = SharedSettings.ReadTabsPosition() == "top";
            if (!autoWorkspace && !autoHistory && !wantTopTabs)
            {
                done = true;
                return;
            }
            if (timer != null) return;
            UiThread.EnsureContext();
            timer = new System.Windows.Forms.Timer { Interval = 350 };
            timer.Tick += OnTick;
            timer.Start();
        }

        private void OnTick(object sender, EventArgs args)
        {
            if (done || application == null) { Stop(); return; }
            var panes = panesProvider();
            if (panes == null) return;

            object activeWindow = null;
            object activeDocument = null;
            try
            {
                if ((int)application.Windows.Count == 0)
                {
                    if (timer != null && timer.Interval < 500) timer.Interval = 500;
                    return;
                }
                activeWindow = (object)application.ActiveWindow;
                if (activeWindow == null || !(bool)((dynamic)activeWindow).Visible) return;
                var hwnd = (int)((dynamic)activeWindow).Hwnd;
                if (hwnd == 0) return;
                activeDocument = (object)((dynamic)activeWindow).Document;
                if (activeDocument == null) return;
                var path = (string)((dynamic)activeDocument).FullName;
                if (String.IsNullOrEmpty(path) || AppPaths.IsSessionFile(path)) return;

                // Wait one short UI cycle so a freshly opened window finishes painting before docking CTPs.
                if (seenWindowHandle != hwnd)
                {
                    seenWindowHandle = hwnd;
                    if (timer != null) timer.Interval = 250;
                    return;
                }

                done = true;
                Stop();
                OpenConfiguredPanes(activeWindow, panes, hwnd);
            }
            catch (COMException)
            {
                // Word may be busy or showing a modal prompt (password/recovery/Start Screen); retry next tick.
            }
            catch (InvalidComObjectException)
            {
                done = true;
                Stop();
            }
            catch (Exception error)
            {
                done = true;
                Stop();
                AppPaths.LogError("startup auto-open panes: " + error);
            }
            finally
            {
                WordDocuments.Release(activeDocument);
                WordDocuments.Release(activeWindow);
            }
        }

        private void OpenConfiguredPanes(object activeWindow, TaskPanes panes, int hwnd)
        {
            bool wantWorkspace, wantHistory;
            SharedSettings.ReadStartupPanes(out wantWorkspace, out wantHistory);
            var wantTopTabs = SharedSettings.ReadTabsPosition() == "top";
            var workspace = workspaceProvider();
            if (wantWorkspace && workspace != null && !workspace.IsVisible)
            {
                try { workspace.ShowDefault(); }
                catch (Exception error) { AppPaths.LogError("startup open workspace: " + error); }
            }
            else if (wantTopTabs && workspace != null && !workspace.IsTopTabsVisible)
            {
                try { workspace.ShowTopTabsOnly(); }
                catch (Exception error) { AppPaths.LogError("startup open top tabs: " + error); }
            }
            if (wantHistory && showHistory != null && !panes.VisibleHistoryWidth(hwnd).HasValue)
            {
                try
                {
                    showHistory(activeWindow);
                    if (workspace != null && workspace.IsTabConsolidationActive) workspace.CaptureHistoryWidth();
                }
                catch (Exception error) { AppPaths.LogError("startup open history: " + error); }
            }
        }

        internal void Stop()
        {
            if (timer != null)
            {
                timer.Stop();
                timer.Tick -= OnTick;
                timer.Dispose();
                timer = null;
            }
        }

        public void Dispose() { Stop(); }
    }
}
