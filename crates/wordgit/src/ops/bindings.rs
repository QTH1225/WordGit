//! Local history inventory and explicit, reversible association changes.
use super::*;
use std::fs;

#[derive(Deserialize, Default)]
#[serde(default)]
pub struct BindingRequest {
    action: String,
    document: String,
    target: String,
    key: String,
    token: String,
}

struct Entry {
    repo: Repo,
    path: Option<PathBuf>,
    archived: bool,
    key: String,
    binding: Option<identity::Binding>,
}

fn stale() -> Error {
    Error::invalid(t!("ops.historyChanged"))
}

fn key(repo: &Repo) -> Result<String> {
    let id = identity::load(repo)?.map(|b| b.id).unwrap_or_default();
    Ok(history::sha256_hex(format!("{:?}/{:?}/{}", repo.path(), repo.file().map(|f| &f.id), id).as_bytes()))
}

fn missing(path: &Path) -> bool {
    matches!(path.try_exists(), Ok(false))
}

impl Context {
    fn standalone(&self, path: &Path) -> Result<Repo> {
        Repo::for_document(path, &self.paths.repositories(), self.git_path().as_deref(), None)
    }

    // Inspection must not adopt/import files before the user has chosen a history.
    pub(super) fn bound_repo(&self, path: &Path) -> Result<Option<Repo>> {
        if let Some(project) = self.find_project(path)? {
            if let Some(file) = project.registered(path)? {
                return Ok(Some(project.file_repo(file)?));
            }
        }
        let r = self.standalone(path)?;
        Ok(r.exists().then_some(r))
    }

    fn inventory(&self) -> Result<Vec<Entry>> {
        let root = self.paths.repositories();
        let mut entries = vec![];
        let git = self.git_path();
        for (dir, archived) in [(root.clone(), false), (root.join("archived"), true), (root.join("retired"), true)] {
            if missing(&dir) {
                continue;
            }
            if dir.symlink_metadata()?.file_type().is_symlink() {
                continue;
            }
            for item in fs::read_dir(dir)? {
                let item = item?;
                let path = item.path();
                if !item.file_type()?.is_dir() || path.extension().is_none_or(|s| s != "git") || !path.join("HEAD").is_file() {
                    continue;
                }
                let repo = Repo::open(path.clone(), git.as_deref(), None)?;
                if path.join("wordgit-project.json").is_file() {
                    for (p, file, hidden) in Project::inventory(&path)? {
                        let scoped = repo.clone().with_file(file)?;
                        entries.push(Entry {
                            key: key(&scoped)?,
                            binding: identity::load(&scoped)?,
                            repo: scoped,
                            path: Some(p),
                            archived: hidden,
                        });
                    }
                } else if !item.file_name().to_string_lossy().starts_with(project::REPOSITORY_PREFIX) {
                    let binding = identity::load(&repo)?;
                    entries.push(Entry { key: key(&repo)?, path: binding.as_ref().map(|b| b.path.clone()), repo, binding, archived });
                }
            }
        }
        Ok(entries)
    }

    // A match suggests a move. Copies with the original still present never qualify.
    pub(super) fn possible_move(&self, document: &Path) -> Result<bool> {
        let mut checksum = None;
        for entry in self.inventory()? {
            if entry.archived || entry.repo.file().is_some() {
                continue;
            }
            let Some(binding) = entry.binding else { continue };
            if !missing(&binding.path) {
                continue;
            }
            if checksum.is_none() {
                checksum = Some(fsutil::file_checksum(document)?)
            }
            if checksum.as_ref() == Some(&binding.checksum) {
                return Ok(true);
            }
        }
        Ok(false)
    }

    fn safe_binding_change(&self, path: &Path, allow_pending_review: bool) -> Result<()> {
        if self.paths.is_session_file(path) || PendingReview::load(&self.paths, path)?.is_some() {
            return Err(Error::invalid(t!("storage.docSession")));
        }
        if self.has_pending_plan_for(path) {
            return Err(Error::invalid(t!("history.busy")));
        }
        if !allow_pending_review && self.has_pending_review_for(path) {
            let name = path.file_name().and_then(|n| n.to_str()).unwrap_or_default();
            return Err(Error::invalid(t!("binding.pendingMerge", name = name)));
        }
        Ok(())
    }

