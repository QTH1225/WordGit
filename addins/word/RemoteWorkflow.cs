using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

namespace WordGit
{
    // Remote repositories and projects: link, clone, fetch / pull / push of one document, and
    // the project overview that creates a project or synchronises all of its documents.
    internal sealed class RemoteWorkflow
    {
        private readonly AddInContext context;
        private readonly MergeCoordinator merges;

        internal RemoteWorkflow(AddInContext context, MergeCoordinator merges)
        {
            this.context = context;
            this.merges = merges;
        }

        private static ServiceClient Kernel { get { return AddInContext.Kernel; } }

        private WordDocuments Word { get { return context.Word; } }

        internal void LinkRemote()
        {
            var document = Word.Current();
            var path = WordDocuments.LocalPath(document);
            var status = Kernel.Status(path);
            if (status.Review != null) throw new InvalidOperationException(UiText.RemoteLinkInOriginal);
            var historyPath = AddInContext.HistoryPath(path, null);
            context.EnsureIdle(historyPath);
            var state = status.Remote;
            RemoteOptions options;
            using (var picker = new RemoteDialog(false, state == null ? null : state.Url, state == null ? null : state.RemoteBranch,
                status.Project == null ? null : status.Project.Name))
            {
                if (picker.ShowDialog(DialogPlacement.Prepare(picker, Word.Owner)) != DialogResult.OK) return;
                options = picker.Options;
            }
            UiThread.EnsureContext();
            var operation = AddInContext.NewOperation();
            context.RunInBackground(historyPath, UiText.RemoteLinkProgress, async token => {
                AddInContext.OnCancel(token, operation);
                return await Task.Run(() => Kernel.LinkRemote(path, options.Url, options.Branch, operation)) ?? UiText.RemoteLinked;
            }, true, () => context.RefreshPane(historyPath));
        }

        internal void CloneRemote()
        {
            RemoteOptions options;
            using (var picker = new RemoteDialog(true))
            {
                if (picker.ShowDialog(DialogPlacement.Prepare(picker, Word.Owner)) != DialogResult.OK) return;
                options = picker.Options;
            }
            UiThread.EnsureContext();
            WordDocuments.EnsureReplaceable(Path.Combine(options.Folder, "新文档.docx"));
            var operation = AddInContext.NewOperation();
            context.RunInBackground(options.Folder, UiText.RemoteCloneProgress, async token => {
                AddInContext.OnCancel(token, operation);
                var result = await Task.Run(() => Kernel.CloneProject(options.Url, options.Branch, options.Folder, operation));
                var message = result.Message ?? UiText.RemoteDownloaded;
                var documents = result.Documents ?? new string[0];
                if (documents.Length == 0) return message;
                OpenDocumentInHost(documents[0]);
                try { if (context.Panes != null) context.ShowPane((object)context.App.ActiveWindow); }
                catch (Exception error) { return message + Environment.NewLine + UiText.Format(UiText.RemotePaneFailed, error.Message) + Environment.NewLine + UiText.RemotePaneRetry; }
                return documents.Length > 1 ? message + Environment.NewLine + UiText.RemoteClonedMore : message;
            }, true);
        }

        internal void SyncRemote(RemoteSync operation)
        {
            var document = Word.Current();
            var path = WordDocuments.LocalPath(document);
            var status = Kernel.Status(path);
            if (status.Review != null) throw new InvalidOperationException(UiText.RemoteSyncInOriginal);
            var historyPath = AddInContext.HistoryPath(path, null);
            context.EnsureIdle(historyPath);
            if (status.Remote == null || status.Remote.Url == null) throw new InvalidOperationException(UiText.RemoteLinkFirst);
            var head = status.Head;
            if (operation != RemoteSync.Fetch && head == null) throw new InvalidOperationException(UiText.RemoteCommitOrClone);
            var title = operation == RemoteSync.Push ? UiText.RemotePushTitle : operation == RemoteSync.Pull ? UiText.RemotePullTitle : UiText.RemoteFetchTitle;
            var id = AddInContext.NewOperation();
            var client = Kernel;
            context.RunInBackground(historyPath, title, async token => {
                AddInContext.OnCancel(token, id);
                var result = await Task.Run(() => client.SyncRemote(operation, path, id));
                context.RefreshPane(path);
                if (operation == RemoteSync.Push || operation == RemoteSync.Fetch)
                    return result.Message ?? UiText.RemoteFetched;
                var action = result.Action ?? "none";
                if (action == "none") return result.Message ?? UiText.RemoteNothingToPull;
                if (action == "commitFirst") return result.Message ?? UiText.RemoteCommitBeforePull;
                if (action == "merge")
                    return await merges.GenerateBranchMerge(document, path, result.Source, null);
                if (result.Plan == null) return result.Message ?? UiText.RemoteHistoryFetched;
                return Word.ApplyReplacement(result.Document ?? path, result.Plan, true);
            }, true);
        }

        private void OpenDocumentInHost(string path)
        {
            if (String.IsNullOrEmpty(path)) return;
            if (context.Workspace != null) context.Workspace.OpenDocumentInHost(path);
            else Word.Open(path, false);
        }

