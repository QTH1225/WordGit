//! Runs the real `wordgit serve` binary and exercises the HTTP API: security checks (host, origin,
//! token) and a commit/branch/switch round trip through the same endpoints the add-in uses.

use std::io::{Read, Write};
use std::net::TcpStream;
use std::path::PathBuf;
use std::process::{Child, Command, Stdio};
use std::time::{Duration, Instant};

struct Service {
    child: Child,
    home: PathBuf,
    port: u16,
    token: String,
}

impl Drop for Service {
    fn drop(&mut self) {
        let _ = self.child.kill();
        let _ = self.child.wait();
        let _ = std::fs::remove_dir_all(&self.home);
    }
}

fn free_port() -> u16 {
    std::net::TcpListener::bind("127.0.0.1:0").unwrap().local_addr().unwrap().port()
}

fn start() -> Service {
    start_with(|_, _| {})
}

fn start_with(configure: impl FnOnce(&mut Command, &std::path::Path)) -> Service {
    let home = std::env::temp_dir().join(format!("wordgit-svc-{}", std::process::id() as u64 * 1000 + free_port() as u64));
    std::fs::create_dir_all(&home).unwrap();
    let port = free_port();
    let mut command = Command::new(env!("CARGO_BIN_EXE_wordgit"));
    configure(&mut command, &home);
    let child = command
        .args(["serve", "--port", &port.to_string()])
        .env("WORDGIT_HOME", &home)
        // The assertions read Chinese messages; without this the service follows the system language.
        .env("WORDGIT_LANGUAGE", "zh-CN")
        .stdout(Stdio::null())
        .stderr(Stdio::null())
        .spawn()
        .unwrap();
    let service_file = home.join("service.json");
    let started = Instant::now();
    while !service_file.exists() {
        assert!(started.elapsed() < Duration::from_secs(20), "service did not start");
        std::thread::sleep(Duration::from_millis(50));
    }
    std::thread::sleep(Duration::from_millis(100));
    let info: serde_json::Value = serde_json::from_slice(&std::fs::read(&service_file).unwrap()).unwrap();
    Service { child, home, port, token: info["token"].as_str().unwrap().to_string() }
}

struct Reply {
    status: u16,
    headers: String,
    body: serde_json::Value,
}

fn request(port: u16, method: &str, path: &str, headers: &[(&str, &str)], body: &str) -> Reply {
    let mut stream = TcpStream::connect(("127.0.0.1", port)).unwrap();
    stream.set_read_timeout(Some(Duration::from_secs(60))).unwrap();
    let mut text = format!("{method} {path} HTTP/1.1\r\nConnection: close\r\nContent-Length: {}\r\n", body.len());
    if !headers.iter().any(|(k, _)| k.eq_ignore_ascii_case("host")) {
        text.push_str(&format!("Host: 127.0.0.1:{port}\r\n"));
    }
    for (key, value) in headers {
        text.push_str(&format!("{key}: {value}\r\n"));
    }
    text.push_str("\r\n");
    text.push_str(body);
    stream.write_all(text.as_bytes()).unwrap();
    let mut response = Vec::new();
    stream.read_to_end(&mut response).unwrap();
    let response = String::from_utf8_lossy(&response).into_owned();
    let (head, body) = response.split_once("\r\n\r\n").unwrap_or((&response, ""));
    let status = head.split(' ').nth(1).unwrap().parse().unwrap();
    let body = serde_json::from_str(body).unwrap_or(serde_json::Value::Null);
    Reply { status, headers: head.to_lowercase(), body }
}

fn api(service: &Service, endpoint: &str, body: serde_json::Value) -> Reply {
    request(
        service.port,
        "POST",
        &format!("/api/v1/{endpoint}"),
        &[("Content-Type", "application/json"), ("X-WordGit-Token", &service.token), ("Origin", "file://")],
        &body.to_string(),
    )
}

/// Minimal valid DOCX (stored members) built without extra crates.
fn docx(text: &str) -> Vec<u8> {
    stored_zip(&[("[Content_Types].xml", "<Types/>".into()), ("word/document.xml", format!("<w:document><w:t>{text}</w:t></w:document>"))])
}

fn odt(text: &str) -> Vec<u8> {
    stored_zip(&[
        ("mimetype", "application/vnd.oasis.opendocument.text".into()),
        ("content.xml", format!("<doc>{text}</doc>")),
        ("META-INF/manifest.xml", "<manifest>content.xml</manifest>".into()),
    ])
}

