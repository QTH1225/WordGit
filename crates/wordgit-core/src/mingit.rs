//! MinGit for Windows, downloaded on demand instead of shipped inside the add-in.
//!
//! The version, file name and SHA-256 are pinned in `scripts/toolchains/mingit.json`. Every source (domestic
//! mirrors first, GitHub last) must produce exactly that archive, so a mirror cannot substitute
//! anything. Archives are unpacked into `<root>/git/.staging-*`, checked, marked complete and only
//! then renamed to `<root>/git/<version>`, so an interrupted install never leaves a half Git that
//! [`crate::git::Git::locate`] would pick up. Users without network access can import the same ZIP.

use crate::zipread::{read_central_directory, seek_to_data};
use crate::{fsutil, Error, Result};
use flate2::read::DeflateDecoder;
use serde::{Deserialize, Serialize};
use sha2::{Digest, Sha256};
use std::fs::{self, File};
use std::io::{BufWriter, Read, Write};
use std::path::{Component, Path, PathBuf};
use std::sync::atomic::AtomicBool;
use std::sync::OnceLock;

/// Written into a finished install; a version folder without it is ignored and removed later.
const MARKER: &str = ".wordgit-mingit";
const MAX_ENTRIES: usize = 20_000;
const MAX_UNPACKED_BYTES: u64 = 1024 * 1024 * 1024;

#[derive(Clone, Debug, Deserialize, Serialize)]
pub struct Pin {
    pub version: String,
    pub tag: String,
    pub file: String,
    pub sha256: String,
    pub size: u64,
    pub sources: Vec<String>,
}

impl Pin {
    pub fn urls(&self) -> Vec<String> {
        self.sources.iter().map(|s| s.replace("{tag}", &self.tag).replace("{file}", &self.file)).collect()
    }
}

pub fn pin() -> &'static Pin {
    static PIN: OnceLock<Pin> = OnceLock::new();
    PIN.get_or_init(|| {
        serde_json::from_str(include_str!("../../../scripts/toolchains/mingit.json")).expect("scripts/toolchains/mingit.json is valid")
    })
}

pub fn tools_root(root: &Path) -> PathBuf {
    root.join("git")
}

fn executable_in(folder: &Path) -> PathBuf {
    folder.join("cmd").join("git.exe")
}

fn is_complete(folder: &Path) -> bool {
    folder.join(MARKER).is_file() && executable_in(folder).is_file()
}

/// The downloaded MinGit's `cmd\git.exe`: the pinned version if present, otherwise the newest
/// complete earlier download (so an upgrade keeps working until the new version is fetched).
pub fn installed(root: &Path) -> Option<PathBuf> {
    let tools = tools_root(root);
    let pinned = tools.join(&pin().version);
    if is_complete(&pinned) {
        return Some(executable_in(&pinned));
    }
    let mut versions: Vec<(Vec<u32>, PathBuf)> = fs::read_dir(&tools)
        .ok()?
        .flatten()
        .map(|entry| entry.path())
        .filter(|path| is_complete(path))
        .filter_map(|path| {
            let name = path.file_name()?.to_str()?.to_string();
            let key: Option<Vec<u32>> = name.split('.').map(|part| part.parse().ok()).collect();
            Some((key?, path))
        })
        .collect();
    versions.sort();
    versions.pop().map(|(_, path)| executable_in(&path))
}

/// Whether the pinned version is already installed.
pub fn pinned_installed(root: &Path) -> bool {
    is_complete(&tools_root(root).join(&pin().version))
}

pub fn sha256_file(path: &Path) -> Result<String> {
    let mut file = File::open(path)?;
    let mut hasher = Sha256::new();
    let mut buffer = vec![0u8; 1 << 16];
    loop {
        let count = file.read(&mut buffer)?;
        if count == 0 {
            break;
        }
        hasher.update(&buffer[..count]);
    }
    Ok(crate::hex(&hasher.finalize()))
}

fn install_lock(root: &Path) -> Result<fsutil::FileLock> {
    let tools = tools_root(root);
    fs::create_dir_all(&tools)?;
    fsutil::try_lock(&tools.join("install.lock"))?
        .ok_or_else(|| Error::invalid(t!("mingit.busy")))
}

