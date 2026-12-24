//! File helpers shared by the history and working-copy code: checksums, exclusive repository
//! locks, durable small-file writes and atomic replacement with a backup.

use crate::{Error, Result};
use sha2::{Digest, Sha256};
use std::fs::{self, File, OpenOptions};
use std::io::{Read, Write};
use std::path::{Path, PathBuf};
use std::time::SystemTime;

/// SHA-256 of a file's contents, or `None` when it does not exist.
pub fn checksum(path: &Path) -> Result<Option<String>> {
    let mut file = match open_shared(path) {
        Ok(file) => file,
        Err(error) if error.kind() == std::io::ErrorKind::NotFound => return Ok(None),
        Err(error) => return Err(error.into()),
    };
    let mut sha = Sha256::new();
    let mut buffer = vec![0u8; 64 * 1024];
    loop {
        let count = file.read(&mut buffer)?;
        if count == 0 {
            break;
        }
        sha.update(&buffer[..count]);
    }
    Ok(Some(crate::hex(&sha.finalize())))
}

/// Checksum of a file that must exist.
pub fn file_checksum(path: &Path) -> Result<String> {
    checksum(path)?.ok_or_else(|| Error::invalid(t!("fsutil.notFound", path = path.display())))
}

/// Opens for reading while letting the editor keep writing, renaming or deleting the file.
pub fn open_shared(path: &Path) -> std::io::Result<File> {
    let mut options = OpenOptions::new();
    options.read(true);
    #[cfg(windows)]
    {
        use std::os::windows::fs::OpenOptionsExt;
        const FILE_SHARE_READ: u32 = 1;
        const FILE_SHARE_WRITE: u32 = 2;
        const FILE_SHARE_DELETE: u32 = 4;
        options.share_mode(FILE_SHARE_READ | FILE_SHARE_WRITE | FILE_SHARE_DELETE);
    }
    options.open(path)
}

/// Size and modification time, used to prove a file did not change between two passes.
#[derive(Clone, Copy, Debug, PartialEq, Eq)]
pub struct Stamp {
    pub length: u64,
    pub modified: Option<SystemTime>,
}

pub fn stamp(path: &Path) -> Result<Stamp> {
    let meta = fs::metadata(path)?;
    Ok(Stamp { length: meta.len(), modified: meta.modified().ok() })
}

/// An exclusive, non-blocking lock on `path` held until dropped.
pub struct FileLock {
    _file: File,
}

/// `Ok(None)` when another process already holds the lock.
pub fn try_lock(path: &Path) -> Result<Option<FileLock>> {
    if let Some(parent) = path.parent() {
        fs::create_dir_all(parent)?;
    }
    #[cfg(windows)]
    {
        use std::os::windows::fs::OpenOptionsExt;
        match OpenOptions::new().read(true).write(true).create(true).truncate(false).share_mode(0).open(path) {
            Ok(file) => Ok(Some(FileLock { _file: file })),
            Err(error) if matches!(error.raw_os_error(), Some(32) | Some(33)) => Ok(None),
            Err(error) => Err(error.into()),
        }
    }
    #[cfg(unix)]
    {
        use std::os::unix::io::AsRawFd;
        let file = OpenOptions::new().read(true).write(true).create(true).truncate(false).open(path)?;
        // SAFETY: flock on a descriptor we own; released when the file is closed.
        let locked = unsafe { libc::flock(file.as_raw_fd(), libc::LOCK_EX | libc::LOCK_NB) };
        if locked == 0 {
            Ok(Some(FileLock { _file: file }))
        } else {
            let error = std::io::Error::last_os_error();
            if error.raw_os_error() == Some(libc::EWOULDBLOCK) {
                Ok(None)
            } else {
                Err(error.into())
            }
        }
    }
}

/// Like [`try_lock`], but keeps retrying for up to `wait` before giving up. A lock that was just
/// released can stay held for a moment: on Unix a child process forked by another thread shares
/// the descriptor until it calls exec, and a WordGit operation that is just finishing on another
/// thread or process releases a few milliseconds later.
pub fn lock_within(path: &Path, wait: std::time::Duration) -> Result<Option<FileLock>> {
    let deadline = std::time::Instant::now() + wait;
    loop {
        if let Some(lock) = try_lock(path)? {
            return Ok(Some(lock));
        }
        if std::time::Instant::now() >= deadline {
            return Ok(None);
        }
        std::thread::sleep(std::time::Duration::from_millis(20));
    }
}