fn stored_zip(parts: &[(&str, String)]) -> Vec<u8> {
    let mut out = Vec::new();
    let mut central = Vec::new();
    for (name, body) in parts {
        let offset = out.len() as u32;
        let crc = crc32(body.as_bytes());
        let mut header = Vec::new();
        header.extend_from_slice(&0x0403_4b50u32.to_le_bytes());
        header.extend_from_slice(&[20, 0, 0, 8, 0, 0, 0, 0, 0x21, 0]);
        header.extend_from_slice(&crc.to_le_bytes());
        header.extend_from_slice(&(body.len() as u32).to_le_bytes());
        header.extend_from_slice(&(body.len() as u32).to_le_bytes());
        header.extend_from_slice(&(name.len() as u16).to_le_bytes());
        header.extend_from_slice(&0u16.to_le_bytes());
        header.extend_from_slice(name.as_bytes());
        out.extend_from_slice(&header);
        out.extend_from_slice(body.as_bytes());
        central.extend_from_slice(&0x0201_4b50u32.to_le_bytes());
        central.extend_from_slice(&[20, 0, 20, 0, 0, 8, 0, 0, 0, 0, 0x21, 0]);
        central.extend_from_slice(&crc.to_le_bytes());
        central.extend_from_slice(&(body.len() as u32).to_le_bytes());
        central.extend_from_slice(&(body.len() as u32).to_le_bytes());
        central.extend_from_slice(&(name.len() as u16).to_le_bytes());
        central.extend_from_slice(&[0u8; 12]);
        central.extend_from_slice(&offset.to_le_bytes());
        central.extend_from_slice(name.as_bytes());
    }
    let directory = out.len() as u32;
    out.extend_from_slice(&central);
    out.extend_from_slice(&0x0605_4b50u32.to_le_bytes());
    out.extend_from_slice(&[0; 4]);
    out.extend_from_slice(&(parts.len() as u16).to_le_bytes());
    out.extend_from_slice(&(parts.len() as u16).to_le_bytes());
    out.extend_from_slice(&(central.len() as u32).to_le_bytes());
    out.extend_from_slice(&directory.to_le_bytes());
    out.extend_from_slice(&[0, 0]);
    out
}

fn crc32(bytes: &[u8]) -> u32 {
    let mut crc = 0xFFFF_FFFFu32;
    for &byte in bytes {
        crc ^= byte as u32;
        for _ in 0..8 {
            crc = if crc & 1 != 0 { (crc >> 1) ^ 0xEDB8_8320 } else { crc >> 1 };
        }
    }
    !crc
}

#[test]
fn security_checks() {
    let service = start();
    let port = service.port;
    assert_eq!(request(port, "GET", "/api/v1/ping", &[], "").status, 200);
    // DNS rebinding: wrong Host is refused even with a valid token.
    let rebinding = request(port, "POST", "/api/v1/info", &[("Host", "evil.example"), ("X-WordGit-Token", &service.token)], "{}");
    assert_eq!(rebinding.status, 421);
    // Foreign web pages are refused.
    let foreign = request(port, "POST", "/api/v1/info", &[("Origin", "https://evil.example"), ("X-WordGit-Token", &service.token)], "{}");
    assert_eq!(foreign.status, 403);
    // Missing or wrong token.
    assert_eq!(request(port, "POST", "/api/v1/info", &[("Origin", "file://")], "{}").status, 401);
    assert_eq!(request(port, "POST", "/api/v1/info", &[("X-WordGit-Token", "wrong")], "{}").status, 401);
    // The add-in's preflight from file:// pages succeeds with CORS headers.
    let preflight = request(port, "OPTIONS", "/api/v1/status", &[("Origin", "file://"), ("Access-Control-Request-Method", "POST")], "");
    assert_eq!(preflight.status, 204);
    assert!(preflight.headers.contains("access-control-allow-origin: file://"));
    let ok = api(&service, "info", serde_json::json!({}));
    assert_eq!(ok.status, 200);
    assert!(ok.headers.contains("access-control-allow-origin: file://"));
    // Service file is private on Unix.
    #[cfg(unix)]
    {
        use std::os::unix::fs::PermissionsExt;
        let mode = std::fs::metadata(service.home.join("service.json")).unwrap().permissions().mode();
        assert_eq!(mode & 0o077, 0);
    }
}

