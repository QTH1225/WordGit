# 5-Minute Quick Start

Once WordGit is installed, it takes just 4 steps to give your `.docx` document a complete local version history.

## Step 1: Prepare a local `.docx` document

Open a `.docx` document that is saved on your local disk (for example `D:\Manuscripts\paper.docx`).

::: warning About cloud documents and sync folders
- If the document was opened directly from OneDrive / SharePoint as a web address, first save a local copy or open the copy synced to your disk.
- If you plan to use operations that replace the file in place, such as **switching branches, restoring in place, pulling or finishing a merge**, keep the document in a local folder **outside real-time cloud-sync folders such as OneDrive** to avoid file-lock conflicts.
:::

## Step 2: Make your first commit

1. Switch to the **WordGit** tab at the top and click **Commit**.
2. Optionally click **Auto Summary** in the top-right corner of the dialog:
   - On the first commit, the title is filled in automatically as **"Initial version"**, and the details summarize the existing chapters and key content of the document;
   - You can also write the title and notes yourself, however you prefer.
3. Click **Commit** or just press `Ctrl + Enter` (`⌘ + Enter` on macOS).

WordGit first saves the current document, then the Rust core engine works out the new data chunks in the background and writes them to the Git repository, so your writing is barely interrupted.

::: tip Take a quick look at Settings
**Settings** at the right end of the ribbon lets you switch the interface language (Follow system / 简体中文 / English), set the commit author (name and optional email; the editor's user name is used by default), adjust the uncommitted-work reminder and connect an AI model. Word and WPS share these settings.
:::

<ThemedShot file="commit-dialog.png" alt="The Commit dialog" />

## Step 3: Open the Commit Graph to view history

1. Click **Commit Graph** on the ribbon to open the **Commit Graph** pane on the right.
2. The upper part lists all **comments and tracked changes** in the current document by position; the lower part shows **the current branch, the modification status and the commit graph** (drag the divider in the middle to adjust the split).
3. After selecting any past version, you can:
   - **View Change Summary**: preview the details of what changed in that commit;
   - **Preview**: open that past version as a read-only preview;
   - **Compare with Draft**: run Word's built-in comparison to highlight every difference between that version and your current draft.

<ThemedShot file="commit-graph.png" alt="Commit graph and remote collaboration" />

## Step 4: Keep writing and commit at milestones

Whenever you finish a meaningful change (for example, completing a chapter, updating experiment figures, or before sending the draft to your advisor), click **Commit** again to record a new milestone.

### Understanding the "working draft status" in the pane

While you write, the pane on the right tells you in real time how the current document relates to the latest commit:

| Status text | What it means |
| --- | --- |
| **No commits yet** | The document has no version history yet; click "Commit" to create the initial baseline |
| **Unsaved changes** | You've typed new content in the editor but haven't pressed `Ctrl + S` yet (clicking "Commit" saves it for you first) |
| **Uncommitted changes** | The document is saved to disk and differs from the latest commit; you can commit a new version at any time |
| **Matches the latest commit** | The document on disk is identical to the latest commit on the current branch; all your changes are safely recorded |
| **Merge draft** | You have a review draft open that was produced by a branch merge, a returned-draft merge or a collaborative pull; once you've processed the tracked changes, click "Finish Merge" to write it back to the working document |

When there are uncommitted changes and the last commit is older than the configured interval (60 minutes by default), an **uncommitted-work reminder** appears below the status, for example "2 h 5 min since the last commit · consider committing". You can change or turn it off in **Settings → General & Appearance**.

Where to go next:

- Want the least-hassle way to organize a thesis, a journal revision or a team grant proposal? Read [Best Practices for Real-World Scenarios](/en/guide/best-practices)
- Want AI to summarize which sections and tables changed in each commit? Read [Auto Summaries & AI Commit Assistant](/en/guide/ai-commit-assistant)
- Sending your draft to an advisor for review and need to merge their feedback later? Read [Merging Advisor Feedback & Review Rounds](/en/guide/return-merge)
- Have several documents in one folder, such as a proposal, the main text and appendix tables? Read [Project Panel & Multi-Document Projects](/en/guide/workspace-and-projects)
- Need to co-write with labmates over GitHub / Gitee? Read [Remote Collaboration & Self-Hosted Git](/en/guide/collaboration)
