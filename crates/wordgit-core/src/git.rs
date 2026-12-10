//! Every Git invocation: argument handling, environment isolation, durability settings,
//! timeouts and process-tree cleanup. Repository semantics live in [`crate::history`].

use crate::{Error, Result};
use serde::Serialize;
use std::collections::HashMap;
use std::io::{self, Read, Write};
use std::path::{Path, PathBuf};
use std::process::{Child, Command, ExitStatus, Stdio};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::{Arc, Mutex, OnceLock};
use std::time::{Duration, Instant};

pub const DEFAULT_TIMEOUT: Duration = Duration::from_secs(45);
pub const NETWORK_IDLE_TIMEOUT: Duration = Duration::from_secs(180);
/// Longest total time a network operation may sit waiting for the user to sign in (a credential
/// manager window or browser login). The idle timeout is paused meanwhile.
pub const LOGIN_WAIT_LIMIT: Duration = Duration::from_secs(15 * 60);
/// A system Git older than this is used only when no downloaded MinGit is available.
pub const PREFERRED_SYSTEM_VERSION: (u32, u32) = (2, 46);

/// `core.fsync=committed` flushes loose objects, packs and refs before Git reports success, so a
/// power loss right after a commit cannot leave a branch pointing at an empty object.
const LOCAL_OPTIONS: [&str; 6] =
    ["-c", "core.longpaths=true", "-c", "core.fsync=committed", "-c", "core.fsyncMethod=batch"];

#[cfg(windows)]
pub const NULL_DEVICE: &str = "NUL";
#[cfg(not(windows))]
pub const NULL_DEVICE: &str = "/dev/null";

pub struct GitResult {
    pub code: i32,
    pub stdout: Vec<u8>,
    pub stderr: String,
}

impl GitResult {
    /// Fails with Git's own message unless the command succeeded.
    pub fn checked(self) -> Result<GitResult> {
        if self.code != 0 {
            return Err(Error::invalid(t!("git.failed", detail = self.stderr.trim())));
        }
        Ok(self)
    }

    /// Strict UTF-8 output, trimmed like the original add-in (spaces and line breaks).
    pub fn text(self) -> Result<String> {
        let result = self.checked()?;
        let text = String::from_utf8(result.stdout).map_err(|_| Error::data(t!("git.badUtf8")))?;
        Ok(trim_output(&text).to_string())
    }

    /// Lenient UTF-8: commit messages written by other clients are not guaranteed to be UTF-8.
    pub fn lenient_text(self) -> Result<String> {
        let result = self.checked()?;
        Ok(trim_output(&String::from_utf8_lossy(&result.stdout)).to_string())
    }
}

pub fn trim_output(text: &str) -> &str {
    text.trim_matches(|c| c == ' ' || c == '\r' || c == '\n')
}

/// Writes the process's standard input. Errors that are not plain I/O errors are the caller's
/// own failures and are always reported, even when Git also failed.
pub type InputWriter<'a> = &'a mut (dyn FnMut(&mut dyn Write) -> Result<()> + Send);

#[derive(Clone, Debug)]
pub struct Git {
    executable: PathBuf,
    directory: PathBuf,
}

/// Where the Git that WordGit runs came from.
#[derive(Clone, Copy, Debug, PartialEq, Eq, Serialize)]
#[serde(rename_all = "lowercase")]
pub enum GitSource {
    /// `WORDGIT_GIT`.
    Explicit,
    /// Found on `PATH` or in the usual install folders.
    System,
    /// MinGit downloaded by WordGit into `<root>/git/<version>`.
    Bundled,
}

#[derive(Clone, Debug, Serialize)]
pub struct GitLocation {
    pub path: PathBuf,
    pub version: String,
    pub source: GitSource,
}

/// Major, minor, patch.
pub type GitVersion = (u32, u32, u32);

