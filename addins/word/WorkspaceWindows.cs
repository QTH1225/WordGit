using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.Windows.Forms;
using System.Runtime.InteropServices;

namespace WordGit
{
    // Word still owns each editing window. The pane shows one at a time and restores the
    // windows it hid if the user closes the pane or the add-in disconnects.
    internal sealed class WorkspaceWindows
    {
        private const uint Invalidate = 0x0001;
        private const uint Erase = 0x0004;
        private const uint AllChildren = 0x0080;
        private const uint UpdateNow = 0x0100;
        private const uint Frame = 0x0400;
        private const int DwmwaTransitionsForceDisabled = 3;
        private const int DwmwaCloak = 13;
        private const int DwmwaCloaked = 14;
        private readonly HashSet<int> hidden = new HashSet<int>();
        private readonly HashSet<int> detached = new HashSet<int>();
        private readonly HashSet<int> suppressedTransitions = new HashSet<int>();
        private readonly HashSet<int> cloakedWindows = new HashSet<int>();
        private Timer transitionSafetyTimer;
        private Timer cloakSafetyTimer;
        private TransitionFrame frame;

        private static void SetCloakPtr(IntPtr ptr, bool cloaked)
        {
            if (ptr == IntPtr.Zero || !IsWindow(ptr)) return;
            try
            {
                var flag = cloaked ? 1 : 0;
                DwmSetWindowAttribute(ptr, DwmwaCloak, ref flag, sizeof(int));
            }
            catch (Exception) { }
        }

        internal static bool IsCloaked(int handle)
        {
            if (handle == 0) return false;
            var ptr = new IntPtr(handle);
            if (!IsWindow(ptr)) return false;
            try
            {
                int state;
                return DwmGetWindowAttribute(ptr, DwmwaCloaked, out state, sizeof(int)) == 0 && state != 0;
            }
            catch (Exception) { return false; }
        }

        // Cloaks an incoming Word window at the DWM compositor level while Word shows/maximizes it and
        // attaches CustomTaskPanes (which otherwise visibly spawn on the wrong dock side and push the
        // document sideways before settling). A 2 s safety timer ensures no window can stay cloaked.
        internal void CloakPendingSwitch(int handle)
        {
            if (handle == 0) return;
            var ptr = new IntPtr(handle);
            if (!IsWindow(ptr)) return;
            cloakedWindows.Add(handle);
            SetCloakPtr(ptr, true);
            if (cloakSafetyTimer == null)
            {
                cloakSafetyTimer = new Timer { Interval = 2000 };
                cloakSafetyTimer.Tick += (sender, args) => UncloakAll();
            }
            cloakSafetyTimer.Stop();
            cloakSafetyTimer.Start();
        }

        internal void Uncloak(int handle)
        {
            if (handle == 0) return;
            cloakedWindows.Remove(handle);
            SetCloakPtr(new IntPtr(handle), false);
            if (cloakedWindows.Count == 0 && cloakSafetyTimer != null)
                cloakSafetyTimer.Stop();
        }

        internal void UncloakAll()
        {
            if (cloakSafetyTimer != null) cloakSafetyTimer.Stop();
            if (cloakedWindows.Count == 0) return;
            var copy = new int[cloakedWindows.Count];
            cloakedWindows.CopyTo(copy);
            cloakedWindows.Clear();
            for (var i = 0; i < copy.Length; i++)
                SetCloakPtr(new IntPtr(copy[i]), false);
        }

        private static void SetTransitionsDisabledPtr(IntPtr ptr, bool disabled)
        {
            if (ptr == IntPtr.Zero || !IsWindow(ptr)) return;
            try
            {
                var flag = disabled ? 1 : 0;
                DwmSetWindowAttribute(ptr, DwmwaTransitionsForceDisabled, ref flag, sizeof(int));
            }
            catch (Exception) { }
        }

        internal static void SetTransitionsDisabled(int handle, bool disabled)
        {
            if (handle == 0) return;
            SetTransitionsDisabledPtr(new IntPtr(handle), disabled);
        }

        internal static bool IsVisibleOnScreen(int handle)
        {
            if (handle == 0) return false;
            var ptr = new IntPtr(handle);
            return IsWindow(ptr) && IsWindowVisible(ptr) && !IsIconic(ptr);
        }

