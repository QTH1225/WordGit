// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WordGit
{
    internal enum SettingsPage { General, Ai, Storage, Updates, About }

    // What the settings dialog needs from the running add-in (VersionWorkflow provides it).
    internal interface ISettingsHost
    {
        void OnSettingsApplied();
        string DataDirectory();
        bool CanMoveDataDirectory { get; }
        // Opens the data-directory dialog and starts the migration in the background.
        void MoveDataDirectory(IWin32Window owner);
        void OpenDataDirectory(IWin32Window owner);
        string ActiveDocumentPath();
        StorageStats StorageStats(string document);
        CacheCleanResult CleanCache();
        DeleteHistoryResult DeleteDocumentHistory(string document, string confirmName, bool acknowledged);
        void OnDocumentHistoryDeleted();
        string EnvironmentSummary();
        string GitSummary();
        void InstallGit(IWin32Window owner);
        Task<UpdateResult> CheckUpdatesAsync(bool includeBeta, CancellationToken token);
        string BuildDiagnosticsReport();
        // Writes the redacted diagnostics package and returns its path.
        string ExportDiagnostics();
        void OpenLogs(IWin32Window owner);
    }

    // One place for every WordGit option, shared with WPS through the kernel's settings
    // (crates/wordgit/src/settings.rs): language, theme and commit signature, AI summary,
    // storage and cache maintenance, updates and diagnostics, and about/reset.
    internal sealed class SettingsDialog : Form
    {
        private static readonly Regex EmailPattern = new Regex(@"^[^\s@<>""]+@[^\s@<>""]+\.[^\s@<>"".]+$", RegexOptions.Compiled);
        private static readonly int[] MinuteChoices = { 15, 30, 45, 60, 90, 120, 180, 240 };
        private static readonly int[] RecentClosedChoices = { 0, 1, 2, 3, 5, 8, 10, 15, 20, 30, 50 };

        // Set by the add-in when it starts; dialogs opened before that have no storage actions.
        internal static ISettingsHost Host;

        private AppSettings current;
        private readonly ISettingsHost host;
        private string committedThemePreference;
        private bool applyingThemeSelection;
        internal Action<IWin32Window> DeferredAction { get; private set; }

        private readonly TableLayoutPanel root;
        private readonly TableLayoutPanel navSidebar;
        private readonly Panel navBrandHost;
        private readonly Label navBrandLabel;
        private readonly PictureBox navBrandIcon;
        private readonly ListBox navigation = new ListBox
        {
            Name = "settingsNav",
            Dock = DockStyle.Fill,
            BorderStyle = BorderStyle.None,
            DrawMode = DrawMode.OwnerDrawFixed,
            IntegralHeight = false,
            Margin = new Padding(0)
        };
        private readonly Panel navFooter;
        private readonly Label navVersion;
        private int navHoverIndex = -1;
        private Font navBoldFont;
        private Font brandFont;
        private Font aboutTitleFont;
        private Bitmap navIconBitmap;
        private Bitmap aboutIconBitmap;
        private Bitmap sponsorQrBitmap;
        private Label sponsorNoteLabel;

        private readonly Panel pageHost = new Panel { Dock = DockStyle.Fill, Margin = new Padding(0) };
        private readonly List<Panel> pages = new List<Panel>();
        private readonly List<Label> wrapped = new List<Label>();
        private readonly List<Label> headings = new List<Label>();

        // Page 0: General & Appearance
        private readonly ComboBox languagePicker = new ThemedComboBox { Name = "settingsLanguage", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
        private readonly ComboBox themePicker = new ThemedComboBox { Name = "settingsTheme", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
        private readonly CheckBox autoOpenWorkspace = new CheckBox { Name = "autoOpenWorkspace", AutoSize = true, Margin = new Padding(0, 4, 0, 2) };
        private readonly CheckBox autoOpenHistory = new CheckBox { Name = "autoOpenHistory", AutoSize = true, Margin = new Padding(0, 2, 0, 2) };
        private readonly ComboBox workspaceDockPicker = new ThemedComboBox { Name = "workspaceDock", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
        private readonly ComboBox historyDockPicker = new ThemedComboBox { Name = "historyDock", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
        private readonly ComboBox tabsPositionPicker = new ThemedComboBox { Name = "tabsPosition", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
        private readonly CheckBox hideSingleTopTab = new CheckBox { Name = "hideSingleTopTab", AutoSize = true, Margin = new Padding(0, 4, 0, 2) };
        private readonly ComboBox recentClosedLimit = new ThemedComboBox { Name = "recentClosedLimit", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
        private readonly TextBox authorName = new TextBox { Name = "authorName", Dock = DockStyle.Top, MaxLength = 120 };
        private readonly TextBox authorEmail = new TextBox { Name = "authorEmail", Dock = DockStyle.Top, MaxLength = 200 };
        private readonly CheckBox reminderEnabled = new CheckBox { Name = "reminderEnabled", AutoSize = true, Margin = new Padding(0, 4, 0, 4) };
        private readonly ComboBox reminderMinutes = new ThemedComboBox { Name = "reminderMinutes", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };

        // Page 1: AI Summary
        private readonly ComboBox presetPicker = new ThemedComboBox { Name = "aiPreset", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
        private readonly TextBox baseUrlBox = new TextBox { Name = "aiBaseUrl", Dock = DockStyle.Top, MaxLength = 400 };
        private readonly TextBox modelBox = new TextBox { Name = "aiModel", Dock = DockStyle.Top, MaxLength = 150 };
        private readonly TextBox apiKeyBox = new TextBox { Name = "apiKey", Dock = DockStyle.Fill, MaxLength = 400, UseSystemPasswordChar = true, AccessibleName = "API Key" };
        private readonly CheckBox showKey = new CheckBox { Name = "showApiKey", AutoSize = true, Anchor = AnchorStyles.Left, Margin = new Padding(8, 3, 0, 0) };
        private readonly ComboBox stylePicker = new ThemedComboBox { Name = "aiStyle", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
        private readonly ComboBox aiLanguagePicker = new ThemedComboBox { Name = "aiLanguage", DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Top };
        private readonly TextBox aiExtraPromptBox = new TextBox { Name = "aiExtraPrompt", Dock = DockStyle.Top, Multiline = true, ScrollBars = ScrollBars.Vertical, MaxLength = 500 };
        private Label keyKept;
        private bool clearAi, applyingPreset;
        private string testStatusTone = "muted";
        private readonly Label testStatus = new Label { Name = "aiTestStatus", AutoSize = true, Visible = false, Margin = new Padding(0, 6, 0, 0) };
        private Button testButton;
        private CancellationTokenSource testCancel;

        // Page 2: Storage & Maintenance
        private readonly TextBox dataDirectory = new TextBox { Name = "settingsDataDirectory", ReadOnly = true, Anchor = AnchorStyles.Left | AnchorStyles.Right, Margin = new Padding(0) };
        private readonly Label storageUsage = new Label { Name = "storageUsage", AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(10, 8, 10, 8), Margin = new Padding(0, 4, 0, 4) };
        private readonly Label cacheStatus = new Label { Name = "cacheStatus", AutoSize = true, Visible = false, Margin = new Padding(0, 6, 0, 0) };
        private Button cleanCacheButton;
        private Button refreshStorageButton;
        private readonly Label docHistorySummary = new Label { Name = "docHistorySummary", AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(10, 8, 10, 8), Margin = new Padding(0, 4, 0, 4) };
        private readonly Label docHistoryStatus = new Label { Name = "docHistoryStatus", AutoSize = true, Visible = false, Margin = new Padding(0, 6, 0, 0) };
        private Button deleteDocHistoryButton;
        private DocumentHistoryInfo currentDocHistory = new DocumentHistoryInfo();
        private bool storageLoaded;

        // Page 3: Updates & Diagnostics
        private readonly CheckBox autoCheckUpdates = new CheckBox { Name = "autoCheckUpdates", AutoSize = true, Margin = new Padding(0, 4, 0, 4) };
        private readonly CheckBox betaUpdates = new CheckBox { Name = "betaUpdates", AutoSize = true, Margin = new Padding(0, 2, 0, 4) };
        private Button checkUpdatesButton;
        private readonly Label updateStatus = new Label { Name = "settingsUpdateStatus", AutoSize = true, Dock = DockStyle.Top, Visible = false, Padding = new Padding(10, 7, 10, 7), Margin = new Padding(0, 6, 0, 4) };
        private readonly Label envSummary = new Label { Name = "settingsEnvSummary", AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(10, 8, 10, 8), Margin = new Padding(0, 4, 0, 6) };
        private readonly Label diagnosticsStatus = new Label { Name = "diagnosticsStatus", AutoSize = true, Visible = false, Margin = new Padding(0, 8, 0, 0) };
        private readonly LinkLabel openExported = new LinkLabel { Name = "openDiagnosticsFolder", AutoSize = true, Visible = false, Margin = new Padding(0, 4, 0, 0) };
        private string exportedFile;
        private bool envLoaded;
        private bool checkingUpdates;
        private CancellationTokenSource updateCancel;

        // Page 4: About & Reset
        private Label aboutTitleLabel;
        private readonly Label resetStatus = new Label { Name = "resetStatus", AutoSize = true, Visible = false, Margin = new Padding(0, 6, 0, 0) };

        // Replaceable by tests: sends the patch and returns the saved settings.
        internal Func<Dictionary<string, object>, AppSettings> SaveSettings = SharedSettings.Save;
        // Replaceable by tests: shows a validation message (a message box by default).
        internal Action<string> Warning = null;
        // Replaceable by tests: confirms resetting preferences to defaults.
        internal Func<bool> ConfirmReset = null;
        // Replaceable by tests: returns (typedFileName, acknowledged) or null when cancelled.
        internal Func<DocumentHistoryInfo, Tuple<string, bool>> ConfirmDeleteHistory = null;

        internal AppSettings Saved { get; private set; }

        // Composite all child controls off-screen together so opening the dialog or switching
        // between pages never flashes white unpainted child rectangles in dark mode.
        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= 0x02000000; // WS_EX_COMPOSITED
                return cp;
            }
        }

        private sealed class Choice
        {
            internal readonly string Value, Label;
            internal Choice(string value, string label) { Value = value; Label = label; }
            public override string ToString() { return Label; }
        }

        internal SettingsDialog(AppSettings current, SettingsPage page = SettingsPage.General, ISettingsHost host = null)
        {
            this.current = current ?? new AppSettings();
            this.host = host;
            committedThemePreference = PaneTheme.Preference;

            Text = UiText.SettingsTitle;
            Font = DialogLayout.UiFont;
            AutoScaleMode = AutoScaleMode.Font;
            if (DialogLayout.AppIcon != null) Icon = DialogLayout.AppIcon;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.Sizable;
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(DialogLayout.ScaleWidth(785, Font), DialogLayout.ScaleWidth(520, Font));
            MinimumSize = new Size(DialogLayout.ScaleWidth(640, Font), DialogLayout.ScaleWidth(420, Font));

            RebuildDerivedFonts();

            root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Padding = new Padding(0), Margin = new Padding(0) };
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, DialogLayout.ScaleWidth(218, Font)));
            root.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Controls.Add(root);

            // ---- Beautified left navigation rail ----
            navSidebar = new TableLayoutPanel
            {
                Name = "settingsSidebar",
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 3,
                Padding = new Padding(10, 14, 11, 10),
                Margin = new Padding(0)
            };
            navSidebar.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            navSidebar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            navSidebar.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            navSidebar.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            DialogTheme.MarkSidebar(navSidebar);
            navSidebar.Paint += PaintSidebarDivider;
            root.Controls.Add(navSidebar, 0, 0);

            navBrandHost = new Panel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6, 0, 6, 12), Margin = new Padding(0) };
            DialogTheme.MarkSidebar(navBrandHost);
            var brandRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
            brandRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            brandRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            brandRow.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            DialogTheme.MarkSidebar(brandRow);
            if (DialogLayout.AppIcon != null)
            {
                navIconBitmap = DialogLayout.AppIcon.ToBitmap();
                navBrandIcon = new PictureBox
                {
                    Image = navIconBitmap,
                    Size = new Size(20, 20),
                    SizeMode = PictureBoxSizeMode.Zoom,
                    Anchor = AnchorStyles.Left,
                    Margin = new Padding(0, 1, 8, 0),
                    BackColor = Color.Transparent
                };
                brandRow.Controls.Add(navBrandIcon, 0, 0);
            }
            navBrandLabel = new Label
            {
                Name = "settingsBrandTitle",
                Text = "WordGit",
                Font = brandFont,
                AutoSize = true,
                Anchor = AnchorStyles.Left,
                Margin = new Padding(0)
            };
            brandRow.Controls.Add(navBrandLabel, 1, 0);
            navBrandHost.Controls.Add(brandRow);
            navSidebar.Controls.Add(navBrandHost, 0, 0);

            navigation.ItemHeight = Math.Max(36, Font.Height + 18);
            navigation.Items.AddRange(new object[]
            {
                UiText.SettingsTabGeneral,
                UiText.SettingsTabAi,
                UiText.SettingsTabStorage,
                UiText.SettingsTabUpdates,
                UiText.SettingsTabAbout
            });
            navigation.AccessibleName = UiText.SettingsTitle;
            DialogTheme.MarkSidebar(navigation);
            navigation.DrawItem += DrawNavItem;
            navigation.MouseMove += OnNavMouseMove;
            navigation.MouseLeave += (sender, args) =>
            {
                if (navHoverIndex != -1)
                {
                    navHoverIndex = -1;
                    navigation.Cursor = Cursors.Default;
                    navigation.Invalidate();
                }
            };
            navSidebar.Controls.Add(navigation, 0, 1);

            navFooter = new Panel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(6, 10, 4, 2), Margin = new Padding(0, 6, 0, 0) };
            DialogTheme.MarkSidebar(navFooter);
            navFooter.Paint += (sender, args) =>
            {
                var theme = PaneTheme.Current();
                using (var pen = new Pen(theme.Border))
                    args.Graphics.DrawLine(pen, 4, 0, Math.Max(4, navFooter.Width - 5), 0);
            };
            navVersion = new Label
            {
                Name = "settingsNavVersion",
                Text = "WordGit v" + AppInfo.DisplayVersion,
                AutoSize = true,
                Cursor = Cursors.Hand,
                Margin = new Padding(0)
            };
            DialogTheme.MarkMuted(navVersion);
            navVersion.Click += (sender, args) => ShowPage((int)SettingsPage.About);
            navFooter.Controls.Add(navVersion);
            navSidebar.Controls.Add(navFooter, 0, 2);

            // ---- Right content shell (pages + footer buttons) ----
            var contentShell = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 1,
                RowCount = 2,
                Padding = new Padding(18, 14, 16, 12),
                Margin = new Padding(0)
            };
            contentShell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            contentShell.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            contentShell.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            root.Controls.Add(contentShell, 1, 0);

            contentShell.Controls.Add(pageHost, 0, 0);
            pages.Add(BuildGeneral());
            pages.Add(BuildAi());
            pages.Add(BuildStorage());
            pages.Add(BuildUpdates());
            pages.Add(BuildAbout());
            foreach (var panel in pages) pageHost.Controls.Add(panel);

            var footerBar = new Panel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(0, 10, 0, 0), Margin = new Padding(0, 6, 0, 0) };
            footerBar.Paint += (sender, args) =>
            {
                var theme = PaneTheme.Current();
                using (var pen = new Pen(theme.Border))
                    args.Graphics.DrawLine(pen, 0, 0, footerBar.Width, 0);
            };
            var buttons = DialogLayout.Buttons(true);
            buttons.Margin = new Padding(0);
            var cancel = DialogLayout.Button(UiText.CommonCancel);
            cancel.DialogResult = DialogResult.Cancel;
            var save = DialogLayout.Button(UiText.SettingsSave);
            save.Name = "saveSettings";
            DialogTheme.MarkPrimary(save);
            save.Click += (sender, args) => Accept();
            buttons.Controls.Add(cancel);
            buttons.Controls.Add(save);
            footerBar.Controls.Add(buttons);
            contentShell.Controls.Add(footerBar, 0, 1);
            AcceptButton = save;
            CancelButton = cancel;

            navigation.SelectedIndexChanged += (sender, args) => ShowPage(navigation.SelectedIndex);
            navigation.SelectedIndex = Math.Max(0, Math.Min(pages.Count - 1, (int)page));
            pageHost.SizeChanged += (sender, args) => Wrap(pageHost.ClientSize.Width);
            Shown += (sender, args) =>
            {
                Wrap(pageHost.ClientSize.Width);
                OnPageActivated(navigation.SelectedIndex);
            };
            FontChanged += OnDialogFontChanged;
            FormClosed += (sender, args) =>
            {
                // Revert any unconfirmed live theme preview (including changes made after Reset).
                if (DialogResult != DialogResult.OK)
                    PaneTheme.Preference = committedThemePreference;
                if (testCancel != null) { testCancel.Cancel(); testCancel.Dispose(); testCancel = null; }
                if (updateCancel != null) { updateCancel.Cancel(); updateCancel.Dispose(); updateCancel = null; }
            };
            DialogLayout.UseCrispText(this);
        }

        private void RebuildDerivedFonts()
        {
            var oldNav = navBoldFont;
            var oldBrand = brandFont;
            var oldAbout = aboutTitleFont;
            navBoldFont = new Font(Font, FontStyle.Bold);
            brandFont = new Font(Font.FontFamily, Font.Size + 1.5f, FontStyle.Bold);
            aboutTitleFont = new Font(Font.FontFamily, Font.Size + 7f, FontStyle.Bold);
            if (oldNav != null) oldNav.Dispose();
            if (oldBrand != null) oldBrand.Dispose();
            if (oldAbout != null) oldAbout.Dispose();
        }

        private void OnDialogFontChanged(object sender, EventArgs args)
        {
            RebuildDerivedFonts();
            if (navBrandLabel != null) navBrandLabel.Font = brandFont;
            if (aboutTitleLabel != null) aboutTitleLabel.Font = aboutTitleFont;
            foreach (var heading in headings) heading.Font = navBoldFont;
            navigation.ItemHeight = Math.Max(36, Font.Height + 18);
            aiExtraPromptBox.Height = Font.Height * 3 + 12;
            root.ColumnStyles[0].Width = DialogLayout.ScaleWidth(218, Font);
            Wrap(pageHost.ClientSize.Width);
            navigation.Invalidate();
        }

        internal void ShowPage(int index)
        {
            if (index < 0 || index >= pages.Count) return;
            if (navigation.SelectedIndex != index) navigation.SelectedIndex = index;
            for (var i = 0; i < pages.Count; i++) pages[i].Visible = i == index;
            navigation.Invalidate();
            Wrap(pageHost.ClientSize.Width);
            if (Visible) OnPageActivated(index);
        }

        private void OnPageActivated(int index)
        {
            if (index == (int)SettingsPage.Storage && !storageLoaded && host != null)
            {
                storageLoaded = true;
                var _ = RefreshStorageStatsAsync();
            }
            else if (index == (int)SettingsPage.Updates && !envLoaded && host != null)
            {
                envLoaded = true;
                var _ = RefreshEnvironmentAsync();
            }
        }

        private void Wrap(int width)
        {
            var limit = Math.Max(140, width - SystemInformation.VerticalScrollBarWidth - 12);
            foreach (var label in wrapped) label.MaximumSize = new Size(limit, 0);
            foreach (var check in new[] { autoOpenWorkspace, autoOpenHistory, reminderEnabled, autoCheckUpdates, betaUpdates })
            {
                if (check == null || String.IsNullOrEmpty(check.Text)) continue;
                var boxTextW = Math.Max(80, limit - 24);
                var boxH = Math.Max(Font.Height + 6,
                    TextRenderer.MeasureText(check.Text, check.Font, new Size(boxTextW, int.MaxValue),
                        TextFormatFlags.WordBreak).Height + 4);
                check.AutoSize = false;
                check.MaximumSize = new Size(limit, 0);
                check.Size = new Size(limit, boxH);
            }
            if (sponsorNoteLabel != null)
            {
                var cardTextLimit = Math.Max(120, limit - 36);
                sponsorNoteLabel.MaximumSize = new Size(cardTextLimit, 0);
            }
        }

        // ---- Left navigation rail painting ----

        private void PaintSidebarDivider(object sender, PaintEventArgs args)
        {
            var theme = PaneTheme.Current();
            using (var pen = new Pen(theme.Border))
                args.Graphics.DrawLine(pen, navSidebar.Width - 1, 0, navSidebar.Width - 1, navSidebar.Height);
        }

        private void OnNavMouseMove(object sender, MouseEventArgs args)
        {
            var index = navigation.IndexFromPoint(args.Location);
            if (index < 0 || index >= navigation.Items.Count) index = -1;
            if (index != navHoverIndex)
            {
                navHoverIndex = index;
                navigation.Cursor = index >= 0 ? Cursors.Hand : Cursors.Default;
                navigation.Invalidate();
            }
        }

        private void DrawNavItem(object sender, DrawItemEventArgs args)
        {
            if (args.Index < 0 || args.Index >= navigation.Items.Count) return;
            var g = args.Graphics;
            var theme = PaneTheme.Current();
            var bounds = args.Bounds;
            var selected = (args.State & DrawItemState.Selected) == DrawItemState.Selected;
            var hovered = !selected && args.Index == navHoverIndex;

            using (var bg = new SolidBrush(theme.StripBg))
                g.FillRectangle(bg, bounds);

            var pill = new Rectangle(bounds.X + 1, bounds.Y + 2, Math.Max(10, bounds.Width - 3), Math.Max(10, bounds.Height - 4));
            g.SmoothingMode = SmoothingMode.AntiAlias;
            if (selected)
            {
                var pillBg = theme.SelectionBg;
                using (var path = RoundedRect(pill, 6))
                using (var fill = new SolidBrush(pillBg))
                    g.FillPath(fill, path);
                // Crisp 3px Fluent left accent indicator pill.
                var barHeight = Math.Max(14, pill.Height - 14);
                var barRect = new Rectangle(pill.X + 4, pill.Y + (pill.Height - barHeight) / 2, 3, barHeight);
                using (var barPath = RoundedRect(barRect, 2))
                using (var barFill = new SolidBrush(theme.Accent))
                    g.FillPath(barFill, barPath);
            }
            else if (hovered)
            {
                var hoverBg = theme.IsDark ? Color.FromArgb(60, 60, 60) : Color.FromArgb(222, 230, 241);
                using (var path = RoundedRect(pill, 6))
                using (var fill = new SolidBrush(hoverBg))
                    g.FillPath(fill, path);
            }

            var iconSize = 15f;
            var iconX = pill.X + 14f;
            var iconY = pill.Y + (pill.Height - iconSize) / 2f;
            var iconColor = selected ? theme.Accent : theme.MutedInk;
            DrawNavIcon(g, args.Index, new RectangleF(iconX, iconY, iconSize, iconSize), iconColor);

            var textX = (int)Math.Ceiling(iconX + iconSize + 9f);
            var textRect = new Rectangle(textX, pill.Y, Math.Max(10, pill.Right - textX - 6), pill.Height);
            var text = navigation.GetItemText(navigation.Items[args.Index]);
            var textFont = selected ? navBoldFont : Font;
            var textColor = selected ? (theme.IsDark ? theme.Ink : theme.Accent) : theme.Ink;
            TextRenderer.DrawText(g, text, textFont, textRect, textColor,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private static GraphicsPath RoundedRect(Rectangle rect, int radius)
        {
            var path = new GraphicsPath();
            var d = Math.Max(2, Math.Min(radius * 2, Math.Min(rect.Width, rect.Height)));
            path.AddArc(rect.X, rect.Y, d, d, 180, 90);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270, 90);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        // Crisp 15x15 geometric vector icons for each navigation page.
        private static void DrawNavIcon(Graphics g, int index, RectangleF box, Color color)
        {
            using (var pen = new Pen(color, 1.45f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
            using (var fill = new SolidBrush(color))
            {
                var l = box.Left;
                var t = box.Top;
                var w = box.Width;
                var h = box.Height;
                switch (index)
                {
                    case 0: // General & Appearance: horizontal sliders
                    {
                        var y1 = t + h * 0.30f;
                        var y2 = t + h * 0.72f;
                        g.DrawLine(pen, l + 1f, y1, l + w - 1f, y1);
                        g.DrawLine(pen, l + 1f, y2, l + w - 1f, y2);
                        g.FillEllipse(fill, l + w * 0.25f - 2.3f, y1 - 2.3f, 4.6f, 4.6f);
                        g.FillEllipse(fill, l + w * 0.70f - 2.3f, y2 - 2.3f, 4.6f, 4.6f);
                        break;
                    }
                    case 1: // AI Summary: four-point sparkle
                    {
                        var cx = l + w * 0.48f;
                        var cy = t + h * 0.52f;
                        var r = w * 0.40f;
                        var m = w * 0.12f;
                        var pts = new[]
                        {
                            new PointF(cx, cy - r),
                            new PointF(cx + m, cy - m),
                            new PointF(cx + r, cy),
                            new PointF(cx + m, cy + m),
                            new PointF(cx, cy + r),
                            new PointF(cx - m, cy + m),
                            new PointF(cx - r, cy),
                            new PointF(cx - m, cy - m),
                        };
                        g.DrawPolygon(pen, pts);
                        g.FillEllipse(fill, l + w * 0.79f - 1.2f, t + h * 0.18f - 1.2f, 2.4f, 2.4f);
                        break;
                    }
                    case 2: // Storage & Maintenance: database cylinder
                    {
                        var rx = l + 1.8f;
                        var rw = w - 3.6f;
                        var eh = h * 0.26f;
                        g.DrawEllipse(pen, rx, t + 1.2f, rw, eh);
                        g.DrawLine(pen, rx, t + 1.2f + eh / 2f, rx, t + h - 1.5f - eh / 2f);
                        g.DrawLine(pen, rx + rw, t + 1.2f + eh / 2f, rx + rw, t + h - 1.5f - eh / 2f);
                        g.DrawArc(pen, rx, t + h * 0.40f, rw, eh, 0, 180);
                        g.DrawArc(pen, rx, t + h - 1.5f - eh, rw, eh, 0, 180);
                        break;
                    }
                    case 3: // Updates & Diagnostics: circular refresh arrow
                    {
                        var r = new RectangleF(l + 1.8f, t + 1.8f, w - 3.6f, h - 3.6f);
                        g.DrawArc(pen, r, -40, 285);
                        var ax = l + w * 0.78f;
                        var ay = t + h * 0.27f;
                        g.DrawLines(pen, new[]
                        {
                            new PointF(ax - 3.4f, ay + 0.2f),
                            new PointF(ax + 0.4f, ay + 0.5f),
                            new PointF(ax + 0.1f, ay - 3.2f)
                        });
                        break;
                    }
                    default: // About WordGit: info circle
                    {
                        g.DrawEllipse(pen, l + 1.5f, t + 1.5f, w - 3f, h - 3f);
                        var cx = l + w * 0.50f;
                        g.FillEllipse(fill, cx - 1.1f, t + h * 0.27f - 1.1f, 2.2f, 2.2f);
                        g.DrawLine(pen, cx, t + h * 0.45f, cx, t + h * 0.74f);
                        break;
                    }
                }
            }
        }

        // ---- pages ----

        private TableLayoutPanel NewPage(string name)
        {
            var container = new Panel { Name = name, Dock = DockStyle.Fill, AutoScroll = true, Visible = false, Margin = new Padding(0) };
            var layout = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 1, Padding = new Padding(0, 0, 10, 4), Margin = new Padding(0) };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            container.Controls.Add(layout);
            layout.Tag = container;
            return layout;
        }

        private static void ApplyCardBorder(Label card)
        {
            DialogTheme.MarkCard(card);
            card.Paint += (sender, args) =>
            {
                var theme = PaneTheme.Current();
                using (var pen = new Pen(theme.Border))
                    args.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, card.Width - 1), Math.Max(0, card.Height - 1));
            };
        }

        private static Panel PageOf(TableLayoutPanel layout) { return (Panel)layout.Tag; }

        private static void Add(TableLayoutPanel layout, Control control)
        {
            layout.RowCount++;
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.Controls.Add(control, 0, layout.RowCount - 1);
        }

        private Label Heading(string text, bool first = false)
        {
            var label = DialogLayout.Label(text);
            label.Font = navBoldFont;
            label.Margin = new Padding(0, first ? 0 : 12, 0, 4);
            headings.Add(label);
            return label;
        }

        private Label Note(string text)
        {
            var label = DialogLayout.Label(text);
            DialogTheme.MarkMuted(label);
            label.Margin = new Padding(0, 2, 0, 6);
            wrapped.Add(label);
            return label;
        }

        private static Label Field(string text)
        {
            var label = DialogLayout.Label(text);
            label.Margin = new Padding(0, 6, 0, 2);
            return label;
        }

        private Panel BuildGeneral()
        {
            var layout = NewPage("settingsGeneral");
            Add(layout, Field(UiText.SettingsLanguage));
            languagePicker.AccessibleName = UiText.SettingsLanguage;
            languagePicker.Items.Add(new Choice("auto", UiText.SettingsLanguageAuto));
            var codes = current.Languages != null && current.Languages.Length > 0 ? current.Languages : UiLanguage.Codes;
            foreach (var code in codes) languagePicker.Items.Add(new Choice(code, NativeName(code)));
            languagePicker.SelectedIndex = Math.Max(0, IndexOf(languagePicker, current.Language));
            Add(layout, languagePicker);
            Add(layout, Note(UiText.SettingsLanguageImmediate));

            Add(layout, Field(UiText.SettingsTheme));
            themePicker.AccessibleName = UiText.SettingsTheme;
            themePicker.Items.Add(new Choice("auto", UiText.SettingsThemeAuto));
            themePicker.Items.Add(new Choice("light", UiText.SettingsThemeLight));
            themePicker.Items.Add(new Choice("dark", UiText.SettingsThemeDark));
            applyingThemeSelection = true;
            try { themePicker.SelectedIndex = Math.Max(0, IndexOf(themePicker, current.Theme)); }
            finally { applyingThemeSelection = false; }
            themePicker.SelectedIndexChanged += (sender, args) =>
            {
                if (applyingThemeSelection) return;
                var picked = themePicker.SelectedItem as Choice;
                if (picked == null) return;
                ApplyThemePreview(picked.Value);
            };
            Add(layout, themePicker);

            Add(layout, Heading(UiText.SettingsStartupPanesHeading));
            autoOpenWorkspace.Text = UiText.SettingsAutoOpenWorkspace;
            autoOpenWorkspace.Checked = current.AutoOpenWorkspace;
            Add(layout, autoOpenWorkspace);
            autoOpenHistory.Text = UiText.SettingsAutoOpenHistory;
            autoOpenHistory.Checked = current.AutoOpenHistory;
            Add(layout, autoOpenHistory);
            Add(layout, Note(UiText.SettingsStartupPanesNote));

            Add(layout, Field(UiText.SettingsWorkspaceDock));
            workspaceDockPicker.AccessibleName = UiText.SettingsWorkspaceDock;
            workspaceDockPicker.Items.Add(new Choice("left", UiText.SettingsDockLeftDefault));
            workspaceDockPicker.Items.Add(new Choice("right", UiText.SettingsDockRight));
            workspaceDockPicker.SelectedIndex = Math.Max(0, IndexOf(workspaceDockPicker, AppSettings.NormalizeDock(current.WorkspaceDock, "left")));
            Add(layout, workspaceDockPicker);

            Add(layout, Field(UiText.SettingsHistoryDock));
            historyDockPicker.AccessibleName = UiText.SettingsHistoryDock;
            historyDockPicker.Items.Add(new Choice("right", UiText.SettingsDockRightDefault));
            historyDockPicker.Items.Add(new Choice("left", UiText.SettingsDockLeft));
            historyDockPicker.SelectedIndex = Math.Max(0, IndexOf(historyDockPicker, AppSettings.NormalizeDock(current.HistoryDock, "right")));
            Add(layout, historyDockPicker);

            Add(layout, Field(UiText.SettingsTabsPosition));
            tabsPositionPicker.AccessibleName = UiText.SettingsTabsPosition;
            tabsPositionPicker.Items.Add(new Choice("top", UiText.SettingsTabsTop));
            tabsPositionPicker.Items.Add(new Choice("sidebar", UiText.SettingsTabsSidebar));
            tabsPositionPicker.SelectedIndex = Math.Max(0, IndexOf(tabsPositionPicker, AppSettings.NormalizeTabsPosition(current.TabsPosition)));
            Add(layout, tabsPositionPicker);
            hideSingleTopTab.Text = UiText.SettingsHideSingleTopTab;
            hideSingleTopTab.Checked = current.HideSingleTopTab;
            var initialTabsChoice = tabsPositionPicker.SelectedItem as Choice;
            hideSingleTopTab.Enabled = initialTabsChoice != null && initialTabsChoice.Value == "top";
            tabsPositionPicker.SelectedIndexChanged += (sender, args) =>
            {
                var picked = tabsPositionPicker.SelectedItem as Choice;
                hideSingleTopTab.Enabled = picked != null && picked.Value == "top";
            };
            Add(layout, hideSingleTopTab);
            Add(layout, Note(UiText.SettingsPaneLayoutNote));

            Add(layout, Field(UiText.SettingsRecentClosedLimit));
            recentClosedLimit.AccessibleName = UiText.SettingsRecentClosedLimit;
            PopulateRecentClosedChoices();
            Add(layout, recentClosedLimit);
            Add(layout, Note(UiText.SettingsRecentClosedNote));

            Add(layout, Heading(UiText.SettingsAuthorHeading));
            Add(layout, Field(UiText.SettingsAuthorName));
            authorName.Text = current.AuthorName;
            authorName.AccessibleName = UiText.SettingsAuthorName;
            Add(layout, authorName);
            Add(layout, Field(UiText.SettingsAuthorEmail));
            authorEmail.Text = current.AuthorEmail;
            authorEmail.AccessibleName = UiText.SettingsAuthorEmail;
            Add(layout, authorEmail);
            Add(layout, Note(UiText.SettingsAuthorNote));

            Add(layout, Heading(UiText.SettingsReminderHeading));
            reminderEnabled.Text = UiText.SettingsReminderEnabled;
            reminderEnabled.Checked = current.ReminderEnabled;
            Add(layout, reminderEnabled);
            Add(layout, Field(UiText.SettingsReminderMinutes));
            reminderMinutes.AccessibleName = UiText.SettingsReminderMinutes;
            var minutes = MinuteChoices.Where(value => value >= current.MinReminderMinutes && value <= current.MaxReminderMinutes).ToList();
            if (!minutes.Contains(current.ReminderMinutes) && current.ReminderMinutes > 0) minutes.Add(current.ReminderMinutes);
            minutes.Sort();
            foreach (var value in minutes) reminderMinutes.Items.Add(new Choice(value.ToString(System.Globalization.CultureInfo.InvariantCulture), value.ToString(System.Globalization.CultureInfo.CurrentCulture)));
            reminderMinutes.SelectedIndex = Math.Max(0, IndexOf(reminderMinutes, current.ReminderMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            reminderMinutes.Enabled = reminderEnabled.Checked;
            reminderEnabled.CheckedChanged += (sender, args) => reminderMinutes.Enabled = reminderEnabled.Checked;
            Add(layout, reminderMinutes);
            return PageOf(layout);
        }

        private void ApplyTestStatusColor()
        {
            var theme = PaneTheme.Current();
            testStatus.ForeColor = testStatusTone == "ok" ? theme.CleanInk
                : testStatusTone == "error" ? theme.ErrorInk
                : theme.MutedInk;
        }

        private void ApplyThemePreview(string preference)
        {
            PaneTheme.Preference = String.IsNullOrEmpty(preference) ? "auto" : preference;
            DialogTheme.Refresh(this);
            ApplyTestStatusColor();
            navSidebar.Invalidate(true);
            navigation.Invalidate();
        }

        private Panel BuildAi()
        {
            var layout = NewPage("settingsAi");
            var intro = DialogLayout.Label(UiText.SettingsAiIntro);
            wrapped.Add(intro);
            Add(layout, intro);

            Add(layout, Field(UiText.AiPreset));
            presetPicker.AccessibleName = UiText.AiPreset;
            foreach (var preset in AiCommitSettings.Presets) presetPicker.Items.Add(preset);
            presetPicker.SelectedIndex = MatchPresetIndex(current.AiBaseUrl);
            presetPicker.SelectedIndexChanged += (sender, args) =>
            {
                if (applyingPreset) return;
                var preset = presetPicker.SelectedItem as AiPreset;
                if (preset == null || String.IsNullOrEmpty(preset.BaseUrl)) return;
                applyingPreset = true;
                try { baseUrlBox.Text = preset.BaseUrl; modelBox.Text = preset.Model; }
                finally { applyingPreset = false; }
            };
            Add(layout, presetPicker);

            Add(layout, Field(UiText.AiBaseUrl));
            baseUrlBox.AccessibleName = UiText.AiBaseUrl;
            baseUrlBox.Text = current.AiBaseUrl;
            Add(layout, baseUrlBox);
            Add(layout, Field(UiText.AiModel));
            modelBox.AccessibleName = UiText.AiModel;
            modelBox.Text = current.AiModel;
            Add(layout, modelBox);

            Add(layout, Field(UiText.SettingsApiKey));
            var keyRow = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
            keyRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            keyRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            showKey.Text = UiText.SettingsShowKey;
            showKey.CheckedChanged += (sender, args) => apiKeyBox.UseSystemPasswordChar = !showKey.Checked;
            keyRow.Controls.Add(apiKeyBox, 0, 0);
            keyRow.Controls.Add(showKey, 1, 0);
            Add(layout, keyRow);
            keyKept = Note(UiText.SettingsApiKeyKept);
            keyKept.Name = "apiKeyKept";
            keyKept.Visible = current.HasApiKey;
            Add(layout, keyKept);

            Add(layout, Field(UiText.AiStyle));
            stylePicker.AccessibleName = UiText.AiStyle;
            stylePicker.Items.Add(UiText.AiStyleDetailed);
            stylePicker.Items.Add(UiText.AiStyleConcise);
            stylePicker.SelectedIndex = current.AiStyle == "concise" ? 1 : 0;
            Add(layout, stylePicker);

            Add(layout, Field(UiText.SettingsAiLanguage));
            aiLanguagePicker.AccessibleName = UiText.SettingsAiLanguage;
            aiLanguagePicker.Items.Add(new Choice("auto", UiText.SettingsAiLanguageAuto));
            aiLanguagePicker.Items.Add(new Choice("zh-CN", NativeName("zh-CN")));
            aiLanguagePicker.Items.Add(new Choice("en", NativeName("en")));
            aiLanguagePicker.SelectedIndex = Math.Max(0, IndexOf(aiLanguagePicker, current.AiLanguage));
            Add(layout, aiLanguagePicker);

            Add(layout, Field(UiText.SettingsAiExtraPrompt));
            aiExtraPromptBox.AccessibleName = UiText.SettingsAiExtraPrompt;
            aiExtraPromptBox.Height = Font.Height * 3 + 12;
            aiExtraPromptBox.Text = current.AiExtraPrompt ?? "";
            Add(layout, aiExtraPromptBox);
            Add(layout, Note(UiText.SettingsAiExtraPromptNote));

            var clear = DialogLayout.Button(UiText.AiClear);
            clear.Name = "clearAiSettings";
            clear.Margin = new Padding(0, 0, 6, 4);
            clear.Click += (sender, args) =>
            {
                clearAi = true;
                applyingPreset = true;
                try { presetPicker.SelectedIndex = 0; } finally { applyingPreset = false; }
                baseUrlBox.Text = modelBox.Text = apiKeyBox.Text = aiExtraPromptBox.Text = "";
                stylePicker.SelectedIndex = 0;
                aiLanguagePicker.SelectedIndex = 0;
                keyKept.Visible = false;
                testStatus.Visible = false;
            };
            testButton = DialogLayout.Button(UiText.AiTestButton);
            testButton.Name = "testAiConnection";
            testButton.Margin = new Padding(0, 0, 6, 4);
            testButton.Click += async (sender, args) => await TestConnectionAsync();
            var aiActions = DialogLayout.Buttons(false);
            aiActions.Margin = new Padding(0, 8, 0, 0);
            aiActions.WrapContents = true;
            aiActions.Controls.Add(clear);
            aiActions.Controls.Add(testButton);
            Add(layout, aiActions);
            wrapped.Add(testStatus);
            Add(layout, testStatus);
            Add(layout, Note(current.SecretProtection == "dpapi" ? UiText.SettingsAiPrivacy : UiText.SettingsAiPrivacyFile));
            return PageOf(layout);
        }

        // Sends a tiny request with the values as typed; an empty key field uses the stored key.
        internal async Task TestConnectionAsync()
        {
            if (testCancel != null) { testCancel.Cancel(); testCancel.Dispose(); }
            testCancel = new CancellationTokenSource();
            var token = testCancel.Token;
            var candidate = new AiCommitSettings
            {
                BaseUrl = baseUrlBox.Text.Trim(),
                Model = modelBox.Text.Trim(),
                ApiKey = apiKeyBox.Text.Trim(),
                Style = stylePicker.SelectedIndex == 1 ? "concise" : "detailed"
            };
            var useStoredKey = candidate.ApiKey.Length == 0 && current.HasApiKey && !clearAi;
            testButton.Enabled = false;
            testButton.Text = UiText.AiTesting;
            testStatusTone = "muted";
            ApplyTestStatusColor();
            testStatus.Text = UiText.AiTestSending;
            testStatus.Visible = true;
            try
            {
                if (useStoredKey) candidate.ApiKey = await Task.Run(() => ServiceClient.Connect().ApiKey());
                var ok = await CommitAssistant.TestConnectionAsync(candidate, token);
                if (IsDisposed) return;
                testStatusTone = "ok";
                ApplyTestStatusColor();
                testStatus.Text = "✓ " + ok;
            }
            catch (OperationCanceledException) { }
            catch (Exception error)
            {
                if (IsDisposed) return;
                testStatusTone = "error";
                ApplyTestStatusColor();
                testStatus.Text = "✕ " + error.Message;
            }
            finally
            {
                if (!IsDisposed)
                {
                    testButton.Enabled = true;
                    testButton.Text = UiText.AiTestButton;
                }
            }
        }

        private Panel BuildStorage()
        {
            var layout = NewPage("settingsStorage");
            Add(layout, Field(UiText.DataDirectoryLabel));
            var row = new TableLayoutPanel { ColumnCount = 3, RowCount = 1, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Dock = DockStyle.Top, Margin = new Padding(0) };
            row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            row.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            dataDirectory.AccessibleName = UiText.DataDirectoryLabel;
            dataDirectory.Text = SafeDataDirectory();
            var openDir = DialogLayout.Button(UiText.SettingsOpenDataDirectory);
            openDir.Name = "openDataDirectory";
            openDir.Margin = new Padding(6, 0, 0, 0);
            openDir.Enabled = host != null;
            openDir.Click += (sender, args) =>
            {
                if (host == null) return;
                try { host.OpenDataDirectory(this); }
                catch (Exception error) { ShowError(error); }
            };
            var move = DialogLayout.Button(UiText.DataDirectoryMove);
            move.Name = "changeDataDirectory";
            move.Margin = new Padding(6, 0, 0, 0);
            move.Enabled = host != null && host.CanMoveDataDirectory;
            move.Click += (sender, args) =>
            {
                if (host == null) return;
                // Close the modal Settings dialog first so the background migration window is not
                // obscured behind it or tied to its lifetime.
                DeferredAction = owner => host.MoveDataDirectory(owner);
                Close();
            };
            row.Controls.Add(dataDirectory, 0, 0);
            row.Controls.Add(openDir, 1, 0);
            row.Controls.Add(move, 2, 0);
            Add(layout, row);
            Add(layout, Note(UiText.SettingsStorageNote));

            Add(layout, Heading(UiText.SettingsStorageUsageHeading));
            ApplyCardBorder(storageUsage);
            storageUsage.Text = UiText.SettingsStorageLoading;
            wrapped.Add(storageUsage);
            Add(layout, storageUsage);

            var cacheActions = DialogLayout.Buttons(false);
            cacheActions.Margin = new Padding(0, 6, 0, 0);
            cacheActions.WrapContents = true;
            cleanCacheButton = DialogLayout.Button(UiText.SettingsCleanCache);
            cleanCacheButton.Name = "cleanCache";
            cleanCacheButton.Enabled = host != null;
            cleanCacheButton.Click += async (sender, args) => await CleanCacheAsync();
            refreshStorageButton = DialogLayout.Button(UiText.CommonRefresh);
            refreshStorageButton.Name = "refreshStorage";
            refreshStorageButton.Enabled = host != null;
            refreshStorageButton.Click += async (sender, args) => await RefreshStorageStatsAsync();
            cacheActions.Controls.Add(cleanCacheButton);
            cacheActions.Controls.Add(refreshStorageButton);
            Add(layout, cacheActions);
            DialogTheme.MarkMuted(cacheStatus);
            wrapped.Add(cacheStatus);
            Add(layout, cacheStatus);
            Add(layout, Note(UiText.SettingsStorageCleanNote));

            Add(layout, Heading(UiText.SettingsDocHistoryHeading));
            ApplyCardBorder(docHistorySummary);
            docHistorySummary.Text = host == null ? UiText.SettingsDocHistoryOffline : UiText.SettingsStorageLoading;
            wrapped.Add(docHistorySummary);
            Add(layout, docHistorySummary);

            var docActions = DialogLayout.Buttons(false);
            docActions.Margin = new Padding(0, 6, 0, 0);
            docActions.WrapContents = true;
            var manager = DialogLayout.Button(UiText.BindingTitle);
            manager.Name = "historyManager";
            manager.Enabled = host != null;
            manager.Click += async (sender, args) =>
            {
                using (var dialog = new HistoryManagerDialog(host.ActiveDocumentPath()))
                {
                    dialog.ShowDialog(DialogPlacement.Prepare(dialog, this));
                    if (dialog.Changed)
                    {
                        host.OnDocumentHistoryDeleted();
                        await RefreshStorageStatsAsync();
                    }
                }
            };
            docActions.Controls.Add(manager);
            deleteDocHistoryButton = DialogLayout.Button(UiText.SettingsDocHistoryDelete);
            deleteDocHistoryButton.Name = "deleteDocHistory";
            deleteDocHistoryButton.Enabled = false;
            deleteDocHistoryButton.Click += async (sender, args) => await PromptAndDeleteDocumentHistoryAsync();
            docActions.Controls.Add(deleteDocHistoryButton);
            Add(layout, docActions);
            DialogTheme.MarkMuted(docHistoryStatus);
            wrapped.Add(docHistoryStatus);
            Add(layout, docHistoryStatus);
            Add(layout, Note(UiText.SettingsDocHistoryNote));
            return PageOf(layout);
        }

        private void ApplyDocumentHistory(DocumentHistoryInfo info)
        {
            currentDocHistory = info ?? new DocumentHistoryInfo();
            docHistorySummary.Text = !String.IsNullOrEmpty(currentDocHistory.Summary)
                ? currentDocHistory.Summary
                : UiText.SettingsDocHistoryOffline;
            if (deleteDocHistoryButton != null && !deleteDocHistoryButton.IsDisposed)
                deleteDocHistoryButton.Enabled = host != null && currentDocHistory.CanDelete;
        }

        internal async Task RefreshStorageStatsAsync()
        {
            if (host == null) return;
            UiThread.EnsureContext();
            var activeDocument = host.ActiveDocumentPath();
            storageUsage.Text = UiText.SettingsStorageLoading;
            docHistorySummary.Text = UiText.SettingsStorageLoading;
            if (deleteDocHistoryButton != null) deleteDocHistoryButton.Enabled = false;
            if (refreshStorageButton != null) refreshStorageButton.Enabled = false;
            try
            {
                var stats = await Task.Run(() => host.StorageStats(activeDocument));
                if (IsDisposed) return;
                storageUsage.Text = String.IsNullOrEmpty(stats.Summary) ? UiText.SettingsStorageLoading : stats.Summary;
                if (!String.IsNullOrEmpty(stats.DataDirectory)) dataDirectory.Text = stats.DataDirectory;
                ApplyDocumentHistory(stats.DocumentHistory);
            }
            catch (Exception error)
            {
                if (!IsDisposed)
                {
                    var text = Diagnostics.FormatUserError(error);
                    storageUsage.Text = text;
                    docHistorySummary.Text = text;
                    currentDocHistory = new DocumentHistoryInfo();
                    if (deleteDocHistoryButton != null) deleteDocHistoryButton.Enabled = false;
                }
            }
            finally
            {
                if (refreshStorageButton != null && !refreshStorageButton.IsDisposed) refreshStorageButton.Enabled = true;
            }
        }

        internal async Task PromptAndDeleteDocumentHistoryAsync()
        {
            if (host == null || currentDocHistory == null || !currentDocHistory.CanDelete ||
                String.IsNullOrEmpty(currentDocHistory.Document) || String.IsNullOrEmpty(currentDocHistory.FileName))
                return;
            UiThread.EnsureContext();

            var targetDoc = currentDocHistory.Document;
            Tuple<string, bool> confirmed = null;
            if (ConfirmDeleteHistory != null)
            {
                confirmed = ConfirmDeleteHistory(currentDocHistory);
            }
            else
            {
                using (var dialog = new DeleteDocumentHistoryDialog(currentDocHistory.FileName, currentDocHistory.SizeText))
                {
                    if (dialog.ShowDialog(this) == DialogResult.OK)
                        confirmed = Tuple.Create(dialog.ConfirmedName, dialog.Acknowledged);
                }
            }
            if (confirmed == null) return;

            deleteDocHistoryButton.Enabled = false;
            deleteDocHistoryButton.Text = UiText.SettingsDocHistoryDeleting;
            docHistoryStatus.Visible = false;
            try
            {
                var result = await Task.Run(() => host.DeleteDocumentHistory(targetDoc, confirmed.Item1, confirmed.Item2));
                if (IsDisposed) return;
                if (result.Stats != null)
                {
                    if (!String.IsNullOrEmpty(result.Stats.Summary)) storageUsage.Text = result.Stats.Summary;
                    ApplyDocumentHistory(result.Stats.DocumentHistory);
                }
                else
                {
                    await RefreshStorageStatsAsync();
                }
                docHistoryStatus.Text = result.Message;
                docHistoryStatus.Visible = !String.IsNullOrEmpty(result.Message);
                host.OnDocumentHistoryDeleted();
            }
            catch (Exception error)
            {
                if (!IsDisposed)
                {
                    docHistoryStatus.Text = Diagnostics.FormatUserError(error);
                    docHistoryStatus.Visible = true;
                }
            }
            finally
            {
                if (!IsDisposed && deleteDocHistoryButton != null && !deleteDocHistoryButton.IsDisposed)
                {
                    deleteDocHistoryButton.Text = UiText.SettingsDocHistoryDelete;
                    deleteDocHistoryButton.Enabled = host != null && currentDocHistory != null && currentDocHistory.CanDelete;
                }
            }
        }

        internal async Task CleanCacheAsync()
        {
            if (host == null) return;
            UiThread.EnsureContext();
            cleanCacheButton.Enabled = false;
            cleanCacheButton.Text = UiText.SettingsCleaningCache;
            cacheStatus.Visible = false;
            try
            {
                var result = await Task.Run(() => host.CleanCache());
                if (IsDisposed) return;
                if (result.Stats != null && !String.IsNullOrEmpty(result.Stats.Summary))
                    storageUsage.Text = result.Stats.Summary;
                cacheStatus.Text = result.Message;
                cacheStatus.Visible = !String.IsNullOrEmpty(result.Message);
            }
            catch (Exception error)
            {
                if (!IsDisposed)
                {
                    cacheStatus.Text = Diagnostics.FormatUserError(error);
                    cacheStatus.Visible = true;
                }
            }
            finally
            {
                if (!IsDisposed)
                {
                    cleanCacheButton.Enabled = true;
                    cleanCacheButton.Text = UiText.SettingsCleanCache;
                }
            }
        }

        private Panel BuildUpdates()
        {
            var layout = NewPage("settingsUpdates");
            Add(layout, Heading(UiText.SettingsUpdatesHeading, true));
            autoCheckUpdates.Text = UiText.SettingsAutoCheckUpdates;
            autoCheckUpdates.Checked = current.AutoCheckUpdates;
            Add(layout, autoCheckUpdates);
            betaUpdates.Text = UiText.AboutBetaUpdates;
            betaUpdates.Checked = current.BetaUpdates;
            Add(layout, betaUpdates);

            var updateActions = DialogLayout.Buttons(false);
            updateActions.Margin = new Padding(0, 4, 0, 0);
            updateActions.WrapContents = true;
            checkUpdatesButton = DialogLayout.Button(UiText.AboutCheckUpdates);
            checkUpdatesButton.Name = "settingsCheckUpdates";
            checkUpdatesButton.Click += async (sender, args) => await CheckForUpdatesAsync();
            updateActions.Controls.Add(checkUpdatesButton);
            Add(layout, updateActions);
            ApplyCardBorder(updateStatus);
            wrapped.Add(updateStatus);
            Add(layout, updateStatus);

            Add(layout, Heading(UiText.SettingsEnvHeading));
            ApplyCardBorder(envSummary);
            envSummary.Text = UiText.SettingsEnvLoading;
            wrapped.Add(envSummary);
            Add(layout, envSummary);

            var envActions = DialogLayout.Buttons(false);
            envActions.Margin = new Padding(0, 2, 0, 0);
            envActions.WrapContents = true;
            var installGit = DialogLayout.Button(UiText.AboutInstallGit);
            installGit.Name = "settingsInstallGit";
            installGit.Click += (sender, args) =>
            {
                // Launch the modeless Git installer after closing Settings so closing Settings
                // never cancels or destroys an active MinGit download.
                DeferredAction = owner =>
                {
                    if (host != null) host.InstallGit(owner);
                    else GitSetup.Offer(owner, null);
                };
                Close();
            };
            envActions.Controls.Add(installGit);
            Add(layout, envActions);

            Add(layout, Heading(UiText.SettingsDiagnosticsHeading));
            Add(layout, Note(UiText.SettingsDiagnosticsNote));
            var tools = DialogLayout.Buttons(false);
            tools.Margin = new Padding(0, 4, 0, 0);
            tools.WrapContents = true;
            var export = DialogLayout.Button(UiText.DiagnosticsExport);
            export.Name = "exportDiagnostics";
            export.Enabled = host != null;
            export.Click += async (sender, args) => await ExportDiagnosticsAsync(export);
            var copy = DialogLayout.Button(UiText.AboutCopyDiagnostics);
            copy.Name = "copyDiagnostics";
            copy.Click += (sender, args) => CopyDiagnostics();
            var logs = DialogLayout.Button(UiText.AboutOpenLogs);
            logs.Name = "openLogs";
            logs.Click += (sender, args) => { if (host != null) host.OpenLogs(this); else Diagnostics.OpenLogDirectory(this); };
            tools.Controls.Add(export);
            tools.Controls.Add(copy);
            tools.Controls.Add(logs);
            Add(layout, tools);
            DialogTheme.MarkMuted(diagnosticsStatus);
            wrapped.Add(diagnosticsStatus);
            Add(layout, diagnosticsStatus);
            openExported.Text = UiText.DiagnosticsOpenFolder;
            openExported.LinkClicked += (sender, args) => RevealFile(exportedFile);
            Add(layout, openExported);
            return PageOf(layout);
        }

        internal async Task RefreshEnvironmentAsync()
        {
            if (host == null) return;
            envSummary.Text = UiText.SettingsEnvLoading;
            try
            {
                var summary = await Task.Run(() => host.EnvironmentSummary());
                if (!IsDisposed) envSummary.Text = String.IsNullOrEmpty(summary) ? UiText.SettingsEnvLoading : summary;
            }
            catch (Exception error)
            {
                if (!IsDisposed) envSummary.Text = Diagnostics.FormatUserError(error);
            }
        }

        internal async Task CheckForUpdatesAsync()
        {
            if (checkingUpdates || IsDisposed) return;
            checkingUpdates = true;
            checkUpdatesButton.Enabled = false;
            updateStatus.Text = UiText.UpdateChecking;
            updateStatus.Visible = true;
            if (updateCancel != null) { updateCancel.Cancel(); updateCancel.Dispose(); }
            updateCancel = new CancellationTokenSource();
            try
            {
                var includeBeta = betaUpdates.Checked;
                var result = host != null
                    ? await host.CheckUpdatesAsync(includeBeta, updateCancel.Token)
                    : await UpdateChecker.CheckAsync(AppInfo.DisplayVersion, includeBeta, updateCancel.Token);
                if (!IsDisposed)
                {
                    updateStatus.Text = result.Message;
                    if (result.State == UpdateState.Available && ReleaseVersion.Parse(result.Version) != null)
                    {
                        var captured = result;
                        DeferredAction = owner => UpdateDialog.ShowResult(owner, captured, true);
                        Close();
                    }
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception)
            {
                if (!IsDisposed) updateStatus.Text = UiText.AboutUpdateFailed;
            }
            finally
            {
                checkingUpdates = false;
                if (!IsDisposed) checkUpdatesButton.Enabled = true;
            }
        }

        internal void CopyDiagnostics()
        {
            try
            {
                var report = host != null
                    ? host.BuildDiagnosticsReport()
                    : Diagnostics.BuildReport(null, null, "Microsoft Word / COM Add-in");
                Clipboard.SetText(report);
                diagnosticsStatus.Text = UiText.AboutDiagnosticsCopied;
            }
            catch (ExternalException)
            {
                diagnosticsStatus.Text = UiText.AboutClipboardFailed;
            }
            catch (Exception error)
            {
                diagnosticsStatus.Text = Diagnostics.FormatUserError(error);
            }
            openExported.Visible = false;
            diagnosticsStatus.Visible = true;
        }

        private Panel BuildAbout()
        {
            var layout = NewPage("settingsAbout");
            var header = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 2,
                RowCount = 1,
                Margin = new Padding(0, 0, 0, 8)
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            if (DialogLayout.AppIcon != null)
            {
                aboutIconBitmap = DialogLayout.AppIcon.ToBitmap();
                var iconBox = new PictureBox
                {
                    Image = aboutIconBitmap,
                    Size = new Size(40, 40),
                    SizeMode = PictureBoxSizeMode.Zoom,
                    Anchor = AnchorStyles.Left | AnchorStyles.Top,
                    Margin = new Padding(0, 2, 12, 0),
                    BackColor = Color.Transparent
                };
                header.Controls.Add(iconBox, 0, 0);
            }

            var titleStack = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 2,
                Margin = new Padding(0)
            };
            titleStack.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            titleStack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            titleStack.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            aboutTitleLabel = DialogLayout.Label("WordGit");
            aboutTitleLabel.Font = aboutTitleFont;
            aboutTitleLabel.Margin = new Padding(0);
            var version = DialogLayout.Label(UiText.Format(UiText.AboutVersion, AppInfo.DisplayVersion));
            version.Name = "settingsAboutVersion";
            DialogTheme.MarkMuted(version);
            version.Margin = new Padding(0, 2, 0, 0);
            titleStack.Controls.Add(aboutTitleLabel, 0, 0);
            titleStack.Controls.Add(version, 0, 1);
            header.Controls.Add(titleStack, 1, 0);
            Add(layout, header);

            var desc = DialogLayout.Label(UiText.AboutDescription);
            desc.Margin = new Padding(0, 0, 0, 8);
            wrapped.Add(desc);
            Add(layout, desc);

            var primaryLinks = DialogLayout.Buttons(false);
            primaryLinks.Margin = new Padding(0, 2, 0, 0);
            primaryLinks.WrapContents = true;
            primaryLinks.Controls.Add(Link(UiText.SettingsAboutDocs, AppInfo.DocsUrl));
            primaryLinks.Controls.Add(Link(UiText.AboutRepository, AppInfo.ProjectUrl));
            primaryLinks.Controls.Add(Link(UiText.AboutReleases, AppInfo.ReleasesUrl));
            primaryLinks.Controls.Add(Link(UiText.AboutIssues, AppInfo.IssuesUrl));
            Add(layout, primaryLinks);

            var metaLinks = DialogLayout.Buttons(false);
            metaLinks.Margin = new Padding(0, 2, 0, 6);
            metaLinks.WrapContents = true;
            metaLinks.Controls.Add(Link(UiText.Format(UiText.AboutAuthorLink, AppInfo.Author), AppInfo.AuthorUrl));
            metaLinks.Controls.Add(Link("GPL-3.0-only", AppInfo.LicenseUrl));
            Add(layout, metaLinks);

            sponsorQrBitmap = DialogLayout.LoadSponsorQrBitmap();
            if (sponsorQrBitmap != null)
            {
                var qrSize = DialogLayout.ScaleWidth(240, Font);
                var sponsorCard = new TableLayoutPanel
                {
                    Name = "settingsSponsorCard",
                    Dock = DockStyle.Top,
                    AutoSize = true,
                    AutoSizeMode = AutoSizeMode.GrowAndShrink,
                    ColumnCount = 1,
                    RowCount = 3,
                    Padding = new Padding(16, 12, 16, 16),
                    Margin = new Padding(0, 6, 0, 6)
                };
                sponsorCard.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                sponsorCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                sponsorCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                sponsorCard.RowStyles.Add(new RowStyle(SizeType.AutoSize));
                DialogTheme.MarkCard(sponsorCard);
                sponsorCard.Paint += (sender, args) =>
                {
                    var theme = PaneTheme.Current();
                    using (var pen = new Pen(theme.Border))
                        args.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, sponsorCard.Width - 1), Math.Max(0, sponsorCard.Height - 1));
                };

                var sponsorTitle = Heading(UiText.SettingsSponsorHeading, true);
                sponsorTitle.Anchor = AnchorStyles.None;
                sponsorTitle.TextAlign = ContentAlignment.MiddleCenter;
                sponsorTitle.Margin = new Padding(0, 0, 0, 4);

                sponsorNoteLabel = DialogLayout.Label(UiText.SettingsSponsorNote);
                DialogTheme.MarkMuted(sponsorNoteLabel);
                sponsorNoteLabel.Anchor = AnchorStyles.None;
                sponsorNoteLabel.TextAlign = ContentAlignment.MiddleCenter;
                sponsorNoteLabel.Margin = new Padding(0, 0, 0, 12);

                var qrBox = new PictureBox
                {
                    Name = "settingsSponsorQr",
                    Image = sponsorQrBitmap,
                    Size = new Size(qrSize, qrSize),
                    SizeMode = PictureBoxSizeMode.Zoom,
                    Anchor = AnchorStyles.None,
                    Margin = new Padding(0),
                    BackColor = Color.White
                };

                sponsorCard.Controls.Add(sponsorTitle, 0, 0);
                sponsorCard.Controls.Add(sponsorNoteLabel, 0, 1);
                sponsorCard.Controls.Add(qrBox, 0, 2);
                Add(layout, sponsorCard);
            }

            Add(layout, Heading(UiText.SettingsResetHeading));
            Add(layout, Note(UiText.SettingsResetNote));
            var resetActions = DialogLayout.Buttons(false);
            resetActions.Margin = new Padding(0, 4, 0, 0);
            resetActions.WrapContents = true;
            var reset = DialogLayout.Button(UiText.SettingsResetButton);
            reset.Name = "resetSettings";
            reset.Click += (sender, args) => ResetToDefaults();
            resetActions.Controls.Add(reset);
            Add(layout, resetActions);
            DialogTheme.MarkMuted(resetStatus);
            wrapped.Add(resetStatus);
            Add(layout, resetStatus);
            return PageOf(layout);
        }

        private LinkLabel Link(string text, string url)
        {
            var link = new LinkLabel
            {
                Text = text,
                AutoSize = true,
                Margin = new Padding(0, 3, 16, 5),
                AccessibleName = text,
                LinkBehavior = LinkBehavior.HoverUnderline,
                Tag = url
            };
            link.LinkClicked += (sender, args) => AppInfo.OpenLink(this, url);
            return link;
        }

        internal bool ResetToDefaults()
        {
            var confirmed = ConfirmReset != null
                ? ConfirmReset()
                : ThemedMessageBox.Show(this, UiText.SettingsResetConfirm, UiText.SettingsTitle,
                    MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
            if (!confirmed) return false;
            try
            {
                var reset = SaveSettings(ServiceClient.Args("reset", true));
                current = reset ?? new AppSettings();
                Saved = current;
                committedThemePreference = String.IsNullOrEmpty(current.Theme) ? "auto" : current.Theme;
                PopulateFromCurrent();
                ApplyThemePreview(committedThemePreference);
                if (host != null) host.OnSettingsApplied();
                resetStatus.Text = UiText.SettingsResetDone;
                resetStatus.Visible = true;
                return true;
            }
            catch (Exception error)
            {
                ShowError(error);
                return false;
            }
        }

        private void PopulateRecentClosedChoices()
        {
            recentClosedLimit.Items.Clear();
            var values = RecentClosedChoices
                .Where(value => value >= current.MinRecentClosedLimit && value <= current.MaxRecentClosedLimit)
                .ToList();
            if (!values.Contains(current.RecentClosedLimit) &&
                current.RecentClosedLimit >= current.MinRecentClosedLimit &&
                current.RecentClosedLimit <= current.MaxRecentClosedLimit)
                values.Add(current.RecentClosedLimit);
            values.Sort();
            foreach (var value in values)
            {
                var label = value == 0
                    ? UiText.SettingsRecentClosedHidden
                    : value.ToString(System.Globalization.CultureInfo.CurrentCulture);
                recentClosedLimit.Items.Add(new Choice(value.ToString(System.Globalization.CultureInfo.InvariantCulture), label));
            }
            recentClosedLimit.SelectedIndex = Math.Max(0, IndexOf(recentClosedLimit,
                current.RecentClosedLimit.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }

        private void PopulateFromCurrent()
        {
            languagePicker.SelectedIndex = Math.Max(0, IndexOf(languagePicker, current.Language));
            applyingThemeSelection = true;
            try { themePicker.SelectedIndex = Math.Max(0, IndexOf(themePicker, current.Theme)); }
            finally { applyingThemeSelection = false; }
            autoOpenWorkspace.Checked = current.AutoOpenWorkspace;
            autoOpenHistory.Checked = current.AutoOpenHistory;
            workspaceDockPicker.SelectedIndex = Math.Max(0, IndexOf(workspaceDockPicker, AppSettings.NormalizeDock(current.WorkspaceDock, "left")));
            historyDockPicker.SelectedIndex = Math.Max(0, IndexOf(historyDockPicker, AppSettings.NormalizeDock(current.HistoryDock, "right")));
            tabsPositionPicker.SelectedIndex = Math.Max(0, IndexOf(tabsPositionPicker, AppSettings.NormalizeTabsPosition(current.TabsPosition)));
            hideSingleTopTab.Checked = current.HideSingleTopTab;
            var pickedTabsChoice = tabsPositionPicker.SelectedItem as Choice;
            hideSingleTopTab.Enabled = pickedTabsChoice != null && pickedTabsChoice.Value == "top";
            PopulateRecentClosedChoices();
            authorName.Text = current.AuthorName ?? "";
            authorEmail.Text = current.AuthorEmail ?? "";
            reminderEnabled.Checked = current.ReminderEnabled;
            reminderMinutes.SelectedIndex = Math.Max(0, IndexOf(reminderMinutes, current.ReminderMinutes.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            reminderMinutes.Enabled = reminderEnabled.Checked;

            clearAi = false;
            applyingPreset = true;
            try { presetPicker.SelectedIndex = MatchPresetIndex(current.AiBaseUrl); }
            finally { applyingPreset = false; }
            baseUrlBox.Text = current.AiBaseUrl ?? "";
            modelBox.Text = current.AiModel ?? "";
            apiKeyBox.Text = "";
            keyKept.Visible = current.HasApiKey;
            stylePicker.SelectedIndex = current.AiStyle == "concise" ? 1 : 0;
            aiLanguagePicker.SelectedIndex = Math.Max(0, IndexOf(aiLanguagePicker, current.AiLanguage));
            aiExtraPromptBox.Text = current.AiExtraPrompt ?? "";
            testStatus.Visible = false;

            autoCheckUpdates.Checked = current.AutoCheckUpdates;
            betaUpdates.Checked = current.BetaUpdates;
        }

        internal async Task ExportDiagnosticsAsync(Button button)
        {
            if (host == null) return;
            if (button != null) button.Enabled = false;
            diagnosticsStatus.Text = UiText.DiagnosticsExporting;
            diagnosticsStatus.Visible = true;
            openExported.Visible = false;
            try
            {
                var file = await Task.Run(() => host.ExportDiagnostics());
                if (IsDisposed) return;
                exportedFile = file;
                diagnosticsStatus.Text = UiText.Format(UiText.DiagnosticsExported, file);
                openExported.Visible = !String.IsNullOrEmpty(file);
            }
            catch (Exception error)
            {
                if (!IsDisposed) diagnosticsStatus.Text = Diagnostics.FormatUserError(error);
            }
            finally
            {
                if (button != null && !button.IsDisposed) button.Enabled = true;
            }
        }

        private static void RevealFile(string file)
        {
            if (String.IsNullOrEmpty(file)) return;
            try
            {
                using (Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + file + "\"") { UseShellExecute = true })) { }
            }
            catch (Exception error) { AppPaths.LogError("reveal diagnostics: " + error.Message); }
        }

        // ---- saving ----

        // The settings/set body for the current input, or null after telling the user what is wrong.
        internal Dictionary<string, object> BuildPatch()
        {
            var email = authorEmail.Text.Trim();
            if (email.Length != 0 && !EmailPattern.IsMatch(email))
            {
                Warn(SettingsPage.General, authorEmail, UiText.SettingsAuthorEmailInvalid);
                return null;
            }
            var url = baseUrlBox.Text.Trim();
            var model = modelBox.Text.Trim();
            var key = apiKeyBox.Text.Trim();
            var anyAi = url.Length != 0 || model.Length != 0 || key.Length != 0;
            if (anyAi)
            {
                if (url.Length == 0) { Warn(SettingsPage.Ai, baseUrlBox, UiText.SettingsNeedBaseUrl); return null; }
                try { CommitAssistant.ResolveChatEndpoint(url); }
                catch (InvalidOperationException error) { Warn(SettingsPage.Ai, baseUrlBox, error.Message); return null; }
                if (model.Length == 0) { Warn(SettingsPage.Ai, modelBox, UiText.SettingsNeedModel); return null; }
                var keyStored = current.HasApiKey && !clearAi;
                if (!AiCommitSettings.CheckLocalEndpoint(url) && key.Length == 0 && !keyStored)
                {
                    Warn(SettingsPage.Ai, apiKeyBox, UiText.SettingsNeedApiKey);
                    return null;
                }
            }
            var language = languagePicker.SelectedItem as Choice;
            var themeChoice = themePicker.SelectedItem as Choice;
            var aiLanguage = aiLanguagePicker.SelectedItem as Choice;
            var minutes = reminderMinutes.SelectedItem as Choice;
            var recentClosed = recentClosedLimit.SelectedItem as Choice;
            var workspaceDock = workspaceDockPicker.SelectedItem as Choice;
            var historyDock = historyDockPicker.SelectedItem as Choice;
            var tabsPosition = tabsPositionPicker.SelectedItem as Choice;
            var ai = ServiceClient.Args(
                "baseUrl", url,
                "model", model,
                "style", stylePicker.SelectedIndex == 1 ? "concise" : "detailed",
                "language", aiLanguage == null ? "auto" : aiLanguage.Value,
                "extraPrompt", aiExtraPromptBox.Text.Trim());
            if (clearAi) ai["clear"] = true;
            if (key.Length != 0) ai["apiKey"] = key;
            var reminder = ServiceClient.Args("enabled", reminderEnabled.Checked);
            if (minutes != null) reminder["minutes"] = Int32.Parse(minutes.Value, System.Globalization.CultureInfo.InvariantCulture);
            var panes = ServiceClient.Args(
                "autoOpenWorkspace", autoOpenWorkspace.Checked,
                "autoOpenHistory", autoOpenHistory.Checked,
                "workspaceDock", workspaceDock == null ? "left" : workspaceDock.Value,
                "historyDock", historyDock == null ? "right" : historyDock.Value,
                "tabsPosition", tabsPosition == null ? "top" : tabsPosition.Value,
                "hideSingleTopTab", hideSingleTopTab.Checked);
            if (recentClosed != null) panes["recentClosedLimit"] = Int32.Parse(recentClosed.Value, System.Globalization.CultureInfo.InvariantCulture);
            return ServiceClient.Args(
                "language", language == null ? "auto" : language.Value,
                "theme", themeChoice == null ? "auto" : themeChoice.Value,
                "panes", panes,
                "author", ServiceClient.Args("name", authorName.Text.Trim(), "email", email),
                "reminder", reminder,
                "updates", ServiceClient.Args("beta", betaUpdates.Checked, "autoCheck", autoCheckUpdates.Checked),
                "ai", ai);
        }

        internal bool Accept()
        {
            var patch = BuildPatch();
            if (patch == null) return false;
            try
            {
                Saved = SaveSettings(patch);
                committedThemePreference = Saved != null && !String.IsNullOrEmpty(Saved.Theme) ? Saved.Theme : PaneTheme.Preference;
                PaneTheme.Preference = committedThemePreference;
                DialogResult = DialogResult.OK;
                return true;
            }
            catch (Exception error)
            {
                ShowError(error);
                return false;
            }
        }

        private void Warn(SettingsPage page, Control field, string message)
        {
            ShowPage((int)page);
            if (Warning != null) Warning(message);
            else ThemedMessageBox.Show(this, message, "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            field.Focus();
        }

        private void ShowError(Exception error)
        {
            AppPaths.LogError("settings: " + error);
            ThemedMessageBox.Show(this, Diagnostics.FormatUserError(error), "WordGit", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        private string SafeDataDirectory()
        {
            try { return host == null ? "" : host.DataDirectory() ?? ""; }
            catch (Exception error) { AppPaths.LogError("data directory: " + error.Message); return ""; }
        }

        // Language names in their own language, so the choice is readable whatever is shown now.
        private static string NativeName(string code)
        {
            switch (code)
            {
                case "zh-CN": return "简体中文";
                case "en": return "English";
                default: return code;
            }
        }

        private static int IndexOf(ComboBox picker, string value)
        {
            for (var i = 0; i < picker.Items.Count; i++)
            {
                var choice = picker.Items[i] as Choice;
                if (choice != null && String.Equals(choice.Value, value, StringComparison.OrdinalIgnoreCase)) return i;
            }
            return -1;
        }

        private static int MatchPresetIndex(string baseUrl)
        {
            var trimmed = (baseUrl ?? "").Trim().TrimEnd('/');
            for (var i = 0; i < AiCommitSettings.Presets.Length - 1; i++)
                if (String.Equals(AiCommitSettings.Presets[i].BaseUrl, trimmed, StringComparison.OrdinalIgnoreCase)) return i;
            return String.IsNullOrEmpty(trimmed) ? 0 : AiCommitSettings.Presets.Length - 1;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                if (testCancel != null) { testCancel.Cancel(); testCancel.Dispose(); testCancel = null; }
                if (updateCancel != null) { updateCancel.Cancel(); updateCancel.Dispose(); updateCancel = null; }
                if (navBoldFont != null) { navBoldFont.Dispose(); navBoldFont = null; }
                if (brandFont != null) { brandFont.Dispose(); brandFont = null; }
                if (aboutTitleFont != null) { aboutTitleFont.Dispose(); aboutTitleFont = null; }
                if (navIconBitmap != null) { navIconBitmap.Dispose(); navIconBitmap = null; }
                if (aboutIconBitmap != null) { aboutIconBitmap.Dispose(); aboutIconBitmap = null; }
                if (sponsorQrBitmap != null) { sponsorQrBitmap.Dispose(); sponsorQrBitmap = null; }
            }
            base.Dispose(disposing);
        }

        // Reads the settings from the kernel and shows the dialog; true when the user saved.
        internal static bool ShowSettings(IWin32Window owner, SettingsPage page)
        {
            var settings = SharedSettings.Load();
            Action<IWin32Window> deferred;
            bool applied;
            using (var dialog = new SettingsDialog(settings, page, Host))
            {
                var result = dialog.ShowDialog(DialogPlacement.Prepare(dialog, owner));
                deferred = dialog.DeferredAction;
                applied = result == DialogResult.OK || dialog.Saved != null;
                if (applied)
                {
                    var ownerForm = owner as Form;
                    if (ownerForm != null) DialogTheme.Refresh(ownerForm);
                    if (Host != null) Host.OnSettingsApplied();
                }
            }
            if (deferred != null)
            {
                try { deferred(owner); }
                catch (Exception error)
                {
                    ThemedMessageBox.Show(owner, Diagnostics.FormatUserError(error), UiText.SettingsTitle,
                        MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            return applied;
        }
    }

    internal sealed class DeleteDocumentHistoryDialog : Form
    {
        private readonly string expectedFileName;
        private readonly CheckBox ackCheck;
        private readonly TextBox nameBox;
        private readonly Button confirmButton;

        internal string ConfirmedName { get { return (nameBox.Text ?? "").Trim(); } }
        internal bool Acknowledged { get { return ackCheck.Checked; } }
        internal bool IsReadyToDelete
        {
            get { return ackCheck.Checked && String.Equals(ConfirmedName, expectedFileName, StringComparison.Ordinal); }
        }

        internal DeleteDocumentHistoryDialog(string fileName, string sizeText)
        {
            expectedFileName = fileName ?? "";
            Text = UiText.SettingsDeleteHistoryTitle;
            Font = DialogLayout.UiFont;
            AutoScaleMode = AutoScaleMode.Font;
            if (DialogLayout.AppIcon != null) Icon = DialogLayout.AppIcon;
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MinimizeBox = MaximizeBox = false;
            ShowInTaskbar = false;

            var baseWidth = DialogLayout.ScaleWidth(490, Font);
            ClientSize = new Size(baseWidth, DialogLayout.ScaleWidth(290, Font));
            MinimumSize = new Size(baseWidth, 0);

            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Top,
                AutoSize = true,
                AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = 1,
                RowCount = 5,
                Padding = new Padding(16, 14, 16, 14),
                Margin = new Padding(0)
            };
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            for (var r = 0; r < 5; r++) layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            Controls.Add(layout);

            var displaySize = String.IsNullOrEmpty(sizeText) ? "0 B" : sizeText;
            var introLabel = DialogLayout.Label(UiText.Format(UiText.SettingsDeleteHistoryIntro, expectedFileName, displaySize));
            introLabel.Name = "deleteHistoryIntro";
            introLabel.Margin = new Padding(0, 0, 0, 10);
            layout.Controls.Add(introLabel, 0, 0);

            ackCheck = new CheckBox
            {
                Name = "deleteHistoryAck",
                Text = UiText.SettingsDeleteHistoryAck,
                AutoSize = false,
                UseCompatibleTextRendering = false,
                Margin = new Padding(0, 2, 0, 10)
            };
            layout.Controls.Add(ackCheck, 0, 1);

            var promptLabel = DialogLayout.Label(UiText.Format(UiText.SettingsDeleteHistoryNamePrompt, expectedFileName));
            promptLabel.Name = "deleteHistoryNamePrompt";
            promptLabel.Margin = new Padding(0, 2, 0, 5);
            layout.Controls.Add(promptLabel, 0, 2);

            nameBox = new TextBox
            {
                Name = "deleteHistoryName",
                Dock = DockStyle.Top,
                Margin = new Padding(0, 0, 0, 6),
                AccessibleName = expectedFileName
            };
            layout.Controls.Add(nameBox, 0, 3);

            var actions = DialogLayout.Buttons(true);
            actions.Margin = new Padding(0, 10, 0, 0);
            var cancelButton = DialogLayout.Button(UiText.CommonCancel);
            cancelButton.Name = "cancelDeleteHistory";
            cancelButton.DialogResult = DialogResult.Cancel;
            cancelButton.MinimumSize = new Size(84, 0);
            cancelButton.Margin = new Padding(8, 0, 0, 0);
            confirmButton = DialogLayout.Button(UiText.SettingsDeleteHistoryConfirm);
            confirmButton.Name = "confirmDeleteHistory";
            confirmButton.Enabled = false;
            confirmButton.MinimumSize = new Size(116, 0);
            confirmButton.Margin = new Padding(0);
            DialogTheme.MarkSecondary(cancelButton);
            DialogTheme.MarkDanger(confirmButton);
            actions.Controls.Add(cancelButton);
            actions.Controls.Add(confirmButton);
            layout.Controls.Add(actions, 0, 4);

            CancelButton = cancelButton;
            ActiveControl = cancelButton;

            Action syncConfirm = () =>
            {
                var ready = !String.IsNullOrEmpty(expectedFileName) && IsReadyToDelete;
                confirmButton.Enabled = ready;
                AcceptButton = ready ? confirmButton : null;
            };
            ackCheck.CheckedChanged += (sender, args) => syncConfirm();
            nameBox.TextChanged += (sender, args) => syncConfirm();
            confirmButton.Click += (sender, args) =>
            {
                if (!IsReadyToDelete) return;
                DialogResult = DialogResult.OK;
                Close();
            };

            DialogLayout.UseCrispText(this);
            DialogLayout.FitContentHeight(this, layout, wrapWidth =>
            {
                introLabel.MaximumSize = new Size(wrapWidth, 0);
                promptLabel.MaximumSize = new Size(wrapWidth, 0);
                var boxTextW = Math.Max(100, wrapWidth - 26);
                var boxH = Math.Max(Font.Height + 8,
                    TextRenderer.MeasureText(ackCheck.Text, ackCheck.Font, new Size(boxTextW, int.MaxValue),
                        TextFormatFlags.WordBreak).Height + 6);
                ackCheck.MaximumSize = new Size(wrapWidth, 0);
                ackCheck.Size = new Size(wrapWidth, boxH);
                nameBox.Width = wrapWidth;
            });
        }
    }
}
