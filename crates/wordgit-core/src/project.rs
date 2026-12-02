//! Project folders: several documents sharing one repository and one remote.
//!
//! A folder becomes a project through a marker file named `.wordgit`. Every `.docx` below it, at
//! any depth, belongs to the project. All of them share `<storage>/project-<id>.git`, where each
//! document keeps its own branches and current branch under its file id (see
//! [`crate::history`]), so the documents' histories stay independent while unchanged content
//! (pictures, styles) is stored once and one fetch or push covers the whole project.
//!
//! `wordgit-project.json` inside the repository records, for this computer, the folder and the
//! path of every registered document. A document's id never changes: a document moved inside
//! the project is recognised by its content, and a moved project folder by its marker.

use crate::fsutil::{self, FileLock};
use crate::history::{self, upper_invariant, CommitHook, FileScope, Repo};
use crate::remote::{self, RemoteState, REMOTE_PREFIX};
use crate::{Error, Result};
use serde::{Deserialize, Serialize};
use std::collections::BTreeMap;
use std::path::{Path, PathBuf};
use std::sync::atomic::AtomicBool;

pub const MARKER: &str = ".wordgit";
pub const REPOSITORY_PREFIX: &str = "project-";
const MARKER_FORMAT: &str = "WORDGIT-PROJECT 1";
const STATE_FILE: &str = "wordgit-project.json";
/// Standalone histories imported into a project are kept here instead of being deleted.
const RETIRED_FOLDER: &str = "retired";
/// Limits for listing a project folder's documents.
const SCAN_DEPTH: usize = 12;
const SCAN_LIMIT: usize = 2000;

#[derive(Clone, Debug, Default, Serialize, Deserialize)]
struct State {
    root: PathBuf,
    files: Vec<FileScope>,
}

#[derive(Clone)]
pub struct Project {
    root: PathBuf,
    id: String,
    storage: PathBuf,
    executable: Option<PathBuf>,
    hook: Option<CommitHook>,
}

/// Where a document stands in its project.
#[derive(Clone, Debug)]
pub struct Resolved {
    pub file: FileScope,
    /// False until the document's first commit: the id is only a proposal.
    pub registered: bool,
    /// Something the user should know (an imported history, a recognised move).
    pub notice: Option<String>,
}

#[derive(Clone, Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ProjectFileView {
    pub id: String,
    pub path: String,
    pub exists: bool,
    pub branch: String,
    pub head: Option<String>,
    /// `clean`, `changed`, `missing` or `noCommit`.
    pub working_state: String,
    pub remote: RemoteState,
}

/// A document a collaborator added that this computer does not have yet.
#[derive(Clone, Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct IncomingFile {
    pub id: String,
    pub path: String,
    pub branch: String,
    pub tip: String,
    /// A different file already occupies the path.
    pub blocked: bool,
}

#[derive(Clone, Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ProjectView {
    pub root: PathBuf,
    pub id: String,
    pub url: Option<String>,
    pub files: Vec<ProjectFileView>,
    pub incoming: Vec<IncomingFile>,
    /// `.docx` files in the folder that have no history yet.
    pub untracked: Vec<String>,
}

#[derive(Clone, Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct ClonedDocuments {
    /// Folder of the cloned project, or `None` when the remote held a standalone document.
    pub project: Option<PathBuf>,
    pub documents: Vec<PathBuf>,
    pub notices: Vec<String>,
}

/// Lightweight project metadata attached to `workspace/list` responses.
#[derive(Clone, Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct WorkspaceProjectInfo {
    pub root: PathBuf,
    pub id: String,
    pub url: Option<String>,
    pub missing_count: usize,
}

/// Lightweight per-file git status attached to `.docx` rows in `workspace/list`.
#[derive(Clone, Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct WorkspaceFileStatus {
    /// `clean`, `changed`, `noCommit`, or `untracked`.
    pub git_state: String,
    pub ahead: usize,
    pub behind: usize,
}

fn read_marker(path: &Path) -> Result<String> {
    let text = std::fs::read_to_string(path)?;
    let lines: Vec<&str> = text.lines().map(str::trim).collect();
    match lines.as_slice() {
        [format, id, ..] if *format == MARKER_FORMAT && id.len() == 16 && id.bytes().all(|b| b.is_ascii_hexdigit()) => {
            Ok(id.to_ascii_lowercase())
        }
        _ => Err(Error::data(format!("项目标记文件已损坏：{}", path.display()))),
    }
}

fn write_marker(folder: &Path, id: &str) -> Result<()> {
    use std::io::Write;
    let path = folder.join(MARKER);
    let mut file = std::fs::OpenOptions::new().write(true).create_new(true).open(&path)?;
    file.write_all(format!("{MARKER_FORMAT}\n{id}\n").as_bytes())?;
    file.sync_all()?;
    fsutil::sync_parent(&path);
    Ok(())
}

