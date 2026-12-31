//! The local HTTP service the editor add-in talks to.
//!
//! Security: it listens on 127.0.0.1 only, answers only requests addressed to loopback (DNS
//! rebinding), accepts browser requests only from the add-in's own `file://` pages, and requires a
//! random token on every call except `ping`. The token lives in `service.json`, readable only by
//! the user; the add-in reads it through WPS's file API, which ordinary web pages do not have.

use crate::{data_directory, diagnostics, hints, ops::{self, Context}, settings};
use axum::body::Body;
use axum::extract::{DefaultBodyLimit, Request, State};
use axum::http::{header, HeaderMap, HeaderValue, Method, StatusCode};
use axum::middleware::{self, Next};
use axum::response::{IntoResponse, Response};
use axum::routing::{get, post};
use axum::{Json, Router};
use serde::de::DeserializeOwned;
use serde_json::{json, Value};
use std::path::{Path, PathBuf};
use std::sync::{Arc, RwLock, RwLockReadGuard};
use std::thread::JoinHandle;
use wordgit_core::{t, Error};

pub const DEFAULT_PORT: u16 = 47821;
pub const TOKEN_HEADER: &str = "x-wordgit-token";

#[derive(Clone)]
pub struct AppState {
    running: Arc<RwLock<RunningContext>>,
    pub token: String,
    pub port: u16,
}

struct RunningContext {
    ctx: Arc<Context>,
    worker: Option<JoinHandle<()>>,
}

impl RunningContext {
    fn new(ctx: Arc<Context>) -> Self {
        Self { worker: Some(ctx.maintenance.spawn()), ctx }
    }

    fn stop_worker(&mut self) {
        if let Some(worker) = self.worker.take() {
            self.ctx.maintenance.stop();
            worker.thread().unpark();
            let _ = worker.join();
        }
    }
}

impl Drop for RunningContext {
    fn drop(&mut self) {
        self.stop_worker();
    }
}

impl AppState {
    pub fn new(ctx: Arc<Context>, token: String, port: u16) -> Self {
        Self { running: Arc::new(RwLock::new(RunningContext::new(ctx))), token, port }
    }

    fn read(&self) -> wordgit_core::Result<RwLockReadGuard<'_, RunningContext>> {
        self.running.try_read().map_err(|_| Error::invalid(t!("service.migrating")))
    }

    fn change_data_directory(&self, directory: PathBuf) -> wordgit_core::Result<Value> {
        let mut running = self.running.try_write().map_err(|_| Error::invalid(t!("service.busyBeforeMigrate")))?;
        if running.ctx.has_pending_replacement() {
            return Err(Error::invalid(t!("service.pendingBeforeMigrate")));
        }
        running.stop_worker();
        let previous = &running.ctx;
        let result = data_directory::migrate(&previous.paths, &directory);
        let paths = result.as_ref().map(|done| done.paths.clone()).unwrap_or_else(|_| previous.paths.clone());
        let ctx = crate::make_context(paths, previous.git_path());
        let notices = previous.take_notices();
        ctx.add_notices(notices["notices"].as_array().into_iter().flatten().filter_map(|entry| entry.as_str().map(str::to_owned)).collect());
        *running = RunningContext::new(ctx);
        result.map(|done| json!({ "dataDirectory": done.paths.data_directory(), "message": done.message }))
    }
}

#[derive(serde::Deserialize)]
struct DataDirectoryRequest {
    directory: PathBuf,
}

/// `{ error, kind, code, hint }`: `kind` is the error variant, `code` and `hint` come from the
/// shared rule table (see [`hints`]).
fn error_response(error: &Error) -> Response {
    let status = match error {
        Error::Invalid(_) => StatusCode::BAD_REQUEST,
        Error::Data(_) => StatusCode::UNPROCESSABLE_ENTITY,
        Error::Timeout(_) => StatusCode::GATEWAY_TIMEOUT,
        Error::Cancelled => StatusCode::CONFLICT,
        Error::Io(_) => StatusCode::INTERNAL_SERVER_ERROR,
    };
    let classified = hints::classify(error);
    let body = json!({ "error": error.to_string(), "kind": error.kind(), "code": classified.code, "hint": classified.hint });
    (status, Json(body)).into_response()
}

