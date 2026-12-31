use crate::service::{self, DEFAULT_PORT};
use serde::Deserialize;
use std::ffi::{CStr, OsStr, OsString};
use std::fs;
use std::io::ErrorKind;
use std::os::unix::ffi::{OsStrExt, OsStringExt};
use std::os::unix::fs::{MetadataExt, PermissionsExt};
use std::path::{Path, PathBuf};
use std::process::{Child, Command, Stdio};
use std::time::{Duration, Instant};
use wordgit_core::fsutil::{self, FileLock};
use wordgit_core::paths::{home_dir, AppPaths};
use wordgit_core::{t, Error, Result};

pub const LAUNCH_AGENT_LABEL: &str = "com.qth1225.wordgit";
const WAIT: Duration = Duration::from_secs(12);
const POLL: Duration = Duration::from_millis(50);

#[derive(Deserialize)]
struct Instance {
    pid: i32,
}

fn instance(paths: &AppPaths) -> Result<Instance> {
    let file = fs::read(paths.root.join("service.json"))?;
    serde_json::from_slice(&file).map_err(|_| Error::invalid(t!("install.unknownService")))
}

pub fn plist_path() -> PathBuf {
    home_dir().join("Library/LaunchAgents").join(format!("{LAUNCH_AGENT_LABEL}.plist"))
}

/// Only interact with launchd when operating on the real user's LaunchAgents folder.
/// Isolated tests override `HOME` and must not stop or replace the user's live agent.
pub fn should_use_launchctl() -> bool {
    if std::env::var_os("WORDGIT_NO_LAUNCHCTL").is_some_and(|v| !v.is_empty()) {
        return false;
    }
    let Some(real_home) = real_home_dir() else {
        return false;
    };
    fsutil::same_path(&home_dir(), &real_home)
}

fn real_home_dir() -> Option<PathBuf> {
    let uid = unsafe { libc::geteuid() };
    let passwd = unsafe { libc::getpwuid(uid) };
    if passwd.is_null() {
        return None;
    }
    let dir = unsafe { (*passwd).pw_dir };
    if dir.is_null() {
        return None;
    }
    let cstr = unsafe { CStr::from_ptr(dir) };
    Some(PathBuf::from(OsStr::from_bytes(cstr.to_bytes())))
}

fn gui_domain() -> String {
    format!("gui/{}", unsafe { libc::geteuid() })
}

pub fn launchd_log_path(paths: &AppPaths) -> PathBuf {
    paths.root.join("logs").join("launchd.log")
}

pub fn launchd_log_tail(paths: &AppPaths) -> Option<String> {
    use std::io::{Read, Seek, SeekFrom};
    let mut file = fs::File::open(launchd_log_path(paths)).ok()?;
    let len = file.metadata().ok()?.len();
    if len > 4096 {
        let _ = file.seek(SeekFrom::End(-4096));
    }
    let mut bytes = Vec::new();
    file.take(4096).read_to_end(&mut bytes).ok()?;
    let text = String::from_utf8_lossy(&bytes);
    let lines: Vec<&str> = text.lines().map(str::trim).filter(|l| !l.is_empty()).collect();
    if lines.is_empty() {
        return None;
    }
    let from = lines.len().saturating_sub(10);
    Some(lines[from..].join("\n"))
}

fn run_launchctl(args: &[&OsStr]) -> std::result::Result<(), String> {
    match Command::new("launchctl")
        .args(args)
        .stdin(Stdio::null())
        .output()
    {
        Ok(output) if output.status.success() => Ok(()),
        Ok(output) => {
            let stderr = String::from_utf8_lossy(&output.stderr).trim().to_owned();
            let stdout = String::from_utf8_lossy(&output.stdout).trim().to_owned();
            let detail = if !stderr.is_empty() {
                stderr
            } else if !stdout.is_empty() {
                stdout
            } else {
                format!("exit status {}", output.status)
            };
            Err(detail)
        }
        Err(error) => Err(error.to_string()),
    }
}

