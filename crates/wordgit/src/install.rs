//! Deploying the WPS add-in and starting the service with the user's session.

use std::path::{Path, PathBuf};
use wordgit_core::paths::{home_dir, AppPaths};
use wordgit_core::{t, Error, Result};

#[cfg(target_os = "linux")]
pub mod linux;
#[cfg(target_os = "macos")]
pub mod macos;

pub const ADDIN_NAME: &str = "WordGit";

/// WPS's per-user add-in folder.
pub fn jsaddons_dir() -> PathBuf {
    #[cfg(windows)]
    {
        let base = std::env::var_os("APPDATA").map(PathBuf::from).unwrap_or_else(|| home_dir().join("AppData/Roaming"));
        base.join("kingsoft").join("wps").join("jsaddons")
    }
    #[cfg(target_os = "macos")]
    {
        home_dir().join("Library/Containers/com.kingsoft.wpsoffice.mac/Data/.kingsoft/wps/jsaddons")
    }
    #[cfg(all(unix, not(target_os = "macos")))]
    {
        home_dir().join(".local/share/Kingsoft/wps/jsaddons")
    }
}

/// Default location of the add-in files shipped with the binary.
pub fn bundled_addin() -> Option<PathBuf> {
    let exe = std::env::current_exe().ok()?;
    let folder = exe.parent()?;
    [folder.join("addin"), folder.join("addin-wps"), folder.join("../share/wordgit/addin"), folder.join("../../addins/wps"), folder.join("../../addin-wps")]
        .into_iter()
        .find(|candidate| candidate.join("ribbon.xml").is_file())
}

/// Default location of the Word for Mac (Office.js) add-in shipped with the binary.
pub fn bundled_word_addin() -> Option<PathBuf> {
    let exe = std::env::current_exe().ok()?;
    let folder = exe.parent()?;
    [folder.join("addin-word"), folder.join("addin-word-officejs"), folder.join("../../addins/word-officejs")]
        .into_iter()
        .find(|candidate| candidate.join("manifest.xml").is_file())
}

fn copy_tree(source: &Path, target: &Path) -> std::io::Result<()> {
    std::fs::create_dir_all(target)?;
    for entry in std::fs::read_dir(source)? {
        let entry = entry?;
        let destination = target.join(entry.file_name());
        if entry.file_type()?.is_dir() {
            copy_tree(&entry.path(), &destination)?;
        } else {
            std::fs::copy(entry.path(), &destination)?;
        }
    }
    Ok(())
}

/// Copies the add-in into `jsaddons/WordGit_<version>/`, registers it in `publish.xml` the way
/// widely used community add-ins do, and records where the service file lives.
pub fn install_addin(source: &Path, paths: &AppPaths, version: &str) -> Result<PathBuf> {
    if !source.join("ribbon.xml").is_file() {
        return Err(Error::invalid(t!("install.addinMissing", path = source.display())));
    }
    let addons = jsaddons_dir();
    std::fs::create_dir_all(&addons)?;
    remove_installed_folders(&addons)?;
    let folder = addons.join(format!("{ADDIN_NAME}_{version}"));
    copy_tree(source, &folder)?;
    let config = serde_json::json!({
        "serviceFile": paths.root.join("service.json"),
        "home": paths.root,
        "version": version,
    });
    std::fs::write(folder.join("wordgit-config.json"), serde_json::to_vec_pretty(&config).unwrap_or_default())?;
    let record = format!(
        "<jsplugin url=\"http://127.0.0.1:{}/\" type=\"wps\" enable=\"enable_dev\" install=\"null\" version=\"{version}\" name=\"{ADDIN_NAME}\"/>",
        crate::service::DEFAULT_PORT
    );
    update_publish_xml(&addons.join("publish.xml"), Some(&record))?;
    Ok(folder)
}

pub fn uninstall_addin() -> Result<()> {
    let addons = jsaddons_dir();
    if addons.is_dir() {
        remove_installed_folders(&addons)?;
        update_publish_xml(&addons.join("publish.xml"), None)?;
    }
    Ok(())
}

