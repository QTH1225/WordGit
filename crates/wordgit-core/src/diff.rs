//! Lightweight semantic diff and local change summary for Word `.docx` (ZIP/OOXML) and
//! Word Flat OPC XML (`WordOpenXML`) snapshots.
//!
//! Uses only the crates already in the workspace (`flate2`, `serde`) so builds stay `--locked`.

use crate::zipread::{read_central_directory, seek_to_data, ZipCentralEntry};
use crate::{docx, Error, Result};
use flate2::read::DeflateDecoder;
use serde::Serialize;
use std::collections::{BTreeMap, BTreeSet, HashMap, HashSet};
use std::fs::File;
use std::hash::{DefaultHasher, Hash, Hasher};
use std::io::{Cursor, Read, Seek, SeekFrom};
use std::path::Path;

const MAX_DOCUMENT_XML_BYTES: usize = 64 * 1024 * 1024;
const MAX_AUX_XML_BYTES: usize = 16 * 1024 * 1024;
const MAX_FLAT_OPC_BYTES: u64 = 512 * 1024 * 1024;
const MAX_DIFF_TEXT_CHARS: usize = 4800;
const MAX_PARAGRAPH_SNIPPET_CHARS: usize = 240;
const MAX_UI_DIFF_BLOCKS: usize = 240;
const MAX_BLOCK_PARAGRAPH_CHARS: usize = 1200;
const MAX_SECTIONS_REPORTED: usize = 6;
const MAX_SECTION_STATS: usize = 12;
const MAX_COMMENTS_REPORTED: usize = 20;
const MAX_COMMENT_SNIPPET_CHARS: usize = 80;
const MAX_NON_BODY_ITEMS: usize = 20;
const MAX_CHART_VALUES_SHOWN: usize = 20;
/// Label for paragraphs that come before the document's first heading.
fn leading_section() -> String {
    t!("diff.leadingSection")
}

#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Paragraph {
    pub heading: bool,
    pub level: u8,
    pub text: String,
    /// Direct formatting as `(key, values)`, keys in [`FORMAT_KEYS`] order and only when set. Text
    /// runs that differ list every value they use. Volatile markup such as `w14:paraId`, `w:rsid*`,
    /// `w:lang` and `w:rFonts/@w:hint` is never part of it.
    pub format: Vec<(&'static str, String)>,
}

/// Formatting compared between two versions of a paragraph: the first [`RUN_FORMATS`] entries come
/// from the text runs (`w:rPr`), the rest from the paragraph properties (`w:pPr`).
const FORMAT_KEYS: [&str; 13] = [
    "bold", "italic", "underline", "strike", "size", "color", "font", "highlight", "vertAlign", "style", "align", "spacing", "indent",
];
const RUN_FORMATS: usize = 9;
const FORMAT_STYLE: usize = 9;

fn format_label(key: &str) -> String {
    match key {
        "bold" => t!("diff.formatBold"),
        "italic" => t!("diff.formatItalic"),
        "underline" => t!("diff.formatUnderline"),
        "strike" => t!("diff.formatStrike"),
        "size" => t!("diff.formatSize"),
        "color" => t!("diff.formatColor"),
        "font" => t!("diff.formatFont"),
        "highlight" => t!("diff.formatHighlight"),
        "vertAlign" => t!("diff.formatVertAlign"),
        "style" => t!("diff.formatStyle"),
        "align" => t!("diff.formatAlign"),
        "spacing" => t!("diff.formatSpacing"),
        _ => t!("diff.formatIndent"),
    }
}

/// Keys of [`FORMAT_KEYS`] whose values differ between two versions of the same paragraph.
fn changed_formats(old: &Paragraph, new: &Paragraph) -> Vec<&'static str> {
    if old.format == new.format {
        return Vec::new();
    }
    let value = |p: &Paragraph, key: &str| p.format.iter().find(|(k, _)| *k == key).map(|(_, v)| v.clone());
    FORMAT_KEYS.into_iter().filter(|key| value(old, key) != value(new, key)).collect()
}

/// One review comment: who wrote it, its plain text and whether it was marked done.
#[derive(Clone, Debug, PartialEq, Eq)]
pub struct Comment {
    pub author: String,
    pub text: String,
    pub resolved: bool,
}

#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct SectionLayout {
    pub orient: String,
    pub cols: u32,
}

#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct ChartInfo {
    pub title: String,
    pub series: Vec<String>,
}

#[derive(Clone, Debug, Default, PartialEq, Eq)]
pub struct StructuralInfo {
    pub page_breaks: usize,
    pub sections: Vec<SectionLayout>,
    /// Bookmark names excluding Word's cursor marker `_GoBack`.
    pub bookmarks: BTreeSet<String>,
    pub hyperlink_anchors: Vec<String>,
    /// Normalized `REF`, `PAGEREF` and `HYPERLINK` field instructions.
    pub field_instructions: Vec<String>,
}

#[derive(Clone, Debug, Default, PartialEq)]
pub struct TableObject {
    pub index: usize,
    pub rows: usize,
    pub cols: usize,
    pub preview: String,
    pub section: Option<String>,
    pub position: Option<f64>,
    pub anchor: Option<String>,
    pub page: Option<usize>,
    pub fingerprint: u64,
    in_textbox: bool,
    para_idx: usize,
}

#[derive(Clone, Debug, Default, PartialEq)]
pub struct MediaObject {
    pub index: usize,
    pub part: String,
    pub name: String,
    pub section: Option<String>,
    pub position: Option<f64>,
    pub anchor: Option<String>,
    pub page: Option<usize>,
    para_idx: usize,
    /// Image-only paragraphs borrow a nearby text index for navigation, not for matching.
    in_text_paragraph: bool,
}

#[derive(Clone, Debug, Default)]
pub struct DocContent {
    pub paragraphs: Vec<Paragraph>,
    pub tables: usize,
    pub comments: Vec<Comment>,
    pub equations: usize,
    /// Map from lowercase media path (e.g. `word/media/image1.png`) to content fingerprint.
    pub media: BTreeMap<String, u64>,
    /// Paragraphs outside tables without text, pictures, objects or equations (e.g. an Enter at the end).
    pub empty_paragraphs: usize,
    /// Header paragraph texts keyed by lowercase part name (e.g. `word/header1.xml`).
    pub headers: BTreeMap<String, Vec<String>>,
    /// Footer paragraph texts keyed by lowercase part name (e.g. `word/footer1.xml`).
    pub footers: BTreeMap<String, Vec<String>>,
    /// Footnote text keyed by `w:id`, excluding separator/continuationSeparator entries.
    pub footnotes: BTreeMap<String, String>,
    /// Endnote text keyed by `w:id`, excluding separator/continuationSeparator entries.
    pub endnotes: BTreeMap<String, String>,
    /// DrawingML chart title and series summaries keyed by lowercase part name.
    pub charts: BTreeMap<String, ChartInfo>,
    /// Embedded workbook/object fingerprints keyed by lowercase path under `word/embeddings/`.
    pub embeddings: BTreeMap<String, u64>,
    /// Mapping from lowercase `word/embeddings/*` path to its owning `word/charts/chart*.xml` part.
    pub chart_embeddings: BTreeMap<String, String>,
    /// Top-level body tables in document order (1-based `index`).
    pub table_objects: Vec<TableObject>,
    /// Body image occurrences in document order (1-based `index`, NOT deduplicated by `part`).
    pub image_objects: Vec<MediaObject>,
    /// Body chart occurrences in document order (1-based `index`).
    pub chart_objects: Vec<MediaObject>,
    /// Hyperlink relationship targets keyed by lowercase `.rels` part name, then `Id -> Target`.
    pub hyperlink_rels: BTreeMap<String, BTreeMap<String, String>>,
    pub structural: StructuralInfo,
    /// Fingerprint of every part that affects the document's content or look, with volatile markup
    /// (`w:rsid*`, `w14:paraId`, proofing marks, `_GoBack`) removed: equal fingerprints mean only
    /// document metadata (properties, save ids, edit time) changed.
    pub layout_fingerprint: u64,
}

#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
pub struct CommentChange {
    pub author: String,
    pub text: String,
}

/// Paragraph changes attributed to the heading they fall under.
#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
pub struct SectionChange {
    pub title: String,
    pub added: usize,
    pub removed: usize,
    pub modified: usize,
}

/// One inline text run inside a [`DiffBlock`]: unchanged (`"eq"`), deleted (`"del"`) or inserted (`"ins"`).
#[derive(Clone, Debug, PartialEq, Eq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct DiffSpan {
    pub op: &'static str,
    pub text: String,
}

/// One visual change entry for the rich diff summary viewer in Word and WPS.
#[derive(Clone, Debug, PartialEq, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct DiffBlock {
    /// `"modified"`, `"added"`, `"removed"`, `"formatted"`, `"commentAdded"`, `"commentResolved"`,
    /// `"commentRemoved"`, or `"note"`.
    pub kind: &'static str,
    /// What changed on a `formatted` block (e.g. `加粗、字号`); its spans hold the unchanged text.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub detail: Option<String>,
    #[serde(skip_serializing_if = "Option::is_none")]
    pub section: Option<String>,
    pub spans: Vec<DiffSpan>,
    /// Approximate relative paragraph position (`0.0..=1.0`) in the new document (or old for deletions).
    #[serde(skip_serializing_if = "Option::is_none")]
    pub position: Option<f64>,
    /// Surviving neighboring paragraph text in the new document for `removed` blocks.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub anchor: Option<String>,
    /// Author name for exact lookup on comment blocks.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub comment_author: Option<String>,
    /// Comment text (up to [`MAX_COMMENT_SNIPPET_CHARS`]) for exact lookup on comment blocks.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub comment_text: Option<String>,
    /// Jumpable document object category (`"table"`, `"image"`, or `"chart"`).
    #[serde(skip_serializing_if = "Option::is_none")]
    pub target_type: Option<&'static str>,
    /// 1-based object index within `target_type` in document body order.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub target_index: Option<usize>,
    /// 1-based estimated page number when explicit page/section breaks or `lastRenderedPageBreak` exist.
    #[serde(skip_serializing_if = "Option::is_none")]
    pub page: Option<usize>,
}

impl DiffBlock {
    fn single(kind: &'static str, section: Option<String>, op: &'static str, text: String) -> Self {
        Self {
            kind,
            detail: None,
            section,
            spans: vec![DiffSpan { op, text }],
            position: None,
            anchor: None,
            comment_author: None,
            comment_text: None,
            target_type: None,
            target_index: None,
            page: None,
        }
    }

    fn single_at(kind: &'static str, section: Option<String>, op: &'static str, text: String, position: Option<f64>, anchor: Option<String>) -> Self {
        Self {
            kind,
            detail: None,
            section,
            spans: vec![DiffSpan { op, text }],
            position,
            anchor,
            comment_author: None,
            comment_text: None,
            target_type: None,
            target_index: None,
            page: None,
        }
    }

    #[allow(clippy::too_many_arguments)]
    fn single_target(
        kind: &'static str,
        section: Option<String>,
        op: &'static str,
        text: String,
        position: Option<f64>,
        anchor: Option<String>,
        target_type: Option<&'static str>,
        target_index: Option<usize>,
        page: Option<usize>,
    ) -> Self {
        Self {
            kind,
            detail: None,
            section,
            spans: vec![DiffSpan { op, text }],
            position,
            anchor,
            comment_author: None,
            comment_text: None,
            target_type,
            target_index,
            page,
        }
    }

    fn comment(kind: &'static str, section: Option<String>, op: &'static str, display: String, author: String, text: String) -> Self {
        Self {
            kind,
            detail: None,
            section,
            spans: vec![DiffSpan { op, text: display }],
            position: None,
            anchor: None,
            comment_author: Some(author),
            comment_text: Some(text),
            target_type: None,
            target_index: None,
            page: None,
        }
    }

    fn note(text: String) -> Self {
        Self::single("note", None, "eq", text)
    }
}

#[derive(Clone, Debug, Serialize)]
#[serde(rename_all = "camelCase")]
pub struct DiffSummary {
    pub has_head: bool,
    pub unchanged: bool,
    /// Text, pictures, tables and comments are the same, but the look of the document changed.
    pub format_only: bool,
    /// The file differs only in metadata (properties, save ids, edit time): nothing a reader sees.
    pub metadata_only: bool,
    /// Blank paragraphs added (positive) or removed (negative) outside tables.
    pub empty_paragraphs_delta: i64,
    /// Paragraphs whose text is unchanged but whose formatting differs.
    pub formatting_changes: usize,
    /// What changed on those paragraphs, e.g. `加粗`, `字号`.
    pub format_labels: Vec<String>,
    pub added_paragraphs: usize,
    pub removed_paragraphs: usize,
    pub modified_paragraphs: usize,
    pub media_added: usize,
    pub media_removed: usize,
    pub media_modified: usize,
    pub tables_delta: i64,
    pub comments_delta: i64,
    pub equations_delta: i64,
    pub changed_sections: Vec<String>,
    /// Per-heading paragraph counts, in document order (at most [`MAX_SECTION_STATS`]).
    pub sections: Vec<SectionChange>,
    pub comments_added: Vec<CommentChange>,
    pub comments_removed: Vec<CommentChange>,
    pub comments_resolved: Vec<CommentChange>,
    /// Rich inline-diff blocks for colorized viewing and live search (at most [`MAX_UI_DIFF_BLOCKS`]).
    pub blocks: Vec<DiffBlock>,
    pub omitted_blocks: usize,
    pub diff_text: String,
    pub suggested_subject: String,
    pub suggested_body: String,
    #[serde(skip)]
    non_body_stats: String,
}

impl DiffSummary {
    /// Fast-path result when the working file checksum matches `HEAD`.
    pub fn unchanged_from_head() -> Self {
        let msg = t!("diff.unchanged");
        Self {
            has_head: true,
            unchanged: true,
            format_only: false,
            metadata_only: false,
            empty_paragraphs_delta: 0,
            formatting_changes: 0,
            format_labels: Vec::new(),
            added_paragraphs: 0,
            removed_paragraphs: 0,
            modified_paragraphs: 0,
            media_added: 0,
            media_removed: 0,
            media_modified: 0,
            tables_delta: 0,
            comments_delta: 0,
            equations_delta: 0,
            changed_sections: Vec::new(),
            sections: Vec::new(),
            comments_added: Vec::new(),
            comments_removed: Vec::new(),
            comments_resolved: Vec::new(),
            blocks: vec![DiffBlock::note(msg.clone())],
            omitted_blocks: 0,
            diff_text: msg,
            suggested_subject: String::new(),
            suggested_body: String::new(),
            non_body_stats: String::new(),
        }
    }

    /// Single-line at-a-glance summary of what changed (or what an initial commit contains),
    /// shown at the top of the commit dialog before the author types a commit message.
    pub fn glance_summary(&self) -> String {
        if self.unchanged {
            return t!("diff.unchanged");
        }
        if !self.has_head {
            let mut counts = Vec::new();
            if self.added_paragraphs > 0 {
                counts.push(t!("diff.countParagraphs", n = self.added_paragraphs));
            }
            if self.media_added > 0 {
                counts.push(t!("diff.countPictures", n = self.media_added));
            }
            if self.tables_delta > 0 {
                counts.push(t!("diff.countTables", n = self.tables_delta));
            }
            if self.equations_delta > 0 {
                counts.push(t!("diff.countEquations", n = self.equations_delta));
            }
            if self.comments_delta > 0 {
                counts.push(t!("diff.countComments", n = self.comments_delta));
            }
            if counts.is_empty() {
                return t!("diff.glanceInitialBlank");
            }
            let counts_str = counts.join(&t!("diff.listSeparator"));
            let sections = format_glance_sections(&self.changed_sections);
            if sections.is_empty() {
                return t!("diff.glanceInitial", counts = counts_str);
            }
            return t!("diff.glanceInitialSections", counts = counts_str, sections = sections);
        }
        if self.metadata_only {
            return t!("diff.glanceMetadataOnly");
        }
        if self.format_only && self.formatting_changes == 0 {
            return t!("diff.glanceFormatOnly");
        }
        let comments = CommentChanges {
            added: self.comments_added.clone(),
            removed: self.comments_removed.clone(),
            resolved: self.comments_resolved.clone(),
        };
        let stats = join_non_empty(
            [
                format_stats_line(
                    self.modified_paragraphs,
                    self.added_paragraphs,
                    self.removed_paragraphs,
                    self.media_added,
                    self.media_removed,
                    self.media_modified,
                    self.tables_delta,
                    self.equations_delta,
                    &comments,
                ),
                self.non_body_stats.clone(),
            ],
            &t!("diff.separator"),
        );
        let stats = with_layout_stats(stats, self.empty_paragraphs_delta, self.formatting_changes, &self.format_labels);
        let sections = format_glance_sections(&self.changed_sections);
        if stats.is_empty() {
            return if sections.is_empty() { t!("diff.glanceFormatOnly") } else { sections };
        }
        if sections.is_empty() {
            stats
        } else {
            t!("diff.glanceChangedSections", stats = stats, sections = sections)
        }
    }
}

fn format_glance_sections(sections: &[String]) -> String {
    let shown = match sections {
        [only] => t!("diff.oneSection", name = truncate_chars(only, 16)),
        [first, second, ..] => t!("diff.twoSections", first = truncate_chars(first, 16), second = truncate_chars(second, 16)),
        [] => return String::new(),
    };
    if sections.len() > 2 {
        format!("{shown}{}", t!("diff.moreSections", n = sections.len()))
    } else {
        shown
    }
}

/// Computes a semantic diff summary between an optional base document and a revised document.
pub fn diff_files(base: Option<&Path>, revised: &Path, bytes_identical: bool) -> Result<DiffSummary> {
    if bytes_identical && base.is_some() {
        return Ok(DiffSummary::unchanged_from_head());
    }
    let new_doc = extract_document(revised)?;
    let old_doc = match base {
        Some(path) => Some(extract_document(path)?),
        None => None,
    };
    Ok(summarize(old_doc.as_ref(), &new_doc, bytes_identical))
}

/// Extracts structured text and element statistics from a `.docx` ZIP or Flat OPC `.xml` file.
pub fn extract_document(path: &Path) -> Result<DocContent> {
    let mut file = File::open(path).map_err(|error| {
        if error.kind() == std::io::ErrorKind::NotFound {
            Error::invalid(t!("fsutil.notFound", path = path.display()))
        } else {
            Error::Io(error)
        }
    })?;
    let mut header = [0u8; 8];
    let read = read_prefix(&mut file, &mut header)?;
    if read == header.len() && docx::is_encrypted(&header) {
        return Err(Error::data(t!("diff.encrypted")));
    }
    file.seek(SeekFrom::Start(0))?;
    if read >= 4 && header[0] == 0x50 && header[1] == 0x4b {
        return extract_from_zip(&mut file);
    }
    if looks_like_xml(&header[..read]) {
        let len = file.metadata().map(|m| m.len()).unwrap_or(0);
        if len > MAX_FLAT_OPC_BYTES {
            return Err(Error::data(t!("diff.snapshotTooLarge")));
        }
        let mut text = String::new();
        file.read_to_string(&mut text)?;
        return extract_from_flat_opc(&text);
    }
    Err(Error::data(t!("diff.notDocxOrSnapshot")))
}

fn read_prefix<R: Read>(reader: &mut R, buffer: &mut [u8]) -> std::io::Result<usize> {
    let mut total = 0;
    while total < buffer.len() {
        let count = reader.read(&mut buffer[total..])?;
        if count == 0 {
            break;
        }
        total += count;
    }
    Ok(total)
}

fn looks_like_xml(prefix: &[u8]) -> bool {
    let slice = if prefix.starts_with(&[0xEF, 0xBB, 0xBF]) { &prefix[3..] } else { prefix };
    for &b in slice {
        if b.is_ascii_whitespace() {
            continue;
        }
        return b == b'<';
    }
    false
}

/// Extracts content from raw `.docx` bytes (handy in tests).
pub fn extract_from_bytes(bytes: &[u8]) -> Result<DocContent> {
    if bytes.len() >= 4 && bytes[0] == 0x50 && bytes[1] == 0x4b {
        extract_from_zip(&mut Cursor::new(bytes))
    } else if looks_like_xml(&bytes[..bytes.len().min(16)]) {
        let text = std::str::from_utf8(bytes).map_err(|_| Error::data(t!("diff.badSnapshotEncoding")))?;
        extract_from_flat_opc(text)
    } else {
        Err(Error::data(t!("docx.notDocx")))
    }
}

// ---- ZIP parts ---------------------------------------------------------------------------------

#[derive(Default)]
struct AuxParts {
    headers: BTreeMap<String, Vec<String>>,
    footers: BTreeMap<String, Vec<String>>,
    footnotes: BTreeMap<String, String>,
    endnotes: BTreeMap<String, String>,
    charts: BTreeMap<String, ChartInfo>,
    embeddings: BTreeMap<String, u64>,
    chart_embeddings: BTreeMap<String, String>,
    document_rels: BTreeMap<String, String>,
    hyperlink_rels: BTreeMap<String, BTreeMap<String, String>>,
}

impl AuxParts {
    fn collect_xml(&mut self, lower: &str, xml: &str) {
        if lower.starts_with("word/header") && lower.ends_with(".xml") {
            let lines = extract_part_paragraphs(xml);
            self.headers.insert(lower.to_string(), lines);
        } else if lower.starts_with("word/footer") && lower.ends_with(".xml") {
            let lines = extract_part_paragraphs(xml);
            self.footers.insert(lower.to_string(), lines);
        } else if lower == "word/footnotes.xml" {
            self.footnotes = parse_notes_xml(xml, "w:footnote");
        } else if lower == "word/endnotes.xml" {
            self.endnotes = parse_notes_xml(xml, "w:endnote");
        } else if lower.starts_with("word/charts/chart") && lower.ends_with(".xml") {
            self.charts.insert(lower.to_string(), parse_chart_xml(xml));
        } else if lower == "word/_rels/document.xml.rels" {
            self.document_rels = parse_part_rels(xml, "word");
            let rels = parse_hyperlink_rels(xml);
            if !rels.is_empty() {
                self.hyperlink_rels.insert(lower.to_string(), rels);
            }
        } else if lower.starts_with("word/charts/_rels/") && lower.ends_with(".rels") {
            if let Some(chart_part) = lower
                .strip_prefix("word/charts/_rels/")
                .and_then(|rest| rest.strip_suffix(".rels"))
                .map(|file| format!("word/charts/{file}"))
            {
                for target in parse_part_rels(xml, "word/charts").into_values() {
                    if target.starts_with("word/embeddings/") {
                        self.chart_embeddings.insert(target, chart_part.clone());
                    }
                }
            }
            let rels = parse_hyperlink_rels(xml);
            if !rels.is_empty() {
                self.hyperlink_rels.insert(lower.to_string(), rels);
            }
        } else if lower.starts_with("word/_rels/") && lower.ends_with(".rels") {
            let rels = parse_hyperlink_rels(xml);
            if !rels.is_empty() {
                self.hyperlink_rels.insert(lower.to_string(), rels);
            }
        }
    }
}

fn normalize_opc_target(base_dir: &str, target: &str) -> String {
    let cleaned = target.replace('\\', "/");
    let combined = if cleaned.starts_with('/') {
        cleaned.trim_start_matches('/').to_string()
    } else if base_dir.is_empty() {
        cleaned
    } else {
        format!("{base_dir}/{cleaned}")
    };
    let mut parts: Vec<&str> = Vec::new();
    for seg in combined.split('/') {
        match seg {
            "" | "." => {}
            ".." => {
                parts.pop();
            }
            other => parts.push(other),
        }
    }
    parts.join("/").to_ascii_lowercase()
}

fn parse_part_rels(xml: &str, base_dir: &str) -> BTreeMap<String, String> {
    let mut rels = BTreeMap::new();
    for (start, end) in element_tags(xml, "Relationship") {
        let tag = &xml[start..end];
        if attr_value(tag, "TargetMode").is_some_and(|m| m.eq_ignore_ascii_case("external")) {
            continue;
        }
        if let (Some(id), Some(target)) = (attr_value(tag, "Id"), attr_value(tag, "Target")) {
            let id = id.trim().to_string();
            let target = target.trim();
            if !id.is_empty() && !target.is_empty() {
                rels.insert(id, normalize_opc_target(base_dir, target));
            }
        }
    }
    rels
}

fn extract_from_zip<R: Read + Seek>(stream: &mut R) -> Result<DocContent> {
    let entries = read_central_directory(stream).map_err(|_| Error::data(t!("docx.notDocx")))?;
    let mut document_xml: Option<String> = None;
    let mut styles_xml: Option<String> = None;
    let mut comments_xml: Option<String> = None;
    let mut comments_extended_xml: Option<String> = None;
    let mut media = BTreeMap::new();
    let mut aux = AuxParts::default();
    let mut layout = BTreeMap::new();

    for entry in &entries {
        let lower = entry.name.to_ascii_lowercase();
        let raw_fingerprint = ((entry.crc as u64) << 32) ^ entry.uncompressed_size;
        if lower.starts_with("word/embeddings/") && !lower.ends_with('/') {
            aux.embeddings.insert(lower.clone(), raw_fingerprint);
        }
        if affects_layout(&lower) && !matches!(lower.as_str(), "word/document.xml" | "word/styles.xml" | "word/comments.xml" | "word/commentsextended.xml") {
            let text = if is_xml_part(&lower) { read_zip_member(stream, entry, MAX_AUX_XML_BYTES).ok() } else { None };
            let fingerprint = match text {
                Some(bytes) => {
                    let xml = String::from_utf8_lossy(&bytes);
                    aux.collect_xml(&lower, &xml);
                    markup_fingerprint(&xml)
                }
                None => raw_fingerprint,
            };
            layout.insert(lower.clone(), fingerprint);
        }
        if lower == "word/document.xml" {
            let bytes = read_zip_member(stream, entry, MAX_DOCUMENT_XML_BYTES)?;
            document_xml = Some(String::from_utf8_lossy(&bytes).into_owned());
        } else if lower == "word/styles.xml" {
            if let Ok(bytes) = read_zip_member(stream, entry, MAX_AUX_XML_BYTES) {
                styles_xml = Some(String::from_utf8_lossy(&bytes).into_owned());
            }
        } else if lower == "word/comments.xml" {
            if let Ok(bytes) = read_zip_member(stream, entry, MAX_AUX_XML_BYTES) {
                comments_xml = Some(String::from_utf8_lossy(&bytes).into_owned());
            }
        } else if lower == "word/commentsextended.xml" {
            if let Ok(bytes) = read_zip_member(stream, entry, MAX_AUX_XML_BYTES) {
                comments_extended_xml = Some(String::from_utf8_lossy(&bytes).into_owned());
            }
        } else if lower.starts_with("word/media/") && !lower.ends_with('/') {
            media.insert(lower, raw_fingerprint);
        }
    }

    let document_xml = document_xml.ok_or_else(|| Error::data(t!("diff.noDocumentPart")))?;
    let heading_styles = styles_xml.as_deref().map(parse_heading_styles).unwrap_or_default();
    let ParsedBody { paragraphs, tables, equations, empty_paragraphs, structural, table_objects, image_objects, chart_objects } =
        parse_document_xml_with_rels(&document_xml, &heading_styles, &aux.document_rels);
    let layout_fingerprint = layout_fingerprint(
        layout,
        [Some(document_xml.as_str()), styles_xml.as_deref(), comments_xml.as_deref(), comments_extended_xml.as_deref()],
    );
    let comments = comments_xml
        .as_deref()
        .map(|xml| parse_comments(xml, comments_extended_xml.as_deref()))
        .unwrap_or_default();
    Ok(DocContent {
        paragraphs,
        tables,
        comments,
        equations,
        media,
        empty_paragraphs,
        headers: aux.headers,
        footers: aux.footers,
        footnotes: aux.footnotes,
        endnotes: aux.endnotes,
        charts: aux.charts,
        embeddings: aux.embeddings,
        chart_embeddings: aux.chart_embeddings,
        table_objects,
        image_objects,
        chart_objects,
        hyperlink_rels: aux.hyperlink_rels,
        structural,
        layout_fingerprint,
    })
}

// ---- Layout fingerprint ------------------------------------------------------------------------

/// Parts under `word/` that decide what a reader sees. Properties (`docProps/`), font tables, web
/// settings and comment bookkeeping ids are metadata; pictures are compared on their own.
fn affects_layout(lower: &str) -> bool {
    lower.starts_with("word/")
        && !lower.ends_with('/')
        && !lower.starts_with("word/media/")
        && !matches!(
            lower,
            "word/fonttable.xml"
                | "word/_rels/fonttable.xml.rels"
                | "word/websettings.xml"
                | "word/people.xml"
                | "word/commentsids.xml"
                | "word/commentsextensible.xml"
        )
}

fn is_xml_part(lower: &str) -> bool {
    lower.ends_with(".xml") || lower.ends_with(".rels")
}

/// Combines the other parts' fingerprints with the four parts the caller already holds as text.
fn layout_fingerprint(parts: BTreeMap<String, u64>, main: [Option<&str>; 4]) -> u64 {
    let mut hasher = DefaultHasher::new();
    parts.hash(&mut hasher);
    main.map(|xml| xml.map(markup_fingerprint)).hash(&mut hasher);
    hasher.finish()
}

/// Hashes XML without the markup Word and WPS rewrite on every save: revision save ids, paragraph
/// ids, proofing state, zoom, cached page breaks and the `_GoBack` cursor bookmark.
fn markup_fingerprint(xml: &str) -> u64 {
    let mut hasher = DefaultHasher::new();
    let mut go_back: HashSet<String> = HashSet::new();
    let mut fallback_depth = 0usize;
    let mut pos = 0usize;
    while let Some(rel) = xml[pos..].find('<') {
        let text = &xml[pos..pos + rel];
        if fallback_depth == 0 && !text.trim().is_empty() {
            text.hash(&mut hasher);
        }
        let start = pos + rel;
        let Some(end) = xml[start..].find('>').map(|end| start + end) else { break };
        pos = end + 1;
        let tag = &xml[start + 1..end];
        let closing = tag.starts_with('/');
        let body = tag.trim_start_matches('/');
        let name = body.split(|c: char| c.is_ascii_whitespace() || c == '/').next().unwrap_or("");
        if name == "mc:Fallback" {
            if closing {
                fallback_depth = fallback_depth.saturating_sub(1);
            } else if !tag.ends_with('/') {
                fallback_depth += 1;
            }
            continue;
        }
        if fallback_depth > 0 {
            continue;
        }
        if name.starts_with("w:rsid") || matches!(name, "w:proofErr" | "w:proofState" | "w:zoom" | "w:lastRenderedPageBreak") {
            continue;
        }
        if name == "w:bookmarkStart" && attr_value(tag, "w:name").as_deref() == Some("_GoBack") {
            go_back.extend(attr_value(tag, "w:id"));
            continue;
        }
        if name == "w:bookmarkEnd" && attr_value(tag, "w:id").is_some_and(|id| go_back.remove(&id)) {
            continue;
        }
        closing.hash(&mut hasher);
        name.hash(&mut hasher);
        let mut rest = &body[name.len()..];
        while let Some(eq) = rest.find('=') {
            let attr = rest[..eq].trim();
            let value = rest[eq + 1..].trim_start();
            let Some(quote) = value.chars().next().filter(|c| matches!(c, '"' | '\'')) else { break };
            let Some(close) = value[1..].find(quote) else { break };
            if !(attr.starts_with("w:rsid") || attr.ends_with(":paraId") || attr.ends_with(":textId") || attr.ends_with(":paraIdParent")) {
                attr.hash(&mut hasher);
                value[1..1 + close].hash(&mut hasher);
            }
            rest = &value[close + 2..];
        }
        // `<w:b/>` and `<w:b></w:b>` are the same element.
        if tag.ends_with('/') {
            true.hash(&mut hasher);
            name.hash(&mut hasher);
        }
    }
    hasher.finish()
}

