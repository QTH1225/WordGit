#!/usr/bin/env node
// Generates the add-ins' shared UI files from shared/ribbon.json and shared/i18n/ resource files, and
// checks the kernel's resource files:
//
//   shared/ribbon.json + shared/i18n/*/ui.json -> addins/word/RibbonMarkup.g.cs       (Word ribbon XML per language + icon table)
//                                              -> addins/wps/ribbon.xml               (WPS ribbon XML, base language)
//                                              -> addins/wps/ribbon.<lang>.xml        (WPS ribbon XML per language; the kernel copies
//                                                                                      the chosen one over the installed ribbon.xml)
//                                              -> addins/wps/js/ribbon-buttons.js     (WPS button id -> WordGit function and icon)
//   shared/i18n/*/ui.json                      -> addins/word/UiText.g.cs             (UiText.CommonCancel …, UiText.Format, UiLanguage codes)
//                                              -> addins/wps/js/strings.js            (WordGit.T("common.cancel"), data-text attributes)
//   shared/i18n/*/kernel.json                  (checked only: the kernel embeds them; keys used as t!("…") in crates/)
//
// shared/i18n/zh-CN is the base language: every other language folder must have exactly the same keys
// and placeholders. Adding a language means adding a folder with ui.json and kernel.json.
//
//   node scripts/generate-ui.js          write the generated files
//   node scripts/generate-ui.js --check  fail if a generated file is stale or a string key is unknown or unused
//
// Plain Node.js without packages, so it runs on Windows (scripts/build.ps1) and in the Linux
// container (scripts/linux-tasks.sh check).
"use strict";

const fs = require("fs");
const path = require("path");

const root = path.resolve(__dirname, "..");
const check = process.argv.includes("--check");
const BOM = String.fromCharCode(0xFEFF);
const LINE_SEPARATOR = String.fromCharCode(0x2028);
const PARAGRAPH_SEPARATOR = String.fromCharCode(0x2029);
// Short single-line CJK captions (U+4E00..U+9FFF) joined with U+2060 in Word so they never wrap mid-word.
const SHORT_CJK = /^[一-鿿]{2,3}$/;
const NORMAL_CJK = /^[一-鿿]{2,4}$/;
const FOUR_CJK = /^[一-鿿]{4}$/;
const BASE = "zh-CN";

function read(relative) {
    const text = fs.readFileSync(path.join(root, relative), "utf8");
    return text.charAt(0) === BOM ? text.slice(1) : text;
}

function readJson(relative) {
    try { return JSON.parse(read(relative)); }
    catch (error) { throw new Error(relative + ": " + error.message); }
}

const errors = [];
const unused = [];
const ribbon = readJson("shared/ribbon.json");
// Base language first, then the others in name order; the index is UiLanguage.Index in C#.
const languages = [BASE].concat(fs.readdirSync(path.join(root, "shared", "i18n"), { withFileTypes: true })
    .filter(entry => entry.isDirectory() && entry.name !== BASE).map(entry => entry.name).sort());
for (const language of languages) if (!/^[a-z]{2}(-[A-Z]{2})?$/.test(language)) errors.push("shared/i18n: invalid language folder " + language);
const tables = {};
const kernelTables = {};
for (const language of languages) {
    tables[language] = readJson("shared/i18n/" + language + "/ui.json");
    kernelTables[language] = readJson("shared/i18n/" + language + "/kernel.json");
}
const strings = tables[BASE];

// {0}, {1} … in the add-ins (C# String.Format, WordGit.T); {name} in the kernel (t! macro).
function placeholders(text, named) {
    return (String(text).match(named ? /\{[a-z][A-Za-z0-9]*\}/g : /\{\d\}/g) || []).sort().join(",");
}

