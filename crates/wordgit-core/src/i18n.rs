//! Kernel text in several languages.
//!
//! Every user-facing string of the kernel lives in `shared/i18n/<language>/kernel.json` in the repository,
//! embedded at build time; `shared/i18n/zh-CN` is the base language and every other folder has the
//! same keys and `{name}` placeholders (`node scripts/generate-ui.js --check` and the tests below
//! verify this). Code refers to text by key with [`t!`](crate::t):
//!
//! ```ignore
//! t!("commit.done", id = short(&id))
//! t!("remote.fetched", behind)          // `behind` stands for `behind = behind`
//! ```
//!
//! The language is process-wide. The service sets it from its settings (`"auto"` follows the
//! operating system's interface language); before that, and in tests, it is the base language.
//! `WORDGIT_LANGUAGE` forces one (tests and scripts).

use std::collections::HashMap;
use std::fmt::{Display, Write};
use std::sync::atomic::{AtomicUsize, Ordering};
use std::sync::OnceLock;

/// Language folders, base language first. Keep in step with the `shared/i18n/` folders.
pub const LANGUAGES: &[&str] = &["zh-CN", "en"];

const SOURCES: &[&str] = &[include_str!("../../../shared/i18n/zh-CN/kernel.json"), include_str!("../../../shared/i18n/en/kernel.json")];

static CURRENT: AtomicUsize = AtomicUsize::new(usize::MAX);

fn tables() -> &'static Vec<HashMap<String, String>> {
    static TABLES: OnceLock<Vec<HashMap<String, String>>> = OnceLock::new();
    TABLES.get_or_init(|| {
        SOURCES
            .iter()
            .map(|source| {
                let value: serde_json::Value = serde_json::from_str(source).expect("i18n kernel.json is valid JSON");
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
}

/// `"auto"`, an exact code or a language prefix (`zh-TW` → `zh-CN`) → index into [`LANGUAGES`].
/// Unknown languages fall back to English, the most widely read second language.
fn resolve_index(setting: &str) -> usize {
    let setting = setting.trim();
    let wanted = if setting.is_empty() || setting.eq_ignore_ascii_case("auto") { system_language() } else { setting.to_string() };
    if let Some(index) = LANGUAGES.iter().position(|code| code.eq_ignore_ascii_case(&wanted)) {
        return index;
    }
    let prefix = wanted.split(['-', '_', '.']).next().unwrap_or("").to_ascii_lowercase();
    LANGUAGES
        .iter()
        .position(|code| code.split('-').next().unwrap_or("").eq_ignore_ascii_case(&prefix))
        .or_else(|| LANGUAGES.iter().position(|code| *code == "en"))
        .unwrap_or(0)
}

/// The language code `setting` stands for (see [`set_language`]).
pub fn resolve(setting: &str) -> &'static str {
    LANGUAGES[resolve_index(setting)]
}

/// Switches the process to `setting` (`"auto"` or a language code); returns the code in use.
/// `WORDGIT_LANGUAGE` overrides the setting.
pub fn set_language(setting: &str) -> &'static str {
    let forced = std::env::var("WORDGIT_LANGUAGE").ok().filter(|value| !value.trim().is_empty());
    let index = resolve_index(forced.as_deref().unwrap_or(setting));
    CURRENT.store(index, Ordering::Relaxed);
    LANGUAGES[index]
}

/// The language code in use.
pub fn language() -> &'static str {
    LANGUAGES[current()]
}

fn current() -> usize {
    let index = CURRENT.load(Ordering::Relaxed);
    if index < LANGUAGES.len() {
        return index;
    }
    // Until the service applies its settings: `WORDGIT_LANGUAGE`, else the base language, so
    // library users and tests get stable text.
    let index = match std::env::var("WORDGIT_LANGUAGE") {
        Ok(value) if !value.trim().is_empty() => resolve_index(&value),
        _ => 0,
    };
    CURRENT.store(index, Ordering::Relaxed);
    index
}

/// The operating system's interface language as a BCP 47-like code (`zh-CN`, `en-US`, …).
pub fn system_language() -> String {
    #[cfg(windows)]
    {
        // LANGID: the low 10 bits are the primary language; 0x04 is Chinese.
        let id = unsafe { windows_sys::Win32::Globalization::GetUserDefaultUILanguage() };
        if id & 0x3ff == 0x04 {
            "zh-CN".into()
        } else {
            "en-US".into()
        }
    }
    #[cfg(not(windows))]
    {
        // POSIX order of precedence; "C"/"POSIX" mean no preference.
        for name in ["LC_ALL", "LC_MESSAGES", "LANG"] {
            if let Ok(value) = std::env::var(name) {
                let value = value.trim();
                if !value.is_empty() && value != "C" && value != "POSIX" {
                    return value.replace('_', "-");
                }
            }
        }
        #[cfg(target_os = "macos")]
        if let Ok(output) = std::process::Command::new("defaults").args(["read", "-g", "AppleLanguages"]).output() {
            let text = String::from_utf8_lossy(&output.stdout);
            if let Some(first) = text.split('"').nth(1) {
                return first.to_string();
            }
        }
        "en-US".into()
    }
}

