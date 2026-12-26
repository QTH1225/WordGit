"""Stable releases for the private Linux service copy only."""
import argparse
import fcntl
import hashlib
import io
import json
import os
from pathlib import Path
import platform
import re
import shutil
import subprocess
import tarfile
import tempfile
import urllib.request

ROOT = Path(__file__).resolve().parent
KERNEL = ROOT / "wordgit"
REPO = "QTH1225/WordGit"
API = f"https://api.github.com/repos/{REPO}/releases/latest"
LIMIT = 64 * 1024 * 1024


def download(url, limit):
    with urllib.request.urlopen(url, timeout=25) as response:
        if not response.geturl().startswith("https://"):
            raise ValueError("Expected HTTPS")
        data = response.read(limit + 1)
        if len(data) > limit:
            raise ValueError("Download too large")
        return data


def version(value):
    if not re.fullmatch(r"(?:0|[1-9][0-9]{0,8})(?:\.(?:0|[1-9][0-9]{0,8})){2}", value):
        raise ValueError("Expected a stable version")
    return tuple(map(int, value.split(".")))


def installed(binary):
    text = subprocess.check_output([binary, "version"], text=True, timeout=10).strip()
    if not text.startswith("wordgit "):
        raise ValueError("Unexpected executable")
    value = text.split(" ", 1)[1]
    version(value)
    return value


def upgrade(release, value):
    version(value)
    if platform.machine() != "x86_64" or KERNEL.is_symlink():
        raise ValueError("Expected a private x86_64 executable")
    folder = f"WordGit-{value}-linux-x86_64"
    name = folder + ".tar.gz"
    asset, = [item for item in release["assets"] if item["name"] == name and item["state"] == "uploaded"]
    url = f"https://github.com/{REPO}/releases/download/v{value}/{name}"
    data = download(url, LIMIT)
    if asset["digest"] != "sha256:" + hashlib.sha256(data).hexdigest():
        raise ValueError("Release checksum mismatch")
    with tempfile.TemporaryDirectory(dir=ROOT) as work:
        candidate = Path(work) / "wordgit"
        with tarfile.open(fileobj=io.BytesIO(data), mode="r:gz") as archive:
            member = archive.getmember(folder + "/wordgit")
            if not member.isfile() or not 0 < member.size <= LIMIT:
                raise ValueError("Invalid executable")
            with archive.extractfile(member) as source, candidate.open("xb") as destination:
                shutil.copyfileobj(source, destination)
        candidate.chmod(0o755)
        if installed(candidate) != value:
            raise ValueError("Unexpected release version")
        # Keep the last executable for rollback. An active service keeps its open inode.
        backup = Path(work) / "previous"
        os.link(KERNEL, backup)
        backup.replace(ROOT / "previous")
        candidate.replace(KERNEL)


def notify(language, key, value=""):
    strings = json.loads((ROOT / (language + ".json")).read_text(encoding="utf-8"))
    message = strings[key].format(version=value)
    print(message, flush=True)
    if not shutil.which("notify-send"):
        return False
    return subprocess.run(["notify-send", "--app-name=WordGit", "WordGit", message], timeout=10).returncode == 0


def check(manual):
    language = "en"
    try:
        settings = json.loads(subprocess.check_output([KERNEL, "call", "settings/get"], timeout=15))
        if settings.get("effectiveLanguage") == "zh-CN":
            language = "zh-CN"
        if not manual and not settings["updates"]["autoCheck"]:
            return
        current = installed(KERNEL)
        release = json.loads(download(API, 2 * 1024 * 1024))
        tag = release["tag_name"]
        if release["draft"] is not False or release["prerelease"] is not False or not tag.startswith("v"):
            raise ValueError("Expected a stable release")
        latest = tag[1:]
        if version(latest) <= version(current):
            if manual:
                notify(language, "current", current)
            return
        if not manual and (ROOT / "auto-update").is_file():
            upgrade(release, latest)
            notify(language, "installed", latest)
            return
        last = ROOT / "notified"
        if manual or not last.exists() or last.read_text() != latest:
            if notify(language, "available", latest):
                last.write_text(latest)
    except Exception:
        if manual:
            notify(language, "failed")
        raise


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--manual", action="store_true")
    args = parser.parse_args()
    with (ROOT / "update.lock").open("a") as lock:
        fcntl.flock(lock, fcntl.LOCK_EX)
        check(args.manual)
