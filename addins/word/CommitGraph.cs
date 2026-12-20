using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;

namespace WordGit
{
    // One row of the commit graph lane layout. The kernel computes the layout
    // (crates/wordgit-core/src/graph.rs) and returns it next to the history; the add-in only paints it.
    internal sealed class GraphRow
    {
        public int Node, NodeColor, Columns;
        public bool IsHead;
        public readonly List<GraphEdge> Edges = new List<GraphEdge>();

        // A lone node, used when the kernel sent fewer rows than revisions.
        internal static GraphRow Single(bool isHead)
        {
            return new GraphRow { Columns = 1, IsHead = isHead };
        }

        // The kernel serializes the layout in snake_case.
        internal static GraphRow From(Dictionary<string, object> value)
        {
            if (value == null) return null;
            var row = new GraphRow
            {
                Node = Json.Int(value, "node"),
                NodeColor = Json.Int(value, "node_color"),
                Columns = System.Math.Max(1, Json.Int(value, "columns")),
                IsHead = Json.Bool(value, "is_head"),
            };
            foreach (var item in Json.Array(value, "edges"))
            {
                var edge = item as Dictionary<string, object>;
                if (edge == null) continue;
                row.Edges.Add(new GraphEdge(Json.Int(edge, "from"), Json.Int(edge, "to"), Json.Int(edge, "color"),
                    Json.Int(edge, "start"), Json.Int(edge, "end")));
            }
            return row;
        }

        internal static List<GraphRow> List(Dictionary<string, object> value, string key)
        {
            var items = Json.Array(value, key);
            var result = new List<GraphRow>(items.Length);
            foreach (var item in items)
            {
                var row = From(item as Dictionary<string, object>);
                if (row != null) result.Add(row);
            }
            return result;
        }
    }

    internal sealed class GraphEdge
    {
        // Lanes are columns; Start and End are vertical anchors in half-row units: 0 top, 1 node, 2 bottom.
        public readonly int From, To, Color, Start, End;
        public GraphEdge(int from, int to, int color, int start, int end)
        { From = from; To = to; Color = color; Start = start; End = end; }
    }

    internal static class CommitGraph
    {
        private static readonly Color[] LaneColors = { Color.RoyalBlue, Color.SeaGreen, Color.DarkOrange, Color.MediumVioletRed, Color.DarkCyan, Color.DarkViolet };
        private static readonly Color[] DarkLaneColors =
        {
            Color.FromArgb(91, 155, 248),
            Color.FromArgb(90, 196, 132),
            Color.FromArgb(245, 166, 66),
            Color.FromArgb(232, 107, 168),
            Color.FromArgb(78, 205, 196),
            Color.FromArgb(185, 142, 255)
        };

        private static Color ColorFor(int index, bool selected, bool dark)
        {
            // High contrast themes replace the palette with system colours; the lane position
            // still tells branches apart.
            if (SystemInformation.HighContrast) return selected ? SystemColors.HighlightText : SystemColors.WindowText;
            if (selected) return Color.White;
            var palette = dark ? DarkLaneColors : LaneColors;
            return palette[index % palette.Length];
        }

        public static void Paint(DataGridViewCellPaintingEventArgs args, GraphRow row, float laneSpacing, bool dark = false)
        {
            args.PaintBackground(args.ClipBounds, true);
            var area = args.CellBounds;
            var scale = args.Graphics.DpiX / 96f;
            var step = laneSpacing * scale;
            var origin = area.Left + 13f * scale;
            var mid = area.Top + area.Height / 2f;
            var selected = (args.State & DataGridViewElementStates.Selected) != 0;
            var saved = args.Graphics.Save();
            try
            {
                args.Graphics.SetClip(Rectangle.Intersect(area, args.ClipBounds), CombineMode.Intersect);
                args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                foreach (var edge in row.Edges)
                {
                    var startX = origin + edge.From * step;
                    var endX = origin + edge.To * step;
                    var startY = area.Top + edge.Start * area.Height / 2f;
                    var endY = area.Top + edge.End * area.Height / 2f;
                    var bend = (endY - startY) / 2f;
                    using (var pen = new Pen(ColorFor(edge.Color, selected, dark), 2f * scale))
                        args.Graphics.DrawBezier(pen, startX, startY, startX, startY + bend, endX, endY - bend, endX, endY);
                }
                var center = origin + row.Node * step;
                var radius = 4f * scale;
                var color = ColorFor(row.NodeColor, selected, dark);
                if (row.IsHead)
                    using (var pen = new Pen(color, 1.4f * scale))
                        args.Graphics.DrawEllipse(pen, center - radius * 1.7f, mid - radius * 1.7f, radius * 3.4f, radius * 3.4f);
                using (var fill = new SolidBrush(color))
                    args.Graphics.FillEllipse(fill, center - radius, mid - radius, radius * 2, radius * 2);
            }
            finally { args.Graphics.Restore(saved); }
            args.Handled = true;
        }
    }
}