    fn detach_pending_reviews(&self, original: &Path) {
        // Rename only the `.wordgit` sidecar so the old draft file itself stays untouched in
        // sessions/ while no longer binding to (or locking) the brand-new document at this path.
        for meta in self.pending_reviews_for(original) {
            let detached = meta.with_extension("wordgit.detached");
            let _ = fs::rename(&meta, &detached);
        }
    }

    fn move_history(&self, repo: &Repo, target: &Path, document: Option<&Path>) -> Result<()> {
        if !missing(target) || !repo.exists() {
            return Err(stale());
        }
        self.maintenance.unschedule(repo.path());
        {
            let _guard = repo.lock()?;
            let _pack =
                fsutil::try_lock(&repo.path().join("wordgit-repack.lock"))?.ok_or_else(|| Error::invalid(t!("history.compacting")))?;
            if journal::path_for(repo).exists() {
                return Err(Error::invalid(t!("project.recoveryPending")));
            }
        }
        fs::create_dir_all(target.parent().ok_or_else(stale)?)?;
        fs::rename(repo.path(), target)?;
        if let Some(document) = document {
            let moved = Repo::open(target.to_owned(), self.git_path().as_deref(), None)?;
            if let Err(error) = identity::bind(&moved, document) {
                fs::rename(target, repo.path())?;
                return Err(error);
            }
        }
        Ok(())
    }

    fn binding_token(&self, doc: &Path, repo: Option<&Repo>) -> Result<String> {
        let source = match repo {
            Some(repo) => format!("{}/{:?}", key(repo)?, repo.head()?),
            None => String::new(),
        };
        Ok(history::sha256_hex(format!("{doc:?}/{source}/{}", fsutil::file_checksum(doc)?).as_bytes()))
    }

    fn rename_binding(&self, req: &BindingRequest) -> Result<Value> {
        let before = req.action == "beforeRename";
        let source = fsutil::full_path(Path::new(&req.document));
        let target = fsutil::full_path(Path::new(&req.target));
        if source.parent() != target.parent()
            || [&source, &target].iter().any(|p| p.extension().is_none_or(|e| !e.eq_ignore_ascii_case("docx")))
        {
            return Err(stale());
        }
        self.safe_binding_change(&source, false)?;
        self.safe_binding_change(&target, false)?;
        let same = fsutil::same_path(&source, &target);
        let repo = self.bound_repo(&source)?;
        if !same && (self.bound_repo(&target)?.is_some() || !missing(self.standalone(&target)?.path())) {
            return Err(Error::invalid(t!("project.relinkHasHistory", path = target.display())));
        }
        let Some(repo) = repo else { return Ok(json!({"token":""})) };
        if journal::path_for(&repo).exists() {
            return Err(Error::invalid(t!("project.recoveryPending")));
        }
        if before {
            identity::check(&repo, &document_path(&req.document)?)?;
            return Ok(json!({"token":key(&repo)?}));
        }
        if key(&repo)? != req.token || (!same && !missing(&source)) {
            return Err(stale());
        }
        document_path(&req.target)?;
        if same {
            identity::bind(&repo, &target)?;
        } else if let Some(file) = repo.file() {
            let project = self.find_project(&target)?.ok_or_else(stale)?;
            project.relink(&file.id, &target, &repo.lock()?)?;
        } else {
            self.move_history(&repo, self.standalone(&target)?.path(), Some(&target))?;
        }
        Ok(json!({}))
    }

