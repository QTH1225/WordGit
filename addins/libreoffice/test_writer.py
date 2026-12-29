"""Integration test with a private LibreOffice profile, local pipe and real WordGit."""
import os
import socket
from pathlib import Path
import runpy
import subprocess
import sys
import tempfile
import time
import uuid
from zipfile import ZipFile

import uno
from com.sun.star.beans import PropertyValue


def exercise(ctx, root, extension, suffix, file_filter):
    def create(name):
        return ctx.ServiceManager.createInstanceWithContext("com.sun.star." + name, ctx)

    desktop = create("frame.Desktop")
    doc = desktop.loadComponentFromURL("private:factory/swriter", "_blank", 0, ())
    try:
        assert ctx.ServiceManager.createInstanceWithContext("org.wordgit.Writer", ctx)
        module = runpy.run_path(str(extension / "WordGit.py"))
        writer = module["Writer"](ctx)
        writer.parent = doc.CurrentController.Frame.ContainerWindow
        messages = []
        writer.notify = messages.append

        def rejected(document, key):
            try:
                writer.run(document, "commit")
            except RuntimeError as error:
                assert str(error) == writer.text[key], str(error)
            else:
                raise AssertionError("Commit should have been refused")

        rejected(doc, "document.saveLocalFirst")
        path = root / ("稿 件 #1%." + suffix)
        doc.Text.String = "Before commit"
        doc.storeAsURL(path.as_uri(), (PropertyValue(Name="FilterName", Value=file_filter),))
        original = path.read_bytes()
        doc.Text.String = "First version"
        writer.prompt = lambda view: "   "
        rejected(doc, "emptyMessage")
        writer.prompt = lambda view: None
        writer.run(doc, "commit")
        assert doc.isModified() and not messages and path.read_bytes() == original
        writer.prompt = lambda view: "First"
        writer.run(doc, "commit")
        first = path.read_bytes()
        assert not doc.isModified()
        doc.Text.String = "Second version"
        writer.prompt = lambda view: "Second"
        writer.run(doc, "commit")
        second = path.read_bytes()
        state = writer.call("status", document=str(path))
        assert [r["subject"] for r in state["history"]] == ["Second", "First"]
        assert len(messages) == 2 and first != second
        doc.Text.String = "Unsaved changes"
        writer.choose = lambda *args: 1
        writer.run(doc, "history")
        docs = desktop.Components.createEnumeration()
        previews = []
        while docs.hasMoreElements():
            item = docs.nextElement()
            if item.URL != doc.URL:
                previews.append(item)
        assert previews[0].URL.endswith("." + suffix)
        assert len(previews) == 1 and previews[0].isReadonly()
        assert previews[0].Text.String == "First version"
        preview_path = Path(uno.fileUrlToSystemPath(previews[0].URL))
        assert preview_path.read_bytes() == first
        rejected(previews[0], "document.sessionFile")
        assert doc.isModified() and doc.Text.String == "Unsaved changes" and path.read_bytes() == second
        previews[0].close(True)
        diff = []
        writer.dialog = lambda title, ok, height, controls, read: diff.append(controls[0][-1]["Text"])
        sessions = root / "home/sessions"
        before = set(sessions.iterdir())
        writer.run(doc, "compare")
        assert "-First version" in diff[0] and "+Unsaved changes" in diff[0]
        assert set(sessions.iterdir()) == before and preview_path.read_bytes() == first
        writer.dialog = lambda *args: "review"
        writer.run(doc, "create")
        writer.confirm = lambda text: True
        writer.choose = lambda *args: 0
        try:
            writer.run(doc, "switch")
        except RuntimeError as error:
            assert str(error) == writer.text["clean"]
        else:
            raise AssertionError("Unsaved changes lost")
        assert doc.Text.String == "Unsaved changes"
        doc.Text.String = "Third version"
        writer.prompt = lambda view: "Third"
        writer.run(doc, "commit")
        with socket.socket() as sock:
            sock.bind(("127.0.0.1", 0))
            port = sock.getsockname()[1]
        with subprocess.Popen([os.environ["WORDGIT_BIN"], "serve", "--port", str(port)]) as service:
            try:
                for _ in range(100):
                    if (root / "home/service.json").exists():
                        break
                    time.sleep(0.05)
                writer.run(doc, "switch")
                doc = desktop.CurrentComponent
                assert doc.Text.String == "Second version" and path.read_bytes() == second
                assert writer.call("status", document=str(path))["branch"] == "review"
                writer.choose = lambda *args: 1
                writer.run(doc, "restore")
                doc = desktop.CurrentComponent
                assert doc.Text.String == "First version" and path.read_bytes() == first
                assert len(writer.call("history", document=str(path), branch="review")["history"]) == 3
                writer.dialog = lambda *args: "merged"
                writer.run(doc, "create")
                writer.choose = lambda *args: 0
                writer.run(doc, "delete")
                assert "merged" not in writer.call("status", document=str(path))["branches"]
            finally:
                service.terminate()
    finally:
        doc.setModified(False)
        doc.close(True)
        desktop.terminate()


def main(kernel, archive, suffix, file_filter):
    with tempfile.TemporaryDirectory() as tmp:
        root = Path(tmp)
        os.environ.update(WORDGIT_HOME=str(root / "home"), WORDGIT_BIN=str(kernel.resolve()))
        profile = "-env:UserInstallation=" + (root / "profile").as_uri()
        subprocess.run(["unopkg", profile, "add", str(archive.resolve())], check=True)
        with ZipFile(archive) as bundle:
            bundle.extractall(root / "extension")
        pipe = "wordgit_" + uuid.uuid4().hex
        address = "pipe,name=" + pipe + ";urp;StarOffice.ComponentContext"
        local = uno.getComponentContext()
        resolver = local.ServiceManager.createInstanceWithContext("com.sun.star.bridge.UnoUrlResolver", local)
        with subprocess.Popen(["soffice", profile, "--headless", "--norestore", "--accept=" + address]) as office:
            try:
                for _ in range(100):
                    try:
                        ctx = resolver.resolve("uno:" + address)
                        break
                    except Exception:
                        time.sleep(0.1)
                else:
                    raise RuntimeError("Writer did not start")
                exercise(ctx, root, root / "extension", suffix, file_filter)
                office.wait(timeout=10)
            finally:
                if office.poll() is None:
                    office.terminate()
        print("PASS:", suffix, "Writer registration, save, cancel, commit, history, preview, diff, branches and restore")


if __name__ == "__main__":
    for suffix, file_filter in [("docx", "Office Open XML Text"), ("odt", "writer8")]:
        main(Path(sys.argv[1]), Path(sys.argv[2]), suffix, file_filter)