/// Runs a blocking operation off the async runtime.
async fn blocking<T, F>(state: AppState, mut body: Value, exclusive: bool, run: F) -> Response
where
    T: DeserializeOwned + Send + 'static,
    F: FnOnce(&Context, T) -> wordgit_core::Result<Value> + Send + 'static,
{
    // Commits carry the configured signature (settings) instead of the editor's user name.
    if let Ok(running) = state.read() {
        running.ctx.settings.apply_identity(&mut body);
    }
    let request: T = match serde_json::from_value(body) {
        Ok(request) => request,
        Err(error) => {
            return (
                StatusCode::BAD_REQUEST,
                Json(json!({ "error": t!("service.badRequest", error), "kind": "request", "code": "request", "hint": null })),
            )
                .into_response()
        }
    };
    let outcome = tokio::task::spawn_blocking(move || {
        let running = state.read()?;
        let ctx = &running.ctx;
        data_directory::ensure_access(&ctx.paths)?;
        ctx.maintenance.touch();
        // A directory move must exclude the entire resolve-to-use window, including
        // after Windows repository handles have been closed for the rename.
        let result = if exclusive {
            let _gate = ctx.history_gate.write().unwrap_or_else(|e| e.into_inner());
            run(ctx, request)
        } else {
            let _gate = ctx.history_gate.read().unwrap_or_else(|e| e.into_inner());
            run(ctx, request)
        };
        ctx.maintenance.touch();
        if let Err(error) = &result {
            if matches!(error, Error::Io(_) | Error::Data(_)) {
                ctx.paths.log_error(&format!("{}: {error}", error.kind()));
            }
        }
        result
    })
    .await;
    match outcome {
        Ok(Ok(value)) => Json(value).into_response(),
        Ok(Err(error)) => error_response(&error),
        Err(_) => error_response(&Error::invalid(t!("service.internalError"))),
    }
}

macro_rules! route {
    ($router:ident, $path:literal, $method:path) => {
        $router = $router.route(
            $path,
            post(|State(state): State<AppState>, Json(body): Json<Value>| async move {
                let exclusive = matches!(
                    $path,
                    "/api/v1/storage/bindings"
                        | "/api/v1/storage/delete-document-history"
                        | "/api/v1/project/create"
                        | "/api/v1/project/relink"
                        | "/api/v1/workspace/rename"
                        | "/api/v1/workspace/migrate-history"
                );
                blocking(state, body, exclusive, |ctx, request| $method(ctx, &request)).await
            }),
        );
    };
}

