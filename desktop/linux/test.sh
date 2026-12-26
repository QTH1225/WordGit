#!/usr/bin/env bash
set -euo pipefail
kernel=$(realpath "$1")
cd "$(dirname "$0")"
work=$(mktemp -d)
trap 'rm -rf -- "$work"' EXIT
unset WORDGIT_HOME XDG_CONFIG_HOME XDG_DATA_HOME DBUS_SESSION_BUS_ADDRESS
export HOME="$work/test home" XDG_RUNTIME_DIR="$work/run" PATH="$work/bin:$PATH"
mkdir -m700 -p "$HOME/.config/autostart" "$XDG_RUNTIME_DIR" "$work/bin"
cat > "$work/bin/systemctl" <<'MOCK'
#!/bin/sh
echo "$@" >> "$HOME/actions"
case "$2" in
    cat) exit 1 ;;
    enable) test -z "${FAIL_ENABLE:-}" ;;
esac
MOCK
chmod +x "$work/bin/systemctl"
login="$HOME/.config/autostart/wordgit.desktop"
touch "$login"
if ./setup.sh install "$kernel"; then exit 1; fi
test ! -f "$HOME/actions"
rm "$login"
if FAIL_ENABLE=1 ./setup.sh install "$kernel"; then exit 1; fi
test ! -e "$HOME/.local/share/wordgit-desktop"
test ! -e "$HOME/.config/systemd/user/wordgit.service"
rm "$HOME/actions"
./setup.sh install "$kernel"
grep -Fx -- '--user enable --now wordgit.service wordgit-update.timer' "$HOME/actions"
desktop-file-validate "$HOME/.local/share/applications/wordgit-check.desktop"
systemd-analyze --user verify "$HOME"/.config/systemd/user/wordgit*.{timer,service}
app="$HOME/.local/share/wordgit-desktop"
test ! -e "$app/auto-update"
python3 -B test_update.py "$app"
./setup.sh remove
grep -Fx -- '--user disable --now wordgit-update.timer wordgit.service' "$HOME/actions"
test ! -e "$app"
test ! -e "$HOME/.config/systemd/user/wordgit.service"
test ! -e "$HOME/.local/share/applications/wordgit-check.desktop"