        // Without a project: make a folder one. In a project: list its documents and run the
        // actions that cover all of them.
        internal void ShowProject()
        {
            var currentFolder = context.Workspace == null ? null : context.Workspace.CurrentFolder;
            if (context.App.Documents.Count == 0 && !String.IsNullOrEmpty(currentFolder))
            {
                var hasMarker = File.Exists(Path.Combine(currentFolder, ".wordgit"));
                ShowProjectForFolder(currentFolder, hasMarker);
                return;
            }
            var document = Word.Current();
            var path = WordDocuments.LocalPath(document);
            var status = Kernel.Status(path);
            if (status.Session && status.Review == null) throw new InvalidOperationException(UiText.ProjectSessionFile);
            var historyPath = AddInContext.HistoryPath(path, status.Review);
            if (status.Project == null)
            {
                CreateProjectDialog(Path.GetDirectoryName(historyPath), historyPath);
                return;
            }
            HandleProjectOverview(Kernel.ProjectStatus(historyPath, null));
        }

        internal void ShowProjectForFolder(string folder, bool isProject)
        {
            if (String.IsNullOrWhiteSpace(folder)) return;
            if (!isProject)
            {
                CreateProjectDialog(folder, folder);
                return;
            }
            HandleProjectOverview(Kernel.ProjectStatus(null, folder));
        }

        private void CreateProjectDialog(string initialFolder, string operationKey)
        {
            string folder;
            using (var dialog = ProjectDialog.ForFolder(initialFolder))
            {
                if (dialog.ShowDialog(DialogPlacement.Prepare(dialog, Word.Owner)) != DialogResult.OK) return;
                folder = dialog.SelectedFolder;
            }
            context.EnsureIdle(operationKey);
            context.RunInBackground(operationKey, UiText.ProjectCreate, token => Task.Run(() =>
                Kernel.ProjectCreate(folder) ?? UiText.ProjectCreated),
                false, () => context.RefreshPane(context.VisiblePanePath()), UiText.ProjectCreatingProgress);
        }

        private void HandleProjectOverview(ProjectOverview overview)
        {
            ProjectAction action;
            string selected;
            string fileId;
            string relinkTarget;
            string[] commitPaths;
            string commitMessage;
            using (var dialog = ProjectDialog.ForProject(overview))
            {
                if (dialog.ShowDialog(DialogPlacement.Prepare(dialog, Word.Owner)) != DialogResult.OK) return;
                action = dialog.Action;
                selected = dialog.SelectedDocument;
                fileId = dialog.SelectedFileId;
                relinkTarget = dialog.RelinkTarget;
                commitPaths = dialog.CommitPaths;
                commitMessage = dialog.CommitMessage;
            }
            if (action == ProjectAction.Commit)
            {
                CommitProjectDocuments(overview, commitPaths, commitMessage);
                return;
            }
            if (action == ProjectAction.Open)
            {
                OpenDocumentInHost(selected);
                return;
            }
            if (action == ProjectAction.Relink)
            {
                context.EnsureIdle(overview.Root);
                var message = Kernel.ProjectRelink(overview.Root, fileId, relinkTarget);
                context.RefreshPane(context.VisiblePanePath());
                context.Notice(message ?? UiText.ProjectRelinked);
                return;
            }
            var title = action == ProjectAction.Fetch ? UiText.ProjectFetchTitle : action == ProjectAction.Push ? UiText.ProjectPushTitle : UiText.ProjectReceive;
            context.EnsureIdle(overview.Root);
            var operation = AddInContext.NewOperation();
            context.RunInBackground(overview.Root, title, async token => {
                AddInContext.OnCancel(token, operation);
                return await Task.Run(() => Kernel.ProjectSync(action, overview.Root, operation)) ?? UiText.CommonDone;
            }, action != ProjectAction.Receive, () => context.RefreshPane(context.VisiblePanePath()));
        }

        // Batch commit from the project overview: documents open in Word with unsaved edits are
        // saved first (after telling the user which), then the kernel commits each one.
        private void CommitProjectDocuments(ProjectOverview overview, string[] paths, string message)
        {
            if (paths == null || paths.Length == 0 || String.IsNullOrWhiteSpace(message)) return;
            var wanted = new HashSet<string>(paths.Select(path => Path.GetFullPath(overview.Absolute(path))), StringComparer.OrdinalIgnoreCase);
            var unsaved = new List<object>();
            foreach (var document in context.App.Documents)
            {
                dynamic doc = document;
                string full;
                try { full = Path.GetFullPath((string)doc.FullName); }
                catch (Exception) { continue; }
                if (wanted.Contains(full) && !(bool)doc.Saved) unsaved.Add(document);
            }
            if (unsaved.Count > 0)
            {
                var names = String.Join(Environment.NewLine, unsaved.Select(document => "· " + (string)((dynamic)document).Name));
                if (ThemedMessageBox.Show(Word.Owner, UiText.Format(UiText.ProjectCommitAllUnsaved, names), "WordGit",
                        MessageBoxButtons.OKCancel, MessageBoxIcon.Information) != DialogResult.OK) return;
                foreach (var document in unsaved) WordDocuments.SaveDocument(document);
            }
            context.EnsureIdle(overview.Root);
            var author = context.Author;
            context.RunInBackground(overview.Root, UiText.ProjectCommitAllTitle, token => Task.Run(() =>
                Kernel.ProjectCommit(overview.Root, paths, message, author).Message),
                false, () => context.RefreshPane(context.VisiblePanePath()), UiText.ProjectCommitAllProgress);
        }
    }
}
