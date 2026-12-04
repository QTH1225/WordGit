#!/usr/bin/env node
// Generates the add-ins' shared UI files from ui/ribbon.json and ui/strings.zh.json:
//
//   ui/ribbon.json      -> src/RibbonMarkup.g.cs           (Word ribbon XML + icon table, used by RibbonDefinition / RibbonIcons)
//                       -> addin-wps/ribbon.xml            (WPS ribbon XML)
//                       -> addin-wps/js/ribbon-buttons.js  (WPS button id -> WordGit function and icon)
//   ui/strings.zh.json  -> src/UiText.g.cs                 (UiText.CommonCancel …, UiText.Format)
//                       -> addin-wps/js/strings.js         (WordGit.T("common.cancel"), data-text attributes)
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

function read(relative) {
    const text = fs.readFileSync(path.join(root, relative), "utf8");
    return text.charAt(0) === BOM ? text.slice(1) : text;
}

function readJson(relative) {
    try { return JSON.parse(read(relative)); }
    catch (error) { throw new Error(relative + ": " + error.message); }
}

const ribbon = readJson("ui/ribbon.json");
const strings = readJson("ui/strings.zh.json");
const errors = [];

// ---- validation ---------------------------------------------------------------------------------

const buttons = [];
const ids = new Set();
const icons = new Set();
function uniqueId(id, where) {
    if (!/^[A-Za-z][A-Za-z0-9]*$/.test(id || "")) errors.push(where + ": invalid id " + JSON.stringify(id));
    else if (ids.has(id)) errors.push(where + ": duplicate id " + id);
    ids.add(id);
}
uniqueId(ribbon.tab.id, "tab");
for (const group of ribbon.groups) {
    uniqueId(group.id, "group");
    for (const button of group.buttons) {
        uniqueId(button.id, "button");
        for (const field of ["label", "supertip"]) if (!button[field]) errors.push(button.id + ": missing " + field);
        const size = button.size || "large";
        if (size !== "large" && size !== "normal") errors.push(button.id + ": size must be large or normal");
        if (size === "normal" && String(button.label || "").indexOf("\n") >= 0)
            errors.push(button.id + ": normal button label must stay on one line");
        const plain = String(button.label || "").replace(/\n/g, "");
        if (size === "large" && FOUR_CJK.test(plain) && button.label !== plain.slice(0, 2) + "\n" + plain.slice(2))
            errors.push(button.id + ": large 4-CJK-character label must wrap after the 2nd character");
        if (!/^[a-z-]+$/.test(button.icon || ""))
            errors.push(button.id + ": missing valid icon name");
        else if (icons.has(button.icon))
            errors.push(button.id + ": duplicate icon " + button.icon);
        else {
            icons.add(button.icon);
            if (!fs.existsSync(path.join(root, "addin-wps", "images", button.icon + ".svg")))
                errors.push(button.id + ": missing addin-wps/images/" + button.icon + ".svg");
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

const keys = Object.keys(strings).filter(key => key.charAt(0) !== "$");
const csNames = new Map();
for (const key of keys) {
    if (!/^[a-z][A-Za-z0-9]*(\.[a-z][A-Za-z0-9]*)+$/.test(key)) errors.push("strings: key must look like group.name: " + key);
    const value = strings[key];
    if (typeof value !== "string" || !value) errors.push("strings: " + key + " must be a non-empty string");
    // C# String.Format and WordGit.T only understand {0}, {1}, ...; any other brace is a typo.
    else if (/[{}]/.test(value.replace(/\{\d\}/g, ""))) errors.push("strings: " + key + " has a brace that is not {n}");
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

// JSON.stringify leaves LINE / PARAGRAPH SEPARATOR raw, which older JS engines reject in literals.
function jsString(text) {
    return JSON.stringify(String(text)).split(LINE_SEPARATOR).join("\\u2028").split(PARAGRAPH_SEPARATOR).join("\\u2029");
}

// Word wraps short ribbon captions at any CJK character; single-line captions are joined with
// WORD JOINER (U+2060) so they stay on one line (large 4-character captions carry an explicit \n).
function wordLabel(label, size) {
    if ((size === "normal" ? NORMAL_CJK : SHORT_CJK).test(label)) return label.split("").join("&#x2060;");
    return xml(label.replace("{version}", "{WordGitVersion}"));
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
    lines.push('<customUI xmlns="http://schemas.microsoft.com/office/2006/01/customui">');
    lines.push('<ribbon><tabs><tab id="' + ribbon.tab.id + '" label="' + xml(ribbon.tab.label) + '">');
    for (const group of ribbon.groups) {
        lines.push('  <group id="' + group.id + '" label="' + xml(group.label) + '">');
        for (const button of group.buttons) {
            const size = button.size || "large";
            let attributes = 'id="' + button.id + '" label="' + wordLabel(button.label, size) + '" size="' + size +
                '" getImage="GetImage" onAction="' + button.word.onAction + '"';
            if (button.word.getEnabled) attributes += ' getEnabled="' + button.word.getEnabled + '"';
            lines.push("    <button " + attributes + ' supertip="' + xml(button.supertip) + '" />');
        }
        lines.push("  </group>");
    }
    lines.push("</tab></tabs></ribbon></customUI>");
    return lines;
}

const word = wordMarkup();
outputs["src/RibbonMarkup.g.cs"] = crlf([
    "// <auto-generated>" + HEADER + "ui/ribbon.json. Do not edit.</auto-generated>",
    "namespace WordGit",
    "{",
    "    // The Word ribbon XML and button icon metadata; RibbonDefinition.Markup() fills in {WordGitVersion}.",
    "    internal static class RibbonMarkup",
    "    {",
    "        internal const string Xml =",
    word.map((line, index) => index < word.length - 1
        ? "            " + csString(line + "\n") + " +"
        : "            " + csString(line) + ";").join("\n"),
    "",
    "        internal static readonly string[] ButtonIds = new[]",
    "        {",
    "            " + buttons.map(button => csString(button.id)).join(", "),
    "        };",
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

function wpsMarkup() {
    const lines = [];
    // No header comment: WPS reads this file as the add-in's ribbon and is kept to plain markup.
    lines.push('<customUI xmlns="http://schemas.microsoft.com/office/2006/01/customui" onLoad="OnAddinLoad">');
    lines.push('    <ribbon startFromScratch="false">');
    lines.push("        <tabs>");
    lines.push('            <tab id="' + ribbon.tab.id + '" label="' + xml(ribbon.tab.label) + '">');
    for (const group of ribbon.groups) {
        lines.push('                <group id="' + group.id + '" label="' + xml(group.label) + '">');
        for (const button of group.buttons) {
            // WPS has no {WordGitVersion} replacement; the version label comes from GetLabel.
            const label = button.label.indexOf("{version}") >= 0 ? 'getLabel="GetLabel"' : 'label="' + xml(button.label) + '"';
            lines.push('                    <button id="' + button.id + '" ' + label + ' size="' + (button.size || "large") +
                '" getImage="GetImage" onAction="OnAction" supertip="' + xml(button.supertip) + '"/>');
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

outputs["addin-wps/ribbon.xml"] = wpsMarkup();

outputs["addin-wps/js/ribbon-buttons.js"] = lf([
    "// " + HEADER + "ui/ribbon.json. Do not edit.",
    "// Ribbon button id -> the WordGit function it runs and its icon under images/.",
    "(function (global) {",
    '    "use strict";',
    "    var WG = global.WordGit = global.WordGit || {};",
    "    WG.ribbonButtons = {",
    buttons.map((button, index) => "        " + button.id + ": { action: " + jsString(button.wps.action) + ", icon: " +
        jsString(button.icon) + " }" + (index < buttons.length - 1 ? "," : "")).join("\n"),
    "    };",
    "})(window);",
    ""
]);

outputs["src/UiText.g.cs"] = crlf([
    "// <auto-generated>" + HEADER + "ui/strings.zh.json. Do not edit.</auto-generated>",
    "namespace WordGit",
    "{",
    "    // Interface text shared with the WPS add-in (addin-wps/js/strings.js). Edit ui/strings.zh.json,",
    "    // then run node scripts/generate-ui.js.",
    "    internal static class UiText",
    "    {",
    keys.map(key => "        internal const string " + csName(key) + " = " + csString(strings[key]) + ";").join("\n"),
    "",
    "        // Fills {0}, {1}, ... of a template.",
    "        internal static string Format(string template, params object[] values)",
    "        {",
    "            return System.String.Format(template, values);",
    "        }",
    "    }",
    "}",
    ""
]);

outputs["addin-wps/js/strings.js"] = lf([
    "// " + HEADER + "ui/strings.zh.json. Do not edit.",
    "// Interface text shared with the Word add-in (src/UiText.g.cs). Edit ui/strings.zh.json, then run",
    "// node scripts/generate-ui.js. Load before core.js; pages fill static text with WordGit.applyText().",
    "(function (global) {",
    '    "use strict";',
    "    var WG = global.WordGit = global.WordGit || {};",
    "    var TEXT = {",
    keys.map((key, index) => "        " + jsString(key) + ": " + jsString(strings[key]) + (index < keys.length - 1 ? "," : "")).join("\n"),
    "    };",
    "",
    "    // WordGit.T(\"key\", a, b) returns the text with {0}, {1} filled in.",
    "    WG.T = function (key) {",
    "        var text = TEXT[key], values = arguments;",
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

const csText = sources("src", [".cs"]).concat(sources("tests", [".cs"])).map(read).join("\n");
const jsText = sources("addin-wps", [".js", ".html"]).map(read).join("\n");
const KEY = /^[a-z][A-Za-z0-9]*(\.[a-z][A-Za-z0-9]*)+$/;
// Keys written literally: WordGit.T("group.name"…) and data-text="group.name" must exist …
const named = new Set();
jsText.replace(/\bT\(\s*"([^"]+)"/g, (match, key) => named.add(key));
jsText.replace(/data-text(?:-title|-placeholder|-aria)?="([^"]+)"/g, (match, key) => named.add(key));
for (const key of named) if (KEY.test(key) && !(key in strings)) errors.push("strings: addin-wps uses unknown key " + key);
// … and every key must be used: as UiText.Name in C#, or as a "group.name" literal in the WPS add-in
// (which also covers WordGit.T(flag ? "a.b" : "a.c")). Keys built at run time are listed in `$dynamic`.
const dynamic = new Set(strings.$dynamic || []);
for (const key of keys) {
    const inCs = new RegExp("\\bUiText\\." + csName(key) + "\\b").test(csText);
    const inJs = jsText.indexOf('"' + key + '"') >= 0 || dynamic.has(key);
    if (!inCs && !inJs) errors.push("strings: " + key + " is not used; remove it from ui/strings.zh.json");
}

// ---- write or check ---------------------------------------------------------------------------------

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
