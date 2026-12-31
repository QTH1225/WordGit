//! `wordgit` — local service and command line for WordGit.
//!
//! ```text
//! wordgit serve [--port N]            run the service the WPS add-in talks to
//! wordgit install [--addin DIR]       deploy the WPS add-in, enable autostart, start the service
//! wordgit uninstall                   remove the add-in and autostart (history is kept)
//! wordgit git status|install          show the Git in use / download the pinned MinGit (Windows)
//! wordgit call <endpoint> [JSON]      run one API operation in-process and print the JSON result
//! wordgit status|log <doc>            shortcuts for common calls
//! wordgit commit <doc> -m <message>
//! wordgit version
//! ```

mod collaboration;
mod data_directory;
mod diagnostics;
mod hints;
mod install;
mod ops;
mod service;
mod settings;
mod views;
mod word_addin;

use ops::Context;
use serde_json::{json, Value};
use std::path::PathBuf;
use std::process::ExitCode;
use std::sync::Arc;
use std::time::Duration;
use wordgit_core::maintenance::Maintenance;
use wordgit_core::paths::AppPaths;
use wordgit_core::t;

const IDLE_FOR_MAINTENANCE: Duration = Duration::from_secs(20);

fn main() -> ExitCode {
    let args: Vec<String> = std::env::args().skip(1).collect();
    // Command-line output follows the configured interface language too (WORDGIT_LANGUAGE wins).
    wordgit_core::i18n::set_language(&settings::SettingsStore::open(&AppPaths::from_environment().root).get().language);
    let command = args.first().map(String::as_str).unwrap_or("help");
    let result = match command {
        "serve" => serve(&args[1..]),
        "install" => install(&args[1..]),
        "uninstall" => uninstall(),
        "data-directory" => configure_directory(&args[1..]),
        "git" => git_command(&args[1..]),
        "call" => call(&args[1..]),
        "status" | "log" | "commit" => shortcut(command, &args[1..]),
        "version" | "--version" | "-V" => {
            println!("wordgit {}", env!("CARGO_PKG_VERSION"));
            Ok(())
        }
        _ => {
            println!("{}", t!("cli.usage", example = r#"'{"document":"/x/a.docx","name":"review"}'"#));
            Ok(())
        }
    };
    match result {
        Ok(()) => ExitCode::SUCCESS,
        Err(message) => {
            eprintln!("{message}");
            ExitCode::FAILURE
        }
    }
}

fn option(args: &[String], name: &str) -> Option<String> {
    args.iter().position(|a| a == name).and_then(|i| args.get(i + 1)).cloned()
}

fn context(paths: AppPaths) -> Result<Arc<Context>, String> {
    let paths = data_directory::load(paths).map_err(|error| error.to_string())?;
    // Without Git the service still starts, so the add-in can offer to download it; operations
    // look for Git again on every call until one is found.
    let git = wordgit_core::git::Git::find().ok();
    let ctx = make_context(paths, git);
    ctx.settings.apply_language();
    Ok(ctx)
}

/// `wordgit git [status]` and `wordgit git install [--archive ZIP] [--force]`.
fn git_command(args: &[String]) -> Result<(), String> {
    use wordgit_core::git::{Git, GitSource, PREFERRED_SYSTEM_VERSION};
    use wordgit_core::mingit;
    let root = AppPaths::from_environment().root;
    match args.first().map(String::as_str).unwrap_or("status") {
        "status" => {
            let pin = mingit::pin();
            let value = match Git::locate() {
                Ok(location) => json!({ "found": true, "path": location.path, "version": location.version, "source": location.source }),
                Err(error) => json!({ "found": false, "error": error.to_string() }),
            };
            println!("{}", serde_json::to_string_pretty(&json!({
                "git": value,
                "pinnedVersion": pin.version,
                "pinnedInstalled": mingit::pinned_installed(&root),
            })).unwrap_or_default());
            Ok(())
        }
        "install" => {
            if let Some(archive) = option(args, "--archive") {
                let executable = mingit::install_archive(&root, std::path::Path::new(&archive)).map_err(|e| e.to_string())?;
                println!("{}", t!("cli.gitInstalledFromArchive", path = executable.display()));
                return Ok(());
            }
            let force = args.iter().any(|a| a == "--force");
            if !force {
                if let Ok(location) = Git::locate() {
                    let numbers: Vec<u32> = location.version.split('.').filter_map(|p| p.parse().ok()).collect();
                    let recent = (numbers.first().copied().unwrap_or(0), numbers.get(1).copied().unwrap_or(0)) >= PREFERRED_SYSTEM_VERSION;
                    let pinned = location.source == GitSource::Bundled && mingit::pinned_installed(&root);
                    if (recent && location.source != GitSource::Bundled) || pinned {
                        println!("{}", t!("cli.gitUpToDate", version = &location.version, path = location.path.display()));
                        return Ok(());
                    }
                }
            }
            if !cfg!(windows) {
                return Err(t!("cli.mingitWindowsOnly"));
            }
            let pin = mingit::pin();
            println!("{}", t!("cli.gitDownloading", version = pin.version, size = pin.size / 1_048_576));
            let mut last_step = u64::MAX;
            let mut last_host = String::new();
            let cancel = std::sync::atomic::AtomicBool::new(false);
            let executable = mingit::ensure(&root, &cancel, &mut |done, total, host| {
                use std::io::Write;
                if host != last_host {
                    println!("{}", t!("cli.downloadSource", host));
                    last_host = host.to_string();
                    last_step = u64::MAX;
                }
                let total = if total == 0 { pin.size } else { total };
                let step = done * 10 / total.max(1);
                if step != last_step {
                    last_step = step;
                    println!("  {} / {} MB", done / 1_048_576, total / 1_048_576);
                    let _ = std::io::stdout().flush();
                }
            })
            .map_err(|e| e.to_string())?;
            println!("{}", t!("cli.gitInstalled", path = executable.display()));
            Ok(())
        }
        other => Err(t!("cli.unknownGitCommand", command = other)),
    }
}

fn make_context(paths: AppPaths, git: Option<PathBuf>) -> Arc<Context> {
    let maintenance = Maintenance::new(paths.clone(), git.clone(), IDLE_FOR_MAINTENANCE);
    Context::new(paths, git, maintenance)
}

fn service_lock(paths: &AppPaths) -> Result<wordgit_core::fsutil::FileLock, String> {
    wordgit_core::fsutil::try_lock(&paths.root.join("service.lock")).map_err(|error| error.to_string())?
        .ok_or_else(|| t!("cli.serviceLocked"))
}

fn configure_directory(args: &[String]) -> Result<(), String> {
    let base = AppPaths::from_environment();
    if let Some(target) = args.first() {
        let _service = service_lock(&base)?;
        if service::service_running(service::DEFAULT_PORT) {
            return Err(t!("cli.serviceRunning"));
        }
        let paths = data_directory::load(base).map_err(|error| error.to_string())?;
        let moved = data_directory::migrate(&paths, std::path::Path::new(target)).map_err(|error| error.to_string())?;
        println!("{}\n{}", moved.paths.data_directory().display(), moved.message);
    } else {
        let paths = data_directory::load(base).map_err(|error| error.to_string())?;
        println!("{}", paths.data_directory().display());
    }
    Ok(())
}

fn serve(args: &[String]) -> Result<(), String> {
    let port: u16 = option(args, "--port").map(|p| p.parse().map_err(|_| t!("cli.badPort"))).transpose()?.unwrap_or(service::DEFAULT_PORT);
    let base = AppPaths::from_environment();
    let service_file = base.root.join("service.json");
    if let Some(running_version) = service::running_service_version(port) {
        let stale_version = service::version_older(&running_version, env!("CARGO_PKG_VERSION"));
        if !stale_version {
            if service::service_matches_file(&service_file, port) {
                println!("{}", t!("cli.alreadyRunning", port));
                return Ok(());
            }
            // Give a sibling process holding `service.lock` a brief window to finish writing `service.json`.
            if wordgit_core::fsutil::try_lock(&base.root.join("service.lock")).ok().flatten().is_none() {
                let deadline = std::time::Instant::now() + std::time::Duration::from_secs(2);
                while std::time::Instant::now() < deadline {
                    std::thread::sleep(std::time::Duration::from_millis(120));
                    if service::service_matches_file(&service_file, port) {
                        println!("{}", t!("cli.alreadyRunning", port));
                        return Ok(());
                    }
                }
            }
        }
        // Replace an older service, or an orphaned same-version service whose token no longer matches `service.json`.
        // Never kill a strictly newer version.
        if stale_version || service::version_equal_or_older(&running_version, env!("CARGO_PKG_VERSION")) {
            #[cfg(windows)]
            install::stop_windows_service(&base, port);
            #[cfg(target_os = "linux")]
            let _ = install::linux::stop_service(&base);
            #[cfg(target_os = "macos")]
            let _ = install::macos::stop_service(&base);
        }
        if service::service_running(port) {
            if service::service_matches_file(&service_file, port) {
                println!("{}", t!("cli.alreadyRunning", port));
                return Ok(());
            }
            return Err(t!("cli.serviceRunning"));
        }
    }
    let _service = service_lock(&base)?;
    let ctx = context(base)?;
    ctx.startup();
    let token = wordgit_core::random_hex(24);
    let runtime = tokio::runtime::Builder::new_multi_thread().enable_all().build().map_err(|e| e.to_string())?;
    let result = runtime.block_on(async {
        #[cfg(unix)]
        let mut terminate = tokio::signal::unix::signal(tokio::signal::unix::SignalKind::terminate()).map_err(|error| error.to_string())?;
        let listener = tokio::net::TcpListener::bind(("127.0.0.1", port))
            .await
            .map_err(|e| t!("cli.listenFailed", port, error = e))?;
        let service_file = ctx.paths.root.join("service.json");
        service::write_service_file(&service_file, port, &token).map_err(|e| e.to_string())?;
        eprintln!("{}", t!("cli.listening", version = env!("CARGO_PKG_VERSION"), port, path = ctx.paths.data_directory().display()));
        let state = service::AppState::new(ctx, token, port);
        let app = service::router(state);
        let shutdown = async move {
            #[cfg(unix)]
            tokio::select! {
                _ = tokio::signal::ctrl_c() => {},
                _ = terminate.recv() => {},
            }
            #[cfg(not(unix))]
            let _ = tokio::signal::ctrl_c().await;
        };
        let served = axum::serve(listener, app).with_graceful_shutdown(shutdown).await.map_err(|e| e.to_string());
        wordgit_core::fsutil::try_remove(&service_file);
        served
    });
    result
}

fn install(args: &[String]) -> Result<(), String> {
    let paths = AppPaths::from_environment();
    let source = option(args, "--addin")
        .map(PathBuf::from)
        .or_else(install::bundled_addin)
        .or_else(install::bundled_word_addin)
        .ok_or_else(|| t!("cli.addinNotFound"))?;
    let autostart = !args.iter().any(|a| a == "--no-autostart");
    // A `manifest.xml` (without `ribbon.xml`) marks the Office.js task pane add-in for Word on
    // macOS; `ribbon.xml` marks the WPS Writer add-in.
    let word_addin = !source.join("ribbon.xml").is_file() && source.join("manifest.xml").is_file();
    #[cfg(target_os = "linux")]
    use install::linux as platform;
    #[cfg(target_os = "macos")]
    use install::macos as platform;
    #[cfg(any(target_os = "linux", target_os = "macos"))]
    let _installation = {
        if !source.join("ribbon.xml").is_file() && !word_addin {
            return Err(t!("install.addinMissing", path = source.display()));
        }
        let lock = platform::lock_installation(&paths).map_err(|error| error.to_string())?;
        if autostart {
            platform::stop_service(&paths).and_then(|()| platform::ensure_default_port()).map_err(|error| error.to_string())?;
        }
        lock
    };
    #[cfg(windows)]
    if autostart {
        install::stop_windows_service(&paths, service::DEFAULT_PORT);
    }
    if let Some(directory) = option(args, "--data-directory") {
        configure_directory(&[directory])?;
    }
    if word_addin {
        #[cfg(target_os = "macos")]
        install::macos::install_word_addin(&source, &paths, service::DEFAULT_PORT).map_err(|error| error.to_string())?;
        #[cfg(not(target_os = "macos"))]
        return Err(t!("cli.wordAddinMacOnly").to_string());
    } else {
        let folder = install::install_addin(&source, &paths, env!("CARGO_PKG_VERSION")).map_err(|e| e.to_string())?;
        // The installed ribbon.xml follows the configured interface language.
        settings::SettingsStore::open(&paths.root).apply_language();
        println!("{}", t!("cli.addinInstalled", path = folder.display()));
    }
    if autostart {
        let executable = std::env::current_exe().map_err(|e| e.to_string())?;
        #[cfg(any(target_os = "linux", target_os = "macos"))]
        let executable = platform::install_executable(&executable, &paths).map_err(|error| error.to_string())?;
        println!("{}", install::enable_autostart(&executable).map_err(|e| e.to_string())?);
        #[cfg(target_os = "macos")]
        let started_by_launchd = match platform::load_launch_agent(&platform::plist_path()) {
            Ok(()) => {
                platform::wait_for_launchd_service(&paths).map_err(|error| error.to_string())?;
                println!("{}", t!("cli.serviceStarted"));
                true
            }
            Err(reason) => {
                if !reason.is_empty() {
                    let detail = format!("launchctl failed ({reason})");
                    paths.log_error(&detail);
                    eprintln!("Warning: {detail}");
                }
                false
            }
        };
        #[cfg(not(target_os = "macos"))]
        let started_by_launchd = false;
        if !started_by_launchd && (cfg!(any(target_os = "linux", target_os = "macos")) || !service::service_running(service::DEFAULT_PORT)) {
            let mut command = std::process::Command::new(&executable);
            command.arg("serve").stdin(std::process::Stdio::null()).stdout(std::process::Stdio::null()).stderr(std::process::Stdio::null());
            #[cfg(windows)]
            {
                use std::os::windows::process::CommandExt;
                command.creation_flags(0x08000000); // CREATE_NO_WINDOW
            }
            #[cfg(unix)]
            {
                use std::os::unix::process::CommandExt;
                // SAFETY: setsid is async-signal-safe; detaches the fallback service from the
                // controlling terminal so closing Install.command does not send it SIGHUP.
                unsafe {
                    command.pre_exec(|| {
                        if libc::setsid() == -1 {
                            return Err(std::io::Error::last_os_error());
                        }
                        Ok(())
                    });
                }
            }
            let _child = command.spawn().map_err(|e| t!("cli.startFailed", error = e))?;
            #[cfg(any(target_os = "linux", target_os = "macos"))]
            {
                let mut child = _child;
                platform::wait_for_service(&mut child, &paths).map_err(|error| error.to_string())?;
            }
            println!("{}", t!("cli.serviceStarted"));
        }
    }
    if word_addin {
        println!("{}", t!("cli.restartWord"));
    } else {
        println!("{}", t!("cli.restartWps"));
    }
    Ok(())
}

fn uninstall() -> Result<(), String> {
    #[cfg(target_os = "linux")]
    use install::linux as platform;
    #[cfg(target_os = "macos")]
    use install::macos as platform;
    #[cfg(any(target_os = "linux", target_os = "macos"))]
    let (paths, _installation) = {
        let paths = AppPaths::from_environment();
        let lock = platform::lock_installation(&paths).map_err(|error| error.to_string())?;
        platform::stop_service(&paths).map_err(|error| error.to_string())?;
        (paths, lock)
    };
    install::uninstall_addin().map_err(|e| e.to_string())?;
    #[cfg(target_os = "macos")]
    install::macos::uninstall_word_addin();
    install::disable_autostart().map_err(|e| e.to_string())?;
    #[cfg(any(target_os = "linux", target_os = "macos"))]
    platform::uninstall_executable(&paths).map_err(|error| error.to_string())?;
    println!("{}", t!("cli.uninstalled"));
    Ok(())
}

/// Runs one operation in-process (no HTTP), printing the JSON result. Used by tests and scripts.
pub fn dispatch(ctx: &Context, endpoint: &str, mut body: Value) -> Result<Value, String> {
    fn parse<T: serde::de::DeserializeOwned>(body: Value) -> Result<T, String> {
        serde_json::from_value(body).map_err(|e| t!("service.badRequest", error = e))
    }
    ctx.settings.apply_identity(&mut body);
    let result = match endpoint.trim_start_matches('/').trim_start_matches("api/v1/") {
        "info" | "ping" => Ok(ctx.ping()),
        "notices" => Ok(ctx.take_notices()),
        "settings/get" => Ok(ctx.settings.view()),
        "settings/set" => ctx.settings.update(&parse(body)?),
        "diagnostics/export" => diagnostics::export(ctx, "", &parse(body)?),
        "status" => ctx.status(&parse(body)?),
        "history" => ctx.history(&parse(body)?),
        "commit" => ctx.commit(&parse(body)?),
        "branch/create" => ctx.create_branch(&parse(body)?),
        "branch/deletable" => ctx.deletable_branches(&parse(body)?),
        "branch/delete" => ctx.delete_branch(&parse(body)?),
        "branch/switch" => ctx.switch_prepare(&parse(body)?),
        "version/preview" => ctx.preview(&parse(body)?),
        "version/export" => ctx.export(&parse(body)?),
        "version/compare" => ctx.compare_files(&parse(body)?),
        "version/restore" => ctx.restore_prepare(&parse(body)?),
        "git/status" => ctx.git_status(&parse(body)?),
        "git/install" => ctx.git_install(&parse(body)?),
        "storage/stats" => ctx.storage_stats(&parse(body)?),
        "storage/bindings" => ctx.bindings(&parse(body)?),
        "storage/clean-cache" => ctx.clean_cache(&parse(body)?),
        "storage/delete-document-history" => ctx.delete_document_history(&parse(body)?),
        "merge/collaboration" => collaboration::plan(&parse(body)?),
        "merge/branch" => ctx.merge_branch_plan(&parse(body)?),
        "merge/versions" => ctx.merge_versions_plan(&parse(body)?),
        "merge/register" => ctx.register_review(&parse(body)?),
        "merge/finish" => ctx.finish_merge_prepare(&parse(body)?),
        "review/import" => ctx.import_review(&parse(body)?),
        "review/upload" => ctx.upload_review(&parse(body)?),
        "plan/apply" => ctx.apply_plan(&parse(body)?),
        "plan/cancel" => Ok(ctx.cancel_plan(&parse(body)?)),
        "remote/link" => ctx.remote_link(&parse(body)?),
        "remote/fetch" => ctx.remote_fetch(&parse(body)?),
        "remote/push" => ctx.remote_push(&parse(body)?),
        "remote/pull" => ctx.remote_pull(&parse(body)?),
        "remote/clone" => ctx.remote_clone(&parse(body)?),
        "project/create" => ctx.project_create(&parse(body)?),
        "project/status" => ctx.project_status(&parse(body)?),
        "project/commit" => ctx.project_commit(&parse(body)?),
        "project/fetch" => ctx.project_fetch(&parse(body)?),
        "project/push" => ctx.project_push(&parse(body)?),
        "project/receive" => ctx.project_receive(&parse(body)?),
        "project/clone" => ctx.project_clone(&parse(body)?),
        "ui/hint" => Ok(hints::ui_hint(&parse(body)?)),
        other => return Err(t!("cli.unknownEndpoint", endpoint = other)),
    };
    result.map_err(|e| e.to_string())
}

fn call(args: &[String]) -> Result<(), String> {
    let endpoint = args.first().ok_or_else(|| t!("cli.callUsage"))?;
    let body: Value = match args.get(1) {
        Some(text) => serde_json::from_str(text).map_err(|e| t!("cli.badJson", error = e))?,
        None => json!({}),
    };
    let base = AppPaths::from_environment();
    let _access = data_directory::access_lock(&base, false).map_err(|error| error.to_string())?;
    let ctx = context(base)?;
    if !matches!(endpoint.trim_start_matches('/').trim_start_matches("api/v1/"), "info" | "settings/get" | "settings/set") {
        data_directory::ensure_access(&ctx.paths).map_err(|error| error.to_string())?;
    }
    let value = dispatch(&ctx, endpoint, body)?;
    println!("{}", serde_json::to_string_pretty(&value).unwrap_or_default());
    Ok(())
}

fn shortcut(command: &str, args: &[String]) -> Result<(), String> {
    let document = args.first().ok_or_else(|| t!("cli.documentRequired"))?;
    let base = AppPaths::from_environment();
    let _access = data_directory::access_lock(&base, false).map_err(|error| error.to_string())?;
    let ctx = context(base)?;
    data_directory::ensure_access(&ctx.paths).map_err(|error| error.to_string())?;
    let value = match command {
        "status" => dispatch(&ctx, "status", json!({ "document": document }))?,
        "log" => dispatch(&ctx, "history", json!({ "document": document }))?,
        _ => {
            let message = option(args, "-m").ok_or_else(|| t!("cli.messageRequired"))?;
            let author = option(args, "--author").unwrap_or_else(|| std::env::var("USER").or_else(|_| std::env::var("USERNAME")).unwrap_or_default());
            dispatch(&ctx, "commit", json!({ "document": document, "message": message, "author": author }))?
        }
    };
    if command == "log" {
        for revision in value["history"].as_array().into_iter().flatten() {
            println!(
                "{}  {}  {}  · {}",
                &revision["id"].as_str().unwrap_or("")[..8.min(revision["id"].as_str().unwrap_or("").len())],
                revision["date"].as_str().unwrap_or(""),
                revision["subject"].as_str().unwrap_or(""),
                revision["author"].as_str().unwrap_or("")
            );
        }
    } else {
        println!("{}", serde_json::to_string_pretty(&value).unwrap_or_default());
    }
    Ok(())
}