    pub fn bindings(&self, req: &BindingRequest) -> Result<Value> {
        if matches!(req.action.as_str(), "beforeRename" | "rename") {
            return self.rename_binding(req);
        }
        if req.action == "detail" {
            let entry = self.inventory()?.into_iter().find(|e| e.key == req.key).ok_or_else(stale)?;
            let history = entry.repo.history(None)?;
            let detail =
                history.iter().take(100).map(|r| format!("{}  {}  {}", r.date_text, r.short_id, r.subject)).collect::<Vec<_>>().join("\n");
            return Ok(json!({"detail":detail,"branches":entry.repo.branches(None)?,"count":history.len()}));
        }
        let path = document_path(&req.document).ok().filter(|p| !self.paths.is_session_file(p));
        let current = path.as_deref().map(|p| self.bound_repo(p)).transpose()?.flatten();
        let current_key = current.as_ref().map(key).transpose()?.unwrap_or_default();
        let project = path.as_deref().map(|p| self.find_project(p)).transpose()?.flatten();
        let project_dir = project.as_ref().map(|p| p.repo()).transpose()?;
        let token = path.as_deref().map(|p| self.binding_token(p, current.as_ref())).transpose()?.unwrap_or_default();
        let has_history = current.as_ref().map(|r| r.head()).transpose()?.flatten().is_some();
        let can_attach = current.is_none() || (!has_history && current.as_ref().is_some_and(|r| r.file().is_some()));
        let conflict = match (&current, &path) {
            (Some(r), Some(p)) => identity::conflict(r, p)?,
            _ => false,
        };
        if req.action == "list" {
            let mut rows = vec![];
            let hash = if can_attach { path.as_deref().map(fsutil::file_checksum).transpose()? } else { None };
            for entry in self.inventory()? {
                let active = entry.key == current_key;
                let source = if active { path.as_ref() } else { entry.path.as_ref() };
                let gone = source.is_some_and(|p| missing(p));
                let same_scope = match (&project_dir, entry.repo.file()) {
                    (None, None) => true,
                    (Some(repo), Some(_)) => repo.path() == entry.repo.path() && (current.is_none() || entry.archived),
                    (Some(_), None) => current.is_none() && entry.archived,
                    _ => false,
                };
                let can_link = path.is_some() && !active && can_attach && same_scope && (entry.archived || gone || source.is_none());
                let matched =
                    can_link && gone && !entry.archived && entry.binding.as_ref().is_some_and(|b| Some(&b.checksum) == hash.as_ref());
                let state = if active && conflict {
                    t!("binding.suspect")
                } else if active {
                    t!("binding.current")
                } else if entry.archived {
                    t!("binding.archived")
                } else if matched {
                    t!("binding.moved")
                } else if gone {
                    t!("binding.missing")
                } else if source.is_none() {
                    t!("binding.unknown")
                } else {
                    t!("binding.linked")
                };
                let name = source.map(PathBuf::as_path).unwrap_or_else(|| entry.repo.path()).display();
                let label = format!("[{state}] {name}  ·  {}", &entry.key[..8]);
                rows.push(json!({"key":entry.key,"label":label,"canLink":can_link,"current":active,"matched":matched,
                    "original":entry.binding.map(|b|b.original),"archived":entry.archived}));
            }
            rows.sort_by_key(|r| (r["current"] != true, r["matched"] != true, r["label"].as_str().unwrap_or_default().to_lowercase()));
            return Ok(json!({"rows":rows,"token":token,"conflict":conflict,"canStart":has_history,"document":path}));
        }

        let doc = path.ok_or_else(stale)?;
        if req.token != token {
            return Err(stale());
        }
        let allow_detach_reviews = req.action == "start" && conflict;
        self.safe_binding_change(&doc, allow_detach_reviews)?;
        if current.as_ref().is_some_and(|r| journal::path_for(r).exists()) {
            return Err(Error::invalid(t!("project.recoveryPending")));
        }
        match req.action.as_str() {
            "inherit" | "start" if has_history => {
                let repo = current.ok_or_else(stale)?;
                if req.action == "inherit" {
                    let _guard = repo.lock()?;
                    identity::bind(&repo, &doc)?;
                } else if repo.file().is_some() {
                    project.ok_or_else(stale)?.switch_history(&doc, None, &repo.lock()?)?;
                    if allow_detach_reviews {
                        self.detach_pending_reviews(&doc);
                    }
                } else {
                    identity::remember_legacy(&repo, &doc)?;
                    let target = self.paths.repositories().join("archived").join(format!("{}.git", wordgit_core::random_hex(16)));
                    self.move_history(&repo, &target, None)?;
                    if allow_detach_reviews {
                        self.detach_pending_reviews(&doc);
                    }
                }
            }
            "link" if can_attach => {
                let entry = self.inventory()?.into_iter().find(|e| e.key == req.key && e.key != current_key).ok_or_else(stale)?;
                if !entry.archived {
                    if let Some(old) = &entry.path {
                        if !missing(old) {
                            return Err(stale());
                        }
                        self.safe_binding_change(old, false)?;
                    }
                }
                match (project, entry.repo.file()) {
                    (None, None) => self.move_history(&entry.repo, self.standalone(&doc)?.path(), Some(&doc))?,
                    (Some(_), None) if current.is_none() && entry.archived => {
                        self.move_history(&entry.repo, self.standalone(&doc)?.path(), Some(&doc))?
                    }
                    (Some(project), Some(file)) if project.repo()?.path() == entry.repo.path() => {
                        let lock = entry.repo.lock()?;
                        if journal::path_for(&entry.repo).exists() {
                            return Err(Error::invalid(t!("project.recoveryPending")));
                        }
                        if entry.archived {
                            project.switch_history(&doc, Some(&file.id), &lock)?;
                        } else {
                            project.relink(&file.id, &doc, &lock)?;
                        }
                    }
                    _ => return Err(stale()),
                }
            }
            _ => return Err(stale()),
        }
        Ok(json!({"changed":true}))
    }
}

