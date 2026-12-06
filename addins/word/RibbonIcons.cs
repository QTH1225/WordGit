using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

namespace WordGit
{
    // Renders the 20 unified WordGit Ribbon icons for Word's getImage callback as 32-bit
    // premultiplied-alpha DIB IPictureDisp objects, matching addins/wps/images/*.svg while
    // scaling crisply to the active monitor DPI and adapting to Office light/dark themes.
    internal static class RibbonIcons
    {
        private static readonly Dictionary<string, object> Cache = new Dictionary<string, object>(StringComparer.Ordinal);
        private static readonly object Gate = new object();
        private static readonly Bitmap BrandLogo = LoadBrandLogo();
        private static Guid IPictureDispGuid = new Guid("7BF80980-BF32-101A-8BBB-00AA00300CAB");

        internal static object PictureForButton(string buttonId, int dpi = 0)
        {
            bool large;
            var icon = RibbonMarkup.IconOf(buttonId, out large);
            return PictureFor(icon, large, PaneTheme.Current().IsDark, dpi);
        }

        internal static object PictureFor(string icon, bool large, bool dark, int dpi = 0)
        {
            var effectiveDpi = dpi > 0 ? dpi : SystemDpi();
            var baseSize = large ? 32 : 16;
            var pixels = Math.Max(baseSize, (int)Math.Round(baseSize * effectiveDpi / 96.0));
            var key = icon + ":" + pixels + ":" + (large ? "L" : "N") + ":" + (dark ? "D" : "L");
            lock (Gate)
            {
                object picture;
                if (!Cache.TryGetValue(key, out picture))
                {
                    using (var bitmap = BitmapFor(icon, pixels, large, dark))
                        picture = ToPictureDisp(bitmap);
                    Cache[key] = picture;
                }
                return picture;
            }
        }

        internal static Bitmap BitmapFor(string icon, int pixels = 32, bool large = true, bool dark = false)
        {
            if (pixels < 16) pixels = 16;
            var bitmap = new Bitmap(pixels, pixels, PixelFormat.Format32bppPArgb);
            using (var graphics = Graphics.FromImage(bitmap))
            {
                graphics.Clear(Color.Transparent);
                graphics.SmoothingMode = SmoothingMode.HighQuality;
                graphics.InterpolationMode = InterpolationMode.HighQualityBicubic;
                graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
                graphics.CompositingQuality = CompositingQuality.HighQuality;

                if (icon == "about")
                {
                    DrawBrandLogo(graphics, pixels);
                    return bitmap;
                }

                graphics.ScaleTransform(pixels / 32f, pixels / 32f);
                var strokeWidth = large ? 2.2f : 2.85f;
                DrawVectorIcon(graphics, icon, strokeWidth, dark);
            }
            return bitmap;
        }

        private static void DrawBrandLogo(Graphics graphics, int pixels)
        {
            if (BrandLogo != null)
            {
                var pad = Math.Max(0f, pixels * 0.03f);
                graphics.DrawImage(BrandLogo, new RectangleF(pad, pad, pixels - pad * 2f, pixels - pad * 2f));
                return;
            }
            // Fallback vector WordGit mark if embedded resource is unavailable.
            graphics.ScaleTransform(pixels / 32f, pixels / 32f);
            using (var cardPath = RoundedRect(8f, 3f, 22f, 26f, 4.5f))
            {
                var previous = graphics.Save();
                graphics.SetClip(cardPath);
                using (var b1 = new SolidBrush(Color.FromArgb(92, 184, 246))) graphics.FillRectangle(b1, 8f, 3f, 22f, 7f);
                using (var b2 = new SolidBrush(Color.FromArgb(47, 132, 220))) graphics.FillRectangle(b2, 8f, 9.5f, 22f, 6.8f);
                using (var b3 = new SolidBrush(Color.FromArgb(31, 99, 186))) graphics.FillRectangle(b3, 8f, 16f, 22f, 6.8f);
                using (var b4 = new SolidBrush(Color.FromArgb(22, 71, 144))) graphics.FillRectangle(b4, 8f, 22.5f, 22f, 7f);
                graphics.Restore(previous);
            }
            using (var pen = RoundPen(Color.White, 2.3f))
            {
                graphics.DrawLine(pen, 19f, 8.5f, 19f, 23.5f);
                graphics.DrawBezier(pen, 19f, 19f, 19f, 16f, 25f, 17f, 25f, 12.5f);
            }
            graphics.FillEllipse(Brushes.White, 16.3f, 5.8f, 5.4f, 5.4f);
            graphics.FillEllipse(Brushes.White, 16.3f, 20.8f, 5.4f, 5.4f);
            graphics.FillEllipse(Brushes.White, 22.5f, 10f, 5f, 5f);
            using (var badge = RoundedRect(2f, 9.5f, 12.5f, 13f, 2.5f))
            using (var fill = new SolidBrush(Color.FromArgb(37, 115, 201)))
                graphics.FillPath(fill, badge);
            using (var wPen = RoundPen(Color.White, 1.5f))
                graphics.DrawLines(wPen, new[]
                {
                    new PointF(4.8f, 13.2f), new PointF(6.4f, 19f), new PointF(8.25f, 14.5f),
                    new PointF(10.1f, 19f), new PointF(11.7f, 13.2f)
                });
        }

