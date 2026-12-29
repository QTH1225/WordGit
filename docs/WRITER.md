# Linux 上的 LibreOffice Writer 扩展（实验性）

[English](WRITER.en.md)

在 Writer 中打开本地 `.docx` 或 `.odt` 后，可从 **WordGit** 菜单保存并提交当前稿、查看当前分支的历史、只读预览旧版。扩展使用 WordGit 命令行，与同一用户、同一数据目录下的 WPS 加载项共用版本历史。提交与预览无需安装 WPS 或启动后台服务。

## 安装

需要 Linux 原生安装的 LibreOffice Writer、Python UNO 组件、Git 和 WordGit 内核。在 Debian 或 Ubuntu 上可安装 `libreoffice-writer`、`libreoffice-script-provider-python`、`python3-uno` 和 `git`。尚未验证 Flatpak 和 Snap 沙盒版。

1. 保存文档，完全退出 LibreOffice。如果解压的 Linux 包中有 `WordGit-Writer.oxt`，请进入该目录。旧版发布包不含这个扩展，可按下文从源码构建。
2. 如果已通过 Linux WPS 安装程序安装了内核，跳过这一步。仅使用 Writer 时，可从解压目录安装内核到用户目录。若已有同名文件，请先确认是否要更新它。

   ```sh
   install -Dm755 ./wordgit "$HOME/.local/bin/wordgit"
   ```

3. 打开 LibreOffice 的扩展管理器（Ctrl+Alt+E），点击「添加」，选择 `WordGit-Writer.oxt` 并重启 LibreOffice。也可在退出 LibreOffice 后运行 `unopkg add ./WordGit-Writer.oxt`。

扩展按顺序查找 `WORDGIT_BIN` 指定的绝对路径、WordGit 运行目录内的 `app/wordgit`、`~/.local/bin/wordgit` 和系统 PATH。默认运行目录为 `~/.local/share/WordGit`，可通过 `WORDGIT_HOME` 指定。卸载时在扩展管理器中移除 WordGit，版本历史会保留。

## 验证一次提交与预览

1. 使用测试文档，先在 Writer 中将其另存为本地 `.docx` 或 `.odt`。跨编辑器保存可能改变排版，请备份重要原稿。
2. 修改正文，选择 **WordGit → 保存并提交**，填写标题与可选说明。取消对话框不会保存文档。若保存成功后提交失败，修改仍保留在磁盘上。
3. 再修改一次并提交。选择 **WordGit → 查看历史与预览**，选中第一版，点击「打开预览」。旧版在独立的只读窗口打开，当前稿保持原样。

ODT 按原始字节独立保存，不转换为 DOCX，也不加入多文档项目。请使用未加密的 ODT，切换与恢复需要同时更新内核。当前不支持远程 URL、Calc、Impress 或在 Writer 内合并和远程同步。提交与查看历史时会同步等待本地命令完成，大文档可能需要几秒。提交说明作为本地命令参数传递，请勿写入敏感信息。

在 WordGit 工作区重命名 ODT 或其所在文件夹时，内核会先核对文档身份再迁移独立历史。文件夹扫描最多 12 层，跳过以点或 `~$` 开头的条目。如果原稿已被另一份文档替换，或目标路径已有历史，文件仍会改名，原历史不会转给新文件。收到提示后请先核对历史，再继续提交。

## 正文对比、分支与恢复

**对比正文** 使用 Writer 读取所选版本，对比当前正文（含未保存修改），按行显示新增和删除。对比结束后，扩展会清理本次对比的临时副本，保留单独打开的预览。此视图不比较排版、图片和批注。**新建分支** 从当前提交创建分支，**删除已合并分支** 仅列出可安全删除的分支。

**切换分支** 和 **恢复旧版** 需要同一数据目录下运行的 WordGit 服务。WPS 用户可复用已启动的服务，其他用户请先在终端运行 `~/.local/bin/wordgit serve`。先保存并提交修改，关闭同一文档的多余窗口。确认操作后 Writer 关闭文档，服务通过原有的替换计划和恢复日志写入所选版本，再由 Writer 重开文档。恢复旧版会产生新的提交，编辑器撤销栈会清空。

## 从源码构建与测试

在仓库根目录使用 Python 3.11 或更新版本打包：

```sh
cargo build --locked --release -p wordgit
python3 scripts/package-writer.py dist/WordGit-Writer.oxt
install -Dm755 target/release/wordgit "$HOME/.local/bin/wordgit"
unopkg add dist/WordGit-Writer.oxt
```

集成测试需要能 `import uno` 的系统 Python、`unopkg` 和 `soffice`，用临时配置加载扩展，并通过 UNO 管道驱动真实 Writer，模拟提交和版本选择对话框的输入：

```sh
python3 addins/libreoffice/test_writer.py target/release/wordgit dist/WordGit-Writer.oxt
```
