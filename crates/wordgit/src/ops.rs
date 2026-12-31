//! WordGit operations behind the local service and the command line. Every function here is
//! blocking and independent of HTTP; the editor add-in drives the editor itself (open, compare,
//! close, reopen) and asks these operations for everything that touches history or files.

use crate::settings::SettingsStore;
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
use wordgit_core::identity;
mod bindings;
use wordgit_core::history::{self, PreparedSnapshot, Repo};
use wordgit_core::maintenance::Maintenance;
use wordgit_core::paths::AppPaths;
use wordgit_core::project::{self, Project, Resolved};
use wordgit_core::remote::{self, REMOTE_PREFIX};
use wordgit_core::review::{self, PendingReview};
use wordgit_core::{diff, docx, journal, object_id, odt, t, Error, Result};

const PLAN_LIFETIME: Duration = Duration::from_secs(600);

pub struct Context {
    pub(crate) history_gate: RwLock<()>,
    pub paths: AppPaths,
    /// Settings shared by both editors (`settings.json` next to `service.json`).
    pub settings: SettingsStore,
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
            history_gate: RwLock::new(()),
            settings: SettingsStore::open(&paths.root),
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
    /// The editor holds unsaved edits (the file on disk may still match the last commit); only
    /// affects the uncommitted-work reminder.
    #[serde(default)]
    pub unsaved: bool,
}

