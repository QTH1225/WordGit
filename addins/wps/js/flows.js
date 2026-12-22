// WordGit for WPS Writer — user flows behind the ribbon and the task pane.
(function (global) {
    "use strict";
    var WG = global.WordGit;

    // ---- busy state and progress ----------------------------------------------------------------

    var busy = null;

    WG.run = async function (title, body) {
        // The running action may be waiting for a dialog window that no longer exists.
        if (busy && WG.releaseLostDialogs()) {
            for (var wait = 0; busy && wait < 40; wait++) await WG.settle(50);
        }
        if (busy) {
            await WG.notify(WG.T("error.busy", busy));
            return;
        }
        busy = title;
        var message = null;
        var failure = null;
        var missingGit = false;
        try {
            message = await body();
            WG.touch();
        } catch (error) {
            WG.touch();
            if (WG.isMissingGit(error)) missingGit = true;
            else failure = error;
        } finally {
            busy = null;
        }
        // Release `busy` before showing outcome dialogs so a dismissed or stuck popup
        // cannot lock subsequent actions behind an already finished operation.
        if (missingGit) {
            await WG.offerGit(WG.T("git.missing"));
            return;
        }
        if (failure) {
            await WG.notify(await WG.formatError(failure), "WordGit · " + title);
            return;
        }
        if (message) await WG.notify(message, "WordGit · " + title);
    };

    WG.isMissingGit = function (error) {
        return !!error && error.code === "git_missing";
    };

    // Downloads the pinned MinGit through the kernel (domestic mirrors first, SHA-256 checked), or
    // installs a MinGit ZIP the user picks when the computer is offline.
    WG.offerGit = async function (reason) {
        var status = null;
        try { status = await WG.call("git/status", {}); } catch (error) { status = null; }
        // Opened from「关于」: name the Git in use first ("当前 Git：…" from the kernel), like Word.
        if (!reason && status) reason = status.summary || "";
        if (status && !status.downloadable) {
            // Linux / macOS: Git comes from the system package manager.
            await WG.notify((reason ? reason + "\n\n" : "") + (status.error || WG.T("git.packageManager")), WG.T("git.title"));
            return;
        }
        var download = await WG.confirm((reason ? reason + "\n\n" : "") + WG.T("git.downloadPrompt"), WG.T("git.title"), WG.T("git.autoDownload"));
        var archive = null;
        if (!download) {
            archive = WG.pickFile(WG.T("git.pickArchive"), false, null, "*.zip");
            if (!archive) return;
        }
        try {
            var result = await WG.withProgress(WG.T(archive ? "git.install" : "git.download"),
                WG.T(archive ? "git.verifying" : "git.downloading"), function (operation) {
                    return WG.call("git/install", archive ? { archive: archive, operation: operation } : { operation: operation });
                });
            await WG.notify(result.message || WG.T("git.installed"), WG.T("git.title"));
        } catch (error) {
            await WG.notify(await WG.formatError(error), WG.T("git.title"));
        }
    };

    // Long operations show a progress dialog; pass `{ cancellable: false }` when the kernel endpoint
    // does not accept an operation cancellation id.
    WG.withProgress = async function (title, status, operation, options) {
        var app = WG.app();
        var cancellable = !(options && options.cancellable === false);
        var id = WG.newOperationId();
        var key = "wordgit.progress." + id;
        app.PluginStorage.setItem(key, JSON.stringify({
            title: title,
            status: status,
            operation: cancellable ? id : null,
            cancellable: cancellable,
            done: false
        }));
        var scale = WG.dialogScale ? WG.dialogScale() : (global.devicePixelRatio || 1);
        try {
            app.ShowDialog(WG.baseUrl() + "ui/progress.html?key=" + key, "WordGit · " + title, 420 * scale, 190 * scale, false);
        } catch (error) {
            try { app.PluginStorage.removeItem(key); } catch (e) { /* ignore */ }
            throw error;
        }
        try {
            return await operation(id);
        } finally {
            try { app.PluginStorage.setItem(key, JSON.stringify({ done: true })); } catch (e) { /* ignore */ }
        }
    };

    // ---- context of the active document --------------------------------------------------------

    async function currentStatus(allowSave) {
        var doc = WG.activeDocument();
        var path = WG.localPath(doc, allowSave);
        var status = await WG.call("status", { document: path });
        if (status.session) {
            throw new Error(WG.T("document.sessionFile"));
        }
        return { doc: doc, path: path, status: status };
    }
    WG.currentStatus = currentStatus;

    function requireHead(status) {
        if (!status.head) throw new Error(WG.T("history.noCommit"));
    }

    function requireOriginal(status, action) {
        if (status.review) throw new Error(WG.T("document.useOriginal", action));
    }

    // Picker entries; `label` (`shortId · dateText · subject`) comes from the kernel.
    function revisionChoices(status) {
        return (status.history || []).map(function (r) {
            return { id: r.id, label: r.label, author: r.author };
        });
    }

    // The short id the kernel gave this revision (a revision outside the listed history keeps its id).
    function shortIdOf(status, id) {
        var found = (status.history || []).find(function (r) { return r.id === id; });
        return found ? found.shortId : String(id || "");
    }

    // Opens the revision picker; resolves to { revision, other } or null.
    function pickRevision(status, title, hint, options) {
        return WG.dialog("pick", "WordGit · " + title, 760, 520, {
            hint: hint, history: status.history, graph: status.graph, head: status.head,
            branch: status.branch, multi: !!(options && options.multi), requireTwo: !!(options && options.requireTwo),
            action: (options && options.action) || WG.T("common.ok"), preselectHead: !!(options && options.preselectHead)
        });
    }

    // ---- commit ---------------------------------------------------------------------------------

    async function captureUnsavedSnapshot(doc) {
        if (!doc || doc.Saved) return null;
        try {
            var info = await WG.call("info", {});
            if (info && info.sessions) {
                var candidate = String(info.sessions).replace(/[\\/]+$/, "") + "/diff-" + WG.newOperationId() + ".xml";
                WG.writeComparisonSnapshot(doc, candidate);
                return candidate;
            }
        } catch (e) { /* fall back to disk copy */ }
        return null;
    }

    async function askCommitWithSummary(ctx, title, defaultMessage, okLabel) {
        var target = (ctx.status && ctx.status.historyPath ? ctx.status.historyPath : ctx.path).replace(/^.*[\\/]/, "");
        var snapshot = await captureUnsavedSnapshot(ctx.doc);
        try {
            return await WG.ask(title, {
                label: WG.T("commit.subjectLabel"),
                detailLabel: WG.T("commit.detailLabel"),
                value: defaultMessage || "",
                multiline: true,
                ok: okLabel,
                diffDocument: ctx.path,
                diffSnapshot: snapshot,
                documentName: target
            });
        } finally {
            if (snapshot) WG.removeComparisonSnapshot(snapshot);
        }
    }

    WG.commit = function () {
        return WG.run(WG.T("pane.commit"), async function () {
            var ctx = await currentStatus(true);
            var review = ctx.status.review;
            if (review && (review.source_branch || review.apply_to_original)) return WG.finishMerge();
            var finishing = review && review.record_only_merge;
            if (finishing && ctx.doc.Revisions.Count > 0) throw new Error(WG.T("merge.unresolved"));
            var dialog = ctx.status.view.commitDialog; // title, default message and button from the kernel
            var answer = await askCommitWithSummary(ctx, dialog.title, dialog.defaultMessage || "", dialog.ok);
            if (!answer) return null;
            WG.saveDocument(ctx.doc);
            var message = answer.detail ? answer.value + "\n\n" + answer.detail : answer.value;
            var result = await WG.call("commit", { document: ctx.path, message: message, author: WG.userName(), expectedHead: ctx.status.head });
            return result.message;
        });
    };

    // Shown in a modeless dialog with inline colored diff cards, search and 「复制摘要」, matching Word's DiffSummaryDialog.
    WG.diffSummary = async function (revision) {
        var payload = null;
        await WG.run(WG.T("action.summary"), async function () {
            var ctx = await currentStatus(false);
            if (revision) requireHead(ctx.status);
            var snapshot = revision ? null : await captureUnsavedSnapshot(ctx.doc);
            var summary;
            try {
                summary = await WG.call("version/diff-summary", {
                    document: ctx.path,
                    revision: revision || null,
                    currentSnapshot: snapshot
                });
            } finally {
                if (snapshot) WG.removeComparisonSnapshot(snapshot);
            }
            var view = summary.view || {};
            payload = {
                title: view.title,
                data: {
                    documentPath: revision ? null : ctx.path,
                    title: view.heading,
                    subtitle: view.subtitle,
                    glance: view.glance,
                    text: view.text,
                    blocks: summary.blocks || [],
                    omittedBlocks: summary.omittedBlocks || 0
                }
            };
            return null;
        });
        if (payload) {
            void WG.dialog("summary", payload.title, 690, 510, payload.data, false).catch(function (error) {
                return WG.notify(WG.errorText(error));
            });
        }
    };

    // ---- versions ---------------------------------------------------------------------------------

    WG.preview = function (revision) {
        return WG.run(WG.T("action.preview"), async function () {
            var ctx = await currentStatus(false);
            requireHead(ctx.status);
            if (!revision) {
                var picked = await pickRevision(ctx.status, WG.T("action.preview"), WG.T("history.hintPreview"), { action: WG.T("history.openPreview") });
                if (!picked) return null;
                revision = picked.revision;
            }
            var result = await WG.call("version/preview", { document: ctx.path, revision: revision });
            await WG.open(result.file, true);
            return null;
        });
    };

    WG.exportVersion = function (revision) {
        return WG.run(WG.T("action.export"), async function () {
            var ctx = await currentStatus(false);
            requireHead(ctx.status);
            if (!revision) {
                var picked = await pickRevision(ctx.status, WG.T("action.export"), WG.T("history.hintExport"), { action: WG.T("action.saveAs") });
                if (!picked) return null;
                revision = picked.revision;
            }
            var result = await WG.call("version/export", { document: ctx.path, revision: revision });
            await WG.open(result.file, false);
            return result.message;
        });
    };

    async function compareVersion(ctx, revision, other) {
        var useSnapshot = !other && !ctx.doc.Saved;
        var files = await WG.call("version/compare", { document: ctx.path, revision: revision,
            other: other || null, currentInMemory: useSnapshot });
        var savedResult = false;
        try {
            if (useSnapshot) WG.writeComparisonSnapshot(ctx.doc, files.revised);
            var result = await WG.compare(files.original, files.revised, WG.T(other ? "compare.selected" : "compare.current"), false);
            // Named and saved in the session folder, so that WPS does not number a new document on
            // every comparison and the panes recognize it as a comparison instead of a new draft.
            var source = (ctx.status.historyPath || ctx.path).replace(/^.*[\\/]/, "").replace(/\.[^.]+$/, "");
            var target = files.session ? projectPath(files.session, source + WG.T("version.compareFileSuffix") + ".docx") : "";
            try { if (target) { WG.saveAs(result, target); savedResult = true; } }
            catch (e) { /* this host cannot save a comparison view: leave it unsaved */ }
            result.Activate();
            return null;
        } finally {
            // Both inputs are copies made for this comparison and closed by WG.compare.
            WG.removeComparisonSnapshot(files.original);
            WG.removeComparisonSnapshot(files.revised);
            if (!savedResult && files.session && WG.removeEmptySession) WG.removeEmptySession(files.session);
        }
    }

    WG.compareVersions = function (revision, other) {
        return WG.run(WG.T("action.compare"), async function () {
            var ctx = await currentStatus(false);
            requireHead(ctx.status);
            if (!revision) {
                var picked = await pickRevision(ctx.status, WG.T("action.compare"), WG.T("history.hintCompare", WG.modKey || "Ctrl"), { multi: true, action: WG.T("action.compareShort") });
                if (!picked) return null;
                revision = picked.revision;
                other = picked.other;
            }
            return compareVersion(ctx, revision, other);
        });
    };

    WG.compareLatest = function () {
        return WG.run(WG.T("pane.compareLatest"), async function () {
            var ctx = await currentStatus(false);
            if (!ctx.status.head) return WG.T("pane.noCommitToCompare");
            return compareVersion(ctx, ctx.status.head, null);
        });
    };

    // ---- working-copy replacement (switch, restore, pull, finish merge) --------------------------

    // The service prepared a replacement; close the document, let the service swap it and
    // publish the branch change, then reopen. The document must be saved (no unsaved edits).
    async function applyReplacement(prepared) {
        if (prepared.unchanged) return prepared.message;
        var open = WG.findDocument(prepared.document);
        if (open && (!open.Saved || open.ReadOnly)) {
            await WG.call("plan/cancel", { plan: prepared.plan });
            throw new Error(WG.T("document.unsavedOrReadOnly"));
        }
        if (open) await WG.close(open);
        var result;
        try {
            result = await WG.call("plan/apply", { plan: prepared.plan });
        } finally {
            if (open) await WG.open(prepared.document, false);
        }
        return result.message;
    }
    WG.applyReplacement = applyReplacement;

    WG.switchBranch = function () {
        return WG.run(WG.T("action.switchBranch"), async function () {
            var ctx = await currentStatus(false);
            requireOriginal(ctx.status, WG.T("action.switchBranch"));
            requireHead(ctx.status);
            var locals = ctx.status.branches.filter(function (b) { return b.indexOf("refs/remotes/") !== 0 && b !== ctx.status.branch; });
            if (!locals.length) return WG.T("branch.onlyOne", ctx.status.branch);
            var target = await WG.dialog("branch", "WordGit · " + WG.T("action.switchBranch"), 460, 380, {
                hint: WG.T("branch.switchHint", ctx.status.branch), branches: locals, action: WG.T("history.switch")
            });
            if (!target) return null;
            var message = null;
            if (!ctx.doc.Saved || ctx.status.workingState === "changed") {
                var ask = ctx.status.view.switchDialog; // question, title and default message from the kernel
                if (!await WG.confirm(ask.confirm, "WordGit · " + WG.T("action.switchBranch"), WG.T("branch.commitAndSwitch"))) return null;
                var answer = await askCommitWithSummary(ctx, ask.title, ask.defaultMessage, ask.ok);
                if (!answer) return null;
                message = answer.detail ? answer.value + "\n\n" + answer.detail : answer.value;
                WG.saveDocument(ctx.doc);
            }
            var prepared = await WG.call("branch/switch", { document: ctx.path, name: target, message: message, author: WG.userName() });
            return applyReplacement(prepared);
        });
    };

    WG.restoreVersion = function (revision) {
        return WG.run(WG.T("action.restore"), async function () {
            var ctx = await currentStatus(false);
            requireOriginal(ctx.status, WG.T("action.restore"));
            requireHead(ctx.status);
            if (ctx.doc.ReadOnly) throw new Error(WG.T("document.readOnlyRestore"));
            if (!revision) {
                var picked = await pickRevision(ctx.status, WG.T("action.restore"), WG.T("history.hintRestore"), { action: WG.T("action.restoreShort") });
                if (!picked) return null;
                revision = picked.revision;
            }
            if (!await WG.confirm(WG.T("version.restoreConfirm"), "WordGit · " + WG.T("action.restore"), WG.T("action.restoreShort"))) return null;
            WG.saveDocument(ctx.doc);
            var prepared = await WG.call("version/restore", { document: ctx.path, revision: revision, author: WG.userName() });
            return applyReplacement(prepared);
        });
    };

    // ---- branches -------------------------------------------------------------------------------

    WG.createBranch = function (revision) {
        return WG.run(WG.T("action.createBranch"), async function () {
            var ctx = await currentStatus(false);
            requireOriginal(ctx.status, WG.T("action.createBranch"));
            requireHead(ctx.status);
            if (!revision) {
                var picked = await pickRevision(ctx.status, WG.T("action.createBranch"), WG.T("history.hintCreateBranch"), { action: WG.T("history.next"), preselectHead: true });
                if (!picked) return null;
                revision = picked.revision;
            }
            var answer = await WG.ask(WG.T("branch.createFrom", shortIdOf(ctx.status, revision)), { label: WG.T("branch.nameLabel"), value: "", ok: WG.T("action.create") });
            if (!answer) return null;
            var result = await WG.call("branch/create", { document: ctx.path, name: answer.value, revision: revision });
            return result.message;
        });
    };

    WG.deleteBranch = function () {
        return WG.run(WG.T("action.deleteBranch"), async function () {
            var ctx = await currentStatus(false);
            requireOriginal(ctx.status, WG.T("action.deleteBranch"));
            requireHead(ctx.status);
            var deletable = await WG.call("branch/deletable", { document: ctx.path });
            if (!deletable.branches.length) return WG.T("branch.noneDeletable");
            var target = await WG.dialog("branch", WG.T("branch.deleteTitle"), 460, 380, {
                hint: WG.T("branch.deleteHint", deletable.current), branches: deletable.branches, action: WG.T("common.delete")
            });
            if (!target) return null;
            var item = (deletable.items || []).find(function (entry) { return entry.name === target; });
            if (!item || !await WG.confirm(item.confirm, WG.T("branch.deleteTitle"), WG.T("common.delete"))) return null;
            return (await WG.call("branch/delete", { document: ctx.path, name: target })).message;
        });
    };

    WG.createTag = function (revision) {
        return WG.run(WG.T("tag.nameLabel"), async function () {
            var ctx = await currentStatus(false);
            requireOriginal(ctx.status, WG.T("tag.nameLabel"));
            requireHead(ctx.status);
            revision = revision || ctx.status.head;
            var answer = await WG.ask(WG.T("tag.createPrompt", shortIdOf(ctx.status, revision)), {
                label: WG.T("tag.nameLabel"), value: "", ok: WG.T("tag.createAccept")
            });
            if (!answer) return null;
            var result = await WG.call("tag/create", { document: ctx.path, name: answer.value, revision: revision });
            return result.message;
        });
    };

    WG.deleteTag = function (names) {
        return WG.run(WG.T("pane.menuDeleteTag"), async function () {
            var ctx = await currentStatus(false);
            requireOriginal(ctx.status, WG.T("pane.menuDeleteTag"));
            var list = Array.isArray(names) ? names.filter(Boolean) : (names ? [names] : []);
            if (!list.length) return null;
            var target = list[0];
            if (list.length > 1) {
                target = await WG.dialog("branch", WG.T("tag.deleteTitle"), 420, 320, {
                    hint: WG.T("tag.deletePick"), branches: list, action: WG.T("tag.deleteAction")
                });
                if (!target) return null;
            }
            if (!await WG.confirm(WG.T("tag.deleteConfirm", target), WG.T("tag.deleteTitle"), WG.T("tag.deleteAction"))) return null;
            return (await WG.call("tag/delete", { document: ctx.path, name: target })).message;
        });
    };

    // Builds a merge draft in WPS from the files the service prepared, saves it in the session
    // folder, registers it and opens it for review.
    async function buildMergeDraft(plan, targetLabel) {
        var collaborative = !plan.original && !plan.basisIsTarget && !plan.submittedBase &&
            plan.review && String(plan.review.sourceBranch || "").startsWith("refs/remotes/");
        var draft;
        if (plan.original) {
            draft = await WG.compare(plan.original, plan.revised, WG.T("compare.revised"), false);
        } else if (plan.submittedBase) {
            draft = await WG.buildReturnedReview(plan);
        } else if (collaborative) {
            draft = await WG.buildCollaborationReview(plan);
            if (!draft) return null;
        } else {
            // Exact when the current branch did not change since the common version. Otherwise the
            // draft also shows the current branch's own changes as revisions that would undo them;
            // a reference document lists those so the author can reject them.
            draft = await WG.compare(plan.target, plan.incoming, plan.incomingAuthor, !!plan.preserveIncoming && plan.basisIsTarget);
        }
        try { WG.saveAs(draft, plan.draft); }
        finally { await WG.close(draft); }
        await WG.settle(50);
        await WG.call("merge/register", { draft: plan.draft, review: {
            original: plan.review.original, head: plan.review.head, branch: plan.review.branch,
            sourceBranch: plan.review.sourceBranch || null, sourceTip: plan.review.sourceTip || null,
            applyToOriginal: !!plan.review.applyToOriginal, recordOnlyMerge: !!plan.review.recordOnlyMerge
        } });
        var notice = plan.notice;
        if (!plan.original && !plan.basisIsTarget && !plan.submittedBase && !collaborative) {
            await WG.compare(plan.basis, plan.target, targetLabel || WG.T("compare.currentBranch"), false);
            notice += "\n\n" + WG.T("merge.bothChanged");
        }
        var opened = await WG.open(plan.draft, false);
        opened.Activate();
        WG.showPane();
        return notice;
    }
    WG.buildMergeDraft = buildMergeDraft;

    WG.mergeBranch = function (source) {
        return WG.run(WG.T("action.mergeBranch"), async function () {
            var ctx = await currentStatus(false);
            requireOriginal(ctx.status, WG.T("action.mergeBranch"));
            requireHead(ctx.status);
            if (!source) {
                var others = ctx.status.branches.filter(function (b) { return b !== ctx.status.branch; });
                if (!others.length) return WG.T("branch.onlyOne", ctx.status.branch);
                source = await WG.dialog("branch", "WordGit · " + WG.T("action.mergeBranch"), 460, 400, {
                    hint: WG.T("merge.sourceHint", ctx.status.branch), branches: others, action: WG.T("import.merge")
                });
                if (!source) return null;
            }
            if (!ctx.doc.Saved || ctx.status.workingState !== "clean") throw new Error(WG.T("merge.commitFirst"));
            var plan = await WG.call("merge/branch", { document: ctx.path, source: source });
            if (plan.upToDate) return plan.message;
            return buildMergeDraft(plan, ctx.status.branch);
        });
    };

    WG.importReview = function () {
        return WG.run(WG.T("action.importReview"), async function () {
            var ctx = await currentStatus(false);
            requireOriginal(ctx.status, WG.T("action.processReturn"));
            requireHead(ctx.status);
            var options = await WG.dialog("import", WG.T("import.title"), 640, 560, {
                document: ctx.path, history: revisionChoices(ctx.status), branch: ctx.status.branch, branches: ctx.status.branches
            });
            if (!options) return null;
            if (options.historical) return WG.mergeTwoVersions(ctx);
            var expectedHead = ctx.status.head;
            if (options.createMergeDraft) {
                var current = await WG.call("status", { document: ctx.path });
                if (current.head !== expectedHead || current.branch !== ctx.status.branch) {
                    throw new Error(WG.T("import.changed"));
                }
                if (!ctx.doc.Saved || current.workingState !== "clean") {
                    var answer = await askCommitWithSummary(ctx, WG.T("import.commitFirstTitle"), "", WG.T("import.commitContinue"));
                    if (!answer) return null;
                    if (!WG.samePath(WG.localPath(ctx.doc, false), ctx.path)) throw new Error(WG.T("import.pathChanged"));
                    WG.saveDocument(ctx.doc);
                    var message = answer.detail ? answer.value + "\n\n" + answer.detail : answer.value;
                    var committed = await WG.call("commit", { document: ctx.path, message: message,
                        author: WG.userName(), expectedHead: expectedHead, expectedBranch: ctx.status.branch });
                    expectedHead = committed.commit || expectedHead;
                }
            }
            var imported = await WG.call("review/import", { document: ctx.path, file: options.file, basis: options.basis,
                branch: options.branch, reviewer: options.reviewer, archiveOnly: true,
                expectedHead: expectedHead, expectedBranch: ctx.status.branch });
            if (!options.createMergeDraft) return imported.message + " " + WG.T("import.continueLater");
            try {
                if (!ctx.doc.Saved) throw new Error(WG.T("import.newUnsaved"));
                var branchPlan = await WG.call("merge/context", { document: ctx.path, source: imported.source, basis: options.basis });
                if (branchPlan.upToDate) return imported.message + " " + WG.T("import.alreadyMerged");
                var notice = await buildMergeDraft(branchPlan, ctx.status.branch);
                return imported.message + "\n" + notice;
            } catch (error) {
                return imported.message + "\n" + WG.T("import.draftFailed", WG.errorText(error));
            }
        });
    };

    WG.mergeTwoVersions = async function (ctx) {
        var picked = await pickRevision(ctx.status, WG.T("action.mergeVersions"), WG.T("history.hintMerge", WG.modKey || "Ctrl"), { multi: true, requireTwo: true, action: WG.T("action.mergeVersions") });
        if (!picked) return null;
        var plan = await WG.call("merge/versions", { document: ctx.path, revision: picked.revision, other: picked.other });
        return buildMergeDraft(plan);
    };

    // Called from a merge draft once every revision is handled.
    WG.finishMerge = async function () {
        var doc = WG.activeDocument();
        var path = WG.localPath(doc, false);
        if (doc.Revisions.Count > 0) throw new Error(WG.T("merge.unresolved"));
        var status = await WG.call("status", { document: path });
        var review = status.review;
        if (!review) throw new Error(WG.T("merge.notDraft"));
        var dialog = status.view.commitDialog; // "确认合并到「分支」" and the default message from the kernel
        var answer = await WG.ask(dialog.title, { label: WG.T("commit.subjectLabel"), value: dialog.defaultMessage, ok: dialog.ok });
        if (!answer) return null;
        WG.saveDocument(doc);
        var prepared = await WG.call("merge/finish", { draft: path, message: answer.value, author: WG.userName() });
        return applyReplacement(prepared);
    };

    WG.finishMergeAction = function () {
        return WG.run(WG.T("action.finishMerge"), WG.finishMerge);
    };

    // ---- remote ---------------------------------------------------------------------------------

    // Unencrypted http:// exposes the document and the login; the user confirms explicitly.
    async function acceptInsecureRemote(url) {
        if (!/^http:\/\//i.test(url)) return true;
        return WG.confirm(WG.T("remote.insecure"), WG.T("remote.insecureTitle"), WG.T("common.continue"));
    }

    WG.linkRemote = function () {
        return WG.run(WG.T("action.linkRemote"), async function () {
            var ctx = await currentStatus(false);
            requireOriginal(ctx.status, WG.T("remote.linkProgress"));
            var remote = ctx.status.remote || {};
            var project = ctx.status.project;
            var options = await WG.dialog("remote", WG.T(project ? "remote.linkProjectTitle" : "remote.linkTitle"), 610, 440, {
                clone: false, url: remote.url || "", branch: remote.remote_branch || "main", project: project ? project.name : null
            });
            if (!options || !await acceptInsecureRemote(options.url)) return null;
            var result = await WG.withProgress(WG.T("remote.linkProgress"), WG.T("remote.linking"), function (operation) {
                return WG.call("remote/link", { document: ctx.path, url: options.url, branch: options.branch, operation: operation });
            });
            return result.message;
        });
    };

    WG.cloneRemote = function () {
        return WG.run(WG.T("action.cloneRemote"), async function () {
            var options = await WG.dialog("remote", WG.T("remote.cloneTitle"), 610, 500, { clone: true, branch: "main" });
            if (!options || !await acceptInsecureRemote(options.url)) return null;
            var result = await WG.withProgress(WG.T("action.cloneRemote"), WG.T("remote.downloading"), function (operation) {
                return WG.call("project/clone", { url: options.url, branch: options.branch, folder: options.folder, operation: operation });
            });
            var documents = result.documents || [];
            if (documents.length) await WG.open(documents[0], false);
            return documents.length > 1 ? result.message + "\n" + WG.T("remote.clonedMore") : result.message;
        });
    };

    function projectPath(root, path) {
        var separator = String(root).indexOf("\\") >= 0 ? "\\" : "/";
        return String(root).replace(/[\\/]$/, "") + separator + String(path).split("/").join(separator);
    }

    // Documents of the project that have something to commit: changed or never committed files,
    // untracked .docx files, and documents open in WPS with unsaved edits.
    function commitCandidates(project) {
        var items = [];
        (project.files || []).forEach(function (file) {
            if (file.workingState === "missing") return;
            var full = projectPath(project.root, file.path);
            var open = WG.findDocument(full);
            var unsaved = !!open && !open.Saved;
            if (file.workingState === "changed" || file.workingState === "noCommit" || unsaved) {
                items.push({ path: file.path, document: full, state: file.view ? file.view.state : "", unsaved: unsaved });
            }
        });
        var untracked = project.view && project.view.untracked;
        (project.untracked || []).forEach(function (path) {
            var full = projectPath(project.root, path);
            var open = WG.findDocument(full);
            items.push({ path: path, document: full, state: untracked ? untracked.state : "", unsaved: !!open && !open.Saved });
        });
        return items;
    }

    // 「批量提交」 from the project overview: pick documents and one message, save the picked
    // documents WPS holds unsaved (one at a time: several synchronous saves can crash WPS), then
    // commit them through project/commit. Resolves to the project/commit result, or null.
    async function commitProject(overview) {
        var candidates = commitCandidates(overview);
        if (!candidates.length) {
            await WG.notify(WG.T("project.commitAllNone"), WG.T("project.commitAllTitle"));
            return null;
        }
        var choice = await WG.dialog("commit-all", WG.T("project.commitAllTitle"), 600, 480, { items: candidates });
        if (!choice || !choice.paths || !choice.paths.length) return null;
        var picked = candidates.filter(function (item) { return choice.paths.indexOf(item.path) >= 0; });
        var unsaved = picked.filter(function (item) {
            var open = WG.findDocument(item.document);
            return !!open && !open.Saved;
        });
        if (unsaved.length && !await WG.confirm(WG.T("project.commitAllUnsaved",
            unsaved.map(function (item) { return "· " + item.path; }).join("\n")), WG.T("project.commitAllTitle"), WG.T("project.commitAllOk"))) {
            return null;
        }
        var result = await WG.withProgress(WG.T("project.overview"),
            WG.T(unsaved.length ? "project.commitAllSaving" : "project.commitAllProgress"), async function () {
                for (var i = 0; i < unsaved.length; i++) {
                    var open = WG.findDocument(unsaved[i].document);
                    if (!open || open.Saved) continue;
                    try {
                        WG.saveDocument(open);
                    } catch (error) {
                        error.message = WG.T("project.commitAllSaveFailed", unsaved[i].path, WG.errorText(error));
                        throw error;
                    }
                    await WG.settle(150);
                }
                return WG.call("project/commit", { folder: overview.root, paths: choice.paths, message: choice.message,
                    author: WG.userName() });
            }, { cancellable: false });
        WG.touch(); // the history pane re-reads the active document's history
        await WG.notify(result.message, WG.T("project.commitAllTitle"));
        return result;
    }

    async function handleProjectOverview(overview) {
        var action;
        for (;;) {
            action = await WG.dialog("project", overview.view.title, 760, 480, { mode: "overview", project: overview });
            if (!action) return null;
            if (action.action !== "commitAll") break;
            // Back to the overview afterwards, refreshed with the project the kernel returned.
            try {
                var committed = await commitProject(overview);
                if (committed && committed.project) overview = committed.project;
            } catch (error) {
                WG.touch();
                await WG.notify(await WG.formatError(error), WG.T("project.commitAllTitle"));
            }
        }
        if (action.action === "open") {
            var existing = WG.findDocument(action.document);
            if (existing) existing.Activate();
            else await WG.open(action.document, false);
            return null;
        }
        if (action.action === "relink") {
            var relinked = await WG.call("project/relink", { folder: overview.root, id: action.id, target: action.target });
            return relinked.message;
        }
        var endpoints = { fetch: "project/fetch", push: "project/push", receive: "project/receive" };
        var titles = { fetch: WG.T("project.fetching"), push: WG.T("project.pushing"), receive: WG.T("project.receiving") };
        var result = await WG.withProgress(WG.T("project.overview"), titles[action.action], function (operation) {
            return WG.call(endpoints[action.action], { folder: overview.root, operation: operation });
        });
        return result.message;
    }

    async function createProjectInFolder(folder) {
        var choice = await WG.dialog("project", WG.T("project.createTitle"), 580, 380, { mode: "create", folder: folder });
        if (!choice) return null;
        var created = await WG.withProgress(WG.T("project.create"), WG.T("project.creating"), function () {
            return WG.call("project/create", { folder: choice.folder });
        }, { cancellable: false });
        return created.message;
    }

    // Without a project: make a folder one. In a project: list its documents and run the
    // actions that cover all of them.
    WG.project = function () {
        return WG.run(WG.T("project.overview"), async function () {
            var ctx = await currentStatus(false);
            var original = ctx.status.historyPath || ctx.path;
            if (!ctx.status.project) {
                var folder = original.replace(/[\\/][^\\/]*$/, "");
                return createProjectInFolder(folder);
            }
            var overview = (await WG.call("project/status", { document: original })).project;
            return handleProjectOverview(overview);
        });
    };

    WG.projectForFolder = function (folder, isProject) {
        return WG.run(WG.T(isProject ? "project.overview" : "project.create"), async function () {
            if (!folder) return null;
            if (!isProject) return createProjectInFolder(folder);
            var overview = (await WG.call("project/status", { folder: folder })).project;
            return handleProjectOverview(overview);
        });
    };

    function sync(kind) {
        var titles = { fetch: WG.T("pane.fetch"), push: WG.T("pane.push"), pull: WG.T("pane.pull") };
        return WG.run(titles[kind], async function () {
            var ctx = await currentStatus(false);
            requireOriginal(ctx.status, titles[kind]);
            if (!ctx.status.remote || !ctx.status.remote.linked) throw new Error(WG.T("remote.linkFirst"));
            if (kind !== "fetch") requireHead(ctx.status);
            if (kind === "pull" && !ctx.doc.Saved) throw new Error(WG.T("remote.pullUnsaved"));
            var result = await WG.withProgress(titles[kind], WG.T(kind === "push" ? "remote.pushing" : "remote.fetching"), function (operation) {
                return WG.call("remote/" + kind, { document: ctx.path, operation: operation });
            });
            if (kind !== "pull") return result.message;
            if (result.action === "merge") {
                var plan = await WG.call("merge/branch", { document: ctx.path, source: result.source });
                var notice = await buildMergeDraft(plan, ctx.status.branch);
                if (!notice) return null;
                return WG.T("remote.pullMerged", notice);
            }
            if (result.action === "replace") return applyReplacement(result);
            return result.message;
        });
    }

    WG.fetchRemote = function () { return sync("fetch"); };
    WG.pushRemote = function () { return sync("push"); };
    WG.pullRemote = function () { return sync("pull"); };

    // ---- pane -------------------------------------------------------------------------------------

    function dockCode(side, defaultRight) {
        if (side === "left") return 0;
        if (side === "right") return 2;
        return defaultRight ? 2 : 0;
    }

    function ensureTaskPane(storageKey, pagePath, titleKey, defaultWidth, desiredDock, makeVisible) {
        var app = WG.app();
        var id = app.PluginStorage.getItem(storageKey);
        var pane = null;
        try { pane = id ? app.GetTaskPane(id) : null; } catch (e) { pane = null; }
        if (pane) {
            var currentDock = desiredDock;
            try {
                pane.DockPosition = desiredDock;
                if (typeof pane.DockPosition === "number") currentDock = pane.DockPosition;
            } catch (e) {
                try { if (typeof pane.DockPosition === "number") currentDock = pane.DockPosition; } catch (e2) { /* keep */ }
            }
            if (currentDock !== desiredDock) {
                var wasVisible = false;
                var prevWidth = defaultWidth;
                try { wasVisible = !!pane.Visible; } catch (e) { /* ignore */ }
                try { if (pane.Width > 100) prevWidth = pane.Width; } catch (e) { /* ignore */ }
                try { pane.Visible = false; } catch (e) { /* ignore */ }
                try { if (typeof pane.Delete === "function") pane.Delete(); } catch (e) { /* ignore */ }
                app.PluginStorage.setItem(storageKey, "");
                pane = null;
                defaultWidth = prevWidth;
                if (wasVisible) makeVisible = true;
            }
        }
        if (!pane) {
            if (!makeVisible) return null;
            pane = app.CreateTaskPane(WG.baseUrl() + pagePath, WG.T(titleKey));
            app.PluginStorage.setItem(storageKey, pane.ID);
            try { pane.DockPosition = desiredDock; } catch (e) { /* host default */ }
            try { pane.Width = defaultWidth; } catch (e) { /* host default */ }
        }
        if (makeVisible && !pane.Visible) pane.Visible = true;
        return pane;
    }

    WG.syncPaneDocking = function (panesCfg) {
        var layout = typeof WG.applyPaneLayout === "function"
            ? (panesCfg ? WG.applyPaneLayout(panesCfg) : WG.readStoredPaneLayout())
            : (panesCfg || {});
        try {
            ensureTaskPane("wordgit.workspace", "ui/workspace.html", "workspace.title", 340,
                dockCode(layout.workspaceDock, false), false);
        } catch (e) { /* host pane unavailable */ }
        try {
            ensureTaskPane("wordgit.pane", "ui/pane.html", "pane.title", 420,
                dockCode(layout.historyDock, true), false);
        } catch (e) { /* host pane unavailable */ }
    };

    function isTaskPaneVisible(storageKey) {
        try {
            var app = WG.app();
            var id = app && app.PluginStorage && app.PluginStorage.getItem(storageKey);
            var pane = id ? app.GetTaskPane(id) : null;
            return !!(pane && pane.Visible);
        } catch (e) {
            return false;
        }
    }

    function hideTaskPane(storageKey) {
        try {
            var app = WG.app();
            var id = app && app.PluginStorage && app.PluginStorage.getItem(storageKey);
            var pane = id ? app.GetTaskPane(id) : null;
            if (pane && pane.Visible) pane.Visible = false;
            return pane;
        } catch (e) {
            return null;
        }
    }

    WG.showWorkspacePane = function () {
        var layout = typeof WG.readStoredPaneLayout === "function" ? WG.readStoredPaneLayout() : {};
        return ensureTaskPane("wordgit.workspace", "ui/workspace.html", "workspace.title", 340,
            dockCode(layout.workspaceDock, false), true);
    };

    WG.toggleWorkspacePane = function () {
        if (isTaskPaneVisible("wordgit.workspace")) return hideTaskPane("wordgit.workspace");
        return WG.showWorkspacePane();
    };

    WG.showPane = function () {
        var layout = typeof WG.readStoredPaneLayout === "function" ? WG.readStoredPaneLayout() : {};
        return ensureTaskPane("wordgit.pane", "ui/pane.html", "pane.title", 420,
            dockCode(layout.historyDock, true), true);
    };

    WG.togglePane = function () {
        if (isTaskPaneVisible("wordgit.pane")) return hideTaskPane("wordgit.pane");
        return WG.showPane();
    };

    WG.about = function () {
        return WG.settings("about");
    };

    // 「设置」: language, theme, commit signature, reminder, AI summary, storage & cache cleanup,
    // updates & diagnostics, and about/reset, all kept by the kernel and shared with Word.
    WG.settings = async function (tab, options) {
        var postAction = null;
        await WG.run(WG.T("settings.label"), async function () {
            var settings;
            try {
                settings = await WG.loadSettings();
            } catch (failure) {
                failure.message = WG.T("settings.unavailable", WG.errorText(failure));
                throw failure;
            }
            var info = null, error = null, git = null, activeDocument = null;
            try { info = await WG.call("info", {}); } catch (e) { error = WG.errorText(e); }
            if (info) try { git = await WG.call("git/status", {}); } catch (e) { git = null; }
            try { activeDocument = WG.localPath(WG.activeDocument(), false); } catch (e) { activeDocument = null; }
            var result = await WG.dialog("settings", WG.T("settings.title"), 780, 540, {
                settings: settings, info: info, error: error, git: git, userName: WG.userName(),
                activeDocument: activeDocument, tab: tab || "general",
                openBindings: !!(options && options.openBindings)
            });
            // Side panes, dialogs and Ribbon button captions switch immediately via GetLabel + Invalidate().
            if (result && result.effectiveLanguage) {
                WG.setLanguage(result.effectiveLanguage);
                if (typeof WG.invalidateRibbon === "function") WG.invalidateRibbon();
                try {
                    var app = WG.app();
                    var wid = app && app.PluginStorage && app.PluginStorage.getItem("wordgit.workspace");
                    if (wid) app.GetTaskPane(wid).Title = WG.T("workspace.title");
                    var pid = app && app.PluginStorage && app.PluginStorage.getItem("wordgit.pane");
                    if (pid) app.GetTaskPane(pid).Title = WG.T("pane.title");
                } catch (e) { /* host keeps initial pane title */ }
            }
            if (result && result.theme) WG.applyTheme(result.theme);
            if (result && result.panes) WG.syncPaneDocking(result.panes);
            if (result && result.changed) WG.touch();
            if (result && result.action === "updates") postAction = "updates";
            else if (result && result.action === "git") postAction = "git";
            return null;
        });
        // Open follow-up modeless/interactive flows outside `WG.run` so they do not hold `busy`.
        if (postAction === "updates") void WG.showUpdates();
        else if (postAction === "git") await WG.offerGit();
    };

    // Kept for compatibility; the data directory is moved from 「设置 · 存储与迁移」.
    WG.dataDirectory = function () {
        return WG.run(WG.T("dataDirectory.label"), async function () {
            var info = await WG.call("info", {});
            if (!info.dataDirectory) throw new Error(WG.T("dataDirectory.kernelTooOld"));
            await WG.dialog("data-directory", WG.T("dataDirectory.title"), 540, 270, { directory: info.dataDirectory });
        });
    };

    // Messages queued by the service at startup (e.g. an interrupted replacement repaired).
    WG.showNotices = async function () {
        try {
            var result = await WG.call("notices", {});
            if (result.notices && result.notices.length) await WG.notify(result.notices.join("\n\n"));
        } catch (e) { /* the service may not be running yet */ }
    };

    // When Writer starts (ribbon.js OnAddinLoad): use the kernel's interface language for every
    // page opened in this session, move settings older versions kept locally, then show notices.
    // The kernel may still be starting, so reading the settings is retried a few times.
    WG.startup = async function () {
        var settings = null;
        for (var attempt = 0; attempt < 4 && !settings; attempt++) {
            if (attempt) await WG.settle(3000);
            try { settings = await WG.loadSettings(); } catch (e) { settings = null; }
        }
        if (settings) {
            WG.setLanguage(settings.effectiveLanguage || settings.language);
            if (typeof WG.invalidateRibbon === "function") WG.invalidateRibbon();
            WG.applyTheme(settings.theme);
            var panes = settings.panes || {};
            try { if (panes.autoOpenWorkspace) WG.showWorkspacePane(); } catch (e) { /* host not ready */ }
            if (panes.autoOpenWorkspace && panes.autoOpenHistory) await WG.settle(120);
            try { if (panes.autoOpenHistory) WG.showPane(); } catch (e) { /* host not ready */ }
        }
        await WG.settle(2500);
        await WG.showNotices();
        if (settings && settings.migrated) await WG.notify(WG.T("settings.migrated"), WG.T("settings.title"));
    };
})(window);
