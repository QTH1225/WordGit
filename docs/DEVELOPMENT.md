# 开发与验证

需要 Windows、.NET Framework 4.8、[Rust 工具链](https://rustup.rs/)（编译内核 `wordgit.exe`），以及 Git 2.46+（系统 Git，或用 `wordgit.exe git install` 下载的 MinGit）。真机测试还需要桌面版 Microsoft Word。`scripts\build.ps1` 用 Node.js 核对生成的界面文件（见[共用界面定义](#共用界面定义功能区与文字)），没有 Node.js 时只给出警告，Linux 检查仍会执行。

本地开发与 CI 共用以下版本配置。Rustup 从仓库根目录的 `rust-toolchain.toml` 自动选择工具链。

| 工具 | 版本文件 | 说明 |
|---|---|---|
| Rust | `rust-toolchain.toml` | Windows/macOS 本机在仓库目录运行 `rustup install` 安装；Linux 容器构建时读取；`docker/wps-linux/Dockerfile` 的 `rust:` 镜像需同步 |
| Node.js | `scripts/toolchains/.node-version` | Linux 容器内的 WPS 加载项脚本检查、`addins/wps/test/updates.js` 与 `scripts/generate-ui.js --check`；Windows 本机构建也用它核对生成文件 |
| Python | `scripts/toolchains/.python-version` | Linux 容器、macOS 安装包测试与发布说明提取；容器基于 Debian trixie，构建时会核对其 Python 主次版本 |

升级任一工具时修改对应文件，Rust 升级还需确认 `cargo clippy --workspace --all-targets -- -D warnings` 通过。

## 分工：哪些在 Docker 里，哪些在 Windows 本机

| 在哪里 | 命令 | 产出 / 用途 |
|---|---|---|
| Windows 本机 | `scripts\build.ps1`、`scripts\package.ps1`（见下文） | `bin\WordGit.dll`、`bin\wordgit.exe`、`dist\WordGit-<版本>-Setup.exe` 与 `-windows.zip`，装到本机 Word / WPS 实测 |
| Linux 开发容器 | `scripts\dev.ps1 check`（Windows）或 `scripts/dev.sh check`（Linux/macOS） | 编码检查、界面生成文件检查、WPS 加载项脚本检查、clippy、内核测试、Linux 安装包安装/升级/卸载测试，与 CI 的 `linux` 任务完全相同 |
| Linux 开发容器 | `scripts\dev.ps1 package` | `dist/WordGit-<版本>-linux-x86_64.tar.gz`（musl 静态版，与发布流程相同） |
| Linux WPS 容器 | 见 [docker/wps-linux/README.md](../docker/wps-linux/README.md) | 在 Linux WPS 文字中端到端实测 |
| macOS 本机 | 见 [MACOS.md](MACOS.md) | macOS 安装包 |

Word 加载项依赖 Windows 自带的 .NET Framework 编译器和桌面版 Word，内核 `wordgit.exe` 需要 MSVC 工具链，这些只能在 Windows 本机构建和测试。

### Linux 开发容器

从 Windows 挂载源码到 Linux 容器时，Git 按 `.gitattributes` 将桌面入口、systemd 单元、`PKGBUILD` 和 RPM 的 `.spec` 文件检出为 LF。已有工作区可用 `git ls-files --eol desktop/linux packaging/linux` 确认这些文件显示 `w/lf`。

需要 Docker（Windows 上为 Docker Desktop 的 Linux 容器模式）。镜像由 `docker/dev/Dockerfile` 在本地构建，不推送到任何镜像仓库；标签取自 Dockerfile 与三个版本文件的哈希，版本文件一改，下次运行自动重建并清理旧镜像。

```powershell
.\scripts\dev.ps1 check                         # 与 CI 相同的 Linux 检查
.\scripts\dev.ps1 cargo test -p wordgit-core    # 在容器中运行任意命令
.\scripts\dev.ps1                               # 进入容器 shell
```

源码以 `/work` 挂载进容器；构建产物、crate 缓存放在名为 `wordgit-dev-cache` 的 Docker 卷中，不会与 Windows 本机的 `target\` 混用。需要清空缓存时运行 `docker volume rm wordgit-dev-cache`。

国内网络构建镜像较慢时，可在运行前设置下载镜像（只影响下载来源，不影响版本）：

```powershell
$env:WORDGIT_APT_MIRROR = 'https://mirrors.huaweicloud.com'
$env:WORDGIT_NODE_MIRROR = 'https://registry.npmmirror.com/-/binary/node'
$env:WORDGIT_DOCKER_REGISTRY = '<Docker Hub 镜像地址>/library/'   # 可选，基础镜像前缀
```

普通用户应使用预编译发布包。以下步骤供开发者使用，PowerShell 5.1 或 PowerShell 7 均可。

## 构建

在项目根目录打开 PowerShell：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1 -Test -UiTest
```

输出界面插件 `bin/WordGit.dll` 和内核 `bin/wordgit.exe`。脚本先用系统 .NET Framework 编译器（C# 5）编译界面，不下载 NuGet 依赖，再用 `cargo build --release -p wordgit` 编译内核并复制过来；只想重编界面时加 `-NoRust`。

每个 C# 测试程序都由 `addins/word/` 全部源码、`tests/TestSupport.cs` 共享辅助与对应的测试文件一起编译。辅助方法会自行拉起一个临时内核（`WORDGIT_SERVICE_EXE` 指向 `bin/wordgit.exe`，数据目录用临时的 `WORDGIT_HOME`），测试因此走与插件相同的本地服务接口，不另设仅供测试的内存路径。请求的测试程序会全部运行，结束后汇总列出失败项。

| 参数 | 测试 | 需要 |
| --- | --- | --- |
| `-Test` | UpdatesSmoke（更新检查） | — |
| `-UiTest` | UiSmoke（功能区、对话框、侧栏布局与交互） | 桌面会话。使用 `-NoRust` 时需已有 `bin/wordgit.exe` 或设置 `WORDGIT_SERVICE_EXE` |
| `-PaneTest` | PaneProbe（侧栏首帧先于读取、空历史状态行不折行） | 桌面会话 |
| `-KernelTest` | KernelSmoke（经内核完成提交、预览、恢复、分支合并与多版本合并） | 桌面版 Word |
| `cargo test --workspace --release` | 内核单元与集成测试（存储格式、分支、返稿冲突、崩溃恢复、双客户端远程、服务安全） | Rust 工具链 |

GitHub Actions 在每次推送和 PR 时运行 `-Test`、`-UiTest` 并生成发布包，Linux 部分通过 `scripts/dev.sh check` 在同一个开发容器中检查，Windows 与 macOS 另在本机运行内核测试（`.github/workflows/ci.yml`）；CodeQL 每周及推送时扫描 C# 源码与工作流。

真机测试会自己启动隐藏的 Word 实例，新建独立测试文档与会话：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\build.ps1 -KernelTest
```

## 从源码安装

构建完成、保存并关闭 Word 后：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\install.ps1
```

只检查环境和文件：

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\install.ps1 -CheckOnly
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\install.ps1 -Plan
```

-CheckOnly 与 -Plan 均不安装；后者输出 JSON 形式的安装计划。

## 生成发布包

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\scripts\package.ps1 -Test
```

也可增加 -KernelTest，执行 Word 真机的提交、预览、恢复与合并测试。打包前会核对 README 与 docs/RELEASING.md 中的版本号是否与插件一致。发布文件位于 dist/：

- WordGit-版本-Setup.exe：内嵌预编译插件、内核与安装文件的独立安装维护程序。
- WordGit-版本-windows.zip：含相同安装程序、脚本、文档、预编译 DLL 与 `addin-wps/`。
- SHA256SUMS.txt：EXE 和 ZIP 的 SHA-256。

-Test 验证核心历史、混合存储格式、双客户端本地远程同步、界面、内嵌资源、Windows PowerShell 5.1、安装与升级的数据保留及卸载。Git for Windows 的远程辅助进程需要正常 Windows 进程权限，受限沙箱可能阻止运行。安装测试使用隔离目录和临时注册表子项，不卸载当前用户正在使用的插件。

## 存储与注册

运行时源码分两层：`crates/wordgit-core` 是版本历史内核（Git 对象、分块快照、分支、返稿合并、远程同步、整理与崩溃恢复），`crates/wordgit` 把它包成本地 HTTP 服务并负责安装；`addins/word/` 只剩 Word 界面、Word COM 与 `ServiceClient`/`ServiceModels` 两个适配层，`addins/wps/` 是 WPS 的 JS 加载项，安装维护程序位于 `addins/installer/Setup.cs`。Word 侧采用 .NET Framework COM 接口，无 VSTO 依赖。

Word 加载项（`addins/word/`）的结构：

- `AddIn.cs` 的 `Connect` 只是 COM 入口：GUID、ProgID、DispId 与 Ribbon 回调名保持不变（没有按钮的 `OnMergeReview`/DispId 7 与 `OnCheckUpdates`/DispId 14 已删除，「数据目录」的 `OnDataDirectory`/DispId 21 由「设置」的 `OnSettings`/DispId 26 取代，编号不复用），回调转给下列类；它们共享一个 `AddInContext`（Word 对象、侧栏、操作跟踪、`Guard`/`RunInBackground`/`EnsureIdle`/`RefreshPane` 等），不用静态全局量。
- `RibbonView`（标记与选项卡回调，标记本身在 `RibbonDefinition`，由 `shared/ribbon.json` 生成的 `RibbonMarkup.g.cs` 提供）、`HistoryPaneHost`（每个窗口的提交图侧栏及其按钮动作）、`VersionWorkflow`（提交、版本选择、预览 / 对比 / 另存 / 恢复、改动摘要、分支新建 / 切换 / 删除）、`MergeCoordinator`（分支合并、两版合并、协作拉取、返稿合并、完成合并）、`RemoteWorkflow`（关联 / 克隆 / 获取 / 拉取 / 推送与项目）。
- 所有内核请求都经 `ServiceClient` 的类型化方法，响应解析为 `ServiceModels.cs` 等处的模型（`X.From(...)`）；`ServiceClient` 之外不再直接调用 `Call`/`Args`。
- 提交图只绘制内核返回的 `graph`（`CommitHistory` = `history` + `GraphRow`），C# 不再计算车道布局。
- 只有一条 Word 路径：WPS 只用 `addins/wps/` 的 JS 加载项，安装程序会清除早期注册给 WPS 的 COM 加载项，C# 中不再有 WPS 宿主分支。
- 界面测试（`tests/UiSmoke.cs` 等）按控件 `Name` 查找控件、通过 internal 成员驱动，不依赖中文文案，也不反射私有成员。

服务只监听 `127.0.0.1`，端口与 48 位十六进制口令写在 `%LOCALAPPDATA%\WordGit\service.json`（退出即删除）。除 `/api/v1/ping` 外所有请求都要带 `x-wordgit-token`，并校验 `Host` 与 `Origin`，因此浏览器页面无法借用本机服务。加载项启动时读取该文件；口令对不上会提示重启编辑器。

WordGit.Connect 和 WordGit.HistoryPane 注册到当前用户的 COM 类和 Word 加载项项下，安装器根据 WINWORD.EXE 的实际架构选择 32/64 位注册表视图。CLSID 与 ProgID 同时写在源码属性和 scripts/install.ps1 开头的变量中，安装测试会核对两者一致。卸载不处理历史仓库或审阅稿。内核用 `HKCU\...\Run` 的 `WordGit` 值登录自启，WPS 加载项由 `wordgit install --addin` 写入 `jsaddons` 与 `publish.xml`。

所有 git.exe 调用都在 `crates/wordgit-core/src/git.rs`：清除继承的 GIT_* 环境变量、屏蔽全局与系统配置（网络操作除外，以使用用户的凭据和代理）、`core.longpaths`、`core.fsync=committed`，并支持超时取消与整棵进程树结束。新增 Git 调用时不要绕过它直接启动进程。网络操作只按“无输出”计时（180 秒）；Windows 上若进程树里正运行凭据管理器或 askpass（用户在登录窗口或浏览器中登录），暂停这项计时，单次操作累计等待登录最长 15 分钟。

Git 的查找顺序（`Git::locate`）：`WORDGIT_GIT` → 2.46 及以上的系统 Git → WordGit 下载的 MinGit（`<数据根目录>\git\<版本>`）→ 更旧的系统 Git。MinGit 的版本、文件名、SHA-256 和下载源固定在 `scripts/toolchains/mingit.json`，编译时嵌入内核；升级 MinGit 时只改这个文件（哈希取自 Git for Windows 发布页）。`crates/wordgit-core/src/mingit.rs` 依次尝试华为云、npmmirror、GitHub，下载用系统 WinHTTP（沿用系统代理与证书），每个来源都必须得到同一个哈希；解压到 `.staging-*`、写入完成标记后再改名到版本目录，旧版本在不再占用时删除。入口有三个：`wordgit.exe git install [--archive ZIP]`（安装脚本调用）、服务接口 `git/install`（Word 的“安装 / 修复 Git”和 WPS 的提示），以及卸载时 `install.ps1` 删除 `git` 目录。

替换用户的当前稿只能走两段式：加载项先调用 `branch/switch`、`version/restore`、`merge/finish` 或 `remote/pull` 拿到计划（计划持有该文档的锁，10 分钟过期），关掉文档后调用 `plan/apply`；内核 `review::replace_working_copy` 先写 journal 意图、再用备份替换，失败时回滚，Word 中途退出后启动时按 journal 恢复。放弃计划必须调用 `plan/cancel`，否则文档会被锁住。Word 线程上的异步入口在第一次 await 前调用 `UiThread.EnsureContext()`。

仓库支持整包 document.docx、wordgit.meta 拆包格式、wordgit.snapshot 原始字节分块格式，读取实现只在 `crates/wordgit-core`。三种格式必须持续保留读取测试（`reads_retired_storage_formats`）；更换存储格式前，应验证真实旧仓库、混合格式、压缩前后取回，以及分支与提交关系。

不要将用户 DOCX、repositories、sessions、恢复文件或本机环境信息放入发布包。

## 界面视图模型（内核 → 界面）

Word（`addins/word/`）与 WPS（`addins/wps/`）两套界面只负责渲染：错误分类、状态文案、色调和提示都由内核给出，实现在 `crates/wordgit/src/hints.rs`（错误码与排查建议）和 `crates/wordgit/src/views.rs`（文案），文字取自 `shared/i18n/<语言>/kernel.json`，随设置的界面语言输出（下文示例为中文）。下表字段均为新增，原有字段保持不变。只有依赖编辑器对象模型的状态（文档是否已保存、Word 进程内的修订与批注）留在界面判断。

色调 `tone` 取值：`normal`、`muted`、`accent`、`clean`、`dirty`、`warning`、`error`，由界面映射到主题色（C# `StatusTone`/`PaneTheme`，WPS 的 CSS 类）。一行文案统一为 `{ "label", "tone", "tooltip" }`。

### 错误码与排查建议

所有错误响应为 `{ "error", "kind", "code", "hint" }`：`kind` 不变（`invalid`/`data`/`timeout`/`cancelled`/`io`/`request`/`forbidden`），`code` 是稳定的机器码，`hint` 是当前语言的排查建议或 `null`。界面显示 `error`，`hint` 非空时追加“排查建议：”+`hint`。内核先按错误变体与来源分类（取消、登录等待超时、Windows 共享冲突 32/33、权限拒绝、远程 Git 失败只看 Git 输出），再按文本规则匹配，最后退回 `kind`。

| `code` | 含义 | 有 `hint` |
|---|---|---|
| `file_locked` | 文档被其他程序占用、拒绝访问 | 是 |
| `cloud_document` | 云文档、URL 路径、OneDrive/SharePoint | 是 |
| `git_missing` | 找不到 Git（Windows 提示自动下载 MinGit，其他系统提示用包管理器安装） | 是 |
| `login_timeout` | 等待 Git 登录超过 15 分钟 | 是 |
| `auth_failed` | 远程认证失败（401/403、凭据、SSH 公钥） | 是 |
| `push_rejected` | 推送被拒绝（远程有新版本） | 是 |
| `timeout` | 其他超时 | 是 |
| `network` | 网络、代理、证书、无法解析主机 | 是 |
| `remote_failed` | 其他远程 Git 失败（消息已含说明） | 否 |
| `busy` | 另一处 WordGit 正在处理、正在迁移数据目录 | 否 |
| `stale` | 分支或历史已变化，需刷新后重试 | 否 |
| `cancelled` | 用户取消 | 否 |
| `request` / `forbidden` / `unauthorized` | 请求格式错误 / Host 或 Origin 不符 / 口令错误 | 否 |
| `invalid` / `data` / `io` | 未命中规则时退回 `kind` | 否 |

`POST /api/v1/ui/hint`，请求 `{ "message": "..." }`，返回 `{ "code", "hint" }`，用同一张规则表分类界面自身产生的错误（COM 共享冲突、OneDrive 路径、`HttpRequestException`、AI 接口的 `Failed to fetch` 等）；未命中时 `code` 为 `unknown`。命令行 `wordgit call ui/hint '{"message":"..."}'` 同样可用。

替换：C# `Diagnostics.ActionableHint`、`Diagnostics.FormatUserError`（改用 `ServiceClient` 解析出的 `code`/`hint`，客户端异常调用 `ui/hint`）、`GitSetup.IsMissingGit`（改判 `code == "git_missing"`）；JS `core.js` 的 `WG.errorHint`、`WG.formatError`（`WG.call` 抛出的错误带上 `code`/`hint`）、`flows.js` 的 `WG.isMissingGit`。唯一保留在界面的规则是“连不上内核”：此时内核无法应答，C# 仍匹配“无法连接 WordGit 内核 / 内核没有运行 / 内核响应超时”提示重开 Word，WPS 仍对 `WG.serviceMissing()` 提示重启 WPS 或重新安装。

### 文档状态（`status`）

编辑器提交时，将打开提交窗口时读到的 `status.head` 原样传给 `commit.expectedHead`。显式传入 `null` 表示当时还没有提交。若其他客户端已经先行提交，内核返回 `stale`，请刷新后再确认。省略该字段时，内核以收到请求时的版本为准。传入 `expectedBranch` 时还会核对当前分支。

完整响应新增 `workingView`、`view`，`project` 新增 `name`（项目文件夹名，替换 `flows.js` 的 `WG.projectName` 与 C# `ProjectInfo.Name`）：

```json
"workingView": {
  "saved":   { "label": "与最新提交一致", "tone": "clean", "tooltip": "与最新提交一致" },
  "unsaved": { "label": "有未保存修改",   "tone": "dirty", "tooltip": "有未保存修改" }
},
"view": {
  "pendingMerge": false,
  "branch": { "label": "当前分支  main", "tone": "normal", "tooltip": "当前分支  main" },
  "remote": { "label": "项目「论文」 · origin/main · 领先 1 / 落后 0", "tone": "normal",
              "tooltip": "项目内所有稿件共用这个远程仓库。\n<url>\norigin/main · 领先 1 / 落后 0\n同步数量以最近一次获取为准。" },
  "commit": { "label": "提交版本", "tooltip": "保存当前文档，并提交到当前分支。" },
  "commitDialog": { "title": "提交到「论文.docx」 · main", "defaultMessage": "", "ok": "提交" },
  "branchFilter": [ { "value": "", "label": "全部分支" }, { "value": "main", "label": "main" },
                    { "value": "refs/remotes/origin/main", "label": "远程 origin/main" } ]
}
```

- `workingView` 的唯一界面规则：编辑器报告文档未保存时显示 `unsaved`，否则显示 `saved`。`saved` 依次为：待完成的合并稿“合并审阅稿”(dirty)、`noCommit`“尚无提交”(muted)、`clean`“与最新提交一致”(clean)，其余（`changed`、`review`）“有未提交修改”(dirty)。`workingOnly: true` 的轻量请求也返回 `workingView`。“未打开文档”“正在检查修改…”“无法读取文档状态 / 暂无法读取修改状态”(error) 属于请求前后的界面状态，仍由界面显示。
- 合并稿（`view.pendingMerge` 为 true）时：`branch` 为“合入分支  <目标分支>”，`commit` 为“完成合并 / 处理完剩余修订后，确认并提交合并结果。”。`commitDialog` 是点“完成合并”时的对话框：分支合并与返稿合并（经 `merge/finish` 写回原稿）为 `{ "title": "确认合并到「<分支>」", "defaultMessage": "合并分支 <来源>"（远程分支显示为 origin/x）或 "合并返稿", "ok": "完成合并" }`；两版合并为 `{ "title": "完成合并到「<原稿文件名>」 · <分支>", "defaultMessage": "合并审阅稿", "ok": "完成合并" }`。
- `view.switchDialog`：切换分支时当前稿有未提交修改，先问 `confirm`（“当前稿有未提交的修改。是否先提交到「main」再切换？”），再以 `title`（“切换前提交到「main」”）、`defaultMessage`（“切换前保存当前稿”）、`ok`（“提交”）打开提交对话框。
- 临时预览或比较稿（`session: true`）只返回 `workingView`（两种状态都是“临时预览或比较稿”，muted）与 `view: { "pendingMerge": false, "branch": { "label": "当前分支  —", ... } }`。
- 未关联远程时 `remote` 为 `{ "label": "尚未关联远程仓库", "tone": "muted", "tooltip": "尚未关联远程仓库" }`（有项目时前缀“项目「名」 · ”，提示首行同上）。

替换：C# `HistoryPane.UpdateWorkingState` 的 switch、`HistoryPane` 加载后设置 `branch.Text`/`remoteStatus`/`commit.Text`/过滤列表的代码、`ServiceModels.RemoteState.Caption`（内核早已返回 `remote.caption`）、`AddIn` 提交时拼接的对话框标题与默认说明、`VersionWorkflow.SwitchBranch` 与 `MergeCoordinator.FinishWorkingCopyMerge` 拼接的对话框；JS `pane.js` 的 `showStatus`、`showBranches`、`updateButtons` 中的提交按钮文案、`flows.js` 的 `WG.commit` 对话框标题与默认值、`WG.switchBranch` 的确认与提交对话框、`WG.finishMerge` 的标题与默认说明。

### 服务信息与 Git（`info`、`git/status`）

- `info.logDirectory`：内核日志目录（`<数据根目录>/logs`）。替换 C# `Diagnostics.OpenLogDirectory` 自行拼的路径（内核未运行时仍退回加载项自己的日志目录）与 WPS `about.html` 用 `home + /logs` 推出的路径。
- `git/status` 与 `info.git` 新增 `sourceLabel`（“系统已安装 / WordGit 下载的 MinGit / WORDGIT_GIT 指定”）、`describe`（“2.47.1（系统已安装）”，未找到时“未找到（可下载 MinGit x）”，只有 Windows 有括号部分）、`summary`（“当前 Git：<describe>”）。替换 C# `GitInfo.SourceLabel`/`Describe()`；C# 关于窗口的「安装 / 修复 Git」与 WPS `WG.offerGit`（从「关于」打开时）都以 `summary` 开头，两边诊断信息的 Git 行用 `describe`。

### 变更摘要（`version/diff-summary`）

新增 `view: { "title": "WordGit · 变更摘要", "heading": "<文件名> · 提交 <短号>"（不带 revision 时为“<文件名> · 当前稿”）, "subtitle": "建议标题：<suggestedSubject>"（无建议时“无实质内容差异”）, "text": diffText（为空时“没有检测到改动。”） }`。替换 C# `VersionWorkflow.ShowDiffSummary` 与 `DiffSummaryDialog` 拼的标题与副标题，JS `flows.js` 的 `WG.diffSummary`。

### 可删除分支（`branch/deletable`）

新增 `items[]`：`{ "name", "shortId", "confirm": "删除已合入「main」的分支「x」？\n最后一次提交  1a2b3c4d。" }`。替换 C# `VersionWorkflow.DeleteBranch` 在提交列表里按 `ReferenceText.Label` 找分支尖端的代码（`ReferenceText.Label` 已删除）；WPS 的删除确认因此也会显示最后一次提交。

### 版本条目（`status`、`history` 的 `history[]`）

每个条目新增 `shortId`（前 8 位）、`dateText`（本机时区作者时间 `yyyy-MM-dd HH:mm`，由 Git `format-local` 生成，界面不再换算时区）、`label`（`shortId · dateText · subject`，版本选择列表）、`meta`（`shortId · author · dateText`，提交图第二行）。原 `date` 仍是 ISO 8601，详情里需要秒和时区时（C# `Dialogs` 详情的 `yyyy-MM-dd HH:mm:ss zzz`）继续用它。

替换：JS `flows.js` 的 `revisionChoices`、`graph.js` 中的 `meta`、`pick.html` 的短号；C# `ImportReviewDialog` 的 `BasisPicker` 文本（与 `label` 完全一致）、`HistoryPane.Metadata`（侧栏原用 `MM-dd HH:mm` 与双空格分隔，统一为 `meta`）、`Dialogs` 的哈希与时间列（`shortId`、`dateText`）、`Revision.ToString`。

提交图布局早已由内核返回：`graph[i]` 与 `history[i]` 一一对应，形如 `{ "node", "node_color", "columns", "is_head", "edges": [ { "from", "to", "color", "start", "end" } ] }`（注意是 snake_case）。`node`、`from`、`to` 为车道序号，`columns` 为本行车道数，`color`/`node_color` 为颜色序号（界面按自身调色板取模），`start`/`end` 为半行单位的纵向锚点（0 行顶、1 行中即节点、2 行底）。分支筛选后调用 `history` 得到同样的 `history` 与 `graph`。C# 已改为只绘制这份布局（`CommitHistory`/`GraphRow.From`），原 `CommitGraph.Layout` 已删除。

### 项目管理器（`workspace/list`）

- 带 `gitState` 的 `.docx` 条目新增 `view: { "badge", "tone", "tooltip" }`。`badge` 为空格连接的“●”（changed）/“未提交”（untracked）/“尚无提交”（noCommit）、“↑n”、“↓n”，为空字符串时不显示；`tone`：changed 为 dirty，untracked/noCommit 为 muted，其余 normal；`tooltip` 为路径加“状态：有未提交修改 / 尚未纳入版本 / 尚无提交 / 与最新提交一致”及“领先远程 n 个版本”“落后远程 n 个版本”各一行。
- `project` 新增 `view`：`label` 为“WordGit 项目 · 已关联远程 / 仅本地”，有失联稿件时再加“ · n 份待关联”；`tone` 有失联为 warning，否则 accent；`tooltip` 为“项目目录：<root>”，有远程时再加一行“远程：<url>”。
- 替换：C# `WorkspacePane.EntryNode` 的状态分支与 `WorkspacePane` 设置 `projectStatus` 的代码；JS `workspace.html` 的 `fileRow` 状态分支与 `updateProjectBar`。按钮文字“项目概览”、文件夹节点提示等纯界面文本不变。

### 项目概览（`project/status`、`create`、`relink`、`fetch`、`push`、`receive` 的 `project`）

- `project.view`：`{ "name", "title": "WordGit · 项目「name」", "folder": "项目文件夹：<root>", "remote": "远程仓库：<url>" 或 "远程仓库：尚未关联（在任一稿件中点击「关联仓库」，项目内所有稿件共用）", "untracked": <行> }`，`untracked` 用于 `project.untracked` 中每个路径。
- `files[].view` 与 `incoming[].view` 为一行 `{ "local", "remote", "state", "tone" }`：`local` 为“与最新提交一致 / 有未提交修改 / 文件不在原位置 / 尚无提交”；`remote` 为“尚未推送 / 没有共同历史 / 已同步 / 领先 a / 落后 b”，项目未关联远程或稿件尚无提交时为 `null`（C# 表格列显示“—”）；`state` 是单行合并文本（`local · remote`）；文件不在原位置为 warning。协作者新增的稿件 `local` 为“尚未获取 / 同名文件已存在”，`remote` 为“协作者新增”，`state` 为“协作者新增 · <local>”，muted；未提交稿件为“尚未提交”，muted。
- 替换：C# `ProjectDialog.WorkingText`、`ProjectDialog.RemoteText`、`ForProject` 中的标题、两行说明与各列文本；JS `project.html` 的 `workingText`、`remoteText`、摘要与各行状态，`flows.js` 打开概览时拼接的对话框标题。

### 协作冲突（`merge/collaboration`）

`conflicts[]` 新增 `title`（“WordGit · 处理冲突 i / n”）与 `heading`（原文为空时“双方修改了同一处。请选择这一处要保留的版本。”，否则“双方修改了同一处 · 原文「…」”，原文空白折叠为单个空格、超过 60 个字符截断加“…”）。替换 C# `CollaborationReview.Choose` 的窗口标题与 `Preview`，JS `core.js` 的对话框标题与 `conflict.html` 的标题拼接。

### WPS 加载项的使用位置

| 字段 | 使用者（`addins/wps/`） |
|---|---|
| 错误 `code`/`hint`、`ui/hint` | `core.js` 的 `WG.call`（错误对象带 `kind`/`code`/`hint`）、`WG.errorDetails`/`WG.formatError`（异步；无 `code` 的客户端错误以 1.5 秒超时调用 `ui/hint`）；`flows.js` 的 `WG.isMissingGit`。“连不上内核”由 `WG.serviceMissing()` 本地给出 `code: "unreachable"` 与提示 |
| `workingView`、`view.branch`/`remote`/`commit`/`branchFilter`/`pendingMerge` | `pane.js` 的 `showStatus`、`showBranches`、`updateButtons`；`tone` 映射到 `state-clean`/`state-dirty`/`state-error` 与 `#remoteCaption.linked` |
| `view.commitDialog`、`view.switchDialog` | `flows.js` 的 `WG.commit`、`WG.finishMerge`、`WG.switchBranch` |
| `info.logDirectory`、`git/status` 的 `summary`/`describe` | `about.html` 的「打开日志目录」，`flows.js` 的 `WG.offerGit`，`core.js` 的 `WG.buildDiagnosticReport` |
| `version/diff-summary` 的 `view` | `flows.js` 的 `WG.diffSummary`（`summary.html`） |
| `branch/deletable` 的 `items[].confirm` | `flows.js` 的 `WG.deleteBranch` |
| `history[]` 的 `label`/`meta`/`shortId` | `flows.js` 的 `revisionChoices`（`import.html`）与新建分支 / 变更摘要标题，`graph.js` 第二行，`pick.html` 详情 |
| `project.name`、`project.view`（`project/*`） | `flows.js` 的关联仓库对话框与概览标题，`project.html` 的摘要两行与各行 `view.state`（`tone`：muted→`.other`，warning→`.missing`） |
| `workspace/list` 的 `entries[].view`、`project.view` | `workspace.html` 的 `fileRow`、`updateProjectBar` |
| `conflicts[].title`/`heading` | `core.js` 的 `WG.buildCollaborationReview`、`conflict.html` |

`addins/wps/test/e2e.js` 在真实 WPS 中逐项核对上述字段。

### 统一时的取舍

两边不一致处按下列结论统一：排查建议取 C# 措辞（占用提示含“预览窗格”，云文档提示含 OneDrive“始终保留在此设备上”）；Git 缺失提示改为两边都适用的“重新执行操作并选择「自动下载」”，非 Windows 提示用包管理器安装；文本规则把云文档规则移到网络规则之后，避免远程错误里的 `https://` 被误判为云文档；“尚无提交”的文件提示补上 C# 有而 WPS 缺的“状态：尚无提交”；项目远程列未关联时为 `null`（WPS 原为空串，C# 为“—”）；合并稿的工作状态采用 WPS 的“合并审阅稿”（C# 原显示“有未提交修改”）；侧栏远程提示合并两边内容（地址、同步说明与“同步数量以最近一次获取为准。”）；分支筛选的远程分支采用 WPS 的“远程 origin/x”（C# 原显示完整引用名）；版本时间统一为 `yyyy-MM-dd HH:mm`。

界面仍自行处理的显示：依赖编辑器对象模型的批注 / 修订列表与“已接受，定位下一条”等审阅状态，文档保存与只读判断，加载中、未打开文档等请求外状态，主题色与图标，以及“连不上内核”的提示。

### Word 加载项的读取位置

`ServiceModels.cs` 把上述字段读成 `ViewLine`（`label`/`tone`/`tooltip`）、`WorkingView`、`StatusView`（含 `BranchOption`、`CommitDialogView`）、`ProjectRowView` 与 `ProjectOverview.Texts`；`PaneTheme.ToneInk` 是 `tone` 到主题色的唯一映射（`warning` 与 `dirty` 同色），`ProjectDialog` 不随主题，`warning`/`muted` 用原来的系统色。

- 错误：`ServiceException.FromResponse` 读 `code`/`hint`；`Diagnostics.FormatUserError` 沿异常链取内核 `hint`，客户端异常经 `ServiceClient.TryHint`（`ui/hint`，2 秒超时，不启动内核）分类，发送“类型全名: 消息”及内层异常，Windows 共享 / 锁冲突（HRESULT 0x80070020/21）另附 “sharing violation”；只有“连不上内核”在 `Diagnostics.KernelUnreachableHint` 本地给出。`GitSetup.IsMissingGit` 只看 `code == "git_missing"`。
- 侧栏：`HistoryPaneHost` 把 `status.view`/`workingView` 交给 `HistoryPaneData.View`/`Working`；`HistoryPane` 显示 `view.branch`、`view.remote`、`view.commit` 与 `view.branchFilter`，`UpdateWorkingState` 按 Word 的 `Saved` 选 `saved`/`unsaved`（未保存时直接用上次的文案，不读文件），`WorkingCopy` 缓存 `workingOnly` 的 `WorkingView`。是否显示同步按钮仍看 `remote.url`。
- 版本：提交图第二行与提示用 `meta`，`HistoryDialog` 的哈希、时间列用 `shortId`、`dateText`，分支视图用 `view.branchFilter`；`ImportReviewDialog` 用 `label`；详情里的秒级时间仍用 `date`。
- 提交：`VersionWorkflow.CommitCurrent` 用 `view.commitDialog` 的标题、默认说明与按钮文字（合并稿经 `MergeCoordinator.FinishWorkingCopyMerge` 同样使用），完成后显示提交结果的 `message`；切换分支前的确认与提交对话框用 `view.switchDialog`（`StatusView.SwitchDialog`，`CommitDialogView.Confirm`）。
- 服务信息与 Git：`ServiceInfo.LogDirectory`、`GitInfo.Describe`/`Summary`；`Diagnostics.LogDirectory()` 先用运行中内核报告的目录。
- 变更摘要：`DiffSummary.Title`/`Heading`/`Subtitle`/`Text`（`view`），`DiffSummaryDialog` 只渲染。
- 删除分支：`ServiceClient.DeletableBranches` 返回 `DeletableBranch`（`Name`、`ShortId`、`Confirm`）。
- 项目管理器与项目概览：`WorkspacePane` 用条目的 `view.badge/tone/tooltip` 与 `project.view`；`ProjectDialog` 用 `project.view` 与各行 `view.local/remote`（`remote` 为 `null` 显示“—”），各行提示为 `state`。
- 协作冲突：`CollaborationReview.ConflictForm` 用 `title`、`heading`。

仍由 C# 拼接、不进契约的文字：`HistoryDialog` 说明列的“[引用]  标题”、详情里的父提交短号与秒级时间。WPS 没有这个版本浏览窗口（`pick.html` 只显示 `shortId · author` 与提交说明），不存在两边重复，放进内核只会让每条历史多带两个字段。

## 共用界面定义（功能区与多语言文字）

功能区结构只有一份定义，所有界面文字按语言放在 `shared/i18n/<语言>/` 下的资源文件中（`zh-CN` 为基准语言，现有 `en`），生成器 `scripts/generate-ui.js`（Node.js，无依赖）从它们生成代码，生成结果随源码提交：

| 定义 | 生成 / 使用 | 使用者 |
|---|---|---|
| `shared/ribbon.json`：选项卡、分组、按钮（顺序、`id`、`size`、Word 的 `onAction`/`getEnabled`、WPS 的 `icon`/`action`） | `addins/word/RibbonMarkup.g.cs`（每种语言一份标记）、`addins/wps/ribbon.xml`（基准语言）与 `addins/wps/ribbon.<语言>.xml`、`addins/wps/js/ribbon-buttons.js` | `RibbonDefinition.Markup()`（按 `UiLanguage` 取标记并替换 `{WordGitVersion}`）；WPS `ribbon.js` 按 `WG.ribbonButtons[id]` 调用 `WG[action]()`、取 `images/<icon>.svg` |
| `shared/i18n/<语言>/ui.json`：Word 与 WPS 的全部界面文字，扁平键 `分组.名称`，`{0}`、`{1}` 为占位符；功能区文字为 `ribbonGroup.<名称>`、`ribbon.<名称>`、`ribbonTip.<名称>`（`<名称>` 由 id 去掉 `WordGit` 前缀并首字母小写） | `addins/word/UiText.g.cs`（每种语言一张表）、`addins/wps/js/strings.js`（全部语言） | C# `UiText.CommonCancel`、`UiText.Format(UiText.BranchOnlyOne, branch)`；JS `WordGit.T("common.cancel")`、`WordGit.T("branch.onlyOne", branch)`；HTML 用 `data-text`、`data-text-title`、`data-text-placeholder`、`data-text-aria`，页面脚本开头调用 `WordGit.applyText()` |
| `shared/i18n/<语言>/kernel.json`：内核的全部文字，占位符为 `{名称}` | 编译时由 `crates/wordgit-core/src/i18n.rs` 嵌入 | Rust `t!("history.stale")`、`t!("projectCommit.committed", count = n)`、`t!("view.currentBranch", branch)`（`branch` 即 `branch = branch`） |

- **当前语言**：设置项 `language`（`auto` 或语言代码，见下文「设置」）保存在内核的 `settings.json`。`auto` 跟随系统界面语言：内核在 Windows 上用 `GetUserDefaultUILanguage`，其他系统读 `LC_ALL`/`LC_MESSAGES`/`LANG`；Word 加载项启动时直接读取 `settings.json`（功能区文字在内核启动前就要用），`auto` 时用 `CultureInfo.CurrentUICulture`（`addins/word/UiLanguage.cs`）；WPS 加载项在主页面启动时读取 `settings/get` 的 `effectiveLanguage`，经 `WordGit.setLanguage` 存入 `PluginStorage`，同一会话的页面都用它。不支持的语言回退到英文。`WORDGIT_LANGUAGE` 环境变量强制指定语言（测试用：`scripts/build.ps1` 的测试与 `crates/wordgit/tests/service.rs` 固定为 `zh-CN`；内核在未应用设置前默认用基准语言，单元测试因此稳定）。
- **切换语言**：改设置后内核立即切换；Word 的功能区与 WPS 的功能区在重启编辑器后生效（WPS 只在启动时读 `ribbon.xml`，内核在启动和改语言时把对应的 `ribbon.<语言>.xml` 复制成已安装加载项的 `ribbon.xml`，只处理 `wordgit-config.json` 的 `home` 与本数据根目录一致的安装），之后打开的对话框已经使用新语言。
- **加一个功能区按钮**：在 `shared/ribbon.json` 的分组里按顺序加一项，填好 Word 的 `onAction`（在 `IWordGitActions` 与 `Connect` 中加回调，DispId 取未用过的新号）和 WPS 的 `action`（`WordGit` 上的函数名）与 `icon`，在每种语言的 `ui.json` 加 `ribbon.<名称>` 与 `ribbonTip.<名称>`，运行 `node scripts/generate-ui.js`。标签里的 `\n` 是换行；中文四字标签在第二字后换行，二三字中文标签生成 Word 标记时自动用 U+2060 连接以免折行，WPS 保持原样；`{version}` 在 Word 中替换为版本号，在 WPS 中改用 `GetLabel` 回调。
- **加一条文字**：在 `shared/i18n/zh-CN/` 与其他语言目录的对应文件中加相同的键，运行生成器，然后引用。只有一边用的文字也放进 `ui.json`（不再留在源码里）。用运行时拼出的键（如 `revision.` + 类型）列在 `ui.json` 的 `$dynamic` 中；`kernel.json` 的 `$dynamic` 还可写以 `.` 结尾的前缀。
- **加一种语言**：新建 `shared/i18n/<语言代码>/`，放入与 `zh-CN` 键和占位符完全相同的 `ui.json` 与 `kernel.json`，在 `crates/wordgit-core/src/i18n.rs` 的 `LANGUAGES`/`SOURCES` 中登记，设置对话框（Word `SettingsDialog.NativeName`、WPS `settings.html`）补上该语言的自称。
- **检查**：`node scripts/generate-ui.js --check` 在生成文件过期、各语言的键或占位符不一致、JS/HTML 引用了不存在的键、内核用 `t!` 引用了不存在的键、表里有没人用的键、占位符写错时失败（普通生成模式下“没人用的键”和内核文件的问题只给警告，以便先加文字再写代码）。`scripts/build.ps1` 编译前执行（本机没有 Node.js 时警告跳过），`scripts/linux-tasks.sh check`（容器与 CI）必定执行；`cargo test` 另有 `i18n::tests::every_language_has_the_base_keys_and_placeholders`。`UiSmoke` 另外核对 Word 标记与 `addins/wps/ribbon.xml` 的 id、顺序和提示完全一致。
- 所有 WPS 页面在 `core.js` 之前加载 `js/strings.js`（`core.js` 加载时就用到文字），隐藏主页 `index.html` 还加载 `js/ribbon-buttons.js`。

迁移时两边措辞不同的按“对两种编辑器都成立”的写法统一（如功能区提示去掉“在 Word 中”、改用“修订合并稿”；对比按钮选两版时统一为“对比所选版本”）。

## 设置、提交署名、防丢提醒、批量提交与诊断包

Word 与 WPS 共用一份设置，由内核保存在 `<数据根目录>/settings.json`（与 `service.json` 同目录，数据目录不可用时也能读写；Unix 上权限为 0600），实现在 `crates/wordgit/src/settings.rs`。两个加载项都只通过服务接口读写，不再各自保存（旧版 Word 写在 `HKCU\Software\WordGit\AI` 与 `...\Updates\IncludeBeta`、WPS 写在 `PluginStorage` 的设置在首次读取时迁入内核并删除）。

| 接口 | 请求 | 响应 |
|---|---|---|
| `settings/get` | — | `{ language, theme, effectiveLanguage, languages, author: { name, email }, ai: { baseUrl, model, style, language, extraPrompt, hasApiKey }, updates: { beta, autoCheck }, reminder: { enabled, minutes, minMinutes, maxMinutes }, panes: { autoOpenWorkspace, autoOpenHistory, recentClosedLimit, minRecentClosedLimit, maxRecentClosedLimit }, secretProtection }` |
| `settings/set` | 任意子集：`{ reset?, language?, theme?, author?: { name?, email? }, ai?: { baseUrl?, model?, style?, language?, extraPrompt?, apiKey?, clear? }, updates?: { beta?, autoCheck? }, reminder?: { enabled?, minutes? }, panes?: { autoOpenWorkspace?, autoOpenHistory?, recentClosedLimit? } }`；`reset: true` 恢复全部默认值；`ai.apiKey` 为空串时删除密钥，省略则保留；`ai.clear` 先清空整个 AI 部分 | 同 `settings/get` |
| `settings/secret` | — | `{ apiKey }`，解密后的密钥，只在发 AI 请求前调用 |
| `storage/stats` | `{ document? }` | `{ dataDirectory, repositoriesBytes, repositoriesCount, sessionsBytes, sessionsCount, logsBytes, logsCount, totalBytes, summary, documentHistory }`，疑似替换时 `documentHistory.state` 为 `conflict` |
| `storage/bindings` | `{ action, document?, key?, token?, target? }` | `list` 返回 `rows`、`conflict`、`canStart` 和当前文档的 `token`。`detail` 用 `key` 读取分支与最近 100 条提交。`inherit`、`start`、`link` 校验文档和历史状态，`link` 另需所选记录的 `key`。同目录 DOCX 改名前调用 `beforeRename`，返回非空 `token` 时，改名成功后以原路径、`target` 和该令牌调用 `rename` |
| `storage/delete-document-history` | `{ document, confirmName, acknowledged }` | 仅永久删除当前独立文档的本地历史。身份待确认时拒绝操作 |
| `storage/clean-cache` | — | `{ removedCount, message, stats }`（仅清理非进行中合并的会话临时目录） |
| `diagnostics/export` | `{ report, clientLog?, client: "word"\|"wps", target? }` | `{ file, folder, entries }` |
| `workspace/rename` | `{ path, newName }` | `{ path, name, warning? }`。改名成功但无法确认 ODT 历史迁移成功时显示 `warning`，继续按返回的新路径更新工作区 |
| `workspace/migrate-history` | `{ from, to }` | `{ ok, warning? }`。编辑器已完成改名后调用。ODT 目标必须是已存在的普通文件，否则拒绝请求。原文件仍在或身份冲突时不迁移独立历史，`warning` 同上 |
| `project/commit` | `{ document \| folder, paths: [项目相对路径或绝对路径], message, author }` | `{ committed: [{ path, commit, branch }], unchanged: [{ path }], failed: [{ path, error }], message, project }` |

- **密钥**：`crates/wordgit-core/src/secret.rs` 在 Windows 上用 DPAPI（当前用户）加密，保存为 `dpapi:<base64>`；其他系统没有免依赖的统一密钥环，保存为 `plain:<base64>`，靠设置文件 0600 权限保护（`secretProtection` 为 `file`，界面显示对应的隐私说明）。`settings/get` 从不返回密钥。
- **提交署名**：设置了 `author.name`/`author.email` 时，服务在执行任何带 `author` 字段的请求前把它替换为 `姓名 <邮箱>`（姓名为空时沿用加载项发来的编辑器用户名）。`Git::command` 拆出邮箱写入 `GIT_AUTHOR_EMAIL`/`GIT_COMMITTER_EMAIL`，未设置时仍为 `wordgit@local.invalid`；`history::normalize_identity` 清理两部分。
- **防丢提醒**：`status`（完整与 `workingOnly`）接受 `unsaved: true`（编辑器有未保存修改），返回 `reminder`：当前稿有修改（或编辑器未保存）且距最近一次提交超过 `reminder.minutes` 时为一行 `{ label, tone: "warning", tooltip }`（如“距上次提交已 2 小时 5 分钟 · 建议提交”），否则为 `null`。Word 侧栏在文档名下显示（`HistoryPane.ShowReminder`，`WorkingCopy` 最多每 5 分钟重新询问一次，未保存时带 `unsaved`）；WPS 侧栏在工作状态行下显示（`pane.js` 的 `refreshWorking`）。
- **批量提交**：项目概览的「批量提交…」列出有修改、尚无提交的登记稿件和未纳入项目的 `.docx`，勾选并填写一条提交说明；加载项先保存其中在编辑器里有未保存修改的稿件，再调用 `project/commit`。内核对每份稿件执行与 `commit` 相同的检查（待完成的合并稿等会单独失败），一份失败不影响其他稿件。
- **诊断包**：`crates/wordgit/src/diagnostics.rs` 写出 zip（默认 `<数据根目录>/diagnostics/WordGit-diagnostics-<UTC 时间>.zip`）：`README.txt`、加载项报告 `report.txt`、`kernel.json`（版本、系统、Git、语言与设置摘要，不含密钥和署名内容）、`logs/`（内核日志末尾 512 KB 与轮转日志、加载项日志）。全部内容经 `diagnostics::scrub`：用户目录替换为 `~`、用户名替换为 `<user>`、服务口令与已保存的 API Key、`Bearer`/`x-wordgit-token` 值、`sk-`/`ghp_`/`glpat-` 等令牌、URL 中的用户信息都替换为 `[REDACTED]`。Word 在「设置 · 更新与诊断」和「关于」中导出并在资源管理器中定位文件；WPS 在设置页与关于页导出。
- **设置界面**：Word 为 `addins/word/SettingsDialog.cs`（左侧导航 5 页：常规与外观 / AI 摘要 / 存储与维护 / 更新与诊断 / 关于 WordGit；功能区 `WordGit` 组「设置」按钮，DispId 26，合并了原「关于」并取代了 DispId 21 的「数据目录」；提交对话框的「AI 设置」打开同一窗口的 AI 页；Word 功能区通过 `OnRibbonLoad`/`GetLabel`/`GetSupertip` + `IRibbonUI.Invalidate()` 与侧栏重建实现实时语言切换），读写经 `SharedSettings`；启动默认展开侧栏由 `StartupPaneOpener`（`addins/word/TaskPanes.cs`）在首个文档窗口就绪时触发；WPS 为 `addins/wps/ui/settings.html`（`WG.settings()`，通过 `GetLabel` + `app.ribbonUI.Invalidate()` 实时刷新功能区按钮与打开的侧栏标题）与 `WG.startup`。

## 官网与在线手册

官方网站与在线使用手册位于 `website/`，基于 VitePress 构建，线上地址为 [https://wordgit.cn/](https://wordgit.cn/)。

### 本地预览与构建

```powershell
cd website
npm install
npm run docs:dev     # 本地热更新预览（默认 http://localhost:5173/）
npm run docs:build   # 生产构建校验，产物输出至 website/.vitepress/dist/
```

### 自动发布流程

GitHub Actions 工作流 `.github/workflows/docs.yml` 负责自动校验与发布：

- **Pull Request**：修改 `website/**`、`.github/workflows/docs.yml` 或 `scripts/toolchains/.node-version` 时，自动执行 `npm ci` 与 `npm run docs:build` 检查构建与链接，不执行上线部署。
- **推送到 `dev` / `main`**：构建完成后自动发布到 GitHub Pages（`github-pages` 环境）。
- **手动触发**：可在仓库的 Actions → **Deploy Docs** 中点击 **Run workflow** 按需重新部署。
