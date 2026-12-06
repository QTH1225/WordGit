//! Remote collaboration: one `origin` per document history, hosted on GitHub, Gitee or a
//! self-hosted Git server.
//!
//! Fetches never prune and archive force-pushed-away tips under `refs/wordgit/remote-backup/`,
//! so a collaborator rewriting history cannot make already-fetched versions disappear.

use crate::fsutil;
use crate::git::{Git, NETWORK_IDLE_TIMEOUT, NULL_DEVICE};
use crate::history::{branch_ref, lines, Repo, HEADS};
use crate::{docx, object_id, Error, Result};
use serde::Serialize;
use std::collections::BTreeMap;
use std::path::{Path, PathBuf};
use std::sync::atomic::AtomicBool;

pub const REMOTE_PREFIX: &str = "refs/remotes/origin/";
pub(crate) const BACKUP_ROOT: &str = "refs/wordgit/remote-backup/";
/// A run of timestamped backups protects against remote history rewrites; the cap prevents
/// unbounded growth.
const BACKUP_RETENTION: usize = 20;
/// Well-known hosts whose repository addresses are always `owner/name`.
const HOSTS: [&str; 2] = ["github.com", "gitee.com"];

#[derive(Clone, Debug, Default, Serialize)]
pub struct RemoteState {
    pub url: Option<String>,
    pub local_branch: String,
    pub remote_branch: String,
    pub remote_reference: String,
    pub local_tip: Option<String>,
    pub remote_tip: Option<String>,
    pub ahead: usize,
    pub behind: usize,
    pub unrelated: bool,
    pub linked: bool,
    pub caption: String,
}

impl RemoteState {
    pub fn finish(mut self) -> Self {
        self.linked = self.url.as_deref().is_some_and(|u| !u.is_empty());
        self.caption = if !self.linked {
            t!("remote.notLinked")
        } else if self.remote_tip.is_none() {
            t!("remote.notFetched", branch = self.remote_branch)
        } else if self.unrelated {
            t!("remote.unrelated", branch = self.remote_branch)
        } else {
            t!("remote.aheadBehind", branch = self.remote_branch, ahead = self.ahead, behind = self.behind)
        };
        self
    }
}

/// `refs/remotes/origin/x` → `origin/x`.
pub fn reference_label(reference: &str) -> String {
    if reference.starts_with(crate::history::REVIEW_ARCHIVE_PREFIX) {
        return t!("remote.reviewLabel");
    }
    match reference.strip_prefix(REMOTE_PREFIX) {
        Some(rest) => format!("origin/{rest}"),
        None => reference.to_string(),
    }
}

/// Accepts plain HTTP(S) or SSH repository addresses on GitHub, Gitee or a self-hosted server
/// (Gitea, GitLab, …) and returns the canonical form. Credentials, queries, fragments, escapes
/// and anything that could be read as a command-line option are refused. GitHub and Gitee keep
/// their strict `owner/name` shape; other hosts may use nested groups. `allow_local` admits an
/// existing local directory (tests and offline collaboration).
pub fn normalize_remote_url(url: &str, allow_local: bool) -> Result<String> {
    let url = url.trim();
    if allow_local {
        let path = Path::new(url);
        if path.is_absolute() && path.is_dir() {
            return Ok(fsutil::full_path(path).to_string_lossy().into_owned());
        }
    }
    parse_remote(url).ok_or_else(|| Error::invalid(t!("remote.badUrl")))
}