#[cfg(test)]
mod tests {
    use super::super::tests::{make_test_docx, test_context};
    use super::*;

    fn commit(ctx: &Context, path: &Path) -> Result<Value> {
        ctx.commit(&serde_json::from_value(json!({"document":path,"message":"draft","author":"Tester"})).unwrap())
    }

    fn request(ctx: &Context, doc: &Path, action: &str, key: &str, token: &str) -> Result<Value> {
        ctx.bindings(&BindingRequest {
            action: action.into(),
            document: doc.display().to_string(),
            key: key.into(),
            token: token.into(),
            ..Default::default()
        })
    }

    fn replacement(project: bool) {
        let (root, ctx) = test_context("replacement");
        let dir = root.join("docs");
        fs::create_dir_all(&dir).unwrap();
        let path = dir.join("sample.docx");
        let other = dir.join("other.docx");
        fs::write(&path, make_test_docx("old")).unwrap();
        fs::write(&other, make_test_docx("other")).unwrap();
        if project {
            Project::create(&dir, &ctx.paths.repositories(), None, None).unwrap();
        }
        let old = commit(&ctx, &path).unwrap()["commit"].clone();
        let unaffected = commit(&ctx, &other).unwrap()["commit"].clone();
        fs::rename(&path, dir.join("old.tmp")).unwrap();
        let new = make_test_docx("replacement");
        fs::write(&path, &new).unwrap();
        assert!(commit(&ctx, &path).is_err());
        let list = request(&ctx, &path, "list", "", "").unwrap();
        assert_eq!(list["conflict"], true);
        let token = list["token"].as_str().unwrap();
        assert!(request(&ctx, &path, "start", "", "stale").is_err());
        if !project {
            assert!(ctx
                .delete_document_history(&DeleteDocumentHistoryRequest {
                    document: path.display().to_string(),
                    confirm_name: "sample.docx".into(),
                    acknowledged: true
                })
                .is_err());
        }
        request(&ctx, &path, "start", "", token).unwrap();
        let list = request(&ctx, &path, "list", "", "").unwrap();
        let row = list["rows"].as_array().unwrap().iter().find(|r| r["archived"] == true).unwrap();
        assert_eq!(row["canLink"], true);
        let key = row["key"].as_str().unwrap();
        assert_eq!(request(&ctx, &path, "detail", key, "").unwrap()["count"], 1);
        request(&ctx, &path, "link", key, list["token"].as_str().unwrap()).unwrap();
        assert_eq!(fs::read(&path).unwrap(), new);
        assert_eq!(ctx.bound_repo(&path).unwrap().unwrap().head().unwrap().unwrap(), old);
        assert_eq!(ctx.bound_repo(&other).unwrap().unwrap().head().unwrap().unwrap(), unaffected);
        let list = request(&ctx, &path, "list", "", "").unwrap();
        request(&ctx, &path, "start", "", list["token"].as_str().unwrap()).unwrap();
        commit(&ctx, &path).unwrap();
        let repo = ctx.bound_repo(&path).unwrap().unwrap();
        assert_eq!(repo.history(None).unwrap().len(), 1);
        fsutil::remove_dir_force(&root).unwrap();
    }

    #[test]
    fn standalone_replacement() {
        replacement(false)
    }
    #[test]
    fn project_replacement() {
        replacement(true)
    }

