using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WordGit
{
    // State and helpers shared by the Ribbon callbacks and the workflows behind them. Connect owns
    // one instance for the lifetime of the add-in; Word's objects are set in OnConnection and
    // cleared in OnDisconnection, the pane factory arrives through CTPFactoryAvailable.
    internal sealed class AddInContext
    {
        private readonly List<string> startupNotices = new List<string>();
        private Action<object, int?> paneShower;
        private Action ribbonInvalidator;

        internal readonly OperationTracker Operations = new OperationTracker();
        internal dynamic App;
        internal WordDocuments Word;
        internal TaskPanes Panes;
        internal WorkspaceController Workspace;
        internal UpdateCoordinator Updates;

        internal static string ReplacingStatus { get { return UiText.VersionReplacing; } }

        // Every repository operation lives in the Rust kernel; the add-in only calls its local
        // service and drives Word's own compare and merge.
        internal static ServiceClient Kernel { get { return ServiceClient.Connect(); } }

        internal string Author { get { return (string)App.UserName; } }

        // The history pane is shown by HistoryPaneHost; workflows reach it through the context.
        internal void UsePaneShower(Action<object, int?> shower) { paneShower = shower; }

        internal void UseRibbonInvalidator(Action invalidator) { ribbonInvalidator = invalidator; }

        internal void InvalidateRibbon() { if (ribbonInvalidator != null) ribbonInvalidator(); }

        internal void ShowPane(object window, int? width = null) { paneShower(window, width); }

        // Started in the background so Word's start-up is not delayed. The kernel finishes any
        // replacement a crash interrupted and hands back the messages it produced.
        internal void StartKernel()
        {
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    var notices = Kernel.TakeNotices();
                    SharedSettings.Reload();
                    if (notices.Length == 0) return;
                    lock (startupNotices) startupNotices.AddRange(notices);
                }
                catch (Exception error) { AppPaths.LogError("start kernel: " + error); }
            });
        }

        internal void ShowStartupNotices()
        {
            string[] pending;
            lock (startupNotices)
            {
                if (startupNotices.Count == 0) return;
                pending = startupNotices.ToArray();
                startupNotices.Clear();
            }
            ThemedMessageBox.Show(String.Join(Environment.NewLine + Environment.NewLine, pending), "WordGit",
                MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        // Every Ribbon and pane callback enters here: errors become a message box plus a log entry,
        // never an unhandled exception in Word's message loop.
        internal void Guard(Action action, bool refreshPane = false)
        {
            if (Word == null) return;
            UiThread.EnsureContext();
            if (Updates != null) Updates.Request();
            ShowStartupNotices();
            string visiblePath = null;
            try
            {
                if (refreshPane) visiblePath = VisiblePanePath();
                action();
            }
            catch (Exception error)
            {
                AppPaths.LogError(error.ToString());
                if (GitSetup.IsMissingGit(error))
                {
                    // No Git yet: offer the download instead of a dead-end message.
                    try { GitSetup.Offer(Word.Owner, UiText.GitMissing); }
                    catch (Exception offerError) { AppPaths.LogError("offer git: " + offerError); }
                    return;
                }
                var message = Diagnostics.FormatUserError(error);
                try { ThemedMessageBox.Show(Word.Owner, message, "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
                catch (Exception) { ThemedMessageBox.Show(message, "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
            }
            finally
            {
                if (refreshPane) RefreshPane(visiblePath);
            }
        }

        private static string Key(string historyPath) { return Path.GetFullPath(historyPath); }

        // Runs an operation in the modeless progress dialog and marks the document busy until
        // it ends; the busy mark is what OnBeginShutdown waits for.
        internal void RunInBackground(string historyPath, string title, Func<CancellationToken, Task<string>> operation,
            bool cancellable, Action finished = null, string initialStatus = null)
        {
            RunInBackground(historyPath, title, (token, report) => operation(token), cancellable, finished, initialStatus);
        }

        internal void RunInBackground(string historyPath, string title, Func<CancellationToken, Action<string>, Task<string>> operation,
            bool cancellable, Action finished = null, string initialStatus = null)
        {
            var key = Key(historyPath);
            Operations.Begin(key, title);
            Action done = () =>
            {
                Operations.End(key);
                if (finished != null) finished();
            };
            try
            {
                Dialogs.ShowBackgroundOperation(Word.Owner, title, operation, cancellable, done, initialStatus);
            }
            catch
            {
                Operations.End(key);
                throw;
            }
        }

        internal void EnsureIdle(string historyPath)
        {
            if (Operations.IsBusy(Key(historyPath)))
                throw new InvalidOperationException(UiText.Format(UiText.OperationBusy, Operations.Describe()));
        }

        // Long kernel operations are cancellable with an id the add-in can signal from the
        // progress dialog; the token the dialog cancels is forwarded to the service.
        internal static string NewOperation() { return Guid.NewGuid().ToString("N"); }

        internal static void OnCancel(CancellationToken token, string operation)
        {
            if (token.CanBeCanceled)
                token.Register(() =>
                {
                    try { ServiceClient.Connect().CancelOperation(operation); }
                    catch (Exception error) { AppPaths.LogError("cancel " + operation + ": " + error); }
                });
        }

        // The document whose history an action uses: a pending merge copy maps back to its
        // original. Other files under WordGit's sessions folder are previews and have no history.
        internal static string HistoryPath(string documentPath, PendingReview review)
        {
            if (review != null) return review.Original;
            if (AppPaths.IsSessionFile(documentPath))
                throw new InvalidOperationException(UiText.DocumentSessionFile);
            return documentPath;
        }

        internal static void DiscardReviewOutput(string path)
        {
            foreach (var file in new[] { path, path + ".wordgit" })
                try { File.Delete(file); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            try { Directory.Delete(Path.GetDirectoryName(path)); }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        internal static string TryReadUnsavedOpenXml(object document)
        {
            if (document == null) return null;
            try
            {
                if (!(bool)((dynamic)document).Saved)
                    return (string)((dynamic)document).WordOpenXML;
            }
            catch (Exception error)
            {
                AppPaths.LogError("read diff snapshot: " + error.Message);
            }
            return null;
        }

        internal static string TryCaptureUnsavedSnapshot(object document)
        {
            var xml = TryReadUnsavedOpenXml(document);
            if (String.IsNullOrEmpty(xml)) return null;
            try
            {
                var folder = Directory.CreateDirectory(
                    Path.Combine(ServiceClient.Root, "sessions", Guid.NewGuid().ToString("N"))).FullName;
                var snapshotPath = Path.Combine(folder, "当前稿.xml");
                WordDocuments.WriteOpenXmlStream(xml, snapshotPath);
                return snapshotPath;
            }
            catch (Exception error)
            {
                AppPaths.LogError("capture diff snapshot: " + error.Message);
                return null;
            }
        }

        // The commit message dialog, with the kernel's change summary behind its glance bar and suggestion button.
        // accept names the confirm button (the kernel's commitDialog.ok); null keeps "提交".
        internal string AskCommitMessage(object document, string path, string title, string initial, string accept = null)
        {
            var unsavedXml = TryReadUnsavedOpenXml(document);
            string snapshot = null;
            var cancelled = false;
            var docName = Path.GetFileName(path);
            var client = Kernel;
            var gate = new object();
            Task<DiffSummary> pendingSummary = null;
            Func<CancellationToken, Task<DiffSummary>> loadSummary = token =>
            {
                lock (gate)
                {
                    if (cancelled) return Task.FromCanceled<DiffSummary>(token);
                    if (pendingSummary == null || pendingSummary.IsFaulted || pendingSummary.IsCanceled)
                    {
                        pendingSummary = Task.Run(() =>
                        {
                            string localSnapshot;
                            lock (gate)
                            {
                                if (cancelled) throw new OperationCanceledException(token);
                                if (snapshot == null && !String.IsNullOrEmpty(unsavedXml))
                                {
                                    var folder = Directory.CreateDirectory(
                                        Path.Combine(ServiceClient.Root, "sessions", Guid.NewGuid().ToString("N"))).FullName;
                                    var staged = Path.Combine(folder, "当前稿.xml");
                                    WordDocuments.WriteOpenXmlStream(unsavedXml, staged);
                                    snapshot = staged;
                                    unsavedXml = null;
                                }
                                localSnapshot = snapshot;
                            }
                            return client.DiffSummary(path, null, localSnapshot);
                        }, token);
                    }
                    return pendingSummary;
                }
            };
            try
            {
                return Dialogs.Ask(Word.Owner, title, initial, false, async token =>
                {
                    var summary = await loadSummary(token);
                    return await CommitAssistant.GenerateAsync(summary, docName, token);
                }, accept, null, null, null, loadSummary,
                    (block, index) => DiffNavigation.JumpToDiffBlock(Word, App, path, block, index));
            }
            finally
            {
                string immediateCleanup = null;
                Task<DiffSummary> inFlight = null;
                lock (gate)
                {
                    cancelled = true;
                    unsavedXml = null;
                    inFlight = pendingSummary;
                    if (inFlight == null || inFlight.IsCompleted)
                    {
                        immediateCleanup = snapshot;
                        snapshot = null;
                    }
                }
                if (!String.IsNullOrEmpty(immediateCleanup))
                {
                    DiscardReviewOutput(immediateCleanup);
                }
                else if (inFlight != null)
                {
                    inFlight.ContinueWith(_ =>
                    {
                        string deferred = null;
                        lock (gate)
                        {
                            deferred = snapshot;
                            snapshot = null;
                        }
                        if (!String.IsNullOrEmpty(deferred)) DiscardReviewOutput(deferred);
                    }, TaskScheduler.Default);
                }
            }
        }

        internal static IDisposable Busy() { return new WaitCursor(); }

        private sealed class WaitCursor : IDisposable
        {
            private readonly Cursor previous = Cursor.Current;
            public WaitCursor() { Cursor.Current = Cursors.WaitCursor; }
            public void Dispose() { Cursor.Current = previous; }
        }

        internal string VisiblePanePath()
        {
            if (Panes == null || App.Windows.Count == 0) return null;
            try { return Panes.VisiblePath(App.ActiveWindow); }
            catch (COMException) { return null; }
        }

        internal void RefreshMergePanes(string originalPath, string draftPath)
        {
            if (Panes != null && !String.Equals(VisiblePanePath(), draftPath, StringComparison.OrdinalIgnoreCase))
                Panes.RefreshDocument(draftPath);
            RefreshPane(originalPath);
        }

        internal void RefreshPane(string previousPath)
        {
            if (Panes == null || App == null) return;
            try
            {
                if (Workspace != null) Workspace.RefreshTreeInPlace();
                if (App.Windows.Count == 0) return;
                object window = App.ActiveWindow;
                if (Panes.Refresh(window) || previousPath == null) return;
                var currentPath = (string)((dynamic)window).Document.FullName;
                if (String.Equals(previousPath, currentPath, StringComparison.OrdinalIgnoreCase)) ShowPane(window);
            }
            catch (COMException) { }
            catch (InvalidComObjectException) { }
        }

        internal void Notice(string message)
        {
            if (message == null) return;
            ThemedMessageBox.Show(Word.Owner, message, "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
    }
}
