// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WordGit
{
    [ComVisible(true), Guid("7E3B9D42-5C81-4F2A-9B14-6D8E2A41C905"), ProgId(TopTabsPane.ProgId)]
    [ClassInterface(ClassInterfaceType.AutoDispatch)]
    public sealed class TopTabsPane : UserControl
    {
        internal const string ProgId = "WordGit.TopTabsPane";

        private sealed class StripCanvas : Control
        {
            internal StripCanvas()
            {
                SetStyle(
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.ResizeRedraw |
                    ControlStyles.UserPaint |
                    ControlStyles.Selectable,
                    true);
            }
        }

        private readonly StripCanvas strip = new StripCanvas { Name = "topTabsStrip", Dock = DockStyle.Fill };
        private readonly FlowLayoutPanel actionBar = new FlowLayoutPanel
        {
            Name = "topTabsActions",
            Dock = DockStyle.Right,
            AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink,
            WrapContents = false,
            FlowDirection = FlowDirection.LeftToRight,
            Padding = new Padding(4, 3, 6, 3),
            Margin = new Padding(0)
        };
        private readonly Button scrollLeft = new Button { Name = "scrollTabsLeft", Text = "‹", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 2, 0), Visible = false };
        private readonly Button scrollRight = new Button { Name = "scrollTabsRight", Text = "›", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 4, 0), Visible = false };
        private readonly Button newDoc = new Button { Name = "topNewDocument", Text = "+ " + UiText.WorkspaceNewDoc, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 4, 0) };
        private readonly Button openDoc = new Button { Name = "topOpenFile", Text = UiText.WorkspaceOpenFile, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, 0, 4, 0) };
        private readonly Button recentBtn = new Button { Name = "topRecentDocs", AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0), Visible = false };
        private readonly ImageList icons = WorkspaceIcons.Create();
        private readonly Timer timer = new Timer { Interval = 950 };
        private readonly ToolTip tips = new ToolTip();
        private readonly ContextMenuStrip tabOptions = new ContextMenuStrip();
        private readonly ContextMenuStrip recentMenu = new ContextMenuStrip();
        private readonly UserPreferenceChangedEventHandler themePreferenceHandler;

        private PaneTheme theme = PaneTheme.Current();
        private WorkspaceHost host;
        private string root;
        private string activePath;
        private readonly List<WorkspaceTab> openTabs = new List<WorkspaceTab>();
        private readonly List<WorkspaceTab> closedTabs = new List<WorkspaceTab>();
        private readonly List<Rectangle> tabRects = new List<Rectangle>();
        private Dictionary<string, string> tabHints = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        private Font badgeFont;
        private Font activeFont;
        private int scrollOffset;
        private int totalTabsWidth;
        private int hoverIndex = -1;
        private bool hoverAction;
        private WorkspaceTab contextTab;
        private WorkspaceTab dragTab;
        private Point dragStartPoint;
        private bool isDraggingTab;
        private bool suppressClickAfterDrag;

        public TopTabsPane()
        {
            DoubleBuffered = true;
            Font = DialogLayout.UiFont;
            Padding = new Padding(0);

            foreach (var button in new[] { scrollLeft, scrollRight, newDoc, openDoc, recentBtn })
            {
                button.Padding = new Padding(button == scrollLeft || button == scrollRight ? 4 : 6, 0, button == scrollLeft || button == scrollRight ? 4 : 6, 0);
                PaneTheme.ConfigureButton(button, false, () => theme);
            }

            actionBar.Controls.AddRange(new Control[] { scrollLeft, scrollRight, newDoc, openDoc, recentBtn });
            actionBar.Paint += (sender, args) =>
            {
                using (var pen = new Pen(theme.Border))
                {
                    args.Graphics.DrawLine(pen, 0, 3, 0, Math.Max(3, actionBar.Height - 4));
                    args.Graphics.DrawLine(pen, 0, actionBar.Height - 1, actionBar.Width, actionBar.Height - 1);
                }
            };

            Controls.Add(strip);
            Controls.Add(actionBar);

            strip.AccessibleName = UiText.WorkspaceTopTabsTitle;
            strip.AccessibleDescription = UiText.WorkspaceTabsDescription;
            scrollLeft.AccessibleName = UiText.WorkspaceScrollLeftTip;
            scrollRight.AccessibleName = UiText.WorkspaceScrollRightTip;
            newDoc.AccessibleName = UiText.WorkspaceNewDocTip;
            tips.SetToolTip(scrollLeft, UiText.WorkspaceScrollLeftTip);
            tips.SetToolTip(scrollRight, UiText.WorkspaceScrollRightTip);
            tips.SetToolTip(newDoc, UiText.WorkspaceNewDocTip);

            tabOptions.Opening += PopulateTabMenu;
            strip.ContextMenuStrip = tabOptions;

            strip.Paint += PaintStrip;
            strip.Resize += (sender, args) => { RecalculateLayout(); strip.Invalidate(); };
            strip.MouseDown += OnStripMouseDown;
            strip.MouseMove += OnStripMouseMove;
            strip.MouseUp += OnStripMouseUp;
            strip.MouseClick += OnStripMouseClick;
            strip.MouseDoubleClick += OnStripMouseDoubleClick;
            strip.MouseLeave += (sender, args) =>
            {
                if (hoverIndex != -1 || hoverAction)
                {
                    hoverIndex = -1;
                    hoverAction = false;
                    strip.Invalidate();
                }
            };
            strip.MouseWheel += (sender, args) =>
            {
                if (args.Delta == 0) return;
                ScrollBy(args.Delta > 0 ? -96 : 96);
            };
            strip.MouseCaptureChanged += (sender, args) =>
            {
                if (!strip.Capture && dragTab != null) ClearTabDrag();
            };

            scrollLeft.Click += (sender, args) => ScrollBy(-Math.Max(120, strip.ClientSize.Width * 2 / 3));
            scrollRight.Click += (sender, args) => ScrollBy(Math.Max(120, strip.ClientSize.Width * 2 / 3));
            newDoc.Click += (sender, args) => { if (host != null && host.NewDocument != null) host.NewDocument(); };
            openDoc.Click += (sender, args) => { if (host != null && host.PickDocument != null) host.PickDocument(); };
            recentBtn.Click += (sender, args) => ShowRecentDropdown();

            ApplyFontMetrics();
            FontChanged += (sender, args) => ApplyFontMetrics();

            timer.Tick += (sender, args) =>
            {
                if (dragTab != null) return;
                RefreshTheme();
                RefreshExternal();
            };
            VisibleChanged += (sender, args) =>
            {
                if (Visible) RefreshTheme();
                timer.Enabled = Visible && host != null && host.ReadTabs != null;
                if (timer.Enabled) RefreshExternal();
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

        internal static int DesiredClientHeight(Font font)
        {
            var f = font ?? DialogLayout.UiFont;
            return Math.Max(36, f.Height * 2 + 4);
        }

        internal static int RecommendedDockHeight(Font font)
        {
            var f = font ?? DialogLayout.UiFont;
            var ratio = Math.Max(1.0, f.Height / 15.0);
            return Math.Max(74, (int)Math.Round(76 * ratio));
        }

        internal WorkspaceTab[] OpenTabItems { get { return openTabs.ToArray(); } }
        internal WorkspaceTab[] ClosedTabItems { get { return closedTabs.ToArray(); } }
        internal int ScrollOffset { get { return scrollOffset; } }
        internal int MaxScrollOffset { get { return Math.Max(0, totalTabsWidth - Math.Max(0, strip.ClientSize.Width - 8)); } }

        internal Rectangle TabBounds(int index)
        {
            if (index < 0 || index >= tabRects.Count) return Rectangle.Empty;
            var raw = tabRects[index];
            return new Rectangle(raw.X - scrollOffset, raw.Y, raw.Width, raw.Height);
        }

        internal Rectangle TabCloseBounds(int index)
        {
            var bounds = TabBounds(index);
            return bounds.IsEmpty ? Rectangle.Empty : ActionRect(bounds);
        }

        internal void Configure(string folder, WorkspaceHost callbacks, string incomingDocument = null)
        {
            RefreshTheme();
            root = folder;
            host = callbacks;
            timer.Enabled = Visible && host != null && host.ReadTabs != null;
            RefreshExternal(incomingDocument);
        }

        internal void RefreshTheme()
        {
            var next = PaneTheme.Current();
            if (!ReferenceEquals(next, theme)) ApplyTheme(next);
        }

        private void ApplyFontMetrics()
        {
            if (badgeFont != null) badgeFont.Dispose();
            if (activeFont != null) activeFont.Dispose();
            badgeFont = new Font(Font.FontFamily, Math.Max(7.5f, Font.SizeInPoints - 1.3f), FontStyle.Regular, GraphicsUnit.Point);
            activeFont = new Font(Font, FontStyle.Bold);
            var btnHeight = Math.Max(28, Font.Height + 12);
            foreach (var button in new[] { scrollLeft, scrollRight, newDoc, openDoc, recentBtn })
                button.MinimumSize = new Size(button == scrollLeft || button == scrollRight ? 24 : 0, btnHeight);
            RecalculateLayout();
        }

        private void ApplyTheme(PaneTheme next)
        {
            theme = next;
            BackColor = theme.Canvas;
            ForeColor = theme.Ink;
            strip.BackColor = theme.Canvas;
            strip.ForeColor = theme.Ink;
            actionBar.BackColor = theme.Canvas;
            foreach (var button in new[] { scrollLeft, scrollRight, newDoc, openDoc, recentBtn })
                PaneTheme.ApplyButtonColors(button, theme, false);
            PaneTheme.ApplyMenuTheme(tabOptions, theme);
            PaneTheme.ApplyMenuTheme(recentMenu, theme);
            strip.Invalidate();
            actionBar.Invalidate();
            Invalidate(true);
        }

        internal void RefreshExternal(string incomingDocument = null)
        {
            if (host == null || host.ReadTabs == null || IsDisposed) return;
            WorkspaceTab[] all;
            string nextActive;
            try
            {
                all = host.ReadTabs() ?? new WorkspaceTab[0];
                nextActive = incomingDocument ?? (host.ActiveFile == null ? null : host.ActiveFile());
            }
            catch (COMException) { return; }

            var nextOpen = all.Where(t => t != null && !t.IsSection && !t.History && t.CanClose).ToList();
            var nextClosed = all.Where(t => t != null && !t.IsSection && t.History).ToList();
            var activeChanged = !String.Equals(activePath, nextActive, StringComparison.OrdinalIgnoreCase);
            var openMatches = nextOpen.Count == openTabs.Count &&
                nextOpen.Select((tab, idx) => tab.Matches(openTabs[idx])).All(m => m);
            var closedMatches = nextClosed.Count == closedTabs.Count &&
                nextClosed.Select((tab, idx) => tab.Matches(closedTabs[idx])).All(m => m);

            if (activeChanged) activePath = nextActive;
            if (!openMatches || !closedMatches)
            {
                openTabs.Clear();
                openTabs.AddRange(nextOpen);
                closedTabs.Clear();
                closedTabs.AddRange(nextClosed);
                tabHints = WorkspaceTab.FolderHints(openTabs.Concat(closedTabs));
                UpdateRecentButton();
                RecalculateLayout();
                if (activeChanged) EnsureActiveVisible();
                strip.Invalidate();
                return;
            }
            if (activeChanged)
            {
                EnsureActiveVisible();
                strip.Invalidate();
            }
        }

        private void UpdateRecentButton()
        {
            var show = closedTabs.Count > 0;
            var caption = show ? UiText.Format(UiText.WorkspaceRecentButton, closedTabs.Count) + " ▾" : "";
            if (recentBtn.Visible != show || recentBtn.Text != caption)
            {
                recentBtn.Text = caption;
                recentBtn.Visible = show;
                RecalculateLayout();
            }
        }

        private void RecalculateLayout()
        {
            tabRects.Clear();
            var stripHeight = Math.Max(34, strip.ClientSize.Height > 0 ? strip.ClientSize.Height : DesiredClientHeight(Font));
            var tabTop = 3;
            var tabHeight = Math.Max(28, stripHeight - tabTop - 1);
            var minWidth = DialogLayout.ScaleWidth(112, Font);
            var maxWidth = DialogLayout.ScaleWidth(236, Font);
            var x = 4;
            var measureFont = activeFont ?? Font;
            var pillFont = badgeFont ?? Font;

            for (var i = 0; i < openTabs.Count; i++)
            {
                var tab = openTabs[i];
                var name = String.IsNullOrEmpty(tab.DisplayName) ? Path.GetFileName(tab.Path) : tab.DisplayName;
                var text = (tab.IsModified ? "* " : "") + name;
                string hint;
                if (tabHints.TryGetValue(tab.Path, out hint) && !String.IsNullOrEmpty(hint))
                    text += "  " + hint;
                var textWidth = TextRenderer.MeasureText(text, measureFont, new Size(int.MaxValue, tabHeight),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
                var badgeExtra = 0;
                var badges = tab.Badges();
                if (badges.Length > 0)
                {
                    var primary = badges[0];
                    var bw = TextRenderer.MeasureText(primary.Text, pillFont, new Size(200, tabHeight),
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
                    badgeExtra = bw + 14;
                }
                var width = Math.Max(minWidth, Math.Min(maxWidth, 28 + textWidth + (tab.IsModified ? 4 : 0) + badgeExtra + 26));
                tabRects.Add(new Rectangle(x, tabTop, width, tabHeight));
                x += width + 3;
            }
            totalTabsWidth = Math.Max(0, x - 3 + 4);
            UpdateScrollState();
        }

        private void UpdateScrollState()
        {
            var max = MaxScrollOffset;
            if (scrollOffset > max) scrollOffset = max;
            if (scrollOffset < 0) scrollOffset = 0;
            var overflow = max > 0;
            if (scrollLeft.Visible != overflow || scrollRight.Visible != overflow)
            {
                scrollLeft.Visible = overflow;
                scrollRight.Visible = overflow;
                // Re-clamp once actionBar adjusts width.
                max = MaxScrollOffset;
                if (scrollOffset > max) scrollOffset = max;
            }
            scrollLeft.Enabled = scrollOffset > 0;
            scrollRight.Enabled = scrollOffset < max;
        }

        internal void ScrollBy(int delta)
        {
            var next = Math.Max(0, Math.Min(MaxScrollOffset, scrollOffset + delta));
            if (next == scrollOffset) return;
            scrollOffset = next;
            UpdateScrollState();
            strip.Invalidate();
        }

        private void EnsureActiveVisible()
        {
            if (String.IsNullOrEmpty(activePath)) return;
            var index = openTabs.FindIndex(t => String.Equals(t.Path, activePath, StringComparison.OrdinalIgnoreCase));
            if (index < 0 || index >= tabRects.Count) return;
            var raw = tabRects[index];
            var viewWidth = Math.Max(60, strip.ClientSize.Width - 6);
            if (raw.Left - 4 < scrollOffset)
                scrollOffset = Math.Max(0, raw.Left - 4);
            else if (raw.Right + 4 > scrollOffset + viewWidth)
                scrollOffset = Math.Min(MaxScrollOffset, raw.Right + 4 - viewWidth);
            UpdateScrollState();
        }

        private static Rectangle ActionRect(Rectangle tabBounds)
        {
            var size = Math.Min(20, Math.Max(16, tabBounds.Height - 8));
            return new Rectangle(tabBounds.Right - size - 4, tabBounds.Y + (tabBounds.Height - size) / 2, size, size);
        }

        private int HitTabIndex(Point location)
        {
            for (var i = 0; i < tabRects.Count; i++)
            {
                if (TabBounds(i).Contains(location)) return i;
            }
            return -1;
        }

        private void PaintStrip(object sender, PaintEventArgs args)
        {
            var g = args.Graphics;
            using (var bg = new SolidBrush(theme.Canvas))
                g.FillRectangle(bg, strip.ClientRectangle);
            using (var bottomPen = new Pen(theme.Border))
                g.DrawLine(bottomPen, 0, strip.Height - 1, strip.Width, strip.Height - 1);

            var iconIdx = icons.Images.IndexOfKey("word");
            var pillFont = badgeFont ?? Font;
            const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;

            for (var i = 0; i < openTabs.Count && i < tabRects.Count; i++)
            {
                var bounds = TabBounds(i);
                if (bounds.Right < 0 || bounds.Left > strip.Width) continue;

                var item = openTabs[i];
                var current = String.Equals(item.Path, activePath, StringComparison.OrdinalIgnoreCase);
                var draggingThis = isDraggingTab && dragTab != null &&
                    String.Equals(item.Path, dragTab.Path, StringComparison.OrdinalIgnoreCase);
                var hovered = i == hoverIndex;

                var fillColor = current
                    ? theme.Surface
                    : (hovered || draggingThis ? theme.SelectionBg : theme.StripBg);
                using (var fill = new SolidBrush(fillColor))
                    g.FillRectangle(fill, bounds);

                using (var border = new Pen(draggingThis ? theme.Accent : theme.Border))
                {
                    g.DrawLine(border, bounds.Left, bounds.Top, bounds.Right - 1, bounds.Top);
                    g.DrawLine(border, bounds.Left, bounds.Top, bounds.Left, bounds.Bottom - 1);
                    g.DrawLine(border, bounds.Right - 1, bounds.Top, bounds.Right - 1, bounds.Bottom - 1);
                    if (!current)
                        g.DrawLine(border, bounds.Left, bounds.Bottom - 1, bounds.Right - 1, bounds.Bottom - 1);
                }

                if (current)
                {
                    using (var surfaceJoin = new Pen(theme.Surface))
                        g.DrawLine(surfaceJoin, bounds.Left + 1, bounds.Bottom - 1, bounds.Right - 2, bounds.Bottom - 1);
                    using (var accent = new SolidBrush(theme.Accent))
                        g.FillRectangle(accent, bounds.Left, bounds.Top, bounds.Width, 3);
                }

                if (iconIdx >= 0)
                    icons.Draw(g, bounds.X + 7, bounds.Y + (bounds.Height - icons.ImageSize.Height) / 2, iconIdx);

                var action = ActionRect(bounds);
                var contentLeft = bounds.X + 26;
                var contentRight = action.Left - 3;
                var badges = item.Badges();
                if (badges.Length > 0 && contentRight - contentLeft > 74)
                {
                    var badge = badges[0];
                    var measured = TextRenderer.MeasureText(g, badge.Text, pillFont, new Size(160, bounds.Height),
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                    var pillWidth = measured.Width + 8;
                    var pillHeight = Math.Min(bounds.Height - 6, Math.Max(14, measured.Height + 2));
                    if (contentRight - pillWidth - 4 >= contentLeft + 52)
                    {
                        var pillRect = new Rectangle(contentRight - pillWidth, bounds.Y + (bounds.Height - pillHeight) / 2, pillWidth, pillHeight);
                        DrawTabBadge(g, pillRect, badge, pillFont);
                        contentRight = pillRect.Left - 4;
                    }
                }

                var textRect = new Rectangle(contentLeft, bounds.Y + 1, Math.Max(0, contentRight - contentLeft), bounds.Height - 1);
                var labelFont = current && activeFont != null ? activeFont : Font;
                if (item.IsModified && textRect.Width > 12)
                {
                    var starW = TextRenderer.MeasureText(g, "* ", labelFont, textRect.Size, flags | TextFormatFlags.NoPadding).Width;
                    TextRenderer.DrawText(g, "*", labelFont, new Rectangle(textRect.X, textRect.Y, Math.Min(textRect.Width, starW + 2), textRect.Height), theme.DirtyInk, flags);
                    textRect = new Rectangle(textRect.X + starW, textRect.Y, Math.Max(0, textRect.Width - starW), textRect.Height);
                }
                var name = String.IsNullOrEmpty(item.DisplayName) ? Path.GetFileName(item.Path) : item.DisplayName;
                string hint;
                if (tabHints.TryGetValue(item.Path, out hint) && !String.IsNullOrEmpty(hint))
                {
                    var nameWidth = Math.Min(textRect.Width, TextRenderer.MeasureText(g, name, labelFont, textRect.Size, flags).Width);
                    TextRenderer.DrawText(g, name, labelFont, new Rectangle(textRect.X, textRect.Y, nameWidth, textRect.Height), theme.Ink, flags | TextFormatFlags.EndEllipsis);
                    var hintX = textRect.X + nameWidth + 4;
                    if (textRect.Right - hintX > 10)
                        TextRenderer.DrawText(g, hint, Font, new Rectangle(hintX, textRect.Y, textRect.Right - hintX, textRect.Height), theme.MutedInk, flags | TextFormatFlags.EndEllipsis);
                }
                else
                {
                    TextRenderer.DrawText(g, name, labelFont, textRect, current ? theme.Ink : (hovered ? theme.Ink : theme.MutedInk), flags | TextFormatFlags.EndEllipsis);
                }

                if (hovered && hoverAction)
                {
                    using (var btnBg = new SolidBrush(theme.IsDark ? Color.FromArgb(55, 255, 255, 255) : Color.FromArgb(24, 0, 0, 0)))
                        g.FillRectangle(btnBg, action);
                }
                DrawTabAction(g, action, item.IsLocked, current || hovered);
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

        private void DrawTabAction(Graphics graphics, Rectangle bounds, bool locked, bool emphasized)
        {
            var x = bounds.X + bounds.Width / 2;
            var y = bounds.Y + bounds.Height / 2;
            var radius = Math.Max(3, bounds.Height / 5);
            var saved = graphics.Save();
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            var color = locked
                ? theme.Accent
                : (emphasized
                    ? (theme.IsDark ? Color.FromArgb(215, 222, 232) : Color.FromArgb(56, 72, 92))
                    : theme.MutedInk);
            using (var pen = new Pen(color, 1.35f))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                if (locked)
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
                    graphics.DrawLine(pen, x - radius, y - radius, x + radius, y + radius);
                    graphics.DrawLine(pen, x - radius, y + radius, x + radius, y - radius);
                }
            }
            graphics.Restore(saved);
        }

        private void ClearTabDrag()
        {
            var redraw = isDraggingTab;
            dragTab = null;
            isDraggingTab = false;
            if (strip.Cursor != Cursors.Default) strip.Cursor = Cursors.Default;
            if (redraw) strip.Invalidate();
        }

        private void OnStripMouseDown(object sender, MouseEventArgs args)
        {
            if (strip.CanFocus && !strip.Focused) strip.Focus();
            var hit = HitTabIndex(args.Location);
            if (args.Button == MouseButtons.Left)
            {
                suppressClickAfterDrag = false;
                if (host != null && host.ReorderTab != null && openTabs.Count >= 2 && hit >= 0 &&
                    !TabCloseBounds(hit).Contains(args.Location))
                {
                    dragTab = openTabs[hit];
                    dragStartPoint = args.Location;
                    isDraggingTab = false;
                    strip.Capture = true;
                    tips.Hide(strip);
                    return;
                }
                ClearTabDrag();
                return;
            }
            if (args.Button == MouseButtons.Right)
            {
                ClearTabDrag();
                contextTab = hit >= 0 ? openTabs[hit] : null;
            }
        }

        private void OnStripMouseMove(object sender, MouseEventArgs args)
        {
            if (dragTab != null)
            {
                if ((args.Button & MouseButtons.Left) == 0 && (Control.MouseButtons & MouseButtons.Left) == 0)
                {
                    ClearTabDrag();
                }
                else
                {
                    var currentIndex = openTabs.FindIndex(t => String.Equals(t.Path, dragTab.Path, StringComparison.OrdinalIgnoreCase));
                    if (openTabs.Count < 2 || currentIndex < 0)
                    {
                        ClearTabDrag();
                    }
                    else
                    {
                        if (!isDraggingTab && Math.Abs(args.X - dragStartPoint.X) >= 5)
                        {
                            isDraggingTab = true;
                            suppressClickAfterDrag = true;
                            strip.Cursor = Cursors.SizeWE;
                            strip.Invalidate();
                        }
                        if (isDraggingTab)
                        {
                            if (args.X < 14 && scrollOffset > 0) ScrollBy(-24);
                            else if (args.X > strip.ClientSize.Width - 14 && scrollOffset < MaxScrollOffset) ScrollBy(24);

                            var target = currentIndex;
                            while (target > 0)
                            {
                                var prev = TabBounds(target - 1);
                                if (args.X < prev.Left + prev.Width / 2) target--;
                                else break;
                            }
                            while (target < openTabs.Count - 1)
                            {
                                var next = TabBounds(target + 1);
                                if (args.X > next.Left + next.Width / 2) target++;
                                else break;
                            }
                            if (target != currentIndex)
                            {
                                if (host != null && host.ReorderTab != null)
                                    host.ReorderTab(dragTab.Path, target);
                                var moved = openTabs[currentIndex];
                                openTabs.RemoveAt(currentIndex);
                                openTabs.Insert(target, moved);
                                RecalculateLayout();
                                strip.Invalidate();
                            }
                        }
                        return;
                    }
                }
            }

            var hit = HitTabIndex(args.Location);
            var overAction = hit >= 0 && TabCloseBounds(hit).Contains(args.Location);
            if (hit != hoverIndex || overAction != hoverAction)
            {
                hoverIndex = hit;
                hoverAction = overAction;
                strip.Invalidate();
            }

            var tooltip = "";
            if (hit >= 0)
            {
                var item = openTabs[hit];
                var name = String.IsNullOrEmpty(item.DisplayName) ? Path.GetFileName(item.Path) : item.DisplayName;
                if (overAction)
                {
                    tooltip = item.IsLocked ? UiText.WorkspaceLockedTip : UiText.Format(UiText.WorkspaceCloseTab, name);
                }
                else
                {
                    var tags = new List<string>();
                    if (item.IsModified || item.IsUnsavedNew) tags.Add(UiText.WorkspaceBadgeUnsaved);
                    foreach (var badge in item.Badges()) tags.Add(badge.Text);
                    var header = (item.IsModified ? "* " : "") + name +
                        (tags.Count > 0 ? " [" + String.Join(" · ", tags) + "]" : "");
                    tooltip = String.IsNullOrEmpty(item.FullPath)
                        ? header + "\n" + UiText.WorkspaceTabTipHint
                        : header + "\n" + item.FullPath + "\n" + UiText.WorkspaceTabTipHint;
                }
            }
            if (tips.GetToolTip(strip) != tooltip) tips.SetToolTip(strip, tooltip);
        }

        private void OnStripMouseUp(object sender, MouseEventArgs args)
        {
            if (args.Button == MouseButtons.Left && dragTab != null)
            {
                var wasDragging = isDraggingTab;
                if (strip.Capture) strip.Capture = false;
                ClearTabDrag();
                if (wasDragging) RefreshExternal();
                return;
            }
            if (args.Button != MouseButtons.Middle) return;
            var hit = HitTabIndex(args.Location);
            if (hit < 0) return;
            var item = openTabs[hit];
            if (!item.IsLocked) CloseTab(item);
        }

        private void OnStripMouseClick(object sender, MouseEventArgs args)
        {
            if (args.Button != MouseButtons.Left) return;
            if (isDraggingTab || suppressClickAfterDrag)
            {
                suppressClickAfterDrag = false;
                return;
            }
            var hit = HitTabIndex(args.Location);
            if (hit < 0) return;
            var item = openTabs[hit];
            if (TabCloseBounds(hit).Contains(args.Location))
            {
                if (item.IsLocked)
                {
                    if (host != null && host.ToggleLockTab != null)
                    {
                        host.ToggleLockTab(item.Path);
                        RefreshExternal();
                    }
                }
                else CloseTab(item);
            }
            else if (host != null && host.OpenFile != null)
            {
                host.OpenFile(item.Path, root);
            }
        }

        private void OnStripMouseDoubleClick(object sender, MouseEventArgs args)
        {
            if (args.Button != MouseButtons.Left) return;
            ClearTabDrag();
            if (HitTabIndex(args.Location) < 0 && host != null && host.NewDocument != null)
                host.NewDocument();
        }

        private void CloseTab(WorkspaceTab item)
        {
            if (host == null || host.CloseFile == null || item == null) return;
            if (IsHandleCreated)
            {
                BeginInvoke(new Action(() =>
                {
                    if (IsDisposed) return;
                    host.CloseFile(item.Path);
                    RefreshExternal();
                }));
            }
            else
            {
                host.CloseFile(item.Path);
                RefreshExternal();
            }
        }

        private void ShowRecentDropdown()
        {
            if (closedTabs.Count == 0) return;
            recentMenu.Items.Clear();
            foreach (var closed in closedTabs)
            {
                var target = closed;
                var name = String.IsNullOrEmpty(target.DisplayName) ? Path.GetFileName(target.Path) : target.DisplayName;
                string hint;
                var label = tabHints.TryGetValue(target.Path, out hint) && !String.IsNullOrEmpty(hint)
                    ? name + "  (" + hint + ")"
                    : name;
                var item = recentMenu.Items.Add(label, null, (s, e) =>
                {
                    if (host != null && host.OpenFile != null) host.OpenFile(target.Path, root);
                });
                item.ToolTipText = target.FullPath ?? target.Path;
            }
            if (host != null && host.ClearHistory != null)
            {
                recentMenu.Items.Add(new ToolStripSeparator());
                recentMenu.Items.Add(UiText.WorkspaceClearHistory, null, (s, e) =>
                {
                    host.ClearHistory();
                    RefreshExternal();
                }).Name = "clearRecentHistory";
            }
            PaneTheme.ApplyMenuTheme(recentMenu, theme);
            recentMenu.Show(recentBtn, new Point(0, recentBtn.Height));
        }

        internal ContextMenuStrip TabMenuFor(WorkspaceTab tab, System.ComponentModel.CancelEventArgs args)
        {
            contextTab = tab;
            PopulateTabMenu(tabOptions, args);
            return tabOptions;
        }

        private void CopyText(string text)
        {
            if (String.IsNullOrEmpty(text)) return;
            try { Clipboard.SetText(text); }
            catch (ExternalException) { }
        }

        private void PopulateTabMenu(object sender, System.ComponentModel.CancelEventArgs args)
        {
            tabOptions.Items.Clear();
            var target = contextTab;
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
                            {
                                if (IsHandleCreated) BeginInvoke(new Action(() => { if (!IsDisposed) { host.EnableEditing(target.Path); RefreshExternal(); } }));
                                else { host.EnableEditing(target.Path); RefreshExternal(); }
                            }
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

                    var closeItem = tabOptions.Items.Add(UiText.Format(UiText.WorkspaceCloseTab, name), null, (s, e) => CloseTab(target));
                    closeItem.Name = "closeTab";
                    closeItem.Enabled = !target.IsLocked;

                    var hasUnlockedOthers = openTabs.Any(tab => !tab.IsLocked && !String.Equals(tab.Path, target.Path, StringComparison.OrdinalIgnoreCase));
                    var hasUnlockedAny = openTabs.Any(tab => !tab.IsLocked);

                    var closeOthersItem = tabOptions.Items.Add(UiText.WorkspaceCloseOthers, null, (s, e) =>
                    {
                        if (host != null && host.CloseOtherFiles != null)
                        {
                            if (IsHandleCreated) BeginInvoke(new Action(() => { if (!IsDisposed) { host.CloseOtherFiles(target.Path); RefreshExternal(); } }));
                            else { host.CloseOtherFiles(target.Path); RefreshExternal(); }
                        }
                    });
                    closeOthersItem.Name = "closeOtherTabs";
                    closeOthersItem.Enabled = hasUnlockedOthers && host != null && host.CloseOtherFiles != null;

                    var closeAllItem = tabOptions.Items.Add(UiText.WorkspaceCloseAllTabs, null, (s, e) =>
                    {
                        if (host != null && host.CloseAllFiles != null)
                        {
                            if (IsHandleCreated) BeginInvoke(new Action(() => { if (!IsDisposed) { host.CloseAllFiles(); RefreshExternal(); } }));
                            else { host.CloseAllFiles(); RefreshExternal(); }
                        }
                    });
                    closeAllItem.Name = "closeAllTabs";
                    closeAllItem.Enabled = hasUnlockedAny && host != null && host.CloseAllFiles != null;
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
                    tabOptions.Items.Add(UiText.WorkspaceCopyPath, null, (s, e) => CopyText(fileLocation)).Name = "copyTabPath";
                }
                else if (!String.IsNullOrEmpty(fileLocation) && fileLocation.Contains("://"))
                {
                    tabOptions.Items.Add(UiText.WorkspaceCopyPath, null, (s, e) => CopyText(fileLocation)).Name = "copyTabPath";
                }
                if (!String.IsNullOrEmpty(name))
                    tabOptions.Items.Add(UiText.WorkspaceCopyFileName, null, (s, e) => CopyText(name)).Name = "copyFileName";
            }

            if (closedTabs.Count > 0 && host != null && host.ClearHistory != null)
            {
                if (tabOptions.Items.Count > 0) tabOptions.Items.Add(new ToolStripSeparator());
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

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                SystemEvents.UserPreferenceChanged -= themePreferenceHandler;
                if (badgeFont != null) { badgeFont.Dispose(); badgeFont = null; }
                if (activeFont != null) { activeFont.Dispose(); activeFont = null; }
                timer.Dispose();
                tips.Dispose();
                tabOptions.Dispose();
                recentMenu.Dispose();
                icons.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
