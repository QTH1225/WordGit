//! `diagnostics/export`: one redacted `.zip` a user can attach to an issue report.
//!
//! Contents: `README.txt`, the add-in's own report (`report.txt`), the kernel's view of the
//! environment (`kernel.json`: versions, system, Git, a settings summary) and recent logs
//! (`logs/`). Everything passes through [`scrub`], which removes the user's folders, the
//! service token, the stored API key, bearer and well-known access tokens, and credentials in
//! URLs. Documents and history are never included.

use crate::ops::Context;
use serde::Deserialize;
use serde_json::{json, Value};
use std::path::{Path, PathBuf};
use wordgit_core::docx::ZipWriter;
use wordgit_core::paths::{compact_utc, format_utc, home_dir, now_seconds};
use wordgit_core::{t, Result};

/// Logs are cut to their last part; a diagnostics package should stay small enough to attach.
const LOG_LIMIT: usize = 512 * 1024;

#[derive(Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct ExportRequest {
    /// The add-in's diagnostics text (already redacted there; redacted again here).
    pub report: String,
    /// Recent lines of the add-in's own log, if it keeps one.
    pub client_log: String,
    /// `"word"` or `"wps"`; names the add-in log inside the package.
    pub client: String,
    /// Folder or `.zip` path to write to; defaults to `<root>/diagnostics/`.
    pub target: Option<PathBuf>,
}

pub fn export(ctx: &Context, token: &str, request: &ExportRequest) -> Result<Value> {
    let secrets: Vec<String> = [token.to_string(), ctx.settings.api_key().unwrap_or_default()]
        .into_iter()
        .filter(|secret| secret.len() >= 6)
        .collect();
    let clean = |text: &str| scrub(text, &secrets);
    let now = now_seconds();
    let name = format!("WordGit-diagnostics-{}.zip", compact_utc(now));
    let file = match &request.target {
        Some(target) if target.extension().is_some_and(|e| e.eq_ignore_ascii_case("zip")) => target.clone(),
        Some(target) => target.join(&name),
        None => ctx.paths.root.join("diagnostics").join(&name),
    };
    if let Some(parent) = file.parent() {
        std::fs::create_dir_all(parent)?;
    }

    let settings = ctx.settings.get();
    let kernel = json!({
        "service": ctx.ping(),
        "language": { "setting": settings.language, "effective": wordgit_core::i18n::language(), "system": wordgit_core::i18n::system_language() },
        "settings": {
            "authorNameSet": !settings.author.name.is_empty(),
            "authorEmailSet": !settings.author.email.is_empty(),
            "aiConfigured": !settings.ai.base_url.is_empty() && !settings.ai.model.is_empty(),
            "aiHost": host_of(&settings.ai.base_url),
            "aiModel": settings.ai.model,
            "aiStyle": settings.ai.style,
            "apiKeyStored": !settings.ai.api_key.is_empty(),
            "secretProtection": wordgit_core::secret::scheme(),
            "betaUpdates": settings.updates.beta,
            "reminder": { "enabled": settings.reminder.enabled, "minutes": settings.reminder.minutes },
        },
        "repositories": count_entries(&ctx.paths.repositories()),
        "sessions": count_entries(&ctx.paths.sessions()),
        "customDataDirectory": ctx.paths.has_custom_data_directory(),
    });

    let mut entries: Vec<(String, String)> = vec![
        ("README.txt".into(), t!("diagnostics.readme", time = format_utc(now) + " UTC", version = env!("CARGO_PKG_VERSION"))),
        ("report.txt".into(), clean(&request.report)),
        ("kernel.json".into(), clean(&serde_json::to_string_pretty(&kernel).unwrap_or_default())),
    ];
    let log = ctx.paths.log_file();
    let previous = log.with_extension("log.1");
    entries.push(("logs/wordgit.log".into(), clean(&tail(&log).unwrap_or_else(|| t!("diagnostics.missingLog")))));
    if let Some(text) = tail(&previous) {
        entries.push(("logs/wordgit.log.1".into(), clean(&text)));
    }
    if !request.client_log.trim().is_empty() {
        let client = if request.client.chars().all(|c| c.is_ascii_alphanumeric()) && !request.client.is_empty() { request.client.as_str() } else { "addin" };
        entries.push((format!("logs/{client}.log"), clean(&last_part(&request.client_log))));
    }

    let temporary = wordgit_core::fsutil::sibling(&file, ".tmp");
    {
        let output = std::io::BufWriter::new(std::fs::File::create(&temporary)?);
        let mut zip = ZipWriter::new(output);
        for (entry_name, text) in &entries {
            let mut entry = zip.start_entry(entry_name)?;
            zip.write_entry(&mut entry, text.as_bytes())?;
            zip.end_entry(entry)?;
        }
        use std::io::Write;
        let mut output = zip.finish()?;
        output.flush()?;
    }
    std::fs::rename(&temporary, &file)?;
    Ok(json!({
        "file": file,
        "folder": file.parent(),
        "entries": entries.iter().map(|(entry_name, _)| entry_name.clone()).collect::<Vec<_>>(),
    }))
}

