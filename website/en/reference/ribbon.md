# Ribbon Reference: All 20 Buttons

WordGit registers its own **WordGit** tab at the top of Microsoft Word and WPS Writer. Following the modern Office layout that separates frequent from occasional actions, the tab is organized into **6 groups with 20 dedicated vector-icon buttons**. The interface is available in English and Simplified Chinese and follows the system language by default; this page uses the English labels, with the Chinese label in parentheses. Click any button in the interactive tour below to see what it does and when to use it:

<RibbonShowcase />

---

## 1. Commit & Review (提交与审阅)

| Button | Size | What it does |
| --- | --- | --- |
| **Commit** (提交版本) | Large | Saves the current document and creates a local Git commit. The dialog supports offline and AI-generated summaries; shortcut `Ctrl + Enter` (`⌘ + Enter` on macOS) |
| **Commit Graph** (提交图) | Large | Opens or focuses the **Commits & Review** pane on the right of the editor, where you can browse history, branches, comments and tracked changes |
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

## 6. Settings & About (设置与关于)

| Button | Size | What it does |
| --- | --- | --- |
| **WordGit 0.14.0** (About) | Large | Opens the "About WordGit" window: version number, license and project links, **Check for Updates**, **Copy Diagnostics** or **Export Diagnostics**, **Open Log Folder**, and **Install / Repair Git** |
| **Settings** (设置) | Large | One settings window shared by Word and WPS: **General & Author** (interface language, commit author, uncommitted-work reminder), **AI Summary**, **Storage** (view or move the data folder) and **Updates & Diagnostics** (beta update notifications, Export Diagnostics). It replaces the former **Data Folder** (数据目录) button |

::: tip The four pages of the Settings window
- **General & Author**: the interface language can be **Follow system**, **简体中文** or **English** and takes full effect after restarting the editor; the commit author's name and optional email are written into every later commit (if the name is empty, the editor's user name is used); the uncommitted-work reminder can be turned on or off and its interval set in minutes (5–1440, default 60).
- **AI Summary**: service preset, base URL, model, API key and style, plus **Clear Settings**. The **AI Settings…** button in Word's commit dialog opens this page.
- **Storage**: shows the current data folder; type or choose a new folder and click **Move History**. WordGit switches only after the whole history has been copied and verified.
- **Updates & Diagnostics**: turn **Notify me about beta releases** on or off; **Export Diagnostics** creates a redacted `.zip` for issue reports.

Existing AI settings and the beta option are migrated into the new settings automatically after upgrading.
:::

---

## 7. Left and Right Panes and the Commit Graph Context Menu

Besides the ribbon at the top, the task panes on both sides also provide quick, context-aware entry points to frequent actions:

### Right: the "Commits & Review" pane
- **Comments & Changes (top)**: filter by **All / Comment / Change** → click any item to jump to its page and paragraph in the document → select a tracked change and click **Accept** or **Reject**, and the next unhandled change is located automatically;
- **Uncommitted-work reminder**: when the current draft has uncommitted changes and the last commit is older than the configured interval, a gentle warning line appears in the document status (under the document name in Word, under the working-state line in WPS), such as "2 h 5 min since the last commit · consider committing". Change or turn it off in **Settings → General & Author**;
- **Quick action bar (middle)**: **Commit** (which turns into **Finish Merge** once a merged draft has been reviewed), **Compare with Latest**, **Merge Returned Draft**, plus **Fetch / Pull / Push** when a remote repository is linked;
- **Commit graph interactions**:
  - **Double-click any past commit**: opens it directly as a read-only preview;
  - **Hold `Ctrl` (`⌘` on macOS) and click two commits**: the bottom button changes to **Compare Selected**;
  - **Right-click any past commit**: the context menu offers **Preview This Version**, **View Change Summary** (with one-click **Copy Summary**), **Save as Old Version…**, **Restore This Version…** and **New Branch from Here…**.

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