pub fn router(state: AppState) -> Router {
    let mut api = Router::new()
        // The Word for Mac add-in's task pane is served from this same origin (see `word_addin`).
        .route("/word-addin/", get(crate::word_addin::serve))
        .route("/word-addin/{*path}", get(crate::word_addin::serve))
        .route("/api/v1/ping", get(ping))
        .route(
            "/api/v1/info",
            post(|State(state): State<AppState>| async move {
                match state.read() { Ok(running) => Json(running.ctx.ping()).into_response(), Err(error) => error_response(&error) }
            }),
        )
        .route(
            "/api/v1/notices",
            post(|State(state): State<AppState>| async move {
                match state.read() { Ok(running) => Json(running.ctx.take_notices()).into_response(), Err(error) => error_response(&error) }
            }),
        )
        .route(
            "/api/v1/cancel",
            post(|State(state): State<AppState>, Json(body): Json<ops::CancelRequest>| async move {
                match state.read() { Ok(running) => Json(running.ctx.cancel(&body)).into_response(), Err(error) => error_response(&error) }
            }),
        )
        .route(
            "/api/v1/operation/progress",
            post(|State(state): State<AppState>, Json(body): Json<ops::CancelRequest>| async move {
                match state.read() {
                    Ok(running) => Json(running.ctx.operation_progress(&body)).into_response(),
                    Err(error) => error_response(&error),
                }
            }),
        )
        .route(
            "/api/v1/plan/cancel",
            post(|State(state): State<AppState>, Json(body): Json<ops::PlanRequest>| async move {
                match state.read() { Ok(running) => Json(running.ctx.cancel_plan(&body)).into_response(), Err(error) => error_response(&error) }
            }),
        )
        .route(
            "/api/v1/ui/hint",
            post(|Json(body): Json<Value>| async move {
                let request: hints::HintRequest = serde_json::from_value(body).unwrap_or_default();
                Json(hints::ui_hint(&request))
            }),
        )
        .route(
            "/api/v1/settings/data-directory",
            post(|State(state): State<AppState>, Json(body): Json<DataDirectoryRequest>| async move {
                match tokio::task::spawn_blocking(move || state.change_data_directory(body.directory)).await {
                    Ok(Ok(value)) => Json(value).into_response(),
                    Ok(Err(error)) => error_response(&error),
                    Err(_) => error_response(&Error::invalid(t!("service.migrationInterrupted"))),
                }
            }),
        )
        // Settings live next to service.json, so they work even while the data directory is
        // unavailable (no `ensure_access`).
        .route(
            "/api/v1/settings/get",
            post(|State(state): State<AppState>| async move {
                match state.read() { Ok(running) => Json(running.ctx.settings.view()).into_response(), Err(error) => error_response(&error) }
            }),
        )
        .route(
            "/api/v1/settings/set",
            post(|State(state): State<AppState>, Json(body): Json<settings::SettingsPatch>| async move {
                let outcome = tokio::task::spawn_blocking(move || {
                    let running = state.read()?;
                    running.ctx.settings.update(&body)
                })
                .await;
                match outcome {
                    Ok(Ok(value)) => Json(value).into_response(),
                    Ok(Err(error)) => error_response(&error),
                    Err(_) => error_response(&Error::invalid(t!("service.internalError"))),
                }
            }),
        )
        .route(
            "/api/v1/settings/secret",
            post(|State(state): State<AppState>| async move {
                let key = state.read().and_then(|running| running.ctx.settings.api_key());
                match key { Ok(key) => Json(json!({ "apiKey": key })).into_response(), Err(error) => error_response(&error) }
            }),
        )
        // The Word for Mac pane uploads a returned draft chosen in a file picker: the web view only
        // has the bytes, not a local path. Base64 of a 96 MB draft needs a larger body limit than
        // the 2 MB default.
        .route(
            "/api/v1/review/upload",
            post(|State(state): State<AppState>, Json(body): Json<ops::UploadReviewRequest>| async move {
                let outcome = tokio::task::spawn_blocking(move || {
                    let running = state.read()?;
                    running.ctx.upload_review(&body)
                })
                .await;
                match outcome {
                    Ok(Ok(value)) => Json(value).into_response(),
                    Ok(Err(error)) => error_response(&error),
                    Err(_) => error_response(&Error::invalid(t!("service.internalError"))),
                }
            })
            .layer(DefaultBodyLimit::max(132 * 1024 * 1024)),
        )
        .route(
            "/api/v1/diagnostics/export",
            post(|State(state): State<AppState>, Json(body): Json<diagnostics::ExportRequest>| async move {
                let outcome = tokio::task::spawn_blocking(move || {
                    let running = state.read()?;
                    diagnostics::export(&running.ctx, &state.token, &body)
                })
                .await;
                match outcome {
                    Ok(Ok(value)) => Json(value).into_response(),
                    Ok(Err(error)) => error_response(&error),
                    Err(_) => error_response(&Error::invalid(t!("service.internalError"))),
                }
            }),
        );
    route!(api, "/api/v1/status", Context::status);
    route!(api, "/api/v1/document/stamp", Context::document_stamp);
    route!(api, "/api/v1/history", Context::history);
    route!(api, "/api/v1/commit", Context::commit);
    route!(api, "/api/v1/branch/create", Context::create_branch);
    route!(api, "/api/v1/branch/deletable", Context::deletable_branches);
    route!(api, "/api/v1/branch/delete", Context::delete_branch);
    route!(api, "/api/v1/branch/switch", Context::switch_prepare);
    route!(api, "/api/v1/tag/create", Context::create_tag);
    route!(api, "/api/v1/tag/delete", Context::delete_tag);
    route!(api, "/api/v1/version/preview", Context::preview);
    route!(api, "/api/v1/version/export", Context::export);
    route!(api, "/api/v1/version/compare", Context::compare_files);
    route!(api, "/api/v1/version/diff-summary", Context::diff_summary);
    route!(api, "/api/v1/git/status", Context::git_status);
    route!(api, "/api/v1/git/install", Context::git_install);
    route!(api, "/api/v1/storage/stats", Context::storage_stats);
    route!(api, "/api/v1/storage/clean-cache", Context::clean_cache);
    route!(api, "/api/v1/storage/delete-document-history", Context::delete_document_history);
    route!(api, "/api/v1/storage/bindings", Context::bindings);
    route!(api, "/api/v1/version/restore", Context::restore_prepare);
    route!(api, "/api/v1/merge/collaboration", Context::collaboration_plan);
    route!(api, "/api/v1/merge/branch", Context::merge_branch_plan);
    route!(api, "/api/v1/merge/context", Context::merge_context);
    route!(api, "/api/v1/merge/versions", Context::merge_versions_plan);
    route!(api, "/api/v1/merge/register", Context::register_review);
    route!(api, "/api/v1/merge/finish", Context::finish_merge_prepare);
    route!(api, "/api/v1/review/import", Context::import_review);
    route!(api, "/api/v1/plan/apply", Context::apply_plan);
    route!(api, "/api/v1/remote/link", Context::remote_link);
    route!(api, "/api/v1/remote/fetch", Context::remote_fetch);
    route!(api, "/api/v1/remote/push", Context::remote_push);
    route!(api, "/api/v1/remote/pull", Context::remote_pull);
    route!(api, "/api/v1/remote/clone", Context::remote_clone);
    route!(api, "/api/v1/workspace/list", Context::workspace_list);
    route!(api, "/api/v1/workspace/open", Context::workspace_open);
    route!(api, "/api/v1/workspace/create-doc", Context::workspace_create_doc);
    route!(api, "/api/v1/workspace/create-folder", Context::workspace_create_folder);
    route!(api, "/api/v1/workspace/duplicate", Context::workspace_duplicate);
    route!(api, "/api/v1/workspace/rename", Context::workspace_rename);
    route!(api, "/api/v1/workspace/migrate-history", Context::workspace_migrate_history);
    route!(api, "/api/v1/workspace/trash", Context::workspace_trash);
    route!(api, "/api/v1/workspace/reveal", Context::workspace_reveal);
    route!(api, "/api/v1/workspace/choose", Context::workspace_choose);
    route!(api, "/api/v1/project/create", Context::project_create);
    route!(api, "/api/v1/project/status", Context::project_status);
    route!(api, "/api/v1/project/commit", Context::project_commit);
    route!(api, "/api/v1/project/relink", Context::project_relink);
    route!(api, "/api/v1/project/fetch", Context::project_fetch);
    route!(api, "/api/v1/project/push", Context::project_push);
    route!(api, "/api/v1/project/receive", Context::project_receive);
    route!(api, "/api/v1/project/clone", Context::project_clone);
    api.layer(middleware::from_fn_with_state(state.clone(), guard)).with_state(state)
}

