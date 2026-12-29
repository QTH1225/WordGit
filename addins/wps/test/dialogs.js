"use strict";

const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

function makeStorage() {
    const map = new Map();
    return {
        map,
        getItem: key => (map.has(key) ? map.get(key) : null),
        setItem: (key, value) => { map.set(key, String(value)); },
        removeItem: key => { map.delete(key); }
    };
}

function loadContext(files, options) {
    const opts = options || {};
    const store = opts.store || makeStorage();
    const listeners = new Map();
    const timers = [];
    let nextTimer = 1;
    const win = {
        navigator: { platform: opts.platform || "MacIntel" },
        location: { href: "file:///Users/test/addin/ui/message.html" + (opts.search || ""), search: opts.search || "" },
        document: {
            documentElement: { removeAttribute() {}, setAttribute() {} },
            addEventListener() {}
        },
        addEventListener(name, handler) {
            if (!listeners.has(name)) listeners.set(name, []);
            listeners.get(name).push(handler);
        },
        close() {
            win.closed = true;
            for (const fn of listeners.get("pagehide") || []) fn();
        },
        Application: {
            PluginStorage: store,
            ShowDialog: opts.showDialog || (() => {})
        },
        wps: { FileSystem: { Exists: () => false, ReadFile: () => "" } },
        listeners,
        store
    };
    const context = {
        window: win,
        location: win.location,
        document: win.document,
        navigator: win.navigator,
        console,
        setTimeout: fn => { timers.push(fn); return nextTimer++; },
        clearTimeout() {},
        setInterval: fn => {
            const id = nextTimer++;
            timers.push({ id, fn });
            return id;
        },
        clearInterval(id) {
            const idx = timers.findIndex(item => item && item.id === id);
            if (idx >= 0) timers.splice(idx, 1);
        }
    };
    vm.createContext(context);
    for (const file of files) {
        vm.runInContext(fs.readFileSync(path.join(__dirname, "..", "js", file), "utf8"), context);
    }
    return {
        win,
        store,
        wg: win.WordGit,
        // Every script run shares this context, so its clock can be replaced.
        setNow(now) { vm.runInContext("Date", context).now = now; },
        emit(eventName) {
            for (const fn of listeners.get(eventName) || []) fn();
        },
        flushTimeouts() {
            while (timers.length) {
                const entry = timers.shift();
                if (typeof entry === "function") entry();
            }
        },
        tickIntervals() {
            for (const entry of timers.slice()) {
                if (entry && typeof entry.fn === "function") entry.fn();
            }
        }
    };
}