#[cfg(target_os = "linux")]
#[test]
fn workspace_reveal_selects_file_or_opens_folder() {
    use std::fs;
    use std::os::unix::fs::PermissionsExt;

    // Keep both helpers local to the service so the test never opens a desktop window.
    let service = start_with(|command, home| {
        command.env("PATH", home);
        for (name, script) in [
            ("dbus-send", r#"printf '%s\n' "$@" > "$WORDGIT_HOME/request" && test ! -f "$WORDGIT_HOME/reject""#),
            ("xdg-open", r#"printf '%s' "$1" > "$WORDGIT_HOME/opened""#),
        ] {
            let helper = home.join(name);
            fs::write(&helper, format!("#!/bin/sh\n{script}\n")).unwrap();
            fs::set_permissions(helper, fs::Permissions::from_mode(0o755)).unwrap();
        }
    });
    let home = &service.home;
    let folder = home.join("my docs");
    fs::create_dir(&folder).unwrap();
    let file = folder.join("稿 #1,50%.docx");
    fs::write(&file, b"test").unwrap();
    let reveal = |path: &std::path::Path| {
        let result = api(&service, "workspace/reveal", serde_json::json!({"path":path}));
        assert_eq!(result.status, 200, "{:?}", result.body);
    };
    let request = home.join("request");
    let opened = home.join("opened");
    reveal(&file);
    let args = fs::read_to_string(&request).expect("file selection should call dbus-send");
    assert!(args.contains("--dest=org.freedesktop.FileManager1\n/org/freedesktop/FileManager1\n"));
    assert!(args.contains("org.freedesktop.FileManager1.ShowItems\narray:string:file:///"));
    assert!(args.ends_with("/my%20docs/%E7%A8%BF%20%231%2C50%25.docx\nstring:\n"));
    assert!(!opened.exists());

    let expect_folder = |path: &std::path::Path| {
        reveal(path);
        let start = Instant::now();
        while fs::read_to_string(&opened).ok().as_deref() != folder.to_str() {
            assert!(start.elapsed() < Duration::from_secs(3), "xdg-open did not receive the folder");
            std::thread::sleep(Duration::from_millis(10));
        }
        fs::remove_file(&opened).unwrap();
    };
    fs::remove_file(&request).unwrap();
    expect_folder(&folder);
    expect_folder(&folder.join("missing.docx"));
    assert!(!request.exists());

    fs::write(home.join("reject"), b"").unwrap();
    expect_folder(&file);
    assert!(request.exists());
    fs::remove_file(home.join("dbus-send")).unwrap();
    expect_folder(&file);
}

#[test]
fn replacement_history_round_trip() {
    use serde_json::json;
    let service = start();
    let path = service.home.join("同名.docx");
    let doc = json!({"document":path});
    std::fs::write(&path, docx("第一版")).unwrap();
    let first = api(&service, "commit", json!({"document":path,"message":"旧稿","author":"测试"}));
    assert_eq!(first.status, 200);
    let new = docx("另一份文档");
    std::fs::remove_file(&path).unwrap();
    std::fs::write(&path, &new).unwrap();
    assert_ne!(api(&service, "status", doc.clone()).status, 200);
    assert_ne!(api(&service, "history", doc.clone()).status, 200);
    assert_eq!(api(&service, "storage/stats", doc.clone()).body["documentHistory"]["state"], "conflict");
    let list = || api(&service, "storage/bindings", json!({"action":"list","document":path})).body;
    let state = list();
    assert_eq!(state["conflict"], true);
    let start = json!({"action":"start","document":path,"token":state["token"]});
    assert_eq!(api(&service, "storage/bindings", start).status, 200);
    assert_eq!(api(&service, "status", doc.clone()).body["workingState"], "noCommit");
    let archived = list();
    let link = json!({"action":"link","document":path,"token":archived["token"],"key":archived["rows"][0]["key"]});
    assert_eq!(api(&service, "storage/bindings", link).status, 200);
    assert_eq!(api(&service, "status", doc).body["head"], first.body["commit"]);
    assert_eq!(std::fs::read(path).unwrap(), new);
}

#[test]
fn odt_rename_checks_identity_and_destination_before_moving_history() {
    use serde_json::json;
    use std::fs;
    // Workspace operations reject paths inside WORDGIT_HOME.
    struct Workspace(PathBuf);
    impl Drop for Workspace {
        fn drop(&mut self) {
            let _ = fs::remove_dir_all(&self.0);
        }
    }
    let service = start();
    let root = service.home.with_extension("odt");
    fs::create_dir(&root).unwrap();
    let _cleanup = Workspace(root.clone());
    let folder = root.join("drafts");
    fs::create_dir(&folder).unwrap();
    let doc = folder.join("original.odt");
    let original = odt("first");
    fs::write(&doc, &original).unwrap();
    let commit = api(&service, "commit", json!({"document":doc, "message":"first"}));
    assert_eq!(commit.status, 200, "{:?}", commit.body);
    let head = &commit.body["commit"];
    let missing = folder.join("missing.odt");
    let stale = api(&service, "workspace/migrate-history", json!({"from":doc, "to":missing}));
    assert_eq!(stale.status, 400);
    assert_eq!(api(&service, "status", json!({"document":doc})).body["head"], *head);

    // Unsaved-to-history edits in the same file must follow a genuine rename.
    fs::write(&doc, odt("edited")).unwrap();
    let edited = folder.join("edited.odt");
    fs::rename(&doc, &edited).unwrap();
    let moved = api(&service, "workspace/migrate-history", json!({"from":doc, "to":edited}));
    assert_eq!(moved.status, 200, "{:?}", moved.body);
    assert!(moved.body["warning"].is_null());
    let status = api(&service, "status", json!({"document":edited}));
    assert_eq!(status.body["head"], *head);
    assert_eq!(status.body["workingState"], "changed");

    // A different file reusing the same path must not inherit that binding.
    let parked = root.join("parked.odt");
    fs::rename(&edited, &parked).unwrap();
    fs::write(&edited, odt("unrelated")).unwrap();
    assert_eq!(api(&service, "status", json!({"document":edited})).body["code"], "binding_conflict");
    let rename = api(&service, "workspace/rename", json!({"path":folder, "newName":"other"}));
    assert_eq!(rename.status, 200, "{:?}", rename.body);
    assert!(rename.body["warning"].as_str().unwrap().contains("edited.odt"));
    let replacement = root.join("other/edited.odt");
    let status = api(&service, "status", json!({"document":replacement}));
    assert_eq!(status.status, 200);
    assert_eq!(status.body["workingState"], "noCommit");
    fs::create_dir(&folder).unwrap();
    fs::rename(&parked, &edited).unwrap();
    let preview = api(&service, "version/preview", json!({"document":edited, "revision":head}));
    assert_eq!(fs::read(preview.body["file"].as_str().unwrap()).unwrap(), original);
}

#[test]
fn first_commit_rejects_a_stale_empty_head() {
    use serde_json::json;
    let service = start();
    let path = service.home.join("first.docx");
    std::fs::write(&path, docx("初稿")).unwrap();
    let request = json!({"document": path, "message": "初稿", "expectedHead": null});
    let first = api(&service, "commit", request.clone());
    assert_eq!(first.status, 200, "{:?}", first.body);
    std::fs::write(&path, docx("并行修改")).unwrap();
    let stale = api(&service, "commit", request);
    assert_eq!(stale.status, 400);
    assert_eq!(stale.body["code"], "stale");
    assert_eq!(api(&service, "status", json!({"document": path})).body["head"], first.body["commit"]);
    let next = api(&service, "commit", json!({"document": path, "message": "未指定版本"}));
    assert_eq!(next.status, 200, "{:?}", next.body);
    assert_ne!(next.body["commit"], first.body["commit"]);
}

#[test]
fn commit_branch_switch_round_trip() {
    let service = start();
    let folder = service.home.join("docs");
    std::fs::create_dir_all(&folder).unwrap();
    let document = folder.join("论文.docx");
    std::fs::write(&document, docx("第一版")).unwrap();
    let path = document.to_string_lossy().into_owned();

    let status = api(&service, "status", serde_json::json!({ "document": path }));
    assert_eq!(status.status, 200, "{:?}", status.body);
    assert_eq!(status.body["workingState"], "noCommit");

    let first = api(&service, "commit", serde_json::json!({ "document": path, "message": "初稿", "author": "测试" }));
    assert_eq!(first.status, 200, "{:?}", first.body);
    let first_id = first.body["commit"].as_str().unwrap().to_string();
    let working = serde_json::json!({ "document": path, "workingOnly": true });
    let clean = api(&service, "status", working.clone());
    assert_eq!(clean.body["workingState"], "clean");
    assert_eq!(clean.body["workingView"]["saved"], serde_json::json!({ "label": "与最新提交一致", "tone": "clean", "tooltip": "与最新提交一致" }));
    assert_eq!(clean.body["workingView"]["unsaved"]["label"], "有未保存修改");

    std::fs::write(&document, docx("第二版")).unwrap();
    let changed = api(&service, "status", working);
    assert_eq!(changed.body["workingState"], "changed");
    assert_eq!(changed.body["workingView"]["saved"]["tone"], "dirty");
    let stale = api(&service, "commit", serde_json::json!({ "document": path, "message": "x", "expectedHead": "0".repeat(40) }));
    assert_eq!(stale.status, 400);
    assert!(stale.body["error"].as_str().unwrap().contains("已变化"));
    assert_eq!(stale.body["kind"], "invalid");
    assert_eq!(stale.body["code"], "stale");
    assert!(stale.body["hint"].is_null());
    let second = api(&service, "commit", serde_json::json!({ "document": path, "message": "第二版", "author": "测试" }));
    let second_id = second.body["commit"].as_str().unwrap().to_string();

    let created = api(&service, "branch/create", serde_json::json!({ "document": path, "name": "review", "revision": first_id }));
    assert_eq!(created.status, 200, "{:?}", created.body);

    let prepared = api(&service, "branch/switch", serde_json::json!({ "document": path, "name": "review" }));
    assert_eq!(prepared.status, 200, "{:?}", prepared.body);
    assert_eq!(prepared.body["changesFile"], true);
    let applied = api(&service, "plan/apply", serde_json::json!({ "plan": prepared.body["plan"] }));
    assert_eq!(applied.status, 200, "{:?}", applied.body);
    assert_eq!(std::fs::read(&document).unwrap(), docx("第一版"));
    // A plan is single-use.
    assert_eq!(api(&service, "plan/apply", serde_json::json!({ "plan": prepared.body["plan"] })).status, 400);

    let status = api(&service, "status", serde_json::json!({ "document": path }));
    assert_eq!(status.body["branch"], "review");
    assert_eq!(status.body["workingState"], "clean");
    assert_eq!(status.body["graph"].as_array().unwrap().len(), 2);
    // Display strings computed by the kernel.
    let view = &status.body["view"];
    assert_eq!(view["branch"]["label"], "当前分支  review");
    assert_eq!(view["remote"]["label"], "尚未关联远程仓库");
    assert_eq!(view["commit"]["label"], "提交版本");
    assert_eq!(view["commitDialog"]["title"], "提交到「论文.docx」 · review");
    assert_eq!(view["branchFilter"][0], serde_json::json!({ "value": "", "label": "全部分支" }));
    let first = status.body["history"].as_array().unwrap().iter().find(|r| r["id"] == first_id.as_str()).unwrap();
    let short = &first_id[..8];
    let date = first["dateText"].as_str().unwrap();
    assert_eq!(first["shortId"], short);
    assert_eq!(first["label"], format!("{short} · {date} · 初稿"));
    assert_eq!(first["meta"], format!("{short} · 测试 · {date}"));

    // Restore the second version onto review: commits the current draft first, then a new commit.
    let restore = api(&service, "version/restore", serde_json::json!({ "document": path, "revision": second_id, "author": "测试" }));
    assert_eq!(restore.status, 200, "{:?}", restore.body);
    let applied = api(&service, "plan/apply", serde_json::json!({ "plan": restore.body["plan"] }));
    assert_eq!(applied.status, 200, "{:?}", applied.body);
    assert_eq!(std::fs::read(&document).unwrap(), docx("第二版"));

    // Preview and compare produce session files.
    let preview = api(&service, "version/preview", serde_json::json!({ "document": path, "revision": first_id }));
    let file = PathBuf::from(preview.body["file"].as_str().unwrap());
    assert_eq!(std::fs::read(&file).unwrap(), docx("第一版"));
    let preview_status = api(&service, "status", serde_json::json!({ "document": file.to_string_lossy() }));
    assert_eq!(preview_status.body["session"], true);
    assert_eq!(preview_status.body["workingView"]["saved"]["label"], "临时预览或比较稿");

    // Malformed requests get a readable error.
    let bad = api(&service, "commit", serde_json::json!({ "message": "缺少文档" }));
    assert_eq!(bad.status, 400);
    assert!(bad.body["error"].as_str().unwrap().contains("请求格式错误"));
    assert_eq!(bad.body["code"], "request");

    // Errors carry a stable code and, where it helps, a hint.
    let cloud = api(&service, "status", serde_json::json!({ "document": "https://d.docs.live.net/a/论文.docx" }));
    assert_eq!(cloud.status, 400);
    assert_eq!(cloud.body["kind"], "invalid");
    assert_eq!(cloud.body["code"], "cloud_document");
    assert!(cloud.body["hint"].as_str().unwrap().contains("另存为"));
}

#[test]
fn error_hints_for_client_messages() {
    use serde_json::json;
    let service = start();
    let locked = api(&service, "ui/hint", json!({ "message": "文件正由另一进程使用，因此该进程无法访问此文件。" }));
    assert_eq!(locked.status, 200, "{:?}", locked.body);
    assert_eq!(locked.body["code"], "file_locked");
    assert!(locked.body["hint"].as_str().unwrap().contains("OneDrive"));
    let network = api(&service, "ui/hint", json!({ "message": "HttpRequestException: 无法连接远程服务器" }));
    assert_eq!(network.body["code"], "network");
    let unknown = api(&service, "ui/hint", json!({ "message": "一切正常" }));
    assert_eq!(unknown.body, json!({ "code": "unknown", "hint": null }));
    assert_eq!(api(&service, "ui/hint", json!({})).body["code"], "unknown");
    // The route is protected like every other call.
    let refused = request(service.port, "POST", "/api/v1/ui/hint", &[("Content-Type", "application/json")], "{}");
    assert_eq!(refused.status, 401);
    assert_eq!(refused.body["code"], "unauthorized");
    assert_eq!(refused.body["kind"], "forbidden");
}

#[test]
fn project_round_trip() {
    use serde_json::json;
    let service = start();
    let folder = service.home.join("项目");
    std::fs::create_dir_all(folder.join("章节")).unwrap();
    let thesis = folder.join("论文.docx");
    let chapter = folder.join("章节").join("第一章.docx");
    std::fs::write(&thesis, docx("论文 v1")).unwrap();
    std::fs::write(&chapter, docx("第一章 v1")).unwrap();
    let thesis_path = thesis.to_string_lossy().into_owned();
    let chapter_path = chapter.to_string_lossy().into_owned();

    // A standalone history first; making the folder a project brings it along.
    let first = api(&service, "commit", json!({ "document": thesis_path, "message": "初稿", "author": "测试" }));
    let first_id = first.body["commit"].as_str().unwrap().to_string();
    let created = api(&service, "project/create", json!({ "document": thesis_path }));
    assert_eq!(created.status, 200, "{:?}", created.body);
    assert!(created.body["message"].as_str().unwrap().contains("论文.docx"), "{:?}", created.body);
    assert_eq!(created.body["project"]["files"].as_array().unwrap().len(), 1);
    assert_eq!(created.body["project"]["untracked"], json!(["章节/第一章.docx"]));
    assert_eq!(api(&service, "project/create", json!({ "document": thesis_path })).status, 400);

    let status = api(&service, "status", json!({ "document": thesis_path }));
    assert_eq!(status.body["head"], first_id.as_str());
    assert_eq!(status.body["project"]["path"], "论文.docx");
    assert_eq!(status.body["project"]["registered"], true);
    let status = api(&service, "status", json!({ "document": chapter_path }));
    assert_eq!(status.body["workingState"], "noCommit");
    assert_eq!(status.body["project"]["registered"], false);

    // The chapter gets its own history with its first commit.
    let committed = api(&service, "commit", json!({ "document": chapter_path, "message": "第一章", "author": "测试" }));
    assert_eq!(committed.status, 200, "{:?}", committed.body);
    let chapter_first = committed.body["commit"].as_str().unwrap().to_string();
    std::fs::write(&chapter, docx("第一章 v2")).unwrap();
    api(&service, "commit", json!({ "document": chapter_path, "message": "第一章修改", "author": "测试" }));

    // Branches and switching stay per document.
    let branch = api(&service, "branch/create", json!({ "document": chapter_path, "name": "旧版", "revision": chapter_first }));
    assert_eq!(branch.status, 200, "{:?}", branch.body);
    let prepared = api(&service, "branch/switch", json!({ "document": chapter_path, "name": "旧版" }));
    assert_eq!(prepared.status, 200, "{:?}", prepared.body);
    let applied = api(&service, "plan/apply", json!({ "plan": prepared.body["plan"] }));
    assert_eq!(applied.status, 200, "{:?}", applied.body);
    assert_eq!(std::fs::read(&chapter).unwrap(), docx("第一章 v1"));
    let chapter_status = api(&service, "status", json!({ "document": chapter_path }));
    assert_eq!(chapter_status.body["branch"], "旧版");
    assert_eq!(chapter_status.body["branches"], json!(["main", "旧版"]));
    let thesis_status = api(&service, "status", json!({ "document": thesis_path }));
    assert_eq!(thesis_status.body["branch"], "main");
    assert_eq!(thesis_status.body["branches"], json!(["main"]));
    assert_eq!(thesis_status.body["history"].as_array().unwrap().len(), 1);

    let overview = api(&service, "project/status", json!({ "folder": folder.to_string_lossy() }));
    assert_eq!(overview.status, 200, "{:?}", overview.body);
    let files = overview.body["project"]["files"].as_array().unwrap();
    assert_eq!(files.len(), 2);
    assert!(files.iter().all(|f| f["workingState"] == "clean"), "{files:?}");
    assert!(files.iter().all(|f| f["view"]["state"] == "与最新提交一致"), "{files:?}");
    assert_eq!(overview.body["project"]["view"]["title"], "WordGit · 项目「项目」");
    let listing = api(&service, "workspace/list", json!({ "folder": folder }));
    assert_eq!(listing.status, 200, "{:?}", listing.body);
    assert_eq!(listing.body["project"]["view"]["label"], "WordGit 项目 · 仅本地");
    let row = listing.body["entries"].as_array().unwrap().iter().find(|e| e["name"] == "论文.docx").unwrap();
    assert_eq!(row["view"]["tooltip"], "状态：与最新提交一致");
    let chapter_status = api(&service, "status", json!({ "document": chapter_path }));
    assert_eq!(chapter_status.body["project"]["name"], "项目");
    assert_eq!(chapter_status.body["view"]["remote"]["label"], "项目「项目」 · 尚未关联远程仓库");
    let push = api(&service, "project/push", json!({ "document": chapter_path }));
    assert_eq!(push.status, 400);
    assert!(push.body["error"].as_str().unwrap().contains("关联"));
    let outside = service.home.join("单独.docx");
    std::fs::write(&outside, docx("x")).unwrap();
    assert_eq!(api(&service, "project/status", json!({ "document": outside.to_string_lossy() })).status, 400);
}

#[test]
fn moves_history_without_invalidating_review_sessions() {
    use serde_json::json;
    use std::fs;

    let service = start();
    let document = service.home.join("原稿.docx");
    let old_content = docx("初稿");
    fs::write(&document, &old_content).unwrap();
    let first = api(&service, "commit", json!({ "document": document, "message": "初稿" }));
    assert_eq!(first.status, 200, "{:?}", first.body);
    let first_id = &first.body["commit"];
    fs::write(&document, docx("新稿")).unwrap();
    let latest = api(&service, "commit", json!({ "document": document, "message": "新稿" }));
    assert_eq!(latest.status, 200, "{:?}", latest.body);
    let source = service.home.join("repositories");
    let subdirectory = source.join("错误");
    assert_eq!(api(&service, "settings/data-directory", json!({ "directory": subdirectory })).status, 400);
    assert!(!subdirectory.exists());

    let preview = api(&service, "version/preview", json!({ "document": document, "revision": first_id }));
    let preview_path = preview.body["file"].as_str().unwrap();
    let target = service.home.join("新的历史目录");
    fs::create_dir_all(target.join("repositories")).unwrap();
    let sentinel = target.join("repositories/keep.txt");
    fs::write(&sentinel, b"existing history").unwrap();
    assert_eq!(api(&service, "settings/data-directory", json!({ "directory": target })).status, 400);
    assert_eq!(fs::read(&sentinel).unwrap(), b"existing history");
    assert!(source.is_dir());
    fs::remove_file(&sentinel).unwrap();

    let pending = api(&service, "version/restore", json!({ "document": document, "revision": first_id }));
    assert_eq!(pending.status, 200, "{:?}", pending.body);
    assert_eq!(api(&service, "settings/data-directory", json!({ "directory": target })).status, 400);
    assert_eq!(api(&service, "plan/cancel", json!({ "plan": pending.body["plan"] })).status, 200);

    let moved = api(&service, "settings/data-directory", json!({ "directory": target }));
    assert_eq!(moved.status, 200, "{:?}", moved.body);
    assert_eq!(moved.body["dataDirectory"], json!(target));
    assert!(!source.exists());
    let status = api(&service, "status", json!({ "document": document }));
    assert_eq!(status.body["head"], latest.body["commit"]);
    assert_eq!(api(&service, "status", json!({ "document": preview_path })).body["session"], true);
    assert_eq!(fs::read(preview_path).unwrap(), old_content);

    let cli = Command::new(env!("CARGO_BIN_EXE_wordgit"))
        .arg("data-directory")
        .env("WORDGIT_HOME", &service.home)
        .env("WORDGIT_LANGUAGE", "zh-CN")
        .output()
        .unwrap();
    assert!(cli.status.success());
    assert_eq!(String::from_utf8_lossy(&cli.stdout).trim(), target.to_string_lossy());
    let offline = service.home.join("离线磁盘");
    fs::rename(&target, &offline).unwrap();
    assert_eq!(api(&service, "status", json!({ "document": document })).status, 400);
    assert!(!target.exists());
    fs::rename(offline, &target).unwrap();

    let restore = api(&service, "version/restore", json!({ "document": document, "revision": first_id }));
    let applied = api(&service, "plan/apply", json!({ "plan": restore.body["plan"] }));
    assert_eq!(applied.status, 200, "{:?}", applied.body);
    assert_eq!(fs::read(&document).unwrap(), old_content);
    let returned = api(&service, "settings/data-directory", json!({ "directory": service.home }));
    assert_eq!(returned.status, 200, "{:?}", returned.body);
    assert!(source.is_dir());
    assert_eq!(api(&service, "status", json!({ "document": document })).body["workingState"], "clean");

    let progress = api(&service, "operation/progress", json!({ "operation": "nonexistent-op" }));
    assert_eq!(progress.status, 200, "{:?}", progress.body);
    assert_eq!(progress.body["active"], false);

    // Milestone tag create, decorate, duplicate rejection, and delete
    let tagged = api(&service, "tag/create", json!({ "document": document, "name": "一审送审", "revision": first_id }));
    assert_eq!(tagged.status, 200, "{:?}", tagged.body);
    let duplicate_tag = api(&service, "tag/create", json!({ "document": document, "name": "一审送审", "revision": first_id }));
    assert_eq!(duplicate_tag.status, 400);
    let after_tag = api(&service, "history", json!({ "document": document }));
    assert_eq!(after_tag.status, 200);
    let has_tag = after_tag.body["history"]
        .as_array()
        .unwrap()
        .iter()
        .any(|rev| rev["references"].as_array().unwrap().iter().any(|r| r == "tag: 一审送审"));
    assert!(has_tag, "history did not decorate commit with milestone tag: {:?}", after_tag.body);
    let untagged = api(&service, "tag/delete", json!({ "document": document, "name": "一审送审" }));
    assert_eq!(untagged.status, 200, "{:?}", untagged.body);
}

/// Settings shared by both editors: the signature reaches commits, the API key is stored
/// encrypted and only `settings/secret` returns it, several documents commit in one call, the
/// reminder line appears once the interval passed, and diagnostics come out redacted.
#[test]
fn settings_signature_batch_commit_and_diagnostics() {
    use serde_json::json;
    let service = start();

    let defaults = api(&service, "settings/get", json!({}));
    assert_eq!(defaults.status, 200, "{:?}", defaults.body);
    assert_eq!(defaults.body["language"], "auto");
    assert_eq!(defaults.body["ai"]["hasApiKey"], false);
    assert_eq!(defaults.body["reminder"]["minutes"], 60);

    let saved = api(&service, "settings/set", json!({
        "author": { "name": "张三", "email": "zhang@example.com" },
        "ai": { "baseUrl": "https://api.deepseek.com/v1", "model": "deepseek-chat", "apiKey": "sk-test-secret-0123456789" },
        "reminder": { "minutes": 5 }
    }));
    assert_eq!(saved.status, 200, "{:?}", saved.body);
    assert_eq!(saved.body["ai"]["hasApiKey"], true);
    assert!(saved.body["ai"].get("apiKey").is_none());
    let file = std::fs::read_to_string(service.home.join("settings.json")).unwrap();
    assert!(!file.contains("sk-test-secret"), "{file}");
    assert_eq!(api(&service, "settings/secret", json!({})).body["apiKey"], "sk-test-secret-0123456789");
    let bad = api(&service, "settings/set", json!({ "author": { "email": "no-at-sign" } }));
    assert_eq!(bad.status, 400, "{:?}", bad.body);

    // Commits carry the configured signature instead of the editor's user name.
    let folder = service.home.join("批量");
    std::fs::create_dir_all(&folder).unwrap();
    let one = folder.join("一.docx");
    let two = folder.join("二.docx");
    std::fs::write(&one, docx("一 v1")).unwrap();
    std::fs::write(&two, docx("二 v1")).unwrap();
    let one_path = one.to_string_lossy().into_owned();
    let committed = api(&service, "commit", json!({ "document": one_path, "message": "初稿", "author": "Word 用户" }));
    assert_eq!(committed.status, 200, "{:?}", committed.body);
    let history = api(&service, "history", json!({ "document": one_path }));
    assert_eq!(history.body["history"][0]["author"], "张三", "{:?}", history.body);
    let reminder = api(&service, "status", json!({ "document": one_path, "workingOnly": true, "unsaved": true }));
    assert!(reminder.body["reminder"].is_null(), "fresh commit must not remind: {:?}", reminder.body);

    // One message for several documents of a project.
    assert_eq!(api(&service, "project/create", json!({ "document": one_path })).status, 200);
    std::fs::write(&one, docx("一 v2")).unwrap();
    let batch = api(&service, "project/commit", json!({
        "folder": folder.to_string_lossy(), "paths": ["一.docx", "二.docx", "../外面.docx"], "message": "批量更新", "author": "Word 用户"
    }));
    assert_eq!(batch.status, 200, "{:?}", batch.body);
    assert_eq!(batch.body["committed"].as_array().unwrap().len(), 2, "{:?}", batch.body);
    assert_eq!(batch.body["failed"].as_array().unwrap().len(), 1, "{:?}", batch.body);
    assert!(batch.body["message"].as_str().unwrap().contains("已提交 2 份稿件"), "{:?}", batch.body);
    let files = batch.body["project"]["files"].as_array().unwrap();
    assert!(files.iter().all(|f| f["workingState"] == "clean"), "{files:?}");
    let empty = api(&service, "project/commit", json!({ "folder": folder.to_string_lossy(), "paths": ["一.docx"], "message": " " }));
    assert_eq!(empty.status, 400);

    let exported = api(&service, "diagnostics/export", json!({
        "report": format!("token {} key sk-test-secret-0123456789 https://alice:pw@example.com/x.git", service.token),
        "client": "word"
    }));
    assert_eq!(exported.status, 200, "{:?}", exported.body);
    let zip = std::fs::read(exported.body["file"].as_str().unwrap()).unwrap();
    let text = String::from_utf8_lossy(&zip);
    assert!(text.contains("report.txt") && text.contains("kernel.json") && text.contains("README.txt"));
    // Members are deflated; the redaction itself is covered by diagnostics::tests. This only
    // guards against secrets leaking into names or stored (uncompressed) data.
    assert!(!text.contains("sk-test-secret") && !text.contains(&service.token) && !text.contains("alice:pw"));
}
