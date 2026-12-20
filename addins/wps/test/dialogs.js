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
    for (const file of files) {
        vm.runInNewContext(fs.readFileSync(path.join(__dirname, "..", "js", file), "utf8"), context);
    }
    return {
        win,
        store,
        wg: win.WordGit,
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

    console.log("PASS: WPS dialog close fallback, ShowDialog error cleanup, and busy lock release.");
}

run().catch(error => {
    console.error(error);
    process.exit(1);
});