fn probe_working_dir() -> PathBuf {
    let mut candidates = Vec::new();
    if let Some(custom) = std::env::var_os("WORDGIT_TEMP").filter(|v| !v.is_empty()) {
        candidates.push(PathBuf::from(custom));
    }
    candidates.push(std::env::temp_dir());
    candidates.push(crate::paths::AppPaths::from_environment().root);
    candidates.push(crate::paths::home_dir());
    if let Ok(cwd) = std::env::current_dir() {
        candidates.push(cwd);
    }
    candidates
        .into_iter()
        .find(|dir| std::fs::read_dir(dir).is_ok())
        .unwrap_or_else(|| PathBuf::from("."))
}

/// `git version` of an executable, cached per path. `None` when it does not run.
pub fn version_of(path: &Path) -> Option<GitVersion> {
    static CACHE: OnceLock<Mutex<HashMap<PathBuf, Option<GitVersion>>>> = OnceLock::new();
    let cache = CACHE.get_or_init(|| Mutex::new(HashMap::new()));
    if let Some(known) = cache.lock().unwrap_or_else(|p| p.into_inner()).get(path) {
        return *known;
    }
    let text = Git::new(path, probe_working_dir()).invoke(None, None, &["version"]).and_then(GitResult::text).ok();
    let version = text.as_deref().and_then(parse_version);
    cache.lock().unwrap_or_else(|p| p.into_inner()).insert(path.to_path_buf(), version);
    version
}

fn parse_version(text: &str) -> Option<(u32, u32, u32)> {
    let rest = text.trim().strip_prefix("git version ")?;
    let mut numbers = rest.split(|c: char| !c.is_ascii_digit()).filter(|p| !p.is_empty()).map(|p| p.parse::<u32>().ok());
    Some((numbers.next()??, numbers.next()??, numbers.next().flatten().unwrap_or(0)))
}

fn version_text(version: Option<(u32, u32, u32)>) -> String {
    version.map(|(a, b, c)| format!("{a}.{b}.{c}")).unwrap_or_default()
}

/// The first Git on `PATH`, then in the usual install folders.
fn system_git() -> Option<PathBuf> {
    let name = if cfg!(windows) { "git.exe" } else { "git" };
    let mut folders: Vec<PathBuf> = std::env::var_os("PATH").map(|p| std::env::split_paths(&p).collect()).unwrap_or_default();
    #[cfg(windows)]
    for (variable, suffix) in [("ProgramFiles", "Git\\cmd"), ("ProgramFiles(x86)", "Git\\cmd"), ("LOCALAPPDATA", "Programs\\Git\\cmd")] {
        if let Some(base) = std::env::var_os(variable) {
            folders.push(PathBuf::from(base).join(suffix));
        }
    }
    #[cfg(target_os = "macos")]
    folders.extend(["/opt/homebrew/bin", "/usr/local/bin", "/usr/bin"].map(PathBuf::from));
    #[cfg(all(not(windows), not(target_os = "macos")))]
    folders.extend(["/usr/bin", "/usr/local/bin", "/opt/homebrew/bin"].map(PathBuf::from));
    folders.into_iter().find_map(|folder| {
        let folder = PathBuf::from(folder.to_string_lossy().trim().trim_matches('"'));
        let candidate = folder.join(name);
        (folder.is_absolute() && candidate.is_file()).then_some(candidate)
    })
}

impl Git {
    pub fn new(executable: impl Into<PathBuf>, directory: impl Into<PathBuf>) -> Self {
        Git { executable: executable.into(), directory: directory.into() }
    }

    pub fn executable(&self) -> &Path {
        &self.executable
    }

    pub fn find() -> Result<PathBuf> {
        Git::locate().map(|location| location.path)
    }

