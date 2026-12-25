using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WordGit
{
    internal sealed class HistoryPaneData
    {
        public string DocumentPath, HistoryPath, Head;
        public Func<string, CommitHistory> Load;
        public CommitHistory InitialHistory;
        // The kernel's display lines of the status response (branch, remote, commit button, filter)
        // and its working-copy lines; WorkingState reads the latter again after a save.
        public StatusView View;
        public WorkingView Working;
        public Func<WorkingView> WorkingState;
        // The working lines asked with "Word has unsaved edits" (rate-limited by WorkingCopy), so
        // the uncommitted-work reminder also appears while editing; null skips it.
        public Func<WorkingView> UnsavedState;
        public Func<bool> IsSaved;
        public Func<List<DocumentReviewItem>> LoadReviewItems;
        public Func<int> DocumentCommentCount;
        public Func<int> DocumentRevisionCount;
        // Cheap change detector for the review list; null means "always reload".
        public Func<string> ReviewSignature;
        public Action<DocumentReviewItem> NavigateReviewItem;
        public Func<DocumentReviewItem, bool, bool> ResolveReviewItem;
        public Func<LiveDiffProbe> ProbeLiveDiff;
        public Func<bool, Task<DiffSummary>> LoadWorkingDiffAsync;
        public Func<DiffBlock, int, DiffJumpResult> NavigateDiffBlock;
        public DiffSummary InitialWorkingDiff;
        public LiveDiffProbe InitialWorkingDiffProbe;
        public bool CanResolveRevisions;
        public RemoteState Remote;

        // A merge draft: the commit button finishes the merge once every revision is handled.
        internal bool PendingMerge { get { return View != null && View.PendingMerge; } }
    }

    [ComVisible(true), Guid("F55EC3C1-B725-4ED8-9CA6-ED51D07C3361"), ProgId(HistoryPane.ProgId)]
    [ClassInterface(ClassInterfaceType.AutoDispatch)]
    public sealed class HistoryPane : UserControl
    {
        internal const string ProgId = "WordGit.HistoryPane";

        private PaneTheme theme = PaneTheme.Current();
        // Kernel tones (PaneTheme.ToneInk) of the working-copy and remote lines.
        private string workingTone = "muted";
        private bool workingHovered;
        private string remoteTone = "muted";
        private bool statusIsError;
        private bool remoteLinked;

        // Controls carry stable Names (tests and accessibility tools find them without their captions).
        private readonly Label branch = new Label { Name = "paneBranch", Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        private readonly Label filename = new Label { Name = "paneDocument", Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        private readonly Label working = new Label { Name = "paneWorkingState", AutoSize = true, TextAlign = ContentAlignment.MiddleRight };
        // "N since the last commit · consider committing" (kernel reminder line); hidden otherwise.
        private readonly Label reminder = new Label { Name = "paneReminder", AutoSize = false, Dock = DockStyle.Fill, AutoEllipsis = true,
            TextAlign = ContentAlignment.MiddleLeft, Visible = false, Margin = new Padding(0, 2, 0, 0) };
        private string reminderTone = "warning";
        private readonly Label status = new Label { Name = "paneStatus", AutoSize = true, Margin = new Padding(0, 5, 0, 0), Visible = false };
        private readonly Label commitsHeading = new Label { Text = UiText.PaneCommits, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        private readonly ThemedComboBox filter = new ThemedComboBox { Name = "branchFilter", DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, DrawMode = DrawMode.OwnerDrawFixed, Width = 126, AccessibleName = UiText.PaneBranchFilter };
        private readonly Button compareLatest = new Button { Name = "compareLatest", Text = UiText.PaneCompareLatest };
        private readonly Timer workingTimer = new Timer { Interval = 1200 };
        private readonly Timer reloadFallback = new Timer { Interval = 700 };
        private bool reloadPending;
        private int reloadPendingGeneration;
        private readonly Button commit = new Button { Name = "commit", Text = UiText.PaneCommit };
        private readonly Button importReview = new Button { Name = "importReview", Text = UiText.ActionImportReview };
        private readonly Label remoteStatus = new Label { Name = "remoteStatus", AutoSize = false, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, AccessibleName = UiText.PaneRemoteStatusName };
        private readonly Button linkRemote = new Button { Name = "linkRemote", Text = UiText.PaneLink };
        private readonly Button fetchRemote = new Button { Name = "fetchRemote", Text = UiText.PaneFetch };
        private readonly Button pullRemote = new Button { Name = "pullRemote", Text = UiText.PanePull };
        private readonly Button pushRemote = new Button { Name = "pushRemote", Text = UiText.PanePush };
        private readonly Panel oneDriveBanner;
        private readonly Label oneDriveNotice = new Label { Name = "oneDriveNotice", Text = UiText.PaneOneDriveNotice, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
        private readonly TableLayoutPanel topPanel;
        private readonly TableLayoutPanel primaryActions;
        private readonly TableLayoutPanel selectionActions;
        private bool primaryStacked;
        private bool selectionStacked;
        private readonly TableLayoutPanel remoteCard;
        private readonly TableLayoutPanel remoteHeaderRow;
        private readonly TableLayoutPanel remoteSyncRow;
        private readonly Panel reviewSection = new Panel { Name = "reviewSection", Dock = DockStyle.Fill, Margin = new Padding(0) };
        private readonly TableLayoutPanel reviewToggleBar;
        private readonly Panel changesSection = new Panel { Name = "changesSection", Dock = DockStyle.Top, Margin = new Padding(0), Visible = false };
        private readonly TableLayoutPanel changesToggleBar;
        private readonly Panel changesChevron = new Panel { Width = 14, Height = 20, Margin = new Padding(0, 0, 3, 0), Cursor = Cursors.Hand };
        private readonly Label changesTitle = new Label { Name = "changesTitle", Text = UiText.PaneChangesTitle, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Cursor = Cursors.Hand };
        private readonly Label changesExpandHint = new Label { Text = UiText.PaneExpand, AutoSize = true, TextAlign = ContentAlignment.MiddleRight, Cursor = Cursors.Hand };
        private readonly Button changesRefresh = new Button { Name = "changesRefresh", Text = UiText.CommonRefresh, AccessibleName = UiText.PaneChangesRefreshTip };
        private readonly Panel changesHeavyBanner;
        private readonly Label changesHeavyHint = new Label { Name = "changesHeavyHint", Text = UiText.PaneChangesHeavyHint, AutoSize = true, Dock = DockStyle.Fill, Margin = new Padding(0) };
        private readonly Label changesFeedback = new Label { Name = "changesFeedback", Dock = DockStyle.Top, AutoSize = false, AutoEllipsis = true, Padding = new Padding(10, 0, 10, 0), TextAlign = ContentAlignment.MiddleLeft, Visible = false };
        private readonly Panel changesBody = new Panel { Name = "changesBody", Dock = DockStyle.Fill, Padding = new Padding(10, 4, 10, 6), Visible = false };
        private readonly Panel changesFrame;
        private readonly DiffBlocksView changesView = new DiffBlocksView(new DiffBlock[0], 0, true, true) { Name = "changesBlocks", Dock = DockStyle.Fill, AccessibleName = UiText.PaneChangesTitle };
        private readonly Panel changesSplitter = new Panel { Name = "changesSplitter", Dock = DockStyle.Top, Height = 5, Cursor = Cursors.SizeNS, Visible = false, AccessibleName = UiText.PaneChangesSplitter, AccessibleDescription = UiText.PaneChangesSplitter };
        private readonly Timer liveDiffTimer = new Timer { Interval = 2500 };
        private DiffSummary changesSummary;
        private bool? changesUserExpanded;
        private bool changesExpansionInitialized;
        private bool changesExpanded;
        private bool changesLoading;
        private bool changesManualLoading;
        private bool changesHeavy;
        private bool changesHeavyUnsaved;
        private bool changesManualOnly;
        private bool? lastLiveDiffSaved;
        private string lastLiveDiffSignature;
        private string pendingLiveDiffSignature;
        private int liveDiffGeneration;
        private int changesDesiredHeight = 160;
        private bool changesSplitterDragging;
        private int changesDragStartY;
        private int changesDragStartHeight;
        private readonly TableLayoutPanel commitsHeader;
        private readonly TableLayoutPanel commentLayout;
        private readonly Panel commentsFrame;
        private readonly Panel graphFrame;
        private readonly TableLayoutPanel commitSearchBar;
        private readonly Panel commitSearchOuter;
        private readonly Panel commitSearchInner;
        private readonly TextBox commitSearch = new TextBox { Name = "commitSearch", BorderStyle = BorderStyle.None, Dock = DockStyle.Fill, AccessibleName = UiText.PaneSearchName };
        private readonly Label clearSearch = new Label { Name = "clearCommitSearch", Text = "×", Dock = DockStyle.Right, Width = 18, TextAlign = ContentAlignment.MiddleCenter, Cursor = Cursors.Hand, Visible = false, AccessibleName = UiText.PaneClearSearch };
        private readonly ThemedComboBox commitKindFilter = new ThemedComboBox { Name = "commitKindFilter", DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, DrawMode = DrawMode.OwnerDrawFixed, Width = 84, AccessibleName = UiText.PaneKindFilterName };
        private readonly Panel emptyCard;
        private readonly TableLayoutPanel emptyCardLayout;
        private readonly Label emptyTitle = new Label { Name = "emptyTitle", Text = UiText.PaneEmptyTitle, AutoSize = true, Margin = new Padding(0, 0, 0, 8) };
        private readonly Label emptyStep1 = new Label { Text = UiText.PaneEmptyStep1, AutoSize = true, Margin = new Padding(0, 0, 0, 5) };
        private readonly Label emptyStep2 = new Label { Text = UiText.PaneEmptyStep2, AutoSize = true, Margin = new Padding(0, 0, 0, 12) };
        private readonly Button emptyFirstCommit = new Button { Name = "emptyFirstCommit", Text = UiText.PaneEmptyAction, AutoSize = true, Padding = new Padding(12, 4, 12, 4), Margin = new Padding(0) };
        private readonly Panel conflictCard;
        private readonly TableLayoutPanel conflictCardLayout;
        private readonly Label conflictTitle = new Label { Name = "conflictTitle", Text = UiText.PaneConflictTitle, AutoSize = true, Margin = new Padding(0, 0, 0, 8) };
        private readonly Label conflictHint = new Label { Name = "conflictHint", Text = UiText.PaneConflictHint, AutoSize = true, Margin = new Padding(0, 0, 0, 12) };
        private readonly Button conflictManage = new Button { Name = "openHistoryManager", Text = UiText.PaneConflictAction, AutoSize = true, Padding = new Padding(12, 4, 12, 4), Margin = new Padding(0) };
        private readonly Button preview = new Button { Name = "preview", Text = UiText.PanePreview };
        private readonly Button compare = new Button { Name = "compare", Text = UiText.PaneCompareCurrent };
        private readonly ToolTip hints = new ToolTip();
        private readonly Panel reviewChevron = new Panel { Width = 14, Height = 20, Margin = new Padding(0, 0, 3, 0), Cursor = Cursors.Hand };
        private readonly Label commentsTitle = new Label { Name = "reviewTitle", Text = UiText.PaneReview, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft, Cursor = Cursors.Hand };
        private readonly Label reviewExpandHint = new Label { Text = UiText.PaneExpand, AutoSize = true, TextAlign = ContentAlignment.MiddleRight, Cursor = Cursors.Hand };
        private readonly Button refresh = new Button { Name = "refresh", Text = UiText.CommonRefresh };
        private readonly Button acceptRevision = new Button { Name = "acceptRevision", Text = UiText.PaneAccept };
        private readonly Button rejectRevision = new Button { Name = "rejectRevision", Text = UiText.PaneReject };
        private readonly Label reviewStatus = new Label { Name = "reviewStatus", AutoSize = false, Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.MiddleLeft };
        private bool resolvingRevision;
        private bool reviewItemsCurrent;
        private bool reviewItemsDeferred;
        private bool reviewTruncatedShown;
        private int totalComments;
        private int remainingRevisions;
        private bool? reviewUserExpanded;
        private bool reviewExpansionInitialized;
        private bool reviewExpanded;
        private string lastLoadedDocumentPath;
        private bool adjustingSplitter;
        private bool splitterDragging;
        private string historyOrder = "commits-first";
        private int historySplit = AppSettings.DefaultHistorySplit;
        private bool draggingSectionHeader;
        private bool draggedSectionIsReview;
        private bool headerDragDropHint;
        private bool hoverReviewHeader;
        private bool hoverCommitsHeader;
        private bool suppressReviewClickAfterDrag;
        private Point headerDragStartScreen;
        private readonly ThemedComboBox reviewFilter = new ThemedComboBox { Name = "reviewFilter", DropDownStyle = ComboBoxStyle.DropDownList, FlatStyle = FlatStyle.Flat, DrawMode = DrawMode.OwnerDrawFixed,
            Width = 72, AccessibleName = UiText.PaneReviewFilter, Visible = false };
        private readonly ListBox comments = new ListBox
        {
            Name = "reviewList",
            Dock = DockStyle.Fill, DrawMode = DrawMode.OwnerDrawFixed, IntegralHeight = false,
            BorderStyle = BorderStyle.None, AccessibleName = UiText.PaneReviewList
        };
        private List<DocumentReviewItem> commentItems = new List<DocumentReviewItem>();
        private List<DocumentReviewItem> allReviewItems = new List<DocumentReviewItem>();
        private int commentPoll;
        private string reviewSignature;
        // Polling cadence on the 1.2 s timer: compare the cheap O(1) review signature every ~5 s
        // and rebuild the review list only when comment/revision counts actually changed.
        private const int SignatureTicks = 4;
        private const int AutoExpandRevisionLimit = 30;
        private const int FastResolveThreshold = 20;
        private string lastReviewError;
        private readonly SplitContainer bodySplit = new SplitContainer
        {
            Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, TabStop = false,
            SplitterWidth = 5, Panel1Collapsed = true
        };
        private readonly TableLayoutPanel commitLayout;
        private readonly ContextMenuStrip commitMenu = new ContextMenuStrip();
        private readonly DataGridView graph = new DataGridView
        {
            Name = "commitGraph",
            Dock = DockStyle.Fill, BorderStyle = BorderStyle.None,
            CellBorderStyle = DataGridViewCellBorderStyle.SingleHorizontal, ColumnHeadersVisible = false,
            RowHeadersVisible = false, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
            AllowUserToResizeRows = false, ReadOnly = true, VirtualMode = true, MultiSelect = true,
            SelectionMode = DataGridViewSelectionMode.FullRowSelect, AccessibleName = UiText.PaneCommitsName
        };

        private Font boldFont;
        private Func<HistoryPaneData> load;
        private Func<Task<HistoryPaneData>> loadAsync;
        private int reloadGeneration, graphGeneration;
        private bool loading, graphLoading, workingQuery;
        private string graphError;
        private string graphErrorCode;
        private bool IsBindingConflict { get { return String.Equals(graphErrorCode, "binding_conflict", StringComparison.Ordinal); } }
        private string requestedPath;
        private bool showQueued;
        private readonly Panel content = new Panel { Dock = DockStyle.Fill };
        private readonly PaneLoadingFrame loadingFrame = new PaneLoadingFrame();
        private Action<string, HistoryAction, string, string> openVersion;
        private HistoryPaneData data;
        private List<Revision> revisions = new List<Revision>();
        private List<int> revisionSourceIndices = new List<int>();
        private CommitHistory commits = CommitHistory.Empty;
        private bool updating;
        private readonly UserPreferenceChangedEventHandler themePreferenceHandler;

        private const int EM_SETCUEBANNER = 0x1501;

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, string lParam);

        private bool IsCommitFiltered
        {
            get { return !String.IsNullOrWhiteSpace(commitSearch.Text) || commitKindFilter.SelectedIndex > 0; }
        }

        internal string DocumentPath { get { return data == null ? null : data.DocumentPath; } }

        public HistoryPane()
        {
            DoubleBuffered = true;
            SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            Font = DialogLayout.UiFont;
            boldFont = new Font(Font, FontStyle.Bold);
            AutoScaleMode = AutoScaleMode.Font;
            Size = new Size(TaskPanes.DefaultSidebarWidth, 640);

            Controls.Add(content);

            // ---- Top block: document header, primary actions, compact remote card, optional OneDrive tip ----
            topPanel = new TableLayoutPanel
            {
                Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1, RowCount = 5, Padding = new Padding(10, 8, 10, 8),
                Margin = new Padding(0)
            };
            topPanel.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            topPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            topPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            topPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            topPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            topPanel.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            topPanel.Resize += (sender, args) => { FitOneDriveWidth(); FitActionColumns(); };

            var header = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0)
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            branch.Font = boldFont;
            branch.Height = Font.Height + 10;
            branch.Margin = new Padding(0, 0, 6, 0);
            StyleCompactButton(refresh);
            refresh.Margin = new Padding(0);
            refresh.Click += (sender, args) => Reload();
            header.Controls.Add(branch, 0, 0);
            header.Controls.Add(refresh, 1, 0);
            topPanel.Controls.Add(header, 0, 0);

            var metaRow = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill, ColumnCount = 2, Margin = new Padding(0, 3, 0, 0)
            };
            metaRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            metaRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            filename.Height = Font.Height + 4;
            filename.Margin = new Padding(0);
            working.MinimumSize = new Size(0, Font.Height + 4);
            working.Margin = new Padding(8, 0, 0, 0);
            working.MouseEnter += (sender, args) =>
            {
                if (CanInspectWorkingDiff && !workingHovered) { workingHovered = true; working.Invalidate(); }
            };
            working.MouseLeave += (sender, args) =>
            {
                if (workingHovered) { workingHovered = false; working.Invalidate(); }
            };
            working.Paint += (sender, args) =>
            {
                if (workingHovered && CanInspectWorkingDiff)
                {
                    using (var pen = new Pen(working.ForeColor))
                        args.Graphics.DrawLine(pen, 0, Math.Max(0, working.Height - 2), Math.Max(0, working.Width - 1), Math.Max(0, working.Height - 2));
                }
            };
            working.Click += (sender, args) =>
            {
                if (CanInspectWorkingDiff && openVersion != null)
                    openVersion(DocumentPath, HistoryAction.DiffSummary, null, null);
            };
            metaRow.Controls.Add(filename, 0, 0);
            metaRow.Controls.Add(working, 1, 0);
            reminder.Height = Font.Height + 4;
            metaRow.Controls.Add(reminder, 0, 1);
            metaRow.SetColumnSpan(reminder, 2);
            topPanel.Controls.Add(metaRow, 0, 1);

            primaryActions = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, Margin = new Padding(0, 7, 0, 0)
            };
            primaryActions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            primaryActions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            primaryActions.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            primaryActions.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            primaryActions.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            StylePaneButton(commit, true);
            StylePaneButton(compareLatest, false);
            StylePaneButton(importReview, false);
            commit.Margin = new Padding(0, 0, 0, 6);
            compareLatest.Margin = new Padding(0, 0, 3, 0);
            importReview.Margin = new Padding(3, 0, 0, 0);
            commit.Enabled = false;
            compareLatest.Enabled = false;
            importReview.Enabled = false;
            commit.Click += (sender, args) => openVersion(DocumentPath, HistoryAction.Commit, null, null);
            compareLatest.Click += (sender, args) => openVersion(DocumentPath, HistoryAction.CompareLatest, null, null);
            importReview.Click += (sender, args) => openVersion(DocumentPath, HistoryAction.ImportReview, null, null);
            primaryActions.Controls.Add(commit, 0, 0);
            primaryActions.SetColumnSpan(commit, 2);
            primaryActions.Controls.Add(compareLatest, 0, 1);
            primaryActions.Controls.Add(importReview, 1, 1);
            topPanel.Controls.Add(primaryActions, 0, 2);

            // Compact conditional remote card: 1 row when unlinked, 2 rows when linked.
            remoteCard = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
                Padding = new Padding(8, 5, 8, 5), Margin = new Padding(0, 7, 0, 0)
            };
            remoteCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            remoteCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            remoteCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            remoteCard.Paint += (sender, args) =>
            {
                using (var pen = new Pen(theme.Border))
                    args.Graphics.DrawRectangle(pen, 0, 0, remoteCard.Width - 1, remoteCard.Height - 1);
            };
            remoteHeaderRow = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0)
            };
            remoteHeaderRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            remoteHeaderRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            remoteStatus.Height = Font.Height + 10;
            remoteStatus.Margin = new Padding(0, 0, 6, 0);
            StyleCompactButton(linkRemote);
            linkRemote.Margin = new Padding(0);
            linkRemote.Enabled = false;
            linkRemote.Click += (sender, args) => openVersion(DocumentPath, HistoryAction.LinkRemote, null, null);
            remoteHeaderRow.Controls.Add(remoteStatus, 0, 0);
            remoteHeaderRow.Controls.Add(linkRemote, 1, 0);
            remoteCard.Controls.Add(remoteHeaderRow, 0, 0);

            var syncButtons = new[] { fetchRemote, pullRemote, pushRemote };
            var syncActions = new[] { HistoryAction.FetchRemote, HistoryAction.PullRemote, HistoryAction.PushRemote };
            for (var i = 0; i < syncButtons.Length; i++)
            {
                var action = syncActions[i];
                syncButtons[i].Enabled = false;
                syncButtons[i].Click += (sender, args) => openVersion(DocumentPath, action, null, null);
            }
            remoteSyncRow = ButtonGrid(3, syncButtons);
            remoteSyncRow.Margin = new Padding(0, 5, 0, 0);
            remoteSyncRow.Visible = false;
            remoteCard.Controls.Add(remoteSyncRow, 0, 1);
            topPanel.Controls.Add(remoteCard, 0, 3);

            oneDriveBanner = new Panel
            {
                Name = "oneDriveBanner",
                Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(8, 5, 8, 5), Margin = new Padding(0, 6, 0, 0), Visible = false
            };
            oneDriveBanner.Paint += (sender, args) =>
            {
                using (var pen = new Pen(theme.NoticeBorder))
                    args.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, oneDriveBanner.Width - 1), Math.Max(0, oneDriveBanner.Height - 1));
            };
            oneDriveBanner.Controls.Add(oneDriveNotice);
            topPanel.Controls.Add(oneDriveBanner, 0, 4);

            // ---- Collapsible live working-copy changes section (above commit graph) ----
            changesToggleBar = new TableLayoutPanel
            {
                Name = "changesToggleBar",
                Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 4, RowCount = 1,
                Padding = new Padding(10, 4, 10, 4), Margin = new Padding(0), Cursor = Cursors.Hand
            };
            changesToggleBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            changesToggleBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            changesToggleBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            changesToggleBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            changesToggleBar.Paint += (sender, args) =>
            {
                using (var pen = new Pen(theme.Border))
                {
                    args.Graphics.DrawLine(pen, 0, 0, changesToggleBar.Width, 0);
                    args.Graphics.DrawLine(pen, 0, changesToggleBar.Height - 1, changesToggleBar.Width, changesToggleBar.Height - 1);
                }
            };
            changesChevron.Anchor = AnchorStyles.Left;
            changesChevron.Height = Font.Height + 10;
            changesChevron.Paint += PaintChangesChevron;
            changesTitle.Height = Font.Height + 10;
            changesTitle.Margin = new Padding(0, 0, 4, 0);
            changesExpandHint.Anchor = AnchorStyles.Right;
            changesExpandHint.MinimumSize = new Size(0, Font.Height + 10);
            changesExpandHint.Margin = new Padding(4, 0, 4, 0);
            StyleCompactButton(changesRefresh);
            changesRefresh.Anchor = AnchorStyles.Right;
            changesRefresh.Margin = new Padding(4, 0, 0, 0);
            changesRefresh.Click += (sender, args) =>
            {
                if (changesLoading && changesManualLoading) return;
                var pending = RefreshWorkingDiffAsync(true, true, true);
            };
            EventHandler toggleChanges = (sender, args) => ToggleChangesExpanded();
            changesToggleBar.Click += (sender, args) =>
            {
                if (!ShouldToggleChangesAtClientPoint(changesToggleBar.PointToClient(Control.MousePosition)))
                    return;
                ToggleChangesExpanded();
            };
            changesChevron.Click += toggleChanges;
            changesTitle.Click += toggleChanges;
            changesExpandHint.Click += toggleChanges;
            changesToggleBar.Controls.Add(changesChevron, 0, 0);
            changesToggleBar.Controls.Add(changesTitle, 1, 0);
            changesToggleBar.Controls.Add(changesExpandHint, 2, 0);
            changesToggleBar.Controls.Add(changesRefresh, 3, 0);

            changesHeavyBanner = new Panel
            {
                Name = "changesHeavyBanner",
                Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Padding = new Padding(10, 3, 10, 3), Margin = new Padding(0), Visible = false
            };
            changesHeavyBanner.Paint += (sender, args) =>
            {
                using (var pen = new Pen(theme.NoticeBorder))
                    args.Graphics.DrawLine(pen, 0, Math.Max(0, changesHeavyBanner.Height - 1), changesHeavyBanner.Width, Math.Max(0, changesHeavyBanner.Height - 1));
            };
            changesHeavyBanner.Controls.Add(changesHeavyHint);

            changesFeedback.Height = Font.Height + 6;
            changesView.BlockActivated += HandleChangesBlockActivated;
            changesFrame = BorderFrame(changesView, new Padding(0));
            changesBody.Controls.Add(changesFrame);
            // Dock order: Fill first, then bottom-to-top Top controls.
            changesSection.Controls.Add(changesBody);
            changesSection.Controls.Add(changesFeedback);
            changesSection.Controls.Add(changesHeavyBanner);
            changesSection.Controls.Add(changesToggleBar);

            changesSplitter.Paint += PaintChangesSplitter;
            changesSplitter.MouseDown += (sender, args) =>
            {
                if (args.Button != MouseButtons.Left || !changesExpanded) return;
                changesSplitterDragging = true;
                changesDragStartY = Control.MousePosition.Y;
                changesDragStartHeight = changesDesiredHeight;
                changesSplitter.Capture = true;
            };
            changesSplitter.MouseMove += (sender, args) =>
            {
                if (!changesSplitterDragging) return;
                var deltaY = Control.MousePosition.Y - changesDragStartY;
                changesDesiredHeight = ClampChangesHeight(changesDragStartHeight + deltaY);
                UpdateChangesSectionHeight();
            };
            changesSplitter.MouseUp += (sender, args) =>
            {
                if (!changesSplitterDragging) return;
                changesSplitterDragging = false;
                if (changesSplitter.Capture) changesSplitter.Capture = false;
            };
            changesSplitter.MouseCaptureChanged += (sender, args) =>
            {
                if (!changesSplitter.Capture) changesSplitterDragging = false;
            };

            // ---- Collapsible review header bar ----
            reviewToggleBar = new TableLayoutPanel
            {
                Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 4, RowCount = 1,
                Padding = new Padding(10, 4, 10, 4), Margin = new Padding(0), Cursor = Cursors.Hand
            };
            reviewToggleBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            reviewToggleBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            reviewToggleBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            reviewToggleBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            reviewToggleBar.Paint += (sender, args) =>
            {
                using (var pen = new Pen(theme.Border))
                {
                    args.Graphics.DrawLine(pen, 0, 0, reviewToggleBar.Width, 0);
                    args.Graphics.DrawLine(pen, 0, reviewToggleBar.Height - 1, reviewToggleBar.Width, reviewToggleBar.Height - 1);
                }
                var activeDrag = draggingSectionHeader && draggedSectionIsReview;
                if (hoverReviewHeader || activeDrag)
                {
                    DrawHeaderGripDots(args.Graphics, 3, reviewToggleBar.Height / 2,
                        activeDrag ? theme.Accent : theme.MutedInk);
                }
                if (headerDragDropHint && !draggedSectionIsReview)
                {
                    var y = historyOrder == "review-first" ? 1 : Math.Max(1, reviewToggleBar.Height - 2);
                    using (var accentPen = new Pen(theme.Accent, 2f))
                        args.Graphics.DrawLine(accentPen, 0, y, reviewToggleBar.Width, y);
                }
            };
            reviewChevron.Height = Font.Height + 6;
            reviewChevron.Paint += PaintReviewChevron;
            commentsTitle.Height = Font.Height + 6;
            commentsTitle.Margin = new Padding(0, 0, 4, 0);
            reviewExpandHint.MinimumSize = new Size(0, Font.Height + 6);
            reviewExpandHint.Margin = new Padding(4, 0, 0, 0);
            reviewFilter.Items.AddRange(new object[] { UiText.PaneFilterAll, UiText.ReviewComment, UiText.ReviewRevision });
            reviewFilter.SelectedIndex = 0;
            reviewFilter.Margin = new Padding(4, 0, 0, 0);
            reviewFilter.DrawItem += (sender, args) => PaintComboItem(reviewFilter, args);
            reviewFilter.SelectedIndexChanged += (sender, args) => { if (!updating) FilterReviewItems(); };
            EventHandler toggleReview = (sender, args) => ToggleReviewExpanded();
            reviewToggleBar.Click += (sender, args) =>
            {
                if (!ShouldToggleReviewAtClientPoint(reviewToggleBar.PointToClient(Control.MousePosition)))
                    return;
                ToggleReviewExpanded();
            };
            reviewChevron.Click += toggleReview;
            commentsTitle.Click += toggleReview;
            reviewExpandHint.Click += toggleReview;
            AttachHeaderDrag(reviewToggleBar, true, Cursors.Hand);
            AttachHeaderDrag(reviewChevron, true, Cursors.Hand);
            AttachHeaderDrag(commentsTitle, true, Cursors.Hand);
            AttachHeaderDrag(reviewExpandHint, true, Cursors.Hand);
            reviewToggleBar.Controls.Add(reviewChevron, 0, 0);
            reviewToggleBar.Controls.Add(commentsTitle, 1, 0);
            reviewToggleBar.Controls.Add(reviewExpandHint, 2, 0);
            reviewToggleBar.Controls.Add(reviewFilter, 3, 0);

            // ---- Split body: collapsible review items & commit graph (reorderable) ----
            bodySplit.Size = new Size(Size.Width, 420);
            bodySplit.Paint += PaintBodySplitter;
            bodySplit.Resize += (sender, args) => AdjustSplitter();
            bodySplit.MouseDown += (sender, args) => { splitterDragging = true; };
            bodySplit.MouseUp += (sender, args) =>
            {
                if (splitterDragging)
                {
                    splitterDragging = false;
                    PersistCurrentSplitterRatio();
                }
            };
            bodySplit.SplitterMoved += (sender, args) =>
            {
                if (splitterDragging && !adjustingSplitter && !bodySplit.Panel1Collapsed && !bodySplit.Panel2Collapsed && bodySplit.Height > 0)
                    UpdateSplitterRatioFromDistance();
            };

            commentLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2,
                Padding = new Padding(10, 6, 10, 4)
            };
            commentLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            commentLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            commentLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            comments.ItemHeight = 3 * Font.Height + 12;
            comments.DrawItem += PaintComment;
            comments.SelectedIndexChanged += (sender, args) =>
            {
                UpdateReviewActions();
                if (!updating && !resolvingRevision && comments.SelectedIndex >= 0 && data != null && data.NavigateReviewItem != null)
                    data.NavigateReviewItem(commentItems[comments.SelectedIndex]);
            };
            comments.MouseMove += (sender, args) =>
            {
                var index = comments.IndexFromPoint(args.Location);
                var text = index < 0 || index >= commentItems.Count ? "" : commentItems[index].Caption + Environment.NewLine + commentItems[index].Text;
                if (hints.GetToolTip(comments) != text) hints.SetToolTip(comments, text);
            };
            commentsFrame = BorderFrame(comments, new Padding(0));
            commentLayout.Controls.Add(commentsFrame, 0, 0);

            var reviewActions = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(0, 5, 0, 0)
            };
            reviewActions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            reviewActions.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            reviewActions.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            StyleCompactButton(acceptRevision);
            StyleCompactButton(rejectRevision);
            acceptRevision.Margin = new Padding(0, 0, 6, 0);
            rejectRevision.Margin = new Padding(0, 0, 6, 0);
            acceptRevision.Enabled = false;
            rejectRevision.Enabled = false;
            acceptRevision.Click += (sender, args) => ResolveSelectedRevision(true);
            rejectRevision.Click += (sender, args) => ResolveSelectedRevision(false);
            reviewStatus.Height = Font.Height + 10;
            reviewStatus.Margin = new Padding(0);
            reviewActions.Controls.Add(acceptRevision, 0, 0);
            reviewActions.Controls.Add(rejectRevision, 1, 0);
            reviewActions.Controls.Add(reviewStatus, 2, 0);
            commentLayout.Controls.Add(reviewActions, 0, 1);
            reviewSection.Controls.Add(commentLayout);
            bodySplit.Panel1.Controls.Add(reviewSection);

            // ---- Commit history area (Panel2 by default) ----
            commitLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5,
                Padding = new Padding(10, 7, 10, 8)
            };
            commitLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            commitLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            commitLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            commitLayout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            commitLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            commitLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            commitsHeader = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0)
            };
            commitsHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            commitsHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            commitsHeading.Font = boldFont;
            commitsHeading.Height = Font.Height + 8;
            commitsHeading.Margin = new Padding(0, 0, 6, 0);
            commitsHeading.Cursor = Cursors.SizeNS;
            commitsHeading.Paint += (sender, args) =>
            {
                var activeDrag = draggingSectionHeader && !draggedSectionIsReview;
                if (!hoverCommitsHeader && !activeDrag) return;
                var textW = TextRenderer.MeasureText(commitsHeading.Text, commitsHeading.Font).Width;
                var gx = Math.Min(Math.Max(0, commitsHeading.Width - 8), textW + 4);
                DrawHeaderGripDots(args.Graphics, gx, commitsHeading.Height / 2,
                    activeDrag ? theme.Accent : theme.MutedInk);
            };
            commitsHeader.Paint += (sender, args) =>
            {
                if (!headerDragDropHint || !draggedSectionIsReview) return;
                var y = historyOrder == "commits-first" ? 1 : Math.Max(1, commitsHeader.Height - 2);
                using (var accentPen = new Pen(theme.Accent, 2f))
                    args.Graphics.DrawLine(accentPen, 0, y, commitsHeader.Width, y);
            };
            filter.Margin = new Padding(0);
            filter.DrawItem += (sender, args) => PaintComboItem(filter, args);
            filter.SelectedIndexChanged += (sender, args) => { if (!updating && data != null) LoadGraph(null); };
            AttachHeaderDrag(commitsHeader, false, Cursors.Default);
            AttachHeaderDrag(commitsHeading, false, Cursors.SizeNS);
            commitsHeader.Controls.Add(commitsHeading, 0, 0);
            commitsHeader.Controls.Add(filter, 1, 0);
            commitLayout.Controls.Add(commitsHeader, 0, 0);

            commitSearchBar = new TableLayoutPanel
            {
                Name = "commitSearchBar",
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0, 5, 0, 0), Visible = false
            };
            commitSearchBar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            commitSearchBar.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            commitSearchOuter = new Panel
            {
                Dock = DockStyle.Fill, Padding = new Padding(1), Margin = new Padding(0, 0, 6, 0),
                Height = Font.Height + 10, MinimumSize = new Size(80, Font.Height + 10)
            };
            commitSearchInner = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6, 3, 2, 2) };
            commitSearch.HandleCreated += (sender, args) => ApplySearchCueBanner();
            commitSearch.TextChanged += (sender, args) =>
            {
                clearSearch.Visible = !String.IsNullOrEmpty(commitSearch.Text);
                if (!updating) ApplyCommitFilter(null);
            };
            commitSearch.KeyDown += (sender, args) =>
            {
                if (args.KeyCode == Keys.Escape && !String.IsNullOrEmpty(commitSearch.Text))
                {
                    args.SuppressKeyPress = true;
                    commitSearch.Text = "";
                }
            };
            clearSearch.Click += (sender, args) =>
            {
                commitSearch.Text = "";
                commitSearch.Focus();
            };
            commitSearchInner.Controls.Add(commitSearch);
            commitSearchInner.Controls.Add(clearSearch);
            commitSearchOuter.Controls.Add(commitSearchInner);
            commitKindFilter.Items.AddRange(new object[] { UiText.PaneFilterAll, UiText.PaneKindMilestone, UiText.PaneKindMerge });
            commitKindFilter.SelectedIndex = 0;
            commitKindFilter.Margin = new Padding(0);
            commitKindFilter.DrawItem += (sender, args) => PaintComboItem(commitKindFilter, args);
            commitKindFilter.SelectedIndexChanged += (sender, args) => { if (!updating) ApplyCommitFilter(null); };
            commitSearchBar.Controls.Add(commitSearchOuter, 0, 0);
            commitSearchBar.Controls.Add(commitKindFilter, 1, 0);
            commitLayout.Controls.Add(commitSearchBar, 0, 1);

            graph.RowTemplate.Height = 3 * Font.Height + 21;
            graph.Columns.Add(new DataGridViewTextBoxColumn { Width = 42, MinimumWidth = 28, SortMode = DataGridViewColumnSortMode.NotSortable });
            graph.Columns.Add(new DataGridViewTextBoxColumn { AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                SortMode = DataGridViewColumnSortMode.NotSortable });
            graph.CellValueNeeded += (sender, args) =>
            {
                if (args.ColumnIndex != 1 || args.RowIndex >= revisions.Count) return;
                var revision = revisions[args.RowIndex];
                args.Value = Title(revision) + Environment.NewLine + revision.Meta;
            };
            graph.CellToolTipTextNeeded += (sender, args) =>
            {
                if (args.RowIndex < 0 || args.RowIndex >= revisions.Count) return;
                var revision = revisions[args.RowIndex];
                args.ToolTipText = Title(revision) + Environment.NewLine + String.Join(" · ", revision.References) +
                    Environment.NewLine + revision.Meta +
                    Environment.NewLine + revision.Message;
            };
            graph.CellPainting += PaintRow;
            graph.Paint += PaintEmptyGraph;
            graph.SelectionChanged += (sender, args) => { if (!updating) ShowSelection(); };
            graph.CellDoubleClick += (sender, args) => { if (args.RowIndex >= 0 && preview.Enabled) OpenSelected(false); };
            graph.CellMouseDown += HandleGraphRightClick;
            BuildCommitContextMenu();
            graph.ContextMenuStrip = commitMenu;
            graphFrame = BorderFrame(graph, new Padding(0, 6, 0, 0));

            emptyCard = new Panel
            {
                Name = "emptyOnboardingCard",
                Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(16, 18, 16, 14), Visible = false
            };
            emptyCardLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1, RowCount = 4, Margin = new Padding(0)
            };
            emptyCardLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (var row = 0; row < 4; row++) emptyCardLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            emptyTitle.Font = boldFont;
            PaneTheme.ConfigureButton(emptyFirstCommit, true, () => theme);
            emptyFirstCommit.Enabled = false;
            emptyFirstCommit.Click += (sender, args) =>
            {
                if (openVersion != null && data != null) openVersion(DocumentPath, HistoryAction.Commit, null, null);
            };
            emptyCardLayout.Controls.Add(emptyTitle, 0, 0);
            emptyCardLayout.Controls.Add(emptyStep1, 0, 1);
            emptyCardLayout.Controls.Add(emptyStep2, 0, 2);
            emptyCardLayout.Controls.Add(emptyFirstCommit, 0, 3);
            emptyCard.Controls.Add(emptyCardLayout);
            emptyCard.Resize += (sender, args) => FitEmptyCardWidth();
            graphFrame.Controls.Add(emptyCard);
            emptyCard.BringToFront();

            conflictCard = new Panel
            {
                Name = "bindingConflictCard",
                Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(16, 18, 16, 14), Visible = false
            };
            conflictCardLayout = new TableLayoutPanel
            {
                Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1, RowCount = 3, Margin = new Padding(0)
            };
            conflictCardLayout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (var row = 0; row < 3; row++) conflictCardLayout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            conflictTitle.Font = boldFont;
            PaneTheme.ConfigureButton(conflictManage, true, () => theme);
            conflictManage.Enabled = false;
            conflictManage.Click += (sender, args) =>
            {
                var target = DocumentPath ?? requestedPath;
                if (openVersion != null && !String.IsNullOrEmpty(target))
                    openVersion(target, HistoryAction.ManageHistory, null, null);
            };
            conflictCardLayout.Controls.Add(conflictTitle, 0, 0);
            conflictCardLayout.Controls.Add(conflictHint, 0, 1);
            conflictCardLayout.Controls.Add(conflictManage, 0, 2);
            conflictCard.Controls.Add(conflictCardLayout);
            conflictCard.Resize += (sender, args) => FitConflictCardWidth();
            graphFrame.Controls.Add(conflictCard);
            conflictCard.BringToFront();
            commitLayout.Controls.Add(graphFrame, 0, 2);

            selectionActions = ButtonGrid(2, preview, compare);
            selectionActions.RowCount = 2;
            selectionActions.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            selectionActions.Margin = new Padding(0, 6, 0, 0);
            preview.Click += (sender, args) => OpenSelected(false);
            compare.Click += (sender, args) => OpenSelected(true);
            commitLayout.Controls.Add(selectionActions, 0, 3);

            status.MaximumSize = new Size(StatusWidth(), 0);
            commitLayout.Resize += (sender, args) => { FitStatusWidth(); FitActionColumns(); };
            commitLayout.Controls.Add(status, 0, 4);
            bodySplit.Panel2.Controls.Add(commitLayout);

            // Docking order: Fill first, then bottom-to-top Top docks.
            content.Controls.Add(bodySplit);
            content.Controls.Add(reviewToggleBar);
            content.Controls.Add(changesSplitter);
            content.Controls.Add(changesSection);
            content.Controls.Add(topPanel);
            content.Resize += (sender, args) =>
            {
                FitChangesHeavyWidth();
                UpdateChangesSectionHeight();
            };
            ApplyLayoutFromSettings(true);

            workingTimer.Tick += (sender, args) =>
            {
                if (!Visible || resolvingRevision || loading || UiThread.IsModalDialogOpen()) return;
                if (UiThread.IsUserActivelyTyping(3000))
                {
                    if (liveDiffTimer.Enabled)
                    {
                        liveDiffTimer.Stop();
                        liveDiffTimer.Start();
                    }
                    return;
                }
                RefreshTheme();
                UpdateWorkingState();
                PollReviewItems();
                PollLiveDiff();
            };
            liveDiffTimer.Tick += (sender, args) =>
            {
                liveDiffTimer.Stop();
                if (!Visible || resolvingRevision || loading || UiThread.IsModalDialogOpen() || !changesExpanded) return;
                if (UiThread.IsUserActivelyTyping(3000))
                {
                    liveDiffTimer.Start();
                    return;
                }
                RunDebouncedLiveDiff();
            };
            VisibleChanged += (sender, args) => { if (Visible) RefreshTheme(); };
            themePreferenceHandler = (sender, args) =>
            {
                if (IsDisposed || Disposing || !IsHandleCreated) return;
                try { BeginInvoke(new Action(RefreshTheme)); }
                catch (ObjectDisposedException) { }
                catch (InvalidOperationException) { }
            };
            SystemEvents.UserPreferenceChanged += themePreferenceHandler;

            hints.SetToolTip(refresh, UiText.PaneRefreshTip);
            hints.SetToolTip(compareLatest, UiText.PaneCompareLatestTip);
            hints.SetToolTip(importReview, UiText.PaneImportReviewTip);
            hints.SetToolTip(linkRemote, UiText.PaneLinkTip);
            hints.SetToolTip(fetchRemote, UiText.PaneFetchTip);
            hints.SetToolTip(pullRemote, UiText.PanePullTip);
            hints.SetToolTip(pushRemote, UiText.PanePushTip);
            hints.SetToolTip(acceptRevision, UiText.PaneAcceptTip);
            hints.SetToolTip(rejectRevision, UiText.PaneRejectTip);
            hints.SetToolTip(preview, UiText.PanePreviewTip);
            hints.SetToolTip(compare, UiText.PaneCompareTip);
            var reviewTip = UiText.PaneReviewToggleTip + " · " + UiText.PaneSwapSectionsTip;
            hints.SetToolTip(reviewToggleBar, reviewTip);
            hints.SetToolTip(commentsTitle, reviewTip);
            hints.SetToolTip(changesToggleBar, UiText.PaneChangesToggleTip);
            hints.SetToolTip(changesChevron, UiText.PaneChangesToggleTip);
            hints.SetToolTip(changesTitle, UiText.PaneChangesToggleTip);
            hints.SetToolTip(changesExpandHint, UiText.PaneChangesToggleTip);
            hints.SetToolTip(changesRefresh, UiText.PaneChangesRefreshTip);
            hints.SetToolTip(changesSplitter, UiText.PaneChangesSplitter);
            hints.SetToolTip(commitsHeading, UiText.PaneSwapSectionsTip);
            hints.SetToolTip(commitsHeader, UiText.PaneSwapSectionsTip);
            hints.SetToolTip(clearSearch, UiText.PaneClearSearch);

            loadingFrame.ReviewHeight = () => 0;
            loadingFrame.FooterHeight = () => 0;
            Controls.Add(loadingFrame);
            loadingFrame.BringToFront();
            PaneTheme.ConfigureScrollbars(comments, () => theme);
            PaneTheme.ConfigureScrollbars(graph, () => theme);
            PaneTheme.ConfigureScrollbars(filter, () => theme);
            PaneTheme.ConfigureScrollbars(reviewFilter, () => theme);
            PaneTheme.ConfigureScrollbars(commitKindFilter, () => theme);
            PaneTheme.ConfigureScrollbars(emptyCard, () => theme);
            PaneTheme.ConfigureScrollbars(conflictCard, () => theme);
            PaneTheme.ConfigureScrollbars(changesView, () => theme);
            ApplyTheme(theme);
            DialogLayout.UseCrispText(this);
            ApplyFontMetrics();
            ShowSelection();
            reloadFallback.Tick += (sender, args) => StartQueuedReload(reloadPendingGeneration);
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
            content.BackColor = theme.Canvas;
            content.ForeColor = theme.Ink;
            topPanel.BackColor = theme.Canvas;
            branch.ForeColor = theme.Ink;
            filename.ForeColor = theme.MutedInk;
            working.ForeColor = theme.ToneInk(workingTone);
            reminder.ForeColor = theme.ToneInk(reminderTone);
            remoteCard.BackColor = theme.CardBg;
            remoteHeaderRow.BackColor = theme.CardBg;
            remoteSyncRow.BackColor = theme.CardBg;
            remoteStatus.ForeColor = theme.ToneInk(remoteTone);
            oneDriveBanner.BackColor = theme.NoticeBg;
            oneDriveNotice.BackColor = theme.NoticeBg;
            oneDriveNotice.ForeColor = theme.NoticeFg;
            changesSection.BackColor = theme.Canvas;
            changesToggleBar.BackColor = theme.StripBg;
            changesChevron.BackColor = theme.StripBg;
            changesExpandHint.ForeColor = theme.MutedInk;
            changesTitle.ForeColor = ShouldEmphasizeChanges() ? theme.Ink : theme.MutedInk;
            changesHeavyBanner.BackColor = theme.NoticeBg;
            changesHeavyHint.BackColor = theme.NoticeBg;
            changesHeavyHint.ForeColor = theme.NoticeFg;
            changesFeedback.BackColor = theme.Canvas;
            changesBody.BackColor = theme.Canvas;
            changesFrame.BackColor = theme.Border;
            changesView.BackColor = theme.Surface;
            changesView.Invalidate();
            changesSplitter.BackColor = theme.Canvas;
            changesSplitter.Invalidate();
            reviewToggleBar.BackColor = theme.StripBg;
            reviewChevron.BackColor = theme.StripBg;
            reviewExpandHint.ForeColor = theme.MutedInk;
            var emphasize = reviewExpanded || allReviewItems.Count > 0 || totalComments > 0 || remainingRevisions > 0 ||
                (data != null && data.PendingMerge);
            commentsTitle.ForeColor = emphasize ? theme.Ink : theme.MutedInk;
            bodySplit.BackColor = theme.Splitter;
            bodySplit.Panel1.BackColor = theme.Canvas;
            bodySplit.Panel2.BackColor = theme.Canvas;
            reviewSection.BackColor = theme.Canvas;
            commentLayout.BackColor = theme.Canvas;
            commitLayout.BackColor = theme.Canvas;
            commitSearchBar.BackColor = theme.Canvas;
            commitSearchOuter.BackColor = theme.Border;
            commitSearchInner.BackColor = theme.Surface;
            commitSearch.BackColor = theme.Surface;
            commitSearch.ForeColor = theme.Ink;
            clearSearch.BackColor = theme.Surface;
            clearSearch.ForeColor = theme.MutedInk;
            commentsFrame.BackColor = theme.Border;
            graphFrame.BackColor = theme.Border;
            emptyCard.BackColor = theme.Surface;
            emptyCardLayout.BackColor = theme.Surface;
            emptyTitle.ForeColor = theme.Ink;
            emptyStep1.ForeColor = theme.MutedInk;
            emptyStep2.ForeColor = theme.MutedInk;
            conflictCard.BackColor = theme.Surface;
            conflictCardLayout.BackColor = theme.Surface;
            conflictTitle.ForeColor = theme.ErrorInk;
            conflictHint.ForeColor = theme.MutedInk;
            comments.BackColor = theme.Surface;
            comments.ForeColor = theme.Ink;
            reviewStatus.ForeColor = theme.MutedInk;
            commitsHeading.ForeColor = theme.Ink;
            status.ForeColor = statusIsError ? theme.ErrorInk : theme.MutedInk;

            filter.ApplyTheme(theme);
            reviewFilter.ApplyTheme(theme);
            commitKindFilter.ApplyTheme(theme);

            graph.BackgroundColor = theme.Surface;
            graph.GridColor = theme.GridLine;
            graph.DefaultCellStyle.BackColor = theme.Surface;
            graph.DefaultCellStyle.ForeColor = theme.Ink;
            graph.DefaultCellStyle.SelectionBackColor = theme.SelectionStrongBg;
            graph.DefaultCellStyle.SelectionForeColor = theme.SelectionStrongFg;

            PaneTheme.ApplyButtonColors(commit, theme, true);
            PaneTheme.ApplyButtonColors(emptyFirstCommit, theme, true);
            PaneTheme.ApplyButtonColors(conflictManage, theme, true);
            foreach (var button in new[] { refresh, changesRefresh, compareLatest, importReview, linkRemote, fetchRemote, pullRemote, pushRemote, acceptRevision, rejectRevision, preview, compare })
                PaneTheme.ApplyButtonColors(button, theme, false);

            PaneTheme.ApplyMenuTheme(commitMenu, theme);
            PaneTheme.ApplyToolTipTheme(hints, () => theme);
            loadingFrame.ApplyTheme(theme);
            ApplyControlScrollbars();
            Invalidate(true);
        }

        private void ApplyControlScrollbars()
        {
            PaneTheme.ApplyScrollbarTheme(comments, theme.IsDark);
            PaneTheme.ApplyScrollbarTheme(graph, theme.IsDark);
            PaneTheme.ApplyScrollbarTheme(filter, theme.IsDark);
            PaneTheme.ApplyScrollbarTheme(reviewFilter, theme.IsDark);
            PaneTheme.ApplyScrollbarTheme(commitKindFilter, theme.IsDark);
            PaneTheme.ApplyScrollbarTheme(emptyCard, theme.IsDark);
            PaneTheme.ApplyScrollbarTheme(conflictCard, theme.IsDark);
            PaneTheme.ApplyScrollbarTheme(changesView, theme.IsDark);
        }

        private void ApplySearchCueBanner()
        {
            if (commitSearch.IsDisposed || !commitSearch.IsHandleCreated) return;
            try { SendMessage(commitSearch.Handle, EM_SETCUEBANNER, (IntPtr)1, UiText.PaneSearchPlaceholder); }
            catch { }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            ApplyControlScrollbars();
            ApplySearchCueBanner();
        }

        private void PaintComboItem(ComboBox box, DrawItemEventArgs args)
        {
            var selected = (args.State & DrawItemState.Selected) != 0 && (args.State & DrawItemState.ComboBoxEdit) == 0;
            var bg = !box.Enabled ? theme.BtnDisabledBg : (selected ? theme.SelectionStrongBg : theme.Surface);
            var fg = !box.Enabled ? theme.BtnDisabledFg : (selected ? theme.SelectionStrongFg : theme.Ink);
            using (var brush = new SolidBrush(bg))
                args.Graphics.FillRectangle(brush, args.Bounds);
            if (args.Index >= 0 && args.Index < box.Items.Count)
            {
                var text = box.GetItemText(box.Items[args.Index]);
                var textBounds = new Rectangle(args.Bounds.X + 3, args.Bounds.Y, Math.Max(0, args.Bounds.Width - 6), args.Bounds.Height);
                TextRenderer.DrawText(args.Graphics, text, box.Font, textBounds, fg,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            }
        }

        protected override void OnFontChanged(EventArgs args)
        {
            base.OnFontChanged(args);
            if (boldFont != null)
            {
                var previous = boldFont;
                boldFont = new Font(Font, FontStyle.Bold);
                branch.Font = boldFont;
                commitsHeading.Font = boldFont;
                emptyTitle.Font = boldFont;
                conflictTitle.Font = boldFont;
                previous.Dispose();
                ApplyFontMetrics();
            }
        }

        private void ApplyFontMetrics()
        {
            var compactHeight = Font.Height + 10;
            var primaryHeight = Font.Height + 13;
            branch.Height = compactHeight;
            filename.Height = Font.Height + 4;
            working.MinimumSize = new Size(0, Font.Height + 4);
            remoteStatus.Height = compactHeight;
            reviewChevron.Width = Math.Max(14, Font.Height);
            reviewChevron.Height = Font.Height + 6;
            commentsTitle.Height = Font.Height + 6;
            reviewExpandHint.MinimumSize = new Size(0, Font.Height + 6);
            changesChevron.Width = Math.Max(14, Font.Height);
            changesChevron.Height = compactHeight;
            changesTitle.Height = compactHeight;
            changesExpandHint.MinimumSize = new Size(0, compactHeight);
            changesFeedback.Height = Font.Height + 6;
            changesView.Font = Font;
            changesView.InvalidateLayout();
            changesDesiredHeight = Math.Max(changesDesiredHeight, Math.Max(96, 8 * Font.Height + 48));
            reviewStatus.Height = compactHeight;
            commitsHeading.Height = Font.Height + 8;
            reviewFilter.ItemHeight = Font.Height + 4;
            filter.ItemHeight = Font.Height + 4;
            commitKindFilter.ItemHeight = Font.Height + 4;
            var comboChrome = SystemInformation.VerticalScrollBarWidth + 16;
            var reviewMax = Math.Max(TextRenderer.MeasureText(UiText.PaneFilterAll, Font).Width,
                Math.Max(TextRenderer.MeasureText(UiText.ReviewComment, Font).Width, TextRenderer.MeasureText(UiText.ReviewRevision, Font).Width));
            reviewFilter.Width = Math.Max(DialogLayout.ScaleWidth(72, Font), reviewMax + comboChrome);
            filter.Width = Math.Max(DialogLayout.ScaleWidth(126, Font), TextRenderer.MeasureText(UiText.PaneAllBranches, Font).Width + comboChrome + Font.Height);
            var kindMax = Math.Max(TextRenderer.MeasureText(UiText.PaneFilterAll, Font).Width,
                Math.Max(TextRenderer.MeasureText(UiText.PaneKindMilestone, Font).Width, TextRenderer.MeasureText(UiText.PaneKindMerge, Font).Width));
            commitKindFilter.Width = Math.Max(DialogLayout.ScaleWidth(84, Font), kindMax + comboChrome);
            commitSearchOuter.Height = compactHeight;
            commitSearchOuter.MinimumSize = new Size(80, compactHeight);
            comments.ItemHeight = 3 * Font.Height + 12;
            var rowHeight = 3 * Font.Height + 21;
            graph.RowTemplate.Height = rowHeight;
            foreach (DataGridViewRow row in graph.Rows) row.Height = rowHeight;
            foreach (var button in new[] { refresh, changesRefresh, linkRemote, acceptRevision, rejectRevision })
                button.MinimumSize = new Size(0, compactHeight);
            emptyFirstCommit.MinimumSize = new Size(0, primaryHeight);
            conflictManage.MinimumSize = new Size(0, primaryHeight);
            foreach (var button in new[] { commit, compareLatest, importReview, fetchRemote, pullRemote, pushRemote, preview, compare })
            {
                button.MinimumSize = new Size(0, primaryHeight);
                button.Height = primaryHeight;
            }
            FitOneDriveWidth();
            FitChangesHeavyWidth();
            UpdateChangesSectionHeight();
            FitEmptyCardWidth();
            FitConflictCardWidth();
            FitActionColumns();
        }

        private void FitActionColumns()
        {
            if (primaryActions != null && topPanel != null && topPanel.ClientSize.Width > 0)
            {
                var availHalf = (topPanel.ClientSize.Width - topPanel.Padding.Horizontal - 6) / 2;
                var needed = Math.Max(TextRenderer.MeasureText(compareLatest.Text, Font).Width,
                    TextRenderer.MeasureText(importReview.Text, Font).Width) + 22;
                var stack = needed > availHalf;
                if (stack != primaryStacked)
                {
                    primaryStacked = stack;
                    primaryActions.SuspendLayout();
                    if (stack)
                    {
                        primaryActions.SetCellPosition(compareLatest, new TableLayoutPanelCellPosition(0, 1));
                        primaryActions.SetColumnSpan(compareLatest, 2);
                        compareLatest.Margin = new Padding(0, 0, 0, 5);
                        primaryActions.SetCellPosition(importReview, new TableLayoutPanelCellPosition(0, 2));
                        primaryActions.SetColumnSpan(importReview, 2);
                        importReview.Margin = new Padding(0);
                    }
                    else
                    {
                        primaryActions.SetColumnSpan(compareLatest, 1);
                        primaryActions.SetColumnSpan(importReview, 1);
                        primaryActions.SetCellPosition(compareLatest, new TableLayoutPanelCellPosition(0, 1));
                        primaryActions.SetCellPosition(importReview, new TableLayoutPanelCellPosition(1, 1));
                        compareLatest.Margin = new Padding(0, 0, 3, 0);
                        importReview.Margin = new Padding(3, 0, 0, 0);
                    }
                    primaryActions.ResumeLayout(true);
                }
            }
            if (selectionActions != null && commitLayout != null && commitLayout.ClientSize.Width > 0)
            {
                var availHalf = (commitLayout.ClientSize.Width - commitLayout.Padding.Horizontal - 6) / 2;
                var needed = Math.Max(TextRenderer.MeasureText(preview.Text, Font).Width,
                    TextRenderer.MeasureText(compare.Text, Font).Width) + 22;
                var stack = needed > availHalf;
                if (stack != selectionStacked)
                {
                    selectionStacked = stack;
                    selectionActions.SuspendLayout();
                    if (stack)
                    {
                        selectionActions.SetCellPosition(preview, new TableLayoutPanelCellPosition(0, 0));
                        selectionActions.SetColumnSpan(preview, 2);
                        preview.Margin = new Padding(0, 0, 0, 5);
                        selectionActions.SetCellPosition(compare, new TableLayoutPanelCellPosition(0, 1));
                        selectionActions.SetColumnSpan(compare, 2);
                        compare.Margin = new Padding(0);
                    }
                    else
                    {
                        selectionActions.SetColumnSpan(preview, 1);
                        selectionActions.SetColumnSpan(compare, 1);
                        selectionActions.SetCellPosition(preview, new TableLayoutPanelCellPosition(0, 0));
                        selectionActions.SetCellPosition(compare, new TableLayoutPanelCellPosition(1, 0));
                        preview.Margin = new Padding(0, 0, 6, 0);
                        compare.Margin = new Padding(0);
                    }
                    selectionActions.ResumeLayout(true);
                }
            }
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                // Composite the child HWNDs together instead of exposing their individual first paints.
                parameters.ExStyle |= 0x02000000; // WS_EX_COMPOSITED
                return parameters;
            }
        }

        private void BuildCommitContextMenu()
        {
            var previewItem = new ToolStripMenuItem(UiText.PaneMenuPreview);
            previewItem.Click += (sender, args) => OpenSelected(false);
            var compareItem = new ToolStripMenuItem(UiText.PaneCompareCurrent);
            compareItem.Click += (sender, args) => OpenSelected(true);
            var summaryItem = new ToolStripMenuItem(UiText.PaneMenuSummary);
            summaryItem.Click += (sender, args) => RunSingleRevisionAction(HistoryAction.DiffSummary);
            var exportItem = new ToolStripMenuItem(UiText.PaneMenuExport);
            exportItem.Click += (sender, args) => RunSingleRevisionAction(HistoryAction.Export);
            var restoreItem = new ToolStripMenuItem(UiText.PaneMenuRestore);
            restoreItem.Click += (sender, args) => RunSingleRevisionAction(HistoryAction.Restore);
            var branchItem = new ToolStripMenuItem(UiText.PaneMenuBranch);
            branchItem.Click += (sender, args) => RunSingleRevisionAction(HistoryAction.CreateBranch);
            var tagItem = new ToolStripMenuItem(UiText.PaneMenuTag);
            tagItem.Click += (sender, args) => RunSingleRevisionAction(HistoryAction.CreateTag);
            var deleteTagItem = new ToolStripMenuItem(UiText.PaneMenuDeleteTag);
            deleteTagItem.Click += (sender, args) =>
            {
                var chosen = deleteTagItem.Tag as string;
                var selected = Selected();
                if (chosen != null && selected.Length == 1 && openVersion != null)
                    openVersion(DocumentPath, HistoryAction.DeleteTag, selected[0].Id, chosen);
            };

            commitMenu.Items.AddRange(new ToolStripItem[]
            {
                previewItem, compareItem, summaryItem, new ToolStripSeparator(),
                exportItem, restoreItem, branchItem, new ToolStripSeparator(),
                tagItem, deleteTagItem
            });
            commitMenu.Opening += (sender, args) =>
            {
                var selected = Selected();
                var count = selected.Length;
                if (loading || graphLoading || count == 0 || data == null)
                {
                    args.Cancel = true;
                    return;
                }
                var original = String.Equals(data.DocumentPath, data.HistoryPath, StringComparison.OrdinalIgnoreCase);
                var writable = original && data.CanResolveRevisions;
                previewItem.Enabled = count == 1;
                compareItem.Text = count == 2 ? UiText.PaneCompareSelected : UiText.PaneCompareCurrent;
                compareItem.Enabled = count == 1 || count == 2;
                summaryItem.Enabled = count == 1;
                exportItem.Enabled = count == 1;
                restoreItem.Enabled = count == 1 && writable;
                branchItem.Enabled = count == 1 && writable;
                tagItem.Enabled = count == 1 && writable;
                deleteTagItem.DropDownItems.Clear();
                deleteTagItem.Tag = null;
                var tags = count == 1 ? MilestoneTags(selected[0]) : new string[0];
                if (tags.Length == 0 || !writable)
                {
                    deleteTagItem.Text = UiText.PaneMenuDeleteTag;
                    deleteTagItem.Enabled = false;
                }
                else if (tags.Length == 1)
                {
                    deleteTagItem.Text = UiText.PaneMenuDeleteTag + "「" + tags[0] + "」";
                    deleteTagItem.Tag = tags[0];
                    deleteTagItem.Enabled = true;
                }
                else
                {
                    deleteTagItem.Text = UiText.PaneMenuDeleteTag;
                    deleteTagItem.Enabled = true;
                    var revisionId = selected[0].Id;
                    foreach (var tag in tags)
                    {
                        var tagName = tag;
                        var sub = new ToolStripMenuItem(tagName);
                        sub.Click += (s, e) =>
                        {
                            if (openVersion != null) openVersion(DocumentPath, HistoryAction.DeleteTag, revisionId, tagName);
                        };
                        deleteTagItem.DropDownItems.Add(sub);
                    }
                }
            };
        }

        private void HandleGraphRightClick(object sender, DataGridViewCellMouseEventArgs args)
        {
            if (args.Button != MouseButtons.Right || args.RowIndex < 0 || args.RowIndex >= revisions.Count) return;
            if (!graph.Rows[args.RowIndex].Selected)
            {
                graph.ClearSelection();
                graph.CurrentCell = graph.Rows[args.RowIndex].Cells[1];
                graph.Rows[args.RowIndex].Selected = true;
            }
        }

        private void RunSingleRevisionAction(HistoryAction action)
        {
            var selected = Selected();
            if (selected.Length != 1 || openVersion == null) return;
            openVersion(DocumentPath, action, selected[0].Id, null);
        }

        private void ToggleReviewExpanded()
        {
            if (suppressReviewClickAfterDrag)
            {
                suppressReviewClickAfterDrag = false;
                return;
            }
            if (!reviewItemsCurrent && lastReviewError != null)
            {
                lastReviewError = null;
                ReloadComments();
                return;
            }
            reviewUserExpanded = !reviewExpanded;
            reviewExpansionInitialized = true;
            SetReviewExpanded(!reviewExpanded);
            if (reviewExpanded && reviewItemsDeferred)
                ReloadComments();
        }

        private void UpdateReviewExpansion()
        {
            var merging = data != null && data.PendingMerge;
            var hasItems = allReviewItems.Count > 0 || totalComments > 0 || remainingRevisions > 0;
            var hasFeedback = !String.IsNullOrEmpty(reviewStatus.Text);
            var autoExpand = merging || hasFeedback ||
                (hasItems && totalComments + remainingRevisions <= AutoExpandRevisionLimit);
            if (reviewUserExpanded.HasValue)
            {
                SetReviewExpanded(reviewUserExpanded.Value);
            }
            else if (!reviewExpansionInitialized || merging)
            {
                reviewExpansionInitialized = true;
                SetReviewExpanded(autoExpand);
            }
            else
            {
                SetReviewExpanded(reviewExpanded);
            }
        }

        private Panel BorderFrame(Control inner, Padding margin)
        {
            var frame = new Panel
            {
                Dock = DockStyle.Fill, BackColor = theme.Border, Padding = new Padding(1), Margin = margin
            };
            frame.Controls.Add(inner);
            return frame;
        }

        private void PaintReviewChevron(object sender, PaintEventArgs args)
        {
            args.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var cx = reviewChevron.Width / 2f;
            var cy = reviewChevron.Height / 2f;
            var r = Math.Max(3.5f, Font.Height * 0.22f);
            var emphasize = reviewExpanded || allReviewItems.Count > 0 || totalComments > 0 || remainingRevisions > 0 ||
                (data != null && data.PendingMerge);
            using (var brush = new SolidBrush(emphasize ? theme.Ink : theme.MutedInk))
            {
                PointF[] points = reviewExpanded
                    ? new[] { new PointF(cx - r, cy - r * 0.5f), new PointF(cx + r, cy - r * 0.5f), new PointF(cx, cy + r * 0.75f) }
                    : new[] { new PointF(cx - r * 0.5f, cy - r), new PointF(cx + r * 0.75f, cy), new PointF(cx - r * 0.5f, cy + r) };
                args.Graphics.FillPolygon(brush, points);
            }
        }

        internal string SectionOrder { get { return historyOrder; } }
        internal int ReviewSplitPercent { get { return historySplit; } }
        internal bool IsReviewExpanded { get { return reviewExpanded; } }
        internal bool IsChangesExpanded { get { return changesExpanded; } }
        internal bool IsChangesVisible { get { return changesSection.Visible; } }
        internal bool IsChangesHeavy { get { return changesHeavy; } }
        internal bool IsChangesHeavyHintVisible { get { return changesHeavyBanner.Visible && changesHeavy; } }
        internal bool IsChangesHintVisible { get { return changesHeavyBanner.Visible; } }
        internal bool IsChangesManualOnly { get { return changesManualOnly; } }
        internal string ChangesHintText { get { return changesHeavyBanner.Visible ? changesHeavyHint.Text : ""; } }
        internal string ChangesTitleText { get { return changesTitle.Text; } }
        internal DiffBlocksView ChangesView { get { return changesView; } }

        internal void ApplyLayoutFromSettings(bool force = true)
        {
            string nextOrder;
            int nextSplit;
            SharedSettings.ReadHistoryLayout(out nextOrder, out nextSplit);
            var changed = force || nextOrder != historyOrder || nextSplit != historySplit;
            historyOrder = nextOrder;
            historySplit = nextSplit;
            if (!changed) return;
            MountSections();
        }

        internal void SwapSections()
        {
            historyOrder = historyOrder == "commits-first" ? "review-first" : "commits-first";
            MountSections();
            SharedSettings.SavePaneLayout(historyOrder: historyOrder);
        }

        internal void SetReviewSplitPercent(int percent, bool persist = true)
        {
            historySplit = AppSettings.ClampPaneSplit(percent, AppSettings.DefaultHistorySplit);
            if (reviewExpanded) AdjustSplitter();
            if (persist) SharedSettings.SavePaneLayout(historySplit: historySplit);
        }

        private static void DrawHeaderGripDots(Graphics g, int left, int centerY, Color color)
        {
            var saved = g.Save();
            g.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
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

        private void SetHistoryHeaderHover(bool isReview, bool hovered)
        {
            if (isReview)
            {
                if (hoverReviewHeader == hovered) return;
                hoverReviewHeader = hovered;
                reviewToggleBar.Invalidate();
            }
            else
            {
                if (hoverCommitsHeader == hovered) return;
                hoverCommitsHeader = hovered;
                commitsHeading.Invalidate();
            }
        }

        private void SetHistoryDropHint(bool active)
        {
            if (headerDragDropHint == active) return;
            headerDragDropHint = active;
            reviewToggleBar.Invalidate();
            commitsHeading.Invalidate();
            commitsHeader.Invalidate();
            bodySplit.Invalidate();
        }

        private void AttachHeaderDrag(Control surface, bool isReview, Cursor restingCursor)
        {
            surface.MouseEnter += (sender, args) => SetHistoryHeaderHover(isReview, true);
            surface.MouseLeave += (sender, args) =>
            {
                if (!draggingSectionHeader) SetHistoryHeaderHover(isReview, false);
            };
            surface.MouseDown += (sender, args) =>
            {
                if (args.Button != MouseButtons.Left) return;
                draggingSectionHeader = true;
                draggedSectionIsReview = isReview;
                suppressReviewClickAfterDrag = false;
                headerDragStartScreen = Control.MousePosition;
            };
            surface.MouseMove += (sender, args) =>
            {
                if (!draggingSectionHeader) return;
                if ((Control.MouseButtons & MouseButtons.Left) == 0)
                {
                    draggingSectionHeader = false;
                    SetHistoryDropHint(false);
                    if (surface.Cursor != restingCursor) surface.Cursor = restingCursor;
                    return;
                }
                var deltaY = Control.MousePosition.Y - headerDragStartScreen.Y;
                var isTop = (draggedSectionIsReview && historyOrder == "review-first") ||
                            (!draggedSectionIsReview && historyOrder == "commits-first");
                SetHistoryDropHint((isTop && deltaY >= 4) || (!isTop && deltaY <= -4));
                if (Math.Abs(deltaY) >= 5)
                {
                    if (surface.Cursor != Cursors.SizeNS) surface.Cursor = Cursors.SizeNS;
                    if (draggedSectionIsReview) suppressReviewClickAfterDrag = true;
                }
                if ((isTop && deltaY >= 18) || (!isTop && deltaY <= -18))
                {
                    if (draggedSectionIsReview) suppressReviewClickAfterDrag = true;
                    headerDragStartScreen = Control.MousePosition;
                    SetHistoryDropHint(false);
                    SwapSections();
                    try { surface.Capture = true; } catch { }
                }
            };
            Action cancelHeaderDrag = () =>
            {
                if (!draggingSectionHeader) return;
                draggingSectionHeader = false;
                SetHistoryDropHint(false);
                if (surface.Cursor != restingCursor) surface.Cursor = restingCursor;
            };
            surface.MouseUp += (sender, args) => cancelHeaderDrag();
            surface.MouseCaptureChanged += (sender, args) => { if (!surface.Capture) cancelHeaderDrag(); };
        }

        private void SetReviewExpanded(bool expanded)
        {
            reviewExpanded = expanded;
            reviewFilter.Visible = expanded;
            reviewExpandHint.Visible = !expanded;
            var emphasize = expanded || allReviewItems.Count > 0 || totalComments > 0 || remainingRevisions > 0 ||
                (data != null && data.PendingMerge);
            commentsTitle.ForeColor = emphasize ? theme.Ink : theme.MutedInk;
            reviewChevron.Invalidate();
            MountSections();
        }

        private void MountSections()
        {
            if (content == null || bodySplit == null || topPanel == null || reviewToggleBar == null) return;
            content.SuspendLayout();
            bodySplit.SuspendLayout();
            reviewSection.SuspendLayout();
            try
            {
                var first = historyOrder == "commits-first" ? (Control)commitLayout : reviewSection;
                var second = historyOrder == "commits-first" ? (Control)reviewSection : commitLayout;
                if (bodySplit.Panel1.Controls.Count != 1 || !ReferenceEquals(bodySplit.Panel1.Controls[0], first) ||
                    bodySplit.Panel2.Controls.Count != 1 || !ReferenceEquals(bodySplit.Panel2.Controls[0], second))
                {
                    bodySplit.Panel1.Controls.Clear();
                    bodySplit.Panel2.Controls.Clear();
                    bodySplit.Panel1.Controls.Add(first);
                    bodySplit.Panel2.Controls.Add(second);
                }

                if (reviewExpanded)
                {
                    if (!ReferenceEquals(reviewToggleBar.Parent, reviewSection))
                    {
                        if (reviewToggleBar.Parent != null) reviewToggleBar.Parent.Controls.Remove(reviewToggleBar);
                        reviewSection.Controls.Add(reviewToggleBar);
                    }
                    reviewToggleBar.Dock = DockStyle.Top;
                    reviewSection.Controls.SetChildIndex(commentLayout, 0);
                    reviewSection.Controls.SetChildIndex(reviewToggleBar, 1);
                    OrderContentControls();

                    bodySplit.Panel1Collapsed = false;
                    bodySplit.Panel2Collapsed = false;
                }
                else
                {
                    if (!ReferenceEquals(reviewToggleBar.Parent, content))
                    {
                        if (reviewToggleBar.Parent != null) reviewToggleBar.Parent.Controls.Remove(reviewToggleBar);
                        content.Controls.Add(reviewToggleBar);
                    }
                    reviewToggleBar.Dock = historyOrder == "commits-first" ? DockStyle.Bottom : DockStyle.Top;
                    OrderContentControls();

                    if (historyOrder == "commits-first")
                    {
                        bodySplit.Panel1Collapsed = false;
                        bodySplit.Panel2Collapsed = true;
                    }
                    else
                    {
                        bodySplit.Panel2Collapsed = false;
                        bodySplit.Panel1Collapsed = true;
                    }
                }
            }
            finally
            {
                reviewSection.ResumeLayout(true);
                bodySplit.ResumeLayout(true);
                content.ResumeLayout(true);
            }
            if (reviewExpanded) AdjustSplitter();
        }

        private void OrderContentControls()
        {
            if (content == null || bodySplit == null || topPanel == null) return;
            content.Controls.SetChildIndex(bodySplit, 0);
            var nextIndex = 1;
            if (reviewToggleBar != null && ReferenceEquals(reviewToggleBar.Parent, content))
            {
                content.Controls.SetChildIndex(reviewToggleBar, nextIndex);
                nextIndex++;
            }
            if (changesSplitter != null && ReferenceEquals(changesSplitter.Parent, content))
            {
                content.Controls.SetChildIndex(changesSplitter, nextIndex);
                nextIndex++;
            }
            if (changesSection != null && ReferenceEquals(changesSection.Parent, content))
                content.Controls.SetChildIndex(changesSection, nextIndex);
            content.Controls.SetChildIndex(topPanel, content.Controls.Count - 1);
        }

        private bool ShouldEmphasizeChanges()
        {
            if (changesExpanded || changesHeavyUnsaved) return true;
            return changesSummary != null && !changesSummary.Unchanged;
        }

        private void PaintChangesChevron(object sender, PaintEventArgs args)
        {
            args.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            var cx = changesChevron.Width / 2f;
            var cy = changesChevron.Height / 2f;
            var r = Math.Max(3.5f, Font.Height * 0.22f);
            using (var brush = new SolidBrush(ShouldEmphasizeChanges() ? theme.Ink : theme.MutedInk))
            {
                PointF[] points = changesExpanded
                    ? new[] { new PointF(cx - r, cy - r * 0.5f), new PointF(cx + r, cy - r * 0.5f), new PointF(cx, cy + r * 0.75f) }
                    : new[] { new PointF(cx - r * 0.5f, cy - r), new PointF(cx + r * 0.75f, cy), new PointF(cx - r * 0.5f, cy + r) };
                args.Graphics.FillPolygon(brush, points);
            }
        }

        private void PaintChangesSplitter(object sender, PaintEventArgs args)
        {
            if (!changesSplitter.Visible) return;
            var rect = changesSplitter.ClientRectangle;
            if (rect.Width <= 0 || rect.Height <= 0) return;
            var y = rect.Y + rect.Height / 2;
            var gripWidth = Math.Min(32, Math.Max(16, rect.Width / 6));
            var x = rect.X + (rect.Width - gripWidth) / 2;
            using (var pen = new Pen(theme.Border, 1.4f))
                args.Graphics.DrawLine(pen, x, y, x + gripWidth, y);
        }

        private void FitChangesHeavyWidth()
        {
            if (changesSection == null || changesHeavyBanner == null) return;
            var available = Math.Max(120, changesSection.ClientSize.Width - changesHeavyBanner.Padding.Horizontal - 4);
            if (changesHeavyHint.MaximumSize.Width != available)
                changesHeavyHint.MaximumSize = new Size(available, 0);
        }

        private int ClampChangesHeight(int desired)
        {
            var minBody = Math.Max(72, 4 * Font.Height + 24);
            var maxBody = 320;
            if (content != null && content.ClientSize.Height > 0)
            {
                var topH = topPanel == null ? 0 : topPanel.Height;
                var available = content.ClientSize.Height - topH - 160;
                maxBody = Math.Max(minBody, available);
            }
            return Math.Max(minBody, Math.Min(maxBody, desired));
        }

        private void UpdateChangesSectionHeight()
        {
            if (changesSection == null) return;
            if (!changesSection.Visible)
            {
                if (changesSplitter.Visible) changesSplitter.Visible = false;
                return;
            }
            FitChangesHeavyWidth();
            var headerH = Math.Max(changesToggleBar.PreferredSize.Height,
                Math.Max(changesChevron.Height, changesRefresh.MinimumSize.Height) + changesToggleBar.Padding.Vertical);
            var heavyH = changesHeavyBanner.Visible
                ? Math.Max(changesHeavyHint.PreferredSize.Height + changesHeavyBanner.Padding.Vertical, Font.Height + 8)
                : 0;
            var feedbackH = changesFeedback.Visible ? changesFeedback.Height : 0;
            changesBody.Visible = changesExpanded;
            changesSplitter.Visible = changesExpanded;
            var targetHeight = headerH + heavyH + feedbackH + (changesExpanded ? ClampChangesHeight(changesDesiredHeight) : 0);
            if (changesSection.Height != targetHeight) changesSection.Height = targetHeight;
            changesHeavyBanner.Height = heavyH;
            changesToggleBar.Height = headerH;
            changesChevron.Invalidate();
        }

        private bool ApplyChangesHintState(bool heavy, bool heavyUnsaved, bool manualOnly)
        {
            var nextVisible = heavy || manualOnly;
            var nextText = heavy ? UiText.PaneChangesHeavyHint : (manualOnly ? UiText.PaneChangesManualHint : "");
            var changed = changesHeavy != heavy || changesHeavyUnsaved != heavyUnsaved ||
                changesManualOnly != manualOnly || changesHeavyBanner.Visible != nextVisible ||
                (nextVisible && changesHeavyHint.Text != nextText);
            changesHeavy = heavy;
            changesHeavyUnsaved = heavyUnsaved;
            changesManualOnly = manualOnly;
            if (nextVisible && changesHeavyHint.Text != nextText)
            {
                changesHeavyHint.Text = nextText;
                SetTipIfChanged(changesHeavyHint, nextText);
            }
            if (changesHeavyBanner.Visible != nextVisible)
                changesHeavyBanner.Visible = nextVisible;
            if (changed)
            {
                UpdateChangesHeader(changesSummary);
                UpdateChangesSectionHeight();
            }
            return changed;
        }

        private void SetChangesExpanded(bool expanded)
        {
            changesExpanded = expanded;
            changesExpandHint.Visible = !expanded;
            UpdateChangesHeader(changesSummary);
            UpdateChangesSectionHeight();
        }

        internal bool ShouldToggleChangesAtClientPoint(Point barClientPoint)
        {
            if (changesRefresh != null && changesRefresh.Visible)
            {
                var padded = Rectangle.Inflate(changesRefresh.Bounds, 3, 4);
                if (padded.Contains(barClientPoint)) return false;
            }
            return true;
        }

        internal bool ShouldToggleReviewAtClientPoint(Point barClientPoint)
        {
            if (reviewFilter != null && reviewFilter.Visible)
            {
                var padded = Rectangle.Inflate(reviewFilter.Bounds, 3, 4);
                if (padded.Contains(barClientPoint)) return false;
            }
            return true;
        }

        private void ToggleChangesExpanded()
        {
            changesUserExpanded = !changesExpanded;
            changesExpansionInitialized = true;
            SetChangesExpanded(!changesExpanded);
            if (changesExpanded && changesSummary == null && !changesLoading && data != null && data.LoadWorkingDiffAsync != null && !data.PendingMerge)
            {
                var pending = RefreshWorkingDiffAsync(false, false, false);
            }
        }

        private void HideChangesSection()
        {
            liveDiffTimer.Stop();
            ++liveDiffGeneration;
            changesLoading = false;
            changesManualLoading = false;
            changesSummary = null;
            changesHeavy = false;
            changesHeavyUnsaved = false;
            changesManualOnly = false;
            lastLiveDiffSaved = null;
            lastLiveDiffSignature = null;
            pendingLiveDiffSignature = null;
            changesHeavyBanner.Visible = false;
            changesFeedback.Visible = false;
            changesFeedback.Text = "";
            changesSection.Visible = false;
            changesSplitter.Visible = false;
            changesBody.Visible = false;
            changesRefresh.Enabled = false;
        }

        private void UpdateChangesHeader(DiffSummary summary)
        {
            string text;
            if (summary == null)
            {
                text = UiText.PaneChangesTitle;
            }
            else if (summary.Unchanged)
            {
                text = UiText.Format(UiText.PaneChangesTitleDetail, UiText.PaneChangesClean);
            }
            else
            {
                var detail = !String.IsNullOrWhiteSpace(summary.Glance) ? summary.Glance : (summary.Subtitle ?? "");
                text = String.IsNullOrEmpty(detail)
                    ? UiText.PaneChangesTitle
                    : UiText.Format(UiText.PaneChangesTitleDetail, detail);
            }
            if (changesTitle.Text != text) changesTitle.Text = text;
            var tip = text == UiText.PaneChangesTitle
                ? UiText.PaneChangesToggleTip
                : text + Environment.NewLine + UiText.PaneChangesToggleTip;
            if (changesHeavy)
                tip = tip + Environment.NewLine + UiText.PaneChangesHeavyHint;
            else if (changesManualOnly || !changesExpanded)
                tip = tip + Environment.NewLine + UiText.PaneChangesManualHint;
            SetTipIfChanged(changesTitle, tip);
            SetTipIfChanged(changesToggleBar, tip);
            SetTipIfChanged(changesExpandHint, tip);
            changesTitle.ForeColor = ShouldEmphasizeChanges() ? theme.Ink : theme.MutedInk;
            changesChevron.Invalidate();
        }

        private static DiffBlock[] ChangesBlocksForSummary(DiffSummary summary)
        {
            if (summary == null) return new DiffBlock[0];
            if (summary.Unchanged)
            {
                return new[]
                {
                    new DiffBlock
                    {
                        Kind = "note",
                        Spans = new[] { new DiffSpan { Op = "eq", Text = UiText.PaneChangesClean } }
                    }
                };
            }
            var blocks = DiffSummaryDialog.EffectiveBlocks(summary);
            if (blocks.Length == 1 && blocks[0] != null && blocks[0].Kind == "note" &&
                (blocks[0].Spans == null || blocks[0].Spans.Length == 0 || String.IsNullOrEmpty(blocks[0].Spans[0].Text)))
            {
                var fallback = !String.IsNullOrWhiteSpace(summary.Subtitle) ? summary.Subtitle : (summary.Glance ?? "");
                if (!String.IsNullOrEmpty(fallback))
                {
                    return new[]
                    {
                        new DiffBlock
                        {
                            Kind = "note",
                            Spans = new[] { new DiffSpan { Op = "eq", Text = fallback } }
                        }
                    };
                }
            }
            return blocks;
        }

        private void ApplyWorkingDiffSummary(DiffSummary summary, bool preserveScroll)
        {
            changesSummary = summary;
            changesFeedback.Visible = false;
            changesFeedback.Text = "";
            changesView.UpdateBlocks(ChangesBlocksForSummary(summary), summary == null ? 0 : summary.OmittedBlocks, preserveScroll);
            UpdateChangesHeader(summary);
            if (changesUserExpanded.HasValue)
            {
                SetChangesExpanded(changesUserExpanded.Value);
            }
            else if (!changesExpansionInitialized)
            {
                changesExpansionInitialized = true;
                var defaultExpanded = summary != null && summary.HasHead && !summary.Unchanged;
                SetChangesExpanded(defaultExpanded);
            }
            else
            {
                SetChangesExpanded(changesExpanded);
            }
        }

        private void HandleChangesBlockActivated(DiffBlock block, int displayIndex)
        {
            if (data == null || data.NavigateDiffBlock == null || block == null) return;
            DiffJumpResult result;
            try { result = data.NavigateDiffBlock(block, displayIndex); }
            catch (Exception error) { result = DiffJumpResult.Failure(error.Message); }
            if (result != null && !String.IsNullOrEmpty(result.Message))
            {
                changesFeedback.Text = result.Message;
                changesFeedback.ForeColor = (!result.Ok || result.IsWarning) ? theme.ErrorInk : theme.Accent;
                SetTipIfChanged(changesFeedback, result.Message);
                changesFeedback.Visible = true;
            }
            else
            {
                changesFeedback.Visible = false;
                changesFeedback.Text = "";
            }
            UpdateChangesSectionHeight();
        }

        private LiveDiffProbe TryProbeLiveDiff(HistoryPaneData request)
        {
            if (request == null || request.ProbeLiveDiff == null) return null;
            try { return request.ProbeLiveDiff(); }
            catch (COMException) { return null; }
            catch (InvalidComObjectException) { return null; }
        }

        internal void PollLiveDiffNow()
        {
            PollLiveDiff();
        }

        internal Task RefreshWorkingDiffNowAsync(bool manual = false, bool preserveScroll = true)
        {
            return RefreshWorkingDiffAsync(manual, preserveScroll, manual);
        }

        private void PollLiveDiff()
        {
            var request = data;
            if (request == null || request.LoadWorkingDiffAsync == null || request.PendingMerge)
                return;
            if (UiThread.IsUserActivelyTyping(3000))
            {
                if (liveDiffTimer.Enabled)
                {
                    liveDiffTimer.Stop();
                    liveDiffTimer.Start();
                }
                return;
            }
            var probe = TryProbeLiveDiff(request);
            if (probe == null || !probe.Available)
            {
                pendingLiveDiffSignature = null;
                liveDiffTimer.Stop();
                ApplyChangesHintState(false, false, true);
                return;
            }

            var heavy = probe.HeavyForAutoXml;
            var heavyUnsaved = heavy && !probe.Saved;
            ApplyChangesHintState(heavy, heavyUnsaved, false);

            var prevSaved = lastLiveDiffSaved;
            lastLiveDiffSaved = probe.Saved;

            if (heavyUnsaved)
            {
                pendingLiveDiffSignature = null;
                liveDiffTimer.Stop();
                return;
            }

            // Refresh immediately when Word transitions from unsaved to saved.
            if (probe.Saved && prevSaved.HasValue && !prevSaved.Value)
            {
                pendingLiveDiffSignature = null;
                liveDiffTimer.Stop();
                var pending = RefreshWorkingDiffAsync(false, true, true);
                return;
            }

            if (heavy || !changesExpanded || changesLoading)
            {
                if (heavy || !changesExpanded)
                {
                    pendingLiveDiffSignature = null;
                    liveDiffTimer.Stop();
                }
                return;
            }

            if (!String.IsNullOrEmpty(probe.Signature) && String.Equals(probe.Signature, lastLiveDiffSignature, StringComparison.Ordinal))
            {
                pendingLiveDiffSignature = null;
                liveDiffTimer.Stop();
                return;
            }

            if (!String.Equals(pendingLiveDiffSignature, probe.Signature, StringComparison.Ordinal) || !liveDiffTimer.Enabled)
            {
                pendingLiveDiffSignature = probe.Signature;
                liveDiffTimer.Stop();
                liveDiffTimer.Start();
            }
        }

        private void RunDebouncedLiveDiff()
        {
            var request = data;
            if (request == null || request.LoadWorkingDiffAsync == null || request.PendingMerge || changesLoading)
                return;
            var probe = TryProbeLiveDiff(request);
            if (probe == null || !probe.Available)
            {
                ApplyChangesHintState(false, false, true);
                return;
            }
            if (probe.HeavyForAutoXml)
            {
                ApplyChangesHintState(true, !probe.Saved, false);
                if (!probe.Saved) return;
            }
            if (!String.IsNullOrEmpty(probe.Signature) && String.Equals(probe.Signature, lastLiveDiffSignature, StringComparison.Ordinal))
            {
                pendingLiveDiffSignature = null;
                return;
            }
            var pending = RefreshWorkingDiffAsync(false, true, false);
        }

        private async Task RefreshWorkingDiffAsync(bool manual, bool preserveScroll, bool forceReload)
        {
            UiThread.EnsureContext();
            var request = data;
            if (request == null || request.LoadWorkingDiffAsync == null || request.PendingMerge)
            {
                HideChangesSection();
                return;
            }
            liveDiffTimer.Stop();
            pendingLiveDiffSignature = null;
            if (!changesSection.Visible) changesSection.Visible = true;
            // Keep changesRefresh enabled while visible so rapid clicks / double-clicks never fall
            // through a disabled child HWND onto changesToggleBar and flip the collapse state.
            changesRefresh.Enabled = true;
            if (manual)
            {
                changesFeedback.Visible = false;
                changesFeedback.Text = "";
            }

            var probe = TryProbeLiveDiff(request);
            if (probe == null || !probe.Available)
            {
                ApplyChangesHintState(false, false, true);
            }
            else
            {
                lastLiveDiffSaved = probe.Saved;
                var heavy = probe.HeavyForAutoXml;
                var heavyUnsaved = heavy && !probe.Saved;
                ApplyChangesHintState(heavy, heavyUnsaved, false);
                if (heavyUnsaved && !manual)
                {
                    UpdateChangesHeader(changesSummary);
                    if (changesUserExpanded.HasValue)
                    {
                        SetChangesExpanded(changesUserExpanded.Value);
                    }
                    else if (!changesExpansionInitialized)
                    {
                        changesExpansionInitialized = true;
                        SetChangesExpanded(changesSummary != null && changesSummary.HasHead && !changesSummary.Unchanged);
                    }
                    else
                    {
                        SetChangesExpanded(changesExpanded);
                    }
                    changesRefresh.Enabled = true;
                    return;
                }
                if (!manual && !forceReload && !String.IsNullOrEmpty(probe.Signature) &&
                    String.Equals(probe.Signature, lastLiveDiffSignature, StringComparison.Ordinal))
                {
                    UpdateChangesSectionHeight();
                    changesRefresh.Enabled = true;
                    return;
                }
            }

            var reloadGen = reloadGeneration;
            var generation = ++liveDiffGeneration;
            var signatureAtStart = probe == null ? null : probe.Signature;
            changesLoading = true;
            changesManualLoading = manual;
            if (manual || changesSummary == null)
            {
                changesTitle.Text = UiText.PaneChangesLoading;
                SetTipIfChanged(changesTitle, UiText.PaneChangesToggleTip);
                SetTipIfChanged(changesToggleBar, UiText.PaneChangesToggleTip);
            }
            UpdateChangesSectionHeight();
            try
            {
                var summary = await request.LoadWorkingDiffAsync(manual);
                if (!CurrentLoad(reloadGen) || generation != liveDiffGeneration || data != request) return;
                if (summary != null)
                {
                    if (signatureAtStart != null) lastLiveDiffSignature = signatureAtStart;
                    ApplyWorkingDiffSummary(summary, preserveScroll);
                }
                else
                {
                    UpdateChangesHeader(changesSummary);
                    UpdateChangesSectionHeight();
                }
            }
            catch (Exception error)
            {
                if (!CurrentLoad(reloadGen) || generation != liveDiffGeneration || data != request) return;
                AppPaths.LogError("live working diff: " + error);
                UpdateChangesHeader(changesSummary);
                UpdateChangesSectionHeight();
            }
            finally
            {
                if (CurrentLoad(reloadGen) && generation == liveDiffGeneration && data == request)
                {
                    changesLoading = false;
                    changesManualLoading = false;
                    changesRefresh.Enabled = changesSection.Visible;
                }
            }
        }

        private void PaintBodySplitter(object sender, PaintEventArgs args)
        {
            if (bodySplit.Panel1Collapsed || bodySplit.Panel2Collapsed) return;
            var rect = bodySplit.SplitterRectangle;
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

        private void UpdateSplitterRatioFromDistance()
        {
            if (bodySplit.Panel1Collapsed || bodySplit.Panel2Collapsed) return;
            var usable = bodySplit.Height - bodySplit.SplitterWidth;
            if (usable <= 40) return;
            var topPct = (int)Math.Round(bodySplit.SplitterDistance * 100.0 / usable);
            var reviewPct = historyOrder == "commits-first" ? (100 - topPct) : topPct;
            historySplit = AppSettings.ClampPaneSplit(reviewPct, AppSettings.DefaultHistorySplit);
        }

        private void PersistCurrentSplitterRatio()
        {
            UpdateSplitterRatioFromDistance();
            SharedSettings.SavePaneLayout(historySplit: historySplit);
        }

        private void AdjustSplitter()
        {
            if (bodySplit.Panel1Collapsed || bodySplit.Panel2Collapsed || !bodySplit.Visible) return;
            var total = bodySplit.Height;
            var usable = total - bodySplit.SplitterWidth;
            var minReview = 76;
            var minCommits = 140;
            var min1 = historyOrder == "commits-first" ? minCommits : minReview;
            var min2 = historyOrder == "commits-first" ? minReview : minCommits;
            if (usable <= 40) return;
            if (usable < min1 + min2)
            {
                min1 = Math.Max(24, usable * 34 / 100);
                min2 = Math.Max(24, usable - min1);
            }
            adjustingSplitter = true;
            try
            {
                bodySplit.Panel1MinSize = 0;
                bodySplit.Panel2MinSize = 0;
                var topPct = historyOrder == "commits-first" ? (100 - historySplit) : historySplit;
                var desired = usable * topPct / 100;
                var clamped = Math.Max(min1, Math.Min(usable - min2, desired));
                bodySplit.SplitterDistance = clamped;
                bodySplit.Panel1MinSize = min1;
                bodySplit.Panel2MinSize = min2;
            }
            catch (InvalidOperationException) { }
            catch (ArgumentOutOfRangeException) { }
            finally { adjustingSplitter = false; }
        }

        internal bool HasLoadedData { get { return data != null && !loadingFrame.Visible; } }

        internal void PrepareForShow(string path = null, bool keepLoadedSurface = false)
        {
            RefreshTheme();
            ApplyLayoutFromSettings(false);
            requestedPath = path;
            showQueued = path != null;
            ++reloadGeneration;
            ++graphGeneration;
            if (!keepLoadedSurface || !HasLoadedData)
                ShowLoadingFrame();
            CreateControl();
            PerformLayout();
            PrepareChildHandles(content);
            if (loadingFrame.Visible)
            {
                var ready = loadingFrame.Handle;
            }
        }

        internal void ShowPreloaded(string path, HistoryPaneData preloaded)
        {
            RefreshTheme();
            ApplyLayoutFromSettings(false);
            requestedPath = path;
            showQueued = false;
            reloadPending = false;
            reloadFallback.Stop();
            loadingFrame.FirstPaint = null;
            loadingFrame.Visible = false;
            CreateControl();
            var savedLoad = load;
            var savedLoadAsync = loadAsync;
            try
            {
                loadAsync = null;
                load = () => preloaded;
                var completed = ReloadAsync();
            }
            finally
            {
                load = savedLoad;
                loadAsync = savedLoadAsync;
            }
            PerformLayout();
            PrepareChildHandles(content);
        }

        internal bool CanReuse(string path)
        {
            return !IsDisposed && !Disposing && String.Equals(requestedPath, path, StringComparison.OrdinalIgnoreCase) &&
                (showQueued || loading || (data != null && String.Equals(data.DocumentPath, path, StringComparison.OrdinalIgnoreCase)));
        }

        // The pane starts loading only once its loading surface has reached the screen, so Word
        // never sits on an unpainted pane while the core and the document are read.
        internal bool SurfacePainted { get { return loadingFrame.Painted; } }

        // Short status lines (the empty-history hint) must fit on one line, and the wrap limit must
        // follow the column width: a fixed cap wraps CJK text mid-phrase on scaled displays and
        // leaves an orphaned tail line.
        internal bool StatusIsSingleLine
        {
            get
            {
                var host = status.Parent;
                if (host == null) return true;
                var available = Math.Max(160, host.ClientSize.Width - status.Margin.Horizontal - 2);
                if (status.MaximumSize.Width != available) return false;
                var width = TextRenderer.MeasureText(status.Text, status.Font, new Size(int.MaxValue, int.MaxValue),
                    TextFormatFlags.NoPadding).Width;
                return width <= available;
            }
        }

        internal void QueueReload()
        {
            var generation = reloadGeneration;
            reloadPending = true;
            reloadPendingGeneration = generation;
            loadingFrame.FirstPaint = () => PostQueuedReload(generation);
            reloadFallback.Stop();
            if (!loadingFrame.Visible || loadingFrame.Painted) { PostQueuedReload(generation); return; }
            // Safety net: a pane that never paints must still load.
            reloadFallback.Interval = 700;
            reloadFallback.Start();
        }

        private void PostQueuedReload(int generation)
        {
            if (!IsHandleCreated || IsDisposed || Disposing) return;
            try { BeginInvoke(new Action(() => StartQueuedReload(generation))); }
            catch (ObjectDisposedException) { }
            catch (InvalidOperationException) { }
        }

        private void StartQueuedReload(int generation)
        {
            reloadFallback.Stop();
            loadingFrame.FirstPaint = null;
            if (!reloadPending || generation != reloadPendingGeneration || !CurrentLoad(generation)) return;
            reloadPending = false;
            showQueued = false;
            Reload();
        }

        private static void PrepareChildHandles(Control root)
        {
            var handle = root.Handle;
            root.PerformLayout();
            foreach (Control child in root.Controls) PrepareChildHandles(child);
        }

        private void ShowLoadingFrame()
        {
            content.Enabled = false;
            loadingFrame.ApplyTheme(theme);
            loadingFrame.Visible = true;
            loadingFrame.BringToFront();
            loadingFrame.Invalidate();
        }

        private void FinishPresentation()
        {
            SuspendLayout();
            try
            {
                content.Enabled = true;
                loadingFrame.Visible = false;
            }
            finally { ResumeLayout(true); }
            FitStatusWidth();
            AdjustSplitter();
            ApplyControlScrollbars();
            Invalidate(true);
            Update();
        }

        private void StyleCompactButton(Button button)
        {
            var height = Font.Height + 10;
            button.AutoSize = true;
            button.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            button.MinimumSize = new Size(0, height);
            button.Padding = new Padding(8, 0, 8, 0);
            button.TextAlign = ContentAlignment.MiddleCenter;
            button.AutoEllipsis = false;
            PaneTheme.ConfigureButton(button, false, () => theme);
        }

        private void StylePaneButton(Button button, bool primary)
        {
            var height = Font.Height + 13;
            button.AutoSize = false;
            button.MinimumSize = new Size(0, height);
            button.Size = new Size(1, height);
            button.Dock = DockStyle.Fill;
            button.Padding = new Padding(3, 0, 3, 0);
            button.TextAlign = ContentAlignment.MiddleCenter;
            button.AutoEllipsis = true;
            PaneTheme.ConfigureButton(button, primary, () => theme);
        }

        private TableLayoutPanel ButtonGrid(int columns, params Button[] buttons)
        {
            var rows = (buttons.Length + columns - 1) / columns;
            var grid = new TableLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                Dock = DockStyle.Fill, ColumnCount = columns, RowCount = rows, Margin = new Padding(0)
            };
            for (var column = 0; column < columns; column++)
                grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / columns));
            for (var row = 0; row < rows; row++)
                grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            for (var i = 0; i < buttons.Length; i++)
            {
                StylePaneButton(buttons[i], false);
                buttons[i].Margin = new Padding(0, 0, i % columns == columns - 1 ? 0 : 6,
                    i / columns == rows - 1 ? 0 : 6);
                grid.Controls.Add(buttons[i], i % columns, i / columns);
            }
            return grid;
        }

        internal void Bind(Func<HistoryPaneData> load, Action<string, HistoryAction, string, string> openVersion)
        {
            this.load = load;
            loadAsync = null;
            ++reloadGeneration;
            ++graphGeneration;
            this.openVersion = openVersion;
            workingTimer.Start();
        }

        internal void BindAsync(Func<Task<HistoryPaneData>> load, Action<string, HistoryAction, string, string> openVersion)
        {
            loadAsync = load;
            this.load = null;
            ++reloadGeneration;
            ++graphGeneration;
            this.openVersion = openVersion;
            workingTimer.Start();
        }

        private bool CurrentLoad(int generation)
        {
            return !IsDisposed && !Disposing && generation == reloadGeneration;
        }

        internal void Reload()
        {
            var pending = ReloadAsync();
        }

        // Stops all background polling; the task pane hosting this control is going away.
        internal void Detach()
        {
            workingTimer.Stop();
            liveDiffTimer.Stop();
            reloadFallback.Stop();
            reloadPending = false;
            loadingFrame.FirstPaint = null;
            ++reloadGeneration;
            ++graphGeneration;
            ++liveDiffGeneration;
            changesLoading = false;
            changesSummary = null;
            lastLiveDiffSignature = null;
            pendingLiveDiffSignature = null;
            lastLiveDiffSaved = null;
            lastLoadedDocumentPath = null;
            changesExpansionInitialized = false;
            reviewExpansionInitialized = false;
            changesExpanded = false;
            data = null;
            load = null;
            loadAsync = null;
        }

        // Runs the next timer tick that compares the review signature without waiting ~5 s for the timer.
        internal void PollReviewSignatureNow()
        {
            commentPoll = SignatureTicks - 1;
            PollReviewItems();
        }

        private void PollReviewItems()
        {
            ++commentPoll;
            var request = data;
            if (commentPoll % SignatureTicks != 0 || request == null) return;
            var generation = reloadGeneration;
            try
            {
                if (request.ReviewSignature != null)
                {
                    var signature = request.ReviewSignature();
                    if (signature == reviewSignature && reviewItemsCurrent) return;
                }
                if (CurrentLoad(generation) && data == request) ReloadComments();
            }
            catch (Exception error)
            {
                if (CurrentLoad(generation) && data == request) ReviewUnavailable(error);
            }
        }

        internal async Task ReloadAsync()
        {
            UiThread.EnsureContext();
            if (IsDisposed || Disposing || (load == null && loadAsync == null)) return;
            RefreshTheme();
            showQueued = false;
            var generation = ++reloadGeneration;
            ++graphGeneration;
            ++liveDiffGeneration;
            liveDiffTimer.Stop();
            changesLoading = false;
            changesManualLoading = false;
            changesRefresh.Enabled = false;
            var previousFilter = SelectedFilterBranch;
            var previousSelection = Selected();
            var pendingLoad = load == null && loadAsync != null ? loadAsync() : null;
            var fastReady = load != null || (pendingLoad != null && pendingLoad.Status == TaskStatus.RanToCompletion);
            if (!fastReady && (data == null || loadingFrame.Visible)) ShowLoadingFrame();
            loading = true;
            graphLoading = true;
            graphError = null;
            graphErrorCode = null;
            if (!fastReady)
            {
                comments.Enabled = reviewFilter.Enabled = false;
                graph.Enabled = false;
                filter.Enabled = false;
                commitSearch.Enabled = commitKindFilter.Enabled = false;
                emptyFirstCommit.Enabled = false;
                emptyCard.Visible = false;
                conflictManage.Enabled = false;
                conflictCard.Visible = false;
                commit.Enabled = importReview.Enabled = compareLatest.Enabled = false;
                linkRemote.Enabled = fetchRemote.Enabled = pullRemote.Enabled = pushRemote.Enabled = false;
                preview.Enabled = compare.Enabled = false;
                reviewItemsCurrent = false;
                UpdateReviewActions();
                UpdateStatusText(UiText.PaneLoadingCommits, false);
            }
            try
            {
                var next = load != null ? load() : await pendingLoad;
                if (!CurrentLoad(generation)) return;
                var documentChanged = !String.IsNullOrEmpty(next.DocumentPath)
                    ? !String.Equals(lastLoadedDocumentPath, next.DocumentPath, StringComparison.OrdinalIgnoreCase)
                    : !String.IsNullOrEmpty(lastLoadedDocumentPath);
                lastLoadedDocumentPath = next.DocumentPath;
                data = next;
                requestedPath = next.DocumentPath;
                if (documentChanged)
                {
                    previousFilter = null;
                    previousSelection = new Revision[0];
                    reviewUserExpanded = null;
                    reviewExpansionInitialized = false;
                    reviewItemsDeferred = false;
                    totalComments = 0;
                    reviewTruncatedShown = false;
                    reviewStatus.Text = "";
                    changesUserExpanded = null;
                    changesExpansionInitialized = false;
                    changesExpanded = false;
                    changesSummary = null;
                    changesHeavy = false;
                    changesHeavyUnsaved = false;
                    changesManualOnly = false;
                    changesHeavyBanner.Visible = false;
                    lastLiveDiffSignature = null;
                    pendingLiveDiffSignature = null;
                    lastLiveDiffSaved = null;
                    changesView.UpdateBlocks(new DiffBlock[0], 0, false);
                }
                changesFeedback.Visible = false;
                changesFeedback.Text = "";
                updating = true;
                try
                {
                    if (documentChanged)
                    {
                        commitSearch.Text = "";
                        clearSearch.Visible = false;
                        commitKindFilter.SelectedIndex = 0;
                    }
                    var view = data.View ?? new StatusView();
                    ShowLine(branch, view.Branch, null);
                    filename.Text = Path.GetFileName(data.HistoryPath);
                    hints.SetToolTip(filename, null);
                    oneDriveBanner.Visible = !String.IsNullOrEmpty(data.DocumentPath) && WordDocuments.IsInOneDrive(data.DocumentPath);
                    FitOneDriveWidth();
                    filter.Items.Clear();
                    filter.Items.AddRange(view.BranchFilter);
                    var previous = Array.FindIndex(view.BranchFilter, option => option.Branch != null && option.Branch == previousFilter);
                    filter.SelectedIndex = filter.Items.Count == 0 ? -1 : Math.Max(0, previous);
                }
                finally { updating = false; }
                var keep = previousSelection.Select(item => item.Id).ToArray();
                if (previousFilter == null && data.InitialHistory != null) ShowGraph(data.InitialHistory, keep);
                else await LoadGraphAsync(keep);
                if (!CurrentLoad(generation)) return;
            }
            catch (Exception error)
            {
                if (!CurrentLoad(generation)) return;
                AppPaths.LogError("history pane load: " + error);
                data = null;
                var serviceError = error as ServiceException;
                graphErrorCode = serviceError != null ? serviceError.Code : null;
                branch.Text = UiText.PaneNoBranch;
                filename.Text = IsBindingConflict && !String.IsNullOrEmpty(requestedPath) ? Path.GetFileName(requestedPath) : "";
                oneDriveBanner.Visible = false;
                ShowGraph(CommitHistory.Empty, new string[0]);
                HideChangesSection();
                graphError = error.Message;
                UpdateStatusText(error.Message, true);
                hints.SetToolTip(status, error.Message);
            }
            finally
            {
                if (CurrentLoad(generation))
                {
                    loading = false;
                    graphLoading = false;
                    graph.Enabled = true;
                    commitSearch.Enabled = commitKindFilter.Enabled = data != null;
                    comments.Enabled = reviewFilter.Enabled = data != null;
                }
            }
            if (!CurrentLoad(generation)) return;
            filter.Enabled = data != null && filter.Items.Count > 1;
            var merging = data != null && data.PendingMerge;
            var commitView = data == null || data.View == null ? null : data.View.Commit;
            if (commitView != null)
            {
                commit.Text = commitView.Label;
                hints.SetToolTip(commit, commitView.Tooltip);
            }
            commit.Enabled = data != null && !merging;
            emptyFirstCommit.Enabled = data != null && !merging;
            conflictManage.Enabled = IsBindingConflict && openVersion != null && !String.IsNullOrEmpty(DocumentPath ?? requestedPath);
            importReview.Enabled = data != null && data.Head != null && String.Equals(data.DocumentPath, data.HistoryPath, StringComparison.OrdinalIgnoreCase);
            compareLatest.Enabled = data != null && data.Head != null;
            var original = data != null && String.Equals(data.DocumentPath, data.HistoryPath, StringComparison.OrdinalIgnoreCase);
            remoteLinked = data != null && data.Remote != null && data.Remote.Linked;
            var remoteView = data == null || data.View == null ? null : data.View.Remote;
            remoteTone = ShowLine(remoteStatus, remoteView, "muted");
            remoteSyncRow.Visible = remoteLinked;
            linkRemote.Enabled = original;
            var canFetchRemote = original && remoteLinked;
            var canPushOrPull = canFetchRemote && data.Head != null;
            fetchRemote.Enabled = canFetchRemote;
            pullRemote.Enabled = pushRemote.Enabled = canPushOrPull;
            UpdateEmptyCard();
            ShowSelection();
            var appliedInitialWorking = false;
            var savedAtReveal = true;
            if (data != null)
            {
                try { savedAtReveal = data.IsSaved == null || data.IsSaved(); }
                catch (Exception) { savedAtReveal = true; }
            }
            if (data != null && data.Working != null)
            {
                var initialLine = data.Working.For(savedAtReveal);
                ShowReminder(data.Working.Reminder);
                if (initialLine != null)
                {
                    SetWorkingState(initialLine.Label, initialLine.Tone, initialLine.Tooltip);
                    appliedInitialWorking = true;
                }
            }
            else if (loadAsync != null && data != null)
            {
                SetWorkingState(UiText.PaneChecking, "muted", null);
            }

            var appliedInitialDiff = false;
            if (data == null || data.PendingMerge || data.LoadWorkingDiffAsync == null)
            {
                HideChangesSection();
                appliedInitialDiff = true;
            }
            else if (data.InitialWorkingDiff != null)
            {
                ApplyInitialWorkingDiff(data.InitialWorkingDiff, data.InitialWorkingDiffProbe);
                appliedInitialDiff = true;
            }

            try
            {
                ReloadComments();
            }
            catch (Exception error)
            {
                if (!CurrentLoad(generation)) return;
                AppPaths.LogError("history pane lists: " + error);
                comments.Enabled = reviewFilter.Enabled = false;
                commentsTitle.Text = UiText.PaneReviewRetry;
                UpdateStatusText(error.Message, true);
                hints.SetToolTip(status, error.Message);
            }

            if (CurrentLoad(generation)) FinishPresentation();
            if (!CurrentLoad(generation)) return;

            if (!appliedInitialWorking || (data != null && !savedAtReveal && data.UnsavedState != null))
            {
                try { UpdateWorkingState(); }
                catch (Exception error) { AppPaths.LogError("history pane working state: " + error); }
            }
            if (!appliedInitialDiff && CurrentLoad(generation) && data != null && !data.PendingMerge && data.LoadWorkingDiffAsync != null)
            {
                var pendingDiff = RefreshWorkingDiffAsync(false, false, true);
            }
        }

        private void ApplyInitialWorkingDiff(DiffSummary summary, LiveDiffProbe probe)
        {
            liveDiffTimer.Stop();
            pendingLiveDiffSignature = null;
            changesLoading = false;
            changesManualLoading = false;
            if (!changesSection.Visible) changesSection.Visible = true;
            changesRefresh.Enabled = true;
            if (probe == null || !probe.Available)
            {
                ApplyChangesHintState(false, false, true);
            }
            else
            {
                lastLiveDiffSaved = probe.Saved;
                var heavy = probe.HeavyForAutoXml;
                var heavyUnsaved = heavy && !probe.Saved;
                ApplyChangesHintState(heavy, heavyUnsaved, false);
                if (!String.IsNullOrEmpty(probe.Signature))
                    lastLiveDiffSignature = probe.Signature;
            }
            ApplyWorkingDiffSummary(summary, false);
        }

        internal bool ReloadComments()
        {
            var request = data;
            var generation = reloadGeneration;
            try
            {
                // Read the signature first, so edits made while the list is built trigger a reload.
                var signature = request == null || request.ReviewSignature == null ? null : request.ReviewSignature();
                var merging = request != null && request.PendingMerge;
                var hasFastCounts = request != null && request.DocumentCommentCount != null && request.DocumentRevisionCount != null;
                var fastComments = hasFastCounts ? request.DocumentCommentCount() : -1;
                var fastRevisions = request != null && request.DocumentRevisionCount != null ? request.DocumentRevisionCount() : -1;

                var deferItems = hasFastCounts && !merging &&
                    ((fastComments == 0 && fastRevisions == 0) ||
                     (reviewUserExpanded.HasValue && !reviewUserExpanded.Value) ||
                     (!reviewUserExpanded.HasValue && Math.Max(0, fastComments) + Math.Max(0, fastRevisions) > AutoExpandRevisionLimit && String.IsNullOrEmpty(reviewStatus.Text)));

                if (deferItems)
                {
                    if (!CurrentLoad(generation) || data != request) return false;
                    reviewSignature = signature;
                    totalComments = Math.Max(0, fastComments);
                    remainingRevisions = Math.Max(0, fastRevisions);
                    reviewItemsDeferred = totalComments > 0 || remainingRevisions > 0;
                    reviewItemsCurrent = true;
                    lastReviewError = null;
                    comments.Enabled = reviewFilter.Enabled = request != null && !loading;
                    commentsTitle.Text = UiText.Format(UiText.PaneReviewCounts, totalComments, remainingRevisions);
                    if (allReviewItems.Count > 0)
                    {
                        allReviewItems = new List<DocumentReviewItem>();
                        FilterReviewItems();
                    }
                    UpdateReviewExpansion();
                    UpdateReviewActions();
                    return true;
                }

                var entries = request == null || request.LoadReviewItems == null ? new List<DocumentReviewItem>() :
                    request.LoadReviewItems().OrderBy(entry => entry.Page).ThenBy(entry => entry.ScopeStart)
                        .ThenBy(entry => entry.IsComment ? 0 : 1).ToList();
                var wordCount = fastRevisions >= 0 ? fastRevisions :
                    (merging && request != null && request.DocumentRevisionCount != null ? request.DocumentRevisionCount() : 0);
                if (!CurrentLoad(generation) || data != request) return false;
                reviewSignature = signature;
                reviewItemsDeferred = false;
                var unchanged = entries.Count == allReviewItems.Count && entries.Zip(allReviewItems,
                    (left, right) => left.Key == right.Key && left.Text == right.Text && left.Author == right.Author &&
                        left.Page == right.Page && left.ScopeStart == right.ScopeStart && left.ScopeEnd == right.ScopeEnd &&
                        left.RevisionType == right.RevisionType).All(equal => equal);
                var commentCount = entries.Count(entry => entry.IsComment);
                var listedRevisions = entries.Count - commentCount;
                totalComments = fastComments >= 0 ? Math.Max(commentCount, fastComments) : commentCount;
                remainingRevisions = Math.Max(listedRevisions, wordCount);
                reviewItemsCurrent = true;
                lastReviewError = null;
                comments.Enabled = reviewFilter.Enabled = request != null && !loading;
                commentsTitle.Text = merging ? UiText.Format(UiText.PaneReviewMerging, remainingRevisions, totalComments) :
                    UiText.Format(UiText.PaneReviewCounts, totalComments, remainingRevisions);
                var revisionsTruncated = remainingRevisions > listedRevisions && listedRevisions > 0;
                var commentsTruncated = totalComments > commentCount && commentCount > 0;
                if ((revisionsTruncated || commentsTruncated) && (String.IsNullOrEmpty(reviewStatus.Text) || reviewTruncatedShown))
                {
                    reviewStatus.Text = revisionsTruncated
                        ? UiText.Format(UiText.PaneReviewTruncated, listedRevisions)
                        : UiText.Format(UiText.PaneReviewCommentsTruncated, commentCount);
                    hints.SetToolTip(reviewStatus, reviewStatus.Text);
                    reviewTruncatedShown = true;
                }
                else if (reviewTruncatedShown && !revisionsTruncated && !commentsTruncated)
                {
                    reviewStatus.Text = "";
                    hints.SetToolTip(reviewStatus, "");
                    reviewTruncatedShown = false;
                }
                if (!unchanged)
                {
                    allReviewItems = entries;
                    FilterReviewItems();
                }
                UpdateReviewExpansion();
                UpdateReviewActions();
                return true;
            }
            catch (Exception error)
            {
                if (CurrentLoad(generation) && data == request) ReviewUnavailable(error);
                return false;
            }
        }

        private void ReviewUnavailable(Exception error)
        {
            var message = error.GetType().FullName + ": " + error.Message;
            if (lastReviewError != message)
                AppPaths.LogError("review items: " + error);
            lastReviewError = message;
            reviewItemsCurrent = false;
            comments.Enabled = reviewFilter.Enabled = false;
            commentsTitle.Text = UiText.PaneReviewRetry;
            UpdateReviewActions();
        }

        private void FilterReviewItems()
        {
            var selected = comments.SelectedIndex < 0 || comments.SelectedIndex >= commentItems.Count ? null : commentItems[comments.SelectedIndex];
            var top = comments.TopIndex;
            var entries = allReviewItems.Where(entry => reviewFilter.SelectedIndex == 0 ||
                (reviewFilter.SelectedIndex == 1 ? entry.IsComment : !entry.IsComment)).ToList();
            updating = true;
            try
            {
                comments.BeginUpdate();
                comments.Items.Clear();
                commentItems = entries;
                foreach (var entry in entries) comments.Items.Add(entry.Caption + "  " + entry.Text);
                comments.SelectedIndex = selected == null ? -1 : entries.FindIndex(entry => entry.Key == selected.Key && entry.Text == selected.Text);
                if (entries.Count > 0) comments.TopIndex = Math.Min(top, entries.Count - 1);
            }
            finally { comments.EndUpdate(); updating = false; }
            UpdateReviewActions();
        }

        private void UpdateReviewActions()
        {
            var item = comments.SelectedIndex < 0 || comments.SelectedIndex >= commentItems.Count ? null : commentItems[comments.SelectedIndex];
            var enabled = reviewItemsCurrent && !resolvingRevision && item != null && !item.IsComment && data != null &&
                data.CanResolveRevisions && data.ResolveReviewItem != null;
            acceptRevision.Enabled = enabled;
            rejectRevision.Enabled = enabled;
            if (data != null && data.PendingMerge)
                commit.Enabled = !loading && reviewItemsCurrent && !resolvingRevision && remainingRevisions == 0 && data.CanResolveRevisions;
        }

        private bool TryFastRemoveResolvedRevision(DocumentReviewItem selected, bool accept, int previousRemaining)
        {
            if (data == null || data.DocumentRevisionCount == null) return false;
            if (selected.RevisionType == 14 || selected.RevisionType == 15) return false;
            var listedRevisions = allReviewItems.Count(item => !item.IsComment);
            if (listedRevisions <= FastResolveThreshold) return false;
            int afterTotal;
            try { afterTotal = data.DocumentRevisionCount(); }
            catch { return false; }
            if (afterTotal != previousRemaining - 1) return false;
            if (listedRevisions <= 1 && afterTotal > 0) return false;

            allReviewItems.Remove(selected);
            var charDelta = ((accept && selected.RevisionType == 2) || (!accept && selected.RevisionType == 1))
                ? Math.Max(0, selected.ScopeEnd - selected.ScopeStart)
                : 0;
            foreach (var entry in allReviewItems)
            {
                if (entry.IsComment) continue;
                if (entry.Index > selected.Index) entry.Index--;
                if (charDelta > 0 && entry.StoryType == selected.StoryType && entry.StoryIndex == selected.StoryIndex &&
                    entry.ScopeStart >= selected.ScopeEnd)
                {
                    entry.ScopeStart = Math.Max(0, entry.ScopeStart - charDelta);
                    entry.ScopeEnd = Math.Max(entry.ScopeStart, entry.ScopeEnd - charDelta);
                }
            }
            remainingRevisions = afterTotal;
            var expectedOldSig = totalComments + ":" + previousRemaining;
            if (reviewSignature == expectedOldSig)
            {
                reviewSignature = totalComments + ":" + afterTotal;
            }
            else if (data.ReviewSignature != null)
            {
                try { reviewSignature = data.ReviewSignature(); } catch { }
            }
            var merging = data.PendingMerge;
            commentsTitle.Text = merging ? UiText.Format(UiText.PaneReviewMerging, remainingRevisions, totalComments) :
                UiText.Format(UiText.PaneReviewCounts, totalComments, remainingRevisions);
            FilterReviewItems();
            return true;
        }

        private void ResolveSelectedRevision(bool accept)
        {
            var index = comments.SelectedIndex;
            if (!reviewItemsCurrent || resolvingRevision || index < 0 || index >= commentItems.Count || data == null ||
                !data.CanResolveRevisions || data.ResolveReviewItem == null || commentItems[index].IsComment) return;
            var selected = commentItems[index];
            var before = allReviewItems.Where(item => !item.IsComment).ToList();
            var ordinal = before.IndexOf(selected);
            var previousRemaining = remainingRevisions;
            DocumentReviewItem next = null;
            resolvingRevision = true;
            UpdateReviewActions();
            try
            {
                if (!data.ResolveReviewItem(selected, accept))
                {
                    reviewStatus.Text = UiText.PaneNotHandled;
                    return;
                }
                if (!TryFastRemoveResolvedRevision(selected, accept, previousRemaining) && !ReloadComments())
                {
                    reviewStatus.Text = UiText.PaneHandled;
                    return;
                }
                var remaining = allReviewItems.Where(item => !item.IsComment).ToList();
                var candidates = before.Skip(ordinal + 1).Concat(before.Take(ordinal));
                foreach (var candidate in candidates)
                {
                    next = remaining.Where(item => item.StoryType == candidate.StoryType && item.StoryIndex == candidate.StoryIndex &&
                        item.RevisionType == candidate.RevisionType && item.Author == candidate.Author && item.RangeText == candidate.RangeText &&
                        item.Text == candidate.Text).OrderBy(item => Math.Abs(remaining.IndexOf(item) - ordinal)).FirstOrDefault();
                    if (next != null) break;
                }
                if (next == null && remaining.Count > 0) next = remaining[ordinal < remaining.Count ? Math.Max(0, ordinal) : 0];
                updating = true;
                try { comments.SelectedIndex = next == null ? -1 : commentItems.IndexOf(next); }
                finally { updating = false; }
                reviewStatus.Text = next == null ? (remainingRevisions == 0 ? UiText.PaneAllResolved : UiText.PaneFinishInWord)
                    : accept ? UiText.PaneAccepted : UiText.PaneRejected;
                hints.SetToolTip(reviewStatus, reviewStatus.Text);
                UpdateReviewExpansion();
                UpdateWorkingState();
            }
            finally
            {
                resolvingRevision = false;
                UpdateReviewActions();
            }
            if (next != null && data.NavigateReviewItem != null) data.NavigateReviewItem(next);
        }

        private void PaintComment(object sender, DrawItemEventArgs args)
        {
            if (args.Index < 0 || args.Index >= commentItems.Count) return;
            var entry = commentItems[args.Index];
            var selected = (args.State & DrawItemState.Selected) != 0;
            using (var background = new SolidBrush(selected ? theme.SelectionStrongBg : theme.Surface))
                args.Graphics.FillRectangle(background, args.Bounds);
            var accent = entry.IsComment ? theme.CommentAccent :
                entry.RevisionType == 1 || entry.RevisionType == 15 || entry.RevisionType == 16 ? theme.InsertAccent :
                entry.RevisionType == 2 || entry.RevisionType == 14 || entry.RevisionType == 17 ? theme.DeleteAccent : theme.FormatAccent;
            using (var stripe = new SolidBrush(accent))
                args.Graphics.FillRectangle(stripe, args.Bounds.X, args.Bounds.Y + 3, 3, args.Bounds.Height - 6);
            var color = selected ? theme.SelectionStrongFg : theme.Ink;
            var title = new Rectangle(args.Bounds.X + 8, args.Bounds.Y + 4, args.Bounds.Width - 16, Font.Height + 2);
            TextRenderer.DrawText(args.Graphics, entry.Caption, Font, title,
                selected ? color : accent, TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            var body = new Rectangle(title.X, title.Bottom + 2, title.Width, 2 * Font.Height + 4);
            TextRenderer.DrawText(args.Graphics, entry.Text.Replace("\r", " ").Replace("\n", " "), Font, body, color,
                TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            if (!selected)
                using (var sep = new Pen(theme.GridLine))
                    args.Graphics.DrawLine(sep, args.Bounds.Left, args.Bounds.Bottom - 1, args.Bounds.Right, args.Bounds.Bottom - 1);
            args.DrawFocusRectangle();
        }

        private void SetTipIfChanged(Control target, string tip)
        {
            var normalized = tip ?? "";
            if (hints.GetToolTip(target) != normalized)
                hints.SetToolTip(target, normalized);
        }

        private bool CanInspectWorkingDiff
        {
            get
            {
                return !loading && data != null && !data.PendingMerge &&
                    !String.IsNullOrEmpty(data.DocumentPath) &&
                    String.Equals(workingTone, "dirty", StringComparison.Ordinal);
            }
        }

        private void SetWorkingState(string text, string tone, string tooltip)
        {
            workingTone = tone;
            var nextText = text ?? "";
            if (working.Text != nextText) working.Text = nextText;
            var nextColor = theme.ToneInk(tone);
            if (working.ForeColor != nextColor) working.ForeColor = nextColor;
            var inspectable = CanInspectWorkingDiff;
            var nextCursor = inspectable ? Cursors.Hand : Cursors.Default;
            if (working.Cursor != nextCursor) working.Cursor = nextCursor;
            if (!inspectable && workingHovered)
            {
                workingHovered = false;
                working.Invalidate();
            }
            var baseTip = String.IsNullOrEmpty(tooltip) ? nextText : tooltip;
            SetTipIfChanged(working, inspectable && !String.IsNullOrEmpty(baseTip)
                ? UiText.Format(UiText.PaneWorkingSummaryTip, baseTip) : baseTip);
        }

        // The kernel's uncommitted-work reminder under the document name; null hides it.
        private void ShowReminder(ViewLine line)
        {
            var visible = line != null && !String.IsNullOrEmpty(line.Label);
            if (!visible)
            {
                if (reminder.Visible) reminder.Visible = false;
                return;
            }
            reminderTone = line.Tone ?? "warning";
            if (reminder.Text != line.Label) reminder.Text = line.Label;
            var nextColor = theme.ToneInk(reminderTone);
            if (reminder.ForeColor != nextColor) reminder.ForeColor = nextColor;
            SetTipIfChanged(reminder, line.Tooltip ?? line.Label);
            if (!reminder.Visible) reminder.Visible = true;
        }

        // Shows a kernel line on a label and returns its tone; an absent line clears the label.
        private string ShowLine(Label label, ViewLine line, string fallbackTone)
        {
            var tone = line == null ? fallbackTone ?? "normal" : line.Tone;
            var nextText = line == null ? "" : (line.Label ?? "");
            if (label.Text != nextText) label.Text = nextText;
            var nextColor = theme.ToneInk(tone);
            if (label.ForeColor != nextColor) label.ForeColor = nextColor;
            SetTipIfChanged(label, line == null ? "" : (line.Tooltip ?? nextText));
            return tone;
        }

        private string SelectedFilterBranch
        {
            get
            {
                var option = filter.SelectedItem as BranchOption;
                return option == null ? null : option.Branch;
            }
        }

        // The kernel's working-copy line (WorkingView) for Word's saved flag. While Word reports
        // unsaved edits the last known lines suffice; a saved file is read again when it changed.
        internal async void UpdateWorkingState()
        {
            UiThread.EnsureContext();
            if (workingQuery || loading) return;
            var request = data;
            var generation = reloadGeneration;
            var text = "";
            var tone = "muted";
            string tooltip = null;
            ViewLine reminderLine = null;
            workingQuery = true;
            try
            {
                if (request != null)
                {
                    var view = request.Working;
                    var saved = request.IsSaved == null || request.IsSaved();
                    if ((saved || view == null) && request.WorkingState != null)
                        view = request.IsSaved == null ? request.WorkingState() : await Task.Run(request.WorkingState);
                    else if (!saved && request.UnsavedState != null)
                        view = await Task.Run(request.UnsavedState) ?? view;
                    if (!CurrentLoad(generation) || data != request) return;
                    if (view != null)
                    {
                        request.Working = view;
                        reminderLine = view.Reminder;
                        // Editing may continue while the saved file is being checked.
                        var line = view.For(request.IsSaved == null || request.IsSaved());
                        if (line != null)
                        {
                            text = line.Label;
                            tone = line.Tone;
                            tooltip = line.Tooltip;
                        }
                    }
                }
                else if (IsBindingConflict)
                {
                    text = UiText.PaneConflictTitle;
                    tone = "error";
                    tooltip = graphError;
                }
            }
            catch (COMException) { return; }
            catch (InvalidComObjectException) { return; }
            catch (IOException) { text = UiText.PaneWorkingStateFailed; tone = "error"; }
            catch (UnauthorizedAccessException) { text = UiText.PaneWorkingStateFailed; tone = "error"; }
            catch (InvalidOperationException) { text = UiText.PaneWorkingStateFailed; tone = "error"; }
            catch (Exception error)
            {
                // async void: anything that escapes would surface in Word's message loop.
                AppPaths.LogError("working state: " + error);
                text = UiText.PaneWorkingStateFailed;
                tone = "error";
            }
            finally { workingQuery = false; }
            if (!CurrentLoad(generation) || data != request) return;
            ShowReminder(reminderLine);
            if (working.Text == text && workingTone == tone) return;
            SetWorkingState(text, tone, tooltip);
        }

        private void LoadGraph(string[] keep)
        {
            var pending = LoadGraphAsync(keep);
        }

        private async Task LoadGraphAsync(string[] keep)
        {
            UiThread.EnsureContext();
            var request = data;
            if (request == null) return;
            var generation = ++graphGeneration;
            graphError = null;
            graphErrorCode = null;
            var selectedBranch = SelectedFilterBranch;
            graphLoading = true;
            graph.Enabled = false;
            preview.Enabled = compare.Enabled = false;
            UpdateStatusText(UiText.PaneLoadingCommits, false);
            graph.Invalidate();
            try
            {
                var entries = loadAsync == null ? request.Load(selectedBranch) :
                    await Task.Run(() => request.Load(selectedBranch));
                if (IsDisposed || Disposing || generation != graphGeneration || data != request) return;
                ShowGraph(entries ?? CommitHistory.Empty, keep ?? new string[0]);
                hints.SetToolTip(status, null);
            }
            catch (Exception error)
            {
                if (IsDisposed || Disposing || generation != graphGeneration || data != request) return;
                AppPaths.LogError("history graph: " + error);
                ShowGraph(CommitHistory.Empty, new string[0]);
                var serviceError = error as ServiceException;
                graphErrorCode = serviceError != null ? serviceError.Code : null;
                graphError = error.Message;
                UpdateStatusText(error.Message, true);
                hints.SetToolTip(status, error.Message);
            }
            finally
            {
                if (!IsDisposed && !Disposing && generation == graphGeneration && data == request)
                {
                    graphLoading = false;
                    graph.Enabled = true;
                    commitSearch.Enabled = commitKindFilter.Enabled = data != null;
                    UpdateEmptyCard();
                    ShowSelection();
                }
            }
        }

        // The kernel lays out the lanes; the pane only sizes the graph column and paints the rows.
        private void ShowGraph(CommitHistory history, string[] keep)
        {
            commits = history ?? CommitHistory.Empty;
            ApplyCommitFilter(keep ?? new string[0]);
        }

        private void ApplyCommitFilter(string[] keep)
        {
            if (keep == null) keep = Selected().Select(item => item.Id).ToArray();
            var query = (commitSearch.Text ?? "").Trim();
            var kindIndex = commitKindFilter.SelectedIndex;
            var filtered = IsCommitFiltered;
            commitSearchBar.Visible = commits.Count > 0 || filtered;

            var nextRevisions = new List<Revision>();
            var nextIndices = new List<int>();
            var all = commits.Revisions;
            for (var i = 0; i < all.Count; i++)
            {
                var item = all[i];
                if (!filtered || MatchesCommitFilter(item, query, kindIndex))
                {
                    nextRevisions.Add(item);
                    nextIndices.Add(i);
                }
            }

            updating = true;
            try
            {
                graph.RowCount = 0;
                revisions = nextRevisions;
                revisionSourceIndices = nextIndices;
                using (var graphics = CreateGraphics())
                {
                    var lanes = filtered ? 1 : commits.Lanes;
                    graph.Columns[0].Width = Math.Max(30, (int)Math.Ceiling((15 + 14 * lanes) * graphics.DpiX / 96));
                }
                graph.RowCount = nextRevisions.Count;
                if (nextRevisions.Count > 0)
                {
                    var index = Math.Max(0, nextRevisions.FindIndex(item => keep.Contains(item.Id)));
                    graph.CurrentCell = graph.Rows[index].Cells[1];
                    graph.ClearSelection();
                    graph.Rows[index].Selected = true;
                    foreach (var id in keep)
                    {
                        var i = nextRevisions.FindIndex(item => item.Id == id);
                        if (i >= 0) graph.Rows[i].Selected = true;
                    }
                }
            }
            finally { updating = false; }
            UpdateEmptyCard();
            graph.Invalidate();
            ShowSelection();
        }

        private static string[] MilestoneTags(Revision revision)
        {
            if (revision == null || revision.References == null || revision.References.Length == 0) return new string[0];
            var result = new List<string>();
            foreach (var reference in revision.References)
            {
                if (reference != null && reference.StartsWith("tag: ", StringComparison.Ordinal))
                    result.Add(reference.Substring(5));
            }
            return result.ToArray();
        }

        private static bool MatchesCommitFilter(Revision revision, string query, int kindIndex)
        {
            if (revision == null) return false;
            if (kindIndex == 1 && MilestoneTags(revision).Length == 0) return false;
            if (kindIndex == 2 && (revision.Parents == null || revision.Parents.Length < 2)) return false;
            if (String.IsNullOrEmpty(query)) return true;
            var terms = query.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
            foreach (var term in terms)
            {
                var matched = ContainsIgnoreCase(revision.Subject, term) ||
                    ContainsIgnoreCase(revision.Message, term) ||
                    ContainsIgnoreCase(revision.Author, term) ||
                    ContainsIgnoreCase(revision.ShortId, term) ||
                    ContainsIgnoreCase(revision.Id, term) ||
                    AnyReferenceContains(revision.References, term);
                if (!matched) return false;
            }
            return true;
        }

        private static bool ContainsIgnoreCase(string text, string value)
        {
            return !String.IsNullOrEmpty(text) && text.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static bool AnyReferenceContains(string[] references, string value)
        {
            if (references == null) return false;
            foreach (var reference in references)
                if (ContainsIgnoreCase(reference, value)) return true;
            return false;
        }

        private void UpdateEmptyCard()
        {
            var showConflict = !loading && !graphLoading && IsBindingConflict;
            var showEmpty = !showConflict && !loading && !graphLoading && graphError == null && data != null &&
                commits.Count == 0 && !IsCommitFiltered && !data.PendingMerge;
            var showGraph = !showConflict && !showEmpty;
            if (conflictCard.Visible != showConflict || emptyCard.Visible != showEmpty || graph.Visible != showGraph)
            {
                conflictCard.Visible = showConflict;
                emptyCard.Visible = showEmpty;
                graph.Visible = showGraph;
                if (showConflict)
                {
                    FitConflictCardWidth();
                    conflictCard.BringToFront();
                }
                else if (showEmpty)
                {
                    FitEmptyCardWidth();
                    emptyCard.BringToFront();
                }
            }
        }

        private void FitOneDriveWidth()
        {
            if (topPanel == null || oneDriveBanner == null) return;
            var available = Math.Max(160, topPanel.ClientSize.Width - topPanel.Padding.Horizontal - oneDriveBanner.Padding.Horizontal - 4);
            if (oneDriveNotice.MaximumSize.Width != available)
                oneDriveNotice.MaximumSize = new Size(available, 0);
        }

        private void FitEmptyCardWidth()
        {
            if (emptyCard == null) return;
            var available = Math.Max(140, emptyCard.ClientSize.Width - emptyCard.Padding.Horizontal - 4);
            if (emptyTitle.MaximumSize.Width != available) emptyTitle.MaximumSize = new Size(available, 0);
            if (emptyStep1.MaximumSize.Width != available) emptyStep1.MaximumSize = new Size(available, 0);
            if (emptyStep2.MaximumSize.Width != available) emptyStep2.MaximumSize = new Size(available, 0);
        }

        private void FitConflictCardWidth()
        {
            if (conflictCard == null) return;
            var available = Math.Max(140, conflictCard.ClientSize.Width - conflictCard.Padding.Horizontal - 4);
            if (conflictTitle.MaximumSize.Width != available) conflictTitle.MaximumSize = new Size(available, 0);
            if (conflictHint.MaximumSize.Width != available) conflictHint.MaximumSize = new Size(available, 0);
        }

        private void PaintEmptyGraph(object sender, PaintEventArgs args)
        {
            if (revisions.Count > 0 || emptyCard.Visible || conflictCard.Visible) return;
            var text = graphError != null ? UiText.PaneLoadFailed :
                ((loading || graphLoading) ? UiText.PaneLoadingCommits :
                (IsCommitFiltered ? UiText.PaneNoMatches : UiText.PaneEmpty));
            var bounds = graph.ClientRectangle;
            bounds.Inflate(-16, -12);
            if (bounds.Width <= 0 || bounds.Height <= 0) return;
            TextRenderer.DrawText(args.Graphics, text, Font, bounds,
                graphError != null ? theme.ErrorInk : theme.MutedInk,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
        }

        private void PaintRow(object sender, DataGridViewCellPaintingEventArgs args)
        {
            if (args.RowIndex < 0 || args.RowIndex >= revisions.Count) return;
            if (args.ColumnIndex == 0)
            {
                GraphRow row;
                if (!IsCommitFiltered)
                {
                    row = commits.Row(args.RowIndex);
                }
                else
                {
                    var sourceIndex = args.RowIndex < revisionSourceIndices.Count ? revisionSourceIndices[args.RowIndex] : args.RowIndex;
                    var sourceRow = commits.Row(sourceIndex);
                    row = new GraphRow { Node = 0, NodeColor = sourceRow.NodeColor, Columns = 1, IsHead = sourceRow.IsHead };
                }
                CommitGraph.Paint(args, row, 14, theme.IsDark);
                return;
            }
            args.PaintBackground(args.ClipBounds, true);
            var revision = revisions[args.RowIndex];
            var selected = (args.State & DataGridViewElementStates.Selected) != 0;
            var area = args.CellBounds;
            var height = Font.Height + 1;
            var top = area.Top + 5;
            var flags = TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;
            var saved = args.Graphics.Save();
            try
            {
                args.Graphics.SetClip(args.ClipBounds, System.Drawing.Drawing2D.CombineMode.Intersect);
                TextRenderer.DrawText(args.Graphics, Title(revision), Font, new Rectangle(area.X + 3, top, area.Width - 8, height),
                    selected ? theme.SelectionStrongFg : theme.Ink, flags | TextFormatFlags.PreserveGraphicsClipping);
                TextRenderer.DrawText(args.Graphics, revision.Meta, Font, new Rectangle(area.X + 3, top + height, area.Width - 8, height),
                    selected ? theme.SelectionStrongFg : theme.MutedInk, flags | TextFormatFlags.PreserveGraphicsClipping);
                PaintReferences(args.Graphics, revision.References,
                    new Rectangle(area.X + (int)Math.Round(3 * (args.Graphics.DpiX / 96f)), top + 2 * height + 2,
                        Math.Max(1, area.Width - (int)Math.Round(8 * (args.Graphics.DpiX / 96f))), height + 2), selected);
            }
            finally { args.Graphics.Restore(saved); }
            args.Handled = true;
        }

        private void PaintReferences(Graphics graphics, string[] references, Rectangle area, bool selected)
        {
            var scale = graphics.DpiX / 96f;
            var minRemaining = (int)Math.Round(30 * scale);
            var padWidth = (int)Math.Round(34 * scale);
            var gap = Math.Max(2, (int)Math.Round(3 * scale));
            var textOffset = (int)Math.Round(20 * scale);
            var textRightPad = (int)Math.Round(22 * scale);
            var x = area.Left;
            foreach (var reference in references)
            {
                var isTag = reference.StartsWith("tag: ", StringComparison.Ordinal);
                var name = reference.Replace("HEAD -> ", "").Replace("tag: ", "");
                var remaining = area.Right - x;
                if (remaining < minRemaining) break;
                var width = Math.Min(remaining, TextRenderer.MeasureText(name, Font).Width + padWidth);
                var box = new Rectangle(x, area.Top, Math.Max(1, width - gap), area.Height - 1);
                var bgColor = selected ? theme.SelectionStrongBg : (isTag ? theme.MilestoneBg : theme.RefTagBg);
                var color = selected ? theme.SelectionStrongFg : (isTag ? theme.MilestoneFg : theme.RefTagFg);
                var borderColor = selected ? theme.SelectionStrongFg : (isTag ? theme.MilestoneBorder : theme.RefTagBorder);
                using (var fill = new SolidBrush(bgColor))
                    graphics.FillRectangle(fill, box);
                using (var pen = new Pen(borderColor))
                {
                    graphics.DrawRectangle(pen, box);
                    var unit = box.Height / 16f;
                    var left = x + 4 * unit;
                    var top = box.Top + 3 * unit;
                    if (isTag)
                    {
                        var pennant = new[]
                        {
                            new PointF(left + unit, top),
                            new PointF(left + 8 * unit, top),
                            new PointF(left + 8 * unit, top + 10 * unit),
                            new PointF(left + 4.5f * unit, top + 7 * unit),
                            new PointF(left + unit, top + 10 * unit)
                        };
                        using (var marker = new SolidBrush(color))
                            graphics.FillPolygon(marker, pennant);
                    }
                    else
                    {
                        graphics.DrawPolygon(pen, new[] { new PointF(left, top), new PointF(left + 6 * unit, top),
                            new PointF(left + 11 * unit, top + 5 * unit), new PointF(left + 6 * unit, top + 10 * unit),
                            new PointF(left, top + 10 * unit) });
                        graphics.DrawEllipse(pen, left + 2 * unit, top + 3 * unit, 2 * unit, 2 * unit);
                    }
                }
                TextRenderer.DrawText(graphics, name, Font, new Rectangle(x + textOffset, box.Top, Math.Max(1, box.Width - textRightPad), box.Height),
                    color, TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter |
                        TextFormatFlags.NoPrefix | TextFormatFlags.PreserveGraphicsClipping);
                x += width + gap;
            }
        }

        private static string Title(Revision revision)
        {
            return revision.Subject;
        }

        private Revision[] Selected()
        {
            return graph.SelectedRows.Cast<DataGridViewRow>().OrderBy(row => row.Index)
                .Where(row => row.Index >= 0 && row.Index < revisions.Count).Select(row => revisions[row.Index]).ToArray();
        }

        private void UpdateStatusText(string text, bool isError)
        {
            statusIsError = isError;
            status.Text = text ?? "";
            status.ForeColor = isError ? theme.ErrorInk : theme.MutedInk;
            status.Visible = !String.IsNullOrEmpty(status.Text);
            FitStatusWidth();
        }

        private void ShowSelection()
        {
            var count = Selected().Length;
            preview.Enabled = !loading && !graphLoading && count == 1;
            compare.Enabled = !loading && !graphLoading && (count == 1 || count == 2);
            compare.Text = count == 2 ? UiText.PaneCompareSelected : UiText.PaneCompareCurrent;
            if (graphError != null) UpdateStatusText(graphError, true);
            else if (loading || graphLoading) UpdateStatusText(UiText.PaneLoadingCommits, false);
            else if (IsCommitFiltered) UpdateStatusText(UiText.Format(UiText.PaneFilteredCount, revisions.Count, commits.Count), false);
            else if (revisions.Count == 0) UpdateStatusText("", false);
            else if (count > 2) UpdateStatusText(UiText.PaneCompareOneOrTwo, false);
            else UpdateStatusText(UiText.Format(UiText.PaneCount, revisions.Count), false);
            graph.Invalidate();
        }

        // 状态行最多占满所在栏宽：短句（如空历史提示）一行放下，长错误消息才换行。
        private int StatusWidth()
        {
            var host = status.Parent;
            var width = host != null && host.ClientSize.Width > 0 ? host.ClientSize.Width : ClientSize.Width;
            return Math.Max(160, width - status.Margin.Horizontal - 2);
        }

        // 只有栏宽真正变化时才改上限，避免设置 MaximumSize 触发多余的布局。
        private void FitStatusWidth()
        {
            var width = StatusWidth();
            if (status.MaximumSize.Width != width) status.MaximumSize = new Size(width, 0);
        }

        private void OpenSelected(bool diff)
        {
            var selected = Selected();
            if (selected.Length == 0 || selected.Length > (diff ? 2 : 1)) return;
            openVersion(DocumentPath, diff ? HistoryAction.Compare : HistoryAction.Preview,
                selected[selected.Length - 1].Id, selected.Length == 2 ? selected[0].Id : null);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                SystemEvents.UserPreferenceChanged -= themePreferenceHandler;
                ++reloadGeneration;
                ++graphGeneration;
                ++liveDiffGeneration;
                workingTimer.Dispose();
                liveDiffTimer.Dispose();
                reloadFallback.Dispose();
                hints.Dispose();
                commitMenu.Dispose();
                boldFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