/// Path comparison key: case-insensitive where the file system is.
fn path_key(path: &str) -> String {
    if cfg!(any(windows, target_os = "macos")) {
        upper_invariant(path)
    } else {
        path.to_string()
    }
}

fn find_path<'a>(files: &'a [FileScope], path: &str) -> Option<&'a FileScope> {
    let key = path_key(path);
    files.iter().find(|file| path_key(&file.path) == key)
}

/// A document file the project lists (not an Office lock file or a WordGit temporary file).
fn is_document_name(name: &str) -> bool {
    name.to_ascii_lowercase().ends_with(".docx") && !name.starts_with("~$") && !name.starts_with('.')
}

impl Project {
    /// The project containing `document`: the nearest folder above it with a marker.
    pub fn find(document: &Path, storage: &Path, executable: Option<&Path>, hook: Option<CommitHook>) -> Result<Option<Project>> {
        let document = fsutil::full_path(document);
        let mut folder = document.parent();
        while let Some(current) = folder {
            let marker = current.join(MARKER);
            if marker.is_file() {
                let project = Project {
                    root: current.to_path_buf(),
                    id: read_marker(&marker)?,
                    storage: storage.to_path_buf(),
                    executable: executable.map(Path::to_path_buf),
                    hook,
                };
                project.check_location()?;
                return Ok(Some(project));
            }
            folder = current.parent();
        }
        Ok(None)
    }

    /// Makes `folder` a project. Documents in it that already have standalone histories bring
    /// them along the first time they are opened (or right away, see [`Project::adopt_all`]).
    pub fn create(folder: &Path, storage: &Path, executable: Option<&Path>, hook: Option<CommitHook>) -> Result<Project> {
        let folder = fsutil::full_path(folder);
        if !folder.is_dir() {
            return Err(Error::invalid("请选择一个已经存在的文件夹。"));
        }
        if folder.parent().is_none() || fsutil::same_path(&folder, &crate::paths::home_dir()) {
            return Err(Error::invalid("请选择存放稿件的具体文件夹，不能把整个磁盘或用户主目录设为项目。"));
        }
        if let Some(existing) = Project::find(&folder.join("新文档.docx"), storage, executable, None)? {
            return Err(Error::invalid(format!("该文件夹已属于项目「{}」。", existing.root.display())));
        }
        let project = Project {
            root: folder.clone(),
            id: crate::random_hex(8),
            storage: storage.to_path_buf(),
            executable: executable.map(Path::to_path_buf),
            hook,
        };
        let repo = project.repo()?;
        repo.ensure_repository()?;
        project.write_state(&State { root: folder.clone(), files: Vec::new() })?;
        write_marker(&folder, &project.id)?;
        Ok(project)
    }

    pub fn root(&self) -> &Path {
        &self.root
    }

    pub fn id(&self) -> &str {
        &self.id
    }

    fn repository(&self) -> PathBuf {
        self.storage.join(format!("{REPOSITORY_PREFIX}{}.git", self.id))
    }

    /// The project repository itself (remote settings, fetching, pushing several documents).
    pub fn repo(&self) -> Result<Repo> {
        Repo::open(self.repository(), self.executable.as_deref(), self.hook.clone())
    }

    /// One document of the project.
    pub fn file_repo(&self, file: FileScope) -> Result<Repo> {
        self.repo()?.with_file(file)
    }

    fn state_path(&self) -> PathBuf {
        self.repository().join(STATE_FILE)
    }

    fn read_state(&self) -> Result<Option<State>> {
        match std::fs::read(self.state_path()) {
            Ok(bytes) => serde_json::from_slice(&bytes)
                .map(Some)
                .map_err(|_| Error::data(format!("项目记录已损坏：{}", self.state_path().display()))),
            Err(error) if error.kind() == std::io::ErrorKind::NotFound => Ok(None),
            Err(error) => Err(error.into()),
        }
    }

    fn state(&self) -> Result<State> {
        Ok(self.read_state()?.unwrap_or_else(|| State { root: self.root.clone(), files: Vec::new() }))
    }

    fn write_state(&self, state: &State) -> Result<()> {
        std::fs::create_dir_all(self.repository())?;
        let bytes = serde_json::to_vec_pretty(state).map_err(|e| Error::data(e.to_string()))?;
        fsutil::write_durable(&self.state_path(), &bytes)
    }

