//! A document's version history: chunked snapshots, branches, imported review drafts and storage
//! maintenance.
//!
//! A standalone document has a bare Git repository of its own and uses its refs directly
//! (`HEAD`, `refs/heads/*`). A document inside a project folder shares the project's repository
//! with the other documents there; its [`FileScope`] places all of its refs under its own id:
//!
//! | standalone                      | project file `<id>`                          |
//! | ------------------------------- | -------------------------------------------- |
//! | `HEAD`                          | `refs/wordgit/files/<id>/HEAD` (symbolic)     |
//! | `refs/heads/<branch>`           | `refs/heads/<id>/<branch>`                    |
//! | `refs/remotes/origin/<branch>`  | `refs/remotes/origin/<id>/<branch>`           |
//! | `refs/wordgit/reviews/<commit>` | `refs/wordgit/files/<id>/reviews/<commit>`    |
//!
//! Callers (and the editor add-ins) always see the standalone names; [`Repo::storage_ref`] maps
//! them to the stored refs. Every commit of a project file also records the file's path inside
//! the project (`wordgit.path`), so a clone can rebuild the folder tree.

use crate::docx;
use crate::fsutil::{self, FileLock, Stamp};
use crate::git::{Git, GitResult};
use crate::remote::REMOTE_PREFIX;
use crate::snapshot::{self, DocumentSnapshot, ObjectFormat, SnapshotPlan};
use crate::{object_id, Error, Result};
use serde::Serialize;
use sha2::{Digest, Sha256};
use std::collections::BTreeMap;
use std::io::{Read, Seek, SeekFrom, Write};
use std::path::{Path, PathBuf};
use std::sync::OnceLock;
use std::time::{Duration, SystemTime};

const FILE_NAME: &str = "document.docx";
pub const HEADS: &str = "refs/heads/";
pub const TAGS: &str = "refs/tags/";
pub const REVIEW_ARCHIVE_PREFIX: &str = "refs/wordgit/reviews/";
/// Per-file refs of project documents (current branch, archived returns).
pub const FILES_PREFIX: &str = "refs/wordgit/files/";
/// Root-tree entry holding a project file's path inside the project folder.
pub const PATH_FILE: &str = "wordgit.path";
const PATH_LIMIT: u64 = 4096;
const MANIFEST_LIMIT: u64 = 64 * 1024 * 1024;
const META_LIMIT: u64 = 16 * 1024 * 1024;
/// Unreachable objects (failed imports, expired remote backups) are dropped after this age.
const CRUFT_EXPIRATION: &str = "2.weeks.ago";
const FULL_REPACK_INTERVAL: Duration = Duration::from_secs(30 * 86_400);
const RESERVED_NAMES: [&str; 22] = [
    "CON", "PRN", "AUX", "NUL", "COM1", "COM2", "COM3", "COM4", "COM5", "COM6", "COM7", "COM8", "COM9", "LPT1",
    "LPT2", "LPT3", "LPT4", "LPT5", "LPT6", "LPT7", "LPT8", "LPT9",
];

#[derive(Clone, Debug, Serialize)]
pub struct Revision {
    pub id: String,
    pub parents: Vec<String>,
    /// Strict ISO 8601 author date (`%aI`).
    pub date: String,
    pub author: String,
    pub references: Vec<String>,
    pub subject: String,
    pub message: String,
    /// First 8 characters of `id`.
    #[serde(rename = "shortId")]
    pub short_id: String,
    /// Author date in the local time zone, `yyyy-MM-dd HH:mm`.
    #[serde(rename = "dateText")]
    pub date_text: String,
    /// `shortId · dateText · subject`, as revision pickers list it.
    pub label: String,
    /// `shortId · author · dateText`, the second line of a graph row.
    pub meta: String,
}

impl Revision {
    /// Fills `short_id`, `label` and `meta` from the other fields.
    pub fn finish(mut self) -> Self {
        self.short_id = self.id.chars().take(8).collect();
        self.label = format!("{} · {} · {}", self.short_id, self.date_text, self.subject);
        self.meta = format!("{} · {} · {}", self.short_id, self.author, self.date_text);
        self
    }
}

#[derive(Clone, Debug, Serialize)]
pub struct RepackResult {
    pub before_bytes: u64,
    pub after_bytes: u64,
}

/// A snapshot tree already written to the object store, plus the document's SHA-256.
#[derive(Clone, Debug, Serialize, serde::Deserialize)]
pub struct PreparedSnapshot {
    pub tree: String,
    pub checksum: String,
}

#[derive(Debug, Serialize)]
pub struct ImportedReview {
    pub commit: String,
    pub source: String,
    pub branch: Option<String>,
    pub reused: bool,
}

/// A planned chunked snapshot plus the file stamp proving the file did not change between the
/// planning pass and the import pass.
#[derive(Clone, Debug)]
pub struct FileSnapshot {
    pub plan: SnapshotPlan,
    pub stamp: Stamp,
}

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum SnapshotKind {
    Chunked,
    Expanded,
    Whole,
}

struct StoredSnapshot {
    kind: SnapshotKind,
    object: String,
    size: u64,
}

pub type CommitHook = std::sync::Arc<dyn Fn(&Path) + Send + Sync>;

/// One document inside a project repository.
#[derive(Clone, Debug, PartialEq, Eq, Serialize, serde::Deserialize)]
pub struct FileScope {
    /// Stable id: the ref namespace of the file's branches (`<name>-<4 hex digits>`).
    pub id: String,
    /// Path inside the project folder, `/`-separated.
    pub path: String,
}

#[derive(Clone)]
pub struct Repo {
    root: PathBuf,
    git: Git,
    commit_created: Option<CommitHook>,
    file: Option<FileScope>,
}

/// Location of a document's history: `<storage>/<sha256(full path)>.git`. On Windows and macOS,
/// whose file systems ignore case by default, the path is upper-cased first (as the original
/// Windows add-in does), so existing Windows histories keep their location.
pub fn repository_for(document: &Path, storage: &Path) -> PathBuf {
    let full = fsutil::full_path(document).to_string_lossy().into_owned();
    let key = if cfg!(any(windows, target_os = "macos")) { upper_invariant(&full) } else { full };
    storage.join(format!("{}.git", sha256_hex(key.as_bytes())))
}

/// Moves a standalone document's bare repository when the document (or an enclosing folder) is
/// renamed, and refreshes its local document-identity binding to the new path.
pub fn migrate_standalone_repository(
    old_document: &Path,
    new_document: &Path,
    storage: &Path,
    executable: Option<&Path>,
) -> Result<bool> {
    let old_repo = repository_for(old_document, storage);
    let new_repo = repository_for(new_document, storage);
    let same = fsutil::same_path(&old_repo, &new_repo);
    if !old_repo.join("HEAD").is_file() {
        return Ok(false);
    }
    let odt = crate::odt::is_odt(new_document);
    if !same && new_repo.try_exists()? {
        return if odt { Err(Error::invalid(t!("binding.conflict"))) } else { Ok(false) };
    }
    if odt {
        if !std::fs::symlink_metadata(new_document)?.is_file() || (!same && old_document.try_exists()?) {
            return Err(Error::invalid(t!("binding.conflict")));
        }
        let source = Repo::open(old_repo.clone(), executable, None)?;
        if crate::identity::conflict_at(&source, new_document, old_document)? {
            return Err(Error::invalid(t!("binding.conflict")));
        }
    }
    if !same {
        std::fs::rename(&old_repo, &new_repo)?;
        fsutil::sync_parent(&new_repo);
    }
    let binding = Repo::open(new_repo.clone(), executable, None).and_then(|repo| crate::identity::bind(&repo, new_document));
    // DOCX historically refreshes its binding best-effort. An ODT migration must
    // leave the original repository in place if the new binding cannot be saved.
    if odt {
        if let Err(error) = binding {
            if !same {
                std::fs::rename(&new_repo, &old_repo)?;
                fsutil::sync_parent(&old_repo);
            }
            return Err(error);
        }
    }
    Ok(!same)
}

/// Checks whether a single file or folder leaf name is safe across Windows, macOS and Linux.
pub fn is_safe_leaf_name(trimmed: &str) -> bool {
    if trimmed.is_empty()
        || trimmed == "."
        || trimmed == ".."
        || trimmed.ends_with('.')
        || trimmed.ends_with(' ')
        || trimmed.starts_with("~$")
        || trimmed.eq_ignore_ascii_case(crate::project::MARKER)
    {
        return false;
    }
    if trimmed.chars().any(|c| c.is_control() || "\\/:*?\"<>|".contains(c)) {
        return false;
    }
    let stem = trimmed.split('.').next().unwrap_or(trimmed);
    !RESERVED_NAMES.iter().any(|reserved| stem.eq_ignore_ascii_case(reserved))
}

/// .NET `ToUpperInvariant`: one-to-one simple case mapping, characters without a single-character
/// upper case form are kept.
pub fn upper_invariant(text: &str) -> String {
    text.chars()
        .map(|c| {
            let mut upper = c.to_uppercase();
            match (upper.next(), upper.next()) {
                (Some(single), None) => single,
                _ => c,
            }
        })
        .collect()
}

pub fn sha256_hex(bytes: &[u8]) -> String {
    crate::hex(&Sha256::digest(bytes))
}

/// `update-ref --stdin` learned `symref-update` in Git 2.46.
fn git_version(git: &Git) -> (u32, u32) {
    static VERSION: OnceLock<(u32, u32)> = OnceLock::new();
    *VERSION.get_or_init(|| {
        let text = git.invoke(None, None, &["version"]).and_then(GitResult::text).unwrap_or_default();
        let numbers: Vec<u32> = text
            .split(|c: char| !c.is_ascii_digit())
            .filter(|part| !part.is_empty())
            .take(2)
            .filter_map(|part| part.parse().ok())
            .collect();
        (numbers.first().copied().unwrap_or(0), numbers.get(1).copied().unwrap_or(0))
    })
}

