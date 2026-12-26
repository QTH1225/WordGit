# Linux 桌面服务 / Linux desktop service

适用于使用 systemd 用户会话的 Linux x86_64。需要原生稳定版 WordGit、Git 2.46+、Python 3.9+、Bash 和 notify-send。请使用默认数据目录和普通用户。关闭 Office，停止手动运行的服务。已有 WordGit 登录自启时，先用原安装程序的 `wordgit uninstall` 卸载用户副本，历史保留。脚本遇到已有自启、同名单元或目录时拒绝覆盖。

```bash
desktop/linux/setup.sh install /absolute/path/to/wordgit
systemctl --user status wordgit.service wordgit-update.timer
journalctl --user -u wordgit-update.service -u wordgit-check.service
```

- 安装会复制独立的用户服务内核，立即启动服务并设为登录启动。WPS 用户在原发行包目录另行运行 `./wordgit install --no-autostart` 注册加载项。请勿同时启用原安装程序的登录自启。
- 应用菜单「检查 WordGit 更新」可手动查询 GitHub 最新稳定版。每日定时检查遵循 WordGit 设置中的自动检查开关，每个新版成功通知一次。手动检查始终只通知。关闭定时器可执行 `systemctl --user disable --now wordgit-update.timer`。
- 默认不自动安装。明确允许信任 GitHub 上游的稳定版二进制后，可创建下方标志文件。自动检查开启时，下次定时检查会核对 GitHub 发布资产 SHA-256、文件类型和内核版本，再原子替换私有副本。摘要来自同一发布渠道，不能代替独立签名。运行中的进程保持原版本，服务下次启动时生效。系统包、Office 插件及独立 CLI 仍需分别更新。请保留适配的组件版本。
- 若要回退，先禁用自动更新并关闭 Office，停止服务，将同目录的 previous 移回 wordgit，再启动服务。回退只影响服务程序，不还原任何数据。卸载本集成使用下方 remove 命令，保留历史和另行注册的插件。

```bash
app="$HOME/.local/share/wordgit-desktop"
# 开启自动升级 / opt in
touch "$app/auto-update"
# 关闭自动升级 / opt out
rm -f "$app/auto-update"
# 卸载桌面集成 / remove
desktop/linux/setup.sh remove
```

## English

For native Linux x86_64 with a systemd user session, stable WordGit, Git 2.46+, Python 3.9+, Bash and notify-send. Use a regular account with the default data location. Close Office and stop manually launched services. If using WordGit login startup, run the previous installer's `wordgit uninstall` first. History is kept. Setup refuses to overwrite an existing login entry, unit or private directory.

- Run the installation and status commands above. Setup copies the service executable and starts it now and on login. For WPS run `./wordgit install --no-autostart` separately from the original distribution. Avoid enabling both startup mechanisms.
- Use **Check WordGit for Updates** in the application menu to query the latest stable release on GitHub. The daily timer respects WordGit's automatic check setting and notifies once per new version. Manual checks only notify. Disable scheduled checks with `systemctl --user disable --now wordgit-update.timer`.
- Automatic installation is off by default. Only opt in with the marker file above if you trust the upstream GitHub release binaries. During scheduled checks the updater verifies the release asset SHA-256, file type and version before atomically replacing its private copy. The digest comes from the same publisher and provides no independent signature. The running process continues until the next service start. Update system packages, Office add-ins and CLI separately to keep versions compatible.
- To roll back, opt out, close Office, stop the service, move previous back to wordgit in the same directory and start the service. This only restores the executable. The remove command above keeps history and separately installed add-ins.

## 测试 / Tests

```bash
desktop/linux/test.sh /absolute/path/to/wordgit
```

使用临时 HOME、模拟 systemctl 和下载，需 desktop-file-validate 和 systemd-analyze。
Tests use a disposable HOME, stubbed systemctl and downloads, desktop-file-validate and systemd-analyze.
