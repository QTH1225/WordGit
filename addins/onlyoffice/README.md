# ONLYOFFICE Desktop Editors · Linux

在本地 DOCX 的插件侧栏查看当前分支、最近 100 条提交记录，提交已保存的版本。支持原生 Linux 桌面版，已在 10.0.0 测试。需要 Python 3、WordGit CLI 和 Git 2.46+。网页、沙盒安装、项目、返稿、恢复和远程同步不在本次支持范围内。

退出编辑器后，从源码根目录执行下列命令。插件使用编辑器自带的 SDK。若已安装，请先备份旧的同名插件目录。

```sh
python3 scripts/package-onlyoffice.py dist/WordGit.plugin
panel="$HOME/.local/share/onlyoffice/desktopeditors/data/sdkjs-plugins/{2F699BC9-8EA1-4274-9A45-CFD7693F92B0}"
python3 -m zipfile -e dist/WordGit.plugin "$panel"
python3 addins/onlyoffice/bridge.py "/absolute/path/to/document.docx"
```

1. 打开同一文件，按 Ctrl+S，等待保存完成。在「插件 → WordGit」中输入终端配对码，点击「连接 / 刷新」。
2. 核对完整路径和分支，填写标题，勾选确认后提交。部分版本无法向插件提供当前路径，**配对程序指定的磁盘文件**始终是提交目标。另存为后请重新启动配对程序。
3. 配对程序仅监听本机随机端口。配对码允许读取该稿件的历史标题和提交新版本，请勿分享。提交标题会出现在本机命令行参数中。按 Ctrl+C 结束会话。卸载时退出编辑器，移除上述插件目录，历史保留。

如果提交结果已显示，但提示历史刷新失败，请点击「连接 / 刷新」重新加载历史，无需再次提交。

## English

The Linux desktop panel shows the current branch and up to 100 recent commits and commits a saved local DOCX. Tested with native Desktop Editors 10.0.0. Requires Python 3, the WordGit CLI and Git 2.46+. Web and sandbox builds, projects, review, restore and remote operations are outside this scope.

Quit the editor, back up any previous plugin directory and run the commands above from the source root. The panel loads the editor's bundled SDK.

1. Open that DOCX, press Ctrl+S and wait for the save to finish. Enter the terminal pairing code in Plugins → WordGit and select Connect / Refresh.
2. Check the full path and branch, enter a title, confirm and commit. Some builds do not supply a path to plugins. **The companion's file on disk** is always the commit target. Restart the companion after Save As.
3. The companion listens on a random loopback port. Keep the code private as it grants access to history titles and new commits for that file. Titles appear in local process arguments. Stop with Ctrl+C. To uninstall, quit and remove the plugin directory above. History is kept.

If the panel shows the commit result but reports a history refresh failure, click **Connect / Refresh** to reload the history. You do not need to commit again.

## 开发测试 / Development

```sh
cargo build --locked -p wordgit
WORDGIT_BIN="$PWD/target/debug/wordgit" python3 -B addins/onlyoffice/test_bridge.py
node --check addins/onlyoffice/panel.js
```

可用 WORDGIT_BIN 指定内核。默认按 PATH、用户安装目录的顺序查找。
Set WORDGIT_BIN to override the CLI found on PATH or in the per-user installation.