/// Installs the pinned MinGit from a local ZIP (offline import, or a finished download).
pub fn install_archive(root: &Path, archive: &Path) -> Result<PathBuf> {
    let pin = pin();
    let _lock = install_lock(root)?;
    let actual = sha256_file(archive)?;
    if !actual.eq_ignore_ascii_case(&pin.sha256) {
        return Err(Error::invalid(t!(
            "mingit.wrongArchive",
            file = pin.file,
            url = pin.urls().last().cloned().unwrap_or_default()
        )));
    }
    install_verified(root, archive, &pin.version)
}

/// Unpacks an already verified archive as `<root>/git/<version>`.
fn install_verified(root: &Path, archive: &Path, version: &str) -> Result<PathBuf> {
    let tools = tools_root(root);
    let target = tools.join(version);
    if is_complete(&target) {
        return Ok(executable_in(&target));
    }
    let staging = tools.join(format!(".staging-{}", crate::random_hex(6)));
    let outcome = (|| -> Result<PathBuf> {
        extract_zip(archive, &staging)?;
        if !executable_in(&staging).is_file() {
            return Err(Error::data(t!("mingit.notMinGit")));
        }
        fsutil::write_durable(&staging.join(MARKER), version.as_bytes())?;
        if target.exists() {
            fs::remove_dir_all(&target)?;
        }
        fs::rename(&staging, &target)?;
        Ok(executable_in(&target))
    })();
    if outcome.is_err() {
        let _ = fs::remove_dir_all(&staging);
    }
    let executable = outcome?;
    remove_stale(root, version);
    Ok(executable)
}

/// Removes other versions, unfinished installs and leftover downloads. Folders still in use
/// (a running git.exe) fail to delete and are retried next time; the marker goes first so a
/// partly deleted version is never picked up.
fn remove_stale(root: &Path, keep: &str) {
    let Ok(entries) = fs::read_dir(tools_root(root)) else { return };
    for entry in entries.flatten() {
        let path = entry.path();
        let name = entry.file_name().to_string_lossy().into_owned();
        if name == keep || name == "install.lock" {
            continue;
        }
        if path.is_dir() {
            let _ = fs::remove_file(path.join(MARKER));
            let _ = fs::remove_dir_all(&path);
        } else if name.starts_with(".download-") {
            let _ = fs::remove_file(&path);
        }
    }
}

/// A ZIP member name as a relative path, rejecting anything that could escape `dest`.
fn safe_relative(name: &str) -> Option<PathBuf> {
    let normalized = name.replace('\\', "/");
    let trimmed = normalized.trim_end_matches('/');
    if trimmed.is_empty() || normalized.starts_with('/') || trimmed.contains(':') {
        return None;
    }
    let path = PathBuf::from(trimmed);
    path.components().all(|c| matches!(c, Component::Normal(_))).then_some(path)
}

/// Extracts every member of `archive` under `dest`, checking CRC-32 and sizes.
pub(crate) fn extract_zip(archive: &Path, dest: &Path) -> Result<()> {
    let bad = |what: &str| Error::data(t!("mingit.badArchive", what));
    let mut file = File::open(archive)?;
    let entries = read_central_directory(&mut file).map_err(|_| bad(&t!("mingit.badDirectory")))?;
    if entries.len() > MAX_ENTRIES {
        return Err(bad(&t!("mingit.tooManyFiles")));
    }
    fs::create_dir_all(dest)?;
    let mut total = 0u64;
    for entry in &entries {
        let relative = safe_relative(&entry.name).ok_or_else(|| bad(&t!("mingit.unsafePath", path = entry.name)))?;
        let target = dest.join(&relative);
        if entry.name.ends_with('/') || entry.name.ends_with('\\') {
            fs::create_dir_all(&target)?;
            continue;
        }
        total = total.saturating_add(entry.uncompressed_size);
        if total > MAX_UNPACKED_BYTES {
            return Err(bad(&t!("mingit.tooLarge")));
        }
        if let Some(parent) = target.parent() {
            fs::create_dir_all(parent)?;
        }
        seek_to_data(&mut file, entry).map_err(|_| bad(&entry.name))?;
        let raw = (&mut file).take(entry.compressed_size);
        let mut reader: Box<dyn Read> = match entry.method {
            0 => Box::new(raw),
            8 => Box::new(DeflateDecoder::new(raw)),
            _ => return Err(bad(&t!("mingit.unsupportedMethod", path = entry.name))),
        };
        let mut output = BufWriter::new(File::create(&target)?);
        let mut crc = crc32fast::Hasher::new();
        let mut written = 0u64;
        let mut buffer = vec![0u8; 1 << 16];
        loop {
            let count = reader.read(&mut buffer).map_err(|_| bad(&entry.name))?;
            if count == 0 {
                break;
            }
            written += count as u64;
            if written > entry.uncompressed_size {
                return Err(bad(&entry.name));
            }
            crc.update(&buffer[..count]);
            output.write_all(&buffer[..count])?;
        }
        output.flush()?;
        if written != entry.uncompressed_size || crc.finalize() != entry.crc {
            return Err(bad(&entry.name));
        }
    }
    Ok(())
}

