//! Local bindings. No identity data is written to the DOCX or pushed to a remote.
use crate::{diff, fsutil, paths, zipread, Error, Repo, Result};
use serde::{Deserialize, Serialize};
use std::fs;
use std::path::{Path, PathBuf};

#[derive(Clone, Serialize, Deserialize)]
#[serde(rename_all = "camelCase")]
pub struct Binding {
    pub id: String,
    pub original: PathBuf,
    pub path: PathBuf,
    pub checksum: String,
    pub seen: u64,
    stamp: Identity,
    created_in_editor: Option<String>,
}

#[derive(Clone, Serialize, Deserialize, PartialEq)]
struct Identity {
    created: Option<u64>,
    file: Option<String>,
}

fn identity(path: &Path) -> Result<Identity> {
    let handle = fsutil::open_shared(path)?;
    let meta = handle.metadata()?;
    let created = meta.created().ok().and_then(|v| v.duration_since(std::time::UNIX_EPOCH).ok()).map(|d| d.as_nanos() as u64);
    #[cfg(unix)]
    let file = {
        use std::os::unix::fs::MetadataExt;
        Some(format!("{}:{}", meta.dev(), meta.ino()))
    };
    #[cfg(windows)]
    let file = {
        use std::os::windows::io::AsRawHandle;
        use windows_sys::Win32::Storage::FileSystem::{GetFileInformationByHandle, BY_HANDLE_FILE_INFORMATION};
        let mut info = BY_HANDLE_FILE_INFORMATION::default();
        // SAFETY: the shared file remains open and info is writable for this call.
        let ok = unsafe { GetFileInformationByHandle(handle.as_raw_handle(), &mut info) };
        (ok != 0).then(|| format!("{}:{}:{}", info.dwVolumeSerialNumber, info.nFileIndexHigh, info.nFileIndexLow))
    };
    Ok(Identity { created, file })
}

const CORE_XML_LIMIT: usize = 65_536;
const SETTINGS_XML_LIMIT: usize = 262_144;

fn parse_editor_created(core_xml: &[u8], settings_xml: Option<&[u8]>) -> Option<String> {
    let xml = std::str::from_utf8(core_xml).ok()?;
    let date = xml.split_once("<dcterms:created")?.1.split_once('>')?.1.split_once('<')?.0.trim();
    if !(10..=64).contains(&date.len()) {
        return None;
    }
    // Some editors round creation dates to a minute. Distinguish documents made
    // within that minute using Word's root revision id when it is available.
    let root = settings_xml.and_then(|bytes| {
        let tag = std::str::from_utf8(bytes).ok()?.split_once("<w:rsidRoot")?.1.split_once('>')?.0;
        let id = tag.split_once("w:val=\"")?.1.split_once('"')?.0;
        (id.len() == 8 && id.bytes().all(|c| c.is_ascii_hexdigit())).then(|| id.to_owned())
    });
    Some(format!("{date}/{}", root.unwrap_or_default()))
}

// Word may replace its working file on save. The Office creation property usually
// survives such replacements. Treat missing / unsupported properties as unknown.
fn editor_created(path: &Path) -> Option<String> {
    let mut file = fsutil::open_shared(path).ok()?;
    let entries = zipread::read_central_directory(&mut file).ok()?;
    if crate::odt::is_odt(path) {
        let meta = entries.iter().find(|e| e.name == "meta.xml" && e.compressed_size <= CORE_XML_LIMIT as u64)?;
        let bytes = diff::read_zip_member(&mut file, meta, CORE_XML_LIMIT).ok()?;
        let xml = std::str::from_utf8(&bytes).ok()?;
        let date = xml.split_once("<meta:creation-date>")?.1.split_once('<')?.0.trim();
        return ((19..=64).contains(&date.len()) && date.contains('T')).then(|| format!("odt/{date}"));
    }
    let entry = entries.iter().find(|e| e.name.eq_ignore_ascii_case("docProps/core.xml") && e.compressed_size <= CORE_XML_LIMIT as u64)?;
    let core = diff::read_zip_member(&mut file, entry, CORE_XML_LIMIT).ok()?;
    let settings = entries
        .iter()
        .find(|e| e.name.eq_ignore_ascii_case("word/settings.xml") && e.compressed_size <= SETTINGS_XML_LIMIT as u64)
        .and_then(|entry| diff::read_zip_member(&mut file, entry, SETTINGS_XML_LIMIT).ok());
    parse_editor_created(&core, settings.as_deref())
}

fn snapshot_editor_created(repo: &Repo, revision: &str) -> Option<String> {
    let parts = repo
        .read_snapshot_members(revision, &[("docProps/core.xml", CORE_XML_LIMIT), ("word/settings.xml", SETTINGS_XML_LIMIT)])
        .ok()?;
    let core = parts.first()?.as_deref()?;
    let settings = parts.get(1).and_then(|part| part.as_deref());
    parse_editor_created(core, settings)
}

fn location(repo: &Repo) -> PathBuf {
    match repo.file() {
        Some(f) => repo.path().join(format!("wordgit-document-{}.json", f.id)),
        None => repo.path().join("wordgit-document.json"),
    }
}

