//! Display strings for the add-ins. The Word and WPS add-ins used to build status lines, badges
//! and tooltips from kernel data each on their own; they are computed once here so both show
//! identical text and only render.
//!
//! A line is `{ label, tone, tooltip }`. Tones: `normal`, `muted`, `accent`, `clean`, `dirty`,
//! `warning`, `error` (the add-ins map each to a colour of their theme).

use serde_json::{json, Value};
use std::path::Path;
use wordgit_core::project::{ProjectView, WorkspaceFileStatus, WorkspaceProjectInfo};
use wordgit_core::remote::{self, RemoteState, REMOTE_PREFIX};
use wordgit_core::review::PendingReview;
use wordgit_core::t;

fn line(label: impl Into<String>, tone: &str, tooltip: impl Into<String>) -> Value {
    json!({ "label": label.into(), "tone": tone, "tooltip": tooltip.into() })
}

/// A line whose tooltip repeats the label (the pane shows long labels truncated).
fn plain(label: &str, tone: &str) -> Value {
    line(label, tone, label)
}

/// Last component of a folder path: the project name shown in titles and status lines.
pub fn folder_name(path: &Path) -> String {
    path.file_name().map(|s| s.to_string_lossy().into_owned()).unwrap_or_else(|| path.display().to_string())
}

// ---- document status (history pane) -----------------------------------------------------------

/// The uncommitted-work reminder after `elapsed` seconds since the last commit.
pub fn reminder(elapsed: i64) -> Value {
    let duration = duration_text(elapsed);
    line(t!("reminder.label", duration = &duration), "warning", t!("reminder.tooltip", duration))
}

/// "45 分钟", "2 小时 5 分钟", "3 天" in the current language.
pub fn duration_text(seconds: i64) -> String {
    let minutes = (seconds.max(0) / 60).max(1);
    let (hours, rest) = (minutes / 60, minutes % 60);
    match (hours, rest) {
        (0, n) => t!("duration.minutes", n),
        (h, _) if h >= 48 => t!("duration.days", n = h / 24),
        (n, 0) => t!("duration.hours", n),
        (h, m) => t!("duration.hoursMinutes", h, m),
    }
}

/// The working-copy line for both values of the editor's own "saved" flag, which only the
/// add-in knows: it shows `unsaved` while the editor reports unsaved edits, `saved` otherwise.
/// `state` is the kernel's `workingState` (`noCommit`, `clean`, `changed`, `review`).
pub fn working(state: &str, pending_merge: bool) -> Value {
    let saved = match state {
        _ if pending_merge => plain(&t!("view.mergeDraft"), "dirty"),
        "noCommit" => plain(&t!("view.noCommit"), "muted"),
        "clean" => plain(&t!("view.clean"), "clean"),
        _ => plain(&t!("view.changed"), "dirty"),
    };
    json!({ "saved": saved, "unsaved": plain(&t!("view.unsaved"), "dirty") })
}

/// `workingView` of a WordGit preview or comparison file, which has no history of its own.
pub fn session_working() -> Value {
    let session = plain(&t!("view.session"), "muted");
    json!({ "saved": session, "unsaved": session })
}

/// `view` of a WordGit preview or comparison file.
pub fn session_status() -> Value {
    json!({ "pendingMerge": false, "branch": plain(&t!("view.noBranch"), "muted") })
}

/// The pane's remote line: `项目「name」 · <caption>` and a tooltip with the address.
pub fn remote_line(state: &RemoteState, project: Option<&str>) -> Value {
    let label = match project {
        Some(name) => t!("view.projectRemote", name, caption = &state.caption),
        None => state.caption.clone(),
    };
    let mut tooltip = Vec::new();
    if project.is_some() {
        tooltip.push(t!("view.projectRemoteShared"));
    }
    if state.linked {
        tooltip.push(state.url.clone().unwrap_or_default());
        tooltip.push(state.caption.clone());
        tooltip.push(t!("view.remoteCountsNote"));
    } else {
        tooltip.push(state.caption.clone());
    }
    line(label, if state.linked { "normal" } else { "muted" }, tooltip.join("\n"))
}

