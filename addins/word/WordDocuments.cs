using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

namespace WordGit
{
    internal static class AppPaths
    {
        public static readonly string Root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "WordGit");
        public static readonly string Repositories = Path.Combine(Root, "repositories");
        public static readonly string Sessions = Path.Combine(Root, "sessions");
        public static readonly string LogFile = Path.Combine(Root, "logs", "wordgit.log");
        public static string NewSession()
        {
            return Directory.CreateDirectory(Path.Combine(Sessions, Guid.NewGuid().ToString("N"))).FullName;
        }

        internal static bool IsSessionFile(string path)
        {
            if (String.IsNullOrEmpty(path)) return false;
            var normalized = path.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
            if (normalized.StartsWith(Sessions + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                return true;
            var activeSessions = Path.Combine(ServiceClient.Root, "sessions") + Path.DirectorySeparatorChar;
            return normalized.StartsWith(activeSessions, StringComparison.OrdinalIgnoreCase);
        }

        public static int CleanSessions(int days) { return CleanSessions(Sessions, days); }

        internal static int CleanSessions(string sessionsRoot, int days)
        {
            var removed = 0;
            var cutoff = DateTime.UtcNow.AddDays(-days);
            try
            {
                foreach (var folder in Directory.GetDirectories(sessionsRoot))
                {
                    try
                    {
                        if (Directory.GetLastWriteTimeUtc(folder) >= cutoff) continue;
                        if (Directory.GetFiles(folder, "*.wordgit", SearchOption.AllDirectories).Length > 0) continue;
                        Directory.Delete(folder, true);
                        removed++;
                    }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
            return removed;
        }

        public static void LogError(string message) { AppendLog(LogFile, message); }

        // The profile folder carries the Windows user name; logs are meant to be shareable in bug reports.
        internal static string Redact(string message)
        {
            var profile = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            if (String.IsNullOrEmpty(profile) || message == null) return message;
            var result = new System.Text.StringBuilder();
            var index = 0;
            for (;;)
            {
                var found = message.IndexOf(profile, index, StringComparison.OrdinalIgnoreCase);
                if (found < 0) break;
                result.Append(message, index, found - index).Append("%USERPROFILE%");
                index = found + profile.Length;
            }
            return result.Append(message, index, message.Length - index).ToString();
        }

        internal static void AppendLog(string file, string message)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file));
                if (File.Exists(file) && new FileInfo(file).Length > 1024 * 1024)
                {
                    var rolled = file + ".1";
                    try { if (File.Exists(rolled)) File.Delete(rolled); } catch (IOException) { }
                    File.Move(file, rolled);
                }
                File.AppendAllText(file, "[" + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "] " + Redact(message) + Environment.NewLine,
                    new System.Text.UTF8Encoding(false));
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }
    }

    internal sealed class DocumentComment
    {
        public int Index, Page, ScopeStart;
        public string Author, Text, ScopeText;
        public DateTime Date;
        public bool Resolved;
        public string Caption { get { return Page > 0 ? Author + " · " + UiText.Format(UiText.ReviewPage, Page) : Author; } }
    }

    internal sealed class DocumentReviewItem
    {
        public DocumentComment Comment;
        public int Index, Page, ScopeStart, ScopeEnd, StoryType, StoryIndex, RevisionType;
        public string Author, Text, RangeText, RevisionFormat;
        public DateTime Date;
        public bool IsComment { get { return Comment != null; } }
        public string Kind
        {
            get
            {
                if (IsComment) return UiText.ReviewComment;
                switch (RevisionType)
                {
                    case 1: return UiText.RevisionAdded;
                    case 2: return UiText.RevisionDeleted;
                    case 3: case 4: case 8: case 10: case 11: case 12: case 13: return UiText.RevisionFormat;
                    case 5: return UiText.RevisionField;
                    case 6: case 7: case 20: case 21: return UiText.RevisionConflict;
                    case 9: return UiText.RevisionReplaced;
                    case 14: return UiText.RevisionMovedFrom;
                    case 15: return UiText.RevisionMovedTo;
                    case 16: return UiText.RevisionCellAdded;
                    case 17: return UiText.RevisionCellDeleted;
                    case 18: case 19: return UiText.RevisionCellChanged;
                    default: return UiText.ReviewRevision;
                }
            }
        }
        public string Caption { get { return Page > 0 ? Kind + " · " + Author + " · " + UiText.Format(UiText.ReviewPage, Page) : Kind + " · " + Author; } }
        public string Key { get { return (IsComment ? "comment" : "revision") + ":" + StoryType + ":" + StoryIndex + ":" + Index; } }

        public static DocumentReviewItem ForComment(DocumentComment comment)
        {
            return new DocumentReviewItem { Comment = comment, Index = comment.Index, Page = comment.Page,
                ScopeStart = comment.ScopeStart, StoryType = 1, Author = comment.Author, Text = comment.Text };
        }
    }

    // The kernel's working-copy lines of a saved file, read again only after the file changed on disk
    // or when the last read is older than Refresh (the uncommitted-work reminder depends on time).
    // While Word holds unsaved edits, Unsaved() asks with "unsaved" at most once per Refresh.
    internal sealed class WorkingCopy
    {
        internal static readonly TimeSpan Refresh = TimeSpan.FromMinutes(5);
        private readonly string path;
        private readonly Func<bool, WorkingView> readState;
        private DateTime modified, created, read, unsavedRead;
        private long length = -1;
        private WorkingView cached, unsavedCached;

        public WorkingCopy(string path, Func<WorkingView> readState) : this(path, unsaved => readState()) { }

        public WorkingCopy(string path, Func<bool, WorkingView> readState)
        {
            this.path = path;
            this.readState = readState;
        }

        internal void Seed(WorkingView initial, long size, DateTime lastWriteUtc, DateTime creationUtc)
        {
            if (initial == null || size < 0) return;
            cached = initial;
            length = size;
            modified = lastWriteUtc;
            created = creationUtc;
            read = DateTime.UtcNow;
        }

