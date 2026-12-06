using System;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WordGit
{
    internal enum WorkspaceCloseAction { Ask, Current, All }

    internal static class WorkspaceClosePreferences
    {
        private const string Key = @"Software\WordGit\Workspace";
        private const string Preference = "WindowCloseAction";

        internal static WorkspaceCloseAction Action
        {
            get
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(Key))
                    {
                        var value = key == null ? null : key.GetValue(Preference);
                        if (Equals(value, (int)WorkspaceCloseAction.Current)) return WorkspaceCloseAction.Current;
                        if (Equals(value, (int)WorkspaceCloseAction.All)) return WorkspaceCloseAction.All;
                    }
                }
                catch (Exception error) { AppPaths.LogError("read workspace close preference: " + error); }
                return WorkspaceCloseAction.Ask;
            }
            set
            {
                try
                {
                    using (var key = Registry.CurrentUser.CreateSubKey(Key))
                        key.SetValue(Preference, (int)value, RegistryValueKind.DWord);
                }
                catch (Exception error) { AppPaths.LogError("write workspace close preference: " + error); }
            }
        }
    }

    internal static class WorkspacePreferences
    {
        internal const int MaxHistory = 20;
        private const string Key = @"Software\WordGit\Workspace";
        private const string FolderValue = "LastFolder";
        private const string HistoryValue = "HistoryFiles";

        internal static string LastFolder
        {
            get
            {
                try
                {
                    using (var key = Registry.CurrentUser.OpenSubKey(Key))
                    {
                        var value = key == null ? null : key.GetValue(FolderValue) as string;
                        return String.IsNullOrWhiteSpace(value) ? null : value;
                    }
                }
                catch (Exception error) { AppPaths.LogError("read workspace folder: " + error); return null; }
            }
            set
            {
                try
                {
                    using (var key = Registry.CurrentUser.CreateSubKey(Key))
                    {
                        if (String.IsNullOrWhiteSpace(value)) key.DeleteValue(FolderValue, false);
                        else key.SetValue(FolderValue, value, RegistryValueKind.String);
                    }
                }
                catch (Exception error) { AppPaths.LogError("write workspace folder: " + error); }
            }
        }

        internal static string[] LoadHistory()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(Key))
                {
                    var items = key == null ? null : key.GetValue(HistoryValue) as string[];
                    if (items == null) return new string[0];
                    var result = new System.Collections.Generic.List<string>();
                    foreach (var item in items)
                    {
                        if (String.IsNullOrWhiteSpace(item)) continue;
                        if (result.Exists(existing => String.Equals(existing, item, StringComparison.OrdinalIgnoreCase))) continue;
                        result.Add(item);
                        if (result.Count >= MaxHistory) break;
                    }
                    return result.ToArray();
                }
            }
            catch (Exception error) { AppPaths.LogError("read workspace history: " + error); return new string[0]; }
        }

        internal static void SaveHistory(System.Collections.Generic.IEnumerable<string> paths)
        {
            try
            {
                var result = new System.Collections.Generic.List<string>();
                if (paths != null)
                {
                    foreach (var item in paths)
                    {
                        if (String.IsNullOrWhiteSpace(item)) continue;
                        if (result.Exists(existing => String.Equals(existing, item, StringComparison.OrdinalIgnoreCase))) continue;
                        result.Add(item);
                        if (result.Count >= MaxHistory) break;
                    }
                }
                using (var key = Registry.CurrentUser.CreateSubKey(Key))
                    key.SetValue(HistoryValue, result.ToArray(), RegistryValueKind.MultiString);
            }
            catch (Exception error) { AppPaths.LogError("write workspace history: " + error); }
        }
    }

    internal sealed class WorkspaceCloseTrigger : NativeWindow
    {
        private const int WindowClose = 0x0010;
        private const int SystemCommand = 0x0112;
        private const int CloseCommand = 0xF060;
        private readonly Func<int, bool> request;

        internal WorkspaceCloseTrigger(Func<int, bool> request) { this.request = request; }

        internal void Watch(int handle)
        {
            var target = new IntPtr(handle);
            if (Handle == target) return;
            if (Handle != IntPtr.Zero) ReleaseHandle();
            if (target != IntPtr.Zero) AssignHandle(target);
        }

        protected override void WndProc(ref Message message)
        {
            if ((message.Msg == WindowClose ||
                (message.Msg == SystemCommand && (message.WParam.ToInt64() & 0xFFF0) == CloseCommand)) &&
                request(message.HWnd.ToInt32()))
            {
                message.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref message);
        }
    }

    internal sealed class WorkspaceCloseDialog : Form
    {
        private readonly CheckBox remember = new CheckBox { Text = UiText.WorkspaceCloseRemember, AutoSize = true };
        internal WorkspaceCloseAction Choice { get; private set; }
        internal bool Remember { get { return remember.Checked; } }

        internal WorkspaceCloseDialog(int count)
        {
            Text = UiText.WorkspaceCloseTitle;
            Font = DialogLayout.UiFont;
            AutoScaleMode = AutoScaleMode.Font;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            ShowInTaskbar = false;
            MinimizeBox = MaximizeBox = false;
            AutoSize = true;
            AutoSizeMode = AutoSizeMode.GrowAndShrink;

            var layout = DialogLayout.Stack(3);
            layout.AutoSize = true;
            layout.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            layout.Dock = DockStyle.None;
            layout.MinimumSize = new Size(480, 0);
            layout.Padding = new Padding(16, 15, 16, 18);
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(DialogLayout.Label(UiText.Format(UiText.WorkspaceCloseIntro, count)), 0, 0);
            remember.Margin = new Padding(0, 12, 0, 12);
            layout.Controls.Add(remember, 0, 1);

            var actions = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
                ColumnCount = 4, RowCount = 1, Margin = Padding.Empty
            };
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            actions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            actions.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var all = DialogLayout.Button(UiText.WorkspaceCloseAll);
            all.Name = "closeAllTabs";
            var current = DialogLayout.Button(UiText.WorkspaceCloseCurrent);
            current.Name = "closeCurrentTab";
            var cancel = DialogLayout.Button(UiText.CommonCancel);
            all.Click += (sender, args) => Choose(WorkspaceCloseAction.All);
            current.Click += (sender, args) => Choose(WorkspaceCloseAction.Current);
            cancel.DialogResult = DialogResult.Cancel;
            cancel.Margin = Padding.Empty;
            actions.Controls.Add(all, 1, 0);
            actions.Controls.Add(current, 2, 0);
            actions.Controls.Add(cancel, 3, 0);
            layout.Controls.Add(actions, 0, 2);
            Controls.Add(layout);
            AcceptButton = current;
            CancelButton = cancel;
            DialogLayout.UseCrispText(this);
        }

        private void Choose(WorkspaceCloseAction choice)
        {
            Choice = choice;
            DialogResult = DialogResult.OK;
        }
    }
}
