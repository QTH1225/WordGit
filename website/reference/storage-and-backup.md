# 数据位置、压缩与备份

WordGit 将版本历史与你的原稿分开存放，既保证普通文档随时可脱离插件打开，又通过分块去重与原子替换确保数据可靠。

## 目录结构与作用

| 目录或文件（Windows 默认） | 内容与作用 |
| --- | --- |
| `%LOCALAPPDATA%\WordGit\app` | 界面加载项、Rust 内核 `wordgit.exe` 与安装维护程序 |
| `%LOCALAPPDATA%\WordGit\service.json` | 内核当前监听端口与访问口令；加载项据此连接（退出时删除） |
| `%LOCALAPPDATA%\WordGit\settings.json` | Word 与 WPS 共用的设置：界面语言、提交署名、防丢提醒、AI 摘要（API Key 加密保存）与 Beta 更新提醒 |
| `<数据目录>\repositories` | 所有稿件与项目的 Git 历史仓库。默认数据目录与运行目录一致 |
| `%LOCALAPPDATA%\WordGit\sessions` | 预览、对比与合并审阅临时文件；超过一天的残留会自动清理 |
| `%LOCALAPPDATA%\WordGit\logs` | 错误日志 `wordgit.log`（超过 1 MB 自动轮转，用户主目录自动脱敏为 `%USERPROFILE%`） |
| `%LOCALAPPDATA%\WordGit\diagnostics` | 「导出诊断包」生成的脱敏 `.zip`，可随时删除 |

::: info Linux 与 macOS 路径
- **Linux**：`~/.local/share/WordGit`
- **macOS**：`~/Library/Containers/com.kingsoft.wpsoffice.mac/Data/WordGit`
:::

### 更改历史数据目录

在 Word 或 WPS 中点击 **WordGit → 设置 → 存储与迁移**，即可查看当前位置或将其迁移到其他磁盘分区（例如空间更大的 `D:\WordGitData`）。WordGit 会复制并校验全部历史，完成后才切换到新位置，Word 与 WPS 自动共用新设置；当前打开的 `sessions` 审阅稿和 `settings.json` 保持在原运行目录中。

## 路径关联规则

- **单份稿件**：历史仓库按文档的完整磁盘路径关联。单稿重命名或移动到新路径后，会对应新的历史仓库（原历史仓库仍完整保留，不会删除）。
- **多文档项目内**：文档按项目内稳定标识追踪，项目内移动或改名可自动认回原有历史（见 [项目管理与多文档项目](/guide/workspace-and-projects#移动、重命名与复制规则)）。

## 分块去重与自动历史压缩

- **分块去重存储**：每次提交按内容分块并复用已保存的数据块，只写入新增或发生变化的数据与清单，而非每次把整个 `.docx` 整份重复复制。
- **后台空闲自动整理**：每累计约 **10 次新提交**，内核会在键鼠空闲约 **20 秒** 时，以低优先级单线程在后台合并零碎数据包；约每 **30 天** 执行一次完整整理，并回收两周前已不再被任何版本引用的无效数据块。
- **流式低内存处理**：提交、预览、导出、对比与合并均采用文件流和分块缓冲，不会将整个历史仓常驻内存。
- **断电保护**：每次提交在提示成功前均通过 `core.fsync=committed` 落盘，突发断电不会损坏已提交的历史。
- **格式向后兼容**：完整支持整包（`document.docx`）、旧拆包（`wordgit.meta`）与现行原始字节分块（`wordgit.snapshot`）三种历史格式，升级插件无需重写旧提交。

## 崩溃自动恢复机制

在执行 **切换分支、恢复旧版、完成合并或拉取** 等原地替换原稿的操作时：

1. 内核先写入恢复意图日志（journal），并将原稿备份到 `sessions` 临时备份中；
2. 替换成功并校验通过后立即删除临时备份；
3. 如果 Word / WPS 在替换中途异常退出或系统重启，下次启动时内核会自动读取意图日志：分支尚未切换则还原操作前原稿，分支已切换则保留新内容，并弹出清晰说明；无法自动判断时会保留备份文件 **30 天** 并提示路径。

## 推荐备份策略

尽管 WordGit 具备多重原子保护，**仍强烈建议定期做好离线或异地备份**：

1. 保存文档并完全关闭 Word / WPS；
2. 同时备份你的**原稿文件夹**与整个 **`<数据目录>\repositories`** 文件夹；
3. 若存在尚未点「完成合并」的审阅稿，一并备份 `sessions` 目录；
4. 也可以直接将稿件或整个项目推送到私有的 GitHub / Gitee 远程仓库作为异地副本。

::: info 关于 `settings.json` 中的 API Key
Windows 上 API Key 使用 DPAPI 加密并绑定当前 Windows 用户，把 `settings.json` 复制到其他电脑或其他用户下无法解密，届时在 **设置 → AI 摘要** 中重新填写即可；其余设置可照常沿用。
:::
