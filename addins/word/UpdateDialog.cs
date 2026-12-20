using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WordGit
{
    internal static class UpdatePreferences
    {
        private const string Key = @"Software\WordGit\Updates";
        private const string LegacyBeta = "IncludeBeta";

        // Beta releases are an option of the settings shared with WPS (Settings · Updates).
        internal static bool IncludeBeta
        {
            get
            {
                var settings = SharedSettings.Current;
                return settings != null && settings.BetaUpdates;
            }
        }

        internal static bool AutoCheck
        {
            get
            {
                var settings = SharedSettings.Current;
                return settings == null || settings.AutoCheckUpdates;
            }
        }

        // The beta choice older versions kept in the registry (migrated by SharedSettings), or null.
        internal static bool? LegacyIncludeBeta()
        {
            var value = Read(LegacyBeta, null);
            return value == null ? (bool?)null : Equals(value, 1);
        }

        internal static void DeleteLegacyIncludeBeta()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(Key, true))
                    if (key != null) key.DeleteValue(LegacyBeta, false);
            }
            catch (Exception error) { AppPaths.LogError("delete legacy beta preference: " + error.Message); }
        }

        private const string IgnoredVersion = "IgnoredVersion";

        internal static bool IsIgnored(ReleaseVersion version)
        {
            return AtOrBelowIgnoredVersion(version, Read(IgnoredVersion, "") as string);
        }

        internal static bool AtOrBelowIgnoredVersion(ReleaseVersion version, string ignoredVersion)
        {
            var ignored = ReleaseVersion.Parse(ignoredVersion);
            return ignored != null && version.CompareTo(ignored) <= 0;
        }

        internal static bool Ignore(string release)
        {
            var version = ReleaseVersion.Parse(release);
            return version != null && (IsIgnored(version) || Write(IgnoredVersion, version.Text, RegistryValueKind.String));
        }

        private static object Read(string name, object fallback)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(Key))
                    return key == null ? fallback : key.GetValue(name, fallback);
            }
            catch (Exception error)
            {
                AppPaths.LogError("read update preferences: " + error);
                return fallback;
            }
        }

        private static bool Write(string name, object value, RegistryValueKind kind)
        {
            try
            {
                using (var key = Registry.CurrentUser.CreateSubKey(Key))
                    key.SetValue(name, value, kind);
                return true;
            }
            catch (Exception error)
            {
                AppPaths.LogError("write update preferences: " + error);
                return false;
            }
        }
    }

    internal sealed class UpdateDialog : Form
    {
        internal readonly string Version;
        private readonly UpdateResult result;
        private readonly ThemedProgressBar downloadBar = new ThemedProgressBar
        {
            Name = "downloadProgress", Dock = DockStyle.Fill, Height = 12,
            Margin = new Padding(0, 6, 0, 2), Visible = false
        };
        private readonly Label downloadStatus = new Label
        {
            Name = "downloadStatus", AutoSize = true, Dock = DockStyle.Fill,
            Margin = new Padding(0, 2, 0, 4), Visible = false
        };
        private readonly LinkLabel browserFallback = new LinkLabel
        {
            Name = "openReleasePage", Text = UiText.UpdateUseBrowser, AutoSize = true,
            Margin = new Padding(0, 0, 0, 2), Visible = false
        };
        private readonly Button close;
        private readonly Button skip;
        private readonly Button download;
        private CancellationTokenSource downloadCancel;
        private bool downloading;
        private string downloadedPath;

        internal UpdateDialog(UpdateResult result, Func<string, bool> ignoreRelease = null)
        {
            this.result = result;
            var ignore = ignoreRelease ?? UpdatePreferences.Ignore;
            Version = result.Version;
            Text = UiText.UpdateFoundTitle;
            Font = DialogLayout.UiFont;
            AutoScaleMode = AutoScaleMode.Font;
            ShowInTaskbar = false;
            MinimizeBox = MaximizeBox = false;
            ClientSize = new Size(DialogLayout.ScaleWidth(555, Font), DialogLayout.ScaleWidth(385, Font));
            MinimumSize = new Size(DialogLayout.ScaleWidth(465, Font), DialogLayout.ScaleWidth(315, Font));

            var layout = DialogLayout.Stack(7);
            layout.Dock = DockStyle.Fill;
            layout.Padding = new Padding(16, 14, 16, 10);
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var versions = DialogLayout.Label(result.Message);
            versions.Name = "releaseVersions";
            versions.Margin = new Padding(0, 0, 0, 10);
            layout.Controls.Add(versions, 0, 0);
            layout.Controls.Add(DialogLayout.Label(UiText.UpdateNotes), 0, 1);
            var notes = new TextBox { Name = "releaseNotes", AccessibleName = UiText.UpdateNotes,
                Multiline = true, ReadOnly = true, TabStop = true, ScrollBars = ScrollBars.Vertical,
                Text = result.Notes.Replace("\r\n", "\n").Replace("\n", Environment.NewLine),
                Dock = DockStyle.Fill, Margin = new Padding(0, 5, 0, 6), BackColor = SystemColors.Window };
            layout.Controls.Add(notes, 0, 2);
            layout.Controls.Add(downloadBar, 0, 3);
            DialogTheme.MarkMuted(downloadStatus);
            layout.Controls.Add(downloadStatus, 0, 4);
            browserFallback.LinkClicked += (sender, args) => AppInfo.OpenLink(this, result.DownloadUrl);
            layout.Controls.Add(browserFallback, 0, 5);

            var actions = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
                ColumnCount = 3, RowCount = 1, Margin = new Padding(0, 8, 0, 0)
            };
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            close = DialogLayout.Button(UiText.UpdateLater);
            close.Name = "remindLater";
            close.Anchor = AnchorStyles.Right;
            close.Click += (sender, args) =>
            {
                if (downloading && downloadCancel != null)
                {
                    downloadCancel.Cancel();
                    return;
                }
                Close();
            };
            skip = DialogLayout.Button(UiText.UpdateIgnore);
            skip.Name = "skipVersion";
            skip.Anchor = AnchorStyles.Left;
            skip.AccessibleDescription = UiText.UpdateIgnoreTip;
            skip.Click += (sender, args) =>
            {
                if (ignore(Version)) Close();
                else ThemedMessageBox.Show(this, UiText.UpdateIgnoreFailed, "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };
            var directInstaller = UpdateChecker.IsDirectInstallerUrl(result.DownloadUrl);
            download = DialogLayout.Button(directInstaller ? UiText.UpdateDownload : UiText.UpdateOpenReleases);
            download.Name = "downloadUpdate";
            download.Anchor = AnchorStyles.Right;
            download.Margin = new Padding(0, 0, 0, 4);
            DialogTheme.MarkPrimary(download);
            download.Click += (sender, args) => OnPrimaryAction();
            actions.Controls.Add(skip, 0, 0);
            actions.Controls.Add(close, 1, 0);
            actions.Controls.Add(download, 2, 0);
            layout.Controls.Add(actions, 0, 6);
            CancelButton = close;
            Controls.Add(layout);
            ActiveControl = close;
            FormClosed += (sender, args) =>
            {
                if (downloadCancel != null) { downloadCancel.Cancel(); downloadCancel.Dispose(); downloadCancel = null; }
            };
            DialogLayout.UseCrispText(this);
            Action syncMinimum = () =>
            {
                var wrapW = Math.Max(200, ClientSize.Width - layout.Padding.Horizontal - 4);
                versions.MaximumSize = new Size(wrapW, 0);
                downloadStatus.MaximumSize = new Size(wrapW, 0);
                var chromeW = Math.Max(16, Width - ClientSize.Width);
                var buttonsW = skip.PreferredSize.Width + close.PreferredSize.Width + download.PreferredSize.Width + layout.Padding.Horizontal + 36 + chromeW;
                var minW = Math.Max(DialogLayout.ScaleWidth(465, Font), buttonsW);
                var minH = Math.Max(MinimumSize.Height, DialogLayout.ScaleWidth(315, Font));
                if (MinimumSize.Width != minW || MinimumSize.Height != minH)
                    MinimumSize = new Size(minW, minH);
            };
            ClientSizeChanged += (sender, args) =>
            {
                var wrapW = Math.Max(200, ClientSize.Width - layout.Padding.Horizontal - 4);
                versions.MaximumSize = new Size(wrapW, 0);
                downloadStatus.MaximumSize = new Size(wrapW, 0);
            };
            FontChanged += (sender, args) => syncMinimum();
            Shown += (sender, args) => syncMinimum();
            syncMinimum();
        }

        private async void OnPrimaryAction()
        {
            if (downloading) return;
            if (!String.IsNullOrEmpty(downloadedPath) && File.Exists(downloadedPath))
            {
                LaunchDownloadedInstaller();
                return;
            }
            if (!UpdateChecker.IsDirectInstallerUrl(result.DownloadUrl))
            {
                AppInfo.OpenLink(this, result.DownloadUrl);
                return;
            }

            downloading = true;
            download.Enabled = false;
            skip.Enabled = false;
            close.Text = UiText.CommonCancel;
            downloadBar.Style = ProgressBarStyle.Marquee;
            downloadBar.Visible = true;
            downloadStatus.Text = UiText.UpdatePreparing;
            downloadStatus.Visible = true;
            browserFallback.Visible = true;
            if (downloadCancel != null) { downloadCancel.Dispose(); }
            downloadCancel = new CancellationTokenSource();
            var token = downloadCancel.Token;

            var progress = new Progress<UpdateDownloadProgress>(update =>
            {
                if (IsDisposed) return;
                if (!String.IsNullOrEmpty(update.Message)) downloadStatus.Text = update.Message;
                if (update.Percent >= 0)
                {
                    if (downloadBar.Style != ProgressBarStyle.Continuous) downloadBar.Style = ProgressBarStyle.Continuous;
                    downloadBar.Value = Math.Max(downloadBar.Minimum, Math.Min(downloadBar.Maximum, update.Percent));
                }
                else if (downloadBar.Style != ProgressBarStyle.Marquee)
                {
                    downloadBar.Style = ProgressBarStyle.Marquee;
                }
            });

            try
            {
                var installer = await UpdateChecker.DownloadInstallerAsync(result.DownloadUrl, Version, progress, token);
                if (IsDisposed) return;
                downloadedPath = installer.FilePath;
                downloadBar.Style = ProgressBarStyle.Continuous;
                downloadBar.Value = downloadBar.Maximum;
                downloadStatus.Text = installer.VerifiedSha256
                    ? UiText.UpdateDownloadedVerified
                    : UiText.UpdateDownloaded;
                download.Text = UiText.UpdateLaunchInstaller;
                download.Enabled = true;
                skip.Enabled = true;
                close.Text = UiText.UpdateLater;
            }
            catch (OperationCanceledException)
            {
                if (IsDisposed) return;
                downloadBar.Visible = false;
                downloadStatus.Text = UiText.UpdateDownloadCancelled;
                download.Text = UiText.UpdateDownload;
                download.Enabled = true;
                skip.Enabled = true;
                close.Text = UiText.UpdateLater;
            }
            catch (Exception error)
            {
                if (IsDisposed) return;
                AppPaths.LogError("in-app update download: " + error);
                downloadBar.Visible = false;
                downloadStatus.Text = error.Message;
                download.Text = UiText.UpdateRetryDownload;
                download.Enabled = true;
                skip.Enabled = true;
                close.Text = UiText.UpdateLater;
            }
            finally
            {
                downloading = false;
            }
        }

        private void LaunchDownloadedInstaller()
        {
            try
            {
                Process.Start(new ProcessStartInfo(downloadedPath) { UseShellExecute = true });
                Close();
            }
            catch (Exception error)
            {
                ThemedMessageBox.Show(this, UiText.Format(UiText.UpdateLaunchFailed, error.Message), "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        internal static void ShowResult(IWin32Window owner, UpdateResult result, bool manual)
        {
            var version = ReleaseVersion.Parse(result.Version);
            if (result.State != UpdateState.Available || version == null) return;
            if (!manual && (UpdatePreferences.IsIgnored(version) || (version.IsBeta && !UpdatePreferences.IncludeBeta))) return;
            var existing = Application.OpenForms.OfType<UpdateDialog>().FirstOrDefault(dialog => !dialog.IsDisposed);
            if (existing != null)
            {
                if (!manual) return;
                if (existing.Version == result.Version || existing.downloading) { existing.Activate(); return; }
                existing.Close();
            }
            DialogPlacement.Show(new UpdateDialog(result), owner);
        }
    }
}