function checkTable(file, table, base, named, keyPattern, problems) {
    const baseKeys = Object.keys(base).filter(key => key.charAt(0) !== "$");
    for (const key of Object.keys(table)) {
        if (key.charAt(0) === "$") continue;
        if (!keyPattern.test(key)) problems.push(file + ": key must look like group.name: " + key);
        const value = table[key];
        if (typeof value !== "string" || !value) { problems.push(file + ": " + key + " must be a non-empty string"); continue; }
        const allowed = named ? /\{[a-z][A-Za-z0-9]*\}/g : (key.indexOf("ribbon.") === 0 ? /\{(\d|version)\}/g : /\{\d\}/g);
        if (/[{}]/.test(value.replace(allowed, ""))) problems.push(file + ": " + key + " has a brace that is not a placeholder");
        if (table !== base) {
            if (!(key in base)) problems.push(file + ": " + key + " is not in the " + BASE + " file");
            else if (placeholders(value, named) !== placeholders(base[key], named))
                problems.push(file + ": " + key + " placeholders differ from " + BASE);
        }
    }
    if (table !== base) for (const key of baseKeys) if (!(key in table)) problems.push(file + ": missing " + key);
}

// Problems of the kernel's files fail --check but do not block writing the add-in files.
const kernelProblems = [];
const UI_KEY = /^[a-z][A-Za-z0-9]*(\.[a-z][A-Za-z0-9]*)+$/;
const KERNEL_KEY = /^[a-z][A-Za-z0-9]*(\.[a-z][A-Za-z0-9]*)+$/;
for (const language of languages) {
    checkTable("shared/i18n/" + language + "/ui.json", tables[language], strings, false, UI_KEY, errors);
    checkTable("shared/i18n/" + language + "/kernel.json", kernelTables[language], kernelTables[BASE], true, KERNEL_KEY, kernelProblems);
}

// ---- validation ---------------------------------------------------------------------------------

const buttons = [];
const ids = new Set();
const icons = new Set();
const ribbonKeys = new Set();
function shortName(id) {
    const name = id.replace(/^WordGit/, "");
    return name.charAt(0).toLowerCase() + name.slice(1);
}
function text(language, key) {
    ribbonKeys.add(key);
    const value = tables[language][key];
    if (value === undefined && language === BASE) errors.push("ribbon: missing text " + key + " in shared/i18n/" + BASE + "/ui.json");
    return value || "";
}
function uniqueId(id, where) {
    if (!/^[A-Za-z][A-Za-z0-9]*$/.test(id || "")) errors.push(where + ": invalid id " + JSON.stringify(id));
    else if (ids.has(id)) errors.push(where + ": duplicate id " + id);
    ids.add(id);
}
uniqueId(ribbon.tab.id, "tab");
for (const group of ribbon.groups) {
    uniqueId(group.id, "group");
    group.key = "ribbonGroup." + (group.labelKey || shortName(group.id));
    text(BASE, group.key);
    for (const button of group.buttons) {
        uniqueId(button.id, "button");
        button.labelKey = "ribbon." + shortName(button.id);
        button.tipKey = "ribbonTip." + shortName(button.id);
        const size = button.size || "large";
        if (size !== "large" && size !== "normal") errors.push(button.id + ": size must be large or normal");
        for (const language of languages) {
            const label = text(language, button.labelKey);
            text(language, button.tipKey);
            if (size === "normal" && label.indexOf("\n") >= 0)
                errors.push(button.id + ": normal button label must stay on one line (" + language + ")");
            const plain = label.replace(/\n/g, "");
            if (size === "large" && FOUR_CJK.test(plain) && label !== plain.slice(0, 2) + "\n" + plain.slice(2))
                errors.push(button.id + ": large 4-CJK-character label must wrap after the 2nd character (" + language + ")");
        }
        if (!/^[a-z-]+$/.test(button.icon || ""))
            errors.push(button.id + ": missing valid icon name");
        else if (icons.has(button.icon))
            errors.push(button.id + ": duplicate icon " + button.icon);
        else {
            icons.add(button.icon);
            if (!fs.existsSync(path.join(root, "addins", "wps", "images", button.icon + ".svg")))
                errors.push(button.id + ": missing addins/wps/images/" + button.icon + ".svg");
        }
        if (!button.word || !/^On[A-Za-z]+$/.test(button.word.onAction || ""))
            errors.push(button.id + ": word needs onAction (On...)");
        if (!button.wps || !/^[a-z][A-Za-z]+$/.test(button.wps.action || ""))
            errors.push(button.id + ": wps needs action");
        buttons.push(button);
    }
}

