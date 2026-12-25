// WordGit for WPS Writer — shared core used by the hidden main page, the task pane and dialogs.
//
// Talks to the local WordGit service (see crates/wordgit) and wraps the WPS document APIs that
// WordGit needs. Rules learned from probing WPS (docs/RUST_PLAN.md):
//  - In WPS's default single-window mode, opening/closing several documents in one synchronous
//    run crashes WPS. Every document operation here is async and yields to the event loop
//    between steps (`settle()`).
//  - JS can only pass positional arguments; CompareDocuments follows Word's order exactly
//    (CompareComments at arg 13, CompareMoves at arg 14 / 0-based index 13).
(function (global) {
    "use strict";

    var WG = global.WordGit = global.WordGit || {};
    var DEFAULT_PORT = 47821;
    var isMac = /^Mac/i.test((global.navigator && global.navigator.platform) || "");
    WG.isMac = isMac;
    WG.modKey = isMac ? "⌘" : "Ctrl";
    WG.dialogScale = function () { return isMac ? 1 : (global.devicePixelRatio || 1); };

    WG.app = function () {
        return global.Application || (global.wps && global.wps.WpsApplication && global.wps.WpsApplication());
    };

    WG.baseUrl = function () {
        var href = String(location.href || "").split("?")[0].split("#")[0];
        var folder = href.substring(0, href.lastIndexOf("/") + 1);
        // Pages under ui/ resolve against the add-in root; keep valid URL percent-encoding intact.
        return folder.replace(/ui\/$/, "");
    };

    WG.errorText = function (error) {
        if (!error) return WG.T("error.unknown");
        return String(error.message || error.description || error);
    };

    // Error codes and troubleshooting hints come from the kernel (crates/wordgit/src/hints.rs):
    // `WG.call` keeps `code`/`hint` of an error response on the thrown error, and errors raised
    // here (WPS COM failures, file paths, fetch failures) are classified through `ui/hint`. The
    // only rule kept locally is "the kernel is unreachable", which the kernel cannot answer.

    // { code, hint } of an error; `hint` is "" when there is nothing to add.
    WG.errorDetails = async function (error) {
        if (error && error.code) return { code: error.code, hint: error.hint || "" };
        try {
            var result = await WG.call("ui/hint", { message: WG.errorText(error) }, { timeout: 1500 });
            return { code: result.code || "unknown", hint: result.hint || "" };
        } catch (e) {
            return { code: "unknown", hint: "" }; // best effort: show the message alone
        }
    };

    WG.formatError = async function (error) {
        var text = WG.errorText(error);
        var details = await WG.errorDetails(error);
        return details.hint ? text + "\n\n" + WG.T("error.hint", details.hint) : text;
    };

    WG.scrubSecrets = function (text) {
        var out = String(text == null ? "" : text);
        var home = WG.homePath ? WG.homePath() : "";
        if (home && home.length > 2) {
            out = out.split(home).join("~");
        }
        out = out.replace(/(Bearer\s+)[A-Za-z0-9._\-+/=]{8,}/gi, "$1[REDACTED]");
        out = out.replace(/(x-wordgit-token\s*[:=]\s*)[^\s,;"']+/gi, "$1[REDACTED]");
        out = out.replace(/\b(sk-[A-Za-z0-9_\-]{12,}|gh[pou]_[A-Za-z0-9]{12,}|glpat-[A-Za-z0-9_\-]{12,})\b/g, "[REDACTED]");
        out = out.replace(/(https?:\/\/)([^/\s:@]+):([^/\s@]+)@/gi, "$1[REDACTED]:[REDACTED]@");
        return out;
    };

    // `settings` is the kernel's settings/get result (null when it could not be read).
    WG.buildDiagnosticReport = function (info, error, settings) {
        var ai = settings && settings.ai;
        var unknown = WG.T("common.unknown");
        var lines = [
            WG.T("report.title"),
            WG.T("report.time", new Date().toISOString()),
            WG.T("report.version", global.WORDGIT_VERSION || "unknown"),
            WG.T("report.platform", (global.navigator && global.navigator.platform) || "unknown"),
            WG.T("report.service", info ? WG.T("report.connected", info.version, info.os, info.arch) :
                WG.T("report.disconnected", WG.scrubSecrets(error || ""))),
            WG.T("report.dataDirectory", info ? WG.scrubSecrets(info.dataDirectory || info.home || "") : unknown),
            WG.T("report.git", info && info.git ? info.git.describe || "" : unknown),
            WG.T("report.logDirectory", info && info.logDirectory ? WG.scrubSecrets(info.logDirectory) : unknown),
            WG.T("report.ai", !ai ? unknown : WG.isAiConfigured(ai) ? WG.T("report.aiConfigured", ai.model) : WG.T("report.aiLocal"))
        ];
        var paneError = WG.clientLog();
        if (paneError) lines.push(WG.T("report.paneError", paneError));
        return lines.join("\n");
    };

    // Recent WPS-side errors (the task pane records its last uncaught error), redacted.
    WG.clientLog = function () {
        try {
            var paneError = WG.app().PluginStorage.getItem("wordgit.pane.error");
            return paneError ? WG.scrubSecrets(paneError) : "";
        } catch (e) { return ""; }
    };

    // diagnostics/export: the kernel redacts the report again and zips it with its own logs.
    // Resolves to { file, folder, entries }.
    WG.exportDiagnostics = function (report) {
        return WG.call("diagnostics/export", { report: report, clientLog: WG.clientLog(), client: "wps" });
    };

    WG.copyText = async function (text) {
        if (global.navigator && global.navigator.clipboard && global.navigator.clipboard.writeText) {
            try {
                await global.navigator.clipboard.writeText(text);
                return;
            } catch (e) { /* embedded WebView / file:// may reject clipboard API; fall back below */ }
        }
        var area = global.document.createElement("textarea");
        area.value = text;
        area.style.position = "fixed";
        area.style.opacity = "0";
        global.document.body.appendChild(area);
        area.focus();
        area.select();
        var copied = false;
        try { copied = !!global.document.execCommand("copy"); }
        finally { global.document.body.removeChild(area); }
        if (!copied) throw new Error("copy failed");
    };

    // OAAssist.ShellExecute hands a folder to the system file manager (Explorer, xdg-open, Finder).
    // Newer WPS builds may ignore it without an error (docs/RUST_PLAN.md); false when it threw.
    WG.openFolder = function (folder) {
        try {
            WG.app().OAAssist.ShellExecute(folder);
            return true;
        } catch (e) { return false; }
    };

    // ---- settings (kept by the kernel, shared with Word) ------------------------------------
    //
    // settings/get → { language, effectiveLanguage, languages, author, ai: { baseUrl, model, style,
    // hasApiKey }, updates: { beta }, reminder, secretProtection }. The API key itself never
    // reaches PluginStorage: settings/secret returns it only right before an AI request.

    var LEGACY_AI_KEY = "wordgit.ai.settings";

    function pluginStorage() {
        try { return WG.app().PluginStorage; } catch (e) { return null; }
    }

    // Older versions kept the AI configuration (key included) in PluginStorage. Hand it to the
    // kernel once when the kernel has none, and drop the local copy in any case.
    async function migrateLegacyAi(settings) {
        var store = pluginStorage(), raw = null;
        try { raw = store && store.getItem(LEGACY_AI_KEY); } catch (e) { raw = null; }
        if (!raw) return settings;
        var ai = settings.ai || {};
        if (!ai.baseUrl && !ai.hasApiKey) {
            var legacy = null;
            try { legacy = JSON.parse(raw); } catch (e) { legacy = null; }
            if (legacy && (legacy.baseUrl || legacy.apiKey)) {
                try {
                    settings = await WG.call("settings/set", { ai: {
                        baseUrl: String(legacy.baseUrl || "").trim(),
                        model: String(legacy.model || "").trim(),
                        style: legacy.style === "concise" ? "concise" : "detailed",
                        apiKey: String(legacy.apiKey || "").trim()
                    } });
                    settings.migrated = true;
                } catch (error) {
                    // Keep the local copy until the kernel can be reached; drop values it rejects.
                    if (error && error.code === "unreachable") throw error;
                }
            }
        }
        try { store.removeItem(LEGACY_AI_KEY); } catch (e) { /* removed next time */ }
        return settings;
    }

    var THEME_KEY = "wordgit.theme";
    var RECENT_CLOSED_KEY = "wordgit.recentClosedLimit";
    var PANE_LAYOUT_KEY = "wordgit.paneLayout";
    var DEFAULT_RECENT_CLOSED_LIMIT = 10;
    var MAX_RECENT_CLOSED_LIMIT = 50;
    var MIN_PANE_SPLIT = 15;
    var MAX_PANE_SPLIT = 85;
    var DEFAULT_WORKSPACE_SPLIT = 66;
    var DEFAULT_HISTORY_SPLIT = 42;

    WG.normalizePaneLayout = function (panes, base) {
        var src = panes || {};
        var fallback = base || {};
        var wsDock = src.workspaceDock || fallback.workspaceDock;
        var histDock = src.historyDock || fallback.historyDock;
        var tabsPos = src.tabsPosition || fallback.tabsPosition;
        var wsOrder = src.workspaceOrder || fallback.workspaceOrder;
        var histOrder = src.historyOrder || fallback.historyOrder;
        var hideSingle = typeof src.hideSingleTopTab === "boolean"
            ? src.hideSingleTopTab
            : !!fallback.hideSingleTopTab;
        var rawWsSplit = typeof src.workspaceSplit === "number" && isFinite(src.workspaceSplit)
            ? Math.round(src.workspaceSplit)
            : (typeof fallback.workspaceSplit === "number" && isFinite(fallback.workspaceSplit) ? Math.round(fallback.workspaceSplit) : DEFAULT_WORKSPACE_SPLIT);
        var rawHistSplit = typeof src.historySplit === "number" && isFinite(src.historySplit)
            ? Math.round(src.historySplit)
            : (typeof fallback.historySplit === "number" && isFinite(fallback.historySplit) ? Math.round(fallback.historySplit) : DEFAULT_HISTORY_SPLIT);
        return {
            workspaceDock: wsDock === "right" ? "right" : "left",
            historyDock: histDock === "left" ? "left" : "right",
            tabsPosition: tabsPos === "sidebar" ? "sidebar" : "top",
            hideSingleTopTab: hideSingle,
            workspaceOrder: wsOrder === "tabs-first" ? "tabs-first" : "files-first",
            workspaceSplit: Math.max(MIN_PANE_SPLIT, Math.min(MAX_PANE_SPLIT, rawWsSplit)),
            historyOrder: histOrder === "review-first" ? "review-first" : "commits-first",
            historySplit: Math.max(MIN_PANE_SPLIT, Math.min(MAX_PANE_SPLIT, rawHistSplit))
        };
    };

    WG.readStoredPaneLayout = function () {
        var store = pluginStorage();
        try {
            var raw = store && store.getItem(PANE_LAYOUT_KEY);
            if (!raw) return WG.normalizePaneLayout(null);
            return WG.normalizePaneLayout(JSON.parse(raw));
        } catch (e) {
            return WG.normalizePaneLayout(null);
        }
    };

    WG.applyPaneLayout = function (panes) {
        var merged = WG.normalizePaneLayout(panes, WG.readStoredPaneLayout());
        var store = pluginStorage();
        try { if (store) store.setItem(PANE_LAYOUT_KEY, JSON.stringify(merged)); } catch (e) { /* ignore */ }
        return merged;
    };

    WG.savePaneLayout = function (patch) {
        if (!patch || typeof patch !== "object") return Promise.resolve(WG.readStoredPaneLayout());
        WG.applyPaneLayout(patch);
        return WG.saveSettings({ panes: patch }).catch(function () { return null; });
    };

    WG.readStoredTheme = function () {
        var store = pluginStorage();
        try { return (store && store.getItem(THEME_KEY)) || "auto"; } catch (e) { return "auto"; }
    };

    WG.readStoredRecentClosedLimit = function () {
        var store = pluginStorage();
        try {
            var raw = store && store.getItem(RECENT_CLOSED_KEY);
            if (raw === null || raw === undefined || raw === "") return DEFAULT_RECENT_CLOSED_LIMIT;
            var n = parseInt(raw, 10);
            if (!isFinite(n)) return DEFAULT_RECENT_CLOSED_LIMIT;
            return Math.max(0, Math.min(MAX_RECENT_CLOSED_LIMIT, n));
        } catch (e) { return DEFAULT_RECENT_CLOSED_LIMIT; }
    };

    WG.applyRecentClosedLimit = function (limit) {
        if (typeof limit !== "number" || !isFinite(limit)) return;
        var value = Math.max(0, Math.min(MAX_RECENT_CLOSED_LIMIT, Math.round(limit)));
        var store = pluginStorage();
        try { if (store) store.setItem(RECENT_CLOSED_KEY, String(value)); } catch (e) { /* ignore */ }
    };

    WG.applyTheme = function (theme, persist) {
        var value = theme === "light" || theme === "dark" ? theme : "auto";
        if (global.document && global.document.documentElement) {
            if (value === "auto") global.document.documentElement.removeAttribute("data-theme");
            else global.document.documentElement.setAttribute("data-theme", value);
        }
        if (persist !== false) {
            var store = pluginStorage();
            try { if (store) store.setItem(THEME_KEY, value); } catch (e) { /* ignore */ }
        }
    };

    WG.applyTheme(WG.readStoredTheme(), false);

    // Prevent mouse wheel from accidentally changing <select> or <input type=number> values
    // while scrolling a settings/dialog page; forward the wheel delta to the enclosing scroller.
    WG.handleOptionWheel = function (event) {
        if (!event) return;
        var target = event.target;
        var control = target && typeof target.closest === "function"
            ? target.closest("select, input[type=number]")
            : null;
        if (!control && target && (target.tagName === "SELECT" || (target.tagName === "INPUT" && target.type === "number"))) {
            control = target;
        }
        if (!control) return;
        if (typeof event.preventDefault === "function") event.preventDefault();
        var view = (control.ownerDocument && control.ownerDocument.defaultView) || global;
        var getStyle = view && typeof view.getComputedStyle === "function" ? view.getComputedStyle.bind(view) : null;
        var node = (target && target.parentElement) || control.parentElement;
        while (node && node.tagName !== "HTML") {
            var style = getStyle ? getStyle(node) : (node.style || {});
            var canY = (style.overflowY === "auto" || style.overflowY === "scroll" || style.overflow === "auto" || style.overflow === "scroll") &&
                node.scrollHeight > node.clientHeight;
            var canX = (style.overflowX === "auto" || style.overflowX === "scroll" || style.overflow === "auto" || style.overflow === "scroll") &&
                node.scrollWidth > node.clientWidth;
            if (canY || canX) {
                var factorY = event.deltaMode === 1 ? 20 : (event.deltaMode === 2 ? node.clientHeight : 1);
                var factorX = event.deltaMode === 1 ? 20 : (event.deltaMode === 2 ? node.clientWidth : 1);
                if (canY && event.deltaY) node.scrollTop += event.deltaY * factorY;
                if (canX && event.deltaX) node.scrollLeft += event.deltaX * factorX;
                return;
            }
            node = node.parentElement;
        }
    };

    if (global.document && typeof global.document.addEventListener === "function") {
        global.document.addEventListener("wheel", WG.handleOptionWheel, { capture: true, passive: false });
    }

    // The kernel's settings, after moving settings that older versions kept locally (the AI
    // configuration here, the Beta flag in updates.js). `migrated` is true when the AI
    // configuration moved during this call.
    WG.loadSettings = async function () {
        var settings = await WG.call("settings/get", {});
        settings = await migrateLegacyAi(settings);
        if (typeof WG.migrateUpdateBeta === "function") {
            var migrated = !!settings.migrated;
            settings = await WG.migrateUpdateBeta(settings);
            if (migrated) settings.migrated = true;
        }
        WG.applyTheme(settings.theme);
        if (settings && settings.panes) {
            WG.applyRecentClosedLimit(settings.panes.recentClosedLimit);
            WG.applyPaneLayout(settings.panes);
        }
        return settings;
    };

    WG.saveSettings = async function (patch) {
        var saved = await WG.call("settings/set", patch || {});
        if (saved && typeof saved.theme === "string") WG.applyTheme(saved.theme);
        if (saved && saved.panes) {
            WG.applyRecentClosedLimit(saved.panes.recentClosedLimit);
            WG.applyPaneLayout(saved.panes);
        }
        return saved;
    };

    WG.storageStats = function (documentPath) {
        return WG.call("storage/stats", documentPath ? { document: documentPath } : {});
    };

    WG.cleanCache = function () {
        return WG.call("storage/clean-cache", {});
    };

    WG.deleteDocumentHistory = function (documentPath, confirmName, acknowledged) {
        return WG.call("storage/delete-document-history", {
            document: documentPath || "",
            confirmName: confirmName || "",
            acknowledged: !!acknowledged
        });
    };

    // ---- AI commit message assistant ----------------------------------------------------------

    // Built on each call so the names follow the language in use (WG.setLanguage may change it
    // after this file loaded).
    WG.aiPresets = function () {
        return [
            { name: "DeepSeek", baseUrl: "https://api.deepseek.com/v1", model: "deepseek-chat" },
            { name: WG.T("ai.presetQwen"), baseUrl: "https://dashscope.aliyuncs.com/compatible-mode/v1", model: "qwen-plus" },
            { name: WG.T("ai.presetGlm"), baseUrl: "https://open.bigmodel.cn/api/paas/v4", model: "glm-4-flash" },
            { name: "OpenAI", baseUrl: "https://api.openai.com/v1", model: "gpt-4o-mini" },
            { name: WG.T("ai.presetOllama"), baseUrl: "http://localhost:11434/v1", model: "qwen2.5:7b" },
            { name: WG.T("ai.presetCustom"), baseUrl: "", model: "" }
        ];
    };

    WG.isLocalAiUrl = function (url) {
        return /^https?:\/\/(localhost|127\.0\.0\.1|\[::1\])(?::\d+)?(\/|$)/i.test(String(url || "").trim());
    };

    // { baseUrl, model, style, language, extraPrompt, hasApiKey } from the kernel.
    WG.aiSettings = async function () {
        var ai = (await WG.loadSettings()).ai || {};
        return {
            baseUrl: String(ai.baseUrl || ""),
            model: String(ai.model || ""),
            style: ai.style === "concise" ? "concise" : "detailed",
            language: String(ai.language || "auto"),
            extraPrompt: String(ai.extraPrompt || ""),
            hasApiKey: !!ai.hasApiKey
        };
    };

    // Saves the AI section; `cfg.apiKey` replaces the key when it is a non-empty string (leave it
    // out to keep the stored key). Resolves to the new AI section.
    WG.saveAiSettings = async function (cfg) {
        var ai = {
            baseUrl: String((cfg && cfg.baseUrl) || "").trim(),
            model: String((cfg && cfg.model) || "").trim(),
            style: cfg && cfg.style === "concise" ? "concise" : "detailed"
        };
        if (cfg && typeof cfg.language === "string") ai.language = cfg.language;
        if (cfg && typeof cfg.extraPrompt === "string") ai.extraPrompt = cfg.extraPrompt.trim();
        var key = String((cfg && cfg.apiKey) || "").trim();
        if (key) ai.apiKey = key;
        return (await WG.saveSettings({ ai: ai })).ai;
    };

    WG.clearAiSettings = async function () {
        return (await WG.saveSettings({ ai: { clear: true } })).ai;
    };

    // `ai` is the AI section of settings/get (synchronous check, no request).
    WG.isAiConfigured = function (ai) {
        if (!ai || !ai.baseUrl || !ai.model) return false;
        return WG.isLocalAiUrl(ai.baseUrl) || !!ai.hasApiKey;
    };

    function parseAiCommitText(raw, concise) {
        var cleaned = String(raw || "").replace(/<think>[\s\S]*?<\/think>/gi, "").replace(/\r\n/g, "\n").replace(/\r/g, "\n").trim();
        var lines = cleaned.split("\n").filter(function (line) { return !/^\s*```[A-Za-z0-9_-]*\s*$/.test(line); });
        var first = -1;
        for (var i = 0; i < lines.length; i++) {
            if (lines[i].trim()) { first = i; break; }
        }
        if (first < 0) throw new Error(WG.T("ai.emptyResult"));
        var subject = lines[first].trim()
            // Prefixes a model may put in front of the subject (model output, matched in both languages).
            .replace(/^(?:提交标题|标题|Subject|Commit\s*Message)\s*[:：]\s*/i, "")
            .replace(/^#+\s*/, "")
            .replace(/^["“](.+)["”]$/, "$1")
            .trim()
            .substring(0, 120);
        var detail = concise ? "" : lines.slice(first + 1).join("\n").trim();
        return { subject: subject, detail: detail };
    }

    // A tiny chat request ("Reply OK") that checks the base URL, model and key. An empty key
    // uses the key the kernel stores (`useStoredKey`), fetched only for this request.
    WG.testAiConnection = async function (cfg) {
        var url = String((cfg && cfg.baseUrl) || "").trim();
        var model = String((cfg && cfg.model) || "").trim();
        var key = String((cfg && cfg.apiKey) || "").trim();
        if (!/^https?:\/\//i.test(url)) throw new Error(WG.T("ai.badUrl"));
        if (!model) throw new Error(WG.T("ai.needModel"));
        var local = WG.isLocalAiUrl(url);
        if (!key && cfg && cfg.useStoredKey) key = String((await WG.call("settings/secret", {})).apiKey || "");
        if (!local && !key) throw new Error(WG.T("ai.needKey"));
        var base = url.replace(/\/+$/, "");
        var endpoint = /\/chat\/completions$/i.test(base) ? base : base + "/chat/completions";
        var headers = { "Content-Type": "application/json" };
        if (key) headers["Authorization"] = "Bearer " + key;
        var started = Date.now();
        var response;
        try {
            response = await fetch(endpoint, {
                method: "POST",
                headers: headers,
                body: JSON.stringify({
                    model: model,
                    temperature: 0,
                    max_tokens: 8,
                    messages: [{ role: "user", content: "Reply OK" }]
                })
            });
        } catch (e) {
            throw new Error(WG.T(local ? "ai.testLocalUnreachable" : "ai.testUnreachable"));
        }
        var elapsed = Date.now() - started;
        var data = {};
        try { data = await response.json(); } catch (e) { data = {}; }
        if (!response.ok) {
            if (response.status === 401 || response.status === 403)
                throw new Error(WG.T("ai.testUnauthorized", response.status));
            if (response.status === 404) throw new Error(WG.T("ai.testNotFound"));
            if (response.status === 429) throw new Error(WG.T("ai.testRateLimited"));
            var errMsg = (data && data.error && data.error.message) || data.error || ("HTTP " + response.status);
            throw new Error(WG.T("ai.apiError", errMsg));
        }
        return WG.T("ai.testOk", elapsed, model);
    };

    WG.generateCommitMessage = async function (documentPath, snapshotPath, documentName, cachedDiff) {
        var diff = cachedDiff || await WG.call("version/diff-summary", {
            document: documentPath,
            currentSnapshot: snapshotPath || null
        });
        if (diff.unchanged) {
            return { diff: diff, subject: "", detail: "", note: WG.T("ai.unchanged") };
        }
        var initialCommit = !diff.hasHead;
        var cfg = await WG.aiSettings();
        if (!WG.isAiConfigured(cfg)) {
            return {
                diff: diff,
                subject: initialCommit ? WG.T("ai.initialSubject") : (diff.suggestedSubject || ""),
                detail: diff.suggestedBody || "",
                note: WG.T("ai.localNote")
            };
        }
        var base = cfg.baseUrl.replace(/\/+$/, "");
        var endpoint = /\/chat\/completions$/i.test(base) ? base : base + "/chat/completions";
        var concise = !initialCommit && cfg.style === "concise";
        var systemPrompt = WG.T(initialCommit ? "ai.promptInitial" : (concise ? "ai.promptConcise" : "ai.promptDetailed"));
        if (cfg.language === "zh-CN") systemPrompt += "\n" + WG.T("ai.promptLangZh");
        else if (cfg.language === "en") systemPrompt += "\n" + WG.T("ai.promptLangEn");
        if (cfg.extraPrompt && cfg.extraPrompt.trim()) systemPrompt += "\n" + cfg.extraPrompt.trim();
        var userPrompt = (documentName ? WG.T("ai.documentLine", documentName) + "\n" : "") + (diff.diffText || "");
        var headers = { "Content-Type": "application/json" };
        // The key is decrypted by the kernel only for this request and never stored here.
        var apiKey = cfg.hasApiKey ? String((await WG.call("settings/secret", {})).apiKey || "") : "";
        if (apiKey) headers["Authorization"] = "Bearer " + apiKey;
        var response = await fetch(endpoint, {
            method: "POST",
            headers: headers,
            body: JSON.stringify({
                model: cfg.model,
                temperature: 0.2,
                max_tokens: concise ? 80 : 320,
                messages: [
                    { role: "system", content: systemPrompt },
                    { role: "user", content: userPrompt }
                ]
            })
        });
        var data = {};
        try { data = await response.json(); } catch (e) { data = {}; }
        if (!response.ok) {
            var errMsg = (data && data.error && data.error.message) || data.error || ("HTTP " + response.status);
            throw new Error(WG.T("ai.apiError", errMsg));
        }
        var content = data && data.choices && data.choices[0] &&
            ((data.choices[0].message && data.choices[0].message.content) || data.choices[0].text);
        if (!content) throw new Error(WG.T("ai.noText"));
        var parsed = parseAiCommitText(content, concise);
        if (initialCommit) {
            var initial = WG.T("ai.initialSubject");
            if (!parsed.detail && parsed.subject && parsed.subject !== initial) parsed.detail = "- " + parsed.subject;
            parsed.subject = initial;
            if (!parsed.detail) parsed.detail = diff.suggestedBody || "";
        }
        return { diff: diff, subject: parsed.subject, detail: parsed.detail, note: WG.T("ai.generatedBy", cfg.model) };
    };

    WG.settle = function (ms) {
        return new Promise(function (resolve) { setTimeout(resolve, ms || 0); });
    };

    // ---- local file access through WPS (ordinary web pages cannot do this) -------------------

    function fs() { return global.wps && global.wps.FileSystem; }

    WG.readText = function (path) {
        var files = fs();
        if (!files || !files.Exists(path)) return null;
        return String(files.ReadFile(path));
    };

    function isWordOpenXmlPackage(xml) {
        var head = String(xml || "").slice(0, 4096);
        var tagMatch = /<(?:[A-Za-z0-9_.-]+:)?package\b([^>]*)>/.exec(head);
        if (!tagMatch) return false;
        var attrPattern = /\bxmlns(?::[A-Za-z0-9_.-]+)?\s*=\s*["']([^"']+)["']/g;
        var UrlCtor = global.URL || URL;
        var attr;
        while ((attr = attrPattern.exec(tagMatch[1])) !== null) {
            try {
                var parsed = new UrlCtor(attr[1]);
                if (parsed.protocol === "http:" && parsed.host === "schemas.microsoft.com" &&
                    parsed.pathname === "/office/2006/xmlPackage" && !parsed.search && !parsed.hash) {
                    return true;
                }
            } catch (e) { /* try next attribute */ }
        }
        return false;
    }

    WG.writeComparisonSnapshot = function (doc, path) {
        var xml;
        try { xml = String(doc.WordOpenXML || ""); } catch (e) { xml = ""; }
        if (!isWordOpenXmlPackage(xml)) {
            throw new Error(WG.T("document.snapshotUnsupported"));
        }
        var files = fs();
        files.WriteFile(path, xml);
        if (!files.Exists(path)) throw new Error(WG.T("document.snapshotFailed"));
    };

    WG.removeComparisonSnapshot = function (path) {
        try { if (fs().Exists(path)) fs().Remove(path); } catch (e) { /* the service cleans old sessions */ }
    };

    WG.removeEmptySession = function (folder) {
        try {
            var files = fs();
            if (files && typeof files.rmdirSync === "function" && files.Exists(folder)) files.rmdirSync(folder);
        } catch (e) { /* non-empty or unsupported rmdirSync; the service cleans old sessions */ }
    };

    function decodeFileUrlPath(url) {
        var clean = String(url || "").split("?")[0].split("#")[0];
        if (/^file:\/\/\//i.test(clean)) clean = clean.substring(7);
        else if (/^file:\/\/[^/]/i.test(clean)) clean = clean.substring(5); // UNC file://server/share/...
        else clean = clean.replace(/^file:\/\//i, "");
        var decoded = clean.split("/").map(function (part) {
            try { return decodeURIComponent(part); } catch (e) { return part; }
        }).join("/");
        if (/^\/[A-Za-z]:\//.test(decoded)) decoded = decoded.substring(1); // file:///C:/... on Windows
        return decoded;
    }

    function addinFolder() {
        var href = decodeFileUrlPath(location.href);
        var folder = href.substring(0, href.lastIndexOf("/"));
        return folder.replace(/\/ui$/, "");
    }

    WG.addinFolder = addinFolder;

    // ---- service ------------------------------------------------------------------------------

    var service = null;

    // The add-in reads the service file the installer recorded, but an older registration can point
    // at a data folder that no longer runs the service (a stale token then fails every call). The
    // default folder is tried as well so a moved installation still works.
    function serviceFiles() {
        var folder = addinFolder();
        var files = [];
        var config = WG.readText(folder + "/wordgit-config.json");
        if (config) {
            try {
                var parsed = JSON.parse(config);
                if (parsed.serviceFile) files.push(parsed.serviceFile);
                if (parsed.home) files.push(String(parsed.home).replace(/[\\/]+$/, "") + "/service.json");
            } catch (e) { /* fall back to the default location below */ }
        }
        var profile = folder.replace(/[\\/]AppData[\\/]Roaming[\\/].*$/i, "");
        if (profile !== folder) files.push(profile + "/AppData/Local/WordGit/service.json");
        var macContainer = folder.replace(/\/\.kingsoft\/wps\/jsaddons(?:\/.*)?$/, "");
        if (macContainer !== folder) files.push(macContainer + "/WordGit/service.json");
        var linuxShare = folder.replace(/\/Kingsoft\/wps\/jsaddons(?:\/.*)?$/, "");
        if (linuxShare !== folder) files.push(linuxShare + "/WordGit/service.json");
        return files;
    }

    function readAddinVersion() {
        var config = WG.readText(addinFolder() + "/wordgit-config.json");
        if (!config) return "";
        try {
            var parsed = JSON.parse(config);
            return parsed && typeof parsed.version === "string" ? parsed.version.trim() : "";
        } catch (e) { return ""; }
    }

    function loadServiceInfo() {
        var files = serviceFiles();
        var expected = readAddinVersion();
        for (var index = 0; index < files.length; index++) {
            var text = WG.readText(files[index]);
            if (!text) continue;
            try {
                var info = JSON.parse(text);
                if (info && info.token) {
                    return {
                        base: "http://127.0.0.1:" + (info.port || DEFAULT_PORT),
                        token: info.token,
                        version: typeof info.version === "string" ? info.version.trim() : "",
                        addinVersion: expected
                    };
                }
            } catch (e) { /* try the next candidate */ }
        }
        return null;
    }

    async function isKernelVersionMismatched(current) {
        if (!current) return false;
        var running = current.version || "";
        try {
            var ping = await fetch(current.base + "/api/v1/ping");
            if (ping && ping.ok) {
                var body = await ping.json();
                if (body && body.service === "wordgit" && typeof body.version === "string") running = body.version.trim();
            }
        } catch (e) { /* fall back to service.json version */ }
        if (current.addinVersion && running) return running !== current.addinVersion;
        return false;
    }

    WG.serviceMissing = function () {
        var error = new Error(WG.T("error.serviceMissing"));
        error.code = "unreachable";
        error.hint = WG.T("error.unreachableHint");
        return error;
    };

    // POST to the service. Error responses `{ error, kind, code, hint }` become an Error carrying
    // `kind`, `code` and `hint`. `options.timeout` (ms) aborts a request that takes too long.
    WG.call = async function (endpoint, body, options) {
        var timeout = options && options.timeout;
        for (var attempt = 0; attempt < 2; attempt++) {
            if (!service || attempt > 0) service = loadServiceInfo();
            if (!service) throw WG.serviceMissing();
            var controller = timeout && global.AbortController ? new AbortController() : null;
            var timer = controller ? setTimeout(function () { controller.abort(); }, timeout) : null;
            var response, data = {};
            try {
                try {
                    response = await fetch(service.base + "/api/v1/" + endpoint, {
                        method: "POST",
                        headers: { "Content-Type": "application/json", "X-WordGit-Token": service.token },
                        body: JSON.stringify(body || {}),
                        signal: controller ? controller.signal : undefined
                    });
                } catch (e) {
                    if (controller && controller.signal.aborted) throw WG.serviceMissing();
                    if (attempt === 0) continue; // the service may have restarted with a new port/token
                    throw WG.serviceMissing();
                }
                if (response.status === 401 && attempt === 0) continue;
                try { data = await response.json(); } catch (e) { data = {}; }
            } finally {
                if (timer) clearTimeout(timer);
            }
            if (!response.ok) {
                if (response.status === 404 && !data.error && await isKernelVersionMismatched(service)) {
                    var mismatch = new Error(WG.T("service.versionMismatch"));
                    mismatch.kind = "version";
                    mismatch.code = "version";
                    mismatch.hint = WG.T("error.unreachableHint");
                    throw mismatch;
                }
                var error = new Error(data.error || WG.T("error.serviceStatus", response.status));
                error.kind = data.kind || null;
                error.code = data.code || null;
                error.hint = data.hint || null;
                throw error;
            }
            return data;
        }
        throw WG.serviceMissing();
    };

    WG.newOperationId = function () {
        return Date.now().toString(36) + Math.random().toString(36).substring(2, 8);
    };

    // ---- documents ----------------------------------------------------------------------------

    WG.activeDocument = function () {
        var app = WG.app();
        if (!app || app.Documents.Count === 0) throw new Error(WG.T("document.openFirst"));
        return app.ActiveDocument;
    };

    // Full path of a saved local .docx (saving first when asked to).
    WG.localPath = function (doc, allowSave) {
        if (!doc.Path && allowSave) doc.Save();
        var name = String(doc.FullName || "");
        if (!doc.Path) throw new Error(WG.T("document.saveLocalFirst"));
        if (name.indexOf("://") >= 0) throw new Error(WG.T("document.cloud"));
        if (!/\.docx$/i.test(name)) throw new Error(WG.T("document.docxOnly"));
        return name;
    };

    WG.saveDocument = function (doc) {
        var path = WG.localPath(doc, true);
        if (!doc.Saved) {
            if (doc.ReadOnly) throw new Error(WG.T("document.readOnlySave"));
            doc.Save();
        }
        if (!doc.Saved) throw new Error(WG.T("document.notSaved"));
        return path;
    };

    function samePath(a, b) {
        a = String(a || "").replace(/\\/g, "/");
        b = String(b || "").replace(/\\/g, "/");
        return isMac || /^[A-Za-z]:/.test(a) || /^\/Users\//.test(a) ? a.toLowerCase() === b.toLowerCase() : a === b;
    }
    WG.samePath = samePath;

    WG.findDocument = function (path) {
        var app = WG.app();
        for (var i = 1; i <= app.Documents.Count; i++) {
            var doc = app.Documents.Item(i);
            if (samePath(doc.FullName, path)) return doc;
        }
        return null;
    };

    WG.open = async function (path, readOnly) {
        var doc = WG.app().Documents.Open(path, false, !!readOnly);
        await WG.settle(50);
        return doc;
    };

    WG.close = async function (doc) {
        if (!doc) return;
        try { doc.Close(0); } catch (e) { /* already closed */ }
        await WG.settle(50);
    };

    WG.userName = function () {
        try {
            var name = String(WG.app().UserName || "");
            // "未知" is the user name WPS itself reports when none is set (host data, not our text).
            return name && name !== "未知" ? name : "";
        } catch (e) { return ""; }
    };

    // Documents produced by Compare/Merge: the return value when it is a document, else the
    // document that appeared during the call.
    function openNames() {
        var app = WG.app(), names = [];
        for (var i = 1; i <= app.Documents.Count; i++) names.push(app.Documents.Item(i));
        return names;
    }

    function produced(returned, before) {
        if (returned && typeof returned === "object" && returned.Revisions) return returned;
        var now = openNames();
        for (var i = 0; i < now.length; i++) if (before.indexOf(now[i]) < 0) return now[i];
        return WG.app().ActiveDocument;
    }

    // A new document marking the differences from `original` to `revised` as tracked changes by
    // `author`. Existing revisions in the inputs are accepted first unless `keepRevisions`.
    WG.compare = async function (originalPath, revisedPath, author, keepRevisions, options) {
        var app = WG.app();
        var left = null, right = null;
        setComparing(true);
        try {
            left = await WG.open(originalPath, false);
            await WG.settle(30);
            right = await WG.open(revisedPath, false);
            if (!keepRevisions) {
                left.TrackRevisions = false; left.AcceptAllRevisions();
                right.TrackRevisions = false; right.AcceptAllRevisions();
            }
            await WG.settle(80);
            var before = openNames();
            var returned = app.CompareDocuments(left, right, 2, options ? options.granularity : 1,
                true, true, true, true, true, true, true, true, !options || options.comments, !options || options.moves !== false,
                author || "WordGit", true);
            await WG.settle(120);
            return produced(returned, before);
        } finally {
            try {
                await WG.close(right);
                await WG.close(left);
            } finally { setComparing(false); }
        }
    };

    // While documents open and close for a comparison the panes must not query WPS on their own.
    var COMPARING_KEY = "wordgit.comparing", COMPARING_LIMIT = 60000;

    function setComparing(active) {
        try {
            if (active) WG.app().PluginStorage.setItem(COMPARING_KEY, String(Date.now()));
            else WG.app().PluginStorage.removeItem(COMPARING_KEY);
        } catch (e) { /* storage unavailable */ }
    }

    // Whether a pane's background refresh should wait: a comparison is running, or the pane was
    // closed. WPS keeps the page of a closed task pane alive without setting `document.hidden`.
    WG.pollingPaused = function (paneKey) {
        try {
            var app = WG.app();
            var since = Number(app.PluginStorage.getItem(COMPARING_KEY)) || 0;
            if (since && Date.now() - since < COMPARING_LIMIT) return true;
            var id = app.PluginStorage.getItem(paneKey);
            var pane = id ? app.GetTaskPane(id) : null;
            return !!pane && (pane.Visible === false || pane.Visible === 0);
        } catch (e) { return false; }
    };

    // The unsaved helper documents behind WPS's three-pane comparison view (`WPS文字文稿13`);
    // a new document the user creates is called `文字文稿1`.
    WG.isCompareHelper = function (doc) {
        try { return !doc.Path && /^WPS文字文稿\d+$/.test(String(doc.Name || "")); } catch (e) { return false; }
    };


    // Both native comparisons end at the same returned document. Project ranges onto that
    // shared text so a rejected edit from the older return cannot mask a new change elsewhere.
    function reviewSpans(doc, revisedSide) {
        var spans = [], omitted = revisedSide ? [2, 14] : [1, 15];
        for (var i = 1; i <= doc.Revisions.Count; i++) {
            var revision = doc.Revisions.Item(i), range = revision.Range;
            spans.push({ index: i, type: revision.Type, story: range.StoryType, start: range.Start, end: range.End,
                text: String(range.Text || ""), format: String(revision.FormatDescription || "") });
        }
        var removed = spans.filter(function (span) { return omitted.indexOf(span.type) !== -1; });
        function position(offset, story) {
            var end = 0, hidden = 0;
            var ranges = removed.filter(function (span) { return span.story === story && span.start < offset; })
                .sort(function (left, right) { return left.start - right.start; });
            for (var range of ranges) {
                var first = Math.max(end, range.start), last = Math.min(offset, range.end);
                if (first >= last) continue;
                hidden += last - first;
                end = last;
            }
            return offset - hidden;
        }
        return spans.map(function (span) {
            return Object.assign({}, span, { start: position(span.start, span.story), end: position(span.end, span.story) });
        });
    }

    function intersectsReturn(left, right) {
        if (left.story !== right.story) return false;
        if (left.start === left.end) {
            return left.start === right.start || right.start < left.start && left.start < right.end;
        }
        return right.start === right.end
            ? left.start === right.start
            : left.start < right.end && right.start < left.end;
    }

    function revisionKeys(doc) {
        var counts = new Map();
        for (var i = 1; i <= doc.Revisions.Count; i++) {
            var revision = doc.Revisions.Item(i), range = revision.Range;
            var key = JSON.stringify([revision.Type, range.StoryType, revision.Author, String(revision.Date),
                String(range.Text || ""), String(revision.FormatDescription || "")]);
            counts.set(key, (counts.get(key) || 0) + 1);
        }
        return counts;
    }

    function readComments(doc) {
        var items = [];
        for (var i = 1; i <= doc.Comments.Count; i++) {
            var comment = doc.Comments.Item(i);
            items.push({ text: String(comment.Range.Text || ""), anchor: String(comment.Scope.Text || "").replace(/[\u0005\u0007]/g, "").trim(),
                author: String(comment.Author || ""), initials: String(comment.Initial || ""),
                date: String(comment.Date || ""), done: !!comment.Done });
        }
        return items;
    }

    // Use only changes introduced by this return. The base of the output is always the
    // current manuscript, including its local changes and the decisions from earlier rounds.
    WG.buildReturnedReview = async function (plan) {
        var old = null, raw = null, proposal = null, diff = null, output = null;
        var snapshots = plan.previousReturns || [], base = plan.basis, known = [], earlierNotes = [];
        var options = { comments: false, granularity: 0 };
        try {
            var currentNotes = await collaborationComments(plan.target);
            var notes = await collaborationComments(plan.incoming);
            raw = await WG.open(plan.incoming, true);
            var incoming = revisionKeys(raw);
            await WG.close(raw); raw = null;
            for (var entry of snapshots) {
                old = await WG.open(entry.file, true);
                var marks = revisionKeys(old);
                earlierNotes = earlierNotes.concat(readComments(old));
                await WG.close(old); old = null;
                if (marks.size && Array.from(marks).every(function (pair) { return (incoming.get(pair[0]) || 0) >= pair[1]; })) {
                    base = entry.file;
                    break;
                }
            }
            if (base === plan.basis) {
                for (var previous of snapshots) {
                    diff = await WG.compare(plan.basis, previous.file, plan.incomingAuthor, false, options);
                    known = known.concat(reviewSpans(diff, false));
                    await WG.close(diff); diff = null;
                }
            }
            diff = await WG.compare(base, plan.incoming, plan.incomingAuthor, false, options);
            var fromBase = reviewSpans(diff, false), fromReturn = reviewSpans(diff, true);
            var allowed = fromReturn.filter(function (item, i) {
                var change = fromBase[i];
                return !known.some(function (before) {
                    return change.story === before.story && change.type === before.type &&
                        change.start === before.start && change.end === before.end &&
                        change.text === before.text && change.format === before.format;
                });
            });
            await WG.close(diff); diff = null;
            proposal = await WG.compare(plan.target, plan.incoming, plan.incomingAuthor, false, options);
            var proposed = reviewSpans(proposal, true);
            for (var i = proposed.length - 1; i >= 0; i--) {
                var item = proposed[i];
                if (!allowed.some(function (change) { return intersectsReturn(item, change); })) proposal.Revisions.Item(item.index).Reject();
            }
            restoreCollaborationComments(proposal, currentNotes, notes, earlierNotes);
            output = proposal; proposal = null;
            return output;
        } finally {
            for (var doc of [proposal, diff, raw, old]) if (doc) await WG.close(doc);
        }
    };



    function collaborationMarks(doc) {
        var marks = [];
        for (var i = 1; i <= doc.Revisions.Count; i++) {
            var revision = doc.Revisions.Item(i), range = revision.Range;
            if (range.StoryType !== 4) marks.push({ index: i, story: range.StoryType + ":0", kind: revision.Type,
                start: range.Start, end: range.End, text: String(range.Text || "") });
        }
        return marks;
    }

    async function collaborationDiff(original, revised, author) {
        var doc = await WG.compare(original, revised, author, false, { comments: false, granularity: 0, moves: false });
        try { return collaborationMarks(doc); }
        finally { await WG.close(doc); }
    }

    async function collaborationComments(path) {
        var doc = await WG.open(path, false);
        try {
            doc.TrackRevisions = false;
            doc.AcceptAllRevisions();
            var contentEnd = Math.max(1, Number(doc.Content.End) || 1);
            return readComments(doc).map(function (note, i) {
                var scope = doc.Comments.Item(i + 1).Scope;
                note.story = scope.StoryType;
                if (note.story !== 1) throw new Error(WG.T("merge.commentArea"));
                note.anchor = String(scope.Text || "");
                note.before = String(doc.Range(Math.max(0, scope.Start - 48), scope.Start).Text || "");
                note.after = String(doc.Range(scope.End, Math.min(contentEnd, scope.End + 48)).Text || "");
                note.normPos = Math.max(0, Math.min(1, scope.Start / contentEnd));
                return note;
            });
        } finally { await WG.close(doc); }
    }

    function commonSuffixLen(left, right) {
        if (!left || !right) return 0;
        var limit = Math.min(left.length, right.length), k = 0;
        while (k < limit && left.charCodeAt(left.length - 1 - k) === right.charCodeAt(right.length - 1 - k)) k++;
        return k;
    }

    function commonPrefixLen(left, right) {
        if (!left || !right) return 0;
        var limit = Math.min(left.length, right.length), k = 0;
        while (k < limit && left.charCodeAt(k) === right.charCodeAt(k)) k++;
        return k;
    }

    function extractCleanProbe(text, preferEnd) {
        if (!text) return { probe: "", offset: 0 };
        var MAX_PROBE = 96, bestStart = -1, bestLen = 0, i = 0;
        function clean(code) {
            return code >= 32 && code !== 47 && code !== 0xFFFC && (code < 0xF000 || code > 0xF8FF);
        }
        while (i < text.length) {
            while (i < text.length && !clean(text.charCodeAt(i))) i++;
            var start = i;
            while (i < text.length && clean(text.charCodeAt(i))) i++;
            var len = i - start;
            if (len > 0 && (preferEnd ? (len >= bestLen || len >= 16) : (len > bestLen))) {
                bestStart = start;
                bestLen = len;
            }
        }
        if (bestLen <= 0) return { probe: "", offset: 0 };
        if (bestLen > MAX_PROBE) {
            if (preferEnd) bestStart += bestLen - MAX_PROBE;
            bestLen = MAX_PROBE;
        }
        return { probe: text.slice(bestStart, bestStart + bestLen), offset: bestStart };
    }

    function advanceByVisibleLen(doc, limit, origin, targetLen) {
        if (targetLen <= 0 || origin >= limit) return Math.min(limit, origin);
        var low = origin, high = Math.min(limit, origin + targetLen);
        var len = String(doc.Range(origin, high).Text || "").length;
        var step = Math.max(4, targetLen);
        while (len < targetLen && high < limit) {
            low = high;
            step = Math.min(limit - high, step * 2);
            high += step;
            len = String(doc.Range(origin, high).Text || "").length;
        }
        if (len < targetLen) return high;
        while (low < high) {
            var mid = low + Math.floor((high - low) / 2);
            if (String(doc.Range(origin, mid).Text || "").length >= targetLen) high = mid;
            else low = mid + 1;
        }
        return low;
    }

    function retreatByVisibleLen(doc, origin, targetLen) {
        if (targetLen <= 0 || origin <= 0) return Math.max(0, origin);
        var high = origin, low = Math.max(0, origin - targetLen);
        var len = String(doc.Range(low, origin).Text || "").length;
        var step = Math.max(4, targetLen);
        while (len < targetLen && low > 0) {
            high = low;
            step = Math.min(low, step * 2);
            low -= step;
            len = String(doc.Range(low, origin).Text || "").length;
        }
        if (len < targetLen) return low;
        while (low < high) {
            var mid = low + Math.floor((high - low + 1) / 2);
            if (String(doc.Range(mid, origin).Text || "").length >= targetLen) low = mid;
            else high = mid - 1;
        }
        return low;
    }

    function alignWpsAnchorRange(doc, limit, candStart, expectedAnchor) {
        var candEnd = advanceByVisibleLen(doc, limit, candStart, expectedAnchor.length);
        var cand = doc.Range(candStart, candEnd);
        if (String(cand.Text || "") === expectedAnchor) return cand;
        for (var d = -2; d <= 4; d++) {
            if (d === 0) continue;
            var s = candStart + d;
            if (s < 0 || s > limit) continue;
            var e = advanceByVisibleLen(doc, limit, s, expectedAnchor.length);
            cand = doc.Range(s, e);
            if (String(cand.Text || "") === expectedAnchor) return cand;
        }
        return null;
    }

    function collaborationAnchor(doc, note) {
        var candidates = [], limit = Math.max(1, Number(doc.Content.End) || 1);
        var anchorText = String(note.anchor || "");
        var probeInfo = extractCleanProbe(anchorText, false);
        var useContext = !probeInfo.probe;
        var beforeInfo = useContext ? extractCleanProbe(note.before || "", true) : { probe: "", offset: 0 };
        var afterInfo = (useContext && !beforeInfo.probe) ? extractCleanProbe(note.after || "", false) : { probe: "", offset: 0 };
        var searchProbe = probeInfo.probe || beforeInfo.probe || afterInfo.probe;

        for (var cursor = doc.Content.Duplicate; searchProbe && cursor.Start < limit;) {
            var find = cursor.Find;
            find.ClearFormatting();
            if (!find.Execute(searchProbe.replace(/\^/g, "^^"),
                true, false, false, false, false, true, 0, false)) break;
            var hitStart = cursor.Start, hitEnd = cursor.End;
            var scope = null;
            if (probeInfo.probe) {
                var cStart = probeInfo.offset > 0 ? retreatByVisibleLen(doc, hitStart, probeInfo.offset) : hitStart;
                scope = alignWpsAnchorRange(doc, limit, cStart, anchorText);
            } else if (beforeInfo.probe) {
                var trail = Math.max(0, (note.before || "").length - beforeInfo.offset - beforeInfo.probe.length);
                var bPos = advanceByVisibleLen(doc, limit, hitEnd, trail);
                scope = alignWpsAnchorRange(doc, limit, bPos, anchorText);
            } else {
                var lead = Math.max(0, afterInfo.offset);
                var afterStart = retreatByVisibleLen(doc, hitStart, lead);
                var aPos = retreatByVisibleLen(doc, afterStart, anchorText.length);
                scope = alignWpsAnchorRange(doc, limit, aPos, anchorText);
            }
            if (scope) {
                var before = String(doc.Range(Math.max(0, scope.Start - 64), scope.Start).Text || "");
                var after = String(doc.Range(scope.End, Math.min(limit, scope.End + 64)).Text || "");
                var suf = commonSuffixLen(before, note.before || "");
                var pre = commonPrefixLen(after, note.after || "");
                var fullBefore = !note.before || suf >= Math.min(note.before.length, 24);
                var fullAfter = !note.after || pre >= Math.min(note.after.length, 24);
                if (anchorText.length > 0 || (fullBefore && fullAfter)) {
                    var score = suf * 4 + pre * 4 + (fullBefore ? 64 : 0) + (fullAfter ? 64 : 0);
                    var posDist = Math.abs((scope.Start / limit) - (typeof note.normPos === "number" ? note.normPos : 0));
                    candidates.push({ scope: scope, score: score, posDist: posDist });
                }
            }
            var next = Math.max(hitStart + 1, hitEnd);
            if (next >= limit) break;
            cursor = doc.Range(next, limit);
        }
        if (candidates.length > 0) {
            var bestScore = Math.max.apply(null, candidates.map(function (c) { return c.score; }));
            var top = candidates.filter(function (c) { return c.score === bestScore; });
            if (top.length === 1) return top[0].scope;
            if (bestScore > 0 || anchorText.length >= 2) {
                top.sort(function (a, b) { return a.posDist - b.posDist; });
                if (top.length >= 2 && Math.abs(top[0].posDist - top[1].posDist) > 0.002) return top[0].scope;
            }
        }
        throw new Error(WG.T("conflict.commentNotFound", note.author));
    }

    function restoreCollaborationComments(doc, current, incoming, earlierNotes) {
        var matched = new Set(), required = current.slice(), existing = readComments(doc), retained = new Set();
        function same(left, right) {
            return left.author === right.author && left.text.trim() === right.text.trim() &&
                left.anchor.trim() === right.anchor.trim();
        }
        incoming.forEach(function (note) {
            var candidates = current.map(function (old, i) { return !matched.has(i) && same(old, note) ? i : -1; })
                .filter(function (i) { return i >= 0; });
            var index = candidates.find(function (i) {
                var old = current[i];
                return old.date === note.date && old.before === note.before && old.after === note.after;
            });
            if (index == null && earlierNotes && candidates.length === 1) {
                var candidate = current[candidates[0]];
                // WPS assigns a new date when it recreates a comment. Match that copy on
                // later rounds only if the incoming comment is already in an archived return.
                if ((note.date && candidate.date === note.date) || earlierNotes.some(function (archived) {
                    return same(archived, note) && archived.date === note.date;
                })) index = candidates[0];
            }
            if (index == null) required.push(note); else matched.add(index);
        });
        doc.TrackRevisions = false;
        var additions = [];
        required.forEach(function (note) {
            var scope = collaborationAnchor(doc, note);
            var index = existing.findIndex(function (item, i) {
                return !retained.has(i) && same(item, note) && doc.Comments.Item(i + 1).Scope.Start === scope.Start;
            });
            if (index >= 0) {
                retained.add(index);
                if (note.done && !existing[index].done) doc.Comments.Item(index + 1).Done = true;
            } else additions.push({ note: note, scope: scope });
        });
        for (var i = existing.length - 1; i >= 0; i--) if (!retained.has(i)) doc.Comments.Item(i + 1).Delete();
        additions.forEach(function (addition) {
            var note = addition.note, added = doc.Comments.Add(addition.scope, note.text.trimEnd());
            added.Author = note.author;
            if (note.initials) added.Initial = note.initials;
            if (note.done) added.Done = true;
        });
        var finalNotes = readComments(doc), checked = new Set();
        required.forEach(function (note) {
            var scope = collaborationAnchor(doc, note);
            var index = finalNotes.findIndex(function (item, i) {
                return !checked.has(i) && same(item, note) && (!note.done || item.done) &&
                    doc.Comments.Item(i + 1).Scope.Start === scope.Start;
            });
            if (index < 0) throw new Error(WG.T("merge.commentsLost"));
            checked.add(index);
        });
    }

    WG.buildCollaborationReview = async function (plan) {
        var doc = null;
        var author = plan.incomingAuthor;
        var local = await collaborationDiff(plan.basis, plan.target, WG.T("conflict.localAuthor"));
        var remote = await collaborationDiff(plan.basis, plan.incoming, author);
        var localNotes = await collaborationComments(plan.target);
        var remoteNotes = await collaborationComments(plan.incoming);
        try {
            doc = await WG.compare(plan.target, plan.incoming, author, false, { comments: false, granularity: 0, moves: false });
            var marks = collaborationMarks(doc);
            var decisions = await WG.call("merge/collaboration", { local: local, remote: remote, comparison: marks });
            var choices = [];
            for (var i = 0; i < decisions.conflicts.length; i++) {
                // `title` and `heading` of each conflict come from the kernel.
                var choice = await WG.dialog("conflict", decisions.conflicts[i].title, 620, 365, decisions.conflicts[i]);
                if (choice !== "local" && choice !== "remote") return null;
                choices.push(choice);
            }
            for (var j = marks.length - 1; j >= 0; j--) {
                var mark = marks[j], decision = decisions.decisions[j];
                var revision = doc.Revisions.Item(mark.index);
                var range = revision.Range;
                if (revision.Type !== mark.kind || range.Start !== mark.start || range.End !== mark.end ||
                    String(range.Text || "") !== mark.text) throw new Error(WG.T("merge.rangeChanged"));
                var accept = decision.conflict == null ? decision.incoming : choices[decision.conflict] === "remote";
                if (accept) revision.Accept(); else revision.Reject();
            }
            if (doc.Revisions.Count !== 0) throw new Error(WG.T("conflict.unresolved"));
            restoreCollaborationComments(doc, localNotes, remoteNotes);
            var result = doc;
            doc = null;
            return result;
        } finally { if (doc) await WG.close(doc); }
    };


    WG.saveAs = function (doc, path) {
        doc.SaveAs2(path, 16);
    };

    // ---- review items (comments and revisions) -----------------------------------------------

    // Revision.Type -> kind; the names are shared with Word (ui/strings.zh.json `revision.*`).
    var KIND_KEYS = { 1: "added", 2: "deleted", 3: "format", 4: "format", 5: "field", 6: "conflict", 7: "conflict", 8: "format",
        9: "replaced", 10: "format", 11: "format", 12: "format", 13: "format", 14: "movedFrom", 15: "movedTo", 16: "cellAdded",
        17: "cellDeleted", 18: "cellChanged", 19: "cellChanged", 20: "conflict", 21: "conflict" };

    function kindOf(type) {
        return KIND_KEYS[type] ? WG.T("revision." + KIND_KEYS[type]) : WG.T("review.revision");
    }

    WG.MAX_PANE_REVISIONS = 80;
    WG.MAX_PANE_COMMENTS = 80;
    var MAX_PANE_COLLECTION_SCAN = 400;
    var FAST_PAGE_ITEM_LIMIT = 24, FAST_PAGE_CHAR_LIMIT = 40000, FAST_PAGE_IMAGE_LIMIT = 12, FAST_PAGE_FIELD_LIMIT = 80;
    var MAX_REVIEW_SNIPPET_CHARS = 240;

    function pageOf(range) {
        try { return range.Information(3); } catch (e) { return 0; }
    }

    function shouldQueryPages(doc, totalItems) {
        if (totalItems <= 0 || totalItems > FAST_PAGE_ITEM_LIMIT) return false;
        try {
            if (doc.Content && doc.Content.End > FAST_PAGE_CHAR_LIMIT) return false;
            if (doc.InlineShapes && doc.InlineShapes.Count > FAST_PAGE_IMAGE_LIMIT) return false;
            if (doc.Fields && doc.Fields.Count > FAST_PAGE_FIELD_LIMIT) return false;
        } catch (e) { return false; }
        return true;
    }

    function isFormatRevisionType(type) {
        return type === 3 || type === 4 || type === 8 || (type >= 10 && type <= 13);
    }

    function formatDisplaySnippet(text) {
        var trimmed = String(text || "").trim();
        if (!trimmed) return "";
        return trimmed.length <= MAX_REVIEW_SNIPPET_CHARS ? trimmed : trimmed.slice(0, MAX_REVIEW_SNIPPET_CHARS) + "…";
    }

    WG.reviewItems = function (doc, includeResolvedComments, maxRevisions, maxComments) {
        var items = [];
        var comments = doc.Comments;
        var revisions = doc.Revisions;
        var commentTotal = Number(comments.Count) || 0;
        var revisionTotal = Number(revisions.Count) || 0;
        var queryPages = shouldQueryPages(doc, commentTotal + revisionTotal);
        var commentCap = maxComments && maxComments > 0 ? maxComments : 0;
        var commentScanLimit = commentCap > 0 ? Math.min(commentTotal, Math.max(commentCap * 5, MAX_PANE_COLLECTION_SCAN)) : commentTotal;
        var collectedComments = 0;
        for (var c = 1; c <= commentScanLimit; c++) {
            if (commentCap > 0 && collectedComments >= commentCap) break;
            var comment = comments.Item(c);
            if (includeResolvedComments === false) {
                try { if (comment.Done) continue; } catch (e) { /* older WPS hosts */ }
            }
            var text = "";
            try { text = formatDisplaySnippet(comment.Range.Text); } catch (e) { text = ""; }
            items.push({ comment: true, index: c, kind: WG.T("review.comment"), author: String(comment.Author || ""),
                text: text, page: queryPages ? pageOf(comment.Scope) : 0, start: comment.Scope.Start });
            collectedComments++;
        }
        var limit = maxRevisions && maxRevisions > 0 ? Math.min(revisionTotal, maxRevisions) : revisionTotal;
        for (var r = 1; r <= limit; r++) {
            var revision = revisions.Item(r);
            var revType = revision.Type;
            var range = revision.Range;
            var body = String(range.Text || "");
            var format = "";
            if (isFormatRevisionType(revType)) {
                try { format = String(revision.FormatDescription || "").trim(); } catch (e) { format = ""; }
            }
            var previewText = formatDisplaySnippet(body);
            var description = format ? (previewText ? format + "\n" + previewText : format) : previewText;
            items.push({ comment: false, index: r, type: revType, kind: kindOf(revType),
                author: String(revision.Author || ""), text: description || WG.T("revision.structural"),
                rangeText: body, page: queryPages ? pageOf(range) : 0, start: range.Start, end: range.End });
        }
        items.sort(function (a, b) { return a.start - b.start; });
        return items;
    };

    WG.reviewSignature = function (doc) {
        return doc.Comments.Count + ":" + doc.Revisions.Count;
    };

    var AUTO_LIVE_DIFF_CHAR_LIMIT = 60000;
    var AUTO_LIVE_DIFF_IMAGE_LIMIT = 15;

    function diskSignatureOf(path) {
        if (!path) return "0:0";
        try {
            var files = fs();
            if (!files || typeof files.statSync !== "function") return "0:0";
            if (typeof files.Exists === "function" && !files.Exists(path)) return "0:0";
            var info = files.statSync(path);
            if (!info) return "0:0";
            var mtime = 0;
            if (typeof info.mtimeMs === "number" && isFinite(info.mtimeMs)) mtime = Math.round(info.mtimeMs);
            else if (info.mtime && typeof info.mtime.getTime === "function") mtime = info.mtime.getTime();
            else if (typeof info.mtime === "number" && isFinite(info.mtime)) mtime = Math.round(info.mtime);
            var size = typeof info.size === "number" && isFinite(info.size) ? info.size : 0;
            return mtime + ":" + size;
        } catch (e) {
            return "0:0";
        }
    }

    // Cheap O(1) document probe mirroring Word's WordDocuments.ProbeLiveDiff.
    WG.probeLiveDiff = function (doc, head, path) {
        if (!doc) return { available: false, saved: true, heavyForAutoXml: false, signature: "" };
        function countOf(getter) {
            try {
                var col = getter();
                return col ? (Number(col.Count) || 0) : 0;
            } catch (e) { return 0; }
        }
        try {
            var saved = !!doc.Saved;
            var charEnd = 0;
            try { if (doc.Content) charEnd = Number(doc.Content.End) || 0; } catch (e) { /* optional */ }
            var paraCount = countOf(function () { return doc.Paragraphs; });
            var commentCount = countOf(function () { return doc.Comments; });
            var revCount = countOf(function () { return doc.Revisions; });
            var inlineShapeCount = countOf(function () { return doc.InlineShapes; });
            var floatingShapeCount = countOf(function () { return doc.Shapes; });
            var tableCount = countOf(function () { return doc.Tables; });
            var fieldCount = countOf(function () { return doc.Fields; });
            var footnoteCount = countOf(function () { return doc.Footnotes; });
            var endnoteCount = countOf(function () { return doc.Endnotes; });
            var sectionCount = countOf(function () { return doc.Sections; });
            var totalShapes = inlineShapeCount + Math.max(0, floatingShapeCount);
            var heavy = charEnd > AUTO_LIVE_DIFF_CHAR_LIMIT || totalShapes > AUTO_LIVE_DIFF_IMAGE_LIMIT;
            var diskSig = saved && path ? diskSignatureOf(path) : "0:0";
            var signature = (saved ? "S:" : "U:") + String(head || "") + ":" + charEnd + ":" +
                paraCount + ":" + commentCount + ":" + revCount + ":" + inlineShapeCount + ":" +
                floatingShapeCount + ":" + tableCount + ":" + fieldCount + ":" + footnoteCount + ":" +
                endnoteCount + ":" + sectionCount + ":" + diskSig;
            return { available: true, saved: saved, heavyForAutoXml: heavy, signature: signature };
        } catch (e) {
            return { available: false, saved: true, heavyForAutoXml: false, signature: "" };
        }
    };

    function findRevision(doc, item) {
        var revisions = doc.Revisions;
        var count = Number(revisions.Count) || 0;
        if (item.index >= 1 && item.index <= count) {
            var candidate = revisions.Item(item.index);
            if (candidate.Type === item.type && String(candidate.Author || "") === item.author &&
                candidate.Range.Start === item.start && candidate.Range.End === item.end && String(candidate.Range.Text || "") === item.rangeText)
                return candidate;
        }
        var best = null, bestDistance = Infinity;
        for (var i = 1; i <= count; i++) {
            var revision = revisions.Item(i);
            if (revision.Type === item.type && String(revision.Author || "") === item.author &&
                String(revision.Range.Text || "") === item.rangeText) {
                var distance = Math.abs(revision.Range.Start - item.start);
                if (distance < bestDistance) {
                    best = revision;
                    bestDistance = distance;
                }
            }
        }
        if (best) return best;
        throw new Error(WG.T("revision.stale"));
    }

    WG.goToItem = function (doc, item) {
        if (String(WG.activeDocument().FullName) !== String(doc.FullName)) doc.Activate();
        var range = item.comment ? doc.Comments.Item(item.index).Scope : findRevision(doc, item).Range;
        range.Select();
        try { WG.app().ActiveWindow.ScrollIntoView(range, true); } catch (e) { /* not supported everywhere */ }
    };

    WG.resolveItem = function (doc, item, accept) {
        if (doc.ReadOnly) throw new Error(WG.T("revision.readOnly"));
        var revision = findRevision(doc, item);
        if (accept) revision.Accept(); else revision.Reject();
    };

    // ---- dialogs ------------------------------------------------------------------------------

    // Opens ui/<page>.html as a WPS dialog; `data` is passed through PluginStorage and the
    // dialog's result comes back the same way.
    WG.dialog = function (page, title, width, height, data, modal) {
        var app = WG.app();
        var key = "wordgit.dialog." + WG.newOperationId();
        app.PluginStorage.setItem(key, JSON.stringify({ data: data || {}, result: null }));
        var scale = WG.dialogScale();
        try {
            app.ShowDialog(WG.baseUrl() + "ui/" + page + ".html?key=" + key, title, width * scale, height * scale, modal !== false);
        } catch (error) {
            try { app.PluginStorage.removeItem(key); } catch (e) { /* ignore */ }
            return Promise.reject(error);
        }
        return new Promise(function (resolve) {
            var entry = { key: key, opened: Date.now(), finish: function (result) {
                clearInterval(timer);
                pendingDialogs.splice(pendingDialogs.indexOf(entry), 1);
                try {
                    app.PluginStorage.removeItem(key);
                    app.PluginStorage.removeItem(key + ALIVE_SUFFIX);
                } catch (e) { /* ignore */ }
                resolve(result);
            } };
            var timer = setInterval(function () {
                var raw = null;
                try { raw = app.PluginStorage.getItem(key); } catch (e) { return; }
                var state = null;
                try { state = JSON.parse(raw); } catch (e) { state = null; }
                if (state && state.closed) entry.finish(state.result);
            }, 200);
            pendingDialogs.push(entry);
        });
    };

    // A host that destroys the dialog window without unload events never reports it closed. Every
    // dialog page therefore records a heartbeat; when the user starts another action, dialogs whose
    // heartbeat stopped are treated as cancelled. Nothing is cancelled on a timer alone, so a slow
    // or throttled dialog the user is still working in is safe.
    var ALIVE_SUFFIX = ".alive", HEARTBEAT = 1000, LOST_AFTER = 4000, LOST_UNLOADED_AFTER = 10000;
    var pendingDialogs = [];

    // Resolves lost dialogs with null; returns how many there were.
    WG.releaseLostDialogs = function () {
        var now = Date.now();
        var lost = pendingDialogs.filter(function (entry) {
            var beat = null;
            try { beat = WG.app().PluginStorage.getItem(entry.key + ALIVE_SUFFIX); } catch (e) { return false; }
            if (beat === "hold") return false;
            return beat ? now - Number(beat) > LOST_AFTER : now - entry.opened > LOST_UNLOADED_AFTER;
        });
        lost.forEach(function (entry) { entry.finish(null); });
        return lost.length;
    };

    var heartbeatTimer = null;

    function beat(value) {
        var key = WG.dialogKey();
        if (dialogFinished || !isDialogKey(key)) return;
        try {
            var store = pluginStorage();
            if (store && store.getItem(key)) store.setItem(key + ALIVE_SUFFIX, value || String(Date.now()));
        } catch (e) { /* host is closing */ }
    }

    // Runs a native modal (file picker, window.confirm) that stops this page's timers while open.
    WG.holdDialog = function (show) {
        beat("hold");
        try { return show(); } finally { beat(); }
    };

    // Inside a dialog page: input data and a way to finish.
    WG.dialogKey = function () {
        var loc = global.location;
        var match = loc && loc.search ? /[?&]key=([^&]+)/.exec(loc.search) : null;
        return match ? decodeURIComponent(match[1]) : null;
    };

    WG.dialogData = function () {
        var key = WG.dialogKey();
        try { return JSON.parse(WG.app().PluginStorage.getItem(key)).data || {}; } catch (e) { return {}; }
    };

    var dialogFinished = false;

    function isDialogKey(key) {
        return typeof key === "string" && key.indexOf("wordgit.dialog.") === 0;
    }

    function markDialogClosedOnExit() {
        if (dialogFinished) return;
        var key = WG.dialogKey();
        if (!isDialogKey(key)) return;
        dialogFinished = true;
        try {
            var store = pluginStorage();
            if (!store) return;
            var raw = store.getItem(key);
            var state = null;
            try { state = JSON.parse(raw); } catch (e) { state = null; }
            if (state && state.closed) return;
            store.setItem(key, JSON.stringify({ closed: true, result: null }));
        } catch (e) { /* host is closing */ }
    }

    // Ensure closing any modal dialog via the window close button (e.g. macOS red ×) still
    // resolves WG.dialog() instead of hanging the caller forever.
    if (typeof global.addEventListener === "function" && isDialogKey(WG.dialogKey())) {
        global.addEventListener("pagehide", markDialogClosedOnExit);
        global.addEventListener("beforeunload", markDialogClosedOnExit);
        beat();
        heartbeatTimer = setInterval(function () {
            if (dialogFinished) clearInterval(heartbeatTimer);
            else beat();
        }, HEARTBEAT);
    }

    WG.finishDialog = function (result) {
        dialogFinished = true;
        var key = WG.dialogKey();
        if (key) {
            try {
                WG.app().PluginStorage.setItem(key, JSON.stringify({ closed: true, result: result === undefined ? null : result }));
            } catch (e) { /* host is closing */ }
        }
        setTimeout(function () {
            try { global.close(); } catch (e) { /* already closed */ }
        }, 30);
    };

    WG.notify = function (message, title) {
        return WG.dialog("message", title || "WordGit", 440, 230, { message: message, kind: "info" });
    };

    WG.confirm = async function (message, title, okLabel) {
        var result = await WG.dialog("message", title || "WordGit", 440, 240, { message: message, kind: "confirm", ok: okLabel || WG.T("common.ok") });
        return result === true;
    };

    WG.ask = function (title, options) {
        var height = options && options.diffDocument ? 490 : (options && options.multiline ? 360 : 250);
        return WG.dialog("ask", title, 540, height, options || {});
    };

    // Native file chooser through the WPS object model (a web <input type=file> hides the path).
    // Returns the chosen path, or null when cancelled or unavailable.
    WG.pickFile = function (title, save, initial, extensions) {
        try {
            var dialog = WG.app().FileDialog(save ? 2 : 3); // msoFileDialogSaveAs / msoFileDialogFilePicker
            try { dialog.Title = title; } catch (e) { /* optional */ }
            try { dialog.AllowMultiSelect = false; } catch (e) { /* optional */ }
            if (initial) try { dialog.InitialFileName = initial; } catch (e) { /* optional */ }
            if (!save) {
                try { dialog.Filters.Clear(); dialog.Filters.Add(WG.T(extensions ? "picker.documentsAndImages" : "picker.wordDocuments"), extensions || "*.docx"); } catch (e) { /* optional */ }
            }
            if (WG.holdDialog(function () { return dialog.Show(); }) === -1 && dialog.SelectedItems.Count > 0) return String(dialog.SelectedItems.Item(1));
        } catch (e) { /* fall back to typing the path */ }
        return null;
    };

    WG.homePath = function () {
        try { return String(WG.app().Env.GetHomePath()); } catch (e) { return ""; }
    };

    // Native folder chooser (msoFileDialogFolderPicker); null when cancelled or unavailable.
    WG.pickFolder = function (title, initial) {
        try {
            var dialog = WG.app().FileDialog(4);
            try { dialog.Title = title; } catch (e) { /* optional */ }
            if (initial) try { dialog.InitialFileName = initial; } catch (e) { /* optional */ }
            if (WG.holdDialog(function () { return dialog.Show(); }) === -1 && dialog.SelectedItems.Count > 0) return String(dialog.SelectedItems.Item(1));
        } catch (e) { /* fall back to typing the path */ }
        return null;
    };

    WG.escape = function (text) {
        return String(text == null ? "" : text).replace(/[&<>"']/g, function (c) {
            return { "&": "&amp;", "<": "&lt;", ">": "&gt;", "\"": "&quot;", "'": "&#39;" }[c];
        });
    };

    // ---- rich inline-colored diff viewer (summary.html & ask.html) ---------------------------

    function badgeKeyForDiffKind(kind) {
        if (kind === "modified") return "summary.badgeModified";
        if (kind === "added") return "summary.badgeAdded";
        if (kind === "removed") return "summary.badgeRemoved";
        if (kind === "formatted") return "summary.badgeFormatted";
        if (kind === "commentAdded") return "summary.badgeCommentAdded";
        if (kind === "commentResolved") return "summary.badgeCommentResolved";
        if (kind === "commentRemoved") return "summary.badgeCommentRemoved";
        return "";
    }

    function markSubstringHits(haystack, needle, indexMap, hits) {
        if (!haystack || !needle) return;
        var lowerHay = haystack.toLowerCase(), lowerNeedle = needle.toLowerCase();
        var pos = 0, step = Math.max(1, lowerNeedle.length);
        while (pos <= lowerHay.length - lowerNeedle.length) {
            var found = lowerHay.indexOf(lowerNeedle, pos);
            if (found < 0) break;
            for (var k = 0; k < lowerNeedle.length; k++) {
                hits[indexMap ? indexMap[found + k] : (found + k)] = true;
            }
            pos = found + step;
        }
    }

    function renderHighlightedText(text, query) {
        if (!text) return "";
        if (!query) return WG.escape(text);
        var hits = new Array(text.length);
        markSubstringHits(text, query, null, hits);
        var out = "", i = 0;
        while (i < text.length) {
            var flag = !!hits[i], end = i + 1;
            while (end < text.length && !!hits[end] === flag) end++;
            var slice = WG.escape(text.substring(i, end));
            out += flag ? '<mark class="diff-hit">' + slice + "</mark>" : slice;
            i = end;
        }
        return out;
    }

    function renderDiffSpansHtml(spans, blockKind, query) {
        spans = Array.isArray(spans) ? spans : [];
        var total = 0;
        spans.forEach(function (s) { if (s && s.text) total += s.text.length; });
        if (!total) return "";

        var hits = query ? new Array(total) : null;
        if (query) {
            var full = "", oldText = "", newText = "", oldMap = [], newMap = [], g = 0;
            spans.forEach(function (s) {
                if (!s || !s.text) return;
                var op = s.op || "eq";
                for (var c = 0; c < s.text.length; c++) {
                    var ch = s.text.charAt(c);
                    full += ch;
                    if (op !== "ins") { oldText += ch; oldMap.push(g); }
                    if (op !== "del") { newText += ch; newMap.push(g); }
                    g++;
                }
            });
            markSubstringHits(full, query, null, hits);
            markSubstringHits(oldText, query, oldMap, hits);
            markSubstringHits(newText, query, newMap, hits);
        }

        var html = "", cursor = 0;
        spans.forEach(function (s) {
            if (!s || !s.text) return;
            var op = s.op || "eq", text = s.text, inner = "";
            if (!hits) {
                inner = WG.escape(text);
            } else {
                var i = 0;
                while (i < text.length) {
                    var flag = !!hits[cursor + i], end = i + 1;
                    while (end < text.length && !!hits[cursor + end] === flag) end++;
                    var chunk = WG.escape(text.substring(i, end));
                    inner += flag ? '<mark class="diff-hit">' + chunk + "</mark>" : chunk;
                    i = end;
                }
                cursor += text.length;
            }
            if (op === "del") {
                html += blockKind === "modified"
                    ? '<del class="diff-span-del">' + inner + "</del>"
                    : '<span class="diff-line-del">' + inner + "</span>";
            } else if (op === "ins" && blockKind === "modified") {
                html += '<ins class="diff-span-ins">' + inner + "</ins>";
            } else {
                html += inner;
            }
        });
        return html;
    }

    var MAX_PAGE_ENRICH_OBJECTS = 300;
    var MAX_SHAPE_GROUP_DEPTH = 3;

    function isDiffBlockJumpable(block) {
        return !!(block && (block.kind !== "note" || !!block.targetType));
    }

    function pageLabelOf(block) {
        var page = Number(block && block.page) || 0;
        return page > 0 ? WG.T("summary.pageLabel", page) : "";
    }

    function formatJumpSuccess(block, displayIndex, livePage) {
        var page = livePage > 0 ? livePage : (Number(block && block.page) || 0);
        return page > 0
            ? WG.T("summary.jumpedPage", page, displayIndex)
            : WG.T("summary.jumped", displayIndex);
    }

    function isImageObject(shape, isInline) {
        var type = 0;
        try { type = Number(shape.Type) || 0; } catch (e) { type = 0; }
        return isInline ? (type === 3 || type === 4) : (type === 11 || type === 13);
    }

    function isChartObject(shape, isInline) {
        try {
            var hasChart = shape.HasChart;
            if (hasChart === true || hasChart === -1) return true;
        } catch (e) { /* older hosts may lack HasChart */ }
        var type = 0;
        try { type = Number(shape.Type) || 0; } catch (e) { type = 0; }
        return isInline ? (type === 12) : (type === 3);
    }

    function collectDiffObjects(doc, targetType) {
        var items = [], seq = 0;
        var wantChart = targetType === "chart";
        function scanShape(shape, outerStart, depth, outerAnchor, outerShape) {
            if (!shape || seq >= MAX_PAGE_ENRICH_OBJECTS * 2) return;
            var type = 0;
            try { type = Number(shape.Type) || 0; } catch (e) { type = 0; }
            var anchor = outerAnchor || null, start = outerStart;
            if (start === null) {
                try { anchor = shape.Anchor || null; } catch (e) { anchor = null; }
                start = anchor ? (Number(anchor.Start) || 0) : 0;
            }
            var rootShape = outerShape || shape;
            if (type === 6 && depth < MAX_SHAPE_GROUP_DEPTH) {
                try {
                    var groupItems = shape.GroupItems;
                    var gCount = Math.min(Number(groupItems && groupItems.Count) || 0, MAX_PAGE_ENRICH_OBJECTS);
                    for (var g = 1; g <= gCount; g++) {
                        try { scanShape(groupItems.Item(g), start, depth + 1, anchor, rootShape); } catch (e) { /* skip */ }
                    }
                } catch (e) { /* skip */ }
                return;
            }
            var match = wantChart ? isChartObject(shape, false) : isImageObject(shape, false);
            if (match) {
                items.push({ start: start, isInline: false, seq: seq++, range: anchor, target: shape, outerShape: rootShape });
            }
            try {
                var tf = shape.TextFrame;
                if (tf && Number(tf.HasText) !== 0 && tf.TextRange && tf.TextRange.InlineShapes) {
                    var tInline = tf.TextRange.InlineShapes;
                    var tiCount = Math.min(Number(tInline.Count) || 0, MAX_PAGE_ENRICH_OBJECTS);
                    for (var k = 1; k <= tiCount; k++) {
                        try {
                            var ish = tInline.Item(k);
                            if (!ish) continue;
                            var iMatch = wantChart ? isChartObject(ish, true) : isImageObject(ish, true);
                            if (!iMatch) continue;
                            var iRange = anchor;
                            if (!iRange) {
                                try { iRange = ish.Range || null; } catch (e) { iRange = null; }
                            }
                            items.push({ start: start, isInline: true, seq: seq++, range: iRange, target: ish, outerShape: rootShape });
                        } catch (e) { /* skip */ }
                    }
                }
            } catch (e) { /* optional */ }
        }
        try {
            var inline = doc.InlineShapes;
            var iCount = Math.min(Number(inline && inline.Count) || 0, MAX_PAGE_ENRICH_OBJECTS);
            for (var i = 1; i <= iCount; i++) {
                try {
                    var shape = inline.Item(i);
                    if (!shape) continue;
                    var match = wantChart ? isChartObject(shape, true) : isImageObject(shape, true);
                    if (!match) continue;
                    var range = shape.Range || null;
                    var start = range ? (Number(range.Start) || 0) : 0;
                    items.push({ start: start, isInline: true, seq: seq++, range: range, target: shape, outerShape: null });
                } catch (e) { /* skip inaccessible shape */ }
            }
        } catch (e) { /* optional */ }
        try {
            var shapes = doc.Shapes;
            var sCount = Math.min(Number(shapes && shapes.Count) || 0, MAX_PAGE_ENRICH_OBJECTS);
            for (var s = 1; s <= sCount; s++) {
                try { scanShape(shapes.Item(s), null, 0, null, null); } catch (e) { /* skip */ }
            }
        } catch (e) { /* optional */ }
        items.sort(function (a, b) {
            if (a.start !== b.start) return a.start - b.start;
            if (a.isInline !== b.isInline) return a.isInline ? -1 : 1;
            return a.seq - b.seq;
        });
        return items;
    }
    WG.collectDiffObjects = collectDiffObjects;

    function clampParagraphSelectionEnd(pStart, pEnd, rawText, desiredEnd) {
        var start = Number(pStart) || 0;
        var end = Number(pEnd) || start;
        var raw = String(rawText || "");
        var trimmedLen = raw.replace(/[\r\n\u0007]+$/, "").length;
        var maxEnd = raw.length > trimmedLen ? Math.min(end, start + trimmedLen) : end;
        maxEnd = Math.max(start, maxEnd);
        var target = typeof desiredEnd === "number" && isFinite(desiredEnd) ? desiredEnd : maxEnd;
        return Math.max(start, Math.min(maxEnd, target));
    }
    WG.clampParagraphSelectionEnd = clampParagraphSelectionEnd;

    function activateDocument(doc) {
        try {
            var active = WG.activeDocument();
            if (!active || String(active.FullName) !== String(doc.FullName)) doc.Activate();
        } catch (e) { try { doc.Activate(); } catch (e2) { /* ignore */ } }
    }

    function jumpToDiffObject(doc, block) {
        var idx = Number(block && block.targetIndex) || 0;
        var type = block && block.targetType;
        if (!doc || !type || idx < 1) return null;
        try {
            if (type === "table") {
                var tables = doc.Tables;
                var count = Number(tables && tables.Count) || 0;
                if (idx > count) return null;
                var table = tables.Item(idx);
                if (!table) return null;
                var range = table.Range || null;
                activateDocument(doc);
                var tSelected = false;
                if (typeof table.Select === "function") {
                    try { table.Select(); tSelected = true; } catch (e) { tSelected = false; }
                }
                if (!tSelected) {
                    if (!range) return null;
                    range.Select();
                }
                if (range) {
                    try { WG.app().ActiveWindow.ScrollIntoView(range, true); } catch (e) { /* ignore */ }
                }
                return { ok: true, page: range ? (Number(pageOf(range)) || 0) : 0 };
            }
            if (type === "image" || type === "chart") {
                var items = collectDiffObjects(doc, type);
                if (idx > items.length) return null;
                var picked = items[idx - 1];
                if (picked.isInline && !picked.outerShape && picked.range) {
                    selectAndScrollRange(doc, picked.range);
                } else {
                    activateDocument(doc);
                    var selected = false;
                    if (picked.target && typeof picked.target.Select === "function") {
                        try { picked.target.Select(); selected = true; } catch (e) { selected = false; }
                    }
                    if (!selected && picked.outerShape && typeof picked.outerShape.Select === "function") {
                        try { picked.outerShape.Select(); selected = true; } catch (e) { selected = false; }
                    }
                    if (!selected && picked.range) {
                        try { picked.range.Select(); } catch (e) { /* ignore */ }
                    }
                    if (picked.range) {
                        try { WG.app().ActiveWindow.ScrollIntoView(picked.range, true); } catch (e) { /* ignore */ }
                    }
                }
                return { ok: true, page: picked.range ? (Number(pageOf(picked.range)) || 0) : 0 };
            }
        } catch (e) {
            return null;
        }
        return null;
    }

    // Fills missing or live page numbers on targetType/targetIndex blocks using Information(3).
    WG.enrichDiffBlockPages = function (doc, blocks) {
        if (!doc || !Array.isArray(blocks) || !blocks.length) return;
        var needTable = false, needImage = false, needChart = false;
        for (var i = 0; i < blocks.length; i++) {
            var b = blocks[i];
            if (!b || !b.targetType || !(Number(b.targetIndex) >= 1)) continue;
            if (b.targetType === "table") needTable = true;
            else if (b.targetType === "image") needImage = true;
            else if (b.targetType === "chart") needChart = true;
        }
        if (!needTable && !needImage && !needChart) return;
        var tableRanges = null, images = null, charts = null;
        if (needTable) {
            tableRanges = [];
            try {
                var tables = doc.Tables;
                var tCount = Math.min(Number(tables && tables.Count) || 0, MAX_PAGE_ENRICH_OBJECTS);
                for (var t = 1; t <= tCount; t++) {
                    try { tableRanges.push(tables.Item(t).Range); } catch (e) { tableRanges.push(null); }
                }
            } catch (e) { tableRanges = []; }
        }
        if (needImage) images = collectDiffObjects(doc, "image");
        if (needChart) charts = collectDiffObjects(doc, "chart");
        for (var j = 0; j < blocks.length; j++) {
            var item = blocks[j];
            var idx = Number(item && item.targetIndex) || 0;
            if (!item || !item.targetType || idx < 1) continue;
            var range = null;
            if (item.targetType === "table" && tableRanges && idx <= tableRanges.length) range = tableRanges[idx - 1];
            else if (item.targetType === "image" && images && idx <= images.length) range = images[idx - 1].range;
            else if (item.targetType === "chart" && charts && idx <= charts.length) range = charts[idx - 1].range;
            if (!range) continue;
            var page = Number(pageOf(range)) || 0;
            if (page > 0) item.page = page;
        }
    };

    function diffBlockMatches(block, query, kind) {
        if (!block) return false;
        if (kind && kind !== "all") {
            if (kind === "comment") {
                if (String(block.kind || "").indexOf("comment") !== 0) return false;
            } else if (block.kind !== kind) {
                return false;
            }
        }
        if (!query) return true;
        var q = query.toLowerCase();
        if (block.section && String(block.section).toLowerCase().indexOf(q) >= 0) return true;
        var pageText = pageLabelOf(block);
        if (pageText && pageText.toLowerCase().indexOf(q) >= 0) return true;
        var full = "", oldText = "", newText = "";
        (block.spans || []).forEach(function (s) {
            if (!s || !s.text) return;
            full += s.text;
            if (s.op !== "ins") oldText += s.text;
            if (s.op !== "del") newText += s.text;
        });
        return full.toLowerCase().indexOf(q) >= 0 ||
            oldText.toLowerCase().indexOf(q) >= 0 ||
            newText.toLowerCase().indexOf(q) >= 0;
    }

    function normalizeDiffWs(text) {
        return String(text || "").replace(/[\r\n\t\u0007\u00A0\s]+/g, " ").trim();
    }

    function stripEllipsis(text) {
        return String(text || "").trim().replace(/…+$/, "").trim();
    }

    function mapNormOffsetToRaw(rawText, normStart, normLen) {
        var normToRaw = [], lastSpace = true;
        for (var i = 0; i < rawText.length; i++) {
            var ch = rawText.charAt(i);
            var isWs = ch === "\r" || ch === "\n" || ch === "\t" || ch === "\u0007" || ch === "\u00A0" || /\s/.test(ch);
            if (isWs) {
                if (!lastSpace) { normToRaw.push(i); lastSpace = true; }
            } else {
                normToRaw.push(i);
                lastSpace = false;
            }
        }
        var total = normToRaw.length;
        if (total > 0 && lastSpace) total--;
        if (total === 0) return null;
        var s = Math.min(Math.max(0, normStart), total);
        var rawStart = s < total ? normToRaw[s] : Math.min(rawText.length, normToRaw[total - 1] + 1);
        if (normLen <= 0) return { start: rawStart, len: 0 };
        var e = Math.min(total, s + normLen);
        if (e <= s) return { start: rawStart, len: 0 };
        return { start: rawStart, len: Math.max(0, normToRaw[e - 1] + 1 - rawStart) };
    }

    function extractCleanDiffProbe(text, focusStart, focusLen, avoidSpaces) {
        var maxLen = 80, bestStart = -1, bestLen = 0, bestOverlaps = false;
        var focusEnd = focusStart + Math.max(1, focusLen), i = 0;
        function ok(ch) {
            var code = ch.charCodeAt(0);
            if (code < 32 || ch === "/" || ch === "\uFFFC" || ch === "…" || (code >= 0xF000 && code <= 0xF8FF)) return false;
            return !avoidSpaces || (ch !== "\u00A0" && !/\s/.test(ch));
        }
        while (i < text.length) {
            while (i < text.length && !ok(text.charAt(i))) i++;
            var start = i;
            while (i < text.length && ok(text.charAt(i))) i++;
            var len = i - start;
            if (len <= 0) continue;
            var overlaps = start < focusEnd && i > focusStart;
            if ((overlaps && !bestOverlaps) || (overlaps === bestOverlaps && len > bestLen)) {
                bestStart = start; bestLen = len; bestOverlaps = overlaps;
            }
        }
        if (bestLen <= 0) return "";
        if (bestLen > maxLen) {
            if (bestOverlaps) {
                var desired = focusStart - Math.max(8, Math.floor((maxLen - Math.min(focusLen, 24)) / 2));
                bestStart = Math.max(bestStart, Math.min(bestStart + bestLen - maxLen, desired));
            }
            bestLen = maxLen;
        }
        return text.slice(bestStart, bestStart + bestLen);
    }

    function findOpenDocumentByPath(targetPath) {
        if (!targetPath) return null;
        try {
            var docs = WG.app().Documents;
            var count = Number(docs.Count) || 0;
            for (var i = 1; i <= count; i++) {
                var doc = docs.Item(i);
                try {
                    if (WG.samePath(WG.localPath(doc, false), targetPath)) return doc;
                } catch (e) { /* skip non-local doc */ }
            }
        } catch (e) { /* ignore */ }
        return null;
    }

    function selectAndScrollRange(doc, range) {
        try {
            var active = WG.activeDocument();
            if (!active || String(active.FullName) !== String(doc.FullName)) doc.Activate();
        } catch (e) { try { doc.Activate(); } catch (e2) { /* ignore */ } }
        range.Select();
        try { WG.app().ActiveWindow.ScrollIntoView(range, true); } catch (e) { /* ignore */ }
    }

    function buildParagraphSelection(pr2, normTarget, changeStart, changeLen, firstInsert, selectParagraph, minStart, maxEnd) {
        var pStart = Number(pr2.Start) || 0;
        var pEnd = Number(pr2.End) || pStart;
        var raw = String(pr2.Text || "");
        var lowBound = typeof minStart === "number" ? minStart : pStart;
        var highBound = typeof maxEnd === "number" ? maxEnd : pEnd;
        var safeEndLimit = clampParagraphSelectionEnd(pStart, highBound, raw, highBound);
        var range = pr2.Duplicate;
        var picked = false;
        if (!selectParagraph && firstInsert && firstInsert.length <= 80 && firstInsert.indexOf("^") < 0 && firstInsert.indexOf("\r") < 0) {
            var pNorm2 = normalizeDiffWs(raw);
            var baseOff = pNorm2.indexOf(normTarget);
            var hasFields = false;
            try { hasFields = (Number(pr2.Fields.Count) || 0) > 0; } catch (e) { /* ignore */ }
            if (!hasFields && baseOff >= 0) {
                var mapped = mapNormOffsetToRaw(raw, baseOff + changeStart, Math.min(changeLen, 160));
                if (mapped) {
                    var rs = Math.max(lowBound, Math.min(safeEndLimit, pStart + mapped.start));
                    var re = clampParagraphSelectionEnd(pStart, safeEndLimit, raw, rs + mapped.len);
                    re = Math.max(rs, re);
                    var exact = pr2.Duplicate;
                    exact.SetRange(rs, re);
                    if (normalizeDiffWs(exact.Text) === normalizeDiffWs(firstInsert.slice(0, Math.min(changeLen, 160)))) {
                        range = exact;
                        picked = true;
                    }
                }
            }
            if (!picked) {
                try {
                    var sub = pr2.Duplicate, sf = sub.Find;
                    sf.ClearFormatting();
                    if (sf.Execute(firstInsert, true, false, false, false, false, true, 0, false) &&
                        Number(sub.Start) >= pStart && Number(sub.End) <= pEnd) {
                        var subStart = Number(sub.Start);
                        var subEnd = Math.max(subStart, clampParagraphSelectionEnd(pStart, pEnd, raw, Number(sub.End)));
                        sub.SetRange(subStart, subEnd);
                        range = sub;
                        picked = true;
                    }
                } catch (e) { /* ignore */ }
            }
        }
        if (!picked && !selectParagraph) {
            var baseOff2 = normalizeDiffWs(raw).indexOf(normTarget);
            var mapped2 = baseOff2 >= 0 ? mapNormOffsetToRaw(raw, baseOff2 + changeStart, changeLen > 0 ? Math.min(changeLen, 160) : 0) : null;
            if (mapped2) {
                var rs2 = Math.max(lowBound, Math.min(safeEndLimit, pStart + mapped2.start));
                var re2 = Math.max(rs2, clampParagraphSelectionEnd(pStart, safeEndLimit, raw, rs2 + mapped2.len));
                range = pr2.Duplicate;
                range.SetRange(rs2, re2);
                picked = true;
            }
        }
        if (!picked) {
            range = pr2.Duplicate;
            var end2 = clampParagraphSelectionEnd(pStart, safeEndLimit, raw, pStart + 160);
            range.SetRange(pStart, end2);
        }
        return range;
    }

    function tryJumpToShapeText(doc, normTarget, changeStart, changeLen, firstInsert, expectedPos, selectParagraph) {
        var best = null, scanned = 0;
        var docLen = 1;
        try {
            var content = doc.Content;
            docLen = Math.max(1, (Number(content.End) || 0) - (Number(content.Start) || 0));
        } catch (e) { docLen = 1; }
        var shortTarget = normTarget.length > 36 ? normTarget.slice(0, 36) : normTarget;

        function considerShape(shape, outerShape, outerAnchor, depth) {
            if (!shape || scanned >= MAX_PAGE_ENRICH_OBJECTS) return;
            var type = 0;
            try { type = Number(shape.Type) || 0; } catch (e) { type = 0; }
            var rootShape = outerShape || shape;
            var anchor = outerAnchor || null;
            if (!anchor) {
                try { anchor = shape.Anchor || null; } catch (e) { anchor = null; }
            }
            if (type === 6 && depth < MAX_SHAPE_GROUP_DEPTH) {
                try {
                    var groupItems = shape.GroupItems;
                    var gCount = Math.min(Number(groupItems && groupItems.Count) || 0, MAX_PAGE_ENRICH_OBJECTS);
                    for (var g = 1; g <= gCount; g++) {
                        try { considerShape(groupItems.Item(g), rootShape, anchor, depth + 1); } catch (e) { /* skip */ }
                    }
                } catch (e) { /* skip */ }
                return;
            }
            scanned++;
            try {
                var tf = shape.TextFrame;
                if (!tf || Number(tf.HasText) === 0 || !tf.TextRange) return;
                var paragraphs = tf.TextRange.Paragraphs;
                var pCount = Math.min(Number(paragraphs && paragraphs.Count) || 0, MAX_PAGE_ENRICH_OBJECTS);
                var anchorStart = anchor ? (Number(anchor.Start) || 0) : 0;
                var dist = typeof expectedPos === "number" ? Math.abs((anchorStart / docLen) - expectedPos) : (anchorStart / docLen);
                for (var p = 1; p <= pCount; p++) {
                    var pr = paragraphs.Item(p).Range;
                    var pn = normalizeDiffWs(pr && pr.Text);
                    if (!pn) continue;
                    var score = pn === normTarget ? 4 : (pn.indexOf(normTarget) >= 0 ? 3 : (shortTarget.length >= 4 && pn.indexOf(shortTarget) >= 0 ? 2 : 0));
                    if (score > 0 && (!best || score > best.score || (score === best.score && dist < best.dist))) {
                        best = { score: score, dist: dist, pRange: pr.Duplicate || pr, outerShape: rootShape, anchor: anchor };
                    }
                }
            } catch (e) { /* inaccessible textframe */ }
        }

        try {
            var shapes = doc.Shapes;
            var sCount = Math.min(Number(shapes && shapes.Count) || 0, MAX_PAGE_ENRICH_OBJECTS);
            for (var i = 1; i <= sCount; i++) {
                try { considerShape(shapes.Item(i), null, null, 0); } catch (e) { /* skip */ }
            }
        } catch (e) { return null; }
        if (!best) return null;

        var range = buildParagraphSelection(best.pRange, normTarget, changeStart, changeLen, firstInsert, selectParagraph);
        activateDocument(doc);
        var selected = false;
        try { range.Select(); selected = true; } catch (e) { selected = false; }
        if (!selected && best.outerShape && typeof best.outerShape.Select === "function") {
            try { best.outerShape.Select(); } catch (e) { /* ignore */ }
            try { range.Select(); } catch (e) { /* keep outer shape selected */ }
        }
        var scrollTarget = best.anchor || range;
        try { WG.app().ActiveWindow.ScrollIntoView(scrollTarget, true); } catch (e) { /* ignore */ }
        return { page: Number(pageOf(scrollTarget)) || 0 };
    }

    function tryJumpToNote(doc, block) {
        var section = String((block && block.section) || "");
        var wantEndnote = /尾注|endnote/i.test(section);
        var wantFootnote = !wantEndnote && /脚注|footnote/i.test(section);
        if (!wantEndnote && !wantFootnote) return null;
        var notes = null;
        try { notes = wantEndnote ? doc.Endnotes : doc.Footnotes; } catch (e) { return null; }
        var count = Math.min(Number(notes && notes.Count) || 0, MAX_PAGE_ENRICH_OBJECTS);
        if (count < 1) return null;
        var picked = null;
        var idxMatch = /#\s*(\d+)/.exec(section);
        if (idxMatch) {
            var n = Number(idxMatch[1]) || 0;
            if (n >= 1 && n <= count) {
                try { picked = notes.Item(n); } catch (e) { picked = null; }
            }
        }
        if (!picked) {
            var wantText = "";
            ((block && block.spans) || []).forEach(function (s) {
                if (s && s.text && s.op !== "del") wantText += s.text;
            });
            var normWant = normalizeDiffWs(stripEllipsis(wantText));
            var shortWant = normWant.length > 24 ? normWant.slice(0, 24) : normWant;
            for (var i = 1; i <= count; i++) {
                try {
                    var note = notes.Item(i);
                    var nText = normalizeDiffWs(note && note.Range && note.Range.Text);
                    if (normWant && nText && (nText === normWant || nText.indexOf(normWant) >= 0 || (shortWant.length >= 4 && nText.indexOf(shortWant) >= 0))) {
                        picked = note;
                        break;
                    }
                } catch (e) { /* skip */ }
            }
        }
        if (!picked) return null;
        activateDocument(doc);
        var nRange = picked.Range || null;
        var refRange = picked.Reference || null;
        var selected = false;
        if (nRange) {
            try { nRange.Select(); selected = true; } catch (e) { selected = false; }
        }
        if (!selected && refRange) {
            try { refRange.Select(); } catch (e) { /* ignore */ }
        }
        var scrollTarget = refRange || nRange;
        if (scrollTarget) {
            try { WG.app().ActiveWindow.ScrollIntoView(scrollTarget, true); } catch (e) { /* ignore */ }
        }
        return { page: scrollTarget ? (Number(pageOf(scrollTarget)) || 0) : 0 };
    }

    function jumpToDiffText(doc, targetText, changeStart, changeLen, firstInsert, expectedPos, selectParagraph) {
        var normTarget = normalizeDiffWs(targetText);
        if (!normTarget) return null;
        var content = doc.Content;
        var docStart = Number(content.Start) || 0;
        var docEnd = Number(content.End) || 0;
        var docLen = Math.max(1, docEnd - docStart);
        var best = null;

        function consider(score, start, end, pRange) {
            var rel = (start - docStart) / docLen;
            var dist = typeof expectedPos === "number" ? Math.abs(rel - expectedPos) : rel;
            if (!best || score > best.score || (score === best.score && dist < best.dist)) {
                best = { score: score, start: start, end: end, dist: dist, pRange: pRange };
            }
        }

        [false, true].forEach(function (avoidSpaces) {
            if (best) return;
            var probe = extractCleanDiffProbe(targetText, changeStart, changeLen, avoidSpaces);
            if (!probe || (avoidSpaces && probe.length < 3)) return;
            var from = docStart, hits = 0, escaped = probe.replace(/\^/g, "^^");
            while (from < docEnd && hits < 24) {
                var cursor = content.Duplicate;
                cursor.SetRange(from, docEnd);
                var find = cursor.Find;
                find.ClearFormatting();
                if (!find.Execute(escaped, true, false, false, false, false, true, 0, false)) break;
                var hitStart = Number(cursor.Start), hitEnd = Number(cursor.End);
                if (hitStart < from || hitStart >= docEnd) break;
                hits++;
                var pRange = null, score = 1;
                try {
                    pRange = cursor.Paragraphs.Item(1).Range.Duplicate;
                    var pNorm = normalizeDiffWs(pRange.Text);
                    if (pNorm === normTarget) score = 4;
                    else if (pNorm.indexOf(normTarget) >= 0) score = 3;
                    else if (pNorm && normTarget.indexOf(pNorm) >= 0) score = 2;
                } catch (e) { /* ignore */ }
                consider(score, hitStart, hitEnd, pRange);
                var nextPos = Math.max(hitStart + 1, hitEnd);
                if (nextPos <= from) break;
                from = nextPos;
            }
        });

        if (!best) {
            try {
                var paragraphs = doc.Paragraphs;
                var total = Number(paragraphs.Count) || 0;
                var low = 1, high = total;
                if (total > 400 && typeof expectedPos === "number") {
                    var center = Math.max(1, Math.min(total, Math.round(expectedPos * total)));
                    low = Math.max(1, center - 120);
                    high = Math.min(total, center + 120);
                }
                var shortTarget = normTarget.length > 36 ? normTarget.slice(0, 36) : normTarget;
                for (var idx = low; idx <= high; idx++) {
                    var pr = paragraphs.Item(idx).Range;
                    var pn = normalizeDiffWs(pr.Text);
                    if (!pn) continue;
                    var s = pn === normTarget ? 4 : (pn.indexOf(normTarget) >= 0 ? 3 : (shortTarget.length >= 4 && pn.indexOf(shortTarget) >= 0 ? 2 : 0));
                    if (s > 0) consider(s, Number(pr.Start), Number(pr.End), pr.Duplicate);
                }
            } catch (e) { /* ignore */ }
        }
        if (!best) {
            return tryJumpToShapeText(doc, normTarget, changeStart, changeLen, firstInsert, expectedPos, selectParagraph);
        }

        var range;
        if (best.pRange) {
            range = buildParagraphSelection(best.pRange, normTarget, changeStart, changeLen, firstInsert, selectParagraph, docStart, docEnd);
        } else {
            range = content.Duplicate;
            range.SetRange(best.start, best.end);
        }
        selectAndScrollRange(doc, range);
        return { page: Number(pageOf(range)) || 0 };
    }

    // Jumps to the paragraph, inline edit, table, image, chart, or comment represented by a DiffBlock inside an open WPS document.
    WG.jumpToDiffBlock = function (targetPath, block, displayIndex) {
        if (!isDiffBlockJumpable(block)) return { ok: false, warning: true, message: WG.T("summary.jumpNotFound") };
        var doc = findOpenDocumentByPath(targetPath);
        if (!doc) return { ok: false, warning: true, message: WG.T("summary.jumpDocClosed") };
        try {
            if (block.kind === "commentRemoved") return { ok: false, warning: true, message: WG.T("summary.jumpCommentRemoved") };
            if (block.kind === "commentAdded" || block.kind === "commentResolved") {
                var author = block.commentAuthor || "", cText = stripEllipsis(block.commentText || "");
                if (!cText && block.spans && block.spans[0]) {
                    var disp = String(block.spans[0].text || ""), sep = disp.indexOf("：");
                    if (sep >= 0) { if (!author) author = disp.slice(0, sep).trim(); cText = stripEllipsis(disp.slice(sep + 1)); }
                    else cText = stripEllipsis(disp);
                }
                var want = normalizeDiffWs(cText);
                var comments = doc.Comments, count = Number(comments.Count) || 0, bestComment = null, bestScore = 0;
                for (var i = 1; i <= count; i++) {
                    var c = comments.Item(i), ca = String(c.Author || ""), ct = normalizeDiffWs(c.Range && c.Range.Text);
                    var am = !author || ca === author;
                    var sc = ct === want ? (am ? 6 : 4) : (ct.indexOf(want) === 0 ? (am ? 5 : 3) : (ct.toLowerCase().indexOf(want.toLowerCase()) >= 0 ? (am ? 2 : 1) : 0));
                    if (sc > bestScore) { bestScore = sc; bestComment = c; if (sc === 6) break; }
                }
                if (!bestComment) return { ok: false, warning: true, message: WG.T("summary.jumpNotFound") };
                selectAndScrollRange(doc, bestComment.Scope);
                return { ok: true, warning: false, message: formatJumpSuccess(block, displayIndex, Number(pageOf(bestComment.Scope)) || 0) };
            }
            if (block.targetType) {
                var objectHit = jumpToDiffObject(doc, block);
                if (objectHit) return { ok: true, warning: false, message: formatJumpSuccess(block, displayIndex, objectHit.page) };
                var objAnchor = stripEllipsis(block.anchor || "");
                if (objAnchor && jumpToDiffText(doc, objAnchor, 0, 0, "", block.position, false))
                    return { ok: true, warning: true, message: WG.T("summary.jumpedDeletedNeighbor") };
                var objSec = stripEllipsis(block.section || "");
                if (objSec && jumpToDiffText(doc, objSec, 0, 0, "", block.position, true))
                    return { ok: true, warning: true, message: WG.T("summary.jumpedDeletedSection") };
                return { ok: false, warning: true, message: WG.T("summary.jumpNotFound") };
            }
            if (block.kind === "removed") {
                var anchor = stripEllipsis(block.anchor || "");
                if (anchor && jumpToDiffText(doc, anchor, 0, 0, "", block.position, false))
                    return { ok: true, warning: true, message: WG.T("summary.jumpedDeletedNeighbor") };
                var sec = stripEllipsis(block.section || "");
                if (sec && jumpToDiffText(doc, sec, 0, 0, "", block.position, true))
                    return { ok: true, warning: true, message: WG.T("summary.jumpedDeletedSection") };
                return { ok: false, warning: true, message: WG.T("summary.jumpNotFound") };
            }
            var newText = "", changeStart = 0, changeLen = 0, firstInsert = "", found = false;
            (block.spans || []).forEach(function (s) {
                if (!s || !s.text) return;
                if (s.op === "del") {
                    if (!found && block.kind === "modified") { changeStart = newText.length; changeLen = 0; found = true; }
                    return;
                }
                if (s.op === "ins" && !found && block.kind === "modified") {
                    changeStart = newText.length; changeLen = s.text.length; firstInsert = s.text; found = true;
                }
                newText += s.text;
            });
            if (newText.length >= 1200 && newText.slice(-1) === "…") newText = newText.slice(0, -1);
            var isMod = block.kind === "modified";
            var textHit = newText ? jumpToDiffText(doc, newText, changeStart, isMod ? changeLen : 0, firstInsert, block.position, !isMod) : null;
            if (textHit)
                return { ok: true, warning: false, message: formatJumpSuccess(block, displayIndex, textHit.page) };
            var noteHit = tryJumpToNote(doc, block);
            if (noteHit)
                return { ok: true, warning: false, message: formatJumpSuccess(block, displayIndex, noteHit.page) };
            var fbSec = stripEllipsis(block.section || "");
            if (fbSec && jumpToDiffText(doc, fbSec, 0, 0, "", block.position, true))
                return { ok: true, warning: true, message: WG.T("summary.jumpedDeletedSection") };
            return { ok: false, warning: true, message: WG.T("summary.jumpNotFound") };
        } catch (error) {
            return { ok: false, warning: true, message: WG.T("summary.jumpFailed", WG.errorText(error)) };
        }
    };

    WG.mountDiffViewer = function (host, options) {
        options = options || {};
        var allBlocks = Array.isArray(options.blocks) && options.blocks.length
            ? options.blocks
            : [{ kind: "note", spans: [{ op: "eq", text: String(options.text || "") }] }];
        var omitted = Number(options.omittedBlocks) || 0;
        var rawPlainText = String(options.text || "");
        var headingText = String(options.heading || "");
        var onJump = typeof options.onJump === "function" ? options.onJump : null;

        host.innerHTML =
            '<div class="diff-toolbar">' +
                '<div class="pane-search-box diff-search-box">' +
                    '<input type="text" class="diff-search-input" placeholder="' + WG.escape(WG.T("summary.searchPlaceholder")) + '" aria-label="' + WG.escape(WG.T("summary.searchName")) + '">' +
                    '<button type="button" class="pane-search-clear diff-search-clear" title="' + WG.escape(WG.T("pane.clearSearch")) + '" hidden>×</button>' +
                "</div>" +
                '<select class="diff-kind-select" aria-label="' + WG.escape(WG.T("summary.filterName")) + '">' +
                    '<option value="all">' + WG.escape(WG.T("summary.filterAll")) + "</option>" +
                    '<option value="modified">' + WG.escape(WG.T("summary.filterModified")) + "</option>" +
                    '<option value="added">' + WG.escape(WG.T("summary.filterAdded")) + "</option>" +
                    '<option value="removed">' + WG.escape(WG.T("summary.filterRemoved")) + "</option>" +
                    '<option value="comment">' + WG.escape(WG.T("summary.filterComment")) + "</option>" +
                    '<option value="formatted">' + WG.escape(WG.T("summary.filterFormatted")) + "</option>" +
                "</select>" +
            "</div>" +
            '<div class="diff-blocks-scroll" role="region" aria-label="' + WG.escape(WG.T("summary.contentName")) + '"></div>';

        var input = host.querySelector(".diff-search-input");
        var clearBtn = host.querySelector(".diff-search-clear");
        var select = host.querySelector(".diff-kind-select");
        var list = host.querySelector(".diff-blocks-scroll");
        if (options.compact) list.classList.add("compact");
        var visibleBlocks = allBlocks.slice();
        var activeCardIdx = -1;
        var jumpFeedback = "";

        function countable(items) {
            return items.filter(isDiffBlockJumpable).length;
        }

        function stableDisplayNumber(block) {
            if (!isDiffBlockJumpable(block)) return 0;
            var n = 0;
            for (var i = 0; i < allBlocks.length; i++) {
                if (isDiffBlockJumpable(allBlocks[i])) n++;
                if (allBlocks[i] === block) return n;
            }
            return n;
        }

        function emitStatus(query, kind) {
            if (!options.onStatus) return;
            if (jumpFeedback) { options.onStatus(jumpFeedback, !!(query || kind !== "all")); return; }
            var total = countable(allBlocks);
            var matched = countable(visibleBlocks);
            var filtered = !!(query || kind !== "all");
            var base = total === 0 ? "" : (filtered ? WG.T("summary.matchCount", matched, total) : WG.T("summary.totalCount", total));
            var statusText = (base && onJump) ? (base + "  ·  " + WG.T("summary.jumpHint")) : base;
            options.onStatus(statusText, filtered);
        }

        function render() {
            var query = (input.value || "").trim();
            var kind = select.value || "all";
            jumpFeedback = "";
            activeCardIdx = -1;
            clearBtn.hidden = !input.value;
            list.classList.toggle("searching", !!query);
            visibleBlocks = allBlocks.filter(function (b) { return diffBlockMatches(b, query, kind); });

            if (!visibleBlocks.length) {
                list.innerHTML = '<div class="diff-empty">' + WG.escape(WG.T("summary.noMatches")) + "</div>";
            } else {
                var html = "", lastSection = null;
                visibleBlocks.forEach(function (b, idx) {
                    if (b.section && b.section !== lastSection) {
                        lastSection = b.section;
                        html += '<div class="diff-section-title">' + renderHighlightedText(b.section, query) + "</div>";
                    }
                    var kindClass = String(b.kind || "note").indexOf("comment") === 0 ? "comment" : (b.kind || "note");
                    var clickable = !!(onJump && isDiffBlockJumpable(b));
                    var badgeKey = badgeKeyForDiffKind(b.kind);
                    var badgeHtml = badgeKey ? '<span class="diff-badge badge-' + kindClass + '">' + WG.escape(WG.T(badgeKey, b.detail || "")) + "</span>" : "";
                    var pageText = pageLabelOf(b);
                    var pageHtml = pageText ? '<span class="diff-page-tag">' + renderHighlightedText(pageText, query) + "</span>" : "";
                    var jumpHtml = clickable ? '<span class="diff-jump-pill" aria-hidden="true">' + WG.escape(WG.T("summary.jumpAction")) + "</span>" : "";
                    var attrs = clickable ? (' data-idx="' + idx + '" role="button" tabindex="0"') : "";
                    html += '<div class="diff-card kind-' + kindClass + (clickable ? " clickable" : "") + '"' + attrs + ">" +
                        '<div class="diff-card-content">' + badgeHtml + pageHtml + '<span class="diff-card-body">' + renderDiffSpansHtml(b.spans, b.kind, query) + "</span></div>" + jumpHtml + "</div>";
                });
                if (omitted > 0 && !query && kind === "all") {
                    html += '<div class="diff-card kind-note"><div class="diff-card-content"><span class="diff-card-body">' +
                        WG.escape(WG.T("summary.omitted", omitted)) + "</span></div></div>";
                }
                list.innerHTML = html;
            }
            list.scrollTop = 0;
            emitStatus(query, kind);
        }

        function activateCard(node) {
            if (!onJump || !node) return;
            var idx = Number(node.getAttribute("data-idx"));
            var block = visibleBlocks[idx];
            if (!isDiffBlockJumpable(block)) return;
            activeCardIdx = idx;
            Array.prototype.forEach.call(list.querySelectorAll(".diff-card.active"), function (el) {
                el.classList.remove("active");
            });
            node.classList.add("active");
            var res = onJump(block, stableDisplayNumber(block));
            if (res && res.message) {
                jumpFeedback = res.message;
                if (options.onStatus) options.onStatus(jumpFeedback, true, !res.ok || !!res.warning);
            }
        }

        list.onclick = function (e) {
            var card = e.target && e.target.closest && e.target.closest(".diff-card.clickable");
            if (card) activateCard(card);
        };
        list.onkeydown = function (e) {
            if (e.key === "Enter" || e.key === " ") {
                var card = e.target && e.target.closest && e.target.closest(".diff-card.clickable");
                if (card) { e.preventDefault(); activateCard(card); }
            }
        };

        input.oninput = render;
        select.onchange = render;
        clearBtn.onclick = function () {
            input.value = "";
            input.focus();
            render();
        };
        input.onkeydown = function (e) {
            if (e.key === "Escape" && (input.value || select.value !== "all")) {
                e.preventDefault();
                e.stopPropagation();
                input.value = "";
                select.value = "all";
                render();
            }
        };

        render();

        return {
            focusSearch: function () { input.focus(); input.select(); },
            clearFilterIfActive: function () {
                if (input.value || select.value !== "all") {
                    input.value = "";
                    select.value = "all";
                    render();
                    return true;
                }
                return false;
            },
            update: function (next, preserveScroll) {
                next = next || {};
                allBlocks = Array.isArray(next.blocks) && next.blocks.length
                    ? next.blocks
                    : [{ kind: "note", spans: [{ op: "eq", text: String(next.text || "") }] }];
                omitted = Number(next.omittedBlocks) || 0;
                if (typeof next.text === "string") rawPlainText = next.text;
                if (typeof next.heading === "string") headingText = next.heading;
                if (typeof next.onJump === "function" || next.onJump === null) onJump = next.onJump;
                var prevTop = preserveScroll !== false ? list.scrollTop : 0;
                render();
                if (preserveScroll !== false && prevTop > 0) {
                    list.scrollTop = Math.min(prevTop, Math.max(0, list.scrollHeight - list.clientHeight));
                }
            },
            getCopyText: function () {
                var query = (input.value || "").trim(), kind = select.value || "all";
                if (!query && kind === "all" && rawPlainText) return rawPlainText;
                var lines = [], lastSec = null;
                if (headingText) lines.push(headingText);
                visibleBlocks.forEach(function (b) {
                    if (b.section && b.section !== lastSec) {
                        lines.push("", "## " + b.section);
                        lastSec = b.section;
                    }
                    var row = b.kind === "formatted" ? "[" + (b.detail || "") + "] " : "";
                    (b.spans || []).forEach(function (s) {
                        if (!s || !s.text) return;
                        if (b.kind === "modified" && s.op === "del") row += "[-" + s.text + "]";
                        else if (b.kind === "modified" && s.op === "ins") row += "[+" + s.text + "]";
                        else row += s.text;
                    });
                    lines.push(row);
                });
                return lines.join("\n").trim();
            }
        };
    };

    // Broadcast to task panes that history or the document changed.
    WG.touch = function () {
        try { WG.app().PluginStorage.setItem("wordgit.changed", String(Date.now())); } catch (e) { /* ignore */ }
    };
})(window);
