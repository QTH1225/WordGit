// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace WordGit
{
    internal static class DialogTheme
    {
        private const int DwmwaCloak = 13;
        private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;
        private const int DwmwaUseImmersiveDarkMode = 20;
        private const uint RdwInvalidate = 0x0001;
        private const uint RdwErase = 0x0004;
        private const uint RdwAllChildren = 0x0080;
        private const uint RdwUpdateNow = 0x0100;
        private const uint RdwFrame = 0x0400;

        private sealed class FormState
        {
            internal PaneTheme Theme = PaneTheme.Light;
            internal bool Hooked;
            internal bool Cloaked;
            internal readonly HashSet<Control> Configured = new HashSet<Control>();
            internal readonly Dictionary<Button, bool> ButtonRoles = new Dictionary<Button, bool>();
            internal readonly Dictionary<Control, ThemedBorderHook> Borders = new Dictionary<Control, ThemedBorderHook>();
            internal readonly Dictionary<ListView, ListViewHeaderHook> Headers = new Dictionary<ListView, ListViewHeaderHook>();
        }

        private sealed class ControlMeta
        {
            internal bool? IsPrimaryButton;
            internal bool IsDangerButton;
            internal bool IsMutedLabel;
            internal bool IsCardSurface;
            internal bool IsSidebarSurface;
            internal bool IsFramedInput;
            internal bool IsInputFrameSurface;
        }

        private static readonly ConditionalWeakTable<Form, FormState> Forms = new ConditionalWeakTable<Form, FormState>();
        private static readonly ConditionalWeakTable<Control, ControlMeta> Controls = new ConditionalWeakTable<Control, ControlMeta>();
        private static readonly ConditionalWeakTable<ListViewItem, string> ItemTones = new ConditionalWeakTable<ListViewItem, string>();
        private static readonly PropertyInfo DoubleBufferedProperty =
            typeof(Control).GetProperty("DoubleBuffered", BindingFlags.Instance | BindingFlags.NonPublic);

        private static ControlMeta MetaFor(Control control)
        {
            return Controls.GetOrCreateValue(control);
        }

        internal static void MarkPrimary(Button button)
        {
            if (button != null) MetaFor(button).IsPrimaryButton = true;
        }

        internal static void MarkSecondary(Button button)
        {
            if (button != null) MetaFor(button).IsPrimaryButton = false;
        }

        internal static void MarkDanger(Button button)
        {
            if (button != null)
            {
                var meta = MetaFor(button);
                meta.IsDangerButton = true;
                meta.IsPrimaryButton = false;
            }
        }

        internal static void MarkMuted(Label label)
        {
            if (label != null) MetaFor(label).IsMutedLabel = true;
        }

        internal static void MarkCard(Control control)
        {
            if (control != null) MetaFor(control).IsCardSurface = true;
        }

        internal static void MarkSidebar(Control control)
        {
            if (control != null) MetaFor(control).IsSidebarSurface = true;
        }

        internal static void MarkFramedInput(TextBoxBase textBox)
        {
            if (textBox != null) MetaFor(textBox).IsFramedInput = true;
        }

        internal static void MarkInputFrame(Panel frame)
        {
            if (frame != null) MetaFor(frame).IsInputFrameSurface = true;
        }

        internal static void SetItemTone(ListViewItem item, string tone)
        {
            if (item == null) return;
            ItemTones.Remove(item);
            if (!String.IsNullOrEmpty(tone)) ItemTones.Add(item, tone);
        }

        internal static void Apply(Form form)
        {
            if (form == null || form.IsDisposed) return;
            var state = Forms.GetOrCreateValue(form);
            if (!state.Hooked)
            {
                state.Hooked = true;
                form.HandleCreated += (sender, args) =>
                {
                    ApplyTitleBar(form, state.Theme.IsDark);
                    if (state.Theme.IsDark && !form.Visible)
                    {
                        SetCloak(form, true);
                        state.Cloaked = true;
                    }
                };
                form.Shown += (sender, args) =>
                {
                    ApplyTitleBar(form, state.Theme.IsDark);
                    if (!state.Cloaked) return;
                    // Reveal only after all Shown handlers (DPI wrap, centering) and the full dark tree finish painting.
                    try
                    {
                        form.BeginInvoke((MethodInvoker)(() => RevealCloakedForm(form, state)));
                    }
                    catch (Exception)
                    {
                        RevealCloakedForm(form, state);
                    }
                };
                form.Activated += (sender, args) => Refresh(form);
                form.Disposed += (sender, args) =>
                {
                    if (state.Cloaked)
                    {
                        state.Cloaked = false;
                        SetCloak(form, false);
                    }
                    foreach (var hook in state.Borders.Values) hook.Detach();
                    state.Borders.Clear();
                    foreach (var header in state.Headers.Values) header.Detach();
                    state.Headers.Clear();
                };
            }
            ApplyThemeToForm(form, state, PaneTheme.Current());
        }

        internal static void Refresh(Form form)
        {
            if (form == null || form.IsDisposed) return;
            FormState state;
            if (!Forms.TryGetValue(form, out state))
            {
                Apply(form);
                return;
            }
            var next = PaneTheme.Current();
            if (!ReferenceEquals(next, state.Theme))
                ApplyThemeToForm(form, state, next);
        }

        private static void ApplyThemeToForm(Form form, FormState state, PaneTheme theme)
        {
            state.Theme = theme;
            form.BackColor = theme.Canvas;
            form.ForeColor = theme.Ink;
            ApplyTitleBar(form, theme.IsDark);
            ApplyChildren(form, form, state, theme);
        }

        private static void ApplyChildren(Form form, Control parent, FormState state, PaneTheme theme)
        {
            foreach (Control child in parent.Controls)
            {
                ApplyControl(form, child, state, theme);
                if (child.HasChildren) ApplyChildren(form, child, state, theme);
            }
        }

        private static void ApplyControl(Form form, Control control, FormState state, PaneTheme theme)
        {
            if (control == null || control.IsDisposed) return;
            var firstVisit = state.Configured.Add(control);
            ControlMeta meta;
            Controls.TryGetValue(control, out meta);

            if (control.ContextMenuStrip != null)
                PaneTheme.ApplyMenuTheme(control.ContextMenuStrip, theme);

            var button = control as Button;
            if (button != null)
            {
                if (meta != null && meta.IsDangerButton)
                {
                    if (firstVisit) PaneTheme.ConfigureDangerButton(button, () => state.Theme);
                    else PaneTheme.ApplyDangerButtonColors(button, theme);
                    return;
                }
                bool primary;
                if (!state.ButtonRoles.TryGetValue(button, out primary))
                {
                    primary = ResolvePrimary(form, button, meta);
                    state.ButtonRoles[button] = primary;
                    PaneTheme.ConfigureButton(button, primary, () => state.Theme);
                }
                else
                {
                    PaneTheme.ApplyButtonColors(button, theme, primary);
                }
                return;
            }

            var link = control as LinkLabel;
            if (link != null)
            {
                link.UseCompatibleTextRendering = false;
                link.BackColor = Color.Transparent;
                link.ForeColor = theme.Ink;
                link.LinkColor = theme.Accent;
                link.ActiveLinkColor = theme.Accent;
                link.VisitedLinkColor = theme.Accent;
                link.DisabledLinkColor = theme.BtnDisabledFg;
                return;
            }

            var label = control as Label;
            if (label != null)
            {
                label.UseCompatibleTextRendering = false;
                if (firstVisit)
                {
                    if (label.ForeColor == SystemColors.GrayText)
                    {
                        meta = MetaFor(label);
                        meta.IsMutedLabel = true;
                    }
                    if (label.BackColor == SystemColors.Window)
                    {
                        meta = MetaFor(label);
                        meta.IsCardSurface = true;
                    }
                }
                if (meta != null && meta.IsCardSurface)
                {
                    label.BackColor = theme.CardBg;
                    label.ForeColor = theme.Ink;
                }
                else
                {
                    label.BackColor = Color.Transparent;
                    label.ForeColor = meta != null && meta.IsMutedLabel ? theme.MutedInk : theme.Ink;
                }
                return;
            }

            var check = control as CheckBox;
            if (check != null)
            {
                check.UseCompatibleTextRendering = false;
                check.BackColor = Color.Transparent;
                check.ForeColor = theme.Ink;
                if (firstVisit)
                    check.Paint += (sender, args) => PaintDarkCheckBox(check, args, state.Theme);
                check.Invalidate();
                return;
            }

            var textBox = control as TextBoxBase;
            if (textBox != null)
            {
                var framedInput = meta != null && meta.IsFramedInput;
                if (!framedInput && textBox.BorderStyle == BorderStyle.Fixed3D && !textBox.IsHandleCreated)
                    textBox.BorderStyle = BorderStyle.FixedSingle;
                var borderless = textBox.BorderStyle == BorderStyle.None;
                textBox.BackColor = (borderless && !framedInput) ? theme.Canvas : theme.Surface;
                textBox.ForeColor = theme.Ink;
                if (!borderless) EnsureBorderHook(textBox, state);
                if (TextBoxUsesScrollbars(textBox))
                    EnsureScrollbarTheme(textBox, state, firstVisit);
                return;
            }

            var themedCombo = control as ThemedComboBox;
            if (themedCombo != null)
            {
                themedCombo.ApplyTheme(theme);
                EnsureScrollbarTheme(themedCombo, state, firstVisit);
                return;
            }

            var combo = control as ComboBox;
            if (combo != null)
            {
                combo.BackColor = theme.Surface;
                combo.ForeColor = theme.Ink;
                EnsureScrollbarTheme(combo, state, firstVisit);
                return;
            }

            var listBox = control as ListBox;
            if (listBox != null)
            {
                if (meta != null && meta.IsSidebarSurface)
                {
                    listBox.BackColor = theme.StripBg;
                    listBox.ForeColor = theme.Ink;
                    listBox.BorderStyle = BorderStyle.None;
                    EnsureScrollbarTheme(listBox, state, firstVisit);
                    listBox.Invalidate();
                    return;
                }
                listBox.BackColor = theme.Surface;
                listBox.ForeColor = theme.Ink;
                listBox.BorderStyle = BorderStyle.FixedSingle;
                EnsureBorderHook(listBox, state);
                EnsureScrollbarTheme(listBox, state, firstVisit);
                return;
            }

            var listView = control as ListView;
            if (listView != null)
            {
                ConfigureListView(listView, state, theme, firstVisit);
                EnsureBorderHook(listView, state);
                EnsureScrollbarTheme(listView, state, firstVisit);
                return;
            }

            var grid = control as DataGridView;
            if (grid != null)
            {
                ConfigureDataGridView(grid, theme);
                EnsureBorderHook(grid, state);
                EnsureScrollbarTheme(grid, state, firstVisit);
                return;
            }

            var treeView = control as TreeView;
            if (treeView != null)
            {
                treeView.BackColor = theme.Surface;
                treeView.ForeColor = theme.Ink;
                treeView.LineColor = theme.Border;
                if (treeView.BorderStyle != BorderStyle.None) EnsureBorderHook(treeView, state);
                EnsureScrollbarTheme(treeView, state, firstVisit);
                return;
            }

            var scrollBar = control as ScrollBar;
            if (scrollBar != null)
            {
                EnsureScrollbarTheme(scrollBar, state, firstVisit);
                return;
            }

            var progress = control as ThemedProgressBar;
            if (progress != null)
            {
                progress.ApplyTheme(theme);
                return;
            }

            if (control is TableLayoutPanel || control is FlowLayoutPanel)
            {
                if (firstVisit) EnableDoubleBuffer(control);
                control.BackColor = meta != null && meta.IsSidebarSurface ? theme.StripBg
                    : (meta != null && meta.IsCardSurface ? theme.CardBg : Color.Transparent);
                control.ForeColor = theme.Ink;
                return;
            }

            var panel = control as Panel;
            if (panel != null)
            {
                if (firstVisit) EnableDoubleBuffer(panel);
                panel.BackColor = meta != null && meta.IsSidebarSurface ? theme.StripBg
                    : (meta != null && meta.IsInputFrameSurface ? theme.Surface
                    : (meta != null && meta.IsCardSurface ? theme.CardBg : theme.Canvas));
                panel.ForeColor = theme.Ink;
                if (panel.AutoScroll) EnsureScrollbarTheme(panel, state, firstVisit);
                if (meta != null && meta.IsInputFrameSurface) panel.Invalidate();
            }
        }

        private static bool TextBoxUsesScrollbars(TextBoxBase textBox)
        {
            if (textBox == null || !textBox.Multiline) return false;
            var tb = textBox as TextBox;
            if (tb != null) return tb.ScrollBars != ScrollBars.None;
            var rtb = textBox as RichTextBox;
            if (rtb != null) return rtb.ScrollBars != RichTextBoxScrollBars.None;
            return true;
        }

        private static bool ResolvePrimary(Form form, Button button, ControlMeta meta)
        {
            if (meta != null && meta.IsPrimaryButton.HasValue) return meta.IsPrimaryButton.Value;
            if (form != null && ReferenceEquals(form.AcceptButton, button) && !ReferenceEquals(form.CancelButton, button))
                return true;
            return false;
        }

        private static void EnsureBorderHook(Control control, FormState state)
        {
            ThemedBorderHook hook;
            if (!state.Borders.TryGetValue(control, out hook))
            {
                hook = new ThemedBorderHook(control, () => state.Theme);
                state.Borders[control] = hook;
            }
            hook.RefreshBorder();
        }

        private static void EnsureScrollbarTheme(Control control, FormState state, bool firstVisit)
        {
            if (firstVisit)
                PaneTheme.ConfigureScrollbars(control, () => state.Theme);
            PaneTheme.ApplyScrollbarTheme(control, state.Theme.IsDark);
        }

        private static void ConfigureListView(ListView listView, FormState state, PaneTheme theme, bool firstVisit)
        {
            listView.BackColor = theme.Surface;
            listView.ForeColor = theme.Ink;
            listView.BorderStyle = BorderStyle.FixedSingle;
            if (firstVisit)
            {
                if (DoubleBufferedProperty != null)
                {
                    try { DoubleBufferedProperty.SetValue(listView, true, null); }
                    catch { }
                }
                listView.OwnerDraw = true;
                listView.DrawColumnHeader += (sender, args) => PaintListViewHeader(args, state.Theme);
                listView.DrawItem += (sender, args) => { };
                listView.DrawSubItem += (sender, args) => PaintListViewSubItem(listView, args, state.Theme);
                state.Headers[listView] = new ListViewHeaderHook(listView, () => state.Theme);
            }
            ListViewHeaderHook headerHook;
            if (state.Headers.TryGetValue(listView, out headerHook)) headerHook.RefreshHeader();
            foreach (ListViewItem item in listView.Items)
            {
                string tone;
                if (ItemTones.TryGetValue(item, out tone))
                    item.ForeColor = theme.ToneInk(tone);
                else
                    item.ForeColor = theme.Ink;
            }
            listView.Invalidate();
        }

        private static void PaintListViewHeader(DrawListViewColumnHeaderEventArgs args, PaneTheme theme)
        {
            using (var fill = new SolidBrush(theme.StripBg))
                args.Graphics.FillRectangle(fill, args.Bounds);
            using (var bottom = new Pen(theme.Border))
                args.Graphics.DrawLine(bottom, args.Bounds.Left, args.Bounds.Bottom - 1, args.Bounds.Right, args.Bounds.Bottom - 1);
            using (var divider = new Pen(theme.GridLine))
                args.Graphics.DrawLine(divider, args.Bounds.Right - 1, args.Bounds.Top + 4, args.Bounds.Right - 1, args.Bounds.Bottom - 5);
            var textRect = new Rectangle(args.Bounds.X + 7, args.Bounds.Y, Math.Max(0, args.Bounds.Width - 12), args.Bounds.Height);
            TextRenderer.DrawText(args.Graphics, args.Header.Text, args.Font, textRect, theme.MutedInk,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private static void PaintListViewSubItem(ListView listView, DrawListViewSubItemEventArgs args, PaneTheme theme)
        {
            var selected = args.Item != null && args.Item.Selected;
            var bg = selected ? (listView.Focused ? theme.SelectionStrongBg : theme.SelectionBg) : theme.Surface;
            var fg = selected
                ? (listView.Focused ? theme.SelectionStrongFg : theme.Ink)
                : (args.Item != null && args.Item.ForeColor != Color.Empty ? args.Item.ForeColor : theme.Ink);
            using (var fill = new SolidBrush(bg))
                args.Graphics.FillRectangle(fill, args.Bounds);
            using (var line = new Pen(theme.GridLine))
                args.Graphics.DrawLine(line, args.Bounds.Left, args.Bounds.Bottom - 1, args.Bounds.Right, args.Bounds.Bottom - 1);
            var textRect = new Rectangle(args.Bounds.X + 7, args.Bounds.Y, Math.Max(0, args.Bounds.Width - 12), args.Bounds.Height);
            var text = args.SubItem == null ? "" : args.SubItem.Text;
            TextRenderer.DrawText(args.Graphics, text, args.Item.Font ?? listView.Font, textRect, fg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        }

        private static void ConfigureDataGridView(DataGridView grid, PaneTheme theme)
        {
            grid.EnableHeadersVisualStyles = false;
            grid.BackgroundColor = theme.Surface;
            grid.GridColor = theme.GridLine;
            grid.BorderStyle = BorderStyle.FixedSingle;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.Single;
            grid.ColumnHeadersDefaultCellStyle.BackColor = theme.StripBg;
            grid.ColumnHeadersDefaultCellStyle.ForeColor = theme.MutedInk;
            grid.ColumnHeadersDefaultCellStyle.SelectionBackColor = theme.StripBg;
            grid.ColumnHeadersDefaultCellStyle.SelectionForeColor = theme.MutedInk;
            grid.DefaultCellStyle.BackColor = theme.Surface;
            grid.DefaultCellStyle.ForeColor = theme.Ink;
            grid.DefaultCellStyle.SelectionBackColor = theme.SelectionStrongBg;
            grid.DefaultCellStyle.SelectionForeColor = theme.SelectionStrongFg;
            grid.RowsDefaultCellStyle.BackColor = theme.Surface;
            grid.RowsDefaultCellStyle.ForeColor = theme.Ink;
            grid.Invalidate();
        }

        private static void PaintDarkCheckBox(CheckBox check, PaintEventArgs args, PaneTheme theme)
        {
            if (theme == null || !theme.IsDark) return;
            var g = args.Graphics;
            using (var clear = new SolidBrush(theme.Canvas))
                g.FillRectangle(clear, check.ClientRectangle);
            var scale = g.DpiX / 96f;
            var boxSize = Math.Max(13, (int)Math.Round(13f * scale));
            var boxY = Math.Max(0, (check.Height - boxSize) / 2);
            var boxRect = new Rectangle(0, boxY, boxSize, boxSize);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var fillColor = !check.Enabled
                ? theme.BtnDisabledBg
                : (check.Checked ? theme.PrimaryBg : theme.Surface);
            var borderColor = !check.Enabled
                ? theme.BtnDisabledBorder
                : (check.Checked ? theme.PrimaryBg : (check.Focused ? theme.Accent : Color.FromArgb(118, 122, 128)));
            using (var bg = new SolidBrush(fillColor))
                g.FillRectangle(bg, boxRect);
            using (var pen = new Pen(borderColor, 1f))
                g.DrawRectangle(pen, boxRect.X, boxRect.Y, boxRect.Width - 1, boxRect.Height - 1);
            if (check.Checked)
            {
                var fg = check.Enabled ? Color.White : theme.BtnDisabledFg;
                using (var pen = new Pen(fg, Math.Max(1.6f, 1.8f * scale)) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
                {
                    var x0 = boxRect.Left + boxRect.Width * 0.22f;
                    var y0 = boxRect.Top + boxRect.Height * 0.52f;
                    var x1 = boxRect.Left + boxRect.Width * 0.43f;
                    var y1 = boxRect.Top + boxRect.Height * 0.73f;
                    var x2 = boxRect.Left + boxRect.Width * 0.78f;
                    var y2 = boxRect.Top + boxRect.Height * 0.28f;
                    g.DrawLines(pen, new[] { new PointF(x0, y0), new PointF(x1, y1), new PointF(x2, y2) });
                }
            }
            var textX = boxRect.Right + Math.Max(3, (int)Math.Round(3f * scale));
            var textRect = new Rectangle(textX, 0, Math.Max(0, check.Width - textX), check.Height);
            var textColor = check.Enabled ? theme.Ink : theme.BtnDisabledFg;
            var multiline = (!check.AutoSize || check.MaximumSize.Width > 0) && check.Height > check.Font.Height * 3 / 2;
            var flags = TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.NoPadding |
                (multiline ? TextFormatFlags.WordBreak : TextFormatFlags.SingleLine);
            TextRenderer.DrawText(g, check.Text, check.Font, textRect, textColor, flags);
        }

        private static void EnableDoubleBuffer(Control control)
        {
            if (control == null || DoubleBufferedProperty == null) return;
            try { DoubleBufferedProperty.SetValue(control, true, null); }
            catch { }
        }

        private static void RevealCloakedForm(Form form, FormState state)
        {
            if (state == null || !state.Cloaked) return;
            try
            {
                if (form != null && !form.IsDisposed && form.IsHandleCreated)
                {
                    ApplyTitleBar(form, state.Theme.IsDark);
                    form.PerformLayout();
                    RedrawWindow(form.Handle, IntPtr.Zero, IntPtr.Zero,
                        RdwInvalidate | RdwErase | RdwUpdateNow | RdwAllChildren | RdwFrame);
                    try { DwmFlush(); } catch { }
                }
            }
            finally
            {
                state.Cloaked = false;
                SetCloak(form, false);
            }
        }

        private static void SetCloak(Form form, bool cloaked)
        {
            if (form == null || form.IsDisposed || !form.IsHandleCreated) return;
            var value = cloaked ? 1 : 0;
            try { DwmSetWindowAttribute(form.Handle, DwmwaCloak, ref value, sizeof(int)); }
            catch { }
        }

        internal static void ApplyTitleBar(Form form, bool dark)
        {
            if (form == null || form.IsDisposed || !form.IsHandleCreated) return;
            var value = dark ? 1 : 0;
            try
            {
                if (DwmSetWindowAttribute(form.Handle, DwmwaUseImmersiveDarkMode, ref value, sizeof(int)) != 0)
                    DwmSetWindowAttribute(form.Handle, DwmwaUseImmersiveDarkModeBefore20H1, ref value, sizeof(int));
            }
            catch { }
        }

        [DllImport("dwmapi.dll")]
        private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

        [DllImport("dwmapi.dll")]
        private static extern int DwmFlush();

        [DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);
    }

    internal sealed class ListViewHeaderHook : NativeWindow
    {
        private const int LvmGetHeader = 0x101F;
        private const int WmEraseBkgnd = 0x0014;
        private const int WmPaint = 0x000F;
        private const int WmPrintClient = 0x0318;
        private const int WmPrint = 0x0317;

        private readonly ListView listView;
        private readonly Func<PaneTheme> getTheme;
        private bool detached;

        internal ListViewHeaderHook(ListView listView, Func<PaneTheme> getTheme)
        {
            this.listView = listView;
            this.getTheme = getTheme;
            listView.HandleCreated += OnListHandleCreated;
            listView.HandleDestroyed += OnListHandleDestroyed;
            if (listView.IsHandleCreated) AttachHeader();
        }

        internal void Detach()
        {
            if (detached) return;
            detached = true;
            listView.HandleCreated -= OnListHandleCreated;
            listView.HandleDestroyed -= OnListHandleDestroyed;
            if (Handle != IntPtr.Zero) ReleaseHandle();
        }

        internal void RefreshHeader()
        {
            if (detached || listView.IsDisposed || !listView.IsHandleCreated) return;
            AttachHeader();
            if (Handle != IntPtr.Zero) InvalidateRect(Handle, IntPtr.Zero, true);
        }

        private void OnListHandleCreated(object sender, EventArgs args) { AttachHeader(); }

        private void OnListHandleDestroyed(object sender, EventArgs args)
        {
            if (Handle != IntPtr.Zero) ReleaseHandle();
        }

        private void AttachHeader()
        {
            if (detached || !listView.IsHandleCreated) return;
            var header = SendMessage(listView.Handle, LvmGetHeader, IntPtr.Zero, IntPtr.Zero);
            if (header != IntPtr.Zero && Handle != header)
            {
                if (Handle != IntPtr.Zero) ReleaseHandle();
                AssignHandle(header);
            }
        }

        protected override void WndProc(ref Message m)
        {
            if (detached || listView.IsDisposed)
            {
                base.WndProc(ref m);
                return;
            }
            if (m.Msg == WmEraseBkgnd)
            {
                var theme = getTheme();
                if (theme != null && m.WParam != IntPtr.Zero)
                {
                    PaintBlankHeader(m.WParam, theme);
                    m.Result = (IntPtr)1;
                    return;
                }
            }
            base.WndProc(ref m);
            if (m.Msg == WmPaint || m.Msg == WmPrint || m.Msg == WmPrintClient)
            {
                var theme = getTheme();
                if (theme != null)
                {
                    if ((m.Msg == WmPrint || m.Msg == WmPrintClient) && m.WParam != IntPtr.Zero)
                        PaintTrailingHeader(m.WParam, theme);
                    else
                    {
                        var hdc = GetDC(m.HWnd);
                        if (hdc != IntPtr.Zero)
                        {
                            try { PaintTrailingHeader(hdc, theme); }
                            finally { ReleaseDC(m.HWnd, hdc); }
                        }
                    }
                }
            }
        }

        private void PaintBlankHeader(IntPtr hdc, PaneTheme theme)
        {
            NativeRect rect;
            if (!GetClientRect(Handle, out rect)) return;
            using (var g = Graphics.FromHdc(hdc))
            {
                using (var fill = new SolidBrush(theme.StripBg))
                    g.FillRectangle(fill, 0, 0, rect.Right - rect.Left, rect.Bottom - rect.Top);
                using (var bottom = new Pen(theme.Border))
                    g.DrawLine(bottom, 0, rect.Bottom - 1, rect.Right, rect.Bottom - 1);
            }
        }

        private void PaintTrailingHeader(IntPtr hdc, PaneTheme theme)
        {
            NativeRect rect;
            if (!GetClientRect(Handle, out rect)) return;
            var totalWidth = 0;
            foreach (ColumnHeader column in listView.Columns) totalWidth += column.Width;
            var headerWidth = rect.Right - rect.Left;
            var headerHeight = rect.Bottom - rect.Top;
            if (totalWidth >= headerWidth || headerHeight <= 0) return;
            using (var g = Graphics.FromHdc(hdc))
            {
                using (var fill = new SolidBrush(theme.StripBg))
                    g.FillRectangle(fill, totalWidth, 0, headerWidth - totalWidth, headerHeight);
                using (var bottom = new Pen(theme.Border))
                    g.DrawLine(bottom, totalWidth, headerHeight - 1, headerWidth, headerHeight - 1);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { internal int Left, Top, Right, Bottom; }

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hWnd, out NativeRect rect);

        [DllImport("user32.dll")]
        private static extern bool InvalidateRect(IntPtr hWnd, IntPtr rect, bool erase);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);
    }

    internal sealed class ThemedInputFrame : Panel
    {
        private readonly TextBox inner;
        private readonly bool multiline;

        internal ThemedInputFrame(TextBox inner, bool multiline)
        {
            this.inner = inner;
            this.multiline = multiline;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
            TabStop = false;
            Cursor = Cursors.IBeam;
            Margin = inner.Margin;
            inner.Margin = new Padding(0);
            inner.BorderStyle = BorderStyle.None;
            DialogTheme.MarkInputFrame(this);
            DialogTheme.MarkFramedInput(inner);
            if (multiline)
            {
                Dock = DockStyle.Fill;
                Padding = new Padding(7, 6, 1, 1);
                inner.Dock = DockStyle.Fill;
            }
            else
            {
                Dock = DockStyle.Top;
                Padding = new Padding(7, 5, 7, 5);
                inner.Dock = DockStyle.Top;
                SyncSingleLineHeight();
            }
            Controls.Add(inner);
            inner.GotFocus += (sender, args) => Invalidate();
            inner.LostFocus += (sender, args) => Invalidate();
            inner.EnabledChanged += (sender, args) => Invalidate();
            inner.FontChanged += (sender, args) =>
            {
                if (!multiline) SyncSingleLineHeight();
                Invalidate();
            };
            MouseDown += (sender, args) =>
            {
                if (inner.CanFocus && !inner.Focused) inner.Focus();
            };
        }

        private void SyncSingleLineHeight()
        {
            var fontHeight = (inner.Font ?? DialogLayout.UiFont).Height;
            var textHeight = inner.PreferredHeight > 0 ? inner.PreferredHeight : fontHeight;
            Height = textHeight + Padding.Vertical;
        }

        protected override void OnFontChanged(EventArgs e)
        {
            base.OnFontChanged(e);
            if (!multiline) SyncSingleLineHeight();
        }

        protected override void OnLayout(LayoutEventArgs levent)
        {
            if (!multiline)
            {
                var fontHeight = (inner.Font ?? DialogLayout.UiFont).Height;
                var textHeight = inner.PreferredHeight > 0 ? inner.PreferredHeight : fontHeight;
                var want = textHeight + Padding.Vertical;
                if (Height != want) Height = want;
            }
            base.OnLayout(levent);
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var theme = PaneTheme.Current();
            var fill = inner.Enabled ? theme.Surface : theme.BtnDisabledBg;
            using (var bg = new SolidBrush(fill))
                e.Graphics.FillRectangle(bg, ClientRectangle);
            if (Width >= 2 && Height >= 2)
            {
                var borderColor = (inner.Focused && inner.Enabled) ? theme.Accent : theme.Border;
                using (var pen = new Pen(borderColor, 1f))
                    e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
            }
        }
    }

    internal sealed class ThemedBorderHook : NativeWindow
    {
        private const int GwlStyle = -16;
        private const int WsVScroll = 0x00200000;
        private const int WsHScroll = 0x00100000;
        private const int WmSetFocus = 0x0007;
        private const int WmKillFocus = 0x0008;
        private const int WmNcPaint = 0x0085;
        private const int WmNcMouseMove = 0x00A0;
        private const int WmMouseMove = 0x0200;
        private const int WmNcMouseLeave = 0x02A2;
        private const int WmMouseLeave = 0x02A3;
        private const int WmPrint = 0x0317;

        private readonly Control control;
        private readonly Func<PaneTheme> getTheme;
        private bool detached;
        private bool mouseInside;

        internal ThemedBorderHook(Control control, Func<PaneTheme> getTheme)
        {
            this.control = control;
            this.getTheme = getTheme;
            control.HandleCreated += OnHandleCreated;
            control.HandleDestroyed += OnHandleDestroyed;
            control.GotFocus += OnStateChanged;
            control.LostFocus += OnStateChanged;
            control.EnabledChanged += OnStateChanged;
            control.SizeChanged += OnStateChanged;
            if (control.IsHandleCreated) AssignHandle(control.Handle);
        }

        internal void Detach()
        {
            if (detached) return;
            detached = true;
            control.HandleCreated -= OnHandleCreated;
            control.HandleDestroyed -= OnHandleDestroyed;
            control.GotFocus -= OnStateChanged;
            control.LostFocus -= OnStateChanged;
            control.EnabledChanged -= OnStateChanged;
            control.SizeChanged -= OnStateChanged;
            if (Handle != IntPtr.Zero) ReleaseHandle();
        }

        internal void RefreshBorder()
        {
            if (detached || control.IsDisposed || !control.IsHandleCreated) return;
            PaintWindowFrame(control.Handle);
        }

        private void PaintWindowFrame(IntPtr hwnd)
        {
            if (hwnd == IntPtr.Zero) return;
            var hdc = GetWindowDC(hwnd);
            if (hdc == IntPtr.Zero) return;
            try
            {
                using (var graphics = Graphics.FromHdc(hdc))
                    PaintFrame(graphics);
            }
            finally { ReleaseDC(hwnd, hdc); }
        }

        private bool CanSkipDefaultNcPaint(IntPtr hwnd)
        {
            if (!(control is TextBoxBase)) return false;
            var style = GetWindowLong(hwnd, GwlStyle);
            return (style & (WsVScroll | WsHScroll)) == 0;
        }

        private void OnHandleCreated(object sender, EventArgs args)
        {
            if (!detached && control.IsHandleCreated && Handle != control.Handle)
                AssignHandle(control.Handle);
        }

        private void OnHandleDestroyed(object sender, EventArgs args)
        {
            if (Handle != IntPtr.Zero) ReleaseHandle();
        }

        private void OnStateChanged(object sender, EventArgs args)
        {
            RefreshBorder();
        }

        protected override void WndProc(ref Message m)
        {
            if (!detached && !control.IsDisposed && m.Msg == WmNcPaint && CanSkipDefaultNcPaint(m.HWnd))
            {
                PaintWindowFrame(m.HWnd);
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
            if (detached || control.IsDisposed) return;
            if (m.Msg == WmNcPaint)
            {
                PaintWindowFrame(m.HWnd);
            }
            else if (m.Msg == WmSetFocus || m.Msg == WmKillFocus || m.Msg == WmMouseLeave || m.Msg == WmNcMouseLeave)
            {
                if (m.Msg == WmMouseLeave || m.Msg == WmNcMouseLeave) mouseInside = false;
                if (control is TextBoxBase) PaintWindowFrame(m.HWnd);
            }
            else if ((m.Msg == WmMouseMove || m.Msg == WmNcMouseMove) && control is TextBoxBase)
            {
                if (!mouseInside)
                {
                    mouseInside = true;
                    PaintWindowFrame(m.HWnd);
                }
            }
            else if (m.Msg == WmPrint && m.WParam != IntPtr.Zero)
            {
                try
                {
                    using (var graphics = Graphics.FromHdc(m.WParam))
                        PaintFrame(graphics);
                }
                catch { }
            }
        }

        private void PaintFrame(Graphics graphics)
        {
            var theme = getTheme();
            if (theme == null) return;
            var width = control.Width;
            var height = control.Height;
            if (width < 2 || height < 2) return;
            var focused = control.Focused && control.Enabled;
            var borderColor = focused ? theme.Accent : theme.Border;
            using (var pen = new Pen(borderColor, 1f))
                graphics.DrawRectangle(pen, 0, 0, width - 1, height - 1);
            var textBox = control as TextBoxBase;
            if (textBox != null && textBox.BorderStyle == BorderStyle.Fixed3D && width >= 4 && height >= 4)
            {
                using (var inner = new Pen(control.BackColor, 1f))
                    graphics.DrawRectangle(inner, 1, 1, width - 3, height - 3);
            }
        }

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindowDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    }

    internal sealed class ThemedProgressBar : ProgressBar
    {
        private PaneTheme theme = PaneTheme.Current();
        private readonly Timer marqueeTimer = new Timer { Interval = 30 };
        private float marqueeOffset;

        internal ThemedProgressBar()
        {
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer, true);
            marqueeTimer.Tick += (sender, args) =>
            {
                if (!Visible || Style != ProgressBarStyle.Marquee)
                {
                    marqueeTimer.Stop();
                    return;
                }
                marqueeOffset += 0.03f;
                if (marqueeOffset > 1.3f) marqueeOffset = -0.3f;
                Invalidate();
            };
        }

        internal void ApplyTheme(PaneTheme next)
        {
            theme = next ?? PaneTheme.Light;
            Invalidate();
        }

        protected override void OnVisibleChanged(EventArgs e)
        {
            base.OnVisibleChanged(e);
            SyncAnimation();
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SyncAnimation();
        }

        private void SyncAnimation()
        {
            if (IsDisposed) return;
            var animate = Visible && IsHandleCreated && Style == ProgressBarStyle.Marquee;
            if (animate && !marqueeTimer.Enabled) marqueeTimer.Start();
            else if (!animate && marqueeTimer.Enabled) marqueeTimer.Stop();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            SyncAnimation();
            var rect = ClientRectangle;
            if (rect.Width <= 0 || rect.Height <= 0) return;
            using (var trough = new SolidBrush(theme.CardBg))
                e.Graphics.FillRectangle(trough, rect);
            var inner = new Rectangle(1, 1, Math.Max(0, rect.Width - 2), Math.Max(0, rect.Height - 2));
            if (inner.Width > 0 && inner.Height > 0)
            {
                if (Style == ProgressBarStyle.Marquee)
                {
                    var barWidth = Math.Max(28, (int)(inner.Width * 0.30f));
                    var x = inner.Left + (int)((inner.Width + barWidth) * marqueeOffset) - barWidth;
                    var fill = Rectangle.Intersect(inner, new Rectangle(x, inner.Top, barWidth, inner.Height));
                    if (fill.Width > 0)
                        using (var accent = new SolidBrush(theme.Accent))
                            e.Graphics.FillRectangle(accent, fill);
                }
                else
                {
                    var range = Math.Max(1, Maximum - Minimum);
                    var ratio = Math.Max(0.0, Math.Min(1.0, (double)(Value - Minimum) / range));
                    var fillWidth = (int)Math.Round(inner.Width * ratio);
                    if (fillWidth > 0)
                        using (var accent = new SolidBrush(theme.Accent))
                            e.Graphics.FillRectangle(accent, inner.Left, inner.Top, fillWidth, inner.Height);
                }
            }
            using (var border = new Pen(theme.Border))
                e.Graphics.DrawRectangle(border, 0, 0, rect.Width - 1, rect.Height - 1);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                marqueeTimer.Stop();
                marqueeTimer.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    internal static class ThemedMessageBox
    {
        internal static DialogResult Show(string text, string caption = "WordGit",
            MessageBoxButtons buttons = MessageBoxButtons.OK,
            MessageBoxIcon icon = MessageBoxIcon.None,
            MessageBoxDefaultButton defaultButton = MessageBoxDefaultButton.Button1)
        {
            return Show(null, text, caption, buttons, icon, defaultButton);
        }

        internal static DialogResult Show(IWin32Window owner, string text, string caption = "WordGit",
            MessageBoxButtons buttons = MessageBoxButtons.OK,
            MessageBoxIcon icon = MessageBoxIcon.None,
            MessageBoxDefaultButton defaultButton = MessageBoxDefaultButton.Button1)
        {
            try
            {
                using (var dialog = CreateForm(text, caption, buttons, icon, defaultButton))
                {
                    var resolved = DialogPlacement.Prepare(dialog, owner);
                    return resolved == null ? dialog.ShowDialog() : dialog.ShowDialog(resolved);
                }
            }
            catch (Exception)
            {
                return owner == null
                    ? MessageBox.Show(text, caption, buttons, icon, defaultButton)
                    : MessageBox.Show(owner, text, caption, buttons, icon, defaultButton);
            }
        }

        internal static Form CreateForm(string text, string caption,
            MessageBoxButtons buttons = MessageBoxButtons.OK,
            MessageBoxIcon icon = MessageBoxIcon.None,
            MessageBoxDefaultButton defaultButton = MessageBoxDefaultButton.Button1)
        {
            var title = String.IsNullOrWhiteSpace(caption) ? "WordGit" : caption;
            var bodyText = (text ?? "").Replace("\r\n", "\n").Replace("\n", Environment.NewLine);
            var dialog = new Form
            {
                Name = "themedMessageBox",
                Text = title,
                Font = DialogLayout.UiFont,
                AutoScaleMode = AutoScaleMode.Font,
                FormBorderStyle = FormBorderStyle.FixedDialog,
                StartPosition = FormStartPosition.CenterParent,
                MinimizeBox = false,
                MaximizeBox = false,
                ShowInTaskbar = false,
                KeyPreview = true
            };
            var width = DialogLayout.ScaleWidth(440, dialog.Font);
            dialog.ClientSize = new Size(width, 160);
            dialog.MinimumSize = new Size(Math.Min(width, DialogLayout.ScaleWidth(380, dialog.Font)), 140);

            var layout = DialogLayout.Stack(2);
            layout.Dock = DockStyle.Top;
            layout.AutoSize = true;
            layout.AutoSizeMode = AutoSizeMode.GrowAndShrink;
            layout.Padding = new Padding(18, 16, 18, 14);
            layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            dialog.Controls.Add(layout);

            var hasIcon = icon != MessageBoxIcon.None;
            var content = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink,
                ColumnCount = hasIcon ? 2 : 1, RowCount = 1, Margin = new Padding(0, 0, 0, 8)
            };
            if (hasIcon)
            {
                content.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
                content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                var badge = new BadgeIcon(icon);
                content.Controls.Add(badge, 0, 0);
            }
            else
            {
                content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            }
            content.RowStyles.Add(new RowStyle(SizeType.AutoSize));

            var messageLabel = DialogLayout.Label(bodyText);
            messageLabel.Name = "messageText";
            messageLabel.Margin = new Padding(0, 3, 0, 4);
            content.Controls.Add(messageLabel, hasIcon ? 1 : 0, 0);
            layout.Controls.Add(content, 0, 0);

            var actions = DialogLayout.Buttons(true);
            actions.Margin = new Padding(0, 6, 0, 0);
            layout.Controls.Add(actions, 0, 1);
            ConfigureButtons(dialog, actions, buttons, defaultButton);

            dialog.KeyDown += (sender, args) =>
            {
                if (args.Control && args.KeyCode == Keys.C)
                {
                    try { Clipboard.SetText(title + Environment.NewLine + Environment.NewLine + bodyText); }
                    catch (ExternalException) { }
                    args.SuppressKeyPress = true;
                }
            };

            DialogLayout.UseCrispText(dialog);
            DialogLayout.FitContentHeight(dialog, layout, wrapWidth =>
            {
                var iconReserve = hasIcon ? BadgeIcon.ReserveWidth(dialog.Font) : 0;
                messageLabel.MaximumSize = new Size(Math.Max(180, wrapWidth - iconReserve), 0);
            });
            return dialog;
        }

        private static void ConfigureButtons(Form dialog, FlowLayoutPanel actions,
            MessageBoxButtons buttons, MessageBoxDefaultButton defaultButton)
        {
            if (buttons == MessageBoxButtons.YesNo)
            {
                var no = DialogLayout.Button(UiText.DialogNo);
                no.Name = "messageNo";
                no.DialogResult = DialogResult.No;
                no.MinimumSize = new Size(76, 0);
                var yes = DialogLayout.Button(UiText.DialogYes);
                yes.Name = "messageYes";
                yes.DialogResult = DialogResult.Yes;
                yes.MinimumSize = new Size(76, 0);
                // RightToLeft flow: first added appears rightmost.
                actions.Controls.Add(no);
                actions.Controls.Add(yes);
                dialog.CancelButton = no;
                if (defaultButton == MessageBoxDefaultButton.Button2)
                {
                    DialogTheme.MarkSecondary(yes);
                    DialogTheme.MarkSecondary(no);
                    dialog.AcceptButton = no;
                    dialog.ActiveControl = no;
                }
                else
                {
                    DialogTheme.MarkPrimary(yes);
                    DialogTheme.MarkSecondary(no);
                    dialog.AcceptButton = yes;
                    dialog.ActiveControl = yes;
                }
                return;
            }

            if (buttons == MessageBoxButtons.OKCancel)
            {
                var cancel = DialogLayout.Button(UiText.CommonCancel);
                cancel.Name = "messageCancel";
                cancel.DialogResult = DialogResult.Cancel;
                cancel.MinimumSize = new Size(76, 0);
                var ok = DialogLayout.Button(UiText.CommonOk);
                ok.Name = "messageOk";
                ok.DialogResult = DialogResult.OK;
                ok.MinimumSize = new Size(76, 0);
                actions.Controls.Add(cancel);
                actions.Controls.Add(ok);
                dialog.CancelButton = cancel;
                if (defaultButton == MessageBoxDefaultButton.Button2)
                {
                    DialogTheme.MarkSecondary(ok);
                    DialogTheme.MarkSecondary(cancel);
                    dialog.AcceptButton = cancel;
                    dialog.ActiveControl = cancel;
                }
                else
                {
                    DialogTheme.MarkPrimary(ok);
                    DialogTheme.MarkSecondary(cancel);
                    dialog.AcceptButton = ok;
                    dialog.ActiveControl = ok;
                }
                return;
            }

            var singleOk = DialogLayout.Button(UiText.CommonOk);
            singleOk.Name = "messageOk";
            singleOk.DialogResult = DialogResult.OK;
            singleOk.MinimumSize = new Size(76, 0);
            DialogTheme.MarkPrimary(singleOk);
            actions.Controls.Add(singleOk);
            dialog.AcceptButton = singleOk;
            dialog.CancelButton = singleOk;
            dialog.ActiveControl = singleOk;
        }

        private sealed class BadgeIcon : Control
        {
            private readonly MessageBoxIcon kind;

            internal BadgeIcon(MessageBoxIcon kind)
            {
                this.kind = kind;
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                    ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
                BackColor = Color.Transparent;
                TabStop = false;
                Size = new Size(30, 30);
                Margin = new Padding(0, 1, 14, 0);
            }

            internal static int ReserveWidth(Font font)
            {
                var scale = font == null ? 1f : Math.Max(1f, font.Height / 15f);
                return (int)Math.Ceiling(46 * scale);
            }

            protected override void OnPaint(PaintEventArgs e)
            {
                var theme = PaneTheme.Current();
                var g = e.Graphics;
                g.SmoothingMode = SmoothingMode.AntiAlias;
                var size = Math.Min(Width, Height) - 2;
                var rect = new RectangleF(1f, 1f, size, size);
                Color color;
                string glyph;
                switch (kind)
                {
                    case MessageBoxIcon.Warning:
                        color = theme.DirtyInk;
                        glyph = "!";
                        break;
                    case MessageBoxIcon.Error:
                        color = theme.ErrorInk;
                        glyph = "\u00D7";
                        break;
                    case MessageBoxIcon.Question:
                        color = theme.Accent;
                        glyph = "?";
                        break;
                    default:
                        color = theme.Accent;
                        glyph = "i";
                        break;
                }
                using (var bg = new SolidBrush(Color.FromArgb(theme.IsDark ? 42 : 26, color)))
                    g.FillEllipse(bg, rect);
                using (var pen = new Pen(color, 1.6f))
                    g.DrawEllipse(pen, rect);
                using (var font = new Font(DialogLayout.UiFont.FontFamily, size * 0.48f, FontStyle.Bold, GraphicsUnit.Pixel))
                using (var fg = new SolidBrush(color))
                using (var fmt = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(glyph, font, fg, new RectangleF(rect.X, rect.Y + 0.5f, rect.Width, rect.Height), fmt);
            }
        }
    }
}
