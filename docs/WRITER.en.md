# LibreOffice Writer on Linux (experimental)

[简体中文](WRITER.md)

Open a local `.docx` or `.odt` in Writer to save and commit changes, browse the current branch and preview earlier versions read-only from the **WordGit** menu. The extension calls the WordGit CLI directly. It shares history with WPS when both editors use the same account and data directory. Commits and previews work without WPS or a background service.

## Installation

Use a native Linux installation of LibreOffice Writer with Python UNO support, Git and the WordGit executable. On Debian or Ubuntu, the relevant packages are `libreoffice-writer`, `libreoffice-script-provider-python`, `python3-uno` and `git`. Flatpak and Snap sandbox builds are untested.

1. Save your work and quit LibreOffice completely. If your extracted Linux package includes `WordGit-Writer.oxt`, open a terminal in that folder. For older packages without the extension, follow the source build instructions below.
2. Skip this step if the WordGit executable is already installed for WPS. For Writer alone, install the executable from the extracted folder. If the destination already exists, check that you want to update it first.

   ```sh
   install -Dm755 ./wordgit "$HOME/.local/bin/wordgit"
   ```

3. Open the LibreOffice Extension Manager (Ctrl+Alt+E), click **Add**, select `WordGit-Writer.oxt` and restart LibreOffice. Alternatively, with LibreOffice closed, run `unopkg add ./WordGit-Writer.oxt`.

The extension looks for an absolute path in `WORDGIT_BIN`, then `app/wordgit` inside the WordGit runtime directory, then `~/.local/bin/wordgit`, then the system PATH. The runtime directory defaults to `~/.local/share/WordGit` and can be set with `WORDGIT_HOME`. Removing WordGit in the Extension Manager leaves your history intact.

## Try a commit and preview

1. Save a sample document locally as `.docx` or `.odt`. Back up important originals because saving across editors can change the layout.
2. Edit the text, choose **WordGit → Save and Commit**, and enter a title and optional details. Cancelling leaves unsaved changes in memory. If the commit fails after a successful save, your edits remain on disk.
3. Make another edit and commit again. Choose **WordGit → History and Preview**, select the first version and click **Open Preview**. Writer opens a separate read-only window and leaves your current draft untouched.

Unencrypted ODT files have standalone history, preserving the original bytes without conversion or project registration. Upgrade the kernel alongside the extension. This version does not support remote URLs, Calc, Impress, merging or remote sync in Writer. Writer waits for local commands to finish, which can take a few seconds for large documents. Commit messages are passed as local command arguments. Keep sensitive information out of them.

When you rename an ODT file or its containing folder in the WordGit workspace, WordGit checks the document identity before moving its standalone history. Folder scans cover up to 12 levels and skip names starting with a dot or `~$`. If another document replaced the original or the destination already has history, the rename succeeds and the original history stays at its old path. Check the history before committing again if you see this warning.

## Compare text, manage branches and restore versions

**Compare Text** shows line changes between a selected revision and the main text in Writer, including unsaved edits. The extension removes the temporary comparison copy when it finishes and keeps separately opened previews. It excludes formatting, images and comments. **Create Branch** branches from the current commit. **Delete Merged Branch** lists only branches already merged into the active one.

**Switch Branch** and **Restore Version** require the WordGit service using the same data directory. Reuse an existing WPS service or run `~/.local/bin/wordgit serve` in a terminal first. Save and commit your changes and close other windows for this document. After confirmation Writer closes the document, the service applies its replacement plan with the existing recovery journal, and Writer reopens the document. Restoring creates a new commit and clears the editor undo stack.

## Build and test from source

Run these commands from the repository root using Python 3.11 or newer for packaging.

```sh
cargo build --locked --release -p wordgit
python3 scripts/package-writer.py dist/WordGit-Writer.oxt
install -Dm755 target/release/wordgit "$HOME/.local/bin/wordgit"
unopkg add dist/WordGit-Writer.oxt
```

The integration test requires a system Python that can `import uno`, plus `unopkg` and `soffice`. It installs the extension in a temporary profile and drives a real Writer process over a UNO pipe with simulated dialog input.

```sh
python3 addins/libreoffice/test_writer.py target/release/wordgit dist/WordGit-Writer.oxt
```