impl Repo {
    pub fn for_document(document: &Path, storage: &Path, executable: Option<&Path>, hook: Option<CommitHook>) -> Result<Repo> {
        Repo::open(repository_for(document, storage), executable, hook)
    }

    pub fn open(root: PathBuf, executable: Option<&Path>, hook: Option<CommitHook>) -> Result<Repo> {
        let executable = match executable {
            Some(path) => path.to_path_buf(),
            None => Git::find()?,
        };
        Ok(Repo { git: Git::new(executable, &root), root, commit_created: hook, file: None })
    }

    /// The same repository addressed as one project document.
    pub fn with_file(mut self, file: FileScope) -> Result<Repo> {
        validate_file_id(&file.id)?;
        validate_project_path(&file.path)?;
        self.file = Some(file);
        Ok(self)
    }

    /// A project document known only by id (crash recovery, which never commits).
    pub fn for_file_id(mut self, id: &str) -> Result<Repo> {
        validate_file_id(id)?;
        self.file = Some(FileScope { id: id.to_string(), path: String::new() });
        Ok(self)
    }

    /// The project document this repository handle addresses; `None` for a standalone document.
    pub fn file(&self) -> Option<&FileScope> {
        self.file.as_ref()
    }

    pub fn path(&self) -> &Path {
        &self.root
    }

    pub fn git(&self) -> &Git {
        &self.git
    }

    pub fn exists(&self) -> bool {
        self.root.join("HEAD").is_file()
    }

    // ---- ref scoping -------------------------------------------------------------------------

    /// Prefix of this document's local branches.
    pub(crate) fn heads(&self) -> String {
        match &self.file {
            None => HEADS.into(),
            Some(file) => format!("{HEADS}{}/", file.id),
        }
    }

    /// The symbolic ref naming this document's current branch.
    pub(crate) fn head_ref(&self) -> String {
        match &self.file {
            None => "HEAD".into(),
            Some(file) => format!("{FILES_PREFIX}{}/HEAD", file.id),
        }
    }

    /// Prefix of this document's remote-tracking branches.
    pub(crate) fn tracking_prefix(&self) -> String {
        match &self.file {
            None => REMOTE_PREFIX.into(),
            Some(file) => format!("{REMOTE_PREFIX}{}/", file.id),
        }
    }

    fn review_prefix(&self) -> String {
        match &self.file {
            None => REVIEW_ARCHIVE_PREFIX.into(),
            Some(file) => format!("{FILES_PREFIX}{}/reviews/", file.id),
        }
    }

    fn tags_prefix(&self) -> String {
        match &self.file {
            None => TAGS.into(),
            Some(file) => format!("{FILES_PREFIX}{}/tags/", file.id),
        }
    }

    /// Validates a local branch name and returns this document's stored ref for it.
    pub fn local_ref(&self, branch: &str) -> Result<String> {
        let full = branch_ref(branch)?;
        Ok(format!("{}{}", self.heads(), &full[HEADS.len()..]))
    }

    /// Validates a milestone tag name and returns this document's stored ref for it.
    pub fn tag_ref(&self, name: &str) -> Result<String> {
        let full = branch_ref(name)?;
        Ok(format!("{}{}", self.tags_prefix(), &full[HEADS.len()..]))
    }

    /// Maps a name as callers see it (local branch, `refs/remotes/origin/<branch>` or
    /// `refs/wordgit/reviews/<commit>`) to this document's stored ref.
    pub fn storage_ref(&self, name: &str) -> Result<String> {
        if let Some(commit) = name.strip_prefix(REVIEW_ARCHIVE_PREFIX) {
            return Ok(format!("{}{}", self.review_prefix(), object_id(commit)?));
        }
        match name.strip_prefix(REMOTE_PREFIX) {
            Some(rest) => Ok(format!("{}{}", self.tracking_prefix(), &branch_ref(rest)?[HEADS.len()..])),
            None => self.local_ref(name),
        }
    }

    /// The name callers see for one of this document's stored refs.
    fn display_ref(&self, stored: &str) -> Option<String> {
        if let Some(name) = stored.strip_prefix(&self.heads()) {
            return Some(name.to_string());
        }
        if let Some(name) = stored.strip_prefix(&self.tags_prefix()) {
            return Some(format!("{TAGS}{name}"));
        }
        if let Some(name) = stored.strip_prefix(&self.tracking_prefix()) {
            return Some(format!("{REMOTE_PREFIX}{name}"));
        }
        stored.strip_prefix(&self.review_prefix()).map(|commit| format!("{REVIEW_ARCHIVE_PREFIX}{commit}"))
    }

    /// Every stored ref of this document with its commit: branches, milestone tags, remote-tracking
    /// branches, archived returns and remote backups. A standalone repository holds only its own refs.
    pub(crate) fn scoped_refs(&self) -> Result<Vec<(String, String)>> {
        if !self.exists() {
            return Ok(Vec::new());
        }
        let text = self.text(&[
            "for-each-ref",
            "--format=%(if)%(*objectname)%(then)%(*objectname)%(else)%(objectname)%(end) %(refname)",
            HEADS,
            TAGS,
            REMOTE_PREFIX,
            "refs/wordgit/",
        ])?;
        let backup = crate::remote::BACKUP_ROOT;
        let mut result = Vec::new();
        for line in lines(&text) {
            let (id, name) = line.split_once(' ').ok_or_else(|| Error::data(t!("history.badBranches")))?;
            let mine = match &self.file {
                None => true,
                Some(file) => {
                    name.starts_with(&self.heads())
                        || name.starts_with(&self.tags_prefix())
                        || name.starts_with(&self.tracking_prefix())
                        || name.starts_with(&self.review_prefix())
                        // `<backup root><stamp>/<id>/<branch>`
                        || name
                            .strip_prefix(backup)
                            .and_then(|rest| rest.split_once('/'))
                            .is_some_and(|(_, rest)| rest.starts_with(&format!("{}/", file.id)))
                }
            };
            let symbolic = name == format!("{REMOTE_PREFIX}HEAD") || (name.starts_with(FILES_PREFIX) && name.ends_with("/HEAD"));
            if mine && !symbolic {
                result.push((object_id(id)?, name.to_string()));
            }
        }
        Ok(result)
    }

    // ---- low-level helpers -------------------------------------------------------------------

    pub(crate) fn invoke(&self, input: Option<&[u8]>, identity: Option<&str>, args: &[&str]) -> Result<GitResult> {
        if !self.root.is_dir() {
            std::fs::create_dir_all(&self.root)?;
        }
        self.git.invoke(input, identity, args)
    }

    pub(crate) fn run(&self, input: Option<&[u8]>, identity: Option<&str>, args: &[&str]) -> Result<GitResult> {
        self.invoke(input, identity, args)?.checked()
    }

    pub(crate) fn text(&self, args: &[&str]) -> Result<String> {
        self.invoke(None, None, args)?.text()
    }

    pub(crate) fn text_with(&self, input: &[u8], identity: Option<&str>, args: &[&str]) -> Result<String> {
        self.invoke(Some(input), identity, args)?.text()
    }

    pub(crate) fn ref_transaction(&self, identity: Option<&str>, operations: &[String]) -> Result<()> {
        let script = format!("start\n{}\nprepare\ncommit\n", operations.join("\n"));
        self.run(Some(script.as_bytes()), identity, &["update-ref", "--stdin"])?;
        Ok(())
    }

    pub(crate) fn ensure_repository(&self) -> Result<()> {
        std::fs::create_dir_all(&self.root)?;
        if !self.exists() {
            self.run(None, None, &["init", "--bare", "--initial-branch=main", "--template="])?;
        }
        Ok(())
    }

    fn object_format(&self) -> Result<ObjectFormat> {
        ObjectFormat::parse(&self.text(&["rev-parse", "--show-object-format"])?)
    }

    // ---- branches ----------------------------------------------------------------------------

    pub fn active_branch(&self) -> Result<String> {
        if !self.exists() {
            return Ok("main".into());
        }
        let result = self.invoke(None, None, &["symbolic-ref", "-q", &self.head_ref()])?;
        // A project document gets its own HEAD with its first commit.
        if result.code == 1 && self.file.is_some() {
            return Ok("main".into());
        }
        let reference = result.text()?;
        reference
            .strip_prefix(&self.heads())
            .map(str::to_string)
            .ok_or_else(|| Error::invalid(t!("history.detachedHead")))
    }

    pub fn head(&self) -> Result<Option<String>> {
        let branch = self.active_branch()?;
        self.branch_tip(&branch)
    }

    /// Tip of a local branch name, or of a full `refs/remotes/origin/...` reference.
    pub fn branch_tip(&self, branch: &str) -> Result<Option<String>> {
        if !self.exists() {
            return Ok(None);
        }
        let reference = self.storage_ref(branch)?;
        let result = self.invoke(None, None, &["rev-parse", "--verify", "-q", &reference])?;
        if result.code == 1 {
            return Ok(None);
        }
        Ok(Some(object_id(&result.text()?)?))
    }

    pub fn branches(&self, merged_into: Option<&str>) -> Result<Vec<String>> {
        if !self.exists() {
            return Ok(Vec::new());
        }
        let merged = match merged_into {
            Some(tip) => Some(format!("--merged={}", object_id(tip)?)),
            None => None,
        };
        let heads = self.heads();
        let mut args = vec!["for-each-ref", "--sort=refname", "--format=%(refname)"];
        if let Some(merged) = merged.as_deref() {
            args.push(merged);
        }
        args.push(&heads);
        Ok(lines(&self.text(&args)?).iter().filter_map(|r| r.strip_prefix(&heads)).map(str::to_string).collect())
    }

