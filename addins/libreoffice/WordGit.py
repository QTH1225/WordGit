"""WordGit for LibreOffice Writer. All repository operations use the Rust CLI."""
import getpass
import json
import os
from pathlib import Path
import shutil
import subprocess
from urllib.parse import urlsplit

import uno
import unohelper
from com.sun.star.task import XJobExecutor
from com.sun.star.beans import PropertyValue
from com.sun.star.awt.MessageBoxType import ERRORBOX, INFOBOX
from com.sun.star.document.MacroExecMode import NEVER_EXECUTE
from com.sun.star.document.UpdateDocMode import NO_UPDATE


def executable():
    explicit = os.getenv("WORDGIT_BIN")
    if explicit:
        return explicit if os.path.isabs(explicit) else None
    home = Path(os.getenv("WORDGIT_HOME") or Path.home() / ".local/share/WordGit")
    for path in (home / "app/wordgit", Path.home() / ".local/bin/wordgit"):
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
        if action not in ("commit", "history"):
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
        if not path.lower().endswith(".docx") or not os.path.isfile(path):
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
        else:
            history = state["history"]
            if not history:
                self.notify(self.text["history.noCommit"])
                return
            title = self.text["history.header"].format(Path(path).name, state["branch"])
            index = self.choose(title, history)
            if index is not None:
                preview = self.call("version/preview", document=path, revision=history[index]["id"])
                self.preview(preview["file"])

    def preview(self, path):
        options = (PropertyValue(Name="ReadOnly", Value=True),
                   PropertyValue(Name="MacroExecutionMode", Value=uno.Any("short", NEVER_EXECUTE)),
                   PropertyValue(Name="UpdateDocMode", Value=uno.Any("short", NO_UPDATE)))
        doc = self.desktop.loadComponentFromURL(uno.systemPathToFileUrl(path), "_blank", 0, options)
        if not doc or not doc.isReadonly():
            if doc:
                doc.close(True)
            raise RuntimeError(self.text["previewFailed"])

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

    def choose(self, title, history):
        def read(dialog):
            index = dialog.getControl("versions").getSelectedItemPos()
            return index if index >= 0 else None

        return self.dialog(title, self.text["history.openPreview"], 185, [
            ("hint", "FixedText", 8, 7, 284, 11, dict(Label=self.text["history.hintPreview"])),
            ("versions", "ListBox", 8, 21, 284, 135, dict(
                StringItemList=tuple(item["label"] for item in history), SelectedItems=(0,), Dropdown=False)),
        ], read)


g_ImplementationHelper = unohelper.ImplementationHelper()
g_ImplementationHelper.addImplementation(Writer, "org.wordgit.Writer", ("org.wordgit.Writer",))
