# Changelog

This page summarizes the release highlights of WordGit. To download any stable or Beta preview installer, go to [Download & Install](/en/guide/installation) and select the version from the drop-down.

## v0.16.0

- Added a Word top document tab bar, detach/side-by-side windows, and auto-exit when closing all tabs
- Added configurable sidebar docking and drag-to-reorder section headers
- Embedded a "Current Changes" preview in the right pane with inline diffs, search, filters, and jump-to-text ([#12](https://github.com/QTH1225/WordGit/issues/12))
- Added click-to-jump for tables, images, and charts, plus formatting and empty-paragraph stats ([#12](https://github.com/QTH1225/WordGit/issues/12))
- Added replaced-document detection, history archive/re-link, and rename history sync ([#10](https://github.com/QTH1225/WordGit/issues/10))
- Smartly follow the active document in the Project Panel with file actions and confirmed single-document history deletion
- Faster in-process Word comparison, smoother startup without flicker, and better handling of comment-heavy documents
- Fixed caption IME interruptions, stuck WPS dialog busy states ([#11](https://github.com/QTH1225/WordGit/issues/11), [#13](https://github.com/QTH1225/WordGit/issues/13)), and unnecessary background polling
- Fixed installer issues with spaces in paths ([#9](https://github.com/QTH1225/WordGit/issues/9)), macOS WPS dialog lockups, and cross-mount Trash moves

---

## v0.15.2

- Upgraded Project Panel document tabs to an OfficeTab-style workflow: single-window tabs for all document and session types, status badges, New button, drag-to-reorder, middle-click close, tab locking, and in-place rename
- Automatically scrub temporary session and missing files from Recently Closed, and hide the section when empty
- Added a custom installer Temp directory (`/temp`, `WORDGIT_TEMP`), Windows 10/11 OS check, and automatic ZIP download unblocking on Windows ([#5](https://github.com/QTH1225/WordGit/issues/5))
- Added one-click machine-wide COM registration repair in Windows Setup for PCs where Word fails to load per-user add-ins ([#6](https://github.com/QTH1225/WordGit/issues/6))
- Added OLE `IMessageFilter` retry to fix intermittent `RPC_E_CALL_REJECTED` errors when Word is busy ([#7](https://github.com/QTH1225/WordGit/issues/7))

---

## v0.15.1

- Automatically replace older background core processes on upgrade
- Live English / Chinese switching and 3-row flush-left layout on the WPS ribbon
- Polished sidebars, filters, and dialogs across platforms and high-DPI displays
- Added a Project Panel recently closed documents limit under Settings

---

## v0.15.0

- English & Chinese UI, live language switching in Word, and bilingual Windows installer
- Unified 5-page Settings Center, adaptive light/dark theme, and independent startup side pane options
- Modern 6-group / 19-button ribbon, unified vector icons, and Commit Graph search / milestone filters
- Multi-document Projects, left Project Panel, batch commit, and batch fetch / push
- Semantic diffs (including comments), upgraded AI commit summaries, and kernel-encrypted API keys
- Zero-setup slim MinGit auto-download and offline archive import on Windows
- macOS (Apple Silicon / Intel universal) WPS Office support and self-hosted Git enhancements
- Commit author settings, uncommitted-work reminders, verified in-app updates, and redacted diagnostics export

---

## v0.14.0

- Live save-state sync in the Commit Graph pane after pressing `Ctrl + S` in Word
- Smooth Linux WPS upgrades preserving existing data folders and preview history
- Editable path and folder picker in Word's Data Folder dialog
- Full release notes and "Skip this version" option in the update prompt
- Disclaimer confirmation step before Windows installation

---

## v0.13.0

- Automatic GitHub Releases update checks and opt-in Beta preview channel
- Custom history data folder selection and migration in setup and Word / WPS
- Silent windowless autostart launcher `wordgit-launcher.exe`
- Automated multi-platform release pipeline with `SHA256SUMS.txt`

---

## v0.12.0

- Unified Word and WPS on the shared local Rust core engine `wordgit`
- Two-phase atomic document replacement with crash-recovery journal
- First-frame sidebar skeleton and cancellable remote Git operations

---

## v0.11.0 – v0.11.2

- Split commit title & details with centered, DPI-aware dialogs (0.11.2)
- Instant sidebar cache reuse preserving filters and scroll state (0.11.1)
- `core.fsync=committed` durability, idle pack consolidation, and redacted logs (0.11.0)

---

## v0.9.5 – v0.10.7

- Remote link, clone, fetch, pull, push, and background Word three-way merge (0.10.x)
- Content-chunked deduplication, advisor returned-draft branch merge, and standalone `Setup.exe` (0.9.x)