    #[test]
    fn concurrent_status_after_restore_keeps_binding() {
        let (root, ctx) = test_context("restore-status");
        let doc = root.join("active.docx");
        fs::write(&doc, make_test_docx("saved")).unwrap();
        commit(&ctx, &doc).unwrap();
        let repo = ctx.bound_repo(&doc).unwrap().unwrap();
        let original = identity::load(&repo).unwrap().unwrap().id;
        // The pane and the restore command both refresh status after the atomic swap.
        let staged = root.join("restore.tmp");
        fs::copy(&doc, &staged).unwrap();
        fs::rename(staged, &doc).unwrap();
        let barrier = std::sync::Barrier::new(8);
        std::thread::scope(|scope| {
            for _ in 0..8 {
                scope.spawn(|| {
                    barrier.wait();
                    identity::check(&repo, &doc).unwrap();
                });
            }
        });
        assert_eq!(identity::load(&repo).unwrap().unwrap().id, original);
        fsutil::remove_dir_force(&root).unwrap();
    }

    #[test]
    fn move_and_rename() {
        let (root, ctx) = test_context("rename");
        let path = root.join("a.docx");
        let moved = root.join("b.docx");
        fs::write(&path, make_test_docx("hello")).unwrap();
        let old = commit(&ctx, &path).unwrap()["commit"].clone();
        fs::copy(&path, &moved).unwrap();
        assert!(!ctx.possible_move(&moved).unwrap());
        fs::remove_file(&moved).unwrap();
        fs::rename(&path, &moved).unwrap();
        assert!(ctx.possible_move(&moved).unwrap());
        let list = request(&ctx, &moved, "list", "", "").unwrap();
        let row = &list["rows"][0];
        assert_eq!(row["matched"], true);
        request(&ctx, &moved, "link", row["key"].as_str().unwrap(), list["token"].as_str().unwrap()).unwrap();
        let mut rename = BindingRequest {
            action: "beforeRename".into(),
            document: moved.display().to_string(),
            target: path.display().to_string(),
            ..Default::default()
        };
        rename.token = ctx.bindings(&rename).unwrap()["token"].as_str().unwrap().to_owned();
        fs::rename(&moved, &path).unwrap();
        rename.action = "rename".into();
        ctx.bindings(&rename).unwrap();
        assert_eq!(ctx.bound_repo(&path).unwrap().unwrap().head().unwrap().unwrap(), old);
        fsutil::remove_dir_force(&root).unwrap();
    }

    #[test]
    fn legacy_conflict_blocks_import_until_confirmed() {
        let (root, ctx) = test_context("legacy");
        let folder = root.join("project");
        fs::create_dir_all(&folder).unwrap();
        let doc = folder.join("paper.docx");
        fs::write(&doc, make_test_docx("old")).unwrap();
        let legacy = ctx.standalone(&doc).unwrap();
        let initial = legacy.commit_file(&doc, "old", "Tester", None, None, None, None).unwrap();
        assert!(identity::load(&legacy).unwrap().is_none());
        fs::write(&doc, make_test_docx("new")).unwrap();
        let project = Project::create(&folder, &ctx.paths.repositories(), None, None).unwrap();
        let repo = project.repo().unwrap();
        project.adopt_all(&repo.lock().unwrap()).unwrap();
        assert!(project.registered(&doc).unwrap().is_none());
        assert!(project.resolve(&doc).is_err());
        let list = request(&ctx, &doc, "list", "", "").unwrap();
        assert_eq!(list["conflict"], true);
        request(&ctx, &doc, "inherit", "", list["token"].as_str().unwrap()).unwrap();
        let resolved = project.resolve(&doc).unwrap();
        assert!(resolved.registered);
        assert_eq!(project.file_repo(resolved.file).unwrap().head().unwrap(), initial);
        fsutil::remove_dir_force(&root).unwrap();
    }