/// WPS reads the ribbon labels from `ribbon.xml` when it starts and has no callback for group
/// labels, so the add-in ships `ribbon.<language>.xml` for every language and the service copies
/// the one in use over the installed `ribbon.xml` (only for an add-in installed for this data
/// root, see `wordgit-config.json`). Takes effect the next time WPS starts.
pub fn apply_ribbon_language(root: &Path, language: &str) {
    let Ok(entries) = std::fs::read_dir(jsaddons_dir()) else { return };
    for entry in entries.flatten() {
        let folder = entry.path();
        if !folder.is_dir() || !entry.file_name().to_string_lossy().starts_with(&format!("{ADDIN_NAME}_")) {
            continue;
        }
        let home = std::fs::read(folder.join("wordgit-config.json"))
            .ok()
            .and_then(|bytes| serde_json::from_slice::<serde_json::Value>(&bytes).ok())
            .and_then(|config| config["home"].as_str().map(PathBuf::from));
        if !home.as_deref().is_some_and(|h| {
            wordgit_core::fsutil::same_path(&wordgit_core::fsutil::full_path(h), &wordgit_core::fsutil::full_path(root))
        }) {
            continue;
        }
        let Ok(wanted) = std::fs::read(folder.join(format!("ribbon.{language}.xml"))) else { continue };
        if std::fs::read(folder.join("ribbon.xml")).ok().as_deref() != Some(&wanted[..]) {
            let _ = std::fs::write(folder.join("ribbon.xml"), &wanted);
        }
    }
}

fn remove_installed_folders(addons: &Path) -> Result<()> {
    for entry in std::fs::read_dir(addons)?.flatten() {
        let name = entry.file_name().to_string_lossy().into_owned();
        if entry.path().is_dir() && name.starts_with(&format!("{ADDIN_NAME}_")) {
            std::fs::remove_dir_all(entry.path())?;
        }
    }
    Ok(())
}

/// Replaces (or removes) our `<jsplugin ... name="WordGit"/>` record, keeping other add-ins.
pub fn update_publish_xml(path: &Path, record: Option<&str>) -> Result<()> {
    let existing = std::fs::read_to_string(path).unwrap_or_default();
    let mut lines: Vec<String> = Vec::new();
    let mut body = existing.as_str();
    let declaration = "<?xml version=\"1.0\" encoding=\"UTF-8\"?>";
    if let Some(start) = body.find("<jsplugins") {
        let after_open = body[start..].find('>').map(|i| start + i + 1).unwrap_or(body.len());
        let end = body.rfind("</jsplugins>").unwrap_or(body.len());
        body = if after_open <= end { &body[after_open..end] } else { "" };
        // Each record is a self-closing element; keep every record that is not ours.
        let mut rest = body;
        while let Some(open) = rest.find('<') {
            let Some(close) = rest[open..].find("/>") else { break };
            let element = &rest[open..open + close + 2];
            let ours = element.contains(&format!("name=\"{ADDIN_NAME}\""));
            if !ours && (element.starts_with("<jsplugin ") || element.starts_with("<jspluginonline ")) {
                lines.push(format!("  {element}"));
            }
            rest = &rest[open + close + 2..];
        }
    }
    if let Some(record) = record {
        lines.insert(0, format!("  {record}"));
    }
    let text = format!("{declaration}\n<jsplugins>\n{}{}</jsplugins>\n", lines.join("\n"), if lines.is_empty() { "" } else { "\n" });
    if let Some(parent) = path.parent() {
        std::fs::create_dir_all(parent)?;
    }
    std::fs::write(path, text)?;
    Ok(())
}