/// Download progress: bytes received, expected total (0 when unknown) and the source host.
pub type Progress<'a> = &'a mut dyn FnMut(u64, u64, &str);

/// Computes SHA-256 while streaming downloaded bytes to disk so the archive is not re-read twice.
struct HashingWriter<W> {
    inner: W,
    hasher: Sha256,
}

impl<W: Write> HashingWriter<W> {
    fn new(inner: W) -> Self {
        Self { inner, hasher: Sha256::new() }
    }

    fn finish(mut self) -> std::io::Result<(W, String)> {
        self.inner.flush()?;
        Ok((self.inner, crate::hex(&self.hasher.finalize())))
    }
}

impl<W: Write> Write for HashingWriter<W> {
    fn write(&mut self, buf: &[u8]) -> std::io::Result<usize> {
        let count = self.inner.write(buf)?;
        self.hasher.update(&buf[..count]);
        Ok(count)
    }

    fn flush(&mut self) -> std::io::Result<()> {
        self.inner.flush()
    }
}

/// Makes sure the pinned MinGit is installed, downloading it if needed. Returns `git.exe`.
/// Holds `install.lock` across the entire download + unpack so two windows never download twice.
pub fn ensure(root: &Path, cancel: &AtomicBool, progress: Progress<'_>) -> Result<PathBuf> {
    let pin = pin();
    if pinned_installed(root) {
        return Ok(executable_in(&tools_root(root).join(&pin.version)));
    }
    let _lock = install_lock(root)?;
    if pinned_installed(root) {
        return Ok(executable_in(&tools_root(root).join(&pin.version)));
    }
    let archive = download(root, cancel, progress)?;
    let result = install_verified(root, &archive, &pin.version);
    let _ = fs::remove_file(&archive);
    result
}

/// Downloads the pinned archive, trying each source in turn, and returns the SHA-256 verified file.
pub fn download(root: &Path, cancel: &AtomicBool, progress: Progress<'_>) -> Result<PathBuf> {
    let pin = pin();
    let tools = tools_root(root);
    fs::create_dir_all(&tools)?;
    let mut failures = Vec::new();
    for url in pin.urls() {
        if cancel.load(std::sync::atomic::Ordering::SeqCst) {
            return Err(Error::Cancelled);
        }
        let host = url.trim_start_matches("https://").split('/').next().unwrap_or("").to_string();
        let target = tools.join(format!(".download-{}.zip", crate::random_hex(6)));
        let attempt = (|| -> Result<()> {
            let mut writer = HashingWriter::new(BufWriter::new(File::create(&target)?));
            http::get(&url, &mut writer, pin.size.saturating_mul(2), cancel, &mut |done, total| progress(done, total, &host))?;
            let (buffered, actual) = writer.finish()?;
            let file = buffered.into_inner().map_err(|error| error.into_error())?;
            file.sync_all()?;
            drop(file);
            if !actual.eq_ignore_ascii_case(&pin.sha256) {
                return Err(Error::data(t!("mingit.checksumMismatch")));
            }
            Ok(())
        })();
        match attempt {
            Ok(()) => return Ok(target),
            Err(Error::Cancelled) => {
                let _ = fs::remove_file(&target);
                return Err(Error::Cancelled);
            }
            Err(error) => {
                let _ = fs::remove_file(&target);
                failures.push(t!("mingit.hostFailed", host, error));
            }
        }
    }
    Err(Error::invalid(t!(
        "mingit.downloadFailed",
        failures = failures.join("\n"),
        file = pin.file,
        urls = pin.urls().join("\n")
    )))
}

