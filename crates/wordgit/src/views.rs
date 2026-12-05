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

/// The working-copy line for both values of the editor's own "saved" flag, which only the
/// add-in knows: it shows `unsaved` while the editor reports unsaved edits, `saved` otherwise.
/// `state` is the kernel's `workingState` (`noCommit`, `clean`, `changed`, `review`).
pub fn working(state: &str, pending_merge: bool) -> Value {
    let saved = match state {
        _ if pending_merge => plain("合并审阅稿", "dirty"),
        "noCommit" => plain("尚无提交", "muted"),
        "clean" => plain("与最新提交一致", "clean"),
        _ => plain("有未提交修改", "dirty"),
    };
    json!({ "saved": saved, "unsaved": plain("有未保存修改", "dirty") })
}

/// `workingView` of a WordGit preview or comparison file, which has no history of its own.
pub fn session_working() -> Value {
    let session = plain("临时预览或比较稿", "muted");
    json!({ "saved": session, "unsaved": session })
}

/// `view` of a WordGit preview or comparison file.
pub fn session_status() -> Value {
    json!({ "pendingMerge": false, "branch": plain("当前分支  —", "muted") })
}

/// The pane's remote line: `项目「name」 · <caption>` and a tooltip with the address.
pub fn remote_line(state: &RemoteState, project: Option<&str>) -> Value {
    let label = match project {
        Some(name) => format!("项目「{name}」 · {}", state.caption),
        None => state.caption.clone(),
    };
    let mut tooltip = Vec::new();
    if project.is_some() {
        tooltip.push("项目内所有稿件共用这个远程仓库。".to_string());
    }
    if state.linked {
        tooltip.push(state.url.clone().unwrap_or_default());
        tooltip.push(state.caption.clone());
        tooltip.push("同步数量以最近一次获取为准。".into());
    } else {
        tooltip.push(state.caption.clone());
    }
    line(label, if state.linked { "normal" } else { "muted" }, tooltip.join("\n"))
}

/// Entries of the pane's branch filter: "all branches" first, remote branches as `远程 origin/x`.
pub fn branch_filter(branches: &[String]) -> Value {
    let mut options = vec![json!({ "value": "", "label": "全部分支" })];
    for branch in branches {
        let label = if branch.starts_with(REMOTE_PREFIX) { format!("远程 {}", remote::reference_label(branch)) } else { branch.clone() };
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
        Some(review) => format!("合入分支  {}", review.branch),
        None => format!("当前分支  {branch}"),
    };
    let (commit, dialog) = if let Some(review) = merging {
        // A branch or returned-draft merge is written back to the original through
        // `merge/finish`; a merge of two versions is committed like any draft.
        let dialog = if review.source_branch.is_some() || review.apply_to_original {
            let summary = match review.source_branch.as_deref() {
                Some(source) if !source.starts_with(wordgit_core::history::REVIEW_ARCHIVE_PREFIX) => {
                    format!("合并分支 {}", remote::reference_label(source))
                }
                _ => "合并返稿".to_string(),
            };
            json!({ "title": format!("确认合并到「{}」", review.branch), "defaultMessage": summary, "ok": "完成合并" })
        } else {
            json!({ "title": format!("完成合并到「{document_name}」 · {branch}"), "defaultMessage": "合并审阅稿", "ok": "完成合并" })
        };
        (json!({ "label": "完成合并", "tooltip": "处理完剩余修订后，确认并提交合并结果。" }), dialog)
    } else {
        (
            json!({ "label": "提交版本", "tooltip": "保存当前文档，并提交到当前分支。" }),
            json!({ "title": format!("提交到「{document_name}」 · {branch}"), "defaultMessage": "", "ok": "提交" }),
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
        "confirm": format!("当前稿有未提交的修改。是否先提交到「{branch}」再切换？"),
        "title": format!("切换前提交到「{branch}」"),
        "defaultMessage": "切换前保存当前稿",
        "ok": "提交",
    })
}

// ---- change summary ---------------------------------------------------------------------------

