using System;
using System.Drawing;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace WordGit
{
    internal sealed class PaneTheme
    {
        // Set only by UI tests to deterministically render both themes on any host machine.
        internal static PaneTheme Override { get; set; }
        // User's configured theme preference from SharedSettings: "auto", "light", or "dark".
        internal static string Preference = "auto";

        internal readonly bool IsDark;
        internal readonly Color Canvas;
        internal readonly Color Surface;
        internal readonly Color CardBg;
        internal readonly Color StripBg;
        internal readonly Color Splitter;
        internal readonly Color Border;
        internal readonly Color GridLine;
        internal readonly Color Ink;
        internal readonly Color MutedInk;
        internal readonly Color Accent;
        internal readonly Color SelectionBg;
        internal readonly Color SelectionStrongBg;
        internal readonly Color SelectionStrongFg;
        internal readonly Color BtnBg;
        internal readonly Color BtnHover;
        internal readonly Color BtnDown;
        internal readonly Color BtnBorder;
        internal readonly Color BtnDisabledBg;
        internal readonly Color BtnDisabledFg;
        internal readonly Color BtnDisabledBorder;
        internal readonly Color PrimaryBg;
        internal readonly Color PrimaryHover;
        internal readonly Color PrimaryBorder;
        internal readonly Color PrimaryDisabledBg;
        internal readonly Color PrimaryDisabledFg;
        internal readonly Color PrimaryDisabledBorder;
        internal readonly Color CleanInk;
        internal readonly Color DirtyInk;
        internal readonly Color ErrorInk;
        internal readonly Color CommentAccent;
        internal readonly Color InsertAccent;
        internal readonly Color DeleteAccent;
        internal readonly Color FormatAccent;
        internal readonly Color RefTagBg;
        internal readonly Color RefTagFg;
        internal readonly Color RefTagBorder;
        internal readonly Color MilestoneBg;
        internal readonly Color MilestoneFg;
        internal readonly Color MilestoneBorder;
        internal readonly Color NoticeBg;
        internal readonly Color NoticeFg;
        internal readonly Color NoticeBorder;
        internal readonly Color Placeholder;

        internal static readonly PaneTheme Light = new PaneTheme(
            isDark: false,
            canvas: Color.FromArgb(245, 247, 250),
            surface: Color.White,
            cardBg: Color.White,
            stripBg: Color.FromArgb(234, 239, 246),
            splitter: Color.FromArgb(226, 232, 240),
            border: Color.FromArgb(216, 223, 233),
            gridLine: Color.FromArgb(224, 229, 236),
            ink: Color.FromArgb(31, 42, 57),
            mutedInk: Color.FromArgb(95, 110, 130),
            accent: Color.FromArgb(37, 99, 194),
            selectionBg: Color.FromArgb(225, 237, 254),
            selectionStrongBg: Color.FromArgb(0, 120, 212),
            selectionStrongFg: Color.White,
            btnBg: Color.White,
            btnHover: Color.FromArgb(238, 244, 255),
            btnDown: Color.FromArgb(224, 235, 252),
            btnBorder: Color.FromArgb(204, 212, 224),
            btnDisabledBg: Color.FromArgb(241, 244, 248),
            btnDisabledFg: Color.FromArgb(126, 138, 154),
            btnDisabledBorder: Color.FromArgb(224, 229, 236),
            primaryBg: Color.FromArgb(37, 99, 194),
            primaryHover: Color.FromArgb(48, 113, 212),
            primaryBorder: Color.FromArgb(29, 82, 165),
            primaryDisabledBg: Color.FromArgb(219, 227, 238),
            primaryDisabledFg: Color.FromArgb(115, 130, 150),
            primaryDisabledBorder: Color.FromArgb(204, 214, 228),
            cleanInk: Color.FromArgb(34, 125, 72),
            dirtyInk: Color.FromArgb(176, 106, 14),
            errorInk: Color.FromArgb(185, 50, 45),
            commentAccent: Color.SteelBlue,
            insertAccent: Color.SeaGreen,
            deleteAccent: Color.Firebrick,
            formatAccent: Color.DarkViolet,
            refTagBg: Color.AliceBlue,
            refTagFg: Color.SlateGray,
            refTagBorder: Color.SlateGray,
            milestoneBg: Color.FromArgb(254, 243, 199),
            milestoneFg: Color.FromArgb(146, 64, 14),
            milestoneBorder: Color.FromArgb(245, 158, 11),
            noticeBg: Color.FromArgb(255, 248, 232),
            noticeFg: Color.FromArgb(140, 82, 12),
            noticeBorder: Color.FromArgb(236, 200, 126),
            placeholder: Color.FromArgb(228, 233, 241));

        internal static readonly PaneTheme Dark = new PaneTheme(
            isDark: true,
            canvas: Color.FromArgb(38, 38, 38),
            surface: Color.FromArgb(30, 30, 30),
            cardBg: Color.FromArgb(45, 45, 45),
            stripBg: Color.FromArgb(48, 48, 48),
            splitter: Color.FromArgb(58, 58, 58),
            border: Color.FromArgb(68, 68, 68),
            gridLine: Color.FromArgb(52, 52, 52),
            ink: Color.FromArgb(236, 236, 236),
            mutedInk: Color.FromArgb(164, 170, 178),
            accent: Color.FromArgb(100, 162, 248),
            selectionBg: Color.FromArgb(44, 65, 94),
            selectionStrongBg: Color.FromArgb(43, 91, 158),
            selectionStrongFg: Color.White,
            btnBg: Color.FromArgb(54, 54, 54),
            btnHover: Color.FromArgb(68, 68, 68),
            btnDown: Color.FromArgb(78, 78, 78),
            btnBorder: Color.FromArgb(82, 82, 82),
            btnDisabledBg: Color.FromArgb(44, 44, 44),
            btnDisabledFg: Color.FromArgb(118, 122, 128),
            btnDisabledBorder: Color.FromArgb(60, 60, 60),
            primaryBg: Color.FromArgb(47, 114, 212),
            primaryHover: Color.FromArgb(62, 130, 229),
            primaryBorder: Color.FromArgb(38, 96, 184),
            primaryDisabledBg: Color.FromArgb(46, 58, 76),
            primaryDisabledFg: Color.FromArgb(128, 144, 168),
            primaryDisabledBorder: Color.FromArgb(60, 74, 96),
            cleanInk: Color.FromArgb(90, 196, 132),
            dirtyInk: Color.FromArgb(240, 176, 76),
            errorInk: Color.FromArgb(242, 116, 116),
            commentAccent: Color.FromArgb(105, 169, 232),
            insertAccent: Color.FromArgb(90, 196, 132),
            deleteAccent: Color.FromArgb(242, 116, 116),
            formatAccent: Color.FromArgb(192, 139, 245),
            refTagBg: Color.FromArgb(38, 56, 78),
            refTagFg: Color.FromArgb(154, 194, 237),
            refTagBorder: Color.FromArgb(77, 115, 158),
            milestoneBg: Color.FromArgb(59, 47, 24),
            milestoneFg: Color.FromArgb(252, 211, 77),
            milestoneBorder: Color.FromArgb(180, 83, 9),
            noticeBg: Color.FromArgb(56, 46, 26),
            noticeFg: Color.FromArgb(242, 198, 114),
            noticeBorder: Color.FromArgb(118, 92, 42),
            placeholder: Color.FromArgb(58, 58, 58));

        private PaneTheme(bool isDark, Color canvas, Color surface, Color cardBg, Color stripBg, Color splitter, Color border,
            Color gridLine, Color ink, Color mutedInk, Color accent, Color selectionBg, Color selectionStrongBg, Color selectionStrongFg,
            Color btnBg, Color btnHover, Color btnDown, Color btnBorder, Color btnDisabledBg, Color btnDisabledFg, Color btnDisabledBorder,
            Color primaryBg, Color primaryHover, Color primaryBorder, Color primaryDisabledBg, Color primaryDisabledFg, Color primaryDisabledBorder,
            Color cleanInk, Color dirtyInk, Color errorInk, Color commentAccent, Color insertAccent, Color deleteAccent, Color formatAccent,
            Color refTagBg, Color refTagFg, Color refTagBorder,
            Color milestoneBg, Color milestoneFg, Color milestoneBorder,
            Color noticeBg, Color noticeFg, Color noticeBorder, Color placeholder)
        {
            IsDark = isDark;
            Canvas = canvas;
            Surface = surface;
            CardBg = cardBg;
            StripBg = stripBg;
            Splitter = splitter;
            Border = border;
            GridLine = gridLine;
            Ink = ink;
            MutedInk = mutedInk;
            Accent = accent;
            SelectionBg = selectionBg;
            SelectionStrongBg = selectionStrongBg;
            SelectionStrongFg = selectionStrongFg;
            BtnBg = btnBg;
            BtnHover = btnHover;
            BtnDown = btnDown;
            BtnBorder = btnBorder;
            BtnDisabledBg = btnDisabledBg;
            BtnDisabledFg = btnDisabledFg;
            BtnDisabledBorder = btnDisabledBorder;
            PrimaryBg = primaryBg;
            PrimaryHover = primaryHover;
            PrimaryBorder = primaryBorder;
            PrimaryDisabledBg = primaryDisabledBg;
            PrimaryDisabledFg = primaryDisabledFg;
            PrimaryDisabledBorder = primaryDisabledBorder;
            CleanInk = cleanInk;
            DirtyInk = dirtyInk;
            ErrorInk = errorInk;
            CommentAccent = commentAccent;
            InsertAccent = insertAccent;
            DeleteAccent = deleteAccent;
            FormatAccent = formatAccent;
            RefTagBg = refTagBg;
            RefTagFg = refTagFg;
            RefTagBorder = refTagBorder;
            MilestoneBg = milestoneBg;
            MilestoneFg = milestoneFg;
            MilestoneBorder = milestoneBorder;
            NoticeBg = noticeBg;
            NoticeFg = noticeFg;
            NoticeBorder = noticeBorder;
            Placeholder = placeholder;
        }

        // The ink of a kernel tone (views.rs): normal, muted, accent, clean, dirty, warning, error.
        // Warning shares the dirty ink; an unknown tone reads as normal text.
        internal Color ToneInk(string tone)
        {
            switch (tone)
            {
                case "muted": return MutedInk;
                case "accent": return Accent;
                case "clean": return CleanInk;
                case "dirty":
                case "warning": return DirtyInk;
                case "error": return ErrorInk;
                default: return Ink;
            }
        }

        internal static PaneTheme Current()
        {
            if (Override != null) return Override;
            if (String.Equals(Preference, "dark", StringComparison.OrdinalIgnoreCase)) return Dark;
            if (String.Equals(Preference, "light", StringComparison.OrdinalIgnoreCase)) return Light;
            return IsOfficeDark() ? Dark : Light;
        }

        // Office UI Theme DWORD values (Office 2016/2019/2021/365):
        //   0 = Colorful, 3 = Dark Gray, 4 = Black, 5 = White, 6/7 = Use system setting.
        internal static bool IsOfficeDark()
        {
            var officeTheme = ReadDword(@"Software\Microsoft\Office\16.0\Common", "UI Theme")
                ?? ReadDword(@"Software\Microsoft\Office\15.0\Common", "UI Theme");
            if (officeTheme.HasValue)
            {
                if (officeTheme.Value == 3 || officeTheme.Value == 4) return true;
                if (officeTheme.Value == 0 || officeTheme.Value == 5) return false;
            }
            var lightApps = ReadDword(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme");
            return lightApps.HasValue && lightApps.Value == 0;
        }

        private static int? ReadDword(string subKey, string name)
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(subKey))
                {
                    if (key == null) return null;
                    var value = key.GetValue(name);
                    if (value is int) return (int)value;
                    if (value != null) return Convert.ToInt32(value);
                }
            }
            catch { }
            return null;
        }

        internal static void ConfigureButton(Button button, bool primary, Func<PaneTheme> getTheme)
        {
            button.UseCompatibleTextRendering = false;
            button.UseVisualStyleBackColor = false;
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 1;
            button.Tag = primary ? "primary" : "secondary";
            Action sync = () => ApplyButtonColors(button, getTheme(), primary);
            button.EnabledChanged += (sender, args) => sync();
            // WinForms paints disabled flat button text with a light emboss shadow that looks
            // washed out on dark surfaces; draw crisp flat disabled text cleanly in dark mode.
            button.Paint += (sender, args) =>
            {
                var theme = getTheme();
                if (button.Enabled || !theme.IsDark) return;
                var rect = button.ClientRectangle;
                var bg = primary ? theme.PrimaryDisabledBg : theme.BtnDisabledBg;
                var border = primary ? theme.PrimaryDisabledBorder : theme.BtnDisabledBorder;
                var fg = primary ? theme.PrimaryDisabledFg : theme.BtnDisabledFg;
                using (var fill = new SolidBrush(bg))
                    args.Graphics.FillRectangle(fill, rect);
                using (var pen = new Pen(border))
                    args.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, rect.Width - 1), Math.Max(0, rect.Height - 1));
                var textBounds = new Rectangle(rect.X + 2, rect.Y, Math.Max(0, rect.Width - 4), rect.Height);
                var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
                if (button.AutoEllipsis) flags |= TextFormatFlags.EndEllipsis;
                TextRenderer.DrawText(args.Graphics, button.Text, button.Font, textBounds, fg, flags);
            };
            sync();
        }

        internal static void ApplyButtonColors(Button button, PaneTheme theme, bool primary)
        {
            button.FlatAppearance.MouseOverBackColor = primary ? theme.PrimaryHover : theme.BtnHover;
            button.FlatAppearance.MouseDownBackColor = primary ? theme.PrimaryBorder : theme.BtnDown;
            if (primary)
            {
                button.BackColor = button.Enabled ? theme.PrimaryBg : theme.PrimaryDisabledBg;
                button.ForeColor = button.Enabled ? Color.White : theme.PrimaryDisabledFg;
                button.FlatAppearance.BorderColor = button.Enabled ? theme.PrimaryBorder : theme.PrimaryDisabledBorder;
            }
            else
            {
                button.BackColor = button.Enabled ? theme.BtnBg : theme.BtnDisabledBg;
                button.ForeColor = button.Enabled ? theme.Ink : theme.BtnDisabledFg;
                button.FlatAppearance.BorderColor = button.Enabled ? theme.BtnBorder : theme.BtnDisabledBorder;
            }
            button.Invalidate();
        }

        internal static void ConfigureDangerButton(Button button, Func<PaneTheme> getTheme)
        {
            button.UseCompatibleTextRendering = false;
            button.UseVisualStyleBackColor = false;
            button.FlatStyle = FlatStyle.Flat;
            button.FlatAppearance.BorderSize = 1;
            button.Tag = "danger";
            Action sync = () => ApplyDangerButtonColors(button, getTheme());
            button.EnabledChanged += (sender, args) => sync();
            button.Paint += (sender, args) =>
            {
                var theme = getTheme();
                if (button.Enabled || !theme.IsDark) return;
                var rect = button.ClientRectangle;
                using (var fill = new SolidBrush(theme.BtnDisabledBg))
                    args.Graphics.FillRectangle(fill, rect);
                using (var pen = new Pen(theme.BtnDisabledBorder))
                    args.Graphics.DrawRectangle(pen, 0, 0, Math.Max(0, rect.Width - 1), Math.Max(0, rect.Height - 1));
                var textBounds = new Rectangle(rect.X + 2, rect.Y, Math.Max(0, rect.Width - 4), rect.Height);
                var flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter |
                    TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix;
                if (button.AutoEllipsis) flags |= TextFormatFlags.EndEllipsis;
                TextRenderer.DrawText(args.Graphics, button.Text, button.Font, textBounds, theme.BtnDisabledFg, flags);
            };
            sync();
        }

        internal static void ApplyDangerButtonColors(Button button, PaneTheme theme)
        {
            var dangerBg = Color.FromArgb(220, 38, 38);
            var dangerHover = Color.FromArgb(185, 28, 28);
            var dangerDown = Color.FromArgb(153, 27, 27);
            button.FlatAppearance.MouseOverBackColor = dangerHover;
            button.FlatAppearance.MouseDownBackColor = dangerDown;
            button.BackColor = button.Enabled ? dangerBg : theme.BtnDisabledBg;
            button.ForeColor = button.Enabled ? Color.White : theme.BtnDisabledFg;
            button.FlatAppearance.BorderColor = button.Enabled ? dangerHover : theme.BtnDisabledBorder;
            button.Invalidate();
        }

        internal static void ApplyMenuTheme(ContextMenuStrip menu, PaneTheme theme)
        {
            menu.BackColor = theme.IsDark ? theme.CardBg : Color.White;
            menu.ForeColor = theme.Ink;
            menu.Renderer = theme.IsDark ? (ToolStripRenderer)new DarkMenuRenderer(theme) : new ToolStripProfessionalRenderer();
        }

        private sealed class ToolTipThemeState
        {
            internal Func<PaneTheme> GetTheme;
            internal bool Hooked;
        }

        private static readonly ConditionalWeakTable<ToolTip, ToolTipThemeState> ToolTipStates =
            new ConditionalWeakTable<ToolTip, ToolTipThemeState>();

        internal static void ApplyToolTipTheme(ToolTip tip, Func<PaneTheme> getTheme)
        {
            if (tip == null || getTheme == null) return;
            var state = ToolTipStates.GetOrCreateValue(tip);
            state.GetTheme = getTheme;
            var current = getTheme() ?? PaneTheme.Current();
            tip.OwnerDraw = true;
            tip.UseFading = false;
            tip.UseAnimation = false;
            tip.BackColor = current.IsDark ? current.CardBg : Color.White;
            tip.ForeColor = current.Ink;
            if (state.Hooked) return;
            state.Hooked = true;
            const TextFormatFlags flags = TextFormatFlags.Left | TextFormatFlags.Top | TextFormatFlags.NoPrefix | TextFormatFlags.WordBreak;
            tip.Popup += (sender, args) =>
            {
                var control = args.AssociatedControl;
                if (control == null || control.IsDisposed) return;
                var text = tip.GetToolTip(control);
                if (String.IsNullOrEmpty(text)) return;
                var scale = 1f;
                Graphics g = null;
                try
                {
                    if (control.IsHandleCreated)
                    {
                        g = control.CreateGraphics();
                        if (g.DpiX > 0) scale = g.DpiX / 96f;
                    }
                    var maxW = Math.Max(180, (int)Math.Round(420 * scale));
                    var padX = Math.Max(6, (int)Math.Round(9 * scale));
                    var padY = Math.Max(4, (int)Math.Round(6 * scale));
                    using (var font = SystemFonts.MessageBoxFont)
                    {
                        var measured = g != null
                            ? TextRenderer.MeasureText(g, text, font, new Size(maxW, 4096), flags)
                            : TextRenderer.MeasureText(text, font, new Size(maxW, 4096), flags);
                        args.ToolTipSize = new Size(
                            Math.Max(24, measured.Width + padX * 2 + 2),
                            Math.Max(20, measured.Height + padY * 2 + 2));
                    }
                }
                finally
                {
                    if (g != null) g.Dispose();
                }
            };
            tip.Draw += (sender, args) =>
            {
                var theme = state.GetTheme == null ? PaneTheme.Current() : (state.GetTheme() ?? PaneTheme.Current());
                var bg = theme.IsDark ? theme.CardBg : Color.White;
                var border = theme.IsDark ? theme.Border : Color.FromArgb(196, 202, 212);
                var bounds = args.Bounds;
                using (var fill = new SolidBrush(bg))
                    args.Graphics.FillRectangle(fill, bounds);
                using (var pen = new Pen(border))
                    args.Graphics.DrawRectangle(pen, bounds.X, bounds.Y, Math.Max(0, bounds.Width - 1), Math.Max(0, bounds.Height - 1));
                var scale = args.Graphics.DpiX > 0 ? args.Graphics.DpiX / 96f : 1f;
                var padX = Math.Max(6, (int)Math.Round(9 * scale));
                var padY = Math.Max(4, (int)Math.Round(6 * scale));
                var textRect = new Rectangle(bounds.X + padX + 1, bounds.Y + padY + 1,
                    Math.Max(0, bounds.Width - padX * 2 - 2), Math.Max(0, bounds.Height - padY * 2 - 2));
                using (var font = SystemFonts.MessageBoxFont)
                    TextRenderer.DrawText(args.Graphics, args.ToolTipText ?? "", font, textRect, theme.Ink, flags);
            };
        }

        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoMove = 0x0002;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpFrameChanged = 0x0020;
        private const uint RdwInvalidate = 0x0001;
        private const uint RdwFrame = 0x0400;
        private static readonly Color DarkScrollTrack = Color.FromArgb(23, 23, 23);

        private sealed class ScrollbarState
        {
            internal Func<PaneTheme> GetTheme;
            internal bool Hooked;
            internal IntPtr LastHwnd;
            internal bool? LastDark;
            internal IntPtr LastComboListHwnd;
            internal bool? LastComboListDark;
            internal DarkScrollCornerHook CornerHook;
        }

        private static readonly ConditionalWeakTable<Control, ScrollbarState> ScrollbarStates =
            new ConditionalWeakTable<Control, ScrollbarState>();

        internal static void ConfigureScrollbars(Control control, Func<PaneTheme> getTheme)
        {
            if (control == null || control.IsDisposed || getTheme == null) return;
            var state = ScrollbarStates.GetOrCreateValue(control);
            state.GetTheme = getTheme;
            if (!state.Hooked)
            {
                state.Hooked = true;
                control.HandleCreated += (sender, args) =>
                {
                    var current = state.GetTheme == null ? PaneTheme.Current() : state.GetTheme();
                    ApplyScrollbarThemeCore(control, state, current != null && current.IsDark);
                };
                control.Disposed += (sender, args) =>
                {
                    if (state.CornerHook != null)
                    {
                        state.CornerHook.Detach();
                        state.CornerHook = null;
                    }
                };

                var grid = control as DataGridView;
                if (grid != null)
                {
                    Action<ScrollBar> hookGridBar = bar =>
                    {
                        ConfigureScrollbars(bar, state.GetTheme ?? getTheme);
                        EventHandler invalidateCorner = (s, e) =>
                        {
                            if (grid.IsDisposed || !grid.IsHandleCreated) return;
                            var hs = grid.Controls.OfType<HScrollBar>().FirstOrDefault();
                            var vs = grid.Controls.OfType<VScrollBar>().FirstOrDefault();
                            if (hs != null && vs != null)
                            {
                                grid.Invalidate(new Rectangle(
                                    vs.Left,
                                    hs.Top,
                                    Math.Max(1, grid.ClientSize.Width - vs.Left),
                                    Math.Max(1, grid.ClientSize.Height - hs.Top)));
                            }
                        };
                        bar.VisibleChanged += invalidateCorner;
                        bar.LocationChanged += invalidateCorner;
                        bar.SizeChanged += invalidateCorner;
                    };
                    foreach (Control child in grid.Controls)
                    {
                        var bar = child as ScrollBar;
                        if (bar != null) hookGridBar(bar);
                    }
                    grid.ControlAdded += (sender, args) =>
                    {
                        var bar = args.Control as ScrollBar;
                        if (bar != null) hookGridBar(bar);
                    };
                    grid.Paint += (sender, args) =>
                    {
                        var current = state.GetTheme == null ? null : state.GetTheme();
                        if (current == null || !current.IsDark) return;
                        var hs = grid.Controls.OfType<HScrollBar>().FirstOrDefault();
                        var vs = grid.Controls.OfType<VScrollBar>().FirstOrDefault();
                        if (hs != null && vs != null && hs.Visible && vs.Visible)
                        {
                            using (var fill = new SolidBrush(DarkScrollTrack))
                                args.Graphics.FillRectangle(fill, vs.Left, hs.Top,
                                    Math.Max(vs.Width, grid.ClientSize.Width - vs.Left),
                                    Math.Max(hs.Height, grid.ClientSize.Height - hs.Top));
                        }
                    };
                }
                else if (control is ComboBox)
                {
                    var combo = (ComboBox)control;
                    combo.DropDown += (sender, args) =>
                    {
                        var current = state.GetTheme == null ? PaneTheme.Current() : state.GetTheme();
                        ApplyComboListScrollbarTheme(combo, state, current != null && current.IsDark);
                    };
                }
                else if (!(control is ScrollBar))
                {
                    state.CornerHook = new DarkScrollCornerHook(control, () =>
                    {
                        var current = state.GetTheme == null ? null : state.GetTheme();
                        return current != null && current.IsDark;
                    });
                }
            }

            var initial = getTheme();
            ApplyScrollbarThemeCore(control, state, initial != null && initial.IsDark);
        }

        internal static void ApplyScrollbarTheme(Control control, bool dark)
        {
            if (control == null || control.IsDisposed) return;
            ScrollbarState state;
            if (!ScrollbarStates.TryGetValue(control, out state))
            {
                ConfigureScrollbars(control, () => dark ? Dark : Light);
                if (!ScrollbarStates.TryGetValue(control, out state)) return;
            }
            ApplyScrollbarThemeCore(control, state, dark);
        }

        private static void ApplyScrollbarThemeCore(Control control, ScrollbarState state, bool dark)
        {
            if (control == null || control.IsDisposed) return;
            if (control.IsHandleCreated)
            {
                var hwnd = control.Handle;
                var changed = state.LastHwnd != hwnd || !state.LastDark.HasValue || state.LastDark.Value != dark;
                ApplyNativeWindowScrollbarTheme(hwnd, dark, changed);
                state.LastHwnd = hwnd;
                state.LastDark = dark;

                var combo = control as ComboBox;
                if (combo != null)
                    ApplyComboListScrollbarTheme(combo, state, dark);
            }
            foreach (Control child in control.Controls)
            {
                if (child is ScrollBar)
                {
                    if (state.GetTheme != null) ConfigureScrollbars(child, state.GetTheme);
                    ApplyScrollbarTheme(child, dark);
                }
            }
        }

        internal static IntPtr TryGetComboListHwnd(IntPtr comboHwnd)
        {
            if (comboHwnd == IntPtr.Zero) return IntPtr.Zero;
            try
            {
                var info = new ComboBoxInfo { cbSize = Marshal.SizeOf(typeof(ComboBoxInfo)) };
                if (GetComboBoxInfo(comboHwnd, ref info)) return info.hwndList;
            }
            catch { }
            return IntPtr.Zero;
        }

        private static void ApplyComboListScrollbarTheme(ComboBox combo, ScrollbarState state, bool dark)
        {
            if (combo == null || combo.IsDisposed || !combo.IsHandleCreated) return;
            var listHwnd = TryGetComboListHwnd(combo.Handle);
            if (listHwnd == IntPtr.Zero) return;
            var changed = state.LastComboListHwnd != listHwnd ||
                !state.LastComboListDark.HasValue || state.LastComboListDark.Value != dark;
            ApplyNativeWindowScrollbarTheme(listHwnd, dark, changed);
            state.LastComboListHwnd = listHwnd;
            state.LastComboListDark = dark;
        }

        private static void ApplyNativeWindowScrollbarTheme(IntPtr hwnd, bool dark, bool refreshFrame)
        {
            if (hwnd == IntPtr.Zero) return;
            try { AllowDarkModeForWindow(hwnd, dark); }
            catch { }
            try { SetWindowTheme(hwnd, dark ? "DarkMode_Explorer" : "Explorer", null); }
            catch { }
            if (!refreshFrame) return;
            try
            {
                SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0,
                    SwpNoMove | SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpFrameChanged);
                RedrawWindow(hwnd, IntPtr.Zero, IntPtr.Zero, RdwFrame | RdwInvalidate);
            }
            catch { }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativeRect { internal int Left, Top, Right, Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct NativePoint { internal int X, Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct ComboBoxInfo
        {
            internal int cbSize;
            internal NativeRect rcItem;
            internal NativeRect rcButton;
            internal int stateButton;
            internal IntPtr hwndCombo;
            internal IntPtr hwndItem;
            internal IntPtr hwndList;
        }

        private sealed class DarkScrollCornerHook : NativeWindow
        {
            private const int GwlStyle = -16;
            private const int WsVScroll = 0x00200000;
            private const int WsHScroll = 0x00100000;
            private const int WmNcPaint = 0x0085;
            private const int WmPrint = 0x0317;
            private const int PrfNonClient = 0x00000002;

            private readonly Control control;
            private readonly Func<bool> isDark;
            private bool detached;

            internal DarkScrollCornerHook(Control control, Func<bool> isDark)
            {
                this.control = control;
                this.isDark = isDark;
                control.HandleCreated += OnHandleCreated;
                control.HandleDestroyed += OnHandleDestroyed;
                if (control.IsHandleCreated) AssignHandle(control.Handle);
            }

            internal void Detach()
            {
                if (detached) return;
                detached = true;
                control.HandleCreated -= OnHandleCreated;
                control.HandleDestroyed -= OnHandleDestroyed;
                if (Handle != IntPtr.Zero) ReleaseHandle();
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

            protected override void WndProc(ref Message m)
            {
                base.WndProc(ref m);
                if (detached || control.IsDisposed || isDark == null || !isDark()) return;
                if (m.Msg == WmNcPaint)
                {
                    var hdc = GetWindowDC(m.HWnd);
                    if (hdc == IntPtr.Zero) return;
                    try { PaintDeadCorner(m.HWnd, hdc); }
                    finally { ReleaseDC(m.HWnd, hdc); }
                }
                else if (m.Msg == WmPrint && m.WParam != IntPtr.Zero && ((int)m.LParam.ToInt64() & PrfNonClient) != 0)
                {
                    try { PaintDeadCorner(m.HWnd, m.WParam); }
                    catch { }
                }
            }

            private static void PaintDeadCorner(IntPtr hwnd, IntPtr hdc)
            {
                var style = GetWindowLong(hwnd, GwlStyle);
                if ((style & (WsHScroll | WsVScroll)) != (WsHScroll | WsVScroll)) return;
                NativeRect win, cli;
                if (!GetWindowRect(hwnd, out win) || !GetClientRect(hwnd, out cli)) return;
                var origin = new NativePoint { X = 0, Y = 0 };
                var end = new NativePoint { X = cli.Right, Y = cli.Bottom };
                if (!ClientToScreen(hwnd, ref origin) || !ClientToScreen(hwnd, ref end)) return;
                var borderLeft = Math.Max(0, origin.X - win.Left);
                var borderTop = Math.Max(0, origin.Y - win.Top);
                var cornerX = end.X - win.Left;
                var cornerY = end.Y - win.Top;
                var cornerW = (win.Right - win.Left) - cornerX - borderLeft;
                var cornerH = (win.Bottom - win.Top) - cornerY - borderTop;
                if (cornerW <= 0 || cornerH <= 0) return;
                using (var g = Graphics.FromHdc(hdc))
                using (var fill = new SolidBrush(DarkScrollTrack))
                    g.FillRectangle(fill, cornerX, cornerY, cornerW, cornerH);
            }
        }

        [DllImport("uxtheme.dll", CharSet = CharSet.Unicode)]
        private static extern int SetWindowTheme(IntPtr hWnd, string pszSubAppName, string pszSubIdList);

        [DllImport("uxtheme.dll", EntryPoint = "#133")]
        private static extern bool AllowDarkModeForWindow(IntPtr hWnd, bool allow);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        [DllImport("user32.dll")]
        private static extern bool RedrawWindow(IntPtr hWnd, IntPtr lprcUpdate, IntPtr hrgnUpdate, uint flags);

        [DllImport("user32.dll")]
        private static extern bool GetComboBoxInfo(IntPtr hwndCombo, ref ComboBoxInfo info);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);

        [DllImport("user32.dll")]
        private static extern IntPtr GetWindowDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out NativeRect rect);

        [DllImport("user32.dll")]
        private static extern bool GetClientRect(IntPtr hWnd, out NativeRect rect);

        [DllImport("user32.dll")]
        private static extern bool ClientToScreen(IntPtr hWnd, ref NativePoint point);

        private sealed class DarkMenuRenderer : ToolStripProfessionalRenderer
        {
            private readonly PaneTheme theme;

            internal DarkMenuRenderer(PaneTheme theme) : base(new DarkColorTable(theme))
            {
                this.theme = theme;
                RoundedEdges = false;
            }

            protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs args)
            {
                args.TextColor = args.Item.Enabled ? theme.Ink : theme.BtnDisabledFg;
                base.OnRenderItemText(args);
            }

            protected override void OnRenderArrow(ToolStripArrowRenderEventArgs args)
            {
                args.ArrowColor = args.Item != null && args.Item.Enabled ? theme.Ink : theme.BtnDisabledFg;
                base.OnRenderArrow(args);
            }
        }

        private sealed class DarkColorTable : ProfessionalColorTable
        {
            private readonly PaneTheme theme;
            internal DarkColorTable(PaneTheme theme) { this.theme = theme; }
            public override Color ToolStripDropDownBackground { get { return theme.CardBg; } }
            public override Color MenuBorder { get { return theme.Border; } }
            public override Color MenuItemBorder { get { return theme.SelectionBg; } }
            public override Color MenuItemSelected { get { return theme.SelectionBg; } }
            public override Color MenuItemSelectedGradientBegin { get { return theme.SelectionBg; } }
            public override Color MenuItemSelectedGradientEnd { get { return theme.SelectionBg; } }
            public override Color ImageMarginGradientBegin { get { return theme.CardBg; } }
            public override Color ImageMarginGradientMiddle { get { return theme.CardBg; } }
            public override Color ImageMarginGradientEnd { get { return theme.CardBg; } }
            public override Color SeparatorDark { get { return theme.Border; } }
            public override Color SeparatorLight { get { return theme.CardBg; } }
        }
    }

    internal sealed class ThemedComboBox : ComboBox
    {
        private const int WM_PAINT = 0x000F;
        private const int WM_VSCROLL = 0x0115;
        private const int WM_MOUSEWHEEL = 0x020A;
        private const int WM_MOUSEHWHEEL = 0x020E;
        private const int WM_PRINT = 0x0317;
        private const int WM_PRINTCLIENT = 0x0318;
        private const int GWL_STYLE = -16;
        private const int WS_VSCROLL = 0x00200000;
        private const int SB_LINEUP = 0;
        private const int SB_LINEDOWN = 1;
        private PaneTheme theme = PaneTheme.Light;
        private bool forwardingWheel;

        internal void ApplyTheme(PaneTheme next)
        {
            theme = next ?? PaneTheme.Light;
            BackColor = theme.Surface;
            ForeColor = theme.Ink;
            Invalidate();
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_MOUSEWHEEL || m.Msg == WM_MOUSEHWHEEL)
            {
                if (m.Msg == WM_MOUSEWHEEL && DroppedDown)
                {
                    ScrollDroppedDownList(m.WParam);
                    m.Result = IntPtr.Zero;
                    return;
                }
                if (!forwardingWheel)
                {
                    var parent = Parent;
                    if (parent != null && !parent.IsDisposed && parent.IsHandleCreated)
                    {
                        forwardingWheel = true;
                        try { m.Result = SendMessage(parent.Handle, m.Msg, m.WParam, m.LParam); }
                        finally { forwardingWheel = false; }
                        return;
                    }
                }
                m.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref m);
            if (!theme.IsDark) return;
            if (m.Msg == WM_PAINT)
            {
                using (var graphics = Graphics.FromHwnd(Handle))
                    PaintDarkSurface(graphics);
            }
            else if ((m.Msg == WM_PRINT || m.Msg == WM_PRINTCLIENT) && m.WParam != IntPtr.Zero)
            {
                try
                {
                    using (var graphics = Graphics.FromHdc(m.WParam))
                        PaintDarkSurface(graphics);
                }
                catch { }
            }
        }

        private void PaintDarkSurface(Graphics graphics)
        {
            var bg = Enabled ? theme.BtnBg : theme.BtnDisabledBg;
            var border = Enabled ? theme.BtnBorder : theme.BtnDisabledBorder;
            var fg = Enabled ? theme.Ink : theme.BtnDisabledFg;
            using (var fill = new SolidBrush(bg))
                graphics.FillRectangle(fill, 0, 0, Width, Height);
            using (var pen = new Pen(border))
                graphics.DrawRectangle(pen, 0, 0, Math.Max(0, Width - 1), Math.Max(0, Height - 1));
            var arrowWidth = SystemInformation.VerticalScrollBarWidth;
            var textRect = new Rectangle(6, 0, Math.Max(0, Width - arrowWidth - 8), Height);
            var text = SelectedItem == null ? "" : GetItemText(SelectedItem);
            TextRenderer.DrawText(graphics, text, Font, textRect, fg,
                TextFormatFlags.Left | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
            var cx = Width - arrowWidth / 2f - 1f;
            var cy = Height / 2f;
            graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            using (var arrowPen = new Pen(fg, 1.4f))
                graphics.DrawLines(arrowPen, new[]
                {
                    new PointF(cx - 3.5f, cy - 1.5f),
                    new PointF(cx, cy + 2f),
                    new PointF(cx + 3.5f, cy - 1.5f)
                });
        }

        private void ScrollDroppedDownList(IntPtr wParam)
        {
            if (!IsHandleCreated) return;
            var listHwnd = PaneTheme.TryGetComboListHwnd(Handle);
            if (listHwnd == IntPtr.Zero || (GetWindowLong(listHwnd, GWL_STYLE) & WS_VSCROLL) == 0)
                return;
            var delta = (short)((wParam.ToInt64() >> 16) & 0xFFFF);
            if (delta == 0) return;
            var notches = Math.Max(1, Math.Abs((int)delta) / 120);
            var stepLines = SystemInformation.MouseWheelScrollLines > 0 ? SystemInformation.MouseWheelScrollLines : 3;
            var totalLines = notches * stepLines;
            var command = (IntPtr)(delta > 0 ? SB_LINEUP : SB_LINEDOWN);
            for (var i = 0; i < totalLines; i++)
                SendMessage(listHwnd, WM_VSCROLL, command, IntPtr.Zero);
        }

        [DllImport("user32.dll")]
        private static extern IntPtr SendMessage(IntPtr hWnd, int msg, IntPtr wParam, IntPtr lParam);

        [DllImport("user32.dll")]
        private static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    }
}
