//! Structural checks for native, unencrypted OpenDocument Text packages.
//! Commit the original ZIP bytes through the same chunk storage as DOCX.
use crate::{diff, zipread, Error, Result};
use std::fs::File;
use std::path::Path;

pub fn is_odt(path: &Path) -> bool {
    path.extension().is_some_and(|ext| ext.eq_ignore_ascii_case("odt"))
}

pub fn validate_file(path: &Path) -> Result<()> {
    const MIME: &[u8] = b"application/vnd.oasis.opendocument.text";
    const MAX_MANIFEST: usize = 4 * 1024 * 1024;
    let invalid = || Error::data(t!("odt.invalid"));
    let mut file = File::open(path)?;
    let entries = zipread::read_central_directory(&mut file).map_err(|_| invalid())?;
    let unique = |name: &str| {
        let mut found = entries.iter().filter(|e| e.name == name);
        let first = found.next().ok_or_else(invalid)?;
        if found.next().is_some() {
            return Err(invalid());
        }
        Ok(first)
    };
    let mime = unique("mimetype")?;
    let manifest = unique("META-INF/manifest.xml")?;
    if unique("content.xml")?.uncompressed_size == 0
        || mime.method != 0 || mime.compressed_size != MIME.len() as u64
        || diff::read_zip_member(&mut file, mime, MIME.len())? != MIME
        || manifest.compressed_size > MAX_MANIFEST as u64
    {
        return Err(invalid());
    }
    let xml = diff::read_zip_member(&mut file, manifest, MAX_MANIFEST)?;
    let xml = std::str::from_utf8(&xml).map_err(|_| invalid())?;
    if !xml.contains("content.xml") || xml.contains("encryption-data") {
        return Err(invalid());
    }
    Ok(())
}