fn parse_remote(url: &str) -> Option<String> {
    let lower = url.to_ascii_lowercase();
    let scheme = ["https://", "http://", "ssh://"].into_iter().find(|s| lower.starts_with(s));
    let (scheme, user, raw_host, port, path) = match scheme {
        Some(scheme) => {
            let rest = &url[scheme.len()..];
            let (authority, path) = rest.split_once('/')?;
            let (user, host_port) = match authority.split_once('@') {
                Some((user, host_port)) => (Some(user), host_port),
                None => (None, authority),
            };
            // HTTP(S) never carries an account in the address (it would be stored in plain text);
            // SSH always names the login user.
            if (scheme == "ssh://") != user.is_some() {
                return None;
            }
            let (host, port) = if let Some(after_open) = host_port.strip_prefix('[') {
                let (addr, after_close) = after_open.split_once(']')?;
                let port = if after_close.is_empty() {
                    None
                } else {
                    Some(after_close.strip_prefix(':')?)
                };
                (format!("[{addr}]"), port)
            } else {
                match host_port.split_once(':') {
                    Some((host, port)) => (host.to_string(), Some(port)),
                    None => (host_port.to_string(), None),
                }
            };
            (scheme, user, host, port, path)
        }
        None => {
            // scp-like `user@host:path` or `user@[ipv6]:path`.
            let (user, rest) = url.split_once('@')?;
            let (host, path) = if let Some(after_open) = rest.strip_prefix('[') {
                let (addr, after_close) = after_open.split_once("]:")?;
                (format!("[{addr}]"), after_close)
            } else {
                let (host, path) = rest.split_once(':')?;
                (host.to_string(), path)
            };
            ("", Some(user), host, None, path)
        }
    };
    let host = canonical_host(&raw_host)?;
    let is_ipv6 = host.starts_with('[');
    if user.is_some_and(|u| !valid_segment(u)) {
        return None;
    }
    let port = match port {
        Some(text) => {
            if text.is_empty() || text.len() > 5 || !text.bytes().all(|b| b.is_ascii_digit()) {
                return None;
            }
            match text.parse::<u16>().ok()? {
                0 => return None,
                number => Some(number),
            }
        }
        None => None,
    };
    let path = path.strip_suffix('/').unwrap_or(path);
    let path = if path.to_ascii_lowercase().ends_with(".git") { &path[..path.len() - 4] } else { path };
    let segments: Vec<&str> = path.split('/').collect();
    let hosted = HOSTS.contains(&host.as_str());
    let shape_ok = if hosted { segments.len() == 2 } else { (1..=16).contains(&segments.len()) };
    if !shape_ok || !segments.iter().all(|s| valid_segment(s)) {
        return None;
    }
    let path = segments.join("/");
    let port = port.map(|p| format!(":{p}")).unwrap_or_default();
    Some(match (scheme, user) {
        ("https://" | "http://", _) => format!("{scheme}{host}{port}/{path}.git"),
        (_, Some(user)) if port.is_empty() && !is_ipv6 => format!("{user}@{host}:{path}.git"),
        (_, Some(user)) => format!("ssh://{user}@{host}{port}/{path}.git"),
        (_, None) => return None,
    })
}

/// Validates and canonicalizes a DNS name, IPv4 address, or bracketed IPv6 literal (`[::1]`).
fn canonical_host(raw: &str) -> Option<String> {
    if let Some(inner) = raw.strip_prefix('[').and_then(|s| s.strip_suffix(']')) {
        let addr = inner.parse::<std::net::Ipv6Addr>().ok()?;
        return Some(format!("[{addr}]"));
    }
    let host = raw.to_ascii_lowercase();
    valid_host(&host).then_some(host)
}

/// A DNS name or IPv4 address: dot-separated labels of letters, digits and inner hyphens.
fn valid_host(host: &str) -> bool {
    !host.is_empty()
        && host.len() <= 253
        && host.split('.').all(|label| {
            !label.is_empty()
                && label.len() <= 63
                && !label.starts_with('-')
                && !label.ends_with('-')
                && label.bytes().all(|b| b.is_ascii_alphanumeric() || b == b'-')
        })
}

/// A path segment or user name: no traversal, no leading `-` (option injection), no escapes.
fn valid_segment(segment: &str) -> bool {
    !segment.is_empty()
        && segment != "."
        && segment != ".."
        && !segment.starts_with('-')
        && segment.chars().all(|c| c.is_ascii_alphanumeric() || "_.-".contains(c))
}