    /// Follows a moved or renamed project folder, and refuses a copy of a project that is still
    /// in use: two folders must not share one history.
    fn check_location(&self) -> Result<()> {
        let Some(state) = self.read_state()? else { return Ok(()) };
        if fsutil::same_path(&state.root, &self.root) {
            return Ok(());
        }
        self.reject_copy(&state.root)?;
        // Updating the recorded root needs the project lock so it cannot overwrite concurrent
        // registrations or move adoptions. If busy, the next unlocked access updates it.
        let repo = self.repo()?;
        if let Some(_lock) = repo.try_lock()? {
            let Some(mut fresh) = self.read_state()? else { return Ok(()) };
            if !fsutil::same_path(&fresh.root, &self.root) {
                self.reject_copy(&fresh.root)?;
                fresh.root = self.root.clone();
                self.write_state(&fresh)?;
            }
        }
        Ok(())
    }

    fn reject_copy(&self, recorded_root: &Path) -> Result<()> {
        let original = recorded_root.join(MARKER);
        if original.is_file() && read_marker(&original).ok().as_deref() == Some(self.id.as_str()) {
            return Err(Error::invalid(format!(
                "「{}」是项目文件夹「{}」的副本，两者不能共用同一份历史。若要把副本作为新项目，请删除其中的 {MARKER} 文件后重新设为项目。",
                self.root.display(),
                recorded_root.display()
            )));
        }
        Ok(())
    }

    /// `document`'s path inside the project, `/`-separated.
    pub fn relative_path(&self, document: &Path) -> Result<String> {
        let document = fsutil::full_path(document);
        let rest = document.strip_prefix(&self.root).map_err(|_| Error::invalid("文档不在项目文件夹内。"))?;
        let path: Vec<String> = rest.components().map(|c| c.as_os_str().to_string_lossy().into_owned()).collect();
        let path = path.join("/");
        history::validate_project_path(&path).map_err(|_| {
            Error::invalid(format!("项目中的文档路径「{path}」不能用于版本历史。请改用不含特殊字符、不以空格或句点结尾的文件夹和文件名。"))
        })?;
        Ok(path)
    }

    fn absolute(&self, path: &str) -> PathBuf {
        path.split('/').fold(self.root.clone(), |folder, part| folder.join(part))
    }

    /// The document's file id. A document the project does not know yet is recognised as a
    /// moved one (same content as a registered document that is gone) or brings its standalone
    /// history along; otherwise it gets a proposed id that is registered with its first commit.
    pub fn resolve(&self, document: &Path) -> Result<Resolved> {
        let path = self.relative_path(document)?;
        if let Some(file) = find_path(&self.state()?.files, &path) {
            return Ok(Resolved { file: file.clone(), registered: true, notice: None });
        }
        let repo = self.repo()?;
        // Changing the project needs its lock. When another operation holds it, the document
        // shows as new for now and is recognised on the next refresh.
        if let Some(lock) = repo.try_lock()? {
            let mut state = self.state()?;
            if let Some(file) = find_path(&state.files, &path) {
                return Ok(Resolved { file: file.clone(), registered: true, notice: None });
            }
            if let Some((file, notice)) = self.adopt_moved(&mut state, &path, document)? {
                return Ok(Resolved { file, registered: true, notice: Some(notice) });
            }
            if let Some((file, notice)) = self.import_standalone(&mut state, &path, document, &lock)? {
                return Ok(Resolved { file, registered: true, notice: Some(notice) });
            }
        }
        Ok(Resolved { file: FileScope { id: history::new_file_id(&path), path }, registered: false, notice: None })
    }

    /// Registers `document` (before its first commit). The caller holds the project lock.
    pub fn register(&self, document: &Path, _lock: &FileLock) -> Result<FileScope> {
        let path = self.relative_path(document)?;
        let mut state = self.state()?;
        if let Some(file) = find_path(&state.files, &path) {
            return Ok(file.clone());
        }
        let file = FileScope { id: self.unused_id(&state, &path)?, path };
        state.files.push(file.clone());
        self.write_state(&state)?;
        Ok(file)
    }

    /// A new id no registered document and no fetched branch uses yet.
    fn unused_id(&self, state: &State, path: &str) -> Result<String> {
        let repo = self.repo()?;
        let taken: Vec<String> = repo.tracking_tips()?.into_keys().collect();
        for _ in 0..64 {
            let id = history::new_file_id(path);
            let used = state.files.iter().any(|f| f.id.eq_ignore_ascii_case(&id))
                || taken.iter().any(|r| r[REMOTE_PREFIX.len()..].to_lowercase().starts_with(&format!("{}/", id.to_lowercase())))
                || (repo.exists() && !repo.clone().with_file(FileScope { id: id.clone(), path: path.to_string() })?.branches(None)?.is_empty());
            if !used {
                return Ok(id);
            }
        }
        Err(Error::invalid("无法为新文档分配标识，请重试。"))
    }

