//! Error classification shared by every client: a stable machine `code` plus an optional
//! user-facing troubleshooting hint. Kernel errors are classified from their variant and source
//! first; the text rules cover the rest and the messages clients raise themselves (COM sharing
//! violations, cloud paths, HTTP failures), which they send to `ui/hint`.
//!
//! "The kernel is unreachable" can never be answered here; clients keep that one hint locally.

use serde::Deserialize;
use serde_json::{json, Value};
use wordgit_core::git::{LOGIN_TIMEOUT_MESSAGE, REMOTE_FAILED_PREFIX};
use wordgit_core::Error;

/// A classified error: `code` is stable across releases; `hint` is shown under the message.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Classified {
    pub code: &'static str,
    pub hint: Option<&'static str>,
}

impl Classified {
    fn of(code: &'static str) -> Self {
        Classified { code, hint: hint(code) }
    }

    pub fn to_json(self) -> Value {
        json!({ "code": self.code, "hint": self.hint })
    }
}

const FILE_LOCKED: &str = "请确认没有其他窗口、预览窗格或同步软件（如 OneDrive）正占用此文档，稍等 2 秒后重试。";
const CLOUD_DOCUMENT: &str = "请将云端文档「另存为」到本地文件夹，或在 OneDrive 中右键该文件选择「始终保留在此设备上」。";
const GIT_MISSING_WINDOWS: &str =
    "重新执行这项操作，并在提示中选择「自动下载」安装 MinGit（约 50 MB）；离线时可选择已下载的 MinGit 压缩包。";
const GIT_MISSING_OTHER: &str = "请先用系统包管理器安装 Git，再重新执行这项操作；Git 不在默认位置时，可用 WORDGIT_GIT 指定其路径。";
const LOGIN_TIMEOUT: &str = "重新执行这项操作，并在弹出的 Git 登录窗口或浏览器中完成登录；登录窗口可能在其他窗口后面。";
const AUTH_FAILED: &str = "请在弹出的 Git 登录窗口或浏览器中完成登录，或检查访问令牌、SSH 密钥是否有效、是否有这个仓库的权限。";
const PUSH_REJECTED: &str = "远程已有其他人推送的新版本：请先「获取」并「拉取」，合并后再推送。";
const TIMEOUT: &str = "本次操作耗时较长，请稍后重试；若是远程仓库同步，请检查网络与代理设置。";
const NETWORK: &str = "请检查网络连接、系统代理或 VPN 设置，并确认远程地址与访问凭据有效。";

/// The hint for a code; `None` when the message already says what to do.
pub fn hint(code: &str) -> Option<&'static str> {
    Some(match code {
        "file_locked" => FILE_LOCKED,
        "cloud_document" => CLOUD_DOCUMENT,
        "git_missing" if cfg!(windows) => GIT_MISSING_WINDOWS,
        "git_missing" => GIT_MISSING_OTHER,
        "login_timeout" => LOGIN_TIMEOUT,
        "auth_failed" => AUTH_FAILED,
        "push_rejected" => PUSH_REJECTED,
        "timeout" => TIMEOUT,
        "network" => NETWORK,
        _ => return None,
    })
}

