---
pageClass: wg-ribbon-page
---

# Ribbon Reference: All 19 Buttons

WordGit registers its own **WordGit** tab at the top of Microsoft Word and WPS Writer. Following the modern Office layout that separates frequent from occasional actions, the tab is organized into **6 groups with 19 dedicated vector-icon buttons**. The interface is available in English and Simplified Chinese and follows the system language by default; this page uses the English labels, with the Chinese label in parentheses. Click any button in the interactive tour below to see what it does and when to use it:

<RibbonShowcase />

---

## 1. Commit & Review (提交与审阅)

| Button | Size | What it does |
| --- | --- | --- |
| **Commit** (提交版本) | Large | Saves the current document and creates a local Git commit. The dialog supports offline and AI-generated summaries; shortcut `Ctrl + Enter` (`⌘ + Enter` on macOS) |
| **Commit Graph** (提交图) | Large | Opens or focuses the **Commit Graph** pane on the right of the editor, where you can browse history, branches, search/milestone filters, comments and tracked changes |
| **Returned Draft** (返稿合并) | Large | Select the `.docx` returned by your advisor or co-author together with the version you originally sent for review, and generate a native merged draft with tracked changes; the original returned draft can optionally be kept as a separate branch |
| **Compare** (对比版本) | Large | Compare one selected version with the current draft, or hold `Ctrl` (`⌘` on macOS) to pick any two versions and generate a comparison document |

## 2. Branches (分支)

| Button | Size | What it does |
| --- | --- | --- |
| **New Branch** (新建分支) | Large | Pick a starting version from the commit graph and create a new branch from it |
| **Switch Branch** (切换分支) | Compact | Switches to another local branch and atomically replaces the current document (asks first if there are uncommitted changes) |
| **Merge Branch** (合并分支) | Compact | Merges a selected source branch into the current branch and automatically generates a native review draft with tracked changes; click **Finish Merge** once you have reviewed it |
| **Delete Branch** (删除分支) | Compact | Cleans up other local branches that have already been merged into the current branch (the current branch and unmerged branches cannot be deleted) |

## 3. Past Versions (历史旧版)

| Button | Size | What it does |
| --- | --- | --- |
| **Preview** (预览版本) | Compact | Pick any past commit and open it in read-only mode, without modifying the working document |
| **Save Old Version** (另存旧版) | Compact | Fully verifies a selected past version and exports it as a new `.docx` file, leaving the working document untouched |
| **Restore** (恢复旧版) | Compact | Commits the current draft first, then safely restores the past version as the working document and automatically creates a new commit |

## 4. Project (项目管理)

| Button | Size | What it does |
| --- | --- | --- |
| **Project Panel** (项目侧栏) | Large | Opens the **Project** file-tree pane on the left for browsing the project folder, status badges and open documents |
| **Project Overview** (项目概览) | Large | Turns the current folder into a WordGit multi-document project, or shows the status of every document in the project in one place, with **Commit Several…** and one-click Fetch / Push for all |

## 5. Collaboration (远程协作)

| Button | Size | What it does |
| --- | --- | --- |
| **Pull** (拉取) | Large | Downloads and updates the current draft; if both the local and remote sides have independent new commits, a merged draft with tracked changes is generated for you to confirm |
| **Push** (推送) | Large | Pushes the committed versions of the current branch to the remote repository (never force-pushes; if the remote has new commits, pull first and then push) |
| **Fetch** (获取) | Compact | Only downloads the latest remote commits and branch information, without changing the document body |
| **Link Repository** (关联仓库) | Compact | Links the current document (or its whole project) to a GitHub, Gitee or self-hosted Git repository and performs the first fetch of its history |
| **Clone Repository** (克隆仓库) | Compact | Restores a remote WordGit repository into a local folder (a project restores its full folder structure; a single document restores as a single `.docx`) |

## 6. WordGit

| Button | Size | What it does |
| --- | --- | --- |
| **Settings** (设置) | Large | Unified 5-page Settings Center shared by Word and WPS (merging the former **About WordGit** and **Data Folder** buttons): **General & Appearance**, **AI Summary**, **Storage & Maintenance**, **Updates & Diagnostics**, and **About WordGit** |

<ThemedShot file="settings-dialog.png" alt="WordGit Unified Settings Center (light and dark themes)" />

