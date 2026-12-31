<h1 align="center">
  <img src="docs/assets/wordgit-logo.png" width="108" height="108" alt=""><br>
  WordGit: Git your Word
</h1>

<p align="center">
  <a href="https://github.com/QTH1225/WordGit/releases"><img src="https://img.shields.io/github/v/release/QTH1225/WordGit?include_prereleases&amp;sort=semver&amp;style=flat&amp;color=blue" alt="GitHub Release"></a>
  <a href="https://github.com/QTH1225/WordGit/actions/workflows/ci.yml"><img src="https://github.com/QTH1225/WordGit/actions/workflows/ci.yml/badge.svg?branch=main" alt="CI"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-GPL--3.0--only-blue?style=flat" alt="GPL-3.0-only"></a>
  <a href="#project-structure"><img src="https://img.shields.io/badge/Core-Rust-orange?style=flat&amp;logo=rust" alt="Rust Core"></a>
  <a href="https://github.com/QTH1225/WordGit/releases"><img src="https://img.shields.io/github/downloads/QTH1225/WordGit/total?style=flat&amp;color=blue" alt="GitHub Downloads"></a>
  <a href="https://github.com/QTH1225/WordGit/stargazers"><img src="https://img.shields.io/github/stars/QTH1225/WordGit?style=flat&amp;color=red" alt="GitHub Stars"></a>
  <a href="https://github.com/QTH1225/WordGit/commits/main"><img src="https://img.shields.io/github/last-commit/QTH1225/WordGit/main?style=flat&amp;color=blue" alt="Last Commit"></a>
</p>

<p align="center">
  <a href="README.md">简体中文</a> ·
  <strong>English</strong>
</p>

<p align="center">
  <a href="https://wordgit.cn/en/"><strong>Website &amp; Online Manual</strong></a> ·
  <a href="#interface-overview">Screenshots</a> ·
  <a href="#download--requirements">Download &amp; Install</a> ·
  <a href="#quick-start">Quick Start</a> ·
  <a href="#ribbon">Ribbon</a> ·
  <a href="docs/WPS.md">WPS Guide</a> ·
  <a href="#project-structure">Project Structure</a>
</p>

WordGit brings native Git version control to `.docx` documents in Microsoft Word and WPS Writer. Commit revisions, browse history, merge reviewer feedback, and sync with collaborators over GitHub, Gitee, or self-hosted Gitea / GitLab — right inside your editor, with no command line required.

- **Version History**: Browse branches and past commits in the **Commit Graph** side pane, then preview, compare, export, or restore any version.
- **Reviewer Feedback Merge**: Generate a native tracked-changes merged draft against the version you originally sent for review, and step through comments and revisions right in the side pane. Both the returned draft and the merge commit remain traceable in the commit graph.
- **Remote Collaboration**: Link a document (or an entire project) to a remote Git repository. When both sides diverge, review changes visually in a merged draft before committing.
- **Multi-Document Project Management**: Turn a folder into a WordGit project so multiple `.docx` files across subfolders share one deduplicated local repository and one remote repository while keeping independent branches — with batch commit, fetch, and push.

> [!NOTE]
> **Microsoft Word for Mac**: Besides WPS Writer, WordGit also ships an Office.js task-pane add-in (`addins/word-officejs/`) for **Microsoft Word on macOS**. A dedicated **WordGit** ribbon tab (6 groups, 20 icon buttons) and a Word-styled single task pane with five icon-tabbed views (Versions / Project / Overview / Review / Settings) let you commit versions, browse the commit graph and diff summaries, filter and compare commits, preview / export / restore revisions, create / switch / delete / merge branches, sync remotes, browse the project tree and batch-commit documents, read comments and accept / reject tracked changes, import a reviewer's returned `.docx` (archived as-is, tracked changes and comments kept, then written back as the merged result) and merge branches. Word for Mac has no document-compare API, so when both sides changed, the merge takes one whole side (use source / keep current). See [docs/WORD-MAC.md](docs/WORD-MAC.md) for installation and limitations.

> [!CAUTION]
> You are the **sole owner** of your documents and projects.<br>Always **back up** important revisions and milestones in advance to avoid loss caused by software issues.<br>The developer is not liable for document corruption, data loss, or history damage caused by software bugs, unexpected crashes, system environment issues, or user error.

> [!IMPORTANT]
> **AI training notice.** We do not allow Anthropic to train on WordGit or on anything we produce. This covers code, docs, issues, pull requests and comments. Read the full statement in [ANTHROPIC-AI-TRAINING-REFUSAL.md](ANTHROPIC-AI-TRAINING-REFUSAL.md).

