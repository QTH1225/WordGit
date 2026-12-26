#!/usr/bin/env bash
# Repackage a pinned stable release. No installation or network access.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
if [[ $# != 3 || ! $1 =~ ^(arch|deb|rpm)$ || $(uname -m) != x86_64 ]]; then
    echo "Usage: $0 arch|deb|rpm /path/to/WordGit-VERSION-linux-x86_64.tar.gz OUTPUT" >&2
    exit 2
fi
archive=$(realpath "$2")
out=$(realpath -m "$3")
scratch=$(mktemp -d)
trap 'rm -rf -- "$scratch"' EXIT
umask 022
# Use the same source, digest and install layout for all three formats.
source "$here/PKGBUILD"
name="WordGit-$pkgver-linux-x86_64.tar.gz"
[[ $(basename "$archive") == "$name" ]] || { echo "Expected $name" >&2; exit 1; }
cp -- "$archive" "$scratch/$name"
cd "$scratch"
printf '%s  %s\n' "${sha256sums[0]}" "$name" | sha256sum -c -
mkdir -p "$out"
if [[ $1 == arch ]]; then
    cp "$here/PKGBUILD" .
    PKGDEST="$out" SRCDEST="$scratch" BUILDDIR="$scratch" makepkg --clean --noconfirm
    exit
fi
tar --no-same-owner -xzf "$name"
export WORDGIT_STAGE="$scratch/stage"
pkgdir="$WORDGIT_STAGE"
(package)
case $1 in
    deb)
        mkdir "$pkgdir/DEBIAN"
        cat > "$pkgdir/DEBIAN/control" <<CONTROL
Package: wordgit
Version: $pkgver-$pkgrel
Architecture: amd64
Maintainer: WordGit contributors <noreply@github.com>
Homepage: $url
Depends: git (>= 1:2.46)
Recommends: xdg-utils
Description: $pkgdesc
 WordGit CLI and optional WPS Writer add-in for local document version history.
CONTROL
        cp "$pkgdir/usr/share/licenses/wordgit/LICENSE" "$pkgdir/usr/share/doc/wordgit/copyright"
        dpkg-deb --root-owner-group --build "$pkgdir" "$out"
        ;;
    rpm)
        rpmbuild -bb --define "_rpmformat 4" --define "_topdir $scratch/rpm" --define "upstream_version $pkgver" \
            --define "upstream_release $pkgrel" "$here/wordgit.spec"
        cp "$scratch"/rpm/RPMS/x86_64/wordgit-*.rpm "$out/"
        ;;
esac
