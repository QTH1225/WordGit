// The WPS pane follows the Word pane's review and version controls.
window.onerror = function (message, source, line) {
    try { window.WordGit.app().PluginStorage.setItem("wordgit.pane.error", message + " @" + line); } catch (error) { /* host is closing */ }
};

(function () {
    "use strict";
    var WG = window.WordGit, app = WG.app();
    var $ = function (id) { return document.getElementById(id); };
    var currentKey = null, status = null, items = [], selectedItem = null, graphView = null, visibleHistory = [];
    var allHistory = [], allGraph = [], graphEmptyFallback = "";
    var documentViews = new Map();
    var loading = false, reloadQueued = false, graphGeneration = 0, graphLoading = false;
    var resolving = false, reviewReady = false, reviewDeferred = false, totalComments = 0, remaining = 0, reviewSignature = "", reviewTicks = 0;
    var reviewFailures = 0, pollingWasPaused = false;
    var AUTO_EXPAND_REVISION_LIMIT = 30, FAST_RESOLVE_THRESHOLD = 20;
    var LIVE_DIFF_DEBOUNCE_MS = 2500, CHANGES_HEIGHT_KEY = "wordgit.changesHeight";
    var MIN_CHANGES_HEIGHT = 112, DEFAULT_CHANGES_HEIGHT = 210, MAX_CHANGES_HEIGHT = 420;
    var reviewUserExpanded = null, reviewExpanded = false, reviewExpansionInitialized = false, lastPendingMerge = false;
    var historyOrder = "commits-first", historySplit = 42, suppressReviewToggle = false;
    var observedSave = null, lastChange = "", graphError = "", graphErrorCode = "";
    var changesSummary = null, changesViewer = null, changesExpanded = false, changesUserExpanded = null, changesExpansionInitialized = false;
    var changesHeight = readStoredChangesHeight(), changesHeavy = false, changesManualOnly = false, changesSnapshotFailed = false, diffError = "";
    var diffLoading = false, diffManualLoading = false, diffGeneration = 0;
    var loadedDiffSignature = "", pendingDiffSignature = "", pendingDiffTimer = null;
    var cachedSessionsDir = "";

    function readStoredChangesHeight() {
        try {
            var raw = app.PluginStorage.getItem(CHANGES_HEIGHT_KEY);
            var n = parseInt(raw, 10);
            if (isFinite(n)) return Math.max(MIN_CHANGES_HEIGHT, Math.min(MAX_CHANGES_HEIGHT, n));
        } catch (e) { /* ignore */ }
        return DEFAULT_CHANGES_HEIGHT;
    }

    function maxChangesHeight() {
        var topEl = document.querySelector(".pane-top");
        var topH = topEl ? topEl.offsetHeight : 180;
        var winH = window.innerHeight || 640;
        return Math.max(MIN_CHANGES_HEIGHT, Math.min(MAX_CHANGES_HEIGHT, winH - topH - 180));
    }

    function applyChangesHeight(height, persist) {
        var maxH = maxChangesHeight();
        changesHeight = Math.max(MIN_CHANGES_HEIGHT, Math.min(maxH, Math.round(height || DEFAULT_CHANGES_HEIGHT)));
        $("changesSection").style.setProperty("--changes-height", changesHeight + "px");
        $("changesSplitter").setAttribute("aria-valuemax", String(maxH));
        $("changesSplitter").setAttribute("aria-valuenow", String(changesHeight));
        if (persist) {
            try { app.PluginStorage.setItem(CHANGES_HEIGHT_KEY, String(changesHeight)); } catch (e) { /* ignore */ }
        }
    }

    function clearPendingDiffTimer() {
        if (pendingDiffTimer) {
            clearTimeout(pendingDiffTimer);
            pendingDiffTimer = null;
        }
        pendingDiffSignature = "";
    }

    function isChangesEligible(view) {
        return !!(view && view.doc && view.path && !view.error && status && !status.session && !pendingMerge());
    }

    function setChangesStatus(text, isWarning) {
        var el = $("changesStatus");
        el.textContent = text || "";
        el.title = text || "";
        el.classList.toggle("error", !!isWarning);
        el.hidden = !text;
    }

    function renderChangesHeader() {
        var titleEl = $("changesTitle"), bar = $("changesToggleBar"), hint = $("changesExpandHint");
        var hintEl = $("changesHeavyHint"), section = $("changesSection");
        var clean = !!(changesSummary && changesSummary.hasHead && changesSummary.unchanged);
        var emphasize = false;
        var text = WG.T("pane.changesTitle");
        var tip = WG.T("pane.changesToggleTip");
        if (diffLoading && !changesSummary) {
            text = WG.T("pane.changesLoading");
        } else if (changesSummary) {
            var v = changesSummary.view || {};
            if (!changesSummary.hasHead) {
                var firstDetail = v.glance || v.subtitle || changesSummary.suggestedSubject || "";
                text = firstDetail ? WG.T("pane.changesTitleDetail", firstDetail) : WG.T("pane.changesTitle");
                tip = firstDetail ? (firstDetail + "\n" + WG.T("pane.changesToggleTip")) : WG.T("pane.changesToggleTip");
                emphasize = true;
            } else if (clean) {
                text = WG.T("pane.changesTitleDetail", WG.T("pane.changesClean"));
                tip = WG.T("pane.changesClean");
            } else {
                var modDetail = v.glance || v.subtitle || "";
                text = modDetail ? WG.T("pane.changesTitleDetail", modDetail) : WG.T("pane.changesTitle");
                tip = modDetail ? (modDetail + "\n" + WG.T("pane.changesToggleTip")) : WG.T("pane.changesToggleTip");
                emphasize = true;
            }
        }
        var manualOnly = changesManualOnly || changesSnapshotFailed;
        var hintText = changesHeavy ? WG.T("pane.changesHeavyHint") : (manualOnly ? WG.T("pane.changesManualHint") : "");
        if (diffError && !changesSummary) tip = diffError + "\n" + tip;
        if (hintText) tip += "\n" + hintText;
        else if (!changesExpanded) tip += "\n" + WG.T("pane.changesManualHint");
        titleEl.textContent = text;
        bar.title = tip;
        bar.classList.toggle("emphasized", emphasize || changesExpanded);
        hint.hidden = changesExpanded || clean;
        hintEl.textContent = hintText;
        hintEl.hidden = !hintText || section.hidden;
        section.classList.toggle("has-hint", !!hintText && !section.hidden);
    }

    function setChangesExpanded(expanded) {
        changesExpanded = !!expanded;
        var section = $("changesSection");
        var visible = !section.hidden;
        var showBody = visible && changesExpanded;
        section.classList.toggle("expanded", showBody);
        $("changesBody").hidden = !showBody;
        $("changesSplitter").hidden = !showBody;
        $("changesToggleBar").setAttribute("aria-expanded", String(showBody));
        $("changesChevron").textContent = showBody ? "▾" : "▸";
        if (showBody) applyChangesHeight(changesHeight, false);
        else clearPendingDiffTimer();
        renderChangesHeader();
    }

    function updateChangesExpansion() {
        var autoExpand = !!(changesSummary && changesSummary.hasHead && !changesSummary.unchanged);
        var shouldExpand;
        if (changesUserExpanded !== null) {
            shouldExpand = changesUserExpanded;
        } else if (!changesExpansionInitialized) {
            changesExpansionInitialized = true;
            shouldExpand = autoExpand;
        } else {
            shouldExpand = changesExpanded;
        }
        setChangesExpanded(shouldExpand);
    }

    function updateChangesVisibility(view) {
        var show = isChangesEligible(view);
        $("changesSection").hidden = !show;
        $("changesRefresh").disabled = !show;
        if (!show) {
            clearPendingDiffTimer();
            changesHeavy = false;
            changesManualOnly = false;
            $("changesHeavyHint").hidden = true;
            $("changesSection").classList.remove("has-hint");
            // Keep logical `changesExpanded` intact so a transient load failure on the same doc restores it.
            setChangesExpanded(changesExpanded);
            return false;
        }
        setChangesExpanded(changesExpanded);
        return true;
    }

    function mountOrUpdateChangesViewer(summary, docKey, docPath) {
        var host = $("changesViewerHost");
        if (!summary) {
            host.hidden = true;
            return;
        }
        host.hidden = false;
        var v = summary.view || {};
        var fallbackText = summary.unchanged
            ? WG.T("pane.changesClean")
            : String(v.text || summary.diffText || v.glance || v.subtitle || "");
        var options = {
            compact: true,
            heading: String(v.heading || ""),
            text: fallbackText,
            blocks: Array.isArray(summary.blocks) ? summary.blocks : [],
            omittedBlocks: summary.omittedBlocks || 0,
            onJump: !summary.unchanged ? function (block, index) {
                var active = currentDocument();
                if (!active.doc || active.key !== docKey || !active.path) return null;
                return WG.jumpToDiffBlock(docPath, block, index);
            } : null,
            onStatus: function (statusText, filtered, isWarning) {
                setChangesStatus(statusText, isWarning);
            }
        };
        if (changesViewer && host.querySelector(".diff-blocks-scroll")) {
            changesViewer.update(options, true);
        } else {
            changesViewer = WG.mountDiffViewer(host, options);
        }
    }

    async function callLiveDiff(endpoint, body, timeout) {
        // WG.call aborts fetch where supported. Older WPS hosts still need a deadline
        // so the pane can release its loading flags and ignore a late response.
        var timer;
        try {
            var deadline = new Promise(function (_, reject) {
                timer = setTimeout(function () {
                    var error = new Error(WG.T("service.timeout"));
                    error.code = "timeout";
                    reject(error);
                }, timeout);
            });
            return await Promise.race([WG.call(endpoint, body, { timeout: timeout }), deadline]);
        } finally {
            clearTimeout(timer);
        }
    }

    function captureLiveDiffSnapshot(doc) {
        if (!doc || doc.Saved) {
            changesSnapshotFailed = false;
            return null;
        }
        try {
            if (!cachedSessionsDir) {
                changesSnapshotFailed = true;
                return null;
            }
            var candidate = cachedSessionsDir + "/diff-" + WG.newOperationId() + ".xml";
            WG.writeComparisonSnapshot(doc, candidate);
            changesSnapshotFailed = false;
            return candidate;
        } catch (e) {
            if (candidate) WG.removeComparisonSnapshot(candidate);
            cachedSessionsDir = "";
            changesSnapshotFailed = true;
            return null;
        }
    }

    async function refreshLiveDiff(opts) {
        opts = opts || {};
        var view = currentDocument();
        if (!updateChangesVisibility(view)) return;
        var manual = !!(opts.force && opts.allowHeavy);
        if (manual) setChangesStatus("", false);
        var head = status && status.head || "";
        var probe = WG.probeLiveDiff ? WG.probeLiveDiff(view.doc, head, view.path) : { available: false, saved: view.saved, heavyForAutoXml: false, signature: "" };
        changesHeavy = !!(probe && probe.available && probe.heavyForAutoXml);
        changesManualOnly = !probe || !probe.available;
        if (view.saved) changesSnapshotFailed = false;
        if (changesHeavy && !probe.saved && !opts.allowHeavy) {
            clearPendingDiffTimer();
            renderChangesHeader();
            return;
        }
        if (!opts.force && probe.available && probe.signature === loadedDiffSignature && changesSummary) {
            renderChangesHeader();
            return;
        }

        clearPendingDiffTimer();
        var gen = ++diffGeneration;
        var docKey = view.key;
        var docPath = view.path;
        diffLoading = true;
        diffManualLoading = manual;
        diffError = "";
        $("changesRefresh").disabled = false;
        if (!changesSummary) setChangesStatus("", false);
        renderChangesHeader();

        var snapshot = null;
        try {
            if (!view.saved) {
                if (!cachedSessionsDir) {
                    var info = null;
                    try { info = await callLiveDiff("info", {}, 10000); }
                    catch (error) {
                        if (error && error.code === "timeout") throw error;
                        // Only the snapshot needs a sessions directory. Keep the saved-file fallback.
                    }
                    if (gen !== diffGeneration || currentDocument().key !== docKey || currentKey !== docKey) return;
                    if (info && info.sessions) cachedSessionsDir = String(info.sessions).replace(/[\\/]+$/, "");
                }
                snapshot = captureLiveDiffSnapshot(view.doc);
            }
            var data = await callLiveDiff("version/diff-summary", {
                document: docPath,
                currentSnapshot: snapshot
            }, 60000);
            var activeDoc = currentDocument();
            if (gen !== diffGeneration || activeDoc.key !== docKey || currentKey !== docKey) return;
            if (WG.enrichDiffBlockPages && activeDoc.doc && Array.isArray(data.blocks)) {
                WG.enrichDiffBlockPages(activeDoc.doc, data.blocks);
            }
            changesSummary = data;
            loadedDiffSignature = probe.available ? probe.signature : "";
            diffError = "";
            mountOrUpdateChangesViewer(data, docKey, docPath);
            updateChangesExpansion();
        } catch (error) {
            if (gen !== diffGeneration || currentDocument().key !== docKey || currentKey !== docKey) return;
            diffError = WG.errorText(error);
            setChangesStatus(diffError, true);
            renderChangesHeader();
        } finally {
            if (snapshot) WG.removeComparisonSnapshot(snapshot);
            if (gen === diffGeneration) {
                diffLoading = false;
                diffManualLoading = false;
                $("changesRefresh").disabled = !isChangesEligible(currentDocument());
                renderChangesHeader();
            }
        }
    }

    function scheduleDebouncedLiveDiff(view) {
        // Leave the current generation intact until the kernel replies. The next poll
        // will pick up any edits made while that request was in flight.
        if (diffLoading || document.hidden || WG.pollingPaused("wordgit.pane") || loading || resolving || !isChangesEligible(view)) {
            clearPendingDiffTimer();
            return;
        }
        var head = status && status.head || "";
        var probe = WG.probeLiveDiff ? WG.probeLiveDiff(view.doc, head, view.path) : { available: false };
        var nextHeavy = !!(probe && probe.available && probe.heavyForAutoXml);
        var nextManualOnly = !probe || !probe.available;
        if (probe && probe.available && probe.saved) changesSnapshotFailed = false;
        if (nextHeavy !== changesHeavy || nextManualOnly !== changesManualOnly) {
            changesHeavy = nextHeavy;
            changesManualOnly = nextManualOnly;
            renderChangesHeader();
        }
        if (!changesExpanded || nextHeavy || nextManualOnly) {
            clearPendingDiffTimer();
            return;
        }
        if (probe.signature === loadedDiffSignature) {
            clearPendingDiffTimer();
            return;
        }
        if (probe.signature === pendingDiffSignature && pendingDiffTimer) return;
        clearPendingDiffTimer();
        pendingDiffSignature = probe.signature;
        var docKey = view.key;
        pendingDiffTimer = setTimeout(function () {
            pendingDiffTimer = null;
            pendingDiffSignature = "";
            if (diffLoading || document.hidden || WG.pollingPaused("wordgit.pane") || loading || resolving || !changesExpanded) return;
            var active = currentDocument();
            if (active.key !== docKey || !isChangesEligible(active)) return;
            var nowProbe = WG.probeLiveDiff ? WG.probeLiveDiff(active.doc, status && status.head || "", active.path) : { available: false };
            var nowHeavy = !!(nowProbe && nowProbe.available && nowProbe.heavyForAutoXml);
            var nowManualOnly = !nowProbe || !nowProbe.available;
            if (nowHeavy !== changesHeavy || nowManualOnly !== changesManualOnly) {
                changesHeavy = nowHeavy;
                changesManualOnly = nowManualOnly;
                renderChangesHeader();
            }
            if (nowHeavy || nowManualOnly) return;
            if (nowProbe.signature === loadedDiffSignature) return;
            refreshLiveDiff({ force: false, allowHeavy: false });
        }, LIVE_DIFF_DEBOUNCE_MS);
    }

    function toggleChangesExpanded() {
        var view = currentDocument();
        if (!isChangesEligible(view)) return;
        changesExpansionInitialized = true;
        changesUserExpanded = !changesExpanded;
        setChangesExpanded(changesUserExpanded);
        if (changesExpanded && !diffLoading) {
            var probe = WG.probeLiveDiff ? WG.probeLiveDiff(view.doc, status && status.head || "", view.path) : { available: false };
            changesHeavy = !!(probe && probe.available && probe.heavyForAutoXml);
            changesManualOnly = !probe || !probe.available;
            if (changesHeavy && !probe.saved) {
                renderChangesHeader();
                if (!changesSummary) $("changesViewerHost").hidden = true;
            } else if (!changesSummary || (probe.available && probe.signature !== loadedDiffSignature)) {
                refreshLiveDiff({ force: true, allowHeavy: false });
            } else {
                renderChangesHeader();
            }
        }
    }

    function isEventOnControl(event, id) {
        if (!event) return false;
        if (event.target && event.target.closest && event.target.closest("#" + id)) return true;
        var el = $(id);
        if (!el || el.hidden || typeof el.getBoundingClientRect !== "function") return false;
        if (typeof event.clientX === "number" && typeof event.clientY === "number" &&
            (event.detail > 0 || event.clientX !== 0 || event.clientY !== 0)) {
            var rect = el.getBoundingClientRect();
            if (rect.width > 0 && rect.height > 0 &&
                event.clientX >= rect.left - 3 && event.clientX <= rect.right + 3 &&
                event.clientY >= rect.top - 4 && event.clientY <= rect.bottom + 4) {
                return true;
            }
        }
        return false;
    }

    $("changesToggleBar").onclick = function (event) {
        if (isEventOnControl(event, "changesRefresh")) return;
        toggleChangesExpanded();
    };
    $("changesToggleBar").onkeydown = function (event) {
        if (isEventOnControl(event, "changesRefresh")) return;
        if (event.key === "Enter" || event.key === " ") {
            event.preventDefault();
            toggleChangesExpanded();
        }
    };
    $("changesRefresh").onclick = function (event) {
        event.stopPropagation();
        if (diffLoading && diffManualLoading) return;
        refreshLiveDiff({ force: true, allowHeavy: true });
    };
    $("changesRefresh").ondblclick = function (event) {
        event.stopPropagation();
    };

    var changesSplitter = $("changesSplitter"), changesSplitterDragging = false;
    var changesDragStartY = 0, changesDragStartHeight = DEFAULT_CHANGES_HEIGHT;
    changesSplitter.onpointerdown = function (event) {
        if (event.button !== 0 || !changesExpanded) return;
        changesSplitterDragging = true;
        changesDragStartY = event.clientY;
        changesDragStartHeight = $("changesSection").offsetHeight || changesHeight;
        try { changesSplitter.setPointerCapture(event.pointerId); } catch (e) { /* ignore */ }
    };
    changesSplitter.onpointermove = function (event) {
        if (!changesSplitterDragging) return;
        applyChangesHeight(changesDragStartHeight + (event.clientY - changesDragStartY), false);
    };
    function finishChangesSplitterDrag() {
        if (!changesSplitterDragging) return;
        changesSplitterDragging = false;
        applyChangesHeight(changesHeight, true);
    }
    changesSplitter.onpointerup = finishChangesSplitterDrag;
    changesSplitter.onpointercancel = finishChangesSplitterDrag;
    changesSplitter.onkeydown = function (event) {
        if (event.key !== "ArrowUp" && event.key !== "ArrowDown") return;
        event.preventDefault();
        applyChangesHeight(changesHeight + (event.key === "ArrowDown" ? 12 : -12), true);
    };
    window.addEventListener("resize", function () {
        if (changesExpanded) applyChangesHeight(changesHeight, false);
    });

    function currentDocument() {
        try {
            var doc = WG.activeDocument();
            var path = "", error = "";
            try { path = WG.localPath(doc, false); } catch (e) { error = WG.errorText(e); }
            return { doc: doc, key: path || String(doc.Name), path: path, name: String(doc.Name),
                saved: !!doc.Saved, readOnly: !!doc.ReadOnly, error: error };
        } catch (e) {
            return { doc: null, key: "", saved: true, readOnly: true };
        }
    }

    // Status lines, tones and button labels come from the kernel (`status.workingView`, `status.view`);
    // tones map to the pane's CSS classes, the rest keep the default colour. `warning` shares the
    // `dirty` colour, as in Word's PaneTheme.
    var STATE_CLASSES = { clean: "state-clean", dirty: "state-dirty", warning: "state-dirty", error: "state-error" };
    // The working-only status is re-read this often so the kernel's reminder appears by itself.
    var REMINDER_INTERVAL = 5 * 60 * 1000;

    function display() { return status && status.view || null; }

    function isInOneDrive(path) {
        if (!path) return false;
        return /(?:^|[\\/])onedrive(?:\s*-\s*[^\\/]+)?(?:[\\/]|$)/i.test(String(path));
    }

    function milestoneTags(revision) {
        if (!revision || !Array.isArray(revision.references)) return [];
        return revision.references.filter(function (r) { return String(r).indexOf("tag: ") === 0; })
            .map(function (r) { return String(r).slice(5); });
    }

    function isCommitFiltered() {
        var search = $("commitSearch"), kind = $("commitKindFilter");
        return !!(search && search.value.trim()) || !!(kind && kind.value && kind.value !== "all");
    }

    function matchesCommitFilter(revision, query, kind) {
        if (kind === "milestone" && !milestoneTags(revision).length) return false;
        if (kind === "merge" && (!Array.isArray(revision.parents) || revision.parents.length < 2)) return false;
        if (!query) return true;
        var terms = query.toLowerCase().split(/\s+/).filter(Boolean);
        var haystack = [
            revision.subject || "",
            revision.message || "",
            revision.author || "",
            revision.shortId || "",
            revision.id || "",
            (revision.references || []).join(" ")
        ].join("\n").toLowerCase();
        return terms.every(function (term) { return haystack.indexOf(term) >= 0; });
    }

    function pendingMerge() {
        return !!(display() && display().pendingMerge);
    }

    function setReviewExpanded(expanded) {
        reviewExpanded = !!expanded;
        $("paneContent").classList.toggle("review-collapsed", !reviewExpanded);
        $("reviewToggleBar").setAttribute("aria-expanded", String(reviewExpanded));
        $("reviewChevron").textContent = reviewExpanded ? "▾" : "▸";
        $("reviewExpandHint").hidden = reviewExpanded;
        $("filter").hidden = !reviewExpanded;
        var emphasize = reviewExpanded || items.length > 0 || totalComments > 0 || remaining > 0 || pendingMerge();
        $("reviewToggleBar").classList.toggle("emphasized", emphasize);
    }

    function updateReviewExpansion() {
        var merging = pendingMerge();
        var hasItems = items.length > 0 || totalComments > 0 || remaining > 0;
        var hasFeedback = !!$("reviewStatus").textContent;
        var autoExpand = merging || hasFeedback || (hasItems && (totalComments + remaining) <= AUTO_EXPAND_REVISION_LIMIT);
        var enteringMerge = merging && !lastPendingMerge;
        lastPendingMerge = merging;
        var shouldExpand;
        if (reviewUserExpanded !== null) {
            shouldExpand = reviewUserExpanded;
        } else if (!reviewExpansionInitialized || enteringMerge) {
            reviewExpansionInitialized = true;
            shouldExpand = autoExpand;
        } else {
            shouldExpand = reviewExpanded;
        }
        setReviewExpanded(shouldExpand);
    }

    function toggleReviewExpanded() {
        reviewExpansionInitialized = true;
        reviewUserExpanded = !reviewExpanded;
        setReviewExpanded(reviewUserExpanded);
        if (reviewExpanded && reviewDeferred) {
            loadItems(currentDocument());
        }
    }

    $("reviewToggleBar").onclick = function (event) {
        if (isEventOnControl(event, "filter")) return;
        if (suppressReviewToggle) {
            suppressReviewToggle = false;
            return;
        }
        toggleReviewExpanded();
    };
    $("reviewToggleBar").onkeydown = function (event) {
        if (isEventOnControl(event, "filter")) return;
        if (event.key === "Enter" || event.key === " ") {
            event.preventDefault();
            toggleReviewExpanded();
        }
    };

    function updateButtons(view, ids) {
        var ready = status && !status.session && view.key === currentKey && !loading;
        var merging = pendingMerge(), current = selectedItem;
        var remote = ready && status.remote;
        var linked = !!(remote && remote.linked);
        var original = ready && !status.review;
        var reviewAction = view.doc && view.key === currentKey && !loading && !view.readOnly &&
            reviewReady && !resolving && current && !current.comment;
        ids = ids || (graphView ? graphView.selected() : []);
        $("accept").disabled = $("reject").disabled = !reviewAction;
        $("filter").disabled = !reviewReady;
        var commitView = display() && display().commit;
        $("commit").textContent = commitView ? commitView.label : WG.T("pane.commit");
        $("commit").title = commitView ? commitView.tooltip : "";
        $("commit").disabled = !ready || view.readOnly || (merging && (!reviewReady || resolving || remaining > 0));
        $("compareLatest").disabled = !ready || !status.head;
        $("importReview").disabled = !original || view.readOnly || !status.head;
        $("link").disabled = !original;
        $("remoteSyncRow").hidden = !linked;
        $("fetch").disabled = !original || !linked;
        $("pull").disabled = $("push").disabled = $("fetch").disabled || !status.head;
        $("branchFilter").disabled = !ready || !status.branches.length;
        $("commitSearch").disabled = !ready || graphLoading;
        $("commitKindFilter").disabled = !ready || graphLoading;
        $("preview").disabled = !ready || graphLoading || ids.length !== 1;
        $("compare").disabled = !ready || graphLoading || !ids.length;
        $("compare").textContent = WG.T(ids.length === 2 ? "pane.compareSelected" : "pane.compareCurrent");
        $("compare").title = WG.T("pane.compareTip").replace(/\bCtrl\b/, WG.modKey || "Ctrl");
        var hint = $("historyStatus");
        var hintText = graphError || (loading || graphLoading ? WG.T("pane.loadingCommits") :
            isCommitFiltered() ? WG.T("pane.filteredCount", visibleHistory.length, allHistory.length) :
            visibleHistory.length === 0 ? "" :
            ids.length === 2 ? WG.T("pane.twoSelected") :
            WG.T("pane.count", visibleHistory.length));
        hint.textContent = hintText;
        hint.classList.toggle("error", !!graphError);
        hint.hidden = !hintText;
    }

    function itemKey(item) {
        return [item.comment, item.type, item.author, item.start, item.end, item.text].join("|");
    }

    function visibleItems() {
        var filter = $("filter").value;
        return items.filter(function (item) { return filter === "all" || (filter === "comment") === item.comment; });
    }

    function renderItems(view) {
        var list = $("items"), shown = visibleItems();
        var position = list.scrollTop;
        var revisions = items.filter(function (entry) { return !entry.comment; }).length;
        var listedComments = items.length - revisions;
        var comments = Math.max(listedComments, totalComments);
        $("reviewTitle").textContent = !reviewReady && view.doc ? WG.T("pane.reviewRetry") :
            pendingMerge() ? WG.T("pane.reviewMerging", remaining, comments) : WG.T("pane.reviewCounts", comments, remaining);
        if (!reviewDeferred) {
            var revTrunc = remaining > revisions && revisions > 0;
            var comTrunc = comments > listedComments && listedComments > 0;
            if ((revTrunc || comTrunc) && (!$("reviewStatus").textContent || $("reviewStatus").dataset.truncated === "1")) {
                $("reviewStatus").textContent = revTrunc
                    ? WG.T("pane.reviewTruncated", revisions)
                    : WG.T("pane.reviewCommentsTruncated", listedComments);
                $("reviewStatus").dataset.truncated = "1";
            } else if (!revTrunc && !comTrunc && $("reviewStatus").dataset.truncated === "1") {
                $("reviewStatus").textContent = "";
                delete $("reviewStatus").dataset.truncated;
            }
        }
        list.setAttribute("aria-busy", view.doc && !reviewReady ? "true" : "false");
        if (!shown.length) {
            var none = { all: "pane.noItems", comment: "pane.noComments", revision: "pane.noRevisions" }[$("filter").value] || "pane.noItems";
            list.innerHTML = '<div class="empty">' + WG.escape(!view.doc ? WG.T("pane.openFirst") :
                !reviewReady ? WG.T("pane.loadingReview") : WG.T(none)) + "</div>";
        } else {
            list.innerHTML = shown.map(function (item) {
                var index = items.indexOf(item), selected = item === selectedItem;
                var detail = [item.author || WG.T("common.unknown"), item.page > 0 ? WG.T("review.page", item.page) : ""].filter(Boolean).join(" · ");
                var caption = item.comment ? detail : item.kind + " · " + detail;
                return '<div class="review-item' + (selected ? " selected" : "") + '" role="option" aria-selected="' + selected +
                    '" tabindex="0" data-index="' + index + '" title="' + WG.escape(caption + "\n" + item.text) + '">' +
                    '<div class="caption">' + WG.escape(caption) + '</div>' +
                    '<div class="body">' + WG.escape(item.text.replace(/[\r\n]+/g, " ")) + "</div></div>";
            }).join("");
            list.scrollTop = position;
        }
        updateReviewExpansion();
        updateButtons(view);
    }

    function loadItems(view) {
        try {
            if (!view.doc) {
                items = [];
                selectedItem = null;
                totalComments = 0;
                remaining = 0;
                reviewDeferred = false;
                reviewSignature = "";
                reviewReady = false;
                renderItems(view);
                return;
            }
            var merging = pendingMerge();
            var fastComments = Number(view.doc.Comments.Count) || 0;
            var fastRevisions = Number(view.doc.Revisions.Count) || 0;
            var defer = !merging &&
                ((fastComments === 0 && fastRevisions === 0) ||
                 reviewUserExpanded === false ||
                 (reviewUserExpanded === null && !reviewExpansionInitialized && (fastComments + fastRevisions) > AUTO_EXPAND_REVISION_LIMIT && !$("reviewStatus").textContent) ||
                 (reviewUserExpanded === null && reviewExpansionInitialized && !reviewExpanded));
            if (defer) {
                items = [];
                selectedItem = null;
                totalComments = fastComments;
                remaining = fastRevisions;
                reviewDeferred = fastComments > 0 || fastRevisions > 0;
                reviewSignature = WG.reviewSignature(view.doc);
                reviewReady = true;
                renderItems(view);
                return;
            }
            var old = selectedItem ? itemKey(selectedItem) : null;
            items = WG.reviewItems(view.doc, !merging, WG.MAX_PANE_REVISIONS, WG.MAX_PANE_COMMENTS);
            selectedItem = old == null ? null : items.find(function (item) { return itemKey(item) === old; }) || null;
            var count = items.filter(function (item) { return !item.comment; }).length;
            totalComments = Math.max(items.length - count, fastComments);
            remaining = Math.max(count, fastRevisions);
            reviewDeferred = false;
            reviewSignature = WG.reviewSignature(view.doc);
            reviewReady = true;
            reviewFailures = 0;
        } catch (error) {
            reviewReady = false;
            reviewFailures++;
        }
        renderItems(view);
    }

    function selectItem(event) {
        var node = event.target.closest(".review-item"), view = currentDocument();
        if (!node || !reviewReady || view.key !== currentKey) return;
        selectedItem = items[+node.dataset.index];
        renderItems(view);
        try { WG.goToItem(view.doc, selectedItem); } catch (error) { $("reviewStatus").textContent = WG.errorText(error); }
    }

    $("items").onclick = selectItem;
    $("items").onkeydown = function (event) {
        if (event.key === "Enter" || event.key === " ") { event.preventDefault(); selectItem(event); }
    };
    $("filter").onchange = function () {
        if (visibleItems().indexOf(selectedItem) < 0) selectedItem = null;
        renderItems(currentDocument());
    };

    function tryFastRemoveResolved(doc, current, accept, prevRemaining, listedCount) {
        if (listedCount <= FAST_RESOLVE_THRESHOLD || current.type === 14 || current.type === 15) return false;
        var afterTotal = Number(doc.Revisions.Count) || 0;
        if (afterTotal !== prevRemaining - 1) return false;
        if (listedCount <= 1 && afterTotal > 0) return false;
        var idx = items.indexOf(current);
        if (idx >= 0) items.splice(idx, 1);
        var charDelta = ((accept && current.type === 2) || (!accept && current.type === 1))
            ? Math.max(0, current.end - current.start)
            : 0;
        items.forEach(function (entry) {
            if (entry.comment) return;
            if (entry.index > current.index) entry.index--;
            if (charDelta > 0 && entry.start >= current.end) {
                entry.start = Math.max(0, entry.start - charDelta);
                entry.end = Math.max(entry.start, entry.end - charDelta);
            }
        });
        remaining = afterTotal;
        try { reviewSignature = WG.reviewSignature(doc); } catch (e) { /* ignore */ }
        return true;
    }

    function resolve(accept) {
        var view = currentDocument(), current = selectedItem;
        if (!reviewReady || resolving || !current || current.comment || view.readOnly || view.key !== currentKey) return;
        var before = items.filter(function (item) { return !item.comment; });
        var ordinal = before.indexOf(current);
        var prevRemaining = remaining;
        resolving = true;
        updateButtons(view);
        try {
            WG.resolveItem(view.doc, current, accept);
            if (!tryFastRemoveResolved(view.doc, current, accept, prevRemaining, before.length)) {
                loadItems(view);
            }
            if (!reviewReady) {
                $("reviewStatus").textContent = WG.T("pane.handled");
                return;
            }
            var revisions = items.filter(function (item) { return !item.comment; });
            selectedItem = revisions[ordinal] || revisions[0] || null;
            if (selectedItem) {
                WG.goToItem(view.doc, selectedItem);
                $("reviewStatus").textContent = WG.T(accept ? "pane.accepted" : "pane.rejected");
            } else {
                $("reviewStatus").textContent = remaining ? WG.T("pane.finishInReview") : WG.T("pane.allResolved");
            }
        } catch (error) {
            $("reviewStatus").textContent = WG.errorText(error);
            loadItems(view);
        } finally {
            resolving = false;
            renderItems(view);
            var row = $("items").querySelector(".selected");
            if (row) row.scrollIntoView({ block: "nearest" });
        }
    }

    $("accept").onclick = function () { resolve(true); };
    $("reject").onclick = function () { resolve(false); };

    function conflictCardHtml() {
        if (graphErrorCode !== "binding_conflict") return "";
        return '<div class="pane-empty-card">' +
            '<div class="empty-title state-error">' + WG.escape(WG.T("pane.conflictTitle")) + "</div>" +
            '<div class="empty-step">' + WG.escape(WG.T("pane.conflictHint")) + "</div>" +
            '<button id="openHistoryManager" type="button" class="pane-primary">' + WG.escape(WG.T("pane.conflictAction")) + "</button>" +
            "</div>";
    }

    function emptyOnboardingHtml(view) {
        if (!status || status.session || pendingMerge() || graphLoading || graphError || view.readOnly) return "";
        return '<div class="pane-empty-card">' +
            '<div class="empty-title">' + WG.escape(WG.T("pane.emptyTitle")) + "</div>" +
            '<div class="empty-step">' + WG.escape(WG.T("pane.emptyStep1")) + "</div>" +
            '<div class="empty-step">' + WG.escape(WG.T("pane.emptyStep2")) + "</div>" +
            '<button id="emptyFirstCommit" type="button" class="pane-primary">' + WG.escape(WG.T("pane.emptyAction")) + "</button>" +
            "</div>";
    }

    function applyCommitFilter(keep) {
        var view = currentDocument();
        keep = keep || (graphView ? graphView.selected() : []);
        var query = ($("commitSearch").value || "").trim();
        var kind = $("commitKindFilter").value || "all";
        var filtered = isCommitFiltered();
        $("commitSearchBar").hidden = allHistory.length === 0 && !filtered;
        $("clearCommitSearch").hidden = !$("commitSearch").value;

        var history = [], rows = [];
        for (var i = 0; i < allHistory.length; i++) {
            var rev = allHistory[i];
            if (!filtered || matchesCommitFilter(rev, query, kind)) {
                history.push(rev);
                if (filtered) {
                    var src = allGraph[i] || { node_color: 0, is_head: rev.id === (status && status.head) };
                    rows.push({ columns: 1, node: 0, node_color: src.node_color || 0, is_head: !!src.is_head, edges: [] });
                } else {
                    rows.push(allGraph[i]);
                }
            }
        }
        visibleHistory = history;
        var scroll = keep.length ? $("graph").scrollTop : 0;
        var emptyText = filtered ? WG.T("pane.noMatches") : graphEmptyFallback;
        var conflictHtml = conflictCardHtml();
        var emptyHtml = conflictHtml || (!filtered && !graphEmptyFallback ? emptyOnboardingHtml(view) : "");
        graphView = WG.renderGraph($("graph"), history, rows, status && status.head, {
            pane: true, multi: true, selection: keep, selectFirst: true, empty: emptyText, emptyHtml: emptyHtml,
            onSelect: function (ids) { updateButtons(currentDocument(), ids); },
            onOpen: function (id) {
                if (!$("preview").disabled && graphView.selected()[0] === id) run(function () { return WG.preview(id); });
            }
        });
        var cta = $("emptyFirstCommit");
        if (cta) cta.onclick = function () { run(WG.commit, true); };
        var manage = $("openHistoryManager");
        if (manage) manage.onclick = function () { run(function () { return WG.settings("storage", { openBindings: true }); }, true); };
        $("graph").scrollTop = scroll;
        updateButtons(view);
    }

    function renderGraph(history, graph, keep, empty) {
        allHistory = history || [];
        allGraph = graph || [];
        graphEmptyFallback = empty || "";
        applyCommitFilter(keep || []);
    }

    function showStatus(view) {
        var lines = display();
        var branch = lines ? lines.branch.label : WG.T("pane.noBranch");
        $("branch").textContent = $("branch").title = branch;
        var location = status && status.historyPath || view.path || view.name || "";
        $("file").textContent = location.replace(/^.*[\\/]/, "");
        $("file").title = location;
        // Only the editor knows whether the document is saved: it picks `saved` or `unsaved`.
        // States before or around the request (no document, loading, failed) stay local.
        var working = $("state");
        var line = null, text = "", tone = "";
        if (!view.doc) text = WG.T("pane.noDocument");
        else if (view.error) { text = view.error; tone = "error"; }
        else if (status && status.workingView && (status.session || !loading)) line = status.workingView[view.saved ? "saved" : "unsaved"];
        else if (loading) text = WG.T("pane.checking");
        else if (graphErrorCode === "binding_conflict") { text = WG.T("pane.conflictTitle"); tone = "error"; }
        else { text = WG.T("pane.statusFailed"); tone = "error"; }
        if (line) tone = line.tone;
        var inspectable = !!(view.doc && !view.error && status && !status.session && !pendingMerge() && tone === "dirty");
        var baseTip = line ? line.tooltip : text;
        working.textContent = line ? line.label : text;
        working.className = "pane-state pane-ellipsis" + (STATE_CLASSES[tone] ? " " + STATE_CLASSES[tone] : "") +
            (inspectable ? " clickable" : "");
        working.title = inspectable && baseTip ? WG.T("pane.workingSummaryTip", baseTip) : baseTip;

        // "N since last commit · consider committing" (`status.reminder`, null when not due).
        var reminder = view.doc && !view.error && status && !status.session && status.reminder || null;
        var reminderLine = $("reminder");
        reminderLine.hidden = !reminder;
        reminderLine.textContent = reminder ? reminder.label : "";
        reminderLine.title = reminder ? reminder.tooltip || reminder.label : "";
        reminderLine.className = "pane-state pane-reminder pane-ellipsis" +
            (reminder && STATE_CLASSES[reminder.tone] ? " " + STATE_CLASSES[reminder.tone] : "");

        var remote = lines && lines.remote;
        $("remoteCaption").textContent = remote ? remote.label : WG.T("pane.noRemote");
        $("remoteCaption").classList.toggle("linked", !!remote && remote.tone !== "muted");
        $("remoteCaption").title = remote ? remote.tooltip : WG.T("pane.noRemote");
        $("oneDriveNotice").hidden = !isInOneDrive(view.path);
    }

    function showBranches(rememberedBranch) {
        var filter = $("branchFilter");
        var selected = rememberedBranch == null ? filter.value : rememberedBranch;
        var options = display() && display().branchFilter || [{ value: "", label: WG.T("pane.allBranches") }];
        filter.innerHTML = options.map(function (option) {
            return '<option value="' + WG.escape(option.value) + '">' + WG.escape(option.label) + "</option>";
        }).join("");
        if (options.some(function (option) { return option.value === selected; })) filter.value = selected;
    }

    async function fetchGraph(view, keep) {
        var filter = $("branchFilter").value, generation = ++graphGeneration;
        graphError = "";
        graphErrorCode = "";
        graphLoading = !!filter;
        updateButtons(view, keep);
        try {
            var data = filter ? await WG.call("history", { document: view.path, branch: filter }) : status;
            if (generation !== graphGeneration || view.key !== currentDocument().key) return;
            renderGraph(data.history || [], data.graph || [], keep);
        } catch (error) {
            if (generation === graphGeneration) {
                graphError = WG.errorText(error);
                graphErrorCode = (error && error.code) || "";
                renderGraph([], [], [], WG.T("pane.loadFailed"));
            }
        } finally {
            if (generation === graphGeneration) {
                graphLoading = false;
                updateButtons(currentDocument());
            }
        }
    }

    function switchDocument(view) {
        if (currentKey === view.key) return;
        if (status && !status.session && graphView) {
            // Evict snapshots of documents no longer open so the map does not grow unboundedly.
            try {
                var openDocs = app.Documents;
                if (openDocs && typeof openDocs.Count === "number" && openDocs.Count > 0) {
                    var openKeys = new Set();
                    for (var oi = 1; oi <= openDocs.Count; oi++) {
                        var od = openDocs.Item(oi);
                        var op = "";
                        try { op = WG.localPath(od, false); } catch (e0) { op = ""; }
                        openKeys.add(op || String(od.Name));
                    }
                    documentViews.forEach(function (_, k) {
                        if (k !== view.key && !openKeys.has(k)) documentViews.delete(k);
                    });
                }
            } catch (e) { /* keep cached views */ }
            documentViews.set(currentKey, { branch: $("branchFilter").value, ids: graphView.selected(), scroll: $("graph").scrollTop });
        }
        currentKey = view.key;
        ++graphGeneration;
        status = null;
        items = [];
        selectedItem = null;
        graphError = "";
        graphErrorCode = "";
        graphLoading = false;
        reviewReady = false;
        reviewDeferred = false;
        totalComments = 0;
        remaining = 0;
        reviewTicks = 0;
        reviewFailures = 0;
        reviewUserExpanded = null;
        reviewExpansionInitialized = false;
        lastPendingMerge = false;
        ++diffGeneration;
        clearPendingDiffTimer();
        diffLoading = false;
        diffManualLoading = false;
        changesSummary = null;
        changesViewer = null;
        changesUserExpanded = null;
        changesExpansionInitialized = false;
        loadedDiffSignature = "";
        changesHeavy = false;
        changesManualOnly = false;
        changesSnapshotFailed = false;
        diffError = "";
        $("changesViewerHost").innerHTML = "";
        $("changesViewerHost").hidden = true;
        $("changesStatus").textContent = "";
        $("changesStatus").hidden = true;
        $("changesHeavyHint").hidden = true;
        setChangesExpanded(false);
        updateChangesVisibility(view);
        $("reviewStatus").textContent = "";
        $("commitSearch").value = "";
        $("clearCommitSearch").hidden = true;
        $("commitKindFilter").value = "all";
        setReviewExpanded(false);
        showBranches();
        renderGraph([], [], [], view.path ? WG.T("pane.loadingCommits") : WG.T("pane.saveFirst"));
    }

    async function load() {
        if (loading) { reloadQueued = true; return; }
        loading = true;
        var view = currentDocument();
        var remembered = view.key !== currentKey && documentViews.get(view.key);
        switchDocument(view);
        var keep = remembered ? remembered.ids : (graphView ? graphView.selected() : []);
        graphError = "";
        graphErrorCode = "";
        showStatus(view);
        updateButtons(view);
        try {
            if (!view.path) { loadItems(view); return; }
            var data = await WG.call("status", { document: view.path, unsaved: !view.saved });
            if (view.key !== currentDocument().key) { reloadQueued = true; return; }
            status = data;
            lastWorking = Date.now(); // the full status carries the reminder too
            showBranches(remembered ? remembered.branch : null);
            if (status.session) renderGraph([], [], [], WG.T("pane.noHistory"));
            else await fetchGraph(view, keep);
            if (view.key !== currentDocument().key) { reloadQueued = true; return; }
            if (remembered) $("graph").scrollTop = remembered.scroll;
            loadItems(view);
            if (updateChangesVisibility(view)) refreshLiveDiff({ force: true, allowHeavy: false });
        } catch (error) {
            if (view.key !== currentDocument().key) { reloadQueued = true; return; }
            status = null;
            showBranches();
            graphError = WG.errorText(error);
            graphErrorCode = (error && error.code) || "";
            renderGraph([], [], [], WG.T("pane.loadFailed"));
            loadItems(view);
        } finally {
            loading = false;
            var active = currentDocument();
            if (active.key === view.key) {
                observedSave = active.saved;
                showStatus(active);
                updateButtons(active);
                updateChangesVisibility(active);
                // What the pane shows, for the end-to-end test (addins/wps/test/e2e.js).
                if (status && !status.session) {
                    try {
                        app.PluginStorage.setItem("wordgit.pane.rendered", JSON.stringify({
                            commits: (status.history || []).length, branch: status.branch, at: Date.now(),
                            branchLine: $("branch").textContent, state: $("state").textContent,
                            remote: $("remoteCaption").textContent, commit: $("commit").textContent
                        }));
                    } catch (e) { /* storage unavailable */ }
                }
            } else reloadQueued = true;
            if (reloadQueued) { reloadQueued = false; setTimeout(load, 0); }
        }
    }

    function run(action, refresh) {
        if (currentDocument().key !== currentKey) { load(); return; }
        var result = action();
        if (refresh) Promise.resolve(result).then(function () {
            try { lastChange = app.PluginStorage.getItem("wordgit.changed") || ""; } catch (e) { /* ignore */ }
            load();
        }).catch(function () {
            load();
        });
    }

    function compareSelected() {
        var ids = graphView ? graphView.selected() : [];
        if (!ids.length) return;
        var order = visibleHistory.map(function (r) { return r.id; });
        ids.sort(function (a, b) { return order.indexOf(b) - order.indexOf(a); });
        run(function () { return WG.compareVersions(ids[0], ids[1] || null); });
    }

    // ---- Commit context menu ----
    var menu = $("commitMenu");
    function hideMenu() { menu.hidden = true; }
    document.addEventListener("click", hideMenu);
    document.addEventListener("keydown", function (event) { if (event.key === "Escape") hideMenu(); });
    window.addEventListener("blur", hideMenu);

    $("graph").addEventListener("contextmenu", function (event) {
        var node = event.target.closest(".commit");
        if (!node || !graphView || loading || graphLoading || !status || status.session) return;
        event.preventDefault();
        var revision = visibleHistory[+node.dataset.index];
        if (!revision) return;
        var ids = graphView.selected();
        if (ids.indexOf(revision.id) < 0 && graphView.selectId) {
            graphView.selectId(revision.id);
            ids = graphView.selected();
        }
        var view = currentDocument();
        var original = !status.review && !view.readOnly;
        var single = ids.length === 1;
        menu.querySelector('[data-action="preview"]').disabled = !single;
        var compareBtn = $("menuCompare");
        compareBtn.textContent = WG.T(ids.length === 2 ? "pane.compareSelected" : "pane.compareCurrent");
        compareBtn.disabled = !ids.length;
        menu.querySelector('[data-action="summary"]').disabled = !single;
        menu.querySelector('[data-action="export"]').disabled = !single;
        menu.querySelector('[data-action="restore"]').disabled = !single || !original;
        menu.querySelector('[data-action="createBranch"]').disabled = !single || !!status.review;
        menu.querySelector('[data-action="createTag"]').disabled = !single || !!status.review;
        var tags = single ? milestoneTags(revision) : [];
        var delBtn = $("menuDeleteTag");
        delBtn.disabled = !single || !!status.review || !tags.length;
        delBtn.textContent = tags.length === 1 ? WG.T("pane.menuDeleteTag") + "「" + tags[0] + "」" : WG.T("pane.menuDeleteTag");
        delBtn.dataset.tags = JSON.stringify(tags);
        menu.hidden = false;
        var x = Math.min(event.clientX, Math.max(4, window.innerWidth - menu.offsetWidth - 6));
        var y = Math.min(event.clientY, Math.max(4, window.innerHeight - menu.offsetHeight - 6));
        menu.style.left = x + "px";
        menu.style.top = y + "px";
    });

    menu.addEventListener("click", function (event) {
        var button = event.target.closest("button[data-action]");
        if (!button || button.disabled) return;
        var action = button.dataset.action;
        var ids = graphView ? graphView.selected() : [];
        hideMenu();
        if (action === "preview" && ids.length === 1) run(function () { return WG.preview(ids[0]); });
        else if (action === "compare") compareSelected();
        else if (action === "summary" && ids.length === 1) run(function () { return WG.diffSummary(ids[0]); });
        else if (action === "export" && ids.length === 1) run(function () { return WG.exportVersion(ids[0]); });
        else if (action === "restore" && ids.length === 1) run(function () { return WG.restoreVersion(ids[0]); }, true);
        else if (action === "createBranch" && ids.length === 1) run(function () { return WG.createBranch(ids[0]); }, true);
        else if (action === "createTag" && ids.length === 1) run(function () { return WG.createTag(ids[0]); }, true);
        else if (action === "deleteTag" && ids.length === 1) {
            var tags = [];
            try { tags = JSON.parse(button.dataset.tags || "[]"); } catch (e) { tags = []; }
            if (tags.length) run(function () { return WG.deleteTag(tags); }, true);
        }
    });

    $("commitSearch").oninput = function () { applyCommitFilter(); };
    $("commitSearch").onkeydown = function (event) {
        if (event.key === "Escape" && isCommitFiltered()) {
            event.preventDefault();
            $("commitSearch").value = "";
            $("commitKindFilter").value = "all";
            applyCommitFilter();
        }
    };
    $("clearCommitSearch").onclick = function () {
        $("commitSearch").value = "";
        $("commitSearch").focus();
        applyCommitFilter();
    };
    $("commitKindFilter").onchange = function () { applyCommitFilter(); };

    $("branchFilter").onchange = function () {
        var view = currentDocument();
        if (status && !status.session && view.key === currentKey) fetchGraph(view, graphView ? graphView.selected() : []);
    };
    $("refresh").onclick = load;
    $("state").onclick = function () {
        if ($("state").classList.contains("clickable")) run(function () { return WG.diffSummary(null); });
    };
    $("commit").onclick = function () { run(WG.commit, true); };
    $("compareLatest").onclick = function () { run(WG.compareLatest); };
    $("importReview").onclick = function () { run(WG.importReview, true); };
    $("link").onclick = function () { run(WG.linkRemote, true); };
    $("fetch").onclick = function () { run(WG.fetchRemote, true); };
    $("pull").onclick = function () { run(WG.pullRemote, true); };
    $("push").onclick = function () { run(WG.pushRemote, true); };
    $("preview").onclick = function () {
        var ids = graphView.selected();
        if (ids.length === 1) run(function () { return WG.preview(ids[0]); });
    };
    $("compare").onclick = compareSelected;

    var splitter = $("splitter"), split = $("paneContent");
    var reviewSection = $("reviewSection"), versionsSection = $("versionsSection");

    function applyHistoryLayout(cfg) {
        var layout = typeof WG.normalizePaneLayout === "function" ? WG.normalizePaneLayout(cfg) : (cfg || {});
        historyOrder = layout.historyOrder === "review-first" ? "review-first" : "commits-first";
        historySplit = typeof layout.historySplit === "number" ? layout.historySplit : 42;
        var commitsFirst = historyOrder === "commits-first";
        split.classList.toggle("commits-first", commitsFirst);
        split.style.setProperty("--review-height", historySplit + "%");
        splitter.setAttribute("aria-valuenow", String(historySplit));
        if (commitsFirst) {
            split.appendChild(versionsSection);
            split.appendChild(splitter);
            split.appendChild(reviewSection);
        } else {
            split.appendChild(reviewSection);
            split.appendChild(splitter);
            split.appendChild(versionsSection);
        }
    }

    function swapHistorySections() {
        historyOrder = historyOrder === "commits-first" ? "review-first" : "commits-first";
        applyHistoryLayout({ historyOrder: historyOrder, historySplit: historySplit });
        if (typeof WG.savePaneLayout === "function") {
            WG.savePaneLayout({ historyOrder: historyOrder });
        }
    }

    function clearHistoryDropCue() {
        splitter.classList.remove("drop-cue");
        $("reviewToggleBar").classList.remove("dragging-header", "drop-cue-top", "drop-cue-bottom");
        $("commitsHeader").classList.remove("dragging-header", "drop-cue-top", "drop-cue-bottom");
    }

    function bindHeaderDrag(headerEl, isReview) {
        var dragStart = null;
        headerEl.addEventListener("pointerdown", function (event) {
            if (event.button !== 0) return;
            if (event.target && event.target.closest && event.target.closest("select, button")) return;
            dragStart = event.clientY;
            if (isReview) suppressReviewToggle = false;
            try { headerEl.setPointerCapture(event.pointerId); } catch (e) { /* ignore */ }
        });
        headerEl.addEventListener("pointermove", function (event) {
            if (dragStart === null) return;
            if ((event.buttons & 1) === 0) { dragStart = null; clearHistoryDropCue(); return; }
            var deltaY = event.clientY - dragStart;
            if (isReview && Math.abs(deltaY) >= 5) suppressReviewToggle = true;
            var isTop = (isReview && historyOrder === "review-first") || (!isReview && historyOrder === "commits-first");
            var towardTarget = (isTop && deltaY >= 4) || (!isTop && deltaY <= -4);
            headerEl.classList.toggle("dragging-header", Math.abs(deltaY) >= 4);
            splitter.classList.toggle("drop-cue", towardTarget);
            var targetHeader = isReview ? $("commitsHeader") : $("reviewToggleBar");
            targetHeader.classList.toggle("drop-cue-bottom", towardTarget && isTop);
            targetHeader.classList.toggle("drop-cue-top", towardTarget && !isTop);
            if ((isTop && deltaY >= 18) || (!isTop && deltaY <= -18)) {
                if (isReview) suppressReviewToggle = true;
                dragStart = event.clientY;
                clearHistoryDropCue();
                swapHistorySections();
            }
        });
        headerEl.addEventListener("pointerup", function () { dragStart = null; clearHistoryDropCue(); });
        headerEl.addEventListener("pointercancel", function () { dragStart = null; clearHistoryDropCue(); });
    }
    bindHeaderDrag($("reviewToggleBar"), true);
    bindHeaderDrag($("commitsHeader"), false);

    function resizeReviewFromPointer(clientY) {
        var rect = split.getBoundingClientRect();
        var total = rect.height - 5;
        if (total <= 60) return;
        var rel = Math.max(0, Math.min(total, clientY - rect.top));
        var topPct = Math.round(rel * 100 / total);
        var reviewPct = historyOrder === "commits-first" ? (100 - topPct) : topPct;
        historySplit = Math.max(15, Math.min(85, reviewPct));
        split.style.setProperty("--review-height", historySplit + "%");
        splitter.setAttribute("aria-valuenow", String(historySplit));
    }

    var splitterDragging = false;
    splitter.onpointerdown = function (event) {
        if (event.button !== 0) return;
        splitterDragging = true;
        try { splitter.setPointerCapture(event.pointerId); } catch (e) { /* ignore */ }
    };
    splitter.onpointermove = function (event) {
        if (splitterDragging) resizeReviewFromPointer(event.clientY);
    };
    function finishSplitterDrag() {
        if (!splitterDragging) return;
        splitterDragging = false;
        if (typeof WG.savePaneLayout === "function") {
            WG.savePaneLayout({ historySplit: historySplit });
        }
    }
    splitter.onpointerup = finishSplitterDrag;
    splitter.onpointercancel = finishSplitterDrag;
    splitter.onkeydown = function (event) {
        if (event.key !== "ArrowUp" && event.key !== "ArrowDown") return;
        event.preventDefault();
        var delta = event.key === "ArrowDown" ? 4 : -4;
        if (historyOrder === "commits-first") delta = -delta;
        historySplit = Math.max(15, Math.min(85, historySplit + delta));
        split.style.setProperty("--review-height", historySplit + "%");
        splitter.setAttribute("aria-valuenow", String(historySplit));
        if (typeof WG.savePaneLayout === "function") {
            WG.savePaneLayout({ historySplit: historySplit });
        }
    };

    if (typeof WG.readStoredPaneLayout === "function") {
        applyHistoryLayout(WG.readStoredPaneLayout());
    }
    if (typeof WG.loadSettings === "function") {
        WG.loadSettings().then(function (s) {
            if (s && s.panes) applyHistoryLayout(s.panes);
        }).catch(function () { /* keep stored fallback */ });
    }

    try {
        ["WindowActivate", "DocumentOpen", "DocumentAfterClose", "DocumentAfterSave"].forEach(function (name) {
            app.ApiEvent.AddApiEventListener(name, function () { setTimeout(checkDocument, 150); });
        });
    } catch (error) { /* polling also detects document changes */ }

    function checkDocument() {
        if (document.hidden || WG.pollingPaused("wordgit.pane")) return;
        var view = currentDocument();
        // Focus moving inside WPS's comparison view is not a document switch.
        if (view.doc && WG.isCompareHelper(view.doc)) return;
        if (view.key !== currentKey || (view.saved !== observedSave && view.saved)) { load(); return; }
        // Typing changes the saved indicator immediately; history is re-read only after a save.
        var becameUnsaved = observedSave === true && !view.saved;
        observedSave = view.saved;
        if (!loading) showStatus(view);
        if (becameUnsaved) {
            refreshWorking();
            if (isChangesEligible(view) && WG.probeLiveDiff) {
                var unsavedProbe = WG.probeLiveDiff(view.doc, status && status.head || "", view.path);
                var nextUnsavedHeavy = !!(unsavedProbe && unsavedProbe.available && unsavedProbe.heavyForAutoXml);
                var nextUnsavedManual = !unsavedProbe || !unsavedProbe.available;
                if (nextUnsavedHeavy !== changesHeavy || nextUnsavedManual !== changesManualOnly) {
                    changesHeavy = nextUnsavedHeavy;
                    changesManualOnly = nextUnsavedManual;
                    if (changesHeavy || changesManualOnly) clearPendingDiffTimer();
                    renderChangesHeader();
                }
            }
        }
    }

    // Re-reads only the working state (`workingOnly`) to update the working line and the
    // kernel's reminder without reloading the history.
    var lastWorking = 0, workingRequest = 0;
    async function refreshWorking() {
        if (document.hidden || loading || !status || status.session) return;
        var view = currentDocument(), target = status, request = ++workingRequest;
        if (!view.path || view.key !== currentKey) return;
        lastWorking = Date.now();
        try {
            var data = await WG.call("status", { document: view.path, workingOnly: true, unsaved: !view.saved });
            if (request !== workingRequest || loading || status !== target || currentDocument().key !== view.key) return;
            status.reminder = data.reminder || null;
            if (data.workingView) status.workingView = data.workingView;
            if (data.workingState) status.workingState = data.workingState;
            showStatus(currentDocument());
        } catch (error) { /* the next full load reports the problem */ }
    }

    setInterval(function () {
        if (document.hidden || resolving) return;
        if (WG.pollingPaused("wordgit.pane")) { pollingWasPaused = true; return; }
        if (pollingWasPaused) {
            // Saves and commits made meanwhile were not observed.
            pollingWasPaused = false;
            load();
            return;
        }
        var changed = app.PluginStorage.getItem("wordgit.changed") || "";
        if (changed !== lastChange) {
            lastChange = changed;
            cachedSessionsDir = "";
            WG.applyTheme(WG.readStoredTheme(), false);
            if (typeof WG.readStoredPaneLayout === "function") applyHistoryLayout(WG.readStoredPaneLayout());
            if (typeof WG.syncLanguage === "function" && WG.syncLanguage()) {
                WG.applyText();
                changesViewer = null;
                renderChangesHeader();
                if (changesSummary) {
                    var langView = currentDocument();
                    if (isChangesEligible(langView) && changesExpanded) {
                        mountOrUpdateChangesViewer(changesSummary, langView.key, langView.path);
                    } else {
                        $("changesViewerHost").innerHTML = "";
                    }
                }
            }
            load();
            return;
        }
        checkDocument();
        if (loading) return;
        // While the pane is visible, every REMINDER_INTERVAL (and when it becomes visible again).
        if (Date.now() - lastWorking >= REMINDER_INTERVAL) refreshWorking();
        var view = currentDocument();
        if (!view.doc || view.key !== currentKey) return;
        scheduleDebouncedLiveDiff(view);
        reviewTicks++;
        // A document whose comments or revisions cannot be read is retried less and less often
        // (about 5 s up to 80 s): every attempt walks them on WPS's own thread.
        var retryTicks = 4 * Math.pow(2, Math.min(4, Math.max(0, reviewFailures - 1)));
        if (reviewTicks % (reviewReady ? 4 : retryTicks) === 0) {
            var signature;
            try { signature = WG.reviewSignature(view.doc); } catch (error) { signature = null; }
            if (signature !== reviewSignature || !reviewReady) {
                loadItems(view);
                reviewTicks = 0;
            }
        }
    }, 1200);
    document.addEventListener("visibilitychange", function () {
        if (document.hidden) clearPendingDiffTimer();
        checkDocument();
    });
    lastChange = app.PluginStorage.getItem("wordgit.changed") || "";
    load();
})();
