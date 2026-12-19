//! Error classification shared by every client: a stable machine `code` plus an optional
//! user-facing troubleshooting hint. Kernel errors are classified from their variant and source
//! first; the text rules cover the rest and the messages clients raise themselves (COM sharing
//! violations, cloud paths, HTTP failures), which they send to `ui/hint`.
//!
//! "The kernel is unreachable" can never be answered here; clients keep that one hint locally.

use serde::Deserialize;
use serde_json::{json, Value};
use std::collections::HashMap;
use std::sync::OnceLock;
use wordgit_core::git::{is_login_timeout, remote_failure_detail};
use wordgit_core::{i18n, Error};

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

/// The hint for a code in the current language (`hint.*` keys); `None` when the message already
/// says what to do.
pub fn hint(code: &str) -> Option<&'static str> {
    let key = match code {
        "file_locked" => "hint.fileLocked",
        "cloud_document" => "hint.cloudDocument",
        "git_missing" if cfg!(windows) => "hint.gitMissingWindows",
        "git_missing" => "hint.gitMissingOther",
        "login_timeout" => "hint.loginTimeout",
        "auth_failed" => "hint.authFailed",
        "push_rejected" => "hint.pushRejected",
        "timeout" => "hint.timeout",
        "network" => "hint.network",
        _ => return None,
    };
    Some(i18n::text(key))
}

/// Text rules in priority order; needles match case-insensitively anywhere in the message.
///
/// ASCII needles are Git's own output and English operating-system or library errors. Chinese
/// needles are Chinese operating-system errors and WordGit's own text: wherever a Chinese needle
/// occurs in a text of the base language (kernel or add-in), that text in every other language
/// is a needle of the rule too (see [`rules`]), so WordGit's messages are recognised whatever the
/// interface language.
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
    ("binding_conflict", &["此路径可能已换成另一份文档"]),
    ("stale", &["请刷新", "已变化", "历史已更新", "分支已更新", "操作已过期", "请重新拉取"]),
];

/// Kernel and add-in text of every language, in the order of [`i18n::LANGUAGES`].
const CATALOGUES: &[[&str; 2]] = &[
    [include_str!("../../../shared/i18n/zh-CN/kernel.json"), include_str!("../../../shared/i18n/zh-CN/ui.json")],
    [include_str!("../../../shared/i18n/en/kernel.json"), include_str!("../../../shared/i18n/en/ui.json")],
];

/// Shorter translated parts are too generic to identify a message.
const MIN_TRANSLATED_NEEDLE: usize = 8;

/// `tables[language][file]`: key → text.
fn tables() -> Vec<Vec<HashMap<String, String>>> {
    CATALOGUES
        .iter()
        .map(|files| {
            files
                .iter()
                .map(|source| {
                    let value: Value = serde_json::from_str(source).unwrap_or(Value::Null);
                    value
                        .as_object()
                        .into_iter()
                        .flatten()
                        .filter(|(key, _)| !key.starts_with('$'))
                        .filter_map(|(key, text)| text.as_str().map(|text| (key.clone(), text.to_string())))
                        .collect()
                })
                .collect()
        })
        .collect()
}

/// The longest run of `text` outside `{placeholder}`s, trimmed: the part every message built
/// from the text contains verbatim.
fn literal_part(text: &str) -> &str {
    let mut best = "";
    let mut rest = text;
    loop {
        let (before, after) = match rest.find('{') {
            Some(start) => (&rest[..start], rest[start..].find('}').map(|end| &rest[start + end + 1..])),
            None => (rest, None),
        };
        let before = before.trim();
        if before.chars().count() > best.chars().count() {
            best = before;
        }
        match after {
            Some(next) => rest = next,
            None => return best,
        }
    }
}