/// `view` of `version/diff-summary`: window title, the heading (`<file> · 提交 <short id>`, or
/// `<file> · 当前稿` for the working draft), the suggested-subject line and the summary text.
pub fn diff_summary(document_name: &str, revision: Option<&str>, subject: &str, text: &str) -> Value {
    let heading = match revision {
        Some(id) => format!("{document_name} · 提交 {}", short_id(id)),
        None => format!("{document_name} · 当前稿"),
    };
    let subtitle = if subject.is_empty() { "无实质内容差异".to_string() } else { format!("建议标题：{subject}") };
    let text = if text.is_empty() { "没有检测到改动。" } else { text };
    json!({ "title": "WordGit · 变更摘要", "heading": heading, "subtitle": subtitle, "text": text })
}

fn short_id(id: &str) -> &str {
    id.get(..8).unwrap_or(id)
}

// ---- branches ---------------------------------------------------------------------------------

/// An entry of `branch/deletable`: the branch, its tip and the confirmation before deleting it.
pub fn deletable_branch(name: &str, tip: Option<&str>, current: &str) -> Value {
    let mut confirm = format!("删除已合入「{current}」的分支「{name}」？");
    if let Some(tip) = tip {
        confirm.push_str(&format!("\n最后一次提交  {}。", short_id(tip)));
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
        "bundled" => "WordGit 下载的 MinGit",
        "explicit" => "WORDGIT_GIT 指定",
        "system" => "系统已安装",
        other => other,
    }
    .to_string();
    let describe = if found {
        let version = info["version"].as_str().filter(|v| !v.is_empty()).unwrap_or("未知版本");
        format!("{version}（{source_label}）")
    } else {
        match info["pinnedVersion"].as_str().filter(|v| !v.is_empty() && info["downloadable"].as_bool() == Some(true)) {
            Some(pinned) => format!("未找到（可下载 MinGit {pinned}）"),
            None => "未找到".to_string(),
        }
    };
    info["summary"] = json!(format!("当前 Git：{describe}"));
    info["sourceLabel"] = json!(source_label);
    info["describe"] = json!(describe);
}

/// Live progress view of a MinGit download (`operation/progress`).
pub fn download_progress(done: u64, total: u64, host: &str) -> Value {
    const MIB: f64 = 1024.0 * 1024.0;
    let done_mb = done as f64 / MIB;
    if total > 0 && done >= total {
        let total_mb = total as f64 / MIB;
        return json!({
            "active": true,
            "phase": "extracting",
            "done": done,
            "total": total,
            "percent": 100,
            "host": host,
            "message": format!("下载完成（{total_mb:.1} MB），正在解压并安装 MinGit…\n可继续编辑正文。"),
        });
    }
    let (percent, message) = if done == 0 {
        (
            Some(0u8),
            format!("正在连接 {host} 下载 MinGit…\n完成后自动校验 SHA-256，可继续编辑正文。"),
        )
    } else if let Some(raw_pct) = done.saturating_mul(100).checked_div(total) {
        let pct = raw_pct.min(99) as u8;
        let total_mb = total as f64 / MIB;
        (
            Some(pct),
            format!("正在从 {host} 下载 MinGit：{done_mb:.1} / {total_mb:.1} MB（{pct}%）\n完成后自动校验 SHA-256，可继续编辑正文。"),
        )
    } else {
        (
            None,
            format!("正在从 {host} 下载 MinGit：{done_mb:.1} MB…\n完成后自动校验 SHA-256，可继续编辑正文。"),
        )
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
        "message": "正在校验 SHA-256 并解压所选压缩包…\n可继续编辑正文。",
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
            tooltip.push("状态：有未提交修改".into());
        }
        "untracked" => {
            badges.push("未提交".into());
            tone = "muted";
            tooltip.push("状态：尚未纳入版本".into());
        }
        "noCommit" => {
            badges.push("尚无提交".into());
            tone = "muted";
            tooltip.push("状态：尚无提交".into());
        }
        "clean" => tooltip.push("状态：与最新提交一致".into()),
        _ => {}
    }
    if status.ahead > 0 {
        badges.push(format!("↑{}", status.ahead));
        tooltip.push(format!("领先远程 {} 个版本", status.ahead));
    }
    if status.behind > 0 {
        badges.push(format!("↓{}", status.behind));
        tooltip.push(format!("落后远程 {} 个版本", status.behind));
    }
    json!({ "badge": badges.join(" "), "tone": tone, "tooltip": tooltip.join("\n") })
}