    fn adopt_moved(&self, state: &mut State, path: &str, document: &Path) -> Result<Option<(FileScope, String)>> {
        let missing: Vec<usize> = (0..state.files.len()).filter(|&i| !self.absolute(&state.files[i].path).exists()).collect();
        if missing.is_empty() {
            return Ok(None);
        }
        let checksum = fsutil::file_checksum(document)?;
        for index in missing {
            let repo = self.file_repo(state.files[index].clone())?;
            let Some(head) = repo.head()? else { continue };
            if repo.snapshot_checksum(&head)? == checksum {
                let old = std::mem::replace(&mut state.files[index].path, path.to_string());
                self.write_state(state)?;
                let notice = format!("「{path}」与项目中已不存在的「{old}」内容相同，已识别为移动后的同一份稿件并沿用其版本历史。");
                return Ok(Some((state.files[index].clone(), notice)));
            }
        }
        Ok(None)
    }

    /// Moves a document's standalone history into the project (same commits, same branch
    /// names). The standalone repository is kept under `retired/`.
    fn import_standalone(&self, state: &mut State, path: &str, document: &Path, _lock: &FileLock) -> Result<Option<(FileScope, String)>> {
        let legacy = Repo::for_document(document, &self.storage, self.executable.as_deref(), None)?;
        if !legacy.exists() || legacy.branches(None)?.is_empty() {
            return Ok(None);
        }
        if crate::journal::path_for(&legacy).exists() {
            return Err(Error::invalid("这份文档上次的切换或恢复尚未完成恢复。请重启 WordGit 服务（或重新打开编辑器）后再试。"));
        }
        let project_repo = self.repo()?;
        project_repo.ensure_repository()?;
        let id = self.unused_id(state, path)?;
        let file = FileScope { id: id.clone(), path: path.to_string() };
        let scoped = project_repo.clone().with_file(file.clone())?;
        let legacy_url = legacy.remote_url()?;
        {
            let _legacy_lock = legacy.lock()?;
            let stamp = format!("{}-import", crate::paths::compact_utc(crate::paths::now_seconds()));
            let source = legacy.path().to_string_lossy().into_owned();
            let specs = [
                format!("+refs/heads/*:refs/heads/{id}/*"),
                format!("+{}*:{FILES}{id}/reviews/*", history::REVIEW_ARCHIVE_PREFIX, FILES = history::FILES_PREFIX),
                format!("+{REMOTE_PREFIX}*:{}{stamp}/{id}/*", remote::BACKUP_ROOT),
                format!("+{root}*:{root}{stamp}/{id}/backup/*", root = remote::BACKUP_ROOT),
            ];
            let mut args = vec!["-c", "protocol.file.allow=always", "fetch", "--no-tags", "--no-write-fetch-head", "--quiet", source.as_str()];
            args.extend(specs.iter().map(String::as_str));
            project_repo.run(None, None, &args)?;
            for branch in legacy.branches(None)? {
                if legacy.branch_tip(&branch)? != scoped.branch_tip(&branch)? {
                    return Err(Error::data("导入原有历史时分支校验失败，原历史保持不变。"));
                }
            }
            scoped.ensure_file_head(&legacy.active_branch()?)?;
        }
        state.files.push(file.clone());
        self.write_state(state)?;
        let retired = self.storage.join(RETIRED_FOLDER);
        let name = legacy.path().file_stem().map(|s| s.to_string_lossy().into_owned()).unwrap_or_default();
        let target = retired.join(format!("{name}-{}.git", crate::paths::compact_utc(crate::paths::now_seconds())));
        let _ = std::fs::create_dir_all(&retired).and_then(|_| std::fs::rename(legacy.path(), &target));
        let mut notice = format!("已将「{path}」原有的版本历史并入项目，提交和分支保持不变。");
        if let Some(url) = legacy_url {
            notice.push_str(&format!("\n它原来关联的远程仓库（{url}）未带入项目；如需协作，请为项目关联仓库。"));
        }
        Ok(Some((file, notice)))
    }

    /// Imports the standalone histories of every document in the folder. The caller holds the
    /// project lock.
    pub fn adopt_all(&self, lock: &FileLock) -> Result<Vec<String>> {
        let mut notices = Vec::new();
        for path in self.documents_on_disk() {
            let mut state = self.state()?;
            if find_path(&state.files, &path).is_some() {
                continue;
            }
            let document = self.absolute(&path);
            match self.import_standalone(&mut state, &path, &document, lock) {
                Ok(Some((_, notice))) => notices.push(notice),
                Ok(None) => {}
                Err(error) => notices.push(format!("「{path}」的原有历史未能导入：{error}")),
            }
        }
        Ok(notices)
    }