        public WorkingView State()
        {
            var file = new FileInfo(path);
            var size = file.Length;
            var lastWrite = file.LastWriteTimeUtc;
            var creation = file.CreationTimeUtc;
            if (size == length && lastWrite == modified && creation == created && DateTime.UtcNow - read < Refresh)
                return cached;

            // Capture the stamp before the service read so a save during that read is checked again.
            cached = readState(false);
            length = size;
            modified = lastWrite;
            created = creation;
            read = DateTime.UtcNow;
            return cached;
        }

        public WorkingView Unsaved()
        {
            if (unsavedCached != null && DateTime.UtcNow - unsavedRead < Refresh) return unsavedCached;
            unsavedCached = readState(true);
            unsavedRead = DateTime.UtcNow;
            return unsavedCached;
        }
    }

    internal sealed partial class WordDocuments
    {
        private readonly dynamic word;

        public WordDocuments(object application)
        {
            word = application;
        }
        public IWin32Window Owner
        {
            get { return word.Windows.Count == 0 ? null : DialogPlacement.RootOwner(new WordWindow(new IntPtr((int)word.ActiveWindow.Hwnd))); }
        }

        public object Current()
        {
            if (word.Documents.Count == 0) throw new InvalidOperationException(UiText.DocumentOpenDocxFirst);
            return word.ActiveDocument;
        }

        internal static void Release(object value)
        {
            if (value != null && Marshal.IsComObject(value))
                try { Marshal.ReleaseComObject(value); }
                catch (ArgumentException) { }
        }

        private static object RequireReviewObject(object value, string part)
        {
            if (value == null) throw new InvalidOperationException(UiText.Format(UiText.DocumentNotReturned, part));
            return value;
        }

        internal const int MaxPaneRevisions = 80;
        internal const int MaxPaneComments = 80;
        private const int MaxPaneCollectionScan = 400;
        private const int AutoLiveDiffCharLimit = 60000;
        private const int AutoLiveDiffImageLimit = 15;

        private static int SafeCollectionCount(Func<object> getter)
        {
            object collection = null;
            try
            {
                collection = getter();
                return collection == null ? 0 : (int)((dynamic)collection).Count;
            }
            catch (COMException) { return -1; }
            catch (InvalidComObjectException) { return -1; }
            finally { Release(collection); }
        }

        internal static LiveDiffProbe ProbeLiveDiff(object value, string path)
        {
            if (value == null) return new LiveDiffProbe();
            dynamic document = value;
            object content = null, paragraphs = null, comments = null, revisions = null, shapes = null, tables = null;
            try
            {
                var saved = (bool)document.Saved;
                content = (object)document.Content;
                var charEnd = content == null ? 0 : (int)((dynamic)content).End;
                paragraphs = (object)document.Paragraphs;
                var paraCount = paragraphs == null ? 0 : (int)((dynamic)paragraphs).Count;
                comments = (object)document.Comments;
                var commentCount = comments == null ? 0 : (int)((dynamic)comments).Count;
                revisions = (object)document.Revisions;
                var revCount = revisions == null ? 0 : (int)((dynamic)revisions).Count;
                shapes = (object)document.InlineShapes;
                var shapeCount = shapes == null ? 0 : (int)((dynamic)shapes).Count;
                tables = (object)document.Tables;
                var tableCount = tables == null ? 0 : (int)((dynamic)tables).Count;
                var floatingCount = SafeCollectionCount(() => (object)document.Shapes);
                var fieldCount = SafeCollectionCount(() => (object)document.Fields);
                var footnoteCount = SafeCollectionCount(() => (object)document.Footnotes);
                var endnoteCount = SafeCollectionCount(() => (object)document.Endnotes);
                var sectionCount = SafeCollectionCount(() => (object)document.Sections);
                var totalShapes = shapeCount + Math.Max(0, floatingCount);
                var heavy = charEnd > AutoLiveDiffCharLimit || totalShapes > AutoLiveDiffImageLimit;
                long diskTicks = 0, diskLen = 0;
                if (saved && !String.IsNullOrEmpty(path) && File.Exists(path))
                {
                    var info = new FileInfo(path);
                    diskTicks = info.LastWriteTimeUtc.Ticks;
                    diskLen = info.Length;
                }
                var sig = (saved ? "S:" : "U:") + charEnd + ":" + paraCount + ":" + commentCount + ":" +
                    revCount + ":" + shapeCount + ":" + floatingCount + ":" + tableCount + ":" +
                    fieldCount + ":" + footnoteCount + ":" + endnoteCount + ":" + sectionCount + ":" +
                    diskTicks + ":" + diskLen;
                return new LiveDiffProbe
                {
                    Available = true,
                    Saved = saved,
                    HeavyForAutoXml = heavy,
                    Signature = sig
                };
            }
            catch (COMException) { return new LiveDiffProbe(); }
            catch (InvalidComObjectException) { return new LiveDiffProbe(); }
            finally
            {
                Release(tables); Release(shapes); Release(revisions);
                Release(comments); Release(paragraphs); Release(content);
            }
        }
        private const int FastPageNumberItemLimit = 24;
        private const int FastPageNumberCharLimit = 40000;
        private const int FastPageNumberImageLimit = 12;
        private const int FastPageNumberFieldLimit = 80;
        private const int MaxPreviewDisplayChars = 240;

        private static bool ShouldQueryPageNumbers(dynamic document, int totalItems)
        {
            if (totalItems <= 0 || totalItems > FastPageNumberItemLimit) return false;
            dynamic content = null, shapes = null, fields = null;
            try
            {
                content = (object)document.Content;
                if (content != null && (int)content.End > FastPageNumberCharLimit) return false;
                shapes = (object)document.InlineShapes;
                if (shapes != null && (int)shapes.Count > FastPageNumberImageLimit) return false;
                fields = (object)document.Fields;
                if (fields != null && (int)fields.Count > FastPageNumberFieldLimit) return false;
                return true;
            }
            catch (COMException) { return false; }
            catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return true; }
            finally { Release(fields); Release(shapes); Release(content); }
        }

