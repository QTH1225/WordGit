#!/usr/bin/env bash
# Smoke-test extracted packages and WPS registration without installing as root.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
source "$here/PKGBUILD"
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
unset WORDGIT_HOME
export HOME="$work/test home"
mkdir -p "$HOME" "$work/root"
case "$1" in
    *.deb)
        dpkg-deb -f "$1" Architecture | grep -x amd64
        dpkg-deb -x "$1" "$work/root"
        ;;
    *.rpm)
        rpm --dbpath "$work/rpmdb" -qp --requires "$1" | grep -F 'git >= 2.46'
        rpm2cpio "$1" | bsdtar -xf - -C "$work/root"
        ;;
    *.pkg.tar.*)
        bsdtar -xf "$1" -C "$work/root"
        grep -Fx 'pkgname = wordgit-bin' "$work/root/.PKGINFO"
        ;;
    *) exit 2 ;;
esac
cd "$work/root/usr"
test -f share/licenses/wordgit/LICENSE
test -f share/doc/wordgit/README.en.md
test -f share/wordgit/addin/ribbon.xml
test "$(bin/wordgit version)" = "wordgit $pkgver"
bin/wordgit install --no-autostart
test ! -e "$HOME/.config/autostart/wordgit.desktop"
test ! -e "$HOME/.local/share/WordGit/service.json"
wps="$HOME/.local/share/Kingsoft/wps/jsaddons"
cmp share/wordgit/addin/index.html "$wps/WordGit_$pkgver/index.html"
grep -q 'name="WordGit"' "$wps/publish.xml"
