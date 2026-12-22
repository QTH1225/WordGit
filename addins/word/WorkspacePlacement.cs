using System;
using System.Drawing;
using System.Runtime.InteropServices;

namespace WordGit
{
    internal sealed class WorkspacePlacement
    {
        private const int Hidden = 0;
        private const int Normal = 1;
        private const int Maximized = 3;
        private const int ShowWithoutActivation = 4;
        private const int KeepZOrderAndFocus = 0x0014;
        private WindowPlacement placement;
        private Rectangle bounds;

        internal static WorkspacePlacement Capture(int handle)
        {
            if (handle == 0) return null;
            var source = new IntPtr(handle);
            var placement = WindowPlacement.Empty();
            Rectangle bounds;
            if (!GetWindowPlacement(source, ref placement) ||
                (placement.ShowCommand != Normal && placement.ShowCommand != Maximized) ||
                !GetWindowRect(source, out bounds)) return null;
            return new WorkspacePlacement { placement = placement, bounds = bounds };
        }

        internal Rectangle ScreenBounds
        {
            get { return Rectangle.FromLTRB(bounds.X, bounds.Y, bounds.Width, bounds.Height); }
        }

        internal void Apply(int handle, bool visible)
        {
            var destination = new IntPtr(handle);
            var current = WindowPlacement.Empty();
            Rectangle now;
            if (!GetWindowPlacement(destination, ref current) || !GetWindowRect(destination, out now)) return;
            var currentlyVisible = IsWindowVisible(destination);
            if (currentlyVisible == visible && current.ShowCommand == placement.ShowCommand && now == bounds) return;

            var next = placement;
            next.Flags = 0;
            if (!visible)
            {
                next.ShowCommand = Hidden;
                SetWindowPlacement(destination, ref next);
                return;
            }
            if (placement.ShowCommand == Maximized && current.ShowCommand == Maximized && now != bounds)
            {
                // Windows picks a monitor when maximizing. Move the restored rectangle first.
                next.ShowCommand = ShowWithoutActivation;
                SetWindowPlacement(destination, ref next);
            }
            next.ShowCommand = placement.ShowCommand == Maximized ? Maximized : ShowWithoutActivation;
            SetWindowPlacement(destination, ref next);
            if (placement.ShowCommand == Normal)
            {
                // Match the actual bounds, including a window snapped by Windows.
                SetWindowPos(destination, IntPtr.Zero, bounds.X, bounds.Y,
                    bounds.Width - bounds.X, bounds.Height - bounds.Y, KeepZOrderAndFocus);
            }
        }

        internal static void SetBounds(int handle, Rectangle area)
        {
            if (handle == 0 || area.Width <= 0 || area.Height <= 0) return;
            var destination = new IntPtr(handle);
            var current = WindowPlacement.Empty();
            if (!GetWindowPlacement(destination, ref current)) return;
            current.Flags = 0;
            current.ShowCommand = ShowWithoutActivation;
            current.RestoredBounds = Rectangle.FromLTRB(area.Left, area.Top, area.Right, area.Bottom);
            SetWindowPlacement(destination, ref current);
            SetWindowPos(destination, IntPtr.Zero, area.X, area.Y, area.Width, area.Height, KeepZOrderAndFocus);
        }

        internal static void CascadeFrom(int sourceHandle, int targetHandle, Rectangle workArea)
        {
            if (targetHandle == 0 || workArea.Width <= 0 || workArea.Height <= 0) return;
            var srcRect = Rectangle.Empty;
            if (sourceHandle != 0)
            {
                Rectangle raw;
                if (GetWindowRect(new IntPtr(sourceHandle), out raw))
                    srcRect = Rectangle.FromLTRB(raw.X, raw.Y, raw.Width, raw.Height);
            }
            var width = srcRect.Width > 0 ? Math.Min(srcRect.Width, Math.Max(480, workArea.Width - 72)) : Math.Max(640, workArea.Width * 3 / 4);
            var height = srcRect.Height > 0 ? Math.Min(srcRect.Height, Math.Max(360, workArea.Height - 72)) : Math.Max(480, workArea.Height * 4 / 5);
            var x = srcRect.Width > 0 ? srcRect.Left + 36 : workArea.Left + 36;
            var y = srcRect.Height > 0 ? srcRect.Top + 36 : workArea.Top + 36;
            if (x + width > workArea.Right) x = Math.Max(workArea.Left, workArea.Right - width);
            if (y + height > workArea.Bottom) y = Math.Max(workArea.Top, workArea.Bottom - height);
            SetBounds(targetHandle, new Rectangle(x, y, width, height));
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct WindowPlacement
        {
            public int Size, Flags, ShowCommand;
            public Point MinimizedPosition, MaximizedPosition;
            public Rectangle RestoredBounds;

            public static WindowPlacement Empty()
            {
                return new WindowPlacement { Size = Marshal.SizeOf(typeof(WindowPlacement)) };
            }
        }

        // The RECT returned by Win32 occupies the same fields as Rectangle. Its last two
        // fields are right and bottom edges, so subtract the origin when passing a size.
        [DllImport("user32.dll")]
        private static extern bool IsWindowVisible(IntPtr handle);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr handle, out Rectangle bounds);

        [DllImport("user32.dll")]
        private static extern bool GetWindowPlacement(IntPtr handle, ref WindowPlacement placement);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPlacement(IntPtr handle, ref WindowPlacement placement);

        [DllImport("user32.dll")]
        private static extern bool SetWindowPos(IntPtr handle, IntPtr sibling, int x, int y, int width, int height, int flags);
    }
}