## Interface Overview

<p align="center">
  <a href="docs/assets/word-overview.png"><img src="docs/assets/word-overview.png" alt="WordGit full Microsoft Word workspace with Ribbon, Project Panel, document revisions and Commit Graph" width="100%"></a>
</p>

<table>
  <tr>
    <td width="136" align="left" valign="middle">
      <strong>Comments &amp; Revisions</strong><br>
      Filter comments and tracked changes, click to jump to the text, and accept or reject item by item.
    </td>
    <td width="240" align="center" valign="middle">
      <a href="docs/assets/review-pane.png"><img src="docs/assets/review-pane.png" alt="WordGit Comments and Revisions" width="240"></a>
    </td>
    <td width="136" align="left" valign="middle">
      <strong>Commit Graph &amp; Sync</strong><br>
      Explore branches, commit history and sync status, preview old versions, or compare with the current draft.
    </td>
    <td width="240" align="center" valign="middle">
      <a href="docs/assets/commit-graph.png"><img src="docs/assets/commit-graph.png" alt="WordGit Commit Graph and Remote Sync" width="240"></a>
    </td>
  </tr>
  <tr>
    <td width="136" align="left" valign="middle">
      <strong>Commit Version</strong><br>
      Write a title and optional details — or generate offline / AI summaries — to save a snapshot.
    </td>
    <td width="240" align="center" valign="middle">
      <a href="docs/assets/commit-dialog.png"><img src="docs/assets/commit-dialog.png" alt="WordGit Commit Dialog" width="240"></a>
    </td>
    <td width="136" align="left" valign="middle">
      <strong>New Branch</strong><br>
      Pick any starting version from the commit graph and branch off cleanly.
    </td>
    <td width="240" align="center" valign="middle">
      <a href="docs/assets/create-branch-dialog.png"><img src="docs/assets/create-branch-dialog.png" alt="WordGit New Branch Dialog" width="240"></a>
    </td>
  </tr>
  <tr>
    <td width="136" align="left" valign="middle">
      <strong>Merge Returned Draft</strong><br>
      Pick the returned file and original review base to create a tracked-changes merge draft.
    </td>
    <td width="240" align="center" valign="middle">
      <a href="docs/assets/review-merge-dialog.png"><img src="docs/assets/review-merge-dialog.png" alt="WordGit Merge Returned Draft Dialog" width="240"></a>
    </td>
    <td width="136" align="left" valign="middle">
      <strong>Link Repository</strong><br>
      Connect to GitHub, Gitee, or a self-hosted Gitea / GitLab server with HTTPS or SSH.
    </td>
    <td width="240" align="center" valign="middle">
      <a href="docs/assets/link-repository-dialog.png"><img src="docs/assets/link-repository-dialog.png" alt="WordGit Link Repository Dialog" width="240"></a>
    </td>
  </tr>
</table>

## Download & Requirements

