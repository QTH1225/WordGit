# Microsoft Word for Mac（Office.js 任务窗格）

WordGit 在 macOS 上除 WPS 文字加载项外，还为 **Microsoft Word** 提供了一个 Office.js 任务窗格加载项（`addins/word-officejs/`，随内核二进制一起编译并在本地服务上托管）。Windows 的 COM 加载项与 WPS 加载项不受影响。

## 提供的能力

| 模块 | 功能 |
| --- | --- |
| 视图框架 | 单个任务窗格内提供「版本 / 项目 / 概览 / 审阅 / 设置」五个视图切换（Mac 版 Word 同一加载项只能停靠一个任务窗格，因此把左、右窗格和设置页合并到同一面板） |
| 提交与历史 | 提交版本（提交前自动保存文档）、提交图、提交历史搜索与分支筛选、勾选两条提交对比、对比最新提交 / 单条提交差异摘要、预览 / 导出 / 恢复任一历史版本（恢复前自动保存当前稿） |
| 分支 | 新建、切换、删除、合并分支；切换后按提示关闭并重开文档 |
| 远程仓库 | 关联 / 修改远程仓库，获取、拉取（快进或提示合并）、推送；支持本地路径远程（`WORDGIT_ALLOW_LOCAL_REMOTES=1`） |
| 项目侧栏 | 选择或输入文件夹（macOS 调用系统选择框，失败时可手动输入路径）；懒加载文件树、当前文档标记、修改/未提交/领先/落后徽标；新建文档、新建文件夹、重命名、复制、移到废纸篓；设为项目、项目概览入口、克隆仓库；最近打开列表（通过 `Word.Application.openDocument` 在 Word 中打开，需要 WordApi 1.6） |
| 项目概览 | 项目文档列表、已修改/未提交文档勾选批量提交、获取全部 / 推送全部、关联远程、接收远程新稿件、在 Finder 中显示 |
| 批注与修订 | 读取当前 Word 文档的批注（WordApi 1.4）和修订（WordApi 1.6），可按全部 / 批注 / 修订筛选；修订支持单条或全部接受 / 拒绝并自动保存文档，批注支持定位；Word 版本不支持时给出降级说明 |
| 设置 | 服务版本、系统、数据目录、日志目录、Git 信息；存储与缓存统计、清理缓存、删除本文档本地历史（需输入文件名并勾选确认，不改动 `.docx`）；探测并显示当前 Word 的批注 / 修订 / 直接打开文档能力 |
| 返稿审阅（M3） | 「导入返稿…」：选择审阅人返回的 `.docx`，用系统文件选择框上传到本地服务并归档原稿，再以「返稿为合并结果」写回当前稿；审阅人的修订（`w:ins`/`w:del`）与批注按原样保留，Word 显示修订标记 |
| 分支合并（M3） | 「合并分支…」：把其他分支合入当前分支，生成合并提交；快进或单边改动时直接合并，两边分叉后都有修改时按下方策略处理 |
| 文件身份恢复 | Word for Mac 保存文档时会重写文件（换 inode，可能补写 `w:rsidRoot`），内核的文件身份校验可能提示「此路径可能已换成另一份文档」。窗格会给出「仍是这份稿件，沿用原历史」按钮，一键重新绑定原历史后即可继续提交 |
| 后台能力 | 新增 `POST /api/v1/workspace/choose`：macOS 上由本地服务通过 `osascript` 弹出系统「选择文件夹 / 文件」对话框并返回 POSIX 路径，供任务窗格使用 |

### Word for Mac 的已知限制与处理方式

- **没有「比较文档」（Compare）接口**：Word for Mac 的 Office.js 不提供逐段比较并生成带修订合并稿的接口，因此：
  - 返稿合并（`merge/context` 的 `basisIsTarget` 路径）直接以**返稿整份内容**写回当前分支，并在新提交中保留与送审版本的父子关系；
  - 两边分叉后都有修改时，弹窗明确提示「以哪边为准」：
    - **采用分支内容**：整份使用来源分支，当前分支分叉后的改动不进入新版本（仍可在提交历史中找回）；
    - **保留当前内容**：不改文档，只把这次合并记入历史；
    - 需要逐段保留两边改动时：先「保留当前稿」合并，再「导出」来源版本为 `.docx`，把需要的段落复制进当前稿后提交。
- **写回后需重开文档**：合并 / 切换 / 恢复写回磁盘后，Word 中仍显示旧内容，需按横幅提示关闭文档（不保存）再重新打开。
- **功能区按钮**：`addins/word-officejs/manifest.xml` 已声明独立的 **WordGit** 自定义选项卡，包含六组共 20 个按钮，每个按钮都配有贴合功能的 Word 风格图标（`addins/word-officejs/ribbon-icons/`，16/32/80 px 三档，由 `scripts/make-word-ribbon-icons.py` 生成）。Office 功能区图标只接受 HTTPS，因此清单里的图标地址指向本 fork 的 GitHub Pages（`https://motawa-zeng.github.io/WordGit/addins/word-officejs/...`），本地服务仍保留 `/word-addin/ribbon-icons/` 供预览与离线检查：
  - 提交与审阅：提交版本、提交图、对比版本、返稿合并；
  - 分支：新建分支、切换分支、合并分支、删除分支；
  - 历史旧版：预览旧版、另存旧版、恢复旧版（定位到提交历史，选择具体版本后操作）；
  - 项目管理：项目侧栏、项目概览；
  - 远程协作：拉取、推送、获取、关联仓库、克隆仓库；
  - 设置：设置、清理缓存。
  每个按钮通过带 `?view=…&action=…` 的任务窗格地址打开对应视图或自动弹出对应操作。若 Word 里仍是旧清单，请把安装步骤暂存的清单复制到 Word 的 `wef` 目录（见下）。