fn count_entries(folder: &Path) -> usize {
    std::fs::read_dir(folder).map(|entries| entries.count()).unwrap_or(0)
}

fn host_of(url: &str) -> String {
    let rest = url.split_once("://").map(|(_, rest)| rest).unwrap_or(url);
    let authority = rest.split(['/', '?', '#']).next().unwrap_or("");
    authority.rsplit('@').next().unwrap_or("").to_string()
}

fn tail(path: &Path) -> Option<String> {
    let bytes = std::fs::read(path).ok()?;
    Some(last_part(&String::from_utf8_lossy(&bytes)))
}

fn last_part(text: &str) -> String {
    if text.len() <= LOG_LIMIT {
        return text.to_string();
    }
    let mut start = text.len() - LOG_LIMIT;
    while !text.is_char_boundary(start) {
        start += 1;
    }
    // Start at a line boundary.
    let start = text[start..].find('\n').map(|offset| start + offset + 1).unwrap_or(start);
    format!("…\n{}", &text[start..])
}

/// Removes personal and secret data from diagnostics text: the home folder (as `~`), the user
/// name, the given `secrets` (service token, API key), `Bearer` / `x-wordgit-token` values,
/// well-known token formats (`sk-…`, `ghp_…`, `glpat-…`, …) and user info in URLs.
pub fn scrub(text: &str, secrets: &[String]) -> String {
    let mut out = text.to_string();
    for secret in secrets {
        out = out.replace(secret.as_str(), "[REDACTED]");
    }
    let home = home_dir().to_string_lossy().into_owned();
    if home.len() > 3 {
        out = replace_ignore_case(&out, &home, "~");
        out = replace_ignore_case(&out, &home.replace('\\', "/"), "~");
        out = replace_ignore_case(&out, &home.replace('\\', "\\\\"), "~");
    }
    for variable in ["USERNAME", "USER"] {
        if let Ok(user) = std::env::var(variable) {
            if user.len() >= 3 {
                out = replace_word(&out, &user, "<user>");
            }
        }
    }
    out = redact_after(&out, "bearer ", 8);
    out = redact_after(&out, "x-wordgit-token: ", 8);
    out = redact_after(&out, "x-wordgit-token=", 8);
    out = redact_after(&out, "\"token\": \"", 8);
    for prefix in ["sk-", "ghp_", "gho_", "ghu_", "ghs_", "github_pat_", "glpat-"] {
        out = redact_token(&out, prefix, 12);
    }
    redact_url_credentials(&out)
}

fn token_char(c: char) -> bool {
    c.is_ascii_alphanumeric() || "._-+/=".contains(c)
}

fn replace_ignore_case(text: &str, needle: &str, replacement: &str) -> String {
    if needle.is_empty() {
        return text.to_string();
    }
    let lower_text = text.to_lowercase();
    let lower_needle = needle.to_lowercase();
    if lower_text.len() != text.len() {
        return text.replace(needle, replacement); // case mapping changed byte lengths
    }
    let mut out = String::with_capacity(text.len());
    let mut index = 0;
    while let Some(found) = lower_text[index..].find(&lower_needle) {
        out.push_str(&text[index..index + found]);
        out.push_str(replacement);
        index += found + needle.len();
    }
    out.push_str(&text[index..]);
    out
}

/// Replaces `word` where it is not part of a longer identifier.
fn replace_word(text: &str, word: &str, replacement: &str) -> String {
    let mut out = String::with_capacity(text.len());
    let mut index = 0;
    while let Some(found) = text[index..].find(word) {
        let start = index + found;
        let end = start + word.len();
        let before = text[..start].chars().next_back();
        let after = text[end..].chars().next();
        let boundary = |c: Option<char>| c.is_none_or(|c| !c.is_alphanumeric() && c != '_');
        out.push_str(&text[index..start]);
        out.push_str(if boundary(before) && boundary(after) { replacement } else { word });
        index = end;
    }
    out.push_str(&text[index..]);
    out
}

