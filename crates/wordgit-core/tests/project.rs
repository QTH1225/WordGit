//! Project folders end to end against a real `git`: independent per-document histories in one
//! repository, moved documents, imported standalone histories, two clients collaborating through
//! one remote, and remote paths that must not escape the project folder.

use std::path::{Path, PathBuf};
use std::process::Command;
use std::sync::atomic::AtomicBool;
use wordgit_core::docx::ZipWriter;
use wordgit_core::history::Repo;
use wordgit_core::project::{self, Project, MARKER};

struct Sandbox {
    root: PathBuf,
}

impl Sandbox {
    fn new(name: &str) -> Sandbox {
        let root = std::env::temp_dir().join(format!("wordgit-project-{name}-{}", wordgit_core::random_hex(4)));
        std::fs::create_dir_all(&root).unwrap();
        Sandbox { root }
    }

    /// One computer's data directory.
    fn storage(&self, client: &str) -> PathBuf {
        self.root.join(client).join("repositories")
    }

    fn folder(&self, name: &str) -> PathBuf {
        let folder = self.root.join(name);
        std::fs::create_dir_all(&folder).unwrap();
        folder
    }
}

impl Drop for Sandbox {
    fn drop(&mut self) {
        let _ = std::fs::remove_dir_all(&self.root);
    }
}

fn picture(seed: u32, size: usize) -> Vec<u8> {
    let mut state = seed;
    (0..size)
        .map(|_| {
            state = state.wrapping_mul(1_664_525).wrapping_add(1_013_904_223);
            (state >> 24) as u8
        })
        .collect()
}

fn fixture(text: &str) -> Vec<u8> {
    let mut zip = ZipWriter::new(Vec::new());
    for (name, body) in [
        ("[Content_Types].xml", b"<?xml version=\"1.0\"?><Types/>".to_vec()),
        ("_rels/.rels", b"<Relationships/>".to_vec()),
        ("word/document.xml", format!("<w:document><w:body><w:p><w:t>{text}</w:t></w:p></w:body></w:document>").into_bytes()),
        ("word/media/image1.png", picture(3, 200 * 1024)),
    ] {
        let mut entry = zip.start_entry(name).unwrap();
        zip.write_entry(&mut entry, &body).unwrap();
        zip.end_entry(entry).unwrap();
    }
    zip.finish().unwrap()
}

fn write(path: &Path, text: &str) {
    std::fs::create_dir_all(path.parent().unwrap()).unwrap();
    std::fs::write(path, fixture(text)).unwrap();
}

fn open(project: &Project, document: &Path) -> Repo {
    project.file_repo(project.resolve(document).unwrap().file).unwrap()
}

/// Registers the document if needed and commits it on its current branch.
fn commit(project: &Project, document: &Path, message: &str) -> String {
    let repo = project.repo().unwrap();
    let lock = repo.lock().unwrap();
    let file = project.register(document, &lock).unwrap();
    let repo = project.file_repo(file).unwrap();
    let head = repo.head().unwrap();
    repo.commit_file(document, message, "测试作者", head.as_deref(), None, None, None).unwrap().unwrap()
}

fn find(document: &Path, storage: &Path) -> Project {
    Project::find(document, storage, None, None).unwrap().expect("document belongs to a project")
}

fn git(directory: &Path, args: &[&str], input: Option<&[u8]>) -> String {
    use std::io::Write;
    let mut child = Command::new("git")
        .args(args)
        .current_dir(directory)
        .env("GIT_CONFIG_NOSYSTEM", "1")
        .env("GIT_AUTHOR_NAME", "x")
        .env("GIT_AUTHOR_EMAIL", "x@x")
        .env("GIT_COMMITTER_NAME", "x")
        .env("GIT_COMMITTER_EMAIL", "x@x")
        .stdin(std::process::Stdio::piped())
        .stdout(std::process::Stdio::piped())
        .spawn()
        .unwrap();
    child.stdin.take().unwrap().write_all(input.unwrap_or_default()).unwrap();
    let output = child.wait_with_output().unwrap();
    assert!(output.status.success(), "git {args:?} failed");
    String::from_utf8(output.stdout).unwrap().trim().to_string()
}