pub fn unload_launch_agent(plist: &Path) {
    if !should_use_launchctl() {
        return;
    }
    let target = format!("{}/{LAUNCH_AGENT_LABEL}", gui_domain());
    let booted_out = run_launchctl(&[OsStr::new("bootout"), OsStr::new(&target)]).is_ok();
    if !booted_out && plist.is_file() {
        let _ = run_launchctl(&[OsStr::new("unload"), OsStr::new("-w"), plist.as_os_str()]);
    }
}

/// Returns `Ok(())` when `launchctl` accepted the agent, `Err("")` when launchd interaction is
/// intentionally skipped (e.g. isolated tests), or `Err(reason)` with captured `launchctl` stderr.
pub fn load_launch_agent(plist: &Path) -> std::result::Result<(), String> {
    if !should_use_launchctl() {
        return Err(String::new());
    }
    unload_launch_agent(plist);
    let domain = gui_domain();
    let mut last_bootstrap = String::new();
    for attempt in 0..3 {
        match run_launchctl(&[OsStr::new("bootstrap"), OsStr::new(&domain), plist.as_os_str()]) {
            Ok(()) => return Ok(()),
            Err(error) => {
                last_bootstrap = error;
                // launchd may briefly report EIO while finishing the preceding bootout.
                if attempt < 2 {
                    std::thread::sleep(Duration::from_millis(200));
                }
            }
        }
    }
    match run_launchctl(&[OsStr::new("load"), OsStr::new("-w"), plist.as_os_str()]) {
        Ok(()) => Ok(()),
        Err(load_error) => Err(format!("bootstrap: {last_bootstrap}; load: {load_error}")),
    }
}

pub fn lock_installation(paths: &AppPaths) -> Result<FileLock> {
    fsutil::try_lock(&paths.root.join("install.lock"))?.ok_or_else(|| Error::invalid(t!("install.alreadyRunning")))
}

pub fn stop_service(paths: &AppPaths) -> Result<()> {
    // Unload LaunchAgent first so KeepAlive does not respawn the service while we stop it.
    unload_launch_agent(&plist_path());
    let lock_path = paths.root.join("service.lock");
    let deadline = Instant::now() + WAIT;
    let mut signalled = false;
    loop {
        if let Some(_lock) = fsutil::try_lock(&lock_path)? {
            fsutil::try_remove(&paths.root.join("service.json"));
            return Ok(());
        }
        if Instant::now() >= deadline {
            return Err(Error::Timeout(t!("install.serviceStillRunning")));
        }
        if !signalled {
            match instance(paths) {
                Ok(current) => {
                    signal_service(current.pid, &lock_path)?;
                    signalled = true;
                }
                Err(Error::Io(error)) if error.kind() == ErrorKind::NotFound => {}
                Err(error) => return Err(error),
            }
        }
        std::thread::sleep(POLL);
    }
}

fn process_uid(pid: i32) -> Option<u32> {
    let mut info: libc::proc_bsdinfo = unsafe { std::mem::zeroed() };
    let size = std::mem::size_of::<libc::proc_bsdinfo>() as libc::c_int;
    let got = unsafe {
        libc::proc_pidinfo(pid, libc::PROC_PIDTBSDINFO, 0, (&mut info as *mut libc::proc_bsdinfo).cast(), size)
    };
    if got == size { Some(info.pbi_uid) } else { None }
}

fn process_executable(pid: i32) -> Option<PathBuf> {
    let mut buffer = vec![0u8; libc::PROC_PIDPATHINFO_MAXSIZE as usize];
    let len = unsafe { libc::proc_pidpath(pid, buffer.as_mut_ptr().cast(), buffer.len() as u32) };
    if len <= 0 {
        return None;
    }
    buffer.truncate(len as usize);
    Some(PathBuf::from(OsString::from_vec(buffer)))
}

