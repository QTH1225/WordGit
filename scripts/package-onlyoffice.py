"""Pack the Desktop Editors panel. The companion stays outside the editor."""
import json
from pathlib import Path
import sys
from zipfile import ZIP_DEFLATED, ZipFile

root = Path(__file__).resolve().parents[1]
strings = {lang: json.loads((root / "shared/i18n" / lang / "onlyoffice.json").read_text(encoding="utf-8"))
           for lang in ("en", "zh-CN")}
if strings["en"].keys() != strings["zh-CN"].keys():
    raise ValueError("Missing ONLYOFFICE translations")
output = Path(sys.argv[1])
output.parent.mkdir(parents=True, exist_ok=True)
with ZipFile(output, "w", compression=ZIP_DEFLATED) as archive:
    for name in ("config.json", "index.html", "panel.js", "icon.svg"):
        archive.write(root / "addins/onlyoffice" / name, name)
    archive.writestr("strings.js", "window.WordGitStrings = " + json.dumps(strings) + ";\n")