async fn ping() -> Json<Value> {
    Json(json!({ "ok": true, "service": "wordgit", "version": env!("CARGO_PKG_VERSION"), "api": 1 }))
}

/// Origins that may call the service from a browser context:
/// - the WPS add-in's pages load from `file://`; Chromium reports their origin as `file://` or `null`,
/// - the Word for Mac task pane is served by this service at `http://localhost:<port>/` (or
///   `127.0.0.1:<port>`), so its same-origin calls arrive with that origin.
fn origin_allowed(origin: &str, port: u16) -> bool {
    if origin == "file://" || origin == "null" {
        return true;
    }
    let allowed = [format!("http://localhost:{port}"), format!("http://127.0.0.1:{port}")];
    allowed.iter().any(|candidate| origin.eq_ignore_ascii_case(candidate))
}

fn cors(headers: &mut HeaderMap, origin: Option<&HeaderValue>) {
    if let Some(origin) = origin {
        headers.insert(header::ACCESS_CONTROL_ALLOW_ORIGIN, origin.clone());
        headers.insert(header::VARY, HeaderValue::from_static("Origin"));
        headers.insert(header::ACCESS_CONTROL_ALLOW_METHODS, HeaderValue::from_static("GET, POST, OPTIONS"));
        headers.insert(header::ACCESS_CONTROL_ALLOW_HEADERS, HeaderValue::from_static("Content-Type, X-WordGit-Token"));
        headers.insert("access-control-allow-private-network", HeaderValue::from_static("true"));
        headers.insert(header::ACCESS_CONTROL_MAX_AGE, HeaderValue::from_static("600"));
    }
}