/// After each (case-insensitive) `marker`, replaces a following token of at least `min` chars.
fn redact_after(text: &str, marker: &str, min: usize) -> String {
    let lower = text.to_lowercase();
    if lower.len() != text.len() {
        return text.to_string();
    }
    let mut out = String::with_capacity(text.len());
    let mut index = 0;
    while let Some(found) = lower[index..].find(marker) {
        let value_start = index + found + marker.len();
        out.push_str(&text[index..value_start]);
        let length: usize = text[value_start..].chars().take_while(|&c| token_char(c)).map(char::len_utf8).sum();
        if length >= min {
            out.push_str("[REDACTED]");
        } else {
            out.push_str(&text[value_start..value_start + length]);
        }
        index = value_start + length;
    }
    out.push_str(&text[index..]);
    out
}

fn redact_token(text: &str, prefix: &str, min: usize) -> String {
    let mut out = String::with_capacity(text.len());
    let mut index = 0;
    while let Some(found) = text[index..].find(prefix) {
        let start = index + found;
        let before_ok = text[..start].chars().next_back().is_none_or(|c| !token_char(c));
        let length: usize = text[start + prefix.len()..].chars().take_while(|&c| token_char(c)).map(char::len_utf8).sum();
        out.push_str(&text[index..start]);
        if before_ok && length >= min {
            out.push_str("[REDACTED]");
        } else {
            out.push_str(&text[start..start + prefix.len() + length]);
        }
        index = start + prefix.len() + length;
    }
    out.push_str(&text[index..]);
    out
}

/// `scheme://user:password@host` and `scheme://token@host` → `scheme://[REDACTED]@host`.
fn redact_url_credentials(text: &str) -> String {
    let mut out = String::with_capacity(text.len());
    let mut index = 0;
    while let Some(found) = text[index..].find("://") {
        let authority_start = index + found + 3;
        out.push_str(&text[index..authority_start]);
        let authority_end = text[authority_start..]
            .find(|c: char| c == '/' || c.is_whitespace() || c == '"' || c == '\'' || c == '>' || c == ')')
            .map(|offset| authority_start + offset)
            .unwrap_or(text.len());
        let authority = &text[authority_start..authority_end];
        match authority.rfind('@') {
            Some(at) => {
                out.push_str("[REDACTED]");
                out.push_str(&authority[at..]);
            }
            None => out.push_str(authority),
        }
        index = authority_end;
    }
    out.push_str(&text[index..]);
    out
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn scrubs_secrets_and_personal_data() {
        let home = home_dir().to_string_lossy().into_owned();
        let text = format!(
            "path {home}\\Documents\\论文.docx\nAuthorization: Bearer abcdefghijklmnop\nkey sk-abcdefghijklmnopqrstu and ghp_ABCDEFGHIJKLMNOP\nhttps://alice:secret@github.com/a/b.git and https://ghp_tok@gitee.com/x\ntoken 0123456789abcdef"
        );
        let clean = scrub(&text, &["0123456789abcdef".to_string()]);
        if home.len() > 3 {
            assert!(!clean.contains(&home), "{clean}");
            assert!(clean.contains("~\\Documents\\论文.docx"), "{clean}");
        }
        assert!(!clean.contains("abcdefghijklmnop"), "{clean}");
        assert!(!clean.contains("sk-abc"), "{clean}");
        assert!(!clean.contains("ghp_ABC"), "{clean}");
        assert!(!clean.contains("alice:secret"), "{clean}");
        assert!(clean.contains("https://[REDACTED]@github.com/a/b.git"), "{clean}");
        assert!(clean.contains("https://[REDACTED]@gitee.com/x"), "{clean}");
        assert!(!clean.contains("0123456789abcdef"), "{clean}");
        assert_eq!(host_of("https://user@api.deepseek.com/v1"), "api.deepseek.com");
    }

    #[test]
    fn keeps_the_end_of_long_logs() {
        let long = "x".repeat(LOG_LIMIT) + "\nlast line";
        let part = last_part(&long);
        assert!(part.ends_with("last line"));
        assert!(part.len() < long.len());
    }
}
