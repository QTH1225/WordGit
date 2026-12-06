# Commits & History

Everyday work in WordGit centers on the **Commit** button and the **Commit Graph** pane on the right.

## Commit a new version

Click **Commit** on the ribbon (or the button of the same name in the right-hand pane) and fill in the dialog:

- **Commit title** (required): one sentence summarizing the main purpose of this change;
- **Details (optional)**: specific edits, data sources, or to-dos;
- **Auto Summary / AI Settings…**: extracts the semantic changes between the current document and the previous version in one click and fills in the title and key points for you (see [Auto Summaries & AI Commit Assistant](/en/guide/ai-commit-assistant)).

Press `Ctrl + Enter` (`⌘ + Enter` on macOS) or click **Commit**. The editor saves the document first, then the background core engine creates the commit.

By default the commit author is the editor's user name. To sign commits consistently (for example with your real name and email when collaborating), fill in **Settings → General & Appearance → Commit author**; every later commit uses it. When several documents in a project need committing, use **Commit Several…** in **Project Overview** to do it in one go (see [Everyday collaboration within a project](/en/guide/workspace-and-projects#project-collaboration)).

::: tip Safe with multiple documents at once
Background tasks such as commit, import, and push are isolated per document: while one document is being written to history, you can keep editing or committing other documents. If you close Word before a background operation finishes, WordGit waits briefly until the write has completed safely before exiting.
:::

## Right-hand pane: comments, tracked changes & commit graph {#review-pane}

Click **Commit Graph** on the ribbon to show or hide the right-hand pane.

<ThemedShot file="review-pane.png" alt="Comments and tracked changes pane" />

### Top section: comment and tracked-change navigation

- Lists every comment and tracked change in the current document in the order they appear in the text, showing **type, author, and page number**;
- Filter quickly by **All / Comment / Change**, hover to see the full text, and click an item to jump straight to its location in the document;
- Select a tracked change and click **Accept** or **Reject**: the add-in invokes Word's native review action and jumps to the next unhandled change. When it reaches the end it wraps back to any earlier items still pending, and tells you once everything is done;
- Every accept/reject can be undone with Word's native `Ctrl + Z`.

::: info Performance on long documents
When the pane opens, it draws its fixed layout immediately and loads history and change status asynchronously in the background, so typing in the document is never blocked. The comment and revision list runs a lightweight change check roughly every 5 seconds and only refreshes page numbers when items are added or removed, so long documents don't stutter periodically while you edit. You can also click **Refresh** at any time to reload manually.
:::

### Bottom section: branch filter & commit graph

- Shows the current branch, whether there are uncommitted changes, the ahead/behind count relative to the remote repository, and the full commit graph;
- **Uncommitted-work reminder**: when the current draft has uncommitted changes and the last commit is older than the configured interval (60 minutes by default), an extra gentle warning line appears in the status, such as "2 h 5 min since the last commit · consider committing". It is only a reminder and never commits for you; change the interval or turn it off in **Settings → General & Appearance**;
- Lets you filter commits by branch; when you reopen the pane for the same document, your previous filter and selection are kept;
- Select any past commit to view its commit message and change summary, or to preview, compare, save as, or restore it.

## Compare any two versions {#compare}

WordGit reuses the native comparison engine of Word / WPS, preserving formatting, comments, and tracked-change context:

- **Compare with Latest**: compares the document you are editing with the latest commit on the current branch. Even if the current draft has **unsaved edits**, the add-in compares the final content of a temporary copy, so the existing tracked changes and comments in the working document are never disturbed.
- **Compare with Draft**: select any past commit in the commit graph and click **Compare with Draft** to see every addition and deletion since that version.
- **Compare two past versions**: click **Compare** on the ribbon, or hold `Ctrl` (`⌘` on macOS) and select two past commits in the commit graph (the button changes to **Compare Selected**) to generate a document showing the differences between them.

## Retrieve an old version: preview, save as & restore {#retrieve}

When you need to look back at or roll back to a past version, WordGit offers three methods with different levels of safety:

| Action | Modifies the working document? | Description |
| --- | --- | --- |
| **Preview** | No | Generates a read-only temporary copy in the `sessions` folder and opens it; good for a quick look or for copying passages |
| **Save Old Version** | No | Fully verifies the selected past version and exports it to a new `.docx` path you choose; a failure never leaves a corrupted file behind |
| **Restore** | Yes | Commits the current draft first, writes the old version back to the original file via a two-phase atomic replacement, and **automatically records a new commit** (the full history is still kept, so you can switch back at any time) |

::: warning Notes
- **In-place restore** requires the working document to be in a local folder that is not synced; for documents in synced folders such as OneDrive, use **Preview** or **Save Old Version** instead.
- Documents produced by preview and compare live in the `sessions` folder, have no version history of their own, and cannot be committed directly; to keep one long-term, save it as a new file first.
- A progress window is shown while Restore runs. Don't edit the current draft in the meantime; the document reopens automatically when it finishes.
:::