#[test]
fn documents_keep_independent_histories_in_one_repository() {
    let sandbox = Sandbox::new("independent");
    let storage = sandbox.storage("a");
    let folder = sandbox.folder("策划项目");
    let plan = folder.join("策划").join("方案书.docx");
    let budget = folder.join("预算 说明.docx");
    write(&plan, "方案第一版");
    write(&budget, "预算第一版");
    assert!(Project::find(&plan, &storage, None, None).unwrap().is_none());
    let project = Project::create(&folder, &storage, None, None).unwrap();
    assert!(folder.join(MARKER).is_file());
    assert!(Project::create(&folder.join("策划"), &storage, None, None).is_err(), "nested project");

    let found = find(&plan, &storage);
    assert_eq!(found.root(), folder.as_path());
    let proposal = found.resolve(&plan).unwrap();
    assert!(!proposal.registered);
    assert_eq!(proposal.file.path, "策划/方案书.docx");

    let plan1 = commit(&project, &plan, "方案初稿");
    let budget1 = commit(&project, &budget, "预算初稿");
    let plan_repo = open(&project, &plan);
    let budget_repo = open(&project, &budget);
    assert_eq!(plan_repo.path(), budget_repo.path(), "one repository per project");
    assert!(project.resolve(&plan).unwrap().registered);
    assert_eq!(plan_repo.recorded_path(&plan1).unwrap().as_deref(), Some("策划/方案书.docx"));

    // Branches, current branch and history are per document.
    plan_repo.create_branch("review/老师", &plan1).unwrap();
    write(&plan, "方案第二版");
    let plan2 = commit(&project, &plan, "方案修改");
    assert_eq!(plan_repo.branches(None).unwrap(), vec!["main".to_string(), "review/老师".to_string()]);
    assert_eq!(budget_repo.branches(None).unwrap(), vec!["main".to_string()]);
    plan_repo.switch("main", &plan2, "review/老师", &plan1).unwrap();
    assert_eq!(plan_repo.active_branch().unwrap(), "review/老师");
    assert_eq!(budget_repo.active_branch().unwrap(), "main");
    assert_eq!(budget_repo.head().unwrap().as_deref(), Some(budget1.as_str()));
    let plan_history = plan_repo.history(None).unwrap();
    assert_eq!(plan_history.len(), 2);
    assert!(plan_history.iter().all(|r| r.id != budget1));
    assert!(plan_history.iter().any(|r| r.references.contains(&"HEAD -> review/老师".to_string())));
    assert_eq!(budget_repo.history(None).unwrap().len(), 1);

    // The view the history pane reads is per document as well.
    let view = plan_repo.read_view().unwrap();
    assert_eq!(view.remote.local_branch, "review/老师");
    assert_eq!(view.branches, vec!["main".to_string(), "review/老师".to_string()]);

    // The plan is on an older branch than the file on disk, so it shows as changed.
    let overview = project.overview().unwrap();
    assert_eq!(overview.files.len(), 2);
    let state = |path: &str| overview.files.iter().find(|f| f.path == path).unwrap().working_state.clone();
    assert_eq!(state("策划/方案书.docx"), "changed");
    assert_eq!(state("预算 说明.docx"), "clean");
    write(&folder.join("新稿.docx"), "未提交");
    assert_eq!(project.overview().unwrap().untracked, vec!["新稿.docx".to_string()]);
}