impl Repo {
    fn config_value(&self, key: &str) -> Result<Option<String>> {
        if !self.exists() {
            return Ok(None);
        }
        let result = self.invoke(None, None, &["config", "--local", "--get", key])?;
        if result.code == 1 {
            return Ok(None);
        }
        Ok(Some(result.text()?))
    }

    pub fn remote_url(&self) -> Result<Option<String>> {
        self.config_value("remote.origin.url")
    }

    /// Links the repository (for a project document: the whole project) to `url`. The current
    /// document's branch tracks `remote_branch`.
    pub fn configure_remote(&self, url: &str, remote_branch: &str, allow_local: bool) -> Result<()> {
        let url = normalize_remote_url(url, allow_local)?;
        let reference = self.local_ref(remote_branch)?;
        self.ensure_repository()?;
        self.run(None, None, &["check-ref-format", &reference])?;
        let old = self.remote_url()?;
        if let Some(old) = &old {
            let same = normalize_remote_url(old, allow_local).map(|o| o.eq_ignore_ascii_case(&url)).unwrap_or(false);
            if !same {
                let previous = self.tracking_tips()?;
                self.archive_tips(&previous)?;
                self.clean_remote_backups()?;
                if !previous.is_empty() {
                    let operations: Vec<String> =
                        previous.iter().map(|(reference, tip)| format!("delete {reference} {tip}")).collect();
                    self.ref_transaction(None, &operations)?;
                }
                self.run(None, None, &["config", "--local", "--add", "wordgit.previousRemote", old])?;
                self.run(None, None, &["remote", "set-url", "origin", &url])?;
            }
        } else {
            self.run(None, None, &["remote", "add", "origin", &url])?;
        }
        self.run(None, None, &["config", "--local", "remote.origin.fetch", "+refs/heads/*:refs/remotes/origin/*"])?;
        // A branch tracks the remote branch of the same name unless configured otherwise. Only a
        // different name is written, so a project document not yet committed leaves no setting.
        let active = self.active_branch()?;
        let key = format!("branch.{}.merge", self.upstream_key(&active)?);
        if active == remote_branch {
            let unset = self.invoke(None, None, &["config", "--local", "--unset-all", &key])?;
            if unset.code != 5 {
                unset.checked()?;
            }
        } else {
            self.run(None, None, &["config", "--local", &key, &reference])?;
        }
        Ok(())
    }

    /// `branch.<key>.merge` names the upstream of a local branch.
    fn upstream_key(&self, branch: &str) -> Result<String> {
        Ok(self.local_ref(branch)?[HEADS.len()..].to_string())
    }

    /// Every remote-tracking ref of the repository (all project documents) and its tip.
    pub(crate) fn tracking_tips(&self) -> Result<BTreeMap<String, String>> {
        let mut tips = BTreeMap::new();
        if !self.exists() {
            return Ok(tips);
        }
        let head = format!("{REMOTE_PREFIX}HEAD");
        for line in lines(&self.text(&["for-each-ref", "--format=%(objectname) %(refname)", REMOTE_PREFIX])?) {
            let (tip, reference) = line.split_once(' ').ok_or_else(|| Error::data(t!("remote.badTrackingBranches")))?;
            if reference != head {
                tips.insert(reference.to_string(), object_id(tip)?);
            }
        }
        Ok(tips)
    }

    /// This document's remote-tracking branches, as `refs/remotes/origin/<branch>`.
    pub fn remote_branches(&self) -> Result<Vec<String>> {
        if self.remote_url()?.is_none() {
            return Ok(Vec::new());
        }
        let prefix = self.tracking_prefix();
        Ok(self
            .tracking_tips()?
            .into_keys()
            .filter_map(|reference| reference.strip_prefix(&prefix).map(|name| format!("{REMOTE_PREFIX}{name}")))
            .collect())
    }