    /// HEAD's target, local branches and archived returns. Fetching only moves remote-tracking
    /// and backup refs, and other project documents never touch these refs.
    pub fn reference_state(&self) -> Result<String> {
        if !self.exists() {
            return Ok(String::new());
        }
        let head = self.invoke(None, None, &["symbolic-ref", "-q", &self.head_ref()])?;
        let head = if head.code == 1 && self.file.is_some() { String::new() } else { head.text()? };
        Ok(format!(
            "{head}\n{}",
            self.text(&["for-each-ref", "--format=%(objectname) %(refname)", &self.heads(), &self.tags_prefix(), &self.review_prefix()])?
        ))
    }

    /// First parent of `revision`, or `None` for a root commit.
    pub fn first_parent(&self, revision: &str) -> Result<Option<String>> {
        let revision = object_id(revision)?;
        let result = self.invoke(None, None, &["rev-parse", "--verify", "-q", &format!("{revision}^1")])?;
        if result.code == 1 {
            return Ok(None);
        }
        Ok(Some(object_id(&result.text()?)?))
    }

    /// A revision's own tree serves as the prepared snapshot when the working copy is replaced
    /// by exactly that revision, so publishing a restore needs no second pass over the file.
    pub fn prepared_from_revision(&self, revision: &str) -> Result<PreparedSnapshot> {
        let revision = object_id(revision)?;
        let tree = object_id(&self.text(&["rev-parse", &format!("{revision}^{{tree}}")])?)?;
        Ok(PreparedSnapshot { tree, checksum: self.snapshot_checksum(&revision)? })
    }

    pub fn create_branch(&self, name: &str, revision: &str) -> Result<()> {
        let reference = self.local_ref(name)?;
        self.run(None, None, &["check-ref-format", &reference])?;
        if self.branches(None)?.iter().any(|b| b.eq_ignore_ascii_case(name) || b.to_lowercase() == name.to_lowercase()) {
            return Err(Error::invalid(t!("history.branchExists")));
        }
        let revision = object_id(revision)?;
        // Prove the starting version is intact before a branch can point at it.
        self.extract_to(&revision, &mut std::io::sink())?;
        let zeros = "0".repeat(revision.len());
        self.run(None, None, &["update-ref", &reference, &revision, &zeros])?;
        Ok(())
    }

    pub fn tags(&self) -> Result<Vec<String>> {
        if !self.exists() {
            return Ok(Vec::new());
        }
        let prefix = self.tags_prefix();
        let text = self.text(&["for-each-ref", "--sort=refname", "--format=%(refname)", &prefix])?;
        Ok(lines(&text).iter().filter_map(|r| r.strip_prefix(&prefix)).map(str::to_string).collect())
    }

    pub fn create_tag(&self, name: &str, revision: &str) -> Result<()> {
        let trimmed = name.trim();
        let reference = self.tag_ref(trimmed)?;
        self.run(None, None, &["check-ref-format", &reference])?;
        if self.tags()?.iter().any(|t| t.eq_ignore_ascii_case(trimmed) || t.to_lowercase() == trimmed.to_lowercase()) {
            return Err(Error::invalid(t!("history.tagExists")));
        }
        let revision = object_id(revision)?;
        self.extract_to(&revision, &mut std::io::sink())?;
        let zeros = "0".repeat(revision.len());
        self.run(None, None, &["update-ref", &reference, &revision, &zeros])?;
        Ok(())
    }

    pub fn delete_tag(&self, name: &str) -> Result<()> {
        let trimmed = name.trim();
        let reference = self.tag_ref(trimmed)?;
        let existing = self.invoke(None, None, &["rev-parse", "--verify", "-q", &reference])?;
        if existing.code != 0 {
            return Err(Error::invalid(t!("history.tagMissing")));
        }
        let oid = object_id(&existing.text()?)?;
        self.run(None, None, &["update-ref", "-d", &reference, &oid])?;
        Ok(())
    }

    /// Archives the return once per exact snapshot and submitted version. The caller holds the
    /// repository lock. Older imports are found through their commit trailers without rewriting
    /// their history.
    pub fn import_review_file(
        &self,
        path: &Path,
        basis: &str,
        new_branch: Option<&str>,
        reviewer: &str,
        target_branch: &str,
        expected_target: &str,
    ) -> Result<ImportedReview> {
        let identity = sanitize_identity(reviewer);
        if identity.is_empty() || reviewer.contains('\0') {
            return Err(Error::invalid(t!("history.reviewSourceRequired")));
        }
        let basis = object_id(basis)?;
        let expected = object_id(expected_target)?;
        let unchanged = || -> Result<bool> {
            Ok(self.active_branch()? == target_branch && self.head()?.as_deref() == Some(expected.as_str()))
        };
        if !unchanged()? {
            return Err(Error::invalid(t!("history.importStale")));
        }
        let file = self.plan_file(path)?;
        let checksum = &file.plan.checksum;
        let marker = format!("--grep=WordGit-Review-SHA256: {checksum}");
        let matches = self.log_scoped(&["--format=%H", "--fixed-strings", &marker])?;
        let mut reusable = None;
        for candidate in matches.lines() {
            if self.imported_review_base(candidate)?.as_deref() != Some(&basis) || self.snapshot_checksum(candidate)? != *checksum {
                continue;
            }
            if self.is_ancestor(candidate, &expected)? {
                reusable = Some(candidate);
                break;
            }
            reusable.get_or_insert(candidate);
        }
        let reused = reusable.is_some();
        let commit = if let Some(candidate) = reusable {
            candidate.to_string()
        } else {
            self.extract_to(&basis, &mut std::io::sink())?;
            let prepared = self.import_plan(path, &file)?;
            let tree = self.commit_tree(&prepared.tree)?;
            let file_name = path.file_name().map(|n| n.to_string_lossy().replace(['\r', '\n'], " ")).unwrap_or_default();
            let subject = t!("history.importReviewSubject", fileName = file_name);
            let message = format!("{subject}\n\nWordGit-Review-Base: {basis}\nWordGit-Review-SHA256: {checksum}\n");
            object_id(&self.text_with(message.as_bytes(), Some(&identity), &["commit-tree", &tree, "-p", &basis, "-F", "-"])?)?
        };
        let source = format!("{REVIEW_ARCHIVE_PREFIX}{commit}");
        let mut updates = Vec::new();
        if self.branch_tip(&source)?.is_none() {
            updates.push(format!("create {} {commit}", self.storage_ref(&source)?));
        }
        let branch = if let Some(name) = new_branch {
            let points_at = format!("--points-at={commit}");
            let heads = self.heads();
            let aliases = self.text(&["for-each-ref", &points_at, "--format=%(refname)", &heads])?;
            if let Some(existing) = lines(&aliases).iter().filter_map(|a| a.strip_prefix(&heads)).find(|alias| *alias != target_branch) {
                Some(existing.to_string())
            } else {
                let reference = self.local_ref(name)?;
                self.run(None, None, &["check-ref-format", &reference])?;
                if let Some(conflict) = review_branch_conflict(name, &self.branches(None)?) {
                    return Err(Error::invalid(conflict));
                }
                updates.push(format!("create {reference} {commit}"));
                Some(name.to_string())
            }
        } else {
            None
        };
        if !unchanged()? || fsutil::stamp(path)? != file.stamp {
            return Err(Error::invalid(t!("history.importChanged")));
        }
        if !updates.is_empty() {
            updates.push(format!("verify {} {expected}", self.local_ref(target_branch)?));
            self.ref_transaction(Some(&identity), &updates)?;
            self.notify_commit();
        }
        Ok(ImportedReview { commit, source, branch, reused })
    }

    /// The basis recorded by `import_review_file`, when `revision` is such an import.
    pub fn imported_review_base(&self, revision: &str) -> Result<Option<String>> {
        let text = self.invoke(None, None, &["show", "-s", "--format=%P%n%B", &object_id(revision)?])?.lenient_text()?;
        let lines: Vec<&str> = text.split('\n').collect();
        let markers: Vec<&str> = lines.iter().filter_map(|l| l.strip_prefix("WordGit-Review-Base: ")).collect();
        if markers.len() != 1 {
            return Ok(None);
        }
        let parent = markers[0].trim();
        Ok((crate::is_object_id(parent) && lines[0].trim() == parent).then(|| parent.to_string()))
    }

    pub fn revision_author(&self, revision: &str) -> Result<String> {
        self.text(&["show", "-s", "--format=%an", &object_id(revision)?])
    }

    /// Commit time of `revision`, in seconds since the Unix epoch.
    pub fn revision_time(&self, revision: &str) -> Result<i64> {
        let text = self.text(&["show", "-s", "--format=%ct", &object_id(revision)?])?;
        text.trim().parse().map_err(|_| Error::data(t!("history.badCommitTime")))
    }

    /// Commits that merged a return draft of `basis` into `tip`, in `git log` order.
    ///
    /// A return draft records its basis in `WordGit-Review-Base`, so the merges that brought an
    /// earlier round of the same review into this branch can be found again. The add-in uses them
    /// to keep a repeated return from being merged on top of itself.
    pub fn previously_merged_returns(&self, tip: &str, basis: &str) -> Result<Vec<String>> {
        let range = format!("{}..{}", object_id(basis)?, object_id(tip)?);
        let text = self.invoke(None, None, &["log", "--first-parent", "--merges", "--format=%P", &range, "--"])?.lenient_text()?;
        let mut parents: Vec<String> = Vec::new();
        for line in text.split('\n') {
            // `%P` lists every parent; the first one is on the first-parent chain, the rest came
            // in with the merge and are the candidates.
            for parent in line.split(' ').skip(1).filter(|p| crate::is_object_id(p)) {
                if !parents.iter().any(|known| known == parent) {
                    parents.push(parent.to_string());
                }
            }
        }
        let mut returns = Vec::new();
        for parent in parents {
            if self.imported_review_base(&parent)?.as_deref() == Some(basis) {
                returns.push(parent);
            }
        }
        Ok(returns)
    }

