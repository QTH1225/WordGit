//! User settings shared by the Word and WPS add-ins: interface language, commit signature, AI
//! commit-message service (the API key encrypted, see [`wordgit_core::secret`]), update channel
//! and the uncommitted-work reminder.
//!
//! Stored in `<root>/settings.json` next to `service.json`, so both editors read and write one
//! configuration through the service (`settings/get`, `settings/set`, `settings/secret`). The
//! file never holds the API key in clear text and is created readable by the owner only.

use serde::{Deserialize, Serialize};
use serde_json::{json, Value};
use std::path::{Path, PathBuf};
use std::sync::Mutex;
use wordgit_core::{i18n, secret, t, Error, Result};

pub const MIN_REMINDER_MINUTES: u32 = 5;
pub const MAX_REMINDER_MINUTES: u32 = 24 * 60;
pub const DEFAULT_RECENT_CLOSED_LIMIT: u32 = 10;
pub const MIN_RECENT_CLOSED_LIMIT: u32 = 0;
pub const MAX_RECENT_CLOSED_LIMIT: u32 = 50;
pub const MIN_PANE_SPLIT: u32 = 15;
pub const MAX_PANE_SPLIT: u32 = 85;
pub const DEFAULT_WORKSPACE_SPLIT: u32 = 66;
pub const DEFAULT_HISTORY_SPLIT: u32 = 42;

#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Settings {
    /// `"auto"` (follow the operating system) or a language code from [`i18n::LANGUAGES`].
    pub language: String,
    /// `"auto"` (follow Office / OS), `"light"`, or `"dark"`.
    pub theme: String,
    pub author: Author,
    pub ai: Ai,
    pub updates: Updates,
    pub reminder: Reminder,
    pub panes: Panes,
}

fn default_recent_closed_limit() -> u32 {
    DEFAULT_RECENT_CLOSED_LIMIT
}

fn default_workspace_dock() -> String {
    "left".into()
}

fn default_history_dock() -> String {
    "right".into()
}

fn default_tabs_position() -> String {
    "sidebar".into()
}

fn default_workspace_order() -> String {
    "files-first".into()
}

fn default_workspace_split() -> u32 {
    DEFAULT_WORKSPACE_SPLIT
}

fn default_history_order() -> String {
    "review-first".into()
}

fn default_history_split() -> u32 {
    DEFAULT_HISTORY_SPLIT
}

#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Panes {
    pub auto_open_workspace: bool,
    pub auto_open_history: bool,
    #[serde(default = "default_recent_closed_limit")]
    pub recent_closed_limit: u32,
    #[serde(default = "default_workspace_dock")]
    pub workspace_dock: String,
    #[serde(default = "default_history_dock")]
    pub history_dock: String,
    #[serde(default = "default_tabs_position")]
    pub tabs_position: String,
    pub hide_single_top_tab: bool,
    #[serde(default = "default_workspace_order")]
    pub workspace_order: String,
    #[serde(default = "default_workspace_split")]
    pub workspace_split: u32,
    #[serde(default = "default_history_order")]
    pub history_order: String,
    #[serde(default = "default_history_split")]
    pub history_split: u32,
}

impl Default for Panes {
    fn default() -> Self {
        Panes {
            auto_open_workspace: false,
            auto_open_history: false,
            recent_closed_limit: DEFAULT_RECENT_CLOSED_LIMIT,
            workspace_dock: default_workspace_dock(),
            history_dock: default_history_dock(),
            tabs_position: default_tabs_position(),
            hide_single_top_tab: false,
            workspace_order: default_workspace_order(),
            workspace_split: DEFAULT_WORKSPACE_SPLIT,
            history_order: default_history_order(),
            history_split: DEFAULT_HISTORY_SPLIT,
        }
    }
}

#[derive(Clone, Default, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Author {
    pub name: String,
    pub email: String,
}