pub(crate) fn read_zip_member<R: Read + Seek>(stream: &mut R, entry: &ZipCentralEntry, max_bytes: usize) -> Result<Vec<u8>> {
    if entry.uncompressed_size > max_bytes as u64 {
        return Err(Error::data(t!("diff.bodyTooLarge")));
    }
    seek_to_data(stream, entry).map_err(|_| Error::data(t!("diff.badPartHeader")))?;
    let mut compressed = vec![0u8; entry.compressed_size as usize];
    stream.read_exact(&mut compressed)?;
    match entry.method {
        0 => Ok(compressed),
        8 => {
            let mut decoder = DeflateDecoder::new(Cursor::new(compressed)).take((max_bytes + 1) as u64);
            let mut out = Vec::with_capacity((entry.uncompressed_size as usize).min(max_bytes));
            decoder.read_to_end(&mut out)?;
            if out.len() > max_bytes {
                return Err(Error::data(t!("diff.bodyTooLargeUnpacked")));
            }
            Ok(out)
        }
        _ => Err(Error::data(t!("diff.unsupportedMethod"))),
    }
}

// ---- Flat OPC XML (`WordOpenXML`) reader -----------------------------------------------------

fn extract_from_flat_opc(xml: &str) -> Result<DocContent> {
    let mut document_xml: Option<&str> = None;
    let mut styles_xml: Option<&str> = None;
    let mut comments_xml: Option<&str> = None;
    let mut comments_extended_xml: Option<&str> = None;
    let mut media = BTreeMap::new();
    let mut aux = AuxParts::default();
    let mut layout = BTreeMap::new();

    let mut cursor = 0usize;
    while let Some(rel) = xml[cursor..].find("<pkg:part") {
        let start = cursor + rel;
        let Some(tag_end_rel) = xml[start..].find('>') else { break };
        let open_tag = &xml[start..start + tag_end_rel + 1];
        let body_start = start + tag_end_rel + 1;
        let Some(part_end_rel) = xml[body_start..].find("</pkg:part>") else { break };
        let part_body = &xml[body_start..body_start + part_end_rel];
        cursor = body_start + part_end_rel + "</pkg:part>".len();

        let Some(raw_name) = attr_value(open_tag, "pkg:name") else { continue };
        let lower = raw_name.trim_start_matches('/').to_ascii_lowercase();
        if lower == "word/document.xml" {
            document_xml = inner_tag_slice(part_body, "<pkg:xmlData>", "</pkg:xmlData>").or(Some(part_body));
        } else if lower == "word/styles.xml" {
            styles_xml = inner_tag_slice(part_body, "<pkg:xmlData>", "</pkg:xmlData>");
        } else if lower == "word/comments.xml" {
            comments_xml = inner_tag_slice(part_body, "<pkg:xmlData>", "</pkg:xmlData>");
        } else if lower == "word/commentsextended.xml" {
            comments_extended_xml = inner_tag_slice(part_body, "<pkg:xmlData>", "</pkg:xmlData>");
        } else if lower.starts_with("word/media/") && !lower.ends_with('/') {
            let payload = inner_tag_slice(part_body, "<pkg:binaryData>", "</pkg:binaryData>").unwrap_or("");
            media.insert(lower, base64_media_fingerprint(payload));
        } else if affects_layout(&lower) {
            let fingerprint = match inner_tag_slice(part_body, "<pkg:binaryData>", "</pkg:binaryData>") {
                Some(payload) => {
                    let fp = base64_media_fingerprint(payload);
                    if lower.starts_with("word/embeddings/") && !lower.ends_with('/') {
                        aux.embeddings.insert(lower.clone(), fp);
                    }
                    fp
                }
                None => {
                    let inner = inner_tag_slice(part_body, "<pkg:xmlData>", "</pkg:xmlData>").unwrap_or(part_body);
                    aux.collect_xml(&lower, inner);
                    markup_fingerprint(inner)
                }
            };
            layout.insert(lower, fingerprint);
        }
    }

    let document_xml = match document_xml {
        Some(doc) => doc,
        None if xml.contains("<w:document") => xml,
        None => return Err(Error::data(t!("diff.snapshotNoBody"))),
    };
    let heading_styles = styles_xml.map(parse_heading_styles).unwrap_or_default();
    let ParsedBody { paragraphs, tables, equations, empty_paragraphs, structural, table_objects, image_objects, chart_objects } =
        parse_document_xml_with_rels(document_xml, &heading_styles, &aux.document_rels);
    let layout_fingerprint = layout_fingerprint(layout, [Some(document_xml), styles_xml, comments_xml, comments_extended_xml]);
    let comments = comments_xml.map(|xml| parse_comments(xml, comments_extended_xml)).unwrap_or_default();
    Ok(DocContent {
        paragraphs,
        tables,
        comments,
        equations,
        media,
        empty_paragraphs,
        headers: aux.headers,
        footers: aux.footers,
        footnotes: aux.footnotes,
        endnotes: aux.endnotes,
        charts: aux.charts,
        embeddings: aux.embeddings,
        chart_embeddings: aux.chart_embeddings,
        table_objects,
        image_objects,
        chart_objects,
        hyperlink_rels: aux.hyperlink_rels,
        structural,
        layout_fingerprint,
    })
}

fn inner_tag_slice<'a>(text: &'a str, open: &str, close: &str) -> Option<&'a str> {
    let start = text.find(open)? + open.len();
    let end = text[start..].find(close)? + start;
    Some(&text[start..end])
}

const fn build_crc32_table() -> [u32; 256] {
    let mut table = [0u32; 256];
    let mut i = 0usize;
    while i < 256 {
        let mut crc = i as u32;
        let mut bit = 0;
        while bit < 8 {
            crc = if (crc & 1) != 0 { (crc >> 1) ^ 0xEDB8_8320 } else { crc >> 1 };
            bit += 1;
        }
        table[i] = crc;
        i += 1;
    }
    table
}

const CRC32_TABLE: [u32; 256] = build_crc32_table();

#[inline]
fn crc32_byte(crc: u32, byte: u8) -> u32 {
    (crc >> 8) ^ CRC32_TABLE[((crc as u8) ^ byte) as usize]
}

#[inline]
fn base64_sextet(byte: u8) -> Option<u8> {
    match byte {
        b'A'..=b'Z' => Some(byte - b'A'),
        b'a'..=b'z' => Some(byte - b'a' + 26),
        b'0'..=b'9' => Some(byte - b'0' + 52),
        b'+' => Some(62),
        b'/' => Some(63),
        _ => None,
    }
}

/// Computes the exact same `((crc32 as u64) << 32) ^ uncompressed_size` media fingerprint as
/// [`extract_from_zip`] by streaming `<pkg:binaryData>` Base64 without allocating decoded buffers.
fn base64_media_fingerprint(payload: &str) -> u64 {
    let mut crc: u32 = 0xFFFF_FFFF;
    let mut decoded_len: u64 = 0;
    let mut group = [0u8; 4];
    let mut group_len = 0usize;
    let mut pad = 0usize;

    for &b in payload.as_bytes() {
        if b.is_ascii_whitespace() {
            continue;
        }
        if b == b'=' {
            group[group_len] = 0;
            group_len += 1;
            pad += 1;
        } else if let Some(val) = base64_sextet(b) {
            if pad > 0 {
                break;
            }
            group[group_len] = val;
            group_len += 1;
        } else {
            continue;
        }

        if group_len == 4 {
            crc = crc32_byte(crc, (group[0] << 2) | (group[1] >> 4));
            decoded_len += 1;
            if pad < 2 {
                crc = crc32_byte(crc, (group[1] << 4) | (group[2] >> 2));
                decoded_len += 1;
            }
            if pad == 0 {
                crc = crc32_byte(crc, (group[2] << 6) | group[3]);
                decoded_len += 1;
            }
            group_len = 0;
            if pad > 0 {
                break;
            }
        }
    }
    if group_len >= 2 && pad == 0 {
        crc = crc32_byte(crc, (group[0] << 2) | (group[1] >> 4));
        decoded_len += 1;
        if group_len == 3 {
            crc = crc32_byte(crc, (group[1] << 4) | (group[2] >> 2));
            decoded_len += 1;
        }
    }
    (((!crc) as u64) << 32) ^ decoded_len
}

// ---- Lightweight OOXML parser ----------------------------------------------------------------

fn parse_heading_styles(styles_xml: &str) -> HashSet<String> {
    let mut result = HashSet::new();
    let mut cursor = 0usize;
    while let Some(rel) = styles_xml[cursor..].find("<w:style") {
        let start = cursor + rel;
        let next_char = styles_xml.as_bytes().get(start + 8).copied().unwrap_or(0);
        if next_char != b' ' && next_char != b'>' && next_char != b'\t' && next_char != b'\r' && next_char != b'\n' {
            cursor = start + 8;
            continue;
        }
        let Some(tag_end_rel) = styles_xml[start..].find('>') else { break };
        let open_tag = &styles_xml[start..start + tag_end_rel + 1];
        let body_start = start + tag_end_rel + 1;
        let Some(end_rel) = styles_xml[body_start..].find("</w:style>") else { break };
        let body = &styles_xml[body_start..body_start + end_rel];
        cursor = body_start + end_rel + "</w:style>".len();

        let Some(style_id) = attr_value(open_tag, "w:styleId") else { continue };
        let is_heading = body.contains("<w:outlineLvl")
            || find_tag_attr(body, "<w:name", "w:val").is_some_and(|name| is_heading_name(&name));
        if is_heading {
            result.insert(style_id);
        }
    }
    result
}

fn find_tag_attr(xml: &str, tag_prefix: &str, attr: &str) -> Option<String> {
    let pos = xml.find(tag_prefix)?;
    let end = xml[pos..].find('>')? + pos + 1;
    attr_value(&xml[pos..end], attr)
}

fn is_heading_name(value: &str) -> bool {
    let trimmed = value.trim();
    let lower = trimmed.to_ascii_lowercase();
    lower.starts_with("heading")
        || lower == "title"
        || lower == "subtitle"
        || lower.starts_with("toc heading")
        || trimmed.contains("标题")
}

fn heading_level_from_style(style_id: &str, heading_styles: &HashSet<String>) -> Option<u8> {
    let trimmed = style_id.trim();
    let lower = trimmed.to_ascii_lowercase();
    if let Some(rest) = lower.strip_prefix("heading") {
        if let Ok(level) = rest.trim().parse::<u8>() {
            if (1..=9).contains(&level) {
                return Some(level);
            }
        }
        return Some(1);
    }
    if lower == "title" || lower == "subtitle" {
        return Some(1);
    }
    if trimmed.starts_with("标题") {
        let digits: String = trimmed.chars().filter(|c| c.is_ascii_digit()).collect();
        return Some(digits.parse::<u8>().ok().filter(|&n| (1..=9).contains(&n)).unwrap_or(1));
    }
    if trimmed.len() == 1 {
        if let Ok(level) = trimmed.parse::<u8>() {
            if (1..=6).contains(&level) {
                return Some(level);
            }
        }
    }
    if heading_styles.contains(trimmed) {
        return Some(1);
    }
    None
}

#[derive(Default)]
struct ParagraphBuilder {
    text: String,
    image_indices: Vec<usize>,
    heading: bool,
    level: u8,
    /// Holds something other than text (picture, field, page break, tracked deletion): not blank.
    has_object: bool,
    /// Values seen per [`FORMAT_KEYS`] entry; an empty string stands for "not set".
    formats: [BTreeSet<String>; FORMAT_KEYS.len()],
}

impl ParagraphBuilder {
    fn add_run_formats(&mut self, run: &[String; RUN_FORMATS]) {
        for (values, value) in self.formats.iter_mut().zip(run) {
            if !values.contains(value) {
                values.insert(value.clone());
            }
        }
    }

    fn format(&self) -> Vec<(&'static str, String)> {
        let set = |values: &BTreeSet<String>| values.iter().any(|v| !v.is_empty());
        let join = |values: &BTreeSet<String>| values.iter().map(String::as_str).collect::<Vec<_>>().join("|");
        FORMAT_KEYS.into_iter().zip(&self.formats).filter(|(_, v)| set(v)).map(|(key, v)| (key, join(v))).collect()
    }
}

/// `(index in FORMAT_KEYS, value)` of a run property; an empty value means "not set".
fn run_format(name: &str, tag: &str) -> Option<(usize, String)> {
    let value = || attr_value(tag, "w:val").unwrap_or_default();
    let toggle = || if matches!(value().as_str(), "0" | "false" | "off") { String::new() } else { "on".to_string() };
    let unless = |none: &str| Some(value()).filter(|v| v != none).unwrap_or_default();
    Some(match name {
        "w:b" => (0, toggle()),
        "w:i" => (1, toggle()),
        "w:u" => (2, unless("none")),
        "w:strike" | "w:dstrike" => (3, toggle()),
        "w:sz" => (4, value()),
        "w:color" => (5, unless("auto")),
        "w:rFonts" => (6, joined_attrs(tag, &["w:ascii", "w:hAnsi", "w:eastAsia", "w:asciiTheme", "w:hAnsiTheme", "w:eastAsiaTheme"])),
        "w:highlight" => (7, unless("none")),
        "w:vertAlign" => (8, unless("baseline")),
        _ => return None,
    })
}

/// `(index in FORMAT_KEYS, value)` of a paragraph property.
fn paragraph_format(name: &str, tag: &str) -> Option<(usize, String)> {
    Some(match name {
        "w:pStyle" => (FORMAT_STYLE, attr_value(tag, "w:val").unwrap_or_default()),
        "w:jc" => (10, attr_value(tag, "w:val").filter(|v| v != "left" && v != "start").unwrap_or_default()),
        "w:spacing" => (11, joined_attrs(tag, &["w:before", "w:after", "w:line", "w:lineRule", "w:beforeLines", "w:afterLines"])),
        "w:ind" => (12, joined_attrs(tag, &["w:left", "w:start", "w:right", "w:end", "w:firstLine", "w:hanging", "w:firstLineChars", "w:leftChars"])),
        _ => return None,
    })
}

fn joined_attrs(tag: &str, names: &[&str]) -> String {
    names.iter().filter_map(|name| attr_value(tag, name).map(|v| format!("{name}={v}"))).collect::<Vec<_>>().join(",")
}

struct ParsedBody {
    paragraphs: Vec<Paragraph>,
    tables: usize,
    equations: usize,
    empty_paragraphs: usize,
    structural: StructuralInfo,
    table_objects: Vec<TableObject>,
    image_objects: Vec<MediaObject>,
    chart_objects: Vec<MediaObject>,
}

const FNV_OFFSET: u64 = 0xcbf2_9ce4_8422_2325;
const FNV_PRIME: u64 = 0x0000_0100_0000_01b3;

fn fnv1a_byte(hash: &mut u64, byte: u8) {
    *hash ^= byte as u64;
    *hash = hash.wrapping_mul(FNV_PRIME);
}

fn fnv1a_bytes(hash: &mut u64, bytes: &[u8]) {
    for &b in bytes {
        fnv1a_byte(hash, b);
    }
}

struct ActiveSection {
    layout: SectionLayout,
    in_paragraph: bool,
    continuous: bool,
}

struct TableBuilder {
    index: usize,
    rows: usize,
    cols: usize,
    cur_row_cols: usize,
    preview: String,
    cur_cell_text: String,
    in_textbox: bool,
    para_idx: usize,
    page: usize,
    hash: u64,
}

impl TableBuilder {
    fn flush_cell(&mut self) {
        let norm = normalize_whitespace(&self.cur_cell_text);
        if self.preview.is_empty() && !norm.is_empty() {
            self.preview = truncate_chars(&norm, 48);
        }
        fnv1a_bytes(&mut self.hash, norm.as_bytes());
        fnv1a_byte(&mut self.hash, 0x02);
        self.cur_cell_text.clear();
    }

    fn finish(mut self, has_page_hints: bool) -> TableObject {
        if !self.cur_cell_text.is_empty() {
            self.flush_cell();
        }
        self.cols = self.cols.max(self.cur_row_cols);
        TableObject {
            index: self.index,
            rows: self.rows,
            cols: self.cols,
            preview: self.preview,
            section: None,
            position: None,
            anchor: None,
            page: has_page_hints.then_some(self.page),
            fingerprint: self.hash,
            in_textbox: self.in_textbox,
            para_idx: self.para_idx,
        }
    }
}

fn resolve_object_locations(
    paragraphs: &[Paragraph],
    tables: &mut [TableObject],
    images: &mut [MediaObject],
    charts: &mut [MediaObject],
) {
    let sections = assign_sections(paragraphs);
    let total = paragraphs.len().max(1) as f64;
    let locate = |para_idx: usize| -> (Option<String>, Option<f64>, Option<String>) {
        if paragraphs.is_empty() {
            return (None, None, None);
        }
        let clamped = para_idx.min(paragraphs.len() - 1);
        let pos = para_idx.min(paragraphs.len()) as f64 / total;
        let sec = sections.get(clamped).cloned().flatten();
        let anchor = Some(truncate_chars(&paragraphs[clamped].text, MAX_PARAGRAPH_SNIPPET_CHARS));
        (sec, Some(pos), anchor)
    };
    for tbl in tables {
        let (sec, pos, anchor) = locate(tbl.para_idx);
        tbl.section = sec;
        tbl.position = pos;
        tbl.anchor = anchor;
    }
    for img in images {
        let (sec, pos, anchor) = locate(img.para_idx);
        img.section = sec;
        img.position = pos;
        img.anchor = anchor;
    }
    for chart in charts {
        let (sec, pos, anchor) = locate(chart.para_idx);
        chart.section = sec;
        chart.position = pos;
        chart.anchor = anchor;
    }
}

enum OmmlFrame {
    Frac { num: String, den: String, part: u8 },
    Sup { base: String, sup: String, part: u8 },
    Sub { base: String, sub: String, part: u8 },
    SubSup { base: String, sub: String, sup: String, part: u8 },
    Pass(String),
}

impl OmmlFrame {
    fn active_buf(&mut self) -> Option<&mut String> {
        match self {
            OmmlFrame::Frac { num, part: 1, .. } => Some(num),
            OmmlFrame::Frac { den, part: 2, .. } => Some(den),
            OmmlFrame::Sup { base, part: 1, .. } => Some(base),
            OmmlFrame::Sup { sup, part: 2, .. } => Some(sup),
            OmmlFrame::Sub { base, part: 1, .. } => Some(base),
            OmmlFrame::Sub { sub, part: 2, .. } => Some(sub),
            OmmlFrame::SubSup { base, part: 1, .. } => Some(base),
            OmmlFrame::SubSup { sub, part: 2, .. } => Some(sub),
            OmmlFrame::SubSup { sup, part: 3, .. } => Some(sup),
            _ => None,
        }
    }

    fn set_part(&mut self, tag: &str) {
        match (self, tag) {
            (OmmlFrame::Frac { part, .. }, "m:num") => *part = 1,
            (OmmlFrame::Frac { part, .. }, "m:den") => *part = 2,
            (OmmlFrame::Sup { part, .. }, "m:e") => *part = 1,
            (OmmlFrame::Sup { part, .. }, "m:sup") => *part = 2,
            (OmmlFrame::Sub { part, .. }, "m:e") => *part = 1,
            (OmmlFrame::Sub { part, .. }, "m:sub") => *part = 2,
            (OmmlFrame::SubSup { part, .. }, "m:e") => *part = 1,
            (OmmlFrame::SubSup { part, .. }, "m:sub") => *part = 2,
            (OmmlFrame::SubSup { part, .. }, "m:sup") => *part = 3,
            _ => {}
        }
    }

    fn clear_part(&mut self, tag: &str) {
        match (self, tag) {
            (OmmlFrame::Frac { part: p @ 1, .. }, "m:num")
            | (OmmlFrame::Frac { part: p @ 2, .. }, "m:den")
            | (OmmlFrame::Sup { part: p @ 1, .. }, "m:e")
            | (OmmlFrame::Sup { part: p @ 2, .. }, "m:sup")
            | (OmmlFrame::Sub { part: p @ 1, .. }, "m:e")
            | (OmmlFrame::Sub { part: p @ 2, .. }, "m:sub")
            | (OmmlFrame::SubSup { part: p @ 1, .. }, "m:e")
            | (OmmlFrame::SubSup { part: p @ 2, .. }, "m:sub")
            | (OmmlFrame::SubSup { part: p @ 3, .. }, "m:sup") => *p = 0,
            _ => {}
        }
    }

    fn format(self) -> String {
        match self {
            OmmlFrame::Frac { num, den, .. } => {
                let n = wrap_omml_part(&num, false);
                let d = wrap_omml_part(&den, true);
                if n.is_empty() && d.is_empty() {
                    String::new()
                } else {
                    format!("{n}/{d}")
                }
            }
            OmmlFrame::Sup { base, sup, .. } => {
                let b = wrap_omml_part(&base, true);
                let s = wrap_omml_part(&sup, true);
                if s.is_empty() { b } else { format!("{b}^{s}") }
            }
            OmmlFrame::Sub { base, sub, .. } => {
                let b = wrap_omml_part(&base, true);
                let s = wrap_omml_part(&sub, true);
                if s.is_empty() { b } else { format!("{b}_{s}") }
            }
            OmmlFrame::SubSup { base, sub, sup, .. } => {
                let b = wrap_omml_part(&base, true);
                let sb = wrap_omml_part(&sub, true);
                let sp = wrap_omml_part(&sup, true);
                let mut out = b;
                if !sb.is_empty() {
                    out.push('_');
                    out.push_str(&sb);
                }
                if !sp.is_empty() {
                    out.push('^');
                    out.push_str(&sp);
                }
                out
            }
            OmmlFrame::Pass(_) => String::new(),
        }
    }
}

fn wrap_omml_part(raw: &str, wrap_scripts: bool) -> String {
    let trimmed = raw.trim();
    if trimmed.is_empty() {
        return String::new();
    }
    if trimmed.chars().count() == 1 || (trimmed.starts_with('(') && trimmed.ends_with(')') && has_outer_parens(trimmed)) {
        return trimmed.to_string();
    }
    let needs_parens = trimmed.chars().any(|c| {
        c.is_whitespace() || matches!(c, '+' | '-' | '−' | '*' | '×' | '/' | '÷' | '=') || (wrap_scripts && matches!(c, '^' | '_'))
    });
    if needs_parens {
        format!("({trimmed})")
    } else {
        trimmed.to_string()
    }
}

fn has_outer_parens(text: &str) -> bool {
    let mut depth = 0i32;
    for (idx, ch) in text.char_indices() {
        if ch == '(' {
            depth += 1;
        } else if ch == ')' {
            depth -= 1;
            if depth == 0 {
                return idx + ch.len_utf8() == text.len();
            }
        }
    }
    false
}

fn omml_target_buf<'a>(omml_stack: &'a mut [OmmlFrame], para_stack: &'a mut [ParagraphBuilder]) -> Option<&'a mut String> {
    for frame in omml_stack.iter_mut().rev() {
        if !matches!(frame, OmmlFrame::Pass(_)) {
            if let Some(buf) = frame.active_buf() {
                return Some(buf);
            }
        }
    }
    para_stack.last_mut().map(|top| &mut top.text)
}

fn record_field_instruction(raw: &str, out: &mut Vec<String>) {
    let normalized = normalize_whitespace(raw);
    if normalized.is_empty() {
        return;
    }
    let verb = normalized.split(' ').next().unwrap_or("").to_ascii_uppercase();
    if matches!(verb.as_str(), "REF" | "PAGEREF" | "HYPERLINK") {
        out.push(normalized);
    }
}

fn parse_document_xml(xml: &str, heading_styles: &HashSet<String>) -> ParsedBody {
    parse_document_xml_with_rels(xml, heading_styles, &BTreeMap::new())
}