        private static bool IsFormatRevisionType(int revisionType)
        {
            return revisionType == 3 || revisionType == 4 || revisionType == 8 ||
                (revisionType >= 10 && revisionType <= 13);
        }

        private static string FormatDisplaySnippet(string text)
        {
            if (String.IsNullOrWhiteSpace(text)) return "";
            var trimmed = text.Trim();
            return trimmed.Length <= MaxPreviewDisplayChars ? trimmed : trimmed.Substring(0, MaxPreviewDisplayChars) + "…";
        }

        public static List<DocumentComment> Comments(object value, bool includeReviewStatus = false, bool? includePageNumbers = null,
            int maxComments = 0, bool excludeResolved = false)
        {
            dynamic document = RequireReviewObject(value, UiText.WordObjectDocument);
            var result = new List<DocumentComment>();
            dynamic all = RequireReviewObject((object)document.Comments, UiText.WordObjectCommentList);
            try
            {
                var total = (int)all.Count;
                if (total <= 0) return result;
                var queryPages = includePageNumbers.HasValue ? includePageNumbers.Value : ShouldQueryPageNumbers(document, total);
                var scanCeiling = maxComments > 0 ? Math.Max(maxComments * 5, MaxPaneCollectionScan) : 0;
                var index = 0;
                foreach (object rawComment in all)
                {
                    if ((maxComments > 0 && result.Count >= maxComments) || (scanCeiling > 0 && index >= scanCeiling))
                    {
                        Release(rawComment);
                        break;
                    }
                    index++;
                    dynamic comment = null, scope = null, range = null;
                    try
                    {
                        comment = RequireReviewObject(rawComment, UiText.WordObjectComment);
                        var resolved = (includeReviewStatus || excludeResolved) && CommentResolved(comment);
                        if (excludeResolved && resolved) continue;
                        scope = RequireReviewObject((object)comment.Scope, UiText.WordObjectCommentAnchor);
                        range = RequireReviewObject((object)comment.Range, UiText.WordObjectCommentContent);
                        result.Add(new DocumentComment
                        {
                            Index = index, Author = (string)comment.Author, Text = FormatDisplaySnippet((string)range.Text),
                            ScopeStart = (int)scope.Start, Page = queryPages ? (int)scope.Information[3] : 0,
                            ScopeText = includeReviewStatus ? ((string)scope.Text ?? "").Trim() : null,
                            Date = includeReviewStatus ? (DateTime)comment.Date : default(DateTime),
                            Resolved = includeReviewStatus && resolved
                        });
                    }
                    finally { Release(range); Release(scope); Release(comment); }
                }
            }
            finally { Release(all); }
            return result;
        }

        private static bool CommentResolved(dynamic comment)
        {
            try { return (bool)comment.Done; }
            catch (COMException) { return false; }
            catch (Microsoft.CSharp.RuntimeBinder.RuntimeBinderException) { return false; }
        }

        internal static int DocumentCommentCount(object value)
        {
            dynamic document = RequireReviewObject(value, UiText.WordObjectDocument);
            dynamic comments = RequireReviewObject((object)document.Comments, UiText.WordObjectCommentList);
            try { return (int)comments.Count; }
            finally { Release(comments); }
        }

        internal static int DocumentRevisionCount(object value)
        {
            dynamic document = RequireReviewObject(value, UiText.WordObjectDocument);
            dynamic revisions = RequireReviewObject((object)document.Revisions, UiText.WordObjectRevisionList);
            try { return (int)revisions.Count; }
            finally { Release(revisions); }
        }

        internal static bool HasDocumentRevisions(object value)
        {
            return DocumentRevisionCount(value) > 0;
        }

        // Changes whenever comments or revisions are added/removed, or (for up to 40 comments)
        // when comment text or resolved state changes. Uses O(1) collection counts on large docs.
        public static string ReviewSignature(object value)
        {
            dynamic document = RequireReviewObject(value, UiText.WordObjectDocument);
            dynamic comments = null, revisions = null;
            try
            {
                comments = RequireReviewObject((object)document.Comments, UiText.WordObjectCommentList);
                revisions = RequireReviewObject((object)document.Revisions, UiText.WordObjectRevisionList);
                var commentCount = (int)comments.Count;
                var revisionCount = (int)revisions.Count;
                if (commentCount == 0 || commentCount > 40)
                    return commentCount + ":" + revisionCount;
                unchecked
                {
                    var hash = 17;
                    for (var i = 1; i <= commentCount; i++)
                    {
                        dynamic comment = null;
                        dynamic range = null;
                        try
                        {
                            comment = comments[i];
                            var done = false;
                            try { done = (bool)comment.Done; } catch { }
                            var text = "";
                            try
                            {
                                range = (object)comment.Range;
                                text = (string)range.Text ?? "";
                            }
                            catch { }
                            hash = hash * 31 + (done ? 1 : 0);
                            hash = hash * 31 + text.GetHashCode();
                        }
                        finally { Release(range); Release(comment); }
                    }
                    return commentCount + ":" + revisionCount + ":" + hash;
                }
            }
            finally { Release(revisions); Release(comments); }
        }

        public void GoToComment(object value, DocumentComment selected)
        {
            dynamic document = value;
            if (selected.Index > (int)document.Comments.Count)
                throw new InvalidOperationException(UiText.DocumentCommentsChanged);
            dynamic comment = document.Comments[selected.Index];
            if (FormatDisplaySnippet((string)comment.Range.Text) != selected.Text || (string)comment.Author != selected.Author)
                throw new InvalidOperationException(UiText.DocumentCommentsChanged);
            ActivateIfNeeded(value);
            dynamic scope = comment.Scope;
            scope.Select();
            ScrollRangeIntoView(scope);
        }

