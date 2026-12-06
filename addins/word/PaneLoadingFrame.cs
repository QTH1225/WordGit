// SPDX-License-Identifier: GPL-3.0-only
using System;
using System.Drawing;
using System.Windows.Forms;

namespace WordGit
{
    // A single opaque surface covers child HWNDs until the complete pane is ready.
    internal sealed class PaneLoadingFrame : Control
    {
        private PaneTheme theme = PaneTheme.Current();

        internal Func<int> ReviewHeight;
        internal Func<int> FooterHeight;
        // Set the first time the surface actually reaches the screen.
        internal bool Painted { get; private set; }
        internal Action FirstPaint;

        internal PaneLoadingFrame()
        {
            Dock = DockStyle.Fill;
            BackColor = theme.Canvas;
            ForeColor = theme.Ink;
            TabStop = false;
            AccessibleName = UiText.PaneLoadingName;
            AccessibleDescription = UiText.PaneLoadingDescription;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw | ControlStyles.Opaque, true);
        }

        internal void ApplyTheme(PaneTheme next)
        {
            if (next == null) return;
            theme = next;
            BackColor = theme.Canvas;
            ForeColor = theme.Ink;
            Invalidate();
        }

        protected override void OnPaintBackground(PaintEventArgs args)
        {
            args.Graphics.Clear(theme.Canvas);
        }

        protected override void OnPaint(PaintEventArgs args)
        {
            if (!Painted)
            {
                Painted = true;
                var firstPaint = FirstPaint;
                FirstPaint = null;
                if (firstPaint != null) firstPaint();
            }
            var graphics = args.Graphics;
            graphics.Clear(theme.Canvas);
            if (ClientSize.Width < 40 || ClientSize.Height < 120) return;
            var padding = Math.Max(10, Font.Height / 2);
            var width = Math.Max(1, ClientSize.Width - 2 * padding);
            var footer = FooterHeight == null ? 0 : FooterHeight();
            using (var border = new Pen(theme.Border))
            using (var bar = new SolidBrush(theme.Placeholder))
            using (var strip = new SolidBrush(theme.StripBg))
            using (var surface = new SolidBrush(theme.Surface))
            using (var card = new SolidBrush(theme.CardBg))
            using (var heading = new Font(Font, FontStyle.Bold))
            {
                var y = padding;
                // Top document header skeleton
                graphics.FillRectangle(bar, padding, y + 4, Math.Max(60, width * 2 / 5), 14);
                graphics.FillRectangle(bar, padding + width - Math.Min(56, width / 4), y, Math.Min(56, width / 4), 24);
                y += 30;
                graphics.FillRectangle(bar, padding, y, Math.Max(50, width * 3 / 5), 11);
                y += 20;

                // Primary action buttons skeleton
                var gap = 6;
                var buttonWidth = Math.Max(20, (width - 2 * gap) / 3);
                for (var i = 0; i < 3; i++)
                    graphics.FillRectangle(bar, padding + i * (buttonWidth + gap), y, buttonWidth, 28);
                y += 36;

                // Compact remote bar skeleton
                var remoteRect = new Rectangle(padding, y, width, 30);
                graphics.FillRectangle(card, remoteRect);
                graphics.DrawRectangle(border, remoteRect);
                graphics.FillRectangle(bar, padding + 8, y + 9, Math.Max(40, width / 2), 11);
                y += 38;

                // Review toggle strip skeleton
                var reviewStrip = new Rectangle(0, y, ClientSize.Width, 28);
                graphics.FillRectangle(strip, reviewStrip);
                graphics.DrawLine(border, 0, y, ClientSize.Width, y);
                graphics.DrawLine(border, 0, reviewStrip.Bottom, ClientSize.Width, reviewStrip.Bottom);
                TextRenderer.DrawText(graphics, "▸ " + UiText.PaneReview, Font,
                    new Rectangle(padding, y, width, 28), theme.MutedInk,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                y = reviewStrip.Bottom + 8;

                // Commit graph skeleton
                TextRenderer.DrawText(graphics, UiText.PaneCommits, heading,
                    new Rectangle(padding, y, width, Font.Height + 6), theme.Ink,
                    TextFormatFlags.Left | TextFormatFlags.VerticalCenter);
                y += Font.Height + 12;
                var actionsHeight = 36;
                var historyHeight = Math.Max(44, ClientSize.Height - footer - padding - actionsHeight - y);
                var history = new Rectangle(padding, y, width, historyHeight);
                graphics.FillRectangle(surface, history);
                graphics.DrawRectangle(border, history);
                DrawMessage(graphics, history, UiText.PaneLoadingHistory);

                var actionTop = history.Bottom + 8;
                if (actionTop + 26 <= ClientSize.Height - footer)
                {
                    var half = Math.Max(20, (width - gap) / 2);
                    graphics.FillRectangle(bar, padding, actionTop, half, 26);
                    graphics.FillRectangle(bar, padding + half + gap, actionTop, width - half - gap, 26);
                }
            }
        }

        private void DrawMessage(Graphics graphics, Rectangle bounds, string text)
        {
            bounds.Inflate(-8, -4);
            TextRenderer.DrawText(graphics, text, Font, bounds, theme.MutedInk,
                TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.WordBreak);
        }
    }
}
