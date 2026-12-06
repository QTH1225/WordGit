# 命令行（CLI）与环境变量

除了在 Microsoft Word 与 WPS 文字内通过图形界面操作外，WordGit 随附的 Rust 二进制程序 `wordgit`（Windows 为 `wordgit.exe`）本身也是一个完整的命令行工具，可用于终端快速查询、批量脚本自动化、离线环境维护以及接口级排障。命令行输出的提示文字与图形界面一样，跟随 **设置** 中的界面语言。

## 可执行文件位置

| 操作系统 | 安装后的默认二进制路径 |
| --- | --- |
| **Windows** | `%LOCALAPPDATA%\WordGit\app\wordgit.exe` |
| **Linux** | `~/.local/share/WordGit/app/wordgit` |
| **macOS** | `~/Library/Containers/com.kingsoft.wpsoffice.mac/Data/WordGit/app/wordgit` |

::: tip 终端快捷调用
可将上述 `app` 目录加入系统的 `PATH` 环境变量，或在 PowerShell / Shell 中设置别名（alias），即可在任意稿件目录下直接运行 `wordgit` 命令。
:::

---

## 常用文档历史命令

在终端中无需打开 Word 或 WPS，即可直接检查或提交任意 `.docx` 稿件：

```sh
# 查看当前分支、工作稿是否干净、最新提交以及远程同步状态（输出结构化 JSON）
wordgit status 毕业论文.docx

# 列出文档的完整提交历史与图谱信息
wordgit log 毕业论文.docx

# 直接将磁盘上已保存的文档创建一个新提交（可指定作者名；在「设置」中填写了提交署名时以设置为准）
wordgit commit 毕业论文.docx -m "补充第 4 章实验对比表" --author "张三"

# 查看当前内核版本号
wordgit version
```

---

## 安装、服务与环境维护命令

| 命令语法 | 用途说明 |
| --- | --- |
| `wordgit serve [--port N]` | 前台启动本地 HTTP 服务（仅监听 `127.0.0.1`，默认端口 `47821`，并将随机鉴权令牌写入 `service.json`） |
| `wordgit install [--addin 目录] [--no-autostart]` | 部署 WPS 文字 JS 加载项、注册当前用户登录自启并启动本地服务（追加 `--no-autostart` 时跳过登录自启登记） |
| `wordgit uninstall` | 停止服务，移除 WPS 加载项与自启配置；**全部历史仓库与审阅稿保留** |
| `wordgit data-directory [绝对路径]` | 不带参数时输出当前历史仓库数据目录；在服务已停止状态下传入新绝对路径可校验并迁移 `repositories`（服务运行中请在功能区 **设置 → 存储与迁移** 中迁移） |
| `wordgit git status` | 输出当前正在使用的 Git 路径、版本号与来源（系统 Git / 内置 MinGit / `WORDGIT_GIT`）以及内置锁定的 MinGit 版本状态 |
| `wordgit git install [--archive 文件] [--force]` | **仅限 Windows**：本机无 Git 2.46+ 时自动从国内镜像下载并校验安装精简版 MinGit；离线环境用 `--archive MinGit.zip` 从本地压缩包安装；`--force` 强制重新安装内置 MinGit |

---

## 高级调试：`wordgit call` 直调内核接口

`wordgit call <接口名> [JSON参数]` 会在进程内直接执行与 HTTP 服务完全相同的内核操作并打印返回的 JSON，非常适合自动化脚本与深度排障：

```sh
# 查看服务环境与 Git 概要信息
wordgit call info '{}'

# 查看某份文档与最新提交（或指定提交）之间的语义变更摘要（章节、段落、表格、批注统计）
wordgit call version/diff-summary '{"document":"D:/Thesis/论文.docx"}'

# 基于当前 HEAD 创建新分支
wordgit call branch/create '{"document":"D:/Thesis/论文.docx","name":"journal-v2"}'

# 列出当前文件夹内所有稿件的 Git 状态徽标（左侧项目侧栏数据源）
wordgit call workspace/list '{"folder":"D:/Thesis"}'

# 查看多文档项目整体状态
wordgit call project/status '{"folder":"D:/Thesis"}'

# 查看 Word 与 WPS 共用的设置（界面语言、提交署名、防丢提醒、AI 摘要等；不会输出 API Key）
wordgit call settings/get '{}'

# 测试错误信息分类与排查建议生成
wordgit call ui/hint '{"message":"文件正由另一进程使用"}'
```

---

## 支持的环境变量

你可以通过用户环境变量灵活定制 WordGit 的运行目录与底层工具路径：

| 环境变量 | 适用平台 | 作用说明 |
| --- | --- | --- |
| `WORDGIT_HOME` | Windows / Linux / macOS | 覆盖默认运行根目录（存放 `service.json`、`settings.json`、`sessions`、`logs`，以及未单独迁移时的默认 `repositories`）。常用于多环境隔离测试或便携式部署 |
| `WORDGIT_GIT` | Windows / Linux / macOS | 显式指定要调用的 `git`（Windows 为 `git.exe`）可执行文件**绝对路径**，优先级高于系统 `PATH` 与内置 MinGit |
| `WORDGIT_SERVICE_EXE` | Windows（Word 插件） | 显式指定 Word 加载项自动拉起本地服务时使用的 `wordgit.exe` 路径（主要用于开发联调） |

::: info Git 查找优先级顺序
内核启动或执行操作时按以下顺序定位 Git：
1. 环境变量 `WORDGIT_GIT` 指定的绝对路径；
2. 系统已安装的 **Git 2.46+**；
3. WordGit 自动下载或离线安装在运行目录下的隔离版 **MinGit**；
4. 系统中低于 2.46 的旧版 Git（作为兼容兜底）。
:::