::: tip The five pages of the Settings Center
- **General & Appearance**:
  - **Interface language**: choose **Follow system**, **简体中文** or **English**. In Word, the ribbon, side panes and dialogs switch **immediately** upon saving; in WPS, side panes and dialogs switch immediately and the top ribbon follows after restarting WPS;
  - **Appearance**: choose **Follow Office / System**, **Light**, or **Dark**, with live preview across dialogs and side panes;
  - **Startup side panes**: independently toggle **Open Project Panel automatically when starting Word / WPS** and **Open Commit Graph automatically when starting Word / WPS** so your preferred side panes open automatically as soon as the editor starts with a document;
  - **Commit author & reminder**: set your commit name and optional email (blank falls back to the editor user name), and configure the uncommitted-work reminder interval (5–1440 minutes, default 60).
- **AI Summary**: service preset, base URL, model, encrypted API key, output style, **Summary language**, **Extra prompt**, plus one-click **Test Connection** and **Clear Settings**. Clicking **AI Settings…** in Word's commit dialog opens this page directly.
- **Storage & Maintenance**: inspect, open in Explorer, or move the data folder (copied and verified before switching); view disk usage across repositories, review sessions and logs, and **Clear Cache** safely without touching version history or active merge drafts.
- **Updates & Diagnostics**: toggle **Check for updates automatically at startup** and **Notify me about beta releases**, run a manual **Check for Updates**, inspect kernel & Git status with **Install / Repair Git**, **Export Diagnostics** (redacted `.zip`), **Copy Diagnostics**, or **Open Log Folder**.
- **About WordGit**: version info, online documentation, repository, releases, issue tracker and GPL-3.0 license links, plus **Reset to Defaults** (never deletes documents or version history).
:::

---

## 7. Left and Right Panes and the Commit Graph Context Menu

Besides the ribbon at the top, the task panes on both sides also provide quick, context-aware entry points to frequent actions:

### Right: the "Commit Graph" pane
- **Comments & Changes (top)**: filter by **All / Comment / Change** → click any item to jump to its page and paragraph in the document → select a tracked change and click **Accept** or **Reject**, and the next unhandled change is located automatically;
- **Uncommitted-work reminder**: when the current draft has uncommitted changes and the last commit is older than the configured interval, a gentle warning line appears in the document status (under the document name in Word, under the working-state line in WPS), such as "2 h 5 min since the last commit · consider committing". Change or turn it off in **Settings → General & Appearance**;
- **Quick action bar (middle)**: **Commit** (which turns into **Finish Merge** once a merged draft has been reviewed), **Compare with Latest**, **Merge Returned Draft**, plus **Fetch / Pull / Push** when a remote repository is linked;
- **Commit graph interactions**:
  - **Search & milestone filters**: filter commits live by title, author or milestone tag, and switch between **All / Milestones only / Merges only**;
  - **Double-click any past commit**: opens it directly as a read-only preview;
  - **Hold `Ctrl` (`⌘` on macOS) and click two commits**: the bottom button changes to **Compare Selected**;
  - **Right-click any past commit**: the context menu offers **Preview This Version**, **View Change Summary** (with one-click **Copy Summary**), **Save as Old Version…**, **Restore This Version…**, **New Branch from Here…**, and **Set Milestone Tag…**.

### Left: the "Project" pane
- **Folder tree**: click a subfolder to expand / collapse it, double-click a subfolder to enter that level, and double-click **.. (parent folder)** to go back up. Each `.docx` shows live status badges on its right, such as `●` (uncommitted changes), `↑n` (ahead of remote), `↓n` (behind remote) and **Uncommitted**;
- **Documents and recently closed**: quickly switch between several open documents within a single window; the bottom keeps a **Recently closed** list, and the right-click menu lets you remove single entries or clear the list.

---

## 8. Keyboard and Mouse Shortcuts

| Where | Windows / Linux | macOS (WPS) | What it does |
| --- | --- | --- | --- |
| Commit dialog | `Ctrl + Enter` | `⌘ + Enter` | Saves the current document and confirms the commit immediately |
| Commit graph / history picker | `Ctrl + left-click` | `⌘ + left-click` | Selects two past versions at once for a side-by-side comparison or merge |
| Commit graph list | `Double left-click` | `Double left-click` | Opens a read-only preview of the double-clicked past commit |
| After accepting / rejecting a tracked change | `Ctrl + Z` | `⌘ + Z` | Uses the editor's native undo to revert the last tracked-change action |