/// Text rules in priority order; needles match case-insensitively anywhere in the message.
const RULES: &[(&str, &[&str])] = &[
    (
        "file_locked",
        &[
            "正由另一进程使用", "另一个进程", "另一个程序正在使用", "sharing violation", "being used by another process",
            "无法替换", "被占用", "拒绝访问", "access is denied",
        ],
    ),
    ("git_missing", &["找不到 Git", "无法启动 git", "Git 未安装"]),
    ("login_timeout", &["等待 Git 登录"]),
    (
        "auth_failed",
        &[
            "Authentication failed", "could not read Username", "could not read Password", "Permission denied (publickey",
            "returned error: 401", "returned error: 403", "HTTP Basic: Access denied", "Invalid username or password",
        ],
    ),
    ("push_rejected", &["[rejected]", "non-fast-forward", "Updates were rejected", "fetch first"]),
    ("timeout", &["超时", "timed out", "timeout"]),
    (
        "network",
        &[
            "SSL", "TLS", "证书", "代理", "proxy", "无法解析", "无法连接远程", "HttpRequestException", "Failed to fetch",
            "Could not resolve host", "Failed to connect", "Connection refused", "Connection reset", "unable to access",
        ],
    ),
    ("cloud_document", &["云文档", "://", "OneDrive", "SharePoint"]),
    ("busy", &["另一处 WordGit 正在处理", "正在迁移 WordGit 历史", "WordGit 正在处理文档"]),
    ("stale", &["请刷新", "已变化", "历史已更新", "分支已更新", "操作已过期", "请重新拉取"]),
];

/// The first text rule matching `message`, among `codes` when given. ASCII-only case folding:
/// the Chinese needles have no case.
fn match_rules(message: &str, codes: Option<&[&str]>) -> Option<&'static str> {
    let text = message.to_ascii_lowercase();
    RULES
        .iter()
        .filter(|(code, _)| codes.is_none_or(|codes| codes.contains(code)))
        .find(|(_, needles)| needles.iter().any(|needle| text.contains(&needle.to_ascii_lowercase())))
        .map(|(code, _)| *code)
}

/// Classifies a message raised outside the kernel (or any text); `unknown` when nothing matches.
pub fn classify_message(message: &str) -> Classified {
    Classified::of(match_rules(message, None).unwrap_or("unknown"))
}

/// Classifies a kernel error: by variant and source first, then by the text rules, and finally
/// falls back to the error kind (`invalid`, `data`, `io`, `timeout`).
pub fn classify(error: &Error) -> Classified {
    match error {
        Error::Cancelled => return Classified::of("cancelled"),
        Error::Timeout(text) if text == LOGIN_TIMEOUT_MESSAGE => return Classified::of("login_timeout"),
        Error::Timeout(_) => return Classified::of("timeout"),
        Error::Io(source) => {
            // ERROR_SHARING_VIOLATION and ERROR_LOCK_VIOLATION: another program has the file open.
            if cfg!(windows) && matches!(source.raw_os_error(), Some(32 | 33)) {
                return Classified::of("file_locked");
            }
            match source.kind() {
                std::io::ErrorKind::PermissionDenied => return Classified::of("file_locked"),
                std::io::ErrorKind::TimedOut => return Classified::of("timeout"),
                _ => {}
            }
        }
        Error::Invalid(text) if text.starts_with(REMOTE_FAILED_PREFIX) => {
            // Only Git's own explanation after the first line decides; the prefix mentions every case.
            let detail = &text[REMOTE_FAILED_PREFIX.len()..];
            let code = match_rules(detail, Some(&["auth_failed", "push_rejected", "timeout", "network"]));
            return Classified::of(code.unwrap_or("remote_failed"));
        }
        Error::Invalid(_) | Error::Data(_) => {}
    }
    Classified::of(match_rules(&error.to_string(), None).unwrap_or(error.kind()))
}

#[derive(Deserialize, Default)]
pub struct HintRequest {
    #[serde(default)]
    pub message: String,
}

