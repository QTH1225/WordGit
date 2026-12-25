using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace WordGit
{
    // Locates and selects the paragraph, inline edit, or comment represented by a DiffBlock inside
    // an open Microsoft Word document. Pure text helpers stay static for headless verification in UiSmoke.
    internal static class DiffNavigation
    {
        private const int MaxProbeLength = 80;
        private const int MaxFindHits = 24;
        private const int MaxSelectionLength = 160;
        private const int ParagraphWindowRadius = 120;
        private const int FullScanParagraphLimit = 400;
        private const int WdActiveEndPageNumber = 3;
        private const int WdInlineShapePicture = 3;
        private const int WdInlineShapeLinkedPicture = 4;
        private const int WdInlineShapeChart = 12;
        private const int MsoLinkedPicture = 11;
        private const int MsoPicture = 13;
        private const int MsoChart = 3;
        private const int MsoGroup = 6;
        private const int MaxGroupDepth = 3;
        private const int MaxEnrichScanCount = 300;

        internal sealed class ObjectAnchorItem
        {
            internal int Start;
            internal object Target;
            internal object AnchorSource;
            internal bool IsInline;
        }

        internal static bool CanJump(DiffBlock block)
        {
            if (block == null) return false;
            return !String.Equals(block.Kind, "note", StringComparison.Ordinal) ||
                !String.IsNullOrEmpty(block.TargetType);
        }

        internal static ObjectAnchorItem PickObjectByStart(IList<ObjectAnchorItem> items, int targetIndex)
        {
            if (items == null || items.Count == 0 || targetIndex <= 0) return null;
            var sorted = SortObjectAnchors(items);
            if (targetIndex > sorted.Count) return null;
            return sorted[targetIndex - 1];
        }

        private static List<ObjectAnchorItem> SortObjectAnchors(IList<ObjectAnchorItem> items)
        {
            var indexed = new List<KeyValuePair<int, ObjectAnchorItem>>(items == null ? 0 : items.Count);
            if (items != null)
            {
                for (var i = 0; i < items.Count; i++)
                {
                    if (items[i] != null) indexed.Add(new KeyValuePair<int, ObjectAnchorItem>(i, items[i]));
                }
            }
            indexed.Sort((a, b) =>
            {
                var cmp = a.Value.Start.CompareTo(b.Value.Start);
                if (cmp != 0) return cmp;
                if (a.Value.IsInline != b.Value.IsInline) return a.Value.IsInline ? -1 : 1;
                return a.Key.CompareTo(b.Key);
            });
            var result = new List<ObjectAnchorItem>(indexed.Count);
            for (var i = 0; i < indexed.Count; i++) result.Add(indexed[i].Value);
            return result;
        }

        private static bool IsTrueComFlag(object value)
        {
            if (value == null) return false;
            if (value is bool) return (bool)value;
            try { return Convert.ToInt32(value, System.Globalization.CultureInfo.InvariantCulture) != 0; }
            catch { return false; }
        }

        private static int TryReadPageNumber(dynamic range)
        {
            if (range == null) return 0;
            try
            {
                var page = Convert.ToInt32(range.Information(WdActiveEndPageNumber), System.Globalization.CultureInfo.InvariantCulture);
                return page > 0 ? page : 0;
            }
            catch (COMException) { return 0; }
            catch (InvalidComObjectException) { return 0; }
            catch (FormatException) { return 0; }
            catch (InvalidCastException) { return 0; }
        }

        private static bool MatchesShapeTarget(dynamic shape, string targetType, bool isInline)
        {
            if (shape == null) return false;
            var type = 0;
            try { type = Convert.ToInt32(shape.Type, System.Globalization.CultureInfo.InvariantCulture); }
            catch (COMException) { return false; }
            catch (InvalidComObjectException) { return false; }
            if (String.Equals(targetType, "image", StringComparison.Ordinal))
            {
                return isInline
                    ? (type == WdInlineShapePicture || type == WdInlineShapeLinkedPicture)
                    : (type == MsoPicture || type == MsoLinkedPicture);
            }
            if (String.Equals(targetType, "chart", StringComparison.Ordinal))
            {
                var hasChart = false;
                try { hasChart = IsTrueComFlag(shape.HasChart); }
                catch (COMException) { }
                catch (InvalidComObjectException) { }
                catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { }
                return hasChart || (isInline ? type == WdInlineShapeChart : type == MsoChart);
            }
            return false;
        }

        private static bool HasShapeText(dynamic shape)
        {
            if (shape == null) return false;
            object textFrameObj = null;
            try
            {
                textFrameObj = (object)shape.TextFrame;
                if (textFrameObj == null) return false;
                return IsTrueComFlag(((dynamic)textFrameObj).HasText);
            }
            catch (COMException) { return false; }
            catch (InvalidComObjectException) { return false; }
            catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return false; }
            finally { WordDocuments.Release(textFrameObj); }
        }

        private static void CollectInlineShapesFromRange(dynamic containerRange, string targetType, int scanLimit,
            int? overrideStart, object anchorSource, List<ObjectAnchorItem> items)
        {
            if (containerRange == null) return;
            object inlineObj = null;
            try
            {
                inlineObj = (object)containerRange.InlineShapes;
                if (inlineObj == null) return;
                dynamic inlineShapes = inlineObj;
                var count = Math.Min(scanLimit, (int)inlineShapes.Count);
                for (var i = 1; i <= count; i++)
                {
                    object shapeObj = null;
                    object rangeObj = null;
                    var kept = false;
                    try
                    {
                        shapeObj = (object)inlineShapes[i];
                        if (MatchesShapeTarget((dynamic)shapeObj, targetType, true))
                        {
                            var start = overrideStart.HasValue ? overrideStart.Value : 0;
                            if (!overrideStart.HasValue)
                            {
                                rangeObj = (object)((dynamic)shapeObj).Range;
                                start = rangeObj == null ? 0 : (int)((dynamic)rangeObj).Start;
                            }
                            items.Add(new ObjectAnchorItem
                            {
                                Start = start,
                                Target = shapeObj,
                                AnchorSource = anchorSource,
                                IsInline = true
                            });
                            kept = true;
                        }
                    }
                    catch (COMException) { }
                    catch (InvalidComObjectException) { }
                    finally
                    {
                        WordDocuments.Release(rangeObj);
                        if (!kept) WordDocuments.Release(shapeObj);
                    }
                }
            }
            catch (COMException) { }
            catch (InvalidComObjectException) { }
            finally { WordDocuments.Release(inlineObj); }
        }

        private static void CollectFloatingShapes(dynamic shapes, string targetType, int scanLimit,
            int depth, int? overrideStart, object outerAnchorSource, List<ObjectAnchorItem> items, ref int visited)
        {
            if (shapes == null || depth > MaxGroupDepth || visited >= scanLimit) return;
            var count = 0;
            try { count = (int)shapes.Count; }
            catch (COMException) { return; }
            catch (InvalidComObjectException) { return; }

            for (var i = 1; i <= count && visited < scanLimit; i++)
            {
                visited++;
                object shapeObj = null;
                object anchorObj = null;
                object groupItemsObj = null;
                object textFrameObj = null;
                object textRangeObj = null;
                var kept = false;
                var beforeCount = items.Count;
                try
                {
                    shapeObj = (object)shapes[i];
                    if (shapeObj == null) continue;
                    dynamic shape = shapeObj;
                    var start = overrideStart.HasValue ? overrideStart.Value : 0;
                    if (!overrideStart.HasValue)
                    {
                        try
                        {
                            anchorObj = (object)shape.Anchor;
                            start = anchorObj == null ? 0 : (int)((dynamic)anchorObj).Start;
                        }
                        catch (COMException) { }
                        catch (InvalidComObjectException) { }
                    }
                    var anchorSource = outerAnchorSource ?? shapeObj;
                    var type = 0;
                    try { type = Convert.ToInt32(shape.Type, System.Globalization.CultureInfo.InvariantCulture); }
                    catch (COMException) { }
                    catch (InvalidComObjectException) { }

                    if (type == MsoGroup && depth < MaxGroupDepth)
                    {
                        try
                        {
                            groupItemsObj = (object)shape.GroupItems;
                            CollectFloatingShapes((dynamic)groupItemsObj, targetType, scanLimit,
                                depth + 1, start, anchorSource, items, ref visited);
                        }
                        catch (COMException) { }
                        catch (InvalidComObjectException) { }
                    }
                    else
                    {
                        if (MatchesShapeTarget(shape, targetType, false))
                        {
                            items.Add(new ObjectAnchorItem
                            {
                                Start = start,
                                Target = shapeObj,
                                AnchorSource = anchorSource,
                                IsInline = false
                            });
                            kept = true;
                        }
                        if (HasShapeText(shape))
                        {
                            try
                            {
                                textFrameObj = (object)shape.TextFrame;
                                textRangeObj = textFrameObj == null ? null : (object)((dynamic)textFrameObj).TextRange;
                                CollectInlineShapesFromRange((dynamic)textRangeObj, targetType, scanLimit,
                                    start, anchorSource, items);
                            }
                            catch (COMException) { }
                            catch (InvalidComObjectException) { }
                        }
                    }
                    if (items.Count > beforeCount) kept = true;
                }
                catch (COMException) { }
                catch (InvalidComObjectException) { }
                finally
                {
                    WordDocuments.Release(textRangeObj);
                    WordDocuments.Release(textFrameObj);
                    WordDocuments.Release(groupItemsObj);
                    WordDocuments.Release(anchorObj);
                    if (!kept) WordDocuments.Release(shapeObj);
                }
            }
        }

        private static List<ObjectAnchorItem> CollectShapeAnchors(dynamic doc, string targetType, int scanLimit)
        {
            var items = new List<ObjectAnchorItem>();
            CollectInlineShapesFromRange(doc, targetType, scanLimit, null, null, items);

            object shapesObj = null;
            try
            {
                shapesObj = (object)doc.Shapes;
                var visited = 0;
                if (shapesObj != null)
                    CollectFloatingShapes((dynamic)shapesObj, targetType, scanLimit, 0, null, null, items, ref visited);
            }
            catch (COMException) { }
            catch (InvalidComObjectException) { }
            finally { WordDocuments.Release(shapesObj); }

            return SortObjectAnchors(items);
        }

        private static void ReleaseAnchors(List<ObjectAnchorItem> items, object keepTarget, object keepAnchor)
        {
            if (items == null) return;
            var released = new List<object>();
            for (var i = 0; i < items.Count; i++)
            {
                var item = items[i];
                if (item == null) continue;
                var candidates = new[] { item.Target, item.AnchorSource };
                for (var c = 0; c < candidates.Length; c++)
                {
                    var obj = candidates[c];
                    if (obj == null || ReferenceEquals(obj, keepTarget) || ReferenceEquals(obj, keepAnchor))
                        continue;
                    var seen = false;
                    for (var r = 0; r < released.Count; r++)
                    {
                        if (ReferenceEquals(released[r], obj)) { seen = true; break; }
                    }
                    if (seen) continue;
                    released.Add(obj);
                    WordDocuments.Release(obj);
                }
            }
        }

        internal static void EnrichBlockPages(WordDocuments word, dynamic doc, DiffBlock[] blocks)
        {
            if (doc == null || blocks == null || blocks.Length == 0) return;
            var needTables = false;
            var needImages = false;
            var needCharts = false;
            for (var i = 0; i < blocks.Length; i++)
            {
                var b = blocks[i];
                if (b == null || String.IsNullOrEmpty(b.TargetType) || !b.TargetIndex.HasValue || b.TargetIndex.Value <= 0)
                    continue;
                if (String.Equals(b.TargetType, "table", StringComparison.Ordinal)) needTables = true;
                else if (String.Equals(b.TargetType, "image", StringComparison.Ordinal)) needImages = true;
                else if (String.Equals(b.TargetType, "chart", StringComparison.Ordinal)) needCharts = true;
            }
            if (!needTables && !needImages && !needCharts) return;

            object tablesObj = null;
            List<ObjectAnchorItem> images = null;
            List<ObjectAnchorItem> charts = null;
            try
            {
                var tableCount = 0;
                if (needTables)
                {
                    try
                    {
                        tablesObj = (object)doc.Tables;
                        if (tablesObj != null) tableCount = (int)((dynamic)tablesObj).Count;
                    }
                    catch (COMException) { tableCount = 0; }
                    catch (InvalidComObjectException) { tableCount = 0; }
                }
                if (needImages) images = CollectShapeAnchors(doc, "image", MaxEnrichScanCount);
                if (needCharts) charts = CollectShapeAnchors(doc, "chart", MaxEnrichScanCount);

                for (var i = 0; i < blocks.Length; i++)
                {
                    var b = blocks[i];
                    if (b == null || String.IsNullOrEmpty(b.TargetType) || !b.TargetIndex.HasValue || b.TargetIndex.Value <= 0)
                        continue;
                    var idx = b.TargetIndex.Value;
                    var page = 0;
                    if (String.Equals(b.TargetType, "table", StringComparison.Ordinal))
                    {
                        if (tablesObj != null && idx <= tableCount && idx <= MaxEnrichScanCount)
                        {
                            object tbl = null, rng = null;
                            try
                            {
                                tbl = (object)((dynamic)tablesObj)[idx];
                                rng = tbl == null ? null : (object)((dynamic)tbl).Range;
                                page = TryReadPageNumber((dynamic)rng);
                            }
                            catch (COMException) { }
                            catch (InvalidComObjectException) { }
                            finally
                            {
                                WordDocuments.Release(rng);
                                WordDocuments.Release(tbl);
                            }
                        }
                    }
                    else if (String.Equals(b.TargetType, "image", StringComparison.Ordinal) && images != null && idx <= images.Count)
                    {
                        page = ReadAnchorItemPage(images[idx - 1]);
                    }
                    else if (String.Equals(b.TargetType, "chart", StringComparison.Ordinal) && charts != null && idx <= charts.Count)
                    {
                        page = ReadAnchorItemPage(charts[idx - 1]);
                    }
                    if (page > 0) b.Page = page;
                }
            }
            finally
            {
                ReleaseAnchors(images, null, null);
                ReleaseAnchors(charts, null, null);
                WordDocuments.Release(tablesObj);
            }
        }

        private static int ReadAnchorItemPage(ObjectAnchorItem item)
        {
            if (item == null || item.Target == null) return 0;
            object rng = null;
            try
            {
                if (item.IsInline)
                {
                    if (item.AnchorSource != null)
                        rng = (object)((dynamic)item.AnchorSource).Anchor;
                    else
                        rng = (object)((dynamic)item.Target).Range;
                }
                else
                {
                    rng = (object)((dynamic)(item.AnchorSource ?? item.Target)).Anchor;
                }
                return TryReadPageNumber((dynamic)rng);
            }
            catch (COMException) { return 0; }
            catch (InvalidComObjectException) { return 0; }
            finally { WordDocuments.Release(rng); }
        }

        private static bool TryJumpToObject(WordDocuments word, dynamic doc, DiffBlock block, out int resolvedPage)
        {
            resolvedPage = 0;
            if (block == null || String.IsNullOrEmpty(block.TargetType) || !block.TargetIndex.HasValue || block.TargetIndex.Value <= 0)
                return false;
            var targetIndex = block.TargetIndex.Value;
            if (String.Equals(block.TargetType, "table", StringComparison.Ordinal))
            {
                object tablesObj = null, tableObj = null;
                try
                {
                    tablesObj = (object)doc.Tables;
                    if (tablesObj == null) return false;
                    var count = (int)((dynamic)tablesObj).Count;
                    if (targetIndex > count) return false;
                    tableObj = (object)((dynamic)tablesObj)[targetIndex];
                    if (tableObj == null) return false;
                    dynamic range = ((dynamic)tableObj).Range;
                    resolvedPage = TryReadPageNumber(range);
                    word.ActivateIfNeeded((object)doc);
                    var tableSelected = false;
                    try
                    {
                        ((dynamic)tableObj).Select();
                        tableSelected = true;
                    }
                    catch (COMException) { }
                    if (!tableSelected)
                        range.Select();
                    word.ScrollRangeIntoView(range);
                    return true;
                }
                catch (COMException) { return false; }
                catch (InvalidComObjectException) { return false; }
                finally
                {
                    WordDocuments.Release(tableObj);
                    WordDocuments.Release(tablesObj);
                }
            }
            if (String.Equals(block.TargetType, "image", StringComparison.Ordinal) ||
                String.Equals(block.TargetType, "chart", StringComparison.Ordinal))
            {
                List<ObjectAnchorItem> items = null;
                object keepTarget = null;
                object keepAnchor = null;
                try
                {
                    items = CollectShapeAnchors(doc, block.TargetType, MaxEnrichScanCount * 4);
                    if (targetIndex > items.Count) return false;
                    var chosen = items[targetIndex - 1];
                    keepTarget = chosen.Target;
                    keepAnchor = chosen.AnchorSource;
                    if (chosen.IsInline)
                    {
                        object anchorObj = null;
                        if (chosen.AnchorSource != null)
                        {
                            try { anchorObj = (object)((dynamic)chosen.AnchorSource).Anchor; }
                            catch (COMException) { }
                            catch (InvalidComObjectException) { }
                        }
                        dynamic range = ((dynamic)chosen.Target).Range;
                        resolvedPage = anchorObj != null ? TryReadPageNumber((dynamic)anchorObj) : TryReadPageNumber(range);
                        word.ActivateIfNeeded((object)doc);
                        var selected = false;
                        try
                        {
                            range.Select();
                            selected = true;
                        }
                        catch (COMException) { }
                        if (!selected && chosen.AnchorSource != null)
                        {
                            try { ((dynamic)chosen.AnchorSource).Select(); selected = true; }
                            catch (COMException) { }
                        }
                        word.ScrollRangeIntoView(anchorObj != null ? (dynamic)anchorObj : range);
                        return selected || anchorObj != null;
                    }
                    object floatingAnchorObj = null;
                    try { floatingAnchorObj = (object)((dynamic)(chosen.AnchorSource ?? chosen.Target)).Anchor; }
                    catch (COMException) { }
                    catch (InvalidComObjectException) { }
                    resolvedPage = TryReadPageNumber((dynamic)floatingAnchorObj);
                    word.ActivateIfNeeded((object)doc);
                    var floatingSelected = false;
                    try
                    {
                        ((dynamic)chosen.Target).Select();
                        floatingSelected = true;
                    }
                    catch (COMException) { }
                    if (!floatingSelected && chosen.AnchorSource != null && !ReferenceEquals(chosen.AnchorSource, chosen.Target))
                    {
                        try { ((dynamic)chosen.AnchorSource).Select(); floatingSelected = true; }
                        catch (COMException) { }
                    }
                    if (!floatingSelected && floatingAnchorObj != null)
                        ((dynamic)floatingAnchorObj).Select();
                    if (floatingAnchorObj != null)
                        word.ScrollRangeIntoView((dynamic)floatingAnchorObj);
                    return floatingSelected || floatingAnchorObj != null;
                }
                catch (COMException) { return false; }
                catch (InvalidComObjectException) { return false; }
                finally
                {
                    ReleaseAnchors(items, keepTarget, keepAnchor);
                }
            }
            return false;
        }

        private static DiffJumpResult FormatJumpSuccess(DiffBlock block, int displayIndex, int livePage)
        {
            var page = livePage > 0 ? livePage : (block != null && block.Page.HasValue && block.Page.Value > 0 ? block.Page.Value : 0);
            if (page > 0)
            {
                if (block != null) block.Page = page;
                return DiffJumpResult.Success(UiText.Format(UiText.SummaryJumpedPage, page, displayIndex));
            }
            return DiffJumpResult.Success(UiText.Format(UiText.SummaryJumped, displayIndex));
        }

        internal static string NormalizeWhitespace(string text)
        {
            if (String.IsNullOrEmpty(text)) return "";
            var sb = new StringBuilder(text.Length);
            var lastSpace = true;
            for (var i = 0; i < text.Length; i++)
            {
                var ch = text[i];
                if (ch == '\r' || ch == '\n' || ch == '\t' || ch == '\u0007' || ch == '\u00A0' || Char.IsWhiteSpace(ch))
                {
                    if (!lastSpace)
                    {
                        sb.Append(' ');
                        lastSpace = true;
                    }
                }
                else
                {
                    sb.Append(ch);
                    lastSpace = false;
                }
            }
            if (sb.Length > 0 && sb[sb.Length - 1] == ' ')
                sb.Length--;
            return sb.ToString();
        }

        // Maps a character span inside NormalizeWhitespace(rawText) back to raw character indices.
        internal static bool MapNormalizedOffsetToRaw(string rawText, int normStart, int normLen, out int rawStart, out int rawLen)
        {
            rawStart = 0;
            rawLen = 0;
            if (String.IsNullOrEmpty(rawText) || normStart < 0 || normLen < 0) return false;

            var normToRaw = new List<int>(rawText.Length + 1);
            var lastSpace = true;
            for (var i = 0; i < rawText.Length; i++)
            {
                var ch = rawText[i];
                var isWs = ch == '\r' || ch == '\n' || ch == '\t' || ch == '\u0007' || ch == '\u00A0' || Char.IsWhiteSpace(ch);
                if (isWs)
                {
                    if (!lastSpace)
                    {
                        normToRaw.Add(i);
                        lastSpace = true;
                    }
                }
                else
                {
                    normToRaw.Add(i);
                    lastSpace = false;
                }
            }
            var normTotal = normToRaw.Count;
            if (normTotal > 0 && lastSpace) normTotal--; // trailing collapsed space was trimmed

            if (normTotal == 0) return false;
            var clampedStart = Math.Min(normStart, normTotal);
            rawStart = clampedStart < normTotal ? normToRaw[clampedStart] : Math.Min(rawText.Length, normToRaw[normTotal - 1] + 1);
            if (normLen == 0)
            {
                rawLen = 0;
                return true;
            }
            var clampedEnd = Math.Min(normTotal, clampedStart + normLen);
            if (clampedEnd <= clampedStart)
            {
                rawLen = 0;
                return true;
            }
            var lastCharRaw = normToRaw[clampedEnd - 1];
            rawLen = Math.Max(0, (lastCharRaw + 1) - rawStart);
            return true;
        }

        // Reconstructs the paragraph text expected in the NEW document from eq + ins spans and locates
        // the first inline change so Word selects the exact edit (e.g. inserted "222") rather than only the paragraph.
        internal static void BuildNewParagraphTarget(DiffBlock block, out string newText, out int changeStart, out int changeLen, out string firstInsert)
        {
            newText = "";
            changeStart = 0;
            changeLen = 0;
            firstInsert = "";
            if (block == null || block.Spans == null) return;

            var sb = new StringBuilder();
            var foundChange = false;
            for (var i = 0; i < block.Spans.Length; i++)
            {
                var span = block.Spans[i];
                if (span == null || String.IsNullOrEmpty(span.Text)) continue;
                var op = span.Op ?? "eq";
                if (op == "del")
                {
                    if (!foundChange && String.Equals(block.Kind, "modified", StringComparison.Ordinal))
                    {
                        changeStart = sb.Length;
                        changeLen = 0;
                        foundChange = true;
                    }
                    continue;
                }
                if (op == "ins" && !foundChange && String.Equals(block.Kind, "modified", StringComparison.Ordinal))
                {
                    changeStart = sb.Length;
                    changeLen = span.Text.Length;
                    firstInsert = span.Text;
                    foundChange = true;
                }
                sb.Append(span.Text);
            }

            var text = sb.ToString();
            if (text.Length >= 1200 && text.EndsWith("…", StringComparison.Ordinal))
                text = text.Substring(0, text.Length - 1);
            newText = text;
            if (changeStart > newText.Length) changeStart = newText.Length;
            if (changeStart + changeLen > newText.Length) changeLen = newText.Length - changeStart;
        }

        private static bool IsCleanFindChar(char ch)
        {
            if (ch < 32) return false;
            if (ch == '/' || ch == '\uFFFC' || ch == '…' || (ch >= '\uF000' && ch <= '\uF8FF')) return false;
            return true;
        }

        private static bool IsCleanFindCharNoSpace(char ch)
        {
            return IsCleanFindChar(ch) && !Char.IsWhiteSpace(ch) && ch != '\u00A0';
        }

        internal static string ExtractCleanProbe(string text, int focusStart, int focusLen, bool avoidSpaces, out int probeOffset)
        {
            probeOffset = 0;
            if (String.IsNullOrEmpty(text)) return "";

            var bestStart = -1;
            var bestLen = 0;
            var bestOverlaps = false;
            var focusEnd = focusStart + Math.Max(1, focusLen);
            var i = 0;
            while (i < text.Length)
            {
                while (i < text.Length && !(avoidSpaces ? IsCleanFindCharNoSpace(text[i]) : IsCleanFindChar(text[i]))) i++;
                var start = i;
                while (i < text.Length && (avoidSpaces ? IsCleanFindCharNoSpace(text[i]) : IsCleanFindChar(text[i]))) i++;
                var len = i - start;
                if (len <= 0) continue;
                var overlaps = start < focusEnd && i > focusStart;
                var better = (overlaps && !bestOverlaps) || (overlaps == bestOverlaps && len > bestLen);
                if (better)
                {
                    bestStart = start;
                    bestLen = len;
                    bestOverlaps = overlaps;
                }
            }
            if (bestLen <= 0) return "";
            if (bestLen > MaxProbeLength)
            {
                if (bestOverlaps)
                {
                    var desiredStart = focusStart - Math.Max(8, (MaxProbeLength - Math.Min(focusLen, 24)) / 2);
                    var minStart = bestStart;
                    var maxStart = bestStart + bestLen - MaxProbeLength;
                    bestStart = Math.Max(minStart, Math.Min(maxStart, desiredStart));
                }
                bestLen = MaxProbeLength;
            }
            probeOffset = bestStart;
            return text.Substring(bestStart, bestLen);
        }

        private static string EscapeFindText(string probe)
        {
            return (probe ?? "").Replace("^", "^^");
        }

        private static string StripTrailingEllipsis(string text)
        {
            var value = (text ?? "").Trim();
            while (value.EndsWith("…", StringComparison.Ordinal))
                value = value.Substring(0, value.Length - 1).TrimEnd();
            return value;
        }

        internal static DiffJumpResult JumpToDiffBlock(WordDocuments word, dynamic application, string targetPath, DiffBlock block, int displayIndex)
        {
            if (block == null || !CanJump(block))
                return DiffJumpResult.Failure(UiText.SummaryJumpNotFound);
            if (word == null || application == null || String.IsNullOrEmpty(targetPath))
                return DiffJumpResult.Failure(UiText.SummaryJumpDocClosed);

            object docObj = FindOpenDocument(application, targetPath);
            if (docObj == null)
                return DiffJumpResult.Failure(UiText.SummaryJumpDocClosed);

            try
            {
                dynamic doc = docObj;
                if (String.Equals(block.Kind, "commentRemoved", StringComparison.Ordinal))
                    return DiffJumpResult.Failure(UiText.SummaryJumpCommentRemoved);

                var resolvedPage = 0;
                if (!String.IsNullOrEmpty(block.TargetType) && block.TargetIndex.HasValue && block.TargetIndex.Value > 0)
                {
                    if (TryJumpToObject(word, doc, block, out resolvedPage))
                        return FormatJumpSuccess(block, displayIndex, resolvedPage);
                    var objectAnchor = StripTrailingEllipsis(block.Anchor);
                    if (objectAnchor.Length > 0 && TryJumpToText(word, doc, objectAnchor, 0, 0, "", block.Position, false, out resolvedPage))
                        return FormatJumpSuccess(block, displayIndex, resolvedPage);
                    var objectSection = StripTrailingEllipsis(block.Section);
                    if (objectSection.Length > 0 && TryJumpToText(word, doc, objectSection, 0, 0, "", block.Position, true, out resolvedPage))
                        return DiffJumpResult.Success(UiText.SummaryJumpedDeletedSection, true);
                    if (String.Equals(block.Kind, "note", StringComparison.Ordinal))
                        return DiffJumpResult.Failure(UiText.SummaryJumpNotFound);
                }

                if (String.Equals(block.Kind, "commentAdded", StringComparison.Ordinal) ||
                    String.Equals(block.Kind, "commentResolved", StringComparison.Ordinal))
                {
                    if (TryJumpToComment(word, doc, block, out resolvedPage))
                        return FormatJumpSuccess(block, displayIndex, resolvedPage);
                    return DiffJumpResult.Failure(UiText.SummaryJumpNotFound);
                }

                if (String.Equals(block.Kind, "removed", StringComparison.Ordinal))
                {
                    var anchor = StripTrailingEllipsis(block.Anchor);
                    if (anchor.Length > 0 && TryJumpToText(word, doc, anchor, 0, 0, "", block.Position, false, out resolvedPage))
                        return DiffJumpResult.Success(UiText.SummaryJumpedDeletedNeighbor, true);
                    var section = StripTrailingEllipsis(block.Section);
                    if (section.Length > 0 && TryJumpToText(word, doc, section, 0, 0, "", block.Position, true, out resolvedPage))
                        return DiffJumpResult.Success(UiText.SummaryJumpedDeletedSection, true);
                    return DiffJumpResult.Failure(UiText.SummaryJumpNotFound);
                }

                string newText, firstInsert;
                int changeStart, changeLen;
                BuildNewParagraphTarget(block, out newText, out changeStart, out changeLen, out firstInsert);
                var highlightSpan = String.Equals(block.Kind, "modified", StringComparison.Ordinal);
                if (newText.Length > 0 && TryJumpToText(word, doc, newText, changeStart, highlightSpan ? changeLen : 0, firstInsert, block.Position, !highlightSpan, out resolvedPage))
                    return FormatJumpSuccess(block, displayIndex, resolvedPage);

                if (TryJumpToNoteText(word, doc, block.Section, newText.Length > 0 ? newText : StripTrailingEllipsis(block.Anchor), out resolvedPage))
                    return FormatJumpSuccess(block, displayIndex, resolvedPage);

                // Fallback: jump to the owning section heading if the exact text changed after opening the summary.
                var fallbackSection = StripTrailingEllipsis(block.Section);
                if (fallbackSection.Length > 0 && TryJumpToText(word, doc, fallbackSection, 0, 0, "", block.Position, true, out resolvedPage))
                    return DiffJumpResult.Success(UiText.SummaryJumpedDeletedSection, true);

                return DiffJumpResult.Failure(UiText.SummaryJumpNotFound);
            }
            catch (COMException error)
            {
                AppPaths.LogError("diff jump: " + error);
                return DiffJumpResult.Failure(UiText.Format(UiText.SummaryJumpFailed, error.Message));
            }
            catch (Exception error)
            {
                AppPaths.LogError("diff jump: " + error);
                return DiffJumpResult.Failure(UiText.Format(UiText.SummaryJumpFailed, error.Message));
            }
        }

        private static object FindOpenDocument(dynamic application, string targetPath)
        {
            if (String.IsNullOrEmpty(targetPath)) return null;
            dynamic docs = application.Documents;
            var count = (int)docs.Count;
            for (var i = 1; i <= count; i++)
            {
                object doc = null;
                try
                {
                    doc = (object)docs[i];
                    var fullName = WordDocuments.LocalPath(doc);
                    if (String.Equals(fullName, targetPath, StringComparison.OrdinalIgnoreCase))
                        return doc;
                }
                catch (InvalidOperationException) { }
                catch (COMException) { }
            }
            return null;
        }

        private static bool TryJumpToComment(WordDocuments word, dynamic doc, DiffBlock block, out int resolvedPage)
        {
            resolvedPage = 0;
            var author = block.CommentAuthor;
            var targetText = StripTrailingEllipsis(block.CommentText);
            if (String.IsNullOrEmpty(targetText) && block.Spans != null && block.Spans.Length > 0)
            {
                var display = block.Spans[0].Text ?? "";
                var sep = display.IndexOf('：');
                if (sep >= 0)
                {
                    if (String.IsNullOrEmpty(author)) author = display.Substring(0, sep).Trim();
                    targetText = StripTrailingEllipsis(display.Substring(sep + 1));
                }
                else
                {
                    targetText = StripTrailingEllipsis(display);
                }
            }
            var normTarget = NormalizeWhitespace(targetText);
            if (normTarget.Length == 0) return false;

            dynamic comments = doc.Comments;
            var count = (int)comments.Count;
            object bestComment = null;
            var bestScore = 0;
            for (var i = 1; i <= count; i++)
            {
                dynamic comment = comments[i];
                var cAuthor = "";
                var cText = "";
                try { cAuthor = (string)comment.Author ?? ""; } catch (COMException) { }
                try { cText = NormalizeWhitespace((string)comment.Range.Text ?? ""); } catch (COMException) { }
                var authorMatch = String.IsNullOrEmpty(author) || String.Equals(cAuthor, author, StringComparison.Ordinal);
                var score = 0;
                if (String.Equals(cText, normTarget, StringComparison.Ordinal)) score = authorMatch ? 6 : 4;
                else if (cText.StartsWith(normTarget, StringComparison.Ordinal)) score = authorMatch ? 5 : 3;
                else if (cText.IndexOf(normTarget, StringComparison.OrdinalIgnoreCase) >= 0) score = authorMatch ? 2 : 1;
                if (score > bestScore)
                {
                    bestScore = score;
                    bestComment = (object)comment;
                    if (score == 6) break;
                }
            }
            if (bestComment == null) return false;
            word.ActivateIfNeeded((object)doc);
            dynamic scope = ((dynamic)bestComment).Scope;
            resolvedPage = TryReadPageNumber(scope);
            scope.Select();
            word.ScrollRangeIntoView(scope);
            return true;
        }

        private sealed class CandidateMatch
        {
            internal int Start;
            internal int End;
            internal int Score;
            internal double PositionDistance;
            internal object ParagraphRange;
        }

        private static bool TryJumpToText(WordDocuments word, dynamic doc, string targetText, int changeStart, int changeLen,
            string firstInsert, double? expectedPosition, bool selectParagraph, out int resolvedPage)
        {
            resolvedPage = 0;
            var normTarget = NormalizeWhitespace(targetText);
            if (normTarget.Length == 0) return false;

            dynamic content = doc.Content;
            var docStart = (int)content.Start;
            var docEnd = (int)content.End;
            var docLen = Math.Max(1, docEnd - docStart);

            CandidateMatch best = null;
            var probeModes = new[] { false, true };
            for (var m = 0; m < probeModes.Length && best == null; m++)
            {
                int probeOffset;
                var probe = ExtractCleanProbe(targetText, changeStart, changeLen, probeModes[m], out probeOffset);
                if (probe.Length == 0) continue;
                if (m == 1 && probe.Length < 3) continue;
                best = SearchWithWordFind(content, docStart, docEnd, docLen, probe, normTarget, expectedPosition);
            }

            if (best == null)
                best = SearchParagraphWindow(doc, docStart, docLen, normTarget, expectedPosition);

            if (best == null)
                return TryJumpToShapeText(word, doc, normTarget, changeStart, changeLen, firstInsert, selectParagraph, out resolvedPage);

            dynamic selectionRange = best.ParagraphRange != null
                ? BuildTargetSelection((dynamic)best.ParagraphRange, docStart, docEnd, normTarget, changeStart, changeLen, firstInsert, selectParagraph)
                : BuildFallbackRange(content, best.Start, best.End);

            word.ActivateIfNeeded((object)doc);
            resolvedPage = TryReadPageNumber(selectionRange);
            selectionRange.Select();
            word.ScrollRangeIntoView(selectionRange);
            return true;
        }

        private sealed class ShapeTextMatch
        {
            internal int Score;
            internal object OuterShape;
            internal object ParagraphRange;
        }

        private static void SearchShapesForText(dynamic shapes, string normTarget, int depth, object outerShapeObj,
            ref int visited, ref ShapeTextMatch best)
        {
            if (shapes == null || depth > MaxGroupDepth || visited >= MaxEnrichScanCount) return;
            var count = 0;
            try { count = (int)shapes.Count; }
            catch (COMException) { return; }
            catch (InvalidComObjectException) { return; }

            var shortTarget = normTarget.Length > 36 ? normTarget.Substring(0, 36) : normTarget;
            for (var i = 1; i <= count && visited < MaxEnrichScanCount; i++)
            {
                visited++;
                object shapeObj = null;
                object groupItemsObj = null;
                object textFrameObj = null;
                object textRangeObj = null;
                object paragraphsObj = null;
                var keptShape = false;
                try
                {
                    shapeObj = (object)shapes[i];
                    if (shapeObj == null) continue;
                    dynamic shape = shapeObj;
                    var currentOuter = outerShapeObj ?? shapeObj;
                    var type = 0;
                    try { type = Convert.ToInt32(shape.Type, System.Globalization.CultureInfo.InvariantCulture); }
                    catch (COMException) { }
                    catch (InvalidComObjectException) { }

                    if (type == MsoGroup && depth < MaxGroupDepth)
                    {
                        var beforeBest = best == null ? null : best.ParagraphRange;
                        try
                        {
                            groupItemsObj = (object)shape.GroupItems;
                            SearchShapesForText((dynamic)groupItemsObj, normTarget, depth + 1, currentOuter, ref visited, ref best);
                        }
                        catch (COMException) { }
                        catch (InvalidComObjectException) { }
                        if (outerShapeObj == null && best != null && !ReferenceEquals(best.ParagraphRange, beforeBest) && ReferenceEquals(best.OuterShape, shapeObj))
                            keptShape = true;
                        continue;
                    }

                    if (!HasShapeText(shape)) continue;
                    textFrameObj = (object)shape.TextFrame;
                    textRangeObj = textFrameObj == null ? null : (object)((dynamic)textFrameObj).TextRange;
                    paragraphsObj = textRangeObj == null ? null : (object)((dynamic)textRangeObj).Paragraphs;
                    if (paragraphsObj == null) continue;
                    dynamic paragraphs = paragraphsObj;
                    var pCount = (int)paragraphs.Count;
                    for (var p = 1; p <= pCount; p++)
                    {
                        object pRangeObj = null;
                        var keptPara = false;
                        try
                        {
                            dynamic para = paragraphs[p];
                            pRangeObj = (object)para.Range;
                            if (pRangeObj == null) continue;
                            var pNorm = NormalizeWhitespace((string)((dynamic)pRangeObj).Text ?? "");
                            if (pNorm.Length == 0) continue;
                            var score = 0;
                            if (String.Equals(pNorm, normTarget, StringComparison.Ordinal)) score = 4;
                            else if (pNorm.IndexOf(normTarget, StringComparison.Ordinal) >= 0) score = 3;
                            else if (shortTarget.Length >= 4 && pNorm.IndexOf(shortTarget, StringComparison.Ordinal) >= 0) score = 2;
                            if (score == 0 || (best != null && score <= best.Score)) continue;

                            if (best != null)
                            {
                                WordDocuments.Release(best.ParagraphRange);
                                if (!ReferenceEquals(best.OuterShape, currentOuter) && !ReferenceEquals(best.OuterShape, outerShapeObj))
                                    WordDocuments.Release(best.OuterShape);
                            }
                            best = new ShapeTextMatch
                            {
                                Score = score,
                                OuterShape = currentOuter,
                                ParagraphRange = (object)((dynamic)pRangeObj).Duplicate
                            };
                            keptPara = true;
                            if (ReferenceEquals(currentOuter, shapeObj)) keptShape = true;
                            if (score == 4) return;
                        }
                        catch (COMException) { }
                        catch (InvalidComObjectException) { }
                        finally
                        {
                            if (!keptPara || !ReferenceEquals(pRangeObj, best == null ? null : best.ParagraphRange))
                                WordDocuments.Release(pRangeObj);
                        }
                    }
                }
                catch (COMException) { }
                catch (InvalidComObjectException) { }
                finally
                {
                    WordDocuments.Release(paragraphsObj);
                    WordDocuments.Release(textRangeObj);
                    WordDocuments.Release(textFrameObj);
                    WordDocuments.Release(groupItemsObj);
                    if (!keptShape && (best == null || !ReferenceEquals(shapeObj, best.OuterShape)))
                        WordDocuments.Release(shapeObj);
                }
                if (best != null && best.Score == 4) return;
            }
        }

        private static bool TryJumpToShapeText(WordDocuments word, dynamic doc, string normTarget,
            int changeStart, int changeLen, string firstInsert, bool selectParagraph, out int resolvedPage)
        {
            resolvedPage = 0;
            if (String.IsNullOrEmpty(normTarget)) return false;
            object shapesObj = null;
            ShapeTextMatch best = null;
            object outerAnchorObj = null;
            try
            {
                shapesObj = (object)doc.Shapes;
                if (shapesObj == null) return false;
                var visited = 0;
                SearchShapesForText((dynamic)shapesObj, normTarget, 0, null, ref visited, ref best);
                if (best == null || best.OuterShape == null || best.ParagraphRange == null) return false;

                try { outerAnchorObj = (object)((dynamic)best.OuterShape).Anchor; }
                catch (COMException) { }
                catch (InvalidComObjectException) { }
                resolvedPage = TryReadPageNumber((dynamic)outerAnchorObj);

                dynamic pRange = best.ParagraphRange;
                var pStart = (int)pRange.Start;
                var pEnd = (int)pRange.End;
                dynamic selectionRange = BuildTargetSelection(pRange, pStart, pEnd, normTarget, changeStart, changeLen, firstInsert, selectParagraph);

                word.ActivateIfNeeded((object)doc);
                var selected = false;
                try
                {
                    selectionRange.Select();
                    selected = true;
                }
                catch (COMException) { }
                if (!selected)
                {
                    try
                    {
                        ((dynamic)best.OuterShape).Select();
                        selected = true;
                        try { selectionRange.Select(); }
                        catch (COMException) { }
                    }
                    catch (COMException) { }
                }
                if (outerAnchorObj != null)
                    word.ScrollRangeIntoView((dynamic)outerAnchorObj);
                else
                    word.ScrollRangeIntoView(selectionRange);
                return selected;
            }
            catch (COMException) { return false; }
            catch (InvalidComObjectException) { return false; }
            finally
            {
                WordDocuments.Release(outerAnchorObj);
                if (best != null)
                {
                    WordDocuments.Release(best.ParagraphRange);
                    WordDocuments.Release(best.OuterShape);
                }
                WordDocuments.Release(shapesObj);
            }
        }

        private static int ParseNoteNumber(string section)
        {
            if (String.IsNullOrEmpty(section)) return 0;
            var hash = section.IndexOf('#');
            if (hash < 0 || hash + 1 >= section.Length) return 0;
            var end = hash + 1;
            while (end < section.Length && Char.IsDigit(section[end])) end++;
            if (end <= hash + 1) return 0;
            int num;
            return Int32.TryParse(section.Substring(hash + 1, end - hash - 1),
                System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out num) && num > 0
                ? num : 0;
        }

        private static bool TryJumpToNoteText(WordDocuments word, dynamic doc, string section, string targetText, out int resolvedPage)
        {
            resolvedPage = 0;
            if (String.IsNullOrEmpty(section)) return false;
            var isFootnote = section.IndexOf("脚注", StringComparison.OrdinalIgnoreCase) >= 0 ||
                section.IndexOf("footnote", StringComparison.OrdinalIgnoreCase) >= 0;
            var isEndnote = section.IndexOf("尾注", StringComparison.OrdinalIgnoreCase) >= 0 ||
                section.IndexOf("endnote", StringComparison.OrdinalIgnoreCase) >= 0;
            if (!isFootnote && !isEndnote) return false;

            var noteNum = ParseNoteNumber(section);
            var normTarget = NormalizeWhitespace(targetText);
            object notesObj = null;
            object noteObj = null;
            object noteRangeObj = null;
            object refRangeObj = null;
            try
            {
                notesObj = isFootnote ? (object)doc.Footnotes : (object)doc.Endnotes;
                if (notesObj == null) return false;
                dynamic notes = notesObj;
                var count = (int)notes.Count;
                if (count <= 0) return false;

                if (noteNum > 0 && noteNum <= count)
                {
                    noteObj = (object)notes[noteNum];
                }
                else if (normTarget.Length > 0)
                {
                    for (var i = 1; i <= count; i++)
                    {
                        object cand = null;
                        object candRange = null;
                        var matched = false;
                        try
                        {
                            cand = (object)notes[i];
                            candRange = cand == null ? null : (object)((dynamic)cand).Range;
                            var text = NormalizeWhitespace(candRange == null ? "" : (string)((dynamic)candRange).Text ?? "");
                            if (text.Length > 0 && (String.Equals(text, normTarget, StringComparison.Ordinal) ||
                                text.IndexOf(normTarget, StringComparison.Ordinal) >= 0 ||
                                normTarget.IndexOf(text, StringComparison.Ordinal) >= 0))
                            {
                                noteObj = cand;
                                matched = true;
                            }
                        }
                        catch (COMException) { }
                        catch (InvalidComObjectException) { }
                        finally
                        {
                            WordDocuments.Release(candRange);
                            if (!matched) WordDocuments.Release(cand);
                        }
                        if (matched) break;
                    }
                }
                if (noteObj == null) return false;
                noteRangeObj = (object)((dynamic)noteObj).Range;
                try { refRangeObj = (object)((dynamic)noteObj).Reference; }
                catch (COMException) { }
                catch (InvalidComObjectException) { }
                resolvedPage = TryReadPageNumber((dynamic)(refRangeObj ?? noteRangeObj));
                word.ActivateIfNeeded((object)doc);
                var selected = false;
                if (noteRangeObj != null)
                {
                    try { ((dynamic)noteRangeObj).Select(); selected = true; }
                    catch (COMException) { }
                }
                if (!selected && refRangeObj != null)
                {
                    try { ((dynamic)refRangeObj).Select(); selected = true; }
                    catch (COMException) { }
                }
                var scrollTarget = refRangeObj ?? noteRangeObj;
                if (scrollTarget != null) word.ScrollRangeIntoView((dynamic)scrollTarget);
                return selected;
            }
            catch (COMException) { return false; }
            catch (InvalidComObjectException) { return false; }
            finally
            {
                WordDocuments.Release(refRangeObj);
                WordDocuments.Release(noteRangeObj);
                WordDocuments.Release(noteObj);
                WordDocuments.Release(notesObj);
            }
        }

        private static CandidateMatch SearchWithWordFind(dynamic content, int docStart, int docEnd, int docLen,
            string probe, string normTarget, double? expectedPosition)
        {
            var findText = EscapeFindText(probe);
            var searchFrom = docStart;
            var hits = 0;
            CandidateMatch best = null;

            while (searchFrom < docEnd && hits < MaxFindHits)
            {
                dynamic cursor = content.Duplicate;
                cursor.SetRange(searchFrom, docEnd);
                dynamic find = cursor.Find;
                find.ClearFormatting();
                bool matched = (bool)find.Execute(FindText: findText, MatchCase: true, MatchWholeWord: false,
                    MatchWildcards: false, MatchSoundsLike: false, MatchAllWordForms: false,
                    Forward: true, Wrap: 0, Format: false);
                if (!matched) break;
                var hitStart = (int)cursor.Start;
                var hitEnd = (int)cursor.End;
                if (hitStart < searchFrom || hitStart >= docEnd) break;
                hits++;

                object pRangeObj = null;
                var score = 1;
                try
                {
                    dynamic pRange = cursor.Paragraphs[1].Range;
                    var pNorm = NormalizeWhitespace((string)pRange.Text ?? "");
                    if (String.Equals(pNorm, normTarget, StringComparison.Ordinal)) score = 4;
                    else if (pNorm.IndexOf(normTarget, StringComparison.Ordinal) >= 0) score = 3;
                    else if (normTarget.IndexOf(pNorm, StringComparison.Ordinal) >= 0 && pNorm.Length > 0) score = 2;
                    pRangeObj = (object)pRange.Duplicate;
                }
                catch (COMException) { }

                var relPos = (double)(hitStart - docStart) / docLen;
                var dist = expectedPosition.HasValue ? Math.Abs(relPos - expectedPosition.Value) : relPos;
                var candidate = new CandidateMatch { Start = hitStart, End = hitEnd, Score = score, PositionDistance = dist, ParagraphRange = pRangeObj };
                if (IsBetter(candidate, best)) best = candidate;

                var nextPos = Math.Max(hitStart + 1, hitEnd);
                if (nextPos <= searchFrom) break;
                searchFrom = nextPos;
            }
            return best;
        }

        private static CandidateMatch SearchParagraphWindow(dynamic doc, int docStart, int docLen, string normTarget, double? expectedPosition)
        {
            dynamic paragraphs = doc.Paragraphs;
            var total = (int)paragraphs.Count;
            if (total <= 0) return null;

            int low = 1, high = total;
            if (total > FullScanParagraphLimit && expectedPosition.HasValue)
            {
                var center = Math.Max(1, Math.Min(total, (int)Math.Round(expectedPosition.Value * total)));
                low = Math.Max(1, center - ParagraphWindowRadius);
                high = Math.Min(total, center + ParagraphWindowRadius);
            }

            CandidateMatch best = null;
            var shortTarget = normTarget.Length > 36 ? normTarget.Substring(0, 36) : normTarget;
            for (var idx = low; idx <= high; idx++)
            {
                dynamic pRange = paragraphs[idx].Range;
                var pNorm = NormalizeWhitespace((string)pRange.Text ?? "");
                if (pNorm.Length == 0) continue;

                var score = 0;
                if (String.Equals(pNorm, normTarget, StringComparison.Ordinal)) score = 4;
                else if (pNorm.IndexOf(normTarget, StringComparison.Ordinal) >= 0) score = 3;
                else if (shortTarget.Length >= 4 && pNorm.IndexOf(shortTarget, StringComparison.Ordinal) >= 0) score = 2;
                if (score == 0) continue;

                var start = (int)pRange.Start;
                var end = (int)pRange.End;
                var relPos = (double)(start - docStart) / docLen;
                var dist = expectedPosition.HasValue ? Math.Abs(relPos - expectedPosition.Value) : relPos;
                var candidate = new CandidateMatch { Start = start, End = end, Score = score, PositionDistance = dist, ParagraphRange = (object)pRange.Duplicate };
                if (IsBetter(candidate, best)) best = candidate;
                if (score == 4 && (!expectedPosition.HasValue || dist < 0.02)) break;
            }
            return best;
        }

        private static bool IsBetter(CandidateMatch candidate, CandidateMatch current)
        {
            if (current == null) return true;
            if (candidate.Score != current.Score) return candidate.Score > current.Score;
            return candidate.PositionDistance < current.PositionDistance;
        }

        private static object BuildFallbackRange(dynamic content, int start, int end)
        {
            dynamic range = content.Duplicate;
            range.SetRange(start, end);
            return (object)range;
        }

        internal static int ClampParagraphSelectionEnd(int pStart, int pEnd, string rawText, int desiredEnd)
        {
            var text = rawText ?? "";
            var trimmedLen = text.Length;
            while (trimmedLen > 0 && (text[trimmedLen - 1] == '\r' || text[trimmedLen - 1] == '\n' || text[trimmedLen - 1] == '\u0007'))
                trimmedLen--;
            var maxEnd = Math.Max(pStart, Math.Min(pEnd, pStart + trimmedLen));
            if (desiredEnd < pStart) return pStart;
            return Math.Min(desiredEnd, maxEnd);
        }

        private static object BuildTargetSelection(dynamic pRange, int docStart, int docEnd, string normTarget,
            int changeStart, int changeLen, string firstInsert, bool selectParagraph)
        {
            var pStart = (int)pRange.Start;
            var pEnd = (int)pRange.End;
            var rawText = (string)pRange.Text ?? "";
            var trimmedLen = rawText.Length;
            while (trimmedLen > 0 && (rawText[trimmedLen - 1] == '\r' || rawText[trimmedLen - 1] == '\n' || rawText[trimmedLen - 1] == '\u0007'))
                trimmedLen--;

            // Prefer exact inline Find when fields/hyperlinks exist inside the paragraph so hidden instruction chars never shift offsets.
            if (!selectParagraph && !String.IsNullOrEmpty(firstInsert) && firstInsert.Length <= MaxProbeLength)
            {
                var pNorm = NormalizeWhitespace(rawText);
                var baseNormOffset = pNorm.IndexOf(normTarget, StringComparison.Ordinal);
                var hasFields = false;
                try { hasFields = (int)pRange.Fields.Count > 0; } catch (COMException) { }
                if (!hasFields && baseNormOffset >= 0)
                {
                    int rawStart, rawLen;
                    var mappedLen = Math.Min(changeLen, MaxSelectionLength);
                    if (MapNormalizedOffsetToRaw(rawText, baseNormOffset + changeStart, mappedLen, out rawStart, out rawLen))
                    {
                        var selStart = Math.Max(docStart, Math.Min(docEnd, pStart + rawStart));
                        var selEnd = ClampParagraphSelectionEnd(pStart, Math.Min(docEnd, pEnd), rawText, selStart + rawLen);
                        selStart = Math.Min(selStart, selEnd);
                        dynamic exact = pRange.Duplicate;
                        exact.SetRange(selStart, selEnd);
                        if (String.Equals(NormalizeWhitespace((string)exact.Text ?? ""), NormalizeWhitespace(firstInsert.Substring(0, mappedLen)), StringComparison.Ordinal))
                            return (object)exact;
                    }
                }
                // Field-safe inline Find inside the winning paragraph.
                var cleanInsert = EscapeFindText(firstInsert);
                dynamic sub = pRange.Duplicate;
                dynamic subFind = sub.Find;
                subFind.ClearFormatting();
                if (firstInsert.Length >= 1 && firstInsert.IndexOf('^') < 0 && firstInsert.IndexOf('\r') < 0 &&
                    (bool)subFind.Execute(FindText: cleanInsert, MatchCase: true, MatchWholeWord: false,
                        MatchWildcards: false, MatchSoundsLike: false, MatchAllWordForms: false,
                        Forward: true, Wrap: 0, Format: false) &&
                    (int)sub.Start >= pStart && (int)sub.End <= pEnd)
                {
                    var clampedSubEnd = ClampParagraphSelectionEnd(pStart, pEnd, rawText, (int)sub.End);
                    if (clampedSubEnd < (int)sub.End)
                        sub.SetRange(Math.Min((int)sub.Start, clampedSubEnd), clampedSubEnd);
                    return (object)sub;
                }
            }

            if (!selectParagraph)
            {
                var pNorm = NormalizeWhitespace(rawText);
                var baseNormOffset = pNorm.IndexOf(normTarget, StringComparison.Ordinal);
                if (baseNormOffset >= 0)
                {
                    int rawStart, rawLen;
                    var mappedLen = changeLen > 0 ? Math.Min(changeLen, MaxSelectionLength) : 0;
                    if (MapNormalizedOffsetToRaw(rawText, baseNormOffset + changeStart, mappedLen, out rawStart, out rawLen))
                    {
                        var selStart = Math.Max(docStart, Math.Min(docEnd, pStart + rawStart));
                        var selEnd = ClampParagraphSelectionEnd(pStart, Math.Min(docEnd, pEnd), rawText, selStart + rawLen);
                        selStart = Math.Min(selStart, selEnd);
                        dynamic target = pRange.Duplicate;
                        target.SetRange(selStart, selEnd);
                        return (object)target;
                    }
                }
            }

            var contentEnd = ClampParagraphSelectionEnd(pStart, pEnd, rawText, pStart + Math.Min(trimmedLen, MaxSelectionLength));
            dynamic full = pRange.Duplicate;
            full.SetRange(pStart, contentEnd);
            return (object)full;
        }
    }
}