    /// `WORDGIT_GIT` (absolute path) wins; then a system Git of at least
    /// [`PREFERRED_SYSTEM_VERSION`]; then the MinGit WordGit downloaded (Windows); then any older
    /// system Git.
    pub fn locate() -> Result<GitLocation> {
        if let Some(explicit) = std::env::var_os("WORDGIT_GIT").filter(|v| !v.is_empty()) {
            let path = PathBuf::from(explicit);
            if !path.is_absolute() || !path.is_file() {
                return Err(Error::invalid(t!("git.badExplicit")));
            }
            let version = version_text(version_of(&path));
            return Ok(GitLocation { path, version, source: GitSource::Explicit });
        }
        let system = system_git();
        let system_version = system.as_deref().and_then(version_of);
        if let (Some(path), Some(version)) = (&system, system_version) {
            if (version.0, version.1) >= PREFERRED_SYSTEM_VERSION {
                return Ok(GitLocation { path: path.clone(), version: version_text(Some(version)), source: GitSource::System });
            }
        }
        #[cfg(windows)]
        if let Some(path) = crate::mingit::installed(&crate::paths::AppPaths::from_environment().root) {
            let version = version_text(version_of(&path));
            return Ok(GitLocation { path, version, source: GitSource::Bundled });
        }
        if let (Some(path), Some(version)) = (system, system_version) {
            return Ok(GitLocation { path, version: version_text(Some(version)), source: GitSource::System });
        }
        Err(Error::invalid(if cfg!(windows) {
            t!("git.missingWindows")
        } else if cfg!(target_os = "macos") {
            t!("git.missingMac")
        } else {
            t!("git.missingLinux")
        }))
    }

    /// A Git command against this repository with the user's configuration shut out.
    pub fn command<S: AsRef<std::ffi::OsStr>>(&self, identity: Option<&str>, args: &[S]) -> Command {
        let mut command = Command::new(&self.executable);
        command.args(LOCAL_OPTIONS).arg("--git-dir=.").args(args).current_dir(&self.directory);
        for (key, _) in std::env::vars_os() {
            if key.to_string_lossy().to_ascii_uppercase().starts_with("GIT_") {
                command.env_remove(key);
            }
        }
        command
            .env("GIT_CONFIG_NOSYSTEM", "1")
            .env("GIT_CONFIG_GLOBAL", NULL_DEVICE)
            .env("GIT_TERMINAL_PROMPT", "0");
        if let Some(identity) = identity {
            // `Name <email>` carries the user's configured signature; a bare name gets the
            // placeholder address WordGit has always used.
            let (name, email) = crate::history::split_identity(identity);
            let email = email.filter(|email| !email.is_empty()).unwrap_or("wordgit@local.invalid");
            command
                .env("GIT_AUTHOR_NAME", name)
                .env("GIT_COMMITTER_NAME", name)
                .env("GIT_AUTHOR_EMAIL", email)
                .env("GIT_COMMITTER_EMAIL", email);
        }
        command
    }

    pub fn invoke<S: AsRef<std::ffi::OsStr>>(&self, input: Option<&[u8]>, identity: Option<&str>, args: &[S]) -> Result<GitResult> {
        match input {
            Some(bytes) => {
                let mut writer = |stream: &mut dyn Write| -> Result<()> { Ok(stream.write_all(bytes)?) };
                self.invoke_with(Some(&mut writer), identity, Some(DEFAULT_TIMEOUT), false, args)
            }
            None => self.invoke_with(None, identity, Some(DEFAULT_TIMEOUT), false, args),
        }
    }

    pub fn invoke_with<S: AsRef<std::ffi::OsStr>>(
        &self,
        input: Option<InputWriter<'_>>,
        identity: Option<&str>,
        timeout: Option<Duration>,
        low_priority: bool,
        args: &[S],
    ) -> Result<GitResult> {
        run(self.command(identity, args), input, timeout, low_priority)
    }

    /// Reads the user's own global and system configuration (e.g. their SSH command).
    pub fn invoke_with_user_config<S: AsRef<std::ffi::OsStr>>(&self, args: &[S]) -> Result<GitResult> {
        let mut command = self.command(None, args);
        command.env_remove("GIT_CONFIG_NOSYSTEM").env_remove("GIT_CONFIG_GLOBAL");
        run(command, None, Some(DEFAULT_TIMEOUT), false)
    }