/// [`RULES`] with every needle lower-cased (ASCII only: the Chinese needles have no case) and
/// the translated texts that contain a Chinese needle added.
fn rules() -> &'static [(&'static str, Vec<String>)] {
    static RULES_ALL: OnceLock<Vec<(&'static str, Vec<String>)>> = OnceLock::new();
    RULES_ALL.get_or_init(|| {
        let tables = tables();
        RULES
            .iter()
            .map(|(code, needles)| {
                let mut all: Vec<String> = needles.iter().map(|needle| needle.to_ascii_lowercase()).collect();
                let chinese: Vec<String> = needles.iter().filter(|needle| !needle.is_ascii()).map(|needle| needle.to_ascii_lowercase()).collect();
                for (file, base) in tables.first().into_iter().flatten().enumerate() {
                    for (key, text) in base {
                        let text = text.to_ascii_lowercase();
                        if !chinese.iter().any(|needle| text.contains(needle.as_str())) {
                            continue;
                        }
                        for language in tables.iter().skip(1) {
                            let Some(translated) = language.get(file).and_then(|table| table.get(key)) else { continue };
                            let part = literal_part(translated);
                            if part.chars().count() >= MIN_TRANSLATED_NEEDLE {
                                all.push(part.to_ascii_lowercase());
                            }
                        }
                    }
                }
                all.sort();
                all.dedup();
                (*code, all)
            })
            .collect()
    })
}

/// The first text rule matching `message`, among `codes` when given.
fn match_rules(message: &str, codes: Option<&[&str]>) -> Option<&'static str> {
    let text = message.to_ascii_lowercase();
    rules()
        .iter()
        .filter(|(code, _)| codes.is_none_or(|codes| codes.contains(code)))
        .find(|(_, needles)| needles.iter().any(|needle| text.contains(needle.as_str())))
        .map(|(code, _)| *code)
}

/// Classifies text: a failed remote operation by Git's own explanation after its first line (the
/// first line mentions every case), anything else by the text rules.
fn classify_text(message: &str) -> Option<&'static str> {
    match remote_failure_detail(message) {
        Some(detail) => Some(match_rules(detail, Some(&["auth_failed", "push_rejected", "timeout", "network"])).unwrap_or("remote_failed")),
        None => match_rules(message, None),
    }
}

/// Classifies a message raised outside the kernel (or any text); `unknown` when nothing matches.
pub fn classify_message(message: &str) -> Classified {
    Classified::of(classify_text(message).unwrap_or("unknown"))
}

