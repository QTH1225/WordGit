# WPS 文字与跨平台指南（Win / Linux / macOS）

WPS 文字通过 JS 加载项连接 WordGit 的 Rust 本地服务，完整支持提交版本、AI 摘要、提交图、分支、返稿合并、修订对比、历史恢复与远程协作。**Word 与 WPS 使用完全相同的 Git 历史仓库格式**，跨编辑器与跨系统无缝互通。

## 安装（Windows）

- **同时安装了 Microsoft Word 与 WPS 文字**：直接运行 Windows 图形安装程序 `WordGit-0.16.0-Setup.exe`，一次即可同时部署 Word 与 WPS 两个加载项。
- **仅使用 WPS 文字**：
  1. 下载 `WordGit-0.16.0-windows.zip` 并解压到长期保留的目录；
  2. 在解压目录打开 PowerShell 运行（第一条在没有 Git 2.46+ 时自动下载精简版 MinGit，离线时加 `--archive <MinGit 压缩包>`）：

```powershell
.\bin\wordgit.exe git install
.\bin\wordgit.exe install --addin .\addin-wps
```

该命令会部署 WPS 加载项、配置登录自启并启动 Rust 内核。重启 WPS 文字后顶部即可看到 **WordGit** 选项卡。卸载时在同一目录执行 `.\bin\wordgit.exe uninstall`（保留历史数据）。

## 安装（Linux）

需要 **WPS 文字个人版 12.1+** 以及系统 **Git**。

### 使用发布包（推荐）

