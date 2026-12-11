# Download & Install

Pick the release you need below (it syncs automatically with stable releases, Beta previews and older versions on [GitHub Releases](https://github.com/QTH1225/WordGit/releases)), download the package for your system in one click, and follow the instructions to set it up. Every release package ships with a prebuilt, statically linked Rust core engine, so **no administrator rights are required, and you don't need to install the Rust toolchain or the VC++ runtime beforehand**.

<ReleaseDownload />

---

## 1. Choosing the right package

If you're not sure which file to download, find your situation in the table below:

| Your computer and editor | Asset to download | How it is deployed |
| --- | --- | --- |
| **Windows 10/11 + desktop Microsoft Word**<br>(WPS Writer is deployed automatically as well if it is installed) | `WordGit-<version>-Setup.exe` (recommended) | Double-click the single-file graphical wizard; it verifies the files and completes registration automatically |
| **Windows on a corporate/government intranet, an offline lab, or if you want to check the environment first** | `WordGit-<version>-windows.zip` | Extract it completely, optionally run `Check.cmd` to check the environment, then run `Install.cmd` |
| **Windows with WPS Writer only**<br>(Microsoft Word is not installed) | `WordGit-<version>-windows.zip` | Extract to a permanent folder and run two commands to register the WPS add-in and the core engine |
| **Linux x86_64 + WPS Writer Personal Edition 12.1+** | `WordGit-<version>-linux-x86_64.tar.gz` | Extract and run `./install.sh` in a terminal (statically linked musl core; you can delete the extracted package after installation) |
| **macOS 12+ (Apple Silicon / Intel) + WPS Office** | `WordGit-<version>-macos-universal.tar.gz` | Extract and double-click `Install.command` (it removes the quarantine flag and installs into the WPS sandbox and a LaunchAgent automatically) |

::: tip Verify the integrity of downloaded files (recommended)
Every release includes `SHA256SUMS.txt` (Linux and macOS packages also come with separate `.sha256` files). All hashes are generated and verified automatically by the release pipeline:

- **Windows (PowerShell)**: `Get-FileHash .\WordGit-0.15.2-Setup.exe -Algorithm SHA256`
- **Linux**: `sha256sum -c WordGit-0.15.2-linux-x86_64.tar.gz.sha256`
- **macOS**: `shasum -a 256 -c WordGit-0.15.2-macos-universal.tar.gz.sha256`
:::

---

## 2. Installing on Windows (Microsoft Word & WPS)

### Requirements and automatic dependency handling

| Dependency | Minimum requirement | Automatic detection and offline fallback |
| --- | --- | --- |
| **Operating system** | Windows 10 / 11 (x64) | No administrator rights needed; all settings are written for the current user only (`HKCU` and `%LOCALAPPDATA%`) |
| **Document editor** | Desktop Microsoft Word (64-bit or 32-bit) | Detects whether Word is 32- or 64-bit and writes to the matching registry view; if WPS Writer is also installed, its JS add-in is deployed too. **If you have only WPS and no Word**, see the dedicated section below |
| **Git engine** | Git 2.46+ (**no need to install it manually first**) | An existing Git 2.46+ is reused as-is; if Git is missing or too old, the installer automatically downloads the lightweight **MinGit** (about 50 MB, preferring the fast Huawei Cloud / npmmirror mirrors in China, verified byte for byte against SHA-256, and used only inside WordGit in isolation) |
| **.NET runtime** | [.NET Framework 4.8+](https://dotnet.microsoft.com/download/dotnet-framework/net48) | Included by default in Windows 10 (1903+) and Windows 11; if it is missing, the wizard shows an official download link at the top |

::: info Windows SmartScreen warnings and installing Git offline
- **Handling SmartScreen**: the open-source release packages are not currently signed with a commercial code-signing certificate. If double-clicking `Setup.exe` for the first time shows "Windows protected your PC", make sure the package came from the official GitHub Releases page, then click **More info → Run anyway**.
- **Installing Git on an intranet-only / offline computer**: if the target computer cannot reach the internet and does not already have Git 2.46+, download the official `MinGit-*-64-bit.zip` on a connected computer, copy it over, and click **Install Git Offline** (离线安装 Git) in the setup wizard (or, after installation, go to **WordGit → Settings → Updates & Diagnostics → Install / Repair Git** and choose the archive). You can also set the user environment variable `WORDGIT_GIT` to the absolute path of any `git.exe`.
:::

### Option 1: The graphical installer `Setup.exe` (recommended)

The setup wizard supports both **English and Simplified Chinese** (auto-detecting your Windows display language by default, with a live language switcher in the top-right corner).

1. **Save your documents and fully exit the editors**: save every open document and close all Microsoft Word and WPS Writer windows (the installer checks for a background `WINWORD.EXE` and visible `wps` windows to avoid file-lock conflicts from hot replacement).
2. **Launch the setup & maintenance wizard**: double-click the downloaded `WordGit-<version>-Setup.exe`.
   - Use the **language selector** in the top-right corner (**Follow System / 简体中文 / English**) at any time to switch the installer and disclaimer language live; your selection is also saved as WordGit's initial add-in language;
   - On startup it runs a SHA-256 integrity self-check on all embedded components and scans for your Word bitness, Git and .NET;
   - If you have just installed a missing dependency, click **Check Environment** in the window to rescan immediately.
3. **Choose a history data folder or installer temp folder if needed (optional)**:
   - **Data folder**: defaults to `%LOCALAPPDATA%\WordGit`, which holds the Git history repositories (`repositories`) for all your documents and projects. If space on drive C is limited, click **Browse…** and pick a roomier local drive such as `D:\WordGitData` (never choose a cloud-sync folder); if you change the path during an upgrade, the installer copies, verifies and seamlessly migrates all existing history;
   - **Temp directory**: defaults to `%TEMP%`. On corporate or lab non-admin PCs where writing to `%TEMP%` is restricted, pick any writable local folder in the wizard's **Temp directory** row (also supported on the command line via `/temp <dir>` or the `WORDGIT_TEMP` environment variable).
4. **Accept the disclaimer and install**:
   - Click **Install / Update**, read the [add-in disclaimer](/en/reference/disclaimer) that pops up, tick **I agree** and click **Continue Installation**;
   - When the progress log shows **"Installation complete"**, close the installer window.
5. **Open your editor**: start Microsoft Word or WPS Writer. When the **WordGit** tab appears at the top, the add-in is loaded and ready.

### Option 2: The `windows.zip` archive

**Extract `WordGit-<version>-windows.zip` completely into a regular local folder** (don't double-click files inside your archive tool's preview window). The folder contains these clearly named entry points:

- `WordGit.Setup.exe` or `Install.cmd`: launches the same graphical setup & maintenance wizard as the single-file version;
- `Check.cmd`: only runs the environment check and file-hash verification, without changing any system settings;
- `Uninstall.cmd`: uninstalls the add-in and the auto-start service in one step (all documents and history repositories are kept).

### Option 3: Windows with WPS Writer only (Word not installed)

If your Windows computer **has only WPS Writer and no Microsoft Word**, the graphical wizard stops because it cannot find `WINWORD.EXE`. Deploy the WPS version directly with these three steps instead:

1. Download `WordGit-<version>-windows.zip` and extract it to a **permanent folder you will keep** (for example `D:\Apps\WordGit`);
2. Save your work and exit WPS Writer, then open PowerShell in the extracted folder and run:

```powershell
# 1. If there is no system Git 2.46+, download the lightweight MinGit from a mirror in China (offline: append --archive .\MinGit.zip)
.\bin\wordgit.exe git install

# 2. Deploy the WPS JS add-in, configure auto-start at login and start the local Rust core engine
.\bin\wordgit.exe install --addin .\addin-wps
```

3. Reopen WPS Writer. When it first asks whether to trust the WordGit add-in, choose **OK**. To uninstall later, run `.\bin\wordgit.exe uninstall` in the same folder.

### What installation changes on your system

WordGit follows a minimal-footprint principle: it writes nothing to system folders and never requests elevation.

- **Application files**: deployed to `%LOCALAPPDATA%\WordGit\app\` (including the version- and hash-named `WordGit.<version>.<hash>.dll`, `wordgit.exe`, `wordgit-launcher.exe`, the WPS add-in `addin/` and the maintenance program `WordGit.Setup.exe`).
- **Background service auto-start**: registers the windowless launcher `wordgit-launcher.exe` under `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`; if the service exits unexpectedly, the Word add-in also restarts it automatically when you click an action.
- **Legacy cleanup**: automatically removes WPS COM add-in keys left by early versions, so WPS Writer shows only one clean JS add-in ribbon.

::: details View the current-user (HKCU) registry paths that are written
| Registry key path | Purpose |
| --- | --- |
| `Software\Classes\CLSID\{C5707F76-F46F-4A11-800B-18E7D98377D3}` and `WordGit.Connect` | Main Word add-in entry point and ribbon callback binding |
| `Software\Classes\CLSID\{F55EC3C1-B725-4ED8-9CA6-ED51D07C3361}` and `WordGit.HistoryPane` | The right-hand "Commit Graph" task pane control |
| `Software\Classes\CLSID\{0A5CA3F1-133A-4E74-9498-50CD373364BE}` and `WordGit.WorkspacePane` | The left-hand "Project" file-tree task pane control |
| `Software\Microsoft\Office\Word\Addins\WordGit.Connect` | Registers the add-in to load automatically when Word starts (`LoadBehavior = 3`) |
| `Software\Microsoft\Windows\CurrentVersion\Uninstall\WordGit` | Standard uninstall entry under Windows "Settings → Installed apps" |
:::

---

## 3. Installing on Linux and macOS (WPS Writer)

### Linux x86_64 (WPS Writer Personal Edition 12.1+)

Make sure `git` and WPS Writer Personal Edition 12.1+ are installed, close WPS, and run the following in your download folder:

```sh
tar -xzf WordGit-0.15.2-linux-x86_64.tar.gz
cd WordGit-0.15.2-linux-x86_64
./install.sh
```

- **Custom data folder on first install**: run `./install.sh --data-directory /full/local/path`;
- **Separate install location**: the statically linked musl core is installed to `~/.local/share/WordGit/app/wordgit` and the WPS add-in to `~/.local/share/Kingsoft/wps/jsaddons/`, so **you can delete the downloaded archive and the extracted folder after installation**;
- **First-time trust prompt**: restart WPS Writer and click **OK** when asked to trust the add-in.

::: details Extra WebView dependencies for common Linux distributions (if the tab doesn't show)
On some minimal desktop environments, missing NSS / ATK / ALSA libraries required by WPS's built-in browser can leave the add-in page blank or prevent the tab from appearing. Install them for your distribution:

- **Debian / Ubuntu / Deepin / Mint**: `sudo apt install libnss3 libatk1.0-0 libatk-bridge2.0-0 libatspi2.0-0 libasound2`
- **Fedora / RHEL / Rocky**: `sudo dnf install nss atk at-spi2-atk at-spi2-core alsa-lib`
- **Arch / Manjaro**: `sudo pacman -S nss atk at-spi2-core alsa-lib`
:::

### macOS (universal: Apple Silicon and Intel)

Requires **macOS 12+**, **WPS Office for Mac (≥ 6.15, 12.1+ recommended)** and system Git (run `xcode-select --install` or `brew install git`):

1. Press `⌘ + Q` to quit WPS Office completely;
2. Extract the downloaded `WordGit-<version>-macos-universal.tar.gz`;
3. Double-click **`Install.command`** in the folder (the script removes the macOS download quarantine attribute `com.apple.quarantine`, deploys the core engine and add-in into the WPS sandbox container `~/Library/Containers/com.kingsoft.wpsoffice.mac/Data/`, and registers the `com.qth1225.wordgit` LaunchAgent to keep it running in the background); alternatively, run `./install.sh` in a terminal;
4. Reopen WPS Office and click **OK** when it first asks whether to trust the WordGit add-in.

For more cross-platform details and CLI usage, see [WPS Writer (Windows / Linux / macOS)](/en/guide/wps-and-macos).

---

## 4. Verifying the installation and troubleshooting

After installation, open any local `.docx` document and check the following:

1. **Ribbon tab**: a **WordGit** tab appears in the menu bar with 6 groups (Commit & Review, Branches, Past Versions, Project, Collaboration, WordGit) and 19 icon buttons in total;
2. **Core engine connectivity**: click **Settings → Updates & Diagnostics** at the far right; it should show the current core engine and Git versions, along with **Copy Diagnostics** and **Export Diagnostics**.

The interface language follows the system by default (Chinese on a Chinese system, English otherwise). You can switch to English or 简体中文 under **Settings → General & Appearance** — in both Word and WPS, the ribbon buttons, side panes and dialogs switch **immediately** upon saving. On the same page you can also pick your light/dark theme, choose whether to auto-open Project Panel or Commit Graph on startup, and set how many recently closed documents to show.

::: warning Don't see the WordGit tab?
**Do not** click "Add" in Word's "COM Add-ins" dialog to pick the `.dll` file manually (.NET COM components rely on registry entries rather than loading the DLL directly). If the tab is hidden, has been disabled automatically by Word's crash protection, or is blocked by an enterprise signing policy, follow [Diagnostics, Error Codes & FAQ — Don't see the WordGit tab](/en/reference/troubleshooting#no-wordgit-tab) step by step to restore it.
:::

---

## 5. Checking for updates, upgrading and uninstalling

### Check for and download new versions from GitHub Releases inside the editor

WordGit has a built-in, non-blocking GitHub Release update checker:

- **Automatic reminders**: after you start the editor and open the WordGit ribbon, it quietly queries the latest stable release in the background; when a new version is found, it shows the changelog with a button that takes you straight to the download, or you can choose **Remind Me Later** or **Skip This Version**;
- **Manual checks and the Beta channel**: under **Settings → Updates & Diagnostics**, toggle **Check for updates automatically at startup**, turn on **Notify me about beta releases** to try `-beta.*` previews, or click **Check for Updates** at any time to fetch the latest release package right away.

### Upgrading, disabling and uninstalling at a glance

| Scenario | How to do it | Effect on your documents and history |
| --- | --- | --- |
| **Upgrade** | Save and close all Word / WPS windows, then run the new `Setup.exe` (on Linux / macOS, run the new `./install.sh` or `Install.command`) | **Fully preserved**: existing commit trees, branches, unfinished review drafts, settings (including AI settings) and custom data folders all carry over automatically |
| **Temporarily disable** | Word: **File → Options → Add-ins → Manage: COM Add-ins → Go**, then untick `WordGit`<br>WPS: disable it under **Tools → WPS Add-ins** | The interface simply won't load next time; all files and history stay untouched, and you can re-enable it at any time |
| **Uninstall completely** | **Windows**: uninstall from "Installed apps", or run `Setup.exe` and click **Uninstall** (卸载), or double-click `Uninstall.cmd`<br>**Linux / macOS**: run `./uninstall.sh` (on macOS you can double-click `Uninstall.command`) | **Only the program, auto-start service, downloaded private MinGit and registry entries are removed**: all your original `.docx` files, `repositories` history repositories, `sessions` review drafts and `logs` stay safely on disk |