        private static void DrawVectorIcon(Graphics graphics, string icon, float width, bool dark)
        {
            var blue = dark ? Color.FromArgb(108, 172, 255) : Color.FromArgb(43, 101, 217);
            var green = dark ? Color.FromArgb(92, 212, 118) : Color.FromArgb(34, 148, 52);
            var amber = dark ? Color.FromArgb(248, 166, 70) : Color.FromArgb(217, 112, 14);
            var red = dark ? Color.FromArgb(246, 112, 108) : Color.FromArgb(209, 52, 47);
            var slate = dark ? Color.FromArgb(196, 204, 214) : Color.FromArgb(88, 96, 108);

            switch (icon)
            {
                case "commit":
                    using (var pen = RoundPen(blue, width))
                    {
                        graphics.DrawEllipse(pen, 11f, 11f, 10f, 10f);
                        graphics.DrawLine(pen, 3f, 16f, 11f, 16f);
                        graphics.DrawLine(pen, 21f, 16f, 29f, 16f);
                    }
                    return;

                case "graph":
                    using (var pen = RoundPen(blue, width))
                    {
                        graphics.DrawLine(pen, 10f, 10f, 10f, 22f);
                        graphics.DrawBezier(pen, 10f, 12f, 10f, 17.5f, 22f, 15.5f, 22f, 19f);
                        graphics.DrawEllipse(pen, 7f, 4f, 6f, 6f);
                        graphics.DrawEllipse(pen, 7f, 22f, 6f, 6f);
                        graphics.DrawEllipse(pen, 19f, 19f, 6f, 6f);
                    }
                    return;

                case "review":
                    using (var pen = RoundPen(amber, width))
                    {
                        graphics.DrawLines(pen, new[] { new PointF(6f, 3f), new PointF(19f, 3f), new PointF(25f, 9f), new PointF(25f, 20f) });
                        graphics.DrawLines(pen, new[] { new PointF(6f, 3f), new PointF(6f, 29f), new PointF(16f, 29f) });
                        graphics.DrawLines(pen, new[] { new PointF(19f, 3f), new PointF(19f, 9f), new PointF(25f, 9f) });
                        graphics.DrawLine(pen, 10f, 13f, 19f, 13f);
                        graphics.DrawLine(pen, 10f, 18f, 16f, 18f);
                        graphics.DrawLines(pen, new[] { new PointF(18.5f, 25.5f), new PointF(21.5f, 28.5f), new PointF(27.5f, 21f) });
                    }
                    return;

                case "compare":
                    using (var pen = RoundPen(amber, width))
                    {
                        graphics.DrawRectangle(pen, 3f, 6f, 11f, 22f);
                        graphics.DrawRectangle(pen, 18f, 6f, 11f, 22f);
                        graphics.DrawLine(pen, 6f, 12f, 11f, 12f);
                        graphics.DrawLine(pen, 6f, 17f, 11f, 17f);
                        graphics.DrawLine(pen, 21f, 12f, 26f, 12f);
                        graphics.DrawLine(pen, 21f, 17f, 26f, 17f);
                        graphics.DrawLine(pen, 21f, 22f, 24f, 22f);
                    }
                    return;

                case "branch-new":
                    using (var pen = RoundPen(green, width))
                    {
                        graphics.DrawLine(pen, 9f, 10f, 9f, 27f);
                        graphics.DrawBezier(pen, 9f, 12f, 9f, 17f, 19f, 15.5f, 19f, 19f);
                        graphics.DrawEllipse(pen, 6f, 4f, 6f, 6f);
                        graphics.DrawEllipse(pen, 16f, 19f, 6f, 6f);
                        graphics.DrawLine(pen, 25f, 5f, 25f, 13f);
                        graphics.DrawLine(pen, 21f, 9f, 29f, 9f);
                    }
                    return;

                case "branch-switch":
                    using (var pen = RoundPen(green, width))
                    {
                        graphics.DrawLines(pen, new[] { new PointF(5f, 11f), new PointF(25f, 11f), new PointF(20f, 6f) });
                        graphics.DrawLines(pen, new[] { new PointF(27f, 21f), new PointF(7f, 21f), new PointF(12f, 26f) });
                    }
                    return;

                case "merge":
                    using (var pen = RoundPen(green, width))
                    {
                        graphics.DrawLine(pen, 10f, 5f, 10f, 22f);
                        graphics.DrawBezier(pen, 22f, 10f, 22f, 18f, 10f, 16.5f, 10f, 22f);
                        graphics.DrawEllipse(pen, 7f, 22f, 6f, 6f);
                        graphics.DrawEllipse(pen, 19f, 4f, 6f, 6f);
                    }
                    return;

                case "branch-delete":
                    using (var pen = RoundPen(red, width))
                    {
                        graphics.DrawLine(pen, 9f, 10f, 9f, 27f);
                        graphics.DrawBezier(pen, 9f, 12f, 9f, 17f, 19f, 15.5f, 19f, 19f);
                        graphics.DrawEllipse(pen, 6f, 4f, 6f, 6f);
                        graphics.DrawEllipse(pen, 16f, 19f, 6f, 6f);
                        graphics.DrawLine(pen, 22f, 6f, 28f, 12f);
                        graphics.DrawLine(pen, 28f, 6f, 22f, 12f);
                    }
                    return;

                case "preview":
                    using (var pen = RoundPen(blue, width))
                    using (var fill = new SolidBrush(blue))
                    {
                        graphics.DrawPolygon(pen, new[]
                        {
                            new PointF(7f, 3f), new PointF(20f, 3f), new PointF(26f, 9f),
                            new PointF(26f, 29f), new PointF(7f, 29f)
                        });
                        graphics.DrawLines(pen, new[] { new PointF(20f, 3f), new PointF(20f, 9f), new PointF(26f, 9f) });
                        graphics.DrawBezier(pen, 11f, 19f, 13.5f, 14.5f, 19.5f, 14.5f, 22f, 19f);
                        graphics.DrawBezier(pen, 11f, 19f, 13.5f, 23.5f, 19.5f, 23.5f, 22f, 19f);
                        graphics.FillEllipse(fill, 14.7f, 17.2f, 3.6f, 3.6f);
                    }
                    return;

                case "export":
                    using (var pen = RoundPen(slate, width))
                    {
                        graphics.DrawPolygon(pen, new[]
                        {
                            new PointF(6f, 3f), new PointF(19f, 3f), new PointF(25f, 9f),
                            new PointF(25f, 29f), new PointF(6f, 29f)
                        });
                        graphics.DrawLines(pen, new[] { new PointF(19f, 3f), new PointF(19f, 9f), new PointF(25f, 9f) });
                        graphics.DrawLine(pen, 15.5f, 13f, 15.5f, 23f);
                        graphics.DrawLines(pen, new[] { new PointF(11.5f, 19f), new PointF(15.5f, 23f), new PointF(19.5f, 19f) });
                    }
                    return;

                case "restore":
                    using (var pen = RoundPen(slate, width))
                    {
                        graphics.DrawArc(pen, 5f, 5f, 22f, 22f, -140f, 305f);
                        graphics.DrawLines(pen, new[] { new PointF(5f, 5f), new PointF(5f, 11.5f), new PointF(11.5f, 11.5f) });
                        graphics.DrawLines(pen, new[] { new PointF(16f, 10.5f), new PointF(16f, 17f), new PointF(20.5f, 20f) });
                    }
                    return;

                case "workspace":
                    using (var pen = RoundPen(blue, width))
                    using (var frame = RoundedRect(4f, 5f, 24f, 22f, 2.5f))
                    {
                        graphics.DrawPath(pen, frame);
                        graphics.DrawLine(pen, 13f, 5f, 13f, 27f);
                        graphics.DrawLine(pen, 7.5f, 11f, 10f, 11f);
                        graphics.DrawLine(pen, 7.5f, 16f, 10f, 16f);
                        graphics.DrawLine(pen, 7.5f, 21f, 10f, 21f);
                    }
                    return;

                case "project":
                    using (var pen = RoundPen(blue, width))
                    using (var folder = FolderPath())
                    {
                        graphics.DrawPath(pen, folder);
                        graphics.DrawLine(pen, 11f, 16f, 21f, 16f);
                        graphics.DrawLine(pen, 11f, 21f, 17f, 21f);
                    }
                    return;

                case "pull":
                    using (var pen = RoundPen(blue, width))
                    {
                        graphics.DrawLine(pen, 16f, 4f, 16f, 22f);
                        graphics.DrawLines(pen, new[] { new PointF(9f, 15f), new PointF(16f, 22f), new PointF(23f, 15f) });
                        graphics.DrawLine(pen, 6f, 28f, 26f, 28f);
                    }
                    return;

                case "push":
                    using (var pen = RoundPen(blue, width))
                    {
                        graphics.DrawLine(pen, 16f, 28f, 16f, 10f);
                        graphics.DrawLines(pen, new[] { new PointF(9f, 17f), new PointF(16f, 10f), new PointF(23f, 17f) });
                        graphics.DrawLine(pen, 6f, 4f, 26f, 4f);
                    }
                    return;

                case "fetch":
                    using (var pen = RoundPen(blue, width))
                    {
                        graphics.DrawArc(pen, 5f, 5f, 22f, 22f, 0f, 315f);
                        graphics.DrawLines(pen, new[] { new PointF(27f, 5f), new PointF(27f, 11.5f), new PointF(20.5f, 11.5f) });
                    }
                    return;

                case "link":
                    using (var pen = RoundPen(blue, width))
                    using (var hook = ChainHookPath())
                    {
                        var state = graphics.Save();
                        graphics.TranslateTransform(16f, 16f);
                        graphics.RotateTransform(-45f);
                        graphics.DrawPath(pen, hook);
                        graphics.RotateTransform(180f);
                        graphics.DrawPath(pen, hook);
                        graphics.Restore(state);
                    }
                    return;

                case "clone":
                    using (var pen = RoundPen(blue, width))
                    using (var cloud = new GraphicsPath())
                    {
                        cloud.AddArc(4f, 10f, 10f, 10f, 95f, 165f);
                        cloud.AddArc(9f, 4f, 14f, 14f, 190f, 160f);
                        cloud.AddArc(18f, 10f, 10f, 10f, 275f, 165f);
                        graphics.DrawPath(pen, cloud);
                        graphics.DrawLine(pen, 16f, 14f, 16f, 28f);
                        graphics.DrawLines(pen, new[] { new PointF(12f, 24f), new PointF(16f, 28f), new PointF(20f, 24f) });
                    }
                    return;

                case "settings":
                    using (var pen = RoundPen(slate, width))
                    {
                        // A gear: eight teeth around a hub (outer and inner radius alternate in pairs).
                        var points = new PointF[32];
                        for (var i = 0; i < points.Length; i++)
                        {
                            var angle = (i * 11.25 - 5.625) * Math.PI / 180;
                            var radius = (i % 4) < 2 ? 12.5f : 9.5f;
                            points[i] = new PointF(16f + radius * (float)Math.Cos(angle), 16f + radius * (float)Math.Sin(angle));
                        }
                        graphics.DrawPolygon(pen, points);
                        graphics.DrawEllipse(pen, 12f, 12f, 8f, 8f);
                    }
                    return;

                default:
                    throw new ArgumentException("Unknown ribbon icon: " + icon);
            }
        }