    /// Like `invoke`, but standard output goes to `reader` instead of memory. If the reader fails,
    /// Git is stopped and the reader's error (more informative than Git's exit code) is returned.
    pub fn stream<S: AsRef<std::ffi::OsStr>>(
        &self,
        input: Option<&[u8]>,
        timeout: Option<Duration>,
        reader: &mut (dyn FnMut(&mut dyn Read) -> Result<()> + Send),
        args: &[S],
    ) -> Result<()> {
        let mut command = self.command(None, args);
        command.stdin(if input.is_some() { Stdio::piped() } else { Stdio::null() });
        command.stdout(Stdio::piped()).stderr(Stdio::piped());
        let mut tree = ProcessTree::spawn(command)?;
        let stdin = tree.child.stdin.take();
        let mut stdout = tree.child.stdout.take().expect("piped stdout");
        let stderr = tree.child.stderr.take().expect("piped stderr");
        let deadline = timeout.map(|t| Instant::now() + t);
        std::thread::scope(|scope| -> Result<()> {
            let errors = scope.spawn(move || read_lossy(stderr));
            let writer = input.map(|bytes| {
                scope.spawn(move || -> io::Result<()> {
                    let mut stdin = stdin.expect("piped stdin");
                    stdin.write_all(bytes)
                })
            });
            let reading = scope.spawn(move || reader(&mut stdout));
            // Wait for the reader or the process, whichever ends first.
            let mut status: Option<ExitStatus> = None;
            loop {
                if reading.is_finished() {
                    break;
                }
                if status.is_none() {
                    status = tree.child.try_wait()?;
                }
                if status.is_some() && reading.is_finished() {
                    break;
                }
                if deadline.is_some_and(|d| Instant::now() > d) {
                    tree.kill();
                    let _ = reading.join();
                    return Err(Error::Timeout(t!("git.timeout")));
                }
                std::thread::sleep(Duration::from_millis(5));
            }
            let read_result = reading.join().unwrap_or_else(|_| Err(Error::data(t!("git.readFailed"))));
            if let Err(error) = read_result {
                tree.kill();
                return Err(error);
            }
            let status = match status {
                Some(status) => status,
                None => wait_until(&mut tree, deadline)?,
            };
            let stderr = errors.join().unwrap_or_default();
            if !status.success() {
                return Err(Error::invalid(t!("git.failed", detail = stderr.trim())));
            }
            if let Some(writer) = writer {
                writer.join().unwrap_or(Ok(()))?;
            }
            Ok(())
        })
    }

    /// Network operations have no total deadline, only a deadline for silence: a first clone over
    /// a slow link can legitimately take far longer than any fixed limit. Progress output counts as
    /// activity. While a credential helper or askpass program is running (the user is signing in
    /// in a window or browser), silence is not counted; that wait is capped by
    /// [`LOGIN_WAIT_LIMIT`]. Cancellation and timeouts stop the whole tree, including remote
    /// helpers and ssh.
    pub fn run_network(&self, mut command: Command, cancel: &AtomicBool, idle_timeout: Duration) -> Result<()> {
        if cancel.load(Ordering::SeqCst) {
            return Err(Error::Cancelled);
        }
        command.stdin(Stdio::null()).stdout(Stdio::piped()).stderr(Stdio::piped());
        let mut tree = ProcessTree::spawn(command)?;
        let stdout = tree.child.stdout.take().expect("piped stdout");
        let stderr = tree.child.stderr.take().expect("piped stderr");
        let started = Instant::now();
        let last_activity = Arc::new(AtomicU64::new(0));
        let detail = Arc::new(Mutex::new(NetworkDetail::default()));
        std::thread::scope(|scope| -> Result<()> {
            let activity = Arc::clone(&last_activity);
            let collected = Arc::clone(&detail);
            let errors = scope.spawn(move || {
                pump(stderr, |chunk| {
                    activity.store(started.elapsed().as_millis() as u64, Ordering::SeqCst);
                    collected.lock().unwrap_or_else(|p| p.into_inner()).push(chunk);
                })
            });
            let activity = Arc::clone(&last_activity);
            let output = scope.spawn(move || {
                pump(stdout, |_| activity.store(started.elapsed().as_millis() as u64, Ordering::SeqCst))
            });
            let mut login = LoginWait::default();
            let status = loop {
                if let Some(status) = tree.child.try_wait()? {
                    break status;
                }
                if cancel.load(Ordering::SeqCst) {
                    tree.kill();
                    return Err(Error::Cancelled);
                }
                let now = started.elapsed().as_millis() as u64;
                let idle = now.saturating_sub(last_activity.load(Ordering::SeqCst));
                // Only look for a sign-in window once Git has gone quiet.
                if idle > LOGIN_PROBE_AFTER_MS {
                    match login.observe(tree.waiting_for_login(), Instant::now(), LOGIN_WAIT_LIMIT) {
                        LoginState::Waiting => last_activity.store(now, Ordering::SeqCst),
                        LoginState::TooLong => {
                            tree.kill();
                            return Err(Error::Timeout(login_timeout_message()));
                        }
                        LoginState::None => {}
                    }
                }
                let idle = now.saturating_sub(last_activity.load(Ordering::SeqCst));
                if idle > idle_timeout.as_millis() as u64 {
                    tree.kill();
                    return Err(Error::Timeout(t!("git.remoteStalled")));
                }
                std::thread::sleep(Duration::from_millis(250));
            };
            let _ = output.join();
            let _ = errors.join();
            if cancel.load(Ordering::SeqCst) {
                return Err(Error::Cancelled);
            }
            if !status.success() {
                let mut message = detail.lock().unwrap_or_else(|p| p.into_inner()).message();
                if message.chars().count() > 1600 {
                    message = message.chars().rev().take(1600).collect::<Vec<_>>().into_iter().rev().collect();
                }
                return Err(Error::invalid(format!("{}\n{message}", t!("git.remoteFailed"))));
            }
            Ok(())
        })
    }
}