#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Ai {
    pub base_url: String,
    pub model: String,
    /// `"detailed"` or `"concise"`.
    pub style: String,
    /// `"auto"` (follow UI language), `"zh-CN"`, or `"en"`.
    pub language: String,
    /// Optional extra user instruction appended to the system prompt.
    pub extra_prompt: String,
    /// Protected form from [`secret::protect`], never the key itself.
    pub api_key: String,
}

fn default_true() -> bool {
    true
}

#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Updates {
    pub beta: bool,
    #[serde(default = "default_true")]
    pub auto_check: bool,
}

impl Default for Updates {
    fn default() -> Self {
        Updates { beta: false, auto_check: true }
    }
}

#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct Reminder {
    pub enabled: bool,
    pub minutes: u32,
}

impl Default for Settings {
    fn default() -> Self {
        Settings {
            language: "auto".into(),
            theme: "auto".into(),
            author: Author::default(),
            ai: Ai::default(),
            updates: Updates::default(),
            reminder: Reminder::default(),
            panes: Panes::default(),
        }
    }
}

impl Default for Ai {
    fn default() -> Self {
        Ai {
            base_url: String::new(),
            model: String::new(),
            style: "detailed".into(),
            language: "auto".into(),
            extra_prompt: String::new(),
            api_key: String::new(),
        }
    }
}

impl Default for Reminder {
    fn default() -> Self {
        Reminder { enabled: true, minutes: 60 }
    }
}

/// `settings/set`: only the fields present change. `ai.apiKey` replaces the key (an empty
/// string removes it); `ai.clear` resets the whole AI section.
#[derive(Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct SettingsPatch {
    pub reset: bool,
    pub language: Option<String>,
    pub theme: Option<String>,
    pub author: Option<AuthorPatch>,
    pub ai: Option<AiPatch>,
    pub updates: Option<UpdatesPatch>,
    pub reminder: Option<ReminderPatch>,
    pub panes: Option<PanesPatch>,
}

#[derive(Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct PanesPatch {
    pub auto_open_workspace: Option<bool>,
    pub auto_open_history: Option<bool>,
    pub recent_closed_limit: Option<u32>,
    pub workspace_dock: Option<String>,
    pub history_dock: Option<String>,
    pub tabs_position: Option<String>,
    pub hide_single_top_tab: Option<bool>,
    pub workspace_order: Option<String>,
    pub workspace_split: Option<u32>,
    pub history_order: Option<String>,
    pub history_split: Option<u32>,
}

#[derive(Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct AuthorPatch {
    pub name: Option<String>,
    pub email: Option<String>,
}

#[derive(Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct AiPatch {
    pub base_url: Option<String>,
    pub model: Option<String>,
    pub style: Option<String>,
    pub language: Option<String>,
    pub extra_prompt: Option<String>,
    pub api_key: Option<String>,
    pub clear: bool,
}

#[derive(Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct UpdatesPatch {
    pub beta: Option<bool>,
    pub auto_check: Option<bool>,
}

#[derive(Default, Deserialize)]
#[serde(rename_all = "camelCase", default)]
pub struct ReminderPatch {
    pub enabled: Option<bool>,
    pub minutes: Option<u32>,
}

pub struct SettingsStore {
    path: PathBuf,
    current: Mutex<Settings>,
}

impl SettingsStore {
    /// Loads `<root>/settings.json` (defaults when missing or unreadable).
    pub fn open(root: &Path) -> SettingsStore {
        let path = root.join("settings.json");
        let (settings, problem) = match std::fs::read(&path) {
            Ok(bytes) => match serde_json::from_slice::<Settings>(&bytes) {
                Ok(settings) => (settings, None),
                Err(error) => (Settings::default(), Some(error.to_string())),
            },
            Err(error) if error.kind() == std::io::ErrorKind::NotFound => (Settings::default(), None),
            Err(error) => (Settings::default(), Some(error.to_string())),
        };
        if let Some(error) = problem {
            wordgit_core::paths::AppPaths::new(root).log_error(&t!("settings.unreadable", error));
        }
        SettingsStore { path, current: Mutex::new(settings) }
    }