    /// `.docx` files in the folder, as project paths (hidden folders skipped).
    fn documents_on_disk(&self) -> Vec<String> {
        let mut found = Vec::new();
        let mut pending = vec![(self.root.clone(), 0usize)];
        while let Some((folder, depth)) = pending.pop() {
            let Ok(entries) = std::fs::read_dir(&folder) else { continue };
            let mut entries: Vec<_> = entries.flatten().collect();
            entries.sort_by_key(|e| e.file_name());
            for entry in entries {
                if found.len() >= SCAN_LIMIT {
                    return found;
                }
                let name = entry.file_name().to_string_lossy().into_owned();
                let Ok(kind) = entry.file_type() else { continue };
                if kind.is_dir() {
                    if depth < SCAN_DEPTH && !name.starts_with('.') && !entry.path().join(MARKER).exists() {
                        pending.push((entry.path(), depth + 1));
                    }
                } else if kind.is_file() && is_document_name(&name) {
                    if let Ok(path) = self.relative_path(&entry.path()) {
                        found.push(path);
                    }
                }
            }
        }
        found.sort();
        found
    }

    /// Every registered document with its branch, working state and remote state, plus
    /// documents collaborators added and documents without history.
    pub fn overview(&self) -> Result<ProjectView> {
        let state = self.state()?;
        let repo = self.repo()?;
        let mut files = Vec::new();
        for file in &state.files {
            let scoped = self.file_repo(file.clone())?;
            let absolute = self.absolute(&file.path);
            let exists = absolute.is_file();
            let remote = scoped.sync_state()?;
            let head = remote.local_tip.clone();
            let working_state = match (&head, exists) {
                (_, false) => "missing",
                (None, true) => "noCommit",
                (Some(head), true) => {
                    if fsutil::file_checksum(&absolute)? == scoped.snapshot_checksum(head)? {
                        "clean"
                    } else {
                        "changed"
                    }
                }
            };
            files.push(ProjectFileView {
                id: file.id.clone(),
                path: file.path.clone(),
                exists,
                branch: remote.local_branch.clone(),
                head,
                working_state: working_state.into(),
                remote,
            });
        }
        let incoming = self.incoming(&repo, &state, None)?;
        let untracked = self.documents_on_disk().into_iter().filter(|path| find_path(&state.files, path).is_none()).collect();
        Ok(ProjectView { root: self.root.clone(), id: self.id.clone(), url: repo.remote_url()?, files, incoming, untracked })
    }

    /// Documents on the remote that are not registered here.
    fn incoming(&self, repo: &Repo, state: &State, preferred: Option<&str>) -> Result<Vec<IncomingFile>> {
        let mut result = Vec::new();
        let mut paths: Vec<String> = state.files.iter().map(|f| f.path.clone()).collect();
        for (id, branches) in remote_documents(repo)? {
            if state.files.iter().any(|f| f.id == id) {
                continue;
            }
            let (branch, tip) = default_branch(&branches, preferred);
            let mut path = repo.recorded_path(&tip)?.unwrap_or_else(|| fallback_path(&id));
            if paths.iter().any(|p| path_key(p) == path_key(&path)) {
                path = disambiguate(&path, &id);
            }
            paths.push(path.clone());
            let blocked = self.absolute(&path).exists();
            result.push(IncomingFile { id, path, branch, tip, blocked });
        }
        Ok(result)
    }

    /// Restores documents collaborators added (all of them, or those in `ids`) into the folder
    /// and registers them. Documents whose path is taken by another file are skipped.
    pub fn receive(&self, ids: Option<&[String]>, lock: &FileLock) -> Result<(Vec<PathBuf>, Vec<String>)> {
        let repo = self.repo()?;
        let mut state = self.state()?;
        let mut restored = Vec::new();
        let mut notices = Vec::new();
        for incoming in self.incoming(&repo, &state, None)? {
            if ids.is_some_and(|ids| !ids.contains(&incoming.id)) {
                continue;
            }
            if incoming.blocked {
                notices.push(format!("「{}」已存在同名文件，未覆盖。请移走该文件后再获取这份稿件。", incoming.path));
                continue;
            }
            let file = FileScope { id: incoming.id.clone(), path: incoming.path.clone() };
            let document = self.absolute(&incoming.path);
            self.restore(&repo, &file, &incoming.branch, &incoming.tip, &document, lock)?;
            state.files.push(file);
            self.write_state(&state)?;
            restored.push(document);
        }
        Ok((restored, notices))
    }

