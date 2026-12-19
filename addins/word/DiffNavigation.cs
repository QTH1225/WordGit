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

        internal static bool CanJump(DiffBlock block)
        {
            return block != null && !String.Equals(block.Kind, "note", StringComparison.Ordinal);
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

                if (String.Equals(block.Kind, "commentAdded", StringComparison.Ordinal) ||
                    String.Equals(block.Kind, "commentResolved", StringComparison.Ordinal))
                {
                    if (TryJumpToComment(word, doc, block))
                        return DiffJumpResult.Success(UiText.Format(UiText.SummaryJumped, displayIndex));
                    return DiffJumpResult.Failure(UiText.SummaryJumpNotFound);
                }

                if (String.Equals(block.Kind, "removed", StringComparison.Ordinal))
                {
                    var anchor = StripTrailingEllipsis(block.Anchor);
                    if (anchor.Length > 0 && TryJumpToText(word, doc, anchor, 0, 0, "", block.Position, false))
                        return DiffJumpResult.Success(UiText.SummaryJumpedDeletedNeighbor, true);
                    var section = StripTrailingEllipsis(block.Section);
                    if (section.Length > 0 && TryJumpToText(word, doc, section, 0, 0, "", block.Position, true))
                        return DiffJumpResult.Success(UiText.SummaryJumpedDeletedSection, true);
                    return DiffJumpResult.Failure(UiText.SummaryJumpNotFound);
                }

                string newText, firstInsert;
                int changeStart, changeLen;
                BuildNewParagraphTarget(block, out newText, out changeStart, out changeLen, out firstInsert);
                var highlightSpan = String.Equals(block.Kind, "modified", StringComparison.Ordinal);
                if (newText.Length > 0 && TryJumpToText(word, doc, newText, changeStart, highlightSpan ? changeLen : 0, firstInsert, block.Position, !highlightSpan))
                    return DiffJumpResult.Success(UiText.Format(UiText.SummaryJumped, displayIndex));

                // Fallback: jump to the owning section heading if the exact text changed after opening the summary.
                var fallbackSection = StripTrailingEllipsis(block.Section);
                if (fallbackSection.Length > 0 && TryJumpToText(word, doc, fallbackSection, 0, 0, "", block.Position, true))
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

        private static bool TryJumpToComment(WordDocuments word, dynamic doc, DiffBlock block)
        {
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
            string firstInsert, double? expectedPosition, bool selectParagraph)
        {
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

            if (best == null) return false;

            dynamic selectionRange = best.ParagraphRange != null
                ? BuildTargetSelection((dynamic)best.ParagraphRange, docStart, docEnd, normTarget, changeStart, changeLen, firstInsert, selectParagraph)
                : BuildFallbackRange(content, best.Start, best.End);

            word.ActivateIfNeeded((object)doc);
            selectionRange.Select();
            word.ScrollRangeIntoView(selectionRange);
            return true;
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
                        var selEnd = Math.Max(selStart, Math.Min(docEnd, selStart + rawLen));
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
                        var selEnd = Math.Max(selStart, Math.Min(docEnd, selStart + rawLen));
                        dynamic target = pRange.Duplicate;
                        target.SetRange(selStart, selEnd);
                        return (object)target;
                    }
                }
            }

            var contentEnd = Math.Max(pStart, Math.Min(pEnd, pStart + Math.Min(trimmedLen, MaxSelectionLength)));
            dynamic full = pRange.Duplicate;
            full.SetRange(pStart, contentEnd > pStart ? contentEnd : pEnd);
            return (object)full;
        }
    }
}