/// Entries of the pane's branch filter: "all branches" first, remote branches as `远程 origin/x`.
pub fn branch_filter(branches: &[String]) -> Value {
    let mut options = vec![json!({ "value": "", "label": t!("view.allBranches") })];
    for branch in branches {
        let label = if branch.starts_with(REMOTE_PREFIX) { t!("view.remoteBranch", name = remote::reference_label(branch)) } else { branch.clone() };
        options.push(json!({ "value": branch, "label": label }));
    }
    Value::Array(options)
}

/// `view` of a `status` response. `document_name` is the file name of the history path (the
/// original document, also for a merge draft).
pub fn status(
    branch: &str,
    branches: &[String],
    document_name: &str,
    review: Option<&PendingReview>,
    remote_state: &RemoteState,
    project: Option<&str>,
) -> Value {
    let merging = review.filter(|review| review.is_pending_merge());
    let branch_label = match merging {
        Some(review) => t!("view.mergingBranch", branch = &review.branch),
        None => t!("view.currentBranch", branch),
    };
    let (commit, dialog) = if let Some(review) = merging {
        // A branch or returned-draft merge is written back to the original through
        // `merge/finish`; a merge of two versions is committed like any draft.
        let dialog = if review.source_branch.is_some() || review.apply_to_original {
            let summary = match review.source_branch.as_deref() {
                Some(source) if !source.starts_with(wordgit_core::history::REVIEW_ARCHIVE_PREFIX) => {
                    t!("view.mergeBranchMessage", name = remote::reference_label(source))
                }
                _ => t!("view.mergeReturnedMessage"),
            };
            json!({ "title": t!("view.confirmMergeTitle", branch = &review.branch), "defaultMessage": summary, "ok": t!("view.finishMerge") })
        } else {
            json!({ "title": t!("view.finishMergeTitle", document = document_name, branch), "defaultMessage": t!("view.mergeDraft"), "ok": t!("view.finishMerge") })
        };
        (json!({ "label": t!("view.finishMerge"), "tooltip": t!("view.finishMergeTooltip") }), dialog)
    } else {
        (
            json!({ "label": t!("view.commit"), "tooltip": t!("view.commitTooltip") }),
            json!({ "title": t!("view.commitTitle", document = document_name, branch), "defaultMessage": "", "ok": t!("view.commitOk") }),
        )
    };
    json!({
        "pendingMerge": merging.is_some(),
        "branch": plain(&branch_label, "normal"),
        "remote": remote_line(remote_state, project),
        "commit": commit,
        "commitDialog": dialog,
        "switchDialog": switch_dialog(branch),
        "branchFilter": branch_filter(branches),
    })
}

/// What switching branches asks when the draft has uncommitted edits: the confirmation, then
/// the commit dialog for committing to the current `branch` first.
pub fn switch_dialog(branch: &str) -> Value {
    json!({
        "confirm": t!("view.switchConfirm", branch),
        "title": t!("view.switchTitle", branch),
        "defaultMessage": t!("view.switchMessage"),
        "ok": t!("view.commitOk"),
    })
}

// ---- change summary ---------------------------------------------------------------------------

/// `view` of `version/diff-summary`: window title, the heading (`<file> · 提交 <short id>`, or
/// `<file> · 当前稿` for the working draft), the suggested-subject line, the one-line glance
/// summary and the full summary text.
pub fn diff_summary(document_name: &str, revision: Option<&str>, subject: &str, text: &str, glance: &str) -> Value {
    let heading = match revision {
        Some(id) => t!("view.summaryCommit", document = document_name, id = short_id(id)),
        None => t!("view.summaryDraft", document = document_name),
    };
    let subtitle = if subject.is_empty() { t!("view.summaryNoChange") } else { t!("view.summarySubject", subject) };
    let text = if text.is_empty() { t!("view.summaryEmpty") } else { text.to_string() };
    let glance = if glance.is_empty() { text.clone() } else { glance.to_string() };
    json!({ "title": t!("view.summaryTitle"), "heading": heading, "subtitle": subtitle, "text": text, "glance": glance })
}