从 [GitHub Releases](https://github.com/QTH1225/WordGit/releases) 下载 `WordGit-0.16.0-linux-x86_64.tar.gz`，解压后运行：

```sh
./install.sh
```

首次安装如需自定义历史仓库目录：

```sh
./install.sh --data-directory /完整/路径
```

### 从源码构建安装

```sh
cargo build --release -p wordgit
./target/release/wordgit install --addin addins/wps
```

安装脚本会自动完成：

1. 将加载项复制到 `~/.local/share/Kingsoft/wps/jsaddons/WordGit_<版本>/` 并写入 `publish.xml`（保留其他已有加载项）；
2. 将静态内核安装到 `~/.local/share/WordGit/app/wordgit` 并配置登录自启（安装后可删除解压目录）；
3. 停止旧服务并启动新版内核。

重启 WPS 文字，首次载入或升级后首次载入时，WPS 会询问「是否信任 WordGit 加载项」，点击 **确定** 即可（无需更改宏安全级别）。

在项目侧栏右键单击文档，选择 **在资源管理器中显示**。如果系统提供 `dbus-send` 且文件管理器支持 `org.freedesktop.FileManager1.ShowItems`，WordGit 会选中该文件。否则会通过 `xdg-open` 打开文档所在的文件夹。

::: warning Linux 缺少系统库导致选项卡不出现
WPS 内置 WebView 依赖 NSS、ATK、AT-SPI 与 ALSA 库。如果 WordGit 选项卡未出现且 WPS 登录页提示「页面加载失败」，请安装以下依赖后重试：

```sh
sudo apt install libnss3 libatk1.0-0 libatk-bridge2.0-0 libatspi2.0-0 libasound2
```
:::

卸载时运行压缩包中的 `./uninstall.sh` 或 `~/.local/share/WordGit/app/wordgit uninstall`，已有历史与审阅稿保留。

## 安装（macOS）

需要 **macOS 12+**（支持 Apple Silicon M 系列与 Intel 芯片）、**WPS Office for Mac（≥ 6.15，建议 12.1+）**，以及 Git（`xcode-select --install` 或 `brew install git`）。

### 使用通用发布包（推荐）

1. 从 [GitHub Releases](https://github.com/QTH1225/WordGit/releases) 下载并解压 `WordGit-0.16.0-macos-universal.tar.gz`；
2. 保存文档并完全退出 WPS Office（`⌘ + Q`）；
3. 双击解压目录中的 **`Install.command`**，或在终端运行：

```sh
./install.sh
```

4. 重新打开 WPS Office，首次弹窗询问是否信任 WordGit 加载项时点击 **确定**。

安装程序会自动将加载项与内核部署到 WPS 的 App Sandbox 容器内，并注册当前用户的 LaunchAgent（`~/Library/LaunchAgents/com.qth1225.wordgit.plist`）实现登录自启与后台保活。

::: info macOS 常见细节
- **系统安全拦截**：「无法打开，因为无法验证开发者」时，直接使用 `Install.command` 会自动移除隔离属性；若手动在终端执行，请先运行 `xattr -dr com.apple.quarantine <解压目录>`。
- **快捷键适配**：macOS 上使用 `⌘ + Enter` 快速提交版本，按住 `⌘` 在提交图中多选两个历史版本进行对比或合并。
- **检查服务状态**：可在终端执行 `curl http://127.0.0.1:47821/api/v1/ping` 或 `launchctl print "gui/$(id -u)/com.qth1225.wordgit"`。
- **卸载**：双击 `Uninstall.command` 或运行 `~/Library/Containers/com.kingsoft.wpsoffice.mac/Data/WordGit/app/wordgit uninstall`。
:::

## 各平台数据目录对照

| 系统 | 默认运行与数据目录 |
| --- | --- |
| Windows | `%LOCALAPPDATA%\WordGit`（与 Word 版共用） |
| Linux | `~/.local/share/WordGit` |
| macOS | `~/Library/Containers/com.kingsoft.wpsoffice.mac/Data/WordGit`（位于 WPS 沙盒容器内，确保 WPS 有权限打开预览和合并稿） |

所有平台均可在 **WordGit → 设置 → 存储与维护** 中查看空间占用、清理临时缓存或迁移 `repositories` 历史仓库位置；`sessions`、`logs`、`service.json` 与 `settings.json`（共用设置）保留在运行目录。也可通过环境变量 `WORDGIT_HOME` 指定运行目录、`WORDGIT_GIT` 指定 Git 路径。

## 设置与 Word 版共用

WPS 的 **设置** 窗口与 Word 版保持一致，提供 5 大页面（常规与外观、AI 摘要、存储与维护、更新与诊断、关于 WordGit），包括中英双语实时切换（功能区 19 枚按钮、侧栏与弹窗保存后立即切换，无需重启 WPS）、深浅色主题实时同步、启动默认展开侧栏选项以及项目侧栏最近关闭文档数目设置。设置由 WordGit 内核统一保存，同一台电脑上的 Word 与 WPS 共用。AI 摘要的 API Key 由内核加密保存（Windows 使用 DPAPI 绑定当前用户；Linux / macOS 保存在只有当前用户可读的设置文件中），WPS 加载项不再明文存放密钥。旧版 WPS 中保存的 AI 配置与 Beta 选项会自动迁移。

**导出诊断包**、**复制诊断信息** 与 **打开日志目录** 集中在 **设置 → 更新与诊断** 页面；WPS 无法直接打开文件夹时，会把诊断包所在路径复制到剪贴板。

## 与 Word 版的功能差异

- **合并稿生成**：WPS 调用自身内置的文档对比引擎生成修订。远程分歧时会提示选择优先保留本地或远端冲突内容；部分本地分支合并会额外打开一份「当前分支的修改」对照稿供审阅参考。
- **切换分支 / 恢复 / 拉取 / 完成合并**：加载项先关闭当前文档，由 Rust 本地服务完成原子文件替换与分支更新，再自动重新打开；若中途崩溃，下次服务启动会自动恢复。
- **文件安全标记**：Windows 上克隆的文档会附加「来自互联网」标记；Linux 与 macOS 无此机制。

## 命令行工具（CLI）

内置的 `wordgit` 二进制同时支持在终端中操作或排查任意文档历史：

```sh
wordgit status 论文.docx            # 查看当前分支、提交与远程状态（JSON）
wordgit log 论文.docx               # 查看提交历史
wordgit commit 论文.docx -m "说明"  # 直接创建提交
wordgit call branch/create '{"document":"/path/论文.docx","name":"review"}'
```

其中 `wordgit call` 可以直接调用本地服务的任意 HTTP 接口，非常适合脚本自动化与排障。
