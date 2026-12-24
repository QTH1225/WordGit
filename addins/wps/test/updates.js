"use strict";

const assert = require("node:assert/strict");
const fs = require("node:fs");
const vm = require("node:vm");
const path = require("node:path");

function release(tag, options) {
    return Object.assign({
        tag_name: tag, draft: false, prerelease: tag.includes("-beta."),
        html_url: "https://example.invalid/",
        body: "更新日志"
    }, options || {});
}

async function run() {
    const api = "https://api.github.com/repos/QTH1225/WordGit/releases?per_page=25";
    const releases = [
        release("v0.12.3", {draft: true}),
        release("v0.12.1-beta.2"),
        release("v0.12.0"),
        release("v0.12.1-beta.10", {prerelease: false, assets: [
            {name: "WordGit-0.12.1-beta.10-linux-x86_64.tar.gz", state: "uploaded",
                browser_download_url: "https://example.invalid/"}
        ]})
    ];
    const prefsPath = "/test/wps-updates.json";
    const files = new Map([
        ["/addin/wordgit-config.json", '{"home":"/test"}'],
        [prefsPath, '{"shown":["0.12.1-beta.10"]}']
    ]);
    const calls = [];
    const scheduled = [];
    const kernel = {updates: {beta: false}};
    const win = {
        WORDGIT_VERSION: "0.12.0", navigator: {platform: "Linux x86_64"},
        WordGit: {
            readText: name => files.get(name),
            addinFolder: () => "/addin",
            // The Beta channel lives in the kernel's settings (settings/get, settings/set).
            call: async (endpoint, body) => {
                if (endpoint === "settings/set" && body.updates && typeof body.updates.beta === "boolean")
                    kernel.updates.beta = body.updates.beta;
                else assert.equal(endpoint, "settings/get");
                return JSON.parse(JSON.stringify(kernel));
            },
            dialog: async (page, title, width, height, data, modal) => {
                assert.equal(page, "update");
                assert.equal(modal, false);
                calls.push(data.result);
            }
        },
        wps: {FileSystem: {WriteFile: (name, value) => files.set(name, value)}},
        fetch: async (url, options) => {
            assert.equal(url, api);
            assert.equal(options.redirect, "error");
            assert.equal(options.credentials, "omit");
            return {status: 200, ok: true, text: async () => JSON.stringify(releases)};
        }
    };
    const inject = () => {
        for (const file of ["../js/strings.js", "../js/updates.js"])
            vm.runInNewContext(fs.readFileSync(path.join(__dirname, file), "utf8"), {
                window: win, AbortController,
                setTimeout: (fn, delay) => { if (delay === 5000) scheduled.push(fn); },
                clearTimeout: () => {}
            });
    };
    inject();
    const wg = win.WordGit;
    // A Beta flag kept locally by older versions moves to the kernel once and leaves the file.
    files.set(prefsPath, '{"beta":true,"ignoredVersion":""}');
    assert.equal(wg.updatePreferences().legacyBeta, true);
    assert.equal((await wg.migrateUpdateBeta({updates: {beta: false}})).updates.beta, true);
    assert.equal(kernel.updates.beta, true);
    assert.equal(wg.updatePreferences().legacyBeta, null);
    assert.equal(JSON.parse(files.get(prefsPath)).beta, undefined);
    const untouched = {updates: {beta: true}};
    assert.equal(await wg.migrateUpdateBeta(untouched), untouched, "Nothing to migrate keeps the settings");
    kernel.updates.beta = false;
    files.set(prefsPath, '{"shown":["0.12.1-beta.10"]}');
    assert.equal(await wg.updateBeta(), false);
    assert.equal((await wg.checkUpdates(false)).version, undefined);
    let result = await wg.checkUpdates(true);
    assert.equal(result.version, "0.12.1-beta.10");
    assert.equal(result.notes, "更新日志");
    assert.equal(result.url, "https://github.com/QTH1225/WordGit/releases/download/v0.12.1-beta.10/WordGit-0.12.1-beta.10-linux-x86_64.tar.gz");
    assert.equal(wg.isUpdateLink(result.url), true);
    assert.equal(wg.isUpdateLink("https://example.invalid/"), false);
    win.navigator.platform = "MacIntel";
    result = await wg.checkUpdates(true);
    assert.equal(result.direct, false);
    assert.ok(result.url.endsWith("/tag/v0.12.1-beta.10"));
    releases[3].assets.push({name: "WordGit-0.12.1-beta.10-macos-arm64.tar.gz", state: "uploaded",
        browser_download_url: "https://example.invalid/"});
    result = await wg.checkUpdates(true);
    assert.equal(result.direct, false);
    assert.ok(result.url.endsWith("/tag/v0.12.1-beta.10"));
    assert.equal(wg.isUpdateLink("https://github.com/QTH1225/WordGit/releases/download/v0.12.1-beta.10/WordGit-0.12.1-beta.10-macos-arm64.tar.gz"), false);
    releases[3].assets.push({name: "WordGit-0.12.1-beta.10-macos-universal.tar.gz", state: "uploaded",
        browser_download_url: "https://example.invalid/"});
    result = await wg.checkUpdates(true);
    assert.equal(result.url, "https://github.com/QTH1225/WordGit/releases/download/v0.12.1-beta.10/WordGit-0.12.1-beta.10-macos-universal.tar.gz");
    assert.equal(wg.isUpdateLink(result.url), true);
    win.navigator.platform = "Linux aarch64";
    result = await wg.checkUpdates(true);
    assert.equal(result.direct, false);
    assert.ok(result.url.endsWith("/tag/v0.12.1-beta.10"));
    win.WORDGIT_VERSION = "0.12.1-beta.11";
    assert.equal((await wg.checkUpdates(true)).version, undefined);
    win.WORDGIT_VERSION = "0.12.0";
    assert.equal(await wg.setUpdateBeta(true), true);
    wg.scheduleUpdateCheck();
    wg.scheduleUpdateCheck();
    assert.equal(scheduled.length, 1);
    await scheduled.shift()();
    assert.equal(calls.length, 1);
    wg.scheduleUpdateCheck();
    assert.equal(scheduled.length, 0);
    inject(); // Simulate restarting WPS; the kernel keeps the Beta choice.
    assert.equal(await wg.updateBeta(), true);
    wg.scheduleUpdateCheck();
    await scheduled.shift()();
    assert.equal(calls.length, 2, "A reminder without a choice disappeared on the next launch");
    wg.ignoreUpdate(calls[1].version);
    wg.ignoreUpdate("0.12.1-beta.2");
    assert.equal(wg.updatePreferences().ignoredVersion, "0.12.1-beta.10");
    inject();
    wg.scheduleUpdateCheck();
    await scheduled.shift()();
    assert.equal(calls.length, 2, "The explicitly ignored version was shown again");
    await wg.showUpdates();
    assert.equal(calls.length, 3);
    assert.equal(calls[2], undefined);
    assert.equal((await wg.checkUpdates(true)).version, "0.12.1-beta.10", "Manual checks must include an ignored version");
    releases.push(release("v0.12.1"));
    inject();
    wg.scheduleUpdateCheck();
    await scheduled.shift()();
    assert.equal(calls.length, 4);
    assert.equal(calls[3].version, "0.12.1", "The stable version should follow an ignored Beta");
    inject();
    wg.scheduleUpdateCheck();
    await wg.showUpdates();
    await scheduled.shift()();
    assert.equal(calls.length, 5, "A manual check must not be followed by a duplicate automatic popup");
    // Turning off automatic startup checks suppresses background prompts without blocking manual checks.
    kernel.updates.autoCheck = false;
    inject();
    wg.scheduleUpdateCheck();
    await scheduled.shift()();
    assert.equal(calls.length, 5, "Disabled autoCheck must suppress scheduled update popups");
    kernel.updates.autoCheck = true;
    let requested = 0, started = 0;
    const ribbon = { WordGit: {
        app: () => ({}), startup: () => { started++; }, showPane: () => {}, showUpdates: () => {},
        scheduleUpdateCheck: () => { requested++; }
    } };
    for (const file of ["../js/ribbon-buttons.js", "../js/ribbon.js"])
        vm.runInNewContext(fs.readFileSync(path.join(__dirname, file), "utf8"), {window: ribbon, setTimeout: fn => fn()});
    ribbon.OnAddinLoad({});
    assert.equal(started, 1, "Loading the add-in reads the kernel settings (language) and notices");
    assert.equal(requested, 0);
    ribbon.OnAction({Id: "WordGitUpdates"});
    assert.equal(requested, 0, "An id without a ribbon button does nothing");
    ribbon.OnAction({Id: "WordGitHistory"});
    assert.equal(requested, 1);
    assert.equal(ribbon.GetImage({Id: "WordGitHistory"}), "images/graph.svg");
    assert.equal(ribbon.WordGit.ribbonButtons.WordGitSettings.action, "settings");
    assert.equal(ribbon.GetImage({Id: "WordGitSettings"}), "images/settings.svg");

    // Verify WPS file:// URL decoding in core.js across spaces, '#', literal '%20', brackets, quotes,
    // URI-reserved delimiters, UNC shares, Unix paths and CJK usernames.
    function loadCoreWithHref(href) {
        const ctx = {
            URL,
            location: {href, search: href.includes("?") ? href.slice(href.indexOf("?")).split("#")[0] : ""},
            navigator: {platform: "Win32"},
            WordGit: {T: key => key}
        };
        ctx.window = ctx;
        vm.runInNewContext(fs.readFileSync(path.join(__dirname, "../js/core.js"), "utf8"), ctx);
        return ctx.WordGit;
    }
    const trickyWinHref = "file:///C:/Users/Binshuai%20Liu%20%231%20%5BLab%5D%20'A'%20&%20%2520%3B%2B%E5%BC%A0%E4%B8%89/AppData/Roaming/kingsoft/wps/jsaddons/WordGit_0.15.2/ui/pane.html?key=k1#top";
    const coreWin = loadCoreWithHref(trickyWinHref);
    assert.equal(
        coreWin.addinFolder(),
        "C:/Users/Binshuai Liu #1 [Lab] 'A' & %20;+张三/AppData/Roaming/kingsoft/wps/jsaddons/WordGit_0.15.2"
    );
    assert.equal(
        coreWin.baseUrl(),
        "file:///C:/Users/Binshuai%20Liu%20%231%20%5BLab%5D%20'A'%20&%20%2520%3B%2B%E5%BC%A0%E4%B8%89/AppData/Roaming/kingsoft/wps/jsaddons/WordGit_0.15.2/"
    );
    const trickyMacHref = "file:///Users/Alice%20%231%20%3F/Library/Containers/com.kingsoft.wpsoffice.mac/Data/.kingsoft/wps/jsaddons/WordGit_0.15.2/index.html";
    assert.equal(
        loadCoreWithHref(trickyMacHref).addinFolder(),
        "/Users/Alice #1 ?/Library/Containers/com.kingsoft.wpsoffice.mac/Data/.kingsoft/wps/jsaddons/WordGit_0.15.2"
    );
    const trickyUncHref = "file://corp-fs/profiles/Binshuai%20Liu%20%231/AppData/Roaming/kingsoft/wps/jsaddons/WordGit_0.15.2/ui/settings.html?key=1";
    assert.equal(
        loadCoreWithHref(trickyUncHref).addinFolder(),
        "//corp-fs/profiles/Binshuai Liu #1/AppData/Roaming/kingsoft/wps/jsaddons/WordGit_0.15.2"
    );

    // Verify WordOpenXML Flat OPC package namespace validation (CodeQL URL check hardening).
    const snapshotFiles = new Map();
    const coreCtx = {
        URL,
        location: {href: "file:///addin/index.html", search: ""},
        navigator: {platform: "Linux x86_64"},
        wps: {FileSystem: {
            Exists: p => snapshotFiles.has(p),
            WriteFile: (p, v) => snapshotFiles.set(p, v)
        }},
        WordGit: {T: key => key}
    };
    coreCtx.window = coreCtx;
    vm.runInNewContext(fs.readFileSync(path.join(__dirname, "../js/core.js"), "utf8"), coreCtx);
    const validOpc = '<?xml version="1.0" encoding="UTF-8" standalone="yes"?>\n<?mso-application progid="Word.Document"?>\n' +
        '<pkg:package xmlns:pkg="http://schemas.microsoft.com/office/2006/xmlPackage" xmlns:xsi="http://www.w3.org/2001/XMLSchema-instance"><pkg:part/></pkg:package>';
    coreCtx.WordGit.writeComparisonSnapshot({WordOpenXML: validOpc}, "/tmp/snap.xml");
    assert.equal(snapshotFiles.get("/tmp/snap.xml"), validOpc);
    for (const invalidOpc of [
        "",
        "<doc>http://schemas.microsoft.com/office/2006/xmlPackage</doc>",
        '<pkg:package xmlns:pkg="http://schemas.microsoft.com.evil.example/office/2006/xmlPackage"></pkg:package>',
        '<pkg:package xmlns:pkg="http://evil.example/?u=http://schemas.microsoft.com/office/2006/xmlPackage"></pkg:package>'
    ]) {
        assert.throws(() => coreCtx.WordGit.writeComparisonSnapshot({WordOpenXML: invalidOpc}, "/tmp/bad.xml"), /document\.snapshotUnsupported/);
    }

    // Verify WPS pane layout normalization, storage persistence, and dynamic Left/Right TaskPane re-docking
    // (including host recreation fallback when a Linux/macOS WPS build ignores in-place DockPosition mutation).
    const paneStore = new Map();
    const taskPanes = new Map();
    let nextPaneId = 1, immutableDock = false;
    const dockCtx = {
        URL,
        location: {href: "file:///addin/index.html", search: ""},
        navigator: {platform: "Linux x86_64"},
        wps: {
            WpsApplication: () => ({
                PluginStorage: {
                    getItem: k => paneStore.has(k) ? paneStore.get(k) : "",
                    setItem: (k, v) => paneStore.set(k, String(v))
                },
                GetTaskPane: id => taskPanes.get(String(id)) || null,
                CreateTaskPane: (url, title) => {
                    const id = String(nextPaneId++);
                    let dock = 2, initialized = false;
                    const tp = {
                        ID: id, url, Title: title, Width: 300, Visible: false, deleted: false,
                        get DockPosition() { return dock; },
                        set DockPosition(v) {
                            if (!immutableDock || !initialized) { dock = v; initialized = true; }
                        },
                        Delete() { this.deleted = true; taskPanes.delete(id); }
                    };
                    taskPanes.set(id, tp);
                    return tp;
                }
            })
        },
        WordGit: {T: key => key}
    };
    dockCtx.window = dockCtx;
    vm.runInNewContext(fs.readFileSync(path.join(__dirname, "../js/core.js"), "utf8"), dockCtx);
    vm.runInNewContext(fs.readFileSync(path.join(__dirname, "../js/flows.js"), "utf8"), dockCtx);

    assert.deepEqual(
        JSON.parse(JSON.stringify(dockCtx.WordGit.normalizePaneLayout(null))),
        {
            workspaceDock: "left",
            historyDock: "right",
            tabsPosition: "top",
            hideSingleTopTab: false,
            workspaceOrder: "files-first",
            workspaceSplit: 66,
            historyOrder: "commits-first",
            historySplit: 42
        },
        "normalizePaneLayout defaults to top tabs and commits-first history order"
    );
    assert.deepEqual(
        JSON.parse(JSON.stringify(dockCtx.WordGit.normalizePaneLayout({
            tabsPosition: "sidebar",
            historyOrder: "review-first"
        }))),
        {
            workspaceDock: "left",
            historyDock: "right",
            tabsPosition: "sidebar",
            hideSingleTopTab: false,
            workspaceOrder: "files-first",
            workspaceSplit: 66,
            historyOrder: "review-first",
            historySplit: 42
        },
        "normalizePaneLayout preserves explicit sidebar and review-first overrides"
    );
    assert.deepEqual(
        JSON.parse(JSON.stringify(dockCtx.WordGit.normalizePaneLayout({
            workspaceDock: "right",
            historyDock: "left",
            tabsPosition: "top",
            workspaceOrder: "tabs-first",
            workspaceSplit: 95,
            historyOrder: "commits-first",
            historySplit: 5
        }))),
        {
            workspaceDock: "right",
            historyDock: "left",
            tabsPosition: "top",
            hideSingleTopTab: false,
            workspaceOrder: "tabs-first",
            workspaceSplit: 85,
            historyOrder: "commits-first",
            historySplit: 15
        }
    );
    dockCtx.WordGit.applyPaneLayout({workspaceDock: "right", historyDock: "left", tabsPosition: "top", workspaceSplit: 40});
    assert.equal(dockCtx.WordGit.readStoredPaneLayout().workspaceDock, "right");
    assert.equal(dockCtx.WordGit.readStoredPaneLayout().historyDock, "left");
    assert.equal(dockCtx.WordGit.readStoredPaneLayout().tabsPosition, "top");
    assert.equal(dockCtx.WordGit.readStoredPaneLayout().workspaceSplit, 40);
    dockCtx.WordGit.applyPaneLayout({workspaceDock: "left", historyDock: "right", tabsPosition: "sidebar", workspaceSplit: 66});

    const ws1 = dockCtx.WordGit.showWorkspacePane();
    const hp1 = dockCtx.WordGit.showPane();
    assert.equal(ws1.DockPosition, 0, "Workspace pane defaults to Left (0)");
    assert.equal(hp1.DockPosition, 2, "History pane defaults to Right (2)");

    // Mutable host: in-place re-docking swaps sides without creating extra TaskPanes
    dockCtx.WordGit.syncPaneDocking({workspaceDock: "right", historyDock: "left"});
    assert.equal(ws1.DockPosition, 2);
    assert.equal(hp1.DockPosition, 0);
    assert.equal(nextPaneId, 3);

    // Immutable DockPosition host: visible pane is cleanly recreated on the requested side preserving width
    immutableDock = true;
    ws1.Width = 372;
    dockCtx.WordGit.syncPaneDocking({workspaceDock: "left", historyDock: "right"});
    const recreatedWs = taskPanes.get(paneStore.get("wordgit.workspace"));
    const recreatedHp = taskPanes.get(paneStore.get("wordgit.pane"));
    assert.equal(ws1.deleted, true);
    assert.equal(recreatedWs.DockPosition, 0);
    assert.equal(recreatedWs.Width, 372);
    assert.equal(recreatedWs.Visible, true);
    assert.equal(recreatedHp.DockPosition, 2);
    assert.equal(recreatedHp.Visible, true);

    // Ribbon toggleWorkspacePane / togglePane collapse when visible and reopen when clicked again
    dockCtx.WordGit.toggleWorkspacePane();
    assert.equal(recreatedWs.Visible, false, "toggleWorkspacePane hides visible Workspace pane");
    dockCtx.WordGit.toggleWorkspacePane();
    assert.equal(recreatedWs.Visible, true, "toggleWorkspacePane reopens hidden Workspace pane");
    dockCtx.WordGit.togglePane();
    assert.equal(recreatedHp.Visible, false, "togglePane hides visible History pane");
    dockCtx.WordGit.togglePane();
    assert.equal(recreatedHp.Visible, true, "togglePane reopens hidden History pane");

    // Settings option label & wheel guard: no OfficeTab suffix, and wheel over <select>/<input type=number> scrolls container
    wg.setLanguage("en");
    assert.equal(wg.T("settings.tabsTop"), "Top horizontal bar (default)");
    assert.equal(wg.T("settings.tabsSidebar"), "Inside Project Panel");
    wg.setLanguage("zh-CN");
    assert.equal(wg.T("settings.tabsTop"), "窗口顶部横排（默认）");
    assert.equal(wg.T("settings.tabsSidebar"), "项目管理侧栏内");
    const scroller = {
        tagName: "DIV",
        style: {overflowY: "auto"},
        scrollHeight: 600,
        clientHeight: 240,
        scrollWidth: 300,
        clientWidth: 300,
        scrollTop: 0,
        scrollLeft: 0,
        parentElement: {tagName: "HTML"}
    };
    for (const ctrl of [
        {tagName: "SELECT", parentElement: scroller},
        {tagName: "INPUT", type: "number", parentElement: scroller}
    ]) {
        let prevented = false;
        dockCtx.WordGit.handleOptionWheel({
            target: ctrl,
            deltaMode: 0,
            deltaY: 48,
            deltaX: 0,
            preventDefault: () => { prevented = true; }
        });
        assert.equal(prevented, true, "Wheel on option control must call preventDefault()");
    }
    assert.equal(scroller.scrollTop, 96, "Wheel over option controls forwards vertical delta to scroll container");

    console.log("PASS: WPS stable/Beta ordering, kernel Beta setting and its migration, downloads, later and ignore choices, higher releases and manual checks");
}
run().catch(error => { console.error(error); process.exitCode = 1; });