    /// Moves HEAD from `from` (at `old_tip`) to `to` (at `new_tip`) in one checked transaction.
    pub fn switch(&self, from: &str, old_tip: &str, to: &str, new_tip: &str) -> Result<()> {
        let current_ref = self.local_ref(from)?;
        let target_ref = self.local_ref(to)?;
        let head_ref = self.head_ref();
        if self.active_branch()? != from || self.branch_tip(from)?.as_deref() != Some(old_tip) {
            return Err(Error::invalid(t!("history.currentBranchChanged")));
        }
        let new_tip = object_id(new_tip)?;
        if git_version(&self.git) >= (2, 46) {
            return self.ref_transaction(
                None,
                &[
                    format!("verify {target_ref} {new_tip}"),
                    "option no-deref".into(),
                    format!("symref-update {head_ref} {target_ref} ref {current_ref}"),
                ],
            );
        }
        // Older Git: the caller holds the repository lock, so verifying and then pointing HEAD
        // at the target cannot interleave with another WordGit operation.
        if self.branch_tip(to)?.as_deref() != Some(new_tip.as_str()) {
            return Err(Error::invalid(t!("history.targetBranchChanged")));
        }
        self.run(None, None, &["symbolic-ref", &head_ref, &target_ref])?;
        Ok(())
    }

    pub fn delete_merged_branch(&self, current: &str, head: &str, target: &str, target_tip: &str) -> Result<()> {
        let active = self.active_branch()?;
        if current.eq_ignore_ascii_case(target) || active.eq_ignore_ascii_case(target) {
            return Err(Error::invalid(t!("history.deleteCurrent")));
        }
        if active != current
            || self.branch_tip(current)?.as_deref() != Some(head)
            || self.branch_tip(target)?.as_deref() != Some(target_tip)
        {
            return Err(Error::invalid(t!("history.branchesChangedRetry")));
        }
        if !self.is_ancestor(target_tip, head)? {
            return Err(Error::invalid(t!("history.unmergedBranch")));
        }
        // Git locks HEAD and its referent. If HEAD now points to the target, the two operations conflict.
        self.ref_transaction(
            None,
            &[
                format!("verify {} {}", self.head_ref(), object_id(head)?),
                "option no-deref".into(),
                format!("delete {} {}", self.local_ref(target)?, object_id(target_tip)?),
            ],
        )
    }

    /// Exclusive lock for one WordGit operation on this repository (shared with the Windows add-in).
    /// A project's documents share one lock, so one operation runs on the project at a time.
    pub fn lock(&self) -> Result<FileLock> {
        std::fs::create_dir_all(&self.root)?;
        fsutil::lock_within(&self.root.join("wordgit.lock"), std::time::Duration::from_secs(2))?
            .ok_or_else(|| Error::invalid(t!("history.busy")))
    }

    /// The operation lock when it is free right now.
    pub fn try_lock(&self) -> Result<Option<FileLock>> {
        std::fs::create_dir_all(&self.root)?;
        fsutil::try_lock(&self.root.join("wordgit.lock"))
    }

    // ---- maintenance -------------------------------------------------------------------------

    /// Full maintenance: reachable objects into one pack, recent unreachable objects into a cruft
    /// pack, and unreachable objects older than the expiration dropped.
    pub fn repack(&self) -> Result<RepackResult> {
        let Some(_packing) = self.try_repack_lock()? else {
            return Err(Error::invalid(t!("history.compacting")));
        };
        let tips = self.repack_tips()?;
        if tips.is_empty() {
            return Err(Error::invalid(t!("history.nothingToCompact")));
        }
        let before = self.object_bytes()?;
        self.repack_with(&tips, false, true)?;
        Ok(RepackResult { before_bytes: before, after_bytes: self.object_bytes()? })
    }

    /// Repacks when at least `threshold` commits were added since the last pack. Returns false when
    /// it could not start now (busy, or `can_start` declined) and should be retried later.
    pub fn try_auto_repack(&self, threshold: usize, can_start: &dyn Fn() -> bool) -> Result<bool> {
        if !self.exists() {
            return Ok(true);
        }
        let Some(_packing) = self.try_repack_lock()? else { return Ok(false) };
        let tips = self.repack_tips()?;
        if tips.is_empty() {
            return Ok(true);
        }
        let mut input: Vec<String> = tips.clone();
        if let Ok(previous) = std::fs::read_to_string(self.packed_tips_path()) {
            for tip in previous.lines().map(str::trim).filter(|l| !l.is_empty()) {
                input.push(format!("^{}", object_id(tip)?));
            }
        }
        let max_count = format!("--max-count={threshold}");
        let count = self.text_with(
            format!("{}\n", input.join("\n")).as_bytes(),
            None,
            &["rev-list", "--count", "--ignore-missing", &max_count, "--stdin"],
        )?;
        if count.parse::<usize>().unwrap_or(0) < threshold {
            return Ok(true);
        }
        if !can_start() {
            return Ok(false);
        }
        let full = std::fs::metadata(self.full_repack_path())
            .and_then(|m| m.modified())
            .map(|t| SystemTime::now().duration_since(t).unwrap_or_default() > FULL_REPACK_INTERVAL)
            .unwrap_or(true);
        self.repack_with(&tips, true, full)?;
        Ok(true)
    }

    fn packed_tips_path(&self) -> PathBuf {
        self.root.join("pack-tips")
    }

    fn full_repack_path(&self) -> PathBuf {
        self.root.join("pack-full")
    }

    fn try_repack_lock(&self) -> Result<Option<FileLock>> {
        fsutil::try_lock(&self.root.join("wordgit-repack.lock"))
    }

    fn repack_tips(&self) -> Result<Vec<String>> {
        if !self.exists() {
            return Ok(Vec::new());
        }
        let mut tips = Vec::new();
        for line in lines(&self.text(&["for-each-ref", "--format=%(objectname)", HEADS])?) {
            let id = object_id(&line)?;
            if !tips.contains(&id) {
                tips.push(id);
            }
        }
        Ok(tips)
    }

    fn repack_with(&self, tips: &[String], background: bool, full: bool) -> Result<()> {
        // Neither mode deletes objects newer than the cruft expiration, so objects written by a
        // concurrent commit survive even before its branch update is published. Geometric repacks
        // only merge small packs, keeping routine maintenance cheap on large histories.
        let expiration = format!("--cruft-expiration={CRUFT_EXPIRATION}");
        let mut args: Vec<&str> = if full {
            vec!["repack", "--cruft", "-d", &expiration, "-n", "-q"]
        } else {
            vec!["repack", "--geometric=2", "-d", "-n", "-q"]
        };
        if background {
            args.extend(["--threads=1", "--window-memory=64m"]);
        }
        self.git.invoke_with(None, None, None, background, &args)?.checked()?;
        // repack only expires packed objects; loose unreachable objects need prune, which also
        // keeps everything newer than the expiration.
        if full {
            let prune = format!("--expire={CRUFT_EXPIRATION}");
            self.git.invoke_with(None, None, None, background, &["prune", prune.as_str()])?.checked()?;
        }
        // Record the starting tips so a commit made during packing is counted next time.
        fsutil::write_durable(&self.packed_tips_path(), format!("{}\n", tips.join("\n")).as_bytes())?;
        if full {
            let stamp = crate::paths::format_utc(crate::paths::now_seconds());
            fsutil::write_durable(&self.full_repack_path(), format!("{stamp}\n").as_bytes())?;
        }
        Ok(())
    }

    fn object_bytes(&self) -> Result<u64> {
        let text = self.text(&["count-objects", "-v"])?;
        let mut kib = 0u64;
        for line in text.lines() {
            for key in ["size: ", "size-pack: ", "size-garbage: "] {
                if let Some(value) = line.strip_prefix(key) {
                    kib += value.trim().parse::<u64>().unwrap_or(0);
                }
            }
        }
        Ok(kib * 1024)
    }

    // ---- history -----------------------------------------------------------------------------

    pub fn is_ancestor(&self, ancestor: &str, descendant: &str) -> Result<bool> {
        let result = self.invoke(
            None,
            None,
            &["merge-base", "--is-ancestor", &object_id(ancestor)?, &object_id(descendant)?],
        )?;
        if result.code == 1 {
            return Ok(false);
        }
        result.checked()?;
        Ok(true)
    }

    /// Basis for an editor revision merge. Criss-cross histories have several equally good bases;
    /// Git's own choice is used, and the author still reviews every resulting revision.
    pub fn merge_base(&self, left: &str, right: &str) -> Result<String> {
        let result = self.invoke(None, None, &["merge-base", &object_id(left)?, &object_id(right)?])?;
        if result.code == 1 {
            return Err(Error::invalid(t!("history.noCommonAncestor")));
        }
        object_id(&result.text()?)
    }

    /// Commits of one branch, or of all of this document's refs (`None`). The latter deliberately
    /// includes `refs/wordgit/remote-backup/*`: commits a collaborator force-pushed away stay
    /// visible (unlabelled) instead of silently disappearing.
    pub fn history(&self, branch: Option<&str>) -> Result<Vec<Revision>> {
        if !self.exists() {
            return Ok(Vec::new());
        }
        let refs = self.scoped_refs()?;
        let selectors: Vec<String> = match branch {
            Some(branch) if self.branch_tip(branch)?.is_none() => return Ok(Vec::new()),
            Some(branch) => vec![self.storage_ref(branch)?],
            None => refs.iter().map(|(_, name)| name.clone()).collect(),
        };
        if selectors.is_empty() {
            return Ok(Vec::new());
        }
        // `%ad` with `format-local` is the author date in this computer's time zone, the zone the
        // add-in runs in, so clients never convert dates themselves.
        let raw = self
            .invoke(
                Some(format!("{}\n", selectors.join("\n")).as_bytes()),
                None,
                &[
                    "log",
                    "--stdin",
                    "--topo-order",
                    "-z",
                    "--date=format-local:%Y-%m-%d %H:%M",
                    "--format=%H%x00%P%x00%aI%x00%ad%x00%an%x00%s%x00%B",
                    "--",
                ],
            )?
            .lenient_text()?;
        if raw.is_empty() {
            return Ok(Vec::new());
        }
        let labels = self.labels(&refs)?;
        let raw = raw.strip_suffix('\0').unwrap_or(&raw);
        let fields: Vec<&str> = raw.split('\0').collect();
        if !fields.len().is_multiple_of(7) {
            return Err(Error::data(t!("history.badLog")));
        }
        let mut revisions = Vec::with_capacity(fields.len() / 7);
        for record in fields.chunks(7) {
            // Records after the first start with the newline `log -z` puts between entries.
            let id = object_id(record[0].trim_start_matches('\n'))?;
            let revision = Revision {
                parents: record[1].split(' ').filter(|p| !p.is_empty()).map(object_id).collect::<Result<_>>()?,
                date: record[2].to_string(),
                date_text: record[3].to_string(),
                author: record[4].to_string(),
                references: labels.get(&id).cloned().unwrap_or_default(),
                subject: record[5].to_string(),
                message: record[6].trim_end().to_string(),
                id,
                short_id: String::new(),
                label: String::new(),
                meta: String::new(),
            };
            revisions.push(revision.finish());
        }
        Ok(revisions)
    }