fn process_args(pid: i32) -> Option<Vec<Vec<u8>>> {
    let mut mib = [libc::CTL_KERN, libc::KERN_PROCARGS2, pid];
    let mut size: libc::size_t = 0;
    if unsafe { libc::sysctl(mib.as_mut_ptr(), 3, std::ptr::null_mut(), &mut size, std::ptr::null_mut(), 0) } != 0
        || size < 4
    {
        return None;
    }
    let mut buffer = vec![0u8; size];
    if unsafe { libc::sysctl(mib.as_mut_ptr(), 3, buffer.as_mut_ptr().cast(), &mut size, std::ptr::null_mut(), 0) } != 0
        || size < 4
    {
        return None;
    }
    buffer.truncate(size);
    let argc = i32::from_ne_bytes(buffer[..4].try_into().ok()?);
    if argc <= 0 {
        return None;
    }
    let mut index = 4;
    while index < buffer.len() && buffer[index] != 0 {
        index += 1;
    }
    while index < buffer.len() && buffer[index] == 0 {
        index += 1;
    }
    let mut args = Vec::with_capacity(argc as usize);
    for _ in 0..argc {
        if index >= buffer.len() {
            break;
        }
        let start = index;
        while index < buffer.len() && buffer[index] != 0 {
            index += 1;
        }
        args.push(buffer[start..index].to_vec());
        index += 1;
    }
    Some(args)
}

const PROC_PIDFDVNODEINFO: libc::c_int = 1;

#[repr(C)]
struct ProcFileInfo {
    fi_openflags: u32,
    fi_status: u32,
    fi_offset: libc::off_t,
    fi_type: i32,
    fi_guardflags: u32,
}

#[repr(C)]
struct VnodeFdInfo {
    pfi: ProcFileInfo,
    pvi: libc::vnode_info,
}

fn process_holds_file(pid: i32, lock: &Path) -> Result<bool> {
    let expected = fs::metadata(lock)?;
    let size = unsafe { libc::proc_pidinfo(pid, libc::PROC_PIDLISTFDS, 0, std::ptr::null_mut(), 0) };
    if size <= 0 {
        return Ok(false);
    }
    let fd_size = std::mem::size_of::<libc::proc_fdinfo>();
    let count = (size as usize) / fd_size + 16;
    let mut fds = vec![unsafe { std::mem::zeroed::<libc::proc_fdinfo>() }; count];
    let bytes = unsafe {
        libc::proc_pidinfo(
            pid,
            libc::PROC_PIDLISTFDS,
            0,
            fds.as_mut_ptr().cast(),
            (fds.len() * fd_size) as libc::c_int,
        )
    };
    if bytes <= 0 {
        return Ok(false);
    }
    let actual = (bytes as usize) / fd_size;
    let vnode_size = std::mem::size_of::<VnodeFdInfo>() as libc::c_int;
    for fd in &fds[..actual] {
        if fd.proc_fdtype != libc::PROX_FDTYPE_VNODE as u32 {
            continue;
        }
        let mut info: VnodeFdInfo = unsafe { std::mem::zeroed() };
        let got = unsafe {
            libc::proc_pidfdinfo(
                pid,
                fd.proc_fd,
                PROC_PIDFDVNODEINFO,
                (&mut info as *mut VnodeFdInfo).cast(),
                vnode_size,
            )
        };
        if got == vnode_size
            && u64::from(info.pvi.vi_stat.vst_dev) == expected.dev()
            && info.pvi.vi_stat.vst_ino == expected.ino()
        {
            return Ok(true);
        }
    }
    Ok(false)
}

