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
        private const int DwmwaExtendedFrameBounds = 9;
        private const int DwmwaCloak = 13;
        private const int DwmwaCloaked = 14;
        private const uint UlwAlpha = 0x00000002;
        private const byte AcSrcOver = 0x00;
        private const int SrcCopy = 0x00CC0020;
        private static TransitionFrame activeSmoothFrame;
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

        [StructLayout(LayoutKind.Sequential)]
        private struct DwmRect
        {
            public int Left, Top, Right, Bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint
        {
            public int X, Y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeSize
        {
            public int Width, Height;
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        private struct BlendFunction
        {
            public byte BlendOp;
            public byte BlendFlags;
            public byte SourceConstantAlpha;
            public byte AlphaFormat;
        }

        private static Rectangle CaptureVisibleBounds(IntPtr owner, WorkspacePlacement fallbackPlacement)
        {
            var screen = Screen.FromHandle(owner);
            DwmRect ext;
            if (DwmGetWindowAttributeRect(owner, DwmwaExtendedFrameBounds, out ext, Marshal.SizeOf(typeof(DwmRect))) == 0 &&
                ext.Right > ext.Left && ext.Bottom > ext.Top)
            {
                var dwmBounds = Rectangle.FromLTRB(ext.Left, ext.Top, ext.Right, ext.Bottom);
                return Rectangle.Intersect(dwmBounds, screen.Bounds);
            }
            if (fallbackPlacement == null) return Rectangle.Empty;
            return Rectangle.Intersect(fallbackPlacement.ScreenBounds, screen.WorkingArea);
        }

        private static TransitionFrame CaptureOverlayFrame(int handle, WorkspacePlacement placement, bool flushFirst)
        {
            var owner = new IntPtr(handle);
            if (handle == 0 || !IsWindow(owner) || !IsWindowVisible(owner) || IsIconic(owner)) return null;
            if (!IsSameProcessOrCurrentForeground(GetForegroundWindow(), owner)) return null;
            var resolvedPlacement = placement ?? WorkspacePlacement.Capture(handle);
            var bounds = CaptureVisibleBounds(owner, resolvedPlacement);
            if (bounds.Width <= 0 || bounds.Height <= 0) return null;

            if (flushFirst) PaintReadyWindow(handle);
            var screenDc = GetDC(IntPtr.Zero);
            if (screenDc == IntPtr.Zero) return null;
            var memDc = IntPtr.Zero;
            var hBitmap = IntPtr.Zero;
            var oldBitmap = IntPtr.Zero;
            try
            {
                memDc = CreateCompatibleDC(screenDc);
                if (memDc == IntPtr.Zero) return null;
                hBitmap = CreateCompatibleBitmap(screenDc, bounds.Width, bounds.Height);
                if (hBitmap == IntPtr.Zero) return null;
                oldBitmap = SelectObject(memDc, hBitmap);
                if (!BitBlt(memDc, 0, 0, bounds.Width, bounds.Height, screenDc, bounds.X, bounds.Y, SrcCopy))
                    return null;

                var overlay = new TransitionFrame(owner, bounds, memDc, hBitmap, oldBitmap);
                memDc = IntPtr.Zero;
                hBitmap = IntPtr.Zero;
                oldBitmap = IntPtr.Zero;
                // OnHandleCreated uploads the BitBlt buffer via UpdateLayeredWindow BEFORE ShowWindow
                // flips WS_VISIBLE, so DWM never maps an unpainted white redirection surface.
                overlay.Show();
                FlushCompositor();
                return overlay;
            }
            catch (Exception error)
            {
                AppPaths.LogError("paint workspace transition: " + error);
                return null;
            }
            finally
            {
                if (oldBitmap != IntPtr.Zero && memDc != IntPtr.Zero) SelectObject(memDc, oldBitmap);
                if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
                if (memDc != IntPtr.Zero) DeleteDC(memDc);
                ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        internal sealed class SmoothTransition : IDisposable
        {
            private TransitionFrame overlay;
            private bool completed;

            internal SmoothTransition(TransitionFrame overlay)
            {
                this.overlay = overlay;
            }

            internal void Complete(int settleMs = 120, int fadeDurationMs = 185, Action prepareUnderlying = null)
            {
                if (completed) return;
                completed = true;
                var target = overlay;
                overlay = null;
                if (target != null && !target.IsDisposed)
                    target.ReleaseSoon(settleMs, fadeDurationMs, prepareUnderlying);
            }

            public void Dispose()
            {
                if (completed) return;
                completed = true;
                var target = overlay;
                overlay = null;
                if (target != null && !target.IsDisposed)
                    target.Dispose();
            }
        }

        internal static SmoothTransition CaptureSmoothTransition(int handle, bool flushFirst = false)
        {
            if (activeSmoothFrame != null && !activeSmoothFrame.IsDisposed)
            {
                activeSmoothFrame.Dispose();
                activeSmoothFrame = null;
            }
            var captured = CaptureOverlayFrame(handle, null, flushFirst);
            if (captured != null)
            {
                activeSmoothFrame = captured;
                captured.Disposed += (sender, args) =>
                {
                    if (ReferenceEquals(activeSmoothFrame, captured))
                        activeSmoothFrame = null;
                };
            }
            return new SmoothTransition(captured);
        }

        internal void HoldCurrentFrame(int handle, WorkspacePlacement placement)
        {
            ReleaseCurrentFrame();
            var captured = CaptureOverlayFrame(handle, placement, true);
            if (captured == null) return;
            frame = captured;
            frame.Disposed += (sender, args) =>
            {
                if (ReferenceEquals(frame, captured))
                    frame = null;
            };
        }

        internal void ReleaseCurrentFrame()
        {
            if (frame != null) frame.Dispose();
        }

        internal void ReleaseCurrentFrameAfterPaint(int delayMs = 80, int fadeDurationMs = 165, Action prepareUnderlying = null)
        {
            if (frame != null) frame.ReleaseSoon(delayMs, fadeDurationMs, prepareUnderlying);
        }

        internal static bool IsAlive(int handle)
        {
            return handle != 0 && IsWindow(new IntPtr(handle));
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetForegroundWindow();

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UpdateLayeredWindow(IntPtr hwnd, IntPtr hdcDst, ref NativePoint pptDst,
            ref NativeSize psize, IntPtr hdcSrc, ref NativePoint pptSrc, uint crKey,
            ref BlendFunction pblend, uint dwFlags);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateCompatibleDC(IntPtr hdc);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern bool DeleteDC(IntPtr hdc);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateCompatibleBitmap(IntPtr hdc, int nWidth, int nHeight);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr SelectObject(IntPtr hdc, IntPtr hgdiobj);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern bool BitBlt(IntPtr hdcDest, int nXDest, int nYDest, int nWidth, int nHeight,
            IntPtr hdcSrc, int nXSrc, int nYSrc, int dwRop);

        internal sealed class TransitionFrame : Form
        {
            private readonly IntPtr ownerHwnd;
            private readonly Rectangle frameBounds;
            private IntPtr memDc;
            private IntPtr hBitmap;
            private IntPtr oldBitmap;
            // Safety ceiling armed initially for pane-creation phase and refreshed when ReleaseSoon starts.
            private readonly Timer safetyCeiling = new Timer { Interval = 3500 };
            private readonly Timer timer = new Timer();
            private Stopwatch fadeWatch;
            private Action prepareUnderlying;
            private bool midPrepared;
            private bool fading;
            private int settleRemainingMs;
            private int fadeDurationMs = 200;
            internal byte CurrentAlpha { get; private set; }

            internal static TransitionFrame CreateForTest(Rectangle bounds)
            {
                var screenDc = GetDC(IntPtr.Zero);
                if (screenDc == IntPtr.Zero) throw new InvalidOperationException("GetDC failed");
                var dc = IntPtr.Zero;
                var bmp = IntPtr.Zero;
                var old = IntPtr.Zero;
                try
                {
                    dc = CreateCompatibleDC(screenDc);
                    bmp = CreateCompatibleBitmap(screenDc, Math.Max(1, bounds.Width), Math.Max(1, bounds.Height));
                    old = SelectObject(dc, bmp);
                    var tf = new TransitionFrame(IntPtr.Zero, bounds, dc, bmp, old);
                    dc = IntPtr.Zero;
                    bmp = IntPtr.Zero;
                    old = IntPtr.Zero;
                    return tf;
                }
                finally
                {
                    if (old != IntPtr.Zero && dc != IntPtr.Zero) SelectObject(dc, old);
                    if (bmp != IntPtr.Zero) DeleteObject(bmp);
                    if (dc != IntPtr.Zero) DeleteDC(dc);
                    ReleaseDC(IntPtr.Zero, screenDc);
                }
            }

            internal TransitionFrame(IntPtr ownerHwnd, Rectangle bounds, IntPtr memDc, IntPtr hBitmap, IntPtr oldBitmap)
            {
                this.ownerHwnd = ownerHwnd;
                frameBounds = bounds;
                this.memDc = memDc;
                this.hBitmap = hBitmap;
                this.oldBitmap = oldBitmap;
                CurrentAlpha = 255;
                AutoScaleMode = AutoScaleMode.None;
                FormBorderStyle = FormBorderStyle.None;
                StartPosition = FormStartPosition.Manual;
                ShowInTaskbar = false;
                TopMost = true;
                Bounds = bounds;
                safetyCeiling.Tick += (sender, args) => Dispose();
                safetyCeiling.Start();
                timer.Tick += OnTimerTick;
            }

            ~TransitionFrame()
            {
                FreeGdiResources();
            }

            private void FreeGdiResources()
            {
                if (memDc != IntPtr.Zero)
                {
                    if (oldBitmap != IntPtr.Zero)
                    {
                        try { SelectObject(memDc, oldBitmap); } catch { }
                        oldBitmap = IntPtr.Zero;
                    }
                    try { DeleteDC(memDc); } catch { }
                    memDc = IntPtr.Zero;
                }
                if (hBitmap != IntPtr.Zero)
                {
                    try { DeleteObject(hBitmap); } catch { }
                    hBitmap = IntPtr.Zero;
                }
            }

            private void ApplyLayeredAlpha(byte alpha)
            {
                if (IsDisposed || !IsHandleCreated || memDc == IntPtr.Zero) return;
                var screenDc = GetDC(IntPtr.Zero);
                if (screenDc == IntPtr.Zero) return;
                try
                {
                    var dstPt = new NativePoint { X = frameBounds.X, Y = frameBounds.Y };
                    var size = new NativeSize { Width = frameBounds.Width, Height = frameBounds.Height };
                    var srcPt = new NativePoint { X = 0, Y = 0 };
                    var blend = new BlendFunction
                    {
                        BlendOp = AcSrcOver,
                        BlendFlags = 0,
                        SourceConstantAlpha = alpha,
                        AlphaFormat = 0
                    };
                    if (UpdateLayeredWindow(Handle, screenDc, ref dstPt, ref size, memDc, ref srcPt, 0, ref blend, UlwAlpha))
                        CurrentAlpha = alpha;
                }
                finally
                {
                    ReleaseDC(IntPtr.Zero, screenDc);
                }
            }

            internal void ReleaseSoon(int delayMs, int fadeMs = 200, Action prepareCallback = null)
            {
                if (IsDisposed) return;
                timer.Stop();
                safetyCeiling.Stop();
                safetyCeiling.Interval = Math.Max(2000, Math.Max(0, delayMs) + Math.Max(0, fadeMs) + 1500);
                safetyCeiling.Start();
                prepareUnderlying = prepareCallback;
                fadeDurationMs = Math.Max(0, fadeMs);
                fading = false;
                fadeWatch = null;
                midPrepared = false;
                if (delayMs <= 0)
                {
                    BeginFadePhase();
                    return;
                }
                if (delayMs >= 140 && prepareUnderlying != null)
                {
                    var half = delayMs / 2;
                    settleRemainingMs = delayMs - half;
                    timer.Interval = Math.Max(15, half);
                }
                else
                {
                    settleRemainingMs = 0;
                    timer.Interval = delayMs;
                }
                timer.Start();
            }

            private bool IsOwnerStillForegroundAndVisible()
            {
                if (ownerHwnd == IntPtr.Zero) return true;
                return IsWindow(ownerHwnd) && IsWindowVisible(ownerHwnd) && !IsIconic(ownerHwnd) &&
                    IsSameProcessOrCurrentForeground(GetForegroundWindow(), ownerHwnd);
            }

            private void RunPrepareCallback()
            {
                if (prepareUnderlying != null)
                {
                    try { prepareUnderlying(); }
                    catch (Exception) { }
                }
            }

            private void BeginFadePhase()
            {
                if (IsDisposed) return;
                if (!IsOwnerStillForegroundAndVisible())
                {
                    Dispose();
                    return;
                }
                RunPrepareCallback();
                if (fadeDurationMs <= 0 || !IsHandleCreated)
                {
                    Dispose();
                    return;
                }
                fading = true;
                // Start fadeWatch on the first actual animation tick so any prepare latency
                // never eats into the fade duration or skips intermediate frames.
                fadeWatch = null;
                timer.Interval = 15;
                timer.Start();
            }

            private void OnTimerTick(object sender, EventArgs args)
            {
                if (IsDisposed) return;
                if (!IsOwnerStillForegroundAndVisible())
                {
                    Dispose();
                    return;
                }
                if (!fading)
                {
                    if (!midPrepared && settleRemainingMs > 0)
                    {
                        midPrepared = true;
                        timer.Stop();
                        RunPrepareCallback();
                        timer.Interval = Math.Max(15, settleRemainingMs);
                        settleRemainingMs = 0;
                        timer.Start();
                        return;
                    }
                    timer.Stop();
                    BeginFadePhase();
                    return;
                }

                if (fadeWatch == null)
                {
                    fadeWatch = Stopwatch.StartNew();
                    ApplyLayeredAlpha(242);
                    return;
                }

                var elapsed = fadeWatch.Elapsed.TotalMilliseconds;
                var t = fadeDurationMs <= 0 ? 1.0 : Math.Min(1.0, elapsed / fadeDurationMs);
                if (t >= 1.0)
                {
                    CurrentAlpha = 0;
                    Dispose();
                    return;
                }
                // Cubic ease-out: responsive initial dissolve with a smooth, gentle landing.
                var inv = 1.0 - t;
                var eased = 1.0 - (inv * inv * inv);
                var nextAlpha = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(255.0 * (1.0 - eased))));
                if (nextAlpha == 0)
                {
                    CurrentAlpha = 0;
                    Dispose();
                    return;
                }
                if (nextAlpha != CurrentAlpha)
                    ApplyLayeredAlpha(nextAlpha);
            }

            protected override bool ShowWithoutActivation { get { return true; } }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                SetTransitionsDisabledPtr(Handle, true);
                // Commit the full BitBlt bitmap to DWM BEFORE ShowWindow flips WS_VISIBLE.
                ApplyLayeredAlpha(CurrentAlpha);
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    const int transparentClickThrough = 0x00000020;
                    const int toolWindow = 0x00000080;
                    const int layered = 0x00080000;
                    const int noActivate = 0x08000000;
                    var parameters = base.CreateParams;
                    parameters.ExStyle |= noActivate | toolWindow | layered | transparentClickThrough;
                    return parameters;
                }
            }

            protected override void WndProc(ref Message message)
            {
                const int wmEraseBkgnd = 0x0014;
                const int hitTest = 0x0084;
                const int transparent = -1;
                if (message.Msg == wmEraseBkgnd) { message.Result = new IntPtr(1); return; }
                if (message.Msg == hitTest) { message.Result = new IntPtr(transparent); return; }
                base.WndProc(ref message);
            }

            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    timer.Stop();
                    timer.Dispose();
                    safetyCeiling.Stop();
                    safetyCeiling.Dispose();
                }
                FreeGdiResources();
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

        [DllImport("dwmapi.dll", EntryPoint = "DwmGetWindowAttribute")]
        private static extern int DwmGetWindowAttributeRect(IntPtr hwnd, int attr, out DwmRect attrValue, int attrSize);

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
            if (activeSmoothFrame != null && !activeSmoothFrame.IsDisposed)
            {
                activeSmoothFrame.Dispose();
                activeSmoothFrame = null;
            }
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