    /// Branch and tag labels per commit as Git would decorate them: `HEAD -> <current>` first,
    /// then the other local branches, then `origin/<branch>`, then `tag: <milestone>`.
    fn labels(&self, refs: &[(String, String)]) -> Result<BTreeMap<String, Vec<String>>> {
        let active = self.active_branch()?;
        let mut labels: BTreeMap<String, Vec<(u8, String)>> = BTreeMap::new();
        for (id, stored) in refs {
            let Some(name) = self.display_ref(stored) else { continue };
            let label = if name.starts_with(REVIEW_ARCHIVE_PREFIX) {
                continue;
            } else if let Some(tag) = name.strip_prefix(TAGS) {
                (3, format!("tag: {tag}"))
            } else if let Some(remote) = name.strip_prefix("refs/remotes/") {
                (2, remote.to_string())
            } else if name == active {
                (0, format!("HEAD -> {name}"))
            } else {
                (1, name)
            };
            labels.entry(id.clone()).or_default().push(label);
        }
        Ok(labels
            .into_iter()
            .map(|(id, mut names)| {
                names.sort();
                (id, names.into_iter().map(|(_, name)| name).collect())
            })
            .collect())
    }

    /// `git log` over all of this document's refs.
    fn log_scoped(&self, arguments: &[&str]) -> Result<String> {
        let refs = self.scoped_refs()?;
        if refs.is_empty() {
            return Ok(String::new());
        }
        let input: String = refs.iter().map(|(_, name)| format!("{name}\n")).collect();
        let mut args = vec!["log", "--stdin"];
        args.extend_from_slice(arguments);
        args.push("--");
        self.text_with(input.as_bytes(), None, &args)
    }

    // ---- snapshots ---------------------------------------------------------------------------

    /// Which storage format a revision uses, without reading any content.
    fn locate(&self, revision: &str) -> Result<StoredSnapshot> {
        let specs: Vec<String> =
            [snapshot::MANIFEST_FILE, docx::META_NAME, FILE_NAME].iter().map(|name| format!("{revision}:{name}")).collect();
        let output = self.text_with(format!("{}\n", specs.join("\n")).as_bytes(), None, &["cat-file", "--batch-check"])?;
        let found = lines(&output);
        if found.len() != specs.len() {
            return Err(Error::data(t!("history.badFormat")));
        }
        for (line, kind) in found.iter().zip([SnapshotKind::Chunked, SnapshotKind::Expanded, SnapshotKind::Whole]) {
            let fields: Vec<&str> = line.split(' ').collect();
            if fields.len() == 3 && fields[1] == "blob" && crate::is_object_id(fields[0]) {
                if let Ok(size) = fields[2].parse::<u64>() {
                    return Ok(StoredSnapshot { kind, object: fields[0].to_string(), size });
                }
            }
        }
        Err(Error::data(t!("history.noSnapshot", revision = &revision[..8.min(revision.len())])))
    }

    fn read_small_blob(&self, stored: &StoredSnapshot, limit: u64) -> Result<Vec<u8>> {
        if stored.size > limit {
            return Err(Error::data(t!("history.metaTooLarge")));
        }
        let bytes = self.run(None, None, &["cat-file", "blob", &stored.object])?.stdout;
        if bytes.len() as u64 != stored.size {
            return Err(Error::data(t!("history.metaIncomplete")));
        }
        Ok(bytes)
    }

    fn read_manifest(&self, stored: &StoredSnapshot) -> Result<DocumentSnapshot> {
        DocumentSnapshot::read(&self.read_small_blob(stored, MANIFEST_LIMIT)?)
    }

    /// Restores a revision into `output` with bounded memory, for every storage format. The output
    /// is only valid when this returns `Ok`: callers must discard it on error.
    pub fn extract_to(&self, revision: &str, output: &mut (dyn Write + Send)) -> Result<()> {
        let revision = object_id(revision)?;
        let stored = self.locate(&revision)?;
        match stored.kind {
            SnapshotKind::Chunked => {
                let manifest = self.read_manifest(&stored)?;
                let request: String = manifest
                    .objects
                    .iter()
                    .map(|id| format!("{revision}:{}/{id}\n", snapshot::CHUNKS_FOLDER))
                    .collect();
                self.git.stream(
                    Some(request.as_bytes()),
                    None,
                    &mut |stream: &mut dyn Read| manifest.restore(stream, &mut *output),
                    &["cat-file", "--batch"],
                )
            }
            SnapshotKind::Expanded => {
                let text = String::from_utf8(self.read_small_blob(&stored, META_LIMIT)?)
                    .map_err(|_| Error::data(t!("docx.badMeta")))?;
                self.extract_expanded(&revision, &docx::parse_meta(&text)?, output)
            }
            SnapshotKind::Whole => {
                let size = stored.size;
                self.git.stream(
                    None,
                    None,
                    &mut |stream: &mut dyn Read| copy_exactly(stream, &mut *output, size),
                    &["cat-file", "blob", &stored.object],
                )
            }
        }
    }

    /// Pre-chunking format: each ZIP member stored as its own blob plus a manifest. The container
    /// is rebuilt member by member straight into the output.
    fn extract_expanded(&self, revision: &str, meta: &docx::DocxMeta, output: &mut (dyn Write + Send)) -> Result<()> {
        let mut names: Vec<&str> = meta.entries.iter().map(|e| e.name.as_str()).collect();
        names.sort_unstable();
        names.dedup();
        if meta.entries.is_empty() || names.len() != meta.entries.len() {
            return Err(Error::data(t!("history.legacyBadManifest")));
        }
        let request: String = meta.entries.iter().map(|e| format!("{revision}:{}\n", e.name)).collect();
        self.git.stream(
            Some(request.as_bytes()),
            None,
            &mut |batch: &mut dyn Read| -> Result<()> {
                let mut reader = snapshot::ByteReader::new(batch);
                let mut zip = docx::ZipWriter::new(&mut *output);
                let mut buffer = vec![0u8; 64 * 1024];
                for item in &meta.entries {
                    let header = reader.header(8192).ok_or_else(|| Error::data(t!("history.legacyPartUnreadable")))?;
                    let fields: Vec<&str> = header.split(' ').collect();
                    let size_ok = fields.len() == 3
                        && fields[1] == "blob"
                        && crate::is_object_id(fields[0])
                        && fields[2].parse::<u64>().ok() == Some(item.size);
                    if !size_ok {
                        return Err(Error::data(t!("history.legacyPartMissing", name = item.name)));
                    }
                    let mut entry = zip.start_entry(&item.name)?;
                    let mut sha = Sha256::new();
                    let mut remaining = item.size;
                    while remaining > 0 {
                        let step = remaining.min(buffer.len() as u64) as usize;
                        reader
                            .read_exact(&mut buffer[..step])
                            .map_err(|_| Error::data(t!("history.legacyPartIncomplete", name = item.name)))?;
                        sha.update(&buffer[..step]);
                        zip.write_entry(&mut entry, &buffer[..step])?;
                        remaining -= step as u64;
                    }
                    zip.end_entry(entry)?;
                    if crate::hex(&sha.finalize()) != item.sha {
                        return Err(Error::data(t!("history.legacyPartChecksum", name = item.name)));
                    }
                    if reader.byte() != Some(b'\n') {
                        return Err(Error::data(t!("history.legacyPartIncomplete", name = item.name)));
                    }
                }
                zip.finish()?;
                if reader.byte().is_some() || docx::fingerprint(&meta.entries)? != meta.fingerprint {
                    return Err(Error::data(t!("history.legacyChecksum")));
                }
                Ok(())
            },
            &["cat-file", "--batch"],
        )
    }

    /// First streaming pass over the document: whole-file checksum and the chunk plan, without
    /// retaining chunk content in memory.
    pub fn plan_file(&self, path: &Path) -> Result<FileSnapshot> {
        self.ensure_repository()?;
        if crate::odt::is_odt(path) {
            crate::odt::validate_file(path)?;
        } else {
            docx::validate_file(path)?;
        }
        let format = self.object_format()?;
        let before = fsutil::stamp(path)?;
        let plan = snapshot::plan(&mut fsutil::open_shared(path)?, format)?;
        let after = fsutil::stamp(path)?;
        if after != before || plan.length != before.length {
            return Err(Error::invalid(t!("history.changedDuringCommit")));
        }
        Ok(FileSnapshot { plan, stamp: before })
    }