/// The text of `key` in the current language, falling back to the base language and then to the
/// key itself (a missing key is a build-time error in `generate-ui.js --check`).
pub fn text(key: &str) -> &'static str {
    let tables = tables();
    tables[current()].get(key).or_else(|| tables[0].get(key)).map(String::as_str).unwrap_or_else(|| {
        // Leak once per unknown key so the signature can stay `&'static str`.
        static MISSING: OnceLock<std::sync::Mutex<HashMap<String, &'static str>>> = OnceLock::new();
        let mut missing = MISSING.get_or_init(Default::default).lock().unwrap_or_else(|p| p.into_inner());
        missing.entry(key.to_string()).or_insert_with(|| Box::leak(key.to_string().into_boxed_str()))
    })
}

/// The text of `key` in a given language (used where a caller needs a specific language, e.g.
/// classification rules that must recognise messages in every language).
pub fn text_in(language: &str, key: &str) -> Option<&'static str> {
    let index = LANGUAGES.iter().position(|code| *code == language)?;
    tables()[index].get(key).map(String::as_str)
}

/// Fills `{name}` placeholders of `key`'s text. Unknown placeholders are left as they are.
pub fn format(key: &str, values: &[(&str, &dyn Display)]) -> String {
    fill(text(key), values)
}

pub fn fill(template: &str, values: &[(&str, &dyn Display)]) -> String {
    let mut out = String::with_capacity(template.len() + 16);
    let mut rest = template;
    while let Some(start) = rest.find('{') {
        out.push_str(&rest[..start]);
        let after = &rest[start + 1..];
        match after.find('}') {
            Some(end) => {
                let name = &after[..end];
                match values.iter().find(|(candidate, _)| *candidate == name) {
                    Some((_, value)) => {
                        let _ = write!(out, "{value}");
                    }
                    None => {
                        out.push('{');
                        out.push_str(name);
                        out.push('}');
                    }
                }
                rest = &after[end + 1..];
            }
            None => {
                out.push_str(&rest[start..]);
                rest = "";
            }
        }
    }
    out.push_str(rest);
    out
}

/// Kernel text by key: `t!("group.name")` or `t!("group.name", a = expr, b)` (`b` means `b = b`).
/// Returns a `String`.
#[macro_export]
macro_rules! t {
    ($key:literal) => {
        $crate::i18n::text($key).to_string()
    };
    ($key:literal, $($name:ident $(= $value:expr)?),+ $(,)?) => {
        $crate::i18n::format($key, &[$((stringify!($name), &$crate::__t_value!($name $(, $value)?) as &dyn ::std::fmt::Display)),+])
    };
}

#[doc(hidden)]
#[macro_export]
macro_rules! __t_value {
    ($name:ident) => {
        $name
    };
    ($name:ident, $value:expr) => {
        $value
    };
}

#[cfg(test)]
mod tests {
    use super::*;

    fn placeholders(text: &str) -> Vec<String> {
        let mut found: Vec<String> = text.split('{').skip(1).filter_map(|part| part.split_once('}').map(|(name, _)| name.to_string())).collect();
        found.sort();
        found
    }

    #[test]
    fn every_language_has_the_base_keys_and_placeholders() {
        let tables = tables();
        assert_eq!(tables.len(), LANGUAGES.len());
        for (index, table) in tables.iter().enumerate().skip(1) {
            for (key, base) in &tables[0] {
                let translated = table.get(key).unwrap_or_else(|| panic!("{} lacks {key}", LANGUAGES[index]));
                assert_eq!(placeholders(base), placeholders(translated), "{key} in {}", LANGUAGES[index]);
            }
            for key in table.keys() {
                assert!(tables[0].contains_key(key), "{} has extra key {key}", LANGUAGES[index]);
            }
        }
    }

    #[test]
    fn resolves_languages_and_fills_placeholders() {
        assert_eq!(resolve("zh-CN"), "zh-CN");
        assert_eq!(resolve("zh-TW"), "zh-CN");
        assert_eq!(resolve("en-GB"), "en");
        assert_eq!(resolve("fr"), "en");
        let value = 3;
        assert_eq!(fill("{n} of {total} {unknown}", &[("n", &value), ("total", &"5")]), "3 of 5 {unknown}");
        assert_eq!(fill("no braces", &[]), "no braces");
    }
}