fn refuse(status: StatusCode, code: &str, message: &str) -> Response {
    (status, Json(json!({ "error": message, "kind": "forbidden", "code": code, "hint": null }))).into_response()
}

async fn guard(State(state): State<AppState>, request: Request, next: Next) -> Response {
    let host = request.headers().get(header::HOST).and_then(|h| h.to_str().ok()).unwrap_or("");
    let expected = [format!("127.0.0.1:{}", state.port), format!("localhost:{}", state.port)];
    if !expected.iter().any(|e| e.eq_ignore_ascii_case(host)) {
        return refuse(StatusCode::MISDIRECTED_REQUEST, "forbidden", "unexpected host");
    }
    let origin = request.headers().get(header::ORIGIN).cloned();
    if let Some(origin) = &origin {
        if !origin_allowed(origin.to_str().unwrap_or(""), state.port) {
            return refuse(StatusCode::FORBIDDEN, "forbidden", "origin not allowed");
        }
    }
    if request.method() == Method::OPTIONS {
        let mut response = Response::new(Body::empty());
        *response.status_mut() = StatusCode::NO_CONTENT;
        cors(response.headers_mut(), origin.as_ref());
        return response;
    }
    // The pane's own files (including `config.js`, which carries the token for that page) are
    // served without a token: they are readable only by the allowed origins above on loopback.
    let path = request.uri().path();
    let public = path == "/api/v1/ping" || (request.method() == Method::GET && path.starts_with(crate::word_addin::PREFIX));
    let token_ok = request
        .headers()
        .get(TOKEN_HEADER)
        .and_then(|t| t.to_str().ok())
        .is_some_and(|t| constant_time_eq(t.as_bytes(), state.token.as_bytes()));
    let mut response = if public || token_ok {
        next.run(request).await
    } else {
        refuse(StatusCode::UNAUTHORIZED, "unauthorized", &t!("service.badToken"))
    };
    response.headers_mut().insert(header::CACHE_CONTROL, HeaderValue::from_static("no-store"));
    cors(response.headers_mut(), origin.as_ref());
    response
}