    /// Makes the process speak the configured language (the service and the command line call
    /// this once at start) and installs the matching WPS ribbon.
    pub fn apply_language(&self) -> &'static str {
        let language = i18n::set_language(&self.get().language);
        self.apply_ribbon(language);
        language
    }

    fn apply_ribbon(&self, language: &str) {
        if let Some(root) = self.path.parent() {
            crate::install::apply_ribbon_language(root, language);
        }
    }

    pub fn get(&self) -> Settings {
        self.current.lock().unwrap_or_else(|p| p.into_inner()).clone()
    }

    /// The settings as the add-ins see them: no API key, only whether one is stored.
    pub fn view(&self) -> Value {
        view(&self.get())
    }

    pub fn update(&self, patch: &SettingsPatch) -> Result<Value> {
        let mut guard = self.current.lock().unwrap_or_else(|p| p.into_inner());
        let mut next = if patch.reset { Settings::default() } else { guard.clone() };
        if let Some(language) = &patch.language {
            let language = language.trim();
            if !language.eq_ignore_ascii_case("auto") && !i18n::LANGUAGES.contains(&language) {
                return Err(Error::invalid(t!("settings.badLanguage", language)));
            }
            next.language = if language.eq_ignore_ascii_case("auto") { "auto".into() } else { language.into() };
        }
        if let Some(theme) = &patch.theme {
            let normalized = theme.trim().to_ascii_lowercase();
            if normalized != "auto" && normalized != "light" && normalized != "dark" {
                return Err(Error::invalid(t!("settings.badTheme", theme)));
            }
            next.theme = normalized;
        }
        if let Some(author) = &patch.author {
            if let Some(name) = &author.name {
                next.author.name = wordgit_core::history::sanitize_identity(name);
            }
            if let Some(email) = &author.email {
                let email = email.trim();
                if !email.is_empty() && !valid_email(email) {
                    return Err(Error::invalid(t!("settings.badEmail")));
                }
                next.author.email = email.into();
            }
        }
        if let Some(ai) = &patch.ai {
            if ai.clear {
                next.ai = Ai::default();
            }
            if let Some(base_url) = &ai.base_url {
                let base_url = base_url.trim();
                if !base_url.is_empty() && !base_url.starts_with("http://") && !base_url.starts_with("https://") {
                    return Err(Error::invalid(t!("settings.badBaseUrl")));
                }
                next.ai.base_url = base_url.into();
            }
            if let Some(model) = &ai.model {
                next.ai.model = model.trim().into();
            }
            if let Some(style) = &ai.style {
                if style != "detailed" && style != "concise" {
                    return Err(Error::invalid(t!("settings.badStyle", style)));
                }
                next.ai.style = style.clone();
            }
            if let Some(ai_lang) = &ai.language {
                let ai_lang = ai_lang.trim();
                if !ai_lang.eq_ignore_ascii_case("auto") && !i18n::LANGUAGES.contains(&ai_lang) {
                    return Err(Error::invalid(t!("settings.badAiLanguage", language = ai_lang)));
                }
                next.ai.language = if ai_lang.eq_ignore_ascii_case("auto") { "auto".into() } else { ai_lang.into() };
            }
            if let Some(extra) = &ai.extra_prompt {
                next.ai.extra_prompt = extra.trim().chars().take(500).collect();
            }
            if let Some(key) = &ai.api_key {
                next.ai.api_key = secret::protect(key.trim())?;
            }
        }
        if let Some(updates) = &patch.updates {
            if let Some(beta) = updates.beta {
                next.updates.beta = beta;
            }
            if let Some(auto_check) = updates.auto_check {
                next.updates.auto_check = auto_check;
            }
        }
        if let Some(reminder) = &patch.reminder {
            if let Some(enabled) = reminder.enabled {
                next.reminder.enabled = enabled;
            }
            if let Some(minutes) = reminder.minutes {
                if !(MIN_REMINDER_MINUTES..=MAX_REMINDER_MINUTES).contains(&minutes) {
                    return Err(Error::invalid(t!("settings.badMinutes", min = MIN_REMINDER_MINUTES, max = MAX_REMINDER_MINUTES)));
                }
                next.reminder.minutes = minutes;
            }
        }
        if let Some(panes) = &patch.panes {
            if let Some(auto_open_workspace) = panes.auto_open_workspace {
                next.panes.auto_open_workspace = auto_open_workspace;
            }
            if let Some(auto_open_history) = panes.auto_open_history {
                next.panes.auto_open_history = auto_open_history;
            }
            if let Some(limit) = panes.recent_closed_limit {
                if !(MIN_RECENT_CLOSED_LIMIT..=MAX_RECENT_CLOSED_LIMIT).contains(&limit) {
                    return Err(Error::invalid(t!(
                        "settings.badRecentClosedLimit",
                        min = MIN_RECENT_CLOSED_LIMIT,
                        max = MAX_RECENT_CLOSED_LIMIT
                    )));
                }
                next.panes.recent_closed_limit = limit;
            }
            if let Some(dock) = &panes.workspace_dock {
                let normalized = dock.trim().to_ascii_lowercase();
                if normalized != "left" && normalized != "right" {
                    return Err(Error::invalid(t!("settings.badPaneDock", dock)));
                }
                next.panes.workspace_dock = normalized;
            }
            if let Some(dock) = &panes.history_dock {
                let normalized = dock.trim().to_ascii_lowercase();
                if normalized != "left" && normalized != "right" {
                    return Err(Error::invalid(t!("settings.badPaneDock", dock)));
                }
                next.panes.history_dock = normalized;
            }
            if let Some(pos) = &panes.tabs_position {
                let normalized = pos.trim().to_ascii_lowercase();
                if normalized != "sidebar" && normalized != "top" {
                    return Err(Error::invalid(t!("settings.badTabsPosition", position = pos)));
                }
                next.panes.tabs_position = normalized;
            }
            if let Some(hide_single) = panes.hide_single_top_tab {
                next.panes.hide_single_top_tab = hide_single;
            }
            if let Some(order) = &panes.workspace_order {
                let normalized = order.trim().to_ascii_lowercase();
                if normalized != "files-first" && normalized != "tabs-first" {
                    return Err(Error::invalid(t!("settings.badPaneOrder", order)));
                }
                next.panes.workspace_order = normalized;
            }
            if let Some(split) = panes.workspace_split {
                if !(MIN_PANE_SPLIT..=MAX_PANE_SPLIT).contains(&split) {
                    return Err(Error::invalid(t!("settings.badPaneSplit", min = MIN_PANE_SPLIT, max = MAX_PANE_SPLIT)));
                }
                next.panes.workspace_split = split;
            }
            if let Some(order) = &panes.history_order {
                let normalized = order.trim().to_ascii_lowercase();
                if normalized != "review-first" && normalized != "commits-first" {
                    return Err(Error::invalid(t!("settings.badPaneOrder", order)));
                }
                next.panes.history_order = normalized;
            }
            if let Some(split) = panes.history_split {
                if !(MIN_PANE_SPLIT..=MAX_PANE_SPLIT).contains(&split) {
                    return Err(Error::invalid(t!("settings.badPaneSplit", min = MIN_PANE_SPLIT, max = MAX_PANE_SPLIT)));
                }
                next.panes.history_split = split;
            }
        }
        write_private(&self.path, &serde_json::to_vec_pretty(&next).unwrap_or_default())?;
        if next.language != guard.language {
            let language = i18n::set_language(&next.language);
            self.apply_ribbon(language);
        }
        *guard = next;
        Ok(view(&guard))
    }

    /// The decrypted API key, for the add-in that sends the AI request.
    pub fn api_key(&self) -> Result<String> {
        secret::unprotect(&self.get().ai.api_key)
    }

    /// The commit author for a request: the configured name (or the editor's user name the
    /// add-in sent) with the configured email, as `Name <email>` (see
    /// [`wordgit_core::history::normalize_identity`]).
    pub fn identity(&self, requested: &str) -> String {
        let settings = self.get();
        let name = if settings.author.name.trim().is_empty() { requested.trim() } else { settings.author.name.trim() };
        let name = wordgit_core::history::split_identity(name).0;
        if settings.author.email.trim().is_empty() {
            name.to_string()
        } else {
            format!("{name} <{}>", settings.author.email.trim())
        }
    }

    /// Replaces the `author` field of an API request body with [`identity`](Self::identity).
    pub fn apply_identity(&self, body: &mut Value) {
        if let Some(object) = body.as_object_mut() {
            if let Some(author) = object.get("author").cloned() {
                let requested = author.as_str().unwrap_or("");
                object.insert("author".into(), Value::String(self.identity(requested)));
            }
        }
    }
}

