(function (global) {
    "use strict";
    var WG = global.WordGit;
    var api = "https://api.github.com/repos/QTH1225/WordGit/releases?per_page=25";
    var releasesUrl = "https://github.com/QTH1225/WordGit/releases";
    var dialogOpen = false;
    var started = false;
    var checkedManually = false;

    function version(text) {
        var match = typeof text === "string" &&
            /^v?(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})\.(0|[1-9][0-9]{0,8})(?:\.(0|[1-9][0-9]{0,8})|-beta\.([1-9][0-9]{0,8}))?$/.exec(text);
        if (!match || match[0] !== text) return null;
        return { text: text.replace(/^v/, ""), number: [Number(match[1]), Number(match[2]), Number(match[3]), Number(match[4] || 0)],
            beta: Number(match[5] || 0) };
    }

    function compare(left, right) {
        for (var i = 0; i < left.number.length; i++) {
            if (left.number[i] !== right.number[i]) return left.number[i] - right.number[i];
        }
        if (left.beta === right.beta) return 0;
        if (left.beta === 0) return 1;
        if (right.beta === 0) return -1;
        return left.beta - right.beta;
    }

    function assetName(value, platform) {
        if (/^Win/.test(platform)) return "WordGit-" + value + "-windows.zip";
        if (/^Linux (x86_64|amd64)$/.test(platform)) return "WordGit-" + value + "-linux-x86_64.tar.gz";
        if (/^Mac/i.test(platform)) return "WordGit-" + value + "-macos-universal.tar.gz";
        return null;
    }

    function selectRelease(releases, current, beta, platform) {
        var installed = version(current);
        if (!installed) return { message: WG.T("update.badVersion") };
        if (!Array.isArray(releases) || releases.some(function (entry) {
            return !entry || typeof entry.draft !== "boolean" || typeof entry.prerelease !== "boolean";
        })) return { message: WG.T("update.badData") };

        var latest, selected;
        releases.forEach(function (entry) {
            var candidate = version(entry.tag_name);
            if (!candidate || entry.draft || (candidate.beta && !beta) || (entry.prerelease && !candidate.beta)) return;
            if (!latest || compare(candidate, latest) > 0) {
                latest = candidate;
                selected = entry;
            }
        });
        if (!latest) return { message: WG.T("update.noRelease") };
        var order = compare(latest, installed);
        if (order < 0) return { message: WG.T("update.localNewer", latest.text) };
        if (!order) return { message: WG.T("update.current", latest.text) };
        var name = assetName(latest.text, platform);
        var available = name && Array.isArray(selected.assets) && selected.assets.some(function (asset) {
            return asset && asset.name === name && asset.state === "uploaded";
        });
        var notes = typeof selected.body === "string" ? selected.body.trim() : "";
        return {
            version: latest.text,
            notes: notes.length > 24000 ? notes.slice(0, 24000) + "\n…" : notes || WG.T("update.noNotes"),
            url: available ? releasesUrl + "/download/" + selected.tag_name + "/" + name : releasesUrl + "/tag/" + selected.tag_name,
            direct: !!available
        };
    }

    function preferencesFile() {
        var config = JSON.parse(WG.readText(WG.addinFolder() + "/wordgit-config.json") || "{}");
        if (typeof config.home !== "string" || !config.home) return null;
        return config.home.replace(/[\\/]+$/, "") + "/wps-updates.json";
    }

    // The ignored version stays in a local file; the Beta channel is a kernel setting shared with
    // Word (settings/get `updates.beta`). `legacyBeta` is the flag older versions kept here.
    function preferences() {
        try {
            var path = preferencesFile();
            var value = path && JSON.parse(WG.readText(path) || "{}") || {};
            return { ignoredVersion: typeof value.ignoredVersion === "string" ? value.ignoredVersion : "",
                legacyBeta: typeof value.beta === "boolean" ? value.beta : null };
        } catch (error) {
            return { ignoredVersion: "", legacyBeta: null };
        }
    }

    function save(value) {
        var path = preferencesFile();
        if (!path) throw new Error(WG.T("update.ignoreFailed"));
        global.wps.FileSystem.WriteFile(path, JSON.stringify({ ignoredVersion: value.ignoredVersion }));
        var saved = preferences();
        if (saved.ignoredVersion !== value.ignoredVersion || saved.legacyBeta !== null)
            throw new Error(WG.T("update.ignoreFailed"));
    }

    WG.updatePreferences = preferences;

    // Reads update preferences (beta channel + automatic startup check) from the kernel.
    WG.updateSettings = async function () {
        try {
            var settings = await WG.call("settings/get", {});
            var u = settings && settings.updates || {};
            return { beta: !!u.beta, autoCheck: u.autoCheck !== false };
        } catch (error) {
            return { beta: false, autoCheck: true };
        }
    };

    // Whether Beta releases are offered (false when the kernel cannot be asked).
    WG.updateBeta = async function () {
        return (await WG.updateSettings()).beta;
    };

    WG.setUpdateBeta = async function (enabled) {
        var settings = await WG.call("settings/set", { updates: { beta: !!enabled } });
        return !!(settings && settings.updates && settings.updates.beta);
    };

    // Called by WG.loadSettings with settings/get: moves a Beta choice older versions kept in
    // wps-updates.json to the kernel once (when the kernel has none) and removes it locally.
    WG.migrateUpdateBeta = async function (settings) {
        var local = preferences();
        if (local.legacyBeta === null) return settings;
        if (local.legacyBeta && !(settings.updates && settings.updates.beta)) {
            settings = await WG.call("settings/set", { updates: { beta: true } });
        }
        try { save(local); } catch (error) { /* retried on the next start */ }
        return settings;
    };

    WG.checkUpdates = async function (beta) {
        var controller = new AbortController();
        var timer = setTimeout(function () { controller.abort(); }, 12000);
        try {
            var response = await global.fetch(api, { credentials: "omit", redirect: "error", signal: controller.signal });
            if (response.status === 403 || response.status === 429)
                return { message: WG.T("update.rateLimited") };
            if (response.status === 404) return { message: WG.T("update.noRelease") };
            if (!response.ok) return { message: WG.T("update.httpFailed", response.status) };
            var data = await response.text();
            if (data.length > 1024 * 1024) return { message: WG.T("update.badData") };
            return selectRelease(JSON.parse(data), global.WORDGIT_VERSION, beta, global.navigator.platform);
        } catch (error) {
            return { message: controller.signal.aborted ? WG.T("update.timeout") : WG.T("update.readFailed") };
        } finally {
            clearTimeout(timer);
        }
    };

    WG.ignoreUpdate = function (release) {
        var candidate = version(release);
        if (!candidate) throw new Error(WG.T("update.badIgnore"));
        var settings = preferences();
        var ignored = version(settings.ignoredVersion);
        if (!ignored || compare(candidate, ignored) > 0) {
            settings.ignoredVersion = candidate.text;
            save(settings);
        }
    };

    WG.showUpdates = async function (result) {
        if (!result) { started = true; checkedManually = true; }
        if (dialogOpen) return;
        dialogOpen = true;
        try {
            await WG.dialog("update", WG.T(result ? "update.foundTitle" : "update.checkTitle"), 540, 410, { result: result }, false);
        } finally {
            dialogOpen = false;
        }
    };

    WG.scheduleUpdateCheck = function () {
        if (started) return;
        started = true;
        setTimeout(async function () {
            if (checkedManually) return;
            var u = await WG.updateSettings();
            if (!u.autoCheck) return;
            var beta = u.beta;
            var result = await WG.checkUpdates(beta);
            var current = preferences();
            var candidate = version(result.version), ignored = version(current.ignoredVersion);
            if (!checkedManually && candidate && (!ignored || compare(candidate, ignored) > 0) &&
                (beta || !candidate.beta)) {
                try { await WG.showUpdates(result); } catch (error) { /* host is busy or closing */ }
            }
        }, 5000);
    };

    WG.isUpdateLink = function (url) {
        if (typeof url !== "string" || url.indexOf(releasesUrl + "/") !== 0) return false;
        var parts = url.slice(releasesUrl.length + 1).split("/");
        var parsed = version(parts[1]);
        if (!parsed) return false;
        return (parts[0] === "tag" && parts.length === 2) ||
            (parts[0] === "download" && parts.length === 3 && parts[2] === assetName(parsed.text, global.navigator.platform));
    };
})(window);