#[test]
fn moved_documents_and_folders_keep_their_history() {
    let sandbox = Sandbox::new("moved");
    let storage = sandbox.storage("a");
    let folder = sandbox.folder("项目");
    let document = folder.join("初稿.docx");
    write(&document, "内容");
    let project = Project::create(&folder, &storage, None, None).unwrap();
    let first = commit(&project, &document, "初稿");

    let moved = folder.join("归档").join("终稿.docx");
    std::fs::create_dir_all(moved.parent().unwrap()).unwrap();
    std::fs::rename(&document, &moved).unwrap();
    let resolved = find(&moved, &storage).resolve(&moved).unwrap();
    assert!(resolved.registered);
    assert!(resolved.notice.is_some());
    assert_eq!(resolved.file.path, "归档/终稿.docx");
    assert_eq!(project.file_repo(resolved.file).unwrap().head().unwrap().as_deref(), Some(first.as_str()));

    // A renamed project folder is followed; a copy of a folder still in use is refused.
    let renamed = sandbox.root.join("项目-改名");
    std::fs::rename(&folder, &renamed).unwrap();
    let document = renamed.join("归档").join("终稿.docx");
    let project = find(&document, &storage);
    assert!(project.resolve(&document).unwrap().registered);
    let copy = sandbox.folder("项目-副本");
    std::fs::copy(renamed.join(MARKER), copy.join(MARKER)).unwrap();
    assert!(Project::find(&copy.join("x.docx"), &storage, None, None).is_err());
}

#[test]
fn standalone_histories_join_the_project_unchanged() {
    let sandbox = Sandbox::new("import");
    let storage = sandbox.storage("a");
    let folder = sandbox.folder("论文");
    let document = folder.join("论文.docx");
    write(&document, "第一版");
    let legacy = Repo::for_document(&document, &storage, None, None).unwrap();
    let first = legacy.commit_file(&document, "初稿", "张三", None, None, None, None).unwrap().unwrap();
    legacy.create_branch("老师返稿", &first).unwrap();
    write(&document, "第二版");
    let second = legacy.commit_file(&document, "修改", "张三", Some(&first), None, None, None).unwrap().unwrap();
    let legacy_path = legacy.path().to_path_buf();

    let project = Project::create(&folder, &storage, None, None).unwrap();
    let lock = project.repo().unwrap().lock().unwrap();
    let notices = project.adopt_all(&lock).unwrap();
    drop(lock);
    assert_eq!(notices.len(), 1, "{notices:?}");
    assert!(!legacy_path.exists(), "standalone repository retired");
    assert!(storage.join("retired").read_dir().unwrap().next().is_some());

    let resolved = project.resolve(&document).unwrap();
    assert!(resolved.registered);
    let repo = project.file_repo(resolved.file).unwrap();
    assert_eq!(repo.head().unwrap().as_deref(), Some(second.as_str()), "commit ids are unchanged");
    assert_eq!(repo.branches(None).unwrap(), vec!["main".to_string(), "老师返稿".to_string()]);
    assert_eq!(repo.history(None).unwrap().len(), 2);
    // The next commit records the path; the imported ones are untouched.
    write(&document, "第三版");
    let third = commit(&project, &document, "并入项目后修改");
    assert_eq!(repo.recorded_path(&third).unwrap().as_deref(), Some("论文.docx"));
    assert_eq!(repo.recorded_path(&second).unwrap(), None);
}