        internal void ScrollRangeIntoView(object range)
        {
            try { word.ActiveWindow.ScrollIntoView(range, true); } catch (COMException) { }
        }

        public static List<DocumentReviewItem> ReviewItems(object value, bool includeResolvedComments = true, bool includeRevisionDates = false,
            bool? includePageNumbers = null, int maxRevisions = 0, bool includeComments = true, int maxComments = 0)
        {
            dynamic document = RequireReviewObject(value, UiText.WordObjectDocument);
            var result = new List<DocumentReviewItem>();
            var commentCount = includeComments ? DocumentCommentCount(value) : 0;
            var approxRevisions = DocumentRevisionCount(value);
            var queryPages = includePageNumbers.HasValue ? includePageNumbers.Value :
                ShouldQueryPageNumbers(document, commentCount + approxRevisions);
            if (includeComments && commentCount > 0)
            {
                foreach (var comment in Comments(value, !includeResolvedComments, queryPages, maxComments, !includeResolvedComments))
                    result.Add(DocumentReviewItem.ForComment(comment));
            }
            if (approxRevisions <= 0) return result;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            var collectedRevisions = 0;
            var revisionScanCeiling = maxRevisions > 0 ? Math.Max(maxRevisions * 5, MaxPaneCollectionScan) : 0;
            // Iterate Document.Revisions directly in a single O(R) pass across all stories instead of
            // walking Document.StoryRanges (where each Range.Revisions scan re-traverses the piece table).
            dynamic docRevisions = RequireReviewObject((object)document.Revisions, UiText.WordObjectRevisionList);
            try
            {
                var index = 0;
                foreach (object rawChange in docRevisions)
                {
                    if ((maxRevisions > 0 && collectedRevisions >= maxRevisions) ||
                        (revisionScanCeiling > 0 && index >= revisionScanCeiling))
                    {
                        Release(rawChange);
                        break;
                    }
                    index++;
                    dynamic change = null, scope = null, anchor = null;
                    try
                    {
                        change = RequireReviewObject(rawChange, UiText.WordObjectRevision);
                        scope = RequireReviewObject((object)change.Range, UiText.WordObjectRevisionPosition);
                        var storyType = (int)scope.StoryType;
                        if (storyType == 4) continue; // Comment text is already represented by the comment entry.
                        var revType = (int)change.Type;
                        var page = 0;
                        if (queryPages)
                        {
                            anchor = RequireReviewObject((object)scope.Duplicate, UiText.WordObjectRevisionAnchor);
                            anchor.Collapse(1);
                            page = (int)anchor.Information[3];
                        }
                        var text = (string)scope.Text ?? "";
                        var format = IsFormatRevisionType(revType) ? ((string)change.FormatDescription ?? "") : "";
                        var previewText = FormatDisplaySnippet(text);
                        var description = String.IsNullOrWhiteSpace(format) ? previewText :
                            (String.IsNullOrEmpty(previewText) ? format.Trim() : format.Trim() + Environment.NewLine + previewText);
                        var entry = new DocumentReviewItem { Index = index, Page = page,
                            ScopeStart = (int)scope.Start, ScopeEnd = (int)scope.End, StoryType = storyType, StoryIndex = 0,
                            RevisionType = revType, Author = (string)change.Author, RangeText = text,
                            Date = includeRevisionDates ? (DateTime)change.Date : default(DateTime), RevisionFormat = format,
                            Text = String.IsNullOrWhiteSpace(description) ? UiText.RevisionStructural : description };
                        if (seen.Add(entry.Key))
                        {
                            result.Add(entry);
                            collectedRevisions++;
                        }
                    }
                    finally { Release(anchor); Release(scope); Release(change); }
                }
            }
            finally { Release(docRevisions); }
            return result;
        }

        public void GoToReviewItem(object value, DocumentReviewItem selected)
        {
            if (selected.IsComment) { GoToComment(value, selected.Comment); return; }
            dynamic change = FindRevision(value, selected);
            ActivateIfNeeded(value);
            word.ActiveWindow.View.ShowRevisionsAndComments = true;
            dynamic scope = change.Range;
            scope.Select();
            word.ActiveWindow.ScrollIntoView(scope, true);
        }

        private static bool MatchesRevision(dynamic change, DocumentReviewItem selected, bool exactRange)
        {
            dynamic scope = null;
            try
            {
                if ((int)change.Type != selected.RevisionType || (string)change.Author != selected.Author)
                    return false;
                scope = change.Range;
                if ((int)scope.StoryType != selected.StoryType)
                    return false;
                if (((string)scope.Text ?? "") != selected.RangeText)
                    return false;
                return !exactRange || ((int)scope.Start == selected.ScopeStart && (int)scope.End == selected.ScopeEnd);
            }
            finally { Release(scope); }
        }

        private static object FindRevision(object value, DocumentReviewItem selected)
        {
            if (selected == null || selected.IsComment)
                throw new InvalidOperationException(UiText.DocumentSelectRevision);
            dynamic document = value;
            dynamic revisions = RequireReviewObject((object)document.Revisions, UiText.WordObjectRevisionList);
            if (selected.Index >= 1)
            {
                dynamic direct = null;
                try { direct = revisions[selected.Index]; }
                catch (COMException) { direct = null; }
                catch (ArgumentOutOfRangeException) { direct = null; }
                if (direct != null)
                {
                    if (MatchesRevision(direct, selected, true)) return direct;
                    Release((object)direct);
                }
            }
            object best = null;
            var bestDistance = Int32.MaxValue;
            foreach (object raw in revisions)
            {
                dynamic candidate = raw;
                if (MatchesRevision(candidate, selected, false))
                {
                    var distance = Math.Abs((int)candidate.Range.Start - selected.ScopeStart);
                    if (distance < bestDistance)
                    {
                        if (best != null) Release(best);
                        best = raw;
                        bestDistance = distance;
                    }
                    else Release(raw);
                }
                else Release(raw);
            }
            if (best != null) return best;
            throw new InvalidOperationException(UiText.RevisionStale);
        }