    #[test]
    fn office_atomic_save_and_same_minute_replacement() {
        fn office(body: &str, root: &str) -> Vec<u8> {
            let mut zip = docx::ZipWriter::new(Vec::new());
            for (name, xml) in [
                ("[Content_Types].xml", "<Types/>"),
                ("_rels/.rels", "<Relationships/>"),
                ("word/document.xml", body),
                ("docProps/core.xml", "<dcterms:created>2026-12-15T10:30:00Z</dcterms:created>"),
                ("word/settings.xml", &format!("<w:rsidRoot w:val=\"{root}\"/>")),
            ] {
                let mut entry = zip.start_entry(name).unwrap();
                zip.write_entry(&mut entry, xml.as_bytes()).unwrap();
                zip.end_entry(entry).unwrap();
            }
            zip.finish().unwrap()
        }
        let (root, ctx) = test_context("office");
        let doc = root.join("doc.docx");
        let tmp = root.join("save.tmp");
        fs::write(&doc, office("old", "AAAA0001")).unwrap();
        commit(&ctx, &doc).unwrap();
        fs::write(&tmp, office("editing", "AAAA0001")).unwrap();
        fs::rename(&tmp, &doc).unwrap();
        commit(&ctx, &doc).unwrap();
        fs::write(&tmp, office("different", "BBBB0002")).unwrap();
        fs::rename(&tmp, &doc).unwrap();
        assert!(commit(&ctx, &doc).is_err());
        fsutil::remove_dir_force(&root).unwrap();
    }

    #[test]
    fn legacy_uncommitted_office_edits_auto_bind_while_replacement_still_blocks() {
        fn office_chunked(body: &str, root: &str, padding_seed: u8) -> Vec<u8> {
            let mut zip = docx::ZipWriter::new(Vec::new());
            // Large media payload pushes ZIP central directory and trailing XML parts across multiple CDC chunks.
            let media: Vec<u8> = (0..(96 * 1024)).map(|i| ((i as u8).wrapping_mul(31)).wrapping_add(padding_seed)).collect();
            for (name, bytes) in [
                ("[Content_Types].xml", b"<Types/>".as_slice()),
                ("_rels/.rels", b"<Relationships/>".as_slice()),
                ("word/media/image1.bin", media.as_slice()),
                ("word/document.xml", body.as_bytes()),
                ("docProps/core.xml", b"<cp:coreProperties><dcterms:created>2026-12-11T09:01:00Z</dcterms:created></cp:coreProperties>".as_slice()),
            ] {
                let mut entry = zip.start_entry(name).unwrap();
                zip.write_entry(&mut entry, bytes).unwrap();
                zip.end_entry(entry).unwrap();
            }
            let settings = format!("<w:settings><w:rsidRoot w:val=\"{root}\"/></w:settings>");
            let mut entry = zip.start_entry("word/settings.xml").unwrap();
            zip.write_entry(&mut entry, settings.as_bytes()).unwrap();
            zip.end_entry(entry).unwrap();
            zip.finish().unwrap()
        }

        let (root, ctx) = test_context("legacy-office-upgrade");
        // Case 1: Pre-upgrade legacy repo (no wordgit-document.json) with normal uncommitted edits on the SAME document.
        let doc = root.join("paper.docx");
        fs::write(&doc, office_chunked("draft v1", "004E6833", 7)).unwrap();
        let legacy = ctx.standalone(&doc).unwrap();
        let initial = legacy.commit_file(&doc, "initial", "Tester", None, None, None, None).unwrap().unwrap();
        assert!(identity::load(&legacy).unwrap().is_none());
        // Edit & save locally without committing (changes file size & SHA-256, keeps Office creation identity).
        fs::write(&doc, office_chunked("draft v1 with unsaved-to-git edits", "004E6833", 7)).unwrap();
        assert!(!identity::conflict(&legacy, &doc).unwrap());
        let status = ctx.status(&serde_json::from_value(json!({"document": doc})).unwrap()).unwrap();
        assert_eq!(status["head"].as_str(), Some(initial.as_str()));
        assert!(identity::load(&legacy).unwrap().is_some(), "successful status must persist wordgit-document.json");

        // Case 2: Pre-upgrade legacy repo replaced by a genuinely different Office document at the same path.
        let replaced = root.join("replaced.docx");
        fs::write(&replaced, office_chunked("original doc", "004E6833", 11)).unwrap();
        let legacy2 = ctx.standalone(&replaced).unwrap();
        legacy2.commit_file(&replaced, "old", "Tester", None, None, None, None).unwrap();
        assert!(identity::load(&legacy2).unwrap().is_none());
        fs::write(&replaced, office_chunked("brand new doc", "9999ABCD", 11)).unwrap();
        assert!(identity::conflict(&legacy2, &replaced).unwrap());
        let err = ctx.status(&serde_json::from_value(json!({"document": replaced})).unwrap()).unwrap_err();
        assert_eq!(crate::hints::classify(&err).code, "binding_conflict");
        fsutil::remove_dir_force(&root).unwrap();
    }

