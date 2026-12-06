# Best Practices for Real-World Scenarios

This chapter draws on real research and office scenarios to show how to combine WordGit's **commits, branch isolation, advisor-feedback merging, multi-document projects and offline intranet support** into smooth, risk-free everyday habits.

## 1. Managing a master's or PhD thesis from start to finish {#thesis}

A master's or PhD thesis typically spans six months to a year and includes a research proposal, a mid-term review, five or six chapters of main text, an anonymized version for blind review, and the final version for the defense. We recommend organizing folders and versions as follows:

### 1. Suggested folder structure (stay out of real-time cloud-sync folders)

Keep all materials in a purely local folder (such as `D:\Thesis\`) and click **Project Overview** **→ Make Project**:

```text
D:\Thesis\
├─ .wordgit                  # WordGit project marker (generated automatically, don't delete)
├─ 01_Proposal.docx
├─ 02_Midterm_Review.docx
├─ 03_Thesis_Main.docx       # Main document - always keep the same file name!
└─ 04_Defense_and_Blind_Review\
   └─ Abstract_OnePage.docx
```

Once it is a project:
- Shared high-resolution experiment figures, university logos and cover assets used across documents **take up space only once** in the underlying Git storage;
- Click **Project Panel** on the ribbon to open the project pane on the left side of Word, keep `01_Proposal.docx` open for reference, and double-click to switch straight back to `03_Thesis_Main.docx`.

### 2. Recommended commit granularity (when should you click "Commit"?)

Don't wait until you've written tens of thousands of words to commit, and don't commit after every punctuation fix either. The most comfortable rhythm is to **commit at meaningful milestones**:

- You finish the first draft of a subsection (for example, "Finished the convergence analysis in Section 3.2 and Figure 3-4");
- You update a set of experiment tables or replace high-resolution figures;
- **Every time before sending the document to your advisor or classmates for review** (this is crucial! It becomes the exact common-ancestor baseline for merging the returned draft later);
- At the end of each day before shutting down, click **Commit** **→ Auto Summary** **→ Ctrl + Enter**, and then click **Push** to back it up to a private GitHub / Gitee repository;
- Don't worry if you get absorbed and forget to commit: the pane's **uncommitted-work reminder** gently nudges you when there are uncommitted changes and the last commit is older than the configured interval (60 minutes by default).

### 3. Managing the blind-review and official versions with branches

When you need a "double-blind review version" without the acknowledgements and author names, there's no need to copy a second file:

1. After committing the final draft on the `main` branch, click **New Branch** to create a `blind-review` branch;
2. Click **Switch Branch** to move to `blind-review`, remove the acknowledgements and your publications list, commit, and export a PDF for review;
3. Switch back to `main` to keep adding acknowledgements or polishing details; when the blind-review comments come back, revise on `main`, and merge in or save copies whenever you like.

---

## 2. Journal submissions and reviewer revisions (Major Revision) {#journal}

A journal revision usually asks for both a **Clean Manuscript** (no markup) and a **Marked-up Manuscript** (all changes highlighted), and you often have to resubmit a rejected paper to another journal with a different format:

1. **Lock in the submission baseline**: on the day of the initial submission, click **Commit** on the `main` branch with a title such as `Initial submission to Journal X`;
2. **Isolate resubmissions**: if you need to resubmit to Journal Y with a two-column layout or a strict page limit, create a **New Branch** `journal-y-short` from that baseline to trim the length, while the detailed derivations stay on `main` for reference at any time;
3. **Close the loop on each review comment**:
   - After receiving the reviewers' comments, commit each time you finish one category of issues from a reviewer (for example `R1-Q3: Add ablation study Table 4 and significance tests`);
   - When everything is done, open **Commit Graph** on the right, select the original `Initial submission` node and click **Compare with Draft**. Word's native comparison engine instantly produces a complete **Marked-up Manuscript**, which you can save as a new document and upload straight to the submission system!

---

## 3. Multi-document collaboration on a lab or team grant proposal {#team}

When several people co-write a national science foundation application, a major R&D program proposal or a large engineering bid, the biggest fear is "zip files flying around the group chat and someone overwriting the budget sheet another person just finished":

### 1. Split the work into a multi-document project by section (best practice)

If 3–5 people on the team are writing different parts at the same time, the most efficient approach is to **split the work into project sub-documents by responsibility**:

```text
D:\Grant2027\
├─ .wordgit
├─ 01_Rationale_and_Research_Content.docx   (written by lead A)
├─ 02_Research_Foundation_and_Resources.docx (written by member B)
├─ 03_Budget_Justification.docx              (written by member C)
└─ 00_Consolidated_Final.docx                (assembled by the principal investigator)
```

1. The lead creates the project, uses **Link Repository** to connect it to the team's private Gitee / GitHub / intranet GitLab repository, and does the first **Push**;
2. Members click **Clone Repository** to pull the whole folder structure to their computers in one step, and fill in their own name (and email) under **Settings → General & Appearance** so the commit graph shows who wrote each version;
3. In daily writing, everyone commits independently on the `.docx` they're responsible for (if you changed several at once, use **Commit Several…** in **Project Overview** to commit them together), and opens **Project Overview** and clicks **Fetch All / Push All** to sync the whole team's latest progress; if a member adds a new attachment `.docx`, the others click **Get New Documents** in Project Overview to have it saved to disk automatically.

### 2. Merging divergent edits when several people edit the same document

When two members really did edit the same document at the same time and pushed one after the other:
- The one who pushes second gets a safe non-fast-forward rejection message;
- Click **Pull**, and WordGit automatically extracts the common ancestor and both sides' changes and produces a native **merged draft with tracked changes** (if both changed the same paragraph, a clear **Resolve Conflict** comparison dialog lets you choose);
- Review and accept the tracked changes in the pane on the right, click **Finish Merge**, then click **Push** to bring both lines together without losing anything.

---

## 4. Fully offline deployment in classified labs and intranet-only environments {#intranet}

In classified university labs, defense research institutes, or government and enterprise intranets, computers cannot reach the internet, and sending document summaries to external public cloud APIs is not allowed. WordGit is architected to **run with full functionality and zero internet access**:

1. **Prepare offline installation media** (download them in advance on a connected computer from [Download & Install](/en/guide/installation)):
   - `WordGit-<version>-windows.zip` (or the matching Linux / macOS archive);
   - The official `MinGit-*-64-bit.zip` (if the intranet computer doesn't already have Git 2.46+).
2. **Install offline in one step**:
   - Extract `windows.zip` and run `WordGit.Setup.exe`, click **Install Git Offline** (离线安装 Git; the installer is in Chinese) in the wizard and choose the `MinGit-*-64-bit.zip` you copied over; the whole deployment completes without a single internet request.
3. **Automatic summaries with no internet access (choose either)**:
   - **Built-in Rust offline rule-based summary**: no configuration needed; just click **Auto Summary** in the commit dialog, and the core engine parses changes to sections, paragraphs, tables and comments in local memory to write the description;
   - **Local LLM on the intranet (Ollama / vLLM)**: click **AI Settings…** in the commit dialog (or **Settings → AI Summary** on the ribbon) and choose the **Ollama (local, offline)** preset (`http://localhost:11434/v1`) or enter your organization's intranet LLM gateway address, so you get LLM-polished summaries without data ever leaving the intranet.
4. **Collaborate via a self-hosted Git server on the intranet**:
   - **Link Repository** and **Clone Repository** natively support LAN IPv4 addresses, custom ports, nested group paths (such as an intranet GitLab / Gitea) and enterprise self-signed HTTPS root certificates (configured via Git's `http.sslCAInfo`).
