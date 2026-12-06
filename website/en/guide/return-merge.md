# Merging Advisor Feedback & Review Rounds

**Merge Returned Draft** is a core WordGit workflow built specifically for thesis writing and collaborative review. Say you send version A to your advisor or a co-author for review, then keep editing locally until you reach version B. The returned draft T you get back has now diverged from your local version B. WordGit uses **the version sent for review, A**, as the common base and merges both sides' changes cleanly into a single native document with tracked changes.

```text
Version sent for review A ─── your local edits B ─── merge confirmed M
          └──────────── advisor's original returned draft T ────────┘
```

## Standard workflow

1. **Commit your latest local progress first**: before merging a returned draft, it's best to run **Commit** on the current draft (if you forget, you can fill in a message and commit right there in a later step).
2. **Open the Merge Returned Draft dialog**: click **Returned Draft** on the ribbon, or **Merge Returned Draft** in the right-hand pane.
3. **Choose the returned draft and the version sent for review**:
   - Select the returned `.docx` file the reviewer sent back;
   - In the **Version sent for review** list, select the version you originally sent;
   - Check **Merge into branch** (the current branch by default);
   - Fill in the **Returned by** field (for example, `Prof. Zhang round 1`) so you can recognize it at a glance in the commit graph later.

<ThemedShot file="review-merge-dialog.png" alt="Merge Returned Draft dialog" />

4. **Decide whether to keep the original returned draft as a branch**:
   - Check **Show the original returned draft in the branch list** (recommended): the reviewer's original returned draft is archived byte-for-byte on a separate branch, so all of its original comments and tracked changes remain available as a read-only preview at any time; the final merge commit links both the current branch and the returned-draft branch.
   - Uncheck it: the final merge result is recorded as an ordinary commit on the current branch.
   - If you don't want to merge yet, click **Save as Branch Only** to archive the original returned draft in the history repository for now.
5. **Generate and review the merged draft with tracked changes**:
   - Click **Create Merged Draft**. WordGit generates a merged draft with tracked changes and full context in the background (saved in the `sessions` folder);
   - Go through the items in order in the right-hand **Commits & Review** pane, clicking **Accept** or **Reject**;
   - If there's a lot to review, you can shut down your computer or restart Word and simply reopen the review draft to continue.
6. **Finish the merge**:
   - Once all tracked changes and comments are handled, click **Finish Merge** to atomically write the final draft back to the original file and record the merge commit.

## Advanced usage & details

- **Deduplicated review rounds**: if you select the same version sent for review and the same returned draft file again, WordGit recognizes it and reuses the already-archived returned-draft commit instead of creating redundant duplicate nodes.
- **Merge two past versions**: to merge two commits that already exist in the repository, click **Merge two past versions…** in the Merge Returned Draft dialog, then hold `Ctrl` (`⌘` on macOS) and pick any two versions to generate a review draft.
- **Silent background generation (Word)**: the Word add-in generates the merged draft in a separate hidden instance, so it won't keep stealing focus from your foreground window.
- **Local, non-synced folder required**: when **Finish Merge** writes back to the working document, the document must be on a local path outside real-time cloud sync folders such as OneDrive.