fn run(mut command: Command, input: Option<InputWriter<'_>>, timeout: Option<Duration>, low_priority: bool) -> Result<GitResult> {
    command.stdin(if input.is_some() { Stdio::piped() } else { Stdio::null() });
    command.stdout(Stdio::piped()).stderr(Stdio::piped());
    let mut tree = ProcessTree::spawn(command)?;
    if low_priority {
        tree.lower_priority();
    }
    let stdin = tree.child.stdin.take();
    let mut stdout = tree.child.stdout.take().expect("piped stdout");
    let stderr = tree.child.stderr.take().expect("piped stderr");
    let deadline = timeout.map(|t| Instant::now() + t);
    std::thread::scope(|scope| -> Result<GitResult> {
        let output = scope.spawn(move || {
            let mut bytes = Vec::new();
            stdout.read_to_end(&mut bytes).map(|_| bytes)
        });
        let errors = scope.spawn(move || read_lossy(stderr));
        let writer = input.map(|write| {
            scope.spawn(move || -> Result<()> {
                let mut stdin = stdin.expect("piped stdin");
                let result = write(&mut stdin);
                drop(stdin);
                result
            })
        });
        let status = wait_until(&mut tree, deadline)?;
        let stdout = output.join().unwrap_or_else(|_| Ok(Vec::new()))?;
        let stderr = errors.join().unwrap_or_default();
        let code = status.code().unwrap_or(-1);
        if let Some(writer) = writer {
            match writer.join().unwrap_or(Ok(())) {
                Ok(()) => {}
                // A broken pipe is just the downstream effect of Git exiting early.
                Err(Error::Io(_)) if code != 0 => {}
                Err(error) => return Err(error),
            }
        }
        Ok(GitResult { code, stdout, stderr })
    })
}

fn wait_until(tree: &mut ProcessTree, deadline: Option<Instant>) -> Result<ExitStatus> {
    loop {
        if let Some(status) = tree.child.try_wait()? {
            return Ok(status);
        }
        if deadline.is_some_and(|d| Instant::now() > d) {
            tree.kill();
            return Err(Error::Timeout(t!("git.timeout")));
        }
        std::thread::sleep(Duration::from_millis(2));
    }
}

fn read_lossy(mut stream: impl Read) -> String {
    let mut bytes = Vec::new();
    let _ = stream.read_to_end(&mut bytes);
    String::from_utf8_lossy(&bytes).into_owned()
}

fn pump(mut stream: impl Read, mut chunk: impl FnMut(&str)) {
    let mut buffer = [0u8; 4096];
    while let Ok(count) = stream.read(&mut buffer) {
        if count == 0 {
            break;
        }
        chunk(&String::from_utf8_lossy(&buffer[..count]));
    }
}