        // Holds DWM open/close animations suppressed across an entire asynchronous Word document-open
        // sequence (which can exceed 500 ms when third-party add-ins run DocumentOpen handlers), with
        // a 2.5 s safety ceiling so transitions never stay disabled permanently if an open is aborted.
        internal void DisableTransitionsPendingSwitch(params int[] handles)
        {
            if (handles != null)
            {
                for (var i = 0; i < handles.Length; i++)
                {
                    var h = handles[i];
                    if (h == 0) continue;
                    suppressedTransitions.Add(h);
                    SetTransitionsDisabled(h, true);
                }
            }
            if (transitionSafetyTimer == null)
            {
                transitionSafetyTimer = new Timer { Interval = 2500 };
                transitionSafetyTimer.Tick += (sender, args) => FlushPendingTransitions();
            }
            transitionSafetyTimer.Stop();
            transitionSafetyTimer.Start();
        }

        internal void CompleteSwitchTransitions(params int[] handles)
        {
            if (transitionSafetyTimer != null) transitionSafetyTimer.Stop();
            var list = new List<int>(suppressedTransitions);
            suppressedTransitions.Clear();
            if (handles != null)
            {
                for (var i = 0; i < handles.Length; i++)
                    if (handles[i] != 0 && !list.Contains(handles[i])) list.Add(handles[i]);
            }
            if (list.Count > 0) RestoreTransitionsSoon(list.ToArray());
        }

        private void FlushPendingTransitions()
        {
            if (transitionSafetyTimer != null) transitionSafetyTimer.Stop();
            if (suppressedTransitions.Count == 0) return;
            var copy = new int[suppressedTransitions.Count];
            suppressedTransitions.CopyTo(copy);
            suppressedTransitions.Clear();
            for (var i = 0; i < copy.Length; i++)
                SetTransitionsDisabled(copy[i], false);
        }

        internal static void RestoreTransitionsSoon(params int[] handles)
        {
            if (handles == null || handles.Length == 0) return;
            var copy = (int[])handles.Clone();
            var restoreTimer = new Timer { Interval = 240 };
            restoreTimer.Tick += (sender, args) =>
            {
                restoreTimer.Stop();
                restoreTimer.Dispose();
                for (var i = 0; i < copy.Length; i++)
                    SetTransitionsDisabled(copy[i], false);
            };
            restoreTimer.Start();
        }

        private static bool IsSameProcessOrCurrentForeground(IntPtr foreground, IntPtr owner)
        {
            if (foreground == IntPtr.Zero || foreground == owner) return true;
            uint fgPid, ownerPid;
            GetWindowThreadProcessId(foreground, out fgPid);
            GetWindowThreadProcessId(owner, out ownerPid);
            if (fgPid != 0 && fgPid == ownerPid) return true;
            try { return fgPid != 0 && (int)fgPid == Process.GetCurrentProcess().Id; }
            catch (Exception) { return false; }
        }

        internal void HoldCurrentFrame(int handle, WorkspacePlacement placement)
        {
            ReleaseCurrentFrame();
            var owner = new IntPtr(handle);
            if (placement == null || !IsWindow(owner) || !IsWindowVisible(owner) || IsIconic(owner)) return;
            if (!IsSameProcessOrCurrentForeground(GetForegroundWindow(), owner)) return;
            var bounds = Rectangle.Intersect(placement.ScreenBounds, Screen.FromHandle(owner).Bounds);
            if (bounds.Width <= 0 || bounds.Height <= 0) return;

            PaintReadyWindow(handle);
            Bitmap image = null;
            try
            {
                image = new Bitmap(bounds.Width, bounds.Height);
                using (var graphics = Graphics.FromImage(image))
                    graphics.CopyFromScreen(bounds.Location, Point.Empty, bounds.Size);
                frame = new TransitionFrame(bounds, image);
                image = null;
                frame.Disposed += (sender, args) => frame = null;
                frame.Show();
                frame.Update();
            }
            catch (Win32Exception error)
            {
                ReleaseCurrentFrame();
                AppPaths.LogError("paint workspace transition: " + error);
            }
            finally { if (image != null) image.Dispose(); }
        }

        internal void ReleaseCurrentFrame()
        {
            if (frame != null) frame.Dispose();
        }

        internal void ReleaseCurrentFrameAfterPaint(int delayMs = 95)
        {
            if (frame != null) frame.ReleaseSoon(delayMs);
        }