#[cfg(windows)]
mod http {
    //! HTTPS GET through WinHTTP: uses the system proxy settings and certificate store, and needs
    //! no TLS crate.
    use crate::{Error, Result};
    use std::ffi::c_void;
    use std::io::Write;
    use std::sync::atomic::{AtomicBool, Ordering};
    use windows_sys::Win32::Networking::WinHttp::*;

    struct Handle(*mut c_void);

    impl Drop for Handle {
        fn drop(&mut self) {
            if !self.0.is_null() {
                // SAFETY: a handle returned by WinHttpOpen/Connect/OpenRequest, closed once.
                unsafe { WinHttpCloseHandle(self.0) };
            }
        }
    }

    fn wide(text: &str) -> Vec<u16> {
        text.encode_utf16().chain(std::iter::once(0)).collect()
    }

    /// `step` names what failed; it runs after the thread's last OS error has been read.
    fn failure(step: impl FnOnce() -> String) -> Error {
        let code = std::io::Error::last_os_error().raw_os_error().unwrap_or(0);
        let step = step();
        let reason = match code {
            12002 => t!("mingit.netTimeout"),
            12007 => t!("mingit.netResolve"),
            12029 => t!("mingit.netConnect"),
            12030 => t!("mingit.netReset"),
            12175 | 12044 | 12045 | 12057 | 12038 | 12037 => t!("mingit.netCertificate"),
            12180 => t!("mingit.netProxyScript"),
            _ => t!("mingit.netCode", code),
        };
        Error::invalid(t!("mingit.stepFailed", step, reason))
    }

    fn query_number(request: &Handle, info: u32) -> Option<u64> {
        let mut value: u32 = 0;
        let mut size = std::mem::size_of::<u32>() as u32;
        // SAFETY: a 4-byte buffer for a FLAG_NUMBER header query (MinGit is far below 4 GB).
        let ok = unsafe {
            WinHttpQueryHeaders(
                request.0,
                info | WINHTTP_QUERY_FLAG_NUMBER,
                std::ptr::null(),
                &mut value as *mut u32 as *mut c_void,
                &mut size,
                std::ptr::null_mut(),
            )
        };
        (ok != 0).then_some(value as u64)
    }