/// Collects a network command's stderr, dropping progress lines so the error message keeps only
/// what explains a failure.
#[derive(Default)]
struct NetworkDetail {
    detail: String,
    pending: String,
}

impl NetworkDetail {
    fn push(&mut self, chunk: &str) {
        self.pending.push_str(chunk);
        let Some(cut) = self.pending.rfind(['\n', '\r']) else { return };
        let complete: String = self.pending[..cut].to_string();
        self.pending = self.pending[cut + 1..].to_string();
        for line in complete.split(['\r', '\n']) {
            let line = line.trim();
            if !line.is_empty() && !is_progress_line(line) {
                self.detail.push_str(line);
                self.detail.push('\n');
            }
        }
        if self.detail.len() > 8000 {
            let mut start = self.detail.len() - 4000;
            while !self.detail.is_char_boundary(start) {
                start += 1;
            }
            self.detail = self.detail[start..].to_string();
        }
    }

    fn message(&self) -> String {
        format!("{}{}", self.detail, self.pending).trim().to_string()
    }
}

pub fn is_progress_line(line: &str) -> bool {
    let line = line.strip_prefix("remote: ").unwrap_or(line);
    const WORDS: [&str; 11] = [
        "Enumerating", "Counting", "Compressing", "Receiving", "Resolving", "Writing", "Total",
        "Delta compression", "Unpacking", "Checking", "Updating",
    ];
    WORDS.iter().any(|word| {
        line.strip_prefix(word).is_some_and(|rest| rest.chars().next().is_none_or(|c| !c.is_alphanumeric() && c != '_'))
    })
}

/// The timeout message when the user did not finish signing in; clients recognise it with
/// [`is_login_timeout`].
pub fn login_timeout_message() -> String {
    t!("git.loginTimeout")
}

/// Whether `text` is [`login_timeout_message`] in any language.
pub fn is_login_timeout(text: &str) -> bool {
    crate::i18n::LANGUAGES.iter().any(|language| crate::i18n::text_in(language, "git.loginTimeout") == Some(text))
}

/// Git's own explanation in a failed network operation's message: what follows the first line
/// (`git.remoteFailed` in any language); `None` for other messages.
pub fn remote_failure_detail(text: &str) -> Option<&str> {
    crate::i18n::LANGUAGES
        .iter()
        .filter_map(|language| crate::i18n::text_in(language, "git.remoteFailed"))
        .find_map(|prefix| text.strip_prefix(prefix))
}

/// Milliseconds of silence after which a network operation checks for a sign-in window.
const LOGIN_PROBE_AFTER_MS: u64 = 2_000;

#[derive(Debug, PartialEq, Eq)]
enum LoginState {
    None,
    Waiting,
    TooLong,
}

/// Total time spent waiting for the user to sign in, across every prompt of one operation.
#[derive(Default)]
struct LoginWait {
    waited: Duration,
    last: Option<Instant>,
}

impl LoginWait {
    fn observe(&mut self, waiting: bool, now: Instant, limit: Duration) -> LoginState {
        if !waiting {
            self.last = None;
            return LoginState::None;
        }
        if let Some(last) = self.last {
            self.waited += now.saturating_duration_since(last);
        }
        self.last = Some(now);
        if self.waited > limit {
            LoginState::TooLong
        } else {
            LoginState::Waiting
        }
    }
}

/// Credential helpers (`git-credential-manager`, `git-credential-wincred`, ...) and askpass
/// programs are what the user interacts with while signing in.
#[cfg_attr(not(windows), allow(dead_code))]
fn is_login_helper(image: &str) -> bool {
    let name = image.rsplit(['\\', '/']).next().unwrap_or(image).to_ascii_lowercase();
    let name = name.strip_suffix(".exe").unwrap_or(&name);
    name.starts_with("git-credential-") || name.contains("askpass")
}

/// A started Git process plus a container for every helper it spawns (a process group on Unix, a
/// job object on Windows). Only an explicit kill stops the tree; a normal exit leaves
/// intentionally detached helpers (such as a credential cache daemon) alone.
struct ProcessTree {
    child: Child,
    #[cfg(windows)]
    job: windows_sys::Win32::Foundation::HANDLE,
}