    pub fn sync_state(&self) -> Result<RemoteState> {
        let local = self.active_branch()?;
        let merge = self.config_value(&format!("branch.{}.merge", self.upstream_key(&local)?))?;
        let heads = self.heads();
        let branch = merge.as_deref().and_then(|m| m.strip_prefix(&heads)).unwrap_or(&local).to_string();
        let mut state = RemoteState {
            url: self.remote_url()?,
            local_tip: self.branch_tip(&local)?,
            remote_reference: format!("{REMOTE_PREFIX}{branch}"),
            local_branch: local,
            remote_branch: branch,
            ..Default::default()
        };
        if state.url.is_some() {
            state.remote_tip = self.branch_tip(&state.remote_reference)?;
        }
        self.complete_sync_state(state)
    }

    pub(crate) fn complete_sync_state(&self, mut state: RemoteState) -> Result<RemoteState> {
        let (Some(local), Some(remote)) = (state.local_tip.clone(), state.remote_tip.clone()) else {
            return Ok(state.finish());
        };
        if state.url.is_none() || local == remote {
            return Ok(state.finish());
        }
        let counts = self.text(&["rev-list", "--left-right", "--count", &format!("{local}...{remote}")])?;
        let mut numbers = counts.split_whitespace().map(|n| n.parse::<usize>().unwrap_or(0));
        state.ahead = numbers.next().unwrap_or(0);
        state.behind = numbers.next().unwrap_or(0);
        if state.ahead > 0 && state.behind > 0 {
            let common = self.invoke(None, None, &["merge-base", &local, &remote])?;
            if common.code == 1 {
                state.unrelated = true;
            } else {
                object_id(&common.text()?)?;
            }
        }
        Ok(state.finish())
    }

    fn archive_tips(&self, tips: &BTreeMap<String, String>) -> Result<()> {
        if tips.is_empty() {
            return Ok(());
        }
        let prefix = format!(
            "{BACKUP_ROOT}{}-{}/",
            crate::paths::compact_utc(crate::paths::now_seconds()),
            crate::random_hex(3)
        );
        let operations: Vec<String> = tips
            .iter()
            .map(|(reference, tip)| Ok(format!("create {prefix}{} {}", &reference[REMOTE_PREFIX.len()..], object_id(tip)?)))
            .collect::<Result<_>>()?;
        self.ref_transaction(None, &operations)
    }

    fn backup_refs(&self) -> Result<Vec<String>> {
        Ok(lines(&self.text(&["for-each-ref", "--format=%(refname)", BACKUP_ROOT])?))
    }

    pub fn remote_backup_namespaces(&self) -> Result<Vec<String>> {
        let mut namespaces: Vec<String> = Vec::new();
        for reference in self.backup_refs()? {
            let namespace = reference[BACKUP_ROOT.len()..].split('/').next().unwrap_or("").to_string();
            if !namespaces.contains(&namespace) {
                namespaces.push(namespace);
            }
        }
        Ok(namespaces)
    }

    /// Keeps only the newest timestamped backups; GUID namespaces left by older versions always
    /// count as oldest.
    fn clean_remote_backups(&self) -> Result<()> {
        let mut groups: BTreeMap<String, Vec<String>> = BTreeMap::new();
        for reference in self.backup_refs()? {
            let namespace = reference[BACKUP_ROOT.len()..].split('/').next().unwrap_or("").to_string();
            groups.entry(namespace).or_default().push(reference);
        }
        let sort_key = |name: &str| {
            let timestamped = name.len() >= 8 && name.as_bytes()[..8].iter().all(u8::is_ascii_digit);
            format!("{}{name}", if timestamped { "1" } else { "0" })
        };
        let mut ordered: Vec<(String, Vec<String>)> = groups.into_iter().collect();
        ordered.sort_by_key(|group| std::cmp::Reverse(sort_key(&group.0)));
        let mut operations = Vec::new();
        for (_, references) in ordered.into_iter().skip(BACKUP_RETENTION) {
            for reference in references {
                let result = self.invoke(None, None, &["rev-parse", "--verify", "-q", &reference])?;
                if result.code == 0 {
                    operations.push(format!("delete {reference} {}", result.text()?));
                }
            }
        }
        if !operations.is_empty() {
            self.ref_transaction(None, &operations)?;
        }
        Ok(())
    }