/// `ui/hint`: the same table for errors that originate in a client.
pub fn ui_hint(request: &HintRequest) -> Value {
    classify_message(&request.message).to_json()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn code(message: &str) -> &'static str {
        classify_message(message).code
    }

    #[test]
    fn client_messages() {
        assert_eq!(code("文件正由另一进程使用，因此该进程无法访问此文件。"), "file_locked");
        assert_eq!(code("The process cannot access the file because it is being used by another process."), "file_locked");
        assert_eq!(code("对路径的访问被拒绝。拒绝访问。"), "file_locked");
        assert_eq!(code("https://d.docs.live.net/abc/论文.docx"), "cloud_document");
        assert_eq!(code("C:\\Users\\a\\OneDrive\\论文.docx"), "cloud_document");
        assert_eq!(code("System.Net.Http.HttpRequestException: 发送请求时出错。"), "network");
        assert_eq!(code("TypeError: Failed to fetch"), "network");
        assert_eq!(code("AI 接口请求超时"), "timeout");
        assert_eq!(code("文档已保存"), "unknown");
        assert_eq!(classify_message("").hint, None);
    }

    #[test]
    fn hints_follow_codes() {
        assert_eq!(classify_message("被占用").hint, Some(FILE_LOCKED));
        assert_eq!(classify_message("SharePoint").hint, Some(CLOUD_DOCUMENT));
        let git = classify_message("找不到 git。请先安装 Xcode 命令行工具");
        assert_eq!(git.code, "git_missing");
        assert_eq!(git.hint, Some(if cfg!(windows) { GIT_MISSING_WINDOWS } else { GIT_MISSING_OTHER }));
        assert_eq!(hint("busy"), None);
        assert_eq!(hint("stale"), None);
        assert_eq!(hint("cancelled"), None);
        assert_eq!(classify_message("SSL certificate problem").to_json(), json!({ "code": "network", "hint": NETWORK }));
    }

    #[test]
    fn kernel_errors_by_variant() {
        assert_eq!(classify(&Error::Cancelled).code, "cancelled");
        assert_eq!(classify(&Error::Timeout(LOGIN_TIMEOUT_MESSAGE.into())), Classified { code: "login_timeout", hint: Some(LOGIN_TIMEOUT) });
        assert_eq!(classify(&Error::Timeout("Git 操作超时。".into())).code, "timeout");
        let denied = std::io::Error::from(std::io::ErrorKind::PermissionDenied);
        assert_eq!(classify(&Error::Io(denied)).code, "file_locked");
        let missing = std::io::Error::from(std::io::ErrorKind::NotFound);
        assert_eq!(classify(&Error::Io(missing)).code, "io");
        #[cfg(windows)]
        assert_eq!(classify(&Error::Io(std::io::Error::from_raw_os_error(32))).code, "file_locked");
        assert_eq!(classify(&Error::invalid("无法启动 git，请确认已安装 Git。")).code, "git_missing");
        assert_eq!(classify(&Error::invalid("另一处 WordGit 正在处理这个文档或其所在项目，请稍后重试。")).code, "busy");
        assert_eq!(classify(&Error::invalid("分支或版本历史已变化。请刷新后再操作。")).code, "stale");
        assert_eq!(classify(&Error::invalid("WordGit 需要可直接读取的本地 .docx。云文档请先另存一份到本地文件夹。")).code, "cloud_document");
        assert_eq!(classify(&Error::invalid("请选择两个版本。")), Classified { code: "invalid", hint: None });
        assert_eq!(classify(&Error::data("项目标记文件已损坏")).code, "data");
    }

    #[test]
    fn remote_failures_read_only_git_output() {
        let remote = |detail: &str| classify(&Error::invalid(format!("{REMOTE_FAILED_PREFIX}\n{detail}"))).code;
        assert_eq!(remote("fatal: Authentication failed for 'https://example.com/a.git/'"), "auth_failed");
        assert_eq!(remote("fatal: unable to access 'https://example.com/a.git/': The requested URL returned error: 403"), "auth_failed");
        assert_eq!(remote("! [rejected]        main -> main (fetch first)"), "push_rejected");
        assert_eq!(remote("fatal: unable to access 'https://example.com/': Could not resolve host: example.com"), "network");
        assert_eq!(remote("fatal: unable to access 'https://example.com/': Failed to connect: Connection timed out"), "timeout");
        assert_eq!(remote("fatal: repository not found"), "remote_failed");
        // The URL in Git's output is not mistaken for a cloud document.
        assert_eq!(remote("fatal: 'https://example.com/x.git' does not appear to be a git repository"), "remote_failed");
    }
}