function csName(key) {
    return key.split(".").map(part => part.charAt(0).toUpperCase() + part.slice(1)).join("");
}

// Ribbon text is used by the markup generated here, not by name in the add-ins' code.
const keys = Object.keys(strings).filter(key => key.charAt(0) !== "$" && !/^ribbon(Group|Tip)?\./.test(key));
for (const key of Object.keys(strings))
    if (/^ribbon(Group|Tip)?\./.test(key) && !ribbonKeys.has(key)) errors.push("strings: " + key + " is not used by shared/ribbon.json");
const csNames = new Map();
for (const key of keys) {
    const name = csName(key);
    if (csNames.has(name)) errors.push("strings: " + key + " and " + csNames.get(name) + " both map to UiText." + name);
    csNames.set(name, key);
}

// ---- escaping -------------------------------------------------------------------------------------

function xml(text) {
    return String(text).replace(/&/g, "&amp;").replace(/</g, "&lt;").replace(/>/g, "&gt;").replace(/"/g, "&quot;").replace(/\n/g, "&#xA;");
}

function csString(text) {
    return '"' + String(text).replace(/\\/g, "\\\\").replace(/"/g, '\\"').replace(/\r/g, "\\r").replace(/\n/g, "\\n").replace(/\t/g, "\\t") + '"';
}

// JSON.stringify leaves LINE / PARAGRAPH SEPARATOR and invisible spacing characters raw;
// escaping them keeps generated JS files readable in diffs and safe across older JS engines.
function jsString(text) {
    return JSON.stringify(String(text))
        .split(LINE_SEPARATOR).join("\\u2028")
        .split(PARAGRAPH_SEPARATOR).join("\\u2029")
        .split("\u2800").join("\\u2800")
        .split("\u00A0").join("\\u00A0")
        .split("\u200A").join("\\u200A");
}

// Word wraps short ribbon captions at any CJK character; single-line captions are joined with
// WORD JOINER (U+2060) so they stay on one line (large 4-character captions carry an explicit \n).
function wordLabelText(label, size) {
    if ((size === "normal" ? NORMAL_CJK : SHORT_CJK).test(label)) return label.split("").join("\u2060");
    return label.replace("{version}", "{WordGitVersion}");
}

// C# sources keep CRLF in the working tree (.gitattributes); everything else uses LF.
function crlf(lines) {
    return lines.join("\n").replace(/\n/g, "\r\n");
}

function lf(lines) {
    return lines.join("\n");
}

// ---- generated files ------------------------------------------------------------------------------

const HEADER = "Generated by scripts/generate-ui.js from ";
const outputs = {};

function wordMarkup() {
    const lines = [];
    lines.push('<customUI xmlns="http://schemas.microsoft.com/office/2006/01/customui" onLoad="OnRibbonLoad">');
    lines.push('<ribbon><tabs><tab id="' + ribbon.tab.id + '" label="' + xml(ribbon.tab.label) + '">');
    for (const group of ribbon.groups) {
        lines.push('  <group id="' + group.id + '" getLabel="GetLabel">');
        for (const button of group.buttons) {
            const size = button.size || "large";
            let attributes = 'id="' + button.id + '" getLabel="GetLabel" size="' + size +
                '" getImage="GetImage" onAction="' + button.word.onAction + '"';
            if (button.word.getEnabled) attributes += ' getEnabled="' + button.word.getEnabled + '"';
            lines.push("    <button " + attributes + ' getSupertip="GetSupertip" />');
        }
        lines.push("  </group>");
    }
    lines.push("</tab></tabs></ribbon></customUI>");
    return lines;
}

function csConcat(lines, indent) {
    return lines.map((line, index) => indent + csString(index < lines.length - 1 ? line + "\n" : line)).join(" +\n");
}

const labelIds = [];
for (const group of ribbon.groups) {
    labelIds.push({ id: group.id, key: group.key, size: null });
    for (const button of group.buttons) labelIds.push({ id: button.id, key: button.labelKey, size: button.size || "large" });
}

outputs["addins/word/RibbonMarkup.g.cs"] = crlf([
    "// <auto-generated>" + HEADER + "shared/ribbon.json and shared/i18n/*/ui.json. Do not edit.</auto-generated>",
    "namespace WordGit",
    "{",
    "    // The Word ribbon XML (dynamic getLabel/getSupertip for instant language switching via IRibbonUI.Invalidate)",
    "    // and button icon metadata.",
    "    internal static class RibbonMarkup",
    "    {",
    "        internal static readonly string Xml =",
    csConcat(wordMarkup(), "            ") + ";",
    "",
    "        internal static readonly string[] GroupIds = new[]",
    "        {",
    "            " + ribbon.groups.map(group => csString(group.id)).join(", "),
    "        };",
    "",
    "        internal static readonly string[] ButtonIds = new[]",
    "        {",
    "            " + buttons.map(button => csString(button.id)).join(", "),
    "        };",
    "",
    "        private static readonly string[][] Labels = new[]",
    "        {",
    languages.map(language => "            // " + language + "\n            new[]\n            {\n" +
        labelIds.map(item => "                " + csString(item.size ? wordLabelText(text(language, item.key), item.size) : text(language, item.key)) + ",").join("\n") +
        "\n            }").join(",\n"),
    "        };",
    "",
    "        private static readonly string[][] Supertips = new[]",
    "        {",
    languages.map(language => "            // " + language + "\n            new[]\n            {\n" +
        buttons.map(button => "                " + csString(text(language, button.tipKey)) + ",").join("\n") +
        "\n            }").join(",\n"),
    "        };",
    "",
    "        internal static string LabelOf(string controlId)",
    "        {",
    "            var index = LabelIndexOf(controlId);",
    "            if (index < 0) return \"\";",
    "            return Labels[UiLanguage.Index][index].Replace(\"{WordGitVersion}\", AppInfo.DisplayVersion);",
    "        }",
    "",
    "        internal static string SupertipOf(string controlId)",
    "        {",
    "            var index = ButtonIndexOf(controlId);",
    "            return index < 0 ? \"\" : Supertips[UiLanguage.Index][index];",
    "        }",
    "",
    "        private static int LabelIndexOf(string controlId)",
    "        {",
    "            switch (controlId)",
    "            {",
    labelIds.map((item, index) => "                case " + csString(item.id) + ": return " + index + ";").join("\n"),
    "                default: return -1;",
    "            }",
    "        }",
    "",
    "        private static int ButtonIndexOf(string controlId)",
    "        {",
    "            switch (controlId)",
    "            {",
    buttons.map((button, index) => "                case " + csString(button.id) + ": return " + index + ";").join("\n"),
    "                default: return -1;",
    "            }",
    "        }",
    "",
    "        internal static string IconOf(string buttonId, out bool large)",
    "        {",
    "            switch (buttonId)",
    "            {",
    buttons.map(button => {
        const isLarge = (button.size || "large") === "large" ? "true" : "false";
        return "                case " + csString(button.id) + ": large = " + isLarge + "; return " + csString(button.icon) + ";";
    }).join("\n"),
    "                default: large = true; return \"about\";",
    "            }",
    "        }",
    "    }",
    "}",
    ""
]);

// Visual width (in Latin en-units; 1 CJK ~= 2.0, 1 U+2800 Braille blank ~= 1.28) used to
// center 2-line large captions and left-align 3-row vertical <box> stacks in WPS's Qt Ribbon.
function wpsVisualWidth(str) {
    let w = 0;
    for (let i = 0; i < str.length; i++) {
        const ch = str.charAt(i);
        const code = str.charCodeAt(i);
        if (code >= 0x2E80) w += 2.0;
        else if ("iltrfjI.,:;!|' ".indexOf(ch) >= 0) w += 0.55;
        else if ("mwMW".indexOf(ch) >= 0) w += 1.38;
        else if (ch >= "A" && ch <= "Z") w += 1.12;
        else w += 0.94;
    }
    return w;
}

function wpsCenterLead(delta) {
    let rem = delta / 2;
    let pad = "";
    while (rem >= 1.05) { pad += "\u2800"; rem -= 1.28; }
    while (rem >= 0.42) { pad += "\u00A0"; rem -= 0.55; }
    if (rem >= 0.16) pad += "\u200A";
    return pad;
}

function wpsLargeCaption(caption) {
    const plain = caption.replace(/\n/g, "");
    if (FOUR_CJK.test(plain)) return plain;
    if (caption.indexOf("\n") < 0) return caption;
    const parts = caption.split("\n");
    const widths = parts.map(wpsVisualWidth);
    const maxW = Math.max(...widths);
    return parts.map((line, i) => wpsCenterLead(maxW - widths[i]) + line).join(LINE_SEPARATOR);
}

function wpsGroupRuns(groupButtons) {
    const runs = [];
    let i = 0;
    while (i < groupButtons.length) {
        const size = groupButtons[i].size || "large";
        if (size === "normal") {
            const items = [];
            while (i < groupButtons.length && (groupButtons[i].size || "large") === "normal") {
                items.push(groupButtons[i]);
                i++;
            }
            runs.push({ box: items.length > 1, items });
        } else {
            runs.push({ box: false, items: [groupButtons[i]] });
            i++;
        }
    }
    return runs;
}

function wpsLabelsForLanguage(language) {
    const result = {};
    for (const group of ribbon.groups) {
        for (const run of wpsGroupRuns(group.buttons)) {
            if (run.box) {
                const raw = run.items.map(b => text(language, b.labelKey).replace("{version}", ""));
                const widths = raw.map(wpsVisualWidth);
                const maxW = Math.max(...widths);
                run.items.forEach((b, idx) => {
                    const diff = maxW - widths[idx];
                    const padCount = diff < 0.95 ? 0 : Math.max(0, Math.round(diff / 1.24));
                    result[b.id] = raw[idx] + "\u2800".repeat(padCount);
                });
            } else {
                const b = run.items[0];
                result[b.id] = wpsLargeCaption(text(language, b.labelKey));
            }
        }
    }
    return result;
}

function wpsMarkup(language) {
    const lines = [];
    // No header comment: WPS reads this file as the add-in's ribbon and is kept to plain markup.
    // Buttons use getLabel="GetLabel" so app.ribbonUI.Invalidate() switches languages live and
    // preserves U+2028 line breaks and <box boxStyle="vertical"> alignment across Windows/macOS/Linux.
    lines.push('<customUI xmlns="http://schemas.microsoft.com/office/2006/01/customui" onLoad="OnAddinLoad">');
    lines.push('    <ribbon startFromScratch="false">');
    lines.push("        <tabs>");
    lines.push('            <tab id="' + ribbon.tab.id + '" label="' + xml(ribbon.tab.label) + '">');
    for (const group of ribbon.groups) {
        lines.push('                <group id="' + group.id + '" label="' + xml(text(language, group.key)) + '">');
        let boxIndex = 0;
        for (const run of wpsGroupRuns(group.buttons)) {
            if (run.box) {
                boxIndex++;
                const boxId = group.id + (boxIndex > 1 ? "Box" + boxIndex : "Box");
                lines.push('                    <box id="' + boxId + '" boxStyle="vertical">');
                for (const button of run.items) {
                    lines.push('                        <button id="' + button.id + '" getLabel="GetLabel" size="' + (button.size || "large") +
                        '" getImage="GetImage" onAction="OnAction" supertip="' + xml(text(language, button.tipKey)) + '"/>');
                }
                lines.push("                    </box>");
            } else {
                const button = run.items[0];
                lines.push('                    <button id="' + button.id + '" getLabel="GetLabel" size="' + (button.size || "large") +
                    '" getImage="GetImage" onAction="OnAction" supertip="' + xml(text(language, button.tipKey)) + '"/>');
            }
        }
        lines.push("                </group>");
    }
    lines.push("            </tab>");
    lines.push("        </tabs>");
    lines.push("    </ribbon>");
    lines.push("</customUI>");
    lines.push("");
    return lf(lines);
}

outputs["addins/wps/ribbon.xml"] = wpsMarkup(BASE);
for (const language of languages) outputs["addins/wps/ribbon." + language + ".xml"] = wpsMarkup(language);

outputs["addins/wps/js/ribbon-buttons.js"] = lf([
    "// " + HEADER + "shared/ribbon.json and shared/i18n/*/ui.json. Do not edit.",
    "// Ribbon button id -> the WordGit function it runs, its icon under images/, and its localized WPS labels.",
    "(function (global) {",
    '    "use strict";',
    "    var WG = global.WordGit = global.WordGit || {};",
    "    WG.ribbonButtons = {",
    buttons.map((button, index) => "        " + button.id + ": { action: " + jsString(button.wps.action) + ", icon: " +
        jsString(button.icon) + " }" + (index < buttons.length - 1 ? "," : "")).join("\n"),
    "    };",
    "    WG.ribbonLabels = {",
    languages.map((language, langIdx) => {
        const lbls = wpsLabelsForLanguage(language);
        return "        " + jsString(language) + ": {\n" +
            buttons.map((button, index) => "            " + button.id + ": " + jsString(lbls[button.id]) +
                (index < buttons.length - 1 ? "," : "")).join("\n") +
            "\n        }" + (langIdx < languages.length - 1 ? "," : "");
    }).join("\n"),
    "    };",
    "})(window);",
    ""
]);

outputs["addins/word/UiText.g.cs"] = crlf([
    "// <auto-generated>" + HEADER + "shared/i18n/*/ui.json. Do not edit.</auto-generated>",
    "namespace WordGit",
    "{",
    "    // Interface text shared with the WPS add-in (addins/wps/js/strings.js), one table per language.",
    "    // Edit shared/i18n/<language>/ui.json, then run node scripts/generate-ui.js.",
    "    internal static class UiText",
    "    {",
    keys.map((key, index) => "        internal static string " + csName(key) + " { get { return Text(" + index + "); } }").join("\n"),
    "",
    "        private static string Text(int index)",
    "        {",
    "            return Tables[UiLanguage.Index][index];",
    "        }",
    "",
    "        private static readonly string[][] Tables = new[]",
    "        {",
    languages.map(language => "            // " + language + "\n            new[]\n            {\n" +
        keys.map(key => "                " + csString(tables[language][key]) + ",").join("\n") + "\n            }").join(",\n"),
    "        };",
    "",
    "        // Fills {0}, {1}, ... of a template.",
    "        internal static string Format(string template, params object[] values)",
    "        {",
    "            return System.String.Format(template, values);",
    "        }",
    "    }",
    "",
    "    internal static partial class UiLanguage",
    "    {",
    "        // Language folders under shared/i18n/; the base language comes first.",
    "        internal static readonly string[] Codes = new[] { " + languages.map(csString).join(", ") + " };",
    "    }",
    "}",
    ""
]);

outputs["addins/wps/js/strings.js"] = lf([
    "// " + HEADER + "shared/i18n/*/ui.json. Do not edit.",
    "// Interface text shared with the Word add-in (addins/word/UiText.g.cs), one table per language. Edit",
    "// shared/i18n/<language>/ui.json, then run node scripts/generate-ui.js. Load before core.js; pages fill",
    "// static text with WordGit.applyText().",
    "(function (global) {",
    '    "use strict";',
    "    var WG = global.WordGit = global.WordGit || {};",
    "    var LANGUAGES = [" + languages.map(jsString).join(", ") + "];",
    "    var TABLES = {",
    languages.map((language, languageIndex) => "        " + jsString(language) + ": {\n" +
        keys.map((key, index) => "            " + jsString(key) + ": " + jsString(tables[language][key]) + (index < keys.length - 1 ? "," : "")).join("\n") +
        "\n        }" + (languageIndex < languages.length - 1 ? "," : "")).join("\n"),
    "    };",
    "    var LANGUAGE_KEY = \"wordgit.language\";",
    "    var current = null;",
    "",
    "    function storage() {",
    "        var app = global.Application || (global.wps && global.wps.WpsApplication && global.wps.WpsApplication());",
    "        return app && app.PluginStorage;",
    "    }",
    "",
    "    // A language code from the kernel's settings (or \"auto\") -> one of LANGUAGES. \"auto\" follows",
    "    // the browser language; other languages fall back to English, then to the base language.",
    "    WG.resolveLanguage = function (setting) {",
    "        var wanted = setting && setting !== \"auto\" ? String(setting) : String((global.navigator && global.navigator.language) || \"\");",
    "        if (TABLES[wanted]) return wanted;",
    "        var prefix = wanted.toLowerCase().split(\"-\")[0];",
    "        for (var i = 0; i < LANGUAGES.length; i++) if (LANGUAGES[i].toLowerCase().split(\"-\")[0] === prefix) return LANGUAGES[i];",
    "        return TABLES.en ? \"en\" : LANGUAGES[0];",
    "    };",
    "",
    "    // The language in use. The add-in stores the kernel's effective language in PluginStorage",
    "    // (WordGit.setLanguage), so every page of this WPS session uses the same one.",
    "    WG.language = function () {",
    "        if (current) return current;",
    "        var stored = null;",
    "        try { stored = storage() && storage().getItem(LANGUAGE_KEY); } catch (e) { stored = null; }",
    "        current = WG.resolveLanguage(stored || \"auto\");",
    "        return current;",
    "    };",
    "",
    "    WG.setLanguage = function (code) {",
    "        var resolved = WG.resolveLanguage(code);",
    "        try { if (storage()) storage().setItem(LANGUAGE_KEY, resolved); } catch (e) { /* this page still switches */ }",
    "        var changed = resolved !== WG.language();",
    "        current = resolved;",
    "        return changed;",
    "    };",
    "",
    "    // Re-reads PluginStorage for open task panes so they pick up a language change live.",
    "    WG.syncLanguage = function () {",
    "        var stored = null;",
    "        try { stored = storage() && storage().getItem(LANGUAGE_KEY); } catch (e) { stored = null; }",
    "        var resolved = WG.resolveLanguage(stored || \"auto\");",
    "        if (resolved === current) return false;",
    "        current = resolved;",
    "        return true;",
    "    };",
    "",
    "    WG.languages = LANGUAGES.slice();",
    "",
    "    // WordGit.T(\"key\", a, b) returns the text with {0}, {1} filled in.",
    "    WG.T = function (key) {",
    "        var text = TABLES[WG.language()][key], values = arguments;",
    "        if (text === undefined) throw new Error(\"WordGit: unknown text \" + key);",
    "        return text.replace(/\\{(\\d)\\}/g, function (match, index) {",
    "            var value = values[+index + 1];",
    "            return value === undefined || value === null ? \"\" : String(value);",
    "        });",
    "    };",
    "",
    "    // Static page text: data-text sets the content, data-text-title / -placeholder / -aria the attribute.",
    "    var ATTRIBUTES = { \"data-text-title\": \"title\", \"data-text-placeholder\": \"placeholder\", \"data-text-aria\": \"aria-label\" };",
    "    WG.applyText = function (root) {",
    "        root = root || global.document;",
    "        if (root === global.document && root.documentElement) root.documentElement.lang = WG.language();",
    "        Array.prototype.forEach.call(root.querySelectorAll(\"[data-text]\"), function (node) {",
    "            node.textContent = WG.T(node.getAttribute(\"data-text\"));",
    "        });",
    "        Object.keys(ATTRIBUTES).forEach(function (source) {",
    "            Array.prototype.forEach.call(root.querySelectorAll(\"[\" + source + \"]\"), function (node) {",
    "                node.setAttribute(ATTRIBUTES[source], WG.T(node.getAttribute(source)));",
    "            });",
    "        });",
    "    };",
    "})(window);",
    ""
]);

// ---- key usage --------------------------------------------------------------------------------------

function sources(folder, extensions) {
    const found = [];
    for (const entry of fs.readdirSync(path.join(root, folder), { withFileTypes: true })) {
        const relative = folder + "/" + entry.name;
        if (entry.isDirectory()) found.push(...sources(relative, extensions));
        else if (extensions.some(extension => entry.name.endsWith(extension)) && !outputs[relative]) found.push(relative);
    }
    return found;
}

const csText = sources("addins/word", [".cs"]).concat(sources("tests", [".cs"])).map(read).join("\n");
const jsText = sources("addins/wps", [".js", ".html"]).map(read).join("\n");
const KEY = /^[a-z][A-Za-z0-9]*(\.[a-z][A-Za-z0-9]*)+$/;
// Keys written literally: WordGit.T("group.name"…) and data-text="group.name" must exist …
const named = new Set();
jsText.replace(/\bT\(\s*"([^"]+)"/g, (match, key) => named.add(key));
jsText.replace(/data-text(?:-title|-placeholder|-aria)?="([^"]+)"/g, (match, key) => named.add(key));
for (const key of named) if (KEY.test(key) && !(key in strings)) errors.push("strings: addins/wps uses unknown key " + key);
// … and every key must be used: as UiText.Name in C#, or as a "group.name" literal in the WPS add-in
// (which also covers WordGit.T(flag ? "a.b" : "a.c")). Keys built at run time are listed in `$dynamic`.
const dynamic = new Set(strings.$dynamic || []);
for (const key of keys) {
    const inCs = new RegExp("\\bUiText\\." + csName(key) + "\\b").test(csText);
    const inJs = jsText.indexOf('"' + key + '"') >= 0 || dynamic.has(key);
    if (!inCs && !inJs) unused.push("strings: " + key + " is not used; remove it from shared/i18n/*/ui.json");
}

// Kernel text: t!("group.name" …) in crates/ must exist, and every key must be used (or listed in
// `$dynamic` of shared/i18n/zh-CN/kernel.json).
// Doc and line comments (examples in i18n.rs) do not count as uses.
const rustText = sources("crates", [".rs"]).map(read).join("\n").split("\n").filter(line => !/^\s*\/\//.test(line)).join("\n");
const kernelBase = kernelTables[BASE];
const kernelUsed = new Set();
rustText.replace(/\bt!\(\s*"([^"]+)"/g, (match, key) => kernelUsed.add(key));
for (const key of kernelUsed) if (!(key in kernelBase)) kernelProblems.push("kernel: crates use unknown key " + key + " (shared/i18n/" + BASE + "/kernel.json)");
const kernelDynamic = new Set(kernelBase.$dynamic || []);
for (const key of Object.keys(kernelBase)) {
    if (key.charAt(0) === "$" || kernelUsed.has(key) || kernelDynamic.has(key)) continue;
    if (!kernelDynamicPrefix(key, kernelDynamic)) unused.push("kernel: " + key + " is not used; remove it from shared/i18n/*/kernel.json");
}
// `$dynamic` may list prefixes ending in "." for keys built at run time (e.g. "hint.").
function kernelDynamicPrefix(key, entries) {
    for (const entry of entries) if (entry.endsWith(".") && key.indexOf(entry) === 0) return true;
    return false;
}

// ---- write or check ---------------------------------------------------------------------------------

// Unused keys fail --check; while writing they are only reported, so text can be added before the
// code that uses it.
if (check) errors.push(...unused, ...kernelProblems);
else for (const warning of unused.concat(kernelProblems)) console.warn("generate-ui: warning: " + warning);

if (errors.length) {
    for (const error of errors) console.error("generate-ui: " + error);
    process.exit(1);
}

const normalize = text => text.replace(/\r\n/g, "\n");
const stale = [];
for (const relative of Object.keys(outputs)) {
    const file = path.join(root, relative);
    const current = fs.existsSync(file) ? fs.readFileSync(file, "utf8") : null;
    if (current !== null && normalize(current) === normalize(outputs[relative])) continue;
    if (check) stale.push(relative);
    else {
        fs.writeFileSync(file, outputs[relative], "utf8");
        console.log("generate-ui: wrote " + relative);
    }
}
if (stale.length) {
    console.error("generate-ui: generated files are out of date, run node scripts/generate-ui.js: " + stale.join(", "));
    process.exit(1);
}
console.log("generate-ui: " + Object.keys(outputs).length + " generated files are up to date (" + buttons.length +
    " ribbon buttons, " + keys.length + " strings).");
