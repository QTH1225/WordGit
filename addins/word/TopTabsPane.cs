// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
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
            private const int WmMouseActivate = 0x0021;
            private const int WmLButtonDown = 0x0201;
            private const int WmLButtonDblClk = 0x0203;
            private const int MaActivate = 1;
            private const int MaNoActivate = 3;
            private const uint GaRoot = 2;

            internal TopTabsPane Owner;

            internal StripCanvas()
            {
                SetStyle(
                    ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer |
                    ControlStyles.ResizeRedraw |
                    ControlStyles.UserPaint,
                    true);
                SetStyle(ControlStyles.Selectable, false);
                TabStop = false;
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WmMouseActivate)
                {
                    // Prevent Word's parent _WwF / OpusApp from returning MA_ACTIVATEANDEAT (which swallows
                    // the first click when focus is in the document canvas or a side task pane).
                    var root = IsHandleCreated ? GetAncestor(Handle, GaRoot) : IntPtr.Zero;
                    var fg = GetForegroundWindow();
                    m.Result = new IntPtr(root != IntPtr.Zero && root == fg ? MaNoActivate : MaActivate);
                    return;
                }
                if (m.Msg == WmLButtonDblClk && Owner != null)
                {
                    var raw = unchecked((int)m.LParam.ToInt64());
                    var pt = new Point((short)(raw & 0xFFFF), (short)((raw >> 16) & 0xFFFF));
                    if (Owner.HitScrollArrow(pt) != 0 || Owner.HitNewTabButton(pt) || Owner.HitTabIndex(pt) >= 0)
                    {
                        m.Msg = WmLButtonDown;
                        base.WndProc(ref m);
                        return;
                    }
                }
                base.WndProc(ref m);
            }

            [DllImport("user32.dll")]
            private static extern IntPtr GetAncestor(IntPtr hwnd, uint gaFlags);

            [DllImport("user32.dll")]
            private static extern IntPtr GetForegroundWindow();
        }

        private const int OverflowZoneWidth = 44; // 22px '‹' + 22px '›' only when tabs overflow

        private readonly StripCanvas strip = new StripCanvas { Name = "topTabsStrip", Dock = DockStyle.Fill };
        private readonly ImageList icons = WorkspaceIcons.Create();
        private readonly Timer timer = new Timer { Interval = 950 };
        private readonly ToolTip tips = new ToolTip();
        private readonly ContextMenuStrip tabOptions = new ContextMenuStrip();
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
        private int scrollOffset;
        private int totalTabsWidth;
        private int hoverIndex = -1;
        private bool hoverAction;
        private bool hoverNewButton;
        private int hoverScrollArrow; // -1 = left '‹', 1 = right '›', 0 = none
        private WorkspaceTab contextTab;
        private WorkspaceTab dragTab;
        private Point dragStartPoint;
        private bool isDraggingTab;
        private string pressedTabPath;
        private int pressedTabIndex = -1;
        private bool pressedOnClose;
        private bool pressedOnNewButton;
        private bool hostActive;

        internal Action LayoutTick;
        internal Action VisibilityRequirementChanged;
        internal IntPtr NativeParentHwnd;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                if (NativeParentHwnd != IntPtr.Zero)
                {
                    cp.Parent = NativeParentHwnd;
                    cp.Style = (cp.Style & unchecked((int)~0x80000000)) | 0x40000000 | 0x04000000;
                }
                return cp;
            }
        }

        public TopTabsPane()
        {
            SetStyle(ControlStyles.Selectable, false);
            DoubleBuffered = true;
            TabStop = false;
            Font = DialogLayout.UiFont;
            Padding = new Padding(0);

            strip.Owner = this;
            Controls.Add(strip);

            strip.AccessibleName = UiText.WorkspaceTopTabsTitle;
            strip.AccessibleDescription = UiText.WorkspaceTabsDescription;

            strip.Paint += PaintStrip;
            strip.Resize += (sender, args) => { RecalculateLayout(); strip.Invalidate(); };
            strip.MouseDown += OnStripMouseDown;
            strip.MouseMove += OnStripMouseMove;
            strip.MouseUp += OnStripMouseUp;
            strip.MouseDoubleClick += OnStripMouseDoubleClick;
            strip.MouseLeave += (sender, args) =>
            {
                if (hoverIndex != -1 || hoverAction || hoverNewButton || hoverScrollArrow != 0)
                {
                    hoverIndex = -1;
                    hoverAction = false;
                    hoverNewButton = false;
                    hoverScrollArrow = 0;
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
                if (!strip.Capture && isDraggingTab) ClearTabDrag();
            };

            ApplyFontMetrics();
            FontChanged += (sender, args) => ApplyFontMetrics();

            timer.Tick += (sender, args) =>
            {
                if (dragTab != null || UiThread.IsModalDialogOpen()) return;
                if (LayoutTick != null) LayoutTick();
                RefreshTheme();
                RefreshExternal();
            };
            VisibleChanged += (sender, args) =>
            {
                if (Visible) RefreshTheme();
                SyncPollingTimer();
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

        internal static int RecommendedBarHeight(Font font)
        {
            var f = font ?? DialogLayout.UiFont;
            return Math.Max(32, f.Height + Math.Max(15, (int)Math.Round(f.Height * 0.88)));
        }

        internal WorkspaceTab[] OpenTabItems { get { return openTabs.ToArray(); } }
        internal WorkspaceTab[] ClosedTabItems { get { return closedTabs.ToArray(); } }
        internal int ScrollOffset { get { return scrollOffset; } }

        internal bool HostActive
        {
            get { return hostActive; }
            set
            {
                if (hostActive == value) return;
                hostActive = value;
                SyncPollingTimer();
            }
        }

        private void SyncPollingTimer()
        {
            timer.Enabled = !IsDisposed && (hostActive || Visible) && host != null && host.ReadTabs != null;
        }

        internal bool ShouldCollapseForSingleTab
        {
            get { return SharedSettings.ReadHideSingleTopTab() && openTabs.Count <= 1; }
        }

        private bool ShowNewTabButton
        {
            get { return host != null && host.NewDocument != null && strip.ClientSize.Width > 68; }
        }

        private int NewButtonSize
        {
            get { return Math.Min(28, Math.Max(22, strip.ClientSize.Height - 8)); }
        }

        private int TrailingButtonReserve
        {
            get { return ShowNewTabButton ? NewButtonSize + 8 : 4; }
        }

        internal bool HasOverflow
        {
            get { return totalTabsWidth > Math.Max(0, strip.ClientSize.Width - TrailingButtonReserve); }
        }

        private int ViewportWidth
        {
            get
            {
                var w = strip.ClientSize.Width;
                if (HasOverflow)
                    return Math.Max(0, w - OverflowZoneWidth - TrailingButtonReserve);
                return Math.Max(0, w - TrailingButtonReserve);
            }
        }

        internal Rectangle NewTabButtonBounds
        {
            get
            {
                if (!ShowNewTabButton) return Rectangle.Empty;
                var size = NewButtonSize;
                var y = Math.Max(1, (strip.ClientSize.Height - 1 - size) / 2);
                int x;
                if (HasOverflow)
                {
                    x = strip.ClientSize.Width - OverflowZoneWidth - size - 4;
                }
                else
                {
                    var afterLast = tabRects.Count > 0 ? (tabRects[tabRects.Count - 1].Right - scrollOffset + 4) : 4;
                    x = Math.Min(strip.ClientSize.Width - size - 4, Math.Max(4, afterLast));
                }
                return x >= 2 ? new Rectangle(x, y, size, size) : Rectangle.Empty;
            }
        }

        private bool HitNewTabButton(Point location)
        {
            var box = NewTabButtonBounds;
            return !box.IsEmpty && box.Contains(location);
        }

        internal int MaxScrollOffset
        {
            get { return Math.Max(0, totalTabsWidth - ViewportWidth); }
        }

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

        private Rectangle LeftScrollBounds
        {
            get { return HasOverflow ? new Rectangle(strip.ClientSize.Width - OverflowZoneWidth, 0, OverflowZoneWidth / 2, strip.ClientSize.Height - 1) : Rectangle.Empty; }
        }

        private Rectangle RightScrollBounds
        {
            get { return HasOverflow ? new Rectangle(strip.ClientSize.Width - OverflowZoneWidth / 2, 0, OverflowZoneWidth / 2, strip.ClientSize.Height - 1) : Rectangle.Empty; }
        }

        internal void SeedInitialActiveTab(string key, string displayName)
        {
            if (IsDisposed || host != null || openTabs.Count != 0 || String.IsNullOrEmpty(key)) return;
            activePath = key;
            openTabs.Add(WorkspaceTab.Placeholder(key, displayName));
            RecalculateLayout();
            EnsureActiveVisible();
            strip.Invalidate();
        }

        internal void Configure(string folder, WorkspaceHost callbacks, string incomingDocument = null)
        {
            RefreshTheme();
            root = folder;
            host = callbacks;
            SyncPollingTimer();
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
            badgeFont = new Font(Font.FontFamily, Math.Max(7.5f, Font.SizeInPoints - 1.3f), FontStyle.Regular, GraphicsUnit.Point);
            RecalculateLayout();
        }

        private void ApplyTheme(PaneTheme next)
        {
            theme = next;
            BackColor = theme.Canvas;
            ForeColor = theme.Ink;
            strip.BackColor = theme.Canvas;
            strip.ForeColor = theme.Ink;
            PaneTheme.ApplyMenuTheme(tabOptions, theme);
            PaneTheme.ApplyToolTipTheme(tips, () => theme);
            strip.Invalidate();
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
                var prevCount = openTabs.Count;
                openTabs.Clear();
                openTabs.AddRange(nextOpen);
                closedTabs.Clear();
                closedTabs.AddRange(nextClosed);
                tabHints = WorkspaceTab.FolderHints(openTabs.Concat(closedTabs));
                RecalculateLayout();
                if (activeChanged) EnsureActiveVisible();
                if ((prevCount <= 1) != (openTabs.Count <= 1) && VisibilityRequirementChanged != null)
                    VisibilityRequirementChanged();
                strip.Invalidate();
                return;
            }
            if (activeChanged)
            {
                EnsureActiveVisible();
                strip.Invalidate();
            }
        }

        private void RecalculateLayout()
        {
            tabRects.Clear();
            var stripHeight = Math.Max(30, strip.ClientSize.Height > 0 ? strip.ClientSize.Height : RecommendedBarHeight(Font));
            var tabTop = 2;
            var tabHeight = Math.Max(26, stripHeight - tabTop);
            var minWidth = DialogLayout.ScaleWidth(116, Font);
            var maxWidth = DialogLayout.ScaleWidth(244, Font);
            var x = 2;
            var pillFont = badgeFont ?? Font;

            for (var i = 0; i < openTabs.Count; i++)
            {
                var tab = openTabs[i];
                var name = String.IsNullOrEmpty(tab.DisplayName) ? Path.GetFileName(tab.Path) : tab.DisplayName;
                var text = (tab.IsModified ? "* " : "") + name;
                string hint;
                if (tabHints.TryGetValue(tab.Path, out hint) && !String.IsNullOrEmpty(hint))
                    text += "  " + hint;
                var textWidth = TextRenderer.MeasureText(text, Font, new Size(int.MaxValue, tabHeight),
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix).Width;
                var badgeExtra = 0;
                var badges = tab.Badges();
                var maxBadges = Math.Min(2, badges.Length);
                for (var b = 0; b < maxBadges; b++)
                {
                    var bw = TextRenderer.MeasureText(badges[b].Text, pillFont, new Size(200, tabHeight),
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding).Width;
                    badgeExtra += bw + 12;
                }
                if (maxBadges > 0) badgeExtra += 2;
                var width = Math.Max(minWidth, Math.Min(maxWidth, 28 + textWidth + (tab.IsModified ? 4 : 0) + badgeExtra + 26));
                tabRects.Add(new Rectangle(x, tabTop, width, tabHeight));
                x += width + 1;
            }
            totalTabsWidth = Math.Max(0, x + 2);
            ClampScrollOffset();
        }

        private void ClampScrollOffset()
        {
            var max = MaxScrollOffset;
            if (scrollOffset > max) scrollOffset = max;
            if (scrollOffset < 0) scrollOffset = 0;
        }

        internal void ScrollBy(int delta)
        {
            var next = Math.Max(0, Math.Min(MaxScrollOffset, scrollOffset + delta));
            if (next == scrollOffset) return;
            scrollOffset = next;
            strip.Invalidate();
        }

        private void EnsureActiveVisible()
        {
            if (String.IsNullOrEmpty(activePath)) return;
            var index = openTabs.FindIndex(t => String.Equals(t.Path, activePath, StringComparison.OrdinalIgnoreCase));
            if (index < 0 || index >= tabRects.Count) return;
            var raw = tabRects[index];
            var viewWidth = Math.Max(60, ViewportWidth);
            if (raw.Left - 2 < scrollOffset)
                scrollOffset = Math.Max(0, raw.Left - 2);
            else if (raw.Right + 2 > scrollOffset + viewWidth)
                scrollOffset = Math.Min(MaxScrollOffset, raw.Right + 2 - viewWidth);
            ClampScrollOffset();
        }

        private static Rectangle ActionRect(Rectangle tabBounds)
        {
            var size = Math.Min(20, Math.Max(16, tabBounds.Height - 10));
            return new Rectangle(tabBounds.Right - size - 5, tabBounds.Y + (tabBounds.Height - size) / 2, size, size);
        }

        private int HitTabIndex(Point location)
        {
            if (HasOverflow && location.X >= strip.ClientSize.Width - OverflowZoneWidth)
                return -1;
            if (HitNewTabButton(location))
                return -1;
            for (var i = 0; i < tabRects.Count; i++)
            {
                if (TabBounds(i).Contains(location)) return i;
            }
            return -1;
        }

        private void PaintStrip(object sender, PaintEventArgs args)
        {
            var g = args.Graphics;
            var barBg = theme.IsDark ? Color.FromArgb(34, 34, 34) : Color.FromArgb(241, 244, 249);
            var activeBg = theme.IsDark ? Color.FromArgb(52, 52, 52) : Color.White;
            var hoverBg = theme.IsDark ? Color.FromArgb(43, 43, 43) : Color.FromArgb(228, 236, 248);

            using (var bg = new SolidBrush(barBg))
                g.FillRectangle(bg, strip.ClientRectangle);
            using (var bottomPen = new Pen(theme.Border))
                g.DrawLine(bottomPen, 0, strip.Height - 1, strip.Width, strip.Height - 1);

            var addBounds = NewTabButtonBounds;
            var clipLimit = HasOverflow
                ? Math.Max(0, (addBounds.IsEmpty ? strip.Width - OverflowZoneWidth : addBounds.Left - 2))
                : strip.Width;
            var prevClip = g.Clip;
            g.SetClip(new Rectangle(0, 0, clipLimit, strip.Height));

            var iconIdx = icons.Images.IndexOfKey("word");
            var pillFont = badgeFont ?? Font;
            const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix;

            var activeIndex = -1;
            for (var i = 0; i < openTabs.Count; i++)
            {
                if (String.Equals(openTabs[i].Path, activePath, StringComparison.OrdinalIgnoreCase))
                {
                    activeIndex = i;
                    break;
                }
            }

            for (var i = 0; i < openTabs.Count && i < tabRects.Count; i++)
            {
                var bounds = TabBounds(i);
                if (bounds.Right < 0 || bounds.Left > clipLimit) continue;

                var item = openTabs[i];
                var current = i == activeIndex;
                var draggingThis = isDraggingTab && dragTab != null &&
                    String.Equals(item.Path, dragTab.Path, StringComparison.OrdinalIgnoreCase);
                var hovered = i == hoverIndex;

                if (current || hovered || draggingThis)
                {
                    var fillBounds = current ? bounds : new Rectangle(bounds.X, bounds.Y, bounds.Width, Math.Max(0, bounds.Height - 1));
                    using (var fill = new SolidBrush(current ? activeBg : hoverBg))
                        g.FillRectangle(fill, fillBounds);
                }

                if (current || draggingThis)
                {
                    using (var border = new Pen(draggingThis ? theme.Accent : theme.Border))
                    {
                        g.DrawLine(border, bounds.Left, bounds.Top, bounds.Right - 1, bounds.Top);
                        g.DrawLine(border, bounds.Left, bounds.Top, bounds.Left, bounds.Bottom - 1);
                        g.DrawLine(border, bounds.Right - 1, bounds.Top, bounds.Right - 1, bounds.Bottom - 1);
                    }
                    if (current)
                    {
                        using (var accent = new SolidBrush(theme.Accent))
                            g.FillRectangle(accent, bounds.Left, bounds.Top, bounds.Width, 2);
                    }
                }
                else if (i + 1 != activeIndex && i + 1 != hoverIndex)
                {
                    using (var sep = new Pen(theme.Border))
                        g.DrawLine(sep, bounds.Right, bounds.Top + 6, bounds.Right, bounds.Bottom - 6);
                }

                if (iconIdx >= 0)
                    icons.Draw(g, bounds.X + 8, bounds.Y + (bounds.Height - icons.ImageSize.Height) / 2, iconIdx);

                var action = ActionRect(bounds);
                var contentLeft = bounds.X + 28;
                var contentRight = action.Left - 4;
                var badges = item.Badges();
                var maxBadges = Math.Min(2, badges.Length);
                for (var b = 0; b < maxBadges && contentRight - contentLeft > 74; b++)
                {
                    var badge = badges[b];
                    var measured = TextRenderer.MeasureText(g, badge.Text, pillFont, new Size(160, bounds.Height),
                        TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding);
                    var pillWidth = measured.Width + 8;
                    var pillHeight = Math.Min(bounds.Height - 8, Math.Max(14, measured.Height + 2));
                    if (contentRight - pillWidth - 4 >= contentLeft + 52)
                    {
                        var pillRect = new Rectangle(contentRight - pillWidth, bounds.Y + (bounds.Height - pillHeight) / 2, pillWidth, pillHeight);
                        DrawTabBadge(g, pillRect, badge, pillFont);
                        contentRight = pillRect.Left - 4;
                    }
                    else
                    {
                        break;
                    }
                }

                var textRect = new Rectangle(contentLeft, bounds.Y, Math.Max(0, contentRight - contentLeft), bounds.Height);
                if (item.IsModified && textRect.Width > 12)
                {
                    var starW = TextRenderer.MeasureText(g, "* ", Font, textRect.Size, flags | TextFormatFlags.NoPadding).Width;
                    TextRenderer.DrawText(g, "*", Font, new Rectangle(textRect.X, textRect.Y, Math.Min(textRect.Width, starW + 2), textRect.Height), theme.DirtyInk, flags);
                    textRect = new Rectangle(textRect.X + starW, textRect.Y, Math.Max(0, textRect.Width - starW), textRect.Height);
                }
                var name = String.IsNullOrEmpty(item.DisplayName) ? Path.GetFileName(item.Path) : item.DisplayName;
                var textInk = current ? theme.Ink : (hovered ? theme.Ink : theme.MutedInk);
                string hint;
                if (tabHints.TryGetValue(item.Path, out hint) && !String.IsNullOrEmpty(hint))
                {
                    var nameWidth = Math.Min(textRect.Width, TextRenderer.MeasureText(g, name, Font, textRect.Size, flags).Width);
                    TextRenderer.DrawText(g, name, Font, new Rectangle(textRect.X, textRect.Y, nameWidth, textRect.Height), textInk, flags | TextFormatFlags.EndEllipsis);
                    var hintX = textRect.X + nameWidth + 4;
                    if (textRect.Right - hintX > 10)
                        TextRenderer.DrawText(g, hint, Font, new Rectangle(hintX, textRect.Y, textRect.Right - hintX, textRect.Height), theme.MutedInk, flags | TextFormatFlags.EndEllipsis);
                }
                else
                {
                    TextRenderer.DrawText(g, name, Font, textRect, textInk, flags | TextFormatFlags.EndEllipsis);
                }

                if (hovered && hoverAction)
                {
                    using (var btnBg = new SolidBrush(theme.IsDark ? Color.FromArgb(60, 255, 255, 255) : Color.FromArgb(24, 0, 0, 0)))
                        g.FillRectangle(btnBg, action);
                }
                DrawTabAction(g, action, item.IsLocked, current || hovered);
            }

            g.Clip = prevClip;

            if (!addBounds.IsEmpty)
            {
                if (HasOverflow)
                {
                    using (var bg = new SolidBrush(barBg))
                        g.FillRectangle(bg, addBounds.X - 2, 0, addBounds.Width + 4, strip.Height - 1);
                }
                if (hoverNewButton)
                {
                    using (var h = new SolidBrush(hoverBg))
                        g.FillRectangle(h, addBounds);
                }
                DrawNewTabPlus(g, addBounds, hoverNewButton ? theme.Ink : theme.MutedInk);
            }

            if (HasOverflow)
            {
                var leftBox = LeftScrollBounds;
                var rightBox = RightScrollBounds;
                using (var bg = new SolidBrush(barBg))
                    g.FillRectangle(bg, leftBox.X, 0, OverflowZoneWidth, strip.Height - 1);
                using (var sep = new Pen(theme.Border))
                    g.DrawLine(sep, leftBox.X, 4, leftBox.X, strip.Height - 5);

                if (hoverScrollArrow == -1 && scrollOffset > 0)
                    using (var h = new SolidBrush(hoverBg)) g.FillRectangle(h, leftBox);
                if (hoverScrollArrow == 1 && scrollOffset < MaxScrollOffset)
                    using (var h = new SolidBrush(hoverBg)) g.FillRectangle(h, rightBox);

                TextRenderer.DrawText(g, "‹", Font, leftBox, scrollOffset > 0 ? theme.Ink : theme.MutedInk,
                    TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
                TextRenderer.DrawText(g, "›", Font, rightBox, scrollOffset < MaxScrollOffset ? theme.Ink : theme.MutedInk,
                    TextFormatFlags.SingleLine | TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix);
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

        private static void DrawNewTabPlus(Graphics graphics, Rectangle bounds, Color color)
        {
            var cx = bounds.X + bounds.Width / 2;
            var cy = bounds.Y + bounds.Height / 2;
            var arm = Math.Max(4, Math.Min(6, bounds.Height / 4));
            var saved = graphics.Save();
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            using (var pen = new Pen(color, 1.45f))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                graphics.DrawLine(pen, cx - arm, cy, cx + arm, cy);
                graphics.DrawLine(pen, cx, cy - arm, cx, cy + arm);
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

        private int HitScrollArrow(Point location)
        {
            if (!HasOverflow) return 0;
            if (LeftScrollBounds.Contains(location)) return -1;
            if (RightScrollBounds.Contains(location)) return 1;
            return 0;
        }

        internal void SimulateSingleClickAt(Point point)
        {
            OnStripMouseDown(strip, new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0));
            OnStripMouseUp(strip, new MouseEventArgs(MouseButtons.Left, 1, point.X, point.Y, 0));
        }

        private int DragThreshold
        {
            get { return Math.Max(8, DialogLayout.ScaleWidth(8, Font)); }
        }

        private void ResetPressState()
        {
            pressedTabPath = null;
            pressedTabIndex = -1;
            pressedOnClose = false;
            pressedOnNewButton = false;
        }

        private void OnStripMouseDown(object sender, MouseEventArgs args)
        {
            var arrow = HitScrollArrow(args.Location);
            if (arrow != 0)
            {
                if (args.Button == MouseButtons.Left)
                {
                    ResetPressState();
                    ClearTabDrag();
                    if (arrow == -1) ScrollBy(-Math.Max(120, ViewportWidth * 2 / 3));
                    else if (arrow == 1) ScrollBy(Math.Max(120, ViewportWidth * 2 / 3));
                }
                return;
            }

            if (HitNewTabButton(args.Location))
            {
                ResetPressState();
                ClearTabDrag();
                if (args.Button == MouseButtons.Left) pressedOnNewButton = true;
                else if (args.Button == MouseButtons.Right) contextTab = null;
                return;
            }

            var hit = HitTabIndex(args.Location);
            if (args.Button == MouseButtons.Left)
            {
                if (hit >= 0)
                {
                    var tab = openTabs[hit];
                    var onClose = TabCloseBounds(hit).Contains(args.Location);
                    pressedTabIndex = hit;
                    pressedTabPath = tab.Path;
                    pressedOnClose = onClose;
                    if (!onClose && host != null && host.ReorderTab != null && openTabs.Count >= 2)
                    {
                        dragTab = tab;
                        dragStartPoint = args.Location;
                        isDraggingTab = false;
                    }
                    else
                    {
                        ClearTabDrag();
                    }
                    return;
                }
                ResetPressState();
                ClearTabDrag();
                return;
            }
            if (args.Button == MouseButtons.Right)
            {
                ResetPressState();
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
                        if (!isDraggingTab && Math.Abs(args.X - dragStartPoint.X) >= DragThreshold)
                        {
                            isDraggingTab = true;
                            ResetPressState();
                            if (!strip.Capture) strip.Capture = true;
                            tips.Hide(strip);
                            strip.Cursor = Cursors.SizeWE;
                            strip.Invalidate();
                        }
                        if (isDraggingTab)
                        {
                            if (args.X < 14 && scrollOffset > 0) ScrollBy(-24);
                            else if (args.X > ViewportWidth - 14 && scrollOffset < MaxScrollOffset) ScrollBy(24);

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
                            return;
                        }
                    }
                }
            }

            var arrow = HitScrollArrow(args.Location);
            var overNew = arrow == 0 && HitNewTabButton(args.Location);
            var hit = (arrow == 0 && !overNew) ? HitTabIndex(args.Location) : -1;
            var overAction = hit >= 0 && TabCloseBounds(hit).Contains(args.Location);
            if (hit != hoverIndex || overAction != hoverAction || overNew != hoverNewButton || arrow != hoverScrollArrow)
            {
                hoverIndex = hit;
                hoverAction = overAction;
                hoverNewButton = overNew;
                hoverScrollArrow = arrow;
                strip.Invalidate();
            }

            var tooltip = "";
            if (arrow == -1) tooltip = UiText.WorkspaceScrollLeftTip;
            else if (arrow == 1) tooltip = UiText.WorkspaceScrollRightTip;
            else if (overNew) tooltip = UiText.WorkspaceNewDocTip;
            else if (hit >= 0)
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
                    string hint;
                    var shortLoc = tabHints.TryGetValue(item.Path, out hint) && !String.IsNullOrEmpty(hint)
                        ? hint
                        : WorkspaceTab.ShortLocation(item.FullPath);
                    var tipHint = item.IsDetached ? UiText.WorkspaceDetachedTip + "\n" + UiText.WorkspaceTabTipHint : UiText.WorkspaceTabTipHint;
                    tooltip = String.IsNullOrEmpty(shortLoc)
                        ? header + "\n" + tipHint
                        : header + "\n" + shortLoc + "\n" + tipHint;
                }
            }
            if (tips.GetToolTip(strip) != tooltip) tips.SetToolTip(strip, tooltip);
        }

        private void OnStripMouseUp(object sender, MouseEventArgs args)
        {
            if (args.Button == MouseButtons.Left)
            {
                var wasDragging = isDraggingTab;
                var targetPath = pressedTabPath;
                var targetIndex = pressedTabIndex;
                var wasOnClose = pressedOnClose;
                var wasOnNew = pressedOnNewButton;
                ResetPressState();
                if (strip.Capture) strip.Capture = false;
                ClearTabDrag();
                if (wasDragging)
                {
                    RefreshExternal();
                    return;
                }
                if (wasOnNew)
                {
                    if (HitNewTabButton(args.Location) && host != null && host.NewDocument != null)
                    {
                        if (IsHandleCreated)
                            BeginInvoke(new Action(() => { if (!IsDisposed && host != null && host.NewDocument != null) host.NewDocument(); }));
                        else
                            host.NewDocument();
                    }
                    return;
                }
                if (HitScrollArrow(args.Location) != 0 || HitNewTabButton(args.Location)) return;

                var hit = HitTabIndex(args.Location);
                WorkspaceTab item = null;
                if (hit >= 0)
                {
                    item = openTabs[hit];
                }
                else if (targetIndex >= 0 && targetIndex < openTabs.Count &&
                         String.Equals(openTabs[targetIndex].Path, targetPath, StringComparison.OrdinalIgnoreCase))
                {
                    var grace = TabBounds(targetIndex);
                    grace.Inflate(6, 6);
                    if (grace.Contains(args.Location))
                    {
                        hit = targetIndex;
                        item = openTabs[targetIndex];
                    }
                }
                if (item == null) return;

                if (wasOnClose)
                {
                    if (hit >= 0 && TabCloseBounds(hit).Contains(args.Location) &&
                        String.Equals(item.Path, targetPath, StringComparison.OrdinalIgnoreCase))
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
                    return;
                }

                if (!String.IsNullOrEmpty(targetPath) &&
                    !String.Equals(item.Path, targetPath, StringComparison.OrdinalIgnoreCase))
                    return;

                if (host != null && host.OpenFile != null)
                {
                    var activatePath = item.Path;
                    if (IsHandleCreated)
                        BeginInvoke(new Action(() => { if (!IsDisposed && host != null && host.OpenFile != null) host.OpenFile(activatePath, root); }));
                    else
                        host.OpenFile(activatePath, root);
                }
                return;
            }
            if (args.Button == MouseButtons.Right)
            {
                ResetPressState();
                var hit = HitTabIndex(args.Location);
                contextTab = hit >= 0 ? openTabs[hit] : null;
                var cancel = new System.ComponentModel.CancelEventArgs();
                PopulateTabMenu(tabOptions, cancel);
                if (!cancel.Cancel) tabOptions.Show(strip, args.Location);
                return;
            }
            if (args.Button != MouseButtons.Middle) return;
            var midHit = HitTabIndex(args.Location);
            if (midHit < 0) return;
            var midItem = openTabs[midHit];
            if (!midItem.IsLocked) CloseTab(midItem);
        }

        private void OnStripMouseDoubleClick(object sender, MouseEventArgs args)
        {
            if (args.Button != MouseButtons.Left) return;
            ResetPressState();
            ClearTabDrag();
            if (HitScrollArrow(args.Location) == 0 && !HitNewTabButton(args.Location) && HitTabIndex(args.Location) < 0 && host != null && host.NewDocument != null)
            {
                if (IsHandleCreated)
                    BeginInvoke(new Action(() => { if (!IsDisposed && host != null && host.NewDocument != null) host.NewDocument(); }));
                else
                    host.NewDocument();
            }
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

        private void AppendRecentSubmenu()
        {
            if (closedTabs.Count == 0) return;
            var recentRoot = new ToolStripMenuItem(UiText.Format(UiText.WorkspaceRecentButton, closedTabs.Count)) { Name = "recentSubmenu" };
            recentRoot.DropDown.ShowItemToolTips = false;
            foreach (var closed in closedTabs)
            {
                var target = closed;
                var name = String.IsNullOrEmpty(target.DisplayName) ? Path.GetFileName(target.Path) : target.DisplayName;
                string hint;
                var label = tabHints.TryGetValue(target.Path, out hint) && !String.IsNullOrEmpty(hint)
                    ? name + "  (" + hint + ")"
                    : name;
                recentRoot.DropDownItems.Add(label, null, (s, e) =>
                {
                    if (host == null || host.OpenFile == null) return;
                    if (IsHandleCreated)
                        BeginInvoke(new Action(() => { if (!IsDisposed && host != null && host.OpenFile != null) host.OpenFile(target.Path, root); }));
                    else
                        host.OpenFile(target.Path, root);
                });
            }
            if (host != null && host.ClearHistory != null)
            {
                recentRoot.DropDownItems.Add(new ToolStripSeparator());
                recentRoot.DropDownItems.Add(UiText.WorkspaceClearHistory, null, (s, e) =>
                {
                    host.ClearHistory();
                    RefreshExternal();
                }).Name = "clearRecentHistory";
            }
            tabOptions.Items.Add(recentRoot);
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

                    var openRegularItems = openTabs.Where(tab => !tab.IsProtectedView).ToArray();
                    var attachedRegularCount = openRegularItems.Count(tab => !tab.IsDetached);
                    if (!target.IsProtectedView && host != null && (host.DetachFile != null || host.ReattachFile != null || host.SideBySideFile != null))
                    {
                        if (target.IsDetached)
                        {
                            var reattachItem = tabOptions.Items.Add(UiText.WorkspaceReattachWindow, null, (s, e) =>
                            {
                                if (host.ReattachFile != null)
                                {
                                    if (IsHandleCreated) BeginInvoke(new Action(() => { if (!IsDisposed) { host.ReattachFile(target.Path); RefreshExternal(); } }));
                                    else { host.ReattachFile(target.Path); RefreshExternal(); }
                                }
                            });
                            reattachItem.Name = "reattachTab";
                            reattachItem.Enabled = host.ReattachFile != null;
                        }
                        else
                        {
                            var detachItem = tabOptions.Items.Add(UiText.WorkspaceDetachWindow, null, (s, e) =>
                            {
                                if (host.DetachFile != null)
                                {
                                    if (IsHandleCreated) BeginInvoke(new Action(() => { if (!IsDisposed) { host.DetachFile(target.Path); RefreshExternal(); } }));
                                    else { host.DetachFile(target.Path); RefreshExternal(); }
                                }
                            });
                            detachItem.Name = "detachTab";
                            detachItem.Enabled = attachedRegularCount >= 2 && host.DetachFile != null;
                        }
                        var sideBySideItem = tabOptions.Items.Add(UiText.WorkspaceSideBySideWindow, null, (s, e) =>
                        {
                            if (host.SideBySideFile != null)
                            {
                                if (IsHandleCreated) BeginInvoke(new Action(() => { if (!IsDisposed) { host.SideBySideFile(target.Path); RefreshExternal(); } }));
                                else { host.SideBySideFile(target.Path); RefreshExternal(); }
                            }
                        });
                        sideBySideItem.Name = "sideBySideTab";
                        sideBySideItem.Enabled = openRegularItems.Length >= 2 && host.SideBySideFile != null;
                    }

                    var closeItem = tabOptions.Items.Add(UiText.Format(UiText.WorkspaceCloseTab, name), null, (s, e) => CloseTab(target));
                    closeItem.Name = "closeTab";
                    closeItem.Enabled = !target.IsLocked;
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

            if (host != null && (host.NewDocument != null || host.PickDocument != null || closedTabs.Count > 0))
            {
                if (tabOptions.Items.Count > 0) tabOptions.Items.Add(new ToolStripSeparator());
                if (host.NewDocument != null)
                {
                    tabOptions.Items.Add(UiText.WorkspaceNewDoc, null, (s, e) =>
                    {
                        if (IsHandleCreated) BeginInvoke(new Action(() => { if (!IsDisposed && host != null && host.NewDocument != null) host.NewDocument(); }));
                        else host.NewDocument();
                    }).Name = "newDocMenu";
                }
                if (host.PickDocument != null)
                {
                    tabOptions.Items.Add(UiText.WorkspaceOpenFile, null, (s, e) =>
                    {
                        if (IsHandleCreated) BeginInvoke(new Action(() => { if (!IsDisposed && host != null && host.PickDocument != null) host.PickDocument(); }));
                        else host.PickDocument();
                    }).Name = "openFileMenu";
                }
                if (closedTabs.Count > 0 && host.OpenFile != null)
                {
                    var lastClosed = closedTabs[0];
                    tabOptions.Items.Add(UiText.WorkspaceReopenLastClosed, null, (s, e) =>
                    {
                        if (IsHandleCreated) BeginInvoke(new Action(() => { if (!IsDisposed && host != null && host.OpenFile != null) host.OpenFile(lastClosed.Path, root); }));
                        else host.OpenFile(lastClosed.Path, root);
                    }).Name = "reopenLastClosed";
                }
                AppendRecentSubmenu();
            }

            if (WorkspaceClosePreferences.Action != WorkspaceCloseAction.Ask)
            {
                if (tabOptions.Items.Count > 0) tabOptions.Items.Add(new ToolStripSeparator());
                tabOptions.Items.Add(UiText.WorkspaceRestoreClosePrompt, null, (s, e) => WorkspaceClosePreferences.Action = WorkspaceCloseAction.Ask);
            }
            PaneTheme.ApplyMenuTheme(tabOptions, theme);
            PaneTheme.ApplyToolTipTheme(tips, () => theme);
            contextTab = null;
            args.Cancel = tabOptions.Items.Count == 0;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                SystemEvents.UserPreferenceChanged -= themePreferenceHandler;
                if (badgeFont != null) { badgeFont.Dispose(); badgeFont = null; }
                timer.Dispose();
                tips.Dispose();
                tabOptions.Dispose();
                icons.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    // Hosts TopTabsPane directly inside Word's _WwF workspace frame above _WwB (identical to OfficeTab),
    // eliminating Office CustomTaskPane's mandatory title bar, dropdown button, and close button.
    internal sealed class WordTopTabBarHost : IDisposable
    {
        private const int GwlStyle = -16;
        private const int WsChild = 0x40000000;
        private const int WsPopup = unchecked((int)0x80000000);
        private const int WsClipSiblings = 0x04000000;

        private const int WmDestroy = 0x0002;
        private const int WmSize = 0x0005;
        private const int WmWindowPosChanging = 0x0046;
        private const int WmWindowPosChanged = 0x0047;
        private const int WmNcDestroy = 0x0082;
        private const int WmParentNotify = 0x0210;

        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT { public int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT { public int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct WINDOWPOS
        {
            public IntPtr hwnd;
            public IntPtr hwndInsertAfter;
            public int x;
            public int y;
            public int cx;
            public int cy;
            public uint flags;
        }

        private sealed class WwfHook : NativeWindow
        {
            private readonly WordTopTabBarHost owner;
            internal WwfHook(WordTopTabBarHost owner, IntPtr handle)
            {
                this.owner = owner;
                AssignHandle(handle);
            }

            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (m.Msg == WmSize || m.Msg == WmWindowPosChanged || m.Msg == WmParentNotify)
                    owner.ApplyLayout();
                else if (m.Msg == WmDestroy || m.Msg == WmNcDestroy)
                    ReleaseHandle();
            }
        }

        private sealed class WwbHook : NativeWindow
        {
            private readonly WordTopTabBarHost owner;
            internal WwbHook(WordTopTabBarHost owner, IntPtr handle)
            {
                this.owner = owner;
                AssignHandle(handle);
            }

            protected override void WndProc(ref Message m)
            {
                if (m.Msg == WmWindowPosChanging && owner.IsEffectiveBarVisible && !owner.inLayout &&
                    owner.wwfHwnd != IntPtr.Zero && IsWindow(owner.wwfHwnd))
                {
                    RECT client;
                    if (GetClientRect(owner.wwfHwnd, out client))
                    {
                        var wwfH = client.Bottom - client.Top;
                        var barH = owner.BarHeight;
                        if (wwfH > barH + 32)
                        {
                            var wp = (WINDOWPOS)Marshal.PtrToStructure(m.LParam, typeof(WINDOWPOS));
                            RECT curScreen;
                            GetWindowRect(Handle, out curScreen);
                            var origin = FrameClientOrigin(owner.wwfHwnd);
                            var targetX = (wp.flags & SwpNoMove) != 0 ? (curScreen.Left - origin.X) : wp.x;
                            var targetY = (wp.flags & SwpNoMove) != 0 ? (curScreen.Top - origin.Y) : wp.y;
                            var targetCx = (wp.flags & SwpNoSize) != 0 ? (curScreen.Right - curScreen.Left) : wp.cx;
                            var targetCy = (wp.flags & SwpNoSize) != 0 ? (curScreen.Bottom - curScreen.Top) : wp.cy;
                            if (targetY < barH)
                            {
                                var bottom = targetY + targetCy;
                                if (owner.wwbHooks.Count <= 1 && bottom <= barH + 20) bottom = wwfH;
                                wp.x = targetX;
                                wp.y = barH;
                                wp.cx = targetCx;
                                wp.cy = Math.Max(16, bottom - barH);
                                wp.flags &= ~(SwpNoMove | SwpNoSize);
                                Marshal.StructureToPtr(wp, m.LParam, false);
                            }
                        }
                    }
                }
                base.WndProc(ref m);
                if (m.Msg == WmDestroy || m.Msg == WmNcDestroy)
                {
                    var handle = Handle;
                    ReleaseHandle();
                    owner.RemoveWwbHook(handle);
                }
            }
        }

        private readonly IntPtr opusHwnd;
        private readonly string frameClass;
        private readonly string viewClass;
        private IntPtr wwfHwnd;
        private WwfHook wwfHook;
        private readonly Dictionary<IntPtr, WwbHook> wwbHooks = new Dictionary<IntPtr, WwbHook>();
        private bool barVisible;
        private bool inLayout;
        private bool disposed;

        internal readonly TopTabsPane Control = new TopTabsPane();

        internal WordTopTabBarHost(IntPtr opusWindow, string frameClassName = "_WwF", string viewClassName = "_WwB")
        {
            opusHwnd = opusWindow;
            frameClass = frameClassName;
            viewClass = viewClassName;
            Control.LayoutTick = () =>
            {
                if (!disposed && barVisible) EnsureAttachedAndLayout();
            };
            Control.VisibilityRequirementChanged = () =>
            {
                if (!disposed && barVisible) ApplyLayout();
            };
            Control.HandleCreated += (sender, args) =>
            {
                if (!disposed && barVisible && wwfHwnd != IntPtr.Zero && IsWindow(wwfHwnd))
                {
                    BindControlParent();
                    ApplyLayout();
                }
            };
        }

        private static POINT FrameClientOrigin(IntPtr frameHwnd)
        {
            var pt = new POINT { X = 0, Y = 0 };
            if (!ClientToScreen(frameHwnd, ref pt))
            {
                RECT rc;
                if (GetWindowRect(frameHwnd, out rc)) { pt.X = rc.Left; pt.Y = rc.Top; }
            }
            return pt;
        }

        internal static string WindowClassOf(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero || !IsWindow(hwnd)) return "";
            var sb = new StringBuilder(128);
            var len = GetClassName(hwnd, sb, sb.Capacity);
            return len > 0 ? sb.ToString(0, len) : "";
        }

        internal static bool CanHost(IntPtr opusWindow, string frameClassName = "_WwF")
        {
            if (opusWindow == IntPtr.Zero || !IsWindow(opusWindow)) return false;
            if (String.Equals(WindowClassOf(opusWindow), "OpusApp", StringComparison.Ordinal)) return true;
            return HasWorkspaceFrame(opusWindow, frameClassName);
        }

        internal int BarHeight
        {
            get { return TopTabsPane.RecommendedBarHeight(Control.IsDisposed ? null : Control.Font); }
        }

        internal bool IsVisible
        {
            get { return !disposed && barVisible && !Control.IsDisposed && IsWindow(opusHwnd); }
        }

        internal bool IsEffectiveBarVisible
        {
            get { return !disposed && barVisible && !Control.IsDisposed && !Control.ShouldCollapseForSingleTab; }
        }

        internal bool IsBarCollapsed
        {
            get { return barVisible && Control.ShouldCollapseForSingleTab; }
        }

        private static IntPtr FindWorkspaceFrame(IntPtr opusWindow, string frameClassName, string viewClassName)
        {
            if (opusWindow == IntPtr.Zero || !IsWindow(opusWindow)) return IntPtr.Zero;
            IntPtr fallback = IntPtr.Zero;
            IntPtr visibleFallback = IntPtr.Zero;
            IntPtr withView = IntPtr.Zero;
            var child = IntPtr.Zero;
            while (true)
            {
                child = FindWindowEx(opusWindow, child, frameClassName, null);
                if (child == IntPtr.Zero) break;
                if (fallback == IntPtr.Zero) fallback = child;
                var vis = IsWindowVisible(child);
                if (vis && visibleFallback == IntPtr.Zero) visibleFallback = child;
                var hasView = !String.IsNullOrEmpty(viewClassName) && FindWindowEx(child, IntPtr.Zero, viewClassName, null) != IntPtr.Zero;
                if (hasView)
                {
                    if (vis) return child;
                    if (withView == IntPtr.Zero) withView = child;
                }
            }
            if (withView != IntPtr.Zero) return withView;
            if (visibleFallback != IntPtr.Zero) return visibleFallback;
            return fallback;
        }

        internal static bool HasWorkspaceFrame(IntPtr opusWindow, string frameClassName = "_WwF")
        {
            return FindWorkspaceFrame(opusWindow, frameClassName, null) != IntPtr.Zero;
        }

        internal bool IsAttached
        {
            get { return !disposed && wwfHwnd != IntPtr.Zero && IsWindow(wwfHwnd); }
        }

        internal bool Preload(string key, string displayName)
        {
            if (disposed) return false;
            Control.RefreshTheme();
            Control.SeedInitialActiveTab(key, displayName);
            Show();
            return IsAttached;
        }

        internal void Show()
        {
            if (disposed) return;
            barVisible = true;
            Control.HostActive = true;
            EnsureAttached();
            ApplyLayout();
            if (IsEffectiveBarVisible) Control.Refresh();
        }

        internal void Hide()
        {
            if (disposed || !barVisible) return;
            barVisible = false;
            Control.HostActive = false;
            ApplyLayout();
        }

        internal void EnsureAttachedAndLayout()
        {
            if (disposed || !barVisible) return;
            EnsureAttached();
            ApplyLayout();
        }

        private void EnsureAttached()
        {
            if (disposed || Control.IsDisposed || !IsWindow(opusHwnd)) return;
            var foundFrame = FindWorkspaceFrame(opusHwnd, frameClass, viewClass);
            if (foundFrame == IntPtr.Zero) return;

            if (wwfHwnd != foundFrame)
            {
                ReleaseHooks();
                wwfHwnd = foundFrame;
                wwfHook = new WwfHook(this, wwfHwnd);
            }

            Control.NativeParentHwnd = wwfHwnd;
            if (!Control.IsHandleCreated)
            {
                Control.CreateControl();
                var forceHandle = Control.Handle;
                foreach (Control child in Control.Controls)
                {
                    var childHandle = child.Handle;
                }
            }
            BindControlParent();
            SyncWwbHooks();
        }

        private void BindControlParent()
        {
            if (disposed || Control.IsDisposed || !Control.IsHandleCreated || wwfHwnd == IntPtr.Zero || !IsWindow(wwfHwnd)) return;
            var ctrlHwnd = Control.Handle;
            if (GetParent(ctrlHwnd) != wwfHwnd)
            {
                var style = GetWindowLong(ctrlHwnd, GwlStyle);
                style = (style & ~WsPopup) | WsChild | WsClipSiblings;
                SetWindowLong(ctrlHwnd, GwlStyle, style);
                SetParent(ctrlHwnd, wwfHwnd);
            }
        }

        private void RemoveWwbHook(IntPtr hwnd)
        {
            if (hwnd != IntPtr.Zero) wwbHooks.Remove(hwnd);
        }

        private List<IntPtr> SyncWwbHooks()
        {
            var views = new List<IntPtr>();
            if (wwfHwnd == IntPtr.Zero || !IsWindow(wwfHwnd)) return views;

            var child = IntPtr.Zero;
            while (true)
            {
                child = FindWindowEx(wwfHwnd, child, viewClass, null);
                if (child == IntPtr.Zero) break;
                views.Add(child);
                if (!wwbHooks.ContainsKey(child))
                    wwbHooks[child] = new WwbHook(this, child);
            }

            foreach (var stale in wwbHooks.Keys.Where(k => !views.Contains(k) || !IsWindow(k)).ToArray())
            {
                try { wwbHooks[stale].ReleaseHandle(); } catch { }
                wwbHooks.Remove(stale);
            }
            return views;
        }

        internal void ApplyLayout()
        {
            if (inLayout || disposed || Control.IsDisposed || wwfHwnd == IntPtr.Zero || !IsWindow(wwfHwnd)) return;
            inLayout = true;
            try
            {
                var views = SyncWwbHooks();
                RECT rc;
                if (!GetClientRect(wwfHwnd, out rc)) return;
                var w = Math.Max(0, rc.Right - rc.Left);
                var h = Math.Max(0, rc.Bottom - rc.Top);

                var origin = FrameClientOrigin(wwfHwnd);

                if (!IsEffectiveBarVisible)
                {
                    if (!barVisible && Control.Visible) Control.Visible = false;
                    if (Control.IsHandleCreated) ShowWindow(Control.Handle, 0);
                    if (w > 0 && h > 0)
                    {
                        if (views.Count == 1)
                        {
                            SetWindowPos(views[0], IntPtr.Zero, 0, 0, w, h, SwpNoZOrder | SwpNoActivate);
                        }
                        else
                        {
                            foreach (var view in views)
                            {
                                RECT vs;
                                GetWindowRect(view, out vs);
                                var curX = vs.Left - origin.X;
                                var curY = vs.Top - origin.Y;
                                var curW = vs.Right - vs.Left;
                                var curH = vs.Bottom - vs.Top;
                                if (curY > 0 && curY <= BarHeight + 4)
                                    SetWindowPos(view, IntPtr.Zero, curX, 0, curW > 0 ? curW : w, curY + curH, SwpNoZOrder | SwpNoActivate);
                            }
                        }
                    }
                    return;
                }

                var barH = Math.Min(BarHeight, Math.Max(0, h));
                if (!Control.Visible) Control.Visible = true;
                ShowWindow(Control.Handle, 5); // SW_SHOW

                RECT ctrlRect;
                GetWindowRect(Control.Handle, out ctrlRect);
                if ((ctrlRect.Left - origin.X) != 0 || (ctrlRect.Top - origin.Y) != 0 ||
                    (ctrlRect.Right - ctrlRect.Left) != w || (ctrlRect.Bottom - ctrlRect.Top) != barH)
                {
                    SetWindowPos(Control.Handle, IntPtr.Zero, 0, 0, w, barH, SwpNoActivate);
                }

                if (h <= barH + 32 || views.Count == 0) return;

                if (views.Count == 1)
                {
                    RECT vs;
                    GetWindowRect(views[0], out vs);
                    var curX = vs.Left - origin.X;
                    var curY = vs.Top - origin.Y;
                    var curW = vs.Right - vs.Left;
                    var curH = vs.Bottom - vs.Top;
                    var wantH = h - barH;
                    if (curX != 0 || curY != barH || curW != w || curH != wantH)
                        SetWindowPos(views[0], Control.Handle, 0, barH, w, wantH, SwpNoActivate);
                }
                else
                {
                    foreach (var view in views)
                    {
                        RECT vs;
                        GetWindowRect(view, out vs);
                        var curY = vs.Top - origin.Y;
                        var curH = vs.Bottom - vs.Top;
                        var curW = vs.Right - vs.Left;
                        if (curY < barH)
                        {
                            var bottom = curY + curH;
                            var wantH = Math.Max(16, bottom - barH);
                            SetWindowPos(view, Control.Handle, 0, barH, curW > 0 ? curW : w, wantH, SwpNoActivate);
                        }
                    }
                }
            }
            finally { inLayout = false; }
        }

        private void ReleaseHooks()
        {
            if (wwfHook != null)
            {
                try { wwfHook.ReleaseHandle(); } catch { }
                wwfHook = null;
            }
            foreach (var hook in wwbHooks.Values)
            {
                try { hook.ReleaseHandle(); } catch { }
            }
            wwbHooks.Clear();
        }

        public void Dispose()
        {
            if (disposed) return;
            if (barVisible)
            {
                barVisible = false;
                try { ApplyLayout(); } catch { }
            }
            disposed = true;
            ReleaseHooks();
            try
            {
                if (!Control.IsDisposed)
                {
                    if (Control.IsHandleCreated) SetParent(Control.Handle, IntPtr.Zero);
                    Control.Dispose();
                }
            }
            catch { }
        }

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern IntPtr FindWindowEx(IntPtr parentHandle, IntPtr childAfter, string className, string windowTitle);

        [DllImport("user32.dll", CharSet = CharSet.Unicode)]
        private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);

        [DllImport("user32.dll")]
        private static extern bool ClientToScreen(IntPtr hWnd, ref POINT lpPoint);

        [DllImport("user32.dll")]
        private static extern IntPtr SetParent(IntPtr hWndChild, IntPtr hWndNewParent);

        [DllImport("user32.dll")]
        private static extern IntPtr GetParent(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr hWnd);
    }
}
