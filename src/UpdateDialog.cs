using System;
using System.Drawing;
using System.Linq;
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

        internal UpdateDialog(UpdateResult result, Func<string, bool> ignoreRelease = null)
        {
            var ignore = ignoreRelease ?? UpdatePreferences.Ignore;
            Version = result.Version;
            Text = UiText.UpdateFoundTitle;
            Font = DialogLayout.UiFont;
            AutoScaleMode = AutoScaleMode.Font;
            ShowInTaskbar = false;
            MinimizeBox = MaximizeBox = false;
            ClientSize = new Size(555, 365);
            MinimumSize = new Size(445, 300);

            var layout = DialogLayout.Stack(4);
            layout.Dock = DockStyle.Fill;
            layout.Padding = new Padding(16, 14, 16, 10);
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var versions = DialogLayout.Label(result.Message);
            versions.Name = "releaseVersions";
            versions.Margin = new Padding(0, 0, 0, 12);
            layout.Controls.Add(versions, 0, 0);
            layout.Controls.Add(DialogLayout.Label(UiText.UpdateNotes), 0, 1);
            var notes = new TextBox { Name = "releaseNotes", AccessibleName = UiText.UpdateNotes,
                Multiline = true, ReadOnly = true, TabStop = false, ScrollBars = ScrollBars.Vertical,
                Text = result.Notes.Replace("\r\n", "\n").Replace("\n", Environment.NewLine),
                Dock = DockStyle.Fill, Margin = new Padding(0, 5, 0, 8), BackColor = SystemColors.Window };
            layout.Controls.Add(notes, 0, 2);

            var actions = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
                ColumnCount = 3, RowCount = 1, Margin = new Padding(0, 10, 0, 0)
            };
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var close = DialogLayout.Button(UiText.UpdateLater);
            close.Name = "remindLater";
            close.Anchor = AnchorStyles.Right;
            close.Click += (sender, args) => Close();
            var skip = DialogLayout.Button(UiText.UpdateIgnore);
            skip.Name = "skipVersion";
            skip.Anchor = AnchorStyles.Left;
            skip.AccessibleDescription = UiText.UpdateIgnoreTip;
            skip.Click += (sender, args) =>
            {
                if (ignore(Version)) Close();
                else ThemedMessageBox.Show(this, UiText.UpdateIgnoreFailed, "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            };
            var download = DialogLayout.Button(result.DownloadUrl.StartsWith(AppInfo.ReleasesUrl + "/download/", StringComparison.Ordinal)
                ? UiText.UpdateDownload : UiText.UpdateOpenReleases);
            download.Name = "downloadUpdate";
            download.Anchor = AnchorStyles.Right;
            download.Margin = new Padding(0, 0, 0, 4);
            DialogTheme.MarkPrimary(download);
            download.Click += (sender, args) => AppInfo.OpenLink(this, result.DownloadUrl);
            actions.Controls.Add(skip, 0, 0);
            actions.Controls.Add(close, 1, 0);
            actions.Controls.Add(download, 2, 0);
            layout.Controls.Add(actions, 0, 3);
            CancelButton = close;
            Controls.Add(layout);
            ActiveControl = close;
            DialogLayout.UseCrispText(this);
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
                if (existing.Version == result.Version) { existing.Activate(); return; }
                existing.Close();
            }
            DialogPlacement.Show(new UpdateDialog(result), owner);
        }
    }
}
