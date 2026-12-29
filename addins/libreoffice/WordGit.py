"""WordGit for LibreOffice Writer. All repository operations use the Rust CLI."""
import difflib
import getpass
import http.client
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
from urllib.parse import urlsplit

import uno
import unohelper
from com.sun.star.task import XJobExecutor
from com.sun.star.beans import PropertyValue
from com.sun.star.awt.MessageBoxType import ERRORBOX, INFOBOX, QUERYBOX
from com.sun.star.awt.MessageBoxButtons import BUTTONS_YES_NO, DEFAULT_BUTTON_NO
from com.sun.star.awt.MessageBoxResults import YES
from com.sun.star.document.MacroExecMode import NEVER_EXECUTE
from com.sun.star.document.UpdateDocMode import NO_UPDATE


def runtime():
    return Path(os.getenv("WORDGIT_HOME") or Path.home() / ".local/share/WordGit")


def discard_comparison(filename, revision):
    path = Path(filename)
    folder = path.parent
    # Only unlink the requested snapshot in its own kernel-created session.
    if (folder.parent != runtime() / "sessions" or not re.fullmatch("[0-9a-f]{32}", folder.name)
            or path.suffix not in (".docx", ".odt") or not path.stem.endswith("-" + revision[:8])):
        return
    try:
        if not folder.is_symlink() and not path.is_symlink():
            path.unlink()
            folder.rmdir()
    except OSError:
        pass  # A busy file or nonempty folder can be collected by the service later.


def executable():
    explicit = os.getenv("WORDGIT_BIN")
    if explicit:
        return explicit if os.path.isabs(explicit) else None
    for path in (runtime() / "app/wordgit", Path.home() / ".local/bin/wordgit"):
        if path.is_file() and os.access(path, os.X_OK):
            return str(path)
    return shutil.which("wordgit")


