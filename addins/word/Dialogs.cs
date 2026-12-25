using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WordGit
{
    internal enum HistoryAction { Compare, Export, Restore, Merge, Preview, DiffSummary, CreateBranch, SwitchBranch, MergeBranch, DeleteBranch, CompareLatest, Commit, ImportReview, LinkRemote, FetchRemote, PullRemote, PushRemote, CreateTag, DeleteTag, ManageHistory }

    internal static class DialogLayout
    {
        private static readonly Font CachedUiFont = CreateUiFont();
        private static readonly Icon CachedAppIcon = LoadAppIcon();

        // Matches Office Ribbon's crisp Windows UI typeface while honoring system font sizing.
        internal static Font UiFont { get { return CachedUiFont; } }

        // Embedded multi-resolution WordGit logo icon used across all plugin dialogs.
        internal static Icon AppIcon { get { return CachedAppIcon; } }

        private static Icon LoadAppIcon()
        {
            try
            {
                using (var stream = typeof(DialogLayout).Assembly.GetManifestResourceStream("WordGit.AppIcon.ico"))
                {
                    if (stream == null) return null;
                    return new Icon(stream);
                }
            }
            catch (Exception) { return null; }
        }

        // Loads a standalone Bitmap copy of the embedded sponsor QR code so callers own and dispose it safely.
        internal static Bitmap LoadSponsorQrBitmap()
        {
            try
            {
                using (var stream = typeof(DialogLayout).Assembly.GetManifestResourceStream("WordGit.SponsorQr.jpg"))
                {
                    if (stream == null) return null;
                    using (var image = Image.FromStream(stream))
                        return new Bitmap(image);
                }
            }
            catch (Exception) { return null; }
        }

        private static Font CreateUiFont()
        {
            var fallback = SystemFonts.MessageBoxFont;
            var size = fallback == null ? 9f : fallback.SizeInPoints;
            try
            {
                var preferred = new Font("Microsoft YaHei UI", size, FontStyle.Regular, GraphicsUnit.Point);
                if (String.Equals(preferred.Name, "Microsoft YaHei UI", StringComparison.OrdinalIgnoreCase))
                    return preferred;
                preferred.Dispose();
            }
            catch (ArgumentException) { }
            return fallback ?? Control.DefaultFont;
        }

        // WinForms inside a native COM host (WINWORD.EXE) defaults to legacy GDI+ text rendering
        // (UseCompatibleTextRendering = true), which renders Microsoft YaHei UI thin and blurry.
        // Switching controls to native GDI TextRenderer enables crisp ClearType subpixel rendering.
        // Also applies the WordGit brand icon whenever called on a Form.
        internal static void UseCrispText(Control root)
        {
            if (root == null) return;
            var form = root as Form;
            if (form != null && AppIcon != null) form.Icon = AppIcon;
            var label = root as Label;
            if (label != null) label.UseCompatibleTextRendering = false;
            var button = root as ButtonBase;
            if (button != null) button.UseCompatibleTextRendering = false;
            foreach (Control child in root.Controls) UseCrispText(child);
            if (form != null) DialogTheme.Apply(form);
        }

        public static TableLayoutPanel Stack(int rows)
        {
            return new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = rows, Padding = new Padding(14) };
        }

        public static Label Label(string text)
        {
            return new Label { Text = text, AutoSize = true, UseCompatibleTextRendering = false, Margin = new Padding(0, 4, 0, 7) };
        }

        public static Button Button(string label)
        {
            return new Button { Text = label, AutoSize = true, UseCompatibleTextRendering = false, Padding = new Padding(8, 3, 8, 3), Margin = new Padding(0, 0, 8, 4) };
        }

        public static FlowLayoutPanel Buttons(bool rightAligned)
        {
            return new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Fill,
                WrapContents = false, Margin = new Padding(0, 10, 0, 0),
                FlowDirection = rightAligned ? FlowDirection.RightToLeft : FlowDirection.LeftToRight };
        }

        public static int ScaleWidth(int baseWidth, Font font)
        {
            var ratio = font == null ? 1.0 : Math.Max(1.0, font.Height / 15.0);
            var factor = 1.0 + (ratio - 1.0) * 0.55;
            var scaled = (int)Math.Round(baseWidth * factor);
            var limit = Math.Max(baseWidth, Screen.PrimaryScreen.WorkingArea.Width * 3 / 4);
            return Math.Min(limit, Math.Max(baseWidth, scaled));
        }

        public static void FitContentHeight(Form dialog, Control layout, Action<int> updateWrapWidth, bool updateMinimum = true)
        {
            var syncing = false;
            Action sync = () =>
            {
                if (syncing || dialog.IsDisposed || layout.IsDisposed) return;
                syncing = true;
                try
                {
                    var wrapWidth = Math.Max(180, dialog.ClientSize.Width - layout.Padding.Horizontal - 4);
                    if (updateWrapWidth != null) updateWrapWidth(wrapWidth);
                    layout.PerformLayout();
                    var preferred = layout.GetPreferredSize(new Size(dialog.ClientSize.Width, 0)).Height;
                    var contentHeight = Math.Max(layout.Height, preferred);
                    var chromeHeight = Math.Max(0, dialog.Height - dialog.ClientSize.Height);
                    var workHeight = Screen.FromControl(dialog).WorkingArea.Height;
                    var maxFormHeight = Math.Max(240, workHeight - 24);
                    var maxClientHeight = Math.Max(200, maxFormHeight - chromeHeight);
                    var targetClientHeight = Math.Min(maxClientHeight, contentHeight);
                    if (updateMinimum)
                    {
                        var minHeight = Math.Min(maxFormHeight, targetClientHeight + chromeHeight);
                        if (dialog.MinimumSize.Height != minHeight)
                            dialog.MinimumSize = new Size(dialog.MinimumSize.Width, minHeight);
                    }
                    if (targetClientHeight > 0 && dialog.ClientSize.Height != targetClientHeight)
                        dialog.ClientSize = new Size(dialog.ClientSize.Width, targetClientHeight);
                }
                finally { syncing = false; }
            };
            dialog.ClientSizeChanged += (sender, args) =>
            {
                if (syncing || dialog.IsDisposed || layout.IsDisposed) return;
                var wrapWidth = Math.Max(180, dialog.ClientSize.Width - layout.Padding.Horizontal - 4);
                if (updateWrapWidth != null) updateWrapWidth(wrapWidth);
                if (layout.Height > dialog.ClientSize.Height) sync();
            };
            layout.SizeChanged += (sender, args) => sync();
            dialog.FontChanged += (sender, args) => sync();
            dialog.Shown += (sender, args) => sync();
            sync();
        }
    }

    internal sealed class HistoryDialog : Form
    {
        private readonly DataGridView history = new DataGridView();
        private readonly TextBox details = new TextBox { ReadOnly = true, Multiline = true, ScrollBars = ScrollBars.Vertical, Dock = DockStyle.Fill, TabStop = true };
        private bool resettingBranchFilter;
        private readonly Dictionary<HistoryAction, Button> buttons = new Dictionary<HistoryAction, Button>();
        private List<Revision> revisions;
        private CommitHistory commits;
        private readonly CommitHistory allCommits;
        private readonly string branch;
        private readonly Func<string, CommitHistory> loadBranch;
        private readonly ComboBox branchFilter = new ThemedComboBox { Name = "branchFilter", DropDownStyle = ComboBoxStyle.DropDownList, Width = 150 };
        public HistoryAction Action { get; private set; }
        public Revision Basis { get; private set; }
        public Revision Other { get; private set; }
        public string SelectedBranch
        {
            get
            {
                var option = branchFilter.SelectedItem as BranchOption;
                return option == null ? null : option.Branch;
            }
        }

        // Buttons are named "history" + the action they complete, e.g. historyCompare.
        internal static string ButtonName(HistoryAction action) { return "history" + action; }

        // branches is the kernel's branch filter (status view.branchFilter), "all branches" first.
        public HistoryDialog(string name, CommitHistory versions, bool allowRestore, string head, string branch = "main",
            BranchOption[] branches = null, Func<string, CommitHistory> loadBranch = null, HistoryAction? command = null)
        {
            commits = versions ?? CommitHistory.Empty;
            allCommits = commits;
            revisions = commits.Revisions;
            this.branch = branch;
            this.loadBranch = loadBranch;
            Text = UiText.HistoryTitle;
            StartPosition = FormStartPosition.CenterParent;
            Font = DialogLayout.UiFont;
            AutoScaleMode = AutoScaleMode.Font;
            ClientSize = new Size(DialogLayout.ScaleWidth(940, Font), DialogLayout.ScaleWidth(575, Font));
            MinimumSize = new Size(DialogLayout.ScaleWidth(790, Font), DialogLayout.ScaleWidth(470, Font));
            MinimizeBox = false;
            var layout = DialogLayout.Stack(7);
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 72));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 28));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);

            var displayName = name.Length <= 45 ? name : name.Substring(0, 42) + "…";
            var header = DialogLayout.Label(UiText.Format(UiText.HistoryHeader, displayName, ShortBranch(branch)));
            header.AccessibleDescription = UiText.Format(UiText.HistoryHeaderName, name, branch);
            header.Font = new Font(Font, FontStyle.Bold);
            layout.Controls.Add(header, 0, 0);
            var branchBar = DialogLayout.Buttons(false);
            branchBar.WrapContents = true;
            branchBar.Margin = new Padding(0, 2, 0, 0);
            branchBar.Controls.Add(DialogLayout.Label(UiText.HistoryBranchView));
            branchBar.Controls.Add(branchFilter);
            branchFilter.Items.AddRange(branches ?? new BranchOption[0]);
            if (branchFilter.Items.Count > 0) branchFilter.SelectedIndex = 0;
            branchFilter.SelectedIndexChanged += (sender, args) =>
            {
                if (resettingBranchFilter) return;
                try { FilterGraph(); }
                catch (Exception error)
                {
                    resettingBranchFilter = true;
                    try { if (branchFilter.Items.Count > 0) branchFilter.SelectedIndex = 0; }
                    finally { resettingBranchFilter = false; }
                    ThemedMessageBox.Show(this, error.Message, "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            };
            if (allowRestore && !command.HasValue)
            {
                Add(branchBar, UiText.HistoryCreateFromSelected, HistoryAction.CreateBranch);
                Add(branchBar, UiText.ActionSwitchBranch, HistoryAction.SwitchBranch);
                Add(branchBar, UiText.HistoryMergeBranch, HistoryAction.MergeBranch);
            }
            layout.Controls.Add(branchBar, 0, 1);
            var hintLabel = DialogLayout.Label(SelectionHint(command));
            DialogTheme.MarkMuted(hintLabel);
            layout.Controls.Add(hintLabel, 0, 2);
            history.MultiSelect = !command.HasValue || command == HistoryAction.Compare || command == HistoryAction.Merge;
            ConfigureGrid();
            layout.Controls.Add(history, 0, 3);
            layout.Controls.Add(DialogLayout.Label(UiText.HistoryDetails), 0, 4);
            layout.Controls.Add(details, 0, 5);
            var actions = DialogLayout.Buttons(false);
            actions.WrapContents = true;
            layout.Controls.Add(actions, 0, 6);
            AddVersionAction(actions, UiText.HistoryOpenPreview, HistoryAction.Preview, command);
            AddVersionAction(actions, UiText.ActionCompare, HistoryAction.Compare, command);
            AddVersionAction(actions, UiText.ActionExport, HistoryAction.Export, command);
            if (allowRestore) AddVersionAction(actions, UiText.HistoryRestore, HistoryAction.Restore, command);
            if (allowRestore) AddVersionAction(actions, UiText.ActionImportReview, HistoryAction.ImportReview, command);
            if (command == HistoryAction.Merge) AddVersionAction(actions, UiText.ActionMergeVersions, HistoryAction.Merge, command);
            if (command == HistoryAction.CreateBranch) AddVersionAction(actions, UiText.ActionCreateBranch, HistoryAction.CreateBranch, command);
            var close = DialogLayout.Button(command.HasValue ? UiText.CommonCancel : UiText.CommonClose);
            close.DialogResult = DialogResult.Cancel;
            actions.Controls.Add(close);
            CancelButton = close;
            history.SelectionChanged += (sender, args) => ShowSelection();
            history.CellDoubleClick += (sender, args) =>
            {
                if (args.RowIndex < 0) return;
                var action = command.HasValue ? command.Value : HistoryAction.Preview;
                if (buttons.ContainsKey(action) && buttons[action].Enabled) Complete(action);
            };
            if (revisions.Count > 0)
            {
                var preferred = command == HistoryAction.CreateBranch ? revisions.FindIndex(revision => revision.Id == head) : 0;
                var row = history.Rows[Math.Max(0, preferred)];
                history.CurrentCell = row.Cells[1];
                row.Selected = true;
            }
            ShowSelection();
            Action syncHistoryWrap = () =>
            {
                var wrapW = Math.Max(240, ClientSize.Width - layout.Padding.Horizontal - 4);
                header.MaximumSize = new Size(wrapW, 0);
                hintLabel.MaximumSize = new Size(wrapW, 0);
            };
            ClientSizeChanged += (sender, args) => syncHistoryWrap();
            FontChanged += (sender, args) =>
            {
                var previousHeaderFont = header.Font;
                header.Font = new Font(Font, FontStyle.Bold);
                if (previousHeaderFont != null && !ReferenceEquals(previousHeaderFont, Font)) previousHeaderFont.Dispose();
                MinimumSize = new Size(DialogLayout.ScaleWidth(790, Font), DialogLayout.ScaleWidth(470, Font));
                syncHistoryWrap();
            };
            DialogLayout.UseCrispText(this);
            syncHistoryWrap();
        }

        private void AddVersionAction(FlowLayoutPanel panel, string label, HistoryAction action, HistoryAction? command)
        {
            if (command.HasValue && command != action) return;
            Add(panel, label, action);
            if (command.HasValue)
            {
                Text = "WordGit · " + label;
                AcceptButton = buttons[action];
            }
        }

        private static string SelectionHint(HistoryAction? command)
        {
            switch (command)
            {
                case HistoryAction.Preview: return UiText.HistoryHintPreview;
                case HistoryAction.Compare: return UiText.Format(UiText.HistoryHintCompare, "Ctrl");
                case HistoryAction.Export: return UiText.HistoryHintExport;
                case HistoryAction.Restore: return UiText.HistoryHintRestore;
                case HistoryAction.CreateBranch: return UiText.HistoryHintCreateBranch;
                case HistoryAction.Merge: return UiText.Format(UiText.HistoryHintMerge, "Ctrl");
                default: return UiText.HistoryHintDefault;
            }
        }

        private static string ShortBranch(string value) { return value.Length > 24 ? value.Substring(0, 21) + "…" : value; }

        private void FilterGraph()
        {
            var selected = SelectedBranch;
            var filtered = selected == null || loadBranch == null ? allCommits : loadBranch(selected) ?? CommitHistory.Empty;
            history.ClearSelection();
            history.RowCount = 0;
            commits = filtered;
            revisions = filtered.Revisions;
            history.RowCount = revisions.Count;
            if (revisions.Count > 0)
            {
                history.CurrentCell = history.Rows[0].Cells[1];
                history.Rows[0].Selected = true;
            }
            history.Invalidate();
            ShowSelection();
        }

        private void ConfigureGrid()
        {
            history.Dock = DockStyle.Fill;
            history.BackgroundColor = SystemColors.Window;
            history.BorderStyle = BorderStyle.FixedSingle;
            history.CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal;
            history.ColumnHeadersHeightSizeMode = DataGridViewColumnHeadersHeightSizeMode.AutoSize;
            history.ReadOnly = true;
            history.AllowUserToAddRows = false;
            history.AllowUserToDeleteRows = false;
            history.AllowUserToResizeRows = false;
            history.RowHeadersVisible = false;
            history.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            history.Margin = new Padding(0);
            history.RowTemplate.Height = Math.Max(28, Font.Height + 14);
            var graphWidth = Math.Max(64, 19 * commits.Lanes + 16);
            using (var g = CreateGraphics())
                graphWidth = Math.Max(64, (int)Math.Round(graphWidth * (g.DpiX / 96f)));
            Column(UiText.HistoryColumnGraph, graphWidth);
            Column(UiText.HistoryColumnMessage, 220).AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill;
            Column(UiText.HistoryColumnHash, 90);
            Column(UiText.HistoryColumnAuthor, 105);
            Column(UiText.HistoryColumnTime, 161);
            history.VirtualMode = true;
            history.CellValueNeeded += (sender, args) =>
            {
                if (args.RowIndex < 0 || args.RowIndex >= revisions.Count) return;
                var revision = revisions[args.RowIndex];
                switch (args.ColumnIndex)
                {
                    case 1: args.Value = Description(revision); break;
                    case 2: args.Value = revision.ShortId; break;
                    case 3: args.Value = revision.Author; break;
                    case 4: args.Value = revision.DateText; break;
                }
            };
            history.RowCount = revisions.Count;
            history.CellPainting += PaintGraph;
        }

        private DataGridViewColumn Column(string name, int width)
        {
            var column = new DataGridViewTextBoxColumn { HeaderText = name, Width = width, MinimumWidth = Math.Min(width, 100),
                SortMode = DataGridViewColumnSortMode.NotSortable };
            history.Columns.Add(column);
            return column;
        }

        private static string Description(Revision revision)
        {
            return revision.References.Length == 0 ? revision.Subject : "[" + String.Join(" · ", revision.References) + "]  " + revision.Subject;
        }

        private void PaintGraph(object sender, DataGridViewCellPaintingEventArgs args)
        {
            if (args.RowIndex >= 0 && args.ColumnIndex == 0) CommitGraph.Paint(args, commits.Row(args.RowIndex), 18, PaneTheme.Current().IsDark);
        }

        private void Add(FlowLayoutPanel panel, string label, HistoryAction action)
        {
            var button = DialogLayout.Button(label);
            button.Name = ButtonName(action);
            button.Click += (sender, args) => Complete(action);
            buttons.Add(action, button);
            panel.Controls.Add(button);
        }

        private void ShowSelection()
        {
            var selection = history.SelectedRows.Cast<DataGridViewRow>()
                .Where(row => row.Index >= 0 && row.Index < revisions.Count)
                .OrderBy(row => row.Index).Select(row => revisions[row.Index]).ToArray();
            foreach (var action in buttons)
                action.Value.Enabled = action.Key == HistoryAction.SwitchBranch || action.Key == HistoryAction.MergeBranch
                    ? SelectedBranch != null && SelectedBranch != branch
                    : action.Key == HistoryAction.ImportReview ? revisions.Count > 0
                    : action.Key == HistoryAction.Merge ? selection.Length == 2
                    : selection.Length == 1 || (selection.Length == 2 && action.Key == HistoryAction.Compare);
            if (selection.Length == 0) { details.Text = UiText.HistorySelectOne; return; }
            var revision = selection[selection.Length - 1];
            if (selection.Length == 2)
            {
                details.Lines = new[] { UiText.Format(UiText.HistoryDetailBasis, revision.ShortId, Description(revision)),
                    UiText.Format(UiText.HistoryDetailTarget, selection[0].ShortId, Description(selection[0])) };
                return;
            }
            details.Lines = new[] { revision.Message.Replace("\r\n", "\n").Replace("\n", Environment.NewLine), revision.Author + "   ·   " + revision.Date.ToLocalTime().ToString("yyyy-MM-dd HH:mm:ss zzz"),
                UiText.Format(UiText.HistoryDetailCommit, revision.Id),
                UiText.Format(UiText.HistoryDetailParents, revision.Parents.Length == 0 ? UiText.HistoryNoParents : String.Join(" · ", revision.Parents.Select(parent => parent.Length <= 8 ? parent : parent.Substring(0, 8)))) };
        }

        private void Complete(HistoryAction action)
        {
            Button button;
            if (!buttons.TryGetValue(action, out button) || !button.Enabled) return;
            var selected = history.SelectedRows.Cast<DataGridViewRow>().Select(row => row.Index).OrderBy(index => index).ToArray();
            Basis = selected.Length > 0 ? revisions[selected[selected.Length - 1]] : null;
            Other = selected.Length == 2 ? revisions[selected[0]] : null;
            Action = action;
            DialogResult = DialogResult.OK;
        }
    }

    internal static class Dialogs
    {
        internal static Form BranchForm(string name, string current, string[] branches, HistoryAction action, out ComboBox field)
        {
            var merge = action == HistoryAction.MergeBranch;
            var delete = action == HistoryAction.DeleteBranch;
            var caption = delete ? UiText.ActionDeleteBranch : (merge ? UiText.ActionMergeBranch : UiText.ActionSwitchBranch);
            var dialog = new Form { Text = "WordGit · " + caption, StartPosition = FormStartPosition.CenterParent,
                FormBorderStyle = FormBorderStyle.Sizable, MaximizeBox = false, MinimizeBox = false,
                Font = DialogLayout.UiFont, AutoScaleMode = AutoScaleMode.Font };
            var width = DialogLayout.ScaleWidth(510, dialog.Font);
            dialog.ClientSize = new Size(width, 240);
            dialog.MinimumSize = new Size(Math.Min(width, DialogLayout.ScaleWidth(440, dialog.Font)), 240);
            var layout = DialogLayout.Stack(5);
            layout.Dock = DockStyle.Top;
            layout.AutoSize = true;
            layout.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (var row = 0; row < 5; row++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            dialog.Controls.Add(layout);
            var heading = DialogLayout.Label(UiText.Format(UiText.HistoryHeader, name, current));
            heading.AutoEllipsis = true;
            heading.AutoSize = false;
            heading.Dock = DockStyle.Fill;
            heading.Height = dialog.Font.Height + 10;
            layout.Controls.Add(heading, 0, 0);
            var label = delete ? UiText.BranchMergedLabel : (merge ? UiText.BranchSourceLabel : UiText.BranchTargetLabel);
            layout.Controls.Add(DialogLayout.Label(label), 0, 1);
            field = new ThemedComboBox { AccessibleName = label, Dock = DockStyle.Top, DropDownStyle = ComboBoxStyle.DropDownList };
            field.Items.AddRange(branches);
            field.SelectedIndex = 0;
            layout.Controls.Add(field, 0, 2);
            var hint = DialogLayout.Label(delete ? UiText.BranchDeleteNote
                : (merge ? UiText.BranchMergeNote : UiText.BranchSwitchNote));
            DialogTheme.MarkMuted(hint);
            layout.Controls.Add(hint, 0, 3);
            var actions = DialogLayout.Buttons(true);
            var cancel = DialogLayout.Button(UiText.CommonCancel);
            cancel.DialogResult = DialogResult.Cancel;
            var accept = DialogLayout.Button(delete ? UiText.HistoryNext : (merge ? UiText.BranchCreateRevisionDraft : UiText.HistorySwitch));
            accept.DialogResult = DialogResult.OK;
            actions.Controls.Add(cancel);
            actions.Controls.Add(accept);
            layout.Controls.Add(actions, 0, 4);
            dialog.CancelButton = cancel;
            dialog.AcceptButton = accept;
            dialog.ActiveControl = field;
            DialogLayout.UseCrispText(dialog);
            DialogLayout.FitContentHeight(dialog, layout, wrapWidth =>
            {
                heading.Height = dialog.Font.Height + 10;
                hint.MaximumSize = new Size(wrapWidth, 0);
            });
            return dialog;
        }

        public static string ChooseBranch(IWin32Window owner, string name, string current, string[] branches, HistoryAction action)
        {
            ComboBox field;
            using (var dialog = BranchForm(name, current, branches, action, out field))
                return dialog.ShowDialog(DialogPlacement.Prepare(dialog, owner)) == DialogResult.OK ? (string)field.SelectedItem : null;
        }

        internal static string FormatCommitDiffGlance(DiffSummary summary)
        {
            if (summary == null) return "";
            var raw = !String.IsNullOrWhiteSpace(summary.Glance) ? summary.Glance
                : (!String.IsNullOrWhiteSpace(summary.SuggestedSubject) ? summary.SuggestedSubject : (summary.Text ?? ""));
            return (!summary.HasHead || summary.Unchanged) ? raw : UiText.Format(UiText.CommitDiffPrefix, raw);
        }

        internal static Form CommitForm(string title, string initial, out TextBox subject, out TextBox details,
            bool branchName = false, Func<System.Threading.CancellationToken, Task<CommitSuggestion>> generate = null,
            string accept = null, string captionOverride = null, string tipOverride = null, string windowTitle = null,
            Func<System.Threading.CancellationToken, Task<DiffSummary>> loadDiff = null,
            Func<DiffBlock, int, DiffJumpResult> onJump = null)
        {
            var hasDiffBar = !branchName && loadDiff != null;
            var rowOffset = hasDiffBar ? 1 : 0;
            var dialog = new Form { Text = windowTitle ?? ("WordGit · " + (branchName ? UiText.ActionCreateBranch : UiText.PaneCommit)),
                StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.Sizable,
                MaximizeBox = false, MinimizeBox = false, ShowInTaskbar = false, KeyPreview = true,
                Font = DialogLayout.UiFont, AutoScaleMode = AutoScaleMode.Font };
            var width = DialogLayout.ScaleWidth(branchName ? 570 : 680, dialog.Font);
            var defaultHeight = hasDiffBar ? 488 : 450;
            var minHeight = hasDiffBar ? 412 : 380;
            dialog.ClientSize = branchName ? new Size(width, 220) : new Size(width, DialogLayout.ScaleWidth(defaultHeight, dialog.Font));
            dialog.MinimumSize = branchName
                ? new Size(Math.Min(width, DialogLayout.ScaleWidth(440, dialog.Font)), 220)
                : new Size(Math.Min(width, DialogLayout.ScaleWidth(540, dialog.Font)), DialogLayout.ScaleWidth(minHeight, dialog.Font));
            var layout = DialogLayout.Stack(branchName ? 5 : (7 + rowOffset));
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            if (branchName)
            {
                layout.Dock = DockStyle.Top;
                layout.AutoSize = true;
                layout.AutoSizeMode = AutoSizeMode.GrowAndShrink;
                for (var row = 0; row < layout.RowCount; row++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            }
            else
            {
                var detailRow = 4 + rowOffset;
                for (var row = 0; row < layout.RowCount; row++)
                    layout.RowStyles.Add(new RowStyle(row == detailRow ? SizeType.Percent : SizeType.AutoSize, row == detailRow ? 100 : 0));
            }
            dialog.Controls.Add(layout);
            var heading = DialogLayout.Label(title);
            heading.Name = "commitHeading";
            heading.AutoEllipsis = true;
            heading.AutoSize = false;
            heading.Dock = DockStyle.Fill;
            heading.Height = dialog.Font.Height + 8;
            layout.Controls.Add(heading, 0, 0);

            Panel commitDiffBar = null;
            Label diffLabel = null;
            Button diffDetailsButton = null;
            if (hasDiffBar)
            {
                commitDiffBar = new Panel
                {
                    Name = "commitDiffBar",
                    AccessibleName = UiText.CommitDiffBarName,
                    Dock = DockStyle.Fill,
                    Height = Math.Max(36, dialog.Font.Height + 18),
                    Padding = new Padding(10, 4, 6, 4),
                    Margin = new Padding(0, 2, 0, 6)
                };
                DialogTheme.MarkCard(commitDiffBar);
                commitDiffBar.Paint += (sender, args) =>
                {
                    using (var pen = new Pen(PaneTheme.Current().Border))
                        args.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, commitDiffBar.Width - 1), Math.Max(0, commitDiffBar.Height - 1));
                };
                var diffRow = new TableLayoutPanel
                {
                    Dock = DockStyle.Fill,
                    ColumnCount = 2,
                    RowCount = 1,
                    Margin = new Padding(0)
                };
                diffRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                diffRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                diffRow.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                diffLabel = new Label
                {
                    Name = "commitDiffText",
                    Text = UiText.CommitDiffLoading,
                    AutoSize = false,
                    Dock = DockStyle.Fill,
                    AutoEllipsis = true,
                    TextAlign = ContentAlignment.MiddleLeft,
                    Margin = new Padding(0),
                    UseCompatibleTextRendering = false
                };
                DialogTheme.MarkMuted(diffLabel);
                diffDetailsButton = new Button
                {
                    Name = "commitDiffDetails",
                    Text = UiText.CommitDiffDetails,
                    AutoSize = true,
                    Anchor = AnchorStyles.Right,
                    Enabled = false,
                    TabStop = false,
                    Padding = new Padding(7, 1, 7, 1),
                    Margin = new Padding(6, 0, 0, 0),
                    AccessibleName = UiText.CommitDiffDetails,
                    UseCompatibleTextRendering = false
                };
                diffRow.Controls.Add(diffLabel, 0, 0);
                diffRow.Controls.Add(diffDetailsButton, 1, 0);
                commitDiffBar.Controls.Add(diffRow);
                layout.Controls.Add(commitDiffBar, 0, 1);
            }

            var caption = captionOverride ?? (branchName ? UiText.BranchNameLabel : UiText.CommitSubjectLabel);
            Button generateButton = null;
            Button aiSettingsButton = null;
            if (!branchName && generate != null)
            {
                var subjectRow = new TableLayoutPanel
                {
                    Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 2, 0, 4)
                };
                subjectRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                subjectRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                var captionLabel = DialogLayout.Label(caption);
                captionLabel.Anchor = AnchorStyles.Left;
                captionLabel.Margin = new Padding(0, 4, 8, 4);
                subjectRow.Controls.Add(captionLabel, 0, 0);

                var assistBar = new FlowLayoutPanel
                {
                    AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = false,
                    FlowDirection = FlowDirection.LeftToRight, Margin = new Padding(0), Anchor = AnchorStyles.Right
                };
                generateButton = new Button
                {
                    Name = "generateCommitMessage",
                    Text = AiCommitSettings.Load().IsConfigured ? UiText.CommitAiGenerate : UiText.CommitAutoSummary,
                    AutoSize = true, Padding = new Padding(6, 2, 6, 2), Margin = new Padding(0, 0, 6, 0),
                    AccessibleName = UiText.CommitGenerateName
                };
                aiSettingsButton = new Button
                {
                    Name = "aiSettings",
                    Text = UiText.CommitAiSettings,
                    AutoSize = true, Padding = new Padding(6, 2, 6, 2), Margin = new Padding(0),
                    AccessibleName = UiText.CommitAiSettingsName
                };
                assistBar.Controls.Add(generateButton);
                assistBar.Controls.Add(aiSettingsButton);
                subjectRow.Controls.Add(assistBar, 1, 0);
                layout.Controls.Add(subjectRow, 0, 1 + rowOffset);
            }
            else
            {
                layout.Controls.Add(DialogLayout.Label(caption), 0, 1 + rowOffset);
            }
            var message = (initial ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            var newline = branchName ? -1 : message.IndexOf('\n');
            var input = new TextBox { Text = newline < 0 ? message : message.Substring(0, newline),
                MaxLength = branchName ? 150 : 200, AccessibleName = caption };
            layout.Controls.Add(new ThemedInputFrame(input, false), 0, 2 + rowOffset);
            TextBox body = null;
            if (!branchName)
            {
                layout.Controls.Add(DialogLayout.Label(UiText.CommitDetailLabel), 0, 3 + rowOffset);
                body = new TextBox { Text = newline < 0 ? "" : message.Substring(newline + 1).TrimStart(),
                    Multiline = true, ScrollBars = ScrollBars.Vertical,
                    MaxLength = 32000, AcceptsReturn = true, AccessibleName = UiText.CommitDetailName };
                layout.Controls.Add(new ThemedInputFrame(body, true), 0, 4 + rowOffset);
                input.KeyDown += (sender, args) => {
                    if (args.KeyCode == Keys.Enter && !args.Control) { args.SuppressKeyPress = true; body.Focus(); }
                };
            }
            var defaultTip = tipOverride ?? (branchName ? UiText.BranchNameTip : UiText.CommitTip);
            var tip = DialogLayout.Label(defaultTip);
            tip.Name = "commitTip";
            DialogTheme.MarkMuted(tip);
            layout.Controls.Add(tip, 0, branchName ? 3 : (5 + rowOffset));
            var actions = DialogLayout.Buttons(true);
            var cancel = DialogLayout.Button(UiText.CommonCancel);
            cancel.DialogResult = DialogResult.Cancel;
            var commit = DialogLayout.Button(accept ?? (branchName ? UiText.BranchCreate : UiText.CommitOk));
            commit.Name = "commitAccept";
            DialogTheme.MarkPrimary(commit);
            commit.DialogResult = DialogResult.OK;
            commit.Enabled = !String.IsNullOrWhiteSpace(input.Text);
            actions.Controls.Add(cancel);
            actions.Controls.Add(commit);
            layout.Controls.Add(actions, 0, branchName ? 4 : (6 + rowOffset));
            input.TextChanged += (sender, args) => commit.Enabled = !String.IsNullOrWhiteSpace(input.Text);
            dialog.KeyDown += (sender, args) => {
                if (args.Control && args.KeyCode == Keys.Enter && commit.Enabled)
                { args.SuppressKeyPress = true; dialog.DialogResult = DialogResult.OK; }
            };
            System.Threading.CancellationTokenSource cancellation = null;
            if (!branchName && (generate != null || hasDiffBar))
            {
                cancellation = new System.Threading.CancellationTokenSource();
                dialog.FormClosed += (sender, args) => { cancellation.Cancel(); cancellation.Dispose(); };
            }
            if (hasDiffBar && diffLabel != null && diffDetailsButton != null)
            {
                DiffSummary loadedSummary = null;
                var diffHints = new ToolTip();
                dialog.FormClosed += (sender, args) => diffHints.Dispose();
                Action openDiffDetails = () =>
                {
                    if (loadedSummary == null || dialog.IsDisposed) return;
                    using (var summaryDialog = new DiffSummaryDialog(loadedSummary, onJump))
                    using (UiThread.EnterModalScope())
                        summaryDialog.ShowDialog(dialog);
                };
                diffDetailsButton.Click += (sender, args) => openDiffDetails();
                diffLabel.Click += (sender, args) => openDiffDetails();
                dialog.Shown += async (sender, args) =>
                {
                    try
                    {
                        var summary = await loadDiff(cancellation.Token);
                        if (dialog.IsDisposed || summary == null) return;
                        loadedSummary = summary;
                        var glance = FormatCommitDiffGlance(summary);
                        diffLabel.Text = glance;
                        diffLabel.ForeColor = summary.Unchanged ? PaneTheme.Current().MutedInk : PaneTheme.Current().Ink;
                        diffLabel.Cursor = Cursors.Hand;
                        diffHints.SetToolTip(diffLabel, glance);
                        diffDetailsButton.Enabled = true;
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception error)
                    {
                        AppPaths.LogError("commit diff glance: " + error);
                        if (!dialog.IsDisposed)
                        {
                            var messageText = UiText.Format(UiText.CommitDiffUnavailable, Diagnostics.FormatUserError(error));
                            diffLabel.Text = messageText;
                            diffHints.SetToolTip(diffLabel, messageText);
                        }
                    }
                };
            }
            if (!branchName && generate != null && generateButton != null && aiSettingsButton != null)
            {
                var generating = false;
                aiSettingsButton.Click += (sender, args) =>
                {
                    bool saved;
                    try { saved = SettingsDialog.ShowSettings(dialog, SettingsPage.Ai); }
                    catch (Exception error)
                    {
                        ThemedMessageBox.Show(dialog, UiText.Format(UiText.SettingsUnavailable, Diagnostics.FormatUserError(error)),
                            "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        return;
                    }
                    if (!saved) return;
                    var configured = AiCommitSettings.Load().IsConfigured;
                    generateButton.Text = configured ? UiText.CommitAiGenerate : UiText.CommitAutoSummary;
                    tip.Text = configured ? UiText.CommitAiSaved : UiText.CommitAiCleared;
                };
                generateButton.Click += async (sender, args) =>
                {
                    if (generating || dialog.IsDisposed) return;
                    generating = true;
                    var previousLabel = generateButton.Text;
                    generateButton.Enabled = false;
                    aiSettingsButton.Enabled = false;
                    generateButton.Text = UiText.CommitGenerating;
                    tip.Text = UiText.CommitAnalyzing;
                    try
                    {
                        var suggestion = await generate(cancellation.Token);
                        if (dialog.IsDisposed || suggestion == null) return;
                        if (!String.IsNullOrWhiteSpace(suggestion.Subject))
                        {
                            input.Text = suggestion.Subject;
                            body.Text = (suggestion.Body ?? "").Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
                            input.Focus();
                            input.SelectAll();
                        }
                        tip.Text = String.IsNullOrWhiteSpace(suggestion.StatusNote) ? defaultTip : suggestion.StatusNote;
                    }
                    catch (OperationCanceledException) { }
                    catch (Exception error)
                    {
                        AppPaths.LogError("commit suggestion: " + error);
                        if (!dialog.IsDisposed) tip.Text = UiText.Format(UiText.CommitGenerateFailed, error.Message);
                    }
                    finally
                    {
                        generating = false;
                        if (!dialog.IsDisposed)
                        {
                            generateButton.Text = AiCommitSettings.Load().IsConfigured ? UiText.CommitAiGenerate
                                : previousLabel == UiText.CommitGenerating ? UiText.CommitAutoSummary : previousLabel;
                            generateButton.Enabled = true;
                            aiSettingsButton.Enabled = true;
                        }
                    }
                };
            }
            dialog.CancelButton = cancel;
            if (branchName)
            {
                dialog.AcceptButton = commit;
                dialog.Shown += (sender, args) =>
                {
                    if (input.IsDisposed) return;
                    var dot = input.Text.LastIndexOf('.');
                    if (dot > 0) input.Select(0, dot);
                    else input.SelectAll();
                };
            }
            dialog.ActiveControl = input;
            DialogLayout.UseCrispText(dialog);
            if (branchName)
            {
                DialogLayout.FitContentHeight(dialog, layout, wrapWidth =>
                {
                    heading.Height = dialog.Font.Height + 8;
                    tip.MaximumSize = new Size(wrapWidth, 0);
                });
            }
            else
            {
                Action syncWrap = () =>
                {
                    if (dialog.IsDisposed || layout.IsDisposed) return;
                    var wrapWidth = Math.Max(200, dialog.ClientSize.Width - layout.Padding.Horizontal - 4);
                    heading.Height = dialog.Font.Height + 8;
                    if (commitDiffBar != null) commitDiffBar.Height = Math.Max(36, dialog.Font.Height + 18);
                    tip.MaximumSize = new Size(wrapWidth, 0);
                };
                dialog.ClientSizeChanged += (sender, args) => syncWrap();
                dialog.FontChanged += (sender, args) => syncWrap();
                syncWrap();
            }
            subject = input;
            details = body;
            return dialog;
        }

        public static string Ask(IWin32Window owner, string title, string initial, bool branchName = false,
            Func<System.Threading.CancellationToken, Task<CommitSuggestion>> generate = null, string accept = null,
            string captionOverride = null, string tipOverride = null, string windowTitle = null,
            Func<System.Threading.CancellationToken, Task<DiffSummary>> loadDiff = null,
            Func<DiffBlock, int, DiffJumpResult> onJump = null)
        {
            TextBox subject, details;
            using (var dialog = CommitForm(title, initial, out subject, out details, branchName, generate, accept, captionOverride, tipOverride, windowTitle, loadDiff, onJump))
            {
                owner = DialogPlacement.Prepare(dialog, owner);
                using (UiThread.EnterModalScope())
                {
                    if (dialog.ShowDialog(owner) != DialogResult.OK) return null;
                }
                return branchName ? subject.Text.Trim() : ComposeMessage(subject.Text, details.Text);
            }
        }

        internal static string ComposeMessage(string subject, string details)
        {
            var title = subject.Trim();
            var body = (details ?? "").Replace("\r\n", "\n").Replace('\r', '\n').Trim();
            return body.Length == 0 ? title : title + "\n\n" + body;
        }

        public static void ShowBackgroundOperation(IWin32Window owner, string title, Func<Task<string>> operation, Action finished = null,
            string initialStatus = null)
        {
            ShowBackgroundOperation(owner, title, (cancellation, report) => operation(), false, finished, initialStatus);
        }

        public static void ShowBackgroundOperation(IWin32Window owner, string title, Func<System.Threading.CancellationToken, Task<string>> operation,
            Action finished = null, string initialStatus = null, string operationId = null)
        {
            ShowBackgroundOperation(owner, title, (cancellation, report) => operation(cancellation), true, finished, initialStatus, operationId);
        }

        public static void ShowBackgroundOperation(IWin32Window owner, string title,
            Func<System.Threading.CancellationToken, Action<string>, Task<string>> operation, bool cancellable,
            Action finished = null, string initialStatus = null, string operationId = null)
        {
            var dialog = new Form
            {
                Name = "backgroundOperation",
                Text = "WordGit · " + title,
                StartPosition = FormStartPosition.CenterParent, FormBorderStyle = FormBorderStyle.FixedDialog,
                ControlBox = false, ShowInTaskbar = false,
                Font = DialogLayout.UiFont, AutoScaleMode = AutoScaleMode.Font
            };
            dialog.ClientSize = new Size(DialogLayout.ScaleWidth(480, dialog.Font), DialogLayout.ScaleWidth(235, dialog.Font));
            var cancellation = new System.Threading.CancellationTokenSource();
            var layout = DialogLayout.Stack(3);
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            dialog.Controls.Add(layout);
            var status = new TextBox
            {
                Name = "operationStatus",
                Text = initialStatus ?? UiText.ProgressBackground, Multiline = true, ReadOnly = true, BorderStyle = BorderStyle.None,
                Dock = DockStyle.Fill, BackColor = SystemColors.Control, ForeColor = SystemColors.ControlText,
                ScrollBars = ScrollBars.Vertical, TabStop = false
            };
            layout.Controls.Add(status, 0, 0);
            var progress = new ThemedProgressBar { Dock = DockStyle.Fill, Style = ProgressBarStyle.Marquee, Height = 14 };
            layout.Controls.Add(progress, 0, 1);
            var actions = DialogLayout.Buttons(true);
            var close = DialogLayout.Button(UiText.CommonClose);
            close.Name = "operationClose";
            close.Enabled = false;
            close.Click += (sender, args) => dialog.Close();
            var cancel = DialogLayout.Button(UiText.CommonCancel);
            cancel.Name = "operationCancel";
            var cancelRequested = false;
            cancel.Click += (sender, args) =>
            {
                cancelRequested = true;
                cancel.Enabled = false;
                status.Text = UiText.ProgressCancelling;
                cancellation.Cancel();
            };
            actions.Controls.Add(close);
            if (cancellable) actions.Controls.Add(cancel);
            layout.Controls.Add(actions, 0, 2);
            Timer progressTimer = null;
            if (!String.IsNullOrEmpty(operationId))
            {
                var polling = false;
                progressTimer = new Timer { Interval = 350 };
                progressTimer.Tick += async (sender, args) =>
                {
                    if (polling || cancelRequested || dialog.IsDisposed) return;
                    polling = true;
                    try
                    {
                        var info = await Task.Run(() => ServiceClient.TryOperationProgress(operationId));
                        if (dialog.IsDisposed || cancelRequested || info == null || !info.Active) return;
                        if (!String.IsNullOrEmpty(info.Message))
                            status.Text = info.Message.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
                        if (info.Percent >= 0)
                        {
                            if (progress.Style != ProgressBarStyle.Continuous) progress.Style = ProgressBarStyle.Continuous;
                            progress.Value = Math.Max(progress.Minimum, Math.Min(progress.Maximum, info.Percent));
                        }
                        else if (progress.Style != ProgressBarStyle.Marquee)
                        {
                            progress.Style = ProgressBarStyle.Marquee;
                        }
                    }
                    finally { polling = false; }
                };
            }
            Action<string> reportStatus = message =>
            {
                if (String.IsNullOrEmpty(message) || cancelRequested || dialog.IsDisposed) return;
                var normalized = message.Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
                if (dialog.InvokeRequired)
                {
                    try
                    {
                        dialog.BeginInvoke(new Action(() =>
                        {
                            if (!cancelRequested && !dialog.IsDisposed) status.Text = normalized;
                        }));
                    }
                    catch (ObjectDisposedException) { }
                    catch (InvalidOperationException) { }
                }
                else
                {
                    status.Text = normalized;
                }
            };
            var completed = false;
            var failed = false;
            dialog.FormClosing += (sender, args) =>
            {
                if (!completed && !cancellable && args.CloseReason == CloseReason.UserClosing)
                    args.Cancel = true;
            };
            dialog.Shown += async (sender, args) =>
            {
                UiThread.EnsureContext();
                if (progressTimer != null) progressTimer.Start();
                try
                {
                    var result = await operation(cancellation.Token, reportStatus);
                    if (dialog.IsDisposed) return;
                    status.Text = result;
                }
                catch (OperationCanceledException)
                {
                    if (!dialog.IsDisposed) status.Text = UiText.ProgressCancelled;
                }
                catch (Exception error)
                {
                    failed = true;
                    AppPaths.LogError(title + ": " + error);
                    if (!dialog.IsDisposed) status.Text = UiText.ProgressFailed + Environment.NewLine + Diagnostics.FormatUserError(error);
                }
                finally
                {
                    completed = true;
                    if (progressTimer != null) progressTimer.Stop();
                    var hiddenMessage = "";
                    if (!dialog.IsDisposed)
                    {
                        progress.Visible = false;
                        cancel.Enabled = false;
                        close.Enabled = true;
                        // When the operation switches workspace tabs, Win32 hides dialogs owned by the previous window.
                        if (!dialog.Visible)
                        {
                            if (failed) hiddenMessage = status.Text;
                            dialog.Close();
                        }
                    }
                    if (!String.IsNullOrEmpty(hiddenMessage))
                    {
                        ThemedMessageBox.Show(owner, hiddenMessage, title, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    }
                    if (finished != null)
                        try { finished(); }
                        catch (Exception error) { AppPaths.LogError(title + " (finish): " + error); }
                }
            };
            dialog.FormClosed += (sender, args) =>
            {
                if (progressTimer != null) { progressTimer.Stop(); progressTimer.Dispose(); progressTimer = null; }
                cancellation.Cancel();
                cancellation.Dispose();
            };
            DialogLayout.UseCrispText(dialog);
            DialogPlacement.Show(dialog, owner);
        }
    }
}