impl ProcessTree {
    fn spawn(mut command: Command) -> Result<ProcessTree> {
        #[cfg(unix)]
        {
            use std::os::unix::process::CommandExt;
            command.process_group(0);
        }
        #[cfg(windows)]
        {
            use std::os::windows::process::CommandExt;
            const CREATE_NO_WINDOW: u32 = 0x0800_0000;
            command.creation_flags(CREATE_NO_WINDOW);
        }
        let child = command.spawn().map_err(|error| {
            if error.kind() == io::ErrorKind::NotFound {
                Error::invalid(t!("git.cannotStart"))
            } else {
                Error::Io(error)
            }
        })?;
        #[cfg(windows)]
        {
            use std::os::windows::io::AsRawHandle;
            use windows_sys::Win32::Foundation::CloseHandle;
            use windows_sys::Win32::System::JobObjects::{AssignProcessToJobObject, CreateJobObjectW};
            // SAFETY: plain Win32 calls on a handle owned by `child` and a job handle we own.
            let mut job = unsafe { CreateJobObjectW(std::ptr::null(), std::ptr::null()) };
            if !job.is_null() && unsafe { AssignProcessToJobObject(job, child.as_raw_handle() as _) } == 0 {
                unsafe { CloseHandle(job) };
                job = std::ptr::null_mut();
            }
            Ok(ProcessTree { child, job })
        }
        #[cfg(not(windows))]
        Ok(ProcessTree { child })
    }

    fn lower_priority(&self) {
        #[cfg(unix)]
        // SAFETY: setpriority on our own child's pid.
        unsafe {
            libc::setpriority(libc::PRIO_PROCESS, self.child.id() as libc::id_t, 10);
        }
        #[cfg(windows)]
        {
            use std::os::windows::io::AsRawHandle;
            use windows_sys::Win32::System::Threading::{SetPriorityClass, BELOW_NORMAL_PRIORITY_CLASS};
            // SAFETY: the handle belongs to the running child.
            unsafe { SetPriorityClass(self.child.as_raw_handle() as _, BELOW_NORMAL_PRIORITY_CLASS) };
        }
    }

    /// Whether a credential helper or askpass program is running inside this tree (Windows only;
    /// on Unix helpers are not interactive windows, so silence always counts).
    fn waiting_for_login(&self) -> bool {
        #[cfg(windows)]
        {
            use windows_sys::Win32::Foundation::CloseHandle;
            use windows_sys::Win32::System::JobObjects::{JobObjectBasicProcessIdList, QueryInformationJobObject};
            use windows_sys::Win32::System::Threading::{OpenProcess, QueryFullProcessImageNameW, PROCESS_QUERY_LIMITED_INFORMATION};
            if self.job.is_null() {
                return false;
            }
            #[repr(C)]
            struct ProcessIds {
                assigned: u32,
                listed: u32,
                ids: [usize; 64],
            }
            let mut list = ProcessIds { assigned: 0, listed: 0, ids: [0; 64] };
            // SAFETY: the buffer is a JOBOBJECT_BASIC_PROCESS_ID_LIST with room for 64 ids; with
            // more processes the call fails with ERROR_MORE_DATA but still fills what fits.
            unsafe {
                QueryInformationJobObject(
                    self.job,
                    JobObjectBasicProcessIdList,
                    &mut list as *mut ProcessIds as *mut core::ffi::c_void,
                    std::mem::size_of::<ProcessIds>() as u32,
                    std::ptr::null_mut(),
                )
            };
            let _ = list.assigned;
            for &pid in &list.ids[..(list.listed as usize).min(list.ids.len())] {
                // SAFETY: query-only handle, closed right after use.
                let handle = unsafe { OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, 0, pid as u32) };
                if handle.is_null() {
                    continue;
                }
                let mut buffer = [0u16; 1024];
                let mut size = buffer.len() as u32;
                let named = unsafe { QueryFullProcessImageNameW(handle, 0, buffer.as_mut_ptr(), &mut size) } != 0;
                unsafe { CloseHandle(handle) };
                if named && is_login_helper(&String::from_utf16_lossy(&buffer[..size as usize])) {
                    return true;
                }
            }
            false
        }
        #[cfg(not(windows))]
        false
    }

    fn kill(&mut self) {
        #[cfg(unix)]
        // SAFETY: the child leads its own process group (process_group(0)).
        unsafe {
            libc::kill(-(self.child.id() as i32), libc::SIGKILL);
        }
        #[cfg(windows)]
        if !self.job.is_null() {
            // SAFETY: job handle owned by this tree.
            unsafe { windows_sys::Win32::System::JobObjects::TerminateJobObject(self.job, 1) };
        }
        let _ = self.child.kill();
        let _ = self.child.wait();
    }
}

