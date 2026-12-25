using System;
using System.Collections.Generic;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace WordGit
{
    // Word's thread has no WinForms message loop of its own. WinForms uninstalls its
    // SynchronizationContext whenever the outermost modal loop (ShowDialog) ends, after which
    // await continuations would resume on the thread pool and touch Word COM objects and
    // controls from the wrong thread. Every entry point re-installs the context first.
    internal static class UiThread
    {
        private delegate IntPtr KeyboardHookProc(int nCode, IntPtr wParam, IntPtr lParam);

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { internal int left, top, right, bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct GuiThreadInfo
        {
            internal int cbSize;
            internal int flags;
            internal IntPtr hwndActive;
            internal IntPtr hwndFocus;
            internal IntPtr hwndCapture;
            internal IntPtr hwndMenuOwner;
            internal IntPtr hwndMoveSize;
            internal IntPtr hwndCaret;
            internal NativeRect rcCaret;
        }

        private const int WhKeyboard = 2;
        private const int GcsCompReadStr = 0x0001;
        private const int GcsCompStr = 0x0008;

        // Keep hook delegate in a static readonly field so GC never collects it while installed.
        private static readonly KeyboardHookProc KeyboardHookDelegate = OnKeyboardHook;
        private static int lastKeystrokeTick;
        private static int hasKeystroke;

        [ThreadStatic] private static WindowsFormsSynchronizationContext context;
        [ThreadStatic] private static int modalScopeDepth;
        [ThreadStatic] private static IntPtr keyboardHook;
        [ThreadStatic] private static bool keyboardHookAttempted;

        // Test override: when set, IsUserActivelyTyping compares this value directly to idleThresholdMs.
        internal static int? SimulatedTypingIdleMs = null;

        [DllImport("kernel32.dll")]
        private static extern uint GetCurrentThreadId();

        [DllImport("user32.dll", SetLastError = true)]
        private static extern IntPtr SetWindowsHookExW(int idHook, KeyboardHookProc lpfn, IntPtr hMod, uint dwThreadId);

        [DllImport("user32.dll", SetLastError = true)]
        private static extern bool UnhookWindowsHookEx(IntPtr hhk);

        [DllImport("user32.dll")]
        private static extern IntPtr CallNextHookEx(IntPtr hhk, int nCode, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool GetGUIThreadInfo(uint idThread, ref GuiThreadInfo lpgui);

        [DllImport("user32.dll")]
        private static extern IntPtr GetFocus();

        [DllImport("imm32.dll")]
        private static extern IntPtr ImmGetContext(IntPtr hWnd);

        [DllImport("imm32.dll")]
        private static extern int ImmGetCompositionStringW(IntPtr hIMC, int dwIndex, IntPtr lpBuf, int dwBufLen);

        [DllImport("imm32.dll")]
        private static extern bool ImmReleaseContext(IntPtr hWnd, IntPtr hIMC);

        private static IntPtr OnKeyboardHook(int nCode, IntPtr wParam, IntPtr lParam)
        {
            try
            {
                if (nCode >= 0)
                {
                    Interlocked.Exchange(ref lastKeystrokeTick, Environment.TickCount);
                    Interlocked.Exchange(ref hasKeystroke, 1);
                }
            }
            catch { }
            return CallNextHookEx(keyboardHook, nCode, wParam, lParam);
        }

        private static void EnsureKeyboardHook()
        {
            if (keyboardHookAttempted || Thread.CurrentThread.GetApartmentState() != ApartmentState.STA) return;
            keyboardHookAttempted = true;
            try
            {
                keyboardHook = SetWindowsHookExW(WhKeyboard, KeyboardHookDelegate, IntPtr.Zero, GetCurrentThreadId());
            }
            catch { keyboardHook = IntPtr.Zero; }
        }

        internal static void Shutdown()
        {
            var hook = keyboardHook;
            keyboardHook = IntPtr.Zero;
            keyboardHookAttempted = false;
            if (hook != IntPtr.Zero)
            {
                try { UnhookWindowsHookEx(hook); }
                catch { }
            }
        }

        internal static void NotifySimulatedKeystroke()
        {
            Interlocked.Exchange(ref lastKeystrokeTick, Environment.TickCount);
            Interlocked.Exchange(ref hasKeystroke, 1);
        }

        internal static bool IsImeComposing()
        {
            try
            {
                var info = new GuiThreadInfo();
                info.cbSize = Marshal.SizeOf(typeof(GuiThreadInfo));
                var hwnd = IntPtr.Zero;
                if (GetGUIThreadInfo(0, ref info))
                    hwnd = info.hwndFocus;
                if (hwnd == IntPtr.Zero)
                    hwnd = GetFocus();
                if (hwnd == IntPtr.Zero)
                    return false;
                var hImc = ImmGetContext(hwnd);
                if (hImc == IntPtr.Zero)
                    return false;
                try
                {
                    return ImmGetCompositionStringW(hImc, GcsCompStr, IntPtr.Zero, 0) > 0 ||
                        ImmGetCompositionStringW(hImc, GcsCompReadStr, IntPtr.Zero, 0) > 0;
                }
                finally
                {
                    ImmReleaseContext(hwnd, hImc);
                }
            }
            catch { return false; }
        }

        internal static bool IsUserActivelyTyping(int idleThresholdMs = 3000)
        {
            if (SimulatedTypingIdleMs.HasValue)
                return SimulatedTypingIdleMs.Value < idleThresholdMs;
            if (IsImeComposing()) return true;
            if (Interlocked.CompareExchange(ref hasKeystroke, 0, 0) == 0) return false;
            var elapsed = unchecked((uint)Environment.TickCount - (uint)Interlocked.CompareExchange(ref lastKeystrokeTick, 0, 0));
            return elapsed < (uint)Math.Max(0, idleThresholdMs);
        }

        internal static void EnsureContext()
        {
            // Word's UI thread is STA; never install a WinForms context on a thread-pool (MTA) thread.
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA) return;
            EnsureKeyboardHook();
            if (SynchronizationContext.Current is WindowsFormsSynchronizationContext) return;
            if (context == null) context = new WindowsFormsSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(context);
        }

        // True while any modal WinForms dialog (such as CommitForm) is open on Word's UI thread,
        // so background sidebar COM polling and ToolTip updates pause and never disturb TSF/IME input.
        internal static bool IsModalDialogOpen()
        {
            if (modalScopeDepth > 0) return true;
            var forms = Application.OpenForms;
            for (var i = 0; i < forms.Count; i++)
            {
                var form = forms[i];
                if (form != null && !form.IsDisposed && form.Visible && form.Modal)
                    return true;
            }
            return false;
        }

        internal static IDisposable EnterModalScope()
        {
            modalScopeDepth++;
            return new ModalScopeToken();
        }

        private sealed class ModalScopeToken : IDisposable
        {
            private bool disposed;
            public void Dispose()
            {
                if (disposed) return;
                disposed = true;
                if (modalScopeDepth > 0) modalScopeDepth--;
            }
        }
    }

    // Tracks background operations per repository (accessed on Word's thread only), so one
    // document's commit does not block another, and Word can wait for them before shutting down.
    internal sealed class OperationTracker
    {
        private readonly Dictionary<string, string> running = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        internal int Count { get { return running.Count; } }

        internal bool IsBusy(string key) { return running.ContainsKey(key); }

        internal void Begin(string key, string title)
        {
            string current;
            if (running.TryGetValue(key, out current))
                throw new InvalidOperationException(UiText.Format(UiText.OperationBusy, current));
            running.Add(key, title);
        }

        internal void End(string key) { running.Remove(key); }

        internal string Describe() { return String.Join(UiText.OperationSeparator, running.Values); }

        // Shown from OnBeginShutdown: pumps messages so the background continuations can finish.
        internal void WaitForCompletion()
        {
            if (Count == 0) return;
            using (var dialog = new Form
            {
                Text = "WordGit", StartPosition = FormStartPosition.CenterScreen, FormBorderStyle = FormBorderStyle.FixedDialog,
                MinimizeBox = false, MaximizeBox = false, ShowInTaskbar = true, ClientSize = new Size(420, 130),
                Font = DialogLayout.UiFont, TopMost = true
            })
            using (var timer = new System.Windows.Forms.Timer { Interval = 200 })
            {
                var layout = DialogLayout.Stack(3);
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                var status = DialogLayout.Label(UiText.Format(UiText.OperationWaitShutdown, Describe()));
                layout.Controls.Add(status, 0, 0);
                layout.Controls.Add(new ThemedProgressBar { Dock = DockStyle.Fill, Style = ProgressBarStyle.Marquee, Height = 14 }, 0, 1);
                var actions = DialogLayout.Buttons(true);
                var skip = DialogLayout.Button(UiText.OperationStopWaiting);
                skip.Click += (sender, args) => dialog.Close();
                actions.Controls.Add(skip);
                layout.Controls.Add(actions, 0, 2);
                dialog.Controls.Add(layout);
                DialogLayout.UseCrispText(dialog);
                timer.Tick += (sender, args) => { if (Count == 0) dialog.Close(); };
                timer.Start();
                dialog.ShowDialog();
            }
        }
    }
}