fn short_id(id: &str) -> &str {
    id.get(..8).unwrap_or(id)
}

// ---- branches ---------------------------------------------------------------------------------

/// An entry of `branch/deletable`: the branch, its tip and the confirmation before deleting it.
pub fn deletable_branch(name: &str, tip: Option<&str>, current: &str) -> Value {
    let mut confirm = t!("view.deleteBranchConfirm", current, name);
    if let Some(tip) = tip {
        confirm.push('\n');
        confirm.push_str(&t!("view.deleteBranchTip", id = short_id(tip)));
    }
    json!({ "name": name, "shortId": tip.map(short_id), "confirm": confirm })
}

// ---- Git ----------------------------------------------------------------------------------------

/// Display fields of the Git in use (`git/status`, `info.git`): `sourceLabel`, `describe`
/// (`2.47.1（系统已安装）`, `未找到（可下载 MinGit 2.47.1）`) and `summary` (`当前 Git：…`).
pub fn git(info: &mut Value) {
    let found = info["found"].as_bool().unwrap_or(false);
    let source = info["source"].as_str().unwrap_or("");
    let source_label = match source {
        "bundled" => t!("view.gitBundled"),
        "explicit" => t!("view.gitExplicit"),
        "system" => t!("view.gitSystem"),
        other => other.to_string(),
    };
    let describe = if found {
        let unknown = t!("view.gitUnknownVersion");
        let version = info["version"].as_str().filter(|v| !v.is_empty()).unwrap_or(&unknown);
        t!("view.gitDescribe", version, source = &source_label)
    } else {
        match info["pinnedVersion"].as_str().filter(|v| !v.is_empty() && info["downloadable"].as_bool() == Some(true)) {
            Some(pinned) => t!("view.gitMissingDownloadable", version = pinned),
            None => t!("view.gitMissing"),
        }
    };
    info["summary"] = json!(t!("view.gitSummary", describe = &describe));
    info["sourceLabel"] = json!(source_label);
    info["describe"] = json!(describe);
}

/// Live progress view of a MinGit download (`operation/progress`).
pub fn download_progress(done: u64, total: u64, host: &str) -> Value {
    const MIB: f64 = 1024.0 * 1024.0;
    let done_mb = format!("{:.1}", done as f64 / MIB);
    if total > 0 && done >= total {
        let total_mb = format!("{:.1}", total as f64 / MIB);
        return json!({
            "active": true,
            "phase": "extracting",
            "done": done,
            "total": total,
            "percent": 100,
            "host": host,
            "message": t!("view.downloadExtracting", total = total_mb),
        });
    }
    let (percent, message) = if done == 0 {
        (Some(0u8), t!("view.downloadConnecting", host))
    } else if let Some(raw_pct) = done.saturating_mul(100).checked_div(total) {
        let pct = raw_pct.min(99) as u8;
        let total_mb = format!("{:.1}", total as f64 / MIB);
        (Some(pct), t!("view.downloadProgress", host, done = done_mb, total = total_mb, percent = pct))
    } else {
        (None, t!("view.downloadProgressUnknown", host, done = done_mb))
    };
    json!({
        "active": true,
        "phase": "downloading",
        "done": done,
        "total": total,
        "percent": percent,
        "host": host,
        "message": message,
    })
}

/// Live progress view while verifying/extracting a local MinGit ZIP archive.
pub fn archive_install_progress() -> Value {
    json!({
        "active": true,
        "phase": "extracting",
        "done": 0,
        "total": 0,
        "percent": Value::Null,
        "host": "",
        "message": t!("view.archiveExtracting"),
    })
}

// ---- workspace browser ------------------------------------------------------------------------

