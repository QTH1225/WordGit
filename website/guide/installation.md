# 下载与安装

在下方直接选择所需发行版本（自动同步 [GitHub Releases](https://github.com/QTH1225/WordGit/releases) 正式版、Beta 预览版与历史版本），一键下载对应系统的安装包并按指引完成部署。所有发布包均已内置预编译的 Rust 静态内核，**无需管理员权限，无需预装 Rust 工具链或 VC++ 运行库**。

<ReleaseDownload />

---

## 1. 如何选对安装包

如果你不确定该下载哪一个文件，可按以下场景快速对照：

| 你的电脑与编辑器环境 | 应下载的资产文件 | 部署方式 |
| --- | --- | --- |
| **Windows 10/11 + 桌面版 Microsoft Word**<br>（同时装有 WPS 文字时会自动一并部署） | `WordGit-<版本>-Setup.exe`（首选） | 双击运行单文件图形向导，自动校验并完成注册 |
| **Windows 政企内网 / 离线机房 / 想先体检环境** | `WordGit-<版本>-windows.zip` | 完整解压后可先运行 `Check.cmd` 检查环境，再运行 `Install.cmd` |
| **Windows 仅安装 WPS 文字**<br>（电脑上没有安装 Microsoft Word） | `WordGit-<版本>-windows.zip` | 解压到固定目录后执行两条命令行完成 WPS 加载项与内核注册 |
| **Linux x86_64 + WPS 文字个人版 12.1+** | `WordGit-<版本>-linux-x86_64.tar.gz` | 解压后在终端执行 `./install.sh`（musl 静态链接内核，安装后可删解压包） |
| **macOS 12+（M 系列 / Intel）+ WPS Office** | `WordGit-<版本>-macos-universal.tar.gz` | 解压后双击 `Install.command`（自动去隔离并写入 WPS 沙盒与 LaunchAgent） |

::: tip 校验下载文件完整性（推荐）
每次发布都会随附 `SHA256SUMS.txt`（Linux / macOS 另附独立 `.sha256` 文件），所有哈希均由发布流水线自动生成校验：

- **Windows（PowerShell）**：`Get-FileHash .\WordGit-0.15.2-Setup.exe -Algorithm SHA256`
- **Linux**：`sha256sum -c WordGit-0.15.2-linux-x86_64.tar.gz.sha256`
- **macOS**：`shasum -a 256 -c WordGit-0.15.2-macos-universal.tar.gz.sha256`
:::

---

## 2. Windows 安装详解（Microsoft Word & WPS）

### 环境要求与自动补齐机制

| 依赖项 | 最低要求 | 自动检测与离线兜底机制 |
| --- | --- | --- |
| **操作系统** | Windows 10 / 11（x64） | 无需管理员权限，所有配置仅写入当前登录用户（`HKCU` 与 `%LOCALAPPDATA%`） |
| **文档编辑器** | 桌面版 Microsoft Word（64 位或 32 位） | 自动识别 Word 位数并写入对应注册表视图；若本机同时装有 WPS 文字会自动一并部署 JS 加载项。**未装 Word 仅用 WPS** 请看下方独立小节 |
| **Git 引擎** | Git 2.46+（**无需提前手动安装**） | 本机已有 Git 2.46+ 时直接复用；若未安装或版本过旧，安装程序会自动下载精简版 **MinGit**（约 50 MB，优先华为云 / npmmirror 国内高速镜像，逐字节校验 SHA-256，仅在 WordGit 内部隔离使用） |
| **.NET 运行时** | [.NET Framework 4.8+](https://dotnet.microsoft.com/download/dotnet-framework/net48) | Windows 10（1903+）与 Windows 11 系统默认自带；缺失时向导顶部会提供官方下载链接 |

::: info Windows SmartScreen 拦截与离线装 Git 说明
- **SmartScreen 提示处理**：开源发布包目前未使用商业代码签名证书。首次双击 `Setup.exe` 若弹出「Windows 已保护你的电脑」，确认安装包下载自官方 GitHub Releases 后，点击 **更多信息 → 仍要运行** 即可。
- **纯内网 / 离线电脑安装 Git**：若目标电脑无法访问外网且未预装 Git 2.46+，可在联网电脑提前下载官方 `MinGit-*-64-bit.zip`，拷入离线电脑后在安装向导中点击 **离线安装 Git**（或在安装完成后进入 **WordGit → 设置 → 更新与诊断 → 安装 / 修复 Git** 选择该压缩包）。此外也支持设置用户环境变量 `WORDGIT_GIT` 指向任意指定的 `git.exe` 绝对路径。
:::

### 方式一：使用图形安装程序 `Setup.exe`（推荐）

1. **保存文档并彻底退出编辑器**：保存所有打开的稿件，关闭全部 Microsoft Word 与 WPS 文字窗口（安装程序会检测后台 `WINWORD.EXE` 与可见 `wps` 窗口，避免热替换导致文件锁冲突）。
2. **启动安装维护向导（支持中英切换）**：双击下载的 `WordGit-<版本>-Setup.exe`。
   - 窗口右上角提供 **语言切换下拉框**（跟随系统 / 简体中文 / English），可实时切换安装界面与免责声明语言，并将所选语言直接写入安装后的默认设置；
   - 启动时会自动对内嵌的全部组件执行 SHA-256 完整性自检，并扫描本机 Word 位数、Git 与 .NET 环境；
   - 如刚补装完某项依赖，点击窗口内的 **检查环境** 即可实时重扫。
3. **按需指定历史数据目录与安装临时目录（可选）**：
   - **数据目录**：默认为 `%LOCALAPPDATA%\WordGit`，用于集中存储所有稿件与项目的 Git 历史仓库（`repositories`）。如果 C 盘空间有限，可点击 **浏览…** 改选如 `D:\WordGitData` 等大容量本地磁盘分区（切勿选入云盘同步目录）；升级时若修改路径，安装器会自动复制校验并平滑迁移全部既有历史；
   - **临时目录**：默认使用系统 `%TEMP%`。若在公司或机房的非管理员受限电脑上遇到默认临时目录无写入权限导致自解压或安装失败，可在向导的 **临时目录** 栏改选任意可写本地文件夹（命令行同样支持传入 `/temp <目录>` 或预先设置环境变量 `WORDGIT_TEMP`）。
4. **确认免责声明并执行安装**：
   - 点击 **安装 / 更新**，阅读弹出的 [插件使用免责声明](/reference/disclaimer)，勾选 **我同意** 后点击 **继续安装**；
   - 进度日志提示 **「安装完成」** 后关闭安装窗口。
5. **打开编辑器使用**：启动 Microsoft Word 或 WPS 文字，顶部出现 **WordGit** 选项卡即代表载入就绪。

### 方式二：使用 `windows.zip` 压缩包

将 `WordGit-<版本>-windows.zip` **完整解压到普通本地文件夹**（请勿直接在压缩软件预览窗口内双击运行），目录内包含四个清晰脚本入口：

- `WordGit.Setup.exe` 或 `Install.cmd`：启动与单文件版完全相同的图形安装维护向导；
- `Check.cmd`：只执行环境体检与文件哈希核验，不改动任何系统配置；
- `Uninstall.cmd`：一键卸载插件与自启服务（保留所有文档与历史仓库）。

### 方式三：Windows 仅使用 WPS 文字（电脑未安装 Word）

若你的 Windows 电脑**只装了 WPS 文字、没有安装 Microsoft Word**，图形向导检测不到 `WINWORD.EXE` 会停止，请改用以下三步直接部署 WPS 版：

1. 下载 `WordGit-<版本>-windows.zip`，解压到一个**长期保留的固定目录**（例如 `D:\Apps\WordGit`）；
2. 保存并退出 WPS 文字，在解压目录打开 PowerShell 依次执行：

```powershell
# 1. 若无系统 Git 2.46+，自动从国内镜像下载精简版 MinGit（离线可追加 --archive .\MinGit.zip）
.\bin\wordgit.exe git install

# 2. 部署 WPS JS 加载项、配置登录自启并启动本地 Rust 内核
.\bin\wordgit.exe install --addin .\addin-wps
```

3. 重新打开 WPS 文字，首次载入弹出「是否信任 WordGit 加载项」时选择 **确定**。日后如需卸载，在同一目录执行 `.\bin\wordgit.exe uninstall` 即可。

### 安装过程对系统的改动说明

WordGit 坚持最小侵入原则，不写系统目录、不申请管理员提权：

- **应用文件**：部署在 `%LOCALAPPDATA%\WordGit\app\`（包含版本哈希命名的 `WordGit.<版本>.<哈希>.dll`、`wordgit.exe`、`wordgit-launcher.exe`、WPS 加载项 `addin/` 与维护程序 `WordGit.Setup.exe`）。
- **后台服务自启**：在 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 登记无黑框启动器 `wordgit-launcher.exe`；若服务意外退出，Word 插件也会在点击操作时自动拉起。
- **旧版兼容清理**：自动清理早期版本遗留的 WPS COM 加载项键值，确保 WPS 文字只显示一套干净的 JS 加载项功能区。

::: details 查看写入的当前用户（HKCU）注册表路径明细
| 注册表键路径 | 作用说明 |
| --- | --- |
| `Software\Classes\CLSID\{C5707F76-F46F-4A11-800B-18E7D98377D3}` 与 `WordGit.Connect` | Word 主加载项入口与功能区回调绑定 |
| `Software\Classes\CLSID\{F55EC3C1-B725-4ED8-9CA6-ED51D07C3361}` 与 `WordGit.HistoryPane` | 右侧「提交图」任务窗格控件 |
| `Software\Classes\CLSID\{0A5CA3F1-133A-4E74-9498-50CD373364BE}` 与 `WordGit.WorkspacePane` | 左侧「项目管理」文件树任务窗格控件 |
| `Software\Microsoft\Office\Word\Addins\WordGit.Connect` | 注册为 Word 启动自动加载项（`LoadBehavior = 3`） |
| `Software\Microsoft\Windows\CurrentVersion\Uninstall\WordGit` | Windows「设置 → 已安装的应用」标准卸载项 |
:::

---

## 3. Linux 与 macOS 安装详解（WPS 文字）

### Linux x86_64（WPS 文字个人版 12.1+）

确保系统已安装 `git` 与 WPS 文字个人版 12.1+，关闭 WPS 后在下载目录运行：

```sh
tar -xzf WordGit-0.15.2-linux-x86_64.tar.gz
cd WordGit-0.15.2-linux-x86_64
./install.sh
```

- **自定义首次数据目录**：可执行 `./install.sh --data-directory /完整/本地路径`；
- **独立部署目录**：静态链接的 musl 内核会被安装到 `~/.local/share/WordGit/app/wordgit`，WPS 加载项写入 `~/.local/share/Kingsoft/wps/jsaddons/`，**安装完毕后下载的压缩包与解压目录均可直接删除**；
- **首次信任确认**：重新启动 WPS 文字，弹出信任提示时点击 **确定**。

::: details Linux 常见发行版补充 WebView 依赖（若选项卡不显示）
部分精简桌面环境若缺少 WPS 内置浏览器所需的 NSS / ATK / ALSA 库，会导致加载项页面白屏或不出现选项卡。按发行版安装即可：

- **Debian / Ubuntu / Deepin / Mint**：`sudo apt install libnss3 libatk1.0-0 libatk-bridge2.0-0 libatspi2.0-0 libasound2`
- **Fedora / RHEL / Rocky**：`sudo dnf install nss atk at-spi2-atk at-spi2-core alsa-lib`
- **Arch / Manjaro**：`sudo pacman -S nss atk at-spi2-core alsa-lib`
:::

### macOS（Apple Silicon M 系列 / Intel 通用）

需要 **macOS 12+**、**WPS Office for Mac（≥ 6.15，推荐 12.1+）** 以及系统 Git（运行 `xcode-select --install` 或 `brew install git`）：

1. 按 `⌘ + Q` 完全退出 WPS Office；
2. 解压下载的 `WordGit-<版本>-macos-universal.tar.gz`；
3. 双击目录内的 **`Install.command`**（脚本会自动移除 macOS 下载隔离属性 `com.apple.quarantine`，将内核与加载项部署进 WPS 沙盒容器 `~/Library/Containers/com.kingsoft.wpsoffice.mac/Data/`，并注册 `com.qth1225.wordgit` LaunchAgent 后台保活）；也可以在终端执行 `./install.sh`；
4. 重新打开 WPS Office，首次提示「是否信任 WordGit 加载项」时点击 **确定**。

更多跨平台细节与 CLI 用法见 [WPS 文字专栏（Win / Linux / macOS）](/guide/wps-and-macos)。

---

## 4. 验证安装成功与排障

安装完成后打开任意本地 `.docx` 文档，按以下清单确认：

1. **顶部选项卡**：菜单栏出现 **WordGit** 选项卡，包含「提交与审阅、分支、历史旧版、项目管理、远程协作、WordGit」6 个分组共 19 个图标按钮；
2. **内核连通性**：点击最右侧 **设置 → 更新与诊断**，应正常显示当前内核与 Git 版本，也可一键 **复制诊断信息** 或 **导出诊断包**。

界面语言默认跟随系统（中文系统显示中文，其他语言显示英文），可在功能区 **设置 → 常规与外观** 中改为简体中文或 English——Word 与 WPS 的顶部功能区按钮、侧栏与弹窗均将**立即切换生效**，同时也可在该页设置外观主题、启动时默认展开的侧栏与项目侧栏最近关闭文档显示数目。

::: warning 没有看到 WordGit 选项卡？
**切勿**在 Word 的「COM 加载项」窗口里点击「添加」去手动选择 `.dll` 文件（.NET COM 组件依赖注册表项而非直接挂载 DLL）。若选项卡被隐藏、被 Word 崩溃保护自动禁用或受企业签名策略限制，请按 [一键诊断与常见问题 —— 没有看到 WordGit 选项卡](/reference/troubleshooting#没有看到-wordgit-选项卡) 逐项恢复。
:::

---

## 5. 在线检查更新、升级与卸载

### 在编辑器内直接从 GitHub Release 检查与下载新版

WordGit 内置非阻塞的 GitHub Release 更新检查器：

- **自动提醒**：启动编辑器并展开 WordGit 功能区后，后台会静默查询最新正式版；发现新版本时展示更新日志并提供一键直达下载按钮，也可选择「稍后提醒」或「跳过此版本」；
- **手动检查与 Beta 预览通道**：在功能区 **设置 → 更新与诊断** 中可开关 **启动时自动检查更新**、开启 **接收 Beta 更新提醒** 体验 `-beta.*` 预览版，或随时点击 **检查更新** 立即拉取最新 Release 安装包。

### 升级、停用与卸载对照

| 场景 | 操作方法 | 对文档与历史数据的影响 |
| --- | --- | --- |
| **升级版本** | 保存并关闭全部 Word / WPS 窗口，直接运行新版 `Setup.exe`（Linux / macOS 执行新版 `./install.sh` 或 `Install.command`） | **100% 无损保留**：既有提交树、分支、未完审阅稿、设置（含 AI 配置）与自定义数据目录全部自动继承 |
| **临时停用** | Word：**文件 → 选项 → 加载项 → 管理：COM 加载项 → 转到**，取消勾选 `WordGit`<br>WPS：**工具 → WPS 加载项** 中停用 | 仅下次启动不加载界面，所有文件与历史原封不动，随时重勾恢复 |
| **彻底卸载** | **Windows**：系统「已安装的应用」中卸载，或运行 `Setup.exe` 点 **卸载** / 双击 `Uninstall.cmd`<br>**Linux / macOS**：执行 `./uninstall.sh`（macOS 可双击 `Uninstall.command`） | **仅清理程序、自启服务、下载的私有 MinGit 与注册项**：你的全部 `.docx` 原稿、`repositories` 历史仓库、`sessions` 审阅稿与 `logs` 日志均安全保留在磁盘上 |
