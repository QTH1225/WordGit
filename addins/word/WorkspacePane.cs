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
        internal string Name, Path;
        internal bool Directory;
        internal bool ParentLink;
        // The kernel's view of a .docx in a repository: badge after the name ("" for none), tone
        // and tooltip. Null for folders and files without version state.
        internal string Badge, Tone, Tooltip;
    }

    // The project bar of workspace/list: the kernel's line for the folder's project.
    internal sealed class WorkspaceProjectSummary
    {
        internal string Root;
        internal ViewLine View;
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
                .OfType<Dictionary<string, object>>().Select(item =>
                {
                    var view = Json.Object(item, "view");
                    return new WorkspaceEntry
                    {
                        Name = Json.String(item, "name"),
                        Path = Json.String(item, "path"),
                        Directory = Json.Bool(item, "directory"),
                        Badge = Json.String(view, "badge"),
                        Tone = Json.String(view, "tone"),
                        Tooltip = Json.String(view, "tooltip"),
                    };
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
                    View = ViewLine.From(Json.Object(project, "view")),
                },
            };
        }
    }

    internal enum WorkspaceDocKind
    {
        Normal = 0,
        Compare = 1,
        Preview = 2,
        Merge = 3,
        ProtectedView = 4
    }

    internal struct WorkspaceTabBadge
    {
        internal readonly string Text;
        internal readonly string Tone;

        internal WorkspaceTabBadge(string text, string tone)
        {
            Text = text;
            Tone = tone;
        }
    }

    internal sealed class WorkspaceOpenDoc
    {
        internal const string ProtectedPrefix = "pvw|";

        internal string Key;
        internal string DisplayName;
        internal string FullPath;
        internal bool IsModified;
        internal bool IsReadOnly;
        internal bool IsCompatibility;
        internal bool IsProtectedView;
        internal bool IsUnsavedNew;
        internal bool IsDetached;
        internal bool EphemeralSession;
        internal WorkspaceDocKind Kind;

        internal static bool IsProtectedKey(string key)
        {
            return !String.IsNullOrEmpty(key) && key.StartsWith(ProtectedPrefix, StringComparison.OrdinalIgnoreCase);
        }

        internal static string UnwrapProtectedPath(string key)
        {
            return IsProtectedKey(key) ? key.Substring(ProtectedPrefix.Length) : key;
        }

        internal static WorkspaceOpenDoc FromPath(string path)
        {
            if (String.IsNullOrEmpty(path)) return null;
            var protectedView = IsProtectedKey(path);
            var raw = protectedView ? UnwrapProtectedPath(path) : path;
            var rooted = !String.IsNullOrEmpty(raw) &&
                (raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                 raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                 System.IO.Path.IsPathRooted(raw));
            var name = rooted ? System.IO.Path.GetFileName(raw) : raw;
            if (String.IsNullOrEmpty(name)) name = raw;
            var session = rooted && AppPaths.IsSessionFile(raw);
            var ext = rooted ? System.IO.Path.GetExtension(raw) : "";
            var compat = String.Equals(ext, ".doc", StringComparison.OrdinalIgnoreCase) ||
                String.Equals(ext, ".rtf", StringComparison.OrdinalIgnoreCase);
            var kind = protectedView ? WorkspaceDocKind.ProtectedView : ClassifyKind(raw, name, session, false);
            return new WorkspaceOpenDoc
            {
                Key = path,
                DisplayName = name,
                FullPath = rooted ? raw : "",
                IsModified = false,
                IsReadOnly = protectedView,
                IsCompatibility = compat,
                IsProtectedView = protectedView,
                IsUnsavedNew = !protectedView && !rooted,
                EphemeralSession = session,
                Kind = kind,
            };
        }

        internal static WorkspaceDocKind ClassifyKind(string fullPath, string displayName, bool isSession, bool isReadOnly)
        {
            var baseName = String.IsNullOrEmpty(displayName) ? "" : System.IO.Path.GetFileNameWithoutExtension(displayName);
            if (baseName.EndsWith("-版本对比", StringComparison.OrdinalIgnoreCase) ||
                baseName.EndsWith("-comparison", StringComparison.OrdinalIgnoreCase) ||
                baseName.EndsWith(UiText.VersionCompareFileSuffix, StringComparison.OrdinalIgnoreCase))
                return WorkspaceDocKind.Compare;
            if (!String.IsNullOrEmpty(fullPath) && !fullPath.Contains("://") && System.IO.Path.IsPathRooted(fullPath))
            {
                try { if (File.Exists(fullPath + ".wordgit")) return WorkspaceDocKind.Merge; }
                catch (Exception) { }
            }
            if (baseName.IndexOf("-分支合并稿", StringComparison.OrdinalIgnoreCase) >= 0 ||
                baseName.IndexOf("-合并稿", StringComparison.OrdinalIgnoreCase) >= 0 ||
                baseName.IndexOf("-merge", StringComparison.OrdinalIgnoreCase) >= 0)
                return WorkspaceDocKind.Merge;
            if (isSession)
                return isReadOnly ? WorkspaceDocKind.Preview : WorkspaceDocKind.Compare;
            return WorkspaceDocKind.Normal;
        }
    }

    internal sealed class WorkspaceHost
    {
        internal Func<string, WorkspaceListing> ReadFolder;
        internal Func<WorkspaceTab[]> ReadTabs;
        internal Func<string> ActiveFile;
        internal Action<string, string> OpenFile;
        internal Action NewDocument;
        internal Action<string> CloseFile;
        internal Action<string> CloseOtherFiles;
        internal Action<string> CloseAfterFiles;
        internal Action CloseAllFiles;
        internal Func<string, bool> ToggleLockTab;
        internal Func<string, int, bool> ReorderTab;
        internal Action<string> DetachFile;
        internal Action<string> ReattachFile;
        internal Action<string> SideBySideFile;
        internal Action<string> SaveFile;
        internal Action<string> SaveFileAs;
        internal Action<string> EnableEditing;
        internal Action<string> RenameFile;
        internal Func<string, string> CreateDocInFolder;
        internal Func<string, string> CreateFolderInFolder;
        internal Func<string, string> DuplicateTreeFile;
        internal Func<string, bool, string> RenameTreeItem;
        internal Func<string, bool, bool> DeleteTreeItem;
        internal Action<string> RevealInExplorer;
        internal Action<string> RemoveHistory;
        internal Action ClearHistory;
        internal Action<string> SelectFolder;
        internal Func<bool> LocateActiveDocument;
        internal Action<string, bool> OpenProject;
        internal Action PickDocument;
        internal Action RefreshTree;
    }

    internal sealed class WorkspaceTab
    {
        private static readonly WorkspaceTabBadge[] NoBadges = new WorkspaceTabBadge[0];

        internal readonly string Path;
        internal readonly string DisplayName;
        internal readonly string FullPath;
        internal readonly bool History;
        internal readonly bool CanClose;
        internal readonly bool IsSection;
        internal readonly string Label;
        internal readonly bool IsModified;
        internal readonly bool IsReadOnly;
        internal readonly bool IsCompatibility;
        internal readonly bool IsProtectedView;
        internal readonly bool IsUnsavedNew;
        internal readonly bool IsDetached;
        internal readonly bool IsLocked;
        internal readonly WorkspaceDocKind Kind;

        internal WorkspaceTab(string path, bool opened)
        {
            Path = path ?? "";
            CanClose = opened;
            History = !opened;
            if (opened)
            {
                var doc = WorkspaceOpenDoc.FromPath(Path);
                if (doc != null)
                {
                    DisplayName = doc.DisplayName;
                    FullPath = doc.FullPath;
                    IsModified = doc.IsModified;
                    IsReadOnly = doc.IsReadOnly;
                    IsCompatibility = doc.IsCompatibility;
                    IsProtectedView = doc.IsProtectedView;
                    IsUnsavedNew = doc.IsUnsavedNew;
                    Kind = doc.Kind;
                    return;
                }
            }
            FullPath = Path;
            var name = System.IO.Path.GetFileName(Path);
            DisplayName = String.IsNullOrEmpty(name) ? Path : name;
        }

        internal WorkspaceTab(WorkspaceOpenDoc doc, bool locked)
        {
            Path = doc.Key ?? "";
            DisplayName = String.IsNullOrEmpty(doc.DisplayName) ? Path : doc.DisplayName;
            FullPath = doc.FullPath ?? "";
            CanClose = true;
            History = false;
            IsModified = doc.IsModified;
            IsReadOnly = doc.IsReadOnly;
            IsCompatibility = doc.IsCompatibility;
            IsProtectedView = doc.IsProtectedView;
            IsUnsavedNew = doc.IsUnsavedNew;
            IsDetached = doc.IsDetached;
            IsLocked = locked;
            Kind = doc.Kind;
        }

        private WorkspaceTab(string sectionLabel)
        {
            IsSection = true;
            Label = sectionLabel;
            Path = "";
            DisplayName = sectionLabel ?? "";
            FullPath = "";
        }

        private WorkspaceTab(string key, string displayName, string fullPath, bool opened)
        {
            Path = key ?? "";
            DisplayName = String.IsNullOrEmpty(displayName) ? Path : displayName;
            FullPath = fullPath ?? "";
            CanClose = opened;
            History = !opened;
        }

        internal static WorkspaceTab Section(string label) { return new WorkspaceTab(label); }

        // Pure in-memory placeholder tab used during early preload so TopTabsPane reserves its
        // bar height and renders the active filename before any File.Exists or kernel call runs.
        internal static WorkspaceTab Placeholder(string key, string displayName)
        {
            var raw = key ?? "";
            var name = String.IsNullOrEmpty(displayName) ? raw : displayName;
            var full = "";
            if (!String.IsNullOrEmpty(raw) && !WorkspaceOpenDoc.IsProtectedKey(raw))
            {
                try
                {
                    if (raw.StartsWith("https://", StringComparison.OrdinalIgnoreCase) ||
                        raw.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
                        System.IO.Path.IsPathRooted(raw))
                    {
                        full = raw;
                        if (String.IsNullOrEmpty(displayName))
                        {
                            var fileName = System.IO.Path.GetFileName(raw);
                            if (!String.IsNullOrEmpty(fileName)) name = fileName;
                        }
                    }
                }
                catch (ArgumentException) { }
            }
            return new WorkspaceTab(raw, name, full, true);
        }

        internal WorkspaceTabBadge[] Badges()
        {
            if (IsSection || History) return NoBadges;
            var list = new List<WorkspaceTabBadge>(3);
            switch (Kind)
            {
                case WorkspaceDocKind.ProtectedView:
                    list.Add(new WorkspaceTabBadge(UiText.WorkspaceBadgeProtected, "warning"));
                    break;
                case WorkspaceDocKind.Compare:
                    list.Add(new WorkspaceTabBadge(UiText.WorkspaceBadgeCompare, "accent"));
                    break;
                case WorkspaceDocKind.Preview:
                    list.Add(new WorkspaceTabBadge(UiText.WorkspaceBadgePreview, "muted"));
                    break;
                case WorkspaceDocKind.Merge:
                    list.Add(new WorkspaceTabBadge(UiText.WorkspaceBadgeMerge, "warning"));
                    break;
            }
            if (IsDetached)
                list.Add(new WorkspaceTabBadge(UiText.WorkspaceBadgeDetached, "accent"));
            if (IsCompatibility)
                list.Add(new WorkspaceTabBadge(UiText.WorkspaceBadgeCompat, "muted"));
            if (IsReadOnly && !IsProtectedView)
                list.Add(new WorkspaceTabBadge(UiText.WorkspaceBadgeReadOnly, "muted"));
            return list.Count == 0 ? NoBadges : list.ToArray();
        }

        internal bool Matches(WorkspaceTab other)
        {
            return other != null && IsSection == other.IsSection && Label == other.Label &&
                History == other.History && CanClose == other.CanClose &&
                IsModified == other.IsModified && IsReadOnly == other.IsReadOnly &&
                IsCompatibility == other.IsCompatibility && IsProtectedView == other.IsProtectedView &&
                IsUnsavedNew == other.IsUnsavedNew && IsDetached == other.IsDetached && IsLocked == other.IsLocked &&
                Kind == other.Kind && DisplayName == other.DisplayName &&
                String.Equals(Path, other.Path, StringComparison.OrdinalIgnoreCase);
        }

        public override string ToString()
        {
            if (IsSection) return Label ?? "";
            var name = String.IsNullOrEmpty(DisplayName) ? System.IO.Path.GetFileName(Path) : DisplayName;
            if (History) return UiText.Format(UiText.WorkspaceHistoryTab, name);
            return IsModified ? "* " + name : name;
        }

        // Documents with the same file name get the shortest trailing part of their folder that
        // tells them apart ("资料", "甲方\资料"); a name that appears once gets no hint.
        internal static Dictionary<string, string> FolderHints(IEnumerable<WorkspaceTab> tabs)
        {
            var hints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var candidates = new List<KeyValuePair<string, string>>();
            var seenKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var tab in tabs)
            {
                if (tab == null || tab.IsSection || String.IsNullOrEmpty(tab.Path)) continue;
                var location = !String.IsNullOrEmpty(tab.FullPath) ? tab.FullPath :
                    (WorkspaceOpenDoc.IsProtectedKey(tab.Path) ? WorkspaceOpenDoc.UnwrapProtectedPath(tab.Path) : tab.Path);
                if (String.IsNullOrEmpty(location) || (location.IndexOf('\\') < 0 && location.IndexOf('/') < 0))
                    continue;
                if (AppPaths.IsSessionFile(location)) continue;
                if (seenKeys.Add(tab.Path))
                    candidates.Add(new KeyValuePair<string, string>(tab.Path, location));
            }
            var groups = candidates.GroupBy(pair => Segments(pair.Value).LastOrDefault() ?? "", StringComparer.OrdinalIgnoreCase);
            foreach (var group in groups)
            {
                var items = group.ToArray();
                if (items.Length < 2) continue;
                var folders = items.Select(pair => { var parts = Segments(pair.Value); return parts.Take(Math.Max(0, parts.Length - 1)).ToArray(); }).ToArray();
                var deepest = folders.Max(folder => folder.Length);
                var depth = 1;
                while (depth < deepest && folders.Select(folder => Tail(folder, depth, "\\")).Distinct(StringComparer.OrdinalIgnoreCase).Count() < items.Length)
                    depth++;
                for (var i = 0; i < items.Length; i++)
                    hints[items[i].Key] = Tail(folders[i], depth, items[i].Value.IndexOf('\\') >= 0 ? "\\" : "/");
            }
            return hints;
        }

        private static string[] Segments(string path)
        {
            return path.Split(new[] { '\\', '/' }, StringSplitOptions.RemoveEmptyEntries);
        }

        private static string Tail(string[] folder, int depth, string separator)
        {
            var count = Math.Min(depth, folder.Length);
            return String.Join(separator, folder.Skip(folder.Length - count));
        }

        // Single immediate parent folder name for compact recent-closed hover tooltips (e.g. "桌面", "2026-12").
        internal static string ParentFolder(string fullPath)
        {
            if (String.IsNullOrEmpty(fullPath)) return "";
            var location = WorkspaceOpenDoc.IsProtectedKey(fullPath) ? WorkspaceOpenDoc.UnwrapProtectedPath(fullPath) : fullPath;
            if (String.IsNullOrEmpty(location) || location.Contains("://")) return "";
            if (location.IndexOf('\\') < 0 && location.IndexOf('/') < 0) return "";
            if (AppPaths.IsSessionFile(location)) return "";
            var sep = location.IndexOf('\\') >= 0 ? "\\" : "/";
            var parts = Segments(location);
            if (parts.Length < 2) return "";
            var last = parts[parts.Length - 2];
            return last.Length == 2 && last[1] == ':' ? last + sep : last;
        }

        // Concise 1-2 folder location for hover tooltips (e.g. "桌面", "稿件\2026-12", "…\Papers\2026-12")
        // so long cloud/OneDrive absolute paths do not cover neighboring rows.
        internal static string ShortLocation(string fullPath, int maxTwoFolderChars = 24)
        {
            if (String.IsNullOrEmpty(fullPath)) return "";
            var location = WorkspaceOpenDoc.IsProtectedKey(fullPath) ? WorkspaceOpenDoc.UnwrapProtectedPath(fullPath) : fullPath;
            if (String.IsNullOrEmpty(location) || location.Contains("://")) return "";
            if (location.IndexOf('\\') < 0 && location.IndexOf('/') < 0) return "";
            if (AppPaths.IsSessionFile(location)) return "";
            var sep = location.IndexOf('\\') >= 0 ? "\\" : "/";
            var parts = Segments(location);
            if (parts.Length < 2) return "";
            var folders = parts.Take(parts.Length - 1).ToArray();
            var last = folders[folders.Length - 1];
            if (folders.Length == 1)
                return last.Length == 2 && last[1] == ':' ? last + sep : last;
            var prev = folders[folders.Length - 2];
            var prevIsDrive = prev.Length == 2 && prev[1] == ':';
            if (!prevIsDrive)
            {
                var pair = prev + sep + last;
                if (pair.Length <= maxTwoFolderChars)
                {
                    var rootIsDrive = folders[0].Length == 2 && folders[0][1] == ':';
                    var hiddenFolders = folders.Length - 2 - (rootIsDrive ? 1 : 0);
                    return hiddenFolders > 0 ? "…" + sep + pair : pair;
                }
            }
            return last;
        }
    }

    [ComVisible(true), Guid("0A5CA3F1-133A-4E74-9498-50CD373364BE"), ProgId(WorkspacePane.ProgId)]
    [ClassInterface(ClassInterfaceType.AutoDispatch)]
    public sealed class WorkspacePane : UserControl
    {
        internal const string ProgId = "WordGit.WorkspacePane";
        private readonly Button choose = new Button { Name = "chooseFolder", Text = UiText.WorkspaceChooseFolder, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        private readonly Button refresh = new Button { Name = "refreshTree", Text = UiText.CommonRefresh, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        private readonly Button locateActive = new Button { Name = "locateActive", Text = "", AutoSize = false, Margin = new Padding(4, 0, 0, 0) };
        private readonly Button copyPath = new Button { Name = "copyPath", Text = UiText.WorkspaceCopy, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(3, 0, 0, 0) };
        private readonly Button newDoc = new Button { Name = "newDocument", Text = UiText.WorkspaceNewDoc, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 4, 0) };
        private readonly Button add = new Button { Name = "openFile", Text = UiText.WorkspaceOpenFile, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink };
        private readonly Button clearRecent = new Button { Name = "clearRecentClosed", Text = UiText.WorkspaceClearHistory, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Visible = false };
        private readonly Button projectAction = new Button { Name = "projectOverview", Text = UiText.ProjectOverview, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(6, 0, 0, 0) };
        private readonly Label pathCaption = new Label { Text = UiText.WorkspaceCurrentFolder, AutoSize = true, Anchor = AnchorStyles.Left, TextAlign = ContentAlignment.MiddleLeft, Margin = new Padding(0, 0, 5, 0) };
        private readonly TextBox pathBox = new TextBox { Name = "folderPath", Dock = DockStyle.Fill, ReadOnly = true, BorderStyle = BorderStyle.None, Margin = new Padding(0) };
        private readonly TableLayoutPanel pathBar = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 4, RowCount = 1, Margin = new Padding(0, 2, 0, 2) };
        private readonly Label projectStatus = new Label { Name = "projectStatus", Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        private readonly TableLayoutPanel projectBar = new TableLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 2, 0, 4), Visible = false };
        private readonly Label status = new Label { Dock = DockStyle.Bottom, AutoEllipsis = true, Height = 22, TextAlign = ContentAlignment.MiddleLeft };
        private readonly WorkspaceTreeView tree = new WorkspaceTreeView { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, HideSelection = false, FullRowSelect = true, ShowNodeToolTips = true };
        private readonly TabListBox outside = new TabListBox { Dock = DockStyle.Fill, BorderStyle = BorderStyle.None, IntegralHeight = false, DrawMode = DrawMode.OwnerDrawFixed };
        private readonly Panel pathFrame;
        private readonly Panel treeFrame;
        private readonly Panel outsideFrame;
        private readonly TableLayoutPanel filesSection;
        private readonly TableLayoutPanel tabsSection;
        private readonly SplitContainer sectionSplit;
        private readonly List<Label> sectionLabels = new List<Label>();
        private string workspaceOrder = "files-first";
        private int workspaceSplit = AppSettings.DefaultWorkspaceSplit;
        private bool tabsHidden;
        private bool hasRecentClosedItems;
        private Label tabsSectionLabel;
        private bool splitterDragging;
        private bool adjustingSplitter;
        private bool draggingSectionHeader;
        private bool draggedSectionIsFiles;
        private bool headerDragDropHint;
        private bool hoverFilesHeader;
        private bool hoverTabsHeader;
        private Control filesToolbarRow;
        private Control tabsToolbarRow;
        private Point headerDragStartScreen;
        private readonly ImageList icons = WorkspaceIcons.Create();
        private readonly Timer timer = new Timer { Interval = 950 };
        private readonly Timer watchDebounce = new Timer { Interval = 650 };
        private readonly Timer locateFlashTimer = new Timer { Interval = 30 };
        private readonly Timer clickToggleTimer = new Timer();
        private readonly System.Diagnostics.Stopwatch locateFlashClock = new System.Diagnostics.Stopwatch();
        private TreeNode locateFlashNode;
        private string locateFlashPath;
        private int refreshGeneration;
        private const int LocateFlashHoldMs = 450;
        private const int LocateFlashFadeMs = 1550;
        private const int LocateFlashTotalMs = LocateFlashHoldMs + LocateFlashFadeMs;
        private static readonly HashSet<string> WatchedDocExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            ".docx", ".doc", ".docm", ".rtf", ".odt", ".wps"
        };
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
        private string pendingRevealPath;
        // Folder hint drawn after a document name that another listed document shares (path -> hint).
        private Dictionary<string, string> tabHints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private WorkspaceProjectSummary currentProject;
        private WorkspaceTab contextTab;
        private TreeNode pendingToggleNode;
        private TreeNode contextTreeNode;
        private bool suppressNativeDoubleClickToggle;
        private Font badgeFont;
        private WorkspaceTab dragTab;
        private Point dragStartPoint;
        private bool isDraggingTab;
        private bool suppressClickAfterDrag;

        private sealed class WorkspaceTreeView : TreeView
        {
            private const int TvmSetExtendedStyle = 0x112C;
            private const int TvsExDoubleBuffer = 0x0004;
            private const int WmReflectNotify = 0x204E;
            private const int NmCustomDrawCode = -12;
            private const int CddsPrePaint = 0x00000001;
            private const int CddsItemPrePaint = 0x00010001;
            private const int CdrfNewFont = 0x0002;
            private const int CdrfNotifyItemDraw = 0x0020;
            private const uint CdisSelected = 0x0001;
            private const uint CdisFocus = 0x0010;

            internal IntPtr FlashItemHandle;
            internal Color? FlashBackColor;
            internal Color? FlashForeColor;

            [StructLayout(LayoutKind.Sequential)]
            private struct NmHdr { internal IntPtr hwndFrom; internal IntPtr idFrom; internal int code; }

            [StructLayout(LayoutKind.Sequential)]
            private struct NativeRect { internal int left, top, right, bottom; }

            [StructLayout(LayoutKind.Sequential)]
            private struct NmCustomDraw
            {
                internal NmHdr hdr;
                internal int dwDrawStage;
                internal IntPtr hdc;
                internal NativeRect rc;
                internal IntPtr dwItemSpec;
                internal uint uItemState;
                internal IntPtr lItemlParam;
            }

            [StructLayout(LayoutKind.Sequential)]
            private struct NmTvCustomDraw
            {
                internal NmCustomDraw nmcd;
                internal uint clrText;
                internal uint clrTextBk;
                internal int iLevel;
            }

            [DllImport("user32.dll")]
            private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

            private static uint ToColorRef(Color color)
            {
                return (uint)(color.R | (color.G << 8) | (color.B << 16));
            }

            protected override void OnHandleCreated(EventArgs e)
            {
                base.OnHandleCreated(e);
                SendMessage(Handle, TvmSetExtendedStyle, (IntPtr)TvsExDoubleBuffer, (IntPtr)TvsExDoubleBuffer);
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WmReflectNotify && m.LParam != IntPtr.Zero)
                {
                    var hdr = (NmHdr)Marshal.PtrToStructure(m.LParam, typeof(NmHdr));
                    if (hdr.code == NmCustomDrawCode)
                    {
                        var nm = (NmTvCustomDraw)Marshal.PtrToStructure(m.LParam, typeof(NmTvCustomDraw));
                        if (nm.nmcd.dwDrawStage == CddsPrePaint)
                        {
                            m.Result = (IntPtr)CdrfNotifyItemDraw;
                            return;
                        }
                        if (nm.nmcd.dwDrawStage == CddsItemPrePaint &&
                            FlashBackColor.HasValue && FlashItemHandle != IntPtr.Zero &&
                            nm.nmcd.dwItemSpec == FlashItemHandle)
                        {
                            nm.clrTextBk = ToColorRef(FlashBackColor.Value);
                            if (FlashForeColor.HasValue)
                                nm.clrText = ToColorRef(FlashForeColor.Value);
                            // Suppress dull unfocused/focused native selection fill while the locate pulse plays.
                            nm.nmcd.uItemState &= ~(CdisSelected | CdisFocus);
                            Marshal.StructureToPtr(nm, m.LParam, false);
                            m.Result = (IntPtr)CdrfNewFont;
                            return;
                        }
                    }
                }
                base.WndProc(ref m);
            }
        }

        private sealed class TabListBox : ListBox
        {
            private const int WmEraseBkgnd = 0x0014;
            private const int WmMouseMove = 0x0200;
            private const int WmLButtonDown = 0x0201;
            private const int WmLButtonUp = 0x0202;
            private const int WmLButtonDblClk = 0x0203;

            internal bool HandlingLeftUp;
            private bool leftButtonDown;

            internal TabListBox()
            {
                DoubleBuffered = true;
            }

            private static Point DecodePoint(IntPtr lParam)
            {
                var raw = unchecked((int)lParam.ToInt64());
                var x = (short)(raw & 0xFFFF);
                var y = (short)((raw >> 16) & 0xFFFF);
                return new Point(x, y);
            }

            private void SelectHitRow(Point pt)
            {
                var hit = IndexFromPoint(pt);
                if (hit < 0 || hit >= Items.Count) return;
                var tab = Items[hit] as WorkspaceTab;
                if (tab != null && !tab.IsSection) SelectedIndex = hit;
            }

            protected override void OnMouseCaptureChanged(EventArgs e)
            {
                if (!HandlingLeftUp && !Capture) leftButtonDown = false;
                base.OnMouseCaptureChanged(e);
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WmEraseBkgnd)
                {
                    var hdc = m.WParam;
                    if (hdc != IntPtr.Zero && IsHandleCreated)
                    {
                        var count = Items.Count;
                        var top = count == 0 ? 0 : (count - TopIndex) * ItemHeight;
                        if (top < ClientSize.Height)
                        {
                            using (var g = Graphics.FromHdc(hdc))
                            using (var brush = new SolidBrush(BackColor))
                                g.FillRectangle(brush, 0, Math.Max(0, top), ClientSize.Width, ClientSize.Height - Math.Max(0, top));
                        }
                        m.Result = (IntPtr)1;
                        return;
                    }
                }
                // Bypass native Win32 LISTBOX WM_LBUTTONDOWN modal xxxTrackMouse loop, which otherwise
                // swallows WM_MOUSEMOVE messages whenever the ListBox already has keyboard focus.
                if (m.Msg == WmLButtonDown)
                {
                    var pt = DecodePoint(m.LParam);
                    if (CanFocus && !Focused) Focus();
                    SelectHitRow(pt);
                    leftButtonDown = true;
                    Capture = true;
                    OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, pt.X, pt.Y, 0));
                    return;
                }
                if (m.Msg == WmLButtonDblClk)
                {
                    var pt = DecodePoint(m.LParam);
                    if (CanFocus && !Focused) Focus();
                    if (IndexFromPoint(pt) < 0)
                    {
                        leftButtonDown = false;
                        OnMouseDoubleClick(new MouseEventArgs(MouseButtons.Left, 2, pt.X, pt.Y, 0));
                        return;
                    }
                    SelectHitRow(pt);
                    leftButtonDown = true;
                    Capture = true;
                    OnMouseDown(new MouseEventArgs(MouseButtons.Left, 1, pt.X, pt.Y, 0));
                    return;
                }
                if (m.Msg == WmMouseMove && leftButtonDown)
                {
                    if ((m.WParam.ToInt64() & 1) != 0 || (Control.MouseButtons & MouseButtons.Left) != 0)
                    {
                        var pt = DecodePoint(m.LParam);
                        OnMouseMove(new MouseEventArgs(MouseButtons.Left, 0, pt.X, pt.Y, 0));
                        return;
                    }
                    leftButtonDown = false;
                }
                if (m.Msg == WmLButtonUp)
                {
                    var pt = DecodePoint(m.LParam);
                    var args = new MouseEventArgs(MouseButtons.Left, 1, pt.X, pt.Y, 0);
                    leftButtonDown = false;
                    HandlingLeftUp = true;
                    try
                    {
                        if (Capture) Capture = false;
                        if (ClientRectangle.Contains(pt)) OnMouseClick(args);
                        OnMouseUp(args);
                    }
                    finally { HandlingLeftUp = false; }
                    return;
                }
                base.WndProc(ref m);
            }
        }

        private static readonly System.Reflection.PropertyInfo DoubleBufferedProperty =
            typeof(Control).GetProperty("DoubleBuffered",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);

        private static void EnableContainerDoubleBuffer(params Control[] controls)
        {
            if (DoubleBufferedProperty == null || controls == null) return;
            for (var i = 0; i < controls.Length; i++)
            {
                if (controls[i] == null) continue;
                try { DoubleBufferedProperty.SetValue(controls[i], true, null); }
                catch { }
            }
        }

        public WorkspacePane()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Font = DialogLayout.UiFont;
            tree.ImageList = icons;
            tree.ItemHeight = Math.Max(Font.Height + 4, icons.ImageSize.Height + 4);
            outside.ItemHeight = Math.Max(26, Font.Height + 10);
            outside.DrawItem += DrawExternal;
            PaneTheme.ConfigureScrollbars(tree, () => theme);
            PaneTheme.ConfigureScrollbars(outside, () => theme);
            foreach (var button in new[] { choose, refresh, newDoc, add, clearRecent, projectAction })
            {
                button.Padding = new Padding(6, 0, 6, 0);
                PaneTheme.ConfigureButton(button, false, () => theme);
            }
            copyPath.Padding = new Padding(0);
            PaneTheme.ConfigureButton(copyPath, false, () => theme);
            locateActive.Padding = new Padding(0);
            PaneTheme.ConfigureButton(locateActive, false, () => theme);
            locateActive.Paint += PaintLocateActiveButton;
            pathFrame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), Margin = new Padding(0) };
            var pathInset = new Panel { Dock = DockStyle.Fill };
            pathInset.Controls.Add(pathBox);
            pathFrame.Controls.Add(pathInset);
            pathFrame.Tag = pathInset;
            FontChanged += (sender, args) => ApplyFontMetrics();

            pathBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pathBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            pathBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pathBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            pathBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            pathBar.Controls.Add(pathCaption, 0, 0);
            pathBar.Controls.Add(pathFrame, 1, 0);
            pathBar.Controls.Add(locateActive, 2, 0);
            pathBar.Controls.Add(copyPath, 3, 0);

            projectBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            projectBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            projectBar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            projectBar.Controls.Add(projectStatus, 0, 0);
            projectBar.Controls.Add(projectAction, 1, 0);

            treeFrame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), Margin = new Padding(0, 2, 0, 2) };
            treeFrame.Controls.Add(tree);
            outsideFrame = new Panel { Dock = DockStyle.Fill, Padding = new Padding(1), Margin = new Padding(0, 2, 0, 2) };
            outsideFrame.Controls.Add(outside);

            filesSection = new TableLayoutPanel
            {
                Name = "workspaceFilesSection",
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 4,
                Margin = new Padding(0)
            };
            filesSection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            filesSection.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            filesSection.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            filesSection.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            filesSection.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            filesSection.Controls.Add(Toolbar(UiText.WorkspaceFiles, true, choose, refresh), 0, 0);
            filesSection.Controls.Add(pathBar, 0, 1);
            filesSection.Controls.Add(projectBar, 0, 2);
            filesSection.Controls.Add(treeFrame, 0, 3);

            tabsSection = new TableLayoutPanel
            {
                Name = "workspaceTabsSection",
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                Margin = new Padding(0)
            };
            tabsSection.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            tabsSection.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            tabsSection.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            tabsSection.Controls.Add(Toolbar(UiText.WorkspaceTabs, false, newDoc, add, clearRecent), 0, 0);
            tabsSection.Controls.Add(outsideFrame, 0, 1);

            sectionSplit = new SplitContainer
            {
                Name = "workspaceSectionSplit",
                Dock = DockStyle.Fill,
                Orientation = Orientation.Horizontal,
                SplitterWidth = 6,
                BorderStyle = BorderStyle.None
            };
            sectionSplit.Paint += PaintSectionSplitter;
            sectionSplit.Resize += (sender, args) => AdjustSectionSplitter();
            sectionSplit.MouseDown += (sender, args) => { splitterDragging = true; };
            sectionSplit.MouseUp += (sender, args) =>
            {
                if (splitterDragging)
                {
                    splitterDragging = false;
                    PersistCurrentSplitterRatio();
                }
            };
            sectionSplit.SplitterMoved += (sender, args) =>
            {
                if (splitterDragging && !adjustingSplitter) UpdateSplitterRatioFromDistance();
            };

            var rootLayout = new Panel { Dock = DockStyle.Fill, Padding = new Padding(9) };
            rootLayout.Controls.Add(sectionSplit);
            rootLayout.Controls.Add(status);
            Controls.Add(rootLayout);
            ApplyFontMetrics();
            EnableContainerDoubleBuffer(rootLayout, sectionSplit, sectionSplit.Panel1, sectionSplit.Panel2,
                filesSection, tabsSection, pathBar, projectBar, pathFrame, pathInset, treeFrame, outsideFrame,
                filesToolbarRow, tabsToolbarRow);

            ApplyLayoutFromSettings(false);

            pathBox.AccessibleName = UiText.WorkspacePathName;
            locateActive.AccessibleName = UiText.WorkspaceLocateActiveTip;
            tips.SetToolTip(locateActive, UiText.WorkspaceLocateActiveTip);
            copyPath.AccessibleName = UiText.WorkspaceCopyPathName;
            tips.SetToolTip(copyPath, UiText.WorkspaceCopyFullPathTip);
            newDoc.AccessibleName = UiText.WorkspaceNewDocTip;
            tips.SetToolTip(newDoc, UiText.WorkspaceNewDocTip);
            tree.AccessibleName = UiText.WorkspaceTreeName;
            outside.AccessibleName = UiText.WorkspaceTabs;
            outside.AccessibleDescription = UiText.WorkspaceTabsDescription;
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
            tree.KeyDown += HandleTreeKeyDown;
            outside.MouseDown += RememberContextTab;
            outside.MouseClick += ClickExternal;
            outside.MouseUp += ReleaseExternal;
            outside.MouseDoubleClick += DoubleClickExternal;
            outside.MouseMove += HoverExternal;
            outside.MouseCaptureChanged += (sender, args) => { if (!outside.HandlingLeftUp && !outside.Capture && dragTab != null) ClearTabDrag(); };
            outside.KeyDown += (sender, args) => {
                var selected = outside.SelectedItem as WorkspaceTab;
                if (selected == null || selected.IsSection) return;
                if (args.KeyCode == Keys.Enter) OpenExternal(selected);
                else if (args.KeyCode == Keys.F2 && selected.CanClose && !selected.IsLocked && host != null && host.RenameFile != null)
                {
                    host.RenameFile(selected.Path);
                    RefreshExternal();
                }
                else if (args.KeyCode == Keys.Delete && selected.CanClose)
                {
                    if (selected.IsLocked) status.Text = UiText.WorkspaceLockedTip;
                    else CloseExternal(selected);
                }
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
                using (var picker = new FolderBrowserDialog { Description = UiText.WorkspaceBrowseFolder, ShowNewFolderButton = false, SelectedPath = root ?? "" })
                    if (picker.ShowDialog(this) == DialogResult.OK && host != null && host.SelectFolder != null) host.SelectFolder(picker.SelectedPath);
            };
            refresh.Click += (sender, args) => { if (host != null && host.RefreshTree != null) host.RefreshTree(); else ReloadTreeInPlace(); };
            locateActive.Click += (sender, args) => HandleLocateActiveClick();
            copyPath.Click += (sender, args) => CopyCurrentPath();
            newDoc.Click += (sender, args) => { if (host != null && host.NewDocument != null) host.NewDocument(); };
            add.Click += (sender, args) => { if (host != null && host.PickDocument != null) host.PickDocument(); };
            clearRecent.Click += (sender, args) => { if (host != null && host.ClearHistory != null) { host.ClearHistory(); RefreshExternal(); } };
            projectAction.Click += (sender, args) => {
                if (host != null && host.OpenProject != null && currentProject != null)
                    host.OpenProject(currentProject.Root, true);
            };
            status.TextChanged += (sender, args) => tips.SetToolTip(status, String.IsNullOrEmpty(status.Text) ? null : status.Text);
            timer.Tick += (sender, args) => { if (dragTab != null || UiThread.IsModalDialogOpen()) return; RefreshTheme(); RefreshExternal(); };
            watchDebounce.Tick += (sender, args) => {
                watchDebounce.Stop();
                if (!IsDisposed && Visible && !String.IsNullOrEmpty(root)) ReloadTreeInPlace();
            };
            locateFlashTimer.Tick += OnLocateFlashTick;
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

        private void ApplyFontMetrics()
        {
            tree.ItemHeight = Math.Max(Font.Height + 4, icons.ImageSize.Height + 4);
            outside.ItemHeight = Math.Max(26, Font.Height + 10);
            if (badgeFont != null) badgeFont.Dispose();
            badgeFont = new Font(Font.FontFamily, Math.Max(7.5f, Font.SizeInPoints - 1.2f), FontStyle.Regular, GraphicsUnit.Point);
            var buttonHeight = Font.Height + 10;
            foreach (var button in new[] { choose, refresh, newDoc, add, clearRecent, projectAction })
                button.MinimumSize = new Size(0, buttonHeight);
            var pathRowHeight = Math.Max(buttonHeight + 1, pathBox.PreferredHeight + 6);
            var copyWidth = TextRenderer.MeasureText(copyPath.Text, Font).Width + 18;
            copyPath.AutoSize = false;
            copyPath.MinimumSize = new Size(copyWidth, pathRowHeight);
            copyPath.MaximumSize = new Size(copyWidth, pathRowHeight);
            copyPath.Size = new Size(copyWidth, pathRowHeight);
            locateActive.MinimumSize = new Size(pathRowHeight, pathRowHeight);
            locateActive.MaximumSize = new Size(pathRowHeight, pathRowHeight);
            locateActive.Size = new Size(pathRowHeight, pathRowHeight);
            status.Height = Font.Height + 6;
            if (pathFrame != null)
            {
                pathFrame.MinimumSize = new Size(0, pathRowHeight);
                pathFrame.MaximumSize = new Size(0, pathRowHeight);
                pathFrame.Height = pathRowHeight;
                var pathInset = pathFrame.Tag as Panel;
                if (pathInset != null)
                {
                    var insetTop = Math.Max(1, (pathRowHeight - 2 - pathBox.PreferredHeight) / 2);
                    pathInset.Padding = new Padding(5, insetTop, 5, 0);
                }
            }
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
            foreach (var button in new[] { choose, refresh, locateActive, copyPath, newDoc, add, clearRecent, projectAction })
                PaneTheme.ApplyButtonColors(button, theme, false);
            locateActive.Invalidate();
            if (sectionSplit != null)
            {
                sectionSplit.BackColor = theme.Canvas;
                sectionSplit.Panel1.BackColor = theme.Canvas;
                sectionSplit.Panel2.BackColor = theme.Canvas;
                sectionSplit.Invalidate();
            }
            if (currentProject != null && currentProject.View != null)
                projectStatus.ForeColor = theme.ToneInk(currentProject.View.Tone);
            PaneTheme.ApplyMenuTheme(tabOptions, theme);
            PaneTheme.ApplyMenuTheme(treeOptions, theme);
            PaneTheme.ApplyToolTipTheme(tips, () => theme);
            ApplyTreeTheme(tree.Nodes);
            ApplyLocateFlashFrame();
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
                else node.ForeColor = EntryColor(entry);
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

        internal string SectionOrder { get { return workspaceOrder; } }
        internal int FilesSplitPercent { get { return workspaceSplit; } }
        internal bool TabsHidden { get { return tabsHidden; } }

        internal void ApplyLayoutFromSettings(bool force = true)
        {
            string nextOrder;
            int nextSplit;
            bool nextHideTabs;
            SharedSettings.ReadWorkspaceLayout(out nextOrder, out nextSplit, out nextHideTabs);
            var modeChanged = nextHideTabs != tabsHidden;
            var changed = force || nextOrder != workspaceOrder || nextSplit != workspaceSplit || modeChanged ||
                sectionSplit.Panel1.Controls.Count == 0;
            workspaceOrder = nextOrder;
            workspaceSplit = nextSplit;
            tabsHidden = nextHideTabs;
            if (!changed) return;
            if (modeChanged && host != null && host.ReadTabs != null)
                RefreshExternal();
            MountSections();
        }

        internal void SwapSections()
        {
            if (tabsHidden) return;
            workspaceOrder = workspaceOrder == "tabs-first" ? "files-first" : "tabs-first";
            MountSections();
            SharedSettings.SavePaneLayout(workspaceOrder: workspaceOrder);
        }

        internal void SetFilesSplitPercent(int percent, bool persist = true)
        {
            workspaceSplit = AppSettings.ClampPaneSplit(percent, AppSettings.DefaultWorkspaceSplit);
            AdjustSectionSplitter();
            if (persist) SharedSettings.SavePaneLayout(workspaceSplit: workspaceSplit);
        }

        private void MountSections()
        {
            if (sectionSplit == null) return;
            sectionSplit.SuspendLayout();
            try
            {
                var first = workspaceOrder == "tabs-first" ? (Control)tabsSection : filesSection;
                var second = workspaceOrder == "tabs-first" ? (Control)filesSection : tabsSection;
                if (sectionSplit.Panel1.Controls.Count != 1 || !ReferenceEquals(sectionSplit.Panel1.Controls[0], first) ||
                    sectionSplit.Panel2.Controls.Count != 1 || !ReferenceEquals(sectionSplit.Panel2.Controls[0], second))
                {
                    sectionSplit.Panel1.Controls.Clear();
                    sectionSplit.Panel2.Controls.Clear();
                    sectionSplit.Panel1.Controls.Add(first);
                    sectionSplit.Panel2.Controls.Add(second);
                }
                if (tabsSectionLabel != null)
                    tabsSectionLabel.Text = tabsHidden ? UiText.WorkspaceRecent : UiText.WorkspaceTabs;
                newDoc.Visible = !tabsHidden;
                add.Visible = !tabsHidden;
                clearRecent.Visible = tabsHidden && hasRecentClosedItems && host != null && host.ClearHistory != null;
                outside.AccessibleName = tabsHidden ? UiText.WorkspaceRecent : UiText.WorkspaceTabs;
                foreach (var label in sectionLabels)
                    label.Cursor = tabsHidden ? Cursors.Default : Cursors.SizeNS;
                var collapseBottom = tabsHidden && !hasRecentClosedItems;
                if (collapseBottom)
                {
                    if (workspaceOrder == "tabs-first")
                    {
                        sectionSplit.Panel2Collapsed = false;
                        sectionSplit.Panel1Collapsed = true;
                    }
                    else
                    {
                        sectionSplit.Panel1Collapsed = false;
                        sectionSplit.Panel2Collapsed = true;
                    }
                }
                else
                {
                    sectionSplit.Panel1Collapsed = false;
                    sectionSplit.Panel2Collapsed = false;
                }
            }
            finally { sectionSplit.ResumeLayout(true); }
            AdjustSectionSplitter();
        }

        private void AdjustSectionSplitter()
        {
            if (sectionSplit == null || sectionSplit.Panel1Collapsed || sectionSplit.Panel2Collapsed) return;
            var total = sectionSplit.Height;
            var usable = total - sectionSplit.SplitterWidth;
            if (usable <= 40) return;
            var minSize = Math.Min(72, Math.Max(28, usable * AppSettings.MinSplit / 100));
            var topPct = workspaceOrder == "tabs-first" ? (100 - workspaceSplit) : workspaceSplit;
            var desired = usable * topPct / 100;
            var clamped = Math.Max(minSize, Math.Min(usable - minSize, desired));
            adjustingSplitter = true;
            try
            {
                sectionSplit.Panel1MinSize = 0;
                sectionSplit.Panel2MinSize = 0;
                sectionSplit.SplitterDistance = clamped;
                sectionSplit.Panel1MinSize = minSize;
                sectionSplit.Panel2MinSize = minSize;
            }
            catch (InvalidOperationException) { }
            catch (ArgumentOutOfRangeException) { }
            finally { adjustingSplitter = false; }
        }

        private void UpdateSplitterRatioFromDistance()
        {
            if (sectionSplit == null || sectionSplit.Panel1Collapsed || sectionSplit.Panel2Collapsed) return;
            var usable = sectionSplit.Height - sectionSplit.SplitterWidth;
            if (usable <= 40) return;
            var topPct = (int)Math.Round(sectionSplit.SplitterDistance * 100.0 / usable);
            var filesPct = workspaceOrder == "tabs-first" ? (100 - topPct) : topPct;
            workspaceSplit = AppSettings.ClampPaneSplit(filesPct, AppSettings.DefaultWorkspaceSplit);
        }

        private void PersistCurrentSplitterRatio()
        {
            UpdateSplitterRatioFromDistance();
            SharedSettings.SavePaneLayout(workspaceSplit: workspaceSplit);
        }

        private static void DrawSixDotGrip(Graphics g, int left, int centerY, Color color)
        {
            var saved = g.Save();
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(color))
            {
                for (var row = -1; row <= 1; row++)
                {
                    var y = centerY + row * 4 - 1;
                    g.FillEllipse(brush, left, y, 2.1f, 2.1f);
                    g.FillEllipse(brush, left + 3.6f, y, 2.1f, 2.1f);
                }
            }
            g.Restore(saved);
        }

        private void PaintSectionSplitter(object sender, PaintEventArgs args)
        {
            if (sectionSplit.Panel1Collapsed || sectionSplit.Panel2Collapsed) return;
            var rect = sectionSplit.SplitterRectangle;
            if (rect.Width <= 0 || rect.Height <= 0) return;
            var y = rect.Y + rect.Height / 2;
            if (headerDragDropHint)
            {
                using (var accentPen = new Pen(theme.Accent, 2f))
                    args.Graphics.DrawLine(accentPen, rect.X + 2, y, Math.Max(rect.X + 2, rect.Right - 2), y);
                return;
            }
            var gripWidth = Math.Min(32, Math.Max(16, rect.Width / 6));
            var x = rect.X + (rect.Width - gripWidth) / 2;
            using (var pen = new Pen(theme.Border, 1.4f))
                args.Graphics.DrawLine(pen, x, y, x + gripWidth, y);
        }

        private void SetHeaderHover(bool isFilesSection, bool hovered)
        {
            if (isFilesSection)
            {
                if (hoverFilesHeader == hovered) return;
                hoverFilesHeader = hovered;
            }
            else
            {
                if (hoverTabsHeader == hovered) return;
                hoverTabsHeader = hovered;
            }
            foreach (var lbl in sectionLabels) lbl.Invalidate();
        }

        private void SetHeaderDropHint(bool active)
        {
            if (headerDragDropHint == active) return;
            headerDragDropHint = active;
            if (sectionSplit != null) sectionSplit.Invalidate();
            if (filesToolbarRow != null) filesToolbarRow.Invalidate();
            if (tabsToolbarRow != null) tabsToolbarRow.Invalidate();
            foreach (var lbl in sectionLabels) lbl.Invalidate();
        }

        private void AttachHeaderDrag(Control surface, bool isFilesSection, Cursor restingCursor)
        {
            surface.MouseEnter += (sender, args) =>
            {
                if (!tabsHidden) SetHeaderHover(isFilesSection, true);
            };
            surface.MouseLeave += (sender, args) =>
            {
                if (!draggingSectionHeader) SetHeaderHover(isFilesSection, false);
            };
            surface.MouseDown += (sender, args) =>
            {
                if (args.Button != MouseButtons.Left || tabsHidden) return;
                draggingSectionHeader = true;
                draggedSectionIsFiles = isFilesSection;
                headerDragStartScreen = Control.MousePosition;
            };
            surface.MouseMove += (sender, args) =>
            {
                if (!draggingSectionHeader || tabsHidden) return;
                if ((Control.MouseButtons & MouseButtons.Left) == 0)
                {
                    draggingSectionHeader = false;
                    SetHeaderDropHint(false);
                    var restore = tabsHidden ? Cursors.Default : restingCursor;
                    if (surface.Cursor != restore) surface.Cursor = restore;
                    return;
                }
                var deltaY = Control.MousePosition.Y - headerDragStartScreen.Y;
                var isTop = (draggedSectionIsFiles && workspaceOrder == "files-first") ||
                            (!draggedSectionIsFiles && workspaceOrder == "tabs-first");
                var movingTowardTarget = (isTop && deltaY >= 4) || (!isTop && deltaY <= -4);
                SetHeaderDropHint(movingTowardTarget);
                if (Math.Abs(deltaY) >= 5 && surface.Cursor != Cursors.SizeNS)
                    surface.Cursor = Cursors.SizeNS;
                if ((isTop && deltaY >= 18) || (!isTop && deltaY <= -18))
                {
                    headerDragStartScreen = Control.MousePosition;
                    SetHeaderDropHint(false);
                    SwapSections();
                    try { surface.Capture = true; } catch { }
                }
            };
            Action cancelHeaderDrag = () =>
            {
                if (!draggingSectionHeader) return;
                draggingSectionHeader = false;
                SetHeaderDropHint(false);
                var restore = tabsHidden ? Cursors.Default : restingCursor;
                if (surface.Cursor != restore) surface.Cursor = restore;
            };
            surface.MouseUp += (sender, args) => cancelHeaderDrag();
            surface.MouseCaptureChanged += (sender, args) => { if (!surface.Capture) cancelHeaderDrag(); };
        }

        private Control Toolbar(string label, bool isFilesSection, params Control[] actions)
        {
            var row = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = true, Margin = new Padding(0, 2, 0, 2) };
            var heading = new Label
            {
                Text = label,
                AutoSize = true,
                ForeColor = theme.Ink,
                Padding = new Padding(0, 0, 10, 0),
                Margin = new Padding(0, 6, 2, 0),
                Cursor = Cursors.SizeNS
            };
            if (!isFilesSection) tabsSectionLabel = heading;
            heading.Paint += (sender, args) =>
            {
                if (tabsHidden) return;
                var activeDrag = draggingSectionHeader && draggedSectionIsFiles == isFilesSection;
                var hovered = isFilesSection ? hoverFilesHeader : hoverTabsHeader;
                if (!hovered && !activeDrag) return;
                DrawSixDotGrip(args.Graphics, Math.Max(0, heading.Width - 8), heading.Height / 2,
                    activeDrag ? theme.Accent : theme.MutedInk);
            };
            row.Paint += (sender, args) =>
            {
                if (!headerDragDropHint || tabsHidden) return;
                var targetIsThis = draggedSectionIsFiles != isFilesSection;
                if (!targetIsThis) return;
                var thisIsTop = (isFilesSection && workspaceOrder == "files-first") ||
                                (!isFilesSection && workspaceOrder == "tabs-first");
                var y = thisIsTop ? 1 : Math.Max(0, row.Height - 2);
                using (var accentPen = new Pen(theme.Accent, 2f))
                    args.Graphics.DrawLine(accentPen, 0, y, row.Width, y);
            };
            if (isFilesSection) filesToolbarRow = row;
            else tabsToolbarRow = row;
            tips.SetToolTip(heading, UiText.PaneSwapSectionsTip);
            tips.SetToolTip(row, UiText.PaneSwapSectionsTip);
            sectionLabels.Add(heading);
            AttachHeaderDrag(row, isFilesSection, Cursors.Default);
            AttachHeaderDrag(heading, isFilesSection, Cursors.SizeNS);
            row.Controls.Add(heading);
            row.Controls.AddRange(actions);
            return row;
        }

        internal void Configure(string path, HashSet<string> expanded, Dictionary<string, WorkspaceListing> entries,
            WorkspaceHost callbacks, string incomingDocument)
        {
            RefreshTheme();
            ApplyLayoutFromSettings(false);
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
            var reader = host == null ? null : host.ReadFolder;
            if (tree.Nodes.Count == 0 || reader == null)
            {
                folderEntries.Clear();
                LoadRoot();
                return;
            }
            var generation = ++refreshGeneration;
            var targetRoot = root;
            var cache = folderEntries;
            var pathsToRefresh = new List<string>();
            CollectExpandedFolderPaths(tree.Nodes[0], pathsToRefresh);
            if (pathsToRefresh.Count == 0) pathsToRefresh.Add(targetRoot);

            Task.Run(() =>
            {
                var results = new Dictionary<string, WorkspaceListing>(StringComparer.OrdinalIgnoreCase);
                for (var i = 0; i < pathsToRefresh.Count; i++)
                {
                    var folder = pathsToRefresh[i];
                    try { results[folder] = reader(folder); }
                    catch (Exception) { }
                }
                PostToUi(() =>
                {
                    if (IsDisposed || generation != refreshGeneration ||
                        !ReferenceEquals(cache, folderEntries) ||
                        !String.Equals(root, targetRoot, StringComparison.OrdinalIgnoreCase) ||
                        tree.Nodes.Count == 0)
                        return;
                    ApplySilentTreeRefresh(tree.Nodes[0], cache, results);
                });
            });
        }

        private static void CollectExpandedFolderPaths(TreeNode node, List<string> paths)
        {
            if (node == null) return;
            var entry = node.Tag as WorkspaceEntry;
            if (entry == null || !entry.Directory || entry.ParentLink) return;
            if (node.Parent == null || (node.IsExpanded && !Pending(node)))
            {
                paths.Add(entry.Path);
                foreach (TreeNode child in node.Nodes)
                    CollectExpandedFolderPaths(child, paths);
            }
        }

        private static bool ListingsEqual(WorkspaceListing left, WorkspaceListing right)
        {
            if (left == null || right == null) return left == null && right == null;
            if (left.Truncated != right.Truncated || left.Limit != right.Limit) return false;
            var lp = left.Project;
            var rp = right.Project;
            if ((lp == null) != (rp == null)) return false;
            if (lp != null && rp != null)
            {
                if (!String.Equals(lp.Root, rp.Root, StringComparison.OrdinalIgnoreCase)) return false;
                var lv = lp.View;
                var rv = rp.View;
                if ((lv == null) != (rv == null)) return false;
                if (lv != null && rv != null && (lv.Label != rv.Label || lv.Tone != rv.Tone || lv.Tooltip != rv.Tooltip))
                    return false;
            }
            var le = left.Entries ?? new WorkspaceEntry[0];
            var re = right.Entries ?? new WorkspaceEntry[0];
            if (le.Length != re.Length) return false;
            for (var i = 0; i < le.Length; i++)
            {
                var a = le[i];
                var b = re[i];
                if (a.Directory != b.Directory || a.Name != b.Name ||
                    !String.Equals(a.Path, b.Path, StringComparison.OrdinalIgnoreCase) ||
                    a.Badge != b.Badge || a.Tone != b.Tone || a.Tooltip != b.Tooltip)
                    return false;
            }
            return true;
        }

        private void ApplySilentTreeRefresh(TreeNode rootNode, Dictionary<string, WorkspaceListing> cache,
            Dictionary<string, WorkspaceListing> fetched)
        {
            var nodesToPatch = new List<KeyValuePair<TreeNode, WorkspaceListing>>();
            GatherChangedFolders(rootNode, cache, fetched, nodesToPatch);
            if (nodesToPatch.Count == 0) return;

            var topNode = tree.TopNode;
            var topPath = (topNode != null && topNode.Tag is WorkspaceEntry) ? ((WorkspaceEntry)topNode.Tag).Path : null;
            var selNode = tree.SelectedNode;
            var selPath = (selNode != null && selNode.Tag is WorkspaceEntry) ? ((WorkspaceEntry)selNode.Tag).Path : null;
            var flashPath = locateFlashNode != null ? locateFlashPath : null;

            tree.BeginUpdate();
            try
            {
                for (var i = 0; i < nodesToPatch.Count; i++)
                {
                    var node = nodesToPatch[i].Key;
                    var listing = nodesToPatch[i].Value;
                    var entry = (WorkspaceEntry)node.Tag;
                    cache[entry.Path] = listing;
                    if (node.Parent == null) UpdateProjectBar(listing.Project);
                    PatchChildrenInPlace(node, entry, listing);
                }
                if (!String.IsNullOrEmpty(selPath))
                {
                    var restoredSel = FindNodeByPath(rootNode, selPath);
                    if (restoredSel != null) tree.SelectedNode = restoredSel;
                }
                if (!String.IsNullOrEmpty(topPath))
                {
                    var restoredTop = FindNodeByPath(rootNode, topPath);
                    if (restoredTop != null) tree.TopNode = restoredTop;
                }
                if (!String.IsNullOrEmpty(flashPath))
                {
                    locateFlashNode = FindNodeByPath(rootNode, flashPath);
                    tree.FlashItemHandle = locateFlashNode != null && locateFlashNode.IsVisible ? locateFlashNode.Handle : IntPtr.Zero;
                }
            }
            finally { tree.EndUpdate(); }
            TryCompletePendingReveal();
        }

        private static void GatherChangedFolders(TreeNode node, Dictionary<string, WorkspaceListing> cache,
            Dictionary<string, WorkspaceListing> fetched, List<KeyValuePair<TreeNode, WorkspaceListing>> changed)
        {
            var entry = node.Tag as WorkspaceEntry;
            if (entry == null || !entry.Directory || entry.ParentLink) return;
            WorkspaceListing next;
            if (fetched.TryGetValue(entry.Path, out next))
            {
                WorkspaceListing prev;
                if (!cache.TryGetValue(entry.Path, out prev) || !ListingsEqual(prev, next))
                    changed.Add(new KeyValuePair<TreeNode, WorkspaceListing>(node, next));
            }
            foreach (TreeNode child in node.Nodes)
                GatherChangedFolders(child, cache, fetched, changed);
        }

        private void PatchChildrenInPlace(TreeNode node, WorkspaceEntry entry, WorkspaceListing listing)
        {
            var parentPath = node.Parent == null ? ParentFolder(entry.Path) : null;
            var existingByPath = new Dictionary<string, TreeNode>(StringComparer.OrdinalIgnoreCase);
            foreach (TreeNode child in node.Nodes)
            {
                var ce = child.Tag as WorkspaceEntry;
                if (ce != null && !ce.ParentLink && !String.IsNullOrEmpty(ce.Path) && !existingByPath.ContainsKey(ce.Path))
                    existingByPath[ce.Path] = child;
            }

            var desired = new List<TreeNode>();
            if (!String.IsNullOrEmpty(parentPath))
            {
                TreeNode existingParent = null;
                foreach (TreeNode child in node.Nodes)
                {
                    var ce = child.Tag as WorkspaceEntry;
                    if (ce != null && ce.ParentLink) { existingParent = child; break; }
                }
                desired.Add(existingParent ?? ParentNode(parentPath));
            }
            var entries = listing.Entries ?? new WorkspaceEntry[0];
            for (var i = 0; i < entries.Length; i++)
            {
                var item = entries[i];
                TreeNode reused;
                if (existingByPath.TryGetValue(item.Path, out reused))
                {
                    var oldEntry = reused.Tag as WorkspaceEntry;
                    if (oldEntry == null || oldEntry.Directory == item.Directory)
                    {
                        reused.Tag = item;
                        var text = String.IsNullOrEmpty(item.Badge) ? item.Name : item.Name + "  " + item.Badge;
                        if (reused.Text != text) reused.Text = text;
                        var tip = item.Tooltip ?? "";
                        if (reused.ToolTipText != tip) reused.ToolTipText = tip;
                        var desiredColor = EntryColor(item);
                        if (reused.ForeColor != desiredColor) reused.ForeColor = desiredColor;
                        desired.Add(reused);
                        continue;
                    }
                }
                desired.Add(item.Directory ? FolderNode(item.Name, item.Path) : EntryNode(item));
            }
            if (listing.Truncated)
            {
                var limit = listing.Limit > 0 ? listing.Limit : entries.Length;
                desired.Add(new TreeNode(UiText.Format(UiText.WorkspaceTruncated, limit))
                {
                    Tag = false,
                    ForeColor = theme.MutedInk,
                    ImageKey = WorkspaceIcons.Other,
                    SelectedImageKey = WorkspaceIcons.Other
                });
            }

            var keepSet = new HashSet<TreeNode>(desired);
            for (var i = node.Nodes.Count - 1; i >= 0; i--)
                if (!keepSet.Contains(node.Nodes[i])) node.Nodes.RemoveAt(i);
            for (var i = 0; i < desired.Count; i++)
            {
                var target = desired[i];
                if (target.Parent != node) node.Nodes.Insert(i, target);
                else if (node.Nodes[i] != target)
                {
                    node.Nodes.Remove(target);
                    node.Nodes.Insert(i, target);
                }
            }
        }

        private static TreeNode FindNodeByPath(TreeNode rootNode, string targetPath)
        {
            if (rootNode == null || String.IsNullOrEmpty(targetPath)) return null;
            var entry = rootNode.Tag as WorkspaceEntry;
            if (entry != null && !entry.ParentLink && String.Equals(entry.Path, targetPath, StringComparison.OrdinalIgnoreCase))
                return rootNode;
            foreach (TreeNode child in rootNode.Nodes)
            {
                var found = FindNodeByPath(child, targetPath);
                if (found != null) return found;
            }
            return null;
        }

        internal double CurrentLocateFlashAlpha()
        {
            if (locateFlashNode == null || !locateFlashClock.IsRunning) return 0;
            var elapsed = locateFlashClock.ElapsedMilliseconds;
            if (elapsed >= LocateFlashTotalMs) return 0;
            if (elapsed <= LocateFlashHoldMs) return 1.0;
            var t = (double)(elapsed - LocateFlashHoldMs) / LocateFlashFadeMs;
            var remain = Math.Max(0.0, 1.0 - t);
            return remain * remain;
        }

        internal string CurrentLocateFlashPath { get { return locateFlashNode == null ? null : locateFlashPath; } }

        private static Color BlendColor(Color from, Color to, double amount)
        {
            var t = Math.Max(0.0, Math.Min(1.0, amount));
            var r = (int)Math.Round(to.R + (from.R - to.R) * t);
            var g = (int)Math.Round(to.G + (from.G - to.G) * t);
            var b = (int)Math.Round(to.B + (from.B - to.B) * t);
            return Color.FromArgb(r, g, b);
        }

        private void StartLocateFlash(TreeNode node, string path)
        {
            if (node == null || node.TreeView != tree || IsDisposed) return;
            InvalidateFlashRow();
            locateFlashNode = node;
            locateFlashPath = path;
            locateFlashClock.Restart();
            ApplyLocateFlashFrame();
            if (!locateFlashTimer.Enabled) locateFlashTimer.Start();
        }

        private void StopLocateFlash()
        {
            locateFlashTimer.Stop();
            locateFlashClock.Stop();
            var prev = locateFlashNode;
            locateFlashNode = null;
            locateFlashPath = null;
            tree.FlashItemHandle = IntPtr.Zero;
            tree.FlashBackColor = null;
            tree.FlashForeColor = null;
            InvalidateNodeRow(prev);
        }

        private void ApplyLocateFlashFrame()
        {
            if (locateFlashNode == null || locateFlashNode.TreeView != tree || !tree.IsHandleCreated)
            {
                tree.FlashItemHandle = IntPtr.Zero;
                tree.FlashBackColor = null;
                tree.FlashForeColor = null;
                return;
            }
            var alpha = CurrentLocateFlashAlpha();
            if (alpha <= 0.01)
            {
                StopLocateFlash();
                return;
            }
            var peak = theme.IsDark ? Color.FromArgb(46, 118, 224) : Color.FromArgb(148, 194, 255);
            tree.FlashItemHandle = locateFlashNode.Handle;
            tree.FlashBackColor = BlendColor(peak, theme.Surface, alpha);
            tree.FlashForeColor = theme.IsDark && alpha > 0.35 ? Color.White : theme.Ink;
            InvalidateNodeRow(locateFlashNode);
        }

        private void InvalidateFlashRow()
        {
            InvalidateNodeRow(locateFlashNode);
        }

        private void InvalidateNodeRow(TreeNode node)
        {
            if (node == null || node.TreeView != tree || IsDisposed || !tree.IsHandleCreated) return;
            try
            {
                var bounds = node.Bounds;
                if (bounds.Height > 0)
                    tree.Invalidate(new Rectangle(0, bounds.Top, Math.Max(1, tree.ClientSize.Width), bounds.Height));
            }
            catch { }
        }

        private void OnLocateFlashTick(object sender, EventArgs args)
        {
            if (IsDisposed || locateFlashNode == null) { StopLocateFlash(); return; }
            ApplyLocateFlashFrame();
        }

        private void CopyCurrentPath()
        {
            CopyPath(root, UiText.WorkspacePathCopied);
        }

        private void PaintLocateActiveButton(object sender, PaintEventArgs args)
        {
            var rect = locateActive.ClientRectangle;
            if (rect.Width <= 6 || rect.Height <= 6) return;
            var cx = (rect.Width - 1) / 2f;
            var cy = (rect.Height - 1) / 2f;
            var r = Math.Max(3.5f, Math.Min(rect.Width, rect.Height) * 0.23f);
            var tickOuter = r + 2.2f;
            var tickInner = Math.Max(1.6f, r - 1.2f);
            var fg = locateActive.Enabled ? theme.Ink : theme.BtnDisabledFg;
            var saved = args.Graphics.Save();
            args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(fg, 1.35f))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                args.Graphics.DrawEllipse(pen, cx - r, cy - r, r * 2f, r * 2f);
                args.Graphics.DrawLine(pen, cx, cy - tickOuter, cx, cy - tickInner);
                args.Graphics.DrawLine(pen, cx, cy + tickInner, cx, cy + tickOuter);
                args.Graphics.DrawLine(pen, cx - tickOuter, cy, cx - tickInner, cy);
                args.Graphics.DrawLine(pen, cx + tickInner, cy, cx + tickOuter, cy);
            }
            using (var brush = new SolidBrush(fg))
                args.Graphics.FillEllipse(brush, cx - 1.35f, cy - 1.35f, 2.7f, 2.7f);
            args.Graphics.Restore(saved);
        }

        private void UpdateLocateActiveState()
        {
            var candidate = activePath;
            if (String.IsNullOrEmpty(candidate) && host != null && host.ActiveFile != null)
            {
                try { candidate = host.ActiveFile(); }
                catch (COMException) { candidate = null; }
            }
            var canLocate = host != null && WorkspaceController.IsLocatableDocumentPath(candidate);
            if (locateActive.Enabled != canLocate)
            {
                locateActive.Enabled = canLocate;
                locateActive.Invalidate();
            }
        }

        private void HandleLocateActiveClick()
        {
            if (host == null) return;
            if (host.LocateActiveDocument != null)
            {
                if (!host.LocateActiveDocument())
                    status.Text = UiText.WorkspaceLocateNoLocalDoc;
                return;
            }
            var candidate = activePath ?? (host.ActiveFile == null ? null : host.ActiveFile());
            if (!WorkspaceController.IsLocatableDocumentPath(candidate))
            {
                status.Text = UiText.WorkspaceLocateNoLocalDoc;
                return;
            }
            var raw = WorkspaceOpenDoc.UnwrapProtectedPath(candidate);
            if (String.IsNullOrEmpty(root) || !WorkspaceController.IsPathInsideFolder(raw, root))
            {
                var targetFolder = WorkspaceController.PreferredWorkspaceForDocument(raw, false);
                if (!String.IsNullOrEmpty(targetFolder) && host.SelectFolder != null)
                    host.SelectFolder(targetFolder);
            }
            RevealFileInTree(raw);
        }

        internal void RevealFileInTree(string filePath)
        {
            var target = WorkspaceOpenDoc.UnwrapProtectedPath(filePath);
            if (String.IsNullOrEmpty(target) || String.IsNullOrEmpty(root)) return;
            status.Text = "";
            if (expandedFolders != null && WorkspaceController.IsPathInsideFolder(target, root))
            {
                var trimmedRoot = root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                var dir = Path.GetDirectoryName(target);
                while (!String.IsNullOrEmpty(dir))
                {
                    var trimmedDir = dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    if (String.Equals(trimmedDir, trimmedRoot, StringComparison.OrdinalIgnoreCase) ||
                        !WorkspaceController.IsPathInsideFolder(trimmedDir, root))
                        break;
                    expandedFolders.Add(dir);
                    dir = ParentFolder(dir);
                }
            }
            pendingRevealPath = target;
            TryCompletePendingReveal();
        }

        private static bool IsLoadingPlaceholder(TreeNode node)
        {
            if (node.Nodes.Count != 1) return false;
            var tag = node.Nodes[0].Tag;
            return tag == null || (tag is bool && !(bool)tag && node.Nodes[0].Text == UiText.WorkspaceLoading);
        }

        private bool TryCompletePendingReveal()
        {
            if (String.IsNullOrEmpty(pendingRevealPath) || tree.Nodes.Count == 0) return false;
            var target = pendingRevealPath;
            var current = tree.Nodes[0];
            while (current != null)
            {
                if (!current.IsExpanded) current.Expand();
                if (IsLoadingPlaceholder(current)) return false;

                TreeNode nextFolder = null;
                foreach (TreeNode child in current.Nodes)
                {
                    var item = child.Tag as WorkspaceEntry;
                    if (item == null || item.ParentLink) continue;
                    if (String.Equals(item.Path, target, StringComparison.OrdinalIgnoreCase))
                    {
                        pendingRevealPath = null;
                        tree.SelectedNode = child;
                        child.EnsureVisible();
                        StartLocateFlash(child, target);
                        return true;
                    }
                    if (item.Directory && nextFolder == null && WorkspaceController.IsPathInsideFolder(target, item.Path))
                        nextFolder = child;
                }
                if (nextFolder == null)
                {
                    pendingRevealPath = null;
                    return false;
                }
                if (expandedFolders != null)
                {
                    var folderEntry = nextFolder.Tag as WorkspaceEntry;
                    if (folderEntry != null) expandedFolders.Add(folderEntry.Path);
                }
                current = nextFolder;
            }
            return false;
        }

        private void CopyPath(string path, string notice)
        {
            if (String.IsNullOrEmpty(path)) return;
            try
            {
                Clipboard.SetText(path);
                status.Text = notice;
            }
            catch (ExternalException error) { status.Text = UiText.Format(UiText.WorkspaceCopyFailed, error.Message); }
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
                contextTreeNode = hit.Node ?? (tree.Nodes.Count > 0 ? tree.Nodes[0] : null);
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

        private void HandleTreeKeyDown(object sender, KeyEventArgs args)
        {
            var selected = tree.SelectedNode;
            if (selected == null) return;
            if (args.KeyCode == Keys.Enter)
            {
                Activate(selected);
                args.Handled = true;
                args.SuppressKeyPress = true;
                return;
            }
            var entry = selected.Tag as WorkspaceEntry;
            if (entry == null || entry.ParentLink || selected.Parent == null) return;
            if (args.KeyCode == Keys.F2)
            {
                TriggerTreeRename(entry);
                args.Handled = true;
                args.SuppressKeyPress = true;
            }
            else if (args.KeyCode == Keys.Delete)
            {
                TriggerTreeDelete(entry);
                args.Handled = true;
                args.SuppressKeyPress = true;
            }
        }

        private void TriggerCreateDocInTree(string targetFolder)
        {
            if (host == null || host.CreateDocInFolder == null || String.IsNullOrEmpty(targetFolder)) return;
            var created = host.CreateDocInFolder(targetFolder);
            if (!String.IsNullOrEmpty(created)) RevealFileInTree(created);
        }

        private void TriggerCreateFolderInTree(string targetFolder)
        {
            if (host == null || host.CreateFolderInFolder == null || String.IsNullOrEmpty(targetFolder)) return;
            var created = host.CreateFolderInFolder(targetFolder);
            if (!String.IsNullOrEmpty(created)) RevealFileInTree(created);
        }

        private void TriggerTreeDuplicate(WorkspaceEntry item)
        {
            if (host == null || host.DuplicateTreeFile == null || item == null || item.Directory) return;
            var copied = host.DuplicateTreeFile(item.Path);
            if (!String.IsNullOrEmpty(copied))
            {
                RevealFileInTree(copied);
                status.Text = UiText.Format(UiText.WorkspaceDuplicateDone, Path.GetFileName(copied));
            }
        }

        private void TriggerTreeRename(WorkspaceEntry item)
        {
            if (host == null || host.RenameTreeItem == null || item == null || item.ParentLink) return;
            var renamed = host.RenameTreeItem(item.Path, item.Directory);
            if (!String.IsNullOrEmpty(renamed)) RevealFileInTree(renamed);
        }

        private void TriggerTreeDelete(WorkspaceEntry item)
        {
            if (host == null || host.DeleteTreeItem == null || item == null || item.ParentLink) return;
            var displayName = String.IsNullOrEmpty(item.Name) ? Path.GetFileName(item.Path) : item.Name;
            if (host.DeleteTreeItem(item.Path, item.Directory))
                status.Text = UiText.Format(UiText.WorkspaceDeletedNotice, displayName);
        }

        private void PopulateTreeMenu(object sender, System.ComponentModel.CancelEventArgs args)
        {
            treeOptions.Items.Clear();
            var node = contextTreeNode ?? tree.SelectedNode ?? (tree.Nodes.Count > 0 ? tree.Nodes[0] : null);
            contextTreeNode = null;
            var item = node == null ? null : node.Tag as WorkspaceEntry;
            if (item == null || host == null) { args.Cancel = true; return; }
            if (item.ParentLink)
            {
                treeOptions.Items.Add(UiText.WorkspaceUp, null, (s, e) => { if (host.SelectFolder != null) host.SelectFolder(item.Path); }).Name = "upFolder";
                PaneTheme.ApplyMenuTheme(treeOptions, theme);
                return;
            }
            if (item.Directory)
            {
                var isSubfolder = node.Parent != null;
                if (isSubfolder)
                {
                    treeOptions.Items.Add(UiText.WorkspaceEnter, null, (s, e) => { if (host.SelectFolder != null) host.SelectFolder(item.Path); }).Name = "enterFolder";
                    treeOptions.Items.Add(node.IsExpanded ? UiText.WorkspaceCollapse : UiText.WorkspaceExpand, null, (s, e) => { if (node.TreeView == tree) node.Toggle(); }).Name = "toggleFolder";
                    treeOptions.Items.Add(new ToolStripSeparator());
                }
                var newDocInDir = new ToolStripMenuItem(UiText.WorkspaceNewDocHere, null, (s, e) => TriggerCreateDocInTree(item.Path))
                {
                    Name = "newDocHere",
                    Enabled = host.CreateDocInFolder != null
                };
                var newFolderInDir = new ToolStripMenuItem(UiText.WorkspaceNewFolderHere, null, (s, e) => TriggerCreateFolderInTree(item.Path))
                {
                    Name = "newFolderHere",
                    Enabled = host.CreateFolderInFolder != null
                };
                treeOptions.Items.Add(newDocInDir);
                treeOptions.Items.Add(newFolderInDir);

                if (isSubfolder)
                {
                    treeOptions.Items.Add(new ToolStripSeparator());
                    var renameDirItem = new ToolStripMenuItem(UiText.WorkspaceRenameDoc, null, (s, e) => TriggerTreeRename(item))
                    {
                        Name = "renameTreeItem",
                        ShortcutKeyDisplayString = "F2",
                        Enabled = host.RenameTreeItem != null
                    };
                    var deleteDirItem = new ToolStripMenuItem(UiText.WorkspaceDeleteItem, null, (s, e) => TriggerTreeDelete(item))
                    {
                        Name = "deleteTreeItem",
                        ShortcutKeyDisplayString = "Del",
                        Enabled = host.DeleteTreeItem != null
                    };
                    treeOptions.Items.Add(renameDirItem);
                    treeOptions.Items.Add(deleteDirItem);
                }
                else
                {
                    treeOptions.Items.Add(new ToolStripSeparator());
                    treeOptions.Items.Add(UiText.CommonRefresh, null, (s, e) =>
                    {
                        if (host.RefreshTree != null) host.RefreshTree();
                        else ReloadTreeInPlace();
                    }).Name = "refreshFolder";
                }

                treeOptions.Items.Add(new ToolStripSeparator());
                if (host.RevealInExplorer != null)
                    treeOptions.Items.Add(UiText.WorkspaceRevealExplorer, null, (s, e) => host.RevealInExplorer(item.Path)).Name = "revealTreeExplorer";
                treeOptions.Items.Add(UiText.WorkspaceCopyPath, null, (s, e) => CopyPath(item.Path, UiText.WorkspaceFolderCopied)).Name = "copyTreePath";
                PaneTheme.ApplyMenuTheme(treeOptions, theme);
                return;
            }

            var parentFolder = Path.GetDirectoryName(item.Path);
            if (String.IsNullOrEmpty(parentFolder)) parentFolder = root;
            var fileName = String.IsNullOrEmpty(item.Name) ? Path.GetFileName(item.Path) : item.Name;

            var openFileItem = new ToolStripMenuItem(UiText.WorkspaceOpenFileItem, null, (s, e) => { if (host.OpenFile != null) host.OpenFile(item.Path, root); })
            {
                Name = "openTreeFile",
                ShortcutKeyDisplayString = "Enter",
                Enabled = host.OpenFile != null
            };
            treeOptions.Items.Add(openFileItem);
            treeOptions.Items.Add(new ToolStripSeparator());

            var duplicateItem = new ToolStripMenuItem(UiText.WorkspaceDuplicateFile, null, (s, e) => TriggerTreeDuplicate(item))
            {
                Name = "duplicateTreeFile",
                Enabled = host.DuplicateTreeFile != null
            };
            var renameFileItem = new ToolStripMenuItem(UiText.WorkspaceRenameDoc, null, (s, e) => TriggerTreeRename(item))
            {
                Name = "renameTreeItem",
                ShortcutKeyDisplayString = "F2",
                Enabled = host.RenameTreeItem != null
            };
            var deleteFileItem = new ToolStripMenuItem(UiText.WorkspaceDeleteItem, null, (s, e) => TriggerTreeDelete(item))
            {
                Name = "deleteTreeItem",
                ShortcutKeyDisplayString = "Del",
                Enabled = host.DeleteTreeItem != null
            };
            treeOptions.Items.Add(duplicateItem);
            treeOptions.Items.Add(renameFileItem);
            treeOptions.Items.Add(deleteFileItem);

            treeOptions.Items.Add(new ToolStripSeparator());
            var newDocNearFile = new ToolStripMenuItem(UiText.WorkspaceNewDocHere, null, (s, e) => TriggerCreateDocInTree(parentFolder))
            {
                Name = "newDocHere",
                Enabled = host.CreateDocInFolder != null && !String.IsNullOrEmpty(parentFolder)
            };
            var newFolderNearFile = new ToolStripMenuItem(UiText.WorkspaceNewFolderHere, null, (s, e) => TriggerCreateFolderInTree(parentFolder))
            {
                Name = "newFolderHere",
                Enabled = host.CreateFolderInFolder != null && !String.IsNullOrEmpty(parentFolder)
            };
            treeOptions.Items.Add(newDocNearFile);
            treeOptions.Items.Add(newFolderNearFile);

            treeOptions.Items.Add(new ToolStripSeparator());
            if (host.RevealInExplorer != null)
                treeOptions.Items.Add(UiText.WorkspaceRevealExplorer, null, (s, e) => host.RevealInExplorer(item.Path)).Name = "revealTreeExplorer";
            treeOptions.Items.Add(UiText.WorkspaceCopyPath, null, (s, e) => CopyPath(item.Path, UiText.WorkspaceFilePathCopied)).Name = "copyTreePath";
            if (!String.IsNullOrEmpty(fileName))
                treeOptions.Items.Add(UiText.WorkspaceCopyFileName, null, (s, e) => CopyPath(fileName, UiText.WorkspaceFileNameCopied)).Name = "copyTreeFileName";
            PaneTheme.ApplyMenuTheme(treeOptions, theme);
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

        private int watchGeneration;

        private void WatchFolder(string path)
        {
            if (String.Equals(watchedPath, path, StringComparison.OrdinalIgnoreCase)) return;
            watchedPath = path;
            var generation = ++watchGeneration;
            watchDebounce.Stop();
            if (watcher != null)
            {
                var old = watcher;
                watcher = null;
                Task.Run(() =>
                {
                    try { old.EnableRaisingEvents = false; } catch { }
                    try { old.Dispose(); } catch { }
                });
            }
            if (String.IsNullOrEmpty(path)) return;
            // Create and arm FileSystemWatcher off the UI thread so recursive OneDrive / network
            // directory handles never stall Word while mounting or switching the sidebar.
            Task.Run(() =>
            {
                if (!Directory.Exists(path)) return;
                FileSystemWatcher created = null;
                try
                {
                    created = new FileSystemWatcher(path)
                    {
                        IncludeSubdirectories = true,
                        NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite
                    };
                    created.Created += (sender, args) => ScheduleWatchRefresh(args.Name, WatcherChangeTypes.Created);
                    created.Deleted += (sender, args) => ScheduleWatchRefresh(args.Name, WatcherChangeTypes.Deleted);
                    created.Changed += (sender, args) => ScheduleWatchRefresh(args.Name, WatcherChangeTypes.Changed);
                    created.Renamed += (sender, args) => ScheduleWatchRefresh(args.Name, WatcherChangeTypes.Renamed);
                    created.Error += (sender, args) =>
                    {
                        AppPaths.LogError("watch workspace error: " + args.GetException());
                        ScheduleWatchRecovery();
                    };
                    created.EnableRaisingEvents = true;
                    if (IsDisposed || Disposing)
                    {
                        try { created.EnableRaisingEvents = false; } catch { }
                        created.Dispose();
                        return;
                    }
                    PostToUi(() =>
                    {
                        if (IsDisposed || Disposing || generation != watchGeneration ||
                            !String.Equals(watchedPath, path, StringComparison.OrdinalIgnoreCase))
                        {
                            try { created.EnableRaisingEvents = false; } catch { }
                            created.Dispose();
                            return;
                        }
                        if (watcher != null)
                        {
                            try { watcher.EnableRaisingEvents = false; } catch { }
                            watcher.Dispose();
                        }
                        watcher = created;
                    });
                }
                catch (Exception error)
                {
                    if (created != null)
                    {
                        try { created.EnableRaisingEvents = false; } catch { }
                        try { created.Dispose(); } catch { }
                    }
                    AppPaths.LogError("watch workspace folder: " + error);
                }
            });
        }

        private void ScheduleWatchRecovery()
        {
            try
            {
                if (!IsHandleCreated) return;
                BeginInvoke(new Action(() =>
                {
                    if (IsDisposed) return;
                    WatchFolder(root);
                    if (Visible)
                    {
                        watchDebounce.Stop();
                        watchDebounce.Start();
                    }
                }));
            }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private void ScheduleWatchRefresh(string relativeName, WatcherChangeTypes changeType)
        {
            if (String.IsNullOrEmpty(relativeName)) return;
            var fileName = Path.GetFileName(relativeName);
            if (String.IsNullOrEmpty(fileName)) return;
            if (fileName.StartsWith("~$", StringComparison.Ordinal) ||
                fileName.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase) ||
                fileName.EndsWith(".bak", StringComparison.OrdinalIgnoreCase) ||
                fileName.EndsWith(".wbk", StringComparison.OrdinalIgnoreCase) ||
                fileName.EndsWith(".asd", StringComparison.OrdinalIgnoreCase) ||
                fileName.EndsWith(".crdownload", StringComparison.OrdinalIgnoreCase) ||
                fileName.EndsWith(".part", StringComparison.OrdinalIgnoreCase)) return;
            if (fileName.StartsWith(".", StringComparison.Ordinal) &&
                !String.Equals(fileName, ".wordgit", StringComparison.OrdinalIgnoreCase)) return;
            // Ignore noisy LastWrite updates (equation editors, OneDrive sync state, logs, caches)
            // for non-document files and unexpanded subdirectories.
            if (changeType == WatcherChangeTypes.Changed &&
                !String.Equals(fileName, ".wordgit", StringComparison.OrdinalIgnoreCase) &&
                !WatchedDocExtensions.Contains(Path.GetExtension(fileName)))
                return;
            var isWordGitMarker = String.Equals(fileName, ".wordgit", StringComparison.OrdinalIgnoreCase);
            var relDir = Path.GetDirectoryName(relativeName);
            try
            {
                if (!IsHandleCreated) return;
                BeginInvoke(new Action(() =>
                {
                    if (IsDisposed || !Visible) return;
                    // Inspect WinForms state and `folderEntries` exclusively on the UI thread.
                    var currentRoot = root;
                    var cache = folderEntries;
                    if (!isWordGitMarker && !String.IsNullOrEmpty(currentRoot) && cache != null)
                    {
                        var watchedDir = String.IsNullOrEmpty(relDir) ? currentRoot : Path.Combine(currentRoot, relDir);
                        if (!String.Equals(watchedDir.TrimEnd(Path.DirectorySeparatorChar), currentRoot.TrimEnd(Path.DirectorySeparatorChar), StringComparison.OrdinalIgnoreCase) &&
                            !cache.ContainsKey(watchedDir))
                            return;
                    }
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
            if (String.IsNullOrEmpty(root) || summary == null || summary.View == null)
            {
                projectBar.Visible = false;
                return;
            }
            projectBar.Visible = true;
            projectStatus.Text = summary.View.Label;
            projectStatus.ForeColor = theme.ToneInk(summary.View.Tone);
            projectAction.Text = UiText.ProjectOverview;
            tips.SetToolTip(projectStatus, summary.View.Tooltip);
        }

        private void LoadRoot()
        {
            CancelPendingToggle();
            StopLocateFlash();
            ++refreshGeneration;
            contextTreeNode = null;
            pendingRevealPath = null;
            tree.Nodes.Clear();
            var hasRoot = !String.IsNullOrEmpty(root);
            pathBox.Text = hasRoot ? root : UiText.WorkspaceNoFolder;
            pathBox.ForeColor = hasRoot ? theme.Ink : theme.MutedInk;
            tips.SetToolTip(pathBox, hasRoot ? root : UiText.WorkspaceChooseHint);
            status.Text = "";
            refresh.Enabled = hasRoot;
            copyPath.Enabled = hasRoot;
            UpdateLocateActiveState();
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
            node.Nodes.Add(new TreeNode(UiText.WorkspaceExpandToView) { ImageKey = WorkspaceIcons.Other, SelectedImageKey = WorkspaceIcons.Other });
            return node;
        }

        private TreeNode ParentNode(string parentPath)
        {
            return new TreeNode(UiText.WorkspaceParent)
            {
                Tag = new WorkspaceEntry { Name = "..", Path = parentPath, Directory = true, ParentLink = true },
                ImageKey = WorkspaceIcons.Folder,
                SelectedImageKey = WorkspaceIcons.Folder,
                ForeColor = theme.MutedInk
            };
        }

        // Folders show their name; a .docx in a repository adds the kernel's badge, tone and a
        // tooltip that explains the badge (state and remote counts, no path).
        private TreeNode EntryNode(WorkspaceEntry item)
        {
            var icon = item.Directory ? WorkspaceIcons.Folder : WorkspaceIcons.Kind(item.Path);
            var text = String.IsNullOrEmpty(item.Badge) ? item.Name : item.Name + "  " + item.Badge;
            var node = new TreeNode(text) { Tag = item, ToolTipText = item.Tooltip ?? "", ImageKey = icon, SelectedImageKey = icon };
            var color = EntryColor(item);
            if (!color.IsEmpty) node.ForeColor = color;
            return node;
        }

        // Normal entries keep the tree's own ink so they follow the theme.
        private Color EntryColor(WorkspaceEntry item)
        {
            return String.IsNullOrEmpty(item.Tone) || item.Tone == "normal" ? Color.Empty : theme.ToneInk(item.Tone);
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
            node.Nodes[0].Text = UiText.WorkspaceLoading;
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
                        node.Nodes.Add(new TreeNode(UiText.WorkspaceReadFailed));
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
                    node.Nodes.Add(new TreeNode(UiText.Format(UiText.WorkspaceTruncated, limit))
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
            TryCompletePendingReveal();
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

        private int OpenTabCount()
        {
            var count = 0;
            while (count < outside.Items.Count)
            {
                var tab = outside.Items[count] as WorkspaceTab;
                if (tab == null || tab.IsSection || tab.History || !tab.CanClose) break;
                count++;
            }
            return count;
        }

        private void ClearTabDrag()
        {
            var redraw = isDraggingTab;
            dragTab = null;
            isDraggingTab = false;
            if (outside.Cursor != Cursors.Default) outside.Cursor = Cursors.Default;
            if (redraw) outside.Invalidate();
        }

        private void RememberContextTab(object sender, MouseEventArgs args)
        {
            if (args.Button == MouseButtons.Left)
            {
                suppressClickAfterDrag = false;
                if (host != null && host.ReorderTab != null)
                {
                    var openCount = OpenTabCount();
                    var leftIndex = outside.IndexFromPoint(args.Location);
                    if (openCount >= 2 && leftIndex >= 0 && leftIndex < openCount &&
                        !TabActionBounds(outside.GetItemRectangle(leftIndex)).Contains(args.Location))
                    {
                        dragTab = outside.Items[leftIndex] as WorkspaceTab;
                        dragStartPoint = args.Location;
                        isDraggingTab = false;
                        if (!String.IsNullOrEmpty(tips.GetToolTip(outside))) tips.SetToolTip(outside, "");
                        tips.Hide(outside);
                        return;
                    }
                }
                ClearTabDrag();
                return;
            }
            if (args.Button != MouseButtons.Right) return;
            ClearTabDrag();
            var index = outside.IndexFromPoint(args.Location);
            contextTab = index >= 0 ? outside.Items[index] as WorkspaceTab : null;
            if (contextTab != null && !contextTab.IsSection) outside.SelectedIndex = index;
        }

        // The right-click menu as it would open over a document tab.
        internal ContextMenuStrip TabMenuFor(WorkspaceTab tab, System.ComponentModel.CancelEventArgs args)
        {
            contextTab = tab;
            PopulateTabMenu(tabOptions, args);
            return tabOptions;
        }

        private void PopulateTabMenu(object sender, System.ComponentModel.CancelEventArgs args)
        {
            tabOptions.Items.Clear();
            var target = contextTab ?? (outside.SelectedItem as WorkspaceTab);
            if (target != null && !target.IsSection)
            {
                var name = String.IsNullOrEmpty(target.DisplayName) ? Path.GetFileName(target.Path) : target.DisplayName;
                var fileLocation = !String.IsNullOrEmpty(target.FullPath) ? target.FullPath :
                    (WorkspaceOpenDoc.IsProtectedKey(target.Path) ? WorkspaceOpenDoc.UnwrapProtectedPath(target.Path) : target.Path);
                var hasLocalPath = !String.IsNullOrEmpty(fileLocation) && !fileLocation.Contains("://") && Path.IsPathRooted(fileLocation);

                if (target.CanClose)
                {
                    if (target.IsProtectedView)
                    {
                        var enableItem = tabOptions.Items.Add(UiText.WorkspaceEnableEditing, null, (s, e) =>
                        {
                            if (host != null && host.EnableEditing != null)
                                BeginInvoke(new Action(() => { if (!IsDisposed) { host.EnableEditing(target.Path); RefreshExternal(); } }));
                        });
                        enableItem.Name = "enableEditing";
                        enableItem.Enabled = host != null && host.EnableEditing != null;
                    }
                    else
                    {
                        var saveItem = tabOptions.Items.Add(UiText.WorkspaceSaveDoc, null, (s, e) =>
                        {
                            if (host != null && host.SaveFile != null) { host.SaveFile(target.Path); RefreshExternal(); }
                        });
                        saveItem.Name = "saveTab";
                        saveItem.Enabled = host != null && host.SaveFile != null && (!target.IsReadOnly || target.IsUnsavedNew);

                        var saveAsItem = tabOptions.Items.Add(UiText.WorkspaceSaveAsDoc, null, (s, e) =>
                        {
                            if (host != null && host.SaveFileAs != null) { host.SaveFileAs(target.Path); RefreshExternal(); }
                        });
                        saveAsItem.Name = "saveAsTab";
                        saveAsItem.Enabled = host != null && host.SaveFileAs != null;

                        if (hasLocalPath && !target.IsReadOnly && !AppPaths.IsSessionFile(fileLocation))
                        {
                            var renameItem = tabOptions.Items.Add(UiText.WorkspaceRenameDoc, null, (s, e) =>
                            {
                                if (host != null && host.RenameFile != null) { host.RenameFile(target.Path); RefreshExternal(); }
                            });
                            renameItem.Name = "renameTab";
                            renameItem.Enabled = host != null && host.RenameFile != null;
                        }
                    }

                    tabOptions.Items.Add(new ToolStripSeparator());

                    var lockItem = tabOptions.Items.Add(target.IsLocked ? UiText.WorkspaceUnlockTab : UiText.WorkspaceLockTab, null, (s, e) =>
                    {
                        if (host != null && host.ToggleLockTab != null) { host.ToggleLockTab(target.Path); RefreshExternal(); }
                    });
                    lockItem.Name = "lockTab";
                    lockItem.Enabled = host != null && host.ToggleLockTab != null;

                    var openRegularItems = outside.Items.Cast<WorkspaceTab>()
                        .Where(tab => !tab.IsSection && tab.CanClose && !tab.IsProtectedView).ToArray();
                    var attachedRegularCount = openRegularItems.Count(tab => !tab.IsDetached);
                    if (!target.IsProtectedView && (host != null && (host.DetachFile != null || host.ReattachFile != null || host.SideBySideFile != null)))
                    {
                        if (target.IsDetached)
                        {
                            var reattachItem = tabOptions.Items.Add(UiText.WorkspaceReattachWindow, null, (s, e) =>
                            {
                                if (host != null && host.ReattachFile != null)
                                    BeginInvoke(new Action(() => { if (!IsDisposed) { host.ReattachFile(target.Path); RefreshExternal(); } }));
                            });
                            reattachItem.Name = "reattachTab";
                            reattachItem.Enabled = host != null && host.ReattachFile != null;
                        }
                        else
                        {
                            var detachItem = tabOptions.Items.Add(UiText.WorkspaceDetachWindow, null, (s, e) =>
                            {
                                if (host != null && host.DetachFile != null)
                                    BeginInvoke(new Action(() => { if (!IsDisposed) { host.DetachFile(target.Path); RefreshExternal(); } }));
                            });
                            detachItem.Name = "detachTab";
                            detachItem.Enabled = attachedRegularCount >= 2 && host != null && host.DetachFile != null;
                        }
                        var sideBySideItem = tabOptions.Items.Add(UiText.WorkspaceSideBySideWindow, null, (s, e) =>
                        {
                            if (host != null && host.SideBySideFile != null)
                                BeginInvoke(new Action(() => { if (!IsDisposed) { host.SideBySideFile(target.Path); RefreshExternal(); } }));
                        });
                        sideBySideItem.Name = "sideBySideTab";
                        sideBySideItem.Enabled = openRegularItems.Length >= 2 && host != null && host.SideBySideFile != null;
                    }

                    var closeItem = tabOptions.Items.Add(UiText.Format(UiText.WorkspaceCloseTab, name), null, (s, e) => CloseExternal(target));
                    closeItem.Name = "closeTab";
                    closeItem.Enabled = !target.IsLocked;
                }
                else if (target.History)
                {
                    tabOptions.Items.Add(UiText.Format(UiText.WorkspaceReopen, name), null, (s, e) => OpenExternal(target)).Name = "reopenTab";
                    if (host != null && host.RemoveHistory != null)
                        tabOptions.Items.Add(UiText.WorkspaceRemoveFromHistory, null, (s, e) => { host.RemoveHistory(target.Path); RefreshExternal(); }).Name = "removeHistoryTab";
                }

                tabOptions.Items.Add(new ToolStripSeparator());
                if (hasLocalPath)
                {
                    if (host != null && host.RevealInExplorer != null)
                        tabOptions.Items.Add(UiText.WorkspaceRevealExplorer, null, (s, e) => host.RevealInExplorer(fileLocation)).Name = "revealExplorer";
                    if (host != null && host.SelectFolder != null && !AppPaths.IsSessionFile(fileLocation))
                    {
                        var folder = Path.GetDirectoryName(fileLocation);
                        if (!String.IsNullOrEmpty(folder) && Directory.Exists(folder) &&
                            !String.Equals(folder, root, StringComparison.OrdinalIgnoreCase))
                            tabOptions.Items.Add(UiText.WorkspaceLocateFolder, null, (s, e) => host.SelectFolder(folder)).Name = "locateFolder";
                    }
                    tabOptions.Items.Add(UiText.WorkspaceCopyPath, null, (s, e) => CopyPath(fileLocation, UiText.WorkspaceFilePathCopied)).Name = "copyTabPath";
                }
                else if (!String.IsNullOrEmpty(fileLocation) && fileLocation.Contains("://"))
                {
                    tabOptions.Items.Add(UiText.WorkspaceCopyPath, null, (s, e) => CopyPath(fileLocation, UiText.WorkspaceFilePathCopied)).Name = "copyTabPath";
                }
                if (!String.IsNullOrEmpty(name))
                    tabOptions.Items.Add(UiText.WorkspaceCopyFileName, null, (s, e) => CopyPath(name, UiText.WorkspaceFileNameCopied)).Name = "copyFileName";
            }
            var closedItems = outside.Items.Cast<WorkspaceTab>().Where(tab => tab.History).ToArray();
            if (closedItems.Length > 0 && host != null)
            {
                if (tabOptions.Items.Count > 0) tabOptions.Items.Add(new ToolStripSeparator());
                if (host.OpenFile != null && (target == null || !target.History))
                {
                    var latestClosed = closedItems[0];
                    tabOptions.Items.Add(UiText.WorkspaceReopenLastClosed, null, (s, e) => OpenExternal(latestClosed)).Name = "reopenLastClosed";
                }
                if (host.ClearHistory != null)
                    tabOptions.Items.Add(UiText.WorkspaceClearHistory, null, (s, e) => { host.ClearHistory(); RefreshExternal(); });
            }
            if (WorkspaceClosePreferences.Action != WorkspaceCloseAction.Ask)
            {
                if (tabOptions.Items.Count > 0) tabOptions.Items.Add(new ToolStripSeparator());
                tabOptions.Items.Add(UiText.WorkspaceRestoreClosePrompt, null, (s, e) => WorkspaceClosePreferences.Action = WorkspaceCloseAction.Ask);
            }
            PaneTheme.ApplyMenuTheme(tabOptions, theme);
            contextTab = null;
            args.Cancel = tabOptions.Items.Count == 0;
        }

        private void ClickExternal(object sender, MouseEventArgs args)
        {
            if (args.Button != MouseButtons.Left) return;
            if (isDraggingTab || suppressClickAfterDrag)
            {
                suppressClickAfterDrag = false;
                return;
            }
            var index = outside.IndexFromPoint(args.Location);
            if (index < 0) return;
            var item = (WorkspaceTab)outside.Items[index];
            if (item.IsSection) return;
            if (item.CanClose && TabActionBounds(outside.GetItemRectangle(index)).Contains(args.Location))
            {
                if (item.IsLocked)
                {
                    if (host != null && host.ToggleLockTab != null)
                    {
                        host.ToggleLockTab(item.Path);
                        RefreshExternal();
                    }
                }
                else CloseExternal(item);
            }
            else OpenExternal(item);
        }

        private void ReleaseExternal(object sender, MouseEventArgs args)
        {
            if (args.Button == MouseButtons.Left && dragTab != null)
            {
                var wasDragging = isDraggingTab;
                ClearTabDrag();
                suppressClickAfterDrag = false;
                if (wasDragging) RefreshExternal();
                return;
            }
            if (args.Button != MouseButtons.Middle) return;
            var index = outside.IndexFromPoint(args.Location);
            if (index < 0) return;
            var item = (WorkspaceTab)outside.Items[index];
            if (item.IsSection) return;
            if (item.CanClose)
            {
                if (item.IsLocked) status.Text = UiText.WorkspaceLockedTip;
                else CloseExternal(item);
            }
            else if (item.History && host != null && host.RemoveHistory != null)
            {
                host.RemoveHistory(item.Path);
                RefreshExternal();
            }
        }

        private void DoubleClickExternal(object sender, MouseEventArgs args)
        {
            if (args.Button != MouseButtons.Left) return;
            ClearTabDrag();
            if (outside.IndexFromPoint(args.Location) < 0 && host != null && host.NewDocument != null)
                host.NewDocument();
        }

        private int FindOpenTabSlot(string key, int openCount)
        {
            for (var i = 0; i < openCount && i < outside.Items.Count; i++)
            {
                var candidate = outside.Items[i] as WorkspaceTab;
                if (candidate != null && !candidate.IsSection && !candidate.History &&
                    String.Equals(candidate.Path, key, StringComparison.OrdinalIgnoreCase))
                    return i;
            }
            return -1;
        }

        private void HoverExternal(object sender, MouseEventArgs args)
        {
            if (dragTab != null)
            {
                if ((args.Button & MouseButtons.Left) == 0 && (Control.MouseButtons & MouseButtons.Left) == 0)
                {
                    ClearTabDrag();
                }
                else
                {
                    var openCount = OpenTabCount();
                    var currentIndex = FindOpenTabSlot(dragTab.Path, openCount);
                    if (openCount < 2 || currentIndex < 0)
                    {
                        ClearTabDrag();
                    }
                    else
                    {
                        if (!isDraggingTab && Math.Abs(args.Y - dragStartPoint.Y) >= 3)
                        {
                            isDraggingTab = true;
                            suppressClickAfterDrag = true;
                            outside.Cursor = Cursors.SizeNS;
                            outside.Invalidate();
                        }
                        if (isDraggingTab)
                        {
                            if (args.Y < 4 && outside.TopIndex > 0)
                                outside.TopIndex = Math.Max(0, outside.TopIndex - 1);
                            else if (args.Y > outside.ClientSize.Height - 4 && outside.TopIndex + 1 < openCount)
                                outside.TopIndex = Math.Min(openCount - 1, outside.TopIndex + 1);

                            var target = currentIndex;
                            while (target > 0)
                            {
                                var prevRect = outside.GetItemRectangle(target - 1);
                                var margin = Math.Max(4, prevRect.Height / 4);
                                if (args.Y <= prevRect.Bottom - margin) target--;
                                else break;
                            }
                            while (target < openCount - 1)
                            {
                                var nextRect = outside.GetItemRectangle(target + 1);
                                var margin = Math.Max(4, nextRect.Height / 4);
                                if (args.Y >= nextRect.Top + margin) target++;
                                else break;
                            }
                            if (target != currentIndex)
                            {
                                if (host != null && host.ReorderTab != null)
                                    host.ReorderTab(dragTab.Path, target);
                                var moved = outside.Items[currentIndex];
                                outside.BeginUpdate();
                                try
                                {
                                    outside.Items.RemoveAt(currentIndex);
                                    outside.Items.Insert(target, moved);
                                    outside.SelectedIndex = target;
                                }
                                finally { outside.EndUpdate(); }
                                outside.Invalidate();
                            }
                        }
                        return;
                    }
                }
            }
            var index = outside.IndexFromPoint(args.Location);
            var tooltip = "";
            if (index >= 0)
            {
                var item = (WorkspaceTab)outside.Items[index];
                if (!item.IsSection)
                {
                    var name = String.IsNullOrEmpty(item.DisplayName) ? Path.GetFileName(item.Path) : item.DisplayName;
                    if (item.History)
                    {
                        tooltip = WorkspaceTab.ParentFolder(item.FullPath);
                    }
                    else if (TabActionBounds(outside.GetItemRectangle(index)).Contains(args.Location))
                    {
                        if (item.CanClose)
                            tooltip = item.IsLocked ? UiText.WorkspaceLockedTip : UiText.Format(UiText.WorkspaceCloseTab, name);
                    }
                    else
                    {
                        var tags = new List<string>();
                        if (item.IsModified || item.IsUnsavedNew) tags.Add(UiText.WorkspaceBadgeUnsaved);
                        foreach (var badge in item.Badges()) tags.Add(badge.Text);
                        var header = (item.IsModified ? "* " : "") + name +
                            (tags.Count > 0 ? " [" + String.Join(" · ", tags) + "]" : "");
                        var shortLoc = ShortLocationForTab(item);
                        var tipHint = item.IsDetached ? UiText.WorkspaceDetachedTip + "\n" + UiText.WorkspaceTabTipHint : UiText.WorkspaceTabTipHint;
                        tooltip = String.IsNullOrEmpty(shortLoc)
                            ? header + "\n" + tipHint
                            : header + "\n" + shortLoc + "\n" + tipHint;
                    }
                }
            }
            if (tips.GetToolTip(outside) != tooltip) tips.SetToolTip(outside, tooltip);
        }

        private string ShortLocationForTab(WorkspaceTab item)
        {
            if (item == null) return "";
            string hint;
            if (!String.IsNullOrEmpty(item.Path) && tabHints.TryGetValue(item.Path, out hint) && !String.IsNullOrEmpty(hint))
                return hint;
            return WorkspaceTab.ShortLocation(item.FullPath);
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
            WorkspaceTab[] rawTabs;
            try
            {
                rawTabs = host.ReadTabs();
                var path = incomingDocument ?? (host.ActiveFile == null ? null : host.ActiveFile());
                if (!String.Equals(activePath, path, StringComparison.OrdinalIgnoreCase))
                {
                    activePath = path;
                    outside.Invalidate();
                }
                UpdateLocateActiveState();
            }
            catch (COMException) { return; }
            var nextHasRecent = rawTabs != null && rawTabs.Any(tab => tab != null && tab.History);
            var recentChanged = nextHasRecent != hasRecentClosedItems;
            hasRecentClosedItems = nextHasRecent;
            var tabs = tabsHidden
                ? (rawTabs == null ? new WorkspaceTab[0] : rawTabs.Where(tab => tab != null && tab.History).ToArray())
                : (rawTabs ?? new WorkspaceTab[0]);
            if (recentChanged && tabsHidden)
                MountSections();
            if (tabs.Length == outside.Items.Count && tabs.Select((tab, index) => tab.Matches((WorkspaceTab)outside.Items[index])).All(match => match)) return;
            tabHints = WorkspaceTab.FolderHints(tabs);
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
            var draggingThis = isDraggingTab && dragTab != null && !item.History &&
                String.Equals(item.Path, dragTab.Path, StringComparison.OrdinalIgnoreCase);
            var selected = (args.State & DrawItemState.Selected) != 0 && outside.Focused;
            using (var background = new SolidBrush(current || selected || draggingThis ? theme.SelectionBg : theme.Surface))
                args.Graphics.FillRectangle(background, bounds);
            if (current)
                using (var accent = new SolidBrush(theme.Accent))
                    args.Graphics.FillRectangle(accent, bounds.X, bounds.Y + 2, 3, bounds.Height - 4);
            icons.Draw(args.Graphics, bounds.X + 7, bounds.Y + (bounds.Height - icons.ImageSize.Height) / 2,
                icons.Images.IndexOfKey("word"));
            const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
            var showAction = item.CanClose || item.History;
            var action = TabActionBounds(bounds);
            var contentLeft = bounds.X + 27;
            var contentRight = showAction ? action.Left - 2 : bounds.Right - 4;
            var minNameWidth = Math.Max(68, outside.Font.Height * 4);
            var badges = item.Badges();
            if (badges.Length > 0 && contentRight - contentLeft > minNameWidth + 24)
            {
                var pillFont = badgeFont ?? outside.Font;
                for (var b = badges.Length - 1; b >= 0; b--)
                {
                    var badge = badges[b];
                    var measured = TextRenderer.MeasureText(args.Graphics, badge.Text, pillFont, new Size(200, bounds.Height),
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                    var pillWidth = measured.Width + 10;
                    var pillHeight = Math.Min(bounds.Height - 6, Math.Max(14, measured.Height + 2));
                    if (contentRight - pillWidth - 4 < contentLeft + minNameWidth) break;
                    var pillRect = new Rectangle(contentRight - pillWidth, bounds.Y + (bounds.Height - pillHeight) / 2, pillWidth, pillHeight);
                    DrawTabBadge(args.Graphics, pillRect, badge, pillFont);
                    contentRight = pillRect.Left - 4;
                }
            }
            var text = new Rectangle(contentLeft, bounds.Y, Math.Max(0, contentRight - contentLeft), bounds.Height);
            var ink = item.History ? theme.MutedInk : theme.Ink;
            if (!item.History && item.IsModified && text.Width > 14)
            {
                var starWidth = TextRenderer.MeasureText(args.Graphics, "* ", outside.Font, text.Size,
                    flags | TextFormatFlags.NoPadding).Width;
                TextRenderer.DrawText(args.Graphics, "*", outside.Font,
                    new Rectangle(text.X, text.Y, Math.Min(text.Width, starWidth + 2), text.Height), theme.DirtyInk, flags);
                text = new Rectangle(text.X + starWidth, text.Y, Math.Max(0, text.Width - starWidth), text.Height);
            }
            var name = String.IsNullOrEmpty(item.DisplayName) ? Path.GetFileName(item.Path) : item.DisplayName;
            string hint;
            if (!item.History && tabHints.TryGetValue(item.Path, out hint) && !String.IsNullOrEmpty(hint))
            {
                // Same-named documents: the name keeps priority, the folder hint follows in muted ink.
                var nameWidth = Math.Min(text.Width, TextRenderer.MeasureText(args.Graphics, name, outside.Font, text.Size, flags).Width);
                TextRenderer.DrawText(args.Graphics, name, outside.Font, new Rectangle(text.X, text.Y, nameWidth, text.Height), ink,
                    flags | TextFormatFlags.EndEllipsis);
                var hintX = text.X + nameWidth + 4;
                TextRenderer.DrawText(args.Graphics, hint, outside.Font, new Rectangle(hintX, text.Y, Math.Max(0, text.Right - hintX), text.Height),
                    theme.MutedInk, flags | TextFormatFlags.EndEllipsis);
            }
            else
                TextRenderer.DrawText(args.Graphics, name, outside.Font, text, ink, flags | TextFormatFlags.EndEllipsis);
            if (showAction) DrawTabAction(args.Graphics, action, item.History, item.IsLocked);
            if (draggingThis)
            {
                using (var outline = new Pen(theme.Accent, 1f))
                    args.Graphics.DrawRectangle(outline, bounds.X + 1, bounds.Y, Math.Max(0, bounds.Width - 3), Math.Max(0, bounds.Height - 1));
            }
            else
            {
                args.DrawFocusRectangle();
            }
        }

        private void DrawTabBadge(Graphics graphics, Rectangle bounds, WorkspaceTabBadge badge, Font font)
        {
            Color bg, border, fg;
            if (badge.Tone == "accent")
            {
                bg = theme.RefTagBg;
                border = theme.RefTagBorder;
                fg = theme.Accent;
            }
            else if (badge.Tone == "warning")
            {
                bg = theme.NoticeBg;
                border = theme.NoticeBorder;
                fg = theme.NoticeFg;
            }
            else
            {
                bg = theme.StripBg;
                border = theme.Border;
                fg = theme.MutedInk;
            }
            using (var fill = new SolidBrush(bg))
                graphics.FillRectangle(fill, bounds);
            using (var pen = new Pen(border, 1f))
                graphics.DrawRectangle(pen, bounds.X, bounds.Y, Math.Max(0, bounds.Width - 1), Math.Max(0, bounds.Height - 1));
            TextRenderer.DrawText(graphics, badge.Text, font, bounds, fg,
                TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
        }

        private void DrawTabAction(Graphics graphics, Rectangle bounds, bool history, bool locked)
        {
            var x = bounds.X + bounds.Width / 2;
            var y = bounds.Y + bounds.Height / 2;
            var radius = Math.Max(4, bounds.Height / 5);
            var saved = graphics.Save();
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var color = locked
                ? theme.Accent
                : (history ? theme.MutedInk : (theme.IsDark ? Color.FromArgb(186, 194, 206) : Color.FromArgb(75, 94, 118)));
            using (var pen = new Pen(color, 1.3f))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                if (history)
                {
                    graphics.DrawEllipse(pen, x - radius, y - radius, radius * 2, radius * 2);
                    graphics.DrawLines(pen, new[] { new Point(x, y - radius + 2), new Point(x, y), new Point(x + radius / 2, y + radius / 3) });
                }
                else if (locked)
                {
                    var bodyW = Math.Max(7, radius * 2 - 1);
                    var bodyH = Math.Max(5, radius + 2);
                    var bodyX = x - bodyW / 2;
                    var bodyY = y - 1;
                    var shackleW = Math.Max(5, bodyW - 3);
                    graphics.DrawArc(pen, x - shackleW / 2, bodyY - shackleW + 1, shackleW, shackleW + 2, 180, 180);
                    graphics.DrawRectangle(pen, bodyX, bodyY, bodyW, bodyH);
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
                locateFlashTimer.Dispose();
                clickToggleTimer.Dispose();
                if (watcher != null)
                {
                    try { watcher.EnableRaisingEvents = false; } catch { }
                    watcher.Dispose();
                    watcher = null;
                }
                if (badgeFont != null) { badgeFont.Dispose(); badgeFont = null; }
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