    #[test]
    fn conflicting_start_detaches_old_merge_draft_and_non_conflicting_reports_pending_merge() {
        let (root, ctx) = test_context("stale-merge-draft");
        let dir = root.join("docs");
        fs::create_dir_all(&dir).unwrap();
        let path = dir.join("draft.docx");
        fs::write(&path, make_test_docx("old")).unwrap();
        let old_head = commit(&ctx, &path).unwrap()["commit"].as_str().unwrap().to_owned();

        let session = ctx.paths.new_session().unwrap();
        let merge_draft = session.join("draft-分支合并稿.docx");
        fs::write(&merge_draft, make_test_docx("merge")).unwrap();
        PendingReview {
            original: path.clone(),
            branch: "main".into(),
            source_branch: Some("review".into()),
            ..Default::default()
        }
        .save(&merge_draft, &old_head)
        .unwrap();

        // While it is still the SAME document, binding changes must report pending merge (not busy).
        let list = request(&ctx, &path, "list", "", "").unwrap();
        assert_eq!(list["conflict"], false);
        let err = request(&ctx, &path, "start", "", list["token"].as_str().unwrap()).unwrap_err();
        assert_eq!(err.to_string(), t!("binding.pendingMerge", name = "draft.docx"));
        assert_ne!(err.to_string(), t!("history.busy"));

        // Once replaced by a genuinely different file at the same path, "start fresh" must succeed,
        // archive the old history, detach only the `.wordgit` sidecar, and preserve the draft file.
        fs::rename(&path, dir.join("old.tmp")).unwrap();
        fs::write(&path, make_test_docx("brand-new")).unwrap();
        let list = request(&ctx, &path, "list", "", "").unwrap();
        assert_eq!(list["conflict"], true);
        request(&ctx, &path, "start", "", list["token"].as_str().unwrap()).unwrap();

        assert!(ctx.pending_reviews_for(&path).is_empty());
        assert!(merge_draft.is_file());
        assert!(merge_draft.with_extension("docx.wordgit.detached").is_file());
        assert!(PendingReview::load(&ctx.paths, &merge_draft).unwrap().is_none());
        assert_eq!(ctx.paths.clean_sessions(0), 0, "detached merge draft must remain preserved");
        assert!(merge_draft.is_file());

        // Brand-new document at the same path commits cleanly without stale lock interference.
        commit(&ctx, &path).unwrap();
        let repo = ctx.bound_repo(&path).unwrap().unwrap();
        assert_eq!(repo.history(None).unwrap().len(), 1);
        fsutil::remove_dir_force(&root).unwrap();
    }

    #[test]
    fn completed_merge_draft_does_not_block_binding_changes() {
        let (root, ctx) = test_context("completed-merge-draft");
        let dir = root.join("docs");
        fs::create_dir_all(&dir).unwrap();
        let path = dir.join("draft.docx");
        fs::write(&path, make_test_docx("old")).unwrap();
        let head = commit(&ctx, &path).unwrap()["commit"].as_str().unwrap().to_owned();

        // 合并写回成功后的审阅稿记录留在 sessions 里（source_branch / 标记已清空），不应再阻塞重新绑定历史。
        let session = ctx.paths.new_session().unwrap();
        let merge_draft = session.join("draft-分支合并稿.docx");
        fs::write(&merge_draft, make_test_docx("merge")).unwrap();
        PendingReview { original: path.clone(), branch: "main".into(), ..Default::default() }
            .save(&merge_draft, &head)
            .unwrap();

        assert!(!PendingReview::load(&ctx.paths, &merge_draft).unwrap().unwrap().is_pending_merge());
        assert!(ctx.pending_reviews_for(&path).is_empty());
        let list = request(&ctx, &path, "list", "", "").unwrap();
        request(&ctx, &path, "inherit", "", list["token"].as_str().unwrap()).unwrap();
        fsutil::remove_dir_force(&root).unwrap();
    }
}