    /// Second pass: reads only the chunks Git does not have yet and streams them into
    /// fast-import. Verifying every imported blob id against the plan also detects the file
    /// changing mid-import.
    pub fn import_plan(&self, path: &Path, file: &FileSnapshot) -> Result<PreparedSnapshot> {
        let plan = &file.plan;
        let changed = || Error::invalid(t!("history.changedDuringCommit"));
        let missing = self.missing_chunk_indexes(&plan.objects)?;
        if !missing.is_empty() {
            let mut stream = fsutil::open_shared(path)?;
            if fsutil::stamp(path)? != file.stamp {
                return Err(changed());
            }
            let result = self.import_chunks(&plan.objects, &plan.sizes, &missing, &mut |target: &mut dyn Write, index| {
                stream.seek(SeekFrom::Start(plan.offsets[index]))?;
                let mut buffer = vec![0u8; plan.sizes[index]];
                stream.read_exact(&mut buffer).map_err(|_| changed())?;
                target.write_all(&buffer)?;
                Ok(())
            });
            if let Err(Error::Data(message)) = &result {
                if message.contains(crate::i18n::text("history.chunkWriteMismatch")) && fsutil::stamp(path).map(|s| s != file.stamp).unwrap_or(true) {
                    return Err(changed());
                }
            }
            result?;
        }
        self.store_manifest(&plan.objects, &plan.sizes, plan.length, &plan.checksum)
    }

    pub fn prepare_snapshot_file(&self, path: &Path) -> Result<PreparedSnapshot> {
        let file = self.plan_file(path)?;
        self.import_plan(path, &file)
    }

    fn missing_chunk_indexes(&self, objects: &[String]) -> Result<Vec<usize>> {
        let mut unique: Vec<(usize, &String)> = Vec::new();
        let mut seen = std::collections::HashSet::new();
        for (index, id) in objects.iter().enumerate() {
            if seen.insert(id) {
                unique.push((index, id));
            }
        }
        let request: String = unique.iter().map(|(_, id)| format!("{id}\n")).collect();
        let check = lines(&self.text_with(request.as_bytes(), None, &["cat-file", "--batch-check"])?);
        if check.len() != unique.len() {
            return Err(Error::data(t!("history.chunksUnconfirmed")));
        }
        Ok(unique
            .iter()
            .zip(&check)
            .filter(|((_, id), line)| **line == format!("{id} missing"))
            .map(|((index, _), _)| *index)
            .collect())
    }

    #[allow(clippy::type_complexity)]
    fn import_chunks(
        &self,
        objects: &[String],
        sizes: &[usize],
        missing: &[usize],
        write_chunk: &mut (dyn FnMut(&mut dyn Write, usize) -> Result<()> + Send),
    ) -> Result<()> {
        if missing.is_empty() {
            return Ok(());
        }
        let mut writer = |stream: &mut dyn Write| -> Result<()> {
            for (i, &index) in missing.iter().enumerate() {
                let mark = i + 1;
                stream.write_all(format!("blob\nmark :{mark}\ndata {}\n", sizes[index]).as_bytes())?;
                write_chunk(stream, index)?;
                stream.write_all(format!("\nget-mark :{mark}\n").as_bytes())?;
            }
            stream.write_all(b"done\n")?;
            Ok(())
        };
        let imported = self
            .git
            .invoke_with(Some(&mut writer), None, None, true, &["-c", "pack.threads=1", "fast-import", "--quiet", "--done"])?
            .text()?;
        let written = lines(&imported);
        let expected: Vec<&String> = missing.iter().map(|&i| &objects[i]).collect();
        if written.len() != expected.len() || written.iter().zip(&expected).any(|(a, b)| a != *b) {
            return Err(Error::data(t!("history.chunkWriteMismatch")));
        }
        Ok(())
    }

    fn store_manifest(&self, objects: &[String], sizes: &[usize], length: u64, checksum: &str) -> Result<PreparedSnapshot> {
        let manifest = snapshot::manifest(length, checksum, sizes, objects)?;
        let manifest_id = object_id(&self.text_with(&manifest, None, &["hash-object", "-w", "--no-filters", "--stdin"])?)?;
        let mut distinct: Vec<&String> = objects.iter().collect();
        distinct.sort();
        distinct.dedup();
        let entries: String = distinct.iter().map(|id| format!("100644 blob {id}\t{id}\n")).collect();
        let chunks_tree = object_id(&self.text_with(entries.as_bytes(), None, &["mktree"])?)?;
        let root_entries = format!(
            "040000 tree {chunks_tree}\t{}\n100644 blob {manifest_id}\t{}\n",
            snapshot::CHUNKS_FOLDER,
            snapshot::MANIFEST_FILE
        );
        let tree = object_id(&self.text_with(root_entries.as_bytes(), None, &["mktree"])?)?;
        Ok(PreparedSnapshot { tree, checksum: checksum.to_string() })
    }

    /// SHA-256 of the document stored in `revision`.
    pub fn snapshot_checksum(&self, revision: &str) -> Result<String> {
        let revision = object_id(revision)?;
        let stored = self.locate(&revision)?;
        if stored.kind == SnapshotKind::Chunked {
            return Ok(self.read_manifest(&stored)?.checksum);
        }
        let mut hashing = HashingWriter::default();
        self.extract_to(&revision, &mut hashing)?;
        Ok(hashing.finish())
    }

    /// Reads small ZIP members from `revision` without extracting the whole snapshot. For chunked
    /// snapshots, only the chunks covering the ZIP central directory and requested members are read.
    pub(crate) fn read_snapshot_members(&self, revision: &str, members: &[(&str, usize)]) -> Result<Vec<Option<Vec<u8>>>> {
        let revision = object_id(revision)?;
        let stored = self.locate(&revision)?;
        match stored.kind {
            SnapshotKind::Chunked => {
                let manifest = self.read_manifest(&stored)?;
                let mut reader = ChunkedSnapshotReader::new(self, &revision, manifest);
                read_zip_members(&mut reader, members)
            }
            SnapshotKind::Expanded => {
                let text = String::from_utf8(self.read_small_blob(&stored, META_LIMIT)?)
                    .map_err(|_| Error::data(t!("docx.badMeta")))?;
                let meta = docx::parse_meta(&text)?;
                let mut out = Vec::with_capacity(members.len());
                for &(name, limit) in members {
                    let found = meta
                        .entries
                        .iter()
                        .find(|entry| entry.name.eq_ignore_ascii_case(name) && entry.size <= limit as u64);
                    let content = match found {
                        Some(entry) => {
                            let spec = format!("{revision}:{}", entry.name);
                            let bytes = self.run(None, None, &["cat-file", "blob", &spec])?.stdout;
                            (bytes.len() as u64 == entry.size).then_some(bytes)
                        }
                        None => None,
                    };
                    out.push(content);
                }
                Ok(out)
            }
            SnapshotKind::Whole => {
                const MAX_WHOLE_INSPECT: u64 = 64 * 1024 * 1024;
                if stored.size > MAX_WHOLE_INSPECT {
                    return Ok(vec![None; members.len()]);
                }
                let bytes = self.read_small_blob(&stored, MAX_WHOLE_INSPECT)?;
                let mut cursor = std::io::Cursor::new(bytes);
                read_zip_members(&mut cursor, members)
            }
        }
    }

    // ---- commits -----------------------------------------------------------------------------

    /// Commits the file at `path`; returns `None` when it equals the expected head (no-op).
    #[allow(clippy::too_many_arguments)]
    pub fn commit_file(
        &self,
        path: &Path,
        message: &str,
        author: &str,
        expected_head: Option<&str>,
        branch: Option<&str>,
        source_branch: Option<&str>,
        source_tip: Option<&str>,
    ) -> Result<Option<String>> {
        let branch = self.verify_commit_state(message, expected_head, branch, source_branch, source_tip)?;
        let file = self.plan_file(path)?;
        if source_branch.is_none() {
            if let Some(head) = expected_head {
                if file.plan.checksum == self.snapshot_checksum(head)? {
                    return Ok(None);
                }
            }
        }
        let prepared = self.import_plan(path, &file)?;
        self.finish_commit(&prepared, message, author, expected_head, &branch, source_branch, source_tip).map(Some)
    }

    /// Commits an already-prepared snapshot without reading the document again. Callers must hold
    /// the repository lock.
    #[allow(clippy::too_many_arguments)]
    pub fn commit_prepared(
        &self,
        prepared: &PreparedSnapshot,
        message: &str,
        author: &str,
        expected_head: Option<&str>,
        branch: Option<&str>,
        source_branch: Option<&str>,
        source_tip: Option<&str>,
    ) -> Result<Option<String>> {
        let branch = self.verify_commit_state(message, expected_head, branch, source_branch, source_tip)?;
        if source_branch.is_none() {
            if let Some(head) = expected_head {
                if prepared.checksum == self.snapshot_checksum(head)? {
                    return Ok(None);
                }
            }
        }
        self.finish_commit(prepared, message, author, expected_head, &branch, source_branch, source_tip).map(Some)
    }

    fn verify_commit_state(
        &self,
        message: &str,
        expected_head: Option<&str>,
        branch: Option<&str>,
        source_branch: Option<&str>,
        source_tip: Option<&str>,
    ) -> Result<String> {
        if message.trim().is_empty() || message.contains('\0') {
            return Err(Error::invalid(t!("history.badMessage")));
        }
        self.ensure_repository()?;
        let branch = match branch {
            Some(branch) => branch.to_string(),
            None => self.active_branch()?,
        };
        let stale = self.active_branch()? != branch
            || self.branch_tip(&branch)?.as_deref() != expected_head
            || match source_branch {
                Some(source) => source == branch || self.branch_tip(source)?.as_deref() != source_tip,
                None => false,
            };
        if stale {
            return Err(Error::invalid(t!("history.stale")));
        }
        Ok(branch)
    }