// A missing field leaves the CLI unconstrained. An explicit null means the editor
// saw an empty history and must not silently commit on top of another first commit.
fn deserialize_expected_head<'de, D: serde::Deserializer<'de>>(deserializer: D) -> std::result::Result<Option<Option<String>>, D::Error> {
    Option::<String>::deserialize(deserializer).map(Some)
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct CommitRequest {
    pub document: String,
    pub message: String,
    #[serde(default)]
    pub author: String,
    /// The head the user saw; the commit is refused if history moved meanwhile.
    #[serde(default, deserialize_with = "deserialize_expected_head")]
    pub expected_head: Option<Option<String>>,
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
pub struct UploadReviewRequest {
    /// File name the user picked (a `.docx`).
    pub name: String,
    /// Base64 of the file, optionally as a `data:...;base64,` URL.
    pub data: String,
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

#[derive(Deserialize, Default)]
#[serde(rename_all = "camelCase")]
pub struct StorageStatsRequest {
    #[serde(default)]
    pub document: Option<String>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct DeleteDocumentHistoryRequest {
    pub document: String,
    pub confirm_name: String,
    #[serde(default)]
    pub acknowledged: bool,
}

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

/// `project/commit`: commits several project documents with one message. `paths` are relative
/// to the project folder (as `project/status` lists them) or absolute.
#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ProjectCommitRequest {
    #[serde(default)]
    pub document: Option<String>,
    #[serde(default)]
    pub folder: Option<String>,
    pub paths: Vec<String>,
    pub message: String,
    #[serde(default)]
    pub author: String,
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
pub struct WorkspacePathRequest {
    pub path: PathBuf,
}

/// Native macOS open dialog for the Word for Mac task pane (a web view cannot read a local
/// folder path by itself). `kind` is `folder` or `file`.
#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct ChooseRequest {
    #[serde(default)]
    pub kind: Option<String>,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct WorkspaceCreateRequest {
    pub folder: PathBuf,
    pub name: String,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct WorkspaceRenameRequest {
    pub path: PathBuf,
    pub new_name: String,
}

#[derive(Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct WorkspaceMigrateRequest {
    pub from: PathBuf,
    pub to: PathBuf,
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
    local_path(document, false)
}

fn local_path(document: &str, allow_odt: bool) -> Result<PathBuf> {
    if document.trim().is_empty() {
        return Err(Error::invalid(t!("ops.saveLocalFirst")));
    }
    if document.contains("://") {
        return Err(Error::invalid(t!("ops.cloudDocument")));
    }
    let path = fsutil::full_path(Path::new(document));
    let is_docx = path.extension().and_then(|e| e.to_str()).is_some_and(|e| e.eq_ignore_ascii_case("docx"));
    if !(is_docx || allow_odt && odt::is_odt(&path)) {
        return Err(Error::invalid(t!("ops.docxOnly")));
    }
    if !path.is_file() {
        return Err(Error::invalid(t!("ops.documentNotFound", path = path.display())));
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
    /// ODT has standalone local history only. Keep Word projects, merges and remotes DOCX-only.
    fn open_local(&self, document: &str) -> Result<Opened> {
        if !odt::is_odt(Path::new(document)) {
            return self.open(document);
        }
        let path = local_path(document, true)?;
        if self.paths.is_session_file(&path) {
            return Err(Error::invalid(t!("review.sessionFile")));
        }
        odt::validate_file(&path)?;
        let repo = Repo::for_document(&path, &self.paths.repositories(), self.git_path().as_deref(), Some(self.commit_hook()))?;
        identity::check(&repo, &path)?;
        Ok(Opened { history_path: path.clone(), path, repo, review: None, project: None })
    }

    fn local_original(&self, document: &str, action: &str) -> Result<Opened> {
        if odt::is_odt(Path::new(document)) {
            self.open_local(document)
        } else {
            self.open_original(document, action)
        }
    }

    fn open(&self, document: &str) -> Result<Opened> {
        let path = document_path(document)?;
        let review = PendingReview::load(&self.paths, &path)?;
        let history_path = review::history_path(&self.paths, &path)?;
        let (repo, project) = self.resolve_history(&history_path)?;
        if project.as_ref().is_none_or(|(_, f)| f.registered) {
            identity::check(&repo, &history_path)?;
        }
        if let Some(notice) = project.as_ref().and_then(|(_, resolved)| resolved.notice.clone()) {
            self.add_notices(vec![notice]);
        }
        Ok(Opened { path, review, history_path, repo, project })
    }

    /// The original document of an action that must run on the original (not a merge draft).
    /// `action` is a translated verb phrase (`ops.action*`).
    fn open_original(&self, document: &str, action: &str) -> Result<Opened> {
        let opened = self.open(document)?;
        if opened.review.is_some() {
            return Err(Error::invalid(t!("ops.useOriginal", action)));
        }
        Ok(opened)
    }
}

/// Fails unless the working copy equals the branch tip (merges start from committed content).
fn check_merge_target(repo: &Repo, path: &Path, tip: &str) -> Result<()> {
    review::ensure_replaceable(path)?;
    if fsutil::file_checksum(path)? != repo.snapshot_checksum(tip)? {
        return Err(Error::invalid(t!("ops.commitBeforeMerge")));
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

    /// Disk space summary for repositories, preview/review session cache, logs, and (optionally)
    /// the standalone history status of the active document.
    pub fn storage_stats(&self, request: &StorageStatsRequest) -> Result<Value> {
        Ok(self.compute_storage_stats_for(request.document.as_deref()))
    }

    /// Removes idle temporary session files (never touching pending merges that carry `*.wordgit`).
    pub fn clean_cache(&self, _request: &EmptyRequest) -> Result<Value> {
        let sessions = self.paths.sessions();
        let mut removed_count: usize = 0;
        let mut freed_bytes: u64 = 0;
        if let Ok(entries) = std::fs::read_dir(&sessions) {
            for entry in entries.flatten() {
                let path = entry.path();
                if path.is_dir() {
                    if folder_has_extension(&path, "wordgit") || folder_has_extension(&path, "detached") {
                        continue;
                    }
                    let size = directory_size(&path);
                    if std::fs::remove_dir_all(&path).is_ok() {
                        removed_count += 1;
                        freed_bytes = freed_bytes.saturating_add(size);
                    }
                } else if path.is_file() {
                    if path
                        .extension()
                        .and_then(|e| e.to_str())
                        .is_some_and(|e| e.eq_ignore_ascii_case("wordgit") || e.eq_ignore_ascii_case("detached"))
                    {
                        continue;
                    }
                    let size = std::fs::metadata(&path).map(|m| m.len()).unwrap_or(0);
                    if std::fs::remove_file(&path).is_ok() {
                        removed_count += 1;
                        freed_bytes = freed_bytes.saturating_add(size);
                    }
                }
            }
        }
        let stats = self.compute_storage_stats();
        let message = if removed_count == 0 {
            t!("storage.nothingToClean")
        } else {
            t!("storage.cleaned", count = removed_count, size = format_bytes(freed_bytes))
        };
        Ok(json!({
            "removedCount": removed_count,
            "freedBytes": freed_bytes,
            "message": message,
            "stats": stats,
        }))
    }

    /// Permanently deletes the local Git repository of a standalone `.docx` document after dual
    /// confirmation (checkbox acknowledgment + exact file name), leaving the `.docx` working copy
    /// on disk completely untouched.
    pub fn delete_document_history(&self, request: &DeleteDocumentHistoryRequest) -> Result<Value> {
        let raw = request.document.trim();
        if raw.is_empty() {
            return Err(Error::invalid(t!("ops.saveLocalFirst")));
        }
        if raw.contains("://") {
            return Err(Error::invalid(t!("ops.cloudDocument")));
        }
        let path = fsutil::full_path(Path::new(raw));
        let is_docx = path.extension().and_then(|e| e.to_str()).is_some_and(|e| e.eq_ignore_ascii_case("docx"));
        if !is_docx {
            return Err(Error::invalid(t!("ops.docxOnly")));
        }
        let file_name = path
            .file_name()
            .map(|n| n.to_string_lossy().into_owned())
            .filter(|n| !n.is_empty())
            .ok_or_else(|| Error::invalid(t!("error.badDocumentPath")))?;

        if let Some(review) = PendingReview::load(&self.paths, &path)? {
            let orig_name = review
                .original
                .file_name()
                .map(|n| n.to_string_lossy().into_owned())
                .unwrap_or(file_name);
            return Err(Error::invalid(t!("storage.docPendingMerge", name = &orig_name)));
        }
        if self.paths.is_session_file(&path) {
            return Err(Error::invalid(t!("storage.docSession")));
        }
        if let Some(project) = self.find_project(&path)? {
            let project_name = views::folder_name(project.root());
            return Err(Error::invalid(t!("storage.docInProject", name = &file_name, project = &project_name)));
        }
        if self.has_pending_review_for(&path) {
            return Err(Error::invalid(t!("storage.docPendingMerge", name = &file_name)));
        }
        if self.has_pending_plan_for(&path) {
            return Err(Error::invalid(t!("history.busy")));
        }
        if !request.acknowledged {
            return Err(Error::invalid(t!("storage.deleteNeedAck")));
        }
        if request.confirm_name.trim() != file_name {
            return Err(Error::invalid(t!("storage.deleteNameMismatch", name = &file_name)));
        }

        let repo_dir = history::repository_for(&path, &self.paths.repositories());
        if !repo_dir.join("HEAD").is_file() {
            return Err(Error::invalid(t!("storage.docNoHistory", name = &file_name)));
        }
        if repo_dir.join(journal::FILE_NAME).exists() {
            return Err(Error::invalid(t!("project.recoveryPending")));
        }

        let repo = Repo::open(repo_dir.clone(), self.git_path().as_deref(), None)?;
        identity::check(&repo, &document_path(raw)?)?;
        self.maintenance.unschedule(&repo_dir);
        let freed_bytes = {
            let _op_lock = fsutil::lock_within(&repo_dir.join("wordgit.lock"), Duration::from_secs(2))?
                .ok_or_else(|| Error::invalid(t!("history.busy")))?;
            let _repack_lock = fsutil::lock_within(&repo_dir.join("wordgit-repack.lock"), Duration::from_secs(2))?
                .ok_or_else(|| Error::invalid(t!("history.compacting")))?;
            if repo_dir.join(journal::FILE_NAME).exists() {
                return Err(Error::invalid(t!("project.recoveryPending")));
            }
            directory_size(&repo_dir)
        };

        let trash_dir = self.paths.repositories().join(format!(".deleting-{}", wordgit_core::random_hex(8)));
        let mut rename_err = None;
        for attempt in 0..10 {
            match std::fs::rename(&repo_dir, &trash_dir) {
                Ok(()) => {
                    rename_err = None;
                    break;
                }
                Err(err) => {
                    rename_err = Some(err);
                    if attempt < 9 {
                        std::thread::sleep(Duration::from_millis(25));
                    }
                }
            }
        }
        if let Some(err) = rename_err {
            return Err(err.into());
        }
        fsutil::remove_dir_force(&trash_dir)?;

        let stats = self.compute_storage_stats_for(Some(raw));
        let message = t!("storage.docDeleted", name = &file_name, size = format_bytes(freed_bytes));
        Ok(json!({
            "deleted": true,
            "document": path,
            "fileName": file_name,
            "freedBytes": freed_bytes,
            "message": message,
            "stats": stats,
        }))
    }

    fn compute_storage_stats(&self) -> Value {
        self.compute_storage_stats_for(None)
    }

    fn compute_storage_stats_for(&self, document: Option<&str>) -> Value {
        let repos_dir = self.paths.repositories();
        let sessions_dir = self.paths.sessions();
        let logs_dir = self.paths.root.join("logs");

        let repos_bytes = directory_size(&repos_dir);
        let repos_count = count_direct_entries(&repos_dir, |path| {
            path.is_dir()
                && path.file_name().and_then(|n| n.to_str()).is_some_and(|n| !matches!(n,"retired"|"archived") && !n.starts_with(".deleting-"))
        });
        let sessions_bytes = directory_size(&sessions_dir);
        let sessions_count = count_direct_entries(&sessions_dir, |_| true);
        let logs_bytes = directory_size(&logs_dir);
        let logs_count = count_direct_entries(&logs_dir, |path| path.is_file());
        let total_bytes = repos_bytes.saturating_add(sessions_bytes).saturating_add(logs_bytes);
        let summary = t!(
            "storage.summary",
            repos = format_bytes(repos_bytes),
            repoCount = repos_count,
            sessions = format_bytes(sessions_bytes),
            logs = format_bytes(logs_bytes)
        );
        let document_history = self.inspect_document_history(document);
        json!({
            "dataDirectory": self.paths.data_directory(),
            "repositoriesBytes": repos_bytes,
            "repositoriesCount": repos_count,
            "sessionsBytes": sessions_bytes,
            "sessionsCount": sessions_count,
            "logsBytes": logs_bytes,
            "logsCount": logs_count,
            "totalBytes": total_bytes,
            "summary": summary,
            "documentHistory": document_history,
        })
    }

    fn inspect_document_history(&self, document: Option<&str>) -> Value {
        let no_doc = || {
            json!({
                "canDelete": false,
                "state": "noDocument",
                "fileName": "",
                "summary": t!("storage.docNone"),
            })
        };
        let Some(raw) = document.map(str::trim).filter(|s| !s.is_empty() && !s.contains("://")) else {
            return no_doc();
        };
        let path = fsutil::full_path(Path::new(raw));
        if !path.extension().and_then(|e| e.to_str()).is_some_and(|e| e.eq_ignore_ascii_case("docx")) {
            return no_doc();
        }
        let Some(file_name) = path.file_name().map(|n| n.to_string_lossy().into_owned()).filter(|n| !n.is_empty()) else {
            return no_doc();
        };

        if let Ok(Some(review)) = PendingReview::load(&self.paths, &path) {
            let orig_name = review
                .original
                .file_name()
                .map(|n| n.to_string_lossy().into_owned())
                .unwrap_or(file_name);
            return json!({
                "canDelete": false,
                "state": "pendingMerge",
                "fileName": orig_name,
                "summary": t!("storage.docPendingMerge", name = &orig_name),
            });
        }
        if self.paths.is_session_file(&path) {
            return json!({
                "canDelete": false,
                "state": "session",
                "fileName": file_name,
                "summary": t!("storage.docSession"),
            });
        }
        if path.is_file() && self.bound_repo(&path).and_then(|repo| match repo {
            Some(r) => identity::conflict(&r, &path),
            None => Ok(false),
        }).unwrap_or(true) {
            return json!({"canDelete":false,"state":"conflict","document":path,"fileName":file_name,"summary":t!("binding.conflict")});
        }
        if let Ok(Some(project)) = self.find_project(&path) {
            let project_name = views::folder_name(project.root());
            return json!({
                "canDelete": false,
                "state": "project",
                "document": path,
                "fileName": file_name,
                "projectName": project_name,
                "summary": t!("storage.docInProject", name = &file_name, project = &project_name),
            });
        }
        if self.has_pending_review_for(&path) {
            return json!({
                "canDelete": false,
                "state": "pendingMerge",
                "document": path,
                "fileName": file_name,
                "summary": t!("storage.docPendingMerge", name = &file_name),
            });
        }

        let repo_dir = history::repository_for(&path, &self.paths.repositories());
        if !repo_dir.join("HEAD").is_file() {
            return json!({
                "canDelete": false,
                "state": "noHistory",
                "document": path,
                "fileName": file_name,
                "summary": t!("storage.docNoHistory", name = &file_name),
            });
        }
        if repo_dir.join(journal::FILE_NAME).exists() {
            return json!({
                "canDelete": false,
                "state": "recoveryPending",
                "document": path,
                "fileName": file_name,
                "summary": t!("project.recoveryPending"),
            });
        }

        let mut commits: usize = 0;
        let mut branches: usize = 0;
        let mut has_remote = false;
        if let Ok(repo) = Repo::for_document(&path, &self.paths.repositories(), self.git_path().as_deref(), None) {
            if let Ok(view) = repo.read_view() {
                commits = view.history.len();
                branches = view.branches.len();
                has_remote = view.remote.url.is_some();
            }
            if commits == 0 && !has_remote {
                return json!({
                    "canDelete": false,
                    "state": "noHistory",
                    "document": path,
                    "fileName": file_name,
                    "summary": t!("storage.docNoHistory", name = &file_name),
                });
            }
        }

        let bytes = directory_size(&repo_dir);
        let size_text = format_bytes(bytes);
        let branch_count = branches.max(1);
        json!({
            "canDelete": true,
            "state": "standalone",
            "document": path,
            "fileName": file_name,
            "commits": commits,
            "branches": branch_count,
            "bytes": bytes,
            "sizeText": size_text,
            "summary": t!("storage.docStandalone", name = &file_name, commits = commits, branches = branch_count, size = &size_text),
        })
    }

    pub(super) fn pending_reviews_for(&self, original: &Path) -> Vec<PathBuf> {
        fn check_meta(paths: &AppPaths, meta_path: &Path, original: &Path) -> bool {
            if !meta_path.extension().and_then(|e| e.to_str()).is_some_and(|e| e.eq_ignore_ascii_case("wordgit")) {
                return false;
            }
            let draft_path = meta_path.with_extension("");
            if !draft_path.is_file() {
                return false;
            }
            match PendingReview::load(paths, &draft_path) {
                // 只有真正未完成的合并稿才阻塞绑定变更；已写回成功的审阅稿记录保留在 sessions 里备查，不再拦截。
                Ok(Some(review)) => review.is_pending_merge() && same_doc_path(&review.original, original),
                _ => false,
            }
        }
        let mut found = Vec::new();
        let Ok(entries) = std::fs::read_dir(self.paths.sessions()) else { return found };
        for entry in entries.flatten() {
            let path = entry.path();
            if path.is_dir() {
                if let Ok(inner) = std::fs::read_dir(&path) {
                    for child in inner.flatten() {
                        let child_path = child.path();
                        if check_meta(&self.paths, &child_path, original) {
                            found.push(child_path);
                        }
                    }
                }
            } else if check_meta(&self.paths, &path, original) {
                found.push(path);
            }
        }
        found
    }

    fn has_pending_review_for(&self, original: &Path) -> bool {
        !self.pending_reviews_for(original).is_empty()
    }

    fn has_pending_plan_for(&self, target: &Path) -> bool {
        let mut plans = self.plans.lock().unwrap_or_else(|p| p.into_inner());
        plans.retain(|_, plan| plan.created.elapsed() < PLAN_LIFETIME);
        plans.values().any(|plan| same_doc_path(&plan.document, target))
    }

    /// Downloads (or imports) the pinned MinGit. Long-running; cancellable and observable via `operation`.
    pub fn git_install(&self, request: &GitInstallRequest) -> Result<Value> {
        if !cfg!(windows) {
            return Err(Error::invalid(t!("ops.gitDownloadWindowsOnly")));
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
        let message = t!("ops.gitInstalled", version = &version);
        Ok(json!({
            "path": executable,
            "version": version,
            "message": message,
        }))
    }

    pub fn take_notices(&self) -> Value {
        let notices = std::mem::take(&mut *self.notices.lock().unwrap_or_else(|p| p.into_inner()));
        json!({ "notices": notices })
    }

    /// Everything the history pane needs for one document. `workingView` and `view` hold the
    /// pane's display lines (see [`views`]).
    pub fn status(&self, request: &DocumentRequest) -> Result<Value> {
        let path = local_path(&request.document, true)?;
        let review = PendingReview::load(&self.paths, &path)?;
        if review.is_none() && self.paths.is_session_file(&path) {
            return Ok(json!({
                "document": path, "session": true,
                "workingView": views::session_working(), "view": views::session_status(),
            }));
        }
        let opened = self.open_local(&request.document)?;
        let pending_merge = opened.review.as_ref().is_some_and(PendingReview::is_pending_merge);
        if request.working_only {
            let head = opened.repo.head()?;
            let working_state = opened.working_state(head.as_deref())?;
            return Ok(json!({
                "workingState": working_state,
                "workingView": views::working(working_state, pending_merge),
                "reminder": self.reminder(&opened.repo, head.as_deref(), working_state, request.unsaved),
            }));
        }
        let view = opened.repo.read_view()?;
        let head = view.remote.local_tip.clone();
        let working_state = opened.working_state(head.as_deref())?;
        let reminder = self.reminder(&opened.repo, head.as_deref(), working_state, request.unsaved);
        let mut working_view = views::working(working_state, pending_merge);
        if head.is_none() && opened.project.is_none() && !opened.repo.exists() && self.possible_move(&path).unwrap_or(false) {
            working_view["saved"] = json!({"label":t!("binding.moved"),"tone":"warning","tooltip":t!("binding.moveHint")});
        }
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
            "workingView": working_view,
            "reminder": reminder,
            "view": display,
        }))
    }

    /// The pane's gentle "commit soon" line (`{ label, tone, tooltip }`) when the draft has
    /// changes and the last commit is older than the configured interval; otherwise `null`.
    fn reminder(&self, repo: &Repo, head: Option<&str>, working_state: &str, unsaved: bool) -> Value {
        let settings = self.settings.get().reminder;
        let changed = working_state == "changed" || (unsaved && working_state == "clean");
        let Some(head) = head.filter(|_| settings.enabled && changed) else { return Value::Null };
        let Ok(committed) = repo.revision_time(head) else { return Value::Null };
        let now = std::time::SystemTime::now().duration_since(std::time::UNIX_EPOCH).map(|d| d.as_secs() as i64).unwrap_or(0);
        let elapsed = now - committed;
        if elapsed < i64::from(settings.minutes) * 60 {
            return Value::Null;
        }
        views::reminder(elapsed)
    }

    pub fn history(&self, request: &DocumentRequest) -> Result<Value> {
        let opened = self.open_local(&request.document)?;
        let revisions = opened.repo.history(request.branch.as_deref())?;
        let head = opened.repo.head()?;
        Ok(revisions_json(&opened.repo, &revisions, head.as_deref()))
    }

    pub fn commit(&self, request: &CommitRequest) -> Result<Value> {
        let opened = self.open_local(&request.document)?;
        let repo = &opened.repo;
        let branch = repo.active_branch()?;
        let head = repo.head()?;
        if request.expected_branch.as_ref().is_some_and(|expected| expected != &branch) {
            return Err(Error::invalid(t!("ops.branchChanged")));
        }
        if let Some(expected) = &request.expected_head {
            if &head != expected {
                return Err(Error::invalid(t!("ops.historyChanged")));
            }
        }
        if let Some(review) = &opened.review {
            if head.as_deref() != Some(review.head.as_str()) || branch != review.branch {
                return Err(Error::invalid(t!("ops.originalUpdatedDuringReview")));
            }
            if review.source_branch.is_some() || review.apply_to_original {
                return Err(Error::invalid(t!("ops.finishMergeInstead")));
            }
        }
        let id = {
            let lock = repo.lock()?;
            let repo = opened.commit_repo(&lock)?;
            if opened.review.is_none() {
                identity::bind(&repo, &opened.history_path)?;
            }
            repo.commit_file(&opened.path, &request.message, &request.author, head.as_deref(), Some(&branch), None, None)?
        };
        if let Some(mut review) = opened.review {
            if id.is_some() || review.is_pending_merge() {
                review.record_only_merge = false;
                review.save(&opened.path, id.as_deref().or(head.as_deref()).unwrap_or_default())?;
            }
        }
        let message = match &id {
            Some(id) => t!("ops.committed", id = short(id)),
            None => t!("ops.matchesLatestCommit"),
        };
        Ok(json!({ "commit": id, "message": message, "branch": branch }))
    }

    pub fn create_branch(&self, request: &BranchRequest) -> Result<Value> {
        let opened = self.local_original(&request.document, &t!("ops.actionCreateBranch"))?;
        let revision = match &request.revision {
            Some(revision) => revision.clone(),
            None => opened.repo.head()?.ok_or_else(|| Error::invalid(t!("ops.noCommitYet")))?,
        };
        let _lock = opened.repo.lock()?;
        opened.repo.create_branch(request.name.trim(), &revision)?;
        Ok(json!({ "message": t!("ops.branchCreated", name = request.name.trim(), current = opened.repo.active_branch()?) }))
    }

    pub fn deletable_branches(&self, request: &DocumentRequest) -> Result<Value> {
        let opened = self.local_original(&request.document, &t!("ops.actionDeleteBranch"))?;
        let branch = opened.repo.active_branch()?;
        let head = opened.repo.head()?.ok_or_else(|| Error::invalid(t!("ops.noCommitYet")))?;
        let branches: Vec<String> =
            opened.repo.branches(Some(&head))?.into_iter().filter(|b| !b.eq_ignore_ascii_case(&branch)).collect();
        let items = branches
            .iter()
            .map(|name| Ok(views::deletable_branch(name, opened.repo.branch_tip(name)?.as_deref(), &branch)))
            .collect::<Result<Vec<_>>>()?;
        Ok(json!({ "branches": branches, "current": branch, "items": items }))
    }

    pub fn delete_branch(&self, request: &BranchRequest) -> Result<Value> {
        let opened = self.local_original(&request.document, &t!("ops.actionDeleteBranch"))?;
        let repo = &opened.repo;
        let current = repo.active_branch()?;
        let head = repo.head()?.ok_or_else(|| Error::invalid(t!("ops.noCommitYet")))?;
        let tip = repo.branch_tip(&request.name)?.ok_or_else(|| Error::invalid(t!("ops.branchToDeleteNotFound")))?;
        let _lock = repo.lock()?;
        repo.delete_merged_branch(&current, &head, &request.name, &tip)?;
        Ok(json!({ "message": t!("ops.branchDeleted", name = &request.name) }))
    }

    pub fn create_tag(&self, request: &TagRequest) -> Result<Value> {
        let opened = self.open_original(&request.document, &t!("ops.actionCreateTag"))?;
        let revision = match &request.revision {
            Some(revision) => revision.clone(),
            None => opened.repo.head()?.ok_or_else(|| Error::invalid(t!("ops.noCommitYet")))?,
        };
        let name = request.name.trim();
        let _lock = opened.repo.lock()?;
        opened.repo.create_tag(name, &revision)?;
        Ok(json!({ "message": t!("ops.tagCreated", name) }))
    }

    pub fn delete_tag(&self, request: &TagRequest) -> Result<Value> {
        let opened = self.open_original(&request.document, &t!("ops.actionDeleteTag"))?;
        let name = request.name.trim();
        let _lock = opened.repo.lock()?;
        opened.repo.delete_tag(name)?;
        Ok(json!({ "message": t!("ops.tagDeleted", name) }))
    }

    /// Restores a revision to a fresh session file for read-only preview.
    pub fn preview(&self, request: &RevisionRequest) -> Result<Value> {
        let opened = self.open_local(&request.document)?;
        let folder = self.paths.new_session()?;
        let ext = if odt::is_odt(&opened.path) { "odt" } else { "docx" };
        let file = folder.join(format!("{}-{}.{ext}", file_stem(&opened.history_path), short(&request.revision)));
        history::extract_to_file(&opened.repo, &request.revision, &file)?;
        Ok(json!({ "file": file }))
    }

    /// Saves a revision as a new document next to the original, never overwriting a file.
    pub fn export(&self, request: &RevisionRequest) -> Result<Value> {
        let opened = self.open_local(&request.document)?;
        let folder = opened.history_path.parent().map(Path::to_path_buf).unwrap_or_default();
        let stem = format!("{}-{}", file_stem(&opened.history_path), short(&request.revision));
        let ext = if odt::is_odt(&opened.path) { "odt" } else { "docx" };
        let mut file = folder.join(format!("{stem}.{ext}"));
        let mut index = 2;
        while file.exists() {
            file = folder.join(format!("{stem}-{index}.{ext}"));
            index += 1;
        }
        history::extract_to_file(&opened.repo, &request.revision, &file)?;
        Ok(json!({ "file": file, "message": t!("ops.savedAs", path = file.display()) }))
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
            let glance = summary.glance_summary();
            let view = views::diff_summary(&document_name, revision, &summary.suggested_subject, &summary.diff_text, &glance);
            let mut value = serde_json::to_value(summary).map_err(|_| Error::data(t!("ops.summaryUnserializable")))?;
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
                    return Err(Error::invalid(t!("ops.badSnapshotPath")));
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
        let opened = self.local_original(&request.document, &t!("ops.actionSwitchBranch"))?;
        let repo = opened.repo.clone();
        review::ensure_replaceable(&opened.path)?;
        let from = repo.active_branch()?;
        let expected = repo.head()?.ok_or_else(|| Error::invalid(t!("ops.noCommitYet")))?;
        let target = request.name.clone();
        let target_tip = repo.branch_tip(&target)?.ok_or_else(|| Error::invalid(t!("ops.targetBranchNotFound")))?;
        let lock = repo.lock()?;
        let tip = match &request.message {
            Some(message) => repo
                .commit_file(&opened.path, message, &request.author, Some(&expected), Some(&from), None, None)?
                .unwrap_or(expected),
            None => {
                if fsutil::file_checksum(&opened.path)? != repo.snapshot_checksum(&expected)? {
                    return Err(Error::invalid(t!("ops.commitBeforeSwitch")));
                }
                expected
            }
        };
        let staged = self.paths.new_session()?.join(if odt::is_odt(&opened.path) { "切换目标.odt" } else { "切换目标.docx" });
        history::extract_to_file(&repo, &target_tip, &staged)?;
        if odt::is_odt(&staged) {
            odt::validate_file(&staged)?;
        }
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
            done_message: t!("ops.switched", target = &target),
            created: Instant::now(),
            _lock: lock,
        });
        Ok(json!({ "plan": plan, "document": opened.path, "changesFile": changes_file }))
    }

    /// Prepares restoring an old version: the current draft is committed first.
    pub fn restore_prepare(&self, request: &RevisionRequest) -> Result<Value> {
        let opened = self.local_original(&request.document, &t!("ops.actionRestore"))?;
        let repo = opened.repo.clone();
        review::ensure_replaceable(&opened.path)?;
        let lock = repo.lock()?;
        let current_hash = fsutil::file_checksum(&opened.path)?;
        let old_hash = repo.snapshot_checksum(&request.revision)?;
        if current_hash == old_hash {
            return Ok(json!({ "unchanged": true, "message": t!("ops.alreadyMatchesOld") }));
        }
        let branch = repo.active_branch()?;
        let head = repo.head()?;
        let head = repo
            .commit_file(&opened.path, &t!("ops.saveBeforeRestore"), &request.author, head.as_deref(), Some(&branch), None, None)?
            .or(head);
        let prepared = repo.prepared_from_revision(&request.revision)?;
        let staged = self.paths.new_session()?.join(if odt::is_odt(&opened.path) { "恢复版本.odt" } else { "恢复版本.docx" });
        history::extract_to_file(&repo, &request.revision, &staged)?;
        if odt::is_odt(&staged) {
            odt::validate_file(&staged)?;
        }
        let plan = self.store_plan(ReplacePlan {
            repo,
            document: opened.path.clone(),
            current_hash,
            staged,
            replacement_hash: old_hash,
            publish: Publish::Commit {
                prepared,
                message: t!("ops.restoreCommit", id = short(&request.revision)),
                author: request.author.clone(),
                head,
                branch,
                source_branch: None,
                source_tip: None,
                draft: None,
            },
            done_message: t!("ops.restored"),
            created: Instant::now(),
            _lock: lock,
        });
        Ok(json!({ "plan": plan, "document": opened.path, "changesFile": true }))
    }

    /// Prepares writing a finished merge draft back to the original and committing it.
    pub fn finish_merge_prepare(&self, request: &FinishMergeRequest) -> Result<Value> {
        let draft = document_path(&request.draft)?;
        let review = PendingReview::load(&self.paths, &draft)?.ok_or_else(|| Error::invalid(t!("ops.notMergeDraft")))?;
        if !(review.source_branch.is_some() || review.apply_to_original) {
            return Err(Error::invalid(t!("ops.commitDraftDirectly")));
        }
        let repo = self.repo_for_history(&review.original)?;
        identity::check(&repo, &review.original)?;
        if repo.active_branch()? != review.branch || repo.head()?.as_deref() != Some(review.head.as_str()) {
            return Err(Error::invalid(t!("ops.originalUpdatedDuringReview")));
        }
        if let Some(source) = &review.source_branch {
            if repo.branch_tip(source)? != review.source_tip {
                return Err(Error::invalid(t!("ops.sourceBranchUpdated")));
            }
        }
        review::ensure_replaceable(&review.original)?;
        let lock = repo.lock()?;
        let prepared = repo.prepare_snapshot_file(&draft)?;
        let head_hash = repo.snapshot_checksum(&review.head)?;
        let staged = self.paths.new_session()?.join("合并结果.docx");
        fsutil::copy_shared(&draft, &staged)?;
        if fsutil::file_checksum(&staged)? != prepared.checksum {
            return Err(Error::invalid(t!("ops.draftChangedWhilePreparing")));
        }
        let summary = match &review.source_branch {
            Some(source) => t!("ops.mergedBranch", source = remote::reference_label(source), branch = &review.branch),
            None => t!("ops.mergedReturnedDraft", branch = &review.branch),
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
            .ok_or_else(|| Error::invalid(t!("ops.planExpired")))?;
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
                Some(id) => t!("ops.mergeCommitted", summary = &message, id = short(id)),
                None => t!("ops.mergeMatchesLatest"),
            };
        } else if let (Publish::Commit { .. }, Some(id)) = (&plan.publish, &commit) {
            message = t!("ops.restoredWithCommit", id = short(id));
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
        let opened = self.open_original(&request.document, &t!("ops.actionMergeBranch"))?;
        let repo = &opened.repo;
        let branch = repo.active_branch()?;
        let tip = repo.head()?.ok_or_else(|| Error::invalid(t!("ops.noCommitYet")))?;
        check_merge_target(repo, &opened.path, &tip)?;
        let source_tip = repo.branch_tip(&request.source)?.ok_or_else(|| Error::invalid(t!("ops.sourceBranchNotFound")))?;
        if repo.is_ancestor(&source_tip, &tip)? {
            return Ok(json!({ "upToDate": true, "message": t!("ops.sourceAlreadyMerged") }));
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
            "notice": t!("ops.mergeDraftOpened", source = &label, branch = &branch),
        }))
    }

    /// Everything the Word add-in needs to build a branch-merge draft.
    ///
    /// Same three-way files as `merge_branch_plan`, plus the return-draft history of the incoming
    /// branch: which version the return was based on and which earlier rounds of that same review
    /// already went into this branch. The add-in merges a repeated return on top of the last round
    /// instead of re-merging the whole return, which would duplicate text.
    pub fn merge_context(&self, request: &MergeContextRequest) -> Result<Value> {
        let opened = self.open_original(&request.document, &t!("ops.actionMergeBranch"))?;
        let repo = &opened.repo;
        let branch = repo.active_branch()?;
        let tip = repo.head()?.ok_or_else(|| Error::invalid(t!("ops.noCommitYet")))?;
        check_merge_target(repo, &opened.path, &tip)?;
        let source_tip = repo.branch_tip(&request.source)?.ok_or_else(|| Error::invalid(t!("ops.sourceBranchNotFound")))?;
        if repo.is_ancestor(&source_tip, &tip)? {
            return Ok(json!({ "upToDate": true, "message": t!("ops.sourceAlreadyMerged") }));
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
            "notice": t!("ops.mergeDraftOpened", source = &label, branch = &branch),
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

    /// Saves a returned draft picked in the Word for Mac task pane (the web view can hand over
    /// bytes, not a path) into a session folder and returns its path for `review/import`.
    pub fn upload_review(&self, request: &UploadReviewRequest) -> Result<Value> {
        let name = Path::new(request.name.trim()).file_name().and_then(|n| n.to_str()).unwrap_or("");
        if !name.to_ascii_lowercase().ends_with(".docx") {
            return Err(Error::invalid(t!("ops.uploadBadFormat")));
        }
        let payload = match request.data.split_once(',') {
            Some((head, rest)) if head.starts_with("data:") => rest,
            _ => request.data.as_str(),
        };
        const UPLOAD_LIMIT: usize = 96 * 1024 * 1024;
        if payload.len() > UPLOAD_LIMIT / 3 * 4 + 16 {
            return Err(Error::invalid(t!("ops.uploadTooLarge")));
        }
        use base64::Engine;
        let bytes = base64::engine::general_purpose::STANDARD
            .decode(payload.trim())
            .map_err(|_| Error::invalid(t!("ops.uploadBadData")))?;
        if bytes.len() > UPLOAD_LIMIT {
            return Err(Error::invalid(t!("ops.uploadTooLarge")));
        }
        let file = self.paths.new_session()?.join(name);
        std::fs::write(&file, &bytes)?;
        docx::validate_file(&file)?;
        Ok(json!({ "file": file }))
    }

    /// Preserves the original return as a commit, optionally exposes it as a local branch, and
    /// prepares a merge for clients that request the combined operation.
    pub fn import_review(&self, request: &ImportRequest) -> Result<Value> {
        let opened = self.open_original(&request.document, &t!("ops.actionImportReview"))?;
        let repo = &opened.repo;
        let file = fsutil::full_path(Path::new(request.file.trim()));
        let is_docx = file.extension().and_then(|e| e.to_str()).is_some_and(|e| e.eq_ignore_ascii_case("docx"));
        if !file.is_file() || !is_docx {
            return Err(Error::invalid(t!("ops.chooseSavedReturn")));
        }
        if fsutil::same_path(&file, &opened.path) {
            return Err(Error::invalid(t!("ops.chooseReceivedReturn")));
        }
        docx::validate_file(&file)?;
        let prepare_merge = request.branch.is_none() && !request.archive_only;
        let imported = {
            let _lock = repo.lock()?;
            let branch = repo.active_branch()?;
            let tip = repo.head()?.ok_or_else(|| Error::invalid(t!("ops.noCommitYet")))?;
            if request.expected_head.as_ref().is_some_and(|expected| expected != &tip)
                || request.expected_branch.as_ref().is_some_and(|expected| expected != &branch)
            {
                return Err(Error::invalid(t!("ops.importStale")));
            }
            if prepare_merge {
                check_merge_target(repo, &opened.path, &tip)?;
            }
            let default_reviewer = t!("ops.defaultReviewer");
            repo.import_review_file(&file, &request.basis, request.branch.as_deref().map(str::trim),
                request.reviewer.as_deref().unwrap_or(&default_reviewer), &branch, &tip)?
        };
        let mut result = if prepare_merge {
            self.merge_branch_plan(&MergeBranchRequest { document: request.document.clone(), source: imported.source.clone() })?
        } else {
            json!({})
        };
        let message = if result["upToDate"] == true {
            t!("ops.returnAlreadyMerged")
        } else {
            let id = short(&imported.commit);
            match (&imported.branch, imported.reused) {
                (Some(name), true) => t!("ops.returnReusedBranch", id, name),
                (Some(name), false) => t!("ops.returnArchivedBranch", id, name),
                (None, true) => t!("ops.returnReused", id),
                (None, false) => t!("ops.returnArchived", id),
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
        let opened = self.open_original(&request.document, &t!("ops.actionMergeVersions"))?;
        let other = request.other.clone().ok_or_else(|| Error::invalid(t!("ops.chooseTwoVersions")))?;
        let branch = opened.repo.active_branch()?;
        let tip = opened.repo.head()?.ok_or_else(|| Error::invalid(t!("ops.noCommitYet")))?;
        let folder = self.paths.new_session()?;
        let original = folder.join("基准版本.docx");
        let revised = folder.join("修订版本.docx");
        history::extract_to_file(&opened.repo, &request.revision, &original)?;
        history::extract_to_file(&opened.repo, &other, &revised)?;
        Ok(json!({
            "draft": folder.join(format!("{}-合并稿.docx", file_stem(&opened.path))),
            "original": original, "revised": revised,
            "review": { "original": opened.path, "head": tip, "branch": branch, "recordOnlyMerge": true },
            "notice": t!("ops.versionsDraftOpened"),
        }))
    }

    /// Records the merge draft the add-in saved, tying it to the original history.
    pub fn register_review(&self, request: &RegisterRequest) -> Result<Value> {
        let draft = document_path(&request.draft)?;
        if !self.paths.is_session_file(&draft) {
            return Err(Error::invalid(t!("ops.draftOutsideSessions")));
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
        let opened = self.open_original(&request.document, &t!("ops.actionLinkRemote"))?;
        let url = request.url.clone().ok_or_else(|| Error::invalid(t!("ops.enterRepositoryUrl")))?;
        let branch = request.branch.clone().unwrap_or_else(|| "main".into());
        let state = self.with_cancel(request.operation.as_deref(), |cancel| {
            let _lock = opened.repo.lock()?;
            opened.repo.configure_remote(&url, &branch, self.allow_local_remotes)?;
            opened.repo.fetch_remote(self.allow_local_remotes, cancel)
        })?;
        let linked = match &opened.project {
            Some((project, _)) => t!("ops.projectRemoteLinked", project = views::folder_name(project.root())),
            None => t!("ops.remoteLinked"),
        };
        Ok(json!({ "remote": state, "message": format!("{linked}\n{}", state.caption) }))
    }

    pub fn remote_fetch(&self, request: &RemoteRequest) -> Result<Value> {
        let opened = self.open_original(&request.document, &t!("ops.actionFetch"))?;
        let state = self.with_cancel(request.operation.as_deref(), |cancel| {
            let _lock = opened.repo.lock()?;
            opened.repo.fetch_remote(self.allow_local_remotes, cancel)
        })?;
        Ok(json!({ "remote": state, "message": t!("ops.fetched", state = &state.caption) }))
    }

    pub fn remote_push(&self, request: &RemoteRequest) -> Result<Value> {
        let opened = self.open_original(&request.document, &t!("ops.actionPush"))?;
        let state = self.with_cancel(request.operation.as_deref(), |cancel| {
            let _lock = opened.repo.lock()?;
            opened.repo.push_remote(self.allow_local_remotes, cancel)
        })?;
        Ok(json!({ "remote": state, "message": t!("ops.pushed", state = &state.caption) }))
    }

    /// Fetches, then reports what pulling needs: nothing, a commit first, a merge draft, or a
    /// working-copy replacement plan (fast-forward).
    pub fn remote_pull(&self, request: &RemoteRequest) -> Result<Value> {
        let opened = self.open_original(&request.document, &t!("ops.actionPull"))?;
        let repo = opened.repo.clone();
        if repo.remote_url()?.is_none() {
            return Err(Error::invalid(t!("ops.linkRemoteFirst")));
        }
        let branch = repo.active_branch()?;
        let head = repo.head()?.ok_or_else(|| Error::invalid(t!("ops.commitOrCloneFirst")))?;
        let state = self.with_cancel(request.operation.as_deref(), |cancel| {
            let _lock = repo.lock()?;
            repo.fetch_remote(self.allow_local_remotes, cancel)
        })?;
        if state.unrelated {
            return Err(Error::invalid(t!("ops.unrelatedHistories")));
        }
        let Some(remote_tip) = state.remote_tip.clone().filter(|_| state.behind > 0) else {
            return Ok(json!({ "action": "none", "remote": state, "message": t!("ops.nothingToPull", state = &state.caption) }));
        };
        if repo.active_branch()? != branch || repo.head()?.as_deref() != Some(head.as_str()) {
            return Err(Error::invalid(t!("ops.branchChangedDuringFetch")));
        }
        let head_hash = repo.snapshot_checksum(&head)?;
        if fsutil::file_checksum(&opened.path)? != head_hash {
            return Ok(json!({
                "action": "commitFirst", "remote": state,
                "message": t!("ops.commitBeforePull"),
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
            done_message: t!("ops.pulled", id = short(&remote_tip)),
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
            "message": t!("ops.cloned", path = document.display()),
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
            return Err(Error::invalid(t!("ops.chooseLocalProjectFolder")));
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
            return Err(Error::invalid(t!("ops.localReferenceOnly")));
        }
        let path = fsutil::full_path(&request.path);
        if !path.is_file() {
            return Err(Error::invalid(t!("ops.fileToOpenNotFound")));
        }
        let extension = path
            .extension()
            .and_then(|ext| ext.to_str())
            .map(|ext| ext.to_ascii_lowercase())
            .unwrap_or_default();
        if !ALLOWED.contains(&extension.as_str()) {
            return Err(Error::invalid(t!("ops.unsupportedFileType")));
        }
        open_with_os(&path)?;
        Ok(json!({ "ok": true }))
    }

    fn protected_storage_roots(&self) -> [PathBuf; 4] {
        [
            fsutil::full_path(&self.paths.root),
            fsutil::full_path(self.paths.data_directory()),
            fsutil::full_path(&self.paths.repositories()),
            fsutil::full_path(&self.paths.sessions()),
        ]
    }

    fn ensure_safe_destination(&self, target: &Path) -> Result<()> {
        for guarded in self.protected_storage_roots() {
            if path_is_within(target, &guarded) {
                return Err(Error::invalid(t!("ops.protectedWorkspacePath")));
            }
        }
        Ok(())
    }

    fn ensure_mutable_item(&self, item: &Path) -> Result<PathBuf> {
        if !item.is_absolute() {
            return Err(Error::invalid(t!("ops.chooseLocalProjectFolder")));
        }
        let full = fsutil::full_path(item);
        if std::fs::symlink_metadata(&full).is_err() {
            return Err(Error::invalid(t!("ops.itemNotFound")));
        }
        if full.parent().is_none() || fsutil::same_path(&full, &wordgit_core::paths::home_dir()) {
            return Err(Error::invalid(t!("ops.protectedWorkspacePath")));
        }
        if full
            .file_name()
            .and_then(|n| n.to_str())
            .is_some_and(|n| n.eq_ignore_ascii_case(project::MARKER))
        {
            return Err(Error::invalid(t!("ops.protectedWorkspacePath")));
        }
        for guarded in self.protected_storage_roots() {
            if path_is_within(&full, &guarded) || path_is_within(&guarded, &full) {
                return Err(Error::invalid(t!("ops.protectedWorkspacePath")));
            }
        }
        Ok(full)
    }

    fn validate_workspace_folder(&self, folder: &Path) -> Result<PathBuf> {
        if !folder.is_absolute() {
            return Err(Error::invalid(t!("ops.chooseLocalProjectFolder")));
        }
        let full = fsutil::full_path(folder);
        if !full.is_dir() {
            return Err(Error::invalid(t!("ops.itemNotFound")));
        }
        self.ensure_safe_destination(&full)?;
        Ok(full)
    }

    /// Creates a blank ECMA-376 `.docx` inside `request.folder`.
    pub fn workspace_create_doc(&self, request: &WorkspaceCreateRequest) -> Result<Value> {
        let folder = self.validate_workspace_folder(&request.folder)?;
        let raw_trimmed = request.name.trim();
        if raw_trimmed.is_empty() {
            return Err(Error::invalid(t!("ops.invalidItemName")));
        }
        let candidate = if Path::new(raw_trimmed).extension().is_none() {
            format!("{raw_trimmed}.docx")
        } else {
            raw_trimmed.to_string()
        };
        if !history::is_safe_leaf_name(&candidate)
            || !Path::new(&candidate)
                .extension()
                .and_then(|e| e.to_str())
                .is_some_and(|e| e.eq_ignore_ascii_case("docx"))
        {
            return Err(Error::invalid(t!("ops.invalidItemName")));
        }
        let dest = folder.join(&candidate);
        self.ensure_safe_destination(&dest)?;
        if dest.exists() {
            return Err(Error::invalid(t!("ops.targetAlreadyExists", name = candidate)));
        }
        let bytes = docx::blank_docx_bytes()?;
        let mut file = std::fs::OpenOptions::new()
            .write(true)
            .create_new(true)
            .open(&dest)
            .map_err(|err| {
                if err.kind() == std::io::ErrorKind::AlreadyExists {
                    Error::invalid(t!("ops.targetAlreadyExists", name = candidate))
                } else {
                    Error::Io(err)
                }
            })?;
        use std::io::Write;
        file.write_all(&bytes)?;
        file.sync_all()?;
        drop(file);
        fsutil::sync_parent(&dest);
        Ok(json!({ "path": dest, "name": candidate }))
    }

    /// Creates a new subfolder inside `request.folder`.
    pub fn workspace_create_folder(&self, request: &WorkspaceCreateRequest) -> Result<Value> {
        let folder = self.validate_workspace_folder(&request.folder)?;
        let clean_name = request.name.trim().to_string();
        if !history::is_safe_leaf_name(&clean_name) {
            return Err(Error::invalid(t!("ops.invalidItemName")));
        }
        let dest = folder.join(&clean_name);
        self.ensure_safe_destination(&dest)?;
        if dest.exists() {
            return Err(Error::invalid(t!("ops.targetAlreadyExists", name = clean_name)));
        }
        std::fs::create_dir(&dest).map_err(|err| {
            if err.kind() == std::io::ErrorKind::AlreadyExists {
                Error::invalid(t!("ops.targetAlreadyExists", name = clean_name))
            } else {
                Error::Io(err)
            }
        })?;
        fsutil::sync_parent(&dest);
        Ok(json!({ "path": dest, "name": clean_name }))
    }

    /// Creates a sibling copy (`<stem> - 副本<ext>`) of an existing file without sharing its version history.
    pub fn workspace_duplicate(&self, request: &WorkspacePathRequest) -> Result<Value> {
        let source = self.ensure_mutable_item(&request.path)?;
        if !source.is_file() {
            return Err(Error::invalid(t!("ops.itemNotFound")));
        }
        let parent = source.parent().ok_or_else(|| Error::invalid(t!("ops.protectedWorkspacePath")))?;
        let file_name = source
            .file_name()
            .and_then(|n| n.to_str())
            .ok_or_else(|| Error::invalid(t!("ops.invalidItemName")))?;
        let (stem, ext) = match file_name.rfind('.') {
            Some(dot) if dot > 0 => (&file_name[..dot], &file_name[dot..]),
            _ => (file_name, ""),
        };
        let mut chosen_name = String::new();
        for index in 1..=999usize {
            let base = if index == 1 {
                t!("ops.copyName", stem = stem)
            } else {
                t!("ops.copyNameNumbered", stem = stem, n = index)
            };
            let candidate = format!("{base}{ext}");
            if !parent.join(&candidate).exists() {
                chosen_name = candidate;
                break;
            }
        }
        if chosen_name.is_empty() || !history::is_safe_leaf_name(&chosen_name) {
            return Err(Error::invalid(t!("ops.invalidItemName")));
        }
        let dest = parent.join(&chosen_name);
        self.ensure_safe_destination(&dest)?;
        std::fs::copy(&source, &dest)?;
        fsutil::sync_parent(&dest);
        Ok(json!({ "path": dest, "name": chosen_name }))
    }

    /// Renames a closed file or folder on disk and migrates any associated WordGit history.
    pub fn workspace_rename(&self, request: &WorkspaceRenameRequest) -> Result<Value> {
        let old_path = self.ensure_mutable_item(&request.path)?;
        let parent = old_path.parent().ok_or_else(|| Error::invalid(t!("ops.protectedWorkspacePath")))?;
        let is_dir = old_path.is_dir();
        let raw_trimmed = request.new_name.trim();
        if raw_trimmed.is_empty() {
            return Err(Error::invalid(t!("ops.invalidItemName")));
        }
        let candidate_name = if !is_dir && Path::new(raw_trimmed).extension().is_none() {
            match old_path.extension().and_then(|e| e.to_str()) {
                Some(ext) if !ext.is_empty() => format!("{raw_trimmed}.{ext}"),
                _ => raw_trimmed.to_string(),
            }
        } else {
            raw_trimmed.to_string()
        };
        if !history::is_safe_leaf_name(&candidate_name) {
            return Err(Error::invalid(t!("ops.invalidItemName")));
        }
        let new_path = parent.join(&candidate_name);
        self.ensure_safe_destination(&new_path)?;
        if old_path == new_path {
            return Ok(json!({ "path": old_path, "name": candidate_name }));
        }
        let case_only = same_doc_path(&old_path, &new_path);
        if !case_only && new_path.exists() {
            return Err(Error::invalid(t!("ops.targetAlreadyExists", name = candidate_name)));
        }
        if case_only {
            let staging = parent.join(format!("~wordgit-ren-{}-{}", wordgit_core::random_hex(4), candidate_name));
            std::fs::rename(&old_path, &staging)?;
            if let Err(err) = std::fs::rename(&staging, &new_path) {
                let _ = std::fs::rename(&staging, &old_path);
                return Err(Error::Io(err));
            }
        } else {
            std::fs::rename(&old_path, &new_path)?;
        }
        fsutil::sync_parent(&new_path);
        let warning = self.migrate_renamed_history(&old_path, &new_path, is_dir);
        Ok(json!({ "path": new_path, "name": candidate_name, "warning": warning }))
    }

    /// Migrates WordGit history after the editor renamed an already-open document via `SaveAs`.
    pub fn workspace_migrate_history(&self, request: &WorkspaceMigrateRequest) -> Result<Value> {
        if !request.from.is_absolute() || !request.to.is_absolute() {
            return Err(Error::invalid(t!("ops.badDocumentPath")));
        }
        let old_path = fsutil::full_path(&request.from);
        let new_path = fsutil::full_path(&request.to);
        self.ensure_safe_destination(&new_path)?;
        if odt::is_odt(&new_path) && !std::fs::symlink_metadata(&new_path).is_ok_and(|meta| meta.is_file()) {
            return Err(Error::invalid(t!("ops.itemNotFound")));
        }
        let warning = self.migrate_renamed_history(&old_path, &new_path, false);
        Ok(json!({ "ok": true, "warning": warning }))
    }

    fn migrate_renamed_history(&self, old_path: &Path, new_path: &Path, is_dir: bool) -> Option<String> {
        let git = self.git_path();
        let storage = self.paths.repositories();
        let mut skipped = Vec::new();
        let mut migrate = |old: &Path, new: &Path| {
            self.maintenance.unschedule(&history::repository_for(old, &storage));
            let moved = history::migrate_standalone_repository(old, new, &storage, git.as_deref());
            // The file has already moved. Never report a failed rename or overwrite another history.
            if odt::is_odt(new) && moved.is_err() {
                skipped.push(t!("ops.odtHistoryNotMoved", path = old.display()));
            }
        };
        // ODT always has its own repository, even below a DOCX project root.
        if !is_dir && (odt::is_odt(old_path) || odt::is_odt(new_path)) {
            if odt::is_odt(old_path) && odt::is_odt(new_path) {
                migrate(old_path, new_path);
            }
            return skipped.pop();
        }
        let probe = if is_dir { new_path.join("新文档.docx") } else { new_path.to_path_buf() };
        let mut in_project = false;
        if let Ok(Some(project)) = self.find_project(&probe) {
            // If the renamed folder IS the `.wordgit` project root itself, `Project::find` already
            // updated `state.root` via `check_location()`; refresh local identity bindings too.
            if is_dir && fsutil::same_path(project.root(), new_path) {
                project.rebind_existing_files();
                in_project = true;
            } else if path_is_within(old_path, project.root()) {
                let _ = project.update_renamed_entry(old_path, new_path, is_dir);
                in_project = true;
            }
        }
        if !is_dir {
            if !in_project && new_path.extension().is_some_and(|ext| ext.eq_ignore_ascii_case("docx")) {
                migrate(old_path, new_path);
            }
            return None;
        }
        // Keep walking inside projects for standalone ODT files only.
        let mut stack = vec![(new_path.to_path_buf(), 0usize, in_project)];
        while let Some((dir, depth, mut in_project)) = stack.pop() {
            if !in_project && dir.join(project::MARKER).is_file() {
                if let Ok(Some(nested)) = self.find_project(&dir.join("新文档.docx")) {
                    nested.rebind_existing_files();
                }
                in_project = true;
            }
            if depth >= 12 {
                continue;
            }
            let Ok(entries) = std::fs::read_dir(&dir) else { continue };
            for entry in entries.flatten() {
                let name = entry.file_name().to_string_lossy().into_owned();
                if name.starts_with('.') || name.starts_with("~$") {
                    continue;
                }
                let child = entry.path();
                let Ok(ft) = entry.file_type() else { continue };
                if ft.is_dir() {
                    stack.push((child, depth + 1, in_project));
                } else if ft.is_file() && (odt::is_odt(&child) || (!in_project && name.to_ascii_lowercase().ends_with(".docx"))) {
                    if let Ok(rel) = child.strip_prefix(new_path) {
                        migrate(&old_path.join(rel), &child);
                    }
                }
            }
        }
        (!skipped.is_empty()).then(|| skipped.join("\n"))
    }

    /// Moves a local file or subfolder to the operating system's Recycle Bin / Trash while
    /// preserving any background WordGit version repositories so restoring the file reconnects history.
    pub fn workspace_trash(&self, request: &WorkspacePathRequest) -> Result<Value> {
        let target = self.ensure_mutable_item(&request.path)?;
        move_to_trash(&target)?;
        Ok(json!({ "ok": true }))
    }

    /// Reveals a local file or folder in the operating system's file manager.
    pub fn workspace_reveal(&self, request: &WorkspacePathRequest) -> Result<Value> {
        if !request.path.is_absolute() {
            return Err(Error::invalid(t!("ops.chooseLocalProjectFolder")));
        }
        let target = fsutil::full_path(&request.path);
        if !target.exists() {
            if let Some(parent) = target.parent().filter(|p| p.is_dir()) {
                reveal_in_os(parent)?;
                return Ok(json!({ "ok": true }));
            }
            return Err(Error::invalid(t!("ops.itemNotFound")));
        }
        reveal_in_os(&target)?;
        Ok(json!({ "ok": true }))
    }

    /// Pops a native macOS choose-folder / choose-file dialog for the task pane and returns the
    /// chosen POSIX path. A cancelled dialog is a normal result, not an error.
    pub fn workspace_choose(&self, request: &ChooseRequest) -> Result<Value> {
        #[cfg(target_os = "macos")]
        {
            let folder = request.kind.as_deref() != Some("file");
            let script = if folder {
                format!("POSIX path of (choose folder with prompt \"{}\")", t!("ops.chooseFolderPrompt"))
            } else {
                format!("POSIX path of (choose file with prompt \"{}\")", t!("ops.chooseFilePrompt"))
            };
            let output = std::process::Command::new("/usr/bin/osascript")
                .arg("-e")
                .arg(script)
                .output()
                .map_err(|error| Error::invalid(t!("ops.chooseFailed", error = error)))?;
            if output.status.success() {
                let raw = String::from_utf8_lossy(&output.stdout).trim().to_string();
                if raw.is_empty() {
                    return Ok(json!({ "cancelled": true }));
                }
                let path = if raw == "/" { raw } else { raw.trim_end_matches('/').to_string() };
                return Ok(json!({ "path": path }));
            }
            let stderr = String::from_utf8_lossy(&output.stderr);
            if stderr.contains("-128") || stderr.to_ascii_lowercase().contains("cancel") {
                return Ok(json!({ "cancelled": true }));
            }
            Err(Error::invalid(t!("ops.chooseFailed", error = stderr.trim())))
        }
        #[cfg(not(target_os = "macos"))]
        {
            let _ = request;
            Err(Error::invalid(t!("ops.chooseUnsupported")))
        }
    }

    /// The on-disk identity of `request.document` without opening any repository or hashing the
    /// content. The Word for Mac task pane polls this around `Word.Document.save()`: Word
    /// replaces the saved file asynchronously after the Office.js call resolves, so the pane
    /// waits for this stamp to change and settle before asking the kernel to commit or restore.
    pub fn document_stamp(&self, request: &DocumentRequest) -> Result<Value> {
        let raw = request.document.trim();
        if raw.is_empty() {
            return Err(Error::invalid(t!("ops.saveLocalFirst")));
        }
        if raw.contains("://") {
            return Err(Error::invalid(t!("ops.cloudDocument")));
        }
        let path = fsutil::full_path(Path::new(raw));
        let is_docx = path.extension().and_then(|e| e.to_str()).is_some_and(|e| e.eq_ignore_ascii_case("docx"));
        if !is_docx {
            return Err(Error::invalid(t!("ops.docxOnly")));
        }
        let meta = match std::fs::metadata(&path) {
            Ok(meta) => meta,
            Err(_) => return Ok(json!({ "exists": false })),
        };
        let modified_ns = meta
            .modified()
            .ok()
            .and_then(|t| t.duration_since(std::time::UNIX_EPOCH).ok())
            .map(|d| d.as_nanos() as u64)
            .unwrap_or(0);
        #[cfg(unix)]
        let (device, ino) = {
            use std::os::unix::fs::MetadataExt;
            (meta.dev(), meta.ino())
        };
        #[cfg(not(unix))]
        let (device, ino) = (0u64, 0u64);
        Ok(json!({ "exists": true, "size": meta.len(), "modifiedNs": modified_ns, "device": device, "ino": ino }))
    }

    // ---- projects ----------------------------------------------------------------------------

    /// The project of `request.document` (a merge draft counts as its original) or of the
    /// folder `request.folder`.
    fn project_for(&self, request: &ProjectRequest) -> Result<Project> {
        let probe = match (&request.document, &request.folder) {
            (Some(document), _) => review::history_path(&self.paths, &document_path(document)?)?,
            (None, Some(folder)) => fsutil::full_path(Path::new(folder.trim())).join("新文档.docx"),
            (None, None) => return Err(Error::invalid(t!("ops.specifyDocumentOrFolder"))),
        };
        self.find_project(&probe)?
            .ok_or_else(|| Error::invalid(t!("ops.notInProject")))
    }

    /// Makes a folder (by default the document's folder) a project, bringing along the
    /// standalone histories of the documents already in it.
    pub fn project_create(&self, request: &ProjectRequest) -> Result<Value> {
        let folder = match (&request.folder, &request.document) {
            (Some(folder), _) => fsutil::full_path(Path::new(folder.trim())),
            (None, Some(document)) => document_path(document)?
                .parent()
                .map(Path::to_path_buf)
                .ok_or_else(|| Error::invalid(t!("ops.badDocumentPath")))?,
            (None, None) => return Err(Error::invalid(t!("ops.chooseProjectFolder"))),
        };
        if self.paths.is_session_file(&folder.join("新文档.docx")) || fsutil::same_path(&folder, &self.paths.sessions()) {
            return Err(Error::invalid(t!("ops.sessionFolderNotProject")));
        }
        let git = self.git_path();
        let project = Project::create(&folder, &self.paths.repositories(), git.as_deref(), Some(self.commit_hook()))?;
        let notices = {
            let repo = project.repo()?;
            let lock = repo.lock()?;
            project.adopt_all(&lock)?
        };
        let mut message = t!("ops.projectCreated", path = project.root().display());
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

    /// Commits each of `paths` with one message, as `commit` would one by one (so drafts with a
    /// pending merge or a moved history are refused the same way). A failure does not stop the
    /// others; the result lists what was committed, unchanged and refused.
    pub fn project_commit(&self, request: &ProjectCommitRequest) -> Result<Value> {
        if request.message.trim().is_empty() {
            return Err(Error::invalid(t!("projectCommit.emptyMessage")));
        }
        if request.paths.is_empty() {
            return Err(Error::invalid(t!("projectCommit.none")));
        }
        let project = self.project_for(&ProjectRequest {
            document: request.document.clone(),
            folder: request.folder.clone(),
            files: None,
            operation: None,
        })?;
        let (mut committed, mut unchanged, mut failed) = (Vec::new(), Vec::new(), Vec::new());
        for path in &request.paths {
            let candidate = Path::new(path.trim());
            let absolute = if candidate.is_absolute() { fsutil::full_path(candidate) } else { project.root().join(candidate) };
            let relative = absolute.strip_prefix(project.root()).map(|p| p.to_string_lossy().replace('\\', "/")).unwrap_or_default();
            let outcome = if relative.is_empty() || relative.starts_with("..") {
                Err(Error::invalid(t!("projectCommit.outside", path)))
            } else {
                self.commit(&CommitRequest {
                    document: absolute.to_string_lossy().into_owned(),
                    message: request.message.clone(),
                    author: request.author.clone(),
                    expected_head: None,
                    expected_branch: None,
                })
            };
            match outcome {
                Ok(result) if result["commit"].is_string() => {
                    committed.push(json!({ "path": relative, "commit": result["commit"], "branch": result["branch"] }))
                }
                Ok(_) => unchanged.push(json!({ "path": relative })),
                Err(error) => failed.push(json!({ "path": if relative.is_empty() { path.clone() } else { relative }, "error": error.to_string() })),
            }
        }
        let mut lines = vec![t!("projectCommit.committed", count = committed.len())];
        if !unchanged.is_empty() {
            lines.push(t!("projectCommit.unchanged", count = unchanged.len()));
        }
        if !failed.is_empty() {
            lines.push(t!("projectCommit.failed", count = failed.len()));
            for entry in &failed {
                lines.push(t!(
                    "projectCommit.failedLine",
                    path = entry["path"].as_str().unwrap_or(""),
                    error = entry["error"].as_str().unwrap_or("")
                ));
            }
        }
        Ok(json!({
            "committed": committed,
            "unchanged": unchanged,
            "failed": failed,
            "message": lines.join("\n"),
            "project": views::project(&project.overview()?),
        }))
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
            return Err(Error::invalid(t!("ops.linkProjectRemoteFirst")));
        }
        self.with_cancel(request.operation.as_deref(), |cancel| {
            let _lock = repo.lock()?;
            repo.fetch_remote(self.allow_local_remotes, cancel)
        })?;
        let overview = project.overview()?;
        let behind = overview.files.iter().filter(|f| f.remote.behind > 0).count();
        let message = t!("ops.projectFetched", behind, incoming = overview.incoming.len());
        Ok(json!({ "message": message, "project": views::project(&overview) }))
    }

    /// Pushes every document with new commits in one transfer.
    pub fn project_push(&self, request: &ProjectRequest) -> Result<Value> {
        let project = self.project_for(request)?;
        let (pushed, blocked) = self.with_cancel(request.operation.as_deref(), |cancel| {
            let _lock = project.repo()?.lock()?;
            project.push_all(self.allow_local_remotes, cancel)
        })?;
        let separator = t!("ops.listSeparator");
        let mut message = if pushed.is_empty() {
            t!("ops.nothingToPush")
        } else {
            t!("ops.projectPushed", count = pushed.len(), documents = pushed.join(&separator))
        };
        if !blocked.is_empty() {
            message.push('\n');
            message.push_str(&t!("ops.projectPushBlocked", documents = blocked.join(&separator)));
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
            t!("ops.nothingToReceive")
        } else {
            t!("ops.received", count = restored.len())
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
            Some(root) => t!("ops.projectCloned", path = root.display(), count = cloned.documents.len()),
            None => t!("ops.cloned", path = cloned.documents.first().map(|d| d.display().to_string()).unwrap_or_default()),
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
        return Err(Error::invalid(t!("ops.osOpenFailed", path = path.display(), code)));
    }
    Ok(())
}

#[cfg(target_os = "macos")]
fn open_with_os(path: &Path) -> Result<()> {
    std::process::Command::new("open")
        .arg("--")
        .arg(path)
        .spawn()
        .map_err(|error| Error::invalid(t!("ops.openFailed", error)))?;
    Ok(())
}

#[cfg(all(unix, not(target_os = "macos")))]
fn open_with_os(path: &Path) -> Result<()> {
    std::process::Command::new("xdg-open")
        .arg(path)
        .spawn()
        .map_err(|error| Error::invalid(t!("ops.openFailed", error)))?;
    Ok(())
}

fn directory_size(path: &Path) -> u64 {
    let Ok(meta) = std::fs::symlink_metadata(path) else { return 0 };
    if meta.file_type().is_symlink() {
        return 0;
    }
    if meta.is_file() {
        return meta.len();
    }
    let Ok(entries) = std::fs::read_dir(path) else { return 0 };
    let mut total: u64 = 0;
    for entry in entries.flatten() {
        total = total.saturating_add(directory_size(&entry.path()));
    }
    total
}

fn count_direct_entries<F: Fn(&Path) -> bool>(dir: &Path, predicate: F) -> usize {
    let Ok(entries) = std::fs::read_dir(dir) else { return 0 };
    entries.flatten().filter(|entry| predicate(&entry.path())).count()
}

fn folder_has_extension(dir: &Path, extension: &str) -> bool {
    let Ok(entries) = std::fs::read_dir(dir) else { return false };
    for entry in entries.flatten() {
        let path = entry.path();
        if path.is_dir() && folder_has_extension(&path, extension) {
            return true;
        }
        if path.extension().and_then(|e| e.to_str()).is_some_and(|e| e.eq_ignore_ascii_case(extension)) {
            return true;
        }
    }
    false
}

fn format_bytes(bytes: u64) -> String {
    const KB: f64 = 1024.0;
    const MB: f64 = 1024.0 * 1024.0;
    const GB: f64 = 1024.0 * 1024.0 * 1024.0;
    let value = bytes as f64;
    if bytes < 1024 {
        format!("{bytes} B")
    } else if value < MB {
        format!("{:.1} KB", value / KB)
    } else if value < GB {
        format!("{:.1} MB", value / MB)
    } else {
        format!("{:.2} GB", value / GB)
    }
}

fn same_doc_path(a: &Path, b: &Path) -> bool {
    let left = fsutil::full_path(a).to_string_lossy().into_owned();
    let right = fsutil::full_path(b).to_string_lossy().into_owned();
    if cfg!(any(windows, target_os = "macos")) {
        history::upper_invariant(&left) == history::upper_invariant(&right)
    } else {
        left == right
    }
}

fn path_is_within(candidate: &Path, base: &Path) -> bool {
    let cand_raw = fsutil::full_path(candidate)
        .to_string_lossy()
        .trim_end_matches(['\\', '/'])
        .to_string();
    let base_raw = fsutil::full_path(base)
        .to_string_lossy()
        .trim_end_matches(['\\', '/'])
        .to_string();
    let (cand_cmp, base_cmp) = if cfg!(any(windows, target_os = "macos")) {
        (history::upper_invariant(&cand_raw), history::upper_invariant(&base_raw))
    } else {
        (cand_raw, base_raw)
    };
    if cand_cmp == base_cmp {
        return true;
    }
    if cand_cmp.len() <= base_cmp.len() || !cand_cmp.starts_with(&base_cmp) {
        return false;
    }
    matches!(cand_cmp.as_bytes().get(base_cmp.len()), Some(b'\\' | b'/'))
}

#[cfg(windows)]
fn reveal_in_os(path: &Path) -> Result<()> {
    use std::os::windows::process::CommandExt;
    let mut clean = fsutil::full_path(path).to_string_lossy().into_owned();
    if let Some(stripped) = clean.strip_prefix(r"\\?\UNC\") {
        clean = format!(r"\\{stripped}");
    } else if let Some(stripped) = clean.strip_prefix(r"\\?\") {
        clean = stripped.to_string();
    }
    let mut cmd = std::process::Command::new("explorer.exe");
    if path.is_file() {
        cmd.raw_arg(format!("/select,\"{clean}\""));
    } else {
        cmd.raw_arg(format!("\"{clean}\""));
    }
    cmd.spawn().map_err(|error| Error::invalid(t!("ops.revealFailed", error)))?;
    Ok(())
}

#[cfg(target_os = "macos")]
fn reveal_in_os(path: &Path) -> Result<()> {
    let mut cmd = std::process::Command::new("open");
    if path.is_file() {
        cmd.arg("-R").arg("--").arg(path);
    } else {
        cmd.arg("--").arg(path);
    }
    cmd.spawn().map_err(|error| Error::invalid(t!("ops.revealFailed", error)))?;
    Ok(())
}

#[cfg(all(unix, not(target_os = "macos")))]
fn encoded_path(path: &Path) -> String {
    use std::fmt::Write;
    use std::os::unix::ffi::OsStrExt;
    let mut encoded = String::new();
    for &b in path.as_os_str().as_bytes() {
        if b.is_ascii_alphanumeric() || matches!(b, b'/' | b'-' | b'_' | b'.' | b'~') {
            encoded.push(b as char);
        } else {
            write!(encoded, "%{b:02X}").unwrap();
        }
    }
    encoded
}

#[cfg(target_os = "linux")]
fn show_in_file_manager(path: &Path) -> bool {
    use std::process::{Command, Stdio};
    // Wait for a reply so an unavailable FileManager1 can fall back to xdg-open.
    Command::new("dbus-send")
        .args([
            "--session", "--print-reply", "--reply-timeout=2000",
            "--dest=org.freedesktop.FileManager1", "/org/freedesktop/FileManager1",
            "org.freedesktop.FileManager1.ShowItems",
        ])
        .arg(format!("array:string:file://{}", encoded_path(path)))
        .arg("string:")
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .status()
        .is_ok_and(|status| status.success())
}

#[cfg(all(unix, not(target_os = "macos")))]
fn reveal_in_os(path: &Path) -> Result<()> {
    #[cfg(target_os = "linux")]
    if path.is_file() && show_in_file_manager(path) {
        return Ok(());
    }
    let folder = if path.is_dir() {
        path
    } else {
        path.parent().unwrap_or(path)
    };
    std::process::Command::new("xdg-open")
        .arg(folder)
        .spawn()
        .map_err(|error| Error::invalid(t!("ops.revealFailed", error)))?;
    Ok(())
}

#[cfg(windows)]
fn move_to_trash(path: &Path) -> Result<()> {
    use std::os::windows::ffi::OsStrExt;

    #[cfg(target_pointer_width = "64")]
    #[repr(C)]
    struct ShFileOpStructW {
        hwnd: isize,
        w_func: u32,
        p_from: *const u16,
        p_to: *const u16,
        f_flags: u16,
        f_any_operations_aborted: i32,
        h_name_mappings: *mut std::ffi::c_void,
        lpsz_progress_title: *const u16,
    }

    #[cfg(target_pointer_width = "32")]
    #[repr(C, packed)]
    struct ShFileOpStructW {
        hwnd: isize,
        w_func: u32,
        p_from: *const u16,
        p_to: *const u16,
        f_flags: u16,
        f_any_operations_aborted: i32,
        h_name_mappings: *mut std::ffi::c_void,
        lpsz_progress_title: *const u16,
    }

    #[link(name = "shell32")]
    extern "system" {
        fn SHFileOperationW(lp_file_op: *mut ShFileOpStructW) -> i32;
    }

    const FO_DELETE: u32 = 3;
    const FOF_SILENT: u16 = 0x0004;
    const FOF_NOCONFIRMATION: u16 = 0x0010;
    const FOF_ALLOWUNDO: u16 = 0x0040;
    const FOF_NOERRORUI: u16 = 0x0400;

    let mut raw = fsutil::full_path(path).to_string_lossy().into_owned();
    if let Some(stripped) = raw.strip_prefix(r"\\?\UNC\") {
        raw = format!(r"\\{stripped}");
    } else if let Some(stripped) = raw.strip_prefix(r"\\?\") {
        raw = stripped.to_string();
    }
    while raw.len() > 3 && (raw.ends_with('\\') || raw.ends_with('/')) {
        raw.pop();
    }
    let mut wide: Vec<u16> = std::ffi::OsStr::new(&raw).encode_wide().collect();
    wide.push(0);
    wide.push(0);

    let mut op = ShFileOpStructW {
        hwnd: 0,
        w_func: FO_DELETE,
        p_from: wide.as_ptr(),
        p_to: std::ptr::null(),
        f_flags: FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI | FOF_SILENT,
        f_any_operations_aborted: 0,
        h_name_mappings: std::ptr::null_mut(),
        lpsz_progress_title: std::ptr::null(),
    };
    // SAFETY: `wide` is double-NUL-terminated and outlives the synchronous Win32 call.
    let status = unsafe { SHFileOperationW(&mut op) };
    let aborted = op.f_any_operations_aborted;
    if status != 0 || aborted != 0 {
        return Err(Error::invalid(t!("ops.trashFailed", error = format!("0x{status:X}"))));
    }
    Ok(())
}

#[cfg(target_os = "macos")]
fn move_to_trash(path: &Path) -> Result<()> {
    let trash = wordgit_core::paths::home_dir().join(".Trash");
    std::fs::create_dir_all(&trash).map_err(|e| Error::invalid(t!("ops.trashFailed", error = e)))?;
    let name = path
        .file_name()
        .and_then(|n| n.to_str())
        .ok_or_else(|| Error::invalid(t!("ops.invalidItemName")))?;
    let mut dest = trash.join(name);
    if dest.exists() {
        let stamp = wordgit_core::paths::compact_utc(wordgit_core::paths::now_seconds());
        let (stem, ext) = match name.rfind('.') {
            Some(dot) if dot > 0 => (&name[..dot], &name[dot..]),
            _ => (name, ""),
        };
        dest = trash.join(format!("{stem} {stamp}-{}{ext}", wordgit_core::random_hex(2)));
    }
    move_entry_across_devices(path, &dest).map_err(|e| Error::invalid(t!("ops.trashFailed", error = e)))?;
    Ok(())
}

#[cfg(any(all(unix, not(target_os = "macos")), test))]
fn format_trashinfo_iso(stamp: &str) -> String {
    if stamp.len() == 14 && stamp.bytes().all(|b| b.is_ascii_digit()) {
        format!(
            "{}-{}-{}T{}:{}:{}",
            &stamp[0..4],
            &stamp[4..6],
            &stamp[6..8],
            &stamp[8..10],
            &stamp[10..12],
            &stamp[12..14]
        )
    } else {
        "1970-01-01T00:00:00".to_string()
    }
}

#[cfg(all(unix, not(target_os = "macos")))]
fn move_to_trash(path: &Path) -> Result<()> {
    let base = std::env::var_os("XDG_DATA_HOME")
        .filter(|v| !v.is_empty())
        .map(PathBuf::from)
        .unwrap_or_else(|| wordgit_core::paths::home_dir().join(".local/share"));
    let trash_files = base.join("Trash/files");
    let trash_info = base.join("Trash/info");
    std::fs::create_dir_all(&trash_files).map_err(|e| Error::invalid(t!("ops.trashFailed", error = e)))?;
    std::fs::create_dir_all(&trash_info).map_err(|e| Error::invalid(t!("ops.trashFailed", error = e)))?;
    let name = path
        .file_name()
        .and_then(|n| n.to_str())
        .ok_or_else(|| Error::invalid(t!("ops.invalidItemName")))?;
    let (stem, ext) = match name.rfind('.') {
        Some(dot) if dot > 0 => (&name[..dot], &name[dot..]),
        _ => (name, ""),
    };
    let mut chosen = name.to_string();
    let mut seq = 2usize;
    while trash_files.join(&chosen).exists() || trash_info.join(format!("{chosen}.trashinfo")).exists() {
        chosen = format!("{stem}.{seq}{ext}");
        seq += 1;
    }
    let encoded_path = encoded_path(path);
    let stamp = wordgit_core::paths::compact_utc(wordgit_core::paths::now_seconds());
    let iso = format_trashinfo_iso(&stamp);
    let info_body = format!("[Trash Info]\nPath={encoded_path}\nDeletionDate={iso}\n");
    let info_file = trash_info.join(format!("{chosen}.trashinfo"));
    std::fs::write(&info_file, info_body.as_bytes()).map_err(|e| Error::invalid(t!("ops.trashFailed", error = e)))?;
    if let Err(err) = move_entry_across_devices(path, &trash_files.join(&chosen)) {
        let _ = std::fs::remove_file(&info_file);
        return Err(Error::invalid(t!("ops.trashFailed", error = err)));
    }
    Ok(())
}

#[cfg(unix)]
fn move_entry_across_devices(src: &Path, dst: &Path) -> std::io::Result<()> {
    match std::fs::rename(src, dst) {
        Ok(()) => Ok(()),
        Err(err) if err.kind() == std::io::ErrorKind::CrossesDevices => {
            copy_and_remove_entry(src, dst)
        }
        Err(err) => Err(err),
    }
}

#[cfg(any(unix, test))]
fn copy_and_remove_entry(src: &Path, dst: &Path) -> std::io::Result<()> {
    let meta = std::fs::symlink_metadata(src)?;
    if let Err(err) = copy_tree_preserving_symlinks(src, dst, &meta) {
        remove_partial_entry(dst);
        return Err(err);
    }
    if meta.is_dir() {
        std::fs::remove_dir_all(src)
    } else {
        std::fs::remove_file(src)
    }
}

#[cfg(any(unix, test))]
fn copy_tree_preserving_symlinks(
    src: &Path,
    dst: &Path,
    root_meta: &std::fs::Metadata,
) -> std::io::Result<()> {
    let root_ft = root_meta.file_type();
    if root_ft.is_symlink() {
        return duplicate_symlink(src, dst);
    }
    if !root_ft.is_dir() {
        std::fs::copy(src, dst)?;
        return Ok(());
    }
    let mut stack = vec![(src.to_path_buf(), dst.to_path_buf())];
    while let Some((cur_src, cur_dst)) = stack.pop() {
        std::fs::create_dir(&cur_dst)?;
        for entry in std::fs::read_dir(&cur_src)? {
            let entry = entry?;
            let child_src = entry.path();
            let child_dst = cur_dst.join(entry.file_name());
            let ft = entry.file_type()?;
            if ft.is_symlink() {
                duplicate_symlink(&child_src, &child_dst)?;
            } else if ft.is_dir() {
                stack.push((child_src, child_dst));
            } else if ft.is_file() {
                std::fs::copy(&child_src, &child_dst)?;
            }
        }
    }
    Ok(())
}

#[cfg(any(unix, test))]
fn remove_partial_entry(dst: &Path) {
    if let Ok(meta) = std::fs::symlink_metadata(dst) {
        if meta.is_dir() {
            let _ = std::fs::remove_dir_all(dst);
        } else {
            let _ = std::fs::remove_file(dst);
        }
    }
}

#[cfg(unix)]
fn duplicate_symlink(src: &Path, dst: &Path) -> std::io::Result<()> {
    let target = std::fs::read_link(src)?;
    std::os::unix::fs::symlink(target, dst)
}

#[cfg(all(not(unix), test))]
fn duplicate_symlink(src: &Path, dst: &Path) -> std::io::Result<()> {
    std::fs::copy(src, dst).map(|_| ())
}

#[cfg(test)]
mod tests {
    use super::*;

    pub(super) fn test_context(name: &str) -> (PathBuf, Arc<Context>) {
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
    fn document_stamp_reports_disk_identity() {
        let (root, ctx) = test_context("stamp");
        let doc = root.join("paper.docx");
        let request = |path: &Path| serde_json::from_value::<DocumentRequest>(json!({ "document": path })).unwrap();
        assert_eq!(ctx.document_stamp(&request(&doc)).unwrap()["exists"], json!(false));
        std::fs::write(&doc, b"one").unwrap();
        let first = ctx.document_stamp(&request(&doc)).unwrap();
        assert_eq!(first["exists"], json!(true));
        assert_eq!(first["size"], json!(3));
        assert!(first["modifiedNs"].as_u64().unwrap() > 0);
        assert!(ctx.document_stamp(&request(Path::new("https://x/y.docx"))).is_err());
        assert!(ctx.document_stamp(&request(Path::new("/tmp/a.doc"))).is_err());
        let _ = std::fs::remove_dir_all(&root);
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

    #[test]
    fn storage_stats_and_cache_cleanup_preserve_pending_merges() {
        let (root, ctx) = test_context("storage");
        let repo_a = ctx.paths.repositories().join("doc-a.git");
        std::fs::create_dir_all(&repo_a).unwrap();
        std::fs::write(repo_a.join("pack"), vec![1u8; 2048]).unwrap();

        let idle_session = ctx.paths.sessions().join("idle-preview");
        std::fs::create_dir_all(&idle_session).unwrap();
        std::fs::write(idle_session.join("preview.docx"), vec![2u8; 4096]).unwrap();

        let merge_session = ctx.paths.sessions().join("active-merge");
        std::fs::create_dir_all(&merge_session).unwrap();
        std::fs::write(merge_session.join("draft.docx"), vec![3u8; 1024]).unwrap();
        std::fs::write(merge_session.join("draft.docx.wordgit"), b"meta").unwrap();

        let before = ctx.storage_stats(&StorageStatsRequest::default()).unwrap();
        assert_eq!(before["repositoriesCount"], 1);
        assert_eq!(before["repositoriesBytes"], 2048);
        assert_eq!(before["sessionsCount"], 2);
        assert!(before["sessionsBytes"].as_u64().unwrap() >= 5120);

        let cleaned = ctx.clean_cache(&EmptyRequest {}).unwrap();
        assert_eq!(cleaned["removedCount"], 1);
        assert_eq!(cleaned["freedBytes"], 4096);
        assert!(!idle_session.exists());
        assert!(merge_session.exists());
        assert_eq!(cleaned["stats"]["sessionsCount"], 1);
        let _ = std::fs::remove_dir_all(&root);
    }

    pub(super) fn make_test_docx(body: &str) -> Vec<u8> {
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
        assert_eq!(initial["view"]["glance"], "首次提交 · 2 个段落 · 含「引言」");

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
        assert_eq!(dirty["view"]["glance"], "修改 1 段，新增 1 段 · 涉及「引言」");

        // Commit v2 and inspect historical commit diff
        let c2 = ctx
            .commit(&CommitRequest {
                document: doc_str.clone(),
                message: "修订引言".into(),
                author: "Tester".into(),
                expected_head: Some(Some(rev1)),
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

    #[test]
    fn delete_standalone_document_history_enforces_ab_confirmation_and_guards() {
        let (root, ctx) = test_context("delete-history");
        let doc = root.join("Thesis.docx");
        let other = root.join("Other.docx");
        let doc_str = doc.to_string_lossy().into_owned();
        let other_str = other.to_string_lossy().into_owned();
        let doc_bytes = make_test_docx(r#"<w:p><w:r><w:t>独立论文正文第 1 版</w:t></w:r></w:p>"#);
        let other_bytes = make_test_docx(r#"<w:p><w:r><w:t>另一份独立稿件</w:t></w:r></w:p>"#);
        std::fs::write(&doc, &doc_bytes).unwrap();
        std::fs::write(&other, &other_bytes).unwrap();

        // 1. Before any commit: noHistory, cannot delete
        let initial_stats = ctx.storage_stats(&StorageStatsRequest { document: Some(doc_str.clone()) }).unwrap();
        assert_eq!(initial_stats["documentHistory"]["state"], "noHistory");
        assert_eq!(initial_stats["documentHistory"]["canDelete"], false);
        assert!(ctx
            .delete_document_history(&DeleteDocumentHistoryRequest {
                document: doc_str.clone(),
                confirm_name: "Thesis.docx".into(),
                acknowledged: true,
            })
            .is_err());

        // 2. Commit Thesis.docx (2 commits, 2 branches) and Other.docx (1 commit)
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
        ctx.create_branch(&BranchRequest {
            document: doc_str.clone(),
            name: "draft-2".into(),
            revision: Some(rev1.clone()),
            message: None,
            author: String::new(),
        })
        .unwrap();
        let doc_bytes_v2 = make_test_docx(r#"<w:p><w:r><w:t>独立论文正文第 2 版</w:t></w:r></w:p>"#);
        std::fs::write(&doc, &doc_bytes_v2).unwrap();
        ctx.commit(&CommitRequest {
            document: doc_str.clone(),
            message: "二稿".into(),
            author: "Tester".into(),
            expected_head: Some(Some(rev1.clone())),
            expected_branch: None,
        })
        .unwrap();
        ctx.commit(&CommitRequest {
            document: other_str.clone(),
            message: "其他文档初稿".into(),
            author: "Tester".into(),
            expected_head: None,
            expected_branch: None,
        })
        .unwrap();

        let repo_dir = history::repository_for(&doc, &ctx.paths.repositories());
        let other_repo_dir = history::repository_for(&other, &ctx.paths.repositories());
        assert!(repo_dir.join("HEAD").is_file());
        assert!(other_repo_dir.join("HEAD").is_file());

        // Mark a mock object read-only to verify Windows read-only Git pack/object cleanup
        let ro_marker = repo_dir.join("objects").join("readonly-test.pack");
        std::fs::write(&ro_marker, b"packdata").unwrap();
        let mut perms = std::fs::metadata(&ro_marker).unwrap().permissions();
        perms.set_readonly(true);
        std::fs::set_permissions(&ro_marker, perms).unwrap();

        let ready_stats = ctx.storage_stats(&StorageStatsRequest { document: Some(doc_str.clone()) }).unwrap();
        assert_eq!(ready_stats["documentHistory"]["state"], "standalone");
        assert_eq!(ready_stats["documentHistory"]["canDelete"], true);
        assert_eq!(ready_stats["documentHistory"]["fileName"], "Thesis.docx");
        assert_eq!(ready_stats["documentHistory"]["commits"], 2);
        assert_eq!(ready_stats["documentHistory"]["branches"], 2);
        assert_eq!(ready_stats["repositoriesCount"], 2);

        // 3. Enforce A+B dual confirmation: missing checkbox OR mismatched file name must refuse
        assert!(ctx
            .delete_document_history(&DeleteDocumentHistoryRequest {
                document: doc_str.clone(),
                confirm_name: "Thesis.docx".into(),
                acknowledged: false,
            })
            .is_err());
        assert!(ctx
            .delete_document_history(&DeleteDocumentHistoryRequest {
                document: doc_str.clone(),
                confirm_name: "WrongName.docx".into(),
                acknowledged: true,
            })
            .is_err());
        assert!(ctx
            .delete_document_history(&DeleteDocumentHistoryRequest {
                document: doc_str.clone(),
                confirm_name: "thesis.docx".into(),
                acknowledged: true,
            })
            .is_err());
        assert!(repo_dir.exists());

        // 4. Refuse deletion while an unfinished merge draft points to Thesis.docx
        let session_dir = ctx.paths.new_session().unwrap();
        let merge_draft = session_dir.join("Merged.docx");
        std::fs::write(&merge_draft, &doc_bytes_v2).unwrap();
        let pending = PendingReview {
            original: fsutil::full_path(&doc),
            head: rev1.clone(),
            branch: "main".into(),
            source_branch: Some("draft-2".into()),
            source_tip: Some(rev1),
            apply_to_original: false,
            record_only_merge: false,
        };
        pending.save(&merge_draft, &pending.head).unwrap();

        let blocked_stats = ctx.storage_stats(&StorageStatsRequest { document: Some(doc_str.clone()) }).unwrap();
        assert_eq!(blocked_stats["documentHistory"]["state"], "pendingMerge");
        assert_eq!(blocked_stats["documentHistory"]["canDelete"], false);
        assert!(ctx
            .delete_document_history(&DeleteDocumentHistoryRequest {
                document: doc_str.clone(),
                confirm_name: "Thesis.docx".into(),
                acknowledged: true,
            })
            .is_err());
        std::fs::remove_dir_all(&session_dir).unwrap();

        // 5. Refuse deletion for documents inside a multi-document project
        let proj_dir = root.join("ProjectSuite");
        std::fs::create_dir_all(&proj_dir).unwrap();
        let proj_doc = proj_dir.join("Chapter1.docx");
        let proj_doc_str = proj_doc.to_string_lossy().into_owned();
        std::fs::write(&proj_doc, &other_bytes).unwrap();
        ctx.project_create(&ProjectRequest {
            document: None,
            folder: Some(proj_dir.to_string_lossy().into_owned()),
            files: None,
            operation: None,
        })
        .unwrap();
        ctx.commit(&CommitRequest {
            document: proj_doc_str.clone(),
            message: "项目章节初稿".into(),
            author: "Tester".into(),
            expected_head: None,
            expected_branch: None,
        })
        .unwrap();
        let proj_stats = ctx.storage_stats(&StorageStatsRequest { document: Some(proj_doc_str.clone()) }).unwrap();
        assert_eq!(proj_stats["documentHistory"]["state"], "project");
        assert_eq!(proj_stats["documentHistory"]["canDelete"], false);
        assert!(ctx
            .delete_document_history(&DeleteDocumentHistoryRequest {
                document: proj_doc_str,
                confirm_name: "Chapter1.docx".into(),
                acknowledged: true,
            })
            .is_err());

        // 6. Valid A+B deletion removes ONLY Thesis.docx's repository and keeps Thesis.docx untouched
        let deleted = ctx
            .delete_document_history(&DeleteDocumentHistoryRequest {
                document: doc_str.clone(),
                confirm_name: "Thesis.docx".into(),
                acknowledged: true,
            })
            .unwrap();
        assert_eq!(deleted["deleted"], true);
        assert!(deleted["freedBytes"].as_u64().unwrap() > 0);
        assert_eq!(deleted["stats"]["documentHistory"]["state"], "noHistory");
        assert_eq!(deleted["stats"]["documentHistory"]["canDelete"], false);
        assert!(!repo_dir.exists());
        assert_eq!(std::fs::read(&doc).unwrap(), doc_bytes_v2);
        assert!(other_repo_dir.join("HEAD").is_file());

        let status_after = ctx
            .status(&DocumentRequest {
                document: doc_str,
                branch: None,
                working_only: false,
                unsaved: false,
            })
            .unwrap();
        assert!(status_after["head"].is_null());
        assert_eq!(status_after["workingState"], "noCommit");

        let _ = std::fs::remove_dir_all(&root);
    }

    #[test]
    fn workspace_rename_preserves_standalone_odt_inside_projects() {
        let (root, ctx) = test_context("ws-odt");
        let storage = ctx.paths.repositories();
        let work = root.join("work");
        let project = work.join("project");
        let chapter = project.join("chapter");
        std::fs::create_dir_all(&chapter).unwrap();
        let original = chapter.join("draft.ODT");
        std::fs::write(&original, b"draft").unwrap();
        // Bind the file identity before renaming it through a project hierarchy.
        let repo = history::repository_for(&original, &storage);
        std::fs::create_dir_all(&repo).unwrap();
        let head = "ref: refs/heads/draft\n";
        std::fs::write(repo.join("HEAD"), head).unwrap();
        identity::bind(&Repo::open(repo, None, None).unwrap(), &original).unwrap();
        let rename = |path: &Path, name: &str, expected: &Path| {
            ctx.workspace_rename(&WorkspaceRenameRequest { path: path.to_owned(), new_name: name.into() }).unwrap();
            let moved = history::repository_for(expected, &storage);
            assert_eq!(std::fs::read_to_string(moved.join("HEAD")).unwrap(), head);
        };
        rename(&original, "first", &chapter.join("first.ODT"));
        Project::create(&project, &storage, None, None).unwrap();
        rename(&chapter.join("first.ODT"), "draft.odt", &chapter.join("draft.odt"));
        rename(&chapter, "part", &project.join("part/draft.odt"));
        rename(&project, "renamed", &work.join("renamed/part/draft.odt"));
        rename(&work, "archive", &root.join("archive/renamed/part/draft.odt"));
        let current = root.join("archive/renamed/part/draft.odt");
        let other = history::repository_for(&current.with_file_name("taken.odt"), &storage);
        std::fs::create_dir_all(&other).unwrap();
        std::fs::write(other.join("HEAD"), "other").unwrap();
        let result = ctx.workspace_rename(&WorkspaceRenameRequest { path: current.clone(), new_name: "taken.odt".into() }).unwrap();
        assert!(result["warning"].as_str().unwrap().contains("draft.odt"));
        assert_eq!(std::fs::read_to_string(other.join("HEAD")).unwrap(), "other");
        assert_eq!(std::fs::read_to_string(history::repository_for(&current, &storage).join("HEAD")).unwrap(), head);
        let _ = std::fs::remove_dir_all(&root);
    }

    #[test]
    fn workspace_file_ops_preserve_standalone_and_project_histories() {
        let (root, ctx) = test_context("ws-file-ops");
        let work = root.join("workspace");
        std::fs::create_dir_all(&work).unwrap();

        // 1. Create folder & blank .docx, validate .docx structure, and duplicate numbering.
        let folder_res = ctx
            .workspace_create_folder(&WorkspaceCreateRequest {
                folder: work.clone(),
                name: "论文材料".into(),
            })
            .unwrap();
        let sub_dir = PathBuf::from(folder_res["path"].as_str().unwrap());
        assert!(sub_dir.is_dir());

        let doc_res = ctx
            .workspace_create_doc(&WorkspaceCreateRequest {
                folder: sub_dir.clone(),
                name: "开题报告".into(),
            })
            .unwrap();
        let doc_path = PathBuf::from(doc_res["path"].as_str().unwrap());
        assert_eq!(doc_res["name"], "开题报告.docx");
        docx::validate_file(&doc_path).unwrap();

        let dup1 = ctx.workspace_duplicate(&WorkspacePathRequest { path: doc_path.clone() }).unwrap();
        let dup2 = ctx.workspace_duplicate(&WorkspacePathRequest { path: doc_path.clone() }).unwrap();
        assert_eq!(dup1["name"], "开题报告 - 副本.docx");
        assert_eq!(dup2["name"], "开题报告 - 副本 (2).docx");

        // Reject invalid / reserved names and collisions.
        assert!(ctx
            .workspace_create_folder(&WorkspaceCreateRequest { folder: work.clone(), name: "CON".into() })
            .is_err());
        assert!(ctx
            .workspace_create_doc(&WorkspaceCreateRequest { folder: sub_dir.clone(), name: "开题报告".into() })
            .is_err());

        // 2. Standalone document commit -> rename file -> rename enclosing folder -> history stays intact!
        let c1 = ctx
            .commit(&CommitRequest {
                document: doc_path.to_string_lossy().into_owned(),
                message: "独立初稿".into(),
                author: "Tester".into(),
                expected_head: None,
                expected_branch: None,
            })
            .unwrap();
        let head1 = c1["commit"].as_str().unwrap().to_string();

        let ren_file = ctx
            .workspace_rename(&WorkspaceRenameRequest {
                path: doc_path.clone(),
                new_name: "中期报告".into(),
            })
            .unwrap();
        let renamed_doc = PathBuf::from(ren_file["path"].as_str().unwrap());
        assert_eq!(ren_file["name"], "中期报告.docx");
        assert!(!doc_path.exists());
        let st_after_file_ren = ctx
            .status(&DocumentRequest {
                document: renamed_doc.to_string_lossy().into_owned(),
                branch: None,
                working_only: false,
                unsaved: false,
            })
            .unwrap();
        assert_eq!(st_after_file_ren["head"], json!(head1));

        let ren_dir = ctx
            .workspace_rename(&WorkspaceRenameRequest {
                path: sub_dir.clone(),
                new_name: "归档材料".into(),
            })
            .unwrap();
        let renamed_dir = PathBuf::from(ren_dir["path"].as_str().unwrap());
        let doc_in_renamed_dir = renamed_dir.join("中期报告.docx");
        let st_after_dir_ren = ctx
            .status(&DocumentRequest {
                document: doc_in_renamed_dir.to_string_lossy().into_owned(),
                branch: None,
                working_only: false,
                unsaved: false,
            })
            .unwrap();
        assert_eq!(st_after_dir_ren["head"], json!(head1));

        // 3. Inside a `.wordgit` project: rename dirty file & rename subfolder -> history stays linked!
        let proj_dir = work.join("课题项目");
        let proj_ch = proj_dir.join("章节");
        std::fs::create_dir_all(&proj_ch).unwrap();
        let proj_doc = proj_ch.join("第一章.docx");
        std::fs::write(&proj_doc, make_test_docx("<w:p><w:r><w:t>第一章初稿</w:t></w:r></w:p>")).unwrap();
        ctx.project_create(&ProjectRequest {
            document: None,
            folder: Some(proj_dir.to_string_lossy().into_owned()),
            files: None,
            operation: None,
        })
        .unwrap();
        let pc1 = ctx
            .commit(&CommitRequest {
                document: proj_doc.to_string_lossy().into_owned(),
                message: "项目第一章初稿".into(),
                author: "Tester".into(),
                expected_head: None,
                expected_branch: None,
            })
            .unwrap();
        let phead = pc1["commit"].as_str().unwrap().to_string();
        // Make working copy dirty before renaming so checksum matching alone could not recognise it.
        std::fs::write(&proj_doc, make_test_docx("<w:p><w:r><w:t>第一章未提交修改后直接重命名</w:t></w:r></w:p>")).unwrap();
        let pren1 = ctx
            .workspace_rename(&WorkspaceRenameRequest {
                path: proj_doc,
                new_name: "第01章_绪论.docx".into(),
            })
            .unwrap();
        let pdoc2 = PathBuf::from(pren1["path"].as_str().unwrap());
        assert!(pdoc2.is_file());
        let pren_dir = ctx
            .workspace_rename(&WorkspaceRenameRequest {
                path: proj_ch,
                new_name: "正文分章".into(),
            })
            .unwrap();
        let pdoc3 = PathBuf::from(pren_dir["path"].as_str().unwrap()).join("第01章_绪论.docx");
        let pst = ctx
            .status(&DocumentRequest {
                document: pdoc3.to_string_lossy().into_owned(),
                branch: None,
                working_only: false,
                unsaved: false,
            })
            .unwrap();
        assert_eq!(pst["head"], json!(phead));
        assert_eq!(pst["workingState"], "changed");

        // 4. Trash moves duplicate file & folder to OS Recycle Bin / Trash while refusing protected paths.
        let trash_target = renamed_dir.join("开题报告 - 副本 (2).docx");
        assert!(trash_target.is_file());
        ctx.workspace_trash(&WorkspacePathRequest { path: trash_target.clone() }).unwrap();
        assert!(!trash_target.exists());
        let trash_dir_res = ctx
            .workspace_create_folder(&WorkspaceCreateRequest {
                folder: work.clone(),
                name: "待删空目录".into(),
            })
            .unwrap();
        let trash_dir = PathBuf::from(trash_dir_res["path"].as_str().unwrap());
        assert!(trash_dir.is_dir());
        ctx.workspace_trash(&WorkspacePathRequest { path: trash_dir.clone() }).unwrap();
        assert!(!trash_dir.exists());
        assert!(ctx.workspace_trash(&WorkspacePathRequest { path: proj_dir.join(".wordgit") }).is_err());
        assert!(ctx.workspace_trash(&WorkspacePathRequest { path: root.clone() }).is_err());

        let _ = std::fs::remove_dir_all(&root);
    }

    #[test]
    fn cross_device_copy_and_remove_handles_files_and_nested_directories() {
        let root = std::env::temp_dir().join(format!("wg-xdev-trash-{}", wordgit_core::random_hex(4)));
        let src_root = root.join("src");
        let dst_root = root.join("trash");
        std::fs::create_dir_all(&src_root).unwrap();
        std::fs::create_dir_all(&dst_root).unwrap();

        // 1. Single file fallback move
        let file_src = src_root.join("独立稿件.docx");
        let file_dst = dst_root.join("独立稿件.docx");
        let payload = make_test_docx("<w:p><w:r><w:t>跨挂载点回收站测试</w:t></w:r></w:p>");
        std::fs::write(&file_src, &payload).unwrap();
        copy_and_remove_entry(&file_src, &file_dst).unwrap();
        assert!(!file_src.exists());
        assert_eq!(std::fs::read(&file_dst).unwrap(), payload);

        // 2. Nested directory fallback move
        let dir_src = src_root.join("归档目录");
        let nested_src = dir_src.join("子文件夹");
        std::fs::create_dir_all(&nested_src).unwrap();
        std::fs::write(dir_src.join("说明.txt"), b"readme").unwrap();
        std::fs::write(nested_src.join("子文档.docx"), &payload).unwrap();
        let dir_dst = dst_root.join("归档目录");
        copy_and_remove_entry(&dir_src, &dir_dst).unwrap();
        assert!(!dir_src.exists());
        assert_eq!(std::fs::read(dir_dst.join("说明.txt")).unwrap(), b"readme");
        assert_eq!(std::fs::read(dir_dst.join("子文件夹").join("子文档.docx")).unwrap(), payload);

        let _ = std::fs::remove_dir_all(&root);
    }

    #[test]
    fn formats_linux_trashinfo_deletion_date_from_compact_utc() {
        assert_eq!(format_trashinfo_iso("20261220013045"), "2026-12-20T01:30:45");
        assert_eq!(format_trashinfo_iso("bad"), "1970-01-01T00:00:00");
        assert_eq!(format_trashinfo_iso("202612200130451"), "1970-01-01T00:00:00");
    }
}
