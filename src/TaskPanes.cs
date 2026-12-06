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
        private const int DockRight = 2;
        private const int DockUnrestricted = 0;
        private const int DockLocked = 1;
        private readonly ICTPFactory factory;
        private readonly Dictionary<int, Pane> panes = new Dictionary<int, Pane>();
        private readonly Dictionary<int, object> workspaces = new Dictionary<int, object>();

        internal int ShowWorkspace(object window, int previous, Action<WorkspacePane> bind)
        {
            Prune();
            var handle = (int)((dynamic)window).Hwnd;
            object workspace;
            if (!workspaces.TryGetValue(handle, out workspace))
            {
                workspace = factory.CreateCTP(WorkspacePane.ProgId, UiText.WorkspaceTitle, window);
                try
                {
                    dynamic native = workspace;
                    native.Visible = false;
                    PinDock(workspace, DockLeft);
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
            ShowDocked(workspace, DockLeft);
            return handle;
        }

        internal void RestoreDocking(int handle)
        {
            object workspace;
            if (workspaces.TryGetValue(handle, out workspace)) PinDock(workspace, DockLeft);
            Pane pane;
            if (panes.TryGetValue(handle, out pane)) PinDock((object)pane.Native, DockRight);
        }

        private static void ShowDocked(object pane, int position)
        {
            dynamic native = pane;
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
            object workspace;
            if (IsWindow(new IntPtr(handle)) && workspaces.TryGetValue(handle, out workspace))
                ((WorkspacePane)((dynamic)workspace).ContentControl).RefreshExternal();
        }

        internal void RefreshWorkspaceTree(int handle)
        {
            Prune();
            object workspace;
            if (IsWindow(new IntPtr(handle)) && workspaces.TryGetValue(handle, out workspace))
                ((WorkspacePane)((dynamic)workspace).ContentControl).ReloadTreeInPlace();
        }

        internal bool WorkspaceVisible(int handle)
        {
            // Closing a document can destroy its pane before the next window is activated.
            if (!IsWindow(new IntPtr(handle))) return true;
            object workspace;
            return workspaces.TryGetValue(handle, out workspace) && (bool)((dynamic)workspace).Visible;
        }

        internal void HideWorkspaces()
        {
            Prune();
            foreach (var workspace in workspaces.Values) ((dynamic)workspace).Visible = false;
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
            var handle = (int)((dynamic)window).Hwnd;
            Pane pane;
            if (!panes.TryGetValue(handle, out pane))
            {
                dynamic native = factory.CreateCTP(HistoryPane.ProgId, UiText.PaneTitle, window);
                try
                {
                    // Keep the host from exposing an unpainted pane while the control is built.
                    try { native.Visible = false; }
                    catch (COMException) { }
                    var control = (HistoryPane)native.ContentControl;
                    PinDock((object)native, DockRight);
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
                ShowDocked((object)pane.Native, DockRight);
                return;
            }
            pane.NeedsRefresh = false;
            pane.Control.PrepareForShow(documentPath);
            ShowDocked((object)pane.Native, DockRight);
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
            if (!autoWorkspace && !autoHistory)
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
            var workspace = workspaceProvider();
            if (wantWorkspace && workspace != null && !workspace.IsVisible)
            {
                try { workspace.ShowDefault(); }
                catch (Exception error) { AppPaths.LogError("startup open workspace: " + error); }
            }
            if (wantHistory && showHistory != null && !panes.VisibleHistoryWidth(hwnd).HasValue)
            {
                try
                {
                    showHistory(activeWindow);
                    if (workspace != null && workspace.IsVisible) workspace.CaptureHistoryWidth();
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
