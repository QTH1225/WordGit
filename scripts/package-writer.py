"""Build a LibreOffice extension using the same messages as the other editors."""
import json
from pathlib import Path
import sys
from xml.sax.saxutils import escape
from zipfile import ZIP_DEFLATED, ZipFile

ROOT = Path(__file__).resolve().parents[1]
SOURCE = ROOT / "addins/libreoffice"
LANGUAGES = {"en": "en-US", "zh-CN": "zh-CN"}
UI_KEYS = (
    "common.cancel", "commit.subjectLabel", "commit.detailLabel", "document.saveLocalFirst",
    "document.readOnlySave", "document.notSaved", "document.sessionFile", "document.useOriginalHere",
    "history.header", "history.openPreview", "history.hintPreview", "history.noCommit",
    "branch.nameLabel", "branch.switchHint", "branch.noneDeletable", "branch.deleteHint",
    "version.restoreConfirm", "history.hintRestore", "common.ok", "common.close", "service.timeout", "service.badData",
)


def messages(language):
    folder = ROOT / "shared/i18n" / language
    texts = json.loads((folder / "writer.json").read_text(encoding="utf-8"))
    ui = json.loads((folder / "ui.json").read_text(encoding="utf-8"))
    kernel = json.loads((folder / "kernel.json").read_text(encoding="utf-8"))
    texts.update({key: ui[key] for key in UI_KEYS})
    texts["emptyMessage"] = kernel["projectCommit.emptyMessage"]
    return texts


def build(output, version):
    translations = {lang: messages(lang) for lang in LANGUAGES}
    if translations["en"].keys() != translations["zh-CN"].keys():
        raise ValueError("Writer translations must have matching keys")
    menu = (SOURCE / "Addons.xcu").read_text(encoding="utf-8")
    for action in ("commit", "history", "compare", "create", "switch", "delete", "restore"):
        titles = "".join(f'<value xml:lang="{tag}">{escape(translations[lang][action])}</value>'
                         for lang, tag in LANGUAGES.items())
        menu = menu.replace(f"@{action}@", titles)
    descriptor = (SOURCE / "description.xml").read_text(encoding="utf-8")
    output.parent.mkdir(parents=True, exist_ok=True)
    with ZipFile(output, "w", compression=ZIP_DEFLATED) as archive:
        archive.write(SOURCE / "META-INF/manifest.xml", "META-INF/manifest.xml")
        archive.write(SOURCE / "WordGit.py", "WordGit.py")
        archive.writestr("strings.json", json.dumps(translations, ensure_ascii=False))
        archive.writestr("Addons.xcu", menu)
        archive.writestr("description.xml", descriptor.replace("@VERSION@", version))


if __name__ == "__main__":
    import tomllib
    build(Path(sys.argv[1]), tomllib.loads((ROOT / "Cargo.toml").read_text())["workspace"]["package"]["version"])