fn signal_service(pid: i32, lock: &Path) -> Result<()> {
    let unknown = || Error::invalid(t!("install.unknownProcess"));
    if pid <= 1 {
        return Err(unknown());
    }
    // Check whether the process still exists before validating identity.
    if unsafe { libc::kill(pid, 0) } != 0 {
        let error = std::io::Error::last_os_error();
        if error.raw_os_error() == Some(libc::ESRCH) {
            return Ok(());
        }
        return Err(unknown());
    }
    let Some(uid) = process_uid(pid) else { return Err(unknown()) };
    let Some(executable) = process_executable(pid) else { return Err(unknown()) };
    let Some(args) = process_args(pid) else { return Err(unknown()) };
    let has_lock_file = process_holds_file(pid, lock)?;
    if uid != unsafe { libc::geteuid() }
        || executable.file_name().and_then(|name| name.to_str()) != Some("wordgit")
        || args.get(1).map(Vec::as_slice) != Some(b"serve")
        || !has_lock_file
    {
        return Err(unknown());
    }
    let sent = unsafe { libc::kill(pid, libc::SIGTERM) };
    if sent != 0 {
        let error = std::io::Error::last_os_error();
        if error.raw_os_error() != Some(libc::ESRCH) {
            return Err(error.into());
        }
    }
    Ok(())
}

pub fn ensure_default_port() -> Result<()> {
    let address = std::net::SocketAddr::from(([127, 0, 0, 1], DEFAULT_PORT));
    if std::net::TcpStream::connect_timeout(&address, Duration::from_millis(500)).is_ok() {
        return Err(Error::invalid(t!("install.portInUse", port = DEFAULT_PORT)));
    }
    Ok(())
}

pub fn install_executable(source: &Path, paths: &AppPaths) -> Result<PathBuf> {
    let app = paths.root.join("app");
    fs::create_dir_all(&app)?;
    let installed = fs::canonicalize(app)?.join("wordgit");
    if fs::canonicalize(source)? == installed {
        return Ok(installed);
    }
    // Copy to a new sibling file then rename so macOS AMFI sees a fresh vnode and code signature.
    let temporary = fsutil::sibling(&installed, &format!(".new-{}", wordgit_core::random_hex(8)));
    let result = fs::copy(source, &temporary)
        .and_then(|_| fs::set_permissions(&temporary, fs::Permissions::from_mode(0o755)))
        .and_then(|_| fs::rename(&temporary, &installed));
    if result.is_err() {
        fsutil::try_remove(&temporary);
    }
    result?;
    Ok(installed)
}

pub fn wait_for_service(child: &mut Child, paths: &AppPaths) -> Result<()> {
    let deadline = Instant::now() + WAIT;
    loop {
        if child.try_wait()?.is_some() {
            return Err(Error::invalid(t!("install.kernelFailed")));
        }
        if instance(paths).is_ok_and(|running| running.pid as u32 == child.id()) && service::service_running(DEFAULT_PORT) {
            return Ok(());
        }
        if Instant::now() >= deadline {
            let _ = child.kill();
            let _ = child.wait();
            return Err(Error::Timeout(t!("install.startTimeout")));
        }
        std::thread::sleep(POLL);
    }
}

pub fn wait_for_launchd_service(paths: &AppPaths) -> Result<()> {
    let deadline = Instant::now() + WAIT;
    loop {
        if instance(paths).is_ok() && service::service_running(DEFAULT_PORT) {
            return Ok(());
        }
        if Instant::now() >= deadline {
            let base = t!("install.startTimeout");
            let message = match launchd_log_tail(paths) {
                Some(tail) => format!("{base}\n{}:\n{tail}", launchd_log_path(paths).display()),
                None => base,
            };
            return Err(Error::Timeout(message));
        }
        std::thread::sleep(POLL);
    }
}

pub fn uninstall_executable(paths: &AppPaths) -> Result<()> {
    let installed = paths.root.join("app/wordgit");
    match fs::remove_file(installed) {
        Ok(()) => Ok(()),
        Err(error) if error.kind() == ErrorKind::NotFound => Ok(()),
        Err(error) => Err(error.into()),
    }
}

/// Where Microsoft Word for Mac sideloads add-in manifests: the `wef` folder inside Word's
/// sandbox container. Word picks up every `*.manifest.xml` (and `manifest.xml`) found there.
pub fn word_wef_dir() -> PathBuf {
    home_dir().join("Library/Containers/com.microsoft.Word/Data/Documents/wef")
}

fn osascript_quote(path: &Path) -> String {
    path.to_string_lossy().replace('\\', "\\\\").replace('"', "\\\"")
}