fn parse_document_xml_with_rels(xml: &str, heading_styles: &HashSet<String>, document_rels: &BTreeMap<String, String>) -> ParsedBody {
    let mut paragraphs = Vec::new();
    let mut empty_paragraphs = 0usize;
    let mut table_depth = 0usize;
    let mut txbx_depth = 0usize;
    let mut txbx_table_depth = 0usize;
    let mut main_table_count = 0usize;
    // Property containers: `w:pPr` / `w:rPr` being read, and the `*Change` elements inside them that
    // keep the formatting from before a tracked change.
    let mut in_paragraph_props = false;
    let mut in_run_props = false;
    let mut old_props = 0usize;
    let mut run: [String; RUN_FORMATS] = Default::default();
    let mut stack: Vec<ParagraphBuilder> = Vec::new();
    let mut omml_depth = 0usize;
    let mut omml_stack: Vec<OmmlFrame> = Vec::new();
    let mut field_stack: Vec<Option<String>> = Vec::new();
    let mut in_instr_text = false;
    let mut current_section: Option<ActiveSection> = None;
    let mut current_table: Option<TableBuilder> = None;
    let mut current_txbx_table: Option<TableBuilder> = None;
    let mut table_objects: Vec<TableObject> = Vec::new();
    let mut image_objects: Vec<MediaObject> = Vec::new();
    let mut chart_objects: Vec<MediaObject> = Vec::new();
    let mut page_estimate = 1usize;
    let mut has_page_hints = false;
    let mut structural = StructuralInfo::default();
    let mut tables = 0usize;
    let mut equations = 0usize;
    let mut in_text = false;
    let mut skip_depth = 0usize;

    let bytes = xml.as_bytes();
    let len = bytes.len();
    let mut pos = 0usize;

    while pos < len {
        if bytes[pos] == b'<' {
            // Skip comments, processing instructions, CDATA.
            if xml[pos..].starts_with("<!--") {
                pos = match xml[pos + 4..].find("-->") {
                    Some(end) => pos + 4 + end + 3,
                    None => len,
                };
                continue;
            }
            if xml[pos..].starts_with("<![CDATA[") {
                let content_start = pos + 9;
                if let Some(end) = xml[content_start..].find("]]>") {
                    let cdata = &xml[content_start..content_start + end];
                    if in_instr_text && skip_depth == 0 {
                        if let Some(Some(buf)) = field_stack.last_mut() {
                            buf.push_str(cdata);
                        }
                    } else if in_text && skip_depth == 0 {
                        if txbx_depth > 0 {
                            if let Some(tbl) = current_txbx_table.as_mut() {
                                tbl.cur_cell_text.push_str(cdata);
                            }
                        } else if let Some(tbl) = current_table.as_mut() {
                            tbl.cur_cell_text.push_str(cdata);
                        }
                        if let Some(buf) = omml_target_buf(&mut omml_stack, &mut stack) {
                            buf.push_str(cdata);
                        }
                    }
                    pos = content_start + end + 3;
                } else {
                    pos = len;
                }
                continue;
            }
            let Some(rel_end) = xml[pos..].find('>') else { break };
            let tag = &xml[pos + 1..pos + rel_end];
            pos += rel_end + 1;

            if tag.is_empty() || tag.starts_with('?') || tag.starts_with('!') {
                continue;
            }
            let is_closing = tag.starts_with('/');
            let is_self_closing = !is_closing && tag.ends_with('/');
            let name_slice = if is_closing { &tag[1..] } else { tag };
            let name_end = name_slice
                .find(|c: char| c.is_ascii_whitespace() || c == '/')
                .unwrap_or(name_slice.len());
            let name = &name_slice[..name_end];

            if is_closing {
                match name {
                    "mc:Fallback" | "w:del" | "w:moveFrom" | "w:delInstrText" | "w:delText" => {
                        skip_depth = skip_depth.saturating_sub(1);
                    }
                    "w:txbxContent" => {
                        txbx_depth = txbx_depth.saturating_sub(1);
                    }
                    "w:instrText" => {
                        in_instr_text = false;
                    }
                    "w:t" | "m:t" => {
                        in_text = false;
                    }
                    "m:num" | "m:den" | "m:e" | "m:sup" | "m:sub" => {
                        if let Some(frame) = omml_stack.last_mut() {
                            if !matches!(frame, OmmlFrame::Pass(_)) {
                                frame.clear_part(name);
                            }
                        }
                    }
                    "m:f" | "m:sSup" | "m:sSub" | "m:sSubSup" => {
                        if let Some(pos_idx) = omml_stack.iter().rposition(|f| {
                            matches!(
                                (f, name),
                                (OmmlFrame::Frac { .. }, "m:f")
                                    | (OmmlFrame::Sup { .. }, "m:sSup")
                                    | (OmmlFrame::Sub { .. }, "m:sSub")
                                    | (OmmlFrame::SubSup { .. }, "m:sSubSup")
                            )
                        }) {
                            let frame = omml_stack.remove(pos_idx);
                            let rendered = frame.format();
                            if !rendered.is_empty() {
                                if let Some(buf) = omml_target_buf(&mut omml_stack, &mut stack) {
                                    buf.push_str(&rendered);
                                }
                            }
                        }
                    }
                    "m:oMath" => {
                        while let Some(frame) = omml_stack.pop() {
                            let rendered = frame.format();
                            if !rendered.is_empty() {
                                if let Some(buf) = omml_target_buf(&mut omml_stack, &mut stack) {
                                    buf.push_str(&rendered);
                                }
                            }
                        }
                        omml_depth = omml_depth.saturating_sub(1);
                    }
                    "w:sectPr" => {
                        if let Some(sec) = current_section.take() {
                            if sec.in_paragraph && !sec.continuous {
                                page_estimate += 1;
                                has_page_hints = true;
                            }
                            structural.sections.push(sec.layout);
                        }
                    }
                    "w:p" => {
                        in_text = false;
                        in_instr_text = false;
                        while let Some(frame) = omml_stack.pop() {
                            let rendered = frame.format();
                            if !rendered.is_empty() {
                                if let Some(top) = stack.last_mut() {
                                    top.text.push_str(&rendered);
                                }
                            }
                        }
                        if let Some(builder) = stack.pop() {
                            let normalized = normalize_whitespace(&builder.text);
                            if !normalized.is_empty() {
                                for &i in &builder.image_indices {
                                    image_objects[i].para_idx = paragraphs.len();
                                    image_objects[i].in_text_paragraph = true;
                                }
                                paragraphs.push(Paragraph {
                                    heading: builder.heading,
                                    level: builder.level,
                                    format: builder.format(),
                                    text: normalized,
                                });
                            } else if skip_depth == 0 && !builder.has_object && table_depth == 0 && txbx_depth == 0 && stack.is_empty() {
                                empty_paragraphs += 1;
                            }
                        }
                    }
                    "w:tc" => {
                        let active = if txbx_depth > 0 && txbx_table_depth == 1 {
                            current_txbx_table.as_mut()
                        } else if txbx_depth == 0 && table_depth == 1 {
                            current_table.as_mut()
                        } else {
                            None
                        };
                        if let Some(tbl) = active {
                            tbl.flush_cell();
                        }
                    }
                    "w:tr" => {
                        let active = if txbx_depth > 0 && txbx_table_depth == 1 {
                            current_txbx_table.as_mut()
                        } else if txbx_depth == 0 && table_depth == 1 {
                            current_table.as_mut()
                        } else {
                            None
                        };
                        if let Some(tbl) = active {
                            tbl.cols = tbl.cols.max(tbl.cur_row_cols);
                            tbl.cur_row_cols = 0;
                        }
                    }
                    "w:tbl" => {
                        if txbx_depth > 0 {
                            if txbx_table_depth == 1 {
                                if let Some(tbl) = current_txbx_table.take() {
                                    table_objects.push(tbl.finish(true));
                                }
                            }
                            txbx_table_depth = txbx_table_depth.saturating_sub(1);
                        } else {
                            if table_depth == 1 {
                                if let Some(tbl) = current_table.take() {
                                    table_objects.push(tbl.finish(true));
                                }
                            }
                            table_depth = table_depth.saturating_sub(1);
                        }
                    }
                    "w:pPr" if old_props == 0 => in_paragraph_props = false,
                    "w:rPr" if old_props == 0 => in_run_props = false,
                    "w:pPrChange" | "w:rPrChange" | "w:sectPrChange" => old_props = old_props.saturating_sub(1),
                    other if other.starts_with("m:") && !omml_stack.is_empty() => {
                        if matches!(omml_stack.last(), Some(OmmlFrame::Pass(t)) if t == other) {
                            omml_stack.pop();
                        }
                    }
                    _ => {}
                }
                continue;
            }

            // Opening or self-closing tag
            if old_props == 0 {
                if in_run_props && !in_paragraph_props {
                    if let Some((index, value)) = run_format(name, tag) {
                        run[index] = value;
                    }
                } else if in_paragraph_props && !in_run_props {
                    if let (Some(top), Some((index, value))) = (stack.last_mut(), paragraph_format(name, tag)) {
                        top.formats[index] = BTreeSet::from([value]);
                    }
                }
            }
            match name {
                "w:pPr" if old_props == 0 && !is_self_closing => in_paragraph_props = true,
                "w:rPr" if old_props == 0 && !is_self_closing => in_run_props = true,
                "w:pPrChange" | "w:rPrChange" | "w:sectPrChange" if !is_self_closing => old_props += 1,
                "w:r" | "m:r" => run = Default::default(),
                "w:drawing" | "w:pict" | "w:object" | "w:fldChar" | "w:fldSimple" | "w:sectPr" | "w:footnoteReference" | "w:endnoteReference" => {
                    if let Some(top) = stack.last_mut() {
                        top.has_object = true;
                    }
                }
                _ => {}
            }
            match name {
                "mc:Fallback" if !is_self_closing => {
                    skip_depth += 1;
                }
                "w:txbxContent" if !is_self_closing => {
                    txbx_depth += 1;
                }
                "w:del" | "w:moveFrom" | "w:delInstrText" | "w:delText" if !is_self_closing => {
                    skip_depth += 1;
                    if let Some(top) = stack.last_mut() {
                        top.has_object = true;
                    }
                }
                "w:instrText" if !is_self_closing => {
                    in_instr_text = true;
                    if let Some(top) = stack.last_mut() {
                        top.has_object = true;
                    }
                }
                "w:lastRenderedPageBreak" if skip_depth == 0 => {
                    page_estimate += 1;
                    has_page_hints = true;
                }
                "a:blip" | "v:imagedata" if skip_depth == 0 => {
                    let rid = if name == "a:blip" {
                        attr_value(tag, "r:embed").or_else(|| attr_value(tag, "r:link"))
                    } else {
                        attr_value(tag, "r:id").or_else(|| attr_value(tag, "o:relid"))
                    };
                    if let Some(rid) = rid {
                        if let Some(target) = document_rels.get(rid.trim()) {
                            if target.starts_with("word/media/") {
                                if let Some(top) = stack.last_mut() {
                                    top.image_indices.push(image_objects.len());
                                }
                                let name = target.rsplit('/').next().unwrap_or(target).to_string();
                                image_objects.push(MediaObject {
                                    index: image_objects.len() + 1,
                                    part: target.clone(),
                                    name,
                                    section: None,
                                    position: None,
                                    anchor: None,
                                    page: Some(page_estimate),
                                    para_idx: paragraphs.len(),
                                    in_text_paragraph: false,
                                });
                            }
                        }
                    }
                }
                "c:chart" if skip_depth == 0 => {
                    if let Some(rid) = attr_value(tag, "r:id") {
                        if let Some(target) = document_rels.get(rid.trim()) {
                            if target.starts_with("word/charts/") {
                                let name = target.rsplit('/').next().unwrap_or(target).to_string();
                                chart_objects.push(MediaObject {
                                    index: chart_objects.len() + 1,
                                    part: target.clone(),
                                    name,
                                    section: None,
                                    position: None,
                                    anchor: None,
                                    page: Some(page_estimate),
                                    para_idx: paragraphs.len(),
                                    in_text_paragraph: false,
                                });
                            }
                        }
                    }
                }
                "w:fldChar" if skip_depth == 0 => {
                    if let Some(kind) = attr_value(tag, "w:fldCharType") {
                        match kind.as_str() {
                            "begin" => field_stack.push(Some(String::new())),
                            "separate" => {
                                if let Some(slot) = field_stack.last_mut() {
                                    if let Some(instr) = slot.take() {
                                        record_field_instruction(&instr, &mut structural.field_instructions);
                                    }
                                }
                            }
                            "end" => {
                                if let Some(Some(instr)) = field_stack.pop() {
                                    record_field_instruction(&instr, &mut structural.field_instructions);
                                }
                            }
                            _ => {}
                        }
                    }
                }
                "w:fldSimple" if skip_depth == 0 => {
                    if let Some(instr) = attr_value(tag, "w:instr") {
                        record_field_instruction(&instr, &mut structural.field_instructions);
                    }
                }
                "w:hyperlink" if skip_depth == 0 => {
                    if let Some(anchor) = attr_value(tag, "w:anchor") {
                        let trimmed = anchor.trim();
                        if !trimmed.is_empty() {
                            structural.hyperlink_anchors.push(trimmed.to_string());
                        }
                    }
                }
                "w:bookmarkStart" if skip_depth == 0 => {
                    if let Some(bname) = attr_value(tag, "w:name") {
                        let trimmed = bname.trim();
                        if !trimmed.is_empty() && trimmed != "_GoBack" {
                            structural.bookmarks.insert(trimmed.to_string());
                        }
                    }
                }
                "w:sectPr" if skip_depth == 0 && old_props == 0 => {
                    let layout = SectionLayout { orient: "portrait".to_string(), cols: 1 };
                    if is_self_closing {
                        if in_paragraph_props {
                            page_estimate += 1;
                            has_page_hints = true;
                        }
                        structural.sections.push(layout);
                    } else {
                        current_section = Some(ActiveSection {
                            layout,
                            in_paragraph: in_paragraph_props,
                            continuous: false,
                        });
                    }
                }
                "w:type" if skip_depth == 0 && old_props == 0 => {
                    if let Some(sec) = current_section.as_mut() {
                        if attr_value(tag, "w:val").is_some_and(|v| v.eq_ignore_ascii_case("continuous")) {
                            sec.continuous = true;
                        }
                    }
                }
                "w:pgSz" if skip_depth == 0 && old_props == 0 => {
                    if let Some(sec) = current_section.as_mut() {
                        if attr_value(tag, "w:orient").is_some_and(|v| v.eq_ignore_ascii_case("landscape")) {
                            sec.layout.orient = "landscape".to_string();
                        }
                    }
                }
                "w:cols" if skip_depth == 0 && old_props == 0 => {
                    if let Some(sec) = current_section.as_mut() {
                        if let Some(num) = attr_value(tag, "w:num").and_then(|v| v.trim().parse::<u32>().ok()).filter(|&n| n >= 1) {
                            sec.layout.cols = num;
                        }
                    }
                }
                "w:tbl" if !is_self_closing => {
                    if txbx_depth > 0 {
                        txbx_table_depth += 1;
                        if skip_depth == 0 {
                            tables += 1;
                            if txbx_table_depth == 1 {
                                current_txbx_table = Some(TableBuilder {
                                    index: 0,
                                    rows: 0,
                                    cols: 0,
                                    cur_row_cols: 0,
                                    preview: String::new(),
                                    cur_cell_text: String::new(),
                                    in_textbox: true,
                                    para_idx: paragraphs.len(),
                                    page: page_estimate,
                                    hash: FNV_OFFSET,
                                });
                            }
                        }
                    } else {
                        table_depth += 1;
                        if skip_depth == 0 {
                            tables += 1;
                            if table_depth == 1 {
                                main_table_count += 1;
                                current_table = Some(TableBuilder {
                                    index: main_table_count,
                                    rows: 0,
                                    cols: 0,
                                    cur_row_cols: 0,
                                    preview: String::new(),
                                    cur_cell_text: String::new(),
                                    in_textbox: false,
                                    para_idx: paragraphs.len(),
                                    page: page_estimate,
                                    hash: FNV_OFFSET,
                                });
                            }
                        }
                    }
                }
                "w:tr" if skip_depth == 0 && !is_self_closing => {
                    let active = if txbx_depth > 0 && txbx_table_depth == 1 {
                        current_txbx_table.as_mut()
                    } else if txbx_depth == 0 && table_depth == 1 {
                        current_table.as_mut()
                    } else {
                        None
                    };
                    if let Some(tbl) = active {
                        tbl.rows += 1;
                        tbl.cur_row_cols = 0;
                        fnv1a_byte(&mut tbl.hash, 0x01);
                    }
                }
                "w:tc" if skip_depth == 0 && !is_self_closing => {
                    let active = if txbx_depth > 0 && txbx_table_depth == 1 {
                        current_txbx_table.as_mut()
                    } else if txbx_depth == 0 && table_depth == 1 {
                        current_table.as_mut()
                    } else {
                        None
                    };
                    if let Some(tbl) = active {
                        tbl.cur_row_cols += 1;
                        tbl.cur_cell_text.clear();
                    }
                }
                "w:gridSpan" if skip_depth == 0 && old_props == 0 => {
                    let active = if txbx_depth > 0 && txbx_table_depth == 1 {
                        current_txbx_table.as_mut()
                    } else if txbx_depth == 0 && table_depth == 1 {
                        current_table.as_mut()
                    } else {
                        None
                    };
                    if let (Some(tbl), Some(span)) = (
                        active,
                        attr_value(tag, "w:val").and_then(|v| v.trim().parse::<usize>().ok()).filter(|&n| n > 1),
                    ) {
                        tbl.cur_row_cols += span - 1;
                    }
                }
                "m:oMath" if skip_depth == 0 => {
                    equations += 1;
                    if !is_self_closing {
                        omml_depth += 1;
                    }
                    if let Some(top) = stack.last_mut() {
                        top.has_object = true;
                    }
                }
                "m:f" if skip_depth == 0 && !is_self_closing => {
                    omml_stack.push(OmmlFrame::Frac { num: String::new(), den: String::new(), part: 0 });
                }
                "m:sSup" if skip_depth == 0 && !is_self_closing => {
                    omml_stack.push(OmmlFrame::Sup { base: String::new(), sup: String::new(), part: 0 });
                }
                "m:sSub" if skip_depth == 0 && !is_self_closing => {
                    omml_stack.push(OmmlFrame::Sub { base: String::new(), sub: String::new(), part: 0 });
                }
                "m:sSubSup" if skip_depth == 0 && !is_self_closing => {
                    omml_stack.push(OmmlFrame::SubSup { base: String::new(), sub: String::new(), sup: String::new(), part: 0 });
                }
                "m:num" | "m:den" | "m:e" | "m:sup" | "m:sub" if skip_depth == 0 && !is_self_closing => {
                    if let Some(frame) = omml_stack.last_mut() {
                        if !matches!(frame, OmmlFrame::Pass(_)) {
                            frame.set_part(name);
                        }
                    }
                }
                other if omml_depth > 0 && !is_self_closing && other.starts_with("m:") && !matches!(
                    other,
                    "m:oMathPara" | "m:r" | "m:t" | "m:rPr" | "m:fPr" | "m:sSupPr" | "m:sSubPr" | "m:sSubSupPr" | "m:ctrlPr"
                ) => {
                    omml_stack.push(OmmlFrame::Pass(other.to_string()));
                }
                "w:p" if is_self_closing => {
                    if skip_depth == 0 && table_depth == 0 && txbx_depth == 0 && stack.is_empty() {
                        empty_paragraphs += 1;
                    }
                }
                "w:p" => {
                    in_paragraph_props = false;
                    in_run_props = false;
                    stack.push(ParagraphBuilder::default());
                }
                "w:pStyle" if skip_depth == 0 && old_props == 0 => {
                    if let (Some(top), Some(val)) = (stack.last_mut(), attr_value(tag, "w:val")) {
                        if let Some(level) = heading_level_from_style(&val, heading_styles) {
                            top.heading = true;
                            top.level = level;
                        }
                    }
                }
                "w:outlineLvl" if skip_depth == 0 => {
                    if let (Some(top), Some(val)) = (stack.last_mut(), attr_value(tag, "w:val")) {
                        if let Ok(lvl) = val.trim().parse::<u8>() {
                            if lvl < 9 {
                                top.heading = true;
                                top.level = lvl + 1;
                            }
                        }
                    }
                }
                "w:t" | "m:t" if !is_self_closing => {
                    in_text = true;
                }
                "w:tab" | "w:br" | "w:cr" if skip_depth == 0 => {
                    if name == "w:br" && attr_value(tag, "w:type").is_some_and(|v| v.eq_ignore_ascii_case("page")) {
                        structural.page_breaks += 1;
                        page_estimate += 1;
                        has_page_hints = true;
                    }
                    // Tab stops (`w:tabs/w:tab`) are formatting, not content.
                    if let (Some(top), false) = (stack.last_mut(), in_paragraph_props) {
                        top.text.push(' ');
                        top.has_object |= name == "w:br";
                    }
                }
                _ => {}
            }
        } else {
            let next_tag = xml[pos..].find('<').map(|rel| pos + rel).unwrap_or(len);
            let text = &xml[pos..next_tag];
            if in_instr_text && skip_depth == 0 {
                if let Some(Some(buf)) = field_stack.last_mut() {
                    decode_xml_entities_into(text, buf);
                }
            } else if in_text && skip_depth == 0 {
                if !text.trim().is_empty() {
                    if let Some(top) = stack.last_mut() {
                        top.add_run_formats(&run);
                    }
                }
                if txbx_depth > 0 {
                    if let Some(tbl) = current_txbx_table.as_mut() {
                        decode_xml_entities_into(text, &mut tbl.cur_cell_text);
                    }
                } else if let Some(tbl) = current_table.as_mut() {
                    decode_xml_entities_into(text, &mut tbl.cur_cell_text);
                }
                if let Some(buf) = omml_target_buf(&mut omml_stack, &mut stack) {
                    decode_xml_entities_into(text, buf);
                }
            }
            pos = next_tag;
        }
    }

    if has_page_hints {
        for tbl in &mut table_objects {
            let p = tbl.page.unwrap_or(1);
            tbl.page = Some(p);
        }
    } else {
        for tbl in &mut table_objects {
            tbl.page = None;
        }
        for img in &mut image_objects {
            img.page = None;
        }
        for chart in &mut chart_objects {
            chart.page = None;
        }
    }
    resolve_object_locations(&paragraphs, &mut table_objects, &mut image_objects, &mut chart_objects);

    ParsedBody { paragraphs, tables, equations, empty_paragraphs, structural, table_objects, image_objects, chart_objects }
}

fn extract_part_paragraphs(xml: &str) -> Vec<String> {
    parse_document_xml(xml, &HashSet::new()).paragraphs.into_iter().map(|p| p.text).collect()
}

/// Extracts `<w:footnote>` or `<w:endnote>` text keyed by `w:id`, skipping Word's built-in
/// separator/continuationSeparator/continuationNotice elements.
fn parse_notes_xml(xml: &str, element_name: &str) -> BTreeMap<String, String> {
    let close_tag = format!("</{element_name}>");
    let mut notes = BTreeMap::new();
    for (start, end) in element_tags(xml, element_name) {
        let tag = &xml[start..end];
        if tag.ends_with("/>") {
            continue;
        }
        if let Some(note_type) = attr_value(tag, "w:type") {
            if matches!(
                note_type.to_ascii_lowercase().as_str(),
                "separator" | "continuationseparator" | "continuationnotice"
            ) {
                continue;
            }
        }
        let id = attr_value(tag, "w:id").unwrap_or_default().trim().to_string();
        if id.is_empty() {
            continue;
        }
        let body = match xml[end..].find(&close_tag) {
            Some(close) => &xml[end..end + close],
            None => &xml[end..],
        };
        let text = extract_part_paragraphs(body).join(" ");
        if !text.is_empty() {
            notes.insert(id, text);
        }
    }
    notes
}

fn extract_element_texts(xml: &str, tag_name: &str, limit: usize) -> Vec<String> {
    let close_tag = format!("</{tag_name}>");
    let mut out = Vec::new();
    for (start, end) in element_tags(xml, tag_name) {
        let tag = &xml[start..end];
        if tag.ends_with("/>") {
            continue;
        }
        let body = match xml[end..].find(&close_tag) {
            Some(close) => &xml[end..end + close],
            None => continue,
        };
        let mut decoded = String::new();
        decode_xml_entities_into(body, &mut decoded);
        let norm = normalize_whitespace(&decoded);
        if !norm.is_empty() {
            out.push(norm);
            if out.len() >= limit {
                break;
            }
        }
    }
    out
}

fn extract_first_inner<'a>(xml: &'a str, tag_name: &str) -> Option<&'a str> {
    let close_tag = format!("</{tag_name}>");
    let (start, end) = element_tags(xml, tag_name).next()?;
    if xml[start..end].ends_with("/>") {
        return None;
    }
    let close = xml[end..].find(&close_tag)?;
    Some(&xml[end..end + close])
}

fn parse_chart_xml(xml: &str) -> ChartInfo {
    let title = extract_first_inner(xml, "c:title")
        .map(|slice| {
            let rich = extract_element_texts(slice, "a:t", 20);
            if !rich.is_empty() {
                normalize_whitespace(&rich.join(" "))
            } else {
                normalize_whitespace(&extract_element_texts(slice, "c:v", 20).join(" "))
            }
        })
        .unwrap_or_default();

    let mut series = Vec::new();
    for (start, end) in element_tags(xml, "c:ser") {
        if xml[start..end].ends_with("/>") {
            continue;
        }
        let body = match xml[end..].find("</c:ser>") {
            Some(close) => &xml[end..end + close],
            None => &xml[end..],
        };
        let name = extract_first_inner(body, "c:tx")
            .map(|tx| {
                let cv = extract_element_texts(tx, "c:v", 10);
                if !cv.is_empty() {
                    cv.join(" ")
                } else {
                    extract_element_texts(tx, "a:t", 10).join(" ")
                }
            })
            .unwrap_or_default();
        let cats = extract_first_inner(body, "c:cat")
            .map(|cat| extract_element_texts(cat, "c:v", MAX_CHART_VALUES_SHOWN))
            .unwrap_or_default();
        let vals = extract_first_inner(body, "c:val")
            .map(|val| extract_element_texts(val, "c:v", MAX_CHART_VALUES_SHOWN))
            .unwrap_or_default();
        let mut desc = String::new();
        if !name.is_empty() {
            desc.push_str(&name);
        }
        if !cats.is_empty() {
            if !desc.is_empty() {
                desc.push(' ');
            }
            desc.push('[');
            desc.push_str(&cats.join(", "));
            desc.push(']');
        }
        if !vals.is_empty() {
            if !desc.is_empty() {
                desc.push_str(": ");
            }
            desc.push_str(&vals.join(", "));
        }
        if !desc.is_empty() {
            series.push(desc);
        }
    }
    ChartInfo { title, series }
}

fn parse_hyperlink_rels(xml: &str) -> BTreeMap<String, String> {
    let mut rels = BTreeMap::new();
    for (start, end) in element_tags(xml, "Relationship") {
        let tag = &xml[start..end];
        let is_hyperlink = attr_value(tag, "Type").is_some_and(|ty| ty.to_ascii_lowercase().ends_with("/hyperlink"));
        if !is_hyperlink {
            continue;
        }
        if let (Some(id), Some(target)) = (attr_value(tag, "Id"), attr_value(tag, "Target")) {
            let id = id.trim().to_string();
            let target = target.trim().to_string();
            if !id.is_empty() && !target.is_empty() {
                rels.insert(id, target);
            }
        }
    }
    rels
}

/// Finds every `<name ...>` opening tag (exact element name, not a longer one sharing the prefix),
/// returning `(tag_start, tag_end_exclusive)` byte ranges.
fn element_tags<'a>(xml: &'a str, name: &'a str) -> impl Iterator<Item = (usize, usize)> + 'a {
    let open = format!("<{name}");
    let mut cursor = 0usize;
    std::iter::from_fn(move || {
        while let Some(rel) = xml[cursor..].find(&open) {
            let start = cursor + rel;
            cursor = start + open.len();
            let next = xml.as_bytes().get(cursor).copied().unwrap_or(0);
            if !(next.is_ascii_whitespace() || next == b'>' || next == b'/') {
                continue;
            }
            let end = xml[start..].find('>').map(|e| start + e + 1)?;
            cursor = end;
            return Some((start, end));
        }
        None
    })
}

/// Comments with author, text and the "done" flag Word keeps in `commentsExtended.xml`, matched
/// through the `w14:paraId` of each comment's last paragraph.
fn parse_comments(comments_xml: &str, extended_xml: Option<&str>) -> Vec<Comment> {
    let mut done: HashSet<String> = HashSet::new();
    if let Some(extended) = extended_xml {
        for (start, end) in element_tags(extended, "w15:commentEx") {
            let tag = &extended[start..end];
            let finished = attr_value(tag, "w15:done").is_some_and(|v| v == "1" || v.eq_ignore_ascii_case("true"));
            if let (true, Some(id)) = (finished, attr_value(tag, "w15:paraId")) {
                done.insert(id.to_ascii_uppercase());
            }
        }
    }
    let mut comments = Vec::new();
    for (start, end) in element_tags(comments_xml, "w:comment") {
        let tag = &comments_xml[start..end];
        let author = attr_value(tag, "w:author").unwrap_or_default().trim().to_string();
        let body = if tag.ends_with("/>") {
            ""
        } else {
            match comments_xml[end..].find("</w:comment>") {
                Some(close) => &comments_xml[end..end + close],
                None => &comments_xml[end..],
            }
        };
        let paragraphs = parse_document_xml(body, &HashSet::new()).paragraphs;
        let text = paragraphs.iter().map(|p| p.text.as_str()).collect::<Vec<_>>().join(" ");
        let last_para = element_tags(body, "w:p")
            .filter_map(|(s, e)| attr_value(&body[s..e], "w14:paraId"))
            .last()
            .map(|id| id.to_ascii_uppercase());
        let resolved = last_para.is_some_and(|id| done.contains(&id));
        comments.push(Comment { author, text, resolved });
    }
    comments
}

fn attr_value(tag: &str, name: &str) -> Option<String> {
    let bytes = tag.as_bytes();
    let needle = name.as_bytes();
    let mut search = 0usize;
    while let Some(rel) = tag[search..].find(name) {
        let idx = search + rel;
        let boundary_ok = idx == 0 || bytes[idx - 1].is_ascii_whitespace() || bytes[idx - 1] == b'<';
        let after = idx + needle.len();
        search = after;
        if !boundary_ok || after >= bytes.len() {
            continue;
        }
        let mut cursor = after;
        while cursor < bytes.len() && bytes[cursor].is_ascii_whitespace() {
            cursor += 1;
        }
        if cursor >= bytes.len() || bytes[cursor] != b'=' {
            continue;
        }
        cursor += 1;
        while cursor < bytes.len() && bytes[cursor].is_ascii_whitespace() {
            cursor += 1;
        }
        if cursor >= bytes.len() {
            return None;
        }
        let quote = bytes[cursor];
        if quote != b'"' && quote != b'\'' {
            continue;
        }
        cursor += 1;
        let start = cursor;
        while cursor < bytes.len() && bytes[cursor] != quote {
            cursor += 1;
        }
        if cursor <= bytes.len() {
            let mut decoded = String::new();
            decode_xml_entities_into(&tag[start..cursor], &mut decoded);
            return Some(decoded);
        }
    }
    None
}

fn decode_xml_entities_into(input: &str, out: &mut String) {
    if !input.contains('&') {
        out.push_str(input);
        return;
    }
    let mut pos = 0usize;
    while let Some(rel) = input[pos..].find('&') {
        let amp = pos + rel;
        out.push_str(&input[pos..amp]);
        if let Some(semi_rel) = input[amp..].find(';') {
            let entity = &input[amp + 1..amp + semi_rel];
            match entity {
                "amp" => out.push('&'),
                "lt" => out.push('<'),
                "gt" => out.push('>'),
                "quot" => out.push('"'),
                "apos" => out.push('\''),
                _ if entity.starts_with("#x") || entity.starts_with("#X") => {
                    if let Some(ch) = u32::from_str_radix(&entity[2..], 16).ok().and_then(char::from_u32) {
                        out.push(ch);
                    }
                }
                _ if entity.starts_with('#') => {
                    if let Some(ch) = entity[1..].parse::<u32>().ok().and_then(char::from_u32) {
                        out.push(ch);
                    }
                }
                _ => {
                    out.push('&');
                    out.push_str(entity);
                    out.push(';');
                }
            }
            pos = amp + semi_rel + 1;
        } else {
            out.push('&');
            pos = amp + 1;
        }
    }
    out.push_str(&input[pos..]);
}

fn normalize_whitespace(text: &str) -> String {
    let mut out = String::with_capacity(text.len());
    let mut last_space = true;
    for ch in text.chars() {
        if ch.is_whitespace() || ch == '\u{00A0}' {
            if !last_space {
                out.push(' ');
                last_space = true;
            }
        } else {
            out.push(ch);
            last_space = false;
        }
    }
    while out.ends_with(' ') {
        out.pop();
    }
    out
}

fn truncate_chars(text: &str, max_chars: usize) -> String {
    let mut iter = text.chars();
    let collected: String = iter.by_ref().take(max_chars).collect();
    if iter.next().is_some() {
        format!("{collected}…")
    } else {
        collected
    }
}

// ---- Semantic paragraph diff & summary -------------------------------------------------------

#[derive(Clone, Copy, Debug, PartialEq, Eq)]
enum DiffOp {
    Equal(usize, usize),
    Delete(usize),
    Insert(usize),
}

