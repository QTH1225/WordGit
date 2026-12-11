# Project Panel & Multi-Document Projects

A thesis or dissertation, a research project, or a full grant proposal usually consists of many `.docx` files spread across several folders (proposal report, individual chapters, appendix tables, defense notes, and so on). **Multi-document projects** and the **Project** pane on the left let you manage the whole folder in one place.

## The "Project" pane on the left

Click the **Project Panel** button in the **Project** group on the ribbon to open the file and project browser on the left side of Word:

- **Browse the project folder**: view every `.docx` document in the current project folder and its subfolders as a tree, with live Git version status for each document and its ahead/behind count relative to the remote repository;
- **Quick interactions**: click to expand/collapse a folder; double-click to open a document in Word or switch to it;
- **Document tabs & Recently closed (OfficeTab-style)**: the list below brings every open document into one place (including regular `.docx` files, unsaved blank documents, `Compare` / `Preview` / `Merge` session drafts, `.doc` `Compat` mode, `Read-only` files, and Word `Protected` View windows) with a `*` unsaved indicator and status pills; click **New** (or double-click blank space) to create a document, **drag tabs up or down to reorder**, **middle-click to close**, **lock tabs** against accidental batch closing, or right-click to save, Save As, **rename in place**, close others/all, reveal in folder, or copy paths. **Recently closed** automatically excludes temporary session files and missing paths, hides itself when empty, and can be set from `0–50` (`0` to hide) under **Settings → General & Appearance**;
- **Jump to Project Overview**: at the top of the pane you can see at a glance whether the current project is linked to a remote repository and whether collaborators have added documents you haven't pulled yet, and open **Project Overview** in one click.

## Make a folder a WordGit project

Once you set the root folder that holds your documents as a **project**, every `.docx` inside it (including all subfolders) still keeps its own commit history, branches, and current branch, but they share:

- **One deduplicated history repository**: identical images, covers, and style data across documents are stored only once;
- **One remote repository**: the whole set only needs to be linked to a single GitHub / Gitee / self-hosted repository, and you can fetch or push all documents at once.

### Setup steps

1. Open any `.docx` inside the project folder and click **Project Overview** on the ribbon.
2. Confirm the root folder to turn into a project (by default, the folder containing the current document) and click **Make Project**.

When it's done, a lightweight marker file named `.wordgit` is created in the root folder (**do not delete it manually**):

- Documents in the folder that **already had single-document history** are merged into the project repository automatically, keeping all their existing commit IDs, branches, and returned-draft records; the old single-document repositories are moved to `repositories/retired/` in the data folder as a backup;
- Any **`.docx` you add to the project folder later** joins the project automatically the first time you click **Commit**;
- Remote repositories previously linked to individual documents are not carried over into the project; link one remote repository for the project as a whole.

::: warning Project folder boundary rules
- A project cannot be nested inside another project folder;
- An entire drive root (such as `D:\`) or your user home folder cannot be made a project;
- Folder and file names cannot end with a space or a period `.`, and cannot contain characters that are illegal on Windows.
:::

## Everyday collaboration within a project {#project-collaboration}

The **Project Overview** window shows, at a glance, each document's current branch, uncommitted status, ahead/behind count relative to the remote, and documents added by collaborators. It supports these batch actions:

| Action | What it does |
| --- | --- |
| **Commit Several…** | Tick documents with uncommitted changes, with no commit yet, or not yet in the project, and commit them in one go with one shared commit message; each document is committed to its own current branch |
| **Fetch All** | Downloads remote updates for the whole project in one go without changing any local document |
| **Push All** | Pushes every document that has new commits in one go; if the remote already has a newer version of a document, that document is skipped and you're prompted to pull in it first |
| **Get New Documents** | Restores documents added by collaborators into the project folder at their original relative paths (never overwrites an existing file at the target path) |
| **Open Selected** | Opens the selected documents in the list directly in the editor |

With **Commit Several…**, documents open in the editor with unsaved changes are saved first. Each document goes through the same checks as a normal commit, so a failure in one (for example an unfinished merge draft) doesn't stop the others; a summary of the results is shown at the end.

In the remote repository, each document's branches are automatically named **`<document-name>-<4-char-id>/<branch-name>`** (for example, `proposal-3fa2/main`), so they never collide. Everyday **commits, branches, returned-draft merges, comparisons, restores, and pulls** apply only to the document you're currently editing and never accidentally affect other documents in the project.

## Move, rename & copy rules {#move-rename-copy-rules}

- **Moving or renaming within a project**: every document has a stable identity within the project. If you move or rename a document inside the project folder and reopen it, WordGit automatically reattaches its full history as long as the content matches the last commit, and later commits record the new path.
- **Moving the whole project folder**: just move or rename the project root folder as a whole and keep working as usual.
- **Copying a project to start a new one**: a copied folder cannot share the same history repository with the original. To turn the copy into an independent new project, delete the `.wordgit` file in the copy first, then run **Make Project** again.
