//! Minimal ZIP reader (central directory, ZIP64 aware) shared by the DOCX diff and the MinGit
//! installer. Uses only `flate2`, already in the workspace.

use std::io::{Read, Seek, SeekFrom};

pub(crate) struct ZipCentralEntry {
    pub name: String,
    pub method: u16,
    pub crc: u32,
    pub compressed_size: u64,
    pub uncompressed_size: u64,
    pub local_header_offset: u64,
}

pub(crate) fn read_central_directory<R: Read + Seek>(stream: &mut R) -> std::io::Result<Vec<ZipCentralEntry>> {
    let bad = || std::io::Error::new(std::io::ErrorKind::InvalidData, "not a zip archive");
    let length = stream.seek(SeekFrom::End(0))?;
    if length < 22 {
        return Err(bad());
    }
    let tail_length = (65_557u64).min(length) as usize;
    let mut tail = vec![0u8; tail_length];
    stream.seek(SeekFrom::Start(length - tail_length as u64))?;
    stream.read_exact(&mut tail)?;
    let eocd = (0..=tail_length - 22)
        .rev()
        .find(|&at| tail[at..at + 4] == [0x50, 0x4b, 0x05, 0x06])
        .ok_or_else(bad)?;

    let le16 = |b: &[u8], at: usize| u16::from_le_bytes([b[at], b[at + 1]]);
    let le32 = |b: &[u8], at: usize| u32::from_le_bytes([b[at], b[at + 1], b[at + 2], b[at + 3]]);
    let le64 = |b: &[u8], at: usize| u64::from_le_bytes(b[at..at + 8].try_into().unwrap());

    let mut count = le16(&tail, eocd + 10) as u64;
    let mut directory_size = le32(&tail, eocd + 12) as u64;
    let mut directory = le32(&tail, eocd + 16) as u64;
    if count == 0xFFFF || directory == 0xFFFF_FFFF || directory_size == 0xFFFF_FFFF {
        if eocd < 20 || tail[eocd - 20..eocd - 16] != [0x50, 0x4b, 0x06, 0x07] {
            return Err(bad());
        }
        let record = le64(&tail, eocd - 12);
        let mut zip64 = [0u8; 56];
        stream.seek(SeekFrom::Start(record))?;
        stream.read_exact(&mut zip64)?;
        if zip64[..4] != [0x50, 0x4b, 0x06, 0x06] {
            return Err(bad());
        }
        count = le64(&zip64, 32);
        directory_size = le64(&zip64, 40);
        directory = le64(&zip64, 48);
    }
    if directory_size > 64 * 1024 * 1024 || directory.saturating_add(directory_size) > length {
        return Err(bad());
    }
    let mut records = vec![0u8; directory_size as usize];
    stream.seek(SeekFrom::Start(directory))?;
    stream.read_exact(&mut records)?;

    let mut entries = Vec::with_capacity(count.min(4096) as usize);
    let mut cursor = 0usize;
    for _ in 0..count {
        if cursor + 46 > records.len() || records[cursor..cursor + 4] != [0x50, 0x4b, 0x01, 0x02] {
            return Err(bad());
        }
        let method = le16(&records, cursor + 10);
        let crc = le32(&records, cursor + 16);
        let mut compressed_size = le32(&records, cursor + 20) as u64;
        let mut uncompressed_size = le32(&records, cursor + 24) as u64;
        let name_length = le16(&records, cursor + 28) as usize;
        let extra_length = le16(&records, cursor + 30) as usize;
        let comment_length = le16(&records, cursor + 32) as usize;
        let mut local_header_offset = le32(&records, cursor + 42) as u64;

        let name_start = cursor + 46;
        let extra_start = name_start + name_length;
        let next_cursor = extra_start + extra_length + comment_length;
        if next_cursor > records.len() {
            return Err(bad());
        }
        let name = String::from_utf8_lossy(&records[name_start..extra_start]).into_owned();
        if compressed_size == 0xFFFF_FFFF || uncompressed_size == 0xFFFF_FFFF || local_header_offset == 0xFFFF_FFFF {
            parse_zip64_extra(
                &records[extra_start..extra_start + extra_length],
                &mut uncompressed_size,
                &mut compressed_size,
                &mut local_header_offset,
            );
        }
        entries.push(ZipCentralEntry { name, method, crc, compressed_size, uncompressed_size, local_header_offset });
        cursor = next_cursor;
    }
    Ok(entries)
}

fn parse_zip64_extra(extra: &[u8], uncompressed: &mut u64, compressed: &mut u64, offset: &mut u64) {
    let mut pos = 0usize;
    while pos + 4 <= extra.len() {
        let id = u16::from_le_bytes([extra[pos], extra[pos + 1]]);
        let len = u16::from_le_bytes([extra[pos + 2], extra[pos + 3]]) as usize;
        pos += 4;
        if pos + len > extra.len() {
            break;
        }
        if id == 0x0001 {
            let mut inner = pos;
            let end = pos + len;
            let mut take_u64 = || -> Option<u64> {
                if inner + 8 <= end {
                    let v = u64::from_le_bytes(extra[inner..inner + 8].try_into().unwrap());
                    inner += 8;
                    Some(v)
                } else {
                    None
                }
            };
            if *uncompressed == 0xFFFF_FFFF {
                if let Some(v) = take_u64() {
                    *uncompressed = v;
                }
            }
            if *compressed == 0xFFFF_FFFF {
                if let Some(v) = take_u64() {
                    *compressed = v;
                }
            }
            if *offset == 0xFFFF_FFFF {
                if let Some(v) = take_u64() {
                    *offset = v;
                }
            }
            break;
        }
        pos += len;
    }
}

/// Positions `stream` at the first byte of the entry's (possibly compressed) data.
pub(crate) fn seek_to_data<R: Read + Seek>(stream: &mut R, entry: &ZipCentralEntry) -> std::io::Result<()> {
    stream.seek(SeekFrom::Start(entry.local_header_offset))?;
    let mut local = [0u8; 30];
    stream.read_exact(&mut local)?;
    if local[..4] != [0x50, 0x4b, 0x03, 0x04] {
        return Err(std::io::Error::new(std::io::ErrorKind::InvalidData, "bad local header"));
    }
    let name_len = u16::from_le_bytes([local[26], local[27]]) as u64;
    let extra_len = u16::from_le_bytes([local[28], local[29]]) as u64;
    stream.seek(SeekFrom::Start(entry.local_header_offset + 30 + name_len + extra_len))?;
    Ok(())
}
