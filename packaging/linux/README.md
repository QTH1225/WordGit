# Linux x86_64 · Arch / DEB / RPM

基于官方稳定版静态压缩包构建本地安装包。三个格式共用 PKGBUILD 中的版本、SHA-256 和安装布局。需要 Bash、GNU tar、coreutils 和所选格式的构建工具（Arch 的 makepkg 和 fakeroot、Debian 的 dpkg-deb 或 RPM 的 rpmbuild）。解包测试另需 Git 2.46+、bsdtar 和对应工具（RPM 另需 rpm2cpio）。无需 root。只运行目标格式对应的命令。

Build local packages from the official static release. The version, SHA-256 and install layout come from PKGBUILD. Use Bash, GNU tar, coreutils and the relevant builder (makepkg and fakeroot, dpkg-deb or rpmbuild). Extraction tests also need Git 2.46+, bsdtar and the format's tools including rpm2cpio for RPM. Run only the commands for the desired format as a normal user.

```bash
cd packaging/linux
source ./PKGBUILD
archive="WordGit-$pkgver-linux-x86_64.tar.gz"
curl -fLO "${source[0]}"
./build.sh arch "$archive" out
./test.sh out/*.pkg.tar.zst
./build.sh deb "$archive" out
./test.sh out/*.deb
./build.sh rpm "$archive" out
./test.sh out/*.rpm
```

- Arch 也可以将 PKGBUILD 单独复制到空目录，运行 `makepkg` 和 `makepkg --printsrcinfo > .SRCINFO`。这是可用于 AUR 的配方，尚未发布。更新版本时先核对官方发布页及校验值，再更新 pkgver、pkgrel 和 sha256sums。请勿跳过校验。
- 在本机审查构建结果后使用系统包管理器安装。包管理器只维护 /usr 下的 CLI、WPS 加载项源文件和文档。需要 WPS 时，在普通用户会话运行 `wordgit install`，升级后重复该操作以刷新用户副本。卸载系统包前运行 `wordgit uninstall` 清理用户副本和登录自启。文档历史保留。
- 测试脚本仅用于自己构建的可信包，会在临时 HOME 中运行解包的程序。它不验证目标发行版的依赖解析、系统安装或 WPS 窗口。

## English

- For Arch alone, copy PKGBUILD into an empty directory and run `makepkg` and `makepkg --printsrcinfo > .SRCINFO`. This recipe is suitable for an AUR submission. It has not been published. Verify each new release and its digest before updating pkgver, pkgrel and sha256sums. Keep checksum verification enabled.
- Review the local build and install via your system package manager. Packages own only the CLI, WPS add-in resources and documentation under /usr. For WPS, run `wordgit install` as a regular user after installation and upgrades to refresh the user copy. Run `wordgit uninstall` before package removal to clean up that copy and login startup. History is preserved.
- Only test trusted packages you built. The test executes extracted binaries in a temporary HOME. It does not exercise dependency resolution, system installation or WPS windows.