fn view(settings: &Settings) -> Value {
    json!({
        "language": settings.language,
        "theme": settings.theme,
        "effectiveLanguage": i18n::language(),
        "languages": i18n::LANGUAGES,
        "author": { "name": settings.author.name, "email": settings.author.email },
        "ai": {
            "baseUrl": settings.ai.base_url,
            "model": settings.ai.model,
            "style": settings.ai.style,
            "language": settings.ai.language,
            "extraPrompt": settings.ai.extra_prompt,
            "hasApiKey": !settings.ai.api_key.is_empty(),
        },
        "updates": {
            "beta": settings.updates.beta,
            "autoCheck": settings.updates.auto_check,
        },
        "reminder": {
            "enabled": settings.reminder.enabled,
            "minutes": settings.reminder.minutes,
            "minMinutes": MIN_REMINDER_MINUTES,
            "maxMinutes": MAX_REMINDER_MINUTES,
        },
        "panes": {
            "autoOpenWorkspace": settings.panes.auto_open_workspace,
            "autoOpenHistory": settings.panes.auto_open_history,
            "recentClosedLimit": settings.panes.recent_closed_limit,
            "minRecentClosedLimit": MIN_RECENT_CLOSED_LIMIT,
            "maxRecentClosedLimit": MAX_RECENT_CLOSED_LIMIT,
            "workspaceDock": settings.panes.workspace_dock,
            "historyDock": settings.panes.history_dock,
            "tabsPosition": settings.panes.tabs_position,
            "hideSingleTopTab": settings.panes.hide_single_top_tab,
            "workspaceOrder": settings.panes.workspace_order,
            "workspaceSplit": settings.panes.workspace_split,
            "historyOrder": settings.panes.history_order,
            "historySplit": settings.panes.history_split,
            "minPaneSplit": MIN_PANE_SPLIT,
            "maxPaneSplit": MAX_PANE_SPLIT,
        },
        "secretProtection": secret::scheme(),
    })
}