    /// Fetches every branch of the remote: for a project, all documents in one transfer.
    pub fn fetch_remote(&self, allow_local: bool, cancel: &AtomicBool) -> Result<RemoteState> {
        let url = self.remote_url()?.ok_or_else(|| Error::invalid(t!("remote.linkFirst")))?;
        normalize_remote_url(&url, allow_local)?;
        let before = self.tracking_tips()?;
        self.network_run(
            allow_local,
            cancel,
            &[
                "-c", "transfer.fsckObjects=true", "-c", "fetch.fsckObjects=true", "fetch", "--progress", "--no-prune",
                "--no-tags", "--no-recurse-submodules", "origin", "+refs/heads/*:refs/remotes/origin/*",
            ],
        )?;
        // Only a forced (non-fast-forward) update can hide commits already fetched; their old
        // tips are kept under refs/wordgit/remote-backup so they stay in the history.
        let now = self.tracking_tips()?;
        let mut rewritten = BTreeMap::new();
        for (reference, old) in before {
            let kept = match now.get(&reference) {
                Some(now) => *now == old || self.is_ancestor(&old, now)?,
                None => false,
            };
            if !kept {
                rewritten.insert(reference, old);
            }
        }
        self.archive_tips(&rewritten)?;
        self.clean_remote_backups()?;
        self.sync_state()
    }

    pub fn push_remote(&self, allow_local: bool, cancel: &AtomicBool) -> Result<RemoteState> {
        let state = self.sync_state()?;
        if !state.linked || state.local_tip.is_none() {
            return Err(Error::invalid(t!("remote.linkAndCommitFirst")));
        }
        normalize_remote_url(state.url.as_deref().unwrap_or(""), allow_local)?;
        // A normal push: the server refuses non-fast-forward updates.
        let refspec = format!("{}:{}", self.local_ref(&state.local_branch)?, self.local_ref(&state.remote_branch)?);
        self.network_run(allow_local, cancel, &["push", "--progress", "--porcelain", "origin", &refspec])?;
        self.sync_state()
    }

    /// Pushes several branches in one transfer (a project's documents). Each update is still a
    /// normal, non-forced push; refs the server refuses are reported by the error.
    pub fn push_refspecs(&self, refspecs: &[String], allow_local: bool, cancel: &AtomicBool) -> Result<()> {
        if refspecs.is_empty() {
            return Ok(());
        }
        normalize_remote_url(&self.remote_url()?.unwrap_or_default(), allow_local)?;
        let mut args = vec!["push", "--progress", "--porcelain", "origin"];
        args.extend(refspecs.iter().map(String::as_str));
        self.network_run(allow_local, cancel, &args)
    }

    pub fn fast_forward_remote(&self, branch: &str, old_tip: &str, reference: &str, remote_tip: &str) -> Result<()> {
        if !reference.starts_with(REMOTE_PREFIX)
            || self.active_branch()? != branch
            || self.branch_tip(branch)?.as_deref() != Some(old_tip)
            || self.branch_tip(reference)?.as_deref() != Some(remote_tip)
        {
            return Err(Error::invalid(t!("remote.tipsChanged")));
        }
        let ancestor = self.invoke(None, None, &["merge-base", "--is-ancestor", &object_id(old_tip)?, &object_id(remote_tip)?])?;
        if ancestor.code != 0 {
            return Err(Error::invalid(t!("remote.diverged")));
        }
        self.ref_transaction(
            None,
            &[
                format!("update {} {} {}", self.local_ref(branch)?, object_id(remote_tip)?, object_id(old_tip)?),
                format!("verify {} {}", self.storage_ref(reference)?, object_id(remote_tip)?),
            ],
        )
    }