- **Word 风格界面**：任务窗格采用 Word 蓝（`#2B579A`）、中性灰底、细分隔线与 4–6 px 小圆角；顶部「版本 / 项目 / 概览 / 审阅 / 设置」五个标签页带内联 SVG 图标与 Word 式选中下划线，主按钮与强调按钮、输入框焦点、选中行均使用 Word/Fluent 配色。
- **只能使用一个任务窗格**：Mac 版 Word 同一加载项无法左右同时停靠两个原生窗格，因此截图里 Windows 版的「项目侧栏 + 提交图」在本插件中合并为顶部视图切换。
- **无法接管 Word 原生文档标签栏**：Mac 版 Office.js 不能像 Windows COM 加载项那样接管文档标签的拖拽、锁定、中键关闭；项目侧栏用「项目文件树 + 最近打开」替代，打开文档通过 `Word.Application.openDocument`（WordApi 1.6）交给 Word，新标签页里可再次点功能区按钮打开本面板。
- **批注 / 修订依赖 Word 版本**：批注读取需要 WordApi 1.4，修订读取与接受 / 拒绝需要 WordApi 1.6；不支持的 Word 版本会显示降级说明，可继续在 Word「审阅」选项卡中处理，其余功能不受影响。
- **界面语言**：任务窗格界面目前为简体中文；内核错误文案已提供中英文（`shared/i18n/{zh-CN,en}/kernel.json`）。

## 安装与启动

1. 启动本地服务（内核同时托管任务窗格静态资源 `http://localhost:<端口>/word-addin/`）：

   ```sh
   WORDGIT_ALLOW_LOCAL_REMOTES=1 WORDGIT_LANGUAGE=zh-CN ./wordgit serve --port 47821
   ```

   若希望使用本地路径作为远程仓库，加上 `WORDGIT_ALLOW_LOCAL_REMOTES=1`。

2. 安装加载项清单（把 `{{PORT}}` 替换为实际端口并写入 Word 的 `wef` 目录）：

   ```sh
   ./wordgit install --addin addins/word-officejs
   ```

   Word for Mac 的 `~/Library/Containers/com.microsoft.Word/Data/Documents/wef/` 受系统隐私保护，命令行可能无法直接写入。此时 `install` 会把渲染好的清单暂存到
   `~/Library/Application Support/WordGit/word-addin/WordGit.manifest.xml` 并在 Finder 中显示；请手动把它复制为
   `~/Library/Containers/com.microsoft.Word/Data/Documents/wef/WordGit.manifest.xml`，然后重启 Word。

3. 在 Word 中打开 `.docx`：
   - 新版清单：功能区顶部的 **WordGit** 自定义选项卡（六组 20 个带图标的按钮），第一次使用任一点开任务窗格后，在面板顶部带图标的「版本 / 项目 / 概览 / 审阅 / 设置」标签页间切换；
   - 任意清单版本：**加载项** → 开发人员加载项 → **WordGit for Word**（或清单显示名 **WordGit**）。

## 打包

```sh
scripts/package-macos.sh WordGit/target/release/wordgit dist
```

产物 `WordGit-<版本>-macos-<arch>.tar.gz` 内包含 `addin-word-officejs/` 与 `Install-Word.command`（WPS 加载项仍为 `addin-wps/` 与 `Install.command`）。`Install-Word.command` 会调用 `wordgit install --addin addin-word-officejs` 并提示手动复制清单的路径。

## 验证状态

- `cargo clippy --locked --workspace --all-targets -- -D warnings`、`cargo test --locked --workspace` 全部通过（含新增 `completed_merge_draft_does_not_block_binding_changes`）。
- HTTP / 界面模拟端到端（开发时使用的外部 `e2e/` 脚本）：接口 32 + 51 项、界面 24 + 27 项，全部通过。
- 真机 Microsoft Word for Mac 16.x：提交、分支新建 / 切换、远程推送；导入返稿（系统文件选择框上传 → 归档 → 合并写回 → 修订标记保留）；两边都改时的选边弹窗（采用来源）→ 合并写回 → 关闭重开看到合并结果；Word 重写文件后的身份冲突恢复按钮。以上均实际走过并核对磁盘内容。
- 多视图版本（P1–P5）：`node scripts/generate-ui.js --check` 通过；`cargo build --release -p wordgit` 通过；使用隔离数据目录启动临时服务，验证 `workspace/list`、`workspace/create-doc`、`workspace/rename`、`project/create`、`project/status`、`project/commit`、`status`、`version/diff-summary`、`version/compare` 返回结构与前端使用一致；`office-addin-manifest validate`（替换端口后）通过 XML Schema 校验。
