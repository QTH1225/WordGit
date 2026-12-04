# 下载与安装

前往 [GitHub Releases](https://github.com/QTH1225/WordGit/releases) 下载对应系统的安装包。所有发布包均已内置预编译的 Rust 内核，普通用户**无需安装 Rust 工具链或 VC++ 运行库**，也无需管理员权限。

## 1. 先选对安装包

根据你的操作系统与正在使用的文档编辑器，对照下表选择安装包：

| 使用环境 | 下载文件 | 安装入口 |
| --- | --- | --- |
| **Windows + Microsoft Word**<br>（同时装有 WPS 时会一并部署） | `WordGit-0.14.0-Setup.exe`<br>（推荐，单文件图形向导） | 双击运行图形安装程序 |
| **Windows 离线部署 / 查看脚本** | `WordGit-0.14.0-windows.zip` | 完整解压后运行 `WordGit.Setup.exe` 或 `Install.cmd` |
| **Windows 仅使用 WPS 文字**<br>（电脑未安装 Word） | `WordGit-0.14.0-windows.zip` | 解压到长期目录后用命令行部署 WPS 加载项（见下文） |
| **Linux x86_64 + WPS 文字** | `WordGit-0.14.0-linux-x86_64.tar.gz` | 解压后终端执行 `./install.sh` |
| **macOS + WPS 文字**<br>（Apple Silicon / Intel 通用） | `WordGit-0.14.0-macos-universal.tar.gz` | 解压后双击 `Install.command` 或运行 `./install.sh` |

::: tip 校验下载完整性（可选）
每个 GitHub Release 均附带 `SHA256SUMS.txt`（或 `.sha256`）校验文件。下载后可核对哈希值确认文件未被损坏或篡改：

- **Windows（PowerShell）**：`Get-FileHash .\WordGit-0.14.0-Setup.exe -Algorithm SHA256`
- **Linux**：`sha256sum -c WordGit-0.14.0-linux-x86_64.tar.gz.sha256`
- **macOS**：`shasum -a 256 -c WordGit-0.14.0-macos-universal.tar.gz.sha256`
:::

---

## 2. Windows 安装（Microsoft Word / WPS）

### 环境要求

开始前请确认电脑满足以下条件（如果拿不准，运行安装程序后会自动检测并给出下载链接）：

| 项目 | 要求与说明 |
| --- | --- |
| **操作系统** | Windows 10 / 11 x64 |
| **文档编辑器** | 图形安装程序需检测桌面版 Microsoft Word（支持 x64 / x86，暂未验证 ARM 原生 Word）；若同时装有 WPS 文字会自动一并部署。**未安装 Word、仅使用 WPS** 请直接跳到 [仅安装 WPS 文字加载项](#windows-仅使用-wps-文字未安装-word) |
| **Git** | 无需单独安装。电脑上已有 Git 2.46+ 时直接使用；否则安装程序会自动下载精简版 MinGit（约 50 MB，优先华为云 / npmmirror 国内镜像，校验 SHA-256，只供 WordGit 使用）。离线电脑可在安装程序中点击 **离线安装 Git**，选择在别处下载好的 `MinGit-*-64-bit.zip`；也可设置用户环境变量 `WORDGIT_GIT` 指向指定的 `git.exe` |
| **.NET 运行时** | [.NET Framework 4.8+](https://dotnet.microsoft.com/download/dotnet-framework/net48)（Windows 10 1903 及 Windows 11 通常已内置） |

::: info 关于签名与兼容性说明
- **安全拦截提示**：当前开源安装包未购买商业代码签名，首次双击 `Setup.exe` 时 Windows SmartScreen 可能提示「Windows 已保护你的电脑」，确认来自官方 GitHub Releases 后点击 **更多信息 → 仍要运行** 即可。
- **Word 位数实测范围**：本版在 Windows 11 x64 与 **64 位桌面版 Word** 上完成完整实机回归；32 位 Word 已通过注册表写入验证，完整实机功能仍待进一步验证。
:::

### 方式一：使用图形安装程序（推荐）

1. **保存并彻底关闭编辑器**：保存所有正在编辑的文档，关闭全部 Microsoft Word 与 WPS 文字窗口（安装程序会检查 `WINWORD.EXE` 与可见的 `wps` 窗口，未关闭时会中止以防文件占用）。
2. **启动安装向导**：双击运行 `WordGit-0.14.0-Setup.exe`，打开「WordGit 安装与维护」窗口。
   - 窗口启动后会自动校验安装包内文件 SHA-256 并检查本机 Word、Git 与 .NET 环境；
   - 缺失依赖时可直接点击窗口顶部链接下载，装完后点 **检查环境** 重新确认。
3. **确认数据目录（可选）**：
   - 默认数据目录为 `%LOCALAPPDATA%\WordGit`，用于存放所有稿件的历史仓库；
   - 如想把历史放到 D 盘等空间更大的位置，点击 **浏览…** 选择新目录（升级时若更换目录，安装器会自动复制并校验迁移已有提交历史）。
4. **阅读免责声明并完成安装**：
   - 点击 **安装 / 更新**，在弹出的 [插件使用免责声明](/reference/disclaimer) 窗口中阅读条款，勾选 **我同意** 后点击 **继续安装**；
   - 等待日志显示 **「安装完成」** 即可关闭窗口。
5. **重启编辑器验证**：重新打开 Microsoft Word，顶部功能区出现 **WordGit** 选项卡即安装成功。

### 方式二：使用 ZIP 压缩包

1. 将 `WordGit-0.14.0-windows.zip` **完整解压**到一个普通文件夹（不要在压缩包预览窗口里直接双击运行）。
2. 解压目录内提供四个常用入口：
   - `WordGit.Setup.exe` 或 `Install.cmd`：启动与 EXE 版完全一致的图形安装程序；
   - `Check.cmd`：仅检查本机 Word、Git、.NET 环境与包内文件校验，不执行安装；
   - `Uninstall.cmd`：快速卸载插件（保留所有历史数据）。

### Windows 仅使用 WPS 文字（未安装 Word）

如果你的 Windows 电脑**只装了 WPS 文字、没有安装 Microsoft Word**，请不要使用图形安装程序，改用以下 3 步部署：

1. 下载 `WordGit-0.14.0-windows.zip`，将其**完整解压到一个长期保留的目录**（例如 `D:\Tools\WordGit`）。
2. 关闭 WPS 文字，在解压目录打开 PowerShell 运行：

```powershell
.\bin\wordgit.exe git install
.\bin\wordgit.exe install --addin .\addin-wps
```

3. 重新打开 WPS 文字。

第一条命令在电脑上没有 Git 2.46+ 时下载精简版 MinGit（约 50 MB，优先国内镜像，校验 SHA-256）；离线时改用 `.\bin\wordgit.exe git install --archive <MinGit-*-64-bit.zip>`。跳过这一步也可以，首次使用时 WPS 加载项会提示下载。第二条命令会自动部署 WPS JS 加载项、注册当前用户登录自启并启动 Rust 内核。重新打开 WPS 文字，顶部出现 **WordGit** 选项卡即可使用。需要卸载时，在同一目录执行 `.\bin\wordgit.exe uninstall`（保留全部历史）。

### 安装程序究竟改动了系统哪些地方？

WordGit 安装仅作用于**当前 Windows 用户（HKCU）**，不需要管理员权限，所有改动清晰可逆：

- **程序文件**：复制到 `%LOCALAPPDATA%\WordGit\app\`（包含带版本号与哈希的 `WordGit.<版本>.<哈希>.dll`、静态内核 `wordgit.exe`、无窗口启动器 `wordgit-launcher.exe`、WPS 加载项 `addin/` 与维护程序 `WordGit.Setup.exe`），每次复制后均做 SHA-256 校验。
- **自动启动内核**：在 `HKCU\Software\Microsoft\Windows\CurrentVersion\Run` 写入 `WordGit` 指向 `wordgit-launcher.exe`；安装完成后会立即启动内核，内核意外退出后 Word 也会在下次操作时自动拉起。
- **Word 与 WPS 注册**：自动读取 `WINWORD.EXE` 架构，向 32 位或 64 位对应 HKCU 视图注册 COM 加载项；同时清理旧版本可能遗留的 WPS COM 项，避免 WPS 出现重复功能区。
- **标准卸载入口**：在 Windows「设置 → 应用 → 已安装的应用」中登记 `WordGit`。

::: details 查看写入的 HKCU 注册表项明细
| 注册表路径 | 用途 |
| --- | --- |
| `Software\Classes\CLSID\{C5707F76-F46F-4A11-800B-18E7D98377D3}` 与 `WordGit.Connect` | 注册 Word 主加载项 COM 组件 |
| `Software\Classes\CLSID\{F55EC3C1-B725-4ED8-9CA6-ED51D07C3361}` 与 `WordGit.HistoryPane` | 注册右侧「批注、修订与提交」窗格 |
| `Software\Classes\CLSID\{0A5CA3F1-133A-4E74-9498-50CD373364BE}` 与 `WordGit.WorkspacePane` | 注册左侧「项目管理」窗格 |
| `Software\Microsoft\Office\Word\Addins\WordGit.Connect` | 通知 Word 自动载入插件（`LoadBehavior = 3`） |
| `Software\Microsoft\Windows\CurrentVersion\Uninstall\WordGit` | 注册 Windows「已安装的应用」卸载入口 |
:::

---

## 3. Linux 与 macOS 安装（WPS 文字）

### Linux x86_64（WPS 个人版 12.1+）

确认系统已安装 `git` 与 WPS 文字个人版 12.1+，保存并退出 WPS 后执行：

```sh
tar -xzf WordGit-0.14.0-linux-x86_64.tar.gz
cd WordGit-0.14.0-linux-x86_64
./install.sh
```

- 如需首次安装时自定义历史仓库位置，可附加参数：`./install.sh --data-directory /完整/路径`；
- 安装程序会将静态内核部署到 `~/.local/share/WordGit/app/wordgit`、加载项注册到 `~/.local/share/Kingsoft/wps/jsaddons/` 并配置登录自启，**安装完成后可删除解压目录**；
- 重启 WPS 文字，首次弹出「是否信任 WordGit 加载项」时选择 **确定**。

更多细节（含缺少系统库导致页面加载失败排查、源码编译）见 [WPS 与跨平台指南（Linux）](/guide/wps-and-macos#安装-linux)。

### macOS（Apple Silicon / Intel，WPS Office for Mac ≥ 6.15）

确认已安装 Git（`xcode-select --install` 或 `brew install git`）并完全退出 WPS Office（`⌘ + Q`）：

1. 解压 `WordGit-0.14.0-macos-universal.tar.gz`；
2. 双击目录中的 **`Install.command`**（会自动移除 macOS 隔离属性 `com.apple.quarantine` 并执行安装），或在终端运行 `./install.sh`；
3. 安装程序会自动部署到 WPS 的 App Sandbox 容器内并注册当前用户的 LaunchAgent 后台保活；
4. 重新打开 WPS Office，首次提示信任 WordGit 加载项时点击 **确定**。

更多细节（含沙盒路径、服务状态检查与源码通用构建）见 [WPS 与跨平台指南（macOS）](/guide/wps-and-macos#安装-macos)。

---

## 4. 确认插件已载入

- **Microsoft Word**：重新打开 Word 后，顶部功能区应出现 **WordGit** 选项卡；也可以进入 **文件 → 选项 → 加载项**，在「活动应用程序加载项」中看到类型为「COM 加载项」的 **WordGit**。
- **WPS 文字**：顶部出现 **WordGit** 选项卡，或在 **工具 → WPS 加载项** 中确认 WordGit 已启用。

::: warning 没有看到 WordGit 选项卡？
WordGit 依赖安装程序写入的注册表信息载入，**切勿**在 Word 的「COM 加载项」对话框里点击 **添加** 手动浏览选择 `.dll` 文件（该操作对 .NET 加载项无效）。如果未显示选项卡、被 Word 自动禁用或被单位签名策略拦截，请直接查看 [加载项排查指南](/reference/troubleshooting#没有看到-wordgit-选项卡)。
:::

---

## 5. 升级、暂时停用与卸载

| 需求 | 操作方式 | 对已有数据的影响 |
| --- | --- | --- |
| **升级到新版本** | 保存并关闭 Word / WPS，直接运行新版安装程序（Linux / macOS 运行新版 `./install.sh` 或 `Install.command`） | **全部保留**：提交历史、分支、审阅稿与自定义数据目录自动沿用 |
| **暂时停用插件** | Word 中进入 **文件 → 选项 → 加载项 → 管理：COM 加载项 → 转到**，取消勾选 **WordGit**（重新勾选即恢复） | 不删除任何文件或历史 |
| **卸载 WordGit** | **Windows**：在「已安装的应用」中卸载，或运行安装程序点 **卸载** / 双击 `Uninstall.cmd`<br>**Linux / macOS**：运行 `./uninstall.sh`（macOS 可双击 `Uninstall.command`） | **仅移除程序与注册项**：你的原稿、`repositories` 历史、`sessions` 审阅稿与 `logs` 日志均完整保留 |