    fn network_run(&self, allow_local: bool, cancel: &AtomicBool, arguments: &[&str]) -> Result<()> {
        normalize_remote_url(&self.remote_url()?.unwrap_or_default(), allow_local)?;
        let hooks = format!("core.hooksPath={NULL_DEVICE}");
        let file_protocol = if allow_local { "protocol.file.allow=always" } else { "protocol.file.allow=never" };
        let mut args: Vec<&str> = vec![
            "-c", &hooks, "-c", "gc.auto=0", "-c", "maintenance.auto=false", "-c", "push.followTags=false", "-c",
            "push.recurseSubmodules=no", "-c", "remote.origin.mirror=false", "-c", "protocol.ext.allow=never", "-c",
            file_protocol,
        ];
        args.extend_from_slice(arguments);
        let mut command = self.git().command(None, &args);
        // Restore the user's Git credential/proxy configuration only for network operations.
        command.env_remove("GIT_CONFIG_NOSYSTEM").env_remove("GIT_CONFIG_GLOBAL").env("GIT_TERMINAL_PROMPT", "0");
        configure_ssh(self.git(), &mut command);
        self.git().run_network(command, cancel, NETWORK_IDLE_TIMEOUT)
    }
}

/// Keeps a user's own SSH setup (a specific key, plink, custom known_hosts). Otherwise ssh must
/// never wait for terminal input, and a first connection records the host key.
fn configure_ssh(git: &Git, command: &mut std::process::Command) {
    let mut custom = false;
    for name in ["GIT_SSH_COMMAND", "GIT_SSH", "GIT_SSH_VARIANT"] {
        if let Some(value) = std::env::var_os(name).filter(|v| !v.is_empty()) {
            command.env(name, value);
            custom |= name != "GIT_SSH_VARIANT";
        }
    }
    if custom {
        return;
    }
    if let Ok(configured) = git.invoke_with_user_config(&["config", "--get", "core.sshCommand"]) {
        if configured.code == 0 && !configured.stdout.is_empty() {
            return;
        }
    }
    command.env("GIT_SSH_COMMAND", "ssh -o BatchMode=yes -o StrictHostKeyChecking=accept-new");
}

/// A remote fetched into `<storage>/clone-<random>.git`. The folder is removed when this is
/// dropped, unless it was moved to its final place first.
pub(crate) struct Download {
    pub repo: Repo,
    path: PathBuf,
}

impl Drop for Download {
    fn drop(&mut self) {
        let name = self.path.file_name().map(|n| n.to_string_lossy().into_owned()).unwrap_or_default();
        if self.path.is_dir() && name.starts_with("clone-") && name.ends_with(".git") {
            let _ = std::fs::remove_dir_all(&self.path);
        }
    }
}

impl Download {
    pub fn path(&self) -> &Path {
        &self.path
    }
}

/// Fetches every branch of `url` into a new temporary repository whose HEAD names
/// `remote_branch`.
pub(crate) fn download(
    url: &str,
    remote_branch: &str,
    storage: &Path,
    executable: Option<&Path>,
    allow_local: bool,
    cancel: &AtomicBool,
) -> Result<Download> {
    let url = normalize_remote_url(url, allow_local)?;
    let reference = branch_ref(remote_branch)?;
    std::fs::create_dir_all(storage)?;
    let path = storage.join(format!("clone-{}.git", crate::random_hex(6)));
    let download = Download { repo: Repo::open(path.clone(), executable, None)?, path };
    let repo = &download.repo;
    repo.ensure_repository()?;
    repo.run(None, None, &["check-ref-format", &reference])?;
    repo.run(None, None, &["symbolic-ref", "HEAD", &reference])?;
    repo.configure_remote(&url, remote_branch, allow_local)?;
    repo.fetch_remote(allow_local, cancel)?;
    Ok(download)
}