fn valid_email(email: &str) -> bool {
    let Some((local, domain)) = email.rsplit_once('@') else { return false };
    !local.is_empty()
        && domain.contains('.')
        && !domain.starts_with('.')
        && !domain.ends_with('.')
        && !email.chars().any(|c| c.is_whitespace() || c.is_control() || "<>\"".contains(c))
}

/// Writes `bytes` atomically, readable by the owner only on Unix.
fn write_private(path: &Path, bytes: &[u8]) -> Result<()> {
    if let Some(parent) = path.parent() {
        std::fs::create_dir_all(parent)?;
    }
    let temporary = wordgit_core::fsutil::sibling(path, ".tmp");
    {
        let mut options = std::fs::OpenOptions::new();
        options.write(true).create(true).truncate(true);
        #[cfg(unix)]
        {
            use std::os::unix::fs::OpenOptionsExt;
            options.mode(0o600);
        }
        use std::io::Write;
        let mut file = options.open(&temporary)?;
        file.write_all(bytes)?;
        file.sync_all()?;
    }
    std::fs::rename(&temporary, path)?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn store() -> (SettingsStore, PathBuf) {
        let root = std::env::temp_dir().join(format!("wg-settings-{}", wordgit_core::random_hex(6)));
        std::fs::create_dir_all(&root).unwrap();
        (SettingsStore::open(&root), root)
    }

    fn patch(value: Value) -> SettingsPatch {
        serde_json::from_value(value).unwrap()
    }

    #[test]
    fn stores_settings_without_clear_text_keys() {
        let (store, root) = store();
        assert_eq!(store.view()["reminder"]["minutes"], 60);
        let view = store
            .update(&patch(json!({
                "author": { "name": "张三", "email": "zhang@example.com" },
                "ai": { "baseUrl": "https://api.deepseek.com/v1", "model": "deepseek-chat", "apiKey": "sk-secret-123456" },
                "reminder": { "minutes": 30 },
                "updates": { "beta": true }
            })))
            .unwrap();
        assert_eq!(view["ai"]["hasApiKey"], true);
        assert!(view["ai"].get("apiKey").is_none());
        let saved = std::fs::read_to_string(root.join("settings.json")).unwrap();
        assert!(!saved.contains("sk-secret-123456"));
        assert_eq!(store.api_key().unwrap(), "sk-secret-123456");
        assert_eq!(store.identity("Word User"), "张三 <zhang@example.com>");

        // A second store reads the same file (the other editor).
        let other = SettingsStore::open(&root);
        assert_eq!(other.api_key().unwrap(), "sk-secret-123456");
        assert_eq!(other.view()["updates"]["beta"], true);

        // Partial updates keep the rest; an empty key removes it.
        store.update(&patch(json!({
            "theme": "dark",
            "ai": { "apiKey": "", "language": "en", "extraPrompt": "Mention section numbers." },
            "updates": { "autoCheck": false },
            "panes": { "autoOpenWorkspace": true, "autoOpenHistory": true, "recentClosedLimit": 5 },
            "author": { "name": "" }
        }))).unwrap();
        assert_eq!(store.view()["theme"], "dark");
        assert_eq!(store.view()["ai"]["hasApiKey"], false);
        assert_eq!(store.view()["ai"]["model"], "deepseek-chat");
        assert_eq!(store.view()["ai"]["language"], "en");
        assert_eq!(store.view()["ai"]["extraPrompt"], "Mention section numbers.");
        assert_eq!(store.view()["updates"]["autoCheck"], false);
        assert_eq!(store.view()["panes"]["autoOpenWorkspace"], true);
        assert_eq!(store.view()["panes"]["autoOpenHistory"], true);
        assert_eq!(store.view()["panes"]["recentClosedLimit"], 5);
        assert_eq!(store.identity("Word User"), "Word User <zhang@example.com>");

        // Updating one startup pane option keeps the other and recentClosedLimit; 0 hides the list.
        store.update(&patch(json!({ "panes": { "autoOpenHistory": false } }))).unwrap();
        assert_eq!(store.view()["panes"]["autoOpenWorkspace"], true);
        assert_eq!(store.view()["panes"]["autoOpenHistory"], false);
        assert_eq!(store.view()["panes"]["recentClosedLimit"], 5);
        store.update(&patch(json!({ "panes": { "recentClosedLimit": 0 } }))).unwrap();
        assert_eq!(store.view()["panes"]["recentClosedLimit"], 0);
        store.update(&patch(json!({
            "panes": {
                "workspaceDock": "right",
                "historyDock": "left",
                "tabsPosition": "top",
                "hideSingleTopTab": true,
                "workspaceOrder": "tabs-first",
                "workspaceSplit": 40,
                "historyOrder": "commits-first",
                "historySplit": 30
            }
        }))).unwrap();
        assert_eq!(store.view()["panes"]["workspaceDock"], "right");
        assert_eq!(store.view()["panes"]["historyDock"], "left");
        assert_eq!(store.view()["panes"]["tabsPosition"], "top");
        assert_eq!(store.view()["panes"]["hideSingleTopTab"], true);
        assert_eq!(store.view()["panes"]["workspaceOrder"], "tabs-first");
        assert_eq!(store.view()["panes"]["workspaceSplit"], 40);
        assert_eq!(store.view()["panes"]["historyOrder"], "commits-first");
        assert_eq!(store.view()["panes"]["historySplit"], 30);

        // Reset restores defaults cleanly.
        let reset = store.update(&patch(json!({ "reset": true }))).unwrap();
        assert_eq!(reset["theme"], "auto");
        assert_eq!(reset["updates"]["autoCheck"], true);
        assert_eq!(reset["updates"]["beta"], false);
        assert_eq!(reset["ai"]["language"], "auto");
        assert_eq!(reset["ai"]["extraPrompt"], "");
        assert_eq!(reset["panes"]["autoOpenWorkspace"], false);
        assert_eq!(reset["panes"]["autoOpenHistory"], false);
        assert_eq!(reset["panes"]["recentClosedLimit"], DEFAULT_RECENT_CLOSED_LIMIT);
        assert_eq!(reset["panes"]["workspaceDock"], "left");
        assert_eq!(reset["panes"]["historyDock"], "right");
        assert_eq!(reset["panes"]["tabsPosition"], "sidebar");
        assert_eq!(reset["panes"]["hideSingleTopTab"], false);
        assert_eq!(reset["panes"]["workspaceOrder"], "files-first");
        assert_eq!(reset["panes"]["workspaceSplit"], DEFAULT_WORKSPACE_SPLIT);
        assert_eq!(reset["panes"]["historyOrder"], "review-first");
        assert_eq!(reset["panes"]["historySplit"], DEFAULT_HISTORY_SPLIT);
        let _ = std::fs::remove_dir_all(root);
    }

    #[test]
    fn rejects_invalid_values() {
        let (store, root) = store();
        assert!(store.update(&patch(json!({ "author": { "email": "not-an-email" } }))).is_err());
        assert!(store.update(&patch(json!({ "reminder": { "minutes": 1 } }))).is_err());
        assert!(store.update(&patch(json!({ "language": "xx" }))).is_err());
        assert!(store.update(&patch(json!({ "theme": "neon" }))).is_err());
        assert!(store.update(&patch(json!({ "ai": { "baseUrl": "ftp://x" } }))).is_err());
        assert!(store.update(&patch(json!({ "ai": { "language": "fr" } }))).is_err());
        assert!(store.update(&patch(json!({ "panes": { "recentClosedLimit": 51 } }))).is_err());
        assert!(store.update(&patch(json!({ "panes": { "workspaceDock": "center" } }))).is_err());
        assert!(store.update(&patch(json!({ "panes": { "historyDock": "bottom" } }))).is_err());
        assert!(store.update(&patch(json!({ "panes": { "tabsPosition": "floating" } }))).is_err());
        assert!(store.update(&patch(json!({ "panes": { "workspaceOrder": "random" } }))).is_err());
        assert!(store.update(&patch(json!({ "panes": { "historyOrder": "random" } }))).is_err());
        assert!(store.update(&patch(json!({ "panes": { "workspaceSplit": 5 } }))).is_err());
        assert!(store.update(&patch(json!({ "panes": { "historySplit": 95 } }))).is_err());
        let mut body = json!({ "document": "a.docx", "author": "Word User" });
        store.apply_identity(&mut body);
        assert_eq!(body["author"], "Word User");
        let _ = std::fs::remove_dir_all(root);
    }
}
