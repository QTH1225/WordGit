using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

namespace WordGit
{
    internal static class WorkspaceIcons
    {
        internal const string Folder = "folder";
        internal const string Other = "file";

        internal static string Kind(string path)
        {
            switch (Path.GetExtension(path).ToLowerInvariant())
            {
                case ".docx": case ".doc": case ".rtf": return "word";
                case ".xlsx": return "sheet";
                case ".pptx": return "slides";
                case ".pdf": return "pdf";
                case ".png": case ".jpg": case ".jpeg": return "image";
                default: return Other;
            }
        }

        internal static ImageList Create()
        {
            var icons = new ImageList { ImageSize = new Size(16, 16), ColorDepth = ColorDepth.Depth32Bit };
            icons.Images.Add(Folder, Draw(Folder, Color.FromArgb(174, 109, 17)));
            icons.Images.Add("word", Draw("word", Color.FromArgb(34, 103, 193)));
            icons.Images.Add("sheet", Draw("sheet", Color.FromArgb(17, 117, 72)));
            icons.Images.Add("slides", Draw("slides", Color.FromArgb(183, 76, 31)));
            icons.Images.Add("pdf", Draw("pdf", Color.FromArgb(188, 49, 57)));
            icons.Images.Add("image", Draw("image", Color.FromArgb(115, 74, 176)));
            icons.Images.Add(Other, Draw(Other, Color.FromArgb(93, 109, 127)));
            return icons;
        }

        private static Bitmap Draw(string kind, Color color)
        {
            var bitmap = new Bitmap(16, 16);
            using (var graphics = Graphics.FromImage(bitmap))
            using (var fill = new SolidBrush(color))
            using (var ink = new Pen(Color.White, 1.2f))
            {
                graphics.SmoothingMode = SmoothingMode.AntiAlias;
                ink.LineJoin = LineJoin.Round;
                if (kind == Folder)
                {
                    graphics.FillPolygon(fill, new[] { new Point(1, 3), new Point(6, 3), new Point(8, 5),
                        new Point(15, 5), new Point(15, 14), new Point(1, 14) });
                    graphics.DrawLine(ink, 2, 7, 14, 7);
                    return bitmap;
                }
                graphics.FillPolygon(fill, new[] { new Point(2, 1), new Point(10, 1), new Point(14, 5),
                    new Point(14, 15), new Point(2, 15) });
                if (kind == "image")
                {
                    graphics.FillEllipse(Brushes.White, 9, 6, 2, 2);
                    graphics.DrawLines(ink, new[] { new Point(4, 12), new Point(7, 8), new Point(11, 12) });
                }
                else if (kind == Other)
                {
                    graphics.DrawLine(ink, 5, 7, 11, 7);
                    graphics.DrawLine(ink, 5, 10, 11, 10);
                    graphics.DrawLine(ink, 5, 12, 9, 12);
                }
                else
                {
                    var letter = kind == "word" ? "W" : kind == "sheet" ? "X" : kind == "slides" ? "P" : "PDF";
                    using (var font = new Font(FontFamily.GenericSansSerif, kind == "pdf" ? 5.3f : 8f, FontStyle.Bold, GraphicsUnit.Pixel))
                    using (var format = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                        graphics.DrawString(letter, font, Brushes.White, new RectangleF(1, 3, 14, 12), format);
                }
            }
            return bitmap;
        }
    }
}