/// Badge, tone and tooltip of a `.docx` row in `workspace/list`. The tooltip explains the badge
/// (state and remote counts) and leaves out the path: the row already sits under its folder.
pub fn workspace_file(status: &WorkspaceFileStatus) -> Value {
    let mut badges: Vec<String> = Vec::new();
    let mut tooltip: Vec<String> = Vec::new();
    let mut tone = "normal";
    match status.git_state.as_str() {
        "changed" => {
            badges.push("●".into());
            tone = "dirty";
            tooltip.push(t!("view.fileState", state = t!("view.changed")));
        }
        "untracked" => {
            badges.push(t!("view.badgeUntracked"));
            tone = "muted";
            tooltip.push(t!("view.fileState", state = t!("view.untracked")));
        }
        "noCommit" => {
            badges.push(t!("view.noCommit"));
            tone = "muted";
            tooltip.push(t!("view.fileState", state = t!("view.noCommit")));
        }
        "clean" => tooltip.push(t!("view.fileState", state = t!("view.clean"))),
        _ => {}
    }
    if status.ahead > 0 {
        badges.push(format!("↑{}", status.ahead));
        tooltip.push(t!("view.fileAhead", count = status.ahead));
    }
    if status.behind > 0 {
        badges.push(format!("↓{}", status.behind));
        tooltip.push(t!("view.fileBehind", count = status.behind));
    }
    json!({ "badge": badges.join(" "), "tone": tone, "tooltip": tooltip.join("\n") })
}

/// The `project` object of `workspace/list`, with the project bar's line as `view`.
pub fn workspace_project(info: &WorkspaceProjectInfo) -> Value {
    let linked = info.url.as_deref().is_some_and(|url| !url.is_empty());
    let state = if linked { t!("view.projectLinked") } else { t!("view.projectLocal") };
    let mut label = t!("view.projectBar", state);
    if info.missing_count > 0 {
        label.push_str(" · ");
        label.push_str(&t!("view.projectMissing", count = info.missing_count));
    }
    let mut tooltip = t!("view.projectFolderTip", path = info.root.display());
    if let Some(url) = info.url.as_deref().filter(|_| linked) {
        tooltip.push('\n');
        tooltip.push_str(&t!("view.projectRemoteTip", url));
    }
    let mut value = serde_json::to_value(info).unwrap_or(Value::Null);
    value["view"] = line(label, if info.missing_count > 0 { "warning" } else { "accent" }, tooltip);
    value
}

// ---- project overview -------------------------------------------------------------------------

/// The "local" column of a project document.
pub fn working_text(state: &str) -> String {
    match state {
        "clean" => t!("view.clean"),
        "changed" => t!("view.changed"),
        "missing" => t!("view.missing"),
        _ => t!("view.noCommit"),
    }
}

/// The "remote" column of a project document; `None` before its first commit.
pub fn remote_text(state: &RemoteState) -> Option<String> {
    state.local_tip.as_ref()?;
    Some(if state.remote_tip.is_none() {
        t!("view.notPushed")
    } else if state.unrelated {
        t!("view.unrelated")
    } else if state.ahead == 0 && state.behind == 0 {
        t!("view.synced")
    } else {
        t!("view.aheadBehind", ahead = state.ahead, behind = state.behind)
    })
}

fn row(local: &str, remote: Option<&str>, tone: &str) -> Value {
    let state = match remote {
        Some(remote) => format!("{local} · {remote}"),
        None => local.to_string(),
    };
    json!({ "local": local, "remote": remote, "state": state, "tone": tone })
}