/// Writes a small file through a temporary sibling and an atomic rename, flushing data first.
pub fn write_durable(path: &Path, bytes: &[u8]) -> Result<()> {
    let temporary = sibling(path, ".tmp");
    {
        let mut file = File::create(&temporary)?;
        file.write_all(bytes)?;
        file.sync_all()?;
    }
    let result = replace_file(&temporary, path);
    if result.is_err() {
        let _ = fs::remove_file(&temporary);
    }
    result?;
    sync_parent(path);
    Ok(())
}

/// Atomically moves `source` over `target` (which may or may not exist), retrying briefly on
/// Windows when the editor or OS filter driver is still releasing a recently closed file handle.
pub fn replace_file(source: &Path, target: &Path) -> std::io::Result<()> {
    // std::fs::rename replaces existing targets atomically on both Unix and Windows
    // (MoveFileExW with MOVEFILE_REPLACE_EXISTING).
    retry_transient_lock(target, || fs::rename(source, target))
}

/// Replaces `target` with `source` and keeps the previous `target` as `backup`, like .NET's
/// `File.Replace`. `target` is never missing: it is hard-linked (or copied) to the backup first.
pub fn replace_with_backup(source: &Path, target: &Path, backup: &Path) -> std::io::Result<()> {
    replace_with_backup_inner(source, target, backup, true)
}

fn replace_with_backup_inner(source: &Path, target: &Path, backup: &Path, try_hard_link: bool) -> std::io::Result<()> {
    let _ = fs::remove_file(backup);
    let mut copied = false;
    if try_hard_link {
        match retry_transient_lock(target, || fs::hard_link(target, backup)) {
            Ok(()) => {}
            Err(err) if err.kind() == std::io::ErrorKind::NotFound => return Err(err),
            Err(_) => {
                if let Err(err) = copy_and_sync_backup(target, backup) {
                    remove_copied_backup(backup);
                    return Err(err);
                }
                copied = true;
            }
        }
    } else {
        if let Err(err) = copy_and_sync_backup(target, backup) {
            remove_copied_backup(backup);
            return Err(err);
        }
        copied = true;
    }
    if let Err(err) = retry_transient_lock(target, || fs::rename(source, target)) {
        if copied {
            remove_copied_backup(backup);
        } else {
            // Never clear read-only on a hard-linked backup: it shares target's attributes.
            let _ = fs::remove_file(backup);
        }
        if is_readonly_access_denied(&err, target) {
            return Err(std::io::Error::other(format!(
                "cannot replace read-only file '{}': os error {:?}",
                target.display(),
                err.raw_os_error()
            )));
        }
        return Err(err);
    }
    sync_parent(target);
    Ok(())
}

fn copy_and_sync_backup(target: &Path, backup: &Path) -> std::io::Result<()> {
    retry_transient_lock(target, || fs::copy(target, backup))?;
    sync_backup_file(backup)
}

/// Flushes a copied backup file using a writable handle. On Windows, `FlushFileBuffers` fails with
/// `ERROR_ACCESS_DENIED` (os error 5) when given a read-only handle from `File::open`.
fn sync_backup_file(backup: &Path) -> std::io::Result<()> {
    let open_rw = || OpenOptions::new().read(true).write(true).open(backup);
    let file = match open_rw() {
        Ok(file) => file,
        Err(err) if err.kind() == std::io::ErrorKind::PermissionDenied => {
            let cleared = clear_readonly_if_set(backup);
            if !cleared {
                return Err(backup_flush_error(backup, &err));
            }
            open_rw().map_err(|retry_err| backup_flush_error(backup, &retry_err))?
        }
        Err(err) => return Err(err),
    };
    file.sync_all().map_err(|err| {
        if err.kind() == std::io::ErrorKind::PermissionDenied {
            backup_flush_error(backup, &err)
        } else {
            err
        }
    })
}