/// Registers the service to start with the user's session and returns a description.
pub fn enable_autostart(executable: &Path) -> Result<String> {
    #[cfg(all(unix, not(target_os = "macos")))]
    {
        let autostart = home_dir().join(".config/autostart");
        std::fs::create_dir_all(&autostart)?;
        let installed = desktop_argument(executable.to_str().ok_or_else(|| Error::invalid(t!("install.pathNotUtf8")))?)?;
        let command = if std::env::var_os("WORDGIT_HOME").is_some_and(|root| !root.is_empty()) {
            let home = std::fs::canonicalize(AppPaths::from_environment().root)?;
            let home = home.to_str().ok_or_else(|| Error::invalid(t!("install.homeNotUtf8")))?;
            format!("env {} {installed} serve", desktop_argument(&format!("WORDGIT_HOME={home}"))?)
        } else {
            format!("{installed} serve")
        };
        let entry = format!(
            "[Desktop Entry]\nType=Application\nName={}\nComment={}\nExec={command}\nTerminal=false\nNoDisplay=true\nX-GNOME-Autostart-enabled=true\n",
            t!("install.desktopName"),
            t!("install.desktopComment")
        );
        let file = autostart.join("wordgit.desktop");
        std::fs::write(&file, entry)?;
        Ok(t!("install.autostartAdded", path = file.display()))
    }
    #[cfg(target_os = "macos")]
    {
        let file = macos::plist_path();
        if let Some(agents) = file.parent() {
            std::fs::create_dir_all(agents)?;
        }
        let installed = executable
            .to_str()
            .ok_or_else(|| Error::invalid(t!("install.pathNotUtf8")))?;
        let mut env_entries = vec![
            (
                "PATH".to_string(),
                "/opt/homebrew/bin:/usr/local/bin:/usr/bin:/bin:/usr/sbin:/sbin".to_string(),
            ),
        ];
        if std::env::var_os("WORDGIT_HOME").is_some_and(|root| !root.is_empty()) {
            let home = std::fs::canonicalize(AppPaths::from_environment().root)?;
            let home = home
                .to_str()
                .ok_or_else(|| Error::invalid(t!("install.homeNotUtf8")))?;
            env_entries.push(("WORDGIT_HOME".to_string(), home.to_string()));
        }
        if let Some(git) = std::env::var_os("WORDGIT_GIT").filter(|v| !v.is_empty()) {
            let git = git
                .into_string()
                .map_err(|_| Error::invalid(t!("install.gitPathNotUtf8")))?;
            env_entries.push(("WORDGIT_GIT".to_string(), git));
        }
        let log_file = macos::launchd_log_path(&AppPaths::from_environment());
        if let Some(logs) = log_file.parent() {
            std::fs::create_dir_all(logs)?;
        }
        let log_path = log_file
            .to_str()
            .ok_or_else(|| Error::invalid(t!("install.pathNotUtf8")))?;
        let env_xml: String = env_entries
            .iter()
            .map(|(k, v)| format!("  <key>{}</key><string>{}</string>\n", macos::xml_escape(k), macos::xml_escape(v)))
            .collect();
        let plist = format!(
            "<?xml version=\"1.0\" encoding=\"UTF-8\"?>\n<!DOCTYPE plist PUBLIC \"-//Apple//DTD PLIST 1.0//EN\" \"http://www.apple.com/DTDs/PropertyList-1.0.dtd\">\n<plist version=\"1.0\"><dict>\n<key>Label</key><string>{}</string>\n<key>ProgramArguments</key><array><string>{}</string><string>serve</string></array>\n<key>EnvironmentVariables</key><dict>\n{}</dict>\n<key>StandardOutPath</key><string>{}</string>\n<key>StandardErrorPath</key><string>{}</string>\n<key>RunAtLoad</key><true/>\n<key>KeepAlive</key><true/>\n</dict></plist>\n",
            macos::LAUNCH_AGENT_LABEL,
            macos::xml_escape(installed),
            env_xml,
            macos::xml_escape(log_path),
            macos::xml_escape(log_path)
        );
        std::fs::write(&file, plist)?;
        Ok(t!("install.autostartAdded", path = file.display()))
    }
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        const CREATE_NO_WINDOW: u32 = 0x0800_0000;
        let launcher = executable.with_file_name("wordgit-launcher.exe");
        if !launcher.is_file() {
            return Err(Error::invalid(t!("install.launcherMissing")));
        }
        let value = format!("\"{}\"", launcher.display());
        let output = std::process::Command::new("reg")
            .args(["add", r"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", "/v", "WordGit", "/t", "REG_SZ", "/d"])
            .arg(&value)
            .arg("/f")
            .creation_flags(CREATE_NO_WINDOW)
            .stdin(std::process::Stdio::null())
            .output()?;
        if !output.status.success() {
            return Err(Error::invalid(t!("install.registryFailed")));
        }
        Ok(t!("install.autostartAddedWindows"))
    }
}

#[cfg(all(unix, not(target_os = "macos")))]
fn desktop_argument(value: &str) -> Result<String> {
    if value.contains(['\r', '\n']) {
        return Err(Error::invalid(t!("install.autostartNewline")));
    }
    // Escape argument quoting first, then the Desktop Entry string itself.
    let argument = value.replace('\\', "\\\\").replace('"', "\\\"").replace('$', "\\$").replace('`', "\\`").replace('%', "%%");
    Ok(format!("\"{}\"", argument.replace('\\', "\\\\")))
}

pub fn disable_autostart() -> Result<()> {
    #[cfg(all(unix, not(target_os = "macos")))]
    {
        wordgit_core::fsutil::try_remove(&home_dir().join(".config/autostart/wordgit.desktop"));
    }
    #[cfg(target_os = "macos")]
    {
        let file = macos::plist_path();
        macos::unload_launch_agent(&file);
        wordgit_core::fsutil::try_remove(&file);
    }
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        const CREATE_NO_WINDOW: u32 = 0x0800_0000;
        let _ = std::process::Command::new("reg")
            .args(["delete", r"HKCU\Software\Microsoft\Windows\CurrentVersion\Run", "/v", "WordGit", "/f"])
            .creation_flags(CREATE_NO_WINDOW)
            .stdin(std::process::Stdio::null())
            .stdout(std::process::Stdio::null())
            .stderr(std::process::Stdio::null())
            .status();
    }
    Ok(())
}

