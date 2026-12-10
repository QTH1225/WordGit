using System;
using System.Collections.Generic;
using System.ComponentModel;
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
        private const uint UpdateNow = 0x0100;
        private const uint AllChildren = 0x0080;
        private readonly HashSet<int> hidden = new HashSet<int>();
        private TransitionFrame frame;

        internal void HoldCurrentFrame(int handle, WorkspacePlacement placement)
        {
            ReleaseCurrentFrame();
            var owner = new IntPtr(handle);
            if (placement == null || GetForegroundWindow() != owner) return;
            var bounds = Rectangle.Intersect(placement.ScreenBounds, Screen.FromHandle(owner).Bounds);
            if (bounds.Width <= 0 || bounds.Height <= 0) return;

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

        internal void ReleaseCurrentFrameAfterPaint(int delayMs = 45)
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

        internal static void PaintReadyWindow(int handle)
        {
            // Let Word and its hosted controls paint before removing the previous document window.
            RedrawWindow(new IntPtr(handle), IntPtr.Zero, IntPtr.Zero, Invalidate | UpdateNow | AllChildren);
        }

        [DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr handle, IntPtr updateRectangle, IntPtr updateRegion, uint flags);

        internal void Display(object application, int active)
        {
            hidden.RemoveWhere(handle => !IsWindow(new IntPtr(handle)));
            Visit(application, window =>
            {
                dynamic editor = window;
                var handle = (int)editor.Hwnd;
                if (handle == active || !IsDocumentWindow(window))
                {
                    Reveal(window);
                    return;
                }
                if ((bool)editor.Visible)
                {
                    editor.Visible = false;
                    hidden.Add(handle);
                }
            });
        }

        internal bool IsHiddenByWorkspace(int handle)
        {
            return handle != 0 && hidden.Contains(handle);
        }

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
            if (frame != null) frame.Dispose();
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
                return !String.IsNullOrEmpty(path);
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
