using System;
using System.IO;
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
            if (status.Review != null) throw new InvalidOperationException("请在原稿中关联远程仓库。");
            var historyPath = AddInContext.HistoryPath(path, null);
            context.EnsureIdle(historyPath);
            var state = status.Remote;
            RemoteOptions options;
            using (var picker = new RemoteDialog(false, state == null ? null : state.Url, state == null ? null : state.RemoteBranch,
                status.Project == null ? null : status.Project.Name))
            {
                if (picker.ShowDialog(Word.Owner) != DialogResult.OK) return;
                options = picker.Options;
            }
            UiThread.EnsureContext();
            var operation = AddInContext.NewOperation();
            context.RunInBackground(historyPath, UiText.RemoteLinkProgress, async token => {
                AddInContext.OnCancel(token, operation);
                return await Task.Run(() => Kernel.LinkRemote(path, options.Url, options.Branch, operation)) ?? "仓库已关联。";
            }, true, () => context.RefreshPane(historyPath));
        }

        internal void CloneRemote()
        {
            RemoteOptions options;
            using (var picker = new RemoteDialog(true))
            {
                if (picker.ShowDialog(Word.Owner) != DialogResult.OK) return;
                options = picker.Options;
            }
            UiThread.EnsureContext();
            WordDocuments.EnsureReplaceable(Path.Combine(options.Folder, "新文档.docx"));
            var operation = AddInContext.NewOperation();
            context.RunInBackground(options.Folder, "克隆远程仓库", async token => {
                AddInContext.OnCancel(token, operation);
                var result = await Task.Run(() => Kernel.CloneProject(options.Url, options.Branch, options.Folder, operation));
                var message = result.Message ?? "远程历史已下载。";
                var documents = result.Documents ?? new string[0];
                if (documents.Length == 0) return message;
                OpenDocumentInHost(documents[0]);
                try { if (context.Panes != null) context.ShowPane((object)context.App.ActiveWindow); }
                catch (Exception error) { return message + Environment.NewLine + "侧栏未能打开：" + error.Message + Environment.NewLine + "可点击「提交图」重试。"; }
                return documents.Length > 1 ? message + Environment.NewLine + "已打开第一份稿件，其余稿件可在「项目概览」中打开。" : message;
            }, true);
        }

        internal void SyncRemote(RemoteSync operation)
        {
            var document = Word.Current();
            var path = WordDocuments.LocalPath(document);
            var status = Kernel.Status(path);
            if (status.Review != null) throw new InvalidOperationException("请在原稿中获取、拉取或推送；先完成或关闭当前合并审阅稿。");
            var historyPath = AddInContext.HistoryPath(path, null);
            context.EnsureIdle(historyPath);
            if (status.Remote == null || status.Remote.Url == null) throw new InvalidOperationException(UiText.RemoteLinkFirst);
            var head = status.Head;
            if (operation != RemoteSync.Fetch && head == null) throw new InvalidOperationException("请先提交当前稿，或使用「克隆仓库」。");
            var title = operation == RemoteSync.Push ? "推送当前分支" : operation == RemoteSync.Pull ? "拉取远程版本" : "获取远程历史";
            var id = AddInContext.NewOperation();
            var client = Kernel;
            context.RunInBackground(historyPath, title, async token => {
                AddInContext.OnCancel(token, id);
                var result = await Task.Run(() => client.SyncRemote(operation, path, id));
                context.RefreshPane(path);
                if (operation == RemoteSync.Push || operation == RemoteSync.Fetch)
                    return result.Message ?? "已获取远程历史。";
                var action = result.Action ?? "none";
                if (action == "none") return result.Message ?? "当前没有需要拉取的新版本。";
                if (action == "commitFirst") return result.Message ?? "请先提交当前稿，再点击「拉取」。";
                if (action == "merge")
                    return await merges.GenerateBranchMerge(document, path, result.Source, null);
                if (result.Plan == null) return result.Message ?? "远程历史已获取。";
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
            if (status.Session && status.Review == null) throw new InvalidOperationException("这是 WordGit 生成的临时预览或比较稿，不属于任何项目。");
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
                Kernel.ProjectCreate(folder) ?? "已设为项目。"),
                false, () => context.RefreshPane(context.VisiblePanePath()), "正在创建项目并并入已有历史……");
        }

        private void HandleProjectOverview(ProjectOverview overview)
        {
            ProjectAction action;
            string selected;
            string fileId;
            string relinkTarget;
            using (var dialog = ProjectDialog.ForProject(overview))
            {
                if (dialog.ShowDialog(DialogPlacement.Prepare(dialog, Word.Owner)) != DialogResult.OK) return;
                action = dialog.Action;
                selected = dialog.SelectedDocument;
                fileId = dialog.SelectedFileId;
                relinkTarget = dialog.RelinkTarget;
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
                context.Notice(message ?? "已关联新路径。");
                return;
            }
            var title = action == ProjectAction.Fetch ? "获取整个项目" : action == ProjectAction.Push ? "推送整个项目" : UiText.ProjectReceive;
            context.EnsureIdle(overview.Root);
            var operation = AddInContext.NewOperation();
            context.RunInBackground(overview.Root, title, async token => {
                AddInContext.OnCancel(token, operation);
                return await Task.Run(() => Kernel.ProjectSync(action, overview.Root, operation)) ?? "完成。";
            }, action != ProjectAction.Receive, () => context.RefreshPane(context.VisiblePanePath()));
        }
    }
}