/// A `ProjectView` as JSON with display rows: `view` on the project, on every file and on every
/// incoming document.
pub fn project(overview: &ProjectView) -> Value {
    let mut value = serde_json::to_value(overview).unwrap_or(Value::Null);
    let linked = overview.url.as_deref().is_some_and(|url| !url.is_empty());
    for (index, file) in overview.files.iter().enumerate() {
        let remote = if linked { remote_text(&file.remote) } else { None };
        let tone = if file.working_state == "missing" { "warning" } else { "normal" };
        if let Some(entry) = value["files"].get_mut(index) {
            entry["view"] = row(&working_text(&file.working_state), remote.as_deref(), tone);
        }
    }
    for (index, file) in overview.incoming.iter().enumerate() {
        if let Some(entry) = value["incoming"].get_mut(index) {
            let local = if file.blocked { t!("view.incomingBlocked") } else { t!("view.incomingNew") };
            let added = t!("view.incomingAdded");
            // Reads "协作者新增 · 尚未获取" as one line.
            let mut view = row(&local, Some(added.as_str()), "muted");
            view["state"] = json!(format!("{added} · {local}"));
            entry["view"] = view;
        }
    }
    let name = folder_name(&overview.root);
    value["view"] = json!({
        "title": t!("view.projectTitle", name = &name),
        "name": name,
        "folder": t!("view.projectFolder", path = overview.root.display()),
        "remote": match overview.url.as_deref().filter(|_| linked) {
            Some(url) => t!("view.projectRemoteUrl", url),
            None => t!("view.projectRemoteNone"),
        },
        "untracked": row(&t!("view.untrackedRow"), None, "muted"),
    });
    value
}

// ---- collaboration conflicts ------------------------------------------------------------------

/// Title of the dialog for conflict `index` (0-based) of `total`.
pub fn conflict_title(index: usize, total: usize) -> String {
    t!("view.conflictTitle", index = index + 1, total)
}