fn constant_time_eq(a: &[u8], b: &[u8]) -> bool {
    a.len() == b.len() && a.iter().zip(b).fold(0u8, |acc, (x, y)| acc | (x ^ y)) == 0
}

/// `service.json` tells the add-in where the service listens and the token it must send.
pub fn write_service_file(path: &Path, port: u16, token: &str) -> std::io::Result<()> {
    if let Some(parent) = path.parent() {
        std::fs::create_dir_all(parent)?;
    }
    let text = serde_json::to_string_pretty(&json!({
        "port": port,
        "token": token,
        "pid": std::process::id(),
        "version": env!("CARGO_PKG_VERSION"),
    }))
    .unwrap_or_default();
    let temporary = wordgit_core::fsutil::sibling(path, ".tmp");
    {
        let mut options = std::fs::OpenOptions::new();
        options.write(true).create(true).truncate(true);
        #[cfg(unix)]
        {
            use std::os::unix::fs::OpenOptionsExt;
            options.mode(0o600);
        }
        use std::io::Write;
        let mut file = options.open(&temporary)?;
        file.write_all(text.as_bytes())?;
        file.sync_all()?;
    }
    std::fs::rename(&temporary, path)
}

const MAX_PING_RESPONSE_BYTES: u64 = 4096;

fn extract_ping_field<'a>(text: &'a str, key: &str) -> Option<&'a str> {
    let pattern = format!("\"{key}\"");
    let mut rest = text;
    while let Some(pos) = rest.find(&pattern) {
        let after_key = rest[pos + pattern.len()..].trim_start();
        if let Some(after_colon) = after_key.strip_prefix(':') {
            let after_colon = after_colon.trim_start();
            if let Some(value_rest) = after_colon.strip_prefix('"') {
                let end = value_rest.find('"')?;
                let value = &value_rest[..end];
                if !value.contains('\\') && value.len() <= 64 {
                    return Some(value);
                }
            }
        }
        rest = &rest[pos + pattern.len()..];
    }
    None
}

fn parse_ping_version(response: &str) -> Option<String> {
    let body = response
        .split_once("\r\n\r\n")
        .map(|(_, b)| b)
        .or_else(|| response.split_once("\n\n").map(|(_, b)| b))
        .unwrap_or(response);
    if extract_ping_field(body, "service") != Some("wordgit") {
        return None;
    }
    let version = extract_ping_field(body, "version")
        .filter(|v| v.chars().all(|c| c.is_ascii_alphanumeric() || matches!(c, '.' | '-' | '+')))
        .unwrap_or_default();
    Some(version.to_owned())
}

/// Returns the version reported by a WordGit service answering on `port` (`Some("")` if a legacy
/// response carries `"service":"wordgit"` without a `"version"` string), or `None` if nothing or
/// another program answers.
pub fn running_service_version(port: u16) -> Option<String> {
    use std::io::{Read, Write};
    let Ok(mut stream) = std::net::TcpStream::connect_timeout(
        &std::net::SocketAddr::from(([127, 0, 0, 1], port)),
        std::time::Duration::from_millis(500),
    ) else {
        return None;
    };
    let _ = stream.set_read_timeout(Some(std::time::Duration::from_secs(2)));
    let request = format!("GET /api/v1/ping HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\nConnection: close\r\n\r\n");
    if stream.write_all(request.as_bytes()).is_err() {
        return None;
    }
    let mut response = String::new();
    let _ = (&mut stream).take(MAX_PING_RESPONSE_BYTES).read_to_string(&mut response);
    parse_ping_version(&response)
}

fn parse_semver_triplet(version: &str) -> Option<(u64, u64, u64)> {
    let core = version.trim().split(['-', '+']).next()?;
    let mut parts = core.split('.');
    let major = parts.next()?.parse().ok()?;
    let minor = parts.next().unwrap_or("0").parse().ok()?;
    let patch = parts.next().unwrap_or("0").parse().ok()?;
    Some((major, minor, patch))
}