        public void ResolveReviewItem(object value, DocumentReviewItem selected, bool accept)
        {
            dynamic document = value;
            if ((bool)document.ReadOnly)
                throw new InvalidOperationException(UiText.RevisionReadOnly);
            dynamic change = FindRevision(value, selected);
            ActivateIfNeeded(value);
            if (accept) change.Accept();
            else change.Reject();
        }

        internal void ActivateIfNeeded(object document)
        {
            if (word.Windows.Count == 0 || !ReferenceEquals((object)word.ActiveDocument, document))
                ((dynamic)document).Activate();
        }

        public static string LocalPath(object value, bool allowSave = false)
        {
            dynamic doc = value;
            if (String.IsNullOrEmpty((string)doc.Path) && allowSave) doc.Save();
            var filename = (string)doc.FullName;
            if (String.IsNullOrEmpty((string)doc.Path)) throw new InvalidOperationException(UiText.DocumentSaveAsDocxFirst);
            if (filename.Contains("://") || !Path.IsPathRooted(filename))
                throw new InvalidOperationException(UiText.DocumentNeedLocal);
            if (!String.Equals(Path.GetExtension(filename), ".docx", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(UiText.DocumentDocxOnlyWord);
            return Path.GetFullPath(filename);
        }

        public static string SaveDocument(object value)
        {
            dynamic doc = value;
            var path = LocalPath(value, true);
            if (!(bool)doc.Saved)
            {
                if ((bool)doc.ReadOnly) throw new InvalidOperationException(UiText.DocumentReadOnlySave);
                doc.Save();
            }
            if (!(bool)doc.Saved) throw new InvalidOperationException(UiText.DocumentWordNotSaved);
            return path;
        }

        public static string FileChecksum(string path)
        {
            using (var sha = SHA256.Create())
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                return Hex(sha.ComputeHash(stream));
        }

        private static string Hex(byte[] bytes)
        {
            var text = new StringBuilder(bytes.Length * 2);
            foreach (var value in bytes) text.Append(value.ToString("x2", CultureInfo.InvariantCulture));
            return text.ToString();
        }

        public object Open(string path, bool readOnly, bool visible = true)
        {
            return word.Documents.Open(FileName: path, ConfirmConversions: false, ReadOnly: readOnly,
                AddToRecentFiles: false, Visible: visible);
        }

        public object ReviewFiles(string original, string revised, bool merge, string author = null, bool collaboration = false)
        {
            var folder = AppPaths.NewSession();
            var leftFile = Path.Combine(folder, "基准版本.docx");
            var rightFile = Path.Combine(folder, "修订版本.docx");
            CopyShared(original, leftFile);
            CopyShared(revised, rightFile);
            return ReviewStaged(folder, leftFile, rightFile, merge, author, collaboration);
        }

        /// Compares a revision the kernel already extracted with the unsaved or saved current draft.
        internal object CompareSnapshot(string original, string currentSnapshot)
        {
            var folder = Path.GetDirectoryName(currentSnapshot);
            var leftFile = Path.Combine(folder, "基准版本.docx");
            try
            {
                CopyShared(original, leftFile);
                return ReviewStaged(folder, leftFile, currentSnapshot, false, null);
            }
            finally { TryRemove(currentSnapshot); }
        }

        internal static string CaptureComparisonSource(object current, string folder)
        {
            dynamic document = current;
            string rightFile;
            if ((bool)document.Saved && !String.IsNullOrEmpty((string)document.Path))
            {
                // The saved file is the current draft; copying it avoids materialising the whole
                // document (images included) as one WordOpenXML string.
                rightFile = Path.Combine(folder, "当前稿.docx");
                CopyShared(LocalPath(current), rightFile);
            }
            else
            {
                rightFile = Path.Combine(folder, "当前稿.xml");
                WriteOpenXmlStream((string)document.WordOpenXML, rightFile);
            }
            return rightFile;
        }

        internal static void WriteOpenXmlStream(string xml, string destination)
        {
            const int chunkChars = 32768;
            using (var stream = new FileStream(destination, FileMode.Create, FileAccess.Write, FileShare.None, 65536))
            using (var writer = new StreamWriter(stream, new System.Text.UTF8Encoding(false), 65536))
            {
                if (!String.IsNullOrEmpty(xml))
                {
                    for (var offset = 0; offset < xml.Length; offset += chunkChars)
                        writer.Write(xml.ToCharArray(offset, Math.Min(chunkChars, xml.Length - offset)));
                }
            }
        }

        internal void BuildVersionReviewFile(string original, string revised, string snapshot, bool merge, string output)
        {
            var review = snapshot == null ? ReviewFiles(original, revised, merge) : CompareSnapshot(original, snapshot);
            SaveReviewToFile(review, output);
        }

        // Runs a read-only comparison inside the current Word process without spawning a second
        // WINWORD.EXE (QuietWord). Both inputs are disposable copies in the kernel's session folder:
        // they are opened hidden, stripped of existing revisions if any, compared into a new
        // document, saved directly at `resultPath` while still open, and closed before returning.
        internal object CompareToSessionFile(string originalFile, string revisedFile, string resultPath, string author = null)
        {
            dynamic left = null, right = null, result = null;
            var screenUpdating = (bool)word.ScreenUpdating;
            word.ScreenUpdating = false;
            var succeeded = false;
            try
            {
                left = Open(originalFile, false, false);
                right = Open(revisedFile, false, false);
                ClearInputRevisions(left);
                ClearInputRevisions(right);
                try
                {
                    result = RunNativeCompare(left, right, author);
                }
                catch (COMException)
                {
                    PrepareReviewInput((object)left, false);
                    PrepareReviewInput((object)right, false);
                    result = RunNativeCompare(left, right, author);
                }
                if (result == null) throw new InvalidOperationException(UiText.DocumentNoRevisionDraft);
                if (!String.IsNullOrEmpty(resultPath))
                    result.SaveAs2(FileName: resultPath, FileFormat: 16, AddToRecentFiles: false);
                succeeded = true;
                return (object)result;
            }
            finally
            {
                if (!succeeded && result != null)
                {
                    CloseReviewInput((object)result);
                    Release((object)result);
                }
                if (right != null)
                {
                    CloseReviewInput((object)right);
                    Release((object)right);
                }
                if (left != null)
                {
                    CloseReviewInput((object)left);
                    Release((object)left);
                }
                word.ScreenUpdating = screenUpdating;
                TryRemove(originalFile);
                TryRemove(revisedFile);
            }
        }

        internal void EnsureVisibleAndActive(object document)
        {
            if (document == null) return;
            dynamic windows = null;
            try
            {
                windows = ((dynamic)document).Windows;
                if (windows != null && (int)windows.Count > 0)
                {
                    dynamic first = windows[1];
                    try
                    {
                        if (!(bool)first.Visible) first.Visible = true;
                    }
                    finally { Release((object)first); }
                }
            }
            catch (COMException) { }
            finally { Release((object)windows); }
            ActivateIfNeeded(document);
        }

        private object RunNativeCompare(dynamic left, dynamic right, string author)
        {
            return word.CompareDocuments(OriginalDocument: left, RevisedDocument: right, Destination: 2,
                CompareFormatting: true, CompareTables: true, CompareHeaders: true, CompareFootnotes: true,
                CompareTextboxes: true, CompareFields: true, CompareComments: true, CompareMoves: true,
                Granularity: 1, RevisedAuthor: String.IsNullOrEmpty(author) ? "WordGit" : author,
                IgnoreAllComparisonWarnings: true);
        }

        private void ClearInputRevisions(dynamic document)
        {
            if (document == null) return;
            document.TrackRevisions = false;
            if ((int)document.Revisions.Count > 0)
            {
                try { document.AcceptAllRevisions(); }
                catch (COMException)
                {
                    document.Windows[1].Visible = true;
                    ActivateIfNeeded((object)document);
                    document.AcceptAllRevisions();
                }
            }
        }

        private static void CopyShared(string source, string destination)
        {
            using (var input = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            using (var output = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                input.CopyTo(output);
        }

        private object ReviewStaged(string folder, string leftFile, string rightFile, bool merge, string author, bool collaboration = false)
        {
            dynamic left = null, right = null;
            var screenUpdating = (bool)word.ScreenUpdating;
            word.ScreenUpdating = false;
            try
            {
                left = Open(leftFile, false, false);
                right = Open(rightFile, false, false);
                PrepareReviewInput((object)left, merge);
                PrepareReviewInput((object)right, merge);
                dynamic result;
                if (merge)
                    result = word.MergeDocuments(OriginalDocument: left, RevisedDocument: right, Destination: 2,
                        CompareFormatting: true, CompareTables: true, CompareHeaders: true, CompareFootnotes: true,
                        CompareTextboxes: true, CompareFields: true, CompareComments: true, FormatFrom: 0);
                else
                    result = word.CompareDocuments(OriginalDocument: left, RevisedDocument: right, Destination: 2,
                        CompareFormatting: true, CompareTables: true, CompareHeaders: true, CompareFootnotes: true,
                        CompareTextboxes: true, CompareFields: true, CompareComments: !collaboration, CompareMoves: !collaboration,
                        Granularity: collaboration ? 0 : 1, RevisedAuthor: author ?? "WordGit",
                        IgnoreAllComparisonWarnings: true);
                if (result == null) throw new InvalidOperationException(UiText.DocumentNoRevisionDraft);
                ActivateIfNeeded((object)result);
                return result;
            }
            finally
            {
                CloseReviewInput(right);
                CloseReviewInput(left);
                word.ScreenUpdating = screenUpdating;
                TryRemove(leftFile);
                TryRemove(rightFile);
                try { Directory.Delete(folder); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        private void PrepareReviewInput(object value, bool merge)
        {
            dynamic document = value;
            // Word needs active input windows on its isolated desktop.
            document.Windows[1].Visible = true;
            ActivateIfNeeded(value);
            if (!merge)
            {
                document.TrackRevisions = false;
                document.AcceptAllRevisions();
            }
        }

        public object ReviewBranchFiles(MergePlan plan, Action<string> reportProgress = null)
        {
            if (plan.SubmittedBase != null)
                return ReviewRepeatedReturn(plan, reportProgress);
            var resolvedComments = ReviewCommentStatus.DesiredResolvedForMerge(plan.Basis, plan.Target, plan.Incoming);
            object result = null;
            try
            {
                if (plan.BasisIsTarget)
                {
                    if (reportProgress != null) reportProgress(UiText.MergeStepBranchCombine);
                    result = ReviewFiles(plan.Target, plan.Incoming, true);
                }
                else
                {
                    var folder = AppPaths.NewSession();
                    var targetFile = Path.Combine(folder, "分支修订-当前.docx");
                    var sourceFile = Path.Combine(folder, "分支修订-来源.docx");
                    if (reportProgress != null) reportProgress(UiText.MergeStepBranchCurrent);
                    SaveBranchRevisionsToFile(plan.Basis, plan.Target, plan.TargetBranch ?? UiText.CompareCurrentBranch, targetFile);
                    if (reportProgress != null) reportProgress(UiText.MergeStepBranchSource);
                    SaveBranchRevisionsToFile(plan.Basis, plan.Incoming, plan.SourceBranch ?? UiText.BranchSourceLabel, sourceFile,
                        plan.SubmittedBase != null || plan.PreserveIncoming);
                    if (reportProgress != null) reportProgress(UiText.MergeStepBranchCombine);
                    result = ReviewStaged(folder, targetFile, sourceFile, true, null);
                }
                if (resolvedComments.Count > 0)
                    RestoreResolvedReviewComments(ref result, resolvedComments);
                var draft = result;
                result = null;
                return draft;
            }
            finally
            {
                if (result != null) CloseReviewInput(result);
            }
        }

        internal void BuildBranchMergeFile(MergePlan plan, string output, Action<string> reportProgress = null)
        {
            SaveReviewToFile(ReviewBranchFiles(plan, reportProgress), output);
        }

        private object ReviewRepeatedReturn(MergePlan plan, Action<string> reportProgress = null)
        {
            var basis = plan.Basis;
            var target = plan.Target;
            var incoming = plan.Incoming;
            var folder = AppPaths.NewSession();
            var currentFile = Path.Combine(folder, "当前稿.docx");
            var currentRevisions = Path.Combine(folder, "当前稿修订.docx");
            var incomingRevisions = Path.Combine(folder, "返稿修订.docx");
            var proposedFile = Path.Combine(folder, "返稿建议稿.docx");
            var rawReturn = Path.Combine(folder, "返稿副本.docx");
            var previousReturn = Path.Combine(folder, "上轮返稿副本.docx");
            var currentAuthor = UiText.Format(UiText.ReviewCurrentAuthor, Guid.NewGuid().ToString("N").Substring(0, 8));
            object result = null;
            try
            {
                if (reportProgress != null) reportProgress(UiText.MergeStepReturnInspect);
                CopyShared(target, currentFile);
                List<DocumentComment> comments;
                bool preserveCurrentRevisions;
                var current = Open(currentFile, true, false);
                try
                {
                    comments = Comments(current, true, false);
                    preserveCurrentRevisions = HasDocumentRevisions(current);
                }
                finally { CloseReviewInput(current); }

                if (plan.BasisIsTarget)
                {
                    if (reportProgress != null) reportProgress(UiText.MergeStepReturnCombine);
                    if (preserveCurrentRevisions)
                        result = ReviewFiles(target, incoming, false, plan.IncomingAuthor);
                    else
                    {
                        CopyShared(incoming, incomingRevisions);
                        result = ReviewStaged(folder, currentFile, incomingRevisions, true, null);
                    }
                }
                else
                {
                    var previousReturns = plan.PreviousReturns;
                    var continued = FindContinuedReturn(previousReturns, incoming, rawReturn, previousReturn);
                    var continuedFile = continued == null ? basis : continued.File;
                    string currentBody = null;
                    if (continued != null)
                    {
                        current = Open(currentFile, true, false);
                        try { currentBody = (string)((dynamic)current).Content.Text; }
                        finally { CloseReviewInput(current); }
                    }
                    if (reportProgress != null) reportProgress(UiText.MergeStepReturnCurrent);
                    SaveBranchRevisionsToFile(continuedFile, target, currentAuthor, currentRevisions);
                    if (reportProgress != null) reportProgress(UiText.MergeStepReturnIncoming);
                    var earlier = new List<List<DocumentReviewItem>>();
                    if (continued == null)
                    {
                        foreach (var previous in previousReturns)
                        {
                            var review = ReviewFiles(basis, previous.File, true);
                            try { earlier.Add(ReviewItems(review, includeRevisionDates: true, includePageNumbers: false, includeComments: false)); }
                            finally { CloseReviewInput(review); }
                        }
                    }
                    var proposal = continued == null ? ReviewFiles(basis, incoming, true) :
                        ReviewFiles(continuedFile, incoming, false, UiText.ReviewReturnedAuthor);
                    List<DocumentReviewItem> incomingItems;
                    try
                    {
                        ReturnReviewDecisions.RemoveRepeated(this, proposal, earlier);
                        incomingItems = ReviewItems(proposal, includePageNumbers: false, includeComments: false);
                        ((dynamic)proposal).SaveAs2(FileName: incomingRevisions, FileFormat: 16, AddToRecentFiles: false);
                    }
                    finally { CloseReviewInput(proposal); }

                    // Build the suggested result with native Word combine, then compare it against
                    // the current manuscript when its committed content already contains revisions.
                    // Those revisions belong to the manuscript and must not be offered for rejection.
                    if (reportProgress != null) reportProgress(UiText.MergeStepReturnCombine);
                    bool hasConflict;
                    var trackedCurrent = Open(currentRevisions, false, true);
                    try
                    {
                        hasConflict = ReturnReviewDecisions.PrepareConflictProposal(this, trackedCurrent, incomingItems, continued != null);
                        if (hasConflict) ((dynamic)trackedCurrent).Save();
                    }
                    finally { CloseReviewInput(trackedCurrent); }
                    result = ReviewStaged(folder, currentRevisions, incomingRevisions, true, null);
                    if (hasConflict || preserveCurrentRevisions)
                    {
                        ((dynamic)result).AcceptAllRevisions();
                        ((dynamic)result).SaveAs2(FileName: proposedFile, FileFormat: 16, AddToRecentFiles: false);
                        CloseReviewInput(result);
                        result = null;
                        var authors = incomingItems.Where(item => !item.IsComment).Select(item => item.Author).Distinct().ToArray();
                        result = ReviewStaged(folder, currentFile, proposedFile, false, authors.Length == 1 ? authors[0] : UiText.ReviewReturnedAuthor);
                    }
                    else ReturnReviewDecisions.KeepCurrentChanges(this, result, currentAuthor,
                        continued == null ? null : incomingItems, currentBody);
                }
                RestoreResolvedReviewComments(ref result, comments);
                var draft = result;
                result = null;
                return draft;
            }
            finally
            {
                if (result != null) CloseReviewInput(result);
                TryRemove(currentFile);
                TryRemove(currentRevisions);
                TryRemove(incomingRevisions);
                TryRemove(proposedFile);
                TryRemove(rawReturn);
                TryRemove(previousReturn);
                try { Directory.Delete(folder); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            }
        }

        private static ReturnFile FindContinuedReturn(List<ReturnFile> previous, string incoming, string rawReturn, string previousReturn)
        {
            if (previous.Count == 0) return null;
            CopyShared(incoming, rawReturn);
            var proposed = TrackedReviewSnapshot.Read(rawReturn);
            if (proposed.Count == 0) return null;
            foreach (var revision in previous)
            {
                CopyShared(revision.File, previousReturn);
                var archived = TrackedReviewSnapshot.Read(previousReturn);
                TryRemove(previousReturn);
                if (archived.Count > 0 && archived.All(change => proposed.ContainsKey(change.Key) && proposed[change.Key] >= change.Value))
                    return revision;
            }
            return null;
        }

        private void RestoreResolvedReviewComments(ref object result, List<DocumentComment> comments)
        {
            var unresolved = ReturnReviewDecisions.KeepResolvedComments(result, comments);
            if (unresolved.Count == 0) return;

            // Some Word combine results refuse Comment.Done even though the DOCX supports it.
            // Save before editing the generated copy and keep the native result as a fallback.
            string patched = null;
            try
            {
                var folder = AppPaths.NewSession();
                var original = Path.Combine(folder, "合并稿.docx");
                patched = Path.Combine(folder, "批注已恢复的合并稿.docx");
                ((dynamic)result).SaveAs2(FileName: original, FileFormat: 16, AddToRecentFiles: false);
                CopyShared(original, patched);
                var restored = ReviewCommentStatus.Restore(patched, unresolved);
                if (restored != unresolved.Count)
                    AppPaths.LogError("Resolved comment status could not be matched for " + (unresolved.Count - restored) + " thread(s).");
                if (restored == 0) return;
                var reopened = Open(patched, false);
                CloseReviewInput(result);
                result = reopened;
                patched = null;
                TryRemove(original);
            }
            catch (Exception error) { AppPaths.LogError("Restore resolved comment status: " + error); }
            finally { if (patched != null) TryRemove(patched); }
        }

        private void SaveBranchRevisionsToFile(string basisFile, string versionFile, string author, string outputPath,
            bool preserveRevisions = false)
        {
            SaveReviewToFile(ReviewFiles(basisFile, versionFile, preserveRevisions, author), outputPath);
        }

        private void SaveReviewToFile(object document, string outputPath)
        {
            try
            {
                ((dynamic)document).SaveAs2(FileName: outputPath, FileFormat: 16, AddToRecentFiles: false);
            }
            finally
            {
                CloseReviewInput(document);
            }
        }

        public string Restore(object source, string plan)
        {
            EnsureRestorable(source);
            return ApplyReplacement(SaveDocument(source), plan, true);
        }

        public static void EnsureRestorable(object source)
        {
            var path = LocalPath(source);
            EnsureReplaceable(path);
            if ((bool)((dynamic)source).ReadOnly) throw new InvalidOperationException(UiText.DocumentReadOnlyRestore);
        }


        public static bool IsInOneDrive(string path)
        {
            if (String.IsNullOrEmpty(path)) return false;
            foreach (var folder in new[] { Environment.GetEnvironmentVariable("OneDrive"),
                Environment.GetEnvironmentVariable("OneDriveCommercial"), Environment.GetEnvironmentVariable("OneDriveConsumer") })
                if (!String.IsNullOrEmpty(folder) && path.StartsWith(folder.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase))
                    return true;
            return false;
        }

        public static void EnsureReplaceable(string path)
        {
            if (path.StartsWith(@"\\", StringComparison.Ordinal))
                throw new InvalidOperationException(UiText.DocumentNeedLocalCopy);
            if (IsInOneDrive(path))
                throw new InvalidOperationException(UiText.DocumentOneDrive);
        }

        // Closes the working copy, lets the kernel swap in the file it prepared and publish the
        // matching ref change, then reopens the document. The kernel journal makes the pair
        // recoverable if Word dies in between.
        public string ApplyReplacement(string path, string plan, bool keepActiveWindow = false)
        {
            EnsureReplaceable(path);
            dynamic doc = null;
            foreach (var candidate in word.Documents)
                if (String.Equals((string)((dynamic)candidate).FullName, path, StringComparison.OrdinalIgnoreCase)) { doc = candidate; break; }
            if (doc != null && ((bool)doc.ReadOnly || !(bool)doc.Saved))
                throw new InvalidOperationException(UiText.DocumentUnsavedOrReadOnly);
            var closed = false;
            var restorePainting = false;
            var screenUpdating = true;
            var reopenInBackground = false;
            string message;
            try
            {
                if (doc != null)
                {
                    reopenInBackground = keepActiveWindow && word.Windows.Count > 0 &&
                        !ReferenceEquals((object)word.ActiveDocument, (object)doc);
                    if (!reopenInBackground)
                    {
                        screenUpdating = (bool)word.ScreenUpdating;
                        word.ScreenUpdating = false;
                        restorePainting = true;
                    }
                }
                if (doc != null)
                {
                    doc.Close(SaveChanges: 0);
                    Release((object)doc);
                    doc = null;
                    closed = true;
                }
                message = ServiceClient.Connect().ApplyPlan(plan);
            }
            catch
            {
                // A pending plan keeps the document lock; release it so the next attempt can start.
                ServiceClient.Connect().CancelPlan(plan);
                throw;
            }
            finally
            {
                try
                {
                    if (closed)
                    {
                        var reopened = Open(path, false, !reopenInBackground);
                        if (reopenInBackground) ((dynamic)reopened).Windows[1].Visible = true;
                    }
                }
                finally { if (restorePainting) word.ScreenUpdating = screenUpdating; }
            }
            return message;
        }

        private static void TryRemove(string file)
        {
            try { File.Delete(file); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }

        private static void CloseReviewInput(object document)
        {
            if (document != null)
                try { ((dynamic)document).Close(SaveChanges: 0); } catch (COMException) { }
        }

        private sealed class WordWindow : IWin32Window
        {
            public IntPtr Handle { get; private set; }
            public WordWindow(IntPtr handle) { Handle = handle; }
        }
    }
}