Download from the [Online Download Center (version selector)](https://wordgit.cn/en/guide/installation) or [GitHub Releases](https://github.com/QTH1225/WordGit/releases):

| Platform | Direct Download (`v0.16.0`) | Entry Point |
| --- | --- | --- |
| Windows&nbsp;10&nbsp;/&nbsp;11&nbsp;x64 | [`WordGit-0.16.0-Setup.exe`](https://github.com/QTH1225/WordGit/releases/download/v0.16.0/WordGit-0.16.0-Setup.exe) or [`WordGit-0.16.0-windows.zip`](https://github.com/QTH1225/WordGit/releases/download/v0.16.0/WordGit-0.16.0-windows.zip) | Double-click the graphical wizard, or see [WPS-only Windows install](https://wordgit.cn/en/guide/wps-and-macos#installation-windows) |
| Linux&nbsp;x86_64 | [`WordGit-0.16.0-linux-x86_64.tar.gz`](https://github.com/QTH1225/WordGit/releases/download/v0.16.0/WordGit-0.16.0-linux-x86_64.tar.gz) | Extract and run `./install.sh` — see [Linux WPS guide](https://wordgit.cn/en/guide/wps-and-macos#installation-linux) |
| macOS<br>Apple&nbsp;Silicon&nbsp;/&nbsp;Intel | [`WordGit-0.16.0-macos-universal.tar.gz`](https://github.com/QTH1225/WordGit/releases/download/v0.16.0/WordGit-0.16.0-macos-universal.tar.gz) | Extract and double-click `Install.command` (or `./install.sh`) — see [macOS guide](https://wordgit.cn/en/guide/wps-and-macos#install-macos) |

**LibreOffice Writer on Linux (experimental)** supports commits, history, text comparison, branches and restore for local DOCX and ODT files. See the [Writer extension guide](docs/WRITER.en.md).

### Windows Requirements

| Component | Requirement |
| --- | --- |
| OS | Windows 10 / 11 x64 |
| Editor | The graphical installer requires desktop Microsoft Word (64-bit or 32-bit) and also deploys the WPS Writer add-in if WPS is installed. For WPS-only PCs without Word, use the ZIP archive. |
| Git | **No manual install needed.** Reuses Git 2.46+ if present; otherwise downloads and SHA-256-verifies a slim MinGit (~50 MB, isolated to WordGit). Offline PCs can import a downloaded `MinGit-*-64-bit.zip` directly in the wizard. |
| Runtime | [.NET Framework 4.8+](https://dotnet.microsoft.com/download/dotnet-framework/net48) (built into Windows 10 1903+ and Windows 11) |

Version history, branching, returned-draft merging, and remote sync are powered by the bundled statically linked Rust core (`wordgit.exe`). No administrator rights, VC++ runtime, or Rust toolchain are required.

1. Download the installer above.
2. Save your work and close Microsoft Word and WPS Writer completely.
3. Run `WordGit-0.16.0-Setup.exe` (you can switch between **English** and **简体中文** in the top-right corner), optionally pick a **Data Folder**, and click **Install / Update**.
4. Review the [Add-in Disclaimer](docs/INSTALL-DISCLAIMER.en.md), tick **I agree**, and click **Continue Installation**.
5. Reopen Word — the **WordGit** tab appears at the top.

With `WordGit-0.16.0-windows.zip`, extract it fully to a local folder and run `WordGit.Setup.exe` (or `Install.cmd` / `Check.cmd` / `Uninstall.cmd`).

Installation is per-user (`HKCU` and `%LOCALAPPDATA%\WordGit`). Upgrading preserves all commits, branches, and review drafts; uninstalling removes only the add-in binaries and registry entries while keeping your documents and history intact.

## Quick Start

1. Save your document as a local `.docx` (for OneDrive / SharePoint files opened by URL, open the locally synced copy; for branch switching, restore, or merge, prefer a local folder outside cloud-sync directories).
2. Click **WordGit → Commit**, enter a commit title (or click **Auto Summary**), and press `Ctrl + Enter` (`⌘ + Enter` on macOS).
3. Click **Commit Graph** to open the right task pane, then select any commit to **Preview** or **Compare with Current**.
4. Keep editing and commit whenever you reach a milestone.

## Ribbon

The **WordGit** tab is organized into **6 groups and 19 buttons** (shared across Word and WPS):

| Group | Purpose |
| --- | --- |
| **Commit & Review** | **Commit** the current draft, open the **Commit Graph** pane, run **Returned Draft** merge for advisor/reviewer copies, or **Compare** versions (`Ctrl` / `⌘` + click to pick two). |
| **Branches** | Create a **New Branch** from any commit; compact buttons to **Switch Branch**, **Merge Branch**, or **Delete Branch** (already merged). |
| **Past Versions** | **Preview** a version read-only, **Save Old Version** as a new `.docx`, or **Restore** a past version safely as a new commit. |
| **Project** | Toggle the left **Project Panel** file tree and open **Project Overview** to manage multi-document projects, commit several files at once, and sync in batch. |
| **Collaboration** | **Pull** remote updates (with tracked-changes merge on divergence) and **Push** committed versions; compact actions for **Fetch**, **Link Repository**, and **Clone Repository**. |
| **WordGit** | Open **Settings** (5-page Settings Center): live language & light/dark theme switching, independent startup side pane options, commit author & reminders, AI commit summary & connection test, disk usage / cache cleanup / data folder migration, updates / Git repair / redacted diagnostics export, and About / Reset to Defaults. |

See the full [Ribbon Reference](https://wordgit.cn/en/reference/ribbon) and [Online Documentation](https://wordgit.cn/en/) for detailed walkthroughs.

## Project Structure

```text
WordGit/
├─ crates/
│  ├─ wordgit-core/     Version history core: chunked snapshots, branches, merge, remote sync & crash recovery
│  └─ wordgit/          Local HTTP service wordgit.exe (127.0.0.1 only), installer & CLI
├─ addins/
│  ├─ word/             Microsoft Word .NET COM add-in, task panes, native compare & merge
│  ├─ wps/              WPS Writer JS add-in (Windows / Linux / macOS)
│  ├─ libreoffice/      LibreOffice Writer extension (Linux, experimental)
│  └─ installer/        Standalone Windows installer & smoke tests
├─ shared/              Single source of truth for Ribbon (`ribbon.json`) & i18n strings (`i18n/zh-CN`, `en`)
├─ tests/               Kernel, UI layout, task-pane first-frame & installer tests
├─ docs/                Assets, usage, WPS, macOS, development & release documentation
├─ website/             Official website & bilingual documentation (VitePress)
├─ docker/              Linux dev container & WPS end-to-end test harness
├─ scripts/             Build, packaging, installation, UI generation & toolchain pins (`toolchains/`)
├─ .github/             CI, CodeQL, Pages deployment, CONTRIBUTING.md & issue/PR templates
├─ Cargo.toml, Cargo.lock, rust-toolchain.toml
├─ README.md, README.en.md, CHANGELOG.md
└─ LICENSE
```

## Data Locations & Backup

| Path | Contents |
| --- | --- |
| `%LOCALAPPDATA%\WordGit\app` | Word add-in DLL, Rust core `wordgit.exe`, windowless launcher, WPS add-in & setup tool |
| `%LOCALAPPDATA%\WordGit\service.json` | Active local service port & random auth token |
| `%LOCALAPPDATA%\WordGit\settings.json` | Shared Word & WPS settings (AI API keys encrypted via Windows DPAPI for the current user) |
| `<Data Folder>\repositories` | Git history repositories (default `<Data Folder>` is `%LOCALAPPDATA%\WordGit`) |
| `%LOCALAPPDATA%\WordGit\sessions` | Temporary preview, comparison, and merge drafts (stale files cleaned automatically) |
| `%LOCALAPPDATA%\WordGit\logs` | Redacted error logs (`wordgit.log`, rotated over 1 MB) |

Inspect disk usage, clear temporary cache, or move `<Data Folder>\repositories` safely under **WordGit → Settings → Storage & Maintenance**. To back up, close Word/WPS and copy your `.docx` documents together with `repositories` (and `sessions` if a merge review is in progress).

If a document appears to have been replaced at the same path, open **Settings → Storage & Maintenance → History manager**. Review the commits, then keep the history or archive it and start fresh. Renaming a DOCX in a WordGit tab keeps its history. Use the manager to reconnect a standalone document moved outside WordGit.

## Building from Source

Requires the [Rust toolchain](https://rustup.rs/) and Windows .NET Framework 4.8 (`csc.exe`):

```powershell
# 1. Build the Word add-in and Rust core (outputs bin\WordGit.dll and bin\wordgit.exe)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1 -Test -UiTest -PaneTest

# 2. Close Word/WPS and register for the current user
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\install.ps1

# 3. Build and verify Windows release packages (Setup.exe & ZIP)
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\package.ps1 -Test
```

## Contributing & Feedback

- **Bug reports**: Please include your WordGit version, OS, Word/WPS version, steps to reproduce, and the redacted `.zip` exported via **Settings → Updates & Diagnostics → Export Diagnostics** (contains no document content, tokens, or API keys). [Open an Issue](https://github.com/QTH1225/WordGit/issues/new/choose)
- **Pull requests**: Contributions to features, fixes, translations, and docs are welcome. See [CONTRIBUTING.md](.github/CONTRIBUTING.md) and [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md).

## License

Copyright (C) 2026 QTH1225.

Licensed under the GNU General Public License v3.0 (SPDX: `GPL-3.0-only`). See [LICENSE](LICENSE) for details.

## Support & Sponsorship

WordGit is free and open-source. If it saves you time while writing, tracing history, or merging feedback, feel free to leave a Star or scan the WeChat reward QR code below to support the author!

<p align="center">
  <img src="docs/assets/sponsor-qr.jpg" alt="WeChat reward QR code" width="360">
</p>


## Star History

If you find WordGit helpful, consider giving it a Star!

<a href="https://www.star-history.com/?repos=QTH1225%2FWordGit&amp;type=date">
  <picture>
    <source media="(prefers-color-scheme: dark)" srcset="https://api.star-history.com/chart?repos=QTH1225%2FWordGit&amp;type=date&amp;theme=dark">
    <source media="(prefers-color-scheme: light)" srcset="https://api.star-history.com/chart?repos=QTH1225%2FWordGit&amp;type=date">
    <img src="https://api.star-history.com/chart?repos=QTH1225%2FWordGit&amp;type=date" alt="WordGit GitHub Star History">
  </picture>
</a>
