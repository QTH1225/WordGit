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