fn clear_readonly_if_set(path: &Path) -> bool {
    let Ok(meta) = fs::metadata(path) else { return false };
    let mut perms = meta.permissions();
    #[allow(clippy::permissions_set_readonly_false)]
    if perms.readonly() {
        perms.set_readonly(false);
        return fs::set_permissions(path, perms).is_ok();
    }
    false
}

fn remove_copied_backup(backup: &Path) {
    if fs::remove_file(backup).is_err() && backup.exists() {
        clear_readonly_if_set(backup);
        let _ = fs::remove_file(backup);
    }
}

/// Uses `ErrorKind::Other` and avoids "access is denied" wording so callers do not misclassify a
/// backup flush failure as `file_locked`.
fn backup_flush_error(backup: &Path, err: &std::io::Error) -> std::io::Error {
    std::io::Error::other(format!("cannot flush backup '{}': os error {:?}", backup.display(), err.raw_os_error()))
}

#[cfg(windows)]
fn is_readonly_access_denied(err: &std::io::Error, target: &Path) -> bool {
    err.raw_os_error() == Some(5) && fs::metadata(target).map(|m| m.permissions().readonly()).unwrap_or(false)
}

#[cfg(not(windows))]
fn is_readonly_access_denied(_err: &std::io::Error, _target: &Path) -> bool {
    false
}

fn retry_transient_lock<T, F>(target: &Path, mut operation: F) -> std::io::Result<T>
where
    F: FnMut() -> std::io::Result<T>,
{
    const DELAYS_MS: [u64; 10] = [15, 25, 40, 65, 100, 150, 200, 250, 300, 350];
    let mut attempt = 0usize;
    loop {
        match operation() {
            Ok(value) => return Ok(value),
            Err(err) if attempt < DELAYS_MS.len() && is_transient_replace_lock(&err, target) => {
                std::thread::sleep(std::time::Duration::from_millis(DELAYS_MS[attempt]));
                attempt += 1;
            }
            Err(err) => return Err(err),
        }
    }
}

#[cfg(windows)]
fn is_transient_replace_lock(err: &std::io::Error, target: &Path) -> bool {
    if !matches!(err.raw_os_error(), Some(5) | Some(32) | Some(33)) {
        return false;
    }
    // Fail immediately when the file genuinely carries the read-only attribute rather than a transient handle lock.
    !fs::metadata(target).map(|m| m.permissions().readonly()).unwrap_or(false)
}

#[cfg(not(windows))]
fn is_transient_replace_lock(_err: &std::io::Error, _target: &Path) -> bool {
    false
}

/// Flushes a directory entry change (rename, create) on Unix; a no-op on Windows.
pub fn sync_parent(path: &Path) {
    #[cfg(unix)]
    if let Some(parent) = path.parent() {
        if let Ok(directory) = File::open(parent) {
            let _ = directory.sync_all();
        }
    }
    #[cfg(not(unix))]
    let _ = path;
}

/// `path` with `suffix` appended to its file name.
pub fn sibling(path: &Path, suffix: &str) -> PathBuf {
    let mut name = path.file_name().map(|n| n.to_os_string()).unwrap_or_default();
    name.push(suffix);
    path.with_file_name(name)
}

/// Copies a file the editor may still have open.
pub fn copy_shared(source: &Path, destination: &Path) -> Result<()> {
    let mut input = open_shared(source)?;
    let mut output = OpenOptions::new().write(true).create_new(true).open(destination)?;
    std::io::copy(&mut input, &mut output)?;
    output.sync_all()?;
    Ok(())
}

pub fn try_remove(path: &Path) {
    let _ = fs::remove_file(path);
}

/// Case-insensitive path equality on Windows and macOS, exact elsewhere.
pub fn same_path(a: &Path, b: &Path) -> bool {
    if cfg!(any(windows, target_os = "macos")) {
        a.to_string_lossy().to_lowercase() == b.to_string_lossy().to_lowercase()
    } else {
        a == b
    }
}

/// Absolute, lexically normalised path (no filesystem access, symlinks untouched), like
/// .NET's `Path.GetFullPath`.
pub fn full_path(path: &Path) -> PathBuf {
    let absolute = if path.is_absolute() {
        path.to_path_buf()
    } else {
        std::env::current_dir().unwrap_or_default().join(path)
    };
    let mut result = PathBuf::new();
    for component in absolute.components() {
        match component {
            std::path::Component::CurDir => {}
            std::path::Component::ParentDir => {
                result.pop();
            }
            other => result.push(other.as_os_str()),
        }
    }
    result
}