/// The sentence above the two versions, quoting at most 60 characters of the original text.
pub fn conflict_heading(original: &str) -> String {
    let original = original.split_whitespace().collect::<Vec<_>>().join(" ");
    if original.is_empty() {
        return t!("view.conflictHeadingEmpty");
    }
    let mut quoted: String = original.chars().take(60).collect();
    if original.chars().count() > 60 {
        quoted.push('…');
    }
    t!("view.conflictHeading", quoted)
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::path::PathBuf;
    use wordgit_core::project::{IncomingFile, ProjectFileView};

    #[test]
    fn reminder_durations() {
        assert_eq!(duration_text(30), "1 分钟");
        assert_eq!(duration_text(45 * 60), "45 分钟");
        assert_eq!(duration_text(2 * 3600), "2 小时");
        assert_eq!(duration_text(2 * 3600 + 5 * 60), "2 小时 5 分钟");
        assert_eq!(duration_text(3 * 86_400), "3 天");
        let line = reminder(2 * 3600 + 5 * 60);
        assert_eq!(line["label"], "距上次提交已 2 小时 5 分钟 · 建议提交");
        assert_eq!(line["tone"], "warning");
    }

    fn remote_state(url: Option<&str>, local: Option<&str>, remote_tip: Option<&str>, ahead: usize, behind: usize) -> RemoteState {
        RemoteState {
            url: url.map(str::to_string),
            local_branch: "main".into(),
            remote_branch: "main".into(),
            remote_reference: format!("{REMOTE_PREFIX}main"),
            local_tip: local.map(str::to_string),
            remote_tip: remote_tip.map(str::to_string),
            ahead,
            behind,
            ..Default::default()
        }
        .finish()
    }

    #[test]
    fn working_lines() {
        assert_eq!(working("clean", false)["saved"], json!({ "label": "与最新提交一致", "tone": "clean", "tooltip": "与最新提交一致" }));
        assert_eq!(working("noCommit", false)["saved"]["tone"], "muted");
        assert_eq!(working("changed", false)["saved"]["label"], "有未提交修改");
        assert_eq!(working("review", false)["saved"]["label"], "有未提交修改");
        assert_eq!(working("clean", true)["saved"]["label"], "合并审阅稿");
        assert_eq!(working("clean", true)["unsaved"], json!({ "label": "有未保存修改", "tone": "dirty", "tooltip": "有未保存修改" }));
        assert_eq!(session_working()["unsaved"]["label"], "临时预览或比较稿");
    }

    #[test]
    fn status_lines() {
        let unlinked = remote_state(None, Some("a"), None, 0, 0);
        let view = status("main", &["main".into()], "论文.docx", None, &unlinked, None);
        assert_eq!(view["branch"]["label"], "当前分支  main");
        assert_eq!(view["remote"], json!({ "label": "尚未关联远程仓库", "tone": "muted", "tooltip": "尚未关联远程仓库" }));
        assert_eq!(view["commit"]["label"], "提交版本");
        assert_eq!(view["commitDialog"]["title"], "提交到「论文.docx」 · main");
        assert_eq!(view["pendingMerge"], false);

        let linked = remote_state(Some("https://example.com/a.git"), Some("a"), Some("b"), 1, 2);
        let review = PendingReview {
            original: PathBuf::from("论文.docx"),
            head: "a".into(),
            branch: "main".into(),
            source_branch: Some("review".into()),
            source_tip: None,
            apply_to_original: false,
            record_only_merge: false,
        };
        let branches = vec!["main".to_string(), format!("{REMOTE_PREFIX}main")];
        let view = status("draft", &branches, "论文.docx", Some(&review), &linked, Some("毕业论文"));
        assert_eq!(view["pendingMerge"], true);
        assert_eq!(view["branch"]["label"], "合入分支  main");
        assert_eq!(view["commit"]["label"], "完成合并");
        assert_eq!(
            view["commitDialog"],
            json!({ "title": "确认合并到「main」", "defaultMessage": "合并分支 review", "ok": "完成合并" })
        );
        let returned = PendingReview { source_branch: Some("refs/wordgit/reviews/x".into()), ..review.clone() };
        let view_returned = status("main", &branches, "论文.docx", Some(&returned), &linked, None);
        assert_eq!(view_returned["commitDialog"]["defaultMessage"], "合并返稿");
        let remote_merge = PendingReview { source_branch: Some(format!("{REMOTE_PREFIX}main")), ..review.clone() };
        let view_remote = status("main", &branches, "论文.docx", Some(&remote_merge), &linked, None);
        assert_eq!(view_remote["commitDialog"]["defaultMessage"], "合并分支 origin/main");
        let two_versions = PendingReview { source_branch: None, record_only_merge: true, ..review.clone() };
        let view_versions = status("main", &branches, "论文.docx", Some(&two_versions), &linked, None);
        assert_eq!(view_versions["commitDialog"]["title"], "完成合并到「论文.docx」 · main");
        assert_eq!(view_versions["commitDialog"]["defaultMessage"], "合并审阅稿");
        assert_eq!(
            view["switchDialog"],
            json!({ "confirm": "当前稿有未提交的修改。是否先提交到「draft」再切换？", "title": "切换前提交到「draft」",
                    "defaultMessage": "切换前保存当前稿", "ok": "提交" })
        );
        assert_eq!(view["remote"]["label"], "项目「毕业论文」 · origin/main · 领先 1 / 落后 2");
        assert_eq!(view["remote"]["tone"], "normal");
        assert_eq!(
            view["remote"]["tooltip"],
            "项目内所有稿件共用这个远程仓库。\nhttps://example.com/a.git\norigin/main · 领先 1 / 落后 2\n同步数量以最近一次获取为准。"
        );
        assert_eq!(
            view["branchFilter"],
            json!([
                { "value": "", "label": "全部分支" },
                { "value": "main", "label": "main" },
                { "value": "refs/remotes/origin/main", "label": "远程 origin/main" },
            ])
        );
    }

    #[test]
    fn workspace_rows() {
        let changed = WorkspaceFileStatus { git_state: "changed".into(), ahead: 2, behind: 1 };
        let view = workspace_file(&changed);
        assert_eq!(view["badge"], "● ↑2 ↓1");
        assert_eq!(view["tone"], "dirty");
        assert_eq!(view["tooltip"], "状态：有未提交修改\n领先远程 2 个版本\n落后远程 1 个版本");
        let clean = WorkspaceFileStatus { git_state: "clean".into(), ahead: 0, behind: 0 };
        assert_eq!(workspace_file(&clean)["badge"], "");
        assert_eq!(workspace_file(&clean)["tone"], "normal");
        assert_eq!(workspace_file(&clean)["tooltip"], "状态：与最新提交一致");
        let fresh = WorkspaceFileStatus { git_state: "noCommit".into(), ahead: 0, behind: 0 };
        assert_eq!(workspace_file(&fresh)["tooltip"], "状态：尚无提交");

        let info = WorkspaceProjectInfo { root: PathBuf::from("项目"), id: "x".into(), url: None, missing_count: 2 };
        let project = workspace_project(&info);
        assert_eq!(project["missingCount"], 2);
        assert_eq!(project["view"], json!({ "label": "WordGit 项目 · 仅本地 · 2 份待关联", "tone": "warning", "tooltip": "项目目录：项目" }));
        let info = WorkspaceProjectInfo { url: Some("https://example.com/a.git".into()), missing_count: 0, ..info };
        assert_eq!(workspace_project(&info)["view"]["tooltip"], "项目目录：项目\n远程：https://example.com/a.git");
        assert_eq!(workspace_project(&info)["view"]["tone"], "accent");
    }

    #[test]
    fn project_rows() {
        let file = |path: &str, working: &str, remote: RemoteState| ProjectFileView {
            id: path.into(),
            path: path.into(),
            exists: working != "missing",
            branch: "main".into(),
            head: remote.local_tip.clone(),
            working_state: working.into(),
            remote,
        };
        let overview = ProjectView {
            root: PathBuf::from("毕业论文"),
            id: "x".into(),
            url: Some("https://example.com/a.git".into()),
            files: vec![
                file("论文.docx", "clean", remote_state(Some("u"), Some("a"), Some("a"), 0, 0)),
                file("章节.docx", "changed", remote_state(Some("u"), Some("a"), Some("b"), 1, 0)),
                file("旧.docx", "missing", remote_state(Some("u"), Some("a"), None, 0, 0)),
                file("新.docx", "noCommit", remote_state(Some("u"), None, None, 0, 0)),
            ],
            incoming: vec![IncomingFile { id: "i".into(), path: "附录.docx".into(), branch: "main".into(), tip: "t".into(), blocked: true }],
            untracked: vec!["草稿.docx".into()],
        };
        let value = project(&overview);
        assert_eq!(value["files"][0]["view"], json!({ "local": "与最新提交一致", "remote": "已同步", "state": "与最新提交一致 · 已同步", "tone": "normal" }));
        assert_eq!(value["files"][1]["view"]["state"], "有未提交修改 · 领先 1 / 落后 0");
        assert_eq!(value["files"][2]["view"]["state"], "文件不在原位置 · 尚未推送");
        assert_eq!(value["files"][2]["view"]["tone"], "warning");
        assert_eq!(value["files"][3]["view"], json!({ "local": "尚无提交", "remote": null, "state": "尚无提交", "tone": "normal" }));
        assert_eq!(value["incoming"][0]["view"]["state"], "协作者新增 · 同名文件已存在");
        assert_eq!(value["incoming"][0]["view"]["local"], "同名文件已存在");
        assert_eq!(value["view"]["title"], "WordGit · 项目「毕业论文」");
        assert_eq!(value["view"]["remote"], "远程仓库：https://example.com/a.git");
        assert_eq!(value["view"]["untracked"]["state"], "尚未提交");
        // Without a remote the remote column stays empty.
        let local = ProjectView { url: None, ..overview };
        let value = project(&local);
        assert_eq!(value["files"][1]["view"]["remote"], Value::Null);
        assert_eq!(value["view"]["remote"], "远程仓库：尚未关联（在任一稿件中点击「关联仓库」，项目内所有稿件共用）");
    }

    #[test]
    fn summary_branch_and_git_text() {
        let view = diff_summary("论文.docx", Some("0123456789abcdef"), "修订引言", "改了一段。", "修改 1 段 · 涉及「引言」");
        assert_eq!(
            view,
            json!({
                "title": "WordGit · 变更摘要",
                "heading": "论文.docx · 提交 01234567",
                "subtitle": "建议标题：修订引言",
                "text": "改了一段。",
                "glance": "修改 1 段 · 涉及「引言」",
            })
        );
        let empty = diff_summary("论文.docx", None, "", "", "");
        assert_eq!(empty["heading"], "论文.docx · 当前稿");
        assert_eq!(empty["subtitle"], "无实质内容差异");
        assert_eq!(empty["text"], "没有检测到改动。");
        assert_eq!(empty["glance"], "没有检测到改动。");

        let item = deletable_branch("review", Some("0123456789abcdef"), "main");
        assert_eq!(item["shortId"], "01234567");
        assert_eq!(item["confirm"], "删除已合入「main」的分支「review」？\n最后一次提交  01234567。");
        assert_eq!(deletable_branch("x", None, "main")["confirm"], "删除已合入「main」的分支「x」？");

        let mut found = json!({ "found": true, "version": "2.47.1", "source": "bundled", "downloadable": true, "pinnedVersion": "2.47.1" });
        git(&mut found);
        assert_eq!(found["describe"], "2.47.1（WordGit 下载的 MinGit）");
        assert_eq!(found["summary"], "当前 Git：2.47.1（WordGit 下载的 MinGit）");
        let mut missing = json!({ "found": false, "downloadable": true, "pinnedVersion": "2.47.1" });
        git(&mut missing);
        assert_eq!(missing["describe"], "未找到（可下载 MinGit 2.47.1）");
        let mut missing_linux = json!({ "found": false, "downloadable": false, "pinnedVersion": "2.47.1" });
        git(&mut missing_linux);
        assert_eq!(missing_linux["describe"], "未找到");
        let mut system = json!({ "found": true, "version": "", "source": "system" });
        git(&mut system);
        assert_eq!(system["describe"], "未知版本（系统已安装）");
    }

    #[test]
    fn conflict_text() {
        assert_eq!(conflict_title(0, 3), "WordGit · 处理冲突 1 / 3");
        assert_eq!(conflict_heading("  \n"), "双方修改了同一处。请选择这一处要保留的版本。");
        assert_eq!(conflict_heading(" 第一段\r第二段 "), "双方修改了同一处 · 原文「第一段 第二段」");
        let long = "字".repeat(61);
        assert_eq!(conflict_heading(&long), format!("双方修改了同一处 · 原文「{}…」", "字".repeat(60)));
    }

    #[test]
    fn download_and_archive_progress_text() {
        let start = download_progress(0, 50 * 1024 * 1024, "mirrors.huaweicloud.com");
        assert_eq!(start["active"], true);
        assert_eq!(start["phase"], "downloading");
        assert_eq!(start["percent"], 0);
        assert!(start["message"].as_str().unwrap().contains("正在连接 mirrors.huaweicloud.com"));

        let mid = download_progress(25 * 1024 * 1024, 50 * 1024 * 1024, "mirrors.huaweicloud.com");
        assert_eq!(mid["percent"], 50);
        assert!(mid["message"].as_str().unwrap().contains("25.0 / 50.0 MB（50%）"));

        let unknown = download_progress(10 * 1024 * 1024, 0, "github.com");
        assert_eq!(unknown["percent"], Value::Null);
        assert!(unknown["message"].as_str().unwrap().contains("10.0 MB"));

        let done = download_progress(50 * 1024 * 1024, 50 * 1024 * 1024, "mirrors.huaweicloud.com");
        assert_eq!(done["phase"], "extracting");
        assert_eq!(done["percent"], 100);
        assert!(done["message"].as_str().unwrap().contains("正在解压并安装 MinGit"));

        let archive = archive_install_progress();
        assert_eq!(archive["active"], true);
        assert_eq!(archive["phase"], "extracting");
    }
}