pub fn summarize(old: Option<&DocContent>, new: &DocContent, bytes_identical: bool) -> DiffSummary {
    let Some(old) = old else {
        return summarize_initial(new);
    };
    if bytes_identical {
        return DiffSummary::unchanged_from_head();
    }

    let old_sections = assign_sections(&old.paragraphs);
    let new_sections = assign_sections(&new.paragraphs);

    let old_lines: Vec<&str> = old.paragraphs.iter().map(|p| p.text.as_str()).collect();
    let new_lines: Vec<&str> = new.paragraphs.iter().map(|p| p.text.as_str()).collect();
    let ops = diff_lines(&old_lines, &new_lines);

    let mut added_paragraphs = 0usize;
    let mut removed_paragraphs = 0usize;
    let mut modified_paragraphs = 0usize;
    let mut changed_sections: Vec<String> = Vec::new();
    let mut seen_sections: HashSet<String> = HashSet::new();
    let mut sections: Vec<SectionChange> = Vec::new();

    // Group contiguous delete/insert runs into hunks (plus location metadata for jump-to-change).
    struct HunkLoc<'a> {
        section: Option<String>,
        dels: Vec<(usize, &'a str)>,
        ins: Vec<(usize, &'a str)>,
        anchor: Option<String>,
        anchor_pos: Option<f64>,
    }
    let old_total = old_lines.len().max(1);
    let new_total = new_lines.len().max(1);
    let mut hunks_loc: Vec<HunkLoc<'_>> = Vec::new();
    let mut i = 0usize;
    while i < ops.len() {
        if matches!(ops[i], DiffOp::Equal(_, _)) {
            i += 1;
            continue;
        }
        let hunk_start = i;
        let mut dels: Vec<(usize, &str)> = Vec::new();
        let mut ins: Vec<(usize, &str)> = Vec::new();
        while i < ops.len() && !matches!(ops[i], DiffOp::Equal(_, _)) {
            match ops[i] {
                DiffOp::Delete(oi) => dels.push((oi, old_lines[oi])),
                DiffOp::Insert(ni) => ins.push((ni, new_lines[ni])),
                DiffOp::Equal(_, _) => unreachable!(),
            }
            i += 1;
        }
        let paired = dels.len().min(ins.len());
        modified_paragraphs += paired;
        removed_paragraphs += dels.len() - paired;
        added_paragraphs += ins.len() - paired;

        let section = ins
            .first()
            .and_then(|&(ni, _)| new_sections[ni].clone())
            .or_else(|| dels.first().and_then(|&(oi, _)| old_sections[oi].clone()));
        if let Some(sec) = &section {
            if seen_sections.insert(sec.clone()) && changed_sections.len() < MAX_SECTIONS_REPORTED {
                changed_sections.push(sec.clone());
            }
        }
        let title = section.clone().unwrap_or_else(leading_section);
        let index = match sections.iter().position(|s| s.title == title) {
            Some(index) => Some(index),
            None if sections.len() < MAX_SECTION_STATS => {
                sections.push(SectionChange { title, added: 0, removed: 0, modified: 0 });
                Some(sections.len() - 1)
            }
            None => None,
        };
        if let Some(stats) = index.map(|i| &mut sections[i]) {
            stats.modified += paired;
            stats.removed += dels.len() - paired;
            stats.added += ins.len() - paired;
        }
        let surviving_ni = if hunk_start > 0 {
            match ops[hunk_start - 1] {
                DiffOp::Equal(_, ni) => Some(ni),
                _ => None,
            }
        } else {
            ops.get(i).and_then(|op| match *op {
                DiffOp::Equal(_, ni) => Some(ni),
                _ => None,
            })
        };
        let anchor = surviving_ni.map(|ni| truncate_chars(new_lines[ni], MAX_PARAGRAPH_SNIPPET_CHARS));
        let anchor_pos = surviving_ni.map(|ni| ni as f64 / new_total as f64);
        hunks_loc.push(HunkLoc { section, dels, ins, anchor, anchor_pos });
    }
    let hunks: Vec<(Option<String>, Vec<&str>, Vec<&str>)> = hunks_loc
        .iter()
        .map(|h| (h.section.clone(), h.dels.iter().map(|&(_, s)| s).collect(), h.ins.iter().map(|&(_, s)| s).collect()))
        .collect();

    let mut old_to_new_para: Vec<Option<usize>> = vec![None; old.paragraphs.len()];
    for op in &ops {
        if let DiffOp::Equal(oi, ni) = *op {
            old_to_new_para[oi] = Some(ni);
        }
    }

    let media_diff = diff_media(old, new, &old_to_new_para);
    let media_added = media_diff.added;
    let media_removed = media_diff.removed;
    let media_modified = media_diff.modified;

    let tables_delta = new.tables as i64 - old.tables as i64;
    let comments_delta = new.comments.len() as i64 - old.comments.len() as i64;
    let equations_delta = new.equations as i64 - old.equations as i64;
    let comment_changes = compare_comments(&old.comments, &new.comments);
    let non_body = compare_non_body(old, new, &old_to_new_para);
    let empty_paragraphs_delta = new.empty_paragraphs as i64 - old.empty_paragraphs as i64;

    // Paragraphs with the same text whose formatting differs: (new index, changed keys).
    let formatted: Vec<(usize, Vec<&'static str>)> = ops
        .iter()
        .filter_map(|op| match *op {
            DiffOp::Equal(oi, ni) => Some((ni, changed_formats(&old.paragraphs[oi], &new.paragraphs[ni]))),
            _ => None,
        })
        .filter(|(_, keys)| !keys.is_empty())
        .collect();
    let formatting_changes = formatted.len();
    let format_labels: Vec<String> =
        FORMAT_KEYS.into_iter().filter(|key| formatted.iter().any(|(_, keys)| keys.contains(key))).map(format_label).collect();
    let label_separator = t!("diff.listSeparator");
    let labels_of = |keys: &[&'static str]| keys.iter().map(|key| format_label(key)).collect::<Vec<_>>().join(&label_separator);

    let has_semantic_change = added_paragraphs > 0
        || empty_paragraphs_delta != 0
        || removed_paragraphs > 0
        || modified_paragraphs > 0
        || media_added > 0
        || media_removed > 0
        || media_modified > 0
        || tables_delta != 0
        || comments_delta != 0
        || !comment_changes.is_empty()
        || equations_delta != 0
        || !non_body.is_empty();

    let metadata_only = !has_semantic_change && formatting_changes == 0 && old.layout_fingerprint == new.layout_fingerprint;
    let format_only = !has_semantic_change && !metadata_only;

    let base_stats = format_stats_line(
        modified_paragraphs,
        added_paragraphs,
        removed_paragraphs,
        media_added,
        media_removed,
        media_modified,
        tables_delta,
        equations_delta,
        &comment_changes,
    );
    let stats_line = join_non_empty([base_stats, non_body.stats_line.clone()], &t!("diff.separator"));
    let stats_line = with_layout_stats(stats_line, empty_paragraphs_delta, formatting_changes, &format_labels);
    let equations_stats_line = format_stats_line(
        0,
        0,
        0,
        0,
        0,
        0,
        0,
        equations_delta,
        &CommentChanges::default(),
    );

    let mut diff_text = if metadata_only {
        t!("diff.metadataOnly")
    } else if format_only {
        t!("diff.formatOnly")
    } else {
        build_diff_text(&changed_sections, &stats_line, &comment_changes, &hunks)
    };
    if !non_body.lines.is_empty() {
        diff_text.push_str("\n\n## ");
        diff_text.push_str(&t!("diff.nonBodyHeading"));
        let mut used = diff_text.chars().count();
        for (index, line) in non_body.lines.iter().enumerate() {
            used += line.chars().count() + 1;
            diff_text.push('\n');
            if used > MAX_DIFF_TEXT_CHARS {
                diff_text.push_str(&t!("diff.nonBodyOmitted", n = non_body.lines.len() - index));
                break;
            }
            diff_text.push_str(line);
        }
    }
    if formatting_changes > 0 {
        diff_text.push_str("\n\n## ");
        diff_text.push_str(&t!("diff.formatHeading"));
        let mut used = diff_text.chars().count();
        for (index, (ni, keys)) in formatted.iter().enumerate() {
            let text = truncate_chars(&new.paragraphs[*ni].text, MAX_COMMENT_SNIPPET_CHARS);
            let line = t!("diff.formatLine", labels = labels_of(keys), text);
            used += line.chars().count() + 1;
            diff_text.push('\n');
            if used > MAX_DIFF_TEXT_CHARS {
                diff_text.push_str(&t!("diff.hunksOmitted", n = formatting_changes - index));
                break;
            }
            diff_text.push_str(&line);
        }
    }

    let (suggested_subject, suggested_body) = if metadata_only {
        (t!("diff.metadataSubject"), t!("diff.metadataBody"))
    } else if format_only {
        let body = if formatting_changes > 0 { t!("diff.bodyStats", stats = stats_line) } else { t!("diff.formatBody") };
        (t!("diff.formatSubject"), body)
    } else {
        build_local_suggestion(
            &changed_sections,
            modified_paragraphs,
            added_paragraphs,
            removed_paragraphs,
            media_added,
            media_removed,
            media_modified,
            tables_delta,
            equations_delta,
            &comment_changes,
            &non_body,
            &hunks,
            &stats_line,
        )
    };

    let (blocks, omitted_blocks) = if metadata_only {
        (vec![DiffBlock::note(t!("diff.metadataOnly"))], 0)
    } else if format_only && formatting_changes == 0 {
        (vec![DiffBlock::note(t!("diff.formatOnly"))], 0)
    } else {
        let mut blocks = Vec::new();
        for hunk in &hunks_loc {
            let del_slice: Vec<(Option<f64>, &str)> = hunk
                .dels
                .iter()
                .map(|&(oi, s)| (hunk.anchor_pos.or(Some(oi as f64 / old_total as f64)), s))
                .collect();
            let ins_slice: Vec<(Option<f64>, &str)> = hunk
                .ins
                .iter()
                .map(|&(ni, s)| (Some(ni as f64 / new_total as f64), s))
                .collect();
            pair_hunk_into_blocks(&hunk.section, &del_slice, &ins_slice, hunk.anchor.as_deref(), &mut blocks);
        }
        for (ni, keys) in &formatted {
            let text = truncate_chars(&new.paragraphs[*ni].text, MAX_BLOCK_PARAGRAPH_CHARS);
            let position = Some(*ni as f64 / new_total as f64);
            let mut block = DiffBlock::single_at("formatted", new_sections[*ni].clone(), "eq", text, position, None);
            block.detail = Some(labels_of(keys));
            blocks.push(block);
        }
        append_comment_blocks(&comment_changes, &mut blocks);
        blocks.extend(media_diff.blocks);
        append_table_blocks(old, new, tables_delta, &old_to_new_para, &mut blocks);
        blocks.extend(non_body.blocks);
        if !blocks.is_empty() && !equations_stats_line.is_empty() {
            blocks.push(DiffBlock::note(equations_stats_line));
        }
        if empty_paragraphs_delta != 0 && !blocks.is_empty() {
            blocks.push(DiffBlock::note(with_layout_stats(String::new(), empty_paragraphs_delta, 0, &[])));
        }
        if blocks.is_empty() && !stats_line.is_empty() {
            blocks.push(DiffBlock::note(stats_line.to_string()));
        }
        let omitted = blocks.len().saturating_sub(MAX_UI_DIFF_BLOCKS);
        blocks.truncate(MAX_UI_DIFF_BLOCKS);
        (blocks, omitted)
    };

    DiffSummary {
        has_head: true,
        unchanged: false,
        format_only,
        metadata_only,
        empty_paragraphs_delta,
        formatting_changes,
        format_labels,
        added_paragraphs,
        removed_paragraphs,
        modified_paragraphs,
        media_added,
        media_removed,
        media_modified,
        tables_delta,
        comments_delta,
        equations_delta,
        changed_sections,
        sections,
        comments_added: comment_changes.added,
        comments_removed: comment_changes.removed,
        comments_resolved: comment_changes.resolved,
        blocks,
        omitted_blocks,
        diff_text,
        suggested_subject,
        suggested_body,
        non_body_stats: non_body.stats_line,
    }
}

fn surviving_anchor(
    old_para_idx: usize,
    old_to_new_para: &[Option<usize>],
    old_paragraphs: &[Paragraph],
    new_paragraphs: &[Paragraph],
) -> Option<String> {
    if new_paragraphs.is_empty() {
        return None;
    }
    if old_para_idx < old_to_new_para.len() {
        if let Some(ni) = old_to_new_para[old_para_idx] {
            return Some(truncate_chars(&new_paragraphs[ni].text, MAX_PARAGRAPH_SNIPPET_CHARS));
        }
    }
    let start = old_para_idx.min(old_to_new_para.len().saturating_sub(1));
    for offset in 1..=old_to_new_para.len() {
        if start >= offset {
            if let Some(ni) = old_to_new_para[start - offset] {
                return Some(truncate_chars(&new_paragraphs[ni].text, MAX_PARAGRAPH_SNIPPET_CHARS));
            }
        }
        if let Some(Some(ni)) = old_to_new_para.get(start + offset) {
            return Some(truncate_chars(&new_paragraphs[*ni].text, MAX_PARAGRAPH_SNIPPET_CHARS));
        }
    }
    old_paragraphs
        .get(old_para_idx.min(old_paragraphs.len().saturating_sub(1)))
        .map(|p| truncate_chars(&p.text, MAX_PARAGRAPH_SNIPPET_CHARS))
}

struct MediaDiff {
    added: usize,
    removed: usize,
    modified: usize,
    blocks: Vec<DiffBlock>,
}

fn body_images(doc: &DocContent) -> Vec<(u64, &MediaObject)> {
    doc.image_objects.iter().filter_map(|obj| doc.media.get(&obj.part).map(|&fp| (fp, obj))).collect()
}

// Reserve copies in aligned text paragraphs and pair standalone images with each
// other before falling back to page hints and document order.
fn match_body_images(
    old: &[(u64, &MediaObject)],
    new: &[(u64, &MediaObject)],
    old_to_new_para: &[Option<usize>],
) -> (Vec<bool>, Vec<bool>) {
    let mut matched_old = vec![false; old.len()];
    let mut matched_new = vec![false; new.len()];
    for (by_para, by_page) in [(true, true), (true, false), (false, true), (false, false)] {
        let mut candidates: HashMap<_, Vec<usize>> = HashMap::new();
        // Push in reverse so popping preserves document order for identical copies.
        for (i, &(fp, obj)) in old.iter().enumerate().rev() {
            if matched_old[i] || (by_page && obj.page.is_none()) {
                continue;
            }
            let para = if by_para && obj.in_text_paragraph {
                let Some(&Some(ni)) = old_to_new_para.get(obj.para_idx) else { continue };
                Some(ni)
            } else {
                None
            };
            let key = (fp, para, if by_page { obj.page } else { None });
            candidates.entry(key).or_default().push(i);
        }
        if candidates.is_empty() {
            continue;
        }
        for (i, &(fp, obj)) in new.iter().enumerate() {
            if matched_new[i] {
                continue;
            }
            let key = (fp, (by_para && obj.in_text_paragraph).then_some(obj.para_idx), if by_page { obj.page } else { None });
            if let Some(oi) = candidates.get_mut(&key).and_then(Vec::pop) {
                matched_old[oi] = true;
                matched_new[i] = true;
            }
        }
    }
    (matched_old, matched_new)
}

/// Matches body image occurrences and unreferenced media parts by content fingerprint plus
/// occurrence count, so `WordOpenXML` path renumbering never creates false-positive diffs while
/// pasted duplicate logos still produce separate jumpable cards.
fn diff_media(old: &DocContent, new: &DocContent, old_to_new_para: &[Option<usize>]) -> MediaDiff {
    let mut blocks = Vec::new();
    let mut added = 0usize;
    let mut removed = 0usize;
    let mut modified = 0usize;

    let old_all_fps: HashSet<u64> = old.media.values().copied().collect();
    let old_body = body_images(old);
    let new_body = body_images(new);
    let old_body_parts: HashSet<&str> = old_body.iter().map(|(_, obj)| obj.part.as_str()).collect();
    let new_body_parts: HashSet<&str> = new_body.iter().map(|(_, obj)| obj.part.as_str()).collect();
    let (mut matched_old, matched_new) = match_body_images(&old_body, &new_body, old_to_new_para);
    let mut by_part: HashMap<&str, Vec<usize>> = HashMap::new();
    for (i, &(_, obj)) in old_body.iter().enumerate().rev() {
        if !matched_old[i] {
            by_part.entry(&obj.part).or_default().push(i);
        }
    }
    let mut remaining = 0..old_body.len();

    // Unreferenced old media parts remain available for same-path in-place replacement pairing
    // when an image was added to the body XML referencing a previously unreferenced part path.
    let mut consumed_unref_old_parts: HashSet<&str> = HashSet::new();
    for (i, &(fp, obj)) in new_body.iter().enumerate() {
        if matched_new[i] {
            continue;
        }
        if old_all_fps.contains(&fp) {
            // Pasted extra copy of an already-existing image (same bytes, higher occurrence count).
            added += 1;
            blocks.push(DiffBlock::single_target(
                "added",
                obj.section.clone(),
                "ins",
                t!("diff.imageAdded", index = obj.index, name = obj.name),
                obj.position,
                obj.anchor.clone(),
                Some("image"),
                Some(obj.index),
                obj.page,
            ));
            continue;
        }
        // Brand-new bytes: pair with an unmatched removed body occurrence (preferring same part path).
        let paired_body = by_part.get(obj.part.as_str()).and_then(|indices| indices.last().copied())
            .or_else(|| remaining.find(|&oi| !matched_old[oi]));
        if let Some(oi) = paired_body {
            // Both paths choose the earliest unmatched occurrence of its part.
            by_part.get_mut(old_body[oi].1.part.as_str()).unwrap().pop();
            matched_old[oi] = true;
            modified += 1;
            blocks.push(DiffBlock::single_target(
                "modified",
                obj.section.clone(),
                "eq",
                t!("diff.imageReplaced", index = obj.index, name = obj.name),
                obj.position,
                obj.anchor.clone(),
                Some("image"),
                Some(obj.index),
                obj.page,
            ));
        } else if !old_body_parts.contains(obj.part.as_str())
            && !consumed_unref_old_parts.contains(obj.part.as_str())
            && old.media.get(&obj.part).is_some_and(|&old_fp| old_fp != fp)
        {
            consumed_unref_old_parts.insert(obj.part.as_str());
            modified += 1;
            blocks.push(DiffBlock::single_target(
                "modified",
                obj.section.clone(),
                "eq",
                t!("diff.imageReplaced", index = obj.index, name = obj.name),
                obj.position,
                obj.anchor.clone(),
                Some("image"),
                Some(obj.index),
                obj.page,
            ));
        } else {
            added += 1;
            blocks.push(DiffBlock::single_target(
                "added",
                obj.section.clone(),
                "ins",
                t!("diff.imageAdded", index = obj.index, name = obj.name),
                obj.position,
                obj.anchor.clone(),
                Some("image"),
                Some(obj.index),
                obj.page,
            ));
        }
    }

    for (i, &(_, obj)) in old_body.iter().enumerate() {
        if matched_old[i] {
            continue;
        }
        removed += 1;
        let anchor = surviving_anchor(obj.para_idx, old_to_new_para, &old.paragraphs, &new.paragraphs);
        blocks.push(DiffBlock::single_target(
            "removed",
            obj.section.clone(),
            "del",
            t!("diff.imageRemoved", index = obj.index, name = obj.name),
            obj.position,
            anchor,
            None,
            None,
            obj.page,
        ));
    }

    // Compare unreferenced `word/media/*` parts (e.g. header/footer images) by fingerprint multiset
    // so renumbering identical unreferenced parts produces zero diff.
    let unref_old: Vec<(&str, u64)> = old
        .media
        .iter()
        .filter(|(part, _)| !old_body_parts.contains(part.as_str()) && !consumed_unref_old_parts.contains(part.as_str()))
        .map(|(part, &fp)| (part.as_str(), fp))
        .collect();
    let unref_new: Vec<(&str, u64)> = new
        .media
        .iter()
        .filter(|(part, _)| !new_body_parts.contains(part.as_str()))
        .map(|(part, &fp)| (part.as_str(), fp))
        .collect();
    let mut new_unref_counts: HashMap<u64, usize> = HashMap::new();
    for &(_, fp) in &unref_new {
        *new_unref_counts.entry(fp).or_insert(0) += 1;
    }
    let mut old_unref_left: BTreeMap<&str, u64> = BTreeMap::new();
    let mut matched_unref_fps: HashMap<u64, usize> = HashMap::new();
    for &(part, fp) in &unref_old {
        if let Some(rem) = new_unref_counts.get_mut(&fp) {
            if *rem > 0 {
                *rem -= 1;
                *matched_unref_fps.entry(fp).or_insert(0) += 1;
                continue;
            }
        }
        old_unref_left.insert(part, fp);
    }
    let mut new_unref_left: BTreeMap<&str, u64> = BTreeMap::new();
    for &(part, fp) in &unref_new {
        if let Some(rem) = matched_unref_fps.get_mut(&fp) {
            if *rem > 0 {
                *rem -= 1;
                continue;
            }
        }
        new_unref_left.insert(part, fp);
    }
    let mut unref_modified = 0usize;
    let shared_unref_parts: Vec<&str> = old_unref_left.keys().copied().filter(|p| new_unref_left.contains_key(p)).collect();
    for part in shared_unref_parts {
        old_unref_left.remove(part);
        new_unref_left.remove(part);
        unref_modified += 1;
    }
    let unref_removed = old_unref_left.len();
    let unref_added = new_unref_left.len();

    added += unref_added;
    removed += unref_removed;
    modified += unref_modified;
    let unref_line = format_stats_line(0, 0, 0, unref_added, unref_removed, unref_modified, 0, 0, &CommentChanges::default());
    if !unref_line.is_empty() {
        blocks.push(DiffBlock::note(unref_line));
    }

    MediaDiff { added, removed, modified, blocks }
}

fn format_table_card(tbl: &TableObject) -> String {
    if tbl.in_textbox {
        if tbl.preview.is_empty() {
            t!("diff.textboxTableCard", rows = tbl.rows, cols = tbl.cols)
        } else {
            t!("diff.textboxTableCardPreview", rows = tbl.rows, cols = tbl.cols, preview = tbl.preview)
        }
    } else if tbl.preview.is_empty() {
        t!("diff.tableCard", index = tbl.index, rows = tbl.rows, cols = tbl.cols)
    } else {
        t!("diff.tableCardPreview", index = tbl.index, rows = tbl.rows, cols = tbl.cols, preview = tbl.preview)
    }
}

fn append_table_blocks(
    old: &DocContent,
    new: &DocContent,
    tables_delta: i64,
    old_to_new_para: &[Option<usize>],
    blocks: &mut Vec<DiffBlock>,
) {
    if tables_delta == 0 {
        return;
    }
    if tables_delta > 0 {
        let mut old_counts: HashMap<u64, usize> = HashMap::new();
        for tbl in &old.table_objects {
            *old_counts.entry(tbl.fingerprint).or_insert(0) += 1;
        }
        let mut emitted = 0usize;
        let limit = tables_delta as usize;
        for tbl in &new.table_objects {
            if emitted >= limit {
                break;
            }
            if let Some(rem) = old_counts.get_mut(&tbl.fingerprint) {
                if *rem > 0 {
                    *rem -= 1;
                    continue;
                }
            }
            let (target_type, target_index, anchor) = if tbl.in_textbox {
                let text_anchor = (!tbl.preview.is_empty()).then(|| tbl.preview.clone()).or_else(|| tbl.anchor.clone());
                (None, None, text_anchor)
            } else {
                (Some("table"), Some(tbl.index), tbl.anchor.clone())
            };
            blocks.push(DiffBlock::single_target(
                "added",
                tbl.section.clone(),
                "ins",
                format_table_card(tbl),
                tbl.position,
                anchor,
                target_type,
                target_index,
                tbl.page,
            ));
            emitted += 1;
        }
    } else {
        let mut new_counts: HashMap<u64, usize> = HashMap::new();
        for tbl in &new.table_objects {
            *new_counts.entry(tbl.fingerprint).or_insert(0) += 1;
        }
        let mut emitted = 0usize;
        let limit = (-tables_delta) as usize;
        for tbl in &old.table_objects {
            if emitted >= limit {
                break;
            }
            if let Some(rem) = new_counts.get_mut(&tbl.fingerprint) {
                if *rem > 0 {
                    *rem -= 1;
                    continue;
                }
            }
            let anchor = surviving_anchor(tbl.para_idx, old_to_new_para, &old.paragraphs, &new.paragraphs);
            blocks.push(DiffBlock::single_target(
                "removed",
                tbl.section.clone(),
                "del",
                format_table_card(tbl),
                tbl.position,
                anchor,
                None,
                None,
                tbl.page,
            ));
            emitted += 1;
        }
    }
}

#[derive(Clone, Default)]
struct NonBodyTarget {
    target_type: Option<&'static str>,
    target_index: Option<usize>,
    page: Option<usize>,
    position: Option<f64>,
    anchor: Option<String>,
}

impl NonBodyTarget {
    fn from_new_chart(obj: &MediaObject) -> Self {
        Self {
            target_type: Some("chart"),
            target_index: Some(obj.index),
            page: obj.page,
            position: obj.position,
            anchor: obj.anchor.clone(),
        }
    }

    fn from_removed_chart(obj: &MediaObject, anchor: Option<String>) -> Self {
        Self {
            target_type: None,
            target_index: None,
            page: obj.page,
            position: obj.position,
            anchor,
        }
    }
}

fn join_non_empty<const N: usize>(parts: [String; N], sep: &str) -> String {
    parts.into_iter().filter(|p| !p.is_empty()).collect::<Vec<_>>().join(sep)
}

#[derive(Default)]
struct NonBodyDiff {
    headers_footers: usize,
    notes: usize,
    charts: usize,
    hyperlinks: usize,
    fields: usize,
    structure: usize,
    stats_line: String,
    blocks: Vec<DiffBlock>,
    lines: Vec<String>,
}

impl NonBodyDiff {
    fn is_empty(&self) -> bool {
        self.headers_footers == 0
            && self.notes == 0
            && self.charts == 0
            && self.hyperlinks == 0
            && self.fields == 0
            && self.structure == 0
    }

    fn push_block(&mut self, block: DiffBlock, line: String) {
        if self.blocks.len() < MAX_NON_BODY_ITEMS * 4 {
            self.blocks.push(block);
        }
        if self.lines.len() < MAX_NON_BODY_ITEMS * 4 {
            self.lines.push(line);
        }
    }

    fn push_single(&mut self, kind: &'static str, section: &str, op: &'static str, text: String) {
        self.push_single_with_target(kind, section, op, text, &NonBodyTarget::default());
    }

    fn push_single_with_target(&mut self, kind: &'static str, section: &str, op: &'static str, text: String, target: &NonBodyTarget) {
        let prefix = match kind {
            "added" => "+",
            "removed" => "-",
            _ => "~",
        };
        let line = format!("{prefix} [{section}] {}", truncate_chars(&text, MAX_PARAGRAPH_SNIPPET_CHARS));
        self.push_block(
            DiffBlock::single_target(
                kind,
                Some(section.to_string()),
                op,
                truncate_chars(&text, MAX_BLOCK_PARAGRAPH_CHARS),
                target.position,
                target.anchor.clone(),
                target.target_type,
                target.target_index,
                target.page,
            ),
            line,
        );
    }

    fn push_modified(&mut self, section: &str, old_text: &str, new_text: &str) {
        self.push_modified_with_target(section, old_text, new_text, &NonBodyTarget::default());
    }

    fn push_modified_with_target(&mut self, section: &str, old_text: &str, new_text: &str, target: &NonBodyTarget) {
        let spans = inline_diff_spans(old_text, new_text);
        let line = format!(
            "~ [{section}] {} → {}",
            truncate_chars(old_text, 100),
            truncate_chars(new_text, 100)
        );
        self.push_block(
            DiffBlock {
                kind: "modified",
                detail: None,
                section: Some(section.to_string()),
                spans,
                position: target.position,
                anchor: target.anchor.clone(),
                comment_author: None,
                comment_text: None,
                target_type: target.target_type,
                target_index: target.target_index,
                page: target.page,
            },
            line,
        );
    }

    fn single_subject(&self) -> Option<String> {
        let kinds = [
            (self.headers_footers > 0, t!("diff.subjectHeadersFooters")),
            (self.charts > 0, t!("diff.subjectCharts")),
            (self.notes > 0, t!("diff.subjectNotes")),
            (self.hyperlinks > 0, t!("diff.subjectHyperlinks")),
            (self.fields > 0, t!("diff.subjectFields")),
            (self.structure > 0, t!("diff.subjectStructure")),
        ];
        let mut active = kinds.into_iter().filter(|(present, _)| *present);
        let (_, only) = active.next()?;
        if active.next().is_some() {
            None
        } else {
            Some(only)
        }
    }
}

fn short_part_name(path: &str) -> &str {
    let base = path.rsplit('/').next().unwrap_or(path);
    base.strip_suffix(".xml").unwrap_or(base)
}

fn diff_line_list(old_lines: &[String], new_lines: &[String], section: &str, out: &mut NonBodyDiff) -> usize {
    diff_line_list_with_target(old_lines, new_lines, section, None, &NonBodyTarget::default(), out)
}

fn diff_line_list_with_target(
    old_lines: &[String],
    new_lines: &[String],
    section: &str,
    chart_index: Option<usize>,
    target: &NonBodyTarget,
    out: &mut NonBodyDiff,
) -> usize {
    let prefix_text = |text: &str| match chart_index {
        Some(idx) => t!("diff.chartPrefixed", index = idx, text),
        None => text.to_string(),
    };
    let old_refs: Vec<&str> = old_lines.iter().map(String::as_str).collect();
    let new_refs: Vec<&str> = new_lines.iter().map(String::as_str).collect();
    let ops = diff_lines(&old_refs, &new_refs);
    let mut count = 0usize;
    let mut i = 0usize;
    while i < ops.len() {
        if matches!(ops[i], DiffOp::Equal(_, _)) {
            i += 1;
            continue;
        }
        let mut dels = Vec::new();
        let mut ins = Vec::new();
        while i < ops.len() && !matches!(ops[i], DiffOp::Equal(_, _)) {
            match ops[i] {
                DiffOp::Delete(oi) => dels.push(old_refs[oi]),
                DiffOp::Insert(ni) => ins.push(new_refs[ni]),
                DiffOp::Equal(_, _) => unreachable!(),
            }
            i += 1;
        }
        let paired = dels.len().min(ins.len());
        for k in 0..paired {
            out.push_modified_with_target(section, &prefix_text(dels[k]), &prefix_text(ins[k]), target);
            count += 1;
        }
        for line in &dels[paired..] {
            out.push_single_with_target("removed", section, "del", prefix_text(line), target);
            count += 1;
        }
        for line in &ins[paired..] {
            out.push_single_with_target("added", section, "ins", prefix_text(line), target);
            count += 1;
        }
    }
    count
}

fn diff_notes_map(old: &BTreeMap<String, String>, new: &BTreeMap<String, String>, is_endnote: bool, out: &mut NonBodyDiff) -> usize {
    let mut count = 0usize;
    let mut unmatched_old: Vec<(&str, &str)> = Vec::new();
    let mut unmatched_new: Vec<(&str, &str)> = Vec::new();
    let all_ids: BTreeSet<&str> = old.keys().chain(new.keys()).map(String::as_str).collect();
    for id in all_ids {
        match (old.get(id), new.get(id)) {
            (Some(o), Some(n)) if o == n => {}
            (Some(o), Some(n)) => {
                let sec = if is_endnote {
                    t!("diff.sectionEndnoteId", id)
                } else {
                    t!("diff.sectionFootnoteId", id)
                };
                out.push_modified(&sec, o, n);
                count += 1;
            }
            (Some(o), None) => unmatched_old.push((id, o.as_str())),
            (None, Some(n)) => unmatched_new.push((id, n.as_str())),
            (None, None) => {}
        }
    }
    // Cancel identical note texts whose IDs were renumbered on save.
    let mut new_remaining: HashMap<&str, usize> = HashMap::new();
    for &(_, text) in &unmatched_new {
        *new_remaining.entry(text).or_insert(0) += 1;
    }
    let mut final_old = Vec::new();
    let mut matched_texts: HashMap<&str, usize> = HashMap::new();
    for (id, text) in unmatched_old {
        if let Some(rem) = new_remaining.get_mut(text) {
            if *rem > 0 {
                *rem -= 1;
                *matched_texts.entry(text).or_insert(0) += 1;
                continue;
            }
        }
        final_old.push((id, text));
    }
    let mut final_new = Vec::new();
    for (id, text) in unmatched_new {
        if let Some(rem) = matched_texts.get_mut(text) {
            if *rem > 0 {
                *rem -= 1;
                continue;
            }
        }
        final_new.push((id, text));
    }
    let sec = if is_endnote { t!("diff.sectionEndnote") } else { t!("diff.sectionFootnote") };
    for (_, text) in final_old {
        out.push_single("removed", &sec, "del", text.to_string());
        count += 1;
    }
    for (_, text) in final_new {
        out.push_single("added", &sec, "ins", text.to_string());
        count += 1;
    }
    count
}

fn diff_multiset_paired(old_items: &[String], new_items: &[String], prefix: &str, section: &str, out: &mut NonBodyDiff) -> usize {
    let mut new_counts: HashMap<&str, usize> = HashMap::new();
    for item in new_items {
        *new_counts.entry(item.as_str()).or_insert(0) += 1;
    }
    let mut old_left = Vec::new();
    let mut old_seen: HashMap<&str, usize> = HashMap::new();
    for item in old_items {
        if let Some(rem) = new_counts.get_mut(item.as_str()) {
            if *rem > 0 {
                *rem -= 1;
                *old_seen.entry(item.as_str()).or_insert(0) += 1;
                continue;
            }
        }
        old_left.push(item.as_str());
    }
    let mut new_left = Vec::new();
    for item in new_items {
        if let Some(rem) = old_seen.get_mut(item.as_str()) {
            if *rem > 0 {
                *rem -= 1;
                continue;
            }
        }
        new_left.push(item.as_str());
    }
    let mut count = 0usize;
    let paired = old_left.len().min(new_left.len());
    for k in 0..paired {
        out.push_modified(section, &format!("{prefix}{}", old_left[k]), &format!("{prefix}{}", new_left[k]));
        count += 1;
    }
    for item in &old_left[paired..] {
        out.push_single("removed", section, "del", format!("{prefix}{item}"));
        count += 1;
    }
    for item in &new_left[paired..] {
        out.push_single("added", section, "ins", format!("{prefix}{item}"));
        count += 1;
    }
    count
}

fn compare_non_body(old: &DocContent, new: &DocContent, old_to_new_para: &[Option<usize>]) -> NonBodyDiff {
    let mut out = NonBodyDiff::default();

    // 1. Headers & footers
    for (old_map, new_map, is_footer) in [(&old.headers, &new.headers, false), (&old.footers, &new.footers, true)] {
        let keys: BTreeSet<&str> = old_map.keys().chain(new_map.keys()).map(String::as_str).collect();
        for key in keys {
            let empty = Vec::new();
            let o = old_map.get(key).unwrap_or(&empty);
            let n = new_map.get(key).unwrap_or(&empty);
            if o == n {
                continue;
            }
            let name = short_part_name(key);
            let sec = if is_footer { t!("diff.sectionFooter", name) } else { t!("diff.sectionHeader", name) };
            out.headers_footers += diff_line_list(o, n, &sec, &mut out);
        }
    }

    // 2. Footnotes & endnotes
    out.notes += diff_notes_map(&old.footnotes, &new.footnotes, false, &mut out);
    out.notes += diff_notes_map(&old.endnotes, &new.endnotes, true, &mut out);

    // 3. Charts & embedded workbooks
    let chart_keys: BTreeSet<&str> = old.charts.keys().chain(new.charts.keys()).map(String::as_str).collect();
    for key in chart_keys {
        let new_obj = new.chart_objects.iter().find(|c| c.part == key);
        let old_obj = old.chart_objects.iter().find(|c| c.part == key);
        let short = short_part_name(key);
        let chart_index = new_obj.or(old_obj).map(|c| c.index);
        let sec = match chart_index {
            Some(index) => t!("diff.sectionChartIndexed", index, name = short),
            None => t!("diff.sectionChart", name = short),
        };
        let prefix_chart = |text: String| match chart_index {
            Some(index) => t!("diff.chartPrefixed", index, text),
            None => text,
        };
        match (old.charts.get(key), new.charts.get(key)) {
            (Some(o), Some(n)) => {
                let target = new_obj.map(NonBodyTarget::from_new_chart).unwrap_or_default();
                if o.title != n.title {
                    let old_t = if o.title.is_empty() { String::new() } else { t!("diff.chartTitlePrefix", title = o.title) };
                    let new_t = if n.title.is_empty() { String::new() } else { t!("diff.chartTitlePrefix", title = n.title) };
                    if old_t.is_empty() {
                        out.push_single_with_target("added", &sec, "ins", prefix_chart(new_t), &target);
                    } else if new_t.is_empty() {
                        out.push_single_with_target("removed", &sec, "del", prefix_chart(old_t), &target);
                    } else {
                        out.push_modified_with_target(&sec, &prefix_chart(old_t), &prefix_chart(new_t), &target);
                    }
                    out.charts += 1;
                }
                if o.series != n.series {
                    out.charts += diff_line_list_with_target(&o.series, &n.series, &sec, chart_index, &target, &mut out);
                }
            }
            (None, Some(n)) => {
                let target = new_obj.map(NonBodyTarget::from_new_chart).unwrap_or_default();
                let mut desc = Vec::new();
                if !n.title.is_empty() {
                    desc.push(t!("diff.chartTitlePrefix", title = n.title));
                }
                desc.extend(n.series.iter().cloned());
                out.push_single_with_target("added", &sec, "ins", prefix_chart(desc.join(" · ")), &target);
                out.charts += 1;
            }
            (Some(o), None) => {
                let target = old_obj
                    .map(|c| {
                        let anchor = surviving_anchor(c.para_idx, old_to_new_para, &old.paragraphs, &new.paragraphs);
                        NonBodyTarget::from_removed_chart(c, anchor)
                    })
                    .unwrap_or_default();
                let mut desc = Vec::new();
                if !o.title.is_empty() {
                    desc.push(t!("diff.chartTitlePrefix", title = o.title));
                }
                desc.extend(o.series.iter().cloned());
                out.push_single_with_target("removed", &sec, "del", prefix_chart(desc.join(" · ")), &target);
                out.charts += 1;
            }
            (None, None) => {}
        }
    }
    let emb_keys: BTreeSet<&str> = old.embeddings.keys().chain(new.embeddings.keys()).map(String::as_str).collect();
    for key in emb_keys {
        let file = key.rsplit('/').next().unwrap_or(key);
        let owner_chart = new.chart_embeddings.get(key).or_else(|| old.chart_embeddings.get(key));
        let new_obj = owner_chart.and_then(|part| new.chart_objects.iter().find(|c| c.part == *part));
        let old_obj = owner_chart.and_then(|part| old.chart_objects.iter().find(|c| c.part == *part));
        let chart_index = new_obj.or(old_obj).map(|c| c.index);
        let sec = match chart_index {
            Some(index) => t!("diff.sectionChartIndexed", index, name = file),
            None => t!("diff.sectionChart", name = file),
        };
        let prefix_chart = |text: String| match chart_index {
            Some(index) => t!("diff.chartPrefixed", index, text),
            None => text,
        };
        match (old.embeddings.get(key), new.embeddings.get(key)) {
            (Some(o), Some(n)) if o != n => {
                let (kind, target) = match new_obj {
                    Some(obj) => ("modified", NonBodyTarget::from_new_chart(obj)),
                    None => ("note", NonBodyTarget::default()),
                };
                out.push_single_with_target(kind, &sec, "eq", prefix_chart(t!("diff.embeddingModified", name = file)), &target);
                out.charts += 1;
            }
            (None, Some(_)) => {
                let target = new_obj.map(NonBodyTarget::from_new_chart).unwrap_or_default();
                out.push_single_with_target("added", &sec, "ins", prefix_chart(t!("diff.embeddingAdded", name = file)), &target);
                out.charts += 1;
            }
            (Some(_), None) => {
                let target = old_obj
                    .map(|c| {
                        let anchor = surviving_anchor(c.para_idx, old_to_new_para, &old.paragraphs, &new.paragraphs);
                        NonBodyTarget::from_removed_chart(c, anchor)
                    })
                    .unwrap_or_default();
                out.push_single_with_target("removed", &sec, "del", prefix_chart(t!("diff.embeddingRemoved", name = file)), &target);
                out.charts += 1;
            }
            _ => {}
        }
    }

    // 4. Hyperlink relationship targets & internal anchors
    let link_sec = t!("diff.sectionHyperlink");
    let rel_parts: BTreeSet<&str> = old.hyperlink_rels.keys().chain(new.hyperlink_rels.keys()).map(String::as_str).collect();
    for part in rel_parts {
        let empty = BTreeMap::new();
        let o_map = old.hyperlink_rels.get(part).unwrap_or(&empty);
        let n_map = new.hyperlink_rels.get(part).unwrap_or(&empty);
        if o_map == n_map {
            continue;
        }
        // First compare targets as multisets so pure rId renumbering does not produce noise.
        let mut old_unmatched: BTreeMap<&str, &str> = BTreeMap::new();
        let mut new_unmatched: BTreeMap<&str, &str> = BTreeMap::new();
        let mut new_target_counts: HashMap<&str, usize> = HashMap::new();
        for target in n_map.values() {
            *new_target_counts.entry(target.as_str()).or_insert(0) += 1;
        }
        let mut matched_targets: HashMap<&str, usize> = HashMap::new();
        for (id, target) in o_map {
            if let Some(rem) = new_target_counts.get_mut(target.as_str()) {
                if *rem > 0 {
                    *rem -= 1;
                    *matched_targets.entry(target.as_str()).or_insert(0) += 1;
                    continue;
                }
            }
            old_unmatched.insert(id.as_str(), target.as_str());
        }
        for (id, target) in n_map {
            if let Some(rem) = matched_targets.get_mut(target.as_str()) {
                if *rem > 0 {
                    *rem -= 1;
                    continue;
                }
            }
            new_unmatched.insert(id.as_str(), target.as_str());
        }
        // Pair matching rIds first, then remaining removed/added targets.
        let shared_ids: Vec<&str> = old_unmatched.keys().copied().filter(|id| new_unmatched.contains_key(id)).collect();
        for id in shared_ids {
            if let (Some(o_target), Some(n_target)) = (old_unmatched.remove(id), new_unmatched.remove(id)) {
                out.push_modified(&link_sec, o_target, n_target);
                out.hyperlinks += 1;
            }
        }
        let rem_old: Vec<String> = old_unmatched.into_values().map(str::to_string).collect();
        let rem_new: Vec<String> = new_unmatched.into_values().map(str::to_string).collect();
        out.hyperlinks += diff_multiset_paired(&rem_old, &rem_new, "", &link_sec, &mut out);
    }
    if old.structural.hyperlink_anchors != new.structural.hyperlink_anchors {
        out.hyperlinks += diff_multiset_paired(
            &old.structural.hyperlink_anchors,
            &new.structural.hyperlink_anchors,
            "#",
            &link_sec,
            &mut out,
        );
    }

    // 5. Cross-reference & HYPERLINK field instructions
    if old.structural.field_instructions != new.structural.field_instructions {
        let field_sec = t!("diff.sectionField");
        out.fields += diff_multiset_paired(
            &old.structural.field_instructions,
            &new.structural.field_instructions,
            "",
            &field_sec,
            &mut out,
        );
    }

    // 6. Page breaks, section breaks / orientation / columns, non-_GoBack bookmarks
    let struct_sec = t!("diff.sectionStructure");
    if old.structural.page_breaks != new.structural.page_breaks {
        let delta = new.structural.page_breaks as i64 - old.structural.page_breaks as i64;
        let msg = if delta > 0 {
            t!("diff.pageBreaksAdded", n = delta)
        } else {
            t!("diff.pageBreaksRemoved", n = -delta)
        };
        out.push_single("note", &struct_sec, "eq", msg);
        out.structure += 1;
    }
    if old.structural.sections.len() != new.structural.sections.len() {
        out.push_single(
            "note",
            &struct_sec,
            "eq",
            t!("diff.sectionCountChanged", old = old.structural.sections.len(), new = new.structural.sections.len()),
        );
        out.structure += 1;
    }
    let orient_label = |orient: &str| {
        if orient == "landscape" { t!("diff.orientLandscape") } else { t!("diff.orientPortrait") }
    };
    for idx in 0..old.structural.sections.len().min(new.structural.sections.len()) {
        let o = &old.structural.sections[idx];
        let n = &new.structural.sections[idx];
        if o.orient != n.orient {
            out.push_single(
                "note",
                &struct_sec,
                "eq",
                t!("diff.sectionOrientChanged", index = idx + 1, old = orient_label(&o.orient), new = orient_label(&n.orient)),
            );
            out.structure += 1;
        }
        if o.cols != n.cols {
            out.push_single(
                "note",
                &struct_sec,
                "eq",
                t!("diff.sectionColsChanged", index = idx + 1, old = o.cols, new = n.cols),
            );
            out.structure += 1;
        }
    }
    let bm_removed: Vec<&str> = old.structural.bookmarks.difference(&new.structural.bookmarks).map(String::as_str).collect();
    let bm_added: Vec<&str> = new.structural.bookmarks.difference(&old.structural.bookmarks).map(String::as_str).collect();
    if bm_removed.len() == 1 && bm_added.len() == 1 {
        out.push_modified(&struct_sec, bm_removed[0], bm_added[0]);
        out.structure += 1;
    } else {
        for name in bm_removed {
            out.push_single("removed", &struct_sec, "del", t!("diff.bookmarkRemoved", name));
            out.structure += 1;
        }
        for name in bm_added {
            out.push_single("added", &struct_sec, "ins", t!("diff.bookmarkAdded", name));
            out.structure += 1;
        }
    }

    let mut stat_parts = Vec::new();
    if out.headers_footers > 0 {
        stat_parts.push(t!("diff.statHeadersFooters", n = out.headers_footers));
    }
    if out.notes > 0 {
        stat_parts.push(t!("diff.statNotes", n = out.notes));
    }
    if out.charts > 0 {
        stat_parts.push(t!("diff.statCharts", n = out.charts));
    }
    if out.hyperlinks > 0 {
        stat_parts.push(t!("diff.statHyperlinks", n = out.hyperlinks));
    }
    if out.fields > 0 {
        stat_parts.push(t!("diff.statFields", n = out.fields));
    }
    if out.structure > 0 {
        stat_parts.push(t!("diff.statStructure", n = out.structure));
    }
    out.stats_line = stat_parts.join(&t!("diff.separator"));
    out
}

#[derive(Default)]
struct CommentChanges {
    added: Vec<CommentChange>,
    removed: Vec<CommentChange>,
    resolved: Vec<CommentChange>,
}

impl CommentChanges {
    fn is_empty(&self) -> bool {
        self.added.is_empty() && self.removed.is_empty() && self.resolved.is_empty()
    }
}

fn comment_change(comment: &Comment) -> CommentChange {
    CommentChange { author: comment.author.clone(), text: truncate_chars(&comment.text, MAX_COMMENT_SNIPPET_CHARS) }
}

/// Matches comments by author and text (ids are renumbered whenever Word saves), so an edited
/// comment shows up as one removed and one added.
fn compare_comments(old: &[Comment], new: &[Comment]) -> CommentChanges {
    let mut remaining: HashMap<(&str, &str), Vec<bool>> = HashMap::new();
    for comment in old {
        remaining.entry((comment.author.as_str(), comment.text.as_str())).or_default().push(comment.resolved);
    }
    let mut changes = CommentChanges::default();
    for comment in new {
        let key = (comment.author.as_str(), comment.text.as_str());
        let matched = remaining.get_mut(&key).and_then(|flags| {
            // Prefer pairing with an old comment in the same state, so a resolve is not misread.
            let at = flags.iter().position(|&r| r == comment.resolved).unwrap_or(0);
            (!flags.is_empty()).then(|| flags.remove(at))
        });
        match matched {
            None => changes.added.push(comment_change(comment)),
            Some(was_resolved) if comment.resolved && !was_resolved => changes.resolved.push(comment_change(comment)),
            Some(_) => {}
        }
    }
    for comment in old {
        let key = (comment.author.as_str(), comment.text.as_str());
        if let Some(flags) = remaining.get_mut(&key) {
            if flags.pop().is_some() {
                changes.removed.push(comment_change(comment));
            }
        }
    }
    for list in [&mut changes.added, &mut changes.removed, &mut changes.resolved] {
        list.truncate(MAX_COMMENTS_REPORTED);
    }
    changes
}

fn summarize_initial(doc: &DocContent) -> DiffSummary {
    let headings: Vec<String> = doc
        .paragraphs
        .iter()
        .filter(|p| p.heading)
        .map(|p| truncate_chars(&p.text, 36))
        .take(10)
        .collect();

    let mut diff_text = String::new();
    diff_text.push_str(&t!("diff.initialHeader"));
    diff_text.push('\n');
    diff_text.push_str(&t!(
        "diff.initialStats",
        paragraphs = doc.paragraphs.len(),
        pictures = doc.media.len(),
        tables = doc.tables,
        equations = doc.equations,
        comments = doc.comments.len()
    ));
    diff_text.push('\n');
    if !headings.is_empty() {
        diff_text.push_str(&t!("diff.outline"));
        diff_text.push('\n');
        for h in &headings {
            diff_text.push_str("- ");
            diff_text.push_str(h);
            diff_text.push('\n');
        }
    }
    diff_text.push_str(&t!("diff.excerpt"));
    diff_text.push('\n');
    let mut used = diff_text.chars().count();
    for para in doc.paragraphs.iter().take(16) {
        let snippet = truncate_chars(&para.text, MAX_PARAGRAPH_SNIPPET_CHARS);
        let line = if para.heading { format!("## {snippet}\n") } else { format!("{snippet}\n") };
        let line_chars = line.chars().count();
        if used + line_chars > MAX_DIFF_TEXT_CHARS {
            diff_text.push_str(&t!("diff.excerptOmitted"));
            break;
        }
        diff_text.push_str(&line);
        used += line_chars;
    }

    let suggested_subject = t!("diff.initialSubject");
    let list_separator = t!("diff.listSeparator");
    let excerpt_separator = t!("diff.excerptSeparator");
    let mut body_parts = Vec::new();
    if headings.len() == 1 {
        body_parts.push(t!("diff.topic", topic = headings[0]));
    } else if headings.len() > 1 {
        let outline: Vec<&str> = headings.iter().take(6).map(String::as_str).collect();
        body_parts.push(t!("diff.mainSections", sections = outline.join(&list_separator)));
    }

    let excerpts: Vec<String> = doc
        .paragraphs
        .iter()
        .filter(|p| !p.heading)
        .map(|p| truncate_chars(&p.text, 68))
        .take(3)
        .collect();
    if !excerpts.is_empty() {
        body_parts.push(t!("diff.contentSummary", summary = truncate_chars(&excerpts.join(&excerpt_separator), 180)));
    } else if headings.is_empty() && !doc.paragraphs.is_empty() {
        let fallback: Vec<String> = doc.paragraphs.iter().map(|p| truncate_chars(&p.text, 68)).take(2).collect();
        body_parts.push(t!("diff.contentSummary", summary = truncate_chars(&fallback.join(&excerpt_separator), 180)));
    }

    if doc.paragraphs.is_empty() && doc.media.is_empty() && doc.tables == 0 && doc.equations == 0 && doc.comments.is_empty() {
        body_parts.push(t!("diff.blankInitial"));
    } else {
        let mut counts = vec![t!("diff.countParagraphs", n = doc.paragraphs.len())];
        if !doc.media.is_empty() {
            counts.push(t!("diff.countPictures", n = doc.media.len()));
        }
        if doc.tables > 0 {
            counts.push(t!("diff.countTables", n = doc.tables));
        }
        if doc.equations > 0 {
            counts.push(t!("diff.countEquations", n = doc.equations));
        }
        if !doc.comments.is_empty() {
            counts.push(t!("diff.countComments", n = doc.comments.len()));
        }
        body_parts.push(t!("diff.overview", counts = counts.join(&list_separator)));
    }

    let (blocks, omitted_blocks) = build_initial_blocks(doc);

    DiffSummary {
        has_head: false,
        unchanged: false,
        format_only: false,
        metadata_only: false,
        empty_paragraphs_delta: 0,
        formatting_changes: 0,
        format_labels: Vec::new(),
        added_paragraphs: doc.paragraphs.len(),
        removed_paragraphs: 0,
        modified_paragraphs: 0,
        media_added: doc.media.len(),
        media_removed: 0,
        media_modified: 0,
        tables_delta: doc.tables as i64,
        comments_delta: doc.comments.len() as i64,
        equations_delta: doc.equations as i64,
        changed_sections: headings.into_iter().take(MAX_SECTIONS_REPORTED).collect(),
        sections: Vec::new(),
        comments_added: doc.comments.iter().take(MAX_COMMENTS_REPORTED).map(comment_change).collect(),
        comments_removed: Vec::new(),
        comments_resolved: Vec::new(),
        blocks,
        omitted_blocks,
        diff_text: diff_text.trim_end().to_string(),
        suggested_subject,
        suggested_body: body_parts.join("\n"),
        non_body_stats: String::new(),
    }
}

fn assign_sections(paragraphs: &[Paragraph]) -> Vec<Option<String>> {
    let mut current: Option<String> = None;
    let mut result = Vec::with_capacity(paragraphs.len());
    for para in paragraphs {
        if para.heading {
            current = Some(truncate_chars(&para.text, 32));
        }
        result.push(current.clone());
    }
    result
}

#[allow(clippy::too_many_arguments)]
fn format_stats_line(
    modified: usize,
    added: usize,
    removed: usize,
    media_added: usize,
    media_removed: usize,
    media_modified: usize,
    tables_delta: i64,
    equations_delta: i64,
    comments: &CommentChanges,
) -> String {
    let mut parts = Vec::new();
    if modified == 1 {
        parts.push(t!("diff.statModifiedOne"));
    } else if modified > 1 {
        parts.push(t!("diff.statModified", n = modified));
    }
    if added > 0 {
        parts.push(t!("diff.statAdded", n = added));
    }
    if removed > 0 {
        parts.push(t!("diff.statRemoved", n = removed));
    }
    if media_added > 0 {
        parts.push(t!("diff.statPicturesAdded", n = media_added));
    }
    if media_removed > 0 {
        parts.push(t!("diff.statPicturesRemoved", n = media_removed));
    }
    if media_modified > 0 {
        parts.push(t!("diff.statPicturesReplaced", n = media_modified));
    }
    if tables_delta > 0 {
        parts.push(t!("diff.statTablesAdded", n = tables_delta));
    } else if tables_delta < 0 {
        parts.push(t!("diff.statTablesRemoved", n = -tables_delta));
    }
    if equations_delta > 0 {
        parts.push(t!("diff.statEquationsAdded", n = equations_delta));
    } else if equations_delta < 0 {
        parts.push(t!("diff.statEquationsRemoved", n = -equations_delta));
    }
    if !comments.added.is_empty() {
        parts.push(t!("diff.statCommentsAdded", n = comments.added.len()));
    }
    if !comments.resolved.is_empty() {
        parts.push(t!("diff.statCommentsResolved", n = comments.resolved.len()));
    }
    if !comments.removed.is_empty() {
        parts.push(t!("diff.statCommentsRemoved", n = comments.removed.len()));
    }
    parts.join(&t!("diff.separator"))
}

/// Appends blank-paragraph and formatting counts to a [`format_stats_line`] result.
fn with_layout_stats(stats: String, empty_delta: i64, formatted: usize, labels: &[String]) -> String {
    let mut parts = Vec::new();
    if !stats.is_empty() {
        parts.push(stats);
    }
    if empty_delta > 0 {
        parts.push(t!("diff.statEmptyAdded", n = empty_delta));
    } else if empty_delta < 0 {
        parts.push(t!("diff.statEmptyRemoved", n = -empty_delta));
    }
    if formatted > 0 {
        parts.push(t!("diff.statFormatted", n = formatted, labels = labels.join(&t!("diff.listSeparator"))));
    }
    parts.join(&t!("diff.separator"))
}

/// Lists comment changes as `+ author: text` (added), `✓` (resolved) and `- ` (removed).
fn comment_lines(comments: &CommentChanges) -> String {
    let mut out = String::new();
    let anonymous = t!("diff.anonymous");
    for (mark, list) in [("+", &comments.added), ("✓", &comments.resolved), ("-", &comments.removed)] {
        for change in list.iter().take(8) {
            let author = if change.author.is_empty() { anonymous.as_str() } else { change.author.as_str() };
            out.push_str(&t!("diff.commentLine", mark, author, text = change.text));
            out.push('\n');
        }
    }
    out
}

fn build_diff_text(
    changed_sections: &[String],
    stats_line: &str,
    comments: &CommentChanges,
    hunks: &[(Option<String>, Vec<&str>, Vec<&str>)],
) -> String {
    let mut out = String::new();
    if !stats_line.is_empty() {
        out.push_str(&t!("diff.statsLabel", stats = stats_line));
        out.push('\n');
    }
    if !changed_sections.is_empty() {
        out.push_str(&t!("diff.sectionsLabel", sections = changed_sections.join(&t!("diff.listSeparator"))));
        out.push('\n');
    }
    if !comments.is_empty() {
        out.push_str("\n## ");
        out.push_str(&t!("diff.commentsHeading"));
        out.push('\n');
        out.push_str(&comment_lines(comments));
    }
    let mut used = out.chars().count();
    let mut last_section: Option<&str> = None;
    let mut omitted = 0usize;

    for (index, (section, dels, ins)) in hunks.iter().enumerate() {
        let mut block = String::new();
        if section.as_deref() != last_section {
            if let Some(sec) = section.as_deref() {
                block.push_str("\n## ");
                block.push_str(sec);
                block.push('\n');
            }
            last_section = section.as_deref();
        }
        for line in dels {
            block.push_str("- ");
            block.push_str(&truncate_chars(line, MAX_PARAGRAPH_SNIPPET_CHARS));
            block.push('\n');
        }
        for line in ins {
            block.push_str("+ ");
            block.push_str(&truncate_chars(line, MAX_PARAGRAPH_SNIPPET_CHARS));
            block.push('\n');
        }
        let block_chars = block.chars().count();
        if used + block_chars > MAX_DIFF_TEXT_CHARS {
            omitted = hunks.len() - index;
            break;
        }
        out.push_str(&block);
        used += block_chars;
    }
    if omitted > 0 {
        out.push('\n');
        out.push_str(&t!("diff.hunksOmitted", n = omitted));
    }
    out.trim().to_string()
}

#[allow(clippy::too_many_arguments)]
fn build_local_suggestion(
    changed_sections: &[String],
    modified: usize,
    added: usize,
    removed: usize,
    media_added: usize,
    media_removed: usize,
    media_modified: usize,
    tables_delta: i64,
    equations_delta: i64,
    comments: &CommentChanges,
    non_body: &NonBodyDiff,
    hunks: &[(Option<String>, Vec<&str>, Vec<&str>)],
    stats_line: &str,
) -> (String, String) {
    let verb = if added > 0 && modified == 0 && removed == 0 {
        t!("diff.verbAdd")
    } else if removed > 0 && modified == 0 && added == 0 {
        t!("diff.verbTrim")
    } else {
        t!("diff.verbUpdate")
    };
    let separator = t!("diff.separator");

    let subject = if !changed_sections.is_empty() {
        let shown = match changed_sections {
            [only] => t!("diff.oneSection", name = truncate_chars(only, 14)),
            [first, second, ..] => t!("diff.twoSections", first = truncate_chars(first, 14), second = truncate_chars(second, 14)),
            [] => String::new(),
        };
        let suffix = if changed_sections.len() > 2 {
            t!("diff.moreSections", n = changed_sections.len())
        } else {
            String::new()
        };
        let extra = if media_added > 0 && modified == 0 && added == 0 {
            t!("diff.picturesAddedNote", n = media_added)
        } else {
            String::new()
        };
        format!("{}{suffix}{extra}", t!("diff.sectionSubject", verb, sections = shown))
    } else if modified == 0 && added == 0 && removed == 0 {
        if media_added > 0 || media_removed > 0 || media_modified > 0 {
            t!("diff.subjectPictures")
        } else if !comments.is_empty() {
            let mut parts = Vec::new();
            if !comments.added.is_empty() {
                parts.push(t!("diff.commentsAddedShort", n = comments.added.len()));
            }
            if !comments.resolved.is_empty() {
                parts.push(t!("diff.commentsResolvedShort", n = comments.resolved.len()));
            }
            if !comments.removed.is_empty() {
                parts.push(t!("diff.commentsRemovedShort", n = comments.removed.len()));
            }
            t!("diff.subjectComments", parts = parts.join(&separator))
        } else if tables_delta != 0 {
            t!("diff.subjectTables")
        } else if equations_delta != 0 {
            t!("diff.subjectEquations")
        } else if let Some(subject) = non_body.single_subject() {
            subject
        } else if !non_body.is_empty() && !stats_line.is_empty() {
            t!("diff.subjectStats", stats = stats_line)
        } else {
            t!("diff.subjectContent")
        }
    } else if let Some(first_added) = hunks.iter().find_map(|(_, _, ins)| ins.first().copied()) {
        if modified + added + removed <= 2 {
            t!("diff.subjectFirstAdded", verb, text = truncate_chars(first_added, 24))
        } else {
            t!("diff.subjectStats", stats = stats_line)
        }
    } else {
        t!("diff.subjectStats", stats = stats_line)
    };

    let mut body = Vec::new();
    if !changed_sections.is_empty() {
        body.push(t!("diff.bodySections", sections = changed_sections.join(&t!("diff.listSeparator"))));
    }
    if !stats_line.is_empty() {
        body.push(t!("diff.bodyStats", stats = stats_line));
    }
    if let Some(first) = comments.resolved.first().or_else(|| comments.added.first()) {
        let text = truncate_chars(&first.text, 40);
        body.push(if comments.resolved.is_empty() { t!("diff.bodyCommentAdded", text) } else { t!("diff.bodyCommentResolved", text) });
    }
    (truncate_chars(&subject, 52), body.join("\n"))
}

// ---- Rich inline-diff blocks for UI rendering & search ---------------------------------------

fn build_initial_blocks(doc: &DocContent) -> (Vec<DiffBlock>, usize) {
    let sections = assign_sections(&doc.paragraphs);
    let total = doc.paragraphs.len().max(1) as f64;
    let mut blocks = Vec::new();
    for (idx, para) in doc.paragraphs.iter().enumerate() {
        if para.heading {
            let next_is_body = doc.paragraphs.get(idx + 1).is_some_and(|next| !next.heading);
            if next_is_body {
                continue;
            }
        }
        blocks.push(DiffBlock::single_at(
            "added",
            sections[idx].clone(),
            "ins",
            truncate_chars(&para.text, MAX_BLOCK_PARAGRAPH_CHARS),
            Some(idx as f64 / total),
            None,
        ));
    }
    if !doc.comments.is_empty() {
        let comment_sec = Some(t!("diff.commentsHeading"));
        let anonymous = t!("diff.anonymous");
        for c in &doc.comments {
            let author = if c.author.is_empty() { anonymous.as_str() } else { c.author.as_str() };
            let snippet = truncate_chars(&c.text, MAX_COMMENT_SNIPPET_CHARS);
            let display = format!("{author}：{snippet}");
            blocks.push(DiffBlock::comment("commentAdded", comment_sec.clone(), "ins", display, c.author.clone(), snippet));
        }
    }
    if blocks.is_empty() {
        blocks.push(DiffBlock::note(t!("diff.glanceInitialBlank")));
    }
    let omitted = blocks.len().saturating_sub(MAX_UI_DIFF_BLOCKS);
    blocks.truncate(MAX_UI_DIFF_BLOCKS);
    (blocks, omitted)
}

fn append_comment_blocks(comments: &CommentChanges, blocks: &mut Vec<DiffBlock>) {
    if comments.is_empty() {
        return;
    }
    let comment_sec = Some(t!("diff.commentsHeading"));
    let anonymous = t!("diff.anonymous");
    for (kind, op, list) in [
        ("commentAdded", "ins", &comments.added),
        ("commentResolved", "eq", &comments.resolved),
        ("commentRemoved", "del", &comments.removed),
    ] {
        for c in list {
            let author = if c.author.is_empty() { anonymous.as_str() } else { c.author.as_str() };
            blocks.push(DiffBlock::comment(
                kind,
                comment_sec.clone(),
                op,
                format!("{author}：{}", c.text),
                c.author.clone(),
                c.text.clone(),
            ));
        }
    }
}

fn pair_hunk_into_blocks(
    section: &Option<String>,
    dels: &[(Option<f64>, &str)],
    ins: &[(Option<f64>, &str)],
    removed_anchor: Option<&str>,
    out: &mut Vec<DiffBlock>,
) {
    let m = dels.len();
    let n = ins.len();
    let make_modified = |old_text: &str, new_pos: Option<f64>, new_text: &str| DiffBlock {
        kind: "modified",
        detail: None,
        section: section.clone(),
        spans: inline_diff_spans(old_text, new_text),
        position: new_pos,
        anchor: None,
        comment_author: None,
        comment_text: None,
        target_type: None,
        target_index: None,
        page: None,
    };
    let make_removed = |old_pos: Option<f64>, old_text: &str| {
        DiffBlock::single_at(
            "removed",
            section.clone(),
            "del",
            truncate_chars(old_text, MAX_BLOCK_PARAGRAPH_CHARS),
            old_pos,
            removed_anchor.map(str::to_string),
        )
    };
    let make_added = |new_pos: Option<f64>, new_text: &str| {
        DiffBlock::single_at(
            "added",
            section.clone(),
            "ins",
            truncate_chars(new_text, MAX_BLOCK_PARAGRAPH_CHARS),
            new_pos,
            None,
        )
    };

    if m == 0 {
        for &(pos, line) in ins {
            out.push(make_added(pos, line));
        }
        return;
    }
    if n == 0 {
        for &(pos, line) in dels {
            out.push(make_removed(pos, line));
        }
        return;
    }
    if m == 1 && n == 1 {
        out.push(make_modified(dels[0].1, ins[0].0, ins[0].1));
        return;
    }

    // Order-preserving similarity alignment within multi-paragraph hunks so consecutive modified
    // paragraphs pair 1-to-1 even when a brand-new paragraph was inserted or deleted nearby.
    if m.saturating_mul(n) <= 64 {
        let mut sims = vec![0.0f32; m * n];
        for i in 0..m {
            for j in 0..n {
                sims[i * n + j] = paragraph_similarity(dels[i].1, ins[j].1);
            }
        }
        let stride = n + 1;
        let mut dp = vec![0.0f32; (m + 1) * stride];
        for i in (0..m).rev() {
            for j in (0..n).rev() {
                let mut best = dp[(i + 1) * stride + j].max(dp[i * stride + (j + 1)]);
                let s = sims[i * n + j];
                if s >= 0.30 {
                    best = best.max(s + dp[(i + 1) * stride + (j + 1)]);
                }
                dp[i * stride + j] = best;
            }
        }
        let mut i = 0usize;
        let mut j = 0usize;
        while i < m && j < n {
            let s = sims[i * n + j];
            if s >= 0.30 && (s + dp[(i + 1) * stride + (j + 1)] + 1e-5 >= dp[i * stride + j]) {
                out.push(make_modified(dels[i].1, ins[j].0, ins[j].1));
                i += 1;
                j += 1;
            } else if dp[(i + 1) * stride + j] >= dp[i * stride + (j + 1)] {
                out.push(make_removed(dels[i].0, dels[i].1));
                i += 1;
            } else {
                out.push(make_added(ins[j].0, ins[j].1));
                j += 1;
            }
        }
        while i < m {
            out.push(make_removed(dels[i].0, dels[i].1));
            i += 1;
        }
        while j < n {
            out.push(make_added(ins[j].0, ins[j].1));
            j += 1;
        }
        return;
    }

    // Large hunk fallback: pair positionally up to min(m, n), then emit trailing additions/removals.
    let paired = m.min(n);
    for k in 0..paired {
        out.push(make_modified(dels[k].1, ins[k].0, ins[k].1));
    }
    for &(pos, line) in &dels[paired..] {
        out.push(make_removed(pos, line));
    }
    for &(pos, line) in &ins[paired..] {
        out.push(make_added(pos, line));
    }
}

fn paragraph_similarity(old_text: &str, new_text: &str) -> f32 {
    let old_trunc = truncate_chars(old_text, 400);
    let new_trunc = truncate_chars(new_text, 400);
    let old_chars: Vec<char> = old_trunc.chars().collect();
    let new_chars: Vec<char> = new_trunc.chars().collect();
    let total = old_chars.len() + new_chars.len();
    if total == 0 {
        return 1.0;
    }
    let ops = diff_lines(&old_chars, &new_chars);
    let equal = ops.iter().filter(|op| matches!(op, DiffOp::Equal(_, _))).count();
    (2.0 * equal as f32) / (total as f32)
}

/// Computes inline character-level `eq` / `del` / `ins` spans so shared text is written only once.
/// Falls back to a clean `[del(old), ins(new)]` replacement pair when the two paragraphs share
/// less than 30% of their characters.
pub fn inline_diff_spans(old_text: &str, new_text: &str) -> Vec<DiffSpan> {
    let old_trunc = truncate_chars(old_text, MAX_BLOCK_PARAGRAPH_CHARS);
    let new_trunc = truncate_chars(new_text, MAX_BLOCK_PARAGRAPH_CHARS);
    if old_trunc == new_trunc {
        return vec![DiffSpan { op: "eq", text: new_trunc }];
    }
    let old_chars: Vec<char> = old_trunc.chars().collect();
    let new_chars: Vec<char> = new_trunc.chars().collect();
    let total = old_chars.len() + new_chars.len();
    let ops = diff_lines(&old_chars, &new_chars);

    let mut raw: Vec<DiffSpan> = Vec::new();
    let mut equal_chars = 0usize;
    let mut idx = 0usize;
    while idx < ops.len() {
        if let DiffOp::Equal(oi, _) = ops[idx] {
            let mut eq = String::new();
            eq.push(old_chars[oi]);
            equal_chars += 1;
            idx += 1;
            while idx < ops.len() {
                if let DiffOp::Equal(next_oi, _) = ops[idx] {
                    eq.push(old_chars[next_oi]);
                    equal_chars += 1;
                    idx += 1;
                } else {
                    break;
                }
            }
            raw.push(DiffSpan { op: "eq", text: eq });
        } else {
            let mut del = String::new();
            let mut ins = String::new();
            while idx < ops.len() && !matches!(ops[idx], DiffOp::Equal(_, _)) {
                match ops[idx] {
                    DiffOp::Delete(oi) => del.push(old_chars[oi]),
                    DiffOp::Insert(ni) => ins.push(new_chars[ni]),
                    DiffOp::Equal(_, _) => unreachable!(),
                }
                idx += 1;
            }
            if !del.is_empty() {
                raw.push(DiffSpan { op: "del", text: del });
            }
            if !ins.is_empty() {
                raw.push(DiffSpan { op: "ins", text: ins });
            }
        }
    }

    let sim = if total == 0 { 1.0 } else { (2.0 * equal_chars as f32) / (total as f32) };
    if sim < 0.30 && !(equal_chars >= 2 && total <= 14) {
        let mut fallback = Vec::new();
        if !old_trunc.is_empty() {
            fallback.push(DiffSpan { op: "del", text: old_trunc });
        }
        if !new_trunc.is_empty() {
            fallback.push(DiffSpan { op: "ins", text: new_trunc });
        }
        return fallback;
    }

    coalesce_tiny_equal_islands(raw, &old_trunc, &new_trunc)
}

fn coalesce_tiny_equal_islands(mut spans: Vec<DiffSpan>, old_full: &str, new_full: &str) -> Vec<DiffSpan> {
    loop {
        let mut absorb_index: Option<usize> = None;
        for i in 1..spans.len().saturating_sub(1) {
            if spans[i].op != "eq" {
                continue;
            }
            let eq_chars: Vec<char> = spans[i].text.chars().collect();
            let len = eq_chars.len();
            let ascii_alnum = eq_chars.iter().all(|c| c.is_ascii_alphanumeric());
            if len > 2 || (len == 2 && !ascii_alnum) {
                continue;
            }
            // Inspect contiguous edit runs immediately before and after this tiny equal island.
            let mut l = i;
            let mut left_del = 0usize;
            let mut left_ins = 0usize;
            while l > 0 && spans[l - 1].op != "eq" {
                l -= 1;
                if spans[l].op == "del" {
                    left_del += spans[l].text.chars().count();
                } else {
                    left_ins += spans[l].text.chars().count();
                }
            }
            let mut r = i + 1;
            let mut right_del = 0usize;
            let mut right_ins = 0usize;
            while r < spans.len() && spans[r].op != "eq" {
                if spans[r].op == "del" {
                    right_del += spans[r].text.chars().count();
                } else {
                    right_ins += spans[r].text.chars().count();
                }
                r += 1;
            }
            let left_edits = left_del + left_ins;
            let right_edits = right_del + right_ins;
            if left_edits == 0 || right_edits == 0 {
                continue;
            }
            let both_replacements = left_del > 0 && left_ins > 0 && right_del > 0 && right_ins > 0;
            if ascii_alnum || (len == 1 && both_replacements && left_edits + right_edits >= 4) {
                absorb_index = Some(i);
                break;
            }
        }

        let Some(idx) = absorb_index else {
            break;
        };
        let mut l = idx;
        while l > 0 && spans[l - 1].op != "eq" {
            l -= 1;
        }
        let mut r = idx + 1;
        while r < spans.len() && spans[r].op != "eq" {
            r += 1;
        }
        let mut del_merged = String::new();
        let mut ins_merged = String::new();
        for item in &spans[l..r] {
            match item.op {
                "del" => del_merged.push_str(&item.text),
                "ins" => ins_merged.push_str(&item.text),
                _ => {
                    del_merged.push_str(&item.text);
                    ins_merged.push_str(&item.text);
                }
            }
        }
        let mut replacement = Vec::new();
        if !del_merged.is_empty() {
            replacement.push(DiffSpan { op: "del", text: del_merged });
        }
        if !ins_merged.is_empty() {
            replacement.push(DiffSpan { op: "ins", text: ins_merged });
        }
        spans.splice(l..r, replacement);
    }

    if spans.iter().all(|s| s.op != "eq") {
        let mut fallback = Vec::new();
        if !old_full.is_empty() {
            fallback.push(DiffSpan { op: "del", text: old_full.to_string() });
        }
        if !new_full.is_empty() {
            fallback.push(DiffSpan { op: "ins", text: new_full.to_string() });
        }
        return fallback;
    }
    spans
}

// ---- Bounded LCS / anchor diff ---------------------------------------------------------------

fn diff_lines<T: Eq + std::hash::Hash + Copy>(old: &[T], new: &[T]) -> Vec<DiffOp> {
    let mut prefix = 0usize;
    while prefix < old.len() && prefix < new.len() && old[prefix] == new[prefix] {
        prefix += 1;
    }
    let mut suffix = 0usize;
    while prefix + suffix < old.len()
        && prefix + suffix < new.len()
        && old[old.len() - 1 - suffix] == new[new.len() - 1 - suffix]
    {
        suffix += 1;
    }

    let mut ops = Vec::with_capacity(old.len().max(new.len()));
    for idx in 0..prefix {
        ops.push(DiffOp::Equal(idx, idx));
    }

    let old_mid = &old[prefix..old.len() - suffix];
    let new_mid = &new[prefix..new.len() - suffix];
    diff_middle(old_mid, new_mid, prefix, prefix, &mut ops);

    for k in 0..suffix {
        ops.push(DiffOp::Equal(old.len() - suffix + k, new.len() - suffix + k));
    }
    ops
}

fn diff_middle<T: Eq + std::hash::Hash + Copy>(old: &[T], new: &[T], old_offset: usize, new_offset: usize, out: &mut Vec<DiffOp>) {
    if old.is_empty() {
        for j in 0..new.len() {
            out.push(DiffOp::Insert(new_offset + j));
        }
        return;
    }
    if new.is_empty() {
        for i in 0..old.len() {
            out.push(DiffOp::Delete(old_offset + i));
        }
        return;
    }
    if old.len().saturating_mul(new.len()) <= 1_000_000 {
        lcs_diff(old, new, old_offset, new_offset, out);
        return;
    }

    // Large rewrite fallback: anchor on unique matching items (patience-style), then diff gaps.
    let anchors = unique_lcs_anchors(old, new);
    if anchors.is_empty() {
        for i in 0..old.len() {
            out.push(DiffOp::Delete(old_offset + i));
        }
        for j in 0..new.len() {
            out.push(DiffOp::Insert(new_offset + j));
        }
        return;
    }
    let mut oi = 0usize;
    let mut ni = 0usize;
    for (ao, an) in anchors {
        let gap_old = &old[oi..ao];
        let gap_new = &new[ni..an];
        if gap_old.len().saturating_mul(gap_new.len()) <= 250_000 {
            lcs_diff(gap_old, gap_new, old_offset + oi, new_offset + ni, out);
        } else {
            for k in 0..gap_old.len() {
                out.push(DiffOp::Delete(old_offset + oi + k));
            }
            for k in 0..gap_new.len() {
                out.push(DiffOp::Insert(new_offset + ni + k));
            }
        }
        out.push(DiffOp::Equal(old_offset + ao, new_offset + an));
        oi = ao + 1;
        ni = an + 1;
    }
    let tail_old = &old[oi..];
    let tail_new = &new[ni..];
    if tail_old.len().saturating_mul(tail_new.len()) <= 250_000 {
        lcs_diff(tail_old, tail_new, old_offset + oi, new_offset + ni, out);
    } else {
        for k in 0..tail_old.len() {
            out.push(DiffOp::Delete(old_offset + oi + k));
        }
        for k in 0..tail_new.len() {
            out.push(DiffOp::Insert(new_offset + ni + k));
        }
    }
}

fn lcs_diff<T: Eq>(old: &[T], new: &[T], old_offset: usize, new_offset: usize, out: &mut Vec<DiffOp>) {
    let m = old.len();
    let n = new.len();
    let stride = n + 1;
    let mut dp = vec![0u32; (m + 1) * stride];
    for i in (0..m).rev() {
        for j in (0..n).rev() {
            dp[i * stride + j] = if old[i] == new[j] {
                dp[(i + 1) * stride + (j + 1)] + 1
            } else {
                dp[(i + 1) * stride + j].max(dp[i * stride + (j + 1)])
            };
        }
    }
    let mut i = 0usize;
    let mut j = 0usize;
    while i < m && j < n {
        if old[i] == new[j] {
            out.push(DiffOp::Equal(old_offset + i, new_offset + j));
            i += 1;
            j += 1;
        } else if dp[(i + 1) * stride + j] >= dp[i * stride + (j + 1)] {
            out.push(DiffOp::Delete(old_offset + i));
            i += 1;
        } else {
            out.push(DiffOp::Insert(new_offset + j));
            j += 1;
        }
    }
    while i < m {
        out.push(DiffOp::Delete(old_offset + i));
        i += 1;
    }
    while j < n {
        out.push(DiffOp::Insert(new_offset + j));
        j += 1;
    }
}

fn unique_lcs_anchors<T: Eq + std::hash::Hash + Copy>(old: &[T], new: &[T]) -> Vec<(usize, usize)> {
    let mut old_pos: HashMap<T, Option<usize>> = HashMap::new();
    for (i, &item) in old.iter().enumerate() {
        old_pos.entry(item).and_modify(|slot| *slot = None).or_insert(Some(i));
    }
    let mut new_pos: HashMap<T, Option<usize>> = HashMap::new();
    for (j, &item) in new.iter().enumerate() {
        new_pos.entry(item).and_modify(|slot| *slot = None).or_insert(Some(j));
    }
    let mut pairs: Vec<(usize, usize)> = Vec::new();
    for (i, &item) in old.iter().enumerate() {
        if matches!(old_pos.get(&item), Some(Some(oi)) if *oi == i) {
            if let Some(Some(j)) = new_pos.get(&item) {
                pairs.push((i, *j));
            }
        }
    }
    if pairs.is_empty() {
        return Vec::new();
    }
    // Longest increasing subsequence on `j` (new index).
    let mut tails: Vec<usize> = Vec::new(); // indices into `pairs`
    let mut prev: Vec<Option<usize>> = vec![None; pairs.len()];
    for idx in 0..pairs.len() {
        let j = pairs[idx].1;
        let pos = tails.partition_point(|&tail_idx| pairs[tail_idx].1 < j);
        if pos > 0 {
            prev[idx] = Some(tails[pos - 1]);
        }
        if pos == tails.len() {
            tails.push(idx);
        } else {
            tails[pos] = idx;
        }
    }
    let mut result = Vec::with_capacity(tails.len());
    let mut cur = tails.last().copied();
    while let Some(idx) = cur {
        result.push(pairs[idx]);
        cur = prev[idx];
    }
    result.reverse();
    result
}

#[cfg(test)]
mod tests {
    use super::*;
    use crate::docx::ZipWriter;

    fn build_docx(document_xml: &str, styles_xml: Option<&str>, comments_xml: Option<&str>, media: &[(&str, &[u8])]) -> Vec<u8> {
        let mut zip = ZipWriter::new(Vec::new());
        let mut parts: Vec<(String, Vec<u8>)> = vec![
            ("[Content_Types].xml".into(), b"<Types/>".to_vec()),
            ("_rels/.rels".into(), b"<Relationships/>".to_vec()),
            ("word/document.xml".into(), document_xml.as_bytes().to_vec()),
        ];
        if let Some(s) = styles_xml {
            parts.push(("word/styles.xml".into(), s.as_bytes().to_vec()));
        }
        if let Some(c) = comments_xml {
            parts.push(("word/comments.xml".into(), c.as_bytes().to_vec()));
        }
        for (name, bytes) in media {
            parts.push(((*name).into(), bytes.to_vec()));
        }
        for (name, body) in parts {
            let mut entry = zip.start_entry(&name).unwrap();
            zip.write_entry(&mut entry, &body).unwrap();
            zip.end_entry(entry).unwrap();
        }
        zip.finish().unwrap()
    }

    #[test]
    fn extracts_headings_paragraphs_entities_and_skips_deleted_text() {
        let styles = r#"<w:styles><w:style w:styleId="a3"><w:name w:val="heading 1"/></w:style></w:styles>"#;
        let doc = r#"<w:document><w:body>
            <w:p><w:pPr><w:pStyle w:val="a3"/></w:pPr><w:r><w:t>第一章 引言 &amp; 背景</w:t></w:r></w:p>
            <w:p><w:r><w:t>保留文字</w:t></w:r><w:del><w:r><w:delText>已删内容</w:delText></w:r></w:del><w:r><w:instrText>HYPERLINK</w:instrText></w:r></w:p>
            <w:tbl><w:tr><w:tc><w:p><w:r><w:t>表格数据</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
            <w:p><m:oMath><m:r><m:t>E=mc^2</m:t></m:r></m:oMath></w:p>
        </w:body></w:document>"#;
        let comments = r#"<w:comments><w:comment w:id="1"/><w:comment w:id="2"/></w:comments>"#;
        let bytes = build_docx(doc, Some(styles), Some(comments), &[("word/media/image1.png", b"png1")]);
        let content = extract_from_bytes(&bytes).unwrap();
        assert_eq!(content.tables, 1);
        assert_eq!(content.comments.len(), 2);
        assert_eq!(content.equations, 1);
        assert_eq!(content.media.len(), 1);
        assert!(content.paragraphs[0].heading);
        assert_eq!(content.paragraphs[0].text, "第一章 引言 & 背景");
        assert_eq!(content.paragraphs[1].text, "保留文字");
        assert_eq!(content.paragraphs[2].text, "表格数据");
        assert_eq!(content.paragraphs[3].text, "E=mc^2");
    }

    #[test]
    fn summarizes_initial_commit() {
        let doc = r#"<w:document><w:body>
            <w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>毕业论文开题报告</w:t></w:r></w:p>
            <w:p><w:r><w:t>本文研究力学仿真优化方法。</w:t></w:r></w:p>
        </w:body></w:document>"#;
        let bytes = build_docx(doc, None, None, &[("word/media/fig1.png", b"img")]);
        let content = extract_from_bytes(&bytes).unwrap();
        let summary = summarize(None, &content, false);
        assert!(!summary.has_head);
        assert_eq!(summary.added_paragraphs, 2);
        assert_eq!(summary.media_added, 1);
        assert_eq!(summary.suggested_subject, "文档初始化");
        assert!(summary.suggested_body.contains("毕业论文开题报告"));
        assert!(summary.suggested_body.contains("力学仿真优化方法"));
        assert!(summary.diff_text.contains("[首次提交 / 初始版本]"));
    }

    #[test]
    fn detects_section_scoped_edits_and_media_changes() {
        let v1 = build_docx(
            r#"<w:document><w:body>
                <w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>1 引言</w:t></w:r></w:p>
                <w:p><w:r><w:t>旧引言正文。</w:t></w:r></w:p>
                <w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>2 实验方法</w:t></w:r></w:p>
                <w:p><w:r><w:t>采用标准试件。</w:t></w:r></w:p>
            </w:body></w:document>"#,
            None,
            None,
            &[("word/media/image1.png", b"old")],
        );
        let v2 = build_docx(
            r#"<w:document><w:body>
                <w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>1 引言</w:t></w:r></w:p>
                <w:p><w:r><w:t>旧引言正文。</w:t></w:r></w:p>
                <w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>2 实验方法</w:t></w:r></w:p>
                <w:p><w:r><w:t>采用改进型复合试件。</w:t></w:r></w:p>
                <w:p><w:r><w:t>补充了温度控制说明。</w:t></w:r></w:p>
            </w:body></w:document>"#,
            None,
            Some(r#"<w:comments><w:comment w:id="0"/></w:comments>"#),
            &[("word/media/image1.png", b"old"), ("word/media/image2.png", b"new")],
        );
        let c1 = extract_from_bytes(&v1).unwrap();
        let c2 = extract_from_bytes(&v2).unwrap();
        let summary = summarize(Some(&c1), &c2, false);
        assert!(summary.has_head);
        assert!(!summary.format_only);
        assert_eq!(summary.modified_paragraphs, 1);
        assert_eq!(summary.added_paragraphs, 1);
        assert_eq!(summary.removed_paragraphs, 0);
        assert_eq!(summary.media_added, 1);
        assert_eq!(summary.comments_delta, 1);
        assert_eq!(summary.changed_sections, vec!["2 实验方法"]);
        assert!(summary.suggested_subject.contains("2 实验方法"));
        assert!(summary.diff_text.contains("- 采用标准试件。"));
        assert!(summary.diff_text.contains("+ 采用改进型复合试件。"));
    }

    #[test]
    fn detects_format_only_changes() {
        let v1 = build_docx(r#"<w:document><w:body><w:p><w:r><w:t>同样的文字</w:t></w:r></w:p></w:body></w:document>"#, None, None, &[]);
        let v2 = build_docx(
            r#"<w:document><w:body><w:p><w:r><w:rPr><w:b/></w:rPr><w:t>同样的文字</w:t></w:r></w:p></w:body></w:document>"#,
            None,
            None,
            &[],
        );
        let summary = summarize(Some(&extract_from_bytes(&v1).unwrap()), &extract_from_bytes(&v2).unwrap(), false);
        assert!(summary.format_only);
        assert!(!summary.metadata_only);
        assert_eq!(summary.formatting_changes, 1);
        assert_eq!(summary.suggested_subject, "调整格式与排版");
        assert_eq!(summary.glance_summary(), "1 段格式变更（加粗）");
    }

    fn compare_bodies(old: &str, new: &str) -> DiffSummary {
        let doc = |body: &str| extract_from_bytes(&build_docx(&format!("<w:document><w:body>{body}</w:body></w:document>"), None, None, &[])).unwrap();
        summarize(Some(&doc(old)), &doc(new), false)
    }

    // Issue #12: typing a space or Enter and deleting it again only rewrites ids.
    #[test]
    fn rewritten_save_ids_are_metadata_only() {
        let old = r#"<w:p w14:paraId="7D45AC70" w:rsidR="00A1"><w:r><w:t>这是产生bug后的一段</w:t></w:r></w:p>"#;
        let new = r#"<w:p w14:paraId="3042AD90" w:rsidR="00B2"><w:bookmarkStart w:id="0" w:name="_GoBack"/><w:bookmarkEnd w:id="0"/><w:r w:rsidRPr="00C3"><w:t>这是产生bug后的一段</w:t></w:r></w:p>"#;
        let summary = compare_bodies(old, new);
        assert!(summary.metadata_only);
        assert!(!summary.format_only && !summary.unchanged);
        assert_eq!(summary.blocks.len(), 1);
        assert_eq!(summary.blocks[0].kind, "note");

        // A margin-only layout change outside the tracked formats must not pass for metadata.
        let old_with_sect = format!(r#"{old}<w:sectPr><w:pgMar w:top="1440"/></w:sectPr>"#);
        let new_with_sect = format!(r#"{old}<w:sectPr><w:pgMar w:top="720"/></w:sectPr>"#);
        let summary = compare_bodies(&old_with_sect, &new_with_sect);
        assert!(summary.format_only && !summary.metadata_only);
    }

    #[test]
    fn settings_save_ids_are_metadata_but_other_parts_are_not() {
        let body = r#"<w:document><w:body><w:p><w:r><w:t>正文</w:t></w:r></w:p></w:body></w:document>"#;
        let doc = |settings: &[u8], footer: &[u8]| {
            let parts = [("word/settings.xml", settings), ("word/footer1.xml", footer), ("docProps/app.xml", settings)];
            extract_from_bytes(&build_docx(body, None, None, &parts)).unwrap()
        };
        let old = doc(b"<w:settings><w:rsids><w:rsid w:val=\"1\"/></w:rsids></w:settings>", b"<w:ftr>1</w:ftr>");
        let resaved = doc(b"<w:settings><w:rsids><w:rsid w:val=\"1\"/><w:rsid w:val=\"2\"/></w:rsids></w:settings>", b"<w:ftr>1</w:ftr>");
        let footer = doc(b"<w:settings><w:rsids><w:rsid w:val=\"1\"/></w:rsids></w:settings>", b"<w:ftr>2</w:ftr>");
        assert!(summarize(Some(&old), &resaved, false).metadata_only);
        assert!(!summarize(Some(&old), &footer, false).metadata_only);
    }

    #[test]
    fn counts_blank_paragraphs_outside_tables() {
        let text = "<w:p><w:r><w:t>正文</w:t></w:r></w:p>";
        let blank = r#"<w:p w14:paraId="24D04BF6"><w:pPr><w:rPr><w:rFonts w:hint="default"/></w:rPr></w:pPr><w:bookmarkStart w:id="0" w:name="_GoBack"/><w:bookmarkEnd w:id="0"/></w:p>"#;
        let summary = compare_bodies(text, &format!("{text}{blank}<w:p/>"));
        assert_eq!(summary.empty_paragraphs_delta, 2);
        assert_eq!(summary.added_paragraphs, 0);
        assert!(!summary.format_only && !summary.metadata_only);
        assert_eq!(summary.glance_summary(), "新增 2 个空段");
        assert_eq!(compare_bodies(&format!("{text}{blank}"), text).glance_summary(), "删除 1 个空段");

        let cells = "<w:tbl><w:tr><w:tc><w:p/></w:tc></w:tr></w:tbl><w:p><w:r><w:drawing/></w:r></w:p>";
        assert_eq!(compare_bodies(text, &format!("{text}{cells}")).empty_paragraphs_delta, 0);
    }

    #[test]
    fn reports_formatting_next_to_added_text() {
        let old = r#"<w:p><w:r><w:rPr><w:rFonts w:hint="eastAsia"/></w:rPr><w:t>这是产生bug后的一段</w:t></w:r></w:p>"#;
        let new = r#"<w:p><w:pPr><w:rPr><w:b/><w:sz w:val="52"/></w:rPr></w:pPr><w:r><w:rPr><w:rFonts w:hint="eastAsia"/><w:b/><w:bCs/><w:sz w:val="52"/><w:szCs w:val="52"/><w:lang w:val="en-US"/></w:rPr><w:t>这是产生bug后的一段</w:t></w:r></w:p>
            <w:p><w:r><w:t>这是产生bug后的第二段</w:t></w:r></w:p>"#;
        let summary = compare_bodies(old, new);
        assert_eq!((summary.added_paragraphs, summary.modified_paragraphs, summary.formatting_changes), (1, 0, 1));
        assert_eq!(summary.format_labels, ["加粗", "字号"]);
        assert_eq!(summary.glance_summary(), "新增 1 段，1 段格式变更（加粗、字号）");
        assert!(summary.diff_text.contains("加粗、字号：这是产生bug后的一段"));
        let block = summary.blocks.iter().find(|b| b.kind == "formatted").unwrap();
        assert_eq!(block.detail.as_deref(), Some("加粗、字号"));
        assert_eq!(block.spans, [DiffSpan { op: "eq", text: "这是产生bug后的一段".into() }]);
    }

    #[test]
    fn formatting_ignores_disabled_toggles_and_tracked_old_properties() {
        let old = "<w:p><w:r><w:t>甲乙</w:t></w:r></w:p>";
        let off = r#"<w:p><w:pPr><w:pPrChange><w:pPr><w:jc w:val="center"/></w:pPr></w:pPrChange></w:pPr><w:r><w:rPr><w:b w:val="0"/><w:u w:val="none"/><w:rPrChange><w:rPr><w:i/></w:rPr></w:rPrChange></w:rPr><w:t>甲乙</w:t></w:r></w:p>"#;
        assert_eq!(compare_bodies(old, off).formatting_changes, 0);
        // Only part of the paragraph became bold, and the paragraph was centred.
        let part = r#"<w:p><w:pPr><w:jc w:val="center"/></w:pPr><w:r><w:rPr><w:b/></w:rPr><w:t>甲</w:t></w:r><w:r><w:t>乙</w:t></w:r></w:p>"#;
        assert_eq!(compare_bodies(old, part).format_labels, ["加粗", "对齐方式"]);
    }

    #[test]
    fn reads_flat_opc_word_open_xml_snapshot() {
        let opc = r#"<?xml version="1.0" encoding="UTF-8"?>
        <pkg:package xmlns:pkg="http://schemas.microsoft.com/office/2006/xmlPackage">
          <pkg:part pkg:name="/word/document.xml" pkg:contentType="application/xml">
            <pkg:xmlData>
              <w:document><w:body>
                <w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>未保存章节</w:t></w:r></w:p>
                <w:p><w:r><w:t>刚写完的一段草稿。</w:t></w:r></w:p>
              </w:body></w:document>
            </pkg:xmlData>
          </pkg:part>
          <pkg:part pkg:name="/word/media/image1.png" pkg:contentType="image/png">
            <pkg:binaryData>iVBORw0KGgo=</pkg:binaryData>
          </pkg:part>
        </pkg:package>"#;
        let doc = extract_from_bytes(opc.as_bytes()).unwrap();
        assert_eq!(doc.paragraphs.len(), 2);
        assert!(doc.paragraphs[0].heading);
        assert_eq!(doc.paragraphs[1].text, "刚写完的一段草稿。");
        assert_eq!(doc.media.len(), 1);
    }

    #[test]
    fn large_diff_is_truncated_cleanly() {
        let mut old_xml = String::from("<w:document><w:body>");
        let mut new_xml = String::from("<w:document><w:body>");
        for idx in 0..80 {
            old_xml.push_str(&format!("<w:p><w:r><w:t>旧段落 {idx}：{}</w:t></w:r></w:p>", "甲".repeat(80)));
            new_xml.push_str(&format!("<w:p><w:r><w:t>新段落 {idx}：{}</w:t></w:r></w:p>", "乙".repeat(80)));
        }
        old_xml.push_str("</w:body></w:document>");
        new_xml.push_str("</w:body></w:document>");
        let c1 = extract_from_bytes(&build_docx(&old_xml, None, None, &[])).unwrap();
        let c2 = extract_from_bytes(&build_docx(&new_xml, None, None, &[])).unwrap();
        let summary = summarize(Some(&c1), &c2, false);
        assert!(summary.diff_text.chars().count() <= MAX_DIFF_TEXT_CHARS + 60);
    }

    fn comment(id: &str, author: &str, para: &str, text: &str) -> String {
        format!(r#"<w:comment w:id="{id}" w:author="{author}"><w:p w14:paraId="{para}"><w:r><w:t>{text}</w:t></w:r></w:p></w:comment>"#)
    }

    #[test]
    fn reports_comment_content_resolution_and_section_stats() {
        let body = r#"<w:document><w:body>
            <w:p><w:r><w:t>摘要文字。</w:t></w:r></w:p>
            <w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>1 引言</w:t></w:r></w:p>
            <w:p><w:r><w:t>引言正文。</w:t></w:r></w:p>
        </w:body></w:document>"#;
        let edited = r#"<w:document><w:body>
            <w:p><w:r><w:t>摘要文字（修订）。</w:t></w:r></w:p>
            <w:p><w:pPr><w:pStyle w:val="Heading1"/></w:pPr><w:r><w:t>1 引言</w:t></w:r></w:p>
            <w:p><w:r><w:t>引言正文。</w:t></w:r></w:p>
            <w:p><w:r><w:t>新增一段。</w:t></w:r></w:p>
        </w:body></w:document>"#;
        let old_comments = format!(
            "<w:comments>{}{}</w:comments>",
            comment("0", "导师", "1A2B3C4D", "请补充文献"),
            comment("1", "同学", "00000001", "这句有歧义")
        );
        let new_comments = format!(
            "<w:comments>{}{}</w:comments>",
            comment("3", "导师", "1A2B3C4D", "请补充文献"),
            comment("4", "导师", "00000002", "图 2 &amp; 表 1 不一致")
        );
        let extended = br#"<w15:commentsEx><w15:commentEx w15:paraId="1a2b3c4d" w15:done="1"/></w15:commentsEx>"#;
        let v1 = build_docx(body, None, Some(&old_comments), &[]);
        let v2 = build_docx(edited, None, Some(&new_comments), &[("word/commentsExtended.xml", extended)]);
        let c1 = extract_from_bytes(&v1).unwrap();
        let c2 = extract_from_bytes(&v2).unwrap();
        assert_eq!(c2.comments[0], Comment { author: "导师".into(), text: "请补充文献".into(), resolved: true });
        let summary = summarize(Some(&c1), &c2, false);
        assert_eq!(summary.comments_resolved, vec![CommentChange { author: "导师".into(), text: "请补充文献".into() }]);
        assert_eq!(summary.comments_added, vec![CommentChange { author: "导师".into(), text: "图 2 & 表 1 不一致".into() }]);
        assert_eq!(summary.comments_removed, vec![CommentChange { author: "同学".into(), text: "这句有歧义".into() }]);
        assert_eq!(
            summary.sections,
            vec![
                SectionChange { title: leading_section(), added: 0, removed: 0, modified: 1 },
                SectionChange { title: "1 引言".into(), added: 1, removed: 0, modified: 0 },
            ]
        );
        assert!(summary.diff_text.contains("✓ 导师：请补充文献"));
        assert!(summary.diff_text.contains("- 同学：这句有歧义"));
        assert!(summary.diff_text.contains("解决 1 条批注"));
    }

    #[test]
    fn comment_only_change_is_not_format_only() {
        let body = r#"<w:document><w:body><w:p><w:r><w:t>正文</w:t></w:r></w:p></w:body></w:document>"#;
        let old = build_docx(body, None, Some(&format!("<w:comments>{}</w:comments>", comment("0", "甲", "AA", "旧意见"))), &[]);
        let new = build_docx(body, None, Some(&format!("<w:comments>{}</w:comments>", comment("0", "甲", "AA", "新意见"))), &[]);
        let summary = summarize(Some(&extract_from_bytes(&old).unwrap()), &extract_from_bytes(&new).unwrap(), false);
        assert!(!summary.format_only);
        assert_eq!(summary.comments_delta, 0);
        assert_eq!(summary.suggested_subject, "处理批注（新增 1 条，删除 1 条）");
    }

    #[test]
    fn inline_diff_writes_shared_text_once_and_pairs_multi_paragraph_hunks() {
        let spans = inline_diff_spans(
            "（3）2026年11月在成都召开的第二十三次中国岩石力学与工程学术年会（CHINA ROCK 2026）上，顾问专家委员会主任委员陈祖煜院士担任大会顾问委员会委员。",
            "（3）2026年11月在成都召开的第二十三次中国岩石力学与工程学术年会（CHIN222A ROCK 2026）上，顾问专家委员会主任委员222陈祖煜院士担任大会顾问委员会委员。",
        );
        assert_eq!(
            spans,
            vec![
                DiffSpan { op: "eq", text: "（3）2026年11月在成都召开的第二十三次中国岩石力学与工程学术年会（CHIN".into() },
                DiffSpan { op: "ins", text: "222".into() },
                DiffSpan { op: "eq", text: "A ROCK 2026）上，顾问专家委员会主任委员".into() },
                DiffSpan { op: "ins", text: "222".into() },
                DiffSpan { op: "eq", text: "陈祖煜院士担任大会顾问委员会委员。".into() },
            ]
        );

        let v1 = build_docx(
            r#"<w:document><w:body>
                <w:p><w:r><w:t>2026年9月，顾问专家杨卫院士主编的教材荣获第二届全国教材建设奖（高等教育类），并在全国教材工作会议上作为获奖代表发言。</w:t></w:r></w:p>
                <w:p><w:r><w:t>链接：https://www.jfdaily.com/sgh/detail?id=4054894</w:t></w:r></w:p>
            </w:body></w:document>"#,
            None,
            None,
            &[],
        );
        let v2 = build_docx(
            r#"<w:document><w:body>
                <w:p><w:r><w:t>2026年9月，顾问专家杨卫院士主编的教材荣获第二届全国教材建设奖（高等教育类22），并在全国教材工作会议上作为获奖代表发言。</w:t></w:r></w:p>
                <w:p><w:r><w:t>链接：https://www.jfdaily.com/sgh/det22ail?id=4054894</w:t></w:r></w:p>
            </w:body></w:document>"#,
            None,
            None,
            &[],
        );
        let summary = summarize(
            Some(&extract_from_bytes(&v1).unwrap()),
            &extract_from_bytes(&v2).unwrap(),
            false,
        );
        assert_eq!(summary.blocks.len(), 2);
        assert_eq!(summary.blocks[0].kind, "modified");
        assert!(summary.blocks[0].spans.iter().any(|s| s.op == "ins" && s.text == "22"));
        assert_eq!(summary.blocks[1].kind, "modified");
        assert!(summary.blocks[1].spans.iter().any(|s| s.op == "ins" && s.text == "22"));
    }

    fn encode_base64_wrapped(bytes: &[u8]) -> String {
        const ALPHABET: &[u8; 64] = b"ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz0123456789+/";
        let mut out = String::new();
        let mut col = 0usize;
        let mut push_ch = |ch: char| {
            if col == 76 {
                out.push_str("\r\n");
                col = 0;
            }
            out.push(ch);
            col += 1;
        };
        for chunk in bytes.chunks(3) {
            let b0 = chunk[0];
            let b1 = if chunk.len() > 1 { chunk[1] } else { 0 };
            let b2 = if chunk.len() > 2 { chunk[2] } else { 0 };
            push_ch(ALPHABET[(b0 >> 2) as usize] as char);
            push_ch(ALPHABET[(((b0 & 0x03) << 4) | (b1 >> 4)) as usize] as char);
            push_ch(if chunk.len() > 1 { ALPHABET[(((b1 & 0x0F) << 2) | (b2 >> 6)) as usize] as char } else { '=' });
            push_ch(if chunk.len() > 2 { ALPHABET[(b2 & 0x3F) as usize] as char } else { '=' });
        }
        out
    }

    #[test]
    fn flat_opc_media_fingerprints_match_zip_entries_without_false_replacements() {
        let img1: Vec<u8> = (0..1025u32).map(|i| ((i.wrapping_mul(73) ^ 0x5A) & 0xFF) as u8).collect();
        let img2: Vec<u8> = (0..514u32).map(|i| ((i.wrapping_mul(19) + 7) & 0xFF) as u8).collect();
        let img2_edited: Vec<u8> = (0..514u32).map(|i| ((i.wrapping_mul(31) + 3) & 0xFF) as u8).collect();

        let base_zip = build_docx(
            r#"<w:document><w:body><w:p><w:r><w:t>原段落</w:t></w:r></w:p></w:body></w:document>"#,
            None,
            None,
            &[("word/media/image1.png", &img1), ("word/media/image2.png", &img2)],
        );
        let unchanged_media_opc = format!(
            r#"<?xml version="1.0" encoding="UTF-8" standalone="yes"?>
<pkg:package xmlns:pkg="http://schemas.microsoft.com/office/2006/xmlPackage">
  <pkg:part pkg:name="/word/document.xml" pkg:contentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml">
    <pkg:xmlData><w:document><w:body><w:p><w:r><w:t>修改后的段落</w:t></w:r></w:p></w:body></w:document></pkg:xmlData>
  </pkg:part>
  <pkg:part pkg:name="/word/media/image1.png" pkg:contentType="image/png">
    <pkg:binaryData>{}</pkg:binaryData>
  </pkg:part>
  <pkg:part pkg:name="/word/media/image2.png" pkg:contentType="image/png">
    <pkg:binaryData>{}</pkg:binaryData>
  </pkg:part>
</pkg:package>"#,
            encode_base64_wrapped(&img1),
            encode_base64_wrapped(&img2),
        );

        let zip_doc = extract_from_bytes(&base_zip).unwrap();
        let opc_doc = extract_from_bytes(unchanged_media_opc.as_bytes()).unwrap();
        assert_eq!(zip_doc.media, opc_doc.media);
        let summary = summarize(Some(&zip_doc), &opc_doc, false);
        assert_eq!(summary.modified_paragraphs, 1);
        assert_eq!(summary.media_modified, 0);
        assert_eq!(summary.media_added, 0);
        assert_eq!(summary.media_removed, 0);

        let replaced_media_opc = format!(
            r#"<pkg:package xmlns:pkg="http://schemas.microsoft.com/office/2006/xmlPackage">
  <pkg:part pkg:name="/word/document.xml"><pkg:xmlData><w:document><w:body><w:p><w:r><w:t>修改后的段落</w:t></w:r></w:p></w:body></w:document></pkg:xmlData></pkg:part>
  <pkg:part pkg:name="/word/media/image1.png"><pkg:binaryData>{}</pkg:binaryData></pkg:part>
  <pkg:part pkg:name="/word/media/image2.png"><pkg:binaryData>{}</pkg:binaryData></pkg:part>
</pkg:package>"#,
            encode_base64_wrapped(&img1),
            encode_base64_wrapped(&img2_edited),
        );
        let summary_replaced = summarize(
            Some(&zip_doc),
            &extract_from_bytes(replaced_media_opc.as_bytes()).unwrap(),
            false,
        );
        assert_eq!(summary_replaced.media_modified, 1);
    }

    #[test]
    fn diff_blocks_include_jump_metadata_for_edits_deletions_and_comments() {
        let v1 = build_docx(
            r#"<w:document><w:body>
                <w:p><w:r><w:t>保留开头段。</w:t></w:r></w:p>
                <w:p><w:r><w:t>将被删除的段落。</w:t></w:r></w:p>
                <w:p><w:r><w:t>保留中间段。</w:t></w:r></w:p>
                <w:p><w:r><w:t>原始结尾段内容。</w:t></w:r></w:p>
            </w:body></w:document>"#,
            None,
            None,
            &[],
        );
        let v2 = build_docx(
            r#"<w:document><w:body>
                <w:p><w:r><w:t>保留开头段。</w:t></w:r></w:p>
                <w:p><w:r><w:t>保留中间段。</w:t></w:r></w:p>
                <w:p><w:r><w:t>修改后结尾段内容。</w:t></w:r></w:p>
            </w:body></w:document>"#,
            None,
            Some(r#"<w:comments><w:comment w:id="1" w:author="审稿人"><w:p><w:r><w:t>请补充数据</w:t></w:r></w:p></w:comment></w:comments>"#),
            &[],
        );
        let summary = summarize(Some(&extract_from_bytes(&v1).unwrap()), &extract_from_bytes(&v2).unwrap(), false);
        assert_eq!(summary.blocks.len(), 3);
        assert_eq!(summary.blocks[0].kind, "removed");
        assert_eq!(summary.blocks[0].anchor.as_deref(), Some("保留开头段。"));
        assert!(summary.blocks[0].position.is_some());
        assert_eq!(summary.blocks[1].kind, "modified");
        assert!(summary.blocks[1].position.unwrap() > 0.5);
        assert_eq!(summary.blocks[2].kind, "commentAdded");
        assert_eq!(summary.blocks[2].comment_author.as_deref(), Some("审稿人"));
        assert_eq!(summary.blocks[2].comment_text.as_deref(), Some("请补充数据"));
    }

    fn build_docx_parts(parts: &[(&str, &[u8])]) -> Vec<u8> {
        let mut zip = ZipWriter::new(Vec::new());
        let mut all: Vec<(&str, &[u8])> = vec![
            ("[Content_Types].xml", b"<Types/>"),
            ("_rels/.rels", b"<Relationships/>"),
        ];
        all.extend_from_slice(parts);
        for (name, body) in all {
            let mut entry = zip.start_entry(name).unwrap();
            zip.write_entry(&mut entry, body).unwrap();
            zip.end_entry(entry).unwrap();
        }
        zip.finish().unwrap()
    }

    #[test]
    fn reports_headers_footers_and_footnotes_endnotes_changes() {
        let body = r#"<w:document><w:body><w:p><w:r><w:t>正文不变</w:t></w:r></w:p></w:body></w:document>"#.as_bytes();
        let v1 = build_docx_parts(&[
            ("word/document.xml", body),
            ("word/header1.xml", r#"<w:hdr><w:p><w:r><w:t>草稿 v1</w:t></w:r></w:p></w:hdr>"#.as_bytes()),
            ("word/footer1.xml", r#"<w:ftr><w:p><w:r><w:t>内部审阅</w:t></w:r></w:p></w:ftr>"#.as_bytes()),
            (
                "word/footnotes.xml",
                r#"<w:footnotes>
                    <w:footnote w:type="separator" w:id="-1"><w:p><w:r><w:t>SEP</w:t></w:r></w:p></w:footnote>
                    <w:footnote w:type="continuationSeparator" w:id="0"><w:p><w:r><w:t>CSEP</w:t></w:r></w:p></w:footnote>
                    <w:footnote w:id="1"><w:p><w:r><w:t>旧脚注说明</w:t></w:r></w:p></w:footnote>
                </w:footnotes>"#.as_bytes(),
            ),
            (
                "word/endnotes.xml",
                r#"<w:endnotes>
                    <w:endnote w:type="separator" w:id="-1"><w:p><w:r><w:t>ESEP</w:t></w:r></w:p></w:endnote>
                    <w:endnote w:id="1"><w:p><w:r><w:t>旧尾注引用</w:t></w:r></w:p></w:endnote>
                </w:endnotes>"#.as_bytes(),
            ),
        ]);
        let v2 = build_docx_parts(&[
            ("word/document.xml", body),
            ("word/header1.xml", r#"<w:hdr><w:p><w:r><w:t>定稿 v2</w:t></w:r></w:p></w:hdr>"#.as_bytes()),
            ("word/footer1.xml", r#"<w:ftr><w:p><w:r><w:t>对外发布</w:t></w:r></w:p></w:ftr>"#.as_bytes()),
            (
                "word/footnotes.xml",
                r#"<w:footnotes>
                    <w:footnote w:type="separator" w:id="-1"><w:p><w:r><w:t>CHANGED_SEP</w:t></w:r></w:p></w:footnote>
                    <w:footnote w:id="1"><w:p><w:r><w:t>新脚注说明</w:t></w:r></w:p></w:footnote>
                </w:footnotes>"#.as_bytes(),
            ),
            (
                "word/endnotes.xml",
                r#"<w:endnotes>
                    <w:endnote w:id="1"><w:p><w:r><w:t>新尾注引用</w:t></w:r></w:p></w:endnote>
                </w:endnotes>"#.as_bytes(),
            ),
        ]);
        let summary = summarize(Some(&extract_from_bytes(&v1).unwrap()), &extract_from_bytes(&v2).unwrap(), false);
        assert!(!summary.format_only && !summary.metadata_only);
        assert!(summary.glance_summary().contains("页眉/页脚"));
        assert!(summary.glance_summary().contains("脚注/尾注"));
        assert!(summary.blocks.iter().any(|b| b.kind == "modified" && b.section.as_deref() == Some("页眉 · header1")));
        assert!(summary.blocks.iter().any(|b| b.kind == "modified" && b.section.as_deref() == Some("页脚 · footer1")));
        assert!(summary.blocks.iter().any(|b| b.kind == "modified" && b.section.as_deref() == Some("脚注 #1")));
        assert!(summary.blocks.iter().any(|b| b.kind == "modified" && b.section.as_deref() == Some("尾注 #1")));
        // Separators must be excluded from parsed footnotes/endnotes.
        assert!(!summary.diff_text.contains("CHANGED_SEP"));
    }

    #[test]
    fn reports_chart_title_series_and_embedded_xlsx_changes() {
        let body = r#"<w:document><w:body><w:p><w:r><w:t>正文</w:t></w:r></w:p></w:body></w:document>"#.as_bytes();
        let chart_v1 = r#"<c:chartSpace>
            <c:chart>
                <c:title><c:tx><c:rich><a:p><a:r><a:t>季度营收</a:t></a:r></a:p></c:rich></c:tx></c:title>
                <c:plotArea><c:barChart><c:ser>
                    <c:tx><c:strRef><c:strCache><c:pt idx="0"><c:v>2025</c:v></c:pt></c:strCache></c:strRef></c:tx>
                    <c:cat><c:strRef><c:strCache><c:pt idx="0"><c:v>Q1</c:v></c:pt><c:pt idx="1"><c:v>Q2</c:v></c:pt></c:strCache></c:strRef></c:cat>
                    <c:val><c:numRef><c:numCache><c:pt idx="0"><c:v>10</c:v></c:pt><c:pt idx="1"><c:v>20</c:v></c:pt></c:numCache></c:numRef></c:val>
                </c:ser></c:barChart></c:plotArea>
            </c:chart>
        </c:chartSpace>"#.as_bytes();
        let chart_v2 = r#"<c:chartSpace>
            <c:chart>
                <c:title><c:tx><c:rich><a:p><a:r><a:t>年度营收</a:t></a:r></a:p></c:rich></c:tx></c:title>
                <c:plotArea><c:barChart><c:ser>
                    <c:tx><c:strRef><c:strCache><c:pt idx="0"><c:v>2025</c:v></c:pt></c:strCache></c:strRef></c:tx>
                    <c:cat><c:strRef><c:strCache><c:pt idx="0"><c:v>Q1</c:v></c:pt><c:pt idx="1"><c:v>Q2</c:v></c:pt></c:strCache></c:strRef></c:cat>
                    <c:val><c:numRef><c:numCache><c:pt idx="0"><c:v>10</c:v></c:pt><c:pt idx="1"><c:v>35</c:v></c:pt></c:numCache></c:numRef></c:val>
                </c:ser></c:barChart></c:plotArea>
            </c:chart>
        </c:chartSpace>"#.as_bytes();
        let v1 = build_docx_parts(&[
            ("word/document.xml", body),
            ("word/charts/chart1.xml", chart_v1),
            ("word/embeddings/chart1.xlsx", b"xlsx-v1"),
        ]);
        let v2 = build_docx_parts(&[
            ("word/document.xml", body),
            ("word/charts/chart1.xml", chart_v2),
            ("word/embeddings/chart1.xlsx", b"xlsx-v2-updated"),
        ]);
        let summary = summarize(Some(&extract_from_bytes(&v1).unwrap()), &extract_from_bytes(&v2).unwrap(), false);
        assert!(!summary.format_only && !summary.metadata_only);
        assert!(!summary.glance_summary().contains("图表未变"));
        assert!(summary.glance_summary().contains("图表变更"));
        assert_eq!(summary.suggested_subject, "更新图表");
        assert!(summary.diff_text.contains("年度营收"));
        assert!(summary.diff_text.contains("35"));
        assert!(summary.blocks.iter().any(|b| b.section.as_deref() == Some("图表 · chart1.xlsx")));
    }

    #[test]
    fn reports_hyperlink_targets_anchors_and_ref_field_changes() {
        let doc_v1 = r#"<w:document><w:body>
            <w:p><w:hyperlink w:anchor="sec_old"><w:r><w:t>跳转到章节</w:t></w:r></w:hyperlink></w:p>
            <w:p><w:r><w:fldChar w:fldCharType="begin"/></w:r><w:r><w:instrText xml:space="preserve"> REF fig_arch \h </w:instrText></w:r><w:r><w:fldChar w:fldCharType="separate"/></w:r><w:r><w:t>图 1</w:t></w:r><w:r><w:fldChar w:fldCharType="end"/></w:r></w:p>
            <w:p><w:fldSimple w:instr=" PAGEREF sec_old "><w:r><w:t>3</w:t></w:r></w:fldSimple></w:p>
        </w:body></w:document>"#.as_bytes();
        let doc_v2 = r#"<w:document><w:body>
            <w:p><w:hyperlink w:anchor="sec_new"><w:r><w:t>跳转到章节</w:t></w:r></w:hyperlink></w:p>
            <w:p><w:r><w:fldChar w:fldCharType="begin"/></w:r><w:r><w:instrText xml:space="preserve"> REF tbl_perf \h </w:instrText></w:r><w:r><w:fldChar w:fldCharType="separate"/></w:r><w:r><w:t>图 1</w:t></w:r><w:r><w:fldChar w:fldCharType="end"/></w:r></w:p>
            <w:p><w:fldSimple w:instr=" PAGEREF sec_new "><w:r><w:t>3</w:t></w:r></w:fldSimple></w:p>
        </w:body></w:document>"#.as_bytes();
        let rels_v1 = br#"<Relationships><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink" Target="https://old.example/a" TargetMode="External"/></Relationships>"#;
        let rels_v2 = br#"<Relationships><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink" Target="https://new.example/b" TargetMode="External"/></Relationships>"#;
        let v1 = build_docx_parts(&[("word/document.xml", doc_v1), ("word/_rels/document.xml.rels", rels_v1)]);
        let v2 = build_docx_parts(&[("word/document.xml", doc_v2), ("word/_rels/document.xml.rels", rels_v2)]);
        let summary = summarize(Some(&extract_from_bytes(&v1).unwrap()), &extract_from_bytes(&v2).unwrap(), false);
        assert!(!summary.format_only && !summary.metadata_only);
        assert!(summary.glance_summary().contains("超链接目标"));
        assert!(summary.glance_summary().contains("交叉引用/域"));
        assert!(summary.diff_text.contains("https://new.example/b"));
        assert!(summary.diff_text.contains("#sec_new"));
        assert!(summary.diff_text.contains("REF tbl_perf"));
        assert!(summary.diff_text.contains("PAGEREF sec_new"));

        // Pure rId renumbering with identical Target URL must stay metadata_only.
        let rels_renumbered = br#"<Relationships><Relationship Id="rId99" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/hyperlink" Target="https://old.example/a" TargetMode="External"/></Relationships>"#;
        let v1_renum = build_docx_parts(&[("word/document.xml", doc_v1), ("word/_rels/document.xml.rels", rels_renumbered)]);
        let renum_summary = summarize(Some(&extract_from_bytes(&v1).unwrap()), &extract_from_bytes(&v1_renum).unwrap(), false);
        assert_eq!(renum_summary.blocks.iter().filter(|b| b.section.as_deref() == Some("超链接")).count(), 0);
    }

    #[test]
    fn reports_page_breaks_sections_orientation_cols_and_bookmarks() {
        let old = r#"<w:p><w:bookmarkStart w:id="1" w:name="bm_alpha"/><w:bookmarkEnd w:id="1"/><w:r><w:t>正文</w:t></w:r></w:p>
            <w:sectPr><w:pgSz w:w="11906" w:h="16838"/><w:cols w:num="1"/></w:sectPr>"#;
        let new = r#"<w:p><w:bookmarkStart w:id="0" w:name="_GoBack"/><w:bookmarkEnd w:id="0"/><w:bookmarkStart w:id="1" w:name="bm_beta"/><w:bookmarkEnd w:id="1"/><w:r><w:t>正文</w:t></w:r><w:r><w:br w:type="page"/></w:r></w:p>
            <w:p><w:pPr><w:sectPr><w:pgSz w:w="16838" w:h="11906" w:orient="landscape"/><w:cols w:num="2"/></w:sectPr></w:pPr></w:p>
            <w:sectPr><w:pgSz w:w="11906" w:h="16838"/><w:cols w:num="1"/></w:sectPr>"#;
        let summary = compare_bodies(old, new);
        assert!(!summary.format_only && !summary.metadata_only);
        assert!(summary.glance_summary().contains("分页/分节或书签"));
        assert!(summary.diff_text.contains("分页符"));
        assert!(summary.diff_text.contains("分节数量：1 → 2"));
        assert!(summary.diff_text.contains("横向"));
        assert!(summary.diff_text.contains("分栏：1 → 2"));
        assert!(summary.diff_text.contains("bm_beta"));
        assert!(!summary.diff_text.contains("_GoBack"));
    }

    #[test]
    fn flattens_omml_fractions_and_scripts_readably() {
        let doc = r#"<w:document><w:body><w:p><m:oMath>
            <m:r><m:t>E=</m:t></m:r>
            <m:f><m:num><m:r><m:t>a+b</m:t></m:r></m:num><m:den><m:r><m:t>c</m:t></m:r></m:den></m:f>
            <m:r><m:t>+m</m:t></m:r>
            <m:sSup><m:e><m:r><m:t>c</m:t></m:r></m:e><m:sup><m:r><m:t>2</m:t></m:r></m:sup></m:sSup>
            <m:r><m:t>+</m:t></m:r>
            <m:sSub><m:e><m:r><m:t>x</m:t></m:r></m:e><m:sub><m:r><m:t>i</m:t></m:r></m:sub></m:sSub>
            <m:r><m:t>+</m:t></m:r>
            <m:sSubSup><m:e><m:r><m:t>y</m:t></m:r></m:e><m:sub><m:r><m:t>k</m:t></m:r></m:sub><m:sup><m:r><m:t>n+1</m:t></m:r></m:sup></m:sSubSup>
        </m:oMath></w:p></w:body></w:document>"#;
        let content = extract_from_bytes(&build_docx(doc, None, None, &[])).unwrap();
        assert_eq!(content.equations, 1);
        assert_eq!(content.paragraphs[0].text, "E=(a+b)/c+mc^2+x_i+y_k^(n+1)");
    }

    #[test]
    fn keeps_element_stats_note_when_paragraph_blocks_exist() {
        let v1 = build_docx(
            r#"<w:document><w:body><w:p><w:r><w:t>原正文</w:t></w:r></w:p></w:body></w:document>"#,
            None,
            None,
            &[("word/media/image1.png", b"old-img")],
        );
        let v2 = build_docx_parts(&[
            (
                "word/document.xml",
                r#"<w:document><w:body>
                    <w:p><w:r><w:t>改后正文</w:t></w:r></w:p>
                    <w:p><w:drawing><a:blip r:embed="rIdImg1"/></w:drawing></w:p>
                    <w:p><w:drawing><a:blip r:embed="rIdImg2"/></w:drawing></w:p>
                    <w:tbl><w:tr><w:tc><w:p><w:r><w:t>新表单元格</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
                    <w:p><m:oMath><m:r><m:t>x=1</m:t></m:r></m:oMath></w:p>
                </w:body></w:document>"#.as_bytes(),
            ),
            (
                "word/_rels/document.xml.rels",
                br#"<Relationships>
                    <Relationship Id="rIdImg1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="media/image1.png"/>
                    <Relationship Id="rIdImg2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="media/image2.png"/>
                </Relationships>"#,
            ),
            ("word/media/image1.png", b"new-img"),
            ("word/media/image2.png", b"added-img"),
        ]);
        let summary = summarize(Some(&extract_from_bytes(&v1).unwrap()), &extract_from_bytes(&v2).unwrap(), false);
        assert!(summary.blocks.iter().any(|b| b.kind == "modified" && b.target_type.is_none()));
        assert!(summary.blocks.iter().any(|b| b.kind == "modified" && b.target_type == Some("image") && b.target_index == Some(1)));
        assert!(summary.blocks.iter().any(|b| b.kind == "added" && b.target_type == Some("image") && b.target_index == Some(2)));
        assert!(summary.blocks.iter().any(|b| b.kind == "added" && b.target_type == Some("table") && b.target_index == Some(1)));
        let eq_note = summary.blocks.iter().find(|b| b.kind == "note").expect("equation stats note must be present");
        assert_eq!(eq_note.spans[0].text, "新增 1 处公式");
        assert!(summary.glance_summary().contains("新增 1 张图片"));
        assert!(summary.glance_summary().contains("替换 1 张图片"));
        assert!(summary.glance_summary().contains("新增 1 个表格"));
        assert!(summary.glance_summary().contains("新增 1 处公式"));
    }

    #[test]
    fn initial_glance_uses_true_comment_count_above_twenty() {
        let mut comments_xml = String::from("<w:comments>");
        for idx in 0..30 {
            comments_xml.push_str(&comment(&idx.to_string(), "审稿人", &format!("{idx:08X}"), &format!("意见 {idx}")));
        }
        comments_xml.push_str("</w:comments>");
        let doc = r#"<w:document><w:body><w:p><w:r><w:t>大文档</w:t></w:r></w:p></w:body></w:document>"#;
        let content = extract_from_bytes(&build_docx(doc, None, Some(&comments_xml), &[])).unwrap();
        let summary = summarize(None, &content, false);
        assert_eq!(summary.comments_delta, 30);
        assert_eq!(summary.comments_added.len(), MAX_COMMENTS_REPORTED);
        assert!(summary.glance_summary().contains("30 条批注"), "got: {}", summary.glance_summary());
    }

    #[test]
    fn singular_modified_paragraph_and_format_only_wording_are_accurate() {
        assert_eq!(crate::i18n::text_in("en", "diff.statModifiedOne"), Some("1 paragraph modified"));
        assert_eq!(crate::i18n::text_in("en", "diff.statModified"), Some("{n} paragraphs modified"));
        for key in ["diff.formatOnly", "diff.formatBody", "diff.glanceFormatOnly"] {
            assert!(!crate::i18n::text_in("en", key).unwrap().contains("figures"), "unexpected figures claim in {key}");
            assert!(!crate::i18n::text_in("zh-CN", key).unwrap().contains("图表"), "unexpected 图表 claim in {key}");
        }
        assert_eq!(format_stats_line(1, 0, 0, 0, 0, 0, 0, 0, &CommentChanges::default()), t!("diff.statModifiedOne"));
        assert_eq!(format_stats_line(2, 0, 0, 0, 0, 0, 0, 0, &CommentChanges::default()), t!("diff.statModified", n = 2));
    }

    #[test]
    fn duplicate_logo_occurrences_emit_separate_jumpable_cards_with_pages() {
        let rels = br#"<Relationships>
            <Relationship Id="rIdLogo" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="media/logo.png"/>
        </Relationships>"#;
        let v1 = build_docx_parts(&[
            (
                "word/document.xml",
                r#"<w:document><w:body>
                    <w:p><w:r><w:t>封面标题</w:t></w:r></w:p>
                    <w:p><w:r><w:br w:type="page"/></w:r></w:p>
                    <w:p><w:r><w:t>第二页正文</w:t></w:r></w:p>
                </w:body></w:document>"#.as_bytes(),
            ),
            ("word/_rels/document.xml.rels", rels),
        ]);
        let v2 = build_docx_parts(&[
            (
                "word/document.xml",
                r#"<w:document><w:body>
                    <w:p><w:r><w:t>封面标题</w:t></w:r><w:drawing><a:blip r:embed="rIdLogo"/></w:drawing></w:p>
                    <w:p><w:r><w:br w:type="page"/></w:r></w:p>
                    <w:p><w:r><w:t>第二页正文</w:t></w:r><w:pict><v:imagedata r:id="rIdLogo"/></w:pict></w:p>
                </w:body></w:document>"#.as_bytes(),
            ),
            ("word/_rels/document.xml.rels", rels),
            ("word/media/logo.png", b"logo-bytes"),
        ]);
        let summary = summarize(Some(&extract_from_bytes(&v1).unwrap()), &extract_from_bytes(&v2).unwrap(), false);
        let img_blocks: Vec<&DiffBlock> = summary.blocks.iter().filter(|b| b.target_type == Some("image")).collect();
        assert_eq!(img_blocks.len(), 2, "duplicate logo must NOT be deduplicated");
        assert_eq!(img_blocks[0].kind, "added");
        assert_eq!(img_blocks[0].target_index, Some(1));
        assert_eq!(img_blocks[0].page, Some(1));
        assert_eq!(img_blocks[0].spans[0].text, "图片 1 · logo.png");
        assert_eq!(img_blocks[1].kind, "added");
        assert_eq!(img_blocks[1].target_index, Some(2));
        assert_eq!(img_blocks[1].page, Some(2));
        assert_eq!(img_blocks[1].spans[0].text, "图片 2 · logo.png");
    }

    #[test]
    fn table_inserted_between_existing_tables_gets_exact_index_and_page() {
        let make_tbl = |a: &str, b: &str| format!(
            r#"<w:tbl><w:tr><w:tc><w:p><w:r><w:t>{a}</w:t></w:r></w:p></w:tc><w:tc><w:p><w:r><w:t>{b}</w:t></w:r></w:p></w:tc></w:tr></w:tbl>"#
        );
        let v1 = build_docx(
            &format!(
                r#"<w:document><w:body>{}<w:p><w:r><w:lastRenderedPageBreak/></w:r></w:p>{}<w:sectPr/></w:body></w:document>"#,
                make_tbl("T1A", "T1B"),
                make_tbl("T3A", "T3B")
            ),
            None,
            None,
            &[],
        );
        let v2 = build_docx(
            &format!(
                r#"<w:document><w:body>{}<w:p><w:r><w:lastRenderedPageBreak/></w:r></w:p>{}<w:p><w:pPr><w:sectPr/></w:pPr></w:p>{}<w:sectPr/></w:body></w:document>"#,
                make_tbl("T1A", "T1B"),
                make_tbl("新表首格", "值"),
                make_tbl("T3A", "T3B")
            ),
            None,
            None,
            &[],
        );
        let summary = summarize(Some(&extract_from_bytes(&v1).unwrap()), &extract_from_bytes(&v2).unwrap(), false);
        let tbl_blocks: Vec<&DiffBlock> = summary.blocks.iter().filter(|b| b.target_type == Some("table")).collect();
        assert_eq!(tbl_blocks.len(), 1);
        assert_eq!(tbl_blocks[0].kind, "added");
        assert_eq!(tbl_blocks[0].target_index, Some(2));
        assert_eq!(tbl_blocks[0].page, Some(2));
        assert_eq!(tbl_blocks[0].spans[0].text, "表格 2（1×2） · 新表首格");

        // When tables_delta == 0, cell edits must NOT emit duplicate table cards.
        let v1_edit = build_docx(
            &format!(r#"<w:document><w:body>{}</w:body></w:document>"#, make_tbl("旧值", "B")),
            None,
            None,
            &[],
        );
        let v2_edit = build_docx(
            &format!(r#"<w:document><w:body>{}</w:body></w:document>"#, make_tbl("新值", "B")),
            None,
            None,
            &[],
        );
        let edit_summary = summarize(Some(&extract_from_bytes(&v1_edit).unwrap()), &extract_from_bytes(&v2_edit).unwrap(), false);
        assert!(!edit_summary.blocks.iter().any(|b| b.target_type == Some("table")));
    }

    #[test]
    fn chart_and_embedded_xlsx_emit_jumpable_chart_cards_with_page() {
        let doc = r#"<w:document><w:body>
            <w:p><w:r><w:t>前言</w:t></w:r></w:p>
            <w:p><w:r><w:br w:type="page"/></w:r></w:p>
            <w:p><w:r><w:t>图表说明</w:t></w:r><w:drawing><c:chart r:id="rIdCh1"/></w:drawing></w:p>
            <w:sectPr/>
        </w:body></w:document>"#.as_bytes();
        let doc_rels = br#"<Relationships>
            <Relationship Id="rIdCh1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/chart" Target="charts/chart1.xml"/>
        </Relationships>"#;
        let chart_rels = br#"<Relationships>
            <Relationship Id="rIdEmb" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/package" Target="../embeddings/data1.xlsx"/>
        </Relationships>"#;
        let chart_v1 = r#"<c:chartSpace><c:chart><c:title><c:tx><c:rich><a:t>旧标题</a:t></c:rich></c:tx></c:title>
            <c:plotArea><c:barChart><c:ser><c:tx><c:v>S1</c:v></c:tx><c:val><c:v>10</c:v></c:val></c:ser></c:barChart></c:plotArea></c:chart></c:chartSpace>"#.as_bytes();
        let chart_v2 = r#"<c:chartSpace><c:chart><c:title><c:tx><c:rich><a:t>新标题</a:t></c:rich></c:tx></c:title>
            <c:plotArea><c:barChart><c:ser><c:tx><c:v>S1</c:v></c:tx><c:val><c:v>25</c:v></c:val></c:ser></c:barChart></c:plotArea></c:chart></c:chartSpace>"#.as_bytes();
        let v1 = build_docx_parts(&[
            ("word/document.xml", doc),
            ("word/_rels/document.xml.rels", doc_rels),
            ("word/charts/chart1.xml", chart_v1),
            ("word/charts/_rels/chart1.xml.rels", chart_rels),
            ("word/embeddings/data1.xlsx", b"v1"),
        ]);
        let v2 = build_docx_parts(&[
            ("word/document.xml", doc),
            ("word/_rels/document.xml.rels", doc_rels),
            ("word/charts/chart1.xml", chart_v2),
            ("word/charts/_rels/chart1.xml.rels", chart_rels),
            ("word/embeddings/data1.xlsx", b"v2-updated"),
        ]);
        let summary = summarize(Some(&extract_from_bytes(&v1).unwrap()), &extract_from_bytes(&v2).unwrap(), false);
        let chart_blocks: Vec<&DiffBlock> = summary.blocks.iter().filter(|b| b.target_type == Some("chart")).collect();
        assert_eq!(chart_blocks.len(), 3);
        for block in &chart_blocks {
            assert_eq!(block.target_index, Some(1));
            assert_eq!(block.page, Some(2));
        }
        assert!(chart_blocks.iter().any(|b| b.kind == "modified" && b.section.as_deref() == Some("图表 1 · chart1")));
        assert!(chart_blocks.iter().any(|b| b.kind == "modified" && b.section.as_deref() == Some("图表 1 · data1.xlsx") && b.spans[0].text.starts_with("图表 1 · ")));
    }

    #[test]
    fn unpaginated_and_continuous_section_docs_omit_page_numbers() {
        let v1 = build_docx_parts(&[
            (
                "word/document.xml",
                br#"<w:document><w:body>
                    <w:p><w:r><w:t>Start</w:t></w:r></w:p>
                    <w:p><w:pPr><w:sectPr><w:type w:val="continuous"/></w:sectPr></w:pPr></w:p>
                    <w:p><w:r><w:t>End</w:t></w:r></w:p>
                    <w:sectPr/>
                </w:body></w:document>"#,
            ),
            (
                "word/_rels/document.xml.rels",
                br#"<Relationships>
                    <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="media/fig.png"/>
                </Relationships>"#,
            ),
        ]);
        let v2 = build_docx_parts(&[
            (
                "word/document.xml",
                br#"<w:document><w:body>
                    <w:p><w:r><w:t>Start</w:t></w:r><w:drawing><a:blip r:embed="rId1"/></w:drawing></w:p>
                    <w:p><w:pPr><w:sectPr><w:type w:val="continuous"/></w:sectPr></w:pPr></w:p>
                    <w:tbl><w:tr><w:tc><w:p><w:r><w:t>Cell</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
                    <w:sectPr/>
                </w:body></w:document>"#,
            ),
            (
                "word/_rels/document.xml.rels",
                br#"<Relationships>
                    <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="media/fig.png"/>
                </Relationships>"#,
            ),
            ("word/media/fig.png", b"png"),
        ]);
        let summary = summarize(Some(&extract_from_bytes(&v1).unwrap()), &extract_from_bytes(&v2).unwrap(), false);
        let img = summary.blocks.iter().find(|b| b.target_type == Some("image")).unwrap();
        let tbl = summary.blocks.iter().find(|b| b.target_type == Some("table")).unwrap();
        assert_eq!(img.page, None);
        assert_eq!(tbl.page, None);
        let json = serde_json::to_value(img).unwrap();
        assert!(json.get("page").is_none());
        assert_eq!(json["targetType"], "image");
        assert_eq!(json["targetIndex"], 1);
    }

    #[test]
    fn flat_opc_extracts_matching_objects_and_pages() {
        let opc = format!(
            r#"<pkg:package xmlns:pkg="http://schemas.microsoft.com/office/2006/xmlPackage">
              <pkg:part pkg:name="/word/document.xml"><pkg:xmlData>
                <w:document><w:body>
                  <w:p><w:drawing><a:blip r:embed="rIdLogo"/></w:drawing></w:p>
                  <w:p><w:r><w:br w:type="page"/></w:r></w:p>
                  <w:p><w:drawing><a:blip r:embed="rIdLogo"/></w:drawing><w:drawing><c:chart r:id="rIdCh1"/></w:drawing></w:p>
                  <w:tbl><w:tr><w:tc><w:p><w:r><w:t>OPC表</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
                  <w:sectPr/>
                </w:body></w:document>
              </pkg:xmlData></pkg:part>
              <pkg:part pkg:name="/word/_rels/document.xml.rels"><pkg:xmlData>
                <Relationships>
                  <Relationship Id="rIdLogo" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="media/logo.png"/>
                  <Relationship Id="rIdCh1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/chart" Target="charts/chart1.xml"/>
                </Relationships>
              </pkg:xmlData></pkg:part>
              <pkg:part pkg:name="/word/charts/chart1.xml"><pkg:xmlData><c:chartSpace/></pkg:xmlData></pkg:part>
              <pkg:part pkg:name="/word/charts/_rels/chart1.xml.rels"><pkg:xmlData>
                <Relationships>
                  <Relationship Id="rIdE" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/package" Target="../embeddings/sheet1.xlsx"/>
                </Relationships>
              </pkg:xmlData></pkg:part>
              <pkg:part pkg:name="/word/media/logo.png"><pkg:binaryData>{}</pkg:binaryData></pkg:part>
              <pkg:part pkg:name="/word/embeddings/sheet1.xlsx"><pkg:binaryData>{}</pkg:binaryData></pkg:part>
            </pkg:package>"#,
            encode_base64_wrapped(b"logo-bytes"),
            encode_base64_wrapped(b"xlsx-bytes"),
        );
        let doc = extract_from_bytes(opc.as_bytes()).unwrap();
        assert_eq!(doc.image_objects.len(), 2);
        assert_eq!((doc.image_objects[0].index, doc.image_objects[0].page), (1, Some(1)));
        assert_eq!((doc.image_objects[1].index, doc.image_objects[1].page), (2, Some(2)));
        assert_eq!(doc.chart_objects.len(), 1);
        assert_eq!((doc.chart_objects[0].index, doc.chart_objects[0].page), (1, Some(2)));
        assert_eq!(doc.table_objects.len(), 1);
        assert_eq!((doc.table_objects[0].index, doc.table_objects[0].page, doc.table_objects[0].preview.as_str()), (1, Some(2), "OPC表"));
        assert_eq!(doc.chart_embeddings.get("word/embeddings/sheet1.xlsx").map(String::as_str), Some("word/charts/chart1.xml"));
    }

    #[test]
    fn skips_mc_fallback_for_floating_captions_and_images() {
        let rels = br#"<Relationships>
            <Relationship Id="rIdImg" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="media/fig1.png"/>
        </Relationships>"#;
        let v1 = build_docx_parts(&[
            ("word/document.xml", r#"<w:document><w:body><w:p><w:r><w:t>正文</w:t></w:r></w:p></w:body></w:document>"#.as_bytes()),
            ("word/_rels/document.xml.rels", rels),
        ]);
        let v2 = build_docx_parts(&[
            (
                "word/document.xml",
                r#"<w:document><w:body>
                    <w:p><w:r><w:t>正文</w:t></w:r></w:p>
                    <w:p><w:r><mc:AlternateContent>
                        <mc:Choice Requires="wps">
                            <w:drawing><a:blip r:embed="rIdImg"/><wps:txbx><w:txbxContent><w:p><w:r><w:t>图 1 浮动题注</w:t></w:r></w:p></w:txbxContent></wps:txbx></w:drawing>
                        </mc:Choice>
                        <mc:Fallback>
                            <w:pict><v:imagedata r:id="rIdImg"/><v:textbox><w:txbxContent><w:p><w:r><w:t>图 1 浮动题注</w:t></w:r></w:p></w:txbxContent></v:textbox></w:pict>
                        </mc:Fallback>
                    </mc:AlternateContent></w:r></w:p>
                </w:body></w:document>"#.as_bytes(),
            ),
            ("word/_rels/document.xml.rels", rels),
            ("word/media/fig1.png", b"fig-bytes"),
        ]);
        let summary = summarize(Some(&extract_from_bytes(&v1).unwrap()), &extract_from_bytes(&v2).unwrap(), false);
        assert_eq!(summary.added_paragraphs, 1, "mc:Fallback must not duplicate caption paragraph");
        assert_eq!(summary.empty_paragraphs_delta, 0, "skipped mc:Fallback must not count blank paragraphs");
        let img_blocks: Vec<&DiffBlock> = summary.blocks.iter().filter(|b| b.target_type == Some("image")).collect();
        assert_eq!(img_blocks.len(), 1, "mc:Fallback v:imagedata must not duplicate image card");
        assert_eq!(img_blocks[0].target_index, Some(1));
        assert_eq!(summary.media_added, 1);

        // Changing only markup inside mc:Fallback keeps layout_fingerprint identical (metadata_only).
        let v2_fb_only = build_docx_parts(&[
            (
                "word/document.xml",
                r#"<w:document><w:body>
                    <w:p><w:r><w:t>正文</w:t></w:r></w:p>
                    <w:p><w:r><mc:AlternateContent>
                        <mc:Choice Requires="wps">
                            <w:drawing><a:blip r:embed="rIdImg"/><wps:txbx><w:txbxContent><w:p><w:r><w:t>图 1 浮动题注</w:t></w:r></w:p></w:txbxContent></wps:txbx></w:drawing>
                        </mc:Choice>
                        <mc:Fallback>
                            <w:pict><v:imagedata r:id="rIdImg"/><v:shape style="width:10pt"/><v:textbox><w:txbxContent><w:p><w:r><w:t>图 1 浮动题注</w:t></w:r></w:p></w:txbxContent></v:textbox></w:pict>
                        </mc:Fallback>
                    </mc:AlternateContent></w:r></w:p>
                </w:body></w:document>"#.as_bytes(),
            ),
            ("word/_rels/document.xml.rels", rels),
            ("word/media/fig1.png", b"fig-bytes"),
        ]);
        let fb_summary = summarize(Some(&extract_from_bytes(&v2).unwrap()), &extract_from_bytes(&v2_fb_only).unwrap(), false);
        assert!(fb_summary.metadata_only);
    }

    #[test]
    fn textbox_table_does_not_shift_main_story_table_index() {
        let v1 = build_docx(
            r#"<w:document><w:body><w:p><w:r><w:t>正文</w:t></w:r></w:p></w:body></w:document>"#,
            None,
            None,
            &[],
        );
        let v2 = build_docx(
            r#"<w:document><w:body>
                <w:p><w:r><w:drawing><wps:txbx><w:txbxContent>
                    <w:tbl><w:tr><w:tc><w:p><w:r><w:t>框内小表</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
                </w:txbxContent></wps:txbx></w:drawing></w:r></w:p>
                <w:tbl><w:tblPr><w:tblpPr w:leftFromText="180"/></w:tblPr><w:tr><w:tc><w:p><w:r><w:t>主表首格</w:t></w:r></w:p></w:tc></w:tr></w:tbl>
            </w:body></w:document>"#,
            None,
            None,
            &[],
        );
        let summary = summarize(Some(&extract_from_bytes(&v1).unwrap()), &extract_from_bytes(&v2).unwrap(), false);
        let main_tbl = summary.blocks.iter().find(|b| b.target_type == Some("table")).expect("main table card missing");
        assert_eq!(main_tbl.target_index, Some(1), "textbox table must not shift main-story doc.Tables index");
        assert!(main_tbl.spans[0].text.contains("主表首格"));
        let txbx_tbl = summary.blocks.iter().find(|b| b.kind == "added" && b.target_type.is_none() && b.spans[0].text.contains("文本框表格")).expect("textbox table card missing");
        assert_eq!(txbx_tbl.target_index, None);
        assert_eq!(txbx_tbl.anchor.as_deref(), Some("框内小表"));
        assert!(!txbx_tbl.spans[0].text.contains("表格 0"));
    }

    #[test]
    fn media_fingerprint_matching_ignores_renumbering_and_detects_pasted_existing_logo() {
        let img_a = b"image-alpha-bytes";
        let img_b = b"image-beta-bytes";
        let doc_v1 = r#"<w:document><w:body>
            <w:p><w:r><w:t>旧题注</w:t></w:r></w:p>
            <w:p><w:drawing><a:blip r:embed="rIdA"/></w:drawing></w:p>
            <w:p><w:drawing><a:blip r:embed="rIdB"/></w:drawing></w:p>
        </w:body></w:document>"#.as_bytes();
        let rels_v1 = br#"<Relationships>
            <Relationship Id="rIdA" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="media/image1.png"/>
            <Relationship Id="rIdB" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="media/image2.png"/>
        </Relationships>"#;
        let v1 = build_docx_parts(&[
            ("word/document.xml", doc_v1),
            ("word/_rels/document.xml.rels", rels_v1),
            ("word/media/image1.png", img_a),
            ("word/media/image2.png", img_b),
        ]);

        // WordOpenXML swaps media/image2.png -> media/image1.png with identical bytes while caption changes.
        let doc_renum = r#"<w:document><w:body>
            <w:p><w:r><w:t>新题注</w:t></w:r></w:p>
            <w:p><w:drawing><a:blip r:embed="rIdB"/></w:drawing></w:p>
            <w:p><w:drawing><a:blip r:embed="rIdA"/></w:drawing></w:p>
        </w:body></w:document>"#.as_bytes();
        let rels_renum = br#"<Relationships>
            <Relationship Id="rIdB" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="media/image1.png"/>
            <Relationship Id="rIdA" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="media/image2.png"/>
        </Relationships>"#;
        let v2_renum = build_docx_parts(&[
            ("word/document.xml", doc_renum),
            ("word/_rels/document.xml.rels", rels_renum),
            ("word/media/image1.png", img_b),
            ("word/media/image2.png", img_a),
        ]);
        let renum_summary = summarize(Some(&extract_from_bytes(&v1).unwrap()), &extract_from_bytes(&v2_renum).unwrap(), false);
        assert_eq!((renum_summary.media_added, renum_summary.media_removed, renum_summary.media_modified), (0, 0, 0));
        assert!(!renum_summary.blocks.iter().any(|b| b.target_type == Some("image")));
        assert_eq!(renum_summary.modified_paragraphs, 1);

        // Pasting a 2nd copy of an already-committed logo onto page 2 emits 1 added card with targetIndex=2, page=2.
        let doc_logo_v1 = r#"<w:document><w:body>
            <w:p><w:drawing><a:blip r:embed="rIdLogo"/></w:drawing></w:p>
            <w:p><w:r><w:br w:type="page"/></w:r></w:p>
            <w:p><w:r><w:t>第二页</w:t></w:r></w:p>
        </w:body></w:document>"#.as_bytes();
        let doc_logo_v2 = r#"<w:document><w:body>
            <w:p><w:drawing><a:blip r:embed="rIdLogo"/></w:drawing></w:p>
            <w:p><w:r><w:br w:type="page"/></w:r></w:p>
            <w:p><w:r><w:t>第二页</w:t></w:r><w:drawing><a:blip r:embed="rIdLogo"/></w:drawing></w:p>
        </w:body></w:document>"#.as_bytes();
        let rels_logo = br#"<Relationships>
            <Relationship Id="rIdLogo" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/image" Target="media/logo.png"/>
        </Relationships>"#;
        let l1 = build_docx_parts(&[("word/document.xml", doc_logo_v1), ("word/_rels/document.xml.rels", rels_logo), ("word/media/logo.png", img_a)]);
        let l2 = build_docx_parts(&[("word/document.xml", doc_logo_v2), ("word/_rels/document.xml.rels", rels_logo), ("word/media/logo.png", img_a)]);
        let paste_summary = summarize(Some(&extract_from_bytes(&l1).unwrap()), &extract_from_bytes(&l2).unwrap(), false);
        assert_eq!((paste_summary.media_added, paste_summary.media_removed, paste_summary.media_modified), (1, 0, 0));
        assert!(!paste_summary.format_only && !paste_summary.metadata_only);
        let img_cards: Vec<&DiffBlock> = paste_summary.blocks.iter().filter(|b| b.target_type == Some("image")).collect();
        assert_eq!(img_cards.len(), 1);
        assert_eq!(img_cards[0].kind, "added");
        assert_eq!(img_cards[0].target_index, Some(2));
        assert_eq!(img_cards[0].page, Some(2));

        // The same two-page result, but this time the original logo was on page 2.
        let original = r#"<w:document><w:body>
            <w:p><w:r><w:br w:type="page"/></w:r></w:p>
            <w:p><w:r><w:t>第二页</w:t></w:r><w:drawing><a:blip r:embed="rIdLogo"/></w:drawing></w:p>
        </w:body></w:document>"#.as_bytes();
        let before = build_docx_parts(&[("word/document.xml", original), ("word/_rels/document.xml.rels", rels_logo), ("word/media/logo.png", img_a)]);
        let summary = summarize(Some(&extract_from_bytes(&before).unwrap()), &extract_from_bytes(&l2).unwrap(), false);
        let card = summary.blocks.iter().find(|b| b.target_type == Some("image")).unwrap();
        assert_eq!((card.kind, card.target_index, card.page), ("added", Some(1), Some(1)));
    }

    #[test]
    fn media_standalone_logo_does_not_match_the_following_text_paragraph() {
        let doc = |body: &str| {
            let xml = format!("<w:document><w:body>{body}</w:body></w:document>");
            let rels = br#"<Relationships><Relationship Id="logo" Target="media/logo.png"/></Relationships>"#;
            extract_from_bytes(&build_docx_parts(&[
                ("word/document.xml", xml.as_bytes()),
                ("word/_rels/document.xml.rels", rels),
                ("word/media/logo.png", b"logo"),
            ])).unwrap()
        };
        let logo = r#"<w:p><w:drawing><a:blip r:embed="logo"/></w:drawing></w:p>"#;
        let page_break = r#"<w:p><w:r><w:br w:type="page"/></w:r></w:p>"#;
        let inline = r#"<w:p><w:pict><v:imagedata r:id="logo"/></w:pict><w:r><w:t>正文</w:t></w:r></w:p>"#;
        // Adding a caption after the original must not move the addition from page 2 to page 1.
        let old = doc(&format!("{logo}{page_break}<w:p><w:r><w:t>正文</w:t></w:r></w:p>"));
        let new = doc(&format!("{logo}<w:p><w:r><w:t>题注</w:t></w:r></w:p>{page_break}{inline}"));
        let summary = summarize(Some(&old), &new, false);
        let card = summary.blocks.iter().find(|b| b.target_type == Some("image")).unwrap();
        assert_eq!((card.kind, card.target_index, card.page), ("added", Some(2), Some(2)));

        // Without page hints, prepending either kind must keep the original match.
        for (original, inserted) in [(inline, logo), (logo, inline)] {
            let summary = summarize(Some(&doc(original)), &doc(&format!("{inserted}{original}")), false);
            let card = summary.blocks.iter().find(|b| b.target_type == Some("image")).unwrap();
            assert_eq!((card.kind, card.target_index), ("added", Some(1)));
        }
    }

    #[test]
    fn media_prepend_uses_aligned_paragraph_even_when_pages_shift() {
        let doc = |prefix: &str| {
            let xml = format!(r#"<w:document><w:body>{prefix}
                <w:p><w:r><w:t>原图</w:t></w:r><w:drawing><a:blip r:embed="logo"/></w:drawing></w:p>
            </w:body></w:document>"#);
            let rels = br#"<Relationships><Relationship Id="logo" Target="media/logo.png"/></Relationships>"#;
            extract_from_bytes(&build_docx_parts(&[
                ("word/document.xml", xml.as_bytes()),
                ("word/_rels/document.xml.rels", rels),
                ("word/media/logo.png", b"logo"),
            ])).unwrap()
        };
        let old = doc("");
        let new = doc(r#"<w:p><w:r><w:t>新图</w:t></w:r><w:drawing><a:blip r:embed="logo"/></w:drawing></w:p>
            <w:p><w:r><w:br w:type="page"/></w:r></w:p>"#);
        let summary = summarize(Some(&old), &new, false);
        assert_eq!((summary.media_added, summary.media_removed, summary.media_modified), (1, 0, 0));
        let card = summary.blocks.iter().find(|b| b.target_type == Some("image")).unwrap();
        assert_eq!((card.target_index, card.anchor.as_deref()), (Some(1), Some("新图")));
    }

    #[test]
    fn media_batch_replacement_consumes_each_old_occurrence_once() {
        let mut old = DocContent::default();
        let mut new = DocContent::default();
        for i in 0..256 {
            let part = format!("word/media/{i}.png");
            old.media.insert(part.clone(), i as u64);
            old.image_objects.push(MediaObject { index: i + 1, page: Some(i + 1), part, ..Default::default() });
        }
        // Match the last part first, then consume part 0 via fallback. Replacing part 0
        // must now consume part 1, leaving only part 2 as a removal.
        for i in (3..256).rev().chain([256, 0]) {
            let part = format!("word/media/{i}.png");
            new.media.insert(part.clone(), 1000 + i as u64);
            new.image_objects.push(MediaObject { index: new.image_objects.len() + 1, part, ..Default::default() });
        }
        let diff = diff_media(&old, &new, &[]);
        assert_eq!((diff.added, diff.removed, diff.modified), (0, 1, 255));
        assert_eq!(diff.blocks.last().unwrap().page, Some(3));
    }
}