/// Clears read-only attributes (such as Git `.pack`/`.idx` and loose-object files on Windows) and
/// removes a directory tree, retrying briefly if a child `git` process is still releasing handles.
pub fn remove_dir_force(path: &Path) -> std::io::Result<()> {
    clear_readonly_recursive(path);
    let mut last_err = None;
    for attempt in 0..10 {
        match fs::remove_dir_all(path) {
            Ok(()) => return Ok(()),
            Err(err) if err.kind() == std::io::ErrorKind::NotFound => return Ok(()),
            Err(err) => {
                last_err = Some(err);
                if attempt < 9 {
                    clear_readonly_recursive(path);
                    std::thread::sleep(std::time::Duration::from_millis(25));
                }
            }
        }
    }
    Err(last_err.unwrap_or_else(|| std::io::Error::other("remove_dir_force failed")))
}

fn clear_readonly_recursive(path: &Path) {
    let Ok(meta) = fs::symlink_metadata(path) else { return };
    if meta.file_type().is_symlink() {
        return;
    }
    let mut perms = meta.permissions();
    #[allow(clippy::permissions_set_readonly_false)]
    if perms.readonly() {
        perms.set_readonly(false);
        let _ = fs::set_permissions(path, perms);
    }
    if meta.is_dir() {
        if let Ok(entries) = fs::read_dir(path) {
            for entry in entries.flatten() {
                clear_readonly_recursive(&entry.path());
            }
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn lock_is_exclusive() {
        let path = std::env::temp_dir().join(format!("wg-lock-{}", crate::random_hex(4)));
        let first = try_lock(&path).unwrap();
        assert!(first.is_some());
        assert!(try_lock(&path).unwrap().is_none());
        drop(first);
        assert!(try_lock(&path).unwrap().is_some());
        let _ = fs::remove_file(&path);
    }

    #[test]
    fn lock_within_waits_for_a_release() {
        let path = std::env::temp_dir().join(format!("wg-lock-wait-{}", crate::random_hex(4)));
        let held = try_lock(&path).unwrap().unwrap();
        let started = std::time::Instant::now();
        assert!(lock_within(&path, std::time::Duration::from_millis(60)).unwrap().is_none());
        assert!(started.elapsed() >= std::time::Duration::from_millis(60));
        let releaser = std::thread::spawn(move || {
            std::thread::sleep(std::time::Duration::from_millis(80));
            drop(held);
        });
        assert!(lock_within(&path, std::time::Duration::from_secs(2)).unwrap().is_some());
        releaser.join().unwrap();
        let _ = fs::remove_file(&path);
    }

    #[test]
    fn replace_keeps_backup() {
        let folder = std::env::temp_dir().join(format!("wg-replace-{}", crate::random_hex(4)));
        fs::create_dir_all(&folder).unwrap();
        let target = folder.join("doc.docx");
        let source = folder.join("new.tmp");
        let backup = folder.join("doc.bak");
        fs::write(&target, b"old").unwrap();
        fs::write(&source, b"new").unwrap();
        replace_with_backup(&source, &target, &backup).unwrap();
        assert_eq!(fs::read(&target).unwrap(), b"new");
        assert_eq!(fs::read(&backup).unwrap(), b"old");
        assert!(!source.exists());
        let _ = fs::remove_dir_all(&folder);
    }

    #[cfg(windows)]
    #[test]
    fn replace_with_backup_waits_for_transient_windows_handle_release() {
        use std::os::windows::fs::OpenOptionsExt;
        let folder = std::env::temp_dir().join(format!("wg-replace-retry-{}", crate::random_hex(4)));
        fs::create_dir_all(&folder).unwrap();
        let target = folder.join("large.docx");
        let source = folder.join("new.tmp");
        let backup = folder.join("large.bak");
        fs::write(&target, b"old-large-docx").unwrap();
        fs::write(&source, b"new-large-docx").unwrap();

        // Hold target without FILE_SHARE_DELETE (share_mode = FILE_SHARE_READ = 1) for 70 ms,
        // reproducing Word/Defender releasing a large file mapping right after Document.Close().
        let held = OpenOptions::new().read(true).share_mode(1).open(&target).unwrap();
        let releaser = std::thread::spawn(move || {
            std::thread::sleep(std::time::Duration::from_millis(70));
            drop(held);
        });

        replace_with_backup(&source, &target, &backup).unwrap();
        releaser.join().unwrap();
        assert_eq!(fs::read(&target).unwrap(), b"new-large-docx");
        assert_eq!(fs::read(&backup).unwrap(), b"old-large-docx");
        let _ = fs::remove_dir_all(&folder);
    }

    #[test]
    fn replace_with_backup_copy_fallback_syncs_with_write_handle() {
        let folder = std::env::temp_dir().join(format!("wg-replace-fb-{}", crate::random_hex(4)));
        fs::create_dir_all(&folder).unwrap();
        let target = folder.join("doc.docx");
        let source = folder.join("new.tmp");
        let backup = folder.join("doc.tmp.bak");
        fs::write(&target, b"old-copy").unwrap();
        fs::write(&source, b"new-copy").unwrap();

        replace_with_backup_inner(&source, &target, &backup, false).unwrap();
        assert_eq!(fs::read(&target).unwrap(), b"new-copy");
        assert_eq!(fs::read(&backup).unwrap(), b"old-copy");
        assert!(!source.exists());
        let _ = fs::remove_dir_all(&folder);
    }

    #[test]
    fn replace_with_backup_copy_fallback_removes_backup_on_failure() {
        let folder = std::env::temp_dir().join(format!("wg-replace-fail-{}", crate::random_hex(4)));
        fs::create_dir_all(&folder).unwrap();
        let target = folder.join("doc.docx");
        let missing_source = folder.join("missing.tmp");
        let backup = folder.join("doc.tmp.bak");
        fs::write(&target, b"keep-old").unwrap();

        let err = replace_with_backup_inner(&missing_source, &target, &backup, false).unwrap_err();
        assert_eq!(err.kind(), std::io::ErrorKind::NotFound);
        assert!(!backup.exists());
        assert_eq!(fs::read(&target).unwrap(), b"keep-old");

        #[cfg(windows)]
        {
            let source = folder.join("new.tmp");
            fs::write(&source, b"new-data").unwrap();
            let mut perms = fs::metadata(&target).unwrap().permissions();
            perms.set_readonly(true);
            fs::set_permissions(&target, perms).unwrap();

            // `fs::copy` propagates read-only onto `backup`; `sync_backup_file` must handle it
            // cleanly, and failing rename must remove `backup` and avoid `PermissionDenied`.
            let err = replace_with_backup_inner(&source, &target, &backup, false).unwrap_err();
            assert_eq!(err.kind(), std::io::ErrorKind::Other);
            let msg = err.to_string().to_ascii_lowercase();
            assert!(!msg.contains("access is denied"), "unexpected message: {msg}");
            assert!(!backup.exists(), "orphan backup should be removed on failure");
            assert_eq!(fs::read(&target).unwrap(), b"keep-old");
            clear_readonly_if_set(&target);
        }

        let _ = fs::remove_dir_all(&folder);
    }

    #[test]
    fn sync_backup_file_handles_readonly_copy() {
        let folder = std::env::temp_dir().join(format!("wg-sync-ro-{}", crate::random_hex(4)));
        fs::create_dir_all(&folder).unwrap();
        let backup = folder.join("copy.tmp.bak");
        fs::write(&backup, b"payload").unwrap();
        let mut perms = fs::metadata(&backup).unwrap().permissions();
        perms.set_readonly(true);
        fs::set_permissions(&backup, perms).unwrap();

        sync_backup_file(&backup).unwrap();
        assert_eq!(fs::read(&backup).unwrap(), b"payload");
        let _ = fs::remove_dir_all(&folder);
    }

    #[test]
    fn full_path_normalises() {
        let base = if cfg!(windows) { PathBuf::from(r"C:\a\b") } else { PathBuf::from("/a/b") };
        assert_eq!(full_path(&base.join("..").join(".").join("c")), base.parent().unwrap().join("c"));
    }
}
