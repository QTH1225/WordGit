//! WordGit operations behind the local service and the command line. Every function here is
//! blocking and independent of HTTP; the editor add-in drives the editor itself (open, compare,
//! close, reopen) and asks these operations for everything that touches history or files.

use crate::views;
use serde::Deserialize;
use serde_json::{json, Value};
use std::collections::HashMap;
use std::path::{Path, PathBuf};
use std::sync::atomic::AtomicBool;
use std::sync::{Arc, Mutex, RwLock};
use std::time::{Duration, Instant};
use wordgit_core::fsutil::{self, FileLock};
use wordgit_core::graph;
use wordgit_core::history::{self, PreparedSnapshot, Repo};
use wordgit_core::maintenance::Maintenance;
use wordgit_core::paths::AppPaths;
use wordgit_core::project::{self, Project, Resolved};
use wordgit_core::remote::{self, REMOTE_PREFIX};
use wordgit_core::review::{self, PendingReview};
use wordgit_core::{diff, docx, journal, object_id, Error, Result};

const PLAN_LIFETIME: Duration = Duration::from_secs(600);

pub struct Context {
    pub paths: AppPaths,
    git: RwLock<Option<PathBuf>>,
    pub maintenance: Arc<Maintenance>,
    plans: Mutex<HashMap<String, ReplacePlan>>,
    cancels: Mutex<HashMap<String, Arc<AtomicBool>>>,
    progress: Mutex<HashMap<String, Value>>,
    notices: Mutex<Vec<String>>,
    /// Allows plain local directories as remotes (tests only).
    pub allow_local_remotes: bool,
}

/// What a working-copy replacement publishes once the file is swapped.
enum Publish {
    Switch { from: String, tip: String, to: String, target_tip: String },
    Commit {
        prepared: PreparedSnapshot,
        message: String,
        author: String,
        head: Option<String>,
        branch: String,
        source_branch: Option<String>,
        source_tip: Option<String>,
        /// Merge draft whose metadata is updated after a finished merge.
        draft: Option<PathBuf>,
    },
    FastForward { branch: String, head: String, reference: String, remote_tip: String },
}

/// Prepared in the background while the document is still open; applied after the editor closed it.
struct ReplacePlan {
    repo: Repo,
    document: PathBuf,
    current_hash: String,
    staged: PathBuf,
    replacement_hash: String,
    publish: Publish,
    done_message: String,
    created: Instant,
    /// Held from preparation until the swap is applied or abandoned.
    _lock: FileLock,
}

impl Context {
    pub fn new(paths: AppPaths, git: Option<PathBuf>, maintenance: Arc<Maintenance>) -> Arc<Context> {
        Arc::new(Context {
            paths,
            git: RwLock::new(git),
            maintenance,
            plans: Mutex::new(HashMap::new()),
            cancels: Mutex::new(HashMap::new()),
            progress: Mutex::new(HashMap::new()),
            notices: Mutex::new(Vec::new()),
            allow_local_remotes: std::env::var_os("WORDGIT_ALLOW_LOCAL_REMOTES").is_some(),
        })
    }

    /// Returns the cached Git executable, automatically re-locating if it was not yet found or
    /// disappeared on disk (for instance after upgrading or uninstalling system Git).
    pub fn git_path(&self) -> Option<PathBuf> {
        let cached = self.git.read().unwrap_or_else(|p| p.into_inner()).clone();
        if let Some(path) = cached {
            if path.is_file() {
                return Some(path);
            }
        }
        self.refresh_git(None)
    }

    /// Refreshes the cached Git executable after an install/repair. Uses `fallback` when running
    /// against an isolated `WORDGIT_HOME` whose root differs from the process environment.
    pub fn refresh_git(&self, fallback: Option<&Path>) -> Option<PathBuf> {
        let located = wordgit_core::git::Git::find()
            .ok()
            .filter(|path| path.is_file())
            .or_else(|| fallback.filter(|path| path.is_file()).map(Path::to_path_buf));
        *self.git.write().unwrap_or_else(|p| p.into_inner()) = located.clone();
        located
    }

    pub fn add_notices(&self, messages: Vec<String>) {
        self.notices.lock().unwrap_or_else(|p| p.into_inner()).extend(messages);
    }

    pub fn has_pending_replacement(&self) -> bool {
        let mut plans = self.plans.lock().unwrap_or_else(|p| p.into_inner());
        plans.retain(|_, plan| plan.created.elapsed() < PLAN_LIFETIME);
        !plans.is_empty()
    }

    fn repo_for_history(&self, history_path: &Path) -> Result<Repo> {
        Ok(self.resolve_history(history_path)?.0)
    }

    fn commit_hook(&self) -> history::CommitHook {
        let maintenance = Arc::clone(&self.maintenance);
        Arc::new(move |path: &Path| maintenance.schedule(path))
    }

    fn find_project(&self, document: &Path) -> Result<Option<Project>> {
        let git = self.git_path();
        Project::find(document, &self.paths.repositories(), git.as_deref(), Some(self.commit_hook()))
    }

    /// The history of a document: its own repository, or its scope in the project repository.
    fn resolve_history(&self, history_path: &Path) -> Result<(Repo, Option<(Project, Resolved)>)> {
        match self.find_project(history_path)? {
            Some(project) => {
                let resolved = project.resolve(history_path)?;
                Ok((project.file_repo(resolved.file.clone())?, Some((project, resolved))))
            }
            None => {
                let git = self.git_path();
                Ok((
                    Repo::for_document(history_path, &self.paths.repositories(), git.as_deref(), Some(self.commit_hook()))?,
                    None,
                ))
            }
        }
    }

    fn cancel_flag(&self, operation: Option<&str>) -> Arc<AtomicBool> {
        let flag = Arc::new(AtomicBool::new(false));
        if let Some(id) = operation {
            self.cancels.lock().unwrap_or_else(|p| p.into_inner()).insert(id.to_string(), Arc::clone(&flag));
        }
        flag
    }

    fn set_progress(&self, operation: Option<&str>, value: Value) {
        if let Some(id) = operation {
            self.progress.lock().unwrap_or_else(|p| p.into_inner()).insert(id.to_string(), value);
        }
    }

    fn release_operation(&self, operation: Option<&str>) {
        if let Some(id) = operation {
            self.cancels.lock().unwrap_or_else(|p| p.into_inner()).remove(id);
            self.progress.lock().unwrap_or_else(|p| p.into_inner()).remove(id);
        }
    }

    fn store_plan(&self, plan: ReplacePlan) -> String {
        let id = wordgit_core::random_hex(12);
        let mut plans = self.plans.lock().unwrap_or_else(|p| p.into_inner());
        plans.retain(|_, plan| plan.created.elapsed() < PLAN_LIFETIME);
        plans.insert(id.clone(), plan);
        id
    }
}