/// The `project` object of `workspace/list`, with the project bar's line as `view`.
pub fn workspace_project(info: &WorkspaceProjectInfo) -> Value {
    let linked = info.url.as_deref().is_some_and(|url| !url.is_empty());
    let mut label = format!("WordGit 项目 · {}", if linked { "已关联远程" } else { "仅本地" });
    if info.missing_count > 0 {
        label.push_str(&format!(" · {} 份待关联", info.missing_count));
    }
    let mut tooltip = format!("项目目录：{}", info.root.display());
    if let Some(url) = info.url.as_deref().filter(|_| linked) {
        tooltip.push_str(&format!("\n远程：{url}"));
    }
    let mut value = serde_json::to_value(info).unwrap_or(Value::Null);
    value["view"] = line(label, if info.missing_count > 0 { "warning" } else { "accent" }, tooltip);
    value
}

// ---- project overview -------------------------------------------------------------------------

/// The "local" column of a project document.
pub fn working_text(state: &str) -> &'static str {
    match state {
        "clean" => "与最新提交一致",
        "changed" => "有未提交修改",
        "missing" => "文件不在原位置",
        _ => "尚无提交",
    }
}

/// The "remote" column of a project document; `None` before its first commit.
pub fn remote_text(state: &RemoteState) -> Option<String> {
    state.local_tip.as_ref()?;
    Some(if state.remote_tip.is_none() {
        "尚未推送".into()
    } else if state.unrelated {
        "没有共同历史".into()
    } else if state.ahead == 0 && state.behind == 0 {
        "已同步".into()
    } else {
        format!("领先 {} / 落后 {}", state.ahead, state.behind)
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
            entry["view"] = row(working_text(&file.working_state), remote.as_deref(), tone);
        }
    }
    for (index, file) in overview.incoming.iter().enumerate() {
        if let Some(entry) = value["incoming"].get_mut(index) {
            let local = if file.blocked { "同名文件已存在" } else { "尚未获取" };
            // Reads "协作者新增 · 尚未获取" as one line.
            let mut view = row(local, Some("协作者新增"), "muted");
            view["state"] = json!(format!("协作者新增 · {local}"));
            entry["view"] = view;
        }
    }
    let name = folder_name(&overview.root);
    value["view"] = json!({
        "name": name,
        "title": format!("WordGit · 项目「{name}」"),
        "folder": format!("项目文件夹：{}", overview.root.display()),
        "remote": match overview.url.as_deref().filter(|_| linked) {
            Some(url) => format!("远程仓库：{url}"),
            None => "远程仓库：尚未关联（在任一稿件中点击「关联仓库」，项目内所有稿件共用）".into(),
        },
        "untracked": row("尚未提交", None, "muted"),
    });
    value
}

// ---- collaboration conflicts ------------------------------------------------------------------

/// Title of the dialog for conflict `index` (0-based) of `total`.
pub fn conflict_title(index: usize, total: usize) -> String {
    format!("WordGit · 处理冲突 {} / {total}", index + 1)
}

/// The sentence above the two versions, quoting at most 60 characters of the original text.
pub fn conflict_heading(original: &str) -> String {
    let original = original.split_whitespace().collect::<Vec<_>>().join(" ");
    if original.is_empty() {
        return "双方修改了同一处。请选择这一处要保留的版本。".into();
    }
    let mut quoted: String = original.chars().take(60).collect();
    if original.chars().count() > 60 {
        quoted.push('…');
    }
    format!("双方修改了同一处 · 原文「{quoted}」")
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::path::PathBuf;
    use wordgit_core::project::{IncomingFile, ProjectFileView};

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
        let view = diff_summary("论文.docx", Some("0123456789abcdef"), "修订引言", "改了一段。");
        assert_eq!(
            view,
            json!({ "title": "WordGit · 变更摘要", "heading": "论文.docx · 提交 01234567", "subtitle": "建议标题：修订引言", "text": "改了一段。" })
        );
        let empty = diff_summary("论文.docx", None, "", "");
        assert_eq!(empty["heading"], "论文.docx · 当前稿");
        assert_eq!(empty["subtitle"], "无实质内容差异");
        assert_eq!(empty["text"], "没有检测到改动。");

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