/// Writes `revision` to a new temporary file in `folder` and validates it; the caller renames it
/// into place (or removes it).
pub(crate) fn stage_document(repo: &Repo, revision: &str, folder: &Path) -> Result<PathBuf> {
    let staged = folder.join(format!("wordgit-{}.tmp", crate::random_hex(16)));
    let result = (|| -> Result<()> {
        let mut output = std::fs::OpenOptions::new().write(true).create_new(true).open(&staged)?;
        repo.extract_to(revision, &mut output)?;
        output.sync_all()?;
        drop(output);
        docx::validate_file(&staged)
    })();
    if let Err(error) = result {
        fsutil::try_remove(&staged);
        return Err(error);
    }
    Ok(staged)
}

/// Downloads a remote WordGit history and restores its document at `document` (which must not
/// exist). The history only takes its final place once the document has been verified.
pub fn clone_remote(
    url: &str,
    remote_branch: &str,
    document: &Path,
    storage: &Path,
    executable: Option<&Path>,
    allow_local: bool,
    cancel: &AtomicBool,
) -> Result<Repo> {
    normalize_remote_url(url, allow_local)?;
    let document = fsutil::full_path(document);
    let destination = check_clone_target(&document, storage, executable)?;
    let download = download(url, remote_branch, storage, executable, allow_local, cancel)?;
    finish_document_clone(&download, remote_branch, &document, &destination)?;
    Ok(destination)
}

/// The history repository a cloned standalone document will use; neither may exist yet.
pub(crate) fn check_clone_target(document: &Path, storage: &Path, executable: Option<&Path>) -> Result<Repo> {
    let is_docx = document.extension().and_then(|e| e.to_str()).is_some_and(|e| e.eq_ignore_ascii_case("docx"));
    if !is_docx || document.exists() {
        return Err(Error::invalid(t!("remote.pickNewDocx")));
    }
    let destination = Repo::for_document(document, storage, executable, None)?;
    if destination.path().exists() {
        return Err(Error::invalid(t!("remote.historyExists")));
    }
    Ok(destination)
}

/// Turns a download into a standalone document's history plus its restored document.
pub(crate) fn finish_document_clone(download: &Download, remote_branch: &str, document: &Path, destination: &Repo) -> Result<()> {
    let repo = &download.repo;
    let folder = document.parent().map(Path::to_path_buf).ok_or_else(|| Error::invalid(t!("error.badDocumentPath")))?;
    let tip = repo
        .sync_state()?
        .remote_tip
        .ok_or_else(|| Error::invalid(t!("remote.branchMissing")))?;
    let staged = stage_document(repo, &tip, &folder)?;
    let result = (|| -> Result<()> {
        repo.ref_transaction(None, &[format!("create {} {tip}", branch_ref(remote_branch)?)])?;
        if let Some(parent) = destination.path().parent() {
            std::fs::create_dir_all(parent)?;
        }
        std::fs::rename(download.path(), destination.path())?;
        if document.exists() {
            return Err(Error::invalid(t!("remote.pickNewDocx")));
        }
        std::fs::rename(&staged, document)?;
        fsutil::sync_parent(document);
        // Content written by collaborators is treated like a download (Windows: Protected View).
        mark_from_internet(document);
        Ok(())
    })();
    fsutil::try_remove(&staged);
    result
}

