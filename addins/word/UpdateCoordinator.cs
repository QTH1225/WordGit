using System;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using System.Runtime.InteropServices;

namespace WordGit
{
    // Coordinates the one-time background update reminder without installing Win32 mouse hooks.
    // Triggered lazily when the WordGit Ribbon tab is first rendered or any WordGit action runs.
    internal sealed class UpdateCoordinator : IDisposable
    {
        private readonly Func<bool> canCheck;
        private readonly Func<bool> isBusy;
        private readonly Func<IWin32Window> ownerProvider;
        private System.Windows.Forms.Timer timer;
        private CancellationTokenSource request;
        private UpdateResult pending;
        private bool started;

        internal UpdateCoordinator(Func<bool> canCheck, Func<bool> isBusy, Func<IWin32Window> ownerProvider)
        {
            this.canCheck = canCheck;
            this.isBusy = isBusy;
            this.ownerProvider = ownerProvider;
        }

        internal void Request()
        {
            if (started || !canCheck()) return;
            started = true;
            UiThread.EnsureContext();
            timer = new System.Windows.Forms.Timer { Interval = 600 };
            timer.Tick += Check;
            timer.Start();
        }

        internal void Stop()
        {
            started = true;
            pending = null;
            if (timer != null) { timer.Dispose(); timer = null; }
            if (request != null) request.Cancel();
        }

        private async void Check(object sender, EventArgs args)
        {
            if (!canCheck() || isBusy() || Application.OpenForms.Cast<Form>().Any(form => form.Modal)) return;
            UiThread.EnsureContext();
            if (pending != null)
            {
                try
                {
                    var owner = ownerProvider();
                    if (owner == null) return;
                    var ready = pending;
                    Stop();
                    UpdateDialog.ShowResult(owner, ready, false);
                }
                catch (COMException) { } // The editor may be switching document windows.
                catch (Exception error) { AppPaths.LogError("show update reminder: " + error); }
                return;
            }
            if (timer != null) timer.Stop();
            var source = new CancellationTokenSource();
            request = source;
            try
            {
                if (!UpdatePreferences.AutoCheck) { Stop(); return; }
                var result = await UpdateChecker.CheckAsync(AppInfo.DisplayVersion, UpdatePreferences.IncludeBeta, source.Token);
                if (!source.IsCancellationRequested && timer != null && result.State == UpdateState.Available)
                {
                    var version = ReleaseVersion.Parse(result.Version);
                    if (version != null && !UpdatePreferences.IsIgnored(version) && (!version.IsBeta || UpdatePreferences.IncludeBeta))
                    {
                        pending = result;
                        timer.Start();
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception error) { AppPaths.LogError("update reminder: " + error); }
            finally
            {
                if (request == source) request = null;
                source.Dispose();
                if (pending == null) Stop();
            }
        }

        public void Dispose() { Stop(); }
    }
}
