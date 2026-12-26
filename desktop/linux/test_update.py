"""Run via test.sh with a disposable installation and no network."""
import hashlib
import io
import json
from pathlib import Path
import subprocess
import sys
import tarfile
from unittest.mock import patch

sys.path.insert(0, sys.argv[1])
import update

assert update.ROOT == Path(sys.argv[1]) and update.ROOT.is_relative_to(Path.home())
binary = update.KERNEL
current = update.installed(binary)
future = str(update.version(current)[0] + 1) + ".0.0"
folder = f"WordGit-{future}-linux-x86_64"
name = folder + ".tar.gz"
data = io.BytesIO()
with tarfile.open(fileobj=data, mode="w:gz") as archive:
    script = f"#!/bin/sh\necho wordgit {future}\n".encode()
    member = tarfile.TarInfo(folder + "/wordgit")
    member.size = len(script)
    archive.addfile(member, io.BytesIO(script))
payload = data.getvalue()
asset = {"name": name, "state": "uploaded", "digest": "sha256:incorrect"}
release = {"tag_name": "v" + future, "draft": False, "prerelease": False, "assets": [asset]}


def download(url, limit):
    if url == update.API:
        return json.dumps(release).encode()
    assert url.endswith("/v" + future + "/" + name)
    return payload


def automatic(enabled):
    body = json.dumps({"updates": {"autoCheck": enabled}})
    subprocess.check_output([binary, "call", "settings/set", body])


with patch.object(update, "download", side_effect=download) as request, \
        patch.object(update, "notify", return_value=True) as notify:
    automatic(False)
    update.check(False)
    request.assert_not_called()
    update.check(True)
    assert notify.call_args.args[1:] == ("available", future)
    automatic(True)
    update.check(False)
    assert notify.call_count == 1
    (update.ROOT / "auto-update").touch()
    update.check(True)
    assert update.installed(binary) == current
    try:
        update.check(False)
        raise AssertionError("accepted a bad digest")
    except ValueError as error:
        assert "checksum" in str(error)
    assert update.installed(binary) == current
    asset["digest"] = "sha256:" + hashlib.sha256(payload).hexdigest()
    update.check(False)
    assert notify.call_args.args[1:] == ("installed", future)
    assert update.installed(binary) == future
    previous = update.ROOT / "previous"
    assert update.installed(previous) == current
    previous.replace(binary)
    release["tag_name"] = "v" + current
    update.check(True)
    assert notify.call_args.args[1:] == ("current", current)
    assert update.version("0.10.0") > update.version("0.9.0")
    release["prerelease"] = True
    try:
        update.check(False)
        raise AssertionError("accepted a prerelease")
    except ValueError:
        pass