async function run() {
    // 1. Closing a dialog via window close button (pagehide / beforeunload) resolves with null.
    for (const eventName of ["pagehide", "beforeunload"]) {
        const key = "wordgit.dialog.close-" + eventName;
        const store = makeStorage();
        store.setItem(key, JSON.stringify({ data: { message: "ok" }, result: null }));
        const ctx = loadContext(["strings.js", "core.js"], { store, search: "?key=" + key });
        ctx.emit(eventName);
        const saved = JSON.parse(store.getItem(key));
        assert.equal(saved.closed, true, eventName + " must mark dialog closed");
        assert.equal(saved.result, null, eventName + " must resolve dialog with null");
    }

    // 2. Explicit finishDialog(true) preserves result even when pagehide fires during close().
    {
        const key = "wordgit.dialog.ok-button";
        const store = makeStorage();
        store.setItem(key, JSON.stringify({ data: { message: "done" }, result: null }));
        const ctx = loadContext(["strings.js", "core.js"], { store, search: "?key=" + key });
        ctx.wg.finishDialog(true);
        ctx.flushTimeouts();
        const saved = JSON.parse(store.getItem(key));
        assert.equal(ctx.win.closed, true);
        assert.equal(saved.closed, true);
        assert.equal(saved.result, true);
    }

    // 3. progress.html (wordgit.progress.*) must not get auto-marked as closed.
    {
        const key = "wordgit.progress.123";
        const store = makeStorage();
        store.setItem(key, JSON.stringify({ done: false }));
        const ctx = loadContext(["strings.js", "core.js"], { store, search: "?key=" + key });
        ctx.emit("pagehide");
        ctx.emit("beforeunload");
        assert.equal(JSON.parse(store.getItem(key)).closed, undefined);
    }

    // 4. ShowDialog throwing synchronously rejects instead of leaking storage and hanging.
    {
        const store = makeStorage();
        const ctx = loadContext(["strings.js", "core.js"], {
            store,
            showDialog() { throw new Error("dialog blocked"); }
        });
        await assert.rejects(() => ctx.wg.dialog("message", "Test", 400, 200, {}), /dialog blocked/);
        assert.equal(store.map.size, 0, "ShowDialog failure must remove pending storage entry");
    }

    // 5. WG.run releases `busy` before awaiting post-action WG.notify so a stuck popup cannot lock other actions.
    {
        const ctx = loadContext(["strings.js", "core.js", "flows.js"]);
        const calls = [];
        let releaseFirstNotify;
        let markNotifyStarted;
        const notifyStarted = new Promise(resolve => { markNotifyStarted = resolve; });
        let notifyCount = 0;
        ctx.wg.notify = msg => {
            notifyCount++;
            calls.push("notify:" + msg);
            if (notifyCount === 1) {
                markNotifyStarted();
                return new Promise(resolve => { releaseFirstNotify = resolve; });
            }
            return Promise.resolve(true);
        };
        const firstRun = ctx.wg.run("提交版本", async () => {
            calls.push("commit");
            return "已提交版本 1";
        });
        await notifyStarted;
        assert.deepEqual(calls, ["commit", "notify:已提交版本 1"]);

        // Second action starts immediately without hitting "正在提交版本，请等待当前操作完成。".
        await ctx.wg.run("切换分支", async () => {
            calls.push("switch");
            return null;
        });
        assert.deepEqual(calls, ["commit", "notify:已提交版本 1", "switch"]);
        releaseFirstNotify(null);
        await firstRun;
    }

    // 6. A dialog destroyed without unload events (#13) is released when the next action starts;
    //    one that still sends heartbeats, or is inside a native file picker, keeps the lock.
    {
        const realNow = Date.now;
        let now = 1000000;
        const ctx = loadContext(["strings.js", "core.js", "flows.js"]);
        ctx.setNow(() => now);
        ctx.wg.settle = () => new Promise(resolve => setImmediate(resolve));
        const messages = [];
        const first = ctx.wg.run("关联仓库", async () => {
            const answer = await ctx.wg.dialog("remote", "关联仓库", 400, 300, {});
            messages.push("answer:" + answer);
            return null;
        });
        const key = Array.from(ctx.store.map.keys()).find(name => name.startsWith("wordgit.dialog."));
        assert.ok(key);
        ctx.wg.notify = async message => { messages.push("notify:" + message); };
        const second = () => ctx.wg.run("合并分支", async () => { messages.push("merge"); return null; });

        ctx.store.setItem(key + ".alive", String(now));
        now += 2000;
        await second();
        assert.equal(messages.length, 1, "a live dialog keeps the busy lock");
        assert.match(messages[0], /关联仓库/);

        ctx.store.setItem(key + ".alive", "hold");
        now += 600000;
        await second();
        assert.equal(messages.length, 2, "a native picker keeps the busy lock");

        ctx.store.setItem(key + ".alive", String(now));
        now += 5000;
        await second();
        await first;
        assert.deepEqual(messages.slice(2), ["answer:null", "merge"]);
        assert.equal(ctx.store.map.has(key) || ctx.store.map.has(key + ".alive"), false);
        assert.equal(Date.now, realNow);
    }

    // 7. The dialog page records heartbeats until it finishes.
    {
        const key = "wordgit.dialog.heartbeat";
        const store = makeStorage();
        store.setItem(key, JSON.stringify({ data: {}, result: null }));
        const ctx = loadContext(["strings.js", "core.js"], { store, search: "?key=" + key });
        assert.ok(Number(store.getItem(key + ".alive")) > 0);
        assert.equal(ctx.wg.holdDialog(() => store.getItem(key + ".alive")), "hold");
        assert.ok(Number(store.getItem(key + ".alive")) > 0);
        ctx.wg.finishDialog(null);
        store.removeItem(key + ".alive");
        ctx.tickIntervals();
        assert.equal(store.getItem(key + ".alive"), null);
    }

    // 8. Panes stop polling WPS while closed and while a comparison opens and closes documents.
    {
        const ctx = loadContext(["strings.js", "core.js"]);
        const pane = { Visible: true };
        ctx.win.Application.GetTaskPane = () => pane;
        ctx.store.setItem("wordgit.pane", "7");
        assert.equal(ctx.wg.pollingPaused("wordgit.pane"), false);
        pane.Visible = false;
        assert.equal(ctx.wg.pollingPaused("wordgit.pane"), true);
        pane.Visible = true;
        ctx.store.setItem("wordgit.comparing", String(Date.now()));
        assert.equal(ctx.wg.pollingPaused("wordgit.pane"), true);
        ctx.store.setItem("wordgit.comparing", String(Date.now() - 120000));
        assert.equal(ctx.wg.pollingPaused("wordgit.pane"), false, "an abandoned marker expires");

        assert.equal(ctx.wg.isCompareHelper({ Path: "", Name: "WPS文字文稿13" }), true);
        assert.equal(ctx.wg.isCompareHelper({ Path: "", Name: "文字文稿1" }), false);
        assert.equal(ctx.wg.isCompareHelper({ Path: "D:\\a", Name: "WPS文字文稿13" }), false);
    }

    // 9. A comparison is saved under its own name in the session folder and its inputs are removed,
    //    also when the host refuses to save it.
    for (const refuses of [false, true]) {
        const ctx = loadContext(["strings.js", "core.js", "flows.js"]);
        const removed = [], saved = [];
        ctx.wg.setLanguage("zh-CN");
        let activated = 0;
        const result = { Activate() { activated++; } };
        ctx.wg.activeDocument = () => ({ Saved: true });
        ctx.wg.localPath = () => "D:\\稿件\\论文.docx";
        ctx.wg.call = async endpoint => endpoint === "status" ? { head: "a1", historyPath: "D:\\稿件\\论文.docx" }
            : { session: "C:\\s\\01", original: "C:\\s\\01\\基准版本.docx", revised: "C:\\s\\01\\当前稿.docx" };
        ctx.wg.compare = async () => result;
        ctx.wg.saveAs = (doc, target) => { if (refuses) throw new Error("refused"); saved.push(target); };
        ctx.wg.removeComparisonSnapshot = target => { removed.push(target); };
        ctx.wg.notify = async message => { throw new Error("unexpected message: " + message); };
        await ctx.wg.compareLatest();
        assert.deepEqual(saved, refuses ? [] : ["C:\\s\\01\\论文-版本对比.docx"]);
        assert.deepEqual(removed, ["C:\\s\\01\\基准版本.docx", "C:\\s\\01\\当前稿.docx"]);
        assert.equal(activated, 1);
    }

    // 10. Live diff probe detects heavy unsaved docs and signature changes, and compact diff viewer
    //     toggles .compact / .searching and preserves scroll/filter across update().
    {
        const ctx = loadContext(["strings.js", "core.js"]);
        ctx.wg.setLanguage("zh-CN");
        assert.equal(ctx.wg.probeLiveDiff(null, "h1").available, false);
        assert.equal(ctx.wg.probeLiveDiff({ get Saved() { throw new Error("com fail"); } }, "h1").available, false);
        const lightDoc = {
            Saved: true, Content: { End: 1200 }, Paragraphs: { Count: 8 },
            Comments: { Count: 1 }, Revisions: { Count: 0 },
            InlineShapes: { Count: 2 }, Shapes: { Count: 1 }, Tables: { Count: 1 },
            Fields: { Count: 3 }, Footnotes: { Count: 0 }, Endnotes: { Count: 0 }, Sections: { Count: 2 }
        };
        const p1 = ctx.wg.probeLiveDiff(lightDoc, "abc123");
        assert.equal(p1.available, true);
        assert.equal(p1.saved, true);
        assert.equal(p1.heavyForAutoXml, false);
        lightDoc.Saved = false;
        lightDoc.Paragraphs.Count = 9;
        const p2 = ctx.wg.probeLiveDiff(lightDoc, "abc123");
        assert.equal(p2.saved, false);
        assert.notEqual(p2.signature, p1.signature);
        assert.notEqual(ctx.wg.probeLiveDiff(lightDoc, "def456").signature, p2.signature);
        for (const [prop, val] of [["Shapes", 2], ["Fields", 4], ["Footnotes", 1], ["Endnotes", 1], ["Sections", 3]]) {
            const mutated = Object.assign({}, lightDoc, { [prop]: { Count: val } });
            assert.notEqual(ctx.wg.probeLiveDiff(mutated, "abc123").signature, p2.signature, prop + " change must update signature");
        }
        const heavyChars = Object.assign({}, lightDoc, { Content: { End: 60001 } });
        assert.equal(ctx.wg.probeLiveDiff(heavyChars, "abc123").heavyForAutoXml, true);
        const heavyImages = Object.assign({}, lightDoc, { InlineShapes: { Count: 15 }, Shapes: { Count: 1 } });
        assert.equal(ctx.wg.probeLiveDiff(heavyImages, "abc123").heavyForAutoXml, true, "inline + floating shapes > 15 triggers heavy");
        // Inline and floating shape counts remain distinct in the signature even when their sum is unchanged.
        const swapA = Object.assign({}, lightDoc, { InlineShapes: { Count: 2 }, Shapes: { Count: 1 } });
        const swapB = Object.assign({}, lightDoc, { InlineShapes: { Count: 1 }, Shapes: { Count: 2 } });
        assert.notEqual(
            ctx.wg.probeLiveDiff(swapA, "abc123").signature,
            ctx.wg.probeLiveDiff(swapB, "abc123").signature,
            "inline vs floating shape counts must be distinct in signature"
        );
        // Saved-file mtime/size updates signature when statSync is available and fails gracefully otherwise.
        let diskMeta = { mtimeMs: 1700000000123, size: 4096 };
        ctx.win.wps.FileSystem.Exists = p => p === "D:\\doc.docx";
        ctx.win.wps.FileSystem.statSync = p => (p === "D:\\doc.docx" ? diskMeta : null);
        const savedDoc = Object.assign({}, lightDoc, { Saved: true });
        const d1 = ctx.wg.probeLiveDiff(savedDoc, "abc123", "D:\\doc.docx");
        diskMeta = { mtimeMs: 1700000000999, size: 4096 };
        const d2 = ctx.wg.probeLiveDiff(savedDoc, "abc123", "D:\\doc.docx");
        diskMeta = { mtimeMs: 1700000000999, size: 8192 };
        const d3 = ctx.wg.probeLiveDiff(savedDoc, "abc123", "D:\\doc.docx");
        assert.notEqual(d2.signature, d1.signature, "saved-file mtime change must update signature");
        assert.notEqual(d3.signature, d2.signature, "saved-file size change must update signature");
        const unsavedDoc = Object.assign({}, lightDoc, { Saved: false });
        assert.ok(ctx.wg.probeLiveDiff(unsavedDoc, "abc123", "D:\\doc.docx").signature.endsWith(":0:0"),
            "unsaved doc must not stat disk file");
        ctx.win.wps.FileSystem.statSync = () => { throw new Error("unsupported"); };
        assert.ok(ctx.wg.probeLiveDiff(savedDoc, "abc123", "D:\\doc.docx").signature.endsWith(":0:0"),
            "throwing statSync must fall back cleanly to 0:0");
        delete ctx.win.wps.FileSystem.statSync;
        ctx.win.wps.FileSystem.Exists = () => false;

        // Verify refresh-only i18n keys exist in both zh-CN and en and use text Refresh (no ↻ icon).
        ctx.wg.setLanguage("zh-CN");
        assert.ok(ctx.wg.T("pane.changesManualHint").length > 0);
        assert.match(ctx.wg.T("pane.changesRefreshTip"), /页眉页脚/);
        assert.equal(/↻/.test(ctx.wg.T("pane.changesRefreshTip") + ctx.wg.T("pane.changesHeavyHint") + ctx.wg.T("pane.changesManualHint")), false,
            "zh-CN changes hints must reference 刷新 text instead of ↻");
        ctx.wg.setLanguage("en");
        assert.ok(ctx.wg.T("pane.changesManualHint").length > 0);
        assert.match(ctx.wg.T("pane.changesRefreshTip"), /headers, footers/i);
        assert.equal(/↻/.test(ctx.wg.T("pane.changesRefreshTip") + ctx.wg.T("pane.changesHeavyHint") + ctx.wg.T("pane.changesManualHint")), false,
            "en changes hints must reference Refresh text instead of ↻");
        ctx.wg.setLanguage("zh-CN");

        const makeEl = () => {
            const classes = new Set();
            return {
                value: "", innerHTML: "", hidden: false, scrollTop: 0, scrollHeight: 400, clientHeight: 150,
                classList: {
                    add: c => classes.add(c),
                    remove: c => classes.delete(c),
                    toggle: (c, f) => { if (f === undefined ? !classes.has(c) : f) classes.add(c); else classes.delete(c); },
                    contains: c => classes.has(c)
                },
                querySelectorAll: () => []
            };
        };
        const input = makeEl(), clearBtn = makeEl(), select = makeEl(), list = makeEl();
        select.value = "all";
        const host = {
            innerHTML: "",
            querySelector: sel => ({
                ".diff-search-input": input,
                ".diff-search-clear": clearBtn,
                ".diff-kind-select": select,
                ".diff-blocks-scroll": list
            })[sel] || null
        };
        const jumped = [];
        const viewer = ctx.wg.mountDiffViewer(host, {
            compact: true,
            blocks: [{ kind: "modified", section: "1. 引言", spans: [{ op: "del", text: "旧" }, { op: "ins", text: "新" }] }],
            onJump: (block, idx) => { jumped.push({ block, idx }); return { ok: true, message: "ok" }; }
        });
        assert.equal(list.classList.contains("compact"), true);
        assert.equal(list.classList.contains("searching"), false);
        assert.match(list.innerHTML, /class="diff-card-content"/);
        input.value = "新";
        list.scrollTop = 48;
        viewer.update({
            blocks: [
                { kind: "added", section: "2. 方法", spans: [{ op: "ins", text: "新段落" }] },
                { kind: "removed", section: "2. 方法", spans: [{ op: "del", text: "无关" }] }
            ],
            omittedBlocks: 0
        }, true);
        assert.equal(list.classList.contains("searching"), true);
        assert.equal(list.scrollTop, 48, "update() preserves scrollTop when preserveScroll is true");
        assert.match(list.innerHTML, /<mark class="diff-hit">新<\/mark>段落/);
        assert.doesNotMatch(list.innerHTML, /无关/);
        input.value = "";
        const card = { getAttribute: () => "0", classList: { add() {} } };
        list.onclick({ target: { closest: () => card } });
        assert.equal(jumped.length, 1);
        assert.equal(jumped[0].idx, 1);

        // Surrogate-pair / math-bold / combining-mark content stays intact with search highlighting.
        input.value = "𝐀";
        viewer.update({
            blocks: [{ kind: "modified", section: "3. Emoji 😀", spans: [{ op: "ins", text: "😀 𝐀 e\u0301 https://example.com/" + "a".repeat(80) }] }],
            omittedBlocks: 0
        }, false);
        assert.match(list.innerHTML, /<mark class="diff-hit">𝐀<\/mark>/);
        assert.equal(/[\uD800-\uDBFF](?![\uDC00-\uDFFF])|(?<![\uD800-\uDBFF])[\uDC00-\uDFFF]/.test(list.innerHTML), false,
            "compact diff viewer output must not contain lone UTF-16 surrogates");
        assert.equal(list.scrollTop, 0, "update() resets scrollTop when preserveScroll is false");
    }

    // 11. Jumpable table/image/chart blocks, repeated logo cards, page tags, live enrichment, and fallback.
    {
        const ctx = loadContext(["strings.js", "core.js"]);
        ctx.wg.setLanguage("zh-CN");
        const selected = [];
        const scrolled = [];
        const makeRange = (start, text, pageNum) => ({
            Start: start,
            End: start + String(text || "").length,
            Text: text || "",
            Duplicate: null,
            Paragraphs: { Count: 1, Item: () => ({ Range: null }) },
            Fields: { Count: 0 },
            Find: { ClearFormatting() {}, Execute: () => false },
            SetRange(s, e) { this.Start = s; this.End = e; },
            Select() { selected.push({ kind: "range", start: this.Start, text: this.Text }); },
            Information: code => (code === 3 ? pageNum : 0)
        });
        const tbl1Range = makeRange(10, "table-1", 1);
        const tbl2Range = makeRange(300, "table-2", 3);
        const inlineImg1Range = makeRange(20, "img-inline-1", 1);
        const floatImg2Anchor = makeRange(120, "img-float-2", 2);
        const inlineChartRange = makeRange(220, "chart-inline-1", 2);
        const floatChartAnchor = makeRange(380, "chart-float-2", 4);
        const paraAnchor = makeRange(500, "neighbor anchor text", 4);
        paraAnchor.Duplicate = paraAnchor;
        paraAnchor.Paragraphs.Item = () => ({ Range: paraAnchor });

        const doc = {
            FullName: "D:\\稿件\\report.docx",
            Path: "D:\\稿件",
            Activate() {},
            Content: {
                Start: 0,
                End: 600,
                Duplicate: {
                    Start: 0,
                    End: 600,
                    SetRange() {},
                    Find: { ClearFormatting() {}, Execute: () => false }
                }
            },
            Paragraphs: { Count: 1, Item: () => ({ Range: paraAnchor }) },
            Tables: {
                Count: 2,
                Item: i => ({ Range: i === 1 ? tbl1Range : tbl2Range })
            },
            InlineShapes: {
                Count: 2,
                Item: i => i === 1
                    ? { Type: 3, Range: inlineImg1Range }
                    : { Type: 12, HasChart: -1, Range: inlineChartRange }
            },
            Shapes: {
                Count: 2,
                Item: i => i === 1
                    ? { Type: 13, Anchor: floatImg2Anchor, Select() { selected.push({ kind: "shape", start: 120, name: "float-img" }); } }
                    : { Type: 3, HasChart: -1, Anchor: floatChartAnchor, Select() { selected.push({ kind: "shape", start: 380, name: "float-chart" }); } }
            }
        };
        ctx.win.Application.Documents = { Count: 1, Item: () => doc };
        ctx.win.Application.ActiveDocument = doc;
        ctx.win.Application.ActiveWindow = { ScrollIntoView: range => scrolled.push(range.Start) };

        // Enrich blocks fast-exits cleanly on no targets, then fills live page numbers.
        ctx.wg.enrichDiffBlockPages(doc, [{ kind: "modified", spans: [{ op: "eq", text: "plain" }] }]);
        const blocks = [
            { kind: "added", targetType: "image", targetIndex: 1, page: null, spans: [{ op: "ins", text: "图片 1 · image1.png" }] },
            { kind: "added", targetType: "image", targetIndex: 2, page: null, spans: [{ op: "ins", text: "图片 2 · image1.png" }] },
            { kind: "added", targetType: "table", targetIndex: 2, page: null, spans: [{ op: "ins", text: "表格 2（2×3）" }] },
            { kind: "note", targetType: "chart", targetIndex: 2, page: null, spans: [{ op: "eq", text: "图表 2 · 销售额" }] }
        ];
        ctx.wg.enrichDiffBlockPages(doc, blocks);
        assert.deepEqual(blocks.map(b => b.page), [1, 2, 3, 4], "enrichDiffBlockPages resolves live page numbers for all target types");

        // Jump to table, inline image, floating image (sorted after inline), floating chart (even with kind === "note").
        const rTbl = ctx.wg.jumpToDiffBlock(doc.FullName, blocks[2], 3);
        assert.equal(rTbl.ok, true);
        assert.equal(rTbl.message, "已定位到第 3 页（第 3 处）");
        assert.equal(selected[selected.length - 1].start, 300);

        const rImg1 = ctx.wg.jumpToDiffBlock(doc.FullName, blocks[0], 1);
        assert.equal(rImg1.ok, true);
        assert.equal(rImg1.message, "已定位到第 1 页（第 1 处）");
        assert.equal(selected[selected.length - 1].start, 20);

        const rImg2 = ctx.wg.jumpToDiffBlock(doc.FullName, blocks[1], 2);
        assert.equal(rImg2.ok, true);
        assert.equal(rImg2.message, "已定位到第 2 页（第 2 处）");
        assert.equal(selected[selected.length - 1].name, "float-img");

        const rChart2 = ctx.wg.jumpToDiffBlock(doc.FullName, blocks[3], 4);
        assert.equal(rChart2.ok, true);
        assert.equal(rChart2.message, "已定位到第 4 页（第 4 处）");
        assert.equal(selected[selected.length - 1].name, "float-chart");
        assert.deepEqual(scrolled, [300, 20, 120, 380]);

        // Out-of-range object falls back to anchor paragraph text jump.
        const rFallback = ctx.wg.jumpToDiffBlock(doc.FullName, {
            kind: "added", targetType: "table", targetIndex: 99, anchor: "neighbor anchor text", position: 0.8
        }, 5);
        assert.equal(rFallback.ok, true);
        assert.equal(rFallback.warning, true);
        assert.equal(rFallback.message, ctx.wg.T("summary.jumpedDeletedNeighbor"));

        // mountDiffViewer counts targetType note blocks, renders two repeated logo cards + page tags, and matches page search.
        const makeEl = () => {
            const classes = new Set();
            return {
                value: "", innerHTML: "", hidden: false, scrollTop: 0, scrollHeight: 400, clientHeight: 150,
                classList: {
                    add: c => classes.add(c),
                    remove: c => classes.delete(c),
                    toggle: (c, f) => { if (f === undefined ? !classes.has(c) : f) classes.add(c); else classes.delete(c); },
                    contains: c => classes.has(c)
                },
                querySelectorAll: () => []
            };
        };
        const input = makeEl(), clearBtn = makeEl(), select = makeEl(), list = makeEl();
        select.value = "all";
        const host = {
            innerHTML: "",
            querySelector: sel => ({
                ".diff-search-input": input,
                ".diff-search-clear": clearBtn,
                ".diff-kind-select": select,
                ".diff-blocks-scroll": list
            })[sel] || null
        };
        let lastStatus = "";
        const viewer = ctx.wg.mountDiffViewer(host, {
            compact: true,
            blocks,
            onJump: (block, idx) => ({ ok: true, message: "jump-" + idx }),
            onStatus: text => { lastStatus = text; }
        });
        assert.match(lastStatus, /共 4 处变更/, "targetType note block counts as jumpable change");
        assert.equal((list.innerHTML.match(/image1\.png/g) || []).length, 2, "duplicate logo cards must not be deduped");
        assert.match(list.innerHTML, /class="diff-page-tag">第 1 页<\/span>/);
        assert.match(list.innerHTML, /class="diff-page-tag">第 2 页<\/span>/);
        assert.match(list.innerHTML, /class="diff-page-tag">第 4 页<\/span>/);
        input.value = "第 2 页";
        viewer.update({ blocks, omittedBlocks: 0 }, false);
        assert.match(list.innerHTML, /图片 2 · image1\.png/);
        assert.doesNotMatch(list.innerHTML, /图片 1 · image1\.png/);
        assert.match(list.innerHTML, /<mark class="diff-hit">第 2 页<\/mark>/);
    }

    // 12. Floating Text Box caption jump, grouped shapes + textbox InlineShapes, table Select(),
    //     table cell \r\x07 clamping, footnote fallback, and same-doc refresh expand retention.
    {
        const ctx = loadContext(["strings.js", "core.js"]);
        ctx.wg.setLanguage("zh-CN");

        // Table cell \r\u0007 clamping never lands past visible cell text or splits \r\u0007.
        assert.equal(ctx.wg.clampParagraphSelectionEnd(10, 15, "abc\r\u0007", 15), 13);
        assert.equal(ctx.wg.clampParagraphSelectionEnd(10, 15, "abc\r\u0007", 14), 13);
        assert.equal(ctx.wg.clampParagraphSelectionEnd(10, 15, "abc\r\u0007", 12), 12);
        assert.equal(ctx.wg.clampParagraphSelectionEnd(20, 22, "\r\u0007", 22), 20);
        assert.equal(ctx.wg.clampParagraphSelectionEnd(0, 6, "hello\r", 6), 5);

        const actions = [];
        const makeRange = (start, text, pageNum, opts) => {
            const o = opts || {};
            const r = {
                Start: start,
                End: start + String(text || "").length,
                Text: text || "",
                Fields: { Count: 0 },
                Find: { ClearFormatting() {}, Execute: () => false },
                SetRange(s, e) { this.Start = s; this.End = e; },
                Select() {
                    if (o.throwSelect) throw new Error("enter edit mode first");
                    actions.push({ kind: "range", start: this.Start, end: this.End, label: o.label || this.Text });
                },
                Information: code => (code === 3 ? pageNum : 0)
            };
            r.Duplicate = r;
            return r;
        };

        const tblRange = makeRange(50, "cell1\r\u0007", 1, { label: "tblRange" });
        const grpAnchor = makeRange(100, "", 2, { label: "grpAnchor" });
        const grpChildImg = {
            Type: 13,
            Select() { actions.push({ kind: "shape", label: "groupedImg" }); }
        };
        const captionPara = makeRange(0, "图 1 架构图", 2, { label: "captionPara", throwSelect: true });
        const txAnchor = makeRange(140, "", 2, { label: "txAnchor" });
        const txInlineImg = {
            Type: 3,
            Range: makeRange(0, "", 2, { label: "txInlineImg" }),
            Select() { actions.push({ kind: "shape", label: "txInlineImg" }); }
        };
        const captionShape = {
            Type: 17,
            Anchor: txAnchor,
            TextFrame: {
                HasText: -1,
                TextRange: {
                    Paragraphs: { Count: 1, Item: () => ({ Range: captionPara }) },
                    InlineShapes: { Count: 1, Item: () => txInlineImg }
                }
            },
            Select() { actions.push({ kind: "shape", label: "captionShape" }); }
        };
        const groupShape = {
            Type: 6,
            Anchor: grpAnchor,
            GroupItems: { Count: 1, Item: () => grpChildImg },
            Select() { actions.push({ kind: "shape", label: "groupShape" }); }
        };
        const fnRange = makeRange(200, "脚注说明文字", 3, { label: "fnRange" });
        const fnRef = makeRange(180, "1", 3, { label: "fnRef" });
        const doc = {
            FullName: "D:\\稿件\\caption.docx",
            Path: "D:\\稿件",
            Activate() {},
            Content: {
                Start: 0,
                End: 300,
                Duplicate: { Start: 0, End: 300, SetRange() {}, Find: { ClearFormatting() {}, Execute: () => false } }
            },
            Paragraphs: { Count: 0, Item: () => null },
            Tables: {
                Count: 1,
                Item: () => ({
                    Range: tblRange,
                    Select() { actions.push({ kind: "table", label: "table1" }); }
                })
            },
            InlineShapes: { Count: 0, Item: () => null },
            Shapes: {
                Count: 2,
                Item: i => (i === 1 ? groupShape : captionShape)
            },
            Footnotes: {
                Count: 1,
                Item: () => ({ Range: fnRange, Reference: fnRef })
            }
        };
        ctx.win.Application.Documents = { Count: 1, Item: () => doc };
        ctx.win.Application.ActiveDocument = doc;
        ctx.win.Application.ActiveWindow = { ScrollIntoView: r => actions.push({ kind: "scroll", start: r.Start }) };

        // Grouped shape image + TextFrame InlineShape are both discovered in outer-anchor Start order.
        const imgs = ctx.wg.collectDiffObjects(doc, "image");
        assert.equal(imgs.length, 2, "collectDiffObjects must find grouped picture and textbox inline picture");
        assert.equal(imgs[0].start, 100);
        assert.equal(imgs[1].start, 140);

        const rTbl = ctx.wg.jumpToDiffBlock(doc.FullName, { kind: "added", targetType: "table", targetIndex: 1 }, 1);
        assert.equal(rTbl.ok, true);
        assert.equal(actions[0].kind, "table", "table jump should prefer table.Select() over range.Select()");

        actions.length = 0;
        const rGrp = ctx.wg.jumpToDiffBlock(doc.FullName, { kind: "added", targetType: "image", targetIndex: 1 }, 2);
        assert.equal(rGrp.ok, true);
        assert.equal(rGrp.message, "已定位到第 2 页（第 2 处）");
        assert.equal(actions[0].label, "groupedImg");

        actions.length = 0;
        const rCap = ctx.wg.jumpToDiffBlock(doc.FullName, {
            kind: "added", spans: [{ op: "ins", text: "图 1 架构图" }], position: 0.5
        }, 3);
        assert.equal(rCap.ok, true);
        assert.equal(rCap.message, "已定位到第 2 页（第 3 处）");
        assert.equal(actions[0].label, "captionShape", "caption text jump selects outer shape when TextRange.Select throws");

        actions.length = 0;
        const rFn = ctx.wg.jumpToDiffBlock(doc.FullName, {
            kind: "modified", section: "脚注 #1", spans: [{ op: "ins", text: "脚注说明文字" }]
        }, 4);
        assert.equal(rFn.ok, true);
        assert.equal(rFn.message, "已定位到第 3 页（第 4 处）");
        assert.equal(actions[0].label, "fnRange");

        // w:id can differ from collection order. Neither a similar note nor the body is a substitute.
        const wrong = makeRange(202, "脚注说明文字补充", 4, { label: "wrongNote" });
        doc.Footnotes = doc.Endnotes = { Count: 2, Item: i => ({ Range: i === 1 ? wrong : fnRange }) };
        doc.Paragraphs = { Count: 1, Item: () => ({ Range: makeRange(0, "脚注说明文字", 1, { label: "body" }) }) };
        fnRange.Text = "\u0002\t脚注说明文字\r";
        for (const section of ["脚注 #1", "Endnote #1"]) {
            actions.length = 0;
            const block = { kind: "modified", section, spans: [{ op: "del", text: "旧" }, { op: "ins", text: "脚注说明文字" }] };
            assert.equal(ctx.wg.jumpToDiffBlock(doc.FullName, block, 4).ok, true);
            assert.equal(actions[0].label, "fnRange");
            actions.length = 0;
            block.spans[1].text = "脚注说明";
            assert.equal(ctx.wg.jumpToDiffBlock(doc.FullName, block, 4).ok, false);
            assert.equal(actions.length, 0);
        }

        const noteLimit = "字".repeat(1200);
        const unicodeNote = "字".repeat(1198) + "😀…";
        for (const [target, first, second, unique] of [
            ["重复", "重复", "\u0002\t重复\r", false],
            [noteLimit, noteLimit + "甲", noteLimit, true],
            [unicodeNote, unicodeNote + "甲", unicodeNote, true],
            [unicodeNote + "…", unicodeNote, unicodeNote + "乙", true],
            [noteLimit + "…", noteLimit + "甲", noteLimit + "乙", false]
        ]) {
            actions.length = 0;
            wrong.Text = first;
            fnRange.Text = second;
            const block = { kind: "modified", section: "脚注 #2", spans: [{ op: "ins", text: target }] };
            assert.equal(ctx.wg.jumpToDiffBlock(doc.FullName, block, 4).ok, unique);
            if (unique) assert.equal(actions[0].label, "fnRange");
            else assert.equal(actions.length, 0);
        }
        actions.length = 0;
        doc.Footnotes = { Count: 301, Item: i => ({ Range: i === 1 || i === 301 ? fnRange : wrong }) };
        const duplicate = { kind: "added", section: "脚注", spans: [{ op: "ins", text: "重复" }] };
        fnRange.Text = "重复";
        assert.equal(ctx.wg.jumpToDiffBlock(doc.FullName, duplicate, 4).ok, false);
        assert.equal(actions.length, 0, "an identical note beyond the page enrichment cap is still ambiguous");

        // Verify pane.js keeps expansion state stable across same-document refreshes (no reset on head change).
        const paneSrc = fs.readFileSync(path.join(__dirname, "..", "js", "pane.js"), "utf8");
        assert.equal(/lastChangesHead\s*!==\s*nextHead/.test(paneSrc), false,
            "pane.js must not reset changesUserExpanded when head changes on the same document");
        assert.match(paneSrc, /changesExpansionInitialized\s*=\s*false/);
        assert.match(paneSrc, /reviewExpansionInitialized\s*=\s*false/);
        const visMatch = /function updateChangesVisibility\(view\)\s*\{[\s\S]*?\n    \}/.exec(paneSrc);
        assert.ok(visMatch, "updateChangesVisibility must exist in pane.js");
        assert.equal(/setChangesExpanded\(false\)/.test(visMatch[0]), false,
            "updateChangesVisibility must preserve logical changesExpanded across transient failures");
        assert.match(paneSrc, /function isEventOnControl\(event,\s*id\)/,
            "pane.js must hit-test changesRefresh bounds so rapid/disabled clicks never toggle changesToggleBar");
        assert.match(paneSrc, /if \(diffLoading && diffManualLoading\) return;/,
            "pane.js must debounce double-clicks on changesRefresh while manual refresh is in flight");
        // A poll during a slow diff must not invalidate the request by starting another generation.
        const view = { key: "doc" }, timers = [];
        let requests = 0;
        const poll = {
            document: {}, WG: { pollingPaused: () => false, probeLiveDiff: () => ({ available: true, signature: "new" }) },
            loading: false, resolving: false, diffLoading: true, changesExpanded: true, status: {},
            changesHeavy: false, changesManualOnly: false, loadedDiffSignature: "old",
            pendingDiffSignature: "", pendingDiffTimer: null, LIVE_DIFF_DEBOUNCE_MS: 2500,
            isChangesEligible: () => true, currentDocument: () => view, clearPendingDiffTimer() {},
            setTimeout: fn => timers.push(fn), refreshLiveDiff: () => { requests++; }
        };
        vm.runInNewContext(paneSrc.match(/function scheduleDebouncedLiveDiff\(view\)\s*\{[\s\S]*?\n    \}/)[0], poll);
        poll.scheduleDebouncedLiveDiff(view);
        assert.equal(timers.length, 0);
        poll.diffLoading = false;
        poll.scheduleDebouncedLiveDiff(view);
        poll.diffLoading = true; // A manual refresh started before the timer fired.
        timers.shift()();
        assert.equal(requests, 0);
        poll.diffLoading = false;
        poll.scheduleDebouncedLiveDiff(view);
        timers.shift()();
        assert.equal(requests, 1, "polling must resume after a slow request completes");

        // A host without AbortController must release both loading flags even if fetch never settles.
        const manual = { force: true, allowHeavy: true }, removed = [], replies = [], shown = [];
        Object.assign(view, { doc: { Saved: false }, path: "test.docx", saved: false });
        Object.assign(poll, {
            currentKey: view.key, cachedSessionsDir: "", changesSummary: null, diffGeneration: 0,
            $: () => ({}), updateChangesVisibility: () => true, setChangesStatus() {}, renderChangesHeader() {},
            mountOrUpdateChangesViewer: data => shown.push(data.id), updateChangesExpansion() {},
            setTimeout: fn => { timers.push(fn); return fn; },
            clearTimeout: fn => { if (timers.includes(fn)) timers.splice(timers.indexOf(fn), 1); }
        });
        Object.assign(poll.WG, {
            T: key => key, errorText: e => e.message, newOperationId: () => "id", writeComparisonSnapshot() {},
            removeComparisonSnapshot: path => removed.push(path),
            call: (endpoint, body, options) => {
                assert.ok(options.timeout > 0);
                return new Promise(resolve => replies.push(resolve));
            }
        });
        vm.runInNewContext(paneSrc.slice(paneSrc.indexOf("async function callLiveDiff("),
            paneSrc.indexOf("function scheduleDebouncedLiveDiff(")), poll);
        for (const sessions of ["", "/tmp"]) {
            poll.cachedSessionsDir = sessions;
            const pending = poll.refreshLiveDiff(manual);
            assert.equal(poll.diffManualLoading, true);
            timers.shift()();
            await pending;
            assert.equal(poll.diffError, "service.timeout");
            assert.equal(poll.diffLoading || poll.diffManualLoading, false);
        }
        assert.deepEqual(removed, ["/tmp/diff-id.xml"]);
        const retry = poll.refreshLiveDiff(manual);
        replies.pop()({ id: "retried" });
        await retry;
        replies.forEach(resolve => resolve({ sessions: "/stale", id: "late" }));
        await new Promise(resolve => setImmediate(resolve));
        assert.deepEqual(shown, ["retried"]);
        assert.equal(poll.cachedSessionsDir, "/tmp");
        assert.equal(timers.length, 0);

        // A failed sessions lookup can still show the on-disk diff for this document.
        const lookupCalls = [];
        poll.cachedSessionsDir = "";
        poll.WG.call = async (endpoint, body) => {
            lookupCalls.push(endpoint);
            if (endpoint === "info") throw new Error("no sessions directory");
            assert.equal(body.currentSnapshot, null);
            return { id: "disk" };
        };
        await poll.refreshLiveDiff(manual);
        assert.deepEqual(lookupCalls, ["info", "version/diff-summary"]);
        assert.equal(poll.changesSnapshotFailed, true);
        assert.equal(poll.diffError, "");
        assert.deepEqual(shown, ["retried", "disk"]);

        poll.changesSnapshotFailed = false;
        const staleLookup = poll.refreshLiveDiff(manual);
        ++poll.diffGeneration;
        await staleLookup;
        assert.deepEqual(lookupCalls, ["info", "version/diff-summary", "info"]);
        assert.equal(poll.changesSnapshotFailed, false);
        assert.equal(timers.length, 0);
        const paneHtml = fs.readFileSync(path.join(__dirname, "..", "ui", "pane.html"), "utf8");
        assert.match(paneHtml, /id="changesRefresh"[^>]*data-text="common\.refresh"/,
            "pane.html changesRefresh button must render common.refresh text");
        assert.equal(/>↻<\/button>/.test(paneHtml), false,
            "pane.html changesRefresh button must not hardcode ↻ icon");
    }

    console.log("PASS: WPS dialog close fallback, lost dialog release, paused polling, comparison files and busy lock release.");
}

run().catch(error => {
    console.error(error);
    process.exit(1);
});