        internal static bool IsAlive(int handle)
        {
            return handle != 0 && IsWindow(new IntPtr(handle));
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        private sealed class TransitionFrame : Form
        {
            private readonly Bitmap image;
            // Safety ceiling only; normal switches call ReleaseSoon right after painting.
            private readonly Timer hide = new Timer { Interval = 1500 };

            internal TransitionFrame(Rectangle bounds, Bitmap image)
            {
                this.image = image;
                AutoScaleMode = AutoScaleMode.None;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                ShowInTaskbar = false;
                TopMost = true;
                Bounds = bounds;
                hide.Tick += (sender, args) => Dispose();
                hide.Start();
            }

            internal void ReleaseSoon(int delayMs)
            {
                if (IsDisposed) return;
                hide.Stop();
                if (delayMs <= 0)
                {
                    Dispose();
                    return;
                }
                hide.Interval = delayMs;
                hide.Start();
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                SetTransitionsDisabledPtr(Handle, true);
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    const int noActivate = 0x08000000;
                    const int toolWindow = 0x00000080;
                    var parameters = base.CreateParams;
                    parameters.ExStyle |= noActivate | toolWindow;
                    return parameters;
                }
            }

            protected override void WndProc(ref Message message)
            {
                const int hitTest = 0x0084;
                const int transparent = -1;
                if (message.Msg == hitTest) message.Result = new IntPtr(transparent);
                else base.WndProc(ref message);
            }

            protected override void OnPaintBackground(PaintEventArgs args)
            {
                args.Graphics.DrawImageUnscaled(image, Point.Empty);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    hide.Dispose();
                    if (image != null) image.Dispose();
                }
                base.Dispose(disposing);
            }
        }

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr handle);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr handle);

        [DllImport("user32.dll")]
        private static extern bool IsIconic(IntPtr handle);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr handle, int command);

        internal static void ResetNativeVisibilityForComMount(int handle)
        {
            if (handle == 0) return;
            var ptr = new IntPtr(handle);
            if (IsWindow(ptr) && IsWindowVisible(ptr))
                ShowWindow(ptr, 0);
        }

        [DllImport("user32.dll")]
        private static extern uint GetWindowThreadProcessId(IntPtr handle, out uint processId);

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

        [DllImport("dwmapi.dll")]
        private static extern int DwmGetWindowAttribute(IntPtr hwnd, int attr, out int attrValue, int attrSize);

        [DllImport("dwmapi.dll")]
        private static extern int DwmFlush();

        internal static void PaintReadyWindow(int handle)
        {
            // Let Word and its hosted controls paint before removing the previous document window.
            var ptr = new IntPtr(handle);
            if (handle == 0 || !IsWindow(ptr)) return;
            RedrawWindow(ptr, IntPtr.Zero, IntPtr.Zero, Invalidate | Erase | Frame | UpdateNow | AllChildren);
        }

        internal static void FlushCompositor()
        {
            try { DwmFlush(); }
            catch (Exception) { }
        }

        [DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr handle, IntPtr updateRectangle, IntPtr updateRegion, uint flags);

        internal void Display(object application, int active)
        {
            hidden.RemoveWhere(handle => !IsWindow(new IntPtr(handle)));
            detached.RemoveWhere(handle => !IsWindow(new IntPtr(handle)));
            var activeReady = false;
            // Pass 1: reveal the active destination window (and any non-document helper windows) FIRST
            // so Word never drops to zero visible windows on screen during a switch.
            Visit(application, window =>
            {
                dynamic editor = window;
                var handle = (int)editor.Hwnd;
                if (handle == active)
                {
                    if (!(bool)editor.Visible) editor.Visible = true;
                    hidden.Remove(handle);
                    activeReady = (bool)editor.Visible && IsDocumentWindow(window);
                }
                else if (!IsDocumentWindow(window))
                {
                    Reveal(window);
                }
            });

            // Safety invariant: never hide the currently visible window while the target active window
            // has not yet been mapped onto the screen (e.g., while Word and add-ins are still inside
            // Documents.Open), which would otherwise expose the bare desktop ("crash-and-reopen" flash).
            var activePtr = new IntPtr(active);
            if (!activeReady || active == 0 || !IsWindow(activePtr) || !IsWindowVisible(activePtr)) return;

            var newlyHidden = new List<int>();
            Visit(application, window =>
            {
                dynamic editor = window;
                var handle = (int)editor.Hwnd;
                if (handle == active || detached.Contains(handle) || !IsDocumentWindow(window)) return;
                if ((bool)editor.Visible)
                {
                    SetTransitionsDisabled(handle, true);
                    newlyHidden.Add(handle);
                    editor.Visible = false;
                    hidden.Add(handle);
                }
            });
            if (newlyHidden.Count > 0) RestoreTransitionsSoon(newlyHidden.ToArray());
        }

        internal bool IsHiddenByWorkspace(int handle)
        {
            return handle != 0 && hidden.Contains(handle);
        }

        internal bool IsDetached(int handle)
        {
            if (handle == 0) return false;
            if (!IsWindow(new IntPtr(handle)))
            {
                detached.Remove(handle);
                return false;
            }
            return detached.Contains(handle);
        }

        internal void Detach(int handle)
        {
            if (handle == 0 || !IsWindow(new IntPtr(handle))) return;
            detached.Add(handle);
            hidden.Remove(handle);
        }

        internal void Reattach(int handle)
        {
            if (handle != 0) detached.Remove(handle);
        }

        internal void PruneDetached()
        {
            detached.RemoveWhere(handle => !IsWindow(new IntPtr(handle)));
        }

        internal static void BringToFront(int handle)
        {
            if (handle == 0) return;
            var ptr = new IntPtr(handle);
            if (!IsWindow(ptr)) return;
            if (IsIconic(ptr)) ShowWindow(ptr, 9); // SW_RESTORE
            SetForegroundWindow(ptr);
        }

        internal static void ArrangeSideBySide(int primaryHandle, int secondaryHandle)
        {
            if (primaryHandle == 0 || secondaryHandle == 0) return;
            var primaryPtr = new IntPtr(primaryHandle);
            if (!IsWindow(primaryPtr)) return;
            var work = Screen.FromHandle(primaryPtr).WorkingArea;
            var leftWidth = work.Width / 2;
            var rightWidth = work.Width - leftWidth;
            WorkspacePlacement.SetBounds(primaryHandle, new Rectangle(work.X, work.Y, leftWidth, work.Height));
            WorkspacePlacement.SetBounds(secondaryHandle, new Rectangle(work.X + leftWidth, work.Y, rightWidth, work.Height));
        }

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr handle);

        internal void TrackHiddenTarget(object window)
        {
            dynamic editor = window;
            if (!(bool)editor.Visible) hidden.Add((int)editor.Hwnd);
        }

        internal void Reveal(object window)
        {
            dynamic editor = window;
            var handle = (int)editor.Hwnd;
            if (!hidden.Contains(handle)) return;
            editor.Visible = true;
            hidden.Remove(handle);
        }

        internal void Restore(object application)
        {
            UncloakAll();
            if (cloakSafetyTimer != null)
            {
                cloakSafetyTimer.Dispose();
                cloakSafetyTimer = null;
            }
            FlushPendingTransitions();
            if (transitionSafetyTimer != null)
            {
                transitionSafetyTimer.Dispose();
                transitionSafetyTimer = null;
            }
            if (frame != null) frame.Dispose();
            detached.Clear();
            if (application == null || hidden.Count == 0) return;
            try
            {
                Visit(application, window =>
                {
                    try { Reveal(window); }
                    catch (COMException error) { AppPaths.LogError("restore workspace window: " + error); }
                });
            }
            catch (COMException error) { AppPaths.LogError("restore workspace windows: " + error); }
        }

        private static bool IsDocumentWindow(object window)
        {
            object document = null;
            try
            {
                document = ((dynamic)window).Document;
                if (document == null) return false;
                var path = (string)((dynamic)document).FullName;
                if (!String.IsNullOrEmpty(path)) return true;
                var name = (string)((dynamic)document).Name;
                return !String.IsNullOrEmpty(name);
            }
            catch (COMException) { return false; }
            finally { WordDocuments.Release(document); }
        }

        private static void Visit(object application, Action<object> visit)
        {
            dynamic windows = ((dynamic)application).Windows;
            try
            {
                // Materialize the collection before changing visibility.
                var entries = new List<object>();
                try
                {
                    var count = (int)windows.Count;
                    for (int i = 1; i <= count; i++) entries.Add(windows.Item(i));
                    foreach (var window in entries) visit(window);
                }
                finally { foreach (var window in entries) WordDocuments.Release(window); }
            }
            finally { WordDocuments.Release((object)windows); }
        }
    }
}