/// True when `running` is empty or strictly older than `current` in `major.minor.patch` order.
pub fn version_older(running: &str, current: &str) -> bool {
    let Some(cur) = parse_semver_triplet(current) else { return false };
    match parse_semver_triplet(running) {
        Some(run) => run < cur,
        None => running.trim().is_empty(),
    }
}

/// True when `running` is empty or at most `current` in `major.minor.patch` order.
pub fn version_equal_or_older(running: &str, current: &str) -> bool {
    let Some(cur) = parse_semver_triplet(current) else { return false };
    match parse_semver_triplet(running) {
        Some(run) => run <= cur,
        None => running.trim().is_empty(),
    }
}

const MAX_INFO_RESPONSE_BYTES: u64 = 16_384;

fn parse_info_ok(response: &str) -> bool {
    let (head, body) = response
        .split_once("\r\n\r\n")
        .or_else(|| response.split_once("\n\n"))
        .unwrap_or(("", response));
    let status = head.lines().next().unwrap_or("");
    if !(status.starts_with("HTTP/1.1 200") || status.starts_with("HTTP/1.0 200")) {
        return false;
    }
    serde_json::from_str::<Value>(body).ok().is_some_and(|value| {
        value["ok"] == true && value["service"] == "wordgit"
    })
}

/// True when `service_file` describes `port` and its token authenticates against `/api/v1/info`.
pub fn service_matches_file(service_file: &Path, port: u16) -> bool {
    use std::io::{Read, Write};
    let Ok(bytes) = std::fs::read(service_file) else { return false };
    let Ok(info) = serde_json::from_slice::<Value>(&bytes) else { return false };
    if info["port"].as_u64() != Some(u64::from(port)) {
        return false;
    }
    let Some(token) = info["token"].as_str().filter(|t| !t.is_empty() && !t.contains(['\r', '\n'])) else {
        return false;
    };
    let Ok(mut stream) = std::net::TcpStream::connect_timeout(
        &std::net::SocketAddr::from(([127, 0, 0, 1], port)),
        std::time::Duration::from_millis(500),
    ) else {
        return false;
    };
    let _ = stream.set_read_timeout(Some(std::time::Duration::from_secs(2)));
    let request = format!(
        "POST /api/v1/info HTTP/1.1\r\nHost: 127.0.0.1:{port}\r\n{TOKEN_HEADER}: {token}\r\nContent-Length: 0\r\nConnection: close\r\n\r\n"
    );
    if stream.write_all(request.as_bytes()).is_err() {
        return false;
    }
    let mut response = String::new();
    let _ = (&mut stream).take(MAX_INFO_RESPONSE_BYTES).read_to_string(&mut response);
    parse_info_ok(&response)
}

