using System;
using System.Collections.Generic;
using System.Globalization;
using System.Web.Script.Serialization;

namespace WordGit
{
    // JSON helpers for the local WordGit service protocol. The service speaks
    // camelCase for requests and most responses, but the pending review and the
    // remote state are serialized snake_case; every reader below names its keys
    // explicitly so the two conventions never get mixed up silently.
    internal static class Json
    {
        private static readonly JavaScriptSerializer Serializer = Create();

        private static JavaScriptSerializer Create()
        {
            var serializer = new JavaScriptSerializer();
            serializer.MaxJsonLength = Int32.MaxValue;
            serializer.RecursionLimit = 512;
            return serializer;
        }

        internal static string Send(IDictionary<string, object> body)
        {
            return Serializer.Serialize(body ?? new Dictionary<string, object>());
        }

        internal static Dictionary<string, object> Parse(string text)
        {
            var value = Serializer.DeserializeObject(text) as Dictionary<string, object>;
            if (value == null) throw new InvalidOperationException(UiText.ServiceBadResponse);
            return value;
        }

        internal static Dictionary<string, object> Object(Dictionary<string, object> value, string key)
        {
            object item;
            if (value == null || !value.TryGetValue(key, out item)) return null;
            return item as Dictionary<string, object>;
        }

        internal static object[] Array(Dictionary<string, object> value, string key)
        {
            object item;
            if (value == null || !value.TryGetValue(key, out item)) return new object[0];
            return item as object[] ?? new object[0];
        }

        internal static string[] Strings(Dictionary<string, object> value, string key)
        {
            var items = Array(value, key);
            var result = new string[items.Length];
            for (var index = 0; index < items.Length; index++) result[index] = items[index] as string;
            return result;
        }

        internal static string String(Dictionary<string, object> value, string key)
        {
            object item;
            if (value == null || !value.TryGetValue(key, out item)) return null;
            return item as string;
        }

        internal static bool Bool(Dictionary<string, object> value, string key)
        {
            object item;
            if (value == null || !value.TryGetValue(key, out item)) return false;
            return item is bool && (bool)item;
        }

        internal static int Int(Dictionary<string, object> value, string key)
        {
            object item;
            if (value == null || !value.TryGetValue(key, out item) || item == null) return 0;
            if (item is int) return (int)item;
            if (item is long) return (int)Math.Min(Int32.MaxValue, (long)item);
            var text = item as string;
            int parsed;
            return text != null && Int32.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed) ? parsed : 0;
        }