/// Stops an older or previous `wordgit.exe` service on Windows so a newly installed or newer
/// kernel can bind `port` instead of leaving a stale build serving missing endpoints.
#[cfg(windows)]
pub fn stop_windows_service(paths: &AppPaths, port: u16) {
    use std::os::windows::process::CommandExt;
    use std::time::{Duration, Instant};
    const CREATE_NO_WINDOW: u32 = 0x0800_0000;

    fn is_wordgit_pid(pid: u32) -> bool {
        if pid <= 4 {
            return false;
        }
        let Ok(out) = std::process::Command::new("tasklist")
            .args(["/FI", &format!("PID eq {pid}"), "/FO", "CSV", "/NH"])
            .creation_flags(CREATE_NO_WINDOW)
            .output()
        else {
            return false;
        };
        let text = String::from_utf8_lossy(&out.stdout).to_ascii_lowercase();
        text.contains("\"wordgit.exe\"")
    }

    fn kill_wordgit_pid(pid: u32) -> bool {
        if !is_wordgit_pid(pid) {
            return false;
        }
        std::process::Command::new("taskkill")
            .args(["/PID", &pid.to_string(), "/F"])
            .creation_flags(CREATE_NO_WINDOW)
            .stdout(std::process::Stdio::null())
            .stderr(std::process::Stdio::null())
            .status()
            .is_ok_and(|s| s.success())
    }

    let mut killed = false;
    let service_file = paths.root.join("service.json");
    if let Some(pid) = std::fs::read(&service_file)
        .ok()
        .and_then(|bytes| serde_json::from_slice::<serde_json::Value>(&bytes).ok())
        .and_then(|info| info["pid"].as_u64())
        .and_then(|id| u32::try_from(id).ok())
    {
        if kill_wordgit_pid(pid) {
            killed = true;
        }
    }

    // Also catch a stale binary started from another directory (e.g. ~/.cargo/bin) on the default
    // port when not running inside an isolated WORDGIT_HOME test fixture.
    if port == crate::service::DEFAULT_PORT && std::env::var_os("WORDGIT_HOME").is_none_or(|v| v.is_empty()) {
        let needle = format!("127.0.0.1:{port}");
        if let Ok(out) = std::process::Command::new("netstat")
            .args(["-ano", "-p", "TCP"])
            .creation_flags(CREATE_NO_WINDOW)
            .output()
        {
            for line in String::from_utf8_lossy(&out.stdout).lines() {
                let cols: Vec<&str> = line.split_whitespace().collect();
                if cols.len() >= 5 && cols[1] == needle && cols[3].eq_ignore_ascii_case("LISTENING") {
                    if let Ok(pid) = cols[4].parse::<u32>() {
                        if kill_wordgit_pid(pid) {
                            killed = true;
                        }
                    }
                }
            }
        }
    }

    if killed {
        let lock_path = paths.root.join("service.lock");
        let addr = std::net::SocketAddr::from(([127, 0, 0, 1], port));
        let deadline = Instant::now() + Duration::from_secs(6);
        while Instant::now() < deadline {
            let lock_free = wordgit_core::fsutil::try_lock(&lock_path).ok().flatten().is_some();
            let port_free = std::net::TcpStream::connect_timeout(&addr, Duration::from_millis(120)).is_err();
            if lock_free && port_free {
                wordgit_core::fsutil::try_remove(&service_file);
                break;
            }
            std::thread::sleep(Duration::from_millis(80));
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn publish_xml_keeps_other_addins() {
        let path = std::env::temp_dir().join(format!("wg-publish-{}.xml", wordgit_core::random_hex(4)));
        std::fs::write(
            &path,
            "<?xml version=\"1.0\"?>\n<jsplugins>\n<jsplugin url=\"http://127.0.0.1:3889/\" type=\"wps\" name=\"Zotero-Jsa\"/>\n<jsplugin url=\"old\" name=\"WordGit\"/>\n</jsplugins>",
        )
        .unwrap();
        update_publish_xml(&path, Some("<jsplugin url=\"new\" name=\"WordGit\"/>")).unwrap();
        let text = std::fs::read_to_string(&path).unwrap();
        assert!(text.contains("Zotero-Jsa"));
        assert!(text.contains("url=\"new\""));
        assert!(!text.contains("url=\"old\""));
        update_publish_xml(&path, None).unwrap();
        let text = std::fs::read_to_string(&path).unwrap();
        assert!(text.contains("Zotero-Jsa") && !text.contains("WordGit"));
        let _ = std::fs::remove_file(&path);
    }
}