/// Whether a WordGit service already answers on `port`.
pub fn service_running(port: u16) -> bool {
    running_service_version(port).is_some()
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn origins_and_tokens() {
        assert!(origin_allowed("file://", 47821));
        assert!(origin_allowed("null", 47821));
        assert!(origin_allowed("http://localhost:47821", 47821));
        assert!(origin_allowed("http://127.0.0.1:47821", 47821));
        assert!(origin_allowed("HTTP://LOCALHOST:47821", 47821));
        assert!(!origin_allowed("http://localhost:47900", 47821));
        assert!(!origin_allowed("https://localhost:47821", 47821));
        assert!(!origin_allowed("http://localhost:47821.evil.example", 47821));
        assert!(!origin_allowed("http://evil.example", 47821));
        assert!(constant_time_eq(b"abc", b"abc"));
        assert!(!constant_time_eq(b"abc", b"abd"));
        assert!(!constant_time_eq(b"abc", b"ab"));
    }

    #[test]
    fn compares_running_service_versions() {
        assert!(version_older("0.12.0", "0.15.0"));
        assert!(version_older("", "0.15.0"));
        assert!(!version_older("0.15.0", "0.15.0"));
        assert!(!version_older("0.16.0", "0.15.0"));
        assert!(version_older("0.15.0-beta.1", "0.15.1"));
        assert!(version_equal_or_older("0.15.0", "0.15.0"));
        assert!(version_equal_or_older("0.12.0", "0.15.0"));
        assert!(version_equal_or_older("", "0.15.0"));
        assert!(!version_equal_or_older("0.16.0", "0.15.0"));
    }

    #[test]
    fn parses_bounded_ping_responses() {
        let standard = "HTTP/1.1 200 OK\r\ncontent-type: application/json\r\n\r\n{\"api\":1,\"ok\":true,\"service\":\"wordgit\",\"version\":\"0.15.2\"}";
        assert_eq!(parse_ping_version(standard).as_deref(), Some("0.15.2"));
        let spaced = "HTTP/1.1 200 OK\n\n{ \"service\" : \"wordgit\" , \"version\" : \"0.15.3-beta.1\" }";
        assert_eq!(parse_ping_version(spaced).as_deref(), Some("0.15.3-beta.1"));
        let legacy = "HTTP/1.1 200 OK\r\n\r\n{\"ok\":true,\"service\":\"wordgit\"}";
        assert_eq!(parse_ping_version(legacy).as_deref(), Some(""));
        let other = "HTTP/1.1 200 OK\r\nX-Note: \"service\":\"wordgit\"\r\n\r\n{\"service\":\"other\",\"version\":\"1.0.0\"}";
        assert_eq!(parse_ping_version(other), None);
    }

    #[test]
    fn parses_info_responses_and_matches_service_file() {
        use std::io::{Read, Write};
        assert!(parse_info_ok("HTTP/1.1 200 OK\r\ncontent-type: application/json\r\n\r\n{\"ok\":true,\"service\":\"wordgit\",\"api\":1}"));
        assert!(!parse_info_ok("HTTP/1.1 401 Unauthorized\r\n\r\n{\"ok\":true,\"service\":\"wordgit\"}"));
        assert!(!parse_info_ok("HTTP/1.1 200 OK\r\n\r\n{\"ok\":true,\"service\":\"other\"}"));
        assert!(!parse_info_ok("HTTP/1.1 200 OK\r\n\r\nnot-json"));

        let listener = std::net::TcpListener::bind(("127.0.0.1", 0)).unwrap();
        let port = listener.local_addr().unwrap().port();
        let expected_token = "tok_expected_123";
        let server = std::thread::spawn(move || {
            for _ in 0..2 {
                let (mut stream, _) = listener.accept().unwrap();
                let mut buf = [0u8; 1024];
                let n = stream.read(&mut buf).unwrap_or(0);
                let req = String::from_utf8_lossy(&buf[..n]).to_ascii_lowercase();
                let authorized = req.contains(&format!("{TOKEN_HEADER}: {expected_token}"));
                let reply = if authorized {
                    "HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n{\"ok\":true,\"service\":\"wordgit\",\"api\":1}"
                } else {
                    "HTTP/1.1 401 Unauthorized\r\nContent-Type: application/json\r\nConnection: close\r\n\r\n{\"error\":\"unauthorized\"}"
                };
                let _ = stream.write_all(reply.as_bytes());
            }
        });

        let dir = std::env::temp_dir().join(format!("wg-svc-match-{}", wordgit_core::random_hex(4)));
        std::fs::create_dir_all(&dir).unwrap();
        let path = dir.join("service.json");
        write_service_file(&path, port, "tok_stale_999").unwrap();
        assert!(!service_matches_file(&path, port));
        write_service_file(&path, port, expected_token).unwrap();
        assert!(service_matches_file(&path, port));
        let _ = std::fs::remove_dir_all(&dir);
        server.join().unwrap();
    }
}