// ---- request types -------------------------------------------------------------------------

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct DocumentRequest {
    pub document: String,
    #[serde(default)]
    pub branch: Option<String>,
    #[serde(default)]
    pub working_only: bool,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct CommitRequest {
    pub document: String,
    pub message: String,
    #[serde(default)]
    pub author: String,
    /// The head the user saw; the commit is refused if history moved meanwhile.
    #[serde(default)]
    pub expected_head: Option<String>,
    #[serde(default)]
    pub expected_branch: Option<String>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct RevisionRequest {
    pub document: String,
    pub revision: String,
    #[serde(default)]
    pub other: Option<String>,
    #[serde(default)]
    pub current_in_memory: bool,
    #[serde(default)]
    pub author: String,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct DiffSummaryRequest {
    pub document: String,
    /// When set, summarizes `revision` against its first parent; otherwise `HEAD` vs current draft.
    #[serde(default)]
    pub revision: Option<String>,
    /// Optional unsaved snapshot path inside WordGit's sessions folder.
    #[serde(default)]
    pub current_snapshot: Option<String>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct BranchRequest {
    pub document: String,
    pub name: String,
    #[serde(default)]
    pub revision: Option<String>,
    /// Commit the working copy first with this message (switching with uncommitted changes).
    #[serde(default)]
    pub message: Option<String>,
    #[serde(default)]
    pub author: String,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct TagRequest {
    pub document: String,
    pub name: String,
    #[serde(default)]
    pub revision: Option<String>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ImportRequest {
    pub document: String,
    pub file: String,
    pub basis: String,
    #[serde(default)]
    pub branch: Option<String>,
    #[serde(default)]
    pub reviewer: Option<String>,
    #[serde(default)]
    pub archive_only: bool,
    #[serde(default)]
    pub expected_head: Option<String>,
    #[serde(default)]
    pub expected_branch: Option<String>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct MergeBranchRequest {
    pub document: String,
    pub source: String,
}

/// Like `MergeBranchRequest`, but the caller can name the submitted version a return draft was
/// based on; the add-in knows it from the import, the kernel cannot always recover it.
#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct MergeContextRequest {
    pub document: String,
    pub source: String,
    pub basis: Option<String>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct RegisterRequest {
    pub draft: String,
    pub review: ReviewInput,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ReviewInput {
    pub original: String,
    pub head: String,
    pub branch: String,
    #[serde(default)]
    pub source_branch: Option<String>,
    #[serde(default)]
    pub source_tip: Option<String>,
    #[serde(default)]
    pub apply_to_original: bool,
    #[serde(default)]
    pub record_only_merge: bool,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct FinishMergeRequest {
    pub draft: String,
    pub message: String,
    #[serde(default)]
    pub author: String,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct PlanRequest {
    pub plan: String,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct RemoteRequest {
    pub document: String,
    #[serde(default)]
    pub url: Option<String>,
    #[serde(default)]
    pub branch: Option<String>,
    #[serde(default)]
    pub operation: Option<String>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct CloneRequest {
    pub url: String,
    pub branch: String,
    pub document: String,
    #[serde(default)]
    pub operation: Option<String>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct CancelRequest {
    pub operation: String,
}

/// Installs the pinned MinGit: from `archive` (a local ZIP the user picked) or by downloading.
#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
pub struct GitInstallRequest {
    #[serde(default)]
    pub archive: Option<String>,
    #[serde(default)]
    pub operation: Option<String>,
}

#[derive(Deserialize, Default)]
pub struct EmptyRequest {}

/// A project addressed by one of its documents or by its folder.
#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ProjectRequest {
    #[serde(default)]
    pub document: Option<String>,
    #[serde(default)]
    pub folder: Option<String>,
    /// Documents to receive (`project/receive`); all incoming documents when absent.
    #[serde(default)]
    pub files: Option<Vec<String>>,
    #[serde(default)]
    pub operation: Option<String>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ProjectCloneRequest {
    pub url: String,
    #[serde(default = "main_branch")]
    pub branch: String,
    pub folder: String,
    #[serde(default)]
    pub operation: Option<String>,
}

#[derive(Deserialize)]
pub struct WorkspaceRequest {
    pub folder: PathBuf,
}

#[derive(Deserialize)]
pub struct WorkspaceOpenRequest {
    pub path: PathBuf,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ProjectRelinkRequest {
    #[serde(default)]
    pub document: Option<String>,
    #[serde(default)]
    pub folder: Option<String>,
    pub id: String,
    pub target: String,
}

fn main_branch() -> String {
    "main".into()
}

// ---- helpers -------------------------------------------------------------------------------

fn short(id: &str) -> &str {
    &id[..8.min(id.len())]
}

fn file_stem(path: &Path) -> String {
    path.file_stem().map(|s| s.to_string_lossy().into_owned()).unwrap_or_else(|| "文档".into())
}

/// A saved local `.docx` the service can read.
fn document_path(document: &str) -> Result<PathBuf> {
    if document.trim().is_empty() {
        return Err(Error::invalid("请先将这份文档保存为本地 .docx。"));
    }
    if document.contains("://") {
        return Err(Error::invalid("WordGit 需要可直接读取的本地 .docx。云文档请先另存一份到本地文件夹。"));
    }
    let path = fsutil::full_path(Path::new(document));
    let is_docx = path.extension().and_then(|e| e.to_str()).is_some_and(|e| e.eq_ignore_ascii_case("docx"));
    if !is_docx {
        return Err(Error::invalid("WordGit 只支持 .docx。请先另存为 .docx 格式。"));
    }
    if !path.is_file() {
        return Err(Error::invalid(format!("找不到文档：{}。请先保存。", path.display())));
    }
    Ok(path)
}

fn revisions_json(repo: &Repo, revisions: &[history::Revision], head: Option<&str>) -> Value {
    let _ = repo;
    json!({ "history": revisions, "graph": graph::layout(revisions, head) })
}

struct Opened {
    path: PathBuf,
    review: Option<PendingReview>,
    history_path: PathBuf,
    repo: Repo,
    /// The document's project and its place in it, for a document inside a project folder.
    project: Option<(Project, Resolved)>,
}

impl Opened {
    fn working_state(&self, head: Option<&str>) -> Result<&'static str> {
        let Some(tip) = head else { return Ok("noCommit") };
        if self.review.is_some() {
            return Ok("review");
        }
        Ok(if fsutil::file_checksum(&self.path)? == self.repo.snapshot_checksum(tip)? { "clean" } else { "changed" })
    }

    /// The repository to commit to. A project document is registered with its first commit;
    /// the caller holds the repository lock.
    fn commit_repo(&self, lock: &FileLock) -> Result<Repo> {
        match &self.project {
            Some((project, resolved)) if !resolved.registered => project.file_repo(project.register(&self.history_path, lock)?),
            _ => Ok(self.repo.clone()),
        }
    }

    fn project_json(&self) -> Value {
        match &self.project {
            None => Value::Null,
            Some((project, resolved)) => json!({
                "root": project.root(),
                "name": views::folder_name(project.root()),
                "path": resolved.file.path,
                "fileId": resolved.file.id,
                "registered": resolved.registered,
            }),
        }
    }
}

impl Context {
    fn open(&self, document: &str) -> Result<Opened> {
        let path = document_path(document)?;
        let review = PendingReview::load(&self.paths, &path)?;
        let history_path = review::history_path(&self.paths, &path)?;
        let (repo, project) = self.resolve_history(&history_path)?;
        if let Some(notice) = project.as_ref().and_then(|(_, resolved)| resolved.notice.clone()) {
            self.add_notices(vec![notice]);
        }
        Ok(Opened { path, review, history_path, repo, project })
    }

    /// The original document of an action that must run on the original (not a merge draft).
    fn open_original(&self, document: &str, action: &str) -> Result<Opened> {
        let opened = self.open(document)?;
        if opened.review.is_some() {
            return Err(Error::invalid(format!("请在原文档中{action}。")));
        }
        Ok(opened)
    }
}

/// Fails unless the working copy equals the branch tip (merges start from committed content).
fn check_merge_target(repo: &Repo, path: &Path, tip: &str) -> Result<()> {
    review::ensure_replaceable(path)?;
    if fsutil::file_checksum(path)? != repo.snapshot_checksum(tip)? {
        return Err(Error::invalid("请先提交当前分支的修改，再生成合并稿。"));
    }
    Ok(())
}

// ---- operations ----------------------------------------------------------------------------

impl Context {
    pub fn ping(&self) -> Value {
        json!({
            "ok": true,
            "service": "wordgit",
            "version": env!("CARGO_PKG_VERSION"),
            "api": 1,
            "os": std::env::consts::OS,
            "arch": std::env::consts::ARCH,
            "home": self.paths.root,
            "dataDirectory": self.paths.data_directory(),
            "sessions": self.paths.sessions(),
            "logDirectory": self.paths.log_file().parent(),
            "git": self.git_info(),
        })
    }

    /// The Git in use (path, version, where it came from) and the MinGit WordGit would download.
    pub fn git_info(&self) -> Value {
        let pin = wordgit_core::mingit::pin();
        let located = match self.git_path() {
            Some(path) => Ok(wordgit_core::git::GitLocation {
                version: wordgit_core::git::version_of(&path)
                    .map(|(a, b, c)| format!("{a}.{b}.{c}"))
                    .unwrap_or_default(),
                source: if path.starts_with(wordgit_core::mingit::tools_root(&self.paths.root)) {
                    wordgit_core::git::GitSource::Bundled
                } else if std::env::var_os("WORDGIT_GIT").is_some_and(|v| Path::new(&v) == path.as_path()) {
                    wordgit_core::git::GitSource::Explicit
                } else {
                    wordgit_core::git::GitSource::System
                },
                path,
            }),
            None => wordgit_core::git::Git::locate(),
        };
        let mut info = match located {
            Ok(location) => json!({ "found": true, "path": location.path, "version": location.version, "source": location.source }),
            Err(error) => json!({ "found": false, "error": error.to_string() }),
        };
        info["downloadable"] = json!(cfg!(windows));
        info["pinnedVersion"] = json!(pin.version);
        info["pinnedFile"] = json!(pin.file);
        info["pinnedInstalled"] = json!(wordgit_core::mingit::pinned_installed(&self.paths.root));
        views::git(&mut info);
        info
    }

    pub fn git_status(&self, _request: &EmptyRequest) -> Result<Value> {
        Ok(self.git_info())
    }

    /// Downloads (or imports) the pinned MinGit. Long-running; cancellable and observable via `operation`.
    pub fn git_install(&self, request: &GitInstallRequest) -> Result<Value> {
        if !cfg!(windows) {
            return Err(Error::invalid("只有 Windows 版 WordGit 需要下载 Git；请用系统包管理器安装 Git。"));
        }
        let root = self.paths.root.clone();
        let operation = request.operation.as_deref();
        let executable = self.with_cancel(operation, |cancel| {
            match request.archive.as_deref().filter(|a| !a.trim().is_empty()) {
                Some(archive) => {
                    self.set_progress(operation, views::archive_install_progress());
                    wordgit_core::mingit::install_archive(&root, Path::new(archive))
                }
                None => {
                    let mut last_emit = Instant::now() - Duration::from_secs(1);
                    let mut last_host = String::new();
                    wordgit_core::mingit::ensure(&root, cancel, &mut |done, total, host| {
                        let completed = total > 0 && done >= total;
                        if done == 0 || completed || host != last_host || last_emit.elapsed() >= Duration::from_millis(120) {
                            last_emit = Instant::now();
                            last_host = host.to_string();
                            self.set_progress(operation, views::download_progress(done, total, host));
                        }
                    })
                }
            }
        })?;
        // Hot-reload the running service's cached Git path so new commits/remotes pick up the
        // installed MinGit immediately without restarting wordgit.exe.
        self.refresh_git(Some(&executable));
        let version = wordgit_core::git::version_of(&executable).map(|(a, b, c)| format!("{a}.{b}.{c}")).unwrap_or_default();
        Ok(json!({
            "path": executable,
            "version": version,
            "message": format!("Git {version} 已安装，可以继续使用 WordGit。"),
        }))
    }

    pub fn take_notices(&self) -> Value {
        let notices = std::mem::take(&mut *self.notices.lock().unwrap_or_else(|p| p.into_inner()));
        json!({ "notices": notices })
    }

    /// Everything the history pane needs for one document. `workingView` and `view` hold the
    /// pane's display lines (see [`views`]).
    pub fn status(&self, request: &DocumentRequest) -> Result<Value> {
        let path = document_path(&request.document)?;
        let review = PendingReview::load(&self.paths, &path)?;
        if review.is_none() && self.paths.is_session_file(&path) {
            return Ok(json!({
                "document": path, "session": true,
                "workingView": views::session_working(), "view": views::session_status(),
            }));
        }
        let opened = self.open(&request.document)?;
        let pending_merge = opened.review.as_ref().is_some_and(PendingReview::is_pending_merge);
        if request.working_only {
            let head = opened.repo.head()?;
            let working_state = opened.working_state(head.as_deref())?;
            return Ok(json!({ "workingState": working_state, "workingView": views::working(working_state, pending_merge) }));
        }
        let view = opened.repo.read_view()?;
        let head = view.remote.local_tip.clone();
        let working_state = opened.working_state(head.as_deref())?;
        let graph = graph::layout(&view.history, head.as_deref());
        let project_name = opened.project.as_ref().map(|(project, _)| views::folder_name(project.root()));
        let display = views::status(
            &view.remote.local_branch,
            &view.branches,
            &views::folder_name(&opened.history_path),
            review.as_ref(),
            &view.remote,
            project_name.as_deref(),
        );
        Ok(json!({
            "document": path,
            "session": false,
            "historyPath": opened.history_path,
            "repository": opened.repo.path(),
            "project": opened.project_json(),
            "review": review,
            "branch": view.remote.local_branch,
            "head": head,
            "branches": view.branches,
            "remote": view.remote,
            "history": view.history,
            "graph": graph,
            "workingState": working_state,
            "workingView": views::working(working_state, pending_merge),
            "view": display,
        }))
    }

    pub fn history(&self, request: &DocumentRequest) -> Result<Value> {
        let opened = self.open(&request.document)?;
        let revisions = opened.repo.history(request.branch.as_deref())?;
        let head = opened.repo.head()?;
        Ok(revisions_json(&opened.repo, &revisions, head.as_deref()))
    }

    pub fn commit(&self, request: &CommitRequest) -> Result<Value> {
        let opened = self.open(&request.document)?;
        let repo = &opened.repo;
        let branch = repo.active_branch()?;
        let head = repo.head()?;
        if request.expected_branch.as_ref().is_some_and(|expected| expected != &branch) {
            return Err(Error::invalid("分支已变化，请刷新后再操作。"));
        }
        if let Some(expected) = &request.expected_head {
            if head.as_deref() != Some(expected.as_str()) {
                return Err(Error::invalid("分支或版本历史已变化。请刷新后再操作。"));
            }
        }
        if let Some(review) = &opened.review {
            if head.as_deref() != Some(review.head.as_str()) || branch != review.branch {
                return Err(Error::invalid("审阅期间原文档的历史已更新。请先比较最新版本，再重新合并。"));
            }
            if review.source_branch.is_some() || review.apply_to_original {
                return Err(Error::invalid("这是待完成的合并稿，请点击「完成合并」。"));
            }
        }
        let id = {
            let lock = repo.lock()?;
            let repo = opened.commit_repo(&lock)?;
            repo.commit_file(&opened.path, &request.message, &request.author, head.as_deref(), Some(&branch), None, None)?
        };
        if let Some(mut review) = opened.review {
            if id.is_some() || review.is_pending_merge() {
                review.record_only_merge = false;
                review.save(&opened.path, id.as_deref().or(head.as_deref()).unwrap_or_default())?;
            }
        }
        let message = match &id {
            Some(id) => format!("已提交 {}。提交时保存的版本已入库，之后的编辑可继续提交。", short(id)),
            None => "文件内容与最新提交一致。".into(),
        };
        Ok(json!({ "commit": id, "message": message, "branch": branch }))
    }

    pub fn create_branch(&self, request: &BranchRequest) -> Result<Value> {
        let opened = self.open_original(&request.document, "新建分支")?;
        let revision = match &request.revision {
            Some(revision) => revision.clone(),
            None => opened.repo.head()?.ok_or_else(|| Error::invalid("还没有版本，请先提交。"))?,
        };
        let _lock = opened.repo.lock()?;
        opened.repo.create_branch(request.name.trim(), &revision)?;
        Ok(json!({ "message": format!("已创建分支「{}」，当前仍在「{}」。", request.name.trim(), opened.repo.active_branch()?) }))
    }

    pub fn deletable_branches(&self, request: &DocumentRequest) -> Result<Value> {
        let opened = self.open_original(&request.document, "删除分支")?;
        let branch = opened.repo.active_branch()?;
        let head = opened.repo.head()?.ok_or_else(|| Error::invalid("还没有版本，请先提交。"))?;
        let branches: Vec<String> =
            opened.repo.branches(Some(&head))?.into_iter().filter(|b| !b.eq_ignore_ascii_case(&branch)).collect();
        let items = branches
            .iter()
            .map(|name| Ok(views::deletable_branch(name, opened.repo.branch_tip(name)?.as_deref(), &branch)))
            .collect::<Result<Vec<_>>>()?;
        Ok(json!({ "branches": branches, "current": branch, "items": items }))
    }

    pub fn delete_branch(&self, request: &BranchRequest) -> Result<Value> {
        let opened = self.open_original(&request.document, "删除分支")?;
        let repo = &opened.repo;
        let current = repo.active_branch()?;
        let head = repo.head()?.ok_or_else(|| Error::invalid("还没有版本，请先提交。"))?;
        let tip = repo.branch_tip(&request.name)?.ok_or_else(|| Error::invalid("找不到要删除的分支。"))?;
        let _lock = repo.lock()?;
        repo.delete_merged_branch(&current, &head, &request.name, &tip)?;
        Ok(json!({ "message": format!("已删除分支「{}」。", request.name) }))
    }

    pub fn create_tag(&self, request: &TagRequest) -> Result<Value> {
        let opened = self.open_original(&request.document, "添加里程碑标签")?;
        let revision = match &request.revision {
            Some(revision) => revision.clone(),
            None => opened.repo.head()?.ok_or_else(|| Error::invalid("还没有版本，请先提交。"))?,
        };
        let name = request.name.trim();
        let _lock = opened.repo.lock()?;
        opened.repo.create_tag(name, &revision)?;
        Ok(json!({ "message": format!("已添加里程碑标签「{name}」。") }))
    }

    pub fn delete_tag(&self, request: &TagRequest) -> Result<Value> {
        let opened = self.open_original(&request.document, "移除里程碑标签")?;
        let name = request.name.trim();
        let _lock = opened.repo.lock()?;
        opened.repo.delete_tag(name)?;
        Ok(json!({ "message": format!("已移除里程碑标签「{name}」。") }))
    }

    /// Restores a revision to a fresh session file for read-only preview.
    pub fn preview(&self, request: &RevisionRequest) -> Result<Value> {
        let opened = self.open(&request.document)?;
        let folder = self.paths.new_session()?;
        let file = folder.join(format!("{}-{}.docx", file_stem(&opened.history_path), short(&request.revision)));
        history::extract_to_file(&opened.repo, &request.revision, &file)?;
        Ok(json!({ "file": file }))
    }

    /// Saves a revision as a new document next to the original, never overwriting a file.
    pub fn export(&self, request: &RevisionRequest) -> Result<Value> {
        let opened = self.open(&request.document)?;
        let folder = opened.history_path.parent().map(Path::to_path_buf).unwrap_or_default();
        let stem = format!("{}-{}", file_stem(&opened.history_path), short(&request.revision));
        let mut file = folder.join(format!("{stem}.docx"));
        let mut index = 2;
        while file.exists() {
            file = folder.join(format!("{stem}-{index}.docx"));
            index += 1;
        }
        history::extract_to_file(&opened.repo, &request.revision, &file)?;
        Ok(json!({ "file": file, "message": format!("已另存为：{}", file.display()) }))
    }

    /// Files for comparing a revision with the current draft, or two revisions.
    pub fn compare_files(&self, request: &RevisionRequest) -> Result<Value> {
        let opened = self.open(&request.document)?;
        let folder = self.paths.new_session()?;
        let left = folder.join("基准版本.docx");
        history::extract_to_file(&opened.repo, &request.revision, &left)?;
        let right = match &request.other {
            Some(other) => {
                let file = folder.join("修订版本.docx");
                history::extract_to_file(&opened.repo, other, &file)?;
                file
            }
            None if request.current_in_memory => folder.join("当前稿.xml"),
            None => {
                let file = folder.join("当前稿.docx");
                fsutil::copy_shared(&opened.path, &file)?;
                file
            }
        };
        Ok(json!({ "session": folder, "original": left, "revised": right }))
    }

    /// Semantic diff summary and local commit message suggestion for either the working draft
    /// (against `HEAD`) or a specific historical revision (against its first parent).
    pub fn diff_summary(&self, request: &DiffSummaryRequest) -> Result<Value> {
        struct TempDir(PathBuf);
        impl Drop for TempDir {
            fn drop(&mut self) {
                let _ = std::fs::remove_dir_all(&self.0);
            }
        }

        let opened = self.open(&request.document)?;
        let document_name = views::folder_name(&opened.history_path);
        let with_view = |summary: diff::DiffSummary, revision: Option<&str>| -> Result<Value> {
            let view = views::diff_summary(&document_name, revision, &summary.suggested_subject, &summary.diff_text);
            let mut value = serde_json::to_value(summary).map_err(|_| Error::data("无法序列化变更摘要。"))?;
            value["view"] = view;
            Ok(value)
        };
        if let Some(revision) = request.revision.as_deref().filter(|r| !r.trim().is_empty()) {
            let revision = object_id(revision.trim())?;
            let temp = TempDir(self.paths.new_session()?);
            let right = temp.0.join("revised.docx");
            history::extract_to_file(&opened.repo, &revision, &right)?;
            let parent = opened.repo.first_parent(&revision)?;
            let left = match parent.as_deref() {
                Some(base) => {
                    let file = temp.0.join("base.docx");
                    history::extract_to_file(&opened.repo, base, &file)?;
                    Some(file)
                }
                None => None,
            };
            let summary = diff::diff_files(left.as_deref(), &right, false)?;
            return with_view(summary, Some(&revision));
        }

        let snapshot = match request.current_snapshot.as_deref().filter(|s| !s.trim().is_empty()) {
            Some(raw) => {
                let full = fsutil::full_path(Path::new(raw));
                if !self.paths.is_session_file(&full) || !full.is_file() {
                    return Err(Error::invalid("无效的临时文档快照路径。"));
                }
                Some(full)
            }
            None => None,
        };
        let revised_path = snapshot.as_deref().unwrap_or(&opened.path);
        let head = opened.repo.head()?;
        let summary = match head.as_deref() {
            None => diff::diff_files(None, revised_path, false)?,
            Some(tip) => {
                let identical = snapshot.is_none()
                    && fsutil::file_checksum(revised_path)? == opened.repo.snapshot_checksum(tip)?;
                if identical {
                    diff::DiffSummary::unchanged_from_head()
                } else {
                    let temp = TempDir(self.paths.new_session()?);
                    let left = temp.0.join("head.docx");
                    history::extract_to_file(&opened.repo, tip, &left)?;
                    diff::diff_files(Some(&left), revised_path, false)?
                }
            }
        };
        with_view(summary, None)
    }

    /// Prepares switching the working copy to another branch.
    pub fn switch_prepare(&self, request: &BranchRequest) -> Result<Value> {
        let opened = self.open_original(&request.document, "切换分支")?;
        let repo = opened.repo.clone();
        review::ensure_replaceable(&opened.path)?;
        let from = repo.active_branch()?;
        let expected = repo.head()?.ok_or_else(|| Error::invalid("还没有版本，请先提交。"))?;
        let target = request.name.clone();
        let target_tip = repo.branch_tip(&target)?.ok_or_else(|| Error::invalid("找不到目标分支。"))?;
        let lock = repo.lock()?;
        let tip = match &request.message {
            Some(message) => repo
                .commit_file(&opened.path, message, &request.author, Some(&expected), Some(&from), None, None)?
                .unwrap_or(expected),
            None => {
                if fsutil::file_checksum(&opened.path)? != repo.snapshot_checksum(&expected)? {
                    return Err(Error::invalid("当前稿有未提交的修改，请先提交再切换。"));
                }
                expected
            }
        };
        let staged = self.paths.new_session()?.join("切换目标.docx");
        history::extract_to_file(&repo, &target_tip, &staged)?;
        let current_hash = repo.snapshot_checksum(&tip)?;
        let replacement_hash = repo.snapshot_checksum(&target_tip)?;
        let changes_file = current_hash != replacement_hash;
        let plan = self.store_plan(ReplacePlan {
            repo,
            document: opened.path.clone(),
            current_hash,
            staged,
            replacement_hash,
            publish: Publish::Switch { from, tip, to: target.clone(), target_tip },
            done_message: format!("已切换到「{target}」。"),
            created: Instant::now(),
            _lock: lock,
        });
        Ok(json!({ "plan": plan, "document": opened.path, "changesFile": changes_file }))
    }

    /// Prepares restoring an old version: the current draft is committed first.
    pub fn restore_prepare(&self, request: &RevisionRequest) -> Result<Value> {
        let opened = self.open_original(&request.document, "恢复旧版")?;
        let repo = opened.repo.clone();
        review::ensure_replaceable(&opened.path)?;
        let lock = repo.lock()?;
        let current_hash = fsutil::file_checksum(&opened.path)?;
        let old_hash = repo.snapshot_checksum(&request.revision)?;
        if current_hash == old_hash {
            return Ok(json!({ "unchanged": true, "message": "当前稿已经与所选旧版一致。" }));
        }
        let branch = repo.active_branch()?;
        let head = repo.head()?;
        let head = repo
            .commit_file(&opened.path, "恢复前保存当前稿", &request.author, head.as_deref(), Some(&branch), None, None)?
            .or(head);
        let prepared = repo.prepared_from_revision(&request.revision)?;
        let staged = self.paths.new_session()?.join("恢复版本.docx");
        history::extract_to_file(&repo, &request.revision, &staged)?;
        let plan = self.store_plan(ReplacePlan {
            repo,
            document: opened.path.clone(),
            current_hash,
            staged,
            replacement_hash: old_hash,
            publish: Publish::Commit {
                prepared,
                message: format!("恢复版本 {}", short(&request.revision)),
                author: request.author.clone(),
                head,
                branch,
                source_branch: None,
                source_tip: None,
                draft: None,
            },
            done_message: "已恢复旧版。".into(),
            created: Instant::now(),
            _lock: lock,
        });
        Ok(json!({ "plan": plan, "document": opened.path, "changesFile": true }))
    }

    /// Prepares writing a finished merge draft back to the original and committing it.
    pub fn finish_merge_prepare(&self, request: &FinishMergeRequest) -> Result<Value> {
        let draft = document_path(&request.draft)?;
        let review = PendingReview::load(&self.paths, &draft)?.ok_or_else(|| Error::invalid("这不是待完成的合并稿。"))?;
        if !(review.source_branch.is_some() || review.apply_to_original) {
            return Err(Error::invalid("这份合并稿直接提交即可。"));
        }
        let repo = self.repo_for_history(&review.original)?;
        if repo.active_branch()? != review.branch || repo.head()?.as_deref() != Some(review.head.as_str()) {
            return Err(Error::invalid("审阅期间原文档的历史已更新。请先比较最新版本，再重新合并。"));
        }
        if let Some(source) = &review.source_branch {
            if repo.branch_tip(source)? != review.source_tip {
                return Err(Error::invalid("来源分支已更新，请重新生成合并修订稿。"));
            }
        }
        review::ensure_replaceable(&review.original)?;
        let lock = repo.lock()?;
        let prepared = repo.prepare_snapshot_file(&draft)?;
        let head_hash = repo.snapshot_checksum(&review.head)?;
        let staged = self.paths.new_session()?.join("合并结果.docx");
        fsutil::copy_shared(&draft, &staged)?;
        if fsutil::file_checksum(&staged)? != prepared.checksum {
            return Err(Error::invalid("合并稿在准备期间被修改，请保存后重试。"));
        }
        let summary = match &review.source_branch {
            Some(source) => format!("已合并「{}」到「{}」", remote::reference_label(source), review.branch),
            None => format!("已将返稿合并到「{}」", review.branch),
        };
        let changes_file = head_hash != prepared.checksum;
        let plan = self.store_plan(ReplacePlan {
            repo,
            document: review.original.clone(),
            current_hash: head_hash,
            staged,
            replacement_hash: prepared.checksum.clone(),
            publish: Publish::Commit {
                prepared,
                message: request.message.clone(),
                author: request.author.clone(),
                head: Some(review.head.clone()),
                branch: review.branch.clone(),
                source_branch: review.source_branch.clone(),
                source_tip: review.source_tip.clone(),
                draft: Some(draft),
            },
            done_message: summary,
            created: Instant::now(),
            _lock: lock,
        });
        Ok(json!({ "plan": plan, "document": review.original, "changesFile": changes_file }))
    }

    /// Swaps the working copy and publishes. The editor must have closed the document.
    pub fn apply_plan(&self, request: &PlanRequest) -> Result<Value> {
        let plan = self
            .plans
            .lock()
            .unwrap_or_else(|p| p.into_inner())
            .remove(&request.plan)
            .ok_or_else(|| Error::invalid("操作已过期，请重新开始。"))?;
        let mut commit: Option<String> = None;
        let repo = plan.repo.clone();
        let mut publish = || -> Result<()> {
            match &plan.publish {
                Publish::Switch { from, tip, to, target_tip } => repo.switch(from, tip, to, target_tip),
                Publish::Commit { prepared, message, author, head, branch, source_branch, source_tip, .. } => {
                    commit = repo.commit_prepared(
                        prepared,
                        message,
                        author,
                        head.as_deref(),
                        Some(branch),
                        source_branch.as_deref(),
                        source_tip.as_deref(),
                    )?;
                    Ok(())
                }
                Publish::FastForward { branch, head, reference, remote_tip } => {
                    repo.fast_forward_remote(branch, head, reference, remote_tip)
                }
            }
        };
        let result = review::replace_working_copy(
            &plan.repo,
            &plan.document,
            &plan.current_hash,
            &plan.staged,
            &plan.replacement_hash,
            &mut publish,
        );
        fsutil::try_remove(&plan.staged);
        result?;
        let mut message = plan.done_message.clone();
        if let Publish::Commit { draft: Some(draft), head, .. } = &plan.publish {
            if let Some(mut review) = PendingReview::load(&self.paths, draft)? {
                review.source_branch = None;
                review.source_tip = None;
                review.apply_to_original = false;
                review.save(draft, commit.as_deref().or(head.as_deref()).unwrap_or_default())?;
            }
            message = match &commit {
                Some(id) => format!("{message}，提交 {}。", short(id)),
                None => "合并结果与最新提交一致。".into(),
            };
        } else if let (Publish::Commit { .. }, Some(id)) = (&plan.publish, &commit) {
            message = format!("已恢复并创建新提交 {}。", short(id));
        }
        Ok(json!({ "message": message, "commit": commit, "document": plan.document }))
    }

    pub fn cancel_plan(&self, request: &PlanRequest) -> Value {
        let removed = self.plans.lock().unwrap_or_else(|p| p.into_inner()).remove(&request.plan);
        if let Some(plan) = removed {
            fsutil::try_remove(&plan.staged);
        }
        json!({ "ok": true })
    }

    pub fn collaboration_plan(&self, request: &crate::collaboration::CollaborationRequest) -> Result<Value> {
        crate::collaboration::plan(request)
    }

    /// Files and options for merging a branch (or the remote branch) into the current one. The
    /// add-in builds the draft from them with the editor's compare function.
    pub fn merge_branch_plan(&self, request: &MergeBranchRequest) -> Result<Value> {
        let opened = self.open_original(&request.document, "合并分支")?;
        let repo = &opened.repo;
        let branch = repo.active_branch()?;
        let tip = repo.head()?.ok_or_else(|| Error::invalid("还没有版本，请先提交。"))?;
        check_merge_target(repo, &opened.path, &tip)?;
        let source_tip = repo.branch_tip(&request.source)?.ok_or_else(|| Error::invalid("找不到来源分支。"))?;
        if repo.is_ancestor(&source_tip, &tip)? {
            return Ok(json!({ "upToDate": true, "message": "来源分支的提交已包含在当前分支。" }));
        }
        let imported = repo.imported_review_base(&source_tip)?;
        let basis = match &imported {
            Some(basis) => basis.clone(),
            None => repo.merge_base(&tip, &source_tip)?,
        };
        let label = remote::reference_label(&request.source);
        let incoming_author = if imported.is_some() { repo.revision_author(&source_tip)? } else { label.clone() };
        let preserve = imported.is_some() || request.source.starts_with(REMOTE_PREFIX);
        let folder = self.paths.new_session()?;
        let files = self.three_way_files(repo, &folder, &basis, &tip, &source_tip)?;
        let draft = folder.join(format!("{}-分支合并稿.docx", file_stem(&opened.path)));
        Ok(json!({
            "draft": draft,
            "basis": files.0, "target": files.1, "incoming": files.2,
            "basisIsTarget": files.3,
            "incomingAuthor": incoming_author,
            "preserveIncoming": preserve,
            "review": {
                "original": opened.path, "head": tip, "branch": branch,
                "sourceBranch": request.source, "sourceTip": source_tip,
            },
            "notice": format!("已打开「{label} → {branch}」的修订稿。请接受或拒绝修订，再点击「完成合并」。"),
        }))
    }

    /// Everything the Word add-in needs to build a branch-merge draft.
    ///
    /// Same three-way files as `merge_branch_plan`, plus the return-draft history of the incoming
    /// branch: which version the return was based on and which earlier rounds of that same review
    /// already went into this branch. The add-in merges a repeated return on top of the last round
    /// instead of re-merging the whole return, which would duplicate text.
    pub fn merge_context(&self, request: &MergeContextRequest) -> Result<Value> {
        let opened = self.open_original(&request.document, "合并分支")?;
        let repo = &opened.repo;
        let branch = repo.active_branch()?;
        let tip = repo.head()?.ok_or_else(|| Error::invalid("还没有版本，请先提交。"))?;
        check_merge_target(repo, &opened.path, &tip)?;
        let source_tip = repo.branch_tip(&request.source)?.ok_or_else(|| Error::invalid("找不到来源分支。"))?;
        if repo.is_ancestor(&source_tip, &tip)? {
            return Ok(json!({ "upToDate": true, "message": "来源分支的提交已包含在当前分支。" }));
        }
        let imported = repo.imported_review_base(&source_tip)?;
        let submitted = request.basis.clone().or_else(|| imported.clone());
        let basis = match &submitted {
            Some(base) => base.clone(),
            None => repo.merge_base(&tip, &source_tip)?,
        };
        let label = remote::reference_label(&request.source);
        let preserve = imported.is_some() || request.source.starts_with(REMOTE_PREFIX);
        let folder = self.paths.new_session()?;
        let files = self.three_way_files(repo, &folder, &basis, &tip, &source_tip)?;
        let mut previous = Vec::new();
        if submitted.is_some() {
            for (index, revision) in repo.previously_merged_returns(&tip, &basis)?.into_iter().enumerate() {
                let file = folder.join(format!("历史返稿-{}.docx", index + 1));
                history::extract_to_file(repo, &revision, &file)?;
                previous.push(json!({ "id": revision, "file": file }));
            }
        }
        let draft = folder.join(format!("{}-分支合并稿.docx", file_stem(&opened.path)));
        Ok(json!({
            "draft": draft,
            "basis": files.0, "target": files.1, "incoming": files.2,
            "basisIsTarget": files.3,
            "incomingAuthor": label,
            "preserveIncoming": preserve,
            "submittedBase": submitted,
            "previousReturns": previous,
            "targetBranch": branch, "sourceBranch": request.source,
            "review": {
                "original": opened.path, "head": tip, "branch": branch,
                "sourceBranch": request.source, "sourceTip": source_tip,
            },
            "notice": format!("已打开「{label} → {branch}」的修订稿。请接受或拒绝修订，再点击「完成合并」。"),
        }))
    }

    fn three_way_files(&self, repo: &Repo, folder: &Path, basis: &str, target: &str, incoming: &str) -> Result<(PathBuf, PathBuf, PathBuf, bool)> {
        let basis_file = folder.join("共同基准.docx");
        let target_file = folder.join("当前分支.docx");
        let incoming_file = folder.join("来源分支.docx");
        history::extract_to_file(repo, basis, &basis_file)?;
        history::extract_to_file(repo, target, &target_file)?;
        history::extract_to_file(repo, incoming, &incoming_file)?;
        let same = repo.snapshot_checksum(basis)? == repo.snapshot_checksum(target)?;
        Ok((basis_file, target_file, incoming_file, same))
    }

    /// Preserves the original return as a commit, optionally exposes it as a local branch, and
    /// prepares a merge for clients that request the combined operation.
    pub fn import_review(&self, request: &ImportRequest) -> Result<Value> {
        let opened = self.open_original(&request.document, "处理返稿")?;
        let repo = &opened.repo;
        let file = fsutil::full_path(Path::new(request.file.trim()));
        let is_docx = file.extension().and_then(|e| e.to_str()).is_some_and(|e| e.eq_ignore_ascii_case("docx"));
        if !file.is_file() || !is_docx {
            return Err(Error::invalid("请选择已经保存的 .docx 返稿。"));
        }
        if fsutil::same_path(&file, &opened.path) {
            return Err(Error::invalid("请选择收到的返稿文件。"));
        }
        docx::validate_file(&file)?;
        let prepare_merge = request.branch.is_none() && !request.archive_only;
        let imported = {
            let _lock = repo.lock()?;
            let branch = repo.active_branch()?;
            let tip = repo.head()?.ok_or_else(|| Error::invalid("还没有版本，请先提交。"))?;
            if request.expected_head.as_ref().is_some_and(|expected| expected != &tip)
                || request.expected_branch.as_ref().is_some_and(|expected| expected != &branch)
            {
                return Err(Error::invalid("当前分支或提交已变化，请刷新后重新导入。"));
            }
            if prepare_merge {
                check_merge_target(repo, &opened.path, &tip)?;
            }
            repo.import_review_file(&file, &request.basis, request.branch.as_deref().map(str::trim),
                request.reviewer.as_deref().unwrap_or("返稿"), &branch, &tip)?
        };
        let mut result = if prepare_merge {
            self.merge_branch_plan(&MergeBranchRequest { document: request.document.clone(), source: imported.source.clone() })?
        } else {
            json!({})
        };
        let message = if result["upToDate"] == true {
            "这份返稿已经合入当前分支。".to_string()
        } else {
            let label = if imported.reused { "已复用原始返稿" } else { "已归档原始返稿" };
            match &imported.branch {
                Some(name) => format!("{label} {}，分支「{name}」。", short(&imported.commit)),
                None => format!("{label} {}。", short(&imported.commit)),
            }
        };
        result["message"] = json!(message);
        result["commit"] = json!(imported.commit);
        result["source"] = json!(imported.source);
        result["branch"] = json!(imported.branch);
        result["reused"] = json!(imported.reused);
        Ok(result)
    }

    /// Files for merging two historical versions into a draft that is then committed normally.
    pub fn merge_versions_plan(&self, request: &RevisionRequest) -> Result<Value> {
        let opened = self.open_original(&request.document, "合并两个版本")?;
        let other = request.other.clone().ok_or_else(|| Error::invalid("请选择两个版本。"))?;
        let branch = opened.repo.active_branch()?;
        let tip = opened.repo.head()?.ok_or_else(|| Error::invalid("还没有版本，请先提交。"))?;
        let folder = self.paths.new_session()?;
        let original = folder.join("基准版本.docx");
        let revised = folder.join("修订版本.docx");
        history::extract_to_file(&opened.repo, &request.revision, &original)?;
        history::extract_to_file(&opened.repo, &other, &revised)?;
        Ok(json!({
            "draft": folder.join(format!("{}-合并稿.docx", file_stem(&opened.path))),
            "original": original, "revised": revised,
            "review": { "original": opened.path, "head": tip, "branch": branch, "recordOnlyMerge": true },
            "notice": "已打开合并稿。请接受或拒绝修订，再点击「完成合并」。",
        }))
    }

    /// Records the merge draft the add-in saved, tying it to the original history.
    pub fn register_review(&self, request: &RegisterRequest) -> Result<Value> {
        let draft = document_path(&request.draft)?;
        if !self.paths.is_session_file(&draft) {
            return Err(Error::invalid("合并稿必须保存在 WordGit 的会话目录中。"));
        }
        let input = &request.review;
        let review = PendingReview {
            original: fsutil::full_path(Path::new(&input.original)),
            head: wordgit_core::object_id(&input.head)?,
            branch: input.branch.clone(),
            source_branch: input.source_branch.clone(),
            source_tip: input.source_tip.clone(),
            apply_to_original: input.apply_to_original,
            record_only_merge: input.record_only_merge,
        };
        review.save(&draft, &review.head)?;
        Ok(json!({ "ok": true }))
    }

    // ---- remote ------------------------------------------------------------------------------

    fn with_cancel<T>(&self, operation: Option<&str>, run: impl FnOnce(&AtomicBool) -> Result<T>) -> Result<T> {
        struct OperationGuard<'a> {
            ctx: &'a Context,
            operation: Option<String>,
        }
        impl Drop for OperationGuard<'_> {
            fn drop(&mut self) {
                self.ctx.release_operation(self.operation.as_deref());
            }
        }
        let flag = self.cancel_flag(operation);
        let _guard = OperationGuard { ctx: self, operation: operation.map(str::to_owned) };
        run(&flag)
    }

    pub fn cancel(&self, request: &CancelRequest) -> Value {
        if let Some(flag) = self.cancels.lock().unwrap_or_else(|p| p.into_inner()).get(&request.operation) {
            flag.store(true, std::sync::atomic::Ordering::SeqCst);
        }
        json!({ "ok": true })
    }

    pub fn operation_progress(&self, request: &CancelRequest) -> Value {
        if let Some(entry) = self.progress.lock().unwrap_or_else(|p| p.into_inner()).get(&request.operation) {
            return entry.clone();
        }
        let active = self.cancels.lock().unwrap_or_else(|p| p.into_inner()).contains_key(&request.operation);
        json!({ "active": active })
    }

    pub fn remote_link(&self, request: &RemoteRequest) -> Result<Value> {
        let opened = self.open_original(&request.document, "关联远程仓库")?;
        let url = request.url.clone().ok_or_else(|| Error::invalid("请输入仓库地址。"))?;
        let branch = request.branch.clone().unwrap_or_else(|| "main".into());
        let state = self.with_cancel(request.operation.as_deref(), |cancel| {
            let _lock = opened.repo.lock()?;
            opened.repo.configure_remote(&url, &branch, self.allow_local_remotes)?;
            opened.repo.fetch_remote(self.allow_local_remotes, cancel)
        })?;
        let linked = match &opened.project {
            Some((project, _)) => format!("项目「{}」已关联仓库，项目内所有稿件共用它。获取不会覆盖当前稿。", views::folder_name(project.root())),
            None => "仓库已关联。获取不会覆盖当前稿。".into(),
        };
        Ok(json!({ "remote": state, "message": format!("{linked}\n{}", state.caption) }))
    }

    pub fn remote_fetch(&self, request: &RemoteRequest) -> Result<Value> {
        let opened = self.open_original(&request.document, "获取")?;
        let state = self.with_cancel(request.operation.as_deref(), |cancel| {
            let _lock = opened.repo.lock()?;
            opened.repo.fetch_remote(self.allow_local_remotes, cancel)
        })?;
        Ok(json!({ "remote": state, "message": format!("已获取远程历史，当前稿未变。\n{}", state.caption) }))
    }

    pub fn remote_push(&self, request: &RemoteRequest) -> Result<Value> {
        let opened = self.open_original(&request.document, "推送")?;
        let state = self.with_cancel(request.operation.as_deref(), |cancel| {
            let _lock = opened.repo.lock()?;
            opened.repo.push_remote(self.allow_local_remotes, cancel)
        })?;
        Ok(json!({ "remote": state, "message": format!("已推送当前分支的已提交版本。\n{}", state.caption) }))
    }

    /// Fetches, then reports what pulling needs: nothing, a commit first, a merge draft, or a
    /// working-copy replacement plan (fast-forward).
    pub fn remote_pull(&self, request: &RemoteRequest) -> Result<Value> {
        let opened = self.open_original(&request.document, "拉取")?;
        let repo = opened.repo.clone();
        if repo.remote_url()?.is_none() {
            return Err(Error::invalid("请先点击「关联仓库」。"));
        }
        let branch = repo.active_branch()?;
        let head = repo.head()?.ok_or_else(|| Error::invalid("请先提交当前稿，或使用「克隆仓库」。"))?;
        let state = self.with_cancel(request.operation.as_deref(), |cancel| {
            let _lock = repo.lock()?;
            repo.fetch_remote(self.allow_local_remotes, cancel)
        })?;
        if state.unrelated {
            return Err(Error::invalid("本地与远程没有共同历史，不能自动合并。请确认关联的是同一份稿件的 WordGit 仓库。"));
        }
        let Some(remote_tip) = state.remote_tip.clone().filter(|_| state.behind > 0) else {
            return Ok(json!({ "action": "none", "remote": state, "message": format!("当前没有需要拉取的新版本。\n{}", state.caption) }));
        };
        if repo.active_branch()? != branch || repo.head()?.as_deref() != Some(head.as_str()) {
            return Err(Error::invalid("获取期间当前分支已变化，请重新拉取。"));
        }
        let head_hash = repo.snapshot_checksum(&head)?;
        if fsutil::file_checksum(&opened.path)? != head_hash {
            return Ok(json!({
                "action": "commitFirst", "remote": state,
                "message": "远程历史已获取。当前稿仍有未提交修改，请先提交，再点击「拉取」；当前稿没有被覆盖。",
            }));
        }
        if state.ahead > 0 {
            return Ok(json!({ "action": "merge", "source": state.remote_reference, "remote": state }));
        }
        review::ensure_replaceable(&opened.path)?;
        let lock = repo.lock()?;
        let staged = self.paths.new_session()?.join("远程更新.docx");
        history::extract_to_file(&repo, &remote_tip, &staged)?;
        docx::validate_file(&staged)?;
        let remote_hash = repo.snapshot_checksum(&remote_tip)?;
        let changes_file = remote_hash != head_hash;
        let plan = self.store_plan(ReplacePlan {
            repo,
            document: opened.path.clone(),
            current_hash: head_hash,
            staged,
            replacement_hash: remote_hash,
            publish: Publish::FastForward { branch, head, reference: state.remote_reference.clone(), remote_tip: remote_tip.clone() },
            done_message: format!("已拉取远程版本 {}。原有提交继续保留。", short(&remote_tip)),
            created: Instant::now(),
            _lock: lock,
        });
        Ok(json!({ "action": "replace", "plan": plan, "document": opened.path, "changesFile": changes_file, "remote": state }))
    }

    pub fn remote_clone(&self, request: &CloneRequest) -> Result<Value> {
        let document = fsutil::full_path(Path::new(request.document.trim()));
        review::ensure_replaceable(&document)?;
        if let Some(parent) = document.parent() {
            std::fs::create_dir_all(parent)?;
        }
        let git = self.git_path();
        self.with_cancel(request.operation.as_deref(), |cancel| {
            remote::clone_remote(
                &request.url,
                &request.branch,
                &document,
                &self.paths.repositories(),
                git.as_deref(),
                self.allow_local_remotes,
                cancel,
            )
        })?;
        Ok(json!({
            "document": document,
            "message": format!("远程历史已下载，稿件已还原到：\n{}", document.display()),
        }))
    }

    /// Startup work: recover interrupted replacements and clean old sessions.
    pub fn startup(&self) {
        let git = self.git_path();
        let messages = journal::recover_all(&self.paths, git.as_deref());
        self.add_notices(messages);
        self.paths.clean_sessions(1);
    }

    /// Reads one directory at a time for the project browser, including non-DOCX files.
    /// Caps entries so huge folders do not stall the editor, and attaches lightweight project
    /// metadata and per-`.docx` git status when browsing inside a WordGit project.
    pub fn workspace_list(&self, request: &WorkspaceRequest) -> Result<Value> {
        const DISPLAY_LIMIT: usize = 500;
        const SCAN_LIMIT: usize = 4000;
        if !request.folder.is_absolute() {
            return Err(Error::invalid("请选择本地项目文件夹。"));
        }
        let mut entries = Vec::new();
        let mut hit_scan_limit = false;
        for entry in std::fs::read_dir(&request.folder)? {
            let entry = entry?;
            let kind = entry.file_type()?;
            let name = entry.file_name().to_string_lossy().into_owned();
            if name.starts_with('.') || name.starts_with("~$") || (!kind.is_dir() && !kind.is_file()) {
                continue;
            }
            if entries.len() >= SCAN_LIMIT {
                hit_scan_limit = true;
                break;
            }
            entries.push((!kind.is_dir(), name, entry.path()));
        }
        entries.sort_by_cached_key(|(file, name, _)| (*file, name.to_lowercase(), name.clone()));
        let total = entries.len();
        let truncated = hit_scan_limit || total > DISPLAY_LIMIT;
        if entries.len() > DISPLAY_LIMIT {
            entries.truncate(DISPLAY_LIMIT);
        }
        let docx_paths: Vec<PathBuf> = entries
            .iter()
            .filter(|(file, name, _)| *file && name.to_ascii_lowercase().ends_with(".docx"))
            .map(|(_, _, path)| path.clone())
            .collect();
        let project_probe = fsutil::full_path(&request.folder).join("新文档.docx");
        let (project_info, file_statuses) = match self.find_project(&project_probe) {
            Ok(Some(project)) => match project.workspace_folder_status(&docx_paths) {
                Ok((info, statuses)) => (Some(info), statuses),
                Err(_) => (None, std::collections::BTreeMap::new()),
            },
            _ => (None, std::collections::BTreeMap::new()),
        };
        let items: Vec<Value> = entries
            .into_iter()
            .map(|(file, name, path)| {
                let mut item = json!({
                    "name": name,
                    "path": path,
                    "directory": !file,
                });
                if file {
                    if let Some(status) = file_statuses.get(&path) {
                        if let Some(obj) = item.as_object_mut() {
                            obj.insert("gitState".into(), json!(status.git_state));
                            obj.insert("ahead".into(), json!(status.ahead));
                            obj.insert("behind".into(), json!(status.behind));
                            obj.insert("view".into(), views::workspace_file(status));
                        }
                    }
                }
                item
            })
            .collect();
        Ok(json!({
            "entries": items,
            "truncated": truncated,
            "limit": DISPLAY_LIMIT,
            "total": total,
            "project": project_info.as_ref().map(views::workspace_project),
        }))
    }

    /// Opens a supported reference file (PDF, spreadsheet, presentation, image, plain text)
    /// using the OS default application so WPS add-ins do not rely on `OAAssist.ShellExecute`.
    pub fn workspace_open(&self, request: &WorkspaceOpenRequest) -> Result<Value> {
        const ALLOWED: &[&str] = &[
            "xlsx", "xls", "pptx", "ppt", "pdf", "png", "jpg", "jpeg", "gif", "webp", "bmp", "txt", "md", "csv",
        ];
        if !request.path.is_absolute() {
            return Err(Error::invalid("只能打开本地参考文件。"));
        }
        let path = fsutil::full_path(&request.path);
        if !path.is_file() {
            return Err(Error::invalid("找不到要打开的文件。"));
        }
        let extension = path
            .extension()
            .and_then(|ext| ext.to_str())
            .map(|ext| ext.to_ascii_lowercase())
            .unwrap_or_default();
        if !ALLOWED.contains(&extension.as_str()) {
            return Err(Error::invalid("不支持在项目管理中打开这种文件。"));
        }
        open_with_os(&path)?;
        Ok(json!({ "ok": true }))
    }

    // ---- projects ----------------------------------------------------------------------------

    /// The project of `request.document` (a merge draft counts as its original) or of the
    /// folder `request.folder`.
    fn project_for(&self, request: &ProjectRequest) -> Result<Project> {
        let probe = match (&request.document, &request.folder) {
            (Some(document), _) => review::history_path(&self.paths, &document_path(document)?)?,
            (None, Some(folder)) => fsutil::full_path(Path::new(folder.trim())).join("新文档.docx"),
            (None, None) => return Err(Error::invalid("请指定文档或项目文件夹。")),
        };
        self.find_project(&probe)?
            .ok_or_else(|| Error::invalid("这份文档不在 WordGit 项目中。可点击「项目概览」把它所在的文件夹设为项目。"))
    }

    /// Makes a folder (by default the document's folder) a project, bringing along the
    /// standalone histories of the documents already in it.
    pub fn project_create(&self, request: &ProjectRequest) -> Result<Value> {
        let folder = match (&request.folder, &request.document) {
            (Some(folder), _) => fsutil::full_path(Path::new(folder.trim())),
            (None, Some(document)) => document_path(document)?
                .parent()
                .map(Path::to_path_buf)
                .ok_or_else(|| Error::invalid("无效的文档路径。"))?,
            (None, None) => return Err(Error::invalid("请选择要设为项目的文件夹。")),
        };
        if self.paths.is_session_file(&folder.join("新文档.docx")) || fsutil::same_path(&folder, &self.paths.sessions()) {
            return Err(Error::invalid("这是 WordGit 的临时会话目录，不能设为项目。"));
        }
        let git = self.git_path();
        let project = Project::create(&folder, &self.paths.repositories(), git.as_deref(), Some(self.commit_hook()))?;
        let notices = {
            let repo = project.repo()?;
            let lock = repo.lock()?;
            project.adopt_all(&lock)?
        };
        let mut message = format!(
            "已将「{}」设为 WordGit 项目。其中的稿件共用一个历史仓库和一个远程仓库，各自保留独立的分支与版本。",
            project.root().display()
        );
        for notice in notices {
            message.push('\n');
            message.push_str(&notice);
        }
        Ok(json!({ "message": message, "project": views::project(&project.overview()?) }))
    }

    pub fn project_status(&self, request: &ProjectRequest) -> Result<Value> {
        let project = self.project_for(request)?;
        Ok(json!({ "project": views::project(&project.overview()?) }))
    }

    /// Reassociates a missing project document record with a renamed/edited `.docx` in the project.
    pub fn project_relink(&self, request: &ProjectRelinkRequest) -> Result<Value> {
        let project = self.project_for(&ProjectRequest {
            document: request.document.clone(),
            folder: request.folder.clone(),
            files: None,
            operation: None,
        })?;
        let target = document_path(&request.target)?;
        let (file, message) = {
            let repo = project.repo()?;
            let lock = repo.lock()?;
            project.relink(request.id.trim(), &target, &lock)?
        };
        Ok(json!({
            "message": message,
            "file": { "id": file.id, "path": file.path },
            "project": views::project(&project.overview()?),
        }))
    }

    /// One fetch for every document of the project.
    pub fn project_fetch(&self, request: &ProjectRequest) -> Result<Value> {
        let project = self.project_for(request)?;
        let repo = project.repo()?;
        if repo.remote_url()?.is_none() {
            return Err(Error::invalid("请先为项目关联远程仓库。"));
        }
        self.with_cancel(request.operation.as_deref(), |cancel| {
            let _lock = repo.lock()?;
            repo.fetch_remote(self.allow_local_remotes, cancel)
        })?;
        let overview = project.overview()?;
        let behind = overview.files.iter().filter(|f| f.remote.behind > 0).count();
        let message = format!(
            "已获取项目的远程历史，本地稿件未变。\n{behind} 份稿件有远程新版本，{} 份是协作者新增的稿件。",
            overview.incoming.len()
        );
        Ok(json!({ "message": message, "project": views::project(&overview) }))
    }

    /// Pushes every document with new commits in one transfer.
    pub fn project_push(&self, request: &ProjectRequest) -> Result<Value> {
        let project = self.project_for(request)?;
        let (pushed, blocked) = self.with_cancel(request.operation.as_deref(), |cancel| {
            let _lock = project.repo()?.lock()?;
            project.push_all(self.allow_local_remotes, cancel)
        })?;
        let mut message = if pushed.is_empty() {
            "没有需要推送的新版本。".to_string()
        } else {
            format!("已推送 {} 份稿件：{}。", pushed.len(), pushed.join("、"))
        };
        if !blocked.is_empty() {
            message.push_str(&format!("\n以下稿件在远程有新版本，请先打开该稿件拉取：{}。", blocked.join("、")));
        }
        Ok(json!({ "message": message, "pushed": pushed, "blocked": blocked, "project": views::project(&project.overview()?) }))
    }

    /// Writes documents collaborators added to the project into the folder.
    pub fn project_receive(&self, request: &ProjectRequest) -> Result<Value> {
        let project = self.project_for(request)?;
        let (restored, notices) = {
            let repo = project.repo()?;
            let lock = repo.lock()?;
            project.receive(request.files.as_deref(), &lock)?
        };
        let mut message = if restored.is_empty() {
            "没有可获取的新稿件。".to_string()
        } else {
            format!("已获取 {} 份协作者新增的稿件。", restored.len())
        };
        for notice in notices {
            message.push('\n');
            message.push_str(&notice);
        }
        Ok(json!({ "message": message, "documents": restored, "project": views::project(&project.overview()?) }))
    }

    /// Clones a remote into a folder: a whole project, or a standalone document.
    pub fn project_clone(&self, request: &ProjectCloneRequest) -> Result<Value> {
        let folder = fsutil::full_path(Path::new(request.folder.trim()));
        review::ensure_replaceable(&folder.join("新文档.docx"))?;
        let git = self.git_path();
        let cloned = self.with_cancel(request.operation.as_deref(), |cancel| {
            project::clone_into_folder(
                &request.url,
                request.branch.trim(),
                &folder,
                &self.paths.repositories(),
                git.as_deref(),
                self.allow_local_remotes,
                cancel,
            )
        })?;
        let mut message = match &cloned.project {
            Some(root) => format!("项目已克隆到：\n{}\n共 {} 份稿件。", root.display(), cloned.documents.len()),
            None => format!(
                "远程历史已下载，稿件已还原到：\n{}",
                cloned.documents.first().map(|d| d.display().to_string()).unwrap_or_default()
            ),
        };
        for notice in &cloned.notices {
            message.push('\n');
            message.push_str(notice);
        }
        Ok(json!({ "message": message, "project": cloned.project, "documents": cloned.documents }))
    }
}

#[cfg(windows)]
fn open_with_os(path: &Path) -> Result<()> {
    use std::os::windows::ffi::OsStrExt;
    #[link(name = "shell32")]
    extern "system" {
        fn ShellExecuteW(
            hwnd: isize,
            operation: *const u16,
            file: *const u16,
            parameters: *const u16,
            directory: *const u16,
            show_cmd: i32,
        ) -> isize;
    }
    let verb: Vec<u16> = std::ffi::OsStr::new("open").encode_wide().chain(std::iter::once(0)).collect();
    let file: Vec<u16> = path.as_os_str().encode_wide().chain(std::iter::once(0)).collect();
    // SAFETY: NUL-terminated UTF-16 buffers outlive the call; null pointers are documented optional parameters.
    let code = unsafe { ShellExecuteW(0, verb.as_ptr(), file.as_ptr(), std::ptr::null(), std::ptr::null(), 1) };
    if code <= 32 {
        return Err(Error::invalid(format!("系统无法打开文件「{}」（错误码 {code}）。", path.display())));
    }
    Ok(())
}

#[cfg(target_os = "macos")]
fn open_with_os(path: &Path) -> Result<()> {
    std::process::Command::new("open")
        .arg("--")
        .arg(path)
        .spawn()
        .map_err(|error| Error::invalid(format!("无法打开文件：{error}")))?;
    Ok(())
}

#[cfg(all(unix, not(target_os = "macos")))]
fn open_with_os(path: &Path) -> Result<()> {
    std::process::Command::new("xdg-open")
        .arg(path)
        .spawn()
        .map_err(|error| Error::invalid(format!("无法打开文件：{error}")))?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn test_context(name: &str) -> (PathBuf, Arc<Context>) {
        let root = std::env::temp_dir().join(format!("wordgit-ops-{name}-{}", wordgit_core::random_hex(4)));
        std::fs::create_dir_all(&root).unwrap();
        let paths = AppPaths::new(root.join("home"));
        let maintenance = Maintenance::new(paths.clone(), None, Duration::from_secs(60));
        (root, Context::new(paths, None, maintenance))
    }

    #[test]
    fn document_paths_are_validated() {
        assert!(document_path("").is_err());
        assert!(document_path("https://x/y.docx").is_err());
        assert!(document_path("/tmp/a.doc").is_err());
    }

    #[test]
    fn workspace_list_truncates_large_directories() {
        let (root, ctx) = test_context("trunc");
        let dir = root.join("many");
        std::fs::create_dir_all(&dir).unwrap();
        for i in 0..520 {
            std::fs::write(dir.join(format!("file-{i:04}.txt")), b"x").unwrap();
        }
        let result = ctx.workspace_list(&WorkspaceRequest { folder: dir }).unwrap();
        assert_eq!(result["entries"].as_array().unwrap().len(), 500);
        assert_eq!(result["truncated"], json!(true));
        assert_eq!(result["limit"], json!(500));
        assert_eq!(result["total"], json!(520));
        assert!(result["project"].is_null());
        let _ = std::fs::remove_dir_all(&root);
    }

    #[test]
    fn workspace_open_rejects_disallowed_extensions() {
        let (root, ctx) = test_context("open");
        let exe = root.join("danger.exe");
        std::fs::write(&exe, b"mz").unwrap();
        assert!(ctx.workspace_open(&WorkspaceOpenRequest { path: exe }).is_err());
        assert!(ctx.workspace_open(&WorkspaceOpenRequest { path: root.join("missing.pdf") }).is_err());
        assert!(ctx.workspace_open(&WorkspaceOpenRequest { path: PathBuf::from("relative.pdf") }).is_err());
        let _ = std::fs::remove_dir_all(&root);
    }

    fn make_test_docx(body: &str) -> Vec<u8> {
        let mut zip = docx::ZipWriter::new(Vec::new());
        for (name, bytes) in [
            ("[Content_Types].xml", b"<Types/>".to_vec()),
            ("_rels/.rels", b"<Relationships/>".to_vec()),
            ("word/document.xml", format!("<w:document><w:body>{body}</w:body></w:document>").into_bytes()),
        ] {
            let mut entry = zip.start_entry(name).unwrap();
            zip.write_entry(&mut entry, &bytes).unwrap();
            zip.end_entry(entry).unwrap();
        }
        zip.finish().unwrap()
    }

    #[test]
    fn diff_summary_covers_initial_working_history_and_snapshot_boundary() {
        let (root, ctx) = test_context("diff");
        let doc = root.join("paper.docx");
        let doc_str = doc.to_string_lossy().into_owned();
        std::fs::write(
            &doc,
            make_test_docx(
                r#"<w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>引言</w:t></w:r></w:p><w:p><w:r><w:t>第一版内容。</w:t></w:r></w:p>"#,
            ),
        )
        .unwrap();

        // 1. Initial commit (no HEAD yet)
        let initial = ctx
            .diff_summary(&DiffSummaryRequest { document: doc_str.clone(), revision: None, current_snapshot: None })
            .unwrap();
        assert_eq!(initial["hasHead"], json!(false));
        assert_eq!(initial["suggestedSubject"], json!("文档初始化"));
        assert!(initial["suggestedBody"].as_str().unwrap().contains("引言"));
        assert!(initial["suggestedBody"].as_str().unwrap().contains("第一版内容"));

        // Commit v1
        let c1 = ctx
            .commit(&CommitRequest {
                document: doc_str.clone(),
                message: "初稿".into(),
                author: "Tester".into(),
                expected_head: None,
                expected_branch: None,
            })
            .unwrap();
        let rev1 = c1["commit"].as_str().unwrap().to_string();

        // 2. Unchanged working copy fast path
        let clean = ctx
            .diff_summary(&DiffSummaryRequest { document: doc_str.clone(), revision: None, current_snapshot: None })
            .unwrap();
        assert_eq!(clean["unchanged"], json!(true));

        // 3. Modified working copy
        std::fs::write(
            &doc,
            make_test_docx(
                r#"<w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>引言</w:t></w:r></w:p><w:p><w:r><w:t>修订后的内容。</w:t></w:r></w:p><w:p><w:r><w:t>新增结论段。</w:t></w:r></w:p>"#,
            ),
        )
        .unwrap();
        let dirty = ctx
            .diff_summary(&DiffSummaryRequest { document: doc_str.clone(), revision: None, current_snapshot: None })
            .unwrap();
        assert_eq!(dirty["hasHead"], json!(true));
        assert_eq!(dirty["unchanged"], json!(false));
        assert_eq!(dirty["modifiedParagraphs"], json!(1));
        assert_eq!(dirty["addedParagraphs"], json!(1));
        assert_eq!(dirty["changedSections"], json!(["引言"]));

        // Commit v2 and inspect historical commit diff
        let c2 = ctx
            .commit(&CommitRequest {
                document: doc_str.clone(),
                message: "修订引言".into(),
                author: "Tester".into(),
                expected_head: Some(rev1),
                expected_branch: None,
            })
            .unwrap();
        let rev2 = c2["commit"].as_str().unwrap().to_string();
        let hist = ctx
            .diff_summary(&DiffSummaryRequest { document: doc_str.clone(), revision: Some(rev2.clone()), current_snapshot: None })
            .unwrap();
        assert_eq!(hist["modifiedParagraphs"], json!(1));
        assert_eq!(hist["addedParagraphs"], json!(1));
        assert_eq!(hist["view"]["title"], "WordGit · 变更摘要");
        assert_eq!(hist["view"]["heading"], format!("paper.docx · 提交 {}", &rev2[..8]));
        assert_eq!(hist["view"]["subtitle"], format!("建议标题：{}", hist["suggestedSubject"].as_str().unwrap()));
        assert_eq!(hist["view"]["text"], hist["diffText"]);
        assert_eq!(clean["view"]["heading"], "paper.docx · 当前稿");

        // 4. Reject snapshot outside sessions folder
        let outside = root.join("outside.xml");
        std::fs::write(&outside, b"<w:document/>").unwrap();
        assert!(ctx
            .diff_summary(&DiffSummaryRequest {
                document: doc_str,
                revision: None,
                current_snapshot: Some(outside.to_string_lossy().into_owned()),
            })
            .is_err());

        let _ = std::fs::remove_dir_all(&root);
    }

    #[test]
    fn operation_progress_and_git_refresh() {
        let root = std::env::temp_dir().join(format!("wg-ops-progress-{}", wordgit_core::random_hex(4)));
        std::fs::create_dir_all(&root).unwrap();
        let fake_git = root.join("fake-git.exe");
        std::fs::write(&fake_git, b"stub").unwrap();
        let paths = AppPaths::new(root.clone());
        let maintenance = Maintenance::new(paths.clone(), Some(fake_git.clone()), Duration::from_secs(60));
        let ctx = Context::new(paths, Some(fake_git.clone()), maintenance);

        assert_eq!(ctx.git_path(), Some(fake_git.clone()));
        assert_eq!(ctx.operation_progress(&CancelRequest { operation: "op-1".into() })["active"], false);

        // Progress is visible while running and cleaned up on normal exit.
        let seen = ctx
            .with_cancel(Some("op-1"), |_cancel| {
                ctx.set_progress(Some("op-1"), views::download_progress(10 * 1024 * 1024, 50 * 1024 * 1024, "mirrors.huaweicloud.com"));
                Ok(ctx.operation_progress(&CancelRequest { operation: "op-1".into() }))
            })
            .unwrap();
        assert_eq!(seen["active"], true);
        assert_eq!(seen["percent"], 20);
        assert_eq!(ctx.operation_progress(&CancelRequest { operation: "op-1".into() })["active"], false);

        // RAII guard cleans up both cancel flag and progress even if an operation panics.
        let panicked = std::panic::catch_unwind(std::panic::AssertUnwindSafe(|| {
            let _ = ctx.with_cancel(Some("op-panic"), |_cancel| -> Result<()> {
                ctx.set_progress(Some("op-panic"), views::archive_install_progress());
                panic!("simulated failure");
            });
        }));
        assert!(panicked.is_err());
        assert_eq!(ctx.operation_progress(&CancelRequest { operation: "op-panic".into() })["active"], false);

        // Removing the cached git path triggers transparent refresh instead of returning a deleted path.
        std::fs::remove_file(&fake_git).unwrap();
        assert_ne!(ctx.git_path().as_deref(), Some(fake_git.as_path()));

        let _ = std::fs::remove_dir_all(&root);
    }
}
