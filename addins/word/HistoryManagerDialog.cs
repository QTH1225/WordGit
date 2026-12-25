// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WordGit
{
    internal sealed class HistoryManagerDialog : Form
    {
        private readonly string document;
        private readonly Label hint = DialogLayout.Label(UiText.SettingsStorageLoading);
        private readonly TextBox search = new TextBox { Dock = DockStyle.Fill, AccessibleName = UiText.BindingSearch };
        private readonly ListBox list = new ListBox { Dock = DockStyle.Fill, IntegralHeight = false, HorizontalScrollbar = true };
        private readonly TextBox detail = new TextBox { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
        private readonly Button start = DialogLayout.Button(UiText.BindingStart);
        private readonly Button inherit = DialogLayout.Button(UiText.BindingInherit);
        private readonly Button link = DialogLayout.Button(UiText.BindingLink);
        private readonly List<Dictionary<string, object>> visibleRows = new List<Dictionary<string, object>>();
        private Dictionary<string, object> inventory;
        private int selection;
        private bool saving;
        internal bool Changed { get; private set; }

        internal HistoryManagerDialog(string path)
        {
            document = path ?? "";
            Text = UiText.BindingTitle;
            Font = DialogLayout.UiFont;
            StartPosition = FormStartPosition.CenterParent;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(DialogLayout.ScaleWidth(760, Font), DialogLayout.ScaleWidth(520, Font));
            MinimumSize = new Size(530, 390);
            var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 1, RowCount = 7 };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (int i = 0; i < 7; i++)
                layout.RowStyles.Add(i == 4 || i == 5 ? new RowStyle(SizeType.Percent, 50) : new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);
            var target = DialogLayout.Label(document);
            target.AutoSize = false;
            target.AutoEllipsis = true;
            target.Height = Font.Height + 8;
            target.Dock = DockStyle.Top;
            layout.Controls.Add(target, 0, 0);
            layout.Controls.Add(hint, 0, 1);
            layout.Controls.Add(DialogLayout.Label(UiText.BindingSearch), 0, 2);
            layout.Controls.Add(search, 0, 3);
            layout.Controls.Add(list, 0, 4);
            layout.Controls.Add(detail, 0, 5);
            var actions = DialogLayout.Buttons(false);
            actions.WrapContents = true;
            actions.Dock = DockStyle.Fill;
            var close = DialogLayout.Button(UiText.CommonClose);
            close.DialogResult = DialogResult.Cancel;
            CancelButton = close;
            start.Enabled = inherit.Enabled = link.Enabled = false;
            actions.Controls.AddRange(new Control[] { start, inherit, link, close });
            layout.Controls.Add(actions, 0, 6);
            layout.Resize += (s, e) => hint.MaximumSize = new Size(Math.Max(220, layout.ClientSize.Width - 48), 0);
            Shown += async (s, e) => await ReloadAsync();
            list.SelectedIndexChanged += async (s, e) => await SelectAsync();
            search.TextChanged += (s, e) => FilterRows();
            start.Click += async (s, e) => await ChangeAsync("start");
            inherit.Click += async (s, e) => await ChangeAsync("inherit");
            link.Click += async (s, e) => await ChangeAsync("link");
            FormClosing += (s, e) => e.Cancel = saving;
            DialogLayout.UseCrispText(this);
            DialogTheme.Apply(this);
        }

        private async Task ReloadAsync()
        {
            try
            {
                var data = await Task.Run(() => ServiceClient.Connect().Bindings("list", document));
                if (IsDisposed) return;
                inventory = data;
                hint.Text = Json.Bool(data, "conflict") ? UiText.BindingConflict : UiText.BindingHint;
                search.Clear();
                FilterRows();
            }
            catch (Exception error) { if (!IsDisposed) hint.Text = Diagnostics.FormatUserError(error); }
        }

        private void FilterRows()
        {
            selection++;
            start.Enabled = inherit.Enabled = link.Enabled = false;
            list.Items.Clear();
            visibleRows.Clear();
            foreach (var item in Json.Array(inventory, "rows"))
            {
                var row = item as Dictionary<string, object>;
                var label = Json.String(row, "label");
                if (label.IndexOf(search.Text.Trim(), StringComparison.OrdinalIgnoreCase) < 0) continue;
                visibleRows.Add(row);
                list.Items.Add(label);
            }
            if (list.Items.Count > 0) list.SelectedIndex = 0;
            else detail.Text = UiText.BindingEmpty;
        }

        private async Task SelectAsync()
        {
            var version = ++selection;
            start.Enabled = inherit.Enabled = link.Enabled = false;
            if (list.SelectedIndex < 0) return;
            var row = visibleRows[list.SelectedIndex];
            var key = Json.String(row, "key");
            detail.Text = UiText.SettingsStorageLoading;
            try
            {
                var data = await Task.Run(() => ServiceClient.Connect().Bindings("detail", document, key));
                if (IsDisposed || selection != version) return;
                detail.Text = UiText.Format(UiText.BindingDetail, Json.Int(data, "count"), String.Join(", ", Json.Strings(data, "branches")))
                    + Environment.NewLine + Json.String(data, "detail").Replace("\n", Environment.NewLine);
                start.Enabled = Json.Bool(row, "current") && Json.Bool(inventory, "canStart");
                inherit.Enabled = start.Enabled && Json.Bool(inventory, "conflict");
                link.Enabled = Json.Bool(row, "canLink");
            }
            catch (Exception error) { if (!IsDisposed && selection == version) detail.Text = Diagnostics.FormatUserError(error); }
        }

        private async Task ChangeAsync(string action)
        {
            if (list.SelectedIndex < 0 || saving) return;
            var row = visibleRows[list.SelectedIndex];
            var question = action == "start" ? UiText.Format(UiText.BindingStartConfirm, document)
                : UiText.Format(UiText.BindingLinkConfirm, document, Json.String(row, "label"));
            if (ThemedMessageBox.Show(this, question, Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question,
                MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            saving = true;
            Enabled = false;
            try
            {
                await Task.Run(() => ServiceClient.Connect().Bindings(action, document, Json.String(row, "key"), Json.String(inventory, "token")));
                Changed = true;
                await ReloadAsync();
            }
            catch (Exception error) { detail.Text = Diagnostics.FormatUserError(error); }
            finally { Enabled = true; saving = false; }
        }
    }
}