impl Drop for ProcessTree {
    fn drop(&mut self) {
        // A caller that bailed out early must not leave Git (or its helpers) running.
        if let Ok(None) = self.child.try_wait() {
            self.kill();
        }
        #[cfg(windows)]
        if !self.job.is_null() {
            // SAFETY: job handle owned by this tree, closed exactly once.
            unsafe { windows_sys::Win32::Foundation::CloseHandle(self.job) };
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn remote_messages_are_recognised_in_every_language() {
        for language in crate::i18n::LANGUAGES {
            let timeout = crate::i18n::text_in(language, "git.loginTimeout").unwrap();
            assert!(is_login_timeout(timeout));
            let prefix = crate::i18n::text_in(language, "git.remoteFailed").unwrap();
            assert_eq!(remote_failure_detail(&format!("{prefix}\nfatal: x")), Some("\nfatal: x"));
        }
        assert!(!is_login_timeout("Git"));
        assert_eq!(remote_failure_detail("fatal: x"), None);
    }

    #[test]
    fn progress_lines_are_recognised() {
        assert!(is_progress_line("remote: Counting objects: 100% (3/3), done."));
        assert!(is_progress_line("Receiving objects:  50%"));
        assert!(!is_progress_line("fatal: Authentication failed"));
        assert!(!is_progress_line("Totally different"));
    }

    #[test]
    fn network_detail_keeps_errors_only() {
        let mut detail = NetworkDetail::default();
        detail.push("Counting objects: 1\rfatal: could not read Username\nerror: fai");
        detail.push("led to push\n");
        assert_eq!(detail.message(), "fatal: could not read Username\nerror: failed to push");
    }

    #[test]
    fn login_helpers_are_recognised() {
        assert!(is_login_helper(r"C:\Users\a\AppData\Local\WordGit\git\2.56.1.2\ucrt64\bin\git-credential-manager.exe"));
        assert!(is_login_helper("/usr/lib/git-core/git-credential-libsecret"));
        assert!(is_login_helper(r"C:\tools\ssh-askpass.EXE"));
        assert!(!is_login_helper(r"C:\Program Files\Git\cmd\git.exe"));
        assert!(!is_login_helper(r"C:\Windows\System32\OpenSSH\ssh.exe"));
    }

    #[test]
    fn login_wait_accumulates_only_while_signing_in() {
        let limit = Duration::from_secs(10);
        let start = Instant::now();
        let mut wait = LoginWait::default();
        assert_eq!(wait.observe(true, start, limit), LoginState::Waiting);
        assert_eq!(wait.observe(true, start + Duration::from_secs(6), limit), LoginState::Waiting);
        // The window closed; time without it does not count.
        assert_eq!(wait.observe(false, start + Duration::from_secs(100), limit), LoginState::None);
        assert_eq!(wait.observe(true, start + Duration::from_secs(200), limit), LoginState::Waiting);
        assert_eq!(wait.observe(true, start + Duration::from_secs(203), limit), LoginState::Waiting);
        assert_eq!(wait.observe(true, start + Duration::from_secs(205), limit), LoginState::TooLong);
    }

    #[test]
    fn versions_are_parsed() {
        assert_eq!(parse_version("git version 2.56.1.windows.2"), Some((2, 56, 1)));
        assert_eq!(parse_version("git version 2.39.5 (Apple Git-154)"), Some((2, 39, 5)));
        assert_eq!(parse_version("git version 2.46"), Some((2, 46, 0)));
        assert_eq!(parse_version("not git"), None);
    }
}