#[test]
fn two_clients_collaborate_on_a_project_through_one_remote() {
    let sandbox = Sandbox::new("remote");
    let cancel = AtomicBool::new(false);
    let shared = sandbox.folder("shared.git");
    git(&shared, &["init", "--bare", "-q"], None);
    let remote = shared.to_string_lossy().into_owned();

    // Client A starts the project with two documents and pushes both in one transfer.
    let storage_a = sandbox.storage("a");
    let folder_a = sandbox.folder("A");
    let plan_a = folder_a.join("策划").join("方案书.docx");
    let budget_a = folder_a.join("预算.docx");
    write(&plan_a, "方案 v1");
    write(&budget_a, "预算 v1");
    let project_a = Project::create(&folder_a, &storage_a, None, None).unwrap();
    commit(&project_a, &plan_a, "方案 v1");
    commit(&project_a, &budget_a, "预算 v1");
    open(&project_a, &plan_a).configure_remote(&remote, "main", true).unwrap();
    let (pushed, blocked) = project_a.push_all(true, &cancel).unwrap();
    assert_eq!(pushed.len(), 2);
    assert!(blocked.is_empty());
    let branches = git(&shared, &["for-each-ref", "--format=%(refname)"], None);
    assert_eq!(branches.lines().count(), 2, "{branches}");

    // Client B clones the whole project into a folder: same tree, same content.
    let storage_b = sandbox.storage("b");
    let folder_b = sandbox.root.join("B");
    let cloned = project::clone_into_folder(&remote, "main", &folder_b, &storage_b, None, true, &cancel).unwrap();
    assert_eq!(cloned.project.as_deref(), Some(folder_b.as_path()));
    assert_eq!(cloned.documents.len(), 2);
    let plan_b = folder_b.join("策划").join("方案书.docx");
    let budget_b = folder_b.join("预算.docx");
    assert_eq!(std::fs::read(&plan_b).unwrap(), std::fs::read(&plan_a).unwrap());
    assert_eq!(std::fs::read(&budget_b).unwrap(), std::fs::read(&budget_a).unwrap());
    let project_b = find(&plan_b, &storage_b);
    assert!(project_b.overview().unwrap().files.iter().all(|f| f.working_state == "clean" && f.remote.ahead == 0));

    // B changes one document and pushes only that document.
    write(&plan_b, "方案 v2（乙修改）");
    commit(&project_b, &plan_b, "方案 v2");
    let state = open(&project_b, &plan_b).push_remote(true, &cancel).unwrap();
    assert_eq!(state.ahead, 0);

    // A fetches once for the whole project: only the plan is behind.
    let plan_repo_a = open(&project_a, &plan_a);
    plan_repo_a.fetch_remote(true, &cancel).unwrap();
    let overview = project_a.overview().unwrap();
    let plan_view = overview.files.iter().find(|f| f.path == "策划/方案书.docx").unwrap();
    let budget_view = overview.files.iter().find(|f| f.path == "预算.docx").unwrap();
    assert_eq!((plan_view.remote.ahead, plan_view.remote.behind), (0, 1));
    assert_eq!((budget_view.remote.ahead, budget_view.remote.behind), (0, 0));
    let tip = plan_view.remote.remote_tip.clone().unwrap();
    plan_repo_a.fast_forward_remote("main", plan_view.head.as_ref().unwrap(), &plan_view.remote.remote_reference, &tip).unwrap();

    // A adds a third document; B receives it after fetching.
    let notes_a = folder_a.join("会议纪要").join("第一次.docx");
    write(&notes_a, "纪要");
    commit(&project_a, &notes_a, "纪要");
    let (pushed, _) = project_a.push_all(true, &cancel).unwrap();
    assert_eq!(pushed, vec!["会议纪要/第一次.docx".to_string()]);
    open(&project_b, &plan_b).fetch_remote(true, &cancel).unwrap();
    let incoming = project_b.overview().unwrap().incoming;
    assert_eq!(incoming.len(), 1);
    assert_eq!(incoming[0].path, "会议纪要/第一次.docx");
    let lock = project_b.repo().unwrap().lock().unwrap();
    let (restored, notices) = project_b.receive(None, &lock).unwrap();
    drop(lock);
    assert!(notices.is_empty());
    assert_eq!(restored, vec![folder_b.join("会议纪要").join("第一次.docx")]);
    assert_eq!(std::fs::read(&restored[0]).unwrap(), std::fs::read(&notes_a).unwrap());
    assert!(project_b.overview().unwrap().incoming.is_empty());

    // A remote path that would leave the project folder is refused, and nothing is written.
    let id = incoming[0].id.clone();
    let tip = git(&shared, &["rev-parse", &format!("refs/heads/{id}/main")], None);
    let listing = git(&shared, &["ls-tree", &tip], None);
    let evil = git(&shared, &["hash-object", "-w", "--stdin"], Some(b"../evil.docx"));
    let entries: String = listing
        .lines()
        .filter(|l| !l.ends_with("\twordgit.path"))
        .map(|l| format!("{l}\n"))
        .chain(std::iter::once(format!("100644 blob {evil}\twordgit.path\n")))
        .collect();
    let tree = git(&shared, &["mktree"], Some(entries.as_bytes()));
    let commit_id = git(&shared, &["commit-tree", &tree, "-p", &tip, "-m", "evil"], None);
    git(&shared, &["update-ref", &format!("refs/heads/{id}/main"), &commit_id], None);
    let folder_c = sandbox.root.join("丙的项目");
    let result = project::clone_into_folder(&remote, "main", &folder_c, &sandbox.storage("丙"), None, true, &cancel);
    assert!(result.is_err());
    assert!(!sandbox.root.join("evil.docx").exists());
    let left: Vec<_> = walk(&folder_c);
    assert!(!folder_c.exists(), "left behind: {left:?}");
}