    #[allow(clippy::too_many_arguments)]
    fn finish_commit(
        &self,
        prepared: &PreparedSnapshot,
        message: &str,
        author: &str,
        expected_head: Option<&str>,
        branch: &str,
        source_branch: Option<&str>,
        source_tip: Option<&str>,
    ) -> Result<String> {
        let reference = self.local_ref(branch)?;
        let tree = self.commit_tree(&object_id(&prepared.tree)?)?;
        let mut args: Vec<String> = vec!["commit-tree".into(), tree];
        if let Some(head) = expected_head {
            args.extend(["-p".into(), object_id(head)?]);
        }
        if source_branch.is_some() {
            let source_tip = source_tip.ok_or_else(|| Error::invalid(t!("history.sourceMerged")))?;
            match expected_head {
                Some(head) if !self.is_ancestor(source_tip, head)? => {}
                _ => return Err(Error::invalid(t!("history.sourceMerged"))),
            }
            args.extend(["-p".into(), object_id(source_tip)?]);
        }
        args.extend(["-F".into(), "-".into()]);
        let mut identity = normalize_identity(author);
        if identity.is_empty() {
            identity = "WordGit".into();
        }
        let argv: Vec<&str> = args.iter().map(String::as_str).collect();
        let commit = object_id(&self.text_with(format!("{}\n", message.trim()).as_bytes(), Some(&identity), &argv)?)?;
        let old = expected_head.map(str::to_string).unwrap_or_else(|| "0".repeat(commit.len()));
        let mut operations = vec![format!("update {reference} {commit} {old}")];
        if let (Some(source), Some(tip)) = (source_branch, source_tip) {
            operations.push(format!("verify {} {}", self.storage_ref(source)?, object_id(tip)?));
        }
        self.ref_transaction(Some(&identity), &operations)?;
        if self.file.is_some() && expected_head.is_none() {
            self.ensure_file_head(branch)?;
        }
        self.notify_commit();
        Ok(commit)
    }

    /// A project document's HEAD appears with its first commit.
    pub(crate) fn ensure_file_head(&self, branch: &str) -> Result<()> {
        let head_ref = self.head_ref();
        if self.invoke(None, None, &["symbolic-ref", "-q", &head_ref])?.code == 1 {
            self.run(None, None, &["symbolic-ref", &head_ref, &self.local_ref(branch)?])?;
        }
        Ok(())
    }

    /// The root tree a commit records: the snapshot, plus the document's path for a project file.
    fn commit_tree(&self, tree: &str) -> Result<String> {
        let Some(file) = &self.file else { return object_id(tree) };
        validate_project_path(&file.path)?;
        let listing = self.invoke(None, None, &["ls-tree", "-z", &object_id(tree)?])?.checked()?.stdout;
        let mut entries: Vec<u8> = Vec::new();
        for entry in listing.split(|b| *b == 0).filter(|e| !e.is_empty()) {
            if !entry.ends_with(format!("\t{PATH_FILE}").as_bytes()) {
                entries.extend_from_slice(entry);
                entries.push(0);
            }
        }
        let blob = object_id(&self.text_with(file.path.as_bytes(), None, &["hash-object", "-w", "--no-filters", "--stdin"])?)?;
        entries.extend_from_slice(format!("100644 blob {blob}\t{PATH_FILE}\0").as_bytes());
        object_id(&self.text_with(&entries, None, &["mktree", "-z"])?)
    }

    /// The project path recorded in `revision`, if it is a project document's commit.
    pub fn recorded_path(&self, revision: &str) -> Result<Option<String>> {
        let spec = format!("{}:{PATH_FILE}", object_id(revision)?);
        let check = self.text_with(format!("{spec}\n").as_bytes(), None, &["cat-file", "--batch-check"])?;
        let fields: Vec<&str> = check.split(' ').collect();
        if fields.len() != 3 || fields[1] != "blob" || !crate::is_object_id(fields[0]) {
            return Ok(None);
        }
        let stored = StoredSnapshot { kind: SnapshotKind::Whole, object: fields[0].into(), size: fields[2].parse().unwrap_or(u64::MAX) };
        let bytes = self.read_small_blob(&stored, PATH_LIMIT)?;
        let path = String::from_utf8(bytes).map_err(|_| Error::data(t!("history.badRecordedPath")))?;
        validate_project_path(&path)?;
        Ok(Some(path))
    }

    fn notify_commit(&self) {
        if let Some(hook) = &self.commit_created {
            hook(&self.root);
        }
    }
}

/// Removes characters Git rejects in identities.
pub fn sanitize_identity(name: &str) -> String {
    name.chars().filter(|&c| c != '<' && c != '>' && (c as u32) >= 0x20).collect::<String>().trim().to_string()
}

/// A commit author as `Name` or `Name <email>` (the configured signature). Both parts are
/// sanitized; an email without a name is dropped, since Git needs a name.
pub fn normalize_identity(author: &str) -> String {
    let (name, email) = split_identity(author);
    let name = sanitize_identity(name);
    let email = email.map(sanitize_identity).unwrap_or_default();
    if name.is_empty() || email.is_empty() || email.chars().any(char::is_whitespace) {
        name
    } else {
        format!("{name} <{email}>")
    }
}

/// `Name <email>` → (`Name`, Some(`email`)); anything else → (whole, None).
pub fn split_identity(author: &str) -> (&str, Option<&str>) {
    let trimmed = author.trim();
    if let Some(rest) = trimmed.strip_suffix('>') {
        if let Some(open) = rest.rfind('<') {
            return (rest[..open].trim(), Some(rest[open + 1..].trim()));
        }
    }
    (trimmed, None)
}

/// Validates a local branch name and returns its full reference. Branch names must also be valid
/// file names on Windows, because collaborators may use the Windows add-in.
pub fn branch_ref(branch: &str) -> Result<String> {
    let invalid = || Error::invalid(t!("history.badBranchName"));
    if branch.trim().is_empty()
        || branch.encode_utf16().count() > 150
        || branch.chars().any(|c| c.is_whitespace() || c.is_control() || "~^:?*[\\\"<>|".contains(c))
    {
        return Err(invalid());
    }
    for segment in branch.split('/') {
        let stem = segment.split('.').next().unwrap_or("");
        if segment.ends_with('.') || RESERVED_NAMES.contains(&upper_invariant(stem).as_str()) {
            return Err(Error::invalid(t!("history.reservedBranchName")));
        }
    }
    Ok(format!("{HEADS}{branch}"))
}

/// Why a review branch name would clash with existing branches (also as a Git ref directory).
pub fn review_branch_conflict(name: &str, branches: &[String]) -> Option<String> {
    let lower = name.to_lowercase();
    branches
        .iter()
        .find(|branch| {
            let other = branch.to_lowercase();
            other == lower || lower.starts_with(&format!("{other}/")) || other.starts_with(&format!("{lower}/"))
        })
        .map(|conflict| t!("history.reviewBranchConflict", name, conflict))
}

/// A file id: one ref-safe segment `<name>-<4 hex digits>`.
pub fn validate_file_id(id: &str) -> Result<()> {
    let invalid = || Error::data(t!("history.badFileId", id));
    let (name, suffix) = id.rsplit_once('-').ok_or_else(invalid)?;
    if name.is_empty() || id.contains('/') || suffix.len() != 4 || !suffix.bytes().all(|b| b.is_ascii_hexdigit() && !b.is_ascii_uppercase()) {
        return Err(invalid());
    }
    branch_ref(id).map_err(|_| invalid())?;
    if id.starts_with('.') || id.ends_with(".lock") || id.contains("..") || id.contains("@{") {
        return Err(invalid());
    }
    Ok(())
}

/// A readable, ref-safe id for a new project file: its file name plus a random suffix, so two
/// collaborators adding files with the same name never share a ref namespace.
pub fn new_file_id(path: &str) -> String {
    let stem = path.rsplit('/').next().unwrap_or(path);
    let stem = stem.strip_suffix(".docx").or_else(|| stem.strip_suffix(".DOCX")).unwrap_or(stem);
    let mut name = String::new();
    for c in stem.chars() {
        let bad = c.is_whitespace() || c.is_control() || "~^:?*[\\\"<>|/@{}.".contains(c);
        if bad {
            if !name.ends_with('-') {
                name.push('-');
            }
        } else {
            name.push(c);
        }
        if name.chars().count() >= 40 {
            break;
        }
    }
    let name = name.trim_matches('-');
    let name = if name.is_empty() { "doc" } else { name };
    let id = format!("{name}-{}", &crate::random_hex(2));
    if validate_file_id(&id).is_ok() {
        id
    } else {
        format!("doc-{}", crate::random_hex(2))
    }
}

/// A document path inside a project: relative, `/`-separated, a `.docx` file name, and no part
/// that could leave the project folder or is invalid on Windows. Checked again whenever a path
/// comes from a remote, because a collaborator's history decides where a clone writes files.
pub fn validate_project_path(path: &str) -> Result<()> {
    let invalid = || Error::data(t!("history.badProjectPath", path));
    if path.is_empty()
        || path.len() > 1024
        || path.starts_with('/')
        || path.ends_with('/')
        || !path.to_ascii_lowercase().ends_with(".docx")
        || path.chars().any(|c| c.is_control() || "\\:*?\"<>|".contains(c))
    {
        return Err(invalid());
    }
    for segment in path.split('/') {
        let stem = segment.split('.').next().unwrap_or("");
        if segment.is_empty()
            || segment == "."
            || segment == ".."
            || segment.ends_with('.')
            || segment.ends_with(' ')
            || RESERVED_NAMES.contains(&upper_invariant(stem.trim_end()).as_str())
        {
            return Err(invalid());
        }
    }
    Ok(())
}

fn copy_exactly(input: &mut dyn Read, output: &mut dyn Write, size: u64) -> Result<()> {
    let mut buffer = vec![0u8; 64 * 1024];
    let mut remaining = size;
    while remaining > 0 {
        let want = remaining.min(buffer.len() as u64) as usize;
        let count = input.read(&mut buffer[..want])?;
        if count == 0 {
            return Err(Error::data(t!("history.extractIncomplete")));
        }
        output.write_all(&buffer[..count])?;
        remaining -= count as u64;
    }
    let mut extra = [0u8; 1];
    if input.read(&mut extra)? > 0 {
        return Err(Error::data(t!("history.extractLength")));
    }
    Ok(())
}

