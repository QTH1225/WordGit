#!/usr/bin/env bash
# Optional user service. Never edit another installer’s login entry.
set -euo pipefail
here=$(cd "$(dirname "$0")" && pwd)
app="$HOME/.local/share/wordgit-desktop"
units="${XDG_CONFIG_HOME:-$HOME/.config}/systemd/user"
launcher="${XDG_DATA_HOME:-$HOME/.local/share}/applications/wordgit-check.desktop"
files=(wordgit.service wordgit-check.service wordgit-update.service wordgit-update.timer)
ctl=(systemctl --user)
if [[ $EUID == 0 || -n ${WORDGIT_HOME:-} ]]; then
    echo 'Use a regular account and the default WordGit directory. / 请使用普通用户和默认数据目录。' >&2
    exit 1
fi
case "${1:-}" in
    install)
        kernel=$(realpath "${2:?Path to a stable WordGit executable}")
        [[ $("$kernel" version) =~ ^wordgit\ [0-9]+\.[0-9]+\.[0-9]+$ ]] || exit 1
        for file in "$HOME/.config/autostart/wordgit.desktop" "$app" "$launcher" "${files[@]/#/$units/}"; do
            if [[ -e $file || -L $file ]]; then
                echo "Already exists / 已存在: $file" >&2
                exit 1
            fi
        done
        "${ctl[@]}" show-environment >/dev/null
        for unit in "${files[@]}"; do
            if "${ctl[@]}" cat "$unit" >/dev/null 2>&1; then
                echo "Existing unit / 已存在服务: $unit" >&2
                exit 1
            fi
        done
        mkdir -p "$units" "$(dirname "$launcher")" "$(dirname "$app")"
        mkdir -m700 "$app"
        rollback() {
            "${ctl[@]}" disable --now wordgit-update.timer wordgit.service 2>/dev/null || true
            rm -f -- "$launcher" "${files[@]/#/$units/}"
            "${ctl[@]}" daemon-reload || true
            rm -f -- "$app"/{wordgit,update.py,en.json,zh-CN.json}
            rmdir "$app" || true
        }
        trap rollback ERR
        install -m755 "$kernel" "$app/wordgit"
        install -m644 "$here/update.py" "$app/"
        for lang in en zh-CN; do
            install -m644 "$here/../../shared/i18n/$lang/desktop.json" "$app/$lang.json"
        done
        for unit in "${files[@]}"; do install -m644 "$here/$unit" "$units/$unit"; done
        install -m644 "$here/wordgit-check.desktop" "$launcher"
        "${ctl[@]}" daemon-reload
        "${ctl[@]}" enable --now wordgit.service wordgit-update.timer
        trap - ERR
        ;;
    remove)
        [[ -f $app/update.py && ! -L $app ]] || exit 1
        "${ctl[@]}" disable --now wordgit-update.timer wordgit.service
        "${ctl[@]}" stop wordgit-check.service wordgit-update.service
        rm -f -- "$launcher" "${files[@]/#/$units/}"
        "${ctl[@]}" daemon-reload
        rm -f -- "$app"/{wordgit,previous,update.py,en.json,zh-CN.json,auto-update,notified,update.lock}
        rmdir "$app"
        ;;
    *) echo "Usage: $0 install /path/to/wordgit | remove" >&2; exit 2 ;;
esac
