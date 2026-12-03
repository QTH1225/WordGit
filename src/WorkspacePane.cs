using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WordGit
{
    internal sealed class WorkspaceEntry
    {
        internal string Name, Path, GitState;
        internal bool Directory;
        internal bool ParentLink;
        internal int Ahead, Behind;
    }

    internal sealed class WorkspaceProjectSummary
    {
        internal string Root, Url;
        internal int MissingCount;
        internal bool Linked { get { return !String.IsNullOrEmpty(Url); } }
    }

    internal sealed class WorkspaceListing
    {
        internal WorkspaceEntry[] Entries = new WorkspaceEntry[0];
        internal bool Truncated;
        internal int Limit;
        internal int Total;
        internal WorkspaceProjectSummary Project;

        // A workspace/list response.
        internal static WorkspaceListing From(Dictionary<string, object> value)
        {
            var items = Json.Array(value, "entries")
                .OfType<Dictionary<string, object>>().Select(item => new WorkspaceEntry
                {
                    Name = Json.String(item, "name"),
                    Path = Json.String(item, "path"),
                    Directory = Json.Bool(item, "directory"),
                    GitState = Json.String(item, "gitState"),
                    Ahead = Json.Int(item, "ahead"),
                    Behind = Json.Int(item, "behind"),
                }).ToArray();
            var project = Json.Object(value, "project");
            return new WorkspaceListing
            {
                Entries = items,
                Truncated = Json.Bool(value, "truncated"),
                Limit = Json.Int(value, "limit"),
                Total = Json.Int(value, "total"),
                Project = project == null ? null : new WorkspaceProjectSummary
                {
                    Root = Json.String(project, "root"),
                    Url = Json.String(project, "url"),
                    MissingCount = Json.Int(project, "missingCount"),
                },
            };
        }
    }

    internal sealed class WorkspaceHost
    {
        internal Func<string, WorkspaceListing> ReadFolder;
        internal Func<WorkspaceTab[]> ReadTabs;
        internal Func<string> ActiveFile;
        internal Action<string, string> OpenFile;
        internal Action<string> CloseFile;
        internal Action<string> RemoveHistory;
        internal Action ClearHistory;
        internal Action<string> SelectFolder;
        internal Action<string, bool> OpenProject;
        internal Action PickDocument;
        internal Action RefreshTree;
    }

    internal sealed class WorkspaceTab
    {
        internal readonly string Path;
        internal readonly bool History;
        internal readonly bool CanClose;
        internal readonly bool IsSection;
        internal readonly string Label;

        internal WorkspaceTab(string path, bool opened)
        {
            Path = path;
            CanClose = opened;
            History = !opened;
        }

        private WorkspaceTab(string sectionLabel)
        {
            IsSection = true;
            Label = sectionLabel;
            Path = "";
        }

        internal static WorkspaceTab Section(string label) { return new WorkspaceTab(label); }

        internal bool Matches(WorkspaceTab other)
        {
            return other != null && IsSection == other.IsSection && Label == other.Label &&
                History == other.History && CanClose == other.CanClose &&
                String.Equals(Path, other.Path, StringComparison.OrdinalIgnoreCase);
        }

        public override string ToString()
        {
            if (IsSection) return Label ?? "";
            return System.IO.Path.GetFileName(Path) + (History ? " · 历史" : "");
        }
    }

    [ComVisible(true), Guid("0A5CA3F1-133A-4E74-9498-50CD373364BE"), ProgId(WorkspacePane.ProgId)]
    [ClassInterface(ClassInterfaceType.AutoDispatch)]
    public sealed class WorkspacePane : UserControl
    {
        internal const string ProgId = "WordGit.WorkspacePane";
        private readonly Button choose = new Button { Name = "chooseFolder", Text = "打开文件夹", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        private readonly Button refresh = new Button { Name = "refreshTree", Text = "刷新", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        private readonly Button copyPath = new Button { Name = "copyPath", Text = "复制", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(4, 0, 0, 0) };
        private readonly Button add = new Button { Name = "openFile", Text = "打开文件…", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        private readonly Button projectAction = new Button { Name = "projectOverview", Text = "项目概览", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(6, 0, 0, 0) };
        private readonly Label pathCaption = new Label { Text = "当前文件夹", AutoSize = true, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 4, 5, 0) };
        private readonly TextBox pathBox = new TextBox { Name = "folderPath", Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None, Margin = new Padding(0) };
        private readonly TableLayoutPanel pathBar = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 3, RowCount = 1, Margin = new Padding(0, 2, 0, 2) };
        private readonly Label projectStatus = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        private readonly TableLayoutPanel projectBar = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 2, 0, 4), Visible = false };
        private readonly Label status = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, Height = 22, TextAlign = ContentAlignment.MiddleLeft };
        private readonly TreeView tree = new TreeView { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, HideSelection = false, FullRowSelect = true, ShowNodeToolTips = true };
        private readonly ListBox outside = new ListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed };
        private readonly Panel pathFrame;
        private readonly Panel treeFrame;
        private readonly Panel outsideFrame;
        private readonly List<Label> sectionLabels = new List<Label>();
        private readonly ImageList icons = WorkspaceIcons.Create();
        private readonly Timer timer = new Timer { Interval = 950 };
        private readonly Timer watchDebounce = new Timer { Interval = 650 };
        private readonly Timer clickToggleTimer = new Timer();
        private readonly ToolTip tips = new ToolTip();
        private readonly ContextMenuStrip tabOptions = new ContextMenuStrip();
        private readonly ContextMenuStrip treeOptions = new ContextMenuStrip();
        private readonly UserPreferenceChangedEventHandler themePreferenceHandler;
        private PaneTheme theme = PaneTheme.Current();
        private FileSystemWatcher watcher;
        private string watchedPath;
        private WorkspaceHost host;
        private HashSet<string> expandedFolders;
        private Dictionary<string, WorkspaceListing> folderEntries;
        private string root;
        private string activePath;
        private WorkspaceProjectSummary currentProject;
        private WorkspaceTab contextTab;
        private TreeNode pendingToggleNode;
        private TreeNode contextTreeNode;
        private bool suppressNativeDoubleClickToggle;

        public WorkspacePane()
        {
            Font = DialogLayout.UiFont;
            tree.ImageList = icons;
            tree.ItemHeight = Math.Max(Font.Height + 4, icons.ImageSize.Height + 4);
            outside.ItemHeight = Math.Max(24, Font.Height + 9);
            outside.DrawItem += DrawExternal;
            foreach (var button in new[] { choose, refresh, copyPath, add, projectAction })
            {
                button.Padding = new Padding(6, 0, 6, 0);
                button.MinimumSize = new Size(0, Font.Height + 10);
                PaneTheme.ConfigureButton(button, false, () => theme);
            }
            var pathHeight = Font.Height + 10;
            pathFrame = new Panel { Dock = DockStyle.Fill, Height = pathHeight, MinimumSize = new Size(0, pathHeight), MaximumSize = new Size(0, pathHeight), Padding = new Padding(1), Margin = new Padding(0, 1, 0, 1) };
            var insetTop = Math.Max(2, (pathHeight - 2 - pathBox.PreferredHeight) / 2);
            var pathInset = new Panel { Dock = DockStyle.Fill, Padding = new Padding(5, insetTop, 5, 0) };
            pathInset.Controls.Add(pathBox);
            pathFrame.Controls.Add(pathInset);
            pathFrame.Tag = pathInset;

            pathBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pathBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pathBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pathBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            pathBar.Controls.Add(pathCaption, 0, 0);
            pathBar.Controls.Add(pathFrame, 1, 0);
            pathBar.Controls.Add(copyPath, 2, 0);

            projectBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            projectBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            projectBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            projectBar.Controls.Add(projectStatus, 0, 0);
            projectBar.Controls.Add(projectAction, 1, 0);

            treeFrame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), Margin = new Padding(0, 2, 0, 4) };
            treeFrame.Controls.Add(tree);
            outsideFrame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), Margin = new Padding(0, 2, 0, 2) };
            outsideFrame.Controls.Add(outside);

            var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 7, Padding = new Padding(9) };
            split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            split.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            split.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            split.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            split.RowStyles.Add(new RowStyle(SizeType.Percent, 66));
            split.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            split.RowStyles.Add(new RowStyle(SizeType.Percent, 34));
            split.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            split.Controls.Add(Toolbar("项目文件", choose, refresh), 0, 0);
            split.Controls.Add(pathBar, 0, 1);
            split.Controls.Add(projectBar, 0, 2);
            split.Controls.Add(treeFrame, 0, 3);
            split.Controls.Add(Toolbar("文档标签", add), 0, 4);
            split.Controls.Add(outsideFrame, 0, 5);
            split.Controls.Add(status, 0, 6);
            Controls.Add(split);

            pathBox.AccessibleName = "当前文件夹路径";
            copyPath.AccessibleName = "复制当前文件夹路径";
            tips.SetToolTip(copyPath, "复制当前文件夹完整路径");
            tree.AccessibleName = "项目文件树";
            outside.AccessibleName = "文档标签";
            outside.AccessibleDescription = "回车打开所选文件，Delete 关闭所选文档，右键定位文件夹或管理历史记录。";
            tabOptions.Opening += PopulateTabMenu;
            outside.ContextMenuStrip = tabOptions;
            treeOptions.Opening += PopulateTreeMenu;
            tree.ContextMenuStrip = treeOptions;
            clickToggleTimer.Interval = Math.Min(220, Math.Max(160, SystemInformation.DoubleClickTime / 2));
            clickToggleTimer.Tick += OnClickToggleTick;
            tree.BeforeExpand += (sender, args) => { if (suppressNativeDoubleClickToggle) { args.Cancel = true; return; } if (Pending(args.Node)) LoadChildren(args.Node); };
            tree.BeforeCollapse += (sender, args) => { if (suppressNativeDoubleClickToggle) args.Cancel = true; };
            tree.AfterExpand += (sender, args) => RememberFolder(args.Node, true);
            tree.AfterCollapse += (sender, args) => RememberFolder(args.Node, false);
            tree.MouseDown += HandleTreeMouseDown;
            tree.MouseUp += (sender, args) => { suppressNativeDoubleClickToggle = false; };
            tree.NodeMouseClick += HandleTreeNodeClick;
            tree.NodeMouseDoubleClick += HandleTreeNodeDoubleClick;
            tree.KeyDown += (sender, args) => { if (args.KeyCode == Keys.Enter) { Activate(tree.SelectedNode); args.Handled = true; args.SuppressKeyPress = true; } };
            outside.MouseDown += RememberContextTab;
            outside.MouseClick += ClickExternal;
            outside.MouseMove += HoverExternal;
            outside.KeyDown += (sender, args) => {
                var selected = outside.SelectedItem as WorkspaceTab;
                if (selected == null || selected.IsSection) return;
                if (args.KeyCode == Keys.Enter) OpenExternal(selected);
                else if (args.KeyCode == Keys.Delete && selected.CanClose) CloseExternal(selected);
                else if (args.KeyCode == Keys.Delete && selected.History && host != null && host.RemoveHistory != null)
                {
                    host.RemoveHistory(selected.Path);
                    RefreshExternal();
                }
                else return;
                args.Handled = true;
                args.SuppressKeyPress = true;
            };
            choose.Click += (sender, args) => {
                using (var picker = new FolderBrowserDialog { Description = "选择要浏览的项目文件夹", ShowNewFolderButton = false, SelectedPath = root ?? "" })
                    if (picker.ShowDialog(this) == DialogResult.OK && host != null && host.SelectFolder != null) host.SelectFolder(picker.SelectedPath);
            };
            refresh.Click += (sender, args) => { if (host != null && host.RefreshTree != null) host.RefreshTree(); else ReloadTreeInPlace(); };
            copyPath.Click += (sender, args) => CopyCurrentPath();
            add.Click += (sender, args) => { if (host != null && host.PickDocument != null) host.PickDocument(); };
            projectAction.Click += (sender, args) => {
                if (host != null && host.OpenProject != null && currentProject != null)
                    host.OpenProject(currentProject.Root, true);
            };
            timer.Tick += (sender, args) => { RefreshTheme(); RefreshExternal(); };
            watchDebounce.Tick += (sender, args) => {
                watchDebounce.Stop();
                if (!IsDisposed && Visible && !String.IsNullOrEmpty(root)) ReloadTreeInPlace();
            };
            VisibleChanged += (sender, args) => {
                if (Visible) RefreshTheme();
                timer.Enabled = Visible && host != null && host.ReadTabs != null;
                if (timer.Enabled) RefreshExternal();
                if (!Visible) watchDebounce.Stop();
            };
            themePreferenceHandler = (sender, args) =>
            {
                if (IsDisposed || Disposing || !IsHandleCreated) return;
                try { BeginInvoke(new Action(RefreshTheme)); }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
            };
            SystemEvents.UserPreferenceChanged += themePreferenceHandler;
            ApplyTheme(theme);
            DialogLayout.UseCrispText(this);
        }

        internal void RefreshTheme()
        {
            var next = PaneTheme.Current();
            if (!ReferenceEquals(next, theme)) ApplyTheme(next);
        }

        private void ApplyTheme(PaneTheme next)
        {
            theme = next;
            BackColor = theme.Canvas;
            ForeColor = theme.Ink;
            pathCaption.ForeColor = theme.MutedInk;
            pathFrame.BackColor = theme.Border;
            var pathInset = pathFrame.Tag as Panel;
            if (pathInset != null) pathInset.BackColor = theme.Surface;
            pathBox.BackColor = theme.Surface;
            pathBox.ForeColor = String.IsNullOrEmpty(root) ? theme.MutedInk : theme.Ink;
            status.ForeColor = theme.MutedInk;
            foreach (var label in sectionLabels) label.ForeColor = theme.Ink;
            treeFrame.BackColor = theme.Border;
            outsideFrame.BackColor = theme.Border;
            tree.BackColor = theme.Surface;
            tree.ForeColor = theme.Ink;
            tree.LineColor = theme.Border;
            outside.BackColor = theme.Surface;
            outside.ForeColor = theme.Ink;
            foreach (var button in new[] { choose, refresh, copyPath, add, projectAction })
                PaneTheme.ApplyButtonColors(button, theme, false);
            if (currentProject != null)
                projectStatus.ForeColor = currentProject.MissingCount > 0 ? theme.DirtyInk : theme.Accent;
            PaneTheme.ApplyMenuTheme(tabOptions, theme);
            PaneTheme.ApplyMenuTheme(treeOptions, theme);
            ApplyTreeTheme(tree.Nodes);
            ApplyControlScrollbars();
            outside.Invalidate();
            Invalidate(true);
        }

        private void ApplyTreeTheme(TreeNodeCollection nodes)
        {
            foreach (TreeNode node in nodes)
            {
                var entry = node.Tag as WorkspaceEntry;
                if (entry == null) node.ForeColor = theme.MutedInk;
                else if (entry.ParentLink) node.ForeColor = theme.MutedInk;
                else if (!entry.Directory && entry.GitState == "changed") node.ForeColor = theme.DirtyInk;
                else if (!entry.Directory && (entry.GitState == "untracked" || entry.GitState == "noCommit")) node.ForeColor = theme.MutedInk;
                else node.ForeColor = Color.Empty;
                if (node.Nodes.Count > 0) ApplyTreeTheme(node.Nodes);
            }
        }

        private void ApplyControlScrollbars()
        {
            PaneTheme.ApplyScrollbarTheme(tree, theme.IsDark);
            PaneTheme.ApplyScrollbarTheme(outside, theme.IsDark);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyControlScrollbars();
        }

        private Control Toolbar(string label, params Control[] actions)
        {
            var row = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 2, 0, 2) };
            var heading = new Label { Text = label, AutoSize = true, ForeColor = theme.Ink, Margin = new Padding(0, 6, 6, 0) };
            sectionLabels.Add(heading);
            row.Controls.Add(heading);
            row.Controls.AddRange(actions);
            return row;
        }

        internal void Configure(string path, HashSet<string> expanded, Dictionary<string, WorkspaceListing> entries,
            WorkspaceHost callbacks, string incomingDocument)
        {
            RefreshTheme();
            host = callbacks;
            expandedFolders = expanded;
            if (!ReferenceEquals(folderEntries, entries) || !String.Equals(root, path, StringComparison.OrdinalIgnoreCase) || tree.Nodes.Count == 0)
            {
                folderEntries = entries;
                root = path;
                currentProject = null;
                UpdateProjectBar(null);
                WatchFolder(root);
                LoadRoot();
            }
            if (tree.Nodes.Count != 0) RestoreFolders(tree.Nodes[0]);
            timer.Enabled = Visible && host != null && host.ReadTabs != null;
            RefreshExternal(incomingDocument);
        }

        internal void ReloadTreeInPlace()
        {
            if (IsDisposed || String.IsNullOrEmpty(root) || folderEntries == null) return;
            folderEntries.Clear();
            LoadRoot();
        }

        private void CopyCurrentPath()
        {
            CopyPath(root, "已复制当前文件夹路径。");
        }

        private void CopyPath(string path, string notice)
        {
            if (String.IsNullOrEmpty(path)) return;
            try
            {
                Clipboard.SetText(path);
                status.Text = notice;
            }
            catch (ExternalException error) { status.Text = "复制失败：" + error.Message; }
        }

        private void CancelPendingToggle()
        {
            clickToggleTimer.Stop();
            pendingToggleNode = null;
            suppressNativeDoubleClickToggle = false;
        }

        private void OnClickToggleTick(object sender, EventArgs args)
        {
            clickToggleTimer.Stop();
            var target = pendingToggleNode;
            pendingToggleNode = null;
            if (!IsDisposed && target != null && target.TreeView == tree) target.Toggle();
        }

        private void HandleTreeMouseDown(object sender, MouseEventArgs args)
        {
            var hit = tree.HitTest(args.Location);
            if (args.Button == MouseButtons.Right)
            {
                CancelPendingToggle();
                contextTreeNode = hit.Node;
                if (hit.Node != null) tree.SelectedNode = hit.Node;
                return;
            }
            if (args.Button != MouseButtons.Left) return;
            if (args.Clicks >= 2)
            {
                CancelPendingToggle();
                var item = hit.Node == null ? null : hit.Node.Tag as WorkspaceEntry;
                suppressNativeDoubleClickToggle = (hit.Location & TreeViewHitTestLocations.PlusMinus) == 0 &&
                    item != null && item.Directory && !item.ParentLink && hit.Node.Parent != null;
            }
            else
            {
                suppressNativeDoubleClickToggle = false;
            }
        }

        private void HandleTreeNodeClick(object sender, TreeNodeMouseClickEventArgs args)
        {
            if (args.Button != MouseButtons.Left || args.Node == null) return;
            var hit = tree.HitTest(args.Location);
            if ((hit.Location & TreeViewHitTestLocations.PlusMinus) != 0) return;
            var item = args.Node.Tag as WorkspaceEntry;
            if (item == null || !item.Directory || item.ParentLink || args.Node.Parent == null)
            {
                CancelPendingToggle();
                return;
            }
            pendingToggleNode = args.Node;
            clickToggleTimer.Stop();
            clickToggleTimer.Start();
        }

        private void HandleTreeNodeDoubleClick(object sender, TreeNodeMouseClickEventArgs args)
        {
            suppressNativeDoubleClickToggle = false;
            CancelPendingToggle();
            if (args.Button != MouseButtons.Left || args.Node == null) return;
            var hit = tree.HitTest(args.Location);
            if ((hit.Location & TreeViewHitTestLocations.PlusMinus) != 0) return;
            Activate(args.Node);
        }

        // The right-click menu as it would open over this node.
        internal ContextMenuStrip TreeMenuFor(TreeNode node, System.ComponentModel.CancelEventArgs args)
        {
            CancelPendingToggle();
            contextTreeNode = node;
            PopulateTreeMenu(treeOptions, args);
            return treeOptions;
        }

        // A single click on a folder toggles it once the double-click interval has passed; this
        // runs that delayed toggle immediately.
        internal void ToggleAfterClick(TreeNode node)
        {
            pendingToggleNode = node;
            OnClickToggleTick(null, EventArgs.Empty);
        }

        private void PopulateTreeMenu(object sender, System.ComponentModel.CancelEventArgs args)
        {
            treeOptions.Items.Clear();
            var node = contextTreeNode ?? tree.SelectedNode;
            var item = node == null ? null : node.Tag as WorkspaceEntry;
            if (item == null || host == null) { args.Cancel = true; return; }
            if (item.ParentLink)
            {
                treeOptions.Items.Add("返回上级文件夹", null, (s, e) => { if (host.SelectFolder != null) host.SelectFolder(item.Path); });
                return;
            }
            if (item.Directory)
            {
                if (node.Parent != null)
                {
                    treeOptions.Items.Add("进入此文件夹", null, (s, e) => { if (host.SelectFolder != null) host.SelectFolder(item.Path); }).Name = "enterFolder";
                    treeOptions.Items.Add(node.IsExpanded ? "收起文件夹" : "展开文件夹", null, (s, e) => { if (node.TreeView == tree) node.Toggle(); });
                    treeOptions.Items.Add(new ToolStripSeparator());
                }
                treeOptions.Items.Add("复制路径", null, (s, e) => CopyPath(item.Path, "已复制文件夹路径。"));
                return;
            }
            treeOptions.Items.Add("打开文件", null, (s, e) => { if (host.OpenFile != null) host.OpenFile(item.Path, root); });
            treeOptions.Items.Add("复制路径", null, (s, e) => CopyPath(item.Path, "已复制文件路径。"));
        }

        private static string ParentFolder(string path)
        {
            if (String.IsNullOrWhiteSpace(path)) return null;
            try
            {
                var parent = Directory.GetParent(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
                return parent == null ? null : parent.FullName;
            }
            catch (Exception) { return null; }
        }

        private void WatchFolder(string path)
        {
            if (String.Equals(watchedPath, path, StringComparison.OrdinalIgnoreCase)) return;
            watchedPath = path;
            watchDebounce.Stop();
            if (watcher != null)
            {
                try { watcher.EnableRaisingEvents = false; } catch { }
                watcher.Dispose();
                watcher = null;
            }
            if (String.IsNullOrEmpty(path) || !Directory.Exists(path)) return;
            try
            {
                var created = new FileSystemWatcher(path)
                {
                    IncludeSubdirectories = true,
                    NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                };
                created.Created += (sender, args) => ScheduleWatchRefresh(args.Name);
                created.Deleted += (sender, args) => ScheduleWatchRefresh(args.Name);
                created.Changed += (sender, args) => ScheduleWatchRefresh(args.Name);
                created.Renamed += (sender, args) => ScheduleWatchRefresh(args.Name);
                created.EnableRaisingEvents = true;
                watcher = created;
            }
            catch (Exception error)
            {
                AppPaths.LogError("watch workspace folder: " + error);
            }
        }

        private void ScheduleWatchRefresh(string relativeName)
        {
            if (IsDisposed || !Visible || String.IsNullOrEmpty(relativeName)) return;
            var fileName = Path.GetFileName(relativeName);
            if (String.IsNullOrEmpty(fileName)) return;
            if (fileName.StartsWith("~$", StringComparison.Ordinal) ||
                fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase)) return;
            if (fileName.StartsWith(".", StringComparison.Ordinal) &&
                !String.Equals(fileName, ".wordgit", StringComparison.OrdinalIgnoreCase)) return;
            try
            {
                if (!IsHandleCreated) return;
                BeginInvoke(new Action(() =>
                {
                    if (IsDisposed || !Visible) return;
                    watchDebounce.Stop();
                    watchDebounce.Start();
                }));
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private void UpdateProjectBar(WorkspaceProjectSummary summary)
        {
            currentProject = summary;
            if (String.IsNullOrEmpty(root) || summary == null)
            {
                projectBar.Visible = false;
                return;
            }
            projectBar.Visible = true;
            var label = "WordGit 项目 · " + (summary.Linked ? "已关联远程" : "仅本地");
            if (summary.MissingCount > 0) label += " · " + summary.MissingCount + " 份待关联";
            projectStatus.Text = label;
            projectStatus.ForeColor = summary.MissingCount > 0 ? theme.DirtyInk : theme.Accent;
            projectAction.Text = "项目概览";
            tips.SetToolTip(projectStatus, "项目目录：" + summary.Root + (summary.Linked ? "\n远程：" + summary.Url : ""));
        }

        private void LoadRoot()
        {
            CancelPendingToggle();
            contextTreeNode = null;
            tree.Nodes.Clear();
            var hasRoot = !String.IsNullOrEmpty(root);
            pathBox.Text = hasRoot ? root : "尚未选择文件夹";
            pathBox.ForeColor = hasRoot ? theme.Ink : theme.MutedInk;
            tips.SetToolTip(pathBox, hasRoot ? root : "点击「打开文件夹」选择目录");
            status.Text = "";
            refresh.Enabled = hasRoot;
            copyPath.Enabled = hasRoot;
            if (!hasRoot)
            {
                UpdateProjectBar(null);
                return;
            }
            var name = Path.GetFileName(root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            var node = FolderNode(String.IsNullOrEmpty(name) ? root : name, root, true);
            tree.Nodes.Add(node);
            node.Expand();
        }

        private void RememberFolder(TreeNode node, bool expanded)
        {
            var entry = node.Tag as WorkspaceEntry;
            if (entry == null || !entry.Directory || entry.ParentLink || node.Parent == null) return;
            if (expanded) expandedFolders.Add(entry.Path);
            else expandedFolders.Remove(entry.Path);
        }

        private void RestoreFolders(TreeNode node)
        {
            var entry = node.Tag as WorkspaceEntry;
            if (entry == null || !entry.Directory || entry.ParentLink) return;
            if (node.Parent != null && !expandedFolders.Contains(entry.Path))
            {
                node.Collapse(true);
                return;
            }
            node.Expand();
            foreach (TreeNode child in node.Nodes) RestoreFolders(child);
        }

        private TreeNode FolderNode(string name, string path, bool isRoot = false)
        {
            var node = EntryNode(new WorkspaceEntry { Name = name, Path = path, Directory = true });
            if (!isRoot) node.ToolTipText = path + "\n单击展开，双击进入";
            node.Nodes.Add(new TreeNode("展开以查看") { ImageKey = WorkspaceIcons.Other, SelectedImageKey = WorkspaceIcons.Other });
            return node;
        }

        private TreeNode ParentNode(string parentPath)
        {
            return new TreeNode("..（上级目录）")
            {
                Tag = new WorkspaceEntry { Name = "..", Path = parentPath, Directory = true, ParentLink = true },
                ToolTipText = "双击返回上级文件夹：" + parentPath,
                ImageKey = WorkspaceIcons.Folder,
                SelectedImageKey = WorkspaceIcons.Folder,
                ForeColor = theme.MutedInk
            };
        }

        private TreeNode EntryNode(WorkspaceEntry item)
        {
            var icon = item.Directory ? WorkspaceIcons.Folder : WorkspaceIcons.Kind(item.Path);
            var text = item.Name;
            var tooltip = item.Path;
            var color = Color.Empty;
            if (!item.Directory && !String.IsNullOrEmpty(item.GitState))
            {
                var badges = new List<string>();
                if (item.GitState == "changed")
                {
                    badges.Add("●");
                    color = theme.DirtyInk;
                    tooltip += "\n状态：有未提交修改";
                }
                else if (item.GitState == "untracked")
                {
                    badges.Add("未提交");
                    color = theme.MutedInk;
                    tooltip += "\n状态：尚未纳入版本";
                }
                else if (item.GitState == "noCommit")
                {
                    badges.Add("尚无提交");
                    color = theme.MutedInk;
                    tooltip += "\n状态：尚无提交";
                }
                else if (item.GitState == "clean")
                {
                    tooltip += "\n状态：与最新提交一致";
                }
                if (item.Ahead > 0)
                {
                    badges.Add("↑" + item.Ahead);
                    tooltip += "\n领先远程 " + item.Ahead + " 个版本";
                }
                if (item.Behind > 0)
                {
                    badges.Add("↓" + item.Behind);
                    tooltip += "\n落后远程 " + item.Behind + " 个版本";
                }
                if (badges.Count > 0) text += "  " + String.Join(" ", badges);
            }
            var node = new TreeNode(text) { Tag = item, ToolTipText = tooltip, ImageKey = icon, SelectedImageKey = icon };
            if (!color.IsEmpty) node.ForeColor = color;
            return node;
        }

        private static bool Pending(TreeNode node) { return node.Nodes.Count == 1 && node.Nodes[0].Tag == null; }

        private void PostToUi(Action action)
        {
            if (IsDisposed || !IsHandleCreated) return;
            try
            {
                BeginInvoke(new Action(() =>
                {
                    if (!IsDisposed) action();
                }));
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private void LoadChildren(TreeNode node)
        {
            var entry = (WorkspaceEntry)node.Tag;
            var cache = folderEntries;
            var reader = host == null ? null : host.ReadFolder;
            if (reader == null) return;
            WorkspaceListing cached;
            if (cache.TryGetValue(entry.Path, out cached))
            {
                ApplyChildren(node, entry, cache, cached);
                return;
            }
            node.Nodes[0].Tag = false;
            node.Nodes[0].Text = "正在加载…";
            Task.Run(() =>
            {
                try
                {
                    var listing = reader(entry.Path);
                    PostToUi(() =>
                    {
                        if (node.TreeView != tree || !ReferenceEquals(cache, folderEntries)) return;
                        cache[entry.Path] = listing;
                        ApplyChildren(node, entry, cache, listing);
                    });
                }
                catch (Exception error)
                {
                    PostToUi(() =>
                    {
                        if (node.TreeView != tree) return;
                        node.Nodes.Clear();
                        node.Nodes.Add(new TreeNode("无法读取，收起后重试"));
                        status.Text = error.Message;
                    });
                }
            });
        }

        private void ApplyChildren(TreeNode node, WorkspaceEntry entry, Dictionary<string, WorkspaceListing> cache, WorkspaceListing listing)
        {
            if (IsDisposed || node.TreeView != tree || !ReferenceEquals(cache, folderEntries)) return;
            if (node.Parent == null) UpdateProjectBar(listing.Project);
            var keepExpanded = node.IsExpanded || node.Parent == null || expandedFolders.Contains(entry.Path);
            var parentPath = node.Parent == null ? ParentFolder(entry.Path) : null;
            tree.BeginUpdate();
            try
            {
                node.Nodes.Clear();
                if (!String.IsNullOrEmpty(parentPath))
                    node.Nodes.Add(ParentNode(parentPath));
                foreach (var item in listing.Entries)
                    node.Nodes.Add(item.Directory ? FolderNode(item.Name, item.Path) : EntryNode(item));
                if (listing.Truncated)
                {
                    var limit = listing.Limit > 0 ? listing.Limit : listing.Entries.Length;
                    node.Nodes.Add(new TreeNode("仅显示前 " + limit + " 项（其余已省略）")
                    {
                        Tag = false,
                        ForeColor = theme.MutedInk,
                        ImageKey = WorkspaceIcons.Other,
                        SelectedImageKey = WorkspaceIcons.Other
                    });
                }
            }
            finally { tree.EndUpdate(); }
            if (keepExpanded && node.Nodes.Count > 0)
            {
                // Expand after EndUpdate so SysTreeView32 recalculates visible child rows.
                node.Collapse(false);
                node.Expand();
                foreach (TreeNode child in node.Nodes) RestoreFolders(child);
            }
        }

        internal void Activate(TreeNode node)
        {
            CancelPendingToggle();
            var item = node == null ? null : node.Tag as WorkspaceEntry;
            if (item == null || host == null) return;
            if (item.ParentLink)
            {
                if (host.SelectFolder != null) host.SelectFolder(item.Path);
                return;
            }
            if (item.Directory)
            {
                if (node.Parent != null && host.SelectFolder != null) host.SelectFolder(item.Path);
                return;
            }
            if (host.OpenFile != null) host.OpenFile(item.Path, root);
        }

        private Rectangle TabActionBounds(Rectangle row)
        {
            var width = Math.Min(row.Width, outside.ItemHeight + 4);
            return new Rectangle(row.Right - width, row.Y, width, row.Height);
        }

        private void RememberContextTab(object sender, MouseEventArgs args)
        {
            if (args.Button != MouseButtons.Right) return;
            var index = outside.IndexFromPoint(args.Location);
            contextTab = index >= 0 ? outside.Items[index] as WorkspaceTab : null;
            if (contextTab != null && !contextTab.IsSection) outside.SelectedIndex = index;
        }

        private void PopulateTabMenu(object sender, System.ComponentModel.CancelEventArgs args)
        {
            tabOptions.Items.Clear();
            var target = contextTab ?? (outside.SelectedItem as WorkspaceTab);
            if (target != null && !target.IsSection)
            {
                var name = Path.GetFileName(target.Path);
                if (target.CanClose)
                {
                    tabOptions.Items.Add("关闭 " + name, null, (s, e) => CloseExternal(target));
                }
                else if (target.History)
                {
                    tabOptions.Items.Add("重新打开 " + name, null, (s, e) => OpenExternal(target));
                    if (host != null && host.RemoveHistory != null)
                        tabOptions.Items.Add("从历史移除", null, (s, e) => { host.RemoveHistory(target.Path); RefreshExternal(); });
                }
                if (host != null && host.SelectFolder != null && !target.Path.Contains("://") && Path.IsPathRooted(target.Path))
                {
                    var folder = Path.GetDirectoryName(target.Path);
                    if (!String.IsNullOrEmpty(folder) && Directory.Exists(folder) &&
                        !String.Equals(folder, root, StringComparison.OrdinalIgnoreCase))
                        tabOptions.Items.Add("定位所在文件夹", null, (s, e) => host.SelectFolder(folder));
                }
            }
            var hasHistory = outside.Items.Cast<WorkspaceTab>().Any(tab => tab.History);
            if (hasHistory && host != null && host.ClearHistory != null)
            {
                if (tabOptions.Items.Count > 0) tabOptions.Items.Add(new ToolStripSeparator());
                tabOptions.Items.Add("清空历史记录", null, (s, e) => { host.ClearHistory(); RefreshExternal(); });
            }
            if (WorkspaceClosePreferences.Action != WorkspaceCloseAction.Ask)
            {
                if (tabOptions.Items.Count > 0) tabOptions.Items.Add(new ToolStripSeparator());
                tabOptions.Items.Add("恢复关闭窗口提示", null, (s, e) => WorkspaceClosePreferences.Action = WorkspaceCloseAction.Ask);
            }
            contextTab = null;
            args.Cancel = tabOptions.Items.Count == 0;
        }

        private void ClickExternal(object sender, MouseEventArgs args)
        {
            if (args.Button != MouseButtons.Left) return;
            var index = outside.IndexFromPoint(args.Location);
            if (index < 0) return;
            var item = (WorkspaceTab)outside.Items[index];
            if (item.IsSection) return;
            if (item.CanClose && TabActionBounds(outside.GetItemRectangle(index)).Contains(args.Location))
                CloseExternal(item);
            else OpenExternal(item);
        }

        private void HoverExternal(object sender, MouseEventArgs args)
        {
            var index = outside.IndexFromPoint(args.Location);
            var tooltip = "";
            if (index >= 0)
            {
                var item = (WorkspaceTab)outside.Items[index];
                if (!item.IsSection)
                {
                    tooltip = item.Path;
                    if (TabActionBounds(outside.GetItemRectangle(index)).Contains(args.Location))
                    {
                        if (item.CanClose) tooltip = "关闭 " + Path.GetFileName(item.Path);
                        else if (item.History) tooltip = "历史文件 · 点击重新打开（右键可移除）";
                    }
                }
            }
            if (tips.GetToolTip(outside) != tooltip) tips.SetToolTip(outside, tooltip);
        }

        private void OpenExternal(WorkspaceTab item)
        {
            if (host != null && host.OpenFile != null && item != null && !item.IsSection) host.OpenFile(item.Path, root);
        }

        private void CloseExternal(WorkspaceTab item)
        {
            if (host == null || host.CloseFile == null || item == null || item.IsSection) return;
            // The current Word window can be destroyed by Close. Let the click finish first.
            BeginInvoke(new Action(() =>
            {
                if (IsDisposed) return;
                host.CloseFile(item.Path);
                RefreshExternal();
            }));
        }

        internal void RefreshExternal(string incomingDocument = null)
        {
            if (host == null || host.ReadTabs == null || IsDisposed) return;
            WorkspaceTab[] tabs;
            try
            {
                tabs = host.ReadTabs();
                var path = incomingDocument ?? (host.ActiveFile == null ? null : host.ActiveFile());
                if (!String.Equals(activePath, path, StringComparison.OrdinalIgnoreCase))
                {
                    activePath = path;
                    outside.Invalidate();
                }
            }
            catch (COMException) { return; }
            if (tabs.Length == outside.Items.Count && tabs.Select((tab, index) => tab.Matches((WorkspaceTab)outside.Items[index])).All(match => match)) return;
            var selected = outside.SelectedItem as WorkspaceTab;
            var top = outside.TopIndex;
            outside.BeginUpdate();
            try
            {
                outside.Items.Clear();
                outside.Items.AddRange(tabs);
                if (selected != null && !selected.IsSection)
                    outside.SelectedIndex = Array.FindIndex(tabs, tab => !tab.IsSection && String.Equals(tab.Path, selected.Path, StringComparison.OrdinalIgnoreCase));
                if (tabs.Length > 0) outside.TopIndex = Math.Min(top, tabs.Length - 1);
            }
            finally { outside.EndUpdate(); }
        }

        private void DrawExternal(object sender, DrawItemEventArgs args)
        {
            if (args.Index < 0 || args.Index >= outside.Items.Count) return;
            var item = (WorkspaceTab)outside.Items[args.Index];
            var bounds = args.Bounds;
            if (item.IsSection)
            {
                using (var background = new SolidBrush(theme.Surface))
                    args.Graphics.FillRectangle(background, bounds);
                using (var line = new Pen(theme.Border, 1f))
                    args.Graphics.DrawLine(line, bounds.X + 6, bounds.Y + 4, bounds.Right - 6, bounds.Y + 4);
                var headerBounds = new Rectangle(bounds.X + 8, bounds.Y + 5, Math.Max(0, bounds.Width - 16), Math.Max(0, bounds.Height - 5));
                TextRenderer.DrawText(args.Graphics, item.Label, outside.Font, headerBounds, theme.MutedInk,
                    TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis);
                return;
            }
            var current = !item.History && String.Equals(item.Path, activePath, StringComparison.OrdinalIgnoreCase);
            var selected = (args.State & DrawItemState.Selected) != 0 && outside.Focused;
            using (var background = new SolidBrush(current || selected ? theme.SelectionBg : theme.Surface))
                args.Graphics.FillRectangle(background, bounds);
            if (current)
                using (var accent = new SolidBrush(theme.Accent))
                    args.Graphics.FillRectangle(accent, bounds.X, bounds.Y + 2, 3, bounds.Height - 4);
            icons.Draw(args.Graphics, bounds.X + 7, bounds.Y + (bounds.Height - icons.ImageSize.Height) / 2,
                icons.Images.IndexOfKey("word"));
            const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
            var showAction = item.CanClose || item.History;
            var action = TabActionBounds(bounds);
            var text = new Rectangle(bounds.X + 27, bounds.Y, Math.Max(0, bounds.Width - 30 - (showAction ? action.Width : 0)), bounds.Height);
            var ink = item.History ? theme.MutedInk : theme.Ink;
            TextRenderer.DrawText(args.Graphics, Path.GetFileName(item.Path), outside.Font, text, ink,
                flags | TextFormatFlags.EndEllipsis);
            if (showAction) DrawTabAction(args.Graphics, action, item.History);
            args.DrawFocusRectangle();
        }

        private void DrawTabAction(Graphics graphics, Rectangle bounds, bool history)
        {
            var x = bounds.X + bounds.Width / 2;
            var y = bounds.Y + bounds.Height / 2;
            var radius = Math.Max(4, bounds.Height / 5);
            var saved = graphics.Save();
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var color = history ? theme.MutedInk : (theme.IsDark ? Color.FromArgb(186, 194, 206) : Color.FromArgb(75, 94, 118));
            using (var pen = new Pen(color, 1.3f))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                if (history)
                {
                    graphics.DrawEllipse(pen, x - radius, y - radius, radius * 2, radius * 2);
                    graphics.DrawLines(pen, new[] { new Point(x, y - radius + 2), new Point(x, y), new Point(x + radius / 2, y + radius / 3) });
                }
                else
                {
                    graphics.DrawLine(pen, x - radius + 1, y - radius + 1, x + radius - 1, y + radius - 1);
                    graphics.DrawLine(pen, x - radius + 1, y + radius - 1, x + radius - 1, y - radius + 1);
                }
            }
            graphics.Restore(saved);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                SystemEvents.UserPreferenceChanged -= themePreferenceHandler;
                watchDebounce.Dispose();
                clickToggleTimer.Dispose();
                if (watcher != null) { watcher.Dispose(); watcher = null; }
                timer.Dispose();
                tips.Dispose();
                tabOptions.Dispose();
                treeOptions.Dispose();
                icons.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
