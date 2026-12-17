using System;
using System.Collections.Generic;
using System.Drawing;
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
        [ThreadStatic] private static WindowsFormsSynchronizationContext context;
        [ThreadStatic] private static int modalScopeDepth;

        internal static void EnsureContext()
        {
            // Word's UI thread is STA; never install a WinForms context on a thread-pool (MTA) thread.
            if (Thread.CurrentThread.GetApartmentState() != ApartmentState.STA) return;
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