    /// Creates the document's local branch at the remote tip, then writes the document.
    fn restore(&self, repo: &Repo, file: &FileScope, branch: &str, tip: &str, document: &Path, _lock: &FileLock) -> Result<()> {
        let folder = document.parent().ok_or_else(|| Error::invalid("无效的文档路径。"))?;
        std::fs::create_dir_all(folder)?;
        let staged = remote::stage_document(repo, tip, folder)?;
        let result = (|| -> Result<()> {
            let scoped = repo.clone().with_file(file.clone())?;
            if scoped.branch_tip(branch)?.is_none() {
                let reference = scoped.local_ref(branch)?;
                scoped.ref_transaction(None, &[format!("create {reference} {tip}")])?;
            }
            scoped.ensure_file_head(branch)?;
            if document.exists() {
                return Err(Error::invalid(format!("「{}」已存在，未覆盖。", document.display())));
            }
            std::fs::rename(&staged, document)?;
            fsutil::sync_parent(document);
            remote::mark_from_internet(document);
            Ok(())
        })();
        fsutil::try_remove(&staged);
        result
    }

    /// Pushes the current branch of every document that has new commits, in one transfer.
    /// Returns the pushed paths and the documents that need a pull first.
    pub fn push_all(&self, allow_local: bool, cancel: &AtomicBool) -> Result<(Vec<String>, Vec<String>)> {
        let repo = self.repo()?;
        if repo.remote_url()?.is_none() {
            return Err(Error::invalid("请先为项目关联远程仓库。"));
        }
        let mut refspecs = Vec::new();
        let mut pushed = Vec::new();
        let mut blocked = Vec::new();
        for file in self.state()?.files {
            let scoped = self.file_repo(file.clone())?;
            let state = scoped.sync_state()?;
            if state.local_tip.is_none() || state.local_tip == state.remote_tip {
                continue;
            }
            if state.behind > 0 || state.unrelated {
                blocked.push(file.path.clone());
                continue;
            }
            refspecs.push(format!("{}:{}", scoped.local_ref(&state.local_branch)?, scoped.local_ref(&state.remote_branch)?));
            pushed.push(file.path.clone());
        }
        repo.push_refspecs(&refspecs, allow_local, cancel)?;
        Ok((pushed, blocked))
    }

    /// Lightweight project summary and per-file git status for `.docx` files directly inside one folder.
    /// Caps per-file inspection so huge directories stay responsive.
    pub fn workspace_folder_status(
        &self,
        documents: &[PathBuf],
    ) -> Result<(WorkspaceProjectInfo, BTreeMap<PathBuf, WorkspaceFileStatus>)> {
        let state = self.state()?;
        let repo = self.repo()?;
        let missing_count = state.files.iter().filter(|f| !self.absolute(&f.path).is_file()).count();
        let info = WorkspaceProjectInfo {
            root: self.root.clone(),
            id: self.id.clone(),
            url: repo.remote_url()?,
            missing_count,
        };
        let mut statuses = BTreeMap::new();
        const STATUS_CAP: usize = 80;
        for document in documents.iter().take(STATUS_CAP) {
            let Ok(relative) = self.relative_path(document) else { continue };
            let Some(file) = find_path(&state.files, &relative) else {
                statuses.insert(
                    document.clone(),
                    WorkspaceFileStatus { git_state: "untracked".into(), ahead: 0, behind: 0 },
                );
                continue;
            };
            let Ok(scoped) = self.file_repo(file.clone()) else { continue };
            let Ok(sync) = scoped.sync_state() else { continue };
            let git_state = match &sync.local_tip {
                None => "noCommit",
                Some(head) => match (fsutil::file_checksum(document), scoped.snapshot_checksum(head)) {
                    (Ok(actual), Ok(expected)) if actual == expected => "clean",
                    (Ok(_), Ok(_)) => "changed",
                    _ => continue,
                },
            };
            statuses.insert(
                document.clone(),
                WorkspaceFileStatus { git_state: git_state.into(), ahead: sync.ahead, behind: sync.behind },
            );
        }
        Ok((info, statuses))
    }

