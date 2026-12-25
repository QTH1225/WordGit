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
        // Keep left and right sidebars symmetric by default so opening them together preserves the
        // centered Word page's exact horizontal position (zero left/right drift).
        internal const int DefaultSidebarWidth = 420;
        private readonly ICTPFactory factory;

        internal static int DefaultSidebarWidthFor(int handle)
        {
            if (handle == 0 || !IsWindow(new IntPtr(handle))) return DefaultSidebarWidth;
            try
            {
                var workWidth = System.Windows.Forms.Screen.FromHandle(new IntPtr(handle)).WorkingArea.Width;
                if (workWidth >= 1500) return DefaultSidebarWidth;
                return Math.Max(280, Math.Min(DefaultSidebarWidth, workWidth * 28 / 100));
            }
            catch (Exception) { return DefaultSidebarWidth; }
        }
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

        internal int ShowWorkspace(object window, int previous, Action<WorkspacePane> bind, bool deferReveal = false)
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
                    native.Width = DefaultSidebarWidthFor(handle);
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
            var control = (WorkspacePane)target.ContentControl;
            bind(control);
            control.CreateControl();
            control.PerformLayout();
            if (!deferReveal)
            {
                ShowDocked(workspace, dock);
                control.Refresh();
                control.Update();
            }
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

        internal bool AdoptTopTabHost(int handle, WordTopTabBarHost host)
        {
            if (host == null) return false;
            if (handle == 0 || !IsWindow(new IntPtr(handle)) || topTabHosts.ContainsKey(handle))
            {
                host.Dispose();
                return false;
            }
            topTabHosts.Add(handle, host);
            return true;
        }

        internal bool PreloadTopTabs(int handle, string key, string displayName)
        {
            if (handle == 0 || !IsWindow(new IntPtr(handle))) return false;
            var hwndPtr = new IntPtr(handle);
            WordTopTabBarHost topHost;
            if (!topTabHosts.TryGetValue(handle, out topHost))
            {
                if (!WordTopTabBarHost.CanHost(hwndPtr)) return false;
                topHost = new WordTopTabBarHost(hwndPtr);
                topTabHosts.Add(handle, topHost);
            }
            return topHost.Preload(key, displayName);
        }

        internal void FlushTopTabs(int handle)
        {
            if (handle == 0 || !IsWindow(new IntPtr(handle))) return;
            WordTopTabBarHost topHost;
            if (topTabHosts.TryGetValue(handle, out topHost) && topHost.IsVisible && !topHost.Control.IsDisposed)
            {
                topHost.EnsureAttachedAndLayout();
                topHost.Control.PerformLayout();
                topHost.Control.Refresh();
                topHost.Control.Update();
            }
        }

        internal int ShowTopTabs(object window, Action<TopTabsPane> bind, bool deferReveal = false)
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
                if (!deferReveal) topHost.Show();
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
            if (!deferReveal)
            {
                ShowDocked(topPane, DockTop);
                EnsureTopTabsHeight(target, control);
            }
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
            Action<string, HistoryAction, string, string> openVersion, int? width = null,
            HistoryPaneData preloaded = null, bool deferReveal = false)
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
                    native.Width = width ?? DefaultSidebarWidthFor(handle);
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
                if (!deferReveal) ShowDocked((object)pane.Native, dock);
                return;
            }
            pane.Control.BindAsync(load, openVersion);
            pane.NeedsRefresh = false;
            if (preloaded != null)
            {
                pane.Control.ShowPreloaded(documentPath, preloaded);
                if (!deferReveal)
                {
                    ShowDocked((object)pane.Native, dock);
                    pane.Control.Refresh();
                    pane.Control.Update();
                }
                return;
            }
            pane.Control.PrepareForShow(documentPath, keepLoadedSurface: pane.Control.HasLoadedData);
            if (!deferReveal)
            {
                ShowDocked((object)pane.Native, dock);
                // Paint the single loading surface before posting the background-load callback.
                pane.Control.Refresh();
                pane.Control.Update();
            }
            // Return to Word's message loop so the docked pane can paint before loading.
            pane.Control.QueueReload();
        }

        // Reveals all pre-built docked surfaces for `handle` in one contiguous pass and flushes
        // Win32 / DWM painting immediately, eliminating staggered black boxes and double page reflows.
        internal void RevealDeferredPanes(int handle, bool revealWorkspace, bool revealTopTabs, bool revealHistory)
        {
            if (handle == 0 || !IsWindow(new IntPtr(handle))) return;
            WorkspaceWindows.SetTransitionsDisabled(handle, true);
            try
            {
                object workspace;
                if (revealWorkspace && workspaces.TryGetValue(handle, out workspace))
                    ShowDocked(workspace, WorkspaceDockPosition);
                if (revealTopTabs)
                {
                    WordTopTabBarHost topHost;
                    if (topTabHosts.TryGetValue(handle, out topHost) && !topHost.Control.IsDisposed)
                        topHost.Show();
                    object topPane;
                    if (topTabPanes.TryGetValue(handle, out topPane))
                    {
                        dynamic target = topPane;
                        var control = target.ContentControl as TopTabsPane;
                        ShowDocked(topPane, DockTop);
                        EnsureTopTabsHeight(target, control);
                    }
                }
                Pane pane;
                if (revealHistory && panes.TryGetValue(handle, out pane) && !pane.Control.IsDisposed)
                    ShowDocked((object)pane.Native, HistoryDockPosition);

                RestoreDocking(handle);
                FlushPaint(handle);
            }
            finally
            {
                WorkspaceWindows.RestoreTransitionsSoon(handle);
            }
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

    // Preloads TopTabsPane first (zero kernel or disk wait) so the top bar reserves its strip
    // inside _WwF before the main document paints and never shoves the page downward later; then
    // prefetches kernel data in parallel and reveals the left/right sidebars smoothly afterward.
    internal sealed class StartupPaneOpener : IDisposable
    {
        private static readonly Guid WordEvents = new Guid("00020A00-0000-0000-C000-000000000046");
        private const int DocumentOpenDispId = 4;
        private const int NewDocumentDispId = 9;
        private const int WindowActivateDispId = 10;
        private const int Stage1VisibleSettleMs = 90;
        private const int Stage1HiddenSettleMs = 50;

        private readonly dynamic application;
        private readonly Func<TaskPanes> panesProvider;
        private readonly Func<WorkspaceController> workspaceProvider;
        private readonly Action<object, bool> showHistory;
        private System.Windows.Forms.Timer timer;
        private Action<object> docOpenedHandler;
        private Action<object> newDocHandler;
        private Action<object, object> winActivatedHandler;
        private WordTopTabBarHost pendingTopTabHost;
        private int pendingTopTabHwnd;
        private int topTabsPreloadedHwnd;
        private bool topTabsPreloadedWhileHidden;
        private System.Diagnostics.Stopwatch topTabsPreloadWatch;
        private bool done;
        private bool opening;
        private bool checkQueued;

        internal StartupPaneOpener(object application, Func<TaskPanes> panesProvider,
            Func<WorkspaceController> workspaceProvider, Action<object, bool> showHistory)
        {
            this.application = application;
            this.panesProvider = panesProvider;
            this.workspaceProvider = workspaceProvider;
            this.showHistory = showHistory;
        }

        private static bool NeedsAnyStartupSurface(out bool wantWorkspace, out bool wantHistory, out bool wantTopTabs)
        {
            SharedSettings.ReadStartupPanes(out wantWorkspace, out wantHistory);
            wantTopTabs = SharedSettings.ReadTabsPosition() == "top";
            return wantWorkspace || wantHistory || wantTopTabs;
        }

        internal void AttachEarly()
        {
            bool wantWorkspace = false, wantHistory = false, wantTopTabs = false;
            if (done || application == null || !NeedsAnyStartupSurface(out wantWorkspace, out wantHistory, out wantTopTabs))
            {
                done = true;
                return;
            }
            if (Marshal.IsComObject((object)application))
            {
                docOpenedHandler = OnEarlyDocument;
                newDocHandler = OnEarlyDocument;
                winActivatedHandler = (doc, win) =>
                {
                    OnEarlyDocument(doc);
                    QueueCheck();
                };
                try { ComEventsHelper.Combine((object)application, WordEvents, DocumentOpenDispId, docOpenedHandler); }
                catch (COMException) { docOpenedHandler = null; }
                try { ComEventsHelper.Combine((object)application, WordEvents, NewDocumentDispId, newDocHandler); }
                catch (COMException) { newDocHandler = null; }
                try { ComEventsHelper.Combine((object)application, WordEvents, WindowActivateDispId, winActivatedHandler); }
                catch (COMException) { winActivatedHandler = null; }
            }
            TryKickoffActiveDocumentPrefetch();
            if (wantTopTabs && topTabsPreloadedHwnd == 0 && timer == null && !done)
            {
                // Poll briefly during Word launch so TopTabsPane mounts into _WwF the instant
                // Word creates the window frame, even before CTPFactoryAvailable / OnStartupComplete.
                UiThread.EnsureContext();
                timer = new System.Windows.Forms.Timer { Interval = 20 };
                timer.Tick += OnTick;
                timer.Start();
            }
        }

        internal void NotifyReady()
        {
            if (done || opening) return;
            var panes = panesProvider();
            if (panes != null) AdoptPendingTopTabHost(panes);
            TryKickoffActiveDocumentPrefetch();
            QueueCheck();
        }

        internal void Begin()
        {
            bool wantWorkspace = false, wantHistory = false, wantTopTabs = false;
            if (done || application == null || !NeedsAnyStartupSurface(out wantWorkspace, out wantHistory, out wantTopTabs))
            {
                done = true;
                Stop();
                return;
            }
            var panes = panesProvider();
            if (panes != null) AdoptPendingTopTabHost(panes);
            TryKickoffActiveDocumentPrefetch();
            QueueCheck();
            if (timer == null && !done)
            {
                UiThread.EnsureContext();
                timer = new System.Windows.Forms.Timer { Interval = wantTopTabs && topTabsPreloadedHwnd == 0 ? 20 : 55 };
                timer.Tick += OnTick;
                timer.Start();
            }
        }

        private void AdoptPendingTopTabHost(TaskPanes panes)
        {
            if (panes == null || pendingTopTabHost == null) return;
            var host = pendingTopTabHost;
            var hwnd = pendingTopTabHwnd;
            pendingTopTabHost = null;
            pendingTopTabHwnd = 0;
            panes.AdoptTopTabHost(hwnd, host);
        }

        private void DisposePendingTopTabHost()
        {
            if (pendingTopTabHost == null) return;
            var host = pendingTopTabHost;
            pendingTopTabHost = null;
            pendingTopTabHwnd = 0;
            try { host.Dispose(); }
            catch (Exception) { }
        }

        private bool TryPreloadTopTabs(object activeWindow, object document, string fullName, bool isWindowVisible)
        {
            if (activeWindow == null || String.IsNullOrEmpty(fullName) || AppPaths.IsSessionFile(fullName))
                return false;
            bool wantWorkspace, wantHistory, wantTopTabs;
            if (!NeedsAnyStartupSurface(out wantWorkspace, out wantHistory, out wantTopTabs) || !wantTopTabs)
                return false;
            var hwnd = 0;
            try { hwnd = (int)((dynamic)activeWindow).Hwnd; }
            catch (COMException) { return false; }
            if (hwnd == 0 || !WorkspaceWindows.IsAlive(hwnd)) return false;
            if (topTabsPreloadedHwnd == hwnd) return true;

            var docName = "";
            if (document != null)
            {
                try { docName = (string)((dynamic)document).Name ?? ""; }
                catch (COMException) { }
            }
            if (String.IsNullOrEmpty(docName))
            {
                try { docName = System.IO.Path.GetFileName(fullName); }
                catch (ArgumentException) { docName = fullName; }
            }

            var panes = panesProvider();
            bool attached;
            if (panes != null)
            {
                AdoptPendingTopTabHost(panes);
                attached = panes.PreloadTopTabs(hwnd, fullName, docName);
            }
            else
            {
                var hwndPtr = new IntPtr(hwnd);
                if (pendingTopTabHost != null && pendingTopTabHwnd != hwnd)
                    DisposePendingTopTabHost();
                if (pendingTopTabHost == null)
                {
                    if (!WordTopTabBarHost.CanHost(hwndPtr)) return false;
                    pendingTopTabHost = new WordTopTabBarHost(hwndPtr);
                    pendingTopTabHwnd = hwnd;
                }
                attached = pendingTopTabHost.Preload(fullName, docName);
            }

            if (attached)
            {
                topTabsPreloadedHwnd = hwnd;
                topTabsPreloadedWhileHidden = !isWindowVisible;
                topTabsPreloadWatch = System.Diagnostics.Stopwatch.StartNew();
                if (timer != null && timer.Interval < 55) timer.Interval = 55;
            }
            return attached;
        }

        private void OnEarlyDocument(object document)
        {
            if (done || document == null) return;
            object window = null;
            try
            {
                string fullName = null;
                try { fullName = (string)((dynamic)document).FullName; }
                catch (Exception) { }
                if (!String.IsNullOrEmpty(fullName) && !AppPaths.IsSessionFile(fullName))
                {
                    try
                    {
                        if ((int)application.Windows.Count > 0)
                        {
                            window = (object)application.ActiveWindow;
                            if (window != null)
                            {
                                var visible = false;
                                try { visible = (bool)((dynamic)window).Visible; }
                                catch (COMException) { }
                                TryPreloadTopTabs(window, document, fullName, visible);
                            }
                        }
                    }
                    catch (COMException) { }
                }

                string localPath;
                try { localPath = WordDocuments.LocalPath(document); }
                catch (Exception) { localPath = null; }
                if (!String.IsNullOrEmpty(localPath) && !AppPaths.IsSessionFile(localPath))
                {
                    var saved = true;
                    try { saved = (bool)((dynamic)document).Saved; }
                    catch (Exception) { }
                    StartPrefetchTasks(localPath, saved);
                }
            }
            catch (Exception) { }
            finally { WordDocuments.Release(window); }
            QueueCheck();
        }

        private void TryKickoffActiveDocumentPrefetch()
        {
            if (done || application == null) return;
            object doc = null;
            try
            {
                if ((int)application.Documents.Count == 0) return;
                doc = (object)application.ActiveDocument;
                if (doc != null) OnEarlyDocument(doc);
            }
            catch (Exception) { }
            finally { WordDocuments.Release(doc); }
        }

        private static List<Task> StartPrefetchTasks(string localPath, bool saved)
        {
            var tasks = new List<Task>(2);
            if (String.IsNullOrEmpty(localPath) || AppPaths.IsSessionFile(localPath)) return tasks;
            bool wantWorkspace, wantHistory, wantTopTabs;
            if (!NeedsAnyStartupSurface(out wantWorkspace, out wantHistory, out wantTopTabs)) return tasks;
            if (wantWorkspace)
            {
                try
                {
                    var folder = System.IO.Path.GetDirectoryName(localPath);
                    var folderTask = WorkspaceController.BeginPrefetchFolder(folder);
                    if (folderTask != null) tasks.Add(folderTask);
                }
                catch (Exception) { }
            }
            if (wantHistory)
            {
                var historyTask = HistoryPaneHost.BeginPrefetch(localPath, saved);
                if (historyTask != null) tasks.Add(historyTask);
            }
            return tasks;
        }

        private void QueueCheck()
        {
            if (done || opening || checkQueued) return;
            UiThread.EnsureContext();
            var sync = System.Threading.SynchronizationContext.Current;
            if (sync == null) return;
            checkQueued = true;
            sync.Post(_ =>
            {
                checkQueued = false;
                TryInspectAndOpen();
            }, null);
        }

        private void OnTick(object sender, EventArgs args)
        {
            TryInspectAndOpen();
        }

        private void TryInspectAndOpen()
        {
            if (done || opening || application == null)
            {
                if (done) Stop();
                return;
            }
            var panes = panesProvider();
            if (panes != null) AdoptPendingTopTabHost(panes);

            object activeWindow = null;
            object activeDocument = null;
            try
            {
                if ((int)application.Windows.Count == 0)
                {
                    if (timer != null && timer.Interval < 180) timer.Interval = 180;
                    return;
                }
                activeWindow = (object)application.ActiveWindow;
                if (activeWindow == null) return;
                var hwnd = (int)((dynamic)activeWindow).Hwnd;
                if (hwnd == 0) return;
                activeDocument = (object)((dynamic)activeWindow).Document;
                if (activeDocument == null) return;
                var fullName = (string)((dynamic)activeDocument).FullName;
                if (String.IsNullOrEmpty(fullName) || AppPaths.IsSessionFile(fullName)) return;

                var isVisible = false;
                try { isVisible = (bool)((dynamic)activeWindow).Visible; }
                catch (COMException) { }

                // Stage 1: preload TopTabsPane immediately (even before activeWindow.Visible or
                // CTPFactoryAvailable) so _WwB starts offset beneath the tab bar on Frame 1.
                TryPreloadTopTabs(activeWindow, activeDocument, fullName, isVisible);

                if (panes == null || !isVisible) return;

                string localPath = null;
                var saved = true;
                try
                {
                    localPath = WordDocuments.LocalPath(activeDocument);
                    saved = (bool)((dynamic)activeDocument).Saved;
                }
                catch (Exception) { }

                opening = true;
                if (timer != null) timer.Stop();
                DetachEarlyEvents();
                var pending = OpenWithPrefetchAsync(hwnd, localPath, saved);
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

        private async Task OpenWithPrefetchAsync(int expectedHwnd, string localPath, bool saved)
        {
            try
            {
                bool wantWorkspace, wantHistory, wantTopTabs;
                if (!NeedsAnyStartupSurface(out wantWorkspace, out wantHistory, out wantTopTabs))
                {
                    done = true;
                    Stop();
                    return;
                }

                // Stage 2: prefetch kernel data while Stage 1's top tab bar settles on screen.
                var tasks = StartPrefetchTasks(localPath, saved);
                if (tasks.Count > 0)
                {
                    var all = Task.WhenAll(tasks);
                    if (!all.IsCompleted)
                        await Task.WhenAny(all, Task.Delay(200));
                }

                if ((wantWorkspace || wantHistory) && wantTopTabs && topTabsPreloadedHwnd == expectedHwnd && topTabsPreloadWatch != null)
                {
                    var targetSettle = topTabsPreloadedWhileHidden ? Stage1HiddenSettleMs : Stage1VisibleSettleMs;
                    var remainingSettle = targetSettle - (int)topTabsPreloadWatch.ElapsedMilliseconds;
                    if (remainingSettle > 0)
                        await Task.Delay(remainingSettle);
                }

                if (done || application == null) return;
                var panes = panesProvider();
                if (panes == null || (int)application.Windows.Count == 0)
                {
                    opening = false;
                    return;
                }
                AdoptPendingTopTabHost(panes);

                object activeWindow = null;
                try
                {
                    activeWindow = (object)application.ActiveWindow;
                    if (activeWindow == null || !(bool)((dynamic)activeWindow).Visible)
                    {
                        opening = false;
                        if (timer != null) timer.Start();
                        return;
                    }
                    var hwnd = (int)((dynamic)activeWindow).Hwnd;
                    if (hwnd == 0)
                    {
                        opening = false;
                        return;
                    }
                    done = true;
                    Stop();
                    OpenConfiguredPanes(activeWindow, panes, hwnd);
                }
                finally
                {
                    WordDocuments.Release(activeWindow);
                }
            }
            catch (Exception error)
            {
                done = true;
                Stop();
                AppPaths.LogError("startup auto-open panes async: " + error);
            }
            finally
            {
                opening = false;
            }
        }

        private void OpenConfiguredPanes(object activeWindow, TaskPanes panes, int hwnd)
        {
            bool wantWorkspace, wantHistory, wantTopTabs;
            if (!NeedsAnyStartupSurface(out wantWorkspace, out wantHistory, out wantTopTabs)) return;
            var workspace = workspaceProvider();

            // When only TopTabsPane is enabled, Stage 1 already mounted and painted it without
            // moving the document; simply attach full WorkspaceHost callbacks in place.
            if (!wantWorkspace && !wantHistory)
            {
                if (wantTopTabs && workspace != null)
                {
                    try { workspace.ShowTopTabsOnly(deferReveal: false); }
                    catch (Exception error) { AppPaths.LogError("startup wire top tabs: " + error); }
                }
                return;
            }

            var topAlreadyVisible = wantTopTabs && panes.IsTopTabsOpen(hwnd);
            if (topAlreadyVisible) panes.FlushTopTabs(hwnd);

            var builtWorkspace = false;
            var builtTopTabs = false;
            var builtHistory = false;

            // Capture the window surface AFTER TopTabsPane is already mounted and _WwB is offset
            // at y = barH, so the sidebars smoothly fade in with zero vertical document jump.
            using (var transition = WorkspaceWindows.CaptureSmoothTransition(hwnd))
            {
                if (wantWorkspace && workspace != null && !workspace.IsVisible)
                {
                    try
                    {
                        workspace.ShowDefault(deferReveal: true);
                        builtWorkspace = true;
                        builtTopTabs = wantTopTabs && !topAlreadyVisible;
                    }
                    catch (Exception error) { AppPaths.LogError("startup open workspace: " + error); }
                }
                else if (wantTopTabs && workspace != null && !workspace.IsTopTabsVisible)
                {
                    try
                    {
                        workspace.ShowTopTabsOnly(deferReveal: true);
                        builtTopTabs = !topAlreadyVisible;
                    }
                    catch (Exception error) { AppPaths.LogError("startup open top tabs: " + error); }
                }
                else if (wantTopTabs && workspace != null)
                {
                    try { workspace.ShowTopTabsOnly(deferReveal: true); }
                    catch (Exception error) { AppPaths.LogError("startup bind top tabs: " + error); }
                }

                if (wantHistory && showHistory != null && !panes.VisibleHistoryWidth(hwnd).HasValue)
                {
                    try
                    {
                        showHistory(activeWindow, true);
                        builtHistory = true;
                    }
                    catch (Exception error) { AppPaths.LogError("startup open history: " + error); }
                }

                if (builtWorkspace || builtTopTabs || builtHistory)
                {
                    panes.RevealDeferredPanes(hwnd, builtWorkspace, builtTopTabs, builtHistory);
                    if (builtHistory && workspace != null && workspace.IsTabConsolidationActive)
                        workspace.CaptureHistoryWidth();
                    transition.Complete(180, 220, () => panes.FlushPaint(hwnd));
                }
            }
        }

        private void DetachEarlyEvents()
        {
            if (application == null || !Marshal.IsComObject((object)application)) return;
            if (docOpenedHandler != null)
            {
                try { ComEventsHelper.Remove((object)application, WordEvents, DocumentOpenDispId, docOpenedHandler); }
                catch (COMException) { }
                docOpenedHandler = null;
            }
            if (newDocHandler != null)
            {
                try { ComEventsHelper.Remove((object)application, WordEvents, NewDocumentDispId, newDocHandler); }
                catch (COMException) { }
                newDocHandler = null;
            }
            if (winActivatedHandler != null)
            {
                try { ComEventsHelper.Remove((object)application, WordEvents, WindowActivateDispId, winActivatedHandler); }
                catch (COMException) { }
                winActivatedHandler = null;
            }
        }

        internal void Stop()
        {
            DetachEarlyEvents();
            if (timer != null)
            {
                timer.Stop();
                timer.Tick -= OnTick;
                timer.Dispose();
                timer = null;
            }
            if (done) DisposePendingTopTabHost();
        }

        public void Dispose()
        {
            Stop();
            DisposePendingTopTabHost();
        }
    }
}
