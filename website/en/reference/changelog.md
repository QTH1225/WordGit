# Changelog

This page summarizes the release highlights of WordGit. To download any stable or Beta preview installer, go to [Download & Install](/en/guide/installation) and select the version from the drop-down.

## v0.15.1

- Hardened cross-version upgrades & service connectivity: the Windows installer, `wordgit install`, and `wordgit serve` now automatically detect and replace stale or older background core processes (fixing `404` errors when opening Settings after an upgrade) and show clear guidance on version mismatches
- Live WPS Ribbon language switching & 3-row flush-left layout: all 19 WPS Ribbon buttons and open task panes now switch between English and Chinese immediately upon saving Settings without restarting WPS, fixing wrapped English button spacing and Linux WPS small-button alignment
- Cross-platform sidebar, dialog & high-DPI (125% / 150%) layout polish: redesigned the Commit Graph action bar into a spacious two-row layout (full-width **Commit** button + two-column secondary actions with narrow-pane single-column stacking) and two-line remote status; fixed English filter drop-down, Settings nav rail (`Updates & Diagnostics`), Word Project Overview, 150% DPI path box, and WPS Clone Repository label clipping across unified Windows / macOS / Linux font stacks
- Added a **Recently closed documents to show** (`0–50`, `0` to hide) setting under **Settings → General & Theme** for the Project Panel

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