    /// Reassociates a missing registered document (`id`) with an existing untracked `.docx`
    /// (`target`) in this project so its branch and commit history continue after rename + edit.
    /// The caller holds the project lock.
    pub fn relink(&self, id: &str, target: &Path, _lock: &FileLock) -> Result<(FileScope, String)> {
        let target = fsutil::full_path(target);
        if !target.is_file() {
            return Err(Error::invalid("找不到要关联的新稿件文件。"));
        }
        let name = target.file_name().map(|n| n.to_string_lossy().into_owned()).unwrap_or_default();
        if !is_document_name(&name) {
            return Err(Error::invalid("只能将历史记录关联到项目内的 .docx 稿件。"));
        }
        let new_path = self.relative_path(&target)?;
        let mut ancestor = target.parent();
        while let Some(current) = ancestor {
            if fsutil::same_path(current, &self.root) {
                break;
            }
            if current.join(MARKER).is_file() {
                return Err(Error::invalid("所选稿件位于子项目中，不能关联到当前项目的历史。"));
            }
            ancestor = current.parent();
        }
        let mut state = self.state()?;
        let Some(index) = state.files.iter().position(|file| file.id == id) else {
            return Err(Error::invalid("找不到要接续历史的旧稿件记录。"));
        };
        if self.absolute(&state.files[index].path).exists() {
            return Err(Error::invalid(format!(
                "原稿件「{}」仍在原位置，无需重新关联。",
                state.files[index].path
            )));
        }
        if find_path(&state.files, &new_path).is_some() {
            return Err(Error::invalid(format!("「{new_path}」已有自己的版本历史，不能直接覆盖关联。")));
        }
        let legacy = Repo::for_document(&target, &self.storage, self.executable.as_deref(), None)?;
        if legacy.exists() && !legacy.branches(None)?.is_empty() {
            return Err(Error::invalid(format!(
                "「{new_path}」已有独立的单稿件版本历史，无法直接覆盖。请先确认是否需要保留其原历史。"
            )));
        }
        let old_path = std::mem::replace(&mut state.files[index].path, new_path.clone());
        self.write_state(&state)?;
        let notice = format!(
            "已将「{new_path}」关联到原稿件「{old_path}」的版本历史。打开该稿件即可查看原有提交，并可继续提交本次修改。"
        );
        Ok((state.files[index].clone(), notice))
    }
}

/// Remote-tracking branches grouped by document id (`refs/remotes/origin/<id>/<branch>`).
fn remote_documents(repo: &Repo) -> Result<BTreeMap<String, Vec<(String, String)>>> {
    let mut documents: BTreeMap<String, Vec<(String, String)>> = BTreeMap::new();
    for (reference, tip) in repo.tracking_tips()? {
        let Some((id, branch)) = reference[REMOTE_PREFIX.len()..].split_once('/') else { continue };
        if history::validate_file_id(id).is_ok() && history::branch_ref(branch).is_ok() {
            documents.entry(id.to_string()).or_default().push((branch.to_string(), tip));
        }
    }
    Ok(documents)
}

fn default_branch(branches: &[(String, String)], preferred: Option<&str>) -> (String, String) {
    for wanted in [preferred.unwrap_or("main"), "main", "master"] {
        if let Some(found) = branches.iter().find(|(name, _)| name == wanted) {
            return found.clone();
        }
    }
    branches[0].clone()
}

/// Where a document without a recorded path goes: its id's name part at the project root.
fn fallback_path(id: &str) -> String {
    let name = id.rsplit_once('-').map(|(name, _)| name).unwrap_or(id);
    format!("{name}.docx")
}

fn disambiguate(path: &str, id: &str) -> String {
    let stem = &path[..path.len() - ".docx".len()];
    let suffix = id.rsplit_once('-').map(|(_, s)| s).unwrap_or(id);
    format!("{stem} ({suffix}).docx")
}

/// Downloads `url` into `folder`. A project remote becomes a project folder with every
/// document at its recorded path (each on `branch` when it has one, otherwise `main`); a
/// standalone document's remote becomes `<folder>/<repository name>.docx`.
pub fn clone_into_folder(
    url: &str,
    branch: &str,
    folder: &Path,
    storage: &Path,
    executable: Option<&Path>,
    allow_local: bool,
    cancel: &AtomicBool,
) -> Result<ClonedDocuments> {
    remote::normalize_remote_url(url, allow_local)?;
    let folder = fsutil::full_path(folder);
    if folder.exists() && !folder.is_dir() {
        return Err(Error::invalid("请选择一个文件夹作为克隆位置。"));
    }
    if let Some(existing) = Project::find(&folder.join("新文档.docx"), storage, executable, None)? {
        return Err(Error::invalid(format!("目标文件夹已属于项目「{}」，请选择项目之外的文件夹。", existing.root.display())));
    }
    let created = !folder.exists();
    std::fs::create_dir_all(&folder)?;
    let result = (|| -> Result<ClonedDocuments> {
        let download = remote::download(url, branch, storage, executable, allow_local, cancel)?;
        let documents = remote_documents(&download.repo)?;
        if documents.is_empty() {
            let name = repository_name(url);
            let document = folder.join(format!("{name}.docx"));
            let destination = remote::check_clone_target(&document, storage, executable)?;
            remote::finish_document_clone(&download, branch, &document, &destination)?;
            return Ok(ClonedDocuments { project: None, documents: vec![document], notices: Vec::new() });
        }
        clone_project(&download, &documents, branch, &folder, storage, executable)
    })();
    if result.is_err() && created {
        let _ = std::fs::remove_dir(&folder);
    }
    result
}

