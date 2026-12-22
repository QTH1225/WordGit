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

    console.log("PASS: WPS dialog close fallback, lost dialog release, paused polling, comparison files and busy lock release.");
}

run().catch(error => {
    console.error(error);
    process.exit(1);
});