        internal static DateTimeOffset Date(Dictionary<string, object> value, string key)
        {
            var text = String(value, key);
            DateTimeOffset parsed;
            if (text != null && DateTimeOffset.TryParse(text, CultureInfo.InvariantCulture,
                    DateTimeStyles.AssumeLocal, out parsed))
                return parsed;
            return DateTimeOffset.MinValue;
        }
    }

    // One display line computed by the kernel (crates/wordgit/src/views.rs). Tone is one of
    // normal, muted, accent, clean, dirty, warning, error; PaneTheme.ToneInk maps it to a colour.
    internal sealed class ViewLine
    {
        internal string Label, Tone, Tooltip;

        internal static ViewLine From(Dictionary<string, object> value)
        {
            if (value == null) return null;
            return new ViewLine
            {
                Label = Json.String(value, "label") ?? "",
                Tone = Json.String(value, "tone") ?? "normal",
                Tooltip = Json.String(value, "tooltip"),
            };
        }
    }

    // The working-copy line for both values of Word's own "saved" flag: the pane shows Unsaved
    // while Word reports unsaved edits and Saved otherwise. State is the kernel's workingState.
    internal sealed class WorkingView
    {
        internal string State;
        internal ViewLine Saved, Unsaved;
        // "N since the last commit · consider committing" when the draft has stayed uncommitted
        // longer than the configured interval (settings.reminder); null otherwise.
        internal ViewLine Reminder;

        internal ViewLine For(bool saved) { return saved ? Saved : Unsaved; }

        // Reads workingState, workingView and reminder of a status response (full or workingOnly).
        internal static WorkingView From(Dictionary<string, object> response)
        {
            var view = Json.Object(response, "workingView");
            if (view == null) return null;
            return new WorkingView
            {
                State = Json.String(response, "workingState"),
                Saved = ViewLine.From(Json.Object(view, "saved")),
                Unsaved = ViewLine.From(Json.Object(view, "unsaved")),
                Reminder = ViewLine.From(Json.Object(response, "reminder")),
            };
        }
    }

    // An entry of a branch filter: the reference to load and the text to show.
    internal sealed class BranchOption
    {
        internal string Value, Label;

        // "" selects every branch.
        internal string Branch { get { return String.IsNullOrEmpty(Value) ? null : Value; } }

        public override string ToString() { return Label ?? Value ?? ""; }

        internal static BranchOption[] List(object[] items)
        {
            var result = new List<BranchOption>(items.Length);
            foreach (var item in items)
            {
                var value = item as Dictionary<string, object>;
                if (value != null) result.Add(new BranchOption { Value = Json.String(value, "value") ?? "", Label = Json.String(value, "label") });
            }
            return result.ToArray();
        }
    }

    // A commit dialog of a status response: plain commit, finishing a merge draft, or committing
    // before switching branches (Confirm is then the question asked first).
    internal sealed class CommitDialogView
    {
        internal string Title, DefaultMessage, Ok, Confirm;

        internal static CommitDialogView From(Dictionary<string, object> value)
        {
            if (value == null) return null;
            return new CommitDialogView
            {
                Title = Json.String(value, "title"),
                DefaultMessage = Json.String(value, "defaultMessage") ?? "",
                Ok = Json.String(value, "ok"),
                Confirm = Json.String(value, "confirm"),
            };
        }
    }

    // The `view` of a status response: what the history pane shows besides the graph. A preview
    // or comparison file only has PendingMerge and Branch.
    internal sealed class StatusView
    {
        internal bool PendingMerge;
        internal ViewLine Branch, Remote, Commit;
        internal CommitDialogView CommitDialog, SwitchDialog;
        internal BranchOption[] BranchFilter = new BranchOption[0];

        internal static StatusView From(Dictionary<string, object> value)
        {
            if (value == null) return null;
            return new StatusView
            {
                PendingMerge = Json.Bool(value, "pendingMerge"),
                Branch = ViewLine.From(Json.Object(value, "branch")),
                Remote = ViewLine.From(Json.Object(value, "remote")),
                Commit = ViewLine.From(Json.Object(value, "commit")),
                CommitDialog = CommitDialogView.From(Json.Object(value, "commitDialog")),
                SwitchDialog = CommitDialogView.From(Json.Object(value, "switchDialog")),
                BranchFilter = BranchOption.List(Json.Array(value, "branchFilter")),
            };
        }
    }

    internal sealed class Revision
    {
        public string Id, Author, Subject, Message;
        // Kernel display fields: first 8 hex digits, local author time (yyyy-MM-dd HH:mm),
        // "shortId · dateText · subject" for pickers and "shortId · author · dateText" for the graph.
        public string ShortId, DateText, Label, Meta;
        public string[] Parents, References;
        public DateTimeOffset Date;
        public override string ToString() { return Label ?? ""; }

        internal static Revision From(Dictionary<string, object> value)
        {
            if (value == null) return null;
            return new Revision
            {
                Id = Json.String(value, "id"),
                Parents = Json.Strings(value, "parents"),
                Date = Json.Date(value, "date"),
                Author = Json.String(value, "author"),
                References = Json.Strings(value, "references"),
                Subject = Json.String(value, "subject"),
                Message = Json.String(value, "message"),
                ShortId = Json.String(value, "shortId"),
                DateText = Json.String(value, "dateText"),
                Label = Json.String(value, "label"),
                Meta = Json.String(value, "meta"),
            };
        }

        internal static List<Revision> List(Dictionary<string, object> value, string key)
        {
            var items = Json.Array(value, key);
            var result = new List<Revision>(items.Length);
            for (var index = 0; index < items.Length; index++) result.Add(From(items[index] as Dictionary<string, object>));
            return result;
        }
    }

    // Revisions in display order with the kernel's lane layout, one graph row per revision.
    internal sealed class CommitHistory
    {
        internal readonly List<Revision> Revisions;
        internal readonly List<GraphRow> Graph;

        internal CommitHistory(List<Revision> revisions, List<GraphRow> graph)
        {
            Revisions = revisions ?? new List<Revision>();
            Graph = graph ?? new List<GraphRow>();
        }

        internal static CommitHistory Empty { get { return new CommitHistory(null, null); } }

        internal int Count { get { return Revisions.Count; } }

        internal int Lanes
        {
            get
            {
                var lanes = 1;
                for (var index = 0; index < Revisions.Count; index++) lanes = Math.Max(lanes, Row(index).Columns);
                return lanes;
            }
        }

        // A missing row (an older kernel or a shorter list) draws as a lone node.
        internal GraphRow Row(int index)
        {
            if (index >= 0 && index < Graph.Count) return Graph[index];
            return GraphRow.Single(false);
        }

        // Reads the history and graph keys of a status or history response.
        internal static CommitHistory From(Dictionary<string, object> value)
        {
            return new CommitHistory(Revision.List(value, "history"), GraphRow.List(value, "graph"));
        }
    }

    internal sealed class ReviewImport
    {
        public string Id, Reference;
        public bool Reused;

        internal static ReviewImport From(Dictionary<string, object> value)
        {
            if (value == null) return null;
            return new ReviewImport { Id = Json.String(value, "commit"), Reference = Json.String(value, "reference"), Reused = Json.Bool(value, "reused") };
        }
    }

    internal sealed class RemoteState
    {
        internal string Url, LocalBranch, RemoteBranch, RemoteReference, LocalTip, RemoteTip;
        internal int Ahead, Behind;
        internal bool Unrelated;
        internal bool Linked { get { return !String.IsNullOrEmpty(Url); } }

        internal static RemoteState From(Dictionary<string, object> value)
        {
            if (value == null) return null;
            return new RemoteState
            {
                Url = Json.String(value, "url"),
                LocalBranch = Json.String(value, "local_branch"),
                RemoteBranch = Json.String(value, "remote_branch"),
                RemoteReference = Json.String(value, "remote_reference"),
                LocalTip = Json.String(value, "local_tip"),
                RemoteTip = Json.String(value, "remote_tip"),
                Ahead = Json.Int(value, "ahead"),
                Behind = Json.Int(value, "behind"),
                Unrelated = Json.Bool(value, "unrelated"),
            };
        }
    }

    // The pending review recorded for a merge draft, as returned by the service.
    internal sealed class PendingReview
    {
        public string Original, Head, Branch, SourceBranch, SourceTip;
        public bool ApplyToOriginal, RecordOnlyMerge;
        public bool IsPendingMerge { get { return ApplyToOriginal || RecordOnlyMerge || SourceBranch != null; } }

        internal static PendingReview From(Dictionary<string, object> value)
        {
            if (value == null) return null;
            return new PendingReview
            {
                Original = Json.String(value, "original"),
                Head = Json.String(value, "head"),
                Branch = Json.String(value, "branch"),
                SourceBranch = Json.String(value, "source_branch") ?? Json.String(value, "sourceBranch"),
                SourceTip = Json.String(value, "source_tip") ?? Json.String(value, "sourceTip"),
                ApplyToOriginal = Json.Bool(value, "apply_to_original") || Json.Bool(value, "applyToOriginal"),
                RecordOnlyMerge = Json.Bool(value, "record_only_merge") || Json.Bool(value, "recordOnlyMerge"),
            };
        }
    }

    // A prepared replacement the add-in must apply after closing the document.
    internal sealed class ReplacementPlan
    {
        public string Id, Document, ChangesFile, Message;
        public bool Unchanged;

        internal static ReplacementPlan From(Dictionary<string, object> value)
        {
            if (value == null) throw new InvalidOperationException(UiText.ServiceNoPlan);
            return new ReplacementPlan
            {
                Id = Json.String(value, "plan"),
                Document = Json.String(value, "document"),
                ChangesFile = Json.String(value, "changesFile"),
                Message = Json.String(value, "message"),
                Unchanged = Json.Bool(value, "unchanged"),
            };
        }
    }

    // One status response: everything the pane and the command handlers need.
    internal sealed class DocumentStatus
    {
        internal string Document, HistoryPath, Repository, Branch, Head, WorkingState;
        internal bool Session;
        internal string[] Branches;
        internal List<Revision> History;
        internal List<GraphRow> Graph;
        internal PendingReview Review;
        internal RemoteState Remote;
        internal ProjectInfo Project;
        internal WorkingView Working;
        internal StatusView View;

        // The history with its kernel lane layout, as the pane and the history dialog draw it.
        internal CommitHistory Commits { get { return new CommitHistory(History, Graph); } }

        internal static DocumentStatus From(Dictionary<string, object> value)
        {
            var history = Revision.List(value, "history");
            return new DocumentStatus
            {
                Graph = GraphRow.List(value, "graph"),
                Document = Json.String(value, "document"),
                Session = Json.Bool(value, "session"),
                HistoryPath = Json.String(value, "historyPath"),
                Repository = Json.String(value, "repository"),
                Review = PendingReview.From(Json.Object(value, "review")),
                Branch = Json.String(value, "branch"),
                Head = Json.String(value, "head"),
                Branches = Json.Strings(value, "branches"),
                Remote = RemoteState.From(Json.Object(value, "remote")),
                History = history,
                WorkingState = Json.String(value, "workingState"),
                Project = ProjectInfo.From(Json.Object(value, "project")),
                Working = WorkingView.From(value),
                View = StatusView.From(Json.Object(value, "view")),
            };
        }
    }

    // The project a document belongs to (a folder whose documents share one repository).
    internal sealed class ProjectInfo
    {
        internal string Root, Name, Path, FileId;
        internal bool Registered;

        internal static ProjectInfo From(Dictionary<string, object> value)
        {
            if (value == null) return null;
            return new ProjectInfo
            {
                Root = Json.String(value, "root"),
                Name = Json.String(value, "name"),
                Path = Json.String(value, "path"),
                FileId = Json.String(value, "fileId"),
                Registered = Json.Bool(value, "registered"),
            };
        }
    }

    // One row of the project overview: the local and remote columns (Remote is null when the
    // project has no remote or the document no commit), both as one line, and the row's tone.
    internal sealed class ProjectRowView
    {
        internal string Local, Remote, State, Tone;

        internal static ProjectRowView From(Dictionary<string, object> value)
        {
            if (value == null) return new ProjectRowView { Local = "", State = "", Tone = "normal" };
            return new ProjectRowView
            {
                Local = Json.String(value, "local") ?? "",
                Remote = Json.String(value, "remote"),
                State = Json.String(value, "state") ?? "",
                Tone = Json.String(value, "tone") ?? "normal",
            };
        }
    }

    // Every document of a project, as listed by project/status, fetch, push and receive.
    internal sealed class ProjectOverview
    {
        internal sealed class File
        {
            internal string Id, Path, Branch, WorkingState;
            internal RemoteState Remote;
            internal ProjectRowView View;
        }

        internal sealed class Incoming
        {
            internal string Id, Path;
            internal bool Blocked;
            internal ProjectRowView View;
        }

        // The texts of the overview dialog: its title, the folder and remote lines, and the row
        // shown for each untracked document.
        internal sealed class Texts
        {
            internal string Name, Title, Folder, Remote;
            internal ProjectRowView Untracked;
        }

        internal string Root, Url;
        internal List<File> Files = new List<File>();
        internal List<Incoming> IncomingFiles = new List<Incoming>();
        internal string[] Untracked = new string[0];
        internal Texts View = new Texts { Untracked = ProjectRowView.From(null) };

        // The full path of a document listed by its project path.
        internal string Absolute(string path)
        {
            return System.IO.Path.Combine(Root, path.Replace('/', System.IO.Path.DirectorySeparatorChar));
        }

        internal static ProjectOverview From(Dictionary<string, object> value)
        {
            if (value == null) throw new InvalidOperationException(UiText.ServiceNoProject);
            var overview = new ProjectOverview { Root = Json.String(value, "root"), Url = Json.String(value, "url"), Untracked = Json.Strings(value, "untracked") };
            var view = Json.Object(value, "view");
            if (view != null)
                overview.View = new Texts
                {
                    Name = Json.String(view, "name"),
                    Title = Json.String(view, "title"),
                    Folder = Json.String(view, "folder"),
                    Remote = Json.String(view, "remote"),
                    Untracked = ProjectRowView.From(Json.Object(view, "untracked")),
                };
            foreach (var item in Json.Array(value, "files"))
            {
                var file = item as Dictionary<string, object>;
                overview.Files.Add(new File
                {
                    Id = Json.String(file, "id"),
                    Path = Json.String(file, "path"),
                    Branch = Json.String(file, "branch"),
                    WorkingState = Json.String(file, "workingState"),
                    Remote = RemoteState.From(Json.Object(file, "remote")),
                    View = ProjectRowView.From(Json.Object(file, "view")),
                });
            }
            foreach (var item in Json.Array(value, "incoming"))
            {
                var file = item as Dictionary<string, object>;
                overview.IncomingFiles.Add(new Incoming
                {
                    Id = Json.String(file, "id"), Path = Json.String(file, "path"), Blocked = Json.Bool(file, "blocked"),
                    View = ProjectRowView.From(Json.Object(file, "view")),
                });
            }
            return overview;
        }
    }

    // A merge draft prepared by merge/branch, merge/versions or review/import.
    // A return draft that already went into this branch, extracted for the add-in.
    internal sealed class ReturnFile
    {
        public string Id, File;

        public static ReturnFile From(Dictionary<string, object> value)
        {
            return value == null ? null : new ReturnFile { Id = Json.String(value, "id"), File = Json.String(value, "file") };
        }
    }

    internal sealed class MergePlan
    {
        public string Draft, Basis, Target, Incoming, Notice, IncomingAuthor;
        public string SubmittedBase, TargetBranch, SourceBranch, Message;
        // Set when two historical revisions are merged instead of a branch.
        public string Original, Revised;
        public bool UpToDate, BasisIsTarget, PreserveIncoming;
        public PendingReview Review;
        public List<ReturnFile> PreviousReturns = new List<ReturnFile>();

        public static MergePlan From(Dictionary<string, object> value)
        {
            if (value == null) throw new InvalidOperationException(UiText.ServiceNoMergePlan);
            var plan = new MergePlan
            {
                Draft = Json.String(value, "draft"),
                Basis = Json.String(value, "basis"),
                Target = Json.String(value, "target"),
                Incoming = Json.String(value, "incoming"),
                Notice = Json.String(value, "notice"),
                Message = Json.String(value, "message"),
                IncomingAuthor = Json.String(value, "incomingAuthor"),
                SubmittedBase = Json.String(value, "submittedBase"),
                TargetBranch = Json.String(value, "targetBranch"),
                SourceBranch = Json.String(value, "sourceBranch"),
                Original = Json.String(value, "original"),
                Revised = Json.String(value, "revised"),
                UpToDate = Json.Bool(value, "upToDate"),
                BasisIsTarget = Json.Bool(value, "basisIsTarget"),
                PreserveIncoming = Json.Bool(value, "preserveIncoming"),
                Review = PendingReview.From(Json.Object(value, "review")),
            };
            foreach (var item in Json.Array(value, "previousReturns"))
            {
                var file = ReturnFile.From(item as Dictionary<string, object>);
                if (file != null && file.File != null) plan.PreviousReturns.Add(file);
            }
            return plan;
        }
    }

    // A pair of files prepared for Word's native comparison.
    internal sealed class ComparePlan
    {
        public string Session, Original, Revised;

        public static ComparePlan From(Dictionary<string, object> value)
        {
            if (value == null) throw new InvalidOperationException(UiText.ServiceNoCompareFiles);
            return new ComparePlan
            {
                Session = Json.String(value, "session"),
                Original = Json.String(value, "original"),
                Revised = Json.String(value, "revised"),
            };
        }
    }

    // A branch already merged into the current one, with the kernel's confirmation text
    // ("删除已合入「main」的分支「x」？\n最后一次提交  1a2b3c4d。").
    internal sealed class DeletableBranch
    {
        public string Name, ShortId, Confirm;

        internal static DeletableBranch[] List(Dictionary<string, object> value)
        {
            var result = new List<DeletableBranch>();
            foreach (var item in Json.Array(value, "items"))
            {
                var entry = item as Dictionary<string, object>;
                if (entry == null) continue;
                result.Add(new DeletableBranch { Name = Json.String(entry, "name"), ShortId = Json.String(entry, "shortId"),
                    Confirm = Json.String(entry, "confirm") });
            }
            return result.ToArray();
        }
    }

    internal sealed class ServiceInfo
    {
        public string Version, Os, Arch, Home, DataDirectory, Sessions, LogDirectory;
        public GitInfo Git;

        internal static ServiceInfo From(Dictionary<string, object> value)
        {
            if (value == null) return null;
            return new ServiceInfo
            {
                Version = Json.String(value, "version"),
                Os = Json.String(value, "os"),
                Arch = Json.String(value, "arch"),
                Home = Json.String(value, "home"),
                DataDirectory = Json.String(value, "dataDirectory"),
                Sessions = Json.String(value, "sessions"),
                LogDirectory = Json.String(value, "logDirectory"),
                Git = GitInfo.From(Json.Object(value, "git")),
            };
        }
    }

    // The Git the kernel runs: found or not, where it came from (explicit / system / bundled) and
    // the MinGit version WordGit downloads when there is none. Describe ("2.47.1（系统已安装）")
    // and Summary ("当前 Git：…") are the kernel's display text.
    internal sealed class GitInfo
    {
        public bool Found, Downloadable, PinnedInstalled;
        public string Path, Version, Source, Error, PinnedVersion, PinnedFile, Describe, Summary;

        internal static GitInfo From(Dictionary<string, object> value)
        {
            if (value == null) return null;
            return new GitInfo
            {
                Found = Json.Bool(value, "found"),
                Downloadable = Json.Bool(value, "downloadable"),
                PinnedInstalled = Json.Bool(value, "pinnedInstalled"),
                Path = Json.String(value, "path"),
                Version = Json.String(value, "version"),
                Source = Json.String(value, "source"),
                Error = Json.String(value, "error"),
                PinnedVersion = Json.String(value, "pinnedVersion"),
                PinnedFile = Json.String(value, "pinnedFile"),
                Describe = Json.String(value, "describe") ?? "",
                Summary = Json.String(value, "summary"),
            };
        }
    }

    // Live progress of a long-running cancellable operation returned by operation/progress.
    internal sealed class OperationProgress
    {
        public bool Active;
        public string Phase, Host, Message;
        public int Percent = -1;

        internal static OperationProgress From(Dictionary<string, object> value)
        {
            if (value == null) return null;
            var percent = -1;
            object rawPercent;
            if (value.TryGetValue("percent", out rawPercent) && rawPercent != null)
            {
                try { percent = Math.Max(0, Math.Min(100, Convert.ToInt32(rawPercent))); }
                catch (Exception) { percent = -1; }
            }
            return new OperationProgress
            {
                Active = Json.Bool(value, "active"),
                Phase = Json.String(value, "phase") ?? "",
                Host = Json.String(value, "host") ?? "",
                Message = Json.String(value, "message") ?? "",
                Percent = percent,
            };
        }
    }

    internal sealed class CommitResult
    {
        public string Commit, Message, Branch;

        internal static CommitResult From(Dictionary<string, object> value)
        {
            return new CommitResult
            {
                Commit = Json.String(value, "commit"),
                Message = Json.String(value, "message"),
                Branch = Json.String(value, "branch"),
            };
        }
    }

    internal sealed class ExportResult
    {
        public string File, Message;

        internal static ExportResult From(Dictionary<string, object> value)
        {
            return new ExportResult
            {
                File = Json.String(value, "file"),
                Message = Json.String(value, "message"),
            };
        }
    }

    internal sealed class PullResult
    {
        public string Action, Message, Source, Plan, Document;

        internal static PullResult From(Dictionary<string, object> value)
        {
            return new PullResult
            {
                Action = Json.String(value, "action") ?? "none",
                Message = Json.String(value, "message"),
                Source = Json.String(value, "source"),
                Plan = Json.String(value, "plan"),
                Document = Json.String(value, "document"),
            };
        }
    }

    internal sealed class CloneResult
    {
        public string Message;
        public string[] Documents;

        internal static CloneResult From(Dictionary<string, object> value)
        {
            return new CloneResult
            {
                Message = Json.String(value, "message"),
                Documents = Json.Strings(value, "documents"),
            };
        }
    }

    internal sealed class ImportReviewResult
    {
        public string Message, Source;

        internal static ImportReviewResult From(Dictionary<string, object> value)
        {
            return new ImportReviewResult
            {
                Message = Json.String(value, "message"),
                Source = Json.String(value, "source"),
            };
        }
    }

    internal sealed class DataDirectoryResult
    {
        public string Message, DataDirectory;

        internal static DataDirectoryResult From(Dictionary<string, object> value)
        {
            return new DataDirectoryResult
            {
                Message = Json.String(value, "message"),
                DataDirectory = Json.String(value, "dataDirectory"),
            };
        }
    }

    internal sealed class DiffSpan
    {
        public string Op;
        public string Text;
    }

    internal sealed class DiffBlock
    {
        public string Kind;
        // What changed on a "formatted" block ("加粗、字号"); null for the other kinds.
        public string Detail;
        public string Section;
        public DiffSpan[] Spans;
        public double? Position;
        public string Anchor;
        public string CommentAuthor;
        public string CommentText;
        public string TargetType;
        public int? TargetIndex;
        public int? Page;
    }

    internal sealed class DiffJumpResult
    {
        internal bool Ok;
        internal bool IsWarning;
        internal string Message;

        internal static DiffJumpResult Success(string message, bool isWarning = false)
        {
            return new DiffJumpResult { Ok = true, IsWarning = isWarning, Message = message };
        }

        internal static DiffJumpResult Failure(string message)
        {
            return new DiffJumpResult { Ok = false, IsWarning = true, Message = message };
        }
    }

    internal sealed class LiveDiffProbe
    {
        internal bool Available;
        internal bool Saved;
        internal bool HeavyForAutoXml;
        internal string Signature;
    }

    internal sealed class DiffSummary
    {
        public bool HasHead, Unchanged, FormatOnly;
        public int AddedParagraphs, RemovedParagraphs, ModifiedParagraphs;
        public int MediaAdded, MediaRemoved, MediaModified;
        public int TablesDelta, CommentsDelta, EquationsDelta;
        public string[] ChangedSections;
        public DiffBlock[] Blocks;
        public int OmittedBlocks;
        public string DiffText, SuggestedSubject, SuggestedBody;
        // The kernel's `view`: window title, heading ("<文件> · 提交 <短号>"), the suggested-subject line, glance line and text.
        public string Title, Heading, Subtitle, Text, Glance;

        internal static DiffSummary From(Dictionary<string, object> value)
        {
            if (value == null) throw new InvalidOperationException(UiText.ServiceNoSummary);
            var view = Json.Object(value, "view") ?? new Dictionary<string, object>();
            var rawBlocks = Json.Array(value, "blocks");
            var blocks = new DiffBlock[rawBlocks.Length];
            for (var i = 0; i < rawBlocks.Length; i++)
            {
                var blockObj = rawBlocks[i] as Dictionary<string, object>;
                if (blockObj == null)
                {
                    blocks[i] = new DiffBlock { Kind = "note", Spans = new DiffSpan[0] };
                    continue;
                }
                var rawSpans = Json.Array(blockObj, "spans");
                var spans = new DiffSpan[rawSpans.Length];
                for (var j = 0; j < rawSpans.Length; j++)
                {
                    var spanObj = rawSpans[j] as Dictionary<string, object>;
                    spans[j] = new DiffSpan
                    {
                        Op = Json.String(spanObj, "op") ?? "eq",
                        Text = Json.String(spanObj, "text") ?? ""
                    };
                }
                double? position = null;
                object rawPos;
                if (blockObj.TryGetValue("position", out rawPos) && rawPos != null)
                {
                    try { position = Convert.ToDouble(rawPos, System.Globalization.CultureInfo.InvariantCulture); }
                    catch { position = null; }
                }
                int? targetIndex = null;
                object rawTargetIndex;
                if (blockObj.TryGetValue("targetIndex", out rawTargetIndex) && rawTargetIndex != null)
                {
                    try
                    {
                        var parsed = Convert.ToInt32(rawTargetIndex, System.Globalization.CultureInfo.InvariantCulture);
                        if (parsed > 0) targetIndex = parsed;
                    }
                    catch { targetIndex = null; }
                }
                int? page = null;
                object rawPage;
                if (blockObj.TryGetValue("page", out rawPage) && rawPage != null)
                {
                    try
                    {
                        var parsed = Convert.ToInt32(rawPage, System.Globalization.CultureInfo.InvariantCulture);
                        if (parsed > 0) page = parsed;
                    }
                    catch { page = null; }
                }
                blocks[i] = new DiffBlock
                {
                    Kind = Json.String(blockObj, "kind") ?? "note",
                    Detail = Json.String(blockObj, "detail"),
                    Section = Json.String(blockObj, "section"),
                    Spans = spans,
                    Position = position,
                    Anchor = Json.String(blockObj, "anchor"),
                    CommentAuthor = Json.String(blockObj, "commentAuthor"),
                    CommentText = Json.String(blockObj, "commentText"),
                    TargetType = Json.String(blockObj, "targetType"),
                    TargetIndex = targetIndex,
                    Page = page
                };
            }
            return new DiffSummary
            {
                Title = Json.String(view, "title") ?? "WordGit",
                Heading = Json.String(view, "heading") ?? "",
                Subtitle = Json.String(view, "subtitle") ?? "",
                Text = Json.String(view, "text") ?? "",
                Glance = Json.String(view, "glance") ?? "",
                HasHead = Json.Bool(value, "hasHead"),
                Unchanged = Json.Bool(value, "unchanged"),
                FormatOnly = Json.Bool(value, "formatOnly"),
                AddedParagraphs = Json.Int(value, "addedParagraphs"),
                RemovedParagraphs = Json.Int(value, "removedParagraphs"),
                ModifiedParagraphs = Json.Int(value, "modifiedParagraphs"),
                MediaAdded = Json.Int(value, "mediaAdded"),
                MediaRemoved = Json.Int(value, "mediaRemoved"),
                MediaModified = Json.Int(value, "mediaModified"),
                TablesDelta = Json.Int(value, "tablesDelta"),
                CommentsDelta = Json.Int(value, "commentsDelta"),
                EquationsDelta = Json.Int(value, "equationsDelta"),
                ChangedSections = Json.Strings(value, "changedSections"),
                Blocks = blocks,
                OmittedBlocks = Json.Int(value, "omittedBlocks"),
                DiffText = Json.String(value, "diffText") ?? "",
                SuggestedSubject = Json.String(value, "suggestedSubject") ?? "",
                SuggestedBody = Json.String(value, "suggestedBody") ?? "",
            };
        }
    }

    // One tracked change sent to merge/collaboration: its story, Word revision type, range and text.
    internal sealed class CollaborationMark
    {
        public string Story, Text;
        public int Kind, Start, End;

        internal Dictionary<string, object> ToJson()
        {
            return new Dictionary<string, object> {
                { "story", Story }, { "kind", Kind }, { "start", Start }, { "end", End }, { "text", Text }
            };
        }
    }

    // A place both sides changed; the user keeps one of the two descriptions. Title and Heading
    // are the kernel's dialog title ("处理冲突 i / n") and the sentence quoting the original.
    internal sealed class CollaborationConflict
    {
        public string Original, Local, Remote, Title, Heading;

        internal static CollaborationConflict From(Dictionary<string, object> value)
        {
            if (value == null) return null;
            return new CollaborationConflict
            {
                Original = Json.String(value, "original"),
                Local = Json.String(value, "local"),
                Remote = Json.String(value, "remote"),
                Title = Json.String(value, "title"),
                Heading = Json.String(value, "heading"),
            };
        }
    }

    // What to do with one comparison mark: follow a conflict choice, or accept / reject the incoming side.
    internal sealed class CollaborationDecision
    {
        public int? Conflict;
        public bool Incoming;

        internal static CollaborationDecision From(Dictionary<string, object> value)
        {
            if (value == null) return null;
            return new CollaborationDecision
            {
                Conflict = value.ContainsKey("conflict") ? (int?)Json.Int(value, "conflict") : null,
                Incoming = Json.Bool(value, "incoming"),
            };
        }
    }

    internal sealed class CollaborationPlan
    {
        public CollaborationConflict[] Conflicts = new CollaborationConflict[0];
        public CollaborationDecision[] Decisions = new CollaborationDecision[0];

        internal static CollaborationPlan From(Dictionary<string, object> value)
        {
            if (value == null) throw new InvalidOperationException(UiText.ServiceNoCollaborationPlan);
            var conflicts = Json.Array(value, "conflicts");
            var decisions = Json.Array(value, "decisions");
            var plan = new CollaborationPlan
            {
                Conflicts = new CollaborationConflict[conflicts.Length],
                Decisions = new CollaborationDecision[decisions.Length],
            };
            for (var index = 0; index < conflicts.Length; index++)
                plan.Conflicts[index] = CollaborationConflict.From(conflicts[index] as Dictionary<string, object>);
            for (var index = 0; index < decisions.Length; index++)
                plan.Decisions[index] = CollaborationDecision.From(decisions[index] as Dictionary<string, object>);
            return plan;
        }
    }

    // Checks on branch names typed in dialogs.
    internal static class ReferenceText
    {
        // Branch names collide when they are equal or when one nests folders under the other.
        internal static string Conflict(string name, IEnumerable<string> branches)
        {
            var comparison = StringComparison.OrdinalIgnoreCase;
            string conflict = null;
            foreach (var branch in branches)
            {
                if (!String.Equals(name, branch, comparison) &&
                    !name.StartsWith(branch + "/", comparison) && !branch.StartsWith(name + "/", comparison)) continue;
                conflict = branch;
                break;
            }
            if (conflict == null) return null;
            return UiText.Format(UiText.ImportBranchConflict, name, conflict);
        }
    }
}