pub fn load(repo: &Repo) -> Result<Option<Binding>> {
    match fs::read(location(repo)) {
        Ok(bytes) => serde_json::from_slice(&bytes).map(Some).map_err(|e| Error::data(e.to_string())),
        Err(e) if e.kind() == std::io::ErrorKind::NotFound => Ok(None),
        Err(e) => Err(e.into()),
    }
}

// Multiple editor panes can refresh the same document immediately after a restore.
// Serialize the read/modify/write of its sidecar, including write_durable's temporary
// sibling. This is separate from the operation lock, which a caller may already hold.
fn lock_binding(repo: &Repo) -> Result<fsutil::FileLock> {
    fsutil::lock_within(&location(repo).with_extension("lock"), std::time::Duration::from_secs(2))?
        .ok_or_else(|| Error::invalid(t!("history.busy")))
}

pub fn bind(repo: &Repo, document: &Path) -> Result<()> {
    let stamp = identity(document)?;
    let before = fsutil::stamp(document)?;
    let checksum = fsutil::file_checksum(document)?;
    let created_in_editor = editor_created(document);
    let _lock = lock_binding(repo)?;
    let previous = load(repo)?;
    let record = Binding {
        id: previous.as_ref().map(|b| b.id.clone()).unwrap_or_else(|| crate::random_hex(16)),
        original: previous.map(|b| b.original).unwrap_or_else(|| document.to_owned()),
        path: document.to_owned(),
        checksum,
        seen: paths::now_seconds(),
        created_in_editor,
        stamp,
    };
    if record.stamp != identity(document)? || before != fsutil::stamp(document)? {
        return Err(Error::invalid(t!("ops.historyChanged")));
    }
    save(repo, &record)
}

/// Record the known path of a pre-upgrade history without claiming that the
/// replacement on disk belongs to it. This remains safe if the archive move fails.
pub fn remember_legacy(repo: &Repo, document: &Path) -> Result<()> {
    let _lock = lock_binding(repo)?;
    if load(repo)?.is_none() {
        let Some(head) = repo.head()? else { return Ok(()) };
        save(
            repo,
            &Binding {
                id: crate::random_hex(16),
                original: document.to_owned(),
                path: document.to_owned(),
                checksum: repo.snapshot_checksum(&head)?,
                seen: paths::now_seconds(),
                stamp: Identity { created: None, file: None },
                created_in_editor: None,
            },
        )?;
    }
    Ok(())
}

fn save(repo: &Repo, record: &Binding) -> Result<()> {
    fsutil::write_durable(&location(repo), &serde_json::to_vec_pretty(record).map_err(|e| Error::data(e.to_string()))?)
}

/// Skip large-file hashing on normal status polls. Never accept different content
/// solely because it happens to occupy a known path after a file replacement.
pub fn conflict(repo: &Repo, document: &Path) -> Result<bool> {
    conflict_at(repo, document, document)
}

// After a rename the bytes and file identity live at the new path, while the
// repository's binding still records the old path.
pub(crate) fn conflict_at(repo: &Repo, document: &Path, bound_path: &Path) -> Result<bool> {
    if !repo.exists() {
        return Ok(false);
    }
    let old = load(repo)?;
    if let Some(b) = &old {
        if (b.stamp.created.is_some() || b.stamp.file.is_some()) && b.stamp == identity(document)? && fsutil::same_path(&b.path, bound_path) {
            return Ok(false);
        }
        if b.created_in_editor.is_some() && b.created_in_editor == editor_created(document) {
            return Ok(false);
        }
    }
    let Some(head) = repo.head()? else { return Ok(false) };
    let hash = fsutil::file_checksum(document)?;
    if old.as_ref().is_some_and(|b| b.checksum == hash) || repo.snapshot_checksum(&head)? == hash {
        return Ok(false);
    }
    // Pre-upgrade repositories lack wordgit-document.json. If the working file has normal
    // uncommitted edits, compare its Office creation identity against HEAD's stored snapshot so
    // existing users upgrade cleanly while genuinely replaced documents are still intercepted.
    if old.is_none() {
        if let Some(current_created) = editor_created(document) {
            if snapshot_editor_created(repo, &head).as_deref() == Some(current_created.as_str()) {
                return Ok(false);
            }
        }
    }
    Ok(true)
}

pub fn check(repo: &Repo, document: &Path) -> Result<()> {
    if !repo.exists() {
        return Ok(());
    }
    if conflict(repo, document)? {
        return Err(Error::invalid(t!("binding.conflict")));
    }
    if let Some(old) = load(repo)? {
        if old.stamp == identity(document)? && old.path == document {
            if paths::now_seconds().saturating_sub(old.seen) >= 86400 {
                let _lock = lock_binding(repo)?;
                if let Some(mut current) = load(repo)? {
                    current.seen = paths::now_seconds();
                    save(repo, &current)?;
                }
            }
            return Ok(());
        }
    } else if repo.head()?.is_none() {
        return Ok(());
    }
    bind(repo, document)
}