pub(crate) fn lines(text: &str) -> Vec<String> {
    text.split(['\r', '\n']).filter(|l| !l.is_empty()).map(str::to_string).collect()
}

/// Write-only sink computing the SHA-256 of everything written.
#[derive(Default)]
pub struct HashingWriter {
    sha: Sha256,
}

impl HashingWriter {
    pub fn finish(self) -> String {
        crate::hex(&self.sha.finalize())
    }
}

impl Write for HashingWriter {
    fn write(&mut self, buffer: &[u8]) -> std::io::Result<usize> {
        self.sha.update(buffer);
        Ok(buffer.len())
    }
    fn flush(&mut self) -> std::io::Result<()> {
        Ok(())
    }
}

/// Random-access reader over a chunked snapshot that fetches only the chunks actually touched.
struct ChunkedSnapshotReader<'a> {
    repo: &'a Repo,
    revision: &'a str,
    manifest: DocumentSnapshot,
    starts: Vec<u64>,
    pos: u64,
    cache: std::collections::HashMap<usize, Vec<u8>>,
}

impl<'a> ChunkedSnapshotReader<'a> {
    fn new(repo: &'a Repo, revision: &'a str, manifest: DocumentSnapshot) -> Self {
        let mut starts = Vec::with_capacity(manifest.sizes.len());
        let mut offset = 0u64;
        for &size in &manifest.sizes {
            starts.push(offset);
            offset += size as u64;
        }
        Self { repo, revision, manifest, starts, pos: 0, cache: std::collections::HashMap::new() }
    }

    fn chunk(&mut self, index: usize) -> std::io::Result<&[u8]> {
        if !self.cache.contains_key(&index) {
            let spec = format!("{}:{}/{}", self.revision, snapshot::CHUNKS_FOLDER, self.manifest.objects[index]);
            let bytes = self
                .repo
                .run(None, None, &["cat-file", "blob", &spec])
                .map_err(|error| std::io::Error::other(error.to_string()))?
                .stdout;
            if bytes.len() != self.manifest.sizes[index] {
                return Err(std::io::Error::new(std::io::ErrorKind::InvalidData, "snapshot chunk size mismatch"));
            }
            self.cache.insert(index, bytes);
        }
        Ok(self.cache[&index].as_slice())
    }
}

impl Seek for ChunkedSnapshotReader<'_> {
    fn seek(&mut self, pos: SeekFrom) -> std::io::Result<u64> {
        let next = match pos {
            SeekFrom::Start(offset) => Some(offset),
            SeekFrom::End(delta) => self.manifest.length.checked_add_signed(delta),
            SeekFrom::Current(delta) => self.pos.checked_add_signed(delta),
        };
        let Some(target) = next else {
            return Err(std::io::Error::new(std::io::ErrorKind::InvalidInput, "invalid seek to a negative or overflowing position"));
        };
        self.pos = target;
        Ok(self.pos)
    }
}

impl Read for ChunkedSnapshotReader<'_> {
    fn read(&mut self, buf: &mut [u8]) -> std::io::Result<usize> {
        if buf.is_empty() || self.pos >= self.manifest.length || self.starts.is_empty() {
            return Ok(0);
        }
        let index = self.starts.partition_point(|&start| start <= self.pos).saturating_sub(1);
        let in_chunk = (self.pos - self.starts[index]) as usize;
        let chunk = self.chunk(index)?;
        let available = chunk.len().saturating_sub(in_chunk);
        let take = buf.len().min(available);
        buf[..take].copy_from_slice(&chunk[in_chunk..in_chunk + take]);
        self.pos += take as u64;
        Ok(take)
    }
}

fn read_zip_members<R: Read + Seek>(stream: &mut R, members: &[(&str, usize)]) -> Result<Vec<Option<Vec<u8>>>> {
    let entries = crate::zipread::read_central_directory(stream).map_err(|_| Error::data(t!("docx.notDocx")))?;
    let mut out = Vec::with_capacity(members.len());
    for &(name, limit) in members {
        let content = entries
            .iter()
            .find(|entry| {
                entry.name.eq_ignore_ascii_case(name)
                    && entry.compressed_size <= limit as u64
                    && entry.uncompressed_size <= limit as u64
            })
            .and_then(|entry| crate::diff::read_zip_member(stream, entry, limit).ok());
        out.push(content);
    }
    Ok(out)
}

/// Restores `revision` to `path`. The target only appears once the version has been fully
/// verified, so a failed restore never leaves a truncated document under the chosen name.
pub fn extract_to_file(repo: &Repo, revision: &str, path: &Path) -> Result<()> {
    if path.exists() {
        return Err(Error::invalid(t!("history.targetExists", path = path.display())));
    }
    let temporary = fsutil::sibling(path, &format!(".{}.wordgit-tmp", crate::random_hex(4)));
    let result = (|| -> Result<()> {
        let mut file = std::fs::OpenOptions::new().write(true).create_new(true).open(&temporary)?;
        repo.extract_to(revision, &mut file)?;
        file.sync_all()?;
        drop(file);
        if path.exists() {
            return Err(Error::invalid(t!("history.targetExists", path = path.display())));
        }
        std::fs::rename(&temporary, path)?;
        fsutil::sync_parent(path);
        Ok(())
    })();
    fsutil::try_remove(&temporary);
    result
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn branch_names() {
        assert_eq!(branch_ref("review/老师").unwrap(), "refs/heads/review/老师");
        assert!(branch_ref("a b").is_err());
        assert!(branch_ref("con").is_err());
        assert!(branch_ref("x/com1.txt").is_err());
        assert!(branch_ref("end.").is_err());
    }

    fn scoped(file: Option<FileScope>) -> Repo {
        let repo = Repo::open(PathBuf::from("unused.git"), Some(Path::new("git")), None).unwrap();
        match file {
            Some(file) => repo.with_file(file).unwrap(),
            None => repo,
        }
    }

    #[test]
    fn ref_scopes() {
        let review = format!("{REVIEW_ARCHIVE_PREFIX}{}", "a".repeat(40));
        let root = scoped(None);
        assert_eq!(root.storage_ref("main").unwrap(), "refs/heads/main");
        assert_eq!(root.storage_ref("refs/remotes/origin/main").unwrap(), "refs/remotes/origin/main");
        assert_eq!(root.storage_ref(&review).unwrap(), review);
        assert_eq!(root.head_ref(), "HEAD");

        let file = scoped(Some(FileScope { id: "方案书-3fa2".into(), path: "策划/方案书.docx".into() }));
        assert_eq!(file.storage_ref("review/老师").unwrap(), "refs/heads/方案书-3fa2/review/老师");
        assert_eq!(file.storage_ref("refs/remotes/origin/main").unwrap(), "refs/remotes/origin/方案书-3fa2/main");
        assert_eq!(file.storage_ref(&review).unwrap(), format!("refs/wordgit/files/方案书-3fa2/reviews/{}", "a".repeat(40)));
        assert_eq!(file.head_ref(), "refs/wordgit/files/方案书-3fa2/HEAD");
        assert_eq!(file.display_ref("refs/remotes/origin/方案书-3fa2/dev").as_deref(), Some("refs/remotes/origin/dev"));
        assert_eq!(file.display_ref("refs/heads/其他-0000/main"), None);
        assert_eq!(root.tag_ref("一审送审").unwrap(), "refs/tags/一审送审");
        assert_eq!(file.tag_ref("一审送审").unwrap(), "refs/wordgit/files/方案书-3fa2/tags/一审送审");
        assert_eq!(file.display_ref("refs/wordgit/files/方案书-3fa2/tags/一审送审").as_deref(), Some("refs/tags/一审送审"));
        assert_eq!(file.display_ref("refs/wordgit/files/其他-0000/tags/一审送审"), None);
        assert!(file.storage_ref("a b").is_err());
    }

    #[test]
    fn file_ids_and_paths() {
        for path in ["策划/方案 书.docx", "a.b.docx", "CON.docx", "  .docx", "~^:.docx", &format!("{}.docx", "长".repeat(80))] {
            let id = new_file_id(path);
            validate_file_id(&id).unwrap();
            assert!(branch_ref(&format!("{id}/main")).is_ok(), "{id}");
        }
        assert!(new_file_id("策划/方案 书.docx").starts_with("方案-书-"));
        assert!(validate_file_id("x/y-0000").is_err());
        assert!(validate_file_id("x-00000").is_err());
        assert!(validate_file_id("x-ABCD").is_err());
        assert!(validate_project_path("策划/方案书.docx").is_ok());
        for bad in ["", "/a.docx", "a/../b.docx", "../a.docx", "a\\b.docx", "C:/a.docx", "a/./b.docx", "a.doc", "con.docx", "a /b.docx", "a./b.docx", "a//b.docx"] {
            assert!(validate_project_path(bad).is_err(), "{bad} should be rejected");
        }
    }

    #[test]
    fn review_conflicts() {
        let branches = vec!["main".to_string(), "review".to_string()];
        assert!(review_branch_conflict("Main", &branches).is_some());
        assert!(review_branch_conflict("review/x", &branches).is_some());
        assert!(review_branch_conflict("review-2", &branches).is_none());
    }

    #[test]
    fn identities() {
        assert_eq!(sanitize_identity(" <张三>\n "), "张三");
        assert_eq!(normalize_identity("张三 <zhang@example.com>"), "张三 <zhang@example.com>");
        assert_eq!(normalize_identity(" <zhang@example.com>"), "");
        assert_eq!(normalize_identity("张三 <bad mail>"), "张三");
        assert_eq!(normalize_identity("张三"), "张三");
    }

    #[test]
    fn invariant_upper_case() {
        assert_eq!(upper_invariant("c:\\users\\straße\\ä.docx"), "C:\\USERS\\STRAßE\\Ä.DOCX");
    }
}