/// Writes the Windows "mark of the web" so Office treats a file like a download.
pub fn mark_from_internet(path: &Path) {
    #[cfg(windows)]
    {
        let mut stream = path.as_os_str().to_os_string();
        stream.push(":Zone.Identifier");
        let _ = std::fs::write(PathBuf::from(stream), b"[ZoneTransfer]\r\nZoneId=3\r\n");
    }
    #[cfg(not(windows))]
    let _ = path;
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn remote_urls() {
        assert_eq!(normalize_remote_url("https://github.com/a/b", false).unwrap(), "https://github.com/a/b.git");
        assert_eq!(normalize_remote_url("git@github.com:a/b.git", false).unwrap(), "git@github.com:a/b.git");
        assert_eq!(normalize_remote_url("ssh://git@gitee.com/zuo/x.git/", false).unwrap(), "git@gitee.com:zuo/x.git");
        assert!(normalize_remote_url("https://user:pw@github.com/a/b", false).is_err());
        assert!(normalize_remote_url("https://github.com/a/b?x=1", false).is_err());
        assert!(normalize_remote_url("https://github.com/../b", false).is_err());
        assert!(normalize_remote_url("--upload-pack=x", false).is_err());
        // GitHub and Gitee keep the strict owner/name shape.
        assert!(normalize_remote_url("https://github.com/a/b/c", false).is_err());
        assert!(normalize_remote_url("git@gitee.com:a.git", false).is_err());
    }

    #[test]
    fn self_hosted_remote_urls() {
        let ok = |url: &str| normalize_remote_url(url, false).unwrap();
        assert_eq!(ok("https://Git.Example.com/a/b"), "https://git.example.com/a/b.git");
        assert_eq!(ok("HTTPS://git.example.com:8443/team/sub/doc.git/"), "https://git.example.com:8443/team/sub/doc.git");
        assert_eq!(ok("http://192.168.1.20:3000/zuo/paper"), "http://192.168.1.20:3000/zuo/paper.git");
        assert_eq!(ok("git@gitea.lan:zuo/paper.git"), "git@gitea.lan:zuo/paper.git");
        assert_eq!(ok("gitea@git.example.com:zuo/paper"), "gitea@git.example.com:zuo/paper.git");
        assert_eq!(ok("ssh://git@git.example.com/zuo/paper.git"), "git@git.example.com:zuo/paper.git");
        assert_eq!(ok("ssh://git@git.example.com:2222/zuo/paper.git"), "ssh://git@git.example.com:2222/zuo/paper.git");
        assert_eq!(ok("git@server:paper.git"), "git@server:paper.git");
        // IPv6 literals (RFC 4291 / 5952) for self-hosted Git servers.
        assert_eq!(ok("https://[::1]/a/b"), "https://[::1]/a/b.git");
        assert_eq!(ok("http://[FD00:0000::1]:3000/zuo/paper"), "http://[fd00::1]:3000/zuo/paper.git");
        assert_eq!(ok("ssh://git@[2001:db8::1]/team/paper.git"), "ssh://git@[2001:db8::1]/team/paper.git");
        assert_eq!(ok("ssh://git@[::1]:2222/team/paper"), "ssh://git@[::1]:2222/team/paper.git");
        assert_eq!(ok("git@[::1]:zuo/paper"), "ssh://git@[::1]/zuo/paper.git");
        for bad in [
            "https://user@git.example.com/a/b",
            "https://user:pw@git.example.com/a/b",
            "http://git.example.com/a/b#x",
            "https://git.example.com/a/b?x=1",
            "https://git.example.com/a/%2e%2e/b",
            "https://git.example.com/a/../b",
            "https://git.example.com/-a/b",
            "https://git.example.com",
            "https://git.example.com/",
            "https://git.example.com:0/a/b",
            "https://git.example.com:70000/a/b",
            "https://git.example.com:/a/b",
            "https://-oProxyCommand=x/a/b",
            "https://git..example.com/a/b",
            "https://[::1/a/b",
            "https://[not-ipv6]/a/b",
            "https://[::1]extra/a/b",
            "https://[::1]:0/a/b",
            "https://[fe80::1%25eth0]/a/b",
            "ssh://git.example.com/a/b",
            "ssh://-oProxyCommand=x@host/a/b",
            "git@-oProxyCommand=x:a/b",
            "-x@host:a/b",
            "git@host:-u/b",
            "git@host:a b/c",
            "ext::sh -c touch% /tmp/x",
            "file:///tmp/repo",
            "ftp://git.example.com/a/b",
            "git://git.example.com/a/b",
            "C:\\repo",
        ] {
            assert!(normalize_remote_url(bad, false).is_err(), "{bad} should be rejected");
        }
    }

    #[test]
    fn captions() {
        let state = RemoteState { remote_branch: "main".into(), ..Default::default() }.finish();
        assert_eq!(state.caption, "尚未关联远程仓库");
        assert_eq!(reference_label("refs/remotes/origin/dev"), "origin/dev");
    }
}