fn walk(folder: &Path) -> Vec<PathBuf> {
    let mut found = Vec::new();
    if let Ok(entries) = std::fs::read_dir(folder) {
        for entry in entries.flatten() {
            found.push(entry.path());
            found.extend(walk(&entry.path()));
        }
    }
    found
}

#[test]
fn a_standalone_remote_clones_into_a_folder_as_one_document() {
    let sandbox = Sandbox::new("standalone");
    let cancel = AtomicBool::new(false);
    let shared = sandbox.folder("论文仓库.git");
    git(&shared, &["init", "--bare", "-q"], None);
    let remote = shared.to_string_lossy().into_owned();
    let document = sandbox.folder("A").join("论文.docx");
    write(&document, "单独的稿件");
    let repo = Repo::for_document(&document, &sandbox.storage("a"), None, None).unwrap();
    repo.commit_file(&document, "初稿", "张三", None, None, None, None).unwrap();
    repo.configure_remote(&remote, "main", true).unwrap();
    repo.push_remote(true, &cancel).unwrap();

    let folder = sandbox.root.join("B");
    let cloned = project::clone_into_folder(&remote, "main", &folder, &sandbox.storage("b"), None, true, &cancel).unwrap();
    assert!(cloned.project.is_none());
    assert_eq!(cloned.documents, vec![folder.join("论文仓库.docx")]);
    assert_eq!(std::fs::read(&cloned.documents[0]).unwrap(), std::fs::read(&document).unwrap());
    assert!(!folder.join(MARKER).exists());
}

#[test]
fn relink_continues_history_after_rename_and_edit() {
    let sandbox = Sandbox::new("relink");
    let storage = sandbox.storage("a");
    let folder = sandbox.folder("论文项目");
    let original = folder.join("初稿.docx");
    let renamed = folder.join("章节").join("终稿.docx");
    write(&original, "第一章原始文本");
    let project = Project::create(&folder, &storage, None, None).unwrap();
    let first = commit(&project, &original, "第一次提交");

    // Rename AND edit the file so checksum-based auto-adopt cannot match it.
    std::fs::remove_file(&original).unwrap();
    write(&renamed, "第一章修改后的新文本");

    let before = project.overview().unwrap();
    assert_eq!(before.files.len(), 1);
    assert_eq!(before.files[0].working_state, "missing");
    assert_eq!(before.untracked, vec!["章节/终稿.docx"]);
    let missing_id = before.files[0].id.clone();

    let (info, statuses) = project.workspace_folder_status(std::slice::from_ref(&renamed)).unwrap();
    assert_eq!(info.missing_count, 1);
    assert_eq!(statuses.get(&renamed).unwrap().git_state, "untracked");

    // Relink missing id to renamed+edited file.
    {
        let repo = project.repo().unwrap();
        let lock = repo.lock().unwrap();
        let (relinked, notice) = project.relink(&missing_id, &renamed, &lock).unwrap();
        assert_eq!(relinked.id, missing_id);
        assert_eq!(relinked.path, "章节/终稿.docx");
        assert!(notice.contains("章节/终稿.docx"));
    }

    let after = project.overview().unwrap();
    assert_eq!(after.files.len(), 1);
    assert_eq!(after.files[0].path, "章节/终稿.docx");
    assert_eq!(after.files[0].working_state, "changed");
    assert!(after.untracked.is_empty());

    let (info_after, statuses_after) = project.workspace_folder_status(std::slice::from_ref(&renamed)).unwrap();
    assert_eq!(info_after.missing_count, 0);
    assert_eq!(statuses_after.get(&renamed).unwrap().git_state, "changed");

    let second = commit(&project, &renamed, "改名后提交");
    assert_ne!(first, second);
    let history = open(&project, &renamed).history(None).unwrap();
    assert_eq!(history.len(), 2);
    assert_eq!(history[1].id, first);
}