fn clone_project(
    download: &remote::Download,
    documents: &BTreeMap<String, Vec<(String, String)>>,
    branch: &str,
    folder: &Path,
    storage: &Path,
    executable: Option<&Path>,
) -> Result<ClonedDocuments> {
    let repo = &download.repo;
    let project = Project {
        root: folder.to_path_buf(),
        id: crate::random_hex(8),
        storage: storage.to_path_buf(),
        executable: executable.map(Path::to_path_buf),
        hook: None,
    };
    // The remote's branches stay remote-tracking refs; the download's own branch setting is
    // meaningless for a project.
    let _ = repo.invoke(None, None, &["config", "--local", "--remove-section", &format!("branch.{branch}")]);
    let mut state = State { root: folder.to_path_buf(), files: Vec::new() };
    let mut staged: Vec<(PathBuf, PathBuf)> = Vec::new();
    let mut created: Vec<PathBuf> = Vec::new();
    let mut notices = Vec::new();
    let outcome = (|| -> Result<()> {
        for (id, branches) in documents {
            let (name, tip) = default_branch(branches, Some(branch));
            let mut path = repo.recorded_path(&tip)?.unwrap_or_else(|| fallback_path(id));
            if find_path(&state.files, &path).is_some() {
                path = disambiguate(&path, id);
            }
            let document = project.absolute(&path);
            if document.exists() {
                notices.push(format!("「{path}」已存在，未覆盖，这份稿件可稍后在项目中获取。"));
                continue;
            }
            let file = FileScope { id: id.clone(), path };
            let scoped = repo.clone().with_file(file.clone())?;
            scoped.ref_transaction(None, &[format!("create {} {tip}", scoped.local_ref(&name)?)])?;
            scoped.ensure_file_head(&name)?;
            let parent = document.parent().ok_or_else(|| Error::invalid("无效的文档路径。"))?;
            let mut missing: Vec<PathBuf> = parent.ancestors().take_while(|a| !a.exists()).map(Path::to_path_buf).collect();
            std::fs::create_dir_all(parent)?;
            missing.reverse();
            created.extend(missing);
            staged.push((remote::stage_document(repo, &tip, parent)?, document));
            state.files.push(file);
        }
        let bytes = serde_json::to_vec_pretty(&state).map_err(|e| Error::data(e.to_string()))?;
        fsutil::write_durable(&download.path().join(STATE_FILE), &bytes)?;
        std::fs::rename(download.path(), project.repository())?;
        write_marker(folder, &project.id)?;
        for (staged_file, document) in &staged {
            if document.exists() {
                return Err(Error::invalid(format!("「{}」已存在，未覆盖。", document.display())));
            }
            std::fs::rename(staged_file, document)?;
            fsutil::sync_parent(document);
            remote::mark_from_internet(document);
        }
        Ok(())
    })();
    for (staged_file, _) in &staged {
        fsutil::try_remove(staged_file);
    }
    if outcome.is_err() {
        // Only folders this clone created, deepest first, and only when they are empty.
        for folder in created.iter().rev() {
            let _ = std::fs::remove_dir(folder);
        }
    }
    outcome?;
    let documents = state.files.iter().map(|f| project.absolute(&f.path)).collect();
    Ok(ClonedDocuments { project: Some(folder.to_path_buf()), documents, notices })
}

/// `https://host/owner/论文.git` → `论文`, safe as a file name.
fn repository_name(url: &str) -> String {
    let last = url.trim().trim_end_matches('/').rsplit(['/', ':', '\\']).next().unwrap_or("");
    let last = last.strip_suffix(".git").unwrap_or(last);
    let name: String = last.chars().filter(|c| !c.is_control() && !"\\/:*?\"<>|".contains(*c)).collect();
    let name = name.trim().trim_end_matches('.');
    if name.is_empty() {
        "协作稿件".into()
    } else {
        name.to_string()
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn names() {
        assert_eq!(repository_name("https://github.com/a/论文.git"), "论文");
        assert_eq!(repository_name("git@gitee.com:a/b"), "b");
        assert_eq!(repository_name("/"), "协作稿件");
        assert_eq!(fallback_path("方案书-3fa2"), "方案书.docx");
        assert_eq!(disambiguate("策划/方案书.docx", "方案书-3fa2"), "策划/方案书 (3fa2).docx");
        assert!(is_document_name("a.DOCX"));
        assert!(!is_document_name("~$a.docx"));
        let branches = vec![("dev".to_string(), "1".to_string()), ("main".to_string(), "2".to_string())];
        assert_eq!(default_branch(&branches, Some("dev")).0, "dev");
        assert_eq!(default_branch(&branches, Some("x")).0, "main");
    }
}