class Writer(unohelper.Base, XJobExecutor):
    def __init__(self, context):
        self.context = context
        self.desktop = self.create("frame.Desktop")
        config = self.create("configuration.ConfigurationProvider")
        node = PropertyValue(Name="nodepath", Value="/org.openoffice.Setup/L10N")
        locale = config.createInstanceWithArguments("com.sun.star.configuration.ConfigurationAccess", (node,))
        self.lang = "zh-CN" if locale.ooLocale.startswith("zh") else "en"
        self.text = json.loads(Path(__file__).with_name("strings.json").read_text(encoding="utf-8"))[self.lang]

    def create(self, service):
        return self.context.ServiceManager.createInstanceWithContext("com.sun.star." + service, self.context)

    def call(self, endpoint, **data):
        binary = executable()
        if not binary:
            raise RuntimeError(self.text["missing"])
        try:
            result = subprocess.run(
                [binary, "call", endpoint, json.dumps(data, ensure_ascii=False)],
                stdin=subprocess.DEVNULL, capture_output=True, encoding="utf-8", timeout=30,
                env=dict(os.environ, WORDGIT_LANGUAGE=self.lang),
            )
        except FileNotFoundError:
            raise RuntimeError(self.text["missing"]) from None
        except subprocess.TimeoutExpired:
            raise RuntimeError(self.text["service.timeout"]) from None
        if result.returncode:
            raise RuntimeError(result.stderr.strip() or self.text["service.badData"])
        try:
            return json.loads(result.stdout)
        except ValueError:
            raise RuntimeError(self.text["service.badData"]) from None

    def trigger(self, action):
        if action not in ("commit", "history", "compare", "create", "switch", "delete", "restore"):
            return
        doc = self.desktop.CurrentComponent
        if not doc or not doc.supportsService("com.sun.star.text.TextDocument"):
            return
        self.parent = doc.CurrentController.Frame.ContainerWindow
        try:
            self.run(doc, action)
        except Exception as error:
            self.notify(str(error), ERRORBOX)

    def run(self, doc, action):
        url = doc.URL
        location = urlsplit(url)
        if location.scheme != "file" or location.netloc not in ("", "localhost"):
            raise RuntimeError(self.text["document.saveLocalFirst"])
        path = uno.fileUrlToSystemPath(url)
        if not path.lower().endswith((".docx", ".odt")) or not os.path.isfile(path):
            raise RuntimeError(self.text["document.saveLocalFirst"])
        state = self.call("status", document=path)
        if state.get("session"):
            raise RuntimeError(self.text["document.sessionFile"])
        if state.get("review"):
            raise RuntimeError(self.text["document.useOriginalHere"])
        if action == "commit":
            if doc.isReadonly():
                raise RuntimeError(self.text["document.readOnlySave"])
            message = self.prompt(state["view"]["commitDialog"])
            if message is None:
                return
            if not message.strip():
                raise RuntimeError(self.text["emptyMessage"])
            if doc.isModified():
                doc.store()
            if doc.isModified() or doc.URL != url:
                raise RuntimeError(self.text["document.notSaved"])
            result = self.call("commit", document=path, message=message, author=getpass.getuser(),
                               expectedHead=state["head"], expectedBranch=state["branch"])
            self.notify(result["message"])
            return

        history = state["history"]
        if not history:
            self.notify(self.text["history.noCommit"])
            return
        title = self.text["history.header"].format(Path(path).name, state["branch"])
        if action == "create":
            name = self.dialog(self.text[action], self.text["common.ok"], 70, [
                ("label", "FixedText", 8, 7, 284, 10, dict(Label=self.text["branch.nameLabel"])),
                ("name", "Edit", 8, 21, 284, 15, {}),
            ], lambda dialog: dialog.getControl("name").Text.strip())
            if name:
                self.notify(self.call("branch/create", document=path, name=name, revision=state["head"])["message"])
            return
        if action in ("switch", "delete"):
            deleting = action == "delete"
            if deleting:
                names = self.call("branch/deletable", document=path)["branches"]
            else:
                names = [name for name in state["branches"]
                         if name != state["branch"] and not name.startswith("refs/remotes/")]
            if not names:
                self.notify(self.text["branch.noneDeletable" if deleting else "noBranches"])
                return
            hint = self.text["branch.deleteHint" if deleting else "branch.switchHint"].format(state["branch"])
            index = self.choose(title, names, hint, self.text[action])
            if index is None or not self.confirm(self.text[action + "Ask"].format(names[index])):
                return
            if deleting:
                self.notify(self.call("branch/delete", document=path, name=names[index])["message"])
            else:
                self.replace(doc, state, "branch/switch", name=names[index])
            return
        history = self.call("history", document=path, branch=state["branch"])["history"]
        if not history or history[0]["id"] != state["head"]:
            raise RuntimeError(self.text["clean"])
        hint = self.text["history.hintRestore"] if action == "restore" else self.text[action]
        ok = self.text["history.openPreview"] if action == "history" else self.text[action]
        index = self.choose(title, [r["label"] for r in history], hint, ok)
        if index is None:
            return
        revision = history[index]["id"]
        if action == "restore":
            if self.confirm(self.text["version.restoreConfirm"]):
                self.replace(doc, state, "version/restore", revision=revision)
            return
        filename = self.call("version/preview", document=path, revision=revision)["file"]
        if action == "history":
            self.preview(filename)
            return
        old = None
        try:
            old = self.preview(filename, hidden=True)
            lines = difflib.unified_diff(old.Text.String.splitlines(), doc.Text.String.splitlines(),
                                         self.text["old"], self.text["new"], lineterm="")
            text = "\n".join(lines) or self.text["identical"]
        finally:
            if old is not None:
                old.close(True)
            discard_comparison(filename, revision)
        self.dialog(title, self.text["common.close"], 210, [
            ("diff", "Edit", 8, 8, 284, 174, dict(Text=text, ReadOnly=True, MultiLine=True, VScroll=True)),
        ], lambda dialog: None)

    def confirm(self, message):
        box = self.parent.Toolkit.createMessageBox(
            self.parent, QUERYBOX, BUTTONS_YES_NO | DEFAULT_BUTTON_NO, "WordGit", message)
        try:
            return box.execute() == YES
        finally:
            box.dispose()

    def replace(self, doc, state, endpoint, **params):
        # The service holds the repo lock and staged file across close/apply/reopen.
        url = doc.URL
        path = uno.fileUrlToSystemPath(url)
        controllers = doc.getControllers()
        controllers.nextElement()
        if (doc.isModified() or doc.isReadonly() or controllers.hasMoreElements()
                or state["workingState"] != "clean" or Path(path).is_symlink()):
            raise RuntimeError(self.text["clean"])
        try:
            info = json.loads((runtime() / "service.json").read_text(encoding="utf-8"))
        except (OSError, ValueError):
            raise RuntimeError(self.text["serve"]) from None

        def post(action, **body):
            client = http.client.HTTPConnection("127.0.0.1", int(info["port"]), timeout=60)
            try:
                client.request("POST", "/api/v1/" + action, json.dumps(body).encode(),
                               {"Content-Type": "application/json", "x-wordgit-token": info["token"]})
                response = client.getresponse()
                result = json.load(response)
                if response.status != 200:
                    raise RuntimeError(result.get("error", self.text["service.badData"]))
                return result
            finally:
                client.close()

        current = post("status", document=path)
        if any(current.get(k) != state[k] for k in ("branch", "head", "workingState", "repository")):
            raise RuntimeError(self.text["clean"])
        plan = post(endpoint, document=path, author=getpass.getuser(), **params)
        if plan.get("unchanged"):
            self.notify(plan["message"])
            return
        try:
            if doc.isModified() or doc.URL != url or plan["document"] != path:
                raise RuntimeError(self.text["clean"])
            doc.close(False)
        except Exception:
            post("plan/cancel", plan=plan["plan"])
            raise
        try:
            result = post("plan/apply", plan=plan["plan"])
        finally:
            reopened = self.load(path, False, False)
            if not reopened:
                raise RuntimeError(self.text["reopen"].format(path))
            self.parent = reopened.CurrentController.Frame.ContainerWindow
        self.notify(result["message"])

    def load(self, path, readonly, hidden):
        options = (PropertyValue(Name="ReadOnly", Value=readonly),
                   PropertyValue(Name="Hidden", Value=hidden),
                   PropertyValue(Name="MacroExecutionMode", Value=uno.Any("short", NEVER_EXECUTE)),
                   PropertyValue(Name="UpdateDocMode", Value=uno.Any("short", NO_UPDATE)))
        return self.desktop.loadComponentFromURL(uno.systemPathToFileUrl(path), "_blank", 0, options)

    def preview(self, path, hidden=False):
        doc = self.load(path, True, hidden)
        if not doc or not doc.isReadonly():
            if doc:
                doc.close(True)
            raise RuntimeError(self.text["previewFailed"])
        return doc

    def notify(self, message, kind=INFOBOX):
        box = self.parent.Toolkit.createMessageBox(self.parent, kind, 1, "WordGit", message)
        try:
            box.execute()
        finally:
            box.dispose()

    def dialog(self, title, ok, height, controls, read):
        model = self.create("awt.UnoControlDialogModel")
        model.Title, model.Width, model.Height = title, 300, height
        for index, (name, kind, x, y, width, size, properties) in enumerate(controls + [
            ("ok", "Button", 144, height - 23, 80, 15, dict(Label=ok, PushButtonType=1, DefaultButton=True)),
            ("cancel", "Button", 228, height - 23, 64, 15, dict(Label=self.text["common.cancel"], PushButtonType=2)),
        ]):
            item = model.createInstance("com.sun.star.awt.UnoControl" + kind + "Model")
            item.Name, item.TabIndex = name, index
            item.PositionX, item.PositionY, item.Width, item.Height = x, y, width, size
            for key, value in properties.items():
                setattr(item, key, value)
            model.insertByName(name, item)
        dialog = self.create("awt.UnoControlDialog")
        try:
            dialog.setModel(model)
            dialog.createPeer(self.parent.Toolkit, self.parent)
            if dialog.execute() == 1:
                return read(dialog)
        finally:
            dialog.dispose()

    def prompt(self, view):
        def read(dialog):
            subject = dialog.getControl("subject").Text.strip()
            details = dialog.getControl("details").Text.strip()
            return subject + "\n\n" + details if subject and details else subject

        return self.dialog(view["title"], view["ok"], 123, [
            ("title", "FixedText", 8, 7, 284, 10, dict(Label=self.text["commit.subjectLabel"])),
            ("subject", "Edit", 8, 19, 284, 15, dict(Text=view["defaultMessage"])),
            ("label", "FixedText", 8, 39, 284, 10, dict(Label=self.text["commit.detailLabel"])),
            ("details", "Edit", 8, 51, 284, 43, dict(MultiLine=True, VScroll=True)),
        ], read)

    def choose(self, title, labels, hint, ok):
        def read(dialog):
            index = dialog.getControl("versions").getSelectedItemPos()
            return index if index >= 0 else None

        return self.dialog(title, ok, 185, [
            ("hint", "FixedText", 8, 7, 284, 11, dict(Label=hint)),
            ("versions", "ListBox", 8, 21, 284, 135, dict(
                StringItemList=tuple(labels), SelectedItems=(0,), Dropdown=False)),
        ], read)


g_ImplementationHelper = unohelper.ImplementationHelper()
g_ImplementationHelper.addImplementation(Writer, "org.wordgit.Writer", ("org.wordgit.Writer",))
