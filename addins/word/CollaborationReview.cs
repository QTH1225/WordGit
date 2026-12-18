using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace WordGit
{
    internal sealed class CollaborationReview
    {
        internal string File;
        internal List<DocumentReviewItem> Marks;
        internal List<CollaborationComment> Comments;
        internal CollaborationConflict[] Conflicts;
        internal CollaborationDecision[] Decisions;

        internal bool[] Choose(IWin32Window owner)
        {
            var selected = new bool[Conflicts.Length];
            for (var i = 0; i < selected.Length; i++)
            {
                using (var dialog = ConflictForm(Conflicts[i]))
                {
                    var choice = dialog.ShowDialog(DialogPlacement.Prepare(dialog, owner));
                    if (choice != DialogResult.Yes && choice != DialogResult.No) return null;
                    selected[i] = choice == DialogResult.Yes;
                }
            }
            return selected;
        }

        // One conflict: the kernel's title and heading above both versions. Yes keeps the remote one.
        internal static Form ConflictForm(CollaborationConflict conflict)
        {
            var dialog = new Form { Text = conflict.Title,
                ShowInTaskbar = false, MinimizeBox = false, MaximizeBox = false, StartPosition = FormStartPosition.CenterParent,
                AutoScaleMode = AutoScaleMode.Font, Font = DialogLayout.UiFont,
                ClientSize = new Size(620, 345), MinimumSize = new Size(510, 305) };
            var layout = DialogLayout.Stack(3);
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            var heading = DialogLayout.Label(conflict.Heading);
            heading.Name = "conflictHeading";
            layout.Controls.Add(heading, 0, 0);
            var choices = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 2 };
            choices.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            choices.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 50));
            choices.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            choices.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var labels = new[] { UiText.ConflictLocal, UiText.ConflictRemote };
            var sides = new[] { conflict.Local, conflict.Remote };
            for (var j = 0; j < 2; j++)
            {
                choices.Controls.Add(DialogLayout.Label(labels[j]), j, 0);
                choices.Controls.Add(new TextBox { Dock = DockStyle.Fill, ReadOnly = true, Multiline = true,
                    ScrollBars = ScrollBars.Vertical, AccessibleName = labels[j],
                    Text = (sides[j] ?? "").Replace("\r", Environment.NewLine) }, j, 1);
            }
            layout.Controls.Add(choices, 0, 1);
            var buttons = DialogLayout.Buttons(true);
            var cancel = DialogLayout.Button(UiText.ConflictCancel); cancel.DialogResult = DialogResult.Cancel;
            var local = DialogLayout.Button(UiText.ConflictKeepLocal); local.DialogResult = DialogResult.No;
            var remote = DialogLayout.Button(UiText.ConflictKeepRemote); remote.DialogResult = DialogResult.Yes;
            buttons.Controls.AddRange(new Control[] { cancel, remote, local });
            layout.Controls.Add(buttons, 0, 2);
            dialog.Controls.Add(layout);
            dialog.CancelButton = cancel;
            DialogLayout.UseCrispText(dialog);
            return dialog;
        }
    }

    internal sealed class CollaborationComment
    {
        internal string Author, Initial, Text, Anchor, Before, After, Story;
        internal DateTime Date;
        internal bool Resolved;
        internal double NormalizedPosition;
    }

    internal sealed partial class WordDocuments
    {
        internal CollaborationReview PrepareCollaboration(MergePlan plan, string stagingFile)
        {
            var local = ReadCollaborationDiff(plan.Basis, plan.Target, UiText.ConflictLocalAuthor, null);
            var remote = ReadCollaborationDiff(plan.Basis, plan.Incoming, plan.IncomingAuthor, null);
            var comparison = ReadCollaborationDiff(plan.Target, plan.Incoming, plan.IncomingAuthor, stagingFile);
            var answer = ServiceClient.Connect().CollaborationPlan(CollaborationMarks(local), CollaborationMarks(remote),
                CollaborationMarks(comparison));
            var comments = ReadCollaborationComments(plan.Target);
            var incoming = ReadCollaborationComments(plan.Incoming);
            var matched = new HashSet<int>();
            foreach (var comment in incoming)
            {
                var duplicate = comments.FindIndex(existing => SameComment(existing, comment) && existing.Date == comment.Date
                    && existing.Before == comment.Before && existing.After == comment.After && !matched.Contains(comments.IndexOf(existing)));
                if (duplicate >= 0) matched.Add(duplicate);
                else { matched.Add(comments.Count); comments.Add(comment); }
            }
            return new CollaborationReview { File = stagingFile, Marks = comparison, Comments = comments,
                Conflicts = answer.Conflicts, Decisions = answer.Decisions };
        }

        private List<DocumentReviewItem> ReadCollaborationDiff(string basis, string revised, string author, string file)
        {
            var doc = ReviewFiles(basis, revised, false, author, true);
            try
            {
                var marks = ReviewItems(doc, includePageNumbers: false, includeComments: false);
                if (file != null) ((dynamic)doc).SaveAs2(FileName: file, FileFormat: 16, AddToRecentFiles: false);
                return marks;
            }
            finally { CloseReviewInput(doc); }
        }

        private static CollaborationMark[] CollaborationMarks(IEnumerable<DocumentReviewItem> marks)
        {
            return marks.Select(mark => new CollaborationMark {
                Story = mark.StoryType + ":" + mark.StoryIndex, Kind = mark.RevisionType,
                Start = mark.ScopeStart, End = mark.ScopeEnd, Text = mark.RangeText
            }).ToArray();
        }

        internal void CompleteCollaboration(CollaborationReview review, bool[] selected, string output)
        {
            if (selected.Length != review.Conflicts.Length || review.Marks.Count != review.Decisions.Length)
                throw new InvalidOperationException(UiText.ConflictIncomplete);
            dynamic doc = Open(review.File, false);
            try
            {
                var reloaded = ReviewItems((object)doc, includePageNumbers: false, includeComments: false).ToArray();
                if (reloaded.Length != review.Marks.Count || !reloaded.Zip(review.Marks, (a, b) =>
                    a.Key == b.Key && a.ScopeStart == b.ScopeStart && a.ScopeEnd == b.ScopeEnd &&
                    a.RevisionType == b.RevisionType && a.RangeText == b.RangeText).All(equal => equal))
                    throw new InvalidOperationException(UiText.ConflictRangesChanged);
                foreach (var position in Enumerable.Range(0, reloaded.Length).OrderByDescending(i => reloaded[i].ScopeStart)
                    .ThenByDescending(i => reloaded[i].Index))
                {
                    var decision = review.Decisions[position];
                    if (decision == null) throw new InvalidOperationException(UiText.ConflictIncomplete);
                    var accept = decision.Conflict.HasValue ? selected[decision.Conflict.Value] : decision.Incoming;
                    ResolveReviewItem((object)doc, reloaded[position], accept);
                }
                if (HasDocumentRevisions((object)doc))
                    throw new InvalidOperationException(UiText.ConflictUnresolved);
                RestoreCollaborationComments(doc, review.Comments);
                doc.SaveAs2(FileName: output, FileFormat: 16, AddToRecentFiles: false);
            }
            finally { CloseReviewInput(doc); }
        }

        private List<CollaborationComment> ReadCollaborationComments(string path)
        {
            dynamic doc = Open(path, true, false);
            try
            {
                PrepareReviewInput((object)doc, false);
                return CaptureCollaborationComments(doc);
            }
            finally { CloseReviewInput(doc); }
        }

        private static List<CollaborationComment> CaptureCollaborationComments(dynamic doc)
        {
            var notes = new List<CollaborationComment>();
            for (var i = 1; i <= (int)doc.Comments.Count; i++)
            {
                dynamic note = doc.Comments[i], scope = note.Scope, story = scope.Duplicate;
                story.Expand(6); // wdStory
                var end = (int)story.End;
                var start = (int)story.Start;
                var anchor = (string)scope.Text ?? "";
                var before = scope.Duplicate;
                before.SetRange(Math.Max(start, (int)scope.Start - 48), scope.Start);
                var after = scope.Duplicate;
                after.SetRange(scope.End, Math.Min(end, (int)scope.End + 48));
                var span = Math.Max(1, end - start);
                var norm = Math.Max(0.0, Math.Min(1.0, ((int)scope.Start - start) / (double)span));
                notes.Add(new CollaborationComment { Author = note.Author, Initial = note.Initial, Date = note.Date,
                    Text = ((string)note.Range.Text ?? "").Trim(), Anchor = anchor, Before = before.Text ?? "",
                    After = after.Text ?? "", Resolved = CommentResolved(note), Story = ((int)scope.StoryType).ToString(),
                    NormalizedPosition = norm });
            }
            return notes;
        }

        private static bool SameComment(CollaborationComment left, CollaborationComment right)
        {
            return left.Author == right.Author && left.Text == right.Text && left.Anchor == right.Anchor && left.Story == right.Story;
        }

        private static void RestoreCollaborationComments(dynamic doc, List<CollaborationComment> required)
        {
            doc.TrackRevisions = false;
            List<CollaborationComment> existing = CaptureCollaborationComments(doc);
            var retained = new HashSet<int>();
            var additions = new List<Tuple<CollaborationComment, object>>();
            foreach (var expected in required)
            {
                // Prefer an existing native Word comment bookmark when it uniquely matches or its surrounding context matches,
                // avoiding unnecessary re-anchoring across complex field codes, formulas, or table cells.
                var directCandidates = Enumerable.Range(0, existing.Count)
                    .Where(n => !retained.Contains(n) && SameComment(existing[n], expected))
                    .ToArray();
                if (directCandidates.Length == 1 &&
                    (CommonSuffixLength(existing[directCandidates[0]].Before, expected.Before) > 0 ||
                     CommonPrefixLength(existing[directCandidates[0]].After, expected.After) > 0 ||
                     (String.IsNullOrEmpty(expected.Before) && String.IsNullOrEmpty(expected.After))))
                {
                    var keepIdx = directCandidates[0];
                    retained.Add(keepIdx);
                    if (expected.Resolved && !existing[keepIdx].Resolved) doc.Comments[keepIdx + 1].Done = true;
                    continue;
                }

                dynamic scope = FindCollaborationAnchor(doc, expected);
                var start = (int)scope.Start;
                var index = Enumerable.Range(0, existing.Count).Where(n =>
                    !retained.Contains(n) && SameComment(existing[n], expected) &&
                    (int)doc.Comments[n + 1].Scope.Start == start).DefaultIfEmpty(-1).First();
                if (index >= 0)
                {
                    retained.Add(index);
                    if (expected.Resolved && !existing[index].Resolved) doc.Comments[index + 1].Done = true;
                }
                else additions.Add(Tuple.Create(expected, (object)scope));
            }
            for (var i = existing.Count - 1; i >= 0; i--)
                if (!retained.Contains(i)) doc.Comments[i + 1].Delete();
            foreach (var addition in additions)
            {
                var expected = addition.Item1;
                dynamic note = doc.Comments.Add((dynamic)addition.Item2, expected.Text);
                note.Author = expected.Author;
                note.Initial = expected.Initial;
                if (expected.Resolved) note.Done = true;
            }
            List<CollaborationComment> actual = CaptureCollaborationComments(doc);
            if (actual.Count != required.Count ||
                required.Any(expected => !actual.Any(note => SameComment(expected, note) && (!expected.Resolved || note.Resolved))))
                throw new InvalidOperationException(UiText.ConflictCommentsLost);
        }

        private static bool IsCleanFindChar(char ch)
        {
            if (ch < 32) return false;
            if (ch == '/' || ch == '\uFFFC' || (ch >= '\uF000' && ch <= '\uF8FF')) return false;
            return true;
        }

        private static string ExtractSearchProbe(string text, bool preferEnd, out int offsetInText)
        {
            offsetInText = 0;
            if (String.IsNullOrEmpty(text)) return "";
            const int maxProbeLen = 96;
            var bestStart = -1;
            var bestLen = 0;
            var i = 0;
            while (i < text.Length)
            {
                while (i < text.Length && !IsCleanFindChar(text[i])) i++;
                var start = i;
                while (i < text.Length && IsCleanFindChar(text[i])) i++;
                var len = i - start;
                if (len <= 0) continue;
                if (preferEnd ? (len >= bestLen || len >= 16) : (len > bestLen))
                {
                    bestStart = start;
                    bestLen = len;
                }
            }
            if (bestLen <= 0) return "";
            if (bestLen > maxProbeLen)
            {
                if (preferEnd)
                {
                    bestStart += bestLen - maxProbeLen;
                }
                bestLen = maxProbeLen;
            }
            offsetInText = bestStart;
            return text.Substring(bestStart, bestLen);
        }

        private static string EscapeFindText(string probe)
        {
            return probe.Replace("^", "^^");
        }

        private static int CommonSuffixLength(string left, string right)
        {
            if (String.IsNullOrEmpty(left) || String.IsNullOrEmpty(right)) return 0;
            var limit = Math.Min(left.Length, right.Length);
            var matched = 0;
            while (matched < limit && left[left.Length - 1 - matched] == right[right.Length - 1 - matched])
                matched++;
            return matched;
        }

        private static int CommonPrefixLength(string left, string right)
        {
            if (String.IsNullOrEmpty(left) || String.IsNullOrEmpty(right)) return 0;
            var limit = Math.Min(left.Length, right.Length);
            var matched = 0;
            while (matched < limit && left[matched] == right[matched])
                matched++;
            return matched;
        }

        // Advances an end CP from `origin` until Range(origin, cp).Text has length `targetVisibleLen`,
        // using exponential galloping + binary search so hidden field instructions of any length (e.g. TOC/PAGEREF/REF)
        // are crossed in O(log FieldChars) steps.
        private static int AdvanceByVisibleLength(dynamic story, int storyEnd, int origin, int targetVisibleLen)
        {
            if (targetVisibleLen <= 0 || origin >= storyEnd) return Math.Min(storyEnd, origin);
            dynamic probe = story.Duplicate;
            var low = origin;
            var high = Math.Min(storyEnd, origin + targetVisibleLen);
            probe.SetRange(origin, high);
            var len = ((string)probe.Text ?? "").Length;
            var step = Math.Max(4, targetVisibleLen);
            while (len < targetVisibleLen && high < storyEnd)
            {
                low = high;
                step = Math.Min(storyEnd - high, step * 2);
                high += step;
                probe.SetRange(origin, high);
                len = ((string)probe.Text ?? "").Length;
            }
            if (len < targetVisibleLen) return high;

            // Binary search for the smallest CP where visible length >= targetVisibleLen
            while (low < high)
            {
                var mid = low + (high - low) / 2;
                probe.SetRange(origin, mid);
                if (((string)probe.Text ?? "").Length >= targetVisibleLen)
                    high = mid;
                else
                    low = mid + 1;
            }
            return low;
        }

        // Moves a start CP backwards from `origin` until Range(cp, origin).Text has length `targetVisibleLen`,
        // crossing any hidden field instructions via exponential galloping + binary search.
        private static int RetreatByVisibleLength(dynamic story, int storyStart, int origin, int targetVisibleLen)
        {
            if (targetVisibleLen <= 0 || origin <= storyStart) return Math.Max(storyStart, origin);
            dynamic probe = story.Duplicate;
            var high = origin;
            var low = Math.Max(storyStart, origin - targetVisibleLen);
            probe.SetRange(low, origin);
            var len = ((string)probe.Text ?? "").Length;
            var step = Math.Max(4, targetVisibleLen);
            while (len < targetVisibleLen && low > storyStart)
            {
                high = low;
                step = Math.Min(low - storyStart, step * 2);
                low -= step;
                probe.SetRange(low, origin);
                len = ((string)probe.Text ?? "").Length;
            }
            if (len < targetVisibleLen) return low;

            // Binary search for the largest CP where visible length >= targetVisibleLen
            while (low < high)
            {
                var mid = low + (high - low + 1) / 2;
                probe.SetRange(mid, origin);
                if (((string)probe.Text ?? "").Length >= targetVisibleLen)
                    low = mid;
                else
                    high = mid - 1;
            }
            return low;
        }

        // Expands [hitStart, hitEnd] (a verified Word CP range for a substring at probeOffset inside expectedAnchor)
        // to the full Word CP range whose visible Text equals expectedAnchor, jumping over any hidden field codes.
        private static object AlignAnchorRange(dynamic story, int storyStart, int storyEnd, int hitStart, int hitEnd,
            int probeOffset, int probeLength, string expectedAnchor)
        {
            var candStart = probeOffset > 0
                ? RetreatByVisibleLength(story, storyStart, hitStart, probeOffset)
                : hitStart;
            var candEnd = AdvanceByVisibleLength(story, storyEnd, candStart, expectedAnchor.Length);
            dynamic candidate = story.Duplicate;
            candidate.SetRange(candStart, candEnd);
            if (((string)candidate.Text ?? "") == expectedAnchor) return candidate;

            // When candStart sits adjacent to invisible field delimiters (0x13/0x14/0x15), check a tiny neighborhood.
            for (var delta = -2; delta <= 4; delta++)
            {
                if (delta == 0) continue;
                var s = candStart + delta;
                if (s < storyStart || s > storyEnd) continue;
                var e = AdvanceByVisibleLength(story, storyEnd, s, expectedAnchor.Length);
                candidate.SetRange(s, e);
                if (((string)candidate.Text ?? "") == expectedAnchor) return candidate;
            }
            return null;
        }

        private sealed class AnchorCandidate
        {
            internal int Score;
            internal double PositionDistance;
            internal object Range;
        }

        private static void ScoreAndCollectCandidate(dynamic story, int storyStart, int storyEnd, object rangeObj,
            CollaborationComment note, List<AnchorCandidate> candidates)
        {
            if (rangeObj == null) return;
            dynamic anchor = rangeObj;
            var cStart = (int)anchor.Start;
            var cEnd = (int)anchor.End;
            dynamic beforeRange = story.Duplicate;
            beforeRange.SetRange(Math.Max(storyStart, cStart - 64), cStart);
            var actualBefore = (string)beforeRange.Text ?? "";
            dynamic afterRange = story.Duplicate;
            afterRange.SetRange(cEnd, Math.Min(storyEnd, cEnd + 64));
            var actualAfter = (string)afterRange.Text ?? "";

            var suffixLen = CommonSuffixLength(actualBefore, note.Before);
            var prefixLen = CommonPrefixLength(actualAfter, note.After);
            var fullBefore = note.Before.Length == 0 || suffixLen >= Math.Min(note.Before.Length, 24);
            var fullAfter = note.After.Length == 0 || prefixLen >= Math.Min(note.After.Length, 24);
            if (note.Anchor.Length == 0 && !(fullBefore && fullAfter)) return;

            var score = suffixLen * 4 + prefixLen * 4 + (fullBefore ? 64 : 0) + (fullAfter ? 64 : 0);
            var norm = Math.Max(0.0, Math.Min(1.0, (cStart - storyStart) / (double)Math.Max(1, storyEnd - storyStart)));
            candidates.Add(new AnchorCandidate
            {
                Score = score,
                PositionDistance = Math.Abs(norm - note.NormalizedPosition),
                Range = rangeObj
            });
        }

        private static object FindCollaborationAnchor(dynamic doc, CollaborationComment note)
        {
            var candidates = new List<AnchorCandidate>();
            var anchorText = note.Anchor ?? "";
            int probeOffset;
            var anchorProbe = ExtractSearchProbe(anchorText, false, out probeOffset);
            var beforeProbeOffset = 0;
            var beforeProbe = anchorProbe.Length == 0 ? ExtractSearchProbe(note.Before ?? "", true, out beforeProbeOffset) : "";
            var afterProbeOffset = 0;
            var afterProbe = (anchorProbe.Length == 0 && beforeProbe.Length == 0) ? ExtractSearchProbe(note.After ?? "", false, out afterProbeOffset) : "";

            dynamic story = doc.StoryRanges[Int32.Parse(note.Story)];
            while (story != null)
            {
                var storyStart = (int)story.Start;
                var storyEnd = (int)story.End;
                if (anchorProbe.Length > 0)
                {
                    var searchFrom = storyStart;
                    var findText = EscapeFindText(anchorProbe);
                    while (searchFrom < storyEnd)
                    {
                        dynamic cursor = story.Duplicate;
                        cursor.SetRange(searchFrom, storyEnd);
                        dynamic find = cursor.Find;
                        find.ClearFormatting();
                        bool matched = (bool)find.Execute(FindText: findText, MatchCase: true, MatchWholeWord: false,
                            MatchWildcards: false, MatchSoundsLike: false, MatchAllWordForms: false,
                            Forward: true, Wrap: 0, Format: false);
                        if (!matched) break;
                        var hitStart = (int)cursor.Start;
                        var hitEnd = (int)cursor.End;
                        if (hitStart < searchFrom || hitStart >= storyEnd) break;
                        object aligned = (probeOffset == 0 && anchorProbe.Length == anchorText.Length && ((string)cursor.Text ?? "") == anchorText)
                            ? (object)cursor.Duplicate
                            : AlignAnchorRange(story, storyStart, storyEnd, hitStart, hitEnd, probeOffset, anchorProbe.Length, anchorText);
                        ScoreAndCollectCandidate(story, storyStart, storyEnd, aligned, note, candidates);
                        var nextPos = Math.Max(hitStart + 1, hitEnd);
                        if (nextPos <= searchFrom) break;
                        searchFrom = nextPos;
                    }
                }
                else if (beforeProbe.Length > 0 || afterProbe.Length > 0)
                {
                    var useBefore = beforeProbe.Length > 0;
                    var contextProbe = useBefore ? beforeProbe : afterProbe;
                    var searchFrom = storyStart;
                    var findText = EscapeFindText(contextProbe);
                    while (searchFrom < storyEnd)
                    {
                        dynamic cursor = story.Duplicate;
                        cursor.SetRange(searchFrom, storyEnd);
                        dynamic find = cursor.Find;
                        find.ClearFormatting();
                        bool matched = (bool)find.Execute(FindText: findText, MatchCase: true, MatchWholeWord: false,
                            MatchWildcards: false, MatchSoundsLike: false, MatchAllWordForms: false,
                            Forward: true, Wrap: 0, Format: false);
                        if (!matched) break;
                        var hitStart = (int)cursor.Start;
                        var hitEnd = (int)cursor.End;
                        if (hitStart < searchFrom || hitStart >= storyEnd) break;
                        int boundary;
                        if (useBefore)
                        {
                            var trailing = Math.Max(0, (note.Before ?? "").Length - beforeProbeOffset - beforeProbe.Length);
                            boundary = AdvanceByVisibleLength(story, storyEnd, hitEnd, trailing);
                            object aligned = AlignAnchorRange(story, storyStart, storyEnd, boundary, boundary, 0, 0, anchorText);
                            ScoreAndCollectCandidate(story, storyStart, storyEnd, aligned, note, candidates);
                        }
                        else
                        {
                            var leading = Math.Max(0, afterProbeOffset);
                            var afterStart = RetreatByVisibleLength(story, storyStart, hitStart, leading);
                            boundary = RetreatByVisibleLength(story, storyStart, afterStart, anchorText.Length);
                            object aligned = AlignAnchorRange(story, storyStart, storyEnd, boundary, boundary, 0, 0, anchorText);
                            ScoreAndCollectCandidate(story, storyStart, storyEnd, aligned, note, candidates);
                        }
                        var nextPos = Math.Max(hitStart + 1, hitEnd);
                        if (nextPos <= searchFrom) break;
                        searchFrom = nextPos;
                    }
                }

                // Paragraph-window fallback for pure-image, pure-OMML-equation, or field-heavy paragraphs
                // where Word's text Find skips non-text runs (e.g. an InlineShape paragraph "/\r" or OMath zone).
                if (candidates.Count == 0 && anchorText.Length > 0)
                {
                    try
                    {
                        dynamic paragraphs = story.Paragraphs;
                        var pTotal = (int)paragraphs.Count;
                        if (pTotal > 0)
                        {
                            var center = Math.Max(1, Math.Min(pTotal, (int)Math.Round(note.NormalizedPosition * pTotal)));
                            var radius = Math.Min(pTotal, 80);
                            var pLow = Math.Max(1, center - radius);
                            var pHigh = Math.Min(pTotal, center + radius);
                            for (var pIdx = pLow; pIdx <= pHigh; pIdx++)
                            {
                                dynamic pRange = paragraphs[pIdx].Range;
                                var pText = (string)pRange.Text ?? "";
                                if (pText == anchorText)
                                {
                                    ScoreAndCollectCandidate(story, storyStart, storyEnd, (object)pRange.Duplicate, note, candidates);
                                }
                                else if (pText.Contains(anchorText))
                                {
                                    var relIdx = pText.IndexOf(anchorText, StringComparison.Ordinal);
                                    var subStart = AdvanceByVisibleLength(story, storyEnd, (int)pRange.Start, relIdx);
                                    object aligned = AlignAnchorRange(story, storyStart, storyEnd, subStart, subStart, 0, 0, anchorText);
                                    ScoreAndCollectCandidate(story, storyStart, storyEnd, aligned, note, candidates);
                                }
                            }
                        }
                    }
                    catch { }
                }

                // Fallback for tiny mock/plain-text stories if Find returned nothing at all
                if (candidates.Count == 0)
                {
                    var body = (string)story.Text ?? "";
                    for (var offset = body.IndexOf(anchorText, StringComparison.Ordinal); offset >= 0 && offset <= body.Length;
                        offset = offset == body.Length ? -1 : body.IndexOf(anchorText, offset + 1, StringComparison.Ordinal))
                    {
                        var end = offset + anchorText.Length;
                        dynamic anchor = story.Duplicate;
                        anchor.SetRange(storyStart + offset, storyStart + end);
                        if (((string)anchor.Text ?? "") == anchorText)
                            ScoreAndCollectCandidate(story, storyStart, storyEnd, (object)anchor, note, candidates);
                    }
                }
                story = story.NextStoryRange;
            }
            if (candidates.Count > 0)
            {
                var bestScore = candidates.Max(item => item.Score);
                var top = candidates.Where(item => item.Score == bestScore).ToArray();
                if (top.Length == 1) return top[0].Range;
                if (bestScore > 0 || anchorText.Length >= 2)
                {
                    var ordered = top.OrderBy(item => item.PositionDistance).ToArray();
                    if (ordered.Length >= 2 && Math.Abs(ordered[0].PositionDistance - ordered[1].PositionDistance) > 0.002)
                        return ordered[0].Range;
                }
            }
            throw new InvalidOperationException(UiText.Format(UiText.ConflictCommentNotFound, note.Author));
        }
    }
}