/// Classifies a kernel error: by variant and source first, then by the text rules, and finally
/// falls back to the error kind (`invalid`, `data`, `io`, `timeout`).
pub fn classify(error: &Error) -> Classified {
    match error {
        Error::Cancelled => return Classified::of("cancelled"),
        Error::Timeout(text) if is_login_timeout(text) => return Classified::of("login_timeout"),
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
        Error::Invalid(_) | Error::Data(_) => {}
    }
    Classified::of(classify_text(&error.to_string()).unwrap_or(error.kind()))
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
    use wordgit_core::git::login_timeout_message;

    fn code(message: &str) -> &'static str {
        classify_message(message).code
    }

    fn english(key: &str) -> &'static str {
        i18n::text_in("en", key).unwrap_or_else(|| panic!("en lacks {key}"))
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
        assert_eq!(classify_message("被占用").hint, Some(i18n::text("hint.fileLocked")));
        assert_eq!(classify_message("SharePoint").hint, Some(i18n::text("hint.cloudDocument")));
        let git = classify_message("找不到 git。请先安装 Xcode 命令行工具");
        assert_eq!(git.code, "git_missing");
        assert_eq!(git.hint, Some(i18n::text(if cfg!(windows) { "hint.gitMissingWindows" } else { "hint.gitMissingOther" })));
        assert_eq!(hint("busy"), None);
        assert_eq!(hint("stale"), None);
        assert_eq!(hint("cancelled"), None);
        assert_eq!(classify_message("SSL certificate problem").to_json(), json!({ "code": "network", "hint": i18n::text("hint.network") }));
    }

    #[test]
    fn kernel_errors_by_variant() {
        assert_eq!(classify(&Error::Cancelled).code, "cancelled");
        assert_eq!(
            classify(&Error::Timeout(login_timeout_message())),
            Classified { code: "login_timeout", hint: Some(i18n::text("hint.loginTimeout")) }
        );
        assert_eq!(classify(&Error::Timeout(english("git.loginTimeout").into())).code, "login_timeout");
        assert_eq!(classify(&Error::Timeout("Git 操作超时。".into())).code, "timeout");
        let denied = std::io::Error::from(std::io::ErrorKind::PermissionDenied);
        assert_eq!(classify(&Error::Io(denied)).code, "file_locked");
        let missing = std::io::Error::from(std::io::ErrorKind::NotFound);
        assert_eq!(classify(&Error::Io(missing)).code, "io");
        #[cfg(windows)]
        assert_eq!(classify(&Error::Io(std::io::Error::from_raw_os_error(32))).code, "file_locked");
        assert_eq!(classify(&Error::invalid("无法启动 git，请确认已安装 Git。")).code, "git_missing");
        assert_eq!(classify(&Error::invalid("另一处 WordGit 正在处理这个文档或其所在项目，请稍后重试。")).code, "busy");
        assert_eq!(classify(&Error::invalid(i18n::text("binding.conflict"))), Classified { code: "binding_conflict", hint: None });
        assert_eq!(classify(&Error::invalid("分支或版本历史已变化。请刷新后再操作。")).code, "stale");
        assert_eq!(classify(&Error::invalid("WordGit 需要可直接读取的本地 .docx。云文档请先另存一份到本地文件夹。")).code, "cloud_document");
        assert_eq!(classify(&Error::invalid("请选择两个版本。")), Classified { code: "invalid", hint: None });
        assert_eq!(classify(&Error::data("项目标记文件已损坏")).code, "data");
    }

    #[test]
    fn kernel_messages_in_other_languages() {
        let expected: &[(&str, &[&str])] = &[
            ("git_missing", &["git.missingWindows", "git.missingMac", "git.missingLinux", "git.cannotStart"]),
            ("timeout", &["git.timeout", "mingit.netTimeout"]),
            ("network", &["mingit.netResolve", "mingit.netCertificate", "mingit.netProxyScript"]),
            ("busy", &["history.busy", "service.migrating", "service.busyBeforeMigrate"]),
            ("binding_conflict", &["binding.conflict"]),
            (
                "stale",
                &[
                    "history.stale", "history.importStale", "history.currentBranchChanged", "history.targetBranchChanged",
                    "history.branchesChangedRetry", "review.currentChanged", "remote.tipsChanged", "ops.branchChanged",
                    "ops.historyChanged", "ops.originalUpdatedDuringReview", "ops.sourceBranchUpdated", "ops.planExpired",
                    "ops.branchChangedDuringFetch",
                ],
            ),
            ("cloud_document", &["review.oneDrive", "ops.cloudDocument"]),
        ];
        for (code, keys) in expected {
            for key in *keys {
                assert_eq!(classify(&Error::invalid(english(key))).code, *code, "{key}");
            }
        }
        // Placeholders: the longest literal part identifies the message.
        let filled = i18n::fill(english("dataDirectory.unavailable"), &[("path", &"D:\\WordGit")]);
        assert_eq!(classify(&Error::invalid(filled)).code, "invalid");
        assert_eq!(literal_part("Branch {name} has changed since {time}; refresh."), "has changed since");
        assert_eq!(literal_part("{a}"), "");
    }

    /// A kernel message gets the same code in every language, so clients can rely on the code.
    #[test]
    fn every_language_classifies_kernel_text_alike() {
        let tables = tables();
        for (key, base) in &tables[0][0] {
            let expected = classify_text(base);
            for (index, language) in tables.iter().enumerate().skip(1) {
                if let Some(text) = language[0].get(key) {
                    assert_eq!(classify_text(text), expected, "{key} in {}: {text}", i18n::LANGUAGES[index]);
                }
            }
        }
    }

    #[test]
    fn catalogues_follow_the_languages() {
        assert_eq!(CATALOGUES.len(), i18n::LANGUAGES.len());
        for (index, files) in CATALOGUES.iter().enumerate() {
            for source in files {
                assert!(serde_json::from_str::<Value>(source).is_ok_and(|value| value.is_object()), "{}", i18n::LANGUAGES[index]);
            }
        }
    }

    #[test]
    fn remote_failures_read_only_git_output() {
        let remote = |detail: &str| classify(&Error::invalid(format!("{}\n{detail}", i18n::text("git.remoteFailed")))).code;
        assert_eq!(remote("fatal: Authentication failed for 'https://example.com/a.git/'"), "auth_failed");
        assert_eq!(remote("fatal: unable to access 'https://example.com/a.git/': The requested URL returned error: 403"), "auth_failed");
        assert_eq!(remote("! [rejected]        main -> main (fetch first)"), "push_rejected");
        assert_eq!(remote("fatal: unable to access 'https://example.com/': Could not resolve host: example.com"), "network");
        assert_eq!(remote("fatal: unable to access 'https://example.com/': Failed to connect: Connection timed out"), "timeout");
        assert_eq!(remote("fatal: repository not found"), "remote_failed");
        // The URL in Git's output is not mistaken for a cloud document.
        assert_eq!(remote("fatal: 'https://example.com/x.git' does not appear to be a git repository"), "remote_failed");
        // The first line in another language.
        let english_remote = classify(&Error::invalid(format!("{}\nfatal: repository not found", english("git.remoteFailed"))));
        assert_eq!(english_remote.code, "remote_failed");
    }
}
