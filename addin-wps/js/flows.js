// WordGit for WPS Writer — user flows behind the ribbon and the task pane.
(function (global) {
    "use strict";
    var WG = global.WordGit;

    // ---- busy state and progress ----------------------------------------------------------------

    var busy = null;

    WG.run = async function (title, body) {
        if (busy) {
            await WG.notify("正在" + busy + "，请等待当前操作完成。");
            return;
        }
        busy = title;
        try {
            var message = await body();
            WG.touch();
            if (message) await WG.notify(message, "WordGit · " + title);
        } catch (error) {
            WG.touch();
            if (WG.isMissingGit(error)) {
                busy = null;
                await WG.offerGit(WG.T("git.missing"));
                return;
            }
            await WG.notify(await WG.formatError(error), "WordGit · " + title);
        } finally {
            busy = null;
        }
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
            await WG.notify((reason ? reason + "\n\n" : "") + (status.error || "请先用系统包管理器安装 Git。"), WG.T("git.title"));
            return;
        }
        var download = await WG.confirm((reason ? reason + "\n\n" : "") +
            "WordGit 用 Git 保存版本历史。点击「自动下载」获取精简版 MinGit（约 50 MB，优先国内镜像，校验 SHA-256，只供 WordGit 使用）。\n\n" +
            "离线电脑请点「取消」，然后选择已下载的 MinGit 压缩包（MinGit-*-64-bit.zip）。", WG.T("git.title"), WG.T("git.autoDownload"));
        var archive = null;
        if (!download) {
            archive = WG.pickFile(WG.T("git.pickArchive"), false, null, "*.zip");
            if (!archive) return;
        }
        try {
            var result = await WG.withProgress(WG.T(archive ? "git.install" : "git.download"),
                archive ? "正在校验并解压所选压缩包…" : "正在下载 MinGit（约 50 MB）…", function (operation) {
                    return WG.call("git/install", archive ? { archive: archive, operation: operation } : { operation: operation });
                });
            await WG.notify(result.message || "Git 已安装。", WG.T("git.title"));
        } catch (error) {
            await WG.notify(await WG.formatError(error), WG.T("git.title"));
        }
    };

    // Long network operations show a cancellable progress dialog.
    WG.withProgress = async function (title, status, operation) {
        var app = WG.app();
        var id = WG.newOperationId();
        var key = "wordgit.progress." + id;
        app.PluginStorage.setItem(key, JSON.stringify({ title: title, status: status, operation: id, done: false }));
        var scale = WG.dialogScale ? WG.dialogScale() : (global.devicePixelRatio || 1);
        app.ShowDialog(WG.baseUrl() + "ui/progress.html?key=" + key, "WordGit · " + title, 420 * scale, 190 * scale, false);
        try {
            return await operation(id);
        } finally {
            app.PluginStorage.setItem(key, JSON.stringify({ done: true }));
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
        if (status.review) throw new Error("请在原文档中" + action + "。");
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
            action: (options && options.action) || "确定", preselectHead: !!(options && options.preselectHead)
        });
    }

    // ---- commit ---------------------------------------------------------------------------------

    WG.commit = function () {
        return WG.run(WG.T("pane.commit"), async function () {
            var ctx = await currentStatus(true);
            var review = ctx.status.review;
            if (review && (review.source_branch || review.apply_to_original)) return WG.finishMerge();
            var target = ctx.status.historyPath.replace(/^.*[\\/]/, "");
            var finishing = review && review.record_only_merge;
            if (finishing && ctx.doc.Revisions.Count > 0) throw new Error(WG.T("merge.unresolved"));
            var snapshot = null;
            if (!ctx.doc.Saved) {
                try {
                    var info = await WG.call("info", {});
                    if (info && info.sessions) {
                        var candidate = String(info.sessions).replace(/[\\/]+$/, "") + "/diff-" + WG.newOperationId() + ".xml";
                        WG.writeComparisonSnapshot(ctx.doc, candidate);
                        snapshot = candidate;
                    }
                } catch (e) { snapshot = null; }
            }
            var answer;
            var dialog = ctx.status.view.commitDialog; // title, default message and button from the kernel
            try {
                answer = await WG.ask(dialog.title, {
                    label: WG.T("commit.subjectLabel"), detailLabel: WG.T("commit.detailLabel"), value: dialog.defaultMessage || "", multiline: true,
                    ok: dialog.ok, diffDocument: ctx.path, diffSnapshot: snapshot, documentName: target
                });
            } finally {
                if (snapshot) WG.removeComparisonSnapshot(snapshot);
            }
            if (!answer) return null;
            WG.saveDocument(ctx.doc);
            var message = answer.detail ? answer.value + "\n\n" + answer.detail : answer.value;
            var result = await WG.call("commit", { document: ctx.path, message: message, author: WG.userName(), expectedHead: ctx.status.head });
            return result.message;
        });
    };

    // Shown in a dialog with 「复制摘要」, like Word's DiffSummaryDialog; the kernel's `view` holds
    // the window title, heading, suggested-subject line and text.
    WG.diffSummary = function (revision) {
        return WG.run("变更摘要", async function () {
            var ctx = await currentStatus(false);
            requireHead(ctx.status);
            var view = (await WG.call("version/diff-summary", { document: ctx.path, revision: revision || null })).view;
            await WG.dialog("summary", view.title, 640, 440, { title: view.heading, subtitle: view.subtitle, text: view.text });
            return null;
        });
    };

    // ---- versions ---------------------------------------------------------------------------------

    WG.preview = function (revision) {
        return WG.run("预览版本", async function () {
            var ctx = await currentStatus(false);
            requireHead(ctx.status);
            if (!revision) {
                var picked = await pickRevision(ctx.status, "预览版本", WG.T("history.hintPreview"), { action: WG.T("history.openPreview") });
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
                var picked = await pickRevision(ctx.status, WG.T("action.export"), WG.T("history.hintExport"), { action: "另存" });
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
        try {
            if (useSnapshot) WG.writeComparisonSnapshot(ctx.doc, files.revised);
            var result = await WG.compare(files.original, files.revised, other ? "所选版本" : "当前稿", false);
            result.Activate();
            return null;
        } finally {
            if (useSnapshot) WG.removeComparisonSnapshot(files.revised);
        }
    }

    WG.compareVersions = function (revision, other) {
        return WG.run(WG.T("action.compare"), async function () {
            var ctx = await currentStatus(false);
            requireHead(ctx.status);
            if (!revision) {
                var picked = await pickRevision(ctx.status, WG.T("action.compare"), WG.T("history.hintCompare", WG.modKey || "Ctrl"), { multi: true, action: "对比" });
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
                hint: "选择要切换到的本地分支。当前分支：" + ctx.status.branch, branches: locals, action: WG.T("history.switch")
            });
            if (!target) return null;
            var message = null;
            if (!ctx.doc.Saved || ctx.status.workingState === "changed") {
                var ask = ctx.status.view.switchDialog; // question, title and default message from the kernel
                if (!await WG.confirm(ask.confirm, "WordGit · " + WG.T("action.switchBranch"), "提交并切换")) return null;
                var answer = await WG.ask(ask.title, { label: WG.T("commit.subjectLabel"), value: ask.defaultMessage, ok: ask.ok });
                if (!answer) return null;
                message = answer.value;
                WG.saveDocument(ctx.doc);
            }
            var prepared = await WG.call("branch/switch", { document: ctx.path, name: target, message: message, author: WG.userName() });
            return applyReplacement(prepared);
        });
    };

    WG.restoreVersion = function (revision) {
        return WG.run("恢复旧版", async function () {
            var ctx = await currentStatus(false);
            requireOriginal(ctx.status, "恢复旧版");
            requireHead(ctx.status);
            if (ctx.doc.ReadOnly) throw new Error(WG.T("document.readOnlyRestore"));
            if (!revision) {
                var picked = await pickRevision(ctx.status, "恢复旧版", WG.T("history.hintRestore"), { action: "恢复" });
                if (!picked) return null;
                revision = picked.revision;
            }
            if (!await WG.confirm(WG.T("version.restoreConfirm"), "WordGit · 恢复旧版", "恢复")) return null;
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
            var answer = await WG.ask(WG.T("branch.createFrom", shortIdOf(ctx.status, revision)), { label: WG.T("branch.nameLabel"), value: "", ok: "新建" });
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
                hint: "只能删除已经合入「" + deletable.current + "」的分支。", branches: deletable.branches, action: "删除"
            });
            if (!target) return null;
            var item = (deletable.items || []).find(function (entry) { return entry.name === target; });
            if (!item || !await WG.confirm(item.confirm, WG.T("branch.deleteTitle"), "删除")) return null;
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
                    hint: "选择要移除的里程碑标签：", branches: list, action: "移除"
                });
                if (!target) return null;
            }
            if (!await WG.confirm(WG.T("tag.deleteConfirm", target), WG.T("tag.deleteTitle"), "移除")) return null;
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
            draft = await WG.compare(plan.original, plan.revised, "修订版本", false);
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
            await WG.compare(plan.basis, plan.target, targetLabel || "当前分支", false);
            notice += "\n\n双方都有修改：WPS 只能对比两份文稿，合并稿中也会出现「撤销当前分支修改」的修订。" +
                "已另外打开一份「当前分支的修改」对照稿；合并稿中与对照稿相反的修订请选择「拒绝」。";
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
                    hint: "选择要合入「" + ctx.status.branch + "」的来源分支。", branches: others, action: WG.T("import.merge")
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
            requireOriginal(ctx.status, "处理返稿");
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
                    throw new Error("当前分支或提交已变化，请刷新后重新选择。");
                }
                if (!ctx.doc.Saved || current.workingState !== "clean") {
                    var answer = await WG.ask(WG.T("import.commitFirstTitle"), {
                        label: WG.T("commit.subjectLabel"), detailLabel: WG.T("commit.detailLabel"), multiline: true, ok: "提交并继续"
                    });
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
            if (!options.createMergeDraft) return imported.message + " 可随时从「合并分支」继续审阅。";
            try {
                if (!ctx.doc.Saved) throw new Error("当前稿有新的未保存修改，请提交后重试。");
                var branchPlan = await WG.call("merge/context", { document: ctx.path, source: imported.source, basis: options.basis });
                if (branchPlan.upToDate) return imported.message + " 这份返稿已经合入当前分支。";
                var notice = await buildMergeDraft(branchPlan, ctx.status.branch);
                return imported.message + "\n" + notice;
            } catch (error) {
                return imported.message + "\n生成合并稿未完成：" + WG.errorText(error) + "\n再次选择同一返稿和送审版本会复用这条记录。";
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
        if (!review) throw new Error("这不是待完成的合并稿。");
        var dialog = status.view.commitDialog; // "确认合并到「分支」" and the default message from the kernel
        var answer = await WG.ask(dialog.title, { label: WG.T("commit.subjectLabel"), value: dialog.defaultMessage, ok: dialog.ok });
        if (!answer) return null;
        WG.saveDocument(doc);
        var prepared = await WG.call("merge/finish", { draft: path, message: answer.value, author: WG.userName() });
        return applyReplacement(prepared);
    };

    WG.finishMergeAction = function () {
        return WG.run("完成合并", WG.finishMerge);
    };

    // ---- remote ---------------------------------------------------------------------------------

    // Unencrypted http:// exposes the document and the login; the user confirms explicitly.
    async function acceptInsecureRemote(url) {
        if (!/^http:\/\//i.test(url)) return true;
        return WG.confirm(WG.T("remote.insecure"), WG.T("remote.insecureTitle"), "继续");
    }

    WG.linkRemote = function () {
        return WG.run("关联仓库", async function () {
            var ctx = await currentStatus(false);
            requireOriginal(ctx.status, "关联远程仓库");
            var remote = ctx.status.remote || {};
            var project = ctx.status.project;
            var options = await WG.dialog("remote", WG.T(project ? "remote.linkProjectTitle" : "remote.linkTitle"), 580, 440, {
                clone: false, url: remote.url || "", branch: remote.remote_branch || "main", project: project ? project.name : null
            });
            if (!options || !await acceptInsecureRemote(options.url)) return null;
            var result = await WG.withProgress(WG.T("remote.linkProgress"), "正在关联并获取远程历史…", function (operation) {
                return WG.call("remote/link", { document: ctx.path, url: options.url, branch: options.branch, operation: operation });
            });
            return result.message;
        });
    };

    WG.cloneRemote = function () {
        return WG.run("克隆仓库", async function () {
            var options = await WG.dialog("remote", WG.T("remote.cloneTitle"), 580, 500, { clone: true, branch: "main" });
            if (!options || !await acceptInsecureRemote(options.url)) return null;
            var result = await WG.withProgress("克隆仓库", "正在下载远程历史…", function (operation) {
                return WG.call("project/clone", { url: options.url, branch: options.branch, folder: options.folder, operation: operation });
            });
            var documents = result.documents || [];
            if (documents.length) await WG.open(documents[0], false);
            return documents.length > 1 ? result.message + "\n已打开第一份稿件，其余稿件可在「项目概览」中打开。" : result.message;
        });
    };

    async function handleProjectOverview(overview) {
        var action = await WG.dialog("project", overview.view.title, 700, 480, { mode: "overview", project: overview });
        if (!action) return null;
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
        var titles = { fetch: "正在获取整个项目…", push: "正在推送整个项目…", receive: "正在获取新稿件…" };
        var result = await WG.withProgress(WG.T("project.overview"), titles[action.action], function (operation) {
            return WG.call(endpoints[action.action], { folder: overview.root, operation: operation });
        });
        return result.message;
    }

    async function createProjectInFolder(folder) {
        var choice = await WG.dialog("project", WG.T("project.createTitle"), 580, 380, { mode: "create", folder: folder });
        if (!choice) return null;
        var created = await WG.withProgress(WG.T("project.create"), "正在创建项目并并入已有历史…", function () {
            return WG.call("project/create", { folder: choice.folder });
        });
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
            if (kind === "pull" && !ctx.doc.Saved) throw new Error("当前稿有未保存的修改，请先保存并提交，再拉取。");
            var result = await WG.withProgress(titles[kind], kind === "push" ? "正在推送当前分支…" : "正在获取远程历史…", function (operation) {
                return WG.call("remote/" + kind, { document: ctx.path, operation: operation });
            });
            if (kind !== "pull") return result.message;
            if (result.action === "merge") {
                var plan = await WG.call("merge/branch", { document: ctx.path, source: result.source });
                var notice = await buildMergeDraft(plan, ctx.status.branch);
                if (!notice) return null;
                return "双方修改已生成合并稿。" + notice + "\n确认修订后点击「完成合并」，再回到原稿推送。";
            }
            if (result.action === "replace") return applyReplacement(result);
            return result.message;
        });
    }

    WG.fetchRemote = function () { return sync("fetch"); };
    WG.pushRemote = function () { return sync("push"); };
    WG.pullRemote = function () { return sync("pull"); };

    // ---- pane -------------------------------------------------------------------------------------

    WG.showWorkspacePane = function () {
        var app = WG.app();
        var id = app.PluginStorage.getItem("wordgit.workspace");
        var pane = null;
        try { pane = id ? app.GetTaskPane(id) : null; } catch (e) { /* closed pane */ }
        if (!pane) {
            pane = app.CreateTaskPane(WG.baseUrl() + "ui/workspace.html", WG.T("workspace.title"));
            app.PluginStorage.setItem("wordgit.workspace", pane.ID);
            try { pane.DockPosition = 0; } catch (e) { /* host default */ }
            try { pane.Width = 340; } catch (e) { /* host default */ }
        }
        pane.Visible = true;
    };

    WG.showPane = function () {
        var app = WG.app();
        var id = app.PluginStorage.getItem("wordgit.pane");
        var pane = null;
        try { pane = id ? app.GetTaskPane(id) : null; } catch (e) { pane = null; }
        if (!pane) {
            pane = app.CreateTaskPane(WG.baseUrl() + "ui/pane.html", WG.T("pane.title"));
            app.PluginStorage.setItem("wordgit.pane", pane.ID);
            try { pane.DockPosition = 2; } catch (e) { /* right */ }
            try { pane.Width = 420; } catch (e) { /* keep the host default */ }
        }
        if (!pane.Visible) pane.Visible = true;
        return pane;
    };

    WG.about = function () {
        return WG.run("关于", async function () {
            var info = null, error = null, git = null;
            try { info = await WG.call("info", {}); } catch (e) { error = WG.errorText(e); }
            if (info) try { git = await WG.call("git/status", {}); } catch (e) { git = null; }
            var report = WG.buildDiagnosticReport(info, error);
            var choice = await WG.dialog("about", "WordGit", 520, 430, {
                info: info, error: error, diagnostics: report, gitDownloadable: !!(git && git.downloadable)
            });
            if (choice === "updates") return WG.showUpdates();
            if (choice === "git") await WG.offerGit();
            return null;
        });
    };

    WG.dataDirectory = function () {
        return WG.run(WG.T("dataDirectory.label"), async function () {
            var info = await WG.call("info", {});
            if (!info.dataDirectory) throw new Error("请更新 WordGit 内核后再更改数据目录。");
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
})(window);