    pub fn get(url: &str, out: &mut dyn Write, limit: u64, cancel: &AtomicBool, progress: &mut dyn FnMut(u64, u64)) -> Result<()> {
        let rest = url.strip_prefix("https://").ok_or_else(|| Error::invalid(t!("mingit.httpsOnly")))?;
        let (host, path) = match rest.find('/') {
            Some(at) => (&rest[..at], &rest[at..]),
            None => (rest, "/"),
        };
        let agent = wide(concat!("WordGit/", env!("CARGO_PKG_VERSION")));
        // SAFETY: plain WinHTTP calls; every handle is owned by a `Handle` and closed on drop.
        let session = Handle(unsafe {
            WinHttpOpen(agent.as_ptr(), WINHTTP_ACCESS_TYPE_AUTOMATIC_PROXY, std::ptr::null(), std::ptr::null(), 0)
        });
        if session.0.is_null() {
            return Err(failure(|| t!("mingit.stepInit")));
        }
        // Resolve/connect in 8 s, send/each read wait in 15 s so dead mirrors fail over promptly.
        unsafe { WinHttpSetTimeouts(session.0, 8_000, 8_000, 15_000, 15_000) };
        if cancel.load(Ordering::SeqCst) {
            return Err(Error::Cancelled);
        }
        let host_w = wide(host);
        let connect = Handle(unsafe { WinHttpConnect(session.0, host_w.as_ptr(), INTERNET_DEFAULT_HTTPS_PORT, 0) });
        if connect.0.is_null() {
            return Err(failure(|| t!("mingit.stepConnect")));
        }
        let verb = wide("GET");
        let path_w = wide(path);
        let request = Handle(unsafe {
            WinHttpOpenRequest(connect.0, verb.as_ptr(), path_w.as_ptr(), std::ptr::null(), std::ptr::null(), std::ptr::null(), WINHTTP_FLAG_SECURE)
        });
        if request.0.is_null() {
            return Err(failure(|| t!("mingit.stepRequest")));
        }
        let redirect_policy: u32 = WINHTTP_OPTION_REDIRECT_POLICY_DISALLOW_HTTPS_TO_HTTP;
        unsafe {
            WinHttpSetOption(
                request.0,
                WINHTTP_OPTION_REDIRECT_POLICY,
                &redirect_policy as *const u32 as *const c_void,
                std::mem::size_of::<u32>() as u32,
            );
        }
        if cancel.load(Ordering::SeqCst) {
            return Err(Error::Cancelled);
        }
        if unsafe { WinHttpSendRequest(request.0, std::ptr::null(), 0, std::ptr::null(), 0, 0, 0) } == 0 {
            if cancel.load(Ordering::SeqCst) {
                return Err(Error::Cancelled);
            }
            return Err(failure(|| t!("mingit.stepSend")));
        }
        if cancel.load(Ordering::SeqCst) {
            return Err(Error::Cancelled);
        }
        if unsafe { WinHttpReceiveResponse(request.0, std::ptr::null_mut()) } == 0 {
            if cancel.load(Ordering::SeqCst) {
                return Err(Error::Cancelled);
            }
            return Err(failure(|| t!("mingit.stepReceive")));
        }
        let status = query_number(&request, WINHTTP_QUERY_STATUS_CODE).ok_or_else(|| failure(|| t!("mingit.stepStatus")))?;
        if status != 200 {
            return Err(Error::invalid(t!("mingit.httpStatus", status)));
        }
        let total = query_number(&request, WINHTTP_QUERY_CONTENT_LENGTH).unwrap_or(0);
        let mut done = 0u64;
        let mut buffer = vec![0u8; 1 << 16];
        progress(0, total);
        loop {
            if cancel.load(Ordering::SeqCst) {
                return Err(Error::Cancelled);
            }
            let mut read = 0u32;
            if unsafe { WinHttpReadData(request.0, buffer.as_mut_ptr() as *mut c_void, buffer.len() as u32, &mut read) } == 0 {
                return Err(failure(|| t!("mingit.stepDownload")));
            }
            if read == 0 {
                break;
            }
            done += read as u64;
            if done > limit {
                return Err(Error::data(t!("mingit.badSize")));
            }
            out.write_all(&buffer[..read as usize])?;
            progress(done, total);
        }
        if total != 0 && done != total {
            return Err(Error::invalid(t!("mingit.truncated")));
        }
        Ok(())
    }
}

#[cfg(not(windows))]
mod http {
    use crate::{Error, Result};
    use std::io::Write;
    use std::sync::atomic::AtomicBool;

