# Changelog

This page summarizes how WordGit has evolved across its major releases. To download the installer of any past stable or Beta preview release, go to [Download & Install (direct install from GitHub Releases)](/en/guide/installation) and pick the version from the version drop-down to download it in one click.

## Latest on the Development Branch (Upcoming)

- **English and Chinese interface, plus one Settings window**: all text in Word, WPS and the kernel is now managed per language and follows the system language by default; the website and online manual are also available in English. In the ribbon's **Settings & About** group, **Settings** replaces the former **Data Folder** button and brings together four pages: **General & Author** (interface language, commit author, uncommitted-work reminder), **AI Summary**, **Storage** and **Updates & Diagnostics** (beta update notifications, Export Diagnostics). Settings are stored by the kernel and shared by Word and WPS; existing AI settings and the beta option are migrated automatically.
- **Encrypted API key**: the AI Summary API key is now encrypted by the kernel (DPAPI bound to the current user on Windows), and WPS no longer stores it in plain text.
- **Commit Several, reminders and diagnostics packages**: **Project Overview** gains **Commit Several…** to commit several documents with one message; the pane gently reminds you when changes have stayed uncommitted for a while; **Export Diagnostics** creates a `.zip` with user folders, tokens, API keys and remote sign-in details removed and no document content.
- **Modern ribbon layout that separates frequent from occasional actions, with 20 unified vector icons**: the top **WordGit** tab has been restructured into 6 groups — Commit & Review, Branches, Past Versions, Project, Collaboration, and Settings & About. Frequent main-workflow actions use full-height large buttons, while grouped secondary actions use three-row compact buttons; the former project-manager button has been renamed **Project Panel**. Word and WPS now share 20 distinct, dedicated vector icons and a transparent brand logo; on Word, 32-bit premultiplied-alpha DIBs automatically adapt to high-DPI displays and light/dark themes.
- **Zero-setup automatic configuration of a slim MinGit (Windows)**: if Git 2.46+ is not installed, the installer and the add-in can automatically download and verify a slim MinGit (about 50 MB) from Huawei Cloud / npmmirror mirrors in mainland China, with offline archive import and a maintenance entry under **About WordGit → Install / Repair Git**.
- **Left "Project" pane and a unified repository for multiple documents**: a whole folder can be made a WordGit project, where several `.docx` files share one deduplicated history repository and one remote repository while each keeps its own branches. The left file tree shows modification / sync badges live, moving or renaming files within the project automatically reconnects them to their history, and fetch and push can be done in batch.
- **Enhanced semantic diffs and AI commit summaries**: new semantic diff analysis of `.docx` sections, paragraphs, tables and **comments added / removed / resolved**, with fully offline rule-based summaries and support for DeepSeek, Qwen (Tongyi Qianwen), Zhipu GLM, OpenAI and local Ollama; new **View Change Summary** for historical versions, with a one-click copy window.
- **Cross-platform expansion and polish**: support for linking self-hosted Git servers (Gitea / GitLab with custom ports, IPv4 addresses and multi-level paths), a 15-minute no-timeout grace period while waiting for remote sign-in, WPS Office support on macOS (universal for Apple Silicon / Intel), and unified UI wording plus error-code troubleshooting suggestions across both editors.

---

## v0.14.0

- **Live save-state sync**: after saving a document with `Ctrl + S` in Microsoft Word, the commit graph sidebar on the right automatically refreshes its "uncommitted changes" status.
- **Smooth upgrades for WPS on Linux**: during an upgrade, the old background core engine is stopped automatically and the new one is started from the fixed installation folder, fully preserving the existing data folder and preview history.
- **Improved data folder dialog**: the **Data Folder** window in Word clearly shows the current storage path and lets you edit the path manually or choose a new location with a folder picker; the move runs once validation passes.
- **Update dialog and installation compliance**: the new-version notification now shows the full changelog and offers a "Skip this version" option; the Windows installer adds a disclaimer confirmation step before installation.

---

## v0.13.0

- **Automatic update checks and a Beta channel**: after starting, Word and WPS can silently check GitHub Releases for new versions and show a dialog with the version comparison, release notes and a direct download button; manual checks and opt-in Beta preview notifications are supported.
- **Custom history data folder**: both the Windows setup wizard and the Word / WPS ribbons let you choose and move the `repositories` history folder.
- **Silent, windowless autostart**: the new `wordgit-launcher.exe` fixes a black console window briefly flashing when the background core engine autostarts at Windows login.
- **Automated multi-platform release pipeline**: pushing a version tag makes GitHub Actions run the full regression test suite and automatically package the Windows installer, a static Linux x86_64 package, a full source package and `SHA256SUMS.txt`.

---

## v0.12.0

- **Unified on a Rust core architecture**: Word (.NET COM add-in) and WPS (JS add-in) now fully share the same local Rust service core `wordgit` (listening on `127.0.0.1` only, with random token authentication), eliminating duplicated logic between the two editors.
- **Two-phase atomic document replacement**: Switch Branch, Restore Old Version, fast-forward Pull and Finish Merge all use the "lock and create plan → close document → write recovery log and replace atomically → reopen automatically" protocol; after an abnormal exit, the next start automatically rolls back or recovers.
- **Sidebar first-frame skeleton and cancellable remote operations**: opening the commit graph sidebar immediately draws a fixed skeleton screen while history is read asynchronously in the background without freezing; remote network operations can be cancelled at any time, cleaning up the entire Git process tree.

---

## v0.11.0 – v0.11.2

- **Improved Commit and About dialogs (0.11.2)**: the Commit dialog is split into a required single-line title and a multi-line description, keeping the `Ctrl + Enter` quick-commit shortcut; dialogs are centered on the host window and adapt to the system's large-font scaling.
- **Reused sidebar state cache (0.11.1)**: toggling the **Commit Graph** repeatedly for the same document reopens it instantly from cache, preserving the branch filter, selected row and scroll position, with zero extra I/O on repeated clicks.
- **Production-grade storage reliability (0.11.0)**: `core.fsync=committed` power-loss protection is enabled; Save Old Version As writes to a temporary file, verifies it and then renames it atomically; pack files are consolidated geometrically in the background when idle and expired unreachable objects are cleaned up periodically; logs automatically redact the user folder.

---

## v0.9.5 – v0.10.7 (Early Milestones)

- **v0.10.x**: added remote repository linking, cloning, fetching, pulling and pushing for standalone documents; when both sides diverge, a two-parent merge commit can be created through a native tracked-changes review; introduced detection of duplicate tracked changes across multiple returned-draft merges, and composition in a hidden background Word instance (without stealing foreground focus).
- **v0.9.x**: established the content-chunked deduplicated storage format and end-to-end streaming reads and writes (peak memory decoupled from document size); introduced the "import the advisor's returned draft as a separate branch and merge it via three-way review" workflow; shipped the standalone self-extracting `Setup.exe` setup and maintenance wizard.