        private static Pen RoundPen(Color color, float width)
        {
            return new Pen(color, width)
            {
                StartCap = LineCap.Round,
                EndCap = LineCap.Round,
                LineJoin = LineJoin.Round
            };
        }

        private static GraphicsPath RoundedRect(float x, float y, float width, float height, float radius)
        {
            var d = radius * 2f;
            var path = new GraphicsPath();
            path.AddArc(x, y, d, d, 180f, 90f);
            path.AddArc(x + width - d, y, d, d, 270f, 90f);
            path.AddArc(x + width - d, y + height - d, d, d, 0f, 90f);
            path.AddArc(x, y + height - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        private static GraphicsPath ChainHookPath()
        {
            var path = new GraphicsPath();
            path.AddLine(1.5f, -5.2f, 6.2f, -5.2f);
            path.AddArc(1f, -5.2f, 10.4f, 10.4f, -90f, 180f);
            path.AddLine(6.2f, 5.2f, -1.8f, 5.2f);
            path.AddArc(-7f, -5.2f, 10.4f, 10.4f, 90f, 85f);
            return path;
        }

        private static GraphicsPath FolderPath()
        {
            var path = new GraphicsPath();
            path.AddArc(4f, 7f, 4f, 4f, 180f, 90f);
            path.AddLine(6f, 7f, 12f, 7f);
            path.AddLine(12f, 7f, 15f, 10f);
            path.AddLine(15f, 10f, 26f, 10f);
            path.AddArc(24f, 10f, 4f, 4f, 270f, 90f);
            path.AddLine(28f, 12f, 28f, 23f);
            path.AddArc(24f, 21f, 4f, 4f, 0f, 90f);
            path.AddLine(26f, 25f, 6f, 25f);
            path.AddArc(4f, 21f, 4f, 4f, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        // Extracts the highest-resolution 32-bit transparent PNG frame from WordGit.AppIcon.ico.
        private static Bitmap LoadBrandLogo()
        {
            try
            {
                using (var stream = typeof(RibbonIcons).Assembly.GetManifestResourceStream("WordGit.AppIcon.ico"))
                {
                    if (stream == null) return null;
                    byte[] bytes;
                    using (var memory = new MemoryStream())
                    {
                        stream.CopyTo(memory);
                        bytes = memory.ToArray();
                    }
                    if (bytes.Length > 22 && bytes[0] == 0 && bytes[1] == 0 && bytes[2] == 1 && bytes[3] == 0)
                    {
                        int count = bytes[4] | (bytes[5] << 8);
                        int bestOffset = -1;
                        int bestLength = 0;
                        int bestDim = 0;
                        for (var i = 0; i < count; i++)
                        {
                            var entry = 6 + i * 16;
                            if (entry + 16 > bytes.Length) break;
                            var width = bytes[entry] == 0 ? 256 : (int)bytes[entry];
                            var length = BitConverter.ToInt32(bytes, entry + 8);
                            var offset = BitConverter.ToInt32(bytes, entry + 12);
                            if (offset >= 0 && length > 8 && offset + length <= bytes.Length &&
                                bytes[offset] == 0x89 && bytes[offset + 1] == 0x50 &&
                                bytes[offset + 2] == 0x4E && bytes[offset + 3] == 0x47 &&
                                width >= bestDim)
                            {
                                bestDim = width;
                                bestOffset = offset;
                                bestLength = length;
                            }
                        }
                        if (bestOffset >= 0)
                        {
                            using (var pngStream = new MemoryStream(bytes, bestOffset, bestLength, false))
                            using (var decoded = new Bitmap(pngStream))
                                return new Bitmap(decoded);
                        }
                    }
                    using (var iconStream = new MemoryStream(bytes, false))
                    using (var icon = new Icon(iconStream, new Size(64, 64)))
                        return icon.ToBitmap();
                }
            }
            catch
            {
                return null;
            }
        }

        private static int SystemDpi()
        {
            var dc = GetDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return 96;
            try
            {
                var dpi = GetDeviceCaps(dc, 88); // LOGPIXELSX
                return dpi >= 96 ? dpi : 96;
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, dc);
            }
        }

        // Converts a 32-bpp premultiplied ARGB Bitmap into an OLE IPictureDisp backed by a
        // top-down 32-bpp CreateDIBSection HBITMAP so Office preserves full alpha transparency.
        private static object ToPictureDisp(Bitmap bitmap)
        {
            var width = bitmap.Width;
            var height = bitmap.Height;
            var header = new BitmapInfoHeader
            {
                biSize = 40,
                biWidth = width,
                biHeight = -height,
                biPlanes = 1,
                biBitCount = 32,
                biCompression = 0
            };
            IntPtr bits;
            var hBitmap = CreateDIBSection(IntPtr.Zero, ref header, 0, out bits, IntPtr.Zero, 0);
            if (hBitmap == IntPtr.Zero || bits == IntPtr.Zero)
                throw new InvalidOperationException("Failed to create 32-bit Ribbon icon DIB section.");

            try
            {
                var rect = new Rectangle(0, 0, width, height);
                var data = bitmap.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format32bppPArgb);
                try
                {
                    var rowBytes = width * 4;
                    var buffer = new byte[rowBytes];
                    for (var y = 0; y < height; y++)
                    {
                        Marshal.Copy(IntPtr.Add(data.Scan0, y * data.Stride), buffer, 0, rowBytes);
                        Marshal.Copy(buffer, 0, IntPtr.Add(bits, y * rowBytes), rowBytes);
                    }
                }
                finally
                {
                    bitmap.UnlockBits(data);
                }

                var desc = new PictDescBitmap
                {
                    cbSizeOfStruct = IntPtr.Size == 8 ? 24 : 20,
                    picType = 1, // PICTYPE_BITMAP
                    hbitmap = hBitmap,
                    hpal = IntPtr.Zero
                };
                object picture;
                var hr = OleCreatePictureIndirect(ref desc, ref IPictureDispGuid, true, out picture);
                if (hr < 0) Marshal.ThrowExceptionForHR(hr);
                hBitmap = IntPtr.Zero; // Owned by IPictureDisp now.
                return picture;
            }
            finally
            {
                if (hBitmap != IntPtr.Zero) DeleteObject(hBitmap);
            }
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct BitmapInfoHeader
        {
            internal int biSize;
            internal int biWidth;
            internal int biHeight;
            internal short biPlanes;
            internal short biBitCount;
            internal int biCompression;
            internal int biSizeImage;
            internal int biXPelsPerMeter;
            internal int biYPelsPerMeter;
            internal int biClrUsed;
            internal int biClrImportant;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct PictDescBitmap
        {
            internal int cbSizeOfStruct;
            internal int picType;
            internal IntPtr hbitmap;
            internal IntPtr hpal;
            internal int padding;
        }

        [DllImport("gdi32.dll", SetLastError = true)]
        private static extern IntPtr CreateDIBSection(IntPtr hdc, ref BitmapInfoHeader pbmi, uint iUsage,
            out IntPtr ppvBits, IntPtr hSection, uint dwOffset);

        [DllImport("gdi32.dll")]
        private static extern bool DeleteObject(IntPtr hObject);

        [DllImport("gdi32.dll")]
        private static extern int GetDeviceCaps(IntPtr hdc, int nIndex);

        [DllImport("user32.dll")]
        private static extern IntPtr GetDC(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern int ReleaseDC(IntPtr hWnd, IntPtr hDC);

        [DllImport("oleaut32.dll")]
        private static extern int OleCreatePictureIndirect(ref PictDescBitmap pictDesc, ref Guid iid,
            [MarshalAs(UnmanagedType.Bool)] bool fOwn, [MarshalAs(UnmanagedType.Interface)] out object ppvObj);
    }
}