fn finder_delete(path: &Path) {
    let _ = Command::new("osascript")
        .arg("-e")
        .arg(format!("tell application \"Finder\" to delete (POSIX file \"{}\" as alias)", osascript_quote(path)))
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .status();
}

fn finder_duplicate(source: &Path, folder: &Path) -> bool {
    Command::new("osascript")
        .arg("-e")
        .arg(format!(
            "tell application \"Finder\" to duplicate (POSIX file \"{}\" as alias) to (POSIX file \"{}\" as alias)",
            osascript_quote(source),
            osascript_quote(folder)
        ))
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .status()
        .is_ok_and(|status| status.success())
}

/// Installs the Office.js task pane add-in for Microsoft Word for Mac: renders the manifest
/// (`{{PORT}}` → the service port) and copies it into Word's `wef` folder.
///
/// A process started from Terminal is refused by macOS privacy protection when writing into
/// another app's container, so when the direct copy fails Finder is asked to do it; if that is
/// refused too, the staged manifest is revealed in Finder and the user copies it by hand.
pub fn install_word_addin(source: &Path, paths: &AppPaths, port: u16) -> Result<()> {
    let manifest = source.join("manifest.xml");
    if !manifest.is_file() {
        return Err(Error::invalid(t!("install.addinMissing", path = source.display())));
    }
    let text = fs::read_to_string(&manifest)?;
    let rendered = text.replace("{{PORT}}", &port.to_string());
    let staged_dir = paths.root.join("word-addin");
    fs::create_dir_all(&staged_dir)?;
    let staged = staged_dir.join("WordGit.manifest.xml");
    fs::write(&staged, rendered)?;

    let wef = word_wef_dir();
    // Only create `wef` inside an existing Word container; otherwise Word has never run.
    if wef.parent().is_some_and(|documents| documents.parent().is_some_and(|data| data.is_dir())) {
        let _ = fs::create_dir_all(&wef);
    }
    if wef.is_dir() {
        let target = wef.join("WordGit.manifest.xml");
        if fs::copy(&staged, &target).is_ok() {
            println!("{}", t!("cli.wordAddinInstalled", path = target.display()));
            return Ok(());
        }
        // `fs::metadata` on the protected container is usually denied as well, so Finder's exit
        // status is the only reliable confirmation that the copy happened.
        finder_delete(&target);
        if finder_duplicate(&staged, &wef) {
            println!("{}", t!("cli.wordAddinInstalled", path = target.display()));
            return Ok(());
        }
    }
    let _ = Command::new("open").arg("-R").arg(&staged).status();
    println!("{}", t!("cli.wordAddinManual", staged = staged.display(), wef = wef.display()));
    Ok(())
}

/// Removes the Word add-in manifest (best effort; Finder is used when the container is protected).
pub fn uninstall_word_addin() {
    let target = word_wef_dir().join("WordGit.manifest.xml");
    if fs::remove_file(&target).is_err() {
        finder_delete(&target);
    }
}

pub fn xml_escape(value: &str) -> String {
    value
        .replace('&', "&amp;")
        .replace('<', "&lt;")
        .replace('>', "&gt;")
        .replace('"', "&quot;")
        .replace('\'', "&apos;")
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn launchd_log_tail_reads_recent_non_empty_lines() {
        let root = std::env::temp_dir().join(format!("wg-launchd-log-{}", wordgit_core::random_hex(4)));
        let paths = AppPaths::new(&root);
        let log = launchd_log_path(&paths);
        fs::create_dir_all(log.parent().unwrap()).unwrap();
        let mut content = String::new();
        for i in 1..=15 {
            content.push_str(&format!("line {i}\n\n"));
        }
        fs::write(&log, content).unwrap();
        let tail = launchd_log_tail(&paths).unwrap();
        assert!(tail.starts_with("line 6\n"));
        assert!(tail.ends_with("line 15"));
        let _ = fs::remove_dir_all(&root);
    }
}