    pub fn get(_url: &str, _out: &mut dyn Write, _limit: u64, _cancel: &AtomicBool, _progress: &mut dyn FnMut(u64, u64)) -> Result<()> {
        Err(Error::invalid(t!("mingit.windowsOnly")))
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::docx::ZipWriter;

    fn temp(name: &str) -> PathBuf {
        let path = std::env::temp_dir().join(format!("wordgit-mingit-{name}-{}", crate::random_hex(4)));
        fs::create_dir_all(&path).unwrap();
        path
    }

    fn fake_mingit(entries: &[(&str, &[u8])]) -> Vec<u8> {
        let mut zip = ZipWriter::new(Vec::new());
        for (name, body) in entries {
            let mut entry = zip.start_entry(name).unwrap();
            zip.write_entry(&mut entry, body).unwrap();
            zip.end_entry(entry).unwrap();
        }
        zip.finish().unwrap()
    }

    #[test]
    fn pin_is_well_formed() {
        let pin = pin();
        assert_eq!(pin.sha256.len(), 64);
        assert!(pin.file.starts_with("MinGit-") && pin.file.ends_with("-64-bit.zip"));
        assert!(pin.urls().iter().all(|u| u.starts_with("https://") && u.ends_with(&pin.file) && !u.contains('{')));
        assert!(pin.urls().last().unwrap().starts_with("https://github.com/git-for-windows/"));
    }

    #[test]
    fn rejects_paths_that_escape() {
        assert_eq!(safe_relative("cmd/git.exe"), Some(PathBuf::from("cmd/git.exe")));
        assert_eq!(safe_relative("usr\\bin\\ssh.exe"), Some(PathBuf::from("usr/bin/ssh.exe")));
        assert_eq!(safe_relative("etc/"), Some(PathBuf::from("etc")));
        for bad in ["../evil.exe", "/abs", "C:/x", "a/../../b", "", "./x"] {
            assert_eq!(safe_relative(bad), None, "{bad}");
        }
    }

    #[test]
    fn installs_verified_archive_and_replaces_older_versions() {
        let root = temp("install");
        let archive = root.join("mingit.zip");
        fs::write(&archive, fake_mingit(&[("cmd/git.exe", b"exe"), ("etc/gitconfig", b"[core]\n")])).unwrap();
        // An older complete install and a stale download.
        let old = tools_root(&root).join("2.40.0");
        fs::create_dir_all(old.join("cmd")).unwrap();
        fs::write(old.join("cmd").join("git.exe"), b"old").unwrap();
        fs::write(old.join(MARKER), b"2.40.0").unwrap();
        fs::write(tools_root(&root).join(".download-abc.zip"), b"partial").unwrap();
        assert_eq!(installed(&root), Some(executable_in(&old)));

        let executable = install_verified(&root, &archive, "9.9.9").unwrap();
        assert_eq!(fs::read(&executable).unwrap(), b"exe");
        assert_eq!(fs::read(tools_root(&root).join("9.9.9").join("etc").join("gitconfig")).unwrap(), b"[core]\n");
        assert!(!old.exists());
        assert!(!tools_root(&root).join(".download-abc.zip").exists());
        assert_eq!(installed(&root), Some(executable));
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn rejects_archive_without_git_or_with_wrong_hash() {
        let root = temp("reject");
        let archive = root.join("other.zip");
        fs::write(&archive, fake_mingit(&[("readme.txt", b"hi")])).unwrap();
        assert!(install_verified(&root, &archive, "9.9.9").is_err());
        assert!(installed(&root).is_none());
        let error = install_archive(&root, &archive).unwrap_err().to_string();
        assert!(error.contains("SHA-256"), "{error}");
        let leftovers: Vec<_> = fs::read_dir(tools_root(&root)).unwrap().flatten().map(|e| e.file_name()).collect();
        assert!(leftovers.iter().all(|name| name == "install.lock"), "{leftovers:?}");
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn rejects_traversal_and_corruption() {
        let root = temp("corrupt");
        let evil = root.join("evil.zip");
        fs::write(&evil, fake_mingit(&[("../escape.txt", b"x")])).unwrap();
        assert!(extract_zip(&evil, &root.join("out")).is_err());
        assert!(!root.join("escape.txt").exists());
        // A stored (uncompressed) member, so one flipped data byte only breaks the CRC.
        let mut bytes = fake_mingit(&[("share/blob.bin", &[7u8; 4096])]);
        let at = bytes.windows(4).position(|w| w == [7, 7, 7, 7]).expect("stored data");
        bytes[at] ^= 0xFF;
        let damaged = root.join("damaged.zip");
        fs::write(&damaged, bytes).unwrap();
        assert!(extract_zip(&damaged, &root.join("out2")).is_err());
        let _ = fs::remove_dir_all(&root);
    }

    #[test]
    fn ensure_respects_install_lock_and_streaming_hash_matches_file() {
        let root = temp("lock-and-hash");
        let sample = root.join("sample.bin");
        let payload = b"WordGit streaming SHA-256 verification payload";
        let mut writer = HashingWriter::new(BufWriter::new(File::create(&sample).unwrap()));
        writer.write_all(payload).unwrap();
        let (buffered, streamed_hash) = writer.finish().unwrap();
        drop(buffered);
        assert_eq!(streamed_hash, sha256_file(&sample).unwrap());

        let held = install_lock(&root).unwrap();
        let cancel = AtomicBool::new(false);
        let error = ensure(&root, &cancel, &mut |_, _, _| {}).unwrap_err().to_string();
        assert!(error.contains("正在安装 Git"), "{error}");
        drop(held);
        let _ = fs::remove_dir_all(&root);
    }
}
