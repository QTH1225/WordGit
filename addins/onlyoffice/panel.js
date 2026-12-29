"use strict";
(function () {
    const ui = id => document.getElementById(id);
    const strings = window.WordGitStrings;
    let text, current;
    function source() {
        const api = window.AscDesktopEditor;
        if (!api || !api.LocalFileGetSourcePath) return "";
        const path = api.LocalFileGetSourcePath() || "";
        return path.startsWith("file:///") ? decodeURIComponent(new URL(path).pathname) : path;
    }
    function reset() {
        current = null;
        ui("checked").checked = false;
        ui("document").hidden = true;
    }
    async function request(commit) {
        const code = /^(\d{1,5}):([\w-]{32})$/.exec(ui("pair").value.trim());
        const title = ui("title").value.trim();
        if (commit && !title) { ui("status").textContent = text.empty; return; }
        ui("pair").disabled = ui("refresh").disabled = ui("commit").disabled = true;
        ui("checked").disabled = true;
        try {
            if (!code || +code[1] > 65535) throw Error();
            const path = source();
            if (commit && (!current || !ui("checked").checked || (path && current.path !== path))) {
                reset();
                ui("status").textContent = text.mismatch;
                return;
            }
            const result = await fetch("http://127.0.0.1:" + code[1] + (commit ? "/commit" : "/status"), {
                method: "POST", credentials: "omit", redirect: "error",
                headers: {"Content-Type": "application/json", "X-WordGit-Pair": code[2]},
                body: JSON.stringify(commit ? {path: current.path, title, head: current.head, branch: current.branch} : {})
            });
            const data = await result.json();
            if (!result.ok || (source() && data.path !== source())) {
                reset();
                ui("status").textContent = data.error || (result.ok || result.status === 409 ? text.mismatch : text.offline);
                return;
            }
            if (commit && data.refreshFailed) {
                reset();
                ui("title").value = "";
                ui("status").textContent = data.message + " " + text.refreshFailed;
                return;
            }
            current = data;
            ui("checked").checked = false;
            ui("document").hidden = false;
            ui("path").textContent = data.path;
            ui("branch").textContent = data.branch;
            ui("status").textContent = data.message || "";
            if (commit) ui("title").value = "";
            ui("history").textContent = "";
            data.labels.forEach(label => {
                const item = document.createElement("li");
                item.textContent = label;
                ui("history").appendChild(item);
            });
        } catch (_) {
            reset();
            ui("status").textContent = text.offline;
        } finally {
            ui("pair").disabled = ui("refresh").disabled = ui("checked").disabled = false;
            ui("commit").disabled = !ui("checked").checked;
        }
    }
    window.Asc.plugin.init = function () {
        text = /^zh/i.test(this.info.lang || navigator.language) ? strings["zh-CN"] : strings.en;
        ["confirm", "hint", "pairLabel", "refresh", "titleLabel", "commit"].forEach(id => { ui(id).textContent = text[id]; });
        ui("checked").onchange = () => { ui("commit").disabled = !ui("checked").checked; };
        ui("pair").oninput = reset;
        ui("refresh").onclick = () => request(false);
        ui("commit").onclick = () => request(true);
    };
    window.Asc.plugin.button = function () { this.executeCommand("close", ""); };
})();